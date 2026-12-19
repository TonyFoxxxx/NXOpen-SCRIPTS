// NX_Spiral_Pocket — Спиральная обработка карманов · V1.03
// SCRIPT_VERSION: V1.03
// Siemens Designcenter 2606 · C# journal · NX_Spiral_Pocket.cs
// Planar 2.5D only. MCS +Z points out of the pocket. Right-hand flat end mills.
// Internal Part Boundaries are exclusions. No solid simulation, IPW or holder check.
// MILL_USER · native Part Boundaries on MILL_BND. Verify in NX before posting.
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
    public const string Guide="В Create Geometry выберите mill_planar → MILL_BND под MCS. Задайте карман в Part Boundaries и выберите эту группу в Geometry.";
    public static bool HasPart(NCGroup g){
        if(!(g is FeatureGeometry))return false;
        try{int n;IntPtr[] data;UFSession.GetUFSession().Cambnd.AskBoundaries(g.Tag,CamGeomType.CamPart,out n,out data);return n>0;}
        catch(NXException){return false;}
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
    public SPShape Boundaries(NCGroup g){
        if(!HasPart(g))throw new Exception(Guide);
        var uf=UFSession.GetUFSession();var loops=new List<L>();var bodies=new HashSet<Tag>();
        int count;IntPtr[] rows;uf.Cambnd.AskBoundaries(g.Tag,CamGeomType.CamPart,out count,out rows);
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
        Topology(loops);BodyTop=Floor;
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
    public static bool Ours(Op o){return o is MillUserDefined&&o.HasUserAttribute("QM_SPIRAL",NXObject.AttributeType.Integer,-1)&&o.GetIntegerUserAttribute("QM_SPIRAL",-1)==1;}
    public static SPJob Load(Part p,Op op){
        var j=new SPJob{Part=p,Name=op.Name,Tool=op.GetParent(CAMSetup.View.MachineTool) as CamTool,
            Program=op.GetParent(CAMSetup.View.ProgramOrder),Geom=op.GetParent(CAMSetup.View.Geometry),Method=op.GetParent(CAMSetup.View.MachineMethod)};
        if(j.Tool==null)throw new Exception("Назначьте плоскую концевую фрезу.");
        var state=SPState.Read(op,j.Tool);var c=state.C;c.Check();CheckTool(j.Tool,c);
        j.Frame=SPFrame.Read(p,j.Geom);var shape=j.Frame.Boundaries(j.Geom);
        j.OverrideZ=state.Floor;j.Percent=state.Percent;
        if(state.Floor.HasValue)j.Frame.Floor=state.Floor.Value;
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
    public void Verify(Op op){
        double[] tol=new double[2];
        UFSession.GetUFSession().Param.Ask2dValue(op.Tag,109,tol);
        if(Math.Abs(tol[0]-ArcTolerance)>1e-8||Math.Abs(tol[1]-ArcTolerance)>1e-8)
            throw new Exception("NX не подтвердил допуски дуг. Проверьте параметры операции.");
        var read=op.GetPath();PathEvent ev=null;
        try{
            if(read.NumberOfToolpathEvents!=Moves.Count)throw new Exception("NX изменил количество движений.");
            ev=read.GetFirstEvent();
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
    public Op Apply(Op existing,bool fromDialog){
        var s=Session.GetSession();var setup=Part.CAMSetup;var uf=UFSession.GetUFSession();var c=Plan.C;
        if(Moves.Count==0||s.Parts.Work.Tag!=Part.Tag)throw new Exception("Обновите расчёт.");
        CheckTool(Tool,c);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(Op o in setup.CAMOperationCollection)names.Add(o.Name);
        Name="SPIRAL_POCKET";for(int i=1;names.Contains(Name);i++)Name="SPIRAL_POCKET_"+i;
        if(existing!=null)Name=existing.Name;
        stage="Параметры "+Name;
        var mark=s.SetUndoMark(fromDialog?Session.MarkVisibility.Invisible:Session.MarkVisibility.Visible,NX_Spiral_Pocket.Title+" · "+Name);
        try{
            Op op=existing??setup.CAMOperationCollection.Create(Program,Method,Tool,Geom,"QM_SPIRAL","SPIRAL_POCKET",OperationCollection.UseDefaultName.False,Name);
            if(existing!=null&&setup.IsToolPathLocked(op))throw new Exception("Снимите блокировку пути в NX, чтобы изменить операцию.");
            if(!Ours(op)||op.GetParent(CAMSetup.View.MachineTool).Tag!=Tool.Tag||op.GetParent(CAMSetup.View.Geometry).Tag!=Geom.Tag||
               op.GetParent(CAMSetup.View.ProgramOrder).Tag!=Program.Tag||op.GetParent(CAMSetup.View.MachineMethod).Tag!=Method.Tag)
                throw new Exception("Проверьте тип операции и её родительские группы.");
            new SPState{C=c,Floor=OverrideZ,Percent=Percent}.Save(op);
            uf.Param.SetIntValue(op.Tag,4008,0);uf.Param.SetDoubleValue(op.Tag,4005,c.Rpm);uf.Param.SetIntValue(op.Tag,4013,1);
            uf.Param.SetDoubleValue(op.Tag,4012,c.Rpm);uf.Param.SetIntValue(op.Tag,4015,1);
            uf.Param.Set2dValue(op.Tag,109,new double[]{ArcTolerance,ArcTolerance});
            ((MillUserDefined)op).SetStatusToRegenerate();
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
        if(!Present(o)||Index(o,"VERSION",1)!=1)throw new Exception("Откройте User Parameters и задайте параметры SPIRAL_POCKET.");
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
    Part part;Op editing;bool inside;NCGroup selected;Point3d? entry;SPFrame frame;SPShape shape;SPJob approved;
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
    public SPForm(Part p,Op source,NCGroup boundary,bool userParams){
        editing=SPJob.Ours(source)?source:null;inside=userParams;selected=boundary;
        part=p;module=GetModuleHandleW(null);
        Collect(11,CAMSetup.View.ProgramOrder,source);Collect(12,CAMSetup.View.MachineMethod,source);
        Collect(13,CAMSetup.View.Geometry,source);Collect(14,CAMSetup.View.MachineTool,source);
        RefreshShape();
        if(SPState.Present(editing)){
            var a=SPState.Read(editing,(CamTool)Group(14));var c=a.C;
            finish=c.Finish;indices[15]=c.Mode;indices[16]=c.Climb?0:1;indices[17]=a.Percent?0:1;indices[18]=c.Fixed?1:0;indices[19]=c.Entry;
            double[] nums={a.Percent?100*c.Step/c.D:c.Step,c.Depth,c.Dz,c.Blend,c.Safe,c.Side,c.Bottom,c.EntryR,c.Angle,c.Run,c.Az,c.Rpm,c.Feed,c.Plunge};
            for(int i=0;i<nums.Length;i++)values[30+i]=Format(nums[i]);
            if(c.Entry!=0)values.Remove(37);if(c.Entry==2)values.Remove(38);if(c.Entry!=1)values.Remove(39);
            if(a.Floor.HasValue)values[44]=Format(a.Floor.Value);
            if(c.Pick.HasValue)entry=frame.Abs(c.Pick.Value,frame.Floor);
        }
    }
    static string Format(double v){return v.ToString("0.############",CultureInfo.InvariantCulture);}
    void AddParent(int id,CAMSetup.View view){
        NCGroup g=editing.GetParent(view);
        if(id==13&&!SPFrame.HasPart(g))throw new Exception(SPFrame.Guide);
        if(id==14&&(!(g is CamTool)||!SPJob.IsMill((CamTool)g)))throw new Exception("Назначьте концевую фрезу.");
        groups[id]=new List<NCGroup>{g};indices[id]=0;
    }
    void Collect(int id,CAMSetup.View view,Op source){
        if(editing!=null){AddParent(id,view);return;}
        var all=SPGroupNode.Walk(part.CAMSetup,view,source);
        var list=new List<NCGroup>();groups[id]=list;
        for(int i=1;i<all.Count;i++){
            NCGroup g=all[i].Group;
            if(g.Name.StartsWith("NONE",StringComparison.OrdinalIgnoreCase))continue;
            if(id==13&&(all[i].Mcs==null||!SPFrame.HasPart(g)))continue;
            if(id==14&&(!(g is CamTool)||!SPJob.IsMill((CamTool)g)))continue;
            if(all[i].ContainsSource||id==13&&selected!=null&&selected.Tag==g.Tag)indices[id]=list.Count;list.Add(g);
        }
        if(id==12&&!indices.ContainsKey(id)){
            int preferred=list.FindIndex(delegate(NCGroup g){return g.Name.Equals("MILL_METHOD",StringComparison.OrdinalIgnoreCase);});
            if(preferred<0)preferred=list.FindIndex(delegate(NCGroup g){return g.Name.StartsWith("MILL",StringComparison.OrdinalIgnoreCase);});
            if(preferred>=0)indices[id]=preferred;
        }
        if(list.Count==0)throw new Exception(new[]{"Создайте группу PROGRAM.","Создайте метод фрезерования.",SPFrame.Guide,"Создайте концевую фрезу в CAM."}[id-11]);
        if(id==13&&selected!=null&&!indices.ContainsKey(id))throw new Exception(SPFrame.Guide);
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
        Field(44,18,39,102,"Дно Z, MCS","");Button(3,130,53,104,"По контуру");
        Button(4,246,53,218,"Верх по точке…");
        Combo(11,18,89,216,"Программа");Combo(12,246,89,218,"Метод");
        Combo(13,18,143,216,"Part Boundaries · MILL_BND");Combo(14,246,143,218,"Фреза");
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
        Button(5,246,507,138,"Точка в NX…");Button(7,392,507,72,"Авто");
        Child(51,"STATIC","",18,550,448,22,0x80,false);
        Field(37,18,576,102,"R винта, мм","2");Field(38,130,576,104,"Наклон, °","2");
        Field(39,246,576,104,"Длина, мм","6");Field(40,360,576,104,"Азимут, °","0");
        Field(41,18,636,141,"S, об/мин","");Field(42,170,636,141,"F, мм/мин","");Field(43,322,636,142,"F входа, мм/мин","");
        Head(496,13,"Траектория в XY");
        Label(496,48,525,"Синий — путь центра      ·      Оранжевый — вход и остаток");
        Child(50,"STATIC","",496,80,524,344,13,false);
        Child(52,"STATIC","",496,440,524,92,0x80,false);
        Child(53,"STATIC","",496,536,524,73,0x80,false);
        Button(9,496,610,163,"Отчёт…");ShowReportButton(false);
        Button(6,496,650,163,"Рассчитать");Button(8,670,650,212,inside?"Сохранить":editing!=null?"Пересчитать":"Создать операцию");Button(2,893,650,127,"Отмена");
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
        Set(51,label+"   ·   "+(entry.HasValue&&frame!=null?"XY в MCS   "+frame.XY(entry.Value):"автоматически"));
        Set(52,shape==null?SPFrame.Guide:"Part Boundaries   ·   Контуров "+shape.Loops.Count+"   ·   Z границ "+Format(frame.Floor)+Environment.NewLine+
            "Пустое поле «Дно Z» берёт высоту контура. Для верхних кромок укажите Z дна в MCS. Азимут отсчитывается от +X MCS.");
        Status("Для плоского дна и вертикальных стенок. Все внутренние границы исключаются. Перед выводом УП проверьте заготовку, инструмент и оснастку в NX.",false);
        InvalidateRect(ct[50],Zero,true);
    }
    void RefreshShape(){
        shape=null;frame=null;
        SPFrame f=SPFrame.Read(part,Group(13));shape=f.Boundaries(Group(13));frame=f;
    }
    double Num(int id,string name){
        double v;if(!double.TryParse(Read(id).Trim().Replace(',','.'),NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out v))
            throw new Exception("Заполните поле «"+name+"».");return v;
    }
    void Calculate(){
        Stale();
        if(Group(13)==null)throw new Exception("Сначала выберите группу геометрии с MCS.");
        RefreshShape();
        double? z=Read(44).Trim()==""?(double?)null:Num(44,"Дно Z");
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
        if(entry.HasValue)c.Pick=frame.XY(entry.Value);if(indices[17]==0)c.Step*=c.D*.01;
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
        Status(warn+(inside?"Сохраните параметры и выполните Generate. ":"")+"Проверьте в NX съём материала и отсутствие столкновений.",false);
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
            DrawTextW(dc,"Проверьте Part Boundaries в MILL_BND",-1,ref ar,0x25);SelectObject(dc,prev);return;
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
        if(id>=30&&id<=44&&code==0x300){values[id]=Read(id);Stale();return;}
        if(id>=11&&id<=19&&code==1){
            indices[id]=(int)Send(id,0x147,0);Stale();
            if(id==13){entry=null;Set(31,"");Set(44,"");RefreshShape();Stale();}
            return;
        }
        if(code!=0)return;
        if(id==3){Set(44,"");RefreshShape();Stale();return;}
        if(id==21){finish=Send(21,0xf0,0)!=(IntPtr)0;Stale();return;}
        if(id==7){entry=null;Stale();return;}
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
                        else entry=p;
                    }
                }
            }catch(Exception ex){issue=ex.Message;Error(id==4?"Выбор верха":"Выбор входа",ex);}
        }
    }
}

public class NX_Spiral_Pocket {
    public const string SCRIPT_VERSION="V1.03";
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
    public static int udop(string args){
        try{
            var p=Work();var uf=UFSession.GetUFSession();IntPtr id;UFUdop.Purpose purpose;
            uf.Udop.AskUdop(IntPtr.Zero,out id);uf.Udop.AskPurpose(id,out purpose);
            var op=p.CAMSetup.GetCamExitObject() as MillUserDefined;
            if(!SPJob.Ours(op))throw new Exception("Нужна операция QM_SPIRAL → SPIRAL_POCKET.");
            if(purpose==UFUdop.Purpose.UserParams){
                if(Session.GetSession().IsBatch)throw new Exception("Для параметров откройте операцию в NX.");
                new SPForm(p,op,null,true).Run();return 0;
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
            if(!SPJob.Ours(src)&&!SPFrame.HasPart(node as NCGroup)){
                Message("Шаблон QM_SPIRAL → SPIRAL_POCKET подключён в этой сессии NX."+Environment.NewLine+
                    SPFrame.Guide+Environment.NewLine+"Создайте SPIRAL_POCKET через Create Operation. Настройте User Parameters и выполните Generate."+Environment.NewLine+
                    "Для прямого запуска выделите заполненную группу MILL_BND или SPIRAL_POCKET и повторите запуск."+Environment.NewLine+"Для загрузки неподписанной DLL нужна лицензия NX Open Author.",false);return;
            }
            new SPForm(p,src,node as NCGroup,false).Run();
        }catch(Exception e){Message("Открытие или работа окна NX"+Environment.NewLine+Details(e),true);}
    }
    public static int GetUnloadOption(string arg){return (int)Session.LibraryUnloadOption.Immediately;}
#endif
}

#if !SPIRAL_MODULE
// Register for this NX process only. Keep Siemens files and global configuration untouched.
internal static class SPInstall {
    const string Variable="QM_SPIRAL_POCKET";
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
                "generic_motion","MILL_USER",OperationCollection.UseDefaultName.False,"SPIRAL_POCKET");
            var builder=setup.CAMOperationCollection.CreateMillUserDefinedBuilder(operation);
            try{builder.EnvVarName=Variable;builder.Commit();}finally{builder.Destroy();}
            operation.SetUserAttribute("QM_SPIRAL",-1,1,Update.Option.Now);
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
        string dll=System.IO.Path.Combine(dir,"QMSpiral103.dll"),prt=System.IO.Path.Combine(dir,Template+".prt");
        string prior=Environment.GetEnvironmentVariable(Variable);
        if(!string.IsNullOrEmpty(prior)&&!string.Equals(prior,dll,StringComparison.OrdinalIgnoreCase))
            throw new Exception("В сессии уже задан другой путь "+Variable+". Проверьте версию и перезапустите NX.");
        System.IO.Directory.CreateDirectory(dir);Module(dll);
        if(Active(s)&&string.IsNullOrEmpty(prior))throw new Exception("В этой сессии уже есть шаблон с именем QM_SPIRAL.");
        if(!Active(s))TemplatePart(s,p,prt);
        Environment.SetEnvironmentVariable(Variable,dll,EnvironmentVariableTarget.Process);
        s.SetEnvironmentVariableValue(Variable,dll);
        if(!Active(s))s.CAMSession.AddTemplateType(prt);
        if(!Active(s))throw new Exception("NX не добавил SPIRAL_POCKET в Create Operation.");
    }
}
#endif

#if !SPIRAL_MODULE
internal static class SPPayload {
    internal const string Hash="8605125C8B165F009B08BDDAC53B8A0CF282F2AA9969570B2CE085E34AA7C826";
    internal const string Data=
        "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"+
        "OLIAAAASEhEPEREZWpkRDxERGVoXWJkRDxERGVoYWJkoZgAACgJ7WAAABCgOAAAKLA4CAhESKEoAAAZ9WAAABAIREihKAAAGAntYAAAEWSgPAAAKI/yp8dJNYlA/Ngty"+
        "2BMAcHMQAAAKegIREihJAAAGExMREG8eAAAKLCsRExEQERBvHgAAChdZbx8AAAooAwAABhMlEiUoBgAABiON7bWg98awPjYJERARE28tAAAKEREXWBMRERERDj9F////"+
        "ERBvHgAAChgvC3JEFABwcxAAAAp6EQkREG87AAAKESQXWBMkESQRI45pP2z+//84lQEAABEJFm8nAAAKExQRCRZvVQAACjgUAQAAERQRFG8eAAAKF1lvHwAAChMVFRMW"+
        "FhMXFhMYOJEAAAARCREYbycAAAoTGREVERkWbx8AAAooAwAABhMmEiYoBgAABiMtQxzr4jYqP/4DFv4BExoRFREZERlvHgAAChdZbx8AAAooAwAABhMnEicoBgAABiMt"+
        "Qxzr4jYqP/4DFv4BExsRGi0EERssIBEWFTMIERosDxEbLAtychQAcHMQAAAKehEYExYRGxMXERgXWBMYERgRCW8mAAAKP2H///8RFhYvC3KwFABwcxAAAAp6EQkRFm8n"+
        "AAAKExwRCREWb1UAAAoRFywHERxvOgAAChcTHSsWERQRHBEdbx8AAApvLQAAChEdF1gTHREdERxvHgAACjLfERQWbx8AAAoRFBEUbx4AAAoXWW8fAAAKKAMAAAYTKBIo"+
        "KAYAAAYjLUMc6+I2Kj89uP7//xEUERRvHgAAChdZb4UAAAoRCW8mAAAKLQoRFG8eAAAKGS8LcjsVAHBzEAAACnoHERRvOwAAChEJbyYAAAoWPV7+//8RIhdYEyIRIhEh"+
        "jmk/LPz//wcoUAAABgICe1gAAAR9WQAABAhvhgAAChMpK28SKSiHAAAKEx4cjR8AAAETHwZvgwAAChEeER9viAAAChYTICtFAgJ7WQAABAIRHxEgF18ZWpkRHxcRIBdj"+
        "F18ZWliZER8YESAYYxdfGVpYmXNmAAAKKEoAAAYoEwAACn1ZAAAEESAXWBMgESAeMrYSKSiJAAAKLYjeDhIp/hYXAAAbbyQAAArcB3MeAAAGKgAAARAAAAIAaQR85QQO"+
        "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"+
        "8ABTAHMBu0cAAAAAhhjwAFMAcwHERwAAAACGAGgPdwBzAWqKAAAAAIYY8ABTAHQBcooAAAAAhgAxGJ8PdAGNigAAAACGADwYpQ92AQCsAAAAAIYY8ABTAHgBEKwAAAAA"+
        "hgBiGi0ReAEIrAAAAACGGPAAUwB5AbysAAAAAIYAkBp3AHkBgLwAAAAAhhjwAFMAegGIvAAAAACGGPAAUwB6AZC8AAAAAIYAGhxTAHoBAAABAGMJAAACAGUJAAABACIK"+
        "AAACAGcJAAABACIKAAACAGcJAAABACIKAAACACQKAAABACYKAAABACYKAAABACIKAAABACIKAAACAGcJAAABACgKAAABACoKAAACACwKAAABACgKAAABACIKAAABACIK"+
        "AAACAC8KAAADADEKAAABACgKAAABACgKAAACAGcJAAABACgKAAABACgKAAABACgKAAABADMKAAACADUKAAADADcKAAABACIKAAACAGcJAAADADUKAAABADoKAAABAEAK"+
        "AAABACgKAAABAEAKAAABACgKAAABACgKAAACAEIKAAADAEQKAAABAEgKAAACAE0KAAADAFEKAAABAFYKAAACAFsKAAADAGAKAAABAC8KAAABAGkKAAACADUKAAADAG8K"+
        "AAABACgKAAACAHQKAAABACIKAAACAGcJAAADAHQKAAABAHoKAAACACIKAAADAGcJAAABAG4JAAACACYKAAABAH8KAAACAIEKAAABAIcKAAACADUKAAADAI0KAAABAJMK"+
        "AAABADMKAAACAEIKAAABAEAKAAABAEAKAAACAJUKAAADAEQKAAABACgKAAABACIKAAACAJcKAAABAE0KAAABAGMJAAACAGUJAAABAEAKAAABAJsKAAACAJ8KAAABAEAK"+
        "AAACACgKAgADAKcKAAABAEAKAAACAC8KAAABAEAKAAACAJMKAAABACIKAAACAGcJAAADAFsKAAABANgKAAACAN4KAAADAOMKAAABACIKAAACAGcJAAABACIKAAACAGcJ"+
        "AAABACgKAAABACgKAAABACgKAAABACYKAAACAH8KAAABACgKAAACAOoKAAABACgKAAACAOoKAAABAOoKAAABAOwKAAABAOoKAAABACIKAAACAGcJAAABAPEKAAACAH8K"+
        "AAADAPQKAAAEAPkKAAAFAP4KAAABALUCAAACAG4JAAABALUCAAABALUCAAACAEIKAAABACIKAAACAH8KAAADAM4CAAAEAPkKAAAFAP4KAAABACYKAAACAH8KAAADAM4C"+
        "AAAEAPkKAAABAJUKAAABACgKAAACAAQLAAABACgKAAABAG4JAAABAAQLAAABAAcLAAABAA8LAAACABgLAAABAAQLAAABAAQLAAACAG4JAAABAAQLAAACAG4JAAADACML"+
        "AAABAJUKAAACALUCAAABAJUKAAABAAEIAAACACcLAAADAPYHAAAEACsLAAAFADALAAABADQLAAACADgLAAABAD8LAAACAEILAAADAEYLAAAEAEsLAAAFAGMJAAAGAGUJ"+
        "AAAHAFELAAAIAMMCAAAJAFMLAAAKAG4JAAALAFcLAAAMAFsLAAABAMMCAAACAGELAAABAMMCAAACAGcJAAADAJMKAAABAMMCAAACAGcLAAADAGsLAAAEAG4LAAABAMMC"+
        "AAACAGcLAAADAGsLAAAEAEYLAAABAMMCAAACAHELAAABAMMCAAACAHQLAAADAHkLAAABAMMCAAABAMMCAAACAH8LAAABAMMCAAACAIQLAAABABcCAAACAEsLAAADAIgL"+
        "AAAEAD8LAAABAMMCAAACAI0LAAADAGMJAAAEAGUJAAAFAFELAAAGAJELAAAHAKYJAAABAIoJAAACAHQLAAADAJQLAAABAIoJAAACAEYLAAADAJMKAAAEAHQLAAAFAKYJ"+
        "AAABAMMCAAABAMMCAAACAIoJAAABAMMCAAACAHEJAAABAJELAAACAFELAAADAJoLAAAEAJ4LAAAFAKULAAAGAKwLAAAHALMLAAAIALkLAAAJAMALAAAKAMgLAAALAM8L"+
        "AAAMANQLAAANANwLAAAOAOILAAABAOcLAAABAEsLAAACAOsLAAADAOcLAAABAJUKAAABAMMCAAACAJUKAAABAMMCAAACAPELAAABAMMCAAACAPcLAAABAMMCAAACAPcL"+
        "AAABAMMCAAACAPwLAAADAAAMAAAEAAYMAAABAMMCAAACAPwLAAADAAYMAAABAAwMAAABABcCAAACAOoKAAADAGcJAAABABEMAAACABcMAAABAB8MAAACABEMAAADABcM"+
        "AAABACYMAAACAD8LAAABACgKAAACAOMKAAADACwMAAAEADUMAAABACYKAAABAG4JAAACAN4KAAABAG4JAAACAN4KAAADAOMKAAABAG4JAAABAMMCAAABACYKAAABAG4J"+
        "AAACAGcLAAADACIKAAABAG4JAAACADMKAAABAG4JAAABAG4JAAACAGkJAAADAEYLAAAEAGMJAAAFAGUJAAAGAFELAAAHAJELAAAIAEsLAAAJAEAMAAABAGMJAAACAGUJ"+
        "AAADAFELAAAEADMKAAABAGMJAAACAGUJAAADADMKAAABAG4JAAACAGMJAAADAGUJAAAEAFELAAAFADMKAAABAG4JAAACAGMJAAADAGUJAAAEAFELAAAFABEMAAAGAEUM"+
        "AAABAG4JAAACAGMJAAADAGUJAAAEAFELAAAFAFQIAAAGAE0MAAABAMMCAAACAGYMAAABAG4MAAABAGcLAAACAHYMAAABAG4JAAACAHwMAAABAIoJAAACACIKAAADAPEL"+
        "AAAEAOsLAAABAIEMAAABAG4JAAACAIYMAAABAMMCAAACAGcLAAADAGsLAAAEAG4LAAABAB8MAAABAOoKAAABAOoKAAABAIsMAAACAJIMAAABAMMCAAACAGcLAAADAGsL"+
        "AAAEAG4LAAABAMMCAAACAGcLAAADAGsLAAAEAG4LAAAFAJkMAAAGAIsMAAABADgLAAABAKIMAAACACYKAAABAGMJAAACAGUJAAADAFELAAAEAMMCAAABAB8MAAACAKQM"+
        "AAADABEMAAAEAKYJAAABAGELAAACAHYMAAABAD8LAAABAKwMAAABALEMAAABALgMAAABALgMAAABALgMAAABADALAAABAGcJAAACAEIKAAABAGcJAAABAGcJAAABACYK"+
        "AAABACQKAAACACYKAAABACQKAAACACYKAAABACgKAAABACgKuQDwAFMAwQDwAFMAyQDwAFcB0QDwAFMA2QDwAJYG6QBNDZwG8QDwAKEG6QBsDZwG6QBwDZwG+QBGAaoG"+
        "AQGCDa8G6QCJDZwG+QCRDbYG+QCcDbYG6QCrBJwGmQDwAKEGEQDwAFMA6QCiDc4G6QDFAs4GDACmDdsGDADoAk8A+QDNDekGFADwADAGHADvDQMHGQEIDhQHKQHwAFMA"+
        "DADwAFMAJAAzDk0HLABBDmMHNADoAk8ANABNDm8HNAAzDk0HPABBDmMHDAApA30HPABWDoMHOQFrDlMALABWDoMHJADoAk8AJABNDm8HRAArCX0H6QBzDs4G6QDgA5wG"+
        "GQFwAjIINADwAFMANAApA30HTAB/DmMITACLDmwITADwAFMAVADwAFMAJADwAFMATAC4DocIXAAzDpwIZABBDmMHVADBDrEIVAApA7EITABNDrcI6QDFAr4INADKDlMA"+
        "JAApA30HZABWDoMHbADoAk8AbABNDm8HbADwAFMAdADSDoMHdADfDmMHbAApA30HRADwADAGAQGCDV8JfADwAFMAfAApA30HfABNDm8HAQGCDYMJhADwAFMAhAApA30H"+
        "hADoAk8AhABNDm8HhACADx0G6QCMD5wG6QCiDb4INACLDhIK6QCNBJwGjADwAFMAjAApA30HjABNDm8HJACVD1cBlADwAFMAnADwAFMAUQCzD/8KlAApA30HeQHIDwYL"+
        "nAApA7EIlABNDm8HQQDaDwwLlADoAk8AcQDsAAoAcQDuAAoAcQCLBAoAcQDwADcLaQDsAAoAaQDuAAoAaQCLBAoAaQDwADcLeQDlDz4LlAAzDk0HpABBDmMHpABWDoMH"+
        "UQAEEFkLiQExEF8LmQF5EGgLqQGSEG4LqQGdEHMLsQGzEFMAEQC7EIwLwQHvEJALwQEFEZYLyQEcEZwLrADwADAGJAAIDtsLtADwAFMAtABNDm8HtADoAk8ADABNDm8H"+
        "tAApA30HyQGAERwM6QGgESUM6QGuEUEAyQG5ESoMyQHKETQM+QHoET0MAQL8EUYMwQELEkwMGQIUElIMNACVD1cBnAAzDmEMvABBDmMHGQIjEnQMvABWDoMHwQE6EvcM"+
        "KQJEEv0MiQBiEgcNKQJ0EhwNxADoAk8AxAApA30HxABwAlMASQKnEkgNSQK4ElENSQLQEjkAYQDZEv8KzADSDoMHzADjEmMHwQH0Em8NWQL9EnUNwQEME3wNYQIVE3UN"+
        "4QHSBUcE4QEdE1QEwQEwE4INaQI5E9oDcQJQEwoAcQJWEwoAcQJdEwQCcQL3C4gNcQJ5E40NcQKDE0QAcQKOE0QAcQKaE0QAaQKlE5INxAAzDk0H1ABBDmMHiQLCE/IA"+
        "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"+
        "6QCSBgEAAAHrAKIGAQAAAe0AtQYBAAAB7wDCBgEABAHxAMsGAQAAAfMA1QYBAAAB9QDbBgEAAAH3AOUGAgAEAfkA8wYCAAAB+wD/BgIAAAH9ABAHAgAAAf8AGgcCAAAB"+
        "AQEnBwIAAAEDATQHAgAAAQUBQQcCAAABBwFLBwIAAAEJAVsHAgAAAQsBZwcCAAQBDQFwBwMAAAE5ARwaAQAEAWUBwQkBAASAAAAAAAAAAAAAAAAAAAAAABsNAAAEAAAA"+
        "AAAAAAAAAAABALkAAAAAAC4KAAAAAAAAAAAAAAAAGgQAAAAABAAAAAAAAAAAAAAAAQCUDgAAAAAuCgAAAAAAAAAAAAAAAJ4PAAAAAC4KpAYAAAAAAAAAAAAA2xAAAAAA"+
        "CQAIABEAEAASABAAEwAQABQAEAAVABAAFwAFABgACgAZAAoAGgAKABsACgAcAA8AHQAQAB4AEAAfABYAIAAWADMAJQcAAAAAADxNb2R1bGU+AFFNU3BpcmFsMTAzLmRs"+
        "bABTUFYAU1BDb25maWcAU1BFZGdlAFNQVHJlZQBTUFNoYXBlAFNQQ3V0AFNQR3JpZABQYWlyAFNQUGxhbgBTUEdyb3VwTm9kZQBTUEZyYW1lAFNQTW90aW9uAFNQSm9i"+
        "AFNQU3RhdGUAU1BGb3JtAERpYWxvZ1Byb2MAUFQAUmVjdABJdGVtAE1vbml0b3IATlhfU3BpcmFsX1BvY2tldABtc2NvcmxpYgBTeXN0ZW0AVmFsdWVUeXBlAE9iamVj"+
        "dABNdWx0aWNhc3REZWxlZ2F0ZQBYAFkALmN0b3IAb3BfQWRkaXRpb24Ab3BfU3VidHJhY3Rpb24Ab3BfTXVsdGlwbHkAZ2V0X0xlbjIAZ2V0X0xlbgBVbml0AExlZnQA"+
        "RG90AENyb3NzAFJheQBUb1N0cmluZwBMZW4yAExlbgBEAFN0ZXAARGVwdGgARHoAU2lkZQBCb3R0b20AU2FmZQBGZWVkAFBsdW5nZQBScG0AQmxlbmQARW50cnlSAEFu"+
        "Z2xlAFJ1bgBBegBNb2RlAEVudHJ5AENsaW1iAEZpeGVkAEZpbmlzaABOdWxsYWJsZWAxAFBpY2sAZ2V0X0xpbWl0AGdldF9MZXZlbHMAQ2hlY2sATGltaXQATGV2ZWxz"+
        "AEEAQgBWAEludgBEMgBIaXQARQBsb3cAaGlnaABsAHIAWDAAWDEAWTAAWTEASW5jbHVkZQBTeXN0ZW0uQ29sbGVjdGlvbnMuR2VuZXJpYwBMaXN0YDEAQm91bmQAQmVz"+
        "dABEaXN0AEluc2lkZQBDbGVhcmFuY2UAQ2xlYXIATG9vcHMARWRnZXMATwBVAFIAS2luZABCb3gAUmVjdERpc3QAQXJlYQBQAEMARGlyAEFjdGlvbmAxAFdhbGsAdABu"+
        "eABueQB4MAB5MABoAE1heABQZWFrAGYAcHJldgBxdWV1ZQBBdABSYW1wU3RhcnQAZ2V0X0NvdW50AE5vZGUAUm91dGUARGljdGlvbmFyeWAyAExpbmsAT25FZGdlAFBh"+
        "dGhzAE1pc3NlZABDb3VudABBZGQAVGF1AFMAU3BpcmFscwBDb25uZWN0b3JzAFJlcGFpcnMATGltaXRlZABRAFN0YXJ0AEdyaWQATWFyZ2luAFBsYW5MZW5ndGgARWZm"+
        "ZWN0aXZlU3RlcABSaW5ncwBndWFyZABzZW5zZQBnZXRfSGVyZQBMaW5lAEFyYwBUbwBBcmNPSwBUcmFjZQBDaGVja1BhdGgAQ2lyY2xlAExvY2FsAFJlY3RhbmdsZQBT"+
        "aW1wbGlmeQBSb3VuZABDbG9zZXN0AFJvdGF0ZQBTYW1wbGUATW9ycGgAQmxlbmRMaW5rcwBHZW5lcmFsAEhlcmUATlhPcGVuAE5YT3Blbi5DQU0ATkNHcm91cABHcm91"+
        "cABPcmllbnRHZW9tZXRyeQBNY3MAQ29udGFpbnNTb3VyY2UAQ0FNU2V0dXAAVmlldwBPcGVyYXRpb24AR3VpZGUAUG9pbnQzZABWZWN0b3IzZABaAEZsb29yAEJvZHlU"+
        "b3AARGVsdGEAWFkASGVpZ2h0AEFicwBQYXJ0AFJlc29sdmVNY3MAUmVhZABDb3B5AEhhc1BhcnQAVG9wb2xvZ3kAQm91bmRhcmllcwBDYW1QYXRoTW90aW9uVHlwZQBI"+
        "ZWxpeABBcmNUb2xlcmFuY2UAUHJvZ3JhbQBNZXRob2QAR2VvbQBUb29sAEZyYW1lAFBsYW4ATmFtZQBNb3ZlcwBUb29sVmFsAElzTWlsbABDaGVja1Rvb2wAUHVzaABC"+
        "dWlsZABPdmVycmlkZVoAUGVyY2VudABPdXJzAExvYWQAUG9zAEVtaXQAVmVyaWZ5AHN0YWdlAHJvbGxiYWNrAFN1bW1hcnkAQXBwbHkAS2V5AFByZXNlbnQATnVtYmVy"+
        "AEluZGV4AFNhdmUARwBEaWFsb2dTdHlsZQBaZXJvAERpYWxvZ0JveEluZGlyZWN0UGFyYW1XAEVuZERpYWxvZwBDcmVhdGVXaW5kb3dFeFcAU2V0V2luZG93VGV4dFcA"+
        "U3lzdGVtLlRleHQAU3RyaW5nQnVpbGRlcgBHZXRXaW5kb3dUZXh0VwBTZW5kTWVzc2FnZVcAU2VuZFRleHQARW5hYmxlV2luZG93AEludmFsaWRhdGVSZWN0AFVwZGF0"+
        "ZVdpbmRvdwBNb25pdG9yRnJvbVdpbmRvdwBHZXRNb25pdG9ySW5mb1cAQWRqdXN0V2luZG93UmVjdEV4AFNldFdpbmRvd1BvcwBGaWxsUmVjdABEcmF3VGV4dFcAR2V0"+
        "REMAUmVsZWFzZURDAEdldERldmljZUNhcHMAQ3JlYXRlRm9udFcAQ3JlYXRlU29saWRCcnVzaABDcmVhdGVQZW4ARGVsZXRlT2JqZWN0AFNlbGVjdE9iamVjdABTZXRU"+
        "ZXh0Q29sb3IAU2V0QmtNb2RlAFNldFBvbHlGaWxsTW9kZQBQb2x5UG9seWdvbgBQb2x5bGluZQBHZXRNb2R1bGVIYW5kbGVXAFJnYgBpbmsAbXV0ZWQAYmx1ZQBvcmFu"+
        "Z2UAcGFydABlZGl0aW5nAGluc2lkZQBzZWxlY3RlZABlbnRyeQBmcmFtZQBzaGFwZQBhcHByb3ZlZABjdAB2YWx1ZXMAaW5kaWNlcwBncm91cHMAcmVzb3VyY2VzAG93"+
        "bmVyAGZvcm0AbW9kdWxlAGZvbnQAYm9sZAB3aGl0ZQBmaWVsZABzY2FsZQByZWFkeQBmaW5pc2gAYmFkAGlzc3VlAEV4Y2VwdGlvbgBmYWlsdXJlAHJlcG9ydABjYXB0"+
        "aW9uAGRpYWdub3N0aWMAUmVwb3J0AEVycm9yAEZvcm1hdABBZGRQYXJlbnQAQ29sbGVjdABLZWVwAFB4AFNlbmQAU2V0AENoaWxkAExhYmVsAEhlYWQAQnV0dG9uAEZp"+
        "ZWxkAENvbWJvAEluaXQARGlzcGxheUNoaWxkAFNob3dSZXBvcnRCdXR0b24AU3RhdHVzAFN0YWxlAFJlZnJlc2hTaGFwZQBOdW0AQ2FsY3VsYXRlAFN0cm9rZQBEcmF3"+
        "AENvbW1hbmQAUHJvYwBTaG93AEludm9rZQBJQXN5bmNSZXN1bHQAQXN5bmNDYWxsYmFjawBCZWdpbkludm9rZQBFbmRJbnZva2UAeAB5AGIAdHlwZQBpZABpbmRleABh"+
        "Y3Rpb24Ac3RhdGUAY2hpbGQAZGMAYXJlYQBkYXRhAGNiAGJvdW5kcwB3b3JrAGZsYWdzAFNDUklQVF9WRVJTSU9OAFRpdGxlAE1lc3NhZ2VCb3hXAE1lc3NhZ2UARGV0"+
        "YWlscwBBY3Rpb24AU2VsZWN0SW5OWABXb3JrAHVkb3AAdWRvcGNvcHkAdWRvcGRlbGV0ZQBNYWluAEdldFVubG9hZE9wdGlvbgBhAGsAdgBwAGUAcjIAaQBqAHMAZABk"+
        "MgBsb29wcwBxAGMAZGlyAGZyb20AdG9sAGVtaXQAdHJlZQBzdGVwAGRpYW1ldGVyAHNoaWZ0AHNlZWQAbGltaXQAbGluawB6AGNsaW1iAHN3ZXB0AHJlYWNoAG4AbwBj"+
        "dXQAcmF3AGNvbnRvdXIAZGlzdABTeXN0ZW0uUnVudGltZS5JbnRlcm9wU2VydmljZXMAT3V0QXR0cmlidXRlAHNldHVwAHZpZXcAc291cmNlAGcAcm93cwB4eQBmZWVk"+
        "AGtpbmQAaGVsaXgAb3AAY3JlYXRlZABleGlzdGluZwBmcm9tRGlhbG9nAG1heABkbGcAcHJvYwBhcmcAd2luAHJlc3VsdABleABjbHMAdGV4dABzdHlsZQB3AHBhcgBt"+
        "b2QAcGFyYW0AdmFsdWUAbXNnAHdwAGxwAG9uAHJlY3QAZXJhc2UAZmxhZwBtb24AbWVudQBpbnMAaHQAYnJ1c2gAZXNjAG9yaWVudAB3ZWlnaHQAaXRhbGljAHVuZGVy"+
        "AHN0cmlrZQBjaGFyc2V0AG91dHB1dABjbGlwAHF1YWxpdHkAcGl0Y2gAZmFjZQByZ2IAd2lkdGgAY29sb3IAbW9kZQBwdHMAc2l6ZXMAY291bnQAZmlsZQB0aXRsZQBj"+
        "b250ZW50AHBhcmVudAB3aGVyZQBib3VuZGFyeQB1c2VyUGFyYW1zAGhlYWQAaW5pdGlhbABvcHRzAFBhcmFtQXJyYXlBdHRyaWJ1dGUAY29tbWFuZAB2aXNpYmxlAGVy"+
        "cm9yAG5hbWUAaXRlbQBjb2RlAG9iamVjdABtZXRob2QAY2FsbGJhY2sAdQBtZXNzYWdlAHBpY2sAcHJvbXB0AGFyZ3MAU3lzdGVtLlJ1bnRpbWUuQ29tcGlsZXJTZXJ2"+
        "aWNlcwBDb21waWxhdGlvblJlbGF4YXRpb25zQXR0cmlidXRlAFJ1bnRpbWVDb21wYXRpYmlsaXR5QXR0cmlidXRlAFFNU3BpcmFsMTAzAFN0cnVjdExheW91dEF0dHJp"+
        "YnV0ZQBMYXlvdXRLaW5kAE1hdGgAU3FydABJbnZhbGlkT3BlcmF0aW9uRXhjZXB0aW9uAENvcwBTaW4ARG91YmxlAFN0cmluZwBDb25jYXQAQ2VpbGluZwBJc0luZmlu"+
        "aXR5AElzTmFOAE1pbgBUb0FycmF5ADw+Y19fRGlzcGxheUNsYXNzMQA8LmN0b3I+Yl9fMABDb21wYXJlVG8AQ29tcGFyaXNvbmAxAENvbXBhcmVyYDEAQ3JlYXRlAEFy"+
        "cmF5AElDb21wYXJlcmAxAFNvcnQAQ29tcGlsZXJHZW5lcmF0ZWRBdHRyaWJ1dGUARW51bWVyYXRvcgBHZXRFbnVtZXJhdG9yAGdldF9DdXJyZW50AGdldF9JdGVtAE1v"+
        "dmVOZXh0AElEaXNwb3NhYmxlAERpc3Bvc2UAQXRhbjIASW50MzIAVHJ5R2V0VmFsdWUAc2V0X0l0ZW0AU3lzdGVtLkNvcmUASGFzaFNldGAxAEtleUNvbGxlY3Rpb24A"+
        "Z2V0X0tleXMAQ29udGFpbnMAUmV2ZXJzZQBnZXRfSGFzVmFsdWUAR2V0VmFsdWVPckRlZmF1bHQAb2sAPD40X190aGlzADxBcmNPSz5iX18wADw+Y19fRGlzcGxheUNs"+
        "YXNzNQBsaXN0ADxUcmFjZT5iX18zADw+Y19fRGlzcGxheUNsYXNzOAA8PmNfX0Rpc3BsYXlDbGFzc2EAQ1MkPD44X19sb2NhbHM5AGxpbQA8Q2hlY2tQYXRoPmJfXzcA"+
        "Qm9vbGVhbgBSZW1vdmVSYW5nZQBUYW4AQnl0ZQBSZW1vdmVBdABOWE9wZW4uVXRpbGl0aWVzAFRhZwBHZXRSb290AFRhZ2dlZE9iamVjdABnZXRfVGFnAENBTU9iamVj"+
        "dABHZXRNZW1iZXJzAGdldF9DQU1TZXR1cABOQ0dyb3VwQ29sbGVjdGlvbgBnZXRfQ0FNR3JvdXBDb2xsZWN0aW9uAE1pbGxPcmllbnRHZW9tQnVpbGRlcgBDcmVhdGVN"+
        "aWxsT3JpZW50R2VvbUJ1aWxkZXIAT3JpZW50R2VvbUJ1aWxkZXIAQ2FydGVzaWFuQ29vcmRpbmF0ZVN5c3RlbQBnZXRfTWNzAENvb3JkaW5hdGVTeXN0ZW0AZ2V0X09y"+
        "aWdpbgBHZXREaXJlY3Rpb25zAEJ1aWxkZXIARGVzdHJveQBNZW1iZXJ3aXNlQ2xvbmUARmVhdHVyZUdlb21ldHJ5AE5YT3Blbi5VRgBVRlNlc3Npb24AR2V0VUZTZXNz"+
        "aW9uAFVGQ2FtYm5kAGdldF9DYW1ibmQAQ2FtR2VvbVR5cGUAQXNrQm91bmRhcmllcwBOWEV4Y2VwdGlvbgA8VG9wb2xvZ3k+Yl9fMABDUyQ8PjlfX0NhY2hlZEFub255"+
        "bW91c01ldGhvZERlbGVnYXRlMQBJbnRQdHIAQm91bmRhcnlEYXRhAEFza0JvdW5kYXJ5RGF0YQBDYW1Cb3VuZGFyeVR5cGUAYm91bmRhcnlfdHlwZQBwbGFuZV90eXBl"+
        "AEFza0JvdW5kYXJ5SXRlbXMAQXNrSXRlbUVudGl0eQBOWE9iamVjdE1hbmFnZXIAR2V0AEVkZ2UAQ3VydmUAQm9keQBHZXRCb2R5AFVGTW9kbABnZXRfTW9kbABBc2tD"+
        "dXJ2ZVBvaW50cwBBc2tCb3VuZGluZ0JveABVRlBhcmFtAGdldF9QYXJhbQBBc2tEb3VibGVWYWx1ZQBUeXBlcwBTdWJ0eXBlcwBHZXRUeXBlQW5kU3VidHlwZQBBc2tJ"+
        "bnRWYWx1ZQBNaWxsVXNlckRlZmluZWQATlhPYmplY3QAQXR0cmlidXRlVHlwZQBIYXNVc2VyQXR0cmlidXRlAEdldEludGVnZXJVc2VyQXR0cmlidXRlAGdldF9OYW1l"+
        "AEdldFBhcmVudABnZXRfVmFsdWUAVUZVZG9wAGdldF9VZG9wAEFza09wZXIAVUZPcGVyAGdldF9PcGVyAEFza1BhdGgAb3BfRXF1YWxpdHkAVUZQYXRoAGdldF9QYXRo"+
        "AEluaXRUb29sUGF0aABTcGluZGxlT24Ac3BlZWQAbWF4cnBtAHJhbmdlAFNwaW5kbGVNb2RlAERpcmVjdGlvbgBkaXJlY3Rpb24Ac3BlZWRfZmxhZwBtYXhycG1fZmxh"+
        "ZwByYW5nZV9mbGFnAENyZWF0ZVNwaW5kbGVPbgBMaW5lYXJNb3Rpb24AcG9zaXRpb24AdG9vbF9heGlzAGZlZWRfdmFsdWUARmVlZFVuaXQAZmVlZF91bml0AE1vdGlv"+
        "blR5cGUAQ3JlYXRlTGluZWFyTW90aW9uAEhlbGljYWxNb3Rpb24Ac3RhcnQAc3RhcnRfdG9vbF9heGlzAGVuZABlbmRfdG9vbF9heGlzAGFyY19heGlzAGFyY19jZW50"+
        "ZXIAYXJjX3JhZGl1cwB0b2xlcmFuY2UAdGltZXMAbWF0ZXJpYWxfc2lkZQBTaGFwZQBDcmVhdGVIZWxpY2FsTW90aW9uAENpcmN1bGFyTW90aW9uAENyZWF0ZUNpcmN1"+
        "bGFyTW90aW9uAEVuZFRvb2xQYXRoAEFzazJkVmFsdWUAUGF0aABHZXRQYXRoAGdldF9OdW1iZXJPZlRvb2xwYXRoRXZlbnRzAFBhdGhFdmVudABHZXRGaXJzdEV2ZW50"+
        "AEdldE5leHQAVHJhbnNpZW50T2JqZWN0AENhbVBhdGhNb3Rpb25TaGFwZVR5cGUASXNUb29scGF0aEV2ZW50QU1vdGlvbgBQYXRoTGluZWFyTW90aW9uAEdldExpbmVh"+
        "ck1vdGlvbgBQYXRoQ2lyY3VsYXJNb3Rpb24AR2V0Q2lyY3VsYXJNb3Rpb24AUGF0aEhlbGl4TW90aW9uAEdldEhlbGl4TW90aW9uAGdldF9FbmRQb2ludABDYW1QYXRo"+
        "RmVlZFVuaXRUeXBlAEdldEZlZWRyYXRlAENhbVBhdGhEaXIAZ2V0X0RpcmVjdGlvbgBnZXRfQXJjQ2VudGVyAGdldF9BcmNSYWRpdXMAU2F2ZVBhdGgAQXBwZW5kTGlu"+
        "ZQBvcF9JbmVxdWFsaXR5AEFwcGVuZABTZXNzaW9uAEdldFNlc3Npb24AUGFydENvbGxlY3Rpb24AZ2V0X1BhcnRzAGdldF9Xb3JrAFN0cmluZ0NvbXBhcmVyAGdldF9P"+
        "cmRpbmFsSWdub3JlQ2FzZQBJRXF1YWxpdHlDb21wYXJlcmAxAE9wZXJhdGlvbkNvbGxlY3Rpb24AZ2V0X0NBTU9wZXJhdGlvbkNvbGxlY3Rpb24AVGFnZ2VkT2JqZWN0"+
        "Q29sbGVjdGlvbgBTeXN0ZW0uQ29sbGVjdGlvbnMASUVudW1lcmF0b3IAVW5kb01hcmtJZABNYXJrVmlzaWJpbGl0eQBTZXRVbmRvTWFyawBVc2VEZWZhdWx0TmFtZQBJ"+
        "c1Rvb2xQYXRoTG9ja2VkAFNldEludFZhbHVlAFNldERvdWJsZVZhbHVlAFNldDJkVmFsdWUAVXNlckRlZmluZWRPcHIAU2V0U3RhdHVzVG9SZWdlbmVyYXRlAERlbGV0"+
        "ZVVuZG9NYXJrAEdlbmVyYXRlVG9vbFBhdGgAQXNrUGF0aEV4aXN0cwBHZXRTdGF0dXMAVW5kb1RvTWFyawBBZ2dyZWdhdGVFeGNlcHRpb24AR2V0UmVhbFVzZXJBdHRy"+
        "aWJ1dGUAPD5jX19EaXNwbGF5Q2xhc3MyADxTYXZlPmJfXzAAPFNhdmU+Yl9fMQBVcGRhdGUAT3B0aW9uAFNldFVzZXJBdHRyaWJ1dGUAQWN0aW9uYDIARGxsSW1wb3J0"+
        "QXR0cmlidXRlAHVzZXIzMi5kbGwAZ2RpMzIuZGxsAGtlcm5lbDMyLmRsbABFbnZpcm9ubWVudABnZXRfTmV3TGluZQBSZXBsYWNlAFJlbW92ZQBTeXN0ZW0uR2xvYmFs"+
        "aXphdGlvbgBDdWx0dXJlSW5mbwBnZXRfSW52YXJpYW50Q3VsdHVyZQBJRm9ybWF0UHJvdmlkZXIAPENvbGxlY3Q+Yl9fMQBQcmVkaWNhdGVgMQBDUyQ8PjlfX0NhY2hl"+
        "ZEFub255bW91c01ldGhvZERlbGVnYXRlMwA8Q29sbGVjdD5iX18yAENTJDw+OV9fQ2FjaGVkQW5vbnltb3VzTWV0aG9kRGVsZWdhdGU0AFN0cmluZ0NvbXBhcmlzb24A"+
        "RXF1YWxzAFN0YXJ0c1dpdGgAQ29udGFpbnNLZXkARmluZEluZGV4AG9wX0V4cGxpY2l0AGdldF9DYXBhY2l0eQBUeXBlAFJ1bnRpbWVUeXBlSGFuZGxlAEdldFR5cGVG"+
        "cm9tSGFuZGxlAE1hcnNoYWwAU2l6ZU9mAGdldF9MZW5ndGgAU2hvd1dpbmRvdwBUcmltAE51bWJlclN0eWxlcwBUcnlQYXJzZQA8PmNfX0Rpc3BsYXlDbGFzczkAYXIA"+
        "c2MARnVuY2AyADxEcmF3PmJfXzcAPD5jX19EaXNwbGF5Q2xhc3NjAENTJDw+OF9fbG9jYWxzYQA8RHJhdz5iX184AFRvSW50NjQAZ2V0X01lc3NhZ2UAUHRyVG9TdHJ1"+
        "Y3R1cmUAQWxsb2NIR2xvYmFsAFdyaXRlSW50MzIAV3JpdGVJbnQxNgBHZXRMYXN0V2luMzJFcnJvcgBHQwBLZWVwQWxpdmUARnJlZUhHbG9iYWwAVUZVaQBnZXRfVWkA"+
        "R2V0RGVmYXVsdFBhcmVudABDQU1TZXNzaW9uAGdldF9DQU1TZXNzaW9uAFBhdGhEaXNwbGF5AGdldF9QYXRoRGlzcGxheQBTaG93VG9vbFBhdGgALmNjdG9yAGdldF9J"+
        "c0JhdGNoAExpc3RpbmdXaW5kb3cAZ2V0X0xpc3RpbmdXaW5kb3cAT3BlbgBXcml0ZUxpbmUAZ2V0X0Vycm9yQ29kZQBMb2NrVWdBY2Nlc3MAVW5sb2NrVWdBY2Nlc3MA"+
        "PD5jX19EaXNwbGF5Q2xhc3MzAENTJDw+OF9fbG9jYWxzMgBQb2ludEJhc2VNZXRob2QAaG93AHRhZwBhbnN3ZXIAPFBpY2s+Yl9fMABQb2ludENvbnN0cnVjdABCYXNl"+
        "UGFydABVbml0cwBnZXRfUGFydFVuaXRzAElzQ2FtU2Vzc2lvbkluaXRpYWxpemVkAEFza1Vkb3AAUHVycG9zZQBBc2tQdXJwb3NlAEdldENhbUV4aXRPYmplY3QARW5j"+
        "b2RpbmcAZ2V0X1VURjgAQ29udmVydABGcm9tQmFzZTY0U3RyaW5nAEdldFN0cmluZwAAAAAhHQRDBDsENQQyBD4EOQQgAD4EQgRABDUENwQ+BDoELgABCzAALgAjACMA"+
        "IwAAByAALwAgAAA7HwRABD4EMgQ1BEAETARCBDUEIABHBDgEQQQ7BD4EMgRLBDUEIAA/BDAEQAQwBDwENQRCBEAESwQuAAFjKAQwBDMEIABYAFkAIAA0BD4EOwQ2BDUE"+
        "PQQgADEESwRCBEwEIAAxBD4EOwRMBEgENQQgAD0EQwQ7BE8EIAA4BCAANAQ+BCAAOAAwACUAIAA0BDgEMAQ8BDUEQgRABDAELgABfx8EQAQ+BDIENQRABEwEQgQ1BCAA"+
        "MwQ7BEMEMQQ4BD0EQwQsACAAPwRABDgEPwRDBEEEOgQ4BCAAOAQgAEgEMAQzBCAAWgAuACAAFAQ+BD8EQwRBBDoEMAQ1BEIEQQRPBCAANAQ+BCAAMQAwADAAMAAgAEEE"+
        "OwQ+BFEEMgQuAAF1FwQwBDQEMAQ5BEIENQQgAD8EPgQ7BD4ENgQ4BEIENQQ7BEwEPQRLBDUEIAA/BD4ENAQwBEcEOAQsACAAPgQxBD4EQAQ+BEIESwQgADgEIAA9BDUE"+
        "PgRCBEAEOARGBDAEQgQ1BDsETAQ9BEsEOQQgAFIALgABgIsgBDAENAQ4BEMEQQQgADIEOAQ9BEIEPgQyBD4EOQQgADsEOAQ9BDgEOAQgAEYENQQ9BEIEQAQwBCAARARA"+
        "BDUENwRLBCAANAQ+BDsENgQ1BD0EIAAxBEsEQgRMBCAAMQQ+BDsETARIBDUEIAAwACAAOAQgADwENQQ9BEwESAQ1BCAARAAvADIALgABRSMEOgQwBDYEOARCBDUEIAA0"+
        "BDsEOAQ9BEMEIAA9BDAEOgQ7BD4EPQQ9BD4EMwQ+BCAAMgRABDUENwQwBD0EOARPBC4AAUsXBDAENAQwBDkEQgQ1BCAAQwQzBD4EOwQgADIEQAQ1BDcEMAQ9BDgETwQg"+
        "AD4EQgQgADAALAAxALAAIAA0BD4EIAA0ADUAsAAuAAEjHwRDBEEEQgQwBE8EIAAzBDUEPgQ8BDUEQgRABDgETwQuAAFFGgQ+BD0EQgRDBEAEIAA9BDUEIAA3BDAEPAQ6"+
        "BD0EQwRCBCAAOAQ7BDgEIABBBDsEOARIBDoEPgQ8BCAAPAQwBDsELgABKx0ENQQ6BD4EQARABDUEOgRCBD0EMARPBCAANARDBDMEMAQgAFgAWQAuAAEvFARDBDMEMAQg"+
        "AFgAWQAgAD8EQAQ1BDIESwRIBDAENQRCBCAAMQA4ADAAsAAuAAGAgyEENQRCBDoEMAQgAD4EMQRABDAEMQQ+BEIEOgQ4BCAAQQQ7BDgESAQ6BD4EPAQgADIENQQ7BDgE"+
        "OgQwBC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAEgEMAQzBCAAWABZACAAOAQgAEAEMAQ3BDwENQRABEsEIAAzBEAEMAQ9BDgELgABgI0jBDcEOgQ4BDkEIAA/BDUEQAQ1"+
        "BEUEPgQ0BCAAMgQ9BDUEIAA0BD4EQQRCBEMEPwQ9BD4EOQQgAD4EMQQ7BDAEQQRCBDgELgAgABIESwQxBDUEQAQ4BEIENQQgAEQEQAQ1BDcEQwQgADwENQQ9BEwESAQ1"+
        "BDMEPgQgADQEOAQwBDwENQRCBEAEMAQuAAGA6R4EQQRCBEAEPgQyBD4EOgQgADgEOwQ4BCAAQwQ3BDoEMARPBCAAPwQ1BEAENQQ8BEsERwQ6BDAEIABABDAENwQ0BDUE"+
        "OwRPBDUEQgQgADoEMARABDwEMAQ9BCAAPQQwBCAAPQQ1BDQEPgRBBEIEQwQ/BD0ESwQ1BCAANAQ7BE8EIAA+BDQEPQQ+BDkEIABCBD4ERwQ6BDgEIAAyBEAENQQ3BDAE"+
        "PQQ4BE8EIAA3BD4EPQRLBC4AIAAjBDwENQQ9BEwESAQ4BEIENQQgADQEOAQwBDwENQRCBEAEIABEBEAENQQ3BEsELgABRx0ENQRCBCAANAQ+BD8EQwRBBEIEOAQ8BD4E"+
        "MwQ+BCAAPwRDBEIEOAQgADwENQQ2BDQEQwQgADIEOARCBDoEMAQ8BDgELgABNSAEMAQ3BEAESwQyBCAAQAQwBEEERwRRBEIEPQQ+BDMEPgQgADoEPgQ9BEIEQwRABDAE"+
        "LgABRR0ENQQ+BDQEPQQ+BDcEPQQwBEcEPQQ+BDUEIAA/BDUEQAQ1BEEENQRHBDUEPQQ4BDUEIAA6BD4EPQRCBEMEQAQwBC4AAYCREgRLBDEEQAQwBD0EPQRLBDkEIABC"+
        "BDgEPwQgAD0ENQQgAEEEPgQyBD8EMAQ0BDAENQRCBCAAQQQgADoEPgQ9BEIEQwRABD4EPAQuACAAEgRLBDEENQRABDgEQgQ1BCAAqwAQBDIEQgQ+BLsAIAA4BDsEOAQg"+
        "AKsAHwQ+BCAAOgQ+BD0EQgRDBEAEQwS7AC4AAVMkBEAENQQ3BDAEIABBBCAAPwRABDgEPwRDBEEEOgQ+BDwEIAA9BDUEIAA/BD4EPAQ1BEkEMAQ1BEIEQQRPBCAAMgQg"+
        "ADoEMARABDwEMAQ9BC4AAYCVIgQ+BEcEOgQwBCAAMgRABDUENwQwBD0EOARPBCAAPwQ+BD8EMAQ7BDAEIAA9BDAEIAA+BEEEQgRABD4EMgQ+BDoELAAgADcEMAQgADME"+
        "QAQwBD0EOARGBEMEIAA4BDsEOAQgAEEEOwQ4BEgEOgQ+BDwEIAAxBDsEOAQ3BDoEPgQgADoEIABBBEIENQQ9BDoENQQuAAGApRIEOAQ9BEIEPgQyBDAETwQgADsEOAQ9"+
        "BDgETwQgADcEMAQ0BDUEMgQwBDUEQgQgADMEQAQwBD0EOARGBEMELgAgACMEPAQ1BD0ETARIBDgEQgQ1BCAAQAQwBDQEOARDBEEEIAAyBDgEPQRCBDAEIAA4BDsEOAQg"+
        "ADIESwQxBDUEQAQ4BEIENQQgADQEQARDBDMEQwROBCAAQgQ+BEcEOgRDBC4AAYCrHQQwBDoEOwQ+BD0EPQQ+BDUEIAAyBEAENQQ3BDAEPQQ4BDUEIAA/BDUEQAQ1BEEE"+
        "NQQ6BDAENQRCBCAAQQRCBDUEPQQ6BEMEIAA4BDsEOAQgAD4EQQRCBEAEPgQyBD4EOgQuACAAGAQ3BDwENQQ9BDgEQgQ1BCAANAQ7BDgEPQRDBCwAIABDBDMEPgQ7BCAA"+
        "WABZACAAOAQ7BDgEIABCBD4ERwQ6BEMELgABQR0ENQQgAEMENAQwBDsEPgRBBEwEIAA/BD4EQQRCBEAEPgQ4BEIETAQgAEIEQAQwBDUEOgRCBD4EQAQ4BE4ELgABXxEE"+
        "PgQ7BDUENQQgADMAMAAwACAAMAAwADAAIAA0BDIEOAQ2BDUEPQQ4BDkELgAgACMEMgQ1BDsEOARHBEwEQgQ1BCAASAQwBDMEIABYAFkAIAA4BDsEOAQgAFoALgABPx0E"+
        "NQQ0BD4EQQRCBDAEQgQ+BEcEPQRLBDkEIAA3BDAENwQ+BEAEIABYAFkAIAAyBCAAQgQ+BEcEOgQ1BCAAAUEuACAAHwRABD4EMgQ1BEAETARCBDUEIABSACwAIAA/BEAE"+
        "OAQ/BEMEQQQ6BCAAOAQgADoEPgQ9BEIEQwRABC4AAUEhBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAASAQwBDMEPgQyBCAANAQ7BE8EIABBBD8EOARABDAEOwQ4BC4A"+
        "ASshBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAMgQ4BEIEOgQ+BDIELgABayQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDkEIABSACAAQQQ7BDgESAQ6BD4EPAQgADwE"+
        "MAQ7BCAANAQ7BE8EIAA0BDAEPQQ9BD4EMwQ+BCAAQwQzBDsEMAQgADoEMARABDwEMAQ9BDAELgABEx0EMAQgADIEOARCBDoENQQgAAFTIABEBDgEOgRBBDgEQAQ+BDIE"+
        "MAQ9BD0ESwQ5BCAAUgAgAD0ENQQgAD8EPgQ8BDUESQQwBDUEQgRBBE8ELgAgABwEMAQ6BEEEOAQ8BEMEPAQgAAE9IAA8BDwELgAgABgEQQQ/BD4EOwRMBDcEQwQ5BEIE"+
        "NQQgADAENAQwBD8EQgQ4BDIEPQRLBDkEIABSAC4AAYCHIwQzBD4EOwQgADoEPgQ9BEIEQwRABDAEIAA9BDUEIAAyBDwENQRJBDAENQRCBCAARAQ4BDoEQQQ4BEAEPgQy"+
        "BDAEPQQ9BEsEOQQgAFIALgAgABIESwQxBDUEQAQ4BEIENQQgADAENAQwBD8EQgQ4BDIEPQRLBDkEIABABDUENgQ4BDwELgABVyQEOAQ6BEEEOARABD4EMgQwBD0EPQRL"+
        "BDkEIABSACAAPQQwBEAEQwRIBDAENQRCBCAANwQwBDcEPgRABCAANAQ+BCAAPgRBBEIEQAQ+BDIEOgQwBC4AAVcdBDUEIAA+BEEEQgQwBDsEPgRBBEwEIAA8BDUEQQRC"+
        "BDAEIAA0BDsETwQgAD8EQAQ+BEUEPgQ0BDAEIABGBDUEPQRCBEAEMAQgAEQEQAQ1BDcESwQuAAGAgyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAAyBDgEQgQ6BD4E"+
        "MgQuACAAIwQyBDUEOwQ4BEcETARCBDUEIABIBDAEMwQgADgEOwQ4BCAAMgRLBDEENQRABDgEQgQ1BCAAPAQ1BD0ETARIBEMETgQgAD4EMQQ7BDAEQQRCBEwELgABPR0E"+
        "NQQgAD0EMAQ5BDQENQQ9BD4EIAA0BD4EQQRCBEMEPwQ9BEsERQQgADoEPgQ9BEIEQwRABD4EMgQuAAFpHgQxBD0EMARABEMENgQ1BD0EPgQgAEEEOwQ4BEgEOgQ+BDwE"+
        "IAA8BD0EPgQzBD4EIAA+BEEEQgQwBEIEOgQ+BDIELgAgACMEPAQ1BD0ETARIBDgEQgQ1BCAASAQwBDMEIABYAFkALgABQRIESwQxBDUEQAQ4BEIENQQgADMEQARDBD8E"+
        "PwRDBCAAMwQ1BD4EPAQ1BEIEQAQ4BDgEIABBBCAATQBDAFMALgABLyMEQQRCBDAEPQQ+BDIEQwQgAEIEQAQ1BDEEQwQ1BEIEQQRPBCAATQBDAFMALgABKx0ENQQ6BD4E"+
        "QARABDUEOgRCBD0ESwQ1BCAAPgRBBDgEIABNAEMAUwAuAAGA+xIEIABDAHIAZQBhAHQAZQAgAEcAZQBvAG0AZQB0AHIAeQAgADIESwQxBDUEQAQ4BEIENQQgAG0AaQBs"+
        "AGwAXwBwAGwAYQBuAGEAcgAgAJIhIABNAEkATABMAF8AQgBOAEQAIAA/BD4ENAQgAE0AQwBTAC4AIAAXBDAENAQwBDkEQgQ1BCAAOgQwBEAEPAQwBD0EIAAyBCAAUABh"+
        "AHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA4BCAAMgRLBDEENQRABDgEQgQ1BCAATQRCBEMEIAAzBEAEQwQ/BD8EQwQgADIEIABHAGUAbwBtAGUAdAByAHkALgAB"+
        "KRIESwRABD4ENgQ0BDUEPQQ9BDAETwQgADMEQAQwBD0EOARGBDAELgABgLMdBEMENgQ1BD0EIAA+BDQEOAQ9BCAAPQQwBEAEQwQ2BD0ESwQ5BCAAOgQ+BD0EQgRDBEAE"+
        "LgAgAB4EQQRCBEAEPgQyBDoEOAQgADQEPgQ7BDYEPQRLBCAAOwQ1BDYEMARCBEwEIAAyBD0EQwRCBEAEOAQgADgEIAA9BDUEIABBBD4ENAQ1BEAENgQwBEIETAQgADQE"+
        "QARDBDMEOARFBCAAOgQ+BD0EQgRDBEAEPgQyBC4AAVshBDsEOARIBDoEPgQ8BCAAQQQ7BD4ENgQ9BEsENQQgADMEQAQwBD0EOARGBEsELgAgACMEPwRABD4EQQRCBDgE"+
        "QgQ1BCAAMwQ1BD4EPAQ1BEIEQAQ4BE4ELgABQR0EMAQ7BD4ENgQ1BD0EOAQ1BCAAQARRBDEENQRABCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABRRME"+
        "QAQwBD0EOARGBEsEIAA6BDAEQQQwBE4EQgRBBE8EIAA4BDsEOAQgAD8ENQRABDUEQQQ1BDoEMAROBEIEQQRPBC4AAUEdBDUEPwQ+BDsEPQRLBDUEIAA0BDAEPQQ9BEsE"+
        "NQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AAUMeBEIEOgRABEsEQgQwBE8EIAAzBEAEMAQ9BDgERgQwBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIA"+
        "aQBlAHMALgABgIcUBDsETwQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAMgRLBDEENQRABDgEQgQ1BCAAMAQyBEIEPgQ8BDAEQgQ4BEcENQRBBDoEQwRO"+
        "BCAAPwQ7BD4EQQQ6BD4EQQRCBEwEIAA/BD4EIAAzBDUEPgQ8BDUEQgRABDgEOAQuAAE9HwRDBEEEQgQwBE8EIABBBEIEQAQ+BDoEMAQgAFAAYQByAHQAIABCAG8AdQBu"+
        "AGQAYQByAGkAZQBzAC4AAV0dBDUEIAA9BDAEOQQ0BDUEPQQwBCAAOARBBEUEPgQ0BD0EMARPBCAAMwQ1BD4EPAQ1BEIEQAQ4BE8EIABQAGEAcgB0ACAAQgBvAHUAbgBk"+
        "AGEAcgBpAGUAcwAuAAF9GARBBD8EPgQ7BEwENwRDBDkEQgQ1BCAARgQ1BD8EPgRHBDoEOAQgAD8EPgQ7BD0ESwRFBCAAQARRBDEENQRABCAAOAQ7BDgEIAA6BEAEOAQy"+
        "BEsERQQgADIEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAFrLQQ7BDUEPAQ1BD0EQgRLBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA9"+
        "BDAERQQ+BDQETwRCBEEETwQgAD0EMAQgAEAEMAQ3BD0ESwRFBCAAMgRLBEEEPgRCBDAERQQuAAEtEgRLBEAEPgQ2BDQENQQ9BD0EPgQ1BCAAQAQ1BDEEQAQ+BCAANAQ9"+
        "BDAELgABPR0ENQQ+BDQEPQQ+BDcEPQQwBEcEPQRLBDkEIABBBEIESwQ6BCAAMwRABDAEPQQ4BEYEIAA0BD0EMAQuAAGAiSAEMAQ3BEAESwQyBCAAUABhAHIAdAAgAEIA"+
        "bwB1AG4AZABhAHIAaQBlAHMALgAgAB8EQAQ+BDIENQRABEwEQgQ1BCwAIABHBEIEPgQgADIESwQxBEAEMAQ9BEsEIABGBDUEOwRLBDUEIABABFEEMQRABDAEIAA4BCAA"+
        "OgRABDgEMgRLBDUELgABgIkaBDAENgQ0BDAETwQgAEEEQgRABD4EOgQwBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA0BD4EOwQ2BD0EMAQgADcEMAQ0"+
        "BDAEMgQwBEIETAQgAD4ENAQ4BD0EIAA3BDAEPAQ6BD0EQwRCBEsEOQQgADoEPgQ9BEIEQwRABC4AAU0dBEMENgQ9BDAEIAA6BD4EPQRGBDUEMgQwBE8EIABEBEAENQQ3"+
        "BDAEIABBBCAAPwQ7BD4EQQQ6BDgEPAQgAEIEPgRABEYEPgQ8BC4AAVsiBEAENQQxBEMENQRCBEEETwQgAD8EQAQwBDIEPgRABDUENgRDBEkEMARPBCAARARABDUENwQw"+
        "BCAAQQQgADIEQAQwBEkENQQ9BDgENQQ8BCAAQwBMAFcALgABgLkfBEAEPgQyBDUEQARMBEIENQQgAEQALgAgABIEIABNBEIEPgQ5BCAAMgQ1BEAEQQQ4BDgEIAA9BEME"+
        "NgQ9BDAEIABGBDgEOwQ4BD0ENARABDgERwQ1BEEEOgQwBE8EIABEBEAENQQ3BDAEIABBBCAAPwQ7BD4EQQQ6BDgEPAQgAEIEPgRABEYEPgQ8BCAAMQQ1BDcEIABDBDME"+
        "OwQ+BDIEPgQzBD4EIABABDAENAQ4BEMEQQQwBC4AAWEUBDsEOAQ9BDAEIABABDUENgRDBEkENQQ5BCAARwQwBEEEQgQ4BCAAPAQ1BD0ETARIBDUEIAAzBDsEQwQxBDgE"+
        "PQRLBCAARARABDUENwQ1BEAEPgQyBDAEPQQ4BE8ELgABYyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAA0BDIEOAQ2BDUEPQQ4BDkELgAgAB8EQAQ+BDIENQRABEwE"+
        "QgQ1BCAASAQwBDMEIAA4BCAAMgRABDUENwQwBD0EOAQ1BC4AAUUfBEAEPgQyBDUEQARMBEIENQQgADEENQQ3BD4EPwQwBEEEPQRDBE4EIAAyBEsEQQQ+BEIEQwQgADgE"+
        "IABNAEMAUwAuAAFnIQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgADIEOARCBDoEPgQyBCAAMgRABDUENwQwBD0EOARPBC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAD8E"+
        "MARABDAEPAQ1BEIEQARLBC4AAVcfBEAEPgQyBDUEQARMBEIENQQgADQEOwQ4BD0EQwQgADgEIABDBDMEPgQ7BCAAPQQwBDoEOwQ+BD0EPQQ+BDMEPgQgADIEQAQ1BDcE"+
        "MAQ9BDgETwQuAAETUQBNAF8AUwBQAEkAUgBBAEwAAEMdBDAENwQ9BDAERwRMBEIENQQgAD8EOwQ+BEEEOgRDBE4EIAA6BD4EPQRGBDUEMgRDBE4EIABEBEAENQQ3BEME"+
        "LgABI04AWAAgAD0ENQQgADIESwQ0BDAEOwQgAD8EQwRCBEwELgABAQB3TgBYACAAPQQ1BCAAPwQ+BDQEQgQyBDUEQAQ0BDgEOwQgADQEPgQ/BEMEQQQ6BDgEIAA0BEME"+
        "MwQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA/BDAEQAQwBDwENQRCBEAESwQgAD4EPwQ1BEAEMARGBDgEOAQuAAE/TgBYACAAOAQ3BDwENQQ9BDgEOwQgADoEPgQ7BDgE"+
        "RwQ1BEEEQgQyBD4EIAA0BDIEOAQ2BDUEPQQ4BDkELgABMU4AWAAgADgENwQ8BDUEPQQ4BDsEIABCBDgEPwQgADQEMgQ4BDYENQQ9BDgETwQgAAFvHwRABD4EMgQ1BEAE"+
        "OgQwBCAAOgQ+BD4EQAQ0BDgEPQQwBEIEIAA4BDsEOAQgAD8EPgQ0BDAERwQ4BCAAPwQ+BEEEOwQ1BCAANwQwBD8EOARBBDgEIAA9BDUEIAA/BEAEPgQ5BDQENQQ9BDAE"+
        "LgABNU4AWAAgADgENwQ8BDUEPQQ4BDsEIAA/BDAEQAQwBDwENQRCBEAESwQgADQEQwQzBDgELgABQRcEMAQ/BDgEQQRMBCAAPgQ/BDUEQAQwBEYEOAQ4BCAAPQQ1BCAA"+
        "PwQ+BDQEQgQyBDUEQAQ2BDQENQQ9BDAELgABEx4EPwQ1BEAEMARGBDgETwQgAAFDIAAzBD4EQgQ+BDIEMAQuACAAHwQ1BEAENQRBBEcEUQRCBCAARwQ1BEAENQQ3BCAA"+
        "RwBlAG4AZQByAGEAdABlAC4AAQ8tBEIEMAQ/BCAAFCAgAAEVHwRABD4EMwRABDAEPAQ8BDAEIAABGyAAIAAgALcAIAAgACAAHAQ1BEIEPgQ0BCAAASMgACAAIAC3ACAA"+
        "IAAgABMENQQ+BDwENQRCBEAEOARPBCAAARcYBD0EQQRCBEAEQwQ8BDUEPQRCBCAAAREgACAAIAC3ACAAIAAgANgAARUgADwEPAQgACAAIAC3ACAAIAAgAAETEgRBBEIE"+
        "QAQ1BEcEPQQ+BDUEAREfBD4EPwRDBEIEPQQ+BDUEARUfBD4EIAA6BD4EPQRCBEMEQARDBAErHwRABE8EPAQ+BEMEMwQ+BDsETAQ9BDAETwQgAEEEPwQ4BEAEMAQ7BEwE"+
        "ASEhBD8EOARABDAEOwRMBCAAEARABEUEOAQ8BDUENAQwBAEdIAAgACAAtwAgACAAIAATBEAEMAQ9BDgERgQgAAEhIAAgACAAtwAgACAAIAAjBEcEMARBBEIEOgQ+BDIE"+
        "IAABISAAIAAgALcAIAAgACAAFAQyBDgENgQ1BD0EOAQ5BCAAASdaACAAMgQgAE0AQwBTACAAIAAgALcAIAAgACAAEgQ1BEAERQQgAAENMAAuACMAIwAjACMAAC8gACAA"+
        "IAC3ACAAIAAgABQEPQQ+BCAAQQQgAD8EQAQ4BD8EQwRBBDoEPgQ8BCAAARsgACAAIAC3ACAAIAAgAB4EQgQyBD4ENAQgAAENKAQwBDMEIABaACAAASEgADwEPAQgACAA"+
        "IAC3ACAAIAAgACEEOwQ+BFEEMgQgAAEdIAAgACAAtwAgACAAIAAoBDAEMwQgAFgAWQAgAAEXIAA8BDwEIAAoADcEMAQ0BDAEPQQgAAEDKQAAJR8EQAQ4BD8EQwRBBDoE"+
        "IAA9BDAEIABBBEIENQQ9BDoEQwQgAAEjIAA8BDwEIAAgACAAtwAgACAAIAAdBDAEIAA0BD0EPgQgAAEvIAA8BDwEIAAgACAAtwAgACAAIAAeBDEERQQ+BDQEIABBBEIE"+
        "NQQ9BDoEOAQgAAERMgRLBDoEOwROBEcENQQ9BAEPMgQ6BDsETgRHBFEEPQQBD1IAIAAyBCAAWABZACAAARUQBDQEMAQ/BEIEOAQyBD0ESwQ5BAEbJAQ4BDoEQQQ4BEAE"+
        "PgQyBDAEPQQ9BEsEOQQBPyAAIAAgALcAIAAgACAAJwQwBEEEQgRMBCAAQAQwBDQEOARDBEEEPgQyBCAAQwQ8BDUEPQRMBEgENQQ9BDAEAR8SBDgEPQRCBD4EMgQ+BDUE"+
        "LAAgAEYENQQ9BEIEQAQBIx0EMAQ6BDsEPgQ9BD0EPgQ1BCwAIAA9BDAERwQwBDsEPgQBKRIENQRABEIEOAQ6BDAEOwRMBD0EPgQ1BCwAIAA9BDAERwQwBDsEPgQBGSAA"+
        "WABZACAAMgQgAE0AQwBTACAAIAAgAAEPIAAgACAAtwAgACAAIAABCRAEMgRCBD4EAR8SBEsEMQRABDAEPQQ+BCAAMgRABEMERwQ9BEMETgQBFxQEOwQ4BD0EMAQgAEUE"+
        "PgQ0BDAEIAABGyAEMAQ0BDgEQwRBBCAAMgQ4BD0EQgQwBCAAASMgADwEPAQgACAAIAC3ACAAIAAgAB0EMAQ6BDsEPgQ9BCAAAR+wACAAIAAgALcAIAAgACAAEAQ3BDgE"+
        "PARDBEIEIAABA7AAAQVTACAAACEgAD4EMQQvADwEOAQ9BCAAIAAgALcAIAAgACAARgAgAAEvIAA8BDwELwA8BDgEPQQgACAAIAC3ACAAIAAgAB0EMAQgADIERQQ+BDQE"+
        "NQQgAAEPIAA8BDwELwA8BDgEPQQBYyIEQAQwBDUEOgRCBD4EQAQ4BE8EIAA/BEAEPgQyBDUEQAQ1BD0EMAQuACAAFAQ+BD8EQwRBBDoEOAQgADIEPQRDBEIEQARMBCAA"+
        "OAQgAD0EMARABEMENgRDBCAAPwQ+BCAAAQkgADwEPAQuAAGAxx8EQAQ+BDMEQAQwBDwEPAQ9BD4EMwQ+BCAAQQQ+BEUEQAQwBD0ENQQ9BDgETwQgADQENQRCBDAEOwQ4"+
        "BCAAPQQ1BEIELgAgAB8EPgRBBDsENQQgADgENwQ8BDUEPQQ1BD0EOAQ5BCAAPwRABD4EMgQ1BEAETARCBDUEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAg"+
        "ADgEIAA3BDAEPwRDBEEEQgQ4BEIENQQgAEcAZQBuAGUAcgBhAHQAZQAuAAGA4x8ENQRABDUENAQgADIESwQyBD4ENAQ+BDwEIAAjBB8EIAA/BEAEPgQyBDUEQARMBEIE"+
        "NQQgADIEIABOAFgAIABBBEoEUQQ8BCAAPAQwBEIENQRABDgEMAQ7BDAELAAgAD4EQQRCBDAEQgQ6BDgELAAgAD8ENQRABDUERQQ+BDQESwQgADgEIABBBEIEPgQ7BDoE"+
        "PQQ+BDIENQQ9BDgETwQgAEEEIAA0BDUEQgQwBDsETAROBCwAIAA+BD8EQAQwBDIEOgQ+BDkEIAA4BCAAPgRBBD0EMARBBEIEOgQ+BDkELgABIR4EMQQ9BD4EMgQ4BEIE"+
        "NQQgAEAEMARBBEcEUQRCBC4AARtTAFAASQBSAEEATABfAFAATwBDAEsARQBUAAAdUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVABfAAAVHwQwBEAEMAQ8BDUEQgRABEsE"+
        "IAABByAAtwAgAAFtIQQ9BDgEPAQ4BEIENQQgADEEOwQ+BDoEOARABD4EMgQ6BEMEIAA/BEMEQgQ4BCAAMgQgAE4AWAAsACAARwRCBD4EMQRLBCAAOAQ3BDwENQQ9BDgE"+
        "QgRMBCAAPgQ/BDUEQAQwBEYEOAROBC4AAWEfBEAEPgQyBDUEQARMBEIENQQgAEIEOAQ/BCAAPgQ/BDUEQAQwBEYEOAQ4BCAAOAQgADUEUQQgAEAEPgQ0BDgEQgQ1BDsE"+
        "TARBBDoEOAQ1BCAAMwRABEMEPwQ/BEsELgABEUcAZQBuAGUAcgBhAHQAZQAANU4AWAAgAD0ENQQgAD8EPgQ0BEIEMgQ1BEAENAQ4BDsEIAA/BDUEQAQ1BEEERwRRBEIE"+
        "LgABHycEQgQ1BD0EOAQ1BCAANAQyBDgENgQ1BD0EOAQ5BAElHwRABD4EMgQ1BEAEOgQwBCAANwQwBDIENQRABEgENQQ9BDAEAVceBEIEOgQwBEIEIAA9BDUEIAA/BD4E"+
        "NARCBDIENQRABDYENARRBD0ELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAANAQ1BEAENQQyBD4EIABDAEEATQAuAAEnGAQ3BDwENQQ9BDUEPQQ4BE8EIAA+BEIEPAQ1BD0E"+
        "NQQ9BEsELgABQx8EQAQ+BDIENQRABEwEQgQ1BCAAQAQ1BDcEQwQ7BEwEQgQwBEIEIAA+BEIEPAQ1BD0ESwQgADIEIABDAEEATQAuAAEhHwRABD4EMgQ1BEAEOgQwBCAA"+
        "QwRBBDsEPgQyBDgEOQQBG1EATQBfAFMAUABfAFYARQBSAFMASQBPAE4AAA1RAE0AXwBTAFAAXwAAJx8EQAQ+BDIENQRABEwEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABCAA"+
        "AQMuAAAPVgBFAFIAUwBJAE8ATgAAdx4EQgQ6BEAEPgQ5BEIENQQgAFUAcwBlAHIAIABQAGEAcgBhAG0AZQB0AGUAcgBzACAAOAQgADcEMAQ0BDAEOQRCBDUEIAA/BDAE"+
        "QAQwBDwENQRCBEAESwQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQALgABCU0ATwBEAEUAAAtFAE4AVABSAFkAAAtDAEwASQBNAEIAAAtGAEkAWABFAEQAAA1GAEkA"+
        "TgBJAFMASAAAB1AAQwBUAAAJUwBUAEUAUAAAC0QARQBQAFQASAAABUQAWgAADUIATwBUAFQATwBNAAAJUwBJAEQARQAACUYARQBFAEQAAA1QAEwAVQBOAEcARQAAB1IA"+
        "UABNAAAJUwBBAEYARQAAC0IATABFAE4ARAAAC0EATgBHAEwARQAAA1IAAAdSAFUATgAABUEAWgAADU0AQQBOAFUAQQBMAAADWAAAA1kAABVPAFYARQBSAFIASQBEAEUA"+
        "XwBaAAALRgBMAE8ATwBSAAAFDQAKAAADCgAADRQEPQQ+BCAAWgAgAAEfIAAgACAAtwAgACAAIAASBEUEPgQ0BCAAWABZACAAARUTBDUEPgQ8BDUEQgRABDgETwQgAAEV"+
        "PQQ1BCAAMgRLBDEEQAQwBD0EMAQBGyAAIAAgALcAIAAgACAAJARABDUENwQwBCAAARETBDsEQwQxBDgEPQQwBCAAARsgACAAIAC3ACAAIAAgACgEMAQzBCAAWgAgAAEV"+
        "IAAgACAAtwAgACAAIABYAFkAIAABByAAPAQ8BAEHJQAgAEQAABMgACAAIAC3ACAAIAAgAFIAIAABERIEOAQ9BEIEPgQyBD4ENQQBEx0EMAQ6BDsEPgQ9BD0EPgQ1BAEZ"+
        "EgQ1BEAEQgQ4BDoEMAQ7BEwEPQQ+BDUEAR8gACAAIAC3ACAAIAAgAFIAIAAyBDgEPQRCBDAEIAABGSAAIAAgALcAIAAgACAAIwQzBD4EOwQgAAEbIAAgACAAtwAgACAA"+
        "IAAUBDsEOAQ9BDAEIAABHSAAIAAgALcAIAAgACAAEAQ3BDgEPARDBEIEIAABHTAALgAjACMAIwAjACMAIwAjACMAIwAjACMAIwAAMx0EMAQ3BD0EMARHBEwEQgQ1BCAA"+
        "OgQ+BD0ERgQ1BDIEQwROBCAARARABDUENwRDBC4AARdNAEkATABMAF8ATQBFAFQASABPAEQAAAlNAEkATABMAAAJTgBPAE4ARQAAMSEEPgQ3BDQEMAQ5BEIENQQgADME"+
        "QARDBD8EPwRDBCAAUABSAE8ARwBSAEEATQAuAAE5IQQ+BDcENAQwBDkEQgQ1BCAAPAQ1BEIEPgQ0BCAARARABDUENwQ1BEAEPgQyBDAEPQQ4BE8ELgABPSEEPgQ3BDQE"+
        "MAQ5BEIENQQgADoEPgQ9BEYENQQyBEMETgQgAEQEQAQ1BDcEQwQgADIEIABDAEEATQAuAAFDHQQ1BCAAQwQ0BDAEOwQ+BEEETAQgAEEEPgQ3BDQEMARCBEwEIABNBDsE"+
        "NQQ8BDUEPQRCBEsEIAA+BDoEPQQwBC4AAQlFAEQASQBUAAArHgRIBDgEMQQ6BDAEIABNBDsENQQ8BDUEPQRCBDAEIAA+BDoEPQQwBCAAAQ1TAFQAQQBUAEkAQwAADUIA"+
        "VQBUAFQATwBOAAARQwBPAE0AQgBPAEIATwBYAAAtEgRLBDEENQRABDgEQgQ1BCAAMwRABEMEPwQ/BEMEIABBBCAATQBDAFMAJiABA9gAAQcgACAAIAAAOx0ENQQgAD4E"+
        "PwRABDUENAQ1BDsEUQQ9BCAAQAQwBDEEPgRHBDgEOQQgADwEPgQ9BDgEQgQ+BEAELgABEVMAZQBnAG8AZQAgAFUASQAAHRoEPgQ/BDgEQAQ+BDIEMARCBEwEIAAyBEEE"+
        "UQQBDxcEMAQ6BEAESwRCBEwEAS0TBDUEPgQ8BDUEQgRABDgETwQgADgEIAA4BD0EQQRCBEAEQwQ8BDUEPQRCBAEVFAQ9BD4EIABaACwAIABNAEMAUwABHRIENQRABEUE"+
        "IAA/BD4EIABCBD4ERwQ6BDUEJiABEx8EQAQ+BDMEQAQwBDwEPAQwBAELHAQ1BEIEPgQ0BAE1UABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAC3ACAATQBJAEwA"+
        "TABfAEIATgBEAAELJARABDUENwQwBAEVIgRABDAENQQ6BEIEPgRABDgETwQBCyQEPgRABDwEMAQBHRoEQARDBDMEIAC3ACAAEARABEUEOAQ8BDUENAQBLxoEMgQwBDQE"+
        "QAQwBEIEIAAvACAAPwRABE8EPAQ+BEMEMwQ+BDsETAQ9BDgEOgQBLx8EPgQgADoEPgQ9BEIEQwRABEMEIABBBCAAPgRBBEIEQAQ+BDIEOgQwBDwEOAQBGSQEQAQ1BDcE"+
        "NQRABD4EMgQwBD0EOAQ1BAENKAQwBDMEIABYAFkAAQUyADUAAA8VBDQEOAQ9BDgERgRLBAEFPAQ8BAEXEwQ7BEMEMQQ4BD0EMAQsACAAPAQ8BAETKAQwBDMEIABaACwA"+
        "IAA8BDwEAQMxAAAVUgAgADIEIABYAFkALAAgADwEPAQBAzMAABUhBDoEQARDBDMEOwQ1BD0EOARPBAEVEAQ0BDAEPwRCBDgEMgQ9BEsENQQBGyQEOAQ6BEEEOARABD4E"+
        "MgQwBD0EPQRLBDUEAScXBDAENwQ+BEAEIAA9BDAENAQgAEIENQQ7BD4EPAQsACAAPAQ8BAEFMQAwAAAVIQRCBDUEPQQ6BDAELAAgADwEPAQBAzAAAA8UBD0EPgQsACAA"+
        "PAQ8BAEpHgQxBEUEPgQ0BCAAQQRCBDUEPQQ6BDgEIAAyBCAAOgQ+BD0ERgQ1BAEjEgRABDUENwQwBD0EOAQ1BCAAOAQgAEAENQQ2BDgEPARLBAEZIgQ4BD8EIAAyBEAE"+
        "NQQ3BDAEPQQ4BE8EASUdBDAEOgQ7BD4EPQQ9BD4ENQQgALcAIAA3BDgEMwQ3BDAEMwQBFyIEPgRHBDoEMAQgADIEIABOAFgAJiABF1IAIAAyBDgEPQRCBDAELAAgADwE"+
        "PAQBAzIAABMdBDAEOgQ7BD4EPQQsACAAsAABExQEOwQ4BD0EMAQsACAAPAQ8BAEDNgAAExAENwQ4BDwEQwRCBCwAIACwAAETUwAsACAAPgQxBC8APAQ4BD0EARNGACwA"+
        "IAA8BDwELwA8BDgEPQQBH0YAIAAyBEUEPgQ0BDAELAAgADwEPAQvADwEOAQ9BAEfIgRABDAENQQ6BEIEPgRABDgETwQgADIEIABYAFkAAXUhBDgEPQQ4BDkEIAAUICAA"+
        "PwRDBEIETAQgAEYENQQ9BEIEQAQwBCAAIAAgACAAIAAgALcAIAAgACAAIAAgACAAHgRABDAEPQQ2BDUEMgRLBDkEIAAUICAAMgRFBD4ENAQgADgEIAA+BEEEQgQwBEIE"+
        "PgQ6BAENHgRCBEcEUQRCBCYgARUgBDAEQQRBBEcEOARCBDAEQgRMBAEhIQQ+BDcENAQwBEIETAQgAD4EPwQ1BEAEMARGBDgETgQBFx8ENQRABDUEQQRHBDgEQgQwBEIE"+
        "TAQBEyEEPgRFBEAEMAQ9BDgEQgRMBAENHgRCBDwENQQ9BDAEAR8dBDAERwQwBDsEPgQgADIEQAQ1BDcEMAQ9BDgETwQBFyYENQQ9BEIEQAQgADIEOAQ9BEIEMAQBGzAE"+
        "MgRCBD4EPAQwBEIEOARHBDUEQQQ6BDgEARdYAFkAIAAyBCAATQBDAFMAIAAgACAAAT9QAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgACAAIAC3ACAAIAAgABoE"+
        "PgQ9BEIEQwRABD4EMgQgAAEhIAAgACAAtwAgACAAIABaACAAMwRABDAEPQQ4BEYEIAABgOMfBEMEQQRCBD4ENQQgAD8EPgQ7BDUEIACrABQEPQQ+BCAAWgC7ACAAMQQ1"+
        "BEAEUQRCBCAAMgRLBEEEPgRCBEMEIAA6BD4EPQRCBEMEQAQwBC4AIAAUBDsETwQgADIENQRABEUEPQQ4BEUEIAA6BEAEPgQ8BD4EOgQgAEMEOgQwBDYEOARCBDUEIABa"+
        "ACAANAQ9BDAEIAAyBCAATQBDAFMALgAgABAENwQ4BDwEQwRCBCAAPgRCBEEERwQ4BEIESwQyBDAENQRCBEEETwQgAD4EQgQgACsAWAAgAE0AQwBTAC4AAYEbFAQ7BE8E"+
        "IAA/BDsEPgRBBDoEPgQzBD4EIAA0BD0EMAQgADgEIAAyBDUEQARCBDgEOgQwBDsETAQ9BEsERQQgAEEEQgQ1BD0EPgQ6BC4AIAASBEEENQQgADIEPQRDBEIEQAQ1BD0E"+
        "PQQ4BDUEIAAzBEAEMAQ9BDgERgRLBCAAOARBBDoEOwROBEcEMAROBEIEQQRPBC4AIAAfBDUEQAQ1BDQEIAAyBEsEMgQ+BDQEPgQ8BCAAIwQfBCAAPwRABD4EMgQ1BEAE"+
        "TARCBDUEIAA3BDAEMwQ+BEIEPgQyBDoEQwQsACAAOAQ9BEEEQgRABEMEPAQ1BD0EQgQgADgEIAA+BEEEPQQwBEEEQgQ6BEMEIAAyBCAATgBYAC4AASEXBDAEPwQ+BDsE"+
        "PQQ4BEIENQQgAD8EPgQ7BDUEIACrAAEFuwAuAAFRIQQ9BDAERwQwBDsEMAQgADIESwQxBDUEQAQ4BEIENQQgADMEQARDBD8EPwRDBCAAMwQ1BD4EPAQ1BEIEQAQ4BDgE"+
        "IABBBCAATQBDAFMALgABCxQEPQQ+BCAAWgABIR8EQAQ+BDIENQRABEwEQgQ1BCAAWgAgADQEPQQwBC4AAQ8TBDsEQwQxBDgEPQQwBAELKAQwBDMEIABaAAELFwQwBDcE"+
        "PgRABAEXUgAgAD8ENQRABDUERQQ+BDQEPgQyBAENIQRCBDUEPQQ6BDAEAQcUBD0EPgQBD1IAIAAyBDgEPQRCBDAEAQ0dBDAEOgQ7BD4EPQQBCxQEOwQ4BD0EMAQBDRAE"+
        "NwQ4BDwEQwRCBAEPHgQxBD4EQAQ+BEIESwQBDR8EPgQ0BDAERwQwBAEZHwQ+BDQEMARHBDAEIAAyBEUEPgQ0BDAEASUgBDAEQQRHBFEEQgQgAEIEQAQwBDUEOgRCBD4E"+
        "QAQ4BDgEJiABLR8EPgQgADoEPgQ9BEIEQwRABEMEIAC3ACAAQwRHBDAEQQRCBDoEPgQyBCAAARsgACAAIAC3ACAAIAAgACEEOwQ+BFEEMgQgAAEVEgRFBD4ENAQgAFgA"+
        "WQAgACAAIAABGyAAIAAgALcAIAAgACAAFAQ9BD4EIABaACAAAQ8oBDAEMwQgAFgAWQAgAAEZIAA8BDwEIAAgACAAIAC3ACAAIAAgACAAARMgADQEMgQ4BDYENQQ9BDgE"+
        "OQQBex4EQQQ1BDIEPgQ5BCAAMgRFBD4ENAQgAEIEQAQ1BDEEQwQ1BEIEIAA/BD4ENARFBD4ENARPBEkENQQ5BCAARARABDUENwRLBCAAOAQ7BDgEIAAzBD4EQgQ+BDIE"+
        "PgQzBD4EIAA+BEIEMgQ1BEAEQQRCBDgETwQuACAAATUnBDAEQQRCBEwEIABABDAENAQ4BEMEQQQ+BDIEIABDBDwENQQ9BEwESAQ1BD0EMAQuACAAAT0oBDAEMwQgAD4E"+
        "MwRABDAEPQQ4BEcENQQ9BCAANAQ7BE8EIAA/BDUEQAQ1BDoEQARLBEIEOARPBC4AIAABPxIEPgQ3BDwEPgQ2BDUEPQQgAD4EQQRCBDAEQgQ+BDoEIAAyBDQEPgQ7BEwE"+
        "IABBBEIENQQ9BDoEOAQuACAAAVUhBD4ERQRABDAEPQQ4BEIENQQgAD8EMARABDAEPAQ1BEIEQARLBCAAOAQgADIESwQ/BD4EOwQ9BDgEQgQ1BCAARwBlAG4AZQByAGEA"+
        "dABlAC4AIAABcR8EQAQ+BDIENQRABEwEQgQ1BCAAMgQgAE4AWAAgAEEESgRRBDwEIAA8BDAEQgQ1BEAEOAQwBDsEMAQgADgEIAA+BEIEQQRDBEIEQQRCBDIEOAQ1BCAA"+
        "QQRCBD4EOwQ6BD0EPgQyBDUEPQQ4BDkELgABQx0ENQQgAEMENAQwBDsEPgRBBEwEIAA+BEIEPgQxBEAEMAQ3BDgEQgRMBCAAQgRABDAENQQ6BEIEPgRABDgETgQuAAFJ"+
        "HwRABD4EMgQ1BEAETARCBDUEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADIEIABNAEkATABMAF8AQgBOAEQAAR0gABQgIAAUBDgEMAQzBD0EPgRBBEIE"+
        "OAQ6BDAEATUfBEAEPgQyBDUEQARMBEIENQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AATkfBEAEPgQyBDUEQAQ6BDAEIAA/BDAEQAQwBDwENQRCBEAE"+
        "PgQyBCAAOAQgAEAEMARBBEcEUQRCBAE/HgQ6BD0EPgQgAFcAaQBuAGQAbwB3AHMAIAA9BDUEIAA+BEIEOgRABEsEOwQ+BEEETAQuACAAGgQ+BDQEIAABPx0ENQQgAEME"+
        "NAQwBDsEPgRBBEwEIAA/BD4EOgQwBDcEMARCBEwEIAA/BEMEQgRMBCAAMgQgAE4AWAAuACAAAS8jBDoEMAQ2BDgEQgQ1BCAAPQQwBEcEMAQ7BD4EIAAyBEAENQQ3BDAE"+
        "PQQ4BE8EAUEjBDoEMAQ2BDgEQgQ1BCAARgQ1BD0EQgRABCAAMgQ4BD0EQgQ+BDIEPgQzBD4EIAAyBEAENQQ3BDAEPQQ4BE8EAVMjBDoEMAQ2BDgEQgQ1BCAAQgQ+BEcE"+
        "OgRDBCAAPQQwBCAAMgQ1BEAERQQ9BDUEPAQgAEMEQAQ+BDIEPQQ1BCAANwQwBDMEPgRCBD4EMgQ6BDgEAVMSBDUEQARFBCAANAQ+BDsENgQ1BD0EIAA9BDAERQQ+BDQE"+
        "OARCBEwEQQRPBCAAMgRLBEgENQQgADQEPQQwBCAAPwQ+BCAAWgAgAE0AQwBTAC4AAREwAC4AIwAjACMAIwAjACMAABcSBEsEMQQ+BEAEIAAyBEUEPgQ0BDAEARcSBEsE"+
        "MQQ+BEAEIAAyBDUEQARFBDAEARkgABQgIAAgBDUENwRDBDsETARCBDAEQgQBEyAAFCAgAB4ESAQ4BDEEOgQwBAEPGgQ+BDQEIABOAFgAIAABLRIESwQxBD4EQAQgADIE"+
        "IABOAFgAIAA3BDAEPQRPBEIELgAgABoEPgQ0BCAAAV1OAFgAIAA9BDUEIAA/BD4ENARCBDIENQRABDQEOAQ7BCAAQQQ9BE8EQgQ4BDUEIAAxBDsEPgQ6BDgEQAQ+BDIE"+
        "OgQ4BCAAOAQ9BEIENQRABEQENQQ5BEEEMAQuAAEHIAAUICAAAREgABQgIAAiBD4ERwQ6BDAEAWUeBEIEOgRABD4EOQRCBDUEIAA8BDgEOwQ7BDgEPAQ1BEIEQAQ+BDIE"+
        "QwROBCAAQwBBAE0ALQA0BDUEQgQwBDsETAQgADIEIABNAGEAbgB1AGYAYQBjAHQAdQByAGkAbgBnAC4AAVMdBEMENgQ9BDAEIAA+BD8ENQRABDAERgQ4BE8EIABRAE0A"+
        "XwBTAFAASQBSAEEATAAgAJIhIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUAC4AAU0UBDsETwQgAD8EMARABDAEPAQ1BEIEQAQ+BDIEIAA+BEIEOgRABD4EOQRCBDUE"+
        "IAA+BD8ENQRABDAERgQ4BE4EIAAyBCAATgBYAC4AAYCzUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuACAAHwRABD4EMgQ1BEAETARCBDUEIABBBEIEMARCBEMEQQQg"+
        "AD4EPwQ1BEAEMARGBDgEOAQuACAAHwRABDgEIABSAGUAZwBlAG4AIABBBEIEMARABEsEOQQgAD8EQwRCBEwEIAA9BDUEPwRABDgEMwQ+BDQENQQ9BCAANAQ7BE8EIAAy"+
        "BEsEMgQ+BDQEMAQgACMEHwQuAAFPIQQ/BDgEQAQwBDsETAQ9BDAETwQgAD4EMQRABDAEMQQ+BEIEOgQwBCAAOgQwBEAEPAQwBD0EMAQgABQgIABWADEALgAwADMAIAAU"+
        "ICAAATlZAG4AawBnAFEARgBSAHYAYgBuAGwAZgBSAG0AOQA0AGUASABnAGcASwBGAFIASABLAFEAPQA9AAAAAKJszl0bnGpOkgd+CJfFcZcACLd6XFYZNOCJAgYNBSAC"+
        "AQ0NCAACEQgRCBEIBwACEQgRCA0DIAANBCAAEQgFIAENEQgFAAERCA0DIAAOAygADQIGCAIGAgcGFRERAREIAyAACAMgAAEDKAAIAwYRCAcgAgERCBEIBiACAhEQDQQG"+
        "HREQAwYSFAUgAQERCAkgAQEVEhUBERAIIAMBHREQCAgGIAINEQgNBSABAhEIByADAhEQDQ0IIAMCEQgRCA0LBhUSFQEVEhUBEQgNIAEBFRIVARUSFQERCAkgAQEVEhUB"+
        "EQgJAAENFRIVAREICCADAREIEQgIDCADAREIDRUSGQERCAMGHQ0DBh0IByADARIUDQ0FIAERCAgJIAMRCBEIDREIBiACCBEIDQ0gAxUSFQERCBEIEQgNDAADARUSHQII"+
        "EiQICAYgAhEICA0OIAIVEhUBFRIVAREIDQIMIAMVEhUBEQgSFA0NBCABAQgIGC1EVPshGUADBhIYAwYSDAcGFRIVAREcAwYSIAcgAgESGBIMByACAhEIERwJIAEVEhUB"+
        "ERANBiACEQgNDQ4gARUSFQERCBUSFQERCAogAgEVEhUBEQgCDQADCBUSFQERCBEIEA0PAAIVEhUBEQgVEhUBEQgIFSADFRIVAREIFRIVAREIFRIVAREIDQQoABEIAwYS"+
        "IQMGEiUOAAMVEhUBEiwSKREtEjECBg6A+hIEIABDAHIAZQBhAHQAZQAgAEcAZQBvAG0AZQB0AHIAeQAgADIESwQxBDUEQAQ4BEIENQQgAG0AaQBsAGwAXwBwAGwAYQBu"+
        "AGEAcgAgAJIhIABNAEkATABMAF8AQgBOAEQAIAA/BD4ENAQgAE0AQwBTAC4AIAAXBDAENAQwBDkEQgQ1BCAAOgQwBEAEPAQwBD0EIAAyBCAAUABhAHIAdAAgAEIAbwB1"+
        "AG4AZABhAHIAaQBlAHMAIAA4BCAAMgRLBDEENQRABDgEQgQ1BCAATQRCBEMEIAAzBEAEQwQ/BD8EQwQgADIEIABHAGUAbwBtAGUAdAByAHkALgADBhE1AwYROQcAAg0R"+
        "ORE5CAACETkRORE5BiABETkRNQYgAREIETUFIAENETUHIAIRNREIDQgAAhIlEj0SIQgAAhIwEj0SIQQgABIwBQABAhIhDQABARUSFQEVEhUBEQgGIAESGBIhAwYRHAMG"+
        "EUEKIAUBERwNDRFBAgj8qfHSTWJQPwMGEj0DBhJFAwYSMAMGEigHBhUSFQESNAYAAg0SRQgFAAECEkUHAAIBEkUSDAkgBAERCA0NEUEGBhUREQENBQABAhIxCAACEjgS"+
        "PRIxBgABHQ0RNQQgAQEYBSABARIxBCABDgIHIAISMRIxAgxRAE0AXwBTAFAAXwAGAAINEjEOBwADCBIxDggIAAISPBIxEkUUdQBzAGUAcgAzADIALgBkAGwAbAASZwBk"+
        "AGkAMwAyAC4AZABsAGwAAgYJBIAAyIACBhgJAAUYGBgYEkQYBQACAhgYDwAMGAkODgkICAgIGBgYGAUAAgIYDgcAAwgYEkkIBwAEGBgJGBgHAAQYGAkYDgUAAgIYAgYA"+
        "AwIYGAIEAAECGAUAAhgYCQcAAgIYEBFUCQAEAhARTAkCCQoABwIYGAgICAgJCAADCBgQEUwYCgAFCBgOCBARTAkEAAEYGAUAAggYGAUAAggYCBEADhgICAgICAkJCQkJ"+
        "CQkJDgQAARgIBgADGAgICAUAAhgYGAoABAIYHRFIHQgICAADAhgdEUgIBAABGA4GAAMICAgIAwYSMQcGFRERARE1AwYSOAcGFRIdAggYBwYVEh0CCA4HBhUSHQIICAwG"+
        "FRIdAggVEhUBEiEGBhUSFQEYAwYSTQUgAgEODgYAAwEYDg4GIAIBDhJNCiAEARI9EjESIQIEAAEODQYgAgEIES0IIAMBCBEtEjEFIAESIQgEIAEYGAQgAQgIBiADGAgJ"+
        "CAUgAgEIDgQgAQ4IDCAJAQgODggICAgJAgcgBAEICAgOBiADAQgIDgggBQEICAgIDgkgBgEICAgIDg4KIAYBCAgICA4dDgUAAgIYCAQgAQECBSACAQ4CBSACDQgOCSAE"+
        "ARgdEUgICAUgAQERUAUgAgEICAcgBBgYCRgYBCABCBgFIAIBHBgLIAYSURgJGBgSVRwFIAEYElEHIAQBCAgICAMGEUwKVgAxAC4AMAAzAAcABAgYDg4JBQACAQ4CBQAB"+
        "DhJNBQABARJZCQABFRERARE1DgQAABI9BAABCA4DAAABBAEAAAAFIAEBEXEEAAENDQQgAQEOAwcBDQQgAQ4OBgADDg4ODgQAAQINCAcEDR0NHQ0ICQcEEQgNEQgRCAUA"+
        "Ag0NDQYVEhUBERAFIAAdEwAHIAIIERAREAQgAQgNBAcCDQ0HFRKAhQEREAcVEoCJAREQEAABFRKAiQETABUSgIUBEwAQEAEEAR0eAAgIFRKAkQEeAAQKAREQBgcDCAgS"+
        "XAUHAwgNDQYHAwIIERADBwEIChUSFQEVEhUBEQgJIAAVEYCZARMACxURgJkBFRIVAREIBCAAEwAGFRIVAREIBSABEwAIBxURgJkBEQgFIAEBEwADIAACTwcZFRIVAREQ"+
        "DRUSFQERCBEIEQgNFRIVAREIDQ0RCA0NEQgIFRGAmQEVEhUBEQgVEYCZAREIEQgRCBURgJkBEQgRCA0NFRGAmQERCBEIEQgPBwYNDQ0NEQgVEYCZAREICAcEDQ0RCBEI"+
        "DgcEDREIEQgVEYCZAREIBhUSGQERCAsHBxEIEQgNDQgIDQcHBA0NCBEICwcGDREICBEIDREICwcICAgNCAgIDREICAADARKAjQgIHwcQCAgICB0ICAgIFRIVAREICBUS"+
        "FQERCAgIHQgdCAgHFRIdAggSJAggAgITABATAQcgAgETABMBBgcCEiQSJAQHAggIBhUSgKUBCAsgABUSgKkCEwATAQgVEoCpAggSJAsgABURgK0CEwATAQgVEYCtAggS"+
        "JAUgAQITAAYgARMBEwAFAAIICAhEBxoVEh0CCBIkHQgICAICAgIIFRKApQEIFRIVARUSFQERCAgVEhUBEQgICBEIEiQIDQgRCBEIEQgVEYCtAggSJBEIEQgJBwIVEhUB"+
        "EQgIBhUSFQERHAYVEREBEQgOBwQRCBEIEQgVEREBEQgEBwERCAoHAhUSFQERCBEIBAcBEmAHBhUSFQEREA0HBAgVEhkBEQgSZBEcAwYSaAYAAw4cHBwJBwQIERwSbBJo"+
        "DAcKDQ0NDQ0ICA0NDQUVEhUBDQUAAQ4dHDAHHQ0NDQ0NCBUSFQERCBUSFQENDQgNDQ0NDQ0ICBEIEQgRCA0NDREIEQgRCBEIHRwFFRIVAQgbBw0dAhUSFQEICAgNCBEQ"+
        "CA0VEhUBEQgIAhEIHAcPFRIVAREICBEIEQgRCA0NDQ0NCAIRCBEIEQgHBwQICA0RCBAHBx0NCBUSFQERCAgIDREIBiACAQgTAEYHKAgVEhUBEQgVEhUBEQgVEhUBEQgI"+
        "CA0dDR0NHQUICAIIDQ0FHQ0ICBUSFQEICAUICAgICAgIDQ0ICBEIEQgNEQgRCBEIGQcNFRIVAREcCBEIEQgRCA0NCA0NAhEIERwOFRIVARUSFQEVEhUBEQhlByINDQgV"+
        "EhUBFRIVARUSFQERCAgVEhUBFRIVAREICBUSFQEVEhUBEQgNCAgIDQgVEhUBEQgIAggIDQgVEhUBEQgNCBUSFQERCBUSFQERCBIUFRIVAREIDREIAggVEYCZAREIERAG"+
        "FRIVARIsCBUSgKUBEYC5BiABEiERLQUgABGAuQYgAB0SgMEjBwsVEhUBEiwVEoClARGAuRIhCBIsEoDBEiESLBIsHRKAwQgGIAMBDQ0NBCAAEikHFRGAmQESLA0HAxIs"+
        "EiUVEYCZARIsBSAAEoDFCCABEoDJEoDBBSAAEoDRBCAAETUJIAIBEBE5EBE5DgcFEiUSgMkSMBKA0RIwAyAAHAUAABKA4QUgABKA5Q4gBAERgLkRgOkQCBAdGAYHAwgd"+
        "GAIPAAIIFRIVAREIFRIVAREIDAYVEoCFARUSFQERCAsVEoCFARUSFQERCAogAQEVEoCFARMABhUSFQESFC4HDBUSFQESFBUSFQEREAgVEhUBEQgIFRIVAREQCAgREAgR"+
        "EBURgJkBFRIVAREICCACARgQEYD1BAYRgPkJIAMBGBAIEB0YCCACARgQEYC5CAABEoC9EYC5BSAAEoEJBSAAEoENDiAGARGAuQ0NDRAIEB0NCSAAFRGBEQETAAgVEYER"+
        "ARGAuQggAgERgLkdDXkHKhKA4RUSFQEVEhUBEQgVEoClARGAuQgdGBgRgPUIHRgVEhUBFRIVAREIGBGAuRKAvRKBAQgdDRUSFQERCAgRNREIFRIVAREIEQgIAggVEhUB"+
        "EQgCAhUSFQERCAgRgLkdDQgdGAgdGAgRCBEIEQgRCBURgREBEYC5BSAAEoEVCSADARGAuQgQDQsgAgEQEYEZEBGBHQgHAhGBGRGBHQkgAwERgLkIEAgGFRIVARI0GgcT"+
        "EgwNDQ0ICA0RCBEIDQ0NCBEICAgRCAgICCADAg4RgSkIBSACCA4IBRUREQENDAcFEjgSPBIMEhgSOAQHAR0NBSAAEoEtBiACARgQGAUgABKBMQUgABKBNQQGEYE9BAYR"+
        "gUEJIAMBGBARgTkOBxURgJkBEjQEBhGBSQQGEYFNCCACARgQEYFFBAYRgVUEBhGBWQggAgEYEBGBUQggAgEYEBGBXT0HGBKA4RgYHQ0dDQ0NEYE5EjQdDRGBSRGBTRGB"+
        "RRGBRR0NDRGBURGBURGBXRGBXRGBOR0NFRGAmQESNBEICSADARGAuQgdDQUgABKBYQUgABKBZQ0gAwISgWUQEUEQEYFtCCABEoFxEoFlCCABEoF1EoFlCCABEoF5EoFl"+
        "CSACARANEBGBfQUgABGBgQYgAQESgWEwBxIdDRKBYRKBZQgSNBKBZRFBEYFtEoFxETUNEYF9EoF1FRGAmQESNB0cEQgRCBEIBSABEkkOBQACDg4OBQACAg4OBQABDh0O"+
        "BQACDhwcHgcPEkkSDB0OHRwdHB0ODQ0dHB0cHRwdHB0OHRwdHAUAABKBhQUgABKBiQQgABI9BQAAEoGNBhUSgKUBDgogAQEVEoGRARMABSAAEoGVBSAAEoGdCSACEYGh"+
        "EYGlDhIgCBIxEiESIRIhEiEODhGBqQ4GIAECEoDBCCADARGAuQgICCADARGAuQgNByACARGBoQ4HIAEBHRKAwQUgABGBsQcgAgEOHRJNMQcSEoGFEikSgOESDBUSgKUB"+
        "DhIxCBGBoRIxEjwSTRJNEjESgZ0SgJ0dDR0SgMEdEk0FIAINDggIBwMSPBIMEgwFIAIBDggFIAIBDg0JIAQBDggIEYG9CSAEAQ4IDRGBvQcVEoHBAg4IBxUSgcECDg0U"+
        "BwQSDBUSgcECDggVEoHBAg4NEnAGFRIdAggYBhUSHQIIDgYVEh0CCAgLFRIdAggVEhUBEiEFFRIVARgDAAAOBwAEDg4ODg4FIAIODg4GFRERARE1CgcEHQ4dDhEIHQ4L"+
        "BwUSPBIMHQ0IHQ0FAAASgc0HIAIODhKB0QYVEhUBEiEKBwISIRUSFQESIQgGFRKB1QESIQcgAgIOEYHZBxUSgdUBEiEKIAEIFRKB1QETABQHBhUSFQESLBUSFQESIQgS"+
        "IQgdDgQHARJJAwcBGAcVEYCZARIhEQcHEiEODhURgJkBEiENHQ4ICAABEoHdEYHhBgABCBKB3RYHDRFUCAgYEUwICAgdDh0OHQ4dDh0OBgcDCA4dHAQHARIwBSACDgMD"+
        "DAAEAg4RgekSgdEQDR8HDRUREQENEjASRQgSDBIoEjgODhIMEjgVEREBDR0cBAcCGBgKBhUSge0CEQgRSAYgARFIEQgDBhJ0BwYVEhUBEUgJFRKB7QIRCBFIBhUSFQER"+
        "SHsHIBgYFRIVARFIFRIVAQgVEhUBEQgRCBgYFRERAREIEigSDAgdEUgdEUgIFRIZAREIEngVEhUBEQgVEhUBEUgRCBFICBJ0FRGAmQEVEhUBEQgVEYCZAREIFRERAREI"+
        "ERwdEUgVEYCZARUSFQERCBURgJkBEQgdEUgdEUgEAAEIGAMgAAoHAAIcGBKB3QcHAxJNEk0YCAAEAR0FCBgIBgADARgICAYAAwEYCAYDAAAIBAABARwEAAEBGAYVEYCZ"+
        "ARgPBwcYEkQKGAgYFRGAmQEYBSAAEoH1AyAAGAUgABKB+QUgABKB/QYgAQESgMEUBwkIEjESTQ4STRUREQERNQ0NEk0FIAASggEHBwMOEoIBGAUHARKA7QYHAhKB9QgD"+
        "BhJ8BAYRggUEBhGAuRAgBQEOEBGCBRARgLkdDRAIGQcGEoGFEYGhEoCAEnwVEREBETUVEREBETUFIAARgg0HBwISgYUSPQggAgEYEBGCEQUgABKAwREHBxI9EoDhGBGC"+
        "ERKBIRJNCAUAABKCFQUAAR0FDgUgAQ4dBQgBAAgAAAAAAB4BAAEAVAIWV3JhcE5vbkV4Y2VwdGlvblRocm93cwEAAADsVwEAAAAAAAAAAAAOWAEAACAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAFgBAAAAAAAAAAAAAAAAAAAAAAAAAF9Db3JEbGxNYWluAG1zY29yZWUuZGxsAAAAAAD/JQAgABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAQAAAAGAAAgAAAAAAAAAAA"+
        "AAAAAAAAAQABAAAAMAAAgAAAAAAAAAAAAAAAAAAAAQAAAAAASAAAAFhgAQBUAgAAAAAAAAAAAABUAjQAAABWAFMAXwBWAEUAUgBTAEkATwBOAF8ASQBOAEYATwAAAAAA"+
        "vQTv/gAAAQAAAAAAAAAAAAAAAAAAAAAAPwAAAAAAAAAEAAAAAgAAAAAAAAAAAAAAAAAAAEQAAAABAFYAYQByAEYAaQBsAGUASQBuAGYAbwAAAAAAJAAEAAAAVAByAGEA"+
        "bgBzAGwAYQB0AGkAbwBuAAAAAAAAALAEtAEAAAEAUwB0AHIAaQBuAGcARgBpAGwAZQBJAG4AZgBvAAAAkAEAAAEAMAAwADAAMAAwADQAYgAwAAAALAACAAEARgBpAGwA"+
        "ZQBEAGUAcwBjAHIAaQBwAHQAaQBvAG4AAAAAACAAAAAwAAgAAQBGAGkAbABlAFYAZQByAHMAaQBvAG4AAAAAADAALgAwAC4AMAAuADAAAABAABAAAQBJAG4AdABlAHIA"+
        "bgBhAGwATgBhAG0AZQAAAFEATQBTAHAAaQByAGEAbAAxADAAMwAuAGQAbABsAAAAKAACAAEATABlAGcAYQBsAEMAbwBwAHkAcgBpAGcAaAB0AAAAIAAAAEgAEAABAE8A"+
        "cgBpAGcAaQBuAGEAbABGAGkAbABlAG4AYQBtAGUAAABRAE0AUwBwAGkAcgBhAGwAMQAwADMALgBkAGwAbAAAADQACAABAFAAcgBvAGQAdQBjAHQAVgBlAHIAcwBpAG8A"+
        "bgAAADAALgAwAC4AMAAuADAAAAA4AAgAAQBBAHMAcwBlAG0AYgBsAHkAIABWAGUAcgBzAGkAbwBuAAAAMAAuADAALgAwAC4AMAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAUAEADAAAACA4AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==";
}
#endif
