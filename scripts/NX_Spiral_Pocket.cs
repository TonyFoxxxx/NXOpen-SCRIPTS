// NX_Spiral_Pocket — Спиральная обработка карманов · V1.04
// SCRIPT_VERSION: V1.04
// Siemens Designcenter 2606 · C# journal · NX_Spiral_Pocket.cs
// Planar 2.5D only. MCS +Z points out of the pocket. Right-hand flat end mills.
// Internal Part Boundaries are exclusions. No solid simulation, IPW or holder check.
// SPIRAL_POCKET · PLANAR_MILL with operation-level Part Boundaries and Floor.
// Check that the custom exit ran and verify the generated spiral in NX before posting.
// Define SPIRAL_MODULE when compiling the NX Open user exit library.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Runtime.InteropServices;
using NXOpen;
using NXOpen.CAM;
using NXOpen.UF;
using Op=NXOpen.CAM.Operation;
using CamTool=NXOpen.CAM.Tool;
using L=System.Collections.Generic.List<SPV>;

internal struct SPV {
    public double X,Y;
    public SPV(double x,double y){X=x;Y=y;}
    public static SPV operator +(SPV a,SPV b){return new SPV(a.X+b.X,a.Y+b.Y);}
    public static SPV operator -(SPV a,SPV b){return new SPV(a.X-b.X,a.Y-b.Y);}
    public static SPV operator *(SPV a,double k){return new SPV(a.X*k,a.Y*k);}
    public double Len2{get{return X*X+Y*Y;}}
    public double Len{get{return Math.Sqrt(Len2);}}
    public SPV Unit(){double n=Len;if(n<1e-12)throw new InvalidOperationException("Нулевой отрезок.");return this*(1/n);}
    public SPV Left(){return new SPV(-Y,X);}
    public double Dot(SPV v){return X*v.X+Y*v.Y;}
    public double Cross(SPV v){return X*v.Y-Y*v.X;}
    public static SPV Ray(double a){return new SPV(Math.Cos(a),Math.Sin(a));}
    public override string ToString(){return X.ToString("0.###")+" / "+Y.ToString("0.###");}
}
internal class SPConfig {
    public double D,Step,Depth,Dz,Side,Bottom,Safe,Feed,Plunge,Rpm,Blend,EntryR,Angle,Run,Az;
    public int Mode,Entry; // auto, circle, rectangle, contour / helix, linear ramp, axial
    public bool Climb=true,Fixed,Finish=true;
    public SPV? Pick;
    public double Limit{get{return D*.5+Side;}}
    public int Levels{get{return (int)Math.Ceiling((Depth-Bottom)/Dz-1e-10);}}
    public void Check(){
        foreach(double f in new[]{D,Step,Depth,Dz,Side,Bottom,Safe,Feed,Plunge,Rpm,Blend,EntryR,Angle,Run,Az})
            if(double.IsInfinity(f)||double.IsNaN(f)||Math.Abs(f)>1000000)throw new Exception("Проверьте числовые параметры.");
        if(D<=0||Step<=0||Step>D*.8+1e-9)throw new Exception("Шаг XY должен быть больше нуля и до 80% диаметра.");
        if(Dz<=0||Bottom<0||Side<0||Depth-Bottom<.001||Safe<=0||Levels<1||Levels>1000)
            throw new Exception("Проверьте глубину, припуски и шаг Z. Допускается до 1000 слоёв.");
        if(Feed<=0||Plunge<=0||Rpm<=0||Blend<0)throw new Exception("Задайте положительные подачи, обороты и неотрицательный R.");
        if(Entry==0&&(EntryR<=0||EntryR>=D*.5))throw new Exception("Радиус винтовой линии центра фрезы должен быть больше 0 и меньше D/2.");
        if(Entry==1&&Run<=0)throw new Exception("Укажите длину наклонного врезания.");
        if(Entry!=2&&(Angle<.1||Angle>45))throw new Exception("Задайте угол врезания от 0,1° до 45°.");
    }
}
internal struct SPEdge {
    public SPV A,B,V; public double Inv;
    public SPEdge(SPV a,SPV b){A=a;B=b;V=b-a;Inv=V.Len2>1e-22?1/V.Len2:0;}
    public double D2(SPV p){SPV q=p-A;double t=q.Dot(V)*Inv;
        return t<=0?q.Len2:t>=1?(p-B).Len2:(q-V*t).Len2;}
    public bool Hit(SPEdge e,double r2){
        if(V.Cross(e.A-A)*V.Cross(e.B-A)<=0 && e.V.Cross(A-e.A)*e.V.Cross(B-e.A)<=0 &&
            Math.Min(A.X,B.X)<=Math.Max(e.A.X,e.B.X)&&Math.Min(e.A.X,e.B.X)<=Math.Max(A.X,B.X)&&
            Math.Min(A.Y,B.Y)<=Math.Max(e.A.Y,e.B.Y)&&Math.Min(e.A.Y,e.B.Y)<=Math.Max(A.Y,B.Y))return true;
        return D2(e.A)<r2||D2(e.B)<r2||e.D2(A)<r2||e.D2(B)<r2;
    }
}
// Bounding volume hierarchy for nearest boundary, even-odd containment and full-segment clearance.
internal sealed class SPTree {
    SPEdge[] E;int low,high;SPTree l,r;
    public double X0=double.MaxValue,X1=double.MinValue,Y0=double.MaxValue,Y1=double.MinValue;
    void Include(SPV p){X0=Math.Min(X0,p.X);X1=Math.Max(X1,p.X);Y0=Math.Min(Y0,p.Y);Y1=Math.Max(Y1,p.Y);}
    public SPTree(List<SPEdge> a):this(a.ToArray(),0,a.Count){}
    SPTree(SPEdge[] a,int i,int j){
        if(j<=i)throw new Exception("Пустая геометрия.");
        E=a;low=i;high=j;
        for(int k=i;k<j;k++){Include(a[k].A);Include(a[k].B);}
        if(j-i>8){
            bool x=X1-X0>Y1-Y0;
            Array.Sort(a,i,j-i,Comparer<SPEdge>.Create(delegate(SPEdge b,SPEdge c){
                return x?(b.A.X+b.B.X).CompareTo(c.A.X+c.B.X):(b.A.Y+b.B.Y).CompareTo(c.A.Y+c.B.Y);}));
            int m=(i+j)/2;l=new SPTree(a,i,m);r=new SPTree(a,m,j);
        }
    }
    double Bound(SPV p){
        double x=Math.Max(0,Math.Max(X0-p.X,p.X-X1)),y=Math.Max(0,Math.Max(Y0-p.Y,p.Y-Y1));return x*x+y*y;
    }
    double Best(SPV p,double b){
        if(l==null){for(int i=low;i<high;i++)b=Math.Min(E[i].D2(p),b);return b;}
        double a=l.Bound(p),c=r.Bound(p);
        if(a<c){if(a<b)b=l.Best(p,b);if(c<b)b=r.Best(p,b);}
        else{if(c<b)b=r.Best(p,b);if(a<b)b=l.Best(p,b);}return b;
    }
    public double Dist(SPV p){return Math.Sqrt(Best(p,double.MaxValue));}
    public bool Inside(SPV p){
        if(p.X>X1||p.Y<Y0||p.Y>=Y1)return false;
        if(l!=null)return l.Inside(p)^r.Inside(p);
        bool b=false;
        for(int i=low;i<high;i++){SPEdge e=E[i];
            if((e.A.Y>p.Y)!=(e.B.Y>p.Y)&&e.A.X+e.V.X*(p.Y-e.A.Y)/e.V.Y>p.X)b=!b;}
        return b;
    }
    public double Clearance(SPV p){return Inside(p)?Dist(p):-Dist(p);}
    bool Hit(SPEdge s,double d,double d2){
        if(X0>Math.Max(s.A.X,s.B.X)+d||X1<Math.Min(s.A.X,s.B.X)-d||
            Y0>Math.Max(s.A.Y,s.B.Y)+d||Y1<Math.Min(s.A.Y,s.B.Y)-d)return false;
        if(l!=null)return l.Hit(s,d,d2)||r.Hit(s,d,d2);
        for(int i=low;i<high;i++)if(E[i].Hit(s,d2))return true;
        return false;
    }
    public bool Clear(SPV a,SPV b,double d){return Inside(a)&&!Hit(new SPEdge(a,b),d,d*d);}
}
internal class SPShape {
    public List<L> Loops;public SPTree Edges;
    public SPV O,U=new SPV(1,0),V=new SPV(0,1);
    public double A,B,R;
    public int Kind=3;
    public SPShape(List<L> loops) {
        Loops=loops;var edges=new List<SPEdge>();double longest=0;
        foreach(L q in loops) {
            if(q.Count<3)throw new Exception("Контур не замкнут или слишком мал.");
            SPV prev=q[q.Count-1];
            foreach(SPV v in q){double len=(v-prev).Len;
                if(len>1e-8)edges.Add(new SPEdge(prev,v));
                if(len>longest){U=(v-prev).Unit();longest=len;}prev=v;}
        }
        Edges=new SPTree(edges);O=new SPV((Edges.X0+Edges.X1)*.5,(Edges.Y0+Edges.Y1)*.5);
        if(loops.Count!=1)return;
        L pts=loops[0];double lo=double.MaxValue,hi=0;
        foreach(SPV v in pts){double d=(v-O).Len;lo=Math.Min(lo,d);hi=Math.Max(hi,d);}
        if(pts.Count>=16&&hi-lo<.003&&longest*longest<.04*hi&&Math.Abs(Math.Abs(Area(pts))-Math.PI*hi*hi)<.04*hi){
            A=B=R=lo;Kind=1;return;
        }
        V=U.Left();Box(pts);if(A<B){U=V;V=U.Left();Box(pts);}
        double k=double.MaxValue;
        foreach(SPV p in pts)k=Math.Min(k,A+B-Math.Abs((p-O).Dot(U))-Math.Abs((p-O).Dot(V)));
        R=Math.Max(0,Math.Min(B,k/(2-Math.Sqrt(2))));
        if(R<.002)R=0;
        if(B<.01||R>=B-.001)return;
        for(int i=0;i<pts.Count;i++){
            if(Math.Abs(RectDist(pts[i]))>.003||Math.Abs(RectDist((pts[i]+pts[(i+1)%pts.Count])*.5))>.004)return;
        }
        if(Math.Abs(Math.Abs(Area(pts))-(4*A*B-(4-Math.PI)*R*R))<.024*(A+B))Kind=2;
    }
    void Box(L q){
        double x=double.MaxValue,y=x,w=-x,h=-y;
        foreach(SPV p in q){x=Math.Min(x,p.Dot(U));w=Math.Max(w,p.Dot(U));y=Math.Min(y,p.Dot(V));h=Math.Max(h,p.Dot(V));}
        A=(w-x)*.5;B=(h-y)*.5;O=U*((w+x)*.5)+V*((y+h)*.5);
    }
    double RectDist(SPV p){
        double x=Math.Abs((p-O).Dot(U))-A+R,y=Math.Abs((p-O).Dot(V))-B+R;
        return Math.Sqrt(Math.Max(0,x)*Math.Max(0,x)+Math.Max(0,y)*Math.Max(0,y))+Math.Min(0,Math.Max(x,y))-R;
    }
    public static double Area(L q){double a=0;SPV p=q[q.Count-1];foreach(SPV v in q){a+=p.Cross(v);p=v;}return a*.5;}
}
internal struct SPCut {
    public SPV P,C;public int Dir; // 0 line, +1 CCW, -1 CW
    public SPCut(SPV p){P=p;Dir=0;C=new SPV();}
    public SPCut(SPV p,SPV c,int dir){P=p;C=c;Dir=dir;}
    public void Walk(SPV from,double tol,Action<SPV> emit){
        if(Dir==0){emit(P);return;}
        SPV u=from-C,v=P-C;double r=u.Len;
        if(r<1e-6||Math.Abs(v.Len-r)>.0002)throw new Exception("Некорректная дуга XY.");
        double a=Math.Atan2(u.Cross(v),u.Dot(v));if(a*Dir<=0)a+=Dir*2*Math.PI;
        if(Math.Abs(a)>Math.PI+.0001)throw new Exception("Дуга XY превышает 180°.");
        int n=(int)Math.Ceiling(Math.Abs(a)/Math.Min(.25,Math.Sqrt(8*tol/r)));
        for(int i=1;i<n;i++){double t=a*i/n;emit(C+u*Math.Cos(t)+u.Left()*Math.Sin(t));}emit(P);
    }
}

// Isolines of signed distance to ALL boundaries. A shared grid edge has a single
// identifier, so contours never jump gaps, even when a front splits or merges.
internal sealed class SPGrid {
    SPTree t;int nx,ny;double x0,y0;public double h,Max;public SPV Peak;
    double[] f;int[] prev,queue;
    public SPGrid(SPTree tree,double step,double diameter){
        t=tree;double w=t.X1-t.X0,b=t.Y1-t.Y0;
        h=Math.Min(Math.Min(.18,step/3),diameter/24);
        if(h<.006||(w/h+5)*(b/h+5)>5500000)throw new Exception("Сетка обработки слишком велика. Проверьте шаг XY и размеры грани.");
        nx=(int)Math.Ceiling(w/h)+4;ny=(int)Math.Ceiling(b/h)+4;
        x0=t.X0-1.3647*h;y0=t.Y0-1.2718*h;
        f=new double[nx*ny];
        for(int i=0;i<f.Length;i++){
            SPV p=At(i);f[i]=t.Clearance(p);if(f[i]>Max){Max=f[i];Peak=p;}
        }
    }
    SPV At(int i){return new SPV(x0+(i%nx)*h,y0+(i/nx)*h);}
    public SPV RampStart(SPV shift,double d,SPV seed){
        double best=double.MaxValue;SPV at=seed;
        for(int i=0;i<f.Length;i++){
            if(f[i]<=d)continue;
            SPV p=At(i);double score=(p+shift*.5-seed).Len2;
            if(score>=best||!t.Clear(p,p+shift,d))continue;
            best=score;at=p;
        }
        return at;
    }
    public int Count{get{return f.Length;}}
    int Node(SPV p,double limit){
        int n=(int)Math.Round((p.X-x0)/h)+nx*(int)Math.Round((p.Y-y0)/h);
        int best=-1;double d=double.MaxValue;
        for(int y=-3;y<=3;y++)for(int x=-3;x<=3;x++){
            int i=n+x+y*nx;if(i<0||i>=f.Length||f[i]<limit)continue;
            double ds=(At(i)-p).Len2;if(ds<d&&t.Clear(p,At(i),limit)){d=ds;best=i;}
        }return best;
    }
    public L Route(SPV a,SPV b,double limit){
        int start=Node(a,limit),end=Node(b,limit);
        if(start<0||end<0)throw new Exception("Узкий переход вне доступной области. Выберите фрезу меньшего диаметра.");
        if(prev==null){prev=new int[f.Length];queue=new int[f.Length];}
        Array.Clear(prev,0,prev.Length);
        int head=0,tail=0;queue[tail++]=start;prev[start]=-1;
        int[] dd={1,-1,nx,-nx,nx+1,nx-1,-nx+1,-nx-1};
        while(head<tail&&prev[end]==0){
            int i=queue[head++];
            foreach(int k in dd){int j=i+k;
                if(j<0||j>=f.Length||prev[j]!=0||f[j]<limit)continue;
                if((f[i]<limit+2*h||f[j]<limit+2*h)&&!t.Clear(At(i),At(j),limit))continue;
                prev[j]=i+1;queue[tail++]=j;
            }
        }
        if(prev[end]==0)throw new Exception("Островок или узкая перемычка разделяет карман на недоступные для одной точки врезания зоны. Уменьшите диаметр фрезы.");
        var path=new L();path.Add(b);
        for(int i=end;i>=0;i=prev[i]-1)path.Add(At(i));
        var reduced=new L();reduced.Add(a);int at=path.Count;
        while(at>0){
            int j=0;while(j<at&&!t.Clear(a,path[j],limit))j++;
            if(j==at)throw new Exception("Нет допустимого пути между витками.");
            a=path[j];reduced.Add(a);at=j;
        }
        return reduced;
    }
    class Pair {public int A=-1,B=-1;public void Add(int n){if(A<0)A=n;else if(B<0)B=n;else throw new Exception("Неоднозначное пересечение контура.");}}
    static void Link(Dictionary<int,Pair> link,int a,int b){
        Pair pa,pb;if(!link.TryGetValue(a,out pa))link[a]=pa=new Pair();
        if(!link.TryGetValue(b,out pb))link[b]=pb=new Pair();pa.Add(b);pb.Add(a);
    }
    SPV OnEdge(int id,double v){
        int i=id/2,j=i+((id&1)==0?1:nx);
        return At(i)+(At(j)-At(i))*((v-f[i])/(f[j]-f[i]));
    }
    public List<L> Paths(double z,bool climb){
        var link=new Dictionary<int,Pair>();int[] cross=new int[4];
        for(int y=0;y<ny-1;y++)for(int i=y*nx;i<(y+1)*nx-1;i++){
            bool a=f[i]>=z,b=f[i+1]>=z,c=f[i+nx+1]>=z,d=f[i+nx]>=z;
            if(a==b&&b==c&&c==d)continue;
            int n=0;
            if(a!=b)cross[n++]=2*i;
            if(b!=c)cross[n++]=2*(i+1)+1;
            if(c!=d)cross[n++]=2*(i+nx);
            if(d!=a)cross[n++]=2*i+1;
            if(n==2)Link(link,cross[0],cross[1]);
            else if((t.Clearance(At(i)+new SPV(h/2,h/2))>=z)==a){Link(link,cross[0],cross[1]);Link(link,cross[2],cross[3]);}
            else{Link(link,cross[0],cross[3]);Link(link,cross[1],cross[2]);}
        }
        var used=new HashSet<int>();var runs=new List<L>();
        foreach(int k in link.Keys){
            if(used.Contains(k))continue;
            L q=new L();int id=k,back=-1;
            do{
                if(id<0||!used.Add(id))throw new Exception("Разрыв расчётного контура.");
                SPV p=OnEdge(id,z);if(q.Count==0||(p-q[q.Count-1]).Len>1e-6)q.Add(p);
                Pair pair=link[id];int next=pair.A==back?pair.B:pair.A;back=id;id=next;
            }while(id!=k);
            if(q.Count<3||Math.Abs(SPShape.Area(q))<.000001)continue;
            double vote=0;
            for(int j=0;j<q.Count;j+=Math.Max(1,q.Count/31)){
                SPV v=q[(j+1)%q.Count]-q[j];if(v.Len<.000001)continue;
                SPV mid=q[j]+v*.5,side=v.Left().Unit()*(.28*h);
                vote+=t.Clearance(mid+side)-t.Clearance(mid-side);
            }
            if((vote>0)!=climb)q.Reverse();
            runs.Add(q);
        }
        return runs;
    }
    public L Missed(SPTree swept,double d,double reach){
        var missing=new L();
        for(int i=0;i<f.Length;i++)if(f[i]>=d&&swept.Dist(At(i))>reach)missing.Add(At(i));
        return missing;
    }
}

internal sealed class SPPlan {
    public SPShape S;public SPConfig C;public int Kind,Spirals,Connectors,Repairs,Limited;
    public List<SPCut> Q=new List<SPCut>();public SPV Entry,Start;public SPGrid Grid;
    public double Margin,PlanLength,EffectiveStep;public int Rings;
    const double Tau=2*Math.PI;
    double guard;int sense;
    SPV Here{get{return Q[Q.Count-1].P;}}
    public SPPlan(SPShape s,SPConfig c){
        S=s;C=c;c.Check();sense=c.Climb?1:-1;
        Kind=c.Mode==0?s.Kind:c.Mode;
        if(Kind!=3&&s.Kind!=Kind)throw new Exception("Выбранный тип не совпадает с контуром. Выберите «Авто» или «По контуру».");
        guard=c.Limit+.0011;EffectiveStep=c.Step;
        Margin=Kind==3?.014:.005;
        if(Kind==3){Grid=new SPGrid(s.Edges,c.Step,c.D);Margin+=Grid.h*Grid.h/Math.Max(c.D,.01);}
        else if(s.B<=c.Limit+Margin+.002)throw new Exception("Фреза с припуском не помещается в карман.");
        Entry=c.Pick??(Kind==3?Grid.Peak:s.O);
        if(s.Edges.Clearance(Entry)<guard)throw new Exception("Точка врезания попала на островок, за границу или слишком близко к стенке.");
        Start=Entry;
        if(c.Entry==0){
            if(s.Edges.Clearance(Entry)<guard+c.EntryR)throw new Exception("Винтовая линия задевает границу. Уменьшите радиус винта или выберите другую точку.");
            Start=Entry+SPV.Ray(c.Az*Math.PI/180)*c.EntryR;
        }
        if(c.Entry==1){
            SPV end=Entry+SPV.Ray(c.Az*Math.PI/180)*c.Run;
            if(!c.Pick.HasValue&&!s.Edges.Clear(Entry,end,guard)){
                SPV shift=end-Entry,center=Entry-shift*.5;
                if(s.Edges.Clear(center,center+shift,guard))Entry=center;
                else{
                    if(Grid==null)Grid=new SPGrid(S.Edges,C.Step,C.D);
                    Entry=Grid.RampStart(shift,guard,Entry);
                }
                Start=Entry;end=Entry+shift;
            }
            if(!s.Edges.Clear(Entry,end,guard))throw new Exception("Наклонное врезание пересекает стенку или островок. Измените длину, угол XY или точку.");
        }
        Q.Add(new SPCut(Entry));
        if(Kind==1)Circle();else if(Kind==2)Rectangle();else General();
        if(Q.Count<3)throw new Exception("Не удалось построить траекторию.");
        if((long)Q.Count*c.Levels>300000)throw new Exception("Более 300 000 движений. Увеличьте шаг XY или Z.");
        CheckPath();
    }
    void Line(SPV q){if((q-Here).Len>1e-7)Q.Add(new SPCut(q));}
    void Arc(SPV q,SPV o,int dir){if((q-Here).Len>1e-7)Q.Add(new SPCut(q,o,dir));}
    void To(SPV p){
        if((Here-p).Len<.00001)return;
        if(S.Edges.Clear(Here,p,guard)){Line(p);return;}
        if(Grid==null)Grid=new SPGrid(S.Edges,C.Step,C.D);
        L path=Grid.Route(Here,p,guard);Connectors++;
        Round(path,false);
    }
    bool ArcOK(SPV a,SPCut cut){
        bool ok=true;
        cut.Walk(a,.0008,delegate(SPV b){if(!S.Edges.Clear(a,b,guard+.00085))ok=false;a=b;});
        return ok;
    }
    public List<SPEdge> Trace(double tol){
        var list=new List<SPEdge>();SPV prev=Q[0].P;
        for(int i=1;i<Q.Count;i++)Q[i].Walk(prev,tol,delegate(SPV b){list.Add(new SPEdge(prev,b));prev=b;});return list;
    }
    void CheckPath(){
        SPV p=Q[0].P;
        for(int i=1;i<Q.Count;i++){
            SPCut cut=Q[i];double lim=cut.Dir==0?guard:guard+.00085;
            cut.Walk(p,.0008,delegate(SPV v){
                if(!S.Edges.Clear(p,v,lim))throw new Exception("Недостаточный зазор XY в точке "+v+". Проверьте R, припуск и контур.");
                PlanLength+=(v-p).Len;p=v;});
        }
    }
    void Circle(){
        double r=S.B-C.Limit-Margin,p=C.Step,n=r/p;
        To(S.O);
        double end=n+Math.Min(.25,n*.5),blend=2*(end-n);
        int count=Math.Max(36,(int)Math.Ceiling(end*Math.Max(60,Math.PI*Math.Sqrt((r+p)/.005))));
        if(count>250000)throw new Exception("Слишком много шагов для спирали.");
        for(int k=1;k<=count;k++){
            double t=end*k/count,b=Math.Max(0,t-end+blend);
            double rho=p*(t-b*b/(2*blend));Line(S.O+SPV.Ray(sense*Tau*(t-end))*rho);
        }
        Spirals=1;Rings=(int)Math.Ceiling(n);
        if(C.Finish){Arc(S.O-new SPV(r,0),S.O,sense);Arc(S.O+new SPV(r,0),S.O,sense);}
    }
    SPV Local(double x,double y){return S.O+S.U*x+S.V*(sense*y);}
    void Rectangle(){
        double b=S.B-C.Limit-Margin,a=S.A-C.Limit-Margin,d=a-b,p=Math.Min(C.Step,C.D*.66);
        EffectiveStep=p;
        double rim=Math.Max(0,S.R-C.Limit-Margin);
        if(rim>b*.56){Kind=3;Grid=new SPGrid(S.Edges,C.Step,C.D);Margin=.014+Grid.h*Grid.h/C.D;General();return;}
        int n=Math.Max(2,(int)Math.Ceiling(b/p));
        if(n>24000)throw new Exception("Слишком много витков.");
        var pts=new L();var rad=new List<double>();pts.Add(S.O);rad.Add(0);
        double prev=0;
        for(int k=1;k<=n;k++){
            double y=k==1?(b-(n-2)*p)*.5:b-(n-k)*p,x=d+y,gap=b-y;
            double t=Math.Min(1,gap/Math.Max(.001,Math.Max(2*p,Math.Abs(rim-C.Blend)*1.2)));
            double blend=C.Fixed?C.Blend:rim+(C.Blend-rim)*t;
            double need=Math.Max(0,rim-gap);
            if(C.Fixed&&blend<need-1e-6&&k<n)throw new Exception("Фиксированный R слишком мал для данного угла кармана.");
            pts.Add(Local(x,-prev));rad.Add(k==n?rim:Math.Max(need,blend));
            if(k<n){
                pts.Add(Local(x,y));pts.Add(Local(-x,y));pts.Add(Local(-x,-y));
                for(int j=0;j<3;j++)rad.Add(Math.Max(need,blend));
            }
            if(k<n)prev=y;
        }
        pts.Add(Local(a,b));pts.Add(Local(-a,b));pts.Add(Local(-a,-b));
        rad.Add(rim);rad.Add(rim);rad.Add(rim);
        if(C.Finish){pts.Add(Local(a,-b));rad.Add(rim);pts.Add(Local(a,-prev+rim));}
        To(S.O);
        for(int i=1;i<pts.Count-1;i++){
            SPV v=pts[i],u=(pts[i-1]-v).Unit(),w=(pts[i+1]-v).Unit();
            double len0=(pts[i-1]-v).Len,len1=(pts[i+1]-v).Len;
            double r=Math.Min(rad[i],Math.Min(len0*.5,len1*.5));
            if(i==pts.Count-2&&C.Finish)r=rad[i];
            if(r<rad[i]-.00001){
                if(C.Fixed)throw new Exception("На витке "+(1+(i-1)/4)+" фиксированный R не помещается. Максимум "+r.ToString("0.###")+" мм. Используйте адаптивный R.");
                Limited++;
            }
            Line(v+u*r);if(r>.000001)Arc(v+w*r,v+(u+w)*r,sense);
        }
        if(C.Finish)Line(pts[pts.Count-1]);else Line(Local(-a,-b+rim));
        Spirals=1;Rings=n;
    }
    // Simplify only when the replacement chord remains in the feasible set.
    L Simplify(L q){
        if(q.Count<=2)return q;
        var keep=new bool[q.Count];keep[0]=keep[q.Count-1]=true;
        var stack=new List<int>();stack.Add(0);stack.Add(q.Count-1);
        while(stack.Count>0){
            int j=stack[stack.Count-1],i=stack[stack.Count-2];stack.RemoveRange(stack.Count-2,2);if(j<=i+1)continue;
            double d=-1;int k=-1;var edge=new SPEdge(q[i],q[j]);
            for(int a=i+1;a<j;a++){double v=edge.D2(q[a]);if(v>d){d=v;k=a;}}
            if(d>.000025||!S.Edges.Clear(q[i],q[j],guard+.001)){
                keep[k]=true;stack.Add(i);stack.Add(k);stack.Add(k);stack.Add(j);
            }
        }
        var dst=new L();for(int a=0;a<q.Count;a++)if(keep[a]&&(dst.Count==0||(dst[dst.Count-1]-q[a]).Len>.00001))dst.Add(q[a]);return dst;
    }
    void Round(L raw,bool contour){
        L a=Simplify(raw);
        for(int i=1;i<a.Count-1;i++){
            SPV x=a[i],u=x-a[i-1],v=a[i+1]-x;
            double max=.49*Math.Min(u.Len,v.Len);
            if(max<.0001||C.Blend<.00001){Line(x);continue;}
            u=u.Unit();v=v.Unit();
            double cross=u.Cross(v),angle=Math.Atan2(Math.Abs(cross),u.Dot(v));
            if(angle<.025||angle>3.1){Line(x);continue;}
            double k=Math.Tan(angle/2),r=Math.Min(C.Blend,max/k);int sign=cross>0?1:-1;
            bool exact=contour&&C.Fixed&&angle>.52;
            if(exact&&r<C.Blend-.0001)throw new Exception("Угол контура не вмещает фиксированный R. Выберите адаптивный режим.");
            if(!exact&&(!contour||angle<.5))r=Math.Min(r,.002/Math.Max(1e-10,1/Math.Cos(angle/2)-1));
            for(;r>.0001;r*=.5){
                SPV t=x-u*(k*r),end=x+v*(k*r),o=t+u.Left()*(sign*r);
                if(ArcOK(t,new SPCut(end,o,sign))){Line(t);Arc(end,o,sign);break;}
                if(exact)throw new Exception("Фиксированный R нарушает зазор до островка.");
            }
            if(r<=.0001)Line(x);if(r<C.Blend-.0001&&angle>.52)Limited++;
        }
        if(a.Count>0)Line(a[a.Count-1]);
    }
    static int Closest(L q,SPV p,out double dist){
        int best=0;dist=double.MaxValue;
        for(int i=0;i<q.Count;i++){double d=(q[i]-p).Len2;if(d<dist){dist=d;best=i;}}
        dist=Math.Sqrt(dist);return best;
    }
    static L Rotate(L q,int i){
        var a=new L();for(int j=0;j<=q.Count;j++)a.Add(q[(j+i)%q.Count]);return a;
    }
    static L Sample(L q,int n){
        var s=new double[q.Count];for(int i=1;i<q.Count;i++)s[i]=s[i-1]+(q[i]-q[i-1]).Len;
        var a=new L();int k=1;
        for(int j=0;j<=n;j++){
            double d=j*s[s.Length-1]/n;while(k<s.Length-1&&s[k]<d)k++;
            a.Add(q[k-1]+(q[k]-q[k-1])*((d-s[k-1])/Math.Max(1e-10,s[k]-s[k-1])));
        }return a;
    }
    L Morph(L a,L b,double step){
        int n=Math.Max(48,Math.Max(a.Count,b.Count));L x=Sample(a,n),y=Sample(b,n),z=new L();
        // Match in cyclic order. Different perimeter speeds near inside corners
        // must not produce a chord across a protected island.
        int m=Math.Min(420,n),pitch=m+1;
        double limit=Math.Min(4.8*step+.025,Math.Max(C.D,3.2*step));
        double[] old=new double[pitch],cost=new double[pitch];byte[] via=new byte[pitch*pitch];
        for(int j=0;j<=m;j++)old[j]=double.PositiveInfinity;
        for(int i=0;i<=m;i++){
            bool any=false;
            for(int j=0;j<=m;j++){
                double dist=(x[i*n/m]-y[j*n/m]).Len2;
                if(dist>limit*limit){cost[j]=double.PositiveInfinity;continue;}
                double best=i==0&&j==0?0:j==0?double.PositiveInfinity:old[j-1];byte way=0;
                if(old[j]<best){best=old[j];way=1;}
                if(j>0&&cost[j-1]<best){best=cost[j-1];way=2;}
                cost[j]=best+dist;via[i*pitch+j]=way;
                if(!double.IsInfinity(cost[j]))any=true;
            }
            if(!any)return null;
            var swap=old;old=cost;cost=swap;
        }
        if(double.IsInfinity(old[m]))return null;
        int ix=m,iy=m;var seq=new List<int>();
        while(ix>0||iy>0){
            int id=ix*pitch+iy;seq.Add(id);byte w=via[id];if(w!=2)ix--;if(w!=1)iy--;
        }
        z.Add(a[0]);
        int x0=0,y0=0;
        for(int k=seq.Count-1;k>=0;k--){
            int x1=(seq[k]/pitch)*n/m,y1=(seq[k]%pitch)*n/m;
            int count=Math.Max(x1-x0,y1-y0);
            for(int l=1;l<=count;l++){
                double u=x0+(x1-x0)*(double)l/count,v=y0+(y1-y0)*(double)l/count;
                int ii=Math.Min((int)u,n-1),jj=Math.Min((int)v,n-1);
                SPV a0=x[ii]+(x[ii+1]-x[ii])*(u-ii),b0=y[jj]+(y[jj+1]-y[jj])*(v-jj);
                double t=(u+v)/(2*n);SPV p=a0+(b0-a0)*(t*t*(3-2*t));
                if(!S.Edges.Clear(z[z.Count-1],p,guard+.001))return null;
                if((p-z[z.Count-1]).Len>.000001)z.Add(p);
            }
            x0=x1;y0=y1;
        }
        z[z.Count-1]=b[0];return z;
    }
    void BlendLinks(){
        var next=new List<SPCut>();next.Add(Q[0]);
        for(int i=1;i<Q.Count-1;i++){
            if(Q[i].Dir!=0||Q[i+1].Dir!=0){next.Add(Q[i]);continue;}
            SPV p=Q[i].P,u=p-next[next.Count-1].P,v=Q[i+1].P-p;
            double m=Math.Min(u.Len,v.Len)*.44;
            if(m<.025||S.Edges.Dist(p)<guard+.05){next.Add(Q[i]);continue;}
            u=u.Unit();v=v.Unit();
            double a=Math.Atan2(Math.Abs(u.Cross(v)),u.Dot(v));int sign=u.Cross(v)>0?1:-1;
            if(a<.16||a>3.10){next.Add(Q[i]);continue;}
            double t=Math.Tan(a/2),r=Math.Min(C.Blend,Math.Min(.22*C.D,m/t));bool done=false;
            while(r>.01){
                SPV start=p-u*(r*t);var arc=new SPCut(p+v*(r*t),start+u.Left()*(sign*r),sign);
                if(ArcOK(start,arc)){next.Add(new SPCut(start));next.Add(arc);done=true;break;}r*=.5;
            }
            if(!done)next.Add(Q[i]);else if(r<C.Blend-.001)Limited++;
        }
        next.Add(Q[Q.Count-1]);Q=next;
    }
    void General(){
        double start=C.Limit+Margin;
        double step=Math.Min(C.Step,C.D*.4);EffectiveStep=step;
        if(Grid.Max<=start)throw new Exception("Не осталось места для прохода центра фрезы.");
        int n=(int)Math.Floor((Grid.Max-start)/step);
        if(n>500||((double)n+1)*Grid.Count>210000000)throw new Exception("Слишком много витков. Увеличьте шаг или выберите меньшую область.");
        var rows=new List<List<L>>();
        for(int i=0;i<=n;i++){
            var row=Grid.Paths(start+i*step,C.Climb);
            if(i==0&&row.Count==0)throw new Exception("Не найдено доступных контуров.");
            rows.Add(row);Rings+=row.Count;
        }
        // One chain per connected wavefront. Never morph across an island or a split.
        for(int level=n;level>=0;level--){
            var row=rows[level];
            while(row.Count>0){
                double min=double.MaxValue;int pick=0,ix=0;
                for(int i=0;i<row.Count;i++){double d;int k=Closest(row[i],Here,out d);if(d<min){min=d;pick=i;ix=k;}}
                L a=Rotate(row[pick],ix);row.RemoveAt(pick);To(a[0]);Spirals++;
                Round(a,level>0);int lev=level;bool moved=false;
                while(lev>0){
                    int choice=-1,index=-1;double best=step*3.2+.01;
                    for(int i=0;i<rows[lev-1].Count;i++){
                        L test=rows[lev-1][i];
                        if(SPShape.Area(test)*SPShape.Area(a)<=0)continue;
                        double d;int j=Closest(test,Here,out d);
                        if(d<best){best=d;choice=i;index=j;}
                    }
                    if(choice<0)break;
                    L b=Rotate(rows[lev-1][choice],index);L section=Morph(a,b,step);
                    if(section==null)break;
                    Round(section,true);lev--;rows[lev].RemoveAt(choice);a=b;moved=true;
                }
                if(moved&&(lev>0||C.Finish))Round(a,lev>0);
            }
        }
        if(!C.Fixed&&C.Blend>0)BlendLinks();
        // Sweep check in cutter-centre space. Cover omitted medial branches at cutting feed.
        if(Q.Count>1){
            SPTree swept=new SPTree(Trace(.003));
            L misses=Grid.Missed(swept,guard+.002,C.D*.5-.003);
            double reach=C.D*.5-.003;
            foreach(SPV x in misses){
                bool done=false;
                for(int i=Q.Count-1;i>0&&i>=Q.Count-Repairs*12-2;i--){
                    if(Q[i].Dir==0&&new SPEdge(Q[i-1].P,Q[i].P).D2(x)<reach*reach){done=true;break;}
                }
                if(!done){To(x);Repairs++;if(Repairs>500)throw new Exception("Обнаружено слишком много остатков. Уменьшите шаг XY.");}
            }
        }
    }
}

// Only walk down from each view root. The parent of a root in NX is a
// CAMSetup, which cannot be returned by NCGroup.GetParent() as an NCGroup.

internal sealed class SPGroupNode {
    public NCGroup Group;
    public OrientGeometry Mcs;
    public bool ContainsSource;
    public static List<SPGroupNode> Walk(CAMSetup setup,CAMSetup.View view,Op source){
        var nodes=new List<SPGroupNode>();
        var visited=new HashSet<Tag>();
        NCGroup root=setup.GetRoot(view);
        if(root==null)return nodes;
        nodes.Add(new SPGroupNode{Group=root,Mcs=root as OrientGeometry});visited.Add(root.Tag);
        for(int i=0;i<nodes.Count;i++){
            var node=nodes[i];
            foreach(CAMObject member in node.Group.GetMembers()){
                if(member==null)continue;
                if(source!=null&&member.Tag==source.Tag)node.ContainsSource=true;
                NCGroup group=member as NCGroup;
                if(group==null||!visited.Add(group.Tag))continue;
                nodes.Add(new SPGroupNode{Group=group,Mcs=(group as OrientGeometry)??node.Mcs});
            }
        }
        return nodes;
    }
}
internal sealed class SPFrame {
    public Point3d O;public Vector3d X,Y,Z;public double Floor,BodyTop;
    public static double Dot(Vector3d a,Vector3d b){return a.X*b.X+a.Y*b.Y+a.Z*b.Z;}
    public static Vector3d Cross(Vector3d a,Vector3d b){return new Vector3d(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);}
    Vector3d Delta(Point3d p){return new Vector3d(p.X-O.X,p.Y-O.Y,p.Z-O.Z);}
    public SPV XY(Point3d p){return new SPV(Dot(Delta(p),X),Dot(Delta(p),Y));}
    public double Height(Point3d p){return Dot(Delta(p),Z);}
    public Point3d Abs(SPV v,double z){return new Point3d(O.X+X.X*v.X+Y.X*v.Y+Z.X*z,O.Y+X.Y*v.X+Y.Y*v.Y+Z.Y*z,O.Z+X.Z*v.X+Y.Z*v.Y+Z.Z*z);}
    public static OrientGeometry ResolveMcs(Part p,NCGroup g){
        if(g==null)return null;
        foreach(var node in SPGroupNode.Walk(p.CAMSetup,CAMSetup.View.Geometry,null))
            if(node.Group.Tag==g.Tag)return node.Mcs;
        return null;
    }
    public static SPFrame Read(Part p,NCGroup g){
        OrientGeometry m=ResolveMcs(p,g);if(m==null)throw new Exception("Выберите группу геометрии с MCS.");
        var b=p.CAMSetup.CAMGroupCollection.CreateMillOrientGeomBuilder(m);
        try{var f=new SPFrame();var cs=b.Mcs;if(cs==null)throw new Exception("Установу требуется MCS.");
            f.O=cs.Origin;cs.GetDirections(out f.X,out f.Y);f.Z=Cross(f.X,f.Y);
            if(Math.Abs(Dot(f.Z,f.Z)-1)>.000001)throw new Exception("Некорректные оси MCS.");return f;
        }finally{b.Destroy();}
    }
    public SPFrame Copy(){return (SPFrame)MemberwiseClone();}
    public const string Guide="В операции укажите Part Boundaries и Floor. Выберите грань дна с островками или замкнутые контуры. Для внешнего контура используйте Material Side = Inside. Оставьте Blank Boundaries пустыми.";
    public double BoundaryZ;
    void UseFloor(Op op){
        // UF_PARAM_FLOOR carries the smart transform of the native floor.
        Tag tag;UFSession.GetUFSession().Param.AskTagValue(op.Tag,3007,out tag);
        var plane=tag==Tag.Null?null:NXOpen.Utilities.NXObjectManager.Get(tag) as Xform;
        if(plane==null)throw new Exception("Задайте Floor в окне SPIRAL_POCKET.");
        var m=plane.Orientation;Vector3d normal=new Vector3d(m.Zx,m.Zy,m.Zz);
        if(Math.Abs(Math.Abs(Dot(normal,Z))-1)>1e-9)throw new Exception("Плоскость Floor должна быть параллельна XY выбранной MCS.");
        Floor=Height(plane.Origin);
        if(double.IsNaN(Floor)||double.IsInfinity(Floor)||Math.Abs(Floor)>1e6)throw new Exception("Проверьте высоту Floor.");
    }
    static void Topology(List<L> rows){
        if(rows.Count==0)throw new Exception(Guide);
        rows.Sort(delegate(L a,L b){return Math.Abs(SPShape.Area(b)).CompareTo(Math.Abs(SPShape.Area(a)));});
        var seen=new List<SPTree>();var all=new List<SPEdge>();
        int comparisons=0;
        foreach(L row in rows){
            if(row.Count<3||Math.Abs(SPShape.Area(row))<1e-6)throw new Exception("Вырожденная граница.");
            for(int j=0;j<seen.Count;j++)if(seen[j].Inside(row[0])!=(j==0))
                throw new Exception("Нужен один наружный контур. Островки должны лежать внутри и не содержать других контуров.");
            var edges=new List<SPEdge>();int first=all.Count;
            for(int i=0;i<row.Count;i++){
                var seg=new SPEdge(row[i],row[(i+1)%row.Count]);
                for(int j=0;j<all.Count;j++){
                    if(++comparisons>40000000)throw new Exception("Слишком сложные границы. Упростите геометрию.");
                    SPEdge other=all[j];
                    if(j==first+i-1&&i>0||j==first&&i==row.Count-1){
                        if(seg.V.Dot(other.V)<0&&Math.Abs(seg.V.Cross(other.V))<1e-10*seg.V.Len*other.V.Len)
                            throw new Exception("Наложение рёбер Part Boundaries.");
                    }else if(seg.Hit(other,1e-12))throw new Exception("Границы касаются или пересекаются.");
                }
                all.Add(seg);edges.Add(seg);
            }
            seen.Add(new SPTree(edges));
        }
    }
    public SPShape Boundaries(Op op){
        bool old=SPJob.Legacy(op);
        if(!SPJob.Ours(op))throw new Exception(Guide);
        CAMObject g=old?(CAMObject)op.GetParent(CAMSetup.View.Geometry):op;
        var uf=UFSession.GetUFSession();var loops=new List<L>();var bodies=new HashSet<Tag>();
        int count;IntPtr[] rows;uf.Cambnd.AskBoundaries(g.Tag,CamGeomType.CamPart,out count,out rows);
        if(count==0)throw new Exception(old?"Для операции V1.03 проверьте Part Boundaries группы геометрии.":Guide);
        if(rows==null||rows.Length!=count)throw new Exception("Неполные данные Part Boundaries.");
        Floor=double.NaN;BodyTop=double.MinValue;
        foreach(IntPtr row in rows){
            UFCambnd.BoundaryData info;uf.Cambnd.AskBoundaryData(row,out info);
            if(info.boundary_type==CamBoundaryType.CamBoundaryTypeOpen)throw new Exception("Открытая граница Part Boundaries.");
            if(info.plane_type!=1)throw new Exception("Для Part Boundaries выберите автоматическую плоскость по геометрии.");
            int m;IntPtr[] members;uf.Cambnd.AskBoundaryItems(row,out m,out members);
            if(m==0||members==null||m!=members.Length)throw new Exception("Пустая строка Part Boundaries.");
            var chains=new List<L>();
            foreach(IntPtr member in members){
                Tag tag;uf.Cambnd.AskItemEntity(member,out tag);
                if(tag==Tag.Null)throw new Exception("Не найдена исходная геометрия Part Boundaries.");
                var entity=NXOpen.Utilities.NXObjectManager.Get(tag);var edge=entity as Edge;
                if(edge==null&&!(entity is Curve))throw new Exception("Используйте цепочки полных рёбер или кривых в Part Boundaries.");
                if(edge!=null)bodies.Add(edge.GetBody().Tag);
                int n;double[] xyz;
                uf.Modl.AskCurvePoints(tag,.0007,0,0,out n,out xyz);
                L chain=new L();
                for(int k=0;k<n;k++){
                    var p=new Point3d(xyz[k*3],xyz[k*3+1],xyz[k*3+2]);
                    if(double.IsNaN(Floor))Floor=Height(p);
                    if(Math.Abs(Height(p)-Floor)>.001)throw new Exception("Элементы Part Boundaries находятся на разных высотах.");
                    SPV v=XY(p);if(chain.Count==0||(v-chain[chain.Count-1]).Len>.000001)chain.Add(v);
                }
                if(chain.Count<2)throw new Exception("Вырожденное ребро дна.");
                chains.Add(chain);
            }

            while(chains.Count>0){
                L q=chains[0];chains.RemoveAt(0);
                while((q[0]-q[q.Count-1]).Len>.0002){
                    SPV end=q[q.Count-1];int next=-1;bool rev=false;
                    for(int i=0;i<chains.Count;i++){
                        L a=chains[i];bool f=(end-a[0]).Len<=.0002,b=(end-a[a.Count-1]).Len<=.0002;
                        if(f||b){if(next!=-1||f&&b)throw new Exception("Неоднозначный стык границ дна.");next=i;rev=b;}
                    }
                    if(next<0)throw new Exception("Разрыв Part Boundaries. Проверьте, что выбраны целые рёбра и кривые.");
                    L part=chains[next];chains.RemoveAt(next);if(rev)part.Reverse();
                    for(int i=1;i<part.Count;i++)q.Add(part[i]);
                }
                q.RemoveAt(q.Count-1);if(chains.Count!=0||q.Count<3)throw new Exception("Каждая строка Part Boundaries должна задавать один замкнутый контур.");loops.Add(q);
            }
        }
        Topology(loops);BodyTop=BoundaryZ=Floor;
        if(!old)UseFloor(op);
        foreach(Tag tag in bodies){
            double[] box=new double[6];uf.Modl.AskBoundingBox(tag,box);
            for(int i=0;i<8;i++)BodyTop=Math.Max(BodyTop,Height(new Point3d(box[(i&1)*3],box[1+((i>>1)&1)*3],box[2+((i>>2)&1)*3])));
        }
        return new SPShape(loops);
    }
}
internal class SPMotion {
    public SPCut XY;public double Z,Feed;public CamPathMotionType Kind;public bool Helix;
    public SPMotion(SPCut xy,double z,double feed,CamPathMotionType kind,bool helix){XY=xy;Z=z;Feed=feed;Kind=kind;Helix=helix;}
}

internal sealed class SPJob {
    // Per-operation UF_PARAM_TOL_IN_OUT, in mm. Posts can linearize native arcs.
    const double ArcTolerance=.001;
    public Part Part;public NCGroup Program,Method,Geom;public CamTool Tool;public SPFrame Frame;
    public SPPlan Plan;public string Name;
    public double Clearance;public List<SPMotion> Moves=new List<SPMotion>();
    public static double ToolVal(CamTool t,int id){double x;UFSession.GetUFSession().Param.AskDoubleValue(t.Tag,id,out x);return x;}
    public static bool IsMill(CamTool t){
        CamTool.Types kind;CamTool.Subtypes sub;t.GetTypeAndSubtype(out kind,out sub);
        return kind==CamTool.Types.Mill&&(sub==CamTool.Subtypes.Mill5||sub==CamTool.Subtypes.Mill7||sub==CamTool.Subtypes.Mill10);
    }
    public static void CheckTool(CamTool t,SPConfig c){
        if(t==null||!IsMill(t))throw new Exception("Нужна концевая фреза с плоским торцом.");
        int hand;UFSession.GetUFSession().Param.AskIntValue(t.Tag,1042,out hand);
        if(hand!=1)throw new Exception("Требуется праворежущая фреза с вращением CLW.");
        if(Math.Abs(ToolVal(t,1000)-c.D)>.00001||Math.Abs(ToolVal(t,1003))>.000001||Math.Abs(ToolVal(t,1005))>.0001)
            throw new Exception("Проверьте D. В этой версии нужна цилиндрическая фреза с плоским торцом без углового радиуса.");
        if(ToolVal(t,1002)<c.Depth-c.Bottom-.0001)throw new Exception("Длина режущей части меньше глубины фрезерования.");
    }
    void Push(SPCut a,double z,double f,CamPathMotionType kind,bool helix){
        if(Moves.Count>=320000)throw new Exception("Слишком много движений. Проверьте шаг и врезание.");
        Moves.Add(new SPMotion(a,z,f,kind,helix));
    }
    void Line(SPV v,double z,double f,CamPathMotionType kind){Push(new SPCut(v),z,f,kind,false);}
    public void Build(){
        Moves.Clear();SPConfig c=Plan.C;
        double floor=Frame.Floor,top=floor+c.Depth;Clearance=Math.Max(Frame.BodyTop,top)+c.Safe;
        if(double.IsInfinity(Clearance)||double.IsNaN(Clearance)||Clearance-top>10000)throw new Exception("Проверьте безопасную высоту и MCS.");
        double previous=top;int dir=c.Climb?1:-1;
        for(int j=1;j<=c.Levels;j++){
            double z=j==c.Levels?floor+c.Bottom:Math.Max(top-c.Dz*j,floor+c.Bottom);
            SPV e=Plan.Entry,from=Plan.Start;
            Line(from,Clearance,0,CamPathMotionType.Rapid);
            double air=Math.Min(1,c.Safe*.5);
            Line(from,top+air,0,CamPathMotionType.Rapid);
            if(j>1)Line(from,previous+air,c.Plunge,CamPathMotionType.Approach);
            double drop=previous+air-z,slope=Math.Tan(c.Angle*Math.PI/180);
            if(c.Entry==0){
                int turns=(int)Math.Ceiling(drop/(2*Math.PI*c.EntryR*slope));
                if(turns<1||turns>2000)throw new Exception("Слишком много витков врезания. Проверьте параметры.");
                SPV opp=e-(from-e);
                for(int k=1;k<=2*turns;k++)Push(new SPCut((k&1)==1?opp:from,e,dir),previous+air-drop*k/(2*turns),c.Plunge,CamPathMotionType.Engage,true);
                Push(new SPCut(opp,e,dir),z,c.Plunge,CamPathMotionType.Engage,false);
                Push(new SPCut(from,e,dir),z,c.Plunge,CamPathMotionType.Engage,false);
                Line(e,z,c.Plunge,CamPathMotionType.Engage);
            }else if(c.Entry==1){
                int passes=2*(int)Math.Ceiling(drop/(2*c.Run*slope));
                if(passes<2||passes>4000)throw new Exception("Проверьте длину и угол наклонного врезания.");
                SPV other=e+SPV.Ray(c.Az*Math.PI/180)*c.Run;
                for(int k=1;k<=passes;k++)Line((k&1)==1?other:e,previous+air-drop*k/passes,c.Plunge,CamPathMotionType.Engage);
            }else Line(e,z,c.Plunge,CamPathMotionType.Engage);
            for(int k=1;k<Plan.Q.Count;k++)Push(Plan.Q[k],z,c.Feed,CamPathMotionType.Cut,false);
            Line(Plan.Q[Plan.Q.Count-1].P,Clearance,c.Feed,CamPathMotionType.Retract);
            previous=z;
        }
    }

    public double? OverrideZ;public bool Percent;
    public static bool Legacy(Op o){return o is MillUserDefined&&o.HasUserAttribute("QM_SPIRAL",NXObject.AttributeType.Integer,-1)&&o.GetIntegerUserAttribute("QM_SPIRAL",-1)==1;}
    public static bool Ours(Op o){
        return Legacy(o)||(o is PlanarMilling&&o.HasUserAttribute("QM_SPIRAL",NXObject.AttributeType.Integer,-1)&&o.GetIntegerUserAttribute("QM_SPIRAL",-1)==2);
    }
    public static SPJob Load(Part p,Op op){
        if(!Ours(op))throw new Exception("Нужна операция SPIRAL_POCKET.");
        var j=new SPJob{Part=p,Name=op.Name,Tool=op.GetParent(CAMSetup.View.MachineTool) as CamTool,
            Program=op.GetParent(CAMSetup.View.ProgramOrder),Geom=op.GetParent(CAMSetup.View.Geometry),Method=op.GetParent(CAMSetup.View.MachineMethod)};
        if(j.Tool==null)throw new Exception("Назначьте плоскую концевую фрезу.");
        var state=SPState.Read(op,j.Tool);var c=state.C;c.Check();CheckTool(j.Tool,c);
        j.Frame=SPFrame.Read(p,j.Geom);var shape=j.Frame.Boundaries(op);
        j.OverrideZ=state.Floor;j.Percent=state.Percent;
        if(Legacy(op)&&state.Floor.HasValue)j.Frame.Floor=state.Floor.Value;
        j.Plan=new SPPlan(shape,c);j.Build();return j;
    }
    static double[] Pos(Point3d p){return new[]{p.X,p.Y,p.Z};}
    public void Emit(IntPtr id){
        var uf=UFSession.GetUFSession();IntPtr oper,path;
        uf.Udop.AskOper(id,out oper);uf.Oper.AskPath(oper,out path);
        if(path==IntPtr.Zero||Moves.Count==0)throw new Exception("NX не выдал путь.");
        double[] axis={Frame.Z.X,Frame.Z.Y,Frame.Z.Z};double[] prev=null;double z=0;
        double rpm=Plan.C.Rpm;
        uf.Path.InitToolPath(path);
        var spindle=new UFPath.SpindleOn{speed=rpm,maxrpm=rpm,range="",mode=UFPath.SpindleMode.SpindleModeRpm,
            direction=UFPath.Direction.DirectionClockwise,speed_flag=true,maxrpm_flag=true,range_flag=false};
        uf.Path.CreateSpindleOn(path,ref spindle,"");
        foreach(SPMotion m in Moves){
            double[] end=Pos(Frame.Abs(m.XY.P,m.Z));
            var unit=m.Feed>0?UFPath.FeedUnit.FeedUnitPerMinute:UFPath.FeedUnit.FeedUnitNone;
            var type=(UFPath.MotionType)((int)m.Kind);
            if(m.XY.Dir==0){
                var a=new UFPath.LinearMotion{position=end,tool_axis=axis,feed_value=m.Feed,feed_unit=unit,type=type};
                uf.Path.CreateLinearMotion(path,ref a);
            }else{
                double[] center=Pos(Frame.Abs(m.XY.C,z));double r=(m.XY.P-m.XY.C).Len;
                if(m.Helix){
                    var h=new UFPath.HelicalMotion{start=prev,start_tool_axis=axis,end=end,end_tool_axis=axis,arc_axis=axis,arc_center=center,
                        arc_radius=r,tolerance=ArcTolerance,times=.5,feed_value=m.Feed,feed_unit=unit,type=type,material_side=UFPath.Side.SideUndefined,
                        shape=m.XY.Dir>0?UFPath.Shape.ShapeHelicalCcw:UFPath.Shape.ShapeHelicalCw};
                    uf.Path.CreateHelicalMotion(path,ref h);
                }else{
                    var a=new UFPath.CircularMotion{start=prev,start_tool_axis=axis,end=end,end_tool_axis=axis,arc_axis=axis,arc_center=center,
                        arc_radius=r,tolerance=ArcTolerance,feed_value=m.Feed,feed_unit=unit,type=type,material_side=UFPath.Side.SideUndefined,
                        shape=m.XY.Dir>0?UFPath.Shape.ShapeCircularCcw:UFPath.Shape.ShapeCircularCw};
                    uf.Path.CreateCircularMotion(path,ref a);
                }
            }
            prev=end;z=m.Z;
        }
        uf.Path.EndToolPath(path);
    }
    static void Spindle(NXOpen.CAM.Path path,double rpm){
        path.AppendUde("spindle");
        using(var first=path.GetLastEvent()){
        var ud=path.GetUde(first);
        ud.GetParameter("command_status").OptionText="Active";
        ud.GetParameter("spindle_mode").OptionText="RPM";
        ud.GetParameter("spindle_direction").OptionText="CLW";
        ud.GetParameter("spindle_speed").ParameterActive=true;
        ud.GetParameter("spindle_speed").DoubleValue=rpm;
        ud.GetParameter("spindle_maximum_rpm").ParameterActive=true;
        ud.GetParameter("spindle_maximum_rpm").DoubleValue=rpm;
        path.SetUde(first,ud);
        }
    }
    static bool Metadata(CamPathToolpathEventType type){
        return type==CamPathToolpathEventType.Marker||type==CamPathToolpathEventType.LevelMarker||type==CamPathToolpathEventType.System;
    }
    // EmptyPath also erases the NX level/system markers needed by the NEXT Generate.
    // Event numbers are one-based. Work backwards, leaving the NX markers in order.
    static void Strip(NXOpen.CAM.Path path,bool discard){
        bool extra=false;
        for(int i=path.NumberOfToolpathEvents;i>=1;i--){
            CamPathMotionType motion;CamPathMotionShapeType shape;
            if(path.IsToolpathEventAMotion(i,out motion,out shape))path.DeleteOneEvent(i);
            else if(!Metadata(path.GetToolpathEventType(i))){
                if(discard)path.DeleteOneEvent(i);
                else extra=true;
            }
        }
        if(extra)throw new Exception("В пути есть дополнительные команды. Уберите UDE и нестандартные события из операции.");
    }
    public static void Discard(Op op){
        var path=op.GetPath();
        if(path==null)throw new Exception("NX не вернул путь для очистки.");
        try{Strip(path,true);}
        finally{op.SavePath(path);}
        var read=op.GetPath();
        if(read==null)throw new Exception("Не удалось проверить очистку пути.");
        try{
            for(int i=1;i<=read.NumberOfToolpathEvents;i++)
                if(!Metadata(read.GetToolpathEventType(i)))throw new Exception("Остались события помимо маркеров NX.");
        }finally{op.SavePath(read);}
    }
    public void Write(Op op){
        var c=Plan.C;
        var path=op.GetPath();
        if(path==null||Moves.Count==0)throw new Exception("NX не выдал путь для записи.");
        try{
            Strip(path,false);
            Spindle(path,c.Rpm);
            double previousZ=Moves[0].Z;
            foreach(SPMotion m in Moves){
                using(PathLinearMotion data=m.Helix?(PathLinearMotion)path.NewPathHelixMotion():m.XY.Dir!=0?(PathLinearMotion)path.NewPathCircularMotion():path.NewPathLinearMotion()){
                    data.EndPoint=Frame.Abs(m.XY.P,m.Z);data.ToolAxis=Frame.Z;data.MotionType=m.Kind;
                    if(m.Feed>0){data.IsCustomFeedrate=true;data.SetFeedrate(m.Feed,CamPathFeedUnitType.PerMinute);}
                    if(m.XY.Dir==0)path.AppendLinearMotion(data);
                    else{
                        var a=(PathCircularMotion)data;
                        a.ArcCenter=Frame.Abs(m.XY.C,previousZ);a.ArcRadius=(m.XY.P-m.XY.C).Len;a.ArcAxis=Frame.Z;
                        a.Direction=m.XY.Dir>0?CamPathDir.Counterclockwise:CamPathDir.Clockwise;
                        if(m.Helix){var h=(PathHelixMotion)a;h.NumberOfRevolutions=.5;path.AppendHelixMotion(h);}
                        else path.AppendCircularMotion(a);
                    }
                }
                previousZ=m.Z;
            }
        }finally{op.SavePath(path);}
    }
    public void Verify(Op op){
        double[] tol=new double[2];
        UFSession.GetUFSession().Param.Ask2dValue(op.Tag,109,tol);
        if(Math.Abs(tol[0]-ArcTolerance)>1e-8||Math.Abs(tol[1]-ArcTolerance)>1e-8)
            throw new Exception("NX не подтвердил допуски дуг. Проверьте параметры операции.");
        var read=op.GetPath();PathEvent ev=null;
        try{
            int prefix=read.NumberOfToolpathEvents-Moves.Count;
            bool old=Legacy(op);
            if(old?prefix!=0:prefix<1)throw new Exception("NX изменил количество движений.");
            ev=read.GetFirstEvent();
            if(!old){
                for(int i=1;i<prefix;i++){
                    if(!Metadata(read.GetToolpathEventType(ev)))throw new Exception("Обнаружены посторонние команды перед спиралью.");
                    PathEvent tmp=ev;ev=tmp.GetNext();tmp.Dispose();
                }
                string key;
                if(!read.IsToolpathEventUde(ev,out key)||!String.Equals(key,"spindle",StringComparison.OrdinalIgnoreCase))throw new Exception("Нет команды оборотов спирали. Проверьте подключение DLL.");
                var spindle=read.GetUde(ev);
                if(Math.Abs(spindle.GetParameter("spindle_speed").DoubleValue-Plan.C.Rpm)>.0001||
                   spindle.GetParameter("spindle_direction").OptionText!="CLW")throw new Exception("Проверьте обороты и направление шпинделя.");
                PathEvent first=ev;ev=first.GetNext();first.Dispose();
            }
            int k=0;
            foreach(SPMotion m in Moves){
                if(k++>0){
                    PathEvent prev=ev;
                    ev=prev.GetNext();prev.Dispose();
                }
                CamPathMotionType type;CamPathMotionShapeType form;
                if(!read.IsToolpathEventAMotion(ev,out type,out form)||type!=m.Kind||
                   form!=(m.Helix?CamPathMotionShapeType.Helical:m.XY.Dir!=0?CamPathMotionShapeType.Circular:CamPathMotionShapeType.Linear))
                    throw new Exception("NX изменил тип движения "+m.Kind+" / "+type+" / "+form);
                using(PathLinearMotion data=m.Helix?(PathLinearMotion)read.GetHelixMotion(ev):m.XY.Dir!=0?(PathLinearMotion)read.GetCircularMotion(ev):read.GetLinearMotion(ev)){
                    Point3d p=data.EndPoint;double feed;CamPathFeedUnitType unit;data.GetFeedrate(out feed,out unit);
                    if((Frame.XY(p)-m.XY.P).Len>.0001||Math.Abs(Frame.Height(p)-m.Z)>.0001||
                       (m.Feed>0&&(Math.Abs(feed-m.Feed)>.001||unit!=CamPathFeedUnitType.PerMinute)))
                        throw new Exception("Проверка координат или подачи после записи не пройдена.");
                    if(m.XY.Dir!=0){
                        var a=(PathCircularMotion)data;
                        if(a.Direction!=(m.XY.Dir>0?CamPathDir.Counterclockwise:CamPathDir.Clockwise)||
                            (Frame.XY(a.ArcCenter)-m.XY.C).Len>.0001||Math.Abs(a.ArcRadius-(m.XY.P-m.XY.C).Len)>.0001)
                            throw new Exception("NX изменил параметры дуги.");
                    }
                }
            }
        }finally{try{if(ev!=null)ev.Dispose();}finally{op.SavePath(read);}}
    }
    string stage="Проверка условий",rollback="";
    public string Summary(bool created){
        var t=new StringBuilder();var c=Plan.C;
        t.AppendLine(created?"Операция "+Name+" готова. Пересчёт через Generate.":"Запись операции не подтверждена.");
        t.AppendLine("Этап — "+stage);
        if(rollback!="")t.AppendLine(rollback);
        t.AppendLine("Программа "+Program.Name+"   ·   Метод "+Method.Name+"   ·   Геометрия "+Geom.Name);
        t.AppendLine("Инструмент "+Tool.Name+"   ·   Ø"+c.D+" мм   ·   "+(c.Climb?"Попутное":"Встречное"));
        t.AppendLine((Plan.Kind==1?"Спираль Архимеда":Plan.Kind==2?"Прямоугольная спираль":"По контуру")+
            "   ·   Границ "+Plan.S.Loops.Count+"   ·   Участков "+Plan.Spirals+"   ·   Движений "+Moves.Count);
        t.AppendLine("Z в MCS   ·   Верх "+(Frame.Floor+c.Depth).ToString("0.####")+"   ·   Дно с припуском "+
            (Frame.Floor+c.Bottom).ToString("0.####")+"   ·   Отвод "+Clearance.ToString("0.####"));
        t.AppendLine("Шаг Z "+c.Dz+" мм   ·   Слоёв "+c.Levels+"   ·   Шаг XY "+Plan.EffectiveStep.ToString("0.####")+" мм (задан "+c.Step.ToString("0.####")+")");
        t.AppendLine("Припуск на стенку "+c.Side+" мм   ·   На дно "+c.Bottom+" мм   ·   Обход стенки "+(c.Finish?"включён":"выключен"));
        if(Plan.Kind!=1)t.AppendLine("R в XY "+c.Blend+" мм   ·   "+(c.Fixed?"Фиксированный":"Адаптивный")+
            (Plan.Limited>0?"   ·   Часть радиусов уменьшена":""));
        t.AppendLine(new[]{"Винтовое, центр","Наклонное, начало","Вертикальное, начало"}[c.Entry]+
            " XY в MCS   "+Plan.Entry+"   ·   "+(c.Pick.HasValue?"Выбрано вручную":"Авто"));
        if(c.Entry!=2)t.AppendLine((c.Entry==0?"Радиус винта "+c.EntryR:"Длина хода "+c.Run)+" мм   ·   Наклон "+c.Angle+"°   ·   Азимут "+c.Az+"°");
        t.AppendLine("S "+c.Rpm+" об/мин   ·   F "+c.Feed+" мм/мин   ·   На входе "+c.Plunge+" мм/мин");
        if(created)t.AppendLine("Траектория проверена. Допуски внутрь и наружу по "+ArcTolerance+" мм.");
        t.AppendLine("Программного сохранения детали нет. После изменений проверьте Part Boundaries и запустите Generate.");
        t.Append("Перед выводом УП проверьте в NX съём материала, остатки, переходы и столкновения с деталью, оправкой и оснасткой.");
        return t.ToString();
    }
    public void SaveParameters(Op op){
        var c=Plan.C;var uf=UFSession.GetUFSession();
        new SPState{C=c,Floor=Legacy(op)?OverrideZ:null,Percent=Percent}.Save(op);
        uf.Param.SetIntValue(op.Tag,4008,0);uf.Param.SetDoubleValue(op.Tag,4005,c.Rpm);uf.Param.SetIntValue(op.Tag,4013,1);
        uf.Param.SetDoubleValue(op.Tag,4012,c.Rpm);uf.Param.SetIntValue(op.Tag,4015,1);
        uf.Param.Set2dValue(op.Tag,109,new double[]{ArcTolerance,ArcTolerance});
    }
    public Op Apply(Op existing,bool fromDialog){
        var s=Session.GetSession();var setup=Part.CAMSetup;var c=Plan.C;
        if(Moves.Count==0||s.Parts.Work.Tag!=Part.Tag)throw new Exception("Обновите расчёт.");
        CheckTool(Tool,c);
        if(!Ours(existing))throw new Exception("Выберите SPIRAL_POCKET.");
        Name=existing.Name;
        stage="Параметры "+Name;
        var mark=s.SetUndoMark(fromDialog?Session.MarkVisibility.Invisible:Session.MarkVisibility.Visible,NX_Spiral_Pocket.Title+" · "+Name);
        try{
            Op op=existing;
            if(setup.IsToolPathLocked(op))throw new Exception("Снимите блокировку пути в NX, чтобы изменить операцию.");
            if(!Ours(op)||op.GetParent(CAMSetup.View.MachineTool).Tag!=Tool.Tag||op.GetParent(CAMSetup.View.Geometry).Tag!=Geom.Tag||
               op.GetParent(CAMSetup.View.ProgramOrder).Tag!=Program.Tag||op.GetParent(CAMSetup.View.MachineMethod).Tag!=Method.Tag)
                throw new Exception("Проверьте тип операции и её родительские группы.");
            if(!Legacy(op)){
                var b=setup.CAMOperationCollection.CreatePlanarMillingBuilder(op);
                try{
                    if(b.PostToolPathExit!="QM_SPIRAL_PLANAR")throw new Exception("В операции отсутствует PostToolPathExit QM_SPIRAL_PLANAR.");
                }finally{b.Destroy();}
            }
            SaveParameters(op);
            if(Legacy(op))((MillUserDefined)op).SetStatusToRegenerate();
            else if(op.AskPathExists())setup.DeleteToolPath(new CAMObject[]{op});
            if(fromDialog){s.DeleteUndoMark(mark,null);return op;}
            stage="Generate";
            setup.GenerateToolPath(new CAMObject[]{op});
            if(!op.AskPathExists()||setup.IsToolPathLocked(op)||op.GetStatus()==CAMObject.Status.Regen)
                throw new Exception("NX не подтвердил пересчёт.");
            stage="Чтение движений";Verify(op);stage="Проверка завершена";return op;
        }catch(Exception ex){
            rollback="Откат не подтверждён. Проверьте дерево CAM.";
            try{s.UndoToMark(mark,null);s.DeleteUndoMark(mark,null);rollback="Изменения отменены.";}
            catch(Exception fail){throw new AggregateException("Проверьте результат отмены в CAM.",ex,fail);}
            throw;
        }
    }
}

// Stable schema, in mm and local MCS. No transient NX object tags in saved parameters.

internal sealed class SPState {
    public SPConfig C;public double? Floor;public bool Percent;
    const string Key="QM_SP_";
    public static bool Present(Op op){return op!=null&&op.HasUserAttribute(Key+"VERSION",NXObject.AttributeType.Integer,-1);}
    static double Number(Op op,string id){
        double v=op.GetRealUserAttribute(Key+id,-1);
        if(double.IsNaN(v)||double.IsInfinity(v)||Math.Abs(v)>1e6)throw new Exception("Проверьте параметр "+id+".");return v;
    }
    static int Index(Op op,string id,int max){
        int n=op.GetIntegerUserAttribute(Key+id,-1);
        if(n<0||n>max)throw new Exception("Проверьте параметр "+id+".");return n;
    }
    public static SPState Read(Op o,CamTool t){
        if(!Present(o)||Index(o,"VERSION",1)!=1)throw new Exception("Выделите SPIRAL_POCKET в навигаторе и запустите NX_Spiral_Pocket.cs для настройки.");
        var a=new SPState();var c=a.C=new SPConfig();
        c.D=SPJob.ToolVal(t,1000);
        c.Mode=Index(o,"MODE",3);c.Entry=Index(o,"ENTRY",2);
        c.Climb=Index(o,"CLIMB",1)>0;c.Fixed=Index(o,"FIXED",1)>0;c.Finish=Index(o,"FINISH",1)>0;
        a.Percent=Index(o,"PCT",1)>0;
        c.Step=Number(o,"STEP")*(a.Percent?c.D/100:1);
        c.Depth=Number(o,"DEPTH");c.Dz=Number(o,"DZ");c.Bottom=Number(o,"BOTTOM");c.Side=Number(o,"SIDE");
        c.Feed=Number(o,"FEED");c.Plunge=Number(o,"PLUNGE");c.Rpm=Number(o,"RPM");c.Safe=Number(o,"SAFE");
        c.Blend=Number(o,"BLEND");c.Angle=Number(o,"ANGLE");c.EntryR=Number(o,"R");c.Run=Number(o,"RUN");c.Az=Number(o,"AZ");
        if(Index(o,"MANUAL",1)>0)c.Pick=new SPV(Number(o,"X"),Number(o,"Y"));
        if(Index(o,"OVERRIDE_Z",1)>0)a.Floor=Number(o,"FLOOR");
        return a;
    }
    public void Save(Op o){
        var c=C;
        Action<string,int> flag=delegate(string k,int v){o.SetUserAttribute(Key+k,-1,v,Update.Option.Now);};
        Action<string,double> put=delegate(string k,double v){o.SetUserAttribute(Key+k,-1,v,Update.Option.Now);};
        flag("MODE",c.Mode);flag("ENTRY",c.Entry);flag("CLIMB",c.Climb?1:0);flag("FIXED",c.Fixed?1:0);flag("FINISH",c.Finish?1:0);
        flag("PCT",Percent?1:0);put("STEP",Percent?100*c.Step/c.D:c.Step);
        put("DEPTH",c.Depth);put("DZ",c.Dz);put("BOTTOM",c.Bottom);put("SIDE",c.Side);
        put("FEED",c.Feed);put("PLUNGE",c.Plunge);put("RPM",c.Rpm);put("SAFE",c.Safe);
        put("BLEND",c.Blend);put("ANGLE",c.Angle);put("R",c.EntryR);put("RUN",c.Run);put("AZ",c.Az);
        flag("MANUAL",c.Pick.HasValue?1:0);put("X",c.Pick.GetValueOrDefault().X);put("Y",c.Pick.GetValueOrDefault().Y);
        flag("OVERRIDE_Z",Floor.HasValue?1:0);put("FLOOR",Floor.GetValueOrDefault());flag("VERSION",1);
    }
}

// In-memory Win32 dialog. No DLX, external runtimes, settings or temporary files.

internal sealed class SPForm {
    const string U="user32.dll",G="gdi32.dll";
    static readonly IntPtr Zero=IntPtr.Zero;
    delegate IntPtr DialogProc(IntPtr h,uint msg,IntPtr wp,IntPtr lp);
    [StructLayout(LayoutKind.Sequential)] struct PT {public int x,y; public PT(int u,int v){x=u;y=v;}}
    [StructLayout(LayoutKind.Sequential)] struct Rect {public int l,t,r,b; public Rect(int x,int y,int w,int h){l=x;t=y;r=x+w;b=y+h;}}
    [StructLayout(LayoutKind.Sequential)] struct Item {public uint type,id,index,action,state; public IntPtr child,dc;public Rect area;public IntPtr data;}
    [StructLayout(LayoutKind.Sequential)] struct Monitor {public int cb;public Rect bounds,work;public uint flags;}
    [DllImport(U,CharSet=CharSet.Unicode,SetLastError=true)]static extern IntPtr DialogBoxIndirectParamW(IntPtr module,IntPtr dlg,IntPtr owner,DialogProc proc,IntPtr arg);
    [DllImport(U)]static extern bool EndDialog(IntPtr win,IntPtr result);
    [DllImport(U,CharSet=CharSet.Unicode,SetLastError=true)]static extern IntPtr CreateWindowExW(uint ex,string cls,string text,uint style,int x,int y,int w,int h,IntPtr par,IntPtr id,IntPtr mod,IntPtr param);
    [DllImport(U,CharSet=CharSet.Unicode)]static extern bool SetWindowTextW(IntPtr h,string value);
    [DllImport(U,CharSet=CharSet.Unicode)]static extern int GetWindowTextW(IntPtr h,StringBuilder b,int n);
    [DllImport(U,CharSet=CharSet.Unicode)]static extern IntPtr SendMessageW(IntPtr h,uint msg,IntPtr wp,IntPtr lp);
    [DllImport(U,CharSet=CharSet.Unicode,EntryPoint="SendMessageW")]static extern IntPtr SendText(IntPtr h,uint msg,IntPtr wp,string text);
    [DllImport(U)]static extern bool EnableWindow(IntPtr h,bool on);
    [DllImport(U)]static extern bool InvalidateRect(IntPtr h,IntPtr rect,bool erase);
    [DllImport(U)]static extern bool UpdateWindow(IntPtr h);
    [DllImport(U)]static extern IntPtr MonitorFromWindow(IntPtr h,uint flag);
    [DllImport(U)]static extern bool GetMonitorInfoW(IntPtr h,ref Monitor mon);
    [DllImport(U)]static extern bool AdjustWindowRectEx(ref Rect r,uint style,bool menu,uint ex);
    [DllImport(U)]static extern bool SetWindowPos(IntPtr h,IntPtr ins,int x,int y,int w,int ht,uint flags);
    [DllImport(U)]static extern int FillRect(IntPtr dc,ref Rect rect,IntPtr brush);
    [DllImport(U,CharSet=CharSet.Unicode)]static extern int DrawTextW(IntPtr dc,string text,int n,ref Rect rect,uint flags);
    [DllImport(U)]static extern IntPtr GetDC(IntPtr h);
    [DllImport(U)]static extern int ReleaseDC(IntPtr h,IntPtr dc);
    [DllImport(G)]static extern int GetDeviceCaps(IntPtr h,int index);
    [DllImport(G,CharSet=CharSet.Unicode)]static extern IntPtr CreateFontW(int ht,int w,int esc,int orient,int weight,uint italic,uint under,uint strike,uint charset,uint output,uint clip,uint quality,uint pitch,string face);
    [DllImport(G)]static extern IntPtr CreateSolidBrush(int rgb);
    [DllImport(G)]static extern IntPtr CreatePen(int style,int width,int rgb);
    [DllImport(G)]static extern bool DeleteObject(IntPtr o);
    [DllImport(G)]static extern IntPtr SelectObject(IntPtr h,IntPtr o);
    [DllImport(G)]static extern int SetTextColor(IntPtr h,int color);
    [DllImport(G)]static extern int SetBkMode(IntPtr h,int mode);
    [DllImport(G)]static extern int SetPolyFillMode(IntPtr h,int mode);
    [DllImport(G)]static extern bool PolyPolygon(IntPtr h,PT[] pts,int[] sizes,int count);
    [DllImport(G)]static extern bool Polyline(IntPtr h,PT[] pts,int count);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern IntPtr GetModuleHandleW(string file);
    static int Rgb(int r,int g,int b){return r|(g<<8)|(b<<16);}
    static int ink=Rgb(27,48,70),muted=Rgb(74,95,115),blue=Rgb(0,103,164),orange=Rgb(198,70,12);
    const uint DialogStyle=0x80c80080;
    Part part;Op editing;bool inside,legacy;internal SPJob Submitted;Point3d? entry;SPFrame frame;SPShape shape;SPJob approved;
    Dictionary<int,IntPtr> ct=new Dictionary<int,IntPtr>();
    Dictionary<int,string> values=new Dictionary<int,string>();
    Dictionary<int,int> indices=new Dictionary<int,int>();
    Dictionary<int,List<NCGroup>> groups=new Dictionary<int,List<NCGroup>>();
    List<IntPtr> resources=new List<IntPtr>();
    IntPtr owner,form,module,font,bold,white,field;double scale;
    bool ready,finish=true,bad;string issue="";Exception failure;
    string report,caption,diagnostic="";
    SPForm(string title,string content){
        module=GetModuleHandleW(null);caption=title;
        report=(title+Environment.NewLine+Environment.NewLine+content).Replace("\r\n","\n").Replace("\n","\r\n");
    }
    internal static void Report(IntPtr parent,string title,string content){new SPForm(title,content).Show(parent);}
    void Error(string where,Exception ex){
        diagnostic="Этап — "+where+Environment.NewLine+
            (frame!=null?"Дно Z "+frame.Floor.ToString("0.####")+"   ·   Вход XY "+(entry.HasValue?frame.XY(entry.Value).ToString():"Авто")+Environment.NewLine:"")+
            "Геометрия "+(Group(13)==null?"не выбрана":Group(13).Name)+"   ·   Фреза "+Group(14).Name+Environment.NewLine+
            "Глубина "+values[31]+"   ·   Шаг Z "+values[32]+"   ·   XY "+values[30]+(indices[17]==0?"% D":" мм")+"   ·   R "+values[33]+Environment.NewLine+
            new[]{"Винтовое","Наклонное","Вертикальное"}[indices[19]]+"   ·   R винта "+values[37]+
            "   ·   Угол "+values[38]+"   ·   Длина "+values[39]+"   ·   Азимут "+values[40]+Environment.NewLine+NX_Spiral_Pocket.Details(ex);
    }
    public SPForm(Part p,Op source,bool userParams){
        if(!SPJob.Ours(source))throw new Exception("Выберите SPIRAL_POCKET.");
        editing=source;inside=userParams;legacy=SPJob.Legacy(source);
        part=p;module=GetModuleHandleW(null);
        AddParent(11,CAMSetup.View.ProgramOrder);AddParent(12,CAMSetup.View.MachineMethod);
        AddParent(13,CAMSetup.View.Geometry);AddParent(14,CAMSetup.View.MachineTool);
        RefreshShape();
        if(SPState.Present(editing)){
            var a=SPState.Read(editing,(CamTool)Group(14));var c=a.C;
            finish=c.Finish;indices[15]=c.Mode;indices[16]=c.Climb?0:1;indices[17]=a.Percent?0:1;indices[18]=c.Fixed?1:0;indices[19]=c.Entry;
            double[] nums={a.Percent?100*c.Step/c.D:c.Step,c.Depth,c.Dz,c.Blend,c.Safe,c.Side,c.Bottom,c.EntryR,c.Angle,c.Run,c.Az,c.Rpm,c.Feed,c.Plunge};
            for(int i=0;i<nums.Length;i++)values[30+i]=Format(nums[i]);
            if(c.Entry!=0)values.Remove(37);if(c.Entry==2)values.Remove(38);if(c.Entry!=1)values.Remove(39);
            if(legacy&&a.Floor.HasValue)values[44]=Format(a.Floor.Value);
            if(c.Pick.HasValue)entry=frame.Abs(c.Pick.Value,frame.Floor);
        }
    }
    static string Format(double v){return v.ToString("0.############",CultureInfo.InvariantCulture);}
    void AddParent(int id,CAMSetup.View view){
        NCGroup g=editing.GetParent(view);
        if(g==null)throw new Exception("Назначьте группы для SPIRAL_POCKET.");
        if(id==14&&(!(g is CamTool)||!SPJob.IsMill((CamTool)g)))throw new Exception("Назначьте концевую фрезу.");
        groups[id]=new List<NCGroup>{g};indices[id]=0;
    }
    NCGroup Group(int id){return groups[id][indices.ContainsKey(id)?indices[id]:0];}
    IntPtr Keep(IntPtr h){if(h==Zero)throw new Exception("Не удалось создать элементы окна.");resources.Add(h);return h;}
    int Px(int v){return (int)Math.Round(scale*v);}
    IntPtr Send(int id,uint msg,int a){return SendMessageW(ct[id],msg,(IntPtr)a,Zero);}
    void Set(int id,string s){SetWindowTextW(ct[id],s);}
    string Read(int id){var b=new StringBuilder(144);GetWindowTextW(ct[id],b,b.Capacity);return b.ToString();}
    void Child(int id,string type,string text,int x,int y,int w,int ht,uint style,bool head){
        IntPtr h=CreateWindowExW(type=="EDIT"?0x200u:0u,type,text,0x50000000u|style,Px(x),Px(y),Px(w),Px(ht),form,(IntPtr)id,module,Zero);
        if(h==Zero)throw new Exception("Ошибка элемента окна "+id+".");
        if(id>0)ct[id]=h;SendMessageW(h,0x30,head?bold:font,(IntPtr)1);
    }
    void Label(int x,int y,int w,string s){Child(0,"STATIC",s,x,y,w,20,0x80,false);}
    void Head(int x,int y,string s){Child(0,"STATIC",s,x,y,422,30,0x80,true);}
    void Button(int id,int x,int y,int w,string s){Child(id,"BUTTON",s,x,y,w,34,0x10000u|(id==6?1u:0u),false);}
    void Field(int id,int x,int y,int w,string title,string initial){
        Label(x,y,w,title);if(!values.ContainsKey(id))values[id]=initial;Child(id,"EDIT",values[id],x,y+21,w,27,0x10080,false);
    }
    void Combo(int id,int x,int y,int w,string caption,params string[] opts){
        Label(x,y,w,caption);Child(id,"COMBOBOX","",x,y+20,w,250,0x210203,false);
        if(groups.ContainsKey(id)){
            foreach(var g in groups[id]){
                string text=g==null?"Выберите группу с MCS…":g.Name;if(id==14)text="Ø"+SPJob.ToolVal((CamTool)g,1000).ToString("0.###")+"   "+text;
                SendText(ct[id],0x143,Zero,text);
            }
        }else foreach(string text in opts)SendText(ct[id],0x143,Zero,text);
        if(!indices.ContainsKey(id))indices[id]=0;
        Send(id,0x14e,indices[id]);Send(id,0x160,Px(Math.Max(w,250)));
    }
    void Init(){
        ready=false;ct.Clear();SetWindowTextW(form,NX_Spiral_Pocket.Title);
        Monitor m=new Monitor();m.cb=Marshal.SizeOf(typeof(Monitor));
        if(!GetMonitorInfoW(MonitorFromWindow(owner,1),ref m))throw new Exception("Не определён рабочий монитор.");
        int w=m.work.r-m.work.l,h=m.work.b-m.work.t;IntPtr dc=GetDC(form);
        try{scale=Math.Min(Math.Max(1,GetDeviceCaps(dc,88)/96.0),Math.Min((w-26)/1040.0,(h-58)/708.0));}finally{ReleaseDC(form,dc);}
        Rect box=new Rect(0,0,Px(report==null?1040:860),Px(report==null?708:526));AdjustWindowRectEx(ref box,DialogStyle,false,0);
        int cx=box.r-box.l,cy=box.b-box.t;
        SetWindowPos(form,Zero,m.work.l+(w-cx)/2,m.work.t+(h-cy)/2,cx,cy,4);
        font=Keep(CreateFontW(-Px(15),0,0,0,400,0,0,0,1,0,0,5,0,"Segoe UI"));
        bold=Keep(CreateFontW(-Px(19),0,0,0,600,0,0,0,1,0,0,5,0,"Segoe UI"));
        white=Keep(CreateSolidBrush(Rgb(255,255,255)));field=Keep(CreateSolidBrush(Rgb(238,244,248)));
        if(report!=null){
            SetWindowTextW(form,caption);
            Child(90,"EDIT","",18,16,824,443,0x210844,false);
            Send(90,0xC5,Math.Max(65535,report.Length+1));Set(90,report);
            Button(91,18,475,212,"Копировать всё");Button(2,672,475,170,"Закрыть");
            ready=true;return;
        }
        Head(19,13,"Геометрия и инструмент");
        if(legacy){Field(44,18,39,102,"Дно Z, MCS","");Button(3,130,53,104,"По контуру");}
        else{Field(44,18,39,216,"Floor · Z дна в MCS",Format(frame.Floor));Send(44,0xcf,1);}
        if(inside&&!legacy)Label(246,59,218,editing.Name);
        else Button(4,246,53,218,"Верх по точке…");
        Combo(11,18,89,216,"Программа");Combo(12,246,89,218,"Метод");
        Combo(13,18,143,216,"Геометрия · MCS");Combo(14,246,143,218,"Фреза");
        Head(19,203,"Траектория");
        Combo(15,18,235,216,"Форма","Авто","Круг · Архимед","Квадрат / прямоугольник","По контуру с островками");
        Combo(16,246,235,218,"Фрезерование","Попутное","Встречное");
        Field(30,18,289,102,"Шаг XY","25");Combo(17,130,289,104,"Единицы","% D","мм");
        Field(31,246,289,104,"Глубина, мм","");Field(32,360,289,104,"Шаг Z, мм","1");
        Field(33,18,344,102,"R в XY, мм","3");Combo(18,130,344,146,"Скругления","Адаптивные","Фиксированные");
        Field(34,286,344,178,"Зазор над телом, мм","10");
        Field(35,18,399,102,"Стенка, мм","0");Field(36,130,399,104,"Дно, мм","0");
        Child(21,"BUTTON","Обход стенки в конце",246,414,220,33,0x10003,false);Send(21,0xf1,finish?1:0);
        Head(19,459,"Врезание и режимы");
        Combo(19,18,493,216,"Тип врезания","Винтовое","Наклонное · зигзаг","Вертикальное");
        if(inside&&!legacy)Label(246,514,138,"XY в MCS, мм");
        else Button(5,246,507,138,"Точка в NX…");
        Button(7,392,507,72,"Авто");
        Child(51,"STATIC","",18,551,212,22,0x80,false);
        for(int n=45;n<=46;n++){
            int x=n==45?246:360;Label(x,551,20,n==45?"X":"Y");
            if(!values.ContainsKey(n))values[n]=entry.HasValue?Format(n==45?frame.XY(entry.Value).X:frame.XY(entry.Value).Y):"";
            Child(n,"EDIT",values[n],x+18,547,86,27,0x10080,false);
        }
        Field(37,18,576,102,"R винта, мм","2");Field(38,130,576,104,"Наклон, °","2");
        Field(39,246,576,104,"Длина, мм","6");Field(40,360,576,104,"Азимут, °","0");
        Field(41,18,636,141,"S, об/мин","");Field(42,170,636,141,"F, мм/мин","");Field(43,322,636,142,"F входа, мм/мин","");
        Head(496,13,"Траектория в XY");
        Label(496,48,525,"Синий — путь центра      ·      Оранжевый — вход и остаток");
        Child(50,"STATIC","",496,80,524,344,13,false);
        Child(52,"STATIC","",496,440,524,92,0x80,false);
        Child(53,"STATIC","",496,536,524,73,0x80,false);
        Button(9,496,610,163,"Отчёт…");ShowReportButton(false);
        Button(6,496,650,163,"Рассчитать");Button(8,670,650,212,inside?(legacy?"Сохранить":"Построить спираль"):"Пересчитать");Button(2,893,650,127,"Отмена");
        if(editing!=null)for(int id=11;id<=14;id++)EnableWindow(ct[id],false);
        ready=true;Stale();if(issue.Length!=0){Status(issue,true);issue="";}
    }
    [DllImport(U,EntryPoint="ShowWindow")]static extern bool DisplayChild(IntPtr h,int command);
    void ShowReportButton(bool visible){DisplayChild(ct[9],visible?5:0);}
    void Status(string msg,bool error){bad=error;Set(53,msg);ShowReportButton(error&&diagnostic.Length>0);InvalidateRect(ct[53],Zero,true);}
    void Stale(){
        approved=null;EnableWindow(ct[8],false);int n=indices[19];
        EnableWindow(ct[37],n==0);EnableWindow(ct[38],n!=2);EnableWindow(ct[39],n==1);EnableWindow(ct[40],n!=2);
        EnableWindow(ct[33],indices[15]!=1);EnableWindow(ct[18],indices[15]!=1);
        string label=n==0?"Центр винта":"Начало врезания";
        Set(51,label+(Read(45).Trim()==""&&Read(46).Trim()==""?" · Авто":" · MCS"));
        Set(52,shape==null?SPFrame.Guide:"Part Boundaries   ·   Контуров "+shape.Loops.Count+"   ·   Z границ "+Format(frame.BoundaryZ)+Environment.NewLine+
            (legacy?"«Дно Z» по умолчанию совпадает с плоскостью контура. ":"Высоту дна задаёт Floor в операции. ")+
            "Укажите обе координаты входа в MCS или оставьте обе пустыми. Азимут отсчитывается от +X MCS.");
        Status("Для плоского дна и вертикальных стенок. Все внутренние границы исключаются. Перед выводом УП проверьте заготовку, инструмент и оснастку в NX.",false);
        InvalidateRect(ct[50],Zero,true);
    }
    void RefreshShape(){
        shape=null;frame=null;
        SPFrame f=SPFrame.Read(part,Group(13));shape=f.Boundaries(editing);frame=f;
    }
    double Num(int id,string name){
        double v;if(!double.TryParse(Read(id).Trim().Replace(',','.'),NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out v))
            throw new Exception("Заполните поле «"+name+"».");return v;
    }
    void Calculate(){
        Stale();
        if(Group(13)==null)throw new Exception("Сначала выберите группу геометрии с MCS.");
        RefreshShape();
        double? z=!legacy||Read(44).Trim()==""?(double?)null:Num(44,"Дно Z");
        var active=(SPFrame)frame.Copy();
        if(z.HasValue){
            if(double.IsNaN(z.Value)||double.IsInfinity(z.Value)||Math.Abs(z.Value)>1e6)throw new Exception("Проверьте Z дна.");
            active.Floor=z.Value;
        }
        var t=(CamTool)Group(14);int n=indices[19];
        var c=new SPConfig{D=SPJob.ToolVal(t,1000),Mode=indices[15],Entry=n,Climb=indices[16]==0,Fixed=indices[18]==1,Finish=finish,
            Depth=Num(31,"Глубина"),Dz=Num(32,"Шаг Z"),Step=Num(30,"Шаг XY"),Safe=Num(34,"Зазор"),Blend=indices[15]==1?0:Num(33,"R переходов"),
            Side=Num(35,"Стенка"),Bottom=Num(36,"Дно"),EntryR=n==0?Num(37,"R винта"):0,Angle=n!=2?Num(38,"Наклон"):0,
            Run=n==1?Num(39,"Длина"):0,Az=n!=2?Num(40,"Азимут"):0,Rpm=Num(41,"Обороты"),Feed=Num(42,"Подача"),Plunge=Num(43,"Подача входа")};
        if(Read(45).Trim()!=""||Read(46).Trim()!=""){
            SPV xy=new SPV(Num(45,"X входа"),Num(46,"Y входа"));
            if(double.IsNaN(xy.X)||double.IsNaN(xy.Y)||Math.Abs(xy.X)>1e6||Math.Abs(xy.Y)>1e6)
                throw new Exception("Проверьте координаты входа X и Y.");
            entry=frame.Abs(xy,frame.Floor);c.Pick=xy;
        }else entry=null;
        if(indices[17]==0)c.Step*=c.D*.01;
        c.Check();SPJob.CheckTool(t,c);
        Status("Расчёт траектории…",false);UpdateWindow(ct[53]);
        var plan=new SPPlan(shape,c);
        var job=new SPJob{Part=part,Tool=t,Geom=Group(13),Program=Group(11),Method=Group(12),Frame=active,Plan=plan,OverrideZ=z,Percent=indices[17]==0};
        job.Build();approved=job;EnableWindow(ct[8],true);
        string what=plan.Kind==1?"Спираль Архимеда":plan.Kind==2?"Прямоугольная спираль":"По контуру · участков "+plan.Spirals;
        Set(52,what+"   ·   Ø"+c.D.ToString("0.###")+"   ·   Слоёв "+c.Levels+Environment.NewLine+
            "Вход XY   "+plan.Entry+"   ·   Дно Z "+Format(active.Floor)+"   ·   Отвод "+job.Clearance.ToString("0.###")+Environment.NewLine+
            "Шаг XY "+plan.EffectiveStep.ToString("0.###")+" мм    ·    "+job.Moves.Count+" движений");
        string warn=c.Entry==2?"Осевой вход требует подходящей фрезы или готового отверстия. ":"";
        if(plan.Limited>0)warn+="Часть радиусов уменьшена. ";
        if(plan.EffectiveStep<c.Step-.00001)warn+="Шаг ограничен для перекрытия. ";
        if(!c.Finish)warn+="Возможен остаток вдоль стенки. ";
        Status(warn+(inside&&legacy?"Сохраните параметры и выполните Generate. ":"")+"Проверьте в NX съём материала и отсутствие столкновений.",false);
        InvalidateRect(ct[50],Zero,true);UpdateWindow(ct[50]);
    }
    void Stroke(IntPtr dc,PT[] a,int color,int width){
        if(a.Length<2)return;
        IntPtr pen=CreatePen(0,Math.Max(1,width),color),old=SelectObject(dc,pen);
        try{if(!Polyline(dc,a,a.Length))throw new Exception("Не удалось отобразить траекторию.");}
        finally{SelectObject(dc,old);DeleteObject(pen);}
    }
    void Draw(Item item){
        Rect ar=item.area;var dc=item.dc;FillRect(dc,ref ar,field);
        if(shape==null){
            var prev=SelectObject(dc,font);SetTextColor(dc,muted);SetBkMode(dc,1);
            DrawTextW(dc,"Проверьте Part Boundaries в операции",-1,ref ar,0x25);SelectObject(dc,prev);return;
        }
        var t=shape.Edges;double sc=Math.Min((ar.r-Px(30))/Math.Max(.01,t.X1-t.X0),(ar.b-Px(30))/Math.Max(.01,t.Y1-t.Y0));
        Func<SPV,PT> xy=delegate(SPV p){return new PT((int)Math.Round(ar.r*.5+(p.X-(t.X0+t.X1)*.5)*sc),(int)Math.Round(ar.b*.5-(p.Y-(t.Y0+t.Y1)*.5)*sc));};
        var all=new List<PT>();var sizes=new List<int>();
        foreach(L q in shape.Loops){foreach(SPV p in q)all.Add(xy(p));sizes.Add(q.Count);}
        var brush=CreateSolidBrush(Rgb(255,219,178));var was=SelectObject(dc,brush);
        try{SetPolyFillMode(dc,1);PolyPolygon(dc,all.ToArray(),sizes.ToArray(),sizes.Count);}finally{SelectObject(dc,was);DeleteObject(brush);}
        SPV? pin=entry.HasValue&&frame!=null?(SPV?)frame.XY(entry.Value):null;
        if(approved!=null){
            var plan=approved.Plan;SPConfig c=plan.C;pin=plan.Entry;
            var pts=new List<PT>();pts.Add(xy(plan.Q[0].P));
            for(int i=1;i<plan.Q.Count;i++)plan.Q[i].Walk(plan.Q[i-1].P,.014,delegate(SPV p){pts.Add(xy(p));});
            var line=pts.ToArray();Stroke(dc,line,Rgb(212,235,242),(int)Math.Round(sc*c.D));Stroke(dc,line,blue,Px(1));
            if(c.Entry==0){var ring=new PT[65];for(int i=0;i<=64;i++)ring[i]=xy(plan.Entry+SPV.Ray(Math.PI*i/32)*c.EntryR);Stroke(dc,ring,orange,Px(2));}
            if(c.Entry==1)Stroke(dc,new[]{xy(plan.Entry),xy(plan.Entry+SPV.Ray(c.Az*Math.PI/180)*c.Run)},orange,Px(2));
        }
        foreach(L q in shape.Loops){var a=new List<PT>();foreach(SPV p in q)a.Add(xy(p));a.Add(a[0]);Stroke(dc,a.ToArray(),ink,Px(1));}
        if(pin.HasValue){PT v=xy(pin.Value);int k=Px(6);
            Stroke(dc,new[]{new PT(v.x-k,v.y),new PT(v.x+k,v.y)},orange,2);
            Stroke(dc,new[]{new PT(v.x,v.y-k),new PT(v.x,v.y+k)},orange,2);}
    }
    void Command(int id,int code){
        if(!ready)return;
        if(report!=null){
            if(id==2||id==1)EndDialog(form,(IntPtr)2);
            if(id==91&&code==0){
                SendMessageW(ct[90],0xb1,Zero,(IntPtr)(-1));
                Send(90,0x301,0);
            }
            return;
        }
        if(id==9&&code==0){Report(form,NX_Spiral_Pocket.Title+" — Диагностика",diagnostic);return;}
        if(id>=30&&id<=46&&code==0x300){values[id]=Read(id);if(id>=45)entry=null;Stale();return;}
        if(id>=11&&id<=19&&code==1){
            indices[id]=(int)Send(id,0x147,0);Stale();
            return;
        }
        if(code!=0)return;
        if(id==3){Set(44,"");RefreshShape();Stale();return;}
        if(id==21){finish=Send(21,0xf0,0)!=(IntPtr)0;Stale();return;}
        if(id==7){entry=null;Set(45,"");Set(46,"");Stale();return;}
        if(id==6||id==1){Calculate();return;}
        if((id==4||id==5)&&shape==null)throw new Exception("Проверьте Part Boundaries.");
        if(id==8&&approved==null)return;
        if(id>=2&&id<=8){ready=false;EndDialog(form,(IntPtr)id);}
    }
    IntPtr Proc(IntPtr h,uint msg,IntPtr wp,IntPtr lp){
        try{
            if(msg==0x110){form=h;Init();return (IntPtr)1;}
            if(msg==0x10){EndDialog(h,(IntPtr)2);return (IntPtr)1;}
            if(msg==0x111){try{Command((int)(wp.ToInt64()&65535),(int)(wp.ToInt64()>>16)&65535);}
                catch(Exception ex){if(report!=null)throw;Error("Проверка параметров и расчёт",ex);Status(ex.Message,true);}return (IntPtr)1;}
            if(msg==0x2b&&wp==(IntPtr)50){Draw((Item)Marshal.PtrToStructure(lp,typeof(Item)));return (IntPtr)1;}
            if(msg==0x136&&white!=Zero)return white;
            if(msg==0x138&&white!=Zero){
                SetBkMode(wp,1);SetTextColor(wp,ct.ContainsKey(53)&&lp==ct[53]&&bad?orange:ink);return white;}
        }catch(Exception ex){failure=ex;EndDialog(h,(IntPtr)2);}
        return Zero;
    }
    internal int Show(IntPtr parent){
        owner=parent;failure=null;IntPtr mem=Marshal.AllocHGlobal(32);DialogProc handler=Proc;
        try{
            Marshal.Copy(new byte[32],0,mem,32);Marshal.WriteInt32(mem,0,unchecked((int)DialogStyle));
            Marshal.WriteInt16(mem,14,520);Marshal.WriteInt16(mem,16,354);
            long answer=DialogBoxIndirectParamW(module,mem,owner,handler,Zero).ToInt64();
            if(failure!=null)throw failure;
            if(answer==-1)throw new Exception("Окно Windows не открылось. Код "+Marshal.GetLastWin32Error()+".");
            return (int)answer;
        }finally{
            GC.KeepAlive(handler);Marshal.FreeHGlobal(mem);
            foreach(IntPtr x in resources)DeleteObject(x);resources.Clear();white=Zero;ready=false;
        }
    }
    public void Run(){
        while(true){
            int id=Show(UFSession.GetUFSession().Ui.GetDefaultParent());
            if(id==2||id<=0)return;
            if(id==8&&approved!=null){
                if(inside&&!legacy){Submitted=approved;return;}
                Op op;
                try{op=approved.Apply(editing,inside);if(inside)return;}
                catch(Exception ex){NX_Spiral_Pocket.Message(approved.Summary(false)+Environment.NewLine+NX_Spiral_Pocket.Details(ex),true);return;}
                string end=approved.Summary(true);
                try{Session.GetSession().CAMSession.PathDisplay.ShowToolPath(op);}catch(Exception ex){end+=Environment.NewLine+"Не удалось показать путь в NX. "+NX_Spiral_Pocket.Details(ex);}
                NX_Spiral_Pocket.Message(end,false);return;
            }
            try{
                if(id==4||id==5){
                    var p=NX_Spiral_Pocket.Pick(id==4?"Укажите точку на верхнем уровне заготовки":indices[19]==0?"Укажите центр винтового врезания":"Укажите начало врезания");
                    if(p.HasValue){
                        if(id==4){double z=frame.Floor;if(values[44].Trim()!=""&&!double.TryParse(values[44].Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out z))throw new Exception("Проверьте Z дна.");double d=frame.Height(p.Value)-z;if(d<=0)throw new Exception("Верх должен находиться выше дна по Z MCS.");values[31]=d.ToString("0.######");}
                        else{entry=p;SPV xy=frame.XY(p.Value);values[45]=Format(xy.X);values[46]=Format(xy.Y);}
                    }
                }
            }catch(Exception ex){issue=ex.Message;Error(id==4?"Выбор верха":"Выбор входа",ex);}
        }
    }
}

public class NX_Spiral_Pocket {
    public const string SCRIPT_VERSION="V1.04";
    public static readonly string Title="Спиральная обработка кармана — "+SCRIPT_VERSION+" — "+Encoding.UTF8.GetString(Convert.FromBase64String("YnkgQFRvbnlfRm94eHggKFRHKQ=="));
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int MessageBoxW(IntPtr parent,string message,string title,uint flags);
    internal static void Message(string value,bool error){
        string title=Title+(error?" — Ошибка":" — Результат");
        if(Session.GetSession().IsBatch){var w=Session.GetSession().ListingWindow;w.Open();w.WriteLine(title+" · "+value);return;}
        IntPtr parent=UFSession.GetUFSession().Ui.GetDefaultParent();
        try{SPForm.Report(parent,title,value);}
        catch{MessageBoxW(parent,value,title,error?48u:64u);}
    }
    internal static string Details(Exception ex){
        var nx=ex as NXException;
        return (nx==null?"":"Код NX "+nx.ErrorCode+Environment.NewLine)+ex.ToString();
    }
    static void SelectInNX(Action pick){
        var ui=UFSession.GetUFSession().Ui;
        int code=ui.LockUgAccess(UFConstants.UF_UI_FROM_CUSTOM);
        if(code!=UFConstants.UF_UI_LOCK_SET)throw new Exception("Выбор в NX занят. Код "+code+".");
        try{pick();}
        finally{
            if(ui.UnlockUgAccess(UFConstants.UF_UI_FROM_CUSTOM)==UFConstants.UF_UI_UNLOCK_ERROR)
                throw new Exception("NX не подтвердил снятие блокировки интерфейса.");
        }
    }
    internal static Point3d? Pick(string prompt){
        var s=Session.GetSession();var mark=s.SetUndoMark(Session.MarkVisibility.Invisible,Title+" — Точка");
        try{
            var how=UFUi.PointBaseMethod.PointInferred;Tag tag;int answer=0;double[] a=new double[3];
            SelectInNX(delegate{UFSession.GetUFSession().Ui.PointConstruct(prompt+" — "+Title,ref how,out tag,a,out answer);});
            if(answer==UFConstants.UF_UI_OK)return new Point3d(a[0],a[1],a[2]);
            return null;
        }finally{s.UndoToMark(mark,null);s.DeleteUndoMark(mark,null);}
    }
    static Part Work(){
        var s=Session.GetSession();var p=s.Parts.Work;
        if(p==null||p.PartUnits!=BasePart.Units.Millimeters||!s.IsCamSessionInitialized()||p.CAMSetup==null)
            throw new Exception("Откройте миллиметровую CAM-деталь в Manufacturing.");
        return p;
    }
#if SPIRAL_MODULE
    // Generate has already built the native path. Do not call Generate again here.
    public static int posttp(string args){
        Op target=null;
        try{
            var s=Session.GetSession();target=s.Parts.Work.CAMSetup.GetCamExitObject() as PlanarMilling;
            if(target==null)throw new Exception("Нет активной операции PLANAR_MILL.");
            var p=Work();
            if(!SPJob.Ours(target))throw new Exception("Не найден признак SPIRAL_POCKET. Проверьте шаблон.");
            if(!SPState.Present(target)&&!s.IsBatch){
                var dialog=new SPForm(p,target,true);dialog.Run();
                if(dialog.Submitted==null){SPJob.Discard(target);return 0;}
                dialog.Submitted.SaveParameters(target);
            }
            var job=SPJob.Load(p,target);
            job.Write(target);job.Verify(target);
            return 0;
        }catch(Exception ex){
            bool cleared=false;
            string msg="SPIRAL_POCKET. Расчёт не подтверждён. Выводить УП нельзя.";
            try{
                if(target!=null){
                    SPJob.Discard(target);cleared=true;
                    msg+=" Движений нет. Исправьте параметры и повторите Generate. Статус Repost может сохраняться и для пустого пути.";
                }
            }catch(Exception cleanup){msg+=" Не удалось очистить путь."+Environment.NewLine+Details(cleanup);}
            try{Message(msg+Environment.NewLine+Details(ex),true);}catch{return 1;}
            // A nonzero callback result makes NX repeat the exit and throw an internal error.
            // Only acknowledge a handled rejection after checking that the path has no motion.
            return cleared?0:1;
        }
    }
    // Existing MILL_USER operations retain their own entry point.
    public static int udop(string args){
        try{
            var p=Work();var uf=UFSession.GetUFSession();IntPtr id;UFUdop.Purpose purpose;
            uf.Udop.AskUdop(IntPtr.Zero,out id);uf.Udop.AskPurpose(id,out purpose);
            var op=p.CAMSetup.GetCamExitObject() as MillUserDefined;
            if(!SPJob.Legacy(op))throw new Exception("Нужна операция QM_SPIRAL → SPIRAL_POCKET.");
            if(purpose==UFUdop.Purpose.UserParams){
                if(Session.GetSession().IsBatch)throw new Exception("Для параметров откройте операцию в NX.");
                new SPForm(p,op,true).Run();return 0;
            }
            if(purpose!=UFUdop.Purpose.Generate)return 1;
            SPJob.Load(p,op).Emit(id);
            return 0;
        }catch(Exception ex){try{Message("SPIRAL_POCKET. Проверьте статус операции. При Regen старый путь непригоден для вывода УП."+Environment.NewLine+Details(ex),true);}catch{}return 1;}
    }
    public static int udopcopy(string args){return 0;}
    public static int udopdelete(string args){return 0;}
    public static void Main(){}
    public static int GetUnloadOption(string arg){return (int)Session.LibraryUnloadOption.Immediately;}
#else
    public static void Main(string[] args){
        try{
            Part p=Work();var s=Session.GetSession();
            if(s.Parts.Display==null||s.Parts.Display.Tag!=p.Tag)throw new Exception("Сделайте рабочую деталь отображаемой.");
            SPInstall.Register(p);
            if(s.IsBatch)return;
            int count;Tag[] tags;UFSession.GetUFSession().UiOnt.AskSelectedNodes(out count,out tags);
            var node=count==1?NXOpen.Utilities.NXObjectManager.Get(tags[0]):null;
            Op src=node as Op;
            if(!SPJob.Ours(src)){
                Message("Подключено в этой сессии NX. Для DLL требуется NX Open Author."+Environment.NewLine+
                    "Create Operation → QM_SPIRAL → SPIRAL_POCKET. Выберите MCS и фрезу."+Environment.NewLine+
                    SPFrame.Guide+Environment.NewLine+
                    "Первый Generate открывает настройки спирали. Для выбора точки на модели или изменения параметров выделите операцию в навигаторе и снова запустите этот журнал."+Environment.NewLine+
                    "В начале каждой сессии NX запустите журнал до Generate. Без DLL возможен пустой путь или штатная обработка. Перед выводом УП проверьте построение спирали.",false);return;
            }
            new SPForm(p,src,false).Run();
        }catch(Exception e){Message("Открытие или работа окна NX"+Environment.NewLine+Details(e),true);}
    }
    public static int GetUnloadOption(string arg){return (int)Session.LibraryUnloadOption.Immediately;}
#endif
}

#if !SPIRAL_MODULE
// Register for this NX process only. Keep Siemens files and global configuration untouched.
internal static class SPInstall {
    const string Variable="QM_SPIRAL_PLANAR";
    const string Template="QM_SPIRAL";
    static void TemplatePart(Session s,Part original,string path){
        if(System.IO.File.Exists(path))return;
        Part blank=null;
        try{
            blank=s.Parts.NewDisplay(path,Part.Units.Millimeters);
            if(blank==null||blank.Tag==original.Tag||s.Parts.Work.Tag!=blank.Tag)throw new Exception("Не удалось создать отдельный шаблон.");
            var setup=blank.CreateCamSetup("mill_planar");
            if(setup==null)throw new Exception("Для создания шаблона требуется mill_planar.");
            var operation=setup.CAMOperationCollection.Create(setup.GetRoot(CAMSetup.View.ProgramOrder),
                setup.GetRoot(CAMSetup.View.MachineMethod),setup.GetRoot(CAMSetup.View.MachineTool),setup.GetRoot(CAMSetup.View.Geometry),
                "mill_planar","PLANAR_MILL",OperationCollection.UseDefaultName.False,"SPIRAL_POCKET");
            var builder=setup.CAMOperationCollection.CreatePlanarMillingBuilder(operation);
            try{
                // With no Blank and Material Side Inside, native Follow Part produces no
                // background cutting moves. The exit builds the spiral from the closed loops.
                builder.CutPattern.CutPattern=CutPatternBuilder.Types.FollowPart;
                builder.CutLevel.CutLevelType=CutLevelPlanar.Types.FloorOnly;
                builder.PostToolPathExit=Variable;builder.Commit();
            }finally{builder.Destroy();}
            UFSession.GetUFSession().Param.Set2dValue(operation.Tag,109,new double[]{.001,.001});
            operation.SetUserAttribute("QM_SPIRAL",-1,2,Update.Option.Now);
            setup.SetTemplateStatus(new CAMObject[]{operation},true,false);
            using(var saved=blank.Save(BasePart.SaveComponents.False,BasePart.CloseAfterSave.False)){
                if(saved.NumberUnsavedParts>0)throw new Exception("Шаблон не сохранён.");
            }
        }finally{
            if(blank!=null&&blank.Tag!=original.Tag){
                PartLoadStatus status;
                s.Parts.SetDisplay(original,false,false,out status);if(status!=null)status.Dispose();
                if(s.Parts.Work.Tag!=original.Tag||s.Parts.Display.Tag!=original.Tag)throw new Exception("Верните рабочую CAM-деталь на экран.");
                blank.Close(BasePart.CloseWholeTree.False,BasePart.CloseModified.CloseModified,null);
            }
        }
    }
    static void Module(string dest){
        byte[] data=Convert.FromBase64String(SPPayload.Data);
        if(!System.IO.File.Exists(dest)){
            using(var f=new System.IO.FileStream(dest,System.IO.FileMode.CreateNew,System.IO.FileAccess.Write,System.IO.FileShare.None))
                f.Write(data,0,data.Length);
        }
        byte[] installed=System.IO.File.ReadAllBytes(dest);
        bool same=installed.Length==data.Length;
        for(int i=0;same&&i<data.Length;i++)same=data[i]==installed[i];
        if(!same)throw new Exception("Файл DLL отличается от поставляемого. Проверьте "+dest+Environment.NewLine+"SHA-256 пакета DLL "+SPPayload.Hash);
    }
    static bool Active(Session session){
        foreach(string t in session.CAMSession.GetTemplateTypes())if(string.Equals(t,Template,StringComparison.OrdinalIgnoreCase)){
            foreach(string st in session.CAMSession.GetTemplateSubtypes(t,CAMSession.ObjectSubtype.Operation))
                if(st=="SPIRAL_POCKET")return true;
            throw new Exception("Имя шаблона QM_SPIRAL уже занято.");
        }
        return false;
    }
    public static void Register(Part p){
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(string.IsNullOrEmpty(local))throw new Exception("Не найдена папка LocalAppData.");
        Register(p,System.IO.Path.Combine(local,@"QMilling\NX2606\SpiralPocket",NX_Spiral_Pocket.SCRIPT_VERSION));
    }
    internal static void Register(Part p,string dir){
        var s=Session.GetSession();
        string dll=System.IO.Path.Combine(dir,"QMSpiral104.dll"),prt=System.IO.Path.Combine(dir,Template+".prt");
        string prior=Environment.GetEnvironmentVariable(Variable);
        if(!string.IsNullOrEmpty(prior)&&!string.Equals(prior,dll,StringComparison.OrdinalIgnoreCase))
            throw new Exception("В сессии уже задан другой путь "+Variable+". Проверьте версию и перезапустите NX.");
        if(Active(s)&&string.IsNullOrEmpty(prior))throw new Exception("В этой сессии уже подключён другой QM_SPIRAL. Сохраните работу, перезапустите NX и запустите журнал V1.04 до создания операции.");
        System.IO.Directory.CreateDirectory(dir);Module(dll);
        if(!Active(s))TemplatePart(s,p,prt);
        Environment.SetEnvironmentVariable(Variable,dll,EnvironmentVariableTarget.Process);
        s.SetEnvironmentVariableValue(Variable,dll);
        const string old="QM_SPIRAL_POCKET";
        if(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(old))){
            Environment.SetEnvironmentVariable(old,dll,EnvironmentVariableTarget.Process);
            s.SetEnvironmentVariableValue(old,dll);
        }
        if(!Active(s))s.CAMSession.AddTemplateType(prt);
        if(!Active(s))throw new Exception("NX не добавил SPIRAL_POCKET в Create Operation.");
    }
}
#endif

#if !SPIRAL_MODULE
internal static class SPPayload {
    internal const string Hash="9C59020D255F966E66C235FDB5C407F714FB281D732D220EBB96055B3DA7CC19";
    internal const string Data=
        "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"+
        "DBEKLAgRCREKjmkuC3KqFABwcxAAAAp6czIAAAoTCxEKEyUWEyY4igEAABElESaPQAAAAXFAAAABEwwIb4MAAAoRDBINb4kAAAoRDS0LcugUAHBzEAAACnoRDSh1AAAK"+
        "Ew4RDnVDAAABEw8RDy0UEQ51RAAAAS0LckYVAHBzEAAACnoRDywUEQQRD2+KAAAKb1oAAApvWwAACiYIb4sAAAoRDSPHuriNBvBGPyMAAAAAAAAAACMAAAAAAAAAABIQ"+
        "EhFvjAAACnMsAAAKExIWExM4sgAAABIUERERExlamRERERMZWhdYmRERERMZWhhYmShmAAAKAntYAAAEKA4AAAosDgICERQoSgAABn1YAAAEAhEUKEoAAAYCe1gAAARZ"+
        "KA8AAAoj/Knx0k1iUD82C3LEFQBwcxAAAAp6AhEUKEkAAAYTFRESbx4AAAosKxEVERIREm8eAAAKF1lvHwAACigDAAAGEycSJygGAAAGI43ttaD3xrA+NgkREhEVby0A"+
        "AAoRExdYExMRExEQP0X///8REm8eAAAKGC8LcjAWAHBzEAAACnoRCxESbzsAAAoRJhdYEyYRJhEljmk/a/7//ziVAQAAEQsWbycAAAoTFhELFm9VAAAKOBQBAAARFhEW"+
        "bx4AAAoXWW8fAAAKExcVExgWExkWExo4kQAAABELERpvJwAAChMbERcRGxZvHwAACigDAAAGEygSKCgGAAAGIy1DHOviNio//gMW/gETHBEXERsRG28eAAAKF1lvHwAA"+
        "CigDAAAGEykSKSgGAAAGIy1DHOviNio//gMW/gETHREcLQQRHSwgERgVMwgRHCwPER0sC3JeFgBwcxAAAAp6ERoTGBEdExkRGhdYExoRGhELbyYAAAo/Yf///xEYFi8L"+
        "cpwWAHBzEAAACnoRCxEYbycAAAoTHhELERhvVQAAChEZLAcRHm86AAAKFxMfKxYRFhEeER9vHwAACm8tAAAKER8XWBMfER8RHm8eAAAKMt8RFhZvHwAAChEWERZvHgAA"+
        "ChdZbx8AAAooAwAABhMqEiooBgAABiMtQxzr4jYqPz24/v//ERYRFm8eAAAKF1lvjQAAChELbyYAAAotChEWbx4AAAoZLwtyJxcAcHMQAAAKegkRFm87AAAKEQtvJgAA"+
        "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"+
        "AgDvDAAAAQDuCQAAAgCNCgAAAwBtDAAABABnDAAAAQD0DAAAAQDSCQAAAgD5DAAAAQDDAgAAAgDjCwAAAwDnCwAABADqCwAAAQCbDAAAAQD+DAAAAgAFDQAAAQDDAgAA"+
        "AgDjCwAAAwDnCwAABADqCwAAAQDDAgAAAgDjCwAAAwDnCwAABADqCwAABQAMDQAABgD+DAAAAQC0CwAAAQAVDQAAAgCRCgAAAQDHCQAAAgDJCQAAAwDNCwAABADDAgAA"+
        "AQCbDAAAAgAXDQAAAwCNDAAABAAKCgAAAQDdCwAAAgDpDAAAAQC7CwAAAQAfDQAAAQAkDQAAAQArDQAAAQArDQAAAQArDQAAAQArDQAAAQCsCwAAAQDLCQAAAgCtCgAA"+
        "AQDLCQAAAQDLCQAAAQCRCgAAAQCPCgAAAgCRCgAAAQCPCgAAAgCRCgAAAQCTCgAAAQCTCskA8ABTANEA8ABTANkA8ABXAeEA8ABTAOkA8AAhB/kAwA0nBwEB8AAsB/kA"+
        "3w0nB/kA4w0nBwkBRgE1BxEB9Q06B/kA/A0nBwkBBA5BBwkBDw5BB/kAqwQnB6kA8AAsBxEA8ABTAPkAFQ5ZB/kAxQJZBwwAGQ5mBwwA6AJPAAkBQA50BxQA8AC7BhwA"+
        "Yg6OBykBew6fBzkB8ABTAAwA8ABTACQApg7YBywAtA7uBzQA6AJPADQAwA76BzQApg7YBzwAtA7uBwwAKQMICDwAyQ4OCEkB3g5TACwAyQ4OCCQA6AJPACQAwA76B0QA"+
        "jwkICPkA5g5ZB/kA4AMnBykBcAK9CDQA8ABTADQAKQMICEwA8g7uCEwA/g73CEwA8ABTAFQA8ABTACQA8ABTAEwAKw8SCVwApg4nCWQAtA7uB1QANA88CVQAKQM8CUwA"+
        "wA5CCfkAxQJJCTQAPQ9TACQAKQMICGQAyQ4OCGwA6AJPAGwAwA76B2wA8ABTAHQARQ8OCHQAUg/uB2wAKQMICEQA8AC7BhEB9Q3qCXwA8ABTAHwAKQMICHwAwA76BxEB"+
        "9Q0OCoQA8ABTAIQAKQMICIQA6AJPAIQAwA76B4QA8w+oBvkA/w8nB/kAFQ5JCTQA/g6dCvkAjQQnB4wA8ABTAIwAKQMICIwAwA76ByQACBBXAZQA8ABTAJwA8ABTAFEA"+
        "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"+
        "AAAAAAAAAAAAABoEAAAAAAQAAAAAAAAAAAAAAAEABw8AAAAALgoAAAAAAAAAAAAAAAAREAAAAAAuCqQGAAAAAAAAAAAAAD4RAAAAAAkACAARABAAEgAQABMAEAAUABAA"+
        "FQAQABcABQAYAAoAGQAKABoACgAbAAoAHAAPAB0AEAAeABAAHwAWACAAFgAzALAHAAAAAAA8TW9kdWxlPgBRTVNwaXJhbDEwNC5kbGwAU1BWAFNQQ29uZmlnAFNQRWRn"+
        "ZQBTUFRyZWUAU1BTaGFwZQBTUEN1dABTUEdyaWQAUGFpcgBTUFBsYW4AU1BHcm91cE5vZGUAU1BGcmFtZQBTUE1vdGlvbgBTUEpvYgBTUFN0YXRlAFNQRm9ybQBEaWFs"+
        "b2dQcm9jAFBUAFJlY3QASXRlbQBNb25pdG9yAE5YX1NwaXJhbF9Qb2NrZXQAbXNjb3JsaWIAU3lzdGVtAFZhbHVlVHlwZQBPYmplY3QATXVsdGljYXN0RGVsZWdhdGUA"+
        "WABZAC5jdG9yAG9wX0FkZGl0aW9uAG9wX1N1YnRyYWN0aW9uAG9wX011bHRpcGx5AGdldF9MZW4yAGdldF9MZW4AVW5pdABMZWZ0AERvdABDcm9zcwBSYXkAVG9TdHJp"+
        "bmcATGVuMgBMZW4ARABTdGVwAERlcHRoAER6AFNpZGUAQm90dG9tAFNhZmUARmVlZABQbHVuZ2UAUnBtAEJsZW5kAEVudHJ5UgBBbmdsZQBSdW4AQXoATW9kZQBFbnRy"+
        "eQBDbGltYgBGaXhlZABGaW5pc2gATnVsbGFibGVgMQBQaWNrAGdldF9MaW1pdABnZXRfTGV2ZWxzAENoZWNrAExpbWl0AExldmVscwBBAEIAVgBJbnYARDIASGl0AEUA"+
        "bG93AGhpZ2gAbAByAFgwAFgxAFkwAFkxAEluY2x1ZGUAU3lzdGVtLkNvbGxlY3Rpb25zLkdlbmVyaWMATGlzdGAxAEJvdW5kAEJlc3QARGlzdABJbnNpZGUAQ2xlYXJh"+
        "bmNlAENsZWFyAExvb3BzAEVkZ2VzAE8AVQBSAEtpbmQAQm94AFJlY3REaXN0AEFyZWEAUABDAERpcgBBY3Rpb25gMQBXYWxrAHQAbngAbnkAeDAAeTAAaABNYXgAUGVh"+
        "awBmAHByZXYAcXVldWUAQXQAUmFtcFN0YXJ0AGdldF9Db3VudABOb2RlAFJvdXRlAERpY3Rpb25hcnlgMgBMaW5rAE9uRWRnZQBQYXRocwBNaXNzZWQAQ291bnQAQWRk"+
        "AFRhdQBTAFNwaXJhbHMAQ29ubmVjdG9ycwBSZXBhaXJzAExpbWl0ZWQAUQBTdGFydABHcmlkAE1hcmdpbgBQbGFuTGVuZ3RoAEVmZmVjdGl2ZVN0ZXAAUmluZ3MAZ3Vh"+
        "cmQAc2Vuc2UAZ2V0X0hlcmUATGluZQBBcmMAVG8AQXJjT0sAVHJhY2UAQ2hlY2tQYXRoAENpcmNsZQBMb2NhbABSZWN0YW5nbGUAU2ltcGxpZnkAUm91bmQAQ2xvc2Vz"+
        "dABSb3RhdGUAU2FtcGxlAE1vcnBoAEJsZW5kTGlua3MAR2VuZXJhbABIZXJlAE5YT3BlbgBOWE9wZW4uQ0FNAE5DR3JvdXAAR3JvdXAAT3JpZW50R2VvbWV0cnkATWNz"+
        "AENvbnRhaW5zU291cmNlAENBTVNldHVwAFZpZXcAT3BlcmF0aW9uAEd1aWRlAFBvaW50M2QAVmVjdG9yM2QAWgBGbG9vcgBCb2R5VG9wAERlbHRhAFhZAEhlaWdodABB"+
        "YnMAUGFydABSZXNvbHZlTWNzAFJlYWQAQ29weQBCb3VuZGFyeVoAVXNlRmxvb3IAVG9wb2xvZ3kAQm91bmRhcmllcwBDYW1QYXRoTW90aW9uVHlwZQBIZWxpeABBcmNU"+
        "b2xlcmFuY2UAUHJvZ3JhbQBNZXRob2QAR2VvbQBUb29sAEZyYW1lAFBsYW4ATmFtZQBNb3ZlcwBUb29sVmFsAElzTWlsbABDaGVja1Rvb2wAUHVzaABCdWlsZABPdmVy"+
        "cmlkZVoAUGVyY2VudABMZWdhY3kAT3VycwBMb2FkAFBvcwBFbWl0AFBhdGgAU3BpbmRsZQBDYW1QYXRoVG9vbHBhdGhFdmVudFR5cGUATWV0YWRhdGEAU3RyaXAARGlz"+
        "Y2FyZABXcml0ZQBWZXJpZnkAc3RhZ2UAcm9sbGJhY2sAU3VtbWFyeQBTYXZlUGFyYW1ldGVycwBBcHBseQBLZXkAUHJlc2VudABOdW1iZXIASW5kZXgAU2F2ZQBHAERp"+
        "YWxvZ1N0eWxlAFplcm8ARGlhbG9nQm94SW5kaXJlY3RQYXJhbVcARW5kRGlhbG9nAENyZWF0ZVdpbmRvd0V4VwBTZXRXaW5kb3dUZXh0VwBTeXN0ZW0uVGV4dABTdHJp"+
        "bmdCdWlsZGVyAEdldFdpbmRvd1RleHRXAFNlbmRNZXNzYWdlVwBTZW5kVGV4dABFbmFibGVXaW5kb3cASW52YWxpZGF0ZVJlY3QAVXBkYXRlV2luZG93AE1vbml0b3JG"+
        "cm9tV2luZG93AEdldE1vbml0b3JJbmZvVwBBZGp1c3RXaW5kb3dSZWN0RXgAU2V0V2luZG93UG9zAEZpbGxSZWN0AERyYXdUZXh0VwBHZXREQwBSZWxlYXNlREMAR2V0"+
        "RGV2aWNlQ2FwcwBDcmVhdGVGb250VwBDcmVhdGVTb2xpZEJydXNoAENyZWF0ZVBlbgBEZWxldGVPYmplY3QAU2VsZWN0T2JqZWN0AFNldFRleHRDb2xvcgBTZXRCa01v"+
        "ZGUAU2V0UG9seUZpbGxNb2RlAFBvbHlQb2x5Z29uAFBvbHlsaW5lAEdldE1vZHVsZUhhbmRsZVcAUmdiAGluawBtdXRlZABibHVlAG9yYW5nZQBwYXJ0AGVkaXRpbmcA"+
        "aW5zaWRlAGxlZ2FjeQBTdWJtaXR0ZWQAZW50cnkAZnJhbWUAc2hhcGUAYXBwcm92ZWQAY3QAdmFsdWVzAGluZGljZXMAZ3JvdXBzAHJlc291cmNlcwBvd25lcgBmb3Jt"+
        "AG1vZHVsZQBmb250AGJvbGQAd2hpdGUAZmllbGQAc2NhbGUAcmVhZHkAZmluaXNoAGJhZABpc3N1ZQBFeGNlcHRpb24AZmFpbHVyZQByZXBvcnQAY2FwdGlvbgBkaWFn"+
        "bm9zdGljAFJlcG9ydABFcnJvcgBGb3JtYXQAQWRkUGFyZW50AEtlZXAAUHgAU2VuZABTZXQAQ2hpbGQATGFiZWwASGVhZABCdXR0b24ARmllbGQAQ29tYm8ASW5pdABE"+
        "aXNwbGF5Q2hpbGQAU2hvd1JlcG9ydEJ1dHRvbgBTdGF0dXMAU3RhbGUAUmVmcmVzaFNoYXBlAE51bQBDYWxjdWxhdGUAU3Ryb2tlAERyYXcAQ29tbWFuZABQcm9jAFNo"+
        "b3cASW52b2tlAElBc3luY1Jlc3VsdABBc3luY0NhbGxiYWNrAEJlZ2luSW52b2tlAEVuZEludm9rZQB4AHkAYgB0eXBlAGlkAGluZGV4AGFjdGlvbgBzdGF0ZQBjaGls"+
        "ZABkYwBhcmVhAGRhdGEAY2IAYm91bmRzAHdvcmsAZmxhZ3MAU0NSSVBUX1ZFUlNJT04AVGl0bGUATWVzc2FnZUJveFcATWVzc2FnZQBEZXRhaWxzAEFjdGlvbgBTZWxl"+
        "Y3RJbk5YAFdvcmsAcG9zdHRwAHVkb3AAdWRvcGNvcHkAdWRvcGRlbGV0ZQBNYWluAEdldFVubG9hZE9wdGlvbgBhAGsAdgBwAGUAcjIAaQBqAHMAZABkMgBsb29wcwBx"+
        "AGMAZGlyAGZyb20AdG9sAGVtaXQAdHJlZQBzdGVwAGRpYW1ldGVyAHNoaWZ0AHNlZWQAbGltaXQAbGluawB6AGNsaW1iAHN3ZXB0AHJlYWNoAG4AbwBjdXQAcmF3AGNv"+
        "bnRvdXIAZGlzdABTeXN0ZW0uUnVudGltZS5JbnRlcm9wU2VydmljZXMAT3V0QXR0cmlidXRlAHNldHVwAHZpZXcAc291cmNlAGcAb3AAcm93cwB4eQBmZWVkAGtpbmQA"+
        "aGVsaXgAcGF0aABycG0AZGlzY2FyZABjcmVhdGVkAGV4aXN0aW5nAGZyb21EaWFsb2cAbWF4AGRsZwBwcm9jAGFyZwB3aW4AcmVzdWx0AGV4AGNscwB0ZXh0AHN0eWxl"+
        "AHcAcGFyAG1vZABwYXJhbQB2YWx1ZQBtc2cAd3AAbHAAb24AcmVjdABlcmFzZQBmbGFnAG1vbgBtZW51AGlucwBodABicnVzaABlc2MAb3JpZW50AHdlaWdodABpdGFs"+
        "aWMAdW5kZXIAc3RyaWtlAGNoYXJzZXQAb3V0cHV0AGNsaXAAcXVhbGl0eQBwaXRjaABmYWNlAHJnYgB3aWR0aABjb2xvcgBtb2RlAHB0cwBzaXplcwBjb3VudABmaWxl"+
        "AHRpdGxlAGNvbnRlbnQAcGFyZW50AHdoZXJlAHVzZXJQYXJhbXMAaGVhZABpbml0aWFsAG9wdHMAUGFyYW1BcnJheUF0dHJpYnV0ZQBjb21tYW5kAHZpc2libGUAZXJy"+
        "b3IAbmFtZQBpdGVtAGNvZGUAb2JqZWN0AG1ldGhvZABjYWxsYmFjawB1AG1lc3NhZ2UAcGljawBwcm9tcHQAYXJncwBTeXN0ZW0uUnVudGltZS5Db21waWxlclNlcnZp"+
        "Y2VzAENvbXBpbGF0aW9uUmVsYXhhdGlvbnNBdHRyaWJ1dGUAUnVudGltZUNvbXBhdGliaWxpdHlBdHRyaWJ1dGUAUU1TcGlyYWwxMDQAU3RydWN0TGF5b3V0QXR0cmli"+
        "dXRlAExheW91dEtpbmQATWF0aABTcXJ0AEludmFsaWRPcGVyYXRpb25FeGNlcHRpb24AQ29zAFNpbgBEb3VibGUAU3RyaW5nAENvbmNhdABDZWlsaW5nAElzSW5maW5p"+
        "dHkASXNOYU4ATWluAFRvQXJyYXkAPD5jX19EaXNwbGF5Q2xhc3MxADwuY3Rvcj5iX18wAENvbXBhcmVUbwBDb21wYXJpc29uYDEAQ29tcGFyZXJgMQBDcmVhdGUAQXJy"+
        "YXkASUNvbXBhcmVyYDEAU29ydABDb21waWxlckdlbmVyYXRlZEF0dHJpYnV0ZQBFbnVtZXJhdG9yAEdldEVudW1lcmF0b3IAZ2V0X0N1cnJlbnQAZ2V0X0l0ZW0ATW92"+
        "ZU5leHQASURpc3Bvc2FibGUARGlzcG9zZQBBdGFuMgBJbnQzMgBUcnlHZXRWYWx1ZQBzZXRfSXRlbQBTeXN0ZW0uQ29yZQBIYXNoU2V0YDEAS2V5Q29sbGVjdGlvbgBn"+
        "ZXRfS2V5cwBDb250YWlucwBSZXZlcnNlAGdldF9IYXNWYWx1ZQBHZXRWYWx1ZU9yRGVmYXVsdABvawA8PjRfX3RoaXMAPEFyY09LPmJfXzAAPD5jX19EaXNwbGF5Q2xh"+
        "c3M1AGxpc3QAPFRyYWNlPmJfXzMAPD5jX19EaXNwbGF5Q2xhc3M4ADw+Y19fRGlzcGxheUNsYXNzYQBDUyQ8PjhfX2xvY2FsczkAbGltADxDaGVja1BhdGg+Yl9fNwBC"+
        "b29sZWFuAFJlbW92ZVJhbmdlAFRhbgBCeXRlAFJlbW92ZUF0AE5YT3Blbi5VdGlsaXRpZXMAVGFnAEdldFJvb3QAVGFnZ2VkT2JqZWN0AGdldF9UYWcAQ0FNT2JqZWN0"+
        "AEdldE1lbWJlcnMAZ2V0X0NBTVNldHVwAE5DR3JvdXBDb2xsZWN0aW9uAGdldF9DQU1Hcm91cENvbGxlY3Rpb24ATWlsbE9yaWVudEdlb21CdWlsZGVyAENyZWF0ZU1p"+
        "bGxPcmllbnRHZW9tQnVpbGRlcgBPcmllbnRHZW9tQnVpbGRlcgBDYXJ0ZXNpYW5Db29yZGluYXRlU3lzdGVtAGdldF9NY3MAQ29vcmRpbmF0ZVN5c3RlbQBnZXRfT3Jp"+
        "Z2luAEdldERpcmVjdGlvbnMAQnVpbGRlcgBEZXN0cm95AE1lbWJlcndpc2VDbG9uZQBOWE9wZW4uVUYAVUZTZXNzaW9uAEdldFVGU2Vzc2lvbgBVRlBhcmFtAGdldF9Q"+
        "YXJhbQBBc2tUYWdWYWx1ZQBOWE9iamVjdE1hbmFnZXIAR2V0AFhmb3JtAE1hdHJpeDN4MwBnZXRfT3JpZW50YXRpb24AWngAWnkAWnoAPFRvcG9sb2d5PmJfXzAAQ1Mk"+
        "PD45X19DYWNoZWRBbm9ueW1vdXNNZXRob2REZWxlZ2F0ZTEAR2V0UGFyZW50AFVGQ2FtYm5kAGdldF9DYW1ibmQAQ2FtR2VvbVR5cGUAQXNrQm91bmRhcmllcwBJbnRQ"+
        "dHIAQm91bmRhcnlEYXRhAEFza0JvdW5kYXJ5RGF0YQBDYW1Cb3VuZGFyeVR5cGUAYm91bmRhcnlfdHlwZQBwbGFuZV90eXBlAEFza0JvdW5kYXJ5SXRlbXMAQXNrSXRl"+
        "bUVudGl0eQBFZGdlAEN1cnZlAEJvZHkAR2V0Qm9keQBVRk1vZGwAZ2V0X01vZGwAQXNrQ3VydmVQb2ludHMAQXNrQm91bmRpbmdCb3gAQXNrRG91YmxlVmFsdWUAVHlw"+
        "ZXMAU3VidHlwZXMAR2V0VHlwZUFuZFN1YnR5cGUAQXNrSW50VmFsdWUATWlsbFVzZXJEZWZpbmVkAE5YT2JqZWN0AEF0dHJpYnV0ZVR5cGUASGFzVXNlckF0dHJpYnV0"+
        "ZQBHZXRJbnRlZ2VyVXNlckF0dHJpYnV0ZQBQbGFuYXJNaWxsaW5nAGdldF9OYW1lAGdldF9WYWx1ZQBVRlVkb3AAZ2V0X1Vkb3AAQXNrT3BlcgBVRk9wZXIAZ2V0X09w"+
        "ZXIAQXNrUGF0aABvcF9FcXVhbGl0eQBVRlBhdGgAZ2V0X1BhdGgASW5pdFRvb2xQYXRoAFNwaW5kbGVPbgBzcGVlZABtYXhycG0AcmFuZ2UAU3BpbmRsZU1vZGUARGly"+
        "ZWN0aW9uAGRpcmVjdGlvbgBzcGVlZF9mbGFnAG1heHJwbV9mbGFnAHJhbmdlX2ZsYWcAQ3JlYXRlU3BpbmRsZU9uAExpbmVhck1vdGlvbgBwb3NpdGlvbgB0b29sX2F4"+
        "aXMAZmVlZF92YWx1ZQBGZWVkVW5pdABmZWVkX3VuaXQATW90aW9uVHlwZQBDcmVhdGVMaW5lYXJNb3Rpb24ASGVsaWNhbE1vdGlvbgBzdGFydABzdGFydF90b29sX2F4"+
        "aXMAZW5kAGVuZF90b29sX2F4aXMAYXJjX2F4aXMAYXJjX2NlbnRlcgBhcmNfcmFkaXVzAHRvbGVyYW5jZQB0aW1lcwBtYXRlcmlhbF9zaWRlAFNoYXBlAENyZWF0ZUhl"+
        "bGljYWxNb3Rpb24AQ2lyY3VsYXJNb3Rpb24AQ3JlYXRlQ2lyY3VsYXJNb3Rpb24ARW5kVG9vbFBhdGgAQXBwZW5kVWRlAFBhdGhFdmVudABHZXRMYXN0RXZlbnQAVWRl"+
        "AEdldFVkZQBVZGVQYXJhbWV0ZXIAR2V0UGFyYW1ldGVyAHNldF9PcHRpb25UZXh0AHNldF9QYXJhbWV0ZXJBY3RpdmUAc2V0X0RvdWJsZVZhbHVlAFNldFVkZQBnZXRf"+
        "TnVtYmVyT2ZUb29scGF0aEV2ZW50cwBDYW1QYXRoTW90aW9uU2hhcGVUeXBlAElzVG9vbHBhdGhFdmVudEFNb3Rpb24ARGVsZXRlT25lRXZlbnQAR2V0VG9vbHBhdGhF"+
        "dmVudFR5cGUAR2V0UGF0aABTYXZlUGF0aABQYXRoTGluZWFyTW90aW9uAE5ld1BhdGhMaW5lYXJNb3Rpb24AUGF0aENpcmN1bGFyTW90aW9uAE5ld1BhdGhDaXJjdWxh"+
        "ck1vdGlvbgBQYXRoSGVsaXhNb3Rpb24ATmV3UGF0aEhlbGl4TW90aW9uAHNldF9FbmRQb2ludABzZXRfVG9vbEF4aXMAc2V0X01vdGlvblR5cGUAc2V0X0lzQ3VzdG9t"+
        "RmVlZHJhdGUAQ2FtUGF0aEZlZWRVbml0VHlwZQBTZXRGZWVkcmF0ZQBBcHBlbmRMaW5lYXJNb3Rpb24Ac2V0X0FyY0NlbnRlcgBzZXRfQXJjUmFkaXVzAHNldF9BcmNB"+
        "eGlzAENhbVBhdGhEaXIAc2V0X0RpcmVjdGlvbgBzZXRfTnVtYmVyT2ZSZXZvbHV0aW9ucwBBcHBlbmRIZWxpeE1vdGlvbgBBcHBlbmRDaXJjdWxhck1vdGlvbgBBc2sy"+
        "ZFZhbHVlAEdldEZpcnN0RXZlbnQAR2V0TmV4dABUcmFuc2llbnRPYmplY3QASXNUb29scGF0aEV2ZW50VWRlAFN0cmluZ0NvbXBhcmlzb24ARXF1YWxzAGdldF9Eb3Vi"+
        "bGVWYWx1ZQBnZXRfT3B0aW9uVGV4dABvcF9JbmVxdWFsaXR5AEdldExpbmVhck1vdGlvbgBHZXRDaXJjdWxhck1vdGlvbgBHZXRIZWxpeE1vdGlvbgBnZXRfRW5kUG9p"+
        "bnQAR2V0RmVlZHJhdGUAZ2V0X0RpcmVjdGlvbgBnZXRfQXJjQ2VudGVyAGdldF9BcmNSYWRpdXMAQXBwZW5kTGluZQBBcHBlbmQAU2V0SW50VmFsdWUAU2V0RG91Ymxl"+
        "VmFsdWUAU2V0MmRWYWx1ZQBTZXNzaW9uAEdldFNlc3Npb24AUGFydENvbGxlY3Rpb24AZ2V0X1BhcnRzAGdldF9Xb3JrAFVuZG9NYXJrSWQATWFya1Zpc2liaWxpdHkA"+
        "U2V0VW5kb01hcmsASXNUb29sUGF0aExvY2tlZABPcGVyYXRpb25Db2xsZWN0aW9uAGdldF9DQU1PcGVyYXRpb25Db2xsZWN0aW9uAFBsYW5hck1pbGxpbmdCdWlsZGVy"+
        "AENyZWF0ZVBsYW5hck1pbGxpbmdCdWlsZGVyAE9wZXJhdGlvbkJ1aWxkZXIAZ2V0X1Bvc3RUb29sUGF0aEV4aXQAVXNlckRlZmluZWRPcHIAU2V0U3RhdHVzVG9SZWdl"+
        "bmVyYXRlAEFza1BhdGhFeGlzdHMARGVsZXRlVG9vbFBhdGgARGVsZXRlVW5kb01hcmsAR2VuZXJhdGVUb29sUGF0aABHZXRTdGF0dXMAVW5kb1RvTWFyawBBZ2dyZWdh"+
        "dGVFeGNlcHRpb24AR2V0UmVhbFVzZXJBdHRyaWJ1dGUAPD5jX19EaXNwbGF5Q2xhc3MyADxTYXZlPmJfXzAAPFNhdmU+Yl9fMQBVcGRhdGUAT3B0aW9uAFNldFVzZXJB"+
        "dHRyaWJ1dGUAQWN0aW9uYDIARGxsSW1wb3J0QXR0cmlidXRlAHVzZXIzMi5kbGwAZ2RpMzIuZGxsAGtlcm5lbDMyLmRsbABFbnZpcm9ubWVudABnZXRfTmV3TGluZQBS"+
        "ZXBsYWNlAFJlbW92ZQBTeXN0ZW0uR2xvYmFsaXphdGlvbgBDdWx0dXJlSW5mbwBnZXRfSW52YXJpYW50Q3VsdHVyZQBJRm9ybWF0UHJvdmlkZXIAQ29udGFpbnNLZXkA"+
        "b3BfRXhwbGljaXQAZ2V0X0NhcGFjaXR5AFR5cGUAUnVudGltZVR5cGVIYW5kbGUAR2V0VHlwZUZyb21IYW5kbGUATWFyc2hhbABTaXplT2YAZ2V0X0xlbmd0aABTaG93"+
        "V2luZG93AFRyaW0ATnVtYmVyU3R5bGVzAFRyeVBhcnNlAGFyAHNjAEZ1bmNgMgA8RHJhdz5iX18zAENTJDw+OF9fbG9jYWxzNgA8RHJhdz5iX180AFRvSW50NjQAZ2V0"+
        "X01lc3NhZ2UAUHRyVG9TdHJ1Y3R1cmUAQWxsb2NIR2xvYmFsAFdyaXRlSW50MzIAV3JpdGVJbnQxNgBHZXRMYXN0V2luMzJFcnJvcgBHQwBLZWVwQWxpdmUARnJlZUhH"+
        "bG9iYWwAVUZVaQBnZXRfVWkAR2V0RGVmYXVsdFBhcmVudABDQU1TZXNzaW9uAGdldF9DQU1TZXNzaW9uAFBhdGhEaXNwbGF5AGdldF9QYXRoRGlzcGxheQBTaG93VG9v"+
        "bFBhdGgALmNjdG9yAGdldF9Jc0JhdGNoAExpc3RpbmdXaW5kb3cAZ2V0X0xpc3RpbmdXaW5kb3cAT3BlbgBXcml0ZUxpbmUATlhFeGNlcHRpb24AZ2V0X0Vycm9yQ29k"+
        "ZQBMb2NrVWdBY2Nlc3MAVW5sb2NrVWdBY2Nlc3MAPD5jX19EaXNwbGF5Q2xhc3MzAENTJDw+OF9fbG9jYWxzMgBQb2ludEJhc2VNZXRob2QAaG93AHRhZwBhbnN3ZXIA"+
        "PFBpY2s+Yl9fMABQb2ludENvbnN0cnVjdABCYXNlUGFydABVbml0cwBnZXRfUGFydFVuaXRzAElzQ2FtU2Vzc2lvbkluaXRpYWxpemVkAEdldENhbUV4aXRPYmplY3QA"+
        "QXNrVWRvcABQdXJwb3NlAEFza1B1cnBvc2UARW5jb2RpbmcAZ2V0X1VURjgAQ29udmVydABGcm9tQmFzZTY0U3RyaW5nAEdldFN0cmluZwAAIR0EQwQ7BDUEMgQ+BDkE"+
        "IAA+BEIEQAQ1BDcEPgQ6BC4AAQswAC4AIwAjACMAAAcgAC8AIAAAOx8EQAQ+BDIENQRABEwEQgQ1BCAARwQ4BEEEOwQ+BDIESwQ1BCAAPwQwBEAEMAQ8BDUEQgRABEsE"+
        "LgABYygEMAQzBCAAWABZACAANAQ+BDsENgQ1BD0EIAAxBEsEQgRMBCAAMQQ+BDsETARIBDUEIAA9BEMEOwRPBCAAOAQgADQEPgQgADgAMAAlACAANAQ4BDAEPAQ1BEIE"+
        "QAQwBC4AAX8fBEAEPgQyBDUEQARMBEIENQQgADMEOwRDBDEEOAQ9BEMELAAgAD8EQAQ4BD8EQwRBBDoEOAQgADgEIABIBDAEMwQgAFoALgAgABQEPgQ/BEMEQQQ6BDAE"+
        "NQRCBEEETwQgADQEPgQgADEAMAAwADAAIABBBDsEPgRRBDIELgABdRcEMAQ0BDAEOQRCBDUEIAA/BD4EOwQ+BDYEOARCBDUEOwRMBD0ESwQ1BCAAPwQ+BDQEMARHBDgE"+
        "LAAgAD4EMQQ+BEAEPgRCBEsEIAA4BCAAPQQ1BD4EQgRABDgERgQwBEIENQQ7BEwEPQRLBDkEIABSAC4AAYCLIAQwBDQEOARDBEEEIAAyBDgEPQRCBD4EMgQ+BDkEIAA7"+
        "BDgEPQQ4BDgEIABGBDUEPQRCBEAEMAQgAEQEQAQ1BDcESwQgADQEPgQ7BDYENQQ9BCAAMQRLBEIETAQgADEEPgQ7BEwESAQ1BCAAMAAgADgEIAA8BDUEPQRMBEgENQQg"+
        "AEQALwAyAC4AAUUjBDoEMAQ2BDgEQgQ1BCAANAQ7BDgEPQRDBCAAPQQwBDoEOwQ+BD0EPQQ+BDMEPgQgADIEQAQ1BDcEMAQ9BDgETwQuAAFLFwQwBDQEMAQ5BEIENQQg"+
        "AEMEMwQ+BDsEIAAyBEAENQQ3BDAEPQQ4BE8EIAA+BEIEIAAwACwAMQCwACAANAQ+BCAANAA1ALAALgABIx8EQwRBBEIEMARPBCAAMwQ1BD4EPAQ1BEIEQAQ4BE8ELgAB"+
        "RRoEPgQ9BEIEQwRABCAAPQQ1BCAANwQwBDwEOgQ9BEMEQgQgADgEOwQ4BCAAQQQ7BDgESAQ6BD4EPAQgADwEMAQ7BC4AASsdBDUEOgQ+BEAEQAQ1BDoEQgQ9BDAETwQg"+
        "ADQEQwQzBDAEIABYAFkALgABLxQEQwQzBDAEIABYAFkAIAA/BEAENQQyBEsESAQwBDUEQgQgADEAOAAwALAALgABgIMhBDUEQgQ6BDAEIAA+BDEEQAQwBDEEPgRCBDoE"+
        "OAQgAEEEOwQ4BEgEOgQ+BDwEIAAyBDUEOwQ4BDoEMAQuACAAHwRABD4EMgQ1BEAETARCBDUEIABIBDAEMwQgAFgAWQAgADgEIABABDAENwQ8BDUEQARLBCAAMwRABDAE"+
        "PQQ4BC4AAYCNIwQ3BDoEOAQ5BCAAPwQ1BEAENQRFBD4ENAQgADIEPQQ1BCAANAQ+BEEEQgRDBD8EPQQ+BDkEIAA+BDEEOwQwBEEEQgQ4BC4AIAASBEsEMQQ1BEAEOARC"+
        "BDUEIABEBEAENQQ3BEMEIAA8BDUEPQRMBEgENQQzBD4EIAA0BDgEMAQ8BDUEQgRABDAELgABgOkeBEEEQgRABD4EMgQ+BDoEIAA4BDsEOAQgAEMENwQ6BDAETwQgAD8E"+
        "NQRABDUEPARLBEcEOgQwBCAAQAQwBDcENAQ1BDsETwQ1BEIEIAA6BDAEQAQ8BDAEPQQgAD0EMAQgAD0ENQQ0BD4EQQRCBEMEPwQ9BEsENQQgADQEOwRPBCAAPgQ0BD0E"+
        "PgQ5BCAAQgQ+BEcEOgQ4BCAAMgRABDUENwQwBD0EOARPBCAANwQ+BD0ESwQuACAAIwQ8BDUEPQRMBEgEOARCBDUEIAA0BDgEMAQ8BDUEQgRABCAARARABDUENwRLBC4A"+
        "AUcdBDUEQgQgADQEPgQ/BEMEQQRCBDgEPAQ+BDMEPgQgAD8EQwRCBDgEIAA8BDUENgQ0BEMEIAAyBDgEQgQ6BDAEPAQ4BC4AATUgBDAENwRABEsEMgQgAEAEMARBBEcE"+
        "UQRCBD0EPgQzBD4EIAA6BD4EPQRCBEMEQAQwBC4AAUUdBDUEPgQ0BD0EPgQ3BD0EMARHBD0EPgQ1BCAAPwQ1BEAENQRBBDUERwQ1BD0EOAQ1BCAAOgQ+BD0EQgRDBEAE"+
        "MAQuAAGAkRIESwQxBEAEMAQ9BD0ESwQ5BCAAQgQ4BD8EIAA9BDUEIABBBD4EMgQ/BDAENAQwBDUEQgQgAEEEIAA6BD4EPQRCBEMEQAQ+BDwELgAgABIESwQxBDUEQAQ4"+
        "BEIENQQgAKsAEAQyBEIEPgS7ACAAOAQ7BDgEIACrAB8EPgQgADoEPgQ9BEIEQwRABEMEuwAuAAFTJARABDUENwQwBCAAQQQgAD8EQAQ4BD8EQwRBBDoEPgQ8BCAAPQQ1"+
        "BCAAPwQ+BDwENQRJBDAENQRCBEEETwQgADIEIAA6BDAEQAQ8BDAEPQQuAAGAlSIEPgRHBDoEMAQgADIEQAQ1BDcEMAQ9BDgETwQgAD8EPgQ/BDAEOwQwBCAAPQQwBCAA"+
        "PgRBBEIEQAQ+BDIEPgQ6BCwAIAA3BDAEIAAzBEAEMAQ9BDgERgRDBCAAOAQ7BDgEIABBBDsEOARIBDoEPgQ8BCAAMQQ7BDgENwQ6BD4EIAA6BCAAQQRCBDUEPQQ6BDUE"+
        "LgABgKUSBDgEPQRCBD4EMgQwBE8EIAA7BDgEPQQ4BE8EIAA3BDAENAQ1BDIEMAQ1BEIEIAAzBEAEMAQ9BDgERgRDBC4AIAAjBDwENQQ9BEwESAQ4BEIENQQgAEAEMAQ0"+
        "BDgEQwRBBCAAMgQ4BD0EQgQwBCAAOAQ7BDgEIAAyBEsEMQQ1BEAEOARCBDUEIAA0BEAEQwQzBEMETgQgAEIEPgRHBDoEQwQuAAGAqx0EMAQ6BDsEPgQ9BD0EPgQ1BCAA"+
        "MgRABDUENwQwBD0EOAQ1BCAAPwQ1BEAENQRBBDUEOgQwBDUEQgQgAEEEQgQ1BD0EOgRDBCAAOAQ7BDgEIAA+BEEEQgRABD4EMgQ+BDoELgAgABgENwQ8BDUEPQQ4BEIE"+
        "NQQgADQEOwQ4BD0EQwQsACAAQwQzBD4EOwQgAFgAWQAgADgEOwQ4BCAAQgQ+BEcEOgRDBC4AAUEdBDUEIABDBDQEMAQ7BD4EQQRMBCAAPwQ+BEEEQgRABD4EOARCBEwE"+
        "IABCBEAEMAQ1BDoEQgQ+BEAEOAROBC4AAV8RBD4EOwQ1BDUEIAAzADAAMAAgADAAMAAwACAANAQyBDgENgQ1BD0EOAQ5BC4AIAAjBDIENQQ7BDgERwRMBEIENQQgAEgE"+
        "MAQzBCAAWABZACAAOAQ7BDgEIABaAC4AAT8dBDUENAQ+BEEEQgQwBEIEPgRHBD0ESwQ5BCAANwQwBDcEPgRABCAAWABZACAAMgQgAEIEPgRHBDoENQQgAAFBLgAgAB8E"+
        "QAQ+BDIENQRABEwEQgQ1BCAAUgAsACAAPwRABDgEPwRDBEEEOgQgADgEIAA6BD4EPQRCBEMEQAQuAAFBIQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgAEgEMAQzBD4E"+
        "MgQgADQEOwRPBCAAQQQ/BDgEQAQwBDsEOAQuAAErIQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgADIEOARCBDoEPgQyBC4AAWskBDgEOgRBBDgEQAQ+BDIEMAQ9BD0E"+
        "SwQ5BCAAUgAgAEEEOwQ4BEgEOgQ+BDwEIAA8BDAEOwQgADQEOwRPBCAANAQwBD0EPQQ+BDMEPgQgAEMEMwQ7BDAEIAA6BDAEQAQ8BDAEPQQwBC4AARMdBDAEIAAyBDgE"+
        "QgQ6BDUEIAABUyAARAQ4BDoEQQQ4BEAEPgQyBDAEPQQ9BEsEOQQgAFIAIAA9BDUEIAA/BD4EPAQ1BEkEMAQ1BEIEQQRPBC4AIAAcBDAEOgRBBDgEPARDBDwEIAABPSAA"+
        "PAQ8BC4AIAAYBEEEPwQ+BDsETAQ3BEMEOQRCBDUEIAAwBDQEMAQ/BEIEOAQyBD0ESwQ5BCAAUgAuAAGAhyMEMwQ+BDsEIAA6BD4EPQRCBEMEQAQwBCAAPQQ1BCAAMgQ8"+
        "BDUESQQwBDUEQgQgAEQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDkEIABSAC4AIAASBEsEMQQ1BEAEOARCBDUEIAAwBDQEMAQ/BEIEOAQyBD0ESwQ5BCAAQAQ1BDYEOAQ8"+
        "BC4AAVckBDgEOgRBBDgEQAQ+BDIEMAQ9BD0ESwQ5BCAAUgAgAD0EMARABEMESAQwBDUEQgQgADcEMAQ3BD4EQAQgADQEPgQgAD4EQQRCBEAEPgQyBDoEMAQuAAFXHQQ1"+
        "BCAAPgRBBEIEMAQ7BD4EQQRMBCAAPAQ1BEEEQgQwBCAANAQ7BE8EIAA/BEAEPgRFBD4ENAQwBCAARgQ1BD0EQgRABDAEIABEBEAENQQ3BEsELgABgIMhBDsEOARIBDoE"+
        "PgQ8BCAAPAQ9BD4EMwQ+BCAAMgQ4BEIEOgQ+BDIELgAgACMEMgQ1BDsEOARHBEwEQgQ1BCAASAQwBDMEIAA4BDsEOAQgADIESwQxBDUEQAQ4BEIENQQgADwENQQ9BEwE"+
        "SARDBE4EIAA+BDEEOwQwBEEEQgRMBC4AAT0dBDUEIAA9BDAEOQQ0BDUEPQQ+BCAANAQ+BEEEQgRDBD8EPQRLBEUEIAA6BD4EPQRCBEMEQAQ+BDIELgABaR4EMQQ9BDAE"+
        "QARDBDYENQQ9BD4EIABBBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAPgRBBEIEMARCBDoEPgQyBC4AIAAjBDwENQQ9BEwESAQ4BEIENQQgAEgEMAQzBCAAWABZAC4A"+
        "AUESBEsEMQQ1BEAEOARCBDUEIAAzBEAEQwQ/BD8EQwQgADMENQQ+BDwENQRCBEAEOAQ4BCAAQQQgAE0AQwBTAC4AAS8jBEEEQgQwBD0EPgQyBEMEIABCBEAENQQxBEME"+
        "NQRCBEEETwQgAE0AQwBTAC4AASsdBDUEOgQ+BEAEQAQ1BDoEQgQ9BEsENQQgAD4EQQQ4BCAATQBDAFMALgABRxcEMAQ0BDAEOQRCBDUEIABGAGwAbwBvAHIAIAAyBCAA"+
        "PgQ6BD0ENQQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQALgABcx8EOwQ+BEEEOgQ+BEEEQgRMBCAARgBsAG8AbwByACAANAQ+BDsENgQ9BDAEIAAxBEsEQgRMBCAA"+
        "PwQwBEAEMAQ7BDsENQQ7BEwEPQQwBCAAWABZACAAMgRLBDEEQAQwBD0EPQQ+BDkEIABNAEMAUwAuAAEvHwRABD4EMgQ1BEAETARCBDUEIAAyBEsEQQQ+BEIEQwQgAEYA"+
        "bABvAG8AcgAuAAGBfRIEIAA+BD8ENQRABDAERgQ4BDgEIABDBDoEMAQ2BDgEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA4BCAARgBsAG8AbwBy"+
        "AC4AIAASBEsEMQQ1BEAEOARCBDUEIAAzBEAEMAQ9BEwEIAA0BD0EMAQgAEEEIAA+BEEEQgRABD4EMgQ6BDAEPAQ4BCAAOAQ7BDgEIAA3BDAEPAQ6BD0EQwRCBEsENQQg"+
        "ADoEPgQ9BEIEQwRABEsELgAgABQEOwRPBCAAMgQ9BDUESAQ9BDUEMwQ+BCAAOgQ+BD0EQgRDBEAEMAQgADgEQQQ/BD4EOwRMBDcEQwQ5BEIENQQgAE0AYQB0AGUAcgBp"+
        "AGEAbAAgAFMAaQBkAGUAIAA9ACAASQBuAHMAaQBkAGUALgAgAB4EQQRCBDAEMgRMBEIENQQgAEIAbABhAG4AawAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA/BEMEQQRC"+
        "BEsEPAQ4BC4AASkSBEsEQAQ+BDYENAQ1BD0EPQQwBE8EIAAzBEAEMAQ9BDgERgQwBC4AAYCzHQRDBDYENQQ9BCAAPgQ0BDgEPQQgAD0EMARABEMENgQ9BEsEOQQgADoE"+
        "PgQ9BEIEQwRABC4AIAAeBEEEQgRABD4EMgQ6BDgEIAA0BD4EOwQ2BD0ESwQgADsENQQ2BDAEQgRMBCAAMgQ9BEMEQgRABDgEIAA4BCAAPQQ1BCAAQQQ+BDQENQRABDYE"+
        "MARCBEwEIAA0BEAEQwQzBDgERQQgADoEPgQ9BEIEQwRABD4EMgQuAAFbIQQ7BDgESAQ6BD4EPAQgAEEEOwQ+BDYEPQRLBDUEIAAzBEAEMAQ9BDgERgRLBC4AIAAjBD8E"+
        "QAQ+BEEEQgQ4BEIENQQgADMENQQ+BDwENQRCBEAEOAROBC4AAUEdBDAEOwQ+BDYENQQ9BDgENQQgAEAEUQQxBDUEQAQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkA"+
        "ZQBzAC4AAUUTBEAEMAQ9BDgERgRLBCAAOgQwBEEEMAROBEIEQQRPBCAAOAQ7BDgEIAA/BDUEQAQ1BEEENQQ6BDAETgRCBEEETwQuAAF9FAQ7BE8EIAA+BD8ENQRABDAE"+
        "RgQ4BDgEIABWADEALgAwADMAIAA/BEAEPgQyBDUEQARMBEIENQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAMwRABEMEPwQ/BEsEIAAzBDUEPgQ8BDUE"+
        "QgRABDgEOAQuAAFBHQQ1BD8EPgQ7BD0ESwQ1BCAANAQwBD0EPQRLBDUEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAFDHgRCBDoEQARLBEIEMARPBCAA"+
        "MwRABDAEPQQ4BEYEMAQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AAYCHFAQ7BE8EIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADIESwQx"+
        "BDUEQAQ4BEIENQQgADAEMgRCBD4EPAQwBEIEOARHBDUEQQQ6BEMETgQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCAAPwQ+BCAAMwQ1BD4EPAQ1BEIEQAQ4BDgELgABPR8EQwRB"+
        "BEIEMARPBCAAQQRCBEAEPgQ6BDAEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAFdHQQ1BCAAPQQwBDkENAQ1BD0EMAQgADgEQQRFBD4ENAQ9BDAETwQg"+
        "ADMENQQ+BDwENQRCBEAEOARPBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABfRgEQQQ/BD4EOwRMBDcEQwQ5BEIENQQgAEYENQQ/BD4ERwQ6BDgEIAA/"+
        "BD4EOwQ9BEsERQQgAEAEUQQxBDUEQAQgADgEOwQ4BCAAOgRABDgEMgRLBEUEIAAyBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABay0EOwQ1BDwENQQ9"+
        "BEIESwQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAPQQwBEUEPgQ0BE8EQgRBBE8EIAA9BDAEIABABDAENwQ9BEsERQQgADIESwRBBD4EQgQwBEUELgAB"+
        "LRIESwRABD4ENgQ0BDUEPQQ9BD4ENQQgAEAENQQxBEAEPgQgADQEPQQwBC4AAT0dBDUEPgQ0BD0EPgQ3BD0EMARHBD0ESwQ5BCAAQQRCBEsEOgQgADMEQAQwBD0EOARG"+
        "BCAANAQ9BDAELgABgIkgBDAENwRABEsEMgQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AIAAfBEAEPgQyBDUEQARMBEIENQQsACAARwRCBD4EIAAyBEsE"+
        "MQRABDAEPQRLBCAARgQ1BDsESwQ1BCAAQARRBDEEQAQwBCAAOAQgADoEQAQ4BDIESwQ1BC4AAYCJGgQwBDYENAQwBE8EIABBBEIEQAQ+BDoEMAQgAFAAYQByAHQAIABC"+
        "AG8AdQBuAGQAYQByAGkAZQBzACAANAQ+BDsENgQ9BDAEIAA3BDAENAQwBDIEMARCBEwEIAA+BDQEOAQ9BCAANwQwBDwEOgQ9BEMEQgRLBDkEIAA6BD4EPQRCBEMEQAQu"+
        "AAFNHQRDBDYEPQQwBCAAOgQ+BD0ERgQ1BDIEMARPBCAARARABDUENwQwBCAAQQQgAD8EOwQ+BEEEOgQ4BDwEIABCBD4EQARGBD4EPAQuAAFbIgRABDUEMQRDBDUEQgRB"+
        "BE8EIAA/BEAEMAQyBD4EQAQ1BDYEQwRJBDAETwQgAEQEQAQ1BDcEMAQgAEEEIAAyBEAEMARJBDUEPQQ4BDUEPAQgAEMATABXAC4AAYC5HwRABD4EMgQ1BEAETARCBDUE"+
        "IABEAC4AIAASBCAATQRCBD4EOQQgADIENQRABEEEOAQ4BCAAPQRDBDYEPQQwBCAARgQ4BDsEOAQ9BDQEQAQ4BEcENQRBBDoEMARPBCAARARABDUENwQwBCAAQQQgAD8E"+
        "OwQ+BEEEOgQ4BDwEIABCBD4EQARGBD4EPAQgADEENQQ3BCAAQwQzBDsEPgQyBD4EMwQ+BCAAQAQwBDQEOARDBEEEMAQuAAFhFAQ7BDgEPQQwBCAAQAQ1BDYEQwRJBDUE"+
        "OQQgAEcEMARBBEIEOAQgADwENQQ9BEwESAQ1BCAAMwQ7BEMEMQQ4BD0ESwQgAEQEQAQ1BDcENQRABD4EMgQwBD0EOARPBC4AAWMhBDsEOARIBDoEPgQ8BCAAPAQ9BD4E"+
        "MwQ+BCAANAQyBDgENgQ1BD0EOAQ5BC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAEgEMAQzBCAAOAQgADIEQAQ1BDcEMAQ9BDgENQQuAAFFHwRABD4EMgQ1BEAETARCBDUE"+
        "IAAxBDUENwQ+BD8EMARBBD0EQwROBCAAMgRLBEEEPgRCBEMEIAA4BCAATQBDAFMALgABZyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAAyBDgEQgQ6BD4EMgQgADIE"+
        "QAQ1BDcEMAQ9BDgETwQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA/BDAEQAQwBDwENQRCBEAESwQuAAFXHwRABD4EMgQ1BEAETARCBDUEIAA0BDsEOAQ9BEMEIAA4BCAA"+
        "QwQzBD4EOwQgAD0EMAQ6BDsEPgQ9BD0EPgQzBD4EIAAyBEAENQQ3BDAEPQQ4BE8ELgABE1EATQBfAFMAUABJAFIAQQBMAAA7HQRDBDYEPQQwBCAAPgQ/BDUEQAQwBEYE"+
        "OARPBCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAFDHQQwBDcEPQQwBEcETARCBDUEIAA/BDsEPgRBBDoEQwROBCAAOgQ+BD0ERgQ1BDIEQwROBCAARARABDUE"+
        "NwRDBC4AASNOAFgAIAA9BDUEIAAyBEsENAQwBDsEIAA/BEMEQgRMBC4AAQEAD3MAcABpAG4AZABsAGUAAB1jAG8AbQBtAGEAbgBkAF8AcwB0AGEAdAB1AHMAAA1BAGMA"+
        "dABpAHYAZQAAGXMAcABpAG4AZABsAGUAXwBtAG8AZABlAAAHUgBQAE0AACNzAHAAaQBuAGQAbABlAF8AZABpAHIAZQBjAHQAaQBvAG4AAAdDAEwAVwAAG3MAcABpAG4A"+
        "ZABsAGUAXwBzAHAAZQBlAGQAACdzAHAAaQBuAGQAbABlAF8AbQBhAHgAaQBtAHUAbQBfAHIAcABtAACAqRIEIAA/BEMEQgQ4BCAANQRBBEIETAQgADQEPgQ/BD4EOwQ9"+
        "BDgEQgQ1BDsETAQ9BEsENQQgADoEPgQ8BDAEPQQ0BEsELgAgACMEMQQ1BEAEOARCBDUEIABVAEQARQAgADgEIAA9BDUEQQRCBDAEPQQ0BDAEQARCBD0ESwQ1BCAAQQQ+"+
        "BDEESwRCBDgETwQgADgENwQgAD4EPwQ1BEAEMARGBDgEOAQuAAE9TgBYACAAPQQ1BCAAMgQ1BEAEPQRDBDsEIAA/BEMEQgRMBCAANAQ7BE8EIAA+BEcEOARBBEIEOgQ4"+
        "BC4AAUUdBDUEIABDBDQEMAQ7BD4EQQRMBCAAPwRABD4EMgQ1BEAEOARCBEwEIAA+BEcEOARBBEIEOgRDBCAAPwRDBEIEOAQuAAFJHgRBBEIEMAQ7BDgEQQRMBCAAQQQ+"+
        "BDEESwRCBDgETwQgAD8EPgQ8BDgEPAQ+BCAAPAQwBEAEOgQ1BEAEPgQyBCAATgBYAC4AATlOAFgAIAA9BDUEIAAyBEsENAQwBDsEIAA/BEMEQgRMBCAANAQ7BE8EIAA3"+
        "BDAEPwQ4BEEEOAQuAAF3TgBYACAAPQQ1BCAAPwQ+BDQEQgQyBDUEQAQ0BDgEOwQgADQEPgQ/BEMEQQQ6BDgEIAA0BEMEMwQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA/"+
        "BDAEQAQwBDwENQRCBEAESwQgAD4EPwQ1BEAEMARGBDgEOAQuAAE/TgBYACAAOAQ3BDwENQQ9BDgEOwQgADoEPgQ7BDgERwQ1BEEEQgQyBD4EIAA0BDIEOAQ2BDUEPQQ4"+
        "BDkELgABXR4EMQQ9BDAEQARDBDYENQQ9BEsEIAA/BD4EQQRCBD4EQAQ+BD0EPQQ4BDUEIAA6BD4EPAQwBD0ENARLBCAAPwQ1BEAENQQ0BCAAQQQ/BDgEQAQwBDsETARO"+
        "BC4AAXEdBDUEQgQgADoEPgQ8BDAEPQQ0BEsEIAA+BDEEPgRABD4EQgQ+BDIEIABBBD8EOARABDAEOwQ4BC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAD8EPgQ0BDoEOwRO"+
        "BEcENQQ9BDgENQQgAEQATABMAC4AAVMfBEAEPgQyBDUEQARMBEIENQQgAD4EMQQ+BEAEPgRCBEsEIAA4BCAAPQQwBD8EQAQwBDIEOwQ1BD0EOAQ1BCAASAQ/BDgEPQQ0"+
        "BDUEOwRPBC4AATFOAFgAIAA4BDcEPAQ1BD0EOAQ7BCAAQgQ4BD8EIAA0BDIEOAQ2BDUEPQQ4BE8EIAABbx8EQAQ+BDIENQRABDoEMAQgADoEPgQ+BEAENAQ4BD0EMARC"+
        "BCAAOAQ7BDgEIAA/BD4ENAQwBEcEOAQgAD8EPgRBBDsENQQgADcEMAQ/BDgEQQQ4BCAAPQQ1BCAAPwRABD4EOQQ0BDUEPQQwBC4AATVOAFgAIAA4BDcEPAQ1BD0EOAQ7"+
        "BCAAPwQwBEAEMAQ8BDUEQgRABEsEIAA0BEMEMwQ4BC4AAUEXBDAEPwQ4BEEETAQgAD4EPwQ1BEAEMARGBDgEOAQgAD0ENQQgAD8EPgQ0BEIEMgQ1BEAENgQ0BDUEPQQw"+
        "BC4AARMeBD8ENQRABDAERgQ4BE8EIAABQyAAMwQ+BEIEPgQyBDAELgAgAB8ENQRABDUEQQRHBFEEQgQgAEcENQRABDUENwQgAEcAZQBuAGUAcgBhAHQAZQAuAAEPLQRC"+
        "BDAEPwQgABQgIAABFR8EQAQ+BDMEQAQwBDwEPAQwBCAAARsgACAAIAC3ACAAIAAgABwENQRCBD4ENAQgAAEjIAAgACAAtwAgACAAIAATBDUEPgQ8BDUEQgRABDgETwQg"+
        "AAEXGAQ9BEEEQgRABEMEPAQ1BD0EQgQgAAERIAAgACAAtwAgACAAIADYAAEVIAA8BDwEIAAgACAAtwAgACAAIAABExIEQQRCBEAENQRHBD0EPgQ1BAERHwQ+BD8EQwRC"+
        "BD0EPgQ1BAEVHwQ+BCAAOgQ+BD0EQgRDBEAEQwQBKx8EQARPBDwEPgRDBDMEPgQ7BEwEPQQwBE8EIABBBD8EOARABDAEOwRMBAEhIQQ/BDgEQAQwBDsETAQgABAEQARF"+
        "BDgEPAQ1BDQEMAQBHSAAIAAgALcAIAAgACAAEwRABDAEPQQ4BEYEIAABISAAIAAgALcAIAAgACAAIwRHBDAEQQRCBDoEPgQyBCAAASEgACAAIAC3ACAAIAAgABQEMgQ4"+
        "BDYENQQ9BDgEOQQgAAEnWgAgADIEIABNAEMAUwAgACAAIAC3ACAAIAAgABIENQRABEUEIAABDTAALgAjACMAIwAjAAAvIAAgACAAtwAgACAAIAAUBD0EPgQgAEEEIAA/"+
        "BEAEOAQ/BEMEQQQ6BD4EPAQgAAEbIAAgACAAtwAgACAAIAAeBEIEMgQ+BDQEIAABDSgEMAQzBCAAWgAgAAEhIAA8BDwEIAAgACAAtwAgACAAIAAhBDsEPgRRBDIEIAAB"+
        "HSAAIAAgALcAIAAgACAAKAQwBDMEIABYAFkAIAABFyAAPAQ8BCAAKAA3BDAENAQwBD0EIAABAykAACUfBEAEOAQ/BEMEQQQ6BCAAPQQwBCAAQQRCBDUEPQQ6BEMEIAAB"+
        "IyAAPAQ8BCAAIAAgALcAIAAgACAAHQQwBCAANAQ9BD4EIAABLyAAPAQ8BCAAIAAgALcAIAAgACAAHgQxBEUEPgQ0BCAAQQRCBDUEPQQ6BDgEIAABETIESwQ6BDsETgRH"+
        "BDUEPQQBDzIEOgQ7BE4ERwRRBD0EAQ9SACAAMgQgAFgAWQAgAAEVEAQ0BDAEPwRCBDgEMgQ9BEsEOQQBGyQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDkEAT8gACAAIAC3"+
        "ACAAIAAgACcEMARBBEIETAQgAEAEMAQ0BDgEQwRBBD4EMgQgAEMEPAQ1BD0ETARIBDUEPQQwBAEfEgQ4BD0EQgQ+BDIEPgQ1BCwAIABGBDUEPQRCBEAEASMdBDAEOgQ7"+
        "BD4EPQQ9BD4ENQQsACAAPQQwBEcEMAQ7BD4EASkSBDUEQARCBDgEOgQwBDsETAQ9BD4ENQQsACAAPQQwBEcEMAQ7BD4EARkgAFgAWQAgADIEIABNAEMAUwAgACAAIAAB"+
        "DyAAIAAgALcAIAAgACAAAQkQBDIEQgQ+BAEfEgRLBDEEQAQwBD0EPgQgADIEQARDBEcEPQRDBE4EARcUBDsEOAQ9BDAEIABFBD4ENAQwBCAAARsgBDAENAQ4BEMEQQQg"+
        "ADIEOAQ9BEIEMAQgAAEjIAA8BDwEIAAgACAAtwAgACAAIAAdBDAEOgQ7BD4EPQQgAAEfsAAgACAAIAC3ACAAIAAgABAENwQ4BDwEQwRCBCAAAQOwAAEFUwAgAAAhIAA+"+
        "BDEELwA8BDgEPQQgACAAIAC3ACAAIAAgAEYAIAABLyAAPAQ8BC8APAQ4BD0EIAAgACAAtwAgACAAIAAdBDAEIAAyBEUEPgQ0BDUEIAABDyAAPAQ8BC8APAQ4BD0EAWMi"+
        "BEAEMAQ1BDoEQgQ+BEAEOARPBCAAPwRABD4EMgQ1BEAENQQ9BDAELgAgABQEPgQ/BEMEQQQ6BDgEIAAyBD0EQwRCBEAETAQgADgEIAA9BDAEQARDBDYEQwQgAD8EPgQg"+
        "AAEJIAA8BDwELgABgMcfBEAEPgQzBEAEMAQ8BDwEPQQ+BDMEPgQgAEEEPgRFBEAEMAQ9BDUEPQQ4BE8EIAA0BDUEQgQwBDsEOAQgAD0ENQRCBC4AIAAfBD4EQQQ7BDUE"+
        "IAA4BDcEPAQ1BD0ENQQ9BDgEOQQgAD8EQAQ+BDIENQRABEwEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA4BCAANwQwBD8EQwRBBEIEOARCBDUE"+
        "IABHAGUAbgBlAHIAYQB0AGUALgABgOMfBDUEQAQ1BDQEIAAyBEsEMgQ+BDQEPgQ8BCAAIwQfBCAAPwRABD4EMgQ1BEAETARCBDUEIAAyBCAATgBYACAAQQRKBFEEPAQg"+
        "ADwEMARCBDUEQAQ4BDAEOwQwBCwAIAA+BEEEQgQwBEIEOgQ4BCwAIAA/BDUEQAQ1BEUEPgQ0BEsEIAA4BCAAQQRCBD4EOwQ6BD0EPgQyBDUEPQQ4BE8EIABBBCAANAQ1"+
        "BEIEMAQ7BEwETgQsACAAPgQ/BEAEMAQyBDoEPgQ5BCAAOAQgAD4EQQQ9BDAEQQRCBDoEPgQ5BC4AASEeBDEEPQQ+BDIEOARCBDUEIABABDAEQQRHBFEEQgQuAAEvEgRL"+
        "BDEENQRABDgEQgQ1BCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAEVHwQwBEAEMAQ8BDUEQgRABEsEIAABByAAtwAgAAFtIQQ9BDgEPAQ4BEIENQQgADEEOwQ+"+
        "BDoEOARABD4EMgQ6BEMEIAA/BEMEQgQ4BCAAMgQgAE4AWAAsACAARwRCBD4EMQRLBCAAOAQ3BDwENQQ9BDgEQgRMBCAAPgQ/BDUEQAQwBEYEOAROBC4AAWEfBEAEPgQy"+
        "BDUEQARMBEIENQQgAEIEOAQ/BCAAPgQ/BDUEQAQwBEYEOAQ4BCAAOAQgADUEUQQgAEAEPgQ0BDgEQgQ1BDsETARBBDoEOAQ1BCAAMwRABEMEPwQ/BEsELgABIVEATQBf"+
        "AFMAUABJAFIAQQBMAF8AUABMAEEATgBBAFIAAHMSBCAAPgQ/BDUEQAQwBEYEOAQ4BCAAPgRCBEEEQwRCBEEEQgQyBEMENQRCBCAAUABvAHMAdABUAG8AbwBsAFAAYQB0"+
        "AGgARQB4AGkAdAAgAFEATQBfAFMAUABJAFIAQQBMAF8AUABMAEEATgBBAFIALgABEUcAZQBuAGUAcgBhAHQAZQAANU4AWAAgAD0ENQQgAD8EPgQ0BEIEMgQ1BEAENAQ4"+
        "BDsEIAA/BDUEQAQ1BEEERwRRBEIELgABHycEQgQ1BD0EOAQ1BCAANAQyBDgENgQ1BD0EOAQ5BAElHwRABD4EMgQ1BEAEOgQwBCAANwQwBDIENQRABEgENQQ9BDAEAVce"+
        "BEIEOgQwBEIEIAA9BDUEIAA/BD4ENARCBDIENQRABDYENARRBD0ELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAANAQ1BEAENQQyBD4EIABDAEEATQAuAAEnGAQ3BDwENQQ9"+
        "BDUEPQQ4BE8EIAA+BEIEPAQ1BD0ENQQ9BEsELgABQx8EQAQ+BDIENQRABEwEQgQ1BCAAQAQ1BDcEQwQ7BEwEQgQwBEIEIAA+BEIEPAQ1BD0ESwQgADIEIABDAEEATQAu"+
        "AAEhHwRABD4EMgQ1BEAEOgQwBCAAQwRBBDsEPgQyBDgEOQQBG1EATQBfAFMAUABfAFYARQBSAFMASQBPAE4AAA1RAE0AXwBTAFAAXwAAJx8EQAQ+BDIENQRABEwEQgQ1"+
        "BCAAPwQwBEAEMAQ8BDUEQgRABCAAAQMuAAAPVgBFAFIAUwBJAE8ATgAAgKUSBEsENAQ1BDsEOARCBDUEIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUACAAMgQgAD0E"+
        "MAQyBDgEMwQwBEIEPgRABDUEIAA4BCAANwQwBD8EQwRBBEIEOARCBDUEIABOAFgAXwBTAHAAaQByAGEAbABfAFAAbwBjAGsAZQB0AC4AYwBzACAANAQ7BE8EIAA9BDAE"+
        "QQRCBEAEPgQ5BDoEOAQuAAEJTQBPAEQARQAAC0UATgBUAFIAWQAAC0MATABJAE0AQgAAC0YASQBYAEUARAAADUYASQBOAEkAUwBIAAAHUABDAFQAAAlTAFQARQBQAAAL"+
        "RABFAFAAVABIAAAFRABaAAANQgBPAFQAVABPAE0AAAlTAEkARABFAAAJRgBFAEUARAAADVAATABVAE4ARwBFAAAJUwBBAEYARQAAC0IATABFAE4ARAAAC0EATgBHAEwA"+
        "RQAAA1IAAAdSAFUATgAABUEAWgAADU0AQQBOAFUAQQBMAAADWAAAA1kAABVPAFYARQBSAFIASQBEAEUAXwBaAAALRgBMAE8ATwBSAAAFDQAKAAADCgAADRQEPQQ+BCAA"+
        "WgAgAAEfIAAgACAAtwAgACAAIAASBEUEPgQ0BCAAWABZACAAARUTBDUEPgQ8BDUEQgRABDgETwQgAAEVPQQ1BCAAMgRLBDEEQAQwBD0EMAQBGyAAIAAgALcAIAAgACAA"+
        "JARABDUENwQwBCAAARETBDsEQwQxBDgEPQQwBCAAARsgACAAIAC3ACAAIAAgACgEMAQzBCAAWgAgAAEVIAAgACAAtwAgACAAIABYAFkAIAABByAAPAQ8BAEHJQAgAEQA"+
        "ABMgACAAIAC3ACAAIAAgAFIAIAABERIEOAQ9BEIEPgQyBD4ENQQBEx0EMAQ6BDsEPgQ9BD0EPgQ1BAEZEgQ1BEAEQgQ4BDoEMAQ7BEwEPQQ+BDUEAR8gACAAIAC3ACAA"+
        "IAAgAFIAIAAyBDgEPQRCBDAEIAABGSAAIAAgALcAIAAgACAAIwQzBD4EOwQgAAEbIAAgACAAtwAgACAAIAAUBDsEOAQ9BDAEIAABHSAAIAAgALcAIAAgACAAEAQ3BDgE"+
        "PARDBEIEIAABHTAALgAjACMAIwAjACMAIwAjACMAIwAjACMAIwAARx0EMAQ3BD0EMARHBEwEQgQ1BCAAMwRABEMEPwQ/BEsEIAA0BDsETwQgAFMAUABJAFIAQQBMAF8A"+
        "UABPAEMASwBFAFQALgABMx0EMAQ3BD0EMARHBEwEQgQ1BCAAOgQ+BD0ERgQ1BDIEQwROBCAARARABDUENwRDBC4AAUMdBDUEIABDBDQEMAQ7BD4EQQRMBCAAQQQ+BDcE"+
        "NAQwBEIETAQgAE0EOwQ1BDwENQQ9BEIESwQgAD4EOgQ9BDAELgABCUUARABJAFQAACseBEgEOAQxBDoEMAQgAE0EOwQ1BDwENQQ9BEIEMAQgAD4EOgQ9BDAEIAABDVMA"+
        "VABBAFQASQBDAAANQgBVAFQAVABPAE4AABFDAE8ATQBCAE8AQgBPAFgAAC0SBEsEMQQ1BEAEOARCBDUEIAAzBEAEQwQ/BD8EQwQgAEEEIABNAEMAUwAmIAED2AABByAA"+
        "IAAgAAA7HQQ1BCAAPgQ/BEAENQQ0BDUEOwRRBD0EIABABDAEMQQ+BEcEOAQ5BCAAPAQ+BD0EOARCBD4EQAQuAAERUwBlAGcAbwBlACAAVQBJAAAdGgQ+BD8EOARABD4E"+
        "MgQwBEIETAQgADIEQQRRBAEPFwQwBDoEQARLBEIETAQBLRMENQQ+BDwENQRCBEAEOARPBCAAOAQgADgEPQRBBEIEQARDBDwENQQ9BEIEARUUBD0EPgQgAFoALAAgAE0A"+
        "QwBTAAEnRgBsAG8AbwByACAAtwAgAFoAIAA0BD0EMAQgADIEIABNAEMAUwABHRIENQRABEUEIAA/BD4EIABCBD4ERwQ6BDUEJiABEx8EQAQ+BDMEQAQwBDwEPAQwBAEL"+
        "HAQ1BEIEPgQ0BAEfEwQ1BD4EPAQ1BEIEQAQ4BE8EIAC3ACAATQBDAFMAAQskBEAENQQ3BDAEARUiBEAEMAQ1BDoEQgQ+BEAEOARPBAELJAQ+BEAEPAQwBAEdGgRABEME"+
        "MwQgALcAIAAQBEAERQQ4BDwENQQ0BAEvGgQyBDAENARABDAEQgQgAC8AIAA/BEAETwQ8BD4EQwQzBD4EOwRMBD0EOAQ6BAEvHwQ+BCAAOgQ+BD0EQgRDBEAEQwQgAEEE"+
        "IAA+BEEEQgRABD4EMgQ6BDAEPAQ4BAEZJARABDUENwQ1BEAEPgQyBDAEPQQ4BDUEAQ0oBDAEMwQgAFgAWQABBTIANQAADxUENAQ4BD0EOARGBEsEAQU8BDwEARcTBDsE"+
        "QwQxBDgEPQQwBCwAIAA8BDwEARMoBDAEMwQgAFoALAAgADwEPAQBAzEAABVSACAAMgQgAFgAWQAsACAAPAQ8BAEDMwAAFSEEOgRABEMEMwQ7BDUEPQQ4BE8EARUQBDQE"+
        "MAQ/BEIEOAQyBD0ESwQ1BAEbJAQ4BDoEQQQ4BEAEPgQyBDAEPQQ9BEsENQQBJxcEMAQ3BD4EQAQgAD0EMAQ0BCAAQgQ1BDsEPgQ8BCwAIAA8BDwEAQUxADAAABUhBEIE"+
        "NQQ9BDoEMAQsACAAPAQ8BAEDMAAADxQEPQQ+BCwAIAA8BDwEASkeBDEERQQ+BDQEIABBBEIENQQ9BDoEOAQgADIEIAA6BD4EPQRGBDUEASMSBEAENQQ3BDAEPQQ4BDUE"+
        "IAA4BCAAQAQ1BDYEOAQ8BEsEARkiBDgEPwQgADIEQAQ1BDcEMAQ9BDgETwQBJR0EMAQ6BDsEPgQ9BD0EPgQ1BCAAtwAgADcEOAQzBDcEMAQzBAEZWABZACAAMgQgAE0A"+
        "QwBTACwAIAA8BDwEARciBD4ERwQ6BDAEIAAyBCAATgBYACYgARdSACAAMgQ4BD0EQgQwBCwAIAA8BDwEAQMyAAATHQQwBDoEOwQ+BD0ELAAgALAAARMUBDsEOAQ9BDAE"+
        "LAAgADwEPAQBAzYAABMQBDcEOAQ8BEMEQgQsACAAsAABE1MALAAgAD4EMQQvADwEOAQ9BAETRgAsACAAPAQ8BC8APAQ4BD0EAR9GACAAMgRFBD4ENAQwBCwAIAA8BDwE"+
        "LwA8BDgEPQQBHyIEQAQwBDUEOgRCBD4EQAQ4BE8EIAAyBCAAWABZAAF1IQQ4BD0EOAQ5BCAAFCAgAD8EQwRCBEwEIABGBDUEPQRCBEAEMAQgACAAIAAgACAAIAC3ACAA"+
        "IAAgACAAIAAgAB4EQAQwBD0ENgQ1BDIESwQ5BCAAFCAgADIERQQ+BDQEIAA4BCAAPgRBBEIEMARCBD4EOgQBDR4EQgRHBFEEQgQmIAEVIAQwBEEEQQRHBDgEQgQwBEIE"+
        "TAQBFx8ENQRABDUEQQRHBDgEQgQwBEIETAQBIx8EPgRBBEIEQAQ+BDgEQgRMBCAAQQQ/BDgEQAQwBDsETAQBEyEEPgRFBEAEMAQ9BDgEQgRMBAENHgRCBDwENQQ9BDAE"+
        "AR8dBDAERwQwBDsEPgQgADIEQAQ1BDcEMAQ9BDgETwQBFyYENQQ9BEIEQAQgADIEOAQ9BEIEMAQBDSAAtwAgAE0AQwBTAAEPIAC3ACAAEAQyBEIEPgQBP1AAYQByAHQA"+
        "IABCAG8AdQBuAGQAYQByAGkAZQBzACAAIAAgALcAIAAgACAAGgQ+BD0EQgRDBEAEPgQyBCAAASEgACAAIAC3ACAAIAAgAFoAIAAzBEAEMAQ9BDgERgQgAAFJEgRLBEEE"+
        "PgRCBEMEIAA0BD0EMAQgADcEMAQ0BDAEUQRCBCAARgBsAG8AbwByACAAMgQgAD4EPwQ1BEAEMARGBDgEOAQuACAAAWurABQEPQQ+BCAAWgC7ACAAPwQ+BCAAQwQ8BD4E"+
        "OwRHBDAEPQQ4BE4EIABBBD4EMgQ/BDAENAQwBDUEQgQgAEEEIAA/BDsEPgRBBDoEPgRBBEIETAROBCAAOgQ+BD0EQgRDBEAEMAQuACAAAYC5IwQ6BDAENgQ4BEIENQQg"+
        "AD4EMQQ1BCAAOgQ+BD4EQAQ0BDgEPQQwBEIESwQgADIERQQ+BDQEMAQgADIEIABNAEMAUwAgADgEOwQ4BCAAPgRBBEIEMAQyBEwEQgQ1BCAAPgQxBDUEIAA/BEMEQQRC"+
        "BEsEPAQ4BC4AIAAQBDcEOAQ8BEMEQgQgAD4EQgRBBEcEOARCBEsEMgQwBDUEQgRBBE8EIAA+BEIEIAArAFgAIABNAEMAUwAuAAGBGxQEOwRPBCAAPwQ7BD4EQQQ6BD4E"+
        "MwQ+BCAANAQ9BDAEIAA4BCAAMgQ1BEAEQgQ4BDoEMAQ7BEwEPQRLBEUEIABBBEIENQQ9BD4EOgQuACAAEgRBBDUEIAAyBD0EQwRCBEAENQQ9BD0EOAQ1BCAAMwRABDAE"+
        "PQQ4BEYESwQgADgEQQQ6BDsETgRHBDAETgRCBEEETwQuACAAHwQ1BEAENQQ0BCAAMgRLBDIEPgQ0BD4EPAQgACMEHwQgAD8EQAQ+BDIENQRABEwEQgQ1BCAANwQwBDME"+
        "PgRCBD4EMgQ6BEMELAAgADgEPQRBBEIEQARDBDwENQQ9BEIEIAA4BCAAPgRBBD0EMARBBEIEOgRDBCAAMgQgAE4AWAAuAAEhFwQwBD8EPgQ7BD0EOARCBDUEIAA/BD4E"+
        "OwQ1BCAAqwABBbsALgABUSEEPQQwBEcEMAQ7BDAEIAAyBEsEMQQ1BEAEOARCBDUEIAAzBEAEQwQ/BD8EQwQgADMENQQ+BDwENQRCBEAEOAQ4BCAAQQQgAE0AQwBTAC4A"+
        "AQsUBD0EPgQgAFoAASEfBEAEPgQyBDUEQARMBEIENQQgAFoAIAA0BD0EMAQuAAEPEwQ7BEMEMQQ4BD0EMAQBCygEMAQzBCAAWgABCxcEMAQ3BD4EQAQBF1IAIAA/BDUE"+
        "QAQ1BEUEPgQ0BD4EMgQBDSEEQgQ1BD0EOgQwBAEHFAQ9BD4EAQ9SACAAMgQ4BD0EQgQwBAENHQQwBDoEOwQ+BD0EAQsUBDsEOAQ9BDAEAQ0QBDcEOAQ8BEMEQgQBDx4E"+
        "MQQ+BEAEPgRCBEsEAQ0fBD4ENAQwBEcEMAQBGR8EPgQ0BDAERwQwBCAAMgRFBD4ENAQwBAEPWAAgADIERQQ+BDQEMAQBD1kAIAAyBEUEPgQ0BDAEAUMfBEAEPgQyBDUE"+
        "QARMBEIENQQgADoEPgQ+BEAENAQ4BD0EMARCBEsEIAAyBEUEPgQ0BDAEIABYACAAOAQgAFkALgABJSAEMARBBEcEUQRCBCAAQgRABDAENQQ6BEIEPgRABDgEOAQmIAEt"+
        "HwQ+BCAAOgQ+BD0EQgRDBEAEQwQgALcAIABDBEcEMARBBEIEOgQ+BDIEIAABGyAAIAAgALcAIAAgACAAIQQ7BD4EUQQyBCAAARUSBEUEPgQ0BCAAWABZACAAIAAgAAEb"+
        "IAAgACAAtwAgACAAIAAUBD0EPgQgAFoAIAABDygEMAQzBCAAWABZACAAARkgADwEPAQgACAAIAAgALcAIAAgACAAIAABEyAANAQyBDgENgQ1BD0EOAQ5BAF7HgRBBDUE"+
        "MgQ+BDkEIAAyBEUEPgQ0BCAAQgRABDUEMQRDBDUEQgQgAD8EPgQ0BEUEPgQ0BE8ESQQ1BDkEIABEBEAENQQ3BEsEIAA4BDsEOAQgADMEPgRCBD4EMgQ+BDMEPgQgAD4E"+
        "QgQyBDUEQARBBEIEOARPBC4AIAABNScEMARBBEIETAQgAEAEMAQ0BDgEQwRBBD4EMgQgAEMEPAQ1BD0ETARIBDUEPQQwBC4AIAABPSgEMAQzBCAAPgQzBEAEMAQ9BDgE"+
        "RwQ1BD0EIAA0BDsETwQgAD8ENQRABDUEOgRABEsEQgQ4BE8ELgAgAAE/EgQ+BDcEPAQ+BDYENQQ9BCAAPgRBBEIEMARCBD4EOgQgADIENAQ+BDsETAQgAEEEQgQ1BD0E"+
        "OgQ4BC4AIAABVSEEPgRFBEAEMAQ9BDgEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABEsEIAA4BCAAMgRLBD8EPgQ7BD0EOARCBDUEIABHAGUAbgBlAHIAYQB0AGUALgAgAAFx"+
        "HwRABD4EMgQ1BEAETARCBDUEIAAyBCAATgBYACAAQQRKBFEEPAQgADwEMARCBDUEQAQ4BDAEOwQwBCAAOAQgAD4EQgRBBEMEQgRBBEIEMgQ4BDUEIABBBEIEPgQ7BDoE"+
        "PQQ+BDIENQQ9BDgEOQQuAAFDHQQ1BCAAQwQ0BDAEOwQ+BEEETAQgAD4EQgQ+BDEEQAQwBDcEOARCBEwEIABCBEAEMAQ1BDoEQgQ+BEAEOAROBC4AAUkfBEAEPgQyBDUE"+
        "QARMBEIENQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAMgQgAD4EPwQ1BEAEMARGBDgEOAQBHSAAFCAgABQEOAQwBDMEPQQ+BEEEQgQ4BDoEMAQBNR8E"+
        "QAQ+BDIENQRABEwEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABOR8EQAQ+BDIENQRABDoEMAQgAD8EMARABDAEPAQ1BEIEQAQ+BDIEIAA4BCAA"+
        "QAQwBEEERwRRBEIEAT8eBDoEPQQ+BCAAVwBpAG4AZABvAHcAcwAgAD0ENQQgAD4EQgQ6BEAESwQ7BD4EQQRMBC4AIAAaBD4ENAQgAAE/HQQ1BCAAQwQ0BDAEOwQ+BEEE"+
        "TAQgAD8EPgQ6BDAENwQwBEIETAQgAD8EQwRCBEwEIAAyBCAATgBYAC4AIAABLyMEOgQwBDYEOARCBDUEIAA9BDAERwQwBDsEPgQgADIEQAQ1BDcEMAQ9BDgETwQBQSME"+
        "OgQwBDYEOARCBDUEIABGBDUEPQRCBEAEIAAyBDgEPQRCBD4EMgQ+BDMEPgQgADIEQAQ1BDcEMAQ9BDgETwQBUyMEOgQwBDYEOARCBDUEIABCBD4ERwQ6BEMEIAA9BDAE"+
        "IAAyBDUEQARFBD0ENQQ8BCAAQwRABD4EMgQ9BDUEIAA3BDAEMwQ+BEIEPgQyBDoEOAQBUxIENQRABEUEIAA0BD4EOwQ2BDUEPQQgAD0EMARFBD4ENAQ4BEIETARBBE8E"+
        "IAAyBEsESAQ1BCAANAQ9BDAEIAA/BD4EIABaACAATQBDAFMALgABETAALgAjACMAIwAjACMAIwAAFxIESwQxBD4EQAQgADIERQQ+BDQEMAQBFxIESwQxBD4EQAQgADIE"+
        "NQRABEUEMAQBGSAAFCAgACAENQQ3BEMEOwRMBEIEMARCBAETIAAUICAAHgRIBDgEMQQ6BDAEAQ8aBD4ENAQgAE4AWAAgAAEtEgRLBDEEPgRABCAAMgQgAE4AWAAgADcE"+
        "MAQ9BE8EQgQuACAAGgQ+BDQEIAABXU4AWAAgAD0ENQQgAD8EPgQ0BEIEMgQ1BEAENAQ4BDsEIABBBD0ETwRCBDgENQQgADEEOwQ+BDoEOARABD4EMgQ6BDgEIAA4BD0E"+
        "QgQ1BEAERAQ1BDkEQQQwBC4AAQcgABQgIAABESAAFCAgACIEPgRHBDoEMAQBZR4EQgQ6BEAEPgQ5BEIENQQgADwEOAQ7BDsEOAQ8BDUEQgRABD4EMgRDBE4EIABDAEEA"+
        "TQAtADQENQRCBDAEOwRMBCAAMgQgAE0AYQBuAHUAZgBhAGMAdAB1AHIAaQBuAGcALgABRR0ENQRCBCAAMAQ6BEIEOAQyBD0EPgQ5BCAAPgQ/BDUEQAQwBEYEOAQ4BCAA"+
        "UABMAEEATgBBAFIAXwBNAEkATABMAC4AAWUdBDUEIAA9BDAEOQQ0BDUEPQQgAD8EQAQ4BDcEPQQwBDoEIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUAC4AIAAfBEAE"+
        "PgQyBDUEQARMBEIENQQgAEgEMAQxBDsEPgQ9BC4AAXNTAFAASQBSAEEATABfAFAATwBDAEsARQBUAC4AIAAgBDAEQQRHBFEEQgQgAD0ENQQgAD8EPgQ0BEIEMgQ1BEAE"+
        "NgQ0BFEEPQQuACAAEgRLBDIEPgQ0BDgEQgRMBCAAIwQfBCAAPQQ1BDsETAQ3BE8ELgABgNkgABQEMgQ4BDYENQQ9BDgEOQQgAD0ENQRCBC4AIAAYBEEEPwRABDAEMgRM"+
        "BEIENQQgAD8EMARABDAEPAQ1BEIEQARLBCAAOAQgAD8EPgQyBEIEPgRABDgEQgQ1BCAARwBlAG4AZQByAGEAdABlAC4AIAAhBEIEMARCBEMEQQQgAFIAZQBwAG8AcwB0"+
        "ACAAPAQ+BDYENQRCBCAAQQQ+BEUEQAQwBD0ETwRCBEwEQQRPBCAAOAQgADQEOwRPBCAAPwRDBEEEQgQ+BDMEPgQgAD8EQwRCBDgELgABNSAAHQQ1BCAAQwQ0BDAEOwQ+"+
        "BEEETAQgAD4ERwQ4BEEEQgQ4BEIETAQgAD8EQwRCBEwELgABUx0EQwQ2BD0EMAQgAD4EPwQ1BEAEMARGBDgETwQgAFEATQBfAFMAUABJAFIAQQBMACAAkiEgAFMAUABJ"+
        "AFIAQQBMAF8AUABPAEMASwBFAFQALgABTRQEOwRPBCAAPwQwBEAEMAQ8BDUEQgRABD4EMgQgAD4EQgQ6BEAEPgQ5BEIENQQgAD4EPwQ1BEAEMARGBDgETgQgADIEIABO"+
        "AFgALgABgLNTAFAASQBSAEEATABfAFAATwBDAEsARQBUAC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAEEEQgQwBEIEQwRBBCAAPgQ/BDUEQAQwBEYEOAQ4BC4AIAAfBEAE"+
        "OAQgAFIAZQBnAGUAbgAgAEEEQgQwBEAESwQ5BCAAPwRDBEIETAQgAD0ENQQ/BEAEOAQzBD4ENAQ1BD0EIAA0BDsETwQgADIESwQyBD4ENAQwBCAAIwQfBC4AAU8hBD8E"+
        "OARABDAEOwRMBD0EMARPBCAAPgQxBEAEMAQxBD4EQgQ6BDAEIAA6BDAEQAQ8BDAEPQQwBCAAFCAgAFYAMQAuADAANAAgABQgIAABOVkAbgBrAGcAUQBGAFIAdgBiAG4A"+
        "bABmAFIAbQA5ADQAZQBIAGcAZwBLAEYAUgBIAEsAUQA9AD0AAAAAACy1LvDwsqFJu/caDb6GEVgACLd6XFYZNOCJAgYNBSACAQ0NCAACEQgRCBEIBwACEQgRCA0DIAAN"+
        "BCAAEQgFIAENEQgFAAERCA0DIAAOAygADQIGCAIGAgcGFRERAREIAyAACAMgAAEDKAAIAwYRCAcgAgERCBEIBiACAhEQDQQGHREQAwYSFAUgAQERCAkgAQEVEhUBERAI"+
        "IAMBHREQCAgGIAINEQgNBSABAhEIByADAhEQDQ0IIAMCEQgRCA0LBhUSFQEVEhUBEQgNIAEBFRIVARUSFQERCAkgAQEVEhUBEQgJAAENFRIVAREICCADAREIEQgIDCAD"+
        "AREIDRUSGQERCAMGHQ0DBh0IByADARIUDQ0FIAERCAgJIAMRCBEIDREIBiACCBEIDQ0gAxUSFQERCBEIEQgNDAADARUSHQIIEiQICAYgAhEICA0OIAIVEhUBFRIVAREI"+
        "DQIMIAMVEhUBEQgSFA0NBCABAQgIGC1EVPshGUADBhIYAwYSDAcGFRIVAREcAwYSIAcgAgESGBIMByACAhEIERwJIAEVEhUBERANBiACEQgNDQ4gARUSFQERCBUSFQER"+
        "CAogAgEVEhUBEQgCDQADCBUSFQERCBEIEA0PAAIVEhUBEQgVEhUBEQgIFSADFRIVAREIFRIVAREIFRIVAREIDQQoABEIAwYSIQMGEiUOAAMVEhUBEiwSKREtEjECBg6B"+
        "fBIEIAA+BD8ENQRABDAERgQ4BDgEIABDBDoEMAQ2BDgEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA4BCAARgBsAG8AbwByAC4AIAASBEsEMQQ1"+
        "BEAEOARCBDUEIAAzBEAEMAQ9BEwEIAA0BD0EMAQgAEEEIAA+BEEEQgRABD4EMgQ6BDAEPAQ4BCAAOAQ7BDgEIAA3BDAEPAQ6BD0EQwRCBEsENQQgADoEPgQ9BEIEQwRA"+
        "BEsELgAgABQEOwRPBCAAMgQ9BDUESAQ9BDUEMwQ+BCAAOgQ+BD0EQgRDBEAEMAQgADgEQQQ/BD4EOwRMBDcEQwQ5BEIENQQgAE0AYQB0AGUAcgBpAGEAbAAgAFMAaQBk"+
        "AGUAIAA9ACAASQBuAHMAaQBkAGUALgAgAB4EQQRCBDAEMgRMBEIENQQgAEIAbABhAG4AawAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA/BEMEQQRCBEsEPAQ4BC4AAwYR"+
        "NQMGETkHAAINETkROQgAAhE5ETkROQYgARE5ETUGIAERCBE1BSABDRE1ByACETURCA0IAAISJRI9EiEIAAISMBI9EiEEIAASMAUgAQESMQ0AAQEVEhUBFRIVAREIBiAB"+
        "EhgSMQMGERwDBhFBCiAFAREcDQ0RQQII/Knx0k1iUD8DBhI9AwYSRQMGEjADBhIoBwYVEhUBEjQGAAINEkUIBQABAhJFBwACARJFEgwJIAQBEQgNDRFBBgYVEREBDQUA"+
        "AQISMQgAAhI4Ej0SMQYAAR0NETUEIAEBGAYAAgESSQ0FAAECEU0GAAIBEkkCBQABARIxBCABDgIHIAISMRIxAgxRAE0AXwBTAFAAXwAGAAINEjEOBwADCBIxDggIAAIS"+
        "PBIxEkUUdQBzAGUAcgAzADIALgBkAGwAbAASZwBkAGkAMwAyAC4AZABsAGwAAgYJBIAAyIACBhgJAAUYGBgYEkQYBQACAhgYDwAMGAkODgkICAgIGBgYGAUAAgIYDgcA"+
        "AwgYElEIBwAEGBgJGBgHAAQYGAkYDgUAAgIYAgYAAwIYGAIEAAECGAUAAhgYCQcAAgIYEBFUCQAEAhARTAkCCQoABwIYGAgICAgJCAADCBgQEUwYCgAFCBgOCBARTAkE"+
        "AAEYGAUAAggYGAUAAggYCBEADhgICAgICAkJCQkJCQkJDgQAARgIBgADGAgICAUAAhgYGAoABAIYHRFIHQgICAADAhgdEUgIBAABGA4GAAMICAgIAwYSMQMGEjgHBhUR"+
        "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"+
        "MAAuADAALgAwAC4AMAAAAEAAEAABAEkAbgB0AGUAcgBuAGEAbABOAGEAbQBlAAAAUQBNAFMAcABpAHIAYQBsADEAMAA0AC4AZABsAGwAAAAoAAIAAQBMAGUAZwBhAGwA"+
        "QwBvAHAAeQByAGkAZwBoAHQAAAAgAAAASAAQAAEATwByAGkAZwBpAG4AYQBsAEYAaQBsAGUAbgBhAG0AZQAAAFEATQBTAHAAaQByAGEAbAAxADAANAAuAGQAbABsAAAA"+
        "NAAIAAEAUAByAG8AZAB1AGMAdABWAGUAcgBzAGkAbwBuAAAAMAAuADAALgAwAC4AMAAAADgACAABAEEAcwBzAGUAbQBiAGwAeQAgAFYAZQByAHMAaQBvAG4AAAAwAC4A"+
        "MAAuADAALgAwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABgAQAMAAAAgD0AAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
}
#endif
