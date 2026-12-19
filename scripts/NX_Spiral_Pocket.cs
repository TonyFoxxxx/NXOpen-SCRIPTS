// NX_Spiral_Pocket — Спиральная обработка карманов · V1.05
// SCRIPT_VERSION: V1.05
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
        if(Kind!=3&&s.Kind!=Kind)throw new Exception("Выбранный тип не совпадает с контуром. Выберите «Spiral Pocket · Авто» или «По контуру с островками».");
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
    public int DefinedPlanes;
    static bool Finite(double v){return !double.IsNaN(v)&&!double.IsInfinity(v);}
    // UF_CAMBND uses 0 for user defined and 1 for automatic, unlike the managed PlaneTypes enum.
    // Its stored origin and direction cosines are in part coordinates, independent of the current WCS.
    double? BoundaryPlane(UFCambnd.BoundaryData data,int index){
        if(data.plane_type==1)return null; // origin/matrix have no meaning here
        string name="Part Boundaries, контур "+index+". ";
        if(data.plane_type!=0)throw new Exception(name+"Неизвестный тип плоскости NX "+data.plane_type+".");
        double[] a=data.origin,m=data.matrix;
        string invalid=name+"Некорректная плоскость. Укажите плоскость, параллельную XY выбранной MCS.";
        if(a==null||a.Length!=3||m==null||m.Length!=9)throw new Exception(invalid);
        foreach(double v in a)if(!Finite(v))throw new Exception(invalid);
        foreach(double v in m)if(!Finite(v)||Math.Abs(v)>1.000001)throw new Exception(invalid);
        var x=new Vector3d(m[0],m[1],m[2]);var y=new Vector3d(m[3],m[4],m[5]);
        var normal=new Vector3d(m[6],m[7],m[8]);
        if(Math.Abs(Dot(x,x)-1)>1e-8||Math.Abs(Dot(y,y)-1)>1e-8||Math.Abs(Dot(x,y))>1e-8||
           Math.Abs(Dot(normal,normal)-1)>1e-8||Math.Abs(Dot(Cross(x,y),normal)-1)>1e-8)
            throw new Exception(invalid);
        Vector3d tilt=Cross(normal,Z);
        if(Dot(tilt,tilt)>1e-14)throw new Exception(name+"Плоскость наклонена относительно XY выбранной MCS. "+
            "Проверьте Specify Part Boundaries и MCS. Нормаль в MCS ("+
            Dot(normal,X).ToString("G7")+", "+Dot(normal,Y).ToString("G7")+", "+Dot(normal,Z).ToString("G7")+").");
        double height=Height(new Point3d(a[0],a[1],a[2]));
        if(!Finite(height)||Math.Abs(height)>1e6)throw new Exception(invalid);
        return height;
    }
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
        if(!old){
            int method;uf.Param.AskIntValue(op.Tag,300,out method); // UF_PARAM_CUT_METHOD
            if(method!=7)throw new Exception("В Main → Cut Pattern выберите Follow Part и повторите Generate. "+
                "Режим Spiral Pocket задаётся в редакторе спирали. Код Cut Pattern NX "+method+".");
        }
        BoundaryZ=double.NaN;BodyTop=double.MinValue;DefinedPlanes=0;int index=0;
        foreach(IntPtr row in rows){
            UFCambnd.BoundaryData info;uf.Cambnd.AskBoundaryData(row,out info);
            if(info.boundary_type==CamBoundaryType.CamBoundaryTypeOpen)throw new Exception("Открытая граница Part Boundaries.");
            double? plane=BoundaryPlane(info,++index);
            if(plane.HasValue){
                if(old)throw new Exception("Для MILL_USER V1.03 используйте автоматическую плоскость границ. В SPIRAL_POCKET можно задать плоскость вручную.");
                DefinedPlanes++;
            }
            double sourceZ=double.NaN;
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
                    double z=Height(p);SPV v=XY(p);
                    if(!Finite(z)||!Finite(v.X)||!Finite(v.Y)||Math.Abs(z)>1e6)throw new Exception("Проверьте координаты Part Boundaries, контур "+index+".");
                    if(double.IsNaN(sourceZ))sourceZ=z;
                    if(Math.Abs(z-sourceZ)>.001)throw new Exception("Part Boundaries, контур "+index+". Выберите плоскую цепочку, параллельную XY выбранной MCS.");
                    // Parallel projection preserves the XY coordinates. The native Floor remains independent.
                    double level=plane??z;
                    if(double.IsNaN(BoundaryZ))BoundaryZ=level;
                    if(Math.Abs(level-BoundaryZ)>.001)throw new Exception("Элементы Part Boundaries находятся на разных высотах. Проверьте плоскость контура "+index+".");
                    BodyTop=Math.Max(BodyTop,Math.Max(z,level));
                    if(chain.Count==0||(v-chain[chain.Count-1]).Len>.000001)chain.Add(v);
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
        Topology(loops);
        if(old)Floor=BoundaryZ;else UseFloor(op);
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
        t.AppendLine("Spiral Pocket   ·   Z границ в MCS "+Frame.BoundaryZ.ToString("0.####")+"   ·   Заданных плоскостей "+Frame.DefinedPlanes+"   ·   Z дна "+Frame.Floor.ToString("0.####"));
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
        Head(19,203,"Spiral Pocket");
        Combo(15,18,235,216,"Cut Pattern · спираль","Spiral Pocket · Авто","Круг · Архимед","Квадрат / прямоугольник","По контуру с островками");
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
        if(!legacy)Label(496,432,524,"В окне NX оставьте Follow Part и Floor Only. Шаг задаётся здесь.");
        Child(52,"STATIC","",496,457,524,77,0x80,false);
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
        Set(52,shape==null?SPFrame.Guide:"Контуров "+shape.Loops.Count+"   ·   Z границ "+Format(frame.BoundaryZ)+"   ·   "+(frame.DefinedPlanes==0?"Автоплоскость":frame.DefinedPlanes==shape.Loops.Count?"Плоскость задана":"Разные способы задания")+Environment.NewLine+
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
    public const string SCRIPT_VERSION="V1.05";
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
                    "В Main оставьте Cut Pattern → Follow Part и Cut Depth → Floor Only. В редакторе спирали выберите Spiral Pocket · Авто или нужную форму."+Environment.NewLine+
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
        string dll=System.IO.Path.Combine(dir,"QMSpiral105.dll"),prt=System.IO.Path.Combine(dir,Template+".prt");
        string prior=Environment.GetEnvironmentVariable(Variable);
        if(!string.IsNullOrEmpty(prior)&&!string.Equals(prior,dll,StringComparison.OrdinalIgnoreCase))
            throw new Exception("В сессии уже задан другой путь "+Variable+". Проверьте версию и перезапустите NX.");
        if(Active(s)&&string.IsNullOrEmpty(prior))throw new Exception("В этой сессии уже подключён другой QM_SPIRAL. Сохраните работу, перезапустите NX и запустите журнал V1.05 до создания операции.");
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
    internal const string Hash="608E2CC7EA5D91A0409A7FB5534BEEDFB90C9D3A068DBEE88B03DF3DFDA5154B";
    internal const string Data=
        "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"+
        "cxAAAAp6ERAXWBMQERARD45pMsgSBggWmQgXmQgYmShiAAAKEgcIGZkIGpkIG5koYgAAChIICByZCB2ZCB6ZKGIAAAoRBhEGKEYAAAYjAAAAAAAA8D9ZKA8AAAojOoww"+
        "4o55RT49iQAAABEHEQcoRgAABiMAAAAAAADwP1koDwAACiM6jDDijnlFPjBmEQYRByhGAAAGKA8AAAojOoww4o55RT4wTREIEQgoRgAABiMAAAAAAADwP1koDwAACiM6"+
        "jDDijnlFPjAqEQYRByhHAAAGEQgoRgAABiMAAAAAAADwP1koDwAACiM6jDDijnlFPjYHCXMQAAAKehEIAntXAAAEKEcAAAYTCREJEQkoRgAABiObK6GGm4QGPUObAAAA"+
        "Ho0kAAABExERERYGohERF3I2EABwohERGBEIAntVAAAEKEYAAAYTEhIScg8RAHAoCgAACqIRERlyFREAcKIRERoRCAJ7VgAABChGAAAGExMSE3IPEQBwKAoAAAqiEREb"+
        "chURAHCiEREcEQgCe1cAAAQoRgAABhMUEhRyDxEAcCgKAAAKohERHXIbEQBwohERKHYAAApzEAAACnoCBxaZBxeZBxiZc2YAAAooSgAABhMKEQooTwAABiwSEQooDwAA"+
        "CiMAAAAAgIQuQTYHCXMQAAAKehEKc3cAAAoqABMwBADjAAAAKQAAESh4AAAKb3kAAAoDb1oAAAogvwsAABIAb3oAAAoGLA0GKHsAAAp1PgAAASsBFAsHLQtyIREAcHMQ"+
        "AAAKegdvfAAACgwSAxICe30AAAoSAnt+AAAKEgJ7fwAACihiAAAKCQJ7VwAABChGAAAGKA8AAAojAAAAAAAA8D9ZKA8AAAojldYm6AsuET42C3JpEQBwcxAAAAp6AgIH"+
        "b4AAAAooSgAABn1YAAAEAntYAAAEKA4AAAotIwJ7WAAABCgNAAAKLRYCe1gAAAQoDwAACiMAAAAAgIQuQTYLct0RAHBzEAAACnoqABMwAgAfAAAAAQAAEQMoIQAABigP"+
        "AAAKChIAAighAAAGKA8AAAooFgAACioAGzAFACYCAAAqAAARAm8mAAAKLQtyDRIAcHMQAAAKegJ+XAAABC0RFP4GVQAABnOBAAAKgFwAAAR+XAAABG+CAAAKc4MAAAoK"+
        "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"+
        "iQMKAAEAjwNBAAYANATtAQYASQTxAQYATQREAFaAdAQEAgYAggKFAwYA7ACJAwYA7gCJAwYAiwSJAwYAjQQKAAYAkwQKAAYAyQQKAAYA0wRBABEAGxKkDAYAoQT8AwYA"+
        "iwQKAAYAeQEKAAYAiAIABAYARQVEAFGASwUKAAYArwQYBAYAWAXtAQYAYAXtAQYAZwXtAQYAbAUcBAYAcQUgBAYAdwUkBAYAfAUEAgYAZgIKAAYAgQUoBAYAqwVPBAYA"+
        "tQVEAAEAIQYEAgEAJwYEAlGATQYEAgYAoQJpAQYAjQRPBAYAtQVEAFGAhAIEAlGAawYEAlGAbQblBDEAeQbtBBEALAhBABEAMAhBABEANghBABEAOwhBAAEAQggYBAEA"+
        "RwjMBQEATwhEAAEAVghEAAMAXQjQBQEAZwjUBQEAbQggBAEAcwhlAQEAeQjQBQEAggjcBQEAhQjkBQEAjAjsBQEAlAj0BQEAmwgBBgEApQjtBAEAqwjtBAEAsAjtBAEA"+
        "twjtBAEAvAjtBAEAwQjtBAEAxwjtBAEAzQgKAAEA0whEAAEA2QhEAAEA4AhEAAEA5AgEAgEA9AgIBgEA/AgEAgEAAwkEAgEACwkEAgYACgpBAAYADApBAAYAFQJBAAYA"+
        "tQJBAAYAFwJBAAYADgpBAAYAEArlBAYAFQrlBAYAGArlBAYAHgrlBAYAJQrlBAYAKwrtBAYAMQrtBAYANArrBgYAOQrtBAYAPgpBAAYAQQrrBgYASArrBgYATQrlBFaA"+
        "UwoEAjYAYgoEAgYACgpEAAYApw9EAAYAqg8kBAYA0ApbAAYA0w/cCQYA0AJbAAYA1gpbAAYAqg8kBAYAChDyCQYAGhAKAAYAQwvMBQYAPxzrBgYAtQJzAAYAQhwKAAYA"+
        "oguEEgYAVxyWEgYAuwyaEgYAZw0EAgYAzh3TEwYA7h3XEwYA8h3cEwYA9h1BAAYA0AryAFAgAAAAAIYY8AANAAEAYCAAAAAAlgj2ABMAAwCFIAAAAACWCAIBEwAFAKog"+
        "AAAAAJYIEQEcAAcAwyAAAAAAhggdASQACQDgIAAAAACGCCYBJAAJAPAgAAAAAIYALgEoAAkAMSEAAAAAhgAzASgACQBFIQAAAACGADgBLQAJAGQhAAAAAIYAPAEtAAoA"+
        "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"+
        "AQDWCtkA8ABTAOEA8ABTAOkA8ABXAfEA8ABTAPkA8AAxBwkBAw44BxEB8AA9BwkBIg44BwkBJg44BxkBRgFGByEBOA5LBwkBPw44BxkBRw7RAxkBUg7RAwkBqwQ4B7kA"+
        "8AA9BxEA8ABTAAkBWA5lBwkBxQJlBwwAXA5yBwwA6AJPABkBgw6ABxQA8ADLBhwApQ6aBzkBvg6rB0kB8ABTAAwA8ABTACQA6Q7kBywA9w76BzQA6AJPADQAAw8GCDQA"+
        "6Q7kBzwA9w76BwwAKQMUCDwADA8aCFkBIQ9TACwADA8aCCQA6AJPACQAAw8GCEQA0gkUCAkBKQ9lBwkB4AM4BzkBcALJCDQA8ABTADQAKQMUCEwANQ/6CEwAQQ8DCUwA"+
        "8ABTAFQA8ABTACQA8ABTAEwAbg8eCVwA6Q4zCWQA9w76B1QAdw9ICVQAKQNICUwAAw9OCQkBxQJVCTQAgA9TACQAKQMUCGQADA8aCGwA6AJPAGwAAw8GCGwA8ABTAHQA"+
        "iA8aCHQAlQ/6B2wAKQMUCEQA8ADLBiEBOA72CXwA8ABTAHwAKQMUCHwAAw8GCCEBOA4aCoQA8ABTAIQAKQMUCIQA6AJPAIQAAw8GCIQANhC4BgkBQhA4BwkBWA5VCTQA"+
        "QQ+pCgkBjQQ4B4wA8ABTAIwAKQMUCIwAAw8GCCQASxBXAZQA8ABTAJwA8ABTAFEAaRCWC5QAKQMUCJkBfhCdC5wAKQNICZQAAw8GCEEAkBCjC5QA6AJPAHEA7AAKAHEA"+
        "7gAKAHEAiwQKAHEA8ADOC2kA7AAKAGkA7gAKAGkAiwQKAGkA8ADOC3kAmxDVC5QA6Q7kB6QA9w76B6QADA8aCFEAuhDwC6kB5xD2C7kBLxH/C8kBSBEFDMkBUxEKDNEB"+
        "aRFTABEAcREjDIkAgRFBAIkAjBHyAIkAkxHyACEBOA4tDCEBOA4zDKwA8AAUCNkBpBFfDNkBuRFlDOEBwxFrDOkB3xF3DPEB8xGADPkBAxIKAPkBBhIKAPkBCRIKAPEB"+
        "SBEFDLQA8ADLBiQAvg69DLwA8ABTALwAAw8GCLwA6AJPAAwAAw8GCLwAKQMUCGEAQhKWC9kBTBL+DIEAYxIDDeEBcRISDYEAhBIcDYkApBIkDawAiA8aCIEAshIpDYEA"+
        "wxIzDRkC4RI8DdkB8BJCDTEC+RJIDawAlQ/6BzQASxBXAZwA6Q5XDcQA9w76BzECCBNqDcQADA8aCOEBFxMADpkANRMKDswA6AJPAMwAKQMUCMwAcAJTAFkCbhNBDlkC"+
        "fxNKDlkCpRM5AKwArhP6B9kBvxNiDnECyBNoDtkB1xNvDnkC4BNoDgkCeQbtBAkC6BP6BNkB+xN1DoECBBRsBIkCGxQKAIkCIRQKAIkCKBQEAokCtgx7DokCRBSADokC"+
        "ThREAIkCWRREAIkCZRREAIECcBSFDswA6Q7kB9QA9w76B6ECjRTyAKEClhTyAKECoBQKAKECtBSXDqECEAqcDoECyRShDrkC6hTyALkC8BTyALkCABXyALkCBBXyALkC"+
        "EhXyALkCGxXyALkCJhUKALkCMRUKALkCOxUKALkCoBQKALkCtBSXDrkCEAqcDrkCQRWqDrkCcwivDoECVRW0DtEC6hTyANEC8BTyANECABXyANECBBXyANECEhXyANEC"+
        "GxXyANECJhUKANECMRUKANECoBQKANECtBSXDtECEAqcDtECQRWqDtECcwivDoECeBW9DtQADA8aCIECjRVsBKEAmRU9B6EArRUED6EAvhUKD+EC0hUTD+kC3xU9B+kC"+
        "7hWXBukCAhYaD6EAEhYfD6EAGRZPAKEASxYyD6EAYhZXAaEAcRY+D6EBhhZOD6EBjhZTD8wAAw8GCKEAqBZhD6EAzxZnD6EA9RZtD/kCCBdzD/kCFRd5D/kCIhd/D/kC"+
        "MReXBvkCWheFD6EAZheNDwEDeRdzDwEDhxcaDwEDlRd5DwEDrBeUDwkDuhcaD6EA0hebD6EA5BeiD+EB+RfFD6EABBgED6EAcRbPD9kCEhgEDyEDIQ9TAKEAKhjXDyEB"+
        "ThjgD+kCVRgkAOkCZRg5ACEBdBjpD6EASxbvD6EAghj9D6EAkhgGEKEApBgPEPkCsxgFDPkCwBgYEAEDzBgiEAED2hgFDAED6BgkALEA8ABTALEA9hhlECEBOA5rELEA"+
        "ARllEBEARgE5AOEBCBmSEOEBFBmbEOEBIxnFDzEDNhm1EDEDUBm7EDkDWhnBEDEDfRnGEFEAiRnQEFEArhnXEFED3hndEGEDCho5AGkDLhpTAKEBRBoaCFEAUhrmEDED"+
        "YRruEFEAcBrmEKEBgRr2EDEDixruEHkD8AD8EMwA8ABTAFkCqRonEXQA8AAUCFkC9RpCEVkC9RpMEdwA8ADLBuQA8ADLBtwA0gkDCeQA0gkDCZkD8AA9B+wA8ABTAPQA"+
        "8ABTAPwA8ABTAAQB8ABTAAwB8ABTAKEDUBuiESEBOA6mESEBXBuuERQBiA8aCBQBrhP6B/QAAw9OCfwAAw9OCfwAQQ8DCfQAQQ8DCfQAZBtICXQArhP6BxQB8AAUCKkD"+
        "jBvSERkBRgHYERwB8ABTABwBKQMUCAQBQQ8DCQQBAw9OCfwAsRtICRwBAw8GCAwBKQMUCOwAAw9OCQkCvRuaBbEA8ABXAbEAyRtPACEB6BPpD+wAQQ8DCfQAsRtICQQB"+
        "sRtICRwB6Q7kByQB9w76ByQBDA8aCOwAcAJTALkD7RsVEskDBxweEiEBDhxPACEBJBw5ACEBXBtKEhkBNhxQEiwB0glOCTQBKQMUCCwB8ADLBjQB8ABTADQBXA5yB4QA"+
        "XA5yBzQBAw8GCAkCvRsvEwkCdBj6BAkCchw0E7kAehw5AMkDhhw4E+wAsRtICckDlRyaBckDxARIE8kDohxRE8kDrRxYE8kDuBxfE+EDzRxjE8kD1xxoEwwB6Q7kBzwB"+
        "9w76BzwBDA8aCAwBcAJTANkB6ByEE+kD7xyKEzEDCx2OE/EDJh2UE/kDNh2aEzEDSh0aCDEDZB24EwEEdh1TAAEEex09BwkEkR1PAOkDnx1ABtEA0glTAOkDrB1ABukD"+
        "CB7hE9EA8ADLBhkEJh4MFDEDNB4aCFEATB4aFHECXR5oDnECbR41FDEEgR5QFDkEkh5WFDEEox5cFA0A+ABcAQ4ATAEHAg0AiAEPBA4AxAGYBA4A1AG9BA4A2AHSBAkA"+
        "3AHoBA4AuALvBi4AGwBiFC4AIwBrFOMC0wAsBwMD0wAsByMD0wAsB0MD0wAsB2MD0wAsB4MD0wAsB6MD0wAsB8MD0wAsB+MD0wAsBwME0wAsB6AK0wAsB4EL0wAsByQo"+
        "EwAsB0IHUgdbB4UHwQfIB84H1QceCG4IfgiHCJ0IqQixCL0I0ggLCRIJWwmgCbgJxwnMCdcJ5An9CQcKIApXCnMKkAqYCrAK9wogC6oL4gsUDDkMhgzPDHMNFg4mDlAO"+
        "XQ7GDikPRA9ZD6kPKBBxEKQQBBEtEWYRuxHGEecR8hH3EQMSJRI+EkUSXRJ/ErMSQBN0E6ETvhPGE8wT8hMSFCAUPhQCAAEAAwADAAgABQAKAAYAAABPAT0AAABUAT0A"+
        "AADsAT0AAADyAVcAAAAjA1cAAAAVBOgBAgAFAAMAAgAGAAUAAgANAAcAAgAOAAkAAgAoAAsAAgAxAA0AIhstGzcbaweKB5IH2QfuB/8HDAiWCPIIFwkqCT8JqgmxCRQK"+
        "UQoRC4YLjQvaCycMsQzIDGENHw6PDlYRXhF7EYIRiRGQEZwRtBHgEfsRohKsEm0TRAHlAH4GAQAAAecAlgYBAEQB6QCgBgEABAHrALAGAQAEAe0A2QYBAAQB7wDoBgEA"+
        "BAHxAOgGAQAAAfMA/gYBAAAB9QALBwEAAAH3ABoHAQAAAfkAJwcBAAAB+wA5BwEAAAH9AEkHAQAAAf8AXAcBAAABAQFpBwEABAEDAXIHAQAAAQUBfAcBAAABBwGCBwEA"+
        "AAEJAYwHAgAEAQsBmgcCAAABDQGmBwIAAAEPAbcHAgAAAREBwQcCAAABEwHOBwIAAAEVAdsHAgAAARcB6AcCAAABGQHyBwIAAAEbAQIIAgAAAR0BDggCAAQBHwEXCAMA"+
        "AAFJARkcAQAEAXEBaAoBAASAAAAAAAAAAAAAAAAAAAAAANENAAAEAAAAAAAAAAAAAAABALkAAAAAAC4KAAAAAAAAAAAAAAAAGgQAAAAALgqkBgAAAAAAAAAAAADoBAAA"+
        "AAAEAAAAAAAAAAAAAAABAEoPAAAAAC4KAAAAAAAAAAAAAAAAVBAAAAAACQAIABEAEAASABAAEwAQABQAEAAVABAAFwAFABgACgAZAAoAGgAKABsACgAcAA8AHQAQAB4A"+
        "EAAfABYAIAAWADMAvAcAAAA8TW9kdWxlPgBRTVNwaXJhbDEwNS5kbGwAU1BWAFNQQ29uZmlnAFNQRWRnZQBTUFRyZWUAU1BTaGFwZQBTUEN1dABTUEdyaWQAUGFpcgBT"+
        "UFBsYW4AU1BHcm91cE5vZGUAU1BGcmFtZQBTUE1vdGlvbgBTUEpvYgBTUFN0YXRlAFNQRm9ybQBEaWFsb2dQcm9jAFBUAFJlY3QASXRlbQBNb25pdG9yAE5YX1NwaXJh"+
        "bF9Qb2NrZXQAbXNjb3JsaWIAU3lzdGVtAFZhbHVlVHlwZQBPYmplY3QATXVsdGljYXN0RGVsZWdhdGUAWABZAC5jdG9yAG9wX0FkZGl0aW9uAG9wX1N1YnRyYWN0aW9u"+
        "AG9wX011bHRpcGx5AGdldF9MZW4yAGdldF9MZW4AVW5pdABMZWZ0AERvdABDcm9zcwBSYXkAVG9TdHJpbmcATGVuMgBMZW4ARABTdGVwAERlcHRoAER6AFNpZGUAQm90"+
        "dG9tAFNhZmUARmVlZABQbHVuZ2UAUnBtAEJsZW5kAEVudHJ5UgBBbmdsZQBSdW4AQXoATW9kZQBFbnRyeQBDbGltYgBGaXhlZABGaW5pc2gATnVsbGFibGVgMQBQaWNr"+
        "AGdldF9MaW1pdABnZXRfTGV2ZWxzAENoZWNrAExpbWl0AExldmVscwBBAEIAVgBJbnYARDIASGl0AEUAbG93AGhpZ2gAbAByAFgwAFgxAFkwAFkxAEluY2x1ZGUAU3lz"+
        "dGVtLkNvbGxlY3Rpb25zLkdlbmVyaWMATGlzdGAxAEJvdW5kAEJlc3QARGlzdABJbnNpZGUAQ2xlYXJhbmNlAENsZWFyAExvb3BzAEVkZ2VzAE8AVQBSAEtpbmQAQm94"+
        "AFJlY3REaXN0AEFyZWEAUABDAERpcgBBY3Rpb25gMQBXYWxrAHQAbngAbnkAeDAAeTAAaABNYXgAUGVhawBmAHByZXYAcXVldWUAQXQAUmFtcFN0YXJ0AGdldF9Db3Vu"+
        "dABOb2RlAFJvdXRlAERpY3Rpb25hcnlgMgBMaW5rAE9uRWRnZQBQYXRocwBNaXNzZWQAQ291bnQAQWRkAFRhdQBTAFNwaXJhbHMAQ29ubmVjdG9ycwBSZXBhaXJzAExp"+
        "bWl0ZWQAUQBTdGFydABHcmlkAE1hcmdpbgBQbGFuTGVuZ3RoAEVmZmVjdGl2ZVN0ZXAAUmluZ3MAZ3VhcmQAc2Vuc2UAZ2V0X0hlcmUATGluZQBBcmMAVG8AQXJjT0sA"+
        "VHJhY2UAQ2hlY2tQYXRoAENpcmNsZQBMb2NhbABSZWN0YW5nbGUAU2ltcGxpZnkAUm91bmQAQ2xvc2VzdABSb3RhdGUAU2FtcGxlAE1vcnBoAEJsZW5kTGlua3MAR2Vu"+
        "ZXJhbABIZXJlAE5YT3BlbgBOWE9wZW4uQ0FNAE5DR3JvdXAAR3JvdXAAT3JpZW50R2VvbWV0cnkATWNzAENvbnRhaW5zU291cmNlAENBTVNldHVwAFZpZXcAT3BlcmF0"+
        "aW9uAEd1aWRlAFBvaW50M2QAVmVjdG9yM2QAWgBGbG9vcgBCb2R5VG9wAERlbHRhAFhZAEhlaWdodABBYnMAUGFydABSZXNvbHZlTWNzAFJlYWQAQ29weQBCb3VuZGFy"+
        "eVoARGVmaW5lZFBsYW5lcwBGaW5pdGUATlhPcGVuLlVGAFVGQ2FtYm5kAEJvdW5kYXJ5RGF0YQBCb3VuZGFyeVBsYW5lAFVzZUZsb29yAFRvcG9sb2d5AEJvdW5kYXJp"+
        "ZXMAQ2FtUGF0aE1vdGlvblR5cGUASGVsaXgAQXJjVG9sZXJhbmNlAFByb2dyYW0ATWV0aG9kAEdlb20AVG9vbABGcmFtZQBQbGFuAE5hbWUATW92ZXMAVG9vbFZhbABJ"+
        "c01pbGwAQ2hlY2tUb29sAFB1c2gAQnVpbGQAT3ZlcnJpZGVaAFBlcmNlbnQATGVnYWN5AE91cnMATG9hZABQb3MARW1pdABQYXRoAFNwaW5kbGUAQ2FtUGF0aFRvb2xw"+
        "YXRoRXZlbnRUeXBlAE1ldGFkYXRhAFN0cmlwAERpc2NhcmQAV3JpdGUAVmVyaWZ5AHN0YWdlAHJvbGxiYWNrAFN1bW1hcnkAU2F2ZVBhcmFtZXRlcnMAQXBwbHkAS2V5"+
        "AFByZXNlbnQATnVtYmVyAEluZGV4AFNhdmUARwBEaWFsb2dTdHlsZQBaZXJvAERpYWxvZ0JveEluZGlyZWN0UGFyYW1XAEVuZERpYWxvZwBDcmVhdGVXaW5kb3dFeFcA"+
        "U2V0V2luZG93VGV4dFcAU3lzdGVtLlRleHQAU3RyaW5nQnVpbGRlcgBHZXRXaW5kb3dUZXh0VwBTZW5kTWVzc2FnZVcAU2VuZFRleHQARW5hYmxlV2luZG93AEludmFs"+
        "aWRhdGVSZWN0AFVwZGF0ZVdpbmRvdwBNb25pdG9yRnJvbVdpbmRvdwBHZXRNb25pdG9ySW5mb1cAQWRqdXN0V2luZG93UmVjdEV4AFNldFdpbmRvd1BvcwBGaWxsUmVj"+
        "dABEcmF3VGV4dFcAR2V0REMAUmVsZWFzZURDAEdldERldmljZUNhcHMAQ3JlYXRlRm9udFcAQ3JlYXRlU29saWRCcnVzaABDcmVhdGVQZW4ARGVsZXRlT2JqZWN0AFNl"+
        "bGVjdE9iamVjdABTZXRUZXh0Q29sb3IAU2V0QmtNb2RlAFNldFBvbHlGaWxsTW9kZQBQb2x5UG9seWdvbgBQb2x5bGluZQBHZXRNb2R1bGVIYW5kbGVXAFJnYgBpbmsA"+
        "bXV0ZWQAYmx1ZQBvcmFuZ2UAcGFydABlZGl0aW5nAGluc2lkZQBsZWdhY3kAU3VibWl0dGVkAGVudHJ5AGZyYW1lAHNoYXBlAGFwcHJvdmVkAGN0AHZhbHVlcwBpbmRp"+
        "Y2VzAGdyb3VwcwByZXNvdXJjZXMAb3duZXIAZm9ybQBtb2R1bGUAZm9udABib2xkAHdoaXRlAGZpZWxkAHNjYWxlAHJlYWR5AGZpbmlzaABiYWQAaXNzdWUARXhjZXB0"+
        "aW9uAGZhaWx1cmUAcmVwb3J0AGNhcHRpb24AZGlhZ25vc3RpYwBSZXBvcnQARXJyb3IARm9ybWF0AEFkZFBhcmVudABLZWVwAFB4AFNlbmQAU2V0AENoaWxkAExhYmVs"+
        "AEhlYWQAQnV0dG9uAEZpZWxkAENvbWJvAEluaXQARGlzcGxheUNoaWxkAFNob3dSZXBvcnRCdXR0b24AU3RhdHVzAFN0YWxlAFJlZnJlc2hTaGFwZQBOdW0AQ2FsY3Vs"+
        "YXRlAFN0cm9rZQBEcmF3AENvbW1hbmQAUHJvYwBTaG93AEludm9rZQBJQXN5bmNSZXN1bHQAQXN5bmNDYWxsYmFjawBCZWdpbkludm9rZQBFbmRJbnZva2UAeAB5AGIA"+
        "dHlwZQBpZABpbmRleABhY3Rpb24Ac3RhdGUAY2hpbGQAZGMAYXJlYQBkYXRhAGNiAGJvdW5kcwB3b3JrAGZsYWdzAFNDUklQVF9WRVJTSU9OAFRpdGxlAE1lc3NhZ2VC"+
        "b3hXAE1lc3NhZ2UARGV0YWlscwBBY3Rpb24AU2VsZWN0SW5OWABXb3JrAHBvc3R0cAB1ZG9wAHVkb3Bjb3B5AHVkb3BkZWxldGUATWFpbgBHZXRVbmxvYWRPcHRpb24A"+
        "YQBrAHYAcABlAHIyAGkAagBzAGQAZDIAbG9vcHMAcQBjAGRpcgBmcm9tAHRvbABlbWl0AHRyZWUAc3RlcABkaWFtZXRlcgBzaGlmdABzZWVkAGxpbWl0AGxpbmsAegBj"+
        "bGltYgBzd2VwdAByZWFjaABuAG8AY3V0AHJhdwBjb250b3VyAGRpc3QAU3lzdGVtLlJ1bnRpbWUuSW50ZXJvcFNlcnZpY2VzAE91dEF0dHJpYnV0ZQBzZXR1cAB2aWV3"+
        "AHNvdXJjZQBnAG9wAHJvd3MAeHkAZmVlZABraW5kAGhlbGl4AHBhdGgAcnBtAGRpc2NhcmQAY3JlYXRlZABleGlzdGluZwBmcm9tRGlhbG9nAG1heABkbGcAcHJvYwBh"+
        "cmcAd2luAHJlc3VsdABleABjbHMAdGV4dABzdHlsZQB3AHBhcgBtb2QAcGFyYW0AdmFsdWUAbXNnAHdwAGxwAG9uAHJlY3QAZXJhc2UAZmxhZwBtb24AbWVudQBpbnMA"+
        "aHQAYnJ1c2gAZXNjAG9yaWVudAB3ZWlnaHQAaXRhbGljAHVuZGVyAHN0cmlrZQBjaGFyc2V0AG91dHB1dABjbGlwAHF1YWxpdHkAcGl0Y2gAZmFjZQByZ2IAd2lkdGgA"+
        "Y29sb3IAbW9kZQBwdHMAc2l6ZXMAY291bnQAZmlsZQB0aXRsZQBjb250ZW50AHBhcmVudAB3aGVyZQB1c2VyUGFyYW1zAGhlYWQAaW5pdGlhbABvcHRzAFBhcmFtQXJy"+
        "YXlBdHRyaWJ1dGUAY29tbWFuZAB2aXNpYmxlAGVycm9yAG5hbWUAaXRlbQBjb2RlAG9iamVjdABtZXRob2QAY2FsbGJhY2sAdQBtZXNzYWdlAHBpY2sAcHJvbXB0AGFy"+
        "Z3MAU3lzdGVtLlJ1bnRpbWUuQ29tcGlsZXJTZXJ2aWNlcwBDb21waWxhdGlvblJlbGF4YXRpb25zQXR0cmlidXRlAFJ1bnRpbWVDb21wYXRpYmlsaXR5QXR0cmlidXRl"+
        "AFFNU3BpcmFsMTA1AFN0cnVjdExheW91dEF0dHJpYnV0ZQBMYXlvdXRLaW5kAE1hdGgAU3FydABJbnZhbGlkT3BlcmF0aW9uRXhjZXB0aW9uAENvcwBTaW4ARG91Ymxl"+
        "AFN0cmluZwBDb25jYXQAQ2VpbGluZwBJc0luZmluaXR5AElzTmFOAE1pbgBUb0FycmF5ADw+Y19fRGlzcGxheUNsYXNzMQA8LmN0b3I+Yl9fMABDb21wYXJlVG8AQ29t"+
        "cGFyaXNvbmAxAENvbXBhcmVyYDEAQ3JlYXRlAEFycmF5AElDb21wYXJlcmAxAFNvcnQAQ29tcGlsZXJHZW5lcmF0ZWRBdHRyaWJ1dGUARW51bWVyYXRvcgBHZXRFbnVt"+
        "ZXJhdG9yAGdldF9DdXJyZW50AGdldF9JdGVtAE1vdmVOZXh0AElEaXNwb3NhYmxlAERpc3Bvc2UAQXRhbjIASW50MzIAVHJ5R2V0VmFsdWUAc2V0X0l0ZW0AU3lzdGVt"+
        "LkNvcmUASGFzaFNldGAxAEtleUNvbGxlY3Rpb24AZ2V0X0tleXMAQ29udGFpbnMAUmV2ZXJzZQBnZXRfSGFzVmFsdWUAR2V0VmFsdWVPckRlZmF1bHQAb2sAPD40X190"+
        "aGlzADxBcmNPSz5iX18wADw+Y19fRGlzcGxheUNsYXNzNQBsaXN0ADxUcmFjZT5iX18zADw+Y19fRGlzcGxheUNsYXNzOAA8PmNfX0Rpc3BsYXlDbGFzc2EAQ1MkPD44"+
        "X19sb2NhbHM5AGxpbQA8Q2hlY2tQYXRoPmJfXzcAQm9vbGVhbgBSZW1vdmVSYW5nZQBUYW4AQnl0ZQBSZW1vdmVBdABOWE9wZW4uVXRpbGl0aWVzAFRhZwBHZXRSb290"+
        "AFRhZ2dlZE9iamVjdABnZXRfVGFnAENBTU9iamVjdABHZXRNZW1iZXJzAGdldF9DQU1TZXR1cABOQ0dyb3VwQ29sbGVjdGlvbgBnZXRfQ0FNR3JvdXBDb2xsZWN0aW9u"+
        "AE1pbGxPcmllbnRHZW9tQnVpbGRlcgBDcmVhdGVNaWxsT3JpZW50R2VvbUJ1aWxkZXIAT3JpZW50R2VvbUJ1aWxkZXIAQ2FydGVzaWFuQ29vcmRpbmF0ZVN5c3RlbQBn"+
        "ZXRfTWNzAENvb3JkaW5hdGVTeXN0ZW0AZ2V0X09yaWdpbgBHZXREaXJlY3Rpb25zAEJ1aWxkZXIARGVzdHJveQBNZW1iZXJ3aXNlQ2xvbmUAcGxhbmVfdHlwZQBvcmln"+
        "aW4AbWF0cml4AFVGU2Vzc2lvbgBHZXRVRlNlc3Npb24AVUZQYXJhbQBnZXRfUGFyYW0AQXNrVGFnVmFsdWUATlhPYmplY3RNYW5hZ2VyAEdldABYZm9ybQBNYXRyaXgz"+
        "eDMAZ2V0X09yaWVudGF0aW9uAFp4AFp5AFp6ADxUb3BvbG9neT5iX18wAENTJDw+OV9fQ2FjaGVkQW5vbnltb3VzTWV0aG9kRGVsZWdhdGUxAEdldFBhcmVudABnZXRf"+
        "Q2FtYm5kAENhbUdlb21UeXBlAEFza0JvdW5kYXJpZXMAQXNrSW50VmFsdWUASW50UHRyAEFza0JvdW5kYXJ5RGF0YQBDYW1Cb3VuZGFyeVR5cGUAYm91bmRhcnlfdHlw"+
        "ZQBBc2tCb3VuZGFyeUl0ZW1zAEFza0l0ZW1FbnRpdHkARWRnZQBDdXJ2ZQBCb2R5AEdldEJvZHkAVUZNb2RsAGdldF9Nb2RsAEFza0N1cnZlUG9pbnRzAEFza0JvdW5k"+
        "aW5nQm94AEFza0RvdWJsZVZhbHVlAFR5cGVzAFN1YnR5cGVzAEdldFR5cGVBbmRTdWJ0eXBlAE1pbGxVc2VyRGVmaW5lZABOWE9iamVjdABBdHRyaWJ1dGVUeXBlAEhh"+
        "c1VzZXJBdHRyaWJ1dGUAR2V0SW50ZWdlclVzZXJBdHRyaWJ1dGUAUGxhbmFyTWlsbGluZwBnZXRfTmFtZQBnZXRfVmFsdWUAVUZVZG9wAGdldF9VZG9wAEFza09wZXIA"+
        "VUZPcGVyAGdldF9PcGVyAEFza1BhdGgAb3BfRXF1YWxpdHkAVUZQYXRoAGdldF9QYXRoAEluaXRUb29sUGF0aABTcGluZGxlT24Ac3BlZWQAbWF4cnBtAHJhbmdlAFNw"+
        "aW5kbGVNb2RlAERpcmVjdGlvbgBkaXJlY3Rpb24Ac3BlZWRfZmxhZwBtYXhycG1fZmxhZwByYW5nZV9mbGFnAENyZWF0ZVNwaW5kbGVPbgBMaW5lYXJNb3Rpb24AcG9z"+
        "aXRpb24AdG9vbF9heGlzAGZlZWRfdmFsdWUARmVlZFVuaXQAZmVlZF91bml0AE1vdGlvblR5cGUAQ3JlYXRlTGluZWFyTW90aW9uAEhlbGljYWxNb3Rpb24Ac3RhcnQA"+
        "c3RhcnRfdG9vbF9heGlzAGVuZABlbmRfdG9vbF9heGlzAGFyY19heGlzAGFyY19jZW50ZXIAYXJjX3JhZGl1cwB0b2xlcmFuY2UAdGltZXMAbWF0ZXJpYWxfc2lkZQBT"+
        "aGFwZQBDcmVhdGVIZWxpY2FsTW90aW9uAENpcmN1bGFyTW90aW9uAENyZWF0ZUNpcmN1bGFyTW90aW9uAEVuZFRvb2xQYXRoAEFwcGVuZFVkZQBQYXRoRXZlbnQAR2V0"+
        "TGFzdEV2ZW50AFVkZQBHZXRVZGUAVWRlUGFyYW1ldGVyAEdldFBhcmFtZXRlcgBzZXRfT3B0aW9uVGV4dABzZXRfUGFyYW1ldGVyQWN0aXZlAHNldF9Eb3VibGVWYWx1"+
        "ZQBTZXRVZGUAZ2V0X051bWJlck9mVG9vbHBhdGhFdmVudHMAQ2FtUGF0aE1vdGlvblNoYXBlVHlwZQBJc1Rvb2xwYXRoRXZlbnRBTW90aW9uAERlbGV0ZU9uZUV2ZW50"+
        "AEdldFRvb2xwYXRoRXZlbnRUeXBlAEdldFBhdGgAU2F2ZVBhdGgAUGF0aExpbmVhck1vdGlvbgBOZXdQYXRoTGluZWFyTW90aW9uAFBhdGhDaXJjdWxhck1vdGlvbgBO"+
        "ZXdQYXRoQ2lyY3VsYXJNb3Rpb24AUGF0aEhlbGl4TW90aW9uAE5ld1BhdGhIZWxpeE1vdGlvbgBzZXRfRW5kUG9pbnQAc2V0X1Rvb2xBeGlzAHNldF9Nb3Rpb25UeXBl"+
        "AHNldF9Jc0N1c3RvbUZlZWRyYXRlAENhbVBhdGhGZWVkVW5pdFR5cGUAU2V0RmVlZHJhdGUAQXBwZW5kTGluZWFyTW90aW9uAHNldF9BcmNDZW50ZXIAc2V0X0FyY1Jh"+
        "ZGl1cwBzZXRfQXJjQXhpcwBDYW1QYXRoRGlyAHNldF9EaXJlY3Rpb24Ac2V0X051bWJlck9mUmV2b2x1dGlvbnMAQXBwZW5kSGVsaXhNb3Rpb24AQXBwZW5kQ2lyY3Vs"+
        "YXJNb3Rpb24AQXNrMmRWYWx1ZQBHZXRGaXJzdEV2ZW50AEdldE5leHQAVHJhbnNpZW50T2JqZWN0AElzVG9vbHBhdGhFdmVudFVkZQBTdHJpbmdDb21wYXJpc29uAEVx"+
        "dWFscwBnZXRfRG91YmxlVmFsdWUAZ2V0X09wdGlvblRleHQAb3BfSW5lcXVhbGl0eQBHZXRMaW5lYXJNb3Rpb24AR2V0Q2lyY3VsYXJNb3Rpb24AR2V0SGVsaXhNb3Rp"+
        "b24AZ2V0X0VuZFBvaW50AEdldEZlZWRyYXRlAGdldF9EaXJlY3Rpb24AZ2V0X0FyY0NlbnRlcgBnZXRfQXJjUmFkaXVzAEFwcGVuZExpbmUAQXBwZW5kAFNldEludFZh"+
        "bHVlAFNldERvdWJsZVZhbHVlAFNldDJkVmFsdWUAU2Vzc2lvbgBHZXRTZXNzaW9uAFBhcnRDb2xsZWN0aW9uAGdldF9QYXJ0cwBnZXRfV29yawBVbmRvTWFya0lkAE1h"+
        "cmtWaXNpYmlsaXR5AFNldFVuZG9NYXJrAElzVG9vbFBhdGhMb2NrZWQAT3BlcmF0aW9uQ29sbGVjdGlvbgBnZXRfQ0FNT3BlcmF0aW9uQ29sbGVjdGlvbgBQbGFuYXJN"+
        "aWxsaW5nQnVpbGRlcgBDcmVhdGVQbGFuYXJNaWxsaW5nQnVpbGRlcgBPcGVyYXRpb25CdWlsZGVyAGdldF9Qb3N0VG9vbFBhdGhFeGl0AFVzZXJEZWZpbmVkT3ByAFNl"+
        "dFN0YXR1c1RvUmVnZW5lcmF0ZQBBc2tQYXRoRXhpc3RzAERlbGV0ZVRvb2xQYXRoAERlbGV0ZVVuZG9NYXJrAEdlbmVyYXRlVG9vbFBhdGgAR2V0U3RhdHVzAFVuZG9U"+
        "b01hcmsAQWdncmVnYXRlRXhjZXB0aW9uAEdldFJlYWxVc2VyQXR0cmlidXRlADw+Y19fRGlzcGxheUNsYXNzMgA8U2F2ZT5iX18wADxTYXZlPmJfXzEAVXBkYXRlAE9w"+
        "dGlvbgBTZXRVc2VyQXR0cmlidXRlAEFjdGlvbmAyAERsbEltcG9ydEF0dHJpYnV0ZQB1c2VyMzIuZGxsAGdkaTMyLmRsbABrZXJuZWwzMi5kbGwARW52aXJvbm1lbnQA"+
        "Z2V0X05ld0xpbmUAUmVwbGFjZQBSZW1vdmUAU3lzdGVtLkdsb2JhbGl6YXRpb24AQ3VsdHVyZUluZm8AZ2V0X0ludmFyaWFudEN1bHR1cmUASUZvcm1hdFByb3ZpZGVy"+
        "AENvbnRhaW5zS2V5AG9wX0V4cGxpY2l0AGdldF9DYXBhY2l0eQBUeXBlAFJ1bnRpbWVUeXBlSGFuZGxlAEdldFR5cGVGcm9tSGFuZGxlAE1hcnNoYWwAU2l6ZU9mAGdl"+
        "dF9MZW5ndGgAU2hvd1dpbmRvdwBUcmltAE51bWJlclN0eWxlcwBUcnlQYXJzZQBhcgBzYwBGdW5jYDIAPERyYXc+Yl9fMwBDUyQ8PjhfX2xvY2FsczYAPERyYXc+Yl9f"+
        "NABUb0ludDY0AGdldF9NZXNzYWdlAFB0clRvU3RydWN0dXJlAEFsbG9jSEdsb2JhbABXcml0ZUludDMyAFdyaXRlSW50MTYAR2V0TGFzdFdpbjMyRXJyb3IAR0MAS2Vl"+
        "cEFsaXZlAEZyZWVIR2xvYmFsAFVGVWkAZ2V0X1VpAEdldERlZmF1bHRQYXJlbnQAQ0FNU2Vzc2lvbgBnZXRfQ0FNU2Vzc2lvbgBQYXRoRGlzcGxheQBnZXRfUGF0aERp"+
        "c3BsYXkAU2hvd1Rvb2xQYXRoAC5jY3RvcgBnZXRfSXNCYXRjaABMaXN0aW5nV2luZG93AGdldF9MaXN0aW5nV2luZG93AE9wZW4AV3JpdGVMaW5lAE5YRXhjZXB0aW9u"+
        "AGdldF9FcnJvckNvZGUATG9ja1VnQWNjZXNzAFVubG9ja1VnQWNjZXNzADw+Y19fRGlzcGxheUNsYXNzMwBDUyQ8PjhfX2xvY2FsczIAUG9pbnRCYXNlTWV0aG9kAGhv"+
        "dwB0YWcAYW5zd2VyADxQaWNrPmJfXzAAUG9pbnRDb25zdHJ1Y3QAQmFzZVBhcnQAVW5pdHMAZ2V0X1BhcnRVbml0cwBJc0NhbVNlc3Npb25Jbml0aWFsaXplZABHZXRD"+
        "YW1FeGl0T2JqZWN0AEFza1Vkb3AAUHVycG9zZQBBc2tQdXJwb3NlAEVuY29kaW5nAGdldF9VVEY4AENvbnZlcnQARnJvbUJhc2U2NFN0cmluZwBHZXRTdHJpbmcAAAAA"+
        "ACEdBEMEOwQ1BDIEPgQ5BCAAPgRCBEAENQQ3BD4EOgQuAAELMAAuACMAIwAjAAAHIAAvACAAADsfBEAEPgQyBDUEQARMBEIENQQgAEcEOARBBDsEPgQyBEsENQQgAD8E"+
        "MARABDAEPAQ1BEIEQARLBC4AAWMoBDAEMwQgAFgAWQAgADQEPgQ7BDYENQQ9BCAAMQRLBEIETAQgADEEPgQ7BEwESAQ1BCAAPQRDBDsETwQgADgEIAA0BD4EIAA4ADAA"+
        "JQAgADQEOAQwBDwENQRCBEAEMAQuAAF/HwRABD4EMgQ1BEAETARCBDUEIAAzBDsEQwQxBDgEPQRDBCwAIAA/BEAEOAQ/BEMEQQQ6BDgEIAA4BCAASAQwBDMEIABaAC4A"+
        "IAAUBD4EPwRDBEEEOgQwBDUEQgRBBE8EIAA0BD4EIAAxADAAMAAwACAAQQQ7BD4EUQQyBC4AAXUXBDAENAQwBDkEQgQ1BCAAPwQ+BDsEPgQ2BDgEQgQ1BDsETAQ9BEsE"+
        "NQQgAD8EPgQ0BDAERwQ4BCwAIAA+BDEEPgRABD4EQgRLBCAAOAQgAD0ENQQ+BEIEQAQ4BEYEMARCBDUEOwRMBD0ESwQ5BCAAUgAuAAGAiyAEMAQ0BDgEQwRBBCAAMgQ4"+
        "BD0EQgQ+BDIEPgQ5BCAAOwQ4BD0EOAQ4BCAARgQ1BD0EQgRABDAEIABEBEAENQQ3BEsEIAA0BD4EOwQ2BDUEPQQgADEESwRCBEwEIAAxBD4EOwRMBEgENQQgADAAIAA4"+
        "BCAAPAQ1BD0ETARIBDUEIABEAC8AMgAuAAFFIwQ6BDAENgQ4BEIENQQgADQEOwQ4BD0EQwQgAD0EMAQ6BDsEPgQ9BD0EPgQzBD4EIAAyBEAENQQ3BDAEPQQ4BE8ELgAB"+
        "SxcEMAQ0BDAEOQRCBDUEIABDBDMEPgQ7BCAAMgRABDUENwQwBD0EOARPBCAAPgRCBCAAMAAsADEAsAAgADQEPgQgADQANQCwAC4AASMfBEMEQQRCBDAETwQgADMENQQ+"+
        "BDwENQRCBEAEOARPBC4AAUUaBD4EPQRCBEMEQAQgAD0ENQQgADcEMAQ8BDoEPQRDBEIEIAA4BDsEOAQgAEEEOwQ4BEgEOgQ+BDwEIAA8BDAEOwQuAAErHQQ1BDoEPgRA"+
        "BEAENQQ6BEIEPQQwBE8EIAA0BEMEMwQwBCAAWABZAC4AAS8UBEMEMwQwBCAAWABZACAAPwRABDUEMgRLBEgEMAQ1BEIEIAAxADgAMACwAC4AAYCDIQQ1BEIEOgQwBCAA"+
        "PgQxBEAEMAQxBD4EQgQ6BDgEIABBBDsEOARIBDoEPgQ8BCAAMgQ1BDsEOAQ6BDAELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAASAQwBDMEIABYAFkAIAA4BCAAQAQwBDcE"+
        "PAQ1BEAESwQgADMEQAQwBD0EOAQuAAGAjSMENwQ6BDgEOQQgAD8ENQRABDUERQQ+BDQEIAAyBD0ENQQgADQEPgRBBEIEQwQ/BD0EPgQ5BCAAPgQxBDsEMARBBEIEOAQu"+
        "ACAAEgRLBDEENQRABDgEQgQ1BCAARARABDUENwRDBCAAPAQ1BD0ETARIBDUEMwQ+BCAANAQ4BDAEPAQ1BEIEQAQwBC4AAYDpHgRBBEIEQAQ+BDIEPgQ6BCAAOAQ7BDgE"+
        "IABDBDcEOgQwBE8EIAA/BDUEQAQ1BDwESwRHBDoEMAQgAEAEMAQ3BDQENQQ7BE8ENQRCBCAAOgQwBEAEPAQwBD0EIAA9BDAEIAA9BDUENAQ+BEEEQgRDBD8EPQRLBDUE"+
        "IAA0BDsETwQgAD4ENAQ9BD4EOQQgAEIEPgRHBDoEOAQgADIEQAQ1BDcEMAQ9BDgETwQgADcEPgQ9BEsELgAgACMEPAQ1BD0ETARIBDgEQgQ1BCAANAQ4BDAEPAQ1BEIE"+
        "QAQgAEQEQAQ1BDcESwQuAAFHHQQ1BEIEIAA0BD4EPwRDBEEEQgQ4BDwEPgQzBD4EIAA/BEMEQgQ4BCAAPAQ1BDYENARDBCAAMgQ4BEIEOgQwBDwEOAQuAAE1IAQwBDcE"+
        "QARLBDIEIABABDAEQQRHBFEEQgQ9BD4EMwQ+BCAAOgQ+BD0EQgRDBEAEMAQuAAFFHQQ1BD4ENAQ9BD4ENwQ9BDAERwQ9BD4ENQQgAD8ENQRABDUEQQQ1BEcENQQ9BDgE"+
        "NQQgADoEPgQ9BEIEQwRABDAELgABgMsSBEsEMQRABDAEPQQ9BEsEOQQgAEIEOAQ/BCAAPQQ1BCAAQQQ+BDIEPwQwBDQEMAQ1BEIEIABBBCAAOgQ+BD0EQgRDBEAEPgQ8"+
        "BC4AIAASBEsEMQQ1BEAEOARCBDUEIACrAFMAcABpAHIAYQBsACAAUABvAGMAawBlAHQAIAC3ACAAEAQyBEIEPgS7ACAAOAQ7BDgEIACrAB8EPgQgADoEPgQ9BEIEQwRA"+
        "BEMEIABBBCAAPgRBBEIEQAQ+BDIEOgQwBDwEOAS7AC4AAVMkBEAENQQ3BDAEIABBBCAAPwRABDgEPwRDBEEEOgQ+BDwEIAA9BDUEIAA/BD4EPAQ1BEkEMAQ1BEIEQQRP"+
        "BCAAMgQgADoEMARABDwEMAQ9BC4AAYCVIgQ+BEcEOgQwBCAAMgRABDUENwQwBD0EOARPBCAAPwQ+BD8EMAQ7BDAEIAA9BDAEIAA+BEEEQgRABD4EMgQ+BDoELAAgADcE"+
        "MAQgADMEQAQwBD0EOARGBEMEIAA4BDsEOAQgAEEEOwQ4BEgEOgQ+BDwEIAAxBDsEOAQ3BDoEPgQgADoEIABBBEIENQQ9BDoENQQuAAGApRIEOAQ9BEIEPgQyBDAETwQg"+
        "ADsEOAQ9BDgETwQgADcEMAQ0BDUEMgQwBDUEQgQgADMEQAQwBD0EOARGBEMELgAgACMEPAQ1BD0ETARIBDgEQgQ1BCAAQAQwBDQEOARDBEEEIAAyBDgEPQRCBDAEIAA4"+
        "BDsEOAQgADIESwQxBDUEQAQ4BEIENQQgADQEQARDBDMEQwROBCAAQgQ+BEcEOgRDBC4AAYCrHQQwBDoEOwQ+BD0EPQQ+BDUEIAAyBEAENQQ3BDAEPQQ4BDUEIAA/BDUE"+
        "QAQ1BEEENQQ6BDAENQRCBCAAQQRCBDUEPQQ6BEMEIAA4BDsEOAQgAD4EQQRCBEAEPgQyBD4EOgQuACAAGAQ3BDwENQQ9BDgEQgQ1BCAANAQ7BDgEPQRDBCwAIABDBDME"+
        "PgQ7BCAAWABZACAAOAQ7BDgEIABCBD4ERwQ6BEMELgABQR0ENQQgAEMENAQwBDsEPgRBBEwEIAA/BD4EQQRCBEAEPgQ4BEIETAQgAEIEQAQwBDUEOgRCBD4EQAQ4BE4E"+
        "LgABXxEEPgQ7BDUENQQgADMAMAAwACAAMAAwADAAIAA0BDIEOAQ2BDUEPQQ4BDkELgAgACMEMgQ1BDsEOARHBEwEQgQ1BCAASAQwBDMEIABYAFkAIAA4BDsEOAQgAFoA"+
        "LgABPx0ENQQ0BD4EQQRCBDAEQgQ+BEcEPQRLBDkEIAA3BDAENwQ+BEAEIABYAFkAIAAyBCAAQgQ+BEcEOgQ1BCAAAUEuACAAHwRABD4EMgQ1BEAETARCBDUEIABSACwA"+
        "IAA/BEAEOAQ/BEMEQQQ6BCAAOAQgADoEPgQ9BEIEQwRABC4AAUEhBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAASAQwBDMEPgQyBCAANAQ7BE8EIABBBD8EOARABDAE"+
        "OwQ4BC4AASshBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAMgQ4BEIEOgQ+BDIELgABayQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDkEIABSACAAQQQ7BDgESAQ6BD4E"+
        "PAQgADwEMAQ7BCAANAQ7BE8EIAA0BDAEPQQ9BD4EMwQ+BCAAQwQzBDsEMAQgADoEMARABDwEMAQ9BDAELgABEx0EMAQgADIEOARCBDoENQQgAAFTIABEBDgEOgRBBDgE"+
        "QAQ+BDIEMAQ9BD0ESwQ5BCAAUgAgAD0ENQQgAD8EPgQ8BDUESQQwBDUEQgRBBE8ELgAgABwEMAQ6BEEEOAQ8BEMEPAQgAAE9IAA8BDwELgAgABgEQQQ/BD4EOwRMBDcE"+
        "QwQ5BEIENQQgADAENAQwBD8EQgQ4BDIEPQRLBDkEIABSAC4AAYCHIwQzBD4EOwQgADoEPgQ9BEIEQwRABDAEIAA9BDUEIAAyBDwENQRJBDAENQRCBCAARAQ4BDoEQQQ4"+
        "BEAEPgQyBDAEPQQ9BEsEOQQgAFIALgAgABIESwQxBDUEQAQ4BEIENQQgADAENAQwBD8EQgQ4BDIEPQRLBDkEIABABDUENgQ4BDwELgABVyQEOAQ6BEEEOARABD4EMgQw"+
        "BD0EPQRLBDkEIABSACAAPQQwBEAEQwRIBDAENQRCBCAANwQwBDcEPgRABCAANAQ+BCAAPgRBBEIEQAQ+BDIEOgQwBC4AAVcdBDUEIAA+BEEEQgQwBDsEPgRBBEwEIAA8"+
        "BDUEQQRCBDAEIAA0BDsETwQgAD8EQAQ+BEUEPgQ0BDAEIABGBDUEPQRCBEAEMAQgAEQEQAQ1BDcESwQuAAGAgyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAAyBDgE"+
        "QgQ6BD4EMgQuACAAIwQyBDUEOwQ4BEcETARCBDUEIABIBDAEMwQgADgEOwQ4BCAAMgRLBDEENQRABDgEQgQ1BCAAPAQ1BD0ETARIBEMETgQgAD4EMQQ7BDAEQQRCBEwE"+
        "LgABPR0ENQQgAD0EMAQ5BDQENQQ9BD4EIAA0BD4EQQRCBEMEPwQ9BEsERQQgADoEPgQ9BEIEQwRABD4EMgQuAAFpHgQxBD0EMARABEMENgQ1BD0EPgQgAEEEOwQ4BEgE"+
        "OgQ+BDwEIAA8BD0EPgQzBD4EIAA+BEEEQgQwBEIEOgQ+BDIELgAgACMEPAQ1BD0ETARIBDgEQgQ1BCAASAQwBDMEIABYAFkALgABQRIESwQxBDUEQAQ4BEIENQQgADME"+
        "QARDBD8EPwRDBCAAMwQ1BD4EPAQ1BEIEQAQ4BDgEIABBBCAATQBDAFMALgABLyMEQQRCBDAEPQQ+BDIEQwQgAEIEQAQ1BDEEQwQ1BEIEQQRPBCAATQBDAFMALgABKx0E"+
        "NQQ6BD4EQARABDUEOgRCBD0ESwQ1BCAAPgRBBDgEIABNAEMAUwAuAAExUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALAAgADoEPgQ9BEIEQwRABCAAAQUuACAA"+
        "ADsdBDUEOAQ3BDIENQRBBEIEPQRLBDkEIABCBDgEPwQgAD8EOwQ+BEEEOgQ+BEEEQgQ4BCAATgBYACAAAQMuAACAkx0ENQQ6BD4EQARABDUEOgRCBD0EMARPBCAAPwQ7"+
        "BD4EQQQ6BD4EQQRCBEwELgAgACMEOgQwBDYEOARCBDUEIAA/BDsEPgRBBDoEPgRBBEIETAQsACAAPwQwBEAEMAQ7BDsENQQ7BEwEPQRDBE4EIABYAFkAIAAyBEsEMQRA"+
        "BDAEPQQ9BD4EOQQgAE0AQwBTAC4AAYDXHwQ7BD4EQQQ6BD4EQQRCBEwEIAA9BDAEOgQ7BD4EPQQ1BD0EMAQgAD4EQgQ9BD4EQQQ4BEIENQQ7BEwEPQQ+BCAAWABZACAA"+
        "MgRLBDEEQAQwBD0EPQQ+BDkEIABNAEMAUwAuACAAHwRABD4EMgQ1BEAETARCBDUEIABTAHAAZQBjAGkAZgB5ACAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMA"+
        "IAA4BCAATQBDAFMALgAgAB0EPgRABDwEMAQ7BEwEIAAyBCAATQBDAFMAIAAoAAEFRwA3AAAFLAAgAAAFKQAuAABHFwQwBDQEMAQ5BEIENQQgAEYAbABvAG8AcgAgADIE"+
        "IAA+BDoEPQQ1BCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAFzHwQ7BD4EQQQ6BD4EQQRCBEwEIABGAGwAbwBvAHIAIAA0BD4EOwQ2BD0EMAQgADEESwRCBEwE"+
        "IAA/BDAEQAQwBDsEOwQ1BDsETAQ9BDAEIABYAFkAIAAyBEsEMQRABDAEPQQ9BD4EOQQgAE0AQwBTAC4AAS8fBEAEPgQyBDUEQARMBEIENQQgADIESwRBBD4EQgRDBCAA"+
        "RgBsAG8AbwByAC4AAYF9EgQgAD4EPwQ1BEAEMARGBDgEOAQgAEMEOgQwBDYEOARCBDUEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADgEIABGAGwAbwBv"+
        "AHIALgAgABIESwQxBDUEQAQ4BEIENQQgADMEQAQwBD0ETAQgADQEPQQwBCAAQQQgAD4EQQRCBEAEPgQyBDoEMAQ8BDgEIAA4BDsEOAQgADcEMAQ8BDoEPQRDBEIESwQ1"+
        "BCAAOgQ+BD0EQgRDBEAESwQuACAAFAQ7BE8EIAAyBD0ENQRIBD0ENQQzBD4EIAA6BD4EPQRCBEMEQAQwBCAAOARBBD8EPgQ7BEwENwRDBDkEQgQ1BCAATQBhAHQAZQBy"+
        "AGkAYQBsACAAUwBpAGQAZQAgAD0AIABJAG4AcwBpAGQAZQAuACAAHgRBBEIEMAQyBEwEQgQ1BCAAQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgAD8EQwRB"+
        "BEIESwQ8BDgELgABKRIESwRABD4ENgQ0BDUEPQQ9BDAETwQgADMEQAQwBD0EOARGBDAELgABgLMdBEMENgQ1BD0EIAA+BDQEOAQ9BCAAPQQwBEAEQwQ2BD0ESwQ5BCAA"+
        "OgQ+BD0EQgRDBEAELgAgAB4EQQRCBEAEPgQyBDoEOAQgADQEPgQ7BDYEPQRLBCAAOwQ1BDYEMARCBEwEIAAyBD0EQwRCBEAEOAQgADgEIAA9BDUEIABBBD4ENAQ1BEAE"+
        "NgQwBEIETAQgADQEQARDBDMEOARFBCAAOgQ+BD0EQgRDBEAEPgQyBC4AAVshBDsEOARIBDoEPgQ8BCAAQQQ7BD4ENgQ9BEsENQQgADMEQAQwBD0EOARGBEsELgAgACME"+
        "PwRABD4EQQRCBDgEQgQ1BCAAMwQ1BD4EPAQ1BEIEQAQ4BE4ELgABQR0EMAQ7BD4ENgQ1BD0EOAQ1BCAAQARRBDEENQRABCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIA"+
        "aQBlAHMALgABRRMEQAQwBD0EOARGBEsEIAA6BDAEQQQwBE4EQgRBBE8EIAA4BDsEOAQgAD8ENQRABDUEQQQ1BDoEMAROBEIEQQRPBC4AAX0UBDsETwQgAD4EPwQ1BEAE"+
        "MARGBDgEOAQgAFYAMQAuADAAMwAgAD8EQAQ+BDIENQRABEwEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAAzBEAEQwQ/BD8ESwQgADMENQQ+BDwE"+
        "NQRCBEAEOAQ4BC4AAUEdBDUEPwQ+BDsEPQRLBDUEIAA0BDAEPQQ9BEsENQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AAYELEgQgAE0AYQBpAG4AIACS"+
        "ISAAQwB1AHQAIABQAGEAdAB0AGUAcgBuACAAMgRLBDEENQRABDgEQgQ1BCAARgBvAGwAbABvAHcAIABQAGEAcgB0ACAAOAQgAD8EPgQyBEIEPgRABDgEQgQ1BCAARwBl"+
        "AG4AZQByAGEAdABlAC4AIAAgBDUENgQ4BDwEIABTAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0ACAANwQwBDQEMARRBEIEQQRPBCAAMgQgAEAENQQ0BDAEOgRCBD4EQAQ1"+
        "BCAAQQQ/BDgEQAQwBDsEOAQuACAAGgQ+BDQEIABDAHUAdAAgAFAAYQB0AHQAZQByAG4AIABOAFgAIAABQx4EQgQ6BEAESwRCBDAETwQgADMEQAQwBD0EOARGBDAEIABQ"+
        "AGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAGA4RQEOwRPBCAATQBJAEwATABfAFUAUwBFAFIAIABWADEALgAwADMAIAA4BEEEPwQ+BDsETAQ3BEMEOQRCBDUE"+
        "IAAwBDIEQgQ+BDwEMARCBDgERwQ1BEEEOgRDBE4EIAA/BDsEPgRBBDoEPgRBBEIETAQgADMEQAQwBD0EOARGBC4AIAASBCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUA"+
        "VAAgADwEPgQ2BD0EPgQgADcEMAQ0BDAEQgRMBCAAPwQ7BD4EQQQ6BD4EQQRCBEwEIAAyBEAEQwRHBD0EQwROBC4AAT0fBEMEQQRCBDAETwQgAEEEQgRABD4EOgQwBCAA"+
        "UABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABXR0ENQQgAD0EMAQ5BDQENQQ9BDAEIAA4BEEERQQ+BDQEPQQwBE8EIAAzBDUEPgQ8BDUEQgRABDgETwQgAFAA"+
        "YQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AAX0YBEEEPwQ+BDsETAQ3BEMEOQRCBDUEIABGBDUEPwQ+BEcEOgQ4BCAAPwQ+BDsEPQRLBEUEIABABFEEMQQ1BEAE"+
        "IAA4BDsEOAQgADoEQAQ4BDIESwRFBCAAMgQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AAVsfBEAEPgQyBDUEQARMBEIENQQgADoEPgQ+BEAENAQ4BD0E"+
        "MARCBEsEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAsACAAOgQ+BD0EQgRDBEAEIAABdS4AIAASBEsEMQQ1BEAEOARCBDUEIAA/BDsEPgRBBDoEQwROBCAA"+
        "RgQ1BD8EPgRHBDoEQwQsACAAPwQwBEAEMAQ7BDsENQQ7BEwEPQRDBE4EIABYAFkAIAAyBEsEMQRABDAEPQQ9BD4EOQQgAE0AQwBTAC4AAYClLQQ7BDUEPAQ1BD0EQgRL"+
        "BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA9BDAERQQ+BDQETwRCBEEETwQgAD0EMAQgAEAEMAQ3BD0ESwRFBCAAMgRLBEEEPgRCBDAERQQuACAAHwRA"+
        "BD4EMgQ1BEAETARCBDUEIAA/BDsEPgRBBDoEPgRBBEIETAQgADoEPgQ9BEIEQwRABDAEIAABLRIESwRABD4ENgQ0BDUEPQQ9BD4ENQQgAEAENQQxBEAEPgQgADQEPQQw"+
        "BC4AAT0dBDUEPgQ0BD0EPgQ3BD0EMARHBD0ESwQ5BCAAQQRCBEsEOgQgADMEQAQwBD0EOARGBCAANAQ9BDAELgABgIkgBDAENwRABEsEMgQgAFAAYQByAHQAIABCAG8A"+
        "dQBuAGQAYQByAGkAZQBzAC4AIAAfBEAEPgQyBDUEQARMBEIENQQsACAARwRCBD4EIAAyBEsEMQRABDAEPQRLBCAARgQ1BDsESwQ1BCAAQARRBDEEQAQwBCAAOAQgADoE"+
        "QAQ4BDIESwQ1BC4AAYCJGgQwBDYENAQwBE8EIABBBEIEQAQ+BDoEMAQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACAANAQ+BDsENgQ9BDAEIAA3BDAENAQw"+
        "BDIEMARCBEwEIAA+BDQEOAQ9BCAANwQwBDwEOgQ9BEMEQgRLBDkEIAA6BD4EPQRCBEMEQAQuAAFNHQRDBDYEPQQwBCAAOgQ+BD0ERgQ1BDIEMARPBCAARARABDUENwQw"+
        "BCAAQQQgAD8EOwQ+BEEEOgQ4BDwEIABCBD4EQARGBD4EPAQuAAFbIgRABDUEMQRDBDUEQgRBBE8EIAA/BEAEMAQyBD4EQAQ1BDYEQwRJBDAETwQgAEQEQAQ1BDcEMAQg"+
        "AEEEIAAyBEAEMARJBDUEPQQ4BDUEPAQgAEMATABXAC4AAYC5HwRABD4EMgQ1BEAETARCBDUEIABEAC4AIAASBCAATQRCBD4EOQQgADIENQRABEEEOAQ4BCAAPQRDBDYE"+
        "PQQwBCAARgQ4BDsEOAQ9BDQEQAQ4BEcENQRBBDoEMARPBCAARARABDUENwQwBCAAQQQgAD8EOwQ+BEEEOgQ4BDwEIABCBD4EQARGBD4EPAQgADEENQQ3BCAAQwQzBDsE"+
        "PgQyBD4EMwQ+BCAAQAQwBDQEOARDBEEEMAQuAAFhFAQ7BDgEPQQwBCAAQAQ1BDYEQwRJBDUEOQQgAEcEMARBBEIEOAQgADwENQQ9BEwESAQ1BCAAMwQ7BEMEMQQ4BD0E"+
        "SwQgAEQEQAQ1BDcENQRABD4EMgQwBD0EOARPBC4AAWMhBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAANAQyBDgENgQ1BD0EOAQ5BC4AIAAfBEAEPgQyBDUEQARMBEIE"+
        "NQQgAEgEMAQzBCAAOAQgADIEQAQ1BDcEMAQ9BDgENQQuAAFFHwRABD4EMgQ1BEAETARCBDUEIAAxBDUENwQ+BD8EMARBBD0EQwROBCAAMgRLBEEEPgRCBEMEIAA4BCAA"+
        "TQBDAFMALgABZyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAAyBDgEQgQ6BD4EMgQgADIEQAQ1BDcEMAQ9BDgETwQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA/BDAE"+
        "QAQwBDwENQRCBEAESwQuAAFXHwRABD4EMgQ1BEAETARCBDUEIAA0BDsEOAQ9BEMEIAA4BCAAQwQzBD4EOwQgAD0EMAQ6BDsEPgQ9BD0EPgQzBD4EIAAyBEAENQQ3BDAE"+
        "PQQ4BE8ELgABE1EATQBfAFMAUABJAFIAQQBMAAA7HQRDBDYEPQQwBCAAPgQ/BDUEQAQwBEYEOARPBCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAFDHQQwBDcE"+
        "PQQwBEcETARCBDUEIAA/BDsEPgRBBDoEQwROBCAAOgQ+BD0ERgQ1BDIEQwROBCAARARABDUENwRDBC4AASNOAFgAIAA9BDUEIAAyBEsENAQwBDsEIAA/BEMEQgRMBC4A"+
        "AQEAD3MAcABpAG4AZABsAGUAAB1jAG8AbQBtAGEAbgBkAF8AcwB0AGEAdAB1AHMAAA1BAGMAdABpAHYAZQAAGXMAcABpAG4AZABsAGUAXwBtAG8AZABlAAAHUgBQAE0A"+
        "ACNzAHAAaQBuAGQAbABlAF8AZABpAHIAZQBjAHQAaQBvAG4AAAdDAEwAVwAAG3MAcABpAG4AZABsAGUAXwBzAHAAZQBlAGQAACdzAHAAaQBuAGQAbABlAF8AbQBhAHgA"+
        "aQBtAHUAbQBfAHIAcABtAACAqRIEIAA/BEMEQgQ4BCAANQRBBEIETAQgADQEPgQ/BD4EOwQ9BDgEQgQ1BDsETAQ9BEsENQQgADoEPgQ8BDAEPQQ0BEsELgAgACMEMQQ1"+
        "BEAEOARCBDUEIABVAEQARQAgADgEIAA9BDUEQQRCBDAEPQQ0BDAEQARCBD0ESwQ1BCAAQQQ+BDEESwRCBDgETwQgADgENwQgAD4EPwQ1BEAEMARGBDgEOAQuAAE9TgBY"+
        "ACAAPQQ1BCAAMgQ1BEAEPQRDBDsEIAA/BEMEQgRMBCAANAQ7BE8EIAA+BEcEOARBBEIEOgQ4BC4AAUUdBDUEIABDBDQEMAQ7BD4EQQRMBCAAPwRABD4EMgQ1BEAEOARC"+
        "BEwEIAA+BEcEOARBBEIEOgRDBCAAPwRDBEIEOAQuAAFJHgRBBEIEMAQ7BDgEQQRMBCAAQQQ+BDEESwRCBDgETwQgAD8EPgQ8BDgEPAQ+BCAAPAQwBEAEOgQ1BEAEPgQy"+
        "BCAATgBYAC4AATlOAFgAIAA9BDUEIAAyBEsENAQwBDsEIAA/BEMEQgRMBCAANAQ7BE8EIAA3BDAEPwQ4BEEEOAQuAAF3TgBYACAAPQQ1BCAAPwQ+BDQEQgQyBDUEQAQ0"+
        "BDgEOwQgADQEPgQ/BEMEQQQ6BDgEIAA0BEMEMwQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA/BDAEQAQwBDwENQRCBEAESwQgAD4EPwQ1BEAEMARGBDgEOAQuAAE/TgBY"+
        "ACAAOAQ3BDwENQQ9BDgEOwQgADoEPgQ7BDgERwQ1BEEEQgQyBD4EIAA0BDIEOAQ2BDUEPQQ4BDkELgABXR4EMQQ9BDAEQARDBDYENQQ9BEsEIAA/BD4EQQRCBD4EQAQ+"+
        "BD0EPQQ4BDUEIAA6BD4EPAQwBD0ENARLBCAAPwQ1BEAENQQ0BCAAQQQ/BDgEQAQwBDsETAROBC4AAXEdBDUEQgQgADoEPgQ8BDAEPQQ0BEsEIAA+BDEEPgRABD4EQgQ+"+
        "BDIEIABBBD8EOARABDAEOwQ4BC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAD8EPgQ0BDoEOwROBEcENQQ9BDgENQQgAEQATABMAC4AAVMfBEAEPgQyBDUEQARMBEIENQQg"+
        "AD4EMQQ+BEAEPgRCBEsEIAA4BCAAPQQwBD8EQAQwBDIEOwQ1BD0EOAQ1BCAASAQ/BDgEPQQ0BDUEOwRPBC4AATFOAFgAIAA4BDcEPAQ1BD0EOAQ7BCAAQgQ4BD8EIAA0"+
        "BDIEOAQ2BDUEPQQ4BE8EIAABbx8EQAQ+BDIENQRABDoEMAQgADoEPgQ+BEAENAQ4BD0EMARCBCAAOAQ7BDgEIAA/BD4ENAQwBEcEOAQgAD8EPgRBBDsENQQgADcEMAQ/"+
        "BDgEQQQ4BCAAPQQ1BCAAPwRABD4EOQQ0BDUEPQQwBC4AATVOAFgAIAA4BDcEPAQ1BD0EOAQ7BCAAPwQwBEAEMAQ8BDUEQgRABEsEIAA0BEMEMwQ4BC4AAUEXBDAEPwQ4"+
        "BEEETAQgAD4EPwQ1BEAEMARGBDgEOAQgAD0ENQQgAD8EPgQ0BEIEMgQ1BEAENgQ0BDUEPQQwBC4AARMeBD8ENQRABDAERgQ4BE8EIAABQyAAMwQ+BEIEPgQyBDAELgAg"+
        "AB8ENQRABDUEQQRHBFEEQgQgAEcENQRABDUENwQgAEcAZQBuAGUAcgBhAHQAZQAuAAEPLQRCBDAEPwQgABQgIAABFR8EQAQ+BDMEQAQwBDwEPAQwBCAAARsgACAAIAC3"+
        "ACAAIAAgABwENQRCBD4ENAQgAAEjIAAgACAAtwAgACAAIAATBDUEPgQ8BDUEQgRABDgETwQgAAEXGAQ9BEEEQgRABEMEPAQ1BD0EQgQgAAERIAAgACAAtwAgACAAIADY"+
        "AAEVIAA8BDwEIAAgACAAtwAgACAAIAABExIEQQRCBEAENQRHBD0EPgQ1BAERHwQ+BD8EQwRCBD0EPgQ1BAFHUwBwAGkAcgBhAGwAIABQAG8AYwBrAGUAdAAgACAAIAC3"+
        "ACAAIAAgAFoAIAAzBEAEMAQ9BDgERgQgADIEIABNAEMAUwAgAAENMAAuACMAIwAjACMAADcgACAAIAC3ACAAIAAgABcEMAQ0BDAEPQQ9BEsERQQgAD8EOwQ+BEEEOgQ+"+
        "BEEEQgQ1BDkEIAABGyAAIAAgALcAIAAgACAAWgAgADQEPQQwBCAAARUfBD4EIAA6BD4EPQRCBEMEQARDBAErHwRABE8EPAQ+BEMEMwQ+BDsETAQ9BDAETwQgAEEEPwQ4"+
        "BEAEMAQ7BEwEASEhBD8EOARABDAEOwRMBCAAEARABEUEOAQ8BDUENAQwBAEdIAAgACAAtwAgACAAIAATBEAEMAQ9BDgERgQgAAEhIAAgACAAtwAgACAAIAAjBEcEMARB"+
        "BEIEOgQ+BDIEIAABISAAIAAgALcAIAAgACAAFAQyBDgENgQ1BD0EOAQ5BCAAASdaACAAMgQgAE0AQwBTACAAIAAgALcAIAAgACAAEgQ1BEAERQQgAAEvIAAgACAAtwAg"+
        "ACAAIAAUBD0EPgQgAEEEIAA/BEAEOAQ/BEMEQQQ6BD4EPAQgAAEbIAAgACAAtwAgACAAIAAeBEIEMgQ+BDQEIAABDSgEMAQzBCAAWgAgAAEhIAA8BDwEIAAgACAAtwAg"+
        "ACAAIAAhBDsEPgRRBDIEIAABHSAAIAAgALcAIAAgACAAKAQwBDMEIABYAFkAIAABFyAAPAQ8BCAAKAA3BDAENAQwBD0EIAABAykAACUfBEAEOAQ/BEMEQQQ6BCAAPQQw"+
        "BCAAQQRCBDUEPQQ6BEMEIAABIyAAPAQ8BCAAIAAgALcAIAAgACAAHQQwBCAANAQ9BD4EIAABLyAAPAQ8BCAAIAAgALcAIAAgACAAHgQxBEUEPgQ0BCAAQQRCBDUEPQQ6"+
        "BDgEIAABETIESwQ6BDsETgRHBDUEPQQBDzIEOgQ7BE4ERwRRBD0EAQ9SACAAMgQgAFgAWQAgAAEVEAQ0BDAEPwRCBDgEMgQ9BEsEOQQBGyQEOAQ6BEEEOARABD4EMgQw"+
        "BD0EPQRLBDkEAT8gACAAIAC3ACAAIAAgACcEMARBBEIETAQgAEAEMAQ0BDgEQwRBBD4EMgQgAEMEPAQ1BD0ETARIBDUEPQQwBAEfEgQ4BD0EQgQ+BDIEPgQ1BCwAIABG"+
        "BDUEPQRCBEAEASMdBDAEOgQ7BD4EPQQ9BD4ENQQsACAAPQQwBEcEMAQ7BD4EASkSBDUEQARCBDgEOgQwBDsETAQ9BD4ENQQsACAAPQQwBEcEMAQ7BD4EARkgAFgAWQAg"+
        "ADIEIABNAEMAUwAgACAAIAABDyAAIAAgALcAIAAgACAAAQkQBDIEQgQ+BAEfEgRLBDEEQAQwBD0EPgQgADIEQARDBEcEPQRDBE4EARcUBDsEOAQ9BDAEIABFBD4ENAQw"+
        "BCAAARsgBDAENAQ4BEMEQQQgADIEOAQ9BEIEMAQgAAEjIAA8BDwEIAAgACAAtwAgACAAIAAdBDAEOgQ7BD4EPQQgAAEfsAAgACAAIAC3ACAAIAAgABAENwQ4BDwEQwRC"+
        "BCAAAQOwAAEFUwAgAAAhIAA+BDEELwA8BDgEPQQgACAAIAC3ACAAIAAgAEYAIAABLyAAPAQ8BC8APAQ4BD0EIAAgACAAtwAgACAAIAAdBDAEIAAyBEUEPgQ0BDUEIAAB"+
        "DyAAPAQ8BC8APAQ4BD0EAWMiBEAEMAQ1BDoEQgQ+BEAEOARPBCAAPwRABD4EMgQ1BEAENQQ9BDAELgAgABQEPgQ/BEMEQQQ6BDgEIAAyBD0EQwRCBEAETAQgADgEIAA9"+
        "BDAEQARDBDYEQwQgAD8EPgQgAAEJIAA8BDwELgABgMcfBEAEPgQzBEAEMAQ8BDwEPQQ+BDMEPgQgAEEEPgRFBEAEMAQ9BDUEPQQ4BE8EIAA0BDUEQgQwBDsEOAQgAD0E"+
        "NQRCBC4AIAAfBD4EQQQ7BDUEIAA4BDcEPAQ1BD0ENQQ9BDgEOQQgAD8EQAQ+BDIENQRABEwEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA4BCAA"+
        "NwQwBD8EQwRBBEIEOARCBDUEIABHAGUAbgBlAHIAYQB0AGUALgABgOMfBDUEQAQ1BDQEIAAyBEsEMgQ+BDQEPgQ8BCAAIwQfBCAAPwRABD4EMgQ1BEAETARCBDUEIAAy"+
        "BCAATgBYACAAQQRKBFEEPAQgADwEMARCBDUEQAQ4BDAEOwQwBCwAIAA+BEEEQgQwBEIEOgQ4BCwAIAA/BDUEQAQ1BEUEPgQ0BEsEIAA4BCAAQQRCBD4EOwQ6BD0EPgQy"+
        "BDUEPQQ4BE8EIABBBCAANAQ1BEIEMAQ7BEwETgQsACAAPgQ/BEAEMAQyBDoEPgQ5BCAAOAQgAD4EQQQ9BDAEQQRCBDoEPgQ5BC4AASEeBDEEPQQ+BDIEOARCBDUEIABA"+
        "BDAEQQRHBFEEQgQuAAEvEgRLBDEENQRABDgEQgQ1BCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAEVHwQwBEAEMAQ8BDUEQgRABEsEIAABByAAtwAgAAFtIQQ9"+
        "BDgEPAQ4BEIENQQgADEEOwQ+BDoEOARABD4EMgQ6BEMEIAA/BEMEQgQ4BCAAMgQgAE4AWAAsACAARwRCBD4EMQRLBCAAOAQ3BDwENQQ9BDgEQgRMBCAAPgQ/BDUEQAQw"+
        "BEYEOAROBC4AAWEfBEAEPgQyBDUEQARMBEIENQQgAEIEOAQ/BCAAPgQ/BDUEQAQwBEYEOAQ4BCAAOAQgADUEUQQgAEAEPgQ0BDgEQgQ1BDsETARBBDoEOAQ1BCAAMwRA"+
        "BEMEPwQ/BEsELgABIVEATQBfAFMAUABJAFIAQQBMAF8AUABMAEEATgBBAFIAAHMSBCAAPgQ/BDUEQAQwBEYEOAQ4BCAAPgRCBEEEQwRCBEEEQgQyBEMENQRCBCAAUABv"+
        "AHMAdABUAG8AbwBsAFAAYQB0AGgARQB4AGkAdAAgAFEATQBfAFMAUABJAFIAQQBMAF8AUABMAEEATgBBAFIALgABEUcAZQBuAGUAcgBhAHQAZQAANU4AWAAgAD0ENQQg"+
        "AD8EPgQ0BEIEMgQ1BEAENAQ4BDsEIAA/BDUEQAQ1BEEERwRRBEIELgABHycEQgQ1BD0EOAQ1BCAANAQyBDgENgQ1BD0EOAQ5BAElHwRABD4EMgQ1BEAEOgQwBCAANwQw"+
        "BDIENQRABEgENQQ9BDAEAVceBEIEOgQwBEIEIAA9BDUEIAA/BD4ENARCBDIENQRABDYENARRBD0ELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAANAQ1BEAENQQyBD4EIABD"+
        "AEEATQAuAAEnGAQ3BDwENQQ9BDUEPQQ4BE8EIAA+BEIEPAQ1BD0ENQQ9BEsELgABQx8EQAQ+BDIENQRABEwEQgQ1BCAAQAQ1BDcEQwQ7BEwEQgQwBEIEIAA+BEIEPAQ1"+
        "BD0ESwQgADIEIABDAEEATQAuAAEhHwRABD4EMgQ1BEAEOgQwBCAAQwRBBDsEPgQyBDgEOQQBG1EATQBfAFMAUABfAFYARQBSAFMASQBPAE4AAA1RAE0AXwBTAFAAXwAA"+
        "Jx8EQAQ+BDIENQRABEwEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABCAAAQ9WAEUAUgBTAEkATwBOAACApRIESwQ0BDUEOwQ4BEIENQQgAFMAUABJAFIAQQBMAF8AUABPAEMA"+
        "SwBFAFQAIAAyBCAAPQQwBDIEOAQzBDAEQgQ+BEAENQQgADgEIAA3BDAEPwRDBEEEQgQ4BEIENQQgAE4AWABfAFMAcABpAHIAYQBsAF8AUABvAGMAawBlAHQALgBjAHMA"+
        "IAA0BDsETwQgAD0EMARBBEIEQAQ+BDkEOgQ4BC4AAQlNAE8ARABFAAALRQBOAFQAUgBZAAALQwBMAEkATQBCAAALRgBJAFgARQBEAAANRgBJAE4ASQBTAEgAAAdQAEMA"+
        "VAAACVMAVABFAFAAAAtEAEUAUABUAEgAAAVEAFoAAA1CAE8AVABUAE8ATQAACVMASQBEAEUAAAlGAEUARQBEAAANUABMAFUATgBHAEUAAAlTAEEARgBFAAALQgBMAEUA"+
        "TgBEAAALQQBOAEcATABFAAADUgAAB1IAVQBOAAAFQQBaAAANTQBBAE4AVQBBAEwAAANYAAADWQAAFU8AVgBFAFIAUgBJAEQARQBfAFoAAAtGAEwATwBPAFIAAAUNAAoA"+
        "AAMKAAANFAQ9BD4EIABaACAAAR8gACAAIAC3ACAAIAAgABIERQQ+BDQEIABYAFkAIAABFRMENQQ+BDwENQRCBEAEOARPBCAAARU9BDUEIAAyBEsEMQRABDAEPQQwBAEb"+
        "IAAgACAAtwAgACAAIAAkBEAENQQ3BDAEIAABERMEOwRDBDEEOAQ9BDAEIAABGyAAIAAgALcAIAAgACAAKAQwBDMEIABaACAAARUgACAAIAC3ACAAIAAgAFgAWQAgAAEH"+
        "IAA8BDwEAQclACAARAAAEyAAIAAgALcAIAAgACAAUgAgAAEREgQ4BD0EQgQ+BDIEPgQ1BAETHQQwBDoEOwQ+BD0EPQQ+BDUEARkSBDUEQARCBDgEOgQwBDsETAQ9BD4E"+
        "NQQBHyAAIAAgALcAIAAgACAAUgAgADIEOAQ9BEIEMAQgAAEZIAAgACAAtwAgACAAIAAjBDMEPgQ7BCAAARsgACAAIAC3ACAAIAAgABQEOwQ4BD0EMAQgAAEdIAAgACAA"+
        "twAgACAAIAAQBDcEOAQ8BEMEQgQgAAEdMAAuACMAIwAjACMAIwAjACMAIwAjACMAIwAjAABHHQQwBDcEPQQwBEcETARCBDUEIAAzBEAEQwQ/BD8ESwQgADQEOwRPBCAA"+
        "UwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAEzHQQwBDcEPQQwBEcETARCBDUEIAA6BD4EPQRGBDUEMgRDBE4EIABEBEAENQQ3BEMELgABQx0ENQQgAEMENAQwBDsE"+
        "PgRBBEwEIABBBD4ENwQ0BDAEQgRMBCAATQQ7BDUEPAQ1BD0EQgRLBCAAPgQ6BD0EMAQuAAEJRQBEAEkAVAAAKx4ESAQ4BDEEOgQwBCAATQQ7BDUEPAQ1BD0EQgQwBCAA"+
        "PgQ6BD0EMAQgAAENUwBUAEEAVABJAEMAAA1CAFUAVABUAE8ATgAAEUMATwBNAEIATwBCAE8AWAAALRIESwQxBDUEQAQ4BEIENQQgADMEQARDBD8EPwRDBCAAQQQgAE0A"+
        "QwBTACYgAQPYAAEHIAAgACAAADsdBDUEIAA+BD8EQAQ1BDQENQQ7BFEEPQQgAEAEMAQxBD4ERwQ4BDkEIAA8BD4EPQQ4BEIEPgRABC4AARFTAGUAZwBvAGUAIABVAEkA"+
        "AB0aBD4EPwQ4BEAEPgQyBDAEQgRMBCAAMgRBBFEEAQ8XBDAEOgRABEsEQgRMBAEtEwQ1BD4EPAQ1BEIEQAQ4BE8EIAA4BCAAOAQ9BEEEQgRABEMEPAQ1BD0EQgQBFRQE"+
        "PQQ+BCAAWgAsACAATQBDAFMAASdGAGwAbwBvAHIAIAC3ACAAWgAgADQEPQQwBCAAMgQgAE0AQwBTAAEdEgQ1BEAERQQgAD8EPgQgAEIEPgRHBDoENQQmIAETHwRABD4E"+
        "MwRABDAEPAQ8BDAEAQscBDUEQgQ+BDQEAR8TBDUEPgQ8BDUEQgRABDgETwQgALcAIABNAEMAUwABCyQEQAQ1BDcEMAQBG1MAcABpAHIAYQBsACAAUABvAGMAawBlAHQA"+
        "ACtDAHUAdAAgAFAAYQB0AHQAZQByAG4AIAC3ACAAQQQ/BDgEQAQwBDsETAQBKVMAcABpAHIAYQBsACAAUABvAGMAawBlAHQAIAC3ACAAEAQyBEIEPgQBHRoEQARDBDME"+
        "IAC3ACAAEARABEUEOAQ8BDUENAQBLxoEMgQwBDQEQAQwBEIEIAAvACAAPwRABE8EPAQ+BEMEMwQ+BDsETAQ9BDgEOgQBLx8EPgQgADoEPgQ9BEIEQwRABEMEIABBBCAA"+
        "PgRBBEIEQAQ+BDIEOgQwBDwEOAQBGSQEQAQ1BDcENQRABD4EMgQwBD0EOAQ1BAENKAQwBDMEIABYAFkAAQUyADUAAA8VBDQEOAQ9BDgERgRLBAEFPAQ8BAEXEwQ7BEME"+
        "MQQ4BD0EMAQsACAAPAQ8BAETKAQwBDMEIABaACwAIAA8BDwEAQMxAAAVUgAgADIEIABYAFkALAAgADwEPAQBAzMAABUhBDoEQARDBDMEOwQ1BD0EOARPBAEVEAQ0BDAE"+
        "PwRCBDgEMgQ9BEsENQQBGyQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDUEAScXBDAENwQ+BEAEIAA9BDAENAQgAEIENQQ7BD4EPAQsACAAPAQ8BAEFMQAwAAAVIQRCBDUE"+
        "PQQ6BDAELAAgADwEPAQBAzAAAA8UBD0EPgQsACAAPAQ8BAEpHgQxBEUEPgQ0BCAAQQRCBDUEPQQ6BDgEIAAyBCAAOgQ+BD0ERgQ1BAEjEgRABDUENwQwBD0EOAQ1BCAA"+
        "OAQgAEAENQQ2BDgEPARLBAEZIgQ4BD8EIAAyBEAENQQ3BDAEPQQ4BE8EASUdBDAEOgQ7BD4EPQQ9BD4ENQQgALcAIAA3BDgEMwQ3BDAEMwQBGVgAWQAgADIEIABNAEMA"+
        "UwAsACAAPAQ8BAEXIgQ+BEcEOgQwBCAAMgQgAE4AWAAmIAEXUgAgADIEOAQ9BEIEMAQsACAAPAQ8BAEDMgAAEx0EMAQ6BDsEPgQ9BCwAIACwAAETFAQ7BDgEPQQwBCwA"+
        "IAA8BDwEAQM2AAATEAQ3BDgEPARDBEIELAAgALAAARNTACwAIAA+BDEELwA8BDgEPQQBE0YALAAgADwEPAQvADwEOAQ9BAEfRgAgADIERQQ+BDQEMAQsACAAPAQ8BC8A"+
        "PAQ4BD0EAR8iBEAEMAQ1BDoEQgQ+BEAEOARPBCAAMgQgAFgAWQABdSEEOAQ9BDgEOQQgABQgIAA/BEMEQgRMBCAARgQ1BD0EQgRABDAEIAAgACAAIAAgACAAtwAgACAA"+
        "IAAgACAAIAAeBEAEMAQ9BDYENQQyBEsEOQQgABQgIAAyBEUEPgQ0BCAAOAQgAD4EQQRCBDAEQgQ+BDoEAYCBEgQgAD4EOgQ9BDUEIABOAFgAIAA+BEEEQgQwBDIETARC"+
        "BDUEIABGAG8AbABsAG8AdwAgAFAAYQByAHQAIAA4BCAARgBsAG8AbwByACAATwBuAGwAeQAuACAAKAQwBDMEIAA3BDAENAQwBFEEQgRBBE8EIAA3BDQENQRBBEwELgAB"+
        "DR4EQgRHBFEEQgQmIAEVIAQwBEEEQQRHBDgEQgQwBEIETAQBFx8ENQRABDUEQQRHBDgEQgQwBEIETAQBIx8EPgRBBEIEQAQ+BDgEQgRMBCAAQQQ/BDgEQAQwBDsETAQB"+
        "EyEEPgRFBEAEMAQ9BDgEQgRMBAENHgRCBDwENQQ9BDAEAR8dBDAERwQwBDsEPgQgADIEQAQ1BDcEMAQ9BDgETwQBFyYENQQ9BEIEQAQgADIEOAQ9BEIEMAQBDSAAtwAg"+
        "AE0AQwBTAAEPIAC3ACAAEAQyBEIEPgQBExoEPgQ9BEIEQwRABD4EMgQgAAEhIAAgACAAtwAgACAAIABaACAAMwRABDAEPQQ4BEYEIAABLSAEMAQ3BD0ESwQ1BCAAQQQ/"+
        "BD4EQQQ+BDEESwQgADcEMAQ0BDAEPQQ4BE8EASEfBDsEPgRBBDoEPgRBBEIETAQgADcEMAQ0BDAEPQQwBAEbEAQyBEIEPgQ/BDsEPgRBBDoEPgRBBEIETAQBSRIESwRB"+
        "BD4EQgRDBCAANAQ9BDAEIAA3BDAENAQwBFEEQgQgAEYAbABvAG8AcgAgADIEIAA+BD8ENQRABDAERgQ4BDgELgAgAAFrqwAUBD0EPgQgAFoAuwAgAD8EPgQgAEMEPAQ+"+
        "BDsERwQwBD0EOAROBCAAQQQ+BDIEPwQwBDQEMAQ1BEIEIABBBCAAPwQ7BD4EQQQ6BD4EQQRCBEwETgQgADoEPgQ9BEIEQwRABDAELgAgAAGAuSMEOgQwBDYEOARCBDUE"+
        "IAA+BDEENQQgADoEPgQ+BEAENAQ4BD0EMARCBEsEIAAyBEUEPgQ0BDAEIAAyBCAATQBDAFMAIAA4BDsEOAQgAD4EQQRCBDAEMgRMBEIENQQgAD4EMQQ1BCAAPwRDBEEE"+
        "QgRLBDwEOAQuACAAEAQ3BDgEPARDBEIEIAA+BEIEQQRHBDgEQgRLBDIEMAQ1BEIEQQRPBCAAPgRCBCAAKwBYACAATQBDAFMALgABgRsUBDsETwQgAD8EOwQ+BEEEOgQ+"+
        "BDMEPgQgADQEPQQwBCAAOAQgADIENQRABEIEOAQ6BDAEOwRMBD0ESwRFBCAAQQRCBDUEPQQ+BDoELgAgABIEQQQ1BCAAMgQ9BEMEQgRABDUEPQQ9BDgENQQgADMEQAQw"+
        "BD0EOARGBEsEIAA4BEEEOgQ7BE4ERwQwBE4EQgRBBE8ELgAgAB8ENQRABDUENAQgADIESwQyBD4ENAQ+BDwEIAAjBB8EIAA/BEAEPgQyBDUEQARMBEIENQQgADcEMAQz"+
        "BD4EQgQ+BDIEOgRDBCwAIAA4BD0EQQRCBEAEQwQ8BDUEPQRCBCAAOAQgAD4EQQQ9BDAEQQRCBDoEQwQgADIEIABOAFgALgABIRcEMAQ/BD4EOwQ9BDgEQgQ1BCAAPwQ+"+
        "BDsENQQgAKsAAQW7AC4AAVEhBD0EMARHBDAEOwQwBCAAMgRLBDEENQRABDgEQgQ1BCAAMwRABEMEPwQ/BEMEIAAzBDUEPgQ8BDUEQgRABDgEOAQgAEEEIABNAEMAUwAu"+
        "AAELFAQ9BD4EIABaAAEhHwRABD4EMgQ1BEAETARCBDUEIABaACAANAQ9BDAELgABDxMEOwRDBDEEOAQ9BDAEAQsoBDAEMwQgAFoAAQsXBDAENwQ+BEAEARdSACAAPwQ1"+
        "BEAENQRFBD4ENAQ+BDIEAQ0hBEIENQQ9BDoEMAQBBxQEPQQ+BAEPUgAgADIEOAQ9BEIEMAQBDR0EMAQ6BDsEPgQ9BAELFAQ7BDgEPQQwBAENEAQ3BDgEPARDBEIEAQ8e"+
        "BDEEPgRABD4EQgRLBAENHwQ+BDQEMARHBDAEARkfBD4ENAQwBEcEMAQgADIERQQ+BDQEMAQBD1gAIAAyBEUEPgQ0BDAEAQ9ZACAAMgRFBD4ENAQwBAFDHwRABD4EMgQ1"+
        "BEAETARCBDUEIAA6BD4EPgRABDQEOAQ9BDAEQgRLBCAAMgRFBD4ENAQwBCAAWAAgADgEIABZAC4AASUgBDAEQQRHBFEEQgQgAEIEQAQwBDUEOgRCBD4EQAQ4BDgEJiAB"+
        "LR8EPgQgADoEPgQ9BEIEQwRABEMEIAC3ACAAQwRHBDAEQQRCBDoEPgQyBCAAARsgACAAIAC3ACAAIAAgACEEOwQ+BFEEMgQgAAEVEgRFBD4ENAQgAFgAWQAgACAAIAAB"+
        "GyAAIAAgALcAIAAgACAAFAQ9BD4EIABaACAAAQ8oBDAEMwQgAFgAWQAgAAEZIAA8BDwEIAAgACAAIAC3ACAAIAAgACAAARMgADQEMgQ4BDYENQQ9BDgEOQQBex4EQQQ1"+
        "BDIEPgQ5BCAAMgRFBD4ENAQgAEIEQAQ1BDEEQwQ1BEIEIAA/BD4ENARFBD4ENARPBEkENQQ5BCAARARABDUENwRLBCAAOAQ7BDgEIAAzBD4EQgQ+BDIEPgQzBD4EIAA+"+
        "BEIEMgQ1BEAEQQRCBDgETwQuACAAATUnBDAEQQRCBEwEIABABDAENAQ4BEMEQQQ+BDIEIABDBDwENQQ9BEwESAQ1BD0EMAQuACAAAT0oBDAEMwQgAD4EMwRABDAEPQQ4"+
        "BEcENQQ9BCAANAQ7BE8EIAA/BDUEQAQ1BDoEQARLBEIEOARPBC4AIAABPxIEPgQ3BDwEPgQ2BDUEPQQgAD4EQQRCBDAEQgQ+BDoEIAAyBDQEPgQ7BEwEIABBBEIENQQ9"+
        "BDoEOAQuACAAAVUhBD4ERQRABDAEPQQ4BEIENQQgAD8EMARABDAEPAQ1BEIEQARLBCAAOAQgADIESwQ/BD4EOwQ9BDgEQgQ1BCAARwBlAG4AZQByAGEAdABlAC4AIAAB"+
        "cR8EQAQ+BDIENQRABEwEQgQ1BCAAMgQgAE4AWAAgAEEESgRRBDwEIAA8BDAEQgQ1BEAEOAQwBDsEMAQgADgEIAA+BEIEQQRDBEIEQQRCBDIEOAQ1BCAAQQRCBD4EOwQ6"+
        "BD0EPgQyBDUEPQQ4BDkELgABQx0ENQQgAEMENAQwBDsEPgRBBEwEIAA+BEIEPgQxBEAEMAQ3BDgEQgRMBCAAQgRABDAENQQ6BEIEPgRABDgETgQuAAFJHwRABD4EMgQ1"+
        "BEAETARCBDUEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADIEIAA+BD8ENQRABDAERgQ4BDgEAR0gABQgIAAUBDgEMAQzBD0EPgRBBEIEOAQ6BDAEATUf"+
        "BEAEPgQyBDUEQARMBEIENQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AATkfBEAEPgQyBDUEQAQ6BDAEIAA/BDAEQAQwBDwENQRCBEAEPgQyBCAAOAQg"+
        "AEAEMARBBEcEUQRCBAE/HgQ6BD0EPgQgAFcAaQBuAGQAbwB3AHMAIAA9BDUEIAA+BEIEOgRABEsEOwQ+BEEETAQuACAAGgQ+BDQEIAABPx0ENQQgAEMENAQwBDsEPgRB"+
        "BEwEIAA/BD4EOgQwBDcEMARCBEwEIAA/BEMEQgRMBCAAMgQgAE4AWAAuACAAAS8jBDoEMAQ2BDgEQgQ1BCAAPQQwBEcEMAQ7BD4EIAAyBEAENQQ3BDAEPQQ4BE8EAUEj"+
        "BDoEMAQ2BDgEQgQ1BCAARgQ1BD0EQgRABCAAMgQ4BD0EQgQ+BDIEPgQzBD4EIAAyBEAENQQ3BDAEPQQ4BE8EAVMjBDoEMAQ2BDgEQgQ1BCAAQgQ+BEcEOgRDBCAAPQQw"+
        "BCAAMgQ1BEAERQQ9BDUEPAQgAEMEQAQ+BDIEPQQ1BCAANwQwBDMEPgRCBD4EMgQ6BDgEAVMSBDUEQARFBCAANAQ+BDsENgQ1BD0EIAA9BDAERQQ+BDQEOARCBEwEQQRP"+
        "BCAAMgRLBEgENQQgADQEPQQwBCAAPwQ+BCAAWgAgAE0AQwBTAC4AAREwAC4AIwAjACMAIwAjACMAABcSBEsEMQQ+BEAEIAAyBEUEPgQ0BDAEARcSBEsEMQQ+BEAEIAAy"+
        "BDUEQARFBDAEARkgABQgIAAgBDUENwRDBDsETARCBDAEQgQBEyAAFCAgAB4ESAQ4BDEEOgQwBAEPGgQ+BDQEIABOAFgAIAABLRIESwQxBD4EQAQgADIEIABOAFgAIAA3"+
        "BDAEPQRPBEIELgAgABoEPgQ0BCAAAV1OAFgAIAA9BDUEIAA/BD4ENARCBDIENQRABDQEOAQ7BCAAQQQ9BE8EQgQ4BDUEIAAxBDsEPgQ6BDgEQAQ+BDIEOgQ4BCAAOAQ9"+
        "BEIENQRABEQENQQ5BEEEMAQuAAEHIAAUICAAAREgABQgIAAiBD4ERwQ6BDAEAWUeBEIEOgRABD4EOQRCBDUEIAA8BDgEOwQ7BDgEPAQ1BEIEQAQ+BDIEQwROBCAAQwBB"+
        "AE0ALQA0BDUEQgQwBDsETAQgADIEIABNAGEAbgB1AGYAYQBjAHQAdQByAGkAbgBnAC4AAUUdBDUEQgQgADAEOgRCBDgEMgQ9BD4EOQQgAD4EPwQ1BEAEMARGBDgEOAQg"+
        "AFAATABBAE4AQQBSAF8ATQBJAEwATAAuAAFlHQQ1BCAAPQQwBDkENAQ1BD0EIAA/BEAEOAQ3BD0EMAQ6BCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuACAAHwRA"+
        "BD4EMgQ1BEAETARCBDUEIABIBDAEMQQ7BD4EPQQuAAFzUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuACAAIAQwBEEERwRRBEIEIAA9BDUEIAA/BD4ENARCBDIENQRA"+
        "BDYENARRBD0ELgAgABIESwQyBD4ENAQ4BEIETAQgACMEHwQgAD0ENQQ7BEwENwRPBC4AAYDZIAAUBDIEOAQ2BDUEPQQ4BDkEIAA9BDUEQgQuACAAGARBBD8EQAQwBDIE"+
        "TARCBDUEIAA/BDAEQAQwBDwENQRCBEAESwQgADgEIAA/BD4EMgRCBD4EQAQ4BEIENQQgAEcAZQBuAGUAcgBhAHQAZQAuACAAIQRCBDAEQgRDBEEEIABSAGUAcABvAHMA"+
        "dAAgADwEPgQ2BDUEQgQgAEEEPgRFBEAEMAQ9BE8EQgRMBEEETwQgADgEIAA0BDsETwQgAD8EQwRBBEIEPgQzBD4EIAA/BEMEQgQ4BC4AATUgAB0ENQQgAEMENAQwBDsE"+
        "PgRBBEwEIAA+BEcEOARBBEIEOARCBEwEIAA/BEMEQgRMBC4AAVMdBEMENgQ9BDAEIAA+BD8ENQRABDAERgQ4BE8EIABRAE0AXwBTAFAASQBSAEEATAAgAJIhIABTAFAA"+
        "SQBSAEEATABfAFAATwBDAEsARQBUAC4AAU0UBDsETwQgAD8EMARABDAEPAQ1BEIEQAQ+BDIEIAA+BEIEOgRABD4EOQRCBDUEIAA+BD8ENQRABDAERgQ4BE4EIAAyBCAA"+
        "TgBYAC4AAYCzUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuACAAHwRABD4EMgQ1BEAETARCBDUEIABBBEIEMARCBEMEQQQgAD4EPwQ1BEAEMARGBDgEOAQuACAAHwRA"+
        "BDgEIABSAGUAZwBlAG4AIABBBEIEMARABEsEOQQgAD8EQwRCBEwEIAA9BDUEPwRABDgEMwQ+BDQENQQ9BCAANAQ7BE8EIAAyBEsEMgQ+BDQEMAQgACMEHwQuAAFPIQQ/"+
        "BDgEQAQwBDsETAQ9BDAETwQgAD4EMQRABDAEMQQ+BEIEOgQwBCAAOgQwBEAEPAQwBD0EMAQgABQgIABWADEALgAwADUAIAAUICAAATlZAG4AawBnAFEARgBSAHYAYgBu"+
        "AGwAZgBSAG0AOQA0AGUASABnAGcASwBGAFIASABLAFEAPQA9AAAAAEUnzXJzMapFvwXrja2glo8ACLd6XFYZNOCJAgYNBSACAQ0NCAACEQgRCBEIBwACEQgRCA0DIAAN"+
        "BCAAEQgFIAENEQgFAAERCA0DIAAOAygADQIGCAIGAgcGFRERAREIAyAACAMgAAEDKAAIAwYRCAcgAgERCBEIBiACAhEQDQQGHREQAwYSFAUgAQERCAkgAQEVEhUBERAI"+
        "IAMBHREQCAgGIAINEQgNBSABAhEIByADAhEQDQ0IIAMCEQgRCA0LBhUSFQEVEhUBEQgNIAEBFRIVARUSFQERCAkgAQEVEhUBEQgJAAENFRIVAREICCADAREIEQgIDCAD"+
        "AREIDRUSGQERCAMGHQ0DBh0IByADARIUDQ0FIAERCAgJIAMRCBEIDREIBiACCBEIDQ0gAxUSFQERCBEIEQgNDAADARUSHQIIEiQICAYgAhEICA0OIAIVEhUBFRIVAREI"+
        "DQIMIAMVEhUBEQgSFA0NBCABAQgIGC1EVPshGUADBhIYAwYSDAcGFRIVAREcAwYSIAcgAgESGBIMByACAhEIERwJIAEVEhUBERANBiACEQgNDQ4gARUSFQERCBUSFQER"+
        "CAogAgEVEhUBEQgCDQADCBUSFQERCBEIEA0PAAIVEhUBEQgVEhUBEQgIFSADFRIVAREIFRIVAREIFRIVAREIDQQoABEIAwYSIQMGEiUOAAMVEhUBEiwSKREtEjECBg6B"+
        "fBIEIAA+BD8ENQRABDAERgQ4BDgEIABDBDoEMAQ2BDgEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA4BCAARgBsAG8AbwByAC4AIAASBEsEMQQ1"+
        "BEAEOARCBDUEIAAzBEAEMAQ9BEwEIAA0BD0EMAQgAEEEIAA+BEEEQgRABD4EMgQ6BDAEPAQ4BCAAOAQ7BDgEIAA3BDAEPAQ6BD0EQwRCBEsENQQgADoEPgQ9BEIEQwRA"+
        "BEsELgAgABQEOwRPBCAAMgQ9BDUESAQ9BDUEMwQ+BCAAOgQ+BD0EQgRDBEAEMAQgADgEQQQ/BD4EOwRMBDcEQwQ5BEIENQQgAE0AYQB0AGUAcgBpAGEAbAAgAFMAaQBk"+
        "AGUAIAA9ACAASQBuAHMAaQBkAGUALgAgAB4EQQRCBDAEMgRMBEIENQQgAEIAbABhAG4AawAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA/BEMEQQRCBEsEPAQ4BC4AAwYR"+
        "NQMGETkHAAINETkROQgAAhE5ETkROQYgARE5ETUGIAERCBE1BSABDRE1ByACETURCA0IAAISJRI9EiEIAAISMBI9EiEEIAASMAQAAQINCiACFRERAQ0RRQgFIAEBEjEN"+
        "AAEBFRIVARUSFQERCAYgARIYEjEDBhEcAwYRSQogBQERHA0NEUkCCPyp8dJNYlA/AwYSPQMGEk0DBhIwAwYSKAcGFRIVARI0BgACDRJNCAUAAQISTQcAAgESTRIMCSAE"+
        "AREIDQ0RSQYGFRERAQ0FAAECEjEIAAISOBI9EjEGAAEdDRE1BCABARgGAAIBElENBQABAhFVBgACARJRAgUAAQESMQQgAQ4CByACEjESMQIMUQBNAF8AUwBQAF8ABgAC"+
        "DRIxDgcAAwgSMQ4ICAACEjwSMRJNFHUAcwBlAHIAMwAyAC4AZABsAGwAEmcAZABpADMAMgAuAGQAbABsAAIGCQSAAMiAAgYYCQAFGBgYGBJEGAUAAgIYGA8ADBgJDg4J"+
        "CAgICBgYGBgFAAICGA4HAAMIGBJZCAcABBgYCRgYBwAEGBgJGA4FAAICGAIGAAMCGBgCBAABAhgFAAIYGAkHAAICGBARVAkABAIQEUwJAgkKAAcCGBgICAgICQgAAwgY"+
        "EBFMGAoABQgYDggQEUwJBAABGBgFAAIIGBgFAAIIGAgRAA4YCAgICAgJCQkJCQkJCQ4EAAEYCAYAAxgICAgFAAIYGBgKAAQCGB0RSB0ICAgAAwIYHRFICAQAARgOBgAD"+
        "CAgICAMGEjEDBhI4BwYVEREBETUHBhUSHQIIGAcGFRIdAggOBwYVEh0CCAgMBhUSHQIIFRIVARIhBgYVEhUBGAMGEl0FIAIBDg4GAAMBGA4OBiACAQ4SXQggAwESPRIx"+
        "AgQAAQ4NBiACAQgRLQUgARIhCAQgARgYBCABCAgGIAMYCAkIBSACAQgOBCABDggMIAkBCA4OCAgICAkCByAEAQgICA4GIAMBCAgOCCAFAQgICAgOCSAGAQgICAgODgog"+
        "BgEICAgIDh0OBQACAhgIBCABAQIFIAIBDgIFIAINCA4JIAQBGB0RSAgIBSABARFQBSACAQgIByAEGBgJGBgEIAEIGAUgAgEcGAsgBhJhGAkYGBJlHAUgARgSYQcgBAEI"+
        "CAgIAwYRTApWADEALgAwADUABwAECBgODgkFAAIBDgIFAAEOEl0FAAEBEmkJAAEVEREBETUOBAAAEj0EAAEIDgMAAAEEAQAAAAYgAQERgIEEAAENDQQgAQEOAwcBDQQg"+
        "AQ4OBgADDg4ODggHBA0dDR0NCAkHBBEIDREIEQgFAAINDQ0GFRIVAREQBSAAHRMAByACCBEQERAEIAEIDQQHAg0NBxUSgJUBERAHFRKAmQEREBAAARUSgJkBEwAVEoCV"+
        "ARMAEBABBAEdHgAICBUSgKEBHgAECgEREAYHAwgIElwFBwMIDQ0GBwMCCBEQAwcBCAoVEhUBFRIVAREICSAAFRGAqQETAAsVEYCpARUSFQERCAQgABMABhUSFQERCAUg"+
        "ARMACAcVEYCpAREIBSABARMAAyAAAk8HGRUSFQEREA0VEhUBEQgRCBEIDRUSFQERCA0NEQgNDREICBURgKkBFRIVAREIFRGAqQERCBEIEQgVEYCpAREIEQgNDRURgKkB"+
        "EQgRCBEIDwcGDQ0NDREIFRGAqQERCAgHBA0NEQgRCA4HBA0RCBEIFRGAqQERCAYVEhkBEQgLBwcRCBEIDQ0ICA0HBwQNDQgRCAsHBg0RCAgRCA0RCAsHCAgIDQgICA0R"+
        "CAgAAwESgJ0ICB8HEAgICAgdCAgICBUSFQERCAgVEhUBEQgICB0IHQgIBxUSHQIIEiQIIAICEwAQEwEHIAIBEwATAQYHAhIkEiQEBwIICAYVEoC1AQgLIAAVEoC5AhMA"+
        "EwEIFRKAuQIIEiQLIAAVEYC9AhMAEwEIFRGAvQIIEiQFIAECEwAGIAETARMABQACCAgIRAcaFRIdAggSJB0ICAgCAgICCBUSgLUBCBUSFQEVEhUBEQgIFRIVAREICAgR"+
        "CBIkCA0IEQgRCBEIFRGAvQIIEiQRCBEICQcCFRIVAREICAYVEhUBERwGFRERAREIDgcEEQgRCBEIFRERAREIBAcBEQgKBwIVEhUBEQgRCAQHARJgBwYVEhUBERANBwQI"+
        "FRIZAREIEmQRHAMGEmgGAAMOHBwcCQcECBEcEmwSaAwHCg0NDQ0NCAgNDQ0FFRIVAQ0FAAEOHRwwBx0NDQ0NDQgVEhUBEQgVEhUBDQ0IDQ0NDQ0NCAgRCBEIEQgNDQ0R"+
        "CBEIEQgRCB0cBRUSFQEIGwcNHQIVEhUBCAgIDQgREAgNFRIVAREICAIRCBwHDxUSFQERCAgRCBEIEQgNDQ0NDQgCEQgRCBEIBwcECAgNEQgQBwcdDQgVEhUBEQgICA0R"+
        "CAYgAgEIEwBGBygIFRIVAREIFRIVAREIFRIVAREICAgNHQ0dDR0FCAgCCA0NBR0NCAgVEhUBCAgFCAgICAgICA0NCAgRCBEIDREIEQgRCBkHDRUSFQERHAgRCBEIEQgN"+
        "DQgNDQIRCBEcDhUSFQEVEhUBFRIVAREIZQciDQ0IFRIVARUSFQEVEhUBEQgIFRIVARUSFQERCAgVEhUBFRIVAREIDQgICA0IFRIVAREICAIICA0IFRIVAREIDQgVEhUB"+
        "EQgVEhUBEQgSFBUSFQERCA0RCAIIFRGAqQERCBEQBhUSFQESLAgVEoC1ARGAyQYgARIhES0FIAARgMkGIAAdEoDRIwcLFRIVARIsFRKAtQERgMkSIQgSLBKA0RIhEiwS"+
        "LB0SgNEIBiADAQ0NDQQgABIpBxURgKkBEiwNBwMSLBIlFRGAqQESLAUgABKA1QggARKA2RKA0QUgABKA4QQgABE1CSACARARORAROQ4HBRIlEoDZEjASgOESMAMgABwF"+
        "FRERAQ0FAAIODg4FAAEOHQ4lBxUOHQ0dDQ4NDRE5ETkRORE5DRUREQENHRwdDQgdDQgdDg0NDQUAABKA7QUgABKA8QsgAwERgMkIEBGAyQgAARKAzRGAyQUgABGA/Q0H"+
        "BBGAyRKA+RGA/RE5DwACCBUSFQERCBUSFQERCAwGFRKAlQEVEhUBEQgLFRKAlQEVEhUBEQgKIAEBFRKAlQETAAYVEhUBEhQuBwwVEhUBEhQVEhUBERAIFRIVAREICBUS"+
        "FQEREAgIERAIERAVEYCpARUSFQERCAQgABJBDiAEARGAyRGBARAIEB0YCSADARGAyQgQCAcgAgEYEBFFBAYRgQkJIAMBGBAIEB0YCCACARgQEYDJBSAAEoEVBSAAEoEZ"+
        "DiAGARGAyQ0NDRAIEB0NCSAAFRGBHQETAAgVEYEdARGAyQggAgERgMkdDYCLBzMCEoDREoDtFRIVARUSFQERCBUSgLUBEYDJCB0YCAgYEUUVEREBDQ0IHRgVEhUBFRIV"+
        "AREIGBGAyRKAzRKBDQgdDRUSFQERCAgRNQ0RCA0VEhUBEQgRCAgCCBUSFQERCAICFRIVAREICBGAyR0NCB0YCB0YCBUREQENEQgRCBEIEQgVEYEdARGAyQkgAwERgMkI"+
        "EA0LIAIBEBGBIRARgSUIBwIRgSERgSUGFRIVARI0GgcTEgwNDQ0ICA0RCBEIDQ0NCBEICAgRCAgICCADAg4RgTEIBSACCA4IDAcFEjgSPBIMEhgSOAQHAR0NBSAAEoE5"+
        "BiACARgQGAUgABKBPQUgABKBQQQGEYFJBAYRgU0JIAMBGBARgUUOBxURgKkBEjQEBhGBVQQGEYFZCCACARgQEYFRBAYRgWEEBhGBZQggAgEYEBGBXQggAgEYEBGBaT0H"+
        "GBKA7RgYHQ0dDQ0NEYFFEjQdDRGBVRGBWRGBURGBUR0NDRGBXRGBXRGBaRGBaRGBRR0NFRGAqQESNBEIBSAAEoFtCCABEoFxEoFtBiABEoF1DgQgAQENCSACARKBbRKB"+
        "cQgHAhKBbRKBcQsgAwIIEBFJEBGBeQUgARFVCAkHBAIIEUkRgXkEIAASUQUgAQESUQcHAxJRElEIBSAAEoF9BSAAEoGBBSAAEoGFBSABARE1BSABARE5BSABARFJByAC"+
        "AQ0RgYkGIAEBEoF9BiABARGBjQYgAQESgYUGIAEBEoGBGwcJEgwSUQ0SNBKBfRKBgRKBhRURgKkBEjQRCAkgAwERgMkIHQ0HIAERVRKBbQggAgISgW0QDggAAwIODhGB"+
        "lQUAAgIODg0gAwISgW0QEUkQEYF5CCABEoF9EoFtCCABEoGBEoFtCCABEoGFEoFtCSACARANEBGBiQUgABGBjTwHGR0NElESgW0IAggSgW0OEoFxEoFtCBI0EoFtEUkR"+
        "gXkSgX0RNQ0RgYkSgYEVEYCpARI0HRwRCBEIEQgFIAESWQ4FAAIOHBwgBxASWRIMHQ4dHB0cHRwdDg0NHRwdHB0cHRwdDh0cHRwIIAMBEYDJCAgIIAMBEYDJCA0QBwUS"+
        "DBKA7RI8FRERAQ0dDQUAABKBmQUgABKBnQQgABI9CSACEYGhEYGlDgYgAQISgNEFIAASgakIIAESga0SgNEHIAEBHRKA0QcgAgERgaEOBSAAEYG5ByACAQ4dEl0iBwwS"+
        "gZkSKRIMEYGhEjESga0SXRJdEjEdEoDRHRKA0R0SXQUgAg0OCAgHAxI8EgwSDAUgAgEOCAUgAgEODQkgBAEOCAgRgcUJIAQBDggNEYHFBxUSgckCDggHFRKByQIODRQH"+
        "BBIMFRKByQIOCBUSgckCDg0ScAYVEh0CCBgGFRIdAggOBhUSHQIICAsVEh0CCBUSFQESIQUVEhUBGAMAAA4HAAQODg4ODgUgAg4ODgYVEREBETUKBwQdDh0OEQgdDgsH"+
        "BRI8EgwdDQgdDQUAABKB1QcgAg4OEoHZBhUSFQESIQoHAhIhFRIVARIhBAcBElkDBwEYBxURgKkBEiERBwcSIQ4OFRGAqQESIQ0dDggIAAESgd0RgeEGAAEIEoHdGAcP"+
        "EVQICBgRTAgICAgIHQ4dDh0OHQ4dDgYHAwgOHRwEBwESMAUgAg4DAwwABAIOEYHpEoHZEA0hBw4VEREBDRIwEk0IEgwRCBIoEjgODhIMEjgVEREBDR0cBAcCGBgKBhUS"+
        "ge0CEQgRSAYgARFIEQgDBhJ0BwYVEhUBEUgJFRKB7QIRCBFIBhUSFQERSHsHIBgYFRIVARFIFRIVAQgVEhUBEQgRCBgYFRERAREIEigSDAgdEUgdEUgIFRIZAREIEngV"+
        "EhUBEQgVEhUBEUgRCBFICBJ0FRGAqQEVEhUBEQgVEYCpAREIFRERAREIERwdEUgVEYCpARUSFQERCBURgKkBEQgdEUgdEUgEAAEIGAMgAAoHAAIcGBKB3QcHAxJdEl0Y"+
        "CAAEAR0FCBgIBgADARgICAYAAwEYCAYDAAAIBAABARwEAAEBGAYVEYCpARgPBwcYEkQKGAgYFRGAqQEYBSAAEoH1AyAAGAUgABKB+QUgABKB/QYgAQESgNEWBwoIEjES"+
        "XQ4SXRUREQERNQ0NEQgSXQUgABKCAQcHAw4SggEYBQcBEoIFBgcCEoH1CAMGEnwEBhGCCQQGEYDJECAFAQ4QEYIJEBGAyR0NEAgZBwYSgZkRgaESgIASfBUREQERNRUR"+
        "EQERNQUgABGCEQcHAhKBmRI9BSAAEoDRFAcKEjESgZkSPRJAEjgSXQIOEl0ICCACARgQEYIVEQcHEj0SgO0YEYIVEoEpEl0IBQAAEoIZBQABHQUOBSABDh0FCAEACAAA"+
        "AAAAHgEAAQBUAhZXcmFwTm9uRXhjZXB0aW9uVGhyb3dzAQAAjHkBAAAAAAAAAAAArnkBAAAgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAKB5AQAAAAAAAAAAAAAAAAAAAAAA"+
        "AABfQ29yRGxsTWFpbgBtc2NvcmVlLmRsbAAAAAAA/yUAIAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAABABAAAAAYAACAAAAAAAAAAAAAAAAAAAABAAEAAAAwAACAAAAAAAAAAAAAAAAAAAABAAAAAABIAAAAWIABAFQCAAAAAAAAAAAAAFQCNAAAAFYA"+
        "UwBfAFYARQBSAFMASQBPAE4AXwBJAE4ARgBPAAAAAAC9BO/+AAABAAAAAAAAAAAAAAAAAAAAAAA/AAAAAAAAAAQAAAACAAAAAAAAAAAAAAAAAAAARAAAAAEAVgBhAHIA"+
        "RgBpAGwAZQBJAG4AZgBvAAAAAAAkAAQAAABUAHIAYQBuAHMAbABhAHQAaQBvAG4AAAAAAAAAsAS0AQAAAQBTAHQAcgBpAG4AZwBGAGkAbABlAEkAbgBmAG8AAACQAQAA"+
        "AQAwADAAMAAwADAANABiADAAAAAsAAIAAQBGAGkAbABlAEQAZQBzAGMAcgBpAHAAdABpAG8AbgAAAAAAIAAAADAACAABAEYAaQBsAGUAVgBlAHIAcwBpAG8AbgAAAAAA"+
        "MAAuADAALgAwAC4AMAAAAEAAEAABAEkAbgB0AGUAcgBuAGEAbABOAGEAbQBlAAAAUQBNAFMAcABpAHIAYQBsADEAMAA1AC4AZABsAGwAAAAoAAIAAQBMAGUAZwBhAGwA"+
        "QwBvAHAAeQByAGkAZwBoAHQAAAAgAAAASAAQAAEATwByAGkAZwBpAG4AYQBsAEYAaQBsAGUAbgBhAG0AZQAAAFEATQBTAHAAaQByAGEAbAAxADAANQAuAGQAbABsAAAA"+
        "NAAIAAEAUAByAG8AZAB1AGMAdABWAGUAcgBzAGkAbwBuAAAAMAAuADAALgAwAC4AMAAAADgACAABAEEAcwBzAGUAbQBiAGwAeQAgAFYAZQByAHMAaQBvAG4AAAAwAC4A"+
        "MAAuADAALgAwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABwAQAMAAAAwDkAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
}
#endif
