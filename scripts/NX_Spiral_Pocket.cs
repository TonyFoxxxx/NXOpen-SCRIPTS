// NX_Spiral_Pocket — Спиральная обработка карманов · V1.12
// SCRIPT_VERSION: V1.12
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
    public bool Native,Inward,Progressive,ArcCenterStart,LinearHelix;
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
            throw new Exception("Это операция из старого шаблона без настроек. Создайте SPIRAL_POCKET из QM_SPIRAL V1.12 и укажите параметры в NX.");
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
        if(Native(op))throw new Exception("Параметры V1.12 задаются в самой операции NX.");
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
    public const string SCRIPT_VERSION="V1.12";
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
                prompt+="\r\n\r\nДля установки галочек Spiral Pocket журнал подключит личный каталог UGII_CAM_USER_DEF_EVENT_DIR и перечитает текущую конфигурацию CAM. Сохраните работу перед установкой.";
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
internal static class SPInstall {
    internal const string Variable="QM_SPIRAL_PLANAR",LegacyVariable="QM_SPIRAL_POCKET",LibraryName="QMSpiral112.dll";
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
        if(Active(s)&&string.IsNullOrEmpty(prior))throw new Exception("В этой сессии уже подключён другой QM_SPIRAL. Сохраните работу, перезапустите NX и запустите журнал V1.12 до создания операции.");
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
    const string Events="UGII_CAM_USER_DEF_EVENT_DIR";
    static readonly string[] Keys={SPInstall.Variable,SPInstall.LegacyVariable,Events,Sets};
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
        for(int i=0;i<Keys.Length;i++){
            string key=Keys[i];before[i]=account.Read(key);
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
        Apply(before,new[]{dll,dll,events,next},true);
        return now;
    }
}
#endif

#if !SPIRAL_MODULE
internal static class SPPayload {
    internal const string Hash="D66C2ABAEB27681931293BC651AED1473EB1E48D4838689EEE17F5AB32C216E3";
    internal const string Data=
        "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"+
        "AntMAAAEfCMAAAQoRQAAChISKEkAAAYTExEPLBwCe0wAAAR8IwAABChBAAAKLQoRESgPAAAKZRMSERIRDDQMERITDBEQEw0RExMOERAXWBMQERARC28nAAAKPz3///8R"+
        "DCP////////vfzMLcoUXAHBzEAAACnoRCxENbygAAAoRDihKAAAGExQRCxENb1wAAAoRDywbAntSAAAEFhEUFm8gAAAKcyQAAAZvRgAACisOAhEUFm8gAAAKKD4AAAYC"+
        "JXtOAAAEF1h9TgAABAIRFBEKFv4CKEgAAAYRDywTAgJ7UgAABG8+AAAKF1l9XAAABBEKExUWExY46AAAABUTFxUTGAcjmpmZmZmZCUBaI3sUrkfheoQ/WBMZFhMaK1gR"+
        "BREVEQlYb1sAAAoRGm8oAAAKExsRGygjAAAGERQoIwAABlojAAAAAAAAAAAxIxEbAigzAAAGEhwoSQAABhMdERwRGTQMERwTGREaExcRHRMYERoXWBMaERoRBREVEQlY"+
        "b1sAAApvJwAACjKTERcWMmgRBREVEQlYb1sAAAoRF28oAAAKERgoSgAABhMeAhEUER4HKEwAAAYTHxEfLDsCER8XKEgAAAYRFREJWBMVEQURFW9bAAAKERdvXAAAChEe"+
        "ExQXExYRFREJWBYyDBEVEQlYEQQ+BP///xEWLB8RFRYwDQJ7TAAABHsiAAAELA0CERQRFRb+AihIAAAGEQtvJwAAChY9P/3//xEKEQlYEwoRChYyCREKEQQ+Gv3//wJ7"+
        "TAAABHshAAAELRwCe0wAAAR7DQAABCMAAAAAAAAAADYGAihNAAAGAntSAAAEbz4AAAoXPmoBAAACI/p+arx0k2g/KEAAAAZzFwAABhMgAntVAAAEESACe1oAAAQj/Knx"+
        "0k1iYD9YAntMAAAEewMAAAQjAAAAAAAA4D9aI/p+arx0k2g/WW8wAAAGEyECe0wAAAR7AwAABCMAAAAAAADgP1oj+n5qvHSTaD9ZEyIRIW8hAAAKEyY4ywAAABImKCIA"+
        "AAoTIxYTJAJ7UgAABG8+AAAKF1kTJStcAntSAAAEESVvPwAACns8AAAELUICe1IAAAQRJRdZbz8AAAp7OgAABAJ7UgAABBElbz8AAAp7OgAABHMTAAAGEycSJxEjKBQA"+
        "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"+
        "Bt5ECRcuBRcTBt47BhEEKH8AAAYIb4EAAAYWEwbeKBMFctl8AHAonAEAChEFKNoAAAYoCwAAChco2QAABt4DJt4AFxMG3gARBioAAAEcAAAAAJ0AHrsAAwIAAAEAAAAA"+
        "m5sAKCEAAAEKFioKFioGKgoXKpJyjn0AcCjtAQAKct59AHAo7gEACm/vAQAKKBEAAAqAwwAABCoeAigSAAAKKkJTSkIBAAEAAAAAAAwAAAB2NC4wLjMwMzE5AAAAAAUA"+
        "bAAAAPAzAAAjfgAAXDQAACAqAAAjU3RyaW5ncwAAAAB8XgAAGH4AACNVUwCU3AAAEAAAACNHVUlEAAAApNwAABAcAAAjQmxvYgAAAAAAAAACAAABVx2iHQkKAAAA+iUz"+
        "ABYAAAEAAAC3AAAAJAAAAOQAAAD8AAAAwgEAAO8BAAAKAAAAEQAAAGQAAAAEAAAACAAAAAgAAAADAAAAJwAAACAAAAABAAAABQAAABIAAAABAAAAAAAKAAEAAAAAAAYA"+
        "3ADVAAYA5gDVAAYA7QDVAAYAWwLVAAYA8wLYAgYAUgPVAAYAqAPYAgoAVAVJBQoAYgVJBQoAhAVJBSsAjQUAAAoAkgVJBQoAogVCBQoAqgVCBQoA1wVCBQ4AGgYQBkMA"+
        "IwYAABIAZAbYAhYAfwZCBQoApwZJBQoAwwZJBQoAzQZJBQoA7gZJBQoABQdJBQoAGQdJBQoALQdJBQoAPgdJBQoATQdJBQoAkgdJBQoASwhJBQoAWAhJBQYAPwkzCQYA"+
        "XgvVAAYATQzVAAYAWgzVAAYA+AzVAAYA4g3DDQYA3Q/VAAYAYRBBEAYAgRBBEAYAqxDDDQYAwRDDDQYAzBDVAAYA1hDVAAYA+BDVAAYA/xDVAAYAWxHVAAYAaBHYAgYA"+
        "ehHVAAYAgBHYAgYAkRFBEBcArBEAAAYA4xHVAAYA/RHVAB8AGBIAAN8ArBEAAAYAaRLYAgYAPBPVAAYAVBPVABYAahNCBQoAfxNJBQoAoRNJBQoAyhNJBQoA/BNJBQoA"+
        "DhRCBQoAMBRCBQoAWhRCBQ4AkxQQBg4AqhQQBhYAyBRuBgoA3BRCBQoA4hRCBQ4ARhUQBgYAdBXVAA4AixUQBg4AqRUQBgoA5hVCBQoA6xVCBQoAvgRCBTcB8RUAAAoA"+
        "DBZCBQ4AGRYQBksArBEAAAoAXRZJBQoAbhZJBQoAhRZJBQoAtBZJBQYA8hbVAAoAJRdJBQoAPBdJBWsBXRcAAAoAhhdJBQoAohdJBQoAuxdJBQoA5xdJBWcAzBgAAAoA"+
        "/hhCBWsAHhkAAAoAORlCBQoAURlJBZMBhxkAAJMBKRoAAJMBzhoAAAoAARtJBW8AXRcAAAoAqxtJBQoAGBxJBa8BXRcAAAoARxxJBQoAVBxCBQoAaRxJBQoAfhxJBQoA"+
        "ohxJBQoAJB1JBQoATx1JBc8BXRcAAAoAdh1JBccBrh0AAAoACR5JBd8BMB4AAAoAaR5JBQoAjh5JBQoAlx5JBQoAuB5JBfMBzR4AAHcAXRcAAHcASx8AAAoAsx9JBQoA"+
        "wx9CBQcCzB8AAAoAAyBJBQ4AGiAQBg4AMiAQBg4AViAQBhsCcyAAABsCkCAAABsCVBwAABsC2CAAABsCAyEAABsCFiEAABsCNCEAABsCewEAABsClSEAABsCryEAAAoA"+
        "6SFJBQoAXCJJBQoAvyJJBQoA5CJJBQoADSNJBQoAbiNJBQoAySNJBRYAQiRCBQoAPiVCBQoAUSVCBWcCcyUAAGcCfiUAAAoAqiVJBfcAAAwAAAYAISbVAAoAXyZCBYMC"+
        "ZiYAAAYAfibVAAYAhybDDQYAvCbVAAYA8CbbJgYAESfVAAYARifVAAYASyfVAAYAbyfDDQYAjifbJgYAvSfVAAYANijVAA4ATygQBgoAbChJBQoAhihJBQoAwihCBRYA"+
        "7ChCBbcCRSkAAAoAfilCBc8ChykAABMC1ikAAAYA6SkzCQYA+ynVAAAAAAABAAAAAAABAAEACAEQABoAAAAFAAEAAQAAABAAHgAAAAkAAwANAAgBEAAnAAAABQAkABMA"+
        "AAEQAC4AAAAJACgAFgAAABAANQAAAAkAMQAgAAgBEAA9AAAABQA6ACQAAAEQAEMAAAAJAD0AJwADABAASgAAAAkASAAxAAABEABPAAAACQBKADMAAAEQAFYAAAAJAGEA"+
        "TwAAARAAYgAAAAkAZABRAIABEABqAAAACQBuAGMAgAEQAHQAAAAJAHAAZgAAABAAfQAAAAkAcABuAAABEACGAAAACQB2AG8AAAEQAIwAAAAJAIUAjAAAARAAlAAAAAkA"+
        "iQCSAAMBAACbAAAADQCvANIACwEQAKYAAAAFAK8A1gALARAAqQAAAAUAsQDXAAsBEACuAAAABQC1ANgACwEQALMAAAAFAL4A2AABABAAuwAAAAkAwgDYAAMBEAAyEQAA"+
        "CQDEAOYAAwEQADIRAAAJAMUA6AADARAAnhIAAAkAyADqAAMBEADKEgAACQDLAOwAAwEQAO4SAAAJAM0A7gADARAAARMAAAkAzwDvAAMBEABmHwAACQDRAPEAAwEQAGYf"+
        "AAAJANgA8wADARAApCcAAAkA2QD2AAMBEADKEgAACQDdAPgAAwEQADIRAAAJAN8A+gADARAAIikAAAkA4AD7AAYA/wAKAAYAAQEKAAYAawEKAAYAbQEKAAYAcgEKAAYA"+
        "eAEKAAYAewEKAAYAgAEKAAYAhwEKAAYAjAEKAAYAkQEKAAYAmAEKAAYAnAEKAAYAogEKAAYAqQEKAAYArwEKAAYAswEKAAYAtgFBAAYAuwFBAAYAwQFEAAYAyAFEAAYA"+
        "zwFEAAYA2wFEAAYA6gFEAAYA9gFHAAYA+wEKAAYABgIKAAYAEQIKAAYAMwIKAAYANwIKAAYAQAIKAAYASAJEAAYATgJEAAYAVAJEAAYAZgJPAAYApAJnAAYApgJnAAYA"+
        "qAJnAAYAqgIKAAEAtQJ6AAEAtwJBAAEAuwJBAAEAwAJ/AAEAwgJ/AAYAxAIKAAYAxwIKAAYAygIKAAYAzQIKAAYAIQO6AAYAJwN/AAYALQNnAAYALwNnAAYAqAJnAAYA"+
        "pAIKAAYApgIKAAYAMQMKAAYAMwNBAAYASgNnAAYATANnAAYATgNBAAEAYAN/AAEAYgNBAAEAZQNBAAEAaAMKAAEAawMKAAYAbgMKAAYAcAMKAAYAdANnAAEAeQP+AAEA"+
        "ewMCAQEAgAMCAQYApAJBAAYApgJBAFGA2AMKAAYA3ANHAAYATANxAQYAMwNBAAYA3gNBAAYA5gNBAAYA8QNBAAYA+QNBAAYAAQR1AQYAuwFnAAYAAwRnAAYACQR9AQYA"+
        "DgQKAAYAFQQKAAYAIAQKAAYALgRBAAEANAQKAAEAOgRBAAYASQRBAAEAUQRBAAYAYwRnAAYAmQRnAAYAogSoAQYAXAUlAgYAcQUpAgYAdQVEAFaAnAU8AgYALQNlBAYA"+
        "/wBpBAYAAQFpBAYAswVpBAYAtQUKAAYAuwUKAAYA8QUKAAYA+wVBABEAFBUmElOAlwY8AlOAnAY8AgYAyQWoAQYAswUKAAYAjAEKAAYAMwOcCAYAXwdEAAYAZQcKAFGA"+
        "cQcKAAYA1wW0CAYAfgclAgYAhgclAgYAjQclAgYAkge4CAYAlwe8CAYAnQfACAYAlwY8AgYAEQMKAAYAogfECAYA+gcOCQYABAhEAAEAlQg8AgEAmwg8AlGAwQg8AgYA"+
        "TANxAQYAtQUOCQYABAhEAFGALwM8AlGA3wg8AlGA4QiqCTEA7QiyCREAoApBABEApApBABEAqgpBABEArwpBAAEAtgq0CAEAuwqSCgEAwwpEAAEAygpEAAMA0QqWCgEA"+
        "2wqaCgEA4Qq8CAEA5wpHAAEA7QqWCgEA9gqiCgEA+QqqCgEAAAuyCgEACAu6CgEADwvHCgEAGQuyCQEAHwuyCQEAJAuyCQEAKwuyCQEAMAuyCQEANQuyCQEAOwuyCQEA"+
        "QQsKAAEARwtEAAEATQtEAAEAVAtEAAEAWAs8AgEAaAvOCgEAcAs8AgEAdws8AgEAfws8AgYAfgxBAAYAgAxBAAYAwAJBAAYAYANBAAYAwgJBAAYAggxBAAYAhAyqCQYA"+
        "iQyqCQYAjAyqCQYAkgyqCQYAmQyqCQYAnwyyCQYApQyyCQYAqAy2CwYArQyyCQYAsgxBAAYAtQy2CwYAvAy2CwYAwQyqCVaAxww8AjYA1gw8AgYAfgxEAAYAgxJnAAYA"+
        "vQ4KAAYArw1EAAYAsRJEAAYAtBLACAYARA1nAAYA3RJUDwYAewNnAAYASg1nAAYAtBLACAYAFBNqDwYAJBMKAAYAZA1xAQYAeR9XFQYAfh9fFQYAiB8KAAYAkh8KAAYA"+
        "lx8KAAYASg1nAAYA8w2SCgYAtye2CwYAYAN/AAYAuicKAAYAXw7/GQYAzycRGgYAkA8WGgYANRA8AgYANSlWGwYAVSlbGwYAWSlgGwYAXSlBAAYARA3+AFAgAAAAAIYY"+
        "AwENAAEAYCAAAAAAlggJARMAAwCFIAAAAACWCBUBEwAFAKogAAAAAJYIJAEcAAcAwyAAAAAAhggwASQACQDgIAAAAACGCDkBJAAJAPAgAAAAAIYAQQEoAAkAMSEAAAAA"+
        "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"+
        "/xQKAEECAhUKADkCQRSREbQAAwGTCyQAjBE/ErwAAwFbALwA0RHZDLwAkwNXAAwA0RHZDLwA1APnDCECOxWAEoEAUhWFEgkBYBU5AHEBbBWTEgkBAwHgCoEAexWyEokA"+
        "mxW6EokAuRW/EqwAQBJLAIEAxxXEEoEA2BXOEmkC+hXWEmkCERbcEiECIBbiEpECKRboEqwATRLNDDQAWRNjAWEAOBYlESkCQhZZE5wAtxFiE8QAxRHNDJECThZ0E8QA"+
        "2hFLAKECdRamE6kCjRasE7ECmRZXAKkCpBayE6kAwRa4E7kCzhZfC7EC3xa/E6kA5hY5AHEBAxfNE7kCChc5ALECGRfWE8kCThfcE9ECThfiE8kCYxdLALkCdRdLALEA"+
        "lxfzE+kCXxIkALkAXxIkALkAyBf5E8EA0RcFFMEA/RcLFPkCXxJXAMEAFhgLFMEALRhXACkCQhgRFMEAURhLAMEAdBgaFMEAhxgaFMEAnRgaFMEAtRgaFMkA2xgnFMkA"+
        "7RgkAMkABBktFAkDExkzFAkDQRSREdEAKhlCFNEAPxlIFNEAaBlPFCEDkxlVFNEAohlPFNEAvhlPFNEA2xlPFCED9RlbFCEDBxokACEDFBpLACEDOxpgFCEDUBpbFCED"+
        "aBokACEDdhokACEDhRpbFCEDmRoFFCEDtRpbFCED4BpmFCED7xpbFEEDERtsFBkDJhuREXQAAwHnDNkANhuDFNkARxsFFNkAVxsFFNkAaBsFFNkAfBsFFNkAkhsFFFEA"+
        "vxuJFFED2huPFKEC9Rs5AHEBChyXFMkCJhydFFkDNhyjFGkDXhypFHEDXhwzFHkDkByvFMkCshy1FMkCwhy7FMkC2BxXAIED7RxLAIEDAh1LAKEAEx0kAJEDMh0FFIED"+
        "QB0FFIEDXB3AFJkDbR3GFIEDmR3MFIkDvB3SFIkDzR0FFIkD6B1bFKEA/B3YFIEDHh7dFLkDQR7jFLkDVR5bFKEAfB7pFNEDpx7vFNkDxB71FOED2x78FOED6B5LAIED"+
        "+R4FFHkDCB8CFdEAGR8HFfkBLh8HFekAVB87FcwAkwNXAMwA1APnDMwA0RHZDFkBrh8FDMwAGwNbAAkE2h/aFQkE6x/jFQkEESA5AKwAXxLNDCECISD9FSEEKiADFiEC"+
        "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"+
        "nQJjAAAAzgNjAAAAPQUgAgIABQADAAIABgAFAAIADQAHAAIADgAJAAIADwALAAIAEAANAAIAKgAPAAIAMwARAJompSavJj4MXQxlDKwMwQzSDN8MZQ3BDeYN+A0NDncO"+
        "fg6lD+MPnBAXER4RZhGzETMSShJsE1AVKhbVGN0Y+xgCGQkZEBkcGS4ZWhl2GR4aKBrtGkQBJQHyCAEAAAEnAQoJAQBEASkBFAkBAAQBKwEkCQEABAEtAU0JAQAEAS8B"+
        "XAkBAAQBMQFcCQEAAAEzAXIJAQAAATUBfwkBAAABNwGOCQEAAAE5AZsJAQAAATsBrQkBAAABPQG9CQEAAAE/AdAJAQAAAUEB3QkBAAQBQwHmCQEAAAFFAfAJAQAAAUcB"+
        "9gkBAAABSQEACgIABAFLAQ4KAgAAAU0BGgoCAAABTwErCgIAAAFRATUKAgAAAVMBQgoCAAABVQFPCgIAAAFXAVwKAgAAAVkBZgoCAAABWwF2CgIAAAFdAYIKAgAEAV8B"+
        "iwoDAAABiQF+JwEABAGxAdwMAQAEgAAAAAAAAAAAAAAAAAAAAACfEAAABAAAAAAAAAAAAAAAAQDMAAAAAAAuCgAAAAAAAAAAAAAAAEIFAAAAAC4KpAYAAAAAAAAAAAAA"+
        "EAYAAAAABAAAAAAAAAAAAAAAAQBYBgAAAAAuCgAAAAAAAAAAAAAAAG4GAAAAAAkACAATABIAFAASABUAEgAWABIAFwASABkABQAaAAoAGwAKABwACgAdAAoAHgAKAB8A"+
        "EAAgABEAIQASACIAEgAjABgAJAAYADUAjwwAAAA8TW9kdWxlPgBRTVNwaXJhbDExMi5kbGwAU1BWAFNQQ29uZmlnAFNQRWRnZQBTUFRyZWUAU1BTaGFwZQBTUEN1dABT"+
        "UEdyaWQAUGFpcgBTUFBsYW4AU1BHcm91cE5vZGUAU1BGcmFtZQBTUE9wdGlvbnMAU1BOYXRpdmUAU1BNb3Rpb24AU1BKb2IAU1BTdGF0ZQBTUEZvcm0ARGlhbG9nUHJv"+
        "YwBQVABSZWN0AEl0ZW0ATW9uaXRvcgBOWF9TcGlyYWxfUG9ja2V0AG1zY29ybGliAFN5c3RlbQBWYWx1ZVR5cGUAT2JqZWN0AE11bHRpY2FzdERlbGVnYXRlAFgAWQAu"+
        "Y3RvcgBvcF9BZGRpdGlvbgBvcF9TdWJ0cmFjdGlvbgBvcF9NdWx0aXBseQBnZXRfTGVuMgBnZXRfTGVuAFVuaXQATGVmdABEb3QAQ3Jvc3MAUmF5AFRvU3RyaW5nAExl"+
        "bjIATGVuAEQAU3RlcABEZXB0aABEegBTaWRlAEJvdHRvbQBTYWZlAEZlZWQAUGx1bmdlAFJwbQBCbGVuZABFbnRyeVIAQW5nbGUAUnVuAEF6AE1vZGUARW50cnkATmF0"+
        "aXZlAElud2FyZABQcm9ncmVzc2l2ZQBBcmNDZW50ZXJTdGFydABMaW5lYXJIZWxpeABIb2xlAEZyZWVSYWRpdXMAQXJjRGVncmVlcwBTdGFydEdhcABnZXRfT3BlbgBn"+
        "ZXRfQ2VudGVySGVsaXgAQWlyAEFwcHJvYWNoAFJldHJhY3QAQ2xpbWIARml4ZWQARmluaXNoAE51bGxhYmxlYDEAUGljawBnZXRfTGltaXQAZ2V0X0xldmVscwBDaGVj"+
        "awBPcGVuAENlbnRlckhlbGl4AExpbWl0AExldmVscwBBAEIAVgBJbnYARDIASGl0AEUAbG93AGhpZ2gAbAByAFgwAFgxAFkwAFkxAEluY2x1ZGUAU3lzdGVtLkNvbGxl"+
        "Y3Rpb25zLkdlbmVyaWMATGlzdGAxAEJvdW5kAEJlc3QARGlzdABJbnNpZGUAQ2xlYXJhbmNlAENsZWFyAExvb3BzAEVkZ2VzAE8AVQBSAEtpbmQAQm94AFJlY3REaXN0"+
        "AEFyZWEAUABDAERpcgBBY3Rpb25gMQBXYWxrAHQAbngAbnkAeDAAeTAAaABNYXgAUGVhawBmAHByZXYAcXVldWUAQXQAUmFtcFN0YXJ0AGdldF9Db3VudABOb2RlAFJv"+
        "dXRlAERpY3Rpb25hcnlgMgBMaW5rAE9uRWRnZQBQYXRocwBNaXNzZWQAQ291bnQAQWRkAFRhdQBTAFNwaXJhbHMAQ29ubmVjdG9ycwBSZXBhaXJzAExpbWl0ZWQAUQBT"+
        "dGFydABHcmlkAE1hcmdpbgBQbGFuTGVuZ3RoAEVmZmVjdGl2ZVN0ZXAAUmluZ3MAZ3VhcmQAc2Vuc2UAZ2V0X0hlcmUATG9vcEVuZAB3YWxsU3RhcnQAVGFuZ2VudABI"+
        "ZWxpeENlbnRlcgBSZXZlcnNlU3BpcmFsAEZpdHNBdABQcm9qZWN0AE91dHNpZGVTdGFydABMZWFkRnJvbQBMZWFkAEhvbGVMZWFkAFNldEVudHJ5AExpbmUAQXJjAFRv"+
        "AEFyY09LAFRyYWNlAENoZWNrUGF0aABUdXJucwBUcmF2ZWwAQ2lyY2xlAExvY2FsAFJlY3RhbmdsZQBTaW1wbGlmeQBSb3VuZABDbG9zZXN0AFJvdGF0ZQBTYW1wbGUA"+
        "TW9ycGgAQmxlbmRMaW5rcwBHZW5lcmFsAEhlcmUATlhPcGVuAE5YT3Blbi5DQU0ATkNHcm91cABHcm91cABPcmllbnRHZW9tZXRyeQBNY3MAQ29udGFpbnNTb3VyY2UA"+
        "Q0FNU2V0dXAAVmlldwBPcGVyYXRpb24AR3VpZGUAUG9pbnQzZABWZWN0b3IzZABaAEZsb29yAEJvZHlUb3AARGVsdGEAWFkASGVpZ2h0AEFicwBQYXJ0AFJlc29sdmVN"+
        "Y3MAUmVhZABDb3B5AEJvdW5kYXJ5WgBEZWZpbmVkUGxhbmVzAEZpbml0ZQBOWE9wZW4uVUYAVUZDYW1ibmQAQm91bmRhcnlEYXRhAEJvdW5kYXJ5UGxhbmUAVXNlRmxv"+
        "b3IAVG9wb2xvZ3kAT3BlbmluZwBTeXN0ZW0uQ29yZQBIYXNoU2V0YDEATlhPcGVuLlV0aWxpdGllcwBUYWcAUmVhZFJvd3MAQm91bmRhcmllcwBOYW1lAERlZmluaXRp"+
        "b24AUGxhbmFyTWlsbGluZ0J1aWxkZXIAQXR0YWNoAFVkZQBWYWxpZABJbmhlcml0YWJsZVRvb2xEZXBCdWlsZGVyAExlbmd0aABJbmhlcml0YWJsZUZlZWRCdWlsZGVy"+
        "AEZlZWRzQnVpbGRlcgBTcGVlZHMATmNtQ2xlYXJhbmNlQnVpbGRlcgBOY21QbGFuYXJCdWlsZGVyAEN1dExldmVsUGxhbmFyAENhbVBhdGhNb3Rpb25UeXBlAEhlbGl4"+
        "AFJldm9sdXRpb25zAEFyY1RvbGVyYW5jZQBQcm9ncmFtAE1ldGhvZABHZW9tAFRvb2wARnJhbWUAUGxhbgBNb3ZlcwBUb29sVmFsAElzTWlsbABDaGVja1Rvb2wAUHVz"+
        "aABXYWxsUmFtcABSb3RhdGVBYm91dABUdXJuc0ZvckVudHJ5AEZpeGVkSGVsaXgAQnVpbGQAT3ZlcnJpZGVaAFBlcmNlbnQATGVnYWN5AFBsYW5hclZlcnNpb24AUGl0"+
        "Y2hTd2l0Y2gASGFzT3B0aW9ucwBPdXJzAExvYWQAUG9zAEVtaXQAUGF0aABTcGluZGxlAENhbVBhdGhUb29scGF0aEV2ZW50VHlwZQBNZXRhZGF0YQBTdHJpcABEaXNj"+
        "YXJkAFdyaXRlAFZlcmlmeQBzdGFnZQByb2xsYmFjawBTdW1tYXJ5AFNhdmVQYXJhbWV0ZXJzAEFwcGx5AEtleQBQcmVzZW50AE51bWJlcgBJbmRleABTYXZlAEcARGlh"+
        "bG9nU3R5bGUAWmVybwBEaWFsb2dCb3hJbmRpcmVjdFBhcmFtVwBFbmREaWFsb2cAQ3JlYXRlV2luZG93RXhXAFNldFdpbmRvd1RleHRXAFN5c3RlbS5UZXh0AFN0cmlu"+
        "Z0J1aWxkZXIAR2V0V2luZG93VGV4dFcAU2VuZE1lc3NhZ2VXAFNlbmRUZXh0AEVuYWJsZVdpbmRvdwBJbnZhbGlkYXRlUmVjdABVcGRhdGVXaW5kb3cATW9uaXRvckZy"+
        "b21XaW5kb3cAR2V0TW9uaXRvckluZm9XAEFkanVzdFdpbmRvd1JlY3RFeABTZXRXaW5kb3dQb3MARmlsbFJlY3QARHJhd1RleHRXAEdldERDAFJlbGVhc2VEQwBHZXRE"+
        "ZXZpY2VDYXBzAENyZWF0ZUZvbnRXAENyZWF0ZVNvbGlkQnJ1c2gAQ3JlYXRlUGVuAERlbGV0ZU9iamVjdABTZWxlY3RPYmplY3QAU2V0VGV4dENvbG9yAFNldEJrTW9k"+
        "ZQBTZXRQb2x5RmlsbE1vZGUAUG9seVBvbHlnb24AUG9seWxpbmUAR2V0TW9kdWxlSGFuZGxlVwBSZ2IAaW5rAG11dGVkAGJsdWUAb3JhbmdlAHBhcnQAZWRpdGluZwBp"+
        "bnNpZGUAbGVnYWN5AFN1Ym1pdHRlZABlbnRyeQBmcmFtZQBzaGFwZQBhcHByb3ZlZABjdAB2YWx1ZXMAaW5kaWNlcwBncm91cHMAcmVzb3VyY2VzAG93bmVyAGZvcm0A"+
        "bW9kdWxlAGZvbnQAYm9sZAB3aGl0ZQBmaWVsZABzY2FsZQByZWFkeQBmaW5pc2gAYmFkAGlzc3VlAEV4Y2VwdGlvbgBmYWlsdXJlAHJlcG9ydABjYXB0aW9uAGRpYWdu"+
        "b3N0aWMAUmVwb3J0AEVycm9yAEZvcm1hdABBZGRQYXJlbnQAS2VlcABQeABTZW5kAFNldABDaGlsZABMYWJlbABIZWFkAEJ1dHRvbgBGaWVsZABDb21ibwBJbml0AERp"+
        "c3BsYXlDaGlsZABTaG93UmVwb3J0QnV0dG9uAFN0YXR1cwBTdGFsZQBSZWZyZXNoU2hhcGUATnVtAENhbGN1bGF0ZQBTdHJva2UARHJhdwBDb21tYW5kAFByb2MAU2hv"+
        "dwBJbnZva2UASUFzeW5jUmVzdWx0AEFzeW5jQ2FsbGJhY2sAQmVnaW5JbnZva2UARW5kSW52b2tlAHgAeQBiAHR5cGUAaWQAaW5kZXgAYWN0aW9uAHN0YXRlAGNoaWxk"+
        "AGRjAGFyZWEAZGF0YQBjYgBib3VuZHMAd29yawBmbGFncwBTQ1JJUFRfVkVSU0lPTgBUaXRsZQBNZXNzYWdlQm94VwBNZXNzYWdlAERldGFpbHMAQWN0aW9uAFNlbGVj"+
        "dEluTlgAV29yawBwb3N0dHAAdWRvcAB1ZG9wY29weQB1ZG9wZGVsZXRlAE1haW4AR2V0VW5sb2FkT3B0aW9uAGEAawB2AHAAZQByMgBpAGoAcwBkAGQyAGxvb3BzAHEA"+
        "YwBkaXIAZnJvbQB0b2wAZW1pdAB0cmVlAHN0ZXAAZGlhbWV0ZXIAc2hpZnQAc2VlZABsaW1pdABsaW5rAHoAY2xpbWIAc3dlcHQAcmVhY2gAbgBuZXh0AGNlbnRlcgBT"+
        "eXN0ZW0uUnVudGltZS5JbnRlcm9wU2VydmljZXMAT3V0QXR0cmlidXRlAGN1dABvAHdpZHRoAGNhcAB0dXJucwByYXcAY29udG91cgBkaXN0AHNldHVwAHZpZXcAc291"+
        "cmNlAGcAb3AAcm93cwBib2RpZXMAb2xkAGJsYW5rAHUAbGFiZWwAcnBtAG5hbWUAbGV2ZWxzAGpvYgB4eQBmZWVkAGtpbmQAaGVsaXgAZHJvcABzbG9wZQBsZW5ndGgA"+
        "cG9pbnQAYW5nbGUAZW5kAHBhdGgAZGlzY2FyZABjcmVhdGVkAGV4aXN0aW5nAGZyb21EaWFsb2cAbWF4AGRsZwBwcm9jAGFyZwB3aW4AcmVzdWx0AGV4AGNscwB0ZXh0"+
        "AHN0eWxlAHcAcGFyAG1vZABwYXJhbQB2YWx1ZQBtc2cAd3AAbHAAb24AcmVjdABlcmFzZQBmbGFnAG1vbgBtZW51AGlucwBodABicnVzaABlc2MAb3JpZW50AHdlaWdo"+
        "dABpdGFsaWMAdW5kZXIAc3RyaWtlAGNoYXJzZXQAb3V0cHV0AGNsaXAAcXVhbGl0eQBwaXRjaABmYWNlAHJnYgBjb2xvcgBtb2RlAHB0cwBzaXplcwBjb3VudABmaWxl"+
        "AHRpdGxlAGNvbnRlbnQAcGFyZW50AHdoZXJlAHVzZXJQYXJhbXMAaGVhZABpbml0aWFsAG9wdHMAUGFyYW1BcnJheUF0dHJpYnV0ZQBjb21tYW5kAHZpc2libGUAZXJy"+
        "b3IAaXRlbQBjb2RlAG9iamVjdABtZXRob2QAY2FsbGJhY2sAbWVzc2FnZQBwaWNrAHByb21wdABhcmdzAFN5c3RlbS5SdW50aW1lLkNvbXBpbGVyU2VydmljZXMAQ29t"+
        "cGlsYXRpb25SZWxheGF0aW9uc0F0dHJpYnV0ZQBSdW50aW1lQ29tcGF0aWJpbGl0eUF0dHJpYnV0ZQBRTVNwaXJhbDExMgBTdHJ1Y3RMYXlvdXRBdHRyaWJ1dGUATGF5"+
        "b3V0S2luZABNYXRoAFNxcnQASW52YWxpZE9wZXJhdGlvbkV4Y2VwdGlvbgBDb3MAU2luAERvdWJsZQBTdHJpbmcAQ29uY2F0AENlaWxpbmcASXNJbmZpbml0eQBJc05h"+
        "TgBNaW4AVG9BcnJheQA8PmNfX0Rpc3BsYXlDbGFzczEAPC5jdG9yPmJfXzAAQ29tcGFyZVRvAENvbXBhcmlzb25gMQBDb21wYXJlcmAxAENyZWF0ZQBBcnJheQBJQ29t"+
        "cGFyZXJgMQBTb3J0AENvbXBpbGVyR2VuZXJhdGVkQXR0cmlidXRlAEVudW1lcmF0b3IAR2V0RW51bWVyYXRvcgBnZXRfQ3VycmVudABnZXRfSXRlbQBNb3ZlTmV4dABJ"+
        "RGlzcG9zYWJsZQBEaXNwb3NlAEF0YW4yAEludDMyAFRyeUdldFZhbHVlAHNldF9JdGVtAEtleUNvbGxlY3Rpb24AZ2V0X0tleXMAQ29udGFpbnMAUmV2ZXJzZQBnZXRf"+
        "SGFzVmFsdWUAR2V0VmFsdWVPckRlZmF1bHQAZ2V0X1ZhbHVlAElFbnVtZXJhYmxlYDEASW5zZXJ0UmFuZ2UAaG9tZQA8SG9sZUxlYWQ+Yl9fMABJbnNlcnQAPD5jX19E"+
        "aXNwbGF5Q2xhc3M0AG9rADw+NF9fdGhpcwA8QXJjT0s+Yl9fMwA8PmNfX0Rpc3BsYXlDbGFzczgAbGlzdAA8VHJhY2U+Yl9fNgA8PmNfX0Rpc3BsYXlDbGFzc2IAPD5j"+
        "X19EaXNwbGF5Q2xhc3NkAENTJDw+OF9fbG9jYWxzYwBsaW0APENoZWNrUGF0aD5iX19hAExvZwBCb29sZWFuAFJlbW92ZVJhbmdlAFRhbgBCeXRlAFJlbW92ZUF0AEdl"+
        "dFJvb3QAVGFnZ2VkT2JqZWN0AGdldF9UYWcAQ0FNT2JqZWN0AEdldE1lbWJlcnMAZ2V0X0NBTVNldHVwAE5DR3JvdXBDb2xsZWN0aW9uAGdldF9DQU1Hcm91cENvbGxl"+
        "Y3Rpb24ATWlsbE9yaWVudEdlb21CdWlsZGVyAENyZWF0ZU1pbGxPcmllbnRHZW9tQnVpbGRlcgBPcmllbnRHZW9tQnVpbGRlcgBDYXJ0ZXNpYW5Db29yZGluYXRlU3lz"+
        "dGVtAGdldF9NY3MAQ29vcmRpbmF0ZVN5c3RlbQBnZXRfT3JpZ2luAEdldERpcmVjdGlvbnMAQnVpbGRlcgBEZXN0cm95AE1lbWJlcndpc2VDbG9uZQBwbGFuZV90eXBl"+
        "AG9yaWdpbgBtYXRyaXgAVUZTZXNzaW9uAEdldFVGU2Vzc2lvbgBVRlBhcmFtAGdldF9QYXJhbQBBc2tUYWdWYWx1ZQBOWE9iamVjdE1hbmFnZXIAR2V0AFhmb3JtAE1h"+
        "dHJpeDN4MwBnZXRfT3JpZW50YXRpb24AWngAWnkAWnoAPFRvcG9sb2d5PmJfXzAAQ1MkPD45X19DYWNoZWRBbm9ueW1vdXNNZXRob2REZWxlZ2F0ZTEAZ2V0X0NhbWJu"+
        "ZABDYW1HZW9tVHlwZQBBc2tCb3VuZGFyaWVzAGdldF9NZXNzYWdlAFJlcGxhY2UASW50UHRyAEFza0JvdW5kYXJ5RGF0YQBDYW1NYXRlcmlhbFNpZGUAbWF0ZXJpYWxf"+
        "c2lkZQBDYW1Cb3VuZGFyeVR5cGUAYm91bmRhcnlfdHlwZQBBc2tCb3VuZGFyeUl0ZW1zAEFza0l0ZW1FbnRpdHkARWRnZQBDdXJ2ZQBFZGdlVHlwZQBnZXRfU29saWRF"+
        "ZGdlVHlwZQBCb2R5AEdldEJvZHkAVUZNb2RsAGdldF9Nb2RsAEFza0N1cnZlUG9pbnRzAEdldFBhcmVudABBc2tJbnRWYWx1ZQBBc2tCb3VuZGluZ0JveABPcGVyYXRp"+
        "b25CdWlsZGVyAFVkZVNldABnZXRfU3RhcnRVZGVTZXQAVWRlTGlzdABnZXRfVWRlTGlzdABnZXRfTGVuZ3RoAENyZWF0ZVVkZUJ5TmFtZQBVZGVQYXJhbWV0ZXIAR2V0"+
        "UGFyYW1ldGVyAHNldF9Cb29sZWFuVmFsdWUAQXBwZW5kAGdldF9VZGVOYW1lAFN0cmluZ0NvbXBhcmlzb24ARXF1YWxzAGdldF9PcHRpb25UZXh0AEdldENvbnRlbnRz"+
        "AFBsYW5hck9wZXJhdGlvbkJ1aWxkZXIAQ3V0UGF0dGVybkJ1aWxkZXIAZ2V0X0N1dFBhdHRlcm4AVHlwZXMAZ2V0X0lzbGFuZENsZWFudXAAZ2V0X0Jvb2xlYW5WYWx1"+
        "ZQBQYXJhbVZhbHVlSW50ZW50AGdldF9JbnRlbnQASW5oZXJpdGFibGVEb3VibGVCdWlsZGVyAEZlZWRSYXRlVW5pdABnZXRfVW5pdABnZXRfU3BpbmRsZVJwbUJ1aWxk"+
        "ZXIASW5oZXJpdGFibGVJbnRCdWlsZGVyAGdldF9Ub29sRGlyZWN0aW9uQnVpbGRlcgBnZXRfU3BpbmRsZU1vZGVCdWlsZGVyAGdldF9TcGluZGxlUnBtVG9nZ2xlAEFz"+
        "a0RvdWJsZVZhbHVlAGdldF9PcHRpbWl6ZUZlZWRSYXRlV2hlbkdlbmVyYXRpbmcAZ2V0X0ZlZWRDdXRCdWlsZGVyAGdldF9GZWVkRW5nYWdlQnVpbGRlcgBnZXRfRmVl"+
        "ZEFwcHJvYWNoQnVpbGRlcgBnZXRfRmVlZFJldHJhY3RCdWlsZGVyAENsZWFyYW5jZVR5cGVzAGdldF9DbGVhcmFuY2VUeXBlAGdldF9TYWZlRGlzdGFuY2UAUGxhbmUA"+
        "Z2V0X1BsYW5lWGZvcm0AZ2V0X05vcm1hbABDdXRjb21UeXBlcwBnZXRfQ3V0Y29tVHlwZQBQb2ludABHZXRQcmVkcmlsbFBvaW50cwBOY21QbGFuYXJFbmdSZXRCdWls"+
        "ZGVyAGdldF9FbmdhZ2VJbml0aWFsQ2xvc2VkQnVpbGRlcgBFbmdSZXRUeXBlcwBnZXRfRW5nUmV0VHlwZQBnZXRfRW5nYWdlQ2xvc2VkQXJlYUJ1aWxkZXIAZ2V0X0Vu"+
        "Z2FnZUluaXRpYWxPcGVuQnVpbGRlcgBnZXRfRW5nYWdlT3BlbkFyZWFCdWlsZGVyAGdldF9SYWRpdXNCdWlsZGVyAGdldF9BcmNBbmdsZQBnZXRfU3RhcnRBdEFyY0Nl"+
        "bnRlcgBNaW5DbGVhcmFuY2VUeXBlcwBnZXRfTWluaW11bUNsZWFyYW5jZQBnZXRfTWluQ2xlYXJhbmNlQnVpbGRlcgBnZXRfUmFtcEFuZ2xlAGdldF9Td2luZ0FuZ2xl"+
        "AGdldF9EaWFtZXRlckJ1aWxkZXIAZ2V0X0hlbGljYWxSYW1wQW5nbGVCdWlsZGVyAGdldF9NaW5SYW1wTGVuZ3RoQnVpbGRlcgBNZWFzdXJlSGVpZ2h0RnJvbQBnZXRf"+
        "SGVpZ2h0RnJvbQBnZXRfSGVpZ2h0QnVpbGRlcgBOY21TdWJvcEJ1aWxkZXIAR2V0UmVnaW9uU3RhcnRQb2ludHMAZ2V0X0Nvb3JkaW5hdGVzAGdldF9DdXRMZXZlbFR5"+
        "cGUAZ2V0X0NvbW1vbkRlcHRoAGdldF9NaW5pbXVtRGVwdGgAZ2V0X0Rpc3RhbmNlRnJvbVRvcABnZXRfRGlzdGFuY2VGcm9tRmxvb3IAZ2V0X0luY3JlbWVudGFsU2lk"+
        "ZVN0b2NrAE9wZXJhdGlvbkNvbGxlY3Rpb24AZ2V0X0NBTU9wZXJhdGlvbkNvbGxlY3Rpb24AQ3JlYXRlUGxhbmFyTWlsbGluZ0J1aWxkZXIAZ2V0X1Bvc3RUb29sUGF0"+
        "aEV4aXQAb3BfSW5lcXVhbGl0eQBUb29sQXhpc0ZpeGVkAGdldF9Ub29sQXhpc0ZpeABnZXRfVG9vbEF4aXNUeXBlAFRvb2xBeGlzQmFzZQBEaXJlY3Rpb24AZ2V0X1Zl"+
        "Y3RvcgBNaWxsT3BlcmF0aW9uQnVpbGRlcgBNaWxsQ3V0UGFyYW1ldGVycwBnZXRfQ3V0UGFyYW1ldGVycwBTdGVwb3ZlckJ1aWxkZXIAZ2V0X0JuZFN0ZXBvdmVyAGdl"+
        "dF9Ob25DdXR0aW5nQnVpbGRlcgBnZXRfQWRkaXRpb25hbFBhc3NlcwBnZXRfVXNlUHJldmlvdXMyZElwdwBnZXRfQ3V0V2FsbHNPbmx5AGdldF9aZGVwdGhPZmZzZXQA"+
        "Q3V0UGFyYW1ldGVycwBnZXRfUGFydFN0b2NrAGdldF9GbG9vclN0b2NrAEN1dERpcmVjdGlvbgBnZXRfQ3V0RGlyZWN0aW9uAGdldF9UeXBlAEN1dFBhcmFtZXRlcnNQ"+
        "YXR0ZXJuRGlyZWN0aW9uVHlwZXMAZ2V0X1BhdHRlcm5EaXJlY3Rpb24AU3RlcG92ZXJUeXBlcwBnZXRfU3RlcG92ZXJUeXBlAGdldF9QZXJjZW50VG9vbEZsYXRCdWls"+
        "ZGVyAGdldF9EaXN0YW5jZUJ1aWxkZXIAZ2V0X0N1dExldmVsAENvcm5lckNvbnRyb2xCdWlsZGVyAGdldF9Db3JuZXJDb250cm9sAFNtb290aGluZ09wdGlvbnMAZ2V0"+
        "X1Ntb290aGluZ09wdGlvbgBnZXRfRmlsbGV0aW5nUmFkaXVzAEJvdW5kYXJ5UGxhbmFyTWlsbABnZXRfQmxhbmtCb3VuZGFyeQBCb3VuZGFyeQBCb3VuZGFyeVNldExp"+
        "c3QAZ2V0X0JvdW5kYXJ5TGlzdABCb3VuZGFyeVNldABGaW5kSXRlbQBUb29sU2lkZVR5cGVzAGdldF9Ub29sU2lkZQBnZXRfQ3VzdG9tT2Zmc2V0AGdldF9CbGFua1N0"+
        "b2NrAGdldF9GZWVkc0J1aWxkZXIAZ2V0X0NsZWFyYW5jZUJ1aWxkZXIAZ2V0X1RyYW5zZmVyQ2xlYXJhbmNlQnVpbGRlcgBTdWJ0eXBlcwBHZXRUeXBlQW5kU3VidHlw"+
        "ZQA8PmNfX0Rpc3BsYXlDbGFzczIAcmluZwBkaXN0YW5jZXMAcGVyaW1ldGVyAGJlc3QAc3RhdGlvbgA8V2FsbFJhbXA+Yl9fMABBY29zAE1pbGxVc2VyRGVmaW5lZABO"+
        "WE9iamVjdABBdHRyaWJ1dGVUeXBlAEhhc1VzZXJBdHRyaWJ1dGUAR2V0SW50ZWdlclVzZXJBdHRyaWJ1dGUAUGxhbmFyTWlsbGluZwBnZXRfTmFtZQBVRlVkb3AAZ2V0"+
        "X1Vkb3AAQXNrT3BlcgBVRk9wZXIAZ2V0X09wZXIAQXNrUGF0aABvcF9FcXVhbGl0eQBVRlBhdGgAZ2V0X1BhdGgASW5pdFRvb2xQYXRoAFNwaW5kbGVPbgBzcGVlZABt"+
        "YXhycG0AcmFuZ2UAU3BpbmRsZU1vZGUAZGlyZWN0aW9uAHNwZWVkX2ZsYWcAbWF4cnBtX2ZsYWcAcmFuZ2VfZmxhZwBDcmVhdGVTcGluZGxlT24ATGluZWFyTW90aW9u"+
        "AHBvc2l0aW9uAHRvb2xfYXhpcwBmZWVkX3ZhbHVlAEZlZWRVbml0AGZlZWRfdW5pdABNb3Rpb25UeXBlAENyZWF0ZUxpbmVhck1vdGlvbgBIZWxpY2FsTW90aW9uAHN0"+
        "YXJ0AHN0YXJ0X3Rvb2xfYXhpcwBlbmRfdG9vbF9heGlzAGFyY19heGlzAGFyY19jZW50ZXIAYXJjX3JhZGl1cwB0b2xlcmFuY2UAdGltZXMAU2hhcGUAQ3JlYXRlSGVs"+
        "aWNhbE1vdGlvbgBDaXJjdWxhck1vdGlvbgBDcmVhdGVDaXJjdWxhck1vdGlvbgBFbmRUb29sUGF0aABBcHBlbmRVZGUAUGF0aEV2ZW50AEdldExhc3RFdmVudABHZXRV"+
        "ZGUAc2V0X09wdGlvblRleHQAc2V0X1BhcmFtZXRlckFjdGl2ZQBzZXRfRG91YmxlVmFsdWUAU2V0VWRlAGdldF9OdW1iZXJPZlRvb2xwYXRoRXZlbnRzAENhbVBhdGhN"+
        "b3Rpb25TaGFwZVR5cGUASXNUb29scGF0aEV2ZW50QU1vdGlvbgBEZWxldGVPbmVFdmVudABHZXRUb29scGF0aEV2ZW50VHlwZQBHZXRQYXRoAFNhdmVQYXRoAFBhdGhM"+
        "aW5lYXJNb3Rpb24ATmV3UGF0aExpbmVhck1vdGlvbgBQYXRoQ2lyY3VsYXJNb3Rpb24ATmV3UGF0aENpcmN1bGFyTW90aW9uAFBhdGhIZWxpeE1vdGlvbgBOZXdQYXRo"+
        "SGVsaXhNb3Rpb24Ac2V0X0VuZFBvaW50AHNldF9Ub29sQXhpcwBzZXRfTW90aW9uVHlwZQBzZXRfSXNDdXN0b21GZWVkcmF0ZQBDYW1QYXRoRmVlZFVuaXRUeXBlAFNl"+
        "dEZlZWRyYXRlAEFwcGVuZExpbmVhck1vdGlvbgBzZXRfQXJjQ2VudGVyAHNldF9BcmNSYWRpdXMAc2V0X0FyY0F4aXMAQ2FtUGF0aERpcgBzZXRfRGlyZWN0aW9uAHNl"+
        "dF9OdW1iZXJPZlJldm9sdXRpb25zAEFwcGVuZEhlbGl4TW90aW9uAEFwcGVuZENpcmN1bGFyTW90aW9uAEFzazJkVmFsdWUAR2V0Rmlyc3RFdmVudABHZXROZXh0AFRy"+
        "YW5zaWVudE9iamVjdABJc1Rvb2xwYXRoRXZlbnRVZGUAZ2V0X0RvdWJsZVZhbHVlAEdldExpbmVhck1vdGlvbgBHZXRDaXJjdWxhck1vdGlvbgBHZXRIZWxpeE1vdGlv"+
        "bgBnZXRfRW5kUG9pbnQAR2V0RmVlZHJhdGUAZ2V0X051bWJlck9mUmV2b2x1dGlvbnMAZ2V0X0FyY0NlbnRlcgBnZXRfQXJjQXhpcwBnZXRfRGlyZWN0aW9uAGdldF9B"+
        "cmNSYWRpdXMAQXBwZW5kTGluZQBTZXRJbnRWYWx1ZQBTZXREb3VibGVWYWx1ZQBTZXQyZFZhbHVlAFNlc3Npb24AR2V0U2Vzc2lvbgBQYXJ0Q29sbGVjdGlvbgBnZXRf"+
        "UGFydHMAZ2V0X1dvcmsAVW5kb01hcmtJZABNYXJrVmlzaWJpbGl0eQBTZXRVbmRvTWFyawBJc1Rvb2xQYXRoTG9ja2VkAFVzZXJEZWZpbmVkT3ByAFNldFN0YXR1c1Rv"+
        "UmVnZW5lcmF0ZQBBc2tQYXRoRXhpc3RzAERlbGV0ZVRvb2xQYXRoAERlbGV0ZVVuZG9NYXJrAEdlbmVyYXRlVG9vbFBhdGgAR2V0U3RhdHVzAFVuZG9Ub01hcmsAQWdn"+
        "cmVnYXRlRXhjZXB0aW9uAEdldFJlYWxVc2VyQXR0cmlidXRlADxTYXZlPmJfXzAAPFNhdmU+Yl9fMQBVcGRhdGUAT3B0aW9uAFNldFVzZXJBdHRyaWJ1dGUAQWN0aW9u"+
        "YDIARGxsSW1wb3J0QXR0cmlidXRlAHVzZXIzMi5kbGwAZ2RpMzIuZGxsAGtlcm5lbDMyLmRsbABFbnZpcm9ubWVudABnZXRfTmV3TGluZQBSZW1vdmUAU3lzdGVtLkds"+
        "b2JhbGl6YXRpb24AQ3VsdHVyZUluZm8AZ2V0X0ludmFyaWFudEN1bHR1cmUASUZvcm1hdFByb3ZpZGVyAENvbnRhaW5zS2V5AG9wX0V4cGxpY2l0AGdldF9DYXBhY2l0"+
        "eQBUeXBlAFJ1bnRpbWVUeXBlSGFuZGxlAEdldFR5cGVGcm9tSGFuZGxlAE1hcnNoYWwAU2l6ZU9mAFNob3dXaW5kb3cAVHJpbQBOdW1iZXJTdHlsZXMAVHJ5UGFyc2UA"+
        "PD5jX19EaXNwbGF5Q2xhc3M1AGFyAHNjAEZ1bmNgMgA8RHJhdz5iX18zAENTJDw+OF9fbG9jYWxzNgA8RHJhdz5iX180AFRvSW50NjQAUHRyVG9TdHJ1Y3R1cmUAQWxs"+
        "b2NIR2xvYmFsAFdyaXRlSW50MzIAV3JpdGVJbnQxNgBHZXRMYXN0V2luMzJFcnJvcgBHQwBLZWVwQWxpdmUARnJlZUhHbG9iYWwAVUZVaQBnZXRfVWkAR2V0RGVmYXVs"+
        "dFBhcmVudABDQU1TZXNzaW9uAGdldF9DQU1TZXNzaW9uAFBhdGhEaXNwbGF5AGdldF9QYXRoRGlzcGxheQBTaG93VG9vbFBhdGgALmNjdG9yAGdldF9Jc0JhdGNoAExp"+
        "c3RpbmdXaW5kb3cAZ2V0X0xpc3RpbmdXaW5kb3cAV3JpdGVMaW5lAE5YRXhjZXB0aW9uAGdldF9FcnJvckNvZGUATG9ja1VnQWNjZXNzAFVubG9ja1VnQWNjZXNzADw+"+
        "Y19fRGlzcGxheUNsYXNzMwBDUyQ8PjhfX2xvY2FsczIAUG9pbnRCYXNlTWV0aG9kAGhvdwB0YWcAYW5zd2VyADxQaWNrPmJfXzAAUG9pbnRDb25zdHJ1Y3QAQmFzZVBh"+
        "cnQAVW5pdHMAZ2V0X1BhcnRVbml0cwBJc0NhbVNlc3Npb25Jbml0aWFsaXplZABHZXRDYW1FeGl0T2JqZWN0AFNldFN0YXR1cwBBc2tVZG9wAFB1cnBvc2UAQXNrUHVy"+
        "cG9zZQBFbmNvZGluZwBnZXRfVVRGOABDb252ZXJ0AEZyb21CYXNlNjRTdHJpbmcAR2V0U3RyaW5nAAAAACEdBEMEOwQ1BDIEPgQ5BCAAPgRCBEAENQQ3BD4EOgQuAAEL"+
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
        "OARCBDUEIABSAGEAbQBwACAAbwBuACAAUwBoAGEAcABlAC4AAX1SAGUAZwBpAG8AbgAgAFMAdABhAHIAdAAgAFAAbwBpAG4AdABzACAAOAQgAFMAdABhAHIAdAAgAGEA"+
        "dAAgAEEAcgBjACAAQwBlAG4AdABlAHIAIAA3BDAENAQwBE4EQgQgAEAEMAQ3BD0ESwQ1BCAAQgQ+BEcEOgQ4BC4AAYDfHgQ/BEMEQQQ6BDAEPQQ4BDUEIABEBEAENQQ3"+
        "BEsEIAAyBEsERQQ+BDQEOARCBCAANwQwBCAAPwRABDUENAQ1BDsESwQgAD4EQgQyBDUEQARBBEIEOARPBC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAFIAZQBnAGkAbwBu"+
        "ACAAUwB0AGEAcgB0ACAAUABvAGkAbgB0AHMALAAgAFMAdABhAHIAdAAgAGEAdAAgAEEAcgBjACAAQwBlAG4AdABlAHIAIAA4BCAAQgBsAGEAbgBrACAAUwB0AG8AYwBr"+
        "AC4AAYDJEgQgAD4EQgQyBDUEQARBBEIEOAQ4BCAAPQQ1BCAARQQyBDAEQgQwBDUEQgQgADwENQRBBEIEMAQgADQEOwRPBCAATQBpAG4AaQBtAHUAbQAgAEMAbABlAGEA"+
        "cgBhAG4AYwBlAC4AIAAfBEAEPgQyBDUEQARMBEIENQQgADcEMAQ3BD4EQAQgADIEIABPAHAAZQBuACAAQQByAGUAYQAgADgEIAA0BDgEMAQ8BDUEQgRABCAAPgRCBDIE"+
        "NQRABEEEQgQ4BE8ELgABgNMdBDAERwQwBDsEPgQgADQEQwQzBDgEIAA9BDUEIAA/BD4EPAQ1BEkEMAQ1BEIEQQRPBCAAQwQgAD4EQgQyBDUEQARBBEIEOARPBCAAOAQ7"+
        "BDgEIAA/BDUEQAQ1BEEENQQ6BDAENQRCBCAAMwRABDAEPQQ4BEYEQwQuACAAIwQ8BDUEPQRMBEgEOARCBDUEIABSAGEAZABpAHUAcwAgADgEOwQ4BCAAQQByAGMAIABB"+
        "AG4AZwBsAGUAIAAyBCAATwBwAGUAbgAgAEEAcgBlAGEALgABZx0ENQQgAEMENAQwBDsEPgRBBEwEIABBBD4EPwRABE8ERwRMBCAANARDBDMEQwQgAEEEPgQgAEEEPwQ4"+
        "BEAEMAQ7BEwETgQgAD8EPgQgADoEMARBBDAEQgQ1BDsETAQ9BD4EOQQuAAGArRIEOAQ9BEIEIAA3BDAENAQ1BDIEMAQ1BEIEIABBBEIENQQ9BDoEQwQgADgEOwQ4BCAA"+
        "PgRBBEIEQAQ+BDIEPgQ6BC4AIAAjBDwENQQ9BEwESAQ4BEIENQQgADQEOAQwBDwENQRCBEAEIAA4BDsEOAQgADgENwQ8BDUEPQQ4BEIENQQgAFIAZQBnAGkAbwBuACAA"+
        "UwB0AGEAcgB0ACAAUABvAGkAbgB0AHMALgABgL0dBDUEIABDBDQEMAQ7BD4EQQRMBCAAPwRABD4EMgQ1BEEEQgQ4BCAAOgQwBEEEMARCBDUEOwRMBD0EQwROBCAANARD"+
        "BDMEQwQgADoEIAA9BDAERwQwBDsEQwQgAEEEPwQ4BEAEMAQ7BDgELgAgABgENwQ8BDUEPQQ4BEIENQQgAEIEPgRHBDoEQwQgADIERQQ+BDQEMAQgADgEOwQ4BCAANAQ4"+
        "BDAEPAQ1BEIEQAQgADIEOAQ9BEIEMAQuAAE/HQQ1BDQEPgRBBEIEMARCBD4ERwQ9BEsEOQQgADcEMAQ3BD4EQAQgAFgAWQAgADIEIABCBD4ERwQ6BDUEIAABQS4AIAAf"+
        "BEAEPgQyBDUEQARMBEIENQQgAFIALAAgAD8EQAQ4BD8EQwRBBDoEIAA4BCAAOgQ+BD0EQgRDBEAELgABgJMeBEIEMgQ1BEAEQQRCBDgENQQgAD0ENQQgAD4EQQRCBDAE"+
        "MgQ7BE8ENQRCBCAAPAQ1BEEEQgQwBCAANAQ7BE8EIABBBD8EOARABDAEOwQ4BCAAQQQgAE0EQgQ4BDwEIAA4BD0EQQRCBEAEQwQ8BDUEPQRCBD4EPAQgADgEIAA/BEAE"+
        "OAQ/BEMEQQQ6BD4EPAQuAAFBIQQ7BDgESAQ6BD4EPAQgADwEPQQ+BDMEPgQgAEgEMAQzBD4EMgQgADQEOwRPBCAAQQQ/BDgEQAQwBDsEOAQuAAErIQQ7BDgESAQ6BD4E"+
        "PAQgADwEPQQ+BDMEPgQgADIEOARCBDoEPgQyBC4AAWskBDgEOgRBBDgEQAQ+BDIEMAQ9BD0ESwQ5BCAAUgAgAEEEOwQ4BEgEOgQ+BDwEIAA8BDAEOwQgADQEOwRPBCAA"+
        "NAQwBD0EPQQ+BDMEPgQgAEMEMwQ7BDAEIAA6BDAEQAQ8BDAEPQQwBC4AARMdBDAEIAAyBDgEQgQ6BDUEIAABUyAARAQ4BDoEQQQ4BEAEPgQyBDAEPQQ9BEsEOQQgAFIA"+
        "IAA9BDUEIAA/BD4EPAQ1BEkEMAQ1BEIEQQRPBC4AIAAcBDAEOgRBBDgEPARDBDwEIAABPSAAPAQ8BC4AIAAYBEEEPwQ+BDsETAQ3BEMEOQRCBDUEIAAwBDQEMAQ/BEIE"+
        "OAQyBD0ESwQ5BCAAUgAuAAGAhyMEMwQ+BDsEIAA6BD4EPQRCBEMEQAQwBCAAPQQ1BCAAMgQ8BDUESQQwBDUEQgQgAEQEOAQ6BEEEOARABD4EMgQwBD0EPQRLBDkEIABS"+
        "AC4AIAASBEsEMQQ1BEAEOARCBDUEIAAwBDQEMAQ/BEIEOAQyBD0ESwQ5BCAAQAQ1BDYEOAQ8BC4AAVckBDgEOgRBBDgEQAQ+BDIEMAQ9BD0ESwQ5BCAAUgAgAD0EMARA"+
        "BEMESAQwBDUEQgQgADcEMAQ3BD4EQAQgADQEPgQgAD4EQQRCBEAEPgQyBDoEMAQuAAFXHQQ1BCAAPgRBBEIEMAQ7BD4EQQRMBCAAPAQ1BEEEQgQwBCAANAQ7BE8EIAA/"+
        "BEAEPgRFBD4ENAQwBCAARgQ1BD0EQgRABDAEIABEBEAENQQ3BEsELgABUyEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAA6BD4EPQRCBEMEQAQ+BDIELgAgACMEMgQ1"+
        "BDsEOARHBEwEQgQ1BCAASAQwBDMEIABYAFkALgABgIMhBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAMgQ4BEIEOgQ+BDIELgAgACMEMgQ1BDsEOARHBEwEQgQ1BCAA"+
        "SAQwBDMEIAA4BDsEOAQgADIESwQxBDUEQAQ4BEIENQQgADwENQQ9BEwESARDBE4EIAA+BDEEOwQwBEEEQgRMBC4AAT0dBDUEIAA9BDAEOQQ0BDUEPQQ+BCAANAQ+BEEE"+
        "QgRDBD8EPQRLBEUEIAA6BD4EPQRCBEMEQAQ+BDIELgABSR0ENQQgAD0EMAQ5BDQENQQ9BCAAMgQ9BDUESAQ9BDgEOQQgADoEPgQ9BEIEQwRABCAANAQ7BE8EIABJAG4A"+
        "dwBhAHIAZAAuAAFpHgQxBD0EMARABEMENgQ1BD0EPgQgAEEEOwQ4BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAA+BEEEQgQwBEIEOgQ+BDIELgAgACMEPAQ1BD0ETARIBDgE"+
        "QgQ1BCAASAQwBDMEIABYAFkALgABQRIESwQxBDUEQAQ4BEIENQQgADMEQARDBD8EPwRDBCAAMwQ1BD4EPAQ1BEIEQAQ4BDgEIABBBCAATQBDAFMALgABLyMEQQRCBDAE"+
        "PQQ+BDIEQwQgAEIEQAQ1BDEEQwQ1BEIEQQRPBCAATQBDAFMALgABKx0ENQQ6BD4EQARABDUEOgRCBD0ESwQ1BCAAPgRBBDgEIABNAEMAUwAuAAExUABhAHIAdAAgAEIA"+
        "bwB1AG4AZABhAHIAaQBlAHMALAAgADoEPgQ9BEIEQwRABCAAAQUuACAAADsdBDUEOAQ3BDIENQRBBEIEPQRLBDkEIABCBDgEPwQgAD8EOwQ+BEEEOgQ+BEEEQgQ4BCAA"+
        "TgBYACAAAQMuAACAkx0ENQQ6BD4EQARABDUEOgRCBD0EMARPBCAAPwQ7BD4EQQQ6BD4EQQRCBEwELgAgACMEOgQwBDYEOARCBDUEIAA/BDsEPgRBBDoEPgRBBEIETAQs"+
        "ACAAPwQwBEAEMAQ7BDsENQQ7BEwEPQRDBE4EIABYAFkAIAAyBEsEMQRABDAEPQQ9BD4EOQQgAE0AQwBTAC4AAYDXHwQ7BD4EQQQ6BD4EQQRCBEwEIAA9BDAEOgQ7BD4E"+
        "PQQ1BD0EMAQgAD4EQgQ9BD4EQQQ4BEIENQQ7BEwEPQQ+BCAAWABZACAAMgRLBDEEQAQwBD0EPQQ+BDkEIABNAEMAUwAuACAAHwRABD4EMgQ1BEAETARCBDUEIABTAHAA"+
        "ZQBjAGkAZgB5ACAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAA4BCAATQBDAFMALgAgAB0EPgRABDwEMAQ7BEwEIAAyBCAATQBDAFMAIAAoAAEFRwA3AAAF"+
        "LAAgAAAFKQAuAABHFwQwBDQEMAQ5BEIENQQgAEYAbABvAG8AcgAgADIEIAA+BDoEPQQ1BCAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAFzHwQ7BD4EQQQ6BD4E"+
        "QQRCBEwEIABGAGwAbwBvAHIAIAA0BD4EOwQ2BD0EMAQgADEESwRCBEwEIAA/BDAEQAQwBDsEOwQ1BDsETAQ9BDAEIABYAFkAIAAyBEsEMQRABDAEPQQ9BD4EOQQgAE0A"+
        "QwBTAC4AAS8fBEAEPgQyBDUEQARMBEIENQQgADIESwRBBD4EQgRDBCAARgBsAG8AbwByAC4AAYIlEgQgAFMAcABlAGMAaQBmAHkAIABQAGEAcgB0ACAAQgBvAHUAbgBk"+
        "AGEAcgBpAGUAcwAgADIESwQxBDUEQAQ4BEIENQQgADIENQRABEUEPQQ4BDUEIAA6BEAEPgQ8BDoEOAQgADoEMARABDwEMAQ9BDAEIAA4BCAAPgRBBEIEQAQ+BDIEOgQ+"+
        "BDIEIAA4BDsEOAQgADMEQAQwBD0ETAQgADQEPQQwBCAAQQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBE4EIAAzBEAEMAQ9BDgERgQgAD0EMAQgADIESwRBBD4EQgQ1BCAAMgQ1"+
        "BEAERQQwBC4AIAAUBDsETwQgADIEPQQ1BEgEPQQ1BDkEIAA6BEAEPgQ8BDoEOAQgADwEPgQ2BD0EPgQgAD4EQQRCBDAEMgQ4BEIETAQgAFQAbwBvAGwAIABTAGkAZABl"+
        "ACAAPQAgAEkAbgBzAGkAZABlAC4AIAASBD0EQwRCBEAENQQ9BD0EOAQ1BCAAOgQ+BD0EQgRDBEAESwQgADgEQQQ6BDsETgRHBDAETgRCBEEETwQuACAAHgRBBEIEMAQy"+
        "BEwEQgQ1BCAAQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgAD8EQwRBBEIESwQ8BDgELgAgABQEPQQ+BCAAQwQ6BDAENgQ4BEIENQQgAEcENQRABDUENwQg"+
        "AFMAcABlAGMAaQBmAHkAIABGAGwAbwBvAHIALgABKRIESwRABD4ENgQ0BDUEPQQ9BDAETwQgADMEQAQwBD0EOARGBDAELgABgLMdBEMENgQ1BD0EIAA+BDQEOAQ9BCAA"+
        "PQQwBEAEQwQ2BD0ESwQ5BCAAOgQ+BD0EQgRDBEAELgAgAB4EQQRCBEAEPgQyBDoEOAQgADQEPgQ7BDYEPQRLBCAAOwQ1BDYEMARCBEwEIAAyBD0EQwRCBEAEOAQgADgE"+
        "IAA9BDUEIABBBD4ENAQ1BEAENgQwBEIETAQgADQEQARDBDMEOARFBCAAOgQ+BD0EQgRDBEAEPgQyBC4AAVshBDsEOARIBDoEPgQ8BCAAQQQ7BD4ENgQ9BEsENQQgADME"+
        "QAQwBD0EOARGBEsELgAgACMEPwRABD4EQQRCBDgEQgQ1BCAAMwQ1BD4EPAQ1BEIEQAQ4BE4ELgABQR0EMAQ7BD4ENgQ1BD0EOAQ1BCAAQARRBDEENQRABCAAUABhAHIA"+
        "dAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABRRMEQAQwBD0EOARGBEsEIAA6BDAEQQQwBE4EQgRBBE8EIAA4BDsEOAQgAD8ENQRABDUEQQQ1BDoEMAROBEIEQQRPBC4A"+
        "AYClQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuACAAEgRLBDEENQRABDgEQgQ1BCAAQgQ+BDsETAQ6BD4EIAA+BDQEOAQ9BCAANwQwBDoEQARLBEIESwQ5"+
        "BCAAOgRABEMEMwQ7BEsEOQQgADoEPgQ9BEIEQwRABCAAMwQ+BEIEPgQyBD4EMwQ+BCAAPgRCBDIENQRABEEEQgQ4BE8ELgABSR0EQwQ2BD0EMAQgAD4EOgRABEMENgQ9"+
        "BD4EQQRCBEwEIAAzBD4EQgQ+BDIEPgQzBD4EIAA+BEIEMgQ1BEAEQQRCBDgETwQuAAE7EgRFBD4ENAQgAEcENQRABDUENwQgAEIAbABhAG4AawAgAEIAbwB1AG4AZABh"+
        "AHIAaQBlAHMALgAgAAEfUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAACFCAGwAYQBuAGsAIABCAG8AdQBuAGQAYQByAGkAZQBzAACAhRQEOwRPBCAAMwQ+BEIE"+
        "PgQyBD4EMwQ+BCAAPgRCBDIENQRABEEEQgQ4BE8EIABDBDoEMAQ2BDgEQgQ1BCAAQQRCBD4EQAQ+BD0EQwQgAE8AdQB0AHMAaQBkAGUAIAAoADwEMARCBDUEQAQ4BDAE"+
        "OwQgAEEEPQQwBEAEQwQ2BDgEKQAuAAFDHgRCBDoEQARLBEIEMARPBCAAMwRABDAEPQQ4BEYEMAQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AAYDhFAQ7"+
        "BE8EIABNAEkATABMAF8AVQBTAEUAUgAgAFYAMQAuADAAMwAgADgEQQQ/BD4EOwRMBDcEQwQ5BEIENQQgADAEMgRCBD4EPAQwBEIEOARHBDUEQQQ6BEMETgQgAD8EOwQ+"+
        "BEEEOgQ+BEEEQgRMBCAAMwRABDAEPQQ4BEYELgAgABIEIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUACAAPAQ+BDYEPQQ+BCAANwQwBDQEMARCBEwEIAA/BDsEPgRB"+
        "BDoEPgRBBEIETAQgADIEQARDBEcEPQRDBE4ELgABPR8EQwRBBEIEMARPBCAAQQRCBEAEPgQ6BDAEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAFdHQQ1"+
        "BCAAPQQwBDkENAQ1BD0EMAQgADgEQQRFBD4ENAQ9BDAETwQgADMENQQ+BDwENQRCBEAEOARPBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgABfRgEQQQ/"+
        "BD4EOwRMBDcEQwQ5BEIENQQgAEYENQQ/BD4ERwQ6BDgEIAA/BD4EOwQ9BEsERQQgAEAEUQQxBDUEQAQgADgEOwQ4BCAAOgRABDgEMgRLBEUEIAAyBCAAUABhAHIAdAAg"+
        "AEIAbwB1AG4AZABhAHIAaQBlAHMALgABgKkUBDsETwQgADIERQQ+BDQEMAQgAD8EPgQgADQEQwQzBDUEIAAyBEsEMQQ1BEAEOARCBDUEIAA+BDoEQARDBDYEPQQ+BEEE"+
        "QgRMBCAAOAQ7BDgEIABGBDUEPwQ+BEcEOgRDBCAAOgRABEMEMwQ+BDIESwRFBCAAQARRBDEENQRABCAAMwQ+BEIEPgQyBD4EMwQ+BCAAPgRCBDIENQRABEEEQgQ4BE8E"+
        "LgABWx8EQAQ+BDIENQRABEwEQgQ1BCAAOgQ+BD4EQAQ0BDgEPQQwBEIESwQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACwAIAA6BD4EPQRCBEMEQAQgAAF1"+
        "LgAgABIESwQxBDUEQAQ4BEIENQQgAD8EOwQ+BEEEOgRDBE4EIABGBDUEPwQ+BEcEOgRDBCwAIAA/BDAEQAQwBDsEOwQ1BDsETAQ9BEMETgQgAFgAWQAgADIESwQxBEAE"+
        "MAQ9BD0EPgQ5BCAATQBDAFMALgABgKUtBDsENQQ8BDUEPQRCBEsEIABQAGEAcgB0ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgAD0EMARFBD4ENARPBEIEQQRPBCAAPQQw"+
        "BCAAQAQwBDcEPQRLBEUEIAAyBEsEQQQ+BEIEMARFBC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAD8EOwQ+BEEEOgQ+BEEEQgRMBCAAOgQ+BD0EQgRDBEAEMAQgAAEtEgRL"+
        "BEAEPgQ2BDQENQQ9BD0EPgQ1BCAAQAQ1BDEEQAQ+BCAANAQ9BDAELgABPR0ENQQ+BDQEPQQ+BDcEPQQwBEcEPQRLBDkEIABBBEIESwQ6BCAAMwRABDAEPQQ4BEYEIAA0"+
        "BD0EMAQuAAGAiSAEMAQ3BEAESwQyBCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgAgAB8EQAQ+BDIENQRABEwEQgQ1BCwAIABHBEIEPgQgADIESwQxBEAE"+
        "MAQ9BEsEIABGBDUEOwRLBDUEIABABFEEMQRABDAEIAA4BCAAOgRABDgEMgRLBDUELgABgIkaBDAENgQ0BDAETwQgAEEEQgRABD4EOgQwBCAAUABhAHIAdAAgAEIAbwB1"+
        "AG4AZABhAHIAaQBlAHMAIAA0BD4EOwQ2BD0EMAQgADcEMAQ0BDAEMgQwBEIETAQgAD4ENAQ4BD0EIAA3BDAEPAQ6BD0EQwRCBEsEOQQgADoEPgQ9BEIEQwRABC4AAX0U"+
        "BDsETwQgAD4EPwQ1BEAEMARGBDgEOAQgAFYAMQAuADAAMwAgAD8EQAQ+BDIENQRABEwEQgQ1BCAAUABhAHIAdAAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAAzBEAEQwQ/"+
        "BD8ESwQgADMENQQ+BDwENQRCBEAEOAQ4BC4AAUEdBDUEPwQ+BDsEPQRLBDUEIAA0BDAEPQQ9BEsENQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzAC4AAYEB"+
        "EgQgAE0AYQBpAG4AIACSISAAQwB1AHQAIABQAGEAdAB0AGUAcgBuACAAMgRLBDEENQRABDgEQgQ1BCAARgBvAGwAbABvAHcAIABQAGEAcgB0ACAAOAQ7BDgEIABGAG8A"+
        "bABsAG8AdwAgAFAAZQByAGkAcABoAGUAcgB5AC4AIAAkBD4EQAQ8BEMEIABBBD8EOARABDAEOwQ4BCAAPAQ+BDQEQwQ7BEwEIAA+BD8EQAQ1BDQENQQ7BE8ENQRCBCAA"+
        "PwQ+BCAAMwRABDAEPQQ4BEYEMAQ8BC4AIAAaBD4ENAQgAEMAdQB0ACAAUABhAHQAdABlAHIAbgAgAE4AWAAgAAGAnxIEIAA4BEEERQQ+BDQEPQQ+BDwEIABIBDAEMQQ7"+
        "BD4EPQQ1BCAAQwQ2BDUEIAA1BEEEQgRMBCAAUwB0AGEAcgB0ACAAbwBmACAAUABhAHQAaAAgAEUAdgBlAG4AdABzAC4AIAAfBEAEPgQyBDUEQARMBEIENQQgAEgEMAQx"+
        "BDsEPgQ9BCAAbQBpAGwAbABfAHAAbABhAG4AYQByAC4AASVxAG0AXwBzAHAAaQByAGEAbABfAHMAZQB0AHQAaQBuAGcAcwAAHXAAcgBvAGcAcgBlAHMAcwBpAHYAZQBf"+
        "AHgAeQAAGWwAaQBuAGUAYQByAF8AaABlAGwAaQB4AAAdYwBvAG0AbQBhAG4AZABfAHMAdABhAHQAdQBzAAARSQBuAGEAYwB0AGkAdgBlAACAzxIEIABTAHQAYQByAHQA"+
        "IABvAGYAIABQAGEAdABoACAARQB2AGUAbgB0AHMAIACSISAAUwBwAGkAcgBhAGwAIABQAG8AYwBrAGUAdAAgAD4EQQRCBDAEMgRMBEIENQQgAFMAdABhAHQAdQBzACAA"+
        "PQAgAEkAbgBhAGMAdABpAHYAZQAuACAAHwQwBEAEMAQ8BDUEQgRABEsEIABBBDsEQwQ2BDAEQgQgAEIEPgQ7BEwEOgQ+BCAANAQ7BE8EIABABDAEQQRHBFEEQgQwBC4A"+
        "AXcSBCAAUwB0AGEAcgB0ACAAbwBmACAAUABhAHQAaAAgAEUAdgBlAG4AdABzACAAPgRBBEIEMAQyBEwEQgQ1BCAAPgQ0BD0EPgQgAEEEPgQxBEsEQgQ4BDUEIABTAHAA"+
        "aQByAGEAbAAgAFAAbwBjAGsAZQB0AC4AAYDrEgQgAFMAdABhAHIAdAAgAG8AZgAgAFAAYQB0AGgAIABFAHYAZQBuAHQAcwAgADQEPgQxBDAEMgRMBEIENQQgAFMAcABp"+
        "AHIAYQBsACAAUABvAGMAawBlAHQAIABBBD4EIABBBEIEMARCBEMEQQQ+BDwEIABJAG4AYQBjAHQAaQB2AGUAIAA4BDsEOAQgAEEEPgQ3BDQEMAQ5BEIENQQgAD4EPwQ1"+
        "BEAEMARGBDgETgQgADgENwQgAD0EPgQyBD4EMwQ+BCAASAQwBDEEOwQ+BD0EMAQgAFEATQBfAFMAUABJAFIAQQBMAC4AAV0gABQgIAA3BDAENAQwBDkEQgQ1BCAANwQ9"+
        "BDAERwQ1BD0EOAQ1BCAAMgQgADwEPAQgADgEOwQ4BCAAJQAgADQEOAQwBDwENQRCBEAEMAQgAEQEQAQ1BDcESwQuAAEjRgBlAGUAZABzACAAJgAgAFMAcABlAGUAZABz"+
        "ACAAkiEgAAEjLgAgABIESwQxBDUEQAQ4BEIENQQgADwEPAQvADwEOAQ9BAEBABUgADgEOwQ4BCAAJQAgAEMAdQB0AAEnLgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAPwQ+"+
        "BDQEMARHBEMELgABgKsfBEAEPgQyBDUEQARMBEIENQQgAEYAZQBlAGQAcwAgACYAIABTAHAAZQBlAGQAcwAuACAAHQRDBDYEPQRLBCAAMAQ6BEIEOAQyBD0ESwQ1BCAA"+
        "PgQxBD4EQAQ+BEIESwQgADIEIABSAFAATQAgADgEIAAyBEAEMARJBDUEPQQ4BDUEIAA/BD4EIABHBDAEQQQ+BDIEPgQ5BCAAQQRCBEAENQQ7BDoENQQuAAFhHwRABD4E"+
        "MgQ1BEAETARCBDUEIAA8BDAEOgRBBDgEPAQwBDsETAQ9BEsENQQgAD4EMQQ+BEAEPgRCBEsEIAAyBCAARgBlAGUAZABzACAAJgAgAFMAcABlAGUAZABzAC4AAXkeBEIE"+
        "OgQ7BE4ERwQ4BEIENQQgAD4EPwRCBDgEPAQ4BDcEMARGBDgETgQgAD8EPgQ0BDAERwQ4BCAAPwRABDgEIABHAGUAbgBlAHIAYQB0AGUAIAA0BDsETwQgAFMAUABJAFIA"+
        "QQBMAF8AUABPAEMASwBFAFQALgABB0MAdQB0AAANRQBuAGcAYQBnAGUAABFBAHAAcAByAG8AYQBjAGgAAA9SAGUAdAByAGEAYwB0AAB/FAQ7BE8EIABDAGwAZQBhAHIA"+
        "YQBuAGMAZQAgAEMEOgQwBDYEOARCBDUEIAA/BDsEPgRBBDoEPgRBBEIETAQsACAAPwQwBEAEMAQ7BDsENQQ7BEwEPQRDBE4EIABYAFkAIAAyBEsEMQRABDAEPQQ9BD4E"+
        "OQQgAE0AQwBTAC4AAYCDFAQ7BE8EIABDAGwAZQBhAHIAYQBuAGMAZQAgADIESwQxBDUEQAQ4BEIENQQgAEEAdQB0AG8AbQBhAHQAaQBjACAAOAQ7BDgEIABQAGwAYQBu"+
        "AGUAIAAyBCAAPgQ/BDUEQAQwBEYEOAQ4BCAAOwQ4BDEEPgQgADIEIABNAEMAUwAuAAGAkR8EOwQ+BEEEOgQ+BEEEQgRMBCAAQwBsAGUAYQByAGEAbgBjAGUAIAA0BD4E"+
        "OwQ2BD0EMAQgADEESwRCBEwEIAAyBEsESAQ1BCAAMwRABDAEPQQ4BEYEIAA4BCAAMwQwBDEEMARABDgEQgQ+BDIEIAA0BDUEQgQwBDsEOAQuACAAWgAgADIEIABNAEMA"+
        "UwAgAAENMAAuACMAIwAjACMAAA8sACAAMgQ1BEAERQQgAAFrHgRCBDoEOwROBEcEOARCBDUEIABDAHUAdABjAG8AbQAuACAAIQQ/BDgEQAQwBDsETAQgAEMENgQ1BCAA"+
        "QwRHBDgEQgRLBDIEMAQ1BEIEIABABDAENAQ4BEMEQQQgAEQEQAQ1BDcESwQuAAGAoSMEMQQ1BEAEOARCBDUEIABQAHIAZQBkAHIAaQBsAGwAIABQAG8AaQBuAHQAcwAu"+
        "ACAAFAQ7BE8EIAA8BDUEQQRCBDAEIAAyBEUEPgQ0BDAEIAA3BDAENAQwBDkEQgQ1BCAAPgQ0BD0EQwQgAEIEPgRHBDoEQwQgAFIAZQBnAGkAbwBuACAAUwB0AGEAcgB0"+
        "ACAAUABvAGkAbgB0AHMALgABgNMSBCAATgBvAG4AIABDAHUAdAB0AGkAbgBnACAATQBvAHYAZQBzACAAPgRBBEIEMAQyBEwEQgQ1BCAAPgQ0BDgEPQQgAEIEOAQ/BCAA"+
        "MgRFBD4ENAQwBCAANAQ7BE8EIAAyBEEENQRFBCAAQwRABD4EMgQ9BDUEOQQuACAAFAQ7BE8EIAA/BDUEQAQyBD4EMwQ+BCAAMgRFBD4ENAQwBCAAMgRLBDEENQRABDgE"+
        "QgQ1BCAAUwBhAG0AZQAgAGEAcwAgAEQAZQBmAGEAdQBsAHQALgABgKEUBDsETwQgADIERQQ+BDQEMAQgAEcENQRABDUENwQgAD4EQgQyBDUEQARBBEIEOAQ1BCAAQgBs"+
        "AGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADIESwQxBDUEQAQ4BEIENQQgAFAAYQB0AHQAZQByAG4AIABEAGkAcgBlAGMAdABpAG8AbgAgAJIhIABPAHUAdAB3"+
        "AGEAcgBkAC4AAYCfSQBuAGkAdABpAGEAbAAgAE8AcABlAG4AIABBAHIAZQBhACAAkiEgAFMAYQBtAGUAIABhAHMAIABEAGUAZgBhAHUAbAB0AC4AIAASBEUEPgQ0BCAA"+
        "PwQ+BCAANARDBDMENQQgAD8EQAQ4BDwENQQ9BE8ENQRCBEEETwQgAD0EMAQgADoEMAQ2BDQEPgQ8BCAAQwRABD4EMgQ9BDUELgABgMEUBDsETwQgADMEPgRCBD4EMgQ+"+
        "BDMEPgQgAD4EQgQyBDUEQARBBEIEOARPBCAAMgQgAEIAbABhAG4AawAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAAyBEsEMQQ1BEAEOARCBDUEIABOAG8AbgAgAEMAdQB0"+
        "AHQAaQBuAGcAIABNAG8AdgBlAHMAIACSISAARQBuAGcAYQBnAGUAIACSISAATwBwAGUAbgAgAEEAcgBlAGEAIACSISAAQQByAGMALgABJU8AcABlAG4AIABBAHIAZQBh"+
        "ACAAkiEgAFIAYQBkAGkAdQBzAAEjTQBpAG4AaQBtAHUAbQAgAEMAbABlAGEAcgBhAG4AYwBlAABRHwRABD4EMgQ1BEAETARCBDUEIABNAGkAbgBpAG0AdQBtACAAQwBs"+
        "AGUAYQByAGEAbgBjAGUAIAAyBCAATwBwAGUAbgAgAEEAcgBlAGEALgABgJcUBDsETwQgADMEPgRABDgENwQ+BD0EQgQwBDsETAQ9BD4EOQQgADQEQwQzBDgEIABPAHAA"+
        "ZQBuACAAQQByAGUAYQAgADcEMAQ0BDAEOQRCBDUEIAA9BEMEOwQ1BDIESwQ1BCAAUgBhAG0AcAAgAEEAbgBnAGwAZQAgADgEIABTAHcAaQBuAGcAIABBAG4AZwBsAGUA"+
        "LgABgKtOAG8AbgAgAEMAdQB0AHQAaQBuAGcAIABNAG8AdgBlAHMAIACSISAARQBuAGcAYQBnAGUAIACSISAAQwBsAG8AcwBlAGQAIABBAHIAZQBhAC4AIAASBEsEMQQ1"+
        "BEAEOARCBDUEIABIAGUAbABpAGMAYQBsACwAIABSAGEAbQBwACAAbwBuACAAUwBoAGEAcABlACAAOAQ7BDgEIABQAGwAdQBuAGcAZQAuAAGAsU4AbwBuACAAQwB1AHQA"+
        "dABpAG4AZwAgAE0AbwB2AGUAcwAgAJIhIABFAG4AZwBhAGcAZQAuACAAFwQwBDQEMAQ5BEIENQQgADIESwRBBD4EQgRDBCAAMgRFBD4ENAQwBCAAPgRCBCAAPwRABDUE"+
        "NARLBDQEQwRJBDUEMwQ+BCAAQwRABD4EMgQ9BE8EIAAoAFAAcgBlAHYAaQBvAHUAcwAgAEwAZQB2AGUAbAApAC4AARtFAG4AZwBhAGcAZQAgAEgAZQBpAGcAaAB0AABX"+
        "HwRABD4EMgQ1BEAETARCBDUEIAAyBEsEQQQ+BEIEQwQgADIERQQ+BDQEMAQgADIEIABOAG8AbgAgAEMAdQB0AHQAaQBuAGcAIABNAG8AdgBlAHMALgABgKkeBEEEQgQw"+
        "BDIETARCBDUEIAA+BDQEPQRDBCAAQgQ+BEcEOgRDBCAAUgBlAGcAaQBvAG4AIABTAHQAYQByAHQAIABQAG8AaQBuAHQAcwAgADgEOwQ4BCAAQwQ0BDAEOwQ4BEIENQQg"+
        "AEIEPgRHBDoEOAQgADQEOwRPBCAAMAQyBEIEPgQ8BDAEQgQ4BEcENQRBBDoEPgQzBD4EIAAyBEUEPgQ0BDAELgABPR8EQAQ+BDIENQRABEwEQgQ1BCAAUgBlAGcAaQBv"+
        "AG4AIABTAHQAYQByAHQAIABQAG8AaQBuAHQAcwAuAAFZHQQ1BDoEPgRABEAENQQ6BEIEPQRLBDUEIAA6BD4EPgRABDQEOAQ9BDAEQgRLBCAAUgBlAGcAaQBvAG4AIABT"+
        "AHQAYQByAHQAIABQAG8AaQBuAHQAcwAuAAGBLxIENQRABEUEIAA6BDAEQAQ8BDAEPQQwBCAANwQwBDQEMARRBEIEIAA/BDsEPgRBBDoEPgRBBEIETAQgAFAAYQByAHQA"+
        "IABCAG8AdQBuAGQAYQByAGkAZQBzAC4AIAASBEsEMQQ1BEAEOARCBDUEIAAyBDUEQARFBD0EOAQ1BCAAOgRABD4EPAQ6BDgEIAA4BDsEOAQgADcEMAQ0BDAEOQRCBDUE"+
        "IAA/BDsEPgRBBDoEPgRBBEIETAQgAD0EMAQgADIENQRABEUEQwQgADcEMAQzBD4EQgQ+BDIEOgQ4BC4AIAASBCAAUwBwAGUAYwBpAGYAeQAgAEYAbABvAG8AcgAgAEME"+
        "OgQwBDYEOARCBDUEIAA0BD0EPgQuACAAWgAgADMEQAQwBD0EOARGBCAAAREsACAAWgAgADQEPQQwBCAAARUsACAAPwRABDgEPwRDBEEEOgQgAAGA1SgEMAQzBCAAWgAg"+
        "AD0ENQQgADwEPgQ2BDUEQgQgADEESwRCBEwEIAA+BEIEQAQ4BEYEMARCBDUEOwRMBD0ESwQ8BC4AIAAUBDsETwQgAD4ENAQ9BD4EMwQ+BCAAQQQ7BD4ETwQgAEMEIAA0"+
        "BD0EMAQgADcEMAQ0BDAEOQRCBDUEIABDAG8AbQBtAG8AbgAgAEQAZQBwAHQAaAAgAD0AIAAwACAAOAQ7BDgEIAAyBEsEMQQ1BEAEOARCBDUEIABGAGwAbwBvAHIAIABP"+
        "AG4AbAB5AC4AAYEJEgQgAEMAdQB0ACAARABlAHAAdABoACAAPgRBBEIEMAQyBEwEQgQ1BCAAQgQ+BDsETAQ6BD4EIABDAG8AbQBtAG8AbgAgAEQAZQBwAHQAaAAuACAA"+
        "HAQ4BD0EOAQ8BDAEOwRMBD0ESwQ5BCAASAQwBDMELAAgAD4EQgQ0BDUEOwRMBD0ESwQ1BCAAPgRCBEEEQgRDBD8ESwQgAEEEMgQ1BEAERQRDBCAAOAQgAEEEPQQ4BDcE"+
        "QwQgADgEIAA/BEAEOARABDAESQQ1BD0EOAQ1BCAAPwRABDgEPwRDBEEEOgQwBCAAPQQ1BCAAPwQ+BDQENAQ1BEAENgQ4BDIEMAROBEIEQQRPBC4AAYDBEgQgAEMAdQB0"+
        "ACAARABlAHAAdABoACAAMgRLBDEENQRABDgEQgQ1BCAAQwBvAG4AcwB0AGEAbgB0AC4AIAAUBDsETwQgAD4ENAQ9BD4EMwQ+BCAAQQQ7BD4ETwQgADcEMAQ0BDAEOQRC"+
        "BDUEIABDAG8AbQBtAG8AbgAgAEQAZQBwAHQAaAAgAD0AIAAwACAAOAQ7BDgEIAAyBEsEMQQ1BEAEOARCBDUEIABGAGwAbwBvAHIAIABPAG4AbAB5AC4AAYEDFAQ7BE8E"+
        "IABTAFAASQBSAEEATABfAFAATwBDAEsARQBUACAANwQwBDQEMAQyBDAEOQRCBDUEIAA6BDAEQAQ8BDAEPQQgADgEIAA+BEEEQgRABD4EMgQ6BDgEIAAyBCAAUABhAHIA"+
        "dAAgAEIAbwB1AG4AZABhAHIAaQBlAHMALgAgAB4EQgQ0BDUEOwRMBD0ESwQ1BCAAQwBoAGUAYwBrACAAOAQgAFQAcgBpAG0AIABCAG8AdQBuAGQAYQByAGkAZQBzACAA"+
        "PQQ1BCAAPwQ+BDQENAQ1BEAENgQ4BDIEMAROBEIEQQRPBC4AIAAeBDEEPQQwBEAEQwQ2BDUEPQQ+BCAAASFRAE0AXwBTAFAASQBSAEEATABfAFAATABBAE4AQQBSAABd"+
        "HgRCBEEEQwRCBEEEQgQyBEMENQRCBCAAUABvAHMAdABUAG8AbwBsAFAAYQB0AGgARQB4AGkAdAAgAFEATQBfAFMAUABJAFIAQQBMAF8AUABMAEEATgBBAFIALgABgJsU"+
        "BDsETwQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQAIAA9BEMENgQ9BDAEIABEBDgEOgRBBDgEQAQ+BDIEMAQ9BD0EMARPBCAAPgRBBEwEIAA4BD0EQQRCBEAEQwQ8"+
        "BDUEPQRCBDAEIAAyBDQEPgQ7BEwEIAArAFoAIAAyBEsEMQRABDAEPQQ9BD4EOQQgAE0AQwBTAC4AAYEBHgRCBDoEOwROBEcEOARCBDUEIAA0BD4EPwQ+BDsEPQQ4BEIE"+
        "NQQ7BEwEPQRLBDUEIAA/BEAEPgRFBD4ENARLBCwAIAA+BDEEQAQwBDEEPgRCBDoEQwQgAEIEPgQ7BEwEOgQ+BCAAQQRCBDUEPQQ+BDoELAAgADIARAAgAEkAUABXACAA"+
        "OAQgAEEEPAQ1BEkENQQ9BDgENQQgADQEPQQwBC4AIAAhBDwENQRJBDUEPQQ4BDUEIAA0BD0EMAQgADcEMAQ0BDAEUQRCBEEETwQgAEcENQRABDUENwQgAEYAaQBuAGEA"+
        "bAAgAEYAbABvAG8AcgAgAFMAdABvAGMAawAuAAFlFAQ7BE8EIABDAHUAdAAgAEQAaQByAGUAYwB0AGkAbwBuACAAMgRLBDEENQRABDgEQgQ1BCAAQwBsAGkAbQBiACAA"+
        "OAQ7BDgEIABDAG8AbgB2AGUAbgB0AGkAbwBuAGEAbAAuAAGA3RIESwQxBDUEQAQ4BEIENQQgAEMAdQB0ACAAUABhAHQAdABlAHIAbgAgAJIhIABGAG8AbABsAG8AdwAg"+
        "AFAAZQByAGkAcABoAGUAcgB5ACAAOAQgAFAAYQB0AHQAZQByAG4AIABEAGkAcgBlAGMAdABpAG8AbgAgAJIhIABPAHUAdAB3AGEAcgBkACAAOAQ7BDgEIABJAG4AdwBh"+
        "AHIAZAAuACAAQQB1AHQAbwBtAGEAdABpAGMAIAA9BDUEIAA/BD4ENAQ0BDUEQAQ2BDgEMgQwBDUEQgRBBE8ELgABEVMAdABlAHAAbwB2AGUAcgAAXxQEOwRPBCAAUwB0"+
        "AGUAcABvAHYAZQByACAAMgRLBDEENQRABDgEQgQ1BCAAQwBvAG4AcwB0AGEAbgB0ACAAOAQ7BDgEIAAlACAAVABvAG8AbAAgAEYAbABhAHQALgABHUMAbwByAG4AZQBy"+
        "ACAAQwBvAG4AdAByAG8AbAAAgJcUBDsETwQgAEIAbABhAG4AawAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAAyBEsEMQQ1BEAEOARCBDUEIABPAHUAdABzAGkAZABlACAA"+
        "MQQ1BDcEIAA0BD4EPwQ+BDsEPQQ4BEIENQQ7BEwEPQQ+BDMEPgQgAEEEPAQ1BEkENQQ9BDgETwQgADoEPgQ9BEIEQwRABDAELgABUUIAbABhAG4AawAgAFMAdABvAGMA"+
        "awAgADQEPgQ7BDYENQQ9BCAAMQRLBEIETAQgAD0ENQQ+BEIEQAQ4BEYEMARCBDUEOwRMBD0ESwQ8BC4AAYCbIQQgAEMERwRRBEIEPgQ8BCAAQgBsAGEAbgBrACAAUwB0"+
        "AG8AYwBrACAAOAQgADcEMAQ3BD4EQAQwBCAARARABDUENwQwBCAAPQQ1BCAAPwRABD4ERQQ+BDQEOARCBCAAMgQgAD4EQgQyBDUEQARBBEIEOAQ1BCAAQgBsAGEAbgBr"+
        "ACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAuAAGAtx4EQgQyBDUEQARBBEIEOAQ1BCAAQgBsAGEAbgBrACAAQgBvAHUAbgBkAGEAcgBpAGUAcwAgADIESwRFBD4ENAQ4BEIE"+
        "IAA3BDAEIAA/BEAENQQ0BDUEOwRLBCAAOgQwBEAEPAQwBD0EMAQgADgEOwQ4BCAAPwQ1BEAENQRBBDUEOgQwBDUEQgQgAD4EQQRCBEAEPgQyBD4EOgQgADsEOAQxBD4E"+
        "IAA/BEAEOAQ/BEMEQQQ6BC4AAU0dBEMENgQ9BDAEIAA6BD4EPQRGBDUEMgQwBE8EIABEBEAENQQ3BDAEIABBBCAAPwQ7BD4EQQQ6BDgEPAQgAEIEPgRABEYEPgQ8BC4A"+
        "AVsiBEAENQQxBEMENQRCBEEETwQgAD8EQAQwBDIEPgRABDUENgRDBEkEMARPBCAARARABDUENwQwBCAAQQQgADIEQAQwBEkENQQ9BDgENQQ8BCAAQwBMAFcALgABgLkf"+
        "BEAEPgQyBDUEQARMBEIENQQgAEQALgAgABIEIABNBEIEPgQ5BCAAMgQ1BEAEQQQ4BDgEIAA9BEMENgQ9BDAEIABGBDgEOwQ4BD0ENARABDgERwQ1BEEEOgQwBE8EIABE"+
        "BEAENQQ3BDAEIABBBCAAPwQ7BD4EQQQ6BDgEPAQgAEIEPgRABEYEPgQ8BCAAMQQ1BDcEIABDBDMEOwQ+BDIEPgQzBD4EIABABDAENAQ4BEMEQQQwBC4AAWEUBDsEOAQ9"+
        "BDAEIABABDUENgRDBEkENQQ5BCAARwQwBEEEQgQ4BCAAPAQ1BD0ETARIBDUEIAAzBDsEQwQxBDgEPQRLBCAARARABDUENwQ1BEAEPgQyBDAEPQQ4BE8ELgABYyEEOwQ4"+
        "BEgEOgQ+BDwEIAA8BD0EPgQzBD4EIAA0BDIEOAQ2BDUEPQQ4BDkELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAASAQwBDMEIAA4BCAAMgRABDUENwQwBD0EOAQ1BC4AAU8h"+
        "BDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAPgRCBEAENQQ3BDoEPgQyBCAAPQQwBEAEQwQ2BD0EPgQzBD4EIAAyBDgEQgQ6BDAELgABYxQEOwRPBCAAUgBhAG0AcAAg"+
        "AG8AbgAgAFMAaABhAHAAZQAgAD0EQwQ2BDUEPQQgADcEMAQ8BDoEPQRDBEIESwQ5BCAAMgQ9BDUESAQ9BDgEOQQgAD8EQAQ+BEUEPgQ0BC4AAXkhBDsEOARIBDoEPgQ8"+
        "BCAANAQ7BDgEPQQ9BD4ENQQgADIEQAQ1BDcEMAQ9BDgENQQgAD8EPgQgADoEPgQ9BEIEQwRABEMELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAQwQzBD4EOwQgADgEIABI"+
        "BDAEMwQgAFoALgABfR8EQAQ1BDIESwRIBDUEPQQgADsEOAQ8BDgEQgQgADQEMgQ4BDYENQQ9BDgEOQQgAFIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUALgAgAB8EQAQ+"+
        "BDIENQRABEwEQgQ1BCAAQwQzBD4EOwQgADgEIABIBDAEMwQgAFoALgABcVIAYQBtAHAAIABvAG4AIABTAGgAYQBwAGUAIAAyBEsERQQ+BDQEOARCBCAANwQwBCAAMwRA"+
        "BDAEPQQ4BEYEQwQgADsEOAQxBD4EIAA3BDAENAQ1BDIEMAQ1BEIEIAA+BEEEQgRABD4EMgQ+BDoELgABUR0ENQQgAD8EPgQ0BEIEMgQ1BEAENgQ0BDUEPQQwBCAANAQ7"+
        "BDgEPQQwBCAAQQQ/BEMEQQQ6BDAEIAA/BD4EIAA6BD4EPQRCBEMEQARDBC4AAX8hBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAMgQ4BEIEOgQ+BDIEIAAyBEAENQQ3"+
        "BDAEPQQ4BE8ELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAANAQ4BDAEPAQ1BEIEQAQsACAAQwQzBD4EOwQgADgEIABIBDAEMwQgAFoALgABgKkhBDsEOARIBDoEPgQ8BCAA"+
        "PAQ9BD4EMwQ+BCAAPgRCBEAENQQ3BDoEPgQyBCAAMgRABDUENwQwBD0EOARPBC4AIAAhBD0EOAQ8BDgEQgQ1BCAATABpAG4AZQBhAHIAaQB6AGUAIABIAGUAbABpAHgA"+
        "IAA4BDsEOAQgAD8EQAQ+BDIENQRABEwEQgQ1BCAASAQwBDMEIABaACAAOAQgAEMEMwQ+BDsELgABRR8EQAQ+BDIENQRABEwEQgQ1BCAAMQQ1BDcEPgQ/BDAEQQQ9BEME"+
        "TgQgADIESwRBBD4EQgRDBCAAOAQgAE0AQwBTAC4AAWchBDsEOARIBDoEPgQ8BCAAPAQ9BD4EMwQ+BCAAMgQ4BEIEOgQ+BDIEIAAyBEAENQQ3BDAEPQQ4BE8ELgAgAB8E"+
        "QAQ+BDIENQRABEwEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABEsELgABVx8EQAQ+BDIENQRABEwEQgQ1BCAANAQ7BDgEPQRDBCAAOAQgAEMEMwQ+BDsEIAA9BDAEOgQ7BD4E"+
        "PQQ9BD4EMwQ+BCAAMgRABDUENwQwBD0EOARPBC4AATMdBDUEOAQ3BDIENQRBBEIEPQRLBDkEIABCBDgEPwQgADIEQAQ1BDcEMAQ9BDgETwQuAAETUQBNAF8AUwBQAEkA"+
        "UgBBAEwAADsdBEMENgQ9BDAEIAA+BD8ENQRABDAERgQ4BE8EIABTAFAASQBSAEEATABfAFAATwBDAEsARQBUAC4AAUMdBDAENwQ9BDAERwRMBEIENQQgAD8EOwQ+BEEE"+
        "OgRDBE4EIAA6BD4EPQRGBDUEMgRDBE4EIABEBEAENQQ3BEMELgABgOMtBEIEPgQgAD4EPwQ1BEAEMARGBDgETwQgADgENwQgAEEEQgQwBEAEPgQzBD4EIABIBDAEMQQ7"+
        "BD4EPQQwBCAAMQQ1BDcEIAA9BDAEQQRCBEAEPgQ1BDoELgAgACEEPgQ3BDQEMAQ5BEIENQQgAFMAUABJAFIAQQBMAF8AUABPAEMASwBFAFQAIAA4BDcEIABRAE0AXwBT"+
        "AFAASQBSAEEATAAgAFYAMQAuADEAMgAgADgEIABDBDoEMAQ2BDgEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABEsEIAAyBCAATgBYAC4AASNOAFgAIAA9BDUEIAAyBEsENAQw"+
        "BDsEIAA/BEMEQgRMBC4AAQ9zAHAAaQBuAGQAbABlAAANQQBjAHQAaQB2AGUAABlzAHAAaQBuAGQAbABlAF8AbQBvAGQAZQAAB1IAUABNAAAjcwBwAGkAbgBkAGwAZQBf"+
        "AGQAaQByAGUAYwB0AGkAbwBuAAAHQwBMAFcAABtzAHAAaQBuAGQAbABlAF8AcwBwAGUAZQBkAAAncwBwAGkAbgBkAGwAZQBfAG0AYQB4AGkAbQB1AG0AXwByAHAAbQAA"+
        "gKkSBCAAPwRDBEIEOAQgADUEQQRCBEwEIAA0BD4EPwQ+BDsEPQQ4BEIENQQ7BEwEPQRLBDUEIAA6BD4EPAQwBD0ENARLBC4AIAAjBDEENQRABDgEQgQ1BCAAVQBEAEUA"+
        "IAA4BCAAPQQ1BEEEQgQwBD0ENAQwBEAEQgQ9BEsENQQgAEEEPgQxBEsEQgQ4BE8EIAA4BDcEIAA+BD8ENQRABDAERgQ4BDgELgABPU4AWAAgAD0ENQQgADIENQRABD0E"+
        "QwQ7BCAAPwRDBEIETAQgADQEOwRPBCAAPgRHBDgEQQRCBDoEOAQuAAFFHQQ1BCAAQwQ0BDAEOwQ+BEEETAQgAD8EQAQ+BDIENQRABDgEQgRMBCAAPgRHBDgEQQRCBDoE"+
        "QwQgAD8EQwRCBDgELgABSR4EQQRCBDAEOwQ4BEEETAQgAEEEPgQxBEsEQgQ4BE8EIAA/BD4EPAQ4BDwEPgQgADwEMARABDoENQRABD4EMgQgAE4AWAAuAAE5TgBYACAA"+
        "PQQ1BCAAMgRLBDQEMAQ7BCAAPwRDBEIETAQgADQEOwRPBCAANwQwBD8EOARBBDgELgABd04AWAAgAD0ENQQgAD8EPgQ0BEIEMgQ1BEAENAQ4BDsEIAA0BD4EPwRDBEEE"+
        "OgQ4BCAANARDBDMELgAgAB8EQAQ+BDIENQRABEwEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABEsEIAA+BD8ENQRABDAERgQ4BDgELgABP04AWAAgADgENwQ8BDUEPQQ4BDsE"+
        "IAA6BD4EOwQ4BEcENQRBBEIEMgQ+BCAANAQyBDgENgQ1BD0EOAQ5BC4AAV0eBDEEPQQwBEAEQwQ2BDUEPQRLBCAAPwQ+BEEEQgQ+BEAEPgQ9BD0EOAQ1BCAAOgQ+BDwE"+
        "MAQ9BDQESwQgAD8ENQRABDUENAQgAEEEPwQ4BEAEMAQ7BEwETgQuAAFxHQQ1BEIEIAA6BD4EPAQwBD0ENARLBCAAPgQxBD4EQAQ+BEIEPgQyBCAAQQQ/BDgEQAQwBDsE"+
        "OAQuACAAHwRABD4EMgQ1BEAETARCBDUEIAA/BD4ENAQ6BDsETgRHBDUEPQQ4BDUEIABEAEwATAAuAAFTHwRABD4EMgQ1BEAETARCBDUEIAA+BDEEPgRABD4EQgRLBCAA"+
        "OAQgAD0EMAQ/BEAEMAQyBDsENQQ9BDgENQQgAEgEPwQ4BD0ENAQ1BDsETwQuAAExTgBYACAAOAQ3BDwENQQ9BDgEOwQgAEIEOAQ/BCAANAQyBDgENgQ1BD0EOARPBCAA"+
        "AW8fBEAEPgQyBDUEQAQ6BDAEIAA6BD4EPgRABDQEOAQ9BDAEQgQgADgEOwQ4BCAAPwQ+BDQEMARHBDgEIAA/BD4EQQQ7BDUEIAA3BDAEPwQ4BEEEOAQgAD0ENQQgAD8E"+
        "QAQ+BDkENAQ1BD0EMAQuAAGAg04AWAAgADgENwQ8BDUEPQQ4BDsEIABHBDgEQQQ7BD4EIAAyBDgEQgQ6BD4EMgQsACAARgQ1BD0EQgRABCwAIAA+BEEETAQgADgEOwQ4"+
        "BCAAOgQ+BD0ENQRGBCAAMgQ4BD0EQgQ+BDIEPgQzBD4EIAA0BDIEOAQ2BDUEPQQ4BE8ELgABNU4AWAAgADgENwQ8BDUEPQQ4BDsEIAA/BDAEQAQwBDwENQRCBEAESwQg"+
        "ADQEQwQzBDgELgABQRcEMAQ/BDgEQQRMBCAAPgQ/BDUEQAQwBEYEOAQ4BCAAPQQ1BCAAPwQ+BDQEQgQyBDUEQAQ2BDQENQQ9BDAELgABEx4EPwQ1BEAEMARGBDgETwQg"+
        "AAFDIAAzBD4EQgQ+BDIEMAQuACAAHwQ1BEAENQRBBEcEUQRCBCAARwQ1BEAENQQ3BCAARwBlAG4AZQByAGEAdABlAC4AAQ8tBEIEMAQ/BCAAFCAgAAEVHwRABD4EMwRA"+
        "BDAEPAQ8BDAEIAABGyAAIAAgALcAIAAgACAAHAQ1BEIEPgQ0BCAAASMgACAAIAC3ACAAIAAgABMENQQ+BDwENQRCBEAEOARPBCAAARcYBD0EQQRCBEAEQwQ8BDUEPQRC"+
        "BCAAAREgACAAIAC3ACAAIAAgANgAARUgADwEPAQgACAAIAC3ACAAIAAgAAETEgRBBEIEQAQ1BEcEPQQ+BDUEAREfBD4EPwRDBEIEPQQ+BDUEAUdTAHAAaQByAGEAbAAg"+
        "AFAAbwBjAGsAZQB0ACAAIAAgALcAIAAgACAAWgAgADMEQAQwBD0EOARGBCAAMgQgAE0AQwBTACAAATcgACAAIAC3ACAAIAAgABcEMAQ0BDAEPQQ9BEsERQQgAD8EOwQ+"+
        "BEEEOgQ+BEEEQgQ1BDkEIAABGyAAIAAgALcAIAAgACAAWgAgADQEPQQwBCAAARUfBD4EIAA6BD4EPQRCBEMEQARDBAErHwRABE8EPAQ+BEMEMwQ+BDsETAQ9BDAETwQg"+
        "AEEEPwQ4BEAEMAQ7BEwEASEhBD8EOARABDAEOwRMBCAAEARABEUEOAQ8BDUENAQwBAEdIAAgACAAtwAgACAAIAATBEAEMAQ9BDgERgQgAAEhIAAgACAAtwAgACAAIAAj"+
        "BEcEMARBBEIEOgQ+BDIEIAABISAAIAAgALcAIAAgACAAFAQyBDgENgQ1BD0EOAQ5BCAAASdaACAAMgQgAE0AQwBTACAAIAAgALcAIAAgACAAEgQ1BEAERQQgAAEvIAAg"+
        "ACAAtwAgACAAIAAUBD0EPgQgAEEEIAA/BEAEOAQ/BEMEQQQ6BD4EPAQgAAEbIAAgACAAtwAgACAAIAAeBEIEMgQ+BDQEIAABDSgEMAQzBCAAWgAgAAEhIAA8BDwEIAAg"+
        "ACAAtwAgACAAIAAhBDsEPgRRBDIEIAABHSAAIAAgALcAIAAgACAAKAQwBDMEIABYAFkAIAABFyAAPAQ8BCAAKAA3BDAENAQwBD0EIAABAykAACUfBEAEOAQ/BEMEQQQ6"+
        "BCAAPQQwBCAAQQRCBDUEPQQ6BEMEIAABIyAAPAQ8BCAAIAAgALcAIAAgACAAHQQwBCAANAQ9BD4EIAABLyAAPAQ8BCAAIAAgALcAIAAgACAAHgQxBEUEPgQ0BCAAQQRC"+
        "BDUEPQQ6BDgEIAABETIESwQ6BDsETgRHBDUEPQQBDzIEOgQ7BE4ERwRRBD0EAQ9SACAAMgQgAFgAWQAgAAEVEAQ0BDAEPwRCBDgEMgQ9BEsEOQQBGyQEOAQ6BEEEOARA"+
        "BD4EMgQwBD0EPQRLBDkEAT8gACAAIAC3ACAAIAAgACcEMARBBEIETAQgAEAEMAQ0BDgEQwRBBD4EMgQgAEMEPAQ1BD0ETARIBDUEPQQwBAEfEgQ4BD0EQgQ+BDIEPgQ1"+
        "BCwAIABGBDUEPQRCBEAEASMdBDAEOgQ7BD4EPQQ9BD4ENQQsACAAPQQwBEcEMAQ7BD4EASkSBDUEQARCBDgEOgQwBDsETAQ9BD4ENQQsACAAPQQwBEcEMAQ7BD4EASsf"+
        "BD4EIABCBEAEMAQ1BDoEQgQ+BEAEOAQ4BCwAIAA9BDAERwQwBDsEPgQBGSAAWABZACAAMgQgAE0AQwBTACAAIAAgAAEPIAAgACAAtwAgACAAIAABCRAEMgRCBD4EAR8S"+
        "BEsEMQRABDAEPQQ+BCAAMgRABEMERwQ9BEMETgQBNU8AdQB0AHcAYQByAGQAIAC3ACAAGAQ3BCAARgQ1BD0EQgRABDAEIAA9BDAEQARDBDYEQwQBL0kAbgB3AGEAcgBk"+
        "ACAAtwAgACEEPQQwBEAEQwQ2BDgEIAAyBD0EQwRCBEAETAQBRycENQRABD0EPgQyBD4EOQQgAEAENQQ2BDgEPAQgALcAIAAdBDAEQAQwBEEEQgQwBE4ESQQ4BDkEIABI"+
        "BDAEMwQgAFgAWQABQ0IAbABhAG4AawAgAEIAbwB1AG4AZABhAHIAaQBlAHMAIAC3ACAAEgRFBD4ENAQgAD8EPgQgADQEQwQzBDUEIABSAAEHIAC3ACAAAQOwAAENEgQ4"+
        "BD0EQgQgANgAASUgADwEPAQgACAAIAC3ACAAIAAgACMEMwQ+BDsEIAA0BD4EIAABObAAIAAgACAAtwAgACAAIAASBEsERQQ+BDQEIAA/BD4EIAA6BDAEQQQwBEIENQQ7"+
        "BEwEPQQ+BDkEAT1SAGEAbQBwACAAbwBuACAAUwBoAGEAcABlACAAIAAgALcAIAAgACAAHQQwBDoEOwQ+BD0EIAA0BD4EIAABM7AAIAAgACAAtwAgACAAIAAcBDgEPQQ4"+
        "BDwEMAQ7BEwEPQRLBDkEIAA/BEMEQgRMBCAAAQcgADwEPAQBFxQEOwQ4BD0EMAQgAEUEPgQ0BDAEIAABGyAEMAQ0BDgEQwRBBCAAMgQ4BD0EQgQwBCAAASMgADwEPAQg"+
        "ACAAIAC3ACAAIAAgAB0EMAQ6BDsEPgQ9BCAAAR+wACAAIAAgALcAIAAgACAAEAQ3BDgEPARDBEIEIAABBVMAIAAAISAAPgQxBC8APAQ4BD0EIAAgACAAtwAgACAAIABG"+
        "ACAAAS8gADwEPAQvADwEOAQ9BCAAIAAgALcAIAAgACAAHQQwBCAAMgRFBD4ENAQ1BCAAAQ8gADwEPAQvADwEOAQ9BAFjIgRABDAENQQ6BEIEPgRABDgETwQgAD8EQAQ+"+
        "BDIENQRABDUEPQQwBC4AIAAUBD4EPwRDBEEEOgQ4BCAAMgQ9BEMEQgRABEwEIAA4BCAAPQQwBEAEQwQ2BEMEIAA/BD4EIAABCSAAPAQ8BC4AAYDHHwRABD4EMwRABDAE"+
        "PAQ8BD0EPgQzBD4EIABBBD4ERQRABDAEPQQ1BD0EOARPBCAANAQ1BEIEMAQ7BDgEIAA9BDUEQgQuACAAHwQ+BEEEOwQ1BCAAOAQ3BDwENQQ9BDUEPQQ4BDkEIAA/BEAE"+
        "PgQyBDUEQARMBEIENQQgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAOAQgADcEMAQ/BEMEQQRCBDgEQgQ1BCAARwBlAG4AZQByAGEAdABlAC4AAYDjHwQ1"+
        "BEAENQQ0BCAAMgRLBDIEPgQ0BD4EPAQgACMEHwQgAD8EQAQ+BDIENQRABEwEQgQ1BCAAMgQgAE4AWAAgAEEESgRRBDwEIAA8BDAEQgQ1BEAEOAQwBDsEMAQsACAAPgRB"+
        "BEIEMARCBDoEOAQsACAAPwQ1BEAENQRFBD4ENARLBCAAOAQgAEEEQgQ+BDsEOgQ9BD4EMgQ1BD0EOARPBCAAQQQgADQENQRCBDAEOwRMBE4ELAAgAD4EPwRABDAEMgQ6"+
        "BD4EOQQgADgEIAA+BEEEPQQwBEEEQgQ6BD4EOQQuAAFbHwQwBEAEMAQ8BDUEQgRABEsEIABWADEALgAxADIAIAA3BDAENAQwBE4EQgRBBE8EIAAyBCAAQQQwBDwEPgQ5"+
        "BCAAPgQ/BDUEQAQwBEYEOAQ4BCAATgBYAC4AASEeBDEEPQQ+BDIEOARCBDUEIABABDAEQQRHBFEEQgQuAAEvEgRLBDEENQRABDgEQgQ1BCAAUwBQAEkAUgBBAEwAXwBQ"+
        "AE8AQwBLAEUAVAAuAAEVHwQwBEAEMAQ8BDUEQgRABEsEIAABbSEEPQQ4BDwEOARCBDUEIAAxBDsEPgQ6BDgEQAQ+BDIEOgRDBCAAPwRDBEIEOAQgADIEIABOAFgALAAg"+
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
        "AGkAcgBhAGwAIABQAG8AYwBrAGUAdAAgAFYAMQAuADEAMgAgAHwAIAAAHSAAfAAgAFMAdABhAG4AZABhAHIAZAAgAFgAWQAAIyAAfAAgAFAAcgBvAGcAcgBlAHMAcwBp"+
        "AHYAZQAgAFgAWQAAFyAAfAAgAE8AcABlAG4AIABBAHIAYwAAFSAAfAAgAEwAYQB5AGUAcgBzACAAABMgAHwAIABNAG8AdgBlAHMAIAAAc1MAUABJAFIAQQBMAF8AUABP"+
        "AEMASwBFAFQALgAgACAEMARBBEcEUQRCBCAAPQQ1BCAAPwQ+BDQEQgQyBDUEQAQ2BDQEUQQ9BC4AIAASBEsEMgQ+BDQEOARCBEwEIAAjBB8EIAA9BDUEOwRMBDcETwQu"+
        "AAGA2SAAFAQyBDgENgQ1BD0EOAQ5BCAAPQQ1BEIELgAgABgEQQQ/BEAEMAQyBEwEQgQ1BCAAPwQwBEAEMAQ8BDUEQgRABEsEIAA4BCAAPwQ+BDIEQgQ+BEAEOARCBDUE"+
        "IABHAGUAbgBlAHIAYQB0AGUALgAgACEEQgQwBEIEQwRBBCAAUgBlAHAAbwBzAHQAIAA8BD4ENgQ1BEIEIABBBD4ERQRABDAEPQRPBEIETARBBE8EIAA4BCAANAQ7BE8E"+
        "IAA/BEMEQQRCBD4EMwQ+BCAAPwRDBEIEOAQuAAE1IAAdBDUEIABDBDQEMAQ7BD4EQQRMBCAAPgRHBDgEQQRCBDgEQgRMBCAAPwRDBEIETAQuAAFTHQRDBDYEPQQwBCAA"+
        "PgQ/BDUEQAQwBEYEOARPBCAAUQBNAF8AUwBQAEkAUgBBAEwAIACSISAAUwBQAEkAUgBBAEwAXwBQAE8AQwBLAEUAVAAuAAFNFAQ7BE8EIAA/BDAEQAQwBDwENQRCBEAE"+
        "PgQyBCAAPgRCBDoEQAQ+BDkEQgQ1BCAAPgQ/BDUEQAQwBEYEOAROBCAAMgQgAE4AWAAuAAGAs1MAUABJAFIAQQBMAF8AUABPAEMASwBFAFQALgAgAB8EQAQ+BDIENQRA"+
        "BEwEQgQ1BCAAQQRCBDAEQgRDBEEEIAA+BD8ENQRABDAERgQ4BDgELgAgAB8EQAQ4BCAAUgBlAGcAZQBuACAAQQRCBDAEQARLBDkEIAA/BEMEQgRMBCAAPQQ1BD8EQAQ4"+
        "BDMEPgQ0BDUEPQQgADQEOwRPBCAAMgRLBDIEPgQ0BDAEIAAjBB8ELgABTyEEPwQ4BEAEMAQ7BEwEPQQwBE8EIAA+BDEEQAQwBDEEPgRCBDoEMAQgADoEMARABDwEMAQ9"+
        "BDAEIAAUICAAVgAxAC4AMQAyACAAFCAgAAE5WQBuAGsAZwBRAEYAUgB2AGIAbgBsAGYAUgBtADkANABlAEgAZwBnAEsARgBSAEgASwBRAD0APQAAxWviVzf89U+LCVQ0"+
        "0nPFuwAIt3pcVhk04IkCBg0FIAIBDQ0IAAIRCBEIEQgHAAIRCBEIDQMgAA0EIAARCAUgAQ0RCAUAAREIDQMgAA4DKAANAgYIAgYCAwYSGAMgAAIHBhUREQERCAMgAAgD"+
        "IAABAygAAgMoAAgDBhEIByACAREIEQgGIAICERANBAYdERADBhIUBSABAREICSABARUSFQEREAggAwEdERAICAYgAg0RCA0FIAECEQgHIAMCERANDQggAwIRCBEIDQsG"+
        "FRIVARUSFQERCA0gAQEVEhUBFRIVAREICSABARUSFQERCAkAAQ0VEhUBEQgIIAMBEQgRCAgMIAMBEQgNFRIZAREIAwYdDQMGHQgHIAMBEhQNDQUgAREICAkgAxEIEQgN"+
        "EQgGIAIIEQgNDSADFRIVAREIEQgRCA0MAAMBFRIdAggSJAgIBiACEQgIDQ4gAhUSFQEVEhUBEQgNAgwgAxUSFQERCBIUDQ0EIAEBCAgYLURU+yEZQAMGEgwHBhUSFQER"+
        "HAMGEiAHIAIBEhgSDAgAAhEIEQgRHAogAwIRCBEcEBEICgADEQgRCBEIERwDBhEcByACAhEIERwJIAEVEhUBERANBSACDQ0NBiADDQ0NDQYgAhEIDQ0OIAEVEhUBEQgV"+
        "EhUBEQgKIAIBFRIVAREIAg0AAwgVEhUBEQgRCBANDwACFRIVAREIFRIVAREICBUgAxUSFQERCBUSFQERCBUSFQERCA0EKAARCAMGEiEDBhIlDgADFRIVARIsEikRLRIx"+
        "AgYOgiQSBCAAUwBwAGUAYwBpAGYAeQAgAFAAYQByAHQAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAMgRLBDEENQRABDgEQgQ1BCAAMgQ1BEAERQQ9BDgENQQgADoEQAQ+"+
        "BDwEOgQ4BCAAOgQwBEAEPAQwBD0EMAQgADgEIAA+BEEEQgRABD4EMgQ6BD4EMgQgADgEOwQ4BCAAMwRABDAEPQRMBCAANAQ9BDAEIABBBCAAPwQ7BD4EQQQ6BD4EQQRC"+
        "BEwETgQgADMEQAQwBD0EOARGBCAAPQQwBCAAMgRLBEEEPgRCBDUEIAAyBDUEQARFBDAELgAgABQEOwRPBCAAMgQ9BDUESAQ9BDUEOQQgADoEQAQ+BDwEOgQ4BCAAPAQ+"+
        "BDYEPQQ+BCAAPgRBBEIEMAQyBDgEQgRMBCAAVABvAG8AbAAgAFMAaQBkAGUAIAA9ACAASQBuAHMAaQBkAGUALgAgABIEPQRDBEIEQAQ1BD0EPQQ4BDUEIAA6BD4EPQRC"+
        "BEMEQARLBCAAOARBBDoEOwROBEcEMAROBEIEQQRPBC4AIAAeBEEEQgQwBDIETARCBDUEIABCAGwAYQBuAGsAIABCAG8AdQBuAGQAYQByAGkAZQBzACAAPwRDBEEEQgRL"+
        "BDwEOAQuACAAFAQ9BD4EIABDBDoEMAQ2BDgEQgQ1BCAARwQ1BEAENQQ3BCAAUwBwAGUAYwBpAGYAeQAgAEYAbABvAG8AcgAuAAMGETUDBhE5BwACDRE5ETkIAAIRORE5"+
        "ETkGIAERORE1BiABEQgRNQUgAQ0RNQcgAhE1EQgNCAACEiUSPRIhCAACEjASPRIhBCAAEjAEAAECDQogAhUREQENEUUIBSABARIxDQABARUSFQEVEhUBEQgGIAESGBIx"+
        "FyAFAR0YFRIVARUSFQERCBUSSQERTQICJHEAbQBfAHMAcABpAHIAYQBsAF8AcwBlAHQAdABpAG4AZwBzAIMqRQBWAEUATgBUACAAcQBtAF8AcwBwAGkAcgBhAGwAXwBz"+
        "AGUAdAB0AGkAbgBnAHMACgB7AAoAIAAgACAAVQBJAF8ATABBAEIARQBMACAAIgBTAHAAaQByAGEAbAAgAFAAbwBjAGsAZQB0ACIACgAgACAAIABQAEEAUgBBAE0AIABj"+
        "AG8AbQBtAGEAbgBkAF8AcwB0AGEAdAB1AHMACgAgACAAIAB7AAoAIAAgACAAIAAgACAAVABZAFAARQAgAG8ACgAgACAAIAAgACAAIABEAEUARgBWAEEATAAgACIASQBu"+
        "AGEAYwB0AGkAdgBlACIACgAgACAAIAAgACAAIABPAFAAVABJAE8ATgBTACAAIgBBAGMAdABpAHYAZQAiACwAIgBJAG4AYQBjAHQAaQB2AGUAIgAsACIAVQBzAGUAcgAg"+
        "AEQAZQBmAGkAbgBlAGQAIgAKACAAIAAgACAAIAAgAFUASQBfAEwAQQBCAEUATAAgACIAUwB0AGEAdAB1AHMAIgAKACAAIAAgAH0ACgAgACAAIABQAEEAUgBBAE0AIABw"+
        "AHIAbwBnAHIAZQBzAHMAaQB2AGUAXwB4AHkACgAgACAAIAB7AAoAIAAgACAAIAAgACAAVABZAFAARQAgAGIACgAgACAAIAAgACAAIABEAEUARgBWAEEATAAgACIARgBB"+
        "AEwAUwBFACIACgAgACAAIAAgACAAIABVAEkAXwBMAEEAQgBFAEwAIAAiAFAAcgBvAGcAcgBlAHMAcwBpAHYAZQAgAFMAdABlAHAAbwB2AGUAcgAiAAoAIAAgACAAfQAK"+
        "ACAAIAAgAFAAQQBSAEEATQAgAGwAaQBuAGUAYQByAF8AaABlAGwAaQB4AAoAIAAgACAAewAKACAAIAAgACAAIAAgAFQAWQBQAEUAIABiAAoAIAAgACAAIAAgACAARABF"+
        "AEYAVgBBAEwAIAAiAEYAQQBMAFMARQAiAAoAIAAgACAAIAAgACAAVQBJAF8ATABBAEIARQBMACAAIgBMAGkAbgBlAGEAcgBpAHoAZQAgAEgAZQBsAGkAeAAiAAoAIAAg"+
        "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"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEAEAAAABgAAIAAAAAAAAAAAAAAAAAAAAEAAQAAADAAAIAAAAAAAAAAAAAAAAAAAAEA"+
        "AAAAAEgAAABYAAIAVAIAAAAAAAAAAAAAVAI0AAAAVgBTAF8AVgBFAFIAUwBJAE8ATgBfAEkATgBGAE8AAAAAAL0E7/4AAAEAAAAAAAAAAAAAAAAAAAAAAD8AAAAAAAAA"+
        "BAAAAAIAAAAAAAAAAAAAAAAAAABEAAAAAQBWAGEAcgBGAGkAbABlAEkAbgBmAG8AAAAAACQABAAAAFQAcgBhAG4AcwBsAGEAdABpAG8AbgAAAAAAAACwBLQBAAABAFMA"+
        "dAByAGkAbgBnAEYAaQBsAGUASQBuAGYAbwAAAJABAAABADAAMAAwADAAMAA0AGIAMAAAACwAAgABAEYAaQBsAGUARABlAHMAYwByAGkAcAB0AGkAbwBuAAAAAAAgAAAA"+
        "MAAIAAEARgBpAGwAZQBWAGUAcgBzAGkAbwBuAAAAAAAwAC4AMAAuADAALgAwAAAAQAAQAAEASQBuAHQAZQByAG4AYQBsAE4AYQBtAGUAAABRAE0AUwBwAGkAcgBhAGwA"+
        "MQAxADIALgBkAGwAbAAAACgAAgABAEwAZQBnAGEAbABDAG8AcAB5AHIAaQBnAGgAdAAAACAAAABIABAAAQBPAHIAaQBnAGkAbgBhAGwARgBpAGwAZQBuAGEAbQBlAAAA"+
        "UQBNAFMAcABpAHIAYQBsADEAMQAyAC4AZABsAGwAAAA0AAgAAQBQAHIAbwBkAHUAYwB0AFYAZQByAHMAaQBvAG4AAAAwAC4AMAAuADAALgAwAAAAOAAIAAEAQQBzAHMA"+
        "ZQBtAGIAbAB5ACAAVgBlAHIAcwBpAG8AbgAAADAALgAwAC4AMAAuADAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "APABAAwAAADQOQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
}
#endif
