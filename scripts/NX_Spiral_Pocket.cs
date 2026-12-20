// NX_Spiral_Pocket — Спиральная обработка карманов · V1.13
// SCRIPT_VERSION: V1.13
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
        Lead=new SPCut(target,center,sense);
        if(C.Pick.HasValue)Start=Entry=C.Pick.Value;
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
    internal static void Attach(PlanarMillingBuilder b){
        var set=b.StartUdeSet;
        if(set.UdeList.Length!=0)throw new Exception("В исходном шаблоне уже есть Start of Path Events. Проверьте шаблон mill_planar.");
        var u=set.CreateUdeByName(Name);
        Check(u);
        u.GetParameter("progressive_xy").BooleanValue=false;
        u.GetParameter("linear_helix").BooleanValue=false;
        set.UdeList.Append(u);
    }
    static void Check(Ude u){
        if(u==null||!String.Equals(u.UdeName,Name,StringComparison.OrdinalIgnoreCase)||
           !String.Equals(u.GetParameter("command_status").OptionText,"Inactive",StringComparison.OrdinalIgnoreCase))
            throw new Exception("В Start of Path Events → Spiral Pocket оставьте Status = Inactive. Параметры служат только для расчёта.");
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
            throw new Exception("Это операция из старого шаблона без настроек. Создайте SPIRAL_POCKET из QM_SPIRAL V1.13 и укажите параметры в NX.");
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
        if(Native(op))throw new Exception("Параметры V1.13 задаются в самой операции NX.");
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
    public const string SCRIPT_VERSION="V1.13";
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
                    "\r\n\r\nCreate Operation → QM_SPIRAL → SPIRAL_POCKET\r\nВ следующих сеансах запускать журнал не нужно."+
                    "\r\n\r\nПосле обновления скрипта или изменения списков шаблонов запустите журнал один раз и выберите «Да». Для отключения выберите «Нет».",false);return;
            }
            SPInstall.Register(p);
            if(legacy){new SPForm(p,src,false).Run();return;}
            UFSession.GetUFSession().Ui.SetStatus("Spiral Pocket "+SCRIPT_VERSION+" | Create Operation > QM_SPIRAL > SPIRAL_POCKET | Start of Path Events > Spiral Pocket");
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
    internal const string Variable="QM_SPIRAL_PLANAR",LegacyVariable="QM_SPIRAL_POCKET",LibraryName="QMSpiral113.dll";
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
                SPOptions.Attach(builder);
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
            operation.SetUserAttribute("QM_SPIRAL",-1,5,Update.Option.Now);
            operation.SetUserAttribute("CAM_TOOLTIP",-1,"Spiral Pocket",Update.Option.Now);
            operation.SetUserAttribute("CAM_PICTURE",-1,System.IO.Path.Combine(SPArtwork.Folder(System.IO.Path.GetDirectoryName(path)),SPArtwork.Name),Update.Option.Now);
            operation.SetUserAttribute("CAM_TEXT2",-1,"Engage and Retract control the entry and exit. Check the generated path before posting.",Update.Option.Now);
            operation.SetUserAttribute("CAM_TEXT3",-1,"",Update.Option.Now);
            operation.SetUserAttribute("CAM_TEXT",-1,"Spiral toolpath from Part Boundaries and Floor. Use Open Area to enter through a defined blank hole.",Update.Option.Now);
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
    internal static string Prepare(Part p,string dir){
        System.IO.Directory.CreateDirectory(dir);
        Module(System.IO.Path.Combine(dir,LibraryName));
        SPArtwork.Prepare(dir);
        string events=SPStartup.PrepareEvents(p,dir);
        TemplatePart(Session.GetSession(),p,System.IO.Path.Combine(dir,Template+".prt"));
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
        if(Active(s)&&string.IsNullOrEmpty(prior))throw new Exception("В этой сессии уже подключён другой QM_SPIRAL. Сохраните работу, перезапустите NX и запустите журнал V1.13 до создания операции.");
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
internal static class SPPayload {
    internal const string Hash="DB05DED1306D5399737F36EC830362C0D37480EE1B1ED77CF0288E853CEB17D6";
    internal const string Data=
        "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"+
        "F1iZEQ4REBlaGFiZKHAAAAoCEREoWAAABhMSAhERKFcAAAYTExESKF0AAAYsLhITewEAAAQoXQAABiwgEhN7AgAABChdAAAGLBIREigQAAAKIwAAAACAhC5BNhtyIiYA"+
        "cAeMNwAAAXKWGgBwKE0AAApzEQAACnoRBSgPAAAKLAQREhMFERIRBVkoEAAACiP8qfHSTWJQPzYbciIaAHAHjDcAAAFyfiYAcChNAAAKcxEAAAp6EQQTIxIjKJkAAAot"+
        "BBESKwkSIyigAAAKbGwTFAJ7cwAABCgPAAAKLAgCERR9cwAABBEUAntzAAAEWSgQAAAKI/yp8dJNYlA/Nhty9CYAcAeMNwAAAXKWGgBwKE0AAApzEQAACnoCAntyAAAE"+
        "ERIRFCgUAAAKKBQAAAp9cgAABBEPbx8AAAosKxETEQ8RD28fAAAKF1lvIAAACigDAAAGEyQSJCgGAAAGI43ttaD3xrA+NgkRDxETby4AAAoREBdYExAREBENP3L+//8R"+
        "D28fAAAKGC8LcpsnAHBzEQAACnoRCBEPbzwAAAoRIhdYEyIRIhEhjmk/bv3//ziVAQAAEQgWbygAAAoTFREIFm9fAAAKOBQBAAARFREVbx8AAAoXWW8gAAAKExYVExcW"+
        "ExgWExk4kQAAABEIERlvKAAAChMaERYRGhZvIAAACigDAAAGEyUSJSgGAAAGIy1DHOviNio//gMW/gETGxEWERoRGm8fAAAKF1lvIAAACigDAAAGEyYSJigGAAAGIy1D"+
        "HOviNio//gMW/gETHBEbLQQRHCwgERcVMwgRGywPERwsC3LJJwBwcxEAAAp6ERkTFxEcExgRGRdYExkRGREIbycAAAo/Yf///xEXFi8LcgcoAHBzEQAACnoRCBEXbygA"+
        "AAoTHREIERdvXwAAChEYLAcRHW87AAAKFxMeKxYRFREdER5vIAAACm8uAAAKER4XWBMeER4RHW8fAAAKMt8RFRZvIAAAChEVERVvHwAAChdZbyAAAAooAwAABhMnEico"+
        "BgAABiMtQxzr4jYqPz24/v//ERURFW8fAAAKF1lvoQAAChEIbycAAAotChEVbx8AAAoZLwtykigAcHMRAAAKegQRFW88AAAKEQhvJwAAChY9Xv7//xEgF1gTIBEgER+O"+
        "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"+
        "KAoAAAqiEQkecjZcAHCiEQkoUgAACm+AAQAKJgYcjQIAAAETChEKFnI6XABwohEKFwd7DAAABIwuAAABohEKGHJgXABwohEKGQd7DQAABIwuAAABohEKGnKEXABwohEK"+
        "Gwd7KgAABC0HcrRcAHArBXLGXABwohEKKFIAAApvgAEACiYCe4UAAAR7VQAABBcubQYbjQIAAAETCxELFnLWXABwohELFwd7EgAABIwuAAABohELGHK+WQBwohELGQd7"+
        "KQAABC0HcuZcAHArBXL8XABwohELGgJ7hQAABHtZAAAEFjAHcusuAHArBXIYXQBwohELKFIAAApvgAEACiYGG40CAAABEwwRDBYajS8AAAETDRENFnJYXQBwohENF3J4"+
        "XQBwohENGHKcXQBwohENGXLGXQBwohENB3sYAAAEmqIRDBdy8l0AcKIRDBgCe4UAAAR7WwAABIwCAAACohEMGXIMXgBwohEMGgd8KwAABChBAAAKLQdyHF4AcCsFciZe"+
        "AHCiEQwoUgAACm+AAQAKJgd7GQAABCwbBgd7GgAABC0HckZeAHArBXJ8XgBwb4ABAAomB3sbAAAELAwGcqxeAHBvgAEACiYHbw4AAAYsTwYbjQIAAAETDhEOFnL0XgBw"+
        "ohEOFwd7EwAABIwuAAABohEOGHI4XwBwohEOGQd7IAAABIwuAAABohEOGnJAXwBwohEOKFIAAApvgAEACiYHbw8AAAYsXgYbjQIAAAETDxEPFnJEXwBwohEPFyMAAAAA"+
        "AAAAQAd7EwAABFqMLgAAAaIRDxhyUl8AcKIRDxkHexQAAASMLgAAAaIRDxpyeF8AcKIRDyhSAAAKb4ABAAomOPAAAAAHexgAAAQZM1QGG40CAAABExAREBZysl8AcKIR"+
        "EBcHexQAAASMLgAAAaIREBhy8F8AcKIREBkHexUAAASMLgAAAaIREBpyJGAAcKIREChSAAAKb4ABAAomOJMAAAAHexgAAAQYO4cAAAAGHI0CAAABExERERYHexgAAAQs"+
        "F3IsYABwB3sVAAAEjC4AAAEogQEACisVckRgAHAHexMAAASMLgAAASiBAQAKohERF3JgYABwohERGAd7FAAABIwuAAABohERGXKEYABwohERGgd7FgAABIwuAAABohER"+
        "G3JAXwBwohERKFIAAApvgAEACiYGHY0CAAABExIREhZypGAAcKIREhcHexEAAASMLgAAAaIREhhyqmAAcKIREhkHew8AAASMLgAAAaIREhpyzGAAcKIREhsHexAAAASM"+
        "LgAAAaIREhxy/GAAcKIREihSAAAKb4ABAAomAywkBnIMYQBwI/yp8dJNYlA/jC4AAAFycGEAcChNAAAKb4ABAAomBnJ6YQBwb4ABAAomBnJDYgBwb4IBAAomBm+DAQAK"+
        "KgAAABMwBgAZAQAAUAAAEQMoggAABiwLcihjAHBzEQAACnoCe4UAAAR7VAAABAoogQAACgtzlgAABgwIBn2OAAAECAMofgAABi0LEgP+FRYAABsJKwYCe4kAAAR9jwAA"+
        "BAgCe4oAAAR9kAAABAgDb5UAAAYHb4IAAAoDb2QAAAogqA8AABZvhAEACgdvggAACgNvZAAACiClDwAABnsRAAAEb4UBAAoHb4IAAAoDb2QAAAogrQ8AABdvhAEACgdv"+
        "ggAACgNvZAAACiCsDwAABnsRAAAEb4UBAAoHb4IAAAoDb2QAAAogrw8AABdvhAEACgdvggAACgNvZAAACh9tGI0uAAABEwQRBBYj/Knx0k1iUD+hEQQXI/yp8dJNYlA/"+
        "oREEb4YBAAoqAAAAGzAFAJwCAABRAAARKIcBAAoKAnt/AAAEb3EAAAoLAnuFAAAEe1QAAAQMAnuIAAAEbw8BAAosHQZviAEACm+JAQAKb2QAAAoCe38AAARvZAAACi4L"+
        "coRjAHBzEQAACnoCe4MAAAQIKHUAAAYDKIMAAAYtC3KmYwBwcxEAAAp6AgNvFgEACn2GAAAEAnLWYwBwAnuGAAAEKBIAAAp9iwAABAYELQMWKwEXfssAAARyOF8AcAJ7"+
        "hgAABCgLAAAKb4oBAAoNAxMEBxEEb4sBAAosC3LsYwBwcxEAAAp6EQQogwAABixoEQQZb6IAAApvZAAACgJ7gwAABG9kAAAKM04RBBhvogAACm9kAAAKAnuCAAAEb2QA"+
        "AAozNBEEFm+iAAAKb2QAAAoCe4AAAARvZAAACjMaEQQXb6IAAApvZAAACgJ7gQAABG9kAAAKLgtyWmQAcHMRAAAKehEEKH4AAAYtNwdv5wAAChEEb+gAAAoTBREFb+kA"+
        "AApyaUIAcCjqAAAKLAtyvGQAcHMRAAAKet4IEQVvegAACtwCEQQojgAABhEEKH4AAAYsDhEEdIEAAAFvjAEACisfEQRvjQEACiwWBxeNPwAAARMJEQkWEQSiEQlvjgEA"+
        "CgQsEQYJFG+PAQAKEQQTCN28AAAAAnIwZQBwfYsAAAQHF40/AAABEwoRChYRBKIRCm+QAQAKEQRvjQEACiwUBxEEb4sBAAotChEEb5EBAAoYMwtyQmUAcHMRAAAKegJy"+
        "eGUAcH2LAAAEAhEEKIwAAAYCcphlAHB9iwAABBEEEwjeTxMGAnK+ZQBwfYwAAAQGCRRvkgEACgYJFG+PAQAKAnIWZgBwfYwAAATeIxMHcj5mAHAYjSIAAAETCxELFhEG"+
        "ohELFxEHohELc5MBAAp6/hoRCCpBTAAAAgAAAGMBAAAgAAAAgwEAAAgAAAAAAAAAAAAAAFcCAAAdAAAAdAIAACMAAAAiAAABAAAAALcAAACTAQAASgIAAE8AAAAiAAAB"+
        "ogJzlAEACn2IAAAEAnKCZgBwfYsAAAQCcusuAHB9jAAABAIoDAAACipOAiwOAnKkZgBwGRVvFAEACioWKgAAABMwAwBMAAAAAQAAEQJywGYAcAMoEgAAChVvlQEACgoG"+
        "KA8AAAotGQYoDgAACi0RBigQAAAKIwAAAACAhC5BNhZyzmYAcANylhoAcCgLAAAKcxEAAAp6BioTMAMAMwAAAAgAABECcsBmAHADKBIAAAoVbxUBAAoKBhYyBAYEMRZy"+
        "zmYAcANylhoAcCgLAAAKcxEAAAp6BioAEzAEAC4CAABSAAARAiiRAAAGLA8CcvZmAHAXKJMAAAYXLgtyBmcAcHMRAAAKenOWAAAGCgZzEwAABiUMfY4AAAQICwcDIOgD"+
        "AAAocwAABn0IAAAEBwJyrWcAcBkokwAABn0XAAAEBwJyt2cAcBgokwAABn0YAAAEBwJyw2cAcBcokwAABhb+An0oAAAEBwJyz2cAcBcokwAABhb+An0pAAAEBwJy22cA"+
        "cBcokwAABhb+An0qAAAEBgJy6WcAcBcokwAABhb+An2QAAAEBwJy8WcAcCiSAAAGBnuQAAAELQsjAAAAAAAA8D8rEAd7CAAABCMAAAAAAABZQFtafQkAAAQHAnL7ZwBw"+
        "KJIAAAZ9CgAABAcCcgdoAHAokgAABn0LAAAEBwJyDWgAcCiSAAAGfQ0AAAQHAnIbaABwKJIAAAZ9DAAABAcCciVoAHAokgAABn0PAAAEBwJyL2gAcCiSAAAGfRAAAAQH"+
        "AnIwUwBwKJIAAAZ9EQAABAcCcj1oAHAokgAABn0OAAAEBwJyR2gAcCiSAAAGfRIAAAQHAnJTaABwKJIAAAZ9FAAABAcCcl9oAHAokgAABn0TAAAEBwJyY2gAcCiSAAAG"+
        "fRUAAAQHAnJraABwKJIAAAZ9FgAABAJycWgAcBcokwAABhYxJgcCcn9oAHAokgAABgJyg2gAcCiSAAAGcwEAAAZz4AAACn0rAAAEAnKHaABwFyiTAAAGFjEWBgJynWgA"+
        "cCiSAAAGc4AAAAp9jwAABAYqHgIoDAAACipqAnvjAAAEcsBmAHADKBIAAAoVBBZvlgEACipqAnvjAAAEcsBmAHADKBIAAAoVBBZvlwEACioTMAQATAIAAFMAABFz+gAA"+
        "Bg0JA33jAAAEAnuOAAAECgn+BvsAAAZzmAEACgsJ/gb8AAAGc5kBAAoMB3KtZwBwBnsXAAAEb5oBAAoHcrdnAHAGexgAAARvmgEACgdyw2cAcAZ7KAAABC0DFisBF2+a"+
        "AQAKB3LPZwBwBnspAAAELQMWKwEXb5oBAAoHcttnAHAGeyoAAAQtAxYrARdvmgEACgdy6WcAcAJ7kAAABC0DFisBF2+aAQAKCHLxZwBwAnuQAAAELQgGewkAAAQrFyMA"+
        "AAAAAABZQAZ7CQAABFoGewgAAARbb5sBAAoIcvtnAHAGewoAAARvmwEACghyB2gAcAZ7CwAABG+bAQAKCHINaABwBnsNAAAEb5sBAAoIchtoAHAGewwAAARvmwEACghy"+
        "JWgAcAZ7DwAABG+bAQAKCHIvaABwBnsQAAAEb5sBAAoIcjBTAHAGexEAAARvmwEACghyPWgAcAZ7DgAABG+bAQAKCHJHaABwBnsSAAAEb5sBAAoIclNoAHAGexQAAARv"+
        "mwEACghyX2gAcAZ7EwAABG+bAQAKCHJjaABwBnsVAAAEb5sBAAoIcmtoAHAGexYAAARvmwEACgdycWgAcAZ8KwAABChBAAAKLQMWKwEXb5oBAAoIcn9oAHAGfCsAAAQo"+
        "QgAACnsBAAAEb5sBAAoIcoNoAHAGfCsAAAQoQgAACnsCAAAEb5sBAAoHcodoAHACfI8AAAQomQAACi0DFisBF2+aAQAKCHKdaABwAnyPAAAEKKAAAApvmwEACgdy9mYA"+
        "cBdvmgEACioeAigMAAAKKi4CAx5iYAQfEGJgKgMwBQCjAAAAAAAAAAJznQEACn2iAAAEAnOeAQAKfaMAAAQCc58BAAp9pAAABAJzoAEACn2lAAAEAnOhAQAKfaYAAAQC"+
        "F32wAAAEAnLrLgBwfbIAAAQCcusuAHB9tgAABAIoDAAACgIUKLQAAAZ9qQAABAIDfbUAAAQCAyiiAQAKKKIBAAoEKKMBAApyqWgAcHKvaABwb5QAAApyr2gAcHKpaABw"+
        "b5QAAAp9tAAABCo+AwRztgAABgIo1AAABiYqABMwBwA5AgAAVAAAEQIfHo0vAAABCgYWci5ZAHCiBhcDogYYKKIBAAqiBhkCe58AAAQtB3LrLgBwK3gbjS8AAAELBxZy"+
        "s2gAcKIHFwJ7nwAABHxxAAAEchE1AHAoCgAACqIHGHLBaABwogcZAnyeAAAEKKQBAAotB3IcXgBwKyQCe58AAAQCfJ4AAAQopQEACm9XAAAGDBIC/hYCAAACb4MBAAqi"+
        "BxooogEACqIHKH8AAAqiBhpy4WgAcKIGGwIfDSi8AAAGLA8CHw0ovAAABm8WAQAKKwVy92gAcKIGHHINaQBwogYdAh8OKLwAAAZvFgEACqIGHiiiAQAKogYfCXIpaQBw"+
        "ogYfCgJ7owAABB8fb6YBAAqiBh8LcjtpAHCiBh8MAnujAAAEHyBvpgEACqIGHw1yV2kAcKIGHw4Ce6MAAAQfHm+mAQAKogYfDwJ7pAAABB8Rb6cBAAosB3IkYABwKwVy"+
        "bWkAcKIGHxBydWkAcKIGHxECe6MAAAQfIW+mAQAKogYfEiiiAQAKogYfExmNLwAAAQ0JFnKJaQBwogkXcptpAHCiCRhyr2kAcKIJAnukAAAEHxNvpwEACpqiBh8Ucslp"+
        "AHCiBh8VAnujAAAEHyVvpgEACqIGHxZy6WkAcKIGHxcCe6MAAAQfJm+mAQAKogYfGHIDagBwogYfGQJ7owAABB8nb6YBAAqiBh8ach9qAHCiBh8bAnujAAAEHyhvpgEA"+
        "CqIGHxwoogEACqIGHx0EKN8AAAaiBih/AAAKfbYAAAQqAAAAEzAEABcDAABVAAARAnOdAQAKfaIAAAQCc54BAAp9owAABAJznwEACn2kAAAEAnOgAQAKfaUAAAQCc6EB"+
        "AAp9pgAABAIXfbAAAAQCcusuAHB9sgAABAJy6y4AcH22AAAEAigMAAAKBCiDAAAGLQtypmMAcHMRAAAKegQoggAABiwLcj1qAHBzEQAACnoCBH2aAAAEAgV9mwAABAIE"+
        "KH4AAAZ9nAAABAIDfZkAAAQCFCi0AAAGfakAAAQCHwsWKLsAAAYCHwwXKLsAAAYCHw0YKLsAAAYCHw4ZKLsAAAYCKM0AAAYCe5oAAAQokQAABjkvAgAAAnuaAAAEAh8O"+
        "KLwAAAZ0HgAAASiUAAAGCgZ7jgAABAsCB3sqAAAEfbAAAAQCe6QAAAQfDwd7FwAABG+oAQAKAnukAAAEHxAHeygAAAQtAxcrARZvqAEACgJ7pAAABB8RBnuQAAAELQMX"+
        "KwEWb6gBAAoCe6QAAAQfEgd7KQAABC0DFisBF2+oAQAKAnukAAAEHxMHexgAAARvqAEACh8OjS4AAAETBBEEFgZ7kAAABC0IB3sJAAAEKxcjAAAAAAAAWUAHewkAAARa"+
        "B3sIAAAEW6ERBBcHewoAAAShEQQYB3sLAAAEoREEGQd7EgAABKERBBoHew4AAAShEQQbB3sMAAAEoREEHAd7DQAABKERBB0HexMAAAShEQQeB3sUAAAEoREEHwkHexUA"+
        "AAShEQQfCgd7FgAABKERBB8LB3sRAAAEoREEHwwHew8AAAShEQQfDQd7EAAABKERBAwWDSsbAnujAAAEHx4JWAgJmSi6AAAGb6kBAAoJF1gNCQiOaTLfB3sYAAAELA4C"+
        "e6MAAAQfJW+qAQAKJgd7GAAABBgzDgJ7owAABB8mb6oBAAomB3sYAAAEFy4OAnujAAAEHydvqgEACiYCe5wAAAQsKgZ8jwAABCiZAAAKLB0Ce6MAAAQfLAZ8jwAABCgX"+
        "AQAKKLoAAAZvqQEACgd8KwAABChBAAAKLCwCAnufAAAEB3wrAAAEKEUAAAoCe58AAAR7cQAABG9ZAAAGc6sBAAp9ngAABCpKDwByeWoAcCisAQAKKK0BAAoqAAATMAQA"+
        "aAAAAFYAABECe5oAAAQEb6IAAAoKBi0LcpdqAHBzEQAACnoDHw4zIAZ1HgAAASwNBnQeAAABKHQAAAYtC3LfagBwcxEAAAp6AnulAAAEA3OuAQAKCwcGb68BAAoHb7AB"+
        "AAoCe6QAAAQDFm+oAQAKKr4Ce6UAAAQDb7EBAAoCe6QAAAQDb7IBAAotAxYrDAJ7pAAABANvpwEACm+zAQAKKpoDfpQAAAQoHQEACiwLchNrAHBzEQAACnoCe6YAAAQD"+
        "b7QBAAoDKkICe64AAAQDbFooKwAACmkqegJ7ogAABANvtQEACgQFKLYBAAp+lAAABCicAAAGKlICe6IAAAQDb7UBAAoEKJoAAAYmKhMwAwArAAAAVwAAESCQAAAAc7cB"+
        "AAoKAnuiAAAEA2+1AQAKBgZvuAEACiibAAAGJgZvgwEACioAEzAMALcAAABYAAARBHJXawBwKLkBAAotAxYrBSAAAgAABAUgAAAAUA4IYAIOBCi+AAAGAg4FKL4AAAYC"+
        "DgYovgAABgIOByi+AAAGAnuoAAAEAyi2AQAKAnupAAAEfpQAAAQomQAABgoGfpQAAAQoHQEACiwbcmFrAHADjDcAAAFylhoAcChNAAAKcxEAAAp6AxYxDQJ7ogAABAMG"+
        "b7oBAAoGHzAOCS0IAnuqAAAEKwYCe6sAAAQXKLYBAAoonAAABiYqAAMwCgAaAAAAAAAAAAIWco1rAHAOBAMEBR8UIIAAAAAWKMIAAAYqAAADMAoAHQAAAAAAAAACFnKN"+
        "awBwBQMEIKYBAAAfHiCAAAAAFyjCAAAGKgAAAAMwCwAkAAAAAAAAAAIDcptrAHAOBQQFDgQfIiAAAAEAAxwuAxYrARdgFijCAAAGKgMwCgBQAAAAAAAAAAIEBQ4EDgUo"+
        "wwAABgJ7owAABANvuwEACi0OAnujAAAEAw4Gb6kBAAoCA3JXawBwAnujAAAEA2+mAQAKBAUfFVgOBB8bIIAAAQAWKMIAAAYqGzAKAGUBAABZAAARAgQFDgQOBSjDAAAG"+
        "AgNyqWsAcHLrLgBwBAUfFFgOBCD6AAAAIAMCIQAWKMIAAAYCe6UAAAQDb7wBAAo5lwAAAAJ7pQAABANvsQEACm+9AQAKDStqEgMovgEACgoGLAgGbxYBAAorBXK7awBw"+
        "CwMfDjMvculrAHAGdB4AAAEg6AMAAChzAAAGEwQSBHIjAABwKAoAAApy7WsAcAcoowEACgsCe6IAAAQDb7UBAAogQwEAAH6UAAAEByidAAAGJhIDKL8BAAotjd5IEgP+"+
        "FiUAABtvJQAACtwOBhMFFhMGKykRBREGmgwCe6IAAAQDb7UBAAogQwEAAH6UAAAECCidAAAGJhEGF1gTBhEGEQWOaTLPAnukAAAEA2+yAQAKLQ0Ce6QAAAQDFm+oAQAK"+
        "AgMgTgEAAAJ7pAAABANvpwEACii/AAAGJgIDIGABAAACDgQg+gAAACg6AAAKKL4AAAYovwAABiYqAAAAARAAAAIAUgB3yQAOAAAAABswEACfCgAAWgAAEQIWfa8AAAQC"+
        "e6IAAARvwAEACgJ7qAAABH7LAAAEKJoAAAYmEgD+FRgAAAISANAYAAACKMEBAAoowgEACn3GAAAEAnunAAAEFyihAAAGEgAoogAABi0LcvVrAHBzEQAACnoSAHzIAAAE"+
        "e7sAAAQSAHzIAAAEe7kAAARZCxIAfMgAAAR7vAAABBIAfMgAAAR7ugAABFkMAnuoAAAEKKcAAAYNAiMAAAAAAADwPwkfWCipAAAGbCMAAAAAAABYQFsoFAAACgcfGlls"+
        "IwAAAAAAQJBAWwgfOllsIwAAAAAAIIZAWygTAAAKKBMAAAp9rgAABN4OAnuoAAAECSioAAAGJtwSBBYWAgJ7tAAABCwHIFwDAAArBSAQBAAAKL4AAAYCAnu0AAAELAcg"+
        "DgIAACsFIMQCAAAovgAABnPcAAAGgRYAAAISBCCAAMiAFhYoowAABiYSBHu7AAAEEgR7uQAABFkTBRIEe7wAAAQSBHu6AAAEWRMGAnuoAAAEfpQAAAQSAHzIAAAEe7kA"+
        "AAQHEQVZGFtYEgB8yAAABHu6AAAECBEGWRhbWBEFEQYaKKQAAAYmAgICHw8ovgAABmUWFhYgkAEAABYWFhcWFhsWcjFsAHAoqgAABii9AAAGfaoAAAQCAgIfEyi+AAAG"+
        "ZRYWFiBYAgAAFhYWFxYWGxZyMWwAcCiqAAAGKL0AAAZ9qwAABAICIP8AAAAg/wAAACD/AAAAKLUAAAYoqwAABii9AAAGfawAAAQCAiDuAAAAIPQAAAAg+AAAACi1AAAG"+
        "KKsAAAYovQAABn2tAAAEAnu0AAAEOacAAAACe6gAAAQCe7UAAAQomgAABiYCH1pyV2sAcHLrLgBwHxIfECA4AwAAILsBAAAgRAghABYowgAABgIfWiDFAAAAIP//AAAC"+
        "e7QAAARvwwEAChdYKDoAAAoovwAABiYCH1oCe7QAAAQowAAABgIfWx8SINsBAAAg1AAAAHJDbABwKMUAAAYCGCCgAgAAINsBAAAgqgAAAHJhbABwKMUAAAYCF32vAAAE"+
        "KgIfEx8NcnFsAHAoxAAABgJ7nAAABCwvAh8sHxIfJx9mcp9sAHBy6y4AcCjGAAAGAhkgggAAAB81H2hylloAcCjFAAAGKzUCHywfEh8nINgAAABytWwAcAJ7nwAABHtx"+
        "AAAEKLoAAAYoxgAABgIfLCDPAAAAFyi/AAAGJgJ7mwAABCwnAnucAAAELR8CIPYAAAAfOyDaAAAAAnuaAAAEbxYBAAoowwAABisYAhog9gAAAB81INoAAABy3WwAcCjF"+
        "AAAGAh8LHxIfWSDYAAAAcvtsAHAWjS8AAAEoxwAABgIfDCD2AAAAH1kg2gAAAHIPbQBwFo0vAAABKMcAAAYCHw0fEiCPAAAAINgAAAByG20AcBaNLwAAASjHAAAGAh8O"+
        "IPYAAAAgjwAAACDaAAAAcjttAHAWjS8AAAEoxwAABgIfEyDLAAAAckdtAHAoxAAABgIfDx8SIOsAAAAg2AAAAHJjbQBwGo0vAAABEwoRChZyj20AcKIRChdyuW0AcKIR"+
        "Chhy120AcKIRChlyB24AcKIRCijHAAAGAh8QIPYAAAAg6wAAACDaAAAAcjduAHAYjS8AAAETCxELFnLoWQBwohELF3LUWQBwohELKMcAAAYCHx4fEiAhAQAAH2ZyUW4A"+
        "cHJfbgBwKMYAAAYCHxEgggAAACAhAQAAH2hyZW4AcBiNLwAAARMMEQwWcm1pAHCiEQwXcnVuAHCiEQwoxwAABgIfHyD2AAAAICEBAAAfaHJ7bgBwcusuAHAoxgAABgIf"+
        "ICBoAQAAICEBAAAfaHKTbgBwcqduAHAoxgAABgIfIR8SIFgBAAAfZnKrbgBwcsFuAHAoxgAABgIfEiCCAAAAIFgBAAAgkgAAAHLFbgBwGI0vAAABEw0RDRZy224AcKIR"+
        "DRdy8W4AcKIRDSjHAAAGAh8iIB4BAAAgWAEAACCyAAAAcg1vAHByNW8AcCjGAAAGAh8jHxIgjwEAAB9mcjtvAHByUW8AcCjGAAAGAh8kIIIAAAAgjwEAAB9oclVvAHBy"+
        "UW8AcCjGAAAGAh8VcptrAHByZW8AcCD2AAAAIJ4BAAAg3AAAAB8hIAMAAQAWKMIAAAYCHxUg8QAAAAJ7sAAABC0DFisBFyi/AAAGJgIfEyDLAQAAco9vAHAoxAAABgIf"+
        "Ex8SIO0BAAAg2AAAAHKzbwBwGY0vAAABEw4RDhZyiWkAcKIRDhdyzW8AcKIRDhhyr2kAcKIRDijHAAAGAnubAAAELCQCe5wAAAQtHAIg9gAAACACAgAAIIoAAABy828A"+
        "cCjDAAAGKxsCGyD2AAAAIPsBAAAgigAAAHINcABwKMUAAAYCHSCIAQAAIPsBAAAfSHIcXgBwKMUAAAYCHzNyjWsAcHLrLgBwHxIgJwIAACDUAAAAHxYggAAAABYowgAA"+
        "Bh8tEwc43AAAABEHHy0uByBoAQAAKwUg9gAAABMIAhEIICcCAAAfFBEHHy0uB3KDaABwKwVyf2gAcCjDAAAGAnujAAAEEQdvuwEACi1kAnujAAAEEQcCfJ4AAAQopAEA"+
        "Ci0HcusuAHArQxEHHy0uHQJ7nwAABAJ8ngAABCilAQAKb1cAAAZ7AgAABCsbAnufAAAEAnyeAAAEKKUBAApvVwAABnsBAAAEKLoAAAZvqQEACgIRB3JXawBwAnujAAAE"+
        "EQdvpgEAChEIHxJYICMCAAAfVh8bIIAAAQAWKMIAAAYRBxdYEwcRBx8uPhv///8CHyUfEiBAAgAAH2ZyJXAAcHI9cABwKMYAAAYCHyYgggAAACBAAgAAH2hyQXAAcHI9"+
        "cABwKMYAAAYCHycg9gAAACBAAgAAH2hyVXAAcHJpcABwKMYAAAYCHyggaAEAACBAAgAAH2hybXAAcHJRbwBwKMYAAAYCHykfEiB8AgAAII0AAABygXAAcHLrLgBwKMYA"+
        "AAYCHyogqgAAACB8AgAAII0AAABylXAAcHLrLgBwKMYAAAYCHysgQgEAACB8AgAAII4AAAByqXAAcHLrLgBwKMYAAAYCIPABAAAfDXLJcABwKMQAAAYCIPABAAAfMCAN"+
        "AgAAculwAHAowwAABgIfMnKNawBwcusuAHAg8AEAAB9QIAwCAAAgWAEAAB8NFijCAAAGAnucAAAELRoCIPABAAAgsAEAACAMAgAAcl9xAHAowwAABgIfNHKNawBwcusu"+
        "AHAg8AEAACDJAQAAIAwCAAAfTSCAAAAAFijCAAAGAh81co1rAHBy6y4AcCDwAQAAIBgCAAAgDAIAAB9JIIAAAAAWKMIAAAYCHwkg8AEAACBiAgAAIKMAAABy4nEAcCjF"+
        "AAAGAhYoygAABgIcIPABAAAgigIAACCjAAAAcvBxAHAoxQAABgIeIJ4CAAAgigIAACDUAAAAAnubAAAELQdyBnIAcCsUAnucAAAELQdyHnIAcCsFckJyAHAoxQAABgIY"+
        "IH0DAAAgigIAAB9/clZyAHAoxQAABgJ7mgAABCwmHwsTCSsaAnuiAAAEEQlvtQEAChYongAABiYRCRdYEwkRCR8OMeACF32vAAAEAijMAAAGAnuyAAAEb8MBAAosGAIC"+
        "e7IAAAQXKMsAAAYCcusuAHB9sgAABCoAARAAAAIAoQBR8gAOAAAAAG4Ce6IAAAQfCW+1AQAKAy0DFisBGyjJAAAGJioDMAMARAAAAAAAAAACBH2xAAAEAh81AyjAAAAG"+
        "AgQsEAJ7tgAABG/DAQAKFv4CKwEWKMoAAAYCe6IAAAQfNW+1AQAKfpQAAAQXKJ8AAAYmKhMwBgAqAgAAWwAAEQIUfaEAAAQCe6IAAAQeb7UBAAoWKJ4AAAYmAnukAAAE"+
        "HxNvpwEACgoCe6IAAAQfJW+1AQAKBhb+ASieAAAGJgJ7ogAABB8mb7UBAAoGGP4BFv4BKJ4AAAYmAnuiAAAEHydvtQEACgYX/gEongAABiYCe6IAAAQfKG+1AQAKBhj+"+
        "ARb+ASieAAAGJgJ7ogAABB8hb7UBAAoCe6QAAAQfD2+nAQAKF/4BFv4BKJ4AAAYmAnuiAAAEHxJvtQEACgJ7pAAABB8Pb6cBAAoX/gEW/gEongAABiYGLAdyZHIAcCsF"+
        "coRyAHALAh8zBwIfLSjBAAAGb8QBAApy6y4AcCi5AQAKLBkCHy4owQAABm/EAQAKcusuAHAouQEACi0HcpxyAHArBXKqcgBwKBIAAAoowAAABgIfNAJ7oAAABDm6AAAA"+
        "HwmNAgAAAQwIFnK6cgBwoggXAnugAAAEezkAAARvJwAACow3AAABoggYcs5yAHCiCBkCe58AAAR7cwAABCi6AAAGoggacgxeAHCiCBsCe58AAAR7dAAABCwrAnufAAAE"+
        "e3QAAAQCe6AAAAR7OQAABG8nAAAKLgdy8HIAcCsMch5zAHArBXJAcwBwoggcKKIBAAqiCB0Ce5wAAAQtB3JccwBwKwVypnMAcKIIHnISdABwoggoUgAACisFcgYdAHAo"+
        "wAAABgJyzXQAcBYoywAABgJ7ogAABB8yb7UBAAp+lAAABBconwAABiYqAAATMAMAPAAAAFwAABECFH2gAAAEAhR9nwAABAJ7mQAABAIfDSi8AAAGKFsAAAYKAgYCe5oA"+
        "AARvYwAABn2gAAAEAgZ9nwAABCoTMAQAPQAAAAEAABECAyjBAAAGb8QBAAofLB8ub8UBAAofJCisAQAKEgAoxgEACi0Wcup1AHAEcgx2AHAoCwAACnMRAAAKegYqAAAA"+
        "EzAGALwGAABdAAARAijMAAAGAh8NKLwAAAYtC3ISdgBwcxEAAAp6AijNAAAGAnucAAAELC0CHywowQAABm/EAQAKcusuAHAouQEACi0UAh8scmR2AHAozgAABnOAAAAK"+
        "KwoSDP4VFgAAGxEMCgJ7nwAABG9cAAAGCxIAKJkAAAosSxIAKBcBAAooDwAACi0lEgAoFwEACigOAAAKLRcSACgXAQAKKBAAAAojAAAAAICELkE2C3JwdgBwcxEAAAp6"+
        "BxIAKBcBAAp9cQAABAIfDii8AAAGdB4AAAEMAnukAAAEHxNvpwEACg1zEwAABhMKEQoIIOgDAAAocwAABn0IAAAEEQoCe6QAAAQfD2+nAQAKfRcAAAQRCgl9GAAABBEK"+
        "AnukAAAEHxBvpwEAChb+AX0oAAAEEQoCe6QAAAQfEm+nAQAKF/4BfSkAAAQRCgJ7sAAABH0qAAAEEQoCHx9yknYAcCjOAAAGfQoAAAQRCgIfIHKidgBwKM4AAAZ9CwAA"+
        "BBEKAh8eclFuAHAozgAABn0JAAAEEQoCHyJyrnYAcCjOAAAGfQ4AAAQRCgJ7pAAABB8Pb6cBAAoXLg8CHyFyunYAcCjOAAAGKwkjAAAAAAAAAAB9EgAABBEKAh8jctJ2"+
        "AHAozgAABn0MAAAEEQoCHyRy4HYAcCjOAAAGfQ0AAAQRCgksCyMAAAAAAAAAACsNAh8lcuh2AHAozgAABn0TAAAEEQoJGDMLIwAAAAAAAAAAKw0CHyZy+HYAcCjOAAAG"+
        "fRQAAAQRCgkXLgsjAAAAAAAAAAArDQIfJ3IGdwBwKM4AAAZ9FQAABBEKCRgzCyMAAAAAAAAAACsNAh8ochJ3AHAozgAABn0WAAAEEQoCHylyIHcAcCjOAAAGfREAAAQR"+
        "CgIfKnIwdwBwKM4AAAZ9DwAABBEKAh8rcj53AHAozgAABn0QAAAEEQoTBAIfLSjBAAAGb8QBAApy6y4AcCjqAAAKLRwCHy4owQAABm/EAQAKcusuAHAo6gAACjmpAAAA"+
        "EgUCHy1yWHcAcCjOAAAGAh8ucmh3AHAozgAABigBAAAGEgV7AQAABCgPAAAKLTwSBXsCAAAEKA8AAAotLhIFewEAAAQoEAAACiMAAAAAgIQuQTAXEgV7AgAABCgQAAAK"+
        "IwAAAACAhC5BNgtyeHcAcHMRAAAKegICe58AAAQRBQJ7nwAABHtxAAAEb1kAAAZzqwEACn2eAAAEEQQRBXPgAAAKfSsAAAQrDAJ8ngAABP4VIwAAGwJ7pAAABB8Rb6cB"+
        "AAotHxEEJXsJAAAEEQR7CAAABCN7FK5H4XqEP1pafQkAAAQRBG8SAAAGCBEEKHUAAAYCcrx3AHAWKMsAAAYCe6IAAAQfNW+1AQAKKKAAAAYmAnugAAAEEQRzNQAABhMG"+
        "c5AAAAYTCxELAnuZAAAEfX8AAAQRCwh9gwAABBELAh8NKLwAAAZ9ggAABBELAh8LKLwAAAZ9gAAABBELAh8MKLwAAAZ9gQAABBELB32EAAAEEQsRBn2FAAAEEQsGfYkA"+
        "AAQRCwJ7pAAABB8Rb6cBAAoW/gF9igAABBELEwcRB299AAAGAhEHfaEAAAQCe6IAAAQeb7UBAAoXKJ4AAAYmEQZ7VQAABBcuKREGe1UAAAQYLhhy4ncAcBEGe1YAAASM"+
        "NwAAASiBAQAKKwxyrFoAcCsFcthaAHATCAIfNB8SjQIAAAETDRENFhEIohENF3KsWQBwohENGBEEfAgAAARyIwAAcCgKAAAKohENGXIQeABwohENGhEEbxEAAAaMNwAA"+
        "AaIRDRsoogEACqIRDRxyLHgAcKIRDR0RBntbAAAEjAIAAAKiEQ0eckJ4AHCiEQ0fCQd7cQAABCi6AAAGohENHwpytFsAcKIRDR8LEQd8hwAABHIjAABwKAoAAAqiEQ0f"+
        "DCiiAQAKohENHw1yXngAcKIRDR8OEQZ8YAAABHIjAABwKAoAAAqiEQ0fD3JueABwohENHxARB3uIAAAEbw8BAAqMNwAAAaIRDR8Rcoh4AHCiEQ0oUgAACijAAAAGEQR7"+
        "GAAABBguB3LrLgBwKwVynHgAcBMJEQZ7WQAABBYxDhEJchh5AHAoEgAAChMJEQZ7YAAABBEEewkAAAQj8WjjiLX45D5ZNA4RCXJOeQBwKBIAAAoTCREEeyoAAAQtDhEJ"+
        "cox5AHAoEgAAChMJAhEJAnubAAAELAgCe5wAAAQtB3LrLgBwKwVyzHkAcHIiegBwKAsAAAoWKMsAAAYCe6IAAAQfMm+1AQAKfpQAAAQXKJ8AAAYmAnuiAAAEHzJvtQEA"+
        "CiigAAAGJiobMAMASQAAAF4AABEEjmkYLwEqFhcOBCg6AAAKBSisAAAGCgMGKK4AAAYLAwQEjmkoswAABi0LcpR6AHBzEQAACnreEAMHKK4AAAYmBiitAAAGJtwqAAAA"+
        "ARAAAAIAHwAZOAAQAAAAAB4CKAwAAAoqHgIoDAAACioDMAUAoAAAAAAAAAACfOQAAAR7uwAABGwjAAAAAAAA4D9aDwF7AQAABAJ75QAABHs1AAAEAnvlAAAEezYAAARY"+
        "IwAAAAAAAOA/WlkCe+YAAARaWCgrAAAKaQJ85AAABHu8AAAEbCMAAAAAAADgP1oPAXsCAAAEAnvlAAAEezcAAAQCe+UAAAR7OAAABFgjAAAAAAAA4D9aWQJ75gAABFpZ"+
        "KCsAAAppc9sAAAYqdgJ76QAABAJ76AAABHvnAAAEA2/HAQAKb8gBAAoqAAAbMAcAMgYAAF8AABFz/QAABhMWERYPAXvEAAAEfeQAAAQPAXvDAAAECgYRFnzkAAAEAnut"+
        "AAAEKKUAAAYmAnugAAAELUAGAnuqAAAEKK4AAAYLBn6WAAAEKK8AAAYmBhcosAAABiYGcth6AHAVERZ85AAABB8lKKYAAAYmBgcorgAABiYqERYCe6AAAAR7OgAABH3l"+
        "AAAEERYRFnzkAAAEe7sAAAQCHx4ovgAABllsI3sUrkfheoQ/ERZ75QAABHs2AAAEERZ75QAABHs1AAAEWSgUAAAKWxEWfOQAAAR7vAAABAIfHii+AAAGWWwjexSuR+F6"+
        "hD8RFnvlAAAEezgAAAQRFnvlAAAEezcAAARZKBQAAApbKBMAAAp95gAABBEWERb+Bv4AAAZzyQEACn3nAAAEc8oBAAoMc1MAAAoNAnugAAAEezkAAARvHQAAChMXK1cS"+
        "FygeAAAKEwQRBG8hAAAKExgrHRIYKCIAAAoTBQgRFnvnAAAEEQVvxwEACm/IAQAKEhgoJAAACi3a3g4SGP4WBwAAG28lAAAK3AkRBG8fAAAKb1QAAAoSFygmAAAKLaDe"+
        "DhIX/hYFAAAbbyUAAArcIP8AAAAg2wAAACCyAAAAKLUAAAYoqwAABhMGBhEGKK4AAAYTBwYXKLEAAAYmBghvywEACglvzAEACglvVQAACiiyAAAGJt4SBhEHKK4AAAYm"+
        "EQYorQAABibcAnyeAAAEKKQBAAosCAJ7nwAABC0MEhn+FQ4AABsRGSsbAnufAAAEAnyeAAAEKKUBAApvVwAABnPgAAAKEwgCe6EAAAQ5SAIAABQTD3P/AAAGExAREBEW"+
        "fegAAAQCe6EAAAR7hQAABBMJEQl7VAAABBMKEggRCXtbAAAEKOAAAAoREHPKAQAKfekAAAQREHvpAAAEERZ75wAABBEJe1oAAAQWbz8AAAp7QgAABG/HAQAKb8gBAAoX"+
        "EwsrUBEJe1oAAAQRC28/AAAKExoSGhEJe1oAAAQRCxdZbz8AAAp7QgAABCN56SYxCKyMPxEPLQ8REP4GAAEABnNMAAAKEw8RDygnAAAGEQsXWBMLEQsRCXtaAAAEbz4A"+
        "AAoyoBEQe+kAAARvywEAChMMAgYRDCDUAAAAIOsAAAAg8gAAACi1AAAGERZ75gAABBEKewgAAARaKCsAAAppKNAAAAYCBhEMfpcAAAQCFyi+AAAGKNAAAAYRCnsYAAAE"+
        "LX0fQY0VAAACEw0WEw4rVBENEQ6PFQAAAhEWe+cAAAQRCXtbAAAEIxgtRFT7IQlAEQ5sWiMAAAAAAABAQFsoCwAABhEKexMAAAQoBAAABigCAAAGb8cBAAqBFQAAAhEO"+
        "F1gTDhEOH0AxpgIGEQ1+mAAABAIYKL4AAAYo0AAABhEKexgAAAQXQI4AAAACBhiNFQAAAhMbERsWjxUAAAIRFnvnAAAEEQl7WwAABG/HAQAKgRUAAAIRGxePFQAAAhEW"+
        "e+cAAAQRCXtbAAAEEQp7FgAABCMYLURU+yEJQFojAAAAAACAZkBbKAsAAAYRCnsVAAAEKAQAAAYoAgAABm/HAQAKgRUAAAIRG36YAAAEAhgovgAABijQAAAGAnugAAAE"+
        "ezkAAARvHQAAChMcK3sSHCgeAAAKExFzygEAChMSERFvIQAAChMdKx4SHSgiAAAKExMREhEWe+cAAAQRE2/HAQAKb8gBAAoSHSgkAAAKLdneDhId/hYHAAAbbyUAAArc"+
        "ERIREhZvzQEACm/IAQAKAgYREm/LAQAKfpUAAAQCFyi+AAAGKNAAAAYSHCgmAAAKOnn////eDhIc/hYFAAAbbyUAAArcEggoQQAACjnYAAAAERZ75wAABBIIKEUAAApv"+
        "xwEAChMUAhwovgAABhMVAgYYjRUAAAITHhEeFo8VAAACEhR7twAABBEVWRIUe7gAAARz2wAABoEVAAACER4XjxUAAAISFHu3AAAEERVYEhR7uAAABHPbAAAGgRUAAAIR"+
        "Hn6YAAAEGCjQAAAGAgYYjRUAAAITHxEfFo8VAAACEhR7twAABBIUe7gAAAQRFVlz2wAABoEVAAACER8XjxUAAAISFHu3AAAEEhR7uAAABBEVWHPbAAAGgRUAAAIRH36Y"+
        "AAAEGCjQAAAGKgAAAUAAAAIAWQEqgwEOAAAAAAIARQFkqQEOAAAAAAIA3AEj/wESAAAAAAIAzwQr+gQOAAAAAAIAtASLPwUOAAAAAAMwBgDWAQAAAAAAAAJ7rwAABC0B"+
        "KgJ7tAAABCxVAxguBAMXMxICe6gAAAQYKLYBAAoomAAABiYDH1szNQQtMgJ7ogAABB9ab7UBAAogsQAAAH6UAAAEFSi2AQAKKJwAAAYmAh9aIAEDAAAWKL8AAAYmKgMf"+
        "CTMkBC0hAnuoAAAEfssAAARyInsAcCgSAAAKAnu2AAAEKLcAAAYqAx8eMjgDHy4wMwQgAAMAADMrAnujAAAEAwIDKMEAAAZvqQEACgMfLTIMAnyeAAAE/hUjAAAbAijM"+
        "AAAGKgMfCzIuAx8TMCkEFzMlAnukAAAEAwIDIEcBAAAWKL8AAAYozgEACm+oAQAKAijMAAAGKgQsASoDGTMaAh8scusuAHAowAAABgIozQAABgIozAAABioDHxUzJgIC"+
        "HxUg8AAAABYovwAABhYotgEACijPAQAKfbAAAAQCKMwAAAYqAx0zLQJ8ngAABP4VIwAAGwIfLXLrLgBwKMAAAAYCHy5y6y4AcCjAAAAGAijMAAAGKgMcLgQDFzMHAijP"+
        "AAAGKgMaLgQDGzMTAnugAAAELQtyQHsAcHMRAAAKegMeMwkCe6EAAAQtASoDGDIdAx4wGQIWfa8AAAQCe6gAAAQDKLYBAAoomAAABiYqAAAbMAQAjwEAAGAAABEEIBAB"+
        "AAAzGQIDfagAAAQCKMgAAAYXKLYBAAoM3WwBAAAEHxAzGQMYKLYBAAoomAAABiYXKLYBAAoM3U4BAAAEIBEBAAAzWgIPAyjQAQAKIP//AABqX2kPAyjQAQAKHxBjaSD/"+
        "/wAAXyjSAAAG3iYKAnu0AAAELAL+GgJydnsAcAYouAAABgIGb5MAAAoXKMsAAAbeABcotgEACgzd7AAAAAQfKzM3BR8yKLYBAAooHQEACiwoAg4E0BcAAAIowQEACijR"+
        "AQAKpRcAAAIo0QAABhcotgEACgzdsAAAAAQgNgEAADMeAnusAAAEfpQAAAQozwEACiwMAnusAAAEDN2KAAAABCA4AQAAM2MCe6wAAAR+lAAABCjPAQAKLFEFFyiwAAAG"+
        "JgUCe6IAAAQfNW/SAQAKLB4OBAJ7ogAABB81b7UBAAooHQEACiwIAnuxAAAELQd+lQAABCsFfpgAAAQorwAABiYCe6wAAAQM3h/eFwsCB32zAAAEAxgotgEACiiYAAAG"+
        "Jt4AfpQAAAQqCCoAQTQAAAAAAABHAAAAKAAAAG8AAAAmAAAAIgAAAQAAAAAAAAAAcAEAAHABAAAXAAAAIgAAARswBQAYAQAAYQAAEQIDfacAAAQCFH2zAAAEHyAo0wEA"+
        "CgoC/gbTAAAGc9cAAAYLHyCNPQAAARYGHyAo1AEACgYWIIAAyIAo1QEACgYfDiAIAgAAKNYBAAoGHxAgYgEAACjWAQAKAnupAAAEBgJ7pwAABAd+lAAABCiXAAAGEwUS"+
        "BSjQAQAKDAJ7swAABCwHAnuzAAAEeggVajMfcrB7AHAo1wEACow3AAABcpYaAHAoTQAACnMRAAAKeghpEwTeYQco2AEACgYo2QEACgJ7pgAABG/aAQAKEwYrDxIGKNsB"+
        "AAoNCSitAAAGJhIGKNwBAAot6N4OEgb+FigAABtvJQAACtwCe6YAAARv3QEACgJ+lAAABH2sAAAEAhZ9rwAABNwRBCoBHAAAAgDNABzpAA4AAAAAAgAjAJG0AGEAAAAA"+
        "GzAEAFICAABiAAARAiiBAAAKb94BAApv3wEACijUAAAGCgYYLgQGFjABKgYeQLkAAAACe6EAAAQ5rgAAAAJ7mwAABCwVAnucAAAELQ0CAnuhAAAEfZ0AAAQqAnuhAAAE"+
        "AnuaAAAEAnubAAAEb48AAAYLAnubAAAELALebt4lDAJ7oQAABBZvjQAABiiiAQAKCCjfAAAGKAsAAAoXKN4AAAbeRwJ7oQAABBdvjQAABg0ohwEACm/gAQAKb+EBAAoH"+
        "b+IBAAreHBMECSiiAQAKcvB7AHARBCjfAAAGKKMBAAoN3gAJFijeAAAGKgYaLgcGG0A3AQAABhouHQJ7pAAABB8Tb6cBAAosB3IwfABwKwxyYHwAcCsFcqJ8AHAo4QAA"+
        "BhMFEgUopAEACjn+AAAABhpAqQAAAAJ7nwAABHtxAAAEEwYCe6MAAAQfLG+mAQAKb8QBAApy6y4AcCjqAAAKLDQCe6MAAAQfLG+mAQAKHywfLm/FAQAKIKcAAAAorAEA"+
        "ChIGKMYBAAotC3JwdgBwcxEAAAp6AnufAAAEEgUopQEACm9YAAAGEQZZEwcRByMAAAAAAAAAADULcvZ8AHBzEQAACnoCe6MAAAQfHxIHckp9AHAoCgAACm+pAQAKK04C"+
        "EQV9ngAABAJ7nwAABBIFKKUBAApvVwAABhMIAnujAAAEHy0SCHsBAAAEKLoAAAZvqQEACgJ7owAABB8uEgh7AgAABCi6AAAGb6kBAArd2v3//xMJAhEJb5MAAAp9sgAA"+
        "BAIGGi4Hclx9AHArBXJ0fQBwEQkouAAABt2u/f//AABBTAAAAAAAAE4AAAAkAAAAcgAAACUAAAAiAAABAAAAAKQAAAAXAAAAuwAAABwAAAAiAAABAAAAAN8AAABHAQAA"+
        "JgIAACwAAAAiAAABAzADAFAAAAAAAAAAfhwBAAqAlAAABB8bHzAfRii1AAAGgJUAAAQfSh9fH3MotQAABoCWAAAEFh9nIKQAAAAotQAABoCXAAAEIMYAAAAfRh8MKLUA"+
        "AAaAmAAABCo+AgN9twAABAIEfbgAAAQqigIDfbkAAAQCBH26AAAEAgMFWH27AAAEAgQOBFh9vAAABCoAGzAEAHoAAABjAAARfssAAAQDLQdyjH0AcCsFcqZ9AHAoEgAA"+
        "CgoohwEACm/jAQAKLCQohwEACm/kAQAKCwdv5QEACgcGcjhfAHACKAsAAApv5gEACioogQAACm/eAQAKb98BAAoMCAYCKLcAAAbeFSYIAgYDLQQfQCsCHzAo3QAABibe"+
        "ACoAAAEQAAAAAFoACmQAFQIAAAETMAMANwAAAGQAABECdbEAAAEKBiwccrp9AHAGb+cBAAqMNwAAASiiAQAKKE0AAAorBXLrLgBwAm+DAQAKKBIAAAoqABswAwBSAAAA"+
        "ZQAAESiBAAAKb94BAAoKBhdv6AEACgsHGy4bcsp9AHAHjDcAAAFylhoAcChNAAAKcxEAAAp6Am/pAQAK3hcGF2/qAQAKHwozC3L4fQBwcxEAAAp63CoAAAEQAAACADIA"+
        "CDoAFwAAAAAeAigMAAAKKh4CKAwAAAoqAzAGAEIAAAAAAAAAKIEAAApv3gEACgJ76wAABHvqAAAEclZ+AHB+ywAABCgLAAAKAnzsAAAEAnztAAAEAnvvAAAEAnzuAAAE"+
        "b+sBAAoqAAAbMAQAswAAAGYAABFzAQEABg0JAn3qAAAEKIcBAAoKBhd+ywAABHJefgBwKBIAAApvigEACgtzAgEABgwICX3rAAAECBZ97AAABAgWfe4AAAQIGY0uAAAB"+
        "fe8AAAQI/gYDAQAGc+wBAAoo4AAABgh77gAABBgzJgh77wAABBaZCHvvAAAEF5kIe+8AAAQYmXNwAAAKc6sBAAoTBN4fEgX+FSMAABsRBRME3hEGBxRvkgEACgYHFG+P"+
        "AQAK3BEEKgABEAAAAgAqAHWfABEAAAAAEzACADsAAABnAAARKIcBAAoKBm+IAQAKb4kBAAoLBywZB2/tAQAKFzMQBm/uAQAKLAgHb3EAAAotC3JwfgBwcxEAAAp6ByoA"+
        "GzAEALwBAABoAAARFAoohwEACgsHb4gBAApviQEACm9xAAAKb+8BAAp1hAAAAQoGLQty1n4AcHMRAAAKeijiAAAGDAYogwAABi0Lchx/AHBzEQAACnoIBiiEAAAGDQkG"+
        "b4sAAAYJBm+MAAAGB2/jAQAKOtYAAAAogQAACm/eAQAKBiiCAAAGLRVygn8AcAZvFgEACigSAAAKOKUAAAAejQIAAAETCREJFnLkfwBwohEJFwZvFgEACqIRCRgJe4UA"+
        "AAR7VAAABHsbAAAELQdyEoAAcCsFcjCAAHCiEQkZCXuFAAAEe1QAAARvDgAABi0HcusuAHArBXJUgABwohEJGnJsgABwohEJGwl7hQAABHtUAAAEbxEAAAaMNwAAAaIR"+
        "CRxygoAAcKIRCR0Je4gAAARvDwEACow3AAABohEJKFIAAApv8AEACt4DJt4AFhMI3nMTBBYTBXKWgABwEwYGLBcGKIoAAAYXEwURBnIKgQBwKBIAAAoTBt4eEwcRBnLl"+
        "gQBwKKIBAAoRByjfAAAGKKMBAAoTBt4AEQYoogEAChEEKN8AAAYoCwAAChco3gAABt4GJhcTCN4MEQUtAxcrARYTCN4AEQgqQWQAAAAAAABrAAAA0wAAAD4BAAADAAAA"+
        "sQAAAQAAAABSAQAAHAAAAG4BAAAeAAAAIgAAAQAAAACMAQAAGwAAAKcBAAAGAAAAAgAAAQAAAAACAAAARAEAAEYBAABzAAAAIgAAARswAwDGAAAAaQAAESjiAAAGCiiB"+
        "AAAKCwdvGAEACn4cAQAKEgJv8QEACgdvGAEACggSA2/yAQAKBm9xAAAKb+8BAAp1gQAAARMEEQQofgAABi0LchuCAHBzEQAACnoJLSoohwEACm/jAQAKLAtyb4IAcHMR"+
        "AAAKegYRBBdzuQAABijVAAAGFhMG3kQJFy4FFxMG3jsGEQQohAAABghvhgAABhYTBt4oEwVyvYIAcCiiAQAKEQUo3wAABigLAAAKFyjeAAAG3gMm3gAXEwbeABEGKgAA"+
        "ARwAAAAAnQAeuwADAgAAAQAAAACbmwAoIgAAAQoWKgoWKgYqChcqknJygwBwKPMBAApywoMAcCj0AQAKb/UBAAooEgAACoDLAAAEKh4CKAwAAAoqQlNKQgEAAQAAAAAA"+
        "DAAAAHY0LjAuMzAzMTkAAAAABQBsAAAAODUAACN+AACkNQAAHCsAACNTdHJpbmdzAAAAAMBgAAD8gwAAI1VTALzkAAAQAAAAI0dVSUQAAADM5AAAJB0AACNCbG9iAAAA"+
        "AAAAAAIAAAFXHaIdCQoAAAD6JTMAFgAAAQAAALcAAAAmAAAA7wAAAAMBAADPAQAA9QEAAAoAAAASAAAAaQAAAAQAAAAIAAAACAAAAAMAAAAoAAAAIAAAAAEAAAAFAAAA"+
        "EwAAAAEAAAAAAAoAAQAAAAAABgDmAN8ABgDwAN8ABgD3AN8ABgCdAt8ABgA1AxoDBgCUA98ABgDqAxoDCgCtBaIFCgC7BaIFCgDdBaIFKwDmBQAACgDrBaIFCgD7BZsF"+
        "CgADBpsFCgApBpsFDgBsBmIGQwB1BgAAEgC2BhoDFgDRBpsFCgD5BqIFCgAVB6IFCgAfB6IFCgBAB6IFCgBXB6IFCgBrB6IFCgCKB6IFCgCeB6IFCgCvB6IFCgC+B6IF"+
        "CgADCKIFCgC8CKIFCgDJCKIFBgCwCaQJBgDPC98ABgC+DN8ABgDLDN8ABgBpDd8ABgBVDjYOBgBzEN8ABgD3ENcQBgAXEdcQBgBBETYOBgBXETYOBgBiEd8ABgBsEd8A"+
        "BgCOEd8ABgCVEd8ABgDxEd8ABgD+ERoDBgAQEt8ABgAWEhoDBgAnEtcQFwBCEgAABgB5Et8ABgCTEt8AHwCuEgAA4wBCEgAABgD/EhoDBgAzE98ABgAOFN8ABgAaFN8A"+
        "FgAwFJsFCgBFFKIFCgBnFKIFCgCQFKIFCgDCFKIFCgDUFJsFCgD2FJsFCgAgFZsFDgBZFWIGDgBwFWIGFgCOFcAGCgCiFZsFCgCoFZsFDgAMFmIGBgA6Ft8ADgBRFmIG"+
        "DgBvFmIGCgCsFpsFCgCxFpsFCgAXBZsFPwG3FgAACgDSFpsFDgDfFmIGSwBCEgAACgAjF6IFCgA0F6IFCgBLF6IFCgB6F6IFBgC4F98ACgDrF6IFCgACGKIFcwEjGAAA"+
        "CgBMGKIFCgBoGKIFCgCBGKIFCgCtGKIFZwCSGQAAZwDeGQAAawAdGgAACgBPGpsFbwBvGgAACgCKGpsFZwCPGwAACgCwG6IFcwAjGAAACgBaHKIFCgDHHKIFswEjGAAA"+
        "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"+
        "AAABALUNAAACAPMMAAABALUNAAACAPMMAAABALUNAAACALcNAAABALkNAAABALkNAAABALUNAAABALUNAAACAPMMAAABALsNAAABAL0NAAACAL8NAAABALsNAAABALUN"+
        "AAABALUNAAACAMINAAADAMQNAAABALsNAAABALsNAAACAPMMAAABALsNAAABALsNAAABALsNAAABAMYNAAACAMgNAAADAMoNAAABALUNAAACAPMMAAADAMgNAAABAM0N"+
        "AAABANMNAAABALsNAAABANMNAAABALsNAAABALsNAAACANUNAAADANcNAAABANsNAAACAOANAAADAOQNAAABAOkNAAACAO4NAAADAPMNAAABAMINAAABAPwNAAACAMgN"+
        "AAADAAIOAAABALsNAAACAAcOAAABALUNAAACAPMMAAADAAcOAAABAA0OAAACALUNAAADAPMMAAABAPoMAAACALkNAAABABIOAAACABQOAAABABoOAAACAMgNAAADACAO"+
        "AAABACYOAAABAMYNAAACANUNAAABALsNAAACACgOAAABAC0OAgACADIOAgADAGIOAAABALsNAAACACgOAgADAGcOAAABAO8MAAACALUNAAADAG4OAAABAHIOAAACAHcO"+
        "AAABANMNAAABANMNAAACAH0OAAADANcNAAABALsNAAABALUNAAACAG4OAAABAOANAAABAHcOAAACAH8OAAABAIMOAAACAH8OAAADAHcOAAABAO8MAAACAPEMAAABANMN"+
        "AAABAIkOAAACAI0OAAABANMNAAACALsNAgADAJUOAAABANMNAAACAMINAAABANMNAAACACYOAAABALUNAAACAPMMAAADAO4NAAABAJoOAAACAKAOAAADAKUOAAABALUN"+
        "AAACAPMMAAABALUNAAACAPMMAAABALsNAAABALsNAAABALsNAAABALkNAAACABIOAAABALsNAAACAKwOAAABALsNAAACAKwOAAABALkNAAABAB4NAAACAP0MAAABAK4O"+
        "AAABALEOAAABAK4OAAABALEOAAACAM0NAAADALYOAAAEAL0OAAAFAMEOAAABAK4OAAABALUNAAACAPMMAAABAPMMAAABAMcOAAABAPMMAAACAK4OAAADANUNAAABAO8M"+
        "AAABAPMMAAACAPMNAAADAMkOAAABAPMMAAACAM8OAAADAG4OAAAEANMOAAABALsDAAACANUNAAADAK4OAAABAKUOAAACANUNAAADANgOAAAEAOAOAAABAPMMAAACALsD"+
        "AAABACYOAAACANUNAAADALsDAAABAOYOAAACANUNAAADAFILAAABAO0OAAACAK4OAAADAFgLAAABAPEOAAACABIOAAADAPQOAAAEAPkOAAAFAP4OAAABAKIDAAACAPoM"+
        "AAABAKIDAAABAKIDAAACANUNAAABALUNAAACABIOAAADALsDAAAEAPkOAAAFAP4OAAABALkNAAACABIOAAADALsDAAAEAPkOAAABAAQPAAACAAkPAgADAA8PAAABABYP"+
        "AAACAGcOAAADABwPAAABAAQPAAACAAkPAAABACIPAAACAGcOAAADANcNAAAEABIOAAAFAAQPAAAGAIMOAAABAC0OAAACABIOAAADACYPAAABAH0OAAABAH0OAAABAH0O"+
        "AAABAH0OAAABAH0OAAABAH0OAAABALsNAAACAK4OAAABALsNAAABAPoMAAABACoPAAACAM8OAAABAPUMAAABACoPAAACAC8PAAABAK4OAAABAK4OAAABAK4OAAABADcP"+
        "AAABAK4OAAABAD8PAAACAEgPAAABAK4OAAABAK4OAAACAPoMAAABAK4OAAACAPoMAAADAFMPAAABAH0OAAACAKIDAAABAH0OAAABAJULAAACAFcPAAADAIoLAAAEAFsP"+
        "AAAFAGAPAAABAGQPAAACAGgPAAABAG8PAAACAHIPAAADAHYPAAAEAHsPAAAFAO8MAAAGAPEMAAAHAIEPAAAIALADAAAJAIMPAAAKAPoMAAALAIcPAAAMAIsPAAABALAD"+
        "AAACAJEPAAABALADAAACAPMMAAADACYOAAABALADAAACAJcPAAADAJsPAAAEAJ4PAAABALADAAACAJcPAAADAJsPAAAEAHYPAAABALADAAACAKEPAAABALADAAACAKQP"+
        "AAADAKkPAAABALADAAABALADAAACAK8PAAABALADAAACALQPAAABAAQDAAACAHsPAAADALgPAAAEAG8PAAABALADAAACAL0PAAADAO8MAAAEAPEMAAAFAIEPAAAGAMEP"+
        "AAAHADINAAABABYNAAACAKQPAAADAMQPAAABABYNAAACAHYPAAADACYOAAAEAKQPAAAFADINAAABALADAAABALADAAACABYNAAABALADAAACAP0MAAABAMEPAAACAIEP"+
        "AAADAMoPAAAEAM4PAAAFANUPAAAGANwPAAAHAOMPAAAIAOkPAAAJAPAPAAAKAPgPAAALAP8PAAAMAAQQAAANAAwQAAAOABIQAAABABcQAAABAHsPAAACAHcOAAADABcQ"+
        "AAABAH0OAAABALADAAACAH0OAAABALADAAACABsQAAABALADAAACACEQAAABALADAAACACEQAAABALADAAACACYQAAADACoQAAAEADAQAAABALADAAACACYQAAADADAQ"+
        "AAABADYQAAABAAQDAAACAKwOAAADAPMMAAABADsQAAACAEEQAAABAEkQAAACADsQAAADAEEQAAABAFAQAAACAG8PAAABALsNAAACAKUOAAADAFYQAAABALkNAAABAPoM"+
        "AAACAKAOAAABAPoMAAABALADAAABALkNAAABAPoMAAACAJcPAAADALUNAAABAPoMAAACAMYNAAABAPoMAAABAPoMAAACAPUMAAADAHYPAAAEAO8MAAAFAPEMAAAGAIEP"+
        "AAAHAMEPAAAIAHsPAAAJAGEQAAABAO8MAAACAPEMAAADAIEPAAAEAMYNAAABAO8MAAACAPEMAAADAMYNAAABAPoMAAACAO8MAAADAPEMAAAEAIEPAAAFAMYNAAABAPoM"+
        "AAACAO8MAAADAPEMAAAEAIEPAAAFADsQAAAGAGYQAAABAPoMAAACAO8MAAADAPEMAAAEAIEPAAAFAOgLAAAGAG4QAAABALADAAACAIcQAAABAI8QAAABAJcPAAACAJcQ"+
        "AAABAPoMAAACANMOAAABABYNAAACALUNAAADABsQAAAEAHcOAAABAJ0QAAABAPoMAAACAKIQAAABALADAAACAJcPAAADAJsPAAAEAJ4PAAABAEkQAAABAKcQAAACAK4Q"+
        "AAABALADAAACAJcPAAADAJsPAAAEAJ4PAAABALADAAACAJcPAAADAJsPAAAEAJ4PAAAFALUQAAAGAKcQAAABAGgPAAABAMcOAAACALkNAAABAO8MAAACAPEMAAADAIEP"+
        "AAAEALADAAABAEkQAAACAL4QAAADADsQAAAEADINAAABAJEPAAACAJcQAAABAG8PAAABAMYQAAABAMsQAAABANIQAAABANIQAAABANIQAAABANIQAAABAGAPAAABAPMM"+
        "AAACANUNAAABAKIDAAABALkNAAABAPMMAAABAPMMAAABALkNAAABACIPAAABALcNAAACALkNAAABALcNAAACALkNAAABALsNAAABALsNMQENAUQAOQENAUQAQQENAWcB"+
        "SQENAUQAUQENAXoMYQFnEYEMaQENAYYMYQGGEYEMYQGKEYEMcQFjAY8MeQGcEZQMEQANAUQAYQGjEYEMcQGrERgFcQG2ERgFYQElBoEMEQENAYYMeQGcEZsMYQG8EbQM"+
        "YQGyA7QMDADAEcEMDADVA18AcQHnEc8MFAANAQ8MHAAJEukMkQEiEvoMoQENAUQADAANAUQAJABNEjMNLABbEkkNNADVA18ANABnElUNNABNEjMNPABbEkkNDAAWBGMN"+
        "PABwEk8AsQGFEkQALABwEk8AJADVA18AJABnElUNRAC3DGMNYQGNErQMYQFhBYEMkQFdAxQONAANAUQANAAWBGMNTACZEkUOTAClEk4OTAANAUQAVAANAUQAJAANAUQA"+
        "TAC8EmgOXABNEn0OZABbEkkNVADFEpIOVAAWBJIOTABnEpgOYQGyA58ONADOEkQAJAAWBGMNZABwEk8AbADVA18AbABnElUNbAANAUQAdADWEk8AdADjEkkNbAAWBGMN"+
        "bAANAWcBdAD1EkkNbAClEmwPbAANE3MPfAANAQ8MfAC3DJgObAA6E/wLbABoE2wPRAANAQ8MeQGcEV8QYQEKFIEMhAANAUQAhAAWBGMNhABnElUNeQGcEZ4QjAANAUQA"+
        "jAAWBGMNjADVA18AjABnElUNjAA6E/wLYQEWFIEMYQG8EZ8ONAClEmwPYQEOBoEMlAANAUQAlAAWBGMNlABnElUNJAAfFGcBnAANAUQApAANAUQAUQAoFBgSnAAWBGMN"+
        "8QE9FB8SpAAWBJIOnABnElUNQQBPFCQSnADVA18AcQAJAQoAcQALAQoAcQAMBgoAcQANAU0SaQAJAQoAaQALAQoAaQAMBgoAaQANAU0SeQBaFFQSnABNEjMNrABbEkkN"+
        "rABwEk8AUQB5FG8SAQKmFHUSEQLuFH4SIQIHFYQSIQISFYkSKQIoFUQAEQAwFaISiQBAFUgAiQBLFQIBiQBSFQIBeQGcEawStAANAWMNMQJjFdgSMQJ4Fd4SOQKCFeQS"+
        "QQKeFe4SSQKyFfYSUQLCFQoAUQLFFQoAUQLIFQoASQIHFYQSvAANAQ8MJAAiEjITxAANAUQAxABnElUNxADVA18ADABnElUNxAAWBGMNMQIBFnMTgQAYFngTEQEmFjkA"+
        "eQEyFoYTEQENAVwLgQBBFqUTiQBhFq0TiQB/FrITtADWEk8AgQCNFrcTgQCeFsETeQLAFskTeQLXFs8TMQLmFtUToQLvFtsTtADjEkkNNAAfFGcBYQD+FhgSOQIIF0wU"+
        "pABNElUUzABbEkkNoQIUF2cUzABwEk8AsQI7F5kUuQJTF58UwQJfF18AuQJqF6UUqQCHF6sUyQKUF9sLwQKlF7IUqQCsFzkAeQHJF8AUyQLQFzkAwQLfF8kU2QIUGM8U"+
        "4QIUGNUU2QIpGE8AyQI7GE8AsQBdGOYU+QL1EiQAuQD1EiQAuQCOGOwUwQCXGPgUwQDDGP4UCQP1El8AwQDcGP4UwQDzGF8AOQIIGQQVwQAXGU8AwQA6GQ0VwQBNGQ0V"+
        "wQBjGQ0VwQB7GQ0VyQCeGRoVyQCtGSAVyQC/GSQAyQDMGSAVyQDwGSUVyQAFGiAV0QAsGjcV0QA+GiQA0QBVGj0VKQNkGkMVKQMHFYQS2QB7GlIV2QCQGlgV2QCiGl8V"+
        "2QDBGl8V2QDdGl8V2QD6Gl8VyQAUG08AyQApGyQAyQA3GyQAyQBGGyAVyQBaG/gUyQB2GyAVyQChG2QVSQPAG2oVOQPVG4QSdAANAWMN4QDlG4AV4QD2G/gU4QAGHPgU"+
        "4QAXHPgU4QArHPgU4QBBHPgUUQBuHIYVWQOJHIwVsQKkHDkAeQG5HJQV2QLVHJoVYQPlHKAVcQMNHaYVeQMNHUMVgQM/HawV2QJhHbIV2QJxHbgV2QKHHV8AiQOcHU8A"+
        "iQOxHU8AoQDCHSQAmQPhHfgUiQPvHfgUiQMLHr0VoQMcHsMViQNIHskVkQNrHs8VkQN8HvgUkQOXHiAVoQCrHtUViQPNHtoVwQPwHuAVwQMEHyAVoQArH+YV2QNWH+wV"+
        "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"+
        "bxS4FNsU8hQSFSsVSBVzFQkWRhZlFnMWmRagFq4Wvhb4FgcXcBfKF+UX+hdKGLoYCBlAGZIZvRn2GUYaURpyGn0agxqPGrEayhrRGukaCxtAG88bBRwyHFIcWhxgHIUc"+
        "phy0HNQcAgABAAQAAwAJAAcACwAIAAAAbAE9AAAAcQE9AAAAyAJjAAAAzQJjAAAA2QI9AAAA3wJnAAAAEARnAAAAlgU3AgIABQADAAIABgAFAAIADgAHAAIADwAJAAIA"+
        "EAALAAIAEQANAAIAKwAPAAIANAARAJEnnCemJ7oM2QzhDCgNPQ1ODVsN4Q09DmIOdA6JDvMO+g61D5gQ1hCPEQoSERJZEqYSJhM9E18UTxY5F+YZ7hkMGhMaGhohGi0a"+
        "PxprGocaLxs5G/4bRAEvAWMJAQAAATEBewkBAEQBMwGFCQEABAE1AZUJAQAEATcBvgkBAAQBOQHNCQEABAE7Ac0JAQAAAT0B4wkBAAABPwHwCQEAAAFBAf8JAQAAAUMB"+
        "DAoBAAABRQEeCgEAAAFHAS4KAQAAAUkBQQoBAAABSwFOCgEABAFNAVcKAQAAAU8BYQoBAAABUQFnCgEAAAFTAXEKAgAEAVUBfwoCAAABVwGLCgIAAAFZAZwKAgAAAVsB"+
        "pgoCAAABXQGzCgIAAAFfAcAKAgAAAWEBzQoCAAABYwHXCgIAAAFlAecKAgAAAWcB8woCAAQBaQH8CgMAAAGTAXUoAQAEAbsBTQ0BAASAAAAAAAAAAAAAAAAAAAAAADUR"+
        "AAAEAAAAAAAAAAAAAAABANYAAAAAAC4KAAAAAAAAAAAAAAAAmwUAAAAALgqkBgAAAAAAAAAAAABiBgAAAAAEAAAAAAAAAAAAAAABAKoGAAAAAC4KAAAAAAAAAAAAAAAA"+
        "wAYAAAAACgAJABQAEwAVABMAFgATABcAEwAYABMAGgAGABsACwAcAAsAHQALAB4ACwAfAAsAIAALACEAEQAiABIAIwATACQAEwAlABkAJgAZADUACw0AAAA8TW9kdWxl"+
        "PgBRTVNwaXJhbDExMy5kbGwAU1BWAFNQUmV0cmFjdABTUENvbmZpZwBTUEVkZ2UAU1BUcmVlAFNQU2hhcGUAU1BDdXQAU1BHcmlkAFBhaXIAU1BQbGFuAFNQR3JvdXBO"+
        "b2RlAFNQRnJhbWUAU1BPcHRpb25zAFNQTmF0aXZlAFNQTW90aW9uAFNQSm9iAFNQU3RhdGUAU1BGb3JtAERpYWxvZ1Byb2MAUFQAUmVjdABJdGVtAE1vbml0b3IATlhf"+
        "U3BpcmFsX1BvY2tldABtc2NvcmxpYgBTeXN0ZW0AVmFsdWVUeXBlAE9iamVjdABNdWx0aWNhc3REZWxlZ2F0ZQBYAFkALmN0b3IAb3BfQWRkaXRpb24Ab3BfU3VidHJh"+
        "Y3Rpb24Ab3BfTXVsdGlwbHkAZ2V0X0xlbjIAZ2V0X0xlbgBVbml0AExlZnQARG90AENyb3NzAFJheQBUb1N0cmluZwBMZW4yAExlbgBSYWRpdXMARGVncmVlcwBIZWln"+
        "aHQAR2FwAFRyaW0ARABTdGVwAERlcHRoAER6AFNpZGUAQm90dG9tAFNhZmUARmVlZABQbHVuZ2UAUnBtAEJsZW5kAEVudHJ5UgBBbmdsZQBSdW4AQXoATW9kZQBFbnRy"+
        "eQBOYXRpdmUASW53YXJkAFByb2dyZXNzaXZlAEFyY0NlbnRlclN0YXJ0AExpbmVhckhlbGl4AEhvbGUARnJlZVJhZGl1cwBBcmNEZWdyZWVzAFN0YXJ0R2FwAGdldF9P"+
        "cGVuAGdldF9DZW50ZXJIZWxpeABBaXIAQXBwcm9hY2gAUmV0cmFjdABEZXBhcnR1cmUARXhpdABGaW5hbEV4aXQAQ2xpbWIARml4ZWQARmluaXNoAE51bGxhYmxlYDEA"+
        "UGljawBnZXRfTGltaXQAZ2V0X0xldmVscwBDaGVjawBPcGVuAENlbnRlckhlbGl4AExpbWl0AExldmVscwBBAEIAVgBJbnYARDIASGl0AEUAbG93AGhpZ2gAbAByAFgw"+
        "AFgxAFkwAFkxAEluY2x1ZGUAU3lzdGVtLkNvbGxlY3Rpb25zLkdlbmVyaWMATGlzdGAxAEJvdW5kAEJlc3QARGlzdABJbnNpZGUAQ2xlYXJhbmNlAENsZWFyAExvb3Bz"+
        "AEVkZ2VzAE8AVQBSAEtpbmQAQm94AFJlY3REaXN0AEFyZWEAUABDAERpcgBBY3Rpb25gMQBXYWxrAHQAbngAbnkAeDAAeTAAaABNYXgAUGVhawBmAHByZXYAcXVldWUA"+
        "QXQAUmFtcFN0YXJ0AGdldF9Db3VudABOb2RlAFJvdXRlAERpY3Rpb25hcnlgMgBMaW5rAE9uRWRnZQBQYXRocwBNaXNzZWQAQ291bnQAQWRkAFRhdQBTAFNwaXJhbHMA"+
        "Q29ubmVjdG9ycwBSZXBhaXJzAExpbWl0ZWQAUQBTdGFydABHcmlkAE1hcmdpbgBQbGFuTGVuZ3RoAEVmZmVjdGl2ZVN0ZXAAUmluZ3MAZ3VhcmQAc2Vuc2UAZ2V0X0hl"+
        "cmUATG9vcEVuZAB3YWxsU3RhcnQAVGFuZ2VudABMZWFkT3V0AEhlbGl4Q2VudGVyAFJldmVyc2VTcGlyYWwARml0c0F0AFByb2plY3QAT3V0c2lkZVN0YXJ0AExlYWRG"+
        "cm9tAExlYWQAU3RhcnRPbk9wZW5pbmcASG9sZUxlYWQAU2V0RW50cnkATGluZQBBcmMAVG8AQXJjT0sAVHJhY2UAQ2hlY2tQYXRoAFR1cm5zAFRyYXZlbABDaXJjbGUA"+
        "TG9jYWwAUmVjdGFuZ2xlAFNpbXBsaWZ5AFJvdW5kAENsb3Nlc3QAUm90YXRlAFNhbXBsZQBNb3JwaABCbGVuZExpbmtzAEdlbmVyYWwASGVyZQBOWE9wZW4ATlhPcGVu"+
        "LkNBTQBOQ0dyb3VwAEdyb3VwAE9yaWVudEdlb21ldHJ5AE1jcwBDb250YWluc1NvdXJjZQBDQU1TZXR1cABWaWV3AE9wZXJhdGlvbgBHdWlkZQBQb2ludDNkAFZlY3Rv"+
        "cjNkAFoARmxvb3IAQm9keVRvcABEZWx0YQBYWQBBYnMAUGFydABSZXNvbHZlTWNzAFJlYWQAQ29weQBCb3VuZGFyeVoARGVmaW5lZFBsYW5lcwBGaW5pdGUATlhPcGVu"+
        "LlVGAFVGQ2FtYm5kAEJvdW5kYXJ5RGF0YQBCb3VuZGFyeVBsYW5lAFVzZUZsb29yAFRvcG9sb2d5AE9wZW5pbmcAU3lzdGVtLkNvcmUASGFzaFNldGAxAE5YT3Blbi5V"+
        "dGlsaXRpZXMAVGFnAFJlYWRSb3dzAEJvdW5kYXJpZXMATmFtZQBEZWZpbml0aW9uAFBsYW5hck1pbGxpbmdCdWlsZGVyAEF0dGFjaABVZGUAVmFsaWQASW5oZXJpdGFi"+
        "bGVUb29sRGVwQnVpbGRlcgBMZW5ndGgASW5oZXJpdGFibGVGZWVkQnVpbGRlcgBGZWVkc0J1aWxkZXIAU3BlZWRzAE5jbVBsYW5hckVuZ1JldEJ1aWxkZXIARXhpdEFy"+
        "YwBOY21DbGVhcmFuY2VCdWlsZGVyAE5jbVBsYW5hckJ1aWxkZXIAQ3V0TGV2ZWxQbGFuYXIAQ2FtUGF0aE1vdGlvblR5cGUASGVsaXgAUmV2b2x1dGlvbnMAQXJjVG9s"+
        "ZXJhbmNlAFByb2dyYW0ATWV0aG9kAEdlb20AVG9vbABGcmFtZQBQbGFuAE1vdmVzAFRvb2xWYWwASXNNaWxsAENoZWNrVG9vbABQdXNoAFdhbGxSYW1wAFJvdGF0ZUFi"+
        "b3V0AFR1cm5zRm9yRW50cnkARml4ZWRIZWxpeABCdWlsZABPdmVycmlkZVoAUGVyY2VudABMZWdhY3kAUGxhbmFyVmVyc2lvbgBQaXRjaFN3aXRjaABIYXNPcHRpb25z"+
        "AE91cnMATG9hZABQb3MARW1pdABQYXRoAFNwaW5kbGUAQ2FtUGF0aFRvb2xwYXRoRXZlbnRUeXBlAE1ldGFkYXRhAFN0cmlwAERpc2NhcmQAV3JpdGUAVmVyaWZ5AHN0"+
        "YWdlAHJvbGxiYWNrAFN1bW1hcnkAU2F2ZVBhcmFtZXRlcnMAQXBwbHkAS2V5AFByZXNlbnQATnVtYmVyAEluZGV4AFNhdmUARwBEaWFsb2dTdHlsZQBaZXJvAERpYWxv"+
        "Z0JveEluZGlyZWN0UGFyYW1XAEVuZERpYWxvZwBDcmVhdGVXaW5kb3dFeFcAU2V0V2luZG93VGV4dFcAU3lzdGVtLlRleHQAU3RyaW5nQnVpbGRlcgBHZXRXaW5kb3dU"+
        "ZXh0VwBTZW5kTWVzc2FnZVcAU2VuZFRleHQARW5hYmxlV2luZG93AEludmFsaWRhdGVSZWN0AFVwZGF0ZVdpbmRvdwBNb25pdG9yRnJvbVdpbmRvdwBHZXRNb25pdG9y"+
        "SW5mb1cAQWRqdXN0V2luZG93UmVjdEV4AFNldFdpbmRvd1BvcwBGaWxsUmVjdABEcmF3VGV4dFcAR2V0REMAUmVsZWFzZURDAEdldERldmljZUNhcHMAQ3JlYXRlRm9u"+
        "dFcAQ3JlYXRlU29saWRCcnVzaABDcmVhdGVQZW4ARGVsZXRlT2JqZWN0AFNlbGVjdE9iamVjdABTZXRUZXh0Q29sb3IAU2V0QmtNb2RlAFNldFBvbHlGaWxsTW9kZQBQ"+
        "b2x5UG9seWdvbgBQb2x5bGluZQBHZXRNb2R1bGVIYW5kbGVXAFJnYgBpbmsAbXV0ZWQAYmx1ZQBvcmFuZ2UAcGFydABlZGl0aW5nAGluc2lkZQBsZWdhY3kAU3VibWl0"+
        "dGVkAGVudHJ5AGZyYW1lAHNoYXBlAGFwcHJvdmVkAGN0AHZhbHVlcwBpbmRpY2VzAGdyb3VwcwByZXNvdXJjZXMAb3duZXIAZm9ybQBtb2R1bGUAZm9udABib2xkAHdo"+
        "aXRlAGZpZWxkAHNjYWxlAHJlYWR5AGZpbmlzaABiYWQAaXNzdWUARXhjZXB0aW9uAGZhaWx1cmUAcmVwb3J0AGNhcHRpb24AZGlhZ25vc3RpYwBSZXBvcnQARXJyb3IA"+
        "Rm9ybWF0AEFkZFBhcmVudABLZWVwAFB4AFNlbmQAU2V0AENoaWxkAExhYmVsAEhlYWQAQnV0dG9uAEZpZWxkAENvbWJvAEluaXQARGlzcGxheUNoaWxkAFNob3dSZXBv"+
        "cnRCdXR0b24AU3RhdHVzAFN0YWxlAFJlZnJlc2hTaGFwZQBOdW0AQ2FsY3VsYXRlAFN0cm9rZQBEcmF3AENvbW1hbmQAUHJvYwBTaG93AEludm9rZQBJQXN5bmNSZXN1"+
        "bHQAQXN5bmNDYWxsYmFjawBCZWdpbkludm9rZQBFbmRJbnZva2UAeAB5AGIAdHlwZQBpZABpbmRleABhY3Rpb24Ac3RhdGUAY2hpbGQAZGMAYXJlYQBkYXRhAGNiAGJv"+
        "dW5kcwB3b3JrAGZsYWdzAFNDUklQVF9WRVJTSU9OAFRpdGxlAE1lc3NhZ2VCb3hXAE1lc3NhZ2UARGV0YWlscwBBY3Rpb24AU2VsZWN0SW5OWABXb3JrAHBvc3R0cAB1"+
        "ZG9wAHVkb3Bjb3B5AHVkb3BkZWxldGUATWFpbgBHZXRVbmxvYWRPcHRpb24AYQBrAHYAcABlAHIyAGkAagBzAGQAZDIAbG9vcHMAcQBjAGRpcgBmcm9tAHRvbABlbWl0"+
        "AHRyZWUAc3RlcABkaWFtZXRlcgBzaGlmdABzZWVkAGxpbWl0AGxpbmsAegBjbGltYgBzd2VwdAByZWFjaABuAG5leHQAc3BlYwBhcmMAU3lzdGVtLlJ1bnRpbWUuSW50"+
        "ZXJvcFNlcnZpY2VzAE91dEF0dHJpYnV0ZQBsaWZ0AGNlbnRlcgBjdXQAaG9tZQB3aWR0aABvAGNhcAB0dXJucwByYXcAY29udG91cgBkaXN0AHNldHVwAHZpZXcAc291"+
        "cmNlAGcAb3AAcm93cwBib2RpZXMAb2xkAGJsYW5rAHUAbGFiZWwAcnBtAG5hbWUAcmVndWxhcgBmaW5hbABsZXZlbHMAam9iAHh5AGZlZWQAa2luZABoZWxpeABkcm9w"+
        "AHNsb3BlAGxlbmd0aABwb2ludABhbmdsZQBlbmQAdG9wAHBhdGgAZGlzY2FyZABjcmVhdGVkAGV4aXN0aW5nAGZyb21EaWFsb2cAbWF4AGRsZwBwcm9jAGFyZwB3aW4A"+
        "cmVzdWx0AGV4AGNscwB0ZXh0AHN0eWxlAHcAcGFyAG1vZABwYXJhbQB2YWx1ZQBtc2cAd3AAbHAAb24AcmVjdABlcmFzZQBmbGFnAG1vbgBtZW51AGlucwBodABicnVz"+
        "aABlc2MAb3JpZW50AHdlaWdodABpdGFsaWMAdW5kZXIAc3RyaWtlAGNoYXJzZXQAb3V0cHV0AGNsaXAAcXVhbGl0eQBwaXRjaABmYWNlAHJnYgBjb2xvcgBtb2RlAHB0"+
        "cwBzaXplcwBjb3VudABmaWxlAHRpdGxlAGNvbnRlbnQAcGFyZW50AHdoZXJlAHVzZXJQYXJhbXMAaGVhZABpbml0aWFsAG9wdHMAUGFyYW1BcnJheUF0dHJpYnV0ZQBj"+
        "b21tYW5kAHZpc2libGUAZXJyb3IAaXRlbQBjb2RlAG9iamVjdABtZXRob2QAY2FsbGJhY2sAbWVzc2FnZQBwaWNrAHByb21wdABhcmdzAFN5c3RlbS5SdW50aW1lLkNv"+
        "bXBpbGVyU2VydmljZXMAQ29tcGlsYXRpb25SZWxheGF0aW9uc0F0dHJpYnV0ZQBSdW50aW1lQ29tcGF0aWJpbGl0eUF0dHJpYnV0ZQBRTVNwaXJhbDExMwBTdHJ1Y3RM"+
        "YXlvdXRBdHRyaWJ1dGUATGF5b3V0S2luZABNYXRoAFNxcnQASW52YWxpZE9wZXJhdGlvbkV4Y2VwdGlvbgBDb3MAU2luAERvdWJsZQBTdHJpbmcAQ29uY2F0AENlaWxp"+
        "bmcASXNJbmZpbml0eQBJc05hTgBNaW4AVG9BcnJheQA8PmNfX0Rpc3BsYXlDbGFzczEAPC5jdG9yPmJfXzAAQ29tcGFyZVRvAENvbXBhcmlzb25gMQBDb21wYXJlcmAx"+
        "AENyZWF0ZQBBcnJheQBJQ29tcGFyZXJgMQBTb3J0AENvbXBpbGVyR2VuZXJhdGVkQXR0cmlidXRlAEVudW1lcmF0b3IAR2V0RW51bWVyYXRvcgBnZXRfQ3VycmVudABn"+
        "ZXRfSXRlbQBNb3ZlTmV4dABJRGlzcG9zYWJsZQBEaXNwb3NlAEF0YW4yAEludDMyAFRyeUdldFZhbHVlAHNldF9JdGVtAEtleUNvbGxlY3Rpb24AZ2V0X0tleXMAQ29u"+
        "dGFpbnMAUmV2ZXJzZQBnZXRfSGFzVmFsdWUAR2V0VmFsdWVPckRlZmF1bHQAZ2V0X1ZhbHVlAElFbnVtZXJhYmxlYDEASW5zZXJ0UmFuZ2UAdHVybgA8U3RhcnRPbk9w"+
        "ZW5pbmc+Yl9fMABGdW5jYDIAUmVtb3ZlUmFuZ2UAPD5jX19EaXNwbGF5Q2xhc3M0ADxIb2xlTGVhZD5iX18zAEluc2VydAA8PmNfX0Rpc3BsYXlDbGFzczcAb2sAPD40"+
        "X190aGlzADxBcmNPSz5iX182ADw+Y19fRGlzcGxheUNsYXNzYgBsaXN0ADxUcmFjZT5iX185ADw+Y19fRGlzcGxheUNsYXNzZQA8PmNfX0Rpc3BsYXlDbGFzczEwAENT"+
        "JDw+OF9fbG9jYWxzZgBsaW0APENoZWNrUGF0aD5iX19kAExvZwBCb29sZWFuAFRhbgBCeXRlAFJlbW92ZUF0AEdldFJvb3QAVGFnZ2VkT2JqZWN0AGdldF9UYWcAQ0FN"+
        "T2JqZWN0AEdldE1lbWJlcnMAZ2V0X0NBTVNldHVwAE5DR3JvdXBDb2xsZWN0aW9uAGdldF9DQU1Hcm91cENvbGxlY3Rpb24ATWlsbE9yaWVudEdlb21CdWlsZGVyAENy"+
        "ZWF0ZU1pbGxPcmllbnRHZW9tQnVpbGRlcgBPcmllbnRHZW9tQnVpbGRlcgBDYXJ0ZXNpYW5Db29yZGluYXRlU3lzdGVtAGdldF9NY3MAQ29vcmRpbmF0ZVN5c3RlbQBn"+
        "ZXRfT3JpZ2luAEdldERpcmVjdGlvbnMAQnVpbGRlcgBEZXN0cm95AE1lbWJlcndpc2VDbG9uZQBwbGFuZV90eXBlAG9yaWdpbgBtYXRyaXgAVUZTZXNzaW9uAEdldFVG"+
        "U2Vzc2lvbgBVRlBhcmFtAGdldF9QYXJhbQBBc2tUYWdWYWx1ZQBOWE9iamVjdE1hbmFnZXIAR2V0AFhmb3JtAE1hdHJpeDN4MwBnZXRfT3JpZW50YXRpb24AWngAWnkA"+
        "WnoAPFRvcG9sb2d5PmJfXzAAQ1MkPD45X19DYWNoZWRBbm9ueW1vdXNNZXRob2REZWxlZ2F0ZTEAZ2V0X0NhbWJuZABDYW1HZW9tVHlwZQBBc2tCb3VuZGFyaWVzAGdl"+
        "dF9NZXNzYWdlAFJlcGxhY2UASW50UHRyAEFza0JvdW5kYXJ5RGF0YQBDYW1NYXRlcmlhbFNpZGUAbWF0ZXJpYWxfc2lkZQBDYW1Cb3VuZGFyeVR5cGUAYm91bmRhcnlf"+
        "dHlwZQBBc2tCb3VuZGFyeUl0ZW1zAEFza0l0ZW1FbnRpdHkARWRnZQBDdXJ2ZQBFZGdlVHlwZQBnZXRfU29saWRFZGdlVHlwZQBCb2R5AEdldEJvZHkAVUZNb2RsAGdl"+
        "dF9Nb2RsAEFza0N1cnZlUG9pbnRzAEdldFBhcmVudABBc2tJbnRWYWx1ZQBBc2tCb3VuZGluZ0JveABPcGVyYXRpb25CdWlsZGVyAFVkZVNldABnZXRfU3RhcnRVZGVT"+
        "ZXQAVWRlTGlzdABnZXRfVWRlTGlzdABnZXRfTGVuZ3RoAENyZWF0ZVVkZUJ5TmFtZQBVZGVQYXJhbWV0ZXIAR2V0UGFyYW1ldGVyAHNldF9Cb29sZWFuVmFsdWUAQXBw"+
        "ZW5kAGdldF9VZGVOYW1lAFN0cmluZ0NvbXBhcmlzb24ARXF1YWxzAGdldF9PcHRpb25UZXh0AEdldENvbnRlbnRzAFBsYW5hck9wZXJhdGlvbkJ1aWxkZXIAQ3V0UGF0"+
        "dGVybkJ1aWxkZXIAZ2V0X0N1dFBhdHRlcm4AVHlwZXMAZ2V0X0lzbGFuZENsZWFudXAAZ2V0X0Jvb2xlYW5WYWx1ZQBQYXJhbVZhbHVlSW50ZW50AGdldF9JbnRlbnQA"+
        "SW5oZXJpdGFibGVEb3VibGVCdWlsZGVyAEZlZWRSYXRlVW5pdABnZXRfVW5pdABnZXRfU3BpbmRsZVJwbUJ1aWxkZXIASW5oZXJpdGFibGVJbnRCdWlsZGVyAGdldF9U"+
        "b29sRGlyZWN0aW9uQnVpbGRlcgBnZXRfU3BpbmRsZU1vZGVCdWlsZGVyAGdldF9TcGluZGxlUnBtVG9nZ2xlAEFza0RvdWJsZVZhbHVlAGdldF9PcHRpbWl6ZUZlZWRS"+
        "YXRlV2hlbkdlbmVyYXRpbmcAZ2V0X0ZlZWRDdXRCdWlsZGVyAGdldF9GZWVkRW5nYWdlQnVpbGRlcgBnZXRfRmVlZEFwcHJvYWNoQnVpbGRlcgBnZXRfRmVlZFJldHJh"+
        "Y3RCdWlsZGVyAEVuZ1JldFR5cGVzAGdldF9FbmdSZXRUeXBlAGdldF9SYWRpdXNCdWlsZGVyAGdldF9BcmNBbmdsZQBnZXRfSGVpZ2h0QnVpbGRlcgBNaW5DbGVhcmFu"+
        "Y2VUeXBlcwBnZXRfTWluaW11bUNsZWFyYW5jZQBnZXRfTWluQ2xlYXJhbmNlQnVpbGRlcgBDbGVhcmFuY2VUeXBlcwBnZXRfQ2xlYXJhbmNlVHlwZQBnZXRfU2FmZURp"+
        "c3RhbmNlAFBsYW5lAGdldF9QbGFuZVhmb3JtAGdldF9Ob3JtYWwAQ3V0Y29tVHlwZXMAZ2V0X0N1dGNvbVR5cGUAUG9pbnQAR2V0UHJlZHJpbGxQb2ludHMAZ2V0X0Vu"+
        "Z2FnZUluaXRpYWxDbG9zZWRCdWlsZGVyAGdldF9FbmdhZ2VDbG9zZWRBcmVhQnVpbGRlcgBnZXRfRW5nYWdlSW5pdGlhbE9wZW5CdWlsZGVyAGdldF9FbmdhZ2VPcGVu"+
        "QXJlYUJ1aWxkZXIAZ2V0X1N0YXJ0QXRBcmNDZW50ZXIAZ2V0X1JhbXBBbmdsZQBnZXRfU3dpbmdBbmdsZQBnZXRfRGlhbWV0ZXJCdWlsZGVyAGdldF9IZWxpY2FsUmFt"+
        "cEFuZ2xlQnVpbGRlcgBnZXRfTWluUmFtcExlbmd0aEJ1aWxkZXIATWVhc3VyZUhlaWdodEZyb20AZ2V0X0hlaWdodEZyb20ATmNtU3Vib3BCdWlsZGVyAEdldFJlZ2lv"+
        "blN0YXJ0UG9pbnRzAGdldF9Db29yZGluYXRlcwBnZXRfQ3V0TGV2ZWxUeXBlAGdldF9Db21tb25EZXB0aABnZXRfTWluaW11bURlcHRoAGdldF9EaXN0YW5jZUZyb21U"+
        "b3AAZ2V0X0Rpc3RhbmNlRnJvbUZsb29yAGdldF9JbmNyZW1lbnRhbFNpZGVTdG9jawBPcGVyYXRpb25Db2xsZWN0aW9uAGdldF9DQU1PcGVyYXRpb25Db2xsZWN0aW9u"+
        "AENyZWF0ZVBsYW5hck1pbGxpbmdCdWlsZGVyAGdldF9Qb3N0VG9vbFBhdGhFeGl0AG9wX0luZXF1YWxpdHkAVG9vbEF4aXNGaXhlZABnZXRfVG9vbEF4aXNGaXgAZ2V0"+
        "X1Rvb2xBeGlzVHlwZQBUb29sQXhpc0Jhc2UARGlyZWN0aW9uAGdldF9WZWN0b3IATWlsbE9wZXJhdGlvbkJ1aWxkZXIATWlsbEN1dFBhcmFtZXRlcnMAZ2V0X0N1dFBh"+
        "cmFtZXRlcnMAU3RlcG92ZXJCdWlsZGVyAGdldF9CbmRTdGVwb3ZlcgBnZXRfTm9uQ3V0dGluZ0J1aWxkZXIAZ2V0X0FkZGl0aW9uYWxQYXNzZXMAZ2V0X1VzZVByZXZp"+
        "b3VzMmRJcHcAZ2V0X0N1dFdhbGxzT25seQBnZXRfWmRlcHRoT2Zmc2V0AEN1dFBhcmFtZXRlcnMAZ2V0X1BhcnRTdG9jawBnZXRfRmxvb3JTdG9jawBDdXREaXJlY3Rp"+
        "b24AZ2V0X0N1dERpcmVjdGlvbgBnZXRfVHlwZQBDdXRQYXJhbWV0ZXJzUGF0dGVybkRpcmVjdGlvblR5cGVzAGdldF9QYXR0ZXJuRGlyZWN0aW9uAFN0ZXBvdmVyVHlw"+
        "ZXMAZ2V0X1N0ZXBvdmVyVHlwZQBnZXRfUGVyY2VudFRvb2xGbGF0QnVpbGRlcgBnZXRfRGlzdGFuY2VCdWlsZGVyAGdldF9DdXRMZXZlbABDb3JuZXJDb250cm9sQnVp"+
        "bGRlcgBnZXRfQ29ybmVyQ29udHJvbABTbW9vdGhpbmdPcHRpb25zAGdldF9TbW9vdGhpbmdPcHRpb24AZ2V0X0ZpbGxldGluZ1JhZGl1cwBCb3VuZGFyeVBsYW5hck1p"+
        "bGwAZ2V0X0JsYW5rQm91bmRhcnkAQm91bmRhcnkAQm91bmRhcnlTZXRMaXN0AGdldF9Cb3VuZGFyeUxpc3QAQm91bmRhcnlTZXQARmluZEl0ZW0AVG9vbFNpZGVUeXBl"+
        "cwBnZXRfVG9vbFNpZGUAZ2V0X0N1c3RvbU9mZnNldABnZXRfQmxhbmtTdG9jawBnZXRfRmVlZHNCdWlsZGVyAGdldF9SZXRyYWN0QXJlYUJ1aWxkZXIAZ2V0X1JldHJh"+
        "Y3RGaW5hbEJ1aWxkZXIAZ2V0X0ZlZWREZXBhcnR1cmVCdWlsZGVyAGdldF9DbGVhcmFuY2VCdWlsZGVyAGdldF9UcmFuc2ZlckNsZWFyYW5jZUJ1aWxkZXIAU3VidHlw"+
        "ZXMAR2V0VHlwZUFuZFN1YnR5cGUAPD5jX19EaXNwbGF5Q2xhc3MyAHJpbmcAZGlzdGFuY2VzAHBlcmltZXRlcgBiZXN0AHN0YXRpb24APFdhbGxSYW1wPmJfXzAAQWNv"+
        "cwBNaWxsVXNlckRlZmluZWQATlhPYmplY3QAQXR0cmlidXRlVHlwZQBIYXNVc2VyQXR0cmlidXRlAEdldEludGVnZXJVc2VyQXR0cmlidXRlAFBsYW5hck1pbGxpbmcA"+
        "Z2V0X05hbWUAVUZVZG9wAGdldF9VZG9wAEFza09wZXIAVUZPcGVyAGdldF9PcGVyAEFza1BhdGgAb3BfRXF1YWxpdHkAVUZQYXRoAGdldF9QYXRoAEluaXRUb29sUGF0"+
        "aABTcGluZGxlT24Ac3BlZWQAbWF4cnBtAHJhbmdlAFNwaW5kbGVNb2RlAGRpcmVjdGlvbgBzcGVlZF9mbGFnAG1heHJwbV9mbGFnAHJhbmdlX2ZsYWcAQ3JlYXRlU3Bp"+
        "bmRsZU9uAExpbmVhck1vdGlvbgBwb3NpdGlvbgB0b29sX2F4aXMAZmVlZF92YWx1ZQBGZWVkVW5pdABmZWVkX3VuaXQATW90aW9uVHlwZQBDcmVhdGVMaW5lYXJNb3Rp"+
        "b24ASGVsaWNhbE1vdGlvbgBzdGFydABzdGFydF90b29sX2F4aXMAZW5kX3Rvb2xfYXhpcwBhcmNfYXhpcwBhcmNfY2VudGVyAGFyY19yYWRpdXMAdG9sZXJhbmNlAHRp"+
        "bWVzAFNoYXBlAENyZWF0ZUhlbGljYWxNb3Rpb24AQ2lyY3VsYXJNb3Rpb24AQ3JlYXRlQ2lyY3VsYXJNb3Rpb24ARW5kVG9vbFBhdGgAQXBwZW5kVWRlAFBhdGhFdmVu"+
        "dABHZXRMYXN0RXZlbnQAR2V0VWRlAHNldF9PcHRpb25UZXh0AHNldF9QYXJhbWV0ZXJBY3RpdmUAc2V0X0RvdWJsZVZhbHVlAFNldFVkZQBnZXRfTnVtYmVyT2ZUb29s"+
        "cGF0aEV2ZW50cwBDYW1QYXRoTW90aW9uU2hhcGVUeXBlAElzVG9vbHBhdGhFdmVudEFNb3Rpb24ARGVsZXRlT25lRXZlbnQAR2V0VG9vbHBhdGhFdmVudFR5cGUAR2V0"+
        "UGF0aABTYXZlUGF0aABQYXRoTGluZWFyTW90aW9uAE5ld1BhdGhMaW5lYXJNb3Rpb24AUGF0aENpcmN1bGFyTW90aW9uAE5ld1BhdGhDaXJjdWxhck1vdGlvbgBQYXRo"+
        "SGVsaXhNb3Rpb24ATmV3UGF0aEhlbGl4TW90aW9uAHNldF9FbmRQb2ludABzZXRfVG9vbEF4aXMAc2V0X01vdGlvblR5cGUAc2V0X0lzQ3VzdG9tRmVlZHJhdGUAQ2Ft"+
        "UGF0aEZlZWRVbml0VHlwZQBTZXRGZWVkcmF0ZQBBcHBlbmRMaW5lYXJNb3Rpb24Ac2V0X0FyY0NlbnRlcgBzZXRfQXJjUmFkaXVzAHNldF9BcmNBeGlzAENhbVBhdGhE"+
        "aXIAc2V0X0RpcmVjdGlvbgBzZXRfTnVtYmVyT2ZSZXZvbHV0aW9ucwBBcHBlbmRIZWxpeE1vdGlvbgBBcHBlbmRDaXJjdWxhck1vdGlvbgBBc2syZFZhbHVlAEdldEZp"+
        "cnN0RXZlbnQAR2V0TmV4dABUcmFuc2llbnRPYmplY3QASXNUb29scGF0aEV2ZW50VWRlAGdldF9Eb3VibGVWYWx1ZQBHZXRMaW5lYXJNb3Rpb24AR2V0Q2lyY3VsYXJN"+
        "b3Rpb24AR2V0SGVsaXhNb3Rpb24AZ2V0X0VuZFBvaW50AEdldEZlZWRyYXRlAGdldF9OdW1iZXJPZlJldm9sdXRpb25zAGdldF9BcmNDZW50ZXIAZ2V0X0FyY0F4aXMA"+
        "Z2V0X0RpcmVjdGlvbgBnZXRfQXJjUmFkaXVzAEFwcGVuZExpbmUAU2V0SW50VmFsdWUAU2V0RG91YmxlVmFsdWUAU2V0MmRWYWx1ZQBTZXNzaW9uAEdldFNlc3Npb24A"+
        "UGFydENvbGxlY3Rpb24AZ2V0X1BhcnRzAGdldF9Xb3JrAFVuZG9NYXJrSWQATWFya1Zpc2liaWxpdHkAU2V0VW5kb01hcmsASXNUb29sUGF0aExvY2tlZABVc2VyRGVm"+
        "aW5lZE9wcgBTZXRTdGF0dXNUb1JlZ2VuZXJhdGUAQXNrUGF0aEV4aXN0cwBEZWxldGVUb29sUGF0aABEZWxldGVVbmRvTWFyawBHZW5lcmF0ZVRvb2xQYXRoAEdldFN0"+
        "YXR1cwBVbmRvVG9NYXJrAEFnZ3JlZ2F0ZUV4Y2VwdGlvbgBHZXRSZWFsVXNlckF0dHJpYnV0ZQA8U2F2ZT5iX18wADxTYXZlPmJfXzEAVXBkYXRlAE9wdGlvbgBTZXRV"+
        "c2VyQXR0cmlidXRlAEFjdGlvbmAyAERsbEltcG9ydEF0dHJpYnV0ZQB1c2VyMzIuZGxsAGdkaTMyLmRsbABrZXJuZWwzMi5kbGwARW52aXJvbm1lbnQAZ2V0X05ld0xp"+
        "bmUAUmVtb3ZlAFN5c3RlbS5HbG9iYWxpemF0aW9uAEN1bHR1cmVJbmZvAGdldF9JbnZhcmlhbnRDdWx0dXJlAElGb3JtYXRQcm92aWRlcgBDb250YWluc0tleQBvcF9F"+
        "eHBsaWNpdABnZXRfQ2FwYWNpdHkAVHlwZQBSdW50aW1lVHlwZUhhbmRsZQBHZXRUeXBlRnJvbUhhbmRsZQBNYXJzaGFsAFNpemVPZgBTaG93V2luZG93AE51bWJlclN0"+
        "eWxlcwBUcnlQYXJzZQA8PmNfX0Rpc3BsYXlDbGFzczUAYXIAc2MAPERyYXc+Yl9fMwA8PmNfX0Rpc3BsYXlDbGFzczgAQ1MkPD44X19sb2NhbHM2ADxEcmF3PmJfXzQA"+
        "VG9JbnQ2NABQdHJUb1N0cnVjdHVyZQBBbGxvY0hHbG9iYWwAV3JpdGVJbnQzMgBXcml0ZUludDE2AEdldExhc3RXaW4zMkVycm9yAEdDAEtlZXBBbGl2ZQBGcmVlSEds"+
        "b2JhbABVRlVpAGdldF9VaQBHZXREZWZhdWx0UGFyZW50AENBTVNlc3Npb24AZ2V0X0NBTVNlc3Npb24AUGF0aERpc3BsYXkAZ2V0X1BhdGhEaXNwbGF5AFNob3dUb29s"+
        "UGF0aAAuY2N0b3IAZ2V0X0lzQmF0Y2gATGlzdGluZ1dpbmRvdwBnZXRfTGlzdGluZ1dpbmRvdwBXcml0ZUxpbmUATlhFeGNlcHRpb24AZ2V0X0Vycm9yQ29kZQBMb2Nr"+
        "VWdBY2Nlc3MAVW5sb2NrVWdBY2Nlc3MAPD5jX19EaXNwbGF5Q2xhc3MzAENTJDw+OF9fbG9jYWxzMgBQb2ludEJhc2VNZXRob2QAaG93AHRhZwBhbnN3ZXIAPFBpY2s+"+
        "Yl9fMABQb2ludENvbnN0cnVjdABCYXNlUGFydABVbml0cwBnZXRfUGFydFVuaXRzAElzQ2FtU2Vzc2lvbkluaXRpYWxpemVkAEdldENhbUV4aXRPYmplY3QAU2V0U3Rh"+
        "dHVzAEFza1Vkb3AAUHVycG9zZQBBc2tQdXJwb3NlAEVuY29kaW5nAGdldF9VVEY4AENvbnZlcnQARnJvbUJhc2U2NFN0cmluZwBHZXRTdHJpbmcAACEdBEMEOwQ1BDIE"+
        "PgQ5BCAAPgRCBEAENQQ3BD4EOgQuAAELMAAuACMAIwAjAAAHIAAvACAAADsfBEAEPgQyBDUEQARMBEIENQQgAEcEOARBBDsEPgQyBEsENQQgAD8EMARABDAEPAQ1BEIE"+
        "QARLBC4AAWMoBDAEMwQgAFgAWQAgADQEPgQ7BDYENQQ9BCAAMQRLBEIETAQgADEEPgQ7BEwESAQ1BCAAPQRDBDsETwQgADgEIAA0BD4EIAA4ADAAJQAgADQEOAQwBDwE"+
        "NQRCBEAEMAQuAAF/HwRABD4EMgQ1BEAETARCBDUEIAAzBDsEQwQxBDgEPQRDBCwAIAA/BEAEOAQ/BEMEQQQ6BDgEIAA4BCAASAQwBDMEIABaAC4AIAAUBD4EPwRDBEEE"+
        "OgQwBDUEQgRBBE8EIAA0BD4EIAAxADAAMAAwACAAQQQ7BD4EUQQyBC4AAXUXBDAENAQwBDkEQgQ1BCAAPwQ+BDsEPgQ2BDgEQgQ1BDsETAQ9BEsENQQgAD8EPgQ0BDAE"+
        "RwQ4BCwAIAA+BDEEPgRABD4EQgRLBCAAOAQgAD0ENQQ+BEIEQAQ4BEYEMARCBDUEOwRMBD0ESwQ5BCAAUgAuAAEhSABlAGwAaQBjAGEAbAAgAEQAaQBhAG0AZQB0AGUA"+
        "cgAAJ00AaQBuAGkAbQB1AG0AIABSAGEAbQBwACAATABlAG4AZwB0AGgAAICXIAAUICAANAQ4BDAEPAQ1BEIEQAQgADIEOAQ9BEIEMAQgAEYENQQ9BEIEQAQwBCAARARA"+
        "BDUENwRLBCAANAQ+BDsENgQ1BD0EIAAxBEsEQgRMBCAAMQQ+BDsETARIBDUEIAAwACAAOAQgADwENQQ9BEwESAQ1BCAANAQ4BDAEPAQ1BEIEQAQwBCAARARABDUENwRL"+
        "BC4AAWFNAGkAbgBpAG0AdQBtACAAUgBhAG0AcAAgAEwAZQBuAGcAdABoACAAPQQ1BCAAPAQ+BDYENQRCBCAAMQRLBEIETAQgAD4EQgRABDgERgQwBEIENQQ7BEwEPQQ+"+
        "BDkELgABRSMEOgQwBDYEOARCBDUEIAA0BDsEOAQ9BEMEIAA9BDAEOgQ7BD4EPQQ9BD4EMwQ+BCAAMgRABDUENwQwBD0EOARPBC4AAYDjFAQ7BE8EIAAyBEUEPgQ0BDAE"+
        "IAA/BD4EIAA0BEMEMwQ1BCAAPQRDBDYEPQRLBCAATwB1AHQAdwBhAHIAZAAsACAAMwQ+BEIEPgQyBD4ENQQgADoEQARDBDMEOwQ+BDUEIAA+BEIEMgQ1BEAEQQRCBDgE"+
        "NQQgAEgEOARABDUEIABEBEAENQQ3BEsELAAgAD8EPgQ7BD4ENgQ4BEIENQQ7BEwEPQRLBDkEIABABDAENAQ4BEMEQQQgADgEIABDBDMEPgQ7BCAAPgRCBCAAMQCwACAA"+
        "NAQ+BCAAMQA4ADAAsAAuAAFLFwQwBDQEMAQ5BEIENQQgAEMEMwQ+BDsEIAAyBEAENQQ3BDAEPQQ4BE8EIAA+BEIEIAAwACwAMQCwACAANAQ+BCAANAA1ALAALgABIx8E"+
        "QwRBBEIEMARPBCAAMwQ1BD4EPAQ1BEIEQAQ4BE8ELgABRRoEPgQ9BEIEQwRABCAAPQQ1BCAANwQwBDwEOgQ9BEMEQgQgADgEOwQ4BCAAQQQ7BDgESAQ6BD4EPAQgADwE"+
        "MAQ7BC4AASsdBDUEOgQ+BEAEQAQ1BDoEQgQ9BDAETwQgADQEQwQzBDAEIABYAFkALgABLxQEQwQzBDAEIABYAFkAIAA/BEAENQQyBEsESAQwBDUEQgQgADEAOAAwALAA"+
        "LgABgIMhBDUEQgQ6BDAEIAA+BDEEQAQwBDEEPgRCBDoEOAQgAEEEOwQ4BEgEOgQ+BDwEIAAyBDUEOwQ4BDoEMAQuACAAHwRABD4EMgQ1BEAETARCBDUEIABIBDAEMwQg"+
        "AFgAWQAgADgEIABABDAENwQ8BDUEQARLBCAAMwRABDAEPQQ4BC4AAYCNIwQ3BDoEOAQ5BCAAPwQ1BEAENQRFBD4ENAQgADIEPQQ1BCAANAQ+BEEEQgRDBD8EPQQ+BDkE"+
        "IAA+BDEEOwQwBEEEQgQ4BC4AIAASBEsEMQQ1BEAEOARCBDUEIABEBEAENQQ3BEMEIAA8BDUEPQRMBEgENQQzBD4EIAA0BDgEMAQ8BDUEQgRABDAELgABgOkeBEEEQgRA"+
        "BD4EMgQ+BDoEIAA4BDsEOAQgAEMENwQ6BDAETwQgAD8ENQRABDUEPARLBEcEOgQwBCAAQAQwBDcENAQ1BDsETwQ1BEIEIAA6BDAEQAQ8BDAEPQQgAD0EMAQgAD0ENQQ0"+
        "BD4EQQRCBEMEPwQ9BEsENQQgADQEOwRPBCAAPgQ0BD0EPgQ5BCAAQgQ+BEcEOgQ4BCAAMgRABDUENwQwBD0EOARPBCAANwQ+BD0ESwQuACAAIwQ8BDUEPQRMBEgEOARC"+
        "BDUEIAA0BDgEMAQ8BDUEQgRABCAARARABDUENwRLBC4AAUcdBDUEQgQgADQEPgQ/BEMEQQRCBDgEPAQ+BDMEPgQgAD8EQwRCBDgEIAA8BDUENgQ0BEMEIAAyBDgEQgQ6"+
        "BDAEPAQ4BC4AATUgBDAENwRABEsEMgQgAEAEMARBBEcEUQRCBD0EPgQzBD4EIAA6BD4EPQRCBEMEQAQwBC4AAUUdBDUEPgQ0BD0EPgQ3BD0EMARHBD0EPgQ1BCAAPwQ1"+
        "BEAENQRBBDUERwQ1BD0EOAQ1BCAAOgQ+BD0EQgRDBEAEMAQuAAGAyxIESwQxBEAEMAQ9BD0ESwQ5BCAAQgQ4BD8EIAA9BDUEIABBBD4EMgQ/BDAENAQwBDUEQgQgAEEE"+
        "IAA6BD4EPQRCBEMEQAQ+BDwELgAgABIESwQxBDUEQAQ4BEIENQQgAKsAUwBwAGkAcgBhAGwAIABQAG8AYwBrAGUAdAAgALcAIAAQBDIEQgQ+BLsAIAA4BDsEOAQgAKsA"+
        "HwQ+BCAAOgQ+BD0EQgRDBEAEQwQgAEEEIAA+BEEEQgRABD4EMgQ6BDAEPAQ4BLsALgABUyQEQAQ1BDcEMAQgAEEEIAA/BEAEOAQ/BEMEQQQ6BD4EPAQgAD0ENQQgAD8E"+
        "PgQ8BDUESQQwBDUEQgRBBE8EIAAyBCAAOgQwBEAEPAQwBD0ELgABgJUiBD4ERwQ6BDAEIAAyBEAENQQ3BDAEPQQ4BE8EIAA/BD4EPwQwBDsEMAQgAD0EMAQgAD4EQQRC"+
        "BEAEPgQyBD4EOgQsACAANwQwBCAAMwRABDAEPQQ4BEYEQwQgADgEOwQ4BCAAQQQ7BDgESAQ6BD4EPAQgADEEOwQ4BDcEOgQ+BCAAOgQgAEEEQgQ1BD0EOgQ1BC4AAYCl"+
        "EgQ4BD0EQgQ+BDIEMARPBCAAOwQ4BD0EOARPBCAANwQwBDQENQQyBDAENQRCBCAAMwRABDAEPQQ4BEYEQwQuACAAIwQ8BDUEPQRMBEgEOARCBDUEIABABDAENAQ4BEME"+
        "QQQgADIEOAQ9BEIEMAQgADgEOwQ4BCAAMgRLBDEENQRABDgEQgQ1BCAANARABEMEMwRDBE4EIABCBD4ERwQ6BEMELgABgKsdBDAEOgQ7BD4EPQQ9BD4ENQQgADIEQAQ1"+
        "BDcEMAQ9BDgENQQgAD8ENQRABDUEQQQ1BDoEMAQ1BEIEIABBBEIENQQ9BDoEQwQgADgEOwQ4BCAAPgRBBEIEQAQ+BDIEPgQ6BC4AIAAYBDcEPAQ1BD0EOARCBDUEIAA0"+
        "BDsEOAQ9BEMELAAgAEMEMwQ+BDsEIABYAFkAIAA4BDsEOAQgAEIEPgRHBDoEQwQuAAFBHQQ1BCAAQwQ0BDAEOwQ+BEEETAQgAD8EPgRBBEIEQAQ+BDgEQgRMBCAAQgRA"+
        "BDAENQQ6BEIEPgRABDgETgQuAAFfEQQ+BDsENQQ1BCAAMwAwADAAIAAwADAAMAAgADQEMgQ4BDYENQQ9BDgEOQQuACAAIwQyBDUEOwQ4BEcETARCBDUEIABIBDAEMwQg"+
        "AFgAWQAgADgEOwQ4BCAAWgAuAAE/HQQ1BEIEIAA9BDAEQARDBDYEPQQ+BDMEPgQgADIEOARCBDoEMAQgADQEOwRPBCAASQBuAHcAYQByAGQALgABfx0ENQQgAEMENAQw"+
        "BDsEPgRBBEwEIAA3BDAEPAQ6BD0EQwRCBEwEIAA9BDAEQARDBDYEPQRLBDkEIAA/BEAEPgRFBD4ENAQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA6BD4EPQRCBEMEQAQg"+
        "ADgEIABIBDAEMwQgAFgAWQAuAAFtFAQ7BE8EIABJAG4AdwBhAHIAZAAgADIESwQxBDUEQAQ4BEIENQQgAFIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUALAAgAFAAbAB1"+
        "AG4AZwBlACAAOAQ7BDgEIABIAGUAbABpAGMAYQBsAC4AAYDZEgQ4BD0EQgQgAD0ENQQgAD8EPgQ8BDUESQQwBDUEQgRBBE8EIABDBCAAMgQ9BDUESAQ9BDUEMwQ+BCAA"+
        "PwRABD4ERQQ+BDQEMAQuACAAIwQ8BDUEPQRMBEgEOARCBDUEIABIAGUAbABpAGMAYQBsACAARABpAGEAbQBlAHQAZQByACwAIABBBDwENQQ9BDgEQgQ1BCAAQgQ+BEcE"+
        "OgRDBCAAOAQ7BDgEIAAyBEsEMQQ1BEAEOARCBDUEIABSAGEAbQBwACAAbwBuACAAUwBoAGEAcABlAC4AAUkfBEAEPgQyBDUEQARMBEIENQQgADQEQwQzBEMEIAA9BDAE"+
        "IAAzBEAEMAQ9BDgERgQ1BCAAPgRCBDIENQRABEEEQgQ4BE8ELgABcxIEPQRDBEIEQAQ4BCAAOgQwBEAEPAQwBD0EMAQgAD0ENQQgAD4EQQRCBDAEOwQ+BEEETAQgAD8E"+
        "QAQ+BEUEPgQ0BD4EMgQgADIEPQQ1BCAAQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAGAiyEEIABDBEcEUQRCBD4EPAQgAE0AaQBuAGkAbQB1AG0AIABD"+
        "AGwAZQBhAHIAYQBuAGMAZQAgADIEIAA+BEIEMgQ1BEAEQQRCBDgEOAQgAD0ENQRCBCAAPAQ1BEEEQgQwBCAANAQ7BE8EIAA+BD8EQwRBBDoEMAQ9BDgETwQgAEQEQAQ1"+
        "BDcESwQuAAF9UgBlAGcAaQBvAG4AIABTAHQAYQByAHQAIABQAG8AaQBuAHQAcwAgADgEIABTAHQAYQByAHQAIABhAHQAIABBAHIAYwAgAEMAZQBuAHQAZQByACAANwQw"+
        "BDQEMAROBEIEIABABDAENwQ9BEsENQQgAEIEPgRHBDoEOAQuAAGA3x4EPwRDBEEEOgQwBD0EOAQ1BCAARARABDUENwRLBCAAMgRLBEUEPgQ0BDgEQgQgADcEMAQgAD8E"+
        "QAQ1BDQENQQ7BEsEIAA+BEIEMgQ1BEAEQQRCBDgETwQuACAAHwRABD4EMgQ1BEAETARCBDUEIABSAGUAZwBpAG8AbgAgAFMAdABhAHIAdAAgAFAAbwBpAG4AdABzACwA"+
        "IABTAHQAYQByAHQAIABhAHQAIABBAHIAYwAgAEMAZQBuAHQAZQByACAAOAQgAEIAbABhAG4AawAgAFMAdABvAGMAawAuAAGAyRIEIAA+BEIEMgQ1BEAEQQRCBDgEOAQg"+
        "AD0ENQQgAEUEMgQwBEIEMAQ1BEIEIAA8BDUEQQRCBDAEIAA0BDsETwQgAE0AaQBuAGkAbQB1AG0AIABDAGwAZQBhAHIAYQBuAGMAZQAuACAAHwRABD4EMgQ1BEAETARC"+
        "BDUEIAA3BDAENwQ+BEAEIAAyBCAATwBwAGUAbgAgAEEAcgBlAGEAIAA4BCAANAQ4BDAEPAQ1BEIEQAQgAD4EQgQyBDUEQARBBEIEOARPBC4AAYDTHQQwBEcEMAQ7BD4E"+
        "IAA0BEMEMwQ4BCAAPQQ1BCAAPwQ+BDwENQRJBDAENQRCBEEETwQgAEMEIAA+BEIEMgQ1BEAEQQRCBDgETwQgADgEOwQ4BCAAPwQ1BEAENQRBBDUEOgQwBDUEQgQgADME"+
        "QAQwBD0EOARGBEMELgAgACMEPAQ1BD0ETARIBDgEQgQ1BCAAUgBhAGQAaQB1AHMAIAA4BDsEOAQgAEEAcgBjACAAQQBuAGcAbABlACAAMgQgAE8AcABlAG4AIABBAHIA"+
        "ZQBhAC4AAWcdBDUEIABDBDQEMAQ7BD4EQQRMBCAAQQQ+BD8EQARPBEcETAQgADQEQwQzBEMEIABBBD4EIABBBD8EOARABDAEOwRMBE4EIAA/BD4EIAA6BDAEQQQwBEIE"+
        "NQQ7BEwEPQQ+BDkELgABgK0SBDgEPQRCBCAANwQwBDQENQQyBDAENQRCBCAAQQRCBDUEPQQ6BEMEIAA4BDsEOAQgAD4EQQRCBEAEPgQyBD4EOgQuACAAIwQ8BDUEPQRM"+
        "BEgEOARCBDUEIAA0BDgEMAQ8BDUEQgRABCAAOAQ7BDgEIAA4BDcEPAQ1BD0EOARCBDUEIABSAGUAZwBpAG8AbgAgAFMAdABhAHIAdAAgAFAAbwBpAG4AdABzAC4AAYC9"+
        "HQQ1BCAAQwQ0BDAEOwQ+BEEETAQgAD8EQAQ+BDIENQRBBEIEOAQgADoEMARBBDAEQgQ1BDsETAQ9BEMETgQgADQEQwQzBEMEIAA6BCAAPQQwBEcEMAQ7BEMEIABBBD8E"+
        "OARABDAEOwQ4BC4AIAAYBDcEPAQ1BD0EOARCBDUEIABCBD4ERwQ6BEMEIAAyBEUEPgQ0BDAEIAA4BDsEOAQgADQEOAQwBDwENQRCBEAEIAAyBDgEPQRCBDAELgABPx0E"+
        "NQQ0BD4EQQRCBDAEQgQ+BEcEPQRLBDkEIAA3BDAENwQ+BEAEIABYAFkAIAAyBCAAQgQ+BEcEOgQ1BCAAAUEuACAAHwRABD4EMgQ1BEAETARCBDUEIABSACwAIAA/BEAE"+
        "OAQ/BEMEQQQ6BCAAOAQgADoEPgQ9BEIEQwRABC4AAYCTHgRCBDIENQRABEEEQgQ4BDUEIAA9BDUEIAA+BEEEQgQwBDIEOwRPBDUEQgQgADwENQRBBEIEMAQgADQEOwRP"+
        "BCAAQQQ/BDgEQAQwBDsEOAQgAEEEIABNBEIEOAQ8BCAAOAQ9BEEEQgRABEMEPAQ1BD0EQgQ+BDwEIAA4BCAAPwRABDgEPwRDBEEEOgQ+BDwELgABQSEEOwQ4BEgEOgQ+"+
        "BDwEIAA8BD0EPgQzBD4EIABIBDAEMwQ+BDIEIAA0BDsETwQgAEEEPwQ4BEAEMAQ7BDgELgABKyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAAyBDgEQgQ6BD4EMgQu"+
        "AAFrJAQ4BDoEQQQ4BEAEPgQyBDAEPQQ9BEsEOQQgAFIAIABBBDsEOARIBDoEPgQ8BCAAPAQwBDsEIAA0BDsETwQgADQEMAQ9BD0EPgQzBD4EIABDBDMEOwQwBCAAOgQw"+
        "BEAEPAQwBD0EMAQuAAETHQQwBCAAMgQ4BEIEOgQ1BCAAAVMgAEQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDkEIABSACAAPQQ1BCAAPwQ+BDwENQRJBDAENQRCBEEETwQu"+
        "ACAAHAQwBDoEQQQ4BDwEQwQ8BCAAAT0gADwEPAQuACAAGARBBD8EPgQ7BEwENwRDBDkEQgQ1BCAAMAQ0BDAEPwRCBDgEMgQ9BEsEOQQgAFIALgABgIcjBDMEPgQ7BCAA"+
        "OgQ+BD0EQgRDBEAEMAQgAD0ENQQgADIEPAQ1BEkEMAQ1BEIEIABEBDgEOgRBBDgEQAQ+BDIEMAQ9BD0ESwQ5BCAAUgAuACAAEgRLBDEENQRABDgEQgQ1BCAAMAQ0BDAE"+
        "PwRCBDgEMgQ9BEsEOQQgAEAENQQ2BDgEPAQuAAFXJAQ4BDoEQQQ4BEAEPgQyBDAEPQQ9BEsEOQQgAFIAIAA9BDAEQARDBEgEMAQ1BEIEIAA3BDAENwQ+BEAEIAA0BD4E"+
        "IAA+BEEEQgRABD4EMgQ6BDAELgABVx0ENQQgAD4EQQRCBDAEOwQ+BEEETAQgADwENQRBBEIEMAQgADQEOwRPBCAAPwRABD4ERQQ+BDQEMAQgAEYENQQ9BEIEQAQwBCAA"+
        "RARABDUENwRLBC4AAVMhBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAOgQ+BD0EQgRDBEAEPgQyBC4AIAAjBDIENQQ7BDgERwRMBEIENQQgAEgEMAQzBCAAWABZAC4A"+
        "AYCDIQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgADIEOARCBDoEPgQyBC4AIAAjBDIENQQ7BDgERwRMBEIENQQgAEgEMAQzBCAAOAQ7BDgEIAAyBEsEMQQ1BEAEOARC"+
        "BDUEIAA8BDUEPQRMBEgEQwROBCAAPgQxBDsEMARBBEIETAQuAAE9HQQ1BCAAPQQwBDkENAQ1BD0EPgQgADQEPgRBBEIEQwQ/BD0ESwRFBCAAOgQ+BD0EQgRDBEAEPgQy"+
        "BC4AAUkdBDUEIAA9BDAEOQQ0BDUEPQQgADIEPQQ1BEgEPQQ4BDkEIAA6BD4EPQRCBEMEQAQgADQEOwRPBCAASQBuAHcAYQByAGQALgABaR4EMQQ9BDAEQARDBDYENQQ9"+
        "BD4EIABBBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAPgRBBEIEMARCBDoEPgQyBC4AIAAjBDwENQQ9BEwESAQ4BEIENQQgAEgEMAQzBCAAWABZAC4AAUESBEsEMQQ1"+
        "BEAEOARCBDUEIAAzBEAEQwQ/BD8EQwQgADMENQQ+BDwENQRCBEAEOAQ4BCAAQQQgAE0AQwBTAC4AAS8jBEEEQgQwBD0EPgQyBEMEIABCBEAENQQxBEMENQRCBEEETwQg"+
        "AE0AQwBTAC4AASsdBDUEOgQ+BEAEQAQ1BDoEQgQ9BEsENQQgAD4EQQQ4BCAATQBDAFMALgABMVAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACwAIAA6BD4EPQRC"+
        "BEMEQAQgAAEFLgAgAAA7HQQ1BDgENwQyBDUEQQRCBD0ESwQ5BCAAQgQ4BD8EIAA/BDsEPgRBBDoEPgRBBEIEOAQgAE4AWAAgAAEDLgAAgJMdBDUEOgQ+BEAEQAQ1BDoE"+
        "QgQ9BDAETwQgAD8EOwQ+BEEEOgQ+BEEEQgRMBC4AIAAjBDoEMAQ2BDgEQgQ1BCAAPwQ7BD4EQQQ6BD4EQQRCBEwELAAgAD8EMARABDAEOwQ7BDUEOwRMBD0EQwROBCAA"+
        "WABZACAAMgRLBDEEQAQwBD0EPQQ+BDkEIABNAEMAUwAuAAGA1x8EOwQ+BEEEOgQ+BEEEQgRMBCAAPQQwBDoEOwQ+BD0ENQQ9BDAEIAA+BEIEPQQ+BEEEOARCBDUEOwRM"+
        "BD0EPgQgAFgAWQAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAUwBwAGUAYwBpAGYAeQAgAFAAYQByAHQAIABCAG8AdQBu"+
        "AGQAYQByAGkAZQBzACAAOAQgAE0AQwBTAC4AIAAdBD4EQAQ8BDAEOwRMBCAAMgQgAE0AQwBTACAAKAABBUcANwAABSwAIAAABSkALgAARxcEMAQ0BDAEOQRCBDUEIABG"+
        "AGwAbwBvAHIAIAAyBCAAPgQ6BD0ENQQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQALgABcx8EOwQ+BEEEOgQ+BEEEQgRMBCAARgBsAG8AbwByACAANAQ+BDsENgQ9"+
        "BDAEIAAxBEsEQgRMBCAAPwQwBEAEMAQ7BDsENQQ7BEwEPQQwBCAAWABZACAAMgRLBDEEQAQwBD0EPQQ+BDkEIABNAEMAUwAuAAEvHwRABD4EMgQ1BEAETARCBDUEIAAy"+
        "BEsEQQQ+BEIEQwQgAEYAbABvAG8AcgAuAAGCdRIEIABTAHAAZQBjAGkAZgB5ACAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAAyBEsEMQQ1BEAEOARCBDUE"+
        "IAAyBDUEQARFBD0EOAQ1BCAAOgRABD4EPAQ6BDgEIAA6BDAEQAQ8BDAEPQQwBCAAOAQgAD4EQQRCBEAEPgQyBDoEPgQyBCAAOAQ7BDgEIAAzBEAEMAQ9BEwEIAA0BD0E"+
        "MAQgAEEEIAA/BDsEPgRBBDoEPgRBBEIETAROBCAAMwRABDAEPQQ4BEYEIAA9BDAEIAAyBEsEQQQ+BEIENQQgADIENQRABEUEMAQuACAAFAQ7BE8EIAAyBD0ENQRIBD0E"+
        "NQQ5BCAAOgRABD4EPAQ6BDgEIAA8BD4ENgQ9BD4EIAA+BEEEQgQwBDIEOARCBEwEIABUAG8AbwBsACAAUwBpAGQAZQAgAD0AIABJAG4AcwBpAGQAZQAuACAAEgQ9BEME"+
        "QgRABDUEPQQ9BDgENQQgADoEPgQ9BEIEQwRABEsEIAA4BEEEOgQ7BE4ERwQwBE4EQgRBBE8ELgAgABQEOwRPBCAAMgRFBD4ENAQwBCAARwQ1BEAENQQ3BCAAMwQ+BEIE"+
        "PgQyBD4ENQQgAD4EQgQyBDUEQARBBEIEOAQ1BCAAQwQ6BDAENgQ4BEIENQQgADUEMwQ+BCAAPgRCBDQENQQ7BEwEPQQ+BCAAMgQgAEIAbABhAG4AawAgAEIAbwB1AG4A"+
        "ZABhAHIAaQBlAHMALgAgABQEPQQ+BCAAQwQ6BDAENgQ4BEIENQQgAEcENQRABDUENwQgAFMAcABlAGMAaQBmAHkAIABGAGwAbwBvAHIALgABKRIESwRABD4ENgQ0BDUE"+
        "PQQ9BDAETwQgADMEQAQwBD0EOARGBDAELgABgLMdBEMENgQ1BD0EIAA+BDQEOAQ9BCAAPQQwBEAEQwQ2BD0ESwQ5BCAAOgQ+BD0EQgRDBEAELgAgAB4EQQRCBEAEPgQy"+
        "BDoEOAQgADQEPgQ7BDYEPQRLBCAAOwQ1BDYEMARCBEwEIAAyBD0EQwRCBEAEOAQgADgEIAA9BDUEIABBBD4ENAQ1BEAENgQwBEIETAQgADQEQARDBDMEOARFBCAAOgQ+"+
        "BD0EQgRDBEAEPgQyBC4AAVshBDsEOARIBDoEPgQ8BCAAQQQ7BD4ENgQ9BEsENQQgADMEQAQwBD0EOARGBEsELgAgACMEPwRABD4EQQRCBDgEQgQ1BCAAMwQ1BD4EPAQ1"+
        "BEIEQAQ4BE4ELgABQR0EMAQ7BD4ENgQ1BD0EOAQ1BCAAQARRBDEENQRABCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABRRMEQAQwBD0EOARGBEsEIAA6"+
        "BDAEQQQwBE4EQgRBBE8EIAA4BDsEOAQgAD8ENQRABDUEQQQ1BDoEMAROBEIEQQRPBC4AAYClQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuACAAEgRLBDEE"+
        "NQRABDgEQgQ1BCAAQgQ+BDsETAQ6BD4EIAA+BDQEOAQ9BCAANwQwBDoEQARLBEIESwQ5BCAAOgRABEMEMwQ7BEsEOQQgADoEPgQ9BEIEQwRABCAAMwQ+BEIEPgQyBD4E"+
        "MwQ+BCAAPgRCBDIENQRABEEEQgQ4BE8ELgABSR0EQwQ2BD0EMAQgAD4EOgRABEMENgQ9BD4EQQRCBEwEIAAzBD4EQgQ+BDIEPgQzBD4EIAA+BEIEMgQ1BEAEQQRCBDgE"+
        "TwQuAAE7EgRFBD4ENAQgAEcENQRABDUENwQgAEIAbABhAG4AawAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgAgAAEfUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMA"+
        "ACFCAGwAYQBuAGsAIABCAG8AdQBuAGQAYQByAGkAZQBzAACAhRQEOwRPBCAAMwQ+BEIEPgQyBD4EMwQ+BCAAPgRCBDIENQRABEEEQgQ4BE8EIABDBDoEMAQ2BDgEQgQ1"+
        "BCAAQQRCBD4EQAQ+BD0EQwQgAE8AdQB0AHMAaQBkAGUAIAAoADwEMARCBDUEQAQ4BDAEOwQgAEEEPQQwBEAEQwQ2BDgEKQAuAAFDHgRCBDoEQARLBEIEMARPBCAAMwRA"+
        "BDAEPQQ4BEYEMAQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AAYDhFAQ7BE8EIABNAEkATABMAF8AVQBTAEUAUgAgAFYAMQAuADAAMwAgADgEQQQ/BD4E"+
        "OwRMBDcEQwQ5BEIENQQgADAEMgRCBD4EPAQwBEIEOARHBDUEQQQ6BEMETgQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCAAMwRABDAEPQQ4BEYELgAgABIEIABTAFAASQBSAEEA"+
        "TABfAFAATwBDAEsARQBUACAAPAQ+BDYEPQQ+BCAANwQwBDQEMARCBEwEIAA/BDsEPgRBBDoEPgRBBEIETAQgADIEQARDBEcEPQRDBE4ELgABPR8EQwRBBEIEMARPBCAA"+
        "QQRCBEAEPgQ6BDAEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAFdHQQ1BCAAPQQwBDkENAQ1BD0EMAQgADgEQQRFBD4ENAQ9BDAETwQgADMENQQ+BDwE"+
        "NQRCBEAEOARPBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABfRgEQQQ/BD4EOwRMBDcEQwQ5BEIENQQgAEYENQQ/BD4ERwQ6BDgEIAA/BD4EOwQ9BEsE"+
        "RQQgAEAEUQQxBDUEQAQgADgEOwQ4BCAAOgRABDgEMgRLBEUEIAAyBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABgKkUBDsETwQgADIERQQ+BDQEMAQg"+
        "AD8EPgQgADQEQwQzBDUEIAAyBEsEMQQ1BEAEOARCBDUEIAA+BDoEQARDBDYEPQQ+BEEEQgRMBCAAOAQ7BDgEIABGBDUEPwQ+BEcEOgRDBCAAOgRABEMEMwQ+BDIESwRF"+
        "BCAAQARRBDEENQRABCAAMwQ+BEIEPgQyBD4EMwQ+BCAAPgRCBDIENQRABEEEQgQ4BE8ELgABWx8EQAQ+BDIENQRABEwEQgQ1BCAAOgQ+BD4EQAQ0BDgEPQQwBEIESwQg"+
        "AFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACwAIAA6BD4EPQRCBEMEQAQgAAF1LgAgABIESwQxBDUEQAQ4BEIENQQgAD8EOwQ+BEEEOgRDBE4EIABGBDUEPwQ+"+
        "BEcEOgRDBCwAIAA/BDAEQAQwBDsEOwQ1BDsETAQ9BEMETgQgAFgAWQAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgABgKUtBDsENQQ8BDUEPQRCBEsEIABQAGEA"+
        "cgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgAD0EMARFBD4ENARPBEIEQQRPBCAAPQQwBCAAQAQwBDcEPQRLBEUEIAAyBEsEQQQ+BEIEMARFBC4AIAAfBEAEPgQyBDUE"+
        "QARMBEIENQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCAAOgQ+BD0EQgRDBEAEMAQgAAEtEgRLBEAEPgQ2BDQENQQ9BD0EPgQ1BCAAQAQ1BDEEQAQ+BCAANAQ9BDAELgABPR0E"+
        "NQQ+BDQEPQQ+BDcEPQQwBEcEPQRLBDkEIABBBEIESwQ6BCAAMwRABDAEPQQ4BEYEIAA0BD0EMAQuAAGAiSAEMAQ3BEAESwQyBCAAUABhAHIAdAAgAEIAbwB1AG4AZABh"+
        "AHIAaQBlAHMALgAgAB8EQAQ+BDIENQRABEwEQgQ1BCwAIABHBEIEPgQgADIESwQxBEAEMAQ9BEsEIABGBDUEOwRLBDUEIABABFEEMQRABDAEIAA4BCAAOgRABDgEMgRL"+
        "BDUELgABgIkaBDAENgQ0BDAETwQgAEEEQgRABD4EOgQwBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA0BD4EOwQ2BD0EMAQgADcEMAQ0BDAEMgQwBEIE"+
        "TAQgAD4ENAQ4BD0EIAA3BDAEPAQ6BD0EQwRCBEsEOQQgADoEPgQ9BEIEQwRABC4AAX0UBDsETwQgAD4EPwQ1BEAEMARGBDgEOAQgAFYAMQAuADAAMwAgAD8EQAQ+BDIE"+
        "NQRABEwEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAAzBEAEQwQ/BD8ESwQgADMENQQ+BDwENQRCBEAEOAQ4BC4AAUEdBDUEPwQ+BDsEPQRLBDUE"+
        "IAA0BDAEPQQ9BEsENQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AAYEBEgQgAE0AYQBpAG4AIACSISAAQwB1AHQAIABQAGEAdAB0AGUAcgBuACAAMgRL"+
        "BDEENQRABDgEQgQ1BCAARgBvAGwAbABvAHcAIABQAGEAcgB0ACAAOAQ7BDgEIABGAG8AbABsAG8AdwAgAFAAZQByAGkAcABoAGUAcgB5AC4AIAAkBD4EQAQ8BEMEIABB"+
        "BD8EOARABDAEOwQ4BCAAPAQ+BDQEQwQ7BEwEIAA+BD8EQAQ1BDQENQQ7BE8ENQRCBCAAPwQ+BCAAMwRABDAEPQQ4BEYEMAQ8BC4AIAAaBD4ENAQgAEMAdQB0ACAAUABh"+
        "AHQAdABlAHIAbgAgAE4AWAAgAAGAnxIEIAA4BEEERQQ+BDQEPQQ+BDwEIABIBDAEMQQ7BD4EPQQ1BCAAQwQ2BDUEIAA1BEEEQgRMBCAAUwB0AGEAcgB0ACAAbwBmACAA"+
        "UABhAHQAaAAgAEUAdgBlAG4AdABzAC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAEgEMAQxBDsEPgQ9BCAAbQBpAGwAbABfAHAAbABhAG4AYQByAC4AASVxAG0AXwBzAHAA"+
        "aQByAGEAbABfAHMAZQB0AHQAaQBuAGcAcwAAHXAAcgBvAGcAcgBlAHMAcwBpAHYAZQBfAHgAeQAAGWwAaQBuAGUAYQByAF8AaABlAGwAaQB4AAAdYwBvAG0AbQBhAG4A"+
        "ZABfAHMAdABhAHQAdQBzAAARSQBuAGEAYwB0AGkAdgBlAACAzxIEIABTAHQAYQByAHQAIABvAGYAIABQAGEAdABoACAARQB2AGUAbgB0AHMAIACSISAAUwBwAGkAcgBh"+
        "AGwAIABQAG8AYwBrAGUAdAAgAD4EQQRCBDAEMgRMBEIENQQgAFMAdABhAHQAdQBzACAAPQAgAEkAbgBhAGMAdABpAHYAZQAuACAAHwQwBEAEMAQ8BDUEQgRABEsEIABB"+
        "BDsEQwQ2BDAEQgQgAEIEPgQ7BEwEOgQ+BCAANAQ7BE8EIABABDAEQQRHBFEEQgQwBC4AAXcSBCAAUwB0AGEAcgB0ACAAbwBmACAAUABhAHQAaAAgAEUAdgBlAG4AdABz"+
        "ACAAPgRBBEIEMAQyBEwEQgQ1BCAAPgQ0BD0EPgQgAEEEPgQxBEsEQgQ4BDUEIABTAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0AC4AAYDrEgQgAFMAdABhAHIAdAAgAG8A"+
        "ZgAgAFAAYQB0AGgAIABFAHYAZQBuAHQAcwAgADQEPgQxBDAEMgRMBEIENQQgAFMAcABpAHIAYQBsACAAUABvAGMAawBlAHQAIABBBD4EIABBBEIEMARCBEMEQQQ+BDwE"+
        "IABJAG4AYQBjAHQAaQB2AGUAIAA4BDsEOAQgAEEEPgQ3BDQEMAQ5BEIENQQgAD4EPwQ1BEAEMARGBDgETgQgADgENwQgAD0EPgQyBD4EMwQ+BCAASAQwBDEEOwQ+BD0E"+
        "MAQgAFEATQBfAFMAUABJAFIAQQBMAC4AAV0gABQgIAA3BDAENAQwBDkEQgQ1BCAANwQ9BDAERwQ1BD0EOAQ1BCAAMgQgADwEPAQgADgEOwQ4BCAAJQAgADQEOAQwBDwE"+
        "NQRCBEAEMAQgAEQEQAQ1BDcESwQuAAEjRgBlAGUAZABzACAAJgAgAFMAcABlAGUAZABzACAAkiEgAAEjLgAgABIESwQxBDUEQAQ4BEIENQQgADwEPAQvADwEOAQ9BAEB"+
        "ABUgADgEOwQ4BCAAJQAgAEMAdQB0AAEnLgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAPwQ+BDQEMARHBEMELgABgKsfBEAEPgQyBDUEQARMBEIENQQgAEYAZQBlAGQAcwAg"+
        "ACYAIABTAHAAZQBlAGQAcwAuACAAHQRDBDYEPQRLBCAAMAQ6BEIEOAQyBD0ESwQ1BCAAPgQxBD4EQAQ+BEIESwQgADIEIABSAFAATQAgADgEIAAyBEAEMARJBDUEPQQ4"+
        "BDUEIAA/BD4EIABHBDAEQQQ+BDIEPgQ5BCAAQQRCBEAENQQ7BDoENQQuAAFhHwRABD4EMgQ1BEAETARCBDUEIAA8BDAEOgRBBDgEPAQwBDsETAQ9BEsENQQgAD4EMQQ+"+
        "BEAEPgRCBEsEIAAyBCAARgBlAGUAZABzACAAJgAgAFMAcABlAGUAZABzAC4AAXkeBEIEOgQ7BE4ERwQ4BEIENQQgAD4EPwRCBDgEPAQ4BDcEMARGBDgETgQgAD8EPgQ0"+
        "BDAERwQ4BCAAPwRABDgEIABHAGUAbgBlAHIAYQB0AGUAIAA0BDsETwQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQALgABB0MAdQB0AAANRQBuAGcAYQBnAGUAABFB"+
        "AHAAcAByAG8AYQBjAGgAAA9SAGUAdAByAGEAYwB0AAAfRgBpAG4AYQBsACAAkiEgAFIAZQB0AHIAYQBjAHQAAUkgABQgIAA0BDsETwQgAD4EQgQyBD4ENAQwBCAAMgRL"+
        "BDEENQRABDgEQgQ1BCAAQQByAGMAIAA4BDsEOAQgAEwAaQBmAHQALgABEyAAkiEgAFIAYQBkAGkAdQBzAAETIACSISAASABlAGkAZwBoAHQAASkgAJIhIABNAGkAbgBp"+
        "AG0AdQBtACAAQwBsAGUAYQByAGEAbgBjAGUAAYCLIACSISAATQBpAG4AaQBtAHUAbQAgAEMAbABlAGEAcgBhAG4AYwBlAC4AIAASBEsEMQQ1BEAEOARCBDUEIABOAG8A"+
        "bgBlACwAIABFAHgAdABlAG4AZAAgAE8AbgBsAHkAIAA4BDsEOAQgAEUAeAB0AGUAbgBkACAAYQBuAGQAIABUAHIAaQBtAC4AAYClIAAUICAAQwQ6BDAENgQ4BEIENQQg"+
        "AD8EPgQ7BD4ENgQ4BEIENQQ7BEwEPQRLBDkEIABABDAENAQ4BEMEQQQsACAAQwQzBD4EOwQgAD4EQgQgADEAIAA0BD4EIAAxADgAMACwACwAIAAyBEsEQQQ+BEIEQwQg"+
        "ADgEIAA3BDAENwQ+BEAEIAA9BDUEIAA8BDUEPQRMBEgENQQgAD0EQwQ7BE8ELgABgJsgAJIhIABBAHIAYwAuACAAEgQgAEYAZQBlAGQAcwAgACYAIABTAHAAZQBlAGQA"+
        "cwAgADcEMAQ0BDAEOQRCBDUEIABABDAEMQQ+BEcEQwROBCAAPwQ+BDQEMARHBEMEIABSAGUAdAByAGEAYwB0ACAANAQ7BE8EIAA0BDIEOAQ2BDUEPQQ4BE8EIAA/BD4E"+
        "IAA0BEMEMwQ1BC4AAX8UBDsETwQgAEMAbABlAGEAcgBhAG4AYwBlACAAQwQ6BDAENgQ4BEIENQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCwAIAA/BDAEQAQwBDsEOwQ1BDsE"+
        "TAQ9BEMETgQgAFgAWQAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgABgIMUBDsETwQgAEMAbABlAGEAcgBhAG4AYwBlACAAMgRLBDEENQRABDgEQgQ1BCAAQQB1"+
        "AHQAbwBtAGEAdABpAGMAIAA4BDsEOAQgAFAAbABhAG4AZQAgADIEIAA+BD8ENQRABDAERgQ4BDgEIAA7BDgEMQQ+BCAAMgQgAE0AQwBTAC4AAYCRHwQ7BD4EQQQ6BD4E"+
        "QQRCBEwEIABDAGwAZQBhAHIAYQBuAGMAZQAgADQEPgQ7BDYEPQQwBCAAMQRLBEIETAQgADIESwRIBDUEIAAzBEAEMAQ9BDgERgQgADgEIAAzBDAEMQQwBEAEOARCBD4E"+
        "MgQgADQENQRCBDAEOwQ4BC4AIABaACAAMgQgAE0AQwBTACAAAQ0wAC4AIwAjACMAIwAADywAIAAyBDUEQARFBCAAAWseBEIEOgQ7BE4ERwQ4BEIENQQgAEMAdQB0AGMA"+
        "bwBtAC4AIAAhBD8EOARABDAEOwRMBCAAQwQ2BDUEIABDBEcEOARCBEsEMgQwBDUEQgQgAEAEMAQ0BDgEQwRBBCAARARABDUENwRLBC4AAYChIwQxBDUEQAQ4BEIENQQg"+
        "AFAAcgBlAGQAcgBpAGwAbAAgAFAAbwBpAG4AdABzAC4AIAAUBDsETwQgADwENQRBBEIEMAQgADIERQQ+BDQEMAQgADcEMAQ0BDAEOQRCBDUEIAA+BDQEPQRDBCAAQgQ+"+
        "BEcEOgRDBCAAUgBlAGcAaQBvAG4AIABTAHQAYQByAHQAIABQAG8AaQBuAHQAcwAuAAGA0xIEIABOAG8AbgAgAEMAdQB0AHQAaQBuAGcAIABNAG8AdgBlAHMAIAA+BEEE"+
        "QgQwBDIETARCBDUEIAA+BDQEOAQ9BCAAQgQ4BD8EIAAyBEUEPgQ0BDAEIAA0BDsETwQgADIEQQQ1BEUEIABDBEAEPgQyBD0ENQQ5BC4AIAAUBDsETwQgAD8ENQRABDIE"+
        "PgQzBD4EIAAyBEUEPgQ0BDAEIAAyBEsEMQQ1BEAEOARCBDUEIABTAGEAbQBlACAAYQBzACAARABlAGYAYQB1AGwAdAAuAAGAoRQEOwRPBCAAMgRFBD4ENAQwBCAARwQ1"+
        "BEAENQQ3BCAAPgRCBDIENQRABEEEQgQ4BDUEIABCAGwAYQBuAGsAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAMgRLBDEENQRABDgEQgQ1BCAAUABhAHQAdABlAHIAbgAg"+
        "AEQAaQByAGUAYwB0AGkAbwBuACAAkiEgAE8AdQB0AHcAYQByAGQALgABgJ9JAG4AaQB0AGkAYQBsACAATwBwAGUAbgAgAEEAcgBlAGEAIACSISAAUwBhAG0AZQAgAGEA"+
        "cwAgAEQAZQBmAGEAdQBsAHQALgAgABIERQQ+BDQEIAA/BD4EIAA0BEMEMwQ1BCAAPwRABDgEPAQ1BD0ETwQ1BEIEQQRPBCAAPQQwBCAAOgQwBDYENAQ+BDwEIABDBEAE"+
        "PgQyBD0ENQQuAAGAwRQEOwRPBCAAMwQ+BEIEPgQyBD4EMwQ+BCAAPgRCBDIENQRABEEEQgQ4BE8EIAAyBCAAQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAg"+
        "ADIESwQxBDUEQAQ4BEIENQQgAE4AbwBuACAAQwB1AHQAdABpAG4AZwAgAE0AbwB2AGUAcwAgAJIhIABFAG4AZwBhAGcAZQAgAJIhIABPAHAAZQBuACAAQQByAGUAYQAg"+
        "AJIhIABBAHIAYwAuAAElTwBwAGUAbgAgAEEAcgBlAGEAIACSISAAUgBhAGQAaQB1AHMAASNNAGkAbgBpAG0AdQBtACAAQwBsAGUAYQByAGEAbgBjAGUAAFEfBEAEPgQy"+
        "BDUEQARMBEIENQQgAE0AaQBuAGkAbQB1AG0AIABDAGwAZQBhAHIAYQBuAGMAZQAgADIEIABPAHAAZQBuACAAQQByAGUAYQAuAAGAlxQEOwRPBCAAMwQ+BEAEOAQ3BD4E"+
        "PQRCBDAEOwRMBD0EPgQ5BCAANARDBDMEOAQgAE8AcABlAG4AIABBAHIAZQBhACAANwQwBDQEMAQ5BEIENQQgAD0EQwQ7BDUEMgRLBDUEIABSAGEAbQBwACAAQQBuAGcA"+
        "bABlACAAOAQgAFMAdwBpAG4AZwAgAEEAbgBnAGwAZQAuAAGAq04AbwBuACAAQwB1AHQAdABpAG4AZwAgAE0AbwB2AGUAcwAgAJIhIABFAG4AZwBhAGcAZQAgAJIhIABD"+
        "AGwAbwBzAGUAZAAgAEEAcgBlAGEALgAgABIESwQxBDUEQAQ4BEIENQQgAEgAZQBsAGkAYwBhAGwALAAgAFIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUAIAA4BDsEOAQg"+
        "AFAAbAB1AG4AZwBlAC4AAYCxTgBvAG4AIABDAHUAdAB0AGkAbgBnACAATQBvAHYAZQBzACAAkiEgAEUAbgBnAGEAZwBlAC4AIAAXBDAENAQwBDkEQgQ1BCAAMgRLBEEE"+
        "PgRCBEMEIAAyBEUEPgQ0BDAEIAA+BEIEIAA/BEAENQQ0BEsENARDBEkENQQzBD4EIABDBEAEPgQyBD0ETwQgACgAUAByAGUAdgBpAG8AdQBzACAATABlAHYAZQBsACkA"+
        "LgABG0UAbgBnAGEAZwBlACAASABlAGkAZwBoAHQAAFcfBEAEPgQyBDUEQARMBEIENQQgADIESwRBBD4EQgRDBCAAMgRFBD4ENAQwBCAAMgQgAE4AbwBuACAAQwB1AHQA"+
        "dABpAG4AZwAgAE0AbwB2AGUAcwAuAAGAqR4EQQRCBDAEMgRMBEIENQQgAD4ENAQ9BEMEIABCBD4ERwQ6BEMEIABSAGUAZwBpAG8AbgAgAFMAdABhAHIAdAAgAFAAbwBp"+
        "AG4AdABzACAAOAQ7BDgEIABDBDQEMAQ7BDgEQgQ1BCAAQgQ+BEcEOgQ4BCAANAQ7BE8EIAAwBDIEQgQ+BDwEMARCBDgERwQ1BEEEOgQ+BDMEPgQgADIERQQ+BDQEMAQu"+
        "AAE9HwRABD4EMgQ1BEAETARCBDUEIABSAGUAZwBpAG8AbgAgAFMAdABhAHIAdAAgAFAAbwBpAG4AdABzAC4AAVkdBDUEOgQ+BEAEQAQ1BDoEQgQ9BEsENQQgADoEPgQ+"+
        "BEAENAQ4BD0EMARCBEsEIABSAGUAZwBpAG8AbgAgAFMAdABhAHIAdAAgAFAAbwBpAG4AdABzAC4AAYEvEgQ1BEAERQQgADoEMARABDwEMAQ9BDAEIAA3BDAENAQwBFEE"+
        "QgQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgAgABIESwQxBDUEQAQ4BEIENQQgADIENQRABEUEPQQ4BDUEIAA6BEAE"+
        "PgQ8BDoEOAQgADgEOwQ4BCAANwQwBDQEMAQ5BEIENQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCAAPQQwBCAAMgQ1BEAERQRDBCAANwQwBDMEPgRCBD4EMgQ6BDgELgAgABIE"+
        "IABTAHAAZQBjAGkAZgB5ACAARgBsAG8AbwByACAAQwQ6BDAENgQ4BEIENQQgADQEPQQ+BC4AIABaACAAMwRABDAEPQQ4BEYEIAABESwAIABaACAANAQ9BDAEIAABFSwA"+
        "IAA/BEAEOAQ/BEMEQQQ6BCAAAYDVKAQwBDMEIABaACAAPQQ1BCAAPAQ+BDYENQRCBCAAMQRLBEIETAQgAD4EQgRABDgERgQwBEIENQQ7BEwEPQRLBDwELgAgABQEOwRP"+
        "BCAAPgQ0BD0EPgQzBD4EIABBBDsEPgRPBCAAQwQgADQEPQQwBCAANwQwBDQEMAQ5BEIENQQgAEMAbwBtAG0AbwBuACAARABlAHAAdABoACAAPQAgADAAIAA4BDsEOAQg"+
        "ADIESwQxBDUEQAQ4BEIENQQgAEYAbABvAG8AcgAgAE8AbgBsAHkALgABgQkSBCAAQwB1AHQAIABEAGUAcAB0AGgAIAA+BEEEQgQwBDIETARCBDUEIABCBD4EOwRMBDoE"+
        "PgQgAEMAbwBtAG0AbwBuACAARABlAHAAdABoAC4AIAAcBDgEPQQ4BDwEMAQ7BEwEPQRLBDkEIABIBDAEMwQsACAAPgRCBDQENQQ7BEwEPQRLBDUEIAA+BEIEQQRCBEME"+
        "PwRLBCAAQQQyBDUEQARFBEMEIAA4BCAAQQQ9BDgENwRDBCAAOAQgAD8EQAQ4BEAEMARJBDUEPQQ4BDUEIAA/BEAEOAQ/BEMEQQQ6BDAEIAA9BDUEIAA/BD4ENAQ0BDUE"+
        "QAQ2BDgEMgQwBE4EQgRBBE8ELgABgMESBCAAQwB1AHQAIABEAGUAcAB0AGgAIAAyBEsEMQQ1BEAEOARCBDUEIABDAG8AbgBzAHQAYQBuAHQALgAgABQEOwRPBCAAPgQ0"+
        "BD0EPgQzBD4EIABBBDsEPgRPBCAANwQwBDQEMAQ5BEIENQQgAEMAbwBtAG0AbwBuACAARABlAHAAdABoACAAPQAgADAAIAA4BDsEOAQgADIESwQxBDUEQAQ4BEIENQQg"+
        "AEYAbABvAG8AcgAgAE8AbgBsAHkALgABgQMUBDsETwQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQAIAA3BDAENAQwBDIEMAQ5BEIENQQgADoEMARABDwEMAQ9BCAA"+
        "OAQgAD4EQQRCBEAEPgQyBDoEOAQgADIEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuACAAHgRCBDQENQQ7BEwEPQRLBDUEIABDAGgAZQBjAGsAIAA4BCAA"+
        "VAByAGkAbQAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA9BDUEIAA/BD4ENAQ0BDUEQAQ2BDgEMgQwBE4EQgRBBE8ELgAgAB4EMQQ9BDAEQARDBDYENQQ9BD4EIAABIVEA"+
        "TQBfAFMAUABJAFIAQQBMAF8AUABMAEEATgBBAFIAAF0eBEIEQQRDBEIEQQRCBDIEQwQ1BEIEIABQAG8AcwB0AFQAbwBvAGwAUABhAHQAaABFAHgAaQB0ACAAUQBNAF8A"+
        "UwBQAEkAUgBBAEwAXwBQAEwAQQBOAEEAUgAuAAGAmxQEOwRPBCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAgAD0EQwQ2BD0EMAQgAEQEOAQ6BEEEOARABD4EMgQw"+
        "BD0EPQQwBE8EIAA+BEEETAQgADgEPQRBBEIEQARDBDwENQQ9BEIEMAQgADIENAQ+BDsETAQgACsAWgAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgABgQEeBEIE"+
        "OgQ7BE4ERwQ4BEIENQQgADQEPgQ/BD4EOwQ9BDgEQgQ1BDsETAQ9BEsENQQgAD8EQAQ+BEUEPgQ0BEsELAAgAD4EMQRABDAEMQQ+BEIEOgRDBCAAQgQ+BDsETAQ6BD4E"+
        "IABBBEIENQQ9BD4EOgQsACAAMgBEACAASQBQAFcAIAA4BCAAQQQ8BDUESQQ1BD0EOAQ1BCAANAQ9BDAELgAgACEEPAQ1BEkENQQ9BDgENQQgADQEPQQwBCAANwQwBDQE"+
        "MARRBEIEQQRPBCAARwQ1BEAENQQ3BCAARgBpAG4AYQBsACAARgBsAG8AbwByACAAUwB0AG8AYwBrAC4AAWUUBDsETwQgAEMAdQB0ACAARABpAHIAZQBjAHQAaQBvAG4A"+
        "IAAyBEsEMQQ1BEAEOARCBDUEIABDAGwAaQBtAGIAIAA4BDsEOAQgAEMAbwBuAHYAZQBuAHQAaQBvAG4AYQBsAC4AAYDdEgRLBDEENQRABDgEQgQ1BCAAQwB1AHQAIABQ"+
        "AGEAdAB0AGUAcgBuACAAkiEgAEYAbwBsAGwAbwB3ACAAUABlAHIAaQBwAGgAZQByAHkAIAA4BCAAUABhAHQAdABlAHIAbgAgAEQAaQByAGUAYwB0AGkAbwBuACAAkiEg"+
        "AE8AdQB0AHcAYQByAGQAIAA4BDsEOAQgAEkAbgB3AGEAcgBkAC4AIABBAHUAdABvAG0AYQB0AGkAYwAgAD0ENQQgAD8EPgQ0BDQENQRABDYEOAQyBDAENQRCBEEETwQu"+
        "AAERUwB0AGUAcABvAHYAZQByAABfFAQ7BE8EIABTAHQAZQBwAG8AdgBlAHIAIAAyBEsEMQQ1BEAEOARCBDUEIABDAG8AbgBzAHQAYQBuAHQAIAA4BDsEOAQgACUAIABU"+
        "AG8AbwBsACAARgBsAGEAdAAuAAEdQwBvAHIAbgBlAHIAIABDAG8AbgB0AHIAbwBsAACAlxQEOwRPBCAAQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADIE"+
        "SwQxBDUEQAQ4BEIENQQgAE8AdQB0AHMAaQBkAGUAIAAxBDUENwQgADQEPgQ/BD4EOwQ9BDgEQgQ1BDsETAQ9BD4EMwQ+BCAAQQQ8BDUESQQ1BD0EOARPBCAAOgQ+BD0E"+
        "QgRDBEAEMAQuAAFRQgBsAGEAbgBrACAAUwB0AG8AYwBrACAANAQ+BDsENgQ1BD0EIAAxBEsEQgRMBCAAPQQ1BD4EQgRABDgERgQwBEIENQQ7BEwEPQRLBDwELgABgJsh"+
        "BCAAQwRHBFEEQgQ+BDwEIABCAGwAYQBuAGsAIABTAHQAbwBjAGsAIAA4BCAANwQwBDcEPgRABDAEIABEBEAENQQ3BDAEIAA9BDUEIAA/BEAEPgRFBD4ENAQ4BEIEIAAy"+
        "BCAAPgRCBDIENQRABEEEQgQ4BDUEIABCAGwAYQBuAGsAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AAYC3HgRCBDIENQRABEEEQgQ4BDUEIABCAGwAYQBuAGsAIABCAG8A"+
        "dQBuAGQAYQByAGkAZQBzACAAMgRLBEUEPgQ0BDgEQgQgADcEMAQgAD8EQAQ1BDQENQQ7BEsEIAA6BDAEQAQ8BDAEPQQwBCAAOAQ7BDgEIAA/BDUEQAQ1BEEENQQ6BDAE"+
        "NQRCBCAAPgRBBEIEQAQ+BDIEPgQ6BCAAOwQ4BDEEPgQgAD8EQAQ4BD8EQwRBBDoELgABE0QAZQBwAGEAcgB0AHUAcgBlAABNHQRDBDYEPQQwBCAAOgQ+BD0ERgQ1BDIE"+
        "MARPBCAARARABDUENwQwBCAAQQQgAD8EOwQ+BEEEOgQ4BDwEIABCBD4EQARGBD4EPAQuAAFbIgRABDUEMQRDBDUEQgRBBE8EIAA/BEAEMAQyBD4EQAQ1BDYEQwRJBDAE"+
        "TwQgAEQEQAQ1BDcEMAQgAEEEIAAyBEAEMARJBDUEPQQ4BDUEPAQgAEMATABXAC4AAYC5HwRABD4EMgQ1BEAETARCBDUEIABEAC4AIAASBCAATQRCBD4EOQQgADIENQRA"+
        "BEEEOAQ4BCAAPQRDBDYEPQQwBCAARgQ4BDsEOAQ9BDQEQAQ4BEcENQRBBDoEMARPBCAARARABDUENwQwBCAAQQQgAD8EOwQ+BEEEOgQ4BDwEIABCBD4EQARGBD4EPAQg"+
        "ADEENQQ3BCAAQwQzBDsEPgQyBD4EMwQ+BCAAQAQwBDQEOARDBEEEMAQuAAFhFAQ7BDgEPQQwBCAAQAQ1BDYEQwRJBDUEOQQgAEcEMARBBEIEOAQgADwENQQ9BEwESAQ1"+
        "BCAAMwQ7BEMEMQQ4BD0ESwQgAEQEQAQ1BDcENQRABD4EMgQwBD0EOARPBC4AAWMhBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAANAQyBDgENgQ1BD0EOAQ5BC4AIAAf"+
        "BEAEPgQyBDUEQARMBEIENQQgAEgEMAQzBCAAOAQgADIEQAQ1BDcEMAQ9BDgENQQuAAFPIQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgAD4EQgRABDUENwQ6BD4EMgQg"+
        "AD0EMARABEMENgQ9BD4EMwQ+BCAAMgQ4BEIEOgQwBC4AAWMUBDsETwQgAFIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUAIAA9BEMENgQ1BD0EIAA3BDAEPAQ6BD0EQwRC"+
        "BEsEOQQgADIEPQQ1BEgEPQQ4BDkEIAA/BEAEPgRFBD4ENAQuAAF5IQQ7BDgESAQ6BD4EPAQgADQEOwQ4BD0EPQQ+BDUEIAAyBEAENQQ3BDAEPQQ4BDUEIAA/BD4EIAA6"+
        "BD4EPQRCBEMEQARDBC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAEMEMwQ+BDsEIAA4BCAASAQwBDMEIABaAC4AAX0fBEAENQQyBEsESAQ1BD0EIAA7BDgEPAQ4BEIEIAA0"+
        "BDIEOAQ2BDUEPQQ4BDkEIABSAGEAbQBwACAAbwBuACAAUwBoAGEAcABlAC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAEMEMwQ+BDsEIAA4BCAASAQwBDMEIABaAC4AAXFS"+
        "AGEAbQBwACAAbwBuACAAUwBoAGEAcABlACAAMgRLBEUEPgQ0BDgEQgQgADcEMAQgADMEQAQwBD0EOARGBEMEIAA7BDgEMQQ+BCAANwQwBDQENQQyBDAENQRCBCAAPgRB"+
        "BEIEQAQ+BDIEPgQ6BC4AAVEdBDUEIAA/BD4ENARCBDIENQRABDYENAQ1BD0EMAQgADQEOwQ4BD0EMAQgAEEEPwRDBEEEOgQwBCAAPwQ+BCAAOgQ+BD0EQgRDBEAEQwQu"+
        "AAF/IQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgADIEOARCBDoEPgQyBCAAMgRABDUENwQwBD0EOARPBC4AIAAfBEAEPgQyBDUEQARMBEIENQQgADQEOAQwBDwENQRC"+
        "BEAELAAgAEMEMwQ+BDsEIAA4BCAASAQwBDMEIABaAC4AAYCpIQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgAD4EQgRABDUENwQ6BD4EMgQgADIEQAQ1BDcEMAQ9BDgE"+
        "TwQuACAAIQQ9BDgEPAQ4BEIENQQgAEwAaQBuAGUAYQByAGkAegBlACAASABlAGwAaQB4ACAAOAQ7BDgEIAA/BEAEPgQyBDUEQARMBEIENQQgAEgEMAQzBCAAWgAgADgE"+
        "IABDBDMEPgQ7BC4AAYD3HgRCBDIEPgQ0BCAAPwQ+BCAANARDBDMENQQgAD0ENQQgAD8EPgQ8BDUESQQwBDUEQgRBBE8EIAAyBCAAOgQwBEAEPAQwBD0ENQQgADgEOwQ4"+
        "BCAAPQQwBEAEQwRIBDAENQRCBCAANwQwBDcEPgRABC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAFIAZQB0AHIAYQBjAHQAIAAvACAARgBpAG4AYQBsACwAIABSAGEAZABp"+
        "AHUAcwAsACAAQQByAGMAIABBAG4AZwBsAGUAIAA4BCAATQBpAG4AaQBtAHUAbQAgAEMAbABlAGEAcgBhAG4AYwBlAC4AAYCtEgRLBEEEPgRCBDAEIAA+BEIEMgQ+BDQE"+
        "MAQgAD8EQAQ1BDIESwRIBDAENQRCBCAAQwBsAGUAYQByAGEAbgBjAGUALgAgACMEPAQ1BD0ETARIBDgEQgQ1BCAAUgBlAHQAcgBhAGMAdAAgAJIhIABIAGUAaQBnAGgA"+
        "dAAgADgEOwQ4BCAAQwQyBDUEOwQ4BEcETARCBDUEIABDAGwAZQBhAHIAYQBuAGMAZQAuAAFFHwRABD4EMgQ1BEAETARCBDUEIAAxBDUENwQ+BD8EMARBBD0EQwROBCAA"+
        "MgRLBEEEPgRCBEMEIAA4BCAATQBDAFMALgABZyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAAyBDgEQgQ6BD4EMgQgADIEQAQ1BDcEMAQ9BDgETwQuACAAHwRABD4E"+
        "MgQ1BEAETARCBDUEIAA/BDAEQAQwBDwENQRCBEAESwQuAAFXHwRABD4EMgQ1BEAETARCBDUEIAA0BDsEOAQ9BEMEIAA4BCAAQwQzBD4EOwQgAD0EMAQ6BDsEPgQ9BD0E"+
        "PgQzBD4EIAAyBEAENQQ3BDAEPQQ4BE8ELgABMx0ENQQ4BDcEMgQ1BEEEQgQ9BEsEOQQgAEIEOAQ/BCAAMgRABDUENwQwBD0EOARPBC4AARNRAE0AXwBTAFAASQBSAEEA"+
        "TAAAOx0EQwQ2BD0EMAQgAD4EPwQ1BEAEMARGBDgETwQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQALgABQx0EMAQ3BD0EMARHBEwEQgQ1BCAAPwQ7BD4EQQQ6BEME"+
        "TgQgADoEPgQ9BEYENQQyBEMETgQgAEQEQAQ1BDcEQwQuAAGA4y0EQgQ+BCAAPgQ/BDUEQAQwBEYEOARPBCAAOAQ3BCAAQQRCBDAEQAQ+BDMEPgQgAEgEMAQxBDsEPgQ9"+
        "BDAEIAAxBDUENwQgAD0EMARBBEIEQAQ+BDUEOgQuACAAIQQ+BDcENAQwBDkEQgQ1BCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAgADgENwQgAFEATQBfAFMAUABJ"+
        "AFIAQQBMACAAVgAxAC4AMQAzACAAOAQgAEMEOgQwBDYEOARCBDUEIAA/BDAEQAQwBDwENQRCBEAESwQgADIEIABOAFgALgABI04AWAAgAD0ENQQgADIESwQ0BDAEOwQg"+
        "AD8EQwRCBEwELgABD3MAcABpAG4AZABsAGUAAA1BAGMAdABpAHYAZQAAGXMAcABpAG4AZABsAGUAXwBtAG8AZABlAAAHUgBQAE0AACNzAHAAaQBuAGQAbABlAF8AZABp"+
        "AHIAZQBjAHQAaQBvAG4AAAdDAEwAVwAAG3MAcABpAG4AZABsAGUAXwBzAHAAZQBlAGQAACdzAHAAaQBuAGQAbABlAF8AbQBhAHgAaQBtAHUAbQBfAHIAcABtAACAqRIE"+
        "IAA/BEMEQgQ4BCAANQRBBEIETAQgADQEPgQ/BD4EOwQ9BDgEQgQ1BDsETAQ9BEsENQQgADoEPgQ8BDAEPQQ0BEsELgAgACMEMQQ1BEAEOARCBDUEIABVAEQARQAgADgE"+
        "IAA9BDUEQQRCBDAEPQQ0BDAEQARCBD0ESwQ1BCAAQQQ+BDEESwRCBDgETwQgADgENwQgAD4EPwQ1BEAEMARGBDgEOAQuAAE9TgBYACAAPQQ1BCAAMgQ1BEAEPQRDBDsE"+
        "IAA/BEMEQgRMBCAANAQ7BE8EIAA+BEcEOARBBEIEOgQ4BC4AAUUdBDUEIABDBDQEMAQ7BD4EQQRMBCAAPwRABD4EMgQ1BEAEOARCBEwEIAA+BEcEOARBBEIEOgRDBCAA"+
        "PwRDBEIEOAQuAAFJHgRBBEIEMAQ7BDgEQQRMBCAAQQQ+BDEESwRCBDgETwQgAD8EPgQ8BDgEPAQ+BCAAPAQwBEAEOgQ1BEAEPgQyBCAATgBYAC4AATlOAFgAIAA9BDUE"+
        "IAAyBEsENAQwBDsEIAA/BEMEQgRMBCAANAQ7BE8EIAA3BDAEPwQ4BEEEOAQuAAF3TgBYACAAPQQ1BCAAPwQ+BDQEQgQyBDUEQAQ0BDgEOwQgADQEPgQ/BEMEQQQ6BDgE"+
        "IAA0BEMEMwQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA/BDAEQAQwBDwENQRCBEAESwQgAD4EPwQ1BEAEMARGBDgEOAQuAAE/TgBYACAAOAQ3BDwENQQ9BDgEOwQgADoE"+
        "PgQ7BDgERwQ1BEEEQgQyBD4EIAA0BDIEOAQ2BDUEPQQ4BDkELgABXR4EMQQ9BDAEQARDBDYENQQ9BEsEIAA/BD4EQQRCBD4EQAQ+BD0EPQQ4BDUEIAA6BD4EPAQwBD0E"+
        "NARLBCAAPwQ1BEAENQQ0BCAAQQQ/BDgEQAQwBDsETAROBC4AAXEdBDUEQgQgADoEPgQ8BDAEPQQ0BEsEIAA+BDEEPgRABD4EQgQ+BDIEIABBBD8EOARABDAEOwQ4BC4A"+
        "IAAfBEAEPgQyBDUEQARMBEIENQQgAD8EPgQ0BDoEOwROBEcENQQ9BDgENQQgAEQATABMAC4AAVMfBEAEPgQyBDUEQARMBEIENQQgAD4EMQQ+BEAEPgRCBEsEIAA4BCAA"+
        "PQQwBD8EQAQwBDIEOwQ1BD0EOAQ1BCAASAQ/BDgEPQQ0BDUEOwRPBC4AATFOAFgAIAA4BDcEPAQ1BD0EOAQ7BCAAQgQ4BD8EIAA0BDIEOAQ2BDUEPQQ4BE8EIAABbx8E"+
        "QAQ+BDIENQRABDoEMAQgADoEPgQ+BEAENAQ4BD0EMARCBCAAOAQ7BDgEIAA/BD4ENAQwBEcEOAQgAD8EPgRBBDsENQQgADcEMAQ/BDgEQQQ4BCAAPQQ1BCAAPwRABD4E"+
        "OQQ0BDUEPQQwBC4AAYCDTgBYACAAOAQ3BDwENQQ9BDgEOwQgAEcEOARBBDsEPgQgADIEOARCBDoEPgQyBCwAIABGBDUEPQRCBEAELAAgAD4EQQRMBCAAOAQ7BDgEIAA6"+
        "BD4EPQQ1BEYEIAAyBDgEPQRCBD4EMgQ+BDMEPgQgADQEMgQ4BDYENQQ9BDgETwQuAAE1TgBYACAAOAQ3BDwENQQ9BDgEOwQgAD8EMARABDAEPAQ1BEIEQARLBCAANARD"+
        "BDMEOAQuAAFBFwQwBD8EOARBBEwEIAA+BD8ENQRABDAERgQ4BDgEIAA9BDUEIAA/BD4ENARCBDIENQRABDYENAQ1BD0EMAQuAAETHgQ/BDUEQAQwBEYEOARPBCAAAUMg"+
        "ADMEPgRCBD4EMgQwBC4AIAAfBDUEQAQ1BEEERwRRBEIEIABHBDUEQAQ1BDcEIABHAGUAbgBlAHIAYQB0AGUALgABDy0EQgQwBD8EIAAUICAAARUfBEAEPgQzBEAEMAQ8"+
        "BDwEMAQgAAEbIAAgACAAtwAgACAAIAAcBDUEQgQ+BDQEIAABIyAAIAAgALcAIAAgACAAEwQ1BD4EPAQ1BEIEQAQ4BE8EIAABFxgEPQRBBEIEQARDBDwENQQ9BEIEIAAB"+
        "ESAAIAAgALcAIAAgACAA2AABFSAAPAQ8BCAAIAAgALcAIAAgACAAARMSBEEEQgRABDUERwQ9BD4ENQQBER8EPgQ/BEMEQgQ9BD4ENQQBR1MAcABpAHIAYQBsACAAUABv"+
        "AGMAawBlAHQAIAAgACAAtwAgACAAIABaACAAMwRABDAEPQQ4BEYEIAAyBCAATQBDAFMAIAABNyAAIAAgALcAIAAgACAAFwQwBDQEMAQ9BD0ESwRFBCAAPwQ7BD4EQQQ6"+
        "BD4EQQRCBDUEOQQgAAEbIAAgACAAtwAgACAAIABaACAANAQ9BDAEIAABFR8EPgQgADoEPgQ9BEIEQwRABEMEASsfBEAETwQ8BD4EQwQzBD4EOwRMBD0EMARPBCAAQQQ/"+
        "BDgEQAQwBDsETAQBISEEPwQ4BEAEMAQ7BEwEIAAQBEAERQQ4BDwENQQ0BDAEAR0gACAAIAC3ACAAIAAgABMEQAQwBD0EOARGBCAAASEgACAAIAC3ACAAIAAgACMERwQw"+
        "BEEEQgQ6BD4EMgQgAAEhIAAgACAAtwAgACAAIAAUBDIEOAQ2BDUEPQQ4BDkEIAABJ1oAIAAyBCAATQBDAFMAIAAgACAAtwAgACAAIAASBDUEQARFBCAAAS8gACAAIAC3"+
        "ACAAIAAgABQEPQQ+BCAAQQQgAD8EQAQ4BD8EQwRBBDoEPgQ8BCAAARsgACAAIAC3ACAAIAAgAB4EQgQyBD4ENAQgAAENKAQwBDMEIABaACAAASEgADwEPAQgACAAIAC3"+
        "ACAAIAAgACEEOwQ+BFEEMgQgAAEdIAAgACAAtwAgACAAIAAoBDAEMwQgAFgAWQAgAAEXIAA8BDwEIAAoADcEMAQ0BDAEPQQgAAEDKQAAJR8EQAQ4BD8EQwRBBDoEIAA9"+
        "BDAEIABBBEIENQQ9BDoEQwQgAAEjIAA8BDwEIAAgACAAtwAgACAAIAAdBDAEIAA0BD0EPgQgAAEvIAA8BDwEIAAgACAAtwAgACAAIAAeBDEERQQ+BDQEIABBBEIENQQ9"+
        "BDoEOAQgAAERMgRLBDoEOwROBEcENQQ9BAEPMgQ6BDsETgRHBFEEPQQBD1IAIAAyBCAAWABZACAAARUQBDQEMAQ/BEIEOAQyBD0ESwQ5BAEbJAQ4BDoEQQQ4BEAEPgQy"+
        "BDAEPQQ9BEsEOQQBPyAAIAAgALcAIAAgACAAJwQwBEEEQgRMBCAAQAQwBDQEOARDBEEEPgQyBCAAQwQ8BDUEPQRMBEgENQQ9BDAEAR8SBDgEPQRCBD4EMgQ+BDUELAAg"+
        "AEYENQQ9BEIEQAQBIx0EMAQ6BDsEPgQ9BD0EPgQ1BCwAIAA9BDAERwQwBDsEPgQBKRIENQRABEIEOAQ6BDAEOwRMBD0EPgQ1BCwAIAA9BDAERwQwBDsEPgQBKx8EPgQg"+
        "AEIEQAQwBDUEOgRCBD4EQAQ4BDgELAAgAD0EMARHBDAEOwQ+BAEZIABYAFkAIAAyBCAATQBDAFMAIAAgACAAAQ8gACAAIAC3ACAAIAAgAAEJEAQyBEIEPgQBHxIESwQx"+
        "BEAEMAQ9BD4EIAAyBEAEQwRHBD0EQwROBAE1TwB1AHQAdwBhAHIAZAAgALcAIAAYBDcEIABGBDUEPQRCBEAEMAQgAD0EMARABEMENgRDBAEvSQBuAHcAYQByAGQAIAC3"+
        "ACAAIQQ9BDAEQARDBDYEOAQgADIEPQRDBEIEQARMBAFHJwQ1BEAEPQQ+BDIEPgQ5BCAAQAQ1BDYEOAQ8BCAAtwAgAB0EMARABDAEQQRCBDAETgRJBDgEOQQgAEgEMAQz"+
        "BCAAWABZAAFDQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgALcAIAASBEUEPgQ0BCAAPwQ+BCAANARDBDMENQQgAFIAAQcgALcAIAABA7AAAQ0SBDgEPQRC"+
        "BCAA2AABJSAAPAQ8BCAAIAAgALcAIAAgACAAIwQzBD4EOwQgADQEPgQgAAE5sAAgACAAIAC3ACAAIAAgABIESwRFBD4ENAQgAD8EPgQgADoEMARBBDAEQgQ1BDsETAQ9"+
        "BD4EOQQBPVIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUAIAAgACAAtwAgACAAIAAdBDAEOgQ7BD4EPQQgADQEPgQgAAEzsAAgACAAIAC3ACAAIAAgABwEOAQ9BDgEPAQw"+
        "BDsETAQ9BEsEOQQgAD8EQwRCBEwEIAABByAAPAQ8BAEXFAQ7BDgEPQQwBCAARQQ+BDQEMAQgAAEbIAQwBDQEOARDBEEEIAAyBDgEPQRCBDAEIAABIyAAPAQ8BCAAIAAg"+
        "ALcAIAAgACAAHQQwBDoEOwQ+BD0EIAABH7AAIAAgACAAtwAgACAAIAAQBDcEOAQ8BEMEQgQgAAEFUwAgAAAhIAA+BDEELwA8BDgEPQQgACAAIAC3ACAAIAAgAEYAIAAB"+
        "LyAAPAQ8BC8APAQ4BD0EIAAgACAAtwAgACAAIAAdBDAEIAAyBEUEPgQ0BDUEIAABDyAAPAQ8BC8APAQ4BD0EAWMiBEAEMAQ1BDoEQgQ+BEAEOARPBCAAPwRABD4EMgQ1"+
        "BEAENQQ9BDAELgAgABQEPgQ/BEMEQQQ6BDgEIAAyBD0EQwRCBEAETAQgADgEIAA9BDAEQARDBDYEQwQgAD8EPgQgAAEJIAA8BDwELgABgMcfBEAEPgQzBEAEMAQ8BDwE"+
        "PQQ+BDMEPgQgAEEEPgRFBEAEMAQ9BDUEPQQ4BE8EIAA0BDUEQgQwBDsEOAQgAD0ENQRCBC4AIAAfBD4EQQQ7BDUEIAA4BDcEPAQ1BD0ENQQ9BDgEOQQgAD8EQAQ+BDIE"+
        "NQRABEwEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA4BCAANwQwBD8EQwRBBEIEOARCBDUEIABHAGUAbgBlAHIAYQB0AGUALgABgOMfBDUEQAQ1"+
        "BDQEIAAyBEsEMgQ+BDQEPgQ8BCAAIwQfBCAAPwRABD4EMgQ1BEAETARCBDUEIAAyBCAATgBYACAAQQRKBFEEPAQgADwEMARCBDUEQAQ4BDAEOwQwBCwAIAA+BEEEQgQw"+
        "BEIEOgQ4BCwAIAA/BDUEQAQ1BEUEPgQ0BEsEIAA4BCAAQQRCBD4EOwQ6BD0EPgQyBDUEPQQ4BE8EIABBBCAANAQ1BEIEMAQ7BEwETgQsACAAPgQ/BEAEMAQyBDoEPgQ5"+
        "BCAAOAQgAD4EQQQ9BDAEQQRCBDoEPgQ5BC4AAVsfBDAEQAQwBDwENQRCBEAESwQgAFYAMQAuADEAMwAgADcEMAQ0BDAETgRCBEEETwQgADIEIABBBDAEPAQ+BDkEIAA+"+
        "BD8ENQRABDAERgQ4BDgEIABOAFgALgABIR4EMQQ9BD4EMgQ4BEIENQQgAEAEMARBBEcEUQRCBC4AAS8SBEsEMQQ1BEAEOARCBDUEIABTAFAASQBSAEEATABfAFAATwBD"+
        "AEsARQBUAC4AARUfBDAEQAQwBDwENQRCBEAESwQgAAFtIQQ9BDgEPAQ4BEIENQQgADEEOwQ+BDoEOARABD4EMgQ6BEMEIAA/BEMEQgQ4BCAAMgQgAE4AWAAsACAARwRC"+
        "BD4EMQRLBCAAOAQ3BDwENQQ9BDgEQgRMBCAAPgQ/BDUEQAQwBEYEOAROBC4AAWEfBEAEPgQyBDUEQARMBEIENQQgAEIEOAQ/BCAAPgQ/BDUEQAQwBEYEOAQ4BCAAOAQg"+
        "ADUEUQQgAEAEPgQ0BDgEQgQ1BDsETARBBDoEOAQ1BCAAMwRABEMEPwQ/BEsELgABcxIEIAA+BD8ENQRABDAERgQ4BDgEIAA+BEIEQQRDBEIEQQRCBDIEQwQ1BEIEIABQ"+
        "AG8AcwB0AFQAbwBvAGwAUABhAHQAaABFAHgAaQB0ACAAUQBNAF8AUwBQAEkAUgBBAEwAXwBQAEwAQQBOAEEAUgAuAAERRwBlAG4AZQByAGEAdABlAAA1TgBYACAAPQQ1"+
        "BCAAPwQ+BDQEQgQyBDUEQAQ0BDgEOwQgAD8ENQRABDUEQQRHBFEEQgQuAAEfJwRCBDUEPQQ4BDUEIAA0BDIEOAQ2BDUEPQQ4BDkEASUfBEAEPgQyBDUEQAQ6BDAEIAA3"+
        "BDAEMgQ1BEAESAQ1BD0EMAQBVx4EQgQ6BDAEQgQgAD0ENQQgAD8EPgQ0BEIEMgQ1BEAENgQ0BFEEPQQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA0BDUEQAQ1BDIEPgQg"+
        "AEMAQQBNAC4AAScYBDcEPAQ1BD0ENQQ9BDgETwQgAD4EQgQ8BDUEPQQ1BD0ESwQuAAFDHwRABD4EMgQ1BEAETARCBDUEIABABDUENwRDBDsETARCBDAEQgQgAD4EQgQ8"+
        "BDUEPQRLBCAAMgQgAEMAQQBNAC4AASEfBEAEPgQyBDUEQAQ6BDAEIABDBEEEOwQ+BDIEOAQ5BAEbUQBNAF8AUwBQAF8AVgBFAFIAUwBJAE8ATgAADVEATQBfAFMAUABf"+
        "AAAnHwRABD4EMgQ1BEAETARCBDUEIAA/BDAEQAQwBDwENQRCBEAEIAABD1YARQBSAFMASQBPAE4AAIClEgRLBDQENQQ7BDgEQgQ1BCAAUwBQAEkAUgBBAEwAXwBQAE8A"+
        "QwBLAEUAVAAgADIEIAA9BDAEMgQ4BDMEMARCBD4EQAQ1BCAAOAQgADcEMAQ/BEMEQQRCBDgEQgQ1BCAATgBYAF8AUwBwAGkAcgBhAGwAXwBQAG8AYwBrAGUAdAAuAGMA"+
        "cwAgADQEOwRPBCAAPQQwBEEEQgRABD4EOQQ6BDgELgABCU0ATwBEAEUAAAtFAE4AVABSAFkAAAtDAEwASQBNAEIAAAtGAEkAWABFAEQAAA1GAEkATgBJAFMASAAAB1AA"+
        "QwBUAAAJUwBUAEUAUAAAC0QARQBQAFQASAAABUQAWgAADUIATwBUAFQATwBNAAAJUwBJAEQARQAACUYARQBFAEQAAA1QAEwAVQBOAEcARQAACVMAQQBGAEUAAAtCAEwA"+
        "RQBOAEQAAAtBAE4ARwBMAEUAAANSAAAHUgBVAE4AAAVBAFoAAA1NAEEATgBVAEEATAAAA1gAAANZAAAVTwBWAEUAUgBSAEkARABFAF8AWgAAC0YATABPAE8AUgAABQ0A"+
        "CgAAAwoAAA0UBD0EPgQgAFoAIAABHyAAIAAgALcAIAAgACAAEgRFBD4ENAQgAFgAWQAgAAEVEwQ1BD4EPAQ1BEIEQAQ4BE8EIAABFT0ENQQgADIESwQxBEAEMAQ9BDAE"+
        "ARsgACAAIAC3ACAAIAAgACQEQAQ1BDcEMAQgAAEREwQ7BEMEMQQ4BD0EMAQgAAEbIAAgACAAtwAgACAAIAAoBDAEMwQgAFoAIAABFSAAIAAgALcAIAAgACAAWABZACAA"+
        "AQclACAARAAAEyAAIAAgALcAIAAgACAAUgAgAAEREgQ4BD0EQgQ+BDIEPgQ1BAETHQQwBDoEOwQ+BD0EPQQ+BDUEARkSBDUEQARCBDgEOgQwBDsETAQ9BD4ENQQBHyAA"+
        "IAAgALcAIAAgACAAUgAgADIEOAQ9BEIEMAQgAAEZIAAgACAAtwAgACAAIAAjBDMEPgQ7BCAAARsgACAAIAC3ACAAIAAgABQEOwQ4BD0EMAQgAAEdIAAgACAAtwAgACAA"+
        "IAAQBDcEOAQ8BEMEQgQgAAE7HQQwBEEEQgRABD4EOQRCBDUEIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUACAAMgQgAE4AWAAuAAEdMAAuACMAIwAjACMAIwAjACMA"+
        "IwAjACMAIwAjAABHHQQwBDcEPQQwBEcETARCBDUEIAAzBEAEQwQ/BD8ESwQgADQEOwRPBCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAEzHQQwBDcEPQQwBEcE"+
        "TARCBDUEIAA6BD4EPQRGBDUEMgRDBE4EIABEBEAENQQ3BEMELgABQx0ENQQgAEMENAQwBDsEPgRBBEwEIABBBD4ENwQ0BDAEQgRMBCAATQQ7BDUEPAQ1BD0EQgRLBCAA"+
        "PgQ6BD0EMAQuAAEJRQBEAEkAVAAAKx4ESAQ4BDEEOgQwBCAATQQ7BDUEPAQ1BD0EQgQwBCAAPgQ6BD0EMAQgAAENUwBUAEEAVABJAEMAAA1CAFUAVABUAE8ATgAAEUMA"+
        "TwBNAEIATwBCAE8AWAAALRIESwQxBDUEQAQ4BEIENQQgADMEQARDBD8EPwRDBCAAQQQgAE0AQwBTACYgAQPYAAEHIAAgACAAADsdBDUEIAA+BD8EQAQ1BDQENQQ7BFEE"+
        "PQQgAEAEMAQxBD4ERwQ4BDkEIAA8BD4EPQQ4BEIEPgRABC4AARFTAGUAZwBvAGUAIABVAEkAAB0aBD4EPwQ4BEAEPgQyBDAEQgRMBCAAMgRBBFEEAQ8XBDAEOgRABEsE"+
        "QgRMBAEtEwQ1BD4EPAQ1BEIEQAQ4BE8EIAA4BCAAOAQ9BEEEQgRABEMEPAQ1BD0EQgQBFRQEPQQ+BCAAWgAsACAATQBDAFMAASdGAGwAbwBvAHIAIAC3ACAAWgAgADQE"+
        "PQQwBCAAMgQgAE0AQwBTAAEdEgQ1BEAERQQgAD8EPgQgAEIEPgRHBDoENQQmIAETHwRABD4EMwRABDAEPAQ8BDAEAQscBDUEQgQ+BDQEAR8TBDUEPgQ8BDUEQgRABDgE"+
        "TwQgALcAIABNAEMAUwABCyQEQAQ1BDcEMAQBG1MAcABpAHIAYQBsACAAUABvAGMAawBlAHQAACtDAHUAdAAgAFAAYQB0AHQAZQByAG4AIAC3ACAAQQQ/BDgEQAQwBDsE"+
        "TAQBKVMAcABpAHIAYQBsACAAUABvAGMAawBlAHQAIAC3ACAAEAQyBEIEPgQBHRoEQARDBDMEIAC3ACAAEARABEUEOAQ8BDUENAQBLxoEMgQwBDQEQAQwBEIEIAAvACAA"+
        "PwRABE8EPAQ+BEMEMwQ+BDsETAQ9BDgEOgQBLx8EPgQgADoEPgQ9BEIEQwRABEMEIABBBCAAPgRBBEIEQAQ+BDIEOgQwBDwEOAQBGSQEQAQ1BDcENQRABD4EMgQwBD0E"+
        "OAQ1BAENKAQwBDMEIABYAFkAAQUyADUAAA8VBDQEOAQ9BDgERgRLBAEFPAQ8BAEXEwQ7BEMEMQQ4BD0EMAQsACAAPAQ8BAETKAQwBDMEIABaACwAIAA8BDwEAQMxAAAV"+
        "UgAgADIEIABYAFkALAAgADwEPAQBAzMAABUhBDoEQARDBDMEOwQ1BD0EOARPBAEVEAQ0BDAEPwRCBDgEMgQ9BEsENQQBGyQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDUE"+
        "AScXBDAENwQ+BEAEIAA9BDAENAQgAEIENQQ7BD4EPAQsACAAPAQ8BAEFMQAwAAAVIQRCBDUEPQQ6BDAELAAgADwEPAQBAzAAAA8UBD0EPgQsACAAPAQ8BAEpHgQxBEUE"+
        "PgQ0BCAAQQRCBDUEPQQ6BDgEIAAyBCAAOgQ+BD0ERgQ1BAEjEgRABDUENwQwBD0EOAQ1BCAAOAQgAEAENQQ2BDgEPARLBAEZIgQ4BD8EIAAyBEAENQQ3BDAEPQQ4BE8E"+
        "ASUdBDAEOgQ7BD4EPQQ9BD4ENQQgALcAIAA3BDgEMwQ3BDAEMwQBGVgAWQAgADIEIABNAEMAUwAsACAAPAQ8BAEXIgQ+BEcEOgQwBCAAMgQgAE4AWAAmIAEXUgAgADIE"+
        "OAQ9BEIEMAQsACAAPAQ8BAEDMgAAEx0EMAQ6BDsEPgQ9BCwAIACwAAETFAQ7BDgEPQQwBCwAIAA8BDwEAQM2AAATEAQ3BDgEPARDBEIELAAgALAAARNTACwAIAA+BDEE"+
        "LwA8BDgEPQQBE0YALAAgADwEPAQvADwEOAQ9BAEfRgAgADIERQQ+BDQEMAQsACAAPAQ8BC8APAQ4BD0EAR8iBEAEMAQ1BDoEQgQ+BEAEOARPBCAAMgQgAFgAWQABdSEE"+
        "OAQ9BDgEOQQgABQgIAA/BEMEQgRMBCAARgQ1BD0EQgRABDAEIAAgACAAIAAgACAAtwAgACAAIAAgACAAIAAeBEAEMAQ9BDYENQQyBEsEOQQgABQgIAAyBEUEPgQ0BCAA"+
        "OAQgAD4EQQRCBDAEQgQ+BDoEAYCBEgQgAD4EOgQ9BDUEIABOAFgAIAA+BEEEQgQwBDIETARCBDUEIABGAG8AbABsAG8AdwAgAFAAYQByAHQAIAA4BCAARgBsAG8AbwBy"+
        "ACAATwBuAGwAeQAuACAAKAQwBDMEIAA3BDAENAQwBFEEQgRBBE8EIAA3BDQENQRBBEwELgABDR4EQgRHBFEEQgQmIAEVIAQwBEEEQQRHBDgEQgQwBEIETAQBFx8ENQRA"+
        "BDUEQQRHBDgEQgQwBEIETAQBIx8EPgRBBEIEQAQ+BDgEQgRMBCAAQQQ/BDgEQAQwBDsETAQBEyEEPgRFBEAEMAQ9BDgEQgRMBAENHgRCBDwENQQ9BDAEAR8dBDAERwQw"+
        "BDsEPgQgADIEQAQ1BDcEMAQ9BDgETwQBFyYENQQ9BEIEQAQgADIEOAQ9BEIEMAQBDSAAtwAgAE0AQwBTAAEPIAC3ACAAEAQyBEIEPgQBExoEPgQ9BEIEQwRABD4EMgQg"+
        "AAEhIAAgACAAtwAgACAAIABaACAAMwRABDAEPQQ4BEYEIAABLSAEMAQ3BD0ESwQ1BCAAQQQ/BD4EQQQ+BDEESwQgADcEMAQ0BDAEPQQ4BE8EASEfBDsEPgRBBDoEPgRB"+
        "BEIETAQgADcEMAQ0BDAEPQQwBAEbEAQyBEIEPgQ/BDsEPgRBBDoEPgRBBEIETAQBSRIESwRBBD4EQgRDBCAANAQ9BDAEIAA3BDAENAQwBFEEQgQgAEYAbABvAG8AcgAg"+
        "ADIEIAA+BD8ENQRABDAERgQ4BDgELgAgAAFrqwAUBD0EPgQgAFoAuwAgAD8EPgQgAEMEPAQ+BDsERwQwBD0EOAROBCAAQQQ+BDIEPwQwBDQEMAQ1BEIEIABBBCAAPwQ7"+
        "BD4EQQQ6BD4EQQRCBEwETgQgADoEPgQ9BEIEQwRABDAELgAgAAGAuSMEOgQwBDYEOARCBDUEIAA+BDEENQQgADoEPgQ+BEAENAQ4BD0EMARCBEsEIAAyBEUEPgQ0BDAE"+
        "IAAyBCAATQBDAFMAIAA4BDsEOAQgAD4EQQRCBDAEMgRMBEIENQQgAD4EMQQ1BCAAPwRDBEEEQgRLBDwEOAQuACAAEAQ3BDgEPARDBEIEIAA+BEIEQQRHBDgEQgRLBDIE"+
        "MAQ1BEIEQQRPBCAAPgRCBCAAKwBYACAATQBDAFMALgABgRsUBDsETwQgAD8EOwQ+BEEEOgQ+BDMEPgQgADQEPQQwBCAAOAQgADIENQRABEIEOAQ6BDAEOwRMBD0ESwRF"+
        "BCAAQQRCBDUEPQQ+BDoELgAgABIEQQQ1BCAAMgQ9BEMEQgRABDUEPQQ9BDgENQQgADMEQAQwBD0EOARGBEsEIAA4BEEEOgQ7BE4ERwQwBE4EQgRBBE8ELgAgAB8ENQRA"+
        "BDUENAQgADIESwQyBD4ENAQ+BDwEIAAjBB8EIAA/BEAEPgQyBDUEQARMBEIENQQgADcEMAQzBD4EQgQ+BDIEOgRDBCwAIAA4BD0EQQRCBEAEQwQ8BDUEPQRCBCAAOAQg"+
        "AD4EQQQ9BDAEQQRCBDoEQwQgADIEIABOAFgALgABIRcEMAQ/BD4EOwQ9BDgEQgQ1BCAAPwQ+BDsENQQgAKsAAQW7AC4AAVEhBD0EMARHBDAEOwQwBCAAMgRLBDEENQRA"+
        "BDgEQgQ1BCAAMwRABEMEPwQ/BEMEIAAzBDUEPgQ8BDUEQgRABDgEOAQgAEEEIABNAEMAUwAuAAELFAQ9BD4EIABaAAEhHwRABD4EMgQ1BEAETARCBDUEIABaACAANAQ9"+
        "BDAELgABDxMEOwRDBDEEOAQ9BDAEAQsoBDAEMwQgAFoAAQsXBDAENwQ+BEAEARdSACAAPwQ1BEAENQRFBD4ENAQ+BDIEAQ0hBEIENQQ9BDoEMAQBBxQEPQQ+BAEPUgAg"+
        "ADIEOAQ9BEIEMAQBDR0EMAQ6BDsEPgQ9BAELFAQ7BDgEPQQwBAENEAQ3BDgEPARDBEIEAQ8eBDEEPgRABD4EQgRLBAENHwQ+BDQEMARHBDAEARkfBD4ENAQwBEcEMAQg"+
        "ADIERQQ+BDQEMAQBD1gAIAAyBEUEPgQ0BDAEAQ9ZACAAMgRFBD4ENAQwBAFDHwRABD4EMgQ1BEAETARCBDUEIAA6BD4EPgRABDQEOAQ9BDAEQgRLBCAAMgRFBD4ENAQw"+
        "BCAAWAAgADgEIABZAC4AASUgBDAEQQRHBFEEQgQgAEIEQAQwBDUEOgRCBD4EQAQ4BDgEJiABLR8EPgQgADoEPgQ9BEIEQwRABEMEIAC3ACAAQwRHBDAEQQRCBDoEPgQy"+
        "BCAAARsgACAAIAC3ACAAIAAgACEEOwQ+BFEEMgQgAAEVEgRFBD4ENAQgAFgAWQAgACAAIAABGyAAIAAgALcAIAAgACAAFAQ9BD4EIABaACAAAQ8oBDAEMwQgAFgAWQAg"+
        "AAEZIAA8BDwEIAAgACAAIAC3ACAAIAAgACAAARMgADQEMgQ4BDYENQQ9BDgEOQQBex4EQQQ1BDIEPgQ5BCAAMgRFBD4ENAQgAEIEQAQ1BDEEQwQ1BEIEIAA/BD4ENARF"+
        "BD4ENARPBEkENQQ5BCAARARABDUENwRLBCAAOAQ7BDgEIAAzBD4EQgQ+BDIEPgQzBD4EIAA+BEIEMgQ1BEAEQQRCBDgETwQuACAAATUnBDAEQQRCBEwEIABABDAENAQ4"+
        "BEMEQQQ+BDIEIABDBDwENQQ9BEwESAQ1BD0EMAQuACAAAT0oBDAEMwQgAD4EMwRABDAEPQQ4BEcENQQ9BCAANAQ7BE8EIAA/BDUEQAQ1BDoEQARLBEIEOARPBC4AIAAB"+
        "PxIEPgQ3BDwEPgQ2BDUEPQQgAD4EQQRCBDAEQgQ+BDoEIAAyBDQEPgQ7BEwEIABBBEIENQQ9BDoEOAQuACAAAVUhBD4ERQRABDAEPQQ4BEIENQQgAD8EMARABDAEPAQ1"+
        "BEIEQARLBCAAOAQgADIESwQ/BD4EOwQ9BDgEQgQ1BCAARwBlAG4AZQByAGEAdABlAC4AIAABcR8EQAQ+BDIENQRABEwEQgQ1BCAAMgQgAE4AWAAgAEEESgRRBDwEIAA8"+
        "BDAEQgQ1BEAEOAQwBDsEMAQgADgEIAA+BEIEQQRDBEIEQQRCBDIEOAQ1BCAAQQRCBD4EOwQ6BD0EPgQyBDUEPQQ4BDkELgABQx0ENQQgAEMENAQwBDsEPgRBBEwEIAA+"+
        "BEIEPgQxBEAEMAQ3BDgEQgRMBCAAQgRABDAENQQ6BEIEPgRABDgETgQuAAFJHwRABD4EMgQ1BEAETARCBDUEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAg"+
        "ADIEIAA+BD8ENQRABDAERgQ4BDgEAR0gABQgIAAUBDgEMAQzBD0EPgRBBEIEOAQ6BDAEATUfBEAEPgQyBDUEQARMBEIENQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQBy"+
        "AGkAZQBzAC4AATkfBEAEPgQyBDUEQAQ6BDAEIAA/BDAEQAQwBDwENQRCBEAEPgQyBCAAOAQgAEAEMARBBEcEUQRCBAE/HgQ6BD0EPgQgAFcAaQBuAGQAbwB3AHMAIAA9"+
        "BDUEIAA+BEIEOgRABEsEOwQ+BEEETAQuACAAGgQ+BDQEIAABPx0ENQQgAEMENAQwBDsEPgRBBEwEIAA/BD4EOgQwBDcEMARCBEwEIAA/BEMEQgRMBCAAMgQgAE4AWAAu"+
        "ACAAAS8jBDoEMAQ2BDgEQgQ1BCAAPQQwBEcEMAQ7BD4EIAAyBEAENQQ3BDAEPQQ4BE8EAUEjBDoEMAQ2BDgEQgQ1BCAARgQ1BD0EQgRABCAAMgQ4BD0EQgQ+BDIEPgQz"+
        "BD4EIAAyBEAENQQ3BDAEPQQ4BE8EAVMjBDoEMAQ2BDgEQgQ1BCAAQgQ+BEcEOgRDBCAAPQQwBCAAMgQ1BEAERQQ9BDUEPAQgAEMEQAQ+BDIEPQQ1BCAANwQwBDMEPgRC"+
        "BD4EMgQ6BDgEAVMSBDUEQARFBCAANAQ+BDsENgQ1BD0EIAA9BDAERQQ+BDQEOARCBEwEQQRPBCAAMgRLBEgENQQgADQEPQQwBCAAPwQ+BCAAWgAgAE0AQwBTAC4AAREw"+
        "AC4AIwAjACMAIwAjACMAABcSBEsEMQQ+BEAEIAAyBEUEPgQ0BDAEARcSBEsEMQQ+BEAEIAAyBDUEQARFBDAEARkgABQgIAAgBDUENwRDBDsETARCBDAEQgQBEyAAFCAg"+
        "AB4ESAQ4BDEEOgQwBAEPGgQ+BDQEIABOAFgAIAABLRIESwQxBD4EQAQgADIEIABOAFgAIAA3BDAEPQRPBEIELgAgABoEPgQ0BCAAAV1OAFgAIAA9BDUEIAA/BD4ENARC"+
        "BDIENQRABDQEOAQ7BCAAQQQ9BE8EQgQ4BDUEIAAxBDsEPgQ6BDgEQAQ+BDIEOgQ4BCAAOAQ9BEIENQRABEQENQQ5BEEEMAQuAAEHIAAUICAAAREgABQgIAAiBD4ERwQ6"+
        "BDAEAWUeBEIEOgRABD4EOQRCBDUEIAA8BDgEOwQ7BDgEPAQ1BEIEQAQ+BDIEQwROBCAAQwBBAE0ALQA0BDUEQgQwBDsETAQgADIEIABNAGEAbgB1AGYAYQBjAHQAdQBy"+
        "AGkAbgBnAC4AAUUdBDUEQgQgADAEOgRCBDgEMgQ9BD4EOQQgAD4EPwQ1BEAEMARGBDgEOAQgAFAATABBAE4AQQBSAF8ATQBJAEwATAAuAAFlHQQ1BCAAPQQwBDkENAQ1"+
        "BD0EIAA/BEAEOAQ3BD0EMAQ6BCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuACAAHwRABD4EMgQ1BEAETARCBDUEIABIBDAEMQQ7BD4EPQQuAAFhUwBwAGkAcgBh"+
        "AGwAIABQAG8AYwBrAGUAdAAgAHwAIABMAGUAZwBhAGMAeQAgAHAAYQByAGEAbQBlAHQAZQByAHMAIABWADEALgAwADQALQBWADEALgAwADUAIAB8ACAAAS1TAHAAaQBy"+
        "AGEAbAAgAFAAbwBjAGsAZQB0ACAAVgAxAC4AMQAzACAAfAAgAAAdIAB8ACAAUwB0AGEAbgBkAGEAcgBkACAAWABZAAAjIAB8ACAAUAByAG8AZwByAGUAcwBzAGkAdgBl"+
        "ACAAWABZAAAXIAB8ACAATwBwAGUAbgAgAEEAcgBjAAAVIAB8ACAATABhAHkAZQByAHMAIAAAEyAAfAAgAE0AbwB2AGUAcwAgAABzUwBQAEkAUgBBAEwAXwBQAE8AQwBL"+
        "AEUAVAAuACAAIAQwBEEERwRRBEIEIAA9BDUEIAA/BD4ENARCBDIENQRABDYENARRBD0ELgAgABIESwQyBD4ENAQ4BEIETAQgACMEHwQgAD0ENQQ7BEwENwRPBC4AAYDZ"+
        "IAAUBDIEOAQ2BDUEPQQ4BDkEIAA9BDUEQgQuACAAGARBBD8EQAQwBDIETARCBDUEIAA/BDAEQAQwBDwENQRCBEAESwQgADgEIAA/BD4EMgRCBD4EQAQ4BEIENQQgAEcA"+
        "ZQBuAGUAcgBhAHQAZQAuACAAIQRCBDAEQgRDBEEEIABSAGUAcABvAHMAdAAgADwEPgQ2BDUEQgQgAEEEPgRFBEAEMAQ9BE8EQgRMBEEETwQgADgEIAA0BDsETwQgAD8E"+
        "QwRBBEIEPgQzBD4EIAA/BEMEQgQ4BC4AATUgAB0ENQQgAEMENAQwBDsEPgRBBEwEIAA+BEcEOARBBEIEOARCBEwEIAA/BEMEQgRMBC4AAVMdBEMENgQ9BDAEIAA+BD8E"+
        "NQRABDAERgQ4BE8EIABRAE0AXwBTAFAASQBSAEEATAAgAJIhIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUAC4AAU0UBDsETwQgAD8EMARABDAEPAQ1BEIEQAQ+BDIE"+
        "IAA+BEIEOgRABD4EOQRCBDUEIAA+BD8ENQRABDAERgQ4BE4EIAAyBCAATgBYAC4AAYCzUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuACAAHwRABD4EMgQ1BEAETARC"+
        "BDUEIABBBEIEMARCBEMEQQQgAD4EPwQ1BEAEMARGBDgEOAQuACAAHwRABDgEIABSAGUAZwBlAG4AIABBBEIEMARABEsEOQQgAD8EQwRCBEwEIAA9BDUEPwRABDgEMwQ+"+
        "BDQENQQ9BCAANAQ7BE8EIAAyBEsEMgQ+BDQEMAQgACMEHwQuAAFPIQQ/BDgEQAQwBDsETAQ9BDAETwQgAD4EMQRABDAEMQQ+BEIEOgQwBCAAOgQwBEAEPAQwBD0EMAQg"+
        "ABQgIABWADEALgAxADMAIAAUICAAATlZAG4AawBnAFEARgBSAHYAYgBuAGwAZgBSAG0AOQA0AGUASABnAGcASwBGAFIASABLAFEAPQA9AAAW6pFuKUwYRqFUU5QCagF1"+
        "AAi3elxWGTTgiQIGDQUgAgENDQgAAhEIEQgRCAcAAhEIEQgNAyAADQQgABEIBSABDREIBQABEQgNAyAADgMoAA0CBgIDIAABAgYIAwYSHAMgAAIDBhIMBwYVEREBEQgD"+
        "IAAIAygAAgMoAAgDBhEIByACAREIEQgGIAICERQNBAYdERQDBhIYBSABAREICSABARUSFQERFAggAwEdERQICAYgAg0RCA0FIAECEQgHIAMCERQNDQggAwIRCBEIDQsG"+
        "FRIVARUSFQERCA0gAQEVEhUBFRIVAREICSABARUSFQERCAkAAQ0VEhUBEQgIIAMBEQgRCAgMIAMBEQgNFRIZAREIAwYdDQMGHQgHIAMBEhgNDQUgAREICAkgAxEIEQgN"+
        "EQgGIAIIEQgNDSADFRIVAREIEQgRCA0MAAMBFRIdAggSKAgIBiACEQgIDQ4gAhUSFQEVEhUBEQgNAgwgAxUSFQERCBIYDQ0EIAEBCAgYLURU+yEZQAMGEhAHBhUSFQER"+
        "IAMGEiQHIAIBEhwSEAgAAhEIEQgRIAsgAwISDBARIBARCAogAwIRCBEgEBEICgADEQgRCBEIESADBhEgBiACAREIDQcgAgIRCBEgCSABFRIVAREUDQUgAg0NDQYgAw0N"+
        "DQ0GIAIRCA0NDiABFRIVAREIFRIVAREICiACARUSFQERCAINAAMIFRIVAREIEQgQDQ8AAhUSFQERCBUSFQERCAgVIAMVEhUBEQgVEhUBEQgVEhUBEQgNBCgAEQgDBhIh"+
        "AwYSJQ4AAxUSFQESMBIpES0SMQIGDoJ0EgQgAFMAcABlAGMAaQBmAHkAIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADIESwQxBDUEQAQ4BEIENQQgADIE"+
        "NQRABEUEPQQ4BDUEIAA6BEAEPgQ8BDoEOAQgADoEMARABDwEMAQ9BDAEIAA4BCAAPgRBBEIEQAQ+BDIEOgQ+BDIEIAA4BDsEOAQgADMEQAQwBD0ETAQgADQEPQQwBCAA"+
        "QQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBE4EIAAzBEAEMAQ9BDgERgQgAD0EMAQgADIESwRBBD4EQgQ1BCAAMgQ1BEAERQQwBC4AIAAUBDsETwQgADIEPQQ1BEgEPQQ1BDkE"+
        "IAA6BEAEPgQ8BDoEOAQgADwEPgQ2BD0EPgQgAD4EQQRCBDAEMgQ4BEIETAQgAFQAbwBvAGwAIABTAGkAZABlACAAPQAgAEkAbgBzAGkAZABlAC4AIAASBD0EQwRCBEAE"+
        "NQQ9BD0EOAQ1BCAAOgQ+BD0EQgRDBEAESwQgADgEQQQ6BDsETgRHBDAETgRCBEEETwQuACAAFAQ7BE8EIAAyBEUEPgQ0BDAEIABHBDUEQAQ1BDcEIAAzBD4EQgQ+BDIE"+
        "PgQ1BCAAPgRCBDIENQRABEEEQgQ4BDUEIABDBDoEMAQ2BDgEQgQ1BCAANQQzBD4EIAA+BEIENAQ1BDsETAQ9BD4EIAAyBCAAQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEA"+
        "cgBpAGUAcwAuACAAFAQ9BD4EIABDBDoEMAQ2BDgEQgQ1BCAARwQ1BEAENQQ3BCAAUwBwAGUAYwBpAGYAeQAgAEYAbABvAG8AcgAuAAMGETUDBhE5BwACDRE5ETkIAAIR"+
        "ORE5ETkGIAERORE1BiABEQgRNQUgAQ0RNQcgAhE1EQgNCAACEiUSPRIhCAACEjQSPRIhBCAAEjQEAAECDQogAhUREQENEUUIBSABARIxDQABARUSFQEVEhUBEQgGIAES"+
        "HBIxFyAFAR0YFRIVARUSFQERCBUSSQERTQICJHEAbQBfAHMAcABpAHIAYQBsAF8AcwBlAHQAdABpAG4AZwBzAIMqRQBWAEUATgBUACAAcQBtAF8AcwBwAGkAcgBhAGwA"+
        "XwBzAGUAdAB0AGkAbgBnAHMACgB7AAoAIAAgACAAVQBJAF8ATABBAEIARQBMACAAIgBTAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0ACIACgAgACAAIABQAEEAUgBBAE0A"+
        "IABjAG8AbQBtAGEAbgBkAF8AcwB0AGEAdAB1AHMACgAgACAAIAB7AAoAIAAgACAAIAAgACAAVABZAFAARQAgAG8ACgAgACAAIAAgACAAIABEAEUARgBWAEEATAAgACIA"+
        "SQBuAGEAYwB0AGkAdgBlACIACgAgACAAIAAgACAAIABPAFAAVABJAE8ATgBTACAAIgBBAGMAdABpAHYAZQAiACwAIgBJAG4AYQBjAHQAaQB2AGUAIgAsACIAVQBzAGUA"+
        "cgAgAEQAZQBmAGkAbgBlAGQAIgAKACAAIAAgACAAIAAgAFUASQBfAEwAQQBCAEUATAAgACIAUwB0AGEAdAB1AHMAIgAKACAAIAAgAH0ACgAgACAAIABQAEEAUgBBAE0A"+
        "IABwAHIAbwBnAHIAZQBzAHMAaQB2AGUAXwB4AHkACgAgACAAIAB7AAoAIAAgACAAIAAgACAAVABZAFAARQAgAGIACgAgACAAIAAgACAAIABEAEUARgBWAEEATAAgACIA"+
        "RgBBAEwAUwBFACIACgAgACAAIAAgACAAIABVAEkAXwBMAEEAQgBFAEwAIAAiAFAAcgBvAGcAcgBlAHMAcwBpAHYAZQAgAFMAdABlAHAAbwB2AGUAcgAiAAoAIAAgACAA"+
        "fQAKACAAIAAgAFAAQQBSAEEATQAgAGwAaQBuAGUAYQByAF8AaABlAGwAaQB4AAoAIAAgACAAewAKACAAIAAgACAAIAAgAFQAWQBQAEUAIABiAAoAIAAgACAAIAAgACAA"+
        "RABFAEYAVgBBAEwAIAAiAEYAQQBMAFMARQAiAAoAIAAgACAAIAAgACAAVQBJAF8ATABBAEIARQBMACAAIgBMAGkAbgBlAGEAcgBpAHoAZQAgAEgAZQBsAGkAeAAiAAoA"+
        "IAAgACAAfQAKAH0ABQABARJRBQABARJVCQADARJREjESEAcAAw0SWQ0OCAAEDRJdDQ0OCQADARJhEhASMQsABBIMEmUSEBIMAgcAAg0SaRI0CQADARJtEhASNAkAAwES"+
        "cRIQEjQJAAMBEkQSMRIcAwYRdQogBQERIA0NEXUCCPyp8dJNYlA/AwYSPQMGEnkDBhI0AwYSLAcGFRIVARJABgACDRJ5CAUAAQISeQcAAgESeRIQCSAEAREIDQ0RdQwg"+
        "AxUSFQERCA0NEA0JAAMRCBEIEQgNCyAGAREIEQgIDQ0NByADARIMDQ0GBhUREQENBQABAhIxBQABCBIxCAACEkQSPRIxBgABHQ0RNQQgAQEYBgACARJ9DQYAAQIRgIEG"+
        "AAIBEn0CBQABARIxBCABDgIHIAISMRIxAgxRAE0AXwBTAFAAXwAGAAINEjEOBwADCBIxDggIAAISSBIxEnkUdQBzAGUAcgAzADIALgBkAGwAbAASZwBkAGkAMwAyAC4A"+
        "ZABsAGwAAgYJBIAAyIACBhgJAAUYGBgYElAYBQACAhgYDwAMGAkODgkICAgIGBgYGAUAAgIYDggAAwgYEoCFCAcABBgYCRgYBwAEGBgJGA4FAAICGAIGAAMCGBgCBAAB"+
        "AhgFAAIYGAkHAAICGBARYAkABAIQEVgJAgkKAAcCGBgICAgICQgAAwgYEBFYGAoABQgYDggQEVgJBAABGBgFAAIIGBgFAAIIGAgRAA4YCAgICAgJCQkJCQkJCQ4EAAEY"+
        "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"+
        "MAAuADAALgAwAC4AMAAAAEAAEAABAEkAbgB0AGUAcgBuAGEAbABOAGEAbQBlAAAAUQBNAFMAcABpAHIAYQBsADEAMQAzAC4AZABsAGwAAAAoAAIAAQBMAGUAZwBhAGwA"+
        "QwBvAHAAeQByAGkAZwBoAHQAAAAgAAAASAAQAAEATwByAGkAZwBpAG4AYQBsAEYAaQBsAGUAbgBhAG0AZQAAAFEATQBTAHAAaQByAGEAbAAxADEAMwAuAGQAbABsAAAA"+
        "NAAIAAEAUAByAG8AZAB1AGMAdABWAGUAcgBzAGkAbwBuAAAAMAAuADAALgAwAC4AMAAAADgACAABAEEAcwBzAGUAbQBiAGwAeQAgAFYAZQByAHMAaQBvAG4AAAAwAC4A"+
        "MAAuADAALgAwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAgAMAAAA4D8AAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
}
#endif
