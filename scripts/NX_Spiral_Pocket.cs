// NX_Spiral_Pocket — Спиральная обработка карманов · V1.10
// SCRIPT_VERSION: V1.10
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
    public bool Native,Inward;
    public bool CenterHelix{get{return Native&&!Inward&&(Entry==0||Entry==3);}}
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
        if((Entry==0||CenterHelix)&&(EntryR<=.00001||EntryR>=D*.5))
            throw new Exception((Entry==3?"Minimum Ramp Length":"Helical Diameter")+" — диаметр винта центра фрезы должен быть больше 0 и меньше диаметра фрезы.");
        if(Entry==3&&Inward&&Run<0)throw new Exception("Minimum Ramp Length не может быть отрицательной.");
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
        SPV seed=Kind==3?Grid.Peak:s.O;
        Entry=c.Inward?seed:(c.Pick??seed);
        if(s.Edges.Clearance(Entry)<guard)throw new Exception("Точка врезания попала на островок, за границу или слишком близко к стенке.");
        Start=Entry;
        if(c.Entry==0&&!c.Native){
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
        SetEntry();
        if((long)Q.Count*c.Levels>300000)throw new Exception("Более 300 000 движений. Увеличьте шаг XY или Z.");
        CheckPath();
    }
    public int LoopEnd; // Q[0..LoopEnd] is the first complete wall pass for Inward.
    int wallStart=-1;
    public static SPV Tangent(SPV p,SPCut next){
        return (next.Dir==0?next.P-p:(p-next.C).Left()*next.Dir).Unit();
    }
    public SPV HelixCenter;
    void ReverseSpiral(){
        if(wallStart<0||wallStart>=Q.Count-1)throw new Exception("Нет наружного витка для Inward.");
        var rev=new List<SPCut>(Q.Count);rev.Add(new SPCut(Here));
        for(int i=Q.Count-1;i>0;i--){
            var seg=Q[i];SPV end=Q[i-1].P;
            rev.Add(seg.Dir==0?new SPCut(end):new SPCut(end,seg.C,-seg.Dir));
        }
        LoopEnd=Q.Count-1-wallStart;Q=rev;
    }
    bool FitsAt(SPV p,SPCut next,out SPV center){
        center=p+Tangent(p,next).Left()*((C.Climb?-1:1)*C.EntryR);
        return S.Edges.Clearance(center)>=guard+C.EntryR;
    }
    static SPV Project(SPV x,SPV a,SPCut cut){
        if(cut.Dir==0){
            SPV v=cut.P-a;
            return a+v*Math.Max(0,Math.Min(1,(x-a).Dot(v)/v.Len2));
        }
        SPV u=a-cut.C,w=x-cut.C,z=cut.P-cut.C;
        if(w.Len>1e-10&&cut.Dir*u.Cross(w)>=0&&cut.Dir*w.Cross(z)>=0)return cut.C+w.Unit()*u.Len;
        return (x-a).Len2<=(x-cut.P).Len2?a:cut.P;
    }
    void OutsideStart(){
        if(LoopEnd<2||LoopEnd>=Q.Count||(Q[0].P-Q[LoopEnd].P).Len>1e-6)
            throw new Exception("Не удалось замкнуть наружный проход. Проверьте контур и шаг XY.");
        Entry=Start=Q[0].P;
        if(C.Entry==3)return; // Choose the ramp phase per level, keeping the join fixed.
        if(C.Entry!=0&&C.Entry!=2)throw new Exception("Для Inward выберите Ramp on Shape, Plunge или Helical.");
        bool drill=C.Entry==0;
        if(!C.Pick.HasValue&&(!drill||FitsAt(Entry,Q[1],out HelixCenter)))return;
        double best=double.MaxValue;int first=-1;SPV chosen=new SPV();
        for(int i=1;i<=LoopEnd;i++){
            SPV a=Q[i-1].P;var seg=Q[i];
            SPV p=C.Pick.HasValue?Project(C.Pick.Value,a,seg):seg.Dir==0?(a+seg.P)*.5:a;
            int index=i;
            if((p-seg.P).Len<.00001){index=i==LoopEnd?1:i+1;p=Q[index-1].P;}
            else if((p-a).Len<.00001)p=a;
            SPV center;
            if(!C.Pick.HasValue&&!FitsAt(p,Q[index],out center))continue;
            double score=C.Pick.HasValue?(p-C.Pick.Value).Len2:-(seg.P-a).Len2;
            if(score<best){best=score;first=index;chosen=p;}
        }
        if(first<0||(drill&&!FitsAt(chosen,Q[first],out HelixCenter)))
            throw new Exception("Винт не помещается у внешнего прохода. Уменьшите Helical Diameter, смените точку или выберите Ramp on Shape.");
        Entry=Start=chosen;
        if((chosen-Q[0].P).Len<1e-8)return;
        // Follow the wall to the existing seam. Never shortcut a corner or island.
        var lead=new List<SPCut>();lead.Add(new SPCut(chosen));
        for(int i=first;i<LoopEnd;i++)lead.Add(Q[i]);
        Q[0]=Q[LoopEnd];Q.InsertRange(0,lead);
    }
    void SetEntry(){
        if(C.Inward){
            if(Kind!=3)ReverseSpiral();
            OutsideStart();
        }else if(C.CenterHelix){
            if(S.Edges.Clearance(Entry)<guard+C.EntryR)
                throw new Exception("Винт задевает стенку или островок. Уменьшите диаметр или измените Region Start Points.");
            // A concentric start gives a radius R/2. For a displaced helix
            // take the far end of its diameter and check the entire arc to the pole.
            int dir=C.Climb?1:-1;
            SPV pole=Q[0].P;SPV t=Tangent(pole,Q[1]);
            if((Entry-pole).Len<=1e-7)Entry=pole;
            HelixCenter=Entry;
            Start=Entry+t.Left()*(dir*C.EntryR);
            var join=new SPCut(pole,(Start+pole)*.5,dir);
            if(!ArcOK(Start,join)||Tangent(Start,join).Dot((Start-Entry).Left().Unit()*dir)<.99999999||
               (pole-join.C).Left().Unit().Dot(t)*dir<.99999999)
                throw new Exception("Не удалось провести касательную дугу к началу спирали. Измените точку входа или диаметр винта.");
        }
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
        if(C.CenterHelix)Q[0]=new SPCut(S.O);else To(S.O);
        double end=n+Math.Min(.25,n*.5),blend=2*(end-n);
        int count=Math.Max(36,(int)Math.Ceiling(end*Math.Max(60,Math.PI*Math.Sqrt((r+p)/.005))));
        if(count>250000)throw new Exception("Слишком много шагов для спирали.");
        // With a manually placed helix, rotate the spiral so its first
        // chord is tangent to the joining arc at the true pocket centre.
        double phase=0;
        if(C.CenterHelix&&(S.O-Entry).Len>1e-7){
            SPV t=(S.O-Entry).Left()*sense;
            phase=Math.Atan2(t.Y,t.X)-sense*Tau*(end/count-end);
        }
        for(int k=1;k<=count;k++){
            double t=end*k/count,b=Math.Max(0,t-end+blend);
            double rho=p*(t-b*b/(2*blend));Line(S.O+SPV.Ray(phase+sense*Tau*(t-end))*rho);
        }
        Spirals=1;Rings=(int)Math.Ceiling(n);
        if(C.Finish||C.Inward){
            SPV edge=SPV.Ray(phase)*r;wallStart=Q.Count-1;
            Arc(S.O-edge,S.O,sense);Arc(S.O+edge,S.O,sense);
        }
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
            if(C.Inward&&i==pts.Count-6){
                Line(pts[pts.Count-1]);wallStart=Q.Count-1;
            }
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
            if((C.Inward&&i<=LoopEnd)||Q[i].Dir!=0||Q[i+1].Dir!=0){next.Add(Q[i]);continue;}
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
            var row=Grid.Paths(start+i*step,C.Climb!=C.Inward);
            if(i==0&&row.Count==0)throw new Exception("Не найдено доступных контуров.");
            rows.Add(row);Rings+=row.Count;
        }
        // One chain per connected wavefront. Never morph across an island or a split.
        int advance=C.Inward?1:-1;
        for(int level=C.Inward?0:n;level>=0&&level<=n;level+=advance){
            var row=rows[level];
            while(row.Count>0){
                double min=double.MaxValue;int pick=0,ix=0;
                bool first=C.Inward&&Spirals==0;
                for(int i=0;i<row.Count;i++){
                    double area=first?SPShape.Area(row[i]):0;
                    if(first&&(area<0)!=C.Climb)continue; // Never start on an island.
                    double d;int k=Closest(row[i],first&&C.Pick.HasValue?C.Pick.Value:Here,out d);
                    if(first&&!C.Pick.HasValue)d=-Math.Abs(area);
                    if(d<min){min=d;pick=i;ix=k;}
                }
                if(min==double.MaxValue)throw new Exception("Не найден внешний контур для Inward.");
                L a=Rotate(row[pick],ix);row.RemoveAt(pick);
                if(first)Q[0]=new SPCut(a[0]);else To(a[0]);
                Spirals++;Round(a,level>0);if(first)LoopEnd=Q.Count-1;
                int lev=level;bool moved=false;
                while(lev+advance>=0&&lev+advance<=n){
                    int choice=-1,index=-1;double best=step*3.2+.01;
                    for(int i=0;i<rows[lev+advance].Count;i++){
                        L test=rows[lev+advance][i];
                        if(SPShape.Area(test)*SPShape.Area(a)<=0)continue;
                        double d;int j=Closest(test,Here,out d);
                        if(d<best){best=d;choice=i;index=j;}
                    }
                    if(choice<0)break;
                    L b=Rotate(rows[lev+advance][choice],index);L section=Morph(a,b,step);
                    if(section==null)break;
                    Round(section,true);lev+=advance;rows[lev].RemoveAt(choice);a=b;moved=true;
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
            if(method!=7&&(method!=4||!SPJob.Native(op)))throw new Exception("В Main → Cut Pattern выберите Follow Part или Follow Periphery. "+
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
            double minimum=Length(e.MinRampLengthBuilder,c.D,"Minimum Ramp Length");
            if(c.Inward)c.Run=minimum;else c.EntryR=minimum*.5;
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
            double step=levels.CommonDepth.Value;
            if(step<0)throw new Exception("Шаг Z не может быть отрицательным. Для одного слоя у дна задайте Common Depth = 0 или выберите Floor Only.");
            // Keep zero in the NX operation. Use the Floor Only depth for planning
            // so Final Floor Stock is applied once, at the last cutting level.
            c.Dz=step==0?c.Depth:step;
            if(Math.Abs(levels.MinimumDepth.Value)>.000001||Math.Abs(levels.DistanceFromTop.Value)>.000001||
               Math.Abs(levels.DistanceFromFloor.Value)>.000001||Math.Abs(levels.IncrementalSideStock.Value)>.000001)
                throw new Exception("В Cut Depth оставьте только Common Depth. Минимальный шаг, отдельные отступы сверху и снизу и приращение припуска не поддерживаются.");
        }else throw new Exception("В Cut Depth выберите Constant. Для одного слоя задайте Common Depth = 0 или выберите Floor Only.");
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
            if(cut.PatternDirection!=CutParametersPatternDirectionTypes.Outward&&cut.PatternDirection!=CutParametersPatternDirectionTypes.Inward)
                throw new Exception("Выберите Cut Pattern → Follow Periphery и Pattern Direction → Outward или Inward. Automatic не поддерживается.");
            c.Inward=cut.PatternDirection==CutParametersPatternDirectionTypes.Inward;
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
    // Follow the first closed tool-centre pass. Arc chords have less than
    // 0.0005 mm sag and are checked in XY, including at the entry seam.
    L WallRamp(double drop,double slope,out double length){
        SPConfig c=Plan.C;
        var ring=new L();ring.Add(Plan.Q[0].P);
        var distances=new List<double>();distances.Add(0);
        double perimeter=0,best=double.MaxValue,station=0;SPV p=ring[0];
        for(int i=1;i<=Plan.LoopEnd;i++){
            Plan.Q[i].Walk(p,.00045,delegate(SPV end){
                SPV d=end-p;double span=d.Len;
                if(span<1e-9)return;
                if(ring.Count>300000)throw new Exception("Слишком много отрезков наружного витка.");
                if(c.Pick.HasValue){
                    var x=c.Pick.Value;
                    double t=Math.Min(1,Math.Max(0,(x-p).Dot(d)/d.Len2));
                    double score=(p+d*t-x).Len2;
                    if(score<best){best=score;station=perimeter+t*span;}
                }
                perimeter+=span;ring.Add(end);distances.Add(perimeter);p=end;
            });
        }
        if(perimeter<.0001||(p-ring[0]).Len>1e-6)
            throw new Exception("Для Ramp on Shape нужен замкнутый внешний проход.");
        double required=Math.Max(drop/slope,c.Run);
        double whole=Math.Floor(required/perimeter);
        double tail=c.Pick.HasValue?perimeter-station:required-whole*perimeter;
        if(tail<.000001||perimeter-tail<.000001)tail=0;
        // End at the exact join. When a start is picked use as many complete
        // turns as needed without exceeding Ramp Angle or reversing direction.
        whole=Math.Max(0,Math.Ceiling((required-tail)/perimeter-1e-10));
        if(whole>2000||whole*(ring.Count-1)+Moves.Count+Plan.Q.Count>319990)
            throw new Exception("Слишком длинное врезание по контуру. Проверьте угол и шаг Z.");
        L points=new L();double start=perimeter-tail;
        if(tail>0){
            int idx=1;while(idx<ring.Count-1&&distances[idx]<start)idx++;
            double span=distances[idx]-distances[idx-1];
            double t=(start-distances[idx-1])/span;
            if(t*span<.000001)t=0;
            points.Add(ring[idx-1]+(ring[idx]-ring[idx-1])*t);
            if((ring[idx]-points[0]).Len<1e-7){points[0]=ring[idx];idx++;}
            for(int i=idx;i<ring.Count;i++)points.Add(ring[i]);
        }else points.Add(ring[0]);
        if(points.Count+whole*(ring.Count-1)+Moves.Count+Plan.Q.Count>319990)
            throw new Exception("Превышен лимит движений Ramp on Shape. Проверьте угол и шаг Z.");
        for(int j=0;j<(int)whole;j++)for(int i=1;i<ring.Count;i++)points.Add(ring[i]);
        points[points.Count-1]=Plan.Q[0].P;
        length=0;
        for(int i=1;i<points.Count;i++){
            if(!Plan.S.Edges.Clear(points[i-1],points[i],c.Limit+.0011))
                throw new Exception("Ramp on Shape выходит за границу либо задевает островок.");
            length+=(points[i]-points[i-1]).Len;
        }
        if(length<=0||length+1e-6<required)throw new Exception("Не подтверждена длина спуска по контуру.");
        return points;
    }
    void FixedHelix(SPV from,SPV center,int dir,double z,double drop,double slope){
        SPConfig c=Plan.C;
        double n=Math.Ceiling(drop/(2*Math.PI*c.EntryR*slope));
        if(n<1||n>2000)throw new Exception("Слишком много витков врезания. Проверьте диаметр, угол и шаг Z.");
        int steps=2*(int)n;
        SPV opposite=center-(from-center);
        for(int k=1;k<=steps;k++)
            Push(new SPCut((k&1)==1?opposite:from,center,dir),z+drop*(steps-k)/steps,c.Plunge,CamPathMotionType.Engage,true);
        if(c.CenterHelix){
            // The plan has already checked both tangencies and the swept arc.
            SPV pole=Plan.Q[0].P;
            Push(new SPCut(pole,(from+pole)*.5,dir),z,c.Plunge,CamPathMotionType.Engage,false);
        }
    }
    public void Build(){
        Moves.Clear();SPConfig c=Plan.C;
        double floor=Frame.Floor,top=floor+c.Depth;Clearance=Math.Max(Frame.BodyTop,top)+c.Safe;
        if(double.IsInfinity(Clearance)||double.IsNaN(Clearance)||Clearance-top>10000)throw new Exception("Проверьте безопасную высоту и MCS.");
        double previous=top;int dir=c.Climb!=c.Inward?1:-1;
        for(int j=1;j<=c.Levels;j++){
            double z=j==c.Levels?floor+c.Bottom:Math.Max(top-c.Dz*j,floor+c.Bottom);
            double air=c.Native?Math.Min(c.Air,Clearance-top):Math.Min(1,c.Safe*.5);
            double drop=previous+air-z,slope=Math.Tan(c.Angle*Math.PI/180),rampLength=0;
            L ramp=c.Entry==3&&c.Inward?WallRamp(drop,slope,out rampLength):null;
            SPV e=Plan.Entry,from=ramp==null?Plan.Start:ramp[0];
            Line(from,Clearance,0,CamPathMotionType.Rapid);
            if(c.Native){
                double rapidEnd=Math.Min(Clearance,Math.Max(top+air,Frame.BodyTop+air));
                if(rapidEnd<Clearance-1e-6)Line(from,rapidEnd,c.Approach,c.Approach==0?CamPathMotionType.Rapid:CamPathMotionType.Approach);
                if(previous+air<rapidEnd-1e-6)Line(from,previous+air,c.Plunge,CamPathMotionType.Approach);
            }else{
                Line(from,top+air,0,CamPathMotionType.Rapid);
                if(j>1)Line(from,previous+air,c.Plunge,CamPathMotionType.Approach);
            }
            if(c.CenterHelix||(c.Inward&&c.Entry==0)){
                FixedHelix(from,Plan.HelixCenter,dir,z,drop,slope);
            }else if(c.Entry==0){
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
            }else if(ramp!=null){
                double distance=0;
                for(int k=1;k<ramp.Count;k++){
                    distance+=(ramp[k]-ramp[k-1]).Len;
                    double height=k==ramp.Count-1?z:previous+air-drop*(distance/rampLength);
                    Line(ramp[k],height,c.Plunge,CamPathMotionType.Engage);
                }
            }else if(c.Entry==2)Line(e,z,c.Plunge,CamPathMotionType.Engage);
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
            throw new Exception("Это операция из старого шаблона без настроек. Создайте SPIRAL_POCKET из QM_SPIRAL V1.10 и укажите параметры в NX.");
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
        if(c.Native)t.AppendLine(c.Inward?"Inward · Снаружи внутрь":"Outward · Из центра наружу");
        if(c.CenterHelix)t.AppendLine("Винт Ø"+(2*c.EntryR)+" мм   ·   Угол до "+c.Angle+"°   ·   Выход по касательной");
        else if(c.Entry==3)t.AppendLine("Ramp on Shape   ·   Наклон до "+c.Angle+"°   ·   Минимальный путь "+c.Run+" мм");
        else if(c.Entry!=2)t.AppendLine((c.Entry==0?"Радиус винта "+c.EntryR:"Длина хода "+c.Run)+" мм   ·   Наклон "+c.Angle+"°   ·   Азимут "+c.Az+"°");
        t.AppendLine("S "+c.Rpm+" об/мин   ·   F "+c.Feed+" мм/мин   ·   На входе "+c.Plunge+" мм/мин");
        if(created)t.AppendLine("Траектория проверена. Допуски внутрь и наружу по "+ArcTolerance+" мм.");
        t.AppendLine("Программного сохранения детали нет. После изменений проверьте Part Boundaries и запустите Generate.");
        t.Append("Перед выводом УП проверьте в NX съём материала, остатки, переходы и столкновения с деталью, оправкой и оснасткой.");
        return t.ToString();
    }
    public void SaveParameters(Op op){
        if(Native(op))throw new Exception("Параметры V1.10 задаются в самой операции NX.");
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
    public const string SCRIPT_VERSION="V1.10";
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
    // Only an explicit journal run offers user settings. No startup script,
    // services or UI callbacks run when NX opens a part or calculates a path.
    public static void Main(string[] args){
        try{
            var s=Session.GetSession();
            if(s.IsBatch){SPInstall.Register(Work());return;}
            Op src=null;
            if(s.IsCamSessionInitialized()&&s.Parts.Work!=null&&s.Parts.Display!=null){
                int count;Tag[] tags;UFSession.GetUFSession().UiOnt.AskSelectedNodes(out count,out tags);
                src=count==1?NXOpen.Utilities.NXObjectManager.Get(tags[0]) as Op:null;
            }
            bool legacy=src!=null&&SPJob.Ours(src)&&!SPJob.Native(src);
            var startup=new SPStartup(SPInstall.Root(),new SPAccount());
            int action=0;
            if(!legacy){
                bool configured=startup.Configured();
                string prompt=configured?
                    "Автоподключение SPIRAL_POCKET настроено для вашей учётной записи Windows.\r\n\r\n"+
                    "Да — обновить модуль и список шаблонов для следующих сеансов NX.\r\n"+
                    "Нет — отключить автоподключение.\r\nОтмена — оставить всё как есть.":
                    "Подключать SPIRAL_POCKET при каждом запуске NX?\r\n\r\n"+
                    "Да — для вашей учётной записи Windows. NX будет читать личную копию списков шаблонов CAM и путь к DLL. Настройку увидят и другие версии NX в этой учётной записи.\r\n\r\n"+
                    "Нет — только в этом сеансе NX.\r\nОтмена — ничего не менять.";
                IntPtr parent=UFSession.GetUFSession().Ui.GetDefaultParent();
                action=MessageBoxW(parent,prompt,Title+" — Подключение",configured?0x223u:0x123u);
                if(action!=6&&action!=7)return;
                if(configured&&action==7){
                    startup.Disable();
                    Message("Автоподключение отключено. Изменения вступят в силу при новом запуске NX. Текущая сессия и файлы шаблонов сохранены.",false);return;
                }
            }
            Part p=Work();
            if(s.Parts.Display==null||s.Parts.Display.Tag!=p.Tag)throw new Exception("Сделайте рабочую деталь отображаемой.");
            if(action==6){
                bool now=startup.Enable(p);
                Message("Автоподключение SPIRAL_POCKET настроено для вашей учётной записи.\r\n"+
                    (now?"Операция доступна в этой сессии.":"Сохраните работу и перезапустите NX для смены модуля.")+
                    "\r\n\r\nCreate Operation → QM_SPIRAL → SPIRAL_POCKET\r\nВ следующих сеансах запускать журнал не нужно."+
                    "\r\n\r\nПосле обновления скрипта или изменения списков шаблонов запустите журнал один раз и выберите «Да». Для отключения выберите «Нет».",false);return;
            }
            SPInstall.Register(p);
            if(legacy){new SPForm(p,src,false).Run();return;}
            UFSession.GetUFSession().Ui.SetStatus("Spiral Pocket "+SCRIPT_VERSION+" | Create Operation > QM_SPIRAL > SPIRAL_POCKET | Pattern Direction: Outward / Inward");
        }catch(Exception e){Message("Подключение или работа в NX"+Environment.NewLine+Details(e),true);}
    }
    public static int GetUnloadOption(string arg){return (int)Session.LibraryUnloadOption.Immediately;}
#endif
}

#if !SPIRAL_MODULE
// Install the journal payload separately from the user's CAM part and Siemens files.
internal static class SPInstall {
    internal const string Variable="QM_SPIRAL_PLANAR",LegacyVariable="QM_SPIRAL_POCKET",LibraryName="QMSpiral110.dll";
    const string Template="QM_SPIRAL";
    static void TemplatePart(Session s,Part original,string path){
        if(System.IO.File.Exists(path))return;
        if(!Active(s)){CreateTemplate(s,original,path);return;}
        // CAM may keep the previous QM_SPIRAL.prt loaded. NX enforces unique
        // part names across folders. Close the new part before naming it.
        string folder=System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        string name="QM_build_"+Guid.NewGuid().ToString("N")+".prt";
        string pending=System.IO.Path.Combine(folder,name);
        if(System.IO.File.Exists(pending)||!String.Equals(System.IO.Path.GetFileName(path),Template+".prt",StringComparison.OrdinalIgnoreCase))
            throw new Exception("Не удалось зарезервировать имя нового шаблона.");
        try{
            CreateTemplate(s,original,pending);
            System.IO.File.Move(pending,path);
        }finally{
            if(System.IO.File.Exists(pending))System.IO.File.Delete(pending);
        }
    }
    static void CreateTemplate(Session s,Part original,string path){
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
                // Follow Periphery exposes Pattern Direction in the operation dialog.
                builder.CutPattern.CutPattern=CutPatternBuilder.Types.FollowPeriphery;
                builder.CutParameters.PatternDirection=CutParametersPatternDirectionTypes.Outward;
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
                engage.MinRampLengthBuilder.Intent=ParamValueIntent.ToolDep;
                engage.MinRampLengthBuilder.Value=10;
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
    internal static bool Active(Session session){
        foreach(string t in session.CAMSession.GetTemplateTypes())if(string.Equals(t,Template,StringComparison.OrdinalIgnoreCase)){
            foreach(string st in session.CAMSession.GetTemplateSubtypes(t,CAMSession.ObjectSubtype.Operation))
                if(st=="SPIRAL_POCKET")return true;
            throw new Exception("Имя шаблона QM_SPIRAL уже занято.");
        }
        return false;
    }
    internal static string Root(){
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(string.IsNullOrEmpty(local))throw new Exception("Не найдена папка LocalAppData.");
        return System.IO.Path.Combine(local,@"QMilling\NX2606\SpiralPocket");
    }
    internal static void Prepare(Part p,string dir){
        System.IO.Directory.CreateDirectory(dir);
        Module(System.IO.Path.Combine(dir,LibraryName));
        TemplatePart(Session.GetSession(),p,System.IO.Path.Combine(dir,Template+".prt"));
    }
    public static void Register(Part p){
        Register(p,System.IO.Path.Combine(Root(),NX_Spiral_Pocket.SCRIPT_VERSION));
    }
    internal static void Register(Part p,string dir){
        var s=Session.GetSession();
        string dll=System.IO.Path.Combine(dir,LibraryName),prt=System.IO.Path.Combine(dir,Template+".prt");
        string prior=Environment.GetEnvironmentVariable(Variable);
        if(!string.IsNullOrEmpty(prior)&&!string.Equals(prior,dll,StringComparison.OrdinalIgnoreCase))
            throw new Exception("В сессии уже задан другой путь "+Variable+". Проверьте версию и перезапустите NX.");
        if(Active(s)&&string.IsNullOrEmpty(prior))throw new Exception("В этой сессии уже подключён другой QM_SPIRAL. Сохраните работу, перезапустите NX и запустите журнал V1.10 до создания операции.");
        if(!Active(s))Prepare(p,dir);else Module(dll);
        Environment.SetEnvironmentVariable(Variable,dll,EnvironmentVariableTarget.Process);
        s.SetEnvironmentVariableValue(Variable,dll);
        const string old=LegacyVariable;
        if(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(old))){
            Environment.SetEnvironmentVariable(old,dll,EnvironmentVariableTarget.Process);
            s.SetEnvironmentVariableValue(old,dll);
        }
        if(!Active(s))s.CAMSession.AddTemplateType(prt);
        if(!Active(s))throw new Exception("NX не добавил SPIRAL_POCKET в Create Operation.");
    }
}

// These Windows user settings are changed only from the manual setup dialog.
// Keep writes separate from the CAM callback and from session-only registration.
internal class SPAccount {
    public virtual string Read(string key){return Environment.GetEnvironmentVariable(key,EnvironmentVariableTarget.User);}
    public virtual string Machine(string key){return Environment.GetEnvironmentVariable(key,EnvironmentVariableTarget.Machine);}
    public virtual void Write(string key,string value){Environment.SetEnvironmentVariable(key,value,EnvironmentVariableTarget.User);}
}
internal sealed class SPStartup {
    const string Sets="UGII_CAM_TEMPLATE_SET_DIR";
    static readonly string[] Keys={SPInstall.Variable,SPInstall.LegacyVariable,Sets};
    readonly string root,dir,dll;
    readonly SPAccount account;
    public SPStartup(string folder,SPAccount user){
        root=System.IO.Path.GetFullPath(folder).TrimEnd('\\')+"\\";
        dir=System.IO.Path.Combine(root,NX_Spiral_Pocket.SCRIPT_VERSION);
        dll=System.IO.Path.Combine(dir,SPInstall.LibraryName);
        account=user;
    }
    static bool Equal(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
    static bool SameDir(string a,string b){
        if(String.IsNullOrEmpty(a)||String.IsNullOrEmpty(b))return false;
        return Equal(System.IO.Path.GetFullPath(a).TrimEnd('\\'),System.IO.Path.GetFullPath(b).TrimEnd('\\'));
    }
    bool Owned(string key,string value){
        if(String.IsNullOrEmpty(value)||!value.StartsWith(root,StringComparison.OrdinalIgnoreCase))return false;
        string[] components=value.Substring(root.Length).TrimEnd('\\').Split('\\');
        if(components.Length!=2||!System.Text.RegularExpressions.Regex.IsMatch(components[0],@"^V[0-9]+\.[0-9]{2}$"))return false;
        if(key==Sets)return System.Text.RegularExpressions.Regex.IsMatch(components[1],@"^Set-[0-9A-F]{16}$");
        return Equal(components[1],"QMSpiral"+components[0].Substring(1).Replace(".","")+".dll");
    }
    public bool Configured(){
        foreach(string k in Keys)if(Owned(k,account.Read(k)))return true;
        return false;
    }
    static Exception Conflict(string name){
        return new Exception("Уже задана другая настройка "+name+". Она сохранена. Для работы без автоподключения запустите журнал и выберите «Нет» в первом диалоге.");
    }
    void Apply(string[] before,string[] after,bool enable){
        // Publish the set last, remove it first. Roll back only our own writes.
        int last=-1;
        try{
            for(int n=0;n<Keys.Length;n++){
                int i=enable?n:Keys.Length-1-n;
                if(Equal(before[i],after[i]))continue;
                if(!Equal(account.Read(Keys[i]),before[i]))throw Conflict(Keys[i]);
                last=n;account.Write(Keys[i],after[i]);
                if(!Equal(account.Read(Keys[i]),after[i]))throw new Exception("Не удалось проверить настройку "+Keys[i]);
            }
        }catch(Exception cause){
            string failed="";
            for(int n=last;n>=0;n--){
                int i=enable?n:Keys.Length-1-n;
                if(Equal(before[i],after[i]))continue;
                try{
                    if(Equal(account.Read(Keys[i]),after[i]))account.Write(Keys[i],before[i]);
                    if(!Equal(account.Read(Keys[i]),before[i]))failed+=" "+Keys[i];
                }catch{failed+=" "+Keys[i];}
            }
            if(failed.Length!=0)throw new Exception("Не удалось полностью вернуть исходные настройки. Проверьте"+failed+". До проверки не выводите УП.",cause);
            throw;
        }
    }
    public void Disable(){
        string[] before=new string[Keys.Length],after=new string[Keys.Length];
        for(int i=0;i<Keys.Length;i++){
            before[i]=account.Read(Keys[i]);
            if(!Owned(Keys[i],before[i]))after[i]=before[i];
        }
        Apply(before,after,false);
    }
    static bool ContainsMetric(string contents){
        foreach(string line in contents.Split('\n')){
            string value=line.Trim();
            if(value.StartsWith("#"))continue;
            if(Equal(value,"${UGII_CAM_TEMPLATE_PART_METRIC_DIR}mill_planar.prt"))return true;
        }
        return false;
    }
    // The NX option list is a directory setting. Keep every original .opt,
    // including custom tool templates. Append an ASCII path only to milling sets.
    // New source data gets a separate directory so an active set is never overwritten.
    string PrepareSet(string source,string config){
        var output=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        bool covered=false;
        foreach(string input in System.IO.Directory.GetFiles(source,"*.opt")){
            string name=System.IO.Path.GetFileName(input);
            byte[] data=System.IO.File.ReadAllBytes(input);
            string raw=Encoding.ASCII.GetString(data);
            if(raw.IndexOf('\0')>=0)throw new Exception("Неподдерживаемая кодировка "+name+".");
            if(raw.IndexOf("QM_SPIRAL.prt",StringComparison.OrdinalIgnoreCase)>=0)throw Conflict(name);
            if(ContainsMetric(raw)){
                if(Equal(config,name))covered=true;
                byte[] suffix=Encoding.ASCII.GetBytes("\r\n${UGII_CAM_TEMPLATE_SET_DIR}..\\QM_SPIRAL.prt\r\n");
                int old=data.Length;Array.Resize(ref data,old+suffix.Length);Array.Copy(suffix,0,data,old,suffix.Length);
            }
            output.Add(name,data);
        }
        if(!covered)throw new Exception("В списке "+config+" нет стандартного метрического mill_planar. Выберите подключение только в текущей сессии.");
        System.IO.Directory.CreateDirectory(dir);
        foreach(string found in System.IO.Directory.GetDirectories(dir,"Set-*")){
            if(Owned(Sets,found)&&Matches(found,output))return found+"\\";
        }
        string folder=System.IO.Path.Combine(dir,"Set-"+Guid.NewGuid().ToString("N").Substring(0,16).ToUpperInvariant());
        System.IO.Directory.CreateDirectory(folder);
        foreach(var row in output){
            string path=System.IO.Path.Combine(folder,row.Key);
            using(var file=new System.IO.FileStream(path,System.IO.FileMode.CreateNew,System.IO.FileAccess.Write,System.IO.FileShare.None))
                file.Write(row.Value,0,row.Value.Length);
        }
        if(!Matches(folder,output))throw new Exception("Не удалось проверить личные копии списков CAM. Проверьте "+folder);
        return folder+"\\";
    }
    static bool Matches(string folder,Dictionary<string,byte[]> output){
        if(System.IO.Directory.GetFiles(folder,"*.opt").Length!=output.Count)return false;
        foreach(var row in output){
            string path=System.IO.Path.Combine(folder,row.Key);
            if(!System.IO.File.Exists(path))return false;
            byte[] file=System.IO.File.ReadAllBytes(path);
            if(file.Length!=row.Value.Length)return false;
            for(int i=0;i<file.Length;i++)if(file[i]!=row.Value[i])return false;
        }
        return true;
    }
    public bool Enable(Part p){
        var s=Session.GetSession();
        if(s.GetEnvironmentVariableValue("UGII_MAJOR_VERSION")!="2606")
            throw new Exception("Автоподключение поддерживается в NX 2606.");
        string resource=System.IO.Path.Combine(s.GetEnvironmentVariableValue("UGII_BASE_DIR"),"MACH","resource");
        string source=System.IO.Path.Combine(resource,"template_set");
        string active=s.GetEnvironmentVariableValue(Sets);
        if(!SameDir(active,source)&&!Owned(Sets,active))throw Conflict(Sets);
        string cfg=s.GetEnvironmentVariableValue("UGII_CAM_CONFIG");
        if(!System.IO.File.Exists(cfg)||!SameDir(System.IO.Path.GetDirectoryName(cfg),System.IO.Path.Combine(resource,"configuration")))
            throw Conflict("UGII_CAM_CONFIG");
        string opt=null;
        foreach(string row in System.IO.File.ReadAllLines(cfg)){
            const string prefix="TEMPLATE_OPERATION,${UGII_CAM_TEMPLATE_SET_DIR}";
            if(row.Trim().StartsWith(prefix,StringComparison.OrdinalIgnoreCase)){opt=row.Trim().Substring(prefix.Length).Trim();break;}
        }
        if(String.IsNullOrEmpty(opt))throw Conflict("TEMPLATE_OPERATION");
        var before=new string[Keys.Length];
        for(int i=0;i<Keys.Length;i++){
            string key=Keys[i];before[i]=account.Read(key);
            if(!String.IsNullOrEmpty(account.Machine(key))||(before[i]!=null&&!Owned(key,before[i])))throw Conflict(key);
            if(key!=Sets){
                string v=s.GetEnvironmentVariableValue(key);
                if(!String.IsNullOrEmpty(v)&&!Owned(key,v))throw Conflict(key);
            }
        }
        string current=Environment.GetEnvironmentVariable(SPInstall.Variable);
        if(SPInstall.Active(s)&&String.IsNullOrEmpty(current))throw Conflict("QM_SPIRAL");
        bool now=String.IsNullOrEmpty(current)||Equal(current,dll);
        string next=PrepareSet(source,opt);
        SPInstall.Prepare(p,dir);
        if(now)SPInstall.Register(p,dir);
        Apply(before,new[]{dll,dll,next},true);
        return now;
    }
}
#endif

#if !SPIRAL_MODULE
internal static class SPPayload {
    internal const string Hash="4C7DEAB11D381AADBDFE4256A6A07820560E3E5710335A12881904DA65ABCDEC";
    internal const string Data=
        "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"+
        "1QoAAAYAYCLLAAoAniK7BE8CpSIAAAYAvSLLAAYAxiKYDAYA+yLLAAYANyMiIwYAWCPLAAYAjSPLAAYAkiPLAAYAtiOYDAYA4CMiIwYA/CPLAAYAgSTLAA4AmiSJBQoA"+
        "tyTCBAoA0STCBAoADSW7BBYAPCW7BIMClSUAAAoAziW7BJsC1yUAANMBJiYAAAYAOSYICAYASybLAAAAAAABAAAAAAABAAEACAEQABoAAAAFAAEAAQAAABAAHgAAAAkA"+
        "AwANAAgBEAAnAAAABQAdABIAAAEQAC4AAAAJACEAFQAAABAANQAAAAkAKgAfAAgBEAA9AAAABQAzACMAAAEQAEMAAAAJADYAJgADABAASgAAAAkAQQAwAAABEABPAAAA"+
        "CQBDADIAAAEQAFYAAAAJAFgASwAAARAAYgAAAAkAWwBNAIABEABqAAAACQBlAF0AAAAQAHMAAAAJAGUAZQAAARAAfAAAAAkAagBmAAABEACCAAAACQB5AH8AAAEQAIoA"+
        "AAAJAH0AhQADAQAAkQAAAA0AowDFAAsBEACcAAAABQCjAMkACwEQAJ8AAAAFAKUAygALARAApAAAAAUAqQDLAAsBEACpAAAABQCyAMsAAQAQALEAAAAJALYAywADARAA"+
        "3A8AAAkAuADZAAMBEADcDwAACQC5ANsAAwEQAFwRAAAJALwA3QADARAAgBEAAAkAvgDfAAMBEACTEQAACQDAAOAAAwEQAHAbAAAJAMIA4gADARAAcBsAAAkAyQDkAAMB"+
        "EABcEQAACQDKAOcAAwEQAIARAAAJAM4A6QADARAA3A8AAAkA0ADrAAMBEAByJQAACQDRAOwABgD1AAoABgD3AAoABgBhAQoABgBjAQoABgBoAQoABgBuAQoABgBxAQoA"+
        "BgB2AQoABgB9AQoABgCCAQoABgCHAQoABgCOAQoABgCSAQoABgCYAQoABgCfAQoABgClAQoABgCpAQoABgCsAUEABgCxAUEABgC3AUQABgC+AUQABgDVAQoABgDZAQoA"+
        "BgDiAQoABgDqAUQABgDwAUQABgD2AUQABgAIAksABgBBAmMABgBDAmMABgBFAmMABgBHAgoAAQBSAnYAAQBUAkEAAQBYAkEAAQBdAnsAAQBfAnsABgBhAgoABgBkAgoA"+
        "BgBnAgoABgBqAgoABgC+ArYABgDEAnsABgDKAmMABgDMAmMABgBFAmMABgBBAgoABgBDAgoABgDOAgoABgDQAkEABgDnAmMABgDpAmMABgDrAkEAAQD9AnsAAQD/AkEA"+
        "AQACA0EAAQAFAwoAAQAIAwoABgALAwoABgANAwoABgARA2MAAQAWA/oAAQAYA/4AAQAdA/4ABgBBAkEABgBDAkEAUYB1AwoABgB5A20BBgDpAnEBBgDQAkEABgB7A0EA"+
        "BgCDA0EABgCOA0EABgCWA0EABgCeA3UBBgCxAWMABgCgA2MABgCmA30BBgCrAwoABgCyAwoABgC9AwoABgDLA0EAAQDRAwoAAQDXA0EABgDmA0EAAQDuA0EABgAABGMA"+
        "BgDVBBQCBgDqBBgCBgDuBEQAVoAVBSsCBgDKAlQEBgD1AFgEBgD3AFgEBgAsBVgEBgAuBQoABgA0BQoABgBqBQoABgB0BUEAEQC3E1IOBgBCBQwFBgAsBQoABgCCAQoA"+
        "BgDQAhAFBgBsBkQAUYByBgoABgBQBSgFBgB/BhQCBgCHBhQCBgCOBhQCBgCTBiwFBgCYBjAFBgCeBjQFBgCjBisCBgCuAgoABgCoBjgFBgDmBngFBgDwBkQAAQBqBysC"+
        "AQBwBysCUYCWBysCBgDpAnEBBgAuBXgFBgDwBkQAUYDMAisCUYC0BysCUYC2BxQGMQDCBxwGEQB1CUEAEQB5CUEAEQB/CUEAEQCECUEAAQCLCSgFAQCQCfsGAQCYCUQA"+
        "AQCfCUQAAwCmCf8GAQCwCQMHAQC2CTAFAQC8CW0BAQDCCf8GAQDLCQsHAQDOCRMHAQDVCRsHAQDdCSMHAQDkCTAHAQDuCRwGAQD0CRwGAQD5CRwGAQAAChwGAQAFChwG"+
        "AQAKChwGAQAQChwGAQAWCgoAAQAcCkQAAQAiCkQAAQApCkQAAQAtCisCAQA9CjcHAQBFCisCAQBMCisCAQBUCisCBgBTC0EABgBVC0EABgBdAkEABgD9AkEABgBfAkEA"+
        "BgBXC0EABgBZCxQGBgBeCxQGBgBhCxQGBgBnCxQGBgBuCxQGBgB0CxwGBgB6CxwGBgB9CxoIBgCCCxwGBgCHC0EABgCKCxoIBgCRCxoIBgCWCxQGVoCcCysCNgCrCysC"+
        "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"+
        "COoAAAAAhhj5AFcAqwEQ6gAAAACGGPkAVwCrARjqAAAAAIYAtCVXAKsBAAABAFMLAAACAFULAAABABkMAAACAFcLAAABABkMAAACAFcLAAABABkMAAACABsMAAABAB0M"+
        "AAABAB0MAAABABkMAAABABkMAAACAFcLAAABAB8MAAABACEMAAACACMMAAABAB8MAAABABkMAAABABkMAAACACYMAAADACgMAAABAB8MAAABAB8MAAACAFcLAAABAB8M"+
        "AAABAB8MAAABAB8MAAABACoMAAACACwMAAADAC4MAAABABkMAAACAFcLAAADACwMAAABADEMAAABADcMAAABAB8MAAABADcMAAABAB8MAAABAB8MAAACADkMAAADADsM"+
        "AAABAD8MAAACAEQMAAADAEgMAAABAE0MAAACAFIMAAADAFcMAAABACYMAAABAGAMAAACACwMAAADAGYMAAABAB8MAAACAGsMAAABABkMAAACAFcLAAADAGsMAAABAHEM"+
        "AAACABkMAAADAFcLAAABAF4LAAACAB0MAAABAHYMAAACAHgMAAABAH4MAAACACwMAAADAIQMAAABAIoMAAABACoMAAACADkMAAABAB8MAAACAIwMAAABAB8MAAACAIwM"+
        "AgADAJEMAAABAFMLAAACABkMAAADAMQMAAABADcMAAABADcMAAACAMgMAAADADsMAAABAB8MAAABABkMAAACAMQMAAABAEQMAAABAFMLAAACAFULAAABADcMAAABAMoM"+
        "AAACAM4MAAABADcMAAACAB8MAgADANYMAAABADcMAAACACYMAAABADcMAAACAIoMAAABABkMAAACAFcLAAADAFIMAAABANsMAAACAOEMAAADAOYMAAABABkMAAACAFcL"+
        "AAABABkMAAACAFcLAAABAB8MAAABAB8MAAABAB8MAAABAB0MAAACAHYMAAABAB8MAAACAO0MAAABAB8MAAACAO0MAAABAB0MAAABAIILAAACAGELAAABAO8MAAABAPIM"+
        "AAABAO8MAAABABkMAAACAFcLAAABAFMLAAABAFcLAAACAFcMAAADAPcMAAABAFcLAAACAP0MAAADAMQMAAAEAAENAAABABYDAAACADkMAAADAO8MAAABAFcLAAACABYD"+
        "AAABAIoMAAACADkMAAADABYDAAABAAYNAAACADkMAAADALYJAAABAA0NAAACAO8MAAADALwJAAABABENAAACAHYMAAADABQNAAAEABkNAAAFAB4NAAABAP0CAAACAF4L"+
        "AAABAP0CAAABAP0CAAACADkMAAABABkMAAACAHYMAAADABYDAAAEABkNAAAFAB4NAAABAB0MAAACAHYMAAADABYDAAAEABkNAAABACQNAAACACkNAgADAC8NAAABAD8M"+
        "AAACAJEMAAADADsMAAAEAHYMAAAFACQNAAAGACkNAAABAMgMAAABAMgMAAABAMgMAAABAMgMAAABAB8MAAACAO8MAAABAB8MAAABAF4LAAABADYNAAACAP0MAAABAFkL"+
        "AAABADYNAAACADsNAAABAO8MAAABAO8MAAABAO8MAAABAEMNAAABAO8MAAABAEsNAAACAFQNAAABAO8MAAABAO8MAAACAF4LAAABAO8MAAACAF4LAAADAF8NAAABAMgM"+
        "AAACAP0CAAABAMgMAAABAPkJAAACAGMNAAADAO4JAAAEAGcNAAAFAGwNAAABAHANAAACAHQNAAABAHsNAAACAH4NAAADAIINAAAEAIcNAAAFAFMLAAAGAFULAAAHAI0N"+
        "AAAIAAsDAAAJAI8NAAAKAF4LAAALAJMNAAAMAJcNAAABAAsDAAACAJ0NAAABAAsDAAACAFcLAAADAIoMAAABAAsDAAACAKMNAAADAKcNAAAEAKoNAAABAAsDAAACAKMN"+
        "AAADAKcNAAAEAIINAAABAAsDAAACAK0NAAABAAsDAAACALANAAADALUNAAABAAsDAAABAAsDAAACALsNAAABAAsDAAACAMANAAABAF8CAAACAIcNAAADAMQNAAAEAHsN"+
        "AAABAAsDAAACAMkNAAADAFMLAAAEAFULAAAFAI0NAAAGAM0NAAAHAJYLAAABAHoLAAACALANAAADANANAAABAHoLAAACAIINAAADAIoMAAAEALANAAAFAJYLAAABAAsD"+
        "AAABAAsDAAACAHoLAAABAAsDAAACAGELAAABAM0NAAACAI0NAAADANYNAAAEANoNAAAFAOENAAAGAOgNAAAHAO8NAAAIAPUNAAAJAPwNAAAKAAQOAAALAAsOAAAMABAO"+
        "AAANABgOAAAOAB4OAAABACMOAAABAIcNAAACACcOAAADACMOAAABAMgMAAABAAsDAAACAMgMAAABAAsDAAACAC0OAAABAAsDAAACADMOAAABAAsDAAACADMOAAABAAsD"+
        "AAACADgOAAADADwOAAAEAEIOAAABAAsDAAACADgOAAADAEIOAAABAEgOAAABAF8CAAACAO0MAAADAFcLAAABAE0OAAACAFMOAAABAFsOAAACAE0OAAADAFMOAAABAGIO"+
        "AAACAHsNAAABAB8MAAACAOYMAAADAGgOAAABAB0MAAABAF4LAAACAOEMAAABAF4LAAABAAsDAAABAB0MAAABAF4LAAACAKMNAAADABkMAAABAF4LAAACACoMAAABAF4L"+
        "AAABAF4LAAACAFkLAAADAIINAAAEAFMLAAAFAFULAAAGAI0NAAAHAM0NAAAIAIcNAAAJAHMOAAABAFMLAAACAFULAAADAI0NAAAEACoMAAABAFMLAAACAFULAAADACoM"+
        "AAABAF4LAAACAFMLAAADAFULAAAEAI0NAAAFACoMAAABAF4LAAACAFMLAAADAFULAAAEAI0NAAAFAE0OAAAGAHgOAAABAF4LAAACAFMLAAADAFULAAAEAI0NAAAFAEwK"+
        "AAAGAIAOAAABAAsDAAACAJkOAAABAKEOAAABAKMNAAACAKkOAAABAF4LAAACAAENAAABAHoLAAACABkMAAADAC0OAAAEACcOAAABAK8OAAABAF4LAAACALQOAAABAAsD"+
        "AAACAKMNAAADAKcNAAAEAKoNAAABAFsOAAABALkOAAACAMAOAAABAAsDAAACAKMNAAADAKcNAAAEAKoNAAABAAsDAAACAKMNAAADAKcNAAAEAKoNAAAFAMcOAAAGALkO"+
        "AAABAHQNAAABANAOAAACAB0MAAABAFMLAAACAFULAAADAI0NAAAEAAsDAAABAFsOAAACANIOAAADAE0OAAAEAJYLAAABAJ0NAAACAKkOAAABAHsNAAABANoOAAABAN8O"+
        "AAABAOYOAAABAOYOAAABAOYOAAABAOYOAAABAGwNAAABAFcLAAACADkMAAABAFcLAAABAFcLAAABAB0MAAABALgbAAABABsMAAACAB0MAAABABsMAAACAB0MAAABAB8M"+
        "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"+
        "4QSOJIEWDAFhEBoJPAFvEDAJPAGEEEcADAG4AlcAEQKfJJ0WAQWmJKMWYQTCJKcWCQXdJK0WEQXtJLMWYQQBJUcAYQQbJdEWGQUtJVcAGQUyJW0IIQVIJVMAAQVWJW8H"+
        "AQEbC1cAAQVjJW8HAQW/JfsWAQH5APoHMQXdJScXYQTrJUcAUQADJjUXAQUUJm0IoQMeJpERoQMuJlAXSQVCJmsXUQVTJnEXSQVkJncXDQAMAWQBDgBsAS4CDQCoAR8F"+
        "DgDkAccFDgD0AewFDgD4AQEGCQD8ARcGDgDYAh4ILgAbAH0XLgAjAIYXAwPbAFwIIwPbAFwIQwPbAFwIYwPbAFwIgwPbAFwIowPbAFwIwwPbAFwI4wPbAFwIAwTbAFwI"+
        "IwTbAFwIQwTbAFwIgAvbAFwIgQzbAFwIRC0TAFwIcgiICJEIuwj3CP4IBAkLCVAJoAmwCbkJzwnbCeMJ7wkECj0KRAqNCtIK6gr7CgILEAsVCzkLYwt7C4YLkwusC7YL"+
        "2AsPDCsMSAxQDGEMqAzRDF4Nlg3IDecNNA59DiEPug/bD/QPKxCpEOEQABEOETMRPxF3EYYR7xFSEm0SghLSEksTlBPLExwURRR+FNMU3hT/FAoVDxUbFT0VVhVdFXUV"+
        "lxXLFVkWjRa6FtcW3xblFgwXLRc7F1kXAgABAAMAAwAIAAYACgAHAAAAWAE9AAAAXQE9AAAAKAJbAAAANAI9AAAAOgJfAAAAawNfAAAAtgQPAgIABQADAAIABgAFAAIA"+
        "DQAHAAIADgAJAAIADwALAAIAKQANAAIAMgAPANki5CLuIqEIwAjICA8JJAk1CUIJyAkkCkkKXApxCtwK4wrMCwkMwgw6DUENjg3bDV8Odg4PD+oQuBFuFHYUkxSaFKEU"+
        "qBS0FMwU+BQTFboVxBWGFkQBCwHHBwEAAAENAd8HAQBEAQ8B6QcBAAQBEQH5BwEABAETASIIAQAEARUBMQgBAAQBFwExCAEAAAEZAUcIAQAAARsBVAgBAAABHQFjCAEA"+
        "AAEfAXAIAQAAASEBgggBAAABIwGSCAEAAAElAaUIAQAAAScBsggBAAQBKQG7CAEAAAErAcUIAQAAAS0BywgBAAABLwHVCAIABAExAeMIAgAAATMB7wgCAAABNQEACQIA"+
        "AAE3AQoJAgAAATkBFwkCAAABOwEkCQIAAAE9ATEJAgAAAT8BOwkCAAABQQFLCQIAAAFDAVcJAgAEAUUBYAkDAAABbwHQIwEABAGXAbELAQAEgAAAAAAAAAAAAAAAAAAA"+
        "AABJDwAABAAAAAAAAAAAAAAAAQDCAAAAAAAuCgAAAAAAAAAAAAAAALsEAAAAAC4KpAYAAAAAAAAAAAAAiQUAAAAABAAAAAAAAAAAAAAAAQDCEAAAAAAuCgAAAAAAAAAA"+
        "AAAAAPARAAAAAAkACAASABEAEwARABQAEQAVABEAFgARABgABQAZAAoAGgAKABsACgAcAAoAHQAPAB4AEAAfABEAIAARACEAFwAiABcANQDyCAAAADxNb2R1bGU+AFFN"+
        "U3BpcmFsMTEwLmRsbABTUFYAU1BDb25maWcAU1BFZGdlAFNQVHJlZQBTUFNoYXBlAFNQQ3V0AFNQR3JpZABQYWlyAFNQUGxhbgBTUEdyb3VwTm9kZQBTUEZyYW1lAFNQ"+
        "TmF0aXZlAFNQTW90aW9uAFNQSm9iAFNQU3RhdGUAU1BGb3JtAERpYWxvZ1Byb2MAUFQAUmVjdABJdGVtAE1vbml0b3IATlhfU3BpcmFsX1BvY2tldABtc2NvcmxpYgBT"+
        "eXN0ZW0AVmFsdWVUeXBlAE9iamVjdABNdWx0aWNhc3REZWxlZ2F0ZQBYAFkALmN0b3IAb3BfQWRkaXRpb24Ab3BfU3VidHJhY3Rpb24Ab3BfTXVsdGlwbHkAZ2V0X0xl"+
        "bjIAZ2V0X0xlbgBVbml0AExlZnQARG90AENyb3NzAFJheQBUb1N0cmluZwBMZW4yAExlbgBEAFN0ZXAARGVwdGgARHoAU2lkZQBCb3R0b20AU2FmZQBGZWVkAFBsdW5n"+
        "ZQBScG0AQmxlbmQARW50cnlSAEFuZ2xlAFJ1bgBBegBNb2RlAEVudHJ5AE5hdGl2ZQBJbndhcmQAZ2V0X0NlbnRlckhlbGl4AEFpcgBBcHByb2FjaABSZXRyYWN0AENs"+
        "aW1iAEZpeGVkAEZpbmlzaABOdWxsYWJsZWAxAFBpY2sAZ2V0X0xpbWl0AGdldF9MZXZlbHMAQ2hlY2sAQ2VudGVySGVsaXgATGltaXQATGV2ZWxzAEEAQgBWAEludgBE"+
        "MgBIaXQARQBsb3cAaGlnaABsAHIAWDAAWDEAWTAAWTEASW5jbHVkZQBTeXN0ZW0uQ29sbGVjdGlvbnMuR2VuZXJpYwBMaXN0YDEAQm91bmQAQmVzdABEaXN0AEluc2lk"+
        "ZQBDbGVhcmFuY2UAQ2xlYXIATG9vcHMARWRnZXMATwBVAFIAS2luZABCb3gAUmVjdERpc3QAQXJlYQBQAEMARGlyAEFjdGlvbmAxAFdhbGsAdABueABueQB4MAB5MABo"+
        "AE1heABQZWFrAGYAcHJldgBxdWV1ZQBBdABSYW1wU3RhcnQAZ2V0X0NvdW50AE5vZGUAUm91dGUARGljdGlvbmFyeWAyAExpbmsAT25FZGdlAFBhdGhzAE1pc3NlZABD"+
        "b3VudABBZGQAVGF1AFMAU3BpcmFscwBDb25uZWN0b3JzAFJlcGFpcnMATGltaXRlZABRAFN0YXJ0AEdyaWQATWFyZ2luAFBsYW5MZW5ndGgARWZmZWN0aXZlU3RlcABS"+
        "aW5ncwBndWFyZABzZW5zZQBnZXRfSGVyZQBMb29wRW5kAHdhbGxTdGFydABUYW5nZW50AEhlbGl4Q2VudGVyAFJldmVyc2VTcGlyYWwARml0c0F0AFByb2plY3QAT3V0"+
        "c2lkZVN0YXJ0AFNldEVudHJ5AExpbmUAQXJjAFRvAEFyY09LAFRyYWNlAENoZWNrUGF0aABDaXJjbGUATG9jYWwAUmVjdGFuZ2xlAFNpbXBsaWZ5AFJvdW5kAENsb3Nl"+
        "c3QAUm90YXRlAFNhbXBsZQBNb3JwaABCbGVuZExpbmtzAEdlbmVyYWwASGVyZQBOWE9wZW4ATlhPcGVuLkNBTQBOQ0dyb3VwAEdyb3VwAE9yaWVudEdlb21ldHJ5AE1j"+
        "cwBDb250YWluc1NvdXJjZQBDQU1TZXR1cABWaWV3AE9wZXJhdGlvbgBHdWlkZQBQb2ludDNkAFZlY3RvcjNkAFoARmxvb3IAQm9keVRvcABEZWx0YQBYWQBIZWlnaHQA"+
        "QWJzAFBhcnQAUmVzb2x2ZU1jcwBSZWFkAENvcHkAQm91bmRhcnlaAERlZmluZWRQbGFuZXMARmluaXRlAE5YT3Blbi5VRgBVRkNhbWJuZABCb3VuZGFyeURhdGEAQm91"+
        "bmRhcnlQbGFuZQBVc2VGbG9vcgBUb3BvbG9neQBCb3VuZGFyaWVzAFZhbGlkAEluaGVyaXRhYmxlVG9vbERlcEJ1aWxkZXIATGVuZ3RoAEluaGVyaXRhYmxlRmVlZEJ1"+
        "aWxkZXIARmVlZHNCdWlsZGVyAFNwZWVkcwBOY21DbGVhcmFuY2VCdWlsZGVyAE5jbVBsYW5hckJ1aWxkZXIAQ3V0TGV2ZWxQbGFuYXIAQ2FtUGF0aE1vdGlvblR5cGUA"+
        "SGVsaXgAQXJjVG9sZXJhbmNlAFByb2dyYW0ATWV0aG9kAEdlb20AVG9vbABGcmFtZQBQbGFuAE5hbWUATW92ZXMAVG9vbFZhbABJc01pbGwAQ2hlY2tUb29sAFB1c2gA"+
        "V2FsbFJhbXAARml4ZWRIZWxpeABCdWlsZABPdmVycmlkZVoAUGVyY2VudABMZWdhY3kAUGxhbmFyVmVyc2lvbgBPdXJzAExvYWQAUG9zAEVtaXQAUGF0aABTcGluZGxl"+
        "AENhbVBhdGhUb29scGF0aEV2ZW50VHlwZQBNZXRhZGF0YQBTdHJpcABEaXNjYXJkAFdyaXRlAFZlcmlmeQBzdGFnZQByb2xsYmFjawBTdW1tYXJ5AFNhdmVQYXJhbWV0"+
        "ZXJzAEFwcGx5AEtleQBQcmVzZW50AE51bWJlcgBJbmRleABTYXZlAEcARGlhbG9nU3R5bGUAWmVybwBEaWFsb2dCb3hJbmRpcmVjdFBhcmFtVwBFbmREaWFsb2cAQ3Jl"+
        "YXRlV2luZG93RXhXAFNldFdpbmRvd1RleHRXAFN5c3RlbS5UZXh0AFN0cmluZ0J1aWxkZXIAR2V0V2luZG93VGV4dFcAU2VuZE1lc3NhZ2VXAFNlbmRUZXh0AEVuYWJs"+
        "ZVdpbmRvdwBJbnZhbGlkYXRlUmVjdABVcGRhdGVXaW5kb3cATW9uaXRvckZyb21XaW5kb3cAR2V0TW9uaXRvckluZm9XAEFkanVzdFdpbmRvd1JlY3RFeABTZXRXaW5k"+
        "b3dQb3MARmlsbFJlY3QARHJhd1RleHRXAEdldERDAFJlbGVhc2VEQwBHZXREZXZpY2VDYXBzAENyZWF0ZUZvbnRXAENyZWF0ZVNvbGlkQnJ1c2gAQ3JlYXRlUGVuAERl"+
        "bGV0ZU9iamVjdABTZWxlY3RPYmplY3QAU2V0VGV4dENvbG9yAFNldEJrTW9kZQBTZXRQb2x5RmlsbE1vZGUAUG9seVBvbHlnb24AUG9seWxpbmUAR2V0TW9kdWxlSGFu"+
        "ZGxlVwBSZ2IAaW5rAG11dGVkAGJsdWUAb3JhbmdlAHBhcnQAZWRpdGluZwBpbnNpZGUAbGVnYWN5AFN1Ym1pdHRlZABlbnRyeQBmcmFtZQBzaGFwZQBhcHByb3ZlZABj"+
        "dAB2YWx1ZXMAaW5kaWNlcwBncm91cHMAcmVzb3VyY2VzAG93bmVyAGZvcm0AbW9kdWxlAGZvbnQAYm9sZAB3aGl0ZQBmaWVsZABzY2FsZQByZWFkeQBmaW5pc2gAYmFk"+
        "AGlzc3VlAEV4Y2VwdGlvbgBmYWlsdXJlAHJlcG9ydABjYXB0aW9uAGRpYWdub3N0aWMAUmVwb3J0AEVycm9yAEZvcm1hdABBZGRQYXJlbnQAS2VlcABQeABTZW5kAFNl"+
        "dABDaGlsZABMYWJlbABIZWFkAEJ1dHRvbgBGaWVsZABDb21ibwBJbml0AERpc3BsYXlDaGlsZABTaG93UmVwb3J0QnV0dG9uAFN0YXR1cwBTdGFsZQBSZWZyZXNoU2hh"+
        "cGUATnVtAENhbGN1bGF0ZQBTdHJva2UARHJhdwBDb21tYW5kAFByb2MAU2hvdwBJbnZva2UASUFzeW5jUmVzdWx0AEFzeW5jQ2FsbGJhY2sAQmVnaW5JbnZva2UARW5k"+
        "SW52b2tlAHgAeQBiAHR5cGUAaWQAaW5kZXgAYWN0aW9uAHN0YXRlAGNoaWxkAGRjAGFyZWEAZGF0YQBjYgBib3VuZHMAd29yawBmbGFncwBTQ1JJUFRfVkVSU0lPTgBU"+
        "aXRsZQBNZXNzYWdlQm94VwBNZXNzYWdlAERldGFpbHMAQWN0aW9uAFNlbGVjdEluTlgAV29yawBwb3N0dHAAdWRvcAB1ZG9wY29weQB1ZG9wZGVsZXRlAE1haW4AR2V0"+
        "VW5sb2FkT3B0aW9uAGEAawB2AHAAZQByMgBpAGoAcwBkAGQyAGxvb3BzAHEAYwBkaXIAZnJvbQB0b2wAZW1pdAB0cmVlAHN0ZXAAZGlhbWV0ZXIAc2hpZnQAc2VlZABs"+
        "aW1pdABsaW5rAHoAY2xpbWIAc3dlcHQAcmVhY2gAbgBuZXh0AGNlbnRlcgBTeXN0ZW0uUnVudGltZS5JbnRlcm9wU2VydmljZXMAT3V0QXR0cmlidXRlAGN1dABvAHJh"+
        "dwBjb250b3VyAGRpc3QAc2V0dXAAdmlldwBzb3VyY2UAZwBvcAByb3dzAGxhYmVsAHJwbQBuYW1lAGxldmVscwBqb2IAeHkAZmVlZABraW5kAGhlbGl4AGRyb3AAc2xv"+
        "cGUAbGVuZ3RoAHBhdGgAZGlzY2FyZABjcmVhdGVkAGV4aXN0aW5nAGZyb21EaWFsb2cAbWF4AGRsZwBwcm9jAGFyZwB3aW4AcmVzdWx0AGV4AGNscwB0ZXh0AHN0eWxl"+
        "AHcAcGFyAG1vZABwYXJhbQB2YWx1ZQBtc2cAd3AAbHAAb24AcmVjdABlcmFzZQBmbGFnAG1vbgBtZW51AGlucwBodABicnVzaABlc2MAb3JpZW50AHdlaWdodABpdGFs"+
        "aWMAdW5kZXIAc3RyaWtlAGNoYXJzZXQAb3V0cHV0AGNsaXAAcXVhbGl0eQBwaXRjaABmYWNlAHJnYgB3aWR0aABjb2xvcgBtb2RlAHB0cwBzaXplcwBjb3VudABmaWxl"+
        "AHRpdGxlAGNvbnRlbnQAcGFyZW50AHdoZXJlAHVzZXJQYXJhbXMAaGVhZABpbml0aWFsAG9wdHMAUGFyYW1BcnJheUF0dHJpYnV0ZQBjb21tYW5kAHZpc2libGUAZXJy"+
        "b3IAaXRlbQBjb2RlAG9iamVjdABtZXRob2QAY2FsbGJhY2sAdQBtZXNzYWdlAHBpY2sAcHJvbXB0AGFyZ3MAU3lzdGVtLlJ1bnRpbWUuQ29tcGlsZXJTZXJ2aWNlcwBD"+
        "b21waWxhdGlvblJlbGF4YXRpb25zQXR0cmlidXRlAFJ1bnRpbWVDb21wYXRpYmlsaXR5QXR0cmlidXRlAFFNU3BpcmFsMTEwAFN0cnVjdExheW91dEF0dHJpYnV0ZQBM"+
        "YXlvdXRLaW5kAE1hdGgAU3FydABJbnZhbGlkT3BlcmF0aW9uRXhjZXB0aW9uAENvcwBTaW4ARG91YmxlAFN0cmluZwBDb25jYXQAQ2VpbGluZwBJc0luZmluaXR5AElz"+
        "TmFOAE1pbgBUb0FycmF5ADw+Y19fRGlzcGxheUNsYXNzMQA8LmN0b3I+Yl9fMABDb21wYXJlVG8AQ29tcGFyaXNvbmAxAENvbXBhcmVyYDEAQ3JlYXRlAEFycmF5AElD"+
        "b21wYXJlcmAxAFNvcnQAQ29tcGlsZXJHZW5lcmF0ZWRBdHRyaWJ1dGUARW51bWVyYXRvcgBHZXRFbnVtZXJhdG9yAGdldF9DdXJyZW50AGdldF9JdGVtAE1vdmVOZXh0"+
        "AElEaXNwb3NhYmxlAERpc3Bvc2UAQXRhbjIASW50MzIAVHJ5R2V0VmFsdWUAc2V0X0l0ZW0AU3lzdGVtLkNvcmUASGFzaFNldGAxAEtleUNvbGxlY3Rpb24AZ2V0X0tl"+
        "eXMAQ29udGFpbnMAUmV2ZXJzZQBnZXRfSGFzVmFsdWUAR2V0VmFsdWVPckRlZmF1bHQAZ2V0X1ZhbHVlAElFbnVtZXJhYmxlYDEASW5zZXJ0UmFuZ2UAb2sAPD40X190"+
        "aGlzADxBcmNPSz5iX18wADw+Y19fRGlzcGxheUNsYXNzNQBsaXN0ADxUcmFjZT5iX18zADw+Y19fRGlzcGxheUNsYXNzOAA8PmNfX0Rpc3BsYXlDbGFzc2EAQ1MkPD44"+
        "X19sb2NhbHM5AGxpbQA8Q2hlY2tQYXRoPmJfXzcAQm9vbGVhbgBSZW1vdmVSYW5nZQBUYW4AQnl0ZQBSZW1vdmVBdABOWE9wZW4uVXRpbGl0aWVzAFRhZwBHZXRSb290"+
        "AFRhZ2dlZE9iamVjdABnZXRfVGFnAENBTU9iamVjdABHZXRNZW1iZXJzAGdldF9DQU1TZXR1cABOQ0dyb3VwQ29sbGVjdGlvbgBnZXRfQ0FNR3JvdXBDb2xsZWN0aW9u"+
        "AE1pbGxPcmllbnRHZW9tQnVpbGRlcgBDcmVhdGVNaWxsT3JpZW50R2VvbUJ1aWxkZXIAT3JpZW50R2VvbUJ1aWxkZXIAQ2FydGVzaWFuQ29vcmRpbmF0ZVN5c3RlbQBn"+
        "ZXRfTWNzAENvb3JkaW5hdGVTeXN0ZW0AZ2V0X09yaWdpbgBHZXREaXJlY3Rpb25zAEJ1aWxkZXIARGVzdHJveQBNZW1iZXJ3aXNlQ2xvbmUAcGxhbmVfdHlwZQBvcmln"+
        "aW4AbWF0cml4AFVGU2Vzc2lvbgBHZXRVRlNlc3Npb24AVUZQYXJhbQBnZXRfUGFyYW0AQXNrVGFnVmFsdWUATlhPYmplY3RNYW5hZ2VyAEdldABYZm9ybQBNYXRyaXgz"+
        "eDMAZ2V0X09yaWVudGF0aW9uAFp4AFp5AFp6ADxUb3BvbG9neT5iX18wAENTJDw+OV9fQ2FjaGVkQW5vbnltb3VzTWV0aG9kRGVsZWdhdGUxAEdldFBhcmVudABnZXRf"+
        "Q2FtYm5kAENhbUdlb21UeXBlAEFza0JvdW5kYXJpZXMAQXNrSW50VmFsdWUASW50UHRyAEFza0JvdW5kYXJ5RGF0YQBDYW1Cb3VuZGFyeVR5cGUAYm91bmRhcnlfdHlw"+
        "ZQBBc2tCb3VuZGFyeUl0ZW1zAEFza0l0ZW1FbnRpdHkARWRnZQBDdXJ2ZQBCb2R5AEdldEJvZHkAVUZNb2RsAGdldF9Nb2RsAEFza0N1cnZlUG9pbnRzAEFza0JvdW5k"+
        "aW5nQm94AFBhcmFtVmFsdWVJbnRlbnQAZ2V0X0ludGVudABJbmhlcml0YWJsZURvdWJsZUJ1aWxkZXIARmVlZFJhdGVVbml0AGdldF9Vbml0AGdldF9TcGluZGxlUnBt"+
        "QnVpbGRlcgBJbmhlcml0YWJsZUludEJ1aWxkZXIAZ2V0X1Rvb2xEaXJlY3Rpb25CdWlsZGVyAGdldF9TcGluZGxlTW9kZUJ1aWxkZXIAZ2V0X1NwaW5kbGVScG1Ub2dn"+
        "bGUAQXNrRG91YmxlVmFsdWUAZ2V0X09wdGltaXplRmVlZFJhdGVXaGVuR2VuZXJhdGluZwBnZXRfRmVlZEN1dEJ1aWxkZXIAZ2V0X0ZlZWRFbmdhZ2VCdWlsZGVyAGdl"+
        "dF9GZWVkQXBwcm9hY2hCdWlsZGVyAGdldF9GZWVkUmV0cmFjdEJ1aWxkZXIAQ2xlYXJhbmNlVHlwZXMAZ2V0X0NsZWFyYW5jZVR5cGUAZ2V0X1NhZmVEaXN0YW5jZQBQ"+
        "bGFuZQBnZXRfUGxhbmVYZm9ybQBnZXRfTm9ybWFsAEN1dGNvbVR5cGVzAGdldF9DdXRjb21UeXBlAFBvaW50AEdldFByZWRyaWxsUG9pbnRzAE5jbVBsYW5hckVuZ1Jl"+
        "dEJ1aWxkZXIAZ2V0X0VuZ2FnZUluaXRpYWxDbG9zZWRCdWlsZGVyAEVuZ1JldFR5cGVzAGdldF9FbmdSZXRUeXBlAGdldF9FbmdhZ2VDbG9zZWRBcmVhQnVpbGRlcgBn"+
        "ZXRfRGlhbWV0ZXJCdWlsZGVyAGdldF9IZWxpY2FsUmFtcEFuZ2xlQnVpbGRlcgBnZXRfTWluUmFtcExlbmd0aEJ1aWxkZXIATWVhc3VyZUhlaWdodEZyb20AZ2V0X0hl"+
        "aWdodEZyb20AZ2V0X0hlaWdodEJ1aWxkZXIATmNtU3Vib3BCdWlsZGVyAEdldFJlZ2lvblN0YXJ0UG9pbnRzAGdldF9Db29yZGluYXRlcwBUeXBlcwBnZXRfQ3V0TGV2"+
        "ZWxUeXBlAGdldF9Db21tb25EZXB0aABnZXRfTWluaW11bURlcHRoAGdldF9EaXN0YW5jZUZyb21Ub3AAZ2V0X0Rpc3RhbmNlRnJvbUZsb29yAGdldF9JbmNyZW1lbnRh"+
        "bFNpZGVTdG9jawBPcGVyYXRpb25Db2xsZWN0aW9uAGdldF9DQU1PcGVyYXRpb25Db2xsZWN0aW9uAFBsYW5hck1pbGxpbmdCdWlsZGVyAENyZWF0ZVBsYW5hck1pbGxp"+
        "bmdCdWlsZGVyAE9wZXJhdGlvbkJ1aWxkZXIAZ2V0X1Bvc3RUb29sUGF0aEV4aXQAb3BfSW5lcXVhbGl0eQBQbGFuYXJPcGVyYXRpb25CdWlsZGVyAFRvb2xBeGlzRml4"+
        "ZWQAZ2V0X1Rvb2xBeGlzRml4AGdldF9Ub29sQXhpc1R5cGUAVG9vbEF4aXNCYXNlAERpcmVjdGlvbgBnZXRfVmVjdG9yAE1pbGxPcGVyYXRpb25CdWlsZGVyAE1pbGxD"+
        "dXRQYXJhbWV0ZXJzAGdldF9DdXRQYXJhbWV0ZXJzAFN0ZXBvdmVyQnVpbGRlcgBnZXRfQm5kU3RlcG92ZXIAZ2V0X05vbkN1dHRpbmdCdWlsZGVyAGdldF9BZGRpdGlv"+
        "bmFsUGFzc2VzAGdldF9Vc2VQcmV2aW91czJkSXB3AGdldF9DdXRXYWxsc09ubHkAZ2V0X1pkZXB0aE9mZnNldABDdXRQYXJhbWV0ZXJzAGdldF9QYXJ0U3RvY2sAZ2V0"+
        "X0Zsb29yU3RvY2sAQ3V0RGlyZWN0aW9uAGdldF9DdXREaXJlY3Rpb24AZ2V0X1R5cGUAQ3V0UGFyYW1ldGVyc1BhdHRlcm5EaXJlY3Rpb25UeXBlcwBnZXRfUGF0dGVy"+
        "bkRpcmVjdGlvbgBTdGVwb3ZlclR5cGVzAGdldF9TdGVwb3ZlclR5cGUAZ2V0X1BlcmNlbnRUb29sRmxhdEJ1aWxkZXIAZ2V0X0Rpc3RhbmNlQnVpbGRlcgBnZXRfQ3V0"+
        "TGV2ZWwAQ29ybmVyQ29udHJvbEJ1aWxkZXIAZ2V0X0Nvcm5lckNvbnRyb2wAU21vb3RoaW5nT3B0aW9ucwBnZXRfU21vb3RoaW5nT3B0aW9uAGdldF9GaWxsZXRpbmdS"+
        "YWRpdXMAZ2V0X0ZlZWRzQnVpbGRlcgBnZXRfQ2xlYXJhbmNlQnVpbGRlcgBnZXRfVHJhbnNmZXJDbGVhcmFuY2VCdWlsZGVyAFN1YnR5cGVzAEdldFR5cGVBbmRTdWJ0"+
        "eXBlADw+Y19fRGlzcGxheUNsYXNzMgByaW5nAGRpc3RhbmNlcwBwZXJpbWV0ZXIAYmVzdABzdGF0aW9uADxXYWxsUmFtcD5iX18wAGVuZABNaWxsVXNlckRlZmluZWQA"+
        "TlhPYmplY3QAQXR0cmlidXRlVHlwZQBIYXNVc2VyQXR0cmlidXRlAEdldEludGVnZXJVc2VyQXR0cmlidXRlAFBsYW5hck1pbGxpbmcAZ2V0X05hbWUAVUZVZG9wAGdl"+
        "dF9VZG9wAEFza09wZXIAVUZPcGVyAGdldF9PcGVyAEFza1BhdGgAb3BfRXF1YWxpdHkAVUZQYXRoAGdldF9QYXRoAEluaXRUb29sUGF0aABTcGluZGxlT24Ac3BlZWQA"+
        "bWF4cnBtAHJhbmdlAFNwaW5kbGVNb2RlAGRpcmVjdGlvbgBzcGVlZF9mbGFnAG1heHJwbV9mbGFnAHJhbmdlX2ZsYWcAQ3JlYXRlU3BpbmRsZU9uAExpbmVhck1vdGlv"+
        "bgBwb3NpdGlvbgB0b29sX2F4aXMAZmVlZF92YWx1ZQBGZWVkVW5pdABmZWVkX3VuaXQATW90aW9uVHlwZQBDcmVhdGVMaW5lYXJNb3Rpb24ASGVsaWNhbE1vdGlvbgBz"+
        "dGFydABzdGFydF90b29sX2F4aXMAZW5kX3Rvb2xfYXhpcwBhcmNfYXhpcwBhcmNfY2VudGVyAGFyY19yYWRpdXMAdG9sZXJhbmNlAHRpbWVzAG1hdGVyaWFsX3NpZGUA"+
        "U2hhcGUAQ3JlYXRlSGVsaWNhbE1vdGlvbgBDaXJjdWxhck1vdGlvbgBDcmVhdGVDaXJjdWxhck1vdGlvbgBFbmRUb29sUGF0aABBcHBlbmRVZGUAUGF0aEV2ZW50AEdl"+
        "dExhc3RFdmVudABVZGUAR2V0VWRlAFVkZVBhcmFtZXRlcgBHZXRQYXJhbWV0ZXIAc2V0X09wdGlvblRleHQAc2V0X1BhcmFtZXRlckFjdGl2ZQBzZXRfRG91YmxlVmFs"+
        "dWUAU2V0VWRlAGdldF9OdW1iZXJPZlRvb2xwYXRoRXZlbnRzAENhbVBhdGhNb3Rpb25TaGFwZVR5cGUASXNUb29scGF0aEV2ZW50QU1vdGlvbgBEZWxldGVPbmVFdmVu"+
        "dABHZXRUb29scGF0aEV2ZW50VHlwZQBHZXRQYXRoAFNhdmVQYXRoAFBhdGhMaW5lYXJNb3Rpb24ATmV3UGF0aExpbmVhck1vdGlvbgBQYXRoQ2lyY3VsYXJNb3Rpb24A"+
        "TmV3UGF0aENpcmN1bGFyTW90aW9uAFBhdGhIZWxpeE1vdGlvbgBOZXdQYXRoSGVsaXhNb3Rpb24Ac2V0X0VuZFBvaW50AHNldF9Ub29sQXhpcwBzZXRfTW90aW9uVHlw"+
        "ZQBzZXRfSXNDdXN0b21GZWVkcmF0ZQBDYW1QYXRoRmVlZFVuaXRUeXBlAFNldEZlZWRyYXRlAEFwcGVuZExpbmVhck1vdGlvbgBzZXRfQXJjQ2VudGVyAHNldF9BcmNS"+
        "YWRpdXMAc2V0X0FyY0F4aXMAQ2FtUGF0aERpcgBzZXRfRGlyZWN0aW9uAHNldF9OdW1iZXJPZlJldm9sdXRpb25zAEFwcGVuZEhlbGl4TW90aW9uAEFwcGVuZENpcmN1"+
        "bGFyTW90aW9uAEFzazJkVmFsdWUAR2V0Rmlyc3RFdmVudABHZXROZXh0AFRyYW5zaWVudE9iamVjdABJc1Rvb2xwYXRoRXZlbnRVZGUAU3RyaW5nQ29tcGFyaXNvbgBF"+
        "cXVhbHMAZ2V0X0RvdWJsZVZhbHVlAGdldF9PcHRpb25UZXh0AEdldExpbmVhck1vdGlvbgBHZXRDaXJjdWxhck1vdGlvbgBHZXRIZWxpeE1vdGlvbgBnZXRfRW5kUG9p"+
        "bnQAR2V0RmVlZHJhdGUAZ2V0X0RpcmVjdGlvbgBnZXRfQXJjQ2VudGVyAGdldF9BcmNSYWRpdXMAQXBwZW5kTGluZQBBcHBlbmQAU2V0SW50VmFsdWUAU2V0RG91Ymxl"+
        "VmFsdWUAU2V0MmRWYWx1ZQBTZXNzaW9uAEdldFNlc3Npb24AUGFydENvbGxlY3Rpb24AZ2V0X1BhcnRzAGdldF9Xb3JrAFVuZG9NYXJrSWQATWFya1Zpc2liaWxpdHkA"+
        "U2V0VW5kb01hcmsASXNUb29sUGF0aExvY2tlZABVc2VyRGVmaW5lZE9wcgBTZXRTdGF0dXNUb1JlZ2VuZXJhdGUAQXNrUGF0aEV4aXN0cwBEZWxldGVUb29sUGF0aABE"+
        "ZWxldGVVbmRvTWFyawBHZW5lcmF0ZVRvb2xQYXRoAEdldFN0YXR1cwBVbmRvVG9NYXJrAEFnZ3JlZ2F0ZUV4Y2VwdGlvbgBHZXRSZWFsVXNlckF0dHJpYnV0ZQA8U2F2"+
        "ZT5iX18wADxTYXZlPmJfXzEAVXBkYXRlAE9wdGlvbgBTZXRVc2VyQXR0cmlidXRlAEFjdGlvbmAyAERsbEltcG9ydEF0dHJpYnV0ZQB1c2VyMzIuZGxsAGdkaTMyLmRs"+
        "bABrZXJuZWwzMi5kbGwARW52aXJvbm1lbnQAZ2V0X05ld0xpbmUAUmVwbGFjZQBSZW1vdmUAU3lzdGVtLkdsb2JhbGl6YXRpb24AQ3VsdHVyZUluZm8AZ2V0X0ludmFy"+
        "aWFudEN1bHR1cmUASUZvcm1hdFByb3ZpZGVyAENvbnRhaW5zS2V5AG9wX0V4cGxpY2l0AGdldF9DYXBhY2l0eQBUeXBlAFJ1bnRpbWVUeXBlSGFuZGxlAEdldFR5cGVG"+
        "cm9tSGFuZGxlAE1hcnNoYWwAU2l6ZU9mAGdldF9MZW5ndGgAU2hvd1dpbmRvdwBUcmltAE51bWJlclN0eWxlcwBUcnlQYXJzZQBhcgBzYwBGdW5jYDIAPERyYXc+Yl9f"+
        "MwBDUyQ8PjhfX2xvY2FsczYAPERyYXc+Yl9fNABUb0ludDY0AGdldF9NZXNzYWdlAFB0clRvU3RydWN0dXJlAEFsbG9jSEdsb2JhbABXcml0ZUludDMyAFdyaXRlSW50"+
        "MTYAR2V0TGFzdFdpbjMyRXJyb3IAR0MAS2VlcEFsaXZlAEZyZWVIR2xvYmFsAFVGVWkAZ2V0X1VpAEdldERlZmF1bHRQYXJlbnQAQ0FNU2Vzc2lvbgBnZXRfQ0FNU2Vz"+
        "c2lvbgBQYXRoRGlzcGxheQBnZXRfUGF0aERpc3BsYXkAU2hvd1Rvb2xQYXRoAC5jY3RvcgBnZXRfSXNCYXRjaABMaXN0aW5nV2luZG93AGdldF9MaXN0aW5nV2luZG93"+
        "AE9wZW4AV3JpdGVMaW5lAE5YRXhjZXB0aW9uAGdldF9FcnJvckNvZGUATG9ja1VnQWNjZXNzAFVubG9ja1VnQWNjZXNzADw+Y19fRGlzcGxheUNsYXNzMwBDUyQ8Pjhf"+
        "X2xvY2FsczIAUG9pbnRCYXNlTWV0aG9kAGhvdwB0YWcAYW5zd2VyADxQaWNrPmJfXzAAUG9pbnRDb25zdHJ1Y3QAQmFzZVBhcnQAVW5pdHMAZ2V0X1BhcnRVbml0cwBJ"+
        "c0NhbVNlc3Npb25Jbml0aWFsaXplZABHZXRDYW1FeGl0T2JqZWN0AFNldFN0YXR1cwBBc2tVZG9wAFB1cnBvc2UAQXNrUHVycG9zZQBFbmNvZGluZwBnZXRfVVRGOABD"+
        "b252ZXJ0AEZyb21CYXNlNjRTdHJpbmcAR2V0U3RyaW5nAAAAACEdBEMEOwQ1BDIEPgQ5BCAAPgRCBEAENQQ3BD4EOgQuAAELMAAuACMAIwAjAAAHIAAvACAAADsfBEAE"+
        "PgQyBDUEQARMBEIENQQgAEcEOARBBDsEPgQyBEsENQQgAD8EMARABDAEPAQ1BEIEQARLBC4AAWMoBDAEMwQgAFgAWQAgADQEPgQ7BDYENQQ9BCAAMQRLBEIETAQgADEE"+
        "PgQ7BEwESAQ1BCAAPQRDBDsETwQgADgEIAA0BD4EIAA4ADAAJQAgADQEOAQwBDwENQRCBEAEMAQuAAF/HwRABD4EMgQ1BEAETARCBDUEIAAzBDsEQwQxBDgEPQRDBCwA"+
        "IAA/BEAEOAQ/BEMEQQQ6BDgEIAA4BCAASAQwBDMEIABaAC4AIAAUBD4EPwRDBEEEOgQwBDUEQgRBBE8EIAA0BD4EIAAxADAAMAAwACAAQQQ7BD4EUQQyBC4AAXUXBDAE"+
        "NAQwBDkEQgQ1BCAAPwQ+BDsEPgQ2BDgEQgQ1BDsETAQ9BEsENQQgAD8EPgQ0BDAERwQ4BCwAIAA+BDEEPgRABD4EQgRLBCAAOAQgAD0ENQQ+BEIEQAQ4BEYEMARCBDUE"+
        "OwRMBD0ESwQ5BCAAUgAuAAEhSABlAGwAaQBjAGEAbAAgAEQAaQBhAG0AZQB0AGUAcgAAJ00AaQBuAGkAbQB1AG0AIABSAGEAbQBwACAATABlAG4AZwB0AGgAAICXIAAU"+
        "ICAANAQ4BDAEPAQ1BEIEQAQgADIEOAQ9BEIEMAQgAEYENQQ9BEIEQAQwBCAARARABDUENwRLBCAANAQ+BDsENgQ1BD0EIAAxBEsEQgRMBCAAMQQ+BDsETARIBDUEIAAw"+
        "ACAAOAQgADwENQQ9BEwESAQ1BCAANAQ4BDAEPAQ1BEIEQAQwBCAARARABDUENwRLBC4AAWFNAGkAbgBpAG0AdQBtACAAUgBhAG0AcAAgAEwAZQBuAGcAdABoACAAPQQ1"+
        "BCAAPAQ+BDYENQRCBCAAMQRLBEIETAQgAD4EQgRABDgERgQwBEIENQQ7BEwEPQQ+BDkELgABRSMEOgQwBDYEOARCBDUEIAA0BDsEOAQ9BEMEIAA9BDAEOgQ7BD4EPQQ9"+
        "BD4EMwQ+BCAAMgRABDUENwQwBD0EOARPBC4AAUsXBDAENAQwBDkEQgQ1BCAAQwQzBD4EOwQgADIEQAQ1BDcEMAQ9BDgETwQgAD4EQgQgADAALAAxALAAIAA0BD4EIAA0"+
        "ADUAsAAuAAEjHwRDBEEEQgQwBE8EIAAzBDUEPgQ8BDUEQgRABDgETwQuAAFFGgQ+BD0EQgRDBEAEIAA9BDUEIAA3BDAEPAQ6BD0EQwRCBCAAOAQ7BDgEIABBBDsEOARI"+
        "BDoEPgQ8BCAAPAQwBDsELgABKx0ENQQ6BD4EQARABDUEOgRCBD0EMARPBCAANARDBDMEMAQgAFgAWQAuAAEvFARDBDMEMAQgAFgAWQAgAD8EQAQ1BDIESwRIBDAENQRC"+
        "BCAAMQA4ADAAsAAuAAGAgyEENQRCBDoEMAQgAD4EMQRABDAEMQQ+BEIEOgQ4BCAAQQQ7BDgESAQ6BD4EPAQgADIENQQ7BDgEOgQwBC4AIAAfBEAEPgQyBDUEQARMBEIE"+
        "NQQgAEgEMAQzBCAAWABZACAAOAQgAEAEMAQ3BDwENQRABEsEIAAzBEAEMAQ9BDgELgABgI0jBDcEOgQ4BDkEIAA/BDUEQAQ1BEUEPgQ0BCAAMgQ9BDUEIAA0BD4EQQRC"+
        "BEMEPwQ9BD4EOQQgAD4EMQQ7BDAEQQRCBDgELgAgABIESwQxBDUEQAQ4BEIENQQgAEQEQAQ1BDcEQwQgADwENQQ9BEwESAQ1BDMEPgQgADQEOAQwBDwENQRCBEAEMAQu"+
        "AAGA6R4EQQRCBEAEPgQyBD4EOgQgADgEOwQ4BCAAQwQ3BDoEMARPBCAAPwQ1BEAENQQ8BEsERwQ6BDAEIABABDAENwQ0BDUEOwRPBDUEQgQgADoEMARABDwEMAQ9BCAA"+
        "PQQwBCAAPQQ1BDQEPgRBBEIEQwQ/BD0ESwQ1BCAANAQ7BE8EIAA+BDQEPQQ+BDkEIABCBD4ERwQ6BDgEIAAyBEAENQQ3BDAEPQQ4BE8EIAA3BD4EPQRLBC4AIAAjBDwE"+
        "NQQ9BEwESAQ4BEIENQQgADQEOAQwBDwENQRCBEAEIABEBEAENQQ3BEsELgABRx0ENQRCBCAANAQ+BD8EQwRBBEIEOAQ8BD4EMwQ+BCAAPwRDBEIEOAQgADwENQQ2BDQE"+
        "QwQgADIEOARCBDoEMAQ8BDgELgABNSAEMAQ3BEAESwQyBCAAQAQwBEEERwRRBEIEPQQ+BDMEPgQgADoEPgQ9BEIEQwRABDAELgABRR0ENQQ+BDQEPQQ+BDcEPQQwBEcE"+
        "PQQ+BDUEIAA/BDUEQAQ1BEEENQRHBDUEPQQ4BDUEIAA6BD4EPQRCBEMEQAQwBC4AAYDLEgRLBDEEQAQwBD0EPQRLBDkEIABCBDgEPwQgAD0ENQQgAEEEPgQyBD8EMAQ0"+
        "BDAENQRCBCAAQQQgADoEPgQ9BEIEQwRABD4EPAQuACAAEgRLBDEENQRABDgEQgQ1BCAAqwBTAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0ACAAtwAgABAEMgRCBD4EuwAg"+
        "ADgEOwQ4BCAAqwAfBD4EIAA6BD4EPQRCBEMEQARDBCAAQQQgAD4EQQRCBEAEPgQyBDoEMAQ8BDgEuwAuAAFTJARABDUENwQwBCAAQQQgAD8EQAQ4BD8EQwRBBDoEPgQ8"+
        "BCAAPQQ1BCAAPwQ+BDwENQRJBDAENQRCBEEETwQgADIEIAA6BDAEQAQ8BDAEPQQuAAGAlSIEPgRHBDoEMAQgADIEQAQ1BDcEMAQ9BDgETwQgAD8EPgQ/BDAEOwQwBCAA"+
        "PQQwBCAAPgRBBEIEQAQ+BDIEPgQ6BCwAIAA3BDAEIAAzBEAEMAQ9BDgERgRDBCAAOAQ7BDgEIABBBDsEOARIBDoEPgQ8BCAAMQQ7BDgENwQ6BD4EIAA6BCAAQQRCBDUE"+
        "PQQ6BDUELgABgKUSBDgEPQRCBD4EMgQwBE8EIAA7BDgEPQQ4BE8EIAA3BDAENAQ1BDIEMAQ1BEIEIAAzBEAEMAQ9BDgERgRDBC4AIAAjBDwENQQ9BEwESAQ4BEIENQQg"+
        "AEAEMAQ0BDgEQwRBBCAAMgQ4BD0EQgQwBCAAOAQ7BDgEIAAyBEsEMQQ1BEAEOARCBDUEIAA0BEAEQwQzBEMETgQgAEIEPgRHBDoEQwQuAAGAqx0EMAQ6BDsEPgQ9BD0E"+
        "PgQ1BCAAMgRABDUENwQwBD0EOAQ1BCAAPwQ1BEAENQRBBDUEOgQwBDUEQgQgAEEEQgQ1BD0EOgRDBCAAOAQ7BDgEIAA+BEEEQgRABD4EMgQ+BDoELgAgABgENwQ8BDUE"+
        "PQQ4BEIENQQgADQEOwQ4BD0EQwQsACAAQwQzBD4EOwQgAFgAWQAgADgEOwQ4BCAAQgQ+BEcEOgRDBC4AAUEdBDUEIABDBDQEMAQ7BD4EQQRMBCAAPwQ+BEEEQgRABD4E"+
        "OARCBEwEIABCBEAEMAQ1BDoEQgQ+BEAEOAROBC4AAV8RBD4EOwQ1BDUEIAAzADAAMAAgADAAMAAwACAANAQyBDgENgQ1BD0EOAQ5BC4AIAAjBDIENQQ7BDgERwRMBEIE"+
        "NQQgAEgEMAQzBCAAWABZACAAOAQ7BDgEIABaAC4AAT8dBDUEQgQgAD0EMARABEMENgQ9BD4EMwQ+BCAAMgQ4BEIEOgQwBCAANAQ7BE8EIABJAG4AdwBhAHIAZAAuAAF/"+
        "HQQ1BCAAQwQ0BDAEOwQ+BEEETAQgADcEMAQ8BDoEPQRDBEIETAQgAD0EMARABEMENgQ9BEsEOQQgAD8EQAQ+BEUEPgQ0BC4AIAAfBEAEPgQyBDUEQARMBEIENQQgADoE"+
        "PgQ9BEIEQwRABCAAOAQgAEgEMAQzBCAAWABZAC4AAW0UBDsETwQgAEkAbgB3AGEAcgBkACAAMgRLBDEENQRABDgEQgQ1BCAAUgBhAG0AcAAgAG8AbgAgAFMAaABhAHAA"+
        "ZQAsACAAUABsAHUAbgBnAGUAIAA4BDsEOAQgAEgAZQBsAGkAYwBhAGwALgABgNkSBDgEPQRCBCAAPQQ1BCAAPwQ+BDwENQRJBDAENQRCBEEETwQgAEMEIAAyBD0ENQRI"+
        "BD0ENQQzBD4EIAA/BEAEPgRFBD4ENAQwBC4AIAAjBDwENQQ9BEwESAQ4BEIENQQgAEgAZQBsAGkAYwBhAGwAIABEAGkAYQBtAGUAdABlAHIALAAgAEEEPAQ1BD0EOARC"+
        "BDUEIABCBD4ERwQ6BEMEIAA4BDsEOAQgADIESwQxBDUEQAQ4BEIENQQgAFIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUALgABgK0SBDgEPQRCBCAANwQwBDQENQQyBDAE"+
        "NQRCBCAAQQRCBDUEPQQ6BEMEIAA4BDsEOAQgAD4EQQRCBEAEPgQyBD4EOgQuACAAIwQ8BDUEPQRMBEgEOARCBDUEIAA0BDgEMAQ8BDUEQgRABCAAOAQ7BDgEIAA4BDcE"+
        "PAQ1BD0EOARCBDUEIABSAGUAZwBpAG8AbgAgAFMAdABhAHIAdAAgAFAAbwBpAG4AdABzAC4AAYC9HQQ1BCAAQwQ0BDAEOwQ+BEEETAQgAD8EQAQ+BDIENQRBBEIEOAQg"+
        "ADoEMARBBDAEQgQ1BDsETAQ9BEMETgQgADQEQwQzBEMEIAA6BCAAPQQwBEcEMAQ7BEMEIABBBD8EOARABDAEOwQ4BC4AIAAYBDcEPAQ1BD0EOARCBDUEIABCBD4ERwQ6"+
        "BEMEIAAyBEUEPgQ0BDAEIAA4BDsEOAQgADQEOAQwBDwENQRCBEAEIAAyBDgEPQRCBDAELgABPx0ENQQ0BD4EQQRCBDAEQgQ+BEcEPQRLBDkEIAA3BDAENwQ+BEAEIABY"+
        "AFkAIAAyBCAAQgQ+BEcEOgQ1BCAAAUEuACAAHwRABD4EMgQ1BEAETARCBDUEIABSACwAIAA/BEAEOAQ/BEMEQQQ6BCAAOAQgADoEPgQ9BEIEQwRABC4AAUEhBDsEOARI"+
        "BDoEPgQ8BCAAPAQ9BD4EMwQ+BCAASAQwBDMEPgQyBCAANAQ7BE8EIABBBD8EOARABDAEOwQ4BC4AASshBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAMgQ4BEIEOgQ+"+
        "BDIELgABayQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDkEIABSACAAQQQ7BDgESAQ6BD4EPAQgADwEMAQ7BCAANAQ7BE8EIAA0BDAEPQQ9BD4EMwQ+BCAAQwQzBDsEMAQg"+
        "ADoEMARABDwEMAQ9BDAELgABEx0EMAQgADIEOARCBDoENQQgAAFTIABEBDgEOgRBBDgEQAQ+BDIEMAQ9BD0ESwQ5BCAAUgAgAD0ENQQgAD8EPgQ8BDUESQQwBDUEQgRB"+
        "BE8ELgAgABwEMAQ6BEEEOAQ8BEMEPAQgAAE9IAA8BDwELgAgABgEQQQ/BD4EOwRMBDcEQwQ5BEIENQQgADAENAQwBD8EQgQ4BDIEPQRLBDkEIABSAC4AAYCHIwQzBD4E"+
        "OwQgADoEPgQ9BEIEQwRABDAEIAA9BDUEIAAyBDwENQRJBDAENQRCBCAARAQ4BDoEQQQ4BEAEPgQyBDAEPQQ9BEsEOQQgAFIALgAgABIESwQxBDUEQAQ4BEIENQQgADAE"+
        "NAQwBD8EQgQ4BDIEPQRLBDkEIABABDUENgQ4BDwELgABVyQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDkEIABSACAAPQQwBEAEQwRIBDAENQRCBCAANwQwBDcEPgRABCAA"+
        "NAQ+BCAAPgRBBEIEQAQ+BDIEOgQwBC4AAVcdBDUEIAA+BEEEQgQwBDsEPgRBBEwEIAA8BDUEQQRCBDAEIAA0BDsETwQgAD8EQAQ+BEUEPgQ0BDAEIABGBDUEPQRCBEAE"+
        "MAQgAEQEQAQ1BDcESwQuAAGAgyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAAyBDgEQgQ6BD4EMgQuACAAIwQyBDUEOwQ4BEcETARCBDUEIABIBDAEMwQgADgEOwQ4"+
        "BCAAMgRLBDEENQRABDgEQgQ1BCAAPAQ1BD0ETARIBEMETgQgAD4EMQQ7BDAEQQRCBEwELgABPR0ENQQgAD0EMAQ5BDQENQQ9BD4EIAA0BD4EQQRCBEMEPwQ9BEsERQQg"+
        "ADoEPgQ9BEIEQwRABD4EMgQuAAFJHQQ1BCAAPQQwBDkENAQ1BD0EIAAyBD0ENQRIBD0EOAQ5BCAAOgQ+BD0EQgRDBEAEIAA0BDsETwQgAEkAbgB3AGEAcgBkAC4AAWke"+
        "BDEEPQQwBEAEQwQ2BDUEPQQ+BCAAQQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgAD4EQQRCBDAEQgQ6BD4EMgQuACAAIwQ8BDUEPQRMBEgEOARCBDUEIABIBDAEMwQg"+
        "AFgAWQAuAAFBEgRLBDEENQRABDgEQgQ1BCAAMwRABEMEPwQ/BEMEIAAzBDUEPgQ8BDUEQgRABDgEOAQgAEEEIABNAEMAUwAuAAEvIwRBBEIEMAQ9BD4EMgRDBCAAQgRA"+
        "BDUEMQRDBDUEQgRBBE8EIABNAEMAUwAuAAErHQQ1BDoEPgRABEAENQQ6BEIEPQRLBDUEIAA+BEEEOAQgAE0AQwBTAC4AATFQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBp"+
        "AGUAcwAsACAAOgQ+BD0EQgRDBEAEIAABBS4AIAAAOx0ENQQ4BDcEMgQ1BEEEQgQ9BEsEOQQgAEIEOAQ/BCAAPwQ7BD4EQQQ6BD4EQQRCBDgEIABOAFgAIAABAy4AAICT"+
        "HQQ1BDoEPgRABEAENQQ6BEIEPQQwBE8EIAA/BDsEPgRBBDoEPgRBBEIETAQuACAAIwQ6BDAENgQ4BEIENQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCwAIAA/BDAEQAQwBDsE"+
        "OwQ1BDsETAQ9BEMETgQgAFgAWQAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgABgNcfBDsEPgRBBDoEPgRBBEIETAQgAD0EMAQ6BDsEPgQ9BDUEPQQwBCAAPgRC"+
        "BD0EPgRBBDgEQgQ1BDsETAQ9BD4EIABYAFkAIAAyBEsEMQRABDAEPQQ9BD4EOQQgAE0AQwBTAC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAFMAcABlAGMAaQBmAHkAIABQ"+
        "AGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADgEIABNAEMAUwAuACAAHQQ+BEAEPAQwBDsETAQgADIEIABNAEMAUwAgACgAAQVHADcAAAUsACAAAAUpAC4AAEcX"+
        "BDAENAQwBDkEQgQ1BCAARgBsAG8AbwByACAAMgQgAD4EOgQ9BDUEIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUAC4AAXMfBDsEPgRBBDoEPgRBBEIETAQgAEYAbABv"+
        "AG8AcgAgADQEPgQ7BDYEPQQwBCAAMQRLBEIETAQgAD8EMARABDAEOwQ7BDUEOwRMBD0EMAQgAFgAWQAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgABLx8EQAQ+"+
        "BDIENQRABEwEQgQ1BCAAMgRLBEEEPgRCBEMEIABGAGwAbwBvAHIALgABgiUSBCAAUwBwAGUAYwBpAGYAeQAgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACAA"+
        "MgRLBDEENQRABDgEQgQ1BCAAMgQ1BEAERQQ9BDgENQQgADoEQAQ+BDwEOgQ4BCAAOgQwBEAEPAQwBD0EMAQgADgEIAA+BEEEQgRABD4EMgQ6BD4EMgQgADgEOwQ4BCAA"+
        "MwRABDAEPQRMBCAANAQ9BDAEIABBBCAAPwQ7BD4EQQQ6BD4EQQRCBEwETgQgADMEQAQwBD0EOARGBCAAPQQwBCAAMgRLBEEEPgRCBDUEIAAyBDUEQARFBDAELgAgABQE"+
        "OwRPBCAAMgQ9BDUESAQ9BDUEOQQgADoEQAQ+BDwEOgQ4BCAAPAQ+BDYEPQQ+BCAAPgRBBEIEMAQyBDgEQgRMBCAAVABvAG8AbAAgAFMAaQBkAGUAIAA9ACAASQBuAHMA"+
        "aQBkAGUALgAgABIEPQRDBEIEQAQ1BD0EPQQ4BDUEIAA6BD4EPQRCBEMEQARLBCAAOARBBDoEOwROBEcEMAROBEIEQQRPBC4AIAAeBEEEQgQwBDIETARCBDUEIABCAGwA"+
        "YQBuAGsAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAPwRDBEEEQgRLBDwEOAQuACAAFAQ9BD4EIABDBDoEMAQ2BDgEQgQ1BCAARwQ1BEAENQQ3BCAAUwBwAGUAYwBpAGYA"+
        "eQAgAEYAbABvAG8AcgAuAAEpEgRLBEAEPgQ2BDQENQQ9BD0EMARPBCAAMwRABDAEPQQ4BEYEMAQuAAGAsx0EQwQ2BDUEPQQgAD4ENAQ4BD0EIAA9BDAEQARDBDYEPQRL"+
        "BDkEIAA6BD4EPQRCBEMEQAQuACAAHgRBBEIEQAQ+BDIEOgQ4BCAANAQ+BDsENgQ9BEsEIAA7BDUENgQwBEIETAQgADIEPQRDBEIEQAQ4BCAAOAQgAD0ENQQgAEEEPgQ0"+
        "BDUEQAQ2BDAEQgRMBCAANARABEMEMwQ4BEUEIAA6BD4EPQRCBEMEQAQ+BDIELgABWyEEOwQ4BEgEOgQ+BDwEIABBBDsEPgQ2BD0ESwQ1BCAAMwRABDAEPQQ4BEYESwQu"+
        "ACAAIwQ/BEAEPgRBBEIEOARCBDUEIAAzBDUEPgQ8BDUEQgRABDgETgQuAAFBHQQwBDsEPgQ2BDUEPQQ4BDUEIABABFEEMQQ1BEAEIABQAGEAcgB0ACAAQgBvAHUAbgBk"+
        "AGEAcgBpAGUAcwAuAAFFEwRABDAEPQQ4BEYESwQgADoEMARBBDAETgRCBEEETwQgADgEOwQ4BCAAPwQ1BEAENQRBBDUEOgQwBE4EQgRBBE8ELgABfRQEOwRPBCAAPgQ/"+
        "BDUEQAQwBEYEOAQ4BCAAVgAxAC4AMAAzACAAPwRABD4EMgQ1BEAETARCBDUEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADMEQARDBD8EPwRLBCAAMwQ1"+
        "BD4EPAQ1BEIEQAQ4BDgELgABQR0ENQQ/BD4EOwQ9BEsENQQgADQEMAQ9BD0ESwQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABgQESBCAATQBhAGkA"+
        "bgAgAJIhIABDAHUAdAAgAFAAYQB0AHQAZQByAG4AIAAyBEsEMQQ1BEAEOARCBDUEIABGAG8AbABsAG8AdwAgAFAAYQByAHQAIAA4BDsEOAQgAEYAbwBsAGwAbwB3ACAA"+
        "UABlAHIAaQBwAGgAZQByAHkALgAgACQEPgRABDwEQwQgAEEEPwQ4BEAEMAQ7BDgEIAA8BD4ENARDBDsETAQgAD4EPwRABDUENAQ1BDsETwQ1BEIEIAA/BD4EIAAzBEAE"+
        "MAQ9BDgERgQwBDwELgAgABoEPgQ0BCAAQwB1AHQAIABQAGEAdAB0AGUAcgBuACAATgBYACAAAUMeBEIEOgRABEsEQgQwBE8EIAAzBEAEMAQ9BDgERgQwBCAAUABhAHIA"+
        "dAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABgOEUBDsETwQgAE0ASQBMAEwAXwBVAFMARQBSACAAVgAxAC4AMAAzACAAOARBBD8EPgQ7BEwENwRDBDkEQgQ1BCAAMAQy"+
        "BEIEPgQ8BDAEQgQ4BEcENQRBBDoEQwROBCAAPwQ7BD4EQQQ6BD4EQQRCBEwEIAAzBEAEMAQ9BDgERgQuACAAEgQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQAIAA8"+
        "BD4ENgQ9BD4EIAA3BDAENAQwBEIETAQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCAAMgRABEMERwQ9BEMETgQuAAE9HwRDBEEEQgQwBE8EIABBBEIEQAQ+BDoEMAQgAFAAYQBy"+
        "AHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AAV0dBDUEIAA9BDAEOQQ0BDUEPQQwBCAAOARBBEUEPgQ0BD0EMARPBCAAMwQ1BD4EPAQ1BEIEQAQ4BE8EIABQAGEAcgB0"+
        "ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAF9GARBBD8EPgQ7BEwENwRDBDkEQgQ1BCAARgQ1BD8EPgRHBDoEOAQgAD8EPgQ7BD0ESwRFBCAAQARRBDEENQRABCAAOAQ7"+
        "BDgEIAA6BEAEOAQyBEsERQQgADIEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAFbHwRABD4EMgQ1BEAETARCBDUEIAA6BD4EPgRABDQEOAQ9BDAEQgRL"+
        "BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALAAgADoEPgQ9BEIEQwRABCAAAXUuACAAEgRLBDEENQRABDgEQgQ1BCAAPwQ7BD4EQQQ6BEMETgQgAEYENQQ/"+
        "BD4ERwQ6BEMELAAgAD8EMARABDAEOwQ7BDUEOwRMBD0EQwROBCAAWABZACAAMgRLBDEEQAQwBD0EPQQ+BDkEIABNAEMAUwAuAAGApS0EOwQ1BDwENQQ9BEIESwQgAFAA"+
        "YQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAPQQwBEUEPgQ0BE8EQgRBBE8EIAA9BDAEIABABDAENwQ9BEsERQQgADIESwRBBD4EQgQwBEUELgAgAB8EQAQ+BDIE"+
        "NQRABEwEQgQ1BCAAPwQ7BD4EQQQ6BD4EQQRCBEwEIAA6BD4EPQRCBEMEQAQwBCAAAS0SBEsEQAQ+BDYENAQ1BD0EPQQ+BDUEIABABDUEMQRABD4EIAA0BD0EMAQuAAE9"+
        "HQQ1BD4ENAQ9BD4ENwQ9BDAERwQ9BEsEOQQgAEEEQgRLBDoEIAAzBEAEMAQ9BDgERgQgADQEPQQwBC4AAYCJIAQwBDcEQARLBDIEIABQAGEAcgB0ACAAQgBvAHUAbgBk"+
        "AGEAcgBpAGUAcwAuACAAHwRABD4EMgQ1BEAETARCBDUELAAgAEcEQgQ+BCAAMgRLBDEEQAQwBD0ESwQgAEYENQQ7BEsENQQgAEAEUQQxBEAEMAQgADgEIAA6BEAEOAQy"+
        "BEsENQQuAAGAiRoEMAQ2BDQEMARPBCAAQQRCBEAEPgQ6BDAEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADQEPgQ7BDYEPQQwBCAANwQwBDQEMAQyBDAE"+
        "QgRMBCAAPgQ0BDgEPQQgADcEMAQ8BDoEPQRDBEIESwQ5BCAAOgQ+BD0EQgRDBEAELgABXSAAFCAgADcEMAQ0BDAEOQRCBDUEIAA3BD0EMARHBDUEPQQ4BDUEIAAyBCAA"+
        "PAQ8BCAAOAQ7BDgEIAAlACAANAQ4BDAEPAQ1BEIEQAQwBCAARARABDUENwRLBC4AASNGAGUAZQBkAHMAIAAmACAAUwBwAGUAZQBkAHMAIACSISAAASMuACAAEgRLBDEE"+
        "NQRABDgEQgQ1BCAAPAQ8BC8APAQ4BD0EAQEAFSAAOAQ7BDgEIAAlACAAQwB1AHQAAScuACAAHwRABD4EMgQ1BEAETARCBDUEIAA/BD4ENAQwBEcEQwQuAAGAqx8EQAQ+"+
        "BDIENQRABEwEQgQ1BCAARgBlAGUAZABzACAAJgAgAFMAcABlAGUAZABzAC4AIAAdBEMENgQ9BEsEIAAwBDoEQgQ4BDIEPQRLBDUEIAA+BDEEPgRABD4EQgRLBCAAMgQg"+
        "AFIAUABNACAAOAQgADIEQAQwBEkENQQ9BDgENQQgAD8EPgQgAEcEMARBBD4EMgQ+BDkEIABBBEIEQAQ1BDsEOgQ1BC4AAWEfBEAEPgQyBDUEQARMBEIENQQgADwEMAQ6"+
        "BEEEOAQ8BDAEOwRMBD0ESwQ1BCAAPgQxBD4EQAQ+BEIESwQgADIEIABGAGUAZQBkAHMAIAAmACAAUwBwAGUAZQBkAHMALgABeR4EQgQ6BDsETgRHBDgEQgQ1BCAAPgQ/"+
        "BEIEOAQ8BDgENwQwBEYEOAROBCAAPwQ+BDQEMARHBDgEIAA/BEAEOAQgAEcAZQBuAGUAcgBhAHQAZQAgADQEOwRPBCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAu"+
        "AAEHQwB1AHQAAA1FAG4AZwBhAGcAZQAAEUEAcABwAHIAbwBhAGMAaAAAD1IAZQB0AHIAYQBjAHQAAH8UBDsETwQgAEMAbABlAGEAcgBhAG4AYwBlACAAQwQ6BDAENgQ4"+
        "BEIENQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCwAIAA/BDAEQAQwBDsEOwQ1BDsETAQ9BEMETgQgAFgAWQAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgABgIMUBDsE"+
        "TwQgAEMAbABlAGEAcgBhAG4AYwBlACAAMgRLBDEENQRABDgEQgQ1BCAAQQB1AHQAbwBtAGEAdABpAGMAIAA4BDsEOAQgAFAAbABhAG4AZQAgADIEIAA+BD8ENQRABDAE"+
        "RgQ4BDgEIAA7BDgEMQQ+BCAAMgQgAE0AQwBTAC4AAYCRHwQ7BD4EQQQ6BD4EQQRCBEwEIABDAGwAZQBhAHIAYQBuAGMAZQAgADQEPgQ7BDYEPQQwBCAAMQRLBEIETAQg"+
        "ADIESwRIBDUEIAAzBEAEMAQ9BDgERgQgADgEIAAzBDAEMQQwBEAEOARCBD4EMgQgADQENQRCBDAEOwQ4BC4AIABaACAAMgQgAE0AQwBTACAAAQ0wAC4AIwAjACMAIwAA"+
        "DywAIAAyBDUEQARFBCAAAWseBEIEOgQ7BE4ERwQ4BEIENQQgAEMAdQB0AGMAbwBtAC4AIAAhBD8EOARABDAEOwRMBCAAQwQ2BDUEIABDBEcEOARCBEsEMgQwBDUEQgQg"+
        "AEAEMAQ0BDgEQwRBBCAARARABDUENwRLBC4AAYChIwQxBDUEQAQ4BEIENQQgAFAAcgBlAGQAcgBpAGwAbAAgAFAAbwBpAG4AdABzAC4AIAAUBDsETwQgADwENQRBBEIE"+
        "MAQgADIERQQ+BDQEMAQgADcEMAQ0BDAEOQRCBDUEIAA+BDQEPQRDBCAAQgQ+BEcEOgRDBCAAUgBlAGcAaQBvAG4AIABTAHQAYQByAHQAIABQAG8AaQBuAHQAcwAuAAGA"+
        "0xIEIABOAG8AbgAgAEMAdQB0AHQAaQBuAGcAIABNAG8AdgBlAHMAIAA+BEEEQgQwBDIETARCBDUEIAA+BDQEOAQ9BCAAQgQ4BD8EIAAyBEUEPgQ0BDAEIAA0BDsETwQg"+
        "ADIEQQQ1BEUEIABDBEAEPgQyBD0ENQQ5BC4AIAAUBDsETwQgAD8ENQRABDIEPgQzBD4EIAAyBEUEPgQ0BDAEIAAyBEsEMQQ1BEAEOARCBDUEIABTAGEAbQBlACAAYQBz"+
        "ACAARABlAGYAYQB1AGwAdAAuAAGAq04AbwBuACAAQwB1AHQAdABpAG4AZwAgAE0AbwB2AGUAcwAgAJIhIABFAG4AZwBhAGcAZQAgAJIhIABDAGwAbwBzAGUAZAAgAEEA"+
        "cgBlAGEALgAgABIESwQxBDUEQAQ4BEIENQQgAEgAZQBsAGkAYwBhAGwALAAgAFIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUAIAA4BDsEOAQgAFAAbAB1AG4AZwBlAC4A"+
        "AYCxTgBvAG4AIABDAHUAdAB0AGkAbgBnACAATQBvAHYAZQBzACAAkiEgAEUAbgBnAGEAZwBlAC4AIAAXBDAENAQwBDkEQgQ1BCAAMgRLBEEEPgRCBEMEIAAyBEUEPgQ0"+
        "BDAEIAA+BEIEIAA/BEAENQQ0BEsENARDBEkENQQzBD4EIABDBEAEPgQyBD0ETwQgACgAUAByAGUAdgBpAG8AdQBzACAATABlAHYAZQBsACkALgABG0UAbgBnAGEAZwBl"+
        "ACAASABlAGkAZwBoAHQAAFcfBEAEPgQyBDUEQARMBEIENQQgADIESwRBBD4EQgRDBCAAMgRFBD4ENAQwBCAAMgQgAE4AbwBuACAAQwB1AHQAdABpAG4AZwAgAE0AbwB2"+
        "AGUAcwAuAAGAqR4EQQRCBDAEMgRMBEIENQQgAD4ENAQ9BEMEIABCBD4ERwQ6BEMEIABSAGUAZwBpAG8AbgAgAFMAdABhAHIAdAAgAFAAbwBpAG4AdABzACAAOAQ7BDgE"+
        "IABDBDQEMAQ7BDgEQgQ1BCAAQgQ+BEcEOgQ4BCAANAQ7BE8EIAAwBDIEQgQ+BDwEMARCBDgERwQ1BEEEOgQ+BDMEPgQgADIERQQ+BDQEMAQuAAE9HwRABD4EMgQ1BEAE"+
        "TARCBDUEIABSAGUAZwBpAG8AbgAgAFMAdABhAHIAdAAgAFAAbwBpAG4AdABzAC4AAVkdBDUEOgQ+BEAEQAQ1BDoEQgQ9BEsENQQgADoEPgQ+BEAENAQ4BD0EMARCBEsE"+
        "IABSAGUAZwBpAG8AbgAgAFMAdABhAHIAdAAgAFAAbwBpAG4AdABzAC4AAYEvEgQ1BEAERQQgADoEMARABDwEMAQ9BDAEIAA3BDAENAQwBFEEQgQgAD8EOwQ+BEEEOgQ+"+
        "BEEEQgRMBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgAgABIESwQxBDUEQAQ4BEIENQQgADIENQRABEUEPQQ4BDUEIAA6BEAEPgQ8BDoEOAQgADgEOwQ4"+
        "BCAANwQwBDQEMAQ5BEIENQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCAAPQQwBCAAMgQ1BEAERQRDBCAANwQwBDMEPgRCBD4EMgQ6BDgELgAgABIEIABTAHAAZQBjAGkAZgB5"+
        "ACAARgBsAG8AbwByACAAQwQ6BDAENgQ4BEIENQQgADQEPQQ+BC4AIABaACAAMwRABDAEPQQ4BEYEIAABESwAIABaACAANAQ9BDAEIAABFSwAIAA/BEAEOAQ/BEMEQQQ6"+
        "BCAAAYDVKAQwBDMEIABaACAAPQQ1BCAAPAQ+BDYENQRCBCAAMQRLBEIETAQgAD4EQgRABDgERgQwBEIENQQ7BEwEPQRLBDwELgAgABQEOwRPBCAAPgQ0BD0EPgQzBD4E"+
        "IABBBDsEPgRPBCAAQwQgADQEPQQwBCAANwQwBDQEMAQ5BEIENQQgAEMAbwBtAG0AbwBuACAARABlAHAAdABoACAAPQAgADAAIAA4BDsEOAQgADIESwQxBDUEQAQ4BEIE"+
        "NQQgAEYAbABvAG8AcgAgAE8AbgBsAHkALgABgQkSBCAAQwB1AHQAIABEAGUAcAB0AGgAIAA+BEEEQgQwBDIETARCBDUEIABCBD4EOwRMBDoEPgQgAEMAbwBtAG0AbwBu"+
        "ACAARABlAHAAdABoAC4AIAAcBDgEPQQ4BDwEMAQ7BEwEPQRLBDkEIABIBDAEMwQsACAAPgRCBDQENQQ7BEwEPQRLBDUEIAA+BEIEQQRCBEMEPwRLBCAAQQQyBDUEQARF"+
        "BEMEIAA4BCAAQQQ9BDgENwRDBCAAOAQgAD8EQAQ4BEAEMARJBDUEPQQ4BDUEIAA/BEAEOAQ/BEMEQQQ6BDAEIAA9BDUEIAA/BD4ENAQ0BDUEQAQ2BDgEMgQwBE4EQgRB"+
        "BE8ELgABgMESBCAAQwB1AHQAIABEAGUAcAB0AGgAIAAyBEsEMQQ1BEAEOARCBDUEIABDAG8AbgBzAHQAYQBuAHQALgAgABQEOwRPBCAAPgQ0BD0EPgQzBD4EIABBBDsE"+
        "PgRPBCAANwQwBDQEMAQ5BEIENQQgAEMAbwBtAG0AbwBuACAARABlAHAAdABoACAAPQAgADAAIAA4BDsEOAQgADIESwQxBDUEQAQ4BEIENQQgAEYAbABvAG8AcgAgAE8A"+
        "bgBsAHkALgABgREUBDsETwQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQAIAA3BDAENAQwBDIEMAQ5BEIENQQgADoEMARABDwEMAQ9BCAAOAQgAD4EQQRCBEAEPgQy"+
        "BDoEOAQgADIEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuACAAHgRCBDQENQQ7BEwEPQRLBDUEIABCAGwAYQBuAGsALAAgAEMAaABlAGMAawAgADgEIABU"+
        "AHIAaQBtACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgAD0ENQQgAD8EPgQ0BDQENQRABDYEOAQyBDAETgRCBEEETwQuACAAHgQxBD0EMARABEMENgQ1BD0EPgQgAAEhUQBN"+
        "AF8AUwBQAEkAUgBBAEwAXwBQAEwAQQBOAEEAUgAAXR4EQgRBBEMEQgRBBEIEMgRDBDUEQgQgAFAAbwBzAHQAVABvAG8AbABQAGEAdABoAEUAeABpAHQAIABRAE0AXwBT"+
        "AFAASQBSAEEATABfAFAATABBAE4AQQBSAC4AAYCbFAQ7BE8EIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUACAAPQRDBDYEPQQwBCAARAQ4BDoEQQQ4BEAEPgQyBDAE"+
        "PQQ9BDAETwQgAD4EQQRMBCAAOAQ9BEEEQgRABEMEPAQ1BD0EQgQwBCAAMgQ0BD4EOwRMBCAAKwBaACAAMgRLBDEEQAQwBD0EPQQ+BDkEIABNAEMAUwAuAAGBAR4EQgQ6"+
        "BDsETgRHBDgEQgQ1BCAANAQ+BD8EPgQ7BD0EOARCBDUEOwRMBD0ESwQ1BCAAPwRABD4ERQQ+BDQESwQsACAAPgQxBEAEMAQxBD4EQgQ6BEMEIABCBD4EOwRMBDoEPgQg"+
        "AEEEQgQ1BD0EPgQ6BCwAIAAyAEQAIABJAFAAVwAgADgEIABBBDwENQRJBDUEPQQ4BDUEIAA0BD0EMAQuACAAIQQ8BDUESQQ1BD0EOAQ1BCAANAQ9BDAEIAA3BDAENAQw"+
        "BFEEQgRBBE8EIABHBDUEQAQ1BDcEIABGAGkAbgBhAGwAIABGAGwAbwBvAHIAIABTAHQAbwBjAGsALgABZRQEOwRPBCAAQwB1AHQAIABEAGkAcgBlAGMAdABpAG8AbgAg"+
        "ADIESwQxBDUEQAQ4BEIENQQgAEMAbABpAG0AYgAgADgEOwQ4BCAAQwBvAG4AdgBlAG4AdABpAG8AbgBhAGwALgABgN0SBEsEMQQ1BEAEOARCBDUEIABDAHUAdAAgAFAA"+
        "YQB0AHQAZQByAG4AIACSISAARgBvAGwAbABvAHcAIABQAGUAcgBpAHAAaABlAHIAeQAgADgEIABQAGEAdAB0AGUAcgBuACAARABpAHIAZQBjAHQAaQBvAG4AIACSISAA"+
        "TwB1AHQAdwBhAHIAZAAgADgEOwQ4BCAASQBuAHcAYQByAGQALgAgAEEAdQB0AG8AbQBhAHQAaQBjACAAPQQ1BCAAPwQ+BDQENAQ1BEAENgQ4BDIEMAQ1BEIEQQRPBC4A"+
        "ARFTAHQAZQBwAG8AdgBlAHIAAF8UBDsETwQgAFMAdABlAHAAbwB2AGUAcgAgADIESwQxBDUEQAQ4BEIENQQgAEMAbwBuAHMAdABhAG4AdAAgADgEOwQ4BCAAJQAgAFQA"+
        "bwBvAGwAIABGAGwAYQB0AC4AAR1DAG8AcgBuAGUAcgAgAEMAbwBuAHQAcgBvAGwAAE0dBEMENgQ9BDAEIAA6BD4EPQRGBDUEMgQwBE8EIABEBEAENQQ3BDAEIABBBCAA"+
        "PwQ7BD4EQQQ6BDgEPAQgAEIEPgRABEYEPgQ8BC4AAVsiBEAENQQxBEMENQRCBEEETwQgAD8EQAQwBDIEPgRABDUENgRDBEkEMARPBCAARARABDUENwQwBCAAQQQgADIE"+
        "QAQwBEkENQQ9BDgENQQ8BCAAQwBMAFcALgABgLkfBEAEPgQyBDUEQARMBEIENQQgAEQALgAgABIEIABNBEIEPgQ5BCAAMgQ1BEAEQQQ4BDgEIAA9BEMENgQ9BDAEIABG"+
        "BDgEOwQ4BD0ENARABDgERwQ1BEEEOgQwBE8EIABEBEAENQQ3BDAEIABBBCAAPwQ7BD4EQQQ6BDgEPAQgAEIEPgRABEYEPgQ8BCAAMQQ1BDcEIABDBDMEOwQ+BDIEPgQz"+
        "BD4EIABABDAENAQ4BEMEQQQwBC4AAWEUBDsEOAQ9BDAEIABABDUENgRDBEkENQQ5BCAARwQwBEEEQgQ4BCAAPAQ1BD0ETARIBDUEIAAzBDsEQwQxBDgEPQRLBCAARARA"+
        "BDUENwQ1BEAEPgQyBDAEPQQ4BE8ELgABYyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAA0BDIEOAQ2BDUEPQQ4BDkELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAASAQw"+
        "BDMEIAA4BCAAMgRABDUENwQwBD0EOAQ1BC4AAU8hBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAPgRCBEAENQQ3BDoEPgQyBCAAPQQwBEAEQwQ2BD0EPgQzBD4EIAAy"+
        "BDgEQgQ6BDAELgABYxQEOwRPBCAAUgBhAG0AcAAgAG8AbgAgAFMAaABhAHAAZQAgAD0EQwQ2BDUEPQQgADcEMAQ8BDoEPQRDBEIESwQ5BCAAMgQ9BDUESAQ9BDgEOQQg"+
        "AD8EQAQ+BEUEPgQ0BC4AAXkhBDsEOARIBDoEPgQ8BCAANAQ7BDgEPQQ9BD4ENQQgADIEQAQ1BDcEMAQ9BDgENQQgAD8EPgQgADoEPgQ9BEIEQwRABEMELgAgAB8EQAQ+"+
        "BDIENQRABEwEQgQ1BCAAQwQzBD4EOwQgADgEIABIBDAEMwQgAFoALgABfR8EQAQ1BDIESwRIBDUEPQQgADsEOAQ8BDgEQgQgADQEMgQ4BDYENQQ9BDgEOQQgAFIAYQBt"+
        "AHAAIABvAG4AIABTAGgAYQBwAGUALgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAQwQzBD4EOwQgADgEIABIBDAEMwQgAFoALgABcVIAYQBtAHAAIABvAG4AIABTAGgAYQBw"+
        "AGUAIAAyBEsERQQ+BDQEOARCBCAANwQwBCAAMwRABDAEPQQ4BEYEQwQgADsEOAQxBD4EIAA3BDAENAQ1BDIEMAQ1BEIEIAA+BEEEQgRABD4EMgQ+BDoELgABUR0ENQQg"+
        "AD8EPgQ0BEIEMgQ1BEAENgQ0BDUEPQQwBCAANAQ7BDgEPQQwBCAAQQQ/BEMEQQQ6BDAEIAA/BD4EIAA6BD4EPQRCBEMEQARDBC4AAX8hBDsEOARIBDoEPgQ8BCAAPAQ9"+
        "BD4EMwQ+BCAAMgQ4BEIEOgQ+BDIEIAAyBEAENQQ3BDAEPQQ4BE8ELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAANAQ4BDAEPAQ1BEIEQAQsACAAQwQzBD4EOwQgADgEIABI"+
        "BDAEMwQgAFoALgABRR8EQAQ+BDIENQRABEwEQgQ1BCAAMQQ1BDcEPgQ/BDAEQQQ9BEMETgQgADIESwRBBD4EQgRDBCAAOAQgAE0AQwBTAC4AAWchBDsEOARIBDoEPgQ8"+
        "BCAAPAQ9BD4EMwQ+BCAAMgQ4BEIEOgQ+BDIEIAAyBEAENQQ3BDAEPQQ4BE8ELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABEsELgABVx8EQAQ+"+
        "BDIENQRABEwEQgQ1BCAANAQ7BDgEPQRDBCAAOAQgAEMEMwQ+BDsEIAA9BDAEOgQ7BD4EPQQ9BD4EMwQ+BCAAMgRABDUENwQwBD0EOARPBC4AATMdBDUEOAQ3BDIENQRB"+
        "BEIEPQRLBDkEIABCBDgEPwQgADIEQAQ1BDcEMAQ9BDgETwQuAAETUQBNAF8AUwBQAEkAUgBBAEwAADsdBEMENgQ9BDAEIAA+BD8ENQRABDAERgQ4BE8EIABTAFAASQBS"+
        "AEEATABfAFAATwBDAEsARQBUAC4AAUMdBDAENwQ9BDAERwRMBEIENQQgAD8EOwQ+BEEEOgRDBE4EIAA6BD4EPQRGBDUEMgRDBE4EIABEBEAENQQ3BEMELgABgOMtBEIE"+
        "PgQgAD4EPwQ1BEAEMARGBDgETwQgADgENwQgAEEEQgQwBEAEPgQzBD4EIABIBDAEMQQ7BD4EPQQwBCAAMQQ1BDcEIAA9BDAEQQRCBEAEPgQ1BDoELgAgACEEPgQ3BDQE"+
        "MAQ5BEIENQQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQAIAA4BDcEIABRAE0AXwBTAFAASQBSAEEATAAgAFYAMQAuADEAMAAgADgEIABDBDoEMAQ2BDgEQgQ1BCAA"+
        "PwQwBEAEMAQ8BDUEQgRABEsEIAAyBCAATgBYAC4AASNOAFgAIAA9BDUEIAAyBEsENAQwBDsEIAA/BEMEQgRMBC4AAQ9zAHAAaQBuAGQAbABlAAAdYwBvAG0AbQBhAG4A"+
        "ZABfAHMAdABhAHQAdQBzAAANQQBjAHQAaQB2AGUAABlzAHAAaQBuAGQAbABlAF8AbQBvAGQAZQAAB1IAUABNAAAjcwBwAGkAbgBkAGwAZQBfAGQAaQByAGUAYwB0AGkA"+
        "bwBuAAAHQwBMAFcAABtzAHAAaQBuAGQAbABlAF8AcwBwAGUAZQBkAAAncwBwAGkAbgBkAGwAZQBfAG0AYQB4AGkAbQB1AG0AXwByAHAAbQAAgKkSBCAAPwRDBEIEOAQg"+
        "ADUEQQRCBEwEIAA0BD4EPwQ+BDsEPQQ4BEIENQQ7BEwEPQRLBDUEIAA6BD4EPAQwBD0ENARLBC4AIAAjBDEENQRABDgEQgQ1BCAAVQBEAEUAIAA4BCAAPQQ1BEEEQgQw"+
        "BD0ENAQwBEAEQgQ9BEsENQQgAEEEPgQxBEsEQgQ4BE8EIAA4BDcEIAA+BD8ENQRABDAERgQ4BDgELgABPU4AWAAgAD0ENQQgADIENQRABD0EQwQ7BCAAPwRDBEIETAQg"+
        "ADQEOwRPBCAAPgRHBDgEQQRCBDoEOAQuAAFFHQQ1BCAAQwQ0BDAEOwQ+BEEETAQgAD8EQAQ+BDIENQRABDgEQgRMBCAAPgRHBDgEQQRCBDoEQwQgAD8EQwRCBDgELgAB"+
        "SR4EQQRCBDAEOwQ4BEEETAQgAEEEPgQxBEsEQgQ4BE8EIAA/BD4EPAQ4BDwEPgQgADwEMARABDoENQRABD4EMgQgAE4AWAAuAAE5TgBYACAAPQQ1BCAAMgRLBDQEMAQ7"+
        "BCAAPwRDBEIETAQgADQEOwRPBCAANwQwBD8EOARBBDgELgABd04AWAAgAD0ENQQgAD8EPgQ0BEIEMgQ1BEAENAQ4BDsEIAA0BD4EPwRDBEEEOgQ4BCAANARDBDMELgAg"+
        "AB8EQAQ+BDIENQRABEwEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABEsEIAA+BD8ENQRABDAERgQ4BDgELgABP04AWAAgADgENwQ8BDUEPQQ4BDsEIAA6BD4EOwQ4BEcENQRB"+
        "BEIEMgQ+BCAANAQyBDgENgQ1BD0EOAQ5BC4AAV0eBDEEPQQwBEAEQwQ2BDUEPQRLBCAAPwQ+BEEEQgQ+BEAEPgQ9BD0EOAQ1BCAAOgQ+BDwEMAQ9BDQESwQgAD8ENQRA"+
        "BDUENAQgAEEEPwQ4BEAEMAQ7BEwETgQuAAFxHQQ1BEIEIAA6BD4EPAQwBD0ENARLBCAAPgQxBD4EQAQ+BEIEPgQyBCAAQQQ/BDgEQAQwBDsEOAQuACAAHwRABD4EMgQ1"+
        "BEAETARCBDUEIAA/BD4ENAQ6BDsETgRHBDUEPQQ4BDUEIABEAEwATAAuAAFTHwRABD4EMgQ1BEAETARCBDUEIAA+BDEEPgRABD4EQgRLBCAAOAQgAD0EMAQ/BEAEMAQy"+
        "BDsENQQ9BDgENQQgAEgEPwQ4BD0ENAQ1BDsETwQuAAExTgBYACAAOAQ3BDwENQQ9BDgEOwQgAEIEOAQ/BCAANAQyBDgENgQ1BD0EOARPBCAAAW8fBEAEPgQyBDUEQAQ6"+
        "BDAEIAA6BD4EPgRABDQEOAQ9BDAEQgQgADgEOwQ4BCAAPwQ+BDQEMARHBDgEIAA/BD4EQQQ7BDUEIAA3BDAEPwQ4BEEEOAQgAD0ENQQgAD8EQAQ+BDkENAQ1BD0EMAQu"+
        "AAE1TgBYACAAOAQ3BDwENQQ9BDgEOwQgAD8EMARABDAEPAQ1BEIEQARLBCAANARDBDMEOAQuAAFBFwQwBD8EOARBBEwEIAA+BD8ENQRABDAERgQ4BDgEIAA9BDUEIAA/"+
        "BD4ENARCBDIENQRABDYENAQ1BD0EMAQuAAETHgQ/BDUEQAQwBEYEOARPBCAAAUMgADMEPgRCBD4EMgQwBC4AIAAfBDUEQAQ1BEEERwRRBEIEIABHBDUEQAQ1BDcEIABH"+
        "AGUAbgBlAHIAYQB0AGUALgABDy0EQgQwBD8EIAAUICAAARUfBEAEPgQzBEAEMAQ8BDwEMAQgAAEbIAAgACAAtwAgACAAIAAcBDUEQgQ+BDQEIAABIyAAIAAgALcAIAAg"+
        "ACAAEwQ1BD4EPAQ1BEIEQAQ4BE8EIAABFxgEPQRBBEIEQARDBDwENQQ9BEIEIAABESAAIAAgALcAIAAgACAA2AABFSAAPAQ8BCAAIAAgALcAIAAgACAAARMSBEEEQgRA"+
        "BDUERwQ9BD4ENQQBER8EPgQ/BEMEQgQ9BD4ENQQBR1MAcABpAHIAYQBsACAAUABvAGMAawBlAHQAIAAgACAAtwAgACAAIABaACAAMwRABDAEPQQ4BEYEIAAyBCAATQBD"+
        "AFMAIAABNyAAIAAgALcAIAAgACAAFwQwBDQEMAQ9BD0ESwRFBCAAPwQ7BD4EQQQ6BD4EQQRCBDUEOQQgAAEbIAAgACAAtwAgACAAIABaACAANAQ9BDAEIAABFR8EPgQg"+
        "ADoEPgQ9BEIEQwRABEMEASsfBEAETwQ8BD4EQwQzBD4EOwRMBD0EMARPBCAAQQQ/BDgEQAQwBDsETAQBISEEPwQ4BEAEMAQ7BEwEIAAQBEAERQQ4BDwENQQ0BDAEAR0g"+
        "ACAAIAC3ACAAIAAgABMEQAQwBD0EOARGBCAAASEgACAAIAC3ACAAIAAgACMERwQwBEEEQgQ6BD4EMgQgAAEhIAAgACAAtwAgACAAIAAUBDIEOAQ2BDUEPQQ4BDkEIAAB"+
        "J1oAIAAyBCAATQBDAFMAIAAgACAAtwAgACAAIAASBDUEQARFBCAAAS8gACAAIAC3ACAAIAAgABQEPQQ+BCAAQQQgAD8EQAQ4BD8EQwRBBDoEPgQ8BCAAARsgACAAIAC3"+
        "ACAAIAAgAB4EQgQyBD4ENAQgAAENKAQwBDMEIABaACAAASEgADwEPAQgACAAIAC3ACAAIAAgACEEOwQ+BFEEMgQgAAEdIAAgACAAtwAgACAAIAAoBDAEMwQgAFgAWQAg"+
        "AAEXIAA8BDwEIAAoADcEMAQ0BDAEPQQgAAEDKQAAJR8EQAQ4BD8EQwRBBDoEIAA9BDAEIABBBEIENQQ9BDoEQwQgAAEjIAA8BDwEIAAgACAAtwAgACAAIAAdBDAEIAA0"+
        "BD0EPgQgAAEvIAA8BDwEIAAgACAAtwAgACAAIAAeBDEERQQ+BDQEIABBBEIENQQ9BDoEOAQgAAERMgRLBDoEOwROBEcENQQ9BAEPMgQ6BDsETgRHBFEEPQQBD1IAIAAy"+
        "BCAAWABZACAAARUQBDQEMAQ/BEIEOAQyBD0ESwQ5BAEbJAQ4BDoEQQQ4BEAEPgQyBDAEPQQ9BEsEOQQBPyAAIAAgALcAIAAgACAAJwQwBEEEQgRMBCAAQAQwBDQEOARD"+
        "BEEEPgQyBCAAQwQ8BDUEPQRMBEgENQQ9BDAEAR8SBDgEPQRCBD4EMgQ+BDUELAAgAEYENQQ9BEIEQAQBIx0EMAQ6BDsEPgQ9BD0EPgQ1BCwAIAA9BDAERwQwBDsEPgQB"+
        "KRIENQRABEIEOAQ6BDAEOwRMBD0EPgQ1BCwAIAA9BDAERwQwBDsEPgQBKx8EPgQgAEIEQAQwBDUEOgRCBD4EQAQ4BDgELAAgAD0EMARHBDAEOwQ+BAEZIABYAFkAIAAy"+
        "BCAATQBDAFMAIAAgACAAAQ8gACAAIAC3ACAAIAAgAAEJEAQyBEIEPgQBHxIESwQxBEAEMAQ9BD4EIAAyBEAEQwRHBD0EQwROBAE1TwB1AHQAdwBhAHIAZAAgALcAIAAY"+
        "BDcEIABGBDUEPQRCBEAEMAQgAD0EMARABEMENgRDBAEvSQBuAHcAYQByAGQAIAC3ACAAIQQ9BDAEQARDBDYEOAQgADIEPQRDBEIEQARMBAENEgQ4BD0EQgQgANgAASUg"+
        "ADwEPAQgACAAIAC3ACAAIAAgACMEMwQ+BDsEIAA0BD4EIAABObAAIAAgACAAtwAgACAAIAASBEsERQQ+BDQEIAA/BD4EIAA6BDAEQQQwBEIENQQ7BEwEPQQ+BDkEAT1S"+
        "AGEAbQBwACAAbwBuACAAUwBoAGEAcABlACAAIAAgALcAIAAgACAAHQQwBDoEOwQ+BD0EIAA0BD4EIAABM7AAIAAgACAAtwAgACAAIAAcBDgEPQQ4BDwEMAQ7BEwEPQRL"+
        "BDkEIAA/BEMEQgRMBCAAAQcgADwEPAQBFxQEOwQ4BD0EMAQgAEUEPgQ0BDAEIAABGyAEMAQ0BDgEQwRBBCAAMgQ4BD0EQgQwBCAAASMgADwEPAQgACAAIAC3ACAAIAAg"+
        "AB0EMAQ6BDsEPgQ9BCAAAR+wACAAIAAgALcAIAAgACAAEAQ3BDgEPARDBEIEIAABA7AAAQVTACAAACEgAD4EMQQvADwEOAQ9BCAAIAAgALcAIAAgACAARgAgAAEvIAA8"+
        "BDwELwA8BDgEPQQgACAAIAC3ACAAIAAgAB0EMAQgADIERQQ+BDQENQQgAAEPIAA8BDwELwA8BDgEPQQBYyIEQAQwBDUEOgRCBD4EQAQ4BE8EIAA/BEAEPgQyBDUEQAQ1"+
        "BD0EMAQuACAAFAQ+BD8EQwRBBDoEOAQgADIEPQRDBEIEQARMBCAAOAQgAD0EMARABEMENgRDBCAAPwQ+BCAAAQkgADwEPAQuAAGAxx8EQAQ+BDMEQAQwBDwEPAQ9BD4E"+
        "MwQ+BCAAQQQ+BEUEQAQwBD0ENQQ9BDgETwQgADQENQRCBDAEOwQ4BCAAPQQ1BEIELgAgAB8EPgRBBDsENQQgADgENwQ8BDUEPQQ1BD0EOAQ5BCAAPwRABD4EMgQ1BEAE"+
        "TARCBDUEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADgEIAA3BDAEPwRDBEEEQgQ4BEIENQQgAEcAZQBuAGUAcgBhAHQAZQAuAAGA4x8ENQRABDUENAQg"+
        "ADIESwQyBD4ENAQ+BDwEIAAjBB8EIAA/BEAEPgQyBDUEQARMBEIENQQgADIEIABOAFgAIABBBEoEUQQ8BCAAPAQwBEIENQRABDgEMAQ7BDAELAAgAD4EQQRCBDAEQgQ6"+
        "BDgELAAgAD8ENQRABDUERQQ+BDQESwQgADgEIABBBEIEPgQ7BDoEPQQ+BDIENQQ9BDgETwQgAEEEIAA0BDUEQgQwBDsETAROBCwAIAA+BD8EQAQwBDIEOgQ+BDkEIAA4"+
        "BCAAPgRBBD0EMARBBEIEOgQ+BDkELgABWx8EMARABDAEPAQ1BEIEQARLBCAAVgAxAC4AMQAwACAANwQwBDQEMAROBEIEQQRPBCAAMgQgAEEEMAQ8BD4EOQQgAD4EPwQ1"+
        "BEAEMARGBDgEOAQgAE4AWAAuAAEhHgQxBD0EPgQyBDgEQgQ1BCAAQAQwBEEERwRRBEIELgABLxIESwQxBDUEQAQ4BEIENQQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBF"+
        "AFQALgABFR8EMARABDAEPAQ1BEIEQARLBCAAAQcgALcAIAABbSEEPQQ4BDwEOARCBDUEIAAxBDsEPgQ6BDgEQAQ+BDIEOgRDBCAAPwRDBEIEOAQgADIEIABOAFgALAAg"+
        "AEcEQgQ+BDEESwQgADgENwQ8BDUEPQQ4BEIETAQgAD4EPwQ1BEAEMARGBDgETgQuAAFhHwRABD4EMgQ1BEAETARCBDUEIABCBDgEPwQgAD4EPwQ1BEAEMARGBDgEOAQg"+
        "ADgEIAA1BFEEIABABD4ENAQ4BEIENQQ7BEwEQQQ6BDgENQQgADMEQARDBD8EPwRLBC4AAXMSBCAAPgQ/BDUEQAQwBEYEOAQ4BCAAPgRCBEEEQwRCBEEEQgQyBEMENQRC"+
        "BCAAUABvAHMAdABUAG8AbwBsAFAAYQB0AGgARQB4AGkAdAAgAFEATQBfAFMAUABJAFIAQQBMAF8AUABMAEEATgBBAFIALgABEUcAZQBuAGUAcgBhAHQAZQAANU4AWAAg"+
        "AD0ENQQgAD8EPgQ0BEIEMgQ1BEAENAQ4BDsEIAA/BDUEQAQ1BEEERwRRBEIELgABHycEQgQ1BD0EOAQ1BCAANAQyBDgENgQ1BD0EOAQ5BAElHwRABD4EMgQ1BEAEOgQw"+
        "BCAANwQwBDIENQRABEgENQQ9BDAEAVceBEIEOgQwBEIEIAA9BDUEIAA/BD4ENARCBDIENQRABDYENARRBD0ELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAANAQ1BEAENQQy"+
        "BD4EIABDAEEATQAuAAEnGAQ3BDwENQQ9BDUEPQQ4BE8EIAA+BEIEPAQ1BD0ENQQ9BEsELgABQx8EQAQ+BDIENQRABEwEQgQ1BCAAQAQ1BDcEQwQ7BEwEQgQwBEIEIAA+"+
        "BEIEPAQ1BD0ESwQgADIEIABDAEEATQAuAAEhHwRABD4EMgQ1BEAEOgQwBCAAQwRBBDsEPgQyBDgEOQQBG1EATQBfAFMAUABfAFYARQBSAFMASQBPAE4AAA1RAE0AXwBT"+
        "AFAAXwAAJx8EQAQ+BDIENQRABEwEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABCAAAQ9WAEUAUgBTAEkATwBOAACApRIESwQ0BDUEOwQ4BEIENQQgAFMAUABJAFIAQQBMAF8A"+
        "UABPAEMASwBFAFQAIAAyBCAAPQQwBDIEOAQzBDAEQgQ+BEAENQQgADgEIAA3BDAEPwRDBEEEQgQ4BEIENQQgAE4AWABfAFMAcABpAHIAYQBsAF8AUABvAGMAawBlAHQA"+
        "LgBjAHMAIAA0BDsETwQgAD0EMARBBEIEQAQ+BDkEOgQ4BC4AAQlNAE8ARABFAAALRQBOAFQAUgBZAAALQwBMAEkATQBCAAALRgBJAFgARQBEAAANRgBJAE4ASQBTAEgA"+
        "AAdQAEMAVAAACVMAVABFAFAAAAtEAEUAUABUAEgAAAVEAFoAAA1CAE8AVABUAE8ATQAACVMASQBEAEUAAAlGAEUARQBEAAANUABMAFUATgBHAEUAAAlTAEEARgBFAAAL"+
        "QgBMAEUATgBEAAALQQBOAEcATABFAAADUgAAB1IAVQBOAAAFQQBaAAANTQBBAE4AVQBBAEwAAANYAAADWQAAFU8AVgBFAFIAUgBJAEQARQBfAFoAAAtGAEwATwBPAFIA"+
        "AAUNAAoAAAMKAAANFAQ9BD4EIABaACAAAR8gACAAIAC3ACAAIAAgABIERQQ+BDQEIABYAFkAIAABFRMENQQ+BDwENQRCBEAEOARPBCAAARU9BDUEIAAyBEsEMQRABDAE"+
        "PQQwBAEbIAAgACAAtwAgACAAIAAkBEAENQQ3BDAEIAABERMEOwRDBDEEOAQ9BDAEIAABGyAAIAAgALcAIAAgACAAKAQwBDMEIABaACAAARUgACAAIAC3ACAAIAAgAFgA"+
        "WQAgAAEHJQAgAEQAABMgACAAIAC3ACAAIAAgAFIAIAABERIEOAQ9BEIEPgQyBD4ENQQBEx0EMAQ6BDsEPgQ9BD0EPgQ1BAEZEgQ1BEAEQgQ4BDoEMAQ7BEwEPQQ+BDUE"+
        "AR8gACAAIAC3ACAAIAAgAFIAIAAyBDgEPQRCBDAEIAABGSAAIAAgALcAIAAgACAAIwQzBD4EOwQgAAEbIAAgACAAtwAgACAAIAAUBDsEOAQ9BDAEIAABHSAAIAAgALcA"+
        "IAAgACAAEAQ3BDgEPARDBEIEIAABOx0EMARBBEIEQAQ+BDkEQgQ1BCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAgADIEIABOAFgALgABHTAALgAjACMAIwAjACMA"+
        "IwAjACMAIwAjACMAIwAARx0EMAQ3BD0EMARHBEwEQgQ1BCAAMwRABEMEPwQ/BEsEIAA0BDsETwQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQALgABMx0EMAQ3BD0E"+
        "MARHBEwEQgQ1BCAAOgQ+BD0ERgQ1BDIEQwROBCAARARABDUENwRDBC4AAUMdBDUEIABDBDQEMAQ7BD4EQQRMBCAAQQQ+BDcENAQwBEIETAQgAE0EOwQ1BDwENQQ9BEIE"+
        "SwQgAD4EOgQ9BDAELgABCUUARABJAFQAACseBEgEOAQxBDoEMAQgAE0EOwQ1BDwENQQ9BEIEMAQgAD4EOgQ9BDAEIAABDVMAVABBAFQASQBDAAANQgBVAFQAVABPAE4A"+
        "ABFDAE8ATQBCAE8AQgBPAFgAAC0SBEsEMQQ1BEAEOARCBDUEIAAzBEAEQwQ/BD8EQwQgAEEEIABNAEMAUwAmIAED2AABByAAIAAgAAA7HQQ1BCAAPgQ/BEAENQQ0BDUE"+
        "OwRRBD0EIABABDAEMQQ+BEcEOAQ5BCAAPAQ+BD0EOARCBD4EQAQuAAERUwBlAGcAbwBlACAAVQBJAAAdGgQ+BD8EOARABD4EMgQwBEIETAQgADIEQQRRBAEPFwQwBDoE"+
        "QARLBEIETAQBLRMENQQ+BDwENQRCBEAEOARPBCAAOAQgADgEPQRBBEIEQARDBDwENQQ9BEIEARUUBD0EPgQgAFoALAAgAE0AQwBTAAEnRgBsAG8AbwByACAAtwAgAFoA"+
        "IAA0BD0EMAQgADIEIABNAEMAUwABHRIENQRABEUEIAA/BD4EIABCBD4ERwQ6BDUEJiABEx8EQAQ+BDMEQAQwBDwEPAQwBAELHAQ1BEIEPgQ0BAEfEwQ1BD4EPAQ1BEIE"+
        "QAQ4BE8EIAC3ACAATQBDAFMAAQskBEAENQQ3BDAEARtTAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0AAArQwB1AHQAIABQAGEAdAB0AGUAcgBuACAAtwAgAEEEPwQ4BEAE"+
        "MAQ7BEwEASlTAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0ACAAtwAgABAEMgRCBD4EAR0aBEAEQwQzBCAAtwAgABAEQARFBDgEPAQ1BDQEAS8aBDIEMAQ0BEAEMARCBCAA"+
        "LwAgAD8EQARPBDwEPgRDBDMEPgQ7BEwEPQQ4BDoEAS8fBD4EIAA6BD4EPQRCBEMEQARDBCAAQQQgAD4EQQRCBEAEPgQyBDoEMAQ8BDgEARkkBEAENQQ3BDUEQAQ+BDIE"+
        "MAQ9BDgENQQBDSgEMAQzBCAAWABZAAEFMgA1AAAPFQQ0BDgEPQQ4BEYESwQBBTwEPAQBFxMEOwRDBDEEOAQ9BDAELAAgADwEPAQBEygEMAQzBCAAWgAsACAAPAQ8BAED"+
        "MQAAFVIAIAAyBCAAWABZACwAIAA8BDwEAQMzAAAVIQQ6BEAEQwQzBDsENQQ9BDgETwQBFRAENAQwBD8EQgQ4BDIEPQRLBDUEARskBDgEOgRBBDgEQAQ+BDIEMAQ9BD0E"+
        "SwQ1BAEnFwQwBDcEPgRABCAAPQQwBDQEIABCBDUEOwQ+BDwELAAgADwEPAQBBTEAMAAAFSEEQgQ1BD0EOgQwBCwAIAA8BDwEAQMwAAAPFAQ9BD4ELAAgADwEPAQBKR4E"+
        "MQRFBD4ENAQgAEEEQgQ1BD0EOgQ4BCAAMgQgADoEPgQ9BEYENQQBIxIEQAQ1BDcEMAQ9BDgENQQgADgEIABABDUENgQ4BDwESwQBGSIEOAQ/BCAAMgRABDUENwQwBD0E"+
        "OARPBAElHQQwBDoEOwQ+BD0EPQQ+BDUEIAC3ACAANwQ4BDMENwQwBDMEARlYAFkAIAAyBCAATQBDAFMALAAgADwEPAQBFyIEPgRHBDoEMAQgADIEIABOAFgAJiABF1IA"+
        "IAAyBDgEPQRCBDAELAAgADwEPAQBAzIAABMdBDAEOgQ7BD4EPQQsACAAsAABExQEOwQ4BD0EMAQsACAAPAQ8BAEDNgAAExAENwQ4BDwEQwRCBCwAIACwAAETUwAsACAA"+
        "PgQxBC8APAQ4BD0EARNGACwAIAA8BDwELwA8BDgEPQQBH0YAIAAyBEUEPgQ0BDAELAAgADwEPAQvADwEOAQ9BAEfIgRABDAENQQ6BEIEPgRABDgETwQgADIEIABYAFkA"+
        "AXUhBDgEPQQ4BDkEIAAUICAAPwRDBEIETAQgAEYENQQ9BEIEQAQwBCAAIAAgACAAIAAgALcAIAAgACAAIAAgACAAHgRABDAEPQQ2BDUEMgRLBDkEIAAUICAAMgRFBD4E"+
        "NAQgADgEIAA+BEEEQgQwBEIEPgQ6BAGAgRIEIAA+BDoEPQQ1BCAATgBYACAAPgRBBEIEMAQyBEwEQgQ1BCAARgBvAGwAbABvAHcAIABQAGEAcgB0ACAAOAQgAEYAbABv"+
        "AG8AcgAgAE8AbgBsAHkALgAgACgEMAQzBCAANwQwBDQEMARRBEIEQQRPBCAANwQ0BDUEQQRMBC4AAQ0eBEIERwRRBEIEJiABFSAEMARBBEEERwQ4BEIEMARCBEwEARcf"+
        "BDUEQAQ1BEEERwQ4BEIEMARCBEwEASMfBD4EQQRCBEAEPgQ4BEIETAQgAEEEPwQ4BEAEMAQ7BEwEARMhBD4ERQRABDAEPQQ4BEIETAQBDR4EQgQ8BDUEPQQwBAEfHQQw"+
        "BEcEMAQ7BD4EIAAyBEAENQQ3BDAEPQQ4BE8EARcmBDUEPQRCBEAEIAAyBDgEPQRCBDAEAQ0gALcAIABNAEMAUwABDyAAtwAgABAEMgRCBD4EARMaBD4EPQRCBEMEQAQ+"+
        "BDIEIAABISAAIAAgALcAIAAgACAAWgAgADMEQAQwBD0EOARGBCAAAS0gBDAENwQ9BEsENQQgAEEEPwQ+BEEEPgQxBEsEIAA3BDAENAQwBD0EOARPBAEhHwQ7BD4EQQQ6"+
        "BD4EQQRCBEwEIAA3BDAENAQwBD0EMAQBGxAEMgRCBD4EPwQ7BD4EQQQ6BD4EQQRCBEwEAUkSBEsEQQQ+BEIEQwQgADQEPQQwBCAANwQwBDQEMARRBEIEIABGAGwAbwBv"+
        "AHIAIAAyBCAAPgQ/BDUEQAQwBEYEOAQ4BC4AIAABa6sAFAQ9BD4EIABaALsAIAA/BD4EIABDBDwEPgQ7BEcEMAQ9BDgETgQgAEEEPgQyBD8EMAQ0BDAENQRCBCAAQQQg"+
        "AD8EOwQ+BEEEOgQ+BEEEQgRMBE4EIAA6BD4EPQRCBEMEQAQwBC4AIAABgLkjBDoEMAQ2BDgEQgQ1BCAAPgQxBDUEIAA6BD4EPgRABDQEOAQ9BDAEQgRLBCAAMgRFBD4E"+
        "NAQwBCAAMgQgAE0AQwBTACAAOAQ7BDgEIAA+BEEEQgQwBDIETARCBDUEIAA+BDEENQQgAD8EQwRBBEIESwQ8BDgELgAgABAENwQ4BDwEQwRCBCAAPgRCBEEERwQ4BEIE"+
        "SwQyBDAENQRCBEEETwQgAD4EQgQgACsAWAAgAE0AQwBTAC4AAYEbFAQ7BE8EIAA/BDsEPgRBBDoEPgQzBD4EIAA0BD0EMAQgADgEIAAyBDUEQARCBDgEOgQwBDsETAQ9"+
        "BEsERQQgAEEEQgQ1BD0EPgQ6BC4AIAASBEEENQQgADIEPQRDBEIEQAQ1BD0EPQQ4BDUEIAAzBEAEMAQ9BDgERgRLBCAAOARBBDoEOwROBEcEMAROBEIEQQRPBC4AIAAf"+
        "BDUEQAQ1BDQEIAAyBEsEMgQ+BDQEPgQ8BCAAIwQfBCAAPwRABD4EMgQ1BEAETARCBDUEIAA3BDAEMwQ+BEIEPgQyBDoEQwQsACAAOAQ9BEEEQgRABEMEPAQ1BD0EQgQg"+
        "ADgEIAA+BEEEPQQwBEEEQgQ6BEMEIAAyBCAATgBYAC4AASEXBDAEPwQ+BDsEPQQ4BEIENQQgAD8EPgQ7BDUEIACrAAEFuwAuAAFRIQQ9BDAERwQwBDsEMAQgADIESwQx"+
        "BDUEQAQ4BEIENQQgADMEQARDBD8EPwRDBCAAMwQ1BD4EPAQ1BEIEQAQ4BDgEIABBBCAATQBDAFMALgABCxQEPQQ+BCAAWgABIR8EQAQ+BDIENQRABEwEQgQ1BCAAWgAg"+
        "ADQEPQQwBC4AAQ8TBDsEQwQxBDgEPQQwBAELKAQwBDMEIABaAAELFwQwBDcEPgRABAEXUgAgAD8ENQRABDUERQQ+BDQEPgQyBAENIQRCBDUEPQQ6BDAEAQcUBD0EPgQB"+
        "D1IAIAAyBDgEPQRCBDAEAQ0dBDAEOgQ7BD4EPQQBCxQEOwQ4BD0EMAQBDRAENwQ4BDwEQwRCBAEPHgQxBD4EQAQ+BEIESwQBDR8EPgQ0BDAERwQwBAEZHwQ+BDQEMARH"+
        "BDAEIAAyBEUEPgQ0BDAEAQ9YACAAMgRFBD4ENAQwBAEPWQAgADIERQQ+BDQEMAQBQx8EQAQ+BDIENQRABEwEQgQ1BCAAOgQ+BD4EQAQ0BDgEPQQwBEIESwQgADIERQQ+"+
        "BDQEMAQgAFgAIAA4BCAAWQAuAAElIAQwBEEERwRRBEIEIABCBEAEMAQ1BDoEQgQ+BEAEOAQ4BCYgAS0fBD4EIAA6BD4EPQRCBEMEQARDBCAAtwAgAEMERwQwBEEEQgQ6"+
        "BD4EMgQgAAEbIAAgACAAtwAgACAAIAAhBDsEPgRRBDIEIAABFRIERQQ+BDQEIABYAFkAIAAgACAAARsgACAAIAC3ACAAIAAgABQEPQQ+BCAAWgAgAAEPKAQwBDMEIABY"+
        "AFkAIAABGSAAPAQ8BCAAIAAgACAAtwAgACAAIAAgAAETIAA0BDIEOAQ2BDUEPQQ4BDkEAXseBEEENQQyBD4EOQQgADIERQQ+BDQEIABCBEAENQQxBEMENQRCBCAAPwQ+"+
        "BDQERQQ+BDQETwRJBDUEOQQgAEQEQAQ1BDcESwQgADgEOwQ4BCAAMwQ+BEIEPgQyBD4EMwQ+BCAAPgRCBDIENQRABEEEQgQ4BE8ELgAgAAE1JwQwBEEEQgRMBCAAQAQw"+
        "BDQEOARDBEEEPgQyBCAAQwQ8BDUEPQRMBEgENQQ9BDAELgAgAAE9KAQwBDMEIAA+BDMEQAQwBD0EOARHBDUEPQQgADQEOwRPBCAAPwQ1BEAENQQ6BEAESwRCBDgETwQu"+
        "ACAAAT8SBD4ENwQ8BD4ENgQ1BD0EIAA+BEEEQgQwBEIEPgQ6BCAAMgQ0BD4EOwRMBCAAQQRCBDUEPQQ6BDgELgAgAAFVIQQ+BEUEQAQwBD0EOARCBDUEIAA/BDAEQAQw"+
        "BDwENQRCBEAESwQgADgEIAAyBEsEPwQ+BDsEPQQ4BEIENQQgAEcAZQBuAGUAcgBhAHQAZQAuACAAAXEfBEAEPgQyBDUEQARMBEIENQQgADIEIABOAFgAIABBBEoEUQQ8"+
        "BCAAPAQwBEIENQRABDgEMAQ7BDAEIAA4BCAAPgRCBEEEQwRCBEEEQgQyBDgENQQgAEEEQgQ+BDsEOgQ9BD4EMgQ1BD0EOAQ5BC4AAUMdBDUEIABDBDQEMAQ7BD4EQQRM"+
        "BCAAPgRCBD4EMQRABDAENwQ4BEIETAQgAEIEQAQwBDUEOgRCBD4EQAQ4BE4ELgABSR8EQAQ+BDIENQRABEwEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBl"+
        "AHMAIAAyBCAAPgQ/BDUEQAQwBEYEOAQ4BAEdIAAUICAAFAQ4BDAEMwQ9BD4EQQRCBDgEOgQwBAE1HwRABD4EMgQ1BEAETARCBDUEIABQAGEAcgB0ACAAQgBvAHUAbgBk"+
        "AGEAcgBpAGUAcwAuAAE5HwRABD4EMgQ1BEAEOgQwBCAAPwQwBEAEMAQ8BDUEQgRABD4EMgQgADgEIABABDAEQQRHBFEEQgQBPx4EOgQ9BD4EIABXAGkAbgBkAG8AdwBz"+
        "ACAAPQQ1BCAAPgRCBDoEQARLBDsEPgRBBEwELgAgABoEPgQ0BCAAAT8dBDUEIABDBDQEMAQ7BD4EQQRMBCAAPwQ+BDoEMAQ3BDAEQgRMBCAAPwRDBEIETAQgADIEIABO"+
        "AFgALgAgAAEvIwQ6BDAENgQ4BEIENQQgAD0EMARHBDAEOwQ+BCAAMgRABDUENwQwBD0EOARPBAFBIwQ6BDAENgQ4BEIENQQgAEYENQQ9BEIEQAQgADIEOAQ9BEIEPgQy"+
        "BD4EMwQ+BCAAMgRABDUENwQwBD0EOARPBAFTIwQ6BDAENgQ4BEIENQQgAEIEPgRHBDoEQwQgAD0EMAQgADIENQRABEUEPQQ1BDwEIABDBEAEPgQyBD0ENQQgADcEMAQz"+
        "BD4EQgQ+BDIEOgQ4BAFTEgQ1BEAERQQgADQEPgQ7BDYENQQ9BCAAPQQwBEUEPgQ0BDgEQgRMBEEETwQgADIESwRIBDUEIAA0BD0EMAQgAD8EPgQgAFoAIABNAEMAUwAu"+
        "AAERMAAuACMAIwAjACMAIwAjAAAXEgRLBDEEPgRABCAAMgRFBD4ENAQwBAEXEgRLBDEEPgRABCAAMgQ1BEAERQQwBAEZIAAUICAAIAQ1BDcEQwQ7BEwEQgQwBEIEARMg"+
        "ABQgIAAeBEgEOAQxBDoEMAQBDxoEPgQ0BCAATgBYACAAAS0SBEsEMQQ+BEAEIAAyBCAATgBYACAANwQwBD0ETwRCBC4AIAAaBD4ENAQgAAFdTgBYACAAPQQ1BCAAPwQ+"+
        "BDQEQgQyBDUEQAQ0BDgEOwQgAEEEPQRPBEIEOAQ1BCAAMQQ7BD4EOgQ4BEAEPgQyBDoEOAQgADgEPQRCBDUEQAREBDUEOQRBBDAELgABByAAFCAgAAERIAAUICAAIgQ+"+
        "BEcEOgQwBAFlHgRCBDoEQAQ+BDkEQgQ1BCAAPAQ4BDsEOwQ4BDwENQRCBEAEPgQyBEMETgQgAEMAQQBNAC0ANAQ1BEIEMAQ7BEwEIAAyBCAATQBhAG4AdQBmAGEAYwB0"+
        "AHUAcgBpAG4AZwAuAAFFHQQ1BEIEIAAwBDoEQgQ4BDIEPQQ+BDkEIAA+BD8ENQRABDAERgQ4BDgEIABQAEwAQQBOAEEAUgBfAE0ASQBMAEwALgABZR0ENQQgAD0EMAQ5"+
        "BDQENQQ9BCAAPwRABDgENwQ9BDAEOgQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQALgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAASAQwBDEEOwQ+BD0ELgABYVMAcABp"+
        "AHIAYQBsACAAUABvAGMAawBlAHQAIAB8ACAATABlAGcAYQBjAHkAIABwAGEAcgBhAG0AZQB0AGUAcgBzACAAVgAxAC4AMAA0AC0AVgAxAC4AMAA1ACAAfAAgAAEtUwBw"+
        "AGkAcgBhAGwAIABQAG8AYwBrAGUAdAAgAFYAMQAuADEAMAAgAHwAIAAAFSAAfAAgAEwAYQB5AGUAcgBzACAAABMgAHwAIABNAG8AdgBlAHMAIAAAc1MAUABJAFIAQQBM"+
        "AF8AUABPAEMASwBFAFQALgAgACAEMARBBEcEUQRCBCAAPQQ1BCAAPwQ+BDQEQgQyBDUEQAQ2BDQEUQQ9BC4AIAASBEsEMgQ+BDQEOARCBEwEIAAjBB8EIAA9BDUEOwRM"+
        "BDcETwQuAAGA2SAAFAQyBDgENgQ1BD0EOAQ5BCAAPQQ1BEIELgAgABgEQQQ/BEAEMAQyBEwEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABEsEIAA4BCAAPwQ+BDIEQgQ+BEAE"+
        "OARCBDUEIABHAGUAbgBlAHIAYQB0AGUALgAgACEEQgQwBEIEQwRBBCAAUgBlAHAAbwBzAHQAIAA8BD4ENgQ1BEIEIABBBD4ERQRABDAEPQRPBEIETARBBE8EIAA4BCAA"+
        "NAQ7BE8EIAA/BEMEQQRCBD4EMwQ+BCAAPwRDBEIEOAQuAAE1IAAdBDUEIABDBDQEMAQ7BD4EQQRMBCAAPgRHBDgEQQRCBDgEQgRMBCAAPwRDBEIETAQuAAFTHQRDBDYE"+
        "PQQwBCAAPgQ/BDUEQAQwBEYEOARPBCAAUQBNAF8AUwBQAEkAUgBBAEwAIACSISAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAFNFAQ7BE8EIAA/BDAEQAQwBDwE"+
        "NQRCBEAEPgQyBCAAPgRCBDoEQAQ+BDkEQgQ1BCAAPgQ/BDUEQAQwBEYEOAROBCAAMgQgAE4AWAAuAAGAs1MAUABJAFIAQQBMAF8AUABPAEMASwBFAFQALgAgAB8EQAQ+"+
        "BDIENQRABEwEQgQ1BCAAQQRCBDAEQgRDBEEEIAA+BD8ENQRABDAERgQ4BDgELgAgAB8EQAQ4BCAAUgBlAGcAZQBuACAAQQRCBDAEQARLBDkEIAA/BEMEQgRMBCAAPQQ1"+
        "BD8EQAQ4BDMEPgQ0BDUEPQQgADQEOwRPBCAAMgRLBDIEPgQ0BDAEIAAjBB8ELgABTyEEPwQ4BEAEMAQ7BEwEPQQwBE8EIAA+BDEEQAQwBDEEPgRCBDoEMAQgADoEMARA"+
        "BDwEMAQ9BDAEIAAUICAAVgAxAC4AMQAwACAAFCAgAAE5WQBuAGsAZwBRAEYAUgB2AGIAbgBsAGYAUgBtADkANABlAEgAZwBnAEsARgBSAEgASwBRAD0APQAAAAAJ4Q8Y"+
        "7a42SqmM4bammn7xAAi3elxWGTTgiQIGDQUgAgENDQgAAhEIEQgRCAcAAhEIEQgNAyAADQQgABEIBSABDREIBQABEQgNAyAADgMoAA0CBggCBgIDIAACBwYVEREBEQgD"+
        "IAAIAyAAAQMoAAIDKAAIAwYRCAcgAgERCBEIBiACAhEQDQQGHREQAwYSFAUgAQERCAkgAQEVEhUBERAIIAMBHREQCAgGIAINEQgNBSABAhEIByADAhEQDQ0IIAMCEQgR"+
        "CA0LBhUSFQEVEhUBEQgNIAEBFRIVARUSFQERCAkgAQEVEhUBEQgJAAENFRIVAREICCADAREIEQgIDCADAREIDRUSGQERCAMGHQ0DBh0IByADARIUDQ0FIAERCAgJIAMR"+
        "CBEIDREIBiACCBEIDQ0gAxUSFQERCBEIEQgNDAADARUSHQIIEiQICAYgAhEICA0OIAIVEhUBFRIVAREIDQIMIAMVEhUBEQgSFA0NBCABAQgIGC1EVPshGUADBhIYAwYS"+
        "DAcGFRIVAREcAwYSIAcgAgESGBIMCAACEQgRCBEcCiADAhEIERwQEQgKAAMRCBEIEQgRHAcgAgIRCBEcCSABFRIVAREQDQYgAhEIDQ0OIAEVEhUBEQgVEhUBEQgKIAIB"+
        "FRIVAREIAg0AAwgVEhUBEQgRCBANDwACFRIVAREIFRIVAREICBUgAxUSFQERCBUSFQERCBUSFQERCA0EKAARCAMGEiEDBhIlDgADFRIVARIsEikRLRIxAgYOgiQSBCAA"+
        "UwBwAGUAYwBpAGYAeQAgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAMgRLBDEENQRABDgEQgQ1BCAAMgQ1BEAERQQ9BDgENQQgADoEQAQ+BDwEOgQ4BCAA"+
        "OgQwBEAEPAQwBD0EMAQgADgEIAA+BEEEQgRABD4EMgQ6BD4EMgQgADgEOwQ4BCAAMwRABDAEPQRMBCAANAQ9BDAEIABBBCAAPwQ7BD4EQQQ6BD4EQQRCBEwETgQgADME"+
        "QAQwBD0EOARGBCAAPQQwBCAAMgRLBEEEPgRCBDUEIAAyBDUEQARFBDAELgAgABQEOwRPBCAAMgQ9BDUESAQ9BDUEOQQgADoEQAQ+BDwEOgQ4BCAAPAQ+BDYEPQQ+BCAA"+
        "PgRBBEIEMAQyBDgEQgRMBCAAVABvAG8AbAAgAFMAaQBkAGUAIAA9ACAASQBuAHMAaQBkAGUALgAgABIEPQRDBEIEQAQ1BD0EPQQ4BDUEIAA6BD4EPQRCBEMEQARLBCAA"+
        "OARBBDoEOwROBEcEMAROBEIEQQRPBC4AIAAeBEEEQgQwBDIETARCBDUEIABCAGwAYQBuAGsAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAPwRDBEEEQgRLBDwEOAQuACAA"+
        "FAQ9BD4EIABDBDoEMAQ2BDgEQgQ1BCAARwQ1BEAENQQ3BCAAUwBwAGUAYwBpAGYAeQAgAEYAbABvAG8AcgAuAAMGETUDBhE5BwACDRE5ETkIAAIRORE5ETkGIAERORE1"+
        "BiABEQgRNQUgAQ0RNQcgAhE1EQgNCAACEiUSPRIhCAACEjASPRIhBCAAEjAEAAECDQogAhUREQENEUUIBSABARIxDQABARUSFQEVEhUBEQgGIAESGBIxBwADDRJJDQ4I"+
        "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"+
        "BAAAAAIAAAAAAAAAAAAAAAAAAABEAAAAAQBWAGEAcgBGAGkAbABlAEkAbgBmAG8AAAAAACQABAAAAFQAcgBhAG4AcwBsAGEAdABpAG8AbgAAAAAAAACwBLQBAAABAFMA"+
        "dAByAGkAbgBnAEYAaQBsAGUASQBuAGYAbwAAAJABAAABADAAMAAwADAAMAA0AGIAMAAAACwAAgABAEYAaQBsAGUARABlAHMAYwByAGkAcAB0AGkAbwBuAAAAAAAgAAAA"+
        "MAAIAAEARgBpAGwAZQBWAGUAcgBzAGkAbwBuAAAAAAAwAC4AMAAuADAALgAwAAAAQAAQAAEASQBuAHQAZQByAG4AYQBsAE4AYQBtAGUAAABRAE0AUwBwAGkAcgBhAGwA"+
        "MQAxADAALgBkAGwAbAAAACgAAgABAEwAZQBnAGEAbABDAG8AcAB5AHIAaQBnAGgAdAAAACAAAABIABAAAQBPAHIAaQBnAGkAbgBhAGwARgBpAGwAZQBuAGEAbQBlAAAA"+
        "UQBNAFMAcABpAHIAYQBsADEAMQAwAC4AZABsAGwAAAA0AAgAAQBQAHIAbwBkAHUAYwB0AFYAZQByAHMAaQBvAG4AAAAwAC4AMAAuADAALgAwAAAAOAAIAAEAQQBzAHMA"+
        "ZQBtAGIAbAB5ACAAVgBlAHIAcwBpAG8AbgAAADAALgAwAC4AMAAuADAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AMABAAwAAACQOQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
}
#endif
