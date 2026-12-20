// NX_Spiral_Pocket — Спиральная обработка карманов · V1.14
// SCRIPT_VERSION: V1.14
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
internal sealed class SPRetract {
    public double Radius,Degrees,Height,Gap;
    public bool Trim;
}
internal class SPConfig {
    public double D,Step,Depth,Dz,Side,Bottom,Safe,Feed,Plunge,Rpm,Blend,EntryR,Angle,Run,Az;
    public int Mode,Entry; // auto, circle, rectangle, contour / helix, zigzag, axial, ramp on shape, open arc
    public bool Native,Inward,Progressive,ArcCenterStart,LinearHelix;
    public SPShape Hole;
    public double FreeRadius,ArcDegrees,StartGap;
    public bool Open{get{return Entry==4;}}
    public bool CenterHelix{get{return Native&&!Inward&&(Entry==0||Entry==3);}}
    public double Air,Approach,Retract,Departure;
    public SPRetract Exit,FinalExit;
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
    // Lead out from the actual end tangent. Keep the full cutter and wall stock
    // inside the planar boundary, even between the sampled points of the arc.
    public bool LeadOut(SPRetract spec,out SPCut arc,out SPV lift){
        arc=new SPCut();lift=Here;
        if(Q.Count<2)return false;
        SPCut last=Q[Q.Count-1];SPV from=Here;
        SPV tangent=(last.Dir==0?from-Q[Q.Count-2].P:(from-last.C).Left()*last.Dir).Unit();
        int prefer=last.Dir!=0?last.Dir:(C.Inward?-sense:sense);
        double need=guard+spec.Gap;
        for(int test=0;test<2;test++){
            int turn=test==0?prefer:-prefer;
            SPV center=from+tangent.Left()*(turn*spec.Radius);
            SPV ray=from-center;
            double angle=spec.Degrees*Math.PI/180;
            SPV end=center+ray*Math.Cos(angle)+ray.Left()*(turn*Math.Sin(angle));
            arc=new SPCut(end,center,turn);
            if((end-from).Len<.001||!ArcOK(from,arc))continue;
            if(Tangent(from,arc).Dot(tangent)<.9999999)continue;
            if(S.Edges.Clearance(end)>=need){lift=end;return true;}
            if(spec.Trim&&spec.Gap>0){
                // Prefer the last point on the requested arc that still has the required gap.
                for(int k=1;k<180;k++){
                    double a=angle*(1-k/180.0);
                    SPV v=center+ray*Math.Cos(a)+ray.Left()*(turn*Math.Sin(a));
                    if(S.Edges.Clearance(v)<need||(v-from).Len<.001)continue;
                    var shortArc=new SPCut(v,center,turn);
                    if(ArcOK(from,shortArc)){arc=shortArc;lift=v;return true;}
                }
            }
            if(spec.Gap<=0)continue;
            // Extend tangentially only along verified free space. Failure is explicit.
            SPV forward=(end-center).Left().Unit()*turn;
            double x=0;
            for(int k=0;k<1024;k++){
                var pt=end+forward*x;double deficit=need-S.Edges.Clearance(pt);
                if(deficit<=0){if(S.Edges.Clear(end,pt,guard)){lift=pt;return true;}break;}
                x+=Math.Max(.002,deficit);
                if(x>1e5||!S.Edges.Clear(end,end+forward*x,guard))break;
            }
        }
        return false;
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
    // Remove only a prefix whose swept tool disc lies entirely inside the
    // compensated blank opening. A curved segment can leave and re-enter it.
    void StartOnOpening(SPV home,double width){
        for(int i=1;i<Q.Count;i++){
            SPV a=Q[i-1].P;SPCut cut=Q[i];
            double hi=1,turn=0;
            if(cut.Dir!=0){
                SPV u=a-cut.C,v=cut.P-cut.C,d=cut.C-home;
                turn=Math.Atan2(u.Cross(v),u.Dot(v))*cut.Dir;
                if(turn<=0)turn+=Tau;
                if(turn>Math.PI+.0001)throw new Exception("Проверьте дугу на границе отверстия.");
                // Use the farthest radial point on the arc if it is interior.
                double far=Math.Atan2(u.Cross(d),u.Dot(d))*cut.Dir;
                if(far>0&&far<turn&&d.Len+u.Len>width+1e-8)hi=far/turn;
            }
            if(hi==1&&(cut.P-home).Len<=width+1e-8)continue;
            Func<double,SPV> at=delegate(double t){
                if(cut.Dir==0)return a+(cut.P-a)*t;
                SPV u=a-cut.C;double theta=turn*t*cut.Dir;
                return cut.C+u*Math.Cos(theta)+u.Left()*Math.Sin(theta);
            };
            double lo=0;
            for(int n=0;n<48;n++){
                double t=(lo+hi)*.5;
                if((at(t)-home).Len>width)hi=t;else lo=t;
            }
            SPV start=at(lo);
            if((cut.P-start).Len<=.000001&&hi>.999999)continue;
            Q.RemoveRange(0,i-1);Q[0]=new SPCut(start);
            if(Q.Count<2)break;
            return;
        }
        throw new Exception("Внутри кармана не осталось проходов вне Blank Boundaries.");
    }
    // Optional fit for a coaxial round opening. Keep the drop on the
    // compensated rim. Only the endpoint of the entry arc may move,
    // toward the empty hole, by at most one micron. The first chord
    // stays tangent and subsequent spiral points remain unchanged.
    bool FitAtRim(SPV home,ref SPV target,ref SPV center,double angle,double radius){
        if(C.Pick.HasValue||C.ArcCenterStart||Q.Count<2||Q[1].Dir!=0)return false;
        double free=C.FreeRadius-C.StartGap;
        if(free<.001||(LeadFrom-home).Len<=free+1e-8)return false;
        SPV delta=target-home;
        double hi=Math.Min(.001, Math.Min(delta.Len*.05,(Q[1].P-target).Len*.03)),lo=0;
        if(hi<1e-8)return false;
        SPV ray=delta.Unit(),pt=target,cc=center,start=LeadFrom;
        double u=Math.Cos(angle),v=Math.Sin(angle);
        for(int j=0;j<=48;j++){
            double step=j==0?hi:(lo+hi)*.5;
            SPV t=target-ray*step,ctr=t+Tangent(t,Q[1]).Left()*(sense*radius);
            SPV arm=t-ctr;
            SPV a=ctr+arm*u+arm.Left()*v;
            if((a-home).Len>free){
                if(j==0)return false;
                lo=step;
            }else{hi=step;pt=t;cc=ctr;start=a;}
        }
        if(Math.Abs((start-home).Len-free)>1e-8||
           !S.Edges.Clear(pt,Q[1].P,guard)||!ArcOK(start,new SPCut(pt,cc,sense)))return false;
        target=pt;center=cc;LeadFrom=start;Q[0]=new SPCut(pt);
        return true;
    }
    void HoleLead(){
        SPV home=C.Hole.O,target=Q[0].P;
        SPV delta=target-home;double dist=delta.Len,r=C.EntryR;
        bool concentric=Kind==1&&(home-S.O).Len<=.002;
        SPV center;
        if(!concentric&&dist>C.FreeRadius+.000001){
            // Move tangentially from the rim to the first point of the original
            // spiral. Do not omit any stock on the way to an offset pocket.
            SPV u=delta.Unit();double k=C.FreeRadius/dist;
            SPV normal=u*k-u.Left()*(sense*Math.Sqrt(Math.Max(0,1-k*k)));
            target=home+normal*C.FreeRadius;
            center=target-normal*r;
            Q.Insert(0,new SPCut(target));
        }else{
            if(!concentric){StartOnOpening(home,C.FreeRadius);target=Q[0].P;}
            center=target+Tangent(target,Q[1]).Left()*(sense*r);
        }
        SPV ray=target-center;
        double angle=-sense*C.ArcDegrees*Math.PI/180;
        LeadFrom=center+ray*Math.Cos(angle)+ray.Left()*Math.Sin(angle);
        bool flush=concentric&&FitAtRim(home,ref target,ref center,angle,r);
        Lead=new SPCut(target,center,sense);
        if(flush)Start=Entry=LeadFrom;
        else if(C.Pick.HasValue)Start=Entry=C.Pick.Value;
        else if(C.ArcCenterStart)Start=Entry=center;
        else{
            // The auto drop lies on the opening eroded by the tool, stock,
            // numerical margin and Open Area clearance. Use a tangent lead
            // from this safe rim to the arc whenever the geometry admits one.
            double free=C.FreeRadius-C.StartGap;
            if(!(free>.001))throw new Exception("С учётом Minimum Clearance в отверстии нет места для опускания фрезы.");
            SPV v=LeadFrom-home;
            SPV along=(LeadFrom-center).Left().Unit()*sense;
            double proj=v.Dot(along),disc=free*free-v.Len2+proj*proj;
            double length=disc>=0?proj+Math.Sqrt(disc):-1;
            if(length>=0&&v.Len<=free+1e-7)Start=Entry=LeadFrom-along*length;
            else if(v.Len>.000001)Start=Entry=home+v.Unit()*free;
            else Start=Entry=home-along*free;
        }
        if(C.ArcCenterStart&&(Entry-center).Len>.0001)
            throw new Exception("Region Start Points и Start at Arc Center задают разные точки.");
        if((Entry-home).Len>C.FreeRadius+1e-8||S.Edges.Clearance(Entry)<guard)
            throw new Exception("Опускание фрезы выходит за пределы отверстия. Проверьте Region Start Points, Start at Arc Center и Blank Stock.");
        if((Entry-home).Len+C.StartGap>C.FreeRadius+.000001)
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
        double extra=concentric?Math.Min(.25,n*.25):0;
        double end=n+extra+Math.Min(.25,n*.5),blend=2*(end-n-extra);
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
        // The first cutting point touches the compensated opening. The radial
        // component eases in over the first fraction of a turn.
        double lead=extra;
        if(concentric)Q[0]=new SPCut(S.O+SPV.Ray(phase-sense*Tau*end)*r0);
        for(int k=1;k<=count;k++){
            double t=end*k/count,b=Math.Max(0,t-end+blend);
            double progress=t<2*lead?t*t/(4*lead):t-lead-b*b/(2*blend);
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
    public const string Guide="В Specify Part Boundaries выберите верхние кромки кармана и островков или грань дна с плоскостью границ на высоте верха. Для внешней кромки можно оставить Tool Side = Inside. Внутренние контуры исключаются. Для входа через готовое отверстие укажите его отдельно в Blank Boundaries. Дно укажите через Specify Floor.";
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
// Job-local options, separate from the PLANAR_MILL cut switches.
// Inactive is intentional: the event stores options and must never reach a post.
internal static class SPOptions {
    internal const string Name="qm_spiral_settings";
    internal const string Definition=@"EVENT qm_spiral_settings
{
   UI_LABEL ""Spiral Pocket""
   PARAM command_status
   {
      TYPE o
      DEFVAL ""Inactive""
      OPTIONS ""Active"",""Inactive"",""User Defined""
      UI_LABEL ""Status""
   }
   PARAM progressive_xy
   {
      TYPE b
      DEFVAL ""FALSE""
      UI_LABEL ""Progressive Stepover""
   }
   PARAM linear_helix
   {
      TYPE b
      DEFVAL ""FALSE""
      UI_LABEL ""Linearize Helix""
   }
}";
    static void Check(Ude u){
        if(u==null||!String.Equals(u.UdeName,Name,StringComparison.OrdinalIgnoreCase)||
           !String.Equals(u.GetParameter("command_status").OptionText,"Inactive",StringComparison.OrdinalIgnoreCase))
            throw new Exception("В блоке Spiral Pocket оставьте Status = Inactive. В новых операциях он находится в Main → Start Events. Галочки действуют и при Inactive.");
    }
    internal static void Read(PlanarMillingBuilder b,Op op,SPConfig c){
        Ude options=null;
        foreach(Ude item in b.StartUdeSet.UdeList.GetContents()){
            if(!String.Equals(item.UdeName,Name,StringComparison.OrdinalIgnoreCase))continue;
            if(options!=null)throw new Exception("В Start of Path Events оставьте одно событие Spiral Pocket.");
            Check(item);options=item;
        }
        if(options==null){
            if(SPJob.HasOptions(op))throw new Exception("В Start of Path Events добавьте Spiral Pocket со статусом Inactive или создайте операцию из нового шаблона QM_SPIRAL.");
            // Only pre-existing V1.11 operations used this mapping.
            c.Progressive=SPJob.PitchSwitch(op)&&b.CutPattern.CutPattern==CutPatternBuilder.Types.FollowPeriphery&&b.IslandCleanup;
            return;
        }
        c.Progressive=options.GetParameter("progressive_xy").BooleanValue;
        c.LinearHelix=options.GetParameter("linear_helix").BooleanValue;
    }
}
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
    static SPRetract ExitArc(NcmPlanarEngRetBuilder source,SPConfig c,SPRetract regular,bool final){
        var mode=source.EngRetType;
        if(final&&mode==NcmPlanarEngRetBuilder.EngRetTypes.SameAsDefault)return regular;
        if(mode==NcmPlanarEngRetBuilder.EngRetTypes.SameAsEngage||
           mode==NcmPlanarEngRetBuilder.EngRetTypes.PlungeLift||
           mode==NcmPlanarEngRetBuilder.EngRetTypes.None)return null;
        string label=final?"Final → Retract":"Retract";
        if(mode!=NcmPlanarEngRetBuilder.EngRetTypes.Arc)
            throw new Exception(label+" — для отвода выберите Arc или Lift.");
        var spec=new SPRetract();
        spec.Radius=Length(source.RadiusBuilder,c.D,label+" → Radius");
        spec.Degrees=source.ArcAngle;
        spec.Height=Length(source.HeightBuilder,c.D,label+" → Height");
        var min=source.MinimumClearance;
        if(final&&min==NcmPlanarEngRetBuilder.MinClearanceTypes.SameAsRetract){
            if(regular!=null){spec.Gap=regular.Gap;spec.Trim=regular.Trim;}
        }else if(min==NcmPlanarEngRetBuilder.MinClearanceTypes.ExtendOnly||min==NcmPlanarEngRetBuilder.MinClearanceTypes.ExtendAndTrim){
            spec.Gap=Length(source.MinClearanceBuilder,c.D,label+" → Minimum Clearance");
            spec.Trim=min==NcmPlanarEngRetBuilder.MinClearanceTypes.ExtendAndTrim;
        }else if(min!=NcmPlanarEngRetBuilder.MinClearanceTypes.None)
            throw new Exception(label+" → Minimum Clearance. Выберите None, Extend Only или Extend and Trim.");
        if(!(spec.Radius>=.001&&spec.Radius<=100000&&spec.Degrees>=1&&spec.Degrees<=180&&spec.Height>=0&&spec.Height<=10000&&spec.Gap>=0&&spec.Gap<=10000))
            throw new Exception(label+" — укажите положительный радиус, угол от 1 до 180°, высоту и зазор не меньше нуля.");
        if(!(c.Retract>0))throw new Exception(label+" → Arc. В Feeds & Speeds задайте рабочую подачу Retract для движения по дуге.");
        return spec;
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
            SPOptions.Read(b,op,c);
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
            c.Exit=ExitArc(n.RetractAreaBuilder,c,null,false);
            c.FinalExit=ExitArc(n.RetractFinalBuilder,c,c.Exit,true);
            if(c.Exit!=null||c.FinalExit!=null){
                var dep=b.FeedsBuilder.FeedDepartureBuilder;
                c.Departure=dep.Unit==FeedRateUnit.Rapid?0:Feed(dep,c.Rpm,c.Feed,"Departure");
            }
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
    // One native multi-turn motion. Its centre is defined at the END Z,
    // and the start phase is chosen so that the final tangent stays fixed.
    static SPV RotateAbout(SPV point,SPV center,double angle){
        SPV u=point-center;
        return center+u*Math.Cos(angle)+u.Left()*Math.Sin(angle);
    }
    double TurnsForEntry(double drop,double slope){
        double radius=Plan.C.EntryR;
        double n=drop/(2*Math.PI*radius*slope);
        if(!(n>0&&n<=2000))throw new Exception("Слишком много витков врезания. Проверьте диаметр, угол и шаг Z.");
        // Keep the partial arc distinguishable at NC rounding precision.
        double eps=Math.Min(.125,.01/(2*Math.PI*radius));
        double part=n-Math.Floor(n);
        if(part<eps&&part>1e-10)n=Math.Floor(n)+eps;
        else if(part>1-eps||part<=1e-10)n=Math.Max(1,Math.Round(n));
        return n;
    }
    void FixedHelix(SPV end,SPV center,int dir,double z,double drop,double turns){
        SPConfig c=Plan.C;
        if(!c.LinearHelix){
            Push(new SPCut(end,center,dir),z,c.Plunge,CamPathMotionType.Engage,true);
            Moves[Moves.Count-1].Revolutions=turns;
        }else{
            // Explicit alternative for displays and posts without helix support.
            // Use the same landing point and bound the chord sag by 0.0005 mm.
            double span=Math.Min(Math.PI/36,2*Math.Acos(Math.Max(0,1-.0005/c.EntryR)));
            double count=Math.Max(2,Math.Ceiling(2*Math.PI*turns/span));
            if(count>320000-Moves.Count)throw new Exception("Слишком много отрезков врезания. Снимите Linearize Helix или проверьте шаг Z и угол.");
            int steps=(int)count;
            for(int i=1;i<=steps;i++){
                double left=(double)(steps-i)/steps;
                SPV point=i==steps?end:RotateAbout(end,center,-dir*2*Math.PI*(turns*left%1));
                Line(point,z+drop*left,c.Plunge,CamPathMotionType.Engage);
            }
        }
        if(c.CenterHelix){
            SPV pole=Plan.Q[0].P;
            Push(new SPCut(pole,(end+pole)*.5,dir),z,c.Plunge,CamPathMotionType.Engage,false);
        }
    }
    void Retract(SPRetract spec,double z,double top){
        var c=Plan.C;SPV end=Plan.Q[Plan.Q.Count-1].P;
        if(spec==null){
            double feed=c.Native?c.Retract:c.Feed;
            Line(end,Clearance,feed,feed==0?CamPathMotionType.Rapid:CamPathMotionType.Retract);
            return;
        }
        SPCut arc;SPV lift;
        if(!Plan.LeadOut(spec,out arc,out lift))
            throw new Exception("Отвод по дуге не помещается в кармане или нарушает зазор. Проверьте Retract / Final, Radius, Arc Angle и Minimum Clearance.");
        Push(arc,z,c.Retract,CamPathMotionType.Retract,false);
        if((lift-arc.P).Len>1e-8)Line(lift,z,c.Retract,CamPathMotionType.Retract);
        double height=z+spec.Height;
        if(height>Clearance+1e-7)throw new Exception("Высота отвода превышает Clearance. Уменьшите Retract → Height или увеличьте Clearance.");
        // Do not use the departure feed below the highest part or cut surface.
        double release=Math.Min(Clearance,Math.Max(height,Math.Max(top,Frame.BodyTop)));
        if(release>z+1e-8)Line(lift,release,c.Retract,CamPathMotionType.Retract);
        if(release<Clearance-1e-8)Line(lift,Clearance,c.Departure,CamPathMotionType.Departure);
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
            double rotations=0;
            if(c.CenterHelix||(c.Inward&&c.Entry==0)){
                rotations=TurnsForEntry(drop,slope);
                from=RotateAbout(Plan.Start,Plan.HelixCenter,-dir*2*Math.PI*(rotations%1));
            }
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
                FixedHelix(Plan.Start,Plan.HelixCenter,dir,z,drop,rotations);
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
            Retract(j==c.Levels?c.FinalExit:c.Exit,z,top);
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
    public static bool HasOptions(Op o){return PlanarVersion(o)==5;}
    public static bool Native(Op o){int v=PlanarVersion(o);return v>=3&&v<=5;}
    public static bool Ours(Op o){int v=PlanarVersion(o);return (v>=2&&v<=5)||Legacy(o);}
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
            throw new Exception("Это операция из старого шаблона без настроек. Создайте SPIRAL_POCKET из QM_SPIRAL V1.14 и укажите параметры в NX.");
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
                double[] center=Pos(Frame.Abs(m.XY.C,m.Helix?m.Z:z));double r=(m.XY.P-m.XY.C).Len;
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
                        a.ArcCenter=Frame.Abs(m.XY.C,m.Helix?m.Z:previousZ);a.ArcRadius=(m.XY.P-m.XY.C).Len;a.ArcAxis=Frame.Z;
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
                        if(m.Helix){
                            var turn=(PathHelixMotion)data;
                            if(k<2||!(turn.NumberOfRevolutions>0)||Math.Abs(turn.NumberOfRevolutions-m.Revolutions)>1e-7||
                                Math.Abs(Frame.Height(a.ArcCenter)-m.Z)>.0001||Math.Abs(SPFrame.Dot(a.ArcAxis,Frame.Z)-1)>1e-8||
                                Moves[k-2].Z<=m.Z||
                                (RotateAbout(Moves[k-2].XY.P,m.XY.C,m.XY.Dir*2*Math.PI*(turn.NumberOfRevolutions%1))-m.XY.P).Len>.0001)
                                throw new Exception("NX изменил число витков, центр, ось или конец винтового движения.");
                        }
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
        if(Native(op))throw new Exception("Параметры V1.14 задаются в самой операции NX.");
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
    public const string SCRIPT_VERSION="V1.14";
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
                    "Да — обновить модуль, шаблоны и события CAM для следующих сеансов NX.\r\n"+
                    "Нет — отключить автоподключение.\r\nОтмена — оставить всё как есть.":
                    "Подключать SPIRAL_POCKET при каждом запуске NX?\r\n\r\n"+
                    "Да — для вашей учётной записи Windows. NX будет читать личные копии шаблонов и событий CAM и путь к DLL. Настройку увидят и другие версии NX в этой учётной записи.\r\n\r\n"+
                    "Нет — только в этом сеансе NX.\r\nОтмена — ничего не менять.";
                prompt+="\r\n\r\nЖурнал подключит личные события CAM (UGII_CAM_USER_DEF_EVENT_DIR) и перечитает конфигурацию CAM. Для значка будет использован свободный UGII_BITMAP_PATH. Сохраните работу перед установкой.";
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
                    "\r\n\r\nCreate Operation → QM_SPIRAL → SPIRAL_POCKET\r\nВ новых операциях обе галочки находятся в Main → Start Events → Spiral Pocket. Оставьте Status = Inactive.\r\nВ следующих сеансах запускать журнал не нужно."+
                    "\r\n\r\nПосле обновления скрипта или изменения списков шаблонов запустите журнал один раз и выберите «Да». Для отключения выберите «Нет».",false);return;
            }
            SPInstall.Register(p);
            if(legacy){new SPForm(p,src,false).Run();return;}
            UFSession.GetUFSession().Ui.SetStatus("Spiral Pocket "+SCRIPT_VERSION+" | Create Operation > QM_SPIRAL > SPIRAL_POCKET | Main > Start Events > Spiral Pocket");
        }catch(Exception e){Message("Подключение или работа в NX"+Environment.NewLine+Details(e),true);}
    }
    public static int GetUnloadOption(string arg){return (int)Session.LibraryUnloadOption.Immediately;}
#endif
}

#if !SPIRAL_MODULE
// Install the journal payload separately from the user's CAM part and Siemens files.
// NX's Create Operation bitmap is keyed by template subtype. Keep the
// generic mill_planar bitmap and existing user bitmap folders untouched.
internal static class SPArtwork {
    internal const string Key="UGII_BITMAP_PATH";
    internal const string Name="SPIRAL_POCKET.bmp";
    internal static string Folder(string dir){return System.IO.Path.Combine(dir,"Icons")+"\\";}
    internal static byte[] Bitmap(int size){
        // Archimedean tool centre line with a solid end-mill seen from +Z.
        int row=(size*3+3)&~3;
        byte[] data=new byte[54+row*size];
        using(var w=new System.IO.BinaryWriter(new System.IO.MemoryStream(data))){
            w.Write((ushort)0x4D42);w.Write(data.Length);w.Write(0);w.Write(54);
            w.Write(40);w.Write(size);w.Write(size);w.Write((ushort)1);w.Write((ushort)24);
            w.Write(0);w.Write(size*row);
        }
        double turn=Math.PI*2,angle=-Math.PI/4,span=2.78*turn;
        // Snap the cutter centre to the pixel grid so the 24px disc has
        // symmetric rounded corners at the native toolbar resolution.
        double px=Math.Round(size*(.493+.5*Math.Cos(angle)))/size-.493;
        double py=Math.Round(size*(.531+.5*Math.Sin(angle)))/size-.531;
        for(int j=0;j<size;j++)for(int i=0;i<size;i++){
            double x=(i+.5)/size-.493,y=(j+.5)/size-.531;
            double r=Math.Sqrt(x*x+y*y),a=(angle-Math.Atan2(y,x)+turn)%turn;
            int rgb=0xFF00FF;
            if((x-px)*(x-px)+(y-py)*(y-py)<.073*.073)rgb=0xFF7900;
            else{
                for(double t=a;t<span;t+=turn){
                    if(Math.Abs(r-.5*(1-t/span))<.030){rgb=0x0093A7;break;}
                }
                if(r<.030)rgb=0x0093A7;
            }
            int index=54+(size-j-1)*row+3*i;
            data[index]=(byte)rgb;data[index+1]=(byte)(rgb>>8);data[index+2]=(byte)(rgb>>16);
        }
        return data;
    }
    internal static void Prepare(string dir){
        string folder=Folder(dir),file=System.IO.Path.Combine(folder,Name);
        byte[] art=Bitmap(24);
        System.IO.Directory.CreateDirectory(folder);
        if(!System.IO.File.Exists(file))
            using(var f=new System.IO.FileStream(file,System.IO.FileMode.CreateNew,System.IO.FileAccess.Write,System.IO.FileShare.None))
                f.Write(art,0,art.Length);
        if(System.IO.Directory.GetFileSystemEntries(folder).Length!=1||
           !Convert.ToBase64String(System.IO.File.ReadAllBytes(file)).Equals(Convert.ToBase64String(art)))
            throw new Exception("Проверьте личный каталог значков Spiral Pocket. В нём есть изменения. "+folder);
    }
    internal static void Connect(Session s,string dir){
        string current=s.GetEnvironmentVariableValue(Key);
        if(!String.IsNullOrEmpty(current)||!String.IsNullOrEmpty(Environment.GetEnvironmentVariable(Key)))return;
        Environment.SetEnvironmentVariable(Key,Folder(dir),EnvironmentVariableTarget.Process);
        s.SetEnvironmentVariableValue(Key,Folder(dir));
    }
}

internal static class SPInstall {
    internal const string Variable="QM_SPIRAL_PLANAR",LegacyVariable="QM_SPIRAL_POCKET",LibraryName="QMSpiral114.dll";
    const string Template="QM_SPIRAL";
    // A clean metric NX 2606 template carries the native Explorer layout.
    // Its only operation is an empty SPIRAL_POCKET with one inactive settings
    // UDE. Installing the template must not switch parts or reload an older
    // QM_SPIRAL.prt that NX may still be using in the current session.
    static void TemplatePart(string path){
        byte[] template=Convert.FromBase64String(SPLayout.Data);
        if(template.Length!=70479)throw new Exception("Встроенный шаблон неполный. Загрузите журнал заново.");
        if(!System.IO.File.Exists(path)){
            using(var f=new System.IO.FileStream(path,System.IO.FileMode.CreateNew,System.IO.FileAccess.Write,System.IO.FileShare.None)){
                f.Write(template,0,template.Length);
            }
        }
        byte[] installed=System.IO.File.ReadAllBytes(path);
        bool same=installed.Length==template.Length;
        for(int i=0;same&&i<template.Length;i++)same=template[i]==installed[i];
        if(!same)throw new Exception("Личный шаблон отличается от встроенного. Сохраните его отдельно и повторите установку без этого файла."+Environment.NewLine+path+Environment.NewLine+"SHA-256 шаблона "+SPLayout.Hash);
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
    internal static string Prepare(Part p,string dir){
        System.IO.Directory.CreateDirectory(dir);
        Module(System.IO.Path.Combine(dir,LibraryName));
        SPArtwork.Prepare(dir);
        string events=SPStartup.PrepareEvents(p,dir);
        TemplatePart(System.IO.Path.Combine(dir,Template+".prt"));
        return events;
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
        if(Active(s)&&string.IsNullOrEmpty(prior))throw new Exception("В этой сессии уже подключён другой QM_SPIRAL. Сохраните работу, перезапустите NX и запустите журнал V1.14 до создания операции.");
        if(!Active(s))Prepare(p,dir);else Module(dll);
        Environment.SetEnvironmentVariable(Variable,dll,EnvironmentVariableTarget.Process);
        s.SetEnvironmentVariableValue(Variable,dll);
        const string old=LegacyVariable;
        if(string.IsNullOrEmpty(Environment.GetEnvironmentVariable(old))){
            Environment.SetEnvironmentVariable(old,dll,EnvironmentVariableTarget.Process);
            s.SetEnvironmentVariableValue(old,dll);
        }
        SPArtwork.Connect(s,dir);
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
    const string Events="UGII_CAM_USER_DEF_EVENT_DIR";
    static readonly string[] Keys={SPInstall.Variable,SPInstall.LegacyVariable,Events,SPArtwork.Key,Sets};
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
        if(key==SPArtwork.Key)return Equal(components[1],"Icons");
        if(key==Events)return System.Text.RegularExpressions.Regex.IsMatch(components[1],@"^Events-[0-9A-F]{16}$");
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
    internal static string Configuration(Session s){
        string cfg;
        UFSession.GetUFSession().Cam.AskConfigFile(out cfg);
        if(String.IsNullOrEmpty(cfg)||!System.IO.File.Exists(cfg))throw new Exception("Не найден файл текущей конфигурации CAM.");
        return cfg;
    }
    static string EventCatalog(Session s,string dir,string cfg){
        string resource=System.IO.Path.Combine(s.GetEnvironmentVariableValue("UGII_BASE_DIR"),"MACH","resource");
        string source=System.IO.Path.Combine(resource,"user_def_event");
        string active=s.GetEnvironmentVariableValue(Events);
        string parent=System.IO.Path.GetDirectoryName(dir.TrimEnd('\\'));
        var startup=new SPStartup(parent,new SPAccount());
        if(!SameDir(source,active)&&!startup.Owned(Events,active)&&!SameDir(System.IO.Path.GetDirectoryName(active.TrimEnd('\\')),dir))
            throw new Exception("Обнаружен отдельный каталог "+Events+". Его необходимо сохранить. Автоматическая установка остановлена.");
        bool supported=false;
        foreach(string line in System.IO.File.ReadAllLines(cfg)){
            if(!line.Trim().StartsWith("USER_DEFINED_EVENTS,",StringComparison.OrdinalIgnoreCase))continue;
            if(!Equal(line.Trim(),"USER_DEFINED_EVENTS,${UGII_CAM_USER_DEF_EVENT_DIR}ude.cdl,${UGII_CAM_USER_DEF_EVENT_DIR}ude.tcl")||supported)
                throw new Exception("Текущая конфигурация использует особый каталог USER_DEFINED_EVENTS. Настройки не заменены.");
            supported=true;
        }
        if(!supported)throw new Exception("В конфигурации CAM нет USER_DEFINED_EVENTS.");
        var output=new Dictionary<string,byte[]>(StringComparer.OrdinalIgnoreCase);
        foreach(string file in System.IO.Directory.GetFiles(source)){
            string ext=System.IO.Path.GetExtension(file);
            if(!Equal(ext,".cdl")&&!Equal(ext,".tcl"))continue;
            byte[] data=System.IO.File.ReadAllBytes(file);
            if(System.Text.Encoding.ASCII.GetString(data).IndexOf(SPOptions.Name,StringComparison.OrdinalIgnoreCase)>=0)
                throw new Exception("В каталоге событий уже есть "+SPOptions.Name+". Настройки не заменены.");
            if(Equal(System.IO.Path.GetFileName(file),"ude.cdl")){
                byte[] add=System.Text.Encoding.ASCII.GetBytes("\r\n"+SPOptions.Definition.Replace("\r","").Replace("\n","\r\n")+"\r\n");
                int n=data.Length;Array.Resize(ref data,n+add.Length);Buffer.BlockCopy(add,0,data,n,add.Length);
            }
            output.Add(System.IO.Path.GetFileName(file),data);
        }
        if(!output.ContainsKey("ude.cdl")||!output.ContainsKey("ude.tcl"))throw new Exception("Не найден стандартный каталог событий CAM.");
        foreach(string folder in System.IO.Directory.GetDirectories(dir,"Events-*")){
            if(System.Text.RegularExpressions.Regex.IsMatch(System.IO.Path.GetFileName(folder),@"^Events-[0-9A-F]{16}$")&&Matches(folder,output,"*"))
                return folder+"\\";
        }
        string dest=System.IO.Path.Combine(dir,"Events-"+Guid.NewGuid().ToString("N").Substring(0,16).ToUpperInvariant());
        System.IO.Directory.CreateDirectory(dest);
        foreach(var row in output){
            using(var stream=new System.IO.FileStream(System.IO.Path.Combine(dest,row.Key),System.IO.FileMode.CreateNew,System.IO.FileAccess.Write,System.IO.FileShare.None))
                stream.Write(row.Value,0,row.Value.Length);
        }
        if(!Matches(dest,output,"*"))throw new Exception("Не удалось проверить личный каталог событий CAM.");
        return dest+"\\";
    }
    internal static string PrepareEvents(Part p,string dir){
        var s=Session.GetSession();
        string cfg=Configuration(s);
        string next=EventCatalog(s,dir,cfg),prior=s.GetEnvironmentVariableValue(Events);
        if(SameDir(next,prior))return next;
        string before=Environment.GetEnvironmentVariable(Events);
        Tag work=p.Tag,display=s.Parts.Display.Tag,setup=p.CAMSetup.Tag;
        try{
            Environment.SetEnvironmentVariable(Events,next,EnvironmentVariableTarget.Process);
            s.SetEnvironmentVariableValue(Events,next);
            s.CAMSession.SpecifyConfiguration(cfg);
            if(s.Parts.Work.Tag!=work||s.Parts.Display.Tag!=display||p.CAMSetup.Tag!=setup||!Equal(Configuration(s),cfg))
                throw new Exception("После загрузки событий изменился контекст CAM. Проверьте рабочую деталь.");
        }catch(Exception e){
            Environment.SetEnvironmentVariable(Events,before,EnvironmentVariableTarget.Process);
            s.SetEnvironmentVariableValue(Events,prior);
            try{s.CAMSession.SpecifyConfiguration(cfg);}catch(Exception restore){
                throw new Exception("Не удалось вернуть конфигурацию CAM. Перезапустите NX. "+restore.Message,e);
            }
            throw;
        }
        return next;
    }
    static bool Matches(string folder,Dictionary<string,byte[]> output,string pattern="*.opt"){
        if(System.IO.Directory.GetFiles(folder,pattern).Length!=output.Count)return false;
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
        string cfg=Configuration(s);
        if(!System.IO.File.Exists(cfg)||!SameDir(System.IO.Path.GetDirectoryName(cfg),System.IO.Path.Combine(resource,"configuration")))
            throw Conflict("UGII_CAM_CONFIG");
        string opt=null;
        foreach(string row in System.IO.File.ReadAllLines(cfg)){
            const string prefix="TEMPLATE_OPERATION,${UGII_CAM_TEMPLATE_SET_DIR}";
            if(row.Trim().StartsWith(prefix,StringComparison.OrdinalIgnoreCase)){opt=row.Trim().Substring(prefix.Length).Trim();break;}
        }
        if(String.IsNullOrEmpty(opt))throw Conflict("TEMPLATE_OPERATION");
        var before=new string[Keys.Length];
        string icons=SPArtwork.Folder(dir);
        for(int i=0;i<Keys.Length;i++){
            string key=Keys[i];before[i]=account.Read(key);
            if(key==SPArtwork.Key){
                string activeIcons=s.GetEnvironmentVariableValue(key);
                if(!String.IsNullOrEmpty(account.Machine(key))||(!String.IsNullOrEmpty(before[i])&&!Owned(key,before[i]))||
                   (!String.IsNullOrEmpty(activeIcons)&&!Owned(key,activeIcons)))icons=before[i];
                continue;
            }
            if(!String.IsNullOrEmpty(account.Machine(key))||(before[i]!=null&&!Owned(key,before[i])))throw Conflict(key);
            if(key!=Sets&&key!=Events){
                string v=s.GetEnvironmentVariableValue(key);
                if(!String.IsNullOrEmpty(v)&&!Owned(key,v))throw Conflict(key);
            }
        }
        string current=Environment.GetEnvironmentVariable(SPInstall.Variable);
        if(SPInstall.Active(s)&&String.IsNullOrEmpty(current))throw Conflict("QM_SPIRAL");
        bool now=String.IsNullOrEmpty(current)||Equal(current,dll);
        string next=PrepareSet(source,opt);
        string events=SPInstall.Prepare(p,dir);
        if(now)SPInstall.Register(p,dir);
        Apply(before,new[]{dll,dll,events,icons,next},true);
        return now;
    }
}
#endif

#if !SPIRAL_MODULE
internal static class SPLayout {
    internal const string Hash="9AE37AA70A5A66A35F22A53A39D85E7B4086D3168430C2502BE60ACA7F690DFB";
    internal const string Data=
        "U1BMTVNTVFIGsRYAAAAAAAAGEwEAAAAAAEhFQURFUgsAAAAGAAAAL1Jvb3QvYR7Js/pg0RGK2QgANi+zAg8AAAAvUm9vdC9GYXN0TG9hZC8AAAAAAAAAAAAAAAAAAAAA"+
        "CwAAAC9Sb290L3BhcnQvAAAAAAAAAAAAAAAAAAAAAA4AAAAvUm9vdC9VR19QQVJULwAAAAAAAAAAAAAAAAAAAAAZAAAAL1Jvb3QvRmFzdExvYWQvUk1GYXN0TG9hZFQF"+
        "AAAAAAAARQwAAAAAAAAYAAAAL1Jvb3QvRmFzdExvYWQvU3RydWN0dXJlmREAAAAAAADDBAAAAAAAACEAAAAvUm9vdC9GYXN0TG9hZC9FeHRlcm5hbFJlZmVyZW5jZXNc"+
        "FgAAAAAAAFUAAAAAAAAAFQAAAC9Sb290L1VHX1BBUlQvVUdfUEFSVLEWAAAAAAAAVfUAAAAAAAAgAAAAL1Jvb3QvVUdfUEFSVC9FeHRlcm5hbFJlZmVyZW5jZXMGDAEA"+
        "AAAAAHMAAAAAAAAAEQAAAC9Sb290L3FhZm1ldGFkYXRheQwBAAAAAAD9AAAAAAAAABAAAAAvUm9vdC9wYXJ0L2F0dHJzdg0BAAAAAAAPAgAAAAAAAA4BDQFVR0lJICBG"+
        "AAAAAAABAAAAAAAOAEpR6jQAAFIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAASlHqNDM1NzgxZThhLTgwMjItNGNjZi04MGU5LWMwZTg3MjA4MjlhZAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAANAP8AAQAOAAAAAAAAAAAAAAAAAAAgCAAAAA8AAAAAAAAAAAAAAAAAEAAAAAAAAgDEXVwUAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAADYUhhAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAD/////AAAAAAAADDlPTQEBAAAACgAAACVzAADNLShrDgAAAHg2NC9XaW5kb3dzIE5UFAAAAFFNX1NQSVJBTF9MQVlPVVQucHJ0CQAA"+
        "AAEAAAAAAAAAIwAAACsAAAAAAAAAAAAAAAAAAAAeCwAAEw5VR1M6Ok9NOjpNZXRhAghVR1M6OlJNMBhVR1M6OkFzc3k6OlJlZmVyZW5jZVNldAYQVUdTOjpSTV9jb21w"+
        "bGV4EBZVR1M6OlBhcnQ6OlVuaXQ6OlJvb3QGK1VHUzo6QXR0cjo6REF0dHJpYnV0ZURlc2NyaXB0aW9uRGVwb3NpdG9yeQUMVUdTOjpNQVRSSVgHDVVHUzo6RVNfYmFz"+
        "ZRIeVUdTOjpBdHRyOjpMV1N0cmluZ0NBdHRyaWJ1dGUCJFVHUzo6RGlzcGxheTo6UGFydFZpc3VhbGl6YXRpb25EYXRhAx9VR1M6OlBhcnQ6OlVuaXQ6Ok1lYXN1cmVz"+
        "VGFibGUCDFVHUzo6UkVGU0VUBAhVR1M6OlNPEx9VR1M6OkJhc2VUeXBlczo6RXh0ZW5kZWRPYmplY3QCHlVHUzo6QXR0cjo6TFdTdHJpbmdUQXR0cmlidXRlAhxVR1M6"+
        "OkF0dHI6OlN0cmluZ1RBdHRyaWJ1dGUCFlVHUzo6QXR0cjo6VEF0dHJpYnV0ZQIVVUdTOjpBdHRyOjpBdHRyaWJ1dGUFARRVR1M6Ok9NOjpSb290T2JqZWN0OBOwS6X+"+
        "kRv2eQEYVUdTOjpPTTo6U2F2ZUF1ZGl0VHJhaWyAyRZglJwYaqieQQEdVUdTOjpPTTo6U2F2ZUF1ZGl0VHJhaWxFbnRyeYDIFudzX7Gm31D1Ag1VR1M6OlJNX3BhcnRl"+
        "F4/A9+QlWnDIAh5VR1M6OlJNX2NyZWF0aW9uX2Rpc3BsYXlfZGF0YYj8FggulJqkSNWrAxhVR1M6OkFzc3k6OlJlZmVyZW5jZVNldIPoGBPm7P3N1B86ARlVR1M6Ok9N"+
        "OjpPcHRQb2ludGVyVmFsdWWBUhwroNl7A4VlGAIbVUdTOjpSTV9kb3VibGVfcmVjb3JkX2FyZWGD6B32GRc/ZBWiugIgVUdTOjpSTV9vbmVfY29tcGxleF9yZWNvcmRf"+
        "YXJlYYXcHY45Q+ilVwVHAh1VR1M6OlJNX29uZV9saW5rX3JlY29yZF9hcmVhhEwddUDQ1gOFZRgEDFVHUzo6TkFNUkVDDB5XSRVTYLVEvwUWVUdTOjpQYXJ0OjpVbml0"+
        "OjpSb290gfQfy8XLWePKX7sGK1VHUzo6QXR0cjo6REF0dHJpYnV0ZURlc2NyaXB0aW9uRGVwb3NpdG9yeaAnEB9DNAmM6+lsTQcMVUdTOjpNQVRSSVhmG6JWXttW3JZM"+
        "CBdVR1M6OkVTX3BhcnRfYXR0cmlidXRlgr0aueZfWtjO7xgJHlVHUzo6QXR0cjo6TFdTdHJpbmdDQXR0cmlidXRloCcQIDbN6wPJyqTvCiRVR1M6OkRpc3BsYXk6OlBh"+
        "cnRWaXN1YWxpemF0aW9uRGF0YWUf58KIHqela6YLH1VHUzo6UGFydDo6VW5pdDo6TWVhc3VyZXNUYWJsZYPoE+IHJXcV6ejyARZVR1M6Ok9NOjpUYWdnZWRPYmplY3QG"+
        "FAXmNvYoC+eQARhVR1M6Ok9NOjpTdG9yYWJsZU9iamVjdAQVTUGsWAVdzAIBGFVHUzo6T006Ok1ldGhvZGljT2JqZWN0gP8Ak8PUYgVdzAIBE1VHUzo6T006OlN1Yk9i"+
        "amVjdID9FR7SiYUFXcwCARlVR1M6Ok9NOjpWZXJzaW9uZWRPYmplY3SAxBM9UbAMVlF6OAwbVUdTOjpFU19iYXNlX3JlZmVyZW5jZV9zZXSAyRlmnJphEBrv3A0IVUdT"+
        "OjpTT4DIGvxRm57L4uaMAhtVR1M6OlJNX2Rpc3BsYXlhYmxlX2VudGl0eYEsG8xSEMtfMtimAg9VR1M6OlJNX2VudGl0eYDIFzBfc4kDm6aCARVVR1M6Ok9NOjpPcHRB"+
        "dHRWYWx1ZYEhFqEpRbn+GvRXAhRVR1M6OlJNX3JlY29yZF9hcmVhgZAWCN1wFiktWZYCF1VHUzo6Uk1fY29tcGxleF9yZWNvcmSFeBZYzhQ9BV3MAg4fVUdTOjpCYXNl"+
        "VHlwZXM6OkV4dGVuZGVkT2JqZWN0ZRsHrrE8BV3MAg8eVUdTOjpBdHRyOjpMV1N0cmluZ1RBdHRyaWJ1dGWgJxAhZjvSegVdzAIQHFVHUzo6QXR0cjo6U3RyaW5nVEF0"+
        "dHJpYnV0ZaAnECI/gCMMycqk7xEWVUdTOjpBdHRyOjpUQXR0cmlidXRloCcQI60A9HPJyqTvEhVVR1M6OkF0dHI6OkF0dHJpYnV0ZaAnEBZwkglQKS1ZlgMbEmZpcnN0"+
        "X3JlY29yZF9hcmVhgM8bFG1fdXNlckF0dHJpYnV0ZUxpc3SA0AICAwIRAgQCAwIDAgICAgMCAgEBAQEBAQEBAQEBAQEBAQEBIAgAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAByCgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAABoCAAAlQgAAA8KAABKCgAAWQoAAGMKAADCCgAADwsAAB0LAAAJAAAAAQAAAAMAAABVAAAABgAAAFoAAAAYAAAAVAAAANIAAAAHAAAA"+
        "AwExRGVzaWduY2VudGVyIDI2MDYuNjAwMSAtIEV4dGVybmFsIFVzZXIgRnVuY3Rpb24AFUNvZGV4U2FuZGJveE9mZmxpbmUAQQACBQEAAwADBQIA4GsoLc3/m0e324FJ"+
        "AhPgaygtzf/oudtKgW8DE4FwAwAAAwMBMPAARfAB8ALwA/AE8AXwBvAHRPAI8AnwCkHwC/AM8A3wDvAP8BDwEfAS8BPwFPAV8BbwF/AY8BnwGvAb8BzwHfAeQkPwH/Ag"+
        "RvAh8CLwI/Ak8CXwJvAn8CgBEQWAhgILAQAABeB/////AOB/////AwAABeB/////4H/////gf////wQAAAWAvwQJBAMABeB/////4H/////gf////wYAAAXgf////+B/"+
        "////4H////8HAAAF4H/////gf////+B/////CgAABX0AAC4AAAV2AAAvAAAFgIHgf////wlHAAEFgKvgf////wlHAAIFgJ8AAICiAAAFgIcI4H////+ApAAABXYAAIDE"+
        "AAAFdgAAgMUAAAV94H/////gf////4EBAAD/8Cn/ATADDA0cHS40NTY4PD0+QWVoamtvcXR1dnl6e4CAgIGAiYCTgKaA2YDbglmCWoJbgouCjYKOhkWGRolhiWeJaYnF"+
        "iimgGi4AAIFgAQEACAoMAgP/BwDwAAgJCgDgQAEAYUOnAWYLAwdFbXB0eQACzAwdIAEEAAAAQQEEAcBFBACAhoEBAAMAAP////8CAv8AXwEEAUX/AYPoAAACAv8AXwEE"+
        "AQABAgLwKgA4AQMGAQAAAAEAAQUfTlhfTWF0ZXJpYWxNaXNzaW5nQXNzaWdubWVudHMAB0ZBTFNFAAtNYXRlcmlhbHMAHU5YX01hdGVyaWFsTXVsdGlwbGVBc3NpZ25l"+
        "ZAACA/8HBwDwAAkApwFmCwMWUU1fU1BJUkFMX0xBWU9VVC5wcnQAAvABEBAAgQAGBAYCBgOBAAYBBgIGAwwBBAHARQQAgIaBAQQCAAQCAAIC/wBfAQQBAAAAAAABAAUA"+
        "GwICTgUASwICTgUADgICTgUASQICTgUAQgICTgUAVAICTgUATAICTgUACgIDTgUAGgICTgUAGAICTgUAQwICTgUAgJcCAk4FAICDAgJOBQBlAgJOBQBnAgJOBQBqAgJO"+
        "BQBiAgJOBQCAlgIDTgUAgIECAk4FAICZAgJOBQCAlQICTgUAYQICTgUAXwICTgUAYwICTgUAYAICTgUAgIQCAk4FAICFAgJOBQCAkAICTgUAgLYCAk4FAICSAgJOBQAJ"+
        "AgJOBQAcAgJOBQAGAgJOBQBKAgJOBQCBSgMDTgUAEQICTgUAEgICTgUAEwICTgUAXAICTgUACwICTgUAgUsDA04FAAUBAU4FACACAk5z9r9A72J/UtbnO/P/////AAAA"+
        "AAAABLdPTQEBAAAACgAAACcSAADNLShrDgAAAHg2NC9XaW5kb3dzIE5UFAAAAFFNX1NQSVJBTF9MQVlPVVQucHJ0AwAAAAEAAAAAAAAADQAAAAAAAAAAAAAAAAAAAAAA"+
        "AACrBAAABg5VR1M6Ok9NOjpNZXRhAipVR1M6OkFzc3k6OlN0cnVjdHVyZURlc2NyaXB0aW9uOjpTYXZlRGF0YRMrVUdTOjpBc3N5OjpTdHJ1Y3R1cmVEZXNjcmlwdGlv"+
        "bjo6UGFydEhpbnRzAjhVR1M6OkFzc3k6OlN0cnVjdHVyZURlc2NyaXB0aW9uOjpFbnRpdHlUeXBlQW5kTGF5ZXJJbmZvAg1VR1M6Ok9NX21hcHMYARRVR1M6Ok9NOjpS"+
        "b290T2JqZWN0OAewS6X+kRv2eQIqVUdTOjpBc3N5OjpTdHJ1Y3R1cmVEZXNjcmlwdGlvbjo6U2F2ZURhdGGD6AqHIu6KrpOqDgMrVUdTOjpBc3N5OjpTdHJ1Y3R1cmVE"+
        "ZXNjcmlwdGlvbjo6UGFydEhpbnRzg+gLXOl0V/8CVJQCNFVHUzo6QXNzeTo6U3RydWN0dXJlRGVzY3JpcHRpb246Ok9jY1BhcnRGaWxlSGlzdG9yeYXcC+Xmf+JX1WCS"+
        "BDhVR1M6OkFzc3k6OlN0cnVjdHVyZURlc2NyaXB0aW9uOjpFbnRpdHlUeXBlQW5kTGF5ZXJJbmZvg+gL6TwjdUPTMXgFFVVHUzo6T01faW50X2Jvb2xfbWFwjzwMPgn2"+
        "afDFHH8BFlVHUzo6T006OlRhZ2dlZE9iamVjdAYIBeY29igL55ABGFVHUzo6T006OlN0b3JhYmxlT2JqZWN0BAlNQaxYBV3MAgEYVUdTOjpPTTo6TWV0aG9kaWNPYmpl"+
        "Y3SA/wCTw9RiBV3MAgEZVUdTOjpPTTo6VmVyc2lvbmVkT2JqZWN0gMQHPVGwDFZRejgBE1VHUzo6T006OlN1Yk9iamVjdID9CR7SiYUFXcwCBRpVR1M6Ok9NX2luZGV4"+
        "X2Zvcl9pbnRfbWFwgrwNaCrQPFfVYJIFFlVHUzo6T01faW5kZXhfZm9yX21hcGUHiLJxKosjM3sCAgICAwIBAQEBAQEBAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAJADAACXAwAAfQQAAAMAAAABAAAAAwAAAAQAAABBAAAGAgAAAgIBgYGAgACA9e/5v38CAAABAwQNRW50aXJlIFBhcnQABAdF"+
        "bXB0eQAAAAAAAAABAwAAAAD///8AAAAAAQMBAQEDAQADQf//AQMFATBBgIA0dICmOIJZgNlrPA2gGi5viWGKKYlpanuCiwwdLgOAk2U2doZGeoJbgNscPoKOcYCBNXWJ"+
        "xYZFiWdoeYCJglo9go0BMIEBAIEEAAAAAAAAAAAAAAAAAAAAAIEBAAICAAAAAAAAAAAAAAAAAIEEAgAAAAAAAAABAAUAAAQBA+AcexvMxZvsVAEDBAQAAAAAAAAA/wAA"+
        "AAACEQIBEQEBAQEBAQECAQEBAQEBAQEBAuBVVZVVAREAAAAAAAAAAAAAAAAAAAAAXh5TENsFFtQfszqPRVhUUkVGU1RSRUFNAwAAADsAAAACAgAAAAYAAAAtAAAABwAA"+
        "ADQAAAAAAAAAAQAAAAABAQEAAAAAAQEBAAAAFABRTV9TUElSQUxfTEFZT1VULnBydAIAAAAFAAAABwAAAAEAAAABAAAAdAAAAAAAAAAAAAAAAwAAAAMAAACy6QAAAAAA"+
        "AAAAAAAEAAAABAAAAK/uAAAAAAAAAAAAAAYAAAAGAAAAtPIAAAAAAAAAAAAABQAAAAUAAABT9QAAAAAAAAwAAADA0fHt/////wAAAAAAAOkuT00BAQAAAAoAAAAlEwEA"+
        "zS0oaw4AAAB4NjQvV2luZG93cyBOVBQAAABRTV9TUElSQUxfTEFZT1VULnBydGACAAABAAAAAAAAANkAAAAAAAAAAAAAAAAAAAAAAAAAIukAAGwOVUdTOjpPTTo6TWV0"+
        "YQIIVUdTOjpSTTAUVUdTOjpTa2V0Y2g6OkNvbG9ycwYLVUdTOjpQT0lOVEENVUdTOjpFU19iYXNlEgtVR1M6OkxBWUVSAwxVR1M6OlVHRk9OVAQLVUdTOjpDT0xPUgIN"+
        "VUdTOjpDU1lTVEVNDBhVR1M6OkNhbTo6Q3V0dGVyRGlzcGxheQIOVUdTOjpTS0VMRVRPThsJVUdTOjpEV0cLDFVHUzo6TUFUUklYBxVVR1M6OkRpc3BsYXk6OkNhbWVy"+
        "YQYKVUdTOjpWSUVXagxVR1M6OkxBWU9VVAgYVUdTOjpBc3N5OjpSZWZlcmVuY2VTZXQGClVHUzo6UE1PUAsOVUdTOjpQQVRIX3VkZQcMVUdTOjpOQ0dFT00DC1VHUzo6"+
        "TkNNQ1QLD1VHUzo6TUFDSElOSU5HAwtVR1M6Ok5DR1JQBgpVR1M6OlBBVEggDlVHUzo6Q2FtOjpOY20CG1VHUzo6Q2FtOjpDbHJnZW9tQXV0b1BsYW5lAwxVR1M6Ok5D"+
        "VEFTSwQLVUdTOjpTRVRVUAsMVUdTOjpOQ01USEQCDVVHUzo6Q1VUTVRIRAIMVUdTOjpDQU1NQVQCClVHUzo6RElSUhcLVUdTOjpYRk9STTYNVUdTOjpESVNQTEFZRxZV"+
        "R1M6OlBhcnQ6OlVuaXQ6OlJvb3QGK1VHUzo6QXR0cjo6REF0dHJpYnV0ZURlc2NyaXB0aW9uRGVwb3NpdG9yeQUKVUdTOjpBQ09NCCRVR1M6OkRpc3BsYXk6OlBhcnRW"+
        "aXN1YWxpemF0aW9uRGF0YQMMVUdTOjpUT0xDT00DElVHUzo6U29saWQ6OlRvcG9sGxFVR1M6OkFubm90OjpSb290FBZVR1M6OkFubm90OjpEaW1lbnNpb24sD1VHUzo6"+
        "UE1JOjpSb290DA5VR1M6OkRSQVdJTkdTSBhVR1M6OlByb2RJbnQ6OlJvb3RHcm91cAMhVUdTOjpEcmF3aW5nOjpTaGVldE51bWJlck1hbmFnZXIDJ1VHUzo6RHJhd2lu"+
        "Zzo6U2luZ2xlTGluZVJlcHJlc2VudGF0aW9uAiBVR1M6OkRyYXdpbmc6OlNoaXBEcmF3aW5nT2JqZWN0BCRVR1M6OkRyYXdpbmc6OkJvcmRlckFuZFpvbmVTZXR0aW5n"+
        "cwQqVUdTOjpEcmF3aW5nOjpTZWNvbmRhcnlDb21wb25lbnRzU2V0dGluZ3MCHVVHUzo6T006OlNhZmVTdHJpbmdPYmplY3RNYXACG1VHUzo6UE1JOjpGaWx0ZXJDb2xs"+
        "ZWN0aW9uAhxVR1M6OlBNSTo6UmVuZGVyUHJlZmVyZW5jZXMCHlVHUzo6UE1JOjpBbm5vdGF0aW9uUGxhbmVEYXRhAiFVR1M6OlBNSTo6UHJvZHVjdEdyaWRQcmVmZXJl"+
        "bmNlcwIfVUdTOjpBbm5vdDo6Q2FsbG91dFByZWZlcmVuY2VzBRlVR1M6OkFubm90OjpCcmVha1NldHRpbmcCKFVHUzo6QW5ub3Q6OkZvcmVzaG9ydGVuaW5nU3ltYm9s"+
        "U2V0dGluZwIhVUdTOjpBbm5vdDo6RGltZW5zaW9uUHJlZmVyZW5jZXMGGVVHUzo6QW5ub3Q6OkJhbGxvb25QcmVmcwMdVUdTOjpBbm5vdDo6RGF0dW1UYXJnZXRQcmVm"+
        "cwIlVUdTOjpBbm5vdDo6TGVhZGluZ1RyYWlsaW5nWmVyb1ByZWZzAhtVR1M6OkFubm90OjpKb2dQcmVmZXJlbmNlcwINVUdTOjpPTV9tYXBzGBtVR1M6Ok9NOjpJbnRJ"+
        "bnRUb09iamVjdE1hcAImVUdTOjpBbm5vdDo6Q2FsbG91dFByZWZlcmVuY2VzRWxlbWVudAIfVUdTOjpQYXJ0OjpVbml0OjpNZWFzdXJlc1RhYmxlAiNVR1M6OkRpc3Bs"+
        "YXk6OkRpc3BsYXlCb2R5Q29udGFpbmVyAx5VR1M6OkRpc3BsYXk6OkZhY2V0aW5nT3B0aW9ucwQVVUdTOjpDYW06OkVuZ1JldERhdGECC1VHUzo6UEFSQU0SEFVHUzo6"+
        "Uk1fY29tcGxleBAMVUdTOjpDUEFSQU0FE1VHUzo6Q2FtOjpUcmF2RGF0YQITVUdTOjpDYW06OlRpbHREYXRhAhlVR1M6OkNhbTo6RGVsZWdhdGVPYmplY3QCC1VHUzo6"+
        "RFJJTEwDClVHUzo6TUlMTAYoVUdTOjpNb2RsOjpOWFBhcmFzb2xpZFZlcnNpb25pbmdTZXJ2aWNlBCVVR1M6OlN5c3RlbTo6TmF0aXZlVmVyc2lvbmluZ1NlcnZpY2UE"+
        "G1VHUzo6QXR0cjo6TFdJbnRUQXR0cmlidXRlAh5VR1M6OkF0dHI6OkxXU3RyaW5nQ0F0dHJpYnV0ZQIYVUdTOjpEcmFmdGluZzo6UGFydFJvb3QCC1VHUzo6QU5OT1Rg"+
        "DVVHUzo6TURMX0JORAITVUdTOjpQTUlfR0xPQkFMU0VUAxZVR1M6OlByb2RJbnQ6OlByb2RJbnQOCFVHUzo6U08TDFVHUzo6UkVGU0VUBAlVR1M6Ok9QUhEJVUdTOjpD"+
        "U08DEFVHUzo6Q2FtOjpTdWJvcAISVUdTOjpDYW06OkNscmdlb20CCVVHUzo6TElCBh9VR1M6OkJhc2VUeXBlczo6RXh0ZW5kZWRPYmplY3QCJFVHUzo6R2F0ZXdheTo6"+
        "VGFnZ2VkT2JqZWN0Um9vdEdyb3VwAyBVR1M6OkdhdGV3YXk6OlRhZ2dlZE9iamVjdEdyb3VwBQ9VR1M6Ok9NOjpCYXNpYwsSVUdTOjpDYW06Ok5jbURhdGECE1VHUzo6"+
        "Q2FtOjpNb3ZlRGF0YQIZVUdTOjpBdHRyOjpJbnRUQXR0cmlidXRlAhZVR1M6OkF0dHI6OlRBdHRyaWJ1dGUCFVVHUzo6QXR0cjo6QXR0cmlidXRlBR5VR1M6OkF0dHI6"+
        "OkxXU3RyaW5nVEF0dHJpYnV0ZQIcVUdTOjpBdHRyOjpTdHJpbmdUQXR0cmlidXRlAhpVR1M6OkFubm90OjpCYXNlR2xvYmFsU2V0Ag9VR1M6OkdMT0JBTFNFVAMBFFVH"+
        "Uzo6T006OlJvb3RPYmplY3Q4gJ2wS6X+kRv2eQINVUdTOjpSTV9wYXJ0ZYCgj8D35CVacMgBGFVHUzo6T006OlNhdmVBdWRpdFRyYWlsgMmAoWCUnBhqqJ5BAR1VR1M6"+
        "Ok9NOjpTYXZlQXVkaXRUcmFpbEVudHJ5gMiAoedzX7Gm31D1AxRVR1M6OlNrZXRjaDo6Q29sb3Jzg+iAnW+RUt/FPyjXAh5VR1M6OlJNX2NyZWF0aW9uX2Rpc3BsYXlf"+
        "ZGF0YYj8gKEILpSapEjVqwQLVUdTOjpQT0lOVIOEgKIOfpwXSrnUtQUXVUdTOjpFU19wYXJ0X2F0dHJpYnV0ZYK9gKO55l9a2M7vGAYUVUdTOjpMQVlFUl9jYXRlZ29y"+
        "eYPogKTnqwS0BV3MAgcSVUdTOjpVR0ZPTlRfdGFibGWD6ICkRdNPHUXx28QIEVVHUzo6Q09MT1JfdGFibGWD6ICkaHlT8wVdzAIJDVVHUzo6Q1NZU1RFTWWAoobn4rnW"+
        "yLHIChhVR1M6OkNhbTo6Q3V0dGVyRGlzcGxheYPogKMraxECBV3MAgscVUdTOjpTS0VMRVRPTl9ncmlkX21vZGVsaW5niDSApW1QpFAFXcwCDB9VR1M6OkRXR19tZW1i"+
        "ZXJfdmlld19wYXJhbWV0ZXKH0ICnxrxfGAVdzAINDFVHUzo6TUFUUklYZoCkolZe21bclkwOFVVHUzo6RGlzcGxheTo6Q2FtZXJhg+iApFSf7MK9MyHxDw9VR1M6OlZJ"+
        "RVdfYmFzZYPogKMgL5Rsv3LVxRATVUdTOjpMQVlPVVRfY2FubmVkoBOIgI5fjO8kBV3MAhEYVUdTOjpBc3N5OjpSZWZlcmVuY2VTZXSD6ICoE+bs/c3UHzoSDVVHUzo6"+
        "UE1PUF9wbYH0gKl0V8smBV3MAhMPVUdTOjpQQVRIX3VkZW2gG1iArGB6YPcBeUjeFAxVR1M6Ok5DR0VPTYPogK28cl11Feno8hULVUdTOjpOQ01DVIPogK1byPYEUKiI"+
        "4RYWVUdTOjpNQUNISU5JTkdfZ2xvYmFsh9CApJ/MvFxmuy8TFxBVR1M6Ok5DR1JQX251bGyLuICtf1IAowVdzAISElVHUzo6UE1PUF9wbV9kYXRhoBOIgK5TwNlPBV3M"+
        "AhgUVUdTOjpQQVRIX3VkX2VudGl0eYJYgLCoEkjAPvjN3xkOVUdTOjpDYW06Ok5jbYPogLHVEkoJisaFHhobVUdTOjpDYW06OkNscmdlb21BdXRvUGxhbmWD6ICyQ0CZ"+
        "Pgd3Pu4bDFVHUzo6TkNUQVNLg+iArbo9ewRx/HX0HAtVR1M6OlNFVFVQg+iAq6VSdiHo7xRfHQxVR1M6Ok5DTVRIRIPogK1LjPQoBV3MAhcQVUdTOjpOQ0dSUF9jbGlw"+
        "h9CArT0oPDYBrgLYHhFVR1M6OkNVVE1USERfbGligMiAs4XrlxYFXcwCHg1VR1M6OkNVVE1USERlgKzshz7egKVVMh8MVUdTOjpDQU1NQVRlgKzYTqGaPyrWhiAKVUdT"+
        "OjpESVJSgMiAog6oA/R35CpYIQtVR1M6OlhGT1JNgMiAogxekIZVsW7HIhJVR1M6OkRJU1BMQVlfcm9vdIPogLSPVwGyy6Nw6SMWVUdTOjpQYXJ0OjpVbml0OjpSb290"+
        "gfSAtMvFy1njyl+7JCtVR1M6OkF0dHI6OkRBdHRyaWJ1dGVEZXNjcmlwdGlvbkRlcG9zaXRvcnmgJxCAtEM0CYzr6WxNBhVVR1M6OkxBWUVSX3BhcmFtZXRlcofQgKck"+
        "+5Z1GEg3MiUUVUdTOjpBQ09NX3BhcmFtZXRlcoPogKfHOL7rb6aotiYkVUdTOjpEaXNwbGF5OjpQYXJ0VmlzdWFsaXphdGlvbkRhdGFlgLTnwogep6VrpicWVUdTOjpU"+
        "T0xDT01fcGFyYW1ldGVyg+iAp4ffLb8vxieJKBZVR1M6OlNvbGlkOjpQYXJhbWV0ZXJlgKd91KfM6wPQ2CkRVUdTOjpBbm5vdDo6Um9vdIu4gLRV4+AMtEWY5gccVUdT"+
        "OjpVR0ZPTlRfdGFibGVfcGFyYW1ldGVyi7iAp0aaZLKDI83jKh9VR1M6OkFubm90OjpEaW1lbnNpb25QYXJhbWV0ZXKgF3CAp/ERsLTjZ43lKw9VR1M6OlBNSTo6Um9v"+
        "dIPogLRIdciwWxz1dCwTVUdTOjpEUkFXSU5HU19yb290g+iAtBqIkND56RqCLRhVR1M6OlByb2RJbnQ6OlJvb3RHcm91cGWAtSvELj0FXcwCLiFVR1M6OkRyYXdpbmc6"+
        "OlNoZWV0TnVtYmVyTWFuYWdlcoPogJ2n4c8Gr98zrS8nVUdTOjpEcmF3aW5nOjpTaW5nbGVMaW5lUmVwcmVzZW50YXRpb25lgKG4qVEzfaOMEzAgVUdTOjpEcmF3aW5n"+
        "OjpTaGlwRHJhd2luZ09iamVjdGWAoacpvSHq32UIMSRVR1M6OkRyYXdpbmc6OkJvcmRlckFuZFpvbmVTZXR0aW5nc2WAoXqlvGaSk5/8MipVR1M6OkRyYXdpbmc6OlNl"+
        "Y29uZGFyeUNvbXBvbmVudHNTZXR0aW5nc2WAofHlVEt882GpMx1VR1M6Ok9NOjpTYWZlU3RyaW5nT2JqZWN0TWFwg+iAtxJbnXEV6ejyNBtVR1M6OlBNSTo6RmlsdGVy"+
        "Q29sbGVjdGlvboPogLqjVSQABV3MAjUcVUdTOjpQTUk6OlJlbmRlclByZWZlcmVuY2Vzg+iAoTtD4wixlVEaNh5VR1M6OlBNSTo6QW5ub3RhdGlvblBsYW5lRGF0YYPo"+
        "gJ1e+fw8jV1/MjchVUdTOjpQTUk6OlByb2R1Y3RHcmlkUHJlZmVyZW5jZXOD6IChM14oHbx2HkE4H1VHUzo6QW5ub3Q6OkNhbGxvdXRQcmVmZXJlbmNlc4PogJ1oZRE6"+
        "8r8QKzkZVUdTOjpBbm5vdDo6QnJlYWtTZXR0aW5noC7ggKFTNjWNa7rogjooVUdTOjpBbm5vdDo6Rm9yZXNob3J0ZW5pbmdTeW1ib2xTZXR0aW5noC7ggKEYbBYFZnUh"+
        "ZTshVUdTOjpBbm5vdDo6RGltZW5zaW9uUHJlZmVyZW5jZXOD6ICdRtvdlh2i2qw8GVVHUzo6QW5ub3Q6OkJhbGxvb25QcmVmc4PogKHcs0iFKSLFkj0dVUdTOjpBbm5v"+
        "dDo6RGF0dW1UYXJnZXRQcmVmc4PogKGcPhkKdOJfdT4lVUdTOjpBbm5vdDo6TGVhZGluZ1RyYWlsaW5nWmVyb1ByZWZzg+iAoeTBlAsSl/QqPxtVR1M6OkFubm90OjpK"+
        "b2dQcmVmZXJlbmNlc4PogJ3b33dOX+e6gEAXVUdTOjpPTV9pbnRfb2JqZWN0X21hcISwgLx5NZgxFeno8kAXVUdTOjpPTV9pbnRfc3RyaW5nX21hcIg0gLwZwKcPoEQb"+
        "w0EbVUdTOjpPTTo6SW50SW50VG9PYmplY3RNYXBlgJ2/gj1lA4VlGEImVUdTOjpBbm5vdDo6Q2FsbG91dFByZWZlcmVuY2VzRWxlbWVudIPogJ12HYlaC9TftQsdVUdT"+
        "OjpTS0VMRVRPTl93aW5kb3dfYm9yZGVyc4+ggKYHSJALBV3MAgsSVUdTOjpTS0VMRVRPTl93Y3OLuICmyOOUEgVdzAJDH1VHUzo6UGFydDo6VW5pdDo6TWVhc3VyZXNU"+
        "YWJsZYPogJ3iByV3Feno8iIbVUdTOjpESVNQTEFZX2ZhY2VfYW5hbHlzaXOPoIChI3+5QMfvV7AiGlVHUzo6RElTUExBWV92aWV3X2V4cHN0YXSgMsiAoQ5brCBQ1kOI"+
        "IhhVR1M6OkRJU1BMQVlfYmFja2dyb3VuZKA2sIChXLPS7S8uglMiGlVHUzo6RElTUExBWV9yYW5kb21fY29sb3KgOpiAoUu+rjWLIzN7RCNVR1M6OkRpc3BsYXk6OkRp"+
        "c3BsYXlCb2R5Q29udGFpbmVyg+iAoQRv2gMDhWUYRSlVR1M6OkRpc3BsYXk6OkZhY2V0aW5nT3B0aW9uc1NoYWRlZFZpZXdzh9CAva4Bz8oFXcwCIjJVR1M6OkRJU1BM"+
        "QVlfSXJheVBsdXNSYXlUcmFjZWRTdHVkaW9SZW5kZXJTZXR0aW5noEJogKFdy4xzDPfXsAEZVUdTOjpPTTo6T3B0UG9pbnRlclZhbHVlgVKAviug2XsDhWUYRSlVR1M6"+
        "OkRpc3BsYXk6OkZhY2V0aW5nT3B0aW9uc0FkdlZpc1ZpZXdzi7iAvW9xF38FXcwCARZVR1M6Ok9NOjpPcHRCb29sVmFsdWWBSYC+CWIeYFDWQ4hEHVVHUzo6RGlzcGxh"+
        "eTo6RGlzcGxheUJvZHlTZXSAyIC/hoyAaQVdzAICGVVHUzo6Uk1fbGlua19yZWNvcmRfYXJlYYSwgMCjvvSsFeno8kYVVUdTOjpDYW06OkVuZ1JldERhdGGD6IDBn868"+
        "UAVdzAIBFFVHUzo6T006Ok9sZEhhc2hTZXSAqoC7KTEM69P8IY5HGVVHUzo6UEFSQU1fZG91YmxlX2xlbmd0aKBKOIDDBK5bSYuss85HD1VHUzo6UEFSQU1fZWlkoCr4"+
        "gMNTeE9/KAvnkEcPVUdTOjpQQVJBTV9pbnSgE4iAw6+Q9asBrgLYRxJVR1M6OlBBUkFNX2RvdWJsZaAbWIDDYqkEYouss84CIFVHUzo6Uk1fb25lX2NvbXBsZXhfcmVj"+
        "b3JkX2FyZWGF3IDAjjlD6KVXBUdIC1VHUzo6Q0FNU0+DrYDEg8sMXCVpxURIDFVHUzo6TkFNUkVDDIDEV0kVU2C1RL9HFVVHUzo6UEFSQU1fcmVmZXJlbmNloC7ggMOL"+
        "ExMCpVcFR0kXVUdTOjpDUEFSQU1fZmVlZF92YWx1ZYPogKELfktk2JpcEkoTVUdTOjpDYW06OlRyYXZEYXRhg+iAwdoGTvAFXcwCRxNVR1M6OlBBUkFNX3RhZ192bGGg"+
        "RlCAw+so1/RVyt5jAhxVR1M6OlJNX2NvbXBsZXhfcmVjb3JkX2FyZWGGQIDAaJfIqEXx28RLE1VHUzo6Q2FtOjpUaWx0RGF0YYPogLGqBh2HBV3MAgIdVUdTOjpSTV9v"+
        "bmVfbGlua19yZWNvcmRfYXJlYYRMgMB1QNDWA4VlGEwZVUdTOjpDYW06OkRlbGVnYXRlT2JqZWN0g+iAq92nnQUDhWUYARdVR1M6Ok9NOjpPcHRTaG9ydFZhbHVlgUqA"+
        "vgG8U69wuCTyHxVVR1M6OkNBTU1BVF9wYXJ0X2xpYoDIgLN16nGABV3MAk0QVUdTOjpEUklMTF9tdGhkg+ghcVIfCgVdzAJOD1VHUzo6TUlMTF9tdGhkg+ghNLaiOgVd"+
        "zAJHE1VHUzo6UEFSQU1faW50X3ZsYaBCaIDDI+/ZW8LjnJ9HElVHUzo6UEFSQU1fc3RyaW5noCcQgMMG1kobyd7PH0cVVUdTOjpQQVJBTV8yZF9sZW5ndGigTiCAw1/W"+
        "V9DlYpjvAhhVR1M6OlJNX2ludF9yZWNvcmRfYXJlYYOEgMBKhoOQwuOcnwIbVUdTOjpSTV9zdHJpbmdfcmVjb3JkX2FyZWGFFIDATyq4oaBEG8NJFlVHUzo6Q1BBUkFN"+
        "X2Rpc3BfcGF0aIu4gKGWJP1Er5sWUEkWVUdTOjpDUEFSQU1fZGlzcF90b29sj6CAoeyd96f9P5tMSRlVR1M6OkNQQVJBTV9kaXNwX3BhdHRlcm6H0IChXcKGIGC/L4NO"+
        "EVVHUzo6TUlMTF9vcmllbnSPoIDF29v/iAVdzAJOD1VHUzo6TUlMTF9nZW9th9CAxhEbsnwFXcwCCRlVR1M6OkNTWVNURU1feGZvcm1fcGFybXOBLIDHRZsFOCgL55BP"+
        "KFVHUzo6TW9kbDo6TlhQYXJhc29saWRWZXJzaW9uaW5nU2VydmljZWWAyXF9G84voGbmUBtVR1M6OlN5c3RlbTo6TmF0aXZlVmVyc2lvboDIgKFZNfB7c3j97wIbVUdT"+
        "OjpSTV9kb3VibGVfcmVjb3JkX2FyZWGD6IDA9hkXP2QVorpHE1VHUzo6UEFSQU1fbG9naWNhbKAjKIDDPCC4YVDWQ4gYD1VHUzo6UEFUSF9oZWFkgL6AndYVsBmXpg9+"+
        "Ew5VR1M6OlBBVEhfdWRlg+iAyvBpoITbcnrMExBVR1M6OlBBVEhfdWRlcHOgE4iAza0RY/bJyqTvExBVR1M6OlBBVEhfdWRlcGmLuIDNAXeaHQGuAtgTEFVHUzo6UEFU"+
        "SF91ZGVwbaAfQIChakezyO7GkBNHFFVHUzo6UEFSQU1fM2RfdmFsdWWgNrCAw8QOQwHC7oJXRyBVR1M6OlBBUkFNX2NvbXBvc2l0ZV92bGFfbGVuZ3RooGWQgMNoC4pQ"+
        "g6XrjlEbVUdTOjpBdHRyOjpMV0ludFRBdHRyaWJ1dGWgJxCAzqmn9JQFXcwCUh5VR1M6OkF0dHI6OkxXU3RyaW5nQ0F0dHJpYnV0ZaAnEIDRNs3rA8nKpO8PEVVHUzo6"+
        "VklFV19jYW5uZWSgZZCA04+nOScFXcwCDxVVR1M6OlZJRVdfcGFyYW1ldHJpY6AbWIChyRN8LDyUGGgBGVVHUzo6T006Ok9wdERvdWJsZVZhbHVlc4FcgL7YY/umZBWi"+
        "ug8fVUdTOjpWSUVXX3BlcnNwZWN0aXZlX3JlbGF0aXZloOKQgNYGbBVr5WKY7xAZVUdTOjpMQVlPVVRfbGF5b3V0X2NhY2hli7iAnjnjcg9D51/SEBdVR1M6OkxBWU9V"+
        "VF92aWV3X2NhY2hlj6CAnoQyWiVaUU2MEBhVR1M6OkxBWU9VVF9tZW1iZXJfdmlld4fQgKF5pt0whDi8FRARVUdTOjpMQVlPVVRfYmFzZYPogKSSdCWvMeyh1FMYVUdT"+
        "OjpEcmFmdGluZzo6UGFydFJvb3SD6ICniP0miQVdzAICHFVHUzo6Uk1fb25lX2ludF9yZWNvcmRfYXJlYYMggMDUuFVrAa4C2FQcVUdTOjpBTk5PVF9yZXRhaW5fcGFy"+
        "YW1ldGVyoEo4gKeaw/1/BV3MAlUXVUdTOjpNRExfQk5EX3BhcmFtZXRlcoPogKelbidPBV3MAlYTVUdTOjpQTUlfR0xPQkFMU0VUg+iA11fwGrEFXcwCVxtVR1M6OlBy"+
        "b2RJbnQ6OkludGVyZmFjZVNldIfQgNjW+XhkiyMzewwbVUdTOjpEV0dfY29udHJvbF9wYXJhbWV0ZXKPoICnmm5KiwVdzAILG1VHUzo6U0tFTEVUT05fZ3JpZF9kcmF3"+
        "aW5niJiApTW+PO4FXcwCCxxVR1M6OlNLRUxFVE9OX2dyaWRfc2tldGNoZXKI/IClVJJjHgVdzAILGFVHUzo6U0tFTEVUT05fZ3JpZF9zaGVkiWCApSyYT5oFXcwCCyZV"+
        "R1M6OlNLRUxFVE9OX2dyaWRfZHJhd2luZ19zaGVldHpvbmVzicSApTQuipIFXcwCCx5VR1M6OlNLRUxFVE9OX0RpYWdyYW1taW5nR3JpZKAu4ICl+L5EjgVdzAJIDFVH"+
        "Uzo6Q0xSREVGV4DEx03lM2PJR+kHElVHUzo6VUdGT05UX2VudHJ5h9CAodFfNHud6O76ARZVR1M6Ok9NOjpUYWdnZWRPYmplY3QGgJ4F5jb2KAvnkAEYVUdTOjpPTTo6"+
        "U3RvcmFibGVPYmplY3QEgJ9NQaxYBV3MAgEYVUdTOjpPTTo6TWV0aG9kaWNPYmplY3SA/wCTw9RiBV3MAgEZVUdTOjpPTTo6VmVyc2lvbmVkT2JqZWN0gMSAnT1RsAxW"+
        "UXo4ARNVR1M6Ok9NOjpTdWJPYmplY3SA/YCfHtKJhQVdzAJYCFVHUzo6U0+AyICj/FGbnsvi5owCG1VHUzo6Uk1fZGlzcGxheWFibGVfZW50aXR5gSyApMxSEMtfMtim"+
        "Ag9VR1M6OlJNX2VudGl0eYDIgKAwX3OJA5umggsTVUdTOjpTS0VMRVRPTl9ncmlkh9CApqpsbxpt4jkeCxNVR1M6OlNLRUxFVE9OX2Jhc2WD6ICj1YhiwAVdzAIFF1VH"+
        "Uzo6RVNfYmFzZV9wYXJhbWV0ZXKB9YCktdZ+RQVdzAJZG1VHUzo6RVNfYmFzZV9yZWZlcmVuY2Vfc2V0gMmAomacmmEQGu/cEgpVR1M6OlBNT1BlgKqhJrjiFeno8loJ"+
        "VUdTOjpPUFKH0ICr0A+ZRcOUcKxHC1VHUzo6UEFSQU2D6ICsFqwyRnduqNhbCVVHUzo6Q1NPg+iApIsGcdHJyqTvFwtVR1M6Ok5DR1JQg+iAqz11niuYeGKbEg9VR1M6"+
        "OlBNT1BfZGF0YYPogK8EtMETFeno8loOVUdTOjpPUFJfZGF0YYu4gKs4ENhfiCbpqBgRVUdTOjpQQVRIX2VudGl0eQuAoyFkkExqCQK9XBBVR1M6OkNhbTo6U3Vib3CD"+
        "6ICrVQh3iAOFZRhdElVHUzo6Q2FtOjpDbHJnZW9tg+iApDo06X4FXcwCXglVR1M6OkxJQmWApNZ8CfJLybNqXx9VR1M6OkJhc2VUeXBlczo6RXh0ZW5kZWRPYmplY3Rl"+
        "gKQHrrE8BV3MAmAkVUdTOjpHYXRld2F5OjpUYWdnZWRPYmplY3RSb290R3JvdXBlgLaf5kSQBV3MAmEgVUdTOjpHYXRld2F5OjpUYWdnZWRPYmplY3RHcm91cGWAtKQ4"+
        "0jizjE46QBpVR1M6Ok9NX3N0cmluZ19vYmplY3RfbWFwhRSAuCVcQ4IV6ejyQB1VR1M6Ok9NX2luZGV4X2Zvcl9zdHJpbmdfbWFwhwiAuVa/1+nKiu8OQBZVR1M6Ok9N"+
        "X2luZGV4X2Zvcl9tYXBlgJ2IsnEqiyMze2IQVUdTOjpPTTo6VGFnU2V0gSyAuxk3M+5OJ4/LAQ1VR1M6Ok9NOjpTZXSAoICdb3QrcAGuAthAGlVHUzo6T01faW5kZXhf"+
        "Zm9yX2ludF9tYXCCvIC5aCrQPFfVYJJFHlVHUzo6RGlzcGxheTo6RmFjZXRpbmdPcHRpb25zg+iAoQVXO04UZi2zARVVR1M6Ok9NOjpPcHRBdHRWYWx1ZYEhgKGhKUW5"+
        "/hr0V2IRVUdTOjpPTTo6SGFzaFNldIGQgLsNytaCqbbYsAIUVUdTOjpSTV9yZWNvcmRfYXJlYYGQgKEI3XAWKS1ZlmMSVUdTOjpDYW06Ok5jbURhdGGD6IDCc+56nwVd"+
        "zAJkE1VHUzo6Q2FtOjpNb3ZlRGF0YWWAq4LuRNcFXcwCRxBVR1M6OlBBUkFNX2l0ZW2H0ICegLLV2Lrdx2ICF1VHUzo6Uk1fY29tcGxleF9yZWNvcmSFeIChWM4UPQVd"+
        "zAIUE1VHUzo6TkNHRU9NX29yaWVudIfQF9jEbUEFXcwCFBJVR1M6Ok5DR0VPTV9mZWF0cou4F74ENl8FXcwCCRNVR1M6OkNTWVNURU1fcGFybXOAyIDIlfiYawVdzAJY"+
        "DlVHUzo6U09fcGFybXNlgKGp9TWxGkaEBVAlVUdTOjpTeXN0ZW06Ok5hdGl2ZVZlcnNpb25pbmdTZXJ2aWNlZYChCzV1EIXIl4QTE1VHUzo6UEFUSF9iYXNlX3VkZaAq"+
        "+IDLTKiqwgVdzAITEVVHUzo6UEFUSF9tYXJrZXKgJxCAzOG55isBrgLYGBBVR1M6OlBBVEhfZXZlbnSAyICelrU46AOFZRgTD1VHUzo6UEFUSF91ZGVwh9CAoR9I0ixQ"+
        "1kOIZRlVR1M6OkF0dHI6OkludFRBdHRyaWJ1dGWgJxCAz2nmGHcBrgLYZhZVR1M6OkF0dHI6OlRBdHRyaWJ1dGWgJxCA0K0A9HPJyqTvZxVVR1M6OkF0dHI6OkF0dHJp"+
        "YnV0ZaAnEIChcJIJUCktWZZoHlVHUzo6QXR0cjo6TFdTdHJpbmdUQXR0cmlidXRloCcQgNJmO9J6BV3MAmkcVUdTOjpBdHRyOjpTdHJpbmdUQXR0cmlidXRloCcQgM8/"+
        "gCMMycqk7w8TVUdTOjpWSUVXX21vZGVsaW5noB9AgNTFdlgd1DGcCg8aVUdTOjpWSUVXX3BhcmFtZXRyaWNfYmFzZaBtYIDVZ9nMzaVXBUcPGlVHUzo6VklFV19yZWZl"+
        "cmVuY2VfY2xhc3OgcUiAoVXXzI0FXcwCDxZVR1M6OlZJRVdfcGVyc3BlY3RpdmWg3qiAoXPyqjJruuiCahpVR1M6OkFubm90OjpCYXNlR2xvYmFsU2V0g+iA2Ps+c7gF"+
        "XcwCaxpVR1M6OkdMT0JBTFNFVF9vYmplY3Rfc2V0g+iApxVyUzDnGwcYCIC9D21fbmV4dEluc3RhbmNlg++AvR1tX3NhdmVkQWR2YW5jZWREaXNwbGF5RmFjZXRzg/GA"+
        "vRRtX3NhdmVEaXNwbGF5RmFjZXRzg+6ApBJmaXJzdF9yZWNvcmRfYXJlYYDPBxBtX2Rpc3BsYXlNYXJrZXKDh4CkFG1fdXNlckF0dHJpYnV0ZUxpc3SA0BESbV9vcHRU"+
        "YXJnZXRNYXRyaXiD7gICAgMCERICAgICBAICAgkJCQYCAgMCAgIFAgcFAgMCAgIGBgIGAwICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgIDIQQGTgICAgICAgIC"+
        "AgJfAgMCBQogRxJRIUwWSBYTBQQGBB4DEgICBQsiCRAMAgICAwIDAgQHBAcDAwMFAgICCAkJCRICAhEDAgICAgICAgICAgICgNkEAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBEjsAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEw/AAAAAAAAAAAAAFZAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAADibQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAFo7AACHOwAA9DwAAB89AABBPQAAaj0AAJo9AAC1PQAA1z0AAPI9AAAUPgAALz4AAFE+AABs"+
        "PgAAjj4AAKk+AADLPgAA5j4AABY/AAAxPwAAnD8AAOs/AAAcQAAARksAALNfAADcXwAATmAAAIpgAACaYAAA2WAAAPNgAAABYQAAMmEAAEBhAABOYQAAXGEAAI1hAACb"+
        "YQAAqWEAABhiAADFYgAANmMAAKdjAAAXZAAAiWQAAPlkAACmZQAAX2YAAB5nAADZZwAAlGgAAE5pAAAKagAAxGoAAINrAADGawAAG2wAAHBsAADhbAAAp20AAC1vAAAC"+
        "cAAAhnAAAIpxAAD/cQAAdHIAAJVyAADvcgAASXMAAKVzAAABdAAAUnwAAHd8AACRfAAAtnwAANB8AADqfAAABH0AAG59AADWfQAAPX4AAKZ+AAC+fgAAYH8AAGyAAADO"+
        "gAAAPoEAAJ+BAAC9gQAA24EAAPmBAAAXggAANoIAAGGCAACVggAAyIIAAAGDAAA1gwAAsoMAANqDAAAChAAAGoQAADKEAABKhAAAZ4QAAISEAACDhgAAk4YAAJ2GAADr"+
        "hgAASYcAAFeHAABWiAAAiogAAFmMAABvnQAAuKIAABKjAAD7pAAAGaUAACmlAABUpQAAV6UAAF2lAABlpQAAc6UAAIKlAACRpQAAv6UAAO2lAAAbpgAASaYAAHemAACl"+
        "pgAA06YAAAGnAAAvpwAAXacAAIunAAC5pwAA56cAABWoAABEqAAAcqgAAKCoAADOqAAABakAADSpAABkqQAAlKkAAMOpAADxqQAAH6oAAE2qAAB+qgAArqoAAN6qAAAR"+
        "qwAAQasAAHGrAAC9qwAA+asAADOsAAA0rAAANawAADasAAA3rAAAOKwAAE2sAABfrAAAdKwAAIGsAACWrAAApawAALmsAADOrAAA46wAAPCsAAAFrQAAHK0AACqtAAA2"+
        "rQAARa0AAFmtAABprQAAf60AAIutAACarQAAsK0AAMqtAADlrQAA860AAAeuAAAUrgAAIK4AACyuAAA5rgAAR64AAFSuAABprgAAgK4AAJWuAACirgAAsK4AAMSuAADR"+
        "rgAA4a4AAPauAAADrwAAEK8AACWvAAAxrwAAQK8AAFavAABwrwAAha8AAJevAACsrwAAw68AANmvAADnrwAA+68AAAiwAAAUsAAAILAAADSwAABBsAAAT7AAAFywAABx"+
        "sAAAg7AAAJiwAAClsAAAurAAAMmwAADdsAAA77AAAASxAAAZsQAAJrEAADuxAABSsQAAYLEAAHCxAACEsQAAk7EAAKKxAACjsQAAp7EAABCyAAB5sgAA1LIAAECzAACb"+
        "swAAELQAAGq0AADEtAAAH7UAABS2AAAYtwAADbgAAJm4AAAbuQAAnLkAABe6AACSugAA5roAADq7AACOuwAA4rsAADa8AACKvAAAdL0AAAO+AACWvgAAKb8AALi/AABW"+
        "wAAA8cAAAEXBAADUwQAAf8IAAATDAACiwwAAHcQAAI3IAAAIyQAAiMkAABvKAAAkygAAK8oAADXKAABDygAAUcoAAFvKAABpygAAc8oAAHzKAACDygAAkcoAAJvKAACp"+
        "ygAAt8oAAMXKAADPygAA2MoAAOLKAADwygAA/soAAAzLAAAaywAAKMsAADLLAAA8ywAAQ8sAAE3LAABbywAAY8sAAG3LAAB0ywAAessAAIDLAACKywAAlMsAAJ7LAACo"+
        "ywAAsssAAMDLAADHywAA0csAANfLAADgywAA6csAAO/LAAD4ywAAAcwAAAfMAAANzAAAFMwAAB3MAAAmzAAAMMwAADnMAABCzAAAS8wAAFXMAABezAAAaswAAHDMAAB6"+
        "zAAAg8wAAIrMAACTzAAAoMwAAKnMAACxzAAAvcwAAMrMAADXzAAA38wAAOfMAADuzAAA9cwAAPzMAAADzQAACs0AABDNAAAWzQAAHs0AACbNAAAuzQAANs0AAD7NAABE"+
        "zQAAS80AAFHNAABYzQAAX80AAGbNAABtzQAAdc0AAHzNAACDzQAAi80AAJLNAACZzQAAoM0AAKjNAACvzQAAts0AAL7NAADFzQAAy80AANLNAADazQAA4c0AAOjNAADv"+
        "zQAA9s0AAP3NAAAFzgAADc4AABTOAAAczgAAI84AACrOAAAxzgAANs4AADvOAABBzgAARs4AAEvOAABQzgAAVc4AAGDOAABmzgAAbM4AAHHOAAB3zgAAfc4AAIPOAACK"+
        "zgAAkM4AAJbOAACczgAAo84AAKnOAACvzgAAtc4AALvOAADAzgAAxs4AAMzOAADSzgAA2c4AAN/OAADlzgAA684AAPHOAAD2zgAA/c4AAAPPAAAKzwAAEM8AABfPAAAd"+
        "zwAAI88AACnPAAAvzwAANc8AADzPAABCzwAASM8AAE7PAABUzwAAW88AAGLPAABwzwAAds8AAH3PAACEzwAAks8AAJjPAACezwAAp88AAK7PAAC1zwAAw88AAMrPAADQ"+
        "zwAA2s8AAOTPAADtzwAA9s8AAAPQAAAN0AAAF9AAACHQAAAo0AAALdAAADbQAAA/0AAASdAAAFbQAABk0AAAcdAAAH7QAACH0AAAmdAAAKbQAACz0AAAxNAAANHQAADk"+
        "0AAA/NAAAAPRAAAP0QAAHNEAAC7RAABE0QAAWtEAAGfRAAB90QAAk9EAAKDRAAC20QAAzNEAAN/RAADz0QAAUdIAAK3SAAAJ0wAAZdMAAGzTAAB20wAAiNMAAN3TAAAx"+
        "1AAAhdQAANvUAAAx1QAAUNUAAFHWAACF1wAAuNgAAPHZAAAl2wAALNsAADPbAAA62wAAQdsAAEjbAABP2wAAVtsAAF3bAABk2wAAcdsAAIPbAACV2wAAp9sAAL7bAADQ"+
        "2wAA4dsAAPPbAAAF3AAAF9wAACrcAAA+3AAAUdwAAGPcAAB13AAAh9wAAJXcAACk3AAAt9wAAMncAADY3AAA49wAAPfcAAAH3QAAGd0AACvdAAA73QAAQ90AAEvdAABd"+
        "3QAAcN0AAIndAACb3QAArt0AAMLdAADW3QAA6t0AAP7dAAAS3gAAJt4AADPeAABH3gAACeEAALHjAAAt5QAANOUAADrlAAA/5QAATeUAAFvlAABp5QAAd+UAAIXlAACT"+
        "5QAAn+UAALvlAADK5QAA4OUAAOTlAADB5gAA4+YAACnnAAAz5wAASucAAI3nAACw5wAAvOcAAOznAAAq6AAAaOgAAK7oAADs6AAARQEAAAEAAAADAAAABAAAABoAAADA"+
        "AAAAPwAAAEAAAAAhAAAAIgAAACYAAAAnAAAAKwAAACwAAAAwAAAAMQAAADUAAAA2AAAAOgAAADsAAAAcAAAAVAAAAEoAAAANAAAASAAAAEEAAACTAAAAkQAAAFMAAABL"+
        "AAAACQAAABgAAAA9AAAAKQAAAC4AAAAzAAAAOAAAAB8AAAAkAAAAGQAAAD4AAAAgAAAAJQAAACoAAAAvAAAANAAAADkAAAAXAAAAPAAAAB4AAAAjAAAAKAAAAC0AAAAy"+
        "AAAANwAAAEIAAABDAAAARAAAAEUAAABGAAAAVQAAAJcAAACDAAAAzgAAAGQAAABmAAAAaQAAAGEAAABjAAAAZQAAAGcAAACWAAAAgQAAAMIAAADMAAAATAEAAFcBAABk"+
        "AQAAmQAAAKMAAACpAAAArQAAAJUAAABgAAAAbgAAAF4AAABiAAAAXwAAAIQAAACGAAAAiAAAAIoAAACMAAAAhQAAAIcAAACJAAAAiwAAAI0AAACQAAAAtgAAALwAAADB"+
        "AAAAVgEAAGMBAACSAAAAlAAAAAgAAAAGAAAAWgAAABsAAAAFAAAA0gAAAEkAAABKAQAAEAAAABEAAAASAAAAWwAAAAoAAABLAQAADAAAAA4AAABdAAAAXAAAANQAAAAT"+
        "AAAAFAAAABUAAADVAAAA/wAAAAEBAAAVAQAADwEAAAcBAAASAQAADAEAADcBAAA5AQAARwEAAEIBAABFAQAA8gAAAPQAAAD5AAAA/AAAABgBAAAaAQAAMgEAACwBAAAk"+
        "AQAANAEAAC8BAAAnAQAA2gAAANwAAADvAAAA6QAAAOAAAADsAAAA5gAAANYAAADXAAAA2AAAANkAAAAXAQAA8QAAADYBAAD+AAAACwEAAA0BAAARAQAAEwEAAAYBAAAK"+
        "AQAACAEAAAkBAAAOAQAAEAEAABQBAAAWAQAAAAEAAAQBAAACAQAABQEAAAMBAABEAQAAQQEAAEMBAABGAQAASAEAAEkBAAA4AQAAQAEAAD4BAAA8AQAAOgEAAD8BAAA9"+
        "AQAAOwEAAPsAAAD9AAAA+AAAAPoAAADzAAAA9wAAAPUAAAD2AAAAJgEAACoBAAAoAQAAKQEAAC4BAAAwAQAAMwEAADUBAAAjAQAAJQEAACsBAAAtAQAAMQEAABkBAAAh"+
        "AQAAHwEAAB0BAAAbAQAAIgEAACABAAAeAQAAHAEAAOUAAADnAAAA6wAAAO0AAADfAAAA4wAAAOEAAADkAAAA4gAAAOgAAADqAAAA7gAAAPAAAADbAAAA3QAAAN4AAABR"+
        "AAAAUgAAAAcAAADTAAAApAAAAJsAAACdAAAAnwAAAKYAAACqAAAArgAAALAAAACyAAAAnAAAAJ4AAACgAAAAogAAALUAAAC4AAAAuwAAAL4AAACzAAAAsQAAAK8AAACr"+
        "AAAApwAAAKUAAABoAAAAeQAAAHcAAAB1AAAAcwAAAHEAAABtAAAAgAAAAG8AAAB7AAAAfQAAAH8AAACaAAAAmAAAAI4AAABsAAAARwAAAKEAAACoAAAArAAAALQAAAC3"+
        "AAAAuQAAAL8AAAC6AAAAvQAAAI8AAABwAAAAcgAAAHQAAAB2AAAAeAAAAHoAAAB+AAAAfAAAAIIAAADDAAAAzQAAAE0BAABYAQAAZQEAAFgAAABZAAAACwAAAA8AAAAW"+
        "AAAAHQAAAFYAAABXAAAATAAAAE0AAABOAAAATwAAAFAAAAADATFEZXNpZ25jZW50ZXIgMjYwNi42MDAxIC0gRXh0ZXJuYWwgVXNlciBGdW5jdGlvbgAVQ29kZXhTYW5k"+
        "Ym94T2ZmbGluZQBBAAMFAQAEAAQFAgDgaygtzf+bR7fbgUkCE+BrKC3N/+i520qBbwMTgXADAAADAwEwQlNUVVZXWltcXWVtdXp7fH5/gEGAQoBGgEeATYBRgFKAVIBV"+
        "gFaAV4BcgGGAYoBngGmAaoBrgGyAbYBugG+AcIBxgHKAc4B0gHWAdgERBoCGAgsBAAAG4H////8A4H////8DAAAG4H/////gf////+B/////BAAABoC/BAkEAwAG4H//"+
        "///gf////+B/////BgAABuB/////4H/////gf////wcAAAbgf////+B/////4H////8KAAAGfQAALgAABnYAAC8AAAaAgeB/////CUcAAQaAq+B/////CUcAAgaAnwAA"+
        "gKIAAAaAhwjgf////4CkAAAGdgAAgMQAAAZ2AACAxQAABn3gf////+B/////gQEAAP9B/wEwAwwNHB0uNDU2ODw9PkFlaGprb3F0dXZ5enuAgICBgImAk4CmgNmA24JZ"+
        "glqCW4KLgo2CjoZFhkaJYYlniWmJxYopoBouAACBYAEBAAgKDIDYgIaAuoC1gL+Av3GAwoCLgMh9PYCeWICFgK1ogM5DWBuAvYDOgKV4B20CAlBsAPAEAgMBAwHARQQA"+
        "gIYCAAEAADCr2W+Px6oHAAEAAgL/VmwA8AQC8ANaAOA8AXWhAQKA/QMBAwHARQQAgIYCAAEAAAAAAQACAkFsAPAEAgMBAwHARQQAgIYCAAEwpYMz4iIwvbChgf0t8Sl4"+
        "MJZ4FektMGEAAQACAj5sAPAEAgMBAwHARQQAgIYCAAEAAAAAAQACAkFsAPAEAgMBAwHARQQAgIYCAAEAsKzQY7EtPZIAAAEAAgJBbADwBAIDAQMBwEUEAICGAgABAAAA"+
        "AAEAAgJBbADwBAIDAQMBwEUEAICGAgABMKwheU+YIWEAAAABAAICQWwA8AQCAwEDAcBFBACAhgIAAQAAAAABAAICQWwA8AQCAwEDAcBFBACAhgIAAQAwrNBjsS09kgAA"+
        "AQACAkFsAPAEAgMBAwHARQQAgIYCAAEAAAAAAQACAkFsAPAEAgMBAwHARQQAgIYCAAEAALCr2W+Px6oHAAEAAgJBbADwBAIDAQMBwEUEAICGAgABAAAAAAEAAgJBbADw"+
        "BAIDAQMBwEUEAICGAgABsKwheU+YIWEAAAABAAICQWwA8AQCAwEDAcBFBACAhgIAAQAAAAABAAICQWwA8AQCAwEDAcBFBACAhgIAATCgeSLT6MJasKB5ItPowlowoHki"+
        "0+jCWgABAAICM2wA8AQCAwEDAcBFBACAhgIAAQAAAAABAAICNGwA8AQCAwEDAcBFBACAhgIAAQAAAAABAAEFH05YX01hdGVyaWFsTWlzc2luZ0Fzc2lnbm1lbnRzAAdG"+
        "QUxTRQALTWF0ZXJpYWxzAB1OWF9NYXRlcmlhbE11bHRpcGxlQXNzaWduZWQAAgP/VlYA8ANhAKcBZmMDFlFNX1NQSVJBTF9MQVlPVVQucHJ0AALwBYCGgIYAgQAGBAYC"+
        "BgOBAAYBBgIGAwwBBAHARQQAgIaBAQQCAAQCAAIC/1YA8ANzYQCnAWZjAwVBTEwAAsARBiABEp/+AAAAAAAAAAIBAQEBAQEBAQ0BBAECAv8AHAEEAQEEgJwEB0FyaWFs"+
        "AAKAnAQLYmxvY2tmb250AAGAnAQSRGVzaWduY2VudGVyIElTTwACgNkBB0JsYWNrAA9EZWVwIE1pZG5pZ2h0AAxEZWVwIFJveWFsAAxEZWVwIFN0ZWVsAAtEZWVwIEJs"+
        "dWUABkJsdWUAD0NoYXJjb2FsIEdyYXkADURlZXAgVmlvbGV0AA9TdHJvbmcgVmlvbGV0ABFTdHJvbmcgTWlkbmlnaHQADlN0cm9uZyBSb3lhbAAKRGVlcCBTa3kADURl"+
        "ZXAgTWFyb29uAAtEZWVwIFBsdW0ADkRlZXAgRnVjaHNpYQALSXJvbiBHcmF5AA1EZWVwIFB1cnBsZQAPU3Ryb25nIFB1cnBsZQAQU3Ryb25nIENyaW1zb24ADkRlZXAg"+
        "Q3JpbXNvbgAOU3Ryb25nIFVtYmVyAA5NZWRpdW0gVW1iZXIAD1N0cm9uZyBJbmRpZ28AD0RlZXAgTGF2ZW5kZXIADERlZXAgQ29yYWwADlN0cm9uZyBTdG9uZQAPU3Ry"+
        "b25nIENhcnJvdAAOU3Ryb25nIEJyb3duAA1NZWRpdW0gUGx1bQAMUGFsZSBVbWJlcgAFUmVkAA1TdHJvbmcgUGluawAQU3Ryb25nIEZ1Y2hzaWEAEE1lZGl1bSBGdWNo"+
        "c2lhAAxTdHJvbmcgUmVkAAlNYWdlbnRhAAtEZWVwIE1vc3MAC0RlZXAgVGVhbAAMRGVlcCBBenVyZQAQRGVlcCBUdXJxdW9pc2UADFBhbGUgUm95YWwAEURlZXAgQ29y"+
        "bmZsb3dlcgAMRGVlcCBVbWJlcgALRGFyayBHcmF5AA1EZWVwIEluZGlnbwARTWVkaXVtIE1pZG5pZ2h0AAxTdHJvbmcgSWNlAA1TdHJvbmcgQmx1ZQAMRGVlcCBTdG9u"+
        "ZQANRGVlcCBDYXJyb3QAD01lZGl1bSBWaW9sZXQAD01lZGl1bSBJbmRpZ28ACFB1cnBsZQAMTWVkaXVtIFRhbgAMRGVlcCBCcm93bgAPU3Ryb25nIE1hcm9vbgANU3Ry"+
        "b25nIFBsdW0ADU1lZGl1bSBHcmF5AA1QYWxlIEluZGlnbwAMUGFsZSBDb3JhbAALRGVlcCBHb2xkABBNZWRpdW0gQ3JpbXNvbgAKRGVlcCBUYW4ADFN0cm9uZyBUYW4A"+
        "DkRlZXAgTWFnZW50YQAKUGFsZSBUYW4AC0RlZXAgUGluawAOUGFsZSBDcmltc29uAA1EZWVwIFNhbG1vbgAKRGVlcCBSZWQAEFN0cm9uZyBNYWdlbnRhABBNZWRpdW0g"+
        "TWFnZW50YQAPU3Ryb25nIEZvcmVzdAANRGVlcCBGb3Jlc3QADVN0cm9uZyBUZWFsAA5TdHJvbmcgQXp1cmUAElN0cm9uZyBUdXJxdW9pc2UADU1lZGl1bSBCbHVlAA1T"+
        "dHJvbmcgTGVhZgAKRGVlcCBTZWEADVN0cm9uZyBNb3NzAA5TdHJvbmcgU3RlZWwADk1lZGl1bSBSb3lhbAASTWVkaXVtIFR1cnF1b2lzZQALRGVlcCBMZWFmAAxEZWVw"+
        "IEtoYWtpAA5HcmFuaXRlIEdyYXkADk1lZGl1bSBTdGVlbAANUGFsZSBWaW9sZXQAD01lZGl1bSBQdXJwbGUADERlZXAgT2xpdmUAB0Jyb3duAA9NZWRpdW0gTWFyb29u"+
        "AAxTbW9rZSBHcmF5ABFNZWRpdW0gTGF2ZW5kZXIADFBhbGUgU3RlZWwADlN0cm9uZyBDb3JhbAAPTWVkaXVtIENhcnJvdAAOU3Ryb25nIFBlYWNoAAtQYWxlIFBsdW0A"+
        "DlBhbGUgRnVjaHNpYQANUGFsZSBQdXJwbGUADURlZXAgT3JhbmdlAAxEZWVwIFBlYWNoAAxNZWRpdW0gUmVkAApQYWxlIFJlZAAPTWVkaXVtIFNhbG1vbgANTWVkaXVt"+
        "IFBpbmsACUVtZXJhbGQAC0RlZXAgUGluZQAORGVlcCBFbWVyYWxkAA1NZWRpdW0gVGVhbAAMUGFsZSBBenVyZQAMQ29ybmZsb3dlcgAMU3Ryb25nIFNlYQAPTWVkaXVt"+
        "IEZvcmVzdAANTWVkaXVtIE1vc3MAC1BhbGUgVGVhbAAOTWVkaXVtIEF6dXJlABNTdHJvbmcgQ29ybmZsb3dlcgANTWVkaXVtIExlYWYADlN0cm9uZyBLaGFraQALUGFs"+
        "ZSBNb3NzAAxNZWRpdW0gU2VhAApEZWVwIEljZQALUGFsZSBCbHVlAA5NZWRpdW0gS2hha2kADlN0cm9uZyBPbGl2ZQAOTWVkaXVtIFN0b25lAA1TaWx2ZXIgR3JheQAR"+
        "U3Ryb25nIExhdmVuZGVyAA9QYWxlIE1pZG5pZ2h0AA1TdHJvbmcgR29sZAAOTWVkaXVtIEJyb3duAA5NZWRpdW0gQ29yYWwADVBhbGUgTWFyb29uAAxQYWxlIFN0b25l"+
        "AAxNZWRpdW0gSWNlAAhPcmFuZ2UAD1N0cm9uZyBPcmFuZ2UADVBhbGUgQ2Fycm90AA9TdHJvbmcgU2FsbW9uAAxQYWxlIFBlYWNoAA5QYWxlIE1hZ2VudGEAC0RlZXAg"+
        "TWludAANUGFsZSBGb3Jlc3QAClBhbGUgU2VhABBTdHJvbmcgRW1lcmFsZAANU3Ryb25nIE1pbnQADFN0cm9uZyBTa3kADVN0cm9uZyBQaW5lAA1NZWRpdW0gUGluZQAN"+
        "RGVlcCBTcHJpbmcAD1N0cm9uZyBTcHJpbmcAC0RlZXAgQ3lhbgARUGFsZSBDb3JuZmxvd2VyAAxEZWVwIEdyZWVuAAtEZWVwIExpbWUAEk1lZGl1bSBQaXN0YWNoaW8A"+
        "C1BhbGUgUGluZQALRGVlcCBBcXVhABNNZWRpdW0gQ29ybmZsb3dlcgALUGFsZSBMZWFmAA1NZWRpdW0gR29sZAALUGFsZSBHb2xkABBQYWxlIFBpc3RhY2hpbwAKQXNo"+
        "IEdyYXkAClBhbGUgSWNlAAxQYWxlIE9saXZlAA5NZWRpdW0gT2xpdmUAD1N0cm9uZyBZZWxsb3cADFBhbGUgQnJvd24ADExpZ2h0IEdyYXkAD1BhbGUgTGF2ZW5kZXIA"+
        "DURlZXAgWWVsbG93AA9NZWRpdW0gT3JhbmdlAA5NZWRpdW0gUGVhY2gADVBhbGUgT3JhbmdlAA1QYWxlIFNhbG1vbgALUGFsZSBQaW5rAAdHcmVlbgAOTWVkaXVtIEdy"+
        "ZWVuAA1NZWRpdW0gTWludAANU3Ryb25nIEFxdWEADE1lZGl1bSBTa3kABkN5YW4ADVN0cm9uZyBMaW1lAA5TdHJvbmcgR3JlZW4AD01lZGl1bSBTcHJpbmcAEFBhbGUg"+
        "VHVycXVvaXNlAA1NZWRpdW0gQXF1YQANU3Ryb25nIEN5YW4AEERlZXAgUGlzdGFjaGlvAAxQYWxlIEtoYWtpAAtQYWxlIE1pbnQAC1BhbGUgQXF1YQAQTWVkaXVtIEVt"+
        "ZXJhbGQADU1lZGl1bSBDeWFuABJTdHJvbmcgUGlzdGFjaGlvAA1QYWxlIFllbGxvdwANUGFsZSBTcHJpbmcADVBvd2RlciBHcmF5AA5QYWxlIEVtZXJhbGQAC1BhbGUg"+
        "Q3lhbgAMRGVlcCBMZW1vbgAGTGltZQANTWVkaXVtIExpbWUAC1BhbGUgTGltZQAMUGFsZSBHcmVlbgAKUGFsZSBTa3kACFllbGxvdwAPTWVkaXVtIFllbGxvdwAOU3Ry"+
        "b25nIExlbW9uAA5NZWRpdW0gTGVtb24ADFBhbGUgTGVtb24AB1doaXRlAAxCYWNrZ3JvdW5kAAIC/1YA8ANzaADAEwrGAYDZgJsBAQEFgNgBgJsBAQEFgNcBgJsBMA9f"+
        "X3aIHJowB/f388IEHAWA1gGAmwEwDr6+t2BT/jAE9PUKArhBBYDVAYCbATAOXl5aKGqCMABwcHWz4UMFgNQBgJsBMA4eHi3ocJcv/5+fbRgxTwWA0wGAmwEBAAWA0gGA"+
        "mzAMPDwmIPv5MA6+vrdgU/4BBYDRAYCbMAr6+xMxNSwBMAj4+RAhtjMFgNABgJtQCZmaAVADMzMFgM8BgJtQCZmaAU/5mZoFgM4BgJtQCZmaAU/pmZoFgM0BgJsBMA0d"+
        "HRGIvoAv+JiYfTnnggWAzAGAmzAHt7fHggoxAQEFgMsBgJtQAzMzATAJWVltWZ+vBYDKAYCbMA5eXlooaoIwDl5eWihqgjAOXl5aKGqCBYDJAYCbMAu7u82hCCMwDX19"+
        "bsCn+zAK2triOUWcBYDIAYCbATAOHh4t6HCXMAU1NTZCsiwFgMcBgJswC5ubnKkYkzAMfHyIENsaMANTU2QrIsMFgMYBgJtQAzMzAQEFgMUBgJsv/Jycg1jldAEwCbm5"+
        "ypGJKgWAxAGAmzALm5ucqRiTMA39/fzwgQcwDb290LCHHAWAwwGAmzAKGhonyXKlMA0dHRGIvoAwCrq6sUFWDAWAwgGAmzAIODggAf4HMAg4OCAB/gcwAhISG4t2wQWA"+
        "wQGAmzAJ+fn20YMVMAvb28jpEn4v+trarIlgZgWAwAGAmy/zk5PGGwHkAQEFgL8BgJswCBgYJLnzrDAMfHyIENsaMAv7+/nhAg4FgL4BgJswBfX18LKFIzALe3trsSkC"+
        "MAt7e2uxKQIFgL0BgJswCXl5aKGqCTAM3NzlSMSVMAkZGQtpwI4FgLwBgJtP6ZmaAU/pmZoFgLsBgJswB5eXlooaoTANvb3QsIccL+oaGl15V9sFgLoBgJsAAQEFgLkB"+
        "gJswCHh4gfHdKDAMHBwq2PGeMA4+PikwevIFgLgBgJswA/Pz7aMGKjAKurqxQVYMMApaWlQJbJAFgLcBgJswBpaWr9pNvzALe3trsSkCMAfX18LKFIwFgLYBgJtQAzMz"+
        "AU/5mZoFgLUBgJsAAQAFgLQBgJswDz8/RZAtCTAK+vsTMTUsMAz8/RZAtCUFgLMBgJsBMAr6+xMxNSwwClpaVAlskAWAsgGAmwFQCZmaUAMzMwWAsQGAmzAPf39x0Cb0"+
        "MAj4+RAhtjMwBBQUHpr1ugWAsAGAmwEwCBgYJLnzrC/zExMCO0OjBYCvAYCbATAJWVltWZ+vAAWArgGAmzAJWVltWZ+vMAj4+RAhtjMwDJycg1jldAWArQGAm1AJmZpQ"+
        "CZmaUAmZmgWArAGAmzAOHh4t6HCXUAmZmjAA0NDS68q/BYCrAYCbATALm5ucqRiTL+0dHUc4o7UFgKoBgJtQCZmaUAmZmk/pmZoFgKkBgJswDNzc5UjElTALe3trsSkC"+
        "L/JSUkfLcKwFgKgBgJswCfn59tGDFTAK+vsTMTUsMA0dHRGIvoAFgKcBgJswC/v7+eECDjAL+/v54QIOMAv7+/nhAg4FgKYBgJswDR0dEYi+gDANnZ2fuJeMMAsbGw55"+
        "P4cFgKUBgJswDHx8iBDbGjAKenqFAVwhMAOzs8FjDD8FgKQBgJswDDw8JiD7+TAIWFhQ+e2XL/ISEeXbkYwFgKMBgJswA9PTvKsWmjAJWVltWZ+vL+6enrwYSaMFgKIB"+
        "gJtP+ZmaUAmZmgEFgKEBgJsv+BgYJLnzrDAJubnKkYkqMApaWlQJbJAFgKABgJswCHh4gfHdKDAMPDwmIPv5MAfX18LKFIwFgJ8BgJswDHx8iBDbGjANHR0RiL6AMADQ"+
        "0NLryr8FgJ4BgJswBTU1NkKyLDAMfHyIENsaAAWAnQGAm0/5mZpQCZmaAAWAnAGAm1ADMzNQCZmaAQWAmwGAmwAwCfn59tGDFTAJ+fn20YMVBYCaAYCbMAV1dWKCrBcw"+
        "Ctra4jlFnDAEFBQemvW6BYCZAYCbMAOTk5BrHK8wChoaJ8lypS//n59tGDFPBYCYAYCbMAQUFB6a9bowCpqagElmezAFFRUFSsKcBYCXAYCbMAEREP8rxKowB3d3ZZIr"+
        "EC/8HBwq2PGeBYCWAYCbMAMTEwI7Q6MwCTk5PGGwHjANfX1uwKf7BYCVAYCbMANTU2QrIsMwCfn59tGDFTAFFRUFSsKcBYCUAYCbADAJubnKkYkqMADQ0NLryr8FgJMB"+
        "gJswBvb3DRI3OjAJ+fn20YMVMAh4eIHx3SgFgJIBgJsv+RkZQRmlwzAIGBgkufOsL/UVFTr6p9EFgJEBgJsv/h4d+DiLYjAIGBgkufOsMAGRkY1bnbYFgJABgJsBMAU1"+
        "NTZCsiwBBYCPAYCbMA6+vrdgU/4wCpqagElmezAHNzc5UjElBYCOAYCbAVADMzNQAzMzBYCNAYCbATAD8/PtowYqL/AQEBh798gFgIwBgJsBUAMzM0/pmZoFgIsBgJsB"+
        "UAMzMwAFgIoBgJswBnZ2fuJeLzAIeHiB8d0oMAwcHCrY8Z4FgIkBgJswC7u7zaEIIzALW1twaR6oMAk5OTxhsB4FgIgBgJswCfn59tGDFTADU1NkKyLDMAOTk5BrHK8F"+
        "gIcBgJswCTk5PGGwHjAC8vMG8zlIL/lZWTepunkFgIYBgJtQCZmaUAMzM0/pmZoFgIUBgJswA5OTkGscrzAB0dG5m5ehL/hYWIap0s0FgIQBgJswA1NTZCsiwzAHV1dq"+
        "SiC2MAra2uI5RZwFgIMBgJswAvLzBvM5SDACsrKlA1ooMAi4uK4x1xMFgIIBgJtQAzMzUAMzM1ADMzMFgIEBgJswCJiYsunMuDAH9/fzwgQcMAS0tKgS2SEFgIABgJsw"+
        "A3NzX3MtHjACEhIbi3bBAAWAfwGAmzAGVlZN6m6eMAY2Nhzyfw4v+dnZ+4l4ugV/AYCbMAExMTAjtDowBtbW3BpHqgEFfgGAmy/1VVUxiryHUAMzMzALu7vNoQgjBX0B"+
        "gJswAJCQpqvQ1DAFtbXEcos4MANzc19zLR4FfAGAmy/rm5vSWP3IMAVVVWc6obwwAREQ/yvEqgV7AYCbMAGxsb5TjUYwApKSqbtPzS/qGhpdeVfbBXoBgJsv/Z2dn7iX"+
        "jDAD8/PtowYqL+UVFTr6p9EFeQGAm0/pmZpQAzMzAQV4AYCbADADs7PBYww/MAs7Oz9xLxcFdwGAmy/tHR1HOKO1MAFxcVxjriUwAfHx6pOHMQV2AYCbADAC0tLV+0m4"+
        "L/vb28jpEn4FdQGAm0/pmZpQAzMzT+mZmgV0AYCbL/ISEeXbkYwwAhISG4t2wS/6mpq1+UuxBXMBgJsAUAMzMwEFcgGAmwAwBhYWIap0szAOHh4t6HCXBXEBgJsAUAMz"+
        "M1ADMzMFcAGAmwAwBZWVk3qbqC/5WVk3qbp5BW8BgJsv95eXzDn/1jAAsLCh89svL++fn20YMU8FbgGAmwBQAzMzAAVtAYCbMA6+vrdgU/4wB/f388IEHDALGxsOeT+H"+
        "BWwBgJsBMAZ2dn7iXi8wBpaWr9pNvwVrAYCbATACEhIbi3bBMAISEhuLdsEFagGAmwFP+ZmaT/mZmgVpAYCbMA7e3uhYQ44wBBQUHpr1ui/6GhnyGY1wBWgBgJsBT/mZ"+
        "mgAFZwGAmzAGtrarIlgaMAa2tqsiWBoBBWYBgJswCnp6hQFcITAD8/PtowYqMAkZGQtpwI4FZQGAmzAHd3dlkisQL/3d3gGodqxQAzMzBWQBgJswDv7/GVAzHjAF9fXw"+
        "soUjMACQkKar0NQFYwGAmzAM3NzlSMSVL/7e3rKoXlgv0hIRenvHIQViAYCbMAc3NzlSMSUv/Nzc5UjElS/0VFSAitTbBWEBgJswCBgYJLnzrDAKWlpUCWyQMAw8PCYg"+
        "+/kFYAGAmzAFtbXEcos4MAUVFQVKwpwwCpqagElmewVfAYCbMAY2Nhzyfw4wBjY2HPJ/DjAGNjYc8n8OBV4BgJtQAzMzT/mZmk/5mZoFXQGAm1ADMzNP+ZmaT+mZmgVc"+
        "AYCbL/vb28jpEn4v+hoZ8hmNcAAFWwGAmy/8nJyDWOV0L/qamrX5S7EBBVoBgJtP+ZmaT/mZmlAJmZoFWQGAmzADk5OQaxyvMAUVFQVKwpwwBXV1YoKsFwVYAYCbT/mZ"+
        "mk/5mZpP+ZmaBVcBgJsv95eXzDn/1i/3l5fMOf/WL+4eHfg4i2IFVgGAmy/zk5PGGwHkL/hYWIap0s0ABVUBgJswAFBQRLvxszAG1tbcGkeqMAiYmLLpzLgFVAGAmy/z"+
        "U1NkKyLDL/tbW3BpHqgwBnZ2fuJeLwVTAYCbL/FRUStrvpUv+FhYhqnSzTAAcHB1s+FDBVIBgJsAL/YWFev6j34v5BQTszsrTwVRAYCbT+mZmk/5mZpP6ZmaBVABgJsv"+
        "8pKSqbtPzS/83NzlSMSVL9sbG+U41F0FTwGAmy/wUFB6a9bpL/gYGCS586wBBU4BgJsv8JCQcPvrni/+3t6yqF5YMAFRUWEbo8oFTQGAmwBP+ZmaUAMzMwVMAYCbAE/5"+
        "mZpP+ZmaBUsBgJsv3Bwbv3knMy/yUlJHy3CsL6gYF036XtYFSgGAmwBP+ZmaAAVJAYCbAS/7W1twaR6oAQVIAYCbAS/tHR1HOKO1MAw8PCYg+/kFRwGAmwEv6BgYJLnz"+
        "rC/oGBgkufOsBUYBgJsBMAFxcVxjriUwAXFxXGOuJQVFAYCbMA4eHi3ocJcv8NDQ0uvKvy/qmppKmYFGBUQBgJswDV1dc3idoS/7m5tm+TNdMAS0tKgS2SEFQwGAmzAK"+
        "enqFAVwhMAe3t8eCCjEwBXV1YoKsFwVCAYCbUAmZmk/pmZpQCZmaBUEBgJswBtbW3BpHqjACUlJHy3CsL/ubm2b5M10FQAGAmzAGdnZ+4l4vMAAwMElz51gv91dXakog"+
        "tgU/AYCbUAmZmk/pmZpP6ZmaBT4BgJswA5OTkGscry/9HR1HOKO1L+SUlHca6ZAFPQGAmzAKOjojEX0AMAZ2dn7iXi8wA9PTvKsWmgU8AYCbMATU1NkKyLEwBHR0e9Lf"+
        "NjAImJiy6cy4BTsBgJsv/19fdogcmi//X192iByaL/9fX3aIHJoFOgGAmzABERD/K8SqL/ERETTbqd9P+ZmaBTkBgJswAREQ/yvEqi/xERE026nfL/ERETTbqd8FOAGA"+
        "m0/5mZpP6ZmaAAU3AYCbMAjY2N8pxqMwBRUVBUrCnDABsbG+U41GBTYBgJtP+ZmaT+mZmlAJmZoFNQGAmy/9nZ2fuJeML/qamrX5S7EwAtLS1ftJuAU0AYCbL/RUVICK"+
        "1Nsv3x8eqThzDi//39/PCBBwBTMBgJsv+1tbcGkeqC/mlpav2k2/L8QUFIn6wCUFMgGAmy/yUlJHy3CsL/FRUStrvpUv5xcXc7oMAAUxAYCbT+mZmk/pmZoBBTABgJsw"+
        "AxMTAjtDozAGFhYhqnSzMAsbGw55P4cFLwGAmzAAsLCh89svMAQUFB6a9bowBfX18LKFIwUuAYCbL+8fH3/4B+RP6ZmaL/UVFTr6p9EFLQGAm0/pmZpP6ZmaT+mZmgUs"+
        "AYCbL+SUlHca6ZAv4hISUTtb9y/hERDJe990BSsBgJsAL/ERETTbqd8BBSoBgJsv89PTvKsWmi/+np68GEmjMAVVVWc6obwFKQGAmy/gEBAYe/fIL/YWFev6j34v+dnZ"+
        "+4l4ugUoAYCbAC/vn59tGDFPL/eXl8w5/9YFJwGAmwAv8dHR70t81i/wEBAYe/fIBSYBgJsAL+0dHUc4o7UABSUBgJsBAAEFJAGAmwEv9FRUgIrU2y/0VFSAitTbBSMB"+
        "gJswBjY2HPJ/Di/9XV09yLhrMAJycnjDYD0FIgGAmzAAMDBJc+dYL/BQUHpr1ukv+dnZ+4l4ugUhAYCbMA3d3cv4kXcwArKypQNaKDAHt7fHggoxBSABgJsBAAAFHwGA"+
        "mzAA0NDS68q/L/zc3OVIxJUv+FhYhqnSzQUeAYCbMAgYGCS586wv6BgYJLnzrDAElJSsys7GBR0BgJswBJSUrMrOxk/5mZoABRwBgJswAhISG4t2wS/0FBQemvW6L7wc"+
        "HWz4UN8FGwGAmzABcXFcY64lMADQ0NLryr8v+trarIlgZgUaAYCbMAWVlZN6m6gv65ub0lj9yC/TExMCO0OjBRkBgJsv/p6evBhJoy/83NzlSMSVMAa2tqsiWBoFGAGA"+
        "my/3FxcIWkGVL/JSUkfLcKwwABAQGHv3yAUXAYCbL/fX18LKFIwv9BQUHpr1ui/xUVEra76VBRYBgJsv8FBQemvW6S/rm5vSWP3IL+kZGNW521kFFQGAmy//n59tGDFP"+
        "AAAFFAGAm1ADMzMAAAUTAYCbT/mZmgABBRIBgJtP+ZmaAFAJmZoFEQGAmy/zExMCO0OjL/MTEwI7Q6Mv8xMTAjtDowUQAYCbL/CQkHD7654v2RkY1bnbWS/wkJBw++ue"+
        "BQ8BgJsv+VlZN6m6eQAv8RERNNup3wUOAYCbT/mZmgAABQ0BgJsv9ZWVk3qbqDAGNjYc8n8OAQUMAYCbAC/snJyDWOV0MANTU2QrIsMFCwGAmy/lFRU6+qfRL/JSUkfL"+
        "cKwv/Jycg1jldAUKAYCbL+ycnINY5XQv0RERoDt0Si/1VVUxiryHBQkBgJsv4hISUTtb9wAv4hISUTtb9wUIAYCbL8gYF036XtYvyBgXTfpe1i/IGBdN+l7WBQcBgJsA"+
        "AAEFBgGAmwAAMAgYGCS586wFBQGAmy/iEhJRO1v3L/AQEBh798gv+FhYhqnSzQUEAYCbL9ISEXp7xyEv5BQTszsrTy/7W1twaR6oBQMBgJsvzh4dIXj2jC/iEhJRO1v3"+
        "L+8fH3/4B+QFAgGAmwAAAAUBAaEAQAE9gLd9UzZbQl6AhYCBgKuApVl2gJVNMThIX2RpgLCAgIC7dVKAnTUYOkccelaAnlFubykEOx0jGyFQe4CjSnAoEgoJDw4+XHQu"+
        "HQEEAQICQlYA8AN9agDgQAEAYUbMBAAgAQQAAAAuAgQBwEEEQH0CAAEBAAAAAgL/VgDwA2pqfQDMBAAgAQQAAADgQAEAYUXgPAF1oYJBLgHAQAIBwEEEAH0CAAMBegD/"+
        "ewECAQEEfACHvAEBfACIngEBfACKLgEBAACHawEBAQEGpOIApQl0pTAjpczEpczFpOIAAQABr//fAgGAaAAAAgI/VgDwA2pqfQDMBAAgAQQAAADgQAEAYUTgPAF1oWUu"+
        "AcBAAgHAQQQAfQIAAwF6AP8AAAEBAgGAZwAAAgL/ADQBBAHARQQAgIaBBAICglsANQXAIAMBwEEEAICCgQRQeQAAUHkAADB2gAAAAAAAUHkAAICCAgICAgICAgICAQEC"+
        "CwIJAAAAAQEAAAIDglVWAPADgJBqAOBAAQWB/6EAQAE2IgQBAgJGADgBAwYBAAAAAQACAv8AOAEDAjAEMvJPsBx7MAjRwL5/IKuAr/KipFwy4mQv7lUXTcXGgTANqMwO"+
        "cUnZAgJBADgBAwKBAAAAAAECAkEAOAEDAgEAAACBAAICQQA4AQMCAIEAAAABAgI8ADgBAwIwBqCeZn87zTAGoJ5mfzvNgK/6IL1wDCw9L/ogvXAMLD0wCiC9cAwsPQIC"+
        "QQA4AQMCAQAAAAABAgI7ADgBAwIAAQAAAAECAkKAiVYA8ANhAKcBZmMDBVRvcAAC8AYBCgEAAAABAAAAATwBBAEwZoAAAAAAAC/w/crBKwI/MKvYosL63Tqwq9iiwvrd"+
        "OgEwr0AAAAAAAAEBgIowq9lvj8eqBwAAAB0tAwECA0gBAQEAAAABAQACAv+AiVYA8ANhAKcBZmMDC1RyaW1ldHJpYwAC8AYBCjAEMvJPsBx7MAjRwL5/IKuAr/KipFwy"+
        "4mQv7lUXTcXGgTANqMwOcUnZMAcBAiTrsbywAri33kB+7y/4Bt5fcWacPAEEATBmgAAAAAAAL+GTiLhwkCIwrewVQL9ZS7Ct7BVAv1lLATCvQAAAAAAAAQGAijCt7OIN"+
        "jCYYAAAAHh8DAQIDSAEBAQAAAAEBAAICQYCJVgDwA2EApwFmYwMHRnJvbnQAAvAGAQoBAACAAAEAgQA8AQQBMGaAAAAAAAAv4j43+z402zCsz5bkYHDFsKzPluRgcMUB"+
        "MK9AAAAAAAABAYCKMKzQY7EtPZIAAAAfIAMBAgNIAQEBAAAAAQEAAgJBgIlWAPADYQCnAWZjAwdSaWdodAAC8AYBCgABAAAAAQEAADwBBAEwZoAAAAAAAC/iPjf7PjTb"+
        "MKwgrILLVJSwrCCsgstUlAEwr0AAAAAAAAEBgIowrCF5T5ghYQAAACAhAwECA0gBAQEAAAABAQACAkGAiVYA8ANhAKcBZmMDBkJhY2sAAvAGAQqBAAAAAAEAAYA8AQQB"+
        "MGaAAAAAAAAv4j43+z402zCsz5bkYHDFsKzPluRgcMUBMK9AAAAAAAABAYCKMKzQY7EtPZIAAAAhIgMBAgNIAQEBAAAAAQEAAgJBgIlWAPADYQCnAWZjAwhCb3R0b20A"+
        "AvAGAQoBAAAAgQAAAIE8AQQBMGaAAAAAAAAv8P3KwSsCPzCr2KLC+t06sKvYosL63ToBMK9AAAAAAAABAYCKMKvZb4/HqgcAAAAiIwMBAgNIAQEBAAAAAQEAAgJBgIlW"+
        "APADYQCnAWZjAwZMZWZ0AALwBgEKAIEAAAABgQAAPAEEATBmgAAAAAAAL+I+N/s+NNswrCCsgstUlLCsIKyCy1SUATCvQAAAAAAAAQGAijCsIXlPmCFhAAAAIyQDAQID"+
        "SAEBAQAAAAEBAAICOoCJVgDwA2EApwFmYwMLSXNvbWV0cmljAALwBgEKMAagnmZ/O80wBqCeZn87zYCv+iC9cAwsPy/6IL1wDCw/MAogvXAMLD8wAnmnRZAzHbACeadF"+
        "kDMdMAJ5p0WQMx08AQQBMGaAAAAAAAAv4o6ooyzRNTCsh35v12TLsKyHfm/XZMsBMK9AAAAAAAABAYCKMKyISzykMZgAAAAkJQMBAgNIAQEBAAAAAQEAAgJCVgDwA2Fq"+
        "AOBAAQBhMKcBZmMDBVRvcAACPQgEAcBAAAADAYCAgLCNklUv3N8SMI2SVS/c3xKwf8AAAAAAADB/wAAAAAAAsKvYosL63Towq9iiwvrdOi/w/crBKwI/AICHgIgBAAAA"+
        "T/ZmZi+MmHEDt2HvgIoAAAAA/wD/AYCtAQIDBQIBAQEABAEBAFB5AABQaQAAAAAAAAAAAAD/AAAAOP8AAAAAAAAAAAAAAAAA/wEBAAgCAQECAv9WAPADYWoA4EABAGEw"+
        "pwFmYwMLVHJpbWV0cmljAAI9CAQBwEAAAAMBgICAsI76mG3OISgwjvqYbc4hKLCs5w1ldiJKMKznDWV2IkqwrewVQL9ZSzCt7BVAv1lLL+GTiLhwkCIAgIeAiAEAAABP"+
        "9mZmL4yYcQO3Ye+AigAAAAD/AP8BgK0BAgMFAgEBAQAEAQEAUHkAAFBpAAAAAAAAAAAAAP8AAAA4/wAAAAAAAAAAAAAAAAD/AQEACAIBAQICQVYA8ANhagDgQAEAYTSn"+
        "AWZjAwdGcm9udAACPQgEAcBAAAADAYCAgLCNklUv3N8SMI2SVS/c3xKwq9iiwvrdOjCr2KLC+t06sKzPluRgcMUwrM+W5GBwxS/iPjf7PjTbAICHgIgBAAAAT/ZmZi+M"+
        "mHEDt2HvgIoAAAAA/wD/AYCtAQIDBQIBAQEABAEBAFB5AABQaQAAAAAAAAAAAAD/AAAAOP8AAAAAAAAAAAAAAAAA/wEBAAgCAQECAkFWAPADYWoA4EABAGE0pwFmYwMH"+
        "UmlnaHQAAj0IBAHAQAAAAwGAgICwf8AAAAAAADB/wAAAAAAAsKvYosL63Towq9iiwvrdOrCsIKyCy1SUMKwgrILLVJQv4j43+z402wCAh4CIAQAAAE/2ZmYvjJhxA7dh"+
        "74CKAAAAAP8A/wGArQECAwUCAQEBAAQBAQBQeQAAUGkAAAAAAAAAAAAA/wAAADj/AAAAAAAAAAAAAAAAAP8BAQAIAgEBAgJBVgDwA2FqAOBAAQBhLqcBZmMDBkJhY2sA"+
        "Aj0IBAHAQAAAAwGAgICwjZJVL9zfEjCNklUv3N8SsKvYosL63Towq9iiwvrdOrCsz5bkYHDFMKzPluRgcMUv4j43+z402wCAh4CIAQAAAE/2ZmYvjJhxA7dh74CKAAAA"+
        "AP8A/wGArQECAwUCAQEBAAQBAQBQeQAAUGkAAAAAAAAAAAAA/wAAADj/AAAAAAAAAAAAAAAAAP8BAQAIAgEBAgJBVgDwA2FqAOBAAQBhLqcBZmMDCEJvdHRvbQACPQgE"+
        "AcBAAAADAYCAgLCNklUv3N8SMI2SVS/c3xKwf8AAAAAAADB/wAAAAAAAsKvYosL63Towq9iiwvrdOi/w/crBKwI/AICHgIgBAAAAT/ZmZi+MmHEDt2HvgIoAAAAA/wD/"+
        "AYCtAQIDBQIBAQEABAEBAFB5AABQaQAAAAAAAAAAAAD/AAAAOP8AAAAAAAAAAAAAAAAA/wEBAAgCAQECAkFWAPADYWoA4EABAGEupwFmYwMGTGVmdAACPQgEAcBAAAAD"+
        "AYCAgLB/wAAAAAAAMH/AAAAAAACwq9iiwvrdOjCr2KLC+t06sKwgrILLVJQwrCCsgstUlC/iPjf7PjTbAICHgIgBAAAAT/ZmZi+MmHEDt2HvgIoAAAAA/wD/AYCtAQID"+
        "BQIBAQEABAEBAFB5AABQaQAAAAAAAAAAAAD/AAAAOP8AAAAAAAAAAAAAAAAA/wEBAAgCAQECAjpWAPADYWoA4EABAGEupwFmYwMLSXNvbWV0cmljAAI9CAQBwEAAAAMB"+
        "gICAsJARW5h2dCEwkBFbmHZ0IbCrX+5NAGyxMKtf7k0AbLGwrId+b9dkyzCsh35v12TLL+KOqKMs0TUAgIeAiAEAAABP9mZmL4yYcQO3Ye+AigAAAAD/AP8BgK0BAgMF"+
        "AgEBAQAEAQEAUHkAAFBpAAAAAAAAAAAAAP8AAAA4/wAAAAAAAAAAAAAAAAD/AQEACAIBAQICQVYA8ANhAKcBZmMDBEwxAAI+AgQBAQKAjbD/QAAAAAAAMP9AAAAAAACw"+
        "/0AAAAAAADD/QAAAAAAAOQECglE5AgACAkFWAPADYQCnAWZjAwRMMgACPgIEAQEDgI2w/0AAAAAAAACw/0AAAAAAADD/QAAAAAAAOYCNADD/QAAAAAAAsP9AAAAAAAAw"+
        "/0AAAAAAADoAOQIAAgJBVgDwA2EApwFmYwMETDMAAj4CBAEBA4CNsP9AAAAAAAAw/0AAAAAAAAAw/0AAAAAAADaAjbD/QAAAAAAAMP9AAAAAAACw/0AAAAAAAAA4ADYC"+
        "AAICQVYA8ANhAKcBZmMDBEw0AAI+AgQBAQWAjbD/QAAAAAAAAAAw/0AAAAAAADWAjbD/QAAAAAAAALD/QAAAAAAAADeAjQAw/0AAAAAAALD/QAAAAAAAADiAjQAw/0AA"+
        "AAAAAAAw/0AAAAAAADwANQIAAgKCU1YA8ANhAKcBZmMDBEw2AAI+AgQBAQeAjbD/QAAAAAAAsOTVVVVVVVUAMP9AAAAAAAA1gI2w/0AAAAAAALDk1VVVVVVVsP9AAAAA"+
        "AAAAOoCNsOTVVVVVVVUw5NVVVVVVVQAw/0AAAAAAADSAjbDk1VVVVVVVMOTVVVVVVVWw/0AAAAAAAAA2gI0w5NVVVVVVVTD/QAAAAAAAADD/QAAAAAAAO4CNMOTVVVVV"+
        "VVUw/0AAAAAAALD/QAAAAAAAADcANQIAAgP/VgDwA31hagDgQAEAYSOnAWZjAwdFbXB0eQACzAwdIAEEAAAAQQEEAcBFBACAhoEBAAMAAP////8BDAtRTV9TUElSQUwA"+
        "C0NBTV9URVhUMwARTlgkQ0FNX1RFTVBMQVRFAAtDQU1fVEVYVDIAWUVuZ2FnZSBhbmQgUmV0cmFjdCBjb250cm9sIHRoZSBlbnRyeSBhbmQgZXhpdC4gQ2hlY2sgdGhl"+
        "IGdlbmVyYXRlZCBwYXRoIGJlZm9yZSBwb3N0aW5nLgAKQ0FNX1RFWFQAZlNwaXJhbCB0b29scGF0aCBmcm9tIFBhcnQgQm91bmRhcmllcyBhbmQgRmxvb3IuIFVzZSBP"+
        "cGVuIEFyZWEgdG8gZW50ZXIgdGhyb3VnaCBhIGRlZmluZWQgYmxhbmsgaG9sZS4ADUNBTV9QSUNUVVJFACUkVUdJSV9CSVRNQVBfUEFUSC9TUElSQUxfUE9DS0VULmJt"+
        "cAANQ0FNX1RPT0xUSVAAD1NwaXJhbCBQb2NrZXQAAgL/VlYA8ANhagDgNAFVAUqnAWZjAw9TUElSQUxfUE9DS0VUAALwBYCFgIaAhoCGgIaAhgABBgoGCwYDAQYIBgkG"+
        "AwEGBgYHBgMBBgQGBQYDAQYCBAIABgMBBgEGZW8EAQAAgRwAAAAAAyYxMjZlMTE5MC03MjMwLTQzNmItYWUwMy01MDgwMjcxZGUzOWQA/wAA//8AAyZmOWQ3ZWQzNS1k"+
        "YTQ4LTQ2NTUtYjM5Yi1lODM1OWQ0NTMxYzkADAIB/wMAAAAAAP8DoFFKoDTq/wH/AQEAAgJBVgDwA2EApwFmYwMSb3BlcmF0b3JfbWVzc2FnZQACaAEEAQADEm9wZXJh"+
        "dG9yX21lc3NhZ2UAAQKAggMSb3BlcmF0b3JfbWVzc2FnZQAEAgAABBJPcGVyYXRvciBNZXNzYWdlAHN0BBJPcGVyYXRvciBNZXNzYWdlAAADAgADAgACAgL/VgDwA2EA"+
        "pwFmYwMUcW1fc3BpcmFsX3NldHRpbmdzAAJoAQQBAAMUcW1fc3BpcmFsX3NldHRpbmdzAAEEgIIDEGNvbW1hbmRfc3RhdHVzAAQKSW5hY3RpdmUAAQQECEFjdGl2ZQAE"+
        "CkluYWN0aXZlAAQOVXNlciBEZWZpbmVkAAQIU3RhdHVzAG9tgIIDEHByb2dyZXNzaXZlX3h5AAQHRkFMU0UAAAQWUHJvZ3Jlc3NpdmUgU3RlcG92ZXIAYm2AggMObGlu"+
        "ZWFyX2hlbGl4AAQHRkFMU0UAAAQRTGluZWFyaXplIEhlbGl4AGJtBA9TcGlyYWwgUG9ja2V0AAAAAAICAoJBVgDwA2FhAKcBZmMDCkdFT01FVFJZAALgHAV1o2IbPAEB"+
        "AWoBBAEAAQJVgR4AAQNFgkEAAAMmNDNkZjZjODEtZDllZi00ZWQ2LTlhNWItMzlhYTdiZjkzZjc1AP8AAP//AAMCAAwBAf8DBAIAAAEBAQACAv9WAPADYQCnAWZjAxFH"+
        "RU5FUklDX01BQ0hJTkUAAmsBBAEAAQJUgR0AAQJFAAADJmVhNDMwNjY1LWZhMTItNGEyYS1hZmYwLWFmNjhiYmI3ODFkYgD/AAD//wADAgAMAQH/AwQCAAABAQEAAAD/"+
        "////AQECAv8AbwEEAQEAAAABAAAAAQAAAAEAAAABAAAAAQAAAAECAkFWAPADYQCnAWZjAwZOT05FAAJxAQQBAAECUP8AAAAAAyZmOWRkMzdiZS0yNzkxLTQ0ZDgtYTJj"+
        "Ni02YTRkMTVjNzczOTUA/wAA//8AAAwBAf8DAAABAQACAkFWAPADYQCnAWZjAwZOT05FAAJxAQQBAAECUv8AAAAAAyY5MmMxMzBlMy1mMTgzLTQyN2EtODQyYy01YmNj"+
        "ZmNiMjhmODUA/wAA//8AAAwBAf8DAAABAQACAkFWAPADYQCnAWZjAwZOT05FAAJxAQQBAAECO/8AAQI4AAADJmY2MTUyOTdiLWQyZGYtNDg5NS04NjVjLTI3Y2U5ODMy"+
        "NzhmYwD/AAD//wAADAEB/wMAAAEBAAIC/1YA8ANhAKcBZmMDBk5PTkUAAnEBBAEAAQI7/wABAjcAAAMmZWZjYWY0YjItYTkxMi00NzYyLTliM2QtYzFkNzY1ODlhNmRk"+
        "AP8AAP//AAAMAQH/AwAAAQEAAgP/VgDwA3N0aGoA4BQBVQE24BwFdaMBDWJHoBtwAQEBYkigG3ABAQFiSaAbcAEBAWL/oBtwAQEBYkqgG3ABAQFi/6AbcAEBAWKCA6Ag"+
        "FAEBAWKCBKAgKQEBAWKCBqAl6AEBAWKCB6Al6QEBAWKCBaAgKgEBAWJDcwEBAaZrBAFmAwIAAwZNYWluAAMGTWFpbgADD1NwaXJhbCBQb2NrZXQAAwZNYWluAAMHU3Rv"+
        "Y2sAAwdTdG9jawADD1BhdGggU2V0dGluZ3MAAw9QYXRoIFNldHRpbmdzAAMKQ29udHJvbHMAAwpDb250cm9scwADFkxvdyBIZWlnaHQgVHJhbnNmZXJzAAMWTG93IEhl"+
        "aWdodCBUcmFuc2ZlcnMAAwZNYWluAAMKR2VvbWV0cnkAAwpHZW9tZXRyeQADCkdlb21ldHJ5AAMKR2VvbWV0cnkAAxRUb29sIEF4aXMgJiBDdXRDb20AAwlDb29sYW50"+
        "AAMLT3BlbiBBcmVhAAMLT3BlbiBBcmVhAAMNQ2xvc2VkIEFyZWEAAw1DbG9zZWQgQXJlYQADCUNvb2xhbnQAAxRUb29sIEF4aXMgJiBDdXRDb20AAxBGZWVkcyAmIFNw"+
        "ZWVkcwADC1Nsb3dkb3ducwADC1Nsb3dkb3ducwADEEZlZWRzICYgU3BlZWRzAAMNQ3V0IFJlZ2lvbnMAAw1DdXQgUmVnaW9ucwADDUN1dCBSZWdpb25zAAMHQmxhbmsA"+
        "AwdCbGFuawADEFJlZmVyZW5jZSBUb29sAAMQUmVmZXJlbmNlIFRvb2wAAwlPdmVybGFwAAMJT3ZlcmxhcAADDUN1dCBSZWdpb25zAAMKU3RyYXRlZ3kAAwpTdHJhdGVn"+
        "eQADClN0cmF0ZWd5AAMLQ3V0IE9yZGVyAAMLQ3V0IE9yZGVyAAMIQ29ybmVyAAMIQ29ybmVyAAMVVHJvY2hvaWRhbCBTZXR0aW5ncwADFVRyb2Nob2lkYWwgU2V0dGlu"+
        "Z3MAAxNTZWxmIEludGVyc2VjdGlvbgADE1NlbGYgSW50ZXJzZWN0aW9uAAMKU3RyYXRlZ3kAAw1Db25uZWN0aW9ucwADFFJlc2VxdWVuY2UgUmVnaW9ucwADFFJlc2Vx"+
        "dWVuY2UgUmVnaW9ucwADDUNvbm5lY3Rpb25zAAMTTm9uIEN1dHRpbmcgTW92ZXMAAwhFbmdhZ2UAAw1DbG9zZWQgQXJlYQADDUNsb3NlZCBBcmVhAAMIRW5nYWdlAAMJ"+
        "UmV0cmFjdAADCVJldHJhY3QAAxRTdGFydC9EcmlsbCBQb2ludHMAAxRTdGFydC9EcmlsbCBQb2ludHMAAwtBdm9pZGFuY2UAAwtBdm9pZGFuY2UAAxBUcmFuc2Zlci9S"+
        "YXBpZAADEFRyYW5zZmVyL1JhcGlkAAMTTm9uIEN1dHRpbmcgTW92ZXMAAxJUb2wuICYgQ2xlYXJhbmNlAAMOTWV0aG9kIEdyb3VwAAMOTWV0aG9kIEdyb3VwAAMLVG9s"+
        "ZXJhbmNlAAMLVG9sZXJhbmNlAAMLQ2xlYXJhbmNlAAMLQ2xlYXJhbmNlAAMSVG9sLiAmIENsZWFyYW5jZQADEUNvbGxpc2lvbiBDaGVjawADEUNvbGxpc2lvbiBDaGVj"+
        "awADHFRvb2wgUHJnICYgTWFjaGluZSBDb250cm9sAAMPUHJvZ3JhbSBHcm91cAADD1Byb2dyYW0gR3JvdXAAAxVVc2VyIERlZmluZWQgRXZlbnRzAAMVVXNlciBEZWZp"+
        "bmVkIEV2ZW50cwADD01vdGlvbiBPdXRwdXQAAw9Nb3Rpb24gT3V0cHV0AAMNRGVzY3JpcHRpb24AAw1EZXNjcmlwdGlvbgADB05vdGVzAAMHTm90ZXMAAxxUb29sIFBy"+
        "ZyAmIE1hY2hpbmUgQ29udHJvbAADCU9wdGlvbnMAAwdPdGhlcgADB090aGVyAAMGU2F2ZQADBlNhdmUAAwlPcHRpb25zAAMCAAMJQWN0aW9ucwADCUFjdGlvbnMAoWrg"+
        "AYDyhACEAoP5h+6gEACLuKAQBKAQaQGhVKOhVKGhVKKhVzGhVzKLvou/oBAWg/qD+RQWi8clHoP6g/kZGhscHaAQEYP6g/mhQOahQOqD+oP5oUwJoUwboUwxoUC7oUwy"+
        "oUwcoUwKoUwJoUwboUwxoUC8oUwyoUwcoUwKg/qEA4QCg/mH76AQAaAQAqAQA4P6hAOEAjCH34P7g/uhTEGhQOuhTEKD+oP7oUxDoUDroUxEg/qD+oQDhAKgETeD+YvL"+
        "g/qEA4QCg/kXj/A4g/qD+aAQNYP6g/mH6oP6g/k5g/qEA4QCg/mLvIvBi8CLxIvFoBCGj+ihQOwfg/qD+RKD+oP5i8iLzIvJi8qD+oP5oBA5oBBcoBBboBBdg/qD+SeD"+
        "+oQDhAKD+SiD+oQDhAKEAj0/g/s8oUwJoUwToUwpoUDCoUwqoUwUoUwKoUwJoUwToUwpoUDGoUwqoUwUoUwKoUwJoUwToUwpoUDHoUwqoUwUoUwKoUwJoUwToUwpoUDE"+
        "oUwqoUwUoUwKg/o+hAOEAkBBhAOEAkKEA4QCj7CPsY+yj7OEA4QCQ0RFRof6hAOEA4QCg/mH7YP6g/kTg/qD+YvWi9iL2YP6hAOEAovahAOEAoP5h+yD+oP5h9mH2oP6"+
        "g/mLzYP6h+mD+aAQ54P6g/mgEOaD+oQDhAKD+aAQHoP2g/qD+Y/ng/qEA4QBg/mgEB+D+nRvBAEAAQVPTD4/gRwAAAAAAyYxODk5ZjM0Zi00M2NmLTQzNjUtYTg4Ny1k"+
        "NDliODdmYTNhY2IA/wAA//8AAwIADAEB/wP/AAQCAAABAQACAkFWAPADagDgPAF1oUx1AgQBwEUEAICGAgAAgkcBAQEAgkcCAgJBAHUEBAHARQQAgIYCAACCSAEBAQCC"+
        "SAICAkFWAPADagDgPAF1oT11AgQBwEUEAICGAgAAgkkBAQEAgkkCAwNBAHUEBAHARQQAgIYCAACCSgEBAQCCSgIDA0EAdQQEAcBFBACAhgIAAIJLAQEBAIJLAgMD/wB1"+
        "BAQBwEUEAICGAgAAgkwBAQEAgkwCAgKA+VYA8ANqYQCnAWZjAwVOQ00AAuA8AXWhOXYVBAEAAQI5gRsAAAAAAyYyNTEwZDg5YS0xZWY2LTQ0OTUtYWVkZi1iMmMzOTYz"+
        "NWVlNGQA/wAA//8AAwIADAEB/wP/gPmA+oD7//+B/AICgPhWAPADamEApwFmYwMFTkNNAALgPAF1oTh2FQQBAAECP/8AAAAAAyY3MzE3ZWY5Yi0zZmFhLTRlYTAtYTY1"+
        "Ni1hNDRhMjMyNjk1OGIA/wAA//8AAwIADAEB/wP/gPiA/P///4H9AgKA/VYA8ANqYQCnAWZjAwVOQ00AAuA8AXWhN3YVBAEAAQI+/wAAAAADJjFkNzJiMWVkLTM5ZjMt"+
        "NGEzNi1hYTQzLTQ2Nzc1YWI1MTJiNQD/AAD//wADAgAMAQH/A////4D9//+B/gICgP5WAPADamEApwFmYwMFTkNNAALgPAF1oTZ2FQQBAAECPf8AAAAAAyY1YjRmNDY0"+
        "My0wNjdmLTQ3OTktODlmMi0xYmFmN2RlYzY5ZTYA/wAA//8AAwIADAEB/wP/gP6A/4EA//+B/wIC/1YA8ANqAOA8AXWhgkF5MwQBUEQAAAICQVYA8ANzdGEApwFmYwMM"+
        "TkNfUFJPR1JBTQACpmsEAQQDAgADDURlc2NyaXB0aW9uAAMNRGVzY3JpcHRpb24AoWrgAQWgEBaD+aAQ54P6eoCgBAEAAQJCgRYAAQQwQSoAAAMmMDliNTE4Y2UtMDQ3"+
        "OS00NWFjLTg3ZDItMjBkZTg5M2NlOGUzAP8AAP//AAMCAAwBAf8DBAIAAAEBAQD/AwIC/1YA8ANzdGFhAKcBZmMDCVBST0dSQU0AAuAcBXWjYjR6AQEBpmsEAQoDAgAD"+
        "BydNYWluAAMCAAMHJ01haW4AAw1EZXNjcmlwdGlvbgADDURlc2NyaXB0aW9uAAMNRGVzY3JpcHRpb24AAw1EZXNjcmlwdGlvbgADAgChauABDIQAhAKgEBahVKCEA4QC"+
        "g/mgEOeD+oQDhAF6gKAEAQABAj+BFwAAAAADJjExMzdiNDlmLTZlZjctNDQzMi04NjQ2LTVlYzc5MWNjYmE2OAD/AAD//wADJjgwNmViYWRiLTllZWEtNGM2MS1hMzgx"+
        "LWQwN2ExYmZiYzZkNgAMAgL/AwQCAAABAQAA/wICAv9WAPADYQCnAWZjAwdTRVRVUAACewEEAQAAgRUAAQY+QSssQgAAAyY5MDFlMjYzOC1hM2I5LTQ2YWUtODdlMC1l"+
        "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"+
        "AYCgBAQBAYCgBAIBAQGAoAMEAQEBgKAEBAEBgKAEAgEBAYCgAwQBAQGAoAQEAYCgAwQBgKAEBAGAoAMEAYCgBASAoAMEAYCgBAQBAYCgBAIBAQGAoAMEAQEBgKAEBICg"+
        "AwQBgKAEBICgAwQBgKAEBAEBgKAEAgEBAYCgAwQBAQGAoAQEAYCgAwQBAQEBAQEBAQEBAQEBAgQBgNgBAQECgNgCCTOAoAIEgKADBICgAgSAoAMEgKACBAEBgKACAgEB"+
        "AYCgAwQBAYCgAgQBgKADBAEBAQGAoAQEAYCgAwQBAYCgBAQBgKADBAEBgKAEBAGAoAMEAYCgAgQBgKADBAEBAYCgBAKAoAECAQKA2AIKBAECAwcEBQQCAwIKgNgIBwAB"+
        "AAEFAAACAAAAAQEE2AkBAAACAQAAAQkAAAAAAADYCQABAQEBAQABAAAAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAABAAEBAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB"+
        "AAAAAAAAAAAAAAIC/wBfAQQBAQEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQEBAQFQOAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQEB"+
        "UDgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAlA4AAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAQEBUCgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQEBAQFQSAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQEB"+
        "UEgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQEBAQEBAVBIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAVAoAAABUCgAAAFQSAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABAdTT0xJRAAECERBU0hFRAAECVBIQU5UT00ABA1DRU5URVJfTElORQAECERPVFRFRAAEDUxPTkdfREFTSEVEAAQPRE9UVEVE"+
        "X0RBU0hFRAAEG0xPTkdfREFTSEVEX0RPVUJMRV9ET1RURUQABBRMT05HX0RBU0hFRF9ET1RURUQABB9MT05HX0RBU0hFRF9UUklQTElDQVRFX0RPVFRFRAAEIUxPTkdf"+
        "REFTSEVEX0RPVUJMRV9TSE9SVF9EQVNIRUQABAQgLQAEDSAtIC0gLS0tLS0tAAQLIC0gLS0tLS0tAAQEIC4ABAogIC0tLS0tLQAECCAuIC0tLQAEEyAuIC4gLS0tLS0t"+
        "LS0tLS0tAAQRIC4gLS0tLS0tLS0tLS0tAAQVIC4gLiAuIC0tLS0tLS0tLS0tLQAEFyAtLS0gLS0tIC0tLS0tLS0tLS0tLQAEAgAEEHVnX2RlZmF1bHQuc2JmAAIDAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQIDAgMCAwEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQIDAgMBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQIEAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQIDAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQIEAgMBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQIEAgQCAwEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQIEAgMBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQIEAgQC"+
        "BAIDAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQIDAgMCAwEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAf//////////////////////////////////////"+
        "////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////"+
        "////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////"+
        "////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////"+
        "////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////"+
        "////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////"+
        "////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////"+
        "////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////"+
        "////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////"+
        "////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////"+
        "////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////"+
        "////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////"+
        "////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////"+
        "////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////////"+
        "/////////////////////////////////////////////////////////wMHBQMDBQcFCQcDAwMDAwMDAwMDAQIC/wBfAQQBUCwAAAEBAVAsAAABAQFQLAAAAQEBUCwA"+
        "AAEBAQAvlHrhR64Ue6+UeuFHrhR7AFAsAABQTAAAUCwAAFAYAAAAAlA0AAABAAACL8oCdSVGCqYAUDQAAFAYAABQKAAAAFAoAABQNAAAAC/KAnUlRgqmMADBUjgtc2VQ"+
        "GAAAAQEAAAEBAQEAMAkh+1RELRMAAABP2ZmaAAODT9mZms/ZmZowCSH7VEQtFgAAAFA0AAAAAAAEgNgCCoDYAgqA2AIKgNgCCoDYAgqA2AIKgNgCCoDYAgqA2AqA2AIK"+
        "gNgCCoDYAgqAhwqA2AIEgNgCBIDYAgSA2AIE/////wMCAgYCAxEEBRECBAICAgIDBAIFAwIDAgIDAgIGAQEBAQEBAgICAgICAgICAgICAQHDPk88AQEBAQEBAYNSAQEB"+
        "AQEBAQICAgvgdGFoeOBjLmhjoHhoAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEB"+
        "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQIC/wBfAQQBRf//AD2v//8AAAMRIkRl"+
        "c2lnbiBSZXZpZXciAEb/P1B5AABQMAAAUGkAAAJQSAAAAwEEA1gABANZAAQDWgABAQKAnwIKAQH///////8AAQAAAAIC/wBfAQQBAVAoAABQKAAAMBRR64UeuFIAAFAo"+
        "AAAvlHrhR64Uey+UeuFHrhR7UE4AAE/5mZpQVAAAUDgAAFA4AABQKAAAAQICUDwAAFBeAABQWQAAUEgAAAAA/wD/AP8DAzEAQgMDQQA3AQMEB1BsYXRlAAQJUHJvZmls"+
        "ZQABAwEBAQMBAQEDAQEBAwEBAQMBAQEDAQEBAwEBADgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA5UDQAAFA0AABQOAAAUG4AAFAoAABQRAAAUDQA"+
        "AFA0AABQNAAAUE4AAFA0AAAAAAAAUGkAAFBpAABQNAAAUCwAAFA0AABQKAAAUGkAAAQESU8AAgsCCQ4DCQmA2AIEAdjYAQHYAQAB2NgB2AEBAQEAAQEAAQA6fgQJfgEJ"+
        "fgEJfgEJgNgDCYDYAwkAAAABAP9DAYDYAgkBgNgJAWgJBIDBBAtoCQSB9AQBgNgCCgIBAQSAhwEJAQGAhwELgIcCCYCHAQkFAgEBAQGAnwEBAQEBAQEBYQIBAQEBgNMB"+
        "wFyUAQIDAgAAAQEBAAEAAAEBAAAAAQEAAQEBAQEAAAABAAEBAQEAAAAAAAEAAAEBAAEAAAABAAEAAAAAAAABAAAAAQABAQAAAAEAAQMD/wBfAQQBBBJQcm9kSW50Um9v"+
        "dEdyb3VwAAABAQADAzEAAwVJT1EAAAMDQQABEQEBEQAAAAAAAAAAAAAAAAAAAAABAgEAARH/////////////////////AQABPYCOAQEBAQFEZGVmAwBQRAAAUCwAAEFC"+
        "AQEAAVA0AAACMGaAAAAAAAADAFA0AAACMGaAAAAAAAADAAYRBgERAQEBAQEEAQIBAQEBBQEDAQEC4GZVmVYBEWP/////ZP9l/////2b/Z/8HEQcBEQEBAQYBBAECAQEB"+
        "AQUBAwEBAuBmVZmWARFB//9C/0P/RP////9F/0b/BhEGAREBAQEBAQQBAgEBAQEFAQMBAQLgZlWZVgERcv////9z/3T/////df92/wMRAwERAQEBAQEBAQIBAQEBAQEB"+
        "AQEC4FVVlVYBEW////////9w//////////8DEQMBEQEBAQEBAQECAQEBAQEBAQEBAuBVVZVWARFs////////bf//////////BREFAREBAQEBAQQBAgEBAQEBAQMBAQLg"+
        "ZVWZVgERZ/////9o/2n///////9q/wMRAwERAQEBAQEBAQIBAQEBAQEBAQEC4FVVlVYBEWT///////9l//////////8DEQMBEQEBAQEBAQECAQEBAQEBAQEBAuBVVZVW"+
        "ARFh////////Yv//////////BREFAREBAQEBAQQBAgEBAQEBAQMBAQLgZVWZVgERQf////9C/0P///////9E/wkRCQERAQgBBgEEAQIBAQcBBQEDAQEC4GZlmZoBEXZ3"+
        "/3j/ef96//97/3z/ff8EEQQBEQEBAQEBAQECAQEBAQEBAwEBAuBlVZVWARFy////////c////////3T/AxEDAREBAQEBAQEBAgEBAQEBAQEBAQLgVVWVVgERb///////"+
        "/3D//////////wIRAgERAQEBAQEBAQEBAQEBAQEBAQEC4FVVVVYBEW3///////////////////8EEQQBEQEBAQEBAQECAQEBAQEBAwEBAuBlVZVWARFB////////Qv//"+
        "/////0P/BREFAREBAQEBAQQBAgEBAQEBAQMBAQLgZVWZVgERff////9+/3////////+Azf8DEQMBEQEBAQEBAQECAQEBAQEBAQEBAuBVVZVWARF6////////e///////"+
        "////AxEDAREBAQEBAQEBAgEBAQEBAQEBAQLgVVWVVgERd////////3j//////////wgRCAERAQEBBgEEAQIBAQcBBQEDAQEC4GZlmZYBEUH//0L/Q/9E//9F/0b/R/8K"+
        "EQoBEQEIAQYBBAECCQEHAQUBAwEBAuBmZpmaARGA24Dc/4Dd/4De/4DfgOD/gOH/gOL/gOP/AhECAREBAQEBAQEBAQEBAQEBAQEBAQLgVVVVVgERgNr/////////////"+
        "//////8DEQMBEQEBAQEBAQECAQEBAQEBAQEBAuBVVZVWARGA2P///////4DZ//////////8DEQMBEQEBAQEBAQECAQEBAQEBAQEBAuBVVZVWARGA1v///////4DX////"+
        "//////8DEQMBEQEBAQEBAQECAQEBAQEBAQEBAuBVVZVWARF/////////gNX//////////wMRAwERAQEBAQEBAQIBAQEBAQEBAQEC4FVVlVYBEXz///////99////////"+
        "//8FEQUBEQEBAQEBBAECAQEBAQEBAwEBAuBlVZlWARF3/////3j/ef///////3r/BxEHAREBAQEGAQQBAgEBAQEFAQMBAQLgZlWZlgERQf//Qv9D/0T/////Rf9G/wQR"+
        "BAERAQEBAQEBAQIBAQEBAQEDAQEC4GVVlVYBEYDx////////gPL///////+A8/8DEQMBEQEBAQEBAQECAQEBAQEBAQEBAuBVVZVWARGA7////////4Dw//////////8D"+
        "EQMBEQEBAQEBAQECAQEBAQEBAQEBAuBVVZVWARGA7f///////4Du//////////8GEQYBEQEBAQEBBAECAQEBAQUBAwEBAuBmVZlWARGA6P////+A6f+A6v////+A6/+A"+
        "7P8DEQMBEQEBAQEBAQECAQEBAQEBAQEBAuBVVZVWARGA5v///////4Dn//////////8DEQMBEQEBAQEBAQECAQEBAQEBAQEBAuBVVZVWARGA5P///////4Dl////////"+
        "//8GEQYBEQEBAQEBBAECAQEBAQUBAwEBAuBmVZlWAREDByBUSFJVAAAAAAADByBUSFJVAAADByBUSFJVAAAAAAADAgAAAwcgVEhSVQAABhEGAREBAQEBAQQBAgEBAQEF"+
        "AQMBAQLgZlWZVgERAwIAAAAAAAMENkgAAAMCAAAAAAADBDZIAAADAgAABhEGAREBAQEBAQQBAgEBAQEFAQMBAQLgZlWZVgERAwIAAAAAAAMCAAADAgAAAAAAAwQ2ZwAA"+
        "AwIAADYtKCIaAQIEC0NCT1JFPG8+IAABAgQCADIBAQIEAy0AAQIEByBERUVQADEBAQIEC0NTSU5LPG8+IAABAgQCADABAQIEA1gAAQIEAgAvAQECBAtDQk9SRTxvPiAA"+
        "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"+
        "CUVOR0RBVEEAAnYWBAEAAQI+UQAAAAADJjBiODRmNWFmLWJmZTQtNDgyNS1iMTk1LTNkZDM1NzkzODg3NgD/AAD//wADAgAMAQH/AwICgf5WAPADaGEApwFmYwMJUkVU"+
        "REFUQQAC4BwFdaMBA2KAY6AX2AEBAWKABKAX4AEBAXYWBAEAAQI+TwAAAAADJjAwNjNhNjkzLWVjN2UtNDk5Yy1hZjdkLTZjM2ExNTQ5N2U2MAD/AAD//wADAgAMAQH/"+
        "AwICQVYA8ANhAKcBZmMDCUVOR0RBVEEAAnYWBAEAAQI7TQAAAAADJmQ1YjY0ZWNjLTA5MzAtNGU5My04MDE0LTgzMzVmMTY1YTU0YwD/AAD//wADAgAMAQH/AwICQVYA"+
        "8ANhAKcBZmMDCUVOR0RBVEEAAnYWBAEAAQI7SwAAAAADJjIzODg5MzRlLWFmOGItNGZjMy05YzJlLTExMjZkNzIyZjM5ZQD/AAD//wADAgAMAQH/AwICgf9WAPADYQCn"+
        "AWZjAwlSRVREQVRBAAJ2FgQBAAECO0kAAAAAAyYxYjcxZGMxMS0yN2EyLTQxOTQtOThiMi0wYzI4NzQxOWY3ZWYA/wAA//8AAwIADAEB/wMWFlBBUkFNX19sb29rdXBf"+
        "Y29tcGFyZRZQQVJBTV9fb2JqZWN0X2NvbXBhcmUQUEFSQU1fX2tleV9oYXNoE1BBUkFNX19vYmplY3RfaGFzaAEh4HCKgCD/v/5FIQH/oBe2Q9OcCkQBAQHger4jaP/O"+
        "Qndp4CHGy2rgdUsfa+BnBu0j4FVkkI3/ty0W1uBeNb7YAf/chqmx4DAK/bIBAQHB4DyM/9Ggobf/yJiTm/+R04P74D5PL/rgWMK62wEBAeAY9Z0fASFfYP9hYv///4Fm"+
        "Y4F3gceBeIHIZIF5/2WBev///4F7gXyByYF9ZoF+////gcoWIRkWUEFSQU1fX2xvb2t1cF9jb21wYXJlFlBBUkFNX19vYmplY3RfY29tcGFyZRBQQVJBTV9fa2V5X2hh"+
        "c2gTUEFSQU1fX29iamVjdF9oYXNoASHgcIqAIP+//kUhAf+gF7ZD05wKRAH/o0y0Rv/uKQZHAf/OQndp4CHGy2rgdUsfa8HgPIzgVWSQjQEBAf/chqmx4DAK/bL/s/gY"+
        "0wH/kdOD+/+3LRbW4FjCutvgXjW+2OA+Ty/6/7uSQRr/yJiTmwH/zGI63eAdWsdj4Bj1nR8BIWZn/2hp/4F/gYD/aoGBgcuBgoHM////a4GDgc3/gYRsgYWBhm2BzoHP"+
        "/4HngYeB0BkhFhZQQVJBTV9fbG9va3VwX2NvbXBhcmUWUEFSQU1fX29iamVjdF9jb21wYXJlEFBBUkFNX19rZXlfaGFzaBNQQVJBTV9fb2JqZWN0X2hhc2gBIeBwioAg"+
        "/7/+RSEB/6AXtkPTnApEAQEB4Hq+I2j/zkJ3aeAhxstq4HVLH2vB4DyM4FVkkI0B4F41vtgB/9yGqbHgMAr9sgEB4Bj1nR//ty0W1v/RoKG3/8iYk5v/kdOD++A+Ty/6"+
        "4FjCutsBAQHgbHnxIAEhbW7/b3D///+BZ3GBiIHRgYmB0v+Biv9ygYv//4HTc4GMgdSBjXSBjv///4IAFiEGFlBBUkFNX19sb29rdXBfY29tcGFyZRZQQVJBTV9fb2Jq"+
        "ZWN0X2NvbXBhcmUQUEFSQU1fX2tleV9oYXNoE1BBUkFNX19vYmplY3RfaGFzaAERAf+//kUhAQH/1xOltMHgPIwBAQEBAeBYwrrb/6xHDtwBAQEBEf90//91gY//////"+
        "/4GQgZH///8GEQQWUEFSQU1fX2xvb2t1cF9jb21wYXJlFlBBUkFNX19vYmplY3RfY29tcGFyZRBQQVJBTV9fa2V5X2hhc2gTUEFSQU1fX29iamVjdF9oYXNoAREBAQEB"+
        "Ac4PlSUBAQEBAeBYwrrbAQHgb9gbbgEBEf//////df//////gZL//3b/BBEEFlBBUkFNX19sb29rdXBfY29tcGFyZRZQQVJBTV9fb2JqZWN0X2NvbXBhcmUQUEFSQU1f"+
        "X2tleV9oYXNoE1BBUkFNX19vYmplY3RfaGFzaAERAQEBAQEB1Rn4Bv/nATS3AQEBAQEB/4U4rm4BARH///////92d////////3j/BBECFlBBUkFNX19sb29rdXBfY29t"+
        "cGFyZRZQQVJBTV9fb2JqZWN0X2NvbXBhcmUQUEFSQU1fX2tleV9oYXNoE1BBUkFNX19vYmplY3RfaGFzaAERAf/IpkchAQEBAQEBAQEBAQEBAQEBEf+Bk///////////"+
        "////////AhECFlBBUkFNX19sb29rdXBfY29tcGFyZRZQQVJBTV9fb2JqZWN0X2NvbXBhcmUQUEFSQU1fX2tleV9oYXNoE1BBUkFNX19vYmplY3RfaGFzaAERAf/Ipkch"+
        "AQEBAQEBAQEBAQEBAQEBEf+BlP//////////////////AhEBFlBBUkFNX19sb29rdXBfY29tcGFyZRZQQVJBTV9fb2JqZWN0X2NvbXBhcmUQUEFSQU1fX2tleV9oYXNo"+
        "E1BBUkFNX19vYmplY3RfaGFzaAAAAREBFlBBUkFNX19sb29rdXBfY29tcGFyZRZQQVJBTV9fb2JqZWN0X2NvbXBhcmUQUEFSQU1fX2tleV9oYXNoE1BBUkFNX19vYmpl"+
        "Y3RfaGFzaAAAAREBFlBBUkFNX19sb29rdXBfY29tcGFyZRZQQVJBTV9fb2JqZWN0X2NvbXBhcmUQUEFSQU1fX2tleV9oYXNoE1BBUkFNX19vYmplY3RfaGFzaAAAAREB"+
        "FlBBUkFNX19sb29rdXBfY29tcGFyZRZQQVJBTV9fb2JqZWN0X2NvbXBhcmUQUEFSQU1fX2tleV9oYXNoE1BBUkFNX19vYmplY3RfaGFzaAAAAREBFlBBUkFNX19sb29r"+
        "dXBfY29tcGFyZRZQQVJBTV9fb2JqZWN0X2NvbXBhcmUQUEFSQU1fX2tleV9oYXNoE1BBUkFNX19vYmplY3RfaGFzaAAAAREBFlBBUkFNX19sb29rdXBfY29tcGFyZRZQ"+
        "QVJBTV9fb2JqZWN0X2NvbXBhcmUQUEFSQU1fX2tleV9oYXNoE1BBUkFNX19vYmplY3RfaGFzaAAAARESFlBBUkFNX19sb29rdXBfY29tcGFyZRZQQVJBTV9fb2JqZWN0"+
        "X2NvbXBhcmUQUEFSQU1fX2tleV9oYXNoE1BBUkFNX19vYmplY3RfaGFzaAEhAeBThFQB/6cIqALgL5+AvgEB4C4qwSb/ga8VJ//k7FsIAf+1TNpK4F2e0usBAQH/j/NH"+
        "b//jd5twAQHgFxVgk+BqmbSU4B/mjt4BAQHgRUAhuf++HgiVAQH/zGI63cjRLksBASH/geiB6YHq//+B64Hsge3/ge6CPf///4HvgfD//4HxgfKB8////4H0gfX//4H2"+
        "gff/EiEGFlBBUkFNX19sb29rdXBfY29tcGFyZRZQQVJBTV9fb2JqZWN0X2NvbXBhcmUQUEFSQU1fX2tleV9oYXNoE1BBUkFNX19vYmplY3RfaGFzaAERAQHgWGmIggEB"+
        "Af+C+GXGAQEBAeBdntLrAQHgXzy+zv/kwOwPARH//4IO////ghj/////gjn//4FoghkGEQcWUEFSQU1fX2xvb2t1cF9jb21wYXJlFlBBUkFNX19vYmplY3RfY29tcGFy"+
        "ZRBQQVJBTV9fa2V5X2hhc2gTUEFSQU1fX29iamVjdF9oYXNoARH/5MDsDwHgWGmIggEBAf+C+GXGAQEBAeBdntLrAQHgXzy+zv/HbP5vARGCGv+CD////4Ib/////4I6"+
        "//+BaW4HEQcWUEFSQU1fX2xvb2t1cF9jb21wYXJlFlBBUkFNX19vYmplY3RfY29tcGFyZRBQQVJBTV9fa2V5X2hhc2gTUEFSQU1fX29iamVjdF9oYXNoARH/5MDsDwHg"+
        "WGmIggEBAf+C+GXGAQEBAeBdntLrAQHgXzy+zv/HbP5vARGCHP+CEP///4Id/////4I7//+Bam4HEQYWUEFSQU1fX2xvb2t1cF9jb21wYXJlFlBBUkFNX19vYmplY3Rf"+
        "Y29tcGFyZRBQQVJBTV9fa2V5X2hhc2gTUEFSQU1fX29iamVjdF9oYXNoAREBAeBYaYiCAQEB/4L4ZcYBAQEB4F2e0usBAeBfPL7O/+TA7A8BEf//ghH///+CHv////+C"+
        "PP//gWuCHwYRCRZQQVJBTV9fbG9va3VwX2NvbXBhcmUWUEFSQU1fX29iamVjdF9jb21wYXJlEFBBUkFNX19rZXlfaGFzaBNQQVJBTV9fb2JqZWN0X2hhc2gBEf/kwOwP"+
        "AeBYaYiCAeBqmbSUAf+C+GXG4C1fOBYBAQEBAf/MYjrd4F88vs7/jye+XwERgiD/ghL/gfj/giGCIv//////gfmBbIIjCREKFlBBUkFNX19sb29rdXBfY29tcGFyZRZQ"+
        "QVJBTV9fb2JqZWN0X2NvbXBhcmUQUEFSQU1fX2tleV9oYXNoE1BBUkFNX19vYmplY3RfaGFzaAER4HxJxLD/uLi4Hv/kwOwPAQHgVvAx1f+C+GXGAeBuBZJoAQEB1Ser"+
        "jAH/2gZTDsw9DB8BEWxtgiT//26CJf9v////cP+BlXEKEQEWUEFSQU1fX2xvb2t1cF9jb21wYXJlFlBBUkFNX19vYmplY3RfY29tcGFyZRBQQVJBTV9fa2V5X2hhc2gT"+
        "UEFSQU1fX29iamVjdF9oYXNoAAABEQYWUEFSQU1fX2xvb2t1cF9jb21wYXJlFlBBUkFNX19vYmplY3RfY29tcGFyZRBQQVJBTV9fa2V5X2hhc2gTUEFSQU1fX29iamVj"+
        "dF9oYXNoARH/5MDsDwEBAQEB/4L4ZcbgLV84FgEBAQEB/8g4h38B/48nvl8BEYIm//////+CJ4Io//////+Bbf+CKQYRDBZQQVJBTV9fbG9va3VwX2NvbXBhcmUWUEFS"+
        "QU1fX29iamVjdF9jb21wYXJlEFBBUkFNX19rZXlfaGFzaBNQQVJBTV9fb2JqZWN0X2hhc2gBEf/kwOwPAeBRb3pSAeAVAIbk4GiE2uX/gvhlxsqxatfgLV84FgEBzK0g"+
        "KAHgWGmIgv/KTWEu/48nvl8BEYIq/4GW/4FugZeCK4IBgiz//4GY/4ITgZmCLQwRBBZQQVJBTV9fbG9va3VwX2NvbXBhcmUWUEFSQU1fX29iamVjdF9jb21wYXJlEFBB"+
        "UkFNX19rZXlfaGFzaBNQQVJBTV9fb2JqZWN0X2hhc2gBEQEB4FhpiIIBAQH/gvhlxgEBAQEBAQEB/+TA7A8BEf//ghT///+CLv//////////gi8EEQkWUEFSQU1fX2xv"+
        "b2t1cF9jb21wYXJlFlBBUkFNX19vYmplY3RfY29tcGFyZRBQQVJBTV9fa2V5X2hhc2gTUEFSQU1fX29iamVjdF9oYXNoARH/5MDsDwHgUW96UgEB4GiE2uX/gvhlxuAt"+
        "XzgWAQEB4FhpiIIBAf/KTWEu/48nvl8BEYIw/4Ga//+Bm4IxgjL///+CFf//gZyCMwkRAhZQQVJBTV9fbG9va3VwX2NvbXBhcmUWUEFSQU1fX29iamVjdF9jb21wYXJl"+
        "EFBBUkFNX19rZXlfaGFzaBNQQVJBTV9fb2JqZWN0X2hhc2gBEQEB4BawvWIBAQEBAQEBAQEBAQEBARH//4JE/////////////////wIRchZQQVJBTV9fbG9va3VwX2Nv"+
        "bXBhcmUWUEFSQU1fX29iamVjdF9jb21wYXJlEFBBUkFNX19rZXlfaGFzaBNQQVJBTV9fb2JqZWN0X2hhc2gBgQAB/5xODwEBAQH/suWoBcZp/AYB4CD9hQgB4Hqk/woB"+
        "/8gazAwBAf/kwOwP4BIbjRABAQEBAeAtXzgWAQEBAQEB4HX9hB3/yYHYHuAdBiwf4HCKgCABAQEB4BIgJCUB/4GvFScBAf+NjBUq/8/AZSvgWr5wLP+uQsQtAeBVS2wv"+
        "AQEBAQEBAQHgRPJgOP+YdrQ5AQH/m6uyPAEBAQHgNJlUQQEBAQEBAQEB/+i2AkoB4EuMYkwB4BSuLk7gRhleTwH/gsYLUQEB4C/x2VTgKeNSVQEB/5PqoFjgYkZN2AEB"+
        "AQEB/9OcVwj/pyHMYAEBAQH/u7ttZf/XxgpmAeB+zrJoAeAztumBAf/M4AJsAeBz6KpuAeAa8VJwAf/TSf5y/+9Um3PgaQKidP+8hvZ1/9iRk3YB/7cT8ngBAeAl11pq"+
        "AeAhL999/4btfAEBAf+muuaB4FhpiIIBAd10OIUBAQEBAQHgTSgLgeBZdR+NzzRQjsUVOo8B/6eGb5EB4E6PF5MB1Ze/lcDZPJbgdna0l//J+wiY4Ho5ghYB/+qxt5sB"+
        "4FpAqJ0BAQH/3gSXcwEBAQH/gWFTpgHgQ6kPmQEB4Cue+asBAQEBAf/glzixAQH/2yQ0tP+KgENy/8+OCrb/5wE0twHgfLnYuQHgI8KAu+BRHSG8/6Shdb3gHk98vv+/"+
        "NP6/AQEBAQHgPV8RtP+C+GXGAQEBAeBcB8DL/4U4rm4BAQEBAQHYKmDT4CSOCcvgZ7lR1f+7PaXW4HD81tfgZt3A2P+1yqHZAQH/sFed3P+PJ75fAf/kUNgGAeArw47h"+
        "/6VxleIB4HS0M37/n/6R5QHgRwc55//VsTC3/+4P4enVGfgG4F2e0uv/sSMm7AEBAQHgOloZvwHgOeMr8/+5KMwnAQEB2j86ggEB/5XkEvsB/58nl/0B4DFWkP8BgQD/"+
        "gZ3///+B1Wv/bP9t/4Ge//+CNIIC//////+CNf///////26Bn29w/////3H/gfr//4HWgaCBoYGi/4Gj//////////+B14HY//+B2f////9y//////////+BpP+Bb/+B"+
        "2oFw/4Hb//+BpYGm//+B3HP//////3R1/////3aBp/93/3j/ef96/3v/gaiB3YGpgaqB3v+Bq///gaz/ga18//99ghb//4Hf////////ga6B4IGvgXH/gbD/gk//gheC"+
        "NoGxgeGCUP+B4v9+////gj7/////gbL/gbP//4G0//////9///+BtYG2gbeBXP+BXf+BuIHjgbmBuoG7//////+BvII3/////4G9gV7///////+B5IJFgV+BvoFggXKB"+
        "v///gcCCOP+Bc/+BwYHC/4F0gj//gcOBYYHEgWKCQIJG/////4Fj/4Hlgeb///+BZP//gcX/gWX/gcZygQACFlBBUkFNX19sb29rdXBfY29tcGFyZRZQQVJBTV9fb2Jq"+
        "ZWN0X2NvbXBhcmUQUEFSQU1fX2tleV9oYXNoE1BBUkFNX19vYmplY3RfaGFzaAERAQEBAQEBAQEBAQEBAQEB/9mfbS8BEf///////////////////4H7AhEDFlBBUkFN"+
        "X19sb29rdXBfY29tcGFyZRZQQVJBTV9fb2JqZWN0X2NvbXBhcmUQUEFSQU1fX2tleV9oYXNoE1BBUkFNX19vYmplY3RfaGFzaAER4CLNy2ABAQEBAQEBAQEBAQHgdskN"+
        "LQEBARGBdf///////////////4F2//8DEQIcTEFZT1VUX192aWV3X2xvb2t1cF9jb21wYXJlHExBWU9VVF9fdmlld19vYmplY3RfY29tcGFyZRZMQVlPVVRfX3ZpZXdf"+
        "a2V5X2hhc2gZTEFZT1VUX192aWV3X29iamVjdF9oYXNoAREBAQEBAQEBAQEB/6rhTVoBAQEBAQER/////////////4JS//////8CEQCA4AUBUEQAAACgF+cBAQAAoBfV"+
        "BQFQaQAAAKAX3AUBMHaAAAAAAAAAoBffBQEwn0AAAAAAAACgF9oFAVBUAAAAoBfXBQEwn0AAAAAAAACgF9YBAVAoAAAAgOAFAVBEAAAAoBfnAQEAAKAX1QUBMHaAAAAA"+
        "AAAAoBfcBQFQZAAAAKAX3wUBMJ9AAAAAAAAAoBfXBQEwn0AAAAAAAACgF9oFATB2gAAAAAAAAKAX1gEBUCgAAACA4AUBUEQAAACgF+cFAVBpAAAAoBfVBQEwdoAAAAAA"+
        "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"+
        "LTkyYTUtNjE0MjM1MmMwMDdiAP8AAP//AAMCAAwBAf8D/wIC/wCAiQEEAQMMTUFUMF8wMDAwMgCAYQAAAAAAAAACAkFWAPADc3RhAKcBZmMDDkRSSUxMX01FVEhPRAAC"+
        "pmsEAQcDD1BhdGggU2V0dGluZ3MAAw9QYXRoIFNldHRpbmdzAAMNRGVzY3JpcHRpb24AAw1EZXNjcmlwdGlvbgADCU9wdGlvbnMAAwlPcHRpb25zAKFq4AEMg/mgEBCP"+
        "oIP6g/ugEOeD+oP5j6GPtoP6gIAfBAEAAQKAVYEUAAAAAAMmYzNkMmE5OGQtMDRkNS00N2VmLTkyNGYtNzVmODZhMmJlM2ZlAP8AAP//AAMmOWZmZTYxZGEtNjI2My00"+
        "OGFkLTk5NjEtODlkZjgyZGE3MzNjAAwCAv8DBAIAAAEBAAICQVYA8ANzdGEApwFmYwMNTUlMTF9NRVRIT0QAAqZrBAELAwdTdG9jawADB1N0b2NrAAMLVG9sZXJhbmNl"+
        "AAMLVG9sZXJhbmNlAAMPUGF0aCBTZXR0aW5ncwADD1BhdGggU2V0dGluZ3MAAw1EZXNjcmlwdGlvbgADDURlc2NyaXB0aW9uAAMJT3B0aW9ucwADCU9wdGlvbnMAoWrg"+
        "ARKD+Y+mg/qD+Y/Fg/qD+aAQEI+gg/qD+6AQ54P6g/mPoY+2g/qAgAsEAQABAoBVgRMAAAAAAyZjNjA1YWYzNS1kNzQ4LTRjNWQtOTJkMC0xMDk2OGRlYTQwNTEA/wAA"+
        "//8AAyY0NmZmNWU2Ni1kY2VhLTQ2YzktOWQ2YS0xNmI5NTFmY2RiMmEADAIC/wMEAgAAAQEAAgJBVgDwA3N0YQCnAWZjAwxNSUxMX1JPVUdIAAKmawQBCwMHU3RvY2sA"+
        "AwdTdG9jawADC1RvbGVyYW5jZQADC1RvbGVyYW5jZQADD1BhdGggU2V0dGluZ3MAAw9QYXRoIFNldHRpbmdzAAMNRGVzY3JpcHRpb24AAw1EZXNjcmlwdGlvbgADCU9w"+
        "dGlvbnMAAwlPcHRpb25zAKFq4AESg/mPpoP6g/mPxYP6g/mgEBCPoIP6g/ugEOeD+oP5j6GPtoP6gIALBAEAAQKAVYESAAAAAAMmNTUxNTYyMmQtNGY2ZC00ZWM1LWIw"+
        "YjEtMjA5M2ZjNDE4MTAwAP8AAP//AAMmODljYzdiZmEtN2U3Ny00YWVmLWIwYWYtMGM1MWNmNjkyYTFkAAwBAv8DBAIAAAEBAAICQVYA8ANzdGEApwFmYwMSTUlMTF9T"+
        "RU1JX0ZJTklTSAACpmsEAQsDB1N0b2NrAAMHU3RvY2sAAwtUb2xlcmFuY2UAAwtUb2xlcmFuY2UAAw9QYXRoIFNldHRpbmdzAAMPUGF0aCBTZXR0aW5ncwADDURlc2Ny"+
        "aXB0aW9uAAMNRGVzY3JpcHRpb24AAwlPcHRpb25zAAMJT3B0aW9ucwChauABEoP5j6aD+oP5j8WD+oP5oBAQj6CD+oP7oBDng/qD+Y+hj7aD+oCACwQBAAECgFWBEQAA"+
        "AAADJjdiMzk0MTBlLWIwZDYtNGQ2Zi1iYzZlLWI1NmQ4MTYxNDdjMAD/AAD//wADJmY2ZmY3MDQ1LWIyZGMtNDc3MS1hYzQ1LWE2YWY2ZjkzOTZlZgAMAQL/AwQCAAAB"+
        "AQACAv9WAPADc3RhAKcBZmMDDU1JTExfRklOSVNIAAKmawQBCwMHU3RvY2sAAwdTdG9jawADC1RvbGVyYW5jZQADC1RvbGVyYW5jZQADD1BhdGggU2V0dGluZ3MAAw9Q"+
        "YXRoIFNldHRpbmdzAAMNRGVzY3JpcHRpb24AAw1EZXNjcmlwdGlvbgADCU9wdGlvbnMAAwlPcHRpb25zAKFq4AESg/mPpoP6g/mPxYP6g/mgEBCPoIP6g/ugEOeD+oP5"+
        "j6GPtoP6gIALBAEAAQKAVYEQAAAAAAMmMjAwNzkxMDUtNmE2Yi00NGJhLWFmNzAtZDVkY2Q4MGMyOTMyAP8AAP//AAMmNDRlMjk2YmUtNmY1MS00NzA3LTg4ZDItN2Nh"+
        "NjdmNTMyZTNhAAwBAv8DBAIAAAEBAACgI44BAQAAoCOOAQEAAKAjjgEBAACgI44BAQAAoCOOAQEAAKAjjgEBAACgI44BAQAAoCOOAQEAAKAjjgEBAACBEwEBAQcBAQEB"+
        "AQEAawECAw1NSUxMX0ZJTklTSAAAagECAw1taWxsX3BsYW5hcgAAagECAw1taWxsX3BsYW5hcgAAawECAxJNSUxMX1NFTUlfRklOSVNIAABqAQIDDW1pbGxfcGxhbmFy"+
        "AABrAQIDDE1JTExfUk9VR0gAAGsBAgMNTUlMTF9NRVRIT0QAAGoBAgMNbWlsbF9wbGFuYXIAAGoBAgMNbWlsbF9wbGFuYXIAAGsBAgMORFJJTExfTUVUSE9EAACAmgEC"+
        "Aw5EUklMTF9NRVRIT0QAAICZAQIDDWhvbGVfbWFraW5nAABqAQIDDW1pbGxfcGxhbmFyAABrAQIDDW1pbGxfcGxhbmFyAABqAQIDDW1pbGxfcGxhbmFyAABrAQIDCVBS"+
        "T0dSQU0AAICaAQIDCVBST0dSQU0AAICZAQIDDWhvbGVfbWFraW5nAABqAQIDDW1pbGxfcGxhbmFyAABrAQIDCk1DU19NQUlOAACAmgECAwVNQ1MAAICZAQIDDm1pbGxf"+
        "Y29udG91cgAAawECAwtXT1JLUElFQ0UAAGoBAgMNbWlsbF9wbGFuYXIAAGoBAgMNbWlsbF9wbGFuYXIAAGsBAgMLTUNTX0xPQ0FMAACAmgEBAwIAAICZAQEDAgAAagEC"+
        "Aw1taWxsX3BsYW5hcgAAgJoBAgMNUExBTkFSX01JTEwAAKAgGgEBAxJRTV9TUElSQUxfUExBTkFSAABrAQIDDVBMQU5BUl9NSUxMAACAmQECAw1taWxsX3BsYW5hcgAA"+
        "bgEBL6R64UeuFHsvpHrhR64UewBuAQEvpHrhR64Uey+keuFHrhR7AG4BAS+keuFHrhR7L6R64UeuFHsAbgEBL6R64UeuFHsvpHrhR64UewBuAQEvvrhR64UeuC++uFHr"+
        "hR64ACYBAS++uFHrhR64L764UeuFHrgAgUMBAVBOAABQTgAAAG4BAS9wYk3S8an8L3BiTdLxqfwCAkJWAPADc3RoYQCnAWZjAwpNQ1NfTUFJTgAC4BwFdaMBA2KAGT0B"+
        "AQFigFGgF+EBAQGmawQBIQMCAAMGTWFpbgADG01hY2hpbmUgQ29vcmRpbmF0ZSBTeXN0ZW0AAwlEZXRhaWxzAAMJRGV0YWlscwADG01hY2hpbmUgQ29vcmRpbmF0ZSBT"+
        "eXN0ZW0AAxFDbGVhcmFuY2UgUGxhbmUAAxFDbGVhcmFuY2UgUGxhbmUAAwtUb29sIEF4aXMAAwtUb29sIEF4aXMAAwZNYWluAAMKU2V0dGluZ3MAAxNMb3dlciBMaW1p"+
        "dCBQbGFuZQADE0xvd2VyIExpbWl0IFBsYW5lAAMLQXZvaWRhbmNlAAMLQXZvaWRhbmNlAAMdUmVmZXJlbmNlIENvb3JkaW5hdGUgU3lzdGVtAAMdUmVmZXJlbmNlIENv"+
        "b3JkaW5hdGUgU3lzdGVtAAMKU2V0dGluZ3MAAw1EZXNjcmlwdGlvbgADDURlc2NyaXB0aW9uAAMNRGVzY3JpcHRpb24AAw1EZXNjcmlwdGlvbgADCU9wdGlvbnMAAwZT"+
        "YXZlAAMGU2F2ZQADCU9wdGlvbnMAAwlQcmV2aWV3AAMJUHJldmlldwADCVByZXZpZXcAAwlQcmV2aWV3AAMCAKFq4AEwhACEAoP5j6OD+aAQUqAQU4/toBCFg/qD+oP5"+
        "j7SD+oP5oBArg/qEA4QCg/mPtYP6g/mPsI+xj7KPs4P6g/uPooP6hAOEAoP5oBDng/qEA4QCg/mP54P6hAOEAoP5g/qEA4QBah8EAQABAoA/gRgAAQJCAAADJjllNGQ1"+
        "OWQwLTM2ODMtNDE0Ny1iZTUxLTJlM2ZlNTIxOTUzMwD/AAD//wADJjU3MDY4ZTdlLWE1NGQtNDRmNi1hYjk5LWY5NjU2OGNiNzFjOQAMAQL/AwQCAAABAQAAAgL/VgDw"+
        "A3N0YQCnAWZjAwtNQ1NfTE9DQUwAAqZrBAEhAwIAAwZNYWluAAMbTWFjaGluZSBDb29yZGluYXRlIFN5c3RlbQADCURldGFpbHMAAwlEZXRhaWxzAAMbTWFjaGluZSBD"+
        "b29yZGluYXRlIFN5c3RlbQADEUNsZWFyYW5jZSBQbGFuZQADEUNsZWFyYW5jZSBQbGFuZQADC1Rvb2wgQXhpcwADC1Rvb2wgQXhpcwADBk1haW4AAwpTZXR0aW5ncwAD"+
        "E0xvd2VyIExpbWl0IFBsYW5lAAMTTG93ZXIgTGltaXQgUGxhbmUAAwtBdm9pZGFuY2UAAwtBdm9pZGFuY2UAAx1SZWZlcmVuY2UgQ29vcmRpbmF0ZSBTeXN0ZW0AAx1S"+
        "ZWZlcmVuY2UgQ29vcmRpbmF0ZSBTeXN0ZW0AAwpTZXR0aW5ncwADDURlc2NyaXB0aW9uAAMNRGVzY3JpcHRpb24AAw1EZXNjcmlwdGlvbgADDURlc2NyaXB0aW9uAAMJ"+
        "T3B0aW9ucwADBlNhdmUAAwZTYXZlAAMJT3B0aW9ucwADCVByZXZpZXcAAwlQcmV2aWV3AAMJUHJldmlldwADCVByZXZpZXcAAwIAoWrgATCEAIQCg/mPo4P5oBBSoBBT"+
        "j+2gEIWD+oP6g/mPtIP6g/mgECuD+oQDhAKD+Y+1g/qD+Y+wj7GPso+zg/qD+4+ig/qEA4QCg/mgEOeD+oQDhAKD+Y/ng/qEA4QCg/mD+oQDhAFqHwQBAAECQYEaAAAA"+
        "AAMmNzZmYmUyNzQtNWIzNC00MmFkLTlkODAtYTZiNWNlM2MyMTk4AP8AAP//AAMmNDRjZGM1ZWYtZGNmOC00NzU5LTkzMGYtYTMzNTgzYTE0N2JhAAwBAv8DBAIAAAEB"+
        "AAACAj9WAPADc3RhAKcBZmMDC1dPUktQSUVDRQACpmsEAQ0DFFdvcmtwaWVjZSBHZW9tZXRyeQADCU1hY2hpbmUAAwlNYWNoaW5lAAMUV29ya3BpZWNlIEdlb21ldHJ5"+
        "AAMQQ2hlY2sgR2VvbWV0cnkAAxBDaGVjayBHZW9tZXRyeQADCU9mZnNldHMAAwlPZmZzZXRzAAMNRGVzY3JpcHRpb24AAw1EZXNjcmlwdGlvbgADEkxheW91dCBhbmQg"+
        "TGF5ZXIAAxJMYXlvdXQgYW5kIExheWVyAKFq4AEXg/mP+I/6j/uP+YP5oBFHg/qD+oP5j/yD+oP5j/WD+oP5oBDnoBASg/qD+4/ng/pqCwQBAAECPoEZAAECPwAAAyY4"+
        "MjY4NmI1Ni0zYTQ1LTQ2YTQtYmJhMy01NTZlYjFkZWVlZDgA/wAA//8AAyY3NDc4NDA1ZC05YmNmLTQzMmMtODcyMy00NTYxNzc2MzY5ODQADAIC/wMEAgAAAQEAAACg"+
        "Fa4BAQEAgI0BAgEAdQEBAAAAAEZG/////////wIAAAAA////////////AQAAAABFRf////////8CAAAAAP///////////wEAAAAA////////////AQAAAAD/////////"+
        "//8BAP8BgD0BAoCAAAQCAP8BgD4BBICAAQQKSW5hY3RpdmUAgIEBAYCBAQEAgQUBAYEtBRpgAAAAAAAAhpoBAQEHAAAAAAAAAAEHAQEBAQEBgR+ALwGwjZJVL9zfEjCN"+
        "klUv3N8SsH/AAAAAAAAwf8AAAAAAAAAAAAEwrIraB9q8W7CsitoH2rxbsP9AAAAAAAAw/0AAAAAAALD/QAAAAAAAMP9AAAAAAAAwgOh5u1xR3M2wAAAwj379+/fv4AAB"+
        "AC+RUFvirFwEzMAAAC+RUFvirFwEAC+RUFvirFwEAICAgDAEMvJPsBx7MAjRwL5/IKuAr/KipFwy4mQv7lUXTcXGgTANqMwOcUnZMAcBAiTrsbywAri33kB+7y/4Bt5f"+
        "cWacAICKAAAAAACALwMDgCcAAgJBVgDwA2EApwFmYwMKIURSQVdJTkcAAj4BBAEAAP8CAQIC/1YA8ANhAKcBZmMDCCFNT0RFTAACPgEEAgECgI2w/0AAAAAAADD/QAAA"+
        "AAAAsP9AAAAAAAAw/0AAAAAAAIAuAIAuAgACAkEANljAIAMBAgJBVgDwA3MAoQBAAQUCgMEDATYpBAECAkFWAPADfQDMBAAgAQewjZJVL9zfEjCNklUv3N8SsH/AAAAA"+
        "AAAwf8AAAAAAALCr2KLC+t06MKvYosL63To2GgQBAgJBADZBBAEBEf///4AwgHT///+AL4AygDWAM/+ALoAxgDQCAkEANkEEAQABAQECAv9WAPADfXNaAOBAAQWBAQM6"+
        "/6EAQAEFAgIBAswEACABCgEAAAABAAAAADYnBAECAkEANQbAIAMBwEEEAICFgQRQeQAAUHkAADB2gAAAAAAAUHkAAICFAgICAgICAgICAQECCwIJAAAAAQEAAAICQQA1"+
        "B8AgAwHAQQQAgIKBBFB5AABQeQAAMHaAAAAAAABQeQAAgIICAgICAgICAgIBAQILAgkAAAABAQAAAgJBADUIwCADAcBBBACA2IEEL8mZmaAAAAAvyZmZoAAAADB2gAAA"+
        "AAAAUHkAAIDYAgICAgICAgICAQECCwIJAQAAAQAAAAICQQA1DMAgAwHAQQQAgIWBBFB5AABQeQAAMHaAAAAAAABQeQAAgIUCAgICAgICAgIBAQILAgkAAAABAQAAAgKA"+
        "9AA1D8AgAwHAQQQALYEEUCQAAFAkAABQRAAAAS0CAgICAgICAgIBAQILAgkAAQABAAAArTx7Ty/TBJoOL6U5wNHx7f////8AAAAAAAAE7U9NAQEAAAAKAAAAJRMAAM0t"+
        "KGsOAAAAeDY0L1dpbmRvd3MgTlQUAAAAUU1fU1BJUkFMX0xBWU9VVC5wcnQDAAAAAQAAAAAAAAARAAAAAAAAAAAAAAAAAAAAAAAAAOEEAAAJDlVHUzo6T006Ok1ldGEC"+
        "CFVHUzo6Q00gEVVHUzo6Q01fRkVBVFVSRVMzDVVHUzo6Q01fU1RVQgQoVUdTOjpNb2RsOjpOWFBhcmFzb2xpZFZlcnNpb25pbmdTZXJ2aWNlBAhVR1M6OlJNMBNVR1M6"+
        "OkZFQVRVUkVfUEFSTVMCJVVHUzo6U3lzdGVtOjpOYXRpdmVWZXJzaW9uaW5nU2VydmljZQQBFFVHUzo6T006OlJvb3RPYmplY3Q4CbBLpf6RG/Z5Ag1VR1M6OkNNX3Bh"+
        "cnSAyAyYNVD6K1Pv3gEYVUdTOjpPTTo6U2F2ZUF1ZGl0VHJhaWyAyQ1glJwYaqieQQEdVUdTOjpPTTo6U2F2ZUF1ZGl0VHJhaWxFbnRyeYDIDedzX7Gm31D1AxRVR1M6"+
        "OkZFQVRVUkVfUkVDT1JEoBH4DtXc9LdgO0xzARVVR1M6Ok9NOjpPcHRJbnRWYWx1ZYFLD2ieanUBrgLYBBNVR1M6OkNNX1NUVUJfUEFSTVOAyBCa5H4OXwPvCAUoVUdT"+
        "OjpNb2RsOjpOWFBhcmFzb2xpZFZlcnNpb25pbmdTZXJ2aWNlZRFxfRvOL6Bm5gEWVUdTOjpPTTo6VGFnZ2VkT2JqZWN0BgoF5jb2KAvnkAEYVUdTOjpPTTo6U3RvcmFi"+
        "bGVPYmplY3QEC01BrFgFXcwCARhVR1M6Ok9NOjpNZXRob2RpY09iamVjdID/AJPD1GIFXcwCARlVR1M6Ok9NOjpWZXJzaW9uZWRPYmplY3SAxAk9UbAMVlF6OAETVUdT"+
        "OjpPTTo6U3ViT2JqZWN0gP0LHtKJhQVdzAIGD1VHUzo6Uk1fZW50aXR5gMgMMF9ziQObpoIBFVVHUzo6T006Ok9wdEF0dFZhbHVlgSENoSlFuf4a9FcHE1VHUzo6RkVB"+
        "VFVSRV9QQVJNU4DIDQJpKtxWgjxdCCVVR1M6OlN5c3RlbTo6TmF0aXZlVmVyc2lvbmluZ1NlcnZpY2VlDQs1dRCFyJeEAgIYbV9sZWdhY3lJbmFjdGl2ZU1vZHVsZXOB"+
        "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"+
        "b3JhYmxlT2JqZWN0BAdNQaxYBV3MAgEYVUdTOjpPTTo6TWV0aG9kaWNPYmplY3SA/wCTw9RiBV3MAgEZVUdTOjpPTTo6VmVyc2lvbmVkT2JqZWN0gMQFPVGwDFZRejgB"+
        "E1VHUzo6T006OlN1Yk9iamVjdID9Bx7SiYUFXcwCAgICAwEBAQEB7gEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAANgIAAF8CAAACAAAAAQAAAAMAAAAD"+
        "ATFEZXNpZ25jZW50ZXIgMjYwNi42MDAxIC0gRXh0ZXJuYWwgVXNlciBGdW5jdGlvbgAVQ29kZXhTYW5kYm94T2ZmbGluZQBBAAMFAQAEAAQFAgDgaygtzeAcexvMBAIT"+
        "4GsoLc3Fm+xUBAMTBQMAAAID//8A//8AAAD/////AAD/AP//////AAD/AP//AP//AP8BAVDduUQ9WIH12eQ1yMDR8e3//0VYVFJFRlNUUkVBTQMAAABZAAAAAgQAAAAB"+
        "AAAAPQAAAAMAAABEAAAABAAAAEsAAAAGAAAAUgAAAAAAAAABAAAAAAEBAQAAAAABAQEAAAAAAQEBAAAAAAEBAQAAABQAUU1fU1BJUkFMX0xBWU9VVC5wcnQ8P3htbCB2"+
        "ZXJzaW9uPSIxLjAiIGVuY29kaW5nPSJVVEYtOCI/PgoKPGZvbGRlckNvbnRlbnRzPgo8Zm9sZGVyUHJvcGVydGllcyBsb2NhdGlvbj0icGFydC9hdHRycyIgdW5tYXBw"+
        "ZWRMb2NhdGlvbj0icGFydC9hdHRycyI+PGNyZWF0ZVRpbWU+MjAyNi0xMi0yMFQxOTozNDozNzwvY3JlYXRlVGltZT48bW9kaWZ5VGltZT4yMDI2LTEyLTIwVDE5OjM0"+
        "OjM3PC9tb2RpZnlUaW1lPjwvZm9sZGVyUHJvcGVydGllcz4KPC9mb2xkZXJDb250ZW50cz4KPD94bWwgdmVyc2lvbj0iMS4wIiBlbmNvZGluZz0iVVRGLTgiPz4KCjxV"+
        "Z0F0dHJpYnV0ZXMgdmVyc2lvbj0iNCIgeG1sbnM6eHNpPSJodHRwOi8vd3d3LnczLm9yZy8yMDAxL1hNTFNjaGVtYS1pbnN0YW5jZSI+PEF0dHJpYnV0ZSBvd25lcj0i"+
        "cGFydCIgcGRtQmFzZWQ9ImZhbHNlIiB0aXRsZT0iTlhfTWF0ZXJpYWxNaXNzaW5nQXNzaWdubWVudHMiIHV0Zjh0aXRsZT0iTlhfTWF0ZXJpYWxNaXNzaW5nQXNzaWdu"+
        "bWVudHMiIHV0Zjh2YWx1ZT0iRkFMU0UiIHZhbHVlPSJGQUxTRSIgdmVyc2lvbj0iMyIgeHNpOnR5cGU9IlN0cmluZ0F0dHJpYnV0ZVR5cGUiLz48QXR0cmlidXRlIG93"+
        "bmVyPSJwYXJ0IiBwZG1CYXNlZD0iZmFsc2UiIHRpdGxlPSJOWF9NYXRlcmlhbE11bHRpcGxlQXNzaWduZWQiIHV0Zjh0aXRsZT0iTlhfTWF0ZXJpYWxNdWx0aXBsZUFz"+
        "c2lnbmVkIiB1dGY4dmFsdWU9IkZBTFNFIiB2YWx1ZT0iRkFMU0UiIHZlcnNpb249IjMiIHhzaTp0eXBlPSJTdHJpbmdBdHRyaWJ1dGVUeXBlIi8+CjwvVWdBdHRyaWJ1"+
        "dGVzPgoBGAAAACMAZTRkOWI3YzM2NjkxMWYwMTQ1ZTE4ZjRjN2IzNWE4OTM6T24jADY4YjQ5NDA2YTA2NTQyYmMwNzQ1ODRkNmZiN2UxMjc4Ok9uIwBjNjhmOTI2MTVl"+
        "MzU5NDY4ODFiM2Y4ODRhZmUxZGNjNzpPbiMAMTk0MGFhMjhkMzc5OGViZGFhOGE2ZDY0Mzg1NDAzZDc6T24jADM2MTAxYmI0NjJkMGZhMTdmZWY2NTMyZWZlNTNkNjY4"+
        "Ok9uIwAyZDlmNDQ0NDIzMGZhY2Y5YjRlYWM1NzI0ODAzNDA4NjpPbiMAMDljYjJmYWQ2ZTZiZTcxNDU2ZWJiM2ViNzRmZTgwYjY6T24jADc0MzVjNjJiYmJlMDc3YjFl"+
        "NzQ3ZTc4MWE4NDQ5MzU0Ok9uIwBmMDFiNDZhZTM3ZWQ2ZjJkZTRiYWY0OTZkMGRmZTY5ZjpPbiMAYjE4ZDYxMWIzZThlY2I5YWU3NWU3NWUwMWNlYjAxMWI6T24jADZl"+
        "ZDdjYzkyOTIyOTUzNjI1OWZiZjhkNTk1OTI1NWZmOk9uIwBhYWYyOTBjZDQ5ZmU0MTg4MTMxYjgyZGVkNmFjN2UzMjpPbiMANTU1NzhmYjg1OWI2ZGM2Mjc2MmVkNzFm"+
        "ODAzMjUyYmI6T24jADM0NjM1ZjcwOWE5Y2Q4NzgzMjc4ZmQwZGM3NDQ2NzlkOk9uIwAwYTMyMjk5YTUyMmZmNWZhMDZhYjAyNjlmOWRhZTk1YTpPbiMAMjk5NmEzODA5"+
        "YjA5ZjNiYTk0ZDk1NzA5YzMxNTdjZGE6T24jAGQ2NzhlMjJiMzY3YWMyOTg0NjFmNzk3MjBhZTQ3NWJmOk9uIwA0NDExNTk4MjNhN2I5NTY2NDA2Y2MwMjRkZjM5NjY3"+
        "MDpPbiMAOGMwYmI0Y2E5ZGIxZTAzNmJlOWU2OGU2NmRhM2VhNjY6T24jADY4ZGY2Y2VkMWVjODM4ZTcwZTc1MmI1NDBmMDliYjA0Ok9uIwBjNjE2ZDA5MDUyOTljNzU5"+
        "NGIwOGZlMmQ1N2IyNmYxMzpPbiMAMDIzNjk4Mjk5YzFmYTE5NDYwOTM2ZGE1NjVhMTQ5ZmE6T24jAGM0MzdiNDNkNzhkNGUwMzQ2YzNmYmJjYzJjN2E5MDNiOk9uIwBj"+
        "N2I5OGRlNGUyMDYzZWQyYTg2YjM5ZjVkNjNmZGE0NTpPboUeoIdGT09URVIBAAAAJwAAAC9Sb290L1VHX1BBUlQvTGFzdFNhdmVkVG9nZ2xlSW5mb1N0cmVhbYUPAQAA"+
        "AAAAgQMAAAAAAADXky6L";
}
#endif

#if !SPIRAL_MODULE
internal static class SPPayload {
    internal const string Hash="EC0AA1969BADD47198F98AD58833E715E1AAFA5C94689890975A840CAC36A35A";
    internal const string Data=
        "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"+
        "9wDfAAYAnQLfAAYANQMaAwYAlAPfAAYA6gMaAwoAtgWrBQoAxAWrBQoA5gWrBSsA7wUAAAoA9AWrBQoABAakBQoADAakBQoAMgakBQ4AdQZrBkMAfgYAABIAvwYaAxYA"+
        "2gakBQoAAgerBQoABgerBQoAIQerBQoAQgerBQoAWQerBQoAbQerBQoAjAerBQoAoAerBQoAsQerBQoAwAerBQoABQirBQoAvgirBQoAywirBQYAsgmmCQYA0QvfAAYA"+
        "wAzfAAYAzQzfAAYAaw3fAAYAVw44DgYAgxDfAAYABxHnEAYAJxHnEAYAURE4DgYAZxE4DgYAchHfAAYAfBHfAAYAnhHfAAYApRHfAAYAARLfAAYADhIaAwYAIBLfAAYA"+
        "JhIaAwYANxLnEBcAUhIAAAYAiRLfAAYAoxLfAB8AvhIAAOMAUhIAAAYADxMaAwYAQxPfAAYAHhTfAAYAKhTfABYAQBSkBQoAVRSrBQoAdxSrBQoAoBSrBQoA0hSrBQoA"+
        "5BSkBQoABhWkBQoAMBWkBQ4AaRVrBg4AgBVrBhYAnhXJBgoAshWkBQoAuBWkBQ4AHBZrBgYAShbfAA4AYRZrBg4AfxZrBgoAvBakBQoAwRakBQoAIAWkBT8BxxYAAAoA"+
        "4hakBQ4A7xZrBksAUhIAAAYAPxffAAoAVxerBQoAgBerBQoAkRerBQoAqBerBQoAyBerBQoA3xerBXMBABgAAAoAKRirBQoARRirBQoAXhirBQoAihirBWcAbxkAAGcA"+
        "uxkAAGsA+hkAAAoALBqkBW8ATBoAAAoAZxqkBWcAbBsAAAoAjRurBXMAABgAAAoANxyrBQoApByrBbMBABgAAAoA0xyrBQoA4BykBQoA9RyrBQoACh2rBQoALh2rBQoA"+
        "sB2rBQoA2x2rBdMBABgAAAoAAh6rBcsBOh4AAAoAlR6rBeMBvB4AAAoA9R6rBQoAGh+rBQoAIx+rBQoARB+rBfcBWR8AAHsAABgAAHsAHyAAAAoAhyCrBQoAlyCkBQsC"+
        "oCAAAAoA1yCrBQ4A7iBrBg4ABiFrBg4AKiFrBh8CRyEAAB8CZCEAAB8C4BwAAB8CrCEAAB8C1yEAAB8C6iEAAB8CCCIAAB8CpAEAAB8CaSIAAB8CgyIAAAoAvSKrBQoA"+
        "MCOrBQoAkyOrBQoAuCOrBQoA4SOrBQoAQiSrBQoAnSSrBRYAFiWkBQoAGSakBQoALCakBWsCTiYAAGsCWSYAAAoAhSarBf8AcwwAAAYA/CbfAAoAOiekBYcCQScAAAYA"+
        "WSffAAYAYic4DgYAlyffAAYAyye2JwYA7CffAAYAISjfAAYAJijfAAYASig4DgYAbyi2JwYAIynfAA4APClrBgoAWSmrBQoAcymrBQoArymkBRYA2SmkBbcCMioAAAoA"+
        "ayqkBc8CdCoAABcCwyoAAAYA1iqmCQYA6CrfAAAAAAABAAAAAAABAAEACAEQABoAAAAFAAEAAQAAARAAHgAAAAkAAwANAAAAEAAoAAAACQAIAA4ACAEQADEAAAAFACwA"+
        "FAAAARAAOAAAAAkAMAAXAAAAEAA/AAAACQA5ACEACAEQAEcAAAAFAEIAJQAAARAATQAAAAkARQAoAAMAEABUAAAACQBQADIAAAEQAFkAAAAJAFIANAAAARAAYAAAAAkA"+
        "aQBTAAABEABsAAAACQBsAFUAgAEQAHQAAAAJAHYAZwCAARAAfgAAAAkAeABpAAAAEACHAAAACQB4AHIAAAEQAJAAAAAJAH4AcwAAARAAlgAAAAkAjQCRAAABEACeAAAA"+
        "CQCRAJcAAwEAAKUAAAANALcA1wALARAAsAAAAAUAtwDbAAsBEACzAAAABQC5ANwACwEQALgAAAAFAL0A3QALARAAvQAAAAUAxgDdAAEAEADFAAAACQDKAN0AAwEQANgR"+
        "AAAJAMwA6wADARAA2BEAAAkAzQDtAAMBEABWEwAACQDQAO8AAwEQAH8TAAAJANMA8QADARAAqxMAAAkA1gDzAAMBEADPEwAACQDYAPUAAwEQAOITAAAJANoA9gADARAA"+
        "OiAAAAkA3AD4AAMBEAA6IAAACQDjAPoAAwEQAIUoAAAJAOQA/QADARAAqSgAAAkA6AD/AAMBEADYEQAACQDqAAEBAwEQAA8qAAAJAOsAAgEGAAkBCgAGAAsBCgAGAHUB"+
        "CgAGAHwBCgAGAIQBCgAGAIsBCgAGAI8BQQAGAJQBCgAGAJYBCgAGAJsBCgAGAKEBCgAGAKQBCgAGAKkBCgAGALABCgAGALUBCgAGALoBCgAGAMEBCgAGAMUBCgAGAMsB"+
        "CgAGANIBCgAGANgBCgAGANwBCgAGAN8BSAAGAOQBSAAGAOoBQQAGAPEBQQAGAPgBQQAGAAQCQQAGABMCQQAGAB8CSwAGACQCCgAGAC8CCgAGADoCCgAGAFwCCgAGAGAC"+
        "CgAGAGkCCgAGAHECCgAGAHsCUwAGAIACUwAGAIoCQQAGAJACQQAGAJYCQQAGAKgCVwAGAOYCawAGAOgCawAGAOoCawAGAOwCCgABAPcCfgABAPkCSAABAP0CSAABAAID"+
        "gwABAAQDgwAGAAYDCgAGAAkDCgAGAAwDCgAGAA8DCgAGAGMDvgAGAGkDgwAGAG8DawAGAHEDawAGAOoCawAGAOYCCgAGAOgCCgAGAHMDCgAGAHUDSAAGAIwDawAGAI4D"+
        "awAGAJADSAABAKIDgwABAKQDSAABAKcDSAABAKoDCgABAK0DCgAGALADCgAGALIDCgAGALYDawABALsDAgEBAL0DBgEBAMIDBgEGAOYCSAAGAOgCSABRgBoECgAGAB4E"+
        "SwAGAI4DdQEGAHUDSAAGACAESAAGACgESAAGADMESAAGADsESAAGAEMEeQEGAOQBawAGAEUEawAGAEsEgQEGAFAECgAGAFcECgAGAGIECgAGAHAESAABAHYECgABAHwE"+
        "SAAGAIsESAABAJMESAAGAK0EawAGAOMEawAGAOwEuAEGAL4FSgIGANMFTgIGANcFQQBWgP4FYQIGAG8D2gQGAAkB3gQGAAsB3gQGABUG3gQGABcGCgAGAB0GCgAGAEwG"+
        "CgAGAFYGSAARAOoVShNTgPIGYQJTgPcGYQIGACsGuAEGABUGCgAGALUBCgAGAHUDFwkGANIHQQAGANgHCgBRgOQHCgAGADIGLwkGAPEHSgIGAPkHSgIGAAAISgIGAAUI"+
        "MwkGAAoINwkGABAIOwkGAPIGYQIGAFMDCgAGABUIPwkGAG0IkQkGAHcIQQABAAgJYQIBAA4JYQJRgDQJYQIGAI4DdQEGABcGkQkGAHcIQQBRgHEDYQJRgFIJYQJRgFQJ"+
        "LgoxAGAJNgoRABMLSAARABcLSAARAB0LSAARACILSAABACkLLwkBAC4LFgsBADYLQQABAD0LQQADAEQLGgsBAE4LHgsBAFQLNwkBAFoLSwABAGALGgsBAGkLJgsBAGwL"+
        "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"+
        "DQFkC4EAURbWE4kAcRbeE4kAjxbjE7QA5hJPAIEAnRboE4EArhbyE3kC0Bb6E3kC5xYAFDEC9hYGFKEC/xYMFLQA8xJRDTQALxRnAWEADhdJEjkCGBd9FKQAXRKGFMwA"+
        "axJRDaECJBeYFMwAgBJPAKEAMxc5AHkBUBfKFKEAZBfTFLkCcRc5AMECmBfaFMkCsBfgFNECvBfmFNkC8RfsFOEC8RfyFNkCBhhPALkCGBhPALEAOhgDFfkCBRMkALkA"+
        "BRMkALkAaxgJFcEAdBgVFcEAoBgbFQkDBRNfAMEAuRgbFcEA0BhfADkC5RghFcEA9BhPAMEAFxkqFcEAKhkqFcEAQBkqFcEAWBkqFckAexk3FckAihk9FckAnBkkAMkA"+
        "qRk9FckAzRlCFckA4hk9FdEACRpUFdEAGxokANEAMhpaFSkDQRpgFSkDFxW1EtkAWBpvFdkAbRp1FdkAfxp8FdkAnhp8FdkAuhp8FdkA1xp8FckA8RpPAMkABhskAMkA"+
        "FBskAMkAIxs9FckANxsVFckAUxs9FckAfhuBFUkDnRuHFTkDshu1EnQADQFrDeEAwhudFeEA0xsVFeEA4xsVFeEA9BsVFeEACBwVFeEAHhwVFVEASxyjFVkDZhypFcEC"+
        "gRw5AHkBlhyxFdkCshy3FWEDwhy9FXED6hzDFXkD6hxgFYEDHB3JFdkCPh3PFdkCTh3VFdkCZB1fAIkDeR1PAIkDjh1PAKkAnx0kAJkDvh0VFYkDzB0VFYkD6B3aFaED"+
        "+R3gFYkDJR7mFZEDSB7sFZEDWR4VFZEDdB49FakAiB7yFYkDqh73FcEDzR79FcED4R49FakACB8DFtkDMx8JFuEDUB8PFukDZx8WFukDdB9PAIkDhR8VFYEDlB8cFtkA"+
        "pR98FdkAvB98FcEA1B8qFdkA7R8hFgkCAiAhFvEAKCBXFtQA1QNfANQAFgRrDdQAdxJdDWEBgiCJDNQAXQNEABEEriAGFxEEvyAPFxEE5SA5ALQABRNRDTEC9SApFykE"+
        "/iAvFzECDSE2FzEEFiEvF2ECYAk2CmECHiFDCjECMSE8FzkEOiG0CUEEUSEKAEEEVyEKAEEEXiFhAkEEMRBCF0EEcCFHF0EEeiFBAEEEhSFBAEEEkSFBADkEnCFMF9QA"+
        "XRI7DdwAaxJRDVkEuSECAVkEwiECAVkEzCEKAFkE4CFeF1kE9wxjFzkE9SFoF3EEFiICAXEEHCICAXEEMg8CAXEELCICAXEEOiICAXEEQyICAXEETiIKAHEEWSIKAHEE"+
        "YyIKAHEEzCEKAHEE4CFeF3EE9wxjF3EEcRZxF3EEWgt2FzkEbyJ7F4kEFiICAYkEHCICAYkEMg8CAYkELCICAYkEOiICAYkEQyICAYkETiIKAIkEWSIKAIkEzCEKAIkE"+
        "4CFeF4kE9wxjF4kEcRZxF4kEWgt2FzkEkiKEF9wAgBJPADkEpyK0CfkAsyKODPkAxyLLF/kA1CLRF7kC2yKODLkC6iLjC7kC/iLZF/kADiPeF/kAFSNfAPkARyPvF/kA"+
        "XiNnAfkAbSP7F/kBgiMMGPkBiiMRGPkApCMfGPkAyyMlGPkA8SMrGKEEBCQxGKEEESQ3GKEEHiQ9GKEELSTjC6EEViRDGPkAYiRLGKkEdSQxGKkEgyTZF6kEkSQ3GKkE"+
        "qCRSGLEEtiTZF/kAziRZGPkA4CRgGDkC9SSDGPkAACXLF/kAbSOMGJEEDiXLF8kElRJEAPkAJiWVGLkCOSUkAPkARyOeGPkASSWsGPkAWSW1GPkAayW+GKEEeiW1EqEE"+
        "hyXHGLEEkyUkAKkEqyW1EqkEuSVgFakExSXRGKkE0yUkAAkBDQFEAAkB4SUYGXkBrBEfGQkB7CUYGREAYwE5ADkC8yVNGTkC/yVVGTkCDiaDGNEEISZuGdEEOyZ0GdkE"+
        "RSZ6GdEEaCZ/GVEAdCaJGfEElCZEAPkBqiZPAFEAuCaQGdEExyaYGVEA1iaQGfkB5yagGdEE8SaYGQEFDQGmGdQADQFEABEEDyfUGREESCfvGREESCf5GeQADQEXDOwA"+
        "DQEXDOQAuQxWDuwAuQxWDiEFDQGODPQADQFEAPwADQFEAAQBDQFEAAwBDQFEABQBDQFEACkFoydQGnkBrBFUGhwB5hJPABwBBRNRDfwAdxKgDgQBdxKgDgQBtRJWDvwA"+
        "tRJWDvwAryeaDhwBDQFrDTEF1yd6GnEBYwGAGiQBDQFEACQBFgRrDQwBtRJWDgwBdxKgDgQB/CeaDiQBdxJdDRQBFgRrDfQAdxKgDmECCCjkCgkBDQFnAQkBFChfAHkB"+
        "HiGxFfQAtRJWDvwA/CeaDgwB/CeaDiQBXRI7DSwBaxJRDSwBgBJPAPQAXQNEAEEFOCi+GlEFUijHGnkBWShfAHkBjwE5AHkBQhbzGnEBfCj5GjQBuQygDjwBFgRrDTQB"+
        "DQEXDDwBDQFEADwB0BHJDIwA0BHJDDwBdxJdDWECCCjbG2EClhxDCmEC1yjgG1EF3yjkG/QA/CeaDlEF7ijkClEFRwb2G1EF+yj/G1EFBikGHFEFESkNHGEFJikRHFEF"+
        "MCkWHBQBXRI7DUQBaxJRDUQBgBJPABQBXQNEADECQSkyHGkFSCk4HNEEZCk8HHEFfylCHHkFjylIHNEEoylPANEEvSlpHIEFyAJEAIEFzymODIkF5SlfAGkF8ymMCykB"+
        "uQxEAGkFACqMC2kFXCqSHCkBDQEXDJkFeiq9HNEEiCpPAFEAoCrLHGkFsSqODCkEuyovFykEyyroHLEF3yoEHbkF8CoKHbEFASsQHQ0ASAFsAQ4AsAFkAg4A2AFpBQ4A"+
        "3AGOBQ0A+AEmCQ4ANALhCQ4ARAIGCg4ASAIbCgkATAIxCg4AKAM+DC4AGwAWHS4AIwAfHUMD2wB9DGMD2wB9DIMD2wB9DKMD2wB9DMMD2wB9DOMD2wB9DAME2wB9DCME"+
        "2wB9DEME2wB9DGME2wB9DIME2wB9DKME2wB9DMME2wB9DMAM2wB9DKEO2wB9DCQyEwB9DJMMqQyyDNwMGA0fDSUNLA1xDcEN0Q3aDfAN/A0EDhAOJQ5eDmUOrQ7xDgkP"+
        "Gg8hD1APXg9jD4cPtw/GD+cPDRBOEGYQcRB+EJcQohCrENUQDREpEUYRThFfEaYRzxFcEpISxBLjEi0TdRO9ExoUoBT4FA8VLxVIFWUVkBUmFmMWghaQFrYWvRbLFtsW"+
        "FRckF40X5xcCGBcYZxjXGCUZXRmvGdoZExpjGm4ajxqaGqAarBrOGuca7hoGGygbXRvsGyIcTxxvHHccfRyiHMMc0RzxHAIAAQAEAAMACQAHAAsACAAAAGwBPQAAAHEB"+
        "PQAAAMgCYwAAAM0CYwAAANkCPQAAAN8CZwAAABAEZwAAAJ8FRQICAAUAAwACAAYABQACAA4ABwACAA8ACQACABAACwACABEADQACACsADwACADQAEQB1J4AniifCDOEM"+
        "6QwwDUUNVg1jDekNRQ5qDnwOkQ77DgIPvQ/JEAcRwBE7EkISihLXElcTbhOQFGwWVhcDGgsaKRowGjcaPhpKGlwaiBqkGkwbVhsbHEQBLwFlCQEAAAExAX0JAQBEATMB"+
        "hwkBAAQBNQGXCQEABAE3AcAJAQAEATkBzwkBAAQBOwHPCQEAAAE9AeUJAQAAAT8B8gkBAAABQQEBCgEAAAFDAQ4KAQAAAUUBIAoBAAABRwEwCgEAAAFJAUMKAQAAAUsB"+
        "UAoBAAQBTQFZCgEAAAFPAWMKAQAAAVEBaQoBAAABUwFzCgIABAFVAYEKAgAAAVcBjQoCAAABWQGeCgIAAAFbAagKAgAAAV0BtQoCAAABXwHCCgIAAAFhAc8KAgAAAWMB"+
        "2QoCAAABZQHpCgIAAAFnAfUKAgAEAWkB/goDAAABkwFkKAEABAG7AU8NAQAEgAAAAAAAAAAAAAAAAAAAAABFEQAABAAAAAAAAAAAAAAAAQDWAAAAAAAuCgAAAAAAAAAA"+
        "AAAAAKQFAAAAAC4KpAYAAAAAAAAAAAAAawYAAAAABAAAAAAAAAAAAAAAAQCzBgAAAAAuCgAAAAAAAAAAAAAAAMkGAAAAAAoACQAUABMAFQATABYAEwAXABMAGAATABoA"+
        "BgAbAAsAHAALAB0ACwAeAAsAHwALACAACwAhABEAIgASACMAEwAkABMAJQAZACYAGQA1ABMNAAAAPE1vZHVsZT4AUU1TcGlyYWwxMTQuZGxsAFNQVgBTUFJldHJhY3QA"+
        "U1BDb25maWcAU1BFZGdlAFNQVHJlZQBTUFNoYXBlAFNQQ3V0AFNQR3JpZABQYWlyAFNQUGxhbgBTUEdyb3VwTm9kZQBTUEZyYW1lAFNQT3B0aW9ucwBTUE5hdGl2ZQBT"+
        "UE1vdGlvbgBTUEpvYgBTUFN0YXRlAFNQRm9ybQBEaWFsb2dQcm9jAFBUAFJlY3QASXRlbQBNb25pdG9yAE5YX1NwaXJhbF9Qb2NrZXQAbXNjb3JsaWIAU3lzdGVtAFZh"+
        "bHVlVHlwZQBPYmplY3QATXVsdGljYXN0RGVsZWdhdGUAWABZAC5jdG9yAG9wX0FkZGl0aW9uAG9wX1N1YnRyYWN0aW9uAG9wX011bHRpcGx5AGdldF9MZW4yAGdldF9M"+
        "ZW4AVW5pdABMZWZ0AERvdABDcm9zcwBSYXkAVG9TdHJpbmcATGVuMgBMZW4AUmFkaXVzAERlZ3JlZXMASGVpZ2h0AEdhcABUcmltAEQAU3RlcABEZXB0aABEegBTaWRl"+
        "AEJvdHRvbQBTYWZlAEZlZWQAUGx1bmdlAFJwbQBCbGVuZABFbnRyeVIAQW5nbGUAUnVuAEF6AE1vZGUARW50cnkATmF0aXZlAElud2FyZABQcm9ncmVzc2l2ZQBBcmND"+
        "ZW50ZXJTdGFydABMaW5lYXJIZWxpeABIb2xlAEZyZWVSYWRpdXMAQXJjRGVncmVlcwBTdGFydEdhcABnZXRfT3BlbgBnZXRfQ2VudGVySGVsaXgAQWlyAEFwcHJvYWNo"+
        "AFJldHJhY3QARGVwYXJ0dXJlAEV4aXQARmluYWxFeGl0AENsaW1iAEZpeGVkAEZpbmlzaABOdWxsYWJsZWAxAFBpY2sAZ2V0X0xpbWl0AGdldF9MZXZlbHMAQ2hlY2sA"+
        "T3BlbgBDZW50ZXJIZWxpeABMaW1pdABMZXZlbHMAQQBCAFYASW52AEQyAEhpdABFAGxvdwBoaWdoAGwAcgBYMABYMQBZMABZMQBJbmNsdWRlAFN5c3RlbS5Db2xsZWN0"+
        "aW9ucy5HZW5lcmljAExpc3RgMQBCb3VuZABCZXN0AERpc3QASW5zaWRlAENsZWFyYW5jZQBDbGVhcgBMb29wcwBFZGdlcwBPAFUAUgBLaW5kAEJveABSZWN0RGlzdABB"+
        "cmVhAFAAQwBEaXIAQWN0aW9uYDEAV2FsawB0AG54AG55AHgwAHkwAGgATWF4AFBlYWsAZgBwcmV2AHF1ZXVlAEF0AFJhbXBTdGFydABnZXRfQ291bnQATm9kZQBSb3V0"+
        "ZQBEaWN0aW9uYXJ5YDIATGluawBPbkVkZ2UAUGF0aHMATWlzc2VkAENvdW50AEFkZABUYXUAUwBTcGlyYWxzAENvbm5lY3RvcnMAUmVwYWlycwBMaW1pdGVkAFEAU3Rh"+
        "cnQAR3JpZABNYXJnaW4AUGxhbkxlbmd0aABFZmZlY3RpdmVTdGVwAFJpbmdzAGd1YXJkAHNlbnNlAGdldF9IZXJlAExvb3BFbmQAd2FsbFN0YXJ0AFRhbmdlbnQATGVh"+
        "ZE91dABIZWxpeENlbnRlcgBSZXZlcnNlU3BpcmFsAEZpdHNBdABQcm9qZWN0AE91dHNpZGVTdGFydABMZWFkRnJvbQBMZWFkAFN0YXJ0T25PcGVuaW5nAEZpdEF0Umlt"+
        "AEhvbGVMZWFkAFNldEVudHJ5AExpbmUAQXJjAFRvAEFyY09LAFRyYWNlAENoZWNrUGF0aABUdXJucwBUcmF2ZWwAQ2lyY2xlAExvY2FsAFJlY3RhbmdsZQBTaW1wbGlm"+
        "eQBSb3VuZABDbG9zZXN0AFJvdGF0ZQBTYW1wbGUATW9ycGgAQmxlbmRMaW5rcwBHZW5lcmFsAEhlcmUATlhPcGVuAE5YT3Blbi5DQU0ATkNHcm91cABHcm91cABPcmll"+
        "bnRHZW9tZXRyeQBNY3MAQ29udGFpbnNTb3VyY2UAQ0FNU2V0dXAAVmlldwBPcGVyYXRpb24AR3VpZGUAUG9pbnQzZABWZWN0b3IzZABaAEZsb29yAEJvZHlUb3AARGVs"+
        "dGEAWFkAQWJzAFBhcnQAUmVzb2x2ZU1jcwBSZWFkAENvcHkAQm91bmRhcnlaAERlZmluZWRQbGFuZXMARmluaXRlAE5YT3Blbi5VRgBVRkNhbWJuZABCb3VuZGFyeURh"+
        "dGEAQm91bmRhcnlQbGFuZQBVc2VGbG9vcgBUb3BvbG9neQBPcGVuaW5nAFN5c3RlbS5Db3JlAEhhc2hTZXRgMQBOWE9wZW4uVXRpbGl0aWVzAFRhZwBSZWFkUm93cwBC"+
        "b3VuZGFyaWVzAE5hbWUARGVmaW5pdGlvbgBVZGUAUGxhbmFyTWlsbGluZ0J1aWxkZXIAVmFsaWQASW5oZXJpdGFibGVUb29sRGVwQnVpbGRlcgBMZW5ndGgASW5oZXJp"+
        "dGFibGVGZWVkQnVpbGRlcgBGZWVkc0J1aWxkZXIAU3BlZWRzAE5jbVBsYW5hckVuZ1JldEJ1aWxkZXIARXhpdEFyYwBOY21DbGVhcmFuY2VCdWlsZGVyAE5jbVBsYW5h"+
        "ckJ1aWxkZXIAQ3V0TGV2ZWxQbGFuYXIAQ2FtUGF0aE1vdGlvblR5cGUASGVsaXgAUmV2b2x1dGlvbnMAQXJjVG9sZXJhbmNlAFByb2dyYW0ATWV0aG9kAEdlb20AVG9v"+
        "bABGcmFtZQBQbGFuAE1vdmVzAFRvb2xWYWwASXNNaWxsAENoZWNrVG9vbABQdXNoAFdhbGxSYW1wAFJvdGF0ZUFib3V0AFR1cm5zRm9yRW50cnkARml4ZWRIZWxpeABC"+
        "dWlsZABPdmVycmlkZVoAUGVyY2VudABMZWdhY3kAUGxhbmFyVmVyc2lvbgBQaXRjaFN3aXRjaABIYXNPcHRpb25zAE91cnMATG9hZABQb3MARW1pdABQYXRoAFNwaW5k"+
        "bGUAQ2FtUGF0aFRvb2xwYXRoRXZlbnRUeXBlAE1ldGFkYXRhAFN0cmlwAERpc2NhcmQAV3JpdGUAVmVyaWZ5AHN0YWdlAHJvbGxiYWNrAFN1bW1hcnkAU2F2ZVBhcmFt"+
        "ZXRlcnMAQXBwbHkAS2V5AFByZXNlbnQATnVtYmVyAEluZGV4AFNhdmUARwBEaWFsb2dTdHlsZQBaZXJvAERpYWxvZ0JveEluZGlyZWN0UGFyYW1XAEVuZERpYWxvZwBD"+
        "cmVhdGVXaW5kb3dFeFcAU2V0V2luZG93VGV4dFcAU3lzdGVtLlRleHQAU3RyaW5nQnVpbGRlcgBHZXRXaW5kb3dUZXh0VwBTZW5kTWVzc2FnZVcAU2VuZFRleHQARW5h"+
        "YmxlV2luZG93AEludmFsaWRhdGVSZWN0AFVwZGF0ZVdpbmRvdwBNb25pdG9yRnJvbVdpbmRvdwBHZXRNb25pdG9ySW5mb1cAQWRqdXN0V2luZG93UmVjdEV4AFNldFdp"+
        "bmRvd1BvcwBGaWxsUmVjdABEcmF3VGV4dFcAR2V0REMAUmVsZWFzZURDAEdldERldmljZUNhcHMAQ3JlYXRlRm9udFcAQ3JlYXRlU29saWRCcnVzaABDcmVhdGVQZW4A"+
        "RGVsZXRlT2JqZWN0AFNlbGVjdE9iamVjdABTZXRUZXh0Q29sb3IAU2V0QmtNb2RlAFNldFBvbHlGaWxsTW9kZQBQb2x5UG9seWdvbgBQb2x5bGluZQBHZXRNb2R1bGVI"+
        "YW5kbGVXAFJnYgBpbmsAbXV0ZWQAYmx1ZQBvcmFuZ2UAcGFydABlZGl0aW5nAGluc2lkZQBsZWdhY3kAU3VibWl0dGVkAGVudHJ5AGZyYW1lAHNoYXBlAGFwcHJvdmVk"+
        "AGN0AHZhbHVlcwBpbmRpY2VzAGdyb3VwcwByZXNvdXJjZXMAb3duZXIAZm9ybQBtb2R1bGUAZm9udABib2xkAHdoaXRlAGZpZWxkAHNjYWxlAHJlYWR5AGZpbmlzaABi"+
        "YWQAaXNzdWUARXhjZXB0aW9uAGZhaWx1cmUAcmVwb3J0AGNhcHRpb24AZGlhZ25vc3RpYwBSZXBvcnQARXJyb3IARm9ybWF0AEFkZFBhcmVudABLZWVwAFB4AFNlbmQA"+
        "U2V0AENoaWxkAExhYmVsAEhlYWQAQnV0dG9uAEZpZWxkAENvbWJvAEluaXQARGlzcGxheUNoaWxkAFNob3dSZXBvcnRCdXR0b24AU3RhdHVzAFN0YWxlAFJlZnJlc2hT"+
        "aGFwZQBOdW0AQ2FsY3VsYXRlAFN0cm9rZQBEcmF3AENvbW1hbmQAUHJvYwBTaG93AEludm9rZQBJQXN5bmNSZXN1bHQAQXN5bmNDYWxsYmFjawBCZWdpbkludm9rZQBF"+
        "bmRJbnZva2UAeAB5AGIAdHlwZQBpZABpbmRleABhY3Rpb24Ac3RhdGUAY2hpbGQAZGMAYXJlYQBkYXRhAGNiAGJvdW5kcwB3b3JrAGZsYWdzAFNDUklQVF9WRVJTSU9O"+
        "AFRpdGxlAE1lc3NhZ2VCb3hXAE1lc3NhZ2UARGV0YWlscwBBY3Rpb24AU2VsZWN0SW5OWABXb3JrAHBvc3R0cAB1ZG9wAHVkb3Bjb3B5AHVkb3BkZWxldGUATWFpbgBH"+
        "ZXRVbmxvYWRPcHRpb24AYQBrAHYAcABlAHIyAGkAagBzAGQAZDIAbG9vcHMAcQBjAGRpcgBmcm9tAHRvbABlbWl0AHRyZWUAc3RlcABkaWFtZXRlcgBzaGlmdABzZWVk"+
        "AGxpbWl0AGxpbmsAegBjbGltYgBzd2VwdAByZWFjaABuAG5leHQAc3BlYwBhcmMAU3lzdGVtLlJ1bnRpbWUuSW50ZXJvcFNlcnZpY2VzAE91dEF0dHJpYnV0ZQBsaWZ0"+
        "AGNlbnRlcgBjdXQAaG9tZQB3aWR0aAB0YXJnZXQAYW5nbGUAcmFkaXVzAG8AY2FwAHR1cm5zAHJhdwBjb250b3VyAGRpc3QAc2V0dXAAdmlldwBzb3VyY2UAZwBvcABy"+
        "b3dzAGJvZGllcwBvbGQAYmxhbmsAdQBsYWJlbABycG0AbmFtZQByZWd1bGFyAGZpbmFsAGxldmVscwBqb2IAeHkAZmVlZABraW5kAGhlbGl4AGRyb3AAc2xvcGUAbGVu"+
        "Z3RoAHBvaW50AGVuZAB0b3AAcGF0aABkaXNjYXJkAGNyZWF0ZWQAZXhpc3RpbmcAZnJvbURpYWxvZwBtYXgAZGxnAHByb2MAYXJnAHdpbgByZXN1bHQAZXgAY2xzAHRl"+
        "eHQAc3R5bGUAdwBwYXIAbW9kAHBhcmFtAHZhbHVlAG1zZwB3cABscABvbgByZWN0AGVyYXNlAGZsYWcAbW9uAG1lbnUAaW5zAGh0AGJydXNoAGVzYwBvcmllbnQAd2Vp"+
        "Z2h0AGl0YWxpYwB1bmRlcgBzdHJpa2UAY2hhcnNldABvdXRwdXQAY2xpcABxdWFsaXR5AHBpdGNoAGZhY2UAcmdiAGNvbG9yAG1vZGUAcHRzAHNpemVzAGNvdW50AGZp"+
        "bGUAdGl0bGUAY29udGVudABwYXJlbnQAd2hlcmUAdXNlclBhcmFtcwBoZWFkAGluaXRpYWwAb3B0cwBQYXJhbUFycmF5QXR0cmlidXRlAGNvbW1hbmQAdmlzaWJsZQBl"+
        "cnJvcgBpdGVtAGNvZGUAb2JqZWN0AG1ldGhvZABjYWxsYmFjawBtZXNzYWdlAHBpY2sAcHJvbXB0AGFyZ3MAU3lzdGVtLlJ1bnRpbWUuQ29tcGlsZXJTZXJ2aWNlcwBD"+
        "b21waWxhdGlvblJlbGF4YXRpb25zQXR0cmlidXRlAFJ1bnRpbWVDb21wYXRpYmlsaXR5QXR0cmlidXRlAFFNU3BpcmFsMTE0AFN0cnVjdExheW91dEF0dHJpYnV0ZQBM"+
        "YXlvdXRLaW5kAE1hdGgAU3FydABJbnZhbGlkT3BlcmF0aW9uRXhjZXB0aW9uAENvcwBTaW4ARG91YmxlAFN0cmluZwBDb25jYXQAQ2VpbGluZwBJc0luZmluaXR5AElz"+
        "TmFOAE1pbgBUb0FycmF5ADw+Y19fRGlzcGxheUNsYXNzMQA8LmN0b3I+Yl9fMABDb21wYXJlVG8AQ29tcGFyaXNvbmAxAENvbXBhcmVyYDEAQ3JlYXRlAEFycmF5AElD"+
        "b21wYXJlcmAxAFNvcnQAQ29tcGlsZXJHZW5lcmF0ZWRBdHRyaWJ1dGUARW51bWVyYXRvcgBHZXRFbnVtZXJhdG9yAGdldF9DdXJyZW50AGdldF9JdGVtAE1vdmVOZXh0"+
        "AElEaXNwb3NhYmxlAERpc3Bvc2UAQXRhbjIASW50MzIAVHJ5R2V0VmFsdWUAc2V0X0l0ZW0AS2V5Q29sbGVjdGlvbgBnZXRfS2V5cwBDb250YWlucwBSZXZlcnNlAGdl"+
        "dF9IYXNWYWx1ZQBHZXRWYWx1ZU9yRGVmYXVsdABnZXRfVmFsdWUASUVudW1lcmFibGVgMQBJbnNlcnRSYW5nZQB0dXJuADxTdGFydE9uT3BlbmluZz5iX18wAEZ1bmNg"+
        "MgBSZW1vdmVSYW5nZQA8PmNfX0Rpc3BsYXlDbGFzczQAPEhvbGVMZWFkPmJfXzMASW5zZXJ0ADw+Y19fRGlzcGxheUNsYXNzNwBvawA8PjRfX3RoaXMAPEFyY09LPmJf"+
        "XzYAPD5jX19EaXNwbGF5Q2xhc3NiAGxpc3QAPFRyYWNlPmJfXzkAPD5jX19EaXNwbGF5Q2xhc3NlADw+Y19fRGlzcGxheUNsYXNzMTAAQ1MkPD44X19sb2NhbHNmAGxp"+
        "bQA8Q2hlY2tQYXRoPmJfX2QATG9nAEJvb2xlYW4AVGFuAEJ5dGUAUmVtb3ZlQXQAR2V0Um9vdABUYWdnZWRPYmplY3QAZ2V0X1RhZwBDQU1PYmplY3QAR2V0TWVtYmVy"+
        "cwBnZXRfQ0FNU2V0dXAATkNHcm91cENvbGxlY3Rpb24AZ2V0X0NBTUdyb3VwQ29sbGVjdGlvbgBNaWxsT3JpZW50R2VvbUJ1aWxkZXIAQ3JlYXRlTWlsbE9yaWVudEdl"+
        "b21CdWlsZGVyAE9yaWVudEdlb21CdWlsZGVyAENhcnRlc2lhbkNvb3JkaW5hdGVTeXN0ZW0AZ2V0X01jcwBDb29yZGluYXRlU3lzdGVtAGdldF9PcmlnaW4AR2V0RGly"+
        "ZWN0aW9ucwBCdWlsZGVyAERlc3Ryb3kATWVtYmVyd2lzZUNsb25lAHBsYW5lX3R5cGUAb3JpZ2luAG1hdHJpeABVRlNlc3Npb24AR2V0VUZTZXNzaW9uAFVGUGFyYW0A"+
        "Z2V0X1BhcmFtAEFza1RhZ1ZhbHVlAE5YT2JqZWN0TWFuYWdlcgBHZXQAWGZvcm0ATWF0cml4M3gzAGdldF9PcmllbnRhdGlvbgBaeABaeQBaegA8VG9wb2xvZ3k+Yl9f"+
        "MABDUyQ8PjlfX0NhY2hlZEFub255bW91c01ldGhvZERlbGVnYXRlMQBnZXRfQ2FtYm5kAENhbUdlb21UeXBlAEFza0JvdW5kYXJpZXMAZ2V0X01lc3NhZ2UAUmVwbGFj"+
        "ZQBJbnRQdHIAQXNrQm91bmRhcnlEYXRhAENhbU1hdGVyaWFsU2lkZQBtYXRlcmlhbF9zaWRlAENhbUJvdW5kYXJ5VHlwZQBib3VuZGFyeV90eXBlAEFza0JvdW5kYXJ5"+
        "SXRlbXMAQXNrSXRlbUVudGl0eQBFZGdlAEN1cnZlAEVkZ2VUeXBlAGdldF9Tb2xpZEVkZ2VUeXBlAEJvZHkAR2V0Qm9keQBVRk1vZGwAZ2V0X01vZGwAQXNrQ3VydmVQ"+
        "b2ludHMAR2V0UGFyZW50AEFza0ludFZhbHVlAEFza0JvdW5kaW5nQm94AGdldF9VZGVOYW1lAFN0cmluZ0NvbXBhcmlzb24ARXF1YWxzAFVkZVBhcmFtZXRlcgBHZXRQ"+
        "YXJhbWV0ZXIAZ2V0X09wdGlvblRleHQAT3BlcmF0aW9uQnVpbGRlcgBVZGVTZXQAZ2V0X1N0YXJ0VWRlU2V0AFVkZUxpc3QAZ2V0X1VkZUxpc3QAR2V0Q29udGVudHMA"+
        "UGxhbmFyT3BlcmF0aW9uQnVpbGRlcgBDdXRQYXR0ZXJuQnVpbGRlcgBnZXRfQ3V0UGF0dGVybgBUeXBlcwBnZXRfSXNsYW5kQ2xlYW51cABnZXRfQm9vbGVhblZhbHVl"+
        "AFBhcmFtVmFsdWVJbnRlbnQAZ2V0X0ludGVudABJbmhlcml0YWJsZURvdWJsZUJ1aWxkZXIARmVlZFJhdGVVbml0AGdldF9Vbml0AGdldF9TcGluZGxlUnBtQnVpbGRl"+
        "cgBJbmhlcml0YWJsZUludEJ1aWxkZXIAZ2V0X1Rvb2xEaXJlY3Rpb25CdWlsZGVyAGdldF9TcGluZGxlTW9kZUJ1aWxkZXIAZ2V0X1NwaW5kbGVScG1Ub2dnbGUAQXNr"+
        "RG91YmxlVmFsdWUAZ2V0X09wdGltaXplRmVlZFJhdGVXaGVuR2VuZXJhdGluZwBnZXRfRmVlZEN1dEJ1aWxkZXIAZ2V0X0ZlZWRFbmdhZ2VCdWlsZGVyAGdldF9GZWVk"+
        "QXBwcm9hY2hCdWlsZGVyAGdldF9GZWVkUmV0cmFjdEJ1aWxkZXIARW5nUmV0VHlwZXMAZ2V0X0VuZ1JldFR5cGUAZ2V0X1JhZGl1c0J1aWxkZXIAZ2V0X0FyY0FuZ2xl"+
        "AGdldF9IZWlnaHRCdWlsZGVyAE1pbkNsZWFyYW5jZVR5cGVzAGdldF9NaW5pbXVtQ2xlYXJhbmNlAGdldF9NaW5DbGVhcmFuY2VCdWlsZGVyAENsZWFyYW5jZVR5cGVz"+
        "AGdldF9DbGVhcmFuY2VUeXBlAGdldF9TYWZlRGlzdGFuY2UAUGxhbmUAZ2V0X1BsYW5lWGZvcm0AZ2V0X05vcm1hbABDdXRjb21UeXBlcwBnZXRfQ3V0Y29tVHlwZQBQ"+
        "b2ludABHZXRQcmVkcmlsbFBvaW50cwBnZXRfRW5nYWdlSW5pdGlhbENsb3NlZEJ1aWxkZXIAZ2V0X0VuZ2FnZUNsb3NlZEFyZWFCdWlsZGVyAGdldF9FbmdhZ2VJbml0"+
        "aWFsT3BlbkJ1aWxkZXIAZ2V0X0VuZ2FnZU9wZW5BcmVhQnVpbGRlcgBnZXRfU3RhcnRBdEFyY0NlbnRlcgBnZXRfUmFtcEFuZ2xlAGdldF9Td2luZ0FuZ2xlAGdldF9E"+
        "aWFtZXRlckJ1aWxkZXIAZ2V0X0hlbGljYWxSYW1wQW5nbGVCdWlsZGVyAGdldF9NaW5SYW1wTGVuZ3RoQnVpbGRlcgBNZWFzdXJlSGVpZ2h0RnJvbQBnZXRfSGVpZ2h0"+
        "RnJvbQBOY21TdWJvcEJ1aWxkZXIAR2V0UmVnaW9uU3RhcnRQb2ludHMAZ2V0X0Nvb3JkaW5hdGVzAGdldF9DdXRMZXZlbFR5cGUAZ2V0X0NvbW1vbkRlcHRoAGdldF9N"+
        "aW5pbXVtRGVwdGgAZ2V0X0Rpc3RhbmNlRnJvbVRvcABnZXRfRGlzdGFuY2VGcm9tRmxvb3IAZ2V0X0luY3JlbWVudGFsU2lkZVN0b2NrAE9wZXJhdGlvbkNvbGxlY3Rp"+
        "b24AZ2V0X0NBTU9wZXJhdGlvbkNvbGxlY3Rpb24AQ3JlYXRlUGxhbmFyTWlsbGluZ0J1aWxkZXIAZ2V0X1Bvc3RUb29sUGF0aEV4aXQAb3BfSW5lcXVhbGl0eQBUb29s"+
        "QXhpc0ZpeGVkAGdldF9Ub29sQXhpc0ZpeABnZXRfVG9vbEF4aXNUeXBlAFRvb2xBeGlzQmFzZQBEaXJlY3Rpb24AZ2V0X1ZlY3RvcgBNaWxsT3BlcmF0aW9uQnVpbGRl"+
        "cgBNaWxsQ3V0UGFyYW1ldGVycwBnZXRfQ3V0UGFyYW1ldGVycwBTdGVwb3ZlckJ1aWxkZXIAZ2V0X0JuZFN0ZXBvdmVyAGdldF9Ob25DdXR0aW5nQnVpbGRlcgBnZXRf"+
        "QWRkaXRpb25hbFBhc3NlcwBnZXRfVXNlUHJldmlvdXMyZElwdwBnZXRfQ3V0V2FsbHNPbmx5AGdldF9aZGVwdGhPZmZzZXQAQ3V0UGFyYW1ldGVycwBnZXRfUGFydFN0"+
        "b2NrAGdldF9GbG9vclN0b2NrAEN1dERpcmVjdGlvbgBnZXRfQ3V0RGlyZWN0aW9uAGdldF9UeXBlAEN1dFBhcmFtZXRlcnNQYXR0ZXJuRGlyZWN0aW9uVHlwZXMAZ2V0"+
        "X1BhdHRlcm5EaXJlY3Rpb24AU3RlcG92ZXJUeXBlcwBnZXRfU3RlcG92ZXJUeXBlAGdldF9QZXJjZW50VG9vbEZsYXRCdWlsZGVyAGdldF9EaXN0YW5jZUJ1aWxkZXIA"+
        "Z2V0X0N1dExldmVsAENvcm5lckNvbnRyb2xCdWlsZGVyAGdldF9Db3JuZXJDb250cm9sAFNtb290aGluZ09wdGlvbnMAZ2V0X1Ntb290aGluZ09wdGlvbgBnZXRfRmls"+
        "bGV0aW5nUmFkaXVzAEJvdW5kYXJ5UGxhbmFyTWlsbABnZXRfQmxhbmtCb3VuZGFyeQBCb3VuZGFyeQBCb3VuZGFyeVNldExpc3QAZ2V0X0JvdW5kYXJ5TGlzdABCb3Vu"+
        "ZGFyeVNldABGaW5kSXRlbQBUb29sU2lkZVR5cGVzAGdldF9Ub29sU2lkZQBnZXRfQ3VzdG9tT2Zmc2V0AGdldF9CbGFua1N0b2NrAGdldF9GZWVkc0J1aWxkZXIAZ2V0"+
        "X1JldHJhY3RBcmVhQnVpbGRlcgBnZXRfUmV0cmFjdEZpbmFsQnVpbGRlcgBnZXRfRmVlZERlcGFydHVyZUJ1aWxkZXIAZ2V0X0NsZWFyYW5jZUJ1aWxkZXIAZ2V0X1Ry"+
        "YW5zZmVyQ2xlYXJhbmNlQnVpbGRlcgBTdWJ0eXBlcwBHZXRUeXBlQW5kU3VidHlwZQA8PmNfX0Rpc3BsYXlDbGFzczIAcmluZwBkaXN0YW5jZXMAcGVyaW1ldGVyAGJl"+
        "c3QAc3RhdGlvbgA8V2FsbFJhbXA+Yl9fMABBY29zAE1pbGxVc2VyRGVmaW5lZABOWE9iamVjdABBdHRyaWJ1dGVUeXBlAEhhc1VzZXJBdHRyaWJ1dGUAR2V0SW50ZWdl"+
        "clVzZXJBdHRyaWJ1dGUAUGxhbmFyTWlsbGluZwBnZXRfTmFtZQBVRlVkb3AAZ2V0X1Vkb3AAQXNrT3BlcgBVRk9wZXIAZ2V0X09wZXIAQXNrUGF0aABvcF9FcXVhbGl0"+
        "eQBVRlBhdGgAZ2V0X1BhdGgASW5pdFRvb2xQYXRoAFNwaW5kbGVPbgBzcGVlZABtYXhycG0AcmFuZ2UAU3BpbmRsZU1vZGUAZGlyZWN0aW9uAHNwZWVkX2ZsYWcAbWF4"+
        "cnBtX2ZsYWcAcmFuZ2VfZmxhZwBDcmVhdGVTcGluZGxlT24ATGluZWFyTW90aW9uAHBvc2l0aW9uAHRvb2xfYXhpcwBmZWVkX3ZhbHVlAEZlZWRVbml0AGZlZWRfdW5p"+
        "dABNb3Rpb25UeXBlAENyZWF0ZUxpbmVhck1vdGlvbgBIZWxpY2FsTW90aW9uAHN0YXJ0AHN0YXJ0X3Rvb2xfYXhpcwBlbmRfdG9vbF9heGlzAGFyY19heGlzAGFyY19j"+
        "ZW50ZXIAYXJjX3JhZGl1cwB0b2xlcmFuY2UAdGltZXMAU2hhcGUAQ3JlYXRlSGVsaWNhbE1vdGlvbgBDaXJjdWxhck1vdGlvbgBDcmVhdGVDaXJjdWxhck1vdGlvbgBF"+
        "bmRUb29sUGF0aABBcHBlbmRVZGUAUGF0aEV2ZW50AEdldExhc3RFdmVudABHZXRVZGUAc2V0X09wdGlvblRleHQAc2V0X1BhcmFtZXRlckFjdGl2ZQBzZXRfRG91Ymxl"+
        "VmFsdWUAU2V0VWRlAGdldF9OdW1iZXJPZlRvb2xwYXRoRXZlbnRzAENhbVBhdGhNb3Rpb25TaGFwZVR5cGUASXNUb29scGF0aEV2ZW50QU1vdGlvbgBEZWxldGVPbmVF"+
        "dmVudABHZXRUb29scGF0aEV2ZW50VHlwZQBHZXRQYXRoAFNhdmVQYXRoAFBhdGhMaW5lYXJNb3Rpb24ATmV3UGF0aExpbmVhck1vdGlvbgBQYXRoQ2lyY3VsYXJNb3Rp"+
        "b24ATmV3UGF0aENpcmN1bGFyTW90aW9uAFBhdGhIZWxpeE1vdGlvbgBOZXdQYXRoSGVsaXhNb3Rpb24Ac2V0X0VuZFBvaW50AHNldF9Ub29sQXhpcwBzZXRfTW90aW9u"+
        "VHlwZQBzZXRfSXNDdXN0b21GZWVkcmF0ZQBDYW1QYXRoRmVlZFVuaXRUeXBlAFNldEZlZWRyYXRlAEFwcGVuZExpbmVhck1vdGlvbgBzZXRfQXJjQ2VudGVyAHNldF9B"+
        "cmNSYWRpdXMAc2V0X0FyY0F4aXMAQ2FtUGF0aERpcgBzZXRfRGlyZWN0aW9uAHNldF9OdW1iZXJPZlJldm9sdXRpb25zAEFwcGVuZEhlbGl4TW90aW9uAEFwcGVuZENp"+
        "cmN1bGFyTW90aW9uAEFzazJkVmFsdWUAR2V0Rmlyc3RFdmVudABHZXROZXh0AFRyYW5zaWVudE9iamVjdABJc1Rvb2xwYXRoRXZlbnRVZGUAZ2V0X0RvdWJsZVZhbHVl"+
        "AEdldExpbmVhck1vdGlvbgBHZXRDaXJjdWxhck1vdGlvbgBHZXRIZWxpeE1vdGlvbgBnZXRfRW5kUG9pbnQAR2V0RmVlZHJhdGUAZ2V0X051bWJlck9mUmV2b2x1dGlv"+
        "bnMAZ2V0X0FyY0NlbnRlcgBnZXRfQXJjQXhpcwBnZXRfRGlyZWN0aW9uAGdldF9BcmNSYWRpdXMAQXBwZW5kTGluZQBBcHBlbmQAU2V0SW50VmFsdWUAU2V0RG91Ymxl"+
        "VmFsdWUAU2V0MmRWYWx1ZQBTZXNzaW9uAEdldFNlc3Npb24AUGFydENvbGxlY3Rpb24AZ2V0X1BhcnRzAGdldF9Xb3JrAFVuZG9NYXJrSWQATWFya1Zpc2liaWxpdHkA"+
        "U2V0VW5kb01hcmsASXNUb29sUGF0aExvY2tlZABVc2VyRGVmaW5lZE9wcgBTZXRTdGF0dXNUb1JlZ2VuZXJhdGUAQXNrUGF0aEV4aXN0cwBEZWxldGVUb29sUGF0aABE"+
        "ZWxldGVVbmRvTWFyawBHZW5lcmF0ZVRvb2xQYXRoAEdldFN0YXR1cwBVbmRvVG9NYXJrAEFnZ3JlZ2F0ZUV4Y2VwdGlvbgBHZXRSZWFsVXNlckF0dHJpYnV0ZQA8U2F2"+
        "ZT5iX18wADxTYXZlPmJfXzEAVXBkYXRlAE9wdGlvbgBTZXRVc2VyQXR0cmlidXRlAEFjdGlvbmAyAERsbEltcG9ydEF0dHJpYnV0ZQB1c2VyMzIuZGxsAGdkaTMyLmRs"+
        "bABrZXJuZWwzMi5kbGwARW52aXJvbm1lbnQAZ2V0X05ld0xpbmUAUmVtb3ZlAFN5c3RlbS5HbG9iYWxpemF0aW9uAEN1bHR1cmVJbmZvAGdldF9JbnZhcmlhbnRDdWx0"+
        "dXJlAElGb3JtYXRQcm92aWRlcgBDb250YWluc0tleQBvcF9FeHBsaWNpdABnZXRfQ2FwYWNpdHkAVHlwZQBSdW50aW1lVHlwZUhhbmRsZQBHZXRUeXBlRnJvbUhhbmRs"+
        "ZQBNYXJzaGFsAFNpemVPZgBnZXRfTGVuZ3RoAFNob3dXaW5kb3cATnVtYmVyU3R5bGVzAFRyeVBhcnNlADw+Y19fRGlzcGxheUNsYXNzNQBhcgBzYwA8RHJhdz5iX18z"+
        "ADw+Y19fRGlzcGxheUNsYXNzOABDUyQ8PjhfX2xvY2FsczYAPERyYXc+Yl9fNABUb0ludDY0AFB0clRvU3RydWN0dXJlAEFsbG9jSEdsb2JhbABXcml0ZUludDMyAFdy"+
        "aXRlSW50MTYAR2V0TGFzdFdpbjMyRXJyb3IAR0MAS2VlcEFsaXZlAEZyZWVIR2xvYmFsAFVGVWkAZ2V0X1VpAEdldERlZmF1bHRQYXJlbnQAQ0FNU2Vzc2lvbgBnZXRf"+
        "Q0FNU2Vzc2lvbgBQYXRoRGlzcGxheQBnZXRfUGF0aERpc3BsYXkAU2hvd1Rvb2xQYXRoAC5jY3RvcgBnZXRfSXNCYXRjaABMaXN0aW5nV2luZG93AGdldF9MaXN0aW5n"+
        "V2luZG93AFdyaXRlTGluZQBOWEV4Y2VwdGlvbgBnZXRfRXJyb3JDb2RlAExvY2tVZ0FjY2VzcwBVbmxvY2tVZ0FjY2VzcwA8PmNfX0Rpc3BsYXlDbGFzczMAQ1MkPD44"+
        "X19sb2NhbHMyAFBvaW50QmFzZU1ldGhvZABob3cAdGFnAGFuc3dlcgA8UGljaz5iX18wAFBvaW50Q29uc3RydWN0AEJhc2VQYXJ0AFVuaXRzAGdldF9QYXJ0VW5pdHMA"+
        "SXNDYW1TZXNzaW9uSW5pdGlhbGl6ZWQAR2V0Q2FtRXhpdE9iamVjdABTZXRTdGF0dXMAQXNrVWRvcABQdXJwb3NlAEFza1B1cnBvc2UARW5jb2RpbmcAZ2V0X1VURjgA"+
        "Q29udmVydABGcm9tQmFzZTY0U3RyaW5nAEdldFN0cmluZwAAACEdBEMEOwQ1BDIEPgQ5BCAAPgRCBEAENQQ3BD4EOgQuAAELMAAuACMAIwAjAAAHIAAvACAAADsfBEAE"+
        "PgQyBDUEQARMBEIENQQgAEcEOARBBDsEPgQyBEsENQQgAD8EMARABDAEPAQ1BEIEQARLBC4AAWMoBDAEMwQgAFgAWQAgADQEPgQ7BDYENQQ9BCAAMQRLBEIETAQgADEE"+
        "PgQ7BEwESAQ1BCAAPQRDBDsETwQgADgEIAA0BD4EIAA4ADAAJQAgADQEOAQwBDwENQRCBEAEMAQuAAF/HwRABD4EMgQ1BEAETARCBDUEIAAzBDsEQwQxBDgEPQRDBCwA"+
        "IAA/BEAEOAQ/BEMEQQQ6BDgEIAA4BCAASAQwBDMEIABaAC4AIAAUBD4EPwRDBEEEOgQwBDUEQgRBBE8EIAA0BD4EIAAxADAAMAAwACAAQQQ7BD4EUQQyBC4AAXUXBDAE"+
        "NAQwBDkEQgQ1BCAAPwQ+BDsEPgQ2BDgEQgQ1BDsETAQ9BEsENQQgAD8EPgQ0BDAERwQ4BCwAIAA+BDEEPgRABD4EQgRLBCAAOAQgAD0ENQQ+BEIEQAQ4BEYEMARCBDUE"+
        "OwRMBD0ESwQ5BCAAUgAuAAEhSABlAGwAaQBjAGEAbAAgAEQAaQBhAG0AZQB0AGUAcgAAJ00AaQBuAGkAbQB1AG0AIABSAGEAbQBwACAATABlAG4AZwB0AGgAAICXIAAU"+
        "ICAANAQ4BDAEPAQ1BEIEQAQgADIEOAQ9BEIEMAQgAEYENQQ9BEIEQAQwBCAARARABDUENwRLBCAANAQ+BDsENgQ1BD0EIAAxBEsEQgRMBCAAMQQ+BDsETARIBDUEIAAw"+
        "ACAAOAQgADwENQQ9BEwESAQ1BCAANAQ4BDAEPAQ1BEIEQAQwBCAARARABDUENwRLBC4AAWFNAGkAbgBpAG0AdQBtACAAUgBhAG0AcAAgAEwAZQBuAGcAdABoACAAPQQ1"+
        "BCAAPAQ+BDYENQRCBCAAMQRLBEIETAQgAD4EQgRABDgERgQwBEIENQQ7BEwEPQQ+BDkELgABRSMEOgQwBDYEOARCBDUEIAA0BDsEOAQ9BEMEIAA9BDAEOgQ7BD4EPQQ9"+
        "BD4EMwQ+BCAAMgRABDUENwQwBD0EOARPBC4AAYDjFAQ7BE8EIAAyBEUEPgQ0BDAEIAA/BD4EIAA0BEMEMwQ1BCAAPQRDBDYEPQRLBCAATwB1AHQAdwBhAHIAZAAsACAA"+
        "MwQ+BEIEPgQyBD4ENQQgADoEQARDBDMEOwQ+BDUEIAA+BEIEMgQ1BEAEQQRCBDgENQQgAEgEOARABDUEIABEBEAENQQ3BEsELAAgAD8EPgQ7BD4ENgQ4BEIENQQ7BEwE"+
        "PQRLBDkEIABABDAENAQ4BEMEQQQgADgEIABDBDMEPgQ7BCAAPgRCBCAAMQCwACAANAQ+BCAAMQA4ADAAsAAuAAFLFwQwBDQEMAQ5BEIENQQgAEMEMwQ+BDsEIAAyBEAE"+
        "NQQ3BDAEPQQ4BE8EIAA+BEIEIAAwACwAMQCwACAANAQ+BCAANAA1ALAALgABIx8EQwRBBEIEMARPBCAAMwQ1BD4EPAQ1BEIEQAQ4BE8ELgABRRoEPgQ9BEIEQwRABCAA"+
        "PQQ1BCAANwQwBDwEOgQ9BEMEQgQgADgEOwQ4BCAAQQQ7BDgESAQ6BD4EPAQgADwEMAQ7BC4AASsdBDUEOgQ+BEAEQAQ1BDoEQgQ9BDAETwQgADQEQwQzBDAEIABYAFkA"+
        "LgABLxQEQwQzBDAEIABYAFkAIAA/BEAENQQyBEsESAQwBDUEQgQgADEAOAAwALAALgABgIMhBDUEQgQ6BDAEIAA+BDEEQAQwBDEEPgRCBDoEOAQgAEEEOwQ4BEgEOgQ+"+
        "BDwEIAAyBDUEOwQ4BDoEMAQuACAAHwRABD4EMgQ1BEAETARCBDUEIABIBDAEMwQgAFgAWQAgADgEIABABDAENwQ8BDUEQARLBCAAMwRABDAEPQQ4BC4AAYCNIwQ3BDoE"+
        "OAQ5BCAAPwQ1BEAENQRFBD4ENAQgADIEPQQ1BCAANAQ+BEEEQgRDBD8EPQQ+BDkEIAA+BDEEOwQwBEEEQgQ4BC4AIAASBEsEMQQ1BEAEOARCBDUEIABEBEAENQQ3BEME"+
        "IAA8BDUEPQRMBEgENQQzBD4EIAA0BDgEMAQ8BDUEQgRABDAELgABgOkeBEEEQgRABD4EMgQ+BDoEIAA4BDsEOAQgAEMENwQ6BDAETwQgAD8ENQRABDUEPARLBEcEOgQw"+
        "BCAAQAQwBDcENAQ1BDsETwQ1BEIEIAA6BDAEQAQ8BDAEPQQgAD0EMAQgAD0ENQQ0BD4EQQRCBEMEPwQ9BEsENQQgADQEOwRPBCAAPgQ0BD0EPgQ5BCAAQgQ+BEcEOgQ4"+
        "BCAAMgRABDUENwQwBD0EOARPBCAANwQ+BD0ESwQuACAAIwQ8BDUEPQRMBEgEOARCBDUEIAA0BDgEMAQ8BDUEQgRABCAARARABDUENwRLBC4AAUcdBDUEQgQgADQEPgQ/"+
        "BEMEQQRCBDgEPAQ+BDMEPgQgAD8EQwRCBDgEIAA8BDUENgQ0BEMEIAAyBDgEQgQ6BDAEPAQ4BC4AATUgBDAENwRABEsEMgQgAEAEMARBBEcEUQRCBD0EPgQzBD4EIAA6"+
        "BD4EPQRCBEMEQAQwBC4AAUUdBDUEPgQ0BD0EPgQ3BD0EMARHBD0EPgQ1BCAAPwQ1BEAENQRBBDUERwQ1BD0EOAQ1BCAAOgQ+BD0EQgRDBEAEMAQuAAGAyxIESwQxBEAE"+
        "MAQ9BD0ESwQ5BCAAQgQ4BD8EIAA9BDUEIABBBD4EMgQ/BDAENAQwBDUEQgQgAEEEIAA6BD4EPQRCBEMEQAQ+BDwELgAgABIESwQxBDUEQAQ4BEIENQQgAKsAUwBwAGkA"+
        "cgBhAGwAIABQAG8AYwBrAGUAdAAgALcAIAAQBDIEQgQ+BLsAIAA4BDsEOAQgAKsAHwQ+BCAAOgQ+BD0EQgRDBEAEQwQgAEEEIAA+BEEEQgRABD4EMgQ6BDAEPAQ4BLsA"+
        "LgABUyQEQAQ1BDcEMAQgAEEEIAA/BEAEOAQ/BEMEQQQ6BD4EPAQgAD0ENQQgAD8EPgQ8BDUESQQwBDUEQgRBBE8EIAAyBCAAOgQwBEAEPAQwBD0ELgABgJUiBD4ERwQ6"+
        "BDAEIAAyBEAENQQ3BDAEPQQ4BE8EIAA/BD4EPwQwBDsEMAQgAD0EMAQgAD4EQQRCBEAEPgQyBD4EOgQsACAANwQwBCAAMwRABDAEPQQ4BEYEQwQgADgEOwQ4BCAAQQQ7"+
        "BDgESAQ6BD4EPAQgADEEOwQ4BDcEOgQ+BCAAOgQgAEEEQgQ1BD0EOgQ1BC4AAYClEgQ4BD0EQgQ+BDIEMARPBCAAOwQ4BD0EOARPBCAANwQwBDQENQQyBDAENQRCBCAA"+
        "MwRABDAEPQQ4BEYEQwQuACAAIwQ8BDUEPQRMBEgEOARCBDUEIABABDAENAQ4BEMEQQQgADIEOAQ9BEIEMAQgADgEOwQ4BCAAMgRLBDEENQRABDgEQgQ1BCAANARABEME"+
        "MwRDBE4EIABCBD4ERwQ6BEMELgABgKsdBDAEOgQ7BD4EPQQ9BD4ENQQgADIEQAQ1BDcEMAQ9BDgENQQgAD8ENQRABDUEQQQ1BDoEMAQ1BEIEIABBBEIENQQ9BDoEQwQg"+
        "ADgEOwQ4BCAAPgRBBEIEQAQ+BDIEPgQ6BC4AIAAYBDcEPAQ1BD0EOARCBDUEIAA0BDsEOAQ9BEMELAAgAEMEMwQ+BDsEIABYAFkAIAA4BDsEOAQgAEIEPgRHBDoEQwQu"+
        "AAFBHQQ1BCAAQwQ0BDAEOwQ+BEEETAQgAD8EPgRBBEIEQAQ+BDgEQgRMBCAAQgRABDAENQQ6BEIEPgRABDgETgQuAAFfEQQ+BDsENQQ1BCAAMwAwADAAIAAwADAAMAAg"+
        "ADQEMgQ4BDYENQQ9BDgEOQQuACAAIwQyBDUEOwQ4BEcETARCBDUEIABIBDAEMwQgAFgAWQAgADgEOwQ4BCAAWgAuAAE/HQQ1BEIEIAA9BDAEQARDBDYEPQQ+BDMEPgQg"+
        "ADIEOARCBDoEMAQgADQEOwRPBCAASQBuAHcAYQByAGQALgABfx0ENQQgAEMENAQwBDsEPgRBBEwEIAA3BDAEPAQ6BD0EQwRCBEwEIAA9BDAEQARDBDYEPQRLBDkEIAA/"+
        "BEAEPgRFBD4ENAQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA6BD4EPQRCBEMEQAQgADgEIABIBDAEMwQgAFgAWQAuAAFtFAQ7BE8EIABJAG4AdwBhAHIAZAAgADIESwQx"+
        "BDUEQAQ4BEIENQQgAFIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUALAAgAFAAbAB1AG4AZwBlACAAOAQ7BDgEIABIAGUAbABpAGMAYQBsAC4AAYDZEgQ4BD0EQgQgAD0E"+
        "NQQgAD8EPgQ8BDUESQQwBDUEQgRBBE8EIABDBCAAMgQ9BDUESAQ9BDUEMwQ+BCAAPwRABD4ERQQ+BDQEMAQuACAAIwQ8BDUEPQRMBEgEOARCBDUEIABIAGUAbABpAGMA"+
        "YQBsACAARABpAGEAbQBlAHQAZQByACwAIABBBDwENQQ9BDgEQgQ1BCAAQgQ+BEcEOgRDBCAAOAQ7BDgEIAAyBEsEMQQ1BEAEOARCBDUEIABSAGEAbQBwACAAbwBuACAA"+
        "UwBoAGEAcABlAC4AAUkfBEAEPgQyBDUEQARMBEIENQQgADQEQwQzBEMEIAA9BDAEIAAzBEAEMAQ9BDgERgQ1BCAAPgRCBDIENQRABEEEQgQ4BE8ELgABcxIEPQRDBEIE"+
        "QAQ4BCAAOgQwBEAEPAQwBD0EMAQgAD0ENQQgAD4EQQRCBDAEOwQ+BEEETAQgAD8EQAQ+BEUEPgQ0BD4EMgQgADIEPQQ1BCAAQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEA"+
        "cgBpAGUAcwAuAAGAiyEEIABDBEcEUQRCBD4EPAQgAE0AaQBuAGkAbQB1AG0AIABDAGwAZQBhAHIAYQBuAGMAZQAgADIEIAA+BEIEMgQ1BEAEQQRCBDgEOAQgAD0ENQRC"+
        "BCAAPAQ1BEEEQgQwBCAANAQ7BE8EIAA+BD8EQwRBBDoEMAQ9BDgETwQgAEQEQAQ1BDcESwQuAAF9UgBlAGcAaQBvAG4AIABTAHQAYQByAHQAIABQAG8AaQBuAHQAcwAg"+
        "ADgEIABTAHQAYQByAHQAIABhAHQAIABBAHIAYwAgAEMAZQBuAHQAZQByACAANwQwBDQEMAROBEIEIABABDAENwQ9BEsENQQgAEIEPgRHBDoEOAQuAAGA3x4EPwRDBEEE"+
        "OgQwBD0EOAQ1BCAARARABDUENwRLBCAAMgRLBEUEPgQ0BDgEQgQgADcEMAQgAD8EQAQ1BDQENQQ7BEsEIAA+BEIEMgQ1BEAEQQRCBDgETwQuACAAHwRABD4EMgQ1BEAE"+
        "TARCBDUEIABSAGUAZwBpAG8AbgAgAFMAdABhAHIAdAAgAFAAbwBpAG4AdABzACwAIABTAHQAYQByAHQAIABhAHQAIABBAHIAYwAgAEMAZQBuAHQAZQByACAAOAQgAEIA"+
        "bABhAG4AawAgAFMAdABvAGMAawAuAAGAyRIEIAA+BEIEMgQ1BEAEQQRCBDgEOAQgAD0ENQQgAEUEMgQwBEIEMAQ1BEIEIAA8BDUEQQRCBDAEIAA0BDsETwQgAE0AaQBu"+
        "AGkAbQB1AG0AIABDAGwAZQBhAHIAYQBuAGMAZQAuACAAHwRABD4EMgQ1BEAETARCBDUEIAA3BDAENwQ+BEAEIAAyBCAATwBwAGUAbgAgAEEAcgBlAGEAIAA4BCAANAQ4"+
        "BDAEPAQ1BEIEQAQgAD4EQgQyBDUEQARBBEIEOARPBC4AAYDTHQQwBEcEMAQ7BD4EIAA0BEMEMwQ4BCAAPQQ1BCAAPwQ+BDwENQRJBDAENQRCBEEETwQgAEMEIAA+BEIE"+
        "MgQ1BEAEQQRCBDgETwQgADgEOwQ4BCAAPwQ1BEAENQRBBDUEOgQwBDUEQgQgADMEQAQwBD0EOARGBEMELgAgACMEPAQ1BD0ETARIBDgEQgQ1BCAAUgBhAGQAaQB1AHMA"+
        "IAA4BDsEOAQgAEEAcgBjACAAQQBuAGcAbABlACAAMgQgAE8AcABlAG4AIABBAHIAZQBhAC4AAWcdBDUEIABDBDQEMAQ7BD4EQQRMBCAAQQQ+BD8EQARPBEcETAQgADQE"+
        "QwQzBEMEIABBBD4EIABBBD8EOARABDAEOwRMBE4EIAA/BD4EIAA6BDAEQQQwBEIENQQ7BEwEPQQ+BDkELgABgK0SBDgEPQRCBCAANwQwBDQENQQyBDAENQRCBCAAQQRC"+
        "BDUEPQQ6BEMEIAA4BDsEOAQgAD4EQQRCBEAEPgQyBD4EOgQuACAAIwQ8BDUEPQRMBEgEOARCBDUEIAA0BDgEMAQ8BDUEQgRABCAAOAQ7BDgEIAA4BDcEPAQ1BD0EOARC"+
        "BDUEIABSAGUAZwBpAG8AbgAgAFMAdABhAHIAdAAgAFAAbwBpAG4AdABzAC4AAYC9HQQ1BCAAQwQ0BDAEOwQ+BEEETAQgAD8EQAQ+BDIENQRBBEIEOAQgADoEMARBBDAE"+
        "QgQ1BDsETAQ9BEMETgQgADQEQwQzBEMEIAA6BCAAPQQwBEcEMAQ7BEMEIABBBD8EOARABDAEOwQ4BC4AIAAYBDcEPAQ1BD0EOARCBDUEIABCBD4ERwQ6BEMEIAAyBEUE"+
        "PgQ0BDAEIAA4BDsEOAQgADQEOAQwBDwENQRCBEAEIAAyBDgEPQRCBDAELgABPx0ENQQ0BD4EQQRCBDAEQgQ+BEcEPQRLBDkEIAA3BDAENwQ+BEAEIABYAFkAIAAyBCAA"+
        "QgQ+BEcEOgQ1BCAAAUEuACAAHwRABD4EMgQ1BEAETARCBDUEIABSACwAIAA/BEAEOAQ/BEMEQQQ6BCAAOAQgADoEPgQ9BEIEQwRABC4AAYCTHgRCBDIENQRABEEEQgQ4"+
        "BDUEIAA9BDUEIAA+BEEEQgQwBDIEOwRPBDUEQgQgADwENQRBBEIEMAQgADQEOwRPBCAAQQQ/BDgEQAQwBDsEOAQgAEEEIABNBEIEOAQ8BCAAOAQ9BEEEQgRABEMEPAQ1"+
        "BD0EQgQ+BDwEIAA4BCAAPwRABDgEPwRDBEEEOgQ+BDwELgABQSEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIABIBDAEMwQ+BDIEIAA0BDsETwQgAEEEPwQ4BEAEMAQ7"+
        "BDgELgABKyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAAyBDgEQgQ6BD4EMgQuAAFrJAQ4BDoEQQQ4BEAEPgQyBDAEPQQ9BEsEOQQgAFIAIABBBDsEOARIBDoEPgQ8"+
        "BCAAPAQwBDsEIAA0BDsETwQgADQEMAQ9BD0EPgQzBD4EIABDBDMEOwQwBCAAOgQwBEAEPAQwBD0EMAQuAAETHQQwBCAAMgQ4BEIEOgQ1BCAAAVMgAEQEOAQ6BEEEOARA"+
        "BD4EMgQwBD0EPQRLBDkEIABSACAAPQQ1BCAAPwQ+BDwENQRJBDAENQRCBEEETwQuACAAHAQwBDoEQQQ4BDwEQwQ8BCAAAT0gADwEPAQuACAAGARBBD8EPgQ7BEwENwRD"+
        "BDkEQgQ1BCAAMAQ0BDAEPwRCBDgEMgQ9BEsEOQQgAFIALgABgIcjBDMEPgQ7BCAAOgQ+BD0EQgRDBEAEMAQgAD0ENQQgADIEPAQ1BEkEMAQ1BEIEIABEBDgEOgRBBDgE"+
        "QAQ+BDIEMAQ9BD0ESwQ5BCAAUgAuACAAEgRLBDEENQRABDgEQgQ1BCAAMAQ0BDAEPwRCBDgEMgQ9BEsEOQQgAEAENQQ2BDgEPAQuAAFXJAQ4BDoEQQQ4BEAEPgQyBDAE"+
        "PQQ9BEsEOQQgAFIAIAA9BDAEQARDBEgEMAQ1BEIEIAA3BDAENwQ+BEAEIAA0BD4EIAA+BEEEQgRABD4EMgQ6BDAELgABVx0ENQQgAD4EQQRCBDAEOwQ+BEEETAQgADwE"+
        "NQRBBEIEMAQgADQEOwRPBCAAPwRABD4ERQQ+BDQEMAQgAEYENQQ9BEIEQAQwBCAARARABDUENwRLBC4AAVMhBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAOgQ+BD0E"+
        "QgRDBEAEPgQyBC4AIAAjBDIENQQ7BDgERwRMBEIENQQgAEgEMAQzBCAAWABZAC4AAYCDIQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgADIEOARCBDoEPgQyBC4AIAAj"+
        "BDIENQQ7BDgERwRMBEIENQQgAEgEMAQzBCAAOAQ7BDgEIAAyBEsEMQQ1BEAEOARCBDUEIAA8BDUEPQRMBEgEQwROBCAAPgQxBDsEMARBBEIETAQuAAE9HQQ1BCAAPQQw"+
        "BDkENAQ1BD0EPgQgADQEPgRBBEIEQwQ/BD0ESwRFBCAAOgQ+BD0EQgRDBEAEPgQyBC4AAUkdBDUEIAA9BDAEOQQ0BDUEPQQgADIEPQQ1BEgEPQQ4BDkEIAA6BD4EPQRC"+
        "BEMEQAQgADQEOwRPBCAASQBuAHcAYQByAGQALgABaR4EMQQ9BDAEQARDBDYENQQ9BD4EIABBBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAPgRBBEIEMARCBDoEPgQy"+
        "BC4AIAAjBDwENQQ9BEwESAQ4BEIENQQgAEgEMAQzBCAAWABZAC4AAUESBEsEMQQ1BEAEOARCBDUEIAAzBEAEQwQ/BD8EQwQgADMENQQ+BDwENQRCBEAEOAQ4BCAAQQQg"+
        "AE0AQwBTAC4AAS8jBEEEQgQwBD0EPgQyBEMEIABCBEAENQQxBEMENQRCBEEETwQgAE0AQwBTAC4AASsdBDUEOgQ+BEAEQAQ1BDoEQgQ9BEsENQQgAD4EQQQ4BCAATQBD"+
        "AFMALgABMVAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACwAIAA6BD4EPQRCBEMEQAQgAAEFLgAgAAA7HQQ1BDgENwQyBDUEQQRCBD0ESwQ5BCAAQgQ4BD8EIAA/"+
        "BDsEPgRBBDoEPgRBBEIEOAQgAE4AWAAgAAEDLgAAgJMdBDUEOgQ+BEAEQAQ1BDoEQgQ9BDAETwQgAD8EOwQ+BEEEOgQ+BEEEQgRMBC4AIAAjBDoEMAQ2BDgEQgQ1BCAA"+
        "PwQ7BD4EQQQ6BD4EQQRCBEwELAAgAD8EMARABDAEOwQ7BDUEOwRMBD0EQwROBCAAWABZACAAMgRLBDEEQAQwBD0EPQQ+BDkEIABNAEMAUwAuAAGA1x8EOwQ+BEEEOgQ+"+
        "BEEEQgRMBCAAPQQwBDoEOwQ+BD0ENQQ9BDAEIAA+BEIEPQQ+BEEEOARCBDUEOwRMBD0EPgQgAFgAWQAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgAgAB8EQAQ+"+
        "BDIENQRABEwEQgQ1BCAAUwBwAGUAYwBpAGYAeQAgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAOAQgAE0AQwBTAC4AIAAdBD4EQAQ8BDAEOwRMBCAAMgQg"+
        "AE0AQwBTACAAKAABBUcANwAABSwAIAAABSkALgAARxcEMAQ0BDAEOQRCBDUEIABGAGwAbwBvAHIAIAAyBCAAPgQ6BD0ENQQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBF"+
        "AFQALgABcx8EOwQ+BEEEOgQ+BEEEQgRMBCAARgBsAG8AbwByACAANAQ+BDsENgQ9BDAEIAAxBEsEQgRMBCAAPwQwBEAEMAQ7BDsENQQ7BEwEPQQwBCAAWABZACAAMgRL"+
        "BDEEQAQwBD0EPQQ+BDkEIABNAEMAUwAuAAEvHwRABD4EMgQ1BEAETARCBDUEIAAyBEsEQQQ+BEIEQwQgAEYAbABvAG8AcgAuAAGCdRIEIABTAHAAZQBjAGkAZgB5ACAA"+
        "UABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAAyBEsEMQQ1BEAEOARCBDUEIAAyBDUEQARFBD0EOAQ1BCAAOgRABD4EPAQ6BDgEIAA6BDAEQAQ8BDAEPQQwBCAA"+
        "OAQgAD4EQQRCBEAEPgQyBDoEPgQyBCAAOAQ7BDgEIAAzBEAEMAQ9BEwEIAA0BD0EMAQgAEEEIAA/BDsEPgRBBDoEPgRBBEIETAROBCAAMwRABDAEPQQ4BEYEIAA9BDAE"+
        "IAAyBEsEQQQ+BEIENQQgADIENQRABEUEMAQuACAAFAQ7BE8EIAAyBD0ENQRIBD0ENQQ5BCAAOgRABD4EPAQ6BDgEIAA8BD4ENgQ9BD4EIAA+BEEEQgQwBDIEOARCBEwE"+
        "IABUAG8AbwBsACAAUwBpAGQAZQAgAD0AIABJAG4AcwBpAGQAZQAuACAAEgQ9BEMEQgRABDUEPQQ9BDgENQQgADoEPgQ9BEIEQwRABEsEIAA4BEEEOgQ7BE4ERwQwBE4E"+
        "QgRBBE8ELgAgABQEOwRPBCAAMgRFBD4ENAQwBCAARwQ1BEAENQQ3BCAAMwQ+BEIEPgQyBD4ENQQgAD4EQgQyBDUEQARBBEIEOAQ1BCAAQwQ6BDAENgQ4BEIENQQgADUE"+
        "MwQ+BCAAPgRCBDQENQQ7BEwEPQQ+BCAAMgQgAEIAbABhAG4AawAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgAgABQEPQQ+BCAAQwQ6BDAENgQ4BEIENQQgAEcENQRABDUE"+
        "NwQgAFMAcABlAGMAaQBmAHkAIABGAGwAbwBvAHIALgABKRIESwRABD4ENgQ0BDUEPQQ9BDAETwQgADMEQAQwBD0EOARGBDAELgABgLMdBEMENgQ1BD0EIAA+BDQEOAQ9"+
        "BCAAPQQwBEAEQwQ2BD0ESwQ5BCAAOgQ+BD0EQgRDBEAELgAgAB4EQQRCBEAEPgQyBDoEOAQgADQEPgQ7BDYEPQRLBCAAOwQ1BDYEMARCBEwEIAAyBD0EQwRCBEAEOAQg"+
        "ADgEIAA9BDUEIABBBD4ENAQ1BEAENgQwBEIETAQgADQEQARDBDMEOARFBCAAOgQ+BD0EQgRDBEAEPgQyBC4AAVshBDsEOARIBDoEPgQ8BCAAQQQ7BD4ENgQ9BEsENQQg"+
        "ADMEQAQwBD0EOARGBEsELgAgACMEPwRABD4EQQRCBDgEQgQ1BCAAMwQ1BD4EPAQ1BEIEQAQ4BE4ELgABQR0EMAQ7BD4ENgQ1BD0EOAQ1BCAAQARRBDEENQRABCAAUABh"+
        "AHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABRRMEQAQwBD0EOARGBEsEIAA6BDAEQQQwBE4EQgRBBE8EIAA4BDsEOAQgAD8ENQRABDUEQQQ1BDoEMAROBEIEQQRP"+
        "BC4AAYClQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuACAAEgRLBDEENQRABDgEQgQ1BCAAQgQ+BDsETAQ6BD4EIAA+BDQEOAQ9BCAANwQwBDoEQARLBEIE"+
        "SwQ5BCAAOgRABEMEMwQ7BEsEOQQgADoEPgQ9BEIEQwRABCAAMwQ+BEIEPgQyBD4EMwQ+BCAAPgRCBDIENQRABEEEQgQ4BE8ELgABSR0EQwQ2BD0EMAQgAD4EOgRABEME"+
        "NgQ9BD4EQQRCBEwEIAAzBD4EQgQ+BDIEPgQzBD4EIAA+BEIEMgQ1BEAEQQRCBDgETwQuAAE7EgRFBD4ENAQgAEcENQRABDUENwQgAEIAbABhAG4AawAgAEIAbwB1AG4A"+
        "ZABhAHIAaQBlAHMALgAgAAEfUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAACFCAGwAYQBuAGsAIABCAG8AdQBuAGQAYQByAGkAZQBzAACAhRQEOwRPBCAAMwQ+"+
        "BEIEPgQyBD4EMwQ+BCAAPgRCBDIENQRABEEEQgQ4BE8EIABDBDoEMAQ2BDgEQgQ1BCAAQQRCBD4EQAQ+BD0EQwQgAE8AdQB0AHMAaQBkAGUAIAAoADwEMARCBDUEQAQ4"+
        "BDAEOwQgAEEEPQQwBEAEQwQ2BDgEKQAuAAFDHgRCBDoEQARLBEIEMARPBCAAMwRABDAEPQQ4BEYEMAQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AAYDh"+
        "FAQ7BE8EIABNAEkATABMAF8AVQBTAEUAUgAgAFYAMQAuADAAMwAgADgEQQQ/BD4EOwRMBDcEQwQ5BEIENQQgADAEMgRCBD4EPAQwBEIEOARHBDUEQQQ6BEMETgQgAD8E"+
        "OwQ+BEEEOgQ+BEEEQgRMBCAAMwRABDAEPQQ4BEYELgAgABIEIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUACAAPAQ+BDYEPQQ+BCAANwQwBDQEMARCBEwEIAA/BDsE"+
        "PgRBBDoEPgRBBEIETAQgADIEQARDBEcEPQRDBE4ELgABPR8EQwRBBEIEMARPBCAAQQRCBEAEPgQ6BDAEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAFd"+
        "HQQ1BCAAPQQwBDkENAQ1BD0EMAQgADgEQQRFBD4ENAQ9BDAETwQgADMENQQ+BDwENQRCBEAEOARPBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABfRgE"+
        "QQQ/BD4EOwRMBDcEQwQ5BEIENQQgAEYENQQ/BD4ERwQ6BDgEIAA/BD4EOwQ9BEsERQQgAEAEUQQxBDUEQAQgADgEOwQ4BCAAOgRABDgEMgRLBEUEIAAyBCAAUABhAHIA"+
        "dAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABgKkUBDsETwQgADIERQQ+BDQEMAQgAD8EPgQgADQEQwQzBDUEIAAyBEsEMQQ1BEAEOARCBDUEIAA+BDoEQARDBDYEPQQ+"+
        "BEEEQgRMBCAAOAQ7BDgEIABGBDUEPwQ+BEcEOgRDBCAAOgRABEMEMwQ+BDIESwRFBCAAQARRBDEENQRABCAAMwQ+BEIEPgQyBD4EMwQ+BCAAPgRCBDIENQRABEEEQgQ4"+
        "BE8ELgABWx8EQAQ+BDIENQRABEwEQgQ1BCAAOgQ+BD4EQAQ0BDgEPQQwBEIESwQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACwAIAA6BD4EPQRCBEMEQAQg"+
        "AAF1LgAgABIESwQxBDUEQAQ4BEIENQQgAD8EOwQ+BEEEOgRDBE4EIABGBDUEPwQ+BEcEOgRDBCwAIAA/BDAEQAQwBDsEOwQ1BDsETAQ9BEMETgQgAFgAWQAgADIESwQx"+
        "BEAEMAQ9BD0EPgQ5BCAATQBDAFMALgABgKUtBDsENQQ8BDUEPQRCBEsEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgAD0EMARFBD4ENARPBEIEQQRPBCAA"+
        "PQQwBCAAQAQwBDcEPQRLBEUEIAAyBEsEQQQ+BEIEMARFBC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCAAOgQ+BD0EQgRDBEAEMAQgAAEt"+
        "EgRLBEAEPgQ2BDQENQQ9BD0EPgQ1BCAAQAQ1BDEEQAQ+BCAANAQ9BDAELgABPR0ENQQ+BDQEPQQ+BDcEPQQwBEcEPQRLBDkEIABBBEIESwQ6BCAAMwRABDAEPQQ4BEYE"+
        "IAA0BD0EMAQuAAGAiSAEMAQ3BEAESwQyBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgAgAB8EQAQ+BDIENQRABEwEQgQ1BCwAIABHBEIEPgQgADIESwQx"+
        "BEAEMAQ9BEsEIABGBDUEOwRLBDUEIABABFEEMQRABDAEIAA4BCAAOgRABDgEMgRLBDUELgABgIkaBDAENgQ0BDAETwQgAEEEQgRABD4EOgQwBCAAUABhAHIAdAAgAEIA"+
        "bwB1AG4AZABhAHIAaQBlAHMAIAA0BD4EOwQ2BD0EMAQgADcEMAQ0BDAEMgQwBEIETAQgAD4ENAQ4BD0EIAA3BDAEPAQ6BD0EQwRCBEsEOQQgADoEPgQ9BEIEQwRABC4A"+
        "AX0UBDsETwQgAD4EPwQ1BEAEMARGBDgEOAQgAFYAMQAuADAAMwAgAD8EQAQ+BDIENQRABEwEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAAzBEAE"+
        "QwQ/BD8ESwQgADMENQQ+BDwENQRCBEAEOAQ4BC4AAUEdBDUEPwQ+BDsEPQRLBDUEIAA0BDAEPQQ9BEsENQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4A"+
        "AYEBEgQgAE0AYQBpAG4AIACSISAAQwB1AHQAIABQAGEAdAB0AGUAcgBuACAAMgRLBDEENQRABDgEQgQ1BCAARgBvAGwAbABvAHcAIABQAGEAcgB0ACAAOAQ7BDgEIABG"+
        "AG8AbABsAG8AdwAgAFAAZQByAGkAcABoAGUAcgB5AC4AIAAkBD4EQAQ8BEMEIABBBD8EOARABDAEOwQ4BCAAPAQ+BDQEQwQ7BEwEIAA+BD8EQAQ1BDQENQQ7BE8ENQRC"+
        "BCAAPwQ+BCAAMwRABDAEPQQ4BEYEMAQ8BC4AIAAaBD4ENAQgAEMAdQB0ACAAUABhAHQAdABlAHIAbgAgAE4AWAAgAAElcQBtAF8AcwBwAGkAcgBhAGwAXwBzAGUAdAB0"+
        "AGkAbgBnAHMAAB1jAG8AbQBtAGEAbgBkAF8AcwB0AGEAdAB1AHMAABFJAG4AYQBjAHQAaQB2AGUAAIETEgQgADEEOwQ+BDoENQQgAFMAcABpAHIAYQBsACAAUABvAGMA"+
        "awBlAHQAIAA+BEEEQgQwBDIETARCBDUEIABTAHQAYQB0AHUAcwAgAD0AIABJAG4AYQBjAHQAaQB2AGUALgAgABIEIAA9BD4EMgRLBEUEIAA+BD8ENQRABDAERgQ4BE8E"+
        "RQQgAD4EPQQgAD0EMARFBD4ENAQ4BEIEQQRPBCAAMgQgAE0AYQBpAG4AIACSISAAUwB0AGEAcgB0ACAARQB2AGUAbgB0AHMALgAgABMEMAQ7BD4ERwQ6BDgEIAA0BDUE"+
        "OQRBBEIEMgRDBE4EQgQgADgEIAA/BEAEOAQgAEkAbgBhAGMAdABpAHYAZQAuAAF3EgQgAFMAdABhAHIAdAAgAG8AZgAgAFAAYQB0AGgAIABFAHYAZQBuAHQAcwAgAD4E"+
        "QQRCBDAEMgRMBEIENQQgAD4ENAQ9BD4EIABBBD4EMQRLBEIEOAQ1BCAAUwBwAGkAcgBhAGwAIABQAG8AYwBrAGUAdAAuAAGA6xIEIABTAHQAYQByAHQAIABvAGYAIABQ"+
        "AGEAdABoACAARQB2AGUAbgB0AHMAIAA0BD4EMQQwBDIETARCBDUEIABTAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0ACAAQQQ+BCAAQQRCBDAEQgRDBEEEPgQ8BCAASQBu"+
        "AGEAYwB0AGkAdgBlACAAOAQ7BDgEIABBBD4ENwQ0BDAEOQRCBDUEIAA+BD8ENQRABDAERgQ4BE4EIAA4BDcEIAA9BD4EMgQ+BDMEPgQgAEgEMAQxBDsEPgQ9BDAEIABR"+
        "AE0AXwBTAFAASQBSAEEATAAuAAEdcAByAG8AZwByAGUAcwBzAGkAdgBlAF8AeAB5AAAZbABpAG4AZQBhAHIAXwBoAGUAbABpAHgAAF0gABQgIAA3BDAENAQwBDkEQgQ1"+
        "BCAANwQ9BDAERwQ1BD0EOAQ1BCAAMgQgADwEPAQgADgEOwQ4BCAAJQAgADQEOAQwBDwENQRCBEAEMAQgAEQEQAQ1BDcESwQuAAEjRgBlAGUAZABzACAAJgAgAFMAcABl"+
        "AGUAZABzACAAkiEgAAEjLgAgABIESwQxBDUEQAQ4BEIENQQgADwEPAQvADwEOAQ9BAEBABUgADgEOwQ4BCAAJQAgAEMAdQB0AAEnLgAgAB8EQAQ+BDIENQRABEwEQgQ1"+
        "BCAAPwQ+BDQEMARHBEMELgABgKsfBEAEPgQyBDUEQARMBEIENQQgAEYAZQBlAGQAcwAgACYAIABTAHAAZQBlAGQAcwAuACAAHQRDBDYEPQRLBCAAMAQ6BEIEOAQyBD0E"+
        "SwQ1BCAAPgQxBD4EQAQ+BEIESwQgADIEIABSAFAATQAgADgEIAAyBEAEMARJBDUEPQQ4BDUEIAA/BD4EIABHBDAEQQQ+BDIEPgQ5BCAAQQRCBEAENQQ7BDoENQQuAAFh"+
        "HwRABD4EMgQ1BEAETARCBDUEIAA8BDAEOgRBBDgEPAQwBDsETAQ9BEsENQQgAD4EMQQ+BEAEPgRCBEsEIAAyBCAARgBlAGUAZABzACAAJgAgAFMAcABlAGUAZABzAC4A"+
        "AXkeBEIEOgQ7BE4ERwQ4BEIENQQgAD4EPwRCBDgEPAQ4BDcEMARGBDgETgQgAD8EPgQ0BDAERwQ4BCAAPwRABDgEIABHAGUAbgBlAHIAYQB0AGUAIAA0BDsETwQgAFMA"+
        "UABJAFIAQQBMAF8AUABPAEMASwBFAFQALgABB0MAdQB0AAANRQBuAGcAYQBnAGUAABFBAHAAcAByAG8AYQBjAGgAAA9SAGUAdAByAGEAYwB0AAAfRgBpAG4AYQBsACAA"+
        "kiEgAFIAZQB0AHIAYQBjAHQAAUkgABQgIAA0BDsETwQgAD4EQgQyBD4ENAQwBCAAMgRLBDEENQRABDgEQgQ1BCAAQQByAGMAIAA4BDsEOAQgAEwAaQBmAHQALgABEyAA"+
        "kiEgAFIAYQBkAGkAdQBzAAETIACSISAASABlAGkAZwBoAHQAASkgAJIhIABNAGkAbgBpAG0AdQBtACAAQwBsAGUAYQByAGEAbgBjAGUAAYCLIACSISAATQBpAG4AaQBt"+
        "AHUAbQAgAEMAbABlAGEAcgBhAG4AYwBlAC4AIAASBEsEMQQ1BEAEOARCBDUEIABOAG8AbgBlACwAIABFAHgAdABlAG4AZAAgAE8AbgBsAHkAIAA4BDsEOAQgAEUAeAB0"+
        "AGUAbgBkACAAYQBuAGQAIABUAHIAaQBtAC4AAYClIAAUICAAQwQ6BDAENgQ4BEIENQQgAD8EPgQ7BD4ENgQ4BEIENQQ7BEwEPQRLBDkEIABABDAENAQ4BEMEQQQsACAA"+
        "QwQzBD4EOwQgAD4EQgQgADEAIAA0BD4EIAAxADgAMACwACwAIAAyBEsEQQQ+BEIEQwQgADgEIAA3BDAENwQ+BEAEIAA9BDUEIAA8BDUEPQRMBEgENQQgAD0EQwQ7BE8E"+
        "LgABgJsgAJIhIABBAHIAYwAuACAAEgQgAEYAZQBlAGQAcwAgACYAIABTAHAAZQBlAGQAcwAgADcEMAQ0BDAEOQRCBDUEIABABDAEMQQ+BEcEQwROBCAAPwQ+BDQEMARH"+
        "BEMEIABSAGUAdAByAGEAYwB0ACAANAQ7BE8EIAA0BDIEOAQ2BDUEPQQ4BE8EIAA/BD4EIAA0BEMEMwQ1BC4AAX8UBDsETwQgAEMAbABlAGEAcgBhAG4AYwBlACAAQwQ6"+
        "BDAENgQ4BEIENQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCwAIAA/BDAEQAQwBDsEOwQ1BDsETAQ9BEMETgQgAFgAWQAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgAB"+
        "gIMUBDsETwQgAEMAbABlAGEAcgBhAG4AYwBlACAAMgRLBDEENQRABDgEQgQ1BCAAQQB1AHQAbwBtAGEAdABpAGMAIAA4BDsEOAQgAFAAbABhAG4AZQAgADIEIAA+BD8E"+
        "NQRABDAERgQ4BDgEIAA7BDgEMQQ+BCAAMgQgAE0AQwBTAC4AAYCRHwQ7BD4EQQQ6BD4EQQRCBEwEIABDAGwAZQBhAHIAYQBuAGMAZQAgADQEPgQ7BDYEPQQwBCAAMQRL"+
        "BEIETAQgADIESwRIBDUEIAAzBEAEMAQ9BDgERgQgADgEIAAzBDAEMQQwBEAEOARCBD4EMgQgADQENQRCBDAEOwQ4BC4AIABaACAAMgQgAE0AQwBTACAAAQ0wAC4AIwAj"+
        "ACMAIwAADywAIAAyBDUEQARFBCAAAWseBEIEOgQ7BE4ERwQ4BEIENQQgAEMAdQB0AGMAbwBtAC4AIAAhBD8EOARABDAEOwRMBCAAQwQ2BDUEIABDBEcEOARCBEsEMgQw"+
        "BDUEQgQgAEAEMAQ0BDgEQwRBBCAARARABDUENwRLBC4AAYChIwQxBDUEQAQ4BEIENQQgAFAAcgBlAGQAcgBpAGwAbAAgAFAAbwBpAG4AdABzAC4AIAAUBDsETwQgADwE"+
        "NQRBBEIEMAQgADIERQQ+BDQEMAQgADcEMAQ0BDAEOQRCBDUEIAA+BDQEPQRDBCAAQgQ+BEcEOgRDBCAAUgBlAGcAaQBvAG4AIABTAHQAYQByAHQAIABQAG8AaQBuAHQA"+
        "cwAuAAGA0xIEIABOAG8AbgAgAEMAdQB0AHQAaQBuAGcAIABNAG8AdgBlAHMAIAA+BEEEQgQwBDIETARCBDUEIAA+BDQEOAQ9BCAAQgQ4BD8EIAAyBEUEPgQ0BDAEIAA0"+
        "BDsETwQgADIEQQQ1BEUEIABDBEAEPgQyBD0ENQQ5BC4AIAAUBDsETwQgAD8ENQRABDIEPgQzBD4EIAAyBEUEPgQ0BDAEIAAyBEsEMQQ1BEAEOARCBDUEIABTAGEAbQBl"+
        "ACAAYQBzACAARABlAGYAYQB1AGwAdAAuAAGAoRQEOwRPBCAAMgRFBD4ENAQwBCAARwQ1BEAENQQ3BCAAPgRCBDIENQRABEEEQgQ4BDUEIABCAGwAYQBuAGsAIABCAG8A"+
        "dQBuAGQAYQByAGkAZQBzACAAMgRLBDEENQRABDgEQgQ1BCAAUABhAHQAdABlAHIAbgAgAEQAaQByAGUAYwB0AGkAbwBuACAAkiEgAE8AdQB0AHcAYQByAGQALgABgJ9J"+
        "AG4AaQB0AGkAYQBsACAATwBwAGUAbgAgAEEAcgBlAGEAIACSISAAUwBhAG0AZQAgAGEAcwAgAEQAZQBmAGEAdQBsAHQALgAgABIERQQ+BDQEIAA/BD4EIAA0BEMEMwQ1"+
        "BCAAPwRABDgEPAQ1BD0ETwQ1BEIEQQRPBCAAPQQwBCAAOgQwBDYENAQ+BDwEIABDBEAEPgQyBD0ENQQuAAGAwRQEOwRPBCAAMwQ+BEIEPgQyBD4EMwQ+BCAAPgRCBDIE"+
        "NQRABEEEQgQ4BE8EIAAyBCAAQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADIESwQxBDUEQAQ4BEIENQQgAE4AbwBuACAAQwB1AHQAdABpAG4AZwAgAE0A"+
        "bwB2AGUAcwAgAJIhIABFAG4AZwBhAGcAZQAgAJIhIABPAHAAZQBuACAAQQByAGUAYQAgAJIhIABBAHIAYwAuAAElTwBwAGUAbgAgAEEAcgBlAGEAIACSISAAUgBhAGQA"+
        "aQB1AHMAASNNAGkAbgBpAG0AdQBtACAAQwBsAGUAYQByAGEAbgBjAGUAAFEfBEAEPgQyBDUEQARMBEIENQQgAE0AaQBuAGkAbQB1AG0AIABDAGwAZQBhAHIAYQBuAGMA"+
        "ZQAgADIEIABPAHAAZQBuACAAQQByAGUAYQAuAAGAlxQEOwRPBCAAMwQ+BEAEOAQ3BD4EPQRCBDAEOwRMBD0EPgQ5BCAANARDBDMEOAQgAE8AcABlAG4AIABBAHIAZQBh"+
        "ACAANwQwBDQEMAQ5BEIENQQgAD0EQwQ7BDUEMgRLBDUEIABSAGEAbQBwACAAQQBuAGcAbABlACAAOAQgAFMAdwBpAG4AZwAgAEEAbgBnAGwAZQAuAAGAq04AbwBuACAA"+
        "QwB1AHQAdABpAG4AZwAgAE0AbwB2AGUAcwAgAJIhIABFAG4AZwBhAGcAZQAgAJIhIABDAGwAbwBzAGUAZAAgAEEAcgBlAGEALgAgABIESwQxBDUEQAQ4BEIENQQgAEgA"+
        "ZQBsAGkAYwBhAGwALAAgAFIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUAIAA4BDsEOAQgAFAAbAB1AG4AZwBlAC4AAYCxTgBvAG4AIABDAHUAdAB0AGkAbgBnACAATQBv"+
        "AHYAZQBzACAAkiEgAEUAbgBnAGEAZwBlAC4AIAAXBDAENAQwBDkEQgQ1BCAAMgRLBEEEPgRCBEMEIAAyBEUEPgQ0BDAEIAA+BEIEIAA/BEAENQQ0BEsENARDBEkENQQz"+
        "BD4EIABDBEAEPgQyBD0ETwQgACgAUAByAGUAdgBpAG8AdQBzACAATABlAHYAZQBsACkALgABG0UAbgBnAGEAZwBlACAASABlAGkAZwBoAHQAAFcfBEAEPgQyBDUEQARM"+
        "BEIENQQgADIESwRBBD4EQgRDBCAAMgRFBD4ENAQwBCAAMgQgAE4AbwBuACAAQwB1AHQAdABpAG4AZwAgAE0AbwB2AGUAcwAuAAGAqR4EQQRCBDAEMgRMBEIENQQgAD4E"+
        "NAQ9BEMEIABCBD4ERwQ6BEMEIABSAGUAZwBpAG8AbgAgAFMAdABhAHIAdAAgAFAAbwBpAG4AdABzACAAOAQ7BDgEIABDBDQEMAQ7BDgEQgQ1BCAAQgQ+BEcEOgQ4BCAA"+
        "NAQ7BE8EIAAwBDIEQgQ+BDwEMARCBDgERwQ1BEEEOgQ+BDMEPgQgADIERQQ+BDQEMAQuAAE9HwRABD4EMgQ1BEAETARCBDUEIABSAGUAZwBpAG8AbgAgAFMAdABhAHIA"+
        "dAAgAFAAbwBpAG4AdABzAC4AAVkdBDUEOgQ+BEAEQAQ1BDoEQgQ9BEsENQQgADoEPgQ+BEAENAQ4BD0EMARCBEsEIABSAGUAZwBpAG8AbgAgAFMAdABhAHIAdAAgAFAA"+
        "bwBpAG4AdABzAC4AAYEvEgQ1BEAERQQgADoEMARABDwEMAQ9BDAEIAA3BDAENAQwBFEEQgQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCAAUABhAHIAdAAgAEIAbwB1AG4AZABh"+
        "AHIAaQBlAHMALgAgABIESwQxBDUEQAQ4BEIENQQgADIENQRABEUEPQQ4BDUEIAA6BEAEPgQ8BDoEOAQgADgEOwQ4BCAANwQwBDQEMAQ5BEIENQQgAD8EOwQ+BEEEOgQ+"+
        "BEEEQgRMBCAAPQQwBCAAMgQ1BEAERQRDBCAANwQwBDMEPgRCBD4EMgQ6BDgELgAgABIEIABTAHAAZQBjAGkAZgB5ACAARgBsAG8AbwByACAAQwQ6BDAENgQ4BEIENQQg"+
        "ADQEPQQ+BC4AIABaACAAMwRABDAEPQQ4BEYEIAABESwAIABaACAANAQ9BDAEIAABFSwAIAA/BEAEOAQ/BEMEQQQ6BCAAAYDVKAQwBDMEIABaACAAPQQ1BCAAPAQ+BDYE"+
        "NQRCBCAAMQRLBEIETAQgAD4EQgRABDgERgQwBEIENQQ7BEwEPQRLBDwELgAgABQEOwRPBCAAPgQ0BD0EPgQzBD4EIABBBDsEPgRPBCAAQwQgADQEPQQwBCAANwQwBDQE"+
        "MAQ5BEIENQQgAEMAbwBtAG0AbwBuACAARABlAHAAdABoACAAPQAgADAAIAA4BDsEOAQgADIESwQxBDUEQAQ4BEIENQQgAEYAbABvAG8AcgAgAE8AbgBsAHkALgABgQkS"+
        "BCAAQwB1AHQAIABEAGUAcAB0AGgAIAA+BEEEQgQwBDIETARCBDUEIABCBD4EOwRMBDoEPgQgAEMAbwBtAG0AbwBuACAARABlAHAAdABoAC4AIAAcBDgEPQQ4BDwEMAQ7"+
        "BEwEPQRLBDkEIABIBDAEMwQsACAAPgRCBDQENQQ7BEwEPQRLBDUEIAA+BEIEQQRCBEMEPwRLBCAAQQQyBDUEQARFBEMEIAA4BCAAQQQ9BDgENwRDBCAAOAQgAD8EQAQ4"+
        "BEAEMARJBDUEPQQ4BDUEIAA/BEAEOAQ/BEMEQQQ6BDAEIAA9BDUEIAA/BD4ENAQ0BDUEQAQ2BDgEMgQwBE4EQgRBBE8ELgABgMESBCAAQwB1AHQAIABEAGUAcAB0AGgA"+
        "IAAyBEsEMQQ1BEAEOARCBDUEIABDAG8AbgBzAHQAYQBuAHQALgAgABQEOwRPBCAAPgQ0BD0EPgQzBD4EIABBBDsEPgRPBCAANwQwBDQEMAQ5BEIENQQgAEMAbwBtAG0A"+
        "bwBuACAARABlAHAAdABoACAAPQAgADAAIAA4BDsEOAQgADIESwQxBDUEQAQ4BEIENQQgAEYAbABvAG8AcgAgAE8AbgBsAHkALgABgQMUBDsETwQgAFMAUABJAFIAQQBM"+
        "AF8AUABPAEMASwBFAFQAIAA3BDAENAQwBDIEMAQ5BEIENQQgADoEMARABDwEMAQ9BCAAOAQgAD4EQQRCBEAEPgQyBDoEOAQgADIEIABQAGEAcgB0ACAAQgBvAHUAbgBk"+
        "AGEAcgBpAGUAcwAuACAAHgRCBDQENQQ7BEwEPQRLBDUEIABDAGgAZQBjAGsAIAA4BCAAVAByAGkAbQAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA9BDUEIAA/BD4ENAQ0"+
        "BDUEQAQ2BDgEMgQwBE4EQgRBBE8ELgAgAB4EMQQ9BDAEQARDBDYENQQ9BD4EIAABIVEATQBfAFMAUABJAFIAQQBMAF8AUABMAEEATgBBAFIAAF0eBEIEQQRDBEIEQQRC"+
        "BDIEQwQ1BEIEIABQAG8AcwB0AFQAbwBvAGwAUABhAHQAaABFAHgAaQB0ACAAUQBNAF8AUwBQAEkAUgBBAEwAXwBQAEwAQQBOAEEAUgAuAAGAmxQEOwRPBCAAUwBQAEkA"+
        "UgBBAEwAXwBQAE8AQwBLAEUAVAAgAD0EQwQ2BD0EMAQgAEQEOAQ6BEEEOARABD4EMgQwBD0EPQQwBE8EIAA+BEEETAQgADgEPQRBBEIEQARDBDwENQQ9BEIEMAQgADIE"+
        "NAQ+BDsETAQgACsAWgAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgABgQEeBEIEOgQ7BE4ERwQ4BEIENQQgADQEPgQ/BD4EOwQ9BDgEQgQ1BDsETAQ9BEsENQQg"+
        "AD8EQAQ+BEUEPgQ0BEsELAAgAD4EMQRABDAEMQQ+BEIEOgRDBCAAQgQ+BDsETAQ6BD4EIABBBEIENQQ9BD4EOgQsACAAMgBEACAASQBQAFcAIAA4BCAAQQQ8BDUESQQ1"+
        "BD0EOAQ1BCAANAQ9BDAELgAgACEEPAQ1BEkENQQ9BDgENQQgADQEPQQwBCAANwQwBDQEMARRBEIEQQRPBCAARwQ1BEAENQQ3BCAARgBpAG4AYQBsACAARgBsAG8AbwBy"+
        "ACAAUwB0AG8AYwBrAC4AAWUUBDsETwQgAEMAdQB0ACAARABpAHIAZQBjAHQAaQBvAG4AIAAyBEsEMQQ1BEAEOARCBDUEIABDAGwAaQBtAGIAIAA4BDsEOAQgAEMAbwBu"+
        "AHYAZQBuAHQAaQBvAG4AYQBsAC4AAYDdEgRLBDEENQRABDgEQgQ1BCAAQwB1AHQAIABQAGEAdAB0AGUAcgBuACAAkiEgAEYAbwBsAGwAbwB3ACAAUABlAHIAaQBwAGgA"+
        "ZQByAHkAIAA4BCAAUABhAHQAdABlAHIAbgAgAEQAaQByAGUAYwB0AGkAbwBuACAAkiEgAE8AdQB0AHcAYQByAGQAIAA4BDsEOAQgAEkAbgB3AGEAcgBkAC4AIABBAHUA"+
        "dABvAG0AYQB0AGkAYwAgAD0ENQQgAD8EPgQ0BDQENQRABDYEOAQyBDAENQRCBEEETwQuAAERUwB0AGUAcABvAHYAZQByAABfFAQ7BE8EIABTAHQAZQBwAG8AdgBlAHIA"+
        "IAAyBEsEMQQ1BEAEOARCBDUEIABDAG8AbgBzAHQAYQBuAHQAIAA4BDsEOAQgACUAIABUAG8AbwBsACAARgBsAGEAdAAuAAEdQwBvAHIAbgBlAHIAIABDAG8AbgB0AHIA"+
        "bwBsAACAlxQEOwRPBCAAQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADIESwQxBDUEQAQ4BEIENQQgAE8AdQB0AHMAaQBkAGUAIAAxBDUENwQgADQEPgQ/"+
        "BD4EOwQ9BDgEQgQ1BDsETAQ9BD4EMwQ+BCAAQQQ8BDUESQQ1BD0EOARPBCAAOgQ+BD0EQgRDBEAEMAQuAAFRQgBsAGEAbgBrACAAUwB0AG8AYwBrACAANAQ+BDsENgQ1"+
        "BD0EIAAxBEsEQgRMBCAAPQQ1BD4EQgRABDgERgQwBEIENQQ7BEwEPQRLBDwELgABgJshBCAAQwRHBFEEQgQ+BDwEIABCAGwAYQBuAGsAIABTAHQAbwBjAGsAIAA4BCAA"+
        "NwQwBDcEPgRABDAEIABEBEAENQQ3BDAEIAA9BDUEIAA/BEAEPgRFBD4ENAQ4BEIEIAAyBCAAPgRCBDIENQRABEEEQgQ4BDUEIABCAGwAYQBuAGsAIABCAG8AdQBuAGQA"+
        "YQByAGkAZQBzAC4AAYC3HgRCBDIENQRABEEEQgQ4BDUEIABCAGwAYQBuAGsAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAMgRLBEUEPgQ0BDgEQgQgADcEMAQgAD8EQAQ1"+
        "BDQENQQ7BEsEIAA6BDAEQAQ8BDAEPQQwBCAAOAQ7BDgEIAA/BDUEQAQ1BEEENQQ6BDAENQRCBCAAPgRBBEIEQAQ+BDIEPgQ6BCAAOwQ4BDEEPgQgAD8EQAQ4BD8EQwRB"+
        "BDoELgABE0QAZQBwAGEAcgB0AHUAcgBlAABNHQRDBDYEPQQwBCAAOgQ+BD0ERgQ1BDIEMARPBCAARARABDUENwQwBCAAQQQgAD8EOwQ+BEEEOgQ4BDwEIABCBD4EQARG"+
        "BD4EPAQuAAFbIgRABDUEMQRDBDUEQgRBBE8EIAA/BEAEMAQyBD4EQAQ1BDYEQwRJBDAETwQgAEQEQAQ1BDcEMAQgAEEEIAAyBEAEMARJBDUEPQQ4BDUEPAQgAEMATABX"+
        "AC4AAYC5HwRABD4EMgQ1BEAETARCBDUEIABEAC4AIAASBCAATQRCBD4EOQQgADIENQRABEEEOAQ4BCAAPQRDBDYEPQQwBCAARgQ4BDsEOAQ9BDQEQAQ4BEcENQRBBDoE"+
        "MARPBCAARARABDUENwQwBCAAQQQgAD8EOwQ+BEEEOgQ4BDwEIABCBD4EQARGBD4EPAQgADEENQQ3BCAAQwQzBDsEPgQyBD4EMwQ+BCAAQAQwBDQEOARDBEEEMAQuAAFh"+
        "FAQ7BDgEPQQwBCAAQAQ1BDYEQwRJBDUEOQQgAEcEMARBBEIEOAQgADwENQQ9BEwESAQ1BCAAMwQ7BEMEMQQ4BD0ESwQgAEQEQAQ1BDcENQRABD4EMgQwBD0EOARPBC4A"+
        "AWMhBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAANAQyBDgENgQ1BD0EOAQ5BC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAEgEMAQzBCAAOAQgADIEQAQ1BDcEMAQ9BDgE"+
        "NQQuAAFPIQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgAD4EQgRABDUENwQ6BD4EMgQgAD0EMARABEMENgQ9BD4EMwQ+BCAAMgQ4BEIEOgQwBC4AAWMUBDsETwQgAFIA"+
        "YQBtAHAAIABvAG4AIABTAGgAYQBwAGUAIAA9BEMENgQ1BD0EIAA3BDAEPAQ6BD0EQwRCBEsEOQQgADIEPQQ1BEgEPQQ4BDkEIAA/BEAEPgRFBD4ENAQuAAF5IQQ7BDgE"+
        "SAQ6BD4EPAQgADQEOwQ4BD0EPQQ+BDUEIAAyBEAENQQ3BDAEPQQ4BDUEIAA/BD4EIAA6BD4EPQRCBEMEQARDBC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAEMEMwQ+BDsE"+
        "IAA4BCAASAQwBDMEIABaAC4AAX0fBEAENQQyBEsESAQ1BD0EIAA7BDgEPAQ4BEIEIAA0BDIEOAQ2BDUEPQQ4BDkEIABSAGEAbQBwACAAbwBuACAAUwBoAGEAcABlAC4A"+
        "IAAfBEAEPgQyBDUEQARMBEIENQQgAEMEMwQ+BDsEIAA4BCAASAQwBDMEIABaAC4AAXFSAGEAbQBwACAAbwBuACAAUwBoAGEAcABlACAAMgRLBEUEPgQ0BDgEQgQgADcE"+
        "MAQgADMEQAQwBD0EOARGBEMEIAA7BDgEMQQ+BCAANwQwBDQENQQyBDAENQRCBCAAPgRBBEIEQAQ+BDIEPgQ6BC4AAVEdBDUEIAA/BD4ENARCBDIENQRABDYENAQ1BD0E"+
        "MAQgADQEOwQ4BD0EMAQgAEEEPwRDBEEEOgQwBCAAPwQ+BCAAOgQ+BD0EQgRDBEAEQwQuAAF/IQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgADIEOARCBDoEPgQyBCAA"+
        "MgRABDUENwQwBD0EOARPBC4AIAAfBEAEPgQyBDUEQARMBEIENQQgADQEOAQwBDwENQRCBEAELAAgAEMEMwQ+BDsEIAA4BCAASAQwBDMEIABaAC4AAYCpIQQ7BDgESAQ6"+
        "BD4EPAQgADwEPQQ+BDMEPgQgAD4EQgRABDUENwQ6BD4EMgQgADIEQAQ1BDcEMAQ9BDgETwQuACAAIQQ9BDgEPAQ4BEIENQQgAEwAaQBuAGUAYQByAGkAegBlACAASABl"+
        "AGwAaQB4ACAAOAQ7BDgEIAA/BEAEPgQyBDUEQARMBEIENQQgAEgEMAQzBCAAWgAgADgEIABDBDMEPgQ7BC4AAYD3HgRCBDIEPgQ0BCAAPwQ+BCAANARDBDMENQQgAD0E"+
        "NQQgAD8EPgQ8BDUESQQwBDUEQgRBBE8EIAAyBCAAOgQwBEAEPAQwBD0ENQQgADgEOwQ4BCAAPQQwBEAEQwRIBDAENQRCBCAANwQwBDcEPgRABC4AIAAfBEAEPgQyBDUE"+
        "QARMBEIENQQgAFIAZQB0AHIAYQBjAHQAIAAvACAARgBpAG4AYQBsACwAIABSAGEAZABpAHUAcwAsACAAQQByAGMAIABBAG4AZwBsAGUAIAA4BCAATQBpAG4AaQBtAHUA"+
        "bQAgAEMAbABlAGEAcgBhAG4AYwBlAC4AAYCtEgRLBEEEPgRCBDAEIAA+BEIEMgQ+BDQEMAQgAD8EQAQ1BDIESwRIBDAENQRCBCAAQwBsAGUAYQByAGEAbgBjAGUALgAg"+
        "ACMEPAQ1BD0ETARIBDgEQgQ1BCAAUgBlAHQAcgBhAGMAdAAgAJIhIABIAGUAaQBnAGgAdAAgADgEOwQ4BCAAQwQyBDUEOwQ4BEcETARCBDUEIABDAGwAZQBhAHIAYQBu"+
        "AGMAZQAuAAFFHwRABD4EMgQ1BEAETARCBDUEIAAxBDUENwQ+BD8EMARBBD0EQwROBCAAMgRLBEEEPgRCBEMEIAA4BCAATQBDAFMALgABZyEEOwQ4BEgEOgQ+BDwEIAA8"+
        "BD0EPgQzBD4EIAAyBDgEQgQ6BD4EMgQgADIEQAQ1BDcEMAQ9BDgETwQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA/BDAEQAQwBDwENQRCBEAESwQuAAFXHwRABD4EMgQ1"+
        "BEAETARCBDUEIAA0BDsEOAQ9BEMEIAA4BCAAQwQzBD4EOwQgAD0EMAQ6BDsEPgQ9BD0EPgQzBD4EIAAyBEAENQQ3BDAEPQQ4BE8ELgABMx0ENQQ4BDcEMgQ1BEEEQgQ9"+
        "BEsEOQQgAEIEOAQ/BCAAMgRABDUENwQwBD0EOARPBC4AARNRAE0AXwBTAFAASQBSAEEATAAAOx0EQwQ2BD0EMAQgAD4EPwQ1BEAEMARGBDgETwQgAFMAUABJAFIAQQBM"+
        "AF8AUABPAEMASwBFAFQALgABQx0EMAQ3BD0EMARHBEwEQgQ1BCAAPwQ7BD4EQQQ6BEMETgQgADoEPgQ9BEYENQQyBEMETgQgAEQEQAQ1BDcEQwQuAAGA4y0EQgQ+BCAA"+
        "PgQ/BDUEQAQwBEYEOARPBCAAOAQ3BCAAQQRCBDAEQAQ+BDMEPgQgAEgEMAQxBDsEPgQ9BDAEIAAxBDUENwQgAD0EMARBBEIEQAQ+BDUEOgQuACAAIQQ+BDcENAQwBDkE"+
        "QgQ1BCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAgADgENwQgAFEATQBfAFMAUABJAFIAQQBMACAAVgAxAC4AMQA0ACAAOAQgAEMEOgQwBDYEOARCBDUEIAA/BDAE"+
        "QAQwBDwENQRCBEAESwQgADIEIABOAFgALgABI04AWAAgAD0ENQQgADIESwQ0BDAEOwQgAD8EQwRCBEwELgABD3MAcABpAG4AZABsAGUAAA1BAGMAdABpAHYAZQAAGXMA"+
        "cABpAG4AZABsAGUAXwBtAG8AZABlAAAHUgBQAE0AACNzAHAAaQBuAGQAbABlAF8AZABpAHIAZQBjAHQAaQBvAG4AAAdDAEwAVwAAG3MAcABpAG4AZABsAGUAXwBzAHAA"+
        "ZQBlAGQAACdzAHAAaQBuAGQAbABlAF8AbQBhAHgAaQBtAHUAbQBfAHIAcABtAACAqRIEIAA/BEMEQgQ4BCAANQRBBEIETAQgADQEPgQ/BD4EOwQ9BDgEQgQ1BDsETAQ9"+
        "BEsENQQgADoEPgQ8BDAEPQQ0BEsELgAgACMEMQQ1BEAEOARCBDUEIABVAEQARQAgADgEIAA9BDUEQQRCBDAEPQQ0BDAEQARCBD0ESwQ1BCAAQQQ+BDEESwRCBDgETwQg"+
        "ADgENwQgAD4EPwQ1BEAEMARGBDgEOAQuAAE9TgBYACAAPQQ1BCAAMgQ1BEAEPQRDBDsEIAA/BEMEQgRMBCAANAQ7BE8EIAA+BEcEOARBBEIEOgQ4BC4AAUUdBDUEIABD"+
        "BDQEMAQ7BD4EQQRMBCAAPwRABD4EMgQ1BEAEOARCBEwEIAA+BEcEOARBBEIEOgRDBCAAPwRDBEIEOAQuAAFJHgRBBEIEMAQ7BDgEQQRMBCAAQQQ+BDEESwRCBDgETwQg"+
        "AD8EPgQ8BDgEPAQ+BCAAPAQwBEAEOgQ1BEAEPgQyBCAATgBYAC4AATlOAFgAIAA9BDUEIAAyBEsENAQwBDsEIAA/BEMEQgRMBCAANAQ7BE8EIAA3BDAEPwQ4BEEEOAQu"+
        "AAF3TgBYACAAPQQ1BCAAPwQ+BDQEQgQyBDUEQAQ0BDgEOwQgADQEPgQ/BEMEQQQ6BDgEIAA0BEMEMwQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA/BDAEQAQwBDwENQRC"+
        "BEAESwQgAD4EPwQ1BEAEMARGBDgEOAQuAAE/TgBYACAAOAQ3BDwENQQ9BDgEOwQgADoEPgQ7BDgERwQ1BEEEQgQyBD4EIAA0BDIEOAQ2BDUEPQQ4BDkELgABXR4EMQQ9"+
        "BDAEQARDBDYENQQ9BEsEIAA/BD4EQQRCBD4EQAQ+BD0EPQQ4BDUEIAA6BD4EPAQwBD0ENARLBCAAPwQ1BEAENQQ0BCAAQQQ/BDgEQAQwBDsETAROBC4AAXEdBDUEQgQg"+
        "ADoEPgQ8BDAEPQQ0BEsEIAA+BDEEPgRABD4EQgQ+BDIEIABBBD8EOARABDAEOwQ4BC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAD8EPgQ0BDoEOwROBEcENQQ9BDgENQQg"+
        "AEQATABMAC4AAVMfBEAEPgQyBDUEQARMBEIENQQgAD4EMQQ+BEAEPgRCBEsEIAA4BCAAPQQwBD8EQAQwBDIEOwQ1BD0EOAQ1BCAASAQ/BDgEPQQ0BDUEOwRPBC4AATFO"+
        "AFgAIAA4BDcEPAQ1BD0EOAQ7BCAAQgQ4BD8EIAA0BDIEOAQ2BDUEPQQ4BE8EIAABbx8EQAQ+BDIENQRABDoEMAQgADoEPgQ+BEAENAQ4BD0EMARCBCAAOAQ7BDgEIAA/"+
        "BD4ENAQwBEcEOAQgAD8EPgRBBDsENQQgADcEMAQ/BDgEQQQ4BCAAPQQ1BCAAPwRABD4EOQQ0BDUEPQQwBC4AAYCDTgBYACAAOAQ3BDwENQQ9BDgEOwQgAEcEOARBBDsE"+
        "PgQgADIEOARCBDoEPgQyBCwAIABGBDUEPQRCBEAELAAgAD4EQQRMBCAAOAQ7BDgEIAA6BD4EPQQ1BEYEIAAyBDgEPQRCBD4EMgQ+BDMEPgQgADQEMgQ4BDYENQQ9BDgE"+
        "TwQuAAE1TgBYACAAOAQ3BDwENQQ9BDgEOwQgAD8EMARABDAEPAQ1BEIEQARLBCAANARDBDMEOAQuAAFBFwQwBD8EOARBBEwEIAA+BD8ENQRABDAERgQ4BDgEIAA9BDUE"+
        "IAA/BD4ENARCBDIENQRABDYENAQ1BD0EMAQuAAETHgQ/BDUEQAQwBEYEOARPBCAAAUMgADMEPgRCBD4EMgQwBC4AIAAfBDUEQAQ1BEEERwRRBEIEIABHBDUEQAQ1BDcE"+
        "IABHAGUAbgBlAHIAYQB0AGUALgABDy0EQgQwBD8EIAAUICAAARUfBEAEPgQzBEAEMAQ8BDwEMAQgAAEbIAAgACAAtwAgACAAIAAcBDUEQgQ+BDQEIAABIyAAIAAgALcA"+
        "IAAgACAAEwQ1BD4EPAQ1BEIEQAQ4BE8EIAABFxgEPQRBBEIEQARDBDwENQQ9BEIEIAABESAAIAAgALcAIAAgACAA2AABFSAAPAQ8BCAAIAAgALcAIAAgACAAARMSBEEE"+
        "QgRABDUERwQ9BD4ENQQBER8EPgQ/BEMEQgQ9BD4ENQQBR1MAcABpAHIAYQBsACAAUABvAGMAawBlAHQAIAAgACAAtwAgACAAIABaACAAMwRABDAEPQQ4BEYEIAAyBCAA"+
        "TQBDAFMAIAABNyAAIAAgALcAIAAgACAAFwQwBDQEMAQ9BD0ESwRFBCAAPwQ7BD4EQQQ6BD4EQQRCBDUEOQQgAAEbIAAgACAAtwAgACAAIABaACAANAQ9BDAEIAABFR8E"+
        "PgQgADoEPgQ9BEIEQwRABEMEASsfBEAETwQ8BD4EQwQzBD4EOwRMBD0EMARPBCAAQQQ/BDgEQAQwBDsETAQBISEEPwQ4BEAEMAQ7BEwEIAAQBEAERQQ4BDwENQQ0BDAE"+
        "AR0gACAAIAC3ACAAIAAgABMEQAQwBD0EOARGBCAAASEgACAAIAC3ACAAIAAgACMERwQwBEEEQgQ6BD4EMgQgAAEhIAAgACAAtwAgACAAIAAUBDIEOAQ2BDUEPQQ4BDkE"+
        "IAABJ1oAIAAyBCAATQBDAFMAIAAgACAAtwAgACAAIAASBDUEQARFBCAAAS8gACAAIAC3ACAAIAAgABQEPQQ+BCAAQQQgAD8EQAQ4BD8EQwRBBDoEPgQ8BCAAARsgACAA"+
        "IAC3ACAAIAAgAB4EQgQyBD4ENAQgAAENKAQwBDMEIABaACAAASEgADwEPAQgACAAIAC3ACAAIAAgACEEOwQ+BFEEMgQgAAEdIAAgACAAtwAgACAAIAAoBDAEMwQgAFgA"+
        "WQAgAAEXIAA8BDwEIAAoADcEMAQ0BDAEPQQgAAEDKQAAJR8EQAQ4BD8EQwRBBDoEIAA9BDAEIABBBEIENQQ9BDoEQwQgAAEjIAA8BDwEIAAgACAAtwAgACAAIAAdBDAE"+
        "IAA0BD0EPgQgAAEvIAA8BDwEIAAgACAAtwAgACAAIAAeBDEERQQ+BDQEIABBBEIENQQ9BDoEOAQgAAERMgRLBDoEOwROBEcENQQ9BAEPMgQ6BDsETgRHBFEEPQQBD1IA"+
        "IAAyBCAAWABZACAAARUQBDQEMAQ/BEIEOAQyBD0ESwQ5BAEbJAQ4BDoEQQQ4BEAEPgQyBDAEPQQ9BEsEOQQBPyAAIAAgALcAIAAgACAAJwQwBEEEQgRMBCAAQAQwBDQE"+
        "OARDBEEEPgQyBCAAQwQ8BDUEPQRMBEgENQQ9BDAEAR8SBDgEPQRCBD4EMgQ+BDUELAAgAEYENQQ9BEIEQAQBIx0EMAQ6BDsEPgQ9BD0EPgQ1BCwAIAA9BDAERwQwBDsE"+
        "PgQBKRIENQRABEIEOAQ6BDAEOwRMBD0EPgQ1BCwAIAA9BDAERwQwBDsEPgQBKx8EPgQgAEIEQAQwBDUEOgRCBD4EQAQ4BDgELAAgAD0EMARHBDAEOwQ+BAEZIABYAFkA"+
        "IAAyBCAATQBDAFMAIAAgACAAAQ8gACAAIAC3ACAAIAAgAAEJEAQyBEIEPgQBHxIESwQxBEAEMAQ9BD4EIAAyBEAEQwRHBD0EQwROBAE1TwB1AHQAdwBhAHIAZAAgALcA"+
        "IAAYBDcEIABGBDUEPQRCBEAEMAQgAD0EMARABEMENgRDBAEvSQBuAHcAYQByAGQAIAC3ACAAIQQ9BDAEQARDBDYEOAQgADIEPQRDBEIEQARMBAFHJwQ1BEAEPQQ+BDIE"+
        "PgQ5BCAAQAQ1BDYEOAQ8BCAAtwAgAB0EMARABDAEQQRCBDAETgRJBDgEOQQgAEgEMAQzBCAAWABZAAFDQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgALcA"+
        "IAASBEUEPgQ0BCAAPwQ+BCAANARDBDMENQQgAFIAAQcgALcAIAABA7AAAQ0SBDgEPQRCBCAA2AABJSAAPAQ8BCAAIAAgALcAIAAgACAAIwQzBD4EOwQgADQEPgQgAAE5"+
        "sAAgACAAIAC3ACAAIAAgABIESwRFBD4ENAQgAD8EPgQgADoEMARBBDAEQgQ1BDsETAQ9BD4EOQQBPVIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUAIAAgACAAtwAgACAA"+
        "IAAdBDAEOgQ7BD4EPQQgADQEPgQgAAEzsAAgACAAIAC3ACAAIAAgABwEOAQ9BDgEPAQwBDsETAQ9BEsEOQQgAD8EQwRCBEwEIAABByAAPAQ8BAEXFAQ7BDgEPQQwBCAA"+
        "RQQ+BDQEMAQgAAEbIAQwBDQEOARDBEEEIAAyBDgEPQRCBDAEIAABIyAAPAQ8BCAAIAAgALcAIAAgACAAHQQwBDoEOwQ+BD0EIAABH7AAIAAgACAAtwAgACAAIAAQBDcE"+
        "OAQ8BEMEQgQgAAEFUwAgAAAhIAA+BDEELwA8BDgEPQQgACAAIAC3ACAAIAAgAEYAIAABLyAAPAQ8BC8APAQ4BD0EIAAgACAAtwAgACAAIAAdBDAEIAAyBEUEPgQ0BDUE"+
        "IAABDyAAPAQ8BC8APAQ4BD0EAWMiBEAEMAQ1BDoEQgQ+BEAEOARPBCAAPwRABD4EMgQ1BEAENQQ9BDAELgAgABQEPgQ/BEMEQQQ6BDgEIAAyBD0EQwRCBEAETAQgADgE"+
        "IAA9BDAEQARDBDYEQwQgAD8EPgQgAAEJIAA8BDwELgABgMcfBEAEPgQzBEAEMAQ8BDwEPQQ+BDMEPgQgAEEEPgRFBEAEMAQ9BDUEPQQ4BE8EIAA0BDUEQgQwBDsEOAQg"+
        "AD0ENQRCBC4AIAAfBD4EQQQ7BDUEIAA4BDcEPAQ1BD0ENQQ9BDgEOQQgAD8EQAQ+BDIENQRABEwEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA4"+
        "BCAANwQwBD8EQwRBBEIEOARCBDUEIABHAGUAbgBlAHIAYQB0AGUALgABgOMfBDUEQAQ1BDQEIAAyBEsEMgQ+BDQEPgQ8BCAAIwQfBCAAPwRABD4EMgQ1BEAETARCBDUE"+
        "IAAyBCAATgBYACAAQQRKBFEEPAQgADwEMARCBDUEQAQ4BDAEOwQwBCwAIAA+BEEEQgQwBEIEOgQ4BCwAIAA/BDUEQAQ1BEUEPgQ0BEsEIAA4BCAAQQRCBD4EOwQ6BD0E"+
        "PgQyBDUEPQQ4BE8EIABBBCAANAQ1BEIEMAQ7BEwETgQsACAAPgQ/BEAEMAQyBDoEPgQ5BCAAOAQgAD4EQQQ9BDAEQQRCBDoEPgQ5BC4AAVsfBDAEQAQwBDwENQRCBEAE"+
        "SwQgAFYAMQAuADEANAAgADcEMAQ0BDAETgRCBEEETwQgADIEIABBBDAEPAQ+BDkEIAA+BD8ENQRABDAERgQ4BDgEIABOAFgALgABIR4EMQQ9BD4EMgQ4BEIENQQgAEAE"+
        "MARBBEcEUQRCBC4AAS8SBEsEMQQ1BEAEOARCBDUEIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUAC4AARUfBDAEQAQwBDwENQRCBEAESwQgAAFtIQQ9BDgEPAQ4BEIE"+
        "NQQgADEEOwQ+BDoEOARABD4EMgQ6BEMEIAA/BEMEQgQ4BCAAMgQgAE4AWAAsACAARwRCBD4EMQRLBCAAOAQ3BDwENQQ9BDgEQgRMBCAAPgQ/BDUEQAQwBEYEOAROBC4A"+
        "AWEfBEAEPgQyBDUEQARMBEIENQQgAEIEOAQ/BCAAPgQ/BDUEQAQwBEYEOAQ4BCAAOAQgADUEUQQgAEAEPgQ0BDgEQgQ1BDsETARBBDoEOAQ1BCAAMwRABEMEPwQ/BEsE"+
        "LgABcxIEIAA+BD8ENQRABDAERgQ4BDgEIAA+BEIEQQRDBEIEQQRCBDIEQwQ1BEIEIABQAG8AcwB0AFQAbwBvAGwAUABhAHQAaABFAHgAaQB0ACAAUQBNAF8AUwBQAEkA"+
        "UgBBAEwAXwBQAEwAQQBOAEEAUgAuAAERRwBlAG4AZQByAGEAdABlAAA1TgBYACAAPQQ1BCAAPwQ+BDQEQgQyBDUEQAQ0BDgEOwQgAD8ENQRABDUEQQRHBFEEQgQuAAEf"+
        "JwRCBDUEPQQ4BDUEIAA0BDIEOAQ2BDUEPQQ4BDkEASUfBEAEPgQyBDUEQAQ6BDAEIAA3BDAEMgQ1BEAESAQ1BD0EMAQBVx4EQgQ6BDAEQgQgAD0ENQQgAD8EPgQ0BEIE"+
        "MgQ1BEAENgQ0BFEEPQQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA0BDUEQAQ1BDIEPgQgAEMAQQBNAC4AAScYBDcEPAQ1BD0ENQQ9BDgETwQgAD4EQgQ8BDUEPQQ1BD0E"+
        "SwQuAAFDHwRABD4EMgQ1BEAETARCBDUEIABABDUENwRDBDsETARCBDAEQgQgAD4EQgQ8BDUEPQRLBCAAMgQgAEMAQQBNAC4AASEfBEAEPgQyBDUEQAQ6BDAEIABDBEEE"+
        "OwQ+BDIEOAQ5BAEbUQBNAF8AUwBQAF8AVgBFAFIAUwBJAE8ATgAADVEATQBfAFMAUABfAAAnHwRABD4EMgQ1BEAETARCBDUEIAA/BDAEQAQwBDwENQRCBEAEIAABD1YA"+
        "RQBSAFMASQBPAE4AAIClEgRLBDQENQQ7BDgEQgQ1BCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAgADIEIAA9BDAEMgQ4BDMEMARCBD4EQAQ1BCAAOAQgADcEMAQ/"+
        "BEMEQQRCBDgEQgQ1BCAATgBYAF8AUwBwAGkAcgBhAGwAXwBQAG8AYwBrAGUAdAAuAGMAcwAgADQEOwRPBCAAPQQwBEEEQgRABD4EOQQ6BDgELgABCU0ATwBEAEUAAAtF"+
        "AE4AVABSAFkAAAtDAEwASQBNAEIAAAtGAEkAWABFAEQAAA1GAEkATgBJAFMASAAAB1AAQwBUAAAJUwBUAEUAUAAAC0QARQBQAFQASAAABUQAWgAADUIATwBUAFQATwBN"+
        "AAAJUwBJAEQARQAACUYARQBFAEQAAA1QAEwAVQBOAEcARQAACVMAQQBGAEUAAAtCAEwARQBOAEQAAAtBAE4ARwBMAEUAAANSAAAHUgBVAE4AAAVBAFoAAA1NAEEATgBV"+
        "AEEATAAAA1gAAANZAAAVTwBWAEUAUgBSAEkARABFAF8AWgAAC0YATABPAE8AUgAABQ0ACgAAAwoAAA0UBD0EPgQgAFoAIAABHyAAIAAgALcAIAAgACAAEgRFBD4ENAQg"+
        "AFgAWQAgAAEVEwQ1BD4EPAQ1BEIEQAQ4BE8EIAABFT0ENQQgADIESwQxBEAEMAQ9BDAEARsgACAAIAC3ACAAIAAgACQEQAQ1BDcEMAQgAAEREwQ7BEMEMQQ4BD0EMAQg"+
        "AAEbIAAgACAAtwAgACAAIAAoBDAEMwQgAFoAIAABFSAAIAAgALcAIAAgACAAWABZACAAAQclACAARAAAEyAAIAAgALcAIAAgACAAUgAgAAEREgQ4BD0EQgQ+BDIEPgQ1"+
        "BAETHQQwBDoEOwQ+BD0EPQQ+BDUEARkSBDUEQARCBDgEOgQwBDsETAQ9BD4ENQQBHyAAIAAgALcAIAAgACAAUgAgADIEOAQ9BEIEMAQgAAEZIAAgACAAtwAgACAAIAAj"+
        "BDMEPgQ7BCAAARsgACAAIAC3ACAAIAAgABQEOwQ4BD0EMAQgAAEdIAAgACAAtwAgACAAIAAQBDcEOAQ8BEMEQgQgAAE7HQQwBEEEQgRABD4EOQRCBDUEIABTAFAASQBS"+
        "AEEATABfAFAATwBDAEsARQBUACAAMgQgAE4AWAAuAAEdMAAuACMAIwAjACMAIwAjACMAIwAjACMAIwAjAABHHQQwBDcEPQQwBEcETARCBDUEIAAzBEAEQwQ/BD8ESwQg"+
        "ADQEOwRPBCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAEzHQQwBDcEPQQwBEcETARCBDUEIAA6BD4EPQRGBDUEMgRDBE4EIABEBEAENQQ3BEMELgABQx0ENQQg"+
        "AEMENAQwBDsEPgRBBEwEIABBBD4ENwQ0BDAEQgRMBCAATQQ7BDUEPAQ1BD0EQgRLBCAAPgQ6BD0EMAQuAAEJRQBEAEkAVAAAKx4ESAQ4BDEEOgQwBCAATQQ7BDUEPAQ1"+
        "BD0EQgQwBCAAPgQ6BD0EMAQgAAENUwBUAEEAVABJAEMAAA1CAFUAVABUAE8ATgAAEUMATwBNAEIATwBCAE8AWAAALRIESwQxBDUEQAQ4BEIENQQgADMEQARDBD8EPwRD"+
        "BCAAQQQgAE0AQwBTACYgAQPYAAEHIAAgACAAADsdBDUEIAA+BD8EQAQ1BDQENQQ7BFEEPQQgAEAEMAQxBD4ERwQ4BDkEIAA8BD4EPQQ4BEIEPgRABC4AARFTAGUAZwBv"+
        "AGUAIABVAEkAAB0aBD4EPwQ4BEAEPgQyBDAEQgRMBCAAMgRBBFEEAQ8XBDAEOgRABEsEQgRMBAEtEwQ1BD4EPAQ1BEIEQAQ4BE8EIAA4BCAAOAQ9BEEEQgRABEMEPAQ1"+
        "BD0EQgQBFRQEPQQ+BCAAWgAsACAATQBDAFMAASdGAGwAbwBvAHIAIAC3ACAAWgAgADQEPQQwBCAAMgQgAE0AQwBTAAEdEgQ1BEAERQQgAD8EPgQgAEIEPgRHBDoENQQm"+
        "IAETHwRABD4EMwRABDAEPAQ8BDAEAQscBDUEQgQ+BDQEAR8TBDUEPgQ8BDUEQgRABDgETwQgALcAIABNAEMAUwABCyQEQAQ1BDcEMAQBG1MAcABpAHIAYQBsACAAUABv"+
        "AGMAawBlAHQAACtDAHUAdAAgAFAAYQB0AHQAZQByAG4AIAC3ACAAQQQ/BDgEQAQwBDsETAQBKVMAcABpAHIAYQBsACAAUABvAGMAawBlAHQAIAC3ACAAEAQyBEIEPgQB"+
        "HRoEQARDBDMEIAC3ACAAEARABEUEOAQ8BDUENAQBLxoEMgQwBDQEQAQwBEIEIAAvACAAPwRABE8EPAQ+BEMEMwQ+BDsETAQ9BDgEOgQBLx8EPgQgADoEPgQ9BEIEQwRA"+
        "BEMEIABBBCAAPgRBBEIEQAQ+BDIEOgQwBDwEOAQBGSQEQAQ1BDcENQRABD4EMgQwBD0EOAQ1BAENKAQwBDMEIABYAFkAAQUyADUAAA8VBDQEOAQ9BDgERgRLBAEFPAQ8"+
        "BAEXEwQ7BEMEMQQ4BD0EMAQsACAAPAQ8BAETKAQwBDMEIABaACwAIAA8BDwEAQMxAAAVUgAgADIEIABYAFkALAAgADwEPAQBAzMAABUhBDoEQARDBDMEOwQ1BD0EOARP"+
        "BAEVEAQ0BDAEPwRCBDgEMgQ9BEsENQQBGyQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDUEAScXBDAENwQ+BEAEIAA9BDAENAQgAEIENQQ7BD4EPAQsACAAPAQ8BAEFMQAw"+
        "AAAVIQRCBDUEPQQ6BDAELAAgADwEPAQBAzAAAA8UBD0EPgQsACAAPAQ8BAEpHgQxBEUEPgQ0BCAAQQRCBDUEPQQ6BDgEIAAyBCAAOgQ+BD0ERgQ1BAEjEgRABDUENwQw"+
        "BD0EOAQ1BCAAOAQgAEAENQQ2BDgEPARLBAEZIgQ4BD8EIAAyBEAENQQ3BDAEPQQ4BE8EASUdBDAEOgQ7BD4EPQQ9BD4ENQQgALcAIAA3BDgEMwQ3BDAEMwQBGVgAWQAg"+
        "ADIEIABNAEMAUwAsACAAPAQ8BAEXIgQ+BEcEOgQwBCAAMgQgAE4AWAAmIAEXUgAgADIEOAQ9BEIEMAQsACAAPAQ8BAEDMgAAEx0EMAQ6BDsEPgQ9BCwAIACwAAETFAQ7"+
        "BDgEPQQwBCwAIAA8BDwEAQM2AAATEAQ3BDgEPARDBEIELAAgALAAARNTACwAIAA+BDEELwA8BDgEPQQBE0YALAAgADwEPAQvADwEOAQ9BAEfRgAgADIERQQ+BDQEMAQs"+
        "ACAAPAQ8BC8APAQ4BD0EAR8iBEAEMAQ1BDoEQgQ+BEAEOARPBCAAMgQgAFgAWQABdSEEOAQ9BDgEOQQgABQgIAA/BEMEQgRMBCAARgQ1BD0EQgRABDAEIAAgACAAIAAg"+
        "ACAAtwAgACAAIAAgACAAIAAeBEAEMAQ9BDYENQQyBEsEOQQgABQgIAAyBEUEPgQ0BCAAOAQgAD4EQQRCBDAEQgQ+BDoEAYCBEgQgAD4EOgQ9BDUEIABOAFgAIAA+BEEE"+
        "QgQwBDIETARCBDUEIABGAG8AbABsAG8AdwAgAFAAYQByAHQAIAA4BCAARgBsAG8AbwByACAATwBuAGwAeQAuACAAKAQwBDMEIAA3BDAENAQwBFEEQgRBBE8EIAA3BDQE"+
        "NQRBBEwELgABDR4EQgRHBFEEQgQmIAEVIAQwBEEEQQRHBDgEQgQwBEIETAQBFx8ENQRABDUEQQRHBDgEQgQwBEIETAQBIx8EPgRBBEIEQAQ+BDgEQgRMBCAAQQQ/BDgE"+
        "QAQwBDsETAQBEyEEPgRFBEAEMAQ9BDgEQgRMBAENHgRCBDwENQQ9BDAEAR8dBDAERwQwBDsEPgQgADIEQAQ1BDcEMAQ9BDgETwQBFyYENQQ9BEIEQAQgADIEOAQ9BEIE"+
        "MAQBDSAAtwAgAE0AQwBTAAEPIAC3ACAAEAQyBEIEPgQBExoEPgQ9BEIEQwRABD4EMgQgAAEhIAAgACAAtwAgACAAIABaACAAMwRABDAEPQQ4BEYEIAABLSAEMAQ3BD0E"+
        "SwQ1BCAAQQQ/BD4EQQQ+BDEESwQgADcEMAQ0BDAEPQQ4BE8EASEfBDsEPgRBBDoEPgRBBEIETAQgADcEMAQ0BDAEPQQwBAEbEAQyBEIEPgQ/BDsEPgRBBDoEPgRBBEIE"+
        "TAQBSRIESwRBBD4EQgRDBCAANAQ9BDAEIAA3BDAENAQwBFEEQgQgAEYAbABvAG8AcgAgADIEIAA+BD8ENQRABDAERgQ4BDgELgAgAAFrqwAUBD0EPgQgAFoAuwAgAD8E"+
        "PgQgAEMEPAQ+BDsERwQwBD0EOAROBCAAQQQ+BDIEPwQwBDQEMAQ1BEIEIABBBCAAPwQ7BD4EQQQ6BD4EQQRCBEwETgQgADoEPgQ9BEIEQwRABDAELgAgAAGAuSMEOgQw"+
        "BDYEOARCBDUEIAA+BDEENQQgADoEPgQ+BEAENAQ4BD0EMARCBEsEIAAyBEUEPgQ0BDAEIAAyBCAATQBDAFMAIAA4BDsEOAQgAD4EQQRCBDAEMgRMBEIENQQgAD4EMQQ1"+
        "BCAAPwRDBEEEQgRLBDwEOAQuACAAEAQ3BDgEPARDBEIEIAA+BEIEQQRHBDgEQgRLBDIEMAQ1BEIEQQRPBCAAPgRCBCAAKwBYACAATQBDAFMALgABgRsUBDsETwQgAD8E"+
        "OwQ+BEEEOgQ+BDMEPgQgADQEPQQwBCAAOAQgADIENQRABEIEOAQ6BDAEOwRMBD0ESwRFBCAAQQRCBDUEPQQ+BDoELgAgABIEQQQ1BCAAMgQ9BEMEQgRABDUEPQQ9BDgE"+
        "NQQgADMEQAQwBD0EOARGBEsEIAA4BEEEOgQ7BE4ERwQwBE4EQgRBBE8ELgAgAB8ENQRABDUENAQgADIESwQyBD4ENAQ+BDwEIAAjBB8EIAA/BEAEPgQyBDUEQARMBEIE"+
        "NQQgADcEMAQzBD4EQgQ+BDIEOgRDBCwAIAA4BD0EQQRCBEAEQwQ8BDUEPQRCBCAAOAQgAD4EQQQ9BDAEQQRCBDoEQwQgADIEIABOAFgALgABIRcEMAQ/BD4EOwQ9BDgE"+
        "QgQ1BCAAPwQ+BDsENQQgAKsAAQW7AC4AAVEhBD0EMARHBDAEOwQwBCAAMgRLBDEENQRABDgEQgQ1BCAAMwRABEMEPwQ/BEMEIAAzBDUEPgQ8BDUEQgRABDgEOAQgAEEE"+
        "IABNAEMAUwAuAAELFAQ9BD4EIABaAAEhHwRABD4EMgQ1BEAETARCBDUEIABaACAANAQ9BDAELgABDxMEOwRDBDEEOAQ9BDAEAQsoBDAEMwQgAFoAAQsXBDAENwQ+BEAE"+
        "ARdSACAAPwQ1BEAENQRFBD4ENAQ+BDIEAQ0hBEIENQQ9BDoEMAQBBxQEPQQ+BAEPUgAgADIEOAQ9BEIEMAQBDR0EMAQ6BDsEPgQ9BAELFAQ7BDgEPQQwBAENEAQ3BDgE"+
        "PARDBEIEAQ8eBDEEPgRABD4EQgRLBAENHwQ+BDQEMARHBDAEARkfBD4ENAQwBEcEMAQgADIERQQ+BDQEMAQBD1gAIAAyBEUEPgQ0BDAEAQ9ZACAAMgRFBD4ENAQwBAFD"+
        "HwRABD4EMgQ1BEAETARCBDUEIAA6BD4EPgRABDQEOAQ9BDAEQgRLBCAAMgRFBD4ENAQwBCAAWAAgADgEIABZAC4AASUgBDAEQQRHBFEEQgQgAEIEQAQwBDUEOgRCBD4E"+
        "QAQ4BDgEJiABLR8EPgQgADoEPgQ9BEIEQwRABEMEIAC3ACAAQwRHBDAEQQRCBDoEPgQyBCAAARsgACAAIAC3ACAAIAAgACEEOwQ+BFEEMgQgAAEVEgRFBD4ENAQgAFgA"+
        "WQAgACAAIAABGyAAIAAgALcAIAAgACAAFAQ9BD4EIABaACAAAQ8oBDAEMwQgAFgAWQAgAAEZIAA8BDwEIAAgACAAIAC3ACAAIAAgACAAARMgADQEMgQ4BDYENQQ9BDgE"+
        "OQQBex4EQQQ1BDIEPgQ5BCAAMgRFBD4ENAQgAEIEQAQ1BDEEQwQ1BEIEIAA/BD4ENARFBD4ENARPBEkENQQ5BCAARARABDUENwRLBCAAOAQ7BDgEIAAzBD4EQgQ+BDIE"+
        "PgQzBD4EIAA+BEIEMgQ1BEAEQQRCBDgETwQuACAAATUnBDAEQQRCBEwEIABABDAENAQ4BEMEQQQ+BDIEIABDBDwENQQ9BEwESAQ1BD0EMAQuACAAAT0oBDAEMwQgAD4E"+
        "MwRABDAEPQQ4BEcENQQ9BCAANAQ7BE8EIAA/BDUEQAQ1BDoEQARLBEIEOARPBC4AIAABPxIEPgQ3BDwEPgQ2BDUEPQQgAD4EQQRCBDAEQgQ+BDoEIAAyBDQEPgQ7BEwE"+
        "IABBBEIENQQ9BDoEOAQuACAAAVUhBD4ERQRABDAEPQQ4BEIENQQgAD8EMARABDAEPAQ1BEIEQARLBCAAOAQgADIESwQ/BD4EOwQ9BDgEQgQ1BCAARwBlAG4AZQByAGEA"+
        "dABlAC4AIAABcR8EQAQ+BDIENQRABEwEQgQ1BCAAMgQgAE4AWAAgAEEESgRRBDwEIAA8BDAEQgQ1BEAEOAQwBDsEMAQgADgEIAA+BEIEQQRDBEIEQQRCBDIEOAQ1BCAA"+
        "QQRCBD4EOwQ6BD0EPgQyBDUEPQQ4BDkELgABQx0ENQQgAEMENAQwBDsEPgRBBEwEIAA+BEIEPgQxBEAEMAQ3BDgEQgRMBCAAQgRABDAENQQ6BEIEPgRABDgETgQuAAFJ"+
        "HwRABD4EMgQ1BEAETARCBDUEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADIEIAA+BD8ENQRABDAERgQ4BDgEAR0gABQgIAAUBDgEMAQzBD0EPgRBBEIE"+
        "OAQ6BDAEATUfBEAEPgQyBDUEQARMBEIENQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AATkfBEAEPgQyBDUEQAQ6BDAEIAA/BDAEQAQwBDwENQRCBEAE"+
        "PgQyBCAAOAQgAEAEMARBBEcEUQRCBAE/HgQ6BD0EPgQgAFcAaQBuAGQAbwB3AHMAIAA9BDUEIAA+BEIEOgRABEsEOwQ+BEEETAQuACAAGgQ+BDQEIAABPx0ENQQgAEME"+
        "NAQwBDsEPgRBBEwEIAA/BD4EOgQwBDcEMARCBEwEIAA/BEMEQgRMBCAAMgQgAE4AWAAuACAAAS8jBDoEMAQ2BDgEQgQ1BCAAPQQwBEcEMAQ7BD4EIAAyBEAENQQ3BDAE"+
        "PQQ4BE8EAUEjBDoEMAQ2BDgEQgQ1BCAARgQ1BD0EQgRABCAAMgQ4BD0EQgQ+BDIEPgQzBD4EIAAyBEAENQQ3BDAEPQQ4BE8EAVMjBDoEMAQ2BDgEQgQ1BCAAQgQ+BEcE"+
        "OgRDBCAAPQQwBCAAMgQ1BEAERQQ9BDUEPAQgAEMEQAQ+BDIEPQQ1BCAANwQwBDMEPgRCBD4EMgQ6BDgEAVMSBDUEQARFBCAANAQ+BDsENgQ1BD0EIAA9BDAERQQ+BDQE"+
        "OARCBEwEQQRPBCAAMgRLBEgENQQgADQEPQQwBCAAPwQ+BCAAWgAgAE0AQwBTAC4AAREwAC4AIwAjACMAIwAjACMAABcSBEsEMQQ+BEAEIAAyBEUEPgQ0BDAEARcSBEsE"+
        "MQQ+BEAEIAAyBDUEQARFBDAEARkgABQgIAAgBDUENwRDBDsETARCBDAEQgQBEyAAFCAgAB4ESAQ4BDEEOgQwBAEPGgQ+BDQEIABOAFgAIAABLRIESwQxBD4EQAQgADIE"+
        "IABOAFgAIAA3BDAEPQRPBEIELgAgABoEPgQ0BCAAAV1OAFgAIAA9BDUEIAA/BD4ENARCBDIENQRABDQEOAQ7BCAAQQQ9BE8EQgQ4BDUEIAAxBDsEPgQ6BDgEQAQ+BDIE"+
        "OgQ4BCAAOAQ9BEIENQRABEQENQQ5BEEEMAQuAAEHIAAUICAAAREgABQgIAAiBD4ERwQ6BDAEAWUeBEIEOgRABD4EOQRCBDUEIAA8BDgEOwQ7BDgEPAQ1BEIEQAQ+BDIE"+
        "QwROBCAAQwBBAE0ALQA0BDUEQgQwBDsETAQgADIEIABNAGEAbgB1AGYAYQBjAHQAdQByAGkAbgBnAC4AAUUdBDUEQgQgADAEOgRCBDgEMgQ9BD4EOQQgAD4EPwQ1BEAE"+
        "MARGBDgEOAQgAFAATABBAE4AQQBSAF8ATQBJAEwATAAuAAFlHQQ1BCAAPQQwBDkENAQ1BD0EIAA/BEAEOAQ3BD0EMAQ6BCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUA"+
        "VAAuACAAHwRABD4EMgQ1BEAETARCBDUEIABIBDAEMQQ7BD4EPQQuAAFhUwBwAGkAcgBhAGwAIABQAG8AYwBrAGUAdAAgAHwAIABMAGUAZwBhAGMAeQAgAHAAYQByAGEA"+
        "bQBlAHQAZQByAHMAIABWADEALgAwADQALQBWADEALgAwADUAIAB8ACAAAS1TAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0ACAAVgAxAC4AMQA0ACAAfAAgAAAdIAB8ACAA"+
        "UwB0AGEAbgBkAGEAcgBkACAAWABZAAAjIAB8ACAAUAByAG8AZwByAGUAcwBzAGkAdgBlACAAWABZAAAXIAB8ACAATwBwAGUAbgAgAEEAcgBjAAAVIAB8ACAATABhAHkA"+
        "ZQByAHMAIAAAEyAAfAAgAE0AbwB2AGUAcwAgAABzUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuACAAIAQwBEEERwRRBEIEIAA9BDUEIAA/BD4ENARCBDIENQRABDYE"+
        "NARRBD0ELgAgABIESwQyBD4ENAQ4BEIETAQgACMEHwQgAD0ENQQ7BEwENwRPBC4AAYDZIAAUBDIEOAQ2BDUEPQQ4BDkEIAA9BDUEQgQuACAAGARBBD8EQAQwBDIETARC"+
        "BDUEIAA/BDAEQAQwBDwENQRCBEAESwQgADgEIAA/BD4EMgRCBD4EQAQ4BEIENQQgAEcAZQBuAGUAcgBhAHQAZQAuACAAIQRCBDAEQgRDBEEEIABSAGUAcABvAHMAdAAg"+
        "ADwEPgQ2BDUEQgQgAEEEPgRFBEAEMAQ9BE8EQgRMBEEETwQgADgEIAA0BDsETwQgAD8EQwRBBEIEPgQzBD4EIAA/BEMEQgQ4BC4AATUgAB0ENQQgAEMENAQwBDsEPgRB"+
        "BEwEIAA+BEcEOARBBEIEOARCBEwEIAA/BEMEQgRMBC4AAVMdBEMENgQ9BDAEIAA+BD8ENQRABDAERgQ4BE8EIABRAE0AXwBTAFAASQBSAEEATAAgAJIhIABTAFAASQBS"+
        "AEEATABfAFAATwBDAEsARQBUAC4AAU0UBDsETwQgAD8EMARABDAEPAQ1BEIEQAQ+BDIEIAA+BEIEOgRABD4EOQRCBDUEIAA+BD8ENQRABDAERgQ4BE4EIAAyBCAATgBY"+
        "AC4AAYCzUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuACAAHwRABD4EMgQ1BEAETARCBDUEIABBBEIEMARCBEMEQQQgAD4EPwQ1BEAEMARGBDgEOAQuACAAHwRABDgE"+
        "IABSAGUAZwBlAG4AIABBBEIEMARABEsEOQQgAD8EQwRCBEwEIAA9BDUEPwRABDgEMwQ+BDQENQQ9BCAANAQ7BE8EIAAyBEsEMgQ+BDQEMAQgACMEHwQuAAFPIQQ/BDgE"+
        "QAQwBDsETAQ9BDAETwQgAD4EMQRABDAEMQQ+BEIEOgQwBCAAOgQwBEAEPAQwBD0EMAQgABQgIABWADEALgAxADQAIAAUICAAATlZAG4AawBnAFEARgBSAHYAYgBuAGwA"+
        "ZgBSAG0AOQA0AGUASABnAGcASwBGAFIASABLAFEAPQA9AAAAX2pjEoY5X0aTCVCsMoI5aQAIt3pcVhk04IkCBg0FIAIBDQ0IAAIRCBEIEQgHAAIRCBEIDQMgAA0EIAAR"+
        "CAUgAQ0RCAUAAREIDQMgAA4DKAANAgYCAyAAAQIGCAMGEhwDIAACAwYSDAcGFRERAREIAyAACAMoAAIDKAAIAwYRCAcgAgERCBEIBiACAhEUDQQGHREUAwYSGAUgAQER"+
        "CAkgAQEVEhUBERQIIAMBHREUCAgGIAINEQgNBSABAhEIByADAhEUDQ0IIAMCEQgRCA0LBhUSFQEVEhUBEQgNIAEBFRIVARUSFQERCAkgAQEVEhUBEQgJAAENFRIVAREI"+
        "CCADAREIEQgIDCADAREIDRUSGQERCAMGHQ0DBh0IByADARIYDQ0FIAERCAgJIAMRCBEIDREIBiACCBEIDQ0gAxUSFQERCBEIEQgNDAADARUSHQIIEigICAYgAhEICA0O"+
        "IAIVEhUBFRIVAREIDQIMIAMVEhUBEQgSGA0NBCABAQgIGC1EVPshGUADBhIQBwYVEhUBESADBhIkByACARIcEhAIAAIRCBEIESALIAMCEgwQESAQEQgKIAMCEQgRIBAR"+
        "CAoAAxEIEQgRCBEgAwYRIAYgAgERCA0NIAUCEQgQEQgQEQgNDQcgAgIRCBEgCSABFRIVAREUDQUgAg0NDQYgAw0NDQ0GIAIRCA0NDiABFRIVAREIFRIVAREICiACARUS"+
        "FQERCAINAAMIFRIVAREIEQgQDQ8AAhUSFQERCBUSFQERCAgVIAMVEhUBEQgVEhUBEQgVEhUBEQgNBCgAEQgDBhIhAwYSJQ4AAxUSFQESMBIpES0SMQIGDoJ0EgQgAFMA"+
        "cABlAGMAaQBmAHkAIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADIESwQxBDUEQAQ4BEIENQQgADIENQRABEUEPQQ4BDUEIAA6BEAEPgQ8BDoEOAQgADoE"+
        "MARABDwEMAQ9BDAEIAA4BCAAPgRBBEIEQAQ+BDIEOgQ+BDIEIAA4BDsEOAQgADMEQAQwBD0ETAQgADQEPQQwBCAAQQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBE4EIAAzBEAE"+
        "MAQ9BDgERgQgAD0EMAQgADIESwRBBD4EQgQ1BCAAMgQ1BEAERQQwBC4AIAAUBDsETwQgADIEPQQ1BEgEPQQ1BDkEIAA6BEAEPgQ8BDoEOAQgADwEPgQ2BD0EPgQgAD4E"+
        "QQRCBDAEMgQ4BEIETAQgAFQAbwBvAGwAIABTAGkAZABlACAAPQAgAEkAbgBzAGkAZABlAC4AIAASBD0EQwRCBEAENQQ9BD0EOAQ1BCAAOgQ+BD0EQgRDBEAESwQgADgE"+
        "QQQ6BDsETgRHBDAETgRCBEEETwQuACAAFAQ7BE8EIAAyBEUEPgQ0BDAEIABHBDUEQAQ1BDcEIAAzBD4EQgQ+BDIEPgQ1BCAAPgRCBDIENQRABEEEQgQ4BDUEIABDBDoE"+
        "MAQ2BDgEQgQ1BCAANQQzBD4EIAA+BEIENAQ1BDsETAQ9BD4EIAAyBCAAQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuACAAFAQ9BD4EIABDBDoEMAQ2BDgE"+
        "QgQ1BCAARwQ1BEAENQQ3BCAAUwBwAGUAYwBpAGYAeQAgAEYAbABvAG8AcgAuAAMGETUDBhE5BwACDRE5ETkIAAIRORE5ETkGIAERORE1BiABEQgRNQUgAQ0RNQcgAhE1"+
        "EQgNCAACEiUSPRIhCAACEjQSPRIhBCAAEjQEAAECDQogAhUREQENEUUIBSABARIxDQABARUSFQEVEhUBEQgGIAESHBIxFyAFAR0YFRIVARUSFQERCBUSSQERTQICJHEA"+
        "bQBfAHMAcABpAHIAYQBsAF8AcwBlAHQAdABpAG4AZwBzAIMqRQBWAEUATgBUACAAcQBtAF8AcwBwAGkAcgBhAGwAXwBzAGUAdAB0AGkAbgBnAHMACgB7AAoAIAAgACAA"+
        "VQBJAF8ATABBAEIARQBMACAAIgBTAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0ACIACgAgACAAIABQAEEAUgBBAE0AIABjAG8AbQBtAGEAbgBkAF8AcwB0AGEAdAB1AHMA"+
        "CgAgACAAIAB7AAoAIAAgACAAIAAgACAAVABZAFAARQAgAG8ACgAgACAAIAAgACAAIABEAEUARgBWAEEATAAgACIASQBuAGEAYwB0AGkAdgBlACIACgAgACAAIAAgACAA"+
        "IABPAFAAVABJAE8ATgBTACAAIgBBAGMAdABpAHYAZQAiACwAIgBJAG4AYQBjAHQAaQB2AGUAIgAsACIAVQBzAGUAcgAgAEQAZQBmAGkAbgBlAGQAIgAKACAAIAAgACAA"+
        "IAAgAFUASQBfAEwAQQBCAEUATAAgACIAUwB0AGEAdAB1AHMAIgAKACAAIAAgAH0ACgAgACAAIABQAEEAUgBBAE0AIABwAHIAbwBnAHIAZQBzAHMAaQB2AGUAXwB4AHkA"+
        "CgAgACAAIAB7AAoAIAAgACAAIAAgACAAVABZAFAARQAgAGIACgAgACAAIAAgACAAIABEAEUARgBWAEEATAAgACIARgBBAEwAUwBFACIACgAgACAAIAAgACAAIABVAEkA"+
        "XwBMAEEAQgBFAEwAIAAiAFAAcgBvAGcAcgBlAHMAcwBpAHYAZQAgAFMAdABlAHAAbwB2AGUAcgAiAAoAIAAgACAAfQAKACAAIAAgAFAAQQBSAEEATQAgAGwAaQBuAGUA"+
        "YQByAF8AaABlAGwAaQB4AAoAIAAgACAAewAKACAAIAAgACAAIAAgAFQAWQBQAEUAIABiAAoAIAAgACAAIAAgACAARABFAEYAVgBBAEwAIAAiAEYAQQBMAFMARQAiAAoA"+
        "IAAgACAAIAAgACAAVQBJAF8ATABBAEIARQBMACAAIgBMAGkAbgBlAGEAcgBpAHoAZQAgAEgAZQBsAGkAeAAiAAoAIAAgACAAfQAKAH0ABQABARJRCQADARJVEjESEAcA"+
        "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"+
        "AR0FDgUgAQ4dBQgBAAgAAAAAAB4BAAEAVAIWV3JhcE5vbkV4Y2VwdGlvblRocm93cwEAANwRAgAAAAAAAAAAAP4RAgAAIAAAAAAAAAAAAAAAAAAAAAAAAAAAAADwEQIA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAX0NvckRsbE1haW4AbXNjb3JlZS5kbGwAAAAAAP8lACAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAQAAAAGAAAgAAAAAAAAAAA"+
        "AAAAAAAAAQABAAAAMAAAgAAAAAAAAAAAAAAAAAAAAQAAAAAASAAAAFggAgBUAgAAAAAAAAAAAABUAjQAAABWAFMAXwBWAEUAUgBTAEkATwBOAF8ASQBOAEYATwAAAAAA"+
        "vQTv/gAAAQAAAAAAAAAAAAAAAAAAAAAAPwAAAAAAAAAEAAAAAgAAAAAAAAAAAAAAAAAAAEQAAAABAFYAYQByAEYAaQBsAGUASQBuAGYAbwAAAAAAJAAEAAAAVAByAGEA"+
        "bgBzAGwAYQB0AGkAbwBuAAAAAAAAALAEtAEAAAEAUwB0AHIAaQBuAGcARgBpAGwAZQBJAG4AZgBvAAAAkAEAAAEAMAAwADAAMAAwADQAYgAwAAAALAACAAEARgBpAGwA"+
        "ZQBEAGUAcwBjAHIAaQBwAHQAaQBvAG4AAAAAACAAAAAwAAgAAQBGAGkAbABlAFYAZQByAHMAaQBvAG4AAAAAADAALgAwAC4AMAAuADAAAABAABAAAQBJAG4AdABlAHIA"+
        "bgBhAGwATgBhAG0AZQAAAFEATQBTAHAAaQByAGEAbAAxADEANAAuAGQAbABsAAAAKAACAAEATABlAGcAYQBsAEMAbwBwAHkAcgBpAGcAaAB0AAAAIAAAAEgAEAABAE8A"+
        "cgBpAGcAaQBuAGEAbABGAGkAbABlAG4AYQBtAGUAAABRAE0AUwBwAGkAcgBhAGwAMQAxADQALgBkAGwAbAAAADQACAABAFAAcgBvAGQAdQBjAHQAVgBlAHIAcwBpAG8A"+
        "bgAAADAALgAwAC4AMAAuADAAAAA4AAgAAQBBAHMAcwBlAG0AYgBsAHkAIABWAGUAcgBzAGkAbwBuAAAAMAAuADAALgAwAC4AMAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEAIADAAAABAyAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==";
}
#endif
