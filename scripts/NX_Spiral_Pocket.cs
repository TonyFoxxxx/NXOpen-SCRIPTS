// NX_Spiral_Pocket — Спиральная обработка карманов · V1.06
// SCRIPT_VERSION: V1.06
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
    public int Mode,Entry; // auto, circle, rectangle, contour / helix, zigzag, axial, ramp on shape
    public bool Native;
    public double Air,Approach,Retract;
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
    public const string Guide="В Specify Part Boundaries выберите верхние кромки кармана и островков или грань дна с плоскостью границ на высоте верха. Для наружного контура Material Side = Inside. Оставьте Blank Boundaries пустыми. Дно укажите через Specify Floor.";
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
                "Форму спирали модуль определяет по границам. Код Cut Pattern NX "+method+".");
        }
        BoundaryZ=double.NaN;BodyTop=double.MinValue;DefinedPlanes=0;int index=0;
        double largest=0;bool inside=false;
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
                double area=Math.Abs(SPShape.Area(q));
                if(area>largest){largest=area;inside=info.material_side==CamMaterialSide.CamMaterialSideInLeft;}
            }
        }
        Topology(loops);
        if(SPJob.Native(op)&&!inside)throw new Exception("В Specify Part Boundaries для внешнего контура выберите Material Side → Inside.");
        if(old)Floor=BoundaryZ;else UseFloor(op);
        foreach(Tag tag in bodies){
            double[] box=new double[6];uf.Modl.AskBoundingBox(tag,box);
            for(int i=0;i<8;i++)BodyTop=Math.Max(BodyTop,Height(new Point3d(box[(i&1)*3],box[1+((i>>1)&1)*3],box[2+((i>>2)&1)*3])));
        }
        return new SPShape(loops);
    }
}
// V1.06 uses operation parameters on each Generate. Do not commit a builder in posttp.
internal static class SPNative {
    static bool Valid(double x){return !double.IsNaN(x)&&!double.IsInfinity(x);}
    static double Length(InheritableToolDepBuilder b,double diameter,string label){
        if(b.Intent==ParamValueIntent.PartUnits)return b.Value;
        if(b.Intent==ParamValueIntent.ToolDep)return diameter*b.Value/100.0;
        throw new Exception(label+" — задайте значение в мм или % диаметра фрезы.");
    }
    static double Feed(InheritableFeedBuilder b,double rpm,double cut,string name){
        double f=b.Value;
        if(b.Unit==FeedRateUnit.PerRevolution)f*=rpm;
        else if(b.Unit==FeedRateUnit.CutPercent&&cut>0)f*=cut/100.0;
        else if(b.Unit!=FeedRateUnit.PerMinute)throw new Exception("Feeds & Speeds → "+name+". Выберите мм/мин"+(cut>0?" или % Cut":"")+".");
        if(!Valid(f)||f<=0||f>1e6)throw new Exception("Feeds & Speeds → "+name+". Проверьте подачу.");
        return f;
    }
    static void Speeds(FeedsBuilder f,SPConfig c,Op op){
        c.Rpm=f.SpindleRpmBuilder.Value;
        if(f.ToolDirectionBuilder.Value!=1||f.SpindleModeBuilder.Value!=0||f.SpindleRpmToggle!=1||!Valid(c.Rpm)||c.Rpm<=0)
            throw new Exception("Проверьте Feeds & Speeds. Нужны активные обороты в RPM и вращение по часовой стрелке.");
        var uf=UFSession.GetUFSession();int limit;uf.Param.AskIntValue(op.Tag,4015,out limit);
        if(limit!=0){
            double max;uf.Param.AskDoubleValue(op.Tag,4012,out max);
            if(!Valid(max)||max<=0||c.Rpm>max+.0001)throw new Exception("Проверьте максимальные обороты в Feeds & Speeds.");
        }
        if(f.OptimizeFeedRateWhenGenerating)throw new Exception("Отключите оптимизацию подачи при Generate для SPIRAL_POCKET.");
        c.Feed=Feed(f.FeedCutBuilder,c.Rpm,0,"Cut");
        c.Plunge=Feed(f.FeedEngageBuilder,c.Rpm,c.Feed,"Engage");
        c.Approach=f.FeedApproachBuilder.Unit==FeedRateUnit.Rapid?0:Feed(f.FeedApproachBuilder,c.Rpm,c.Feed,"Approach");
        c.Retract=f.FeedRetractBuilder.Unit==FeedRateUnit.Rapid?0:Feed(f.FeedRetractBuilder,c.Rpm,c.Feed,"Retract");
    }
    static double Clearance(NcmClearanceBuilder b,SPFrame f){
        double top=Math.Max(f.BodyTop,f.BoundaryZ),z;
        if(b.ClearanceType==NcmClearanceBuilder.ClearanceTypes.Automatic)z=top+b.SafeDistance;
        else if(b.ClearanceType==NcmClearanceBuilder.ClearanceTypes.Plane){
            var plane=b.PlaneXform;
            if(plane==null||Math.Abs(Math.Abs(SPFrame.Dot(plane.Normal,f.Z))-1)>1e-10)
                throw new Exception("Для Clearance укажите плоскость, параллельную XY выбранной MCS.");
            z=f.Height(plane.Origin);
        }else throw new Exception("Для Clearance выберите Automatic или Plane в операции либо в MCS.");
        if(!Valid(z)||z-top<.001)throw new Exception("Плоскость Clearance должна быть выше границ и габаритов детали. Z в MCS "+z.ToString("0.####")+", верх "+top.ToString("0.####")+".");
        return z-top;
    }
    static void Entry(NcmPlanarBuilder n,SPConfig c,SPFrame f){
        if(n.CutcomType!=NcmPlanarBuilder.CutcomTypes.None)
            throw new Exception("Отключите Cutcom. Спираль уже учитывает радиус фрезы.");
        if(n.GetPredrillPoints().Length!=0)
            throw new Exception("Уберите Predrill Points. Для места входа задайте одну точку Region Start Points.");
        if(n.EngageInitialClosedBuilder.EngRetType!=NcmPlanarEngRetBuilder.EngRetTypes.SameAsDefault)
            throw new Exception("В Non Cutting Moves оставьте один тип входа для всех уровней. Для первого входа выберите Same as Default.");
        var e=n.EngageClosedAreaBuilder;
        if(e.EngRetType==NcmPlanarEngRetBuilder.EngRetTypes.Helical){
            c.Entry=0;c.EntryR=Length(e.DiameterBuilder,c.D,"Helical Diameter")*.5;
            c.Angle=e.HelicalRampAngleBuilder.Value;
        }else if(e.EngRetType==NcmPlanarEngRetBuilder.EngRetTypes.RampOnShape){
            c.Entry=3;c.Angle=e.HelicalRampAngleBuilder.Value;
        }else if(e.EngRetType==NcmPlanarEngRetBuilder.EngRetTypes.PlungeLift)c.Entry=2;
        else throw new Exception("Non Cutting Moves → Engage → Closed Area. Выберите Helical, Ramp on Shape или Plunge.");
        if(e.HeightFrom!=NcmPlanarEngRetBuilder.MeasureHeightFrom.PreviousLevel)
            throw new Exception("Non Cutting Moves → Engage. Задайте высоту входа от предыдущего уровня (Previous Level).");
        c.Air=Length(e.HeightBuilder,c.D,"Engage Height");
        if(!Valid(c.Air)||c.Air<0||c.Air>10000)throw new Exception("Проверьте высоту входа в Non Cutting Moves.");
        Point[] pts;n.GetRegionStartPoints(out pts);
        if(pts==null||pts.Length>1)throw new Exception("Оставьте одну точку Region Start Points или удалите точки для автоматического входа.");
        if(pts.Length==1){
            if(pts[0]==null)throw new Exception("Проверьте Region Start Points.");
            SPV xy=f.XY(pts[0].Coordinates);
            if(!Valid(xy.X)||!Valid(xy.Y))throw new Exception("Некорректные координаты Region Start Points.");
            c.Pick=xy;
        }
    }
    static void Levels(CutLevelPlanar levels,SPConfig c,SPFrame frame){
        c.Depth=frame.BoundaryZ-frame.Floor;
        if(c.Depth-c.Bottom<.001)throw new Exception("Верх кармана задаёт плоскость Part Boundaries. Выберите верхние кромки или задайте плоскость на верху заготовки. "+
            "В Specify Floor укажите дно. Z границ "+frame.BoundaryZ.ToString("0.####")+", Z дна "+frame.Floor.ToString("0.####")+", припуск "+c.Bottom.ToString("0.####")+".");
        if(levels.CutLevelType==CutLevelPlanar.Types.FloorOnly)c.Dz=c.Depth;
        else if(levels.CutLevelType==CutLevelPlanar.Types.Constant){
            c.Dz=levels.CommonDepth.Value;
            if(Math.Abs(levels.MinimumDepth.Value)>.000001||Math.Abs(levels.DistanceFromTop.Value)>.000001||
               Math.Abs(levels.DistanceFromFloor.Value)>.000001||Math.Abs(levels.IncrementalSideStock.Value)>.000001)
                throw new Exception("В Cut Depth оставьте только Common Depth. Минимальный шаг, отдельные отступы сверху и снизу и приращение припуска не поддерживаются.");
        }else throw new Exception("В Cut Depth выберите Constant с шагом по Z или Floor Only для одного слоя.");
    }
    public static void Read(SPJob job,Op op,SPShape shape){
        var frame=job.Frame;
        var c=new SPConfig{D=SPJob.ToolVal(job.Tool,1000),Native=true};
        foreach(CamGeomType type in new[]{CamGeomType.CamBlank,CamGeomType.CamCheck,CamGeomType.CamTrim}){
            int count;IntPtr[] rows;UFSession.GetUFSession().Cambnd.AskBoundaries(op.Tag,type,out count,out rows);
            if(count!=0)throw new Exception("Для SPIRAL_POCKET задавайте карман и островки в Part Boundaries. Отдельные Blank, Check и Trim Boundaries не поддерживаются. Обнаружено "+type+".");
        }
        bool common=false;
        var b=job.Part.CAMSetup.CAMOperationCollection.CreatePlanarMillingBuilder(op);
        try{
            if(b.PostToolPathExit!="QM_SPIRAL_PLANAR")throw new Exception("Отсутствует PostToolPathExit QM_SPIRAL_PLANAR.");
            if(b.ToolAxisFix.ToolAxisType!=ToolAxisFixed.Types.None){
                if(b.ToolAxisFix.ToolAxisType!=ToolAxisFixed.Types.Fixed||b.ToolAxisFix.Vector==null||
                   Math.Abs(SPFrame.Dot(b.ToolAxisFix.Vector.Vector,frame.Z)-1)>1e-10)
                    throw new Exception("Для SPIRAL_POCKET нужна фиксированная ось инструмента вдоль +Z выбранной MCS.");
            }
            var cut=b.CutParameters;var step=b.BndStepover;var n=b.NonCuttingBuilder;
            if(b.AdditionalPasses!=0||cut.UsePrevious2dIpw||cut.CutWallsOnly||Math.Abs(b.ZdepthOffset)>.000001)
                throw new Exception("Отключите дополнительные проходы, обработку только стенок, 2D IPW и смещение дна. Смещение дна задаётся через Final Floor Stock.");
            c.Side=cut.PartStock.Value;c.Bottom=cut.FloorStock.Value;
            if(cut.CutDirection.Type!=CutDirection.Types.Climb&&cut.CutDirection.Type!=CutDirection.Types.Conventional)
                throw new Exception("Для Cut Direction выберите Climb или Conventional.");
            c.Climb=cut.CutDirection.Type==CutDirection.Types.Climb;
            if(step.StepoverType==StepoverBuilder.StepoverTypes.PercentToolFlat){
                job.Percent=true;c.Step=c.D*step.PercentToolFlatBuilder.Value/100;
            }else if(step.StepoverType==StepoverBuilder.StepoverTypes.Constant)c.Step=Length(step.DistanceBuilder,c.D,"Stepover");
            else throw new Exception("Для Stepover выберите Constant или % Tool Flat.");
            Levels(b.CutLevel,c,frame);
            var corner=cut.CornerControl;
            if(corner.SmoothingOption!=CornerControlBuilder.SmoothingOptions.None)c.Blend=Length(corner.FilletingRadius,c.D,"Corner Control");
            Speeds(b.FeedsBuilder,c,op);
            Entry(n,c,frame);
            common=n.ClearanceBuilder.ClearanceType==NcmClearanceBuilder.ClearanceTypes.UseCommon;
            if(!common)c.Safe=Clearance(n.ClearanceBuilder,frame);
        }finally{b.Destroy();}
        if(common){
            var m=SPFrame.ResolveMcs(job.Part,job.Geom);
            var orient=job.Part.CAMSetup.CAMGroupCollection.CreateMillOrientGeomBuilder(m);
            try{c.Safe=Clearance(orient.TransferClearanceBuilder,frame);}finally{orient.Destroy();}
        }
        c.Check();SPJob.CheckTool(job.Tool,c);
        job.Plan=new SPPlan(shape,c);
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
    // Ramp on the already verified XY path. Return over the same trace, meeting
    // the first cutting point at depth without crossing an island or a wall.
    void RampOnShape(double startZ,double endZ,double slope,double feed){
        double required=(startZ-endZ)/(2*slope),len=0;
        var points=new List<SPV>{Plan.Entry};var distances=new List<double>{0};
        for(int i=1;i<Plan.Q.Count&&len<required;i++){
            Plan.Q[i].Walk(Plan.Q[i-1].P,.0008,delegate(SPV next){
                if(len>=required)return;
                var last=points[points.Count-1];var delta=next-last;double d=delta.Len;
                if(d<1e-8)return;
                if(len+d>required+.001){d=Math.Min(d,Math.Max(.001,required-len));next=last+delta*(d/delta.Len);}
                len+=d;points.Add(next);distances.Add(len);
                if(points.Count>150000)throw new Exception("Слишком длинное наклонное врезание.");
            });
        }
        if(len<required-.000001||points.Count<2)
            throw new Exception("Недостаточно длины для Ramp on Shape. Уменьшите шаг по Z или проверьте угол входа.");
        double rise=(startZ-endZ)/(2*len);
        for(int i=1;i<points.Count;i++)Line(points[i],startZ-rise*distances[i],feed,CamPathMotionType.Engage);
        for(int i=points.Count-2;i>=0;i--)Line(points[i],endZ+rise*distances[i],feed,CamPathMotionType.Engage);
    }
    public void Build(){
        Moves.Clear();SPConfig c=Plan.C;
        double floor=Frame.Floor,top=floor+c.Depth;Clearance=Math.Max(Frame.BodyTop,top)+c.Safe;
        if(double.IsInfinity(Clearance)||double.IsNaN(Clearance)||Clearance-top>10000)throw new Exception("Проверьте безопасную высоту и MCS.");
        double previous=top;int dir=c.Climb?1:-1;
        for(int j=1;j<=c.Levels;j++){
            double z=j==c.Levels?floor+c.Bottom:Math.Max(top-c.Dz*j,floor+c.Bottom);
            SPV e=Plan.Entry,from=Plan.Start;
            Line(from,Clearance,0,CamPathMotionType.Rapid);
            double air=c.Native?Math.Min(c.Air,Clearance-top):Math.Min(1,c.Safe*.5);
            if(c.Native){
                double rapidEnd=Math.Min(Clearance,Math.Max(top+air,Frame.BodyTop+air));
                if(rapidEnd<Clearance-1e-6)Line(from,rapidEnd,c.Approach,c.Approach==0?CamPathMotionType.Rapid:CamPathMotionType.Approach);
                if(previous+air<rapidEnd-1e-6)Line(from,previous+air,c.Plunge,CamPathMotionType.Approach);
            }else{
                Line(from,top+air,0,CamPathMotionType.Rapid);
                if(j>1)Line(from,previous+air,c.Plunge,CamPathMotionType.Approach);
            }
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
            }else if(c.Entry==3)RampOnShape(previous+air,z,slope,c.Plunge);
            else if(c.Entry==2)Line(e,z,c.Plunge,CamPathMotionType.Engage);
            else throw new Exception("Неизвестный тип врезания.");
            for(int k=1;k<Plan.Q.Count;k++)Push(Plan.Q[k],z,c.Feed,CamPathMotionType.Cut,false);
            double retract=c.Native?c.Retract:c.Feed;
            Line(Plan.Q[Plan.Q.Count-1].P,Clearance,retract,retract==0?CamPathMotionType.Rapid:CamPathMotionType.Retract);
            previous=z;
        }
    }

    public double? OverrideZ;public bool Percent;
    public static bool Legacy(Op o){return o is MillUserDefined&&o.HasUserAttribute("QM_SPIRAL",NXObject.AttributeType.Integer,-1)&&o.GetIntegerUserAttribute("QM_SPIRAL",-1)==1;}
    // Preserve stored V1.04/V1.05 jobs. A fresh template has no shadow cutting parameters.
    static int PlanarVersion(Op o){
        return o is PlanarMilling&&o.HasUserAttribute("QM_SPIRAL",NXObject.AttributeType.Integer,-1)?o.GetIntegerUserAttribute("QM_SPIRAL",-1):0;
    }
    public static bool Native(Op o){return PlanarVersion(o)==3;}
    public static bool Ours(Op o){int v=PlanarVersion(o);return v==2||v==3||Legacy(o);}
    public static SPJob Load(Part p,Op op){
        if(!Ours(op))throw new Exception("Нужна операция SPIRAL_POCKET.");
        var j=new SPJob{Part=p,Name=op.Name,Tool=op.GetParent(CAMSetup.View.MachineTool) as CamTool,
            Program=op.GetParent(CAMSetup.View.ProgramOrder),Geom=op.GetParent(CAMSetup.View.Geometry),Method=op.GetParent(CAMSetup.View.MachineMethod)};
        if(j.Tool==null)throw new Exception("Назначьте плоскую концевую фрезу.");
        if(Native(op)){
            j.Frame=SPFrame.Read(p,j.Geom);var pocket=j.Frame.Boundaries(op);
            SPNative.Read(j,op,pocket);j.Build();return j;
        }
        if(PlanarVersion(op)==2&&!SPState.Present(op))
            throw new Exception("Это операция из старого шаблона без настроек. Создайте SPIRAL_POCKET из QM_SPIRAL V1.06 и укажите параметры в NX.");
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
        t.AppendLine(new[]{"Винтовое, центр","Наклонное, начало","Вертикальное, начало","По траектории, начало"}[c.Entry]+
            " XY в MCS   "+Plan.Entry+"   ·   "+(c.Pick.HasValue?"Выбрано вручную":"Авто"));
        if(c.Entry==3)t.AppendLine("Ramp on Shape   ·   Наклон "+c.Angle+"°");
        else if(c.Entry!=2)t.AppendLine((c.Entry==0?"Радиус винта "+c.EntryR:"Длина хода "+c.Run)+" мм   ·   Наклон "+c.Angle+"°   ·   Азимут "+c.Az+"°");
        t.AppendLine("S "+c.Rpm+" об/мин   ·   F "+c.Feed+" мм/мин   ·   На входе "+c.Plunge+" мм/мин");
        if(created)t.AppendLine("Траектория проверена. Допуски внутрь и наружу по "+ArcTolerance+" мм.");
        t.AppendLine("Программного сохранения детали нет. После изменений проверьте Part Boundaries и запустите Generate.");
        t.Append("Перед выводом УП проверьте в NX съём материала, остатки, переходы и столкновения с деталью, оправкой и оснасткой.");
        return t.ToString();
    }
    public void SaveParameters(Op op){
        if(Native(op))throw new Exception("Параметры V1.06 задаются в самой операции NX.");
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
        if(SPJob.Native(source))throw new Exception("Настройте SPIRAL_POCKET в NX.");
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
    public const string SCRIPT_VERSION="V1.06";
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
            var job=SPJob.Load(p,target);
            job.Write(target);job.Verify(target);
            if(!s.IsBatch){
                try{UFSession.GetUFSession().Ui.SetStatus(SPJob.Native(target)?
                    "Spiral Pocket "+SCRIPT_VERSION+" | "+target.Name+" | Layers "+job.Plan.C.Levels+" | Moves "+job.Moves.Count:
                    "Spiral Pocket | Legacy parameters V1.04-V1.05 | "+target.Name);}catch(NXException){}
            }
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
            if(!SPJob.Ours(src)||SPJob.Native(src)){
                UFSession.GetUFSession().Ui.SetStatus("Spiral Pocket "+SCRIPT_VERSION+" | Create Operation > QM_SPIRAL > SPIRAL_POCKET | Follow Part");
                return;
            }
            // Old editor is available only by deliberately running the journal on a legacy operation.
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
                builder.CutLevel.CutLevelType=CutLevelPlanar.Types.Constant;
                builder.CutLevel.CommonDepth.Value=1;
                builder.BndStepover.StepoverType=StepoverBuilder.StepoverTypes.PercentToolFlat;
                builder.BndStepover.PercentToolFlatBuilder.Value=25;
                var corner=builder.CutParameters.CornerControl;
                corner.SmoothingOption=CornerControlBuilder.SmoothingOptions.AllPasses;
                corner.FilletingRadius.Intent=ParamValueIntent.PartUnits;
                corner.FilletingRadius.Value=3;
                var engage=builder.NonCuttingBuilder.EngageClosedAreaBuilder;
                engage.EngRetType=NcmPlanarEngRetBuilder.EngRetTypes.Helical;
                engage.DiameterBuilder.Intent=ParamValueIntent.ToolDep;
                engage.DiameterBuilder.Value=40;
                engage.HelicalRampAngleBuilder.Value=2;
                builder.PostToolPathExit=Variable;builder.Commit();
            }finally{builder.Destroy();}
            UFSession.GetUFSession().Param.Set2dValue(operation.Tag,109,new double[]{.001,.001});
            operation.SetUserAttribute("QM_SPIRAL",-1,3,Update.Option.Now);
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
        string dll=System.IO.Path.Combine(dir,"QMSpiral106.dll"),prt=System.IO.Path.Combine(dir,Template+".prt");
        string prior=Environment.GetEnvironmentVariable(Variable);
        if(!string.IsNullOrEmpty(prior)&&!string.Equals(prior,dll,StringComparison.OrdinalIgnoreCase))
            throw new Exception("В сессии уже задан другой путь "+Variable+". Проверьте версию и перезапустите NX.");
        if(Active(s)&&string.IsNullOrEmpty(prior))throw new Exception("В этой сессии уже подключён другой QM_SPIRAL. Сохраните работу, перезапустите NX и запустите журнал V1.06 до создания операции.");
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
    internal const string Hash="9ADB1DF81C1C10419F78257F4384E243F06605C42E3111A8B21F05FF3787D7EC";
    internal const string Data=
        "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"+
        "cxAAAAp6ERAXWBMQERARD45pMsgSBggWmQgXmQgYmShiAAAKEgcIGZkIGpkIG5koYgAAChIICByZCB2ZCB6ZKGIAAAoRBhEGKEYAAAYjAAAAAAAA8D9ZKA8AAAojOoww"+
        "4o55RT49iQAAABEHEQcoRgAABiMAAAAAAADwP1koDwAACiM6jDDijnlFPjBmEQYRByhGAAAGKA8AAAojOoww4o55RT4wTREIEQgoRgAABiMAAAAAAADwP1koDwAACiM6"+
        "jDDijnlFPjAqEQYRByhHAAAGEQgoRgAABiMAAAAAAADwP1koDwAACiM6jDDijnlFPjYHCXMQAAAKehEIAntbAAAEKEcAAAYTCREJEQkoRgAABiObK6GGm4QGPUObAAAA"+
        "Ho0qAAABExERERYGohERF3I2EABwohERGBEIAntZAAAEKEYAAAYTEhIScg8RAHAoCgAACqIRERlyFREAcKIRERoRCAJ7WgAABChGAAAGExMSE3IPEQBwKAoAAAqiEREb"+
        "chURAHCiEREcEQgCe1sAAAQoRgAABhMUEhRyDxEAcCgKAAAKohERHXIbEQBwohERKHYAAApzEAAACnoCBxaZBxeZBxiZc2YAAAooSgAABhMKEQooTwAABiwSEQooDwAA"+
        "CiMAAAAAgIQuQTYHCXMQAAAKehEKc3cAAAoqABMwBADjAAAAKQAAESh4AAAKb3kAAAoDb1oAAAogvwsAABIAb3oAAAoGLA0GKHsAAAp1RAAAASsBFAsHLQtyIREAcHMQ"+
        "AAAKegdvfAAACgwSAxICe30AAAoSAnt+AAAKEgJ7fwAACihiAAAKCQJ7WwAABChGAAAGKA8AAAojAAAAAAAA8D9ZKA8AAAojldYm6AsuET42C3JpEQBwcxAAAAp6AgIH"+
        "b4AAAAooSgAABn1cAAAEAntcAAAEKA4AAAotIwJ7XAAABCgNAAAKLRYCe1wAAAQoDwAACiMAAAAAgIQuQTYLct0RAHBzEAAACnoqABMwAgAfAAAAAQAAEQMoIQAABigP"+
        "AAAKChIAAighAAAGKA8AAAooFgAACioAGzAFACYCAAAqAAARAm8mAAAKLQtyDRIAcHMQAAAKegJ+YAAABC0RFP4GVQAABnOBAAAKgGAAAAR+YAAABG+CAAAKc4MAAAoK"+
        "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"+
        "AAAAAJMAOQupB4gBZNcAAAAAkwBBC68HigGo1wAAAACRAFALtQeLAXjYAAAAAJMA8QG8B4wBSNkAAAAAkQBbC8YHjQGQ2QAAAACWAGALyweNAUjbAAAAAJYAZwvLB44B"+
        "ONwAAAAAlgBsC8sHjwE73AAAAACWAHULyweQAT7cAAAAAJYAgAvQB5EBQNwAAAAAlgCFC8sHkQFo3AAAAACGGPkAUwCSAUPcAAAAAJEYIiTQB5IB5icAAAAAhhj5AFMA"+
        "kgHwJwAAAACGAF8PIAiSAWNGAAAAAIYY+QBTAJQBbEYAAAAAhgCcEHcAlAEMRwAAAACGGPkAUwCVARRHAAAAAIYAwBB3AJUBs0cAAAAAhhj5AFMAlgG7RwAAAACGGPkA"+
        "UwCWAcRHAAAAAIYABhF3AJYBxYAAAAAAhhj5AFMAlwHQgAAAAACGAMQadwCXAcKkAAAAAIYY+QBTAJgByqQAAAAAhgCwISMTmAHlpAAAAACGALshKROaAUDHAAAAAIYY"+
        "+QBTAJwBUMcAAAAAhgArI3wUnAFIxwAAAACGGPkAUwCdAfzHAAAAAIYARiN3AJ0BGNgAAAAAhhj5AFMAngEg2AAAAACGGPkAUwCeASjYAAAAAIYA3CRTAJ4BAAABAM8K"+
        "AAACANEKAAABAJULAAACANMKAAABAJULAAACANMKAAABAJULAAACAJcLAAABAJkLAAABAJkLAAABAJULAAABAJULAAACANMKAAABAJsLAAABAJ0LAAACAJ8LAAABAJsL"+
        "AAABAJULAAABAJULAAACAKILAAADAKQLAAABAJsLAAABAJsLAAACANMKAAABAJsLAAABAJsLAAABAJsLAAABAKYLAAACAKgLAAADAKoLAAABAJULAAACANMKAAADAKgL"+
        "AAABAK0LAAABALMLAAABAJsLAAABALMLAAABAJsLAAABAJsLAAACALULAAADALcLAAABALsLAAACAMALAAADAMQLAAABAMkLAAACAM4LAAADANMLAAABAKILAAABANwL"+
        "AAACAKgLAAADAOILAAABAJsLAAACAOcLAAABAJULAAACANMKAAADAOcLAAABAO0LAAACAJULAAADANMKAAABANoKAAACAJkLAAABAPILAAACAPQLAAABAPoLAAACAKgL"+
        "AAADAAAMAAABAAYMAAABAKYLAAACALULAAABALMLAAABALMLAAACAAgMAAADALcLAAABAJsLAAABAJULAAACAAoMAAABAMALAAABAM8KAAACANEKAAABALMLAAABAA4M"+
        "AAACABIMAAABALMLAAACAJsLAgADABoMAAABALMLAAACAKILAAABALMLAAACAAYMAAABAJULAAACANMKAAADAM4LAAABAEsMAAACAFEMAAADAFYMAAABAJULAAACANMK"+
        "AAABAJULAAACANMKAAABAJsLAAABAJsLAAABAJsLAAABAJkLAAACAPILAAABAJsLAAACAF0MAAABAJsLAAACAF0MAAABAJkLAAABAP4KAAACAN0KAAABAF8MAAABAGIM"+
        "AAABAF8MAAABAJULAAACANMKAAABAM8KAAABANMKAAACANMLAAADAGcMAAABANMKAAACAG0MAAADAAoMAAAEAHEMAAABAPMCAAACALULAAADAF8MAAABANMKAAACAPMC"+
        "AAABAAYMAAACALULAAADAPMCAAABAHYMAAACALULAAADADIJAAABAH0MAAACAF8MAAADADgJAAABAIEMAAACAPILAAADAIQMAAAEAIkMAAAFAI4MAAABANoCAAACANoK"+
        "AAABANoCAAABANoCAAACALULAAABAJULAAACAPILAAADAPMCAAAEAIkMAAAFAI4MAAABAJkLAAACAPILAAADAPMCAAAEAIkMAAABAJQMAAACAJsMAAADAKAMAAAEAIQM"+
        "AAABAAgMAAABAAgMAAABAAgMAAABAAgMAAABAJsLAAACAF8MAAABAJsLAAABANoKAAABAKYMAAACAG0MAAABANUKAAABAKYMAAACAKsMAAABAF8MAAABAF8MAAABAF8M"+
        "AAABALMMAAABAF8MAAABALsMAAACAMQMAAABAF8MAAABAF8MAAACANoKAAABAF8MAAACANoKAAADAM8MAAABAAgMAAACANoCAAABAAgMAAABAHUJAAACANMMAAADAGoJ"+
        "AAAEANcMAAAFANwMAAABAOAMAAACAOQMAAABAOsMAAACAO4MAAADAPIMAAAEAPcMAAAFAM8KAAAGANEKAAAHAP0MAAAIAOgCAAAJAP8MAAAKANoKAAALAAMNAAAMAAcN"+
        "AAABAOgCAAACAA0NAAABAOgCAAACANMKAAADAAYMAAABAOgCAAACABMNAAADABcNAAAEABoNAAABAOgCAAACABMNAAADABcNAAAEAPIMAAABAOgCAAACAB0NAAABAOgC"+
        "AAACACANAAADACUNAAABAOgCAAABAOgCAAACACsNAAABAOgCAAACADANAAABADwCAAACAPcMAAADADQNAAAEAOsMAAABAOgCAAACADkNAAADAM8KAAAEANEKAAAFAP0M"+
        "AAAGAD0NAAAHABILAAABAPYKAAACACANAAADAEANAAABAPYKAAACAPIMAAADAAYMAAAEACANAAAFABILAAABAOgCAAABAOgCAAACAPYKAAABAOgCAAACAN0KAAABAD0N"+
        "AAACAP0MAAADAEYNAAAEAEoNAAAFAFENAAAGAFgNAAAHAF8NAAAIAGUNAAAJAGwNAAAKAHQNAAALAHsNAAAMAIANAAANAIgNAAAOAI4NAAABAJMNAAABAPcMAAACAJcN"+
        "AAADAJMNAAABAAgMAAABAOgCAAACAAgMAAABAOgCAAACAJ0NAAABAOgCAAACAKMNAAABAOgCAAACAKMNAAABAOgCAAACAKgNAAADAKwNAAAEALINAAABAOgCAAACAKgN"+
        "AAADALINAAABALgNAAABADwCAAACAF0MAAADANMKAAABAL0NAAACAMMNAAABAMsNAAACAL0NAAADAMMNAAABANINAAACAOsMAAABAJsLAAACAFYMAAADANgNAAABAJkL"+
        "AAABANoKAAACAFEMAAABANoKAAABAOgCAAABAJkLAAABANoKAAACABMNAAADAJULAAABANoKAAACAKYLAAABANoKAAABANoKAAACANUKAAADAPIMAAAEAM8KAAAFANEK"+
        "AAAGAP0MAAAHAD0NAAAIAPcMAAAJAOMNAAABAM8KAAACANEKAAADAP0MAAAEAKYLAAABAM8KAAACANEKAAADAKYLAAABANoKAAACAM8KAAADANEKAAAEAP0MAAAFAKYL"+
        "AAABANoKAAACAM8KAAADANEKAAAEAP0MAAAFAL0NAAAGAOgNAAABANoKAAACAM8KAAADANEKAAAEAP0MAAAFAMgJAAAGAPANAAABAOgCAAACAAkOAAABABEOAAABABMN"+
        "AAACABkOAAABANoKAAACAHEMAAABAPYKAAACAJULAAADAJ0NAAAEAJcNAAABAB8OAAABANoKAAACACQOAAABAOgCAAACABMNAAADABcNAAAEABoNAAABAMsNAAABACkO"+
        "AAACADAOAAABAOgCAAACABMNAAADABcNAAAEABoNAAABAOgCAAACABMNAAADABcNAAAEABoNAAAFADcOAAAGACkOAAABAOQMAAABAEAOAAACAJkLAAABAM8KAAACANEK"+
        "AAADAP0MAAAEAOgCAAABAMsNAAACAEIOAAADAL0NAAAEABILAAABAA0NAAACABkOAAABAOsMAAABAEoOAAABAE8OAAABAFYOAAABAFYOAAABAFYOAAABAFYOAAABANwM"+
        "AAABANMKAAACALULAAABANMKAAABANMKAAABAJkLAAABANYaAAABAJcLAAACAJkLAAABAJcLAAACAJkLAAABAJsLAAABAJsLCQH5AFMAEQH5AFMAGQH5AFcBIQH5AFMA"+
        "KQH5ANkHOQHrDuAHQQH5AOUHOQEKD+AHOQEOD+AHSQFPAe4HUQEgD/MHOQEnD+AHSQEvDykESQE6DykEOQHQBOAH6QD5AOUHEQD5AFMAOQFADw0IOQHqAg0IDABEDxoI"+
        "DAANA08ASQFrDygIFAD5AHIHHACND0IIaQGmD1MIeQH5AFMADAD5AFMAJADRD4wILADfD6IINAANA08ANADrD64INADRD4wIPADfD6IIDABOA7wIPAD0D8IIiQEJEFMA"+
        "LAD0D8IIJAANA08AJADrD64IRACXCrwIOQEREA0IOQEFBOAHaQGVAnEJNAD5AFMANABOA7wITAAdEKIJTAApEKsJTAD5AFMAVAD5AFMAJAD5AFMATABWEMYJXADRD9sJ"+
        "ZADfD6IIVABfEPAJVABOA/AJTADrD/YJOQHqAv0JNABoEFMAJABOA7wIZAD0D8IIbAANA08AbADrD64IbAD5AFMAdABwEMIIdAB9EKIIbABOA7wIRAD5AHIHUQEgD54K"+
        "fAD5AFMAfABOA7wIfADrD64IUQEgD8IKhAD5AFMAhABOA7wIhAANA08AhADrD64IhAAeEV8HOQEqEeAHOQFAD/0JNAApEFELOQGyBOAHjAD5AFMAjABOA7wIjADrD64I"+
        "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"+
        "AABIA1cAAAA6BOgBAgAFAAMAAgAGAAUAAgANAAcAAgAOAAkAAgAoAAsAAgAxAA0AASIMIhYiEwgyCDoIgQiWCKcItAg+CZoJvwnSCecJUgpZCrwK+Qq5Cy4MNQyCDM8M"+
        "WQ1wDQ4O6g+REEMTSxNoE28TdhN9E4kToRPNE+gTjxSZFFsVRAH7AEMHAQAAAf0AWwcBAEQB/wBlBwEABAEBAXUHAQAEAQMBngcBAAQBBQGtBwEABAEHAa0HAQAAAQkB"+
        "wwcBAAABCwHQBwEAAAENAd8HAQAAAQ8B7AcBAAABEQH+BwEAAAETAQ4IAQAAARUBIQgBAAABFwEuCAEABAEZATcIAQAAARsBQQgBAAABHQFHCAEAAAEfAVEIAgAEASEB"+
        "XwgCAAABIwFrCAIAAAElAXwIAgAAAScBhggCAAABKQGTCAIAAAErAaAIAgAAAS0BrQgCAAABLwG3CAIAAAExAccIAgAAATMB0wgCAAQBNQHcCAMAAAFfAfgiAQAEAYcB"+
        "LQsBAASAAAAAAAAAAAAAAAAAAAAAALkOAAAEAAAAAAAAAAAAAAABAMIAAAAAAC4KAAAAAAAAAAAAAAAAPwQAAAAALgqkBgAAAAAAAAAAAAANBQAAAAAEAAAAAAAAAAAA"+
        "AAABADIQAAAAAC4KAAAAAAAAAAAAAAAAPBEAAAAACQAIABIAEQATABEAFAARABUAEQAWABEAGAAFABkACgAaAAoAGwAKABwACgAdAA8AHgAQAB8AEQAgABEAIQAXACIA"+
        "FwAzAGQIAAAAPE1vZHVsZT4AUU1TcGlyYWwxMDYuZGxsAFNQVgBTUENvbmZpZwBTUEVkZ2UAU1BUcmVlAFNQU2hhcGUAU1BDdXQAU1BHcmlkAFBhaXIAU1BQbGFuAFNQ"+
        "R3JvdXBOb2RlAFNQRnJhbWUAU1BOYXRpdmUAU1BNb3Rpb24AU1BKb2IAU1BTdGF0ZQBTUEZvcm0ARGlhbG9nUHJvYwBQVABSZWN0AEl0ZW0ATW9uaXRvcgBOWF9TcGly"+
        "YWxfUG9ja2V0AG1zY29ybGliAFN5c3RlbQBWYWx1ZVR5cGUAT2JqZWN0AE11bHRpY2FzdERlbGVnYXRlAFgAWQAuY3RvcgBvcF9BZGRpdGlvbgBvcF9TdWJ0cmFjdGlv"+
        "bgBvcF9NdWx0aXBseQBnZXRfTGVuMgBnZXRfTGVuAFVuaXQATGVmdABEb3QAQ3Jvc3MAUmF5AFRvU3RyaW5nAExlbjIATGVuAEQAU3RlcABEZXB0aABEegBTaWRlAEJv"+
        "dHRvbQBTYWZlAEZlZWQAUGx1bmdlAFJwbQBCbGVuZABFbnRyeVIAQW5nbGUAUnVuAEF6AE1vZGUARW50cnkATmF0aXZlAEFpcgBBcHByb2FjaABSZXRyYWN0AENsaW1i"+
        "AEZpeGVkAEZpbmlzaABOdWxsYWJsZWAxAFBpY2sAZ2V0X0xpbWl0AGdldF9MZXZlbHMAQ2hlY2sATGltaXQATGV2ZWxzAEEAQgBWAEludgBEMgBIaXQARQBsb3cAaGln"+
        "aABsAHIAWDAAWDEAWTAAWTEASW5jbHVkZQBTeXN0ZW0uQ29sbGVjdGlvbnMuR2VuZXJpYwBMaXN0YDEAQm91bmQAQmVzdABEaXN0AEluc2lkZQBDbGVhcmFuY2UAQ2xl"+
        "YXIATG9vcHMARWRnZXMATwBVAFIAS2luZABCb3gAUmVjdERpc3QAQXJlYQBQAEMARGlyAEFjdGlvbmAxAFdhbGsAdABueABueQB4MAB5MABoAE1heABQZWFrAGYAcHJl"+
        "dgBxdWV1ZQBBdABSYW1wU3RhcnQAZ2V0X0NvdW50AE5vZGUAUm91dGUARGljdGlvbmFyeWAyAExpbmsAT25FZGdlAFBhdGhzAE1pc3NlZABDb3VudABBZGQAVGF1AFMA"+
        "U3BpcmFscwBDb25uZWN0b3JzAFJlcGFpcnMATGltaXRlZABRAFN0YXJ0AEdyaWQATWFyZ2luAFBsYW5MZW5ndGgARWZmZWN0aXZlU3RlcABSaW5ncwBndWFyZABzZW5z"+
        "ZQBnZXRfSGVyZQBMaW5lAEFyYwBUbwBBcmNPSwBUcmFjZQBDaGVja1BhdGgAQ2lyY2xlAExvY2FsAFJlY3RhbmdsZQBTaW1wbGlmeQBSb3VuZABDbG9zZXN0AFJvdGF0"+
        "ZQBTYW1wbGUATW9ycGgAQmxlbmRMaW5rcwBHZW5lcmFsAEhlcmUATlhPcGVuAE5YT3Blbi5DQU0ATkNHcm91cABHcm91cABPcmllbnRHZW9tZXRyeQBNY3MAQ29udGFp"+
        "bnNTb3VyY2UAQ0FNU2V0dXAAVmlldwBPcGVyYXRpb24AR3VpZGUAUG9pbnQzZABWZWN0b3IzZABaAEZsb29yAEJvZHlUb3AARGVsdGEAWFkASGVpZ2h0AEFicwBQYXJ0"+
        "AFJlc29sdmVNY3MAUmVhZABDb3B5AEJvdW5kYXJ5WgBEZWZpbmVkUGxhbmVzAEZpbml0ZQBOWE9wZW4uVUYAVUZDYW1ibmQAQm91bmRhcnlEYXRhAEJvdW5kYXJ5UGxh"+
        "bmUAVXNlRmxvb3IAVG9wb2xvZ3kAQm91bmRhcmllcwBWYWxpZABJbmhlcml0YWJsZVRvb2xEZXBCdWlsZGVyAExlbmd0aABJbmhlcml0YWJsZUZlZWRCdWlsZGVyAEZl"+
        "ZWRzQnVpbGRlcgBTcGVlZHMATmNtQ2xlYXJhbmNlQnVpbGRlcgBOY21QbGFuYXJCdWlsZGVyAEN1dExldmVsUGxhbmFyAENhbVBhdGhNb3Rpb25UeXBlAEhlbGl4AEFy"+
        "Y1RvbGVyYW5jZQBQcm9ncmFtAE1ldGhvZABHZW9tAFRvb2wARnJhbWUAUGxhbgBOYW1lAE1vdmVzAFRvb2xWYWwASXNNaWxsAENoZWNrVG9vbABQdXNoAFJhbXBPblNo"+
        "YXBlAEJ1aWxkAE92ZXJyaWRlWgBQZXJjZW50AExlZ2FjeQBQbGFuYXJWZXJzaW9uAE91cnMATG9hZABQb3MARW1pdABQYXRoAFNwaW5kbGUAQ2FtUGF0aFRvb2xwYXRo"+
        "RXZlbnRUeXBlAE1ldGFkYXRhAFN0cmlwAERpc2NhcmQAV3JpdGUAVmVyaWZ5AHN0YWdlAHJvbGxiYWNrAFN1bW1hcnkAU2F2ZVBhcmFtZXRlcnMAQXBwbHkAS2V5AFBy"+
        "ZXNlbnQATnVtYmVyAEluZGV4AFNhdmUARwBEaWFsb2dTdHlsZQBaZXJvAERpYWxvZ0JveEluZGlyZWN0UGFyYW1XAEVuZERpYWxvZwBDcmVhdGVXaW5kb3dFeFcAU2V0"+
        "V2luZG93VGV4dFcAU3lzdGVtLlRleHQAU3RyaW5nQnVpbGRlcgBHZXRXaW5kb3dUZXh0VwBTZW5kTWVzc2FnZVcAU2VuZFRleHQARW5hYmxlV2luZG93AEludmFsaWRh"+
        "dGVSZWN0AFVwZGF0ZVdpbmRvdwBNb25pdG9yRnJvbVdpbmRvdwBHZXRNb25pdG9ySW5mb1cAQWRqdXN0V2luZG93UmVjdEV4AFNldFdpbmRvd1BvcwBGaWxsUmVjdABE"+
        "cmF3VGV4dFcAR2V0REMAUmVsZWFzZURDAEdldERldmljZUNhcHMAQ3JlYXRlRm9udFcAQ3JlYXRlU29saWRCcnVzaABDcmVhdGVQZW4ARGVsZXRlT2JqZWN0AFNlbGVj"+
        "dE9iamVjdABTZXRUZXh0Q29sb3IAU2V0QmtNb2RlAFNldFBvbHlGaWxsTW9kZQBQb2x5UG9seWdvbgBQb2x5bGluZQBHZXRNb2R1bGVIYW5kbGVXAFJnYgBpbmsAbXV0"+
        "ZWQAYmx1ZQBvcmFuZ2UAcGFydABlZGl0aW5nAGluc2lkZQBsZWdhY3kAU3VibWl0dGVkAGVudHJ5AGZyYW1lAHNoYXBlAGFwcHJvdmVkAGN0AHZhbHVlcwBpbmRpY2Vz"+
        "AGdyb3VwcwByZXNvdXJjZXMAb3duZXIAZm9ybQBtb2R1bGUAZm9udABib2xkAHdoaXRlAGZpZWxkAHNjYWxlAHJlYWR5AGZpbmlzaABiYWQAaXNzdWUARXhjZXB0aW9u"+
        "AGZhaWx1cmUAcmVwb3J0AGNhcHRpb24AZGlhZ25vc3RpYwBSZXBvcnQARXJyb3IARm9ybWF0AEFkZFBhcmVudABLZWVwAFB4AFNlbmQAU2V0AENoaWxkAExhYmVsAEhl"+
        "YWQAQnV0dG9uAEZpZWxkAENvbWJvAEluaXQARGlzcGxheUNoaWxkAFNob3dSZXBvcnRCdXR0b24AU3RhdHVzAFN0YWxlAFJlZnJlc2hTaGFwZQBOdW0AQ2FsY3VsYXRl"+
        "AFN0cm9rZQBEcmF3AENvbW1hbmQAUHJvYwBTaG93AEludm9rZQBJQXN5bmNSZXN1bHQAQXN5bmNDYWxsYmFjawBCZWdpbkludm9rZQBFbmRJbnZva2UAeAB5AGIAdHlw"+
        "ZQBpZABpbmRleABhY3Rpb24Ac3RhdGUAY2hpbGQAZGMAYXJlYQBkYXRhAGNiAGJvdW5kcwB3b3JrAGZsYWdzAFNDUklQVF9WRVJTSU9OAFRpdGxlAE1lc3NhZ2VCb3hX"+
        "AE1lc3NhZ2UARGV0YWlscwBBY3Rpb24AU2VsZWN0SW5OWABXb3JrAHBvc3R0cAB1ZG9wAHVkb3Bjb3B5AHVkb3BkZWxldGUATWFpbgBHZXRVbmxvYWRPcHRpb24AYQBr"+
        "AHYAcABlAHIyAGkAagBzAGQAZDIAbG9vcHMAcQBjAGRpcgBmcm9tAHRvbABlbWl0AHRyZWUAc3RlcABkaWFtZXRlcgBzaGlmdABzZWVkAGxpbWl0AGxpbmsAegBjbGlt"+
        "YgBzd2VwdAByZWFjaABuAG8AY3V0AHJhdwBjb250b3VyAGRpc3QAU3lzdGVtLlJ1bnRpbWUuSW50ZXJvcFNlcnZpY2VzAE91dEF0dHJpYnV0ZQBzZXR1cAB2aWV3AHNv"+
        "dXJjZQBnAG9wAHJvd3MAbGFiZWwAcnBtAG5hbWUAbGV2ZWxzAGpvYgB4eQBmZWVkAGtpbmQAaGVsaXgAc3RhcnRaAGVuZFoAc2xvcGUAcGF0aABkaXNjYXJkAGNyZWF0"+
        "ZWQAZXhpc3RpbmcAZnJvbURpYWxvZwBtYXgAZGxnAHByb2MAYXJnAHdpbgByZXN1bHQAZXgAY2xzAHRleHQAc3R5bGUAdwBwYXIAbW9kAHBhcmFtAHZhbHVlAG1zZwB3"+
        "cABscABvbgByZWN0AGVyYXNlAGZsYWcAbW9uAG1lbnUAaW5zAGh0AGJydXNoAGVzYwBvcmllbnQAd2VpZ2h0AGl0YWxpYwB1bmRlcgBzdHJpa2UAY2hhcnNldABvdXRw"+
        "dXQAY2xpcABxdWFsaXR5AHBpdGNoAGZhY2UAcmdiAHdpZHRoAGNvbG9yAG1vZGUAcHRzAHNpemVzAGNvdW50AGZpbGUAdGl0bGUAY29udGVudABwYXJlbnQAd2hlcmUA"+
        "dXNlclBhcmFtcwBoZWFkAGluaXRpYWwAb3B0cwBQYXJhbUFycmF5QXR0cmlidXRlAGNvbW1hbmQAdmlzaWJsZQBlcnJvcgBpdGVtAGNvZGUAb2JqZWN0AG1ldGhvZABj"+
        "YWxsYmFjawB1AG1lc3NhZ2UAcGljawBwcm9tcHQAYXJncwBTeXN0ZW0uUnVudGltZS5Db21waWxlclNlcnZpY2VzAENvbXBpbGF0aW9uUmVsYXhhdGlvbnNBdHRyaWJ1"+
        "dGUAUnVudGltZUNvbXBhdGliaWxpdHlBdHRyaWJ1dGUAUU1TcGlyYWwxMDYAU3RydWN0TGF5b3V0QXR0cmlidXRlAExheW91dEtpbmQATWF0aABTcXJ0AEludmFsaWRP"+
        "cGVyYXRpb25FeGNlcHRpb24AQ29zAFNpbgBEb3VibGUAU3RyaW5nAENvbmNhdABDZWlsaW5nAElzSW5maW5pdHkASXNOYU4ATWluAFRvQXJyYXkAPD5jX19EaXNwbGF5"+
        "Q2xhc3MxADwuY3Rvcj5iX18wAENvbXBhcmVUbwBDb21wYXJpc29uYDEAQ29tcGFyZXJgMQBDcmVhdGUAQXJyYXkASUNvbXBhcmVyYDEAU29ydABDb21waWxlckdlbmVy"+
        "YXRlZEF0dHJpYnV0ZQBFbnVtZXJhdG9yAEdldEVudW1lcmF0b3IAZ2V0X0N1cnJlbnQAZ2V0X0l0ZW0ATW92ZU5leHQASURpc3Bvc2FibGUARGlzcG9zZQBBdGFuMgBJ"+
        "bnQzMgBUcnlHZXRWYWx1ZQBzZXRfSXRlbQBTeXN0ZW0uQ29yZQBIYXNoU2V0YDEAS2V5Q29sbGVjdGlvbgBnZXRfS2V5cwBDb250YWlucwBSZXZlcnNlAGdldF9IYXNW"+
        "YWx1ZQBHZXRWYWx1ZU9yRGVmYXVsdABvawA8PjRfX3RoaXMAPEFyY09LPmJfXzAAPD5jX19EaXNwbGF5Q2xhc3M1AGxpc3QAPFRyYWNlPmJfXzMAPD5jX19EaXNwbGF5"+
        "Q2xhc3M4ADw+Y19fRGlzcGxheUNsYXNzYQBDUyQ8PjhfX2xvY2FsczkAbGltADxDaGVja1BhdGg+Yl9fNwBCb29sZWFuAFJlbW92ZVJhbmdlAFRhbgBCeXRlAFJlbW92"+
        "ZUF0AE5YT3Blbi5VdGlsaXRpZXMAVGFnAEdldFJvb3QAVGFnZ2VkT2JqZWN0AGdldF9UYWcAQ0FNT2JqZWN0AEdldE1lbWJlcnMAZ2V0X0NBTVNldHVwAE5DR3JvdXBD"+
        "b2xsZWN0aW9uAGdldF9DQU1Hcm91cENvbGxlY3Rpb24ATWlsbE9yaWVudEdlb21CdWlsZGVyAENyZWF0ZU1pbGxPcmllbnRHZW9tQnVpbGRlcgBPcmllbnRHZW9tQnVp"+
        "bGRlcgBDYXJ0ZXNpYW5Db29yZGluYXRlU3lzdGVtAGdldF9NY3MAQ29vcmRpbmF0ZVN5c3RlbQBnZXRfT3JpZ2luAEdldERpcmVjdGlvbnMAQnVpbGRlcgBEZXN0cm95"+
        "AE1lbWJlcndpc2VDbG9uZQBwbGFuZV90eXBlAG9yaWdpbgBtYXRyaXgAVUZTZXNzaW9uAEdldFVGU2Vzc2lvbgBVRlBhcmFtAGdldF9QYXJhbQBBc2tUYWdWYWx1ZQBO"+
        "WE9iamVjdE1hbmFnZXIAR2V0AFhmb3JtAE1hdHJpeDN4MwBnZXRfT3JpZW50YXRpb24AWngAWnkAWnoAPFRvcG9sb2d5PmJfXzAAQ1MkPD45X19DYWNoZWRBbm9ueW1v"+
        "dXNNZXRob2REZWxlZ2F0ZTEAR2V0UGFyZW50AGdldF9DYW1ibmQAQ2FtR2VvbVR5cGUAQXNrQm91bmRhcmllcwBBc2tJbnRWYWx1ZQBJbnRQdHIAQXNrQm91bmRhcnlE"+
        "YXRhAENhbUJvdW5kYXJ5VHlwZQBib3VuZGFyeV90eXBlAEFza0JvdW5kYXJ5SXRlbXMAQXNrSXRlbUVudGl0eQBFZGdlAEN1cnZlAEJvZHkAR2V0Qm9keQBVRk1vZGwA"+
        "Z2V0X01vZGwAQXNrQ3VydmVQb2ludHMAQ2FtTWF0ZXJpYWxTaWRlAG1hdGVyaWFsX3NpZGUAQXNrQm91bmRpbmdCb3gAUGFyYW1WYWx1ZUludGVudABnZXRfSW50ZW50"+
        "AEluaGVyaXRhYmxlRG91YmxlQnVpbGRlcgBnZXRfVmFsdWUARmVlZFJhdGVVbml0AGdldF9Vbml0AGdldF9TcGluZGxlUnBtQnVpbGRlcgBJbmhlcml0YWJsZUludEJ1"+
        "aWxkZXIAZ2V0X1Rvb2xEaXJlY3Rpb25CdWlsZGVyAGdldF9TcGluZGxlTW9kZUJ1aWxkZXIAZ2V0X1NwaW5kbGVScG1Ub2dnbGUAQXNrRG91YmxlVmFsdWUAZ2V0X09w"+
        "dGltaXplRmVlZFJhdGVXaGVuR2VuZXJhdGluZwBnZXRfRmVlZEN1dEJ1aWxkZXIAZ2V0X0ZlZWRFbmdhZ2VCdWlsZGVyAGdldF9GZWVkQXBwcm9hY2hCdWlsZGVyAGdl"+
        "dF9GZWVkUmV0cmFjdEJ1aWxkZXIAQ2xlYXJhbmNlVHlwZXMAZ2V0X0NsZWFyYW5jZVR5cGUAZ2V0X1NhZmVEaXN0YW5jZQBQbGFuZQBnZXRfUGxhbmVYZm9ybQBnZXRf"+
        "Tm9ybWFsAEN1dGNvbVR5cGVzAGdldF9DdXRjb21UeXBlAFBvaW50AEdldFByZWRyaWxsUG9pbnRzAE5jbVBsYW5hckVuZ1JldEJ1aWxkZXIAZ2V0X0VuZ2FnZUluaXRp"+
        "YWxDbG9zZWRCdWlsZGVyAEVuZ1JldFR5cGVzAGdldF9FbmdSZXRUeXBlAGdldF9FbmdhZ2VDbG9zZWRBcmVhQnVpbGRlcgBnZXRfRGlhbWV0ZXJCdWlsZGVyAGdldF9I"+
        "ZWxpY2FsUmFtcEFuZ2xlQnVpbGRlcgBNZWFzdXJlSGVpZ2h0RnJvbQBnZXRfSGVpZ2h0RnJvbQBnZXRfSGVpZ2h0QnVpbGRlcgBOY21TdWJvcEJ1aWxkZXIAR2V0UmVn"+
        "aW9uU3RhcnRQb2ludHMAZ2V0X0Nvb3JkaW5hdGVzAFR5cGVzAGdldF9DdXRMZXZlbFR5cGUAZ2V0X0NvbW1vbkRlcHRoAGdldF9NaW5pbXVtRGVwdGgAZ2V0X0Rpc3Rh"+
        "bmNlRnJvbVRvcABnZXRfRGlzdGFuY2VGcm9tRmxvb3IAZ2V0X0luY3JlbWVudGFsU2lkZVN0b2NrAE9wZXJhdGlvbkNvbGxlY3Rpb24AZ2V0X0NBTU9wZXJhdGlvbkNv"+
        "bGxlY3Rpb24AUGxhbmFyTWlsbGluZ0J1aWxkZXIAQ3JlYXRlUGxhbmFyTWlsbGluZ0J1aWxkZXIAT3BlcmF0aW9uQnVpbGRlcgBnZXRfUG9zdFRvb2xQYXRoRXhpdABv"+
        "cF9JbmVxdWFsaXR5AFBsYW5hck9wZXJhdGlvbkJ1aWxkZXIAVG9vbEF4aXNGaXhlZABnZXRfVG9vbEF4aXNGaXgAZ2V0X1Rvb2xBeGlzVHlwZQBUb29sQXhpc0Jhc2UA"+
        "RGlyZWN0aW9uAGdldF9WZWN0b3IATWlsbE9wZXJhdGlvbkJ1aWxkZXIATWlsbEN1dFBhcmFtZXRlcnMAZ2V0X0N1dFBhcmFtZXRlcnMAU3RlcG92ZXJCdWlsZGVyAGdl"+
        "dF9CbmRTdGVwb3ZlcgBnZXRfTm9uQ3V0dGluZ0J1aWxkZXIAZ2V0X0FkZGl0aW9uYWxQYXNzZXMAZ2V0X1VzZVByZXZpb3VzMmRJcHcAZ2V0X0N1dFdhbGxzT25seQBn"+
        "ZXRfWmRlcHRoT2Zmc2V0AEN1dFBhcmFtZXRlcnMAZ2V0X1BhcnRTdG9jawBnZXRfRmxvb3JTdG9jawBDdXREaXJlY3Rpb24AZ2V0X0N1dERpcmVjdGlvbgBnZXRfVHlw"+
        "ZQBTdGVwb3ZlclR5cGVzAGdldF9TdGVwb3ZlclR5cGUAZ2V0X1BlcmNlbnRUb29sRmxhdEJ1aWxkZXIAZ2V0X0Rpc3RhbmNlQnVpbGRlcgBnZXRfQ3V0TGV2ZWwAQ29y"+
        "bmVyQ29udHJvbEJ1aWxkZXIAZ2V0X0Nvcm5lckNvbnRyb2wAU21vb3RoaW5nT3B0aW9ucwBnZXRfU21vb3RoaW5nT3B0aW9uAGdldF9GaWxsZXRpbmdSYWRpdXMAZ2V0"+
        "X0ZlZWRzQnVpbGRlcgBnZXRfQ2xlYXJhbmNlQnVpbGRlcgBnZXRfVHJhbnNmZXJDbGVhcmFuY2VCdWlsZGVyAFN1YnR5cGVzAEdldFR5cGVBbmRTdWJ0eXBlADw+Y19f"+
        "RGlzcGxheUNsYXNzNAByZXF1aXJlZABsZW4AcG9pbnRzAGRpc3RhbmNlcwA8UmFtcE9uU2hhcGU+Yl9fMgBuZXh0AE1pbGxVc2VyRGVmaW5lZABOWE9iamVjdABBdHRy"+
        "aWJ1dGVUeXBlAEhhc1VzZXJBdHRyaWJ1dGUAR2V0SW50ZWdlclVzZXJBdHRyaWJ1dGUAUGxhbmFyTWlsbGluZwBnZXRfTmFtZQBVRlVkb3AAZ2V0X1Vkb3AAQXNrT3Bl"+
        "cgBVRk9wZXIAZ2V0X09wZXIAQXNrUGF0aABvcF9FcXVhbGl0eQBVRlBhdGgAZ2V0X1BhdGgASW5pdFRvb2xQYXRoAFNwaW5kbGVPbgBzcGVlZABtYXhycG0AcmFuZ2UA"+
        "U3BpbmRsZU1vZGUAZGlyZWN0aW9uAHNwZWVkX2ZsYWcAbWF4cnBtX2ZsYWcAcmFuZ2VfZmxhZwBDcmVhdGVTcGluZGxlT24ATGluZWFyTW90aW9uAHBvc2l0aW9uAHRv"+
        "b2xfYXhpcwBmZWVkX3ZhbHVlAEZlZWRVbml0AGZlZWRfdW5pdABNb3Rpb25UeXBlAENyZWF0ZUxpbmVhck1vdGlvbgBIZWxpY2FsTW90aW9uAHN0YXJ0AHN0YXJ0X3Rv"+
        "b2xfYXhpcwBlbmQAZW5kX3Rvb2xfYXhpcwBhcmNfYXhpcwBhcmNfY2VudGVyAGFyY19yYWRpdXMAdG9sZXJhbmNlAHRpbWVzAFNoYXBlAENyZWF0ZUhlbGljYWxNb3Rp"+
        "b24AQ2lyY3VsYXJNb3Rpb24AQ3JlYXRlQ2lyY3VsYXJNb3Rpb24ARW5kVG9vbFBhdGgAQXBwZW5kVWRlAFBhdGhFdmVudABHZXRMYXN0RXZlbnQAVWRlAEdldFVkZQBV"+
        "ZGVQYXJhbWV0ZXIAR2V0UGFyYW1ldGVyAHNldF9PcHRpb25UZXh0AHNldF9QYXJhbWV0ZXJBY3RpdmUAc2V0X0RvdWJsZVZhbHVlAFNldFVkZQBnZXRfTnVtYmVyT2ZU"+
        "b29scGF0aEV2ZW50cwBDYW1QYXRoTW90aW9uU2hhcGVUeXBlAElzVG9vbHBhdGhFdmVudEFNb3Rpb24ARGVsZXRlT25lRXZlbnQAR2V0VG9vbHBhdGhFdmVudFR5cGUA"+
        "R2V0UGF0aABTYXZlUGF0aABQYXRoTGluZWFyTW90aW9uAE5ld1BhdGhMaW5lYXJNb3Rpb24AUGF0aENpcmN1bGFyTW90aW9uAE5ld1BhdGhDaXJjdWxhck1vdGlvbgBQ"+
        "YXRoSGVsaXhNb3Rpb24ATmV3UGF0aEhlbGl4TW90aW9uAHNldF9FbmRQb2ludABzZXRfVG9vbEF4aXMAc2V0X01vdGlvblR5cGUAc2V0X0lzQ3VzdG9tRmVlZHJhdGUA"+
        "Q2FtUGF0aEZlZWRVbml0VHlwZQBTZXRGZWVkcmF0ZQBBcHBlbmRMaW5lYXJNb3Rpb24Ac2V0X0FyY0NlbnRlcgBzZXRfQXJjUmFkaXVzAHNldF9BcmNBeGlzAENhbVBh"+
        "dGhEaXIAc2V0X0RpcmVjdGlvbgBzZXRfTnVtYmVyT2ZSZXZvbHV0aW9ucwBBcHBlbmRIZWxpeE1vdGlvbgBBcHBlbmRDaXJjdWxhck1vdGlvbgBBc2syZFZhbHVlAEdl"+
        "dEZpcnN0RXZlbnQAR2V0TmV4dABUcmFuc2llbnRPYmplY3QASXNUb29scGF0aEV2ZW50VWRlAFN0cmluZ0NvbXBhcmlzb24ARXF1YWxzAGdldF9Eb3VibGVWYWx1ZQBn"+
        "ZXRfT3B0aW9uVGV4dABHZXRMaW5lYXJNb3Rpb24AR2V0Q2lyY3VsYXJNb3Rpb24AR2V0SGVsaXhNb3Rpb24AZ2V0X0VuZFBvaW50AEdldEZlZWRyYXRlAGdldF9EaXJl"+
        "Y3Rpb24AZ2V0X0FyY0NlbnRlcgBnZXRfQXJjUmFkaXVzAEFwcGVuZExpbmUAQXBwZW5kAFNldEludFZhbHVlAFNldERvdWJsZVZhbHVlAFNldDJkVmFsdWUAU2Vzc2lv"+
        "bgBHZXRTZXNzaW9uAFBhcnRDb2xsZWN0aW9uAGdldF9QYXJ0cwBnZXRfV29yawBVbmRvTWFya0lkAE1hcmtWaXNpYmlsaXR5AFNldFVuZG9NYXJrAElzVG9vbFBhdGhM"+
        "b2NrZWQAVXNlckRlZmluZWRPcHIAU2V0U3RhdHVzVG9SZWdlbmVyYXRlAEFza1BhdGhFeGlzdHMARGVsZXRlVG9vbFBhdGgARGVsZXRlVW5kb01hcmsAR2VuZXJhdGVU"+
        "b29sUGF0aABHZXRTdGF0dXMAVW5kb1RvTWFyawBBZ2dyZWdhdGVFeGNlcHRpb24AR2V0UmVhbFVzZXJBdHRyaWJ1dGUAPD5jX19EaXNwbGF5Q2xhc3MyADxTYXZlPmJf"+
        "XzAAPFNhdmU+Yl9fMQBVcGRhdGUAT3B0aW9uAFNldFVzZXJBdHRyaWJ1dGUAQWN0aW9uYDIARGxsSW1wb3J0QXR0cmlidXRlAHVzZXIzMi5kbGwAZ2RpMzIuZGxsAGtl"+
        "cm5lbDMyLmRsbABFbnZpcm9ubWVudABnZXRfTmV3TGluZQBSZXBsYWNlAFJlbW92ZQBTeXN0ZW0uR2xvYmFsaXphdGlvbgBDdWx0dXJlSW5mbwBnZXRfSW52YXJpYW50"+
        "Q3VsdHVyZQBJRm9ybWF0UHJvdmlkZXIAQ29udGFpbnNLZXkAb3BfRXhwbGljaXQAZ2V0X0NhcGFjaXR5AFR5cGUAUnVudGltZVR5cGVIYW5kbGUAR2V0VHlwZUZyb21I"+
        "YW5kbGUATWFyc2hhbABTaXplT2YAZ2V0X0xlbmd0aABTaG93V2luZG93AFRyaW0ATnVtYmVyU3R5bGVzAFRyeVBhcnNlAGFyAHNjAEZ1bmNgMgA8RHJhdz5iX18zAENT"+
        "JDw+OF9fbG9jYWxzNgA8RHJhdz5iX180AFRvSW50NjQAZ2V0X01lc3NhZ2UAUHRyVG9TdHJ1Y3R1cmUAQWxsb2NIR2xvYmFsAFdyaXRlSW50MzIAV3JpdGVJbnQxNgBH"+
        "ZXRMYXN0V2luMzJFcnJvcgBHQwBLZWVwQWxpdmUARnJlZUhHbG9iYWwAVUZVaQBnZXRfVWkAR2V0RGVmYXVsdFBhcmVudABDQU1TZXNzaW9uAGdldF9DQU1TZXNzaW9u"+
        "AFBhdGhEaXNwbGF5AGdldF9QYXRoRGlzcGxheQBTaG93VG9vbFBhdGgALmNjdG9yAGdldF9Jc0JhdGNoAExpc3RpbmdXaW5kb3cAZ2V0X0xpc3RpbmdXaW5kb3cAT3Bl"+
        "bgBXcml0ZUxpbmUATlhFeGNlcHRpb24AZ2V0X0Vycm9yQ29kZQBMb2NrVWdBY2Nlc3MAVW5sb2NrVWdBY2Nlc3MAPD5jX19EaXNwbGF5Q2xhc3MzAENTJDw+OF9fbG9j"+
        "YWxzMgBQb2ludEJhc2VNZXRob2QAaG93AHRhZwBhbnN3ZXIAPFBpY2s+Yl9fMABQb2ludENvbnN0cnVjdABCYXNlUGFydABVbml0cwBnZXRfUGFydFVuaXRzAElzQ2Ft"+
        "U2Vzc2lvbkluaXRpYWxpemVkAEdldENhbUV4aXRPYmplY3QAU2V0U3RhdHVzAEFza1Vkb3AAUHVycG9zZQBBc2tQdXJwb3NlAEVuY29kaW5nAGdldF9VVEY4AENvbnZl"+
        "cnQARnJvbUJhc2U2NFN0cmluZwBHZXRTdHJpbmcAAAAAIR0EQwQ7BDUEMgQ+BDkEIAA+BEIEQAQ1BDcEPgQ6BC4AAQswAC4AIwAjACMAAAcgAC8AIAAAOx8EQAQ+BDIE"+
        "NQRABEwEQgQ1BCAARwQ4BEEEOwQ+BDIESwQ1BCAAPwQwBEAEMAQ8BDUEQgRABEsELgABYygEMAQzBCAAWABZACAANAQ+BDsENgQ1BD0EIAAxBEsEQgRMBCAAMQQ+BDsE"+
        "TARIBDUEIAA9BEMEOwRPBCAAOAQgADQEPgQgADgAMAAlACAANAQ4BDAEPAQ1BEIEQAQwBC4AAX8fBEAEPgQyBDUEQARMBEIENQQgADMEOwRDBDEEOAQ9BEMELAAgAD8E"+
        "QAQ4BD8EQwRBBDoEOAQgADgEIABIBDAEMwQgAFoALgAgABQEPgQ/BEMEQQQ6BDAENQRCBEEETwQgADQEPgQgADEAMAAwADAAIABBBDsEPgRRBDIELgABdRcEMAQ0BDAE"+
        "OQRCBDUEIAA/BD4EOwQ+BDYEOARCBDUEOwRMBD0ESwQ1BCAAPwQ+BDQEMARHBDgELAAgAD4EMQQ+BEAEPgRCBEsEIAA4BCAAPQQ1BD4EQgRABDgERgQwBEIENQQ7BEwE"+
        "PQRLBDkEIABSAC4AAYCLIAQwBDQEOARDBEEEIAAyBDgEPQRCBD4EMgQ+BDkEIAA7BDgEPQQ4BDgEIABGBDUEPQRCBEAEMAQgAEQEQAQ1BDcESwQgADQEPgQ7BDYENQQ9"+
        "BCAAMQRLBEIETAQgADEEPgQ7BEwESAQ1BCAAMAAgADgEIAA8BDUEPQRMBEgENQQgAEQALwAyAC4AAUUjBDoEMAQ2BDgEQgQ1BCAANAQ7BDgEPQRDBCAAPQQwBDoEOwQ+"+
        "BD0EPQQ+BDMEPgQgADIEQAQ1BDcEMAQ9BDgETwQuAAFLFwQwBDQEMAQ5BEIENQQgAEMEMwQ+BDsEIAAyBEAENQQ3BDAEPQQ4BE8EIAA+BEIEIAAwACwAMQCwACAANAQ+"+
        "BCAANAA1ALAALgABIx8EQwRBBEIEMARPBCAAMwQ1BD4EPAQ1BEIEQAQ4BE8ELgABRRoEPgQ9BEIEQwRABCAAPQQ1BCAANwQwBDwEOgQ9BEMEQgQgADgEOwQ4BCAAQQQ7"+
        "BDgESAQ6BD4EPAQgADwEMAQ7BC4AASsdBDUEOgQ+BEAEQAQ1BDoEQgQ9BDAETwQgADQEQwQzBDAEIABYAFkALgABLxQEQwQzBDAEIABYAFkAIAA/BEAENQQyBEsESAQw"+
        "BDUEQgQgADEAOAAwALAALgABgIMhBDUEQgQ6BDAEIAA+BDEEQAQwBDEEPgRCBDoEOAQgAEEEOwQ4BEgEOgQ+BDwEIAAyBDUEOwQ4BDoEMAQuACAAHwRABD4EMgQ1BEAE"+
        "TARCBDUEIABIBDAEMwQgAFgAWQAgADgEIABABDAENwQ8BDUEQARLBCAAMwRABDAEPQQ4BC4AAYCNIwQ3BDoEOAQ5BCAAPwQ1BEAENQRFBD4ENAQgADIEPQQ1BCAANAQ+"+
        "BEEEQgRDBD8EPQQ+BDkEIAA+BDEEOwQwBEEEQgQ4BC4AIAASBEsEMQQ1BEAEOARCBDUEIABEBEAENQQ3BEMEIAA8BDUEPQRMBEgENQQzBD4EIAA0BDgEMAQ8BDUEQgRA"+
        "BDAELgABgOkeBEEEQgRABD4EMgQ+BDoEIAA4BDsEOAQgAEMENwQ6BDAETwQgAD8ENQRABDUEPARLBEcEOgQwBCAAQAQwBDcENAQ1BDsETwQ1BEIEIAA6BDAEQAQ8BDAE"+
        "PQQgAD0EMAQgAD0ENQQ0BD4EQQRCBEMEPwQ9BEsENQQgADQEOwRPBCAAPgQ0BD0EPgQ5BCAAQgQ+BEcEOgQ4BCAAMgRABDUENwQwBD0EOARPBCAANwQ+BD0ESwQuACAA"+
        "IwQ8BDUEPQRMBEgEOARCBDUEIAA0BDgEMAQ8BDUEQgRABCAARARABDUENwRLBC4AAUcdBDUEQgQgADQEPgQ/BEMEQQRCBDgEPAQ+BDMEPgQgAD8EQwRCBDgEIAA8BDUE"+
        "NgQ0BEMEIAAyBDgEQgQ6BDAEPAQ4BC4AATUgBDAENwRABEsEMgQgAEAEMARBBEcEUQRCBD0EPgQzBD4EIAA6BD4EPQRCBEMEQAQwBC4AAUUdBDUEPgQ0BD0EPgQ3BD0E"+
        "MARHBD0EPgQ1BCAAPwQ1BEAENQRBBDUERwQ1BD0EOAQ1BCAAOgQ+BD0EQgRDBEAEMAQuAAGAyxIESwQxBEAEMAQ9BD0ESwQ5BCAAQgQ4BD8EIAA9BDUEIABBBD4EMgQ/"+
        "BDAENAQwBDUEQgQgAEEEIAA6BD4EPQRCBEMEQAQ+BDwELgAgABIESwQxBDUEQAQ4BEIENQQgAKsAUwBwAGkAcgBhAGwAIABQAG8AYwBrAGUAdAAgALcAIAAQBDIEQgQ+"+
        "BLsAIAA4BDsEOAQgAKsAHwQ+BCAAOgQ+BD0EQgRDBEAEQwQgAEEEIAA+BEEEQgRABD4EMgQ6BDAEPAQ4BLsALgABUyQEQAQ1BDcEMAQgAEEEIAA/BEAEOAQ/BEMEQQQ6"+
        "BD4EPAQgAD0ENQQgAD8EPgQ8BDUESQQwBDUEQgRBBE8EIAAyBCAAOgQwBEAEPAQwBD0ELgABgJUiBD4ERwQ6BDAEIAAyBEAENQQ3BDAEPQQ4BE8EIAA/BD4EPwQwBDsE"+
        "MAQgAD0EMAQgAD4EQQRCBEAEPgQyBD4EOgQsACAANwQwBCAAMwRABDAEPQQ4BEYEQwQgADgEOwQ4BCAAQQQ7BDgESAQ6BD4EPAQgADEEOwQ4BDcEOgQ+BCAAOgQgAEEE"+
        "QgQ1BD0EOgQ1BC4AAYClEgQ4BD0EQgQ+BDIEMARPBCAAOwQ4BD0EOARPBCAANwQwBDQENQQyBDAENQRCBCAAMwRABDAEPQQ4BEYEQwQuACAAIwQ8BDUEPQRMBEgEOARC"+
        "BDUEIABABDAENAQ4BEMEQQQgADIEOAQ9BEIEMAQgADgEOwQ4BCAAMgRLBDEENQRABDgEQgQ1BCAANARABEMEMwRDBE4EIABCBD4ERwQ6BEMELgABgKsdBDAEOgQ7BD4E"+
        "PQQ9BD4ENQQgADIEQAQ1BDcEMAQ9BDgENQQgAD8ENQRABDUEQQQ1BDoEMAQ1BEIEIABBBEIENQQ9BDoEQwQgADgEOwQ4BCAAPgRBBEIEQAQ+BDIEPgQ6BC4AIAAYBDcE"+
        "PAQ1BD0EOARCBDUEIAA0BDsEOAQ9BEMELAAgAEMEMwQ+BDsEIABYAFkAIAA4BDsEOAQgAEIEPgRHBDoEQwQuAAFBHQQ1BCAAQwQ0BDAEOwQ+BEEETAQgAD8EPgRBBEIE"+
        "QAQ+BDgEQgRMBCAAQgRABDAENQQ6BEIEPgRABDgETgQuAAFfEQQ+BDsENQQ1BCAAMwAwADAAIAAwADAAMAAgADQEMgQ4BDYENQQ9BDgEOQQuACAAIwQyBDUEOwQ4BEcE"+
        "TARCBDUEIABIBDAEMwQgAFgAWQAgADgEOwQ4BCAAWgAuAAE/HQQ1BDQEPgRBBEIEMARCBD4ERwQ9BEsEOQQgADcEMAQ3BD4EQAQgAFgAWQAgADIEIABCBD4ERwQ6BDUE"+
        "IAABQS4AIAAfBEAEPgQyBDUEQARMBEIENQQgAFIALAAgAD8EQAQ4BD8EQwRBBDoEIAA4BCAAOgQ+BD0EQgRDBEAELgABQSEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4E"+
        "IABIBDAEMwQ+BDIEIAA0BDsETwQgAEEEPwQ4BEAEMAQ7BDgELgABKyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAAyBDgEQgQ6BD4EMgQuAAFrJAQ4BDoEQQQ4BEAE"+
        "PgQyBDAEPQQ9BEsEOQQgAFIAIABBBDsEOARIBDoEPgQ8BCAAPAQwBDsEIAA0BDsETwQgADQEMAQ9BD0EPgQzBD4EIABDBDMEOwQwBCAAOgQwBEAEPAQwBD0EMAQuAAET"+
        "HQQwBCAAMgQ4BEIEOgQ1BCAAAVMgAEQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDkEIABSACAAPQQ1BCAAPwQ+BDwENQRJBDAENQRCBEEETwQuACAAHAQwBDoEQQQ4BDwE"+
        "QwQ8BCAAAT0gADwEPAQuACAAGARBBD8EPgQ7BEwENwRDBDkEQgQ1BCAAMAQ0BDAEPwRCBDgEMgQ9BEsEOQQgAFIALgABgIcjBDMEPgQ7BCAAOgQ+BD0EQgRDBEAEMAQg"+
        "AD0ENQQgADIEPAQ1BEkEMAQ1BEIEIABEBDgEOgRBBDgEQAQ+BDIEMAQ9BD0ESwQ5BCAAUgAuACAAEgRLBDEENQRABDgEQgQ1BCAAMAQ0BDAEPwRCBDgEMgQ9BEsEOQQg"+
        "AEAENQQ2BDgEPAQuAAFXJAQ4BDoEQQQ4BEAEPgQyBDAEPQQ9BEsEOQQgAFIAIAA9BDAEQARDBEgEMAQ1BEIEIAA3BDAENwQ+BEAEIAA0BD4EIAA+BEEEQgRABD4EMgQ6"+
        "BDAELgABVx0ENQQgAD4EQQRCBDAEOwQ+BEEETAQgADwENQRBBEIEMAQgADQEOwRPBCAAPwRABD4ERQQ+BDQEMAQgAEYENQQ9BEIEQAQwBCAARARABDUENwRLBC4AAYCD"+
        "IQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgADIEOARCBDoEPgQyBC4AIAAjBDIENQQ7BDgERwRMBEIENQQgAEgEMAQzBCAAOAQ7BDgEIAAyBEsEMQQ1BEAEOARCBDUE"+
        "IAA8BDUEPQRMBEgEQwROBCAAPgQxBDsEMARBBEIETAQuAAE9HQQ1BCAAPQQwBDkENAQ1BD0EPgQgADQEPgRBBEIEQwQ/BD0ESwRFBCAAOgQ+BD0EQgRDBEAEPgQyBC4A"+
        "AWkeBDEEPQQwBEAEQwQ2BDUEPQQ+BCAAQQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgAD4EQQRCBDAEQgQ6BD4EMgQuACAAIwQ8BDUEPQRMBEgEOARCBDUEIABIBDAE"+
        "MwQgAFgAWQAuAAFBEgRLBDEENQRABDgEQgQ1BCAAMwRABEMEPwQ/BEMEIAAzBDUEPgQ8BDUEQgRABDgEOAQgAEEEIABNAEMAUwAuAAEvIwRBBEIEMAQ9BD4EMgRDBCAA"+
        "QgRABDUEMQRDBDUEQgRBBE8EIABNAEMAUwAuAAErHQQ1BDoEPgRABEAENQQ6BEIEPQRLBDUEIAA+BEEEOAQgAE0AQwBTAC4AATFQAGEAcgB0ACAAQgBvAHUAbgBkAGEA"+
        "cgBpAGUAcwAsACAAOgQ+BD0EQgRDBEAEIAABBS4AIAAAOx0ENQQ4BDcEMgQ1BEEEQgQ9BEsEOQQgAEIEOAQ/BCAAPwQ7BD4EQQQ6BD4EQQRCBDgEIABOAFgAIAABAy4A"+
        "AICTHQQ1BDoEPgRABEAENQQ6BEIEPQQwBE8EIAA/BDsEPgRBBDoEPgRBBEIETAQuACAAIwQ6BDAENgQ4BEIENQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCwAIAA/BDAEQAQw"+
        "BDsEOwQ1BDsETAQ9BEMETgQgAFgAWQAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgABgNcfBDsEPgRBBDoEPgRBBEIETAQgAD0EMAQ6BDsEPgQ9BDUEPQQwBCAA"+
        "PgRCBD0EPgRBBDgEQgQ1BDsETAQ9BD4EIABYAFkAIAAyBEsEMQRABDAEPQQ9BD4EOQQgAE0AQwBTAC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAFMAcABlAGMAaQBmAHkA"+
        "IABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADgEIABNAEMAUwAuACAAHQQ+BEAEPAQwBDsETAQgADIEIABNAEMAUwAgACgAAQVHADcAAAUsACAAAAUpAC4A"+
        "AEcXBDAENAQwBDkEQgQ1BCAARgBsAG8AbwByACAAMgQgAD4EOgQ9BDUEIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUAC4AAXMfBDsEPgRBBDoEPgRBBEIETAQgAEYA"+
        "bABvAG8AcgAgADQEPgQ7BDYEPQQwBCAAMQRLBEIETAQgAD8EMARABDAEOwQ7BDUEOwRMBD0EMAQgAFgAWQAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgABLx8E"+
        "QAQ+BDIENQRABEwEQgQ1BCAAMgRLBEEEPgRCBEMEIABGAGwAbwBvAHIALgABgdUSBCAAUwBwAGUAYwBpAGYAeQAgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBz"+
        "ACAAMgRLBDEENQRABDgEQgQ1BCAAMgQ1BEAERQQ9BDgENQQgADoEQAQ+BDwEOgQ4BCAAOgQwBEAEPAQwBD0EMAQgADgEIAA+BEEEQgRABD4EMgQ6BD4EMgQgADgEOwQ4"+
        "BCAAMwRABDAEPQRMBCAANAQ9BDAEIABBBCAAPwQ7BD4EQQQ6BD4EQQRCBEwETgQgADMEQAQwBD0EOARGBCAAPQQwBCAAMgRLBEEEPgRCBDUEIAAyBDUEQARFBDAELgAg"+
        "ABQEOwRPBCAAPQQwBEAEQwQ2BD0EPgQzBD4EIAA6BD4EPQRCBEMEQAQwBCAATQBhAHQAZQByAGkAYQBsACAAUwBpAGQAZQAgAD0AIABJAG4AcwBpAGQAZQAuACAAHgRB"+
        "BEIEMAQyBEwEQgQ1BCAAQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgAD8EQwRBBEIESwQ8BDgELgAgABQEPQQ+BCAAQwQ6BDAENgQ4BEIENQQgAEcENQRA"+
        "BDUENwQgAFMAcABlAGMAaQBmAHkAIABGAGwAbwBvAHIALgABKRIESwRABD4ENgQ0BDUEPQQ9BDAETwQgADMEQAQwBD0EOARGBDAELgABgLMdBEMENgQ1BD0EIAA+BDQE"+
        "OAQ9BCAAPQQwBEAEQwQ2BD0ESwQ5BCAAOgQ+BD0EQgRDBEAELgAgAB4EQQRCBEAEPgQyBDoEOAQgADQEPgQ7BDYEPQRLBCAAOwQ1BDYEMARCBEwEIAAyBD0EQwRCBEAE"+
        "OAQgADgEIAA9BDUEIABBBD4ENAQ1BEAENgQwBEIETAQgADQEQARDBDMEOARFBCAAOgQ+BD0EQgRDBEAEPgQyBC4AAVshBDsEOARIBDoEPgQ8BCAAQQQ7BD4ENgQ9BEsE"+
        "NQQgADMEQAQwBD0EOARGBEsELgAgACMEPwRABD4EQQRCBDgEQgQ1BCAAMwQ1BD4EPAQ1BEIEQAQ4BE4ELgABQR0EMAQ7BD4ENgQ1BD0EOAQ1BCAAQARRBDEENQRABCAA"+
        "UABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABRRMEQAQwBD0EOARGBEsEIAA6BDAEQQQwBE4EQgRBBE8EIAA4BDsEOAQgAD8ENQRABDUEQQQ1BDoEMAROBEIE"+
        "QQRPBC4AAX0UBDsETwQgAD4EPwQ1BEAEMARGBDgEOAQgAFYAMQAuADAAMwAgAD8EQAQ+BDIENQRABEwEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMA"+
        "IAAzBEAEQwQ/BD8ESwQgADMENQQ+BDwENQRCBEAEOAQ4BC4AAUEdBDUEPwQ+BDsEPQRLBDUEIAA0BDAEPQQ9BEsENQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkA"+
        "ZQBzAC4AAYEBEgQgAE0AYQBpAG4AIACSISAAQwB1AHQAIABQAGEAdAB0AGUAcgBuACAAMgRLBDEENQRABDgEQgQ1BCAARgBvAGwAbABvAHcAIABQAGEAcgB0ACAAOAQg"+
        "AD8EPgQyBEIEPgRABDgEQgQ1BCAARwBlAG4AZQByAGEAdABlAC4AIAAkBD4EQAQ8BEMEIABBBD8EOARABDAEOwQ4BCAAPAQ+BDQEQwQ7BEwEIAA+BD8EQAQ1BDQENQQ7"+
        "BE8ENQRCBCAAPwQ+BCAAMwRABDAEPQQ4BEYEMAQ8BC4AIAAaBD4ENAQgAEMAdQB0ACAAUABhAHQAdABlAHIAbgAgAE4AWAAgAAFDHgRCBDoEQARLBEIEMARPBCAAMwRA"+
        "BDAEPQQ4BEYEMAQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AAYDhFAQ7BE8EIABNAEkATABMAF8AVQBTAEUAUgAgAFYAMQAuADAAMwAgADgEQQQ/BD4E"+
        "OwRMBDcEQwQ5BEIENQQgADAEMgRCBD4EPAQwBEIEOARHBDUEQQQ6BEMETgQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCAAMwRABDAEPQQ4BEYELgAgABIEIABTAFAASQBSAEEA"+
        "TABfAFAATwBDAEsARQBUACAAPAQ+BDYEPQQ+BCAANwQwBDQEMARCBEwEIAA/BDsEPgRBBDoEPgRBBEIETAQgADIEQARDBEcEPQRDBE4ELgABPR8EQwRBBEIEMARPBCAA"+
        "QQRCBEAEPgQ6BDAEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAFdHQQ1BCAAPQQwBDkENAQ1BD0EMAQgADgEQQRFBD4ENAQ9BDAETwQgADMENQQ+BDwE"+
        "NQRCBEAEOARPBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABfRgEQQQ/BD4EOwRMBDcEQwQ5BEIENQQgAEYENQQ/BD4ERwQ6BDgEIAA/BD4EOwQ9BEsE"+
        "RQQgAEAEUQQxBDUEQAQgADgEOwQ4BCAAOgRABDgEMgRLBEUEIAAyBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABWx8EQAQ+BDIENQRABEwEQgQ1BCAA"+
        "OgQ+BD4EQAQ0BDgEPQQwBEIESwQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACwAIAA6BD4EPQRCBEMEQAQgAAF1LgAgABIESwQxBDUEQAQ4BEIENQQgAD8E"+
        "OwQ+BEEEOgRDBE4EIABGBDUEPwQ+BEcEOgRDBCwAIAA/BDAEQAQwBDsEOwQ1BDsETAQ9BEMETgQgAFgAWQAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgABgKUt"+
        "BDsENQQ8BDUEPQRCBEsEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgAD0EMARFBD4ENARPBEIEQQRPBCAAPQQwBCAAQAQwBDcEPQRLBEUEIAAyBEsEQQQ+"+
        "BEIEMARFBC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCAAOgQ+BD0EQgRDBEAEMAQgAAEtEgRLBEAEPgQ2BDQENQQ9BD0EPgQ1BCAAQAQ1"+
        "BDEEQAQ+BCAANAQ9BDAELgABPR0ENQQ+BDQEPQQ+BDcEPQQwBEcEPQRLBDkEIABBBEIESwQ6BCAAMwRABDAEPQQ4BEYEIAA0BD0EMAQuAAGAiSAEMAQ3BEAESwQyBCAA"+
        "UABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgAgAB8EQAQ+BDIENQRABEwEQgQ1BCwAIABHBEIEPgQgADIESwQxBEAEMAQ9BEsEIABGBDUEOwRLBDUEIABABFEE"+
        "MQRABDAEIAA4BCAAOgRABDgEMgRLBDUELgABgIkaBDAENgQ0BDAETwQgAEEEQgRABD4EOgQwBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA0BD4EOwQ2"+
        "BD0EMAQgADcEMAQ0BDAEMgQwBEIETAQgAD4ENAQ4BD0EIAA3BDAEPAQ6BD0EQwRCBEsEOQQgADoEPgQ9BEIEQwRABC4AAYCfEgQgAFMAcABlAGMAaQBmAHkAIABQAGEA"+
        "cgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADQEOwRPBCAAMgQ9BDUESAQ9BDUEMwQ+BCAAOgQ+BD0EQgRDBEAEMAQgADIESwQxBDUEQAQ4BEIENQQgAE0AYQB0AGUA"+
        "cgBpAGEAbAAgAFMAaQBkAGUAIACSISAASQBuAHMAaQBkAGUALgABXSAAFCAgADcEMAQ0BDAEOQRCBDUEIAA3BD0EMARHBDUEPQQ4BDUEIAAyBCAAPAQ8BCAAOAQ7BDgE"+
        "IAAlACAANAQ4BDAEPAQ1BEIEQAQwBCAARARABDUENwRLBC4AASNGAGUAZQBkAHMAIAAmACAAUwBwAGUAZQBkAHMAIACSISAAASMuACAAEgRLBDEENQRABDgEQgQ1BCAA"+
        "PAQ8BC8APAQ4BD0EAQEAFSAAOAQ7BDgEIAAlACAAQwB1AHQAAScuACAAHwRABD4EMgQ1BEAETARCBDUEIAA/BD4ENAQwBEcEQwQuAAGAqx8EQAQ+BDIENQRABEwEQgQ1"+
        "BCAARgBlAGUAZABzACAAJgAgAFMAcABlAGUAZABzAC4AIAAdBEMENgQ9BEsEIAAwBDoEQgQ4BDIEPQRLBDUEIAA+BDEEPgRABD4EQgRLBCAAMgQgAFIAUABNACAAOAQg"+
        "ADIEQAQwBEkENQQ9BDgENQQgAD8EPgQgAEcEMARBBD4EMgQ+BDkEIABBBEIEQAQ1BDsEOgQ1BC4AAWEfBEAEPgQyBDUEQARMBEIENQQgADwEMAQ6BEEEOAQ8BDAEOwRM"+
        "BD0ESwQ1BCAAPgQxBD4EQAQ+BEIESwQgADIEIABGAGUAZQBkAHMAIAAmACAAUwBwAGUAZQBkAHMALgABeR4EQgQ6BDsETgRHBDgEQgQ1BCAAPgQ/BEIEOAQ8BDgENwQw"+
        "BEYEOAROBCAAPwQ+BDQEMARHBDgEIAA/BEAEOAQgAEcAZQBuAGUAcgBhAHQAZQAgADQEOwRPBCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAEHQwB1AHQAAA1F"+
        "AG4AZwBhAGcAZQAAEUEAcABwAHIAbwBhAGMAaAAAD1IAZQB0AHIAYQBjAHQAAH8UBDsETwQgAEMAbABlAGEAcgBhAG4AYwBlACAAQwQ6BDAENgQ4BEIENQQgAD8EOwQ+"+
        "BEEEOgQ+BEEEQgRMBCwAIAA/BDAEQAQwBDsEOwQ1BDsETAQ9BEMETgQgAFgAWQAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgABgIMUBDsETwQgAEMAbABlAGEA"+
        "cgBhAG4AYwBlACAAMgRLBDEENQRABDgEQgQ1BCAAQQB1AHQAbwBtAGEAdABpAGMAIAA4BDsEOAQgAFAAbABhAG4AZQAgADIEIAA+BD8ENQRABDAERgQ4BDgEIAA7BDgE"+
        "MQQ+BCAAMgQgAE0AQwBTAC4AAYCRHwQ7BD4EQQQ6BD4EQQRCBEwEIABDAGwAZQBhAHIAYQBuAGMAZQAgADQEPgQ7BDYEPQQwBCAAMQRLBEIETAQgADIESwRIBDUEIAAz"+
        "BEAEMAQ9BDgERgQgADgEIAAzBDAEMQQwBEAEOARCBD4EMgQgADQENQRCBDAEOwQ4BC4AIABaACAAMgQgAE0AQwBTACAAAQ0wAC4AIwAjACMAIwAADywAIAAyBDUEQARF"+
        "BCAAAWseBEIEOgQ7BE4ERwQ4BEIENQQgAEMAdQB0AGMAbwBtAC4AIAAhBD8EOARABDAEOwRMBCAAQwQ2BDUEIABDBEcEOARCBEsEMgQwBDUEQgQgAEAEMAQ0BDgEQwRB"+
        "BCAARARABDUENwRLBC4AAYChIwQxBDUEQAQ4BEIENQQgAFAAcgBlAGQAcgBpAGwAbAAgAFAAbwBpAG4AdABzAC4AIAAUBDsETwQgADwENQRBBEIEMAQgADIERQQ+BDQE"+
        "MAQgADcEMAQ0BDAEOQRCBDUEIAA+BDQEPQRDBCAAQgQ+BEcEOgRDBCAAUgBlAGcAaQBvAG4AIABTAHQAYQByAHQAIABQAG8AaQBuAHQAcwAuAAGA0xIEIABOAG8AbgAg"+
        "AEMAdQB0AHQAaQBuAGcAIABNAG8AdgBlAHMAIAA+BEEEQgQwBDIETARCBDUEIAA+BDQEOAQ9BCAAQgQ4BD8EIAAyBEUEPgQ0BDAEIAA0BDsETwQgADIEQQQ1BEUEIABD"+
        "BEAEPgQyBD0ENQQ5BC4AIAAUBDsETwQgAD8ENQRABDIEPgQzBD4EIAAyBEUEPgQ0BDAEIAAyBEsEMQQ1BEAEOARCBDUEIABTAGEAbQBlACAAYQBzACAARABlAGYAYQB1"+
        "AGwAdAAuAAEhSABlAGwAaQBjAGEAbAAgAEQAaQBhAG0AZQB0AGUAcgAAgKtOAG8AbgAgAEMAdQB0AHQAaQBuAGcAIABNAG8AdgBlAHMAIACSISAARQBuAGcAYQBnAGUA"+
        "IACSISAAQwBsAG8AcwBlAGQAIABBAHIAZQBhAC4AIAASBEsEMQQ1BEAEOARCBDUEIABIAGUAbABpAGMAYQBsACwAIABSAGEAbQBwACAAbwBuACAAUwBoAGEAcABlACAA"+
        "OAQ7BDgEIABQAGwAdQBuAGcAZQAuAAGAsU4AbwBuACAAQwB1AHQAdABpAG4AZwAgAE0AbwB2AGUAcwAgAJIhIABFAG4AZwBhAGcAZQAuACAAFwQwBDQEMAQ5BEIENQQg"+
        "ADIESwRBBD4EQgRDBCAAMgRFBD4ENAQwBCAAPgRCBCAAPwRABDUENARLBDQEQwRJBDUEMwQ+BCAAQwRABD4EMgQ9BE8EIAAoAFAAcgBlAHYAaQBvAHUAcwAgAEwAZQB2"+
        "AGUAbAApAC4AARtFAG4AZwBhAGcAZQAgAEgAZQBpAGcAaAB0AABXHwRABD4EMgQ1BEAETARCBDUEIAAyBEsEQQQ+BEIEQwQgADIERQQ+BDQEMAQgADIEIABOAG8AbgAg"+
        "AEMAdQB0AHQAaQBuAGcAIABNAG8AdgBlAHMALgABgKkeBEEEQgQwBDIETARCBDUEIAA+BDQEPQRDBCAAQgQ+BEcEOgRDBCAAUgBlAGcAaQBvAG4AIABTAHQAYQByAHQA"+
        "IABQAG8AaQBuAHQAcwAgADgEOwQ4BCAAQwQ0BDAEOwQ4BEIENQQgAEIEPgRHBDoEOAQgADQEOwRPBCAAMAQyBEIEPgQ8BDAEQgQ4BEcENQRBBDoEPgQzBD4EIAAyBEUE"+
        "PgQ0BDAELgABPR8EQAQ+BDIENQRABEwEQgQ1BCAAUgBlAGcAaQBvAG4AIABTAHQAYQByAHQAIABQAG8AaQBuAHQAcwAuAAFZHQQ1BDoEPgRABEAENQQ6BEIEPQRLBDUE"+
        "IAA6BD4EPgRABDQEOAQ9BDAEQgRLBCAAUgBlAGcAaQBvAG4AIABTAHQAYQByAHQAIABQAG8AaQBuAHQAcwAuAAGBLxIENQRABEUEIAA6BDAEQAQ8BDAEPQQwBCAANwQw"+
        "BDQEMARRBEIEIAA/BDsEPgRBBDoEPgRBBEIETAQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AIAASBEsEMQQ1BEAEOARCBDUEIAAyBDUEQARFBD0EOAQ1"+
        "BCAAOgRABD4EPAQ6BDgEIAA4BDsEOAQgADcEMAQ0BDAEOQRCBDUEIAA/BDsEPgRBBDoEPgRBBEIETAQgAD0EMAQgADIENQRABEUEQwQgADcEMAQzBD4EQgQ+BDIEOgQ4"+
        "BC4AIAASBCAAUwBwAGUAYwBpAGYAeQAgAEYAbABvAG8AcgAgAEMEOgQwBDYEOARCBDUEIAA0BD0EPgQuACAAWgAgADMEQAQwBD0EOARGBCAAAREsACAAWgAgADQEPQQw"+
        "BCAAARUsACAAPwRABDgEPwRDBEEEOgQgAAGBCRIEIABDAHUAdAAgAEQAZQBwAHQAaAAgAD4EQQRCBDAEMgRMBEIENQQgAEIEPgQ7BEwEOgQ+BCAAQwBvAG0AbQBvAG4A"+
        "IABEAGUAcAB0AGgALgAgABwEOAQ9BDgEPAQwBDsETAQ9BEsEOQQgAEgEMAQzBCwAIAA+BEIENAQ1BDsETAQ9BEsENQQgAD4EQgRBBEIEQwQ/BEsEIABBBDIENQRABEUE"+
        "QwQgADgEIABBBD0EOAQ3BEMEIAA4BCAAPwRABDgEQAQwBEkENQQ9BDgENQQgAD8EQAQ4BD8EQwRBBDoEMAQgAD0ENQQgAD8EPgQ0BDQENQRABDYEOAQyBDAETgRCBEEE"+
        "TwQuAAGAlRIEIABDAHUAdAAgAEQAZQBwAHQAaAAgADIESwQxBDUEQAQ4BEIENQQgAEMAbwBuAHMAdABhAG4AdAAgAEEEIABIBDAEMwQ+BDwEIAA/BD4EIABaACAAOAQ7"+
        "BDgEIABGAGwAbwBvAHIAIABPAG4AbAB5ACAANAQ7BE8EIAA+BDQEPQQ+BDMEPgQgAEEEOwQ+BE8ELgABgREUBDsETwQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQA"+
        "IAA3BDAENAQwBDIEMAQ5BEIENQQgADoEMARABDwEMAQ9BCAAOAQgAD4EQQRCBEAEPgQyBDoEOAQgADIEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuACAA"+
        "HgRCBDQENQQ7BEwEPQRLBDUEIABCAGwAYQBuAGsALAAgAEMAaABlAGMAawAgADgEIABUAHIAaQBtACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgAD0ENQQgAD8EPgQ0BDQE"+
        "NQRABDYEOAQyBDAETgRCBEEETwQuACAAHgQxBD0EMARABEMENgQ1BD0EPgQgAAEhUQBNAF8AUwBQAEkAUgBBAEwAXwBQAEwAQQBOAEEAUgAAXR4EQgRBBEMEQgRBBEIE"+
        "MgRDBDUEQgQgAFAAbwBzAHQAVABvAG8AbABQAGEAdABoAEUAeABpAHQAIABRAE0AXwBTAFAASQBSAEEATABfAFAATABBAE4AQQBSAC4AAYCbFAQ7BE8EIABTAFAASQBS"+
        "AEEATABfAFAATwBDAEsARQBUACAAPQRDBDYEPQQwBCAARAQ4BDoEQQQ4BEAEPgQyBDAEPQQ9BDAETwQgAD4EQQRMBCAAOAQ9BEEEQgRABEMEPAQ1BD0EQgQwBCAAMgQ0"+
        "BD4EOwRMBCAAKwBaACAAMgRLBDEEQAQwBD0EPQQ+BDkEIABNAEMAUwAuAAGBAR4EQgQ6BDsETgRHBDgEQgQ1BCAANAQ+BD8EPgQ7BD0EOARCBDUEOwRMBD0ESwQ1BCAA"+
        "PwRABD4ERQQ+BDQESwQsACAAPgQxBEAEMAQxBD4EQgQ6BEMEIABCBD4EOwRMBDoEPgQgAEEEQgQ1BD0EPgQ6BCwAIAAyAEQAIABJAFAAVwAgADgEIABBBDwENQRJBDUE"+
        "PQQ4BDUEIAA0BD0EMAQuACAAIQQ8BDUESQQ1BD0EOAQ1BCAANAQ9BDAEIAA3BDAENAQwBFEEQgRBBE8EIABHBDUEQAQ1BDcEIABGAGkAbgBhAGwAIABGAGwAbwBvAHIA"+
        "IABTAHQAbwBjAGsALgABZRQEOwRPBCAAQwB1AHQAIABEAGkAcgBlAGMAdABpAG8AbgAgADIESwQxBDUEQAQ4BEIENQQgAEMAbABpAG0AYgAgADgEOwQ4BCAAQwBvAG4A"+
        "dgBlAG4AdABpAG8AbgBhAGwALgABEVMAdABlAHAAbwB2AGUAcgAAXxQEOwRPBCAAUwB0AGUAcABvAHYAZQByACAAMgRLBDEENQRABDgEQgQ1BCAAQwBvAG4AcwB0AGEA"+
        "bgB0ACAAOAQ7BDgEIAAlACAAVABvAG8AbAAgAEYAbABhAHQALgABHUMAbwByAG4AZQByACAAQwBvAG4AdAByAG8AbAAATR0EQwQ2BD0EMAQgADoEPgQ9BEYENQQyBDAE"+
        "TwQgAEQEQAQ1BDcEMAQgAEEEIAA/BDsEPgRBBDoEOAQ8BCAAQgQ+BEAERgQ+BDwELgABWyIEQAQ1BDEEQwQ1BEIEQQRPBCAAPwRABDAEMgQ+BEAENQQ2BEMESQQwBE8E"+
        "IABEBEAENQQ3BDAEIABBBCAAMgRABDAESQQ1BD0EOAQ1BDwEIABDAEwAVwAuAAGAuR8EQAQ+BDIENQRABEwEQgQ1BCAARAAuACAAEgQgAE0EQgQ+BDkEIAAyBDUEQARB"+
        "BDgEOAQgAD0EQwQ2BD0EMAQgAEYEOAQ7BDgEPQQ0BEAEOARHBDUEQQQ6BDAETwQgAEQEQAQ1BDcEMAQgAEEEIAA/BDsEPgRBBDoEOAQ8BCAAQgQ+BEAERgQ+BDwEIAAx"+
        "BDUENwQgAEMEMwQ7BD4EMgQ+BDMEPgQgAEAEMAQ0BDgEQwRBBDAELgABYRQEOwQ4BD0EMAQgAEAENQQ2BEMESQQ1BDkEIABHBDAEQQRCBDgEIAA8BDUEPQRMBEgENQQg"+
        "ADMEOwRDBDEEOAQ9BEsEIABEBEAENQQ3BDUEQAQ+BDIEMAQ9BDgETwQuAAFjIQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgADQEMgQ4BDYENQQ9BDgEOQQuACAAHwRA"+
        "BD4EMgQ1BEAETARCBDUEIABIBDAEMwQgADgEIAAyBEAENQQ3BDAEPQQ4BDUELgABRyEEOwQ4BEgEOgQ+BDwEIAA0BDsEOAQ9BD0EPgQ1BCAAPQQwBDoEOwQ+BD0EPQQ+"+
        "BDUEIAAyBEAENQQ3BDAEPQQ4BDUELgABgKUdBDUENAQ+BEEEQgQwBEIEPgRHBD0EPgQgADQEOwQ4BD0ESwQgADQEOwRPBCAAUgBhAG0AcAAgAG8AbgAgAFMAaABhAHAA"+
        "ZQAuACAAIwQ8BDUEPQRMBEgEOARCBDUEIABIBDAEMwQgAD8EPgQgAFoAIAA4BDsEOAQgAD8EQAQ+BDIENQRABEwEQgQ1BCAAQwQzBD4EOwQgADIERQQ+BDQEMAQuAAFF"+
        "HwRABD4EMgQ1BEAETARCBDUEIAAxBDUENwQ+BD8EMARBBD0EQwROBCAAMgRLBEEEPgRCBEMEIAA4BCAATQBDAFMALgABZyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4E"+
        "IAAyBDgEQgQ6BD4EMgQgADIEQAQ1BDcEMAQ9BDgETwQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA/BDAEQAQwBDwENQRCBEAESwQuAAFXHwRABD4EMgQ1BEAETARCBDUE"+
        "IAA0BDsEOAQ9BEMEIAA4BCAAQwQzBD4EOwQgAD0EMAQ6BDsEPgQ9BD0EPgQzBD4EIAAyBEAENQQ3BDAEPQQ4BE8ELgABMx0ENQQ4BDcEMgQ1BEEEQgQ9BEsEOQQgAEIE"+
        "OAQ/BCAAMgRABDUENwQwBD0EOARPBC4AARNRAE0AXwBTAFAASQBSAEEATAAAOx0EQwQ2BD0EMAQgAD4EPwQ1BEAEMARGBDgETwQgAFMAUABJAFIAQQBMAF8AUABPAEMA"+
        "SwBFAFQALgABQx0EMAQ3BD0EMARHBEwEQgQ1BCAAPwQ7BD4EQQQ6BEMETgQgADoEPgQ9BEYENQQyBEMETgQgAEQEQAQ1BDcEQwQuAAGA4y0EQgQ+BCAAPgQ/BDUEQAQw"+
        "BEYEOARPBCAAOAQ3BCAAQQRCBDAEQAQ+BDMEPgQgAEgEMAQxBDsEPgQ9BDAEIAAxBDUENwQgAD0EMARBBEIEQAQ+BDUEOgQuACAAIQQ+BDcENAQwBDkEQgQ1BCAAUwBQ"+
        "AEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAgADgENwQgAFEATQBfAFMAUABJAFIAQQBMACAAVgAxAC4AMAA2ACAAOAQgAEMEOgQwBDYEOARCBDUEIAA/BDAEQAQwBDwENQRC"+
        "BEAESwQgADIEIABOAFgALgABI04AWAAgAD0ENQQgADIESwQ0BDAEOwQgAD8EQwRCBEwELgABD3MAcABpAG4AZABsAGUAAB1jAG8AbQBtAGEAbgBkAF8AcwB0AGEAdAB1"+
        "AHMAAA1BAGMAdABpAHYAZQAAGXMAcABpAG4AZABsAGUAXwBtAG8AZABlAAAHUgBQAE0AACNzAHAAaQBuAGQAbABlAF8AZABpAHIAZQBjAHQAaQBvAG4AAAdDAEwAVwAA"+
        "G3MAcABpAG4AZABsAGUAXwBzAHAAZQBlAGQAACdzAHAAaQBuAGQAbABlAF8AbQBhAHgAaQBtAHUAbQBfAHIAcABtAACAqRIEIAA/BEMEQgQ4BCAANQRBBEIETAQgADQE"+
        "PgQ/BD4EOwQ9BDgEQgQ1BDsETAQ9BEsENQQgADoEPgQ8BDAEPQQ0BEsELgAgACMEMQQ1BEAEOARCBDUEIABVAEQARQAgADgEIAA9BDUEQQRCBDAEPQQ0BDAEQARCBD0E"+
        "SwQ1BCAAQQQ+BDEESwRCBDgETwQgADgENwQgAD4EPwQ1BEAEMARGBDgEOAQuAAE9TgBYACAAPQQ1BCAAMgQ1BEAEPQRDBDsEIAA/BEMEQgRMBCAANAQ7BE8EIAA+BEcE"+
        "OARBBEIEOgQ4BC4AAUUdBDUEIABDBDQEMAQ7BD4EQQRMBCAAPwRABD4EMgQ1BEAEOARCBEwEIAA+BEcEOARBBEIEOgRDBCAAPwRDBEIEOAQuAAFJHgRBBEIEMAQ7BDgE"+
        "QQRMBCAAQQQ+BDEESwRCBDgETwQgAD8EPgQ8BDgEPAQ+BCAAPAQwBEAEOgQ1BEAEPgQyBCAATgBYAC4AATlOAFgAIAA9BDUEIAAyBEsENAQwBDsEIAA/BEMEQgRMBCAA"+
        "NAQ7BE8EIAA3BDAEPwQ4BEEEOAQuAAF3TgBYACAAPQQ1BCAAPwQ+BDQEQgQyBDUEQAQ0BDgEOwQgADQEPgQ/BEMEQQQ6BDgEIAA0BEMEMwQuACAAHwRABD4EMgQ1BEAE"+
        "TARCBDUEIAA/BDAEQAQwBDwENQRCBEAESwQgAD4EPwQ1BEAEMARGBDgEOAQuAAE/TgBYACAAOAQ3BDwENQQ9BDgEOwQgADoEPgQ7BDgERwQ1BEEEQgQyBD4EIAA0BDIE"+
        "OAQ2BDUEPQQ4BDkELgABXR4EMQQ9BDAEQARDBDYENQQ9BEsEIAA/BD4EQQRCBD4EQAQ+BD0EPQQ4BDUEIAA6BD4EPAQwBD0ENARLBCAAPwQ1BEAENQQ0BCAAQQQ/BDgE"+
        "QAQwBDsETAROBC4AAXEdBDUEQgQgADoEPgQ8BDAEPQQ0BEsEIAA+BDEEPgRABD4EQgQ+BDIEIABBBD8EOARABDAEOwQ4BC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAD8E"+
        "PgQ0BDoEOwROBEcENQQ9BDgENQQgAEQATABMAC4AAVMfBEAEPgQyBDUEQARMBEIENQQgAD4EMQQ+BEAEPgRCBEsEIAA4BCAAPQQwBD8EQAQwBDIEOwQ1BD0EOAQ1BCAA"+
        "SAQ/BDgEPQQ0BDUEOwRPBC4AATFOAFgAIAA4BDcEPAQ1BD0EOAQ7BCAAQgQ4BD8EIAA0BDIEOAQ2BDUEPQQ4BE8EIAABbx8EQAQ+BDIENQRABDoEMAQgADoEPgQ+BEAE"+
        "NAQ4BD0EMARCBCAAOAQ7BDgEIAA/BD4ENAQwBEcEOAQgAD8EPgRBBDsENQQgADcEMAQ/BDgEQQQ4BCAAPQQ1BCAAPwRABD4EOQQ0BDUEPQQwBC4AATVOAFgAIAA4BDcE"+
        "PAQ1BD0EOAQ7BCAAPwQwBEAEMAQ8BDUEQgRABEsEIAA0BEMEMwQ4BC4AAUEXBDAEPwQ4BEEETAQgAD4EPwQ1BEAEMARGBDgEOAQgAD0ENQQgAD8EPgQ0BEIEMgQ1BEAE"+
        "NgQ0BDUEPQQwBC4AARMeBD8ENQRABDAERgQ4BE8EIAABQyAAMwQ+BEIEPgQyBDAELgAgAB8ENQRABDUEQQRHBFEEQgQgAEcENQRABDUENwQgAEcAZQBuAGUAcgBhAHQA"+
        "ZQAuAAEPLQRCBDAEPwQgABQgIAABFR8EQAQ+BDMEQAQwBDwEPAQwBCAAARsgACAAIAC3ACAAIAAgABwENQRCBD4ENAQgAAEjIAAgACAAtwAgACAAIAATBDUEPgQ8BDUE"+
        "QgRABDgETwQgAAEXGAQ9BEEEQgRABEMEPAQ1BD0EQgQgAAERIAAgACAAtwAgACAAIADYAAEVIAA8BDwEIAAgACAAtwAgACAAIAABExIEQQRCBEAENQRHBD0EPgQ1BAER"+
        "HwQ+BD8EQwRCBD0EPgQ1BAFHUwBwAGkAcgBhAGwAIABQAG8AYwBrAGUAdAAgACAAIAC3ACAAIAAgAFoAIAAzBEAEMAQ9BDgERgQgADIEIABNAEMAUwAgAAE3IAAgACAA"+
        "twAgACAAIAAXBDAENAQwBD0EPQRLBEUEIAA/BDsEPgRBBDoEPgRBBEIENQQ5BCAAARsgACAAIAC3ACAAIAAgAFoAIAA0BD0EMAQgAAEVHwQ+BCAAOgQ+BD0EQgRDBEAE"+
        "QwQBKx8EQARPBDwEPgRDBDMEPgQ7BEwEPQQwBE8EIABBBD8EOARABDAEOwRMBAEhIQQ/BDgEQAQwBDsETAQgABAEQARFBDgEPAQ1BDQEMAQBHSAAIAAgALcAIAAgACAA"+
        "EwRABDAEPQQ4BEYEIAABISAAIAAgALcAIAAgACAAIwRHBDAEQQRCBDoEPgQyBCAAASEgACAAIAC3ACAAIAAgABQEMgQ4BDYENQQ9BDgEOQQgAAEnWgAgADIEIABNAEMA"+
        "UwAgACAAIAC3ACAAIAAgABIENQRABEUEIAABLyAAIAAgALcAIAAgACAAFAQ9BD4EIABBBCAAPwRABDgEPwRDBEEEOgQ+BDwEIAABGyAAIAAgALcAIAAgACAAHgRCBDIE"+
        "PgQ0BCAAAQ0oBDAEMwQgAFoAIAABISAAPAQ8BCAAIAAgALcAIAAgACAAIQQ7BD4EUQQyBCAAAR0gACAAIAC3ACAAIAAgACgEMAQzBCAAWABZACAAARcgADwEPAQgACgA"+
        "NwQwBDQEMAQ9BCAAAQMpAAAlHwRABDgEPwRDBEEEOgQgAD0EMAQgAEEEQgQ1BD0EOgRDBCAAASMgADwEPAQgACAAIAC3ACAAIAAgAB0EMAQgADQEPQQ+BCAAAS8gADwE"+
        "PAQgACAAIAC3ACAAIAAgAB4EMQRFBD4ENAQgAEEEQgQ1BD0EOgQ4BCAAAREyBEsEOgQ7BE4ERwQ1BD0EAQ8yBDoEOwROBEcEUQQ9BAEPUgAgADIEIABYAFkAIAABFRAE"+
        "NAQwBD8EQgQ4BDIEPQRLBDkEARskBDgEOgRBBDgEQAQ+BDIEMAQ9BD0ESwQ5BAE/IAAgACAAtwAgACAAIAAnBDAEQQRCBEwEIABABDAENAQ4BEMEQQQ+BDIEIABDBDwE"+
        "NQQ9BEwESAQ1BD0EMAQBHxIEOAQ9BEIEPgQyBD4ENQQsACAARgQ1BD0EQgRABAEjHQQwBDoEOwQ+BD0EPQQ+BDUELAAgAD0EMARHBDAEOwQ+BAEpEgQ1BEAEQgQ4BDoE"+
        "MAQ7BEwEPQQ+BDUELAAgAD0EMARHBDAEOwQ+BAErHwQ+BCAAQgRABDAENQQ6BEIEPgRABDgEOAQsACAAPQQwBEcEMAQ7BD4EARkgAFgAWQAgADIEIABNAEMAUwAgACAA"+
        "IAABDyAAIAAgALcAIAAgACAAAQkQBDIEQgQ+BAEfEgRLBDEEQAQwBD0EPgQgADIEQARDBEcEPQRDBE4EATdSAGEAbQBwACAAbwBuACAAUwBoAGEAcABlACAAIAAgALcA"+
        "IAAgACAAHQQwBDoEOwQ+BD0EIAABA7AAARcUBDsEOAQ9BDAEIABFBD4ENAQwBCAAARsgBDAENAQ4BEMEQQQgADIEOAQ9BEIEMAQgAAEjIAA8BDwEIAAgACAAtwAgACAA"+
        "IAAdBDAEOgQ7BD4EPQQgAAEfsAAgACAAIAC3ACAAIAAgABAENwQ4BDwEQwRCBCAAAQVTACAAACEgAD4EMQQvADwEOAQ9BCAAIAAgALcAIAAgACAARgAgAAEvIAA8BDwE"+
        "LwA8BDgEPQQgACAAIAC3ACAAIAAgAB0EMAQgADIERQQ+BDQENQQgAAEPIAA8BDwELwA8BDgEPQQBYyIEQAQwBDUEOgRCBD4EQAQ4BE8EIAA/BEAEPgQyBDUEQAQ1BD0E"+
        "MAQuACAAFAQ+BD8EQwRBBDoEOAQgADIEPQRDBEIEQARMBCAAOAQgAD0EMARABEMENgRDBCAAPwQ+BCAAAQkgADwEPAQuAAGAxx8EQAQ+BDMEQAQwBDwEPAQ9BD4EMwQ+"+
        "BCAAQQQ+BEUEQAQwBD0ENQQ9BDgETwQgADQENQRCBDAEOwQ4BCAAPQQ1BEIELgAgAB8EPgRBBDsENQQgADgENwQ8BDUEPQQ1BD0EOAQ5BCAAPwRABD4EMgQ1BEAETARC"+
        "BDUEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADgEIAA3BDAEPwRDBEEEQgQ4BEIENQQgAEcAZQBuAGUAcgBhAHQAZQAuAAGA4x8ENQRABDUENAQgADIE"+
        "SwQyBD4ENAQ+BDwEIAAjBB8EIAA/BEAEPgQyBDUEQARMBEIENQQgADIEIABOAFgAIABBBEoEUQQ8BCAAPAQwBEIENQRABDgEMAQ7BDAELAAgAD4EQQRCBDAEQgQ6BDgE"+
        "LAAgAD8ENQRABDUERQQ+BDQESwQgADgEIABBBEIEPgQ7BDoEPQQ+BDIENQQ9BDgETwQgAEEEIAA0BDUEQgQwBDsETAROBCwAIAA+BD8EQAQwBDIEOgQ+BDkEIAA4BCAA"+
        "PgRBBD0EMARBBEIEOgQ+BDkELgABWx8EMARABDAEPAQ1BEIEQARLBCAAVgAxAC4AMAA2ACAANwQwBDQEMAROBEIEQQRPBCAAMgQgAEEEMAQ8BD4EOQQgAD4EPwQ1BEAE"+
        "MARGBDgEOAQgAE4AWAAuAAEhHgQxBD0EPgQyBDgEQgQ1BCAAQAQwBEEERwRRBEIELgABLxIESwQxBDUEQAQ4BEIENQQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQA"+
        "LgABFR8EMARABDAEPAQ1BEIEQARLBCAAAQcgALcAIAABbSEEPQQ4BDwEOARCBDUEIAAxBDsEPgQ6BDgEQAQ+BDIEOgRDBCAAPwRDBEIEOAQgADIEIABOAFgALAAgAEcE"+
        "QgQ+BDEESwQgADgENwQ8BDUEPQQ4BEIETAQgAD4EPwQ1BEAEMARGBDgETgQuAAFhHwRABD4EMgQ1BEAETARCBDUEIABCBDgEPwQgAD4EPwQ1BEAEMARGBDgEOAQgADgE"+
        "IAA1BFEEIABABD4ENAQ4BEIENQQ7BEwEQQQ6BDgENQQgADMEQARDBD8EPwRLBC4AAXMSBCAAPgQ/BDUEQAQwBEYEOAQ4BCAAPgRCBEEEQwRCBEEEQgQyBEMENQRCBCAA"+
        "UABvAHMAdABUAG8AbwBsAFAAYQB0AGgARQB4AGkAdAAgAFEATQBfAFMAUABJAFIAQQBMAF8AUABMAEEATgBBAFIALgABEUcAZQBuAGUAcgBhAHQAZQAANU4AWAAgAD0E"+
        "NQQgAD8EPgQ0BEIEMgQ1BEAENAQ4BDsEIAA/BDUEQAQ1BEEERwRRBEIELgABHycEQgQ1BD0EOAQ1BCAANAQyBDgENgQ1BD0EOAQ5BAElHwRABD4EMgQ1BEAEOgQwBCAA"+
        "NwQwBDIENQRABEgENQQ9BDAEAVceBEIEOgQwBEIEIAA9BDUEIAA/BD4ENARCBDIENQRABDYENARRBD0ELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAANAQ1BEAENQQyBD4E"+
        "IABDAEEATQAuAAEnGAQ3BDwENQQ9BDUEPQQ4BE8EIAA+BEIEPAQ1BD0ENQQ9BEsELgABQx8EQAQ+BDIENQRABEwEQgQ1BCAAQAQ1BDcEQwQ7BEwEQgQwBEIEIAA+BEIE"+
        "PAQ1BD0ESwQgADIEIABDAEEATQAuAAEhHwRABD4EMgQ1BEAEOgQwBCAAQwRBBDsEPgQyBDgEOQQBG1EATQBfAFMAUABfAFYARQBSAFMASQBPAE4AAA1RAE0AXwBTAFAA"+
        "XwAAJx8EQAQ+BDIENQRABEwEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABCAAAQ9WAEUAUgBTAEkATwBOAACApRIESwQ0BDUEOwQ4BEIENQQgAFMAUABJAFIAQQBMAF8AUABP"+
        "AEMASwBFAFQAIAAyBCAAPQQwBDIEOAQzBDAEQgQ+BEAENQQgADgEIAA3BDAEPwRDBEEEQgQ4BEIENQQgAE4AWABfAFMAcABpAHIAYQBsAF8AUABvAGMAawBlAHQALgBj"+
        "AHMAIAA0BDsETwQgAD0EMARBBEIEQAQ+BDkEOgQ4BC4AAQlNAE8ARABFAAALRQBOAFQAUgBZAAALQwBMAEkATQBCAAALRgBJAFgARQBEAAANRgBJAE4ASQBTAEgAAAdQ"+
        "AEMAVAAACVMAVABFAFAAAAtEAEUAUABUAEgAAAVEAFoAAA1CAE8AVABUAE8ATQAACVMASQBEAEUAAAlGAEUARQBEAAANUABMAFUATgBHAEUAAAlTAEEARgBFAAALQgBM"+
        "AEUATgBEAAALQQBOAEcATABFAAADUgAAB1IAVQBOAAAFQQBaAAANTQBBAE4AVQBBAEwAAANYAAADWQAAFU8AVgBFAFIAUgBJAEQARQBfAFoAAAtGAEwATwBPAFIAAAUN"+
        "AAoAAAMKAAANFAQ9BD4EIABaACAAAR8gACAAIAC3ACAAIAAgABIERQQ+BDQEIABYAFkAIAABFRMENQQ+BDwENQRCBEAEOARPBCAAARU9BDUEIAAyBEsEMQRABDAEPQQw"+
        "BAEbIAAgACAAtwAgACAAIAAkBEAENQQ3BDAEIAABERMEOwRDBDEEOAQ9BDAEIAABGyAAIAAgALcAIAAgACAAKAQwBDMEIABaACAAARUgACAAIAC3ACAAIAAgAFgAWQAg"+
        "AAEHIAA8BDwEAQclACAARAAAEyAAIAAgALcAIAAgACAAUgAgAAEREgQ4BD0EQgQ+BDIEPgQ1BAETHQQwBDoEOwQ+BD0EPQQ+BDUEARkSBDUEQARCBDgEOgQwBDsETAQ9"+
        "BD4ENQQBHyAAIAAgALcAIAAgACAAUgAgADIEOAQ9BEIEMAQgAAEZIAAgACAAtwAgACAAIAAjBDMEPgQ7BCAAARsgACAAIAC3ACAAIAAgABQEOwQ4BD0EMAQgAAEdIAAg"+
        "ACAAtwAgACAAIAAQBDcEOAQ8BEMEQgQgAAE7HQQwBEEEQgRABD4EOQRCBDUEIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUACAAMgQgAE4AWAAuAAEdMAAuACMAIwAj"+
        "ACMAIwAjACMAIwAjACMAIwAjAABHHQQwBDcEPQQwBEcETARCBDUEIAAzBEAEQwQ/BD8ESwQgADQEOwRPBCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAEzHQQw"+
        "BDcEPQQwBEcETARCBDUEIAA6BD4EPQRGBDUEMgRDBE4EIABEBEAENQQ3BEMELgABQx0ENQQgAEMENAQwBDsEPgRBBEwEIABBBD4ENwQ0BDAEQgRMBCAATQQ7BDUEPAQ1"+
        "BD0EQgRLBCAAPgQ6BD0EMAQuAAEJRQBEAEkAVAAAKx4ESAQ4BDEEOgQwBCAATQQ7BDUEPAQ1BD0EQgQwBCAAPgQ6BD0EMAQgAAENUwBUAEEAVABJAEMAAA1CAFUAVABU"+
        "AE8ATgAAEUMATwBNAEIATwBCAE8AWAAALRIESwQxBDUEQAQ4BEIENQQgADMEQARDBD8EPwRDBCAAQQQgAE0AQwBTACYgAQPYAAEHIAAgACAAADsdBDUEIAA+BD8EQAQ1"+
        "BDQENQQ7BFEEPQQgAEAEMAQxBD4ERwQ4BDkEIAA8BD4EPQQ4BEIEPgRABC4AARFTAGUAZwBvAGUAIABVAEkAAB0aBD4EPwQ4BEAEPgQyBDAEQgRMBCAAMgRBBFEEAQ8X"+
        "BDAEOgRABEsEQgRMBAEtEwQ1BD4EPAQ1BEIEQAQ4BE8EIAA4BCAAOAQ9BEEEQgRABEMEPAQ1BD0EQgQBFRQEPQQ+BCAAWgAsACAATQBDAFMAASdGAGwAbwBvAHIAIAC3"+
        "ACAAWgAgADQEPQQwBCAAMgQgAE0AQwBTAAEdEgQ1BEAERQQgAD8EPgQgAEIEPgRHBDoENQQmIAETHwRABD4EMwRABDAEPAQ8BDAEAQscBDUEQgQ+BDQEAR8TBDUEPgQ8"+
        "BDUEQgRABDgETwQgALcAIABNAEMAUwABCyQEQAQ1BDcEMAQBG1MAcABpAHIAYQBsACAAUABvAGMAawBlAHQAACtDAHUAdAAgAFAAYQB0AHQAZQByAG4AIAC3ACAAQQQ/"+
        "BDgEQAQwBDsETAQBKVMAcABpAHIAYQBsACAAUABvAGMAawBlAHQAIAC3ACAAEAQyBEIEPgQBHRoEQARDBDMEIAC3ACAAEARABEUEOAQ8BDUENAQBLxoEMgQwBDQEQAQw"+
        "BEIEIAAvACAAPwRABE8EPAQ+BEMEMwQ+BDsETAQ9BDgEOgQBLx8EPgQgADoEPgQ9BEIEQwRABEMEIABBBCAAPgRBBEIEQAQ+BDIEOgQwBDwEOAQBGSQEQAQ1BDcENQRA"+
        "BD4EMgQwBD0EOAQ1BAENKAQwBDMEIABYAFkAAQUyADUAAA8VBDQEOAQ9BDgERgRLBAEFPAQ8BAEXEwQ7BEMEMQQ4BD0EMAQsACAAPAQ8BAETKAQwBDMEIABaACwAIAA8"+
        "BDwEAQMxAAAVUgAgADIEIABYAFkALAAgADwEPAQBAzMAABUhBDoEQARDBDMEOwQ1BD0EOARPBAEVEAQ0BDAEPwRCBDgEMgQ9BEsENQQBGyQEOAQ6BEEEOARABD4EMgQw"+
        "BD0EPQRLBDUEAScXBDAENwQ+BEAEIAA9BDAENAQgAEIENQQ7BD4EPAQsACAAPAQ8BAEFMQAwAAAVIQRCBDUEPQQ6BDAELAAgADwEPAQBAzAAAA8UBD0EPgQsACAAPAQ8"+
        "BAEpHgQxBEUEPgQ0BCAAQQRCBDUEPQQ6BDgEIAAyBCAAOgQ+BD0ERgQ1BAEjEgRABDUENwQwBD0EOAQ1BCAAOAQgAEAENQQ2BDgEPARLBAEZIgQ4BD8EIAAyBEAENQQ3"+
        "BDAEPQQ4BE8EASUdBDAEOgQ7BD4EPQQ9BD4ENQQgALcAIAA3BDgEMwQ3BDAEMwQBGVgAWQAgADIEIABNAEMAUwAsACAAPAQ8BAEXIgQ+BEcEOgQwBCAAMgQgAE4AWAAm"+
        "IAEXUgAgADIEOAQ9BEIEMAQsACAAPAQ8BAEDMgAAEx0EMAQ6BDsEPgQ9BCwAIACwAAETFAQ7BDgEPQQwBCwAIAA8BDwEAQM2AAATEAQ3BDgEPARDBEIELAAgALAAARNT"+
        "ACwAIAA+BDEELwA8BDgEPQQBE0YALAAgADwEPAQvADwEOAQ9BAEfRgAgADIERQQ+BDQEMAQsACAAPAQ8BC8APAQ4BD0EAR8iBEAEMAQ1BDoEQgQ+BEAEOARPBCAAMgQg"+
        "AFgAWQABdSEEOAQ9BDgEOQQgABQgIAA/BEMEQgRMBCAARgQ1BD0EQgRABDAEIAAgACAAIAAgACAAtwAgACAAIAAgACAAIAAeBEAEMAQ9BDYENQQyBEsEOQQgABQgIAAy"+
        "BEUEPgQ0BCAAOAQgAD4EQQRCBDAEQgQ+BDoEAYCBEgQgAD4EOgQ9BDUEIABOAFgAIAA+BEEEQgQwBDIETARCBDUEIABGAG8AbABsAG8AdwAgAFAAYQByAHQAIAA4BCAA"+
        "RgBsAG8AbwByACAATwBuAGwAeQAuACAAKAQwBDMEIAA3BDAENAQwBFEEQgRBBE8EIAA3BDQENQRBBEwELgABDR4EQgRHBFEEQgQmIAEVIAQwBEEEQQRHBDgEQgQwBEIE"+
        "TAQBFx8ENQRABDUEQQRHBDgEQgQwBEIETAQBIx8EPgRBBEIEQAQ+BDgEQgRMBCAAQQQ/BDgEQAQwBDsETAQBEyEEPgRFBEAEMAQ9BDgEQgRMBAENHgRCBDwENQQ9BDAE"+
        "AR8dBDAERwQwBDsEPgQgADIEQAQ1BDcEMAQ9BDgETwQBFyYENQQ9BEIEQAQgADIEOAQ9BEIEMAQBDSAAtwAgAE0AQwBTAAEPIAC3ACAAEAQyBEIEPgQBExoEPgQ9BEIE"+
        "QwRABD4EMgQgAAEhIAAgACAAtwAgACAAIABaACAAMwRABDAEPQQ4BEYEIAABLSAEMAQ3BD0ESwQ1BCAAQQQ/BD4EQQQ+BDEESwQgADcEMAQ0BDAEPQQ4BE8EASEfBDsE"+
        "PgRBBDoEPgRBBEIETAQgADcEMAQ0BDAEPQQwBAEbEAQyBEIEPgQ/BDsEPgRBBDoEPgRBBEIETAQBSRIESwRBBD4EQgRDBCAANAQ9BDAEIAA3BDAENAQwBFEEQgQgAEYA"+
        "bABvAG8AcgAgADIEIAA+BD8ENQRABDAERgQ4BDgELgAgAAFrqwAUBD0EPgQgAFoAuwAgAD8EPgQgAEMEPAQ+BDsERwQwBD0EOAROBCAAQQQ+BDIEPwQwBDQEMAQ1BEIE"+
        "IABBBCAAPwQ7BD4EQQQ6BD4EQQRCBEwETgQgADoEPgQ9BEIEQwRABDAELgAgAAGAuSMEOgQwBDYEOARCBDUEIAA+BDEENQQgADoEPgQ+BEAENAQ4BD0EMARCBEsEIAAy"+
        "BEUEPgQ0BDAEIAAyBCAATQBDAFMAIAA4BDsEOAQgAD4EQQRCBDAEMgRMBEIENQQgAD4EMQQ1BCAAPwRDBEEEQgRLBDwEOAQuACAAEAQ3BDgEPARDBEIEIAA+BEIEQQRH"+
        "BDgEQgRLBDIEMAQ1BEIEQQRPBCAAPgRCBCAAKwBYACAATQBDAFMALgABgRsUBDsETwQgAD8EOwQ+BEEEOgQ+BDMEPgQgADQEPQQwBCAAOAQgADIENQRABEIEOAQ6BDAE"+
        "OwRMBD0ESwRFBCAAQQRCBDUEPQQ+BDoELgAgABIEQQQ1BCAAMgQ9BEMEQgRABDUEPQQ9BDgENQQgADMEQAQwBD0EOARGBEsEIAA4BEEEOgQ7BE4ERwQwBE4EQgRBBE8E"+
        "LgAgAB8ENQRABDUENAQgADIESwQyBD4ENAQ+BDwEIAAjBB8EIAA/BEAEPgQyBDUEQARMBEIENQQgADcEMAQzBD4EQgQ+BDIEOgRDBCwAIAA4BD0EQQRCBEAEQwQ8BDUE"+
        "PQRCBCAAOAQgAD4EQQQ9BDAEQQRCBDoEQwQgADIEIABOAFgALgABIRcEMAQ/BD4EOwQ9BDgEQgQ1BCAAPwQ+BDsENQQgAKsAAQW7AC4AAVEhBD0EMARHBDAEOwQwBCAA"+
        "MgRLBDEENQRABDgEQgQ1BCAAMwRABEMEPwQ/BEMEIAAzBDUEPgQ8BDUEQgRABDgEOAQgAEEEIABNAEMAUwAuAAELFAQ9BD4EIABaAAEhHwRABD4EMgQ1BEAETARCBDUE"+
        "IABaACAANAQ9BDAELgABDxMEOwRDBDEEOAQ9BDAEAQsoBDAEMwQgAFoAAQsXBDAENwQ+BEAEARdSACAAPwQ1BEAENQRFBD4ENAQ+BDIEAQ0hBEIENQQ9BDoEMAQBBxQE"+
        "PQQ+BAEPUgAgADIEOAQ9BEIEMAQBDR0EMAQ6BDsEPgQ9BAELFAQ7BDgEPQQwBAENEAQ3BDgEPARDBEIEAQ8eBDEEPgRABD4EQgRLBAENHwQ+BDQEMARHBDAEARkfBD4E"+
        "NAQwBEcEMAQgADIERQQ+BDQEMAQBD1gAIAAyBEUEPgQ0BDAEAQ9ZACAAMgRFBD4ENAQwBAFDHwRABD4EMgQ1BEAETARCBDUEIAA6BD4EPgRABDQEOAQ9BDAEQgRLBCAA"+
        "MgRFBD4ENAQwBCAAWAAgADgEIABZAC4AASUgBDAEQQRHBFEEQgQgAEIEQAQwBDUEOgRCBD4EQAQ4BDgEJiABLR8EPgQgADoEPgQ9BEIEQwRABEMEIAC3ACAAQwRHBDAE"+
        "QQRCBDoEPgQyBCAAARsgACAAIAC3ACAAIAAgACEEOwQ+BFEEMgQgAAEVEgRFBD4ENAQgAFgAWQAgACAAIAABGyAAIAAgALcAIAAgACAAFAQ9BD4EIABaACAAAQ8oBDAE"+
        "MwQgAFgAWQAgAAEZIAA8BDwEIAAgACAAIAC3ACAAIAAgACAAARMgADQEMgQ4BDYENQQ9BDgEOQQBex4EQQQ1BDIEPgQ5BCAAMgRFBD4ENAQgAEIEQAQ1BDEEQwQ1BEIE"+
        "IAA/BD4ENARFBD4ENARPBEkENQQ5BCAARARABDUENwRLBCAAOAQ7BDgEIAAzBD4EQgQ+BDIEPgQzBD4EIAA+BEIEMgQ1BEAEQQRCBDgETwQuACAAATUnBDAEQQRCBEwE"+
        "IABABDAENAQ4BEMEQQQ+BDIEIABDBDwENQQ9BEwESAQ1BD0EMAQuACAAAT0oBDAEMwQgAD4EMwRABDAEPQQ4BEcENQQ9BCAANAQ7BE8EIAA/BDUEQAQ1BDoEQARLBEIE"+
        "OARPBC4AIAABPxIEPgQ3BDwEPgQ2BDUEPQQgAD4EQQRCBDAEQgQ+BDoEIAAyBDQEPgQ7BEwEIABBBEIENQQ9BDoEOAQuACAAAVUhBD4ERQRABDAEPQQ4BEIENQQgAD8E"+
        "MARABDAEPAQ1BEIEQARLBCAAOAQgADIESwQ/BD4EOwQ9BDgEQgQ1BCAARwBlAG4AZQByAGEAdABlAC4AIAABcR8EQAQ+BDIENQRABEwEQgQ1BCAAMgQgAE4AWAAgAEEE"+
        "SgRRBDwEIAA8BDAEQgQ1BEAEOAQwBDsEMAQgADgEIAA+BEIEQQRDBEIEQQRCBDIEOAQ1BCAAQQRCBD4EOwQ6BD0EPgQyBDUEPQQ4BDkELgABQx0ENQQgAEMENAQwBDsE"+
        "PgRBBEwEIAA+BEIEPgQxBEAEMAQ3BDgEQgRMBCAAQgRABDAENQQ6BEIEPgRABDgETgQuAAFJHwRABD4EMgQ1BEAETARCBDUEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEA"+
        "cgBpAGUAcwAgADIEIAA+BD8ENQRABDAERgQ4BDgEAR0gABQgIAAUBDgEMAQzBD0EPgRBBEIEOAQ6BDAEATUfBEAEPgQyBDUEQARMBEIENQQgAFAAYQByAHQAIABCAG8A"+
        "dQBuAGQAYQByAGkAZQBzAC4AATkfBEAEPgQyBDUEQAQ6BDAEIAA/BDAEQAQwBDwENQRCBEAEPgQyBCAAOAQgAEAEMARBBEcEUQRCBAE/HgQ6BD0EPgQgAFcAaQBuAGQA"+
        "bwB3AHMAIAA9BDUEIAA+BEIEOgRABEsEOwQ+BEEETAQuACAAGgQ+BDQEIAABPx0ENQQgAEMENAQwBDsEPgRBBEwEIAA/BD4EOgQwBDcEMARCBEwEIAA/BEMEQgRMBCAA"+
        "MgQgAE4AWAAuACAAAS8jBDoEMAQ2BDgEQgQ1BCAAPQQwBEcEMAQ7BD4EIAAyBEAENQQ3BDAEPQQ4BE8EAUEjBDoEMAQ2BDgEQgQ1BCAARgQ1BD0EQgRABCAAMgQ4BD0E"+
        "QgQ+BDIEPgQzBD4EIAAyBEAENQQ3BDAEPQQ4BE8EAVMjBDoEMAQ2BDgEQgQ1BCAAQgQ+BEcEOgRDBCAAPQQwBCAAMgQ1BEAERQQ9BDUEPAQgAEMEQAQ+BDIEPQQ1BCAA"+
        "NwQwBDMEPgRCBD4EMgQ6BDgEAVMSBDUEQARFBCAANAQ+BDsENgQ1BD0EIAA9BDAERQQ+BDQEOARCBEwEQQRPBCAAMgRLBEgENQQgADQEPQQwBCAAPwQ+BCAAWgAgAE0A"+
        "QwBTAC4AAREwAC4AIwAjACMAIwAjACMAABcSBEsEMQQ+BEAEIAAyBEUEPgQ0BDAEARcSBEsEMQQ+BEAEIAAyBDUEQARFBDAEARkgABQgIAAgBDUENwRDBDsETARCBDAE"+
        "QgQBEyAAFCAgAB4ESAQ4BDEEOgQwBAEPGgQ+BDQEIABOAFgAIAABLRIESwQxBD4EQAQgADIEIABOAFgAIAA3BDAEPQRPBEIELgAgABoEPgQ0BCAAAV1OAFgAIAA9BDUE"+
        "IAA/BD4ENARCBDIENQRABDQEOAQ7BCAAQQQ9BE8EQgQ4BDUEIAAxBDsEPgQ6BDgEQAQ+BDIEOgQ4BCAAOAQ9BEIENQRABEQENQQ5BEEEMAQuAAEHIAAUICAAAREgABQg"+
        "IAAiBD4ERwQ6BDAEAWUeBEIEOgRABD4EOQRCBDUEIAA8BDgEOwQ7BDgEPAQ1BEIEQAQ+BDIEQwROBCAAQwBBAE0ALQA0BDUEQgQwBDsETAQgADIEIABNAGEAbgB1AGYA"+
        "YQBjAHQAdQByAGkAbgBnAC4AAUUdBDUEQgQgADAEOgRCBDgEMgQ9BD4EOQQgAD4EPwQ1BEAEMARGBDgEOAQgAFAATABBAE4AQQBSAF8ATQBJAEwATAAuAAFlHQQ1BCAA"+
        "PQQwBDkENAQ1BD0EIAA/BEAEOAQ3BD0EMAQ6BCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuACAAHwRABD4EMgQ1BEAETARCBDUEIABIBDAEMQQ7BD4EPQQuAAFh"+
        "UwBwAGkAcgBhAGwAIABQAG8AYwBrAGUAdAAgAHwAIABMAGUAZwBhAGMAeQAgAHAAYQByAGEAbQBlAHQAZQByAHMAIABWADEALgAwADQALQBWADEALgAwADUAIAB8ACAA"+
        "AS1TAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0ACAAVgAxAC4AMAA2ACAAfAAgAAAVIAB8ACAATABhAHkAZQByAHMAIAAAEyAAfAAgAE0AbwB2AGUAcwAgAABzUwBQAEkA"+
        "UgBBAEwAXwBQAE8AQwBLAEUAVAAuACAAIAQwBEEERwRRBEIEIAA9BDUEIAA/BD4ENARCBDIENQRABDYENARRBD0ELgAgABIESwQyBD4ENAQ4BEIETAQgACMEHwQgAD0E"+
        "NQQ7BEwENwRPBC4AAYDZIAAUBDIEOAQ2BDUEPQQ4BDkEIAA9BDUEQgQuACAAGARBBD8EQAQwBDIETARCBDUEIAA/BDAEQAQwBDwENQRCBEAESwQgADgEIAA/BD4EMgRC"+
        "BD4EQAQ4BEIENQQgAEcAZQBuAGUAcgBhAHQAZQAuACAAIQRCBDAEQgRDBEEEIABSAGUAcABvAHMAdAAgADwEPgQ2BDUEQgQgAEEEPgRFBEAEMAQ9BE8EQgRMBEEETwQg"+
        "ADgEIAA0BDsETwQgAD8EQwRBBEIEPgQzBD4EIAA/BEMEQgQ4BC4AATUgAB0ENQQgAEMENAQwBDsEPgRBBEwEIAA+BEcEOARBBEIEOARCBEwEIAA/BEMEQgRMBC4AAVMd"+
        "BEMENgQ9BDAEIAA+BD8ENQRABDAERgQ4BE8EIABRAE0AXwBTAFAASQBSAEEATAAgAJIhIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUAC4AAU0UBDsETwQgAD8EMARA"+
        "BDAEPAQ1BEIEQAQ+BDIEIAA+BEIEOgRABD4EOQRCBDUEIAA+BD8ENQRABDAERgQ4BE4EIAAyBCAATgBYAC4AAYCzUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuACAA"+
        "HwRABD4EMgQ1BEAETARCBDUEIABBBEIEMARCBEMEQQQgAD4EPwQ1BEAEMARGBDgEOAQuACAAHwRABDgEIABSAGUAZwBlAG4AIABBBEIEMARABEsEOQQgAD8EQwRCBEwE"+
        "IAA9BDUEPwRABDgEMwQ+BDQENQQ9BCAANAQ7BE8EIAAyBEsEMgQ+BDQEMAQgACMEHwQuAAFPIQQ/BDgEQAQwBDsETAQ9BDAETwQgAD4EMQRABDAEMQQ+BEIEOgQwBCAA"+
        "OgQwBEAEPAQwBD0EMAQgABQgIABWADEALgAwADYAIAAUICAAATlZAG4AawBnAFEARgBSAHYAYgBuAGwAZgBSAG0AOQA0AGUASABnAGcASwBGAFIASABLAFEAPQA9AAAA"+
        "F9zluvR8a0GgO8twBYaGegAIt3pcVhk04IkCBg0FIAIBDQ0IAAIRCBEIEQgHAAIRCBEIDQMgAA0EIAARCAUgAQ0RCAUAAREIDQMgAA4DKAANAgYIAgYCBwYVEREBEQgD"+
        "IAAIAyAAAQMoAAgDBhEIByACAREIEQgGIAICERANBAYdERADBhIUBSABAREICSABARUSFQEREAggAwEdERAICAYgAg0RCA0FIAECEQgHIAMCERANDQggAwIRCBEIDQsG"+
        "FRIVARUSFQERCA0gAQEVEhUBFRIVAREICSABARUSFQERCAkAAQ0VEhUBEQgIIAMBEQgRCAgMIAMBEQgNFRIZAREIAwYdDQMGHQgHIAMBEhQNDQUgAREICAkgAxEIEQgN"+
        "EQgGIAIIEQgNDSADFRIVAREIEQgRCA0MAAMBFRIdAggSJAgIBiACEQgIDQ4gAhUSFQEVEhUBEQgNAgwgAxUSFQERCBIUDQ0EIAEBCAgYLURU+yEZQAMGEhgDBhIMBwYV"+
        "EhUBERwDBhIgByACARIYEgwHIAICEQgRHAkgARUSFQEREA0GIAIRCA0NDiABFRIVAREIFRIVAREICiACARUSFQERCAINAAMIFRIVAREIEQgQDQ8AAhUSFQERCBUSFQER"+
        "CAgVIAMVEhUBEQgVEhUBEQgVEhUBEQgNBCgAEQgDBhIhAwYSJQ4AAxUSFQESLBIpES0SMQIGDoHUEgQgAFMAcABlAGMAaQBmAHkAIABQAGEAcgB0ACAAQgBvAHUAbgBk"+
        "AGEAcgBpAGUAcwAgADIESwQxBDUEQAQ4BEIENQQgADIENQRABEUEPQQ4BDUEIAA6BEAEPgQ8BDoEOAQgADoEMARABDwEMAQ9BDAEIAA4BCAAPgRBBEIEQAQ+BDIEOgQ+"+
        "BDIEIAA4BDsEOAQgADMEQAQwBD0ETAQgADQEPQQwBCAAQQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBE4EIAAzBEAEMAQ9BDgERgQgAD0EMAQgADIESwRBBD4EQgQ1BCAAMgQ1"+
        "BEAERQQwBC4AIAAUBDsETwQgAD0EMARABEMENgQ9BD4EMwQ+BCAAOgQ+BD0EQgRDBEAEMAQgAE0AYQB0AGUAcgBpAGEAbAAgAFMAaQBkAGUAIAA9ACAASQBuAHMAaQBk"+
        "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"+
        "AAAAAEgAAABYwAEAVAIAAAAAAAAAAAAAVAI0AAAAVgBTAF8AVgBFAFIAUwBJAE8ATgBfAEkATgBGAE8AAAAAAL0E7/4AAAEAAAAAAAAAAAAAAAAAAAAAAD8AAAAAAAAA"+
        "BAAAAAIAAAAAAAAAAAAAAAAAAABEAAAAAQBWAGEAcgBGAGkAbABlAEkAbgBmAG8AAAAAACQABAAAAFQAcgBhAG4AcwBsAGEAdABpAG8AbgAAAAAAAACwBLQBAAABAFMA"+
        "dAByAGkAbgBnAEYAaQBsAGUASQBuAGYAbwAAAJABAAABADAAMAAwADAAMAA0AGIAMAAAACwAAgABAEYAaQBsAGUARABlAHMAYwByAGkAcAB0AGkAbwBuAAAAAAAgAAAA"+
        "MAAIAAEARgBpAGwAZQBWAGUAcgBzAGkAbwBuAAAAAAAwAC4AMAAuADAALgAwAAAAQAAQAAEASQBuAHQAZQByAG4AYQBsAE4AYQBtAGUAAABRAE0AUwBwAGkAcgBhAGwA"+
        "MQAwADYALgBkAGwAbAAAACgAAgABAEwAZQBnAGEAbABDAG8AcAB5AHIAaQBnAGgAdAAAACAAAABIABAAAQBPAHIAaQBnAGkAbgBhAGwARgBpAGwAZQBuAGEAbQBlAAAA"+
        "UQBNAFMAcABpAHIAYQBsADEAMAA2AC4AZABsAGwAAAA0AAgAAQBQAHIAbwBkAHUAYwB0AFYAZQByAHMAaQBvAG4AAAAwAC4AMAAuADAALgAwAAAAOAAIAAEAQQBzAHMA"+
        "ZQBtAGIAbAB5ACAAVgBlAHIAcwBpAG8AbgAAADAALgAwAC4AMAAuADAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AKABAAwAAACAOwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
}
#endif
