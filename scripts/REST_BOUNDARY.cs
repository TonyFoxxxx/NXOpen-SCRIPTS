// REST_BOUNDARY — плоские границы по остатку материала в Siemens Designcenter NX 2606.
// SCRIPT_VERSION: V1
// Рабочее имя REST_BOUNDARY.cs. Windows x64, NX Manufacturing.
// Выделить одну операцию в навигаторе. Координаты и размеры в диалоге в мм.
// Для трёхосевой обработки вдоль +Z выбранной системы. Сравниваются верхние поверхности.
// Сетка дискретная. Результат предназначен для ограничения зоны CAM, не для измерения детали.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using NXOpen;
using NXOpen.CAM;
using NXOpen.UF;
using NXOpen.Utilities;
using NXOpen.Facet;
using Operation = NXOpen.CAM.Operation;

public class REST_BOUNDARY
{
    internal const string SCRIPT_VERSION = "V1";
    internal static readonly string Title = "REST_BOUNDARY — " + SCRIPT_VERSION + " — by @Tony_Foxxx (TG)";
    public static int GetUnloadOption(string dummy) { return (int)Session.LibraryUnloadOption.Immediately; }

    public static void Main(string[] args)
    {
        IntPtr owner = IntPtr.Zero;
        try {
            Session session=Session.GetSession();
            if(session.IsBatch) { Console.WriteLine(Title+"   Запуск из навигатора NX Manufacturing."); return; }
            UFSession uf=UFSession.GetUFSession();
            owner=uf.Ui.GetDefaultParent();
            Part p=session.Parts.Work;
            if(p==null || session.Parts.Display==null || p.Tag!=session.Parts.Display.Tag || !session.IsCamSessionInitialized())
                throw new InvalidOperationException("Откройте CAM-проект в Manufacturing. Рабочая и отображаемая детали должны совпадать.");
            int count;Tag[] tags;uf.UiOnt.AskSelectedNodes(out count,out tags);
            Operation op=count==1 && tags!=null ? NXObjectManager.Get(tags[0]) as Operation : null;
            if(op==null) throw new InvalidOperationException("Выделите одну операцию после нужного прохода в Operation Navigator и снова запустите журнал.");
            Run(owner,p,op);
        } catch(Exception ex) {
            if(Session.GetSession().IsBatch) throw;
            Dialog.Info(owner,"Ошибка",Detail(ex),true);
        }
    }
    internal static string Detail(Exception ex) {
        NXException n=ex as NXException;
        return (n==null?"":"NX "+n.ErrorCode.ToString()+Environment.NewLine)+ex.Message;
    }
    internal static string F(double x){return x.ToString("0.####",CultureInfo.InvariantCulture);}
    static void Status(string s){UFSession.GetUFSession().Ui.SetStatus(Title+"   "+s);}
    static void Run(IntPtr owner,Part p,Operation op)
    {
        var ctx=new Context(p,op);
        var cfg=new Options();
        Pair mesh=null;
        int source=-1;bool wcs=false;
        try {
            while(true) {
                var form=new Dialog(ctx,cfg,null);
                if(form.Show(owner)!=1)return;
                try {
                    if(mesh==null || source!=cfg.Source || wcs!=cfg.Wcs || mesh.Tol>cfg.MeshTol+1e-10) {
                        mesh=null;
                        Status("Чтение IPW и геометрии Part…");
                        mesh=ctx.Read(cfg);
                        source=cfg.Source;wcs=cfg.Wcs;
                    }
                } catch(SourceError ex) {
                    Dialog.Info(owner,"Источник IPW",ex.Message,true);
                    continue;
                }
                Result result;
                try {
                    Status("Сравнение поверхностей и построение контуров…");
                    result=Engine.Analyze(mesh,cfg);
                }catch(ArgumentException ex){Dialog.Info(owner,"Параметры",ex.Message,true);continue;}
                if(result.Areas.Count==0) {
                    Dialog.Info(owner,"Расчёт","При пороге "+F(cfg.Threshold)+" мм не найдено подходящих участков.\nШаг "+F(result.Grid.H)+" мм. Проверьте порог, шаг и минимальную площадь.",false);
                    continue;
                }
                Status("Выберите области в окне предварительного просмотра.");
                int action=new Dialog(ctx,cfg,result).Show(owner);
                if(action==2)continue;
                if(action!=1)return;
                Status("Создание кривых…");
                int segments=ctx.Create(result);
                Dialog.Info(owner,"Готово",op.Name+"\n\nОбластей выбрано "+result.SelectedCount+" из "+result.Areas.Count+
                    "\nЗамкнутых контуров "+result.SelectedLoops+"  ·  отрезков "+segments+
                    "\nПлоскость "+result.Basis.Label+"   Z = "+F(result.Z)+" мм"+
                    "\nПорог "+F(cfg.Threshold)+" мм   ·   расширение "+F(cfg.Margin)+" мм   ·   шаг "+F(result.Grid.H)+" мм"+
                    "\n\nИспользуйте кривые в Trim Boundaries. Проверьте траекторию и подводы в Verify. Отмена всех кривых одним Undo.",false);
                return;
            }
        } finally { try {Status("Завершено");}catch(NXException){} }
    }
    internal sealed class SourceError : Exception {internal SourceError(string text):base(text){}}
    internal sealed class Options
    {
        internal double Threshold=.02, Margin=.5, Step=.05, Minimum=.05;
        internal double? Level;
        internal int Source;
        internal bool Wcs;
        internal double MeshTol {get{return Math.Min(.005,Math.Min(Threshold*.15,Step*.2));}}
        internal void Check() {
            if(!(Threshold>=.001 && Threshold<=1000 && Margin>=0 && Margin<=100 && Step>=.005 && Step<=5 &&
                Minimum>=0 && Minimum<=1e7 && (!Level.HasValue || Math.Abs(Level.Value)<=1e6)))
                throw new ArgumentException("Порог 0,001–1000 мм, расширение 0–100 мм, шаг 0,005–5 мм. Минимальная площадь должна быть неотрицательной.");
            if(Margin/Step>1000)throw new ArgumentException("Слишком большой запас для такого шага. Увеличьте шаг сетки или уменьшите расширение.");
        }
    }
    internal struct V
    {
        internal double X,Y,Z;
        internal V(double x,double y,double z){X=x;Y=y;Z=z;}
        internal V(Point3d p):this(p.X,p.Y,p.Z){}
        internal V(Vector3d p):this(p.X,p.Y,p.Z){}
        public static V operator +(V a,V b){return new V(a.X+b.X,a.Y+b.Y,a.Z+b.Z);}
        public static V operator -(V a,V b){return new V(a.X-b.X,a.Y-b.Y,a.Z-b.Z);}
        public static V operator *(V a,double m){return new V(a.X*m,a.Y*m,a.Z*m);}
        internal double Dot(V v){return X*v.X+Y*v.Y+Z*v.Z;}
        internal V Cross(V v){return new V(Y*v.Z-Z*v.Y,Z*v.X-X*v.Z,X*v.Y-Y*v.X);}
        internal V Unit(){double d=Math.Sqrt(Dot(this));if(!(d>1e-10))throw new InvalidOperationException("Оси системы координат вырождены.");return this*(1/d);}
    }
    internal sealed class Basis
    {
        internal string Label;internal V O,X,Y,Z;internal double Scale;
        internal Basis(string name,V origin,V x,V y,double scale){
            Label=name;O=origin;X=x.Unit();Z=X.Cross(y).Unit();Y=Z.Cross(X);Scale=scale;
        }
        internal V Local(V p){V a=(p-O)*Scale;return new V(a.Dot(X),a.Dot(Y),a.Dot(Z));}
        internal Point3d World(double x,double y,double z){
            V a=O+(X*x+Y*y+Z*z)*(1/Scale);return new Point3d(a.X,a.Y,a.Z);
        }
    }
    internal struct Tri
    {
        internal V A,B,C;
        internal Tri(V a,V b,V c){A=a;B=b;C=c;}
    }
    internal sealed class Mesh
    {
        internal List<Tri[]> Blocks=new List<Tri[]>();
        internal V Min=new V(double.MaxValue,double.MaxValue,double.MaxValue),Max=new V(double.MinValue,double.MinValue,double.MinValue);
        internal int Count;
        internal void Include(V a) {
            if(!(Math.Abs(a.X)<1e9 && Math.Abs(a.Y)<1e9 && Math.Abs(a.Z)<1e9))throw new InvalidOperationException("Некорректная вершина сетки NX.");
            Min.X=Math.Min(Min.X,a.X);Min.Y=Math.Min(Min.Y,a.Y);Min.Z=Math.Min(Min.Z,a.Z);
            Max.X=Math.Max(Max.X,a.X);Max.Y=Math.Max(Max.Y,a.Y);Max.Z=Math.Max(Max.Z,a.Z);
        }
        internal void Add(Tri[] t) {
            foreach(Tri a in t){Include(a.A);Include(a.B);Include(a.C);}
            Blocks.Add(t); Count+=t.Length;
        }
    }
    internal sealed class Pair
    {
        internal Mesh Stock=new Mesh(),Part=new Mesh();internal Basis Frame;internal double Tol;
    }

    internal sealed class Context
    {
        internal readonly Part Part;
        internal readonly Operation Op;
        internal readonly string Name;
        internal readonly List<string> Sources=new List<string>();
        internal readonly List<NXObject> Bodies=new List<NXObject>();
        internal readonly double Scale;
        internal readonly UFSession Uf=UFSession.GetUFSession();
        internal readonly Session S=Session.GetSession();
        internal readonly CAMSetup Setup;
        internal Context(Part part,Operation op) {
            Part=part;Op=op;Setup=part.CAMSetup;
            if(op.OwningPart.Tag!=part.Tag || Setup==null)throw new InvalidOperationException("Выберите операцию рабочей детали.");
            Validate();
            Name=op.Name+(op.ParentMachineTool==null?"":"  /  "+op.ParentMachineTool.Name);
            Scale=part.PartUnits==BasePart.Units.Inches?25.4:1;
            Sources.Add("После операции  ·  автоматически");
            foreach(FacetedBody body in part.FacetedBodies) {
                if(body.IsOccurrence)continue;
                Bodies.Add(body);
                string label=body.Name;
                if(String.IsNullOrEmpty(label))label="Facet Body";
                int size=0;
                try {Uf.Facet.AskNFacetsInModel(body.Tag,out size);}catch(NXException){size=0;}
                Sources.Add(label+(size>0?"  ·  "+size+" фасет":"")+"  ·  слой "+body.Layer+"  ·  ID "+body.Tag);
            }
            foreach(Body body in part.Bodies) {
                if(body.IsOccurrence || !body.IsConvergentBody)continue;
                Bodies.Add(body);
                Sources.Add((String.IsNullOrEmpty(body.Name)?"Convergent Body":body.Name)+"  ·  слой "+body.Layer+"  ·  ID "+body.Tag);
            }
        }
        internal void Validate() {
            if(!Op.AskPathExists() || Op.GetStatus()==CAMObject.Status.Regen)
                throw new InvalidOperationException("Сначала выполните Generate для выбранной операции и обновите её IPW.");
        }
        internal Basis Frame(bool wcs) {
            if(wcs) {
                var w=Part.WCS.CoordinateSystem;Vector3d x,y;w.GetDirections(out x,out y);
                return new Basis("WCS",new V(w.Origin),new V(x),new V(y),Scale);
            }
            NCGroup root=Setup.GetRoot(CAMSetup.View.Geometry);
            var visited=new HashSet<Tag>();
            for(NCGroup g=Op.ParentGeometry;g!=null && g.Tag!=root.Tag && visited.Add(g.Tag);g=g.GetParent()) {
                if(!(g is OrientGeometry))continue;
                var builder=Setup.CAMGroupCollection.CreateMillOrientGeomBuilder(g);
                try {
                    var cs=builder.Mcs;
                    if(cs==null)break;
                    Vector3d x,y;cs.GetDirections(out x,out y);
                    return new Basis(g.Name,new V(cs.Origin),new V(x),new V(y),Scale);
                } finally {builder.Destroy();}
            }
            throw new SourceError("Не найдена MCS операции. Выберите WCS, если её ось Z совпадает с осью инструмента.");
        }
        internal List<Tag> GetPartBodies() {
            Tag provider;Uf.Camgeom.AskGeomProvider(Op.Tag,CamGeomType.CamPart,out provider);
            if(provider==Tag.Null)throw new InvalidOperationException("Для операции не назначена геометрия Part.");
            int n;IntPtr[] rows;Uf.Camgeom.AskItems(provider,CamGeomType.CamPart,out n,out rows);
            var result=new List<Tag>();
            if(n==0||rows==null||n!=rows.Length)throw new InvalidOperationException("В Part Geometry нет тел для сравнения.");
            foreach(IntPtr row in rows) {
                Tag t;Uf.Camgeom.AskItemEntity(row,out t);
                if(t!=Tag.Null && NXObjectManager.Get(t) is Body)AddPart(result,t);
                else {
                    int count;Tag[] arr;Uf.Camgeom.AskCollectorItems(row,out count,out arr);
                    if(count==0||arr==null||arr.Length!=count)throw new InvalidOperationException("В Part Geometry укажите тела целиком. Отдельные грани и границы не поддерживаются.");
                    foreach(Tag tag in arr)AddPart(result,tag);
                }
            }
            return result;
        }
        static void AddPart(List<Tag> result,Tag tag) {
            Body body=tag==Tag.Null?null:NXObjectManager.Get(tag) as Body;
            if(body==null || !body.IsSolidBody)throw new InvalidOperationException("В Part Geometry должны быть только твердотельные модели детали.");
            if(!result.Contains(tag))result.Add(tag);
        }
        internal NXObject After() {
            NXObject obj=null;
            try {
                // Show 3D explicitly targets this operation. A display-only or input IPW
                // is ambiguous and is never substituted for the operation's output.
                Setup.Show3dWorkpiece(new CAMObject[]{Op});
                obj=Setup.CreateFacetBodyForShow3d(Op);
            } catch(NXException ex){throw Missing(Detail(ex));}
            if(obj==null || obj.Tag==Tag.Null)throw Missing("NX не вернул тело для выбранной операции.");
            return obj;
        }
        SourceError Missing(string detail) {
            return new SourceError(detail+"\n\nДля "+Op.Name+" обновите IPW через Show 3D. Если напрямую прочитать его не удаётся, в Verify → 3D Dynamic создайте IPW через Create после нужной операции. Затем повторно запустите журнал и выберите это Facet Body в поле источника.");
        }
        internal Pair Read(Options cfg) {
            cfg.Check();Validate();
            var result=new Pair();result.Tol=cfg.MeshTol;
            var mark=S.SetUndoMark(Session.MarkVisibility.Invisible,Title+" · расчёт");
            try {
                result.Frame=Frame(cfg.Wcs);
                List<Tag> bodies=GetPartBodies();
                NXObject x=cfg.Source==0 ? After() : Bodies[cfg.Source-1];
                if(bodies.Contains(x.Tag))throw new SourceError("Выбранное тело уже назначено как Part. Выберите IPW после операции.");
                if(x is FacetedBody) {
                    int num;Tag key=x.Tag;
                    try { Uf.Facet.AskNFacetsInModel(key,out num); }
                    catch(NXException) {
                        var copy=Part.FacetedBodies.Copy((FacetedBody)x,Part,FacetedBodyCollection.Type.Nx);
                        key=copy.Tag;
                    }
                    ReadMesh(result.Stock,key,result.Frame,0);
                }
                else if(x is Body && ((Body)x).IsConvergentBody)ReadConvergent((Body)x,result.Stock,result.Frame);
                else throw Missing("NX вернул объект типа "+x.GetType().Name+".");
                UFFacet.Parameters q;Uf.Facet.AskDefaultParameters(out q);
                q.max_facet_edges=3;q.specify_convex_facets=true;q.number_storage_type=1;
                q.specify_surface_tolerance=true;q.specify_curve_tolerance=true;
                q.surface_dist_tolerance=result.Tol/Scale;q.curve_dist_tolerance=result.Tol/Scale;
                q.surface_angular_tolerance=.10;q.curve_angular_tolerance=.10;
                q.curve_max_length=1000/Scale;q.specify_max_facet_size=false;q.specify_view_direction=false;
                q.specify_parameters=false;q.store_face_tags=false;
                foreach(Tag t in bodies) {
                    Tag model;Uf.Facet.FacetSolid(t,ref q,out model);
                    ReadMesh(result.Part,model,result.Frame,result.Stock.Count);
                }
            } finally {
                // No persistent tessellation objects, display bodies, operation edits or files.
                S.UndoToMark(mark,null);
                S.DeleteUndoMark(mark,null);
            }
            return result;
        }
        void ReadConvergent(Body body,Mesh mesh,Basis frame) {
            int n=body.GetNumberOfFacets();
            if(n<=0 || n>7500000)throw new SourceError("Неподдерживаемый размер сетки Convergent Body.");
            Tri[] triangles=new Tri[n];int i=0;
            foreach(Face face in body.GetFaces()) {
                try {
                    for(var f=face.GetFirstFacetOnFace();f!=null;f=face.GetNextFacet(f)) {
                        if(i>=n)throw new SourceError("Число треугольников не совпадает с данными NX.");
                        Point3d[] a=f.GetVertices();
                        triangles[i++]=new Tri(frame.Local(new V(a[0])),frame.Local(new V(a[1])),frame.Local(new V(a[2])));
                    }
                } finally {face.DestroyOwnedFacets();}
            }
            if(i!=n)throw new SourceError("Не все треугольники IPW доступны.");
            mesh.Add(triangles);
        }
        void ReadMesh(Mesh mesh,Tag model,Basis frame,int other) {
            int n,max;Uf.Facet.AskNFacetsInModel(model,out n);Uf.Facet.AskMaxFacetVerts(model,out max);
            if(n<1 || max<3 || max>256)throw new SourceError("Пустая либо неподдерживаемая фасетная модель.");
            if(n+mesh.Count+(long)other>7500000)throw new InvalidOperationException("Больше 7,5 млн фасет. Для этой модели уменьшите детализацию исходного IPW или выберите отдельную деталь.");
            var data=new Tri[n];var extra=new List<Tri>();int id=-1;double[,] v=new double[max,3];
            for(int i=0;i<n;i++) {
                Uf.Facet.CycleFacets(model,ref id);int k;
                if(id==-1)throw new InvalidOperationException("Сетка NX обрывается до последней фасеты.");
                Uf.Facet.AskVerticesOfFacet(model,id,out k,v);
                if(k<3 || k>max)throw new InvalidOperationException("Неверное число вершин фасеты.");
                if(k>3){bool ok;Uf.Facet.IsFacetConvex(model,id,out ok);if(!ok)throw new InvalidOperationException("Обнаружена невыпуклая фасета. Требуется треугольная сетка.");}
                V a=frame.Local(new V(v[0,0],v[0,1],v[0,2])),b=frame.Local(new V(v[1,0],v[1,1],v[1,2]));
                for(int j=2;j<k;j++) {
                    V c=frame.Local(new V(v[j,0],v[j,1],v[j,2]));
                    if(j==2)data[i]=new Tri(a,b,c);else extra.Add(new Tri(a,b,c));
                    b=c;
                }
            }
            mesh.Add(data);if(extra.Count!=0)mesh.Add(extra.ToArray());
        }
        internal int Create(Result r) {
            if(S.Parts.Work==null || S.Parts.Work.Tag!=Part.Tag)throw new InvalidOperationException("Рабочая деталь изменилась. Повторите запуск.");
            Validate();
            int count=r.Segments;
            if(count<3 || count>25000)throw new InvalidOperationException("Выберите меньше областей. На один запуск допускается до 25 000 отрезков.");
            var mark=S.SetUndoMark(Session.MarkVisibility.Visible,Title);
            try {
                int made=0;
                foreach(Region area in r.Areas)if(area.Selected)foreach(Loop loop in area.Loops) {
                    P[] pts=loop.Points;Point3d[] abs=new Point3d[pts.Length];
                    for(int i=0;i<pts.Length;i++)abs[i]=r.Basis.World(r.Grid.X+pts[i].X*r.Grid.H,r.Grid.Y+pts[i].Y*r.Grid.H,r.Z);
                    for(int i=0;i<abs.Length;i++) {
                        var line=Part.Curves.CreateLine(abs[i],abs[(i+1)%abs.Length]);
                        if(line==null)throw new InvalidOperationException("NX не создал отрезок.");
                        made++;
                    }
                }
                if(made!=count)throw new InvalidOperationException("Количество созданных отрезков не совпадает с расчётом.");
                return made;
            } catch {
                S.UndoToMark(mark,null);S.DeleteUndoMark(mark,null);throw;
            }
        }
    }

    internal struct P
    {
        internal double X,Y;
        internal P(double x,double y){X=x;Y=y;}
        internal double D2(P p){double x=X-p.X,y=Y-p.Y;return x*x+y*y;}
    }
    internal sealed class Loop
    {
        internal P[] Points;
        internal double Area;
        internal Loop(P[] points) {
            Points=points;
            for(int i=0,j=points.Length-1;i<points.Length;j=i++)
                Area+=(points[j].X*points[i].Y-points[j].Y*points[i].X)*.5;
        }
    }
    internal sealed class Region
    {
        internal List<Loop> Loops=new List<Loop>();
        internal bool Selected;
        internal int Samples;
    }
    internal sealed class Grid
    {
        internal int W,D,N;
        internal double X,Y,H;
        internal int[] Id;
        internal byte[] Shade;
        internal bool[] Raw;
        internal Grid(Mesh model,Options c) {
            X=model.Min.X;Y=model.Min.Y;
            double a=model.Max.X-X,b=model.Max.Y-Y;
            if(!(a>1e-7 && b>1e-7))throw new ArgumentException("Проекция детали пуста.");
            H=c.Step;
            // Memory bound. Never coarsen the pitch silently.
            double w=Math.Ceiling((a+2*c.Margin)/H)+8, d=Math.Ceiling((b+2*c.Margin)/H)+8;
            if(w*d>16000000 || Math.Max(w,d)>60000) {
                double suggested=Math.Ceiling(Math.Max(Math.Sqrt(w*d/15000000),Math.Max(w,d)/59000)*H*100)/100;
                throw new ArgumentException("Слишком мелкая сетка для "+F(a)+" × "+F(b)+" мм. Введите шаг от "+F(suggested)+" мм. Выбранный шаг не изменён.");
            }
            W=(int)w;D=(int)d;N=W*D;
            X-=(H*(W-1)-a)/2;Y-=(H*(D-1)-b)/2;
            Id=new int[N];Raw=new bool[N];Shade=new byte[N];
        }
    }
    internal sealed class Result
    {
        internal Basis Basis;internal double Z;
        internal Grid Grid;
        internal List<Region> Areas=new List<Region>();
        internal int SelectedCount {get{int n=0;foreach(Region a in Areas)if(a.Selected)n++;return n;}}
        internal int SelectedLoops {get{int n=0;foreach(Region a in Areas)if(a.Selected)n+=a.Loops.Count;return n;}}
        internal int Segments {get{int n=0;foreach(Region a in Areas)if(a.Selected)foreach(Loop l in a.Loops)n+=l.Points.Length;return n;}}
        internal void SelectAll(bool yes){foreach(Region a in Areas)a.Selected=yes;}
    }
    internal static class Engine
    {
        internal static Result Analyze(Pair m,Options cfg) {
            cfg.Check();
            if(m.Stock.Count<1 || m.Part.Count<1)throw new ArgumentException("Нужны обе сетки для сравнения.");
            var grid=new Grid(m.Part,cfg);
            var r=new Result{Grid=grid,Basis=m.Frame,Z=cfg.Level.HasValue?cfg.Level.Value:m.Part.Max.Z};
            bool any=Compare(grid,m,cfg.Threshold);
            if(!any)return r;
            int[] queue=new int[grid.N];
            Label(grid,grid.Raw,queue,Math.Max(1,Math.Ceiling(cfg.Minimum/(grid.H*grid.H)-1e-9)),null);
            if(Array.IndexOf(grid.Raw,true)<0)return r;
            double radius=cfg.Margin/grid.H+.5;
            float[] dist=Distance(grid);
            bool[] expanded=new bool[grid.N];double r2=radius*radius;
            for(int i=0;i<grid.N;i++)expanded[i]=dist[i]<=r2;
            Array.Clear(grid.Id,0,grid.Id.Length);
            Label(grid,expanded,queue,1,r.Areas);
            Trace(r,dist,radius);
            if(r.Areas.Count==1)r.SelectAll(true);
            return r;
        }
        // Height field along the selected Z. Reject material below the part, holes
        // without a target surface, and stock within the 3D distance threshold.
        static bool Compare(Grid g,Pair m,double threshold) {
            var nom=new double[g.N];var stock=new double[g.N];
            for(int i=0;i<g.N;i++){nom[i]=double.NegativeInfinity;stock[i]=double.NegativeInfinity;}
            Raster(g,m.Part,nom);Raster(g,m.Stock,stock);
            int overlap=0,available=0,found=0;
            double z0=m.Part.Min.Z,dz=Math.Max(1e-9,m.Part.Max.Z-z0);
            for(int i=0;i<g.N;i++) {
                if(double.IsNegativeInfinity(nom[i]))continue;
                available++;
                double grad=0;
                if(i>=g.W && !double.IsNegativeInfinity(nom[i-g.W]))grad+=Math.Abs(nom[i]-nom[i-g.W])/g.H;
                if(i>0 && !double.IsNegativeInfinity(nom[i-1]))grad+=Math.Abs(nom[i]-nom[i-1])/g.H;
                g.Shade[i]=(byte)Math.Max(1,Math.Min(210,64+122*(nom[i]-z0)/dz-Math.Min(62,grad*22)));
                if(double.IsNegativeInfinity(stock[i]))continue;
                overlap++;
                if(stock[i]-nom[i]>threshold+1e-9){g.Raw[i]=true;found++;}
            }
            if(available==0||overlap==0)throw new ArgumentException("Проекции IPW и Part не пересекаются. Проверьте источник IPW и систему координат.");
            if(found==0)return false;
            // A steep wall may produce a large Z difference with almost no normal
            // stock. Remove samples inside a sphere of radius threshold about any
            // nominal triangle, including vertical triangles skipped by Raster.
            foreach(Tri[] set in m.Part.Blocks)foreach(Tri t in set)RejectNear(g,t,stock,threshold);
            return true;
        }
        static double Lo(double a,double b,double c){return Math.Min(a,Math.Min(b,c));}
        static double Hi(double a,double b,double c){return Math.Max(a,Math.Max(b,c));}
        static int First(double t,int count){return t>=count?count:t<=0?0:(int)Math.Ceiling(t-1e-8);}
        static int Last(double t,int count){return t<=-1?-1:t>=count-1?count-1:(int)Math.Floor(t+1e-8);}
        static void Raster(Grid g,Mesh mesh,double[] z) {
            foreach(Tri[] set in mesh.Blocks)foreach(Tri t in set) {
                V a=t.A,b=t.B,c=t.C;
                double x1=b.X-a.X,y1=b.Y-a.Y,x2=c.X-a.X,y2=c.Y-a.Y,det=x1*y2-y1*x2;
                if(Math.Abs(det)<1e-16)continue;
                int x0=First((Lo(a.X,b.X,c.X)-g.X)/g.H,g.W),xe=Last((Hi(a.X,b.X,c.X)-g.X)/g.H,g.W);
                if(x0>xe)continue;
                int y0=First((Lo(a.Y,b.Y,c.Y)-g.Y)/g.H,g.D),ye=Last((Hi(a.Y,b.Y,c.Y)-g.Y)/g.H,g.D);
                double du=g.H*y2/det,dv=-g.H*y1/det,dx=g.X+x0*g.H-a.X;
                for(int y=y0;y<=ye;y++) {
                    double dy=g.Y+y*g.H-a.Y;
                    double u=(dx*y2-dy*x2)/det,v=(dy*x1-dx*y1)/det;
                    int i=y*g.W+x0;
                    for(int x=x0;x<=xe;x++,i++,u+=du,v+=dv) {
                        if(u< -1e-9 || v< -1e-9 || u+v>1.000000001)continue;
                        double h=a.Z+u*(b.Z-a.Z)+v*(c.Z-a.Z);
                        if(h>z[i])z[i]=h;
                    }
                }
            }
        }
        static void RejectNear(Grid g,Tri t,double[] stock,double e) {
            V a=t.A,b=t.B,c=t.C;
            int x0=First((Lo(a.X,b.X,c.X)-e-g.X)/g.H,g.W),xe=Last((Hi(a.X,b.X,c.X)+e-g.X)/g.H,g.W);
            if(x0>xe)return;
            int y0=First((Lo(a.Y,b.Y,c.Y)-e-g.Y)/g.H,g.D),ye=Last((Hi(a.Y,b.Y,c.Y)+e-g.Y)/g.H,g.D);
            if(y0>ye)return;
            double z0=Lo(a.Z,b.Z,c.Z)-e,ze=Hi(a.Z,b.Z,c.Z)+e,ee=e*e;
            V u=b-a,v=c-a,n=u.Cross(v);
            double nn=n.Dot(n),limit=ee*nn;
            for(int y=y0;y<=ye;y++) {
                int i=y*g.W+x0;
                for(int x=x0;x<=xe;x++,i++){
                    if(!g.Raw[i]||stock[i]<z0||stock[i]>ze)continue;
                    V p=new V(g.X+x*g.H,g.Y+y*g.H,stock[i]),d=p-a;
                    double plane=d.Dot(n);
                    if(plane*plane>limit)continue;
                    double s=d.Cross(v).Dot(n),q=u.Cross(d).Dot(n);
                    if((nn>1e-28 && s>=0&&q>=0&&s+q<=nn) || Edge(d,u)<=ee || Edge(d,v)<=ee || Edge(p-b,c-b)<=ee)g.Raw[i]=false;
                }
            }
        }
        static double Edge(V d,V e) {
            double len=e.Dot(e);
            double k=len<=1e-28?0:Math.Max(0,Math.Min(1,d.Dot(e)/len));
            V v=d-e*k;return v.Dot(v);
        }
        // Four-connected foreground. A corner touch alone must not produce a bow tie.
        static void Label(Grid g,bool[] mask,int[] queue,double min,List<Region> areas) {
            int[] id=g.Id;int label=0;
            for(int start=0;start<g.N;start++){
                if(!mask[start]||id[start]!=0)continue;
                label++;
                int end=1;queue[0]=start;id[start]=label;
                for(int k=0;k<end;k++){
                    int p=queue[k],x=p%g.W;
                    if(x==0 || x==g.W-1 || p<g.W || p>=g.N-g.W)throw new ArgumentException("Область вышла за пределы расчётной сетки.");
                    int b=p-1;if(mask[b]&&id[b]==0){id[b]=label;queue[end++]=b;}
                    b=p+1;if(mask[b]&&id[b]==0){id[b]=label;queue[end++]=b;}
                    b=p-g.W;if(mask[b]&&id[b]==0){id[b]=label;queue[end++]=b;}
                    b=p+g.W;if(mask[b]&&id[b]==0){id[b]=label;queue[end++]=b;}
                }
                if(end<min)for(int k=0;k<end;k++)mask[queue[k]]=false;
                if(areas!=null) {
                    if(label>10000)throw new ArgumentException("Найдено больше 10 000 областей. Увеличьте порог или минимальную площадь.");
                    areas.Add(new Region{Samples=end});
                }
            }
        }
        // Exact squared Euclidean distance transform on a rectangular lattice.
        static float[] Distance(Grid g) {
            const float far=1e15f;
            var f=new float[g.N];
            for(int y=0;y<g.D;y++){
                int line=y*g.W,k=-1;
                for(int x=0;x<g.W;x++) {
                    if(g.Raw[line+x])k=x;
                    f[line+x]=k<0?far:(float)(x-k)*(x-k);
                }
                k=-1;
                for(int x=g.W-1;x>=0;x--) {
                    if(g.Raw[line+x])k=x;
                    if(k>=0)f[line+x]=Math.Min(f[line+x],(float)(k-x)*(k-x));
                }
            }
            var pos=new int[g.D];var cut=new double[g.D];var cost=new float[g.D];
            for(int x=0;x<g.W;x++){
                int last=-1;
                for(int y=0;y<g.D;y++){
                    float a=f[y*g.W+x];if(a>=far)continue;
                    double split=double.NegativeInfinity;
                    while(last>=0){
                        int j=pos[last];
                        split=((double)a-cost[last]+((double)y-j)*(y+j))/(2.0*(y-j));
                        if(split>cut[last])break;
                        last--;
                    }
                    last++;pos[last]=y;cut[last]=last==0?double.NegativeInfinity:split;cost[last]=a;
                }
                if(last<0)continue;
                int k=0;
                for(int y=0;y<g.D;y++){
                    while(k<last && cut[k+1]<y)k++;
                    f[y*g.W+x]=cost[k]+(float)(y-pos[k])*(y-pos[k]);
                }
            }
            return f;
        }
        static void Trace(Result result,float[] dist,double radius) {
            Grid g=result.Grid;int[] id=g.Id;int w=g.W;
            var next=new Dictionary<int,int>();var keys=new List<int>();
            for(int y=0;y<g.D-1;y++)for(int x=0;x<w-1;x++) {
                int i=y*w+x;
                int bits=(id[i]>0?1:0)|(id[i+1]>0?2:0)|(id[i+1+w]>0?4:0)|(id[i+w]>0?8:0);
                if(bits==0||bits==15)continue;
                int b=2*i,r=b+3,t=b+2*w,l=b+1;
                switch(bits){
                    case 1: next.Add(b,l);break; case 2: next.Add(r,b);break;
                    case 3: next.Add(r,l);break; case 4: next.Add(t,r);break;
                    case 5: next.Add(b,l);next.Add(t,r);break;
                    case 6: next.Add(t,b);break; case 7: next.Add(t,l);break;
                    case 8: next.Add(l,t);break; case 9: next.Add(b,t);break;
                    case 10: next.Add(r,b);next.Add(l,t);break;
                    case 11: next.Add(r,t);break; case 12: next.Add(l,r);break;
                    case 13: next.Add(b,r);break; case 14: next.Add(l,b);break;
                }
                if(next.Count>1800000)throw new ArgumentException("Слишком много шумовых контуров. Увеличьте порог или минимальную площадь.");
            }
            keys.AddRange(next.Keys);
            foreach(int first in keys) {
                if(!next.ContainsKey(first))continue;
                int p=first,owner=0;
                var pts=new List<P>();
                do {
                    int i=p/2,j=i+((p&1)==0?1:w);
                    int tag=id[i]!=0?id[i]:id[j];
                    if(owner!=0 && tag!=owner)throw new InvalidOperationException("Ошибка связности границы.");
                    owner=tag;
                    double u=Math.Sqrt(dist[i]),v=Math.Sqrt(dist[j]);
                    double k=Math.Min(.94,Math.Max(.06,(radius-u)/(v-u)));
                    pts.Add(new P(i%w+((p&1)==0?k:0),i/w+((p&1)==0?0:k)));
                    int q;if(!next.TryGetValue(p,out q))throw new InvalidOperationException("Незамкнутая граница.");
                    next.Remove(p);p=q;
                }while(p!=first);
                var loop=new Loop(Simplify(pts));
                if(loop.Points.Length<3 || Math.Abs(loop.Area)<1e-8)throw new InvalidOperationException("Вырожденный контур.");
                result.Areas[owner-1].Loops.Add(loop);
            }
            foreach(Region a in result.Areas) {
                int positive=0;foreach(Loop l in a.Loops)if(l.Area>0)positive++;
                if(positive!=1)throw new InvalidOperationException("Не удалось выделить внешний контур.");
            }
        }
        // Closed Douglas–Peucker with a sub-cell bound. Validate after simplifying;
        // keep the original traced loop if it would change winding or intersect itself.
        static P[] Simplify(List<P> src) {
            int n=src.Count,opposite=1;P a=src[0];
            for(int i=2;i<n;i++)if(a.D2(src[i])>a.D2(src[opposite]))opposite=i;
            var pts=new List<P>(src);pts.Add(a);
            var keep=new bool[n+1];keep[0]=keep[n]=keep[opposite]=true;
            var jobs=new List<int>();jobs.Add(0);jobs.Add(opposite);jobs.Add(opposite);jobs.Add(n);
            while(jobs.Count>0) {
                int hi=jobs[jobs.Count-1],lo=jobs[jobs.Count-2];jobs.RemoveRange(jobs.Count-2,2);
                if(hi<=lo+1)continue;
                P s=pts[lo],t=pts[hi];double dx=t.X-s.X,dy=t.Y-s.Y,len=dx*dx+dy*dy;
                double top=.36*.36;int mid=-1;
                if(hi-lo>4096)mid=(lo+hi)/2;
                else for(int k=lo+1;k<hi;k++) {
                    double x=pts[k].X-s.X,y=pts[k].Y-s.Y;
                    double f=len==0?0:Math.Min(1,Math.Max(0,(x*dx+y*dy)/len));
                    x-=f*dx;y-=f*dy;double dd=x*x+y*y;
                    if(dd>top){top=dd;mid=k;}
                }
                if(mid<0)continue;
                keep[mid]=true;jobs.Add(lo);jobs.Add(mid);jobs.Add(mid);jobs.Add(hi);
            }
            var result=new List<P>();for(int i=0;i<n;i++)if(keep[i])result.Add(pts[i]);
            P[] simplified=result.ToArray(),original=src.ToArray();
            if(simplified.Length<3 || new Loop(simplified).Area*new Loop(original).Area<=0 || Crosses(simplified))return original;
            return simplified;
        }
        static double Side(P a,P b,P c){return (b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);}
        static bool Crosses(P[] pts) {
            int n=pts.Length;
            if(n>25000)return true;
            int[] order=new int[n];double[] left=new double[n];
            for(int i=0;i<n;i++){order[i]=i;left[i]=Math.Min(pts[i].X,pts[(i+1)%n].X);}
            Array.Sort(left,order);
            for(int k=0;k<n;k++) {
                int i=order[k];P a=pts[i],b=pts[(i+1)%n];
                for(int q=k+1;q<n && left[q]<=Math.Max(a.X,b.X);q++){
                    int j=order[q];if(Math.Abs(i-j)==1 || Math.Abs(i-j)==n-1)continue;
                    P c=pts[j],d=pts[(j+1)%n];
                    if(Math.Max(c.Y,d.Y)<Math.Min(a.Y,b.Y)||Math.Max(a.Y,b.Y)<Math.Min(c.Y,d.Y))continue;
                    if(Side(a,b,c)*Side(a,b,d)<=0 && Side(c,d,a)*Side(c,d,b)<=0)return true;
                }
            }
            return false;
        }
    }

    // Native modal dialogs. No WebView runtime, DLX files, configuration, timers
    // or event handlers surviving the journal. All NX calls stay on its UI thread.
    internal sealed class Dialog
    {
        const uint Visible=0x50000000,Tab=0x10000,WM_COMMAND=273;
        readonly Context ctx;readonly Options cfg;readonly Result res;
        readonly List<IntPtr> fonts=new List<IntPtr>();
        IntPtr win,regular,bold,small,heading,canvas;
        double dpi=1,zoom=1,cx,cy;
        Exception error;
        int pw,ph;int[] frame;
        readonly Dictionary<int,IntPtr> controls=new Dictionary<int,IntPtr>();
        internal Dialog(Context context,Options options,Result result){ctx=context;cfg=options;res=result;}
        internal static void Info(IntPtr owner,string caption,string text,bool warn) {
            MessageBoxW(owner,text,Title+" — "+caption,warn?48u:64u);
        }
        internal int Show(IntPtr owner) {
            byte[] template=new byte[64];
            Array.Copy(BitConverter.GetBytes(0x80C80880u),template,4);
            Array.Copy(BitConverter.GetBytes((short)80),0,template,14,2);
            Array.Copy(BitConverter.GetBytes((short)50),0,template,16,2);
            IntPtr mem=Marshal.AllocHGlobal(template.Length);Proc cb=Receive;
            try {
                Marshal.Copy(template,0,mem,template.Length);
                IntPtr rc=DialogBoxIndirectParamW(GetModuleHandleW(null),mem,owner,cb,IntPtr.Zero);
                if(error!=null)throw new InvalidOperationException("Ошибка окна REST_BOUNDARY. "+error.Message,error);
                if(rc.ToInt64()<0)throw new InvalidOperationException("Не удалось открыть окно параметров. Win32 "+Marshal.GetLastWin32Error());
                return rc.ToInt32();
            } finally {
                GC.KeepAlive(cb);Marshal.FreeHGlobal(mem);
                foreach(IntPtr h in fonts)DeleteObject(h);
                frame=null;
            }
        }
        int Px(double v){return (int)Math.Round(v*dpi);}
        IntPtr Font(int size,bool heavy) {
            IntPtr f=CreateFontW(-Px(size),0,0,0,heavy?600:400,0,0,0,1,0,0,5,0,"Segoe UI");
            if(f!=IntPtr.Zero)fonts.Add(f);
            return f;
        }
        IntPtr Item(string cls,string text,int id,int x,int y,int w,int h,uint style,IntPtr font) {
            IntPtr it=CreateWindowExW(cls=="EDIT"?0x200u:0u,cls,text,Visible|style,Px(x),Px(y),Px(w),Px(h),win,(IntPtr)id,GetModuleHandleW(null),IntPtr.Zero);
            if(it==IntPtr.Zero)throw new InvalidOperationException("Не создан элемент "+cls+" "+id);
            if(id>0)controls.Add(id,it);
            SendMessageW(it,0x30,font,(IntPtr)1);
            return it;
        }
        void Label(string text,int x,int y,int w,int h,IntPtr f) {Item("STATIC",text,0,x,y,w,h,0x80,f);}
        void Button(string text,int id,int x,int y,int w,bool primary) {
            Item("BUTTON",text,id,x,y,w,34,Tab|(primary?1u:0u),primary?bold:regular);
        }
        void Field(string label,int id,int y,string value) {
            Label(label,24,y+4,285,25,regular);
            IntPtr h=Item("EDIT",value,id,314,y,166,27,Tab|0x80,regular);
            SendMessageW(h,0xC5,(IntPtr)26,IntPtr.Zero);
        }
        void Combo(int id,int x,int y,int w,List<string> items,int index) {
            var c=Item("COMBOBOX","",id,x,y,w,208,Tab|0x200003,bold);
            foreach(string item in items)SendString(c,323,IntPtr.Zero,item);
            SendMessageW(c,334,(IntPtr)index,IntPtr.Zero);
        }
        string Value(int id) {
            var a=new StringBuilder(80);GetWindowTextW(controls[id],a,a.Capacity);return a.ToString().Trim();
        }
        double Number(int id) {
            double x;string val=Value(id).Replace(',','.');
            if(!Double.TryParse(val,NumberStyles.Float,CultureInfo.InvariantCulture,out x)||Double.IsNaN(x)||Double.IsInfinity(x)){
                SetFocus(controls[id]);throw new ArgumentException("Введите числовое значение в миллиметрах.");
            }
            return x;
        }
        void Initialize() {
            bool preview=res!=null;
            SetWindowTextW(win,Title+(preview?" — Выбор областей":" — Параметры"));
            int width=preview?826:504,height=preview?620:514;
            var mi=new MonitorInfo();mi.Size=Marshal.SizeOf(typeof(MonitorInfo));
            if(!GetMonitorInfoW(MonitorFromWindow(win,2),ref mi))throw new InvalidOperationException("Не определены границы экрана.");
            Rect limit=mi.Work;
            dpi=Math.Max(.7,Math.Min(GetDpiForWindow(win)/96.0,Math.Min((limit.R-limit.L-30.0)/width,(limit.B-limit.T-60.0)/height)));
            Rect wr,cr;GetWindowRect(win,out wr);GetClientRect(win,out cr);
            int w=Px(width)+wr.R-wr.L-cr.R,h=Px(height)+wr.B-wr.T-cr.B;
            SetWindowPos(win,IntPtr.Zero,(limit.L+limit.R-w)/2,(limit.T+limit.B-h)/2,w,h,0x14);
            regular=Font(15,false);bold=Font(15,true);small=Font(13,false);heading=Font(21,true);
            if(!preview) {
                Label("Границы остатка",24,16,450,31,heading);
                Label(ctx.Name,24,51,456,25,bold);
                Label("Источник IPW",24,86,170,21,regular);
                Combo(10,24,110,456,ctx.Sources,cfg.Source);
                Label("Проверьте актуальность IPW. Если тел несколько, нужное можно заранее переименовать в Part Navigator.",24,141,456,36,small);
                Label("Проекция вдоль +Z",24,181,205,25,regular);
                Combo(11,248,178,232,new List<string>{"MCS операции","Текущая WCS"},cfg.Wcs?1:0);
                Field("Порог остатка, мм",12,217,F(cfg.Threshold));
                Field("Расширение наружу, мм",13,254,F(cfg.Margin));
                Field("Шаг сетки XY, мм",14,291,F(cfg.Step));
                Field("Минимальная площадь, мм²",15,328,F(cfg.Minimum));
                Field("Высота контура Z, мм",16,365,cfg.Level.HasValue?F(cfg.Level.Value):"");
                Label("Пустое поле Z — верх детали. Для фиксированной оси фрезы.\r\nМелкие участки могут потеряться при большом шаге сетки.",24,401,456,45,small);
                Button("Отмена",20,24,459,112,false);Button("Рассчитать",1,316,459,164,true);
            } else {
                Label("Выбор областей",22,15,310,32,heading);
                Label(res.Basis.Label+"   ·   Z = "+F(res.Z)+" мм   ·   шаг "+F(res.Grid.H)+" мм",358,23,455,25,bold);
                Label(ctx.Name+"    /    "+ctx.Sources[cfg.Source],23,54,784,22,small);
                cx=(res.Grid.W-1)*.5;cy=(res.Grid.D-1)*.5;
                canvas=Item("STATIC","",40,22,85,782,378,0x10D,regular);
                Label("Голубой — остаток. Оранжевая граница — выбрано. Щелчок меняет выбор, колесо приближает.",22,472,782,26,small);
                Item("STATIC","",41,22,501,782,26,0x80,bold);
                Button("Все",31,22,532,86,false);Button("Снять все",32,116,532,106,false);
                Button("Весь вид",33,230,532,102,false);
                Button("Назад",34,414,532,96,false);Button("Отмена",20,518,532,100,false);
                Button("Создать кривые",1,626,532,178,true);
                Label("Соседние области объединяются при перекрытии запаса. Внутренние петли сохраняются.",22,578,782,30,small);
                UpdateSelection();
            }
        }

        void UpdateSelection() {
            int n=res.SelectedCount,k=res.Segments;
            SetWindowTextW(controls[41],"Выбрано "+n+" из "+res.Areas.Count+"    ·    контуров "+res.SelectedLoops+
                "    ·    отрезков "+k+(k>25000?"   (лимит 25 000)":""));
            EnableWindow(controls[1],n>0 && k<=25000);
            InvalidateRect(canvas,IntPtr.Zero,false);
        }
        IntPtr Receive(IntPtr h,uint msg,IntPtr wp,IntPtr lp) {
            try {
                if(msg==272){win=h;Initialize();return (IntPtr)1;}
                if(msg==16){EndDialog(h,IntPtr.Zero);return (IntPtr)1;}
                if(msg==43 && res!=null && wp.ToInt64()==40){
                    var item=(DrawItem)Marshal.PtrToStructure(lp,typeof(DrawItem));
                    Draw(item);return (IntPtr)1;
                }
                if(msg==522 && res!=null) {
                    int wheel=(short)((wp.ToInt64()>>16)&65535);
                    Mouse(wheel);return (IntPtr)1;
                }
                if(msg!=WM_COMMAND)return IntPtr.Zero;
                int id=(int)(wp.ToInt64()&65535);
                if(id==20 || id==2)EndDialog(h,IntPtr.Zero);
                else if(id==34)EndDialog(h,(IntPtr)2);
                else if(id==1){
                    if(res==null){
                        try{
                            cfg.Source=SendMessageW(controls[10],327,IntPtr.Zero,IntPtr.Zero).ToInt32();
                            cfg.Wcs=SendMessageW(controls[11],327,IntPtr.Zero,IntPtr.Zero).ToInt32()==1;
                            cfg.Threshold=Number(12);cfg.Margin=Number(13);cfg.Step=Number(14);cfg.Minimum=Number(15);
                            cfg.Level=Value(16).Length>0?(double?)Number(16):null;cfg.Check();
                            if(cfg.Source<0 || cfg.Source>=ctx.Sources.Count)throw new ArgumentException("Выберите источник IPW.");
                        }catch(ArgumentException ex){Info(h,"Параметры",ex.Message,true);return (IntPtr)1;}
                    }else if(res.SelectedCount==0 || res.Segments>25000)return (IntPtr)1;
                    EndDialog(h,(IntPtr)1);
                }else if(res!=null){
                    if(id==31 || id==32){res.SelectAll(id==31);UpdateSelection();}
                    else if(id==33){zoom=1;cx=(res.Grid.W-1)*.5;cy=(res.Grid.D-1)*.5;UpdateSelection();}
                    else if(id==40 && (wp.ToInt64()>>16)==0) Mouse(0);
                }
                return (IntPtr)1;
            } catch(Exception e) {
                error=e;EndDialog(h,IntPtr.Zero);return (IntPtr)1;
            }
        }
        double Magnification() {
            return Math.Min((pw-16.0)/res.Grid.W,(ph-16.0)/res.Grid.D)*zoom;
        }
        void Mouse(int wheel) {
            if(pw<=16||ph<=16)return;
            WinPoint pt;if(!GetCursorPos(out pt)||!ScreenToClient(canvas,ref pt))return;
            if(pt.X<0||pt.Y<0||pt.X>=pw||pt.Y>=ph)return;
            var g=res.Grid;double s=Magnification();
            double x=(pt.X-pw*.5)/s+cx,y=(ph*.5-pt.Y)/s+cy;
            if(wheel!=0) {
                zoom=Math.Max(1,Math.Min(128,zoom*(wheel>0?1.42:1/1.42)));
                double k=Magnification();
                cx=zoom==1?(g.W-1)*.5:Math.Min(g.W-1,Math.Max(0,x-(pt.X-pw*.5)/k));
                cy=zoom==1?(g.D-1)*.5:Math.Min(g.D-1,Math.Max(0,y-(ph*.5-pt.Y)/k));
                InvalidateRect(canvas,IntPtr.Zero,false);return;
            }
            int ix=(int)Math.Round(x),iy=(int)Math.Round(y),r=Math.Min(80,(int)Math.Ceiling(5/s));
            int target=0;double best=double.MaxValue;
            for(int j=Math.Max(0,iy-r);j<=Math.Min(g.D-1,iy+r);j++)
                for(int i=Math.Max(0,ix-r);i<=Math.Min(g.W-1,ix+r);i++){
                    int a=g.Id[j*g.W+i];if(a==0)continue;
                    double d=(i-x)*(i-x)+(j-y)*(j-y);
                    if(d<best){best=d;target=a;}
                }
            if(target!=0){Region area=res.Areas[target-1];area.Selected=!area.Selected;UpdateSelection();}
        }
        void Draw(DrawItem item) {
            pw=item.Area.R-item.Area.L;ph=item.Area.B-item.Area.T;
            if(pw<=16||ph<=16)return;
            if(frame==null||frame.Length!=pw*ph)frame=new int[pw*ph];
            var g=res.Grid;
            double s=Magnification(),dx=(pw*.5-cx*s),dy=(ph*.5+cy*s);
            int[] col=new int[pw];
            for(int i=0;i<pw;i++)col[i]=(int)Math.Round((i-dx)/s);
            for(int j=0;j<ph;j++) {
                int y=(int)Math.Round((dy-j)/s);
                for(int i=0;i<pw;i++) {
                    int x=col[i],rgb=0x142332;
                    if(x>=0&&x<g.W&&y>=0&&y<g.D) {
                        int k=y*g.W+x,id=g.Id[k];
                        int shade=g.Shade[k];
                        if(shade>0)rgb=0x24303D+(shade/2)*0x010101;
                        if(id>0) {
                            bool selected=res.Areas[id-1].Selected;
                            rgb=g.Raw[k]?(selected?0x31CDE9:0x2486A7):(selected?0x786346:0x315569);
                        }
                    }
                    frame[j*pw+i]=rgb;
                }
            }
            var info=new Bmi();info.Size=40;info.W=pw;info.H=-ph;info.Planes=1;info.Bits=32;
            SetDIBitsToDevice(item.Dc,0,0,(uint)pw,(uint)ph,0,0,0,(uint)ph,frame,ref info,0);
            foreach(bool selected in new[]{false,true}) {
                IntPtr pen=CreatePen(0,selected?Math.Max(2,Px(2)):1,selected?0x0036ADFFu:0x00E8C083u);
                IntPtr old=SelectObject(item.Dc,pen);
                try {
                    foreach(Region region in res.Areas)if(region.Selected==selected)foreach(Loop l in region.Loops) {
                        var draw=new WinPoint[l.Points.Length+1];
                        for(int k=0;k<l.Points.Length;k++) {
                            draw[k].X=(int)Math.Round(dx+s*l.Points[k].X);
                            draw[k].Y=(int)Math.Round(dy-s*l.Points[k].Y);
                        }
                        draw[draw.Length-1]=draw[0];Polyline(item.Dc,draw,draw.Length);
                    }
                } finally {SelectObject(item.Dc,old);DeleteObject(pen);}
            }
        }

        [StructLayout(LayoutKind.Sequential)]struct Rect {internal int L,T,R,B;}
        [StructLayout(LayoutKind.Sequential)]struct WinPoint {internal int X,Y;}
        [StructLayout(LayoutKind.Sequential)]struct MonitorInfo {internal int Size;internal Rect All,Work;internal uint Flags;}
        [StructLayout(LayoutKind.Sequential)]struct DrawItem {
            internal uint Type,Id,Index,Action,State;internal IntPtr Window,Dc;internal Rect Area;internal IntPtr Data;
        }
        [StructLayout(LayoutKind.Sequential)]struct Bmi {
            internal uint Size;internal int W,H;internal ushort Planes,Bits;
            internal uint Compression,Bytes;internal int X,Y;internal uint Used,Important;
        }
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]delegate IntPtr Proc(IntPtr hwnd,uint message,IntPtr wparam,IntPtr lparam);
        const string User="user32.dll",Gdi="gdi32.dll";
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]static extern IntPtr GetModuleHandleW(string name);
        [DllImport(User,ExactSpelling=true,SetLastError=true)]static extern IntPtr DialogBoxIndirectParamW(IntPtr instance,IntPtr template,IntPtr parent,Proc callback,IntPtr start);
        [DllImport(User)]static extern bool EndDialog(IntPtr dlg,IntPtr code);
        [DllImport(User,CharSet=CharSet.Unicode,ExactSpelling=true)]static extern int MessageBoxW(IntPtr owner,string text,string title,uint flags);
        [DllImport(User,CharSet=CharSet.Unicode,ExactSpelling=true)]static extern bool SetWindowTextW(IntPtr h,string s);
        [DllImport(User,CharSet=CharSet.Unicode,ExactSpelling=true)]static extern int GetWindowTextW(IntPtr h,StringBuilder s,int n);
        [DllImport(User,CharSet=CharSet.Unicode,ExactSpelling=true)]static extern IntPtr CreateWindowExW(uint ex,string cls,string text,uint style,int x,int y,int w,int h,IntPtr parent,IntPtr id,IntPtr inst,IntPtr data);
        [DllImport(User,ExactSpelling=true)]static extern IntPtr SendMessageW(IntPtr h,uint m,IntPtr w,IntPtr l);
        [DllImport(User,CharSet=CharSet.Unicode,EntryPoint="SendMessageW",ExactSpelling=true)]static extern IntPtr SendString(IntPtr h,uint m,IntPtr w,string s);
        [DllImport(User)]static extern bool GetWindowRect(IntPtr h,out Rect r);
        [DllImport(User)]static extern bool GetClientRect(IntPtr h,out Rect r);
        [DllImport(User)]static extern bool SetWindowPos(IntPtr h,IntPtr z,int x,int y,int w,int height,uint flags);
        [DllImport(User)]static extern IntPtr SetFocus(IntPtr h);
        [DllImport(User)]static extern bool EnableWindow(IntPtr h,bool enabled);
        [DllImport(User)]static extern uint GetDpiForWindow(IntPtr h);
        [DllImport(User)]static extern IntPtr MonitorFromWindow(IntPtr h,uint flags);
        [DllImport(User,ExactSpelling=true)]static extern bool GetMonitorInfoW(IntPtr mon,ref MonitorInfo info);
        [DllImport(User)]static extern bool InvalidateRect(IntPtr h,IntPtr area,bool erase);
        [DllImport(User)]static extern bool GetCursorPos(out WinPoint p);
        [DllImport(User)]static extern bool ScreenToClient(IntPtr h,ref WinPoint p);
        [DllImport(Gdi,CharSet=CharSet.Unicode,ExactSpelling=true)]static extern IntPtr CreateFontW(int height,int width,int angle,int orientation,int weight,uint italic,uint underline,uint strike,uint charset,uint precision,uint clip,uint quality,uint pitch,string name);
        [DllImport(Gdi)]static extern bool DeleteObject(IntPtr h);
        [DllImport(Gdi)]static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
        [DllImport(Gdi)]static extern IntPtr CreatePen(int style,int width,uint color);
        [DllImport(Gdi)]static extern bool Polyline(IntPtr dc,[In] WinPoint[] points,int n);
        [DllImport(Gdi)]static extern int SetDIBitsToDevice(IntPtr dc,int x,int y,uint w,uint h,int sx,int sy,uint start,uint lines,[In]int[] bits,ref Bmi info,uint mode);
    }
}
