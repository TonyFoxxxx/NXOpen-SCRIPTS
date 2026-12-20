// NX_Spiral_Pocket — Спиральная обработка карманов · V1.11
// SCRIPT_VERSION: V1.11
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
    public int Mode,Entry; // auto, circle, rectangle, contour / helix, zigzag, axial, ramp on shape, open arc
    public bool Native,Inward,Progressive,ArcCenterStart;
    public SPShape Hole;
    public double FreeRadius,ArcDegrees,StartGap;
    public bool Open{get{return Entry==4;}}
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
        if(Open&&(Hole==null||!Native||Inward||!(FreeRadius>.001)||!(ArcDegrees>=1&&ArcDegrees<=180)||EntryR<.001))
            throw new Exception("Для входа по дуге нужны Outward, готовое круглое отверстие шире фрезы, положительный радиус и угол от 1° до 180°.");
        if(Entry!=2&&!Open&&(Angle<.1||Angle>45))throw new Exception("Задайте угол врезания от 0,1° до 45°.");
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
        Entry=c.Inward||c.Open?seed:(c.Pick??seed);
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
    public SPV LeadFrom;
    public SPCut Lead;
    void HoleLead(){
        SPV home=C.Hole.O,target=Q[0].P;
        SPV delta=target-home;double dist=delta.Len,r=C.EntryR;
        bool concentric=Kind==1&&(home-S.O).Len<=.002;
        SPV center;
        if(!concentric&&dist>r+.001){
            // A tangent from the entry circle to the original start. Leave the
            // complete cutting path intact, including its first pass.
            SPV u=delta.Unit();double k=r/dist;
            center=home;
            target=center+(u*k-u.Left()*(sense*Math.Sqrt(1-k*k)))*r;
            Q.Insert(0,new SPCut(target));
        }else center=target+Tangent(target,Q[1]).Left()*(sense*r);
        SPV ray=target-center;
        double angle=-sense*C.ArcDegrees*Math.PI/180;
        LeadFrom=center+ray*Math.Cos(angle)+ray.Left()*Math.Sin(angle);
        Lead=new SPCut(target,center,sense);
        Start=Entry=C.Pick??(C.ArcCenterStart?center:home);
        if(C.ArcCenterStart&&(Entry-center).Len>.0001)
            throw new Exception("Region Start Points и Start at Arc Center задают разные точки.");
        if((Entry-home).Len>C.FreeRadius+1e-8||S.Edges.Clearance(Entry)<guard)
            throw new Exception("Опускание фрезы выходит за пределы отверстия. Проверьте Region Start Points, Start at Arc Center и Blank Stock.");
        if((Entry-home).Len+C.StartGap>C.FreeRadius+.006)
            throw new Exception("В отверстии не хватает места для Minimum Clearance. Проверьте зазор в Open Area и диаметр отверстия.");
        double max=C.FreeRadius+EffectiveStep*(C.Progressive?.2:1);
        bool reach=true;
        Lead.Walk(LeadFrom,.0008,delegate(SPV v){if((v-home).Len>max+.001)reach=false;});
        if(!reach||(LeadFrom-home).Len>max||!S.Edges.Clear(Entry,LeadFrom,guard)||!ArcOK(LeadFrom,Lead))
            throw new Exception("Начало дуги не помещается у отверстия или пересекает границу. Уменьшите Radius или Arc Angle в Open Area.");
        if((target-center).Left().Unit().Dot(Tangent(target,Q[1]))*sense<.99999999)
            throw new Exception("Не удалось сопрячь дугу со спиралью по касательной.");
    }
    void SetEntry(){
        if(C.Open){HoleLead();return;}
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
    // d is the distance from the starting side, a the cutter radius.
    // A small pitch p on concentric tracks gives a first-order contact term
    // p*(1/a + 1/r). Use r=d+a/4 to avoid a zero first turn. For nonround
    // shapes d is normal offset, not instantaneous engagement or an IPW model.
    // Integrate 1/p exactly, invert monotonically, never exceed the old cap.
    double Turns(double width,double cap){
        double a=.5*C.D;
        return (width+(C.Progressive?a*Math.Log(1+4*width/a):0))/cap;
    }
    double Travel(double turns,double cap,double width){
        double lo=0,hi=width,whole=Turns(width,cap);
        if(turns<=0)return 0;
        if(turns>=whole)return width;
        if(!C.Progressive)return turns*cap;
        double u=C.Inward?whole-turns:turns;
        for(int k=0;k<48;k++){
            double mid=(lo+hi)*.5;
            if(Turns(mid,cap)<u)lo=mid;else hi=mid;
        }
        return C.Inward?width-(lo+hi)*.5:(lo+hi)*.5;
    }
    void Circle(){
        bool concentric=C.Open&&(C.Hole.O-S.O).Len<=.002;
        double r=S.B-C.Limit-Margin,p=C.Step,r0=concentric?C.FreeRadius:0,width=r-r0;
        if(width<.001)throw new Exception("Отверстие не оставляет места для спирали с этим инструментом и припуском.");
        double n=Turns(width,p);
        if(C.CenterHelix)Q[0]=new SPCut(S.O);else To(S.O);
        double end=n+Math.Min(.25,n*.5),blend=2*(end-n);
        if(end*Math.Max(60,Math.PI*Math.Sqrt((r+p)/.005))>250000)throw new Exception("Слишком много шагов для спирали.");
        int count=Math.Max(36,(int)Math.Ceiling(end*Math.Max(60,Math.PI*Math.Sqrt((r+p)/.005))));
        if(count>250000)throw new Exception("Слишком много шагов для спирали.");
        // With a manually placed helix, rotate the spiral so its first
        // chord is tangent to the joining arc at the true pocket centre.
        double phase=0;
        if(C.CenterHelix&&(S.O-Entry).Len>1e-7){
            SPV t=(S.O-Entry).Left()*sense;
            phase=Math.Atan2(t.Y,t.X)-sense*Tau*(end/count-end);
        }
        // Begin a quarter-turn into the opening's first pitch. Accelerate the
        // radial component from zero without adding a gap to the first pass.
        double lead=concentric?Math.Min(.25,n*.25):0;
        if(concentric)Q[0]=new SPCut(S.O+SPV.Ray(phase-sense*Tau*end)*(r0+Travel(lead,p,width)));
        for(int k=1;k<=count;k++){
            double t=end*k/count,b=Math.Max(0,t-end+blend);
            double progress=t<2*lead?lead+t*t/(4*lead):t-b*b/(2*blend);
            double rho=r0+Travel(progress,p,width);
            Line(S.O+SPV.Ray(phase+sense*Tau*(t-end))*rho);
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
        double turns=Turns(b,p);
        if(turns>24000)throw new Exception("Слишком много витков.");
        int n=Math.Max(2,(int)Math.Ceiling(turns));
        var pts=new L();var rad=new List<double>();pts.Add(S.O);rad.Add(0);
        double prev=0;
        for(int k=1;k<=n;k++){
            double y=C.Progressive?Travel(turns*k/n,p,b):k==1?(b-(n-2)*p)*.5:b-(n-k)*p,x=d+y,gap=b-y;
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
        double width=Grid.Max-start,turns=Turns(width,step);
        if(turns>501)throw new Exception("Слишком много контуров. Увеличьте шаг XY.");
        int n=(int)Math.Floor(turns);
        // Do not request a degenerate contour at the exact distance maximum.
        if(C.Progressive){n=Math.Max(0,(int)Math.Ceiling(turns-.0000001)-1);}
        if(n>500||((double)n+1)*Grid.Count>210000000)throw new Exception("Слишком много витков. Увеличьте шаг или выберите меньшую область.");
        var rows=new List<List<L>>();
        for(int i=0;i<=n;i++){
            double offset=C.Progressive?width-Travel(turns*(n+1-i)/(n+1),step,width):i*step;
            var row=Grid.Paths(start+offset,C.Climb!=C.Inward);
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
    public SPShape Opening(Op op){
        int count;IntPtr[] rows;
        UFSession.GetUFSession().Cambnd.AskBoundaries(op.Tag,CamGeomType.CamBlank,out count,out rows);
        if(count==0)return null;
        if(count!=1||rows==null||rows.Length!=1)
            throw new Exception("Blank Boundaries. Выберите только один закрытый круглый контур готового отверстия.");
        // Never allow a blank plane to redefine the part level or floor.
        var frame=Copy();var loops=new List<L>();
        try{
            frame.ReadRows(rows,loops,new HashSet<Tag>(),false,true);
            Topology(loops);
            var hole=new SPShape(loops);
            if(hole.Kind!=1)throw new Exception("Нужна окружность готового отверстия.");
            BodyTop=Math.Max(BodyTop,frame.BodyTop);
            return hole;
        }catch(Exception ex){throw new Exception("Вход через Blank Boundaries. "+ex.Message.Replace("Part Boundaries","Blank Boundaries"),ex);}
    }
    void ReadRows(IntPtr[] rows,List<L> loops,HashSet<Tag> bodies,bool old,bool blank){
        var uf=UFSession.GetUFSession();
        BoundaryZ=double.NaN;BodyTop=double.MinValue;DefinedPlanes=0;int index=0;
        foreach(IntPtr row in rows){
            UFCambnd.BoundaryData info;uf.Cambnd.AskBoundaryData(row,out info);
            if(blank&&info.material_side!=CamMaterialSide.CamMaterialSideOutRight)
                throw new Exception("Для готового отверстия укажите сторону Outside (материал снаружи).");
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
                if(blank&&!(edge!=null?edge.SolidEdgeType==Edge.EdgeType.Circular:entity is Arc))
                    throw new Exception("Для входа по дуге выберите окружность или цепочку круговых рёбер готового отверстия.");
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
        ReadRows(rows,loops,bodies,old,false);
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
        if(c.Hole==null&&n.EngageInitialClosedBuilder.EngRetType!=NcmPlanarEngRetBuilder.EngRetTypes.SameAsDefault)
            throw new Exception("В Non Cutting Moves оставьте один тип входа для всех уровней. Для первого входа выберите Same as Default.");
        var e=n.EngageClosedAreaBuilder;
        if(c.Hole!=null){
            if(c.Inward)throw new Exception("Для входа через отверстие Blank Boundaries выберите Pattern Direction → Outward.");
            if(n.EngageInitialOpenBuilder.EngRetType!=NcmPlanarEngRetBuilder.EngRetTypes.SameAsDefault)
                throw new Exception("Initial Open Area → Same as Default. Вход по дуге применяется на каждом уровне.");
            e=n.EngageOpenAreaBuilder;
            if(e.EngRetType!=NcmPlanarEngRetBuilder.EngRetTypes.Arc)
                throw new Exception("Для готового отверстия в Blank Boundaries выберите Non Cutting Moves → Engage → Open Area → Arc.");
            c.Entry=4;c.EntryR=Length(e.RadiusBuilder,c.D,"Open Area → Radius");
            c.ArcDegrees=e.ArcAngle;c.ArcCenterStart=e.StartAtArcCenter;
            double gap=e.MinimumClearance==NcmPlanarEngRetBuilder.MinClearanceTypes.None?0:Length(e.MinClearanceBuilder,c.D,"Minimum Clearance");
            if(!Valid(gap)||gap<0)throw new Exception("Проверьте Minimum Clearance в Open Area.");
            c.StartGap=gap;
            if(Math.Abs(e.RampAngle)>.000001||Math.Abs(e.SwingAngle)>.000001)
                throw new Exception("Для горизонтальной дуги Open Area задайте нулевые Ramp Angle и Swing Angle.");
        }else if(e.EngRetType==NcmPlanarEngRetBuilder.EngRetTypes.Helical){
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
        c.Hole=frame.Opening(op);
        foreach(CamGeomType type in new[]{CamGeomType.CamCheck,CamGeomType.CamTrim}){
            int count;IntPtr[] rows;UFSession.GetUFSession().Cambnd.AskBoundaries(op.Tag,type,out count,out rows);
            if(count!=0)throw new Exception("Для SPIRAL_POCKET задавайте карман и островки в Part Boundaries. Отдельные Check и Trim Boundaries не поддерживаются. Обнаружено "+type+".");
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
            c.Progressive=SPJob.PitchSwitch(op)&&b.CutPattern.CutPattern==CutPatternBuilder.Types.FollowPeriphery&&b.IslandCleanup;
            if(step.StepoverType==StepoverBuilder.StepoverTypes.PercentToolFlat){
                job.Percent=true;c.Step=c.D*step.PercentToolFlatBuilder.Value/100;
            }else if(step.StepoverType==StepoverBuilder.StepoverTypes.Constant)c.Step=Length(step.DistanceBuilder,c.D,"Stepover");
            else throw new Exception("Для Stepover выберите Constant или % Tool Flat.");
            Levels(b.CutLevel,c,frame);
            var corner=cut.CornerControl;
            if(corner.SmoothingOption!=CornerControlBuilder.SmoothingOptions.None)c.Blend=Length(corner.FilletingRadius,c.D,"Corner Control");
            if(c.Hole!=null){
                var bs=b.BlankBoundary.BoundaryList.FindItem(0);
                if(bs==null||bs.ToolSide!=BoundarySet.ToolSideTypes.OutsideOrRight||bs.CustomOffset)
                    throw new Exception("Для Blank Boundaries выберите Outside без дополнительного смещения контура.");
                double stock=cut.BlankStock.Value;
                if(!Valid(stock)||stock<0)throw new Exception("Blank Stock должен быть неотрицательным.");
                c.FreeRadius=c.Hole.Edges.Clearance(c.Hole.O)-c.D*.5-stock-.005;
                if(!(c.FreeRadius>.001))throw new Exception("С учётом Blank Stock и зазора фреза не проходит в отверстие Blank Boundaries.");
                if(shape.Edges.Clearance(c.Hole.O)<c.Hole.B+c.Side+.002)
                    throw new Exception("Отверстие Blank Boundaries выходит за пределы кармана или пересекает островок либо припуск.");
            }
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
    public SPCut XY;public double Z,Feed;public CamPathMotionType Kind;public bool Helix;public double Revolutions=.5;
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
        // Do not rely on the viewer to tessellate a 180 degree helical event.
        // Limit sag even if every event is displayed as a single straight chord.
        // The analytic helix remains exact. Avoid very short arc blocks on
        // normal entries. For small radii allow for posts that linearize them.
        double sag=c.EntryR>=1.8?.003:.001;
        double span=Math.Acos(Math.Max(0,1-sag/c.EntryR));
        int per=4*(int)Math.Ceiling(Math.Max(12,Math.PI/(4*span)));
        if(n*per>320000-Moves.Count)throw new Exception("Слишком много движений винтового входа. Проверьте диаметр, угол и шаг Z.");
        int steps=per*(int)n;SPV axis=from-center;
        for(int k=1;k<=steps;k++){
            SPV u=SPV.Ray(dir*2*Math.PI*(k%per)/per);
            SPV end=k%per==0?from:center+axis*u.X+axis.Left()*u.Y;
            Push(new SPCut(end,center,dir),z+drop*(steps-k)/steps,c.Plunge,CamPathMotionType.Engage,true);
            Moves[Moves.Count-1].Revolutions=1.0/per;
        }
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
            if(c.Open){
                // The declared opening must already exist down to every cut level.
                // No rapid below stock. Any extension and the arc use Engage feed.
                Line(from,z,c.Plunge,CamPathMotionType.Engage);
                if((Plan.LeadFrom-from).Len>1e-7)Line(Plan.LeadFrom,z,c.Plunge,CamPathMotionType.Engage);
                Push(Plan.Lead,z,c.Plunge,CamPathMotionType.Engage,false);
            }else if(c.CenterHelix||(c.Inward&&c.Entry==0)){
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
    public static bool PitchSwitch(Op o){return PlanarVersion(o)==4;}
    public static bool Native(Op o){return PlanarVersion(o)==3||PitchSwitch(o);}
    public static bool Ours(Op o){int v=PlanarVersion(o);return v==2||v==3||v==4||Legacy(o);}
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
            throw new Exception("Это операция из старого шаблона без настроек. Создайте SPIRAL_POCKET из QM_SPIRAL V1.11 и укажите параметры в NX.");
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
                        arc_radius=r,tolerance=ArcTolerance,times=m.Revolutions,feed_value=m.Feed,feed_unit=unit,type=type,material_side=UFPath.Side.SideUndefined,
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
                        if(m.Helix){var h=(PathHelixMotion)a;h.NumberOfRevolutions=m.Revolutions;path.AppendHelixMotion(h);}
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
                        if(m.Helix&&Math.Abs(((PathHelixMotion)data).NumberOfRevolutions-m.Revolutions)>1e-7)
                            throw new Exception("NX изменил угол винтового участка.");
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
        if(c.Progressive)t.AppendLine("Черновой режим · Нарастающий шаг XY");
        if(c.Open)t.AppendLine("Blank Boundaries · Вход по дуге R"+c.EntryR+" · "+c.ArcDegrees+"°");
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
        if(Native(op))throw new Exception("Параметры V1.11 задаются в самой операции NX.");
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
    public const string SCRIPT_VERSION="V1.11";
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
                    "Spiral Pocket "+SCRIPT_VERSION+" | "+target.Name+(job.Plan.C.Progressive?" | Progressive XY":" | Standard XY")+(job.Plan.C.Open?" | Open Arc":"")+" | Layers "+job.Plan.C.Levels+" | Moves "+job.Moves.Count:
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
            UFSession.GetUFSession().Ui.SetStatus("Spiral Pocket "+SCRIPT_VERSION+" | Create Operation > QM_SPIRAL > SPIRAL_POCKET | Follow Periphery | Island Cleanup = Progressive XY");
        }catch(Exception e){Message("Подключение или работа в NX"+Environment.NewLine+Details(e),true);}
    }
    public static int GetUnloadOption(string arg){return (int)Session.LibraryUnloadOption.Immediately;}
#endif
}

#if !SPIRAL_MODULE
// Install the journal payload separately from the user's CAM part and Siemens files.
internal static class SPInstall {
    internal const string Variable="QM_SPIRAL_PLANAR",LegacyVariable="QM_SPIRAL_POCKET",LibraryName="QMSpiral111.dll";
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
                // Dedicated template only. Old templates defaulted to true.
                builder.IslandCleanup=false;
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
                var arc=builder.NonCuttingBuilder.EngageOpenAreaBuilder;
                arc.EngRetType=NcmPlanarEngRetBuilder.EngRetTypes.Arc;
                arc.RadiusBuilder.Intent=ParamValueIntent.ToolDep;
                arc.RadiusBuilder.Value=20;arc.ArcAngle=90;
                arc.MinimumClearance=NcmPlanarEngRetBuilder.MinClearanceTypes.None;
                arc.MinClearanceBuilder.Intent=ParamValueIntent.PartUnits;
                arc.MinClearanceBuilder.Value=0;
                builder.PostToolPathExit=Variable;builder.Commit();
            }finally{builder.Destroy();}
            UFSession.GetUFSession().Param.Set2dValue(operation.Tag,109,new double[]{.001,.001});
            operation.SetUserAttribute("QM_SPIRAL",-1,4,Update.Option.Now);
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
        if(Active(s)&&string.IsNullOrEmpty(prior))throw new Exception("В этой сессии уже подключён другой QM_SPIRAL. Сохраните работу, перезапустите NX и запустите журнал V1.11 до создания операции.");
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
    internal const string Hash="AFA0416AE366F3722BEDB8E83EBCF00A16C45AEC5B78458B2668E2A7622530C2";
    internal const string Data=
        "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"+
        "AntLAAAEfCIAAAQoRQAAChISKEkAAAYTExEPLBwCe0sAAAR8IgAABChBAAAKLQoRESgPAAAKZRMSERIRDDQMERITDBEQEw0RExMOERAXWBMQERARC28nAAAKPz3///8R"+
        "DCP////////vfzMLcoUXAHBzEAAACnoRCxENbygAAAoRDihKAAAGExQRCxENb1wAAAoRDywbAntRAAAEFhEUFm8gAAAKcyQAAAZvRgAACisOAhEUFm8gAAAKKD4AAAYC"+
        "JXtNAAAEF1h9TQAABAIRFBEKFv4CKEgAAAYRDywTAgJ7UQAABG8+AAAKF1l9WwAABBEKExUWExY46AAAABUTFxUTGAcjmpmZmZmZCUBaI3sUrkfheoQ/WBMZFhMaK1gR"+
        "BREVEQlYb1sAAAoRGm8oAAAKExsRGygjAAAGERQoIwAABlojAAAAAAAAAAAxIxEbAigzAAAGEhwoSQAABhMdERwRGTQMERwTGREaExcRHRMYERoXWBMaERoRBREVEQlY"+
        "b1sAAApvJwAACjKTERcWMmgRBREVEQlYb1sAAAoRF28oAAAKERgoSgAABhMeAhEUER4HKEwAAAYTHxEfLDsCER8XKEgAAAYRFREJWBMVEQURFW9bAAAKERdvXAAAChEe"+
        "ExQXExYRFREJWBYyDBEVEQlYEQQ+BP///xEWLB8RFRYwDQJ7SwAABHshAAAELA0CERQRFRb+AihIAAAGEQtvJwAAChY9P/3//xEKEQlYEwoRChYyCREKEQQ+Gv3//wJ7"+
        "SwAABHsgAAAELRwCe0sAAAR7DQAABCMAAAAAAAAAADYGAihNAAAGAntRAAAEbz4AAAoXPmoBAAACI/p+arx0k2g/KEAAAAZzFwAABhMgAntUAAAEESACe1kAAAQj/Knx"+
        "0k1iYD9YAntLAAAEewMAAAQjAAAAAAAA4D9aI/p+arx0k2g/WW8wAAAGEyECe0sAAAR7AwAABCMAAAAAAADgP1oj+n5qvHSTaD9ZEyIRIW8hAAAKEyY4ywAAABImKCIA"+
        "AAoTIxYTJAJ7UQAABG8+AAAKF1kTJStcAntRAAAEESVvPwAACns7AAAELUICe1EAAAQRJRdZbz8AAAp7OQAABAJ7UQAABBElbz8AAAp7OQAABHMTAAAGEycSJxEjKBQA"+
        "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"+
        "EQkXB3sGAAAEjCsAAAGiEQkYclxSAHCiEQkZB28QAAAGjDQAAAGiEQkacn5SAHCiEQkbAnt6AAAEfFcAAARyhC0AcCgKAAAKohEJHHKcUgBwohEJHQd8BAAABHKELQBw"+
        "KAoAAAqiEQkecrRSAHCiEQkoTwAACm9wAQAKJgYcjQIAAAETChEKFnK4UgBwohEKFwd7BwAABIwrAAABohEKGHLeUgBwohEKGQd7CAAABIwrAAABohEKGnICUwBwohEK"+
        "Gwd7IQAABC0HcjJTAHArBXJEUwBwohEKKE8AAApvcAEACiYCe3oAAAR7TAAABBcubQYbjQIAAAETCxELFnJUUwBwohELFwd7DQAABIwrAAABohELGHI8UABwohELGQd7"+
        "IAAABC0HcmRTAHArBXJ6UwBwohELGgJ7egAABHtQAAAEFjAHcuspAHArBXKWUwBwohELKE8AAApvcAEACiYGG40CAAABEwwRDBYajSwAAAETDRENFnLWUwBwohENF3L2"+
        "UwBwohENGHIaVABwohENGXJEVABwohENB3sTAAAEmqIRDBdycFQAcKIRDBgCe3oAAAR7UgAABIwCAAACohEMGXKKVABwohEMGgd8IgAABChBAAAKLQdymlQAcCsFcqRU"+
        "AHCiEQwoTwAACm9wAQAKJgd7FAAABCwbBgd7FQAABC0HcsRUAHArBXL6VABwb3ABAAomB3sWAAAELAwGcipVAHBvcAEACiYHbw0AAAYsTwYbjQIAAAETDhEOFnJyVQBw"+
        "ohEOFwd7DgAABIwrAAABohEOGHK2VQBwohEOGQd7GgAABIwrAAABohEOGnK+VQBwohEOKE8AAApvcAEACiYHbw4AAAYsXgYbjQIAAAETDxEPFnLCVQBwohEPFyMAAAAA"+
        "AAAAQAd7DgAABFqMKwAAAaIRDxhy0FUAcKIRDxkHew8AAASMKwAAAaIRDxpy9lUAcKIRDyhPAAAKb3ABAAomOPAAAAAHexMAAAQZM1QGG40CAAABExAREBZyMFYAcKIR"+
        "EBcHew8AAASMKwAAAaIREBhyblYAcKIREBkHexAAAASMKwAAAaIREBpyolYAcKIREChPAAAKb3ABAAomOJMAAAAHexMAAAQYO4cAAAAGHI0CAAABExERERYHexMAAAQs"+
        "F3KqVgBwB3sQAAAEjCsAAAEocQEACisVcsJWAHAHew4AAASMKwAAAShxAQAKohERF3LeVgBwohERGAd7DwAABIwrAAABohERGXICVwBwohERGgd7EQAABIwrAAABohER"+
        "G3K+VQBwohERKE8AAApvcAEACiYGHY0CAAABExIREhZyIlcAcKIREhcHewwAAASMKwAAAaIREhhyKFcAcKIREhkHewoAAASMKwAAAaIREhpySlcAcKIREhsHewsAAASM"+
        "KwAAAaIREhxyelcAcKIREihPAAAKb3ABAAomAywkBnKKVwBwI/yp8dJNYlA/jCsAAAFy7lcAcChKAAAKb3ABAAomBnL4VwBwb3ABAAomBnLBWABwb3IBAAomBm9zAQAK"+
        "KgAAABMwBgAZAQAASAAAEQModwAABiwLcqZZAHBzEAAACnoCe3oAAAR7SwAABAoofgAACgtziwAABgwIBn2DAAAECAModAAABi0LEgP+FRUAABsJKwYCe34AAAR9hAAA"+
        "BAgCe38AAAR9hQAABAgDb4oAAAYHb38AAAoDb2EAAAogqA8AABZvdAEACgdvfwAACgNvYQAACiClDwAABnsMAAAEb3UBAAoHb38AAAoDb2EAAAogrQ8AABdvdAEACgdv"+
        "fwAACgNvYQAACiCsDwAABnsMAAAEb3UBAAoHb38AAAoDb2EAAAogrw8AABdvdAEACgdvfwAACgNvYQAACh9tGI0rAAABEwQRBBYj/Knx0k1iUD+hEQQXI/yp8dJNYlA/"+
        "oREEb3YBAAoqAAAAGzAFAJwCAABJAAARKHcBAAoKAnt0AAAEb24AAAoLAnt6AAAEe0sAAAQMAnt9AAAEb/0AAAosHQZveAEACm95AQAKb2EAAAoCe3QAAARvYQAACi4L"+
        "cgJaAHBzEAAACnoCe3gAAAQIKG4AAAYDKHgAAAYtC3IkWgBwcxAAAAp6AgNvBAEACn17AAAEAnJUWgBwAnt7AAAEKBEAAAp9gAAABAYELQMWKwEXfsAAAARytlUAcAJ7"+
        "ewAABCgLAAAKb3oBAAoNAxMEBxEEb3sBAAosC3JqWgBwcxAAAAp6EQQoeAAABixoEQQZb58AAApvYQAACgJ7eAAABG9hAAAKM04RBBhvnwAACm9hAAAKAnt3AAAEb2EA"+
        "AAozNBEEFm+fAAAKb2EAAAoCe3UAAARvYQAACjMaEQQXb58AAApvYQAACgJ7dgAABG9hAAAKLgty2FoAcHMQAAAKehEEKHQAAAYtNwdv1QAAChEEb9YAAAoTBREFb9cA"+
        "AApy3DoAcCjYAAAKLAtyOlsAcHMQAAAKet4IEQVvdwAACtwCEQQogwAABhEEKHQAAAYsDhEEdHsAAAFvfAEACisfEQRvfQEACiwWBxeNOwAAARMJEQkWEQSiEQlvfgEA"+
        "CgQsEQYJFG9/AQAKEQQTCN28AAAAAnKuWwBwfYAAAAQHF407AAABEwoRChYRBKIRCm+AAQAKEQRvfQEACiwUBxEEb3sBAAotChEEb4EBAAoYMwtywFsAcHMQAAAKegJy"+
        "9lsAcH2AAAAEAhEEKIEAAAYCchZcAHB9gAAABBEEEwjeTxMGAnI8XABwfYEAAAQGCRRvggEACgYJFG9/AQAKAnKUXABwfYEAAATeIxMHcrxcAHAYjR8AAAETCxELFhEG"+
        "ohELFxEHohELc4MBAAp6/hoRCCpBTAAAAgAAAGMBAAAgAAAAgwEAAAgAAAAAAAAAAAAAAFcCAAAdAAAAdAIAACMAAAAfAAABAAAAALcAAACTAQAASgIAAE8AAAAfAAAB"+
        "ogJzhAEACn19AAAEAnIAXQBwfYAAAAQCcuspAHB9gQAABAIoEgAACipOAiwOAnIiXQBwGRVvAgEACioWKgAAABMwAwBMAAAAAQAAEQJyPl0AcAMoEQAAChVvhQEACgoG"+
        "KA4AAAotGQYoDQAACi0RBigPAAAKIwAAAACAhC5BNhZyTF0AcANySxkAcCgLAAAKcxAAAAp6BioTMAMAMwAAAAgAABECcj5dAHADKBEAAAoVbwMBAAoKBhYyBAYEMRZy"+
        "TF0AcANySxkAcCgLAAAKcxAAAAp6BioAEzAEAC4CAABKAAARAiiGAAAGLA8CcnRdAHAXKIgAAAYXLgtyhF0AcHMQAAAKenOLAAAGCgZzEgAABiUMfYMAAAQICwcDIOgD"+
        "AAAobAAABn0DAAAEBwJyK14AcBkoiAAABn0SAAAEBwJyNV4AcBgoiAAABn0TAAAEBwJyQV4AcBcoiAAABhb+An0fAAAEBwJyTV4AcBcoiAAABhb+An0gAAAEBwJyWV4A"+
        "cBcoiAAABhb+An0hAAAEBgJyZ14AcBcoiAAABhb+An2FAAAEBwJyb14AcCiHAAAGBnuFAAAELQsjAAAAAAAA8D8rEAd7AwAABCMAAAAAAABZQFtafQQAAAQHAnJ5XgBw"+
        "KIcAAAZ9BQAABAcCcoVeAHAohwAABn0GAAAEBwJyi14AcCiHAAAGfQgAAAQHAnKZXgBwKIcAAAZ9BwAABAcCcqNeAHAohwAABn0KAAAEBwJyrV4AcCiHAAAGfQsAAAQH"+
        "AnLtSQBwKIcAAAZ9DAAABAcCcrteAHAohwAABn0JAAAEBwJyxV4AcCiHAAAGfQ0AAAQHAnLRXgBwKIcAAAZ9DwAABAcCct1eAHAohwAABn0OAAAEBwJy4V4AcCiHAAAG"+
        "fRAAAAQHAnLpXgBwKIcAAAZ9EQAABAJy714AcBcoiAAABhYxJgcCcv1eAHAohwAABgJyAV8AcCiHAAAGcwEAAAZzzgAACn0iAAAEAnIFXwBwFyiIAAAGFjEWBgJyG18A"+
        "cCiHAAAGc30AAAp9hAAABAYqHgIoEgAACipqAnvVAAAEcj5dAHADKBEAAAoVBBZvhgEACipqAnvVAAAEcj5dAHADKBEAAAoVBBZvhwEACioTMAQATAIAAEsAABFz7QAA"+
        "Bg0JA33VAAAEAnuDAAAECgn+Bu4AAAZziAEACgsJ/gbvAAAGc4kBAAoMB3IrXgBwBnsSAAAEb4oBAAoHcjVeAHAGexMAAARvigEACgdyQV4AcAZ7HwAABC0DFisBF2+K"+
        "AQAKB3JNXgBwBnsgAAAELQMWKwEXb4oBAAoHclleAHAGeyEAAAQtAxYrARdvigEACgdyZ14AcAJ7hQAABC0DFisBF2+KAQAKCHJvXgBwAnuFAAAELQgGewQAAAQrFyMA"+
        "AAAAAABZQAZ7BAAABFoGewMAAARbb4sBAAoIcnleAHAGewUAAARviwEACghyhV4AcAZ7BgAABG+LAQAKCHKLXgBwBnsIAAAEb4sBAAoIcpleAHAGewcAAARviwEACghy"+
        "o14AcAZ7CgAABG+LAQAKCHKtXgBwBnsLAAAEb4sBAAoIcu1JAHAGewwAAARviwEACghyu14AcAZ7CQAABG+LAQAKCHLFXgBwBnsNAAAEb4sBAAoIctFeAHAGew8AAARv"+
        "iwEACghy3V4AcAZ7DgAABG+LAQAKCHLhXgBwBnsQAAAEb4sBAAoIculeAHAGexEAAARviwEACgdy714AcAZ8IgAABChBAAAKLQMWKwEXb4oBAAoIcv1eAHAGfCIAAAQo"+
        "QgAACnsBAAAEb4sBAAoIcgFfAHAGfCIAAAQoQgAACnsCAAAEb4sBAAoHcgVfAHACfIQAAAQolgAACi0DFisBF2+KAQAKCHIbXwBwAnyEAAAEKJ0AAApviwEACgdydF0A"+
        "cBdvigEACioeAigSAAAKKi4CAx5iYAQfEGJgKgMwBQCjAAAAAAAAAAJzjQEACn2XAAAEAnOOAQAKfZgAAAQCc48BAAp9mQAABAJzkAEACn2aAAAEAnORAQAKfZsAAAQC"+
        "F32lAAAEAnLrKQBwfacAAAQCcuspAHB9qwAABAIoEgAACgIUKKkAAAZ9ngAABAIDfaoAAAQCAyiSAQAKKJIBAAoEKJMBAApyJ18AcHItXwBwb5EAAApyLV8AcHInXwBw"+
        "b5EAAAp9qQAABCo+AwRzqwAABgIoyQAABiYqABMwBwA5AgAATAAAEQIfHo0sAAABCgYWcqxPAHCiBhcDogYYKJIBAAqiBhkCe5QAAAQtB3LrKQBwK3gbjSwAAAELBxZy"+
        "MV8AcKIHFwJ7lAAABHxoAAAEcoQtAHAoCgAACqIHGHI/XwBwogcZAnyTAAAEKJQBAAotB3KaVABwKyQCe5QAAAQCfJMAAAQolQEACm9UAAAGDBIC/hYCAAACb3MBAAqi"+
        "BxookgEACqIHKHwAAAqiBhpyX18AcKIGGwIfDSixAAAGLA8CHw0osQAABm8EAQAKKwVydV8AcKIGHHKLXwBwogYdAh8OKLEAAAZvBAEACqIGHiiSAQAKogYfCXKnXwBw"+
        "ogYfCgJ7mAAABB8fb5YBAAqiBh8LcrlfAHCiBh8MAnuYAAAEHyBvlgEACqIGHw1y1V8AcKIGHw4Ce5gAAAQfHm+WAQAKogYfDwJ7mQAABB8Rb5cBAAosB3KiVgBwKwVy"+
        "618AcKIGHxBy818AcKIGHxECe5gAAAQfIW+WAQAKogYfEiiSAQAKogYfExmNLAAAAQ0JFnIHYABwogkXchlgAHCiCRhyLWAAcKIJAnuZAAAEHxNvlwEACpqiBh8Uckdg"+
        "AHCiBh8VAnuYAAAEHyVvlgEACqIGHxZyZ2AAcKIGHxcCe5gAAAQfJm+WAQAKogYfGHKBYABwogYfGQJ7mAAABB8nb5YBAAqiBh8acp1gAHCiBh8bAnuYAAAEHyhvlgEA"+
        "CqIGHxwokgEACqIGHx0EKNQAAAaiBih8AAAKfasAAAQqAAAAEzAEABcDAABNAAARAnONAQAKfZcAAAQCc44BAAp9mAAABAJzjwEACn2ZAAAEAnOQAQAKfZoAAAQCc5EB"+
        "AAp9mwAABAIXfaUAAAQCcuspAHB9pwAABAJy6ykAcH2rAAAEAigSAAAKBCh4AAAGLQtyJFoAcHMQAAAKegQodwAABiwLcrtgAHBzEAAACnoCBH2PAAAEAgV9kAAABAIE"+
        "KHQAAAZ9kQAABAIDfY4AAAQCFCipAAAGfZ4AAAQCHwsWKLAAAAYCHwwXKLAAAAYCHw0YKLAAAAYCHw4ZKLAAAAYCKMIAAAYCe48AAAQohgAABjkvAgAAAnuPAAAEAh8O"+
        "KLEAAAZ0GwAAASiJAAAGCgZ7gwAABAsCB3shAAAEfaUAAAQCe5kAAAQfDwd7EgAABG+YAQAKAnuZAAAEHxAHex8AAAQtAxcrARZvmAEACgJ7mQAABB8RBnuFAAAELQMX"+
        "KwEWb5gBAAoCe5kAAAQfEgd7IAAABC0DFisBF2+YAQAKAnuZAAAEHxMHexMAAARvmAEACh8OjSsAAAETBBEEFgZ7hQAABC0IB3sEAAAEKxcjAAAAAAAAWUAHewQAAARa"+
        "B3sDAAAEW6ERBBcHewUAAAShEQQYB3sGAAAEoREEGQd7DQAABKERBBoHewkAAAShEQQbB3sHAAAEoREEHAd7CAAABKERBB0Hew4AAAShEQQeB3sPAAAEoREEHwkHexAA"+
        "AAShEQQfCgd7EQAABKERBB8LB3sMAAAEoREEHwwHewoAAAShEQQfDQd7CwAABKERBAwWDSsbAnuYAAAEHx4JWAgJmSivAAAGb5kBAAoJF1gNCQiOaTLfB3sTAAAELA4C"+
        "e5gAAAQfJW+aAQAKJgd7EwAABBgzDgJ7mAAABB8mb5oBAAomB3sTAAAEFy4OAnuYAAAEHydvmgEACiYCe5EAAAQsKgZ8hAAABCiWAAAKLB0Ce5gAAAQfLAZ8hAAABCgF"+
        "AQAKKK8AAAZvmQEACgd8IgAABChBAAAKLCwCAnuUAAAEB3wiAAAEKEUAAAoCe5QAAAR7aAAABG9WAAAGc5sBAAp9kwAABCpKDwBy92AAcCicAQAKKJ0BAAoqAAATMAQA"+
        "aAAAAE4AABECe48AAAQEb58AAAoKBi0LchVhAHBzEAAACnoDHw4zIAZ1GwAAASwNBnQbAAABKG0AAAYtC3JdYQBwcxAAAAp6AnuaAAAEA3OeAQAKCwcGb58BAAoHb6AB"+
        "AAoCe5kAAAQDFm+YAQAKKr4Ce5oAAAQDb6EBAAoCe5kAAAQDb6IBAAotAxYrDAJ7mQAABANvlwEACm+jAQAKKpoDfokAAAQoCwEACiwLcpFhAHBzEAAACnoCe5sAAAQD"+
        "b6QBAAoDKkICe6MAAAQDbFooKwAACmkqegJ7lwAABANvpQEACgQFKKYBAAp+iQAABCiRAAAGKlICe5cAAAQDb6UBAAoEKI8AAAYmKhMwAwArAAAATwAAESCQAAAAc6cB"+
        "AAoKAnuXAAAEA2+lAQAKBgZvqAEACiiQAAAGJgZvcwEACioAEzAMALcAAABQAAARBHLVYQBwKKkBAAotAxYrBSAAAgAABAUgAAAAUA4IYAIOBCizAAAGAg4FKLMAAAYC"+
        "DgYoswAABgIOByizAAAGAnudAAAEAyimAQAKAnueAAAEfokAAAQojgAABgoGfokAAAQoCwEACiwbct9hAHADjDQAAAFySxkAcChKAAAKcxAAAAp6AxYxDQJ7lwAABAMG"+
        "b6oBAAoGHzAOCS0IAnufAAAEKwYCe6AAAAQXKKYBAAookQAABiYqAAMwCgAaAAAAAAAAAAIWcgtiAHAOBAMEBR8UIIAAAAAWKLcAAAYqAAADMAoAHQAAAAAAAAACFnIL"+
        "YgBwBQMEIKYBAAAfHiCAAAAAFyi3AAAGKgAAAAMwCwAkAAAAAAAAAAIDchliAHAOBQQFDgQfIiAAAAEAAxwuAxYrARdgFii3AAAGKgMwCgBQAAAAAAAAAAIEBQ4EDgUo"+
        "uAAABgJ7mAAABANvqwEACi0OAnuYAAAEAw4Gb5kBAAoCA3LVYQBwAnuYAAAEA2+WAQAKBAUfFVgOBB8bIIAAAQAWKLcAAAYqGzAKAGUBAABRAAARAgQFDgQOBSi4AAAG"+
        "AgNyJ2IAcHLrKQBwBAUfFFgOBCD6AAAAIAMCIQAWKLcAAAYCe5oAAAQDb6wBAAo5lwAAAAJ7mgAABANvoQEACm+tAQAKDStqEgMorgEACgoGLAgGbwQBAAorBXI5YgBw"+
        "CwMfDjMvcmdiAHAGdBsAAAEg6AMAAChsAAAGEwQSBHIjAABwKAoAAApya2IAcAcokwEACgsCe5cAAAQDb6UBAAogQwEAAH6JAAAEByiSAAAGJhIDKK8BAAotjd5IEgP+"+
        "FiQAABtvJQAACtwOBhMFFhMGKykRBREGmgwCe5cAAAQDb6UBAAogQwEAAH6JAAAECCiSAAAGJhEGF1gTBhEGEQWOaTLPAnuZAAAEA2+iAQAKLQ0Ce5kAAAQDFm+YAQAK"+
        "AgMgTgEAAAJ7mQAABANvlwEACii0AAAGJgIDIGABAAACDgQg+gAAACg6AAAKKLMAAAYotAAABiYqAAAAARAAAAIAUgB3yQAOAAAAABswEACfCgAAUgAAEQIWfaQAAAQC"+
        "e5cAAARvsAEACgJ7nQAABH7AAAAEKI8AAAYmEgD+FRYAAAISANAWAAACKLEBAAoosgEACn27AAAEAnucAAAEFyiWAAAGEgAolwAABi0LcnNiAHBzEAAACnoSAHy9AAAE"+
        "e7AAAAQSAHy9AAAEe64AAARZCxIAfL0AAAR7sQAABBIAfL0AAAR7rwAABFkMAnudAAAEKJwAAAYNAiMAAAAAAADwPwkfWCieAAAGbCMAAAAAAABYQFsoFAAACgcfGlls"+
        "IwAAAAAAQJBAWwgfOllsIwAAAAAAIIZAWygTAAAKKBMAAAp9owAABN4OAnudAAAECSidAAAGJtwSBBYWAgJ7qQAABCwHIFwDAAArBSAQBAAAKLMAAAYCAnupAAAELAcg"+
        "DgIAACsFIMQCAAAoswAABnPRAAAGgRQAAAISBCCAAMiAFhYomAAABiYSBHuwAAAEEgR7rgAABFkTBRIEe7EAAAQSBHuvAAAEWRMGAnudAAAEfokAAAQSAHy9AAAEe64A"+
        "AAQHEQVZGFtYEgB8vQAABHuvAAAECBEGWRhbWBEFEQYaKJkAAAYmAgICHw8oswAABmUWFhYgkAEAABYWFhcWFhsWcq9iAHAonwAABiiyAAAGfZ8AAAQCAgIfEyizAAAG"+
        "ZRYWFiBYAgAAFhYWFxYWGxZyr2IAcCifAAAGKLIAAAZ9oAAABAICIP8AAAAg/wAAACD/AAAAKKoAAAYooAAABiiyAAAGfaEAAAQCAiDuAAAAIPQAAAAg+AAAACiqAAAG"+
        "KKAAAAYosgAABn2iAAAEAnupAAAEOacAAAACe50AAAQCe6oAAAQojwAABiYCH1py1WEAcHLrKQBwHxIfECA4AwAAILsBAAAgRAghABYotwAABgIfWiDFAAAAIP//AAAC"+
        "e6kAAARvswEAChdYKDoAAAootAAABiYCH1oCe6kAAAQotQAABgIfWx8SINsBAAAg1AAAAHLBYgBwKLoAAAYCGCCgAgAAINsBAAAgqgAAAHLfYgBwKLoAAAYCF32kAAAE"+
        "KgIfEx8Ncu9iAHAouQAABgJ7kQAABCwvAh8sHxIfJx9mch1jAHBy6ykAcCi7AAAGAhkgggAAAB81H2hyFFEAcCi6AAAGKzUCHywfEh8nINgAAAByM2MAcAJ7lAAABHto"+
        "AAAEKK8AAAYouwAABgIfLCDPAAAAFyi0AAAGJgJ7kAAABCwnAnuRAAAELR8CIPYAAAAfOyDaAAAAAnuPAAAEbwQBAAoouAAABisYAhog9gAAAB81INoAAAByW2MAcCi6"+
        "AAAGAh8LHxIfWSDYAAAAcnljAHAWjSwAAAEovAAABgIfDCD2AAAAH1kg2gAAAHKNYwBwFo0sAAABKLwAAAYCHw0fEiCPAAAAINgAAABymWMAcBaNLAAAASi8AAAGAh8O"+
        "IPYAAAAgjwAAACDaAAAAcrljAHAWjSwAAAEovAAABgIfEyDLAAAAcsVjAHAouQAABgIfDx8SIOsAAAAg2AAAAHLhYwBwGo0sAAABEwoRChZyDWQAcKIRChdyN2QAcKIR"+
        "ChhyVWQAcKIRChlyhWQAcKIRCii8AAAGAh8QIPYAAAAg6wAAACDaAAAAcrVkAHAYjSwAAAETCxELFnJmUABwohELF3JSUABwohELKLwAAAYCHx4fEiAhAQAAH2Zyz2QA"+
        "cHLdZABwKLsAAAYCHxEgggAAACAhAQAAH2hy42QAcBiNLAAAARMMEQwWcutfAHCiEQwXcvNkAHCiEQwovAAABgIfHyD2AAAAICEBAAAfaHL5ZABwcuspAHAouwAABgIf"+
        "ICBoAQAAICEBAAAfaHIRZQBwciVlAHAouwAABgIfIR8SIFgBAAAfZnIpZQBwcj9lAHAouwAABgIfEiCCAAAAIFgBAAAgkgAAAHJDZQBwGI0sAAABEw0RDRZyWWUAcKIR"+
        "DRdyb2UAcKIRDSi8AAAGAh8iIB4BAAAgWAEAACCyAAAAcotlAHBys2UAcCi7AAAGAh8jHxIgjwEAAB9mcrllAHByz2UAcCi7AAAGAh8kIIIAAAAgjwEAAB9octNlAHBy"+
        "z2UAcCi7AAAGAh8VchliAHBy42UAcCD2AAAAIJ4BAAAg3AAAAB8hIAMAAQAWKLcAAAYCHxUg8QAAAAJ7pQAABC0DFisBFyi0AAAGJgIfEyDLAQAAcg1mAHAouQAABgIf"+
        "Ex8SIO0BAAAg2AAAAHIxZgBwGY0sAAABEw4RDhZyB2AAcKIRDhdyS2YAcKIRDhhyLWAAcKIRDii8AAAGAnuQAAAELCQCe5EAAAQtHAIg9gAAACACAgAAIIoAAABycWYA"+
        "cCi4AAAGKxsCGyD2AAAAIPsBAAAgigAAAHKLZgBwKLoAAAYCHSCIAQAAIPsBAAAfSHKaVABwKLoAAAYCHzNyC2IAcHLrKQBwHxIgJwIAACDUAAAAHxYggAAAABYotwAA"+
        "Bh8tEwc43AAAABEHHy0uByBoAQAAKwUg9gAAABMIAhEIICcCAAAfFBEHHy0uB3IBXwBwKwVy/V4AcCi4AAAGAnuYAAAEEQdvqwEACi1kAnuYAAAEEQcCfJMAAAQolAEA"+
        "Ci0HcuspAHArQxEHHy0uHQJ7lAAABAJ8kwAABCiVAQAKb1QAAAZ7AgAABCsbAnuUAAAEAnyTAAAEKJUBAApvVAAABnsBAAAEKK8AAAZvmQEACgIRB3LVYQBwAnuYAAAE"+
        "EQdvlgEAChEIHxJYICMCAAAfVh8bIIAAAQAWKLcAAAYRBxdYEwcRBx8uPhv///8CHyUfEiBAAgAAH2Zyo2YAcHK7ZgBwKLsAAAYCHyYgggAAACBAAgAAH2hyv2YAcHK7"+
        "ZgBwKLsAAAYCHycg9gAAACBAAgAAH2hy02YAcHLnZgBwKLsAAAYCHyggaAEAACBAAgAAH2hy62YAcHLPZQBwKLsAAAYCHykfEiB8AgAAII0AAABy/2YAcHLrKQBwKLsA"+
        "AAYCHyogqgAAACB8AgAAII0AAAByE2cAcHLrKQBwKLsAAAYCHysgQgEAACB8AgAAII4AAAByJ2cAcHLrKQBwKLsAAAYCIPABAAAfDXJHZwBwKLkAAAYCIPABAAAfMCAN"+
        "AgAAcmdnAHAouAAABgIfMnILYgBwcuspAHAg8AEAAB9QIAwCAAAgWAEAAB8NFii3AAAGAnuRAAAELRoCIPABAAAgsAEAACAMAgAAct1nAHAouAAABgIfNHILYgBwcusp"+
        "AHAg8AEAACDJAQAAIAwCAAAfTSCAAAAAFii3AAAGAh81cgtiAHBy6ykAcCDwAQAAIBgCAAAgDAIAAB9JIIAAAAAWKLcAAAYCHwkg8AEAACBiAgAAIKMAAAByYGgAcCi6"+
        "AAAGAhYovwAABgIcIPABAAAgigIAACCjAAAAcm5oAHAougAABgIeIJ4CAAAgigIAACDUAAAAAnuQAAAELQdyhGgAcCsUAnuRAAAELQdynGgAcCsFcsBoAHAougAABgIY"+
        "IH0DAAAgigIAAB9/ctRoAHAougAABgJ7jwAABCwmHwsTCSsaAnuXAAAEEQlvpQEAChYokwAABiYRCRdYEwkRCR8OMeACF32kAAAEAijBAAAGAnunAAAEb7MBAAosGAIC"+
        "e6cAAAQXKMAAAAYCcuspAHB9pwAABCoAARAAAAIAoQBR8gAOAAAAAG4Ce5cAAAQfCW+lAQAKAy0DFisBGyi+AAAGJioDMAMARAAAAAAAAAACBH2mAAAEAh81Ayi1AAAG"+
        "AgQsEAJ7qwAABG+zAQAKFv4CKwEWKL8AAAYCe5cAAAQfNW+lAQAKfokAAAQXKJQAAAYmKhMwBgAqAgAAUwAAEQIUfZYAAAQCe5cAAAQeb6UBAAoWKJMAAAYmAnuZAAAE"+
        "HxNvlwEACgoCe5cAAAQfJW+lAQAKBhb+ASiTAAAGJgJ7lwAABB8mb6UBAAoGGP4BFv4BKJMAAAYmAnuXAAAEHydvpQEACgYX/gEokwAABiYCe5cAAAQfKG+lAQAKBhj+"+
        "ARb+ASiTAAAGJgJ7lwAABB8hb6UBAAoCe5kAAAQfD2+XAQAKF/4BFv4BKJMAAAYmAnuXAAAEHxJvpQEACgJ7mQAABB8Pb5cBAAoX/gEW/gEokwAABiYGLAdy4mgAcCsF"+
        "cgJpAHALAh8zBwIfLSi2AAAGb7QBAApy6ykAcCipAQAKLBkCHy4otgAABm+0AQAKcuspAHAoqQEACi0HchppAHArBXIoaQBwKBEAAAootQAABgIfNAJ7lQAABDm6AAAA"+
        "HwmNAgAAAQwIFnI4aQBwoggXAnuVAAAEezAAAARvJwAACow0AAABoggYckxpAHCiCBkCe5QAAAR7agAABCivAAAGoggacopUAHCiCBsCe5QAAAR7awAABCwrAnuUAAAE"+
        "e2sAAAQCe5UAAAR7MAAABG8nAAAKLgdybmkAcCsMcpxpAHArBXK+aQBwoggcKJIBAAqiCB0Ce5EAAAQtB3LaaQBwKwVyJGoAcKIIHnKQagBwoggoTwAACisFcrsbAHAo"+
        "tQAABgJyS2sAcBYowAAABgJ7lwAABB8yb6UBAAp+iQAABBcolAAABiYqAAATMAMAPAAAAFQAABECFH2VAAAEAhR9lAAABAJ7jgAABAIfDSixAAAGKFgAAAYKAgYCe48A"+
        "AARvYAAABn2VAAAEAgZ9lAAABCoTMAQAPQAAAAEAABECAyi2AAAGb7QBAAofLB8ub7UBAAofJCicAQAKEgAotgEACi0WcmhsAHAEcopsAHAoCwAACnMQAAAKegYqAAAA"+
        "EzAGALwGAABVAAARAijBAAAGAh8NKLEAAAYtC3KQbABwcxAAAAp6AijCAAAGAnuRAAAELC0CHywotgAABm+0AQAKcuspAHAoqQEACi0UAh8scuJsAHAowwAABnN9AAAK"+
        "KwoSDP4VFQAAGxEMCgJ7lAAABG9ZAAAGCxIAKJYAAAosSxIAKAUBAAooDgAACi0lEgAoBQEACigNAAAKLRcSACgFAQAKKA8AAAojAAAAAICELkE2C3LubABwcxAAAAp6"+
        "BxIAKAUBAAp9aAAABAIfDiixAAAGdBsAAAEMAnuZAAAEHxNvlwEACg1zEgAABhMKEQoIIOgDAAAobAAABn0DAAAEEQoCe5kAAAQfD2+XAQAKfRIAAAQRCgl9EwAABBEK"+
        "AnuZAAAEHxBvlwEAChb+AX0fAAAEEQoCe5kAAAQfEm+XAQAKF/4BfSAAAAQRCgJ7pQAABH0hAAAEEQoCHx9yEG0AcCjDAAAGfQUAAAQRCgIfIHIgbQBwKMMAAAZ9BgAA"+
        "BBEKAh8ecs9kAHAowwAABn0EAAAEEQoCHyJyLG0AcCjDAAAGfQkAAAQRCgJ7mQAABB8Pb5cBAAoXLg8CHyFyOG0AcCjDAAAGKwkjAAAAAAAAAAB9DQAABBEKAh8jclBt"+
        "AHAowwAABn0HAAAEEQoCHyRyXm0AcCjDAAAGfQgAAAQRCgksCyMAAAAAAAAAACsNAh8lcmZtAHAowwAABn0OAAAEEQoJGDMLIwAAAAAAAAAAKw0CHyZydm0AcCjDAAAG"+
        "fQ8AAAQRCgkXLgsjAAAAAAAAAAArDQIfJ3KEbQBwKMMAAAZ9EAAABBEKCRgzCyMAAAAAAAAAACsNAh8ocpBtAHAowwAABn0RAAAEEQoCHylynm0AcCjDAAAGfQwAAAQR"+
        "CgIfKnKubQBwKMMAAAZ9CgAABBEKAh8rcrxtAHAowwAABn0LAAAEEQoTBAIfLSi2AAAGb7QBAApy6ykAcCjYAAAKLRwCHy4otgAABm+0AQAKcuspAHAo2AAACjmpAAAA"+
        "EgUCHy1y1m0AcCjDAAAGAh8ucuZtAHAowwAABigBAAAGEgV7AQAABCgOAAAKLTwSBXsCAAAEKA4AAAotLhIFewEAAAQoDwAACiMAAAAAgIQuQTAXEgV7AgAABCgPAAAK"+
        "IwAAAACAhC5BNgty9m0AcHMQAAAKegICe5QAAAQRBQJ7lAAABHtoAAAEb1YAAAZzmwEACn2TAAAEEQQRBXPOAAAKfSIAAAQrDAJ8kwAABP4VIgAAGwJ7mQAABB8Rb5cB"+
        "AAotHxEEJXsEAAAEEQR7AwAABCN7FK5H4XqEP1pafQQAAAQRBG8RAAAGCBEEKG4AAAYCcjpuAHAWKMAAAAYCe5cAAAQfNW+lAQAKKJUAAAYmAnuVAAAEEQRzNAAABhMG"+
        "c4UAAAYTCxELAnuOAAAEfXQAAAQRCwh9eAAABBELAh8NKLEAAAZ9dwAABBELAh8LKLEAAAZ9dQAABBELAh8MKLEAAAZ9dgAABBELB315AAAEEQsRBn16AAAEEQsGfX4A"+
        "AAQRCwJ7mQAABB8Rb5cBAAoW/gF9fwAABBELEwcRB29zAAAGAhEHfZYAAAQCe5cAAAQeb6UBAAoXKJMAAAYmEQZ7TAAABBcuKREGe0wAAAQYLhhyYG4AcBEGe00AAASM"+
        "NAAAAShxAQAKKwxyKlEAcCsFclZRAHATCAIfNB8SjQIAAAETDRENFhEIohENF3IqUABwohENGBEEfAMAAARyIwAAcCgKAAAKohENGXKObgBwohENGhEEbxAAAAaMNAAA"+
        "AaIRDRsokgEACqIRDRxyqm4AcKIRDR0RBntSAAAEjAIAAAKiEQ0ecsBuAHCiEQ0fCQd7aAAABCivAAAGohENHwpyMlIAcKIRDR8LEQd8fAAABHIjAABwKAoAAAqiEQ0f"+
        "DCiSAQAKohENHw1y3G4AcKIRDR8OEQZ8VwAABHIjAABwKAoAAAqiEQ0fD3LsbgBwohENHxARB3t9AAAEb/0AAAqMNAAAAaIRDR8RcgZvAHCiEQ0oTwAACii1AAAGEQR7"+
        "EwAABBguB3LrKQBwKwVyGm8AcBMJEQZ7UAAABBYxDhEJcpZvAHAoEQAAChMJEQZ7VwAABBEEewQAAAQj8WjjiLX45D5ZNA4RCXLMbwBwKBEAAAoTCREEeyEAAAQtDhEJ"+
        "cgpwAHAoEQAAChMJAhEJAnuQAAAELAgCe5EAAAQtB3LrKQBwKwVySnAAcHKgcABwKAsAAAoWKMAAAAYCe5cAAAQfMm+lAQAKfokAAAQXKJQAAAYmAnuXAAAEHzJvpQEA"+
        "CiiVAAAGJiobMAMASQAAAFYAABEEjmkYLwEqFhcOBCg6AAAKBSihAAAGCgMGKKMAAAYLAwQEjmkoqAAABi0LchJxAHBzEAAACnreEAMHKKMAAAYmBiiiAAAGJtwqAAAA"+
        "ARAAAAIAHwAZOAAQAAAAAB4CKBIAAAoqHgIoEgAACioDMAUAoAAAAAAAAAACfNYAAAR7sAAABGwjAAAAAAAA4D9aDwF7AQAABAJ71wAABHssAAAEAnvXAAAEey0AAARY"+
        "IwAAAAAAAOA/WlkCe9gAAARaWCgrAAAKaQJ81gAABHuxAAAEbCMAAAAAAADgP1oPAXsCAAAEAnvXAAAEey4AAAQCe9cAAAR7LwAABFgjAAAAAAAA4D9aWQJ72AAABFpZ"+
        "KCsAAAppc9AAAAYqdgJ72wAABAJ72gAABHvZAAAEA2+3AQAKb7gBAAoqAAAbMAcAMgYAAFcAABFz8AAABhMWERYPAXu5AAAEfdYAAAQPAXu4AAAECgYRFnzWAAAEAnui"+
        "AAAEKJoAAAYmAnuVAAAELUAGAnufAAAEKKMAAAYLBn6LAAAEKKQAAAYmBhcopQAABiYGclZxAHAVERZ81gAABB8lKJsAAAYmBgcoowAABiYqERYCe5UAAAR7MQAABH3X"+
        "AAAEERYRFnzWAAAEe7AAAAQCHx4oswAABllsI3sUrkfheoQ/ERZ71wAABHstAAAEERZ71wAABHssAAAEWSgUAAAKWxEWfNYAAAR7sQAABAIfHiizAAAGWWwjexSuR+F6"+
        "hD8RFnvXAAAEey8AAAQRFnvXAAAEey4AAARZKBQAAApbKBMAAAp92AAABBEWERb+BvEAAAZzuQEACn3ZAAAEc7oBAAoMc1AAAAoNAnuVAAAEezAAAARvHQAAChMXK1cS"+
        "FygeAAAKEwQRBG8hAAAKExgrHRIYKCIAAAoTBQgRFnvZAAAEEQVvtwEACm+4AQAKEhgoJAAACi3a3g4SGP4WBwAAG28lAAAK3AkRBG8fAAAKb1EAAAoSFygmAAAKLaDe"+
        "DhIX/hYFAAAbbyUAAArcIP8AAAAg2wAAACCyAAAAKKoAAAYooAAABhMGBhEGKKMAAAYTBwYXKKYAAAYmBghvuwEACglvvAEACglvUgAACiinAAAGJt4SBhEHKKMAAAYm"+
        "EQYoogAABibcAnyTAAAEKJQBAAosCAJ7lAAABC0MEhn+FQ4AABsRGSsbAnuUAAAEAnyTAAAEKJUBAApvVAAABnPOAAAKEwgCe5YAAAQ5SAIAABQTD3PyAAAGExAREBEW"+
        "fdoAAAQCe5YAAAR7egAABBMJEQl7SwAABBMKEggRCXtSAAAEKM4AAAoREHO6AQAKfdsAAAQREHvbAAAEERZ72QAABBEJe1EAAAQWbz8AAAp7OQAABG+3AQAKb7gBAAoX"+
        "EwsrUBEJe1EAAAQRC28/AAAKExoSGhEJe1EAAAQRCxdZbz8AAAp7OQAABCN56SYxCKyMPxEPLQ8REP4G8wAABnNJAAAKEw8RDygmAAAGEQsXWBMLEQsRCXtRAAAEbz4A"+
        "AAoyoBEQe9sAAARvuwEAChMMAgYRDCDUAAAAIOsAAAAg8gAAACiqAAAGERZ72AAABBEKewMAAARaKCsAAAppKMUAAAYCBhEMfowAAAQCFyizAAAGKMUAAAYRCnsTAAAE"+
        "LX0fQY0TAAACEw0WEw4rVBENEQ6PEwAAAhEWe9kAAAQRCXtSAAAEIxgtRFT7IQlAEQ5sWiMAAAAAAABAQFsoCwAABhEKew4AAAQoBAAABigCAAAGb7cBAAqBEwAAAhEO"+
        "F1gTDhEOH0AxpgIGEQ1+jQAABAIYKLMAAAYoxQAABhEKexMAAAQXQI4AAAACBhiNEwAAAhMbERsWjxMAAAIRFnvZAAAEEQl7UgAABG+3AQAKgRMAAAIRGxePEwAAAhEW"+
        "e9kAAAQRCXtSAAAEEQp7EQAABCMYLURU+yEJQFojAAAAAACAZkBbKAsAAAYRCnsQAAAEKAQAAAYoAgAABm+3AQAKgRMAAAIRG36NAAAEAhgoswAABijFAAAGAnuVAAAE"+
        "ezAAAARvHQAAChMcK3sSHCgeAAAKExFzugEAChMSERFvIQAAChMdKx4SHSgiAAAKExMREhEWe9kAAAQRE2+3AQAKb7gBAAoSHSgkAAAKLdneDhId/hYHAAAbbyUAAArc"+
        "ERIREhZvvQEACm+4AQAKAgYREm+7AQAKfooAAAQCFyizAAAGKMUAAAYSHCgmAAAKOnn////eDhIc/hYFAAAbbyUAAArcEggoQQAACjnYAAAAERZ72QAABBIIKEUAAApv"+
        "twEAChMUAhwoswAABhMVAgYYjRMAAAITHhEeFo8TAAACEhR7rAAABBEVWRIUe60AAARz0AAABoETAAACER4XjxMAAAISFHusAAAEERVYEhR7rQAABHPQAAAGgRMAAAIR"+
        "Hn6NAAAEGCjFAAAGAgYYjRMAAAITHxEfFo8TAAACEhR7rAAABBIUe60AAAQRFVlz0AAABoETAAACER8XjxMAAAISFHusAAAEEhR7rQAABBEVWHPQAAAGgRMAAAIRH36N"+
        "AAAEGCjFAAAGKgAAAUAAAAIAWQEqgwEOAAAAAAIARQFkqQEOAAAAAAIA3AEj/wESAAAAAAIAzwQr+gQOAAAAAAIAtASLPwUOAAAAAAMwBgDWAQAAAAAAAAJ7pAAABC0B"+
        "KgJ7qQAABCxVAxguBAMXMxICe50AAAQYKKYBAAoojQAABiYDH1szNQQtMgJ7lwAABB9ab6UBAAogsQAAAH6JAAAEFSimAQAKKJEAAAYmAh9aIAEDAAAWKLQAAAYmKgMf"+
        "CTMkBC0hAnudAAAEfsAAAARyoHEAcCgRAAAKAnurAAAEKKwAAAYqAx8eMjgDHy4wMwQgAAMAADMrAnuYAAAEAwIDKLYAAAZvmQEACgMfLTIMAnyTAAAE/hUiAAAbAijB"+
        "AAAGKgMfCzIuAx8TMCkEFzMlAnuZAAAEAwIDIEcBAAAWKLQAAAYovgEACm+YAQAKAijBAAAGKgQsASoDGTMaAh8scuspAHAotQAABgIowgAABgIowQAABioDHxUzJgIC"+
        "HxUg8AAAABYotAAABhYopgEACii/AQAKfaUAAAQCKMEAAAYqAx0zLQJ8kwAABP4VIgAAGwIfLXLrKQBwKLUAAAYCHy5y6ykAcCi1AAAGAijBAAAGKgMcLgQDFzMHAijE"+
        "AAAGKgMaLgQDGzMTAnuVAAAELQtyvnEAcHMQAAAKegMeMwkCe5YAAAQtASoDGDIdAx4wGQIWfaQAAAQCe50AAAQDKKYBAAoojQAABiYqAAAbMAQAjwEAAFgAABEEIBAB"+
        "AAAzGQIDfZ0AAAQCKL0AAAYXKKYBAAoM3WwBAAAEHxAzGQMYKKYBAAoojQAABiYXKKYBAAoM3U4BAAAEIBEBAAAzWgIPAyjAAQAKIP//AABqX2kPAyjAAQAKHxBjaSD/"+
        "/wAAXyjHAAAG3iYKAnupAAAELAL+GgJy9HEAcAYorQAABgIGb5AAAAoXKMAAAAbeABcopgEACgzd7AAAAAQfKzM3BR8yKKYBAAooCwEACiwoAg4E0BUAAAIosQEACijB"+
        "AQAKpRUAAAIoxgAABhcopgEACgzdsAAAAAQgNgEAADMeAnuhAAAEfokAAAQovwEACiwMAnuhAAAEDN2KAAAABCA4AQAAM2MCe6EAAAR+iQAABCi/AQAKLFEFFyilAAAG"+
        "JgUCe5cAAAQfNW/CAQAKLB4OBAJ7lwAABB81b6UBAAooCwEACiwIAnumAAAELQd+igAABCsFfo0AAAQopAAABiYCe6EAAAQM3h/eFwsCB32oAAAEAxgopgEACiiNAAAG"+
        "Jt4AfokAAAQqCCoAQTQAAAAAAABHAAAAKAAAAG8AAAAmAAAAHwAAAQAAAAAAAAAAcAEAAHABAAAXAAAAHwAAARswBQAYAQAAWQAAEQIDfZwAAAQCFH2oAAAEHyAowwEA"+
        "CgoC/gbIAAAGc8wAAAYLHyCNOQAAARYGHyAoxAEACgYWIIAAyIAoxQEACgYfDiAIAgAAKMYBAAoGHxAgYgEAACjGAQAKAnueAAAEBgJ7nAAABAd+iQAABCiMAAAGEwUS"+
        "BSjAAQAKDAJ7qAAABCwHAnuoAAAEeggVajMfci5yAHAoxwEACow0AAABcksZAHAoSgAACnMQAAAKeghpEwTeYQcoyAEACgYoyQEACgJ7mwAABG/KAQAKEwYrDxIGKMsB"+
        "AAoNCSiiAAAGJhIGKMwBAAot6N4OEgb+FicAABtvJQAACtwCe5sAAARvzQEACgJ+iQAABH2hAAAEAhZ9pAAABNwRBCoBHAAAAgDNABzpAA4AAAAAAgAjAJG0AGEAAAAA"+
        "GzAEAFICAABaAAARAih+AAAKb84BAApvzwEACijJAAAGCgYYLgQGFjABKgYeQLkAAAACe5YAAAQ5rgAAAAJ7kAAABCwVAnuRAAAELQ0CAnuWAAAEfZIAAAQqAnuWAAAE"+
        "AnuPAAAEAnuQAAAEb4QAAAYLAnuQAAAELALebt4lDAJ7lgAABBZvggAABiiSAQAKCCjUAAAGKAsAAAoXKNMAAAbeRwJ7lgAABBdvggAABg0odwEACm/QAQAKb9EBAAoH"+
        "b9IBAAreHBMECSiSAQAKcm5yAHARBCjUAAAGKJMBAAoN3gAJFijTAAAGKgYaLgcGG0A3AQAABhouHQJ7mQAABB8Tb5cBAAosB3KucgBwKwxy3nIAcCsFciBzAHAo1gAA"+
        "BhMFEgUolAEACjn+AAAABhpAqQAAAAJ7lAAABHtoAAAEEwYCe5gAAAQfLG+WAQAKb7QBAApy6ykAcCjYAAAKLDQCe5gAAAQfLG+WAQAKHywfLm+1AQAKIKcAAAAonAEA"+
        "ChIGKLYBAAotC3LubABwcxAAAAp6AnuUAAAEEgUolQEACm9VAAAGEQZZEwcRByMAAAAAAAAAADULcnRzAHBzEAAACnoCe5gAAAQfHxIHcshzAHAoCgAACm+ZAQAKK04C"+
        "EQV9kwAABAJ7lAAABBIFKJUBAApvVAAABhMIAnuYAAAEHy0SCHsBAAAEKK8AAAZvmQEACgJ7mAAABB8uEgh7AgAABCivAAAGb5kBAArd2v3//xMJAhEJb5AAAAp9pwAA"+
        "BAIGGi4HctpzAHArBXLycwBwEQkorQAABt2u/f//AABBTAAAAAAAAE4AAAAkAAAAcgAAACUAAAAfAAABAAAAAKQAAAAXAAAAuwAAABwAAAAfAAABAAAAAN8AAABHAQAA"+
        "JgIAACwAAAAfAAABAzADAFAAAAAAAAAAfgoBAAqAiQAABB8bHzAfRiiqAAAGgIoAAAQfSh9fH3MoqgAABoCLAAAEFh9nIKQAAAAoqgAABoCMAAAEIMYAAAAfRh8MKKoA"+
        "AAaAjQAABCo+AgN9rAAABAIEfa0AAAQqigIDfa4AAAQCBH2vAAAEAgMFWH2wAAAEAgQOBFh9sQAABCoAGzAEAHoAAABbAAARfsAAAAQDLQdyCnQAcCsFciR0AHAoEQAA"+
        "CgoodwEACm/TAQAKLCQodwEACm/UAQAKCwdv1QEACgcGcrZVAHACKAsAAApv1gEACioofgAACm/OAQAKb88BAAoMCAYCKKwAAAbeFSYIAgYDLQQfQCsCHzAo0gAABibe"+
        "ACoAAAEQAAAAAFoACmQAFQIAAAETMAMANwAAAFwAABECda8AAAEKBiwccjh0AHAGb9cBAAqMNAAAASiSAQAKKEoAAAorBXLrKQBwAm9zAQAKKBEAAAoqABswAwBSAAAA"+
        "XQAAESh+AAAKb84BAAoKBhdv2AEACgsHGy4bckh0AHAHjDQAAAFySxkAcChKAAAKcxAAAAp6Am/ZAQAK3hcGF2/aAQAKHwozC3J2dABwcxAAAAp63CoAAAEQAAACADIA"+
        "CDoAFwAAAAAeAigSAAAKKh4CKBIAAAoqAzAGAEIAAAAAAAAAKH4AAApvzgEACgJ73QAABHvcAAAEctR0AHB+wAAABCgLAAAKAnzeAAAEAnzfAAAEAnvhAAAEAnzgAAAE"+
        "b9sBAAoqAAAbMAQAswAAAF4AABFz9AAABg0JAn3cAAAEKHcBAAoKBhd+wAAABHLcdABwKBEAAApvegEACgtz9QAABgwICX3dAAAECBZ93gAABAgWfeAAAAQIGY0rAAAB"+
        "feEAAAQI/gb2AAAGc9wBAAoo1QAABgh74AAABBgzJgh74QAABBaZCHvhAAAEF5kIe+EAAAQYmXNtAAAKc5sBAAoTBN4fEgX+FSIAABsRBRME3hEGBxRvggEACgYHFG9/"+
        "AQAK3BEEKgABEAAAAgAqAHWfABEAAAAAEzACADsAAABfAAARKHcBAAoKBm94AQAKb3kBAAoLBywZB2/dAQAKFzMQBm/eAQAKLAgHb24AAAotC3LudABwcxAAAAp6ByoA"+
        "GzAEALwBAABgAAARFAoodwEACgsHb3gBAApveQEACm9uAAAKb98BAAp1fgAAAQoGLQtyVHUAcHMQAAAKeijXAAAGDAYoeAAABi0Lcpp1AHBzEAAACnoIBih5AAAGDQkG"+
        "b4AAAAYJBm+BAAAGB2/TAQAKOtYAAAAofgAACm/OAQAKBih3AAAGLRVyAHYAcAZvBAEACigRAAAKOKUAAAAejQIAAAETCREJFnJidgBwohEJFwZvBAEACqIRCRgJe3oA"+
        "AAR7SwAABHsWAAAELQdykHYAcCsFcq52AHCiEQkZCXt6AAAEe0sAAARvDQAABi0HcuspAHArBXLSdgBwohEJGnLqdgBwohEJGwl7egAABHtLAAAEbxAAAAaMNAAAAaIR"+
        "CRxyAHcAcKIRCR0Je30AAARv/QAACow0AAABohEJKE8AAApv4AEACt4DJt4AFhMI3nMTBBYTBXIUdwBwEwYGLBcGKH8AAAYXEwURBnKIdwBwKBEAAAoTBt4eEwcRBnJj"+
        "eABwKJIBAAoRByjUAAAGKJMBAAoTBt4AEQYokgEAChEEKNQAAAYoCwAAChco0wAABt4GJhcTCN4MEQUtAxcrARYTCN4AEQgqQWQAAAAAAABrAAAA0wAAAD4BAAADAAAA"+
        "rwAAAQAAAABSAQAAHAAAAG4BAAAeAAAAHwAAAQAAAACMAQAAGwAAAKcBAAAGAAAAAgAAAQAAAAACAAAARAEAAEYBAABzAAAAHwAAARswAwDGAAAAYQAAESjXAAAGCih+"+
        "AAAKCwdvBgEACn4KAQAKEgJv4QEACgdvBgEACggSA2/iAQAKBm9uAAAKb98BAAp1ewAAARMEEQQodAAABi0Lcpl4AHBzEAAACnoJLSoodwEACm/TAQAKLAty7XgAcHMQ"+
        "AAAKegYRBBdzrgAABijKAAAGFhMG3kQJFy4FFxMG3jsGEQQoeQAABghvewAABhYTBt4oEwVyO3kAcCiSAQAKEQUo1AAABigLAAAKFyjTAAAG3gMm3gAXEwbeABEGKgAA"+
        "ARwAAAAAnQAeuwADAgAAAQAAAACbmwAoHwAAAQoWKgoWKgYqChcqknLweQBwKOMBAApyQHoAcCjkAQAKb+UBAAooEQAACoDAAAAEKh4CKBIAAAoqQlNKQgEAAQAAAAAA"+
        "DAAAAHY0LjAuMzAzMTkAAAAABQBsAAAA4DIAACN+AABMMwAARCkAACNTdHJpbmdzAAAAAJBcAAB8egAAI1VTAAzXAAAQAAAAI0dVSUQAAAAc1wAAWBgAACNCbG9iAAAA"+
        "AAAAAAIAAAFXHaIdCQoAAAD6JTMAFgAAAQAAALUAAAAjAAAA4QAAAPYAAAC3AQAA5QEAAAgAAAARAAAAYQAAAAQAAAAIAAAACAAAAAMAAAAnAAAAIAAAAAEAAAAFAAAA"+
        "EgAAAAEAAAAAAAoAAQAAAAAABgDSAMsABgDcAMsABgDjAMsABgBFAssABgDdAsICBgA8A8sABgCSA8ICCgA+BTMFCgBMBTMFCgBuBTMFKwB3BQAACgB8BTMFCgCMBSwF"+
        "CgCUBSwFCgDBBSwFDgAEBvoFQwANBgAAEgBOBsICFgBpBiwFCgCHBjMFCgCoBjMFCgC/BjMFCgDTBjMFCgDnBjMFCgD4BjMFCgAHBzMFCgBMBzMFCgDlBzMFCgDyBzMF"+
        "BgDZCM0IBgD4CssABgDnC8sABgD0C8sABgCSDMsABgB8DV0NBgBlD8sABgDrD8sPBgALEMsPBgA1EF0NBgBLEF0NBgBWEMsABgBgEMsABgCCEMsABgCJEMsABgDlEMsA"+
        "BgDyEMICBgAEEcsABgAKEcICBgAbEcsPFwA2EQAABgBtEcsABgCHEcsAHwCiEQAA1wA2EQAABgDzEcICBgDGEssABgDeEssAFgD0EiwFCgAJEzMFCgArEzMFCgBUEzMF"+
        "CgCGEzMFCgCYEywFCgC6EywFCgDkEywFDgAdFPoFDgA0FPoFFgBSFFgGCgBmFCwFCgBsFCwFDgDQFPoFBgD+FMsADgAVFfoFDgAzFfoFCgBwFSwFCgB1FSwFCgCoBCwF"+
        "LwF7FQAACgCWFSwFDgCjFfoFSwA2EQAACgDnFTMFCgADFjMFCgAcFjMFCgBIFjMFXwAtFwAACgBfFywFYwB/FwAACgCaFywFCgCyFzMFawHoFwAAawGKGAAAawEvGQAA"+
        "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"+
        "uCdiF2kFyCdoF7kE3CdLALkE9ieGF3EFcAJbAHEFCCiVCHkFHihXAFkFLCiUBxEB4AtbAFkFOSiUB1kFlSivFxEB+QAfCIkFsyjaF7kEwShLAFEA2SjoF1kF6iiVCPkD"+
        "9ChLEvkDBCkDGKEFGCkeGKkFKSkkGKEFOikqGA0AJAFoAQ4AjAE/Ag0AzAFEBQ4ACALsBQ4AGAIRBg4AHAImBgkAIAI8Bg4A/AJGCC4AGwAwGC4AIwA5GAMD2wCECCMD"+
        "2wCECEMD2wCECGMD2wCECIMD2wCECKMD2wCECMMD2wCECOMD2wCECAME2wCECCME2wCECEME2wCECGME2wCECEAM2wCECIEN2wCECMQuEwCECJoIsAi5COMIHwkmCSwJ"+
        "Mwl4CcgJ2AnhCfcJAwoLChcKLAplCmwKtAr4ChALIQsoCzYLOwtfC4kLtwvPC9oL5wsADAoMEww8DHQMkAytDLUMxgwNDTYNww35DSsOSg6UDtwOJA+ADwYQPBBcEHUQ"+
        "shBWEZIRsRG/EeQR9xExEkASqRIMEycTPBOMEwQUTRSEFNUU/hQ3FYYVkRWyFb0VwhXOFfAVCRYQFigWShZ/Fg4XQhdvF4wXlBeaF78X4BfuFwwYAgABAAMAAwAIAAcA"+
        "CgAIAAAAWAE9AAAAXQE9AAAAcAJfAAAAdQJfAAAAgQI9AAAAhwJjAAAAuANjAAAAJwUgAgIABQADAAIABgAFAAIADQAHAAIADgAJAAIADwALAAIAEAANAAIAKgAPAAIA"+
        "MwARALUlwCXKJckI6AjwCDcJTAldCWoJ8AlMCnEKgwqYCgILCQswDG4MJw2iDakN8Q0+Dr4O1Q72D5sRchInFS8VTBVTFVoVYRVtFX8VqxXGFW4WeBY7F0QBGQGMCAEA"+
        "AAEbAaQIAQBEAR0BrggBAAQBHwG+CAEABAEhAecIAQAEASMB9ggBAAQBJQH2CAEAAAEnAQwJAQAAASkBGQkBAAABKwEoCQEAAAEtATUJAQAAAS8BRwkBAAABMQFXCQEA"+
        "AAEzAWoJAQAAATUBdwkBAAQBNwGACQEAAAE5AYoJAQAAATsBkAkBAAABPQGaCQIABAE/AagJAgAAAUEBtAkCAAABQwHFCQIAAAFFAc8JAgAAAUcB3AkCAAABSQHpCQIA"+
        "AAFLAfYJAgAAAU0BAAoCAAABTwEQCgIAAAFRARwKAgAEAVMBJQoDAAABfQGkJgEABAGlAXYMAQAEgAAAAAAAAAAAAAAAAAAAAAApEAAABAAAAAAAAAAAAAAAAQDCAAAA"+
        "AAAuCgAAAAAAAAAAAAAAACwFAAAAAC4KpAYAAAAAAAAAAAAA+gUAAAAABAAAAAAAAAAAAAAAAQBCBgAAAAAuCgAAAAAAAAAAAAAAAFgGAAAAAAkACAASABEAEwARABQA"+
        "EQAVABEAFgARABgABQAZAAoAGgAKABsACgAcAAoAHQAKAB4ADwAfABAAIAARACEAEQAiABcAIwAXADUAGgkAAAA8TW9kdWxlPgBRTVNwaXJhbDExMS5kbGwAU1BWAFNQ"+
        "Q29uZmlnAFNQRWRnZQBTUFRyZWUAU1BTaGFwZQBTUEN1dABTUEdyaWQAUGFpcgBTUFBsYW4AU1BHcm91cE5vZGUAU1BGcmFtZQBTUE5hdGl2ZQBTUE1vdGlvbgBTUEpv"+
        "YgBTUFN0YXRlAFNQRm9ybQBEaWFsb2dQcm9jAFBUAFJlY3QASXRlbQBNb25pdG9yAE5YX1NwaXJhbF9Qb2NrZXQAbXNjb3JsaWIAU3lzdGVtAFZhbHVlVHlwZQBPYmpl"+
        "Y3QATXVsdGljYXN0RGVsZWdhdGUAWABZAC5jdG9yAG9wX0FkZGl0aW9uAG9wX1N1YnRyYWN0aW9uAG9wX011bHRpcGx5AGdldF9MZW4yAGdldF9MZW4AVW5pdABMZWZ0"+
        "AERvdABDcm9zcwBSYXkAVG9TdHJpbmcATGVuMgBMZW4ARABTdGVwAERlcHRoAER6AFNpZGUAQm90dG9tAFNhZmUARmVlZABQbHVuZ2UAUnBtAEJsZW5kAEVudHJ5UgBB"+
        "bmdsZQBSdW4AQXoATW9kZQBFbnRyeQBOYXRpdmUASW53YXJkAFByb2dyZXNzaXZlAEFyY0NlbnRlclN0YXJ0AEhvbGUARnJlZVJhZGl1cwBBcmNEZWdyZWVzAFN0YXJ0"+
        "R2FwAGdldF9PcGVuAGdldF9DZW50ZXJIZWxpeABBaXIAQXBwcm9hY2gAUmV0cmFjdABDbGltYgBGaXhlZABGaW5pc2gATnVsbGFibGVgMQBQaWNrAGdldF9MaW1pdABn"+
        "ZXRfTGV2ZWxzAENoZWNrAE9wZW4AQ2VudGVySGVsaXgATGltaXQATGV2ZWxzAEEAQgBWAEludgBEMgBIaXQARQBsb3cAaGlnaABsAHIAWDAAWDEAWTAAWTEASW5jbHVk"+
        "ZQBTeXN0ZW0uQ29sbGVjdGlvbnMuR2VuZXJpYwBMaXN0YDEAQm91bmQAQmVzdABEaXN0AEluc2lkZQBDbGVhcmFuY2UAQ2xlYXIATG9vcHMARWRnZXMATwBVAFIAS2lu"+
        "ZABCb3gAUmVjdERpc3QAQXJlYQBQAEMARGlyAEFjdGlvbmAxAFdhbGsAdABueABueQB4MAB5MABoAE1heABQZWFrAGYAcHJldgBxdWV1ZQBBdABSYW1wU3RhcnQAZ2V0"+
        "X0NvdW50AE5vZGUAUm91dGUARGljdGlvbmFyeWAyAExpbmsAT25FZGdlAFBhdGhzAE1pc3NlZABDb3VudABBZGQAVGF1AFMAU3BpcmFscwBDb25uZWN0b3JzAFJlcGFp"+
        "cnMATGltaXRlZABRAFN0YXJ0AEdyaWQATWFyZ2luAFBsYW5MZW5ndGgARWZmZWN0aXZlU3RlcABSaW5ncwBndWFyZABzZW5zZQBnZXRfSGVyZQBMb29wRW5kAHdhbGxT"+
        "dGFydABUYW5nZW50AEhlbGl4Q2VudGVyAFJldmVyc2VTcGlyYWwARml0c0F0AFByb2plY3QAT3V0c2lkZVN0YXJ0AExlYWRGcm9tAExlYWQASG9sZUxlYWQAU2V0RW50"+
        "cnkATGluZQBBcmMAVG8AQXJjT0sAVHJhY2UAQ2hlY2tQYXRoAFR1cm5zAFRyYXZlbABDaXJjbGUATG9jYWwAUmVjdGFuZ2xlAFNpbXBsaWZ5AFJvdW5kAENsb3Nlc3QA"+
        "Um90YXRlAFNhbXBsZQBNb3JwaABCbGVuZExpbmtzAEdlbmVyYWwASGVyZQBOWE9wZW4ATlhPcGVuLkNBTQBOQ0dyb3VwAEdyb3VwAE9yaWVudEdlb21ldHJ5AE1jcwBD"+
        "b250YWluc1NvdXJjZQBDQU1TZXR1cABWaWV3AE9wZXJhdGlvbgBHdWlkZQBQb2ludDNkAFZlY3RvcjNkAFoARmxvb3IAQm9keVRvcABEZWx0YQBYWQBIZWlnaHQAQWJz"+
        "AFBhcnQAUmVzb2x2ZU1jcwBSZWFkAENvcHkAQm91bmRhcnlaAERlZmluZWRQbGFuZXMARmluaXRlAE5YT3Blbi5VRgBVRkNhbWJuZABCb3VuZGFyeURhdGEAQm91bmRh"+
        "cnlQbGFuZQBVc2VGbG9vcgBUb3BvbG9neQBPcGVuaW5nAFN5c3RlbS5Db3JlAEhhc2hTZXRgMQBOWE9wZW4uVXRpbGl0aWVzAFRhZwBSZWFkUm93cwBCb3VuZGFyaWVz"+
        "AFZhbGlkAEluaGVyaXRhYmxlVG9vbERlcEJ1aWxkZXIATGVuZ3RoAEluaGVyaXRhYmxlRmVlZEJ1aWxkZXIARmVlZHNCdWlsZGVyAFNwZWVkcwBOY21DbGVhcmFuY2VC"+
        "dWlsZGVyAE5jbVBsYW5hckJ1aWxkZXIAQ3V0TGV2ZWxQbGFuYXIAQ2FtUGF0aE1vdGlvblR5cGUASGVsaXgAUmV2b2x1dGlvbnMAQXJjVG9sZXJhbmNlAFByb2dyYW0A"+
        "TWV0aG9kAEdlb20AVG9vbABGcmFtZQBQbGFuAE5hbWUATW92ZXMAVG9vbFZhbABJc01pbGwAQ2hlY2tUb29sAFB1c2gAV2FsbFJhbXAARml4ZWRIZWxpeABCdWlsZABP"+
        "dmVycmlkZVoAUGVyY2VudABMZWdhY3kAUGxhbmFyVmVyc2lvbgBQaXRjaFN3aXRjaABPdXJzAExvYWQAUG9zAEVtaXQAUGF0aABTcGluZGxlAENhbVBhdGhUb29scGF0"+
        "aEV2ZW50VHlwZQBNZXRhZGF0YQBTdHJpcABEaXNjYXJkAFdyaXRlAFZlcmlmeQBzdGFnZQByb2xsYmFjawBTdW1tYXJ5AFNhdmVQYXJhbWV0ZXJzAEFwcGx5AEtleQBQ"+
        "cmVzZW50AE51bWJlcgBJbmRleABTYXZlAEcARGlhbG9nU3R5bGUAWmVybwBEaWFsb2dCb3hJbmRpcmVjdFBhcmFtVwBFbmREaWFsb2cAQ3JlYXRlV2luZG93RXhXAFNl"+
        "dFdpbmRvd1RleHRXAFN5c3RlbS5UZXh0AFN0cmluZ0J1aWxkZXIAR2V0V2luZG93VGV4dFcAU2VuZE1lc3NhZ2VXAFNlbmRUZXh0AEVuYWJsZVdpbmRvdwBJbnZhbGlk"+
        "YXRlUmVjdABVcGRhdGVXaW5kb3cATW9uaXRvckZyb21XaW5kb3cAR2V0TW9uaXRvckluZm9XAEFkanVzdFdpbmRvd1JlY3RFeABTZXRXaW5kb3dQb3MARmlsbFJlY3QA"+
        "RHJhd1RleHRXAEdldERDAFJlbGVhc2VEQwBHZXREZXZpY2VDYXBzAENyZWF0ZUZvbnRXAENyZWF0ZVNvbGlkQnJ1c2gAQ3JlYXRlUGVuAERlbGV0ZU9iamVjdABTZWxl"+
        "Y3RPYmplY3QAU2V0VGV4dENvbG9yAFNldEJrTW9kZQBTZXRQb2x5RmlsbE1vZGUAUG9seVBvbHlnb24AUG9seWxpbmUAR2V0TW9kdWxlSGFuZGxlVwBSZ2IAaW5rAG11"+
        "dGVkAGJsdWUAb3JhbmdlAHBhcnQAZWRpdGluZwBpbnNpZGUAbGVnYWN5AFN1Ym1pdHRlZABlbnRyeQBmcmFtZQBzaGFwZQBhcHByb3ZlZABjdAB2YWx1ZXMAaW5kaWNl"+
        "cwBncm91cHMAcmVzb3VyY2VzAG93bmVyAGZvcm0AbW9kdWxlAGZvbnQAYm9sZAB3aGl0ZQBmaWVsZABzY2FsZQByZWFkeQBmaW5pc2gAYmFkAGlzc3VlAEV4Y2VwdGlv"+
        "bgBmYWlsdXJlAHJlcG9ydABjYXB0aW9uAGRpYWdub3N0aWMAUmVwb3J0AEVycm9yAEZvcm1hdABBZGRQYXJlbnQAS2VlcABQeABTZW5kAFNldABDaGlsZABMYWJlbABI"+
        "ZWFkAEJ1dHRvbgBGaWVsZABDb21ibwBJbml0AERpc3BsYXlDaGlsZABTaG93UmVwb3J0QnV0dG9uAFN0YXR1cwBTdGFsZQBSZWZyZXNoU2hhcGUATnVtAENhbGN1bGF0"+
        "ZQBTdHJva2UARHJhdwBDb21tYW5kAFByb2MAU2hvdwBJbnZva2UASUFzeW5jUmVzdWx0AEFzeW5jQ2FsbGJhY2sAQmVnaW5JbnZva2UARW5kSW52b2tlAHgAeQBiAHR5"+
        "cGUAaWQAaW5kZXgAYWN0aW9uAHN0YXRlAGNoaWxkAGRjAGFyZWEAZGF0YQBjYgBib3VuZHMAd29yawBmbGFncwBTQ1JJUFRfVkVSU0lPTgBUaXRsZQBNZXNzYWdlQm94"+
        "VwBNZXNzYWdlAERldGFpbHMAQWN0aW9uAFNlbGVjdEluTlgAV29yawBwb3N0dHAAdWRvcAB1ZG9wY29weQB1ZG9wZGVsZXRlAE1haW4AR2V0VW5sb2FkT3B0aW9uAGEA"+
        "awB2AHAAZQByMgBpAGoAcwBkAGQyAGxvb3BzAHEAYwBkaXIAZnJvbQB0b2wAZW1pdAB0cmVlAHN0ZXAAZGlhbWV0ZXIAc2hpZnQAc2VlZABsaW1pdABsaW5rAHoAY2xp"+
        "bWIAc3dlcHQAcmVhY2gAbgBuZXh0AGNlbnRlcgBTeXN0ZW0uUnVudGltZS5JbnRlcm9wU2VydmljZXMAT3V0QXR0cmlidXRlAGN1dABvAHdpZHRoAGNhcAB0dXJucwBy"+
        "YXcAY29udG91cgBkaXN0AHNldHVwAHZpZXcAc291cmNlAGcAb3AAcm93cwBib2RpZXMAb2xkAGJsYW5rAGxhYmVsAHJwbQBuYW1lAGxldmVscwBqb2IAeHkAZmVlZABr"+
        "aW5kAGhlbGl4AGRyb3AAc2xvcGUAbGVuZ3RoAHBhdGgAZGlzY2FyZABjcmVhdGVkAGV4aXN0aW5nAGZyb21EaWFsb2cAbWF4AGRsZwBwcm9jAGFyZwB3aW4AcmVzdWx0"+
        "AGV4AGNscwB0ZXh0AHN0eWxlAHcAcGFyAG1vZABwYXJhbQB2YWx1ZQBtc2cAd3AAbHAAb24AcmVjdABlcmFzZQBmbGFnAG1vbgBtZW51AGlucwBodABicnVzaABlc2MA"+
        "b3JpZW50AHdlaWdodABpdGFsaWMAdW5kZXIAc3RyaWtlAGNoYXJzZXQAb3V0cHV0AGNsaXAAcXVhbGl0eQBwaXRjaABmYWNlAHJnYgBjb2xvcgBtb2RlAHB0cwBzaXpl"+
        "cwBjb3VudABmaWxlAHRpdGxlAGNvbnRlbnQAcGFyZW50AHdoZXJlAHVzZXJQYXJhbXMAaGVhZABpbml0aWFsAG9wdHMAUGFyYW1BcnJheUF0dHJpYnV0ZQBjb21tYW5k"+
        "AHZpc2libGUAZXJyb3IAaXRlbQBjb2RlAG9iamVjdABtZXRob2QAY2FsbGJhY2sAdQBtZXNzYWdlAHBpY2sAcHJvbXB0AGFyZ3MAU3lzdGVtLlJ1bnRpbWUuQ29tcGls"+
        "ZXJTZXJ2aWNlcwBDb21waWxhdGlvblJlbGF4YXRpb25zQXR0cmlidXRlAFJ1bnRpbWVDb21wYXRpYmlsaXR5QXR0cmlidXRlAFFNU3BpcmFsMTExAFN0cnVjdExheW91"+
        "dEF0dHJpYnV0ZQBMYXlvdXRLaW5kAE1hdGgAU3FydABJbnZhbGlkT3BlcmF0aW9uRXhjZXB0aW9uAENvcwBTaW4ARG91YmxlAFN0cmluZwBDb25jYXQAQ2VpbGluZwBJ"+
        "c0luZmluaXR5AElzTmFOAE1pbgBUb0FycmF5ADw+Y19fRGlzcGxheUNsYXNzMQA8LmN0b3I+Yl9fMABDb21wYXJlVG8AQ29tcGFyaXNvbmAxAENvbXBhcmVyYDEAQ3Jl"+
        "YXRlAEFycmF5AElDb21wYXJlcmAxAFNvcnQAQ29tcGlsZXJHZW5lcmF0ZWRBdHRyaWJ1dGUARW51bWVyYXRvcgBHZXRFbnVtZXJhdG9yAGdldF9DdXJyZW50AGdldF9J"+
        "dGVtAE1vdmVOZXh0AElEaXNwb3NhYmxlAERpc3Bvc2UAQXRhbjIASW50MzIAVHJ5R2V0VmFsdWUAc2V0X0l0ZW0AS2V5Q29sbGVjdGlvbgBnZXRfS2V5cwBDb250YWlu"+
        "cwBSZXZlcnNlAGdldF9IYXNWYWx1ZQBHZXRWYWx1ZU9yRGVmYXVsdABnZXRfVmFsdWUASUVudW1lcmFibGVgMQBJbnNlcnRSYW5nZQBob21lADxIb2xlTGVhZD5iX18w"+
        "AEluc2VydAA8PmNfX0Rpc3BsYXlDbGFzczQAb2sAPD40X190aGlzADxBcmNPSz5iX18zADw+Y19fRGlzcGxheUNsYXNzOABsaXN0ADxUcmFjZT5iX182ADw+Y19fRGlz"+
        "cGxheUNsYXNzYgA8PmNfX0Rpc3BsYXlDbGFzc2QAQ1MkPD44X19sb2NhbHNjAGxpbQA8Q2hlY2tQYXRoPmJfX2EATG9nAEJvb2xlYW4AUmVtb3ZlUmFuZ2UAVGFuAEJ5"+
        "dGUAUmVtb3ZlQXQAR2V0Um9vdABUYWdnZWRPYmplY3QAZ2V0X1RhZwBDQU1PYmplY3QAR2V0TWVtYmVycwBnZXRfQ0FNU2V0dXAATkNHcm91cENvbGxlY3Rpb24AZ2V0"+
        "X0NBTUdyb3VwQ29sbGVjdGlvbgBNaWxsT3JpZW50R2VvbUJ1aWxkZXIAQ3JlYXRlTWlsbE9yaWVudEdlb21CdWlsZGVyAE9yaWVudEdlb21CdWlsZGVyAENhcnRlc2lh"+
        "bkNvb3JkaW5hdGVTeXN0ZW0AZ2V0X01jcwBDb29yZGluYXRlU3lzdGVtAGdldF9PcmlnaW4AR2V0RGlyZWN0aW9ucwBCdWlsZGVyAERlc3Ryb3kATWVtYmVyd2lzZUNs"+
        "b25lAHBsYW5lX3R5cGUAb3JpZ2luAG1hdHJpeABVRlNlc3Npb24AR2V0VUZTZXNzaW9uAFVGUGFyYW0AZ2V0X1BhcmFtAEFza1RhZ1ZhbHVlAE5YT2JqZWN0TWFuYWdl"+
        "cgBHZXQAWGZvcm0ATWF0cml4M3gzAGdldF9PcmllbnRhdGlvbgBaeABaeQBaegA8VG9wb2xvZ3k+Yl9fMABDUyQ8PjlfX0NhY2hlZEFub255bW91c01ldGhvZERlbGVn"+
        "YXRlMQBnZXRfQ2FtYm5kAENhbUdlb21UeXBlAEFza0JvdW5kYXJpZXMAZ2V0X01lc3NhZ2UAUmVwbGFjZQBJbnRQdHIAQXNrQm91bmRhcnlEYXRhAENhbU1hdGVyaWFs"+
        "U2lkZQBtYXRlcmlhbF9zaWRlAENhbUJvdW5kYXJ5VHlwZQBib3VuZGFyeV90eXBlAEFza0JvdW5kYXJ5SXRlbXMAQXNrSXRlbUVudGl0eQBFZGdlAEN1cnZlAEVkZ2VU"+
        "eXBlAGdldF9Tb2xpZEVkZ2VUeXBlAEJvZHkAR2V0Qm9keQBVRk1vZGwAZ2V0X01vZGwAQXNrQ3VydmVQb2ludHMAR2V0UGFyZW50AEFza0ludFZhbHVlAEFza0JvdW5k"+
        "aW5nQm94AFBhcmFtVmFsdWVJbnRlbnQAZ2V0X0ludGVudABJbmhlcml0YWJsZURvdWJsZUJ1aWxkZXIARmVlZFJhdGVVbml0AGdldF9Vbml0AGdldF9TcGluZGxlUnBt"+
        "QnVpbGRlcgBJbmhlcml0YWJsZUludEJ1aWxkZXIAZ2V0X1Rvb2xEaXJlY3Rpb25CdWlsZGVyAGdldF9TcGluZGxlTW9kZUJ1aWxkZXIAZ2V0X1NwaW5kbGVScG1Ub2dn"+
        "bGUAQXNrRG91YmxlVmFsdWUAZ2V0X09wdGltaXplRmVlZFJhdGVXaGVuR2VuZXJhdGluZwBnZXRfRmVlZEN1dEJ1aWxkZXIAZ2V0X0ZlZWRFbmdhZ2VCdWlsZGVyAGdl"+
        "dF9GZWVkQXBwcm9hY2hCdWlsZGVyAGdldF9GZWVkUmV0cmFjdEJ1aWxkZXIAQ2xlYXJhbmNlVHlwZXMAZ2V0X0NsZWFyYW5jZVR5cGUAZ2V0X1NhZmVEaXN0YW5jZQBQ"+
        "bGFuZQBnZXRfUGxhbmVYZm9ybQBnZXRfTm9ybWFsAEN1dGNvbVR5cGVzAGdldF9DdXRjb21UeXBlAFBvaW50AEdldFByZWRyaWxsUG9pbnRzAE5jbVBsYW5hckVuZ1Jl"+
        "dEJ1aWxkZXIAZ2V0X0VuZ2FnZUluaXRpYWxDbG9zZWRCdWlsZGVyAEVuZ1JldFR5cGVzAGdldF9FbmdSZXRUeXBlAGdldF9FbmdhZ2VDbG9zZWRBcmVhQnVpbGRlcgBn"+
        "ZXRfRW5nYWdlSW5pdGlhbE9wZW5CdWlsZGVyAGdldF9FbmdhZ2VPcGVuQXJlYUJ1aWxkZXIAZ2V0X1JhZGl1c0J1aWxkZXIAZ2V0X0FyY0FuZ2xlAGdldF9TdGFydEF0"+
        "QXJjQ2VudGVyAE1pbkNsZWFyYW5jZVR5cGVzAGdldF9NaW5pbXVtQ2xlYXJhbmNlAGdldF9NaW5DbGVhcmFuY2VCdWlsZGVyAGdldF9SYW1wQW5nbGUAZ2V0X1N3aW5n"+
        "QW5nbGUAZ2V0X0RpYW1ldGVyQnVpbGRlcgBnZXRfSGVsaWNhbFJhbXBBbmdsZUJ1aWxkZXIAZ2V0X01pblJhbXBMZW5ndGhCdWlsZGVyAE1lYXN1cmVIZWlnaHRGcm9t"+
        "AGdldF9IZWlnaHRGcm9tAGdldF9IZWlnaHRCdWlsZGVyAE5jbVN1Ym9wQnVpbGRlcgBHZXRSZWdpb25TdGFydFBvaW50cwBnZXRfQ29vcmRpbmF0ZXMAVHlwZXMAZ2V0"+
        "X0N1dExldmVsVHlwZQBnZXRfQ29tbW9uRGVwdGgAZ2V0X01pbmltdW1EZXB0aABnZXRfRGlzdGFuY2VGcm9tVG9wAGdldF9EaXN0YW5jZUZyb21GbG9vcgBnZXRfSW5j"+
        "cmVtZW50YWxTaWRlU3RvY2sAT3BlcmF0aW9uQ29sbGVjdGlvbgBnZXRfQ0FNT3BlcmF0aW9uQ29sbGVjdGlvbgBQbGFuYXJNaWxsaW5nQnVpbGRlcgBDcmVhdGVQbGFu"+
        "YXJNaWxsaW5nQnVpbGRlcgBPcGVyYXRpb25CdWlsZGVyAGdldF9Qb3N0VG9vbFBhdGhFeGl0AG9wX0luZXF1YWxpdHkAUGxhbmFyT3BlcmF0aW9uQnVpbGRlcgBUb29s"+
        "QXhpc0ZpeGVkAGdldF9Ub29sQXhpc0ZpeABnZXRfVG9vbEF4aXNUeXBlAFRvb2xBeGlzQmFzZQBEaXJlY3Rpb24AZ2V0X1ZlY3RvcgBNaWxsT3BlcmF0aW9uQnVpbGRl"+
        "cgBNaWxsQ3V0UGFyYW1ldGVycwBnZXRfQ3V0UGFyYW1ldGVycwBTdGVwb3ZlckJ1aWxkZXIAZ2V0X0JuZFN0ZXBvdmVyAGdldF9Ob25DdXR0aW5nQnVpbGRlcgBnZXRf"+
        "QWRkaXRpb25hbFBhc3NlcwBnZXRfVXNlUHJldmlvdXMyZElwdwBnZXRfQ3V0V2FsbHNPbmx5AGdldF9aZGVwdGhPZmZzZXQAQ3V0UGFyYW1ldGVycwBnZXRfUGFydFN0"+
        "b2NrAGdldF9GbG9vclN0b2NrAEN1dERpcmVjdGlvbgBnZXRfQ3V0RGlyZWN0aW9uAGdldF9UeXBlAEN1dFBhcmFtZXRlcnNQYXR0ZXJuRGlyZWN0aW9uVHlwZXMAZ2V0"+
        "X1BhdHRlcm5EaXJlY3Rpb24AQ3V0UGF0dGVybkJ1aWxkZXIAZ2V0X0N1dFBhdHRlcm4AZ2V0X0lzbGFuZENsZWFudXAAU3RlcG92ZXJUeXBlcwBnZXRfU3RlcG92ZXJU"+
        "eXBlAGdldF9QZXJjZW50VG9vbEZsYXRCdWlsZGVyAGdldF9EaXN0YW5jZUJ1aWxkZXIAZ2V0X0N1dExldmVsAENvcm5lckNvbnRyb2xCdWlsZGVyAGdldF9Db3JuZXJD"+
        "b250cm9sAFNtb290aGluZ09wdGlvbnMAZ2V0X1Ntb290aGluZ09wdGlvbgBnZXRfRmlsbGV0aW5nUmFkaXVzAEJvdW5kYXJ5UGxhbmFyTWlsbABnZXRfQmxhbmtCb3Vu"+
        "ZGFyeQBCb3VuZGFyeQBCb3VuZGFyeVNldExpc3QAZ2V0X0JvdW5kYXJ5TGlzdABCb3VuZGFyeVNldABGaW5kSXRlbQBUb29sU2lkZVR5cGVzAGdldF9Ub29sU2lkZQBn"+
        "ZXRfQ3VzdG9tT2Zmc2V0AGdldF9CbGFua1N0b2NrAGdldF9GZWVkc0J1aWxkZXIAZ2V0X0NsZWFyYW5jZUJ1aWxkZXIAZ2V0X1RyYW5zZmVyQ2xlYXJhbmNlQnVpbGRl"+
        "cgBTdWJ0eXBlcwBHZXRUeXBlQW5kU3VidHlwZQA8PmNfX0Rpc3BsYXlDbGFzczIAcmluZwBkaXN0YW5jZXMAcGVyaW1ldGVyAGJlc3QAc3RhdGlvbgA8V2FsbFJhbXA+"+
        "Yl9fMABlbmQAQWNvcwBNaWxsVXNlckRlZmluZWQATlhPYmplY3QAQXR0cmlidXRlVHlwZQBIYXNVc2VyQXR0cmlidXRlAEdldEludGVnZXJVc2VyQXR0cmlidXRlAFBs"+
        "YW5hck1pbGxpbmcAZ2V0X05hbWUAVUZVZG9wAGdldF9VZG9wAEFza09wZXIAVUZPcGVyAGdldF9PcGVyAEFza1BhdGgAb3BfRXF1YWxpdHkAVUZQYXRoAGdldF9QYXRo"+
        "AEluaXRUb29sUGF0aABTcGluZGxlT24Ac3BlZWQAbWF4cnBtAHJhbmdlAFNwaW5kbGVNb2RlAGRpcmVjdGlvbgBzcGVlZF9mbGFnAG1heHJwbV9mbGFnAHJhbmdlX2Zs"+
        "YWcAQ3JlYXRlU3BpbmRsZU9uAExpbmVhck1vdGlvbgBwb3NpdGlvbgB0b29sX2F4aXMAZmVlZF92YWx1ZQBGZWVkVW5pdABmZWVkX3VuaXQATW90aW9uVHlwZQBDcmVh"+
        "dGVMaW5lYXJNb3Rpb24ASGVsaWNhbE1vdGlvbgBzdGFydABzdGFydF90b29sX2F4aXMAZW5kX3Rvb2xfYXhpcwBhcmNfYXhpcwBhcmNfY2VudGVyAGFyY19yYWRpdXMA"+
        "dG9sZXJhbmNlAHRpbWVzAFNoYXBlAENyZWF0ZUhlbGljYWxNb3Rpb24AQ2lyY3VsYXJNb3Rpb24AQ3JlYXRlQ2lyY3VsYXJNb3Rpb24ARW5kVG9vbFBhdGgAQXBwZW5k"+
        "VWRlAFBhdGhFdmVudABHZXRMYXN0RXZlbnQAVWRlAEdldFVkZQBVZGVQYXJhbWV0ZXIAR2V0UGFyYW1ldGVyAHNldF9PcHRpb25UZXh0AHNldF9QYXJhbWV0ZXJBY3Rp"+
        "dmUAc2V0X0RvdWJsZVZhbHVlAFNldFVkZQBnZXRfTnVtYmVyT2ZUb29scGF0aEV2ZW50cwBDYW1QYXRoTW90aW9uU2hhcGVUeXBlAElzVG9vbHBhdGhFdmVudEFNb3Rp"+
        "b24ARGVsZXRlT25lRXZlbnQAR2V0VG9vbHBhdGhFdmVudFR5cGUAR2V0UGF0aABTYXZlUGF0aABQYXRoTGluZWFyTW90aW9uAE5ld1BhdGhMaW5lYXJNb3Rpb24AUGF0"+
        "aENpcmN1bGFyTW90aW9uAE5ld1BhdGhDaXJjdWxhck1vdGlvbgBQYXRoSGVsaXhNb3Rpb24ATmV3UGF0aEhlbGl4TW90aW9uAHNldF9FbmRQb2ludABzZXRfVG9vbEF4"+
        "aXMAc2V0X01vdGlvblR5cGUAc2V0X0lzQ3VzdG9tRmVlZHJhdGUAQ2FtUGF0aEZlZWRVbml0VHlwZQBTZXRGZWVkcmF0ZQBBcHBlbmRMaW5lYXJNb3Rpb24Ac2V0X0Fy"+
        "Y0NlbnRlcgBzZXRfQXJjUmFkaXVzAHNldF9BcmNBeGlzAENhbVBhdGhEaXIAc2V0X0RpcmVjdGlvbgBzZXRfTnVtYmVyT2ZSZXZvbHV0aW9ucwBBcHBlbmRIZWxpeE1v"+
        "dGlvbgBBcHBlbmRDaXJjdWxhck1vdGlvbgBBc2syZFZhbHVlAEdldEZpcnN0RXZlbnQAR2V0TmV4dABUcmFuc2llbnRPYmplY3QASXNUb29scGF0aEV2ZW50VWRlAFN0"+
        "cmluZ0NvbXBhcmlzb24ARXF1YWxzAGdldF9Eb3VibGVWYWx1ZQBnZXRfT3B0aW9uVGV4dABHZXRMaW5lYXJNb3Rpb24AR2V0Q2lyY3VsYXJNb3Rpb24AR2V0SGVsaXhN"+
        "b3Rpb24AZ2V0X0VuZFBvaW50AEdldEZlZWRyYXRlAGdldF9OdW1iZXJPZlJldm9sdXRpb25zAGdldF9EaXJlY3Rpb24AZ2V0X0FyY0NlbnRlcgBnZXRfQXJjUmFkaXVz"+
        "AEFwcGVuZExpbmUAQXBwZW5kAFNldEludFZhbHVlAFNldERvdWJsZVZhbHVlAFNldDJkVmFsdWUAU2Vzc2lvbgBHZXRTZXNzaW9uAFBhcnRDb2xsZWN0aW9uAGdldF9Q"+
        "YXJ0cwBnZXRfV29yawBVbmRvTWFya0lkAE1hcmtWaXNpYmlsaXR5AFNldFVuZG9NYXJrAElzVG9vbFBhdGhMb2NrZWQAVXNlckRlZmluZWRPcHIAU2V0U3RhdHVzVG9S"+
        "ZWdlbmVyYXRlAEFza1BhdGhFeGlzdHMARGVsZXRlVG9vbFBhdGgARGVsZXRlVW5kb01hcmsAR2VuZXJhdGVUb29sUGF0aABHZXRTdGF0dXMAVW5kb1RvTWFyawBBZ2dy"+
        "ZWdhdGVFeGNlcHRpb24AR2V0UmVhbFVzZXJBdHRyaWJ1dGUAPFNhdmU+Yl9fMAA8U2F2ZT5iX18xAFVwZGF0ZQBPcHRpb24AU2V0VXNlckF0dHJpYnV0ZQBBY3Rpb25g"+
        "MgBEbGxJbXBvcnRBdHRyaWJ1dGUAdXNlcjMyLmRsbABnZGkzMi5kbGwAa2VybmVsMzIuZGxsAEVudmlyb25tZW50AGdldF9OZXdMaW5lAFJlbW92ZQBTeXN0ZW0uR2xv"+
        "YmFsaXphdGlvbgBDdWx0dXJlSW5mbwBnZXRfSW52YXJpYW50Q3VsdHVyZQBJRm9ybWF0UHJvdmlkZXIAQ29udGFpbnNLZXkAb3BfRXhwbGljaXQAZ2V0X0NhcGFjaXR5"+
        "AFR5cGUAUnVudGltZVR5cGVIYW5kbGUAR2V0VHlwZUZyb21IYW5kbGUATWFyc2hhbABTaXplT2YAZ2V0X0xlbmd0aABTaG93V2luZG93AFRyaW0ATnVtYmVyU3R5bGVz"+
        "AFRyeVBhcnNlADw+Y19fRGlzcGxheUNsYXNzNQBhcgBzYwBGdW5jYDIAPERyYXc+Yl9fMwBDUyQ8PjhfX2xvY2FsczYAPERyYXc+Yl9fNABUb0ludDY0AFB0clRvU3Ry"+
        "dWN0dXJlAEFsbG9jSEdsb2JhbABXcml0ZUludDMyAFdyaXRlSW50MTYAR2V0TGFzdFdpbjMyRXJyb3IAR0MAS2VlcEFsaXZlAEZyZWVIR2xvYmFsAFVGVWkAZ2V0X1Vp"+
        "AEdldERlZmF1bHRQYXJlbnQAQ0FNU2Vzc2lvbgBnZXRfQ0FNU2Vzc2lvbgBQYXRoRGlzcGxheQBnZXRfUGF0aERpc3BsYXkAU2hvd1Rvb2xQYXRoAC5jY3RvcgBnZXRf"+
        "SXNCYXRjaABMaXN0aW5nV2luZG93AGdldF9MaXN0aW5nV2luZG93AFdyaXRlTGluZQBOWEV4Y2VwdGlvbgBnZXRfRXJyb3JDb2RlAExvY2tVZ0FjY2VzcwBVbmxvY2tV"+
        "Z0FjY2VzcwA8PmNfX0Rpc3BsYXlDbGFzczMAQ1MkPD44X19sb2NhbHMyAFBvaW50QmFzZU1ldGhvZABob3cAdGFnAGFuc3dlcgA8UGljaz5iX18wAFBvaW50Q29uc3Ry"+
        "dWN0AEJhc2VQYXJ0AFVuaXRzAGdldF9QYXJ0VW5pdHMASXNDYW1TZXNzaW9uSW5pdGlhbGl6ZWQAR2V0Q2FtRXhpdE9iamVjdABTZXRTdGF0dXMAQXNrVWRvcABQdXJw"+
        "b3NlAEFza1B1cnBvc2UARW5jb2RpbmcAZ2V0X1VURjgAQ29udmVydABGcm9tQmFzZTY0U3RyaW5nAEdldFN0cmluZwAAIR0EQwQ7BDUEMgQ+BDkEIAA+BEIEQAQ1BDcE"+
        "PgQ6BC4AAQswAC4AIwAjACMAAAcgAC8AIAAAOx8EQAQ+BDIENQRABEwEQgQ1BCAARwQ4BEEEOwQ+BDIESwQ1BCAAPwQwBEAEMAQ8BDUEQgRABEsELgABYygEMAQzBCAA"+
        "WABZACAANAQ+BDsENgQ1BD0EIAAxBEsEQgRMBCAAMQQ+BDsETARIBDUEIAA9BEMEOwRPBCAAOAQgADQEPgQgADgAMAAlACAANAQ4BDAEPAQ1BEIEQAQwBC4AAX8fBEAE"+
        "PgQyBDUEQARMBEIENQQgADMEOwRDBDEEOAQ9BEMELAAgAD8EQAQ4BD8EQwRBBDoEOAQgADgEIABIBDAEMwQgAFoALgAgABQEPgQ/BEMEQQQ6BDAENQRCBEEETwQgADQE"+
        "PgQgADEAMAAwADAAIABBBDsEPgRRBDIELgABdRcEMAQ0BDAEOQRCBDUEIAA/BD4EOwQ+BDYEOARCBDUEOwRMBD0ESwQ1BCAAPwQ+BDQEMARHBDgELAAgAD4EMQQ+BEAE"+
        "PgRCBEsEIAA4BCAAPQQ1BD4EQgRABDgERgQwBEIENQQ7BEwEPQRLBDkEIABSAC4AASFIAGUAbABpAGMAYQBsACAARABpAGEAbQBlAHQAZQByAAAnTQBpAG4AaQBtAHUA"+
        "bQAgAFIAYQBtAHAAIABMAGUAbgBnAHQAaAAAgJcgABQgIAA0BDgEMAQ8BDUEQgRABCAAMgQ4BD0EQgQwBCAARgQ1BD0EQgRABDAEIABEBEAENQQ3BEsEIAA0BD4EOwQ2"+
        "BDUEPQQgADEESwRCBEwEIAAxBD4EOwRMBEgENQQgADAAIAA4BCAAPAQ1BD0ETARIBDUEIAA0BDgEMAQ8BDUEQgRABDAEIABEBEAENQQ3BEsELgABYU0AaQBuAGkAbQB1"+
        "AG0AIABSAGEAbQBwACAATABlAG4AZwB0AGgAIAA9BDUEIAA8BD4ENgQ1BEIEIAAxBEsEQgRMBCAAPgRCBEAEOARGBDAEQgQ1BDsETAQ9BD4EOQQuAAFFIwQ6BDAENgQ4"+
        "BEIENQQgADQEOwQ4BD0EQwQgAD0EMAQ6BDsEPgQ9BD0EPgQzBD4EIAAyBEAENQQ3BDAEPQQ4BE8ELgABgOMUBDsETwQgADIERQQ+BDQEMAQgAD8EPgQgADQEQwQzBDUE"+
        "IAA9BEMENgQ9BEsEIABPAHUAdAB3AGEAcgBkACwAIAAzBD4EQgQ+BDIEPgQ1BCAAOgRABEMEMwQ7BD4ENQQgAD4EQgQyBDUEQARBBEIEOAQ1BCAASAQ4BEAENQQgAEQE"+
        "QAQ1BDcESwQsACAAPwQ+BDsEPgQ2BDgEQgQ1BDsETAQ9BEsEOQQgAEAEMAQ0BDgEQwRBBCAAOAQgAEMEMwQ+BDsEIAA+BEIEIAAxALAAIAA0BD4EIAAxADgAMACwAC4A"+
        "AUsXBDAENAQwBDkEQgQ1BCAAQwQzBD4EOwQgADIEQAQ1BDcEMAQ9BDgETwQgAD4EQgQgADAALAAxALAAIAA0BD4EIAA0ADUAsAAuAAEjHwRDBEEEQgQwBE8EIAAzBDUE"+
        "PgQ8BDUEQgRABDgETwQuAAFFGgQ+BD0EQgRDBEAEIAA9BDUEIAA3BDAEPAQ6BD0EQwRCBCAAOAQ7BDgEIABBBDsEOARIBDoEPgQ8BCAAPAQwBDsELgABKx0ENQQ6BD4E"+
        "QARABDUEOgRCBD0EMARPBCAANARDBDMEMAQgAFgAWQAuAAEvFARDBDMEMAQgAFgAWQAgAD8EQAQ1BDIESwRIBDAENQRCBCAAMQA4ADAAsAAuAAGAgyEENQRCBDoEMAQg"+
        "AD4EMQRABDAEMQQ+BEIEOgQ4BCAAQQQ7BDgESAQ6BD4EPAQgADIENQQ7BDgEOgQwBC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAEgEMAQzBCAAWABZACAAOAQgAEAEMAQ3"+
        "BDwENQRABEsEIAAzBEAEMAQ9BDgELgABgI0jBDcEOgQ4BDkEIAA/BDUEQAQ1BEUEPgQ0BCAAMgQ9BDUEIAA0BD4EQQRCBEMEPwQ9BD4EOQQgAD4EMQQ7BDAEQQRCBDgE"+
        "LgAgABIESwQxBDUEQAQ4BEIENQQgAEQEQAQ1BDcEQwQgADwENQQ9BEwESAQ1BDMEPgQgADQEOAQwBDwENQRCBEAEMAQuAAGA6R4EQQRCBEAEPgQyBD4EOgQgADgEOwQ4"+
        "BCAAQwQ3BDoEMARPBCAAPwQ1BEAENQQ8BEsERwQ6BDAEIABABDAENwQ0BDUEOwRPBDUEQgQgADoEMARABDwEMAQ9BCAAPQQwBCAAPQQ1BDQEPgRBBEIEQwQ/BD0ESwQ1"+
        "BCAANAQ7BE8EIAA+BDQEPQQ+BDkEIABCBD4ERwQ6BDgEIAAyBEAENQQ3BDAEPQQ4BE8EIAA3BD4EPQRLBC4AIAAjBDwENQQ9BEwESAQ4BEIENQQgADQEOAQwBDwENQRC"+
        "BEAEIABEBEAENQQ3BEsELgABRx0ENQRCBCAANAQ+BD8EQwRBBEIEOAQ8BD4EMwQ+BCAAPwRDBEIEOAQgADwENQQ2BDQEQwQgADIEOARCBDoEMAQ8BDgELgABNSAEMAQ3"+
        "BEAESwQyBCAAQAQwBEEERwRRBEIEPQQ+BDMEPgQgADoEPgQ9BEIEQwRABDAELgABRR0ENQQ+BDQEPQQ+BDcEPQQwBEcEPQQ+BDUEIAA/BDUEQAQ1BEEENQRHBDUEPQQ4"+
        "BDUEIAA6BD4EPQRCBEMEQAQwBC4AAYDLEgRLBDEEQAQwBD0EPQRLBDkEIABCBDgEPwQgAD0ENQQgAEEEPgQyBD8EMAQ0BDAENQRCBCAAQQQgADoEPgQ9BEIEQwRABD4E"+
        "PAQuACAAEgRLBDEENQRABDgEQgQ1BCAAqwBTAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0ACAAtwAgABAEMgRCBD4EuwAgADgEOwQ4BCAAqwAfBD4EIAA6BD4EPQRCBEME"+
        "QARDBCAAQQQgAD4EQQRCBEAEPgQyBDoEMAQ8BDgEuwAuAAFTJARABDUENwQwBCAAQQQgAD8EQAQ4BD8EQwRBBDoEPgQ8BCAAPQQ1BCAAPwQ+BDwENQRJBDAENQRCBEEE"+
        "TwQgADIEIAA6BDAEQAQ8BDAEPQQuAAGAlSIEPgRHBDoEMAQgADIEQAQ1BDcEMAQ9BDgETwQgAD8EPgQ/BDAEOwQwBCAAPQQwBCAAPgRBBEIEQAQ+BDIEPgQ6BCwAIAA3"+
        "BDAEIAAzBEAEMAQ9BDgERgRDBCAAOAQ7BDgEIABBBDsEOARIBDoEPgQ8BCAAMQQ7BDgENwQ6BD4EIAA6BCAAQQRCBDUEPQQ6BDUELgABgKUSBDgEPQRCBD4EMgQwBE8E"+
        "IAA7BDgEPQQ4BE8EIAA3BDAENAQ1BDIEMAQ1BEIEIAAzBEAEMAQ9BDgERgRDBC4AIAAjBDwENQQ9BEwESAQ4BEIENQQgAEAEMAQ0BDgEQwRBBCAAMgQ4BD0EQgQwBCAA"+
        "OAQ7BDgEIAAyBEsEMQQ1BEAEOARCBDUEIAA0BEAEQwQzBEMETgQgAEIEPgRHBDoEQwQuAAGAqx0EMAQ6BDsEPgQ9BD0EPgQ1BCAAMgRABDUENwQwBD0EOAQ1BCAAPwQ1"+
        "BEAENQRBBDUEOgQwBDUEQgQgAEEEQgQ1BD0EOgRDBCAAOAQ7BDgEIAA+BEEEQgRABD4EMgQ+BDoELgAgABgENwQ8BDUEPQQ4BEIENQQgADQEOwQ4BD0EQwQsACAAQwQz"+
        "BD4EOwQgAFgAWQAgADgEOwQ4BCAAQgQ+BEcEOgRDBC4AAUEdBDUEIABDBDQEMAQ7BD4EQQRMBCAAPwQ+BEEEQgRABD4EOARCBEwEIABCBEAEMAQ1BDoEQgQ+BEAEOARO"+
        "BC4AAV8RBD4EOwQ1BDUEIAAzADAAMAAgADAAMAAwACAANAQyBDgENgQ1BD0EOAQ5BC4AIAAjBDIENQQ7BDgERwRMBEIENQQgAEgEMAQzBCAAWABZACAAOAQ7BDgEIABa"+
        "AC4AAT8dBDUEQgQgAD0EMARABEMENgQ9BD4EMwQ+BCAAMgQ4BEIEOgQwBCAANAQ7BE8EIABJAG4AdwBhAHIAZAAuAAF/HQQ1BCAAQwQ0BDAEOwQ+BEEETAQgADcEMAQ8"+
        "BDoEPQRDBEIETAQgAD0EMARABEMENgQ9BEsEOQQgAD8EQAQ+BEUEPgQ0BC4AIAAfBEAEPgQyBDUEQARMBEIENQQgADoEPgQ9BEIEQwRABCAAOAQgAEgEMAQzBCAAWABZ"+
        "AC4AAW0UBDsETwQgAEkAbgB3AGEAcgBkACAAMgRLBDEENQRABDgEQgQ1BCAAUgBhAG0AcAAgAG8AbgAgAFMAaABhAHAAZQAsACAAUABsAHUAbgBnAGUAIAA4BDsEOAQg"+
        "AEgAZQBsAGkAYwBhAGwALgABgNkSBDgEPQRCBCAAPQQ1BCAAPwQ+BDwENQRJBDAENQRCBEEETwQgAEMEIAAyBD0ENQRIBD0ENQQzBD4EIAA/BEAEPgRFBD4ENAQwBC4A"+
        "IAAjBDwENQQ9BEwESAQ4BEIENQQgAEgAZQBsAGkAYwBhAGwAIABEAGkAYQBtAGUAdABlAHIALAAgAEEEPAQ1BD0EOARCBDUEIABCBD4ERwQ6BEMEIAA4BDsEOAQgADIE"+
        "SwQxBDUEQAQ4BEIENQQgAFIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUALgABfVIAZQBnAGkAbwBuACAAUwB0AGEAcgB0ACAAUABvAGkAbgB0AHMAIAA4BCAAUwB0AGEA"+
        "cgB0ACAAYQB0ACAAQQByAGMAIABDAGUAbgB0AGUAcgAgADcEMAQ0BDAETgRCBCAAQAQwBDcEPQRLBDUEIABCBD4ERwQ6BDgELgABgN8eBD8EQwRBBDoEMAQ9BDgENQQg"+
        "AEQEQAQ1BDcESwQgADIESwRFBD4ENAQ4BEIEIAA3BDAEIAA/BEAENQQ0BDUEOwRLBCAAPgRCBDIENQRABEEEQgQ4BE8ELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAUgBl"+
        "AGcAaQBvAG4AIABTAHQAYQByAHQAIABQAG8AaQBuAHQAcwAsACAAUwB0AGEAcgB0ACAAYQB0ACAAQQByAGMAIABDAGUAbgB0AGUAcgAgADgEIABCAGwAYQBuAGsAIABT"+
        "AHQAbwBjAGsALgABgMkSBCAAPgRCBDIENQRABEEEQgQ4BDgEIAA9BDUEIABFBDIEMARCBDAENQRCBCAAPAQ1BEEEQgQwBCAANAQ7BE8EIABNAGkAbgBpAG0AdQBtACAA"+
        "QwBsAGUAYQByAGEAbgBjAGUALgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAANwQwBDcEPgRABCAAMgQgAE8AcABlAG4AIABBAHIAZQBhACAAOAQgADQEOAQwBDwENQRCBEAE"+
        "IAA+BEIEMgQ1BEAEQQRCBDgETwQuAAGA0x0EMARHBDAEOwQ+BCAANARDBDMEOAQgAD0ENQQgAD8EPgQ8BDUESQQwBDUEQgRBBE8EIABDBCAAPgRCBDIENQRABEEEQgQ4"+
        "BE8EIAA4BDsEOAQgAD8ENQRABDUEQQQ1BDoEMAQ1BEIEIAAzBEAEMAQ9BDgERgRDBC4AIAAjBDwENQQ9BEwESAQ4BEIENQQgAFIAYQBkAGkAdQBzACAAOAQ7BDgEIABB"+
        "AHIAYwAgAEEAbgBnAGwAZQAgADIEIABPAHAAZQBuACAAQQByAGUAYQAuAAFnHQQ1BCAAQwQ0BDAEOwQ+BEEETAQgAEEEPgQ/BEAETwRHBEwEIAA0BEMEMwRDBCAAQQQ+"+
        "BCAAQQQ/BDgEQAQwBDsETAROBCAAPwQ+BCAAOgQwBEEEMARCBDUEOwRMBD0EPgQ5BC4AAYCtEgQ4BD0EQgQgADcEMAQ0BDUEMgQwBDUEQgQgAEEEQgQ1BD0EOgRDBCAA"+
        "OAQ7BDgEIAA+BEEEQgRABD4EMgQ+BDoELgAgACMEPAQ1BD0ETARIBDgEQgQ1BCAANAQ4BDAEPAQ1BEIEQAQgADgEOwQ4BCAAOAQ3BDwENQQ9BDgEQgQ1BCAAUgBlAGcA"+
        "aQBvAG4AIABTAHQAYQByAHQAIABQAG8AaQBuAHQAcwAuAAGAvR0ENQQgAEMENAQwBDsEPgRBBEwEIAA/BEAEPgQyBDUEQQRCBDgEIAA6BDAEQQQwBEIENQQ7BEwEPQRD"+
        "BE4EIAA0BEMEMwRDBCAAOgQgAD0EMARHBDAEOwRDBCAAQQQ/BDgEQAQwBDsEOAQuACAAGAQ3BDwENQQ9BDgEQgQ1BCAAQgQ+BEcEOgRDBCAAMgRFBD4ENAQwBCAAOAQ7"+
        "BDgEIAA0BDgEMAQ8BDUEQgRABCAAMgQ4BD0EQgQwBC4AAT8dBDUENAQ+BEEEQgQwBEIEPgRHBD0ESwQ5BCAANwQwBDcEPgRABCAAWABZACAAMgQgAEIEPgRHBDoENQQg"+
        "AAFBLgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAUgAsACAAPwRABDgEPwRDBEEEOgQgADgEIAA6BD4EPQRCBEMEQAQuAAGAkx4EQgQyBDUEQARBBEIEOAQ1BCAAPQQ1BCAA"+
        "PgRBBEIEMAQyBDsETwQ1BEIEIAA8BDUEQQRCBDAEIAA0BDsETwQgAEEEPwQ4BEAEMAQ7BDgEIABBBCAATQRCBDgEPAQgADgEPQRBBEIEQARDBDwENQQ9BEIEPgQ8BCAA"+
        "OAQgAD8EQAQ4BD8EQwRBBDoEPgQ8BC4AAUEhBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAASAQwBDMEPgQyBCAANAQ7BE8EIABBBD8EOARABDAEOwQ4BC4AASshBDsE"+
        "OARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAMgQ4BEIEOgQ+BDIELgABayQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDkEIABSACAAQQQ7BDgESAQ6BD4EPAQgADwEMAQ7BCAA"+
        "NAQ7BE8EIAA0BDAEPQQ9BD4EMwQ+BCAAQwQzBDsEMAQgADoEMARABDwEMAQ9BDAELgABEx0EMAQgADIEOARCBDoENQQgAAFTIABEBDgEOgRBBDgEQAQ+BDIEMAQ9BD0E"+
        "SwQ5BCAAUgAgAD0ENQQgAD8EPgQ8BDUESQQwBDUEQgRBBE8ELgAgABwEMAQ6BEEEOAQ8BEMEPAQgAAE9IAA8BDwELgAgABgEQQQ/BD4EOwRMBDcEQwQ5BEIENQQgADAE"+
        "NAQwBD8EQgQ4BDIEPQRLBDkEIABSAC4AAYCHIwQzBD4EOwQgADoEPgQ9BEIEQwRABDAEIAA9BDUEIAAyBDwENQRJBDAENQRCBCAARAQ4BDoEQQQ4BEAEPgQyBDAEPQQ9"+
        "BEsEOQQgAFIALgAgABIESwQxBDUEQAQ4BEIENQQgADAENAQwBD8EQgQ4BDIEPQRLBDkEIABABDUENgQ4BDwELgABVyQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDkEIABS"+
        "ACAAPQQwBEAEQwRIBDAENQRCBCAANwQwBDcEPgRABCAANAQ+BCAAPgRBBEIEQAQ+BDIEOgQwBC4AAVcdBDUEIAA+BEEEQgQwBDsEPgRBBEwEIAA8BDUEQQRCBDAEIAA0"+
        "BDsETwQgAD8EQAQ+BEUEPgQ0BDAEIABGBDUEPQRCBEAEMAQgAEQEQAQ1BDcESwQuAAFTIQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgADoEPgQ9BEIEQwRABD4EMgQu"+
        "ACAAIwQyBDUEOwQ4BEcETARCBDUEIABIBDAEMwQgAFgAWQAuAAGAgyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAAyBDgEQgQ6BD4EMgQuACAAIwQyBDUEOwQ4BEcE"+
        "TARCBDUEIABIBDAEMwQgADgEOwQ4BCAAMgRLBDEENQRABDgEQgQ1BCAAPAQ1BD0ETARIBEMETgQgAD4EMQQ7BDAEQQRCBEwELgABPR0ENQQgAD0EMAQ5BDQENQQ9BD4E"+
        "IAA0BD4EQQRCBEMEPwQ9BEsERQQgADoEPgQ9BEIEQwRABD4EMgQuAAFJHQQ1BCAAPQQwBDkENAQ1BD0EIAAyBD0ENQRIBD0EOAQ5BCAAOgQ+BD0EQgRDBEAEIAA0BDsE"+
        "TwQgAEkAbgB3AGEAcgBkAC4AAWkeBDEEPQQwBEAEQwQ2BDUEPQQ+BCAAQQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgAD4EQQRCBDAEQgQ6BD4EMgQuACAAIwQ8BDUE"+
        "PQRMBEgEOARCBDUEIABIBDAEMwQgAFgAWQAuAAFBEgRLBDEENQRABDgEQgQ1BCAAMwRABEMEPwQ/BEMEIAAzBDUEPgQ8BDUEQgRABDgEOAQgAEEEIABNAEMAUwAuAAEv"+
        "IwRBBEIEMAQ9BD4EMgRDBCAAQgRABDUEMQRDBDUEQgRBBE8EIABNAEMAUwAuAAErHQQ1BDoEPgRABEAENQQ6BEIEPQRLBDUEIAA+BEEEOAQgAE0AQwBTAC4AATFQAGEA"+
        "cgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAsACAAOgQ+BD0EQgRDBEAEIAABBS4AIAAAOx0ENQQ4BDcEMgQ1BEEEQgQ9BEsEOQQgAEIEOAQ/BCAAPwQ7BD4EQQQ6BD4E"+
        "QQRCBDgEIABOAFgAIAABAy4AAICTHQQ1BDoEPgRABEAENQQ6BEIEPQQwBE8EIAA/BDsEPgRBBDoEPgRBBEIETAQuACAAIwQ6BDAENgQ4BEIENQQgAD8EOwQ+BEEEOgQ+"+
        "BEEEQgRMBCwAIAA/BDAEQAQwBDsEOwQ1BDsETAQ9BEMETgQgAFgAWQAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgABgNcfBDsEPgRBBDoEPgRBBEIETAQgAD0E"+
        "MAQ6BDsEPgQ9BDUEPQQwBCAAPgRCBD0EPgRBBDgEQgQ1BDsETAQ9BD4EIABYAFkAIAAyBEsEMQRABDAEPQQ9BD4EOQQgAE0AQwBTAC4AIAAfBEAEPgQyBDUEQARMBEIE"+
        "NQQgAFMAcABlAGMAaQBmAHkAIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADgEIABNAEMAUwAuACAAHQQ+BEAEPAQwBDsETAQgADIEIABNAEMAUwAgACgA"+
        "AQVHADcAAAUsACAAAAUpAC4AAEcXBDAENAQwBDkEQgQ1BCAARgBsAG8AbwByACAAMgQgAD4EOgQ9BDUEIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUAC4AAXMfBDsE"+
        "PgRBBDoEPgRBBEIETAQgAEYAbABvAG8AcgAgADQEPgQ7BDYEPQQwBCAAMQRLBEIETAQgAD8EMARABDAEOwQ7BDUEOwRMBD0EMAQgAFgAWQAgADIESwQxBEAEMAQ9BD0E"+
        "PgQ5BCAATQBDAFMALgABLx8EQAQ+BDIENQRABEwEQgQ1BCAAMgRLBEEEPgRCBEMEIABGAGwAbwBvAHIALgABgiUSBCAAUwBwAGUAYwBpAGYAeQAgAFAAYQByAHQAIABC"+
        "AG8AdQBuAGQAYQByAGkAZQBzACAAMgRLBDEENQRABDgEQgQ1BCAAMgQ1BEAERQQ9BDgENQQgADoEQAQ+BDwEOgQ4BCAAOgQwBEAEPAQwBD0EMAQgADgEIAA+BEEEQgRA"+
        "BD4EMgQ6BD4EMgQgADgEOwQ4BCAAMwRABDAEPQRMBCAANAQ9BDAEIABBBCAAPwQ7BD4EQQQ6BD4EQQRCBEwETgQgADMEQAQwBD0EOARGBCAAPQQwBCAAMgRLBEEEPgRC"+
        "BDUEIAAyBDUEQARFBDAELgAgABQEOwRPBCAAMgQ9BDUESAQ9BDUEOQQgADoEQAQ+BDwEOgQ4BCAAPAQ+BDYEPQQ+BCAAPgRBBEIEMAQyBDgEQgRMBCAAVABvAG8AbAAg"+
        "AFMAaQBkAGUAIAA9ACAASQBuAHMAaQBkAGUALgAgABIEPQRDBEIEQAQ1BD0EPQQ4BDUEIAA6BD4EPQRCBEMEQARLBCAAOARBBDoEOwROBEcEMAROBEIEQQRPBC4AIAAe"+
        "BEEEQgQwBDIETARCBDUEIABCAGwAYQBuAGsAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAPwRDBEEEQgRLBDwEOAQuACAAFAQ9BD4EIABDBDoEMAQ2BDgEQgQ1BCAARwQ1"+
        "BEAENQQ3BCAAUwBwAGUAYwBpAGYAeQAgAEYAbABvAG8AcgAuAAEpEgRLBEAEPgQ2BDQENQQ9BD0EMARPBCAAMwRABDAEPQQ4BEYEMAQuAAGAsx0EQwQ2BDUEPQQgAD4E"+
        "NAQ4BD0EIAA9BDAEQARDBDYEPQRLBDkEIAA6BD4EPQRCBEMEQAQuACAAHgRBBEIEQAQ+BDIEOgQ4BCAANAQ+BDsENgQ9BEsEIAA7BDUENgQwBEIETAQgADIEPQRDBEIE"+
        "QAQ4BCAAOAQgAD0ENQQgAEEEPgQ0BDUEQAQ2BDAEQgRMBCAANARABEMEMwQ4BEUEIAA6BD4EPQRCBEMEQAQ+BDIELgABWyEEOwQ4BEgEOgQ+BDwEIABBBDsEPgQ2BD0E"+
        "SwQ1BCAAMwRABDAEPQQ4BEYESwQuACAAIwQ/BEAEPgRBBEIEOARCBDUEIAAzBDUEPgQ8BDUEQgRABDgETgQuAAFBHQQwBDsEPgQ2BDUEPQQ4BDUEIABABFEEMQQ1BEAE"+
        "IABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAFFEwRABDAEPQQ4BEYESwQgADoEMARBBDAETgRCBEEETwQgADgEOwQ4BCAAPwQ1BEAENQRBBDUEOgQwBE4E"+
        "QgRBBE8ELgABgKVCAGwAYQBuAGsAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AIAASBEsEMQQ1BEAEOARCBDUEIABCBD4EOwRMBDoEPgQgAD4ENAQ4BD0EIAA3BDAEOgRA"+
        "BEsEQgRLBDkEIAA6BEAEQwQzBDsESwQ5BCAAOgQ+BD0EQgRDBEAEIAAzBD4EQgQ+BDIEPgQzBD4EIAA+BEIEMgQ1BEAEQQRCBDgETwQuAAFJHQRDBDYEPQQwBCAAPgQ6"+
        "BEAEQwQ2BD0EPgRBBEIETAQgADMEPgRCBD4EMgQ+BDMEPgQgAD4EQgQyBDUEQARBBEIEOARPBC4AATsSBEUEPgQ0BCAARwQ1BEAENQQ3BCAAQgBsAGEAbgBrACAAQgBv"+
        "AHUAbgBkAGEAcgBpAGUAcwAuACAAAR9QAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAAIUIAbABhAG4AawAgAEIAbwB1AG4AZABhAHIAaQBlAHMAAICFFAQ7BE8E"+
        "IAAzBD4EQgQ+BDIEPgQzBD4EIAA+BEIEMgQ1BEAEQQRCBDgETwQgAEMEOgQwBDYEOARCBDUEIABBBEIEPgRABD4EPQRDBCAATwB1AHQAcwBpAGQAZQAgACgAPAQwBEIE"+
        "NQRABDgEMAQ7BCAAQQQ9BDAEQARDBDYEOAQpAC4AAUMeBEIEOgRABEsEQgQwBE8EIAAzBEAEMAQ9BDgERgQwBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMA"+
        "LgABgOEUBDsETwQgAE0ASQBMAEwAXwBVAFMARQBSACAAVgAxAC4AMAAzACAAOARBBD8EPgQ7BEwENwRDBDkEQgQ1BCAAMAQyBEIEPgQ8BDAEQgQ4BEcENQRBBDoEQwRO"+
        "BCAAPwQ7BD4EQQQ6BD4EQQRCBEwEIAAzBEAEMAQ9BDgERgQuACAAEgQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQAIAA8BD4ENgQ9BD4EIAA3BDAENAQwBEIETAQg"+
        "AD8EOwQ+BEEEOgQ+BEEEQgRMBCAAMgRABEMERwQ9BEMETgQuAAE9HwRDBEEEQgQwBE8EIABBBEIEQAQ+BDoEMAQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBz"+
        "AC4AAV0dBDUEIAA9BDAEOQQ0BDUEPQQwBCAAOARBBEUEPgQ0BD0EMARPBCAAMwQ1BD4EPAQ1BEIEQAQ4BE8EIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAu"+
        "AAF9GARBBD8EPgQ7BEwENwRDBDkEQgQ1BCAARgQ1BD8EPgRHBDoEOAQgAD8EPgQ7BD0ESwRFBCAAQARRBDEENQRABCAAOAQ7BDgEIAA6BEAEOAQyBEsERQQgADIEIABQ"+
        "AGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAGAqRQEOwRPBCAAMgRFBD4ENAQwBCAAPwQ+BCAANARDBDMENQQgADIESwQxBDUEQAQ4BEIENQQgAD4EOgRABEME"+
        "NgQ9BD4EQQRCBEwEIAA4BDsEOAQgAEYENQQ/BD4ERwQ6BEMEIAA6BEAEQwQzBD4EMgRLBEUEIABABFEEMQQ1BEAEIAAzBD4EQgQ+BDIEPgQzBD4EIAA+BEIEMgQ1BEAE"+
        "QQRCBDgETwQuAAFbHwRABD4EMgQ1BEAETARCBDUEIAA6BD4EPgRABDQEOAQ9BDAEQgRLBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALAAgADoEPgQ9BEIE"+
        "QwRABCAAAXUuACAAEgRLBDEENQRABDgEQgQ1BCAAPwQ7BD4EQQQ6BEMETgQgAEYENQQ/BD4ERwQ6BEMELAAgAD8EMARABDAEOwQ7BDUEOwRMBD0EQwROBCAAWABZACAA"+
        "MgRLBDEEQAQwBD0EPQQ+BDkEIABNAEMAUwAuAAGApS0EOwQ1BDwENQQ9BEIESwQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAPQQwBEUEPgQ0BE8EQgRB"+
        "BE8EIAA9BDAEIABABDAENwQ9BEsERQQgADIESwRBBD4EQgQwBEUELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAPwQ7BD4EQQQ6BD4EQQRCBEwEIAA6BD4EPQRCBEMEQAQw"+
        "BCAAAS0SBEsEQAQ+BDYENAQ1BD0EPQQ+BDUEIABABDUEMQRABD4EIAA0BD0EMAQuAAE9HQQ1BD4ENAQ9BD4ENwQ9BDAERwQ9BEsEOQQgAEEEQgRLBDoEIAAzBEAEMAQ9"+
        "BDgERgQgADQEPQQwBC4AAYCJIAQwBDcEQARLBDIEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuACAAHwRABD4EMgQ1BEAETARCBDUELAAgAEcEQgQ+BCAA"+
        "MgRLBDEEQAQwBD0ESwQgAEYENQQ7BEsENQQgAEAEUQQxBEAEMAQgADgEIAA6BEAEOAQyBEsENQQuAAGAiRoEMAQ2BDQEMARPBCAAQQRCBEAEPgQ6BDAEIABQAGEAcgB0"+
        "ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADQEPgQ7BDYEPQQwBCAANwQwBDQEMAQyBDAEQgRMBCAAPgQ0BDgEPQQgADcEMAQ8BDoEPQRDBEIESwQ5BCAAOgQ+BD0EQgRD"+
        "BEAELgABfRQEOwRPBCAAPgQ/BDUEQAQwBEYEOAQ4BCAAVgAxAC4AMAAzACAAPwRABD4EMgQ1BEAETARCBDUEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAg"+
        "ADMEQARDBD8EPwRLBCAAMwQ1BD4EPAQ1BEIEQAQ4BDgELgABQR0ENQQ/BD4EOwQ9BEsENQQgADQEMAQ9BD0ESwQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBl"+
        "AHMALgABgQESBCAATQBhAGkAbgAgAJIhIABDAHUAdAAgAFAAYQB0AHQAZQByAG4AIAAyBEsEMQQ1BEAEOARCBDUEIABGAG8AbABsAG8AdwAgAFAAYQByAHQAIAA4BDsE"+
        "OAQgAEYAbwBsAGwAbwB3ACAAUABlAHIAaQBwAGgAZQByAHkALgAgACQEPgRABDwEQwQgAEEEPwQ4BEAEMAQ7BDgEIAA8BD4ENARDBDsETAQgAD4EPwRABDUENAQ1BDsE"+
        "TwQ1BEIEIAA/BD4EIAAzBEAEMAQ9BDgERgQwBDwELgAgABoEPgQ0BCAAQwB1AHQAIABQAGEAdAB0AGUAcgBuACAATgBYACAAAV0gABQgIAA3BDAENAQwBDkEQgQ1BCAA"+
        "NwQ9BDAERwQ1BD0EOAQ1BCAAMgQgADwEPAQgADgEOwQ4BCAAJQAgADQEOAQwBDwENQRCBEAEMAQgAEQEQAQ1BDcESwQuAAEjRgBlAGUAZABzACAAJgAgAFMAcABlAGUA"+
        "ZABzACAAkiEgAAEjLgAgABIESwQxBDUEQAQ4BEIENQQgADwEPAQvADwEOAQ9BAEBABUgADgEOwQ4BCAAJQAgAEMAdQB0AAEnLgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAA"+
        "PwQ+BDQEMARHBEMELgABgKsfBEAEPgQyBDUEQARMBEIENQQgAEYAZQBlAGQAcwAgACYAIABTAHAAZQBlAGQAcwAuACAAHQRDBDYEPQRLBCAAMAQ6BEIEOAQyBD0ESwQ1"+
        "BCAAPgQxBD4EQAQ+BEIESwQgADIEIABSAFAATQAgADgEIAAyBEAEMARJBDUEPQQ4BDUEIAA/BD4EIABHBDAEQQQ+BDIEPgQ5BCAAQQRCBEAENQQ7BDoENQQuAAFhHwRA"+
        "BD4EMgQ1BEAETARCBDUEIAA8BDAEOgRBBDgEPAQwBDsETAQ9BEsENQQgAD4EMQQ+BEAEPgRCBEsEIAAyBCAARgBlAGUAZABzACAAJgAgAFMAcABlAGUAZABzAC4AAXke"+
        "BEIEOgQ7BE4ERwQ4BEIENQQgAD4EPwRCBDgEPAQ4BDcEMARGBDgETgQgAD8EPgQ0BDAERwQ4BCAAPwRABDgEIABHAGUAbgBlAHIAYQB0AGUAIAA0BDsETwQgAFMAUABJ"+
        "AFIAQQBMAF8AUABPAEMASwBFAFQALgABB0MAdQB0AAANRQBuAGcAYQBnAGUAABFBAHAAcAByAG8AYQBjAGgAAA9SAGUAdAByAGEAYwB0AAB/FAQ7BE8EIABDAGwAZQBh"+
        "AHIAYQBuAGMAZQAgAEMEOgQwBDYEOARCBDUEIAA/BDsEPgRBBDoEPgRBBEIETAQsACAAPwQwBEAEMAQ7BDsENQQ7BEwEPQRDBE4EIABYAFkAIAAyBEsEMQRABDAEPQQ9"+
        "BD4EOQQgAE0AQwBTAC4AAYCDFAQ7BE8EIABDAGwAZQBhAHIAYQBuAGMAZQAgADIESwQxBDUEQAQ4BEIENQQgAEEAdQB0AG8AbQBhAHQAaQBjACAAOAQ7BDgEIABQAGwA"+
        "YQBuAGUAIAAyBCAAPgQ/BDUEQAQwBEYEOAQ4BCAAOwQ4BDEEPgQgADIEIABNAEMAUwAuAAGAkR8EOwQ+BEEEOgQ+BEEEQgRMBCAAQwBsAGUAYQByAGEAbgBjAGUAIAA0"+
        "BD4EOwQ2BD0EMAQgADEESwRCBEwEIAAyBEsESAQ1BCAAMwRABDAEPQQ4BEYEIAA4BCAAMwQwBDEEMARABDgEQgQ+BDIEIAA0BDUEQgQwBDsEOAQuACAAWgAgADIEIABN"+
        "AEMAUwAgAAENMAAuACMAIwAjACMAAA8sACAAMgQ1BEAERQQgAAFrHgRCBDoEOwROBEcEOARCBDUEIABDAHUAdABjAG8AbQAuACAAIQQ/BDgEQAQwBDsETAQgAEMENgQ1"+
        "BCAAQwRHBDgEQgRLBDIEMAQ1BEIEIABABDAENAQ4BEMEQQQgAEQEQAQ1BDcESwQuAAGAoSMEMQQ1BEAEOARCBDUEIABQAHIAZQBkAHIAaQBsAGwAIABQAG8AaQBuAHQA"+
        "cwAuACAAFAQ7BE8EIAA8BDUEQQRCBDAEIAAyBEUEPgQ0BDAEIAA3BDAENAQwBDkEQgQ1BCAAPgQ0BD0EQwQgAEIEPgRHBDoEQwQgAFIAZQBnAGkAbwBuACAAUwB0AGEA"+
        "cgB0ACAAUABvAGkAbgB0AHMALgABgNMSBCAATgBvAG4AIABDAHUAdAB0AGkAbgBnACAATQBvAHYAZQBzACAAPgRBBEIEMAQyBEwEQgQ1BCAAPgQ0BDgEPQQgAEIEOAQ/"+
        "BCAAMgRFBD4ENAQwBCAANAQ7BE8EIAAyBEEENQRFBCAAQwRABD4EMgQ9BDUEOQQuACAAFAQ7BE8EIAA/BDUEQAQyBD4EMwQ+BCAAMgRFBD4ENAQwBCAAMgRLBDEENQRA"+
        "BDgEQgQ1BCAAUwBhAG0AZQAgAGEAcwAgAEQAZQBmAGEAdQBsAHQALgABgKEUBDsETwQgADIERQQ+BDQEMAQgAEcENQRABDUENwQgAD4EQgQyBDUEQARBBEIEOAQ1BCAA"+
        "QgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADIESwQxBDUEQAQ4BEIENQQgAFAAYQB0AHQAZQByAG4AIABEAGkAcgBlAGMAdABpAG8AbgAgAJIhIABPAHUA"+
        "dAB3AGEAcgBkAC4AAYCfSQBuAGkAdABpAGEAbAAgAE8AcABlAG4AIABBAHIAZQBhACAAkiEgAFMAYQBtAGUAIABhAHMAIABEAGUAZgBhAHUAbAB0AC4AIAASBEUEPgQ0"+
        "BCAAPwQ+BCAANARDBDMENQQgAD8EQAQ4BDwENQQ9BE8ENQRCBEEETwQgAD0EMAQgADoEMAQ2BDQEPgQ8BCAAQwRABD4EMgQ9BDUELgABgMEUBDsETwQgADMEPgRCBD4E"+
        "MgQ+BDMEPgQgAD4EQgQyBDUEQARBBEIEOARPBCAAMgQgAEIAbABhAG4AawAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAAyBEsEMQQ1BEAEOARCBDUEIABOAG8AbgAgAEMA"+
        "dQB0AHQAaQBuAGcAIABNAG8AdgBlAHMAIACSISAARQBuAGcAYQBnAGUAIACSISAATwBwAGUAbgAgAEEAcgBlAGEAIACSISAAQQByAGMALgABJU8AcABlAG4AIABBAHIA"+
        "ZQBhACAAkiEgAFIAYQBkAGkAdQBzAAEjTQBpAG4AaQBtAHUAbQAgAEMAbABlAGEAcgBhAG4AYwBlAABRHwRABD4EMgQ1BEAETARCBDUEIABNAGkAbgBpAG0AdQBtACAA"+
        "QwBsAGUAYQByAGEAbgBjAGUAIAAyBCAATwBwAGUAbgAgAEEAcgBlAGEALgABgJcUBDsETwQgADMEPgRABDgENwQ+BD0EQgQwBDsETAQ9BD4EOQQgADQEQwQzBDgEIABP"+
        "AHAAZQBuACAAQQByAGUAYQAgADcEMAQ0BDAEOQRCBDUEIAA9BEMEOwQ1BDIESwQ1BCAAUgBhAG0AcAAgAEEAbgBnAGwAZQAgADgEIABTAHcAaQBuAGcAIABBAG4AZwBs"+
        "AGUALgABgKtOAG8AbgAgAEMAdQB0AHQAaQBuAGcAIABNAG8AdgBlAHMAIACSISAARQBuAGcAYQBnAGUAIACSISAAQwBsAG8AcwBlAGQAIABBAHIAZQBhAC4AIAASBEsE"+
        "MQQ1BEAEOARCBDUEIABIAGUAbABpAGMAYQBsACwAIABSAGEAbQBwACAAbwBuACAAUwBoAGEAcABlACAAOAQ7BDgEIABQAGwAdQBuAGcAZQAuAAGAsU4AbwBuACAAQwB1"+
        "AHQAdABpAG4AZwAgAE0AbwB2AGUAcwAgAJIhIABFAG4AZwBhAGcAZQAuACAAFwQwBDQEMAQ5BEIENQQgADIESwRBBD4EQgRDBCAAMgRFBD4ENAQwBCAAPgRCBCAAPwRA"+
        "BDUENARLBDQEQwRJBDUEMwQ+BCAAQwRABD4EMgQ9BE8EIAAoAFAAcgBlAHYAaQBvAHUAcwAgAEwAZQB2AGUAbAApAC4AARtFAG4AZwBhAGcAZQAgAEgAZQBpAGcAaAB0"+
        "AABXHwRABD4EMgQ1BEAETARCBDUEIAAyBEsEQQQ+BEIEQwQgADIERQQ+BDQEMAQgADIEIABOAG8AbgAgAEMAdQB0AHQAaQBuAGcAIABNAG8AdgBlAHMALgABgKkeBEEE"+
        "QgQwBDIETARCBDUEIAA+BDQEPQRDBCAAQgQ+BEcEOgRDBCAAUgBlAGcAaQBvAG4AIABTAHQAYQByAHQAIABQAG8AaQBuAHQAcwAgADgEOwQ4BCAAQwQ0BDAEOwQ4BEIE"+
        "NQQgAEIEPgRHBDoEOAQgADQEOwRPBCAAMAQyBEIEPgQ8BDAEQgQ4BEcENQRBBDoEPgQzBD4EIAAyBEUEPgQ0BDAELgABPR8EQAQ+BDIENQRABEwEQgQ1BCAAUgBlAGcA"+
        "aQBvAG4AIABTAHQAYQByAHQAIABQAG8AaQBuAHQAcwAuAAFZHQQ1BDoEPgRABEAENQQ6BEIEPQRLBDUEIAA6BD4EPgRABDQEOAQ9BDAEQgRLBCAAUgBlAGcAaQBvAG4A"+
        "IABTAHQAYQByAHQAIABQAG8AaQBuAHQAcwAuAAGBLxIENQRABEUEIAA6BDAEQAQ8BDAEPQQwBCAANwQwBDQEMARRBEIEIAA/BDsEPgRBBDoEPgRBBEIETAQgAFAAYQBy"+
        "AHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AIAASBEsEMQQ1BEAEOARCBDUEIAAyBDUEQARFBD0EOAQ1BCAAOgRABD4EPAQ6BDgEIAA4BDsEOAQgADcEMAQ0BDAEOQRC"+
        "BDUEIAA/BDsEPgRBBDoEPgRBBEIETAQgAD0EMAQgADIENQRABEUEQwQgADcEMAQzBD4EQgQ+BDIEOgQ4BC4AIAASBCAAUwBwAGUAYwBpAGYAeQAgAEYAbABvAG8AcgAg"+
        "AEMEOgQwBDYEOARCBDUEIAA0BD0EPgQuACAAWgAgADMEQAQwBD0EOARGBCAAAREsACAAWgAgADQEPQQwBCAAARUsACAAPwRABDgEPwRDBEEEOgQgAAGA1SgEMAQzBCAA"+
        "WgAgAD0ENQQgADwEPgQ2BDUEQgQgADEESwRCBEwEIAA+BEIEQAQ4BEYEMARCBDUEOwRMBD0ESwQ8BC4AIAAUBDsETwQgAD4ENAQ9BD4EMwQ+BCAAQQQ7BD4ETwQgAEME"+
        "IAA0BD0EMAQgADcEMAQ0BDAEOQRCBDUEIABDAG8AbQBtAG8AbgAgAEQAZQBwAHQAaAAgAD0AIAAwACAAOAQ7BDgEIAAyBEsEMQQ1BEAEOARCBDUEIABGAGwAbwBvAHIA"+
        "IABPAG4AbAB5AC4AAYEJEgQgAEMAdQB0ACAARABlAHAAdABoACAAPgRBBEIEMAQyBEwEQgQ1BCAAQgQ+BDsETAQ6BD4EIABDAG8AbQBtAG8AbgAgAEQAZQBwAHQAaAAu"+
        "ACAAHAQ4BD0EOAQ8BDAEOwRMBD0ESwQ5BCAASAQwBDMELAAgAD4EQgQ0BDUEOwRMBD0ESwQ1BCAAPgRCBEEEQgRDBD8ESwQgAEEEMgQ1BEAERQRDBCAAOAQgAEEEPQQ4"+
        "BDcEQwQgADgEIAA/BEAEOARABDAESQQ1BD0EOAQ1BCAAPwRABDgEPwRDBEEEOgQwBCAAPQQ1BCAAPwQ+BDQENAQ1BEAENgQ4BDIEMAROBEIEQQRPBC4AAYDBEgQgAEMA"+
        "dQB0ACAARABlAHAAdABoACAAMgRLBDEENQRABDgEQgQ1BCAAQwBvAG4AcwB0AGEAbgB0AC4AIAAUBDsETwQgAD4ENAQ9BD4EMwQ+BCAAQQQ7BD4ETwQgADcEMAQ0BDAE"+
        "OQRCBDUEIABDAG8AbQBtAG8AbgAgAEQAZQBwAHQAaAAgAD0AIAAwACAAOAQ7BDgEIAAyBEsEMQQ1BEAEOARCBDUEIABGAGwAbwBvAHIAIABPAG4AbAB5AC4AAYEDFAQ7"+
        "BE8EIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUACAANwQwBDQEMAQyBDAEOQRCBDUEIAA6BDAEQAQ8BDAEPQQgADgEIAA+BEEEQgRABD4EMgQ6BDgEIAAyBCAAUABh"+
        "AHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgAgAB4EQgQ0BDUEOwRMBD0ESwQ1BCAAQwBoAGUAYwBrACAAOAQgAFQAcgBpAG0AIABCAG8AdQBuAGQAYQByAGkAZQBz"+
        "ACAAPQQ1BCAAPwQ+BDQENAQ1BEAENgQ4BDIEMAROBEIEQQRPBC4AIAAeBDEEPQQwBEAEQwQ2BDUEPQQ+BCAAASFRAE0AXwBTAFAASQBSAEEATABfAFAATABBAE4AQQBS"+
        "AABdHgRCBEEEQwRCBEEEQgQyBEMENQRCBCAAUABvAHMAdABUAG8AbwBsAFAAYQB0AGgARQB4AGkAdAAgAFEATQBfAFMAUABJAFIAQQBMAF8AUABMAEEATgBBAFIALgAB"+
        "gJsUBDsETwQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQAIAA9BEMENgQ9BDAEIABEBDgEOgRBBDgEQAQ+BDIEMAQ9BD0EMARPBCAAPgRBBEwEIAA4BD0EQQRCBEAE"+
        "QwQ8BDUEPQRCBDAEIAAyBDQEPgQ7BEwEIAArAFoAIAAyBEsEMQRABDAEPQQ9BD4EOQQgAE0AQwBTAC4AAYEBHgRCBDoEOwROBEcEOARCBDUEIAA0BD4EPwQ+BDsEPQQ4"+
        "BEIENQQ7BEwEPQRLBDUEIAA/BEAEPgRFBD4ENARLBCwAIAA+BDEEQAQwBDEEPgRCBDoEQwQgAEIEPgQ7BEwEOgQ+BCAAQQRCBDUEPQQ+BDoELAAgADIARAAgAEkAUABX"+
        "ACAAOAQgAEEEPAQ1BEkENQQ9BDgENQQgADQEPQQwBC4AIAAhBDwENQRJBDUEPQQ4BDUEIAA0BD0EMAQgADcEMAQ0BDAEUQRCBEEETwQgAEcENQRABDUENwQgAEYAaQBu"+
        "AGEAbAAgAEYAbABvAG8AcgAgAFMAdABvAGMAawAuAAFlFAQ7BE8EIABDAHUAdAAgAEQAaQByAGUAYwB0AGkAbwBuACAAMgRLBDEENQRABDgEQgQ1BCAAQwBsAGkAbQBi"+
        "ACAAOAQ7BDgEIABDAG8AbgB2AGUAbgB0AGkAbwBuAGEAbAAuAAGA3RIESwQxBDUEQAQ4BEIENQQgAEMAdQB0ACAAUABhAHQAdABlAHIAbgAgAJIhIABGAG8AbABsAG8A"+
        "dwAgAFAAZQByAGkAcABoAGUAcgB5ACAAOAQgAFAAYQB0AHQAZQByAG4AIABEAGkAcgBlAGMAdABpAG8AbgAgAJIhIABPAHUAdAB3AGEAcgBkACAAOAQ7BDgEIABJAG4A"+
        "dwBhAHIAZAAuACAAQQB1AHQAbwBtAGEAdABpAGMAIAA9BDUEIAA/BD4ENAQ0BDUEQAQ2BDgEMgQwBDUEQgRBBE8ELgABEVMAdABlAHAAbwB2AGUAcgAAXxQEOwRPBCAA"+
        "UwB0AGUAcABvAHYAZQByACAAMgRLBDEENQRABDgEQgQ1BCAAQwBvAG4AcwB0AGEAbgB0ACAAOAQ7BDgEIAAlACAAVABvAG8AbAAgAEYAbABhAHQALgABHUMAbwByAG4A"+
        "ZQByACAAQwBvAG4AdAByAG8AbAAAgJcUBDsETwQgAEIAbABhAG4AawAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAAyBEsEMQQ1BEAEOARCBDUEIABPAHUAdABzAGkAZABl"+
        "ACAAMQQ1BDcEIAA0BD4EPwQ+BDsEPQQ4BEIENQQ7BEwEPQQ+BDMEPgQgAEEEPAQ1BEkENQQ9BDgETwQgADoEPgQ9BEIEQwRABDAELgABUUIAbABhAG4AawAgAFMAdABv"+
        "AGMAawAgADQEPgQ7BDYENQQ9BCAAMQRLBEIETAQgAD0ENQQ+BEIEQAQ4BEYEMARCBDUEOwRMBD0ESwQ8BC4AAYCbIQQgAEMERwRRBEIEPgQ8BCAAQgBsAGEAbgBrACAA"+
        "UwB0AG8AYwBrACAAOAQgADcEMAQ3BD4EQAQwBCAARARABDUENwQwBCAAPQQ1BCAAPwRABD4ERQQ+BDQEOARCBCAAMgQgAD4EQgQyBDUEQARBBEIEOAQ1BCAAQgBsAGEA"+
        "bgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAGAtx4EQgQyBDUEQARBBEIEOAQ1BCAAQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADIESwRFBD4ENAQ4"+
        "BEIEIAA3BDAEIAA/BEAENQQ0BDUEOwRLBCAAOgQwBEAEPAQwBD0EMAQgADgEOwQ4BCAAPwQ1BEAENQRBBDUEOgQwBDUEQgQgAD4EQQRCBEAEPgQyBD4EOgQgADsEOAQx"+
        "BD4EIAA/BEAEOAQ/BEMEQQQ6BC4AAU0dBEMENgQ9BDAEIAA6BD4EPQRGBDUEMgQwBE8EIABEBEAENQQ3BDAEIABBBCAAPwQ7BD4EQQQ6BDgEPAQgAEIEPgRABEYEPgQ8"+
        "BC4AAVsiBEAENQQxBEMENQRCBEEETwQgAD8EQAQwBDIEPgRABDUENgRDBEkEMARPBCAARARABDUENwQwBCAAQQQgADIEQAQwBEkENQQ9BDgENQQ8BCAAQwBMAFcALgAB"+
        "gLkfBEAEPgQyBDUEQARMBEIENQQgAEQALgAgABIEIABNBEIEPgQ5BCAAMgQ1BEAEQQQ4BDgEIAA9BEMENgQ9BDAEIABGBDgEOwQ4BD0ENARABDgERwQ1BEEEOgQwBE8E"+
        "IABEBEAENQQ3BDAEIABBBCAAPwQ7BD4EQQQ6BDgEPAQgAEIEPgRABEYEPgQ8BCAAMQQ1BDcEIABDBDMEOwQ+BDIEPgQzBD4EIABABDAENAQ4BEMEQQQwBC4AAWEUBDsE"+
        "OAQ9BDAEIABABDUENgRDBEkENQQ5BCAARwQwBEEEQgQ4BCAAPAQ1BD0ETARIBDUEIAAzBDsEQwQxBDgEPQRLBCAARARABDUENwQ1BEAEPgQyBDAEPQQ4BE8ELgABYyEE"+
        "OwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAA0BDIEOAQ2BDUEPQQ4BDkELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAASAQwBDMEIAA4BCAAMgRABDUENwQwBD0EOAQ1BC4A"+
        "AU8hBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAPgRCBEAENQQ3BDoEPgQyBCAAPQQwBEAEQwQ2BD0EPgQzBD4EIAAyBDgEQgQ6BDAELgABYxQEOwRPBCAAUgBhAG0A"+
        "cAAgAG8AbgAgAFMAaABhAHAAZQAgAD0EQwQ2BDUEPQQgADcEMAQ8BDoEPQRDBEIESwQ5BCAAMgQ9BDUESAQ9BDgEOQQgAD8EQAQ+BEUEPgQ0BC4AAXkhBDsEOARIBDoE"+
        "PgQ8BCAANAQ7BDgEPQQ9BD4ENQQgADIEQAQ1BDcEMAQ9BDgENQQgAD8EPgQgADoEPgQ9BEIEQwRABEMELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAQwQzBD4EOwQgADgE"+
        "IABIBDAEMwQgAFoALgABfR8EQAQ1BDIESwRIBDUEPQQgADsEOAQ8BDgEQgQgADQEMgQ4BDYENQQ9BDgEOQQgAFIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUALgAgAB8E"+
        "QAQ+BDIENQRABEwEQgQ1BCAAQwQzBD4EOwQgADgEIABIBDAEMwQgAFoALgABcVIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUAIAAyBEsERQQ+BDQEOARCBCAANwQwBCAA"+
        "MwRABDAEPQQ4BEYEQwQgADsEOAQxBD4EIAA3BDAENAQ1BDIEMAQ1BEIEIAA+BEEEQgRABD4EMgQ+BDoELgABUR0ENQQgAD8EPgQ0BEIEMgQ1BEAENgQ0BDUEPQQwBCAA"+
        "NAQ7BDgEPQQwBCAAQQQ/BEMEQQQ6BDAEIAA/BD4EIAA6BD4EPQRCBEMEQARDBC4AAX8hBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAMgQ4BEIEOgQ+BDIEIAAyBEAE"+
        "NQQ3BDAEPQQ4BE8ELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAANAQ4BDAEPAQ1BEIEQAQsACAAQwQzBD4EOwQgADgEIABIBDAEMwQgAFoALgABgJEhBDsEOARIBDoEPgQ8"+
        "BCAAPAQ9BD4EMwQ+BCAANAQyBDgENgQ1BD0EOAQ5BCAAMgQ4BD0EQgQ+BDIEPgQzBD4EIAAyBEUEPgQ0BDAELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAANAQ4BDAEPAQ1"+
        "BEIEQAQsACAAQwQzBD4EOwQgADgEIABIBDAEMwQgAFoALgABRR8EQAQ+BDIENQRABEwEQgQ1BCAAMQQ1BDcEPgQ/BDAEQQQ9BEMETgQgADIESwRBBD4EQgRDBCAAOAQg"+
        "AE0AQwBTAC4AAWchBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAMgQ4BEIEOgQ+BDIEIAAyBEAENQQ3BDAEPQQ4BE8ELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAPwQw"+
        "BEAEMAQ8BDUEQgRABEsELgABVx8EQAQ+BDIENQRABEwEQgQ1BCAANAQ7BDgEPQRDBCAAOAQgAEMEMwQ+BDsEIAA9BDAEOgQ7BD4EPQQ9BD4EMwQ+BCAAMgRABDUENwQw"+
        "BD0EOARPBC4AATMdBDUEOAQ3BDIENQRBBEIEPQRLBDkEIABCBDgEPwQgADIEQAQ1BDcEMAQ9BDgETwQuAAETUQBNAF8AUwBQAEkAUgBBAEwAADsdBEMENgQ9BDAEIAA+"+
        "BD8ENQRABDAERgQ4BE8EIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUAC4AAUMdBDAENwQ9BDAERwRMBEIENQQgAD8EOwQ+BEEEOgRDBE4EIAA6BD4EPQRGBDUEMgRD"+
        "BE4EIABEBEAENQQ3BEMELgABgOMtBEIEPgQgAD4EPwQ1BEAEMARGBDgETwQgADgENwQgAEEEQgQwBEAEPgQzBD4EIABIBDAEMQQ7BD4EPQQwBCAAMQQ1BDcEIAA9BDAE"+
        "QQRCBEAEPgQ1BDoELgAgACEEPgQ3BDQEMAQ5BEIENQQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQAIAA4BDcEIABRAE0AXwBTAFAASQBSAEEATAAgAFYAMQAuADEA"+
        "MQAgADgEIABDBDoEMAQ2BDgEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABEsEIAAyBCAATgBYAC4AASNOAFgAIAA9BDUEIAAyBEsENAQwBDsEIAA/BEMEQgRMBC4AAQ9zAHAA"+
        "aQBuAGQAbABlAAAdYwBvAG0AbQBhAG4AZABfAHMAdABhAHQAdQBzAAANQQBjAHQAaQB2AGUAABlzAHAAaQBuAGQAbABlAF8AbQBvAGQAZQAAB1IAUABNAAAjcwBwAGkA"+
        "bgBkAGwAZQBfAGQAaQByAGUAYwB0AGkAbwBuAAAHQwBMAFcAABtzAHAAaQBuAGQAbABlAF8AcwBwAGUAZQBkAAAncwBwAGkAbgBkAGwAZQBfAG0AYQB4AGkAbQB1AG0A"+
        "XwByAHAAbQAAgKkSBCAAPwRDBEIEOAQgADUEQQRCBEwEIAA0BD4EPwQ+BDsEPQQ4BEIENQQ7BEwEPQRLBDUEIAA6BD4EPAQwBD0ENARLBC4AIAAjBDEENQRABDgEQgQ1"+
        "BCAAVQBEAEUAIAA4BCAAPQQ1BEEEQgQwBD0ENAQwBEAEQgQ9BEsENQQgAEEEPgQxBEsEQgQ4BE8EIAA4BDcEIAA+BD8ENQRABDAERgQ4BDgELgABPU4AWAAgAD0ENQQg"+
        "ADIENQRABD0EQwQ7BCAAPwRDBEIETAQgADQEOwRPBCAAPgRHBDgEQQRCBDoEOAQuAAFFHQQ1BCAAQwQ0BDAEOwQ+BEEETAQgAD8EQAQ+BDIENQRABDgEQgRMBCAAPgRH"+
        "BDgEQQRCBDoEQwQgAD8EQwRCBDgELgABSR4EQQRCBDAEOwQ4BEEETAQgAEEEPgQxBEsEQgQ4BE8EIAA/BD4EPAQ4BDwEPgQgADwEMARABDoENQRABD4EMgQgAE4AWAAu"+
        "AAE5TgBYACAAPQQ1BCAAMgRLBDQEMAQ7BCAAPwRDBEIETAQgADQEOwRPBCAANwQwBD8EOARBBDgELgABd04AWAAgAD0ENQQgAD8EPgQ0BEIEMgQ1BEAENAQ4BDsEIAA0"+
        "BD4EPwRDBEEEOgQ4BCAANARDBDMELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABEsEIAA+BD8ENQRABDAERgQ4BDgELgABP04AWAAgADgENwQ8"+
        "BDUEPQQ4BDsEIAA6BD4EOwQ4BEcENQRBBEIEMgQ+BCAANAQyBDgENgQ1BD0EOAQ5BC4AAV0eBDEEPQQwBEAEQwQ2BDUEPQRLBCAAPwQ+BEEEQgQ+BEAEPgQ9BD0EOAQ1"+
        "BCAAOgQ+BDwEMAQ9BDQESwQgAD8ENQRABDUENAQgAEEEPwQ4BEAEMAQ7BEwETgQuAAFxHQQ1BEIEIAA6BD4EPAQwBD0ENARLBCAAPgQxBD4EQAQ+BEIEPgQyBCAAQQQ/"+
        "BDgEQAQwBDsEOAQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA/BD4ENAQ6BDsETgRHBDUEPQQ4BDUEIABEAEwATAAuAAFTHwRABD4EMgQ1BEAETARCBDUEIAA+BDEEPgRA"+
        "BD4EQgRLBCAAOAQgAD0EMAQ/BEAEMAQyBDsENQQ9BDgENQQgAEgEPwQ4BD0ENAQ1BDsETwQuAAExTgBYACAAOAQ3BDwENQQ9BDgEOwQgAEIEOAQ/BCAANAQyBDgENgQ1"+
        "BD0EOARPBCAAAW8fBEAEPgQyBDUEQAQ6BDAEIAA6BD4EPgRABDQEOAQ9BDAEQgQgADgEOwQ4BCAAPwQ+BDQEMARHBDgEIAA/BD4EQQQ7BDUEIAA3BDAEPwQ4BEEEOAQg"+
        "AD0ENQQgAD8EQAQ+BDkENAQ1BD0EMAQuAAFFTgBYACAAOAQ3BDwENQQ9BDgEOwQgAEMEMwQ+BDsEIAAyBDgEPQRCBD4EMgQ+BDMEPgQgAEMERwQwBEEEQgQ6BDAELgAB"+
        "NU4AWAAgADgENwQ8BDUEPQQ4BDsEIAA/BDAEQAQwBDwENQRCBEAESwQgADQEQwQzBDgELgABQRcEMAQ/BDgEQQRMBCAAPgQ/BDUEQAQwBEYEOAQ4BCAAPQQ1BCAAPwQ+"+
        "BDQEQgQyBDUEQAQ2BDQENQQ9BDAELgABEx4EPwQ1BEAEMARGBDgETwQgAAFDIAAzBD4EQgQ+BDIEMAQuACAAHwQ1BEAENQRBBEcEUQRCBCAARwQ1BEAENQQ3BCAARwBl"+
        "AG4AZQByAGEAdABlAC4AAQ8tBEIEMAQ/BCAAFCAgAAEVHwRABD4EMwRABDAEPAQ8BDAEIAABGyAAIAAgALcAIAAgACAAHAQ1BEIEPgQ0BCAAASMgACAAIAC3ACAAIAAg"+
        "ABMENQQ+BDwENQRCBEAEOARPBCAAARcYBD0EQQRCBEAEQwQ8BDUEPQRCBCAAAREgACAAIAC3ACAAIAAgANgAARUgADwEPAQgACAAIAC3ACAAIAAgAAETEgRBBEIEQAQ1"+
        "BEcEPQQ+BDUEAREfBD4EPwRDBEIEPQQ+BDUEAUdTAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0ACAAIAAgALcAIAAgACAAWgAgADMEQAQwBD0EOARGBCAAMgQgAE0AQwBT"+
        "ACAAATcgACAAIAC3ACAAIAAgABcEMAQ0BDAEPQQ9BEsERQQgAD8EOwQ+BEEEOgQ+BEEEQgQ1BDkEIAABGyAAIAAgALcAIAAgACAAWgAgADQEPQQwBCAAARUfBD4EIAA6"+
        "BD4EPQRCBEMEQARDBAErHwRABE8EPAQ+BEMEMwQ+BDsETAQ9BDAETwQgAEEEPwQ4BEAEMAQ7BEwEASEhBD8EOARABDAEOwRMBCAAEARABEUEOAQ8BDUENAQwBAEdIAAg"+
        "ACAAtwAgACAAIAATBEAEMAQ9BDgERgQgAAEhIAAgACAAtwAgACAAIAAjBEcEMARBBEIEOgQ+BDIEIAABISAAIAAgALcAIAAgACAAFAQyBDgENgQ1BD0EOAQ5BCAAASda"+
        "ACAAMgQgAE0AQwBTACAAIAAgALcAIAAgACAAEgQ1BEAERQQgAAEvIAAgACAAtwAgACAAIAAUBD0EPgQgAEEEIAA/BEAEOAQ/BEMEQQQ6BD4EPAQgAAEbIAAgACAAtwAg"+
        "ACAAIAAeBEIEMgQ+BDQEIAABDSgEMAQzBCAAWgAgAAEhIAA8BDwEIAAgACAAtwAgACAAIAAhBDsEPgRRBDIEIAABHSAAIAAgALcAIAAgACAAKAQwBDMEIABYAFkAIAAB"+
        "FyAAPAQ8BCAAKAA3BDAENAQwBD0EIAABAykAACUfBEAEOAQ/BEMEQQQ6BCAAPQQwBCAAQQRCBDUEPQQ6BEMEIAABIyAAPAQ8BCAAIAAgALcAIAAgACAAHQQwBCAANAQ9"+
        "BD4EIAABLyAAPAQ8BCAAIAAgALcAIAAgACAAHgQxBEUEPgQ0BCAAQQRCBDUEPQQ6BDgEIAABETIESwQ6BDsETgRHBDUEPQQBDzIEOgQ7BE4ERwRRBD0EAQ9SACAAMgQg"+
        "AFgAWQAgAAEVEAQ0BDAEPwRCBDgEMgQ9BEsEOQQBGyQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDkEAT8gACAAIAC3ACAAIAAgACcEMARBBEIETAQgAEAEMAQ0BDgEQwRB"+
        "BD4EMgQgAEMEPAQ1BD0ETARIBDUEPQQwBAEfEgQ4BD0EQgQ+BDIEPgQ1BCwAIABGBDUEPQRCBEAEASMdBDAEOgQ7BD4EPQQ9BD4ENQQsACAAPQQwBEcEMAQ7BD4EASkS"+
        "BDUEQARCBDgEOgQwBDsETAQ9BD4ENQQsACAAPQQwBEcEMAQ7BD4EASsfBD4EIABCBEAEMAQ1BDoEQgQ+BEAEOAQ4BCwAIAA9BDAERwQwBDsEPgQBGSAAWABZACAAMgQg"+
        "AE0AQwBTACAAIAAgAAEPIAAgACAAtwAgACAAIAABCRAEMgRCBD4EAR8SBEsEMQRABDAEPQQ+BCAAMgRABEMERwQ9BEMETgQBNU8AdQB0AHcAYQByAGQAIAC3ACAAGAQ3"+
        "BCAARgQ1BD0EQgRABDAEIAA9BDAEQARDBDYEQwQBL0kAbgB3AGEAcgBkACAAtwAgACEEPQQwBEAEQwQ2BDgEIAAyBD0EQwRCBEAETAQBRycENQRABD0EPgQyBD4EOQQg"+
        "AEAENQQ2BDgEPAQgALcAIAAdBDAEQAQwBEEEQgQwBE4ESQQ4BDkEIABIBDAEMwQgAFgAWQABQ0IAbABhAG4AawAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAC3ACAAEgRF"+
        "BD4ENAQgAD8EPgQgADQEQwQzBDUEIABSAAEHIAC3ACAAAQOwAAENEgQ4BD0EQgQgANgAASUgADwEPAQgACAAIAC3ACAAIAAgACMEMwQ+BDsEIAA0BD4EIAABObAAIAAg"+
        "ACAAtwAgACAAIAASBEsERQQ+BDQEIAA/BD4EIAA6BDAEQQQwBEIENQQ7BEwEPQQ+BDkEAT1SAGEAbQBwACAAbwBuACAAUwBoAGEAcABlACAAIAAgALcAIAAgACAAHQQw"+
        "BDoEOwQ+BD0EIAA0BD4EIAABM7AAIAAgACAAtwAgACAAIAAcBDgEPQQ4BDwEMAQ7BEwEPQRLBDkEIAA/BEMEQgRMBCAAAQcgADwEPAQBFxQEOwQ4BD0EMAQgAEUEPgQ0"+
        "BDAEIAABGyAEMAQ0BDgEQwRBBCAAMgQ4BD0EQgQwBCAAASMgADwEPAQgACAAIAC3ACAAIAAgAB0EMAQ6BDsEPgQ9BCAAAR+wACAAIAAgALcAIAAgACAAEAQ3BDgEPARD"+
        "BEIEIAABBVMAIAAAISAAPgQxBC8APAQ4BD0EIAAgACAAtwAgACAAIABGACAAAS8gADwEPAQvADwEOAQ9BCAAIAAgALcAIAAgACAAHQQwBCAAMgRFBD4ENAQ1BCAAAQ8g"+
        "ADwEPAQvADwEOAQ9BAFjIgRABDAENQQ6BEIEPgRABDgETwQgAD8EQAQ+BDIENQRABDUEPQQwBC4AIAAUBD4EPwRDBEEEOgQ4BCAAMgQ9BEMEQgRABEwEIAA4BCAAPQQw"+
        "BEAEQwQ2BEMEIAA/BD4EIAABCSAAPAQ8BC4AAYDHHwRABD4EMwRABDAEPAQ8BD0EPgQzBD4EIABBBD4ERQRABDAEPQQ1BD0EOARPBCAANAQ1BEIEMAQ7BDgEIAA9BDUE"+
        "QgQuACAAHwQ+BEEEOwQ1BCAAOAQ3BDwENQQ9BDUEPQQ4BDkEIAA/BEAEPgQyBDUEQARMBEIENQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAOAQgADcE"+
        "MAQ/BEMEQQRCBDgEQgQ1BCAARwBlAG4AZQByAGEAdABlAC4AAYDjHwQ1BEAENQQ0BCAAMgRLBDIEPgQ0BD4EPAQgACMEHwQgAD8EQAQ+BDIENQRABEwEQgQ1BCAAMgQg"+
        "AE4AWAAgAEEESgRRBDwEIAA8BDAEQgQ1BEAEOAQwBDsEMAQsACAAPgRBBEIEMARCBDoEOAQsACAAPwQ1BEAENQRFBD4ENARLBCAAOAQgAEEEQgQ+BDsEOgQ9BD4EMgQ1"+
        "BD0EOARPBCAAQQQgADQENQRCBDAEOwRMBE4ELAAgAD4EPwRABDAEMgQ6BD4EOQQgADgEIAA+BEEEPQQwBEEEQgQ6BD4EOQQuAAFbHwQwBEAEMAQ8BDUEQgRABEsEIABW"+
        "ADEALgAxADEAIAA3BDAENAQwBE4EQgRBBE8EIAAyBCAAQQQwBDwEPgQ5BCAAPgQ/BDUEQAQwBEYEOAQ4BCAATgBYAC4AASEeBDEEPQQ+BDIEOARCBDUEIABABDAEQQRH"+
        "BFEEQgQuAAEvEgRLBDEENQRABDgEQgQ1BCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAEVHwQwBEAEMAQ8BDUEQgRABEsEIAABbSEEPQQ4BDwEOARCBDUEIAAx"+
        "BDsEPgQ6BDgEQAQ+BDIEOgRDBCAAPwRDBEIEOAQgADIEIABOAFgALAAgAEcEQgQ+BDEESwQgADgENwQ8BDUEPQQ4BEIETAQgAD4EPwQ1BEAEMARGBDgETgQuAAFhHwRA"+
        "BD4EMgQ1BEAETARCBDUEIABCBDgEPwQgAD4EPwQ1BEAEMARGBDgEOAQgADgEIAA1BFEEIABABD4ENAQ4BEIENQQ7BEwEQQQ6BDgENQQgADMEQARDBD8EPwRLBC4AAXMS"+
        "BCAAPgQ/BDUEQAQwBEYEOAQ4BCAAPgRCBEEEQwRCBEEEQgQyBEMENQRCBCAAUABvAHMAdABUAG8AbwBsAFAAYQB0AGgARQB4AGkAdAAgAFEATQBfAFMAUABJAFIAQQBM"+
        "AF8AUABMAEEATgBBAFIALgABEUcAZQBuAGUAcgBhAHQAZQAANU4AWAAgAD0ENQQgAD8EPgQ0BEIEMgQ1BEAENAQ4BDsEIAA/BDUEQAQ1BEEERwRRBEIELgABHycEQgQ1"+
        "BD0EOAQ1BCAANAQyBDgENgQ1BD0EOAQ5BAElHwRABD4EMgQ1BEAEOgQwBCAANwQwBDIENQRABEgENQQ9BDAEAVceBEIEOgQwBEIEIAA9BDUEIAA/BD4ENARCBDIENQRA"+
        "BDYENARRBD0ELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAANAQ1BEAENQQyBD4EIABDAEEATQAuAAEnGAQ3BDwENQQ9BDUEPQQ4BE8EIAA+BEIEPAQ1BD0ENQQ9BEsELgAB"+
        "Qx8EQAQ+BDIENQRABEwEQgQ1BCAAQAQ1BDcEQwQ7BEwEQgQwBEIEIAA+BEIEPAQ1BD0ESwQgADIEIABDAEEATQAuAAEhHwRABD4EMgQ1BEAEOgQwBCAAQwRBBDsEPgQy"+
        "BDgEOQQBG1EATQBfAFMAUABfAFYARQBSAFMASQBPAE4AAA1RAE0AXwBTAFAAXwAAJx8EQAQ+BDIENQRABEwEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABCAAAQ9WAEUAUgBT"+
        "AEkATwBOAACApRIESwQ0BDUEOwQ4BEIENQQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQAIAAyBCAAPQQwBDIEOAQzBDAEQgQ+BEAENQQgADgEIAA3BDAEPwRDBEEE"+
        "QgQ4BEIENQQgAE4AWABfAFMAcABpAHIAYQBsAF8AUABvAGMAawBlAHQALgBjAHMAIAA0BDsETwQgAD0EMARBBEIEQAQ+BDkEOgQ4BC4AAQlNAE8ARABFAAALRQBOAFQA"+
        "UgBZAAALQwBMAEkATQBCAAALRgBJAFgARQBEAAANRgBJAE4ASQBTAEgAAAdQAEMAVAAACVMAVABFAFAAAAtEAEUAUABUAEgAAAVEAFoAAA1CAE8AVABUAE8ATQAACVMA"+
        "SQBEAEUAAAlGAEUARQBEAAANUABMAFUATgBHAEUAAAlTAEEARgBFAAALQgBMAEUATgBEAAALQQBOAEcATABFAAADUgAAB1IAVQBOAAAFQQBaAAANTQBBAE4AVQBBAEwA"+
        "AANYAAADWQAAFU8AVgBFAFIAUgBJAEQARQBfAFoAAAtGAEwATwBPAFIAAAUNAAoAAAMKAAANFAQ9BD4EIABaACAAAR8gACAAIAC3ACAAIAAgABIERQQ+BDQEIABYAFkA"+
        "IAABFRMENQQ+BDwENQRCBEAEOARPBCAAARU9BDUEIAAyBEsEMQRABDAEPQQwBAEbIAAgACAAtwAgACAAIAAkBEAENQQ3BDAEIAABERMEOwRDBDEEOAQ9BDAEIAABGyAA"+
        "IAAgALcAIAAgACAAKAQwBDMEIABaACAAARUgACAAIAC3ACAAIAAgAFgAWQAgAAEHJQAgAEQAABMgACAAIAC3ACAAIAAgAFIAIAABERIEOAQ9BEIEPgQyBD4ENQQBEx0E"+
        "MAQ6BDsEPgQ9BD0EPgQ1BAEZEgQ1BEAEQgQ4BDoEMAQ7BEwEPQQ+BDUEAR8gACAAIAC3ACAAIAAgAFIAIAAyBDgEPQRCBDAEIAABGSAAIAAgALcAIAAgACAAIwQzBD4E"+
        "OwQgAAEbIAAgACAAtwAgACAAIAAUBDsEOAQ9BDAEIAABHSAAIAAgALcAIAAgACAAEAQ3BDgEPARDBEIEIAABOx0EMARBBEIEQAQ+BDkEQgQ1BCAAUwBQAEkAUgBBAEwA"+
        "XwBQAE8AQwBLAEUAVAAgADIEIABOAFgALgABHTAALgAjACMAIwAjACMAIwAjACMAIwAjACMAIwAARx0EMAQ3BD0EMARHBEwEQgQ1BCAAMwRABEMEPwQ/BEsEIAA0BDsE"+
        "TwQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQALgABMx0EMAQ3BD0EMARHBEwEQgQ1BCAAOgQ+BD0ERgQ1BDIEQwROBCAARARABDUENwRDBC4AAUMdBDUEIABDBDQE"+
        "MAQ7BD4EQQRMBCAAQQQ+BDcENAQwBEIETAQgAE0EOwQ1BDwENQQ9BEIESwQgAD4EOgQ9BDAELgABCUUARABJAFQAACseBEgEOAQxBDoEMAQgAE0EOwQ1BDwENQQ9BEIE"+
        "MAQgAD4EOgQ9BDAEIAABDVMAVABBAFQASQBDAAANQgBVAFQAVABPAE4AABFDAE8ATQBCAE8AQgBPAFgAAC0SBEsEMQQ1BEAEOARCBDUEIAAzBEAEQwQ/BD8EQwQgAEEE"+
        "IABNAEMAUwAmIAED2AABByAAIAAgAAA7HQQ1BCAAPgQ/BEAENQQ0BDUEOwRRBD0EIABABDAEMQQ+BEcEOAQ5BCAAPAQ+BD0EOARCBD4EQAQuAAERUwBlAGcAbwBlACAA"+
        "VQBJAAAdGgQ+BD8EOARABD4EMgQwBEIETAQgADIEQQRRBAEPFwQwBDoEQARLBEIETAQBLRMENQQ+BDwENQRCBEAEOARPBCAAOAQgADgEPQRBBEIEQARDBDwENQQ9BEIE"+
        "ARUUBD0EPgQgAFoALAAgAE0AQwBTAAEnRgBsAG8AbwByACAAtwAgAFoAIAA0BD0EMAQgADIEIABNAEMAUwABHRIENQRABEUEIAA/BD4EIABCBD4ERwQ6BDUEJiABEx8E"+
        "QAQ+BDMEQAQwBDwEPAQwBAELHAQ1BEIEPgQ0BAEfEwQ1BD4EPAQ1BEIEQAQ4BE8EIAC3ACAATQBDAFMAAQskBEAENQQ3BDAEARtTAHAAaQByAGEAbAAgAFAAbwBjAGsA"+
        "ZQB0AAArQwB1AHQAIABQAGEAdAB0AGUAcgBuACAAtwAgAEEEPwQ4BEAEMAQ7BEwEASlTAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0ACAAtwAgABAEMgRCBD4EAR0aBEAE"+
        "QwQzBCAAtwAgABAEQARFBDgEPAQ1BDQEAS8aBDIEMAQ0BEAEMARCBCAALwAgAD8EQARPBDwEPgRDBDMEPgQ7BEwEPQQ4BDoEAS8fBD4EIAA6BD4EPQRCBEMEQARDBCAA"+
        "QQQgAD4EQQRCBEAEPgQyBDoEMAQ8BDgEARkkBEAENQQ3BDUEQAQ+BDIEMAQ9BDgENQQBDSgEMAQzBCAAWABZAAEFMgA1AAAPFQQ0BDgEPQQ4BEYESwQBBTwEPAQBFxME"+
        "OwRDBDEEOAQ9BDAELAAgADwEPAQBEygEMAQzBCAAWgAsACAAPAQ8BAEDMQAAFVIAIAAyBCAAWABZACwAIAA8BDwEAQMzAAAVIQQ6BEAEQwQzBDsENQQ9BDgETwQBFRAE"+
        "NAQwBD8EQgQ4BDIEPQRLBDUEARskBDgEOgRBBDgEQAQ+BDIEMAQ9BD0ESwQ1BAEnFwQwBDcEPgRABCAAPQQwBDQEIABCBDUEOwQ+BDwELAAgADwEPAQBBTEAMAAAFSEE"+
        "QgQ1BD0EOgQwBCwAIAA8BDwEAQMwAAAPFAQ9BD4ELAAgADwEPAQBKR4EMQRFBD4ENAQgAEEEQgQ1BD0EOgQ4BCAAMgQgADoEPgQ9BEYENQQBIxIEQAQ1BDcEMAQ9BDgE"+
        "NQQgADgEIABABDUENgQ4BDwESwQBGSIEOAQ/BCAAMgRABDUENwQwBD0EOARPBAElHQQwBDoEOwQ+BD0EPQQ+BDUEIAC3ACAANwQ4BDMENwQwBDMEARlYAFkAIAAyBCAA"+
        "TQBDAFMALAAgADwEPAQBFyIEPgRHBDoEMAQgADIEIABOAFgAJiABF1IAIAAyBDgEPQRCBDAELAAgADwEPAQBAzIAABMdBDAEOgQ7BD4EPQQsACAAsAABExQEOwQ4BD0E"+
        "MAQsACAAPAQ8BAEDNgAAExAENwQ4BDwEQwRCBCwAIACwAAETUwAsACAAPgQxBC8APAQ4BD0EARNGACwAIAA8BDwELwA8BDgEPQQBH0YAIAAyBEUEPgQ0BDAELAAgADwE"+
        "PAQvADwEOAQ9BAEfIgRABDAENQQ6BEIEPgRABDgETwQgADIEIABYAFkAAXUhBDgEPQQ4BDkEIAAUICAAPwRDBEIETAQgAEYENQQ9BEIEQAQwBCAAIAAgACAAIAAgALcA"+
        "IAAgACAAIAAgACAAHgRABDAEPQQ2BDUEMgRLBDkEIAAUICAAMgRFBD4ENAQgADgEIAA+BEEEQgQwBEIEPgQ6BAGAgRIEIAA+BDoEPQQ1BCAATgBYACAAPgRBBEIEMAQy"+
        "BEwEQgQ1BCAARgBvAGwAbABvAHcAIABQAGEAcgB0ACAAOAQgAEYAbABvAG8AcgAgAE8AbgBsAHkALgAgACgEMAQzBCAANwQwBDQEMARRBEIEQQRPBCAANwQ0BDUEQQRM"+
        "BC4AAQ0eBEIERwRRBEIEJiABFSAEMARBBEEERwQ4BEIEMARCBEwEARcfBDUEQAQ1BEEERwQ4BEIEMARCBEwEASMfBD4EQQRCBEAEPgQ4BEIETAQgAEEEPwQ4BEAEMAQ7"+
        "BEwEARMhBD4ERQRABDAEPQQ4BEIETAQBDR4EQgQ8BDUEPQQwBAEfHQQwBEcEMAQ7BD4EIAAyBEAENQQ3BDAEPQQ4BE8EARcmBDUEPQRCBEAEIAAyBDgEPQRCBDAEAQ0g"+
        "ALcAIABNAEMAUwABDyAAtwAgABAEMgRCBD4EARMaBD4EPQRCBEMEQAQ+BDIEIAABISAAIAAgALcAIAAgACAAWgAgADMEQAQwBD0EOARGBCAAAS0gBDAENwQ9BEsENQQg"+
        "AEEEPwQ+BEEEPgQxBEsEIAA3BDAENAQwBD0EOARPBAEhHwQ7BD4EQQQ6BD4EQQRCBEwEIAA3BDAENAQwBD0EMAQBGxAEMgRCBD4EPwQ7BD4EQQQ6BD4EQQRCBEwEAUkS"+
        "BEsEQQQ+BEIEQwQgADQEPQQwBCAANwQwBDQEMARRBEIEIABGAGwAbwBvAHIAIAAyBCAAPgQ/BDUEQAQwBEYEOAQ4BC4AIAABa6sAFAQ9BD4EIABaALsAIAA/BD4EIABD"+
        "BDwEPgQ7BEcEMAQ9BDgETgQgAEEEPgQyBD8EMAQ0BDAENQRCBCAAQQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBE4EIAA6BD4EPQRCBEMEQAQwBC4AIAABgLkjBDoEMAQ2BDgE"+
        "QgQ1BCAAPgQxBDUEIAA6BD4EPgRABDQEOAQ9BDAEQgRLBCAAMgRFBD4ENAQwBCAAMgQgAE0AQwBTACAAOAQ7BDgEIAA+BEEEQgQwBDIETARCBDUEIAA+BDEENQQgAD8E"+
        "QwRBBEIESwQ8BDgELgAgABAENwQ4BDwEQwRCBCAAPgRCBEEERwQ4BEIESwQyBDAENQRCBEEETwQgAD4EQgQgACsAWAAgAE0AQwBTAC4AAYEbFAQ7BE8EIAA/BDsEPgRB"+
        "BDoEPgQzBD4EIAA0BD0EMAQgADgEIAAyBDUEQARCBDgEOgQwBDsETAQ9BEsERQQgAEEEQgQ1BD0EPgQ6BC4AIAASBEEENQQgADIEPQRDBEIEQAQ1BD0EPQQ4BDUEIAAz"+
        "BEAEMAQ9BDgERgRLBCAAOARBBDoEOwROBEcEMAROBEIEQQRPBC4AIAAfBDUEQAQ1BDQEIAAyBEsEMgQ+BDQEPgQ8BCAAIwQfBCAAPwRABD4EMgQ1BEAETARCBDUEIAA3"+
        "BDAEMwQ+BEIEPgQyBDoEQwQsACAAOAQ9BEEEQgRABEMEPAQ1BD0EQgQgADgEIAA+BEEEPQQwBEEEQgQ6BEMEIAAyBCAATgBYAC4AASEXBDAEPwQ+BDsEPQQ4BEIENQQg"+
        "AD8EPgQ7BDUEIACrAAEFuwAuAAFRIQQ9BDAERwQwBDsEMAQgADIESwQxBDUEQAQ4BEIENQQgADMEQARDBD8EPwRDBCAAMwQ1BD4EPAQ1BEIEQAQ4BDgEIABBBCAATQBD"+
        "AFMALgABCxQEPQQ+BCAAWgABIR8EQAQ+BDIENQRABEwEQgQ1BCAAWgAgADQEPQQwBC4AAQ8TBDsEQwQxBDgEPQQwBAELKAQwBDMEIABaAAELFwQwBDcEPgRABAEXUgAg"+
        "AD8ENQRABDUERQQ+BDQEPgQyBAENIQRCBDUEPQQ6BDAEAQcUBD0EPgQBD1IAIAAyBDgEPQRCBDAEAQ0dBDAEOgQ7BD4EPQQBCxQEOwQ4BD0EMAQBDRAENwQ4BDwEQwRC"+
        "BAEPHgQxBD4EQAQ+BEIESwQBDR8EPgQ0BDAERwQwBAEZHwQ+BDQEMARHBDAEIAAyBEUEPgQ0BDAEAQ9YACAAMgRFBD4ENAQwBAEPWQAgADIERQQ+BDQEMAQBQx8EQAQ+"+
        "BDIENQRABEwEQgQ1BCAAOgQ+BD4EQAQ0BDgEPQQwBEIESwQgADIERQQ+BDQEMAQgAFgAIAA4BCAAWQAuAAElIAQwBEEERwRRBEIEIABCBEAEMAQ1BDoEQgQ+BEAEOAQ4"+
        "BCYgAS0fBD4EIAA6BD4EPQRCBEMEQARDBCAAtwAgAEMERwQwBEEEQgQ6BD4EMgQgAAEbIAAgACAAtwAgACAAIAAhBDsEPgRRBDIEIAABFRIERQQ+BDQEIABYAFkAIAAg"+
        "ACAAARsgACAAIAC3ACAAIAAgABQEPQQ+BCAAWgAgAAEPKAQwBDMEIABYAFkAIAABGSAAPAQ8BCAAIAAgACAAtwAgACAAIAAgAAETIAA0BDIEOAQ2BDUEPQQ4BDkEAXse"+
        "BEEENQQyBD4EOQQgADIERQQ+BDQEIABCBEAENQQxBEMENQRCBCAAPwQ+BDQERQQ+BDQETwRJBDUEOQQgAEQEQAQ1BDcESwQgADgEOwQ4BCAAMwQ+BEIEPgQyBD4EMwQ+"+
        "BCAAPgRCBDIENQRABEEEQgQ4BE8ELgAgAAE1JwQwBEEEQgRMBCAAQAQwBDQEOARDBEEEPgQyBCAAQwQ8BDUEPQRMBEgENQQ9BDAELgAgAAE9KAQwBDMEIAA+BDMEQAQw"+
        "BD0EOARHBDUEPQQgADQEOwRPBCAAPwQ1BEAENQQ6BEAESwRCBDgETwQuACAAAT8SBD4ENwQ8BD4ENgQ1BD0EIAA+BEEEQgQwBEIEPgQ6BCAAMgQ0BD4EOwRMBCAAQQRC"+
        "BDUEPQQ6BDgELgAgAAFVIQQ+BEUEQAQwBD0EOARCBDUEIAA/BDAEQAQwBDwENQRCBEAESwQgADgEIAAyBEsEPwQ+BDsEPQQ4BEIENQQgAEcAZQBuAGUAcgBhAHQAZQAu"+
        "ACAAAXEfBEAEPgQyBDUEQARMBEIENQQgADIEIABOAFgAIABBBEoEUQQ8BCAAPAQwBEIENQRABDgEMAQ7BDAEIAA4BCAAPgRCBEEEQwRCBEEEQgQyBDgENQQgAEEEQgQ+"+
        "BDsEOgQ9BD4EMgQ1BD0EOAQ5BC4AAUMdBDUEIABDBDQEMAQ7BD4EQQRMBCAAPgRCBD4EMQRABDAENwQ4BEIETAQgAEIEQAQwBDUEOgRCBD4EQAQ4BE4ELgABSR8EQAQ+"+
        "BDIENQRABEwEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAAyBCAAPgQ/BDUEQAQwBEYEOAQ4BAEdIAAUICAAFAQ4BDAEMwQ9BD4EQQRCBDgEOgQw"+
        "BAE1HwRABD4EMgQ1BEAETARCBDUEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAE5HwRABD4EMgQ1BEAEOgQwBCAAPwQwBEAEMAQ8BDUEQgRABD4EMgQg"+
        "ADgEIABABDAEQQRHBFEEQgQBPx4EOgQ9BD4EIABXAGkAbgBkAG8AdwBzACAAPQQ1BCAAPgRCBDoEQARLBDsEPgRBBEwELgAgABoEPgQ0BCAAAT8dBDUEIABDBDQEMAQ7"+
        "BD4EQQRMBCAAPwQ+BDoEMAQ3BDAEQgRMBCAAPwRDBEIETAQgADIEIABOAFgALgAgAAEvIwQ6BDAENgQ4BEIENQQgAD0EMARHBDAEOwQ+BCAAMgRABDUENwQwBD0EOARP"+
        "BAFBIwQ6BDAENgQ4BEIENQQgAEYENQQ9BEIEQAQgADIEOAQ9BEIEPgQyBD4EMwQ+BCAAMgRABDUENwQwBD0EOARPBAFTIwQ6BDAENgQ4BEIENQQgAEIEPgRHBDoEQwQg"+
        "AD0EMAQgADIENQRABEUEPQQ1BDwEIABDBEAEPgQyBD0ENQQgADcEMAQzBD4EQgQ+BDIEOgQ4BAFTEgQ1BEAERQQgADQEPgQ7BDYENQQ9BCAAPQQwBEUEPgQ0BDgEQgRM"+
        "BEEETwQgADIESwRIBDUEIAA0BD0EMAQgAD8EPgQgAFoAIABNAEMAUwAuAAERMAAuACMAIwAjACMAIwAjAAAXEgRLBDEEPgRABCAAMgRFBD4ENAQwBAEXEgRLBDEEPgRA"+
        "BCAAMgQ1BEAERQQwBAEZIAAUICAAIAQ1BDcEQwQ7BEwEQgQwBEIEARMgABQgIAAeBEgEOAQxBDoEMAQBDxoEPgQ0BCAATgBYACAAAS0SBEsEMQQ+BEAEIAAyBCAATgBY"+
        "ACAANwQwBD0ETwRCBC4AIAAaBD4ENAQgAAFdTgBYACAAPQQ1BCAAPwQ+BDQEQgQyBDUEQAQ0BDgEOwQgAEEEPQRPBEIEOAQ1BCAAMQQ7BD4EOgQ4BEAEPgQyBDoEOAQg"+
        "ADgEPQRCBDUEQAREBDUEOQRBBDAELgABByAAFCAgAAERIAAUICAAIgQ+BEcEOgQwBAFlHgRCBDoEQAQ+BDkEQgQ1BCAAPAQ4BDsEOwQ4BDwENQRCBEAEPgQyBEMETgQg"+
        "AEMAQQBNAC0ANAQ1BEIEMAQ7BEwEIAAyBCAATQBhAG4AdQBmAGEAYwB0AHUAcgBpAG4AZwAuAAFFHQQ1BEIEIAAwBDoEQgQ4BDIEPQQ+BDkEIAA+BD8ENQRABDAERgQ4"+
        "BDgEIABQAEwAQQBOAEEAUgBfAE0ASQBMAEwALgABZR0ENQQgAD0EMAQ5BDQENQQ9BCAAPwRABDgENwQ9BDAEOgQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQALgAg"+
        "AB8EQAQ+BDIENQRABEwEQgQ1BCAASAQwBDEEOwQ+BD0ELgABYVMAcABpAHIAYQBsACAAUABvAGMAawBlAHQAIAB8ACAATABlAGcAYQBjAHkAIABwAGEAcgBhAG0AZQB0"+
        "AGUAcgBzACAAVgAxAC4AMAA0AC0AVgAxAC4AMAA1ACAAfAAgAAEtUwBwAGkAcgBhAGwAIABQAG8AYwBrAGUAdAAgAFYAMQAuADEAMQAgAHwAIAAAHSAAfAAgAFMAdABh"+
        "AG4AZABhAHIAZAAgAFgAWQAAIyAAfAAgAFAAcgBvAGcAcgBlAHMAcwBpAHYAZQAgAFgAWQAAFyAAfAAgAE8AcABlAG4AIABBAHIAYwAAFSAAfAAgAEwAYQB5AGUAcgBz"+
        "ACAAABMgAHwAIABNAG8AdgBlAHMAIAAAc1MAUABJAFIAQQBMAF8AUABPAEMASwBFAFQALgAgACAEMARBBEcEUQRCBCAAPQQ1BCAAPwQ+BDQEQgQyBDUEQAQ2BDQEUQQ9"+
        "BC4AIAASBEsEMgQ+BDQEOARCBEwEIAAjBB8EIAA9BDUEOwRMBDcETwQuAAGA2SAAFAQyBDgENgQ1BD0EOAQ5BCAAPQQ1BEIELgAgABgEQQQ/BEAEMAQyBEwEQgQ1BCAA"+
        "PwQwBEAEMAQ8BDUEQgRABEsEIAA4BCAAPwQ+BDIEQgQ+BEAEOARCBDUEIABHAGUAbgBlAHIAYQB0AGUALgAgACEEQgQwBEIEQwRBBCAAUgBlAHAAbwBzAHQAIAA8BD4E"+
        "NgQ1BEIEIABBBD4ERQRABDAEPQRPBEIETARBBE8EIAA4BCAANAQ7BE8EIAA/BEMEQQRCBD4EMwQ+BCAAPwRDBEIEOAQuAAE1IAAdBDUEIABDBDQEMAQ7BD4EQQRMBCAA"+
        "PgRHBDgEQQRCBDgEQgRMBCAAPwRDBEIETAQuAAFTHQRDBDYEPQQwBCAAPgQ/BDUEQAQwBEYEOARPBCAAUQBNAF8AUwBQAEkAUgBBAEwAIACSISAAUwBQAEkAUgBBAEwA"+
        "XwBQAE8AQwBLAEUAVAAuAAFNFAQ7BE8EIAA/BDAEQAQwBDwENQRCBEAEPgQyBCAAPgRCBDoEQAQ+BDkEQgQ1BCAAPgQ/BDUEQAQwBEYEOAROBCAAMgQgAE4AWAAuAAGA"+
        "s1MAUABJAFIAQQBMAF8AUABPAEMASwBFAFQALgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAQQRCBDAEQgRDBEEEIAA+BD8ENQRABDAERgQ4BDgELgAgAB8EQAQ4BCAAUgBl"+
        "AGcAZQBuACAAQQRCBDAEQARLBDkEIAA/BEMEQgRMBCAAPQQ1BD8EQAQ4BDMEPgQ0BDUEPQQgADQEOwRPBCAAMgRLBDIEPgQ0BDAEIAAjBB8ELgABTyEEPwQ4BEAEMAQ7"+
        "BEwEPQQwBE8EIAA+BDEEQAQwBDEEPgRCBDoEMAQgADoEMARABDwEMAQ9BDAEIAAUICAAVgAxAC4AMQAxACAAFCAgAAE5WQBuAGsAZwBRAEYAUgB2AGIAbgBsAGYAUgBt"+
        "ADkANABlAEgAZwBnAEsARgBSAEgASwBRAD0APQAAAABEU1WVCJViTKHLlUL1zr3lAAi3elxWGTTgiQIGDQUgAgENDQgAAhEIEQgRCAcAAhEIEQgNAyAADQQgABEIBSAB"+
        "DREIBQABEQgNAyAADgMoAA0CBggCBgIDBhIYAyAAAgcGFRERAREIAyAACAMgAAEDKAACAygACAMGEQgHIAIBEQgRCAYgAgIREA0EBh0REAMGEhQFIAEBEQgJIAEBFRIV"+
        "AREQCCADAR0REAgIBiACDREIDQUgAQIRCAcgAwIREA0NCCADAhEIEQgNCwYVEhUBFRIVAREIDSABARUSFQEVEhUBEQgJIAEBFRIVAREICQABDRUSFQERCAggAwERCBEI"+
        "CAwgAwERCA0VEhkBEQgDBh0NAwYdCAcgAwESFA0NBSABEQgICSADEQgRCA0RCAYgAggRCA0NIAMVEhUBEQgRCBEIDQwAAwEVEh0CCBIkCAgGIAIRCAgNDiACFRIVARUS"+
        "FQERCA0CDCADFRIVAREIEhQNDQQgAQEICBgtRFT7IRlAAwYSDAcGFRIVAREcAwYSIAcgAgESGBIMCAACEQgRCBEcCiADAhEIERwQEQgKAAMRCBEIEQgRHAMGERwHIAIC"+
        "EQgRHAkgARUSFQEREA0FIAINDQ0GIAMNDQ0NBiACEQgNDQ4gARUSFQERCBUSFQERCAogAgEVEhUBEQgCDQADCBUSFQERCBEIEA0PAAIVEhUBEQgVEhUBEQgIFSADFRIV"+
        "AREIFRIVAREIFRIVAREIDQQoABEIAwYSIQMGEiUOAAMVEhUBEiwSKREtEjECBg6CJBIEIABTAHAAZQBjAGkAZgB5ACAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBl"+
        "AHMAIAAyBEsEMQQ1BEAEOARCBDUEIAAyBDUEQARFBD0EOAQ1BCAAOgRABD4EPAQ6BDgEIAA6BDAEQAQ8BDAEPQQwBCAAOAQgAD4EQQRCBEAEPgQyBDoEPgQyBCAAOAQ7"+
        "BDgEIAAzBEAEMAQ9BEwEIAA0BD0EMAQgAEEEIAA/BDsEPgRBBDoEPgRBBEIETAROBCAAMwRABDAEPQQ4BEYEIAA9BDAEIAAyBEsEQQQ+BEIENQQgADIENQRABEUEMAQu"+
        "ACAAFAQ7BE8EIAAyBD0ENQRIBD0ENQQ5BCAAOgRABD4EPAQ6BDgEIAA8BD4ENgQ9BD4EIAA+BEEEQgQwBDIEOARCBEwEIABUAG8AbwBsACAAUwBpAGQAZQAgAD0AIABJ"+
        "AG4AcwBpAGQAZQAuACAAEgQ9BEMEQgRABDUEPQQ9BDgENQQgADoEPgQ9BEIEQwRABEsEIAA4BEEEOgQ7BE4ERwQwBE4EQgRBBE8ELgAgAB4EQQRCBDAEMgRMBEIENQQg"+
        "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"+
        "MQAxADEALgBkAGwAbAAAACgAAgABAEwAZQBnAGEAbABDAG8AcAB5AHIAaQBnAGgAdAAAACAAAABIABAAAQBPAHIAaQBnAGkAbgBhAGwARgBpAGwAZQBuAGEAbQBlAAAA"+
        "UQBNAFMAcABpAHIAYQBsADEAMQAxAC4AZABsAGwAAAA0AAgAAQBQAHIAbwBkAHUAYwB0AFYAZQByAHMAaQBvAG4AAAAwAC4AMAAuADAALgAwAAAAOAAIAAEAQQBzAHMA"+
        "ZQBtAGIAbAB5ACAAVgBlAHIAcwBpAG8AbgAAADAALgAwAC4AMAAuADAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AOABAAwAAADgPAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
}
#endif
