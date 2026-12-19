// NX_Spiral_Pocket — Спиральная обработка карманов · V1.07
// SCRIPT_VERSION: V1.07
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
    public const string Guide="В Specify Part Boundaries выберите верхние кромки кармана и островков или грань дна с плоскостью границ на высоте верха. Для внешней кромки можно оставить Tool Side = Inside. Внутренние контуры исключаются. Оставьте Blank Boundaries пустыми. Дно укажите через Specify Floor.";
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
        // In a closed NX set Tool Side = Inside is UF material_side = OutRight.
        // The side flag drives native PLANAR_MILL. Pocket extent comes from the
        // unique outer loop and its holes. Never change an existing boundary here.
        Topology(loops);
        if(old)Floor=BoundaryZ;else UseFloor(op);
        foreach(Tag tag in bodies){
            double[] box=new double[6];uf.Modl.AskBoundingBox(tag,box);
            for(int i=0;i<8;i++)BodyTop=Math.Max(BodyTop,Height(new Point3d(box[(i&1)*3],box[1+((i>>1)&1)*3],box[2+((i>>2)&1)*3])));
        }
        return new SPShape(loops);
    }
}
// V1.06+ uses operation parameters on each Generate. Do not commit a builder in posttp.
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
            throw new Exception("Это операция из старого шаблона без настроек. Создайте SPIRAL_POCKET из QM_SPIRAL V1.07 и укажите параметры в NX.");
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
        if(Native(op))throw new Exception("Параметры V1.07 задаются в самой операции NX.");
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
    public const string SCRIPT_VERSION="V1.07";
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
                // The exit replaces native moves after Follow Part. The spiral
                // always stays inside the outer loop and excludes inner loops.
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
        string dll=System.IO.Path.Combine(dir,"QMSpiral107.dll"),prt=System.IO.Path.Combine(dir,Template+".prt");
        string prior=Environment.GetEnvironmentVariable(Variable);
        if(!string.IsNullOrEmpty(prior)&&!string.Equals(prior,dll,StringComparison.OrdinalIgnoreCase))
            throw new Exception("В сессии уже задан другой путь "+Variable+". Проверьте версию и перезапустите NX.");
        if(Active(s)&&string.IsNullOrEmpty(prior))throw new Exception("В этой сессии уже подключён другой QM_SPIRAL. Сохраните работу, перезапустите NX и запустите журнал V1.07 до создания операции.");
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
    internal const string Hash="045C8767247B4170B98280A3D1FC2DBBF72965B578EB126A26997C53F585792B";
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
        "BgCtAukEBgDwBUQAUYD2BQoABgDUBAEFBgADBu0BBgALBu0BBgASBu0BBgAXBgUFBgAcBgkFBgAiBg0FBgAnBgQCBgCLAgoABgAsBhEFBgBiBkAFBgBsBkQAAQDmBgQC"+
        "AQDsBgQCUYASBwQCBgDGAmkBBgCyBEAFBgBsBkQAUYCpAgQCUYAwBwQCUYAyB9wFMQA+B+QFEQDxCEEAEQD1CEEAEQD7CEEAEQAACUEAAQAHCQEFAQAMCcMGAQAUCUQA"+
        "AQAbCUQAAwAiCccGAQAsCcsGAQAyCQkFAQA4CWUBAQA+CccGAQBHCdMGAQBKCdsGAQBRCeMGAQBZCesGAQBgCfgGAQBqCeQFAQBwCeQFAQB1CeQFAQB8CeQFAQCBCeQF"+
        "AQCGCeQFAQCMCeQFAQCSCQoAAQCYCUQAAQCeCUQAAQClCUQAAQCpCQQCAQC5Cf8GAQDBCQQCAQDICQQCAQDQCQQCBgDPCkEABgDRCkEABgA6AkEABgDaAkEABgA8AkEA"+
        "BgDTCkEABgDVCtwFBgDaCtwFBgDdCtwFBgDjCtwFBgDqCtwFBgDwCuQFBgD2CuQFBgD5CuIHBgD+CuQFBgADC0EABgAGC+IHBgANC+IHBgASC9wFVoAYCwQCNgAnCwQC"+
        "BgDPCkQABgCPEEQABgCSEA0FBgCVC1sABgC7ENQKBgD1AlsABgCbC1sABgCSEA0FBgDyEOoKBgACEQoABgCIGgoABgCRGgoABgCVGjkQBgCcGkEQBgAIDMMGBgAOI+IH"+
        "BgDaAnMABgARIwoABgCBDLkUBgAmI8sUBgCoDc8UBgBPDgQCBgCdJAkWBgC9JA4WBgDBJBMWBgDFJEEABgCVC/IAUCAAAAAAhhj5AA0AAQBgIAAAAACWCP8AEwADAIUg"+
        "AAAAAJYICwETAAUAqiAAAAAAlggaARwABwDDIAAAAACGCCYBJAAJAOAgAAAAAIYILwEkAAkA8CAAAAAAhgA3ASgACQAxIQAAAACGADwBKAAJAEUhAAAAAIYAQQEtAAkA"+
        "ZCEAAAAAhgBFAS0ACgCDIQAAAACWAEsBMwALAJYhAAAAAMYATwE5AAwAwiEAAAAAhgj2ASQADADbIQAAAACGCAACTwAMAAQiAAAAAIYACwJTAAwAmSQAAAAAhhj5AFMA"+
        "DACwJAAAAACGGPkAXwAMABQlAAAAAIYAKAItAA4AlCUAAAAAhgArAmcADwBkJwAAAACBAEoCdwARANEnAAAAAIYY+QB9ABIAfCgAAAAAgRj5AIcAEwCMKQAAAACBAHQC"+
        "LQAWAAAqAAAAAIEAegKQABcAtCoAAAAAhgB/Ai0AGQDMKgAAAACGAIQClwAaANArAAAAAIYAiwItABsA7CsAAAAAgQArAp0AHADuLAAAAACGAJUCpQAfABAtAAAAAIYY"+
        "+QC6ACIAHDIAAAAAgQCyAsgAIwAoMwAAAACBALYCLQAkAPQzAAAAAJYAvwLSACUAbDQAAAAAhhj5AHcAJgCINAAAAACGGPkA3AAnAKA0AAAAAIYA1QLlACoABDYAAAAA"+
        "hhj5APoALQClNwAAAACBAAADAgEwANw3AAAAAIYAAwMIATEAYjgAAAAAhggNA08ANABsOAAAAACBABcDEgE0AEw5AAAAAIYAHAMZATYA5DsAAAAAkQAvAycBOQA0PAAA"+
        "AACBADQDNAE8AJg8AAAAAIYAOwM7AT4AfEAAAAAAhgBBA0oBQADLQAAAAACGAE4DVwFDAPlAAAAAAIYY+QBTAEQAD0EAAAAAgQi6AygARAAwQQAAAACGGPkAeQFEACxF"+
        "AAAAAIEAwwN3AEYAbEUAAAAAgQDIA9wARwCsRQAAAACBAMwDdwBKALxGAAAAAIEAzwOBAUsANEcAAAAAhgDVA4kBTQBYSAAAAACBANsDUwBOAARJAAAAAIEA5QNTAE4A"+
        "3EoAAAAAgQDsA5MBTgAoSwAAAACBAPIDUwBQAPBQAAAAAIEA/AOaAVAArFIAAAAAgQAFBKkBUQCYVQAAAACRAAsEtAFTAPBVAAAAAJEAEwTCAVYALFYAAAAAkQAaBMIB"+
        "WAAMVwAAAACBACEE0gFaABxbAAAAAIEAJwRTAF0AAF4AAAAAgQAyBFMAXQCwYgAAAACWANUC9QFdALtjAAAAAIYY+QBTAGAAw2MAAAAAlgBBATUEYAD0YwAAAACWAEUB"+
        "PQRiAGNkAAAAAIEAwARGBGQAo2QAAAAAhgDGBE0EZQDOZAAAAACGAMkEVARmAORkAAAAAIYA0ARaBGcAvGUAAAAAlgDZBGIEaQA0ZgAAAACWAOQEawRrABBnAAAAAIYA"+
        "6QR0BG0AHWcAAAAAkQAGBXkEbQA0ZwAAAACBAC0FfgRuADxqAAAAAIEAOwWJBHAAWGsAAAAAkQBEBY8EcQCobQAAAACGAE0FnQRyAER0AAAAAIYY+QBTAHMALGsAAAAA"+
        "kQD0EowNcwBMdAAAAACRAFgFeQR1AGF0AAAAAJEAeAWkBHYAoHQAAAAAkQCCAawEeQB0dQAAAACRAKMFtQR9ABx3AAAAAJEAiwK/BIAAHHgAAAAAkQCxAccEggDYeQAA"+
        "AACRABcC0QSFADR7AAAAAJYA5ATbBIgAzH4AAAAAhhj5AO0EiwD8fgAAAACWADIGGQWQACR/AAAAAJYAOgYgBZIAUH8AAAAAlgBBBiYFkwAwgAAAAACBAEsG7QSVAGaA"+
        "AAAAAIEAwwMuBZoAdIEAAAAAgQBQBjgFngA4gwAAAACGAFwGUwCiAPuHAAAAAJYAdAZHBaIAJYgAAAAAkQB7Bk0FowBMiAAAAACWALcBRwWkAFiIAAAAAJYAiQZHBaUA"+
        "fIgAAAAAlgCOBlMFpgD8iQAAAACRAJMGXAWoADCKAAAAAIYAlwZjBakAKI4AAAAAkQChBmgFqgD4jgAAAACRAMIGbwWsAAiPAAAAAJEAywZ1Ba0AaI8AAAAAlgDRBnwF"+
        "rwAAkAAAAACGANkGiQSwAGSSAAAAAIYA3waJBLEA+JYAAAAAhgD1BoIFsgBInQAAAACGAP0GiQSzAHCeAAAAAIYADAeHBbQAZKEAAAAAhhj5AFMAtgCNoQAAAACWABYH"+
        "RwW2AKShAAAAAJEAHgecBbcA/KEAAAAAkQAlB6MFuQA8ogAAAACWAOQEqwW8ALSkAAAAAIYAKweJBL4ADKcAAAAAhhj5AFMAvwAAAAAAgACRIEMH5wW/AAAAAACAAJEg"+
        "WwfxBcQAAAAAAIAAkSBlB/cFxgAAAAAAgACRIHUHBwbSAAAAAACAAJEgngcNBtQAAAAAAIAAkSCtBxUG1wAAAAAAgACRILoHHQbbAAAAAACAAJEgwwclBt8AAAAAAIAA"+
        "kSDQBysG4QAAAAAAgACRIN8HMgbkAAAAAACAAJEg7Ac3BuUAAAAAAIAAkSD+Bz0G5wAAAAAAgACRIA4IRQbpAAAAAACAAJEgIQhPBu0AAAAAAIAAkSAuCFoG9AAAAAAA"+
        "gACRIDcIYwb3AAAAAACAAJEgQQhuBvwAAAAAAIAAkSBHCHMG/QAAAAAAgACRIFEIeQb/AAAAAACAAJEgXwh/BgEBAAAAAIAAkSBrCJEGDwEAAAAAgACRIHwIlgYQAQAA"+
        "AACAAJEghggyBhMBAAAAAIAAkSCTCJ0GFAEAAAAAgACRIKAIeQYWAQAAAACAAJEgrQh5BhgBAAAAAIAAkSC3CHkGGgEAAAAAgACRIMcIowYcAQAAAACAAJEg0wiuBiAB"+
        "AAAAAIAAkSDcCLcGIwEUpwAAAACRAO0IvAYkASCnAAAAAIEY+QADBycBz6cAAAAAkwDbCQkHKQHgpwAAAACBAOIJEAcsASiqAAAAAIYY+QAXBy4BS60AAAAAkQDoCSAH"+
        "MQFgrQAAAACBAO8JJQcyAdStAAAAAIEAWQQsBzQBBK4AAAAAgQD5CTIHNQErrgAAAACBAP4JNwc2ATyuAAAAAIEAAQo8BzcBW64AAAAAgQAGCkMHOgFwrgAAAACBAOQE"+
        "SQc8AaiuAAAAAIEACgpOBz0BbK8AAAAAgQAQClsHRgGUrwAAAACBABYKYwdKAcCvAAAAAIEAGwpqB00B8K8AAAAAgQAiCnMHUgFMsAAAAACBACgKfQdYAdCxAAAAAIEA"+
        "LgpTAF4BAAAAAIAAkSAzCogHXgGMvAAAAACBAEAKjgdgAai8AAAAAIEAUQqTB2EB+LwAAAAAgQBYClMAYwEwvwAAAACBAF4KUwBjAXi/AAAAAIEAawqZB2MBxL8AAAAA"+
        "gQBvClMAZQGMxgAAAACBAHkKnwdlAdDHAAAAAIEAgAqpB2kBUM4AAAAAgQCFCq8HagE00AAAAACBAI0KtQdsAQTSAAAAAIMAkgq9B3ABRNMAAAAAhgClAVMAcQHw1QAA"+
        "AACRGBIkIAhxAQAAAAADAIYY+QDCB3EBAAAAAAMAxgGXCrUHcwEAAAAAAwDGAbkKyAd3AQAAAAADAMYBxQrUB30BTNYAAAAAhhj5AK8HfgFc1gAAAACGGPkA2geAAQAA"+
        "AACAAJEgLQvxB4QBgNYAAAAAkwA5C/kHiAEY1wAAAACTAEEL/weKAVzXAAAAAJEAUAsFCIsBLNgAAAAAkwDxAQwIjAH82AAAAACRAFsLFgiNAUTZAAAAAJYAYAsbCI0B"+
        "/NoAAAAAlgBnCxsIjgHs2wAAAACWAGwLGwiPAe/bAAAAAJYAdQsbCJAB8tsAAAAAlgCACyAIkQH02wAAAACWAIULGwiRARzcAAAAAIYY+QBTAJIB99sAAAAAkRgSJCAI"+
        "kgHmJwAAAACGGPkAUwCSAfAnAAAAAIYAXw9wCJIBY0YAAAAAhhj5AFMAlAFsRgAAAACGAJwQdwCUAQxHAAAAAIYY+QBTAJUBFEcAAAAAhgDAEHcAlQGzRwAAAACGGPkA"+
        "UwCWAbtHAAAAAIYY+QBTAJYBxEcAAAAAhgAGEXcAlgF5gAAAAACGGPkAUwCXAYSAAAAAAIYAphp3AJcBdqQAAAAAhhj5AFMAmAF+pAAAAACGAKAhaxOYAZmkAAAAAIYA"+
        "qyFxE5oB9MYAAAAAhhj5AFMAnAEExwAAAACGABsjxBScAfzGAAAAAIYY+QBTAJ0BsMcAAAAAhgA2I3cAnQHM1wAAAACGGPkAUwCeAdTXAAAAAIYY+QBTAJ4B3NcAAAAA"+
        "hgDMJFMAngEAAAEAzwoAAAIA0QoAAAEAlQsAAAIA0woAAAEAlQsAAAIA0woAAAEAlQsAAAIAlwsAAAEAmQsAAAEAmQsAAAEAlQsAAAEAlQsAAAIA0woAAAEAmwsAAAEA"+
        "nQsAAAIAnwsAAAEAmwsAAAEAlQsAAAEAlQsAAAIAogsAAAMApAsAAAEAmwsAAAEAmwsAAAIA0woAAAEAmwsAAAEAmwsAAAEAmwsAAAEApgsAAAIAqAsAAAMAqgsAAAEA"+
        "lQsAAAIA0woAAAMAqAsAAAEArQsAAAEAswsAAAEAmwsAAAEAswsAAAEAmwsAAAEAmwsAAAIAtQsAAAMAtwsAAAEAuwsAAAIAwAsAAAMAxAsAAAEAyQsAAAIAzgsAAAMA"+
        "0wsAAAEAogsAAAEA3AsAAAIAqAsAAAMA4gsAAAEAmwsAAAIA5wsAAAEAlQsAAAIA0woAAAMA5wsAAAEA7QsAAAIAlQsAAAMA0woAAAEA2goAAAIAmQsAAAEA8gsAAAIA"+
        "9AsAAAEA+gsAAAIAqAsAAAMAAAwAAAEABgwAAAEApgsAAAIAtQsAAAEAswsAAAEAswsAAAIACAwAAAMAtwsAAAEAmwsAAAEAlQsAAAIACgwAAAEAwAsAAAEAzwoAAAIA"+
        "0QoAAAEAswsAAAEADgwAAAIAEgwAAAEAswsAAAIAmwsCAAMAGgwAAAEAswsAAAIAogsAAAEAswsAAAIABgwAAAEAlQsAAAIA0woAAAMAzgsAAAEASwwAAAIAUQwAAAMA"+
        "VgwAAAEAlQsAAAIA0woAAAEAlQsAAAIA0woAAAEAmwsAAAEAmwsAAAEAmwsAAAEAmQsAAAIA8gsAAAEAmwsAAAIAXQwAAAEAmwsAAAIAXQwAAAEAmQsAAAEA/goAAAIA"+
        "3QoAAAEAXwwAAAEAYgwAAAEAXwwAAAEAlQsAAAIA0woAAAEAzwoAAAEA0woAAAIA0wsAAAMAZwwAAAEA0woAAAIAbQwAAAMACgwAAAQAcQwAAAEA8wIAAAIAtQsAAAMA"+
        "XwwAAAEA0woAAAIA8wIAAAEABgwAAAIAtQsAAAMA8wIAAAEAdgwAAAIAtQsAAAMAMgkAAAEAfQwAAAIAXwwAAAMAOAkAAAEAgQwAAAIA8gsAAAMAhAwAAAQAiQwAAAUA"+
        "jgwAAAEA2gIAAAIA2goAAAEA2gIAAAEA2gIAAAIAtQsAAAEAlQsAAAIA8gsAAAMA8wIAAAQAiQwAAAUAjgwAAAEAmQsAAAIA8gsAAAMA8wIAAAQAiQwAAAEAlAwAAAIA"+
        "mwwAAAMAoAwAAAQAhAwAAAEACAwAAAEACAwAAAEACAwAAAEACAwAAAEAmwsAAAIAXwwAAAEAmwsAAAEA2goAAAEApgwAAAIAbQwAAAEA1QoAAAEApgwAAAIAqwwAAAEA"+
        "XwwAAAEAXwwAAAEAXwwAAAEAswwAAAEAXwwAAAEAuwwAAAIAxAwAAAEAXwwAAAEAXwwAAAIA2goAAAEAXwwAAAIA2goAAAMAzwwAAAEACAwAAAIA2gIAAAEACAwAAAEA"+
        "dQkAAAIA0wwAAAMAagkAAAQA1wwAAAUA3AwAAAEA4AwAAAIA5AwAAAEA6wwAAAIA7gwAAAMA8gwAAAQA9wwAAAUAzwoAAAYA0QoAAAcA/QwAAAgA6AIAAAkA/wwAAAoA"+
        "2goAAAsAAw0AAAwABw0AAAEA6AIAAAIADQ0AAAEA6AIAAAIA0woAAAMABgwAAAEA6AIAAAIAEw0AAAMAFw0AAAQAGg0AAAEA6AIAAAIAEw0AAAMAFw0AAAQA8gwAAAEA"+
        "6AIAAAIAHQ0AAAEA6AIAAAIAIA0AAAMAJQ0AAAEA6AIAAAEA6AIAAAIAKw0AAAEA6AIAAAIAMA0AAAEAPAIAAAIA9wwAAAMANA0AAAQA6wwAAAEA6AIAAAIAOQ0AAAMA"+
        "zwoAAAQA0QoAAAUA/QwAAAYAPQ0AAAcAEgsAAAEA9goAAAIAIA0AAAMAQA0AAAEA9goAAAIA8gwAAAMABgwAAAQAIA0AAAUAEgsAAAEA6AIAAAEA6AIAAAIA9goAAAEA"+
        "6AIAAAIA3QoAAAEAPQ0AAAIA/QwAAAMARg0AAAQASg0AAAUAUQ0AAAYAWA0AAAcAXw0AAAgAZQ0AAAkAbA0AAAoAdA0AAAsAew0AAAwAgA0AAA0AiA0AAA4Ajg0AAAEA"+
        "kw0AAAEA9wwAAAIAlw0AAAMAkw0AAAEACAwAAAEA6AIAAAIACAwAAAEA6AIAAAIAnQ0AAAEA6AIAAAIAow0AAAEA6AIAAAIAow0AAAEA6AIAAAIAqA0AAAMArA0AAAQA"+
        "sg0AAAEA6AIAAAIAqA0AAAMAsg0AAAEAuA0AAAEAPAIAAAIAXQwAAAMA0woAAAEAvQ0AAAIAww0AAAEAyw0AAAIAvQ0AAAMAww0AAAEA0g0AAAIA6wwAAAEAmwsAAAIA"+
        "VgwAAAMA2A0AAAEAmQsAAAEA2goAAAIAUQwAAAEA2goAAAEA6AIAAAEAmQsAAAEA2goAAAIAEw0AAAMAlQsAAAEA2goAAAIApgsAAAEA2goAAAEA2goAAAIA1QoAAAMA"+
        "8gwAAAQAzwoAAAUA0QoAAAYA/QwAAAcAPQ0AAAgA9wwAAAkA4w0AAAEAzwoAAAIA0QoAAAMA/QwAAAQApgsAAAEAzwoAAAIA0QoAAAMApgsAAAEA2goAAAIAzwoAAAMA"+
        "0QoAAAQA/QwAAAUApgsAAAEA2goAAAIAzwoAAAMA0QoAAAQA/QwAAAUAvQ0AAAYA6A0AAAEA2goAAAIAzwoAAAMA0QoAAAQA/QwAAAUAyAkAAAYA8A0AAAEA6AIAAAIA"+
        "CQ4AAAEAEQ4AAAEAEw0AAAIAGQ4AAAEA2goAAAIAcQwAAAEA9goAAAIAlQsAAAMAnQ0AAAQAlw0AAAEAHw4AAAEA2goAAAIAJA4AAAEA6AIAAAIAEw0AAAMAFw0AAAQA"+
        "Gg0AAAEAyw0AAAEAKQ4AAAIAMA4AAAEA6AIAAAIAEw0AAAMAFw0AAAQAGg0AAAEA6AIAAAIAEw0AAAMAFw0AAAQAGg0AAAUANw4AAAYAKQ4AAAEA5AwAAAEAQA4AAAIA"+
        "mQsAAAEAzwoAAAIA0QoAAAMA/QwAAAQA6AIAAAEAyw0AAAIAQg4AAAMAvQ0AAAQAEgsAAAEADQ0AAAIAGQ4AAAEA6wwAAAEASg4AAAEATw4AAAEAVg4AAAEAVg4AAAEA"+
        "Vg4AAAEAVg4AAAEA3AwAAAEA0woAAAIAtQsAAAEA0woAAAEA0woAAAEAmQsAAAEAuBoAAAEAlwsAAAIAmQsAAAEAlwsAAAIAmQsAAAEAmwsAAAEAmwsJAfkAUwARAfkA"+
        "UwAZAfkAVwEhAfkAUwApAfkAKQg5AesOMAhBAfkANQg5AQoPMAg5AQ4PMAhJAU8BPghRASAPQwg5AScPMAhJAS8PeQRJAToPeQQ5AdAEMAjpAPkANQgRAPkAUwA5AUAP"+
        "XQg5AeoCXQgMAEQPaggMAA0DTwBJAWsPeAgUAPkAwgccAI0PkghpAaYPowh5AfkAUwAMAPkAUwAkANEP3AgsAN8P8gg0AA0DTwA0AOsP/gg0ANEP3Ag8AN8P8ggMAE4D"+
        "DAk8APQPEgmJAQkQUwAsAPQPEgkkAA0DTwAkAOsP/ghEAJcKDAk5AREQXQg5AQUEMAhpAZUCwQk0APkAUwA0AE4DDAlMAB0Q8glMACkQ+wlMAPkAUwBUAPkAUwAkAPkA"+
        "UwBMAFYQFgpcANEPKwpkAN8P8ghUAF8QQApUAE4DQApMAOsPRgo5AeoCTQo0AGgQUwAkAE4DDAlkAPQPEglsAA0DTwBsAOsP/ghsAPkAUwB0AHAQEgl0AH0Q8ghsAE4D"+
        "DAlEAPkAwgdRASAP7gp8APkAUwB8AE4DDAl8AOsP/ghRASAPEguEAPkAUwCEAE4DDAmEAA0DTwCEAOsP/giEAB4Rrwc5ASoRMAg5AUAPTQo0ACkQoQs5AbIEMAiMAPkA"+
        "UwCMAE4DDAmMAOsP/ggkADMRVwGUAPkAUwCcAPkAUwBRAFERjgyUAE4DDAnJAWYRlQycAE4DQAqUAOsP/ghBAHgRmwyUAA0DTwBxAPUACgBxAPcACgBxALAECgBxAPkA"+
        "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"+
        "fgyFDNIMHw2pDcANWQ4yENkQixOTE7ATtxO+E8UT0RPpExUUMBTXFOEUoxVEAfsAQwcBAAAB/QBbBwEARAH/AGUHAQAEAQEBdQcBAAQBAwGeBwEABAEFAa0HAQAEAQcB"+
        "rQcBAAABCQHDBwEAAAELAdAHAQAAAQ0B3wcBAAABDwHsBwEAAAERAf4HAQAAARMBDggBAAABFQEhCAEAAAEXAS4IAQAEARkBNwgBAAABGwFBCAEAAAEdAUcIAQAAAR8B"+
        "UQgCAAQBIQFfCAIAAAEjAWsIAgAAASUBfAgCAAABJwGGCAIAAAEpAZMIAgAAASsBoAgCAAABLQGtCAIAAAEvAbcIAgAAATEBxwgCAAABMwHTCAIABAE1AdwIAwAAAV8B"+
        "6CIBAAQBhwEtCwEABIAAAAAAAAAAAAAAAAAAAAAAuQ4AAAQAAAAAAAAAAAAAAAEAwgAAAAAALgoAAAAAAAAAAAAAAAA/BAAAAAAuCqQGAAAAAAAAAAAAAA0FAAAAAAQA"+
        "AAAAAAAAAAAAAAEAMhAAAAAALgoAAAAAAAAAAAAAAAA8EQAAAAAJAAgAEgARABMAEQAUABEAFQARABYAEQAYAAUAGQAKABoACgAbAAoAHAAKAB0ADwAeABAAHwARACAA"+
        "EQAhABcAIgAXADMAtAgAAAA8TW9kdWxlPgBRTVNwaXJhbDEwNy5kbGwAU1BWAFNQQ29uZmlnAFNQRWRnZQBTUFRyZWUAU1BTaGFwZQBTUEN1dABTUEdyaWQAUGFpcgBT"+
        "UFBsYW4AU1BHcm91cE5vZGUAU1BGcmFtZQBTUE5hdGl2ZQBTUE1vdGlvbgBTUEpvYgBTUFN0YXRlAFNQRm9ybQBEaWFsb2dQcm9jAFBUAFJlY3QASXRlbQBNb25pdG9y"+
        "AE5YX1NwaXJhbF9Qb2NrZXQAbXNjb3JsaWIAU3lzdGVtAFZhbHVlVHlwZQBPYmplY3QATXVsdGljYXN0RGVsZWdhdGUAWABZAC5jdG9yAG9wX0FkZGl0aW9uAG9wX1N1"+
        "YnRyYWN0aW9uAG9wX011bHRpcGx5AGdldF9MZW4yAGdldF9MZW4AVW5pdABMZWZ0AERvdABDcm9zcwBSYXkAVG9TdHJpbmcATGVuMgBMZW4ARABTdGVwAERlcHRoAER6"+
        "AFNpZGUAQm90dG9tAFNhZmUARmVlZABQbHVuZ2UAUnBtAEJsZW5kAEVudHJ5UgBBbmdsZQBSdW4AQXoATW9kZQBFbnRyeQBOYXRpdmUAQWlyAEFwcHJvYWNoAFJldHJh"+
        "Y3QAQ2xpbWIARml4ZWQARmluaXNoAE51bGxhYmxlYDEAUGljawBnZXRfTGltaXQAZ2V0X0xldmVscwBDaGVjawBMaW1pdABMZXZlbHMAQQBCAFYASW52AEQyAEhpdABF"+
        "AGxvdwBoaWdoAGwAcgBYMABYMQBZMABZMQBJbmNsdWRlAFN5c3RlbS5Db2xsZWN0aW9ucy5HZW5lcmljAExpc3RgMQBCb3VuZABCZXN0AERpc3QASW5zaWRlAENsZWFy"+
        "YW5jZQBDbGVhcgBMb29wcwBFZGdlcwBPAFUAUgBLaW5kAEJveABSZWN0RGlzdABBcmVhAFAAQwBEaXIAQWN0aW9uYDEAV2FsawB0AG54AG55AHgwAHkwAGgATWF4AFBl"+
        "YWsAZgBwcmV2AHF1ZXVlAEF0AFJhbXBTdGFydABnZXRfQ291bnQATm9kZQBSb3V0ZQBEaWN0aW9uYXJ5YDIATGluawBPbkVkZ2UAUGF0aHMATWlzc2VkAENvdW50AEFk"+
        "ZABUYXUAUwBTcGlyYWxzAENvbm5lY3RvcnMAUmVwYWlycwBMaW1pdGVkAFEAU3RhcnQAR3JpZABNYXJnaW4AUGxhbkxlbmd0aABFZmZlY3RpdmVTdGVwAFJpbmdzAGd1"+
        "YXJkAHNlbnNlAGdldF9IZXJlAExpbmUAQXJjAFRvAEFyY09LAFRyYWNlAENoZWNrUGF0aABDaXJjbGUATG9jYWwAUmVjdGFuZ2xlAFNpbXBsaWZ5AFJvdW5kAENsb3Nl"+
        "c3QAUm90YXRlAFNhbXBsZQBNb3JwaABCbGVuZExpbmtzAEdlbmVyYWwASGVyZQBOWE9wZW4ATlhPcGVuLkNBTQBOQ0dyb3VwAEdyb3VwAE9yaWVudEdlb21ldHJ5AE1j"+
        "cwBDb250YWluc1NvdXJjZQBDQU1TZXR1cABWaWV3AE9wZXJhdGlvbgBHdWlkZQBQb2ludDNkAFZlY3RvcjNkAFoARmxvb3IAQm9keVRvcABEZWx0YQBYWQBIZWlnaHQA"+
        "QWJzAFBhcnQAUmVzb2x2ZU1jcwBSZWFkAENvcHkAQm91bmRhcnlaAERlZmluZWRQbGFuZXMARmluaXRlAE5YT3Blbi5VRgBVRkNhbWJuZABCb3VuZGFyeURhdGEAQm91"+
        "bmRhcnlQbGFuZQBVc2VGbG9vcgBUb3BvbG9neQBCb3VuZGFyaWVzAFZhbGlkAEluaGVyaXRhYmxlVG9vbERlcEJ1aWxkZXIATGVuZ3RoAEluaGVyaXRhYmxlRmVlZEJ1"+
        "aWxkZXIARmVlZHNCdWlsZGVyAFNwZWVkcwBOY21DbGVhcmFuY2VCdWlsZGVyAE5jbVBsYW5hckJ1aWxkZXIAQ3V0TGV2ZWxQbGFuYXIAQ2FtUGF0aE1vdGlvblR5cGUA"+
        "SGVsaXgAQXJjVG9sZXJhbmNlAFByb2dyYW0ATWV0aG9kAEdlb20AVG9vbABGcmFtZQBQbGFuAE5hbWUATW92ZXMAVG9vbFZhbABJc01pbGwAQ2hlY2tUb29sAFB1c2gA"+
        "UmFtcE9uU2hhcGUAQnVpbGQAT3ZlcnJpZGVaAFBlcmNlbnQATGVnYWN5AFBsYW5hclZlcnNpb24AT3VycwBMb2FkAFBvcwBFbWl0AFBhdGgAU3BpbmRsZQBDYW1QYXRo"+
        "VG9vbHBhdGhFdmVudFR5cGUATWV0YWRhdGEAU3RyaXAARGlzY2FyZABXcml0ZQBWZXJpZnkAc3RhZ2UAcm9sbGJhY2sAU3VtbWFyeQBTYXZlUGFyYW1ldGVycwBBcHBs"+
        "eQBLZXkAUHJlc2VudABOdW1iZXIASW5kZXgAU2F2ZQBHAERpYWxvZ1N0eWxlAFplcm8ARGlhbG9nQm94SW5kaXJlY3RQYXJhbVcARW5kRGlhbG9nAENyZWF0ZVdpbmRv"+
        "d0V4VwBTZXRXaW5kb3dUZXh0VwBTeXN0ZW0uVGV4dABTdHJpbmdCdWlsZGVyAEdldFdpbmRvd1RleHRXAFNlbmRNZXNzYWdlVwBTZW5kVGV4dABFbmFibGVXaW5kb3cA"+
        "SW52YWxpZGF0ZVJlY3QAVXBkYXRlV2luZG93AE1vbml0b3JGcm9tV2luZG93AEdldE1vbml0b3JJbmZvVwBBZGp1c3RXaW5kb3dSZWN0RXgAU2V0V2luZG93UG9zAEZp"+
        "bGxSZWN0AERyYXdUZXh0VwBHZXREQwBSZWxlYXNlREMAR2V0RGV2aWNlQ2FwcwBDcmVhdGVGb250VwBDcmVhdGVTb2xpZEJydXNoAENyZWF0ZVBlbgBEZWxldGVPYmpl"+
        "Y3QAU2VsZWN0T2JqZWN0AFNldFRleHRDb2xvcgBTZXRCa01vZGUAU2V0UG9seUZpbGxNb2RlAFBvbHlQb2x5Z29uAFBvbHlsaW5lAEdldE1vZHVsZUhhbmRsZVcAUmdi"+
        "AGluawBtdXRlZABibHVlAG9yYW5nZQBwYXJ0AGVkaXRpbmcAaW5zaWRlAGxlZ2FjeQBTdWJtaXR0ZWQAZW50cnkAZnJhbWUAc2hhcGUAYXBwcm92ZWQAY3QAdmFsdWVz"+
        "AGluZGljZXMAZ3JvdXBzAHJlc291cmNlcwBvd25lcgBmb3JtAG1vZHVsZQBmb250AGJvbGQAd2hpdGUAZmllbGQAc2NhbGUAcmVhZHkAZmluaXNoAGJhZABpc3N1ZQBF"+
        "eGNlcHRpb24AZmFpbHVyZQByZXBvcnQAY2FwdGlvbgBkaWFnbm9zdGljAFJlcG9ydABFcnJvcgBGb3JtYXQAQWRkUGFyZW50AEtlZXAAUHgAU2VuZABTZXQAQ2hpbGQA"+
        "TGFiZWwASGVhZABCdXR0b24ARmllbGQAQ29tYm8ASW5pdABEaXNwbGF5Q2hpbGQAU2hvd1JlcG9ydEJ1dHRvbgBTdGF0dXMAU3RhbGUAUmVmcmVzaFNoYXBlAE51bQBD"+
        "YWxjdWxhdGUAU3Ryb2tlAERyYXcAQ29tbWFuZABQcm9jAFNob3cASW52b2tlAElBc3luY1Jlc3VsdABBc3luY0NhbGxiYWNrAEJlZ2luSW52b2tlAEVuZEludm9rZQB4"+
        "AHkAYgB0eXBlAGlkAGluZGV4AGFjdGlvbgBzdGF0ZQBjaGlsZABkYwBhcmVhAGRhdGEAY2IAYm91bmRzAHdvcmsAZmxhZ3MAU0NSSVBUX1ZFUlNJT04AVGl0bGUATWVz"+
        "c2FnZUJveFcATWVzc2FnZQBEZXRhaWxzAEFjdGlvbgBTZWxlY3RJbk5YAFdvcmsAcG9zdHRwAHVkb3AAdWRvcGNvcHkAdWRvcGRlbGV0ZQBNYWluAEdldFVubG9hZE9w"+
        "dGlvbgBhAGsAdgBwAGUAcjIAaQBqAHMAZABkMgBsb29wcwBxAGMAZGlyAGZyb20AdG9sAGVtaXQAdHJlZQBzdGVwAGRpYW1ldGVyAHNoaWZ0AHNlZWQAbGltaXQAbGlu"+
        "awB6AGNsaW1iAHN3ZXB0AHJlYWNoAG4AbwBjdXQAcmF3AGNvbnRvdXIAZGlzdABTeXN0ZW0uUnVudGltZS5JbnRlcm9wU2VydmljZXMAT3V0QXR0cmlidXRlAHNldHVw"+
        "AHZpZXcAc291cmNlAGcAb3AAcm93cwBsYWJlbABycG0AbmFtZQBsZXZlbHMAam9iAHh5AGZlZWQAa2luZABoZWxpeABzdGFydFoAZW5kWgBzbG9wZQBwYXRoAGRpc2Nh"+
        "cmQAY3JlYXRlZABleGlzdGluZwBmcm9tRGlhbG9nAG1heABkbGcAcHJvYwBhcmcAd2luAHJlc3VsdABleABjbHMAdGV4dABzdHlsZQB3AHBhcgBtb2QAcGFyYW0AdmFs"+
        "dWUAbXNnAHdwAGxwAG9uAHJlY3QAZXJhc2UAZmxhZwBtb24AbWVudQBpbnMAaHQAYnJ1c2gAZXNjAG9yaWVudAB3ZWlnaHQAaXRhbGljAHVuZGVyAHN0cmlrZQBjaGFy"+
        "c2V0AG91dHB1dABjbGlwAHF1YWxpdHkAcGl0Y2gAZmFjZQByZ2IAd2lkdGgAY29sb3IAbW9kZQBwdHMAc2l6ZXMAY291bnQAZmlsZQB0aXRsZQBjb250ZW50AHBhcmVu"+
        "dAB3aGVyZQB1c2VyUGFyYW1zAGhlYWQAaW5pdGlhbABvcHRzAFBhcmFtQXJyYXlBdHRyaWJ1dGUAY29tbWFuZAB2aXNpYmxlAGVycm9yAGl0ZW0AY29kZQBvYmplY3QA"+
        "bWV0aG9kAGNhbGxiYWNrAHUAbWVzc2FnZQBwaWNrAHByb21wdABhcmdzAFN5c3RlbS5SdW50aW1lLkNvbXBpbGVyU2VydmljZXMAQ29tcGlsYXRpb25SZWxheGF0aW9u"+
        "c0F0dHJpYnV0ZQBSdW50aW1lQ29tcGF0aWJpbGl0eUF0dHJpYnV0ZQBRTVNwaXJhbDEwNwBTdHJ1Y3RMYXlvdXRBdHRyaWJ1dGUATGF5b3V0S2luZABNYXRoAFNxcnQA"+
        "SW52YWxpZE9wZXJhdGlvbkV4Y2VwdGlvbgBDb3MAU2luAERvdWJsZQBTdHJpbmcAQ29uY2F0AENlaWxpbmcASXNJbmZpbml0eQBJc05hTgBNaW4AVG9BcnJheQA8PmNf"+
        "X0Rpc3BsYXlDbGFzczEAPC5jdG9yPmJfXzAAQ29tcGFyZVRvAENvbXBhcmlzb25gMQBDb21wYXJlcmAxAENyZWF0ZQBBcnJheQBJQ29tcGFyZXJgMQBTb3J0AENvbXBp"+
        "bGVyR2VuZXJhdGVkQXR0cmlidXRlAEVudW1lcmF0b3IAR2V0RW51bWVyYXRvcgBnZXRfQ3VycmVudABnZXRfSXRlbQBNb3ZlTmV4dABJRGlzcG9zYWJsZQBEaXNwb3Nl"+
        "AEF0YW4yAEludDMyAFRyeUdldFZhbHVlAHNldF9JdGVtAFN5c3RlbS5Db3JlAEhhc2hTZXRgMQBLZXlDb2xsZWN0aW9uAGdldF9LZXlzAENvbnRhaW5zAFJldmVyc2UA"+
        "Z2V0X0hhc1ZhbHVlAEdldFZhbHVlT3JEZWZhdWx0AG9rADw+NF9fdGhpcwA8QXJjT0s+Yl9fMAA8PmNfX0Rpc3BsYXlDbGFzczUAbGlzdAA8VHJhY2U+Yl9fMwA8PmNf"+
        "X0Rpc3BsYXlDbGFzczgAPD5jX19EaXNwbGF5Q2xhc3NhAENTJDw+OF9fbG9jYWxzOQBsaW0APENoZWNrUGF0aD5iX183AEJvb2xlYW4AUmVtb3ZlUmFuZ2UAVGFuAEJ5"+
        "dGUAUmVtb3ZlQXQATlhPcGVuLlV0aWxpdGllcwBUYWcAR2V0Um9vdABUYWdnZWRPYmplY3QAZ2V0X1RhZwBDQU1PYmplY3QAR2V0TWVtYmVycwBnZXRfQ0FNU2V0dXAA"+
        "TkNHcm91cENvbGxlY3Rpb24AZ2V0X0NBTUdyb3VwQ29sbGVjdGlvbgBNaWxsT3JpZW50R2VvbUJ1aWxkZXIAQ3JlYXRlTWlsbE9yaWVudEdlb21CdWlsZGVyAE9yaWVu"+
        "dEdlb21CdWlsZGVyAENhcnRlc2lhbkNvb3JkaW5hdGVTeXN0ZW0AZ2V0X01jcwBDb29yZGluYXRlU3lzdGVtAGdldF9PcmlnaW4AR2V0RGlyZWN0aW9ucwBCdWlsZGVy"+
        "AERlc3Ryb3kATWVtYmVyd2lzZUNsb25lAHBsYW5lX3R5cGUAb3JpZ2luAG1hdHJpeABVRlNlc3Npb24AR2V0VUZTZXNzaW9uAFVGUGFyYW0AZ2V0X1BhcmFtAEFza1Rh"+
        "Z1ZhbHVlAE5YT2JqZWN0TWFuYWdlcgBHZXQAWGZvcm0ATWF0cml4M3gzAGdldF9PcmllbnRhdGlvbgBaeABaeQBaegA8VG9wb2xvZ3k+Yl9fMABDUyQ8PjlfX0NhY2hl"+
        "ZEFub255bW91c01ldGhvZERlbGVnYXRlMQBHZXRQYXJlbnQAZ2V0X0NhbWJuZABDYW1HZW9tVHlwZQBBc2tCb3VuZGFyaWVzAEFza0ludFZhbHVlAEludFB0cgBBc2tC"+
        "b3VuZGFyeURhdGEAQ2FtQm91bmRhcnlUeXBlAGJvdW5kYXJ5X3R5cGUAQXNrQm91bmRhcnlJdGVtcwBBc2tJdGVtRW50aXR5AEVkZ2UAQ3VydmUAQm9keQBHZXRCb2R5"+
        "AFVGTW9kbABnZXRfTW9kbABBc2tDdXJ2ZVBvaW50cwBBc2tCb3VuZGluZ0JveABQYXJhbVZhbHVlSW50ZW50AGdldF9JbnRlbnQASW5oZXJpdGFibGVEb3VibGVCdWls"+
        "ZGVyAGdldF9WYWx1ZQBGZWVkUmF0ZVVuaXQAZ2V0X1VuaXQAZ2V0X1NwaW5kbGVScG1CdWlsZGVyAEluaGVyaXRhYmxlSW50QnVpbGRlcgBnZXRfVG9vbERpcmVjdGlv"+
        "bkJ1aWxkZXIAZ2V0X1NwaW5kbGVNb2RlQnVpbGRlcgBnZXRfU3BpbmRsZVJwbVRvZ2dsZQBBc2tEb3VibGVWYWx1ZQBnZXRfT3B0aW1pemVGZWVkUmF0ZVdoZW5HZW5l"+
        "cmF0aW5nAGdldF9GZWVkQ3V0QnVpbGRlcgBnZXRfRmVlZEVuZ2FnZUJ1aWxkZXIAZ2V0X0ZlZWRBcHByb2FjaEJ1aWxkZXIAZ2V0X0ZlZWRSZXRyYWN0QnVpbGRlcgBD"+
        "bGVhcmFuY2VUeXBlcwBnZXRfQ2xlYXJhbmNlVHlwZQBnZXRfU2FmZURpc3RhbmNlAFBsYW5lAGdldF9QbGFuZVhmb3JtAGdldF9Ob3JtYWwAQ3V0Y29tVHlwZXMAZ2V0"+
        "X0N1dGNvbVR5cGUAUG9pbnQAR2V0UHJlZHJpbGxQb2ludHMATmNtUGxhbmFyRW5nUmV0QnVpbGRlcgBnZXRfRW5nYWdlSW5pdGlhbENsb3NlZEJ1aWxkZXIARW5nUmV0"+
        "VHlwZXMAZ2V0X0VuZ1JldFR5cGUAZ2V0X0VuZ2FnZUNsb3NlZEFyZWFCdWlsZGVyAGdldF9EaWFtZXRlckJ1aWxkZXIAZ2V0X0hlbGljYWxSYW1wQW5nbGVCdWlsZGVy"+
        "AE1lYXN1cmVIZWlnaHRGcm9tAGdldF9IZWlnaHRGcm9tAGdldF9IZWlnaHRCdWlsZGVyAE5jbVN1Ym9wQnVpbGRlcgBHZXRSZWdpb25TdGFydFBvaW50cwBnZXRfQ29v"+
        "cmRpbmF0ZXMAVHlwZXMAZ2V0X0N1dExldmVsVHlwZQBnZXRfQ29tbW9uRGVwdGgAZ2V0X01pbmltdW1EZXB0aABnZXRfRGlzdGFuY2VGcm9tVG9wAGdldF9EaXN0YW5j"+
        "ZUZyb21GbG9vcgBnZXRfSW5jcmVtZW50YWxTaWRlU3RvY2sAT3BlcmF0aW9uQ29sbGVjdGlvbgBnZXRfQ0FNT3BlcmF0aW9uQ29sbGVjdGlvbgBQbGFuYXJNaWxsaW5n"+
        "QnVpbGRlcgBDcmVhdGVQbGFuYXJNaWxsaW5nQnVpbGRlcgBPcGVyYXRpb25CdWlsZGVyAGdldF9Qb3N0VG9vbFBhdGhFeGl0AG9wX0luZXF1YWxpdHkAUGxhbmFyT3Bl"+
        "cmF0aW9uQnVpbGRlcgBUb29sQXhpc0ZpeGVkAGdldF9Ub29sQXhpc0ZpeABnZXRfVG9vbEF4aXNUeXBlAFRvb2xBeGlzQmFzZQBEaXJlY3Rpb24AZ2V0X1ZlY3RvcgBN"+
        "aWxsT3BlcmF0aW9uQnVpbGRlcgBNaWxsQ3V0UGFyYW1ldGVycwBnZXRfQ3V0UGFyYW1ldGVycwBTdGVwb3ZlckJ1aWxkZXIAZ2V0X0JuZFN0ZXBvdmVyAGdldF9Ob25D"+
        "dXR0aW5nQnVpbGRlcgBnZXRfQWRkaXRpb25hbFBhc3NlcwBnZXRfVXNlUHJldmlvdXMyZElwdwBnZXRfQ3V0V2FsbHNPbmx5AGdldF9aZGVwdGhPZmZzZXQAQ3V0UGFy"+
        "YW1ldGVycwBnZXRfUGFydFN0b2NrAGdldF9GbG9vclN0b2NrAEN1dERpcmVjdGlvbgBnZXRfQ3V0RGlyZWN0aW9uAGdldF9UeXBlAFN0ZXBvdmVyVHlwZXMAZ2V0X1N0"+
        "ZXBvdmVyVHlwZQBnZXRfUGVyY2VudFRvb2xGbGF0QnVpbGRlcgBnZXRfRGlzdGFuY2VCdWlsZGVyAGdldF9DdXRMZXZlbABDb3JuZXJDb250cm9sQnVpbGRlcgBnZXRf"+
        "Q29ybmVyQ29udHJvbABTbW9vdGhpbmdPcHRpb25zAGdldF9TbW9vdGhpbmdPcHRpb24AZ2V0X0ZpbGxldGluZ1JhZGl1cwBnZXRfRmVlZHNCdWlsZGVyAGdldF9DbGVh"+
        "cmFuY2VCdWlsZGVyAGdldF9UcmFuc2ZlckNsZWFyYW5jZUJ1aWxkZXIAU3VidHlwZXMAR2V0VHlwZUFuZFN1YnR5cGUAPD5jX19EaXNwbGF5Q2xhc3M0AHJlcXVpcmVk"+
        "AGxlbgBwb2ludHMAZGlzdGFuY2VzADxSYW1wT25TaGFwZT5iX18yAG5leHQATWlsbFVzZXJEZWZpbmVkAE5YT2JqZWN0AEF0dHJpYnV0ZVR5cGUASGFzVXNlckF0dHJp"+
        "YnV0ZQBHZXRJbnRlZ2VyVXNlckF0dHJpYnV0ZQBQbGFuYXJNaWxsaW5nAGdldF9OYW1lAFVGVWRvcABnZXRfVWRvcABBc2tPcGVyAFVGT3BlcgBnZXRfT3BlcgBBc2tQ"+
        "YXRoAG9wX0VxdWFsaXR5AFVGUGF0aABnZXRfUGF0aABJbml0VG9vbFBhdGgAU3BpbmRsZU9uAHNwZWVkAG1heHJwbQByYW5nZQBTcGluZGxlTW9kZQBkaXJlY3Rpb24A"+
        "c3BlZWRfZmxhZwBtYXhycG1fZmxhZwByYW5nZV9mbGFnAENyZWF0ZVNwaW5kbGVPbgBMaW5lYXJNb3Rpb24AcG9zaXRpb24AdG9vbF9heGlzAGZlZWRfdmFsdWUARmVl"+
        "ZFVuaXQAZmVlZF91bml0AE1vdGlvblR5cGUAQ3JlYXRlTGluZWFyTW90aW9uAEhlbGljYWxNb3Rpb24Ac3RhcnQAc3RhcnRfdG9vbF9heGlzAGVuZABlbmRfdG9vbF9h"+
        "eGlzAGFyY19heGlzAGFyY19jZW50ZXIAYXJjX3JhZGl1cwB0b2xlcmFuY2UAdGltZXMAbWF0ZXJpYWxfc2lkZQBTaGFwZQBDcmVhdGVIZWxpY2FsTW90aW9uAENpcmN1"+
        "bGFyTW90aW9uAENyZWF0ZUNpcmN1bGFyTW90aW9uAEVuZFRvb2xQYXRoAEFwcGVuZFVkZQBQYXRoRXZlbnQAR2V0TGFzdEV2ZW50AFVkZQBHZXRVZGUAVWRlUGFyYW1l"+
        "dGVyAEdldFBhcmFtZXRlcgBzZXRfT3B0aW9uVGV4dABzZXRfUGFyYW1ldGVyQWN0aXZlAHNldF9Eb3VibGVWYWx1ZQBTZXRVZGUAZ2V0X051bWJlck9mVG9vbHBhdGhF"+
        "dmVudHMAQ2FtUGF0aE1vdGlvblNoYXBlVHlwZQBJc1Rvb2xwYXRoRXZlbnRBTW90aW9uAERlbGV0ZU9uZUV2ZW50AEdldFRvb2xwYXRoRXZlbnRUeXBlAEdldFBhdGgA"+
        "U2F2ZVBhdGgAUGF0aExpbmVhck1vdGlvbgBOZXdQYXRoTGluZWFyTW90aW9uAFBhdGhDaXJjdWxhck1vdGlvbgBOZXdQYXRoQ2lyY3VsYXJNb3Rpb24AUGF0aEhlbGl4"+
        "TW90aW9uAE5ld1BhdGhIZWxpeE1vdGlvbgBzZXRfRW5kUG9pbnQAc2V0X1Rvb2xBeGlzAHNldF9Nb3Rpb25UeXBlAHNldF9Jc0N1c3RvbUZlZWRyYXRlAENhbVBhdGhG"+
        "ZWVkVW5pdFR5cGUAU2V0RmVlZHJhdGUAQXBwZW5kTGluZWFyTW90aW9uAHNldF9BcmNDZW50ZXIAc2V0X0FyY1JhZGl1cwBzZXRfQXJjQXhpcwBDYW1QYXRoRGlyAHNl"+
        "dF9EaXJlY3Rpb24Ac2V0X051bWJlck9mUmV2b2x1dGlvbnMAQXBwZW5kSGVsaXhNb3Rpb24AQXBwZW5kQ2lyY3VsYXJNb3Rpb24AQXNrMmRWYWx1ZQBHZXRGaXJzdEV2"+
        "ZW50AEdldE5leHQAVHJhbnNpZW50T2JqZWN0AElzVG9vbHBhdGhFdmVudFVkZQBTdHJpbmdDb21wYXJpc29uAEVxdWFscwBnZXRfRG91YmxlVmFsdWUAZ2V0X09wdGlv"+
        "blRleHQAR2V0TGluZWFyTW90aW9uAEdldENpcmN1bGFyTW90aW9uAEdldEhlbGl4TW90aW9uAGdldF9FbmRQb2ludABHZXRGZWVkcmF0ZQBnZXRfRGlyZWN0aW9uAGdl"+
        "dF9BcmNDZW50ZXIAZ2V0X0FyY1JhZGl1cwBBcHBlbmRMaW5lAEFwcGVuZABTZXRJbnRWYWx1ZQBTZXREb3VibGVWYWx1ZQBTZXQyZFZhbHVlAFNlc3Npb24AR2V0U2Vz"+
        "c2lvbgBQYXJ0Q29sbGVjdGlvbgBnZXRfUGFydHMAZ2V0X1dvcmsAVW5kb01hcmtJZABNYXJrVmlzaWJpbGl0eQBTZXRVbmRvTWFyawBJc1Rvb2xQYXRoTG9ja2VkAFVz"+
        "ZXJEZWZpbmVkT3ByAFNldFN0YXR1c1RvUmVnZW5lcmF0ZQBBc2tQYXRoRXhpc3RzAERlbGV0ZVRvb2xQYXRoAERlbGV0ZVVuZG9NYXJrAEdlbmVyYXRlVG9vbFBhdGgA"+
        "R2V0U3RhdHVzAFVuZG9Ub01hcmsAQWdncmVnYXRlRXhjZXB0aW9uAEdldFJlYWxVc2VyQXR0cmlidXRlADw+Y19fRGlzcGxheUNsYXNzMgA8U2F2ZT5iX18wADxTYXZl"+
        "PmJfXzEAVXBkYXRlAE9wdGlvbgBTZXRVc2VyQXR0cmlidXRlAEFjdGlvbmAyAERsbEltcG9ydEF0dHJpYnV0ZQB1c2VyMzIuZGxsAGdkaTMyLmRsbABrZXJuZWwzMi5k"+
        "bGwARW52aXJvbm1lbnQAZ2V0X05ld0xpbmUAUmVwbGFjZQBSZW1vdmUAU3lzdGVtLkdsb2JhbGl6YXRpb24AQ3VsdHVyZUluZm8AZ2V0X0ludmFyaWFudEN1bHR1cmUA"+
        "SUZvcm1hdFByb3ZpZGVyAENvbnRhaW5zS2V5AG9wX0V4cGxpY2l0AGdldF9DYXBhY2l0eQBUeXBlAFJ1bnRpbWVUeXBlSGFuZGxlAEdldFR5cGVGcm9tSGFuZGxlAE1h"+
        "cnNoYWwAU2l6ZU9mAGdldF9MZW5ndGgAU2hvd1dpbmRvdwBUcmltAE51bWJlclN0eWxlcwBUcnlQYXJzZQBhcgBzYwBGdW5jYDIAPERyYXc+Yl9fMwBDUyQ8PjhfX2xv"+
        "Y2FsczYAPERyYXc+Yl9fNABUb0ludDY0AGdldF9NZXNzYWdlAFB0clRvU3RydWN0dXJlAEFsbG9jSEdsb2JhbABXcml0ZUludDMyAFdyaXRlSW50MTYAR2V0TGFzdFdp"+
        "bjMyRXJyb3IAR0MAS2VlcEFsaXZlAEZyZWVIR2xvYmFsAFVGVWkAZ2V0X1VpAEdldERlZmF1bHRQYXJlbnQAQ0FNU2Vzc2lvbgBnZXRfQ0FNU2Vzc2lvbgBQYXRoRGlz"+
        "cGxheQBnZXRfUGF0aERpc3BsYXkAU2hvd1Rvb2xQYXRoAC5jY3RvcgBnZXRfSXNCYXRjaABMaXN0aW5nV2luZG93AGdldF9MaXN0aW5nV2luZG93AE9wZW4AV3JpdGVM"+
        "aW5lAE5YRXhjZXB0aW9uAGdldF9FcnJvckNvZGUATG9ja1VnQWNjZXNzAFVubG9ja1VnQWNjZXNzADw+Y19fRGlzcGxheUNsYXNzMwBDUyQ8PjhfX2xvY2FsczIAUG9p"+
        "bnRCYXNlTWV0aG9kAGhvdwB0YWcAYW5zd2VyADxQaWNrPmJfXzAAUG9pbnRDb25zdHJ1Y3QAQmFzZVBhcnQAVW5pdHMAZ2V0X1BhcnRVbml0cwBJc0NhbVNlc3Npb25J"+
        "bml0aWFsaXplZABHZXRDYW1FeGl0T2JqZWN0AFNldFN0YXR1cwBBc2tVZG9wAFB1cnBvc2UAQXNrUHVycG9zZQBFbmNvZGluZwBnZXRfVVRGOABDb252ZXJ0AEZyb21C"+
        "YXNlNjRTdHJpbmcAR2V0U3RyaW5nAAAAACEdBEMEOwQ1BDIEPgQ5BCAAPgRCBEAENQQ3BD4EOgQuAAELMAAuACMAIwAjAAAHIAAvACAAADsfBEAEPgQyBDUEQARMBEIE"+
        "NQQgAEcEOARBBDsEPgQyBEsENQQgAD8EMARABDAEPAQ1BEIEQARLBC4AAWMoBDAEMwQgAFgAWQAgADQEPgQ7BDYENQQ9BCAAMQRLBEIETAQgADEEPgQ7BEwESAQ1BCAA"+
        "PQRDBDsETwQgADgEIAA0BD4EIAA4ADAAJQAgADQEOAQwBDwENQRCBEAEMAQuAAF/HwRABD4EMgQ1BEAETARCBDUEIAAzBDsEQwQxBDgEPQRDBCwAIAA/BEAEOAQ/BEME"+
        "QQQ6BDgEIAA4BCAASAQwBDMEIABaAC4AIAAUBD4EPwRDBEEEOgQwBDUEQgRBBE8EIAA0BD4EIAAxADAAMAAwACAAQQQ7BD4EUQQyBC4AAXUXBDAENAQwBDkEQgQ1BCAA"+
        "PwQ+BDsEPgQ2BDgEQgQ1BDsETAQ9BEsENQQgAD8EPgQ0BDAERwQ4BCwAIAA+BDEEPgRABD4EQgRLBCAAOAQgAD0ENQQ+BEIEQAQ4BEYEMARCBDUEOwRMBD0ESwQ5BCAA"+
        "UgAuAAGAiyAEMAQ0BDgEQwRBBCAAMgQ4BD0EQgQ+BDIEPgQ5BCAAOwQ4BD0EOAQ4BCAARgQ1BD0EQgRABDAEIABEBEAENQQ3BEsEIAA0BD4EOwQ2BDUEPQQgADEESwRC"+
        "BEwEIAAxBD4EOwRMBEgENQQgADAAIAA4BCAAPAQ1BD0ETARIBDUEIABEAC8AMgAuAAFFIwQ6BDAENgQ4BEIENQQgADQEOwQ4BD0EQwQgAD0EMAQ6BDsEPgQ9BD0EPgQz"+
        "BD4EIAAyBEAENQQ3BDAEPQQ4BE8ELgABSxcEMAQ0BDAEOQRCBDUEIABDBDMEPgQ7BCAAMgRABDUENwQwBD0EOARPBCAAPgRCBCAAMAAsADEAsAAgADQEPgQgADQANQCw"+
        "AC4AASMfBEMEQQRCBDAETwQgADMENQQ+BDwENQRCBEAEOARPBC4AAUUaBD4EPQRCBEMEQAQgAD0ENQQgADcEMAQ8BDoEPQRDBEIEIAA4BDsEOAQgAEEEOwQ4BEgEOgQ+"+
        "BDwEIAA8BDAEOwQuAAErHQQ1BDoEPgRABEAENQQ6BEIEPQQwBE8EIAA0BEMEMwQwBCAAWABZAC4AAS8UBEMEMwQwBCAAWABZACAAPwRABDUEMgRLBEgEMAQ1BEIEIAAx"+
        "ADgAMACwAC4AAYCDIQQ1BEIEOgQwBCAAPgQxBEAEMAQxBD4EQgQ6BDgEIABBBDsEOARIBDoEPgQ8BCAAMgQ1BDsEOAQ6BDAELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAA"+
        "SAQwBDMEIABYAFkAIAA4BCAAQAQwBDcEPAQ1BEAESwQgADMEQAQwBD0EOAQuAAGAjSMENwQ6BDgEOQQgAD8ENQRABDUERQQ+BDQEIAAyBD0ENQQgADQEPgRBBEIEQwQ/"+
        "BD0EPgQ5BCAAPgQxBDsEMARBBEIEOAQuACAAEgRLBDEENQRABDgEQgQ1BCAARARABDUENwRDBCAAPAQ1BD0ETARIBDUEMwQ+BCAANAQ4BDAEPAQ1BEIEQAQwBC4AAYDp"+
        "HgRBBEIEQAQ+BDIEPgQ6BCAAOAQ7BDgEIABDBDcEOgQwBE8EIAA/BDUEQAQ1BDwESwRHBDoEMAQgAEAEMAQ3BDQENQQ7BE8ENQRCBCAAOgQwBEAEPAQwBD0EIAA9BDAE"+
        "IAA9BDUENAQ+BEEEQgRDBD8EPQRLBDUEIAA0BDsETwQgAD4ENAQ9BD4EOQQgAEIEPgRHBDoEOAQgADIEQAQ1BDcEMAQ9BDgETwQgADcEPgQ9BEsELgAgACMEPAQ1BD0E"+
        "TARIBDgEQgQ1BCAANAQ4BDAEPAQ1BEIEQAQgAEQEQAQ1BDcESwQuAAFHHQQ1BEIEIAA0BD4EPwRDBEEEQgQ4BDwEPgQzBD4EIAA/BEMEQgQ4BCAAPAQ1BDYENARDBCAA"+
        "MgQ4BEIEOgQwBDwEOAQuAAE1IAQwBDcEQARLBDIEIABABDAEQQRHBFEEQgQ9BD4EMwQ+BCAAOgQ+BD0EQgRDBEAEMAQuAAFFHQQ1BD4ENAQ9BD4ENwQ9BDAERwQ9BD4E"+
        "NQQgAD8ENQRABDUEQQQ1BEcENQQ9BDgENQQgADoEPgQ9BEIEQwRABDAELgABgMsSBEsEMQRABDAEPQQ9BEsEOQQgAEIEOAQ/BCAAPQQ1BCAAQQQ+BDIEPwQwBDQEMAQ1"+
        "BEIEIABBBCAAOgQ+BD0EQgRDBEAEPgQ8BC4AIAASBEsEMQQ1BEAEOARCBDUEIACrAFMAcABpAHIAYQBsACAAUABvAGMAawBlAHQAIAC3ACAAEAQyBEIEPgS7ACAAOAQ7"+
        "BDgEIACrAB8EPgQgADoEPgQ9BEIEQwRABEMEIABBBCAAPgRBBEIEQAQ+BDIEOgQwBDwEOAS7AC4AAVMkBEAENQQ3BDAEIABBBCAAPwRABDgEPwRDBEEEOgQ+BDwEIAA9"+
        "BDUEIAA/BD4EPAQ1BEkEMAQ1BEIEQQRPBCAAMgQgADoEMARABDwEMAQ9BC4AAYCVIgQ+BEcEOgQwBCAAMgRABDUENwQwBD0EOARPBCAAPwQ+BD8EMAQ7BDAEIAA9BDAE"+
        "IAA+BEEEQgRABD4EMgQ+BDoELAAgADcEMAQgADMEQAQwBD0EOARGBEMEIAA4BDsEOAQgAEEEOwQ4BEgEOgQ+BDwEIAAxBDsEOAQ3BDoEPgQgADoEIABBBEIENQQ9BDoE"+
        "NQQuAAGApRIEOAQ9BEIEPgQyBDAETwQgADsEOAQ9BDgETwQgADcEMAQ0BDUEMgQwBDUEQgQgADMEQAQwBD0EOARGBEMELgAgACMEPAQ1BD0ETARIBDgEQgQ1BCAAQAQw"+
        "BDQEOARDBEEEIAAyBDgEPQRCBDAEIAA4BDsEOAQgADIESwQxBDUEQAQ4BEIENQQgADQEQARDBDMEQwROBCAAQgQ+BEcEOgRDBC4AAYCrHQQwBDoEOwQ+BD0EPQQ+BDUE"+
        "IAAyBEAENQQ3BDAEPQQ4BDUEIAA/BDUEQAQ1BEEENQQ6BDAENQRCBCAAQQRCBDUEPQQ6BEMEIAA4BDsEOAQgAD4EQQRCBEAEPgQyBD4EOgQuACAAGAQ3BDwENQQ9BDgE"+
        "QgQ1BCAANAQ7BDgEPQRDBCwAIABDBDMEPgQ7BCAAWABZACAAOAQ7BDgEIABCBD4ERwQ6BEMELgABQR0ENQQgAEMENAQwBDsEPgRBBEwEIAA/BD4EQQRCBEAEPgQ4BEIE"+
        "TAQgAEIEQAQwBDUEOgRCBD4EQAQ4BE4ELgABXxEEPgQ7BDUENQQgADMAMAAwACAAMAAwADAAIAA0BDIEOAQ2BDUEPQQ4BDkELgAgACMEMgQ1BDsEOARHBEwEQgQ1BCAA"+
        "SAQwBDMEIABYAFkAIAA4BDsEOAQgAFoALgABPx0ENQQ0BD4EQQRCBDAEQgQ+BEcEPQRLBDkEIAA3BDAENwQ+BEAEIABYAFkAIAAyBCAAQgQ+BEcEOgQ1BCAAAUEuACAA"+
        "HwRABD4EMgQ1BEAETARCBDUEIABSACwAIAA/BEAEOAQ/BEMEQQQ6BCAAOAQgADoEPgQ9BEIEQwRABC4AAUEhBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAASAQwBDME"+
        "PgQyBCAANAQ7BE8EIABBBD8EOARABDAEOwQ4BC4AASshBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAMgQ4BEIEOgQ+BDIELgABayQEOAQ6BEEEOARABD4EMgQwBD0E"+
        "PQRLBDkEIABSACAAQQQ7BDgESAQ6BD4EPAQgADwEMAQ7BCAANAQ7BE8EIAA0BDAEPQQ9BD4EMwQ+BCAAQwQzBDsEMAQgADoEMARABDwEMAQ9BDAELgABEx0EMAQgADIE"+
        "OARCBDoENQQgAAFTIABEBDgEOgRBBDgEQAQ+BDIEMAQ9BD0ESwQ5BCAAUgAgAD0ENQQgAD8EPgQ8BDUESQQwBDUEQgRBBE8ELgAgABwEMAQ6BEEEOAQ8BEMEPAQgAAE9"+
        "IAA8BDwELgAgABgEQQQ/BD4EOwRMBDcEQwQ5BEIENQQgADAENAQwBD8EQgQ4BDIEPQRLBDkEIABSAC4AAYCHIwQzBD4EOwQgADoEPgQ9BEIEQwRABDAEIAA9BDUEIAAy"+
        "BDwENQRJBDAENQRCBCAARAQ4BDoEQQQ4BEAEPgQyBDAEPQQ9BEsEOQQgAFIALgAgABIESwQxBDUEQAQ4BEIENQQgADAENAQwBD8EQgQ4BDIEPQRLBDkEIABABDUENgQ4"+
        "BDwELgABVyQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDkEIABSACAAPQQwBEAEQwRIBDAENQRCBCAANwQwBDcEPgRABCAANAQ+BCAAPgRBBEIEQAQ+BDIEOgQwBC4AAVcd"+
        "BDUEIAA+BEEEQgQwBDsEPgRBBEwEIAA8BDUEQQRCBDAEIAA0BDsETwQgAD8EQAQ+BEUEPgQ0BDAEIABGBDUEPQRCBEAEMAQgAEQEQAQ1BDcESwQuAAGAgyEEOwQ4BEgE"+
        "OgQ+BDwEIAA8BD0EPgQzBD4EIAAyBDgEQgQ6BD4EMgQuACAAIwQyBDUEOwQ4BEcETARCBDUEIABIBDAEMwQgADgEOwQ4BCAAMgRLBDEENQRABDgEQgQ1BCAAPAQ1BD0E"+
        "TARIBEMETgQgAD4EMQQ7BDAEQQRCBEwELgABPR0ENQQgAD0EMAQ5BDQENQQ9BD4EIAA0BD4EQQRCBEMEPwQ9BEsERQQgADoEPgQ9BEIEQwRABD4EMgQuAAFpHgQxBD0E"+
        "MARABEMENgQ1BD0EPgQgAEEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAA+BEEEQgQwBEIEOgQ+BDIELgAgACMEPAQ1BD0ETARIBDgEQgQ1BCAASAQwBDMEIABYAFkA"+
        "LgABQRIESwQxBDUEQAQ4BEIENQQgADMEQARDBD8EPwRDBCAAMwQ1BD4EPAQ1BEIEQAQ4BDgEIABBBCAATQBDAFMALgABLyMEQQRCBDAEPQQ+BDIEQwQgAEIEQAQ1BDEE"+
        "QwQ1BEIEQQRPBCAATQBDAFMALgABKx0ENQQ6BD4EQARABDUEOgRCBD0ESwQ1BCAAPgRBBDgEIABNAEMAUwAuAAExUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMA"+
        "LAAgADoEPgQ9BEIEQwRABCAAAQUuACAAADsdBDUEOAQ3BDIENQRBBEIEPQRLBDkEIABCBDgEPwQgAD8EOwQ+BEEEOgQ+BEEEQgQ4BCAATgBYACAAAQMuAACAkx0ENQQ6"+
        "BD4EQARABDUEOgRCBD0EMARPBCAAPwQ7BD4EQQQ6BD4EQQRCBEwELgAgACMEOgQwBDYEOARCBDUEIAA/BDsEPgRBBDoEPgRBBEIETAQsACAAPwQwBEAEMAQ7BDsENQQ7"+
        "BEwEPQRDBE4EIABYAFkAIAAyBEsEMQRABDAEPQQ9BD4EOQQgAE0AQwBTAC4AAYDXHwQ7BD4EQQQ6BD4EQQRCBEwEIAA9BDAEOgQ7BD4EPQQ1BD0EMAQgAD4EQgQ9BD4E"+
        "QQQ4BEIENQQ7BEwEPQQ+BCAAWABZACAAMgRLBDEEQAQwBD0EPQQ+BDkEIABNAEMAUwAuACAAHwRABD4EMgQ1BEAETARCBDUEIABTAHAAZQBjAGkAZgB5ACAAUABhAHIA"+
        "dAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA4BCAATQBDAFMALgAgAB0EPgRABDwEMAQ7BEwEIAAyBCAATQBDAFMAIAAoAAEFRwA3AAAFLAAgAAAFKQAuAABHFwQwBDQE"+
        "MAQ5BEIENQQgAEYAbABvAG8AcgAgADIEIAA+BDoEPQQ1BCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAFzHwQ7BD4EQQQ6BD4EQQRCBEwEIABGAGwAbwBvAHIA"+
        "IAA0BD4EOwQ2BD0EMAQgADEESwRCBEwEIAA/BDAEQAQwBDsEOwQ1BDsETAQ9BDAEIABYAFkAIAAyBEsEMQRABDAEPQQ9BD4EOQQgAE0AQwBTAC4AAS8fBEAEPgQyBDUE"+
        "QARMBEIENQQgADIESwRBBD4EQgRDBCAARgBsAG8AbwByAC4AAYIlEgQgAFMAcABlAGMAaQBmAHkAIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADIESwQx"+
        "BDUEQAQ4BEIENQQgADIENQRABEUEPQQ4BDUEIAA6BEAEPgQ8BDoEOAQgADoEMARABDwEMAQ9BDAEIAA4BCAAPgRBBEIEQAQ+BDIEOgQ+BDIEIAA4BDsEOAQgADMEQAQw"+
        "BD0ETAQgADQEPQQwBCAAQQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBE4EIAAzBEAEMAQ9BDgERgQgAD0EMAQgADIESwRBBD4EQgQ1BCAAMgQ1BEAERQQwBC4AIAAUBDsETwQg"+
        "ADIEPQQ1BEgEPQQ1BDkEIAA6BEAEPgQ8BDoEOAQgADwEPgQ2BD0EPgQgAD4EQQRCBDAEMgQ4BEIETAQgAFQAbwBvAGwAIABTAGkAZABlACAAPQAgAEkAbgBzAGkAZABl"+
        "AC4AIAASBD0EQwRCBEAENQQ9BD0EOAQ1BCAAOgQ+BD0EQgRDBEAESwQgADgEQQQ6BDsETgRHBDAETgRCBEEETwQuACAAHgRBBEIEMAQyBEwEQgQ1BCAAQgBsAGEAbgBr"+
        "ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgAD8EQwRBBEIESwQ8BDgELgAgABQEPQQ+BCAAQwQ6BDAENgQ4BEIENQQgAEcENQRABDUENwQgAFMAcABlAGMAaQBmAHkAIABG"+
        "AGwAbwBvAHIALgABKRIESwRABD4ENgQ0BDUEPQQ9BDAETwQgADMEQAQwBD0EOARGBDAELgABgLMdBEMENgQ1BD0EIAA+BDQEOAQ9BCAAPQQwBEAEQwQ2BD0ESwQ5BCAA"+
        "OgQ+BD0EQgRDBEAELgAgAB4EQQRCBEAEPgQyBDoEOAQgADQEPgQ7BDYEPQRLBCAAOwQ1BDYEMARCBEwEIAAyBD0EQwRCBEAEOAQgADgEIAA9BDUEIABBBD4ENAQ1BEAE"+
        "NgQwBEIETAQgADQEQARDBDMEOARFBCAAOgQ+BD0EQgRDBEAEPgQyBC4AAVshBDsEOARIBDoEPgQ8BCAAQQQ7BD4ENgQ9BEsENQQgADMEQAQwBD0EOARGBEsELgAgACME"+
        "PwRABD4EQQRCBDgEQgQ1BCAAMwQ1BD4EPAQ1BEIEQAQ4BE4ELgABQR0EMAQ7BD4ENgQ1BD0EOAQ1BCAAQARRBDEENQRABCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIA"+
        "aQBlAHMALgABRRMEQAQwBD0EOARGBEsEIAA6BDAEQQQwBE4EQgRBBE8EIAA4BDsEOAQgAD8ENQRABDUEQQQ1BDoEMAROBEIEQQRPBC4AAX0UBDsETwQgAD4EPwQ1BEAE"+
        "MARGBDgEOAQgAFYAMQAuADAAMwAgAD8EQAQ+BDIENQRABEwEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAAzBEAEQwQ/BD8ESwQgADMENQQ+BDwE"+
        "NQRCBEAEOAQ4BC4AAUEdBDUEPwQ+BDsEPQRLBDUEIAA0BDAEPQQ9BEsENQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AAYEBEgQgAE0AYQBpAG4AIACS"+
        "ISAAQwB1AHQAIABQAGEAdAB0AGUAcgBuACAAMgRLBDEENQRABDgEQgQ1BCAARgBvAGwAbABvAHcAIABQAGEAcgB0ACAAOAQgAD8EPgQyBEIEPgRABDgEQgQ1BCAARwBl"+
        "AG4AZQByAGEAdABlAC4AIAAkBD4EQAQ8BEMEIABBBD8EOARABDAEOwQ4BCAAPAQ+BDQEQwQ7BEwEIAA+BD8EQAQ1BDQENQQ7BE8ENQRCBCAAPwQ+BCAAMwRABDAEPQQ4"+
        "BEYEMAQ8BC4AIAAaBD4ENAQgAEMAdQB0ACAAUABhAHQAdABlAHIAbgAgAE4AWAAgAAFDHgRCBDoEQARLBEIEMARPBCAAMwRABDAEPQQ4BEYEMAQgAFAAYQByAHQAIABC"+
        "AG8AdQBuAGQAYQByAGkAZQBzAC4AAYDhFAQ7BE8EIABNAEkATABMAF8AVQBTAEUAUgAgAFYAMQAuADAAMwAgADgEQQQ/BD4EOwRMBDcEQwQ5BEIENQQgADAEMgRCBD4E"+
        "PAQwBEIEOARHBDUEQQQ6BEMETgQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCAAMwRABDAEPQQ4BEYELgAgABIEIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUACAAPAQ+BDYE"+
        "PQQ+BCAANwQwBDQEMARCBEwEIAA/BDsEPgRBBDoEPgRBBEIETAQgADIEQARDBEcEPQRDBE4ELgABPR8EQwRBBEIEMARPBCAAQQRCBEAEPgQ6BDAEIABQAGEAcgB0ACAA"+
        "QgBvAHUAbgBkAGEAcgBpAGUAcwAuAAFdHQQ1BCAAPQQwBDkENAQ1BD0EMAQgADgEQQRFBD4ENAQ9BDAETwQgADMENQQ+BDwENQRCBEAEOARPBCAAUABhAHIAdAAgAEIA"+
        "bwB1AG4AZABhAHIAaQBlAHMALgABfRgEQQQ/BD4EOwRMBDcEQwQ5BEIENQQgAEYENQQ/BD4ERwQ6BDgEIAA/BD4EOwQ9BEsERQQgAEAEUQQxBDUEQAQgADgEOwQ4BCAA"+
        "OgRABDgEMgRLBEUEIAAyBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABWx8EQAQ+BDIENQRABEwEQgQ1BCAAOgQ+BD4EQAQ0BDgEPQQwBEIESwQgAFAA"+
        "YQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACwAIAA6BD4EPQRCBEMEQAQgAAF1LgAgABIESwQxBDUEQAQ4BEIENQQgAD8EOwQ+BEEEOgRDBE4EIABGBDUEPwQ+BEcE"+
        "OgRDBCwAIAA/BDAEQAQwBDsEOwQ1BDsETAQ9BEMETgQgAFgAWQAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgABgKUtBDsENQQ8BDUEPQRCBEsEIABQAGEAcgB0"+
        "ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgAD0EMARFBD4ENARPBEIEQQRPBCAAPQQwBCAAQAQwBDcEPQRLBEUEIAAyBEsEQQQ+BEIEMARFBC4AIAAfBEAEPgQyBDUEQARM"+
        "BEIENQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCAAOgQ+BD0EQgRDBEAEMAQgAAEtEgRLBEAEPgQ2BDQENQQ9BD0EPgQ1BCAAQAQ1BDEEQAQ+BCAANAQ9BDAELgABPR0ENQQ+"+
        "BDQEPQQ+BDcEPQQwBEcEPQRLBDkEIABBBEIESwQ6BCAAMwRABDAEPQQ4BEYEIAA0BD0EMAQuAAGAiSAEMAQ3BEAESwQyBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIA"+
        "aQBlAHMALgAgAB8EQAQ+BDIENQRABEwEQgQ1BCwAIABHBEIEPgQgADIESwQxBEAEMAQ9BEsEIABGBDUEOwRLBDUEIABABFEEMQRABDAEIAA4BCAAOgRABDgEMgRLBDUE"+
        "LgABgIkaBDAENgQ0BDAETwQgAEEEQgRABD4EOgQwBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA0BD4EOwQ2BD0EMAQgADcEMAQ0BDAEMgQwBEIETAQg"+
        "AD4ENAQ4BD0EIAA3BDAEPAQ6BD0EQwRCBEsEOQQgADoEPgQ9BEIEQwRABC4AAV0gABQgIAA3BDAENAQwBDkEQgQ1BCAANwQ9BDAERwQ1BD0EOAQ1BCAAMgQgADwEPAQg"+
        "ADgEOwQ4BCAAJQAgADQEOAQwBDwENQRCBEAEMAQgAEQEQAQ1BDcESwQuAAEjRgBlAGUAZABzACAAJgAgAFMAcABlAGUAZABzACAAkiEgAAEjLgAgABIESwQxBDUEQAQ4"+
        "BEIENQQgADwEPAQvADwEOAQ9BAEBABUgADgEOwQ4BCAAJQAgAEMAdQB0AAEnLgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAPwQ+BDQEMARHBEMELgABgKsfBEAEPgQyBDUE"+
        "QARMBEIENQQgAEYAZQBlAGQAcwAgACYAIABTAHAAZQBlAGQAcwAuACAAHQRDBDYEPQRLBCAAMAQ6BEIEOAQyBD0ESwQ1BCAAPgQxBD4EQAQ+BEIESwQgADIEIABSAFAA"+
        "TQAgADgEIAAyBEAEMARJBDUEPQQ4BDUEIAA/BD4EIABHBDAEQQQ+BDIEPgQ5BCAAQQRCBEAENQQ7BDoENQQuAAFhHwRABD4EMgQ1BEAETARCBDUEIAA8BDAEOgRBBDgE"+
        "PAQwBDsETAQ9BEsENQQgAD4EMQQ+BEAEPgRCBEsEIAAyBCAARgBlAGUAZABzACAAJgAgAFMAcABlAGUAZABzAC4AAXkeBEIEOgQ7BE4ERwQ4BEIENQQgAD4EPwRCBDgE"+
        "PAQ4BDcEMARGBDgETgQgAD8EPgQ0BDAERwQ4BCAAPwRABDgEIABHAGUAbgBlAHIAYQB0AGUAIAA0BDsETwQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQALgABB0MA"+
        "dQB0AAANRQBuAGcAYQBnAGUAABFBAHAAcAByAG8AYQBjAGgAAA9SAGUAdAByAGEAYwB0AAB/FAQ7BE8EIABDAGwAZQBhAHIAYQBuAGMAZQAgAEMEOgQwBDYEOARCBDUE"+
        "IAA/BDsEPgRBBDoEPgRBBEIETAQsACAAPwQwBEAEMAQ7BDsENQQ7BEwEPQRDBE4EIABYAFkAIAAyBEsEMQRABDAEPQQ9BD4EOQQgAE0AQwBTAC4AAYCDFAQ7BE8EIABD"+
        "AGwAZQBhAHIAYQBuAGMAZQAgADIESwQxBDUEQAQ4BEIENQQgAEEAdQB0AG8AbQBhAHQAaQBjACAAOAQ7BDgEIABQAGwAYQBuAGUAIAAyBCAAPgQ/BDUEQAQwBEYEOAQ4"+
        "BCAAOwQ4BDEEPgQgADIEIABNAEMAUwAuAAGAkR8EOwQ+BEEEOgQ+BEEEQgRMBCAAQwBsAGUAYQByAGEAbgBjAGUAIAA0BD4EOwQ2BD0EMAQgADEESwRCBEwEIAAyBEsE"+
        "SAQ1BCAAMwRABDAEPQQ4BEYEIAA4BCAAMwQwBDEEMARABDgEQgQ+BDIEIAA0BDUEQgQwBDsEOAQuACAAWgAgADIEIABNAEMAUwAgAAENMAAuACMAIwAjACMAAA8sACAA"+
        "MgQ1BEAERQQgAAFrHgRCBDoEOwROBEcEOARCBDUEIABDAHUAdABjAG8AbQAuACAAIQQ/BDgEQAQwBDsETAQgAEMENgQ1BCAAQwRHBDgEQgRLBDIEMAQ1BEIEIABABDAE"+
        "NAQ4BEMEQQQgAEQEQAQ1BDcESwQuAAGAoSMEMQQ1BEAEOARCBDUEIABQAHIAZQBkAHIAaQBsAGwAIABQAG8AaQBuAHQAcwAuACAAFAQ7BE8EIAA8BDUEQQRCBDAEIAAy"+
        "BEUEPgQ0BDAEIAA3BDAENAQwBDkEQgQ1BCAAPgQ0BD0EQwQgAEIEPgRHBDoEQwQgAFIAZQBnAGkAbwBuACAAUwB0AGEAcgB0ACAAUABvAGkAbgB0AHMALgABgNMSBCAA"+
        "TgBvAG4AIABDAHUAdAB0AGkAbgBnACAATQBvAHYAZQBzACAAPgRBBEIEMAQyBEwEQgQ1BCAAPgQ0BDgEPQQgAEIEOAQ/BCAAMgRFBD4ENAQwBCAANAQ7BE8EIAAyBEEE"+
        "NQRFBCAAQwRABD4EMgQ9BDUEOQQuACAAFAQ7BE8EIAA/BDUEQAQyBD4EMwQ+BCAAMgRFBD4ENAQwBCAAMgRLBDEENQRABDgEQgQ1BCAAUwBhAG0AZQAgAGEAcwAgAEQA"+
        "ZQBmAGEAdQBsAHQALgABIUgAZQBsAGkAYwBhAGwAIABEAGkAYQBtAGUAdABlAHIAAICrTgBvAG4AIABDAHUAdAB0AGkAbgBnACAATQBvAHYAZQBzACAAkiEgAEUAbgBn"+
        "AGEAZwBlACAAkiEgAEMAbABvAHMAZQBkACAAQQByAGUAYQAuACAAEgRLBDEENQRABDgEQgQ1BCAASABlAGwAaQBjAGEAbAAsACAAUgBhAG0AcAAgAG8AbgAgAFMAaABh"+
        "AHAAZQAgADgEOwQ4BCAAUABsAHUAbgBnAGUALgABgLFOAG8AbgAgAEMAdQB0AHQAaQBuAGcAIABNAG8AdgBlAHMAIACSISAARQBuAGcAYQBnAGUALgAgABcEMAQ0BDAE"+
        "OQRCBDUEIAAyBEsEQQQ+BEIEQwQgADIERQQ+BDQEMAQgAD4EQgQgAD8EQAQ1BDQESwQ0BEMESQQ1BDMEPgQgAEMEQAQ+BDIEPQRPBCAAKABQAHIAZQB2AGkAbwB1AHMA"+
        "IABMAGUAdgBlAGwAKQAuAAEbRQBuAGcAYQBnAGUAIABIAGUAaQBnAGgAdAAAVx8EQAQ+BDIENQRABEwEQgQ1BCAAMgRLBEEEPgRCBEMEIAAyBEUEPgQ0BDAEIAAyBCAA"+
        "TgBvAG4AIABDAHUAdAB0AGkAbgBnACAATQBvAHYAZQBzAC4AAYCpHgRBBEIEMAQyBEwEQgQ1BCAAPgQ0BD0EQwQgAEIEPgRHBDoEQwQgAFIAZQBnAGkAbwBuACAAUwB0"+
        "AGEAcgB0ACAAUABvAGkAbgB0AHMAIAA4BDsEOAQgAEMENAQwBDsEOARCBDUEIABCBD4ERwQ6BDgEIAA0BDsETwQgADAEMgRCBD4EPAQwBEIEOARHBDUEQQQ6BD4EMwQ+"+
        "BCAAMgRFBD4ENAQwBC4AAT0fBEAEPgQyBDUEQARMBEIENQQgAFIAZQBnAGkAbwBuACAAUwB0AGEAcgB0ACAAUABvAGkAbgB0AHMALgABWR0ENQQ6BD4EQARABDUEOgRC"+
        "BD0ESwQ1BCAAOgQ+BD4EQAQ0BDgEPQQwBEIESwQgAFIAZQBnAGkAbwBuACAAUwB0AGEAcgB0ACAAUABvAGkAbgB0AHMALgABgS8SBDUEQARFBCAAOgQwBEAEPAQwBD0E"+
        "MAQgADcEMAQ0BDAEUQRCBCAAPwQ7BD4EQQQ6BD4EQQRCBEwEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuACAAEgRLBDEENQRABDgEQgQ1BCAAMgQ1BEAE"+
        "RQQ9BDgENQQgADoEQAQ+BDwEOgQ4BCAAOAQ7BDgEIAA3BDAENAQwBDkEQgQ1BCAAPwQ7BD4EQQQ6BD4EQQRCBEwEIAA9BDAEIAAyBDUEQARFBEMEIAA3BDAEMwQ+BEIE"+
        "PgQyBDoEOAQuACAAEgQgAFMAcABlAGMAaQBmAHkAIABGAGwAbwBvAHIAIABDBDoEMAQ2BDgEQgQ1BCAANAQ9BD4ELgAgAFoAIAAzBEAEMAQ9BDgERgQgAAERLAAgAFoA"+
        "IAA0BD0EMAQgAAEVLAAgAD8EQAQ4BD8EQwRBBDoEIAABgQkSBCAAQwB1AHQAIABEAGUAcAB0AGgAIAA+BEEEQgQwBDIETARCBDUEIABCBD4EOwRMBDoEPgQgAEMAbwBt"+
        "AG0AbwBuACAARABlAHAAdABoAC4AIAAcBDgEPQQ4BDwEMAQ7BEwEPQRLBDkEIABIBDAEMwQsACAAPgRCBDQENQQ7BEwEPQRLBDUEIAA+BEIEQQRCBEMEPwRLBCAAQQQy"+
        "BDUEQARFBEMEIAA4BCAAQQQ9BDgENwRDBCAAOAQgAD8EQAQ4BEAEMARJBDUEPQQ4BDUEIAA/BEAEOAQ/BEMEQQQ6BDAEIAA9BDUEIAA/BD4ENAQ0BDUEQAQ2BDgEMgQw"+
        "BE4EQgRBBE8ELgABgJUSBCAAQwB1AHQAIABEAGUAcAB0AGgAIAAyBEsEMQQ1BEAEOARCBDUEIABDAG8AbgBzAHQAYQBuAHQAIABBBCAASAQwBDMEPgQ8BCAAPwQ+BCAA"+
        "WgAgADgEOwQ4BCAARgBsAG8AbwByACAATwBuAGwAeQAgADQEOwRPBCAAPgQ0BD0EPgQzBD4EIABBBDsEPgRPBC4AAYERFAQ7BE8EIABTAFAASQBSAEEATABfAFAATwBD"+
        "AEsARQBUACAANwQwBDQEMAQyBDAEOQRCBDUEIAA6BDAEQAQ8BDAEPQQgADgEIAA+BEEEQgRABD4EMgQ6BDgEIAAyBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBl"+
        "AHMALgAgAB4EQgQ0BDUEOwRMBD0ESwQ1BCAAQgBsAGEAbgBrACwAIABDAGgAZQBjAGsAIAA4BCAAVAByAGkAbQAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA9BDUEIAA/"+
        "BD4ENAQ0BDUEQAQ2BDgEMgQwBE4EQgRBBE8ELgAgAB4EMQQ9BDAEQARDBDYENQQ9BD4EIAABIVEATQBfAFMAUABJAFIAQQBMAF8AUABMAEEATgBBAFIAAF0eBEIEQQRD"+
        "BEIEQQRCBDIEQwQ1BEIEIABQAG8AcwB0AFQAbwBvAGwAUABhAHQAaABFAHgAaQB0ACAAUQBNAF8AUwBQAEkAUgBBAEwAXwBQAEwAQQBOAEEAUgAuAAGAmxQEOwRPBCAA"+
        "UwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAgAD0EQwQ2BD0EMAQgAEQEOAQ6BEEEOARABD4EMgQwBD0EPQQwBE8EIAA+BEEETAQgADgEPQRBBEIEQARDBDwENQQ9BEIE"+
        "MAQgADIENAQ+BDsETAQgACsAWgAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgABgQEeBEIEOgQ7BE4ERwQ4BEIENQQgADQEPgQ/BD4EOwQ9BDgEQgQ1BDsETAQ9"+
        "BEsENQQgAD8EQAQ+BEUEPgQ0BEsELAAgAD4EMQRABDAEMQQ+BEIEOgRDBCAAQgQ+BDsETAQ6BD4EIABBBEIENQQ9BD4EOgQsACAAMgBEACAASQBQAFcAIAA4BCAAQQQ8"+
        "BDUESQQ1BD0EOAQ1BCAANAQ9BDAELgAgACEEPAQ1BEkENQQ9BDgENQQgADQEPQQwBCAANwQwBDQEMARRBEIEQQRPBCAARwQ1BEAENQQ3BCAARgBpAG4AYQBsACAARgBs"+
        "AG8AbwByACAAUwB0AG8AYwBrAC4AAWUUBDsETwQgAEMAdQB0ACAARABpAHIAZQBjAHQAaQBvAG4AIAAyBEsEMQQ1BEAEOARCBDUEIABDAGwAaQBtAGIAIAA4BDsEOAQg"+
        "AEMAbwBuAHYAZQBuAHQAaQBvAG4AYQBsAC4AARFTAHQAZQBwAG8AdgBlAHIAAF8UBDsETwQgAFMAdABlAHAAbwB2AGUAcgAgADIESwQxBDUEQAQ4BEIENQQgAEMAbwBu"+
        "AHMAdABhAG4AdAAgADgEOwQ4BCAAJQAgAFQAbwBvAGwAIABGAGwAYQB0AC4AAR1DAG8AcgBuAGUAcgAgAEMAbwBuAHQAcgBvAGwAAE0dBEMENgQ9BDAEIAA6BD4EPQRG"+
        "BDUEMgQwBE8EIABEBEAENQQ3BDAEIABBBCAAPwQ7BD4EQQQ6BDgEPAQgAEIEPgRABEYEPgQ8BC4AAVsiBEAENQQxBEMENQRCBEEETwQgAD8EQAQwBDIEPgRABDUENgRD"+
        "BEkEMARPBCAARARABDUENwQwBCAAQQQgADIEQAQwBEkENQQ9BDgENQQ8BCAAQwBMAFcALgABgLkfBEAEPgQyBDUEQARMBEIENQQgAEQALgAgABIEIABNBEIEPgQ5BCAA"+
        "MgQ1BEAEQQQ4BDgEIAA9BEMENgQ9BDAEIABGBDgEOwQ4BD0ENARABDgERwQ1BEEEOgQwBE8EIABEBEAENQQ3BDAEIABBBCAAPwQ7BD4EQQQ6BDgEPAQgAEIEPgRABEYE"+
        "PgQ8BCAAMQQ1BDcEIABDBDMEOwQ+BDIEPgQzBD4EIABABDAENAQ4BEMEQQQwBC4AAWEUBDsEOAQ9BDAEIABABDUENgRDBEkENQQ5BCAARwQwBEEEQgQ4BCAAPAQ1BD0E"+
        "TARIBDUEIAAzBDsEQwQxBDgEPQRLBCAARARABDUENwQ1BEAEPgQyBDAEPQQ4BE8ELgABYyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAA0BDIEOAQ2BDUEPQQ4BDkE"+
        "LgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAASAQwBDMEIAA4BCAAMgRABDUENwQwBD0EOAQ1BC4AAUchBDsEOARIBDoEPgQ8BCAANAQ7BDgEPQQ9BD4ENQQgAD0EMAQ6BDsE"+
        "PgQ9BD0EPgQ1BCAAMgRABDUENwQwBD0EOAQ1BC4AAYClHQQ1BDQEPgRBBEIEMARCBD4ERwQ9BD4EIAA0BDsEOAQ9BEsEIAA0BDsETwQgAFIAYQBtAHAAIABvAG4AIABT"+
        "AGgAYQBwAGUALgAgACMEPAQ1BD0ETARIBDgEQgQ1BCAASAQwBDMEIAA/BD4EIABaACAAOAQ7BDgEIAA/BEAEPgQyBDUEQARMBEIENQQgAEMEMwQ+BDsEIAAyBEUEPgQ0"+
        "BDAELgABRR8EQAQ+BDIENQRABEwEQgQ1BCAAMQQ1BDcEPgQ/BDAEQQQ9BEMETgQgADIESwRBBD4EQgRDBCAAOAQgAE0AQwBTAC4AAWchBDsEOARIBDoEPgQ8BCAAPAQ9"+
        "BD4EMwQ+BCAAMgQ4BEIEOgQ+BDIEIAAyBEAENQQ3BDAEPQQ4BE8ELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABEsELgABVx8EQAQ+BDIENQRA"+
        "BEwEQgQ1BCAANAQ7BDgEPQRDBCAAOAQgAEMEMwQ+BDsEIAA9BDAEOgQ7BD4EPQQ9BD4EMwQ+BCAAMgRABDUENwQwBD0EOARPBC4AATMdBDUEOAQ3BDIENQRBBEIEPQRL"+
        "BDkEIABCBDgEPwQgADIEQAQ1BDcEMAQ9BDgETwQuAAETUQBNAF8AUwBQAEkAUgBBAEwAADsdBEMENgQ9BDAEIAA+BD8ENQRABDAERgQ4BE8EIABTAFAASQBSAEEATABf"+
        "AFAATwBDAEsARQBUAC4AAUMdBDAENwQ9BDAERwRMBEIENQQgAD8EOwQ+BEEEOgRDBE4EIAA6BD4EPQRGBDUEMgRDBE4EIABEBEAENQQ3BEMELgABgOMtBEIEPgQgAD4E"+
        "PwQ1BEAEMARGBDgETwQgADgENwQgAEEEQgQwBEAEPgQzBD4EIABIBDAEMQQ7BD4EPQQwBCAAMQQ1BDcEIAA9BDAEQQRCBEAEPgQ1BDoELgAgACEEPgQ3BDQEMAQ5BEIE"+
        "NQQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQAIAA4BDcEIABRAE0AXwBTAFAASQBSAEEATAAgAFYAMQAuADAANwAgADgEIABDBDoEMAQ2BDgEQgQ1BCAAPwQwBEAE"+
        "MAQ8BDUEQgRABEsEIAAyBCAATgBYAC4AASNOAFgAIAA9BDUEIAAyBEsENAQwBDsEIAA/BEMEQgRMBC4AAQ9zAHAAaQBuAGQAbABlAAAdYwBvAG0AbQBhAG4AZABfAHMA"+
        "dABhAHQAdQBzAAANQQBjAHQAaQB2AGUAABlzAHAAaQBuAGQAbABlAF8AbQBvAGQAZQAAB1IAUABNAAAjcwBwAGkAbgBkAGwAZQBfAGQAaQByAGUAYwB0AGkAbwBuAAAH"+
        "QwBMAFcAABtzAHAAaQBuAGQAbABlAF8AcwBwAGUAZQBkAAAncwBwAGkAbgBkAGwAZQBfAG0AYQB4AGkAbQB1AG0AXwByAHAAbQAAgKkSBCAAPwRDBEIEOAQgADUEQQRC"+
        "BEwEIAA0BD4EPwQ+BDsEPQQ4BEIENQQ7BEwEPQRLBDUEIAA6BD4EPAQwBD0ENARLBC4AIAAjBDEENQRABDgEQgQ1BCAAVQBEAEUAIAA4BCAAPQQ1BEEEQgQwBD0ENAQw"+
        "BEAEQgQ9BEsENQQgAEEEPgQxBEsEQgQ4BE8EIAA4BDcEIAA+BD8ENQRABDAERgQ4BDgELgABPU4AWAAgAD0ENQQgADIENQRABD0EQwQ7BCAAPwRDBEIETAQgADQEOwRP"+
        "BCAAPgRHBDgEQQRCBDoEOAQuAAFFHQQ1BCAAQwQ0BDAEOwQ+BEEETAQgAD8EQAQ+BDIENQRABDgEQgRMBCAAPgRHBDgEQQRCBDoEQwQgAD8EQwRCBDgELgABSR4EQQRC"+
        "BDAEOwQ4BEEETAQgAEEEPgQxBEsEQgQ4BE8EIAA/BD4EPAQ4BDwEPgQgADwEMARABDoENQRABD4EMgQgAE4AWAAuAAE5TgBYACAAPQQ1BCAAMgRLBDQEMAQ7BCAAPwRD"+
        "BEIETAQgADQEOwRPBCAANwQwBD8EOARBBDgELgABd04AWAAgAD0ENQQgAD8EPgQ0BEIEMgQ1BEAENAQ4BDsEIAA0BD4EPwRDBEEEOgQ4BCAANARDBDMELgAgAB8EQAQ+"+
        "BDIENQRABEwEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABEsEIAA+BD8ENQRABDAERgQ4BDgELgABP04AWAAgADgENwQ8BDUEPQQ4BDsEIAA6BD4EOwQ4BEcENQRBBEIEMgQ+"+
        "BCAANAQyBDgENgQ1BD0EOAQ5BC4AAV0eBDEEPQQwBEAEQwQ2BDUEPQRLBCAAPwQ+BEEEQgQ+BEAEPgQ9BD0EOAQ1BCAAOgQ+BDwEMAQ9BDQESwQgAD8ENQRABDUENAQg"+
        "AEEEPwQ4BEAEMAQ7BEwETgQuAAFxHQQ1BEIEIAA6BD4EPAQwBD0ENARLBCAAPgQxBD4EQAQ+BEIEPgQyBCAAQQQ/BDgEQAQwBDsEOAQuACAAHwRABD4EMgQ1BEAETARC"+
        "BDUEIAA/BD4ENAQ6BDsETgRHBDUEPQQ4BDUEIABEAEwATAAuAAFTHwRABD4EMgQ1BEAETARCBDUEIAA+BDEEPgRABD4EQgRLBCAAOAQgAD0EMAQ/BEAEMAQyBDsENQQ9"+
        "BDgENQQgAEgEPwQ4BD0ENAQ1BDsETwQuAAExTgBYACAAOAQ3BDwENQQ9BDgEOwQgAEIEOAQ/BCAANAQyBDgENgQ1BD0EOARPBCAAAW8fBEAEPgQyBDUEQAQ6BDAEIAA6"+
        "BD4EPgRABDQEOAQ9BDAEQgQgADgEOwQ4BCAAPwQ+BDQEMARHBDgEIAA/BD4EQQQ7BDUEIAA3BDAEPwQ4BEEEOAQgAD0ENQQgAD8EQAQ+BDkENAQ1BD0EMAQuAAE1TgBY"+
        "ACAAOAQ3BDwENQQ9BDgEOwQgAD8EMARABDAEPAQ1BEIEQARLBCAANARDBDMEOAQuAAFBFwQwBD8EOARBBEwEIAA+BD8ENQRABDAERgQ4BDgEIAA9BDUEIAA/BD4ENARC"+
        "BDIENQRABDYENAQ1BD0EMAQuAAETHgQ/BDUEQAQwBEYEOARPBCAAAUMgADMEPgRCBD4EMgQwBC4AIAAfBDUEQAQ1BEEERwRRBEIEIABHBDUEQAQ1BDcEIABHAGUAbgBl"+
        "AHIAYQB0AGUALgABDy0EQgQwBD8EIAAUICAAARUfBEAEPgQzBEAEMAQ8BDwEMAQgAAEbIAAgACAAtwAgACAAIAAcBDUEQgQ+BDQEIAABIyAAIAAgALcAIAAgACAAEwQ1"+
        "BD4EPAQ1BEIEQAQ4BE8EIAABFxgEPQRBBEIEQARDBDwENQQ9BEIEIAABESAAIAAgALcAIAAgACAA2AABFSAAPAQ8BCAAIAAgALcAIAAgACAAARMSBEEEQgRABDUERwQ9"+
        "BD4ENQQBER8EPgQ/BEMEQgQ9BD4ENQQBR1MAcABpAHIAYQBsACAAUABvAGMAawBlAHQAIAAgACAAtwAgACAAIABaACAAMwRABDAEPQQ4BEYEIAAyBCAATQBDAFMAIAAB"+
        "NyAAIAAgALcAIAAgACAAFwQwBDQEMAQ9BD0ESwRFBCAAPwQ7BD4EQQQ6BD4EQQRCBDUEOQQgAAEbIAAgACAAtwAgACAAIABaACAANAQ9BDAEIAABFR8EPgQgADoEPgQ9"+
        "BEIEQwRABEMEASsfBEAETwQ8BD4EQwQzBD4EOwRMBD0EMARPBCAAQQQ/BDgEQAQwBDsETAQBISEEPwQ4BEAEMAQ7BEwEIAAQBEAERQQ4BDwENQQ0BDAEAR0gACAAIAC3"+
        "ACAAIAAgABMEQAQwBD0EOARGBCAAASEgACAAIAC3ACAAIAAgACMERwQwBEEEQgQ6BD4EMgQgAAEhIAAgACAAtwAgACAAIAAUBDIEOAQ2BDUEPQQ4BDkEIAABJ1oAIAAy"+
        "BCAATQBDAFMAIAAgACAAtwAgACAAIAASBDUEQARFBCAAAS8gACAAIAC3ACAAIAAgABQEPQQ+BCAAQQQgAD8EQAQ4BD8EQwRBBDoEPgQ8BCAAARsgACAAIAC3ACAAIAAg"+
        "AB4EQgQyBD4ENAQgAAENKAQwBDMEIABaACAAASEgADwEPAQgACAAIAC3ACAAIAAgACEEOwQ+BFEEMgQgAAEdIAAgACAAtwAgACAAIAAoBDAEMwQgAFgAWQAgAAEXIAA8"+
        "BDwEIAAoADcEMAQ0BDAEPQQgAAEDKQAAJR8EQAQ4BD8EQwRBBDoEIAA9BDAEIABBBEIENQQ9BDoEQwQgAAEjIAA8BDwEIAAgACAAtwAgACAAIAAdBDAEIAA0BD0EPgQg"+
        "AAEvIAA8BDwEIAAgACAAtwAgACAAIAAeBDEERQQ+BDQEIABBBEIENQQ9BDoEOAQgAAERMgRLBDoEOwROBEcENQQ9BAEPMgQ6BDsETgRHBFEEPQQBD1IAIAAyBCAAWABZ"+
        "ACAAARUQBDQEMAQ/BEIEOAQyBD0ESwQ5BAEbJAQ4BDoEQQQ4BEAEPgQyBDAEPQQ9BEsEOQQBPyAAIAAgALcAIAAgACAAJwQwBEEEQgRMBCAAQAQwBDQEOARDBEEEPgQy"+
        "BCAAQwQ8BDUEPQRMBEgENQQ9BDAEAR8SBDgEPQRCBD4EMgQ+BDUELAAgAEYENQQ9BEIEQAQBIx0EMAQ6BDsEPgQ9BD0EPgQ1BCwAIAA9BDAERwQwBDsEPgQBKRIENQRA"+
        "BEIEOAQ6BDAEOwRMBD0EPgQ1BCwAIAA9BDAERwQwBDsEPgQBKx8EPgQgAEIEQAQwBDUEOgRCBD4EQAQ4BDgELAAgAD0EMARHBDAEOwQ+BAEZIABYAFkAIAAyBCAATQBD"+
        "AFMAIAAgACAAAQ8gACAAIAC3ACAAIAAgAAEJEAQyBEIEPgQBHxIESwQxBEAEMAQ9BD4EIAAyBEAEQwRHBD0EQwROBAE3UgBhAG0AcAAgAG8AbgAgAFMAaABhAHAAZQAg"+
        "ACAAIAC3ACAAIAAgAB0EMAQ6BDsEPgQ9BCAAAQOwAAEXFAQ7BDgEPQQwBCAARQQ+BDQEMAQgAAEbIAQwBDQEOARDBEEEIAAyBDgEPQRCBDAEIAABIyAAPAQ8BCAAIAAg"+
        "ALcAIAAgACAAHQQwBDoEOwQ+BD0EIAABH7AAIAAgACAAtwAgACAAIAAQBDcEOAQ8BEMEQgQgAAEFUwAgAAAhIAA+BDEELwA8BDgEPQQgACAAIAC3ACAAIAAgAEYAIAAB"+
        "LyAAPAQ8BC8APAQ4BD0EIAAgACAAtwAgACAAIAAdBDAEIAAyBEUEPgQ0BDUEIAABDyAAPAQ8BC8APAQ4BD0EAWMiBEAEMAQ1BDoEQgQ+BEAEOARPBCAAPwRABD4EMgQ1"+
        "BEAENQQ9BDAELgAgABQEPgQ/BEMEQQQ6BDgEIAAyBD0EQwRCBEAETAQgADgEIAA9BDAEQARDBDYEQwQgAD8EPgQgAAEJIAA8BDwELgABgMcfBEAEPgQzBEAEMAQ8BDwE"+
        "PQQ+BDMEPgQgAEEEPgRFBEAEMAQ9BDUEPQQ4BE8EIAA0BDUEQgQwBDsEOAQgAD0ENQRCBC4AIAAfBD4EQQQ7BDUEIAA4BDcEPAQ1BD0ENQQ9BDgEOQQgAD8EQAQ+BDIE"+
        "NQRABEwEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA4BCAANwQwBD8EQwRBBEIEOARCBDUEIABHAGUAbgBlAHIAYQB0AGUALgABgOMfBDUEQAQ1"+
        "BDQEIAAyBEsEMgQ+BDQEPgQ8BCAAIwQfBCAAPwRABD4EMgQ1BEAETARCBDUEIAAyBCAATgBYACAAQQRKBFEEPAQgADwEMARCBDUEQAQ4BDAEOwQwBCwAIAA+BEEEQgQw"+
        "BEIEOgQ4BCwAIAA/BDUEQAQ1BEUEPgQ0BEsEIAA4BCAAQQRCBD4EOwQ6BD0EPgQyBDUEPQQ4BE8EIABBBCAANAQ1BEIEMAQ7BEwETgQsACAAPgQ/BEAEMAQyBDoEPgQ5"+
        "BCAAOAQgAD4EQQQ9BDAEQQRCBDoEPgQ5BC4AAVsfBDAEQAQwBDwENQRCBEAESwQgAFYAMQAuADAANwAgADcEMAQ0BDAETgRCBEEETwQgADIEIABBBDAEPAQ+BDkEIAA+"+
        "BD8ENQRABDAERgQ4BDgEIABOAFgALgABIR4EMQQ9BD4EMgQ4BEIENQQgAEAEMARBBEcEUQRCBC4AAS8SBEsEMQQ1BEAEOARCBDUEIABTAFAASQBSAEEATABfAFAATwBD"+
        "AEsARQBUAC4AARUfBDAEQAQwBDwENQRCBEAESwQgAAEHIAC3ACAAAW0hBD0EOAQ8BDgEQgQ1BCAAMQQ7BD4EOgQ4BEAEPgQyBDoEQwQgAD8EQwRCBDgEIAAyBCAATgBY"+
        "ACwAIABHBEIEPgQxBEsEIAA4BDcEPAQ1BD0EOARCBEwEIAA+BD8ENQRABDAERgQ4BE4ELgABYR8EQAQ+BDIENQRABEwEQgQ1BCAAQgQ4BD8EIAA+BD8ENQRABDAERgQ4"+
        "BDgEIAA4BCAANQRRBCAAQAQ+BDQEOARCBDUEOwRMBEEEOgQ4BDUEIAAzBEAEQwQ/BD8ESwQuAAFzEgQgAD4EPwQ1BEAEMARGBDgEOAQgAD4EQgRBBEMEQgRBBEIEMgRD"+
        "BDUEQgQgAFAAbwBzAHQAVABvAG8AbABQAGEAdABoAEUAeABpAHQAIABRAE0AXwBTAFAASQBSAEEATABfAFAATABBAE4AQQBSAC4AARFHAGUAbgBlAHIAYQB0AGUAADVO"+
        "AFgAIAA9BDUEIAA/BD4ENARCBDIENQRABDQEOAQ7BCAAPwQ1BEAENQRBBEcEUQRCBC4AAR8nBEIENQQ9BDgENQQgADQEMgQ4BDYENQQ9BDgEOQQBJR8EQAQ+BDIENQRA"+
        "BDoEMAQgADcEMAQyBDUEQARIBDUEPQQwBAFXHgRCBDoEMARCBCAAPQQ1BCAAPwQ+BDQEQgQyBDUEQAQ2BDQEUQQ9BC4AIAAfBEAEPgQyBDUEQARMBEIENQQgADQENQRA"+
        "BDUEMgQ+BCAAQwBBAE0ALgABJxgENwQ8BDUEPQQ1BD0EOARPBCAAPgRCBDwENQQ9BDUEPQRLBC4AAUMfBEAEPgQyBDUEQARMBEIENQQgAEAENQQ3BEMEOwRMBEIEMARC"+
        "BCAAPgRCBDwENQQ9BEsEIAAyBCAAQwBBAE0ALgABIR8EQAQ+BDIENQRABDoEMAQgAEMEQQQ7BD4EMgQ4BDkEARtRAE0AXwBTAFAAXwBWAEUAUgBTAEkATwBOAAANUQBN"+
        "AF8AUwBQAF8AACcfBEAEPgQyBDUEQARMBEIENQQgAD8EMARABDAEPAQ1BEIEQAQgAAEPVgBFAFIAUwBJAE8ATgAAgKUSBEsENAQ1BDsEOARCBDUEIABTAFAASQBSAEEA"+
        "TABfAFAATwBDAEsARQBUACAAMgQgAD0EMAQyBDgEMwQwBEIEPgRABDUEIAA4BCAANwQwBD8EQwRBBEIEOARCBDUEIABOAFgAXwBTAHAAaQByAGEAbABfAFAAbwBjAGsA"+
        "ZQB0AC4AYwBzACAANAQ7BE8EIAA9BDAEQQRCBEAEPgQ5BDoEOAQuAAEJTQBPAEQARQAAC0UATgBUAFIAWQAAC0MATABJAE0AQgAAC0YASQBYAEUARAAADUYASQBOAEkA"+
        "UwBIAAAHUABDAFQAAAlTAFQARQBQAAALRABFAFAAVABIAAAFRABaAAANQgBPAFQAVABPAE0AAAlTAEkARABFAAAJRgBFAEUARAAADVAATABVAE4ARwBFAAAJUwBBAEYA"+
        "RQAAC0IATABFAE4ARAAAC0EATgBHAEwARQAAA1IAAAdSAFUATgAABUEAWgAADU0AQQBOAFUAQQBMAAADWAAAA1kAABVPAFYARQBSAFIASQBEAEUAXwBaAAALRgBMAE8A"+
        "TwBSAAAFDQAKAAADCgAADRQEPQQ+BCAAWgAgAAEfIAAgACAAtwAgACAAIAASBEUEPgQ0BCAAWABZACAAARUTBDUEPgQ8BDUEQgRABDgETwQgAAEVPQQ1BCAAMgRLBDEE"+
        "QAQwBD0EMAQBGyAAIAAgALcAIAAgACAAJARABDUENwQwBCAAARETBDsEQwQxBDgEPQQwBCAAARsgACAAIAC3ACAAIAAgACgEMAQzBCAAWgAgAAEVIAAgACAAtwAgACAA"+
        "IABYAFkAIAABByAAPAQ8BAEHJQAgAEQAABMgACAAIAC3ACAAIAAgAFIAIAABERIEOAQ9BEIEPgQyBD4ENQQBEx0EMAQ6BDsEPgQ9BD0EPgQ1BAEZEgQ1BEAEQgQ4BDoE"+
        "MAQ7BEwEPQQ+BDUEAR8gACAAIAC3ACAAIAAgAFIAIAAyBDgEPQRCBDAEIAABGSAAIAAgALcAIAAgACAAIwQzBD4EOwQgAAEbIAAgACAAtwAgACAAIAAUBDsEOAQ9BDAE"+
        "IAABHSAAIAAgALcAIAAgACAAEAQ3BDgEPARDBEIEIAABOx0EMARBBEIEQAQ+BDkEQgQ1BCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAgADIEIABOAFgALgABHTAA"+
        "LgAjACMAIwAjACMAIwAjACMAIwAjACMAIwAARx0EMAQ3BD0EMARHBEwEQgQ1BCAAMwRABEMEPwQ/BEsEIAA0BDsETwQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQA"+
        "LgABMx0EMAQ3BD0EMARHBEwEQgQ1BCAAOgQ+BD0ERgQ1BDIEQwROBCAARARABDUENwRDBC4AAUMdBDUEIABDBDQEMAQ7BD4EQQRMBCAAQQQ+BDcENAQwBEIETAQgAE0E"+
        "OwQ1BDwENQQ9BEIESwQgAD4EOgQ9BDAELgABCUUARABJAFQAACseBEgEOAQxBDoEMAQgAE0EOwQ1BDwENQQ9BEIEMAQgAD4EOgQ9BDAEIAABDVMAVABBAFQASQBDAAAN"+
        "QgBVAFQAVABPAE4AABFDAE8ATQBCAE8AQgBPAFgAAC0SBEsEMQQ1BEAEOARCBDUEIAAzBEAEQwQ/BD8EQwQgAEEEIABNAEMAUwAmIAED2AABByAAIAAgAAA7HQQ1BCAA"+
        "PgQ/BEAENQQ0BDUEOwRRBD0EIABABDAEMQQ+BEcEOAQ5BCAAPAQ+BD0EOARCBD4EQAQuAAERUwBlAGcAbwBlACAAVQBJAAAdGgQ+BD8EOARABD4EMgQwBEIETAQgADIE"+
        "QQRRBAEPFwQwBDoEQARLBEIETAQBLRMENQQ+BDwENQRCBEAEOARPBCAAOAQgADgEPQRBBEIEQARDBDwENQQ9BEIEARUUBD0EPgQgAFoALAAgAE0AQwBTAAEnRgBsAG8A"+
        "bwByACAAtwAgAFoAIAA0BD0EMAQgADIEIABNAEMAUwABHRIENQRABEUEIAA/BD4EIABCBD4ERwQ6BDUEJiABEx8EQAQ+BDMEQAQwBDwEPAQwBAELHAQ1BEIEPgQ0BAEf"+
        "EwQ1BD4EPAQ1BEIEQAQ4BE8EIAC3ACAATQBDAFMAAQskBEAENQQ3BDAEARtTAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0AAArQwB1AHQAIABQAGEAdAB0AGUAcgBuACAA"+
        "twAgAEEEPwQ4BEAEMAQ7BEwEASlTAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0ACAAtwAgABAEMgRCBD4EAR0aBEAEQwQzBCAAtwAgABAEQARFBDgEPAQ1BDQEAS8aBDIE"+
        "MAQ0BEAEMARCBCAALwAgAD8EQARPBDwEPgRDBDMEPgQ7BEwEPQQ4BDoEAS8fBD4EIAA6BD4EPQRCBEMEQARDBCAAQQQgAD4EQQRCBEAEPgQyBDoEMAQ8BDgEARkkBEAE"+
        "NQQ3BDUEQAQ+BDIEMAQ9BDgENQQBDSgEMAQzBCAAWABZAAEFMgA1AAAPFQQ0BDgEPQQ4BEYESwQBBTwEPAQBFxMEOwRDBDEEOAQ9BDAELAAgADwEPAQBEygEMAQzBCAA"+
        "WgAsACAAPAQ8BAEDMQAAFVIAIAAyBCAAWABZACwAIAA8BDwEAQMzAAAVIQQ6BEAEQwQzBDsENQQ9BDgETwQBFRAENAQwBD8EQgQ4BDIEPQRLBDUEARskBDgEOgRBBDgE"+
        "QAQ+BDIEMAQ9BD0ESwQ1BAEnFwQwBDcEPgRABCAAPQQwBDQEIABCBDUEOwQ+BDwELAAgADwEPAQBBTEAMAAAFSEEQgQ1BD0EOgQwBCwAIAA8BDwEAQMwAAAPFAQ9BD4E"+
        "LAAgADwEPAQBKR4EMQRFBD4ENAQgAEEEQgQ1BD0EOgQ4BCAAMgQgADoEPgQ9BEYENQQBIxIEQAQ1BDcEMAQ9BDgENQQgADgEIABABDUENgQ4BDwESwQBGSIEOAQ/BCAA"+
        "MgRABDUENwQwBD0EOARPBAElHQQwBDoEOwQ+BD0EPQQ+BDUEIAC3ACAANwQ4BDMENwQwBDMEARlYAFkAIAAyBCAATQBDAFMALAAgADwEPAQBFyIEPgRHBDoEMAQgADIE"+
        "IABOAFgAJiABF1IAIAAyBDgEPQRCBDAELAAgADwEPAQBAzIAABMdBDAEOgQ7BD4EPQQsACAAsAABExQEOwQ4BD0EMAQsACAAPAQ8BAEDNgAAExAENwQ4BDwEQwRCBCwA"+
        "IACwAAETUwAsACAAPgQxBC8APAQ4BD0EARNGACwAIAA8BDwELwA8BDgEPQQBH0YAIAAyBEUEPgQ0BDAELAAgADwEPAQvADwEOAQ9BAEfIgRABDAENQQ6BEIEPgRABDgE"+
        "TwQgADIEIABYAFkAAXUhBDgEPQQ4BDkEIAAUICAAPwRDBEIETAQgAEYENQQ9BEIEQAQwBCAAIAAgACAAIAAgALcAIAAgACAAIAAgACAAHgRABDAEPQQ2BDUEMgRLBDkE"+
        "IAAUICAAMgRFBD4ENAQgADgEIAA+BEEEQgQwBEIEPgQ6BAGAgRIEIAA+BDoEPQQ1BCAATgBYACAAPgRBBEIEMAQyBEwEQgQ1BCAARgBvAGwAbABvAHcAIABQAGEAcgB0"+
        "ACAAOAQgAEYAbABvAG8AcgAgAE8AbgBsAHkALgAgACgEMAQzBCAANwQwBDQEMARRBEIEQQRPBCAANwQ0BDUEQQRMBC4AAQ0eBEIERwRRBEIEJiABFSAEMARBBEEERwQ4"+
        "BEIEMARCBEwEARcfBDUEQAQ1BEEERwQ4BEIEMARCBEwEASMfBD4EQQRCBEAEPgQ4BEIETAQgAEEEPwQ4BEAEMAQ7BEwEARMhBD4ERQRABDAEPQQ4BEIETAQBDR4EQgQ8"+
        "BDUEPQQwBAEfHQQwBEcEMAQ7BD4EIAAyBEAENQQ3BDAEPQQ4BE8EARcmBDUEPQRCBEAEIAAyBDgEPQRCBDAEAQ0gALcAIABNAEMAUwABDyAAtwAgABAEMgRCBD4EARMa"+
        "BD4EPQRCBEMEQAQ+BDIEIAABISAAIAAgALcAIAAgACAAWgAgADMEQAQwBD0EOARGBCAAAS0gBDAENwQ9BEsENQQgAEEEPwQ+BEEEPgQxBEsEIAA3BDAENAQwBD0EOARP"+
        "BAEhHwQ7BD4EQQQ6BD4EQQRCBEwEIAA3BDAENAQwBD0EMAQBGxAEMgRCBD4EPwQ7BD4EQQQ6BD4EQQRCBEwEAUkSBEsEQQQ+BEIEQwQgADQEPQQwBCAANwQwBDQEMARR"+
        "BEIEIABGAGwAbwBvAHIAIAAyBCAAPgQ/BDUEQAQwBEYEOAQ4BC4AIAABa6sAFAQ9BD4EIABaALsAIAA/BD4EIABDBDwEPgQ7BEcEMAQ9BDgETgQgAEEEPgQyBD8EMAQ0"+
        "BDAENQRCBCAAQQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBE4EIAA6BD4EPQRCBEMEQAQwBC4AIAABgLkjBDoEMAQ2BDgEQgQ1BCAAPgQxBDUEIAA6BD4EPgRABDQEOAQ9BDAE"+
        "QgRLBCAAMgRFBD4ENAQwBCAAMgQgAE0AQwBTACAAOAQ7BDgEIAA+BEEEQgQwBDIETARCBDUEIAA+BDEENQQgAD8EQwRBBEIESwQ8BDgELgAgABAENwQ4BDwEQwRCBCAA"+
        "PgRCBEEERwQ4BEIESwQyBDAENQRCBEEETwQgAD4EQgQgACsAWAAgAE0AQwBTAC4AAYEbFAQ7BE8EIAA/BDsEPgRBBDoEPgQzBD4EIAA0BD0EMAQgADgEIAAyBDUEQARC"+
        "BDgEOgQwBDsETAQ9BEsERQQgAEEEQgQ1BD0EPgQ6BC4AIAASBEEENQQgADIEPQRDBEIEQAQ1BD0EPQQ4BDUEIAAzBEAEMAQ9BDgERgRLBCAAOARBBDoEOwROBEcEMARO"+
        "BEIEQQRPBC4AIAAfBDUEQAQ1BDQEIAAyBEsEMgQ+BDQEPgQ8BCAAIwQfBCAAPwRABD4EMgQ1BEAETARCBDUEIAA3BDAEMwQ+BEIEPgQyBDoEQwQsACAAOAQ9BEEEQgRA"+
        "BEMEPAQ1BD0EQgQgADgEIAA+BEEEPQQwBEEEQgQ6BEMEIAAyBCAATgBYAC4AASEXBDAEPwQ+BDsEPQQ4BEIENQQgAD8EPgQ7BDUEIACrAAEFuwAuAAFRIQQ9BDAERwQw"+
        "BDsEMAQgADIESwQxBDUEQAQ4BEIENQQgADMEQARDBD8EPwRDBCAAMwQ1BD4EPAQ1BEIEQAQ4BDgEIABBBCAATQBDAFMALgABCxQEPQQ+BCAAWgABIR8EQAQ+BDIENQRA"+
        "BEwEQgQ1BCAAWgAgADQEPQQwBC4AAQ8TBDsEQwQxBDgEPQQwBAELKAQwBDMEIABaAAELFwQwBDcEPgRABAEXUgAgAD8ENQRABDUERQQ+BDQEPgQyBAENIQRCBDUEPQQ6"+
        "BDAEAQcUBD0EPgQBD1IAIAAyBDgEPQRCBDAEAQ0dBDAEOgQ7BD4EPQQBCxQEOwQ4BD0EMAQBDRAENwQ4BDwEQwRCBAEPHgQxBD4EQAQ+BEIESwQBDR8EPgQ0BDAERwQw"+
        "BAEZHwQ+BDQEMARHBDAEIAAyBEUEPgQ0BDAEAQ9YACAAMgRFBD4ENAQwBAEPWQAgADIERQQ+BDQEMAQBQx8EQAQ+BDIENQRABEwEQgQ1BCAAOgQ+BD4EQAQ0BDgEPQQw"+
        "BEIESwQgADIERQQ+BDQEMAQgAFgAIAA4BCAAWQAuAAElIAQwBEEERwRRBEIEIABCBEAEMAQ1BDoEQgQ+BEAEOAQ4BCYgAS0fBD4EIAA6BD4EPQRCBEMEQARDBCAAtwAg"+
        "AEMERwQwBEEEQgQ6BD4EMgQgAAEbIAAgACAAtwAgACAAIAAhBDsEPgRRBDIEIAABFRIERQQ+BDQEIABYAFkAIAAgACAAARsgACAAIAC3ACAAIAAgABQEPQQ+BCAAWgAg"+
        "AAEPKAQwBDMEIABYAFkAIAABGSAAPAQ8BCAAIAAgACAAtwAgACAAIAAgAAETIAA0BDIEOAQ2BDUEPQQ4BDkEAXseBEEENQQyBD4EOQQgADIERQQ+BDQEIABCBEAENQQx"+
        "BEMENQRCBCAAPwQ+BDQERQQ+BDQETwRJBDUEOQQgAEQEQAQ1BDcESwQgADgEOwQ4BCAAMwQ+BEIEPgQyBD4EMwQ+BCAAPgRCBDIENQRABEEEQgQ4BE8ELgAgAAE1JwQw"+
        "BEEEQgRMBCAAQAQwBDQEOARDBEEEPgQyBCAAQwQ8BDUEPQRMBEgENQQ9BDAELgAgAAE9KAQwBDMEIAA+BDMEQAQwBD0EOARHBDUEPQQgADQEOwRPBCAAPwQ1BEAENQQ6"+
        "BEAESwRCBDgETwQuACAAAT8SBD4ENwQ8BD4ENgQ1BD0EIAA+BEEEQgQwBEIEPgQ6BCAAMgQ0BD4EOwRMBCAAQQRCBDUEPQQ6BDgELgAgAAFVIQQ+BEUEQAQwBD0EOARC"+
        "BDUEIAA/BDAEQAQwBDwENQRCBEAESwQgADgEIAAyBEsEPwQ+BDsEPQQ4BEIENQQgAEcAZQBuAGUAcgBhAHQAZQAuACAAAXEfBEAEPgQyBDUEQARMBEIENQQgADIEIABO"+
        "AFgAIABBBEoEUQQ8BCAAPAQwBEIENQRABDgEMAQ7BDAEIAA4BCAAPgRCBEEEQwRCBEEEQgQyBDgENQQgAEEEQgQ+BDsEOgQ9BD4EMgQ1BD0EOAQ5BC4AAUMdBDUEIABD"+
        "BDQEMAQ7BD4EQQRMBCAAPgRCBD4EMQRABDAENwQ4BEIETAQgAEIEQAQwBDUEOgRCBD4EQAQ4BE4ELgABSR8EQAQ+BDIENQRABEwEQgQ1BCAAUABhAHIAdAAgAEIAbwB1"+
        "AG4AZABhAHIAaQBlAHMAIAAyBCAAPgQ/BDUEQAQwBEYEOAQ4BAEdIAAUICAAFAQ4BDAEMwQ9BD4EQQRCBDgEOgQwBAE1HwRABD4EMgQ1BEAETARCBDUEIABQAGEAcgB0"+
        "ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAE5HwRABD4EMgQ1BEAEOgQwBCAAPwQwBEAEMAQ8BDUEQgRABD4EMgQgADgEIABABDAEQQRHBFEEQgQBPx4EOgQ9BD4EIABX"+
        "AGkAbgBkAG8AdwBzACAAPQQ1BCAAPgRCBDoEQARLBDsEPgRBBEwELgAgABoEPgQ0BCAAAT8dBDUEIABDBDQEMAQ7BD4EQQRMBCAAPwQ+BDoEMAQ3BDAEQgRMBCAAPwRD"+
        "BEIETAQgADIEIABOAFgALgAgAAEvIwQ6BDAENgQ4BEIENQQgAD0EMARHBDAEOwQ+BCAAMgRABDUENwQwBD0EOARPBAFBIwQ6BDAENgQ4BEIENQQgAEYENQQ9BEIEQAQg"+
        "ADIEOAQ9BEIEPgQyBD4EMwQ+BCAAMgRABDUENwQwBD0EOARPBAFTIwQ6BDAENgQ4BEIENQQgAEIEPgRHBDoEQwQgAD0EMAQgADIENQRABEUEPQQ1BDwEIABDBEAEPgQy"+
        "BD0ENQQgADcEMAQzBD4EQgQ+BDIEOgQ4BAFTEgQ1BEAERQQgADQEPgQ7BDYENQQ9BCAAPQQwBEUEPgQ0BDgEQgRMBEEETwQgADIESwRIBDUEIAA0BD0EMAQgAD8EPgQg"+
        "AFoAIABNAEMAUwAuAAERMAAuACMAIwAjACMAIwAjAAAXEgRLBDEEPgRABCAAMgRFBD4ENAQwBAEXEgRLBDEEPgRABCAAMgQ1BEAERQQwBAEZIAAUICAAIAQ1BDcEQwQ7"+
        "BEwEQgQwBEIEARMgABQgIAAeBEgEOAQxBDoEMAQBDxoEPgQ0BCAATgBYACAAAS0SBEsEMQQ+BEAEIAAyBCAATgBYACAANwQwBD0ETwRCBC4AIAAaBD4ENAQgAAFdTgBY"+
        "ACAAPQQ1BCAAPwQ+BDQEQgQyBDUEQAQ0BDgEOwQgAEEEPQRPBEIEOAQ1BCAAMQQ7BD4EOgQ4BEAEPgQyBDoEOAQgADgEPQRCBDUEQAREBDUEOQRBBDAELgABByAAFCAg"+
        "AAERIAAUICAAIgQ+BEcEOgQwBAFlHgRCBDoEQAQ+BDkEQgQ1BCAAPAQ4BDsEOwQ4BDwENQRCBEAEPgQyBEMETgQgAEMAQQBNAC0ANAQ1BEIEMAQ7BEwEIAAyBCAATQBh"+
        "AG4AdQBmAGEAYwB0AHUAcgBpAG4AZwAuAAFFHQQ1BEIEIAAwBDoEQgQ4BDIEPQQ+BDkEIAA+BD8ENQRABDAERgQ4BDgEIABQAEwAQQBOAEEAUgBfAE0ASQBMAEwALgAB"+
        "ZR0ENQQgAD0EMAQ5BDQENQQ9BCAAPwRABDgENwQ9BDAEOgQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQALgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAASAQwBDEEOwQ+"+
        "BD0ELgABYVMAcABpAHIAYQBsACAAUABvAGMAawBlAHQAIAB8ACAATABlAGcAYQBjAHkAIABwAGEAcgBhAG0AZQB0AGUAcgBzACAAVgAxAC4AMAA0AC0AVgAxAC4AMAA1"+
        "ACAAfAAgAAEtUwBwAGkAcgBhAGwAIABQAG8AYwBrAGUAdAAgAFYAMQAuADAANwAgAHwAIAAAFSAAfAAgAEwAYQB5AGUAcgBzACAAABMgAHwAIABNAG8AdgBlAHMAIAAA"+
        "c1MAUABJAFIAQQBMAF8AUABPAEMASwBFAFQALgAgACAEMARBBEcEUQRCBCAAPQQ1BCAAPwQ+BDQEQgQyBDUEQAQ2BDQEUQQ9BC4AIAASBEsEMgQ+BDQEOARCBEwEIAAj"+
        "BB8EIAA9BDUEOwRMBDcETwQuAAGA2SAAFAQyBDgENgQ1BD0EOAQ5BCAAPQQ1BEIELgAgABgEQQQ/BEAEMAQyBEwEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABEsEIAA4BCAA"+
        "PwQ+BDIEQgQ+BEAEOARCBDUEIABHAGUAbgBlAHIAYQB0AGUALgAgACEEQgQwBEIEQwRBBCAAUgBlAHAAbwBzAHQAIAA8BD4ENgQ1BEIEIABBBD4ERQRABDAEPQRPBEIE"+
        "TARBBE8EIAA4BCAANAQ7BE8EIAA/BEMEQQRCBD4EMwQ+BCAAPwRDBEIEOAQuAAE1IAAdBDUEIABDBDQEMAQ7BD4EQQRMBCAAPgRHBDgEQQRCBDgEQgRMBCAAPwRDBEIE"+
        "TAQuAAFTHQRDBDYEPQQwBCAAPgQ/BDUEQAQwBEYEOARPBCAAUQBNAF8AUwBQAEkAUgBBAEwAIACSISAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAFNFAQ7BE8E"+
        "IAA/BDAEQAQwBDwENQRCBEAEPgQyBCAAPgRCBDoEQAQ+BDkEQgQ1BCAAPgQ/BDUEQAQwBEYEOAROBCAAMgQgAE4AWAAuAAGAs1MAUABJAFIAQQBMAF8AUABPAEMASwBF"+
        "AFQALgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAQQRCBDAEQgRDBEEEIAA+BD8ENQRABDAERgQ4BDgELgAgAB8EQAQ4BCAAUgBlAGcAZQBuACAAQQRCBDAEQARLBDkEIAA/"+
        "BEMEQgRMBCAAPQQ1BD8EQAQ4BDMEPgQ0BDUEPQQgADQEOwRPBCAAMgRLBDIEPgQ0BDAEIAAjBB8ELgABTyEEPwQ4BEAEMAQ7BEwEPQQwBE8EIAA+BDEEQAQwBDEEPgRC"+
        "BDoEMAQgADoEMARABDwEMAQ9BDAEIAAUICAAVgAxAC4AMAA3ACAAFCAgAAE5WQBuAGsAZwBRAEYAUgB2AGIAbgBsAGYAUgBtADkANABlAEgAZwBnAEsARgBSAEgASwBR"+
        "AD0APQAAAACHpm3e45cRSJVMA9sZ9I87AAi3elxWGTTgiQIGDQUgAgENDQgAAhEIEQgRCAcAAhEIEQgNAyAADQQgABEIBSABDREIBQABEQgNAyAADgMoAA0CBggCBgIH"+
        "BhUREQERCAMgAAgDIAABAygACAMGEQgHIAIBEQgRCAYgAgIREA0EBh0REAMGEhQFIAEBEQgJIAEBFRIVAREQCCADAR0REAgIBiACDREIDQUgAQIRCAcgAwIREA0NCCAD"+
        "AhEIEQgNCwYVEhUBFRIVAREIDSABARUSFQEVEhUBEQgJIAEBFRIVAREICQABDRUSFQERCAggAwERCBEICAwgAwERCA0VEhkBEQgDBh0NAwYdCAcgAwESFA0NBSABEQgI"+
        "CSADEQgRCA0RCAYgAggRCA0NIAMVEhUBEQgRCBEIDQwAAwEVEh0CCBIkCAgGIAIRCAgNDiACFRIVARUSFQERCA0CDCADFRIVAREIEhQNDQQgAQEICBgtRFT7IRlAAwYS"+
        "GAMGEgwHBhUSFQERHAMGEiAHIAIBEhgSDAcgAgIRCBEcCSABFRIVAREQDQYgAhEIDQ0OIAEVEhUBEQgVEhUBEQgKIAIBFRIVAREIAg0AAwgVEhUBEQgRCBANDwACFRIV"+
        "AREIFRIVAREICBUgAxUSFQERCBUSFQERCBUSFQERCA0EKAARCAMGEiEDBhIlDgADFRIVARIsEikRLRIxAgYOgiQSBCAAUwBwAGUAYwBpAGYAeQAgAFAAYQByAHQAIABC"+
        "AG8AdQBuAGQAYQByAGkAZQBzACAAMgRLBDEENQRABDgEQgQ1BCAAMgQ1BEAERQQ9BDgENQQgADoEQAQ+BDwEOgQ4BCAAOgQwBEAEPAQwBD0EMAQgADgEIAA+BEEEQgRA"+
        "BD4EMgQ6BD4EMgQgADgEOwQ4BCAAMwRABDAEPQRMBCAANAQ9BDAEIABBBCAAPwQ7BD4EQQQ6BD4EQQRCBEwETgQgADMEQAQwBD0EOARGBCAAPQQwBCAAMgRLBEEEPgRC"+
        "BDUEIAAyBDUEQARFBDAELgAgABQEOwRPBCAAMgQ9BDUESAQ9BDUEOQQgADoEQAQ+BDwEOgQ4BCAAPAQ+BDYEPQQ+BCAAPgRBBEIEMAQyBDgEQgRMBCAAVABvAG8AbAAg"+
        "AFMAaQBkAGUAIAA9ACAASQBuAHMAaQBkAGUALgAgABIEPQRDBEIEQAQ1BD0EPQQ4BDUEIAA6BD4EPQRCBEMEQARLBCAAOARBBDoEOwROBEcEMAROBEIEQQRPBC4AIAAe"+
        "BEEEQgQwBDIETARCBDUEIABCAGwAYQBuAGsAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAPwRDBEEEQgRLBDwEOAQuACAAFAQ9BD4EIABDBDoEMAQ2BDgEQgQ1BCAARwQ1"+
        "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"+
        "AAAAAEgAAABYwAEAVAIAAAAAAAAAAAAAVAI0AAAAVgBTAF8AVgBFAFIAUwBJAE8ATgBfAEkATgBGAE8AAAAAAL0E7/4AAAEAAAAAAAAAAAAAAAAAAAAAAD8AAAAAAAAA"+
        "BAAAAAIAAAAAAAAAAAAAAAAAAABEAAAAAQBWAGEAcgBGAGkAbABlAEkAbgBmAG8AAAAAACQABAAAAFQAcgBhAG4AcwBsAGEAdABpAG8AbgAAAAAAAACwBLQBAAABAFMA"+
        "dAByAGkAbgBnAEYAaQBsAGUASQBuAGYAbwAAAJABAAABADAAMAAwADAAMAA0AGIAMAAAACwAAgABAEYAaQBsAGUARABlAHMAYwByAGkAcAB0AGkAbwBuAAAAAAAgAAAA"+
        "MAAIAAEARgBpAGwAZQBWAGUAcgBzAGkAbwBuAAAAAAAwAC4AMAAuADAALgAwAAAAQAAQAAEASQBuAHQAZQByAG4AYQBsAE4AYQBtAGUAAABRAE0AUwBwAGkAcgBhAGwA"+
        "MQAwADcALgBkAGwAbAAAACgAAgABAEwAZQBnAGEAbABDAG8AcAB5AHIAaQBnAGgAdAAAACAAAABIABAAAQBPAHIAaQBnAGkAbgBhAGwARgBpAGwAZQBuAGEAbQBlAAAA"+
        "UQBNAFMAcABpAHIAYQBsADEAMAA3AC4AZABsAGwAAAA0AAgAAQBQAHIAbwBkAHUAYwB0AFYAZQByAHMAaQBvAG4AAAAwAC4AMAAuADAALgAwAAAAOAAIAAEAQQBzAHMA"+
        "ZQBtAGIAbAB5ACAAVgBlAHIAcwBpAG8AbgAAADAALgAwAC4AMAAuADAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AKABAAwAAAAQOwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
}
#endif
