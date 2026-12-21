// NX_Spiral_Pocket — Спиральная обработка карманов · V1.15
// SCRIPT_VERSION: V1.15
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
    public double Intol=.001,Outtol=.001;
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
        bool flush=concentric&&!C.Pick.HasValue&&!C.ArcCenterStart&&
            (Math.Abs((LeadFrom-home).Len-(C.FreeRadius-C.StartGap))<1e-8||
             FitAtRim(home,ref target,ref center,angle,r));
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
    // Parameter t is measured in turns of the outward construction. Inward
    // runs the same native line/arc records in reverse after the wall pass.
    sealed class RoundFit {
        SPPlan plan;
        SPV origin,firstDirection;
        double step,r0,width,lead,end,blend,phase,eps;
        int dir,work;
        public RoundFit(SPPlan owner,double initial,double span,double start,double stop,double ease,double angle){
            plan=owner;origin=owner.S.O;dir=owner.sense;
            step=owner.C.Step;r0=initial;width=span;lead=start;end=stop;blend=ease;phase=angle;
            eps=Math.Min(Math.Min(owner.C.Intol,owner.C.Outtol)*.95,Math.Min(.03,step*.05));
        }
        // The direction is analytic, including the eased start at the hole
        // and the eased end tangent to the final circular wall pass.
        SPV At(double t,out SPV tangent){
            double b=Math.Max(0,t-end+blend);
            double progress=t<2*lead?t*t/(4*lead):t-lead-b*b/(2*blend);
            double rate=t<2*lead?t/(2*lead):Math.Max(0,1-b/blend);
            double d=t==end?width:plan.Travel(progress,step,width);
            double r=r0+d,dr=step*rate;
            if(plan.C.Progressive){
                double a=plan.C.D*.5,x=plan.C.Inward?width-d:d;
                dr*=(x+.25*a)/(x+1.25*a);
            }
            SPV u=SPV.Ray(phase+dir*Tau*(t-end));
            tangent=(u*dr+u.Left()*(dir*Tau*r)).Unit();
            return origin+u*r;
        }
        SPV Sample(double t){SPV ignored;return At(t,out ignored);}
        // For the chord between two reference samples the interpolation
        // error is at most max|P''| * dt^2/8. Use the entire chord's radial
        // range, not only its endpoints. The two half-plane tests restrict
        // projections to the finite circular arc rather than the full circle.
        double Acceleration(double t0,double t1,double maxRadius){
            double curvature=plan.C.Progressive?step*step/(plan.C.D*.5):0;
            if(t0<2*lead)curvature+=step/(2*lead);
            if(t1>end-blend)curvature+=step/blend;
            return Tau*Tau*maxRadius+2*Tau*step+curvature;
        }
        bool Within(double t0,double t1,SPV first,SPCut arc){
            SPV a=first-arc.C,b=arc.P-arc.C;
            double r=a.Len;
            double accel=Acceleration(t0,t1,(Sample(t1)-origin).Len);
            double count=Math.Ceiling((t1-t0)*Math.Sqrt(accel/(2*eps)));
            if(!(count>=0&&count<1000000))return false;
            int n=Math.Max(2,(int)count);
            double dt=(t1-t0)/n,band=eps-accel*dt*dt/8-1e-9;
            if(band<=0)return false;
            double lo=Math.Max(0,r-band),hi=r+band;
            SPV prev=new SPV();
            for(int i=0;i<=n;i++){
                if(++work>12000000)throw new Exception("Слишком много проверок спирали. Проверьте допуски и шаг XY.");
                SPV v=Sample(i==n?t1:t0+dt*i)-arc.C;
                if(v.Len2>hi*hi||v.Len2<lo*lo||
                   dir*a.Cross(v)<-1e-9*r||dir*v.Cross(b)<-1e-9*r)return false;
                if(i>0){
                    SPV edge=v-prev;double k=-prev.Dot(edge);
                    if(k>0&&k<edge.Len2&&(prev+edge*(k/edge.Len2)).Len2<lo*lo)return false;
                }
                prev=v;
            }
            return true;
        }
        bool Center(SPV p,SPV t,SPV q,int s,out SPV c){
            SPV normal=t.Left()*s,v=q-p;
            double h=v.Dot(normal);
            c=p;
            if(h<=1e-11||v.Len<.003)return false;
            double r=v.Len2/(2*h);
            if(!(r>=.002&&r<1e6)||h>1.5*r||v.Dot(t)<=0)return false;
            c=p+normal*r;
            return Math.Abs((q-c).Len-r)<1e-8;
        }
        bool Pair(double left,double right,SPV p,SPV a,SPV q,SPV b){
            // Equal tangent distances give two circular arcs that touch at m.
            SPV v=q-p;
            double h=v.Dot(a+b),d2=v.Len2;
            if(h<=0||d2<.000036)return false;
            double d=d2/(h+Math.Sqrt(h*h+(a-b).Len2*d2));
            SPV m=p+(v+(a-b)*d)*.5,c1,c2;
            if(!Center(p,a,m,dir,out c1)||!Center(q,b*(-1),m,-dir,out c2))return false;
            SPV tangent=(m-c1).Unit().Left()*dir;
            if((tangent-(m-c2).Unit().Left()*dir).Len>1e-7)return false;
            SPCut u=new SPCut(m,c1,dir),w=new SPCut(q,c2,dir);
            if((p-m).Dot(tangent)>=0||(q-m).Dot(tangent)<=0)return false;
            double low=left,high=right;
            for(int i=0;i<46;i++){
                double t=(low+high)*.5;
                if((Sample(t)-m).Dot(tangent)<0)low=t;else high=t;
            }
            double seam=(low+high)*.5;
            if((Sample(seam)-m).Len>eps||!Within(left,seam,p,u)||!Within(seam,right,m,w))return false;
            if(!plan.ArcOK(p,u)||!plan.ArcOK(m,w))return false;
            plan.Q.Add(u);plan.Q.Add(w);
            return true;
        }
        void Fit(double left,double right,int depth){
            if(right<=left)return;
            if(plan.Q.Count>=249998||depth>25)
                throw new Exception("Не удалось уложить спираль в допуск и лимит движений. Проверьте шаг XY и Intol/Outtol.");
            SPV a,b;
            SPV p=At(left,out a),q=At(right,out b);
            if(left==0)a=firstDirection;
            if(Pair(left,right,p,a,q,b))return;
            double dt=right-left;
            if(Acceleration(left,right,(q-origin).Len)*dt*dt<=8*eps&&(q-p).Len>1e-7&&plan.S.Edges.Clear(p,q,plan.guard)){
                plan.Line(q);return;
            }
            double mid=(left+right)*.5;
            Fit(left,mid,depth+1);Fit(mid,right,depth+1);
        }
        void Piece(double left,double right){
            if(right-left<1e-12)return;
            int n=(int)Math.Ceiling((right-left)*2.25);
            for(int i=0;i<n;i++)
                Fit(left+(right-left)*i/n,i+1==n?right:left+(right-left)*(i+1)/n,0);
        }
        public void Draw(){
            SPV p=At(0,out firstDirection);
            if((plan.Here-p).Len>1e-7)throw new Exception("Проверьте начальную точку спирали.");
            if(lead>0)firstDirection=plan.RimTangent(p,firstDirection);
            Piece(0,2*lead);Piece(2*lead,end-blend);Piece(end-blend,end);
        }
    }
    // A small outward tilt can bring an automatic arc's start onto the
    // compensated rim. Its endpoint stays fixed. Pair() verifies the
    // modified tangent against the same curve and error bound.
    SPV RimTangent(SPV point,SPV tangent){
        if(C.Pick.HasValue||C.ArcCenterStart)return tangent;
        SPV home=C.Hole.O;
        double free=C.FreeRadius-C.StartGap,angle=-sense*C.ArcDegrees*Math.PI/180;
        if(free<.001)return tangent;
        Func<double,SPV> direction=delegate(double v){return (tangent-tangent.Left()*(sense*v)).Unit();};
        Func<double,double> error=delegate(double v){
            SPV arm=direction(v).Left()*(-sense*C.EntryR);
            SPV from=point-arm+arm*Math.Cos(angle)+arm.Left()*Math.Sin(angle);
            return (from-home).Len-free;
        };
        double lo=0,hi=.01;
        if(error(lo)<=1e-8||error(hi)>0)return tangent;
        for(int i=0;i<48;i++){
            double mid=(lo+hi)*.5;
            if(error(mid)>0)lo=mid;else hi=mid;
        }
        return direction(hi);
    }
    void Circle(){
        bool concentric=C.Open&&(C.Hole.O-S.O).Len<=.002;
        double r=S.B-C.Limit-Margin,p=C.Step,r0=concentric?C.FreeRadius:0,width=r-r0;
        if(width<.001)throw new Exception("Отверстие не оставляет места для спирали с этим инструментом и припуском.");
        double n=Turns(width,p);
        if(C.CenterHelix)Q[0]=new SPCut(S.O);else To(S.O);
        double extra=concentric?Math.Min(.25,n*.25):0;
        double end=n+extra+Math.Min(.25,n*.5),blend=2*(end-n-extra);
        double phase=0;
        if(C.Native){
            if(end>60000)throw new Exception("Слишком много витков. Увеличьте шаг XY.");
            if(C.CenterHelix&&(S.O-Entry).Len>1e-7){
                SPV t=(S.O-Entry).Left()*sense;
                phase=Math.Atan2(t.Y,t.X)+sense*Tau*end;
            }
            if(concentric)Q[0]=new SPCut(S.O+SPV.Ray(phase-sense*Tau*end)*r0);
            new RoundFit(this,r0,width,extra,end,blend,phase).Draw();
        }else{
            // Preserve saved jobs created with the old standalone dialog.
            if(end*Math.Max(60,Math.PI*Math.Sqrt((r+p)/.005))>250000)throw new Exception("Слишком много шагов для спирали.");
            int count=Math.Max(36,(int)Math.Ceiling(end*Math.Max(60,Math.PI*Math.Sqrt((r+p)/.005))));
            if(count>250000)throw new Exception("Слишком много шагов для спирали.");
            for(int k=1;k<=count;k++){
                double t=end*k/count,b=Math.Max(0,t-end+blend);
                double progress=t-b*b/(2*blend);
                double rho=r0+Travel(progress,p,width);
                Line(S.O+SPV.Ray(phase+sense*Tau*(t-end))*rho);
            }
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
    internal static double[] ReadTolerances(Op op){
        var pair=new double[2];
        UFSession.GetUFSession().Param.Ask2dValue(op.Tag,109,pair);
        if(!Valid(pair[0])||!Valid(pair[1])||pair[0]<=0||pair[1]<=0)
            throw new Exception("Tol. & Clearance — задайте положительные Intol и Outtol в мм.");
        return pair;
    }
    public static void Read(SPJob job,Op op,SPShape shape){
        var frame=job.Frame;
        double[] pair=ReadTolerances(op);
        var c=new SPConfig{D=SPJob.ToolVal(job.Tool,1000),Native=true,Intol=pair[0],Outtol=pair[1]};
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
    // Only the legacy standalone editor writes the default tolerance (mm).
    const double LegacyArcTolerance=.001;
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
            throw new Exception("Это операция из старого шаблона без настроек. Создайте SPIRAL_POCKET из QM_SPIRAL V1.15 и укажите параметры в NX.");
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
                        arc_radius=r,tolerance=LegacyArcTolerance,times=m.Revolutions,feed_value=m.Feed,feed_unit=unit,type=type,material_side=UFPath.Side.SideUndefined,
                        shape=m.XY.Dir>0?UFPath.Shape.ShapeHelicalCcw:UFPath.Shape.ShapeHelicalCw};
                    uf.Path.CreateHelicalMotion(path,ref h);
                }else{
                    var a=new UFPath.CircularMotion{start=prev,start_tool_axis=axis,end=end,end_tool_axis=axis,arc_axis=axis,arc_center=center,
                        arc_radius=r,tolerance=LegacyArcTolerance,feed_value=m.Feed,feed_unit=unit,type=type,material_side=UFPath.Side.SideUndefined,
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
        var expected=Plan.C;
        var tol=SPNative.ReadTolerances(op);
        if(Math.Abs(tol[0]-expected.Intol)>1e-10||Math.Abs(tol[1]-expected.Outtol)>1e-10)
            throw new Exception("При записи пути изменились допуски. Intol / Outtol до записи "+expected.Intol+" / "+expected.Outtol+
                " мм, после записи "+tol[0]+" / "+tol[1]+" мм. Проверьте Tol. & Clearance.");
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
                        if(!m.Helix&&expected.Native&&(k<2||Math.Abs(Moves[k-2].Z-m.Z)>.0001||
                            Math.Abs(Frame.Height(a.ArcCenter)-m.Z)>.0001||Math.Abs(SPFrame.Dot(a.ArcAxis,Frame.Z)-1)>1e-8||
                            Math.Abs((Moves[k-2].XY.P-Frame.XY(a.ArcCenter)).Len-a.ArcRadius)>.0001))
                            throw new Exception("NX изменил плоскость, ось или начальный радиус дуги.");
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
        if(created)t.AppendLine("Траектория проверена. Intol / Outtol "+c.Intol+" / "+c.Outtol+" мм.");
        t.AppendLine("Программного сохранения детали нет. После изменений проверьте Part Boundaries и запустите Generate.");
        t.Append("Перед выводом УП проверьте в NX съём материала, остатки, переходы и столкновения с деталью, оправкой и оснасткой.");
        return t.ToString();
    }
    public void SaveParameters(Op op){
        if(Native(op))throw new Exception("Параметры V1.15 задаются в самой операции NX.");
        var c=Plan.C;var uf=UFSession.GetUFSession();
        new SPState{C=c,Floor=Legacy(op)?OverrideZ:null,Percent=Percent}.Save(op);
        uf.Param.SetIntValue(op.Tag,4008,0);uf.Param.SetDoubleValue(op.Tag,4005,c.Rpm);uf.Param.SetIntValue(op.Tag,4013,1);
        uf.Param.SetDoubleValue(op.Tag,4012,c.Rpm);uf.Param.SetIntValue(op.Tag,4015,1);
        uf.Param.Set2dValue(op.Tag,109,new double[]{LegacyArcTolerance,LegacyArcTolerance});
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
    public const string SCRIPT_VERSION="V1.15";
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
    internal const string Variable="QM_SPIRAL_PLANAR",LegacyVariable="QM_SPIRAL_POCKET",LibraryName="QMSpiral115.dll";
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
        if(Active(s)&&string.IsNullOrEmpty(prior))throw new Exception("В этой сессии уже подключён другой QM_SPIRAL. Сохраните работу, перезапустите NX и запустите журнал V1.15 до создания операции.");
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
        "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"+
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
        "DAICAgMCAgICAQEBAQEBAQEB4wMAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAArBAAAVQQAAHEE"+
        "AAADAAAAAQAAAAMAAAAEAAAAAwExRGVzaWduY2VudGVyIDI2MDYuNjAwMSAtIEV4dGVybmFsIFVzZXIgRnVuY3Rpb24AFUNvZGV4U2FuZGJveE9mZmxpbmUAQQADBQEA"+
        "BAAEBQIA4GsoLc3gVSbLkQUCE+BrKC3N4E4mXD0FAxMGAwAAAgL/////////////AEH//////wYA8AABAQEAAAIC/wCAzQEEAS+keuFHrhR7////////AwhERUxFVEUA"+
        "BwAAAQABB////////wD///////////8AAAAAAAAAAAAAAAAIAQIBAAAAii4BAQEApczFAQAA/wD/n7PAH//+AQAAAQEBAQIGAQEAAAEAAAB2hHhL5rIevD0qV63A0fHt"+
        "/////wAAAAAAAAP1T00BAQAAAAoAAAAlEgAAzS0oaw4AAAB4NjQvV2luZG93cyBOVBQAAABRTV9TUElSQUxfTEFZT1VULnBydAYAAAABAAAAAAAAAA4AAAAAAAAAAAAA"+
        "AAAAAAAAAAAA6QMAAAUOVUdTOjpPTTo6TWV0YQIJVUdTOjpFU1MrD1VHUzo6T006OkJhc2ljCxZVR1M6OkV4cEtmOjpFeHBHcm91cHMEARRVR1M6Ok9NOjpSb290T2Jq"+
        "ZWN0OAmwS6X+kRv2eQIOVUdTOjpFU1NfcGFydIDIDATj3nI25APMARhVR1M6Ok9NOjpTYXZlQXVkaXRUcmFpbIDJDWCUnBhqqJ5BAR1VR1M6Ok9NOjpTYXZlQXVkaXRU"+
        "cmFpbEVudHJ5gMgN53NfsabfUPUBFFVHUzo6T006Ok9sZEhhc2hTZXSAqg4pMQzr0/whjgMRVUdTOjpPTTo6SGFzaFNldIGQDg3K1oKpttiwBBxVR1M6OkV4cEtmOjpF"+
        "eHBHcm91cE1hbmFnZXJlDBOm3Wh6TE+VBBVVR1M6OkV4cEtmOjpFeHBHcm91cIDIDDzLjJIFgJaOARZVR1M6Ok9NOjpUYWdnZWRPYmplY3QGCgXmNvYoC+eQARhVR1M6"+
        "Ok9NOjpTdG9yYWJsZU9iamVjdAQLTUGsWAVdzAIBGFVHUzo6T006Ok1ldGhvZGljT2JqZWN0gP8Ak8PUYgVdzAIBGVVHUzo6T006OlZlcnNpb25lZE9iamVjdIDECT1R"+
        "sAxWUXo4ARNVR1M6Ok9NOjpTdWJPYmplY3SA/Qse0omFBV3MAgENVUdTOjpPTTo6U2V0gKAJb3QrcAGuAtgCAgIDAgICAgEBAQEBAewCAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAANAMAAF0DAAB3AwAAuQMAAL0DAADTAwAABgAAAAEAAAADAAAABQAAAAQAAAAGAAAABwAAAAMBMURlc2ln"+
        "bmNlbnRlciAyNjA2LjYwMDEgLSBFeHRlcm5hbCBVc2VyIEZ1bmN0aW9uABVDb2RleFNhbmRib3hPZmZsaW5lAEEAAwUBAAQABAUCAOBrKC3N/7d8iGsIAhPgaygtzcWg"+
        "wxIIAxMJAwAAAgL///9B/0IA/wAAAEMAAP8BAQEBHgEAAQEBD0VYUF9sb29rdXBfZXhwEUVYUF9jb21wYXJlX2V4cHMQRVhQX2hhc2hfc3RyaW5nDUVYUF9oYXNoX2V4"+
        "cAAAASEBAAERAgIBAkEABA9EZWZhdWx0IEdyb3VwAAICBA9EZWZhdWx0IEdyb3VwAAA/AAA50Ba6Fw/HqFl8SrPA0fHt/////wAAAAAAAAKPT00BAQAAAAoAAAAlEgAA"+
        "zS0oaw4AAAB4NjQvV2luZG93cyBOVBQAAABRTV9TUElSQUxfTEFZT1VULnBydAIAAAABAAAAAAAAAAkAAAAAAAAAAAAAAAAAAAAAAAAAgwIAAAMOVUdTOjpPTTo6TWV0"+
        "YQIJVUdTOjpPQ0N4ARRVR1M6Ok9NOjpSb290T2JqZWN0OAWwS6X+kRv2eQIOVUdTOjpPQ0NfcGFydIDICCw8GO1qdfFJARhVR1M6Ok9NOjpTYXZlQXVkaXRUcmFpbIDJ"+
        "CWCUnBhqqJ5BAR1VR1M6Ok9NOjpTYXZlQXVkaXRUcmFpbEVudHJ5gMgJ53NfsabfUPUBFlVHUzo6T006OlRhZ2dlZE9iamVjdAYGBeY29igL55ABGFVHUzo6T006OlN0"+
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
    internal const string Hash="1A6C18661BDF7D7F2BB4CDB7E5A7F50FC936355FEA0B4302103E645960811B02";
    internal const string Data=
        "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"+
        "nAdBBgoAtwdBBgoA2AdBBgoA7wdBBgoAAwhBBgoAIghBBgoANghBBgoARwhBBgoAZQhBBgoAsAhBBgoAaQlBBgoAdglBBgYAXQpRCgYAfAzoAAYAZg3oAAYAcw3oAAYA"+
        "DA7oAAYA7w7QDgYAVRHoAAYA2RG5EQYA+RG5EQYAIxLQDgYAORLQDgYARBLoAAYAThLoAAYAcBLoAAYAdxLoAAYA0xLoAAYA4BIwAwYA8hLoAAYA+BIwAwYACRO5ERcA"+
        "JBMAAAYAWxPoAAYAdRPoAB8AkBMAAOMAJBMAAAYA4RMwAwYAFRToAAYANxXoAAYAQxXoABYAWRU6BgoAbhVBBgoAkBVBBgoAuRVBBgoA6xVBBgoA/RU6BgoAHxY6BgoA"+
        "SRY6Bg4AexYBBw4AkhYBBxYAsBZfBwoAxBY6BgoAyhY6Bg4ALhcBBwYAXBfoAA4AcxcBBw4AkRcBBwoAzhc6BgoA0xc6BgoANgU6Bj8B2RcAAAoA9Bc6Bg4AARgBB0sA"+
        "JBMAAAYAURjoAAoAaRhBBgoAkhhBBgoAoxhBBgoAuhhBBgoA2hhBBgoA8RhBBnMBEhkAAAoAOxlBBgoAVxlBBgoAcBlBBgoAnBlBBmcAgRoAAGcAzRoAAGsADBsAAAoA"+
        "Phs6Bm8AXhsAAAoAeRs6BmcAfhwAAAoAnxxBBnMAEhkAAAoAVB1BBgoAwR1BBrMBEhkAAAoA8B1BBgoA/R06BgoAEh5BBgoAJx5BBgoASx5BBgoAzR5BBgoA+B5BBtMB"+
        "EhkAAAoAHx9BBssBVx8AAAoAsh9BBuMB2R8AAAoAEiBBBgoANyBBBgoAQCBBBgoAYSBBBvcBdiAAAHsAEhkAAHsAPCEAAAoApCFBBgoAtCE6BgsCvSEAAAoA9CFBBg4A"+
        "CyIBBw4AIyIBBw4ARyIBBx8CZCIAAB8CgSIAAB8C/R0AAB8CvyIAAB8C6iIAAB8C/SIAAB8CGyMAAB8CrQEAAB8CdiMAAB8CkCMAAAoAyiNBBgoAPSRBBgoAoCRBBgoA"+
        "xSRBBgoA7iRBBgoATyVBBgoAqiVBBhYAGCY6BgoAGyc6BgoALic6BmsCUCcAAGsCWycAAAoAhydBBv8AHg0AAAYA/ifoAAoAPCg6BocCQygAAAYAWyjoAAYAZCjQDgYA"+
        "mSjoAAYAzSi4KAYA7ijoAAYAIynoAAYAKCnoAAYATCnQDgYAcSm4KAYAJSroAA4APioBBwoAWypBBgoAdSpBBgoAsSo6BhYA2yo6BrcCNCsAAAoAbSs6Bs8CdisAABcC"+
        "xSsAAAYA2CtRCgYA6ivoAAAAAAABAAAAAAABAAEACAEQABoAAAAFAAEAAQAAARAAHgAAAAkAAwANAAAAEAAoAAAACQAIAA4ACAEQADEAAAAFAC4AFAAAARAAOAAAAAkA"+
        "MgAXAAAAEAA/AAAACQA7ACEACAEQAEcAAAAFAEQAJQAAARAATQAAAAkARwAoAAMAEABUAAAACQBSADIAAAEQAFkAAAAJAFQANAADARAAYAAAAAkAawBUAAABEABpAAAA"+
        "CQB4AF4AAAEQAHUAAAAJAHsAYACAARAAfQAAAAkAhQByAIABEACHAAAACQCHAHQAAAAQAJAAAAAJAIcAfgAAARAAmQAAAAkAjQB/AAABEACfAAAACQCcAJ0AAAEQAKcA"+
        "AAAJAKAAowADAQAArgAAAA0AxgDjAAsBEAC5AAAABQDGAOcACwEQALwAAAAFAMgA6AALARAAwQAAAAUAzADpAAsBEADGAAAABQDVAOkAAQAQAM4AAAAJANkA6QADARAA"+
        "qhIAAAkA2wD3AAMBEACqEgAACQDcAPkAAwEQACgUAAAJAN8A+wADARAAURQAAAkA4gD9AAMBEAB9FAAACQDlAP8AAwEQAKEUAAAJAOcAAQEDARAAtBQAAAkA6QACAQMB"+
        "EADwFAAACQDrAAQBAwEQAFchAAAJAPIABwEDARAAVyEAAAkA+QAJAQMBEACHKQAACQD6AAwBAwEQAKspAAAJAP4ADgEDARAAqhIAAAkAAAEQAQMBEAARKwAACQABAREB"+
        "BgASAQoABgAUAQoABgB+AQoABgCFAQoABgCNAQoABgCUAQoABgCYAUEABgCdAQoABgCfAQoABgCkAQoABgCqAQoABgCtAQoABgCyAQoABgC5AQoABgC+AQoABgDDAQoA"+
        "BgDKAQoABgDOAQoABgDUAQoABgDbAQoABgDhAQoABgDlAQoABgDoAUgABgDtAUgABgDzAQoABgD5AQoABgAAAkEABgAHAkEABgAOAkEABgAaAkEABgApAkEABgA1AksA"+
        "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"+
        "ww1sABYBZwF0ANcTqQ1sAIcTzA9sAO8T0w98ABYBbwx8AF8N+A5sABwUXAxsAEoUzA9EABYBbwx5AX4S5RBhAewU4QyEABYBbwyEAF8N+A6MABYBRACMACwEww2MAEkT"+
        "tQ15AX4SVxGUABYBRACUACwEww2UAOsDXwCUAEkTtQ2UABwUXAxhAT8V4QxhAZ4S/w40AIcTzA9hAa0G4QycABYBRACcACwEww2cAEkTtQ0kAEgVZwGkABYBRACsABYB"+
        "RABRAFEVRROkACwEww3xAWYVTBOsACwE8g6kAEkTtQ1BAHgVUROkAOsDXwBxABIBCgBxABQBCgBxAKsGCgBxABYBehNpABIBCgBpABQBCgBpAKsGCgBpABYBehN5AIMV"+
        "gROkAC8Tkw20AD0TqQ20AFITTwBRAKIVnBMBAs8VohMRAhcWqxMhAjAWsRMhAjsWthMpAlEWRAARAFkWzxOJAGkWSACJAMoFAgGJAHQWAgF5AX4S2RO8ABYBww0xAoUW"+
        "BRQxApoWCxQ5AqQWERRBAsAWGxRJAtQWIxRRAuQWCgBRAucWCgBRAuoWCgBJAjAWsRPEABYBbwwkAAQTXxTMABYBRADMAEkTtQ3MAOsDXwAMAEkTtQ3MACwEww0xAiMX"+
        "oBSBADoXpRQRAUgXOQB5AVQXsxQRARYBvAuBAGMX0hSJAIMX2hSJAKEX3xS8ALgTTwCBAK8X5BSBAMAX7hR5AuIX9hR5AvkX/BQxAggYAhWhAhEYCBW8AMUTqQ00AEgV"+
        "ZwFhACAYRRM5AioYeRWsAC8TghXUAD0TqQ2hAjYYlBXUAFITTwChAEUYOQB5AWIYxhWhAHYYzxW5AoMYOQDBAqoY1hXJAsIY3BXRAs4Y4hXZAgMZ6BXhAgMZ7hXZAhgZ"+
        "TwC5AioZTwCxAEwZ/xX5AtcTJAC5ANcTJAC5AH0ZBRbBAIYZERbBALIZFxYJA9cTXwDBAMsZFxbBAOIZXwA5AvcZHRbBAAYaTwDBACkaJhbBADwaJhbBAFIaJhbBAGoa"+
        "JhbJAI0aMxbJAJwaORbJAK4aJADJALsaORbJAN8aPhbJAPQaORbRABsbUBbRAC0bJADRAEQbVhYpA1MbXBYpAzAWsRPZAGobaxbZAH8bcRbZAJEbeBbZALAbeBbZAMwb"+
        "eBbZAOkbeBbJAAMcTwDJABgcJADJACYcJADJADUcORbJAEkcERbJAGUcORbJAJAcfRZJA68cgxY5A8QcsRN0ABYBww3hANQcmRbhAOUcERbhAPUcERbhAAYdERbhABod"+
        "ERbhADAdERY5AkkdnxZRAGgdrRZZA4MdsxbBAp4dOQB5AbMduxbZAs8dwRZhA98dxxZxAwcezRZ5AwceXBaBAzke0xbZAlse2RbZAmse3xbZAoEeXwCJA5YeTwCJA6se"+
        "TwCpALweJACZA9seERaJA+keERaJAwUf5BahAxYf6haJA0If8BaRA2Uf9haRA3YfERaRA5EfORapAKUf/BaJA8cfARfBA+ofBxfBA/4fORapACUgDRfZA1AgExfhA20g"+
        "GRfpA4QgIBfpA5EgTwCJA6IgERaBA7EgJhfZAMIgeBbZANkgeBbBAPEgJhbZAAohKxcJAh8hKxfxAEUhYxfcAOsDXwDcACwEww3cAEkTtQ1hAZ8h4QzcAHMDRAARBMsh"+
        "EhgRBNwhGxgRBAIiOQC8ANcTqQ0xAhIiMBgpBBsiNhgxAioiPRgxBDMiNhhhAgsKjgphAjsimwoxAk4iQxg5BFciDApBBG4iCgBBBHQiCgBBBHsitgJBBAsRSRhBBAkV"+
        "ThhBBI0iQQBBBJgiQQBBBKQiQQA5BK8iUxjcAC8Tkw3kAD0TqQ1ZBMwiAgFZBNUiAgFZBN8iCgBZBPMiZRhZBJ0Nahg5BAgjbxhxBF0PAgFxBCkjAgFxBPMFAgFxBDkj"+
        "AgFxBEcjAgFxBFAjAgFxBFsjCgBxBGYjCgBxBHAjCgBxBN8iCgBxBPMiZRhxBJ0NahhxBIMXeBhxBAUMfRg5BHwjghiJBF0PAgGJBCkjAgGJBPMFAgGJBDkjAgGJBEcj"+
        "AgGJBFAjAgGJBFsjCgCJBGYjCgCJBN8iCgCJBPMiZRiJBJ0NahiJBIMXeBiJBAUMfRg5BJ8jixjkAFITTwA5BLQjDAr5AMAj5gz5ANQj0hj5AOEj2Bi5Augj5gy5Avcj"+
        "Owy5Agsk4Bj5ABsk5Rj5ACIkXwD5AFQk9hj5AGskZwH5AHokAhn5AY8kExn5AZckGBn5ALEkJhn5ANgkLBn5AP4kMhmhBBElOBmhBB4lPhmhBCslRBmhBDolOwyhBGMl"+
        "Shn5AG8lUhmpBIIlOBmpBJAl4BipBJ4lPhmpBLUlWRmxBMMl4Bj5ANslYBn5AO0lZxn5AAIm0hj5AHokihmRBBAm0hjJBGcTRAD5ACgmkxm5AjsmJAD5AFQknBn5AEsm"+
        "qhn5AFsmsxn5AG0mvBmhBHwmsROhBIkmxRmxBJUmJACpBK0msROpBLsmXBapBMcmJACpBNUmzxkJARYBRAAJAeMmHBp5AX4SIxoJAe4mHBoRAGwBOQA5AvUmUxo5AgEn"+
        "Wxo5AhAnnxbRBCMndBrRBD0nehrZBEcngBrRBGonhRpRAHYnjxrxBJYnRAD5AawnTwBRALonlhrRBMknnhpRANgnlhr5AeknphrRBPMnnhoBBRYBrBrcABYBRAARBBEo"+
        "2hoRBEoo9RoRBEoo/xrsABYBbwz0ABYBbwzsAF8Nrg70AF8Nrg4hBRYB5gz8ABYBRAAEARYBRAAMARYBRAAUARYBRAAcARYBRAApBaUoVht5AX4SWhskAbgTTwAkAdcT"+
        "qQ0EAUkT+A4MAUkT+A4MAYcTrg4EAYcTrg4EAbEo8g4kARYBww0xBdkogBtxAWwBhhssARYBRAAsASwEww0UAYcTrg4UAUkT+A4MAf4o8g4sAUkTtQ0cASwEww38AEkT"+
        "+A5hAgopPAsJARYBZwEJARYpXwB5ATsiuxb8AIcTrg4EAf4o8g4UAf4o8g4sAS8Tkw00AT0TqQ00AVITTwD8AHMDRABBBTopxBtRBVQpzRt5AVspXwB5AZgBOQB5AVQX"+
        "+RtxAX4p/xs8AV8N+A5EASwEww08ARYBbwxEARYBRABEAaISIQ2UAKISIQ1EAUkTtQ1hAgop4RxhArMdmwphAtkp5hxRBeEp6hz8AP4o8g5RBfApPAtRBd0G/BxRBf0p"+
        "BR1RBQgqDB1RBRMqEx1hBSgqFx1RBTIqHB0cAS8Tkw1MAT0TqQ1MAVITTwAcAXMDRAAxAkMqOB1pBUoqPh3RBGYqQh1xBYEqSB15BZEqTh3RBKUqTwDRBL8qbx2BBd4C"+
        "RACBBdEq5gyJBecqXwBpBfUq5AspAV8NRABpBQIr5AtpBV4rmB0pARYBbwyZBXwrwx3RBIorTwBRAKIr0R1pBbMr5gwpBL0rNhgpBM0r7h2xBeErCh65BfIrEB6xBQMs"+
        "Fh4NAFABbAEOAOwBuQIOABQCvgUOABgC4wUNADQCggkOAHACOQoOAIACXgoOAIQCcwoJAIgCiQoOAGQDlgwuACMAJR4uABsAHB5jA9sA1QyDA9sA1QyjA9sA1QzDA9sA"+
        "1QzjA9sA1QwDBNsA1QwjBNsA1QxDBNsA1QxjBNsA1QyDBNsA1QyjBNsA1QzDBNsA1QzjBNsA1QwDBdsA1QwgDtsA1QyBENsA1QykNhMA1QzrDAENCg00DXANdw19DYQN"+
        "yQ0ZDikOMg5IDlQOXA5oDn0Otg69DgUPSQ9hD3IPeQ+oD7YPuw/fDwkQGBA5EF8QohC6EMUQ0hDsEPgQEBEjETQRXRGVEbERzhHWEecRLhJXEsMS0hLuEvkSJhNYE44T"+
        "wBPfEykUcRS5FBYVnBX0FQsWKxZEFmEWjBaoFjAXbxeOF5wXwhfJF9cX5xchGJQY7hgJGR4ZbhnVGSkaYxq1GuAaGRtpG3QblRugG6YbshvUG+0b9BsMHC4cYxzyHCgd"+
        "VR11HX0dgx2oHckd1x33HQIAAQAEAAMACQAHAAsACAAAAHUBPQAAAHoBPQAAAN4CYwAAAOMCYwAAAO8CPQAAAPUCZwAAACYEZwAAAMAFTgICAAUAAwACAAYABQACAA4A"+
        "BwACAA8ACQACABAACwACABEADQACACsADwACADQAEQB3KIIojCgaDTkNQQ2IDZ0Nrg27DUEOnQ7CDtQO6Q5TD1oPDxAbEVERjxFIEjcTPhOGE9MTUxRqFIwVeBddGAkb"+
        "ERsvGzYbPRtEG1AbYhuOG6obUhxcHCEdRAFHARAKAQAAAUkBKAoBAEQBSwEyCgEABAFNAUIKAQAEAU8BawoBAAQBUQF6CgEABAFTAXoKAQAAAVUBkAoBAAABVwGdCgEA"+
        "AAFZAawKAQAAAVsBuQoBAAABXQHLCgEAAAFfAdsKAQAAAWEB7goBAAABYwH7CgEABAFlAQQLAQAAAWcBDgsBAAABaQEUCwEAAAFrAR4LAgAEAW0BLAsCAAABbwE4CwIA"+
        "AAFxAUkLAgAAAXMBUwsCAAABdQFgCwIAAAF3AW0LAgAAAXkBegsCAAABewGECwIAAAF9AZQLAgAAAX8BoAsCAAQBgQGpCwMAAAGrAWYpAQAEAdMB8A0BAASAAAAAAAAA"+
        "AAAAAAAAAAAAABcSAAAEAAAAAAAAAAAAAAABAN8AAAAAAC4KAAAAAAAAAAAAAAAAOgYAAAAALgqkBgAAAAAAAAAAAAABBwAAAAAEAAAAAAAAAAAAAAABAEkHAAAAAC4K"+
        "AAAAAAAAAAAAAAAAXwcAAAAACgAJAAwACwAVABQAFgAUABcAFAAYABQAGQAUABsABgAcAAsAHQALAB4ACwAfAAsAIAALACEACwAiAAsAIwASACQAEwAlABQAJgAUACcA"+
        "GgAoABoANQBrDQAAADxNb2R1bGU+AFFNU3BpcmFsMTE1LmRsbABTUFYAU1BSZXRyYWN0AFNQQ29uZmlnAFNQRWRnZQBTUFRyZWUAU1BTaGFwZQBTUEN1dABTUEdyaWQA"+
        "UGFpcgBTUFBsYW4AUm91bmRGaXQAU1BHcm91cE5vZGUAU1BGcmFtZQBTUE9wdGlvbnMAU1BOYXRpdmUAU1BNb3Rpb24AU1BKb2IAU1BTdGF0ZQBTUEZvcm0ARGlhbG9n"+
        "UHJvYwBQVABSZWN0AEl0ZW0ATW9uaXRvcgBOWF9TcGlyYWxfUG9ja2V0AG1zY29ybGliAFN5c3RlbQBWYWx1ZVR5cGUAT2JqZWN0AE11bHRpY2FzdERlbGVnYXRlAFgA"+
        "WQAuY3RvcgBvcF9BZGRpdGlvbgBvcF9TdWJ0cmFjdGlvbgBvcF9NdWx0aXBseQBnZXRfTGVuMgBnZXRfTGVuAFVuaXQATGVmdABEb3QAQ3Jvc3MAUmF5AFRvU3RyaW5n"+
        "AExlbjIATGVuAFJhZGl1cwBEZWdyZWVzAEhlaWdodABHYXAAVHJpbQBEAFN0ZXAARGVwdGgARHoAU2lkZQBCb3R0b20AU2FmZQBGZWVkAFBsdW5nZQBScG0AQmxlbmQA"+
        "RW50cnlSAEFuZ2xlAFJ1bgBBegBNb2RlAEVudHJ5AEludG9sAE91dHRvbABOYXRpdmUASW53YXJkAFByb2dyZXNzaXZlAEFyY0NlbnRlclN0YXJ0AExpbmVhckhlbGl4"+
        "AEhvbGUARnJlZVJhZGl1cwBBcmNEZWdyZWVzAFN0YXJ0R2FwAGdldF9PcGVuAGdldF9DZW50ZXJIZWxpeABBaXIAQXBwcm9hY2gAUmV0cmFjdABEZXBhcnR1cmUARXhp"+
        "dABGaW5hbEV4aXQAQ2xpbWIARml4ZWQARmluaXNoAE51bGxhYmxlYDEAUGljawBnZXRfTGltaXQAZ2V0X0xldmVscwBDaGVjawBPcGVuAENlbnRlckhlbGl4AExpbWl0"+
        "AExldmVscwBBAEIAVgBJbnYARDIASGl0AEUAbG93AGhpZ2gAbAByAFgwAFgxAFkwAFkxAEluY2x1ZGUAU3lzdGVtLkNvbGxlY3Rpb25zLkdlbmVyaWMATGlzdGAxAEJv"+
        "dW5kAEJlc3QARGlzdABJbnNpZGUAQ2xlYXJhbmNlAENsZWFyAExvb3BzAEVkZ2VzAE8AVQBSAEtpbmQAQm94AFJlY3REaXN0AEFyZWEAUABDAERpcgBBY3Rpb25gMQBX"+
        "YWxrAHQAbngAbnkAeDAAeTAAaABNYXgAUGVhawBmAHByZXYAcXVldWUAQXQAUmFtcFN0YXJ0AGdldF9Db3VudABOb2RlAFJvdXRlAERpY3Rpb25hcnlgMgBMaW5rAE9u"+
        "RWRnZQBQYXRocwBNaXNzZWQAQ291bnQAQWRkAFRhdQBTAFNwaXJhbHMAQ29ubmVjdG9ycwBSZXBhaXJzAExpbWl0ZWQAUQBTdGFydABHcmlkAE1hcmdpbgBQbGFuTGVu"+
        "Z3RoAEVmZmVjdGl2ZVN0ZXAAUmluZ3MAZ3VhcmQAc2Vuc2UAZ2V0X0hlcmUATG9vcEVuZAB3YWxsU3RhcnQAVGFuZ2VudABMZWFkT3V0AEhlbGl4Q2VudGVyAFJldmVy"+
        "c2VTcGlyYWwARml0c0F0AFByb2plY3QAT3V0c2lkZVN0YXJ0AExlYWRGcm9tAExlYWQAU3RhcnRPbk9wZW5pbmcARml0QXRSaW0ASG9sZUxlYWQAU2V0RW50cnkATGlu"+
        "ZQBBcmMAVG8AQXJjT0sAVHJhY2UAQ2hlY2tQYXRoAFR1cm5zAFRyYXZlbABSaW1UYW5nZW50AENpcmNsZQBMb2NhbABSZWN0YW5nbGUAU2ltcGxpZnkAUm91bmQAQ2xv"+
        "c2VzdABSb3RhdGUAU2FtcGxlAE1vcnBoAEJsZW5kTGlua3MAR2VuZXJhbABIZXJlAHBsYW4Ab3JpZ2luAGZpcnN0RGlyZWN0aW9uAHN0ZXAAcjAAd2lkdGgAbGVhZABl"+
        "bmQAYmxlbmQAcGhhc2UAZXBzAGRpcgB3b3JrAEFjY2VsZXJhdGlvbgBXaXRoaW4AQ2VudGVyAEZpdABQaWVjZQBEcmF3AE5YT3BlbgBOWE9wZW4uQ0FNAE5DR3JvdXAA"+
        "R3JvdXAAT3JpZW50R2VvbWV0cnkATWNzAENvbnRhaW5zU291cmNlAENBTVNldHVwAFZpZXcAT3BlcmF0aW9uAEd1aWRlAFBvaW50M2QAVmVjdG9yM2QAWgBGbG9vcgBC"+
        "b2R5VG9wAERlbHRhAFhZAEFicwBQYXJ0AFJlc29sdmVNY3MAUmVhZABDb3B5AEJvdW5kYXJ5WgBEZWZpbmVkUGxhbmVzAEZpbml0ZQBOWE9wZW4uVUYAVUZDYW1ibmQA"+
        "Qm91bmRhcnlEYXRhAEJvdW5kYXJ5UGxhbmUAVXNlRmxvb3IAVG9wb2xvZ3kAT3BlbmluZwBTeXN0ZW0uQ29yZQBIYXNoU2V0YDEATlhPcGVuLlV0aWxpdGllcwBUYWcA"+
        "UmVhZFJvd3MAQm91bmRhcmllcwBOYW1lAERlZmluaXRpb24AVWRlAFBsYW5hck1pbGxpbmdCdWlsZGVyAFZhbGlkAEluaGVyaXRhYmxlVG9vbERlcEJ1aWxkZXIATGVu"+
        "Z3RoAEluaGVyaXRhYmxlRmVlZEJ1aWxkZXIARmVlZHNCdWlsZGVyAFNwZWVkcwBOY21QbGFuYXJFbmdSZXRCdWlsZGVyAEV4aXRBcmMATmNtQ2xlYXJhbmNlQnVpbGRl"+
        "cgBOY21QbGFuYXJCdWlsZGVyAEN1dExldmVsUGxhbmFyAFJlYWRUb2xlcmFuY2VzAENhbVBhdGhNb3Rpb25UeXBlAEhlbGl4AFJldm9sdXRpb25zAExlZ2FjeUFyY1Rv"+
        "bGVyYW5jZQBQcm9ncmFtAE1ldGhvZABHZW9tAFRvb2wARnJhbWUAUGxhbgBNb3ZlcwBUb29sVmFsAElzTWlsbABDaGVja1Rvb2wAUHVzaABXYWxsUmFtcABSb3RhdGVB"+
        "Ym91dABUdXJuc0ZvckVudHJ5AEZpeGVkSGVsaXgAQnVpbGQAT3ZlcnJpZGVaAFBlcmNlbnQATGVnYWN5AFBsYW5hclZlcnNpb24AUGl0Y2hTd2l0Y2gASGFzT3B0aW9u"+
        "cwBPdXJzAExvYWQAUG9zAEVtaXQAUGF0aABTcGluZGxlAENhbVBhdGhUb29scGF0aEV2ZW50VHlwZQBNZXRhZGF0YQBTdHJpcABEaXNjYXJkAFdyaXRlAFZlcmlmeQBz"+
        "dGFnZQByb2xsYmFjawBTdW1tYXJ5AFNhdmVQYXJhbWV0ZXJzAEFwcGx5AEtleQBQcmVzZW50AE51bWJlcgBJbmRleABTYXZlAEcARGlhbG9nU3R5bGUAWmVybwBEaWFs"+
        "b2dCb3hJbmRpcmVjdFBhcmFtVwBFbmREaWFsb2cAQ3JlYXRlV2luZG93RXhXAFNldFdpbmRvd1RleHRXAFN5c3RlbS5UZXh0AFN0cmluZ0J1aWxkZXIAR2V0V2luZG93"+
        "VGV4dFcAU2VuZE1lc3NhZ2VXAFNlbmRUZXh0AEVuYWJsZVdpbmRvdwBJbnZhbGlkYXRlUmVjdABVcGRhdGVXaW5kb3cATW9uaXRvckZyb21XaW5kb3cAR2V0TW9uaXRv"+
        "ckluZm9XAEFkanVzdFdpbmRvd1JlY3RFeABTZXRXaW5kb3dQb3MARmlsbFJlY3QARHJhd1RleHRXAEdldERDAFJlbGVhc2VEQwBHZXREZXZpY2VDYXBzAENyZWF0ZUZv"+
        "bnRXAENyZWF0ZVNvbGlkQnJ1c2gAQ3JlYXRlUGVuAERlbGV0ZU9iamVjdABTZWxlY3RPYmplY3QAU2V0VGV4dENvbG9yAFNldEJrTW9kZQBTZXRQb2x5RmlsbE1vZGUA"+
        "UG9seVBvbHlnb24AUG9seWxpbmUAR2V0TW9kdWxlSGFuZGxlVwBSZ2IAaW5rAG11dGVkAGJsdWUAb3JhbmdlAHBhcnQAZWRpdGluZwBpbnNpZGUAbGVnYWN5AFN1Ym1p"+
        "dHRlZABlbnRyeQBmcmFtZQBzaGFwZQBhcHByb3ZlZABjdAB2YWx1ZXMAaW5kaWNlcwBncm91cHMAcmVzb3VyY2VzAG93bmVyAGZvcm0AbW9kdWxlAGZvbnQAYm9sZAB3"+
        "aGl0ZQBmaWVsZABzY2FsZQByZWFkeQBmaW5pc2gAYmFkAGlzc3VlAEV4Y2VwdGlvbgBmYWlsdXJlAHJlcG9ydABjYXB0aW9uAGRpYWdub3N0aWMAUmVwb3J0AEVycm9y"+
        "AEZvcm1hdABBZGRQYXJlbnQAS2VlcABQeABTZW5kAFNldABDaGlsZABMYWJlbABIZWFkAEJ1dHRvbgBGaWVsZABDb21ibwBJbml0AERpc3BsYXlDaGlsZABTaG93UmVw"+
        "b3J0QnV0dG9uAFN0YXR1cwBTdGFsZQBSZWZyZXNoU2hhcGUATnVtAENhbGN1bGF0ZQBTdHJva2UAQ29tbWFuZABQcm9jAFNob3cASW52b2tlAElBc3luY1Jlc3VsdABB"+
        "c3luY0NhbGxiYWNrAEJlZ2luSW52b2tlAEVuZEludm9rZQB4AHkAYgB0eXBlAGlkAGluZGV4AGFjdGlvbgBzdGF0ZQBjaGlsZABkYwBhcmVhAGRhdGEAY2IAYm91bmRz"+
        "AGZsYWdzAFNDUklQVF9WRVJTSU9OAFRpdGxlAE1lc3NhZ2VCb3hXAE1lc3NhZ2UARGV0YWlscwBBY3Rpb24AU2VsZWN0SW5OWABXb3JrAHBvc3R0cAB1ZG9wAHVkb3Bj"+
        "b3B5AHVkb3BkZWxldGUATWFpbgBHZXRVbmxvYWRPcHRpb24AYQBrAHYAcABlAHIyAGkAagBzAGQAZDIAbG9vcHMAcQBjAGZyb20AdG9sAGVtaXQAdHJlZQBkaWFtZXRl"+
        "cgBzaGlmdABzZWVkAGxpbWl0AGxpbmsAegBjbGltYgBzd2VwdAByZWFjaABuAG5leHQAc3BlYwBhcmMAU3lzdGVtLlJ1bnRpbWUuSW50ZXJvcFNlcnZpY2VzAE91dEF0"+
        "dHJpYnV0ZQBsaWZ0AGNlbnRlcgBjdXQAaG9tZQB0YXJnZXQAYW5nbGUAcmFkaXVzAG8AY2FwAHR1cm5zAHBvaW50AHRhbmdlbnQAcmF3AGNvbnRvdXIAZGlzdABpbml0"+
        "aWFsAHNwYW4Ac3RhcnQAc3RvcABlYXNlAHQwAHQxAG1heFJhZGl1cwBmaXJzdABsZWZ0AHJpZ2h0AGRlcHRoAHNldHVwAHZpZXcAc291cmNlAGcAb3AAcm93cwBib2Rp"+
        "ZXMAb2xkAGJsYW5rAHUAbGFiZWwAcnBtAG5hbWUAcmVndWxhcgBmaW5hbABsZXZlbHMAam9iAHh5AGZlZWQAa2luZABoZWxpeABkcm9wAHNsb3BlAGxlbmd0aAB0b3AA"+
        "cGF0aABkaXNjYXJkAGNyZWF0ZWQAZXhpc3RpbmcAZnJvbURpYWxvZwBtYXgAZGxnAHByb2MAYXJnAHdpbgByZXN1bHQAZXgAY2xzAHRleHQAc3R5bGUAdwBwYXIAbW9k"+
        "AHBhcmFtAHZhbHVlAG1zZwB3cABscABvbgByZWN0AGVyYXNlAGZsYWcAbW9uAG1lbnUAaW5zAGh0AGJydXNoAGVzYwBvcmllbnQAd2VpZ2h0AGl0YWxpYwB1bmRlcgBz"+
        "dHJpa2UAY2hhcnNldABvdXRwdXQAY2xpcABxdWFsaXR5AHBpdGNoAGZhY2UAcmdiAGNvbG9yAG1vZGUAcHRzAHNpemVzAGNvdW50AGZpbGUAdGl0bGUAY29udGVudABw"+
        "YXJlbnQAd2hlcmUAdXNlclBhcmFtcwBoZWFkAG9wdHMAUGFyYW1BcnJheUF0dHJpYnV0ZQBjb21tYW5kAHZpc2libGUAZXJyb3IAaXRlbQBjb2RlAG9iamVjdABtZXRo"+
        "b2QAY2FsbGJhY2sAbWVzc2FnZQBwaWNrAHByb21wdABhcmdzAFN5c3RlbS5SdW50aW1lLkNvbXBpbGVyU2VydmljZXMAQ29tcGlsYXRpb25SZWxheGF0aW9uc0F0dHJp"+
        "YnV0ZQBSdW50aW1lQ29tcGF0aWJpbGl0eUF0dHJpYnV0ZQBRTVNwaXJhbDExNQBTdHJ1Y3RMYXlvdXRBdHRyaWJ1dGUATGF5b3V0S2luZABNYXRoAFNxcnQASW52YWxp"+
        "ZE9wZXJhdGlvbkV4Y2VwdGlvbgBDb3MAU2luAERvdWJsZQBTdHJpbmcAQ29uY2F0AENlaWxpbmcASXNJbmZpbml0eQBJc05hTgBNaW4AVG9BcnJheQA8PmNfX0Rpc3Bs"+
        "YXlDbGFzczEAPC5jdG9yPmJfXzAAQ29tcGFyZVRvAENvbXBhcmlzb25gMQBDb21wYXJlcmAxAENyZWF0ZQBBcnJheQBJQ29tcGFyZXJgMQBTb3J0AENvbXBpbGVyR2Vu"+
        "ZXJhdGVkQXR0cmlidXRlAEVudW1lcmF0b3IAR2V0RW51bWVyYXRvcgBnZXRfQ3VycmVudABnZXRfSXRlbQBNb3ZlTmV4dABJRGlzcG9zYWJsZQBEaXNwb3NlAEF0YW4y"+
        "AEludDMyAFRyeUdldFZhbHVlAHNldF9JdGVtAEtleUNvbGxlY3Rpb24AZ2V0X0tleXMAQ29udGFpbnMAUmV2ZXJzZQBnZXRfSGFzVmFsdWUAR2V0VmFsdWVPckRlZmF1"+
        "bHQAZ2V0X1ZhbHVlAElFbnVtZXJhYmxlYDEASW5zZXJ0UmFuZ2UAdHVybgA8U3RhcnRPbk9wZW5pbmc+Yl9fMABGdW5jYDIAUmVtb3ZlUmFuZ2UAPD5jX19EaXNwbGF5"+
        "Q2xhc3M0ADxIb2xlTGVhZD5iX18zAEluc2VydAA8PmNfX0Rpc3BsYXlDbGFzczcAb2sAPD40X190aGlzADxBcmNPSz5iX182ADw+Y19fRGlzcGxheUNsYXNzYgBsaXN0"+
        "ADxUcmFjZT5iX185ADw+Y19fRGlzcGxheUNsYXNzZQA8PmNfX0Rpc3BsYXlDbGFzczEwAENTJDw+OF9fbG9jYWxzZgBsaW0APENoZWNrUGF0aD5iX19kAExvZwA8PmNf"+
        "X0Rpc3BsYXlDbGFzczE0AGZyZWUAZGlyZWN0aW9uADxSaW1UYW5nZW50PmJfXzEyADxSaW1UYW5nZW50PmJfXzEzAEJvb2xlYW4AVGFuAEJ5dGUAUmVtb3ZlQXQAR2V0"+
        "Um9vdABUYWdnZWRPYmplY3QAZ2V0X1RhZwBDQU1PYmplY3QAR2V0TWVtYmVycwBnZXRfQ0FNU2V0dXAATkNHcm91cENvbGxlY3Rpb24AZ2V0X0NBTUdyb3VwQ29sbGVj"+
        "dGlvbgBNaWxsT3JpZW50R2VvbUJ1aWxkZXIAQ3JlYXRlTWlsbE9yaWVudEdlb21CdWlsZGVyAE9yaWVudEdlb21CdWlsZGVyAENhcnRlc2lhbkNvb3JkaW5hdGVTeXN0"+
        "ZW0AZ2V0X01jcwBDb29yZGluYXRlU3lzdGVtAGdldF9PcmlnaW4AR2V0RGlyZWN0aW9ucwBCdWlsZGVyAERlc3Ryb3kATWVtYmVyd2lzZUNsb25lAHBsYW5lX3R5cGUA"+
        "bWF0cml4AFVGU2Vzc2lvbgBHZXRVRlNlc3Npb24AVUZQYXJhbQBnZXRfUGFyYW0AQXNrVGFnVmFsdWUATlhPYmplY3RNYW5hZ2VyAEdldABYZm9ybQBNYXRyaXgzeDMA"+
        "Z2V0X09yaWVudGF0aW9uAFp4AFp5AFp6ADxUb3BvbG9neT5iX18wAENTJDw+OV9fQ2FjaGVkQW5vbnltb3VzTWV0aG9kRGVsZWdhdGUxAGdldF9DYW1ibmQAQ2FtR2Vv"+
        "bVR5cGUAQXNrQm91bmRhcmllcwBnZXRfTWVzc2FnZQBSZXBsYWNlAEludFB0cgBBc2tCb3VuZGFyeURhdGEAQ2FtTWF0ZXJpYWxTaWRlAG1hdGVyaWFsX3NpZGUAQ2Ft"+
        "Qm91bmRhcnlUeXBlAGJvdW5kYXJ5X3R5cGUAQXNrQm91bmRhcnlJdGVtcwBBc2tJdGVtRW50aXR5AEVkZ2UAQ3VydmUARWRnZVR5cGUAZ2V0X1NvbGlkRWRnZVR5cGUA"+
        "Qm9keQBHZXRCb2R5AFVGTW9kbABnZXRfTW9kbABBc2tDdXJ2ZVBvaW50cwBHZXRQYXJlbnQAQXNrSW50VmFsdWUAQXNrQm91bmRpbmdCb3gAZ2V0X1VkZU5hbWUAU3Ry"+
        "aW5nQ29tcGFyaXNvbgBFcXVhbHMAVWRlUGFyYW1ldGVyAEdldFBhcmFtZXRlcgBnZXRfT3B0aW9uVGV4dABPcGVyYXRpb25CdWlsZGVyAFVkZVNldABnZXRfU3RhcnRV"+
        "ZGVTZXQAVWRlTGlzdABnZXRfVWRlTGlzdABHZXRDb250ZW50cwBQbGFuYXJPcGVyYXRpb25CdWlsZGVyAEN1dFBhdHRlcm5CdWlsZGVyAGdldF9DdXRQYXR0ZXJuAFR5"+
        "cGVzAGdldF9Jc2xhbmRDbGVhbnVwAGdldF9Cb29sZWFuVmFsdWUAUGFyYW1WYWx1ZUludGVudABnZXRfSW50ZW50AEluaGVyaXRhYmxlRG91YmxlQnVpbGRlcgBGZWVk"+
        "UmF0ZVVuaXQAZ2V0X1VuaXQAZ2V0X1NwaW5kbGVScG1CdWlsZGVyAEluaGVyaXRhYmxlSW50QnVpbGRlcgBnZXRfVG9vbERpcmVjdGlvbkJ1aWxkZXIAZ2V0X1NwaW5k"+
        "bGVNb2RlQnVpbGRlcgBnZXRfU3BpbmRsZVJwbVRvZ2dsZQBBc2tEb3VibGVWYWx1ZQBnZXRfT3B0aW1pemVGZWVkUmF0ZVdoZW5HZW5lcmF0aW5nAGdldF9GZWVkQ3V0"+
        "QnVpbGRlcgBnZXRfRmVlZEVuZ2FnZUJ1aWxkZXIAZ2V0X0ZlZWRBcHByb2FjaEJ1aWxkZXIAZ2V0X0ZlZWRSZXRyYWN0QnVpbGRlcgBFbmdSZXRUeXBlcwBnZXRfRW5n"+
        "UmV0VHlwZQBnZXRfUmFkaXVzQnVpbGRlcgBnZXRfQXJjQW5nbGUAZ2V0X0hlaWdodEJ1aWxkZXIATWluQ2xlYXJhbmNlVHlwZXMAZ2V0X01pbmltdW1DbGVhcmFuY2UA"+
        "Z2V0X01pbkNsZWFyYW5jZUJ1aWxkZXIAQ2xlYXJhbmNlVHlwZXMAZ2V0X0NsZWFyYW5jZVR5cGUAZ2V0X1NhZmVEaXN0YW5jZQBQbGFuZQBnZXRfUGxhbmVYZm9ybQBn"+
        "ZXRfTm9ybWFsAEN1dGNvbVR5cGVzAGdldF9DdXRjb21UeXBlAFBvaW50AEdldFByZWRyaWxsUG9pbnRzAGdldF9FbmdhZ2VJbml0aWFsQ2xvc2VkQnVpbGRlcgBnZXRf"+
        "RW5nYWdlQ2xvc2VkQXJlYUJ1aWxkZXIAZ2V0X0VuZ2FnZUluaXRpYWxPcGVuQnVpbGRlcgBnZXRfRW5nYWdlT3BlbkFyZWFCdWlsZGVyAGdldF9TdGFydEF0QXJjQ2Vu"+
        "dGVyAGdldF9SYW1wQW5nbGUAZ2V0X1N3aW5nQW5nbGUAZ2V0X0RpYW1ldGVyQnVpbGRlcgBnZXRfSGVsaWNhbFJhbXBBbmdsZUJ1aWxkZXIAZ2V0X01pblJhbXBMZW5n"+
        "dGhCdWlsZGVyAE1lYXN1cmVIZWlnaHRGcm9tAGdldF9IZWlnaHRGcm9tAE5jbVN1Ym9wQnVpbGRlcgBHZXRSZWdpb25TdGFydFBvaW50cwBnZXRfQ29vcmRpbmF0ZXMA"+
        "Z2V0X0N1dExldmVsVHlwZQBnZXRfQ29tbW9uRGVwdGgAZ2V0X01pbmltdW1EZXB0aABnZXRfRGlzdGFuY2VGcm9tVG9wAGdldF9EaXN0YW5jZUZyb21GbG9vcgBnZXRf"+
        "SW5jcmVtZW50YWxTaWRlU3RvY2sAQXNrMmRWYWx1ZQBPcGVyYXRpb25Db2xsZWN0aW9uAGdldF9DQU1PcGVyYXRpb25Db2xsZWN0aW9uAENyZWF0ZVBsYW5hck1pbGxp"+
        "bmdCdWlsZGVyAGdldF9Qb3N0VG9vbFBhdGhFeGl0AG9wX0luZXF1YWxpdHkAVG9vbEF4aXNGaXhlZABnZXRfVG9vbEF4aXNGaXgAZ2V0X1Rvb2xBeGlzVHlwZQBUb29s"+
        "QXhpc0Jhc2UARGlyZWN0aW9uAGdldF9WZWN0b3IATWlsbE9wZXJhdGlvbkJ1aWxkZXIATWlsbEN1dFBhcmFtZXRlcnMAZ2V0X0N1dFBhcmFtZXRlcnMAU3RlcG92ZXJC"+
        "dWlsZGVyAGdldF9CbmRTdGVwb3ZlcgBnZXRfTm9uQ3V0dGluZ0J1aWxkZXIAZ2V0X0FkZGl0aW9uYWxQYXNzZXMAZ2V0X1VzZVByZXZpb3VzMmRJcHcAZ2V0X0N1dFdh"+
        "bGxzT25seQBnZXRfWmRlcHRoT2Zmc2V0AEN1dFBhcmFtZXRlcnMAZ2V0X1BhcnRTdG9jawBnZXRfRmxvb3JTdG9jawBDdXREaXJlY3Rpb24AZ2V0X0N1dERpcmVjdGlv"+
        "bgBnZXRfVHlwZQBDdXRQYXJhbWV0ZXJzUGF0dGVybkRpcmVjdGlvblR5cGVzAGdldF9QYXR0ZXJuRGlyZWN0aW9uAFN0ZXBvdmVyVHlwZXMAZ2V0X1N0ZXBvdmVyVHlw"+
        "ZQBnZXRfUGVyY2VudFRvb2xGbGF0QnVpbGRlcgBnZXRfRGlzdGFuY2VCdWlsZGVyAGdldF9DdXRMZXZlbABDb3JuZXJDb250cm9sQnVpbGRlcgBnZXRfQ29ybmVyQ29u"+
        "dHJvbABTbW9vdGhpbmdPcHRpb25zAGdldF9TbW9vdGhpbmdPcHRpb24AZ2V0X0ZpbGxldGluZ1JhZGl1cwBCb3VuZGFyeVBsYW5hck1pbGwAZ2V0X0JsYW5rQm91bmRh"+
        "cnkAQm91bmRhcnkAQm91bmRhcnlTZXRMaXN0AGdldF9Cb3VuZGFyeUxpc3QAQm91bmRhcnlTZXQARmluZEl0ZW0AVG9vbFNpZGVUeXBlcwBnZXRfVG9vbFNpZGUAZ2V0"+
        "X0N1c3RvbU9mZnNldABnZXRfQmxhbmtTdG9jawBnZXRfRmVlZHNCdWlsZGVyAGdldF9SZXRyYWN0QXJlYUJ1aWxkZXIAZ2V0X1JldHJhY3RGaW5hbEJ1aWxkZXIAZ2V0"+
        "X0ZlZWREZXBhcnR1cmVCdWlsZGVyAGdldF9DbGVhcmFuY2VCdWlsZGVyAGdldF9UcmFuc2ZlckNsZWFyYW5jZUJ1aWxkZXIAU3VidHlwZXMAR2V0VHlwZUFuZFN1YnR5"+
        "cGUAPD5jX19EaXNwbGF5Q2xhc3MyAHJpbmcAZGlzdGFuY2VzAHBlcmltZXRlcgBiZXN0AHN0YXRpb24APFdhbGxSYW1wPmJfXzAAQWNvcwBNaWxsVXNlckRlZmluZWQA"+
        "TlhPYmplY3QAQXR0cmlidXRlVHlwZQBIYXNVc2VyQXR0cmlidXRlAEdldEludGVnZXJVc2VyQXR0cmlidXRlAFBsYW5hck1pbGxpbmcAZ2V0X05hbWUAVUZVZG9wAGdl"+
        "dF9VZG9wAEFza09wZXIAVUZPcGVyAGdldF9PcGVyAEFza1BhdGgAb3BfRXF1YWxpdHkAVUZQYXRoAGdldF9QYXRoAEluaXRUb29sUGF0aABTcGluZGxlT24Ac3BlZWQA"+
        "bWF4cnBtAHJhbmdlAFNwaW5kbGVNb2RlAHNwZWVkX2ZsYWcAbWF4cnBtX2ZsYWcAcmFuZ2VfZmxhZwBDcmVhdGVTcGluZGxlT24ATGluZWFyTW90aW9uAHBvc2l0aW9u"+
        "AHRvb2xfYXhpcwBmZWVkX3ZhbHVlAEZlZWRVbml0AGZlZWRfdW5pdABNb3Rpb25UeXBlAENyZWF0ZUxpbmVhck1vdGlvbgBIZWxpY2FsTW90aW9uAHN0YXJ0X3Rvb2xf"+
        "YXhpcwBlbmRfdG9vbF9heGlzAGFyY19heGlzAGFyY19jZW50ZXIAYXJjX3JhZGl1cwB0b2xlcmFuY2UAdGltZXMAU2hhcGUAQ3JlYXRlSGVsaWNhbE1vdGlvbgBDaXJj"+
        "dWxhck1vdGlvbgBDcmVhdGVDaXJjdWxhck1vdGlvbgBFbmRUb29sUGF0aABBcHBlbmRVZGUAUGF0aEV2ZW50AEdldExhc3RFdmVudABHZXRVZGUAc2V0X09wdGlvblRl"+
        "eHQAc2V0X1BhcmFtZXRlckFjdGl2ZQBzZXRfRG91YmxlVmFsdWUAU2V0VWRlAGdldF9OdW1iZXJPZlRvb2xwYXRoRXZlbnRzAENhbVBhdGhNb3Rpb25TaGFwZVR5cGUA"+
        "SXNUb29scGF0aEV2ZW50QU1vdGlvbgBEZWxldGVPbmVFdmVudABHZXRUb29scGF0aEV2ZW50VHlwZQBHZXRQYXRoAFNhdmVQYXRoAFBhdGhMaW5lYXJNb3Rpb24ATmV3"+
        "UGF0aExpbmVhck1vdGlvbgBQYXRoQ2lyY3VsYXJNb3Rpb24ATmV3UGF0aENpcmN1bGFyTW90aW9uAFBhdGhIZWxpeE1vdGlvbgBOZXdQYXRoSGVsaXhNb3Rpb24Ac2V0"+
        "X0VuZFBvaW50AHNldF9Ub29sQXhpcwBzZXRfTW90aW9uVHlwZQBzZXRfSXNDdXN0b21GZWVkcmF0ZQBDYW1QYXRoRmVlZFVuaXRUeXBlAFNldEZlZWRyYXRlAEFwcGVu"+
        "ZExpbmVhck1vdGlvbgBzZXRfQXJjQ2VudGVyAHNldF9BcmNSYWRpdXMAc2V0X0FyY0F4aXMAQ2FtUGF0aERpcgBzZXRfRGlyZWN0aW9uAHNldF9OdW1iZXJPZlJldm9s"+
        "dXRpb25zAEFwcGVuZEhlbGl4TW90aW9uAEFwcGVuZENpcmN1bGFyTW90aW9uAEdldEZpcnN0RXZlbnQAR2V0TmV4dABUcmFuc2llbnRPYmplY3QASXNUb29scGF0aEV2"+
        "ZW50VWRlAGdldF9Eb3VibGVWYWx1ZQBHZXRMaW5lYXJNb3Rpb24AR2V0Q2lyY3VsYXJNb3Rpb24AR2V0SGVsaXhNb3Rpb24AZ2V0X0VuZFBvaW50AEdldEZlZWRyYXRl"+
        "AGdldF9OdW1iZXJPZlJldm9sdXRpb25zAGdldF9BcmNDZW50ZXIAZ2V0X0FyY0F4aXMAZ2V0X0FyY1JhZGl1cwBnZXRfRGlyZWN0aW9uAEFwcGVuZExpbmUAQXBwZW5k"+
        "AFNldEludFZhbHVlAFNldERvdWJsZVZhbHVlAFNldDJkVmFsdWUAU2Vzc2lvbgBHZXRTZXNzaW9uAFBhcnRDb2xsZWN0aW9uAGdldF9QYXJ0cwBnZXRfV29yawBVbmRv"+
        "TWFya0lkAE1hcmtWaXNpYmlsaXR5AFNldFVuZG9NYXJrAElzVG9vbFBhdGhMb2NrZWQAVXNlckRlZmluZWRPcHIAU2V0U3RhdHVzVG9SZWdlbmVyYXRlAEFza1BhdGhF"+
        "eGlzdHMARGVsZXRlVG9vbFBhdGgARGVsZXRlVW5kb01hcmsAR2VuZXJhdGVUb29sUGF0aABHZXRTdGF0dXMAVW5kb1RvTWFyawBBZ2dyZWdhdGVFeGNlcHRpb24AR2V0"+
        "UmVhbFVzZXJBdHRyaWJ1dGUAPFNhdmU+Yl9fMAA8U2F2ZT5iX18xAFVwZGF0ZQBPcHRpb24AU2V0VXNlckF0dHJpYnV0ZQBBY3Rpb25gMgBEbGxJbXBvcnRBdHRyaWJ1"+
        "dGUAdXNlcjMyLmRsbABnZGkzMi5kbGwAa2VybmVsMzIuZGxsAEVudmlyb25tZW50AGdldF9OZXdMaW5lAFJlbW92ZQBTeXN0ZW0uR2xvYmFsaXphdGlvbgBDdWx0dXJl"+
        "SW5mbwBnZXRfSW52YXJpYW50Q3VsdHVyZQBJRm9ybWF0UHJvdmlkZXIAQ29udGFpbnNLZXkAb3BfRXhwbGljaXQAZ2V0X0NhcGFjaXR5AFR5cGUAUnVudGltZVR5cGVI"+
        "YW5kbGUAR2V0VHlwZUZyb21IYW5kbGUATWFyc2hhbABTaXplT2YAZ2V0X0xlbmd0aABTaG93V2luZG93AE51bWJlclN0eWxlcwBUcnlQYXJzZQA8PmNfX0Rpc3BsYXlD"+
        "bGFzczUAYXIAc2MAPERyYXc+Yl9fMwA8PmNfX0Rpc3BsYXlDbGFzczgAQ1MkPD44X19sb2NhbHM2ADxEcmF3PmJfXzQAVG9JbnQ2NABQdHJUb1N0cnVjdHVyZQBBbGxv"+
        "Y0hHbG9iYWwAV3JpdGVJbnQzMgBXcml0ZUludDE2AEdldExhc3RXaW4zMkVycm9yAEdDAEtlZXBBbGl2ZQBGcmVlSEdsb2JhbABVRlVpAGdldF9VaQBHZXREZWZhdWx0"+
        "UGFyZW50AENBTVNlc3Npb24AZ2V0X0NBTVNlc3Npb24AUGF0aERpc3BsYXkAZ2V0X1BhdGhEaXNwbGF5AFNob3dUb29sUGF0aAAuY2N0b3IAZ2V0X0lzQmF0Y2gATGlz"+
        "dGluZ1dpbmRvdwBnZXRfTGlzdGluZ1dpbmRvdwBXcml0ZUxpbmUATlhFeGNlcHRpb24AZ2V0X0Vycm9yQ29kZQBMb2NrVWdBY2Nlc3MAVW5sb2NrVWdBY2Nlc3MAPD5j"+
        "X19EaXNwbGF5Q2xhc3MzAENTJDw+OF9fbG9jYWxzMgBQb2ludEJhc2VNZXRob2QAaG93AHRhZwBhbnN3ZXIAPFBpY2s+Yl9fMABQb2ludENvbnN0cnVjdABCYXNlUGFy"+
        "dABVbml0cwBnZXRfUGFydFVuaXRzAElzQ2FtU2Vzc2lvbkluaXRpYWxpemVkAEdldENhbUV4aXRPYmplY3QAU2V0U3RhdHVzAEFza1Vkb3AAUHVycG9zZQBBc2tQdXJw"+
        "b3NlAEVuY29kaW5nAGdldF9VVEY4AENvbnZlcnQARnJvbUJhc2U2NFN0cmluZwBHZXRTdHJpbmcAAAAAACEdBEMEOwQ1BDIEPgQ5BCAAPgRCBEAENQQ3BD4EOgQuAAEL"+
        "MAAuACMAIwAjAAAHIAAvACAAADsfBEAEPgQyBDUEQARMBEIENQQgAEcEOARBBDsEPgQyBEsENQQgAD8EMARABDAEPAQ1BEIEQARLBC4AAWMoBDAEMwQgAFgAWQAgADQE"+
        "PgQ7BDYENQQ9BCAAMQRLBEIETAQgADEEPgQ7BEwESAQ1BCAAPQRDBDsETwQgADgEIAA0BD4EIAA4ADAAJQAgADQEOAQwBDwENQRCBEAEMAQuAAF/HwRABD4EMgQ1BEAE"+
        "TARCBDUEIAAzBDsEQwQxBDgEPQRDBCwAIAA/BEAEOAQ/BEMEQQQ6BDgEIAA4BCAASAQwBDMEIABaAC4AIAAUBD4EPwRDBEEEOgQwBDUEQgRBBE8EIAA0BD4EIAAxADAA"+
        "MAAwACAAQQQ7BD4EUQQyBC4AAXUXBDAENAQwBDkEQgQ1BCAAPwQ+BDsEPgQ2BDgEQgQ1BDsETAQ9BEsENQQgAD8EPgQ0BDAERwQ4BCwAIAA+BDEEPgRABD4EQgRLBCAA"+
        "OAQgAD0ENQQ+BEIEQAQ4BEYEMARCBDUEOwRMBD0ESwQ5BCAAUgAuAAEhSABlAGwAaQBjAGEAbAAgAEQAaQBhAG0AZQB0AGUAcgAAJ00AaQBuAGkAbQB1AG0AIABSAGEA"+
        "bQBwACAATABlAG4AZwB0AGgAAICXIAAUICAANAQ4BDAEPAQ1BEIEQAQgADIEOAQ9BEIEMAQgAEYENQQ9BEIEQAQwBCAARARABDUENwRLBCAANAQ+BDsENgQ1BD0EIAAx"+
        "BEsEQgRMBCAAMQQ+BDsETARIBDUEIAAwACAAOAQgADwENQQ9BEwESAQ1BCAANAQ4BDAEPAQ1BEIEQAQwBCAARARABDUENwRLBC4AAWFNAGkAbgBpAG0AdQBtACAAUgBh"+
        "AG0AcAAgAEwAZQBuAGcAdABoACAAPQQ1BCAAPAQ+BDYENQRCBCAAMQRLBEIETAQgAD4EQgRABDgERgQwBEIENQQ7BEwEPQQ+BDkELgABRSMEOgQwBDYEOARCBDUEIAA0"+
        "BDsEOAQ9BEMEIAA9BDAEOgQ7BD4EPQQ9BD4EMwQ+BCAAMgRABDUENwQwBD0EOARPBC4AAYDjFAQ7BE8EIAAyBEUEPgQ0BDAEIAA/BD4EIAA0BEMEMwQ1BCAAPQRDBDYE"+
        "PQRLBCAATwB1AHQAdwBhAHIAZAAsACAAMwQ+BEIEPgQyBD4ENQQgADoEQARDBDMEOwQ+BDUEIAA+BEIEMgQ1BEAEQQRCBDgENQQgAEgEOARABDUEIABEBEAENQQ3BEsE"+
        "LAAgAD8EPgQ7BD4ENgQ4BEIENQQ7BEwEPQRLBDkEIABABDAENAQ4BEMEQQQgADgEIABDBDMEPgQ7BCAAPgRCBCAAMQCwACAANAQ+BCAAMQA4ADAAsAAuAAFLFwQwBDQE"+
        "MAQ5BEIENQQgAEMEMwQ+BDsEIAAyBEAENQQ3BDAEPQQ4BE8EIAA+BEIEIAAwACwAMQCwACAANAQ+BCAANAA1ALAALgABIx8EQwRBBEIEMARPBCAAMwQ1BD4EPAQ1BEIE"+
        "QAQ4BE8ELgABRRoEPgQ9BEIEQwRABCAAPQQ1BCAANwQwBDwEOgQ9BEMEQgQgADgEOwQ4BCAAQQQ7BDgESAQ6BD4EPAQgADwEMAQ7BC4AASsdBDUEOgQ+BEAEQAQ1BDoE"+
        "QgQ9BDAETwQgADQEQwQzBDAEIABYAFkALgABLxQEQwQzBDAEIABYAFkAIAA/BEAENQQyBEsESAQwBDUEQgQgADEAOAAwALAALgABgIMhBDUEQgQ6BDAEIAA+BDEEQAQw"+
        "BDEEPgRCBDoEOAQgAEEEOwQ4BEgEOgQ+BDwEIAAyBDUEOwQ4BDoEMAQuACAAHwRABD4EMgQ1BEAETARCBDUEIABIBDAEMwQgAFgAWQAgADgEIABABDAENwQ8BDUEQARL"+
        "BCAAMwRABDAEPQQ4BC4AAYCNIwQ3BDoEOAQ5BCAAPwQ1BEAENQRFBD4ENAQgADIEPQQ1BCAANAQ+BEEEQgRDBD8EPQQ+BDkEIAA+BDEEOwQwBEEEQgQ4BC4AIAASBEsE"+
        "MQQ1BEAEOARCBDUEIABEBEAENQQ3BEMEIAA8BDUEPQRMBEgENQQzBD4EIAA0BDgEMAQ8BDUEQgRABDAELgABgOkeBEEEQgRABD4EMgQ+BDoEIAA4BDsEOAQgAEMENwQ6"+
        "BDAETwQgAD8ENQRABDUEPARLBEcEOgQwBCAAQAQwBDcENAQ1BDsETwQ1BEIEIAA6BDAEQAQ8BDAEPQQgAD0EMAQgAD0ENQQ0BD4EQQRCBEMEPwQ9BEsENQQgADQEOwRP"+
        "BCAAPgQ0BD0EPgQ5BCAAQgQ+BEcEOgQ4BCAAMgRABDUENwQwBD0EOARPBCAANwQ+BD0ESwQuACAAIwQ8BDUEPQRMBEgEOARCBDUEIAA0BDgEMAQ8BDUEQgRABCAARARA"+
        "BDUENwRLBC4AAUcdBDUEQgQgADQEPgQ/BEMEQQRCBDgEPAQ+BDMEPgQgAD8EQwRCBDgEIAA8BDUENgQ0BEMEIAAyBDgEQgQ6BDAEPAQ4BC4AATUgBDAENwRABEsEMgQg"+
        "AEAEMARBBEcEUQRCBD0EPgQzBD4EIAA6BD4EPQRCBEMEQAQwBC4AAUUdBDUEPgQ0BD0EPgQ3BD0EMARHBD0EPgQ1BCAAPwQ1BEAENQRBBDUERwQ1BD0EOAQ1BCAAOgQ+"+
        "BD0EQgRDBEAEMAQuAAGAyxIESwQxBEAEMAQ9BD0ESwQ5BCAAQgQ4BD8EIAA9BDUEIABBBD4EMgQ/BDAENAQwBDUEQgQgAEEEIAA6BD4EPQRCBEMEQAQ+BDwELgAgABIE"+
        "SwQxBDUEQAQ4BEIENQQgAKsAUwBwAGkAcgBhAGwAIABQAG8AYwBrAGUAdAAgALcAIAAQBDIEQgQ+BLsAIAA4BDsEOAQgAKsAHwQ+BCAAOgQ+BD0EQgRDBEAEQwQgAEEE"+
        "IAA+BEEEQgRABD4EMgQ6BDAEPAQ4BLsALgABUyQEQAQ1BDcEMAQgAEEEIAA/BEAEOAQ/BEMEQQQ6BD4EPAQgAD0ENQQgAD8EPgQ8BDUESQQwBDUEQgRBBE8EIAAyBCAA"+
        "OgQwBEAEPAQwBD0ELgABgJUiBD4ERwQ6BDAEIAAyBEAENQQ3BDAEPQQ4BE8EIAA/BD4EPwQwBDsEMAQgAD0EMAQgAD4EQQRCBEAEPgQyBD4EOgQsACAANwQwBCAAMwRA"+
        "BDAEPQQ4BEYEQwQgADgEOwQ4BCAAQQQ7BDgESAQ6BD4EPAQgADEEOwQ4BDcEOgQ+BCAAOgQgAEEEQgQ1BD0EOgQ1BC4AAYClEgQ4BD0EQgQ+BDIEMARPBCAAOwQ4BD0E"+
        "OARPBCAANwQwBDQENQQyBDAENQRCBCAAMwRABDAEPQQ4BEYEQwQuACAAIwQ8BDUEPQRMBEgEOARCBDUEIABABDAENAQ4BEMEQQQgADIEOAQ9BEIEMAQgADgEOwQ4BCAA"+
        "MgRLBDEENQRABDgEQgQ1BCAANARABEMEMwRDBE4EIABCBD4ERwQ6BEMELgABgKsdBDAEOgQ7BD4EPQQ9BD4ENQQgADIEQAQ1BDcEMAQ9BDgENQQgAD8ENQRABDUEQQQ1"+
        "BDoEMAQ1BEIEIABBBEIENQQ9BDoEQwQgADgEOwQ4BCAAPgRBBEIEQAQ+BDIEPgQ6BC4AIAAYBDcEPAQ1BD0EOARCBDUEIAA0BDsEOAQ9BEMELAAgAEMEMwQ+BDsEIABY"+
        "AFkAIAA4BDsEOAQgAEIEPgRHBDoEQwQuAAFBHQQ1BCAAQwQ0BDAEOwQ+BEEETAQgAD8EPgRBBEIEQAQ+BDgEQgRMBCAAQgRABDAENQQ6BEIEPgRABDgETgQuAAFfEQQ+"+
        "BDsENQQ1BCAAMwAwADAAIAAwADAAMAAgADQEMgQ4BDYENQQ9BDgEOQQuACAAIwQyBDUEOwQ4BEcETARCBDUEIABIBDAEMwQgAFgAWQAgADgEOwQ4BCAAWgAuAAE/HQQ1"+
        "BEIEIAA9BDAEQARDBDYEPQQ+BDMEPgQgADIEOARCBDoEMAQgADQEOwRPBCAASQBuAHcAYQByAGQALgABfx0ENQQgAEMENAQwBDsEPgRBBEwEIAA3BDAEPAQ6BD0EQwRC"+
        "BEwEIAA9BDAEQARDBDYEPQRLBDkEIAA/BEAEPgRFBD4ENAQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA6BD4EPQRCBEMEQAQgADgEIABIBDAEMwQgAFgAWQAuAAFtFAQ7"+
        "BE8EIABJAG4AdwBhAHIAZAAgADIESwQxBDUEQAQ4BEIENQQgAFIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUALAAgAFAAbAB1AG4AZwBlACAAOAQ7BDgEIABIAGUAbABp"+
        "AGMAYQBsAC4AAYDZEgQ4BD0EQgQgAD0ENQQgAD8EPgQ8BDUESQQwBDUEQgRBBE8EIABDBCAAMgQ9BDUESAQ9BDUEMwQ+BCAAPwRABD4ERQQ+BDQEMAQuACAAIwQ8BDUE"+
        "PQRMBEgEOARCBDUEIABIAGUAbABpAGMAYQBsACAARABpAGEAbQBlAHQAZQByACwAIABBBDwENQQ9BDgEQgQ1BCAAQgQ+BEcEOgRDBCAAOAQ7BDgEIAAyBEsEMQQ1BEAE"+
        "OARCBDUEIABSAGEAbQBwACAAbwBuACAAUwBoAGEAcABlAC4AAUkfBEAEPgQyBDUEQARMBEIENQQgADQEQwQzBEMEIAA9BDAEIAAzBEAEMAQ9BDgERgQ1BCAAPgRCBDIE"+
        "NQRABEEEQgQ4BE8ELgABcxIEPQRDBEIEQAQ4BCAAOgQwBEAEPAQwBD0EMAQgAD0ENQQgAD4EQQRCBDAEOwQ+BEEETAQgAD8EQAQ+BEUEPgQ0BD4EMgQgADIEPQQ1BCAA"+
        "QgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAGAiyEEIABDBEcEUQRCBD4EPAQgAE0AaQBuAGkAbQB1AG0AIABDAGwAZQBhAHIAYQBuAGMAZQAgADIEIAA+"+
        "BEIEMgQ1BEAEQQRCBDgEOAQgAD0ENQRCBCAAPAQ1BEEEQgQwBCAANAQ7BE8EIAA+BD8EQwRBBDoEMAQ9BDgETwQgAEQEQAQ1BDcESwQuAAF9UgBlAGcAaQBvAG4AIABT"+
        "AHQAYQByAHQAIABQAG8AaQBuAHQAcwAgADgEIABTAHQAYQByAHQAIABhAHQAIABBAHIAYwAgAEMAZQBuAHQAZQByACAANwQwBDQEMAROBEIEIABABDAENwQ9BEsENQQg"+
        "AEIEPgRHBDoEOAQuAAGA3x4EPwRDBEEEOgQwBD0EOAQ1BCAARARABDUENwRLBCAAMgRLBEUEPgQ0BDgEQgQgADcEMAQgAD8EQAQ1BDQENQQ7BEsEIAA+BEIEMgQ1BEAE"+
        "QQRCBDgETwQuACAAHwRABD4EMgQ1BEAETARCBDUEIABSAGUAZwBpAG8AbgAgAFMAdABhAHIAdAAgAFAAbwBpAG4AdABzACwAIABTAHQAYQByAHQAIABhAHQAIABBAHIA"+
        "YwAgAEMAZQBuAHQAZQByACAAOAQgAEIAbABhAG4AawAgAFMAdABvAGMAawAuAAGAyRIEIAA+BEIEMgQ1BEAEQQRCBDgEOAQgAD0ENQQgAEUEMgQwBEIEMAQ1BEIEIAA8"+
        "BDUEQQRCBDAEIAA0BDsETwQgAE0AaQBuAGkAbQB1AG0AIABDAGwAZQBhAHIAYQBuAGMAZQAuACAAHwRABD4EMgQ1BEAETARCBDUEIAA3BDAENwQ+BEAEIAAyBCAATwBw"+
        "AGUAbgAgAEEAcgBlAGEAIAA4BCAANAQ4BDAEPAQ1BEIEQAQgAD4EQgQyBDUEQARBBEIEOARPBC4AAYDTHQQwBEcEMAQ7BD4EIAA0BEMEMwQ4BCAAPQQ1BCAAPwQ+BDwE"+
        "NQRJBDAENQRCBEEETwQgAEMEIAA+BEIEMgQ1BEAEQQRCBDgETwQgADgEOwQ4BCAAPwQ1BEAENQRBBDUEOgQwBDUEQgQgADMEQAQwBD0EOARGBEMELgAgACMEPAQ1BD0E"+
        "TARIBDgEQgQ1BCAAUgBhAGQAaQB1AHMAIAA4BDsEOAQgAEEAcgBjACAAQQBuAGcAbABlACAAMgQgAE8AcABlAG4AIABBAHIAZQBhAC4AAWcdBDUEIABDBDQEMAQ7BD4E"+
        "QQRMBCAAQQQ+BD8EQARPBEcETAQgADQEQwQzBEMEIABBBD4EIABBBD8EOARABDAEOwRMBE4EIAA/BD4EIAA6BDAEQQQwBEIENQQ7BEwEPQQ+BDkELgABgK0SBDgEPQRC"+
        "BCAANwQwBDQENQQyBDAENQRCBCAAQQRCBDUEPQQ6BEMEIAA4BDsEOAQgAD4EQQRCBEAEPgQyBD4EOgQuACAAIwQ8BDUEPQRMBEgEOARCBDUEIAA0BDgEMAQ8BDUEQgRA"+
        "BCAAOAQ7BDgEIAA4BDcEPAQ1BD0EOARCBDUEIABSAGUAZwBpAG8AbgAgAFMAdABhAHIAdAAgAFAAbwBpAG4AdABzAC4AAYC9HQQ1BCAAQwQ0BDAEOwQ+BEEETAQgAD8E"+
        "QAQ+BDIENQRBBEIEOAQgADoEMARBBDAEQgQ1BDsETAQ9BEMETgQgADQEQwQzBEMEIAA6BCAAPQQwBEcEMAQ7BEMEIABBBD8EOARABDAEOwQ4BC4AIAAYBDcEPAQ1BD0E"+
        "OARCBDUEIABCBD4ERwQ6BEMEIAAyBEUEPgQ0BDAEIAA4BDsEOAQgADQEOAQwBDwENQRCBEAEIAAyBDgEPQRCBDAELgABPx0ENQQ0BD4EQQRCBDAEQgQ+BEcEPQRLBDkE"+
        "IAA3BDAENwQ+BEAEIABYAFkAIAAyBCAAQgQ+BEcEOgQ1BCAAAUEuACAAHwRABD4EMgQ1BEAETARCBDUEIABSACwAIAA/BEAEOAQ/BEMEQQQ6BCAAOAQgADoEPgQ9BEIE"+
        "QwRABC4AAYCTHgRCBDIENQRABEEEQgQ4BDUEIAA9BDUEIAA+BEEEQgQwBDIEOwRPBDUEQgQgADwENQRBBEIEMAQgADQEOwRPBCAAQQQ/BDgEQAQwBDsEOAQgAEEEIABN"+
        "BEIEOAQ8BCAAOAQ9BEEEQgRABEMEPAQ1BD0EQgQ+BDwEIAA4BCAAPwRABDgEPwRDBEEEOgQ+BDwELgABTyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAAyBDgEQgQ6"+
        "BD4EMgQuACAAIwQyBDUEOwQ4BEcETARCBDUEIABIBDAEMwQgAFgAWQAuAAFBIQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgAEgEMAQzBD4EMgQgADQEOwRPBCAAQQQ/"+
        "BDgEQAQwBDsEOAQuAAErIQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgADIEOARCBDoEPgQyBC4AAWskBDgEOgRBBDgEQAQ+BDIEMAQ9BD0ESwQ5BCAAUgAgAEEEOwQ4"+
        "BEgEOgQ+BDwEIAA8BDAEOwQgADQEOwRPBCAANAQwBD0EPQQ+BDMEPgQgAEMEMwQ7BDAEIAA6BDAEQAQ8BDAEPQQwBC4AARMdBDAEIAAyBDgEQgQ6BDUEIAABUyAARAQ4"+
        "BDoEQQQ4BEAEPgQyBDAEPQQ9BEsEOQQgAFIAIAA9BDUEIAA/BD4EPAQ1BEkEMAQ1BEIEQQRPBC4AIAAcBDAEOgRBBDgEPARDBDwEIAABPSAAPAQ8BC4AIAAYBEEEPwQ+"+
        "BDsETAQ3BEMEOQRCBDUEIAAwBDQEMAQ/BEIEOAQyBD0ESwQ5BCAAUgAuAAGAhyMEMwQ+BDsEIAA6BD4EPQRCBEMEQAQwBCAAPQQ1BCAAMgQ8BDUESQQwBDUEQgQgAEQE"+
        "OAQ6BEEEOARABD4EMgQwBD0EPQRLBDkEIABSAC4AIAASBEsEMQQ1BEAEOARCBDUEIAAwBDQEMAQ/BEIEOAQyBD0ESwQ5BCAAQAQ1BDYEOAQ8BC4AAVckBDgEOgRBBDgE"+
        "QAQ+BDIEMAQ9BD0ESwQ5BCAAUgAgAD0EMARABEMESAQwBDUEQgQgADcEMAQ3BD4EQAQgADQEPgQgAD4EQQRCBEAEPgQyBDoEMAQuAAFXHQQ1BCAAPgRBBEIEMAQ7BD4E"+
        "QQRMBCAAPAQ1BEEEQgQwBCAANAQ7BE8EIAA/BEAEPgRFBD4ENAQwBCAARgQ1BD0EQgRABDAEIABEBEAENQQ3BEsELgABUyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4E"+
        "IAA6BD4EPQRCBEMEQAQ+BDIELgAgACMEMgQ1BDsEOARHBEwEQgQ1BCAASAQwBDMEIABYAFkALgABgIMhBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAMgQ4BEIEOgQ+"+
        "BDIELgAgACMEMgQ1BDsEOARHBEwEQgQ1BCAASAQwBDMEIAA4BDsEOAQgADIESwQxBDUEQAQ4BEIENQQgADwENQQ9BEwESARDBE4EIAA+BDEEOwQwBEEEQgRMBC4AAT0d"+
        "BDUEIAA9BDAEOQQ0BDUEPQQ+BCAANAQ+BEEEQgRDBD8EPQRLBEUEIAA6BD4EPQRCBEMEQAQ+BDIELgABSR0ENQQgAD0EMAQ5BDQENQQ9BCAAMgQ9BDUESAQ9BDgEOQQg"+
        "ADoEPgQ9BEIEQwRABCAANAQ7BE8EIABJAG4AdwBhAHIAZAAuAAFpHgQxBD0EMARABEMENgQ1BD0EPgQgAEEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAA+BEEEQgQw"+
        "BEIEOgQ+BDIELgAgACMEPAQ1BD0ETARIBDgEQgQ1BCAASAQwBDMEIABYAFkALgABdyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAA/BEAEPgQyBDUEQAQ+BDoEIABB"+
        "BD8EOARABDAEOwQ4BC4AIAAfBEAEPgQyBDUEQARMBEIENQQgADQEPgQ/BEMEQQQ6BDgEIAA4BCAASAQwBDMEIABYAFkALgABgK0dBDUEIABDBDQEMAQ7BD4EQQRMBCAA"+
        "QwQ7BD4ENgQ4BEIETAQgAEEEPwQ4BEAEMAQ7BEwEIAAyBCAANAQ+BD8EQwRBBDoEIAA4BCAAOwQ4BDwEOARCBCAANAQyBDgENgQ1BD0EOAQ5BC4AIAAfBEAEPgQyBDUE"+
        "QARMBEIENQQgAEgEMAQzBCAAWABZACAAOAQgAEkAbgB0AG8AbAAvAE8AdQB0AHQAbwBsAC4AAUUfBEAEPgQyBDUEQARMBEIENQQgAD0EMARHBDAEOwRMBD0EQwROBCAA"+
        "QgQ+BEcEOgRDBCAAQQQ/BDgEQAQwBDsEOAQuAAFBEgRLBDEENQRABDgEQgQ1BCAAMwRABEMEPwQ/BEMEIAAzBDUEPgQ8BDUEQgRABDgEOAQgAEEEIABNAEMAUwAuAAEv"+
        "IwRBBEIEMAQ9BD4EMgRDBCAAQgRABDUEMQRDBDUEQgRBBE8EIABNAEMAUwAuAAErHQQ1BDoEPgRABEAENQQ6BEIEPQRLBDUEIAA+BEEEOAQgAE0AQwBTAC4AATFQAGEA"+
        "cgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAsACAAOgQ+BD0EQgRDBEAEIAABBS4AIAAAOx0ENQQ4BDcEMgQ1BEEEQgQ9BEsEOQQgAEIEOAQ/BCAAPwQ7BD4EQQQ6BD4E"+
        "QQRCBDgEIABOAFgAIAABAy4AAICTHQQ1BDoEPgRABEAENQQ6BEIEPQQwBE8EIAA/BDsEPgRBBDoEPgRBBEIETAQuACAAIwQ6BDAENgQ4BEIENQQgAD8EOwQ+BEEEOgQ+"+
        "BEEEQgRMBCwAIAA/BDAEQAQwBDsEOwQ1BDsETAQ9BEMETgQgAFgAWQAgADIESwQxBEAEMAQ9BD0EPgQ5BCAATQBDAFMALgABgNcfBDsEPgRBBDoEPgRBBEIETAQgAD0E"+
        "MAQ6BDsEPgQ9BDUEPQQwBCAAPgRCBD0EPgRBBDgEQgQ1BDsETAQ9BD4EIABYAFkAIAAyBEsEMQRABDAEPQQ9BD4EOQQgAE0AQwBTAC4AIAAfBEAEPgQyBDUEQARMBEIE"+
        "NQQgAFMAcABlAGMAaQBmAHkAIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADgEIABNAEMAUwAuACAAHQQ+BEAEPAQwBDsETAQgADIEIABNAEMAUwAgACgA"+
        "AQVHADcAAAUsACAAAAUpAC4AAEcXBDAENAQwBDkEQgQ1BCAARgBsAG8AbwByACAAMgQgAD4EOgQ9BDUEIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUAC4AAXMfBDsE"+
        "PgRBBDoEPgRBBEIETAQgAEYAbABvAG8AcgAgADQEPgQ7BDYEPQQwBCAAMQRLBEIETAQgAD8EMARABDAEOwQ7BDUEOwRMBD0EMAQgAFgAWQAgADIESwQxBEAEMAQ9BD0E"+
        "PgQ5BCAATQBDAFMALgABLx8EQAQ+BDIENQRABEwEQgQ1BCAAMgRLBEEEPgRCBEMEIABGAGwAbwBvAHIALgABgnUSBCAAUwBwAGUAYwBpAGYAeQAgAFAAYQByAHQAIABC"+
        "AG8AdQBuAGQAYQByAGkAZQBzACAAMgRLBDEENQRABDgEQgQ1BCAAMgQ1BEAERQQ9BDgENQQgADoEQAQ+BDwEOgQ4BCAAOgQwBEAEPAQwBD0EMAQgADgEIAA+BEEEQgRA"+
        "BD4EMgQ6BD4EMgQgADgEOwQ4BCAAMwRABDAEPQRMBCAANAQ9BDAEIABBBCAAPwQ7BD4EQQQ6BD4EQQRCBEwETgQgADMEQAQwBD0EOARGBCAAPQQwBCAAMgRLBEEEPgRC"+
        "BDUEIAAyBDUEQARFBDAELgAgABQEOwRPBCAAMgQ9BDUESAQ9BDUEOQQgADoEQAQ+BDwEOgQ4BCAAPAQ+BDYEPQQ+BCAAPgRBBEIEMAQyBDgEQgRMBCAAVABvAG8AbAAg"+
        "AFMAaQBkAGUAIAA9ACAASQBuAHMAaQBkAGUALgAgABIEPQRDBEIEQAQ1BD0EPQQ4BDUEIAA6BD4EPQRCBEMEQARLBCAAOARBBDoEOwROBEcEMAROBEIEQQRPBC4AIAAU"+
        "BDsETwQgADIERQQ+BDQEMAQgAEcENQRABDUENwQgADMEPgRCBD4EMgQ+BDUEIAA+BEIEMgQ1BEAEQQRCBDgENQQgAEMEOgQwBDYEOARCBDUEIAA1BDMEPgQgAD4EQgQ0"+
        "BDUEOwRMBD0EPgQgADIEIABCAGwAYQBuAGsAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AIAAUBD0EPgQgAEMEOgQwBDYEOARCBDUEIABHBDUEQAQ1BDcEIABTAHAAZQBj"+
        "AGkAZgB5ACAARgBsAG8AbwByAC4AASkSBEsEQAQ+BDYENAQ1BD0EPQQwBE8EIAAzBEAEMAQ9BDgERgQwBC4AAYCzHQRDBDYENQQ9BCAAPgQ0BDgEPQQgAD0EMARABEME"+
        "NgQ9BEsEOQQgADoEPgQ9BEIEQwRABC4AIAAeBEEEQgRABD4EMgQ6BDgEIAA0BD4EOwQ2BD0ESwQgADsENQQ2BDAEQgRMBCAAMgQ9BEMEQgRABDgEIAA4BCAAPQQ1BCAA"+
        "QQQ+BDQENQRABDYEMARCBEwEIAA0BEAEQwQzBDgERQQgADoEPgQ9BEIEQwRABD4EMgQuAAFbIQQ7BDgESAQ6BD4EPAQgAEEEOwQ+BDYEPQRLBDUEIAAzBEAEMAQ9BDgE"+
        "RgRLBC4AIAAjBD8EQAQ+BEEEQgQ4BEIENQQgADMENQQ+BDwENQRCBEAEOAROBC4AAUEdBDAEOwQ+BDYENQQ9BDgENQQgAEAEUQQxBDUEQAQgAFAAYQByAHQAIABCAG8A"+
        "dQBuAGQAYQByAGkAZQBzAC4AAUUTBEAEMAQ9BDgERgRLBCAAOgQwBEEEMAROBEIEQQRPBCAAOAQ7BDgEIAA/BDUEQAQ1BEEENQQ6BDAETgRCBEEETwQuAAGApUIAbABh"+
        "AG4AawAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgAgABIESwQxBDUEQAQ4BEIENQQgAEIEPgQ7BEwEOgQ+BCAAPgQ0BDgEPQQgADcEMAQ6BEAESwRCBEsEOQQgADoEQARD"+
        "BDMEOwRLBDkEIAA6BD4EPQRCBEMEQAQgADMEPgRCBD4EMgQ+BDMEPgQgAD4EQgQyBDUEQARBBEIEOARPBC4AAUkdBEMENgQ9BDAEIAA+BDoEQARDBDYEPQQ+BEEEQgRM"+
        "BCAAMwQ+BEIEPgQyBD4EMwQ+BCAAPgRCBDIENQRABEEEQgQ4BE8ELgABOxIERQQ+BDQEIABHBDUEQAQ1BDcEIABCAGwAYQBuAGsAIABCAG8AdQBuAGQAYQByAGkAZQBz"+
        "AC4AIAABH1AAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAAAhQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAAgIUUBDsETwQgADMEPgRCBD4EMgQ+BDME"+
        "PgQgAD4EQgQyBDUEQARBBEIEOARPBCAAQwQ6BDAENgQ4BEIENQQgAEEEQgQ+BEAEPgQ9BEMEIABPAHUAdABzAGkAZABlACAAKAA8BDAEQgQ1BEAEOAQwBDsEIABBBD0E"+
        "MARABEMENgQ4BCkALgABQx4EQgQ6BEAESwRCBDAETwQgADMEQAQwBD0EOARGBDAEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAGA4RQEOwRPBCAATQBJ"+
        "AEwATABfAFUAUwBFAFIAIABWADEALgAwADMAIAA4BEEEPwQ+BDsETAQ3BEMEOQRCBDUEIAAwBDIEQgQ+BDwEMARCBDgERwQ1BEEEOgRDBE4EIAA/BDsEPgRBBDoEPgRB"+
        "BEIETAQgADMEQAQwBD0EOARGBC4AIAASBCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAgADwEPgQ2BD0EPgQgADcEMAQ0BDAEQgRMBCAAPwQ7BD4EQQQ6BD4EQQRC"+
        "BEwEIAAyBEAEQwRHBD0EQwROBC4AAT0fBEMEQQRCBDAETwQgAEEEQgRABD4EOgQwBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABXR0ENQQgAD0EMAQ5"+
        "BDQENQQ9BDAEIAA4BEEERQQ+BDQEPQQwBE8EIAAzBDUEPgQ8BDUEQgRABDgETwQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AAX0YBEEEPwQ+BDsETAQ3"+
        "BEMEOQRCBDUEIABGBDUEPwQ+BEcEOgQ4BCAAPwQ+BDsEPQRLBEUEIABABFEEMQQ1BEAEIAA4BDsEOAQgADoEQAQ4BDIESwRFBCAAMgQgAFAAYQByAHQAIABCAG8AdQBu"+
        "AGQAYQByAGkAZQBzAC4AAYCpFAQ7BE8EIAAyBEUEPgQ0BDAEIAA/BD4EIAA0BEMEMwQ1BCAAMgRLBDEENQRABDgEQgQ1BCAAPgQ6BEAEQwQ2BD0EPgRBBEIETAQgADgE"+
        "OwQ4BCAARgQ1BD8EPgRHBDoEQwQgADoEQARDBDMEPgQyBEsERQQgAEAEUQQxBDUEQAQgADMEPgRCBD4EMgQ+BDMEPgQgAD4EQgQyBDUEQARBBEIEOARPBC4AAVsfBEAE"+
        "PgQyBDUEQARMBEIENQQgADoEPgQ+BEAENAQ4BD0EMARCBEsEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAsACAAOgQ+BD0EQgRDBEAEIAABdS4AIAASBEsE"+
        "MQQ1BEAEOARCBDUEIAA/BDsEPgRBBDoEQwROBCAARgQ1BD8EPgRHBDoEQwQsACAAPwQwBEAEMAQ7BDsENQQ7BEwEPQRDBE4EIABYAFkAIAAyBEsEMQRABDAEPQQ9BD4E"+
        "OQQgAE0AQwBTAC4AAYClLQQ7BDUEPAQ1BD0EQgRLBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA9BDAERQQ+BDQETwRCBEEETwQgAD0EMAQgAEAEMAQ3"+
        "BD0ESwRFBCAAMgRLBEEEPgRCBDAERQQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA/BDsEPgRBBDoEPgRBBEIETAQgADoEPgQ9BEIEQwRABDAEIAABLRIESwRABD4ENgQ0"+
        "BDUEPQQ9BD4ENQQgAEAENQQxBEAEPgQgADQEPQQwBC4AAT0dBDUEPgQ0BD0EPgQ3BD0EMARHBD0ESwQ5BCAAQQRCBEsEOgQgADMEQAQwBD0EOARGBCAANAQ9BDAELgAB"+
        "gIkgBDAENwRABEsEMgQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AIAAfBEAEPgQyBDUEQARMBEIENQQsACAARwRCBD4EIAAyBEsEMQRABDAEPQRLBCAA"+
        "RgQ1BDsESwQ1BCAAQARRBDEEQAQwBCAAOAQgADoEQAQ4BDIESwQ1BC4AAYCJGgQwBDYENAQwBE8EIABBBEIEQAQ+BDoEMAQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQBy"+
        "AGkAZQBzACAANAQ+BDsENgQ9BDAEIAA3BDAENAQwBDIEMARCBEwEIAA+BDQEOAQ9BCAANwQwBDwEOgQ9BEMEQgRLBDkEIAA6BD4EPQRCBEMEQAQuAAF9FAQ7BE8EIAA+"+
        "BD8ENQRABDAERgQ4BDgEIABWADEALgAwADMAIAA/BEAEPgQyBDUEQARMBEIENQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAMwRABEMEPwQ/BEsEIAAz"+
        "BDUEPgQ8BDUEQgRABDgEOAQuAAFBHQQ1BD8EPgQ7BD0ESwQ1BCAANAQwBD0EPQRLBDUEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAGBARIEIABNAGEA"+
        "aQBuACAAkiEgAEMAdQB0ACAAUABhAHQAdABlAHIAbgAgADIESwQxBDUEQAQ4BEIENQQgAEYAbwBsAGwAbwB3ACAAUABhAHIAdAAgADgEOwQ4BCAARgBvAGwAbABvAHcA"+
        "IABQAGUAcgBpAHAAaABlAHIAeQAuACAAJAQ+BEAEPARDBCAAQQQ/BDgEQAQwBDsEOAQgADwEPgQ0BEMEOwRMBCAAPgQ/BEAENQQ0BDUEOwRPBDUEQgQgAD8EPgQgADME"+
        "QAQwBD0EOARGBDAEPAQuACAAGgQ+BDQEIABDAHUAdAAgAFAAYQB0AHQAZQByAG4AIABOAFgAIAABJXEAbQBfAHMAcABpAHIAYQBsAF8AcwBlAHQAdABpAG4AZwBzAAAd"+
        "YwBvAG0AbQBhAG4AZABfAHMAdABhAHQAdQBzAAARSQBuAGEAYwB0AGkAdgBlAACBExIEIAAxBDsEPgQ6BDUEIABTAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0ACAAPgRB"+
        "BEIEMAQyBEwEQgQ1BCAAUwB0AGEAdAB1AHMAIAA9ACAASQBuAGEAYwB0AGkAdgBlAC4AIAASBCAAPQQ+BDIESwRFBCAAPgQ/BDUEQAQwBEYEOARPBEUEIAA+BD0EIAA9"+
        "BDAERQQ+BDQEOARCBEEETwQgADIEIABNAGEAaQBuACAAkiEgAFMAdABhAHIAdAAgAEUAdgBlAG4AdABzAC4AIAATBDAEOwQ+BEcEOgQ4BCAANAQ1BDkEQQRCBDIEQwRO"+
        "BEIEIAA4BCAAPwRABDgEIABJAG4AYQBjAHQAaQB2AGUALgABdxIEIABTAHQAYQByAHQAIABvAGYAIABQAGEAdABoACAARQB2AGUAbgB0AHMAIAA+BEEEQgQwBDIETARC"+
        "BDUEIAA+BDQEPQQ+BCAAQQQ+BDEESwRCBDgENQQgAFMAcABpAHIAYQBsACAAUABvAGMAawBlAHQALgABgOsSBCAAUwB0AGEAcgB0ACAAbwBmACAAUABhAHQAaAAgAEUA"+
        "dgBlAG4AdABzACAANAQ+BDEEMAQyBEwEQgQ1BCAAUwBwAGkAcgBhAGwAIABQAG8AYwBrAGUAdAAgAEEEPgQgAEEEQgQwBEIEQwRBBD4EPAQgAEkAbgBhAGMAdABpAHYA"+
        "ZQAgADgEOwQ4BCAAQQQ+BDcENAQwBDkEQgQ1BCAAPgQ/BDUEQAQwBEYEOAROBCAAOAQ3BCAAPQQ+BDIEPgQzBD4EIABIBDAEMQQ7BD4EPQQwBCAAUQBNAF8AUwBQAEkA"+
        "UgBBAEwALgABHXAAcgBvAGcAcgBlAHMAcwBpAHYAZQBfAHgAeQAAGWwAaQBuAGUAYQByAF8AaABlAGwAaQB4AABdIAAUICAANwQwBDQEMAQ5BEIENQQgADcEPQQwBEcE"+
        "NQQ9BDgENQQgADIEIAA8BDwEIAA4BDsEOAQgACUAIAA0BDgEMAQ8BDUEQgRABDAEIABEBEAENQQ3BEsELgABI0YAZQBlAGQAcwAgACYAIABTAHAAZQBlAGQAcwAgAJIh"+
        "IAABIy4AIAASBEsEMQQ1BEAEOARCBDUEIAA8BDwELwA8BDgEPQQBAQAVIAA4BDsEOAQgACUAIABDAHUAdAABJy4AIAAfBEAEPgQyBDUEQARMBEIENQQgAD8EPgQ0BDAE"+
        "RwRDBC4AAYCrHwRABD4EMgQ1BEAETARCBDUEIABGAGUAZQBkAHMAIAAmACAAUwBwAGUAZQBkAHMALgAgAB0EQwQ2BD0ESwQgADAEOgRCBDgEMgQ9BEsENQQgAD4EMQQ+"+
        "BEAEPgRCBEsEIAAyBCAAUgBQAE0AIAA4BCAAMgRABDAESQQ1BD0EOAQ1BCAAPwQ+BCAARwQwBEEEPgQyBD4EOQQgAEEEQgRABDUEOwQ6BDUELgABYR8EQAQ+BDIENQRA"+
        "BEwEQgQ1BCAAPAQwBDoEQQQ4BDwEMAQ7BEwEPQRLBDUEIAA+BDEEPgRABD4EQgRLBCAAMgQgAEYAZQBlAGQAcwAgACYAIABTAHAAZQBlAGQAcwAuAAF5HgRCBDoEOwRO"+
        "BEcEOARCBDUEIAA+BD8EQgQ4BDwEOAQ3BDAERgQ4BE4EIAA/BD4ENAQwBEcEOAQgAD8EQAQ4BCAARwBlAG4AZQByAGEAdABlACAANAQ7BE8EIABTAFAASQBSAEEATABf"+
        "AFAATwBDAEsARQBUAC4AAQdDAHUAdAAADUUAbgBnAGEAZwBlAAARQQBwAHAAcgBvAGEAYwBoAAAPUgBlAHQAcgBhAGMAdAAAH0YAaQBuAGEAbAAgAJIhIABSAGUAdABy"+
        "AGEAYwB0AAFJIAAUICAANAQ7BE8EIAA+BEIEMgQ+BDQEMAQgADIESwQxBDUEQAQ4BEIENQQgAEEAcgBjACAAOAQ7BDgEIABMAGkAZgB0AC4AARMgAJIhIABSAGEAZABp"+
        "AHUAcwABEyAAkiEgAEgAZQBpAGcAaAB0AAEpIACSISAATQBpAG4AaQBtAHUAbQAgAEMAbABlAGEAcgBhAG4AYwBlAAGAiyAAkiEgAE0AaQBuAGkAbQB1AG0AIABDAGwA"+
        "ZQBhAHIAYQBuAGMAZQAuACAAEgRLBDEENQRABDgEQgQ1BCAATgBvAG4AZQAsACAARQB4AHQAZQBuAGQAIABPAG4AbAB5ACAAOAQ7BDgEIABFAHgAdABlAG4AZAAgAGEA"+
        "bgBkACAAVAByAGkAbQAuAAGApSAAFCAgAEMEOgQwBDYEOARCBDUEIAA/BD4EOwQ+BDYEOARCBDUEOwRMBD0ESwQ5BCAAQAQwBDQEOARDBEEELAAgAEMEMwQ+BDsEIAA+"+
        "BEIEIAAxACAANAQ+BCAAMQA4ADAAsAAsACAAMgRLBEEEPgRCBEMEIAA4BCAANwQwBDcEPgRABCAAPQQ1BCAAPAQ1BD0ETARIBDUEIAA9BEMEOwRPBC4AAYCbIACSISAA"+
        "QQByAGMALgAgABIEIABGAGUAZQBkAHMAIAAmACAAUwBwAGUAZQBkAHMAIAA3BDAENAQwBDkEQgQ1BCAAQAQwBDEEPgRHBEMETgQgAD8EPgQ0BDAERwRDBCAAUgBlAHQA"+
        "cgBhAGMAdAAgADQEOwRPBCAANAQyBDgENgQ1BD0EOARPBCAAPwQ+BCAANARDBDMENQQuAAF/FAQ7BE8EIABDAGwAZQBhAHIAYQBuAGMAZQAgAEMEOgQwBDYEOARCBDUE"+
        "IAA/BDsEPgRBBDoEPgRBBEIETAQsACAAPwQwBEAEMAQ7BDsENQQ7BEwEPQRDBE4EIABYAFkAIAAyBEsEMQRABDAEPQQ9BD4EOQQgAE0AQwBTAC4AAYCDFAQ7BE8EIABD"+
        "AGwAZQBhAHIAYQBuAGMAZQAgADIESwQxBDUEQAQ4BEIENQQgAEEAdQB0AG8AbQBhAHQAaQBjACAAOAQ7BDgEIABQAGwAYQBuAGUAIAAyBCAAPgQ/BDUEQAQwBEYEOAQ4"+
        "BCAAOwQ4BDEEPgQgADIEIABNAEMAUwAuAAGAkR8EOwQ+BEEEOgQ+BEEEQgRMBCAAQwBsAGUAYQByAGEAbgBjAGUAIAA0BD4EOwQ2BD0EMAQgADEESwRCBEwEIAAyBEsE"+
        "SAQ1BCAAMwRABDAEPQQ4BEYEIAA4BCAAMwQwBDEEMARABDgEQgQ+BDIEIAA0BDUEQgQwBDsEOAQuACAAWgAgADIEIABNAEMAUwAgAAENMAAuACMAIwAjACMAAA8sACAA"+
        "MgQ1BEAERQQgAAFrHgRCBDoEOwROBEcEOARCBDUEIABDAHUAdABjAG8AbQAuACAAIQQ/BDgEQAQwBDsETAQgAEMENgQ1BCAAQwRHBDgEQgRLBDIEMAQ1BEIEIABABDAE"+
        "NAQ4BEMEQQQgAEQEQAQ1BDcESwQuAAGAoSMEMQQ1BEAEOARCBDUEIABQAHIAZQBkAHIAaQBsAGwAIABQAG8AaQBuAHQAcwAuACAAFAQ7BE8EIAA8BDUEQQRCBDAEIAAy"+
        "BEUEPgQ0BDAEIAA3BDAENAQwBDkEQgQ1BCAAPgQ0BD0EQwQgAEIEPgRHBDoEQwQgAFIAZQBnAGkAbwBuACAAUwB0AGEAcgB0ACAAUABvAGkAbgB0AHMALgABgNMSBCAA"+
        "TgBvAG4AIABDAHUAdAB0AGkAbgBnACAATQBvAHYAZQBzACAAPgRBBEIEMAQyBEwEQgQ1BCAAPgQ0BDgEPQQgAEIEOAQ/BCAAMgRFBD4ENAQwBCAANAQ7BE8EIAAyBEEE"+
        "NQRFBCAAQwRABD4EMgQ9BDUEOQQuACAAFAQ7BE8EIAA/BDUEQAQyBD4EMwQ+BCAAMgRFBD4ENAQwBCAAMgRLBDEENQRABDgEQgQ1BCAAUwBhAG0AZQAgAGEAcwAgAEQA"+
        "ZQBmAGEAdQBsAHQALgABgKEUBDsETwQgADIERQQ+BDQEMAQgAEcENQRABDUENwQgAD4EQgQyBDUEQARBBEIEOAQ1BCAAQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBp"+
        "AGUAcwAgADIESwQxBDUEQAQ4BEIENQQgAFAAYQB0AHQAZQByAG4AIABEAGkAcgBlAGMAdABpAG8AbgAgAJIhIABPAHUAdAB3AGEAcgBkAC4AAYCfSQBuAGkAdABpAGEA"+
        "bAAgAE8AcABlAG4AIABBAHIAZQBhACAAkiEgAFMAYQBtAGUAIABhAHMAIABEAGUAZgBhAHUAbAB0AC4AIAASBEUEPgQ0BCAAPwQ+BCAANARDBDMENQQgAD8EQAQ4BDwE"+
        "NQQ9BE8ENQRCBEEETwQgAD0EMAQgADoEMAQ2BDQEPgQ8BCAAQwRABD4EMgQ9BDUELgABgMEUBDsETwQgADMEPgRCBD4EMgQ+BDMEPgQgAD4EQgQyBDUEQARBBEIEOARP"+
        "BCAAMgQgAEIAbABhAG4AawAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAAyBEsEMQQ1BEAEOARCBDUEIABOAG8AbgAgAEMAdQB0AHQAaQBuAGcAIABNAG8AdgBlAHMAIACS"+
        "ISAARQBuAGcAYQBnAGUAIACSISAATwBwAGUAbgAgAEEAcgBlAGEAIACSISAAQQByAGMALgABJU8AcABlAG4AIABBAHIAZQBhACAAkiEgAFIAYQBkAGkAdQBzAAEjTQBp"+
        "AG4AaQBtAHUAbQAgAEMAbABlAGEAcgBhAG4AYwBlAABRHwRABD4EMgQ1BEAETARCBDUEIABNAGkAbgBpAG0AdQBtACAAQwBsAGUAYQByAGEAbgBjAGUAIAAyBCAATwBw"+
        "AGUAbgAgAEEAcgBlAGEALgABgJcUBDsETwQgADMEPgRABDgENwQ+BD0EQgQwBDsETAQ9BD4EOQQgADQEQwQzBDgEIABPAHAAZQBuACAAQQByAGUAYQAgADcEMAQ0BDAE"+
        "OQRCBDUEIAA9BEMEOwQ1BDIESwQ1BCAAUgBhAG0AcAAgAEEAbgBnAGwAZQAgADgEIABTAHcAaQBuAGcAIABBAG4AZwBsAGUALgABgKtOAG8AbgAgAEMAdQB0AHQAaQBu"+
        "AGcAIABNAG8AdgBlAHMAIACSISAARQBuAGcAYQBnAGUAIACSISAAQwBsAG8AcwBlAGQAIABBAHIAZQBhAC4AIAASBEsEMQQ1BEAEOARCBDUEIABIAGUAbABpAGMAYQBs"+
        "ACwAIABSAGEAbQBwACAAbwBuACAAUwBoAGEAcABlACAAOAQ7BDgEIABQAGwAdQBuAGcAZQAuAAGAsU4AbwBuACAAQwB1AHQAdABpAG4AZwAgAE0AbwB2AGUAcwAgAJIh"+
        "IABFAG4AZwBhAGcAZQAuACAAFwQwBDQEMAQ5BEIENQQgADIESwRBBD4EQgRDBCAAMgRFBD4ENAQwBCAAPgRCBCAAPwRABDUENARLBDQEQwRJBDUEMwQ+BCAAQwRABD4E"+
        "MgQ9BE8EIAAoAFAAcgBlAHYAaQBvAHUAcwAgAEwAZQB2AGUAbAApAC4AARtFAG4AZwBhAGcAZQAgAEgAZQBpAGcAaAB0AABXHwRABD4EMgQ1BEAETARCBDUEIAAyBEsE"+
        "QQQ+BEIEQwQgADIERQQ+BDQEMAQgADIEIABOAG8AbgAgAEMAdQB0AHQAaQBuAGcAIABNAG8AdgBlAHMALgABgKkeBEEEQgQwBDIETARCBDUEIAA+BDQEPQRDBCAAQgQ+"+
        "BEcEOgRDBCAAUgBlAGcAaQBvAG4AIABTAHQAYQByAHQAIABQAG8AaQBuAHQAcwAgADgEOwQ4BCAAQwQ0BDAEOwQ4BEIENQQgAEIEPgRHBDoEOAQgADQEOwRPBCAAMAQy"+
        "BEIEPgQ8BDAEQgQ4BEcENQRBBDoEPgQzBD4EIAAyBEUEPgQ0BDAELgABPR8EQAQ+BDIENQRABEwEQgQ1BCAAUgBlAGcAaQBvAG4AIABTAHQAYQByAHQAIABQAG8AaQBu"+
        "AHQAcwAuAAFZHQQ1BDoEPgRABEAENQQ6BEIEPQRLBDUEIAA6BD4EPgRABDQEOAQ9BDAEQgRLBCAAUgBlAGcAaQBvAG4AIABTAHQAYQByAHQAIABQAG8AaQBuAHQAcwAu"+
        "AAGBLxIENQRABEUEIAA6BDAEQAQ8BDAEPQQwBCAANwQwBDQEMARRBEIEIAA/BDsEPgRBBDoEPgRBBEIETAQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4A"+
        "IAASBEsEMQQ1BEAEOARCBDUEIAAyBDUEQARFBD0EOAQ1BCAAOgRABD4EPAQ6BDgEIAA4BDsEOAQgADcEMAQ0BDAEOQRCBDUEIAA/BDsEPgRBBDoEPgRBBEIETAQgAD0E"+
        "MAQgADIENQRABEUEQwQgADcEMAQzBD4EQgQ+BDIEOgQ4BC4AIAASBCAAUwBwAGUAYwBpAGYAeQAgAEYAbABvAG8AcgAgAEMEOgQwBDYEOARCBDUEIAA0BD0EPgQuACAA"+
        "WgAgADMEQAQwBD0EOARGBCAAAREsACAAWgAgADQEPQQwBCAAARUsACAAPwRABDgEPwRDBEEEOgQgAAGA1SgEMAQzBCAAWgAgAD0ENQQgADwEPgQ2BDUEQgQgADEESwRC"+
        "BEwEIAA+BEIEQAQ4BEYEMARCBDUEOwRMBD0ESwQ8BC4AIAAUBDsETwQgAD4ENAQ9BD4EMwQ+BCAAQQQ7BD4ETwQgAEMEIAA0BD0EMAQgADcEMAQ0BDAEOQRCBDUEIABD"+
        "AG8AbQBtAG8AbgAgAEQAZQBwAHQAaAAgAD0AIAAwACAAOAQ7BDgEIAAyBEsEMQQ1BEAEOARCBDUEIABGAGwAbwBvAHIAIABPAG4AbAB5AC4AAYEJEgQgAEMAdQB0ACAA"+
        "RABlAHAAdABoACAAPgRBBEIEMAQyBEwEQgQ1BCAAQgQ+BDsETAQ6BD4EIABDAG8AbQBtAG8AbgAgAEQAZQBwAHQAaAAuACAAHAQ4BD0EOAQ8BDAEOwRMBD0ESwQ5BCAA"+
        "SAQwBDMELAAgAD4EQgQ0BDUEOwRMBD0ESwQ1BCAAPgRCBEEEQgRDBD8ESwQgAEEEMgQ1BEAERQRDBCAAOAQgAEEEPQQ4BDcEQwQgADgEIAA/BEAEOARABDAESQQ1BD0E"+
        "OAQ1BCAAPwRABDgEPwRDBEEEOgQwBCAAPQQ1BCAAPwQ+BDQENAQ1BEAENgQ4BDIEMAROBEIEQQRPBC4AAYDBEgQgAEMAdQB0ACAARABlAHAAdABoACAAMgRLBDEENQRA"+
        "BDgEQgQ1BCAAQwBvAG4AcwB0AGEAbgB0AC4AIAAUBDsETwQgAD4ENAQ9BD4EMwQ+BCAAQQQ7BD4ETwQgADcEMAQ0BDAEOQRCBDUEIABDAG8AbQBtAG8AbgAgAEQAZQBw"+
        "AHQAaAAgAD0AIAAwACAAOAQ7BDgEIAAyBEsEMQQ1BEAEOARCBDUEIABGAGwAbwBvAHIAIABPAG4AbAB5AC4AAXtUAG8AbAAuACAAJgAgAEMAbABlAGEAcgBhAG4AYwBl"+
        "ACAAFCAgADcEMAQ0BDAEOQRCBDUEIAA/BD4EOwQ+BDYEOARCBDUEOwRMBD0ESwQ1BCAASQBuAHQAbwBsACAAOAQgAE8AdQB0AHQAbwBsACAAMgQgADwEPAQuAAGBAxQE"+
        "OwRPBCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAgADcEMAQ0BDAEMgQwBDkEQgQ1BCAAOgQwBEAEPAQwBD0EIAA4BCAAPgRBBEIEQAQ+BDIEOgQ4BCAAMgQgAFAA"+
        "YQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AIAAeBEIENAQ1BDsETAQ9BEsENQQgAEMAaABlAGMAawAgADgEIABUAHIAaQBtACAAQgBvAHUAbgBkAGEAcgBpAGUA"+
        "cwAgAD0ENQQgAD8EPgQ0BDQENQRABDYEOAQyBDAETgRCBEEETwQuACAAHgQxBD0EMARABEMENgQ1BD0EPgQgAAEhUQBNAF8AUwBQAEkAUgBBAEwAXwBQAEwAQQBOAEEA"+
        "UgAAXR4EQgRBBEMEQgRBBEIEMgRDBDUEQgQgAFAAbwBzAHQAVABvAG8AbABQAGEAdABoAEUAeABpAHQAIABRAE0AXwBTAFAASQBSAEEATABfAFAATABBAE4AQQBSAC4A"+
        "AYCbFAQ7BE8EIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUACAAPQRDBDYEPQQwBCAARAQ4BDoEQQQ4BEAEPgQyBDAEPQQ9BDAETwQgAD4EQQRMBCAAOAQ9BEEEQgRA"+
        "BEMEPAQ1BD0EQgQwBCAAMgQ0BD4EOwRMBCAAKwBaACAAMgRLBDEEQAQwBD0EPQQ+BDkEIABNAEMAUwAuAAGBAR4EQgQ6BDsETgRHBDgEQgQ1BCAANAQ+BD8EPgQ7BD0E"+
        "OARCBDUEOwRMBD0ESwQ1BCAAPwRABD4ERQQ+BDQESwQsACAAPgQxBEAEMAQxBD4EQgQ6BEMEIABCBD4EOwRMBDoEPgQgAEEEQgQ1BD0EPgQ6BCwAIAAyAEQAIABJAFAA"+
        "VwAgADgEIABBBDwENQRJBDUEPQQ4BDUEIAA0BD0EMAQuACAAIQQ8BDUESQQ1BD0EOAQ1BCAANAQ9BDAEIAA3BDAENAQwBFEEQgRBBE8EIABHBDUEQAQ1BDcEIABGAGkA"+
        "bgBhAGwAIABGAGwAbwBvAHIAIABTAHQAbwBjAGsALgABZRQEOwRPBCAAQwB1AHQAIABEAGkAcgBlAGMAdABpAG8AbgAgADIESwQxBDUEQAQ4BEIENQQgAEMAbABpAG0A"+
        "YgAgADgEOwQ4BCAAQwBvAG4AdgBlAG4AdABpAG8AbgBhAGwALgABgN0SBEsEMQQ1BEAEOARCBDUEIABDAHUAdAAgAFAAYQB0AHQAZQByAG4AIACSISAARgBvAGwAbABv"+
        "AHcAIABQAGUAcgBpAHAAaABlAHIAeQAgADgEIABQAGEAdAB0AGUAcgBuACAARABpAHIAZQBjAHQAaQBvAG4AIACSISAATwB1AHQAdwBhAHIAZAAgADgEOwQ4BCAASQBu"+
        "AHcAYQByAGQALgAgAEEAdQB0AG8AbQBhAHQAaQBjACAAPQQ1BCAAPwQ+BDQENAQ1BEAENgQ4BDIEMAQ1BEIEQQRPBC4AARFTAHQAZQBwAG8AdgBlAHIAAF8UBDsETwQg"+
        "AFMAdABlAHAAbwB2AGUAcgAgADIESwQxBDUEQAQ4BEIENQQgAEMAbwBuAHMAdABhAG4AdAAgADgEOwQ4BCAAJQAgAFQAbwBvAGwAIABGAGwAYQB0AC4AAR1DAG8AcgBu"+
        "AGUAcgAgAEMAbwBuAHQAcgBvAGwAAICXFAQ7BE8EIABCAGwAYQBuAGsAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAMgRLBDEENQRABDgEQgQ1BCAATwB1AHQAcwBpAGQA"+
        "ZQAgADEENQQ3BCAANAQ+BD8EPgQ7BD0EOARCBDUEOwRMBD0EPgQzBD4EIABBBDwENQRJBDUEPQQ4BE8EIAA6BD4EPQRCBEMEQAQwBC4AAVFCAGwAYQBuAGsAIABTAHQA"+
        "bwBjAGsAIAA0BD4EOwQ2BDUEPQQgADEESwRCBEwEIAA9BDUEPgRCBEAEOARGBDAEQgQ1BDsETAQ9BEsEPAQuAAGAmyEEIABDBEcEUQRCBD4EPAQgAEIAbABhAG4AawAg"+
        "AFMAdABvAGMAawAgADgEIAA3BDAENwQ+BEAEMAQgAEQEQAQ1BDcEMAQgAD0ENQQgAD8EQAQ+BEUEPgQ0BDgEQgQgADIEIAA+BEIEMgQ1BEAEQQRCBDgENQQgAEIAbABh"+
        "AG4AawAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABgLceBEIEMgQ1BEAEQQRCBDgENQQgAEIAbABhAG4AawAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAAyBEsERQQ+BDQE"+
        "OARCBCAANwQwBCAAPwRABDUENAQ1BDsESwQgADoEMARABDwEMAQ9BDAEIAA4BDsEOAQgAD8ENQRABDUEQQQ1BDoEMAQ1BEIEIAA+BEEEQgRABD4EMgQ+BDoEIAA7BDgE"+
        "MQQ+BCAAPwRABDgEPwRDBEEEOgQuAAETRABlAHAAYQByAHQAdQByAGUAAE0dBEMENgQ9BDAEIAA6BD4EPQRGBDUEMgQwBE8EIABEBEAENQQ3BDAEIABBBCAAPwQ7BD4E"+
        "QQQ6BDgEPAQgAEIEPgRABEYEPgQ8BC4AAVsiBEAENQQxBEMENQRCBEEETwQgAD8EQAQwBDIEPgRABDUENgRDBEkEMARPBCAARARABDUENwQwBCAAQQQgADIEQAQwBEkE"+
        "NQQ9BDgENQQ8BCAAQwBMAFcALgABgLkfBEAEPgQyBDUEQARMBEIENQQgAEQALgAgABIEIABNBEIEPgQ5BCAAMgQ1BEAEQQQ4BDgEIAA9BEMENgQ9BDAEIABGBDgEOwQ4"+
        "BD0ENARABDgERwQ1BEEEOgQwBE8EIABEBEAENQQ3BDAEIABBBCAAPwQ7BD4EQQQ6BDgEPAQgAEIEPgRABEYEPgQ8BCAAMQQ1BDcEIABDBDMEOwQ+BDIEPgQzBD4EIABA"+
        "BDAENAQ4BEMEQQQwBC4AAWEUBDsEOAQ9BDAEIABABDUENgRDBEkENQQ5BCAARwQwBEEEQgQ4BCAAPAQ1BD0ETARIBDUEIAAzBDsEQwQxBDgEPQRLBCAARARABDUENwQ1"+
        "BEAEPgQyBDAEPQQ4BE8ELgABYyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAA0BDIEOAQ2BDUEPQQ4BDkELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAASAQwBDMEIAA4"+
        "BCAAMgRABDUENwQwBD0EOAQ1BC4AAU8hBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAPgRCBEAENQQ3BDoEPgQyBCAAPQQwBEAEQwQ2BD0EPgQzBD4EIAAyBDgEQgQ6"+
        "BDAELgABYxQEOwRPBCAAUgBhAG0AcAAgAG8AbgAgAFMAaABhAHAAZQAgAD0EQwQ2BDUEPQQgADcEMAQ8BDoEPQRDBEIESwQ5BCAAMgQ9BDUESAQ9BDgEOQQgAD8EQAQ+"+
        "BEUEPgQ0BC4AAXkhBDsEOARIBDoEPgQ8BCAANAQ7BDgEPQQ9BD4ENQQgADIEQAQ1BDcEMAQ9BDgENQQgAD8EPgQgADoEPgQ9BEIEQwRABEMELgAgAB8EQAQ+BDIENQRA"+
        "BEwEQgQ1BCAAQwQzBD4EOwQgADgEIABIBDAEMwQgAFoALgABfR8EQAQ1BDIESwRIBDUEPQQgADsEOAQ8BDgEQgQgADQEMgQ4BDYENQQ9BDgEOQQgAFIAYQBtAHAAIABv"+
        "AG4AIABTAGgAYQBwAGUALgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAQwQzBD4EOwQgADgEIABIBDAEMwQgAFoALgABcVIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUAIAAy"+
        "BEsERQQ+BDQEOARCBCAANwQwBCAAMwRABDAEPQQ4BEYEQwQgADsEOAQxBD4EIAA3BDAENAQ1BDIEMAQ1BEIEIAA+BEEEQgRABD4EMgQ+BDoELgABUR0ENQQgAD8EPgQ0"+
        "BEIEMgQ1BEAENgQ0BDUEPQQwBCAANAQ7BDgEPQQwBCAAQQQ/BEMEQQQ6BDAEIAA/BD4EIAA6BD4EPQRCBEMEQARDBC4AAX8hBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+"+
        "BCAAMgQ4BEIEOgQ+BDIEIAAyBEAENQQ3BDAEPQQ4BE8ELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAANAQ4BDAEPAQ1BEIEQAQsACAAQwQzBD4EOwQgADgEIABIBDAEMwQg"+
        "AFoALgABgKkhBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAPgRCBEAENQQ3BDoEPgQyBCAAMgRABDUENwQwBD0EOARPBC4AIAAhBD0EOAQ8BDgEQgQ1BCAATABpAG4A"+
        "ZQBhAHIAaQB6AGUAIABIAGUAbABpAHgAIAA4BDsEOAQgAD8EQAQ+BDIENQRABEwEQgQ1BCAASAQwBDMEIABaACAAOAQgAEMEMwQ+BDsELgABgPceBEIEMgQ+BDQEIAA/"+
        "BD4EIAA0BEMEMwQ1BCAAPQQ1BCAAPwQ+BDwENQRJBDAENQRCBEEETwQgADIEIAA6BDAEQAQ8BDAEPQQ1BCAAOAQ7BDgEIAA9BDAEQARDBEgEMAQ1BEIEIAA3BDAENwQ+"+
        "BEAELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAUgBlAHQAcgBhAGMAdAAgAC8AIABGAGkAbgBhAGwALAAgAFIAYQBkAGkAdQBzACwAIABBAHIAYwAgAEEAbgBnAGwAZQAg"+
        "ADgEIABNAGkAbgBpAG0AdQBtACAAQwBsAGUAYQByAGEAbgBjAGUALgABgK0SBEsEQQQ+BEIEMAQgAD4EQgQyBD4ENAQwBCAAPwRABDUEMgRLBEgEMAQ1BEIEIABDAGwA"+
        "ZQBhAHIAYQBuAGMAZQAuACAAIwQ8BDUEPQRMBEgEOARCBDUEIABSAGUAdAByAGEAYwB0ACAAkiEgAEgAZQBpAGcAaAB0ACAAOAQ7BDgEIABDBDIENQQ7BDgERwRMBEIE"+
        "NQQgAEMAbABlAGEAcgBhAG4AYwBlAC4AAUUfBEAEPgQyBDUEQARMBEIENQQgADEENQQ3BD4EPwQwBEEEPQRDBE4EIAAyBEsEQQQ+BEIEQwQgADgEIABNAEMAUwAuAAFn"+
        "IQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgADIEOARCBDoEPgQyBCAAMgRABDUENwQwBD0EOARPBC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAD8EMARABDAEPAQ1BEIE"+
        "QARLBC4AAVcfBEAEPgQyBDUEQARMBEIENQQgADQEOwQ4BD0EQwQgADgEIABDBDMEPgQ7BCAAPQQwBDoEOwQ+BD0EPQQ+BDMEPgQgADIEQAQ1BDcEMAQ9BDgETwQuAAEz"+
        "HQQ1BDgENwQyBDUEQQRCBD0ESwQ5BCAAQgQ4BD8EIAAyBEAENQQ3BDAEPQQ4BE8ELgABE1EATQBfAFMAUABJAFIAQQBMAAA7HQRDBDYEPQQwBCAAPgQ/BDUEQAQwBEYE"+
        "OARPBCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAFDHQQwBDcEPQQwBEcETARCBDUEIAA/BDsEPgRBBDoEQwROBCAAOgQ+BD0ERgQ1BDIEQwROBCAARARABDUE"+
        "NwRDBC4AAYDjLQRCBD4EIAA+BD8ENQRABDAERgQ4BE8EIAA4BDcEIABBBEIEMARABD4EMwQ+BCAASAQwBDEEOwQ+BD0EMAQgADEENQQ3BCAAPQQwBEEEQgRABD4ENQQ6"+
        "BC4AIAAhBD4ENwQ0BDAEOQRCBDUEIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUACAAOAQ3BCAAUQBNAF8AUwBQAEkAUgBBAEwAIABWADEALgAxADUAIAA4BCAAQwQ6"+
        "BDAENgQ4BEIENQQgAD8EMARABDAEPAQ1BEIEQARLBCAAMgQgAE4AWAAuAAEjTgBYACAAPQQ1BCAAMgRLBDQEMAQ7BCAAPwRDBEIETAQuAAEPcwBwAGkAbgBkAGwAZQAA"+
        "DUEAYwB0AGkAdgBlAAAZcwBwAGkAbgBkAGwAZQBfAG0AbwBkAGUAAAdSAFAATQAAI3MAcABpAG4AZABsAGUAXwBkAGkAcgBlAGMAdABpAG8AbgAAB0MATABXAAAbcwBw"+
        "AGkAbgBkAGwAZQBfAHMAcABlAGUAZAAAJ3MAcABpAG4AZABsAGUAXwBtAGEAeABpAG0AdQBtAF8AcgBwAG0AAICpEgQgAD8EQwRCBDgEIAA1BEEEQgRMBCAANAQ+BD8E"+
        "PgQ7BD0EOARCBDUEOwRMBD0ESwQ1BCAAOgQ+BDwEMAQ9BDQESwQuACAAIwQxBDUEQAQ4BEIENQQgAFUARABFACAAOAQgAD0ENQRBBEIEMAQ9BDQEMARABEIEPQRLBDUE"+
        "IABBBD4EMQRLBEIEOARPBCAAOAQ3BCAAPgQ/BDUEQAQwBEYEOAQ4BC4AAT1OAFgAIAA9BDUEIAAyBDUEQAQ9BEMEOwQgAD8EQwRCBEwEIAA0BDsETwQgAD4ERwQ4BEEE"+
        "QgQ6BDgELgABRR0ENQQgAEMENAQwBDsEPgRBBEwEIAA/BEAEPgQyBDUEQAQ4BEIETAQgAD4ERwQ4BEEEQgQ6BEMEIAA/BEMEQgQ4BC4AAUkeBEEEQgQwBDsEOARBBEwE"+
        "IABBBD4EMQRLBEIEOARPBCAAPwQ+BDwEOAQ8BD4EIAA8BDAEQAQ6BDUEQAQ+BDIEIABOAFgALgABOU4AWAAgAD0ENQQgADIESwQ0BDAEOwQgAD8EQwRCBEwEIAA0BDsE"+
        "TwQgADcEMAQ/BDgEQQQ4BC4AAXsfBEAEOAQgADcEMAQ/BDgEQQQ4BCAAPwRDBEIEOAQgADgENwQ8BDUEPQQ4BDsEOARBBEwEIAA0BD4EPwRDBEEEOgQ4BC4AIABJAG4A"+
        "dABvAGwAIAAvACAATwB1AHQAdABvAGwAIAA0BD4EIAA3BDAEPwQ4BEEEOAQgAAElIAA8BDwELAAgAD8EPgRBBDsENQQgADcEMAQ/BDgEQQQ4BCAAAUEgADwEPAQuACAA"+
        "HwRABD4EMgQ1BEAETARCBDUEIABUAG8AbAAuACAAJgAgAEMAbABlAGEAcgBhAG4AYwBlAC4AAT9OAFgAIAA4BDcEPAQ1BD0EOAQ7BCAAOgQ+BDsEOARHBDUEQQRCBDIE"+
        "PgQgADQEMgQ4BDYENQQ9BDgEOQQuAAFdHgQxBD0EMARABEMENgQ1BD0ESwQgAD8EPgRBBEIEPgRABD4EPQQ9BDgENQQgADoEPgQ8BDAEPQQ0BEsEIAA/BDUEQAQ1BDQE"+
        "IABBBD8EOARABDAEOwRMBE4ELgABcR0ENQRCBCAAOgQ+BDwEMAQ9BDQESwQgAD4EMQQ+BEAEPgRCBD4EMgQgAEEEPwQ4BEAEMAQ7BDgELgAgAB8EQAQ+BDIENQRABEwE"+
        "QgQ1BCAAPwQ+BDQEOgQ7BE4ERwQ1BD0EOAQ1BCAARABMAEwALgABUx8EQAQ+BDIENQRABEwEQgQ1BCAAPgQxBD4EQAQ+BEIESwQgADgEIAA9BDAEPwRABDAEMgQ7BDUE"+
        "PQQ4BDUEIABIBD8EOAQ9BDQENQQ7BE8ELgABMU4AWAAgADgENwQ8BDUEPQQ4BDsEIABCBDgEPwQgADQEMgQ4BDYENQQ9BDgETwQgAAFvHwRABD4EMgQ1BEAEOgQwBCAA"+
        "OgQ+BD4EQAQ0BDgEPQQwBEIEIAA4BDsEOAQgAD8EPgQ0BDAERwQ4BCAAPwQ+BEEEOwQ1BCAANwQwBD8EOARBBDgEIAA9BDUEIAA/BEAEPgQ5BDQENQQ9BDAELgABgINO"+
        "AFgAIAA4BDcEPAQ1BD0EOAQ7BCAARwQ4BEEEOwQ+BCAAMgQ4BEIEOgQ+BDIELAAgAEYENQQ9BEIEQAQsACAAPgRBBEwEIAA4BDsEOAQgADoEPgQ9BDUERgQgADIEOAQ9"+
        "BEIEPgQyBD4EMwQ+BCAANAQyBDgENgQ1BD0EOARPBC4AAWlOAFgAIAA4BDcEPAQ1BD0EOAQ7BCAAPwQ7BD4EQQQ6BD4EQQRCBEwELAAgAD4EQQRMBCAAOAQ7BDgEIAA9"+
        "BDAERwQwBDsETAQ9BEsEOQQgAEAEMAQ0BDgEQwRBBCAANARDBDMEOAQuAAE1TgBYACAAOAQ3BDwENQQ9BDgEOwQgAD8EMARABDAEPAQ1BEIEQARLBCAANARDBDMEOAQu"+
        "AAFBFwQwBD8EOARBBEwEIAA+BD8ENQRABDAERgQ4BDgEIAA9BDUEIAA/BD4ENARCBDIENQRABDYENAQ1BD0EMAQuAAETHgQ/BDUEQAQwBEYEOARPBCAAAUMgADMEPgRC"+
        "BD4EMgQwBC4AIAAfBDUEQAQ1BEEERwRRBEIEIABHBDUEQAQ1BDcEIABHAGUAbgBlAHIAYQB0AGUALgABDy0EQgQwBD8EIAAUICAAARUfBEAEPgQzBEAEMAQ8BDwEMAQg"+
        "AAEbIAAgACAAtwAgACAAIAAcBDUEQgQ+BDQEIAABIyAAIAAgALcAIAAgACAAEwQ1BD4EPAQ1BEIEQAQ4BE8EIAABFxgEPQRBBEIEQARDBDwENQQ9BEIEIAABESAAIAAg"+
        "ALcAIAAgACAA2AABFSAAPAQ8BCAAIAAgALcAIAAgACAAARMSBEEEQgRABDUERwQ9BD4ENQQBER8EPgQ/BEMEQgQ9BD4ENQQBR1MAcABpAHIAYQBsACAAUABvAGMAawBl"+
        "AHQAIAAgACAAtwAgACAAIABaACAAMwRABDAEPQQ4BEYEIAAyBCAATQBDAFMAIAABNyAAIAAgALcAIAAgACAAFwQwBDQEMAQ9BD0ESwRFBCAAPwQ7BD4EQQQ6BD4EQQRC"+
        "BDUEOQQgAAEbIAAgACAAtwAgACAAIABaACAANAQ9BDAEIAABFR8EPgQgADoEPgQ9BEIEQwRABEMEASsfBEAETwQ8BD4EQwQzBD4EOwRMBD0EMARPBCAAQQQ/BDgEQAQw"+
        "BDsETAQBISEEPwQ4BEAEMAQ7BEwEIAAQBEAERQQ4BDwENQQ0BDAEAR0gACAAIAC3ACAAIAAgABMEQAQwBD0EOARGBCAAASEgACAAIAC3ACAAIAAgACMERwQwBEEEQgQ6"+
        "BD4EMgQgAAEhIAAgACAAtwAgACAAIAAUBDIEOAQ2BDUEPQQ4BDkEIAABJ1oAIAAyBCAATQBDAFMAIAAgACAAtwAgACAAIAASBDUEQARFBCAAAS8gACAAIAC3ACAAIAAg"+
        "ABQEPQQ+BCAAQQQgAD8EQAQ4BD8EQwRBBDoEPgQ8BCAAARsgACAAIAC3ACAAIAAgAB4EQgQyBD4ENAQgAAENKAQwBDMEIABaACAAASEgADwEPAQgACAAIAC3ACAAIAAg"+
        "ACEEOwQ+BFEEMgQgAAEdIAAgACAAtwAgACAAIAAoBDAEMwQgAFgAWQAgAAEXIAA8BDwEIAAoADcEMAQ0BDAEPQQgAAEDKQAAJR8EQAQ4BD8EQwRBBDoEIAA9BDAEIABB"+
        "BEIENQQ9BDoEQwQgAAEjIAA8BDwEIAAgACAAtwAgACAAIAAdBDAEIAA0BD0EPgQgAAEvIAA8BDwEIAAgACAAtwAgACAAIAAeBDEERQQ+BDQEIABBBEIENQQ9BDoEOAQg"+
        "AAERMgRLBDoEOwROBEcENQQ9BAEPMgQ6BDsETgRHBFEEPQQBD1IAIAAyBCAAWABZACAAARUQBDQEMAQ/BEIEOAQyBD0ESwQ5BAEbJAQ4BDoEQQQ4BEAEPgQyBDAEPQQ9"+
        "BEsEOQQBPyAAIAAgALcAIAAgACAAJwQwBEEEQgRMBCAAQAQwBDQEOARDBEEEPgQyBCAAQwQ8BDUEPQRMBEgENQQ9BDAEAR8SBDgEPQRCBD4EMgQ+BDUELAAgAEYENQQ9"+
        "BEIEQAQBIx0EMAQ6BDsEPgQ9BD0EPgQ1BCwAIAA9BDAERwQwBDsEPgQBKRIENQRABEIEOAQ6BDAEOwRMBD0EPgQ1BCwAIAA9BDAERwQwBDsEPgQBKx8EPgQgAEIEQAQw"+
        "BDUEOgRCBD4EQAQ4BDgELAAgAD0EMARHBDAEOwQ+BAEZIABYAFkAIAAyBCAATQBDAFMAIAAgACAAAQ8gACAAIAC3ACAAIAAgAAEJEAQyBEIEPgQBHxIESwQxBEAEMAQ9"+
        "BD4EIAAyBEAEQwRHBD0EQwROBAE1TwB1AHQAdwBhAHIAZAAgALcAIAAYBDcEIABGBDUEPQRCBEAEMAQgAD0EMARABEMENgRDBAEvSQBuAHcAYQByAGQAIAC3ACAAIQQ9"+
        "BDAEQARDBDYEOAQgADIEPQRDBEIEQARMBAFHJwQ1BEAEPQQ+BDIEPgQ5BCAAQAQ1BDYEOAQ8BCAAtwAgAB0EMARABDAEQQRCBDAETgRJBDgEOQQgAEgEMAQzBCAAWABZ"+
        "AAFDQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgALcAIAASBEUEPgQ0BCAAPwQ+BCAANARDBDMENQQgAFIAAQcgALcAIAABA7AAAQ0SBDgEPQRCBCAA2AAB"+
        "JSAAPAQ8BCAAIAAgALcAIAAgACAAIwQzBD4EOwQgADQEPgQgAAE5sAAgACAAIAC3ACAAIAAgABIESwRFBD4ENAQgAD8EPgQgADoEMARBBDAEQgQ1BDsETAQ9BD4EOQQB"+
        "PVIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUAIAAgACAAtwAgACAAIAAdBDAEOgQ7BD4EPQQgADQEPgQgAAEzsAAgACAAIAC3ACAAIAAgABwEOAQ9BDgEPAQwBDsETAQ9"+
        "BEsEOQQgAD8EQwRCBEwEIAABByAAPAQ8BAEXFAQ7BDgEPQQwBCAARQQ+BDQEMAQgAAEbIAQwBDQEOARDBEEEIAAyBDgEPQRCBDAEIAABIyAAPAQ8BCAAIAAgALcAIAAg"+
        "ACAAHQQwBDoEOwQ+BD0EIAABH7AAIAAgACAAtwAgACAAIAAQBDcEOAQ8BEMEQgQgAAEFUwAgAAAhIAA+BDEELwA8BDgEPQQgACAAIAC3ACAAIAAgAEYAIAABLyAAPAQ8"+
        "BC8APAQ4BD0EIAAgACAAtwAgACAAIAAdBDAEIAAyBEUEPgQ0BDUEIAABDyAAPAQ8BC8APAQ4BD0EAUsiBEAEMAQ1BDoEQgQ+BEAEOARPBCAAPwRABD4EMgQ1BEAENQQ9"+
        "BDAELgAgAEkAbgB0AG8AbAAgAC8AIABPAHUAdAB0AG8AbAAgAAEJIAA8BDwELgABgMcfBEAEPgQzBEAEMAQ8BDwEPQQ+BDMEPgQgAEEEPgRFBEAEMAQ9BDUEPQQ4BE8E"+
        "IAA0BDUEQgQwBDsEOAQgAD0ENQRCBC4AIAAfBD4EQQQ7BDUEIAA4BDcEPAQ1BD0ENQQ9BDgEOQQgAD8EQAQ+BDIENQRABEwEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4A"+
        "ZABhAHIAaQBlAHMAIAA4BCAANwQwBD8EQwRBBEIEOARCBDUEIABHAGUAbgBlAHIAYQB0AGUALgABgOMfBDUEQAQ1BDQEIAAyBEsEMgQ+BDQEPgQ8BCAAIwQfBCAAPwRA"+
        "BD4EMgQ1BEAETARCBDUEIAAyBCAATgBYACAAQQRKBFEEPAQgADwEMARCBDUEQAQ4BDAEOwQwBCwAIAA+BEEEQgQwBEIEOgQ4BCwAIAA/BDUEQAQ1BEUEPgQ0BEsEIAA4"+
        "BCAAQQRCBD4EOwQ6BD0EPgQyBDUEPQQ4BE8EIABBBCAANAQ1BEIEMAQ7BEwETgQsACAAPgQ/BEAEMAQyBDoEPgQ5BCAAOAQgAD4EQQQ9BDAEQQRCBDoEPgQ5BC4AAVsf"+
        "BDAEQAQwBDwENQRCBEAESwQgAFYAMQAuADEANQAgADcEMAQ0BDAETgRCBEEETwQgADIEIABBBDAEPAQ+BDkEIAA+BD8ENQRABDAERgQ4BDgEIABOAFgALgABIR4EMQQ9"+
        "BD4EMgQ4BEIENQQgAEAEMARBBEcEUQRCBC4AAS8SBEsEMQQ1BEAEOARCBDUEIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUAC4AARUfBDAEQAQwBDwENQRCBEAESwQg"+
        "AAFtIQQ9BDgEPAQ4BEIENQQgADEEOwQ+BDoEOARABD4EMgQ6BEMEIAA/BEMEQgQ4BCAAMgQgAE4AWAAsACAARwRCBD4EMQRLBCAAOAQ3BDwENQQ9BDgEQgRMBCAAPgQ/"+
        "BDUEQAQwBEYEOAROBC4AAWEfBEAEPgQyBDUEQARMBEIENQQgAEIEOAQ/BCAAPgQ/BDUEQAQwBEYEOAQ4BCAAOAQgADUEUQQgAEAEPgQ0BDgEQgQ1BDsETARBBDoEOAQ1"+
        "BCAAMwRABEMEPwQ/BEsELgABcxIEIAA+BD8ENQRABDAERgQ4BDgEIAA+BEIEQQRDBEIEQQRCBDIEQwQ1BEIEIABQAG8AcwB0AFQAbwBvAGwAUABhAHQAaABFAHgAaQB0"+
        "ACAAUQBNAF8AUwBQAEkAUgBBAEwAXwBQAEwAQQBOAEEAUgAuAAERRwBlAG4AZQByAGEAdABlAAA1TgBYACAAPQQ1BCAAPwQ+BDQEQgQyBDUEQAQ0BDgEOwQgAD8ENQRA"+
        "BDUEQQRHBFEEQgQuAAEfJwRCBDUEPQQ4BDUEIAA0BDIEOAQ2BDUEPQQ4BDkEASUfBEAEPgQyBDUEQAQ6BDAEIAA3BDAEMgQ1BEAESAQ1BD0EMAQBVx4EQgQ6BDAEQgQg"+
        "AD0ENQQgAD8EPgQ0BEIEMgQ1BEAENgQ0BFEEPQQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA0BDUEQAQ1BDIEPgQgAEMAQQBNAC4AAScYBDcEPAQ1BD0ENQQ9BDgETwQg"+
        "AD4EQgQ8BDUEPQQ1BD0ESwQuAAFDHwRABD4EMgQ1BEAETARCBDUEIABABDUENwRDBDsETARCBDAEQgQgAD4EQgQ8BDUEPQRLBCAAMgQgAEMAQQBNAC4AASEfBEAEPgQy"+
        "BDUEQAQ6BDAEIABDBEEEOwQ+BDIEOAQ5BAEbUQBNAF8AUwBQAF8AVgBFAFIAUwBJAE8ATgAADVEATQBfAFMAUABfAAAnHwRABD4EMgQ1BEAETARCBDUEIAA/BDAEQAQw"+
        "BDwENQRCBEAEIAABD1YARQBSAFMASQBPAE4AAIClEgRLBDQENQQ7BDgEQgQ1BCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAgADIEIAA9BDAEMgQ4BDMEMARCBD4E"+
        "QAQ1BCAAOAQgADcEMAQ/BEMEQQRCBDgEQgQ1BCAATgBYAF8AUwBwAGkAcgBhAGwAXwBQAG8AYwBrAGUAdAAuAGMAcwAgADQEOwRPBCAAPQQwBEEEQgRABD4EOQQ6BDgE"+
        "LgABCU0ATwBEAEUAAAtFAE4AVABSAFkAAAtDAEwASQBNAEIAAAtGAEkAWABFAEQAAA1GAEkATgBJAFMASAAAB1AAQwBUAAAJUwBUAEUAUAAAC0QARQBQAFQASAAABUQA"+
        "WgAADUIATwBUAFQATwBNAAAJUwBJAEQARQAACUYARQBFAEQAAA1QAEwAVQBOAEcARQAACVMAQQBGAEUAAAtCAEwARQBOAEQAAAtBAE4ARwBMAEUAAANSAAAHUgBVAE4A"+
        "AAVBAFoAAA1NAEEATgBVAEEATAAAA1gAAANZAAAVTwBWAEUAUgBSAEkARABFAF8AWgAAC0YATABPAE8AUgAABQ0ACgAAAwoAAA0UBD0EPgQgAFoAIAABHyAAIAAgALcA"+
        "IAAgACAAEgRFBD4ENAQgAFgAWQAgAAEVEwQ1BD4EPAQ1BEIEQAQ4BE8EIAABFT0ENQQgADIESwQxBEAEMAQ9BDAEARsgACAAIAC3ACAAIAAgACQEQAQ1BDcEMAQgAAER"+
        "EwQ7BEMEMQQ4BD0EMAQgAAEbIAAgACAAtwAgACAAIAAoBDAEMwQgAFoAIAABFSAAIAAgALcAIAAgACAAWABZACAAAQclACAARAAAEyAAIAAgALcAIAAgACAAUgAgAAER"+
        "EgQ4BD0EQgQ+BDIEPgQ1BAETHQQwBDoEOwQ+BD0EPQQ+BDUEARkSBDUEQARCBDgEOgQwBDsETAQ9BD4ENQQBHyAAIAAgALcAIAAgACAAUgAgADIEOAQ9BEIEMAQgAAEZ"+
        "IAAgACAAtwAgACAAIAAjBDMEPgQ7BCAAARsgACAAIAC3ACAAIAAgABQEOwQ4BD0EMAQgAAEdIAAgACAAtwAgACAAIAAQBDcEOAQ8BEMEQgQgAAE7HQQwBEEEQgRABD4E"+
        "OQRCBDUEIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUACAAMgQgAE4AWAAuAAEdMAAuACMAIwAjACMAIwAjACMAIwAjACMAIwAjAABHHQQwBDcEPQQwBEcETARCBDUE"+
        "IAAzBEAEQwQ/BD8ESwQgADQEOwRPBCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAEzHQQwBDcEPQQwBEcETARCBDUEIAA6BD4EPQRGBDUEMgRDBE4EIABEBEAE"+
        "NQQ3BEMELgABQx0ENQQgAEMENAQwBDsEPgRBBEwEIABBBD4ENwQ0BDAEQgRMBCAATQQ7BDUEPAQ1BD0EQgRLBCAAPgQ6BD0EMAQuAAEJRQBEAEkAVAAAKx4ESAQ4BDEE"+
        "OgQwBCAATQQ7BDUEPAQ1BD0EQgQwBCAAPgQ6BD0EMAQgAAENUwBUAEEAVABJAEMAAA1CAFUAVABUAE8ATgAAEUMATwBNAEIATwBCAE8AWAAALRIESwQxBDUEQAQ4BEIE"+
        "NQQgADMEQARDBD8EPwRDBCAAQQQgAE0AQwBTACYgAQPYAAEHIAAgACAAADsdBDUEIAA+BD8EQAQ1BDQENQQ7BFEEPQQgAEAEMAQxBD4ERwQ4BDkEIAA8BD4EPQQ4BEIE"+
        "PgRABC4AARFTAGUAZwBvAGUAIABVAEkAAB0aBD4EPwQ4BEAEPgQyBDAEQgRMBCAAMgRBBFEEAQ8XBDAEOgRABEsEQgRMBAEtEwQ1BD4EPAQ1BEIEQAQ4BE8EIAA4BCAA"+
        "OAQ9BEEEQgRABEMEPAQ1BD0EQgQBFRQEPQQ+BCAAWgAsACAATQBDAFMAASdGAGwAbwBvAHIAIAC3ACAAWgAgADQEPQQwBCAAMgQgAE0AQwBTAAEdEgQ1BEAERQQgAD8E"+
        "PgQgAEIEPgRHBDoENQQmIAETHwRABD4EMwRABDAEPAQ8BDAEAQscBDUEQgQ+BDQEAR8TBDUEPgQ8BDUEQgRABDgETwQgALcAIABNAEMAUwABCyQEQAQ1BDcEMAQBG1MA"+
        "cABpAHIAYQBsACAAUABvAGMAawBlAHQAACtDAHUAdAAgAFAAYQB0AHQAZQByAG4AIAC3ACAAQQQ/BDgEQAQwBDsETAQBKVMAcABpAHIAYQBsACAAUABvAGMAawBlAHQA"+
        "IAC3ACAAEAQyBEIEPgQBHRoEQARDBDMEIAC3ACAAEARABEUEOAQ8BDUENAQBLxoEMgQwBDQEQAQwBEIEIAAvACAAPwRABE8EPAQ+BEMEMwQ+BDsETAQ9BDgEOgQBLx8E"+
        "PgQgADoEPgQ9BEIEQwRABEMEIABBBCAAPgRBBEIEQAQ+BDIEOgQwBDwEOAQBGSQEQAQ1BDcENQRABD4EMgQwBD0EOAQ1BAENKAQwBDMEIABYAFkAAQUyADUAAA8VBDQE"+
        "OAQ9BDgERgRLBAEFPAQ8BAEXEwQ7BEMEMQQ4BD0EMAQsACAAPAQ8BAETKAQwBDMEIABaACwAIAA8BDwEAQMxAAAVUgAgADIEIABYAFkALAAgADwEPAQBAzMAABUhBDoE"+
        "QARDBDMEOwQ1BD0EOARPBAEVEAQ0BDAEPwRCBDgEMgQ9BEsENQQBGyQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDUEAScXBDAENwQ+BEAEIAA9BDAENAQgAEIENQQ7BD4E"+
        "PAQsACAAPAQ8BAEFMQAwAAAVIQRCBDUEPQQ6BDAELAAgADwEPAQBAzAAAA8UBD0EPgQsACAAPAQ8BAEpHgQxBEUEPgQ0BCAAQQRCBDUEPQQ6BDgEIAAyBCAAOgQ+BD0E"+
        "RgQ1BAEjEgRABDUENwQwBD0EOAQ1BCAAOAQgAEAENQQ2BDgEPARLBAEZIgQ4BD8EIAAyBEAENQQ3BDAEPQQ4BE8EASUdBDAEOgQ7BD4EPQQ9BD4ENQQgALcAIAA3BDgE"+
        "MwQ3BDAEMwQBGVgAWQAgADIEIABNAEMAUwAsACAAPAQ8BAEXIgQ+BEcEOgQwBCAAMgQgAE4AWAAmIAEXUgAgADIEOAQ9BEIEMAQsACAAPAQ8BAEDMgAAEx0EMAQ6BDsE"+
        "PgQ9BCwAIACwAAETFAQ7BDgEPQQwBCwAIAA8BDwEAQM2AAATEAQ3BDgEPARDBEIELAAgALAAARNTACwAIAA+BDEELwA8BDgEPQQBE0YALAAgADwEPAQvADwEOAQ9BAEf"+
        "RgAgADIERQQ+BDQEMAQsACAAPAQ8BC8APAQ4BD0EAR8iBEAEMAQ1BDoEQgQ+BEAEOARPBCAAMgQgAFgAWQABdSEEOAQ9BDgEOQQgABQgIAA/BEMEQgRMBCAARgQ1BD0E"+
        "QgRABDAEIAAgACAAIAAgACAAtwAgACAAIAAgACAAIAAeBEAEMAQ9BDYENQQyBEsEOQQgABQgIAAyBEUEPgQ0BCAAOAQgAD4EQQRCBDAEQgQ+BDoEAYCBEgQgAD4EOgQ9"+
        "BDUEIABOAFgAIAA+BEEEQgQwBDIETARCBDUEIABGAG8AbABsAG8AdwAgAFAAYQByAHQAIAA4BCAARgBsAG8AbwByACAATwBuAGwAeQAuACAAKAQwBDMEIAA3BDAENAQw"+
        "BFEEQgRBBE8EIAA3BDQENQRBBEwELgABDR4EQgRHBFEEQgQmIAEVIAQwBEEEQQRHBDgEQgQwBEIETAQBFx8ENQRABDUEQQRHBDgEQgQwBEIETAQBIx8EPgRBBEIEQAQ+"+
        "BDgEQgRMBCAAQQQ/BDgEQAQwBDsETAQBEyEEPgRFBEAEMAQ9BDgEQgRMBAENHgRCBDwENQQ9BDAEAR8dBDAERwQwBDsEPgQgADIEQAQ1BDcEMAQ9BDgETwQBFyYENQQ9"+
        "BEIEQAQgADIEOAQ9BEIEMAQBDSAAtwAgAE0AQwBTAAEPIAC3ACAAEAQyBEIEPgQBExoEPgQ9BEIEQwRABD4EMgQgAAEhIAAgACAAtwAgACAAIABaACAAMwRABDAEPQQ4"+
        "BEYEIAABLSAEMAQ3BD0ESwQ1BCAAQQQ/BD4EQQQ+BDEESwQgADcEMAQ0BDAEPQQ4BE8EASEfBDsEPgRBBDoEPgRBBEIETAQgADcEMAQ0BDAEPQQwBAEbEAQyBEIEPgQ/"+
        "BDsEPgRBBDoEPgRBBEIETAQBSRIESwRBBD4EQgRDBCAANAQ9BDAEIAA3BDAENAQwBFEEQgQgAEYAbABvAG8AcgAgADIEIAA+BD8ENQRABDAERgQ4BDgELgAgAAFrqwAU"+
        "BD0EPgQgAFoAuwAgAD8EPgQgAEMEPAQ+BDsERwQwBD0EOAROBCAAQQQ+BDIEPwQwBDQEMAQ1BEIEIABBBCAAPwQ7BD4EQQQ6BD4EQQRCBEwETgQgADoEPgQ9BEIEQwRA"+
        "BDAELgAgAAGAuSMEOgQwBDYEOARCBDUEIAA+BDEENQQgADoEPgQ+BEAENAQ4BD0EMARCBEsEIAAyBEUEPgQ0BDAEIAAyBCAATQBDAFMAIAA4BDsEOAQgAD4EQQRCBDAE"+
        "MgRMBEIENQQgAD4EMQQ1BCAAPwRDBEEEQgRLBDwEOAQuACAAEAQ3BDgEPARDBEIEIAA+BEIEQQRHBDgEQgRLBDIEMAQ1BEIEQQRPBCAAPgRCBCAAKwBYACAATQBDAFMA"+
        "LgABgRsUBDsETwQgAD8EOwQ+BEEEOgQ+BDMEPgQgADQEPQQwBCAAOAQgADIENQRABEIEOAQ6BDAEOwRMBD0ESwRFBCAAQQRCBDUEPQQ+BDoELgAgABIEQQQ1BCAAMgQ9"+
        "BEMEQgRABDUEPQQ9BDgENQQgADMEQAQwBD0EOARGBEsEIAA4BEEEOgQ7BE4ERwQwBE4EQgRBBE8ELgAgAB8ENQRABDUENAQgADIESwQyBD4ENAQ+BDwEIAAjBB8EIAA/"+
        "BEAEPgQyBDUEQARMBEIENQQgADcEMAQzBD4EQgQ+BDIEOgRDBCwAIAA4BD0EQQRCBEAEQwQ8BDUEPQRCBCAAOAQgAD4EQQQ9BDAEQQRCBDoEQwQgADIEIABOAFgALgAB"+
        "IRcEMAQ/BD4EOwQ9BDgEQgQ1BCAAPwQ+BDsENQQgAKsAAQW7AC4AAVEhBD0EMARHBDAEOwQwBCAAMgRLBDEENQRABDgEQgQ1BCAAMwRABEMEPwQ/BEMEIAAzBDUEPgQ8"+
        "BDUEQgRABDgEOAQgAEEEIABNAEMAUwAuAAELFAQ9BD4EIABaAAEhHwRABD4EMgQ1BEAETARCBDUEIABaACAANAQ9BDAELgABDxMEOwRDBDEEOAQ9BDAEAQsoBDAEMwQg"+
        "AFoAAQsXBDAENwQ+BEAEARdSACAAPwQ1BEAENQRFBD4ENAQ+BDIEAQ0hBEIENQQ9BDoEMAQBBxQEPQQ+BAEPUgAgADIEOAQ9BEIEMAQBDR0EMAQ6BDsEPgQ9BAELFAQ7"+
        "BDgEPQQwBAENEAQ3BDgEPARDBEIEAQ8eBDEEPgRABD4EQgRLBAENHwQ+BDQEMARHBDAEARkfBD4ENAQwBEcEMAQgADIERQQ+BDQEMAQBD1gAIAAyBEUEPgQ0BDAEAQ9Z"+
        "ACAAMgRFBD4ENAQwBAFDHwRABD4EMgQ1BEAETARCBDUEIAA6BD4EPgRABDQEOAQ9BDAEQgRLBCAAMgRFBD4ENAQwBCAAWAAgADgEIABZAC4AASUgBDAEQQRHBFEEQgQg"+
        "AEIEQAQwBDUEOgRCBD4EQAQ4BDgEJiABLR8EPgQgADoEPgQ9BEIEQwRABEMEIAC3ACAAQwRHBDAEQQRCBDoEPgQyBCAAARsgACAAIAC3ACAAIAAgACEEOwQ+BFEEMgQg"+
        "AAEVEgRFBD4ENAQgAFgAWQAgACAAIAABGyAAIAAgALcAIAAgACAAFAQ9BD4EIABaACAAAQ8oBDAEMwQgAFgAWQAgAAEZIAA8BDwEIAAgACAAIAC3ACAAIAAgACAAARMg"+
        "ADQEMgQ4BDYENQQ9BDgEOQQBex4EQQQ1BDIEPgQ5BCAAMgRFBD4ENAQgAEIEQAQ1BDEEQwQ1BEIEIAA/BD4ENARFBD4ENARPBEkENQQ5BCAARARABDUENwRLBCAAOAQ7"+
        "BDgEIAAzBD4EQgQ+BDIEPgQzBD4EIAA+BEIEMgQ1BEAEQQRCBDgETwQuACAAATUnBDAEQQRCBEwEIABABDAENAQ4BEMEQQQ+BDIEIABDBDwENQQ9BEwESAQ1BD0EMAQu"+
        "ACAAAT0oBDAEMwQgAD4EMwRABDAEPQQ4BEcENQQ9BCAANAQ7BE8EIAA/BDUEQAQ1BDoEQARLBEIEOARPBC4AIAABPxIEPgQ3BDwEPgQ2BDUEPQQgAD4EQQRCBDAEQgQ+"+
        "BDoEIAAyBDQEPgQ7BEwEIABBBEIENQQ9BDoEOAQuACAAAVUhBD4ERQRABDAEPQQ4BEIENQQgAD8EMARABDAEPAQ1BEIEQARLBCAAOAQgADIESwQ/BD4EOwQ9BDgEQgQ1"+
        "BCAARwBlAG4AZQByAGEAdABlAC4AIAABcR8EQAQ+BDIENQRABEwEQgQ1BCAAMgQgAE4AWAAgAEEESgRRBDwEIAA8BDAEQgQ1BEAEOAQwBDsEMAQgADgEIAA+BEIEQQRD"+
        "BEIEQQRCBDIEOAQ1BCAAQQRCBD4EOwQ6BD0EPgQyBDUEPQQ4BDkELgABQx0ENQQgAEMENAQwBDsEPgRBBEwEIAA+BEIEPgQxBEAEMAQ3BDgEQgRMBCAAQgRABDAENQQ6"+
        "BEIEPgRABDgETgQuAAFJHwRABD4EMgQ1BEAETARCBDUEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADIEIAA+BD8ENQRABDAERgQ4BDgEAR0gABQgIAAU"+
        "BDgEMAQzBD0EPgRBBEIEOAQ6BDAEATUfBEAEPgQyBDUEQARMBEIENQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AATkfBEAEPgQyBDUEQAQ6BDAEIAA/"+
        "BDAEQAQwBDwENQRCBEAEPgQyBCAAOAQgAEAEMARBBEcEUQRCBAE/HgQ6BD0EPgQgAFcAaQBuAGQAbwB3AHMAIAA9BDUEIAA+BEIEOgRABEsEOwQ+BEEETAQuACAAGgQ+"+
        "BDQEIAABPx0ENQQgAEMENAQwBDsEPgRBBEwEIAA/BD4EOgQwBDcEMARCBEwEIAA/BEMEQgRMBCAAMgQgAE4AWAAuACAAAS8jBDoEMAQ2BDgEQgQ1BCAAPQQwBEcEMAQ7"+
        "BD4EIAAyBEAENQQ3BDAEPQQ4BE8EAUEjBDoEMAQ2BDgEQgQ1BCAARgQ1BD0EQgRABCAAMgQ4BD0EQgQ+BDIEPgQzBD4EIAAyBEAENQQ3BDAEPQQ4BE8EAVMjBDoEMAQ2"+
        "BDgEQgQ1BCAAQgQ+BEcEOgRDBCAAPQQwBCAAMgQ1BEAERQQ9BDUEPAQgAEMEQAQ+BDIEPQQ1BCAANwQwBDMEPgRCBD4EMgQ6BDgEAVMSBDUEQARFBCAANAQ+BDsENgQ1"+
        "BD0EIAA9BDAERQQ+BDQEOARCBEwEQQRPBCAAMgRLBEgENQQgADQEPQQwBCAAPwQ+BCAAWgAgAE0AQwBTAC4AAREwAC4AIwAjACMAIwAjACMAABcSBEsEMQQ+BEAEIAAy"+
        "BEUEPgQ0BDAEARcSBEsEMQQ+BEAEIAAyBDUEQARFBDAEARkgABQgIAAgBDUENwRDBDsETARCBDAEQgQBEyAAFCAgAB4ESAQ4BDEEOgQwBAEPGgQ+BDQEIABOAFgAIAAB"+
        "LRIESwQxBD4EQAQgADIEIABOAFgAIAA3BDAEPQRPBEIELgAgABoEPgQ0BCAAAV1OAFgAIAA9BDUEIAA/BD4ENARCBDIENQRABDQEOAQ7BCAAQQQ9BE8EQgQ4BDUEIAAx"+
        "BDsEPgQ6BDgEQAQ+BDIEOgQ4BCAAOAQ9BEIENQRABEQENQQ5BEEEMAQuAAEHIAAUICAAAREgABQgIAAiBD4ERwQ6BDAEAWUeBEIEOgRABD4EOQRCBDUEIAA8BDgEOwQ7"+
        "BDgEPAQ1BEIEQAQ+BDIEQwROBCAAQwBBAE0ALQA0BDUEQgQwBDsETAQgADIEIABNAGEAbgB1AGYAYQBjAHQAdQByAGkAbgBnAC4AAUUdBDUEQgQgADAEOgRCBDgEMgQ9"+
        "BD4EOQQgAD4EPwQ1BEAEMARGBDgEOAQgAFAATABBAE4AQQBSAF8ATQBJAEwATAAuAAFlHQQ1BCAAPQQwBDkENAQ1BD0EIAA/BEAEOAQ3BD0EMAQ6BCAAUwBQAEkAUgBB"+
        "AEwAXwBQAE8AQwBLAEUAVAAuACAAHwRABD4EMgQ1BEAETARCBDUEIABIBDAEMQQ7BD4EPQQuAAFhUwBwAGkAcgBhAGwAIABQAG8AYwBrAGUAdAAgAHwAIABMAGUAZwBh"+
        "AGMAeQAgAHAAYQByAGEAbQBlAHQAZQByAHMAIABWADEALgAwADQALQBWADEALgAwADUAIAB8ACAAAS1TAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0ACAAVgAxAC4AMQA1"+
        "ACAAfAAgAAAdIAB8ACAAUwB0AGEAbgBkAGEAcgBkACAAWABZAAAjIAB8ACAAUAByAG8AZwByAGUAcwBzAGkAdgBlACAAWABZAAAXIAB8ACAATwBwAGUAbgAgAEEAcgBj"+
        "AAAVIAB8ACAATABhAHkAZQByAHMAIAAAEyAAfAAgAE0AbwB2AGUAcwAgAABzUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuACAAIAQwBEEERwRRBEIEIAA9BDUEIAA/"+
        "BD4ENARCBDIENQRABDYENARRBD0ELgAgABIESwQyBD4ENAQ4BEIETAQgACMEHwQgAD0ENQQ7BEwENwRPBC4AAYDZIAAUBDIEOAQ2BDUEPQQ4BDkEIAA9BDUEQgQuACAA"+
        "GARBBD8EQAQwBDIETARCBDUEIAA/BDAEQAQwBDwENQRCBEAESwQgADgEIAA/BD4EMgRCBD4EQAQ4BEIENQQgAEcAZQBuAGUAcgBhAHQAZQAuACAAIQRCBDAEQgRDBEEE"+
        "IABSAGUAcABvAHMAdAAgADwEPgQ2BDUEQgQgAEEEPgRFBEAEMAQ9BE8EQgRMBEEETwQgADgEIAA0BDsETwQgAD8EQwRBBEIEPgQzBD4EIAA/BEMEQgQ4BC4AATUgAB0E"+
        "NQQgAEMENAQwBDsEPgRBBEwEIAA+BEcEOARBBEIEOARCBEwEIAA/BEMEQgRMBC4AAVMdBEMENgQ9BDAEIAA+BD8ENQRABDAERgQ4BE8EIABRAE0AXwBTAFAASQBSAEEA"+
        "TAAgAJIhIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUAC4AAU0UBDsETwQgAD8EMARABDAEPAQ1BEIEQAQ+BDIEIAA+BEIEOgRABD4EOQRCBDUEIAA+BD8ENQRABDAE"+
        "RgQ4BE4EIAAyBCAATgBYAC4AAYCzUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuACAAHwRABD4EMgQ1BEAETARCBDUEIABBBEIEMARCBEMEQQQgAD4EPwQ1BEAEMARG"+
        "BDgEOAQuACAAHwRABDgEIABSAGUAZwBlAG4AIABBBEIEMARABEsEOQQgAD8EQwRCBEwEIAA9BDUEPwRABDgEMwQ+BDQENQQ9BCAANAQ7BE8EIAAyBEsEMgQ+BDQEMAQg"+
        "ACMEHwQuAAFPIQQ/BDgEQAQwBDsETAQ9BDAETwQgAD4EMQRABDAEMQQ+BEIEOgQwBCAAOgQwBEAEPAQwBD0EMAQgABQgIABWADEALgAxADUAIAAUICAAATlZAG4AawBn"+
        "AFEARgBSAHYAYgBuAGwAZgBSAG0AOQA0AGUASABnAGcASwBGAFIASABLAFEAPQA9AAAAANKlB8Ywwg9BiQPajSlME6cACLd6XFYZNOCJAgYNBSACAQ0NCAACEQgRCBEI"+
        "BwACEQgRCA0DIAANBCAAEQgFIAENEQgFAAERCA0DIAAOAygADQIGAgMgAAECBggDBhIcAyAAAgMGEgwHBhUREQERCAMgAAgDKAACAygACAMGEQgHIAIBEQgRCAYgAgIR"+
        "FA0EBh0RFAMGEhgFIAEBEQgJIAEBFRIVAREUCCADAR0RFAgIBiACDREIDQUgAQIRCAcgAwIRFA0NCCADAhEIEQgNCwYVEhUBFRIVAREIDSABARUSFQEVEhUBEQgJIAEB"+
        "FRIVAREICQABDRUSFQERCAggAwERCBEICAwgAwERCA0VEhkBEQgDBh0NAwYdCAcgAwESGA0NBSABEQgICSADEQgRCA0RCAYgAggRCA0NIAMVEhUBEQgRCBEIDQwAAwEV"+
        "Eh0CCBIoCAgGIAIRCAgNDiACFRIVARUSFQERCA0CDCADFRIVAREIEhgNDQQgAQEICBgtRFT7IRlAAwYSEAcGFRIVAREgAwYSJAcgAgESHBIQCAACEQgRCBEgCyADAhIM"+
        "EBEgEBEICiADAhEIESAQEQgKAAMRCBEIEQgRIAMGESAGIAIBEQgNDSAFAhEIEBEIEBEIDQ0HIAICEQgRIAkgARUSFQERFA0FIAINDQ0GIAMNDQ0NCCACEQgRCBEIBiAC"+
        "EQgNDQ4gARUSFQERCBUSFQERCAogAgEVEhUBEQgCDQADCBUSFQERCBEIEA0PAAIVEhUBEQgVEhUBEQgIFSADFRIVAREIFRIVAREIFRIVAREIDQQoABEIAwYSLAsgBwES"+
        "LA0NDQ0NDQggAhEIDRARCAUgAREIDQkgBAINDREIESANIAUCEQgRCBEICBARCA0gBgINDREIEQgRCBEIBiADAQ0NCAMGEiEDBhIlDgADFRIVARI0EikRLRIxAgYOgnQS"+
        "BCAAUwBwAGUAYwBpAGYAeQAgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAMgRLBDEENQRABDgEQgQ1BCAAMgQ1BEAERQQ9BDgENQQgADoEQAQ+BDwEOgQ4"+
        "BCAAOgQwBEAEPAQwBD0EMAQgADgEIAA+BEEEQgRABD4EMgQ6BD4EMgQgADgEOwQ4BCAAMwRABDAEPQRMBCAANAQ9BDAEIABBBCAAPwQ7BD4EQQQ6BD4EQQRCBEwETgQg"+
        "ADMEQAQwBD0EOARGBCAAPQQwBCAAMgRLBEEEPgRCBDUEIAAyBDUEQARFBDAELgAgABQEOwRPBCAAMgQ9BDUESAQ9BDUEOQQgADoEQAQ+BDwEOgQ4BCAAPAQ+BDYEPQQ+"+
        "BCAAPgRBBEIEMAQyBDgEQgRMBCAAVABvAG8AbAAgAFMAaQBkAGUAIAA9ACAASQBuAHMAaQBkAGUALgAgABIEPQRDBEIEQAQ1BD0EPQQ4BDUEIAA6BD4EPQRCBEMEQARL"+
        "BCAAOARBBDoEOwROBEcEMAROBEIEQQRPBC4AIAAUBDsETwQgADIERQQ+BDQEMAQgAEcENQRABDUENwQgADMEPgRCBD4EMgQ+BDUEIAA+BEIEMgQ1BEAEQQRCBDgENQQg"+
        "AEMEOgQwBDYEOARCBDUEIAA1BDMEPgQgAD4EQgQ0BDUEOwRMBD0EPgQgADIEIABCAGwAYQBuAGsAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AIAAUBD0EPgQgAEMEOgQw"+
        "BDYEOARCBDUEIABHBDUEQAQ1BDcEIABTAHAAZQBjAGkAZgB5ACAARgBsAG8AbwByAC4AAwYRNQMGETkHAAINETkROQgAAhE5ETkROQYgARE5ETUGIAERCBE1BSABDRE1"+
        "ByACETURCA0IAAISJRI9EiEIAAISOBI9EiEEIAASOAQAAQINCiACFRERAQ0RRQgFIAEBEjENAAEBFRIVARUSFQERCAYgARIcEjEXIAUBHRgVEhUBFRIVAREIFRJJARFN"+
        "AgIkcQBtAF8AcwBwAGkAcgBhAGwAXwBzAGUAdAB0AGkAbgBnAHMAgypFAFYARQBOAFQAIABxAG0AXwBzAHAAaQByAGEAbABfAHMAZQB0AHQAaQBuAGcAcwAKAHsACgAg"+
        "ACAAIABVAEkAXwBMAEEAQgBFAEwAIAAiAFMAcABpAHIAYQBsACAAUABvAGMAawBlAHQAIgAKACAAIAAgAFAAQQBSAEEATQAgAGMAbwBtAG0AYQBuAGQAXwBzAHQAYQB0"+
        "AHUAcwAKACAAIAAgAHsACgAgACAAIAAgACAAIABUAFkAUABFACAAbwAKACAAIAAgACAAIAAgAEQARQBGAFYAQQBMACAAIgBJAG4AYQBjAHQAaQB2AGUAIgAKACAAIAAg"+
        "ACAAIAAgAE8AUABUAEkATwBOAFMAIAAiAEEAYwB0AGkAdgBlACIALAAiAEkAbgBhAGMAdABpAHYAZQAiACwAIgBVAHMAZQByACAARABlAGYAaQBuAGUAZAAiAAoAIAAg"+
        "ACAAIAAgACAAVQBJAF8ATABBAEIARQBMACAAIgBTAHQAYQB0AHUAcwAiAAoAIAAgACAAfQAKACAAIAAgAFAAQQBSAEEATQAgAHAAcgBvAGcAcgBlAHMAcwBpAHYAZQBf"+
        "AHgAeQAKACAAIAAgAHsACgAgACAAIAAgACAAIABUAFkAUABFACAAYgAKACAAIAAgACAAIAAgAEQARQBGAFYAQQBMACAAIgBGAEEATABTAEUAIgAKACAAIAAgACAAIAAg"+
        "AFUASQBfAEwAQQBCAEUATAAgACIAUAByAG8AZwByAGUAcwBzAGkAdgBlACAAUwB0AGUAcABvAHYAZQByACIACgAgACAAIAB9AAoAIAAgACAAUABBAFIAQQBNACAAbABp"+
        "AG4AZQBhAHIAXwBoAGUAbABpAHgACgAgACAAIAB7AAoAIAAgACAAIAAgACAAVABZAFAARQAgAGIACgAgACAAIAAgACAAIABEAEUARgBWAEEATAAgACIARgBBAEwAUwBF"+
        "ACIACgAgACAAIAAgACAAIABVAEkAXwBMAEEAQgBFAEwAIAAiAEwAaQBuAGUAYQByAGkAegBlACAASABlAGwAaQB4ACIACgAgACAAIAB9AAoAfQAFAAEBElEJAAMBElUS"+
        "MRIQBwADDRJZDQ4IAAQNEl0NDQ4JAAMBEmESEBIxCwAEEgwSZRIQEgwCBwACDRJpEjgJAAMBEm0SEBI4CQADARJxEhASOAYAAR0NEjEJAAMBEkgSMRIcAwYRdQogBQER"+
        "IA0NEXUCCPyp8dJNYlA/AwYSPQMGEnkDBhI4BwYVEhUBEkQGAAINEnkIBQABAhJ5BwACARJ5EhAJIAQBEQgNDRF1DCADFRIVAREIDQ0QDQkAAxEIEQgRCA0LIAYBEQgR"+
        "CAgNDQ0HIAMBEgwNDQYGFRERAQ0FAAECEjEFAAEIEjEIAAISSBI9EjEGAAEdDRE1BCABARgGAAIBEn0NBgABAhGAgQYAAgESfQIFAAEBEjEEIAEOAgcgAhIxEjECDFEA"+
        "TQBfAFMAUABfAAYAAg0SMQ4HAAMIEjEOCAgAAhJMEjESeRR1AHMAZQByADMAMgAuAGQAbABsABJnAGQAaQAzADIALgBkAGwAbAACBgkEgADIgAIGGAkABRgYGBgSVBgF"+
        "AAICGBgPAAwYCQ4OCQgICAgYGBgYBQACAhgOCAADCBgSgIUIBwAEGBgJGBgHAAQYGAkYDgUAAgIYAgYAAwIYGAIEAAECGAUAAhgYCQcAAgIYEBFkCQAEAhARXAkCCQoA"+
        "BwIYGAgICAgJCAADCBgQEVwYCgAFCBgOCBARXAkEAAEYGAUAAggYGAUAAggYCBEADhgICAgICAkJCQkJCQkJDgQAARgIBgADGAgICAUAAhgYGAoABAIYHRFYHQgICAAD"+
        "AhgdEVgIBAABGA4GAAMICAgIAwYSMQMGEkgHBhUREQERNQcGFRIdAggYBwYVEh0CCA4HBhUSHQIICAwGFRIdAggVEhUBEiEGBhUSFQEYBAYSgIkFIAIBDg4GAAMBGA4O"+
        "ByACAQ4SgIkIIAMBEj0SMQIEAAEODQYgAgEIES0FIAESIQgEIAEYGAQgAQgIBiADGAgJCAUgAgEIDgQgAQ4IDCAJAQgODggICAgJAgcgBAEICAgOBiADAQgIDgggBQEI"+
        "CAgIDgkgBgEICAgIDg4KIAYBCAgICA4dDgUAAgIYCAQgAQECBSACAQ4CBSACDQgOCSAEARgdEVgICAUgAQERYAUgAgEICAcgBBgYCRgYBCABCBgFIAIBHBgNIAYSgI0Y"+
        "CRgYEoCRHAYgARgSgI0HIAQBCAgICAMGEVwKVgAxAC4AMQA1AAcABAgYDg4JBQACAQ4CBgABDhKAiQYAAQESgJUJAAEVEREBETUOBAAAEj0EAAEIDgMAAAEEAQAAAAYg"+
        "AQERgK0EAAENDQQgAQEOAwcBDQQgAQ4OBgADDg4ODgUAAg4ODggHBA0dDR0NCAkHBBEIDREIEQgFAAINDQ0GFRIVAREUBSAAHRMAByACCBEUERQEIAEIDQQHAg0NBxUS"+
        "gMEBERQHFRKAxQERFBAAARUSgMUBEwAVEoDBARMAEBABBAEdHgAICBUSgM0BHgAECgERFAYHAwgIEmwFBwMIDQ0GBwMCCBEUAwcBCAoVEhUBFRIVAREICSAAFRGA1QET"+
        "AAsVEYDVARUSFQERCAQgABMABhUSFQERCAUgARMACAcVEYDVAREIBSABARMATwcZFRIVAREUDRUSFQERCBEIEQgNFRIVAREIDQ0RCA0NEQgIFRGA1QEVEhUBEQgVEYDV"+
        "AREIEQgRCBURgNUBEQgRCA0NFRGA1QERCBEIEQgPBwYNDQ0NEQgVEYDVAREICAcEDQ0RCBEIDgcEDREIEQgVEYDVAREIBhUSGQERCAsHBxEIEQgNDQgIDQcHBA0NCBEI"+
        "CwcGDREICBEIDREICwcICAgNCAgIDREICAADARKAyQgIHwcQCAgICB0ICAgIFRIVAREICBUSFQERCAgIHQgdCAgHFRIdAggSKAggAgITABATAQcgAgETABMBBgcCEigS"+
        "KAQHAggIBRUSSQEICyAAFRKA4QITABMBCBUSgOECCBIoCyAAFRGA5QITABMBCBURgOUCCBIoBSABAhMABiABEwETAAUAAggICEMHGhUSHQIIEigdCAgIAgICAggVEkkB"+
        "CBUSFQEVEhUBEQgIFRIVAREICAgRCBIoCA0IEQgRCBEIFRGA5QIIEigRCBEICQcCFRIVAREICAYVEhUBESAGFRERAREIEAcFEQgRCBEIEQgVEREBEQgGBwIRCBEILgcb"+
        "ESARCBEICA0ICBEIEQgNEQgIDREIESARCA0IEQgNEQgRCBEIEQgRCBEIEQgNBwQVEhUBESAIESARCAQHAREIEAcHEQgRCBEIEQgRCBEIEQgGIAIBCBMACyACAQgVEoDp"+
        "ARMAKQcVAg0IEQgIEQgRIBEICBEIDRUSFQERIAgRCBEIEQgRCBEIEQgRCBEIBQcCEQgNCBUSgO0CDREIIAcPCA0RCBEIEQgNFRKA7QINEQgNCA0RCBJwEQgRCBEIJQcV"+
        "DREIDQ0RCBEIEQgRCA0NCA0RCBEIEQgRCBEIEQgRCBEIEQhCByURCBEIDQ0CEQgRCA0RCBEIDQINEQgRCA0NDRJ0EQgRCBEIEQgRCBEIEQgRCBEIEQgRCBEIEQgRCBEI"+
        "EQgRCBEIFwcLCBEIEQgRIBEIEQgRCBEIEQgRCBEICgcCFRIVAREIEQgEBwESeAcGFRIVAREUDQcECBUSGQERCBJ8ESAEBhKAgAYAAw4cHBwLBwQIESASgIQSgIAIBwYN"+
        "DQ0NCA0JBhUSgO0CDREIBCABDQ0KBwQRCBEIEQgRCAcVEoDtAg0NEAcGFRKA7QINDQ0NCA0SgIgcBxUCDQ0NDQ0NDQ0NEQgICA0NDQ0RCBEIEQgRCAUVEhUBDQUAAQ4d"+
        "HDEHHg0NDQ0NDQgVEhUBEQgVEhUBDQ0IDQ0NDQ0NCAgRCBEIEQgNDQ0RCBEIEQgRCB0cBRUSFQEIGwcNHQIVEhUBCAgIDQgRFAgNFRIVAREICAIRCBwHDxUSFQERCAgR"+
        "CBEIEQgNDQ0NDQgCEQgRCBEIBwcECAgNEQgQBwcdDQgVEhUBEQgICA0RCEYHKAgVEhUBEQgVEhUBEQgVEhUBEQgICA0dDR0NHQUICAIIDQ0FHQ0ICBUSFQEICAUICAgI"+
        "CAgIDQ0ICBEIEQgNEQgRCBEIGQcNFRIVAREgCBEIEQgRCA0NCA0NAhEIESAOFRIVARUSFQEVEhUBEQhrBygNDQ0NCBUSFQEVEhUBFRIVAREICA0VEhUBFRIVAREICAgV"+
        "EhUBFRIVAREIDQgIAggNDQgVEhUBEQgIAggIDQgVEhUBEQgNCBUSFQERCBUSFQERCBIYFRIVAREIDREIAggVEYDVAREIERQOBwoNDQ0NDQ0NDREIEQgbBxIRCBEIDQ0N"+
        "CA0NDQ0RCAgRCBEIDREICBEICgcFEQgRCA0NEQgsBxkRCA0NDREIEQgRCBEIESARIA0NCA0NEQgRCBEIEQgRCBEIEQgRCBEIEQgQBwgRCBEIEQgRCA0NEQgRCAYVEhUB"+
        "EjQGFRJJARFNBiABEiERLQQgABFNBiAAHRKA/SEHCxUSFQESNBUSSQERTRIhCBI0EoD9EiESNBI0HRKA/QgGIAMBDQ0NBCAAEikHFRGA1QESNA0HAxI0EiUVEYDVARI0"+
        "BSAAEoEBCCABEoEFEoD9BSAAEoENBCAAETUJIAIBEBE5EBE5DgcFEiUSgQUSOBKBDRI4AyAAHAUVEREBDQUAAQ4dDiUHFQ4dDR0NDg0NETkRORE5ETkNFRERAQ0dHB0N"+
        "CB0NCB0ODQ0NBQAAEoEZBSAAEoEdCSADARFNCBARTQcAARKA+RFNBSAAEYEpDAcEEU0SgSURgSkROQ8AAggVEhUBEQgVEhUBEQgMBhUSgMEBFRIVAREICxUSgMEBFRIV"+
        "AREICiABARUSgMEBEwAGFRIVARIYLgcMFRIVARIYFRIVAREUCBUSFQERCAgVEhUBERQICBEUCBEUFRGA1QEVEhUBEQgEIAASQQ0gBAERTRGBLRAIEB0YBSACDg4OGAcH"+
        "CB0YEjgVEhUBFRIVAREIEhwSgIkSHAcgAgEYEBFFBAYRgTUEBhGBOQkgAwEYEAgQHRgHIAIBGBARTQUgABGBSQUgABKBTQUgABKBUQ0gBgERTQ0NDRAIEB0NYgcoEoEZ"+
        "CBgRRRUREQENDQgdGBUSFQEVEhUBEQgYEU0SgPkSgT0IHQ0VEhUBEQgIETUNEQgNFRIVAREIEQgIAggVEhUBEQgCAhUSFQERCAgdGAgdGAgVEREBDREIEQgRCBEICCAD"+
        "ARFNCBAICSAAFRGBVQETAAcVEYFVARFNByACARFNHQ0pBwwCEoD9EoEZFRIVARUSFQERCBUSSQERTQgdGAgRTR0NCBURgVUBEU0IAAMCDg4RgVkGIAESgV0OBSAAEoFl"+
        "BSAAEoFpBSAAHRJRBSAAEoFxBSAAEYF1CgcEElESUR0SUQgFIAARgXkFIAARgYEFBwINHQ4FIAASgX0FIAASgYUIIAMBEU0IEA0EIAASXQcHAxKBGQgNBSAAEYGJBCAA"+
        "ElkFIAARgY0LBwQRgYkOEgwRgY0FIAARgZEFIAASgZUEIAAROQkHBA0NEoGVHQ4FIAARgZkGIAAdEoGdBCAAEmUFIAARgaEIIAEBEB0SgZ0MBwUSZQ0NHRKBnREIBSAA"+
        "EYGpCCADARFNCB0NBAcBHQ0FIAASga0HIAESVRKA/QUAAgIODgUgABKBsQUgABGBtQUgABKBvQUgABKBxQUgABKByQQgABJtBSAAEoHRBSAAEYHVBSAAEYHZBSAAEYHd"+
        "BCAAEnEFIAASgeEFIAARgeUFIAASgekFIAASgfEGIAESgfUIBSAAEYH5BCAAEmEEIAASaTIHFRI4HQ0SEBGBLQgdGAISVRKBxRKByRJtEoHhEoH1DRJdEiUSgQUSEB0R"+
        "gS0dEYEtCAsgAgEQEYH9EBGCAQgHAhGB/RGCAQYVEhUBEkQHBhUSFQERCAYGFRIVAQ0NBwcRCA0RCA0NEQgRCCUHEwgNDQ0VEhUBEQgNCA0NCAgICBUSGQERCBKAjBEg"+
        "EQgRCBEIBgcEDQ0NDQ0HCBIQDQ0ICA0RCBEIDwcIEhARCA0RIBEIDQ0RCCoHHBIQDQ0NCAgNDQ0NDRUSFQERCBEIEQgNDQgRCAgIEQgIDQgNCBEIEQgIIAMCDhGCDQgF"+
        "IAIIDggOBwYSSBIcEkwSEBIcEkgFIAASghUGIAIBGBAYBSAAEoIZBSAAEoIdBAYRgiUEBhGCKQkgAwEYEBGCIQ4HFRGA1QESRAQGEYIxBAYRgjUIIAIBGBARgi0EBhGC"+
        "PQQGEYJBCCACARgQEYI5CCACARgQEYJFPQcYEoEZGBgdDR0NDQ0RgiESRB0NEYIxEYI1EYItEYItHQ0NEYI5EYI5EYJFEYJFEYIhHQ0VEYDVARJEEQgFIAASgkkHIAES"+
        "URKCSQQgAQENCCACARKCSRJRBwcCEoJJElELIAMCCBARdRARgk0GIAERgIEICQcEAggRdRGCTQQgABJ9BSABARJ9BwcDEn0SfQgFIAASglEFIAASglUFIAASglkFIAEB"+
        "ETUFIAEBETkFIAEBEXUHIAIBDRGCXQYgAQESglEGIAEBEYJhBiABARKCWQYgAQESglUbBwkSEBJ9DRJEEoJREoJVEoJZFRGA1QESRBEICCABEYCBEoJJCCACAhKCSRAO"+
        "DSADAhKCSRARdRARgk0IIAESglESgkkIIAESglUSgkkIIAESglkSgkkJIAIBEA0QEYJdBSAAEYJhRgceEhAdDRJ9EoJJCAIIEoJJDhJREoJJCBJEEoJJEXURgk0SglER"+
        "NQ0Rgl0SglUSglkdHBURgNUBEkQdHBEIEQgRCBEIEQgGIAESgIUOBQACDhwcKQcUEoCFEhAdDh0cHRwdHB0ODQ0dHB0cHRwdHB0OHRwdHB0cHRwdHB0cByADARFNCAgH"+
        "IAMBEU0IDRAHBRIQEoEZEkwVEREBDR0NBQAAEoJpBSAAEoJtBCAAEj0JIAIRgnERgnUOBiABAhKA/QcgAQEdEoD9ByACARGCcQ4FIAARgn0IIAIBDh0SgIkkBwwSgmkS"+
        "KRIQEYJxEjESVRKAiRKAiRIxHRKA/R0SgP0dEoCJBSACDQ4ICAcDEkwSEBIQBSACAQ4IBSACAQ4NCSAEAQ4ICBGCiQkgBAEOCA0RgokHFRKCjQIOCAcVEoKNAg4NFQcE"+
        "EhAVEoKNAg4IFRKCjQIODRKAkAYVEh0CCBgGFRIdAggOBhUSHQIICAsVEh0CCBUSFQESIQUVEhUBGAMAAA4HAAQODg4ODgYVEREBETUKBwQdDh0OEQgdDgsHBRJMEhAd"+
        "DQgdDQUAABKCmQcgAg4OEoKdBhUSFQESIQoHAhIhFRIVARIhBQcBEoCFAwcBGAcVEYDVARIhEQcHEiEODhURgNUBEiENHQ4ICAABEoKhEYKlBgABCBKCoRgHDxFkCAgY"+
        "EVwICAgICB0OHQ4dDh0OHQ4GBwMIDh0cBAcBEjgFIAIOAwMMAAQCDhGCrRKCnRANIQcOFRERAQ0SOBJ5CBIQEQgSLBJIDg4SEBJIFRERAQ0dHAQHAhgYCgYVEoDtAhEI"+
        "EVgGIAERWBEIBAYSgJQHBhUSFQERWAkVEoDtAhEIEVgGFRIVARFYfQcgGBgVEhUBEVgVEhUBCBUSFQERCBEIGBgVEREBEQgSLBIQCB0RWB0RWAgVEhkBEQgSgJgVEhUB"+
        "EQgVEhUBEVgRCBFYCBKAlBURgNUBFRIVAREIFRGA1QERCBUREQERCBEgHRFYFRGA1QEVEhUBEQgVEYDVAREIHRFYHRFYBAABCBgDIAAKBwACHBgSgqEJBwMSgIkSgIkY"+
        "CAAEAR0FCBgIBgADARgICAYAAwEYCAYDAAAIBAABARwEAAEBGAYVEYDVARgPBwcYElQKGAgYFRGA1QEYBSAAEoK1AyAAGAUgABKCuQUgABKCvQYgAQESgP0ZBwoIEjES"+
        "gIkOEoCJFRERARE1DQ0RCBKAiQUgABKCwQcHAw4SgsEYBQcBEoLFBgcCEoK1CAQGEoCcBAYRgskDBhFNDyAFAQ4QEYLJEBFNHQ0QCBoHBhKCaRGCcRKAoBKAnBUREQER"+
        "NRUREQERNQUgABGC0QcHAhKCaRI9BSAAEoD9FgcKEjESgmkSPRJIEoCJAg4SgIkIHRwIIAIBGBARgtUSBwcSPRKBGRgRgtUSggUSgIkIBQAAEoLZBQABHQUOBSABDh0F"+
        "CAEACAAAAAAAHgEAAQBUAhZXcmFwTm9uRXhjZXB0aW9uVGhyb3dzAdApAgAAAAAAAAAAAO4pAgAAIAAAAAAAAAAAAAAAAAAAAAAAAAAAAADgKQIAAAAAAAAAAAAAAAAA"+
        "AABfQ29yRGxsTWFpbgBtc2NvcmVlLmRsbAAAAAAA/yUAIAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAQAAAAGAAAgAAAAAAAAAAA"+
        "AAAAAAAAAQABAAAAMAAAgAAAAAAAAAAAAAAAAAAAAQAAAAAASAAAAFhAAgBUAgAAAAAAAAAAAABUAjQAAABWAFMAXwBWAEUAUgBTAEkATwBOAF8ASQBOAEYATwAAAAAA"+
        "vQTv/gAAAQAAAAAAAAAAAAAAAAAAAAAAPwAAAAAAAAAEAAAAAgAAAAAAAAAAAAAAAAAAAEQAAAABAFYAYQByAEYAaQBsAGUASQBuAGYAbwAAAAAAJAAEAAAAVAByAGEA"+
        "bgBzAGwAYQB0AGkAbwBuAAAAAAAAALAEtAEAAAEAUwB0AHIAaQBuAGcARgBpAGwAZQBJAG4AZgBvAAAAkAEAAAEAMAAwADAAMAAwADQAYgAwAAAALAACAAEARgBpAGwA"+
        "ZQBEAGUAcwBjAHIAaQBwAHQAaQBvAG4AAAAAACAAAAAwAAgAAQBGAGkAbABlAFYAZQByAHMAaQBvAG4AAAAAADAALgAwAC4AMAAuADAAAABAABAAAQBJAG4AdABlAHIA"+
        "bgBhAGwATgBhAG0AZQAAAFEATQBTAHAAaQByAGEAbAAxADEANQAuAGQAbABsAAAAKAACAAEATABlAGcAYQBsAEMAbwBwAHkAcgBpAGcAaAB0AAAAIAAAAEgAEAABAE8A"+
        "cgBpAGcAaQBuAGEAbABGAGkAbABlAG4AYQBtAGUAAABRAE0AUwBwAGkAcgBhAGwAMQAxADUALgBkAGwAbAAAADQACAABAFAAcgBvAGQAdQBjAHQAVgBlAHIAcwBpAG8A"+
        "bgAAADAALgAwAC4AMAAuADAAAAA4AAgAAQBBAHMAcwBlAG0AYgBsAHkAIABWAGUAcgBzAGkAbwBuAAAAMAAuADAALgAwAC4AMAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIAIADAAAAAA6AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA==";
}
#endif
