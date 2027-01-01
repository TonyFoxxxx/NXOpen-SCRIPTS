// Экспорт DXF
// SCRIPT_VERSION: V1.23
// Рабочий файл: NX_Export_Current_View_To_DXF.cs
// Siemens NX / Designcenter • Windows • Alt+F8
// Рёбра плоской грани, выбранные кривые или проекция модели. Масштаб 1:1.
// Подготовка в основном потоке NX, штатный перевод DXF в фоне.
// Диалоги и диагностика в памяти. Модель не сохраняется.
// Для контрольных точек в штатном syslog добавьте #define DXF_TRACE первой строкой.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using NXOpen;
using NXOpen.Drawings;
using NXOpen.UF;
using NXOpen.Preferences;

public class NX_Export_Current_View_To_DXF
{
    private const string SCRIPT_VERSION = "V1.23";
    private static readonly string Title = "Экспорт DXF — " + SCRIPT_VERSION + " — "
        + Encoding.UTF8.GetString(Convert.FromBase64String("YnkgQFRvbnlfRm94eHggKFRHKQ=="));
    private enum ExportMode { Cancel, VisibleEdges, OuterContour, SelectedCurves, FaceOuter, FaceAll }
    private static bool IsFaceMode(ExportMode mode){return mode==ExportMode.FaceOuter||mode==ExportMode.FaceAll;}
    private static bool IsCurveProjection(ExportMode mode){return mode==ExportMode.SelectedCurves||IsFaceMode(mode);}
    private static string diagnosticRun = "";
    private static int diagnosticSequence;
    private static bool diagnosticWriteFailed;

    [System.Diagnostics.Conditional("DXF_TRACE")]
    private static void TraceStep(string step)
    {
        // Только штатный syslog открытого сеанса NX. Никаких File/Open/Append.
        // Ошибка диагностики не должна прерывать восстановление модели в finally.
        try
        {
            diagnosticSequence++;
            Session.GetSession().LogFile.WriteLine("[DXF " + SCRIPT_VERSION + " DIAG " + diagnosticRun + "] "
                + diagnosticSequence.ToString("D6", CultureInfo.InvariantCulture) + " "
                + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)
                + " " + step);
        }
        catch (Exception) { diagnosticWriteFailed = true; }
    }

    public static void Main(string[] args)
    {
        using (Neo.BeginRun()) Run();
    }

    private static void Run()
    {
        Session session = Session.GetSession();
        UI ui = UI.GetUI();
        Neo.Unavailable = null;
        diagnosticRun = Guid.NewGuid().ToString("N").Substring(0, 8);
        diagnosticSequence = 0;
        diagnosticWriteFailed = false;
        TraceStep("MAIN ENTER");

        try
        {
            // Снимок выделения ДО любых диалогов: окно ввода или выбор режима
            // могут снять подсветку, но экспорт должен использовать исходный выбор.
            NXObject[] selectedCurves = GetPreselectedCurves(ui);
            string[] previousCleanupWarnings = BackgroundLogCleanup.TakeWarnings();
            if (previousCleanupWarnings.Length > 0)
                ShowReport(ui, "Сообщение предыдущего экспорта", String.Join("\n\n", previousCleanupWarnings), false);
            if (diagnosticWriteFailed)
                throw new InvalidOperationException("Не удалось записать контрольную точку "
                    + "в системный журнал NX. Диагностический экспорт не начат.");
            TraceStep("BEGIN C001 session.Parts.Display");
            Part part = session.Parts.Display;
            TraceStep("END C001 session.Parts.Display");
            if (part == null || session.Parts.Work == null)
                throw new InvalidOperationException("Сначала откройте проект NX.");

            TraceStep("BEGIN C002 part.FullPath");
            string projectPath = part.FullPath;
            TraceStep("END C002 part.FullPath");
            if (String.IsNullOrEmpty(projectPath) || !Path.IsPathRooted(projectPath)
                || !File.Exists(projectPath))
                throw new InvalidOperationException(
                    "Сначала сохраните проект как файл .prt.\n"
                    + "Для экспорта нужна существующая папка проекта.");

            string projectDirectory = Path.GetDirectoryName(projectPath);
            if (String.IsNullOrEmpty(projectDirectory) || !Directory.Exists(projectDirectory))
                throw new InvalidOperationException("Не удалось определить папку проекта.");

            TraceStep("BEGIN C003 part.Views.WorkView");
            ModelingView currentView = part.Views.WorkView as ModelingView;
            TraceStep("END C003 part.Views.WorkView");
            if (currentView == null)
                throw new InvalidOperationException(
                    "Перейдите к виду 3D-модели и запустите скрипт снова.");

            ExportChoices choices = AskChoices(session, part, currentView, projectDirectory,
                Path.GetFileNameWithoutExtension(projectPath), selectedCurves);
            if (choices == null) return;
            Neo.Suspend();
            string outputPath = choices.Path;
            TraceStep("BEGIN FindSettingsFile");
            string settingsPath = FindSettingsFile(session);
            TraceStep("END FindSettingsFile");
            TraceStep("BEGIN ExportCurrentView");
            BackgroundLogCleanup background = new BackgroundLogCleanup(outputPath, choices.Format.Acad);
            try
            {
                ExportCurrentView(session, part, currentView, settingsPath, outputPath, choices, ui,
                    background, choices.Curves);
            }
            finally { background.ScriptReturned(); }
            TraceStep("END ExportCurrentView");
        }
        catch (Exception ex)
        {
            TraceStep("MANAGED EXCEPTION " + ex.ToString());
            TraceStep("BEGIN C004 ui.NXMessageBox.Show");
            ShowReport(ui, "Не удалось запустить экспорт", ErrorText(ex), true);
            TraceStep("END C004 ui.NXMessageBox.Show");
        }
        finally { TraceStep("MAIN EXIT"); }
    }

    private static NXObject[] GetPreselectedCurves(UI ui)
    {
        List<NXObject> curves = new List<NXObject>();
        HashSet<Tag> found = new HashSet<Tag>();
        Selection selection = ui.SelectionManager;
        int count = selection.GetNumSelectedObjects();
        for (int i = 0; i < count; i++)
        {
            NXObject obj = selection.GetSelectedTaggedObject(i) as NXObject;
            // Тела, грани, точки и элементы дерева не расширяем в набор рёбер.
            if ((obj is Edge || obj is Curve) && found.Add(obj.Tag)) curves.Add(obj);
        }
        return curves.ToArray();
    }

    private sealed class DxfFormat
    {
        internal string Key, Acad, Label;
        internal DxfdwgCreator.AutoCADRevisionOptions Revision;
        internal static List<DxfFormat> Available()
        {
            string[] keys = { "R12", "R13", "R14", "R2000", "R2004", "R2005", "R2007", "R2010", "R2013", "R2018" };
            string[] codes = { "AC1009", "AC1012", "AC1014", "AC1015", "AC1018", "AC1018", "AC1021", "AC1024", "AC1027", "AC1032" };
            List<DxfFormat> list = new List<DxfFormat>();
            var seen = new HashSet<string>();
            for (int i = 0; i < keys.Length; i++)
            {
                if (!Enum.IsDefined(typeof(DxfdwgCreator.AutoCADRevisionOptions), keys[i]) || !seen.Add(codes[i])) continue;
                list.Add(new DxfFormat { Key = keys[i], Acad = codes[i],
                    Label = (i < 3 ? keys[i] : codes[i] == "AC1018" ? "2004 / 2005" : keys[i].Substring(1))
                        + "  ·  " + codes[i],
                    Revision = (DxfdwgCreator.AutoCADRevisionOptions)Enum.Parse(typeof(DxfdwgCreator.AutoCADRevisionOptions), keys[i]) });
            }
            if (list.Count == 0) throw new InvalidOperationException("Переводчик NX не предлагает доступных редакций DXF.");
            return list;
        }
    }

    private sealed class ExportChoices
    {
        internal ExportMode Mode = ExportMode.VisibleEdges;
        internal Face PlaneFace;
        internal Matrix3x3 Orientation;
        internal DisplayableObject[] SceneObjects;
        internal NXObject[] Curves;
        internal DxfFormat Format;
        internal string Path;
    }

    // The browser only sees session-local integers. In NX every accepted ID is resolved
    // against the same displayed PRT and the same component occurrence before export.
    private sealed class LiveModel
    {
        private readonly Session session; private readonly UFSession uf; private readonly Part part;
        private readonly ModelingView view; private readonly string directory,project;
        private readonly List<DxfFormat> formats; private readonly NXObject[] initial;
        private readonly List<NXObject> objects=new List<NXObject>{null}, roots=new List<NXObject>();
        private readonly Dictionary<Tag,int> numbers=new Dictionary<Tag,int>();
        private readonly HashSet<Tag> rootTags=new HashSet<Tag>();
        private string replacePath; private bool started,loaded; private int next;
        // NX identifies the peripheral loop on the chosen face. A projected body silhouette
        // would include unrelated material behind that face, especially for a pocket floor.
        private sealed class FaceEdges
        {
            internal readonly List<NXObject> All=new List<NXObject>(), Outer=new List<NXObject>();
        }
        [DllImport("libufun.dll",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        private static extern int UF_MODL_ask_face_loops(Tag face,out IntPtr loops);
        [DllImport("libufun.dll",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        private static extern int UF_MODL_ask_loop_list_count(IntPtr loops,out int count);
        [DllImport("libufun.dll",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        private static extern int UF_MODL_ask_loop_list_item(IntPtr loops,int i,out int type,out IntPtr edges);
        [DllImport("libufun.dll",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        private static extern int UF_MODL_ask_list_count(IntPtr edges,out int count);
        [DllImport("libufun.dll",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        private static extern int UF_MODL_ask_list_item(IntPtr edges,int i,out Tag edge);
        [DllImport("libufun.dll",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        private static extern int UF_MODL_delete_loop_list(ref IntPtr loops);
        private static void CheckLoop(int code){if(code!=0)throw NXException.Create(code);}
        private static FaceEdges BoundaryOf(Face face)
        {
            if(face==null||face.SolidFaceType!=Face.FaceType.Planar)
                throw new InvalidOperationException("Выберите плоскую грань в NX.");
            Face proto=(Face)Proto(face);
            var set=new FaceEdges();
            var byTag=new Dictionary<Tag,NXObject>();
            foreach(Edge edge in proto.GetEdges()){
                if(byTag.ContainsKey(edge.Tag)||edge.GetLength()<=0)continue;
                NXObject instance=Instance(face,edge);
                if(!(instance is Edge))throw new InvalidOperationException("NX не нашёл ребро выбранной грани.");
                byTag.Add(edge.Tag,instance);set.All.Add(instance);
            }
            if(set.All.Count==0)throw new InvalidOperationException("У грани нет рёбер для экспорта.");
            IntPtr loops=IntPtr.Zero;
            var seen=new HashSet<Tag>();
            try{
                CheckLoop(UF_MODL_ask_face_loops(proto.Tag,out loops));
                if(loops!=IntPtr.Zero){
                    int n;CheckLoop(UF_MODL_ask_loop_list_count(loops,out n));
                    for(int i=0;i<n;i++){
                        int type;IntPtr list;
                        CheckLoop(UF_MODL_ask_loop_list_item(loops,i,out type,out list));
                        if(type!=1||list==IntPtr.Zero)continue; // Peripheral=1, hole=2, other=3.
                        int count;CheckLoop(UF_MODL_ask_list_count(list,out count));
                        for(int j=0;j<count;j++){
                            Tag t;CheckLoop(UF_MODL_ask_list_item(list,j,out t));
                            if(!seen.Add(t))continue;
                            NXObject edge;
                            if(!byTag.TryGetValue(t,out edge))
                                throw new InvalidOperationException("Не удалось сопоставить внешний контур с рёбрами грани.");
                            set.Outer.Add(edge);
                        }
                    }
                }
            }finally{
                // Lists returned by ask_loop_list_item are borrowed from this single allocation.
                if(loops!=IntPtr.Zero)CheckLoop(UF_MODL_delete_loop_list(ref loops));
            }
            return set;
        }

        private int confirmedFace;
        private Matrix3x3 confirmedView;
        private FaceEdges confirmedEdges;
        private string ConfirmFace(Face face,int id)
        {
            var edges=BoundaryOf(face);
            var matrix=FaceView(uf,face,view.Matrix);
            string reply="{\"id\":"+Num(id)+",\"matrix\":"+Mat(matrix)+",\"perimeter\":"+IdList(edges.Outer,true)
                +",\"allEdges\":"+IdList(edges.All,true)+"}";
            // Commit only after the entire selection has been mapped to the preview.
            confirmedFace=id;confirmedView=matrix;confirmedEdges=edges;
            return reply;
        }
        private static bool SameEdges(List<NXObject> before,List<NXObject> after)
        {
            if(before.Count!=after.Count)return false;
            var tags=new HashSet<Tag>();foreach(var e in before)tags.Add(e.Tag);
            foreach(var e in after)if(!tags.Remove(e.Tag))return false;
            return tags.Count==0;
        }
        internal ExportChoices Result;
        private static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
        internal LiveModel(Session ss, Part p, ModelingView v,string dir,string name,NXObject[] pre)
        {session=ss;uf=UFSession.GetUFSession();part=p;view=v;directory=dir;project=name;initial=pre;formats=DxfFormat.Available();}
        private static string N(double d){if(Double.IsNaN(d)||Double.IsInfinity(d))throw new InvalidOperationException("NX вернул недопустимую координату.");return d.ToString("R",Inv);}
        private static string Num(int i){return i.ToString(Inv);}
        private static string Vector(double[] v){var b=new StringBuilder();foreach(double d in v){if(b.Length!=0)b.Append(',');b.Append(N(d));}return b.ToString();}
        private static double[] Values(Matrix3x3 m){return new double[]{m.Xx,m.Xy,m.Xz,m.Yx,m.Yy,m.Yz,m.Zx,m.Zy,m.Zz};}
        private static string Mat(Matrix3x3 m){return "["+Vector(Values(m))+"]";}
        private static double[] Parse(string str,int size){
            string[] a=str.Split(',');if(a.Length!=size)throw new FormatException("Неверное число координат.");
            double[] v=new double[size];for(int i=0;i<size;i++){if(!Double.TryParse(a[i],NumberStyles.Float,Inv,out v[i])||Double.IsNaN(v[i])||Double.IsInfinity(v[i]))throw new FormatException("Неверная координата.");}return v;}
        private static Matrix3x3 Camera(string str){
            double[] v=Parse(str,9),x={v[0],v[1],v[2]},y={v[3],v[4],v[5]},z={v[6],v[7],v[8]};
            if(Math.Abs(Dot(x,x)-1)>1e-5||Math.Abs(Dot(y,y)-1)>1e-5||Math.Abs(Dot(z,z)-1)>1e-5||
                Math.Abs(Dot(x,y))+Math.Abs(Dot(y,z))+Math.Abs(Dot(x,z))>1e-5||Dot(Cross(x,y),z)<.99998)throw new FormatException("Ракурс не является правой ортогональной системой.");
            return new Matrix3x3{Xx=v[0],Xy=v[1],Xz=v[2],Yx=v[3],Yy=v[4],Yz=v[5],Zx=v[6],Zy=v[7],Zz=v[8]};}
        private int Id(NXObject o){int n;if(!numbers.TryGetValue(o.Tag,out n)){n=objects.Count;numbers.Add(o.Tag,n);objects.Add(o);}return n;}
        private NXObject Obj(string str){int i;if(!Int32.TryParse(str,out i)||i<1||i>=objects.Count)throw new InvalidOperationException("Объект больше не доступен в окне.");return objects[i];}
        private void Current(){if(session.Parts.Display==null||session.Parts.Display.Tag!=part.Tag||part.Views.WorkView.Tag!=view.Tag)throw new InvalidOperationException("Отображаемая деталь или рабочий вид изменились. Закройте меню и запустите журнал заново.");}
        private void AddRoot(NXObject o){if(o!=null&&rootTags.Add(o.Tag))roots.Add(o);}
        private DisplayableObject[] snapshot;
        private void VisibleMember(NXObject item,List<DisplayableObject> seenObjects,HashSet<Tag> visited){
            var o=item as DisplayableObject;if(o==null||!visited.Add(o.Tag)||o.IsBlanked)return;
            NXOpen.Assemblies.Component comp=o as NXOpen.Assemblies.Component;
            if(comp!=null){
                if(comp.IsSuppressed)return;
                Tag t=Tag.Null;do{uf.Assem.CycleObjsInComp(comp.Tag,ref t);if(t!=Tag.Null)
                    VisibleMember(NXOpen.Utilities.NXObjectManager.Get(t) as NXObject,seenObjects,visited);}while(t!=Tag.Null);
                return;}
            if((o is Body||o is Curve||o is Sketch)&&part.Layers.GetState(o.Layer)==NXOpen.Layer.State.Hidden)return;
            seenObjects.Add(o);
            if(o is Body||o is Curve)AddRoot(o);
            else if(o is Face){Body b=((Face)o).GetBody();if(b!=null&&!b.IsBlanked){AddRoot(b);if(visited.Add(b.Tag))seenObjects.Add(b);}}
            else if(o is Edge){Body b=((Edge)o).GetBody();if(b!=null&&!b.IsBlanked){AddRoot(b);if(visited.Add(b.Tag))seenObjects.Add(b);}}
            else if(o is Sketch){NXObject proto=Proto(o);foreach(NXObject g in ((Sketch)proto).GetAllGeometry())if(g is Curve){var member=Instance(o,g);AddRoot(member);sketches[member.Tag]=(Sketch)o;}}
        }
        private readonly Dictionary<Tag,Sketch> sketches=new Dictionary<Tag,Sketch>();
        private void Discover(){
            var seenObjects=new List<DisplayableObject>();var visited=new HashSet<Tag>();
            // AskVisibleObjects omits geometry outside the view clip rectangle. Fit just for
            // this one read, then restore the original origin, scale and orientation, even on failure.
            var mat=view.Matrix;var orig=view.Origin;var scale=view.Scale;
            DisplayableObject[] onScreen;
            try{view.Fit();onScreen=view.AskVisibleObjects();}finally{view.SetRotationTranslationScale(mat,orig,scale);}
            foreach(var o in onScreen)VisibleMember(o,seenObjects,visited);snapshot=seenObjects.ToArray();
            if(roots.Count==0)throw new InvalidOperationException("В рабочем виде NX нет видимых тел или кривых. Для сборки загрузите точную геометрию компонентов.");}
        private static NXObject Proto(NXObject o){return o.IsOccurrence?(NXObject)o.Prototype:o;}
        private static NXObject Instance(NXObject root,NXObject proto){
            if(!root.IsOccurrence)return proto;
            NXObject r=root.OwningComponent.FindOccurrence(proto);
            if(r==null||!r.IsOccurrence||r.OwningComponent.Tag!=root.OwningComponent.Tag)throw new InvalidOperationException("Не удалось сопоставить геометрию с вхождением компонента.");
            return r;}
        private double[,] Transform(NXObject o){
            if(!o.IsOccurrence)return null;var m=new double[4,4];uf.Assem.AskTransformOfOcc(o.OwningComponent.Tag,m);
            // The component rotation is unit length. Translation is in assembly units.
            // Convert prototype coordinates once, independently of UF's homogeneous storage convention.
            var prototype=Proto(o);double factor=prototype.OwningPart.PartUnits==part.PartUnits?1:(part.PartUnits==BasePart.Units.Inches?1.0/25.4:25.4);
            for(int col=0;col<3;col++){double len=Math.Sqrt(m[0,col]*m[0,col]+m[1,col]*m[1,col]+m[2,col]*m[2,col]);
                if(!(len>1e-12))throw new InvalidOperationException("Вырожденная ориентация компонента.");for(int row=0;row<3;row++)m[row,col]*=factor/len;}
            return m;}
        private static double[] Map(double[,] m,double x,double y,double z){
            if(m==null)return new double[]{x,y,z};
            return new double[]{m[0,0]*x+m[0,1]*y+m[0,2]*z+m[0,3],m[1,0]*x+m[1,1]*y+m[1,2]*z+m[1,3],m[2,0]*x+m[2,1]*y+m[2,2]*z+m[2,3]};}
        private static Point3d LocalPoint(double[,] m,double[] q){
            if(m==null)return new Point3d(q[0],q[1],q[2]);var d=new double[]{q[0]-m[0,3],q[1]-m[1,3],q[2]-m[2,3]};
            double[] c0={m[0,0],m[1,0],m[2,0]},c1={m[0,1],m[1,1],m[2,1]},c2={m[0,2],m[1,2],m[2,2]};return new Point3d(Dot(c0,d)/Dot(c0,c0),Dot(c1,d)/Dot(c1,c1),Dot(c2,d)/Dot(c2,c2));}
        // NX's C API returns a counted C array, not an array of managed FaceFacetData.
        // Some managed UF wrappers marshal only the first entry irrespective of num_faces.
        // Copy the documented counts before freeing NX's single temporary buffer.
        [StructLayout(LayoutKind.Sequential)] private struct NativeFacets{
            internal Tag face;internal byte hasUv;internal int nv,nf;
            internal IntPtr sizes,indices,coords,normals,uv;}
        [DllImport("libufun.dll",ExactSpelling=true,CallingConvention=CallingConvention.Cdecl)]
        private static extern int UF_DISP_get_facet_data(Tag body,out int numFaces,out IntPtr array);
        private void Mesh(StringBuilder b,NXObject root,Body src,double[,] m){
            int count;IntPtr data;int status=UF_DISP_get_facet_data(src.Tag,out count,out data);
            if(status!=0)throw NXException.Create(status);
            try{
                if(count<1||count>1000000||data==IntPtr.Zero)throw new InvalidOperationException("NX не вернул сетку видимого тела.");
                int stride=Marshal.SizeOf(typeof(NativeFacets));
                if(IntPtr.Size!=8||stride!=56)throw new InvalidOperationException("Сетка NX требует 64-разрядного Designcenter.");
                for(int f=0;f<count;f++){
                    NativeFacets d=(NativeFacets)Marshal.PtrToStructure(IntPtr.Add(data,checked(f*stride)),typeof(NativeFacets));
                    if(d.nv<3||d.nv>10000000||d.nf<1||d.nf>10000000||d.coords==IntPtr.Zero||d.sizes==IntPtr.Zero||d.indices==IntPtr.Zero)
                        throw new InvalidOperationException("NX вернул неполные данные грани.");
                    Face face=NXOpen.Utilities.NXObjectManager.Get(d.face) as Face;
                    if(face==null||face.GetBody().Tag!=src.Tag)throw new InvalidOperationException("Грань сетки не принадлежит исходному телу.");
                    var sizes=new int[d.nf];Marshal.Copy(d.sizes,sizes,0,sizes.Length);int total=0;
                    foreach(int n in sizes){if(n<3||n>4)throw new InvalidOperationException("Неизвестный тип фасетки NX.");total=checked(total+n);}
                    var coords=new double[checked(d.nv*3)];var ix=new int[total];Marshal.Copy(d.coords,coords,0,coords.Length);Marshal.Copy(d.indices,ix,0,total);
                    int id=Id(Instance(root,face));if(f!=0)b.Append(',');b.Append("[").Append(id).Append(face.SolidFaceType==Face.FaceType.Planar?",1,[":",0,[");
                    for(int i=0;i<d.nv;i++){if(i!=0)b.Append(',');b.Append(Vector(Map(m,coords[3*i],coords[3*i+1],coords[3*i+2])));}
                    b.Append("],[");int k=0,nt=0;foreach(int n in sizes){
                        for(int v=0;v<n;v++)if(ix[k+v]<0||ix[k+v]>=d.nv)throw new InvalidOperationException("Неверный индекс вершины NX.");
                        for(int t=1;t+1<n;t++){if(nt++!=0)b.Append(',');b.Append(ix[k]).Append(',').Append(ix[k+t]).Append(',').Append(ix[k+t+1]);}k+=n;}
                    b.Append("]]");}
            }finally{uf.Disp.FreeTempFacetData();}}
        private double[] Eval(IntPtr ev,double u){double[] p=new double[3];uf.Eval.Evaluate(ev,0,u,p,new double[3]);return p;}
        private static double LineError(double[] p,double[] a,double[] b){
            double[] t={b[0]-a[0],b[1]-a[1],b[2]-a[2]},d={p[0]-a[0],p[1]-a[1],p[2]-a[2]};double l=Dot(t,t),s=l>0?Math.Max(0,Math.Min(1,Dot(t,d)/l)):0;
            for(int i=0;i<3;i++)d[i]-=s*t[i];return Dot(d,d);}
        private void Stroke(IntPtr ev,double a,double[] pa,double z,double[] pz,int depth,double tol,List<double[]> pts){
            double mid=(a+z)*.5;double[] pm=Eval(ev,mid);
            if(depth<11&&(LineError(pm,pa,pz)>tol||LineError(Eval(ev,(a+mid)*.5),pa,pz)>tol||LineError(Eval(ev,(mid+z)*.5),pa,pz)>tol)){
                Stroke(ev,a,pa,mid,pm,depth+1,tol,pts);Stroke(ev,mid,pm,z,pz,depth+1,tol,pts);}
            else pts.Add(pz);}
        private void Poly(StringBuilder b,NXObject o,double[,] m,double tol){
            NXObject src=Proto(o);IntPtr ev=IntPtr.Zero;uf.Eval.Initialize2(src.Tag,out ev);
            try{double[] lim=new double[2];uf.Eval.AskLimits(ev,lim);var pts=new List<double[]>();double[] p=Eval(ev,lim[0]);pts.Add(p);
                for(int j=0;j<4;j++){double a=lim[0]+(lim[1]-lim[0])*j/4,z=lim[0]+(lim[1]-lim[0])*(j+1)/4;double[] q=Eval(ev,z);Stroke(ev,a,p,z,q,0,tol*tol,pts);p=q;}
                b.Append('[').Append(Id(o)).Append(",[");for(int i=0;i<pts.Count;i++){if(i!=0)b.Append(',');double[] v=pts[i];b.Append(Vector(Map(m,v[0],v[1],v[2])));}b.Append(o is Edge?"],1]":"],0]");
            }finally{if(ev!=IntPtr.Zero)uf.Eval.Free(ev);}}
        private string Chunk(NXObject root){
            var b=new StringBuilder("{\"faces\":[");NXObject src=Proto(root);var m=Transform(root);var box=new double[6];uf.Modl.AskBoundingBox(src.Tag,box);
            double tol=Math.Max(src.OwningPart.PartUnits==BasePart.Units.Inches?.00001:.00025,Math.Max(box[3]-box[0],Math.Max(box[4]-box[1],box[5]-box[2]))*.00012);
            Body body=src as Body;if(body!=null)Mesh(b,root,body,m);b.Append("],\"edges\":[");
            if(body!=null){int n=0;foreach(Edge edge in body.GetEdges()){if(edge.GetLength()<=0)continue;if(n++!=0)b.Append(',');Poly(b,Instance(root,edge),m,tol);}}
            else Poly(b,root,m,tol);return b.Append("]}").ToString();}
        private string IdList(IEnumerable<NXObject> source,bool strict){
            var ids=new List<int>();var seen=new HashSet<int>();foreach(NXObject o in source){
                if(!(o is Curve)&&!(o is Edge))continue;int i;if(!numbers.TryGetValue(o.Tag,out i)){if(strict)throw new InvalidOperationException("Часть набора NX не отображается в этой геометрии. Выберите другое правило или загрузите компонент.");continue;}
                if(seen.Add(i))ids.Add(i);}var a=new List<string>();foreach(int i in ids)a.Add(Num(i));return "["+String.Join(",",a.ToArray())+"]";}
        private string Rule(string[] q){
            NXObject picked=Obj(q[1]);string kind=q[0];if(kind=="single"){if(!(picked is Edge)&&!(picked is Curve))throw new InvalidOperationException("Укажите ребро или самостоятельную кривую.");return "["+Num(Id(picked))+"]";}
            NXObject o=Proto(picked);Part p=(Part)o.OwningPart;var fac=p.ScRuleFactory;var edge=o as Edge;var c=o as ICurve;var face=o as Face;
            var rules=new List<SelectionIntentRule>();ScCollector col=null;
            double gap=p.Preferences.Modeling.DistanceToleranceData,ang=p.Preferences.Modeling.AngleToleranceData;
            try{
                if(kind=="convex"){
                    if(edge==null)throw new InvalidOperationException("Для одинаковой выпуклости укажите ребро тела, а не отдельную кривую.");
                    rules.Add(fac.CreateRuleEdgeMultipleSeedTangent(new[]{edge},ang,true));}
                else if(kind=="connected"||kind=="tangent"){
                    if(c==null)throw new InvalidOperationException("Для этого правила укажите ребро или кривую.");
                    for(int n=0;n<2;n++){bool from=n==0;
                        if(kind=="connected"){if(edge!=null)rules.Add(fac.CreateRuleEdgeChain(edge,null,from));else rules.Add(fac.CreateRuleCurveChain(c,null,from,gap));}
                        else if(edge!=null)rules.Add(fac.CreateRuleEdgeTangent(edge,null,from,ang,false));else rules.Add(fac.CreateRuleCurveTangent(c,null,from,ang,gap));}}
                else if(kind=="feature"){Tag t;uf.Modl.AskObjectFeat(o.Tag,out t);var f=t==Tag.Null?null:NXOpen.Utilities.NXObjectManager.Get(t) as NXOpen.Features.Feature;
                    if(f==null)throw new InvalidOperationException("У этой кривой нет элемента-владельца.");if(edge!=null)rules.Add(fac.CreateRuleEdgeFeature(new[]{f}));else rules.Add(fac.CreateRuleCurveFeature(new[]{f}));}
                else if(kind=="region"){var curves=new List<ICurve>();DisplayableObject regionSeed=face;
                    if(face!=null){foreach(Edge e in face.GetEdges())curves.Add(e);}
                    else{Sketch sketch;if(!sketches.TryGetValue(picked.Tag,out sketch)){Sketch owner=null;foreach(Sketch candidate in p.Sketches){foreach(NXObject g in candidate.GetAllGeometry())if(g.Tag==o.Tag){owner=candidate;break;}if(owner!=null)break;}sketch=owner;}
                        if(sketch==null)throw new InvalidOperationException("Для границы области укажите грань или кривую замкнутого эскиза.");var sk=(Sketch)Proto(sketch);regionSeed=sk;
                        foreach(var g in sk.GetAllGeometry())if(g is ICurve)curves.Add((ICurve)g);}
                    rules.Add(fac.CreateRuleRegionBoundary(regionSeed,curves.ToArray(),LocalPoint(Transform(picked),Parse(q[2],3)),gap));}
                else{if(face==null)throw new InvalidOperationException("Для этого правила щёлкните по грани тела.");
                    if(kind=="face")rules.Add(fac.CreateRuleEdgeFace(new[]{face}));
                    else if(kind=="outer")rules.Add(fac.CreateRuleOuterEdgesOfFaces(new NXObject[]{face}));
                    else if(kind=="rib")rules.Add(fac.CreateRuleRibTopFaceEdges(new NXObject[]{face}));
                    else if(kind=="sheet"&&face.GetBody().IsSheetBody)rules.Add(fac.CreateRuleEdgeSheetBoundary(face.GetBody()));
                    else if(kind=="body")rules.Add(fac.CreateRuleEdgeBody(face.GetBody()));
                    else throw new InvalidOperationException("Это правило не применимо к указанному телу.");}
                col=p.ScCollectors.CreateCollector();col.ReplaceRules(rules.ToArray(),false);
                var result=new List<NXObject>();foreach(NXObject r in col.GetObjects())if(r is Curve||r is Edge)result.Add(Instance(picked,r));
                if(result.Count==0)throw new InvalidOperationException("NX не нашёл кривых по этому правилу. Предыдущий выбор сохранён.");
                return IdList(result,true);
            }finally{try{if(col!=null)col.Destroy();}finally{foreach(var rule in rules)rule.Dispose();}}}
        private static bool SurfaceRule(string rule){return rule=="face"||rule=="outer"||rule=="rib"||rule=="sheet"||rule=="body"||rule=="region";}
        private string PickModelFace(string intent){
            bool plane=intent=="projection";
            if(!plane&&!SurfaceRule(intent))throw new InvalidOperationException("Это правило не использует грань.");
            Point3d cursor;
            Face face=AskModelFace(UI.GetUI(),intent,out cursor);
            if(face==null)return "null";
            Current(); // The picker can run other NX view commands.
            if(plane&&face.SolidFaceType!=Face.FaceType.Planar)throw new InvalidOperationException("Выберите плоскую грань тела или листовой поверхности.");
            int id;if(!numbers.TryGetValue(face.Tag,out id)||!(objects[id] is Face))
                throw new InvalidOperationException("Этой грани нет в показанной модели. Выберите грань загруженного видимого тела или его вхождения.");
            if(!plane)return Rule(new[]{intent,Num(id),Vector(new[]{cursor.X,cursor.Y,cursor.Z})});
            return ConfirmFace(face,id);
        }
        internal string Reply(string op,string data){
            Current();string[] q=data.Split(';');
            if(op=="init"){
                var y=new List<string>();foreach(var f in formats)y.Add("["+Neo.J(f.Label.Split('·')[0].Trim())+","+Neo.J(f.Acad)+"]");
                return "{\"name\":"+Neo.J(project)+",\"file\":"+Neo.J(Path.GetFileName(part.FullPath))+",\"fixedZoom\":"+(session.Preferences.ViewVisualization.MaintainViewOriginWhenZooming?"true":"false")+",\"years\":["+String.Join(",",y.ToArray())+"],\"matrix\":"+Mat(view.Matrix)+"}";}
            if(op=="begin"){if(!started){Discover();started=true;}return Num(roots.Count);}
            if(op=="chunk"){int i=Int32.Parse(data,Inv);if(i!=next||i>=roots.Count)throw new InvalidOperationException("Сцена устарела.");var chunk=Chunk(roots[i]);next++;return chunk;}
            if(op=="end"&&started&&next==roots.Count){loaded=true;return IdList(initial,false);}
            if(!loaded)throw new InvalidOperationException("Дождитесь загрузки геометрии.");
            if(op=="pickFace")return PickModelFace(data);
            if(op=="rule"&&q.Length==3){
                if(Obj(q[1]) is Face)throw new InvalidOperationException("Укажите грань в графическом окне NX.");
                return Rule(q);}
            if(op=="snap"&&q.Length==2){
                Matrix3x3 m=Camera(q[1]);if(q[0]!="0"){
                    Face f=Obj(q[0]) as Face;if(f==null||f.SolidFaceType!=Face.FaceType.Planar)throw new InvalidOperationException("Выберите плоскую грань, а не скругление.");
                if(confirmedFace!=Id(f))throw new InvalidOperationException("Выберите плоскую грань в графическом окне NX.");
                    return Mat(FaceView(uf,f,m));}
                Matrix3x3 original=view.Matrix;var origin=view.Origin;var scale=view.Scale;
                try{view.SetRotationTranslationScale(m,origin,scale);view.SnapToClosestCannedOrientation();return Mat(view.Matrix);}
                finally{view.SetRotationTranslationScale(original,origin,scale);}}
            if(op=="export"&&q.Length==8){
                ExportMode mode=ExportMode.Cancel;
                if(q[0]=="face"&&q[3].Length==0){
                    if(q[1]=="faceOuter")mode=ExportMode.FaceOuter;
                    if(q[1]=="faceAll")mode=ExportMode.FaceAll;
                }else if(q[0]=="view"&&q[2]=="0"&&q[3].Length==0){
                    if(q[1]=="visible")mode=ExportMode.VisibleEdges;
                    if(q[1]=="outer")mode=ExportMode.OuterContour;
                }else if(q[0]=="curves"&&q[2]=="0"&&q[1]=="selected")mode=ExportMode.SelectedCurves;
                if(mode==ExportMode.Cancel)throw new InvalidOperationException("Выберите геометрию и подходящий для неё контур.");
                Face face=null;Matrix3x3 matrix=Camera(q[4]);
                var curves=new List<NXObject>();var seen=new HashSet<Tag>();
                if(IsFaceMode(mode)){
                    face=Obj(q[2]) as Face;
                    if(face==null||confirmedEdges==null||confirmedFace!=Id(face))
                        throw new InvalidOperationException("Подтвердите плоскую грань заново.");
                    var a=Values(confirmedView);var b=Values(matrix);
                    for(int j=0;j<9;j++)if(Math.Abs(a[j]-b[j])>=1e-10)
                        throw new InvalidOperationException("Направление проекции изменилось. Выберите грань заново.");
                    matrix=confirmedView;
                    // Re-read NX topology, never accept client-supplied geometry or fall back to the body.
                    var current=BoundaryOf(face);
                    if(!SameEdges(confirmedEdges.All,current.All)||!SameEdges(confirmedEdges.Outer,current.Outer))
                        throw new InvalidOperationException("Состав рёбер изменился. Выберите грань заново.");
                    curves.AddRange(mode==ExportMode.FaceOuter?current.Outer:current.All);
                    if(curves.Count==0)throw new InvalidOperationException("NX не определил внешний контур этой грани.");
                }else if(mode==ExportMode.SelectedCurves){
                    foreach(string id in q[3].Split(',')){NXObject obj=Obj(id);if(!(obj is Curve)&&!(obj is Edge))throw new InvalidOperationException("Неверный тип кривой.");if(seen.Add(obj.Tag))curves.Add(obj);}
                    if(curves.Count==0)throw new InvalidOperationException("Выберите кривые.");
                }
                int index=Int32.Parse(q[5],Inv);if(index<0||index>=formats.Count)throw new InvalidOperationException("Редакция DXF недоступна.");
                string error;string name=NormalizeFilename(Encoding.UTF8.GetString(Convert.FromBase64String(q[6])),out error);if(name==null)throw new InvalidOperationException(error);
                string target=Path.Combine(directory,name);if(Directory.Exists(target))throw new IOException("С таким именем уже существует папка.");
                if(File.Exists(target)&&(q[7]!="yes"||replacePath!=target)){replacePath=target;return "{\"replace\":"+Neo.J(target)+"}";}
                Result=new ExportChoices{Mode=mode,PlaneFace=face,Orientation=matrix,SceneObjects=IsCurveProjection(mode)?null:snapshot,Curves=curves.ToArray(),Format=formats[index],Path=target};return "{\"accepted\":true}";}
            throw new InvalidOperationException("Неизвестная команда меню.");}
    }
    private static ExportChoices AskChoices(Session session,Part part,ModelingView view,string directory,string projectName,NXObject[] pre)
    {
        var scene=new LiveModel(session,part,view,directory,projectName,pre);
        int answer=Neo.Live(UFSession.GetUFSession().Ui.GetDefaultParent(),scene.Reply);
        return answer==1?scene.Result:null;
    }

    // Put the action first in the narrow NX title bar; the full cue goes to the NX status line.
    private static string[] FaceInstructions(string intent)
    {
        switch(intent){
            case "projection":return new[]{"Выберите грань","Щёлкните плоскую грань детали в окне NX.","В DXF войдут только рёбра этой грани."};
            case "face":return new[]{"Выберите грань","Щёлкните грань детали в окне NX.","В набор войдут все рёбра этой грани."};
            case "outer":return new[]{"Выберите грань","Щёлкните грань детали в окне NX.","В набор войдут только внешние рёбра этой грани."};
            case "rib":return new[]{"Выберите верхнюю грань нервюры","Щёлкните верхнюю грань ребра жёсткости в окне NX.","В набор войдут рёбра верхней грани."};
            case "sheet":return new[]{"Выберите листовую поверхность","Щёлкните грань листового тела в окне NX.","В набор войдут граничные рёбра листового тела."};
            case "body":return new[]{"Выберите грань нужного тела","Щёлкните любую грань этого тела в окне NX.","В набор войдут все рёбра этого тела."};
            case "region":return new[]{"Укажите область на грани","Щёлкните внутри нужной области на грани в NX.","Точка щелчка определяет границу области."};
            default:throw new ArgumentException("Неизвестное правило выбора грани: "+intent);
        }
    }

    private static void CheckFaceInterrupt()
    {
        bool stopped;UFSession.GetUFSession().Abort.AskFlagStatus(out stopped);
        if(stopped)throw new OperationCanceledException("Выбор прерван в NX.");
    }

    private static Face AskModelFace(UI ui,string intent,out Point3d point)
    {
        string[] help=FaceInstructions(intent);
        // Use the NX selection manager directly. SNAP block names depend on installed DLX templates.
        var mask=new[]{new Selection.MaskTriple(UFConstants.UF_solid_type,0,
            intent=="projection"?UFConstants.UF_UI_SEL_FEATURE_PLANAR_FACE:UFConstants.UF_UI_SEL_FEATURE_ANY_FACE)};
        TaggedObject picked;Selection.Response response;
        try{
            CheckFaceInterrupt();
            response=ui.SelectionManager.SelectTaggedObject(help[1]+" "+help[2]+" Esc — отмена.",help[0]+" — "+Title,
                Selection.SelectionScope.AnyInAssembly,Selection.SelectionAction.ClearAndEnableSpecific,
                false,false,mask,out picked,out point);
            CheckFaceInterrupt();
        }catch(NXException e){
            if(e.ErrorCode==66||e.ErrorCode==UFConstants.UF_STD_ERR_USER_ABORT||e.ErrorCode==UFConstants.USER_ABORT)
                throw new OperationCanceledException("Выбор прерван в NX.",e);
            throw;
        }
        if(response==Selection.Response.Cancel||response==Selection.Response.Back||
           (response==Selection.Response.Ok&&picked==null))return null;
        Face face=picked as Face;
        if(face==null||(response!=Selection.Response.ObjectSelected&&response!=Selection.Response.ObjectSelectedByName&&response!=Selection.Response.Ok))
            throw new InvalidOperationException("NX не подтвердил выбор грани: "+response+". "+help[1]);
        if(intent=="region"&&(response!=Selection.Response.ObjectSelected||
            Double.IsNaN(point.X)||Double.IsNaN(point.Y)||Double.IsNaN(point.Z)||
            Double.IsInfinity(point.X)||Double.IsInfinity(point.Y)||Double.IsInfinity(point.Z)))
            throw new InvalidOperationException("Для выбора области нужна точка. "+help[1]);
        return face;
    }

    // Values defined by NX Block UI Styler (CurveCollectorDemo / selection-intent mask).
    [Flags] private enum CurveRuleMask
    {
        Single=1, Connected=2, Tangent=4, FaceEdges=8, BodyEdges=16, SheetEdges=32,
        FeatureCurves=64, RegionBoundary=2048, OuterEdgesOfFaces=8192, RibTopFaceEdges=16384
    }

    private static bool TryUpdateCurveSelection(UI ui, ref NXObject[] selected, out string hint)
    {
        NXObject[] picked = PickCurves(ui);
        if (picked == null || picked.Length == 0)
        {
            hint = picked == null ? "Выбор кривых отменён."
                : "Кривые не выбраны. Повторите выбор: укажите геометрию в NX и нажмите ОК.";
            if (selected != null && selected.Length > 0) hint += " Прежний набор сохранён.";
            return false;
        }
        selected = picked;
        hint = "";
        return true;
    }

    private static NXObject[] ReadPickedCurves(NXOpen.BlockStyler.CurveCollector block)
    {
        // A standalone UI block can own the selection without an associated model collector.
        ScCollector collector = null;
        try { collector = block.GetCollectorObjectOfCurveCollector(); }
        catch (NXException) { /* The block selection is still available through GetSelectedObjects. */ }

        // When NX supplies an evaluated rule, keep all of its members rather than just a seed.
        // An error evaluating a bound collector must not silently degrade to a partial selection.
        TaggedObject[] items = collector == null ? null : collector.GetObjects();
        if (items == null || items.Length == 0) items = block.GetSelectedObjects();
        if (items == null) return new NXObject[0];

        var curves = new List<NXObject>();
        var seen = new HashSet<Tag>();
        foreach (TaggedObject item in items)
        {
            NXObject obj = item as NXObject;
            if (!(obj is Edge || obj is Curve))
                throw new InvalidOperationException("Правило NX вернуло объект, который не является ребром или кривой.");
            if (seen.Add(obj.Tag)) curves.Add(obj); // Preserve assembly occurrence tags and selection order.
        }
        return curves.ToArray();
    }

    private static NXObject[] PickCurves(UI ui)
    {
        Neo.Suspend(); // Pick in the NX model on the UI thread; NX owns highlighting and rule evaluation.
        string title=Title+" — Выбор кривых";
        using(var dialog=ui.CreateSnapDialog(title))
        {
            dialog.AddItem("Label","curveHeading");dialog.AddItem("Label","ruleHelp");dialog.AddItem("Label","ruleConfirm");
            dialog.AddItem("Curve Collector","dxfCurves");
            NXOpen.BlockStyler.CurveCollector block=null;NXObject[] result=null;Exception failure=null;
            dialog.AddInitializeHandler(delegate {
                try{
                    dialog.TopBlock.Label=title;
                    dialog.TopBlock.FindBlock("curveHeading").Label="Выберите кривые или рёбра";
                    dialog.TopBlock.FindBlock("ruleHelp").Label="Выберите правило на верхней панели NX.";
                    dialog.TopBlock.FindBlock("ruleConfirm").Label="Щёлкните нужные объекты на модели и нажмите ОК.";
                    block=(NXOpen.BlockStyler.CurveCollector)dialog.TopBlock.FindBlock("dxfCurves");
                    block.LabelString="Кривые и рёбра на модели";
                    block.Cue="Выберите правило в панели выбора NX. Щёлкните кривую, ребро или грань согласно правилу; завершите выбор кнопкой ОК.";
                    block.EntityType=1|4; // NX EntityType_AllowEdges | EntityType_AllowCurves
                    block.CurveRules=(int)(CurveRuleMask.Single|CurveRuleMask.Connected|CurveRuleMask.Tangent
                        |CurveRuleMask.FeatureCurves|CurveRuleMask.FaceEdges|CurveRuleMask.OuterEdgesOfFaces
                        |CurveRuleMask.RibTopFaceEdges|CurveRuleMask.SheetEdges|CurveRuleMask.BodyEdges|CurveRuleMask.RegionBoundary);
                    block.DefaultCurveRulesAsString="Single Curve";block.SelectModeAsString="Multiple";
                    block.MaximumScopeAsString="Entire Assembly";block.InterpartSelectionAsString="Simple";
                    block.CreateInterpartLink=false;block.StepStatusAsString="Required";
                }catch(Exception ex){failure=ex;}
            });
            dialog.AddOkHandler(delegate {
                if(failure==null)try{result=ReadPickedCurves(block);} // Snapshot while the NX selection block is alive.
                catch(Exception ex){failure=ex;}
                return 0;
            });
            var response=dialog.LaunchInDialogMode(NXOpen.BlockStyler.BlockDialog.DialogMode.Edit);
            if(response==NXOpen.BlockStyler.BlockDialog.DialogResponse.Cancel||response==NXOpen.BlockStyler.BlockDialog.DialogResponse.Back)return null;
            if(failure!=null)throw new InvalidOperationException("Не удалось получить выбор кривых по правилу NX.",failure);
            if(response!=NXOpen.BlockStyler.BlockDialog.DialogResponse.Ok||result==null)
                throw new InvalidOperationException("NX не подтвердил выбор кривых: "+response+".");
            return result;
        }
    }

    private static string ErrorText(Exception ex)
    {
        NXException nx = ex as NXException;
        return (nx == null ? "" : "Код NX: " + nx.ErrorCode.ToString(CultureInfo.InvariantCulture) + "\n") + ex.ToString();
    }

    private static void ShowReport(UI ui, string heading, string text, bool error)
    {
        try { if (Neo.Unavailable != null) throw new InvalidOperationException(Neo.Unavailable); Neo.Report(UFSession.GetUFSession().Ui.GetDefaultParent(), heading, text, error); }
        catch (Exception detail)
        {
            Neo.Suspend();
            ui.NXMessageBox.Show(Title, error ? NXMessageBox.DialogType.Error : NXMessageBox.DialogType.Warning,
                heading + "\n\n" + text + "\n\nНе удалось открыть окно отчёта: " + detail.Message);
        }
    }

    private static double Dot(double[] a, double[] b) { return a[0]*b[0] + a[1]*b[1] + a[2]*b[2]; }
    private static double[] Cross(double[] a, double[] b)
    { return new double[] { a[1]*b[2]-a[2]*b[1], a[2]*b[0]-a[0]*b[2], a[0]*b[1]-a[1]*b[0] }; }
    private static double[] Unit(double[] v)
    {
        double length = Math.Sqrt(Dot(v,v));
        if (!(length > 1e-12) || Double.IsInfinity(length)) throw new InvalidOperationException("Не удалось определить направление выбранной грани.");
        return new double[] { v[0]/length, v[1]/length, v[2]/length };
    }

    private static Matrix3x3 FaceView(UFSession uf, Face face, Matrix3x3 previous)
    {
        // AskFaceProps returns the oriented unit face normal, including reversed solid faces;
        // the occurrence is queried in the displayed assembly's coordinates.
        double[] uv=new double[4],p=new double[3],u=new double[3],v=new double[3],n=new double[3];
        uf.Modl.AskFaceUvMinmax(face.Tag,uv);
        uf.Modl.AskFaceProps(face.Tag,new double[]{(uv[0]+uv[1])*.5,(uv[2]+uv[3])*.5},p,u,v,new double[3],new double[3],n,new double[2]);
        double[] z=Unit(n);double d=Dot(u,z);for(int i=0;i<3;i++)u[i]-=d*z[i];
        if(Dot(u,u)<1e-22)return Frame(previous,z);
        u=Unit(u);v=Unit(Cross(z,u));
        var oldX=new double[]{previous.Xx,previous.Xy,previous.Xz};var oldY=new double[]{previous.Yx,previous.Yy,previous.Yz};
        double best=Double.NegativeInfinity;Matrix3x3 result=new Matrix3x3();
        // Keep the face normal and pick the nearest of four right-handed UV orientations.
        for(int k=0;k<4;k++){double score=Dot(u,oldX)+Dot(v,oldY);
            if(score>best){best=score;result=new Matrix3x3{Xx=u[0],Xy=u[1],Xz=u[2],Yx=v[0],Yy=v[1],Yz=v[2],Zx=z[0],Zy=z[1],Zz=z[2]};}
            var temp=v;v=new double[]{-u[0],-u[1],-u[2]};u=temp;}
        return result;
    }

    private static Matrix3x3 Frame(Matrix3x3 previous, double[] normal)
    {
        double[] z = Unit(normal), oldX = { previous.Xx, previous.Xy, previous.Xz },
            oldY = { previous.Yx, previous.Yy, previous.Yz };
        // Preserve screen horizontal; near an end-on horizontal axis preserve screen vertical.
        double[] x = Math.Abs(Dot(oldX,z)) < 0.97 ? Unit(Cross(Cross(z,oldX),z)) : Unit(Cross(oldY,z));
        double[] y = Unit(Cross(z,x));
        Matrix3x3 m = new Matrix3x3();
        m.Xx=x[0]; m.Xy=x[1]; m.Xz=x[2]; m.Yx=y[0]; m.Yy=y[1]; m.Yz=y[2]; m.Zx=z[0]; m.Zy=z[1]; m.Zz=z[2];
        return m;
    }

    // SmartBook Neo: one NX-owned HWND and one WebView2 document per journal run.
    private sealed class Neo
    {
        internal static string Unavailable;
        private string page,caption,badge,heading,sub,hint,body,footer,reportText,name,html;
        private readonly string key=Guid.NewGuid().ToString("N");
        private int year,answer=2;
        private ExportMode mode;private List<DxfFormat> formats;
        private IntPtr window,container,environment,controller,web;private const string LocalPage="https://dxf.nx.invalid/panel";private string stage="создание окна";private bool closing,ready,leaving;private Exception problem;
        private readonly List<Hook> hooks=new List<Hook>();private WebCallbacks callbacks;
        private const uint Finish=0x8000+123,Drag=Finish+1,Fail=Finish+2,FocusWeb=Finish+3,StartBrowser=Finish+4;
        private bool parked,filtered,resumed;
        private FirstPage quick;private bool domUsable,sizePending,controllerRequested;private string servedKey;
        private void DropFirst(){var old=quick;quick=null;if(old!=null)old.Dispose();}
        private void QuickAction(int action){if(action!=0&&quick!=null&&!leaving&&!done){leaving=true;answer=action;PostMessageW(window,Finish,IntPtr.Zero,IntPtr.Zero);}}
        private Neo(string id,string suffix,string section,string title,string description)
        {page=id;caption=Title+" — "+suffix;badge=section;heading=title;sub=description;}
        private static string E(string s){return (s??"").Replace("&","&amp;").Replace("<","&lt;").Replace(">","&gt;").Replace("\"","&quot;").Replace("'","&#39;");}
        private static string Button(string command,string label,string cls,bool initial)
        {return "<button type='button' data-act='"+command+"' class='"+cls+"'"+(initial?" data-initial":"")+">"+E(label)+"</button>";}
        private const uint DispatchLive=Finish+5;
        private Func<string,string,string> action;private bool liveAccepted,dispatchingLive,nativeFaceActive;
        private readonly Queue<string[]> liveRequests=new Queue<string[]>();
        internal static int Live(IntPtr owner,Func<string,string,string> callback){
            var n=new Neo("live","Экспорт","",Title,"");n.action=callback;return n.Show(owner);}
        internal static string J(string s){
            var b=new StringBuilder("\"");foreach(char c in s??""){
                if(c=='"'||c=='\\')b.Append('\\').Append(c);else if(c<' '||c=='\u2028'||c=='\u2029')b.Append("\\u").Append(((int)c).ToString("x4",CultureInfo.InvariantCulture));else b.Append(c);}
            return b.Append('"').ToString();}
        private string pendingFace;
        private int faceSentAt,startedAt;
        private string LiveReply(Neo p,string[] q){
            string reply;
            try{
                string value=p.action(q[2],q[3]);
                p.liveAccepted=q[2]=="export"&&value=="{\"accepted\":true}";
                reply="{\"value\":"+value+"}";
            }catch(Exception e){
                // NX Stop ends this pick. An ordinary Cancel/Back instead returns a null choice.
                if(q[2]=="pickFace"&&e is OperationCanceledException){answer=2;done=leaving=true;return null;}
                reply="{\"error\":"+J(q[2]=="pickFace"?e.ToString():e.Message)+"}";
            }
            return "reply|"+p.key+"|"+q[1]+"|"+reply;
        }
        private void DeliverLive(DpiContext hostDpi){
            if(liveRequests.Count==0)return;string[] q=liveRequests.Dequeue();Neo p=current;
            if(closing||done||leaving||p==null||p.page!="live"||p.key!=q[0])return;
            bool pick=q[2]=="pickFace";string reply;
            if(pick){
                // Only the originating STA may call NX. Neither the WebView callback nor WndProc is on the stack.
                nativeFaceActive=true;
                try{
                    ParkForNX();
                    if(closing||leaving||done||problem!=null)return;
                    if(ownerWindow!=IntPtr.Zero&&(!IsWindow(ownerWindow)||!IsWindowEnabled(ownerWindow)))
                        throw new InvalidOperationException("Окно NX недоступно для выбора грани.");
                    // NX owns its own DPI policy, which can differ from the WebView host's.
                    using(hostDpi.Original())reply=LiveReply(p,q);
                }finally{nativeFaceActive=false;}
            }else reply=LiveReply(p,q);
            if(closing||done||leaving||problem!=null||current!=p)return;
            if(pick){
                if(!ready||web==IntPtr.Zero||controller==IntPtr.Zero||!IsWindow(window))
                    throw new InvalidOperationException("Не удалось восстановить меню после выбора грани.");
                Present();
                if(closing||done||leaving||problem!=null)return;
                // Bound the time spent waiting for HTML to unlock, never the user's native selection.
                pendingFace=q[1];faceSentAt=Environment.TickCount;
            }
            Send(reply);
        }
        internal static Neo SurfacePage(string note)
        {
            var d=new Neo("surface","Поверхность","ПРОЕКЦИЯ   /   01 ИЗ 02","С какой стороны вывести деталь?",
                "Выберите направление проекции или сразу укажите отдельные кривые.");
            d.hint=note;d.body="<section class='card'><ol class='steps'><li>Нажмите «Выбрать грань в NX».</li><li>В окне NX щёлкните плоскую поверхность детали с нужной стороны.</li></ol><div class='pair'>"
                +Button("face","Выбрать грань в NX","",false)+Button("view","Текущий вид","",false)+Button("curves","По кривым…","",false)+"</div><p class='hint'>DXF будет построен при взгляде прямо на выбранную грань. «Текущий вид» сохраняет ракурс с экрана. «По кривым» — выберите правило на верхней панели NX, укажите геометрию и нажмите ОК; они будут спроецированы по текущему виду.</p></section>";
            d.footer=Button("cancel","Отмена","",false);return d;
        }
        internal static int Surface(IntPtr owner,string note){return SurfacePage(note).Show(owner);}
        private static string Hint(ExportMode v)
        {return v==ExportMode.OuterContour?"Наружные границы видимых тел, без отверстий и внутренних линий.":v==ExportMode.SelectedCurves?
            "Только указанные кривые и рёбра, в том числе разомкнутые.":"Видимые отверстия, уступы и карманы остаются. Скрытые рёбра исключены.";}
        private static string Choice(ExportMode m,string id,int n)
        {return "<button type='button' class='choice' data-mode-id='"+id+"' data-hint='"+E(Hint(m))+"'><span class='tick' aria-hidden='true'>✓</span>"+E(ModeLabel(m))+(n>0?" ("+n+")":"")+"</button>";}
        private static string ModeKey(ExportMode m){return m==ExportMode.OuterContour?"outer":m==ExportMode.SelectedCurves?"selection":"visible";}
        internal static Neo SettingsPage(string source,int count,List<DxfFormat> fs,int idx,ExportMode chosen,string file,string note)
        {
            var d=new Neo("settings","Параметры","ПАРАМЕТРЫ   /   02 ИЗ 02","Что вывести в DXF?","Выберите состав контура, проверьте имя и редакцию DXF. "+source+" · 1:1");
            d.year=idx;d.formats=fs;d.mode=chosen;d.name=file;d.hint=note;
            var b=new StringBuilder("<section class='card'><div class='modes'>");
            b.Append(Choice(ExportMode.VisibleEdges,"visible",0)).Append(Choice(ExportMode.OuterContour,"outer",0));
            b.Append(Choice(ExportMode.SelectedCurves,"selection",count));
            b.Append("</div><p id='modehint' class='hint'></p><div id='curvepick' class='curvepick' data-count='").Append(count).Append("' hidden>")
                .Append(Button("pick",count>0?"Изменить выбор в NX…":"Выбрать кривые в NX…","",false))
                .Append("<span>Выбрано: ").Append(count).Append("</span></div><div class='fields'><label>Введите имя файла<input id='name' maxlength='255' autocomplete='off' spellcheck='false' value='")
                .Append(E(file)).Append("'></label><div><span id='yearlabel'>Редакция DXF</span><button id='year' type='button' data-act='year' aria-label='Редакция DXF' aria-haspopup='listbox' aria-controls='pop' aria-expanded='false'><span id='current'></span><svg class='chev' viewBox='0 0 16 16' fill='none' stroke='currentColor' stroke-width='1.5' aria-hidden='true'><path d='m4 6 4 4 4-4'/></svg></button></div></div><select id='years' hidden aria-hidden='true'>");
            foreach(DxfFormat f in fs)b.Append("<option>").Append(E(f.Label)).Append("</option>");
            d.body=b.Append("</select><p class='hint'>Для старой стойки попробуйте R12. Расширение .dxf добавится автоматически.</p></section>").ToString();
            d.footer=Button("back","Сменить вид","left",false)+Button("cancel","Отмена","",false)+Button("go","Вывести DXF","primary",false);return d;
        }
        internal static int Settings(IntPtr owner,string source,int count,List<DxfFormat> fs,ref int idx,ref ExportMode chosen,ref string file,string note)
        {Neo d=SettingsPage(source,count,fs,idx,chosen,file,note);int result=d.Show(owner);if(result!=2){idx=d.year;chosen=d.mode;file=d.name;}return result;}
        internal static bool Confirm(IntPtr owner,string path)
        {
            var d=new Neo("confirm","Замена файла","ФАЙЛ   /   ПОДТВЕРЖДЕНИЕ","Заменить существующий DXF?","Нажмите «Заменить», чтобы записать DXF поверх этого файла, или «Назад», чтобы изменить имя.");
            d.body="<section class='card'><label for='text'>Файл</label><textarea readonly id='text' style='height:68px;min-height:56px'>"+E(path)+"</textarea></section>";
            d.footer=Button("cancel","Назад","",true)+Button("replace","Заменить","primary",false);return d.Show(owner)==1;
        }
        internal static void Report(IntPtr owner,string title,string message,bool error)
        {
            var d=new Neo("report",error?"Ошибка":"Результат",error?"ЭКСПОРТ   /   ДИАГНОСТИКА":"ЭКСПОРТ   /   РЕЗУЛЬТАТ",title,
                error?"Для передачи ошибки нажмите «Копировать всё». Кнопка «Закрыть» вернёт вас в NX.":"Проверьте сведения о задании и нажмите «Закрыть», чтобы вернуться в NX.");
            d.reportText=Title+"\r\n"+title+"\r\n\r\n"+message;
            d.body="<label for='text' class='eyebrow'>СВЕДЕНИЯ</label><textarea readonly id='text'>"+E(d.reportText)+"</textarea>";
            d.footer=Button("copyreport","Копировать всё","left",false)+Button("done","Закрыть","primary",true);d.Show(owner);
        }
        internal string Render(){return Render(true);}
        private string Render(bool full)
        {
            if(page=="live")return System.Text.RegularExpressions.Regex.Replace(LiveDocument,"@(TITLE|AUTHOR|VERSION|NONCE)@",delegate(System.Text.RegularExpressions.Match m){
                switch(m.Groups[1].Value){case "TITLE":return E(Title);case "VERSION":return E(SCRIPT_VERSION);case "AUTHOR":return E(Title.Substring(Title.LastIndexOf(" — ",StringComparison.Ordinal)+3));default:return key;}});
            var fields=new Dictionary<string,string>{{"TITLE",E(caption)},{"BADGE",E(badge)},{"HEAD",E(heading)},{"SUB",E(sub)},
                {"NOTE",String.IsNullOrEmpty(hint)?"":"<p class='note' role='status'>"+E(hint)+"</p>"},{"BODY",body},{"FOOT",footer},
                {"PAGE",page},{"YEAR",year.ToString(CultureInfo.InvariantCulture)},{"MODE",ModeKey(mode)},{"NONCE",key}};
            // One pass: input containing a marker is never interpreted as another substitution.
            return System.Text.RegularExpressions.Regex.Replace(full?Document:Fragment,"@([A-Z]+)@",delegate(System.Text.RegularExpressions.Match m){return fields[m.Groups[1].Value];});
        }
        // A run owns one controller and document. A page is just data with its own message key.
        [ThreadStatic] private static Lifetime run;
        private sealed class Lifetime : IDisposable
        {
            internal Neo host; internal Lifetime previous;
            public void Dispose(){try{if(host!=null)host.ReleaseHost();}finally{run=previous;}}
        }
        internal static IDisposable BeginRun(){var scope=new Lifetime{previous=run};run=scope;return scope;}
        internal static void Suspend(){if(run!=null&&run.host!=null)run.host.ParkForNX();}
        // A functional first page while Edge starts. Real Win32 buttons retain keyboard and
        // accessibility semantics. Once the HTML frame is ready, the same HWND hosts the published UI.
        private sealed class FirstPage : IDisposable
        {
            internal const int Face=6101,View=6102,Curves=6103,Cancel=6104,Close=6105;
            internal bool Keyboard;
            private readonly Neo host;
            private readonly List<IntPtr> windows=new List<IntPtr>();
            private readonly Dictionary<int,IntPtr> buttons=new Dictionary<int,IntPtr>();
            private readonly List<IntPtr> fonts=new List<IntPtr>();
            private IntPtr caption,badge,heading,sub,step1,step2,hint,brush;
            private int fontDpi;
            internal FirstPage(Neo h){host=h;}
            private static uint Colour(int rgb){return (uint)((rgb>>16)|((rgb&255)<<16)|(rgb&0xff00));}
            private const int Canvas=0xf8f7fb,Dark=0x282532,Muted=0x625c6e,Violet=0x57456f;
            internal static int Action(int id){return id==Face?1:id==View?3:id==Curves?4:id==Cancel||id==Close?2:0;}
            internal void Build(){
                brush=CreateSolidBrush(Colour(Canvas));
                caption=Label(host.current.caption);badge=Label(host.current.badge);heading=Label(host.current.heading);sub=Label(host.current.sub);
                step1=Label("1   Нажмите «Выбрать грань в NX».");step2=Label("2   Щёлкните плоскую поверхность детали с нужной стороны.");
                hint=Label(String.IsNullOrEmpty(host.current.hint)?"«По кривым…» открывает правила выбора NX для текущего вида.":host.current.hint);
                Add(Face,"Выбрать грань в NX");Add(View,"Текущий вид");Add(Curves,"По кривым…");Add(Cancel,"Отмена");Add(Close,"Закрыть окно");
                Layout();SetFocus(host.window);
            }
            private IntPtr Child(string cls,string label,uint style,int id){
                IntPtr w=CreateWindowExW(0,cls,label,style,0,0,1,1,host.window,(IntPtr)id,GetModuleHandleW(null),IntPtr.Zero);
                if(w==IntPtr.Zero)throw new InvalidOperationException("Не удалось показать начальный экран DXF.");
                windows.Add(w);return w;
            }
            private IntPtr Label(string s){return Child("STATIC",s,0x50000080,0);}
            private void Add(int id,string s){buttons.Add(id,Child("BUTTON",s,0x5001000b,id));}
            private void Place(IntPtr w,int x,int y,int width,int height){int d=host.dpi;
                SetWindowPos(w,IntPtr.Zero,Px(x,d),Px(y,d),Math.Max(1,Px(width,d)),Math.Max(1,Px(height,d)),0x14);}
            private IntPtr Font(int size,int weight){
                IntPtr f=CreateFontW(-Px(size,host.dpi),0,0,0,weight,0,0,0,1,0,0,5,0,"Segoe UI");fonts.Add(f);return f;
            }
            private void Fonts(){
                if(fontDpi==host.dpi)return;var old=fonts.ToArray();fonts.Clear();
                IntPtr normal=Font(14,400),small=Font(12,400),strong=Font(12,600),big=Font(26,600);
                foreach(IntPtr w in windows)SendMessageW(w,0x30,w==heading?big:w==badge?strong:w==caption||w==hint?small:normal,IntPtr.Zero);
                foreach(IntPtr f in old)if(f!=IntPtr.Zero)DeleteObject(f);fontDpi=host.dpi;
            }
            internal void Layout(){
                if(!buttons.ContainsKey(Close))return;Fonts();Rect r;GetClientRect(host.window,out r);
                int w=r.W*96/host.dpi,h=r.H*96/host.dpi;
                bool compact=h<395;int x=24,full=Math.Max(30,w-2*x);
                Place(caption,x,14,full-48,23);Place(buttons[Close],w-45,9,30,30);
                Place(badge,x,compact?46:57,full,18);Place(heading,x,compact?66:81,full,37);
                Place(sub,x,compact?100:121,full,42);Place(step1,x+12,170,full-24,25);Place(step2,x+12,200,full-24,36);
                ShowWindow(step1,compact?0:8);ShowWindow(step2,compact?0:8);ShowWindow(hint,compact?0:8);
                int y=compact?151:244,gap=8,bw=Math.Max(20,(full-2*gap)/3);
                Place(buttons[Face],x,y,bw,42);Place(buttons[View],x+bw+gap,y,bw,42);Place(buttons[Curves],x+2*(bw+gap),y,full-2*(bw+gap),42);
                Place(hint,x,y+54,full,44);Place(buttons[Cancel],w-118,h-59,92,37);
                InvalidateRect(host.window,IntPtr.Zero,true);
            }
            internal bool TabPressed(bool back){
                int[] order={Face,View,Curves,Cancel,Close};IntPtr now=GetFocus();int i=Array.FindIndex(order,delegate(int id){return buttons[id]==now;});
                int next=i<0?(back?order.Length-1:0):(i+(back?-1:1)+order.Length)%order.Length;
                Keyboard=true;SetFocus(buttons[order[next]]);InvalidateRect(buttons[order[next]],IntPtr.Zero,false);return true;
            }
            internal int FocusedAction(){IntPtr h=GetFocus();foreach(var e in buttons)if(e.Value==h)return Action(e.Key);return 0;}
            internal IntPtr TextColour(IntPtr dc,IntPtr label){
                SetTextColor(dc,Colour(label==heading?Dark:label==badge?Violet:Muted));SetBkColor(dc,Colour(Canvas));return brush;
            }
            internal bool Erase(IntPtr dc){Rect r;GetClientRect(host.window,out r);FillRect(dc,ref r,brush);return true;}
            internal bool Draw(IntPtr item){
                DrawInfo i=(DrawInfo)Marshal.PtrToStructure(item,typeof(DrawInfo));if(i.type!=4||!buttons.ContainsKey((int)i.id))return false;
                PixelPoint point;Rect onScreen;bool hover=GetCursorPos(out point)&&GetWindowRect(i.child,out onScreen)
                    &&point.X>=onScreen.left&&point.X<onScreen.right&&point.Y>=onScreen.top&&point.Y<onScreen.bottom;
                bool round=i.id==Close,focus=Keyboard&&GetFocus()==i.child,pressed=(i.state&1)!=0;
                int fill=pressed?0xded5ea:hover?0xebe7f5:0xffffff,edge=focus?0x9886af:hover?0xb9a9cf:0xdedbe5;
                FillRect(i.dc,ref i.bounds,brush);
                IntPtr pen=CreatePen(0,Math.Max(1,Px(1,host.dpi)),Colour(edge)),bg=CreateSolidBrush(Colour(fill));
                IntPtr op=SelectObject(i.dc,pen),ob=SelectObject(i.dc,bg);
                try{
                    Rect b=i.bounds;int radius=Px(22,host.dpi);
                    if(round)Ellipse(i.dc,0,0,b.W,b.H);else RoundRect(i.dc,0,0,b.W,b.H,radius,radius);
                    if(round){IntPtr cross=CreatePen(0,Math.Max(1,Px(1,host.dpi)),Colour(hover?Violet:Dark));
                        SelectObject(i.dc,cross);int cx=b.W/2,cy=b.H/2,g=Px(4,host.dpi);
                        MoveToEx(i.dc,cx-g,cy-g,IntPtr.Zero);LineTo(i.dc,cx+g+1,cy+g+1);
                        MoveToEx(i.dc,cx+g,cy-g,IntPtr.Zero);LineTo(i.dc,cx-g-1,cy+g+1);SelectObject(i.dc,pen);DeleteObject(cross);
                    }else{var text=new StringBuilder(80);GetWindowTextW(i.child,text,text.Capacity);
                        SetBkMode(i.dc,1);SetTextColor(i.dc,Colour(hover?Violet:Dark));IntPtr f=SendMessageW(i.child,0x31,IntPtr.Zero,IntPtr.Zero);
                        IntPtr old=SelectObject(i.dc,f);DrawTextW(i.dc,text.ToString(),-1,ref b,0x825);SelectObject(i.dc,old);}
                }finally{SelectObject(i.dc,op);SelectObject(i.dc,ob);DeleteObject(pen);DeleteObject(bg);}
                return true;
            }
            public void Dispose(){
                foreach(IntPtr w in windows)if(IsWindow(w))DestroyWindow(w);windows.Clear();buttons.Clear();
                foreach(IntPtr f in fonts)if(f!=IntPtr.Zero)DeleteObject(f);fonts.Clear();if(brush!=IntPtr.Zero)DeleteObject(brush);brush=IntPtr.Zero;
            }
            [StructLayout(LayoutKind.Sequential)]private struct DrawInfo{internal uint type,id,item,action,state;internal IntPtr child,dc;internal Rect bounds;internal UIntPtr data;}
            [DllImport("gdi32.dll")]private static extern IntPtr CreatePen(int style,int w,uint rgb);
            [DllImport("gdi32.dll")]private static extern IntPtr CreateSolidBrush(uint c);
            [DllImport("gdi32.dll")]private static extern uint SetTextColor(IntPtr dc,uint c);
            [DllImport("gdi32.dll")]private static extern uint SetBkColor(IntPtr dc,uint c);
            [DllImport("gdi32.dll")]private static extern int SetBkMode(IntPtr dc,int mode);
            [DllImport("gdi32.dll")]private static extern bool RoundRect(IntPtr dc,int a,int b,int c,int d,int rx,int ry);
            [DllImport("gdi32.dll")]private static extern bool Ellipse(IntPtr dc,int a,int b,int c,int d);
            [DllImport("gdi32.dll")]private static extern bool MoveToEx(IntPtr dc,int x,int y,IntPtr previous);
            [DllImport("gdi32.dll")]private static extern bool LineTo(IntPtr dc,int x,int y);
            [DllImport("user32.dll",ExactSpelling=true)]private static extern int FillRect(IntPtr dc,ref Rect rect,IntPtr brush);
            [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]private static extern int DrawTextW(IntPtr dc,string text,int length,ref Rect box,uint flags);
            [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]private static extern int GetWindowTextW(IntPtr w,StringBuilder text,int count);
            [DllImport("gdi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]private static extern IntPtr CreateFontW(int h,int w,int esc,int angle,int weight,uint italic,uint underline,uint strike,uint charset,uint op,uint clip,uint quality,uint pitch,string name);
        }
        // One hidden controller on this NX UI STA, shared by the standalone C# and Python journals.
        // The COM global interface table owns the references. Only cookies and an HWND cross invocations.
        private static class WarmView
        {
            private static readonly IntPtr User=(IntPtr)unchecked((int)0x80000001);
            private const string Pref=@"Software\NXOpen-Scripts\WebView2";
            private const string Name="KeepAlive";
            internal static int Choice(){
                uint value=0,bytes=4,type;
                return RegGetValueW(User,Pref,Name,16,out type,ref value,ref bytes)==0&&type==4&&bytes==4&&value<=1?(int)value:-1;
            }
            internal static bool Choose(string choice){
                if(choice!="0"&&choice!="1")return false;
                uint value=choice=="1"?1u:0u;
                if(RegSetKeyValueW(User,Pref,Name,4,ref value,4)!=0||Choice()!=value)return false;
                if(value==0)RetireCard();
                return true;
            }
            private static void RetireCard(){
                IntPtr ev=OpenEventW(2,false,@"Local\NXOpenScripts.WV2.DropCard."+GetCurrentProcessId());
                if(ev!=IntPtr.Zero){try{SetEvent(ev);}finally{CloseHandle(ev);}}
            }
            private static Guid cls=new Guid("00000323-0000-0000-c000-000000000046");
            private static Guid tableId=new Guid("00000146-0000-0000-c000-000000000046");
            private static Guid envId=new Guid("b96d755e-0319-4e92-a296-23436f46a1fc");
            private static Guid ctrlId=new Guid("4d00c0d1-9434-4eb6-8078-8697a560334f");
            private static string Key {get{return "NX_SCRIPTS_WV2_1_"+GetCurrentProcessId()+"_"+GetCurrentThreadId();}}
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Register(IntPtr t,IntPtr obj,ref Guid iid,out uint id);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Revoke(IntPtr t,uint id);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Retrieve(IntPtr t,uint id,ref Guid iid,out IntPtr obj);
            private static bool OnThread(IntPtr hwnd){
                uint pid;
                return hwnd!=IntPtr.Zero&&GetWindowThreadProcessId(hwnd,out pid)==GetCurrentThreadId()&&pid==GetCurrentProcessId();
            }
            private static void Finish(IntPtr table,uint first,uint second){
                if(table==IntPtr.Zero)return;
                if(second!=0)Method<Revoke>(table,4)(table,second);
                if(first!=0)Method<Revoke>(table,4)(table,first);
                Marshal.Release(table);
            }
            private static void Drop(IntPtr host){RemovePropW(host,Key);DestroyWindow(host);}
            private static void Memory(IntPtr view,int level){
                Guid iid=new Guid("6921f954-79b0-437f-a997-c85811897c68");IntPtr v19;
                if(Method<Query>(view,0)(view,ref iid,out v19)<0)return;
                try{Method<IntOp>(v19,120)(v19,level);}finally{Marshal.Release(v19);}
            }
            internal static bool Park(IntPtr owner,IntPtr env,IntPtr ctrl,IntPtr view){
                if(!OnThread(owner)||Choice()!=1||env==IntPtr.Zero||ctrl==IntPtr.Zero||view==IntPtr.Zero)return false;
                if(GetEnvironmentVariableW(Key,null,0)!=0)return false;
                IntPtr host=CreateWindowExW(0x08000080,"STATIC","",0x80000000u,0,0,1,1,owner,
                    IntPtr.Zero,GetModuleHandleW(null),IntPtr.Zero);
                if(host==IntPtr.Zero)return false;
                IntPtr table=IntPtr.Zero;
                uint first=0,second=0;bool parked=false;
                try{
                    if(Method<IntOp>(ctrl,4)(ctrl,0)<0||Method<PutPtr>(ctrl,22)(ctrl,host)<0||
                       Method<StringOp>(view,5)(view,"about:blank")<0)return false;
                    Memory(view,1);
                    if(CoCreateInstance(ref cls,IntPtr.Zero,1,ref tableId,out table)<0)return false;
                    if(Method<Register>(table,3)(table,env,ref envId,out first)<0||
                       Method<Register>(table,3)(table,ctrl,ref ctrlId,out second)<0||
                       !SetPropW(host,Key,new IntPtr((long)second)))return false;
                    parked=SetEnvironmentVariableW(Key,host.ToInt64()+":"+first+":"+second);
                    if(parked)RetireCard();
                    return parked;
                }finally{
                    Finish(table,parked?0:first,parked?0:second);
                    if(!parked)Drop(host);
                }
            }
            internal static bool Read(out IntPtr host,out uint first,out uint second){
                host=IntPtr.Zero;first=second=0;
                StringBuilder buf=new StringBuilder(100);
                uint n=GetEnvironmentVariableW(Key,buf,100);
                if(n==0||n>=100)return false;
                string[] parts=buf.ToString().Split(':');uint id;
                if(parts.Length!=3||!UInt32.TryParse(parts[0],out id)||!UInt32.TryParse(parts[1],out first)||
                   !UInt32.TryParse(parts[2],out second)||id==0||first==0||second==0)return false;
                host=new IntPtr((long)id);
                return OnThread(host)&&GetPropW(host,Key).ToInt64()==second;
            }
            internal static bool Take(IntPtr parent,out IntPtr env,out IntPtr ctrl,out IntPtr view){
                env=ctrl=view=IntPtr.Zero;
                IntPtr host,table=IntPtr.Zero,previous;uint first,second;
                if(!Read(out host,out first,out second)||!SetEnvironmentVariableW(Key,null))return false;
                bool restored=false;
                try{
                    if(Choice()!=1||!OnThread(parent)){
                        if(CoCreateInstance(ref cls,IntPtr.Zero,1,ref tableId,out table)>=0)
                            Method<Retrieve>(table,5)(table,second,ref ctrlId,out ctrl);
                        return false;
                    }
                    if(CoCreateInstance(ref cls,IntPtr.Zero,1,ref tableId,out table)<0||
                       Method<Retrieve>(table,5)(table,first,ref envId,out env)<0||
                       Method<Retrieve>(table,5)(table,second,ref ctrlId,out ctrl)<0||
                       Method<GetPtr>(ctrl,21)(ctrl,out previous)<0||previous!=host||
                       Method<PutPtr>(ctrl,22)(ctrl,parent)<0||Method<NoArgs>(ctrl,23)(ctrl)<0||
                       Method<GetPtr>(ctrl,25)(ctrl,out view)<0||view==IntPtr.Zero)return false;
                    Memory(view,0);
                    restored=true;
                    return true;
                }finally{
                    if(!restored){
                        if(ctrl!=IntPtr.Zero){Method<NoArgs>(ctrl,24)(ctrl);Marshal.Release(ctrl);}
                        if(view!=IntPtr.Zero)Marshal.Release(view);
                        if(env!=IntPtr.Zero)Marshal.Release(env);
                        env=ctrl=view=IntPtr.Zero;
                    }
                    Finish(table,first,second);
                    Drop(host);
                    CoUninitialize(); // The caller has its own initialization on this same STA.
                }
            }
            [DllImport("advapi32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern int RegGetValueW(IntPtr key,string sub,string value,uint flags,out uint type,ref uint data,ref uint size);
            [DllImport("advapi32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern int RegSetKeyValueW(IntPtr key,string sub,string value,uint type,ref uint data,uint size);
            [DllImport("ole32.dll",ExactSpelling=true)]private static extern int CoCreateInstance(ref Guid cls,IntPtr outer,uint flags,ref Guid iid,out IntPtr result);
            [DllImport("kernel32.dll",ExactSpelling=true)]private static extern uint GetCurrentProcessId();
            [DllImport("kernel32.dll",ExactSpelling=true)]private static extern uint GetCurrentThreadId();
            [DllImport("user32.dll",ExactSpelling=true)]private static extern uint GetWindowThreadProcessId(IntPtr hwnd,out uint pid);
            [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern uint GetEnvironmentVariableW(string name,StringBuilder buf,uint size);
            [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern bool SetEnvironmentVariableW(string name,string value);
            [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern IntPtr OpenEventW(uint access,bool inherit,string name);
            [DllImport("kernel32.dll",ExactSpelling=true)]private static extern bool SetEvent(IntPtr ev);
            [DllImport("kernel32.dll",ExactSpelling=true)]private static extern bool CloseHandle(IntPtr h);
            [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern bool SetPropW(IntPtr h,string key,IntPtr value);
            [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern IntPtr GetPropW(IntPtr h,string key);
            [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern IntPtr RemovePropW(IntPtr h,string key);
        }


        private static class WindowSize
        {
            // Same user/machine scope as the WebView profile. One packed pair; no extra file in the project.
            private const string PathKey=@"Software\NXOpen-Scripts\DXF";
            private static readonly string Value="WindowSizeDip-"+Environment.MachineName;
            private static readonly IntPtr User=(IntPtr)unchecked((int)0x80000001);
            internal static bool Read(out int w,out int h){
                uint data=0,bytes=4,type;bool ok=RegGetValueW(User,PathKey,Value,16,out type,ref data,ref bytes)==0&&bytes==4;
                w=(int)(data&65535);h=(int)(data>>16);return ok&&w>=320&&h>=230&&w<=16384&&h<=16384;
            }
            internal static void Write(int w,int h){
                if(w<320||h<230||w>16384||h>16384)return;uint data=(uint)w|((uint)h<<16);
                RegSetKeyValueW(User,PathKey,Value,4,ref data,4); // Preferences are optional on locked-down PCs.
            }
            [DllImport("advapi32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern int RegGetValueW(IntPtr key,string sub,string value,uint flags,out uint type,ref uint data,ref uint size);
            [DllImport("advapi32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern int RegSetKeyValueW(IntPtr key,string sub,string value,uint type,ref uint data,uint size);
        }
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr GetFocus();
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr SetFocus(IntPtr hwnd);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern short GetKeyState(int key);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool IsChild(IntPtr parent,IntPtr child);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool InvalidateRect(IntPtr hwnd,IntPtr r,bool erase);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool UpdateWindow(IntPtr hwnd);

        private sealed class DpiContext : IDisposable
        {
            private IntPtr previous;
            internal DpiContext():this((IntPtr)(-4)){}
            private DpiContext(IntPtr target){
                if(target==IntPtr.Zero)return;
                try{previous=SetThreadDpiAwarenessContext(target);}catch(EntryPointNotFoundException){}
            }
            internal DpiContext Original(){return new DpiContext(previous);}
            public void Dispose(){if(previous!=IntPtr.Zero)SetThreadDpiAwarenessContext(previous);}
        }
        private Neo current;
        private IntPtr ownerWindow; private DialogProc handler;
        private bool comStarted,blockedOwner,presented,done,hasPosition,placing,manualSize,hasSize;
        private int wantedW=1064,wantedH=724;
        private Rect position,dragStart;

        private void Message(IntPtr args)
        {
            if(closing||current==null||ReadString(args,3)!=LocalPage)return;
            string t=ReadString(args,5);if(t==null||t.Length>1800000)return;
            string[] a=t.Split(new char[]{'|'},5,StringSplitOptions.None);
            Neo p=current;if(a.Length<2)return;string cmd=a[1];
            // An early click may return to NX or change the requested page before the first DOM is ready.
            if(!domUsable&&cmd=="ready"&&a.Length==4&&a[0]==servedKey){domUsable=true;
                if(a[0]!=p.key){if(!done&&!leaving)Send("page|"+p.Render(false));return;}}
            if(leaving||done||nativeFaceActive||a[0]!=p.key)return;
            if(cmd=="ready"&&a.Length==4){
                if(!ready){
                    int sw,sh;
                    if(p.page!="live"&&!hasSize&&Int32.TryParse(a[2],out sw)&&Int32.TryParse(a[3],out sh)
                        &&sw>=320&&sh>=230&&sw<=16384&&sh<=16384){wantedW=sw;wantedH=sh;hasSize=true;WindowSize.Write(sw,sh);if(quick!=null&&presented)FitSavedSize();}
                    if(sizePending){SendSize();sizePending=false;}ready=true;
                    if(p.page=="live")Send("wv|"+WarmView.Choice());
                    if(!PostMessageW(window,FocusWeb,IntPtr.Zero,IntPtr.Zero))
                        throw new InvalidOperationException("Не удалось показать окно экспорта.");
                }return;
            }
            if(!ready)return;
            if(cmd=="wv"&&a.Length==3&&p.page=="live"){
                Send("wvResult|"+(WarmView.Choose(a[2])?a[2]:"null"));return;
            }
            if(cmd=="faceReady"&&a.Length==3&&a[2]==pendingFace){pendingFace=null;return;}
            if(p.page=="live"&&cmd=="live"&&a.Length==5){
                int request;if(Int32.TryParse(a[2],out request)&&request>0){liveRequests.Enqueue(new string[]{p.key,a[2],a[3],a[4]});PostMessageW(window,DispatchLive,IntPtr.Zero,IntPtr.Zero);}return;}
            if(p.page=="live"&&cmd=="accepted"&&p.liveAccepted){leaving=true;answer=1;PostMessageW(window,Finish,IntPtr.Zero,IntPtr.Zero);return;}
            if(cmd=="drag"&&a.Length==2){PostMessageW(window,Drag,IntPtr.Zero,IntPtr.Zero);return;}
            if(cmd=="size"&&a.Length==3){int dir;if(Int32.TryParse(a[2],out dir)&&dir>=1&&dir<=8)PostMessageW(window,Drag,(IntPtr)dir,IntPtr.Zero);return;}
            if(cmd=="copy"&&a.Length>=3){Copy(t.Substring(p.key.Length+cmd.Length+2));return;}
            if(cmd=="paste"&&a.Length==2&&(p.page=="settings"||p.page=="live")){Send("paste|"+p.key+"|"+Paste());return;}
            if(cmd=="copyreport"&&a.Length==2&&p.page=="report"){Copy(p.reportText);return;}
            int result=0;
            if(cmd=="cancel"&&a.Length==2)result=2;
            else if(p.page=="surface"&&a.Length==2)result=cmd=="face"?1:cmd=="view"?3:cmd=="curves"?4:0;
            else if(p.page=="confirm"&&a.Length==2&&cmd=="replace")result=1;
            else if(p.page=="report"&&a.Length==2&&cmd=="done")result=1;
            else if(p.page=="settings"&&(cmd=="go"||cmd=="back"||cmd=="pick")&&a.Length==5){
                int idx;if(!Int32.TryParse(a[3],out idx)||idx<0||idx>=p.formats.Count)return;
                if(a[2]!="visible"&&a[2]!="outer"&&a[2]!="selection")return;
                if(cmd=="pick"&&a[2]!="selection")return;
                if(a[4].Length>255)return;
                p.name=a[4];p.year=idx;p.mode=a[2]=="outer"?ExportMode.OuterContour:a[2]=="selection"?ExportMode.SelectedCurves:ExportMode.VisibleEdges;
                result=cmd=="go"?1:cmd=="back"?3:4;}
            if(result!=0){leaving=true;answer=result;PostMessageW(window,Finish,IntPtr.Zero,IntPtr.Zero);}
        }
        private void Send(string data){Check(Method<StringOp>(web,33)(web,data));}
        internal int Show(IntPtr owner)
        {
            if(run==null){using(BeginRun())return Show(owner);}
            if(run.host==null)run.host=this;
            return run.host.Display(this,owner);
        }
        private int Display(Neo model,IntPtr owner)
        {
            using(var hostDpi=new DpiContext())try{
                if(problem!=null)throw problem;
                if(closing)throw new InvalidOperationException("Окно NX уже закрыто.");
                bool familyChange=current!=null&&((current.page=="live")!=(model.page=="live"));
                current=model;ready=false;leaving=false;done=false;answer=2;
                if(window==IntPtr.Zero)OpenHost(owner);else{
                    if(!presented)PrepareParked();RequestControllerWhenVisible();
                    SetWindowTextW(window,model.caption);
                    stage="обновление страницы";if(familyChange&&web!=IntPtr.Zero){domUsable=false;Check(Method<StringOp>(web,5)(web,LocalPage));}else if(domUsable)Send("page|"+model.Render(false));
                }
                startedAt=Environment.TickCount;pendingFace=null;
                if(SetTimer(window,(UIntPtr)23,1000,IntPtr.Zero)==UIntPtr.Zero)
                    throw new InvalidOperationException("Не удалось включить контроль окна экспорта.");
                // Pump the originating NX STA. Finish is posted so a WebView callback never enters a native picker.
                while(!done&&!closing){
                    if(problem!=null){
                        if(!resumed||ready||domUsable)break;
                        resumed=false;ReleaseBrowser(false);controllerRequested=false;
                        problem=null;startedAt=Environment.TickCount;StartCold();continue;
                    }
                    if(liveRequests.Count>0&&!dispatchingLive){dispatchingLive=true;try{DeliverLive(hostDpi);}finally{dispatchingLive=false;}continue;}
                    Msg m;int code=GetMessageW(out m,IntPtr.Zero,0,0);
                    if(code==-1)throw new InvalidOperationException("Ошибка обработки сообщений Windows: "+Marshal.GetLastWin32Error());
                    if(code==0){PostQuitMessage(m.wParam.ToInt32());answer=2;closing=true;break;}
                    if(quick!=null&&(m.hwnd==window||IsChild(window,m.hwnd))){
                        if(m.message==0x201)quick.Keyboard=false;
                        if(m.message==0x100){int k=m.wParam.ToInt32();
                            if(k==9){quick.TabPressed(GetKeyState(16)<0);continue;}
                            if(k==27){QuickAction(2);continue;}
                            if(k==13||k==32){QuickAction(quick.FocusedAction());continue;}}
                    }
                    TranslateMessage(ref m);DispatchMessageW(ref m);
                }
                if(problem!=null)throw problem;
                if(quick!=null){ParkForNX();DropFirst();} // No old surface buttons during a pending Settings page.
                return answer;
            }catch(Exception ex){ParkForNX();Unavailable=ex.Message;throw new InvalidOperationException("HTML-интерфейс WebView2: "+ex.Message,ex);}
            finally{
                if(window!=IntPtr.Zero)KillTimer(window,(UIntPtr)23);
                pendingFace=null;
                if(closing||problem!=null||answer==2)ReleaseOwner();
            }
        }
        private void OpenHost(IntPtr owner)
        {
            ownerWindow=owner;handler=Handle;int sw,sh;
            if(WindowSize.Read(out sw,out sh)){wantedW=sw;wantedH=sh;hasSize=true;}
            callbacks=new WebCallbacks(GotEnvironment,GotController,
                delegate(IntPtr args){if(ReadString(args,3)!=LocalPage)Check(Method<IntOp>(args,8)(args,1));},
                delegate(IntPtr args){Check(Method<IntOp>(args,6)(args,1));},
                delegate(IntPtr args){Failed(new InvalidOperationException("Процесс отображения WebView2 остановился."));},Message,Resource,Failed);
            int com=CoInitializeEx(IntPtr.Zero,2);if(com<0)throw new InvalidOperationException("Для WebView2 требуется основной поток интерфейса NX (STA).",Marshal.GetExceptionForHR(com));
            comStarted=true;
            using(var ms=new MemoryStream())using(var wr=new BinaryWriter(ms,Encoding.Unicode)){
                wr.Write(0x82040840u);wr.Write(0u);wr.Write((ushort)0);wr.Write((short)0);wr.Write((short)0);wr.Write((short)280);wr.Write((short)145);
                wr.Write((ushort)0);wr.Write((ushort)0);W(wr,current.caption);wr.Write((ushort)9);W(wr,"Segoe UI");
                var pin=GCHandle.Alloc(ms.ToArray(),GCHandleType.Pinned);
                try{if(CreateDialogIndirectParamW(IntPtr.Zero,pin.AddrOfPinnedObject(),owner,handler,IntPtr.Zero)==IntPtr.Zero)
                    throw new InvalidOperationException("Не удалось создать окно WebView2 (Win32 "+Marshal.GetLastWin32Error()+").");}finally{pin.Free();}
            }
            Frame.UseCustomOutline(window);
            if(current.page=="surface"){
                if(ownerWindow!=IntPtr.Zero){uint d=GetDpiForWindow(ownerWindow);if(d!=0)dpi=(int)d;}
                // Show and synchronously paint usable controls BEFORE loader verification or Edge startup.
                quick=new FirstPage(this);quick.Build();PlaceOnScreen();BlockOwner();SetFocus(window);UpdateWindow(window);
            }else PrepareParked();
            PostMessageW(window,StartBrowser,IntPtr.Zero,IntPtr.Zero);
        }
        private bool OnScreen(){
            Rect b;
            return IsWindow(window)&&IsWindowVisible(window)&&!IsIconic(window)&&GetWindowRect(window,out b)
                &&b.W>0&&b.H>0&&MonitorFromRect(ref b,0)!=IntPtr.Zero;
        }
        private void BlockOwner(){
            if(closing||done||leaving||problem!=null)return;
            if(!presented||!OnScreen()||!IsWindowEnabled(window))
                throw new InvalidOperationException("Окно экспорта недоступно на экране.");
            if(ownerWindow!=IntPtr.Zero&&!blockedOwner&&IsWindowEnabled(ownerWindow)){
                blockedOwner=true;EnableWindow(ownerWindow,false);
            }
        }
        private void ReleaseOwner()
        {
            if(blockedOwner){blockedOwner=false;if(IsWindow(ownerWindow)){EnableWindow(ownerWindow,true);SetActiveWindow(ownerWindow);}}
        }
        private void ParkForNX()
        {
            using(new DpiContext())try{
                if(window!=IntPtr.Zero&&IsWindow(window)&&presented){
                    Rect b;
                    if(!IsIconic(window)&&GetWindowRect(window,out b)&&b.W>0&&b.H>0){position=b;hasPosition=true;}
                    presented=false;frame.Show(false);ShowWindow(window,0);
                }
            }finally{ReleaseOwner();}
        }
        private void ReleaseHost()
        {
            using(new DpiContext())try{
                ParkForNX();closing=true;DropFirst();
                try{Shutdown();}
                finally{if(window!=IntPtr.Zero&&IsWindow(window))DestroyWindow(window);frame.Dispose();}
            }finally{GC.KeepAlive(handler);GC.KeepAlive(callbacks);if(comStarted){comStarted=false;if(!parked)CoUninitialize();}}
        }
        private static void W(BinaryWriter w,string s){w.Write(Encoding.Unicode.GetBytes(s));w.Write((ushort)0);}
        private readonly Frame frame=new Frame();private int dpi=96;
        private static Rect Work(IntPtr monitor)
        {
            MonitorData m=new MonitorData();m.Size=Marshal.SizeOf(typeof(MonitorData));
            if(!GetMonitorInfoW(monitor,ref m))throw new InvalidOperationException("Не удалось определить рабочую область монитора.");
            return m.Work;
        }
        private static int Px(int dip,int d){return (dip*d+48)/96;}
        private Rect Bounds(bool hasAnchor,Rect b)
        {
            IntPtr monitor=hasAnchor?MonitorFromRect(ref b,2):MonitorFromWindow(ownerWindow,2);
            Rect area=Work(monitor),a=b;
            if(!hasAnchor&&(ownerWindow==IntPtr.Zero||!GetWindowRect(ownerWindow,out a)))a=area;
            return FitToWorkArea(area,a,hasAnchor,wantedW,wantedH,dpi);
        }
        internal static Rect FitToWorkArea(Rect area,Rect a,bool hasAnchor,int wantedW,int wantedH,int dpi)
        {
            int w=Math.Min(Math.Max(1,area.W-8),Px(wantedW,dpi)),h=Math.Min(Math.Max(1,area.H-8),Px(wantedH,dpi));
            int x=Math.Max(area.left,Math.Min(area.right-w,hasAnchor?a.left:a.left+(a.W-w)/2));
            int y=Math.Max(area.top,Math.Min(area.bottom-h,hasAnchor?a.top:a.top+(a.H-h)/2));
            return new Rect{left=x,top=y,right=x+w,bottom=y+h};
        }
        private void PrepareParked()
        {
            // A windowed controller needs a real visible HWND. Park it completely off the virtual desktop
            // without activating it, and bring it to NX only after the populated DOM acknowledges a frame.
            if(!hasPosition&&ownerWindow!=IntPtr.Zero){uint d=GetDpiForWindow(ownerWindow);if(d!=0)dpi=(int)d;}
            Rect b=Bounds(hasPosition,position);
            placing=true;try{
                if(!SetWindowPos(window,IntPtr.Zero,GetSystemMetrics(76)-b.W-64,b.top,b.W,b.H,0x14))
                    throw new InvalidOperationException("Не удалось подготовить окно экспорта.");
                ShowWindow(window,4);
            }finally{placing=false;}
        }
        private void Present()
        {
            if(!ready||closing||done||leaving||nativeFaceActive)return;
            bool handoff=quick!=null;bool wasKeyboard=handoff&&quick.Keyboard;
            int focused=wasKeyboard?quick.FocusedAction():0;
            // Do not destroy a native button while the mouse is held down on it.
            if(handoff&&GetKeyState(1)<0){SetTimer(window,(UIntPtr)25,35,IntPtr.Zero);return;}
            if(!presented||!OnScreen())PlaceOnScreen();
            DropFirst();SizeWeb();
            if(controller!=IntPtr.Zero)Check(Method<IntOp>(controller,12)(controller,0));
            BlockOwner();
            if(handoff&&wasKeyboard&&focused!=0&&current.page=="surface")
                Send("focus|"+current.key+"|"+(focused==1?"face":focused==3?"view":focused==4?"curves":"cancel"));
        }
        private void FitSavedSize(){
            Rect cur;if(!GetWindowRect(window,out cur))return;Rect box=Bounds(true,cur);
            SetWindowPos(window,IntPtr.Zero,box.left,box.top,box.W,box.H,0x14);
        }
        private void PlaceOnScreen(){
            placing=true;
            try{
                if(IsIconic(window))ShowWindow(window,9);
                // A monitor may have gone away while NX owned selection. Retry centred on NX once.
                for(int attempt=0;attempt<2;attempt++){
                    bool anchor=attempt==0&&hasPosition;
                    Rect b=Bounds(anchor,position);
                    if(!SetWindowPos(window,IntPtr.Zero,b.left,b.top,b.W,b.H,0x14))continue;
                    uint d=GetDpiForWindow(window);
                    if(d!=0&&(int)d!=dpi){
                        dpi=(int)d;b=Bounds(anchor,position);
                        if(!SetWindowPos(window,IntPtr.Zero,b.left,b.top,b.W,b.H,0x14))continue;
                    }
                    ShowWindow(window,5);
                    if(!OnScreen())continue;
                    presented=true;FitFrame();frame.Show(true);SetActiveWindow(window);return;
                }
                throw new InvalidOperationException("Не удалось разместить меню на доступном мониторе.");
            }finally{placing=false;}
        }
        private void CheckPanel(){
            if(done||closing||nativeFaceActive||placing||problem!=null)return;
            if(leaving){done=true;return;} // Also recover if the posted Finish message was lost.
            if(!ready||!presented){
                if(unchecked(Environment.TickCount-startedAt)>=45000)
                    throw new TimeoutException("Панель не загрузилась за 45 секунд. Этап: "+stage+". Проверьте Microsoft Edge WebView2 Runtime.");
                return;
            }
            if(pendingFace!=null&&unchecked(Environment.TickCount-faceSentAt)>=10000)
                throw new TimeoutException("Меню не ответило после выбора грани. Экспорт отменён.");
            if(!OnScreen()&&(!manualSize||GetKeyState(1)>=0)){
                manualSize=false;ReleaseOwner();hasPosition=false;PlaceOnScreen();BlockOwner();
            }
        }
        private bool fitting,sizeTimerPending;private void FitFrame()
        {
            if(!presented||fitting)return;Rect b;fitting=true;
            try{if(GetWindowRect(window,out b))frame.Fit(window,b.W,b.H,Math.Max(2,Px(current!=null&&current.page=="live"?26:22,dpi)),0xCFCAD8);}
            finally{fitting=false;}
        }
        private int ResizeRim(){return Math.Max(2,Px(5,dpi));}
        private int FrameHit(Rect b,int x,int y){
            int rim=ResizeRim(),corner=Px(23,dpi);
            bool left=x<rim,right=x>=b.W-rim,top=y<rim,bottom=y>=b.H-rim;
            if((left||top)&&x<corner&&y<corner)return 13;
            if((right||top)&&x>=b.W-corner&&y<corner)return 14;
            if((left||bottom)&&x<corner&&y>=b.H-corner)return 16;
            if((right||bottom)&&x>=b.W-corner&&y>=b.H-corner)return 17;
            return left?10:right?11:top?12:bottom?15:1;
        }
        private void SizeWeb(){Rect r;GetClientRect(window,out r);if(r.W<=0||r.H<=0)return;
            if(quick!=null)quick.Layout();
            // The native outline clips the whole HWND. Hit targets lie over the page; they need no painted gutter.
            if(container!=IntPtr.Zero)SetWindowPos(container,IntPtr.Zero,quick==null?0:r.W+2,0,r.W,r.H,0x14);
            if(controller!=IntPtr.Zero)Check(Method<BoundsOp>(controller,6)(controller,r));}
        private void Limits(IntPtr l)
        {
            var limits=(MinMax)Marshal.PtrToStructure(l,typeof(MinMax));var area=Work(MonitorFromWindow(window,2));
            limits.minSize.X=Math.Min(area.W,Px(420,dpi));limits.minSize.Y=Math.Min(area.H,Px(290,dpi));
            limits.maxSize.X=area.W;limits.maxSize.Y=area.H;Marshal.StructureToPtr(limits,l,false);
        }
        private void EndManualSize()
        {
            Rect b;if(!manualSize||!presented||!GetWindowRect(window,out b))return;manualSize=false;
            if(b.W==dragStart.W&&b.H==dragStart.H)return;
            wantedW=(b.W*96+dpi/2)/dpi;wantedH=(b.H*96+dpi/2)/dpi;hasSize=true;
            WindowSize.Write(wantedW,wantedH);if(domUsable)SendSize();else sizePending=true;
        }
        private void SendSize(){Send("size|"+wantedW.ToString(CultureInfo.InvariantCulture)+"|"+wantedH.ToString(CultureInfo.InvariantCulture));}
        private IntPtr Handle(IntPtr hwnd,uint msg,IntPtr w,IntPtr l)
        {
            try{
                // Keep the full client area for HTML while retaining native WS_THICKFRAME resizing.
                if(msg==0x83){SetWindowLongPtrW(hwnd,0,IntPtr.Zero);return (IntPtr)1;}
                if(msg==0x110){window=hwnd;return IntPtr.Zero;}
                if(msg==2){closing=true;done=true;ReleaseOwner();DropFirst();KillTimer(hwnd,(UIntPtr)23);Shutdown();frame.Dispose();window=IntPtr.Zero;return IntPtr.Zero;}
                if(closing||window==IntPtr.Zero)return IntPtr.Zero;
                if(msg==DispatchLive)return (IntPtr)1; // Wake the outer NX STA loop; never enter a picker here.
                if(msg==StartBrowser){Start();return (IntPtr)1;}
                if(msg==0x113&&w.ToInt64()==25){KillTimer(hwnd,(UIntPtr)25);Present();return (IntPtr)1;}
                if(quick!=null){
                    if(msg==0x14&&quick.Erase(w)){SetWindowLongPtrW(hwnd,0,(IntPtr)1);return (IntPtr)1;}
                    if(msg==0x138)return quick.TextColour(w,l);
                    if(msg==0x2b&&quick.Draw(l))return (IntPtr)1;
                    if(msg==0x111&&l!=IntPtr.Zero&&((w.ToInt64()>>16)&65535)==0){
                        int action=FirstPage.Action((int)(w.ToInt64()&65535));if(action!=0){QuickAction(action);return (IntPtr)1;}}
                }
                if(msg==0x84&&presented){Rect b;if(GetWindowRect(hwnd,out b)){
                    int x=unchecked((short)l.ToInt64())-b.left,y=unchecked((short)(l.ToInt64()>>16))-b.top;
                    int hit=FrameHit(b,x,y);if(hit==1&&quick!=null&&y<Px(42,dpi))hit=2;
                    SetWindowLongPtrW(hwnd,0,(IntPtr)hit);return (IntPtr)1;}}
                if(msg==0x14&&quick==null){
                    Rect area;GetClientRect(hwnd,out area);IntPtr brush=GetStockObject(18);
                    uint old=SetDCBrushColor(w,0x00FAF6F7u);
                    try{PaintRim(w,ref area,brush);}finally{SetDCBrushColor(w,old);}
                    SetWindowLongPtrW(hwnd,0,(IntPtr)1);return (IntPtr)1;}
                if(msg==0x18){frame.Show(presented&&w!=IntPtr.Zero);return IntPtr.Zero;}
                if(msg==3||msg==0x47){if(presented)frame.Move(hwnd);if(controller!=IntPtr.Zero)Check(Method<NoArgs>(controller,23)(controller));return IntPtr.Zero;}
                if(msg==5){SizeWeb();if(!placing){if(!manualSize)FitFrame();else if(!sizeTimerPending){sizeTimerPending=true;SetTimer(hwnd,(UIntPtr)24,25,IntPtr.Zero);}}return IntPtr.Zero;}
                if(msg==0x24&&presented){Limits(l);return (IntPtr)1;}
                if(msg==0x231&&presented){manualSize=GetWindowRect(hwnd,out dragStart);return IntPtr.Zero;}
                if(msg==0x232){EndManualSize();KillTimer(hwnd,(UIntPtr)24);sizeTimerPending=false;FitFrame();return IntPtr.Zero;}
                if(msg==0x113&&w.ToInt64()==24){KillTimer(hwnd,(UIntPtr)24);sizeTimerPending=false;FitFrame();return (IntPtr)1;}
                if(msg==0x2e0&&presented&&!placing){dpi=(int)(w.ToInt64()&65535);Rect b=(Rect)Marshal.PtrToStructure(l,typeof(Rect));
                    b=Bounds(true,b);placing=true;try{SetWindowPos(hwnd,IntPtr.Zero,b.left,b.top,b.W,b.H,0x14);FitFrame();}finally{placing=false;}return (IntPtr)1;}
                if(msg==0x113&&w.ToInt64()==23){CheckPanel();return (IntPtr)1;}
                if(msg==0x7e&&presented&&!nativeFaceActive&&!placing&&!manualSize){FitSavedSize();return IntPtr.Zero;}
                if(msg==FocusWeb){Present();return (IntPtr)1;}
                if(msg==Drag&&presented&&ready&&!leaving){PixelPoint pt;if(GetCursorPos(out pt)){
                    ReleaseCapture();SendMessageW(hwnd,0x112,(IntPtr)(w==IntPtr.Zero?0xf012:0xf000+w.ToInt32()),(IntPtr)((pt.X&65535)|((pt.Y&65535)<<16)));}return (IntPtr)1;}
                if(msg==Finish||msg==Fail||msg==0x10||(msg==0x111&&(w.ToInt64()&65535)==2)){
                    if(msg!=Finish)answer=2;leaving=true;done=true;
                    if(answer==2)ReleaseOwner();
                    return (IntPtr)1;}
            }catch(Exception e){Failed(e);}return IntPtr.Zero;
        }
        private void Failed(Exception e){if(closing||window==IntPtr.Zero)return;if(problem==null){problem=e;Unavailable=e.Message;}PostMessageW(window,Fail,IntPtr.Zero,IntPtr.Zero);}
        private void Start()
        {
            stage="загрузка WebView2 Runtime";Rect r;GetClientRect(window,out r);
            container=CreateWindowExW(0,"STATIC","",0x56000000u,quick==null?0:r.W+2,0,r.W,r.H,window,IntPtr.Zero,GetModuleHandleW(null),IntPtr.Zero);
            if(container==IntPtr.Zero)throw new InvalidOperationException("Не удалось открыть дочернее окно WebView2.");
            if(WarmView.Take(container,out environment,out controller,out web)){
                controllerRequested=true;resumed=true;
                try{BindDocument(controller);return;}
                catch(Exception){ReleaseBrowser(false);controllerRequested=false;resumed=false;}
            }
            StartCold();
        }
        private void StartCold(){
            string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NXOpen-Scripts","DXF","WebView2");
            IntPtr cb=Marshal.GetComInterfaceForObject(callbacks,typeof(IEnvDone));
            try{Check(Loader.Create(null,folder,IntPtr.Zero,cb));}finally{Marshal.Release(cb);}
        }
        private void GotEnvironment(int hr,IntPtr env)
        {
            if(closing||problem!=null)return;if(hr<0)throw new InvalidOperationException("Microsoft Edge WebView2 Runtime не запустился (0x"+hr.ToString("X8")+"). Проверьте, что установлен WebView2 Runtime x64 и доступна папка LocalAppData.",Marshal.GetExceptionForHR(hr));if(env==IntPtr.Zero)throw new InvalidOperationException("WebView2 Runtime не установлен.");
            stage="подключение дочернего окна";Marshal.AddRef(env);environment=env;RequestControllerWhenVisible();
        }
        private void RequestControllerWhenVisible(){
            if(environment==IntPtr.Zero||controllerRequested||closing||!IsWindowVisible(window))return;
            controllerRequested=true;IntPtr env=environment;
            IntPtr cb=Marshal.GetComInterfaceForObject(callbacks,typeof(ICtrlDone));
            try{Check(Method<NewControl>(env,3)(env,container,cb));}finally{Marshal.Release(cb);}
        }
        private void GotController(int hr,IntPtr c)
        {
            if(closing||problem!=null){if(hr>=0&&c!=IntPtr.Zero)Method<NoArgs>(c,24)(c);return;}
            if(hr<0)throw new InvalidOperationException("Контроллер WebView2 не подключился к окну NX (0x"+hr.ToString("X8")+").",Marshal.GetExceptionForHR(hr));
            if(c==IntPtr.Zero)throw new InvalidOperationException("WebView2 не создал контроллер.");Marshal.AddRef(c);controller=c;
            Check(Method<GetPtr>(c,25)(c,out web));
            BindDocument(c);
        }
        private void BindDocument(IntPtr c){
            // Match the HTML canvas even while Chromium composites the first frame (A,R,G,B in memory).
            Guid iid=new Guid("c979903e-d4ca-4228-92eb-47ee3fa96eab");IntPtr c2;
            if(Method<Query>(c,0)(c,ref iid,out c2)>=0){try{Method<IntOp>(c2,27)(c2,unchecked((int)0xfbf7f8ff));}finally{Marshal.Release(c2);}}
            IntPtr settings;Check(Method<GetPtr>(web,3)(web,out settings));
            try{foreach(int i in new[]{8,10,12,14,16,18,20})Check(Method<IntOp>(settings,i)(settings,0));}finally{Marshal.Release(settings);}
            stage="загрузка HTML из памяти";Attach(55,typeof(IResource));Check(Method<Filter>(web,57)(web,"*",0));filtered=true;
            Attach(7,typeof(INav));Attach(44,typeof(INewWindow));Attach(25,typeof(IProcess));Attach(34,typeof(IMessage));
            SizeWeb();Check(Method<IntOp>(c,4)(c,1));Check(Method<StringOp>(web,5)(web,LocalPage));
        }
        private void Resource(IntPtr args)
        {
            IntPtr request=IntPtr.Zero,response=IntPtr.Zero,stream=IntPtr.Zero;
            try{
                Check(Method<GetPtr>(args,3)(args,out request));bool allowed=ReadString(request,3)==LocalPage;
                if(allowed){servedKey=current.key;html=current.Render();}
                byte[] data=Encoding.UTF8.GetBytes(allowed?html:"");stream=SHCreateMemStream(data,(uint)data.Length);
                if(stream==IntPtr.Zero&&data.Length>0)throw new OutOfMemoryException();
                Check(Method<MakeResponse>(environment,4)(environment,stream,allowed?200:404,allowed?"OK":"Not Found",
                    "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff",out response));
                Check(Method<PutPtr>(args,5)(args,response));if(allowed)stage="запуск JavaScript на локальной странице";
            }finally{if(request!=IntPtr.Zero)Marshal.Release(request);if(response!=IntPtr.Zero)Marshal.Release(response);if(stream!=IntPtr.Zero)Marshal.Release(stream);}
        }
        [DllImport("shlwapi.dll",ExactSpelling=true)]private static extern IntPtr SHCreateMemStream(byte[] data,uint count);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int PutPtr(IntPtr obj,IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Filter(IntPtr obj,[MarshalAs(UnmanagedType.LPWStr)]string uri,int context);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int MakeResponse(IntPtr env,IntPtr stream,int status,[MarshalAs(UnmanagedType.LPWStr)]string reason,[MarshalAs(UnmanagedType.LPWStr)]string headers,out IntPtr response);
        private struct Hook{internal int remove;internal long token;}
        private void Attach(int slot,Type type){IntPtr cb=Marshal.GetComInterfaceForObject(callbacks,type);try{long t;Check(Method<Subscribe>(web,slot)(web,cb,out t));hooks.Add(new Hook{remove=slot+1,token=t});}finally{Marshal.Release(cb);}}
        private void Shutdown(){ReleaseBrowser(ready&&problem==null);}
        private void ReleaseBrowser(bool allowIdle)
        {
            bool clean=true;
            if(web!=IntPtr.Zero){
                foreach(Hook h in hooks)if(Method<Unsubscribe>(web,h.remove)(web,h.token)<0)clean=false;
                hooks.Clear();
                if(filtered){filtered=false;if(Method<Filter>(web,58)(web,"*",0)<0)clean=false;}
            }
            if(allowIdle&&clean)parked=WarmView.Park(ownerWindow,environment,controller,web);
            if(!parked&&controller!=IntPtr.Zero)Method<NoArgs>(controller,24)(controller);
            if(web!=IntPtr.Zero){Marshal.Release(web);web=IntPtr.Zero;}if(controller!=IntPtr.Zero){Marshal.Release(controller);controller=IntPtr.Zero;}if(environment!=IntPtr.Zero){Marshal.Release(environment);environment=IntPtr.Zero;}
        }
        private static void Check(int h){if(h<0)Marshal.ThrowExceptionForHR(h);}
        private static string ReadString(IntPtr obj,int slot){IntPtr p=IntPtr.Zero;try{if(Method<GetPtr>(obj,slot)(obj,out p)<0||p==IntPtr.Zero)return null;return Marshal.PtrToStringUni(p);}finally{if(p!=IntPtr.Zero)Marshal.FreeCoTaskMem(p);}}
        private static T Method<T>(IntPtr obj,int slot) where T:class
        {return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj),IntPtr.Size*slot),typeof(T));}
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Query(IntPtr self,ref Guid iid,out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int NewControl(IntPtr self,IntPtr parent,IntPtr cb);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int GetPtr(IntPtr self,out IntPtr p);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int IntOp(IntPtr self,int n);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int BoundsOp(IntPtr self,Rect b);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int NoArgs(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int StringOp(IntPtr self,[MarshalAs(UnmanagedType.LPWStr)]string text);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Subscribe(IntPtr self,IntPtr cb,out long token);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Unsubscribe(IntPtr self,long token);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]private delegate IntPtr DialogProc(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
        private void Copy(string text)
        {
            if(!OpenClipboard(window))return;IntPtr mem=IntPtr.Zero;
            try{byte[] raw=Encoding.Unicode.GetBytes((text??"")+"\0");mem=GlobalAlloc(2,(UIntPtr)(uint)raw.Length);if(mem==IntPtr.Zero)return;
                IntPtr addr=GlobalLock(mem);if(addr==IntPtr.Zero)return;try{Marshal.Copy(raw,0,addr,raw.Length);}finally{GlobalUnlock(mem);}
                if(EmptyClipboard()&&SetClipboardData(13,mem)!=IntPtr.Zero)mem=IntPtr.Zero;
            }finally{if(mem!=IntPtr.Zero)GlobalFree(mem);CloseClipboard();}
        }
        private string Paste(){if(!OpenClipboard(window))return "";try{IntPtr m=GetClipboardData(13);if(m==IntPtr.Zero)return "";IntPtr p=GlobalLock(m);if(p==IntPtr.Zero)return "";try{return (Marshal.PtrToStringUni(p)??"").Split(new char[]{'\r','\n'},2,StringSplitOptions.None)[0];}finally{GlobalUnlock(m);}}finally{CloseClipboard();}}
        [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]internal delegate int MakeEnvironment(
            [MarshalAs(UnmanagedType.LPWStr)]string browser,[MarshalAs(UnmanagedType.LPWStr)]string folder,IntPtr options,IntPtr callback);
        private static class Loader
        {
            private const string Hash="462b36fd1be6ca9f7563466a89e57c41ef4a4def3e0a84fa885d203aea4a3aaf";
            private static readonly object Gate=new object();private static MakeEnvironment cached;
            internal static MakeEnvironment Create{get{lock(Gate){if(cached==null)cached=Load();return cached;}}}
            private const int LoaderBytes=165968;
            // Windows CNG keeps the same SHA-256 check without an optional journal assembly.
            [DllImport("bcrypt.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]
            private static extern int BCryptOpenAlgorithmProvider(out IntPtr provider,string algorithm,IntPtr implementation,uint flags);
            [DllImport("bcrypt.dll",ExactSpelling=true)]
            private static extern int BCryptHash(IntPtr provider,IntPtr secret,uint secretBytes,[In]byte[] input,uint size,[Out]byte[] output,uint outputSize);
            [DllImport("bcrypt.dll",ExactSpelling=true)]
            private static extern int BCryptCloseAlgorithmProvider(IntPtr provider,uint flags);
            private static void CheckHashStatus(int status)
            {
                if(status<0)throw new InvalidOperationException("Не удалось проверить SHA-256 загрузчика WebView2 (код Windows 0x"+status.ToString("X8")+").");
            }
            private static bool MatchesLoader(byte[] bytes)
            {
                if(bytes.Length!=LoaderBytes)return false;
                IntPtr provider;
                CheckHashStatus(BCryptOpenAlgorithmProvider(out provider,"SHA256",IntPtr.Zero,0));
                try{
                    byte[] hash=new byte[32];
                    CheckHashStatus(BCryptHash(provider,IntPtr.Zero,0,bytes,(uint)bytes.Length,hash,(uint)hash.Length));
                    return String.Equals(BitConverter.ToString(hash).Replace("-",""),Hash,StringComparison.OrdinalIgnoreCase);
                }finally{BCryptCloseAlgorithmProvider(provider,0);}
            }
            private static bool MatchesLoader(FileStream f)
            {
                if(f.Length!=LoaderBytes)return false;
                byte[] bytes=new byte[LoaderBytes];
                for(int offset=0;offset<bytes.Length;){
                    int read=f.Read(bytes,offset,bytes.Length-offset);if(read==0)return false;offset+=read;
                }
                return MatchesLoader(bytes);
            }
            private static MakeEnvironment Load(){
                if(IntPtr.Size!=8||String.Equals(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE"),"ARM64",StringComparison.OrdinalIgnoreCase))
                    throw new PlatformNotSupportedException("Этот журнал рассчитан на NX для Windows x64.");
                string root=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if(String.IsNullOrWhiteSpace(root))throw new InvalidOperationException("Windows не вернула путь LocalAppData.");
                string folder=Path.Combine(new string[]{root,"NXOpen-Scripts","DXF","WebView2SDK",Hash.Substring(0,16)});Directory.CreateDirectory(folder);
                string path=Path.Combine(folder,"WebView2Loader.dll");
                using(var mutex=new System.Threading.Mutex(false,@"Local\NXOpen_DXF_WebView2_462b36fd")){
                    bool owns=false;try{try{owns=mutex.WaitOne(12000);}catch(System.Threading.AbandonedMutexException){owns=true;}
                        if(!owns)throw new TimeoutException("Загрузчик WebView2 занят другой копией NX.");
                        if(!File.Exists(path)){
                            byte[] bytes=Convert.FromBase64String(LoaderBase64);
                            if(!MatchesLoader(bytes))throw new InvalidDataException("Неверная контрольная сумма загрузчика WebView2.");
                            using(var dest=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){dest.Write(bytes,0,bytes.Length);dest.Flush();}
                        }
                        // Keep this handle open without write/delete sharing during verification and native load.
                        using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                            if(!MatchesLoader(f))throw new InvalidDataException("Повреждён загрузчик WebView2. Закройте NX и удалите этот файл, чтобы восстановить его при следующем запуске: "+path);
                            IntPtr module=LoadLibraryExW(path,IntPtr.Zero,0x00000800|0x00000100);if(module==IntPtr.Zero)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                            IntPtr fn=GetProcAddress(module,"CreateCoreWebView2EnvironmentWithOptions");if(fn==IntPtr.Zero)throw new InvalidOperationException("Не найдена точка входа WebView2.");
                            return (MakeEnvironment)Marshal.GetDelegateForFunctionPointer(fn,typeof(MakeEnvironment));}
                    }finally{if(owns)mutex.ReleaseMutex();}}
            }
        }
        // The region clips the real HWND and its hit area; only the antialiased perimeter is layered.
        private sealed class Frame : IDisposable
        {
            private IntPtr rim;
            private int width,height,radius,edge=-1;
            internal static void UseCustomOutline(IntPtr hwnd)
            {
                // This popup paints its own perimeter. Do not let DWM draw or clip a second one on Windows 11.
                uint none=0xfffffffeu, noSystemRounding=1;
                DwmSetWindowAttribute(hwnd,34,ref none,4);             // DWMWA_BORDER_COLOR / DWMWA_COLOR_NONE
                DwmSetWindowAttribute(hwnd,33,ref noSystemRounding,4); // DWMWA_WINDOW_CORNER_PREFERENCE / DWMWCP_DONOTROUND
                // Older supported Windows versions return E_INVALIDARG; the region and native outline still work.
            }
            [DllImport("dwmapi.dll",ExactSpelling=true)]private static extern int DwmSetWindowAttribute(IntPtr hwnd,uint attribute,ref uint value,uint size);
            internal void Move(IntPtr owner)
            {
                Rect b;
                if (rim != IntPtr.Zero && GetWindowRect(owner, out b))
                    SetWindowPos(rim, IntPtr.Zero, b.left, b.top, 0, 0, 0x215);
            }
            internal void Show(bool visible)
            {
                if (rim != IntPtr.Zero)
                    ShowWindow(rim, visible ? 8 : 0);
            }
            public void Dispose()
            {
                if (rim != IntPtr.Zero)
                {
                    DestroyWindow(rim);
                    rim = IntPtr.Zero;
                }

                width = height = radius = 0;
                edge = -1;
            }
            internal void Fit(IntPtr owner, int w, int h, int r, int colour)
            {
                if (w < 2 * r || h < 2 * r || r < 1)
                    return;
                if (width == w && height == h && radius == r && colour == edge)
                {
                    Move(owner);
                    return;
                }

                Rect b;
                if (!GetWindowRect(owner, out b))
                    return;
                if (rim == IntPtr.Zero)
                    rim = CreateWindowExW(0x080800a0u, "STATIC", "", 0x80000000u, b.left, b.top, w, h, owner, IntPtr.Zero, GetModuleHandleW(null), IntPtr.Zero);
                IntPtr region = IntPtr.Zero;
                bool smooth = rim != IntPtr.Zero && Rasterize(w, h, r, colour, b.left, b.top, out region);
                if (!smooth)
                {
                    Dispose();
                    region = CreateRoundRectRgn(0, 0, w + 1, h + 1, r * 2, r * 2);
                }

                if (region != IntPtr.Zero && SetWindowRgn(owner, region, true) == 0)
                    DeleteObject(region);
                width = w;
                height = h;
                radius = r;
                edge = colour;
                Show(IsWindowVisible(owner));
            }
            private static int Pixel(int colour, int coverage)
            {
                int a = (coverage * 255 + 32) / 64;
                return unchecked(a << 24) | (((((colour >> 16) & 255) * a + 127) / 255) << 16)
                    | (((((colour >> 8) & 255) * a + 127) / 255) << 8) | (((colour & 255) * a + 127) / 255);
            }
            private static int Corner(int x, int y, int r, int colour, bool backed)
            {
                int covered = 0;
                for (int sy = 0; sy < 8; sy++)
                    for (int sx = 0; sx < 8; sx++)
                    {
                        double xx = x + (sx + .5) / 8, yy = y + (sy + .5) / 8;
                        double dx = r - xx, dy = r - yy, d = dx * dx + dy * dy;
                        if (d <= r * r && (!backed || xx < 1 || yy < 1 || d > (r - 1) * (r - 1)))
                            covered++;
                    }

                return Pixel(colour, covered);
            }
            private bool Rasterize(int w, int h, int r, int colour, int left, int top, out IntPtr shape)
            {
                shape = IntPtr.Zero;
                BitmapHeader info = BitmapHeader.For(w, h);
                IntPtr dc = CreateCompatibleDC(IntPtr.Zero), bits, bitmap = CreateDIBSection(dc, ref info, 0, out bits, IntPtr.Zero, 0);
                IntPtr prev = IntPtr.Zero, clip = IntPtr.Zero, row = IntPtr.Zero;
                try
                {
                    if (dc == IntPtr.Zero || bitmap == IntPtr.Zero || bits == IntPtr.Zero)
                        return false;
                    prev = SelectObject(dc, bitmap);
                    clip = CreateRectRgn(0, r, w, h - r);
                    row = CreateRectRgn(0, 0, 0, 0);
                    if (clip == IntPtr.Zero || row == IntPtr.Zero)
                        return false;
                    int[] pixels = new int[checked(w * h)];
                    int solid = Pixel(colour, 64);
                    for (int x = r; x < w - r; x++)
                    {
                        pixels[x] = solid;
                        pixels[(h - 1) * w + x] = solid;
                    }

                    for (int y = r; y < h - r; y++)
                    {
                        pixels[y * w] = solid;
                        pixels[y * w + w - 1] = solid;
                    }

                    for (int y = 0; y < r; y++)
                    {
                        int inset = (int)Math.Ceiling(r - Math.Sqrt(r * (double)r - (r - y) * (double)(r - y)));
                        if (!SetRectRgn(row, inset, y, w - inset, y + 1) || CombineRgn(clip, clip, row, 2) == 0 || !SetRectRgn(row, inset, h - 1 - y, w - inset, h - y) || CombineRgn(clip, clip, row, 2) == 0)
                            return false;
                        for (int x = 0; x < r; x++)
                        {
                            int pixel = Corner(x, y, r, colour, x >= inset);
                            pixels[y * w + x] = pixels[y * w + w - 1 - x] = pixels[(h - 1 - y) * w + x] = pixels[(h - 1 - y) * w + w - 1 - x] = pixel;
                        }
                    }

                    Marshal.Copy(pixels, 0, bits, pixels.Length);
                    PixelPoint dst = new PixelPoint
                    {
                        X = left,
                        Y = top
                    }, size = new PixelPoint
                    {
                        X = w,
                        Y = h
                    }, src = new PixelPoint();
                    Blend blend = new Blend
                    {
                        Alpha = 255,
                        Format = 1
                    };
                    if (!UpdateLayeredWindow(rim, IntPtr.Zero, ref dst, ref size, dc, ref src, 0, ref blend, 2))
                        return false;
                    shape = clip;
                    clip = IntPtr.Zero;
                    return true;
                }
                finally
                {
                    if (row != IntPtr.Zero)
                        DeleteObject(row);
                    if (clip != IntPtr.Zero)
                        DeleteObject(clip);
                    if (prev != IntPtr.Zero)
                        SelectObject(dc, prev);
                    if (bitmap != IntPtr.Zero)
                        DeleteObject(bitmap);
                    if (dc != IntPtr.Zero)
                        DeleteDC(dc);
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)] internal struct Rect {internal int left,top,right,bottom; internal int W{get{return right-left;}} internal int H{get{return bottom-top;}}}
        [StructLayout(LayoutKind.Sequential)] private struct PixelPoint {internal int X,Y;}
        [StructLayout(LayoutKind.Sequential)] private struct BitmapHeader
        {
            internal uint Size; internal int Width,Height; internal ushort Planes,Bits;
            internal uint Compression,ImageBytes; internal int Xppm,Yppm; internal uint Colors,ImportantColors;
            internal static BitmapHeader For(int w,int h){return new BitmapHeader{Size=40,Width=w,Height=-h,Planes=1,Bits=32};}
        }
        [StructLayout(LayoutKind.Sequential)] private struct MonitorData
        {internal int Size;internal Rect Monitor,Work;internal uint Flags;}
        [StructLayout(LayoutKind.Sequential,Pack=1)] private struct Blend {internal byte Op,Flags,Alpha,Format;}
        [StructLayout(LayoutKind.Sequential)] private struct Msg {internal IntPtr hwnd;internal uint message;internal IntPtr wParam,lParam;internal uint time;internal PixelPoint pt;internal uint priv;}
        [StructLayout(LayoutKind.Sequential)] private struct MinMax {internal PixelPoint reserved,max,maxPos,minSize,maxSize;}
        [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern int GetMessageW(out Msg msg,IntPtr hwnd,uint first,uint last);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool TranslateMessage(ref Msg msg);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr DispatchMessageW(ref Msg msg);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern void PostQuitMessage(int code);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern int GetSystemMetrics(int key);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr MonitorFromRect(ref Rect b,uint flags);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool EnableWindow(IntPtr hwnd,bool enable);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern bool SetWindowTextW(IntPtr hwnd,string title);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr SetWindowLongPtrW(IntPtr hwnd,int index,IntPtr value);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool ShowWindow(IntPtr hwnd,int cmd);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern IntPtr CreateWindowExW(uint ex,string cls,string title,uint style,int x,int y,int w,int h,IntPtr owner,IntPtr id,IntPtr module,IntPtr param);
        [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern IntPtr GetModuleHandleW(string module);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern IntPtr CreateRoundRectRgn(int x,int y,int right,int bottom,int w,int h);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern int SetWindowRgn(IntPtr hwnd,IntPtr region,bool redraw);
        [DllImport("gdi32.dll")]private static extern bool DeleteObject(IntPtr obj);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern IntPtr CreateDIBSection(IntPtr dc,ref BitmapHeader info,uint usage,out IntPtr bits,IntPtr section,uint offset);
        [DllImport("gdi32.dll")]private static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern IntPtr CreateRectRgn(int x,int y,int right,int bottom);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern bool SetRectRgn(IntPtr region,int left,int top,int right,int bottom);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern int CombineRgn(IntPtr dest,IntPtr a,IntPtr b,int op);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool UpdateLayeredWindow(IntPtr hwnd,IntPtr target,ref PixelPoint pos,ref PixelPoint size,IntPtr source,ref PixelPoint origin,uint key,ref Blend blend,uint flags);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern bool DeleteDC(IntPtr dc);
        [DllImport("user32.dll")]private static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr GetWindow(IntPtr hwnd,uint cmd);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool GetMonitorInfoW(IntPtr monitor,ref MonitorData data);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern IntPtr GetStockObject(int index);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern uint SetDCBrushColor(IntPtr dc,uint colour);
        [DllImport("user32.dll",ExactSpelling=true,EntryPoint="FillRect")]private static extern int PaintRim(IntPtr dc,ref Rect area,IntPtr brush);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool GetClientRect(IntPtr hwnd,out Rect rect);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern bool GetCursorPos(out PixelPoint point);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool ReleaseCapture();
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr SendMessageW(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr SetActiveWindow(IntPtr hwnd);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern bool PostMessageW(IntPtr window,uint msg,IntPtr w,IntPtr l);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern UIntPtr SetTimer(IntPtr window,UIntPtr id,uint interval,IntPtr proc);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern bool KillTimer(IntPtr window,UIntPtr id);
        [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr CreateDialogIndirectParamW(IntPtr module,IntPtr data,IntPtr owner,DialogProc cb,IntPtr arg);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [DllImport("ole32.dll",ExactSpelling=true,SetLastError=true)]private static extern int CoInitializeEx(IntPtr reserved,uint flags);
        [DllImport("ole32.dll",ExactSpelling=true,SetLastError=true)]private static extern void CoUninitialize();
        [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern bool CloseClipboard();
        [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern bool EmptyClipboard();
        [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr SetClipboardData(uint format,IntPtr data);
        [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr GetClipboardData(uint format);
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr GlobalAlloc(uint flags,UIntPtr bytes);
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr GlobalLock(IntPtr h);
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]private static extern bool GlobalUnlock(IntPtr h);
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr GlobalFree(IntPtr h);
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr LoadLibraryExW([MarshalAs(UnmanagedType.LPWStr)]string path,IntPtr file,uint flags);
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr GetProcAddress(IntPtr module,[MarshalAs(UnmanagedType.LPStr)]string name);
        // Only inert, escaped page content crosses the warm bridge. CSS and JS load once.
        private const string LiveDocument=@"<!doctype html>
<html lang=""ru"">
<head>
<meta charset=""utf-8"">
<meta name=""viewport"" content=""width=device-width,initial-scale=1,viewport-fit=cover"">
<meta name=""color-scheme"" content=""light"">
<meta http-equiv=""Content-Security-Policy"" content=""default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src data:; connect-src 'none'; base-uri 'none'; form-action 'none'""><title>@TITLE@</title>
<style>
:root{--ink:#282632;--soft:#605d6d;--muted:#777382;--line:#dfdce5;--fine:#eae8ee;--bg:#f7f6fa;--paper:#fff;--lav:#f0eaf9;--lavline:#bca8d5;--accent:#70548d;--accent2:#5d4479;--ui:""Segoe UI Variable Text"",""Segoe UI"",-apple-system,BlinkMacSystemFont,Inter,Arial,sans-serif;color-scheme:light;font:16px/1.42 var(--ui);color:var(--ink);background:#e4e3eb;font-synthesis:none}
*{box-sizing:border-box}body{margin:0;min-height:100vh;min-height:100dvh;background:radial-gradient(ellipse at 85% 15%,#e2dfef 0,transparent 55%),radial-gradient(ellipse at 0 90%,#d8dbe6 0,transparent 56%),#eae9ef;-webkit-font-smoothing:antialiased}
[hidden]{display:none!important}button,input{font:inherit;color:inherit}button{cursor:pointer;-webkit-tap-highlight-color:transparent}button:disabled{cursor:default}button:not(:focus-visible){outline:0}button:focus-visible,[tabindex]:focus-visible{outline:1px solid var(--accent);outline-offset:0}::selection{background:#e4d8f3;color:#31283c}button svg{pointer-events:none}.icons{position:absolute;width:0;height:0;overflow:hidden}.ic{width:20px;height:20px;flex:none;fill:none;stroke:currentColor;stroke-width:1.65;stroke-linecap:round;stroke-linejoin:round}
.scene{min-height:100vh;min-height:100dvh;display:flex;align-items:center;justify-content:center;padding:clamp(14px,3.6vmin,42px)}
.window{width:min(100%,1064px);height:min(724px,calc(100dvh - clamp(28px,7.2vmin,84px)));max-height:100dvh;display:flex;flex-direction:column;overflow:hidden;background:var(--bg);border:1px solid #d1ced9;border-radius:26px;box-shadow:0 28px 80px -28px #39334555,0 6px 20px -10px #36303e29,0 1px 0 #ffffffed inset}
.bar{display:flex;align-items:center;gap:11px;min-height:63px;padding:0 23px;border-bottom:1px solid var(--fine);background:rgba(255,255,255,.48);flex:none}
.appmark{height:34px;width:34px;border-radius:10px;display:grid;place-items:center;background:linear-gradient(145deg,#f6f4f9,#e7e2ef);border:1px solid #dcd6e6;color:#5f506f}.appmark .ic{width:22px;height:22px}.appname{font-weight:675;letter-spacing:-.025em;font-size:1.01rem}.version,.project{font-size:.76rem;font-weight:520;color:var(--muted)}.version{padding:3px 7px;background:#eeedf3;border:1px solid #e4e1ea;border-radius:6px;font-variant-numeric:tabular-nums;white-space:nowrap}.author{font-size:.76rem;color:var(--muted)}.spacer{flex:1}.refmark{font-size:.73rem;color:var(--soft);letter-spacing:.015em}.round{width:33px;height:33px;padding:0;border-radius:50%;display:grid;place-items:center;border:1px solid var(--line);background:var(--paper);transition:background .16s,border-color .16s}.round .ic{width:15px;height:15px;stroke-width:1.9}
.scroller{min-height:0;overflow:auto;overscroll-behavior:contain;flex:1;scrollbar-width:thin;scrollbar-color:#cbc6d5 transparent;padding:25px 26px 20px;scroll-padding:14px}
.layout{display:grid;grid-template-columns:minmax(320px,1.17fr) minmax(292px,1fr);gap:16px;align-items:start}.flow{min-width:0;border:1px solid var(--line);border-radius:19px;background:var(--paper);overflow:clip;box-shadow:0 2px 5px #342b4204}.stage+.stage{border-top:1px solid var(--fine)}
.stephead{width:100%;min-height:55px;background:transparent;border:0;display:flex;align-items:center;gap:11px;text-align:left;padding:14px 18px;color:var(--ink);transition:background .15s}.stephead:focus-visible{outline-offset:-1px}.num{font-size:.72rem;font-weight:650;letter-spacing:.045em;font-variant-numeric:tabular-nums;border-radius:8px;width:28px;height:27px;display:grid;place-items:center;flex:0 0 auto;color:#655c72;background:#f2f0f5;border:1px solid #e7e3ec}.stephead .stepname{font-weight:625;font-size:.94rem;letter-spacing:-.012em}.stephead .sum{margin-left:auto;text-align:right;color:var(--soft);font-size:.79rem;white-space:nowrap;text-overflow:ellipsis;overflow:hidden;max-width:51%}.stephead>.ic{width:14px;height:14px;color:#807989}.stage.open .stephead>.ic{transform:rotate(180deg)}.stage.open .num{background:#eee8f6;border-color:#dfd3ed;color:var(--accent2)}.stephead:disabled{color:#797582}.stephead:disabled .num{color:#85818c;background:#f7f6f8}.stephead:disabled>.ic{width:13px;height:13px}.stage.open .stephead{padding-bottom:6px}.stepbody{padding:5px 18px 19px}.stepbody:not([hidden]){animation:enter .18s ease-out}
h1,h2,h3,p,figure{margin:0}h1,h2{font-size:clamp(1.5rem,2.1vw,1.88rem);line-height:1.16;letter-spacing:-.042em;font-weight:655;text-wrap:balance}.lead{margin:7px 0 15px;color:var(--soft);font-size:.92rem}.choices{display:grid;grid-template-columns:minmax(0,1fr);gap:7px}.choice{width:100%;min-height:46px;background:#fff;border:1px solid var(--line);border-radius:12px;display:flex;align-items:center;gap:11px;padding:9px 13px;text-align:left;font-weight:580;font-size:.96rem;transition:background .16s,border-color .16s,box-shadow .16s}.choice>.ic:first-child{width:21px;height:21px;color:#5c5867}.choice .end{margin-left:auto;display:grid;place-items:center;width:17px;height:17px;border-radius:50%;color:transparent;border:1px solid #d5d1dc}.choice .end .ic{width:13px;height:13px;stroke-width:2}.choice[aria-pressed=true]{background:#f6f4f8;border-color:#aaa3b3}.choice[aria-pressed=true] .end{background:#66606e;border-color:#66606e;color:#fff}
.aside{min-width:0;position:sticky;top:0}.platecard{background:var(--paper);border:1px solid var(--line);border-radius:19px;overflow:hidden;box-shadow:0 2px 5px #342b4205}.platehead{display:flex;align-items:center;justify-content:space-between;gap:10px;padding:16px 17px 12px}.over,.tiny{font-size:.72rem;line-height:1.2;letter-spacing:.095em;text-transform:uppercase;font-weight:650;color:var(--muted)}.platehead h2{font-size:1.14rem;letter-spacing:-.025em;margin-top:3px}.scale{display:flex;align-items:center;gap:5px;font-size:.77rem;font-weight:600;color:#666171;border:1px solid #e6e3eb;border-radius:7px;padding:4px 7px}.scale .ic{width:15px;height:15px}.viewport{position:relative;border-block:1px solid var(--fine);background-color:#f7f7fa;background-image:radial-gradient(circle,#b5b0c255 .8px,transparent .95px);background-size:13px 13px;overflow:hidden}
.drawing{width:100%;height:clamp(164px,23vh,209px);display:block;color:#494451;touch-action:manipulation;user-select:none}.drawing .vector,.drawing .hitline,.drawing .holeline{vector-effect:non-scaling-stroke}.drawing .vector,.drawing .holeline{fill:none;stroke:#4c4757;stroke-width:1.65;stroke-linejoin:round;stroke-linecap:round;pointer-events:none}.drawing .hitline{fill:none;stroke:transparent;stroke-width:15;pointer-events:stroke;cursor:pointer}.drawing .edgegroup{pointer-events:none}.drawing[data-interact=""edges""] .edgegroup{pointer-events:auto}.drawing:not([data-interact=""edges""]) .hitline{pointer-events:none}.drawing[data-interact=""edges""] .edgegroup:hover .vector,.drawing[data-interact=""edges""] .edgegroup:focus-visible .vector{stroke:#a782c8;stroke-width:3}.drawing .edgegroup.marked .vector,.drawing .edgegroup.marked .holeline{stroke:#88659f;stroke-width:3}.drawing .facepick{pointer-events:none}.drawing[data-interact=""face""] .facepick{pointer-events:visiblePainted;cursor:pointer}.drawing[data-interact=""face""] .facepick:hover,.drawing[data-interact=""face""] .facepick:focus-visible{fill:#d5c6e6}.drawing .facepick.marked{fill:#d8cbe6}.drawing.flat .bodyDepth{display:none}.drawing .rim{transition:transform .18s}.drawing.flat .rim{transform:none}.drawing:not(.flat) .rim{transform:matrix(.97,-.09,.12,.91,-3,24)}.drawing .axis{fill:none;stroke:#97929f;stroke-width:1;stroke-linecap:round}.drawing .datum{font:8px var(--ui);fill:#928b9e}.swatch{width:11px;height:3px;border-radius:2px;background:#706879;flex:none}.swatch.accent{background:#9472ad}.legend{display:flex;align-items:center;gap:7px;font-size:.77rem;color:var(--soft);padding:10px 17px;min-height:38px}.legend span:last-child{margin-left:auto;font-variant-numeric:tabular-nums}
.modelinfo{padding:13px 17px 15px;border-top:1px solid var(--fine);display:flex;align-items:center;gap:10px}.fileglyph{height:35px;width:32px;display:grid;place-items:center;color:#6c6575;background:#f6f5f8;border:1px solid var(--fine);border-radius:9px}.fileglyph .ic{width:17px;height:17px}.modelinfo small{display:block;font-size:.73rem;color:var(--muted);margin-top:2px}.modelinfo strong{font-weight:600;font-size:.87rem}.aside-note{padding:12px 5px 0;color:var(--muted);font-size:.78rem;display:flex;gap:7px;align-items:flex-start}.aside-note .ic{width:14px;height:14px;margin-top:2px}
.picktools,.details{border:1px solid #e3ddea;border-radius:12px;padding:12px;margin-top:11px;background:#f9f7fb}.picktools .intro,.details p{font-size:.84rem;color:var(--soft);line-height:1.48}.picktools strong{color:var(--ink)}.pickcount{margin-top:7px;font-size:.81rem;color:var(--accent2);font-weight:580}.miniactions{display:flex;align-items:center;gap:7px;flex-wrap:wrap;margin-top:10px}.smallbtn,.btn{border:1px solid #d7d3dd;border-radius:10px;background:#fff;transition:background .16s,border-color .16s;line-height:1.24;font-weight:560}.smallbtn{min-height:33px;padding:5px 10px;font-size:.8rem}.btn{min-height:40px;padding:8px 15px;font-size:.9rem}.mutelink{background:transparent;border:0;color:var(--soft);font-size:.8rem;padding:6px 3px}.smallbtn:disabled,.btn:disabled{background:#f4f3f6;color:#8d8994;border-color:#e2dfe6}.picktools label,.field label{display:block;font-size:.84rem;font-weight:615;margin-bottom:5px}.picktools label{margin-top:10px}.notice,.err{font-size:.81rem;color:var(--accent2);margin-top:9px}.err{color:#97444f}.fields{display:grid;gap:12px;margin-top:13px}.inputbox,.selectbar{border:1px solid #d5d1dc;border-radius:10px;background:#fff;display:flex;align-items:center;gap:8px}.inputbox:focus-within{border-color:var(--accent)}.inputbox input{min-height:40px;width:100%;min-width:0;border:0;background:transparent;outline:none;padding:7px 11px;font-size:.93rem}.suffix{color:var(--muted);font-size:.82rem;padding-right:11px}.selectbar{width:100%;padding:8px 11px;min-height:39px;text-align:left;font-size:.9rem;justify-content:space-between;font-weight:540}.selectbar>.ic{width:13px;height:13px}.selectwrap{position:relative;min-width:0}.optlist{list-style:none;padding:4px;margin:5px 0 0;max-height:165px;overflow:auto;border:1px solid var(--line);border-radius:11px;background:#fff;scrollbar-width:thin}.optlist li{display:block}.opt{display:flex;align-items:center;justify-content:space-between;gap:6px;border:0;background:white;color:var(--ink);border-radius:7px;width:100%;padding:6px 8px;text-align:left;min-height:30px;font-size:.85rem}.opt[aria-selected=true]{font-weight:650;background:#f4f1f7}.opt .ic{width:14px;height:14px}.subtle{font-size:.78rem;color:var(--muted);margin-top:6px}.masknote{margin-top:10px;font-size:.84rem;color:var(--soft)}
.dockwrap{padding:0 12px 12px;flex:none}.dock{border:1px solid var(--line);border-radius:16px;background:#eeedf3d9;display:flex;align-items:center;gap:8px;padding:9px 10px 9px 15px;box-shadow:0 1px 1px #fff8 inset;backdrop-filter:blur(12px)}.dockhint{min-width:0;flex:1;display:flex;align-items:center;gap:8px;font-size:.81rem;color:var(--soft)}.dockhint .ic{width:16px;height:16px}.dockhint span{overflow:hidden;text-overflow:ellipsis;white-space:nowrap}.btn.export{display:inline-flex;align-items:center;justify-content:center;gap:7px;font-weight:630}.btn.export:not(:disabled){background:#46414f;color:#fff;border-color:#46414f}.btn.export .ic{width:16px;height:16px}.endpanel{border:1px solid var(--line);border-radius:17px;background:#fff;text-align:center;padding:26px 18px}.endpanel .bigicon{display:grid;place-items:center;margin:0 auto 12px;width:42px;height:42px;border-radius:13px;background:#f0ebf6;color:var(--accent)}.endpanel p{font-size:.92rem;color:var(--soft);margin:9px auto 14px;max-width:440px}.endpanel code{font:inherit;overflow-wrap:anywhere;color:var(--ink)}.endpanel .smallbtn{margin:3px}.closed{margin:auto;max-width:335px}.resultline{font-size:.83rem;line-height:1.55;margin:9px 0;overflow-wrap:anywhere}.sr{position:absolute;width:1px;height:1px;margin:-1px;overflow:hidden;clip-path:inset(50%);white-space:nowrap;padding:0;border:0}
@media(hover:hover){.choice:hover,.round:hover,.btn:not(:disabled):hover,.smallbtn:not(:disabled):hover,.opt:hover,.selectbar:hover{background:#eee6f7;border-color:#b8a2d0;color:#42344f}.btn.export:not(:disabled):hover{background:#e7d9f5;color:#42344f;border-color:#b8a2d0}.stephead:not(:disabled):hover{background:#f6f2fa}.mutelink:hover{text-decoration:underline}}
@keyframes enter{from{opacity:.4;transform:translateY(3px)}to{opacity:1;transform:none}}
@media(max-width:780px){.scroller{padding:17px 16px 16px}.layout{gap:10px;grid-template-columns:minmax(300px,1.12fr) minmax(235px,.88fr)}.bar{padding:0 17px}.stephead{padding-inline:13px}.stepbody{padding-inline:13px}.platehead,.legend,.modelinfo{padding-inline:13px}.stephead .sum{max-width:44%}}
@media(max-width:650px){.scene{padding:8px;align-items:center}.window{height:calc(100dvh - 16px);border-radius:20px}.bar{min-height:52px;padding:0 12px;gap:8px}.refmark{display:none}.author{font-size:.69rem}.round{width:29px;height:29px}.appmark{width:29px;height:29px}.appname{font-size:.92rem}.scroller{padding:12px 10px}.layout{grid-template-columns:minmax(0,1fr);gap:11px}.aside{position:static}.drawing{height:158px}.aside-note{display:none}.dockwrap{padding:0 6px 6px}.dock{padding:7px;border-radius:13px;gap:6px}.dockhint{font-size:.74rem;gap:4px}.dockhint .ic{display:none}.btn{padding:7px 10px;min-height:36px;font-size:.81rem}.btn.export .ic{display:none}.stage+.stage{border-top:1px solid var(--fine)}.stephead{min-height:46px}.platehead{padding-block:10px}.modelinfo{padding-block:9px}.legend{min-height:29px;padding-block:6px}}
@media(max-width:380px){.author{display:none}.scene{padding:3px}.window{height:calc(100dvh - 6px)}.bar{padding-inline:10px}.dockhint{font-size:.70rem}.dockhint span{max-width:108px}}
@media(prefers-reduced-motion:reduce){*,*::before,*::after{animation:none!important;transition:none!important;scroll-behavior:auto!important}}
.choice:disabled{background:#faf9fb;color:#898491;border-color:#e8e5eb}.choice:disabled>.ic:first-child{color:#93909b}.choice:disabled .end{border-color:#e2dfe6}.flow:has(.picktools:not([hidden])) .stepbody{padding-bottom:15px}.picktools .platecard{margin-top:10px}.picktools .modelinfo{display:none}.picktools .platehead{padding-block:8px}.picktools .drawing{height:155px}.picktools .aside-note{display:none}#asideHome{min-width:0}.drawing[data-interact=""edges""][data-surface=""yes""] .facepick{pointer-events:visiblePainted;cursor:pointer}.drawing[data-interact=""edges""][data-surface=""yes""] .facepick:hover{fill:#dfd4ea}#changeView{min-height:38px;flex:none}.dock #changeView:not([hidden])+.dockhint{margin-left:4px}#fileEdit{margin:0 0 3px}@media(max-width:650px){.dock:has(#changeView:not([hidden])) .dockhint{display:none}#changeView{margin-right:auto;min-height:35px;font-size:.76rem}}.refmark::before{content:"""";width:4px;height:4px;border-radius:50%;display:inline-block;margin:0 6px 2px 0;background:#ad9fbe}
/* The HWND is the reference window itself, not the reference desktop behind it. */
html,body{height:100%;overflow:hidden;background:var(--bg)}.scene{min-height:0;height:100%;padding:0}.window{width:100%;height:100%;max-height:none;box-shadow:none;border:0;border-radius:0}
.bar{user-select:none}.drawing{touch-action:none}.drawing:focus-visible{outline-offset:-1px}.viewlink{border:0;background:transparent;color:var(--accent2);padding:3px 4px;font-size:inherit;border-radius:4px;text-decoration:underline;text-underline-offset:2px}.viewlink:hover{background:var(--lav)}.modelinfo strong{overflow-wrap:anywhere}.sidegrab{position:fixed;z-index:10}.sidegrab[data-r=""1""],.sidegrab[data-r=""2""]{width:4px;top:8px;bottom:8px;cursor:ew-resize}.sidegrab[data-r=""1""]{left:0}.sidegrab[data-r=""2""]{right:0}.sidegrab[data-r=""3""],.sidegrab[data-r=""6""]{height:4px;left:8px;right:8px;cursor:ns-resize}.sidegrab[data-r=""3""]{top:0}.sidegrab[data-r=""6""]{bottom:0}.sidegrab.corner{width:10px;height:10px}.sidegrab[data-r=""4""]{top:0;left:0;cursor:nwse-resize}.sidegrab[data-r=""5""]{top:0;right:0;cursor:nesw-resize}.sidegrab[data-r=""7""]{bottom:0;left:0;cursor:nesw-resize}.sidegrab[data-r=""8""]{bottom:0;right:0;cursor:nwse-resize}

.repick{margin:0 0 12px}.face-action{justify-self:start}
/* Only the inner content scrolls. HTML never requests new frame bounds on a tab change. */
html,body{position:fixed;inset:0;margin:0;min-height:0;min-width:0;width:100%;height:100%;overflow:hidden}
.scene,.window{min-width:0;min-height:0;max-width:100%;max-height:100%;width:100%;height:100%;padding:0;overflow:hidden}
.scroller{flex:1 1 0;min-width:0;min-height:0;overflow-y:auto;overflow-x:hidden;scrollbar-gutter:stable}
@supports not (scrollbar-gutter:stable){.scroller{overflow-y:scroll}}
.dockwrap{min-width:0}.sidegrab{z-index:900;touch-action:none;user-select:none;pointer-events:auto}
.sidegrab[data-r=""1""],.sidegrab[data-r=""2""]{width:6px;top:19px;bottom:19px}
.sidegrab[data-r=""3""],.sidegrab[data-r=""6""]{height:7px;left:22px;right:22px}
.sidegrab.corner{width:24px;height:22px}.sidegrab[data-r=""8""]::after{content:"""";position:absolute;right:4px;bottom:3px;width:10px;height:10px;background:repeating-linear-gradient(135deg,transparent 0 3px,#a29aab 3px 4px);clip-path:polygon(100% 0,100% 100%,0 100%);pointer-events:none}
.platehead .plate-actions{display:flex;align-items:center;gap:6px}.toolbtn,.rulekeys button,.markmenu button{border:1px solid var(--line);background:#fff;color:var(--ink);font:inherit}
.toolbtn{width:31px;height:30px;display:grid;place-items:center;border-radius:8px}.toolbtn svg{width:16px;height:16px}
.rulekeys{display:flex;flex-wrap:wrap;gap:5px}.rulekeys button{border-radius:7px;padding:5px 8px;line-height:1.2;font-size:.76rem}
.rulekeys button[aria-pressed=true]{border-color:#84768f;box-shadow:inset 0 0 0 1px #84768f}
.rulekeys button:hover,.toolbtn:hover,.markmenu button:hover,.markmenu button.active{background:var(--lav);border-color:var(--lavline)}
.ruletools{padding:8px 13px 10px;border-top:1px solid var(--fine);display:grid;gap:6px;min-width:0}.ruletools label{font-size:.79rem;font-weight:620}.ruletools .selectbar{min-height:31px;font-size:.82rem}.ruletools .optlist{max-height:145px}
.preview-pick{display:flex;flex-wrap:wrap;gap:7px;align-items:center;padding:8px 13px;border-top:1px solid var(--fine)}.widehelp{padding:8px 13px;font-size:.81rem;color:var(--soft)}.preview-pick small{margin-right:auto;color:var(--soft)}
.layout.zoomplate{display:block}.zoomplate .flow{display:none}.zoomplate .aside{position:static}
.zoomplate .drawing{height:clamp(185px,calc(100dvh - 295px),1000px)}.zoomplate:has(.ruletools:not([hidden])) .drawing{height:clamp(165px,calc(100dvh - 435px),900px)}
@media(max-height:550px){.zoomplate .aside-note,.zoomplate .modelinfo{display:none}.zoomplate .drawing{height:clamp(140px,calc(100dvh - 230px),490px)}.zoomplate:has(.ruletools:not([hidden])) .drawing{height:clamp(135px,calc(100dvh - 315px),425px)}}
.markmenu{position:fixed;z-index:850;display:grid;grid-template:repeat(3,32px)/repeat(3,32px);padding:3px;gap:1px;margin:0;border:1px solid #bcb6c5;background:#faf9fc;border-radius:7px;box-shadow:0 4px 14px #27203230;user-select:none;touch-action:none}
.markmenu button,.markmenu .hub{display:grid;place-items:center;padding:3px;border-radius:4px}.markmenu button{border-color:transparent;background:transparent}.markmenu button.active{border-color:#bbaacb}.markmenu svg{width:24px;height:24px;pointer-events:none}.markmenu .hub{color:#655d6c;pointer-events:none}
.markhint{position:fixed;z-index:851;max-width:calc(100% - 16px);background:#fff;color:#29262f;border:1px solid var(--line);padding:3px 7px;border-radius:5px;font-size:12px;pointer-events:none}

.drawing,.drawing:active,.markmenu[data-pointer]{cursor:url(""data:image/svg+xml,%3Csvg%20xmlns%3D%22http%3A%2F%2Fwww.w3.org%2F2000%2Fsvg%22%20width%3D%2232%22%20height%3D%2232%22%20viewBox%3D%220%200%2032%2032%22%3E%3Cpath%20d%3D%22M1%2016h11m8%200h11M16%201v11m0%208v11M12%207a10%2010%200%200%200-5%205m0%208a10%2010%200%200%200%205%205m8%200a10%2010%200%200%200%205-5%22%20stroke%3D%22white%22%20stroke-width%3D%223%22%20stroke-linecap%3D%22round%22%20stroke-linejoin%3D%22round%22%20fill%3D%22none%22%2F%3E%3Cpath%20d%3D%22M1%2016h11m8%200h11M16%201v11m0%208v11M12%207a10%2010%200%200%200-5%205m0%208a10%2010%200%200%200%205%205m8%200a10%2010%200%200%200%205-5%22%20stroke%3D%22%2319191c%22%20stroke-width%3D%221.25%22%20stroke-linecap%3D%22round%22%20stroke-linejoin%3D%22round%22%20fill%3D%22none%22%2F%3E%3C%2Fsvg%3E"") 16 16,crosshair}.drawing[data-hit=""edge""]{cursor:url(""data:image/svg+xml,%3Csvg%20xmlns%3D%22http%3A%2F%2Fwww.w3.org%2F2000%2Fsvg%22%20width%3D%2232%22%20height%3D%2232%22%20viewBox%3D%220%200%2032%2032%22%3E%3Cpath%20d%3D%22M1%2016h11m8%200h11M16%201v11m0%208v11M12%207a10%2010%200%200%200-5%205m0%208a10%2010%200%200%200%205%205m8%200a10%2010%200%200%200%205-5M21%204h8v7h-6V8h-3z%22%20stroke%3D%22white%22%20stroke-width%3D%223%22%20stroke-linecap%3D%22round%22%20stroke-linejoin%3D%22round%22%20fill%3D%22none%22%2F%3E%3Cpath%20d%3D%22M1%2016h11m8%200h11M16%201v11m0%208v11M12%207a10%2010%200%200%200-5%205m0%208a10%2010%200%200%200%205%205m8%200a10%2010%200%200%200%205-5M21%204h8v7h-6V8h-3z%22%20stroke%3D%22%2319191c%22%20stroke-width%3D%221.25%22%20stroke-linecap%3D%22round%22%20stroke-linejoin%3D%22round%22%20fill%3D%22none%22%2F%3E%3C%2Fsvg%3E"") 16 16,crosshair}.drawing[data-hit=""face""]{cursor:url(""data:image/svg+xml,%3Csvg%20xmlns%3D%22http%3A%2F%2Fwww.w3.org%2F2000%2Fsvg%22%20width%3D%2232%22%20height%3D%2232%22%20viewBox%3D%220%200%2032%2032%22%3E%3Cpath%20d%3D%22M1%2016h11m8%200h11M16%201v11m0%208v11M12%207a10%2010%200%200%200-5%205m0%208a10%2010%200%200%200%205%205m8%200a10%2010%200%200%200%205-5M20%208l5-5%206%203-5%205z%22%20stroke%3D%22white%22%20stroke-width%3D%223%22%20stroke-linecap%3D%22round%22%20stroke-linejoin%3D%22round%22%20fill%3D%22none%22%2F%3E%3Cpath%20d%3D%22M1%2016h11m8%200h11M16%201v11m0%208v11M12%207a10%2010%200%200%200-5%205m0%208a10%2010%200%200%200%205%205m8%200a10%2010%200%200%200%205-5M20%208l5-5%206%203-5%205z%22%20stroke%3D%22%2319191c%22%20stroke-width%3D%221.25%22%20stroke-linecap%3D%22round%22%20stroke-linejoin%3D%22round%22%20fill%3D%22none%22%2F%3E%3C%2Fsvg%3E"") 16 16,crosshair}
/* Show each choice with its effect. Keep the original SmartBook spacing and type. */
#body1 h1{margin-bottom:15px}
.choiceLabel{flex:1;min-width:0;line-height:1.25}
.choiceLabel small{display:block;font-size:.81rem;line-height:1.35;font-weight:400;color:var(--soft);margin-top:3px}
.choice .count{font-size:.78rem;font-weight:600;font-variant-numeric:tabular-nums;color:var(--accent2);white-space:nowrap}
.choice>.ic:first-child,.choice .end{flex-shrink:0}
.choice[aria-pressed=true]{background:#f3edf9;border-color:#b8a2d0}
.choice[aria-pressed=true] .end{background:#73568e;border-color:#73568e}
#body2 .sourceLine{display:flex;align-items:center;justify-content:space-between;gap:8px;flex-wrap:wrap;margin:9px 0 13px}
#dirText{margin:0;flex:1 1 180px;font-size:.85rem}
#repickFace,#fileEdit{margin:0}
#body2 .picktools{margin:0}
#body2 .pickcount{margin:12px 0;font-weight:600}
#body2 .miniactions{gap:12px}
#body2 [data-accept]:not(:disabled){background:#ede4f6;border-color:#bfaad3;color:#49335b}
#fileMode{font-size:.88rem}
#fileEdit{margin-bottom:12px}
#head2 .sum{max-width:62%}
#head2 .stepname{white-space:nowrap}
#legend{min-width:0;font-variant-numeric:tabular-nums}
#viewToggle{flex-shrink:0}
@media(min-width:781px) and (min-height:630px){.layout:not(.zoomplate) .platecard:not(:has(.ruletools:not([hidden]))) .drawing{height:clamp(198px,32vh,330px)}}
@media(max-width:780px){.choice{padding:9px 10px;gap:8px}.choiceLabel small{font-size:.77rem}.choice .count{font-size:.75rem}.stephead .sum{min-width:0}#head2 .sum{max-width:50%}}
@media(max-width:380px){.choice>.ic:first-child{display:none}.choice .count{white-space:normal}.stephead{gap:6px}}
#wv-options,#wv-dismiss,#wv-apply{all:unset;box-sizing:border-box;display:inline-flex;align-items:center;justify-content:center;font:600 14px/1.2 Inter,""Segoe UI"",sans-serif;user-select:none;text-align:center;cursor:default}
#wv-options,#wv-dismiss{flex:0 0 auto;width:32px;height:32px;border-radius:10px;color:#575363}
#wv-options{margin-left:auto}#wv-options+.round,#wv-options+#x{margin-left:0}
#wv-options svg,#wv-dismiss svg{display:block;width:19px;height:19px;fill:none;stroke:currentColor;stroke-width:1.8;stroke-linecap:round;stroke-linejoin:round}
#wv-options:hover{background:#ece8f3;color:#614282}#wv-dismiss:hover{color:#a53949;background:#f8e8eb}
dialog#wv-dialog{position:fixed;inset:0;display:none;margin:auto;padding:0;box-sizing:border-box;width:min(464px,calc(100vw - 24px));height:auto;max-height:calc(100vh - 22px);max-width:none;min-width:0;min-height:0;overflow:auto;overscroll-behavior:contain;background:#fcfbfe;color:#292635;border:1px solid #ded9e6;border-radius:20px;text-align:left;font:14px/1.45 Inter,""Segoe UI"",sans-serif;box-shadow:0 12px 42px #2b1c451c;user-select:none}
dialog#wv-dialog[open]{display:block;animation:none;height:fit-content}
dialog#wv-dialog::backdrop{background:rgba(42,33,58,.18);backdrop-filter:blur(4px)}
#wv-dialog .wv-top{display:flex;align-items:center;gap:8px;justify-content:space-between;color:#716c7e;padding:9px 14px 9px 21px;border-bottom:1px solid #eae7ee;font:500 12px/1.25 Inter,""Segoe UI"",sans-serif}
#wv-dialog .wv-top span{min-width:0;text-overflow:ellipsis;white-space:nowrap;overflow:hidden}
#wv-dialog .wv-body{padding:18px 21px 19px}
#wv-dialog h2{font:650 21px/1.23 Inter,""Segoe UI"",sans-serif;letter-spacing:-.03em;margin:0 0 7px;color:#292635}
#wv-dialog #wv-note,#wv-inline p,#wv-dialog #wv-alert{font:400 13px/1.47 Inter,""Segoe UI"",sans-serif;letter-spacing:0;margin:0;color:#635e70}
#wv-dialog .wv-line,#wv-inline .wv-line{box-sizing:border-box;display:flex;align-items:flex-start;gap:11px;font:500 14px/1.35 Inter,""Segoe UI"",sans-serif;letter-spacing:0;margin:16px 0 0;padding:13px 12px;border:1px solid #e3dfec;border-radius:13px;background:white;color:#2c2937;cursor:default;text-transform:none}
#wv-dialog .wv-line input,#wv-inline .wv-line input{all:unset;box-sizing:border-box;appearance:none;display:grid;place-items:center;flex:none;width:18px;height:18px;border:1.4px solid #bdb7c9;border-radius:5px;background:#fff;opacity:1;position:static;margin:1px 0 0}
#wv-dialog .wv-line input:checked,#wv-inline .wv-line input:checked{border-color:var(--accent,#71568f);background:var(--accent,#71568f)}
#wv-dialog .wv-line,#wv-inline .wv-line{display:grid;grid-template-columns:18px 1fr}
#wv-dialog .wv-line input,#wv-inline .wv-line input,#wv-dialog .wv-tick,#wv-inline .wv-tick{grid-column:1;grid-row:1}
#wv-dialog .wv-line input::after,#wv-inline .wv-line input::after,#wv-dialog .wv-line input::before,#wv-inline .wv-line input::before{display:none!important}
#wv-dialog .wv-tick,#wv-inline .wv-tick{display:none;width:18px;height:18px;pointer-events:none;stroke:white;fill:none;stroke-linecap:round;stroke-linejoin:round;stroke-width:2;margin-top:1px;z-index:1}
#wv-dialog input:checked+.wv-tick,#wv-inline input:checked+.wv-tick{display:block}
#wv-options[hidden]{display:none}
#wv-dialog .wv-line strong,#wv-inline .wv-line strong{font:600 14px/1.35 Inter,""Segoe UI"",sans-serif;letter-spacing:-.01em}
#wv-dialog .wv-line small,#wv-inline .wv-line small{display:block;color:#746e81;font:400 12px/1.45 Inter,""Segoe UI"",sans-serif;margin-top:3px}
#wv-dialog .wv-actions{display:flex;justify-content:flex-end;margin-top:16px}
#wv-dialog #wv-apply{min-height:37px;min-width:122px;padding:8px 17px;border-radius:11px;background:var(--accent,#71568f);color:white}
#wv-dialog #wv-apply:hover{filter:brightness(.93)}
#wv-dialog :disabled{opacity:.6}
#wv-dialog #wv-alert{margin-top:9px;color:#a33649}
#wv-options:focus-visible,#wv-dialog :focus-visible,#wv-inline .wv-line input:focus-visible{outline:2px solid #8370a5;outline-offset:3px}
#wv-inline p{margin-top:6px;font-size:12px}
@media(max-height:540px){
 #appearance .dialogbar{padding:7px 12px;min-height:40px}
 #appearance .dialoginner{overflow-y:auto;min-height:0}
 #appearance .folderline + p{margin:4px 0 6px;font-size:11px;line-height:1.24}
 #appearance #wv-inline .wv-line strong{font-size:12px}
 #appearance .dialoginner .accentline{min-height:32px}
}
@media(max-height:540px){#appearance .dialoginner{padding:10px 14px 14px}#appearance .dialoginner h2{font-size:18px;margin-bottom:9px}#appearance .dialoginner h3{font-size:13px;margin-block:9px 5px}#appearance .dialoginner #accentHeading{padding-top:8px;margin-top:8px}#appearance #wv-inline .wv-line{margin-top:8px;padding:8px 10px}#appearance #wv-inline p{font-size:11px;line-height:1.32}}
@media(max-height:350px),(max-width:390px){
 #wv-dialog .wv-top{padding:4px 10px 4px 14px}#wv-dialog .wv-body{padding:10px 14px 12px}#wv-dialog h2{font-size:17px;margin-bottom:4px}#wv-dialog #wv-note{font-size:12px;line-height:1.34}#wv-dialog .wv-line{padding:8px 10px;margin-top:9px}#wv-dialog .wv-actions{margin-top:9px}#wv-dialog #wv-apply{min-height:31px}
}
@media(max-height:276px){
 dialog#wv-dialog{max-height:calc(100vh - 10px);width:min(450px,calc(100vw - 14px));border-radius:14px}
 #wv-dialog .wv-body{padding:7px 12px 9px}#wv-dialog .wv-top{padding:2px 10px 2px 12px}
 #wv-dialog .wv-line{padding:7px 9px;gap:8px;margin-top:7px}#wv-dialog .wv-line strong{font-size:12.5px;line-height:1.25}
 #wv-dialog .wv-line small{font-size:11px;line-height:1.2;margin-top:2px}#wv-dialog h2{font-size:16px}
 #wv-dialog #wv-note{line-height:1.3;font-size:11.5px}#wv-dialog .wv-actions{margin-top:7px}
}

</style>
</head>
<body data-key=""@NONCE@"">
<svg class=""icons"" xmlns=""http://www.w3.org/2000/svg"" aria-hidden=""true""><defs><symbol id=""i-layers"" viewBox=""0 0 24 24""><path d=""m3.5 9 8.5-5 8.5 5-8.5 5-8.5-5Z""/><path d=""m3.5 13.2 8.5 5 8.5-5""/></symbol><symbol id=""i-x"" viewBox=""0 0 24 24""><path d=""m6.5 6.5 11 11m0-11-11 11""/></symbol><symbol id=""i-face"" viewBox=""0 0 24 24""><path d=""m3.5 13 6.7-8.5 10.4 4.4-6.8 8.7-10.3-4.6Z""/><path d=""m4 16.5 10 4 6.3-8""/></symbol><symbol id=""i-curves"" viewBox=""0 0 24 24""><path d=""M5 17c2.9-8.7 8.1-3 14-11""/><rect x=""2.8"" y=""15"" width=""4.1"" height=""4.1"" rx="".6""/><rect x=""17.1"" y=""3.8"" width=""4.1"" height=""4.1"" rx="".6""/></symbol><symbol id=""i-eye"" viewBox=""0 0 24 24""><path d=""M2.2 12s3.5-6.3 9.8-6.3 9.8 6.3 9.8 6.3-3.5 6.3-9.8 6.3S2.2 12 2.2 12Z""/><circle cx=""12"" cy=""12"" r=""2.7""/></symbol><symbol id=""i-visible"" viewBox=""0 0 24 24""><path d=""M3.5 7.5 12 3l8.5 4.5v9L12 21l-8.5-4.5Zm0 0L12 12l8.5-4.5M12 12v9""/></symbol><symbol id=""i-outer"" viewBox=""0 0 24 24""><path d=""M5 6h8.2l1.8 2.4h3a3 3 0 0 1 3 3v1.1a3 3 0 0 1-3 3h-3l-1.8 2.4H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2Z""/></symbol><symbol id=""i-down"" viewBox=""0 0 24 24""><path d=""m6 9 6 6 6-6""/></symbol><symbol id=""i-check"" viewBox=""0 0 24 24""><path d=""m5 12 4.1 4.1L19 6.8""/></symbol><symbol id=""i-lock"" viewBox=""0 0 24 24""><rect x=""5.8"" y=""10"" width=""12.4"" height=""10"" rx=""2.2""/><path d=""M8.7 10V7a3.3 3.3 0 0 1 6.6 0v3""/></symbol><symbol id=""i-ruler"" viewBox=""0 0 24 24""><path d=""m3.3 15.3 12-12 5.4 5.4-12 12-5.4-5.4Z""/><path d=""m11.8 7 2 2m-5.6 1.6 2 2""/></symbol><symbol id=""i-file"" viewBox=""0 0 24 24""><path d=""M5.5 4a1.6 1.6 0 0 1 1.6-1.6h6.1L18.8 8v12a1.6 1.6 0 0 1-1.6 1.6H7.1A1.6 1.6 0 0 1 5.5 20Z""/><path d=""M13 2.9v5.4h5.4M8.8 13.2h6.5m-6.5 3h4.4""/></symbol><symbol id=""i-info"" viewBox=""0 0 24 24""><circle cx=""12"" cy=""12"" r=""8.6""/><path d=""M12 11.4v5m0-8.8v.3""/></symbol><symbol id=""i-folder"" viewBox=""0 0 24 24""><path d=""M3 6.8a1.8 1.8 0 0 1 1.8-1.9h4.4l2.2 2.2h7A1.6 1.6 0 0 1 20 8.8v8.3a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Z""/></symbol><symbol id=""i-export"" viewBox=""0 0 24 24""><path d=""M12 4v10m-4-4 4 4 4-4M4.5 14.5v4A1.5 1.5 0 0 0 6 20h12a1.5 1.5 0 0 0 1.5-1.5v-4""/></symbol></defs></svg>
<div class=""scene"">
<article class=""window"" aria-label=""@TITLE@"">
<header class=""bar""><span class=""appmark""><svg class=""ic "" aria-hidden=""true""><use href=""#i-layers""></use></svg></span><span class=""appname"">Экспорт DXF</span><span class=""version"">@VERSION@</span><span class=""author"" id=""author"">@AUTHOR@</span><span class=""spacer""></span><button class=""round"" type=""button"" id=""close"" aria-label=""Закрыть"" title=""Закрыть""><svg class=""ic "" aria-hidden=""true""><use href=""#i-x""></use></svg></button></header>
<main class=""scroller"" id=""scroll"">
<div class=""layout"" id=""layout"">
<div class=""flow"" id=""flow"">
<section class=""stage open"" id=""stage1""><button class=""stephead"" id=""head1"" type=""button"" data-open=""1"" aria-expanded=""true"" aria-controls=""body1""><span class=""num"" aria-hidden=""true"">01</span><span class=""stepname"">Источник геометрии</span><span class=""sum"" id=""sum1""></span><svg class=""ic"" aria-hidden=""true""><use href=""#i-down""></use></svg></button><div id=""body1"" class=""stepbody"">
<h1>Что вывести в DXF?</h1>
<div class=""choices"" aria-label=""Источник геометрии"">
<button type=""button"" class=""choice"" data-method=""face"" aria-pressed=""false""><svg class=""ic"" aria-hidden=""true""><use href=""#i-face""></use></svg><span class=""choiceLabel"">По грани<small>Укажите плоскую грань в NX. Выведите её контур или все рёбра.</small></span><span class=""end"" aria-hidden=""true""><svg class=""ic"" aria-hidden=""true""><use href=""#i-check""></use></svg></span></button>
<button type=""button"" class=""choice"" data-method=""curves"" aria-pressed=""false""><svg class=""ic"" aria-hidden=""true""><use href=""#i-curves""></use></svg><span class=""choiceLabel"">По кривым<small>Соберите свой набор рёбер и кривых в предпросмотре.</small></span><span class=""end"" aria-hidden=""true""><svg class=""ic"" aria-hidden=""true""><use href=""#i-check""></use></svg></span></button>
<button type=""button"" class=""choice"" data-method=""view"" aria-pressed=""false""><svg class=""ic"" aria-hidden=""true""><use href=""#i-eye""></use></svg><span class=""choiceLabel"">По текущему виду<small>Спроецируйте всю видимую модель в выбранном ракурсе.</small></span><span class=""end"" aria-hidden=""true""><svg class=""ic"" aria-hidden=""true""><use href=""#i-check""></use></svg></span></button>
</div><p class=""notice"" id=""note1"" role=""status"" hidden></p>
</div></section>
<section class=""stage"" id=""stage2""><button class=""stephead"" id=""head2"" type=""button"" data-open=""2"" aria-expanded=""false"" aria-controls=""body2"" disabled><span class=""num"" aria-hidden=""true"">02</span><span class=""stepname"">Состав DXF</span><span class=""sum"" id=""sum2""></span><svg class=""ic"" aria-hidden=""true""><use href=""#i-lock""></use></svg></button><div id=""body2"" class=""stepbody"" hidden>
<h2 id=""question2"">Что оставить в проекции?</h2>
<div class=""sourceLine"" id=""sourceLine""><p class=""lead"" id=""dirText""></p><button type=""button"" class=""smallbtn repick"" id=""repickFace"" hidden>Сменить грань в NX…</button></div>
<div class=""choices"" id=""modeChoices"" aria-labelledby=""question2"">
<button type=""button"" class=""choice"" data-mode=""faceOuter"" aria-pressed=""false"" hidden><svg class=""ic"" aria-hidden=""true""><use href=""#i-outer""></use></svg><span class=""choiceLabel"">Внешний контур грани<small>Без отверстий и других внутренних контуров.</small></span><span class=""count"" id=""faceOuterCount""></span><span class=""end"" aria-hidden=""true""><svg class=""ic"" aria-hidden=""true""><use href=""#i-check""></use></svg></span></button>
<button type=""button"" class=""choice"" data-mode=""faceAll"" aria-pressed=""false"" hidden><svg class=""ic"" aria-hidden=""true""><use href=""#i-visible""></use></svg><span class=""choiceLabel"">Все рёбра грани<small id=""insideHint"">Включая отверстия и другие внутренние контуры.</small></span><span class=""count"" id=""faceAllCount""></span><span class=""end"" aria-hidden=""true""><svg class=""ic"" aria-hidden=""true""><use href=""#i-check""></use></svg></span></button>
<button type=""button"" class=""choice"" data-mode=""visible"" aria-pressed=""false"" hidden><svg class=""ic"" aria-hidden=""true""><use href=""#i-visible""></use></svg><span class=""choiceLabel"">Все видимые рёбра<small>Видимые линии модели в этом ракурсе, без скрытых рёбер.</small></span><span class=""end"" aria-hidden=""true""><svg class=""ic"" aria-hidden=""true""><use href=""#i-check""></use></svg></span></button>
<button type=""button"" class=""choice"" data-mode=""outer"" aria-pressed=""false"" hidden><svg class=""ic"" aria-hidden=""true""><use href=""#i-outer""></use></svg><span class=""choiceLabel"">Внешний контур модели<small>Силуэт проекции без внутренних линий и отверстий.</small></span><span class=""end"" aria-hidden=""true""><svg class=""ic"" aria-hidden=""true""><use href=""#i-check""></use></svg></span></button>
</div>
<div class=""picktools"" id=""pick2"" hidden><p class=""intro"" id=""pickHelp2""></p><div id=""slot2""></div><p class=""pickcount"" id=""pickCount2"" aria-live=""polite""></p><div class=""miniactions""><button type=""button"" class=""smallbtn"" data-accept>Принять выбор</button><button type=""button"" class=""mutelink"" data-discard>Отменить выбор</button></div></div><p class=""notice"" id=""note2"" role=""status"" hidden></p>
</div></section>
<section class=""stage"" id=""stage3""><button class=""stephead"" id=""head3"" type=""button"" data-open=""3"" aria-expanded=""false"" aria-controls=""body3"" disabled><span class=""num"" aria-hidden=""true"">03</span><span class=""stepname"">Файл DXF</span><span class=""sum"" id=""sum3""></span><svg class=""ic"" aria-hidden=""true""><use href=""#i-lock""></use></svg></button><div id=""body3"" class=""stepbody"" hidden>
<h2>Параметры файла</h2><p class=""lead"" id=""fileMode""></p><button type=""button"" class=""smallbtn"" id=""fileEdit"" hidden>Изменить набор кривых</button>
<div class=""fields""><div class=""field""><label for=""filename"">Имя файла</label><div class=""inputbox""><input id=""filename"" type=""text"" maxlength=""255"" value="""" autocomplete=""off"" spellcheck=""false"" aria-describedby=""nameHelp""><span class=""suffix"" aria-hidden=""true"">.dxf</span></div><p class=""err"" id=""nameHelp"" hidden></p></div>
<div class=""field selectwrap""><label id=""yearLabel"">Редакция DXF</label><button type=""button"" id=""yearBtn"" class=""selectbar"" aria-haspopup=""listbox"" aria-expanded=""false"" aria-controls=""yearList"" aria-labelledby=""yearLabel yearVal""><span id=""yearVal"">2007 · AC1021</span><svg class=""ic "" aria-hidden=""true""><use href=""#i-down""></use></svg></button><ul class=""optlist"" id=""yearList"" role=""listbox"" aria-labelledby=""yearLabel"" hidden></ul><p class=""subtle"">Выберите версию, которую поддерживает ваша программа или стойка.</p></div></div>
<p class=""notice"" id=""note3"" role=""status"" hidden></p></div></section>
</div>
<div id=""asideHome""><aside class=""aside"" id=""aside"" aria-label=""Предпросмотр контура"">
<figure class=""platecard""><figcaption class=""platehead""><div><div class=""over"">Предпросмотр</div><h2 id=""drawTitle"">Модель детали</h2></div><div class=""plate-actions""><span class=""scale"" title=""Масштаб экспорта""><svg class=""ic "" aria-hidden=""true""><use href=""#i-ruler""></use></svg>1:1</span><button id=""expandModel"" type=""button"" class=""toolbtn"" aria-label=""Развернуть предпросмотр"" title=""Развернуть предпросмотр"" aria-expanded=""false""><svg class=""ic"" viewBox=""0 0 24 24"" aria-hidden=""true""><path id=""expandIcon"" d=""M9 4H4v5m11-5h5v5M4 15v5h5m11-5v5h-5""/></svg></button></div></figcaption>
<div id=""curveTools"" class=""ruletools selectwrap"" hidden><label id=""ruleLabel"">Правило выбора кривых</label><div class=""rulekeys"" role=""group"" aria-label=""Частые правила""><button type=""button"" data-rule=""single"">Одна кривая</button><button type=""button"" data-rule=""tangent"">По касательной</button><button type=""button"" data-rule=""connected"">Связанные</button></div><button class=""selectbar"" type=""button"" id=""ruleBtn"" aria-labelledby=""ruleLabel ruleVal"" aria-haspopup=""listbox"" aria-expanded=""false"" aria-controls=""ruleList""><span id=""ruleVal"">Все правила</span><svg class=""ic"" aria-hidden=""true""><use href=""#i-down""/></svg></button><ul class=""optlist"" id=""ruleList"" role=""listbox"" aria-labelledby=""ruleLabel"" hidden></ul><button id=""nativeRuleFace"" type=""button"" class=""smallbtn face-action"" hidden>Указать грань в NX…</button></div>
<div class=""viewport""><canvas id=""drawing"" class=""drawing"" tabindex=""0"" role=""application"" aria-label=""Деталь NX. Вращение мышью, Shift для сдвига, колесо для масштаба, F8 для выравнивания. Удерживайте правую кнопку для меню вида.""></canvas></div>
<div class=""legend""><span class=""swatch"" id=""swatch""></span><span id=""legend"">Модель в текущем виде</span><button id=""viewToggle"" class=""viewlink"" type=""button"" hidden>К модели</button><span id=""axisLabel"">XYZ</span></div>
<p id=""wideHelp"" class=""widehelp"" aria-live=""polite"" hidden></p><div id=""widePick"" class=""preview-pick"" hidden><small id=""wideCount""></small><button class=""smallbtn"" type=""button"" id=""wideAccept"">Принять выбор</button><button class=""smallbtn"" type=""button"" id=""wideDiscard"">Отменить выбор</button></div>
<div class=""modelinfo""><span class=""fileglyph""><svg class=""ic "" aria-hidden=""true""><use href=""#i-file""></use></svg></span><div><strong id=""partname"">…</strong><small>Открытая модель NX</small></div></div></figure>
<p class=""aside-note""><svg class=""ic "" aria-hidden=""true""><use href=""#i-info""></use></svg><span id=""asideNote"">Колесо — масштаб · ПКМ — меню вида · F8 — выровнять вид.</span></p></aside></div>
</div>
<section class=""endpanel"" id=""done"" hidden><span class=""bigicon""><svg class=""ic "" aria-hidden=""true""><use href=""#i-check""></use></svg></span><h2 tabindex=""-1"" id=""doneTitle"">Заменить существующий DXF?</h2><p>Нажмите «Заменить файл», чтобы перезаписать DXF. Чтобы сохранить оба файла, вернитесь к параметрам и измените имя.</p><div class=""resultline""><strong id=""doneFile""></strong><br><span id=""doneInfo""></span></div><button class=""smallbtn"" id=""backToFile"" type=""button"">Вернуться к параметрам</button><button class=""smallbtn"" id=""again"" type=""button"">Заменить файл</button></section>
</main>
<footer class=""dockwrap"" id=""dock""><div class=""dock""><button class=""smallbtn"" id=""changeView"" type=""button"" hidden>Сменить источник</button><div class=""dockhint""><svg class=""ic "" aria-hidden=""true""><use href=""#i-info""></use></svg><span id=""footText"" aria-live=""polite"">Выберите источник геометрии</span></div><button class=""btn"" id=""cancel"" type=""button"">Отмена</button><button class=""btn export"" id=""go"" type=""button"" disabled><svg class=""ic "" aria-hidden=""true""><use href=""#i-export""></use></svg>Вывести DXF</button></div></footer>
<div class=""sr"" id=""live"" aria-live=""polite""></div>
</article></div>
<div id=""markMenu"" class=""markmenu"" role=""menu"" aria-label=""Управление видом"" hidden></div><div class=""markhint"" id=""markHint"" role=""status"" hidden></div>
<script>
'use strict';
(() => {
  const $=id=>document.getElementById(id), all=(q,el=document)=>Array.from(el.querySelectorAll(q)), ns='http://www.w3.org/2000/svg';
  const svg=(name,attrs)=>{const el=document.createElementNS(ns,name);for(const [a,v] of Object.entries(attrs))el.setAttribute(a,v);return el;};
  const use=(n)=>{const s=svg('svg',{class:'ic','aria-hidden':'true'});s.append(svg('use',{href:'#i-'+n}));return s;};
  const methods={face:'По грани',curves:'По кривым',view:'По текущему виду'};
  const modes={faceOuter:'Внешний контур грани',faceAll:'Все рёбра грани',visible:'Все видимые рёбра',outer:'Внешний контур модели',selected:'Выбранные кривые'};
  const edgeCount=n=>n+' '+(n%100>=11&&n%100<=14?'рёбер':n%10===1?'ребро':n%10>=2&&n%10<=4?'ребра':'рёбер');
  const faceSet=()=>s.mode==='faceOuter'?s.perimeter:s.allEdges;
  const summary=()=>s.method==='curves'?'Выбрано: '+s.curves.size:(modes[s.mode]||'')+(s.method==='face'&&s.mode?' · '+edgeCount(faceSet().size):'');
  const rules=[
    ['single','Single Curve','Одиночная кривая'],['connected','Connected Curves','Связанные кривые'],['tangent','Tangent Curves','Касательные кривые'],['feature','Feature Curves','Кривые элемента'],['face','Face Edges','Рёбра грани'],['outer','Outer Edges of Faces','Внешние рёбра грани'],['rib','Rib Top Face Edges','Верхние рёбра нервюры'],['sheet','Sheet Edges','Рёбра листового тела'],['body','Body Edges','Рёбра тела'],['region','Region Boundary Curves','Граница области'],['convex','Tangent Edges · Same Convexity','Касательные рёбра одной выпуклости']
  ];
  const blank=()=>({method:null,face:0,perimeter:new Set(),allEdges:new Set(),mode:null,curves:new Set(),stage:1,pick:null,draft:new Set(),rule:'single',name:'',year:0,list:null,screen:'menu',notes:['','','','']});
  let s=blank(),expanded=false;
  const narrow=matchMedia('(max-width:650px)'), ruleRow=()=>rules.find(x=>x[0]===s.rule);
  const firstOK=()=>s.method==='view'||s.method==='face'&&!!s.face||s.method==='curves';
  const validMode=m=>s.method==='face'?m==='faceOuter'||m==='faceAll':s.method==='view'?m==='visible'||m==='outer':s.method==='curves'&&m==='selected';
  const secondOK=()=>firstOK()&&validMode(s.mode)&&(s.method==='curves'?s.curves.size>0:s.method==='face'?faceSet().size>0:true);
  const cleanName=()=>s.name.trim().replace(/\.dxf$/i,'').trimEnd();
  const whyName=()=>{const n=cleanName();return !n?'Введите имя файла.':/[<>:""/\\|?*\u0000-\u001f]/.test(n)||/[. ]$/.test(n)||/^(con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\.|$)/i.test(n)?'Это имя нельзя использовать в Windows. Уберите служебные символы или измените имя.':n.length>251?'Сократите имя файла.':''};
  const canExport=()=>loaded&&!exporting&&!busy&&s.stage===3&&secondOK()&&!s.pick&&!whyName();
  const direction=()=>s.method==='face'?'По нормали к грани':'В ракурсе предпросмотра';
  function say(msg){$('live').textContent=msg;}
  function clearNotes(){s.notes=['','','',''];}
  function scrollToPanel(el){if(!el?.isConnected)return;const wrap=$('scroll'),r=el.getBoundingClientRect(),w=wrap.getBoundingClientRect();if(r.top<w.top+4||r.top>w.bottom-60)wrap.scrollTop+=r.top-w.top-4;}
  function jump(n,selectName=false){s.stage=n;s.list=null;paint();requestAnimationFrame(()=>{scrollToPanel($('stage'+n));if(n===3&&selectName&&s.screen==='menu'&&s.stage===3){$('filename').focus({preventScroll:true});$('filename').select();}});}
  function context(){return {method:s.method,mode:s.mode,face:s.face,stage:s.stage};}
  function restorePick(){
    if(!s.pick)return;
    const old=s.pick.before;
    s.pick=null;s.list=null;
    if(old){s.method=old.method;s.mode=old.mode;s.face=old.face;s.stage=old.stage;}
  }
  function startPick(before=context()){
    clearNotes();s.method='curves';s.face=0;s.mode='selected';s.stage=2;s.pick={type:'edges',at:2,before};
    s.draft=new Set(s.curves);s.list=null;modelOnly=false;viewHint='';paint();
    requestAnimationFrame(()=>{if(s.pick)scrollToPanel($('stage2'));});
  }
  function chooseMethod(m){
    if(!loaded||busy||exporting)return;
    if(m==='face'){requestNxFace('projection');return;}
    restorePick();clearNotes();s.list=null;modelOnly=false;viewHint='';
    if(m==='curves'){startPick();return;}
    if(m!=='view')return;
    if(s.method!=='view')s.mode=null;
    s.method='view';s.face=0;jump(2);
  }
  function pickMode(m){
    if(busy||exporting||s.pick||!validMode(m)||s.method==='curves')return;
    if(s.method==='face'&&!(m==='faceOuter'?s.perimeter:s.allEdges).size)return;
    clearNotes();s.list=null;modelOnly=false;viewHint='';s.mode=m;jump(3,true);
  }
  function finishPick(){
    if(!s.pick||!s.draft.size)return;
    if(expanded)expandModel(false,false);
    s.curves=new Set(s.draft);s.pick=null;s.list=null;clearNotes();s.mode='selected';
    say('Выбрано кривых: '+s.curves.size);jump(3,true);
  }
  function discardPick(){
    if(!s.pick)return;
    if(expanded)expandModel(false,false);
    restorePick();clearNotes();const at=s.stage;
    s.notes[at]='Выбор кривых отменён.'+(s.curves.size?' Прежний набор сохранён.':'');
    jump(at);say(s.notes[at]);
  }
  function moveAside(){
    const inline=!expanded&&narrow.matches&&s.pick&&s.screen==='menu';
    $('layout').classList.toggle('zoomplate',expanded);
    const home=inline?$('slot'+s.pick.at):$('asideHome'),aside=$('aside');
    if(aside.parentNode!==home)home.append(aside);
    $('asideHome').hidden=!!inline;
  }
  function expandModel(on,focus=true){expanded=on;s.list=null;moveAside();const b=$('expandModel'),label=on?'Свернуть предпросмотр':'Развернуть предпросмотр';
    b.title=label;b.setAttribute('aria-label',label);b.setAttribute('aria-expanded',String(on));$('expandIcon').setAttribute('d',on?'M4 9h5V4m11 5h-5V4M4 15h5v5m11-5h-5v5':'M9 4H4v5m11-5h5v5M4 15v5h5m11-5v5h-5');
    paint();if(focus){(on?$('drawing'):b).focus({preventScroll:true});scrollToPanel($('aside'));}}
  const acceptsSurface=()=>s.pick?.type==='edges'&&['face','outer','body','region','sheet','rib'].includes(s.rule);
  // NX view matrix rows = screen right, up and toward the observer (right handed).
  function modelViewport(canvas,options){
    const ctx=canvas.getContext('2d',{alpha:true}),faces=[],edges=[],edgeMap=new Map(),faceMap=new Map();
    let camera=[1,0,0,0,1,0,0,0,1],origin=[0,0,0],radius=1,zoom=1,pan=[0,0],dist=1;
    let lo=[Infinity,Infinity,Infinity],hi=[-Infinity,-Infinity,-Infinity],w=0,h=0,ratio=1,ox=0,oy=0;
    let fitFactor=.44,depth,ids,img,frame=0,lastM=camera,centerZoom=false,camGen=0,gesture=null,hover=0,contourCache=null,screenEdges=[],hasData=false,currentInput;
    const dot=(a,b)=>a[0]*b[0]+a[1]*b[1]+a[2]*b[2],unit=a=>{const n=Math.hypot(...a);return a.map(x=>x/n);};
    const cross=(a,b)=>[a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0]];
    function whirl(x,y){const a=camera.slice(0,3),b=camera.slice(3,6),c=camera.slice(6),cx=Math.cos(x),sx=Math.sin(x),cy=Math.cos(y),sy=Math.sin(y);
      const right=unit(a.map((e,i)=>e*cx+c[i]*sx)),tow=c.map((e,i)=>e*cx-a[i]*sx),up=unit(b.map((e,i)=>e*cy+tow[i]*sy));
      camera=[...right,...up,...unit(cross(right,up))];camGen++;}
    let style='shaded',edgesOn=true;
    function bounds(a){for(let i=0;i<a.length;i++){const j=i%3;lo[j]=Math.min(lo[j],a[i]);hi[j]=Math.max(hi[j],a[i]);}}
    function ingest(data){contourCache=null;for(const [id,plane,raw,tri] of data.faces){const pts=Float64Array.from(raw);
      const f={id,plane,pts,tri:Int32Array.from(tri),screen:new Float64Array(pts.length)};bounds(pts);faces.push(f);faceMap.set(id,f);}
      for(const [id,raw,solid] of data.edges){if(edgeMap.has(id))continue;const pts=Float64Array.from(raw),e={id,pts,solid:!!solid,screen:new Float64Array(pts.length)};
        bounds(pts);edges.push(e);edgeMap.set(id,e);}}
    // Fit an isolated 2D result independently of the extent of the surrounding assembly.
    let fittedSet=null;
    function fit(){
      if(!Number.isFinite(lo[0]))return;
      const st=options.state(),m=st.flat&&st.locked?st.locked:camera;
      const chosen=st.flat&&st.mode==='selected'?st.chosen:null;
      fittedSet=chosen;
      const group=chosen?Array.from(chosen,id=>edgeMap.get(id)).filter(Boolean):null;
      const low=group?[Infinity,Infinity,Infinity]:lo,high=group?[-Infinity,-Infinity,-Infinity]:hi;
      if(group){if(!group.length)return;for(const e of group){const a=e.pts;
        for(let i=0;i<a.length;i++){const j=i%3;low[j]=Math.min(low[j],a[i]);high[j]=Math.max(high[j],a[i]);}}}
      origin=low.map((x,i)=>(x+high[i])/2);radius=Math.max(1e-14,Math.hypot(...low.map((x,i)=>(high[i]-x)/2)));
      let ex=0,ey=0;for(const items of (group?[group]:[faces,edges]))for(const e of items){const a=e.pts;for(let i=0;i<a.length;i+=3){let x=(a[i]-origin[0])/radius,y=(a[i+1]-origin[1])/radius,z=(a[i+2]-origin[2])/radius;ex=Math.max(ex,Math.abs(m[0]*x+m[1]*y+m[2]*z));ey=Math.max(ey,Math.abs(m[3]*x+m[4]*y+m[5]*z));}}
      const rect=canvas.getBoundingClientRect(),mw=Math.max(1,Math.min(rect.width,rect.height));fitFactor=Math.min(2,.42*rect.width/(mw*Math.max(.01,ex)),.39*rect.height/(mw*Math.max(.01,ey)));
      zoom=1;pan=[0,0];hasData=true;queue();}
    function project(o,m){const a=o.pts,p=o.screen;for(let i=0;i<a.length;i+=3){const x=(a[i]-origin[0])/radius,y=(a[i+1]-origin[1])/radius,z=(a[i+2]-origin[2])/radius;
      p[i]=ox+dist*(m[0]*x+m[1]*y+m[2]*z);p[i+1]=oy-dist*(m[3]*x+m[4]*y+m[5]*z);p[i+2]=m[6]*x+m[7]*y+m[8]*z;}}
    function render(){
      frame=0;const box=canvas.getBoundingClientRect();if(!box.width||!box.height)return;
      ratio=Math.min(Math.max(1.5,Math.min(2.5,window.devicePixelRatio||1)),Math.sqrt(3800000/(box.width*box.height)));const W=Math.max(2,Math.round(box.width*ratio)),H=Math.max(2,Math.round(box.height*ratio));
      if(W!==w||H!==h){w=canvas.width=W;h=canvas.height=H;depth=new Float32Array(w*h);ids=new Int32Array(w*h);img=ctx.createImageData(w,h);}
      depth.fill(-Infinity);ids.fill(0);img.data.fill(0);const pix=img.data;
      currentInput=options.state();const st=currentInput,m=lastM=st.flat&&st.locked?st.locked:camera;
      if(fittedSet!==(st.flat&&st.mode==='selected'?st.chosen:null))fit();
      ox=w/2+pan[0]*ratio;oy=h/2+pan[1]*ratio;dist=fitFactor*Math.min(w,h)*zoom;
      if(st.flat&&st.mode==='outer'){renderOuter(m);guides(m);return;}
      for(const f of (st.flat&&st.mode==='selected'?[]:faces)){
        project(f,m);const p=f.screen,ix=f.tri,marked=f.id===st.face,over=!marked&&f.id===hover;
        for(let l=0;l<ix.length;l+=3){const a=3*ix[l],b=3*ix[l+1],c=3*ix[l+2],x=p[a],y=p[a+1],z=p[a+2];
          const ux=p[b]-x,uy=p[b+1]-y,uz=p[b+2]-z,vx=p[c]-x,vy=p[c+1]-y,vz=p[c+2]-z,den=ux*vy-uy*vx;
          if(Math.abs(den)<.002)continue;
          const minx=Math.max(0,Math.floor(Math.min(x,p[b],p[c]))),maxx=Math.min(w-1,Math.ceil(Math.max(x,p[b],p[c]))),miny=Math.max(0,Math.floor(Math.min(y,p[b+1],p[c+1]))),maxy=Math.min(h-1,Math.ceil(Math.max(y,p[b+1],p[c+1])));
          const nx=(uy*vz-uz*vy)*dist,ny=(uz*vx-ux*vz)*dist,nz=den,sign=nz<0?-1:1;
          const light=Math.max(0,Math.min(1,sign*(-.32*nx-.43*ny+.84*nz)/(Math.hypot(nx,ny,nz)||1)));
          const shade=Math.round(38*light);let red=(marked?174:over?187:184)+shade,green=(marked?146:over?167:181)+shade,blue=(marked?197:over?202:192)+shade;
          if(!marked&&!over&&style==='studio'){const l=Math.pow(light,.8),spec=34*Math.pow(light,12);red=106+93*l+spec;green=115+90*l+spec;blue=124+86*l+spec;}
          if(!marked&&!over&&style==='analysis'){const d=Math.hypot(nx,ny,nz)||1;red=96+143*Math.abs(nx/d);green=96+143*Math.abs(ny/d);blue=96+143*Math.abs(nz/d);}
          for(let yy=miny;yy<=maxy;yy++){const dy=yy+.5-y;for(let xx=minx;xx<=maxx;xx++){
            const dx=xx+.5-x,t=(dx*vy-dy*vx)/den,u=(ux*dy-uy*dx)/den;if(t< -1e-8||u< -1e-8||t+u>1.00000001)continue;
            const i=yy*w+xx,v=z+t*uz+u*vz;if(v<depth[i])continue;depth[i]=v;ids[i]=f.id;
            if(!st.flat&&style!=='wire'){let j=4*i;pix[j]=red;pix[j+1]=green;pix[j+2]=blue;pix[j+3]=255;}
          }}
        }
      }
      if(st.flat&&st.mode!=='selected'){
        // Exterior flood fill excludes closed bores but retains separate outer islands. Working
        // in a fitted view keeps the classification independent of a user's pan, including offscreen joins.
        for(let yy=1;yy<h-1;yy++)for(let xx=1;xx<w-1;xx++){let i=yy*w+xx;if(ids[i]&&(!ids[i-1]||!ids[i+1]||!ids[i-w]||!ids[i+w]))ink(pix,i);}
      }
      ctx.putImageData(img,0,0);screenEdges=[];const readyEdges=[];
      for(const e of edges){if(st.flat&&st.mode==='selected'&&!st.chosen.has(e.id))continue;project(e,m);
        const picked=st.chosen.has(e.id)&&(st.picking||st.flat&&st.mode==='selected');
        if(picked||e.id===hover)readyEdges.push(e);else line(e,false,st);}
      for(const e of readyEdges)line(e,true,st);guides(m);
    }
    function ink(pix,i){i*=4;pix[i]=76;pix[i+1]=69;pix[i+2]=87;pix[i+3]=255;}
    function renderOuter(m){
      // A separate fitted mask (with a blank border) prevents holes from being classified
      // as outside when the visible viewport clips the part. No mask coordinates are exported.
      const k=Math.max(144,Math.min(1000,Math.ceil(Math.min(w,h)*Math.min(zoom,3)))),v=k+6,cacheKey=m.join(',')+':'+k;let mask;
      if(contourCache&&contourCache.key===cacheKey){mask=contourCache.mask;}else{
      mask=new Uint8Array(v*v);const q=new Int32Array(v*v);
      for(const f of faces){project(f,m);const p=f.screen,idx=f.tri;for(let i=0;i<idx.length;i+=3){
        const a=idx[i]*3,b=idx[i+1]*3,c=idx[i+2]*3,conv=(u,off)=>(u-off)*k/(2*dist)+v/2;
        const x=conv(p[a],ox),y=conv(p[a+1],oy),bx=conv(p[b],ox),by=conv(p[b+1],oy),cx=conv(p[c],ox),cy=conv(p[c+1],oy),den=(bx-x)*(cy-y)-(by-y)*(cx-x);
        if(Math.abs(den)<1e-9)continue;
        for(let yy=Math.max(1,Math.floor(Math.min(y,by,cy)));yy<=Math.min(v-2,Math.ceil(Math.max(y,by,cy)));yy++)for(let xx=Math.max(1,Math.floor(Math.min(x,bx,cx)));xx<=Math.min(v-2,Math.ceil(Math.max(x,bx,cx)));xx++){
          const dx=xx+.5-x,dy=yy+.5-y,t=(dx*(cy-y)-dy*(cx-x))/den,u=((bx-x)*dy-(by-y)*dx)/den;if(t>=0&&u>=0&&t+u<=1)mask[yy*v+xx]=1;}
      }}
      let head=0,end=1;q[0]=0;mask[0]=2;while(head<end){const i=q[head++],x=i%v;function push(j){if(mask[j]===0){mask[j]=2;q[end++]=j;}}if(x)push(i-1);if(x+1<v)push(i+1);if(i>=v)push(i-v);if(i+v<v*v)push(i+v);}
      contourCache={key:cacheKey,mask};}
      ctx.clearRect(0,0,w,h);ctx.beginPath();const f=2*dist/k;for(let i=v;i<mask.length-v;i++){if(mask[i]!==1)continue;const x=ox+(i%v-v/2)*f,y=oy+(Math.floor(i/v)-v/2)*f;
        if(mask[i-1]===2){ctx.moveTo(x,y);ctx.lineTo(x,y+f);}if(mask[i+1]===2){ctx.moveTo(x+f,y);ctx.lineTo(x+f,y+f);}
        if(mask[i-v]===2){ctx.moveTo(x,y);ctx.lineTo(x+f,y);}if(mask[i+v]===2){ctx.moveTo(x,y+f);ctx.lineTo(x+f,y+f);}}
      ctx.strokeStyle='#514959';ctx.lineWidth=1.15*ratio;ctx.lineJoin='round';ctx.stroke();screenEdges=[];}
    function clearAt(x,y,z){const ix=Math.round(x-.5),iy=Math.round(y-.5);return ix>=0&&iy>=0&&ix<w&&iy<h&&z+.0035>=depth[iy*w+ix];}
    function line(e,accent,st){const p=e.screen,all=st.flat&&st.mode==='selected';screenEdges.push(e);
      if(!st.flat&&!edgesOn&&style!=='wire'&&!accent&&faceMap.size&&e.solid)return;
      ctx.strokeStyle=e.id===hover&&!st.flat?'#ed4936':accent?'#8a62a6':st.flat?'#4c4757':'#898292';ctx.lineWidth=ratio*(accent?2.45:st.flat?1.45:.95);ctx.lineCap='round';ctx.lineJoin='round';ctx.beginPath();
      for(let i=3;i<p.length;i+=3){const x=p[i-3],y=p[i-2],z=p[i-1],dx=p[i]-x,dy=p[i+1]-y,dz=p[i+2]-z;let a=0,b=1;
        function clip(P,Q){if(!P)return Q>=0;const t=Q/P;if(P<0)a=Math.max(a,t);else b=Math.min(b,t);return a<=b;}
        if(!clip(-dx,x+2)||!clip(dx,w+2-x)||!clip(-dy,y+2)||!clip(dy,h+2-y))continue;
        const n=Math.max(1,Math.ceil(Math.max(Math.abs(dx),Math.abs(dy))*(b-a)/1.5));let run=false;
        for(let h0=0;h0<n;h0++){const t=a+(b-a)*h0/n,t2=a+(b-a)*(h0+1)/n,mid=(t+t2)/2,visible=all||(!st.flat&&style==='wire')||clearAt(x+dx*mid,y+dy*mid,z+dz*mid);
          if(visible){if(!run)ctx.moveTo(x+dx*t,y+dy*t);ctx.lineTo(x+dx*t2,y+dy*t2);}run=visible;}
      }ctx.stroke();}
    function guides(m){ctx.save();ctx.scale(ratio,ratio);const W=w/ratio,H=h/ratio;ctx.strokeStyle='#c5c1ce';ctx.lineWidth=.9;ctx.beginPath();
      for(const [x,y,a,b] of [[12,12,1,1],[W-12,12,-1,1],[12,H-12,1,-1],[W-12,H-12,-1,-1]]){ctx.moveTo(x+6*a,y);ctx.lineTo(x,y);ctx.lineTo(x,y+5*b);}ctx.stroke();
      ctx.strokeStyle='#958e9e';ctx.fillStyle='#817889';ctx.font='8px Segoe UI, sans-serif';for(let j=0;j<3;j++){const x=27,y=H-22,dx=m[j]*13,dy=-m[3+j]*13;if(Math.hypot(dx,dy)<3)continue;
        ctx.beginPath();ctx.moveTo(x,y);ctx.lineTo(x+dx,y+dy);ctx.stroke();ctx.fillText('XYZ'[j],x+dx*1.25-2,y+dy*1.25+3);}ctx.restore();}
    function queue(){if(!frame)frame=requestAnimationFrame(render);}
    function pick(ev){if(frame){cancelAnimationFrame(frame);render();}if(!hasData)return null;
      const r=canvas.getBoundingClientRect(),x=(ev.clientX-r.left)*ratio,y=(ev.clientY-r.top)*ratio,i=Math.floor(y)*w+Math.floor(x);
      const f=ids[i]||0;let best=8*ratio,edge=0,edgeZ=0,ex=x,ey=y;
      for(const e of screenEdges){const p=e.screen;for(let j=3;j<p.length;j+=3){const ax=p[j-3],ay=p[j-2],az=p[j-1],dx=p[j]-ax,dy=p[j+1]-ay;
        const len=dx*dx+dy*dy,t=len?Math.max(0,Math.min(1,((x-ax)*dx+(y-ay)*dy)/len)):0,px=ax+t*dx,py=ay+t*dy,z=az+t*(p[j+2]-az),d=Math.hypot(x-px,y-py);
        if(d<=best&&((!currentInput.flat&&style==='wire')||clearAt(px,py,z)||clearAt(px+1,py,z)||clearAt(px,py+1,z))){best=d;edge=e.id;edgeZ=z;ex=px;ey=py;}}}
      function world(px,py,z){const sx=(px-ox)/dist,sy=(oy-py)/dist,m=lastM;return [0,1,2].map(j=>origin[j]+radius*(m[j]*sx+m[3+j]*sy+m[6+j]*z));}
      return {face:f,plane:!!faceMap.get(f)?.plane,edge,point:f?world(x,y,depth[i]):[0,0,0],edgePoint:edge?world(ex,ey,edgeZ):[0,0,0]};}
    // NX-like marking palette: capture the button that opened it; release resolves by screen position.
    const menu=$('markMenu'),hint=$('markHint'),cells=new Map();let mark=null;
    const shapes={
      studio:'<path fill=""#bb9382"" d=""M3 7q8-5 18 0v10q-2 4-9 5-7-1-9-5z""/><path fill=""#8b9c79"" d=""m3 7 9-4 9 4-9 4z""/><path d=""m3 10 9 4 9-4m-18 3 9 4 9-4m-9-2v12""/>',
      shaded:'<path fill=""#d4d2d4"" d=""M3 6q9-6 18 0v13q-9 5-18 0z""/><path fill=""#ecebee"" d=""M3 6q9-6 18 0-9 6-18 0z""/><path d=""M12 9v12"" opacity="".42""/>',
      edges:'<path fill=""#d9d7db"" d=""m3 7 9-5 9 5v11l-9 5-9-5z""/><path fill=""#faf9fc"" stroke=""#cc7c22"" stroke-width=""1.7"" d=""m3 7 9-5 9 5-9 5z""/><path d=""M12 12v10""/>',
      snap:'<rect x=""2"" y=""3"" width=""20"" height=""18"" rx=""1"" fill=""white""/><path d=""M5 16h12m-3-3 3 3-3 3M7 17V7l-2 3m2-3 3 3""/><path stroke-dasharray=""1 2"" d=""M3 6h17""/>',
      fit:'<path d=""M3 8V3h5m8 0h5v5M3 16v5h5m8 0h5v-5m-13-8L3 3m13 5 5-5M8 16l-5 5m13-5 5 5""/>',
      wire:'<g fill=""none""><path d=""m3 7 9-5 9 5v11l-9 5-9-5zM3 7l9 5 9-5m-9 5v11m-9-5 9-5 9 5m-9-5V2""/></g>',
      analysis:'<defs><linearGradient id=""markSpectrum""><stop stop-color=""#ec9c48""/><stop offset="".3"" stop-color=""#ebe856""/><stop offset="".55"" stop-color=""#61c885""/><stop offset="".77"" stop-color=""#5a9fd3""/><stop offset=""1"" stop-color=""#ac79d1""/></linearGradient></defs><path fill=""url(#markSpectrum)"" d=""M2 8l10-5 10 5v11q-10 7-20 0z""/><path fill=""#e1dfe3"" d=""m2 8 10-5 10 5-10 5z""/>' ,
      hub:'<path d=""M1 12h8m6 0h8M12 1v8m0 6v8M4.5 8.5a8 8 0 0 1 4-4m7 0a8 8 0 0 1 4 4m-15 7a8 8 0 0 0 4 4m7 0a8 8 0 0 0 4-4""/>'
    };
    const cmds=[['studio','Студийная закраска'],['shaded','Полная закраска'],['edges','Показать / скрыть рёбра граней'],['snap','Выровнять вид · F8'],['hub',''],null,['fit','Вписать деталь · Home'],['wire','Каркас'],['analysis','Цвет по нормалям']];
    for(const item of cmds){if(!item){menu.append(document.createElement('span'));continue;}
      const [cmd,label]=item,hub=cmd==='hub',b=document.createElement(hub?'span':'button');if(hub){b.className='hub';b.setAttribute('aria-hidden','true');}
      else{b.type='button';b.dataset.cmd=cmd;b.title=label;b.setAttribute('aria-label',label);b.setAttribute('role','menuitem');cells.set(cmd,b);}
      const graphic=svg('svg',{viewBox:'0 0 24 24',fill:'none',stroke:'#4c4851','stroke-width':'1.15','stroke-linejoin':'round','stroke-linecap':'round','aria-hidden':'true'});
      graphic.innerHTML=shapes[cmd];b.append(graphic);menu.append(b);}
    function viewCommand(cmd){if(cmd==='snap'){options.snap();return;}if(cmd==='fit'){fit();return;}
      if(!cells.has(cmd))return;options.orbit();if(cmd==='edges'){if(style==='wire')style='shaded';edgesOn=!edgesOn;}else{style=cmd;if(cmd==='shaded')edgesOn=false;else if(cmd==='studio')edgesOn=true;}
      canvas.dataset.shading=style;canvas.dataset.faceEdges=String(edgesOn);queue();}
    const menuOpen=()=>mark!==null;
    function feedback(b){for(const el of cells.values())el.classList.toggle('active',el===b);hint.hidden=!b;
      if(b){hint.textContent=b.title;const r=menu.getBoundingClientRect(),hr=hint.getBoundingClientRect();
        hint.style.left=Math.max(4,Math.min(innerWidth-hr.width-4,r.left))+'px';
        hint.style.top=(r.bottom+hr.height+6<innerHeight?r.bottom+3:r.top-hr.height-3)+'px';}}
    function openMark(x,y,id){if(mark||gesture||!hasData)return false;clearHover();
      mark={x,y,id,armed:false};menu.hidden=false;menu.toggleAttribute('data-pointer',id!==null);
      const mr=menu.getBoundingClientRect();menu.style.left=Math.max(2,Math.min(innerWidth-mr.width-2,x-mr.width/2))+'px';
      menu.style.top=Math.max(2,Math.min(innerHeight-mr.height-2,y-mr.height/2))+'px';feedback(null);return true;}
    function target(x,y){const b=document.elementFromPoint(x,y)?.closest('[data-cmd]');return b&&menu.contains(b)?b:null;}
    function closeMark(){if(!mark)return;const id=mark.id;mark=null;menu.hidden=true;feedback(null);
      if(id!==null&&canvas.hasPointerCapture(id))canvas.releasePointerCapture(id);}
    canvas.addEventListener('contextmenu',ev=>ev.preventDefault());menu.addEventListener('contextmenu',ev=>ev.preventDefault());
    canvas.addEventListener('pointerdown',ev=>{if(ev.button!==2)return;ev.preventDefault();
      if(openMark(ev.clientX,ev.clientY,ev.pointerId)){canvas.focus({preventScroll:true});canvas.setPointerCapture(ev.pointerId);}});
    canvas.addEventListener('pointermove',ev=>{if(!mark||mark.id!==ev.pointerId)return;
      if(Math.hypot(ev.clientX-mark.x,ev.clientY-mark.y)>=4)mark.armed=true;
      feedback(mark.armed?target(ev.clientX,ev.clientY):null);});
    canvas.addEventListener('pointerup',ev=>{if(!mark||mark.id!==ev.pointerId)return;
      const b=ev.button===2&&Math.hypot(ev.clientX-mark.x,ev.clientY-mark.y)>=4?target(ev.clientX,ev.clientY):null;closeMark();if(b)viewCommand(b.dataset.cmd);});
    for(const event of ['pointercancel','lostpointercapture'])canvas.addEventListener(event,e=>{if(mark?.id===e.pointerId)closeMark();});
    window.addEventListener('blur',closeMark);window.addEventListener('resize',closeMark);
    document.addEventListener('visibilitychange',()=>{if(document.hidden)closeMark();});
    document.addEventListener('keydown',ev=>{if(ev.key==='Escape'&&mark){ev.preventDefault();ev.stopImmediatePropagation();closeMark();canvas.focus({preventScroll:true});}},true);
    canvas.addEventListener('keydown',ev=>{if(ev.key==='ContextMenu'||(ev.key==='F10'&&ev.shiftKey)){ev.preventDefault();const r=canvas.getBoundingClientRect();
      if(openMark(r.left+r.width/2,r.top+r.height/2,null))cells.get('snap').focus({preventScroll:true});}});
    menu.addEventListener('focusin',ev=>{if(mark?.id===null)feedback(ev.target.closest('[data-cmd]'));});
    menu.addEventListener('click',ev=>{if(!mark||mark.id!==null)return;const b=ev.target.closest('[data-cmd]');if(b){closeMark();canvas.focus({preventScroll:true});viewCommand(b.dataset.cmd);}});
    menu.addEventListener('focusout',e=>{if(mark&&mark.id===null&&!menu.contains(e.relatedTarget))closeMark();});
    menu.addEventListener('keydown',ev=>{const steps={ArrowRight:1,ArrowLeft:-1,ArrowDown:3,ArrowUp:-3},step=steps[ev.key];if(!step)return;ev.preventDefault();
      let i=[...menu.children].indexOf(document.activeElement);for(let n=0;n<9;n++){i=(i+step+9)%9;if(menu.children[i].dataset.cmd){menu.children[i].focus({preventScroll:true});break;}}});

    canvas.addEventListener('pointerdown',ev=>{if(gesture||menuOpen()||ev.button===2||!hasData)return;ev.preventDefault();canvas.focus({preventScroll:true});canvas.setPointerCapture(ev.pointerId);
      gesture={id:ev.pointerId,startX:ev.clientX,startY:ev.clientY,x:ev.clientX,y:ev.clientY,button:ev.button,pan:ev.shiftKey,moved:false};});
    canvas.addEventListener('pointermove',ev=>{if(gesture&&ev.pointerId===gesture.id){const g=gesture;
      if(!g.moved&&Math.hypot(ev.clientX-g.startX,ev.clientY-g.startY)<4)return;
      if(!g.moved){g.moved=true;if(!g.pan)options.orbit();hover=0;}
      const dx=ev.clientX-g.x,dy=ev.clientY-g.y;g.x=ev.clientX;g.y=ev.clientY;
      if(g.pan){pan[0]+=dx;pan[1]+=dy;}else whirl(dx*.009,-dy*.009);queue();}
      else if(!menuOpen()&&currentInput?.picking&&!frame){const p=pick(ev),type=p?options.hitType(p):'',h=type==='face'?p.face:type==='edge'?p.edge:0;canvas.dataset.hit=type;if(h!==hover){hover=h;queue();}}});
    const end=ev=>{const g=gesture;if(!g||ev.pointerId!==g.id)return;gesture=null;
      if(ev.type==='pointerup'&&!g.moved&&g.button===0){const p=pick(ev);if(p)options.pick(p);}if(canvas.hasPointerCapture(ev.pointerId))canvas.releasePointerCapture(ev.pointerId);};
    canvas.addEventListener('pointerup',end);canvas.addEventListener('pointercancel',end);canvas.addEventListener('lostpointercapture',()=>{gesture=null;});
    function clearHover(){canvas.dataset.hit='';if(hover){hover=0;queue();}}canvas.addEventListener('pointerleave',clearHover);
    canvas.addEventListener('wheel',ev=>{ev.preventDefault();if(!hasData)return;const r=canvas.getBoundingClientRect(),old=zoom;
      zoom=Math.min(24,Math.max(.15,zoom*Math.exp(-ev.deltaY*(ev.deltaMode===1?.04:.0015))));const f=zoom/old;
      const x=centerZoom?pan[0]:ev.clientX-r.left-r.width/2,y=centerZoom?pan[1]:ev.clientY-r.top-r.height/2;pan=[x-(x-pan[0])*f,y-(y-pan[1])*f];queue();},{passive:false});
    canvas.addEventListener('keydown',ev=>{if(!hasData||ev.repeat)return;if(ev.key==='F8'){ev.preventDefault();ev.stopPropagation();options.snap();}else if(ev.key==='Home'){ev.preventDefault();fit();}});
    new ResizeObserver(queue).observe(canvas);
    return {hasEdge:id=>edgeMap.has(id),ingest,fit,queue,clearHover,zoomPolicy:v=>{centerZoom=!!v;},matrix:()=>camera.slice(),generation:()=>camGen,set:m=>{camera=m.slice();camGen++;queue();},planar:id=>!!faceMap.get(id)?.plane};
  }
  const bridge=window.chrome.webview, key=document.body.dataset.key, requestMap=new Map();let sequence=0;
  function send(cmd){bridge.postMessage(key+'|'+cmd);}
// Shared by the four offline WebView2 menus. Saving requires a click, never the initial render.
function backgroundOption(title, place, save) {
 const d=document.createElement('dialog');
 d.id='wv-dialog';d.setAttribute('aria-labelledby','wv-heading');d.setAttribute('aria-describedby','wv-note');
 const line='<label class=""wv-line""><input id=""wv-keep"" type=""checkbox"" checked><svg class=""wv-tick"" viewBox=""0 0 18 18"" aria-hidden=""true""><path d=""M4.4 9l3.1 3.1 6-6.3""/></svg><span><strong>Оставить WebView2 работать в фоне</strong><small>Для ускорения работы скрипта</small></span></label>';
 d.innerHTML='<div class=""wv-top""><span></span><button type=""button"" id=""wv-dismiss"" title=""Закрыть без сохранения"" aria-label=""Закрыть без сохранения""><svg viewBox=""0 0 24 24""><path d=""M6 6l12 12M6 18 18 6""/></svg></button></div>'+
 '<div class=""wv-body""><h2 id=""wv-heading"">Быстрый запуск скриптов</h2><p id=""wv-note"">Если оставить галочку, WebView2 останется в памяти до выхода из NX. Выбор общий для апдейтера, карты наладки V3, PATTERN_CURVE и DXF.</p>'+
 line+'<p id=""wv-alert"" role=""alert"" hidden></p><div class=""wv-actions""><button type=""button"" id=""wv-apply"">Продолжить</button></div></div>';
 d.querySelector('.wv-top span').textContent=title;
 document.body.append(d);
 const input=d.querySelector('input'),ok=d.querySelector('#wv-apply'),dismiss=d.querySelector('#wv-dismiss'),err=d.querySelector('#wv-alert');
 let state=-1,asked=false,waiting=false,shortcut=null,inline=null,timer=0;
 const sync=()=>{input.checked=state!==0;if(inline)inline.checked=state===1;};
 function open(first=false){
  if(d.open)return;
  sync();err.hidden=true;ok.textContent=first?'Продолжить':'Применить';
  d.querySelector('h2').textContent=first?'Быстрый запуск скриптов':'Настройки WebView2';
  d.showModal();input.focus({preventScroll:true});
 }
 function remember(value){
  if(waiting)return;
  waiting=ok.disabled=dismiss.disabled=input.disabled=true;
  if(inline)inline.disabled=true;
  timer=setTimeout(()=>result(null),3000);
  save(value);
 }
 function result(value){
  if(!waiting)return;
  clearTimeout(timer);waiting=ok.disabled=dismiss.disabled=input.disabled=false;
  if(inline)inline.disabled=false;
  if(value===0||value===1){state=value;sync();if(d.open)d.close();}
  else{
   sync();if(!d.open)open();
   err.textContent='Не удалось сохранить выбор. Проверьте права текущего пользователя Windows.';err.hidden=false;
  }
 }
 function update(choice,initial=true){
  if(![-1,0,1].includes(choice)||waiting)return;
  state=choice;sync();
  if(initial&&choice===-1&&!asked){asked=true;open(true);}
 }
 function reset(){if(d.open)d.close();asked=false;}
 dismiss.onclick=()=>{if(!waiting)d.close()};
 ok.onclick=()=>remember(input.checked);
 d.addEventListener('cancel',e=>{if(waiting)e.preventDefault()});
 for(const name of ['keydown','change','input','keyup','mousedown','pointerup','dblclick'])d.addEventListener(name,e=>e.stopPropagation());
 d.addEventListener('pointerdown',e=>e.stopPropagation());
 d.addEventListener('click',e=>e.stopPropagation());
 if(place==='#appearance'){
  const section=document.createElement('div');section.id='wv-inline';
  section.innerHTML=line.replace('wv-keep','wv-pref')+'<p>До выхода из NX. Общая настройка для апдейтера, карты V3, PATTERN_CURVE и DXF.</p>';
  document.querySelector('#appearance .dialoginner').append(section);
  inline=section.querySelector('input');inline.onchange=e=>{e.stopPropagation();remember(inline.checked);};sync();
 }else{
  const anchor=document.querySelector(place);
  shortcut=document.createElement('button');shortcut.type='button';shortcut.id='wv-options';
  shortcut.title='Настройки WebView2';shortcut.setAttribute('aria-label',shortcut.title);shortcut.setAttribute('aria-haspopup','dialog');
  shortcut.innerHTML='<svg viewBox=""0 0 24 24""><path d=""M4 6h4m4 0h8M4 12h9m4 0h3M4 18h3m4 0h9""/><circle cx=""10"" cy=""6"" r=""2""/><circle cx=""15"" cy=""12"" r=""2""/><circle cx=""9"" cy=""18"" r=""2""/></svg>';
  shortcut.onpointerdown=e=>e.stopPropagation();
  shortcut.onclick=e=>{e.stopPropagation();open();};
  anchor.before(shortcut);
 }
 return {open,update,result,reset,shortcut};
}

  const wv=backgroundOption('Экспорт DXF — @VERSION@','#close',enabled=>send('wv|'+(enabled?'1':'0')));
  bridge.addEventListener('message',ev=>{
    if(typeof ev.data!=='string')return;
    if(ev.data.startsWith('wv|'))wv.update(Number(ev.data.slice(3)));
    if(ev.data.startsWith('wvResult|'))wv.result(Number(ev.data.slice(9)));
  });
  function req(op,val=''){return new Promise((ok,no)=>{const n=++sequence;requestMap.set(n,[ok,no]);send('live|'+n+'|'+op+'|'+val);});}
  bridge.addEventListener('message',ev=>{const t=String(ev.data),head='reply|'+key+'|';if(!t.startsWith(head))return;
    const i=t.indexOf('|',head.length),n=Number(t.slice(head.length,i)),cb=requestMap.get(n);if(!cb)return;requestMap.delete(n);
    try{const r=JSON.parse(t.slice(i+1));if('error' in r)cb[1](Error(r.error));else cb[0](r.value);}catch(e){cb[1](e);}});
  const fileInput=$('filename');
  fileInput.addEventListener('keydown',e=>{if(!e.ctrlKey||e.altKey||e.metaKey)return;const k=e.key.toLowerCase();if(k==='v'){e.preventDefault();send('paste');}else if(k==='c'||k==='x'){const a=fileInput.selectionStart,b=fileInput.selectionEnd;if(a===b)return;e.preventDefault();send('copy|'+fileInput.value.slice(a,b));if(k==='x'){fileInput.setRangeText('',a,b,'end');fileInput.dispatchEvent(new Event('input',{bubbles:true}));}}});
  bridge.addEventListener('message',e=>{const prefix='paste|'+key+'|';if(typeof e.data==='string'&&e.data.startsWith(prefix)&&document.activeElement===fileInput){const text=e.data.slice(prefix.length),a=fileInput.selectionStart,b=fileInput.selectionEnd;fileInput.setRangeText(text.slice(0,Math.max(0,255-fileInput.value.length+b-a)),a,b,'end');fileInput.dispatchEvent(new Event('input',{bubbles:true}));}});
  const years=[];let loaded=false,loading='Читаем геометрию NX…',busy=false,exporting=false,handedOff=false,locked=null,modelOnly=false,viewHint='',replaceTarget='';
  let lastError='';const reportErr=e=>{lastError=e.message;s.notes[s.stage]=e.message;say(e.message);paint();};
  function showErrorActions(){const msg=s.notes[s.stage];let button=$('copyLiveError');if(!button){button=document.createElement('button');button.id='copyLiveError';button.type='button';button.className='smallbtn';button.textContent='Копировать всё';button.onclick=()=>send('copy|'+document.title+'\n\n'+lastError);}
    if(msg&&lastError===msg){$('note'+s.stage).after(button);button.hidden=false;}else button.hidden=true;}
  function toggleGroup(ids){
    if(!Array.isArray(ids)||!ids.length||ids.some(i=>!Number.isSafeInteger(i)||i<1))throw Error('NX не подтвердил набор рёбер.');
    const remove=ids.every(i=>s.draft.has(i));for(const i of ids)remove?s.draft.delete(i):s.draft.add(i);
  }
  async function requestNxFace(intent){
    if(!loaded||busy||exporting||s.screen!=='menu')return;
    const plane=intent==='projection',draft=s.pick;if(!plane&&(!draft||!acceptsSurface()||s.rule!==intent))return;
    const stage=s.stage;busy=true;s.list=null;paint();
    const task=req('pickFace',intent),requestId=sequence;
    try{
      const choice=await task;
      if(choice===null){s.notes[stage]=plane?(s.method==='face'&&s.face?'Выбор отменён. Прежняя грань сохранена.':'Выбор грани отменён.'):'Выбор грани отменён. Набор кривых не изменён.';say(s.notes[stage]);return;}
      if(!plane){if(s.pick===draft&&s.rule===intent){toggleGroup(choice);clearNotes();say('Выбрано: '+s.draft.size);}return;}
      if(!Number.isSafeInteger(choice.id)||choice.id<1||!Array.isArray(choice.matrix)||choice.matrix.length!==9||!choice.matrix.every(Number.isFinite))
        throw Error('NX не подтвердил грань и направление проекции.');
      const whole=new Set(choice.allEdges),outside=new Set(choice.perimeter);
      if(!Array.isArray(choice.allEdges)||!Array.isArray(choice.perimeter)||!whole.size||
         [...whole].some(id=>!Number.isSafeInteger(id)||!viewport.hasEdge(id))||[...outside].some(id=>!whole.has(id)))
        throw Error('Предпросмотр не содержит всех рёбер грани. Выберите грань заново.');
      restorePick();const keep=s.method==='face'&&validMode(s.mode)&&(s.mode!=='faceOuter'||outside.size);
      s.method='face';s.face=choice.id;s.allEdges=whole;s.perimeter=outside;if(!keep)s.mode=null;
      locked=choice.matrix.slice();viewport.set(locked);modelOnly=false;viewHint='Вид по нормали к грани';clearNotes();
      if(expanded)expandModel(false,false);jump(2);say('Грань выбрана. Выберите рёбра для DXF.');
    }catch(e){lastError=e.message;s.notes[stage]=e.message;say(e.message);}
    finally{busy=false;paint();send('faceReady|'+requestId);}
  }
  function flat(){return !!(secondOK()&&!s.pick&&!modelOnly);}
  async function pickActual(hit){
    if(!loaded||busy||exporting)return;
    if(!s.pick)return;
    const pick=s.pick,rule=s.rule;clearNotes();
    if(acceptsSurface()&&(rule!=='region'||!hit.edge)){s.notes[pick.at]='Для выбора поверхности нажмите «Указать грань в NX…».';paint();return;}
    const seed=hit.edge;if(!seed){s.notes[pick.at]='Щёлкните ближе к ребру или кривой.';paint();return;}
    busy=true;paint();
    try{const group=await req('rule',[rule,seed,hit.edgePoint.join(',')].join(';'));
      if(s.pick!==pick||s.rule!==rule)return;toggleGroup(group);}
    catch(e){if(s.pick===pick){lastError=e.message;s.notes[pick.at]=e.message;}}finally{busy=false;paint();}}
  async function snap(){if(busy||exporting||!loaded)return;busy=true;const m=viewport.matrix(),gen=viewport.generation();
    const id=s.method==='face'?s.face:0;modelOnly=true;paint();
    try{const next=await req('snap',(id||0)+';'+m.join(','));if(gen===viewport.generation()){viewport.set(next);viewHint=id?'Вид по нормали к грани':'Ближайший стандартный вид NX';}}
    catch(e){reportErr(e);}finally{busy=false;paint();}}
  function confirmGeometry(){if(busy||!s.pick)return;modelOnly=false;finishPick();}
  function draw(){
    showErrorActions();const b=s.pick?.type==='edges',output=flat();
    if(!s.pick)viewport.clearHover();
    $('drawTitle').textContent=b?'Выбор кривых':output?'Контур DXF':s.method==='face'&&s.stage>1?'Выбранная грань':'Модель детали';
    $('legend').textContent=!loaded?loading:b?'Выбрано: '+s.draft.size:output?(s.method==='curves'?'Выбранные кривые · '+s.curves.size:modes[s.mode]):'Модель в текущем виде';
    $('axisLabel').textContent=output?'2D':'XYZ';$('swatch').classList.toggle('accent',!!s.pick||output&&s.method!=='view');
    const toggle=$('viewToggle');toggle.hidden=!secondOK()||!!s.pick;toggle.textContent=output?'К модели':'К контуру';toggle.setAttribute('aria-label',output?'Вернуться к вращению модели':'Показать контур DXF');
    $('asideNote').textContent=output?(s.method==='face'?'Только рёбра выбранной грани. Поворот модели не изменит направление экспорта.':s.method==='curves'?'В файл войдут только выбранные кривые и рёбра в показанном ракурсе.':'Показана проекция видимой модели. Точные линии строит NX.'):(viewHint?viewHint+'. ':'')+'Потяните модель для поворота. Shift — сдвиг, колесо — масштаб, ПКМ — меню вида, F8 — выровнять.';
    viewport.queue();}
  const emptySelection=new Set();
  const viewport=modelViewport($('drawing'),{state:()=>({flat:flat(),locked:s.method==='face'?locked:null,face:s.method==='face'?s.face:0,
    mode:s.method==='face'&&s.mode?'selected':s.mode,picking:!!s.pick,
    chosen:s.pick?s.draft:s.method==='face'&&s.mode?faceSet():s.method==='curves'?s.curves:emptySelection}),
    hitType:p=>p.edge&&(!acceptsSurface()||s.rule==='region')?'edge':'',pick:pickActual,snap,orbit:()=>{modelOnly=true;viewHint='';draw();}});
  $('viewToggle').addEventListener('click',()=>{modelOnly=!modelOnly;draw();$('drawing').focus({preventScroll:true});});
  function closeMenu(){if(!busy&&!exporting)send('cancel');}
  function base64(x){return btoa(Array.from(new TextEncoder().encode(x),n=>String.fromCharCode(n)).join(''));}
  async function submit(overwrite){if(exporting||!loaded||!secondOK()||whyName()||s.pick)return;
    exporting=true;paint();try{const out=await req('export',[s.method,s.mode,s.face||0,(s.mode==='selected'?[...s.curves].join(','):''),(s.method==='face'&&locked?locked:viewport.matrix()).join(','),s.year,base64(s.name),overwrite?'yes':'no'].join(';'));
      if(out.replace){replaceTarget=out.replace;s.screen='done';paint();$('doneTitle').focus();return;}
      if(out.accepted){handedOff=true;send('accepted');return;}throw Error('NX не подтвердил параметры.');}
    catch(e){s.screen='menu';reportErr(e);}finally{if(!handedOff)exporting=false;paint();}}
  function readyMenu(){send('ready|0|0');setTimeout(async()=>{try{
    const meta=await req('init');years.splice(0,years.length,...meta.years);s.year=Math.max(0,years.findIndex(y=>y[1]==='AC1021'));
    s.name=meta.name;$('partname').textContent=meta.file;viewport.zoomPolicy(meta.fixedZoom);viewport.set(meta.matrix);
    buildList('yearList',years.map(x=>x[0]+' · '+x[1]),()=>s.year,i=>{s.year=i;s.list=null;paint();$('yearBtn').focus({preventScroll:true});});paint();
    const n=await req('begin');for(let i=0;i<n;i++){if(n>1){loading='Геометрия NX: '+(i+1)+' из '+n;draw();}viewport.ingest(await req('chunk',String(i)));}
    s.curves=new Set(await req('end'));if(s.pick?.type==='edges')s.draft=new Set(s.curves);loaded=true;viewport.fit();paint();
    }catch(e){loading='Геометрия недоступна';reportErr(e);}});}
  function buildList(id,vals,get,select){
    const list=$(id);list.replaceChildren();
    vals.forEach((v,i)=>{const li=document.createElement('li');li.setAttribute('role','presentation');
      const b=document.createElement('button');b.type='button';b.className='opt';b.setAttribute('role','option');b.dataset.index=i;b.textContent=v;
      b.addEventListener('click',()=>select(i));li.append(b);list.append(li);});
    list.onkeydown=ev=>{const opts=all('.opt',list),idx=opts.indexOf(document.activeElement);let ni=-1;
      if(ev.key==='ArrowDown')ni=(idx+1+opts.length)%opts.length;else if(ev.key==='ArrowUp')ni=(idx-1+opts.length)%opts.length;else if(ev.key==='Home')ni=0;else if(ev.key==='End')ni=opts.length-1;
      if(ni>=0){ev.preventDefault();opts[ni].focus();}};
    list._get=get;
  }
  function syncList(id,open){const list=$(id);list.hidden=!open;all('.opt',list).forEach((b,i)=>{b.setAttribute('aria-selected',String(i===list._get()));const old=b.querySelector('svg');if(i===list._get()&&!old)b.append(use('check'));if(i!==list._get()&&old)old.remove();});}
  function toggleList(id){s.list=s.list===id?null:id;paint();if(s.list)requestAnimationFrame(()=>{if(s.list!==id)return;const list=$(id);list.querySelector('[aria-selected=true]')?.focus({preventScroll:true});const p=list.querySelector('[aria-selected=true]');if(p)list.scrollTop=p.offsetTop-list.offsetTop-list.clientHeight/2;});}
  function enableTabs(){
    const has=firstOK(),final=secondOK()&&!s.pick;
    const summ=[null,has?methods[s.method]:'',final?summary():'',final&&years[s.year]?years[s.year][0]:''];
    $('head2').querySelector('.stepname').textContent=s.method==='curves'?'Выбор кривых':s.method==='face'?'Рёбра грани':s.method==='view'?'Проекция':'Состав DXF';
    for(const i of [1,2,3]){
      const active=s.stage===i,allowed=i===1||i===2&&has||i===3&&final;
      const h=$('head'+i);h.disabled=!allowed;h.setAttribute('aria-expanded',String(active));h.querySelector('use').setAttribute('href',allowed?'#i-down':'#i-lock');
      $('stage'+i).classList.toggle('open',active);$('body'+i).hidden=!active;$('sum'+i).textContent=active?'':summ[i];}
  }
  function footer(){const err=whyName(),out=s.screen==='done';$('nameHelp').hidden=!err;$('nameHelp').textContent=err;$('filename').setAttribute('aria-invalid',String(!!err));
    $('go').disabled=!canExport();$('dock').hidden=s.screen!=='menu';
    $('footText').textContent=!loaded?loading:s.stage===1?'Выберите источник геометрии':s.pick?'Выберите кривые и подтвердите набор':s.stage===2?(s.method==='face'?'Выберите рёбра грани':'Выберите контур модели'):err?'Проверьте имя файла':'В папку проекта · масштаб 1:1';
    $('doneFile').textContent=out?cleanName()+'.dxf':'';
  }
  function paint(){
    $('layout').hidden=s.screen!=='menu';$('scroll').hidden=s.screen==='closed';$('done').hidden=s.screen!=='done';$('close').disabled=s.screen==='closed';
    enableTabs();$('repickFace').hidden=s.method!=='face'||!s.face;$('repickFace').disabled=busy||!loaded;
    for(const b of all('[data-method]'))b.setAttribute('aria-pressed',String(b.dataset.method===s.method));
    const face=s.method==='face',curves=s.method==='curves';
    $('question2').textContent=face?'Какие рёбра вывести в DXF?':curves?'Выберите рёбра и кривые':'Как спроецировать модель?';
    $('modeChoices').hidden=curves;$('sourceLine').hidden=curves;
    for(const b of all('[data-mode]')){
      b.hidden=!validMode(b.dataset.mode);b.setAttribute('aria-pressed',String(b.dataset.mode===s.mode));
    }
    $('dirText').textContent=face?'По нормали к выбранной грани.':'Поверните модель в предпросмотре, чтобы задать ракурс.';
    $('faceOuterCount').textContent=s.perimeter.size?edgeCount(s.perimeter.size):'';
    $('faceAllCount').textContent=edgeCount(s.allEdges.size);
    $('insideHint').textContent=s.perimeter.size&&s.perimeter.size===s.allEdges.size?'Внутренних контуров нет. Оба варианта совпадают.':'Включая отверстия и другие внутренние контуры.';
    if(face&&!s.perimeter.size)$('dirText').textContent='NX не определил внешний контур. Выберите все рёбра или другую грань.';
    $('fileEdit').hidden=!curves;$('changeView').hidden=s.stage===1;
    $('fileMode').textContent=secondOK()?summary()+' · '+direction()+' · 1:1':'';
    const y=years[s.year]||['…','…'];$('yearVal').textContent=y[0]+' · '+y[1];$('yearBtn').setAttribute('aria-expanded',String(s.list==='yearList'));syncList('yearList',s.list==='yearList');
    if($('filename').value!==s.name)$('filename').value=s.name;
    const pickingEdges=s.pick?.type==='edges';$('curveTools').hidden=!pickingEdges;$('nativeRuleFace').hidden=!acceptsSurface();$('nativeRuleFace').disabled=busy||!loaded;
    $('ruleVal').textContent=ruleRow()[2]+' · '+ruleRow()[1];$('ruleBtn').disabled=busy;$('ruleBtn').setAttribute('aria-expanded',String(s.list==='ruleList'));syncList('ruleList',s.list==='ruleList');
    for(const key of all('[data-rule]')){key.setAttribute('aria-pressed',String(key.dataset.rule===s.rule));key.disabled=busy;}
    $('widePick').hidden=!(expanded&&s.pick);if(expanded&&s.pick){$('wideCount').textContent='Выбрано: '+s.draft.size;
      $('wideAccept').disabled=busy||!s.draft.size;$('wideDiscard').disabled=busy;}
    for(const at of [2]){
      const pick=$('pick'+at),on=s.pick?.at===at;pick.hidden=!on;
      if(on){
        $('pickHelp'+at).textContent=s.rule==='convex'?'Щёлкните ребро в предпросмотре. NX подберёт касательные рёбра той же выпуклости.':s.rule==='tangent'?'Щёлкните ребро или кривую. NX продолжит цепочку по касательной в обе стороны.':acceptsSurface()?'Нажмите «Указать грань в NX…» и выберите грань на детали. Можно добавить несколько граней.':'Щёлкайте по рёбрам или кривым в предпросмотре. Повторный щелчок снимает выделение.';
        if(s.rule==='region')$('pickHelp'+at).textContent+=' Для области эскиза щёлкните её кривую в предпросмотре.';
        $('pickCount'+at).textContent='Выбрано: '+s.draft.size;pick.querySelector('[data-accept]').disabled=busy||!s.draft.size;}
    }
    $('wideHelp').hidden=!(expanded&&s.pick);if(expanded&&s.pick)$('wideHelp').textContent=s.notes[s.pick.at]||$('pickHelp'+s.pick.at).textContent;
    for(const i of [1,2,3]){const n=$('note'+i);n.textContent=s.notes[i];n.hidden=!s.notes[i];}
    for(const b of all('[data-method],[data-mode]'))b.disabled=busy||exporting||!loaded||(b.dataset.mode==='faceOuter'&&!s.perimeter.size);
    moveAside();draw();footer();document.querySelector('.window').inert=busy;
    if(s.screen==='done'){$('doneFile').textContent=replaceTarget;$('doneInfo').textContent=summary()+' · '+direction()+' · '+y[0]+' / '+y[1]+' · 1:1';}
  }
  buildList('yearList',[],()=>s.year,()=>{});
  function setRule(id){if(busy||s.pick?.type!=='edges')return;s.rule=id;s.list=null;s.notes[s.pick.at]='';viewport.clearHover();paint();}
  buildList('ruleList',rules.map(x=>x[2]+' · '+x[1]),()=>rules.findIndex(x=>x[0]===s.rule),i=>{setRule(rules[i][0]);$('ruleBtn').focus({preventScroll:true});});
  all('[data-rule]').forEach(b=>b.onclick=()=>setRule(b.dataset.rule));
  $('repickFace').onclick=()=>requestNxFace('projection');$('nativeRuleFace').onclick=()=>requestNxFace(s.rule);
  $('expandModel').onclick=()=>expandModel(!expanded);$('wideAccept').onclick=confirmGeometry;$('wideDiscard').onclick=discardPick;
  all('[data-method]').forEach(b=>b.addEventListener('click',()=>chooseMethod(b.dataset.method)));
  all('[data-mode]').forEach(b=>b.addEventListener('click',()=>pickMode(b.dataset.mode)));
  all('[data-open]').forEach(b=>b.addEventListener('click',()=>{
    const n=Number(b.dataset.open);if(s.stage===n||busy||exporting)return;
    if(s.pick){restorePick();clearNotes();s.notes[1]='Изменения набора не применены.';}
    if(n===2&&s.method==='curves'){startPick();return;}
    jump(n===3&&!secondOK()?(firstOK()?2:1):n===2&&!firstOK()?1:n);
  }));
  all('[data-accept]').forEach(b=>b.addEventListener('click',confirmGeometry));all('[data-discard]').forEach(b=>b.addEventListener('click',discardPick));
  $('fileEdit').addEventListener('click',()=>startPick());
  $('changeView').addEventListener('click',()=>{restorePick();clearNotes();jump(1);});
  for(const pair of [['yearBtn','yearList'],['ruleBtn','ruleList']]){
    const [b,l]=pair;$(b).addEventListener('click',()=>toggleList(l));$(b).addEventListener('keydown',ev=>{if(ev.key==='ArrowDown'){ev.preventDefault();if(!s.list)toggleList(l);}});
  }
  document.addEventListener('click',ev=>{if(s.list&&!ev.target.closest('.selectwrap')){s.list=null;paint();}});
  $('filename').addEventListener('input',ev=>{s.name=ev.target.value;footer();});
  $('go').addEventListener('click',()=>submit(false));$('cancel').addEventListener('click',closeMenu);$('close').addEventListener('click',closeMenu);
  $('again').addEventListener('click',()=>submit(true));$('backToFile').addEventListener('click',()=>{s.screen='menu';jump(3);});
  document.querySelector('.bar').addEventListener('pointerdown',e=>{if(e.button===0&&!e.target.closest('button')){e.preventDefault();send('drag');}});
  for(let i=1;i<=8;i++){const d=document.createElement('div');d.className='sidegrab'+([4,5,7,8].includes(i)?' corner':'');d.dataset.r=i;d.setAttribute('aria-hidden','true');d.onpointerdown=e=>{if(e.button===0){e.preventDefault();send('size|'+i);}};document.body.append(d);}
  document.addEventListener('keydown',ev=>{if(ev.key!=='Escape')return;ev.preventDefault();if(busy||exporting)return;
    if(s.list){const b=s.list==='yearList'?'yearBtn':'ruleBtn';s.list=null;paint();$(b).focus({preventScroll:true});}
    else if(expanded)expandModel(false);else if(s.pick)discardPick();else if(s.screen==='done'){s.screen='menu';jump(3);}else if(s.screen==='menu')closeMenu();});
  narrow.addEventListener('change',moveAside);paint();let booted=false;const boot=()=>{if(!booted){booted=true;readyMenu();}};requestAnimationFrame(()=>requestAnimationFrame(boot));setTimeout(boot,80);
})();
</script>
</body></html>
";
        private const string Fragment=@"<body data-page=""@PAGE@"" data-key=""@NONCE@"" data-year=""@YEAR@"" data-mode=""@MODE@""><header><span class=""caption"">@TITLE@</span></header><main><div class=""eyebrow"">@BADGE@</div><h1>@HEAD@</h1><p>@SUB@</p>@NOTE@@BODY@</main><footer>@FOOT@</footer></body>";
        private const string Document=@"<!doctype html><html lang=""ru""><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""><meta http-equiv=""Content-Security-Policy"" content=""default-src 'none'; script-src 'nonce-@NONCE@'; style-src 'unsafe-inline'; connect-src 'none'; object-src 'none'; frame-src 'none'; base-uri 'none'; form-action 'none'""><title>@TITLE@</title>
<style>
:root{color-scheme:light;--bg:#f8f7fb;--paper:#fff;--ink:#282532;--soft:#625c6e;--line:#dedbe5;--hover:#ebe7f5;--violet:#57456f;--ring:#b9a9cf;font:14px/1.45 ""Segoe UI"",system-ui,sans-serif;color:var(--ink)}*{box-sizing:border-box}html,body{height:100%;margin:0;overflow:hidden;background:var(--bg)}body{display:flex;flex-direction:column}button,input,textarea{font:inherit;color:inherit}button{cursor:pointer;border:1px solid var(--line);border-radius:12px;background:var(--paper);min-height:38px;padding:7px 16px;text-align:center}button:hover,.choice:hover,.popup button:hover{background:var(--hover);border-color:var(--ring);color:var(--violet)}button:active{background:#ded5ea}button:focus,main:focus{outline:0}html.keynav button:focus-visible,input:focus-visible,textarea:focus-visible,.keyboard{outline:0;outline-offset:0;border-color:#9886af}button:disabled{opacity:.46;cursor:default}button:disabled:hover{border-color:transparent;background:transparent;color:inherit}[hidden]{display:none!important}
.chrome{display:flex;align-items:center;gap:10px;padding:11px 15px 9px 19px;user-select:none;min-height:48px}.logo{display:grid;place-items:center;width:28px;height:28px;background:#eae6f1;color:#635377;border:1px solid #dad4e3;border-radius:8px;flex:none}.logo svg{width:19px;height:19px}.caption{font-weight:600;color:var(--soft);font-size:12px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis}.x{margin-left:auto;padding:0;width:30px;height:30px;min-height:30px;flex:0 0 30px;border-radius:50%;display:grid;place-items:center}.x svg{width:12px;height:12px;pointer-events:none}
main{padding:8px 22px 16px;overflow:auto;min-height:0;flex:1}h1{margin:4px 0 7px;font-size:clamp(21px,4vw,27px);line-height:1.19;font-weight:630;letter-spacing:-.025em}.eyebrow{color:#655474;font-weight:700;font-size:11px;letter-spacing:.10em}p{margin:0 0 14px;color:var(--soft)}.card{background:var(--paper);border:1px solid var(--line);border-radius:16px;padding:13px 14px}.steps{margin:0 0 12px;padding:0;list-style:none;counter-reset:step}.steps li{counter-increment:step;display:flex;align-items:baseline;gap:9px;margin:6px 0}.steps li:before{content:counter(step);width:19px;height:19px;flex:none;display:grid;place-items:center;border-radius:6px;background:#f1eef5;color:#675971;font:600 12px/1 ""Segoe UI"",sans-serif}.pair,.fields,footer{display:flex;align-items:center;gap:10px}.pair{flex-wrap:wrap}.pair button{flex:1 1 auto}.pair button:first-child{flex-grow:1.25}.curvepick{display:flex;align-items:center;gap:12px;margin-top:9px;font-size:12px;color:var(--soft)}.curvepick button{min-height:32px;padding:4px 12px}.primary{font-weight:600}.hint{font-size:12px;color:var(--soft);margin:10px 0 0}.note{border-left:3px solid #b6a5c9;padding:5px 10px;margin:5px 0 12px;font-size:13px;color:var(--violet)}.modes{display:grid;gap:5px}.choice{text-align:left;padding:6px 12px;min-height:34px}.tick{display:inline-block;width:19px;font-weight:700}.choice[aria-pressed=false] .tick{visibility:hidden}.fields{align-items:end;margin-top:12px}.fields label,.fields>div{display:flex;flex:1;min-width:0;flex-direction:column;gap:4px;font-size:12px;font-weight:600}.fields label{flex:1.28}input,textarea{width:100%;background:white;border:1px solid var(--line);border-radius:10px;padding:8px 11px;font-weight:400;font-size:14px}input:hover,textarea:hover{border-color:var(--ring)}#year{font-weight:400;text-align:left;display:flex;align-items:center;justify-content:space-between;gap:6px;white-space:nowrap;font-size:14px}.chev{width:15px;height:15px;flex:none}#year[aria-expanded=true] .chev{transform:rotate(180deg)}textarea{resize:none;min-height:84px;height:clamp(90px,40vh,235px);font:13px/1.5 ""Segoe UI"",sans-serif;user-select:text}.path{margin:0;overflow-wrap:anywhere;white-space:pre-wrap;user-select:text}
footer{flex:none;margin:0 12px 12px;padding:8px 10px;justify-content:flex-end;border:1px solid var(--line);background:#f2f0f6;border-radius:14px}footer button{min-height:34px}.left{margin-right:auto}.popup{position:fixed;z-index:5;overflow:auto;padding:5px;border:1px solid #d7d1df;border-radius:13px;background:white;box-shadow:0 5px 18px #33263e22;outline:none}.popup button{display:flex;align-items:center;gap:3px;width:100%;min-height:29px;text-align:left;padding:5px 8px;border:1px solid transparent;border-radius:8px;font-size:13px;white-space:nowrap}.popup button.keyboard{outline:0;background:var(--hover);border-color:var(--ring)}*::-webkit-scrollbar{width:9px;height:9px}*::-webkit-scrollbar-thumb{border:2px solid var(--paper);background:#c8c0d1;border-radius:4px}*::-webkit-scrollbar-track{background:var(--paper)}@media(max-width:460px){main{padding:6px 12px 12px}.pair,.fields{flex-wrap:wrap}.fields>*{min-width:145px!important}footer{gap:5px}footer button{padding:5px 9px}}@media(forced-colors:active){html.keynav button:focus-visible,.popup button.keyboard{outline:0;outline-offset:0;border-color:Highlight}}
.grip{position:fixed;z-index:9;touch-action:none;user-select:none}.grip[data-edge=""1""],.grip[data-edge=""2""]{top:14px;bottom:14px;width:5px;cursor:ew-resize}.grip[data-edge=""1""]{left:0}.grip[data-edge=""2""]{right:0}.grip[data-edge=""3""],.grip[data-edge=""6""]{left:14px;right:14px;height:5px;cursor:ns-resize}.grip[data-edge=""3""]{top:0}.grip[data-edge=""6""]{bottom:0}.grip.corner{width:16px;height:16px}.tl{left:2px;top:2px;cursor:nwse-resize}.tr{right:2px;top:2px;cursor:nesw-resize}.bl{left:2px;bottom:2px;cursor:nesw-resize}.br{right:3px;bottom:3px;cursor:nwse-resize}.br:after{content:'';position:absolute;inset:2px 3px 3px 2px;background:repeating-linear-gradient(135deg,transparent 0 2px,#aaa2b4 2px 3px);clip-path:polygon(100% 0,100% 100%,0 100%)}
</style></head><body data-page=""@PAGE@"" data-key=""@NONCE@"" data-year=""@YEAR@"" data-mode=""@MODE@""><header class=""chrome"" id=""chrome""><span class=""logo""><svg viewBox=""0 0 24 24"" fill=""none"" stroke=""currentColor"" stroke-width=""1.6"" aria-hidden=""true""><path d=""m3 10 9-5 9 5-9 5z M3 14l9 5 9-5""/></svg></span><span class=""caption"">@TITLE@</span><button type=""button"" class=""x"" aria-label=""Закрыть окно"" title=""Закрыть"" data-act=""cancel""><svg viewBox=""0 0 12 12"" aria-hidden=""true"" fill=""none"" stroke=""currentColor"" stroke-width=""1.45"" stroke-linecap=""round""><path d=""m3 3 6 6m0-6-6 6""/></svg></button></header><main tabindex=""-1""><div class=""eyebrow"">@BADGE@</div><h1>@HEAD@</h1><p>@SUB@</p>@NOTE@@BODY@</main><footer>@FOOT@</footer><div class=""popup"" id=""pop"" role=""listbox"" aria-label=""Редакция DXF"" tabindex=""-1"" hidden></div>
<script nonce=""@NONCE@"">
'use strict';(()=>{const $=q=>document.querySelector(q), $$=q=>[...document.querySelectorAll(q)], b=document.body,pop=$('#pop');
const sizeKey='nx.dxf.window-size.v1';let year,name,key,page,yi,mode,entries;
const bridge=window.chrome.webview,send=(cmd,...data)=>bridge.postMessage([key,cmd,...data].join('|'));
let menu=null,back=null,active=-1,deadline=0,prefix='',target=null,pasteTo=null;
const btn=(s)=>{let x=document.createElement('button');x.type='button';x.textContent=s;return x};
function update(){if(year){$('#current').textContent=entries[yi];let pick=$('#curvepick');pick.hidden=mode!=='selection';$('[data-act=go]').disabled=mode==='selection'&&+pick.dataset.count===0;}$$('[data-mode-id]').forEach(x=>{let on=x.dataset.modeId===mode;x.setAttribute('aria-pressed',on);if(on)$('#modehint').textContent=x.dataset.hint})}
function closeMenu(focus=true){if(!menu)return;menu=null;pop.hidden=true;pop.replaceChildren();if(year)year.setAttribute('aria-expanded','false');if(focus&&back)back.focus({preventScroll:true});back=null;active=-1}
function place(x,y,above,width){let gap=4,edge=8;pop.style.width=Math.min(width,innerWidth-2*edge)+'px';let needed=pop.scrollHeight+2,down=innerHeight-y-edge-gap,up=above-edge-gap,below=down>=needed||down>=up,space=Math.max(36,below?down:up);pop.style.maxHeight=Math.min(innerHeight-edge*2,space)+'px';let h=pop.getBoundingClientRect().height;pop.style.left=Math.max(edge,Math.min(x,innerWidth-pop.offsetWidth-edge))+'px';pop.style.top=Math.max(edge,Math.min(below?y+gap:above-h-gap,innerHeight-h-edge))+'px'}
function focusRow(i,keyboard){const rows=[...pop.children];if(!rows[i]||rows[i].disabled)return;active=i;rows.forEach((e,n)=>e.classList.toggle('keyboard',keyboard&&n===i));pop.setAttribute('aria-activedescendant',rows[i].id);if(keyboard)rows[i].scrollIntoView({block:'nearest'})}
function openMenu(kind,anchor,labels,allowed,current,choose,x,y,above,width){closeMenu(false);menu=kind;back=anchor;active=-1;prefix='';pop.replaceChildren();pop.scrollTop=0;pop.style.maxHeight='none';pop.setAttribute('role',kind==='year'?'listbox':'menu');pop.setAttribute('aria-label',kind==='year'?'Редакция DXF':'Действия с текстом');
 labels.forEach((s,i)=>{const e=btn('');e.tabIndex=-1;e.id='item'+i;e.setAttribute('role',kind==='year'?'option':'menuitem');if(kind==='year'){e.setAttribute('aria-selected',String(i===yi));const mark=document.createElement('span');mark.className='tick';mark.textContent=i===yi?'✓':'';mark.setAttribute('aria-hidden','true');e.append(mark)}e.append(document.createTextNode(s));e.disabled=!allowed[i];e.onpointermove=()=>focusRow(i,false);e.onmousedown=v=>v.preventDefault();e.onclick=()=>{closeMenu(true);choose(i)};pop.append(e)});
 pop.hidden=false;place(x,y,above,width);if(kind==='year')year.setAttribute('aria-expanded','true');pop.focus({preventScroll:true});focusRow(current,false);if(current>=0)pop.children[current].scrollIntoView({block:'nearest'})}
function formats(){if(menu==='year'){closeMenu();return}let r=year.getBoundingClientRect();openMenu('year',year,entries,entries.map(()=>true),yi,i=>{yi=i;update()},r.left,r.bottom,r.top,Math.max(r.width,182))}
function editMenu(e,x,y){let ro=e.readOnly,sel=e.selectionEnd>e.selectionStart,all=e.value.length>0;let items=ro?['Копировать','Выделить всё']:['Отменить ввод','Вырезать','Копировать','Вставить','Удалить','Выделить всё'];let ok=ro?[sel,all]:[document.queryCommandEnabled('undo'),sel,sel,true,sel,all];let start=e.selectionStart,end=e.selectionEnd;openMenu('text',e,items,ok,ok.indexOf(true),i=>{e.focus();e.setSelectionRange(start,end);switch(items[i]){case 'Выделить всё':e.select();break;case 'Копировать':send('copy',e.value.substring(start,end));break;case 'Вырезать':send('copy',e.value.substring(start,end));document.execCommand('delete');break;case 'Удалить':document.execCommand('delete');break;case 'Отменить ввод':document.execCommand('undo');break;case 'Вставить':pasteTo=e;send('paste');break}},x,y,y,178)}
document.addEventListener('contextmenu',e=>{e.preventDefault();let f=e.target.closest('input,textarea');if(f){let r=f.getBoundingClientRect();editMenu(f,e.clientX||r.left+8,e.clientY||r.top+10)}});
bridge.addEventListener('message',e=>{
 const data=e.data;if(typeof data!=='string')return;
 if(data.startsWith('page|')){
  const next=new DOMParser().parseFromString(data.slice(5),'text/html').body;
  const cap=next.querySelector('.caption'),main=next.querySelector('main'),foot=next.querySelector('footer');
  if(!cap||!main||!foot||!next.dataset.key)return;
  closeMenu(false);pasteTo=null;Object.assign(b.dataset,next.dataset);document.title=$('.caption').textContent=cap.textContent;
  $('main').replaceChildren(...main.childNodes);$('footer').replaceChildren(...foot.childNodes);$('main').scrollTop=0;mount();
 }else if(data.startsWith('focus|'+key+'|')&&page==='surface'){
  const action=data.split('|')[2];if(['face','view','curves','cancel'].includes(action)){
   document.documentElement.classList.add('keynav');const el=document.querySelector('[data-act='+action+']');if(el)el.focus({preventScroll:true});}
 }else if(data.startsWith('size|')){
  const v=data.slice(5);if(/^[0-9]{2,5}\|[0-9]{2,5}$/.test(v))try{localStorage.setItem(sizeKey,v)}catch(_){}
 }else if(data.startsWith('paste|'+key+'|')&&pasteTo===name&&name){
  name.focus();document.execCommand('insertText',false,data.slice(key.length+7));pasteTo=null;
 }
});
document.addEventListener('pointerdown',e=>{document.documentElement.classList.remove('keynav');if(menu&&!pop.contains(e.target)&&!e.target.closest('#year'))closeMenu(false);if(e.button===0&&e.target.dataset.edge){e.preventDefault();send('size',e.target.dataset.edge);return}if(e.button===0&&e.target.closest('#chrome')&&!e.target.closest('button')){e.preventDefault();send('drag')}});
function action(cmd){if(cmd==='year'){formats();return}if(cmd==='go'&&$('[data-act=go]').disabled)return;if(cmd==='go'||cmd==='back'||cmd==='pick'){send(cmd,mode,String(yi),name.value);return}if(cmd==='copyreport'){send(cmd);return}send(cmd)}
document.addEventListener('click',e=>{let x=e.target.closest('button');if(!x)return;if(x.dataset.modeId){mode=x.dataset.modeId;update();if(mode==='selection'&&+$('#curvepick').dataset.count===0)action('pick')}else if(x.dataset.act)action(x.dataset.act)});
document.addEventListener('keydown',e=>{let k=e.key;if(k==='Tab'||k.startsWith('Arrow'))document.documentElement.classList.add('keynav');if(menu){const rows=[...pop.children];if(k==='Escape'||k==='F4'||(k==='ArrowUp'&&e.altKey)){e.preventDefault();closeMenu();return}if(k==='Tab'){closeMenu();return}if(k==='Enter'||k===' '){e.preventDefault();if(active>=0)rows[active].click();return}let dir=k==='ArrowDown'?1:k==='ArrowUp'?-1:0;let j=active;if(k==='Home'||k==='End'){dir=k==='Home'?1:-1;j=dir>0?-1:rows.length}if(dir){e.preventDefault();do{j+=dir}while(rows[j]&&rows[j].disabled);focusRow(j,true);return}if(k.length===1&&menu==='year'){let now=Date.now();prefix=(now<deadline?prefix:'')+k.toLowerCase();deadline=now+800;let i=entries.findIndex(s=>s.toLowerCase().startsWith(prefix));if(i>=0)focusRow(i,true)}return}
 if(k==='Escape'){e.preventDefault();action('cancel')}else if(year&&document.activeElement===year&&['ArrowDown','ArrowUp','F4'].includes(k)){e.preventDefault();formats()}else if(k==='Enter'&&name&&document.activeElement===name){e.preventDefault();action('go')}});
window.addEventListener('resize',()=>closeMenu(false));document.querySelector('main').addEventListener('scroll',()=>{if(menu==='year'&&year){let r=year.getBoundingClientRect();place(r.left,r.bottom,r.top,Math.max(r.width,182))}else if(menu)closeMenu(false)});
function mount(){
 key=b.dataset.key;page=b.dataset.page;yi=+b.dataset.year;mode=b.dataset.mode;year=$('#year');name=$('#name');entries=$$('#years option').map(o=>o.textContent);
 document.documentElement.classList.remove('keynav');update();if(page==='surface'){$('main').focus({preventScroll:true})}else if(name){name.focus({preventScroll:true});name.select()}else{let el=$('[data-initial]');if(el)el.focus({preventScroll:true})}
 // Signal the host after layout/paint. Off-screen Chromium can throttle animation frames.
 let announced=false,token=key;const announce=()=>{if(announced||key!==token)return;announced=true;
  let sz=['0','0'];try{const s=(localStorage.getItem(sizeKey)||'').split('|');if(s.length===2)sz=s;}catch(_){}
  send('ready',...sz);window.dispatchEvent(new Event('nx-dxf-ready'));
 };
 requestAnimationFrame(()=>requestAnimationFrame(announce));setTimeout(announce,120);
}
['','', '', 'corner tl','corner tr','','corner bl','corner br'].forEach((cls,i)=>{let h=document.createElement('div');h.className='grip '+cls;h.dataset.edge=String(i+1);h.setAttribute('aria-hidden','true');h.title='Потяните, чтобы изменить размер окна';b.append(h)});
mount();
})();
</script></body></html>
";
        // Unmodified Microsoft WebView2Loader.dll x64, Microsoft.Web.WebView2 1.0.2903.40.
        /*
Copyright (C) Microsoft Corporation. All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are
met:

   * Redistributions of source code must retain the above copyright
notice, this list of conditions and the following disclaimer.
   * Redistributions in binary form must reproduce the above
copyright notice, this list of conditions and the following disclaimer
in the documentation and/or other materials provided with the
distribution.
   * The name of Microsoft Corporation, or the names of its contributors
may not be used to endorse or promote products derived from this
software without specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS
"AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT
LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR
A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT
OWNER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE,
DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY
THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
        */
        private const string LoaderBase64=
            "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"+
            "2Q7rBWYPc9kPD1fAQbkPAAAAZg90wWYP18CFwA+EMwEAAA+80E2F0nUGRY1Z8usURTPbi8K5EAAAAEkrykg7wUEPksNBi8ErwkE7wQ+HzwAAAIuMhigqAQBIA87/4WYP"+
            "c/kBZg9z2QHptAAAAGYPc/kCZg9z2QLppQAAAGYPc/kDZg9z2QPplgAAAGYPc/kEZg9z2QTphwAAAGYPc/kFZg9z2QXre2YPc/kGZg9z2Qbrb2YPc/kHZg9z2QfrY2YP"+
            "c/kIZg9z2QjrV2YPc/kJZg9z2QnrS2YPc/kKZg9z2QrrP2YPc/kLZg9z2QvrM2YPc/kMZg9z2QzrJ2YPc/kNZg9z2Q3rG2YPc/kOZg9z2Q7rD2YPc/kPZg9z2Q/rAw9X"+
            "yUWF2w+F4gAAAPMPb1cQZg9vwmYPdMNmD9fAhcB1NUiL00mLyEiLXCQQSIt0JBhf6dMBAABNhdJ10EQ4VwEPhKgAAABIi1wkEEiLdCQYX+m0AQAAD7zIi8FJK8JIg8AQ"+
            "SIP4EHe5RCvJQYP5D3d5QouMjmgqAQBIA87/4WYPc/oB62VmD3P6AuteZg9z+gPrV2YPc/oE61BmD3P6BetJZg9z+gbrQmYPc/oH6ztmD3P6COs0Zg9z+gnrLWYPc/oK"+
            "6yZmD3P6C+sfZg9z+gzrGGYPc/oN6xFmD3P6DusKZg9z+g/rAw9X0mYP68pBD7YAhMB0OA8fQAAPH4QAAAAAAA++wGYPbsBmD2DAZg9gwGYPcMAAZg90wWYP18CFwHUa"+
            "QQ+2QAFJ/8CEwHXUM8BIi1wkEEiLdCQYX8NIi1wkEEmLwEiLdCQYX8MPHwAiJwEAKScBADAnAQA3JwEAPicBAEUnAQBMJwEAUycBAFonAQBhJwEAaCcBAG8nAQB2JwEA"+
            "fScBAIQnAQDeJwEA7ScBAPwnAQALKAEAGigBACYoAQAyKAEAPigBAEooAQBWKAEAYigBAG4oAQB6KAEAhigBAJIoAQCeKAEAHCkBACMpAQAqKQEAMSkBADgpAQA/KQEA"+
            "RikBAE0pAQBUKQEAWykBAGIpAQBpKQEAcCkBAHcpAQB+KQEAhSkBAEiD7FhIiwWNBQEASDPESIlEJEAzwEyLykiD+CBMi8Fzd8ZEBCAASP/ASIP4IHzwigLrHw+20EjB"+
            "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"+
            "SIPEIF3pXqL//8xAVUiD7DBIi+qLTWBIg8QwXelHov//zEBVSIPsIEiL6rkIAAAASIPEIF3pOlr//8xAVUiD7DBIi+pIi01ASIPEMF3pVnv//8xAVUiD7CBIi+pIiwGB"+
            "OAUAAMB0DIE4HQAAwHQEM8DrBbgBAAAASIPEIF3DzEiNBerPAADpVAAAAEiNBebPAADpSAAAAEiNBeLPAADpPAAAAEiNBd7PAADpMAAAAEiNBdrPAADpJAAAAEiNBdbP"+
            "AADpGAAAAEiNBdLPAADpDAAAAEiNBc7PAADpAAAAAFFSQVBBUUiD7EhmD38EJGYPf0wkEGYPf1QkIGYPf1wkMEiL0EiNDaaWAADoVd/+/2YPbwQkZg9vTCQQZg9vVCQg"+
            "Zg9vXCQwSIPESEFZQVhaWf/gSI0Ff88AAOkMAAAASI0Fe88AAOkAAAAAUVJBUEFRSIPsSGYPfwQkZg9/TCQQZg9/VCQgZg9/XCQwSIvQSI0NW5YAAOjq3v7/Zg9vBCRm"+
            "D29MJBBmD29UJCBmD29cJDBIg8RIQVlBWFpZ/+DMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzM"+
            "zMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzM"+
            "zMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzM"+
            "zMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzM"+
            "AAAAAAAAAAB4+AGAAQAAANBCAIABAAAAsEIAgAEAAABVbmtub3duIGV4Y2VwdGlvbgAAAAAAAADw+AGAAQAAANBCAIABAAAAsEIAgAEAAABiYWQgYWxsb2NhdGlvbgAA"+
            "cPkBgAEAAADQQgCAAQAAALBCAIABAAAAYmFkIGFycmF5IG5ldyBsZW5ndGgAAAAA+PkBgAEAAAAgRACAAQAAAAAAAAAAAAAASwBFAFIATgBFAEwAMwAyAC4ARABMAEwA"+
            "AAAAAAAAAABBY3F1aXJlU1JXTG9ja0V4Y2x1c2l2ZQBSZWxlYXNlU1JXTG9ja0V4Y2x1c2l2ZQAAAAAAAAAAAEABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABAMAKAAQAAAAAAAAAAAAAAAAAAAAAAAAD4AQKAAQAAAAACAoABAAAA"+
            "qAACgAEAAABUAAAAAAAAAAAFAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIAgKAAQAAABACAoABAAAAGAICgAEAAAAgAgKAAQAAACgCAoABAAAA"+
            "/////////////////////wAAAAAAAAAAAAAAAAAAAAD//v/9//7//P/+//3//v/7GRIZCxkSGQQZEhkLGRIZACkAAIABAAAAAAAAAAAAAAAAAAAAAAAAAA8AAAAAAAAA"+
            "IAWTGQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAApAACAAQAAAAAAAAAAAAAAAAAAAAAAAAAPAAAAAAAAACAFkxkAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAHBlAIABAAAA"+
            "EGkAgAEAAAAAAAAAAAAAALBpAIABAAAAAAAAAAAAAAAgwACAAQAAAFDAAIABAAAAkGkAgAEAAACgaQCAAQAAANDEAIABAAAAIMUAgAEAAACQxQCAAQAAALDFAIABAAAA"+
            "AAAAAAAAAADwaQCAAQAAAMDFAIABAAAAAMYAgAEAAADwzACAAQAAADDNAIABAAAAcM8AgAEAAACgzwCAAQAAAMDPAIABAAAAAAAAAAAAAAAAAAAAAAAAAKBqAIABAAAA"+
            "AAAAAAAAAABAagCAAQAAAAAAAAAAAAAAAGoAgAEAAABwaQCAAQAAAIBpAIABAAAAMGkAgAEAAABgaQCAAQAAAG0AcwBjAG8AcgBlAGUALgBkAGwAbAAAAENvckV4aXRQ"+
            "cm9jZXNzAAAiBZMZAAAAAAAAAAAAAAAAAAAAAAEAAAAQFQIAIAAAAAAAAAAFAAAAIgWTGQEAAAAsFQIAAAAAAAAAAAABAAAAOBUCADAAAAAAAAAABQAAACIFkxkBAAAA"+
            "LBUCAAAAAAAAAAAAAQAAAMgVAgAoAAAAAAAAAAEAAAAiBZMZAQAAACwVAgAAAAAAAAAAAAAAAAAAAAAAIAAAAAAAAAABAAAAAAAAAAAAAAAFAADACwAAAAAAAAAAAAAA"+
            "HQAAwAQAAAAAAAAAAAAAAJYAAMAEAAAAAAAAAAAAAACNAADACAAAAAAAAAAAAAAAjgAAwAgAAAAAAAAAAAAAAI8AAMAIAAAAAAAAAAAAAACQAADACAAAAAAAAAAAAAAA"+
            "kQAAwAgAAAAAAAAAAAAAAJIAAMAIAAAAAAAAAAAAAACTAADACAAAAAAAAAAAAAAAtAIAwAgAAAAAAAAAAAAAALUCAMAIAAAAAAAAAAAAAAAMAAAAAAAAAAMAAAAAAAAA"+
            "CQAAAAAAAABw+gGAAQAAANBCAIABAAAAsEIAgAEAAABiYWQgZXhjZXB0aW9uAAAAoH0BgAEAAAAIAAAAAAAAALB9AYABAAAABwAAAAAAAAC4fQGAAQAAAAgAAAAAAAAA"+
            "yH0BgAEAAAAJAAAAAAAAANh9AYABAAAACgAAAAAAAADofQGAAQAAAAoAAAAAAAAA+H0BgAEAAAAMAAAAAAAAAAh+AYABAAAACQAAAAAAAAAUfgGAAQAAAAYAAAAAAAAA"+
            "IH4BgAEAAAAJAAAAAAAAADB+AYABAAAACQAAAAAAAABAfgGAAQAAAAkAAAAAAAAAUH4BgAEAAAAHAAAAAAAAAFh+AYABAAAACgAAAAAAAABofgGAAQAAAAsAAAAAAAAA"+
            "eH4BgAEAAAAJAAAAAAAAAIJ+AYABAAAAAAAAAAAAAACEfgGAAQAAAAQAAAAAAAAAkH4BgAEAAAAHAAAAAAAAAJh+AYABAAAAAQAAAAAAAACcfgGAAQAAAAIAAAAAAAAA"+
            "oH4BgAEAAAACAAAAAAAAAKR+AYABAAAAAQAAAAAAAACofgGAAQAAAAIAAAAAAAAArH4BgAEAAAACAAAAAAAAALB+AYABAAAAAgAAAAAAAAC4fgGAAQAAAAgAAAAAAAAA"+
            "xH4BgAEAAAACAAAAAAAAAMh+AYABAAAAAQAAAAAAAADMfgGAAQAAAAIAAAAAAAAA0H4BgAEAAAACAAAAAAAAANR+AYABAAAAAQAAAAAAAADYfgGAAQAAAAEAAAAAAAAA"+
            "3H4BgAEAAAABAAAAAAAAAOB+AYABAAAAAwAAAAAAAADkfgGAAQAAAAEAAAAAAAAA6H4BgAEAAAABAAAAAAAAAOx+AYABAAAAAQAAAAAAAADwfgGAAQAAAAIAAAAAAAAA"+
            "9H4BgAEAAAABAAAAAAAAAPh+AYABAAAAAgAAAAAAAAD8fgGAAQAAAAEAAAAAAAAAAH8BgAEAAAACAAAAAAAAAAR/AYABAAAAAQAAAAAAAAAIfwGAAQAAAAEAAAAAAAAA"+
            "DH8BgAEAAAABAAAAAAAAABB/AYABAAAAAgAAAAAAAAAUfwGAAQAAAAIAAAAAAAAAGH8BgAEAAAACAAAAAAAAABx/AYABAAAAAgAAAAAAAAAgfwGAAQAAAAIAAAAAAAAA"+
            "JH8BgAEAAAACAAAAAAAAACh/AYABAAAAAgAAAAAAAAAsfwGAAQAAAAMAAAAAAAAAMH8BgAEAAAADAAAAAAAAADR/AYABAAAAAgAAAAAAAAA4fwGAAQAAAAIAAAAAAAAA"+
            "PH8BgAEAAAACAAAAAAAAAEB/AYABAAAACQAAAAAAAABQfwGAAQAAAAkAAAAAAAAAYH8BgAEAAAAHAAAAAAAAAGh/AYABAAAACAAAAAAAAAB4fwGAAQAAABQAAAAAAAAA"+
            "kH8BgAEAAAAIAAAAAAAAAKB/AYABAAAAEgAAAAAAAAC4fwGAAQAAABwAAAAAAAAA2H8BgAEAAAAdAAAAAAAAAPh/AYABAAAAHAAAAAAAAAAYgAGAAQAAAB0AAAAAAAAA"+
            "OIABgAEAAAAcAAAAAAAAAFiAAYABAAAAIwAAAAAAAACAgAGAAQAAABoAAAAAAAAAoIABgAEAAAAgAAAAAAAAAMiAAYABAAAAHwAAAAAAAADogAGAAQAAACYAAAAAAAAA"+
            "EIEBgAEAAAAaAAAAAAAAADCBAYABAAAADwAAAAAAAABAgQGAAQAAAAMAAAAAAAAARIEBgAEAAAAFAAAAAAAAAFCBAYABAAAADwAAAAAAAABggQGAAQAAACMAAAAAAAAA"+
            "hIEBgAEAAAAGAAAAAAAAAJCBAYABAAAACQAAAAAAAACggQGAAQAAAA4AAAAAAAAAsIEBgAEAAAAaAAAAAAAAANCBAYABAAAAHAAAAAAAAADwgQGAAQAAACUAAAAAAAAA"+
            "GIIBgAEAAAAkAAAAAAAAAECCAYABAAAAJQAAAAAAAABoggGAAQAAACsAAAAAAAAAmIIBgAEAAAAaAAAAAAAAALiCAYABAAAAIAAAAAAAAADgggGAAQAAACIAAAAAAAAA"+
            "CIMBgAEAAAAoAAAAAAAAADiDAYABAAAAKgAAAAAAAABogwGAAQAAABsAAAAAAAAAiIMBgAEAAAAMAAAAAAAAAJiDAYABAAAAEQAAAAAAAACwgwGAAQAAAAsAAAAAAAAA"+
            "gn4BgAEAAAAAAAAAAAAAAMCDAYABAAAAEQAAAAAAAADYgwGAAQAAABsAAAAAAAAA+IMBgAEAAAASAAAAAAAAABCEAYABAAAAHAAAAAAAAAAwhAGAAQAAABkAAAAAAAAA"+
            "gn4BgAEAAAAAAAAAAAAAAMh+AYABAAAAAQAAAAAAAADcfgGAAQAAAAEAAAAAAAAAEH8BgAEAAAACAAAAAAAAAAh/AYABAAAAAQAAAAAAAADofgGAAQAAAAEAAAAAAAAA"+
            "kH8BgAEAAAAIAAAAAAAAAFCEAYABAAAAFQAAAAAAAABfX2Jhc2VkKAAAAAAAAAAAX19jZGVjbABfX3Bhc2NhbAAAAAAAAAAAX19zdGRjYWxsAAAAAAAAAF9fdGhpc2Nh"+
            "bGwAAAAAAABfX2Zhc3RjYWxsAAAAAAAAX192ZWN0b3JjYWxsAAAAAF9fY2xyY2FsbAAAAF9fZWFiaQAAAAAAAF9fc3dpZnRfMQAAAAAAAABfX3N3aWZ0XzIAAAAAAAAA"+
            "X19zd2lmdF8zAAAAAAAAAF9fcHRyNjQAX19yZXN0cmljdAAAAAAAAF9fdW5hbGlnbmVkAAAAAAByZXN0cmljdCgAAAAgbmV3AAAAAAAAAAAgZGVsZXRlAD0AAAA+PgAA"+
            "PDwAACEAAAA9PQAAIT0AAFtdAAAAAAAAb3BlcmF0b3IAAAAALT4AACoAAAArKwAALS0AAC0AAAArAAAAJgAAAC0+KgAvAAAAJQAAADwAAAA8PQAAPgAAAD49AAAsAAAA"+
            "KCkAAH4AAABeAAAAfAAAACYmAAB8fAAAKj0AACs9AAAtPQAALz0AACU9AAA+Pj0APDw9ACY9AAB8PQAAXj0AAGB2ZnRhYmxlJwAAAAAAAABgdmJ0YWJsZScAAAAAAAAA"+
            "YHZjYWxsJwBgdHlwZW9mJwAAAAAAAAAAYGxvY2FsIHN0YXRpYyBndWFyZCcAAAAAYHN0cmluZycAAAAAAAAAAGB2YmFzZSBkZXN0cnVjdG9yJwAAAAAAAGB2ZWN0b3Ig"+
            "ZGVsZXRpbmcgZGVzdHJ1Y3RvcicAAAAAYGRlZmF1bHQgY29uc3RydWN0b3IgY2xvc3VyZScAAABgc2NhbGFyIGRlbGV0aW5nIGRlc3RydWN0b3InAAAAAGB2ZWN0b3Ig"+
            "Y29uc3RydWN0b3IgaXRlcmF0b3InAAAAYHZlY3RvciBkZXN0cnVjdG9yIGl0ZXJhdG9yJwAAAABgdmVjdG9yIHZiYXNlIGNvbnN0cnVjdG9yIGl0ZXJhdG9yJwAAAAAA"+
            "YHZpcnR1YWwgZGlzcGxhY2VtZW50IG1hcCcAAAAAAABgZWggdmVjdG9yIGNvbnN0cnVjdG9yIGl0ZXJhdG9yJwAAAAAAAAAAYGVoIHZlY3RvciBkZXN0cnVjdG9yIGl0"+
            "ZXJhdG9yJwBgZWggdmVjdG9yIHZiYXNlIGNvbnN0cnVjdG9yIGl0ZXJhdG9yJwAAYGNvcHkgY29uc3RydWN0b3IgY2xvc3VyZScAAAAAAABgdWR0IHJldHVybmluZycA"+
            "YEVIAGBSVFRJAAAAAAAAAGBsb2NhbCB2ZnRhYmxlJwBgbG9jYWwgdmZ0YWJsZSBjb25zdHJ1Y3RvciBjbG9zdXJlJwAgbmV3W10AAAAAAAAgZGVsZXRlW10AAAAAAAAA"+
            "YG9tbmkgY2FsbHNpZycAAGBwbGFjZW1lbnQgZGVsZXRlIGNsb3N1cmUnAAAAAAAAYHBsYWNlbWVudCBkZWxldGVbXSBjbG9zdXJlJwAAAABgbWFuYWdlZCB2ZWN0b3Ig"+
            "Y29uc3RydWN0b3IgaXRlcmF0b3InAAAAYG1hbmFnZWQgdmVjdG9yIGRlc3RydWN0b3IgaXRlcmF0b3InAAAAAGBlaCB2ZWN0b3IgY29weSBjb25zdHJ1Y3RvciBpdGVy"+
            "YXRvcicAAABgZWggdmVjdG9yIHZiYXNlIGNvcHkgY29uc3RydWN0b3IgaXRlcmF0b3InAAAAAABgZHluYW1pYyBpbml0aWFsaXplciBmb3IgJwAAAAAAAGBkeW5hbWlj"+
            "IGF0ZXhpdCBkZXN0cnVjdG9yIGZvciAnAAAAAAAAAABgdmVjdG9yIGNvcHkgY29uc3RydWN0b3IgaXRlcmF0b3InAAAAAAAAYHZlY3RvciB2YmFzZSBjb3B5IGNvbnN0"+
            "cnVjdG9yIGl0ZXJhdG9yJwAAAAAAAAAAYG1hbmFnZWQgdmVjdG9yIGNvcHkgY29uc3RydWN0b3IgaXRlcmF0b3InAAAAAAAAYGxvY2FsIHN0YXRpYyB0aHJlYWQgZ3Vh"+
            "cmQnAAAAAABvcGVyYXRvciAiIiAAAAAAb3BlcmF0b3IgY29fYXdhaXQAAAAAAAAAb3BlcmF0b3I8PT4AAAAAACBUeXBlIERlc2NyaXB0b3InAAAAAAAAACBCYXNlIENs"+
            "YXNzIERlc2NyaXB0b3IgYXQgKAAAAAAAIEJhc2UgQ2xhc3MgQXJyYXknAAAAAAAAIENsYXNzIEhpZXJhcmNoeSBEZXNjcmlwdG9yJwAAAAAgQ29tcGxldGUgT2JqZWN0"+
            "IExvY2F0b3InAAAAAAAAAGBhbm9ueW1vdXMgbmFtZXNwYWNlJwAAAAAAAAAAAAAAIIUBgAEAAABghQGAAQAAAJiFAYABAAAA0IUBgAEAAAAghgGAAQAAAICGAYABAAAA"+
            "0IYBgAEAAAAQhwGAAQAAAFCHAYABAAAAkIcBgAEAAADQhwGAAQAAABCIAYABAAAAYIgBgAEAAADAiAGAAQAAABCJAYABAAAAYIkBgAEAAAB4iQGAAQAAAJCJAYABAAAA"+
            "qIkBgAEAAADAiQGAAQAAAAiKAYABAAAAAAAAAAAAAABhAHAAaQAtAG0AcwAtAHcAaQBuAC0AYwBvAHIAZQAtAGQAYQB0AGUAdABpAG0AZQAtAGwAMQAtADEALQAxAAAA"+
            "YQBwAGkALQBtAHMALQB3AGkAbgAtAGMAbwByAGUALQBmAGkAbABlAC0AbAAxAC0AMgAtADQAAABhAHAAaQAtAG0AcwAtAHcAaQBuAC0AYwBvAHIAZQAtAGYAaQBsAGUA"+
            "LQBsADEALQAyAC0AMgAAAGEAcABpAC0AbQBzAC0AdwBpAG4ALQBjAG8AcgBlAC0AbABvAGMAYQBsAGkAegBhAHQAaQBvAG4ALQBsADEALQAyAC0AMQAAAAAAAAAAAAAA"+
            "YQBwAGkALQBtAHMALQB3AGkAbgAtAGMAbwByAGUALQBsAG8AYwBhAGwAaQB6AGEAdABpAG8AbgAtAG8AYgBzAG8AbABlAHQAZQAtAGwAMQAtADIALQAwAAAAAAAAAAAA"+
            "YQBwAGkALQBtAHMALQB3AGkAbgAtAGMAbwByAGUALQBwAHIAbwBjAGUAcwBzAHQAaAByAGUAYQBkAHMALQBsADEALQAxAC0AMgAAAAAAAABhAHAAaQAtAG0AcwAtAHcA"+
            "aQBuAC0AYwBvAHIAZQAtAHMAdAByAGkAbgBnAC0AbAAxAC0AMQAtADAAAAAAAAAAYQBwAGkALQBtAHMALQB3AGkAbgAtAGMAbwByAGUALQBzAHkAbgBjAGgALQBsADEA"+
            "LQAyAC0AMAAAAAAAAAAAAGEAcABpAC0AbQBzAC0AdwBpAG4ALQBjAG8AcgBlAC0AcwB5AHMAaQBuAGYAbwAtAGwAMQAtADIALQAxAAAAAABhAHAAaQAtAG0AcwAtAHcA"+
            "aQBuAC0AYwBvAHIAZQAtAHcAaQBuAHIAdAAtAGwAMQAtADEALQAwAAAAAAAAAAAAYQBwAGkALQBtAHMALQB3AGkAbgAtAGMAbwByAGUALQB4AHMAdABhAHQAZQAtAGwA"+
            "MgAtADEALQAwAAAAAAAAAGEAcABpAC0AbQBzAC0AdwBpAG4ALQByAHQAYwBvAHIAZQAtAG4AdAB1AHMAZQByAC0AdwBpAG4AZABvAHcALQBsADEALQAxAC0AMAAAAAAA"+
            "YQBwAGkALQBtAHMALQB3AGkAbgAtAHMAZQBjAHUAcgBpAHQAeQAtAHMAeQBzAHQAZQBtAGYAdQBuAGMAdABpAG8AbgBzAC0AbAAxAC0AMQAtADAAAAAAAAAAAAAAAAAA"+
            "ZQB4AHQALQBtAHMALQB3AGkAbgAtAG4AdAB1AHMAZQByAC0AZABpAGEAbABvAGcAYgBvAHgALQBsADEALQAxAC0AMAAAAAAAAAAAAAAAAABlAHgAdAAtAG0AcwAtAHcA"+
            "aQBuAC0AbgB0AHUAcwBlAHIALQB3AGkAbgBkAG8AdwBzAHQAYQB0AGkAbwBuAC0AbAAxAC0AMQAtADAAAAAAAGEAZAB2AGEAcABpADMAMgAAAAAAAAAAAGsAZQByAG4A"+
            "ZQBsADMAMgAAAAAAAAAAAGsAZQByAG4AZQBsAGIAYQBzAGUAAAAAAG4AdABkAGwAbAAAAAAAAAAAAAAAAAAAAGEAcABpAC0AbQBzAC0AdwBpAG4ALQBhAHAAcABtAG8A"+
            "ZABlAGwALQByAHUAbgB0AGkAbQBlAC0AbAAxAC0AMQAtADIAAAAAAHUAcwBlAHIAMwAyAAAAAABhAHAAaQAtAG0AcwAtAAAAZQB4AHQALQBtAHMALQAAABAAAAAAAAAA"+
            "QXJlRmlsZUFwaXNBTlNJAAcAAAAQAAAASW5pdGlhbGl6ZUNyaXRpY2FsU2VjdGlvbkV4AAAAAAADAAAAEAAAAExDTWFwU3RyaW5nRXgAAAADAAAAEAAAAExvY2FsZU5h"+
            "bWVUb0xDSUQAAAAAEwAAAEFwcFBvbGljeUdldFByb2Nlc3NUZXJtaW5hdGlvbk1ldGhvZAAAAAD4igGAAQAAAAiLAYABAAAAGIsBgAEAAAAoiwGAAQAAAGoAYQAtAEoA"+
            "UAAAAAAAAAB6AGgALQBDAE4AAAAAAAAAawBvAC0ASwBSAAAAAAAAAHoAaAAtAFQAVwAAAAAAAAAAAAAAAAAAAACOAYABAAAABI4BgAEAAAAIjgGAAQAAAAyOAYABAAAA"+
            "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"+
            "DQAAABYAAAAPAAAAAgAAABAAAAANAAAAEQAAABIAAAASAAAAAgAAACEAAAANAAAANQAAAAIAAABBAAAADQAAAEMAAAACAAAAUAAAABEAAABSAAAADQAAAFMAAAANAAAA"+
            "VwAAABYAAABZAAAACwAAAGwAAAANAAAAbQAAACAAAABwAAAAHAAAAHIAAAAJAAAAgAAAAAoAAACBAAAACgAAAIIAAAAJAAAAgwAAABYAAACEAAAADQAAAJEAAAApAAAA"+
            "ngAAAA0AAAChAAAAAgAAAKQAAAALAAAApwAAAA0AAAC3AAAAEQAAAM4AAAACAAAA1wAAAAsAAABZBAAAKgAAABgHAAAMAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIAAgACAAIAAgACAAIAAgACAAKAAoACgAKAAoACAAIAAgACAAIAAgACAAIAAgACAA"+
            "IAAgACAAIAAgACAAIAAgAEgAEAAQABAAEAAQABAAEAAQABAAEAAQABAAEAAQABAAhACEAIQAhACEAIQAhACEAIQAhAAQABAAEAAQABAAEAAQAIEAgQCBAIEAgQCBAAEA"+
            "AQABAAEAAQABAAEAAQABAAEAAQABAAEAAQABAAEAAQABAAEAAQAQABAAEAAQABAAEACCAIIAggCCAIIAggACAAIAAgACAAIAAgACAAIAAgACAAIAAgACAAIAAgACAAIA"+
            "AgACAAIAEAAQABAAEAAgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACAgYKDhIWGh4iJiouMjY6P"+
            "kJGSk5SVlpeYmZqbnJ2en6ChoqOkpaanqKmqq6ytrq+wsbKztLW2t7i5uru8vb6/wMHCw8TFxsfIycrLzM3Oz9DR0tPU1dbX2Nna29zd3t/g4eLj5OXm5+jp6uvs7e7v"+
            "8PHy8/T19vf4+fr7/P3+/wABAgMEBQYHCAkKCwwNDg8QERITFBUWFxgZGhscHR4fICEiIyQlJicoKSorLC0uLzAxMjM0NTY3ODk6Ozw9Pj9AYWJjZGVmZ2hpamtsbW5v"+
            "cHFyc3R1dnd4eXpbXF1eX2BhYmNkZWZnaGlqa2xtbm9wcXJzdHV2d3h5ent8fX5/gIGCg4SFhoeIiYqLjI2Oj5CRkpOUlZaXmJmam5ydnp+goaKjpKWmp6ipqqusra6v"+
            "sLGys7S1tre4ubq7vL2+v8DBwsPExcbHyMnKy8zNzs/Q0dLT1NXW19jZ2tvc3d7f4OHi4+Tl5ufo6err7O3u7/Dx8vP09fb3+Pn6+/z9/v+AgYKDhIWGh4iJiouMjY6P"+
            "kJGSk5SVlpeYmZqbnJ2en6ChoqOkpaanqKmqq6ytrq+wsbKztLW2t7i5uru8vb6/wMHCw8TFxsfIycrLzM3Oz9DR0tPU1dbX2Nna29zd3t/g4eLj5OXm5+jp6uvs7e7v"+
            "8PHy8/T19vf4+fr7/P3+/wABAgMEBQYHCAkKCwwNDg8QERITFBUWFxgZGhscHR4fICEiIyQlJicoKSorLC0uLzAxMjM0NTY3ODk6Ozw9Pj9AQUJDREVGR0hJSktMTU5P"+
            "UFFSU1RVVldYWVpbXF1eX2BBQkNERUZHSElKS0xNTk9QUVJTVFVWV1hZWnt8fX5/gIGCg4SFhoeIiYqLjI2Oj5CRkpOUlZaXmJmam5ydnp+goaKjpKWmp6ipqqusra6v"+
            "sLGys7S1tre4ubq7vL2+v8DBwsPExcbHyMnKy8zNzs/Q0dLT1NXW19jZ2tvc3d7f4OHi4+Tl5ufo6err7O3u7/Dx8vP09fb3+Pn6+/z9/v8AACAAIAAgACAAIAAgACAA"+
            "IAAgACgAKAAoACgAKAAgACAAIAAgACAAIAAgACAAIAAgACAAIAAgACAAIAAgACAAIABIABAAEAAQABAAEAAQABAAEAAQABAAEAAQABAAEAAQAIQAhACEAIQAhACEAIQA"+
            "hACEAIQAEAAQABAAEAAQABAAEACBAYEBgQGBAYEBgQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBEAAQABAAEAAQABAAggGCAYIBggGCAYIB"+
            "AgECAQIBAgECAQIBAgECAQIBAgECAQIBAgECAQIBAgECAQIBAgECARAAEAAQABAAIAAgACAAIAAgACAAKAAgACAAIAAgACAAIAAgACAAIAAgACAAIAAgACAAIAAgACAA"+
            "IAAgACAAIAAgACAAIAAgACAACAAQABAAEAAQABAAEAAQABAAEAASARAAEAAwABAAEAAQABAAFAAUABAAEgEQABAAEAAUABIBEAAQABAAEAAQAAEBAQEBAQEBAQEBAQEB"+
            "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEQAAEBAQEBAQEBAQEBAQEBAgECAQIBAgECAQIBAgECAQIBAgECAQIBAgECAQIBAgECAQIBAgECAQIBAgECAQIB"+
            "EAACAQIBAgECAQIBAgECAQIBAQEAAAAAUJsBgAEAAAAQhwGAAQAAAHiJAYABAAAAYQBwAGkALQBtAHMALQB3AGkAbgAtAGMAbwByAGUALQBmAGkAYgBlAHIAcwAtAGwA"+
            "MQAtADEALQAxAAAAAAAAAAAAAAACAAAARmxzQWxsb2MAAAAAAAAAAAAAAAACAAAARmxzRnJlZQAAAAAAAgAAAEZsc0dldFZhbHVlAAAAAAAAAAAAAgAAAEZsc1NldFZh"+
            "bHVlAAAAAAABAAAAAgAAADBIAoABAAAA0EgCgAEAAAABAAAAAAAAAECqAYABAAAAAgAAAAAAAABIqgGAAQAAAAMAAAAAAAAAUKoBgAEAAAAEAAAAAAAAAFiqAYABAAAA"+
            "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"+
            "oCwAgAEAAAAALQCAAQAAAAAuAIABAAAAAAAAAAAAAABwLACAAQAAAIAsAIABAAAAoCwAgAEAAAAwaACAAQAAAFAuAIABAAAAAAAAAAAAAACqqqqqqqqqqqqqqqqqqqqq"+
            "RQBCAFcAZQBiAFYAaQBlAHcAAAAAAAAARQBCAFcAZQBiAFYAaQBlAHcAXAB4ADYANABcAEUAbQBiAGUAZABkAGUAZABCAHIAbwB3AHMAZQByAFcAZQBiAFYAaQBlAHcA"+
            "LgBkAGwAbAAAAHsARgAzADAAMQA3ADIAMgA2AC0ARgBFADIAQQAtADQAMgA5ADUALQA4AEIARABGAC0AMAAwAEMAMwBBADkAQQA3AEUANABDADUAfQAAAHsAMgBDAEQA"+
            "OABBADAAMAA3AC0ARQAxADgAOQAtADQAMAA5AEQALQBBADIAQwA4AC0AOQBBAEYANABFAEYAMwBDADcAMgBBAEEAfQAAAHsAMABEADUAMABCAEYARQBDAC0AQwBEADYA"+
            "QQAtADQARgA5AEEALQA5ADYANABDAC0AQwA3ADQAMQA2AEUAMwBBAEMAQgAxADAAfQAAAHsANgA1AEMAMwA1AEIAMQA0AC0ANgBDADEARAAtADQAMQAyADIALQBBAEMA"+
            "NAA2AC0ANwAxADQAOABDAEMAOQBEADYANAA5ADcAfQAAAHsAQgBFADUAOQBFADgARgBEAC0AMAA4ADkAQQAtADQAMQAxAEIALQBBADMAQgAwAC0AMAA1ADEARAA5AEUA"+
            "NAAxADcAOAAxADgAfQAAAFMAbwBmAHQAdwBhAHIAZQBcAE0AaQBjAHIAbwBzAG8AZgB0AFwARQBkAGcAZQBVAHAAZABhAHQAZQBcAEMAbABpAGUAbgB0AHMAXAB7ADUA"+
            "NgBFAEIAMQA4AEYAOAAtAEIAMAAwADgALQA0AEMAQgBEAC0AQgA2AEQAMgAtADgAQwA5ADcARgBFADcARQA5ADAANgAyAH0AAAAAAAAAAABTAG8AZgB0AHcAYQByAGUA"+
            "XABNAGkAYwByAG8AcwBvAGYAdABcAEUAZABnAGUAVQBwAGQAYQB0AGUAXABDAGwAaQBlAG4AdABTAHQAYQB0AGUAXAAAAAAAYgBlAHQAYQAAAGQAZQB2AAAAYwBhAG4A"+
            "YQByAHkAAABpAG4AdABlAHIAbgBhAGwAAABcAAAAV2ViVmlldzI6IEZhaWxlZCB0byBmaW5kIHRoZSBhcHAgZXhlIHBhdGguCgBXZWJWaWV3MjogRmFpbGVkIHRvIGZp"+
            "bmQgdGhlIFdlYlZpZXcyIGNsaWVudCBkbGwgYXQ6IAAKAEdldEZpbGVWZXJzaW9uSW5mb1NpemVXAEdldEZpbGVWZXJzaW9uSW5mb1cAVmVyUXVlcnlWYWx1ZVcAAFwA"+
            "UwB0AHIAaQBuAGcARgBpAGwAZQBJAG4AZgBvAFwAMAA0ADAAOQAwADQAQgAwAFwAUAByAG8AZAB1AGMAdABWAGUAcgBzAGkAbwBuAAAAAABMOaIO5pbjSo+ahHOr7zcy"+
            "IAAAAFdlYlZpZXcyOiBGYWlsZWQgdG8gZmluZCBhbiBpbnN0YWxsZWQgV2ViVmlldzIgcnVudGltZSBvciBub24tc3RhYmxlIE1pY3Jvc29mdCBFZGdlIGluc3RhbGxh"+
            "dGlvbi4KAACfU43En+McRK5oH2blcL3FV2ViVmlldzI6IHNraXBwZWQgaW5hY2Nlc3NpYmxlIABhAHAAaQAtAG0AcwAtAHcAaQBuAC0AYwBvAHIAZQAtAHYAZQByAHMA"+
            "aQBvAG4ALQBsADEALQAxAC0AMAAuAGQAbABsAAAAdgBlAHIAcwBpAG8AbgAuAGQAbABsAAAATQBpAGMAcgBvAHMAbwBmAHQALgBXAGUAYgBWAGkAZQB3ADIAUgB1AG4A"+
            "dABpAG0AZQAuAFMAdABhAGIAbABlAF8AOAB3AGUAawB5AGIAMwBkADgAYgBiAHcAZQAAAE0AaQBjAHIAbwBzAG8AZgB0AC4AVwBlAGIAVgBpAGUAdwAyAFIAdQBuAHQA"+
            "aQBtAGUALgBCAGUAdABhAF8AOAB3AGUAawB5AGIAMwBkADgAYgBiAHcAZQAAAE0AaQBjAHIAbwBzAG8AZgB0AC4AVwBlAGIAVgBpAGUAdwAyAFIAdQBuAHQAaQBtAGUA"+
            "LgBEAGUAdgBfADgAdwBlAGsAeQBiADMAZAA4AGIAYgB3AGUAAABNAGkAYwByAG8AcwBvAGYAdAAuAFcAZQBiAFYAaQBlAHcAMgBSAHUAbgB0AGkAbQBlAC4AQwBhAG4A"+
            "YQByAHkAXwA4AHcAZQBrAHkAYgAzAGQAOABiAGIAdwBlAAAATQBpAGMAcgBvAHMAbwBmAHQALgBXAGUAYgBWAGkAZQB3ADIAUgB1AG4AdABpAG0AZQAuAEkAbgB0AGUA"+
            "cgBuAGEAbABfADgAdwBlAGsAeQBiADMAZAA4AGIAYgB3AGUAAAAAAGwAbwBjAGEAdABpAG8AbgAAAAAAcAB2AAAAAAAAAAAAVgAAAAAAAABoAgAAAAAAAFdlYlZpZXcy"+
            "OiBza2lwcGVkIGFuIGluY29tcGF0aWJsZSB2ZXJzaW9uIAAALgAAAFRyeUNyZWF0ZVBhY2thZ2VEZXBlbmRlbmN5AABrAGUAcgBuAGUAbABiAGEAcwBlAC4AZABsAGwA"+
            "AABBZGRQYWNrYWdlRGVwZW5kZW5jeQBHZXRDdXJyZW50UGFja2FnZUluZm8AAEEARABWAEEAUABJADMAMgAuAGQAbABsAAAARXZlbnRSZWdpc3RlcgAAAF51bbkZA5JO"+
            "opYjQ29GofxHZXRDdXJyZW50QXBwbGljYXRpb25Vc2VyTW9kZWxJZAAASwBlAHIAbgBlAGwAMwAyAC4AZABsAGwAAABCAHIAbwB3AHMAZQByAEUAeABlAGMAdQB0AGEA"+
            "YgBsAGUARgBvAGwAZABlAHIAAABXAEUAQgBWAEkARQBXADIAXwBCAFIATwBXAFMARQBSAF8ARQBYAEUAQwBVAFQAQQBCAEwARQBfAEYATwBMAEQARQBSAAAAVQBzAGUA"+
            "cgBEAGEAdABhAEYAbwBsAGQAZQByAAAAVwBFAEIAVgBJAEUAVwAyAF8AVQBTAEUAUgBfAEQAQQBUAEEAXwBGAE8ATABEAEUAUgAAAFIAZQBsAGUAYQBzAGUAQwBoAGEA"+
            "bgBuAGUAbABzAAAAVwBFAEIAVgBJAEUAVwAyAF8AUgBFAEwARQBBAFMARQBfAEMASABBAE4ATgBFAEwAUwAAAEMAaABhAG4AbgBlAGwAUwBlAGEAcgBjAGgASwBpAG4A"+
            "ZAAAAFcARQBCAFYASQBFAFcAMgBfAEMASABBAE4ATgBFAEwAXwBTAEUAQQBSAEMASABfAEsASQBOAEQAAABSAGUAbABlAGEAcwBlAEMAaABhAG4AbgBlAGwAUAByAGUA"+
            "ZgBlAHIAZQBuAGMAZQAAAFcARQBCAFYASQBFAFcAMgBfAFIARQBMAEUAQQBTAEUAXwBDAEgAQQBOAE4ARQBMAF8AUABSAEUARgBFAFIARQBOAEMARQAAAHMAaABlAGwA"+
            "bAAzADIALgBkAGwAbAAAAEdldEN1cnJlbnRQcm9jZXNzRXhwbGljaXRBcHBVc2VyTW9kZWxJRABTAG8AZgB0AHcAYQByAGUAXABQAG8AbABpAGMAaQBlAHMAXABNAGkA"+
            "YwByAG8AcwBvAGYAdABcAEUAZABnAGUAXABXAGUAYgBWAGkAZQB3ADIAXAAAAAAAKgAAAFcARQBCAFYASQBFAFcAMgBfAFUAUwBFAF8ARQBEAEcARQBfAFYASQBFAFcA"+
            "AAAxAAAAAAAwMTIzNDU2Nzg5QUJDREVGAENyZWF0ZVdlYlZpZXdFbnZpcm9ubWVudFdpdGhPcHRpb25zSW50ZXJuYWwAAFcAZQBiAFYAaQBlAHcAMgA6ACAAQwBvAHIA"+
            "ZQBXAGUAYgBWAGkAZQB3ADIARQBuAHYAaQByAG8AbgBtAGUAbgB0ACAAZgBhAGkAbABlAGQAIAB3AGgAZQBuACAAdAByAHkAaQBuAGcAIAB0AG8AIABjAGEAbABsACAA"+
            "aQBuAHQAbwAgAEUAbQBiAGUAZABkAGUAZABCAHIAbwB3AHMAZQByAFcAZQBiAFYAaQBlAHcALgBkAGwAbAAuACAAaAByAD0AMAB4AAAACgAAAERsbENhblVubG9hZE5v"+
            "dwBXAGUAYgBWAGkAZQB3ADIAOgAgAEMAbwByAGUAVwBlAGIAVgBpAGUAdwAyAEUAbgB2AGkAcgBvAG4AbQBlAG4AdAAgAGYAYQBpAGwAZQBkACAAdwBoAGUAbgAgAHQA"+
            "cgB5AGkAbgBnACAAdABvACAATABvAGEAZABMAGkAYgByAGEAcgB5ADoAIABoAHIAPQAwAHgAAAAgAHAAYQB0AGgAPQAAAAAAAAAAAAAAAAASWwEADlsBABtbAQAJWwEA"+
            "RFsBADRbAQAXWwEABVsBAGpbAQBXWwEAYFsBAElbAQBAWwEAMFsBABNbAQABWwEAm1wBAJRcAQCNXAEAhlwBAH9cAQB1XAEAa1wBAGFcAQBXXAEAW10BAFRdAQBNXQEA"+
            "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"+
            "eAICAAgAAAAuQ1JUJFhQQQAAAACAAgIAEAAAAC5DUlQkWFBYAAAAAJACAgAIAAAALkNSVCRYUFhBAAAAmAICAAgAAAAuQ1JUJFhQWgAAAACgAgIACAAAAC5DUlQkWFRB"+
            "AAAAAKgCAgAIAAAALkNSVCRYVFoAAAAAbAUCACgAAAAuaWRhdGEkMgAAAACYBQIAsAIAAC5pZGF0YSQ0AAAAAEgIAgCwAgAALmlkYXRhJDUAAAAA+AoCAEwGAAAuaWRh"+
            "dGEkNgAAAABEEQIADQAAAC5pZGF0YSQ3AAAAAFgRAgAIAAAALnJ0YyRJQUEAAAAAYBECAAgAAAAucnRjJElaWgAAAABoEQIACAAAAC5ydGMkVEFBAAAAAHARAgAIAAAA"+
            "LnJ0YyRUWloAAAAAeBECAGASAAAueGRhdGEAAAgkAgAoAQAALnhkYXRhJHgAAAAAAHABAPwIAAAucmRhdGEAAAAwAgD9CQAALmRhdGEkZGF0YQAAmDoCAJ8AAAAuZGF0"+
            "YSRyAEA7AgAgAAAALmRhdGEkcnMAAAAA0DsCAAoSAAAuYnNzAAAAAAAwAgBwAAAALmRhdGEAAAAAUAIA0BQAAC5wZGF0YSRwZGF0YQAAAAAAUAIAGAAAAC5wZGF0YQAA"+
            "AHACAHAQAAAuZ3hmZyR5AACQAgCAAAAALnJldHBsbmUkcmV0cGxuZQAAAAAAoAIAAQAAAC50bHMkdGxzAAAAAASgAgAEAAAALnRscyQAAAAIoAIAAQAAAC50bHMkWlpa"+
            "AAAAAACwAgDYAQAAX1JEQVRBJFJEQVRBAAAAAADAAgBYAAAALnJzcmMkMDEAAAAAYMACACgFAAAucnNyYyQwMgAAAAABAAAAnhAAACAiAAAwJwAAQCcAAJAoAAAAKgAA"+
            "cCwAAIAsAACgLAAAAC0AAAAuAABQLgAAsEIAANBCAAAgRAAA8EUAAIBHAADgVQAAcGUAADBoAAAQaQAAMGkAAGBpAABwaQAAgGkAAJBpAACgaQAAsGkAAPBpAAAAagAA"+
            "QGoAAKBqAADAigAA4IoAAPCKAAAgjQAAgJYAAICbAAAgvwAAIMAAAFDAAADQxAAAIMUAAJDFAACwxQAAwMUAAADGAABwyQAA8MwAADDNAABwzwAAoM8AAMDPAADA5gAA"+
            "4OcAAED0AAAQ/AAA8AABADABAQBgAQEAkAEBABADAQAQBQEA8BIBAAAwAQAwNAEAYDgBABA7AQCQPwEAIEUBAEBFAQAwRgEAUEYBACBKAQBwTAEAkFQBAKBVAQDQVQEA"+
            "YFoBAIBaAQCwWgEAwFoBAHBeAQCAXgEA4FUAgAEAAABgWgGAAQAAAOBVAIABAAAAgFoBgAEAAACAWgGAAQAAAAAAAAAAAAAAgF4BgAEAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAADwEgGAAQAAAMDmAIABAAAAkFQBgAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABD8AIABAAAAIEoBgAEAAADg5wCAAQAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAEAAAAiBAIAYDsCAHA7AgAQAwIAAAAAAAAAAAAAAAAAAQAAAC8EAgBoOwIAuDsCAFgDAgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAHADAgAAAAAAgAMCAAAAAACWAwIAAAAAAKgDAgAAAAAAvgMCAAAAAADMAwIAAAAAANwDAgAAAAAA7AMCAAAAAAAAAAAAAAAAAAAEAgAAAAAA"+
            "EgQCAAAAAAAAAAAAAAAAAAAARXZlbnRSZWdpc3RlcgAAAEV2ZW50U2V0SW5mb3JtYXRpb24AAABFdmVudFVucmVnaXN0ZXIAAABFdmVudFdyaXRlVHJhbnNmZXIAAAAA"+
            "UmVnQ2xvc2VLZXkAAABSZWdHZXRWYWx1ZVcAAAAAUmVnT3BlbktleUV4VwAAAFJlZ1F1ZXJ5VmFsdWVFeFcAAAAAQ29UYXNrTWVtQWxsb2MAAAAAQ29UYXNrTWVtRnJl"+
            "ZQBBRFZBUEkzMi5kbGwAb2xlMzIuZGxsAAAAAAAAAAAAAAAAAGEEAgABAAAABQAAAAUAAAB0BAIAiAQCAJwEAgBXZWJWaWV3MkxvYWRlci5kbGwAkCgAAAAqAAAgIgAA"+
            "MCcAAEAnAACmBAIAvQQCANsEAgAEBQIAMQUCAAAAAQACAAMABABDb21wYXJlQnJvd3NlclZlcnNpb25zAENyZWF0ZUNvcmVXZWJWaWV3MkVudmlyb25tZW50AENyZWF0"+
            "ZUNvcmVXZWJWaWV3MkVudmlyb25tZW50V2l0aE9wdGlvbnMAR2V0QXZhaWxhYmxlQ29yZVdlYlZpZXcyQnJvd3NlclZlcnNpb25TdHJpbmcAR2V0QXZhaWxhYmxlQ29y"+
            "ZVdlYlZpZXcyQnJvd3NlclZlcnNpb25TdHJpbmdXaXRoT3B0aW9ucwAAAACYBQIAAAAAAAAAAABEEQIASAgCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAPgKAgAAAAAA"+
            "EgsCAAAAAAAgCwIAAAAAAC4LAgAAAAAARgsCAAAAAABWCwIAAAAAAG4LAgAAAAAAfAsCAAAAAACICwIAAAAAAJwLAgAAAAAArAsCAAAAAAC4CwIAAAAAAMILAgAAAAAA"+
            "0AsCAAAAAADeCwIAAAAAAPILAgAAAAAADAwCAAAAAAAaDAIAAAAAACQMAgAAAAAAMAwCAAAAAABCDAIAAAAAAFQMAgAAAAAAZgwCAAAAAAB8DAIAAAAAAJAMAgAAAAAA"+
            "pgwCAAAAAAC8DAIAAAAAANYMAgAAAAAA8AwCAAAAAAAGDQIAAAAAABQNAgAAAAAAJA0CAAAAAAA6DQIAAAAAAFANAgAAAAAAZA0CAAAAAABwDQIAAAAAAIINAgAAAAAA"+
            "lA0CAAAAAACmDQIAAAAAALYNAgAAAAAAyA0CAAAAAADYDQIAAAAAAPINAgAAAAAA/g0CAAAAAAAKDgIAAAAAABgOAgAAAAAAJA4CAAAAAABMDgIAAAAAAGIOAgAAAAAA"+
            "eg4CAAAAAACODgIAAAAAAKoOAgAAAAAAvA4CAAAAAADMDgIAAAAAAOQOAgAAAAAA9g4CAAAAAAAIDwIAAAAAABgPAgAAAAAALg8CAAAAAABEDwIAAAAAAFoPAgAAAAAA"+
            "dA8CAAAAAACGDwIAAAAAAKAPAgAAAAAAtA8CAAAAAADODwIAAAAAAOIPAgAAAAAA8A8CAAAAAAAEEAIAAAAAABgQAgAAAAAAKBACAAAAAAA4EAIAAAAAAFYQAgAAAAAA"+
            "chACAAAAAACGEAIAAAAAAJIQAgAAAAAAnBACAAAAAACqEAIAAAAAALgQAgAAAAAA1BACAAAAAADmEAIAAAAAAPYQAgAAAAAAEhECAAAAAAAoEQIAAAAAADgRAgAAAAAA"+
            "AAAAAAAAAAD4CgIAAAAAABILAgAAAAAAIAsCAAAAAAAuCwIAAAAAAEYLAgAAAAAAVgsCAAAAAABuCwIAAAAAAHwLAgAAAAAAiAsCAAAAAACcCwIAAAAAAKwLAgAAAAAA"+
            "uAsCAAAAAADCCwIAAAAAANALAgAAAAAA3gsCAAAAAADyCwIAAAAAAAwMAgAAAAAAGgwCAAAAAAAkDAIAAAAAADAMAgAAAAAAQgwCAAAAAABUDAIAAAAAAGYMAgAAAAAA"+
            "fAwCAAAAAACQDAIAAAAAAKYMAgAAAAAAvAwCAAAAAADWDAIAAAAAAPAMAgAAAAAABg0CAAAAAAAUDQIAAAAAACQNAgAAAAAAOg0CAAAAAABQDQIAAAAAAGQNAgAAAAAA"+
            "cA0CAAAAAACCDQIAAAAAAJQNAgAAAAAApg0CAAAAAAC2DQIAAAAAAMgNAgAAAAAA2A0CAAAAAADyDQIAAAAAAP4NAgAAAAAACg4CAAAAAAAYDgIAAAAAACQOAgAAAAAA"+
            "TA4CAAAAAABiDgIAAAAAAHoOAgAAAAAAjg4CAAAAAACqDgIAAAAAALwOAgAAAAAAzA4CAAAAAADkDgIAAAAAAPYOAgAAAAAACA8CAAAAAAAYDwIAAAAAAC4PAgAAAAAA"+
            "RA8CAAAAAABaDwIAAAAAAHQPAgAAAAAAhg8CAAAAAACgDwIAAAAAALQPAgAAAAAAzg8CAAAAAADiDwIAAAAAAPAPAgAAAAAABBACAAAAAAAYEAIAAAAAACgQAgAAAAAA"+
            "OBACAAAAAABWEAIAAAAAAHIQAgAAAAAAhhACAAAAAACSEAIAAAAAAJwQAgAAAAAAqhACAAAAAAC4EAIAAAAAANQQAgAAAAAA5hACAAAAAAD2EAIAAAAAABIRAgAAAAAA"+
            "KBECAAAAAAA4EQIAAAAAAAAAAAAAAAAAAABBY3F1aXJlU1JXTG9ja0V4Y2x1c2l2ZQCUAENsb3NlSGFuZGxlANoAQ3JlYXRlRmlsZVcAIwFEZWxldGVDcml0aWNhbFNl"+
            "Y3Rpb24ARQFFbmNvZGVQb2ludGVyAEkBRW50ZXJDcml0aWNhbFNlY3Rpb24AAHgBRXhpdFByb2Nlc3MAjwFGaW5kQ2xvc2UAlQFGaW5kRmlyc3RGaWxlRXhXAACmAUZp"+
            "bmROZXh0RmlsZVcAtAFGbHNBbGxvYwAAtQFGbHNGcmVlALYBRmxzR2V0VmFsdWUAtwFGbHNTZXRWYWx1ZQC5AUZsdXNoRmlsZUJ1ZmZlcnMAAMQBRnJlZUVudmlyb25t"+
            "ZW50U3RyaW5nc1cAxQFGcmVlTGlicmFyeQDMAUdldEFDUAAA2wFHZXRDUEluZm8A8AFHZXRDb21tYW5kTGluZUEA8QFHZXRDb21tYW5kTGluZVcAFgJHZXRDb25zb2xl"+
            "TW9kZQAAGgJHZXRDb25zb2xlT3V0cHV0Q1AAADICR2V0Q3VycmVudFByb2Nlc3MAMwJHZXRDdXJyZW50UHJvY2Vzc0lkADcCR2V0Q3VycmVudFRocmVhZElkAABTAkdl"+
            "dEVudmlyb25tZW50U3RyaW5nc1cAAFUCR2V0RW52aXJvbm1lbnRWYXJpYWJsZVcAYQJHZXRGaWxlQXR0cmlidXRlc1cAAGoCR2V0RmlsZVR5cGUAfQJHZXRMYXN0RXJy"+
            "b3IAAJECR2V0TW9kdWxlRmlsZU5hbWVXAACUAkdldE1vZHVsZUhhbmRsZUV4VwAAlQJHZXRNb2R1bGVIYW5kbGVXAAC2AkdldE9FTUNQAADNAkdldFByb2NBZGRyZXNz"+
            "AADUAkdldFByb2Nlc3NIZWFwAADxAkdldFN0YXJ0dXBJbmZvVwDzAkdldFN0ZEhhbmRsZQAA+AJHZXRTdHJpbmdUeXBlVwAABANHZXRTeXN0ZW1JbmZvAAoDR2V0U3lz"+
            "dGVtVGltZUFzRmlsZVRpbWUAbANIZWFwQWxsb2MAcANIZWFwRnJlZQAAcwNIZWFwUmVBbGxvYwB1A0hlYXBTaXplAACGA0luaXRpYWxpemVDcml0aWNhbFNlY3Rpb25B"+
            "bmRTcGluQ291bnQAigNJbml0aWFsaXplU0xpc3RIZWFkAI4DSW50ZXJsb2NrZWRGbHVzaFNMaXN0AKADSXNEZWJ1Z2dlclByZXNlbnQAqANJc1Byb2Nlc3NvckZlYXR1"+
            "cmVQcmVzZW50AK4DSXNWYWxpZENvZGVQYWdlANQDTENNYXBTdHJpbmdXAADgA0xlYXZlQ3JpdGljYWxTZWN0aW9uAADlA0xvYWRMaWJyYXJ5RXhBAADmA0xvYWRMaWJy"+
            "YXJ5RXhXAADnA0xvYWRMaWJyYXJ5VwAAEgRNdWx0aUJ5dGVUb1dpZGVDaGFyADkET3V0cHV0RGVidWdTdHJpbmdBAAA6BE91dHB1dERlYnVnU3RyaW5nVwAAcARRdWVy"+
            "eVBlcmZvcm1hbmNlQ291bnRlcgCHBFJhaXNlRXhjZXB0aW9uAADYBFJlbGVhc2VTUldMb2NrRXhjbHVzaXZlAPUEUnRsQ2FwdHVyZUNvbnRleHQA/QRSdGxMb29rdXBG"+
            "dW5jdGlvbkVudHJ5AAD/BFJ0bFBjVG9GaWxlSGVhZGVyAAMFUnRsVW53aW5kRXgABAVSdGxWaXJ0dWFsVW53aW5kAABVBVNldEZpbGVQb2ludGVyRXgAAGQFU2V0TGFz"+
            "dEVycm9yAAB/BVNldFN0ZEhhbmRsZQAApAVTZXRVbmhhbmRsZWRFeGNlcHRpb25GaWx0ZXIAtgVTbGVlcENvbmRpdGlvblZhcmlhYmxlU1JXAMQFVGVybWluYXRlUHJv"+
            "Y2VzcwAA1gVUbHNBbGxvYwAA1wVUbHNGcmVlANgFVGxzR2V0VmFsdWUA2QVUbHNTZXRWYWx1ZQDmBVVuaGFuZGxlZEV4Y2VwdGlvbkZpbHRlcgAABQZWaXJ0dWFsUHJv"+
            "dGVjdAAABwZWaXJ0dWFsUXVlcnkAABgGV2FrZUFsbENvbmRpdGlvblZhcmlhYmxlAAA3BldpZGVDaGFyVG9NdWx0aUJ5dGUASgZXcml0ZUNvbnNvbGVXAEsGV3JpdGVG"+
            "aWxlAEtFUk5FTDMyLmRsbAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAZBAEABEIAAABkAACIEQIAeJURAgCYEQIAqBECAAQIEAIAAAKgEQIA"+
            "AhGAAGUBABYCCAIAGQoCAAoyBlAAZAAAvBECAGnGEQIAyBECAHACCAAAAAABBgIABjICMAEKBAAKNAYACjIGcAEEAQAEggAAERUIABV0CQAVZAcAFTQGABUyEeCYVgAA"+
            "AgAAAIREAADzRAAAHmUBAAAAAABWRQAAYUUAAB5lAQAAAAAAAQYCAAYyAlARCgQACjQIAApSBnCYVgAABAAAAJtFAAC6RQAANWUBAAAAAACQRQAAzkUAAE5lAQAAAAAA"+
            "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"+
            "AgAAAP////8AAAAAAAAAAP////8AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEAAAAAAAACAgICAgICAgICAgICAgICAgICAgICAgICAgAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAYWJjZGVm"+
            "Z2hpamtsbW5vcHFyc3R1dnd4eXoAAAAAAABBQkNERUZHSElKS0xNTk9QUVJTVFVWV1hZWgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABAQEBAQEBAQEBAQEBAQ"+
            "EBAQEBAQEBAQEBAQAAAAAAAAICAgICAgICAgICAgICAgICAgICAgICAgICAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABhYmNkZWZnaGlqa2xtbm9wcXJzdHV2d3h5egAAAAAA"+
            "AEFCQ0RFRkdISUpLTE1OT1BRUlNUVVZXWFlaAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAECBAgAAAAAAAAAAAAAAACkAwAAYIJ5giEAAAAAAAAA"+
            "pt8AAAAAAAChpQAAAAAAAIGf4PwAAAAAQH6A/AAAAACoAwAAwaPaoyAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIH+AAAAAAAAQP4AAAAAAAC1AwAAwaPaoyAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAIH+AAAAAAAAQf4AAAAAAAC2AwAAz6LkohoA5aLoolsAAAAAAAAAAAAAAAAAAAAAAIH+AAAAAAAAQH6h/gAAAABRBQAAUdpe2iAAX9pq2jIA"+
            "AAAAAAAAAAAAAAAAAAAAAIHT2N7g+QAAMX6B/gAAAAAwlAGAAQAAAAEAAAAAAAAAAQAAAAAAAAAAAAAAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAABoNwKAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAGg3AoABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAaDcCgAEAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAABoNwKAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAGg3AoABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAKA4AoABAAAA"+
            "AAAAAAAAAAAAAAAAAAAAALCWAYABAAAAMJgBgAEAAABAiwGAAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA2AoABAAAA"+
            "wDACgAEAAABDAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAASAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIgAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAACIAAAAgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAwAAAAIAAAA"+
            "MpkBgAEAAAAAAAAAAAAAAHWYAAD+////AAAAAAAAAAA4OQKAAQAAAKBNAoABAAAAoE0CgAEAAACgTQKAAQAAAKBNAoABAAAAoE0CgAEAAACgTQKAAQAAAKBNAoABAAAA"+
            "oE0CgAEAAACgTQKAAQAAAH9/f39/f39/PDkCgAEAAACkTQKAAQAAAKRNAoABAAAApE0CgAEAAACkTQKAAQAAAKRNAoABAAAApE0CgAEAAACkTQKAAQAAAC4AAAAuAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQECAgICAgICAgICAgICAgICAwMDAwMDAwMAAAAAAAAAAP7/////////AAAAAAAAAAABAAAAAAAAAAAAAAAAAAAA"+
            "fPsBgAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQAAAAAAAACYcAGAAQAAAAAAAAAAAAAALj9BVmJhZF9hbGxvY0BzdGRAQAAAAAAA"+
            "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"+
            "IGgAAIASAgAgaAAAMGgAAIASAgAwaAAASmgAAIASAgAwaQAAU2kAAIASAgCAaQAAkGkAAIASAgCwaQAA7WkAAMwRAgAAagAAQGoAAMwRAgBAagAAm2oAAIASAgC4agAA"+
            "7WoAAIASAgDwagAAAGsAAIASAgAAawAAFGsAAIASAgAUawAAJGsAAIASAgAkawAAYmsAANQRAgBsawAAo2sAANwUAgDQawAAP2wAAPwUAgBAbAAAYWwAAIASAgBkbAAA"+
            "lmwAAMwRAgCYbAAAXW0AABgVAgBgbQAAK24AAEAVAgAsbgAAZG4AAGAVAgBkbgAA6m8AAIQVAgDsbwAASXAAAMwRAgBMcAAAEXIAAJgVAgA8cgAAf3IAALQVAgCAcgAA"+
            "oHMAANAVAgCgcwAA23MAAOgVAgDkcwAAJ3QAAAwWAgAodAAAm3QAANQRAgCcdAAAtnQAAIASAgC4dAAA0nQAAIASAgDUdAAAFXUAABwWAgAYdQAAWXUAABwWAgBcdQAA"+
            "a3YAACgWAgBsdgAArXYAABwWAgCwdgAA93YAANQRAgAMdwAAjXgAAEQTAgCQeAAAo3gAAEAWAgCkeAAADXkAAEgWAgAQeQAA9HkAANAVAgD0eQAAOnoAAIASAgA8egAA"+
            "bXsAAFAWAgCwewAAS3wAALgSAgBMfAAA/HwAAGgWAgAAfQAAD30AAHgWAgAPfQAAWH0AAIAWAgBYfQAAZ30AAJQWAgBwfQAA5n0AALgSAgDofQAAgoUAAKQWAgCghQAA"+
            "yoUAAMAWAgAIiQAAuYkAAGgWAgBAigAAjYoAAOAWAgDAigAA24oAANgUAgDgigAA4YoAANgUAgDwigAA8YoAANgUAgAsiwAAgosAAIASAgCEiwAAy4sAAIASAgDMiwAA"+
            "7osAAIASAgDwiwAACYwAAIASAgAMjAAAy4wAALgSAgDMjAAAEY0AAMwRAgAgjQAAP40AAIASAgBIjQAAro0AAMwRAgCwjQAA140AAIASAgDkjQAAH44AANQRAgAgjgAA"+
            "SY4AAMwRAgBUjgAAQY8AALATAgBEjwAAEpAAAAgXAgAUkAAAxJAAACAXAgBEkgAAxpIAAMwRAgBclAAA5pUAADAXAgDolQAAfpYAAEQTAgCAlgAAapgAAHwXAgBsmAAA"+
            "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"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "UmV0cG9saW5lVjEAEAAAABcAAAAFAAAAMwAAABAAAAAZAAAABQAAABcAAAAQAAAAIwAAAAUAAABMAAAAAAAAAFJldHBvbGluZVYxABAAAAADAAAABAAAABAAAABSZXRw"+
            "b2xpbmVWMQAAAAAAAAAAAFJldHBvbGluZVYxABAAAAADAAAACAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAC4wAQAUMQEAaDABAJ8wAQAaMQEA/zABAPAwAQBwMAEA"+
            "DTEBANUwAQDGMAEAUDABAOMwAQCwMAEAiDABADAwAQDWMgEAzzIBAMEyAQCzMgEApTIBAJEyAQB9MgEAaTIBAFUyAQAGNAEA/zMBAPEzAQDjMwEA1TMBAMEzAQCtMwEA"+
            "mTMBAIUzAQAAAAAAAAAAAF40AQBENQEAmDQBAM80AQBKNQEALzUBACA1AQCgNAEAPTUBAAU1AQD2NAEAgDQBABM1AQDgNAEAuDQBAGA0AQAGNwEA/zYBAPE2AQDjNgEA"+
            "1TYBAME2AQCtNgEAmTYBAIU2AQA2OAEALzgBACE4AQATOAEABTgBAPE3AQDdNwEAyTcBALU3AQAAAAAAAAAAAI44AQB0OQEAyDgBAP84AQB6OQEAXzkBAFA5AQDQOAEA"+
            "bTkBADU5AQAmOQEAsDgBAEM5AQAQOQEA6DgBAJA4AQDyOgEA6zoBAN06AQDPOgEAwToBALM6AQClOgEAlzoBAIk6AQAAAAAAAAAAAAAAAAA+OwEAJDwBAHg7AQCvOwEA"+
            "KjwBAA88AQAAPAEAgDsBAB08AQDlOwEA1jsBAGA7AQDzOwEAwDsBAJg7AQBAOwEAoj0BAJs9AQCNPQEAfz0BAHE9AQBjPQEAVT0BAEc9AQA5PQEAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAABABAAAAAYAACAAAAAAAAAAAAAAAAAAAABAAEAAAAwAACAAAAAAAAAAAAAAAAAAAABAAkEAABIAAAAYMACACgFAAAAAAAAAAAAAAAAAAAAAAAA"+
            "KAU0AAAAVgBTAF8AVgBFAFIAUwBJAE8ATgBfAEkATgBGAE8AAAAAAL0E7/4AAAEAAAABACgAVwsAAAEAKABXCz8AAAAAAAAABAAAAAIAAAAAAAAAAAAAAAAAAACIBAAA"+
            "AQBTAHQAcgBpAG4AZwBGAGkAbABlAEkAbgBmAG8AAABkBAAAAQAwADQAMAA5ADAANABiADAAAABMABYAAQBDAG8AbQBwAGEAbgB5AE4AYQBtAGUAAAAAAE0AaQBjAHIA"+
            "bwBzAG8AZgB0ACAAQwBvAHIAcABvAHIAYQB0AGkAbwBuAAAAhgAvAAEARgBpAGwAZQBEAGUAcwBjAHIAaQBwAHQAaQBvAG4AAAAAAE0AaQBjAHIAbwBzAG8AZgB0ACAA"+
            "RQBkAGcAZQAgAEUAbQBiAGUAZABkAGUAZAAgAEIAcgBvAHcAcwBlAHIAIABXAGUAYgBWAGkAZQB3ACAATABvAGEAZABlAHIAAAAAADgADAABAEYAaQBsAGUAVgBlAHIA"+
            "cwBpAG8AbgAAAAAAMQAuADAALgAyADkAMAAzAC4ANAAwAAAARgATAAEASQBuAHQAZQByAG4AYQBsAE4AYQBtAGUAAABXAGUAYgBWAGkAZQB3ADIATABvAGEAZABlAHIA"+
            "LgBkAGwAbAAAAAAAkAA2AAEATABlAGcAYQBsAEMAbwBwAHkAcgBpAGcAaAB0AAAAQwBvAHAAeQByAGkAZwBoAHQAIABNAGkAYwByAG8AcwBvAGYAdAAgAEMAbwByAHAA"+
            "bwByAGEAdABpAG8AbgAuACAAQQBsAGwAIAByAGkAZwBoAHQAcwAgAHIAZQBzAGUAcgB2AGUAZAAuAAAATgATAAEATwByAGkAZwBpAG4AYQBsAEYAaQBsAGUAbgBhAG0A"+
            "ZQAAAFcAZQBiAFYAaQBlAHcAMgBMAG8AYQBkAGUAcgAuAGQAbABsAAAAAAB+AC8AAQBQAHIAbwBkAHUAYwB0AE4AYQBtAGUAAAAAAE0AaQBjAHIAbwBzAG8AZgB0ACAA"+
            "RQBkAGcAZQAgAEUAbQBiAGUAZABkAGUAZAAgAEIAcgBvAHcAcwBlAHIAIABXAGUAYgBWAGkAZQB3ACAATABvAGEAZABlAHIAAAAAADwADAABAFAAcgBvAGQAdQBjAHQA"+
            "VgBlAHIAcwBpAG8AbgAAADEALgAwAC4AMgA5ADAAMwAuADQAMAAAADwACgABAEMAbwBtAHAAYQBuAHkAUwBoAG8AcgB0AE4AYQBtAGUAAABNAGkAYwByAG8AcwBvAGYA"+
            "dAAAAIYALwABAFAAcgBvAGQAdQBjAHQAUwBoAG8AcgB0AE4AYQBtAGUAAABNAGkAYwByAG8AcwBvAGYAdAAgAEUAZABnAGUAIABFAG0AYgBlAGQAZABlAGQAIABCAHIA"+
            "bwB3AHMAZQByACAAVwBlAGIAVgBpAGUAdwAgAEwAbwBhAGQAZQByAAAAAABuACkAAQBMAGEAcwB0AEMAaABhAG4AZwBlAAAAMwBhADIANQBmADkAOABiADEAZQAwADQA"+
            "NABlADQAMgAyAGIAMABmADUANQA2ADkANgA5ADYAOQA5ADUAMgAyADcAYQBhAGUANwA1ADMANgAAAAAAKAACAAEATwBmAGYAaQBjAGkAYQBsACAAQgB1AGkAbABkAAAA"+
            "MQAAAEQAAAABAFYAYQByAEYAaQBsAGUASQBuAGYAbwAAAAAAJAAEAAAAVAByAGEAbgBzAGwAYQB0AGkAbwBuAAAAAAAJBLAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AHABAEwBAAAIoBCgGKA4oECgSKBgoGigcKCQoJigWKFwoXihgKEYoiCiKKIwojiiuKPAo9Cj4KPoo/Cj+KMApAikEKQYpCikMKQ4pECkSKRQpFikYKR4pIikmKSgpKik"+
            "sKS4pGimcKZ4ppCmoKawpsCm0KbgpvCmAKcQpyCnMKdAp1CnYKdwp4CnkKegp7CnwKfQp+Cn8KcAqBCoIKgwqECoUKhgqHCogKiQqKCosKjAqNCo4KjwqACpEKkgqTCp"+
            "QKlQqWCpcKmAqZCpoKmwqcCp0KngqfCpAKoQqiCqMKpAqlCqYKpwqoCqkKqgqrCqwKrQquCq8KoAqxCrIKswq0CrUKtgq3CrgKuQq6CrsKvAq9Cr4KvwqwCsEKwgrDCs"+
            "QKxQrGCscKyArJCsoKywrMCs0KzgrPCsAK0QrSCtMK1ArVCtYK1wrYCtkK0AgAEA6AAAAHCkeKSApIikkKSYpKCkqKSwpLikwKTIpNCk2KTgpOik8KT4pAClCKUQpdiq"+
            "4KroqvCqQKtIq1CrWKtgq2ircKt4q4CriKuQq5iroKuoq7CruKvAq8ir0KvYq+Cr6Kvwq/irAKwIrBCsGKwgrCisMKw4rECsSKxQrFisYKxorHCseKyArIiskKygrKis"+
            "sKy4rMCsyKzQrNis4KzorPCs+KwArQitEK0YrSCtKK0wrTitQK1IrVCtWK1grWitcK14rYCtiK2QrZitoK2orbCtuK3Arcit0K3YreCt6K3wrfitAJABAJQAAAA4q0Cr"+
            "SKvwq/irCKwYrCisOKxIrFisaKx4rIismKyorLisyKzYrOis+KwIrRitKK04rUitWK1orXitiK2YraituK3Irdit6K34rQiuGK4orjiuSK5YrmiueK6IrpiuqK64rsiu"+
            "2K7orviuCK8YryivOK9Ir1ivaK94r4ivmK+or7ivyK/Yr+iv+K8AAACgAQBQAQAACKAYoCigOKBIoFigaKB4oIigmKCooLigyKDYoOig+KAIoRihKKE4oUihWKFooXih"+
            "iKGYoaihuKHIodih6KH4oQiiGKIoojiiSKJYomiieKKIopiiqKK4osii2KLooviiCKMYoyijOKNIo1ijaKN4o4ijmKOoo7ijyKPYo+ij+KMIpBikKKQ4pEikWKRopHik"+
            "iKSYpKikuKTIpNik6KT4pAilGKUopTilSKVYpWileKWIpZilqKW4pcil2KXopfilCKYYpiimOKZIplimaKZ4poimmKaoprimyKbYpuim+KYIpxinKKc4p0inWKdop3in"+
            "iKeYp6inuKfIp9in6Kf4pwioGKgoqDioSKhYqGioeKiIqJioqKi4qMio2KjoqPioCKkYqSipOKlIqVipaKl4qYipmKmoqbipyKnYqeip+KkIqhiqKKo4qgCwAQA8AQAA"+
            "YKZwpoCmkKagprCmwKbQpuCm8KYApxCnIKcwp0CnUKdgp3CngKeQp6CnsKfAp9Cn4KfwpwCoEKggqDCoQKhQqGCocKiAqJCooKiwqMCo0KjgqPCoAKkQqSCpMKlAqVCp"+
            "YKlwqYCpkKmgqbCpwKnQqeCp8KkAqhCqIKowqkCqUKpgqnCqgKqQqqCqsKrAqtCq4KrwqgCrEKsgqzCrQKtQq2CrcKuAq5CroKuwq8Cr0Kvgq/CrAKwQrCCsMKxArFCs"+
            "YKxwrICskKygrLCswKzQrOCs8KwArRCtIK0wrUCtUK1grXCtgK2QraCtsK3ArdCt4K3wrQCuEK4grjCuQK5QrmCucK6ArpCuoK6wrsCu0K7grvCuAK8QryCvMK9Ar1Cv"+
            "YK9wr4CvkK+gr7CvwK/Qr+Cv8K8AwAEAnAAAAACgEKAgoDCgQKBQoGCgcKCAoJCgoKCwoMCg0KDgoPCgAKEQoSChMKFAoVChYKFwoYChkKGgobChwKHQoeCh8KEAohCi"+
            "IKIwokCiUKJgonCigKKQoqCisKLAotCi4KLwogCjEKMgozCjQKNQo2CjcKOAo5CjoKOwo8Cj0KPgo/CjAKQQpCCkMKRApFCkYKRwpICkkKQA4AEAHAAAANCp2Kngqeip"+
            "8KkAqgiqEKoYqiCqAPABABAAAABQqFioYKhoqAAAAgAgAAAA+KEAogiiEKIYoiiiSKJQoliigKKIopCiADACAGgAAAAApkimaKaIpqimyKb4phCnGKcgp1inYKeAqKCo"+
            "qKiwqLiowKjIqNCo2KjgqOio+KgAqQipEKkYqSCpKKkwqWCqmKrAquiqGKtAq3CreKuAq4irkKuYq6CrqKu4q8CrAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA"+
            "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"+
            "MKerjt/sW5+v/N2wZuLBl4F77dbtS+dJKacTKKanfWeA5opieF+yL4TXV5xcv3coKPHtbcMojyyPQDdPweGFRInECUzF1KVDL3SV9274eCBYLBNdYJWaPk8zhNqwiBfe"+
            "nk70lrC8RqBsmNLg1oiMCwIDAQABo4IB7TCCAekwEAYJKwYBBAGCNxUBBAMCAQAwHQYDVR0OBBYEFEhuZOVQBdOCqhc3NyK1bajKdQKVMBkGCSsGAQQBgjcUAgQMHgoA"+
            "UwB1AGIAQwBBMAsGA1UdDwQEAwIBhjAPBgNVHRMBAf8EBTADAQH/MB8GA1UdIwQYMBaAFHItOgIxkEO5FAVO4eqnxzHRI4k0MFoGA1UdHwRTMFEwT6BNoEuGSWh0dHA6"+
            "Ly9jcmwubWljcm9zb2Z0LmNvbS9wa2kvY3JsL3Byb2R1Y3RzL01pY1Jvb0NlckF1dDIwMTFfMjAxMV8wM18yMi5jcmwwXgYIKwYBBQUHAQEEUjBQME4GCCsGAQUFBzAC"+
            "hkJodHRwOi8vd3d3Lm1pY3Jvc29mdC5jb20vcGtpL2NlcnRzL01pY1Jvb0NlckF1dDIwMTFfMjAxMV8wM18yMi5jcnQwgZ8GA1UdIASBlzCBlDCBkQYJKwYBBAGCNy4D"+
            "MIGDMD8GCCsGAQUFBwIBFjNodHRwOi8vd3d3Lm1pY3Jvc29mdC5jb20vcGtpb3BzL2RvY3MvcHJpbWFyeWNwcy5odG0wQAYIKwYBBQUHAgIwNB4yIB0ATABlAGcAYQBs"+
            "AF8AcABvAGwAaQBjAHkAXwBzAHQAYQB0AGUAbQBlAG4AdAAuIB0wDQYJKoZIhvcNAQELBQADggIBAGfyhqWY4FR5Gi7T2HRnIpsLlhHhY5KZQpZ90nkMkMFlXy4sPvjD"+
            "ctFtg/6+P+gKyju/R6mj82nbY78iNaWXXWWEkH2LRlBV2AySfNIaSxzzPEKLUtCw/WvjPgcuKZvmPRul1LUdd5Q54ulkyUQ9eHoj8xN9ppB0g430yyYCRirCihC7pKkF"+
            "DJvtaPpoLpWgKj8qa1hJYx8JaW5amJbkg/TAj/NGK978O9C9Ne9uJa7lryft0N3zDq+ZKJeYTQ49C/IIidYfwzIY4vDFLc5bnrRJOQrGCsLGra7lstnbFYhRRVg4MnEn"+
            "Gn+x9Cf43iw6IGmYslmJaG5vp7d0w0AFBqYBKig+gj8TTWYLwLNN9eGPfxxvFX1Fp3blQCplo8NdUmKGwx1jNpeG39rz+PIWoZon4c2ll9DuXWNB41sHnIc+BncG0Qax"+
            "dR8UvmFhtfDcxhsEvt9Bxw4o7t5lL+yX9qFcltgA1qFGvVnzl6UJS0gQmYAf0AApxbGbpT9Fdx41xtKiop96eiL6SJUfq/tHI4D1nvi/a7dLl+LrdXga7Oo3mXkYS//W"+
            "syNodeav+vyL6wuA6mk7r/ww7QRMjt/fdW1jkT3RnVZOT7+AVyKheBEyIXrvQQqxP/uozKRdwaGIm1dxVk5IRcBCyZt2WwqASGv9eZ/BvW1taslScxMNelDNMYIaMDCC"+
            "GiwCAQEwgZUwfjELMAkGA1UEBhMCVVMxEzARBgNVBAgTCldhc2hpbmd0b24xEDAOBgNVBAcTB1JlZG1vbmQxHjAcBgNVBAoTFU1pY3Jvc29mdCBDb3Jwb3JhdGlvbjEo"+
            "MCYGA1UEAxMfTWljcm9zb2Z0IENvZGUgU2lnbmluZyBQQ0EgMjAxMQITMwAAA/02RDlzDdwCKAAAAAAD/TANBglghkgBZQMEAgEFAKCB1DAZBgkqhkiG9w0BCQMxDAYK"+
            "KwYBBAGCNwIBBDAcBgorBgEEAYI3AgELMQ4wDAYKKwYBBAGCNwIBFTAvBgkqhkiG9w0BCQQxIgQgOrQJLrkNAd3e1TvCDpOpjPAZKO7Wl+Hd85jfMG0AFEUwaAYKKwYB"+
            "BAGCNwIBDDFaMFigOIA2AE0AaQBjAHIAbwBzAG8AZgB0ACAARQBkAGcAZQAgAFcAZQBiAFYAaQBlAHcAMgAgAFMARABLoRyAGmh0dHBzOi8vd3d3Lm1pY3Jvc29mdC5j"+
            "b20gMA0GCSqGSIb3DQEBAQUABIIBADsfguj+zTdj+tp0rDANIQoz65lXH7t/F4uFf0Gb54CvZdH3eoBIbkqTMSLd3rXvEMqLVORy2MqVLOmiviOsVxAl7j4w6TAwr/eQ"+
            "emsRja9lsthmduwZO3H2FI7VOHEumQyIwYVIIh62YdYAyOtN2eYMdEDyU0zaPhPe25FFPX+HKeuhOPLUEvu+fbginZSOSKG1M7BLxVajlmgaVPrbDB/1Szu1MyYGfycz"+
            "xbtdLb2UT/z9OCFXUNC98UIUK3wbWCGKoyQKqQtLCN9zlwNYfW9VauiaWIEYWlamP/fV0QpMDeve7IgdZUHZe0d4rHc0LDOa09Dm8/buyMEtyPMTVcuhgheUMIIXkAYK"+
            "KwYBBAGCNwMDATGCF4Awghd8BgkqhkiG9w0BBwKgghdtMIIXaQIBAzEPMA0GCWCGSAFlAwQCAQUAMIIBUgYLKoZIhvcNAQkQAQSgggFBBIIBPTCCATkCAQEGCisGAQQB"+
            "hFkKAwEwMTANBglghkgBZQMEAgEFAAQgAcXzdanRs4GIRHVw3R2Ku13iz6nsdWiQbLqZcgDdh6YCBmcadpfojRgTMjAyNDExMTAwODU2MjYuMjk3WjAEgAIB9KCB0aSB"+
            "zjCByzELMAkGA1UEBhMCVVMxEzARBgNVBAgTCldhc2hpbmd0b24xEDAOBgNVBAcTB1JlZG1vbmQxHjAcBgNVBAoTFU1pY3Jvc29mdCBDb3Jwb3JhdGlvbjElMCMGA1UE"+
            "CxMcTWljcm9zb2Z0IEFtZXJpY2EgT3BlcmF0aW9uczEnMCUGA1UECxMeblNoaWVsZCBUU1MgRVNOOkE5MzUtMDNFMC1EOTQ3MSUwIwYDVQQDExxNaWNyb3NvZnQgVGlt"+
            "ZS1TdGFtcCBTZXJ2aWNloIIR6jCCByAwggUIoAMCAQICEzMAAAHpD3Ewfl3xEjYAAQAAAekwDQYJKoZIhvcNAQELBQAwfDELMAkGA1UEBhMCVVMxEzARBgNVBAgTCldh"+
            "c2hpbmd0b24xEDAOBgNVBAcTB1JlZG1vbmQxHjAcBgNVBAoTFU1pY3Jvc29mdCBDb3Jwb3JhdGlvbjEmMCQGA1UEAxMdTWljcm9zb2Z0IFRpbWUtU3RhbXAgUENBIDIw"+
            "MTAwHhcNMjMxMjA2MTg0NTI2WhcNMjUwMzA1MTg0NTI2WjCByzELMAkGA1UEBhMCVVMxEzARBgNVBAgTCldhc2hpbmd0b24xEDAOBgNVBAcTB1JlZG1vbmQxHjAcBgNV"+
            "BAoTFU1pY3Jvc29mdCBDb3Jwb3JhdGlvbjElMCMGA1UECxMcTWljcm9zb2Z0IEFtZXJpY2EgT3BlcmF0aW9uczEnMCUGA1UECxMeblNoaWVsZCBUU1MgRVNOOkE5MzUt"+
            "MDNFMC1EOTQ3MSUwIwYDVQQDExxNaWNyb3NvZnQgVGltZS1TdGFtcCBTZXJ2aWNlMIICIjANBgkqhkiG9w0BAQEFAAOCAg8AMIICCgKCAgEArJqMMUEVYKeE0nN502us"+
            "qwDyZ1egO2mWJ08P8sfdLtQ0h/PZ730Dc2/uX5gSvKaR++k5ic4x1HCJnfOOQP6b2WOTvDwgbuxqvseV3uqZULeMcFVFHECE8ZJTmdUZvXyeZ4fIJ8TsWnsxTDONbAyO"+
            "yzKSsCCkDMFw3LWCrwskMupDtrFSwetpBfPdmcHGKYiFcdy09Sz3TLdSHkt+SmOTMcpUXU0uxNSaHJd9DYHAYiX6pzHHtOXhIqSLEzuAyJ//07T9Ucee1V37wjvDUgof"+
            "XcbMr54NJVFWPrq6vxvEERaDpf+6DiNEX/EIPt4cmGsh7CPcLbwxxp099Da+Ncc06cNiOmVmiIT8DLuQ73ZBBs1e72E97W/bU74mN6bLpdU+Q/d/PwHzS6mp1QibT+Ms"+
            "9FSQUhlfoeumXGlCTsaW0iIyJmjixdfDTo5n9Z8A2rbAaLl1lxSuxOUtFS0cqE6gwsRxuJlt5qTUKKTP1NViZ47LFkJbivHm/jAypZPRP4TgWCrNin3kOBxu3TnCvsDD"+
            "mphn8L5CHu3ZMpc5vAXgFEAvC8awEMpIUh8vhWkPdwwJX0GKMGA7cxl6hOsDgE3ihSN9LvWJcQ08wLiwytO93J3TFeKmg93rlwOsVDQqM4O64oYh1GjONwJm/RBrkZdN"+
            "tvsj8HJZspLLJN9GuEad7/UCAwEAAaOCAUkwggFFMB0GA1UdDgQWBBSRfjOJxQh2I7iI9Frr/o3I7QfsTjAfBgNVHSMEGDAWgBSfpxVdAF5iXYP05dJlpxtTNRnpcjBf"+
            "BgNVHR8EWDBWMFSgUqBQhk5odHRwOi8vd3d3Lm1pY3Jvc29mdC5jb20vcGtpb3BzL2NybC9NaWNyb3NvZnQlMjBUaW1lLVN0YW1wJTIwUENBJTIwMjAxMCgxKS5jcmww"+
            "bAYIKwYBBQUHAQEEYDBeMFwGCCsGAQUFBzAChlBodHRwOi8vd3d3Lm1pY3Jvc29mdC5jb20vcGtpb3BzL2NlcnRzL01pY3Jvc29mdCUyMFRpbWUtU3RhbXAlMjBQQ0El"+
            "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"+
            "YgBDAEEwCwYDVR0PBAQDAgGGMA8GA1UdEwEB/wQFMAMBAf8wHwYDVR0jBBgwFoAU1fZWy4/oolxiaNE9lJBb186aGMQwVgYDVR0fBE8wTTBLoEmgR4ZFaHR0cDovL2Ny"+
            "bC5taWNyb3NvZnQuY29tL3BraS9jcmwvcHJvZHVjdHMvTWljUm9vQ2VyQXV0XzIwMTAtMDYtMjMuY3JsMFoGCCsGAQUFBwEBBE4wTDBKBggrBgEFBQcwAoY+aHR0cDov"+
            "L3d3dy5taWNyb3NvZnQuY29tL3BraS9jZXJ0cy9NaWNSb29DZXJBdXRfMjAxMC0wNi0yMy5jcnQwDQYJKoZIhvcNAQELBQADggIBAJ1VffwqreEsH2cBMSRb4Z5yS/yp"+
            "b+pcFLY+TkdkeLEGk5c9MTO1OdfCcTY/2mRsfNB1OW27DzHkwo/7bNGhlBgi7ulmZzpTTd2YurYeeNg2LpypglYAA7AFvonoaeC6Ce5732pvvinLbtg/SHUB2RjebYIM"+
            "9W0jVOR4U3UkV7ndn/OOPcbzaN9l9qRWqveVtihVJ9AkvUCgvxm2EhIRXT0n4ECWOKz3+SmJw7wXsFSFQrP8DJ6LGYnn8AtqgcKBGUIZUnWKNsIdw2FzLixre24/LAl4"+
            "FOmRsqlb30mjdAy87JGA0j3mSj5mO0+7hvoyGtmW9I/2kQH2zsZ0/fZMcm8Qq3UwxTSwethQ/gpY3UA8x1RtnWN0SCyxTkctwRQEcb9k+SS+c23Kjgm9swFXSVRk2XPX"+
            "fx5bRAGOWhmRaw2fpCjcZxkoJLo4S5pu+yFUa2pFEUep8beuyOiJXk+d0tBMdrVXVAmxaQFEfnyhYWxz/gq77EFmPWn9y8FBSX5+k77L+DvktxW/tM4+pTFRhLy/AsGC"+
            "onsXHRWJjXD+57XQKBqJC4822rpM+Zv/Cuk0+CQ1ZyvgDbjmjJnW4SLq8CdCPSWU5nR0W2rRnj7tfqAxM328y+l7vzhwRNGQ8cirOoo6CGJ/2XBjU02N7oJtpQUQwXEG"+
            "ahC0HVUzWLOhcGbyoYIDTTCCAjUCAQEwgfmhgdGkgc4wgcsxCzAJBgNVBAYTAlVTMRMwEQYDVQQIEwpXYXNoaW5ndG9uMRAwDgYDVQQHEwdSZWRtb25kMR4wHAYDVQQK"+
            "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";
    }

    // Public, strongly typed CCWs; every callback catches managed exceptions before returning to the runtime.
    [ComVisible(true), Guid("4e8a3389-c9d8-4bd2-b6b5-124fee6cc14d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IEnvDone { [PreserveSig] int Invoke(int hr,IntPtr value); }
    [ComVisible(true), Guid("6c4819f3-c9b7-4260-8127-c9f5bde7f68c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ICtrlDone { [PreserveSig] int Invoke(int hr,IntPtr value); }
    [ComVisible(true), Guid("9adbe429-f36d-432b-9ddc-f8881fbd76e3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface INav { [PreserveSig] int Invoke(IntPtr sender,IntPtr value); }
    [ComVisible(true), Guid("d4c185fe-c81c-4989-97af-2d3fa7ab5651"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface INewWindow { [PreserveSig] int Invoke(IntPtr sender,IntPtr value); }
    [ComVisible(true), Guid("79e0aea4-990b-42d9-aa1d-0fcc2e5bc7f1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IProcess { [PreserveSig] int Invoke(IntPtr sender,IntPtr value); }
    [ComVisible(true), Guid("57213f19-00e6-49fa-8e07-898ea01ecbd2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMessage { [PreserveSig] int Invoke(IntPtr sender,IntPtr value); }
    [ComVisible(true), Guid("ab00b74c-15f1-4646-80e8-e76341d25d71"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IResource { [PreserveSig] int Invoke(IntPtr sender,IntPtr value); }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class WebCallbacks : IEnvDone,ICtrlDone,INav,INewWindow,IProcess,IMessage,IResource
    {
        readonly Action<int,IntPtr> env;
        readonly Action<int,IntPtr> ctrl;
        readonly Action<IntPtr> nav;
        readonly Action<IntPtr> popup;
        readonly Action<IntPtr> process;
        readonly Action<IntPtr> message;
        readonly Action<IntPtr> resource;
        readonly Action<Exception> fail;
        internal WebCallbacks(Action<int,IntPtr> env,Action<int,IntPtr> ctrl,Action<IntPtr> nav,Action<IntPtr> popup,Action<IntPtr> process,Action<IntPtr> message,Action<IntPtr> resource,Action<Exception> fail){this.env=env;this.ctrl=ctrl;this.nav=nav;this.popup=popup;this.process=process;this.message=message;this.resource=resource;this.fail=fail;}
        int IEnvDone.Invoke(int hr,IntPtr data){try{env(hr,data);}catch(Exception e){fail(e);}return 0;}
        int ICtrlDone.Invoke(int hr,IntPtr data){try{ctrl(hr,data);}catch(Exception e){fail(e);}return 0;}
        int INav.Invoke(IntPtr sender,IntPtr data){try{nav(data);}catch(Exception e){fail(e);}return 0;}
        int INewWindow.Invoke(IntPtr sender,IntPtr data){try{popup(data);}catch(Exception e){fail(e);}return 0;}
        int IProcess.Invoke(IntPtr sender,IntPtr data){try{process(data);}catch(Exception e){fail(e);}return 0;}
        int IMessage.Invoke(IntPtr sender,IntPtr data){try{message(data);}catch(Exception e){fail(e);}return 0;}
        int IResource.Invoke(IntPtr sender,IntPtr data){try{resource(data);}catch(Exception e){fail(e);}return 0;}
    }

    private static string ModeLabel(ExportMode mode)
    {
        if(mode==ExportMode.FaceOuter)return "Внешний контур грани";
        if(mode==ExportMode.FaceAll)return "Все рёбра грани";
        return mode == ExportMode.OuterContour ? "Внешний контур модели"
            : mode == ExportMode.SelectedCurves ? "Только выбранные кривые" : "Все видимые рёбра";
    }

    private static string NormalizeFilename(string input, out string error)
    {
        error = null;
        string name = (input ?? "").Trim();
        if (name.EndsWith(".dxf", StringComparison.OrdinalIgnoreCase))
            name = name.Substring(0, name.Length - 4);

        if (String.IsNullOrWhiteSpace(name) || name == "." || name == "..")
            error = "Введите имя файла.";
        else if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                 || name.IndexOfAny("<>:\"/\\|?*".ToCharArray()) >= 0)
            error = "Введите только имя файла, без пути.\nНедопустимые символы: < > : \" / \\ | ? *";
        else if (name.EndsWith(".", StringComparison.Ordinal) || name.EndsWith(" ", StringComparison.Ordinal))
            error = "Имя файла не должно заканчиваться точкой или пробелом.";
        else
        {
            string stem = name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL"
                || stem == "CONIN$" || stem == "CONOUT$"
                || ((stem.StartsWith("COM", StringComparison.Ordinal)
                     || stem.StartsWith("LPT", StringComparison.Ordinal))
                    && stem.Length == 4 && "123456789¹²³".IndexOf(stem[3]) >= 0))
                error = "Это имя зарезервировано Windows. Введите другое имя.";
        }

        return error == null ? name + ".dxf" : null;
    }

    private static string FindSettingsFile(Session session)
    {
        List<string> roots = new List<string>();
        string[] variables = { "UGII_BASE_DIR", "UGII_DXFDWG_DIR", "DXFDWG_DIR", "UGII_ROOT_DIR" };
        foreach (string variable in variables)
        {
            string value = null;
            try { TraceStep("BEGIN C008 session.GetEnvironmentVariableValue");
                  value = session.GetEnvironmentVariableValue(variable);
                  TraceStep("END C008 session.GetEnvironmentVariableValue"); }
            catch (NXException) { /* Переменная необязательна; проверяем окружение Windows. */ }
            if (String.IsNullOrWhiteSpace(value))
                value = Environment.GetEnvironmentVariable(variable);
            if (!String.IsNullOrWhiteSpace(value))
                roots.Add(value.Trim().Trim('"'));
        }
        // Путь NXOpen.dll также работает при отсутствии переменных в окружении Windows.
        string assemblyDirectory = Path.GetDirectoryName(typeof(Session).Assembly.Location);
        if (!String.IsNullOrEmpty(assemblyDirectory))
            roots.Add(assemblyDirectory);

        foreach (string root in roots)
        {
            string directory = root;
            for (int level = 0; level < 3 && !String.IsNullOrEmpty(directory); level++)
            {
                string candidate = Path.Combine(directory, "DXFDWG", "dxfdwg.def");
                if (File.Exists(candidate))
                    return candidate;
                candidate = Path.Combine(directory, "dxfdwg.def");
                if (File.Exists(candidate))
                    return candidate;
                DirectoryInfo parent = Directory.GetParent(directory);
                directory = parent == null ? null : parent.FullName;
            }
        }
        throw new FileNotFoundException(
            "Не найден штатный файл NX DXFDWG\\dxfdwg.def.\n"
            + "Проверьте установку модуля экспорта AutoCAD DXF/DWG.");
    }

    private static void ExportCurrentView(Session session, Part part, ModelingView currentView,
        string settingsPath, string outputPath, ExportChoices choices, UI ui,
        BackgroundLogCleanup background, NXObject[] selectedCurves)
    {
        ExportMode mode = choices.Mode;
        // Резервные данные существуют только в оперативной памяти.
        FileSnapshot previousOutput = new FileSnapshot(outputPath);
        List<FileSnapshot> translatorLogs = new List<FileSnapshot>();
        translatorLogs.Add(new FileSnapshot(Path.ChangeExtension(outputPath, ".log")));
        translatorLogs.Add(new FileSnapshot(outputPath + ".log"));
        background.SetLogs(translatorLogs.ToArray());

        UFSession uf = UFSession.GetUFSession();
        EnsureUpdateAvailable(session);
        TraceStep("BEGIN C009 session.Parts.Work");
        Part originalWorkPart = session.Parts.Work;
        TraceStep("END C009 session.Parts.Work");
        TraceStep("BEGIN C010 session.ApplicationName");
        string originalApplication = session.ApplicationName;
        TraceStep("END C010 session.ApplicationName");
        TraceStep("BEGIN C011 currentView.Tag");
        Tag originalViewTag = currentView.Tag;
        TraceStep("END C011 currentView.Tag");
        TraceStep("BEGIN C012 currentView.Matrix");
        Matrix3x3 originalMatrix = currentView.Matrix;
        TraceStep("END C012 currentView.Matrix");
        TraceStep("BEGIN C013 currentView.Origin");
        Point3d originalOrigin = currentView.Origin;
        TraceStep("END C013 currentView.Origin");
        TraceStep("BEGIN C014 currentView.Scale");
        double originalScale = currentView.Scale;
        TraceStep("END C014 currentView.Scale");
        // ShadedWithEdges и ShadedWithBodyColorEdges сохраняют включённый Face Edges.
        // Запоминаем состояние до создания служебного вида и работы переводчика.
        View.RenderingStyleType originalRenderingStyle = currentView.RenderingStyle;
        TraceStep("BEGIN C015 currentView.VisualizationVisualPreferences.DisplayAppearance");
        ViewVisualizationVisual.DisplayAppearanceOptions originalAppearance =
            currentView.VisualizationVisualPreferences.DisplayAppearance;
        TraceStep("END C015 currentView.VisualizationVisualPreferences.DisplayAppearance");
        int originalDisplayState;
        Tag originalDrawing = Tag.Null;
        bool originalBorderDisplay = true;
        originalDisplayState = UFConstants.UF_DRAW_MODELING_VIEW;
        if (mode == ExportMode.VisibleEdges)
        {
            TraceStep("BEGIN C016 uf.Draw.AskDisplayState");
            uf.Draw.AskDisplayState(out originalDisplayState);
            TraceStep("END C016 uf.Draw.AskDisplayState");
            TraceStep("BEGIN C017 part.DrawingSheets.CurrentDrawingSheet");
            DrawingSheet activeSheet = part.DrawingSheets.CurrentDrawingSheet;
            TraceStep("END C017 part.DrawingSheets.CurrentDrawingSheet");
            if (activeSheet != null) {
                                         TraceStep("BEGIN C018 activeSheet.Tag");
                                         originalDrawing = activeSheet.Tag;
                                         TraceStep("END C018 activeSheet.Tag");
                                     }
            TraceStep("BEGIN C019 uf.Draw.AskBorderDisplay");
            uf.Draw.AskBorderDisplay(out originalBorderDisplay);
            TraceStep("END C019 uf.Draw.AskBorderDisplay");
        }

        TraceStep("BEGIN VisibleLayers");
        string layerMask = VisibleLayers(part);
        TraceStep("END VisibleLayers");
        View exportView = null;
        DrawingSheet exportSheet = null;
        DxfdwgCreator exporter = null;
        bool outputTouched = false;
        bool complete = false;
        bool draftingTouched = false;
        bool borderChanged = false;
        string stage = "Подготовка вида";
        string failure = null;
        List<string> cleanupErrors = new List<string>();
        List<DisplayableObject> temporarilyBlanked = new List<DisplayableObject>();
        List<Tag> temporaryCurves = new List<Tag>();
        List<Tag> temporaryAuxiliaries = new List<Tag>();
        Dictionary<int, NXOpen.Layer.State> changedLayers =
            new Dictionary<int, NXOpen.Layer.State>();

        try
        {
            if (session.Parts.Work.Tag != part.Tag)
                {
                    TraceStep("BEGIN C020 session.Parts.SetWork");
                    session.Parts.SetWork(part);
                    TraceStep("END C020 session.Parts.SetWork");
                }

            currentView.SetRotationTranslationScale(choices.Orientation, originalOrigin, originalScale);
            if(!IsCurveProjection(mode))currentView.Fit();
            // Reuse the full, fitted visibility snapshot presented in the preview.
            DisplayableObject[] visibleObjects = choices.SceneObjects;
            // Размер листа зависит от габарита модели, а масштаб проекции всегда 1:1.
            TraceStep("BEGIN GetVisibleBodies");
            Body[] visibleBodies = IsCurveProjection(mode)
                ? new Body[0] : GetVisibleBodies(visibleObjects);
            TraceStep("END GetVisibleBodies; bodies=" + visibleBodies.Length.ToString(CultureInfo.InvariantCulture));
            TraceStep("BEGIN GetSheetSize");
            double sheetSize = mode == ExportMode.VisibleEdges
                ? GetSheetSize(uf, part, visibleBodies) : 0.0;
            TraceStep("END GetSheetSize");

            // Снимок фактического ракурса, в том числе после поворота мышью.
            string suffix = Guid.NewGuid().ToString("N").Substring(0, 12).ToUpperInvariant();
            TraceStep("BEGIN C021 part.Views.SaveAsPreservingCase");
            exportView = part.Views.SaveAsPreservingCase(
                currentView, "DXF_VIEW_" + suffix, true, false);
            TraceStep("END C021 part.Views.SaveAsPreservingCase");
            TraceStep("BEGIN C022 exportView.ChangePerspective");
            exportView.ChangePerspective(false);
            TraceStep("END C022 exportView.ChangePerspective");

            NXObject[] outline = null;
            if (mode == ExportMode.VisibleEdges)
            {
                stage = "Подготовка видимых объектов";
                // В DXF нужны рёбра тел: самостоятельные кривые и эскизы исключаем.
                // Исходную видимость каждого такого объекта возвращаем в finally.
                TraceStep("BEGIN blank auxiliary objects from snapshot");
                foreach (DisplayableObject obj in visibleObjects)
                {
                    if ((obj is Curve || obj is Sketch || obj is NXOpen.Point) && !obj.IsBlanked)
                    {
                        temporarilyBlanked.Add(obj);
                        TraceStep("BEGIN C023 obj.Blank");
                        obj.Blank();
                        TraceStep("END C023 obj.Blank");
                    }
                }
                TraceStep("END blank auxiliary objects from snapshot");
                TraceStep("BEGIN C024 part.PartUnits");
                DrawingSheet.Unit units = part.PartUnits == BasePart.Units.Millimeters
                    ? DrawingSheet.Unit.Millimeters : DrawingSheet.Unit.Inches;
                TraceStep("END C024 part.PartUnits");
                // Инициализируем черчение до создания листа. Флаг ставим до перехода.
                stage = "Переход к черчению";
                draftingTouched = true;
                if (session.ApplicationName != "UG_APP_DRAFTING")
                {
                    TraceStep("BEGIN C025 session.ApplicationSwitchImmediate");
                    session.ApplicationSwitchImmediate("UG_APP_DRAFTING");
                    TraceStep("END C025 session.ApplicationSwitchImmediate");
                    if (session.ApplicationName != "UG_APP_DRAFTING")
                        throw new InvalidOperationException("NX не завершил переход в черчение.");
                    TraceStep("BEGIN C026 part.Drafting.EnterDraftingApplication");
                    part.Drafting.EnterDraftingApplication();
                    TraceStep("END C026 part.Drafting.EnterDraftingApplication");
                }
                // Пустой лист, без шаблона, рамки и основной надписи. Файл .prt не создаётся.
                stage = "Создание служебного листа";
                TraceStep("BEGIN C027 part.DrawingSheets.InsertSheet");
                exportSheet = part.DrawingSheets.InsertSheet("DXF_SHEET_" + suffix,
                    units, sheetSize, sheetSize, 1.0, 1.0, DrawingSheet.ProjectionAngleType.FirstAngle);
                TraceStep("END C027 part.DrawingSheets.InsertSheet");
                TraceStep("BEGIN exportSheet.Open");
                exportSheet.Open();
                TraceStep("END exportSheet.Open");
                borderChanged = true;
                TraceStep("BEGIN C028 uf.Draw.SetBorderDisplay");
                uf.Draw.SetBorderDisplay(false);
                TraceStep("END C028 uf.Draw.SetBorderDisplay");

                stage = "Создание проекции видимых рёбер";
                Tag drawingView = CreateVisibleEdgesView(uf, exportSheet, exportView, sheetSize);
                // UpdateOneView вычисляет силуэты и скрытие рёбер поверхностями.
                stage = "Расчёт скрытия рёбер";
                TraceStep("BEGIN C029 uf.Draw.UpdateOneView");
                uf.Draw.UpdateOneView(exportSheet.Tag, drawingView);
                TraceStep("END C029 uf.Draw.UpdateOneView");
            }
            else if (IsCurveProjection(mode))
            {
                stage = IsFaceMode(mode) ? "Проекция рёбер выбранной грани" : "Проекция выбранных кривых";
                outline = CreateSelectedCurvesProjection(uf, part, exportView, selectedCurves,
                    temporaryCurves, temporaryAuxiliaries);
            }
            else
            {
                stage = "Построение внешнего контура";
                outline = CreateOuterContour(uf, part, exportView, visibleBodies,
                    temporaryCurves, temporaryAuxiliaries, changedLayers);
            }

            stage = "Настройка экспорта DXF";
            TraceStep("BEGIN C030 session.DexManager.CreateDxfdwgCreator");
            exporter = session.DexManager.CreateDxfdwgCreator();
            TraceStep("END C030 session.DexManager.CreateDxfdwgCreator");
            TraceStep("BEGIN C031 exporter.SettingsFile");
            exporter.SettingsFile = settingsPath;
            TraceStep("END C031 exporter.SettingsFile");
            TraceStep("BEGIN C032 exporter.ExportDestination");
            exporter.ExportDestination = BaseCreator.ExportDestinationOption.NativeFileSystem;
            TraceStep("END C032 exporter.ExportDestination");
            TraceStep("BEGIN C033 exporter.ExportFrom");
            exporter.ExportFrom = DxfdwgCreator.ExportFromOption.DisplayPart;
            TraceStep("END C033 exporter.ExportFrom");
            TraceStep("BEGIN C034 exporter.InputFile");
            exporter.InputFile = part.FullPath;
            TraceStep("END C034 exporter.InputFile");
            TraceStep("BEGIN C035 exporter.OutputFile");
            exporter.OutputFile = outputPath;
            TraceStep("END C035 exporter.OutputFile");
            TraceStep("BEGIN C036 exporter.OutputFileType");
            exporter.OutputFileType = DxfdwgCreator.OutputFileTypeOption.Dxf;
            TraceStep("END C036 exporter.OutputFileType");
            TraceStep("BEGIN C037 exporter.AutoCADRevision");
            exporter.AutoCADRevision = choices.Format.Revision;
            TraceStep("END C037 exporter.AutoCADRevision");
            // Все видимые рёбра: чертёжный вид. Остальные режимы: заданные кривые.
            TraceStep("BEGIN C038 exporter.ExportData");
            exporter.ExportData = mode == ExportMode.VisibleEdges
                ? DxfdwgCreator.ExportDataOption.Drawing
                : DxfdwgCreator.ExportDataOption.Modeling;
            TraceStep("END C038 exporter.ExportData");
            TraceStep("BEGIN C039 exporter.ExportAs");
            exporter.ExportAs = DxfdwgCreator.ExportAsOption.TwoD;
            TraceStep("END C039 exporter.ExportAs");
            TraceStep("BEGIN C040 exporter.OutputTo");
            exporter.OutputTo = DxfdwgCreator.OutputToOption.Modeling;
            TraceStep("END C040 exporter.OutputTo");
            TraceStep("BEGIN C041 exporter.ExportScaleOption");
            exporter.ExportScaleOption = DxfdwgCreator.ExportScaleOptions.UserSpecified;
            TraceStep("END C041 exporter.ExportScaleOption");
            TraceStep("BEGIN C042 exporter.ExportScaleValue");
            exporter.ExportScaleValue = 1.0;
            TraceStep("END C042 exporter.ExportScaleValue");
            TraceStep("BEGIN C043 exporter.ExportSplinesAs");
            exporter.ExportSplinesAs = choices.Format.Key == "R12" ? DxfdwgCreator.ExportSplinesAsOptions.Polyline2D
                : DxfdwgCreator.ExportSplinesAsOptions.Spline;
            TraceStep("END C043 exporter.ExportSplinesAs");
            TraceStep("BEGIN C044 exporter.DrawingList");
            exporter.DrawingList = exportSheet == null ? "" : exportSheet.Name;
            TraceStep("END C044 exporter.DrawingList");
            TraceStep("BEGIN C045 exporter.ViewList");
            exporter.ViewList = mode != ExportMode.VisibleEdges ? exportView.Name : "";
            TraceStep("END C045 exporter.ViewList");
            TraceStep("BEGIN C046 exporter.ViewEditMode");
            exporter.ViewEditMode = true;
            TraceStep("END C046 exporter.ViewEditMode");
            TraceStep("BEGIN C047 exporter.LayerMask");
            exporter.LayerMask = layerMask;
            TraceStep("END C047 exporter.LayerMask");
            TraceStep("BEGIN C048 exporter.ExportSelectionBlock.SelectionScope");
            exporter.ExportSelectionBlock.SelectionScope = mode == ExportMode.VisibleEdges
                ? ObjectSelector.Scope.EntirePart : ObjectSelector.Scope.SelectedObjects;
            TraceStep("END C048 exporter.ExportSelectionBlock.SelectionScope");
            if (outline != null)
                {
                    TraceStep("BEGIN C049 exporter.ExportSelectionBlock.SelectionComp.SetArray");
                    exporter.ExportSelectionBlock.SelectionComp.SetArray(outline);
                    TraceStep("END C049 exporter.ExportSelectionBlock.SelectionComp.SetArray");
                }
            TraceStep("BEGIN C050 exporter.ObjectTypes.Curves");
            exporter.ObjectTypes.Curves = true;
            TraceStep("END C050 exporter.ObjectTypes.Curves");
            TraceStep("BEGIN C051 exporter.ObjectTypes.Annotations");
            exporter.ObjectTypes.Annotations = false;
            TraceStep("END C051 exporter.ObjectTypes.Annotations");
            TraceStep("BEGIN C052 exporter.ObjectTypes.Structures");
            exporter.ObjectTypes.Structures = true;
            TraceStep("END C052 exporter.ObjectTypes.Structures");
            TraceStep("BEGIN C053 exporter.FlattenAssembly");
            exporter.FlattenAssembly = true;
            TraceStep("END C053 exporter.FlattenAssembly");
            TraceStep("BEGIN C054 exporter.OverlappingEntities");
            exporter.OverlappingEntities = true;
            TraceStep("END C054 exporter.OverlappingEntities");
            TraceStep("BEGIN C055 exporter.FileSaveFlag");
            exporter.FileSaveFlag = false;
            TraceStep("END C055 exporter.FileSaveFlag");
            TraceStep("BEGIN C056 exporter.ProcessHoldFlag");
            // Штатный переводчик NX получает задание; журнал не ждёт завершения файла.
            exporter.ProcessHoldFlag = false;
            TraceStep("END C056 exporter.ProcessHoldFlag");

            if (previousOutput.Existed)
                File.Delete(outputPath);
            outputTouched = true;
            stage = "Запись DXF";
            TraceStep("BEGIN C057 exporter.Commit");
            exporter.Commit();
            // Сразу отмечаем запуск: поздняя ошибка очистки не должна восстанавливать
            // старый DXF поверх файла, который сейчас пишет штатный переводчик.
            complete = true;
            background.TranslationLaunched();
            TraceStep("END C057 exporter.Commit");
        }
        catch (Exception ex)
        {
            TraceStep("MANAGED EXCEPTION " + ex.ToString());
            failure = stage + ": " + ErrorText(ex);
        }
        finally
        {
            bool exporterReleased = exporter == null;
            if (exporter != null)
                {
                    TraceStep("BEGIN C058 exporter.Destroy");
                    Cleanup(delegate
                {
                    exporter.Destroy();
                    exporterReleased = true;
                }, cleanupErrors, "Завершение экспортера");
                    TraceStep("END C058 exporter.Destroy");
                }

            // сначала покидаем служебный чертёж, пока ВСЕ его объекты живы.
            // Не удаляем вид, которым ещё пользуется графическое окно NX.
            bool modelRestored = false;
            TraceStep("BEGIN C059 uf.Obj.AskStatus");
            Cleanup(delegate
            {
                if (draftingTouched)
                {
                    if (originalDrawing != Tag.Null
                        && uf.Obj.AskStatus(originalDrawing) == UFConstants.UF_OBJ_ALIVE)
                    {
                        DrawingSheet sheet = NXOpen.Utilities.NXObjectManager.Get(originalDrawing)
                            as DrawingSheet;
                        if (sheet != null)
                        {
                            TraceStep("BEGIN original DrawingSheet.Open");
                            sheet.Open();
                            TraceStep("END original DrawingSheet.Open");
                        }
                    }
                    TraceStep("BEGIN Drafting.SetDrawingLayout(false)");
                    part.Drafting.SetDrawingLayout(false);
                    TraceStep("END Drafting.SetDrawingLayout(false)");
                    if (session.ApplicationName != "UG_APP_MODELING")
                    {
                        TraceStep("BEGIN ApplicationSwitchImmediate MODELING");
                        session.ApplicationSwitchImmediate("UG_APP_MODELING");
                        TraceStep("END ApplicationSwitchImmediate MODELING");
                    }
                    if (session.ApplicationName != "UG_APP_MODELING")
                        throw new InvalidOperationException("NX не завершил возврат к модели.");
                    TraceStep("BEGIN Drafting.ExitDraftingApplication");
                    part.Drafting.ExitDraftingApplication();
                    TraceStep("END Drafting.ExitDraftingApplication");
                }

                // Получаем объект заново после работы переводчика и смены приложения.
                if (uf.Obj.AskStatus(originalViewTag) != UFConstants.UF_OBJ_ALIVE)
                    throw new InvalidOperationException("Исходный вид модели недоступен.");
                TraceStep("BEGIN NXObjectManager.Get original view");
                ModelingView restoredView = NXOpen.Utilities.NXObjectManager.Get(originalViewTag)
                    as ModelingView;
                TraceStep("END NXObjectManager.Get original view");
                if (restoredView == null)
                    throw new InvalidOperationException("Не удалось восстановить рабочий вид модели.");
                TraceStep("BEGIN restoredView.MakeWork");
                restoredView.MakeWork();
                TraceStep("END restoredView.MakeWork");
                if (!(part.Views.WorkView is ModelingView))
                    throw new InvalidOperationException("В окне NX всё ещё открыт чертёжный вид.");
                modelRestored = true;
            }, cleanupErrors, "Возврат к модели перед очисткой");
            TraceStep("END C059 uf.Obj.AskStatus");

            if (modelRestored && exporterReleased)
                {
                    TraceStep("BEGIN C060 exportView.Tag");
                    Cleanup(delegate
                {
                    // UpdateManager сам согласует удаление листа с его чертёжными видами.
                    // Именованный модельный вид удаляем только после зависимого листа.
                    if (exportSheet != null)
                        DeleteOwnedObjects(session, uf, part,
                            new Tag[] { exportSheet.Tag }, cleanupErrors);

                    List<Tag> geometry = new List<Tag>();
                    geometry.AddRange(temporaryCurves);
                    geometry.AddRange(temporaryAuxiliaries);
                    DeleteOwnedObjects(session, uf, part, geometry.ToArray(), cleanupErrors);
                    if (exportView != null)
                        DeleteOwnedObjects(session, uf, part,
                            new Tag[] { exportView.Tag }, cleanupErrors);
                }, cleanupErrors, "Удаление служебных объектов");
                    TraceStep("END C060 exportView.Tag");
                }
            else if (exportView != null || exportSheet != null || temporaryCurves.Count > 0)
                cleanupErrors.Add("Очистка служебных объектов пропущена: NX не подтвердил "
                    + "завершение экспортера или возврат к модели.");

            foreach (KeyValuePair<int, NXOpen.Layer.State> layer in changedLayers)
                {
                    TraceStep("BEGIN C061 part.Layers.SetState");
                    Cleanup(delegate { part.Layers.SetState(layer.Key, layer.Value, false); },
                    cleanupErrors, "Восстановление состояния слоя");
                    TraceStep("END C061 part.Layers.SetState");
                }
            foreach (DisplayableObject obj in temporarilyBlanked)
                {
                    TraceStep("BEGIN C062 obj.Unblank");
                    Cleanup(delegate { obj.Unblank(); }, cleanupErrors,
                    "Восстановление видимости вспомогательной геометрии");
                    TraceStep("END C062 obj.Unblank");
                }
            if (borderChanged)
                {
                    TraceStep("BEGIN C063 uf.Draw.SetBorderDisplay");
                    Cleanup(delegate { uf.Draw.SetBorderDisplay(originalBorderDisplay); },
                    cleanupErrors, "Восстановление настройки рамок");
                    TraceStep("END C063 uf.Draw.SetBorderDisplay");
                }

            if (session.ApplicationName != originalApplication)
                {
                    TraceStep("BEGIN C064 session.ApplicationSwitchImmediate");
                    Cleanup(delegate
                {
                    session.ApplicationSwitchImmediate(originalApplication);
                    if (session.ApplicationName != originalApplication)
                        throw new InvalidOperationException("NX не завершил смену приложения.");
                    if (originalApplication == "UG_APP_DRAFTING")
                    {
                        part.Drafting.EnterDraftingApplication();
                        part.Drafting.SetDrawingLayout(
                            originalDisplayState != UFConstants.UF_DRAW_MODELING_VIEW);
                    }
                }, cleanupErrors, "Возврат приложения NX");
                    TraceStep("END C064 session.ApplicationSwitchImmediate");
                }
            if (session.Parts.Work == null || session.Parts.Work.Tag != originalWorkPart.Tag)
                {
                    TraceStep("BEGIN C065 session.Parts.SetWork");
                    Cleanup(delegate { session.Parts.SetWork(originalWorkPart); },
                    cleanupErrors, "Возврат рабочей детали");
                    TraceStep("END C065 session.Parts.SetWork");
                }

            TraceStep("BEGIN C066 part.ModelingViews.WorkView");
            Cleanup(delegate
            {
                ModelingView restoredView = part.ModelingViews.WorkView;
                TraceStep("BEGIN restoredView.SetRotationTranslationScale");
                restoredView.SetRotationTranslationScale(originalMatrix, originalOrigin, originalScale);
                TraceStep("END restoredView.SetRotationTranslationScale");
                TraceStep("BEGIN restoredView.DisplayAppearance");
                restoredView.VisualizationVisualPreferences.DisplayAppearance = originalAppearance;
                TraceStep("END restoredView.DisplayAppearance");
            }, cleanupErrors, "Восстановление ракурса модели");
            TraceStep("END C066 part.ModelingViews.WorkView");

            // Отдельный шаг: выполняется даже при ошибке экспорта или другой очистки.
            TraceStep("BEGIN C067 part.ModelingViews.WorkView.RenderingStyle");
            Cleanup(delegate
            {
                TraceStep("BEGIN WorkView.RenderingStyle with original Face Edges");
                part.ModelingViews.WorkView.RenderingStyle =
                    ShadedStyleWithOriginalEdges(originalRenderingStyle);
                TraceStep("END WorkView.RenderingStyle with original Face Edges");
                TraceStep("BEGIN WorkView.Regenerate");
                part.ModelingViews.WorkView.Regenerate();
                TraceStep("END WorkView.Regenerate");
            }, cleanupErrors, "Включение Fully Shaded и восстановление Face Edges");
            TraceStep("END C067 part.ModelingViews.WorkView.RenderingStyle");

            if (outputTouched && !complete)
            {
                Cleanup(delegate { previousOutput.Restore(); },
                    cleanupErrors, "Восстановление прежнего DXF");
                foreach (FileSnapshot log in translatorLogs)
                    Cleanup(delegate { log.Restore(); }, cleanupErrors,
                        "Очистка служебного журнала " + log.Filename);
            }
            // После успешного запуска два штатных журнала обрабатываются позже,
            // когда DXF завершён и файлы больше не заняты переводчиком.
        }

        string message = complete
            ? "Экспорт DXF запущен в фоне:\n" + outputPath + "\n\n"
            + ModeLabel(mode) + (IsCurveProjection(mode) ? " · " + selectedCurves.Length.ToString(CultureInfo.InvariantCulture) + " шт" : "")
                + ". Масштаб 1:1.\n"
                + "Можно продолжать работу в NX. Дождитесь завершения фоновой задачи "
                + "перед открытием DXF."
            : "Не удалось запустить экспорт DXF.\n\n" + failure;
        if (diagnosticWriteFailed)
            cleanupErrors.Add("Часть контрольных точек не удалось записать в системный журнал NX.");
        if (cleanupErrors.Count > 0)
            message += "\n\n" + String.Join("\n", cleanupErrors.ToArray());
        TraceStep("BEGIN C068 ui.NXMessageBox.Show");
        message += "\n\nФормат DXF: " + choices.Format.Label
            + "\nПроекция: " + (choices.PlaneFace == null ? "текущий вид" : "по выбранной грани")
            + "\nРежим: " + ModeLabel(mode) + "\nФайл: " + outputPath;
        ShowReport(ui, !complete ? "Экспорт не запущен" : cleanupErrors.Count != 0 ? "Запущено с предупреждением" : "Передано в фоновый перевод NX", message, !complete);

    }

    private static View.RenderingStyleType ShadedStyleWithOriginalEdges(
        View.RenderingStyleType originalStyle)
    {
        if (originalStyle == View.RenderingStyleType.ShadedWithEdges
            || originalStyle == View.RenderingStyleType.ShadedWithBodyColorEdges)
            return originalStyle;
        return View.RenderingStyleType.Shaded;
    }

    private static NXObject[] CreateSelectedCurvesProjection(UFSession uf, Part part,
        View view, NXObject[] selectedCurves, List<Tag> temporaryCurves,
        List<Tag> temporaryAuxiliaries)
    {
        if (selectedCurves == null || selectedCurves.Length == 0)
            throw new InvalidOperationException("Выберите хотя бы одну кривую или ребро в NX.");

        List<Tag> sourceCurves = new List<Tag>();
        foreach (NXObject obj in selectedCurves)
        {
            if (obj == null || uf.Obj.AskStatus(obj.Tag) != UFConstants.UF_OBJ_ALIVE)
                throw new InvalidOperationException("Один из выбранных объектов больше недоступен.");
            if (obj is Edge)
            {
                // В проекцию передаём независимую кривую, а не тело-владелец ребра.
                // Используем выбранный тег, включая occurrence в сборке: подмена
                // на Prototype потеряла бы положение компонента в текущем виде.
                Tag extracted = Tag.Null;
                try
                {
                    TraceStep("BEGIN uf.Modl.CreateCurveFromEdge");
                    uf.Modl.CreateCurveFromEdge(obj.Tag, out extracted);
                    TraceStep("END uf.Modl.CreateCurveFromEdge");
                }
                finally
                {
                    if (extracted != Tag.Null && !temporaryCurves.Contains(extracted))
                        temporaryCurves.Add(extracted);
                }
                if (extracted == Tag.Null)
                    throw new InvalidOperationException("NX не смог извлечь кривую выбранного ребра.");
                sourceCurves.Add(extracted);
            }
            else if (obj is Curve)
            {
                // Исходная самостоятельная кривая НЕ входит в список удаления.
                // Проектор с copy_flag=1 создаст для экспорта отдельную копию.
                sourceCurves.Add(obj.Tag);
            }
            else
                throw new InvalidOperationException("В выделении допустимы только рёбра и кривые.");
        }

        Matrix3x3 matrix = view.Matrix;
        Tag plane = Tag.Null;
        try
        {
            uf.Modl.CreatePlane(new double[3],
                new double[] { matrix.Zx, matrix.Zy, matrix.Zz }, out plane);
        }
        finally { if (plane != Tag.Null) temporaryAuxiliaries.Add(plane); }

        // Выбранные рёбра могут быть разомкнутыми или не соединяться друг с другом.
        // Проверка замкнутой петли и отсев внутренних контуров здесь не выполняются.
        Tag[] projected = ProjectCurves(uf, sourceCurves.ToArray(), plane,
            temporaryCurves, temporaryAuxiliaries);
        List<NXObject> result = new List<NXObject>();
        foreach (Tag tag in projected)
        {
            Curve curve = NXOpen.Utilities.NXObjectManager.Get(tag) as Curve;
            if (curve == null) continue; // Ребро вдоль направления взгляда может дать точку.
            if (curve.IsOccurrence || curve.OwningPart == null || curve.OwningPart.Tag != part.Tag)
                throw new InvalidOperationException("NX создал проекцию вне текущего проекта.");
            curve.Unblank();
            curve.Layer = part.Layers.WorkLayer;
            curve.LineFont = DisplayableObject.ObjectFont.Solid;
            result.Add(curve);
        }
        if (result.Count == 0)
            throw new InvalidOperationException("Выбранные рёбра не образуют кривых в этой проекции.\n"
                + "Проверьте направление текущего вида.");
        return result.ToArray();
    }

    private static Tag CreateVisibleEdgesView(UFSession uf, DrawingSheet sheet,
        View modelView, double sheetSize)
    {
        TraceStep("ENTER CreateVisibleEdgesView");
        UFDraw.ViewInfo info;
        TraceStep("BEGIN C069 uf.Draw.InitializeViewInfo");
        uf.Draw.InitializeViewInfo(out info);
        TraceStep("END C069 uf.Draw.InitializeViewInfo");
        info.view_scale = 1.0;
        info.use_ref_pt = false;
        info.inherit_boundary = false;
        info.transfer_annotation = false;
        info.inherit_pmi = false;
        Tag drawingView;
        TraceStep("BEGIN C070 uf.Draw.ImportView");
        uf.Draw.ImportView(sheet.Tag, modelView.Tag,
            new double[] { sheetSize / 2.0, sheetSize / 2.0 }, ref info, out drawingView);
        TraceStep("END C070 uf.Draw.ImportView");

        UFDraw.ViewPrfs preferences;
        TraceStep("BEGIN C071 uf.Draw.AskViewDisplay");
        uf.Draw.AskViewDisplay(drawingView, out preferences);
        TraceStep("END C071 uf.Draw.AskViewDisplay");
        preferences.hidden_line = UFDraw.HiddenLine.HiddenLineRemovalOn;
        preferences.hidden_line_font = UFConstants.UF_OBJ_FONT_INVISIBLE;
        preferences.edges_hidden_by_own_solid = true;
        preferences.edge_hiding_edge = UFDraw.EdgeHidingEdge.EdgeHidingEdgeOn;
        preferences.interfering_solids = 1; // Учитывать пересечения тел без добавления линий пересечения.
        preferences.referenced_edges_only = false;
        preferences.silhouettes = UFDraw.Silhouette.SilhouettesOn;
        preferences.smooth = UFDraw.Smooth.SmoothOn;
        preferences.smooth_edge_font = UFConstants.UF_OBJ_FONT_SOLID;
        preferences.smooth_edge_gap_size = 0.0;
        preferences.uvhatch = UFDraw.Uvhatch.UvhatchOff;
        preferences.virtual_intersect = UFDraw.VirtualIntersect.VirtualIntersectOff;
        preferences.simplify_small_features = 0;
        preferences.visible_line_font = UFConstants.UF_OBJ_FONT_SOLID;
        double modelTolerance;
        TraceStep("BEGIN C072 uf.Modl.AskDistanceTolerance");
        uf.Modl.AskDistanceTolerance(out modelTolerance);
        TraceStep("END C072 uf.Modl.AskDistanceTolerance");
        preferences.tolerance = modelTolerance;
        TraceStep("BEGIN C073 uf.Draw.SetViewDisplay");
        uf.Draw.SetViewDisplay(drawingView, ref preferences);
        TraceStep("END C073 uf.Draw.SetViewDisplay");
        return drawingView;
    }

    private static Body[] GetVisibleBodies(DisplayableObject[] visibleObjects)
    {
        TraceStep("ENTER GetVisibleBodies");
        List<Body> bodies = new List<Body>();
        HashSet<Tag> found = new HashSet<Tag>();
        TraceStep("BEGIN body selection from snapshot");
        foreach (DisplayableObject obj in visibleObjects)
        {
            Body body = obj as Body;
            if (body != null && found.Add(body.Tag)) bodies.Add(body);
        }
        TraceStep("END body selection from snapshot");
        if (bodies.Count == 0)
            throw new InvalidOperationException("В текущем виде нет видимых тел для экспорта рёбер.");
        return bodies.ToArray();
    }

    private static double GetSheetSize(UFSession uf, Part part, Body[] bodies)
    {
        TraceStep("ENTER GetSheetSize");
        double[] minimum = { Double.PositiveInfinity, Double.PositiveInfinity, Double.PositiveInfinity };
        double[] maximum = { Double.NegativeInfinity, Double.NegativeInfinity, Double.NegativeInfinity };
        foreach (Body body in bodies)
        {
            double[] box = new double[6];
            TraceStep("BEGIN C074 uf.Modl.AskBoundingBox");
            uf.Modl.AskBoundingBox(body.Tag, box);
            TraceStep("END C074 uf.Modl.AskBoundingBox");
            for (int axis = 0; axis < 3; axis++)
            {
                minimum[axis] = Math.Min(minimum[axis], box[axis]);
                maximum[axis] = Math.Max(maximum[axis], box[axis + 3]);
            }
        }
        double dx = maximum[0] - minimum[0];
        double dy = maximum[1] - minimum[1];
        double dz = maximum[2] - minimum[2];
        double diagonal = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        TraceStep("BEGIN C075 part.PartUnits");
        double margin = part.PartUnits == BasePart.Units.Millimeters ? 20.0 : 20.0 / 25.4;
        TraceStep("END C075 part.PartUnits");
        return diagonal + 2.0 * margin;
    }

    private static NXObject[] CreateOuterContour(UFSession uf, Part part, View view,
        Body[] bodies, List<Tag> temporaryCurves,
        List<Tag> temporaryAuxiliaries, Dictionary<int, NXOpen.Layer.State> changedLayers)
    {
        TraceStep("ENTER CreateOuterContour");
        Tag[] bodyTags = new Tag[bodies.Length];
        for (int i = 0; i < bodies.Length; i++)
        {
            if (!bodies[i].IsSolidBody)
                throw new InvalidOperationException(
                    "Режим внешнего контура требует твёрдотельную модель.\n"
                    + "Для открытых поверхностей используйте «Все видимые рёбра».");
            TraceStep("BEGIN C076 bodies[i].Tag");
            bodyTags[i] = bodies[i].Tag;
            TraceStep("END C076 bodies[i].Tag");
            TraceStep("BEGIN C077 bodies[i].Layer");
            int layer = bodies[i].Layer;
            TraceStep("END C077 bodies[i].Layer");
            TraceStep("BEGIN C078 part.Layers.GetState");
            NXOpen.Layer.State state = part.Layers.GetState(layer);
            TraceStep("END C078 part.Layers.GetState");
            if (state == NXOpen.Layer.State.Visible)
            {
                if (!changedLayers.ContainsKey(layer)) changedLayers.Add(layer, state);
                TraceStep("BEGIN C079 part.Layers.SetState");
                part.Layers.SetState(layer, NXOpen.Layer.State.Selectable, false);
                TraceStep("END C079 part.Layers.SetState");
            }
        }

        double distanceTolerance, angleTolerance;
        TraceStep("BEGIN C080 uf.Modl.AskDistanceTolerance");
        uf.Modl.AskDistanceTolerance(out distanceTolerance);
        TraceStep("END C080 uf.Modl.AskDistanceTolerance");
        TraceStep("BEGIN C081 uf.Modl.AskAngleTolerance");
        uf.Modl.AskAngleTolerance(out angleTolerance);
        TraceStep("END C081 uf.Modl.AskAngleTolerance");
        int loopCount = 0;
        int[] counts = null;
        Tag[][] loops = null;
        try
        {
            // Один вызов для всех тел: NX объединяет перекрывающиеся проекции.
            // Точные кривые NX, а не силуэт по пикселям или сетке треугольников.
            TraceStep("BEGIN C082 uf.Curve.CreatePreciseOutline");
            uf.Curve.CreatePreciseOutline(bodyTags.Length, bodyTags, view.Tag,
                out loopCount, out counts, out loops,
                new double[] { distanceTolerance, angleTolerance });
            TraceStep("END C082 uf.Curve.CreatePreciseOutline");
        }
        finally
        {
            // Запоминаем также частичный результат, если ядро вернуло ошибку.
            if (loops != null)
                foreach (Tag[] loop in loops)
                    if (loop != null)
                        foreach (Tag curve in loop)
                            if (curve != Tag.Null && !temporaryCurves.Contains(curve))
                                temporaryCurves.Add(curve);
        }
        if (loopCount <= 0 || loops == null || loops.Length != loopCount
            || counts == null || counts.Length != loopCount)
            throw new InvalidOperationException("NX не смог построить замкнутый внешний контур этого вида.");

        // Precise Outline может оставлять сегменты на разной глубине модели.
        // Проекция на общую плоскость выполняется ядром NX и сохраняет точные кривые.
        TraceStep("BEGIN C083 view.Matrix");
        Matrix3x3 matrix = view.Matrix;
        TraceStep("END C083 view.Matrix");
        Tag plane = Tag.Null;
        try
        {
            TraceStep("BEGIN C084 uf.Modl.CreatePlane");
            uf.Modl.CreatePlane(new double[3],
                new double[] { matrix.Zx, matrix.Zy, matrix.Zz }, out plane);
            TraceStep("END C084 uf.Modl.CreatePlane");
        }
        finally { if (plane != Tag.Null) temporaryAuxiliaries.Add(plane); }
        if (!(distanceTolerance > 0.0)) throw new InvalidOperationException("NX не вернул допуск расстояния модели.");
        PlanarRing[] rings = new PlanarRing[loopCount];
        for (int i = 0; i < loopCount; i++)
        {
            if (loops[i] == null || loops[i].Length == 0 || loops[i].Length != counts[i])
                throw new InvalidOperationException("NX вернул неполный контур модели.");
            loops[i] = ProjectCurves(uf, loops[i], plane, temporaryCurves, temporaryAuxiliaries);
            rings[i] = SampleRing(uf, loops[i], matrix, distanceTolerance);
        }
        bool[] keep = PlanarRing.Outside(rings, distanceTolerance);
        List<NXObject> outer = new List<NXObject>();
        for (int i = 0; i < loopCount; i++)
        {
            if (!keep[i]) continue;
            foreach (Tag tag in loops[i])
            {
                DisplayableObject curve = NXOpen.Utilities.NXObjectManager.Get(tag) as DisplayableObject;
                if (curve == null)
                    throw new InvalidOperationException("NX создал неподдерживаемый объект контура.");
                // Экспортируем исходную точную проекцию NX, а не точки классификатора.
                TraceStep("BEGIN C089 curve.Unblank");
                curve.Unblank();
                TraceStep("END C089 curve.Unblank");
                TraceStep("BEGIN C090 curve.Layer");
                curve.Layer = part.Layers.WorkLayer;
                TraceStep("END C090 curve.Layer");
                TraceStep("BEGIN C091 curve.LineFont");
                curve.LineFont = DisplayableObject.ObjectFont.Solid;
                TraceStep("END C091 curve.LineFont");
                outer.Add(curve);
            }
        }
        if (outer.Count == 0)
            throw new InvalidOperationException("Не удалось отделить наружный контур от внутренних петель.");
        return outer.ToArray();
    }

    private static Tag[] ProjectCurves(UFSession uf, Tag[] curves, Tag plane,
        List<Tag> temporaryCurves, List<Tag> temporaryAuxiliaries)
    {
        TraceStep("ENTER ProjectCurves");
        UFCurve.Proj projection = new UFCurve.Proj();
        projection.proj_type = 1; // По нормали к плоскости; точная ортогональная проекция.
        projection.proj_vec = new double[3];
        projection.x_vector = new double[3];
        projection.ref_pnt = new double[3];
        Tag group = Tag.Null;
        try
        {
            // copy_flag = 1: новые независимые кривые, исходные кривые не изменяются.
            TraceStep("BEGIN C092 uf.Curve.CreateProjCurves");
            uf.Curve.CreateProjCurves(curves.Length, curves, 1, new Tag[] { plane },
                1, ref projection, out group);
            TraceStep("END C092 uf.Curve.CreateProjCurves");
        }
        finally { if (group != Tag.Null) temporaryAuxiliaries.Add(group); }
        Tag[] projected;
        int count;
        TraceStep("BEGIN C093 uf.Group.AskGroupData");
        uf.Group.AskGroupData(group, out projected, out count);
        TraceStep("END C093 uf.Group.AskGroupData");
        if (projected != null)
            foreach (Tag curve in projected)
                if (curve != Tag.Null && !temporaryCurves.Contains(curve)) temporaryCurves.Add(curve);
        if (count == 0 || projected == null || count != projected.Length)
            throw new InvalidOperationException("NX не смог спроецировать кривые на плоскость вида.");
        return projected;
    }

    // NX returns exact curves; these points are used only for deciding which loops to keep.
    private static PlanarRing SampleRing(UFSession uf, Tag[] segments, Matrix3x3 m, double tolerance)
    {
        List<Vertex2[]> pieces = new List<Vertex2[]>();
        foreach (Tag segment in segments)
        {
            int count; double[] xyz;
            uf.Modl.AskCurvePoints(segment, tolerance * 0.125, 0.0, 0.0, out count, out xyz);
            if (count < 2 || xyz == null || xyz.Length != 3L * count)
                throw new InvalidOperationException("NX не вернул точки кривой внешнего контура.");
            Vertex2[] piece = new Vertex2[count];
            for (int j = 0; j < count; j++)
            {
                double a = xyz[3*j], b = xyz[3*j+1], c = xyz[3*j+2];
                piece[j] = new Vertex2(a*m.Xx + b*m.Xy + c*m.Xz, a*m.Yx + b*m.Yy + c*m.Yz);
            }
            // A closed periodic curve may be sampled without repeating its seam.
            if (segments.Length == 1 && Vertex2.Dist2(piece[0],piece[count-1]) > tolerance*tolerance)
            {
                int periodicity;
                uf.Modl.AskCurvePeriodicity(segment, out periodicity);
                if (periodicity == UFConstants.UF_MODL_CLOSED_PERIODIC_CURVE || periodicity == UFConstants.UF_MODL_CLOSED_NON_PERIODIC_CURVE)
                { Array.Resize(ref piece, count+1); piece[count]=piece[0]; }
            }
            pieces.Add(piece);
        }
        return PlanarRing.Join(pieces, tolerance);
    }

    internal struct Vertex2
    {
        internal readonly double X, Y;
        internal Vertex2(double x, double y)
        {
            if (Double.IsNaN(x) || Double.IsNaN(y) || Double.IsInfinity(x) || Double.IsInfinity(y))
                throw new InvalidOperationException("NX вернул некорректные координаты контура.");
            X=x; Y=y;
        }
        internal static double Dist2(Vertex2 a, Vertex2 b)
        { double x=a.X-b.X, y=a.Y-b.Y; return x*x+y*y; }
        internal static Vertex2 Mid(Vertex2 a, Vertex2 b)
        { return new Vertex2(a.X+(b.X-a.X)*0.5, a.Y+(b.Y-a.Y)*0.5); }
    }

    internal sealed class PlanarRing
    {
        internal readonly Vertex2[] P;
        private readonly double left, right, bottom, top, area;
        private List<int>[] rows;
        private int Row(double y,int n)
        { return (int)Math.Max(0, Math.Min(n-1, Math.Floor((y-bottom)/(top-bottom)*n))); }
        private void Index(double t)
        {
            if (P.Length < 96 || top<=bottom) return;
            int n=Math.Min(128,(int)Math.Sqrt(P.Length));
            var buckets=new List<int>[n]; int entries=0;
            for(int i=0,j=P.Length-1;i<P.Length;j=i++)
            {
                int lo=Row(Math.Min(P[j].Y,P[i].Y)-t,n), hi=Row(Math.Max(P[j].Y,P[i].Y)+t,n);
                entries+=hi-lo+1; if(entries>8L*P.Length) return;
                for(int k=lo;k<=hi;k++) { if(buckets[k]==null)buckets[k]=new List<int>(); buckets[k].Add(i); }
            }
            rows=buckets;
        }
        private PlanarRing(List<Vertex2> points)
        {
            P=points.ToArray();
            if (P.Length < 3) throw new InvalidOperationException("В проекции осталось меньше трёх различных точек.");
            double loX=P[0].X, hiX=loX, loY=P[0].Y, hiY=loY, sum=0;
            for (int i=0, j=P.Length-1; i<P.Length; j=i++)
            {
                Vertex2 a=P[j], b=P[i];
                loX=Math.Min(loX,b.X); hiX=Math.Max(hiX,b.X); loY=Math.Min(loY,b.Y); hiY=Math.Max(hiY,b.Y);
                sum+=(a.X-P[0].X)*(b.Y-P[0].Y)-(a.Y-P[0].Y)*(b.X-P[0].X);
            }
            left=loX; right=hiX; bottom=loY; top=hiY; area=Math.Abs(sum)*0.5;
            if (!(area>0)) throw new InvalidOperationException("Проекция контура имеет нулевую площадь.");
        }

        internal static PlanarRing Join(List<Vertex2[]> pieces, double tol)
        {
            if (pieces.Count==0 || !(tol>0)) throw new InvalidOperationException("Пустой контур или некорректный допуск.");
            bool[] used=new bool[pieces.Count]; List<Vertex2> path=new List<Vertex2>();
            double tol2=tol*tol; int next=0; bool reverse=false;
            for (int step=0; step<pieces.Count; step++)
            {
                if (step!=0)
                {
                    Vertex2 end=path[path.Count-1]; double best=Double.PositiveInfinity; next=-1;
                    for (int i=1; i<pieces.Count; i++) if (!used[i])
                    {
                        Vertex2[] v=pieces[i];
                        double f=Vertex2.Dist2(end,v[0]), r=Vertex2.Dist2(end,v[v.Length-1]);
                        double d=Math.Min(f,r);
                        if (d<best) {best=d; next=i; reverse=r<f;}
                    }
                    if (next<0 || best>tol2) throw new InvalidOperationException("В проекции есть разрыв больше допуска модели.");
                }
                Vertex2[] segment=pieces[next]; used[next]=true;
                for (int j=(step==0 ? 0 : 1); j<segment.Length; j++)
                {
                    Vertex2 v=segment[reverse ? segment.Length-1-j : j];
                    if (path.Count==0 || Vertex2.Dist2(path[path.Count-1],v)>0) path.Add(v);
                }
            }
            if (path.Count<2 || Vertex2.Dist2(path[path.Count-1],path[0])>tol2)
                throw new InvalidOperationException("Проекция внешнего контура не замкнулась в допуске модели.");
            path.RemoveAt(path.Count-1);
            return new PlanarRing(path);
        }

        private bool Fits(PlanarRing b, double t)
        { return left>=b.left-t && right<=b.right+t && bottom>=b.bottom-t && top<=b.top+t; }

        // -1 outside, 0 on boundary (within tolerance), 1 strictly inside.
        private int Locate(Vertex2 p, double t)
        {
            if (p.X<left-t || p.X>right+t || p.Y<bottom-t || p.Y>top+t) return -1;
            List<int> candidates=rows==null?null:rows[Row(p.Y,rows.Length)];
            int count=rows==null?P.Length:candidates==null?0:candidates.Count;
            bool inside=false;
            for (int k=0; k<count; k++)
            {
                int i=rows==null?k:candidates[k], j=i==0?P.Length-1:i-1;
                Vertex2 a=P[j], b=P[i]; double dx=b.X-a.X, dy=b.Y-a.Y;
                if (p.Y>=Math.Min(a.Y,b.Y)-t && p.Y<=Math.Max(a.Y,b.Y)+t &&
                    p.X>=Math.Min(a.X,b.X)-t && p.X<=Math.Max(a.X,b.X)+t)
                {
                    double n=dx*dx+dy*dy;
                    double f=n==0 ? 0 : Math.Max(0,Math.Min(1,((p.X-a.X)*dx+(p.Y-a.Y)*dy)/n));
                    double ex=p.X-a.X-f*dx, ey=p.Y-a.Y-f*dy;
                    if (ex*ex+ey*ey<=t*t) return 0;
                }
                if ((a.Y>p.Y)!=(b.Y>p.Y) && p.X-a.X<(p.Y-a.Y)*dx/dy) inside=!inside;
            }
            return inside ? 1 : -1;
        }

        // For simple silhouette loops from one kernel outline: tangency isn't containment.
        // Inspect vertices AND edge interiors (a square's corners may all touch a circle).
        private int ClassifyAgainst(PlanarRing b,double t)
        {
            bool inside=false;
            for (int i=0,j=P.Length-1; i<P.Length; j=i++)
            {
                int c=b.Locate(P[i],t); if (c<0) return -1; if (c>0) inside=true;
                c=b.Locate(Vertex2.Mid(P[i],P[j]),t); if (c<0) return -1; if (c>0) inside=true;
            }
            return inside ? 1 : 0;
        }

        internal static bool[] Outside(PlanarRing[] rings, double tol)
        {
            // Largest first solely for traversal; keep every disconnected external ring.
            // Two chord samples may differ by up to 2*chord tolerance.
            double t=tol+2*(tol*0.125);
            int[] order=new int[rings.Length];
            for (int i=0;i<order.Length;i++) { order[i]=i; if(order.Length>1)rings[i].Index(t); }
            Array.Sort(order,delegate(int a,int b){int c=rings[b].area.CompareTo(rings[a].area);return c!=0 ? c : a.CompareTo(b);});
            bool[] keep=new bool[rings.Length];
            for (int k=0;k<order.Length;k++)
            {
                int i=order[k]; PlanarRing a=rings[i]; keep[i]=true;
                for (int q=0;q<k && keep[i];q++)
                {
                    int j=order[q]; PlanarRing b=rings[j];
                    if (!keep[j] || !a.Fits(b,t)) continue;
                    int relation=a.ClassifyAgainst(b,t);
                    if (relation>0) keep[i]=false;
                    else if (relation==0)
                    {
                        // Boundary-only in both directions: same silhouette, even if split,
                        // wound backwards or returned on another level of the solid.
                        if (b.Fits(a,t) && b.ClassifyAgainst(a,t)==0) keep[i]=false;
                        // A tangent loop can be narrower than t; without the tolerance band
                        // an inscribed but distinct loop must still be classified as inside.
                        else if (a.ClassifyAgainst(b,0)>=0) keep[i]=false;
                    }
                }
            }
            return keep;
        }
    }

    private static void EnsureUpdateAvailable(Session session)
    {
        TraceStep("ENTER EnsureUpdateAvailable");
        TraceStep("BEGIN UpdateManager.GetUpdateLock");
        if (session.UpdateManager.GetUpdateLock())
            throw new InvalidOperationException("Обновление модели NX заблокировано. "
                + "Завершите текущую команду и повторите экспорт.");
        TraceStep("END UpdateManager.GetUpdateLock");
        TraceStep("BEGIN UpdateManager.GetObjectsOnDeleteList");
        if (session.UpdateManager.GetObjectsOnDeleteList().Length != 0)
            throw new InvalidOperationException("В NX есть незавершённая операция удаления. "
                + "Завершите её перед экспортом.");
        TraceStep("END UpdateManager.GetObjectsOnDeleteList");
    }

    private static void DeleteOwnedObjects(Session session, UFSession uf, Part part,
        Tag[] ownedTags, List<string> cleanupErrors)
    {
        TraceStep("ENTER DeleteOwnedObjects");
        if (ownedTags.Length == 0) return;
        EnsureUpdateAvailable(session);
        List<TaggedObject> objects = new List<TaggedObject>();
        HashSet<Tag> owned = new HashSet<Tag>();
        Queue<Tag> pending = new Queue<Tag>(ownedTags);
        HashSet<Tag> activeViews = new HashSet<Tag>();
        TraceStep("BEGIN part.Views.GetActiveViews");
        foreach (View active in part.Views.GetActiveViews()) activeViews.Add(active.Tag);
        TraceStep("END part.Views.GetActiveViews");

        // Только объекты, созданные этим запуском; не поиск по имени или всему проекту.
        while (pending.Count > 0)
        {
            Tag tag = pending.Dequeue();
            if (tag == Tag.Null || !owned.Add(tag)
                || uf.Obj.AskStatus(tag) != UFConstants.UF_OBJ_ALIVE) continue;
            NXObject obj = NXOpen.Utilities.NXObjectManager.Get(tag) as NXObject;
            if (obj == null || obj.IsOccurrence || obj.OwningPart == null
                || obj.OwningPart.Tag != part.Tag)
                throw new InvalidOperationException("Не подтверждена принадлежность служебного объекта.");
            if (activeViews.Contains(tag))
                throw new InvalidOperationException("Служебный вид ещё используется окном NX.");

            DrawingSheet sheet = obj as DrawingSheet;
            if (sheet != null)
            {
                if (activeViews.Contains(sheet.View.Tag))
                    throw new InvalidOperationException("Служебный лист ещё открыт в окне NX.");
                foreach (DraftingView view in sheet.GetDraftingViews())
                    if (activeViews.Contains(view.Tag))
                        throw new InvalidOperationException("Чертёжный вид ещё открыт в окне NX.");
            }

            int type, subtype;
            TraceStep("BEGIN C103 uf.Obj.AskTypeAndSubtype");
            uf.Obj.AskTypeAndSubtype(tag, out type, out subtype);
            TraceStep("END C103 uf.Obj.AskTypeAndSubtype");
            if (type == UFConstants.UF_group_type)
            {
                // Группы только от CreateProjCurves(copy_flag=1): все их кривые новые.
                // Собираем их и при частичном сбое проекции, но не удаляем рекурсивно.
                Tag[] members;
                int count;
                TraceStep("BEGIN C104 uf.Group.AskGroupData");
                uf.Group.AskGroupData(tag, out members, out count);
                TraceStep("END C104 uf.Group.AskGroupData");
                if (members != null)
                    foreach (Tag member in members) pending.Enqueue(member);
            }
            objects.Add(obj);
        }
        if (objects.Count == 0) return;

        // Экспортер способен очищать прежние метки Undo. Эту создаём ПОСЛЕ него,
        // сразу перед штатным обновлением. Отката всего экспорта здесь нет.
        TraceStep("BEGIN C105 session.UpdateManager");
        NXOpen.Update update = session.UpdateManager;
        TraceStep("END C105 session.UpdateManager");
        TraceStep("BEGIN C106 update.GetDefaultUpdateFailureAction");
        NXOpen.Update.FailureOption previousFailureAction = update.GetDefaultUpdateFailureAction();
        TraceStep("END C106 update.GetDefaultUpdateFailureAction");
        TraceStep("BEGIN C107 session.SetUndoMark");
        Session.UndoMarkId mark = session.SetUndoMark(
            Session.MarkVisibility.Invisible, Title + " — Очистка объектов экспорта");
        TraceStep("END C107 session.SetUndoMark");
        try
        {
            TraceStep("BEGIN C108 update.SetDefaultUpdateFailureAction");
            update.SetDefaultUpdateFailureAction(NXOpen.Update.FailureOption.Undo);
            TraceStep("END C108 update.SetDefaultUpdateFailureAction");
            TraceStep("BEGIN C109 update.AddObjectsToDeleteList");
            int errors = update.AddObjectsToDeleteList(objects.ToArray());
            TraceStep("END C109 update.AddObjectsToDeleteList");
            if (errors != 0)
                throw new InvalidOperationException("NX не принял служебные объекты для удаления: "
                    + errors.ToString(CultureInfo.InvariantCulture));
            TraceStep("BEGIN C110 update.DoUpdate");
            errors = update.DoUpdate(mark);
            TraceStep("END C110 update.DoUpdate");
            if (errors != 0)
                throw new InvalidOperationException("NX сообщил об ошибке обновления при очистке: "
                    + errors.ToString(CultureInfo.InvariantCulture));
            foreach (Tag tag in owned)
                if (tag != Tag.Null && uf.Obj.AskStatus(tag) == UFConstants.UF_OBJ_ALIVE)
                    throw new InvalidOperationException("Не все служебные объекты удалось удалить.");
        }
        finally
        {
            // После ошибки не оставляем отложенное удаление на следующую команду NX.
            // Чужие объекты из очереди не удаляем и очередь целиком не очищаем.
            TraceStep("BEGIN C111 update.GetObjectsOnDeleteList");
            Cleanup(delegate
            {
                List<TaggedObject> leftovers = new List<TaggedObject>();
                foreach (TaggedObject obj in update.GetObjectsOnDeleteList())
                    if (owned.Contains(obj.Tag)) leftovers.Add(obj);
                if (leftovers.Count > 0) update.RemoveObjectsFromDeleteList(leftovers.ToArray());
            }, cleanupErrors, "Завершение очереди очистки");
            TraceStep("END C111 update.GetObjectsOnDeleteList");
            TraceStep("BEGIN C112 update.SetDefaultUpdateFailureAction");
            Cleanup(delegate { update.SetDefaultUpdateFailureAction(previousFailureAction); },
                cleanupErrors, "Восстановление настройки обновления NX");
            TraceStep("END C112 update.SetDefaultUpdateFailureAction");
            TraceStep("BEGIN C113 session.DoesUndoMarkExist");
            Cleanup(delegate
            {
                if (session.DoesUndoMarkExist(mark, null)) session.DeleteUndoMark(mark, null);
            }, cleanupErrors, "Удаление метки очистки");
            TraceStep("END C113 session.DoesUndoMarkExist");
        }
    }

    private static void Cleanup(Action action, List<string> errors, string description)
    {
        TraceStep("CLEANUP BEGIN " + description);
        try { action(); TraceStep("CLEANUP END " + description); }
        catch (Exception ex)
        {
            TraceStep("CLEANUP EXCEPTION " + description + " " + ex.ToString());
            errors.Add(description + ": " + ex.Message);
        }
    }

    private static string VisibleLayers(Part part)
    {
        TraceStep("ENTER VisibleLayers");
        List<string> layers = new List<string>();
        for (int layer = 1; layer <= 256; layer++)
        {
            if (part.Layers.GetState(layer) != NXOpen.Layer.State.Hidden)
                layers.Add(layer.ToString(CultureInfo.InvariantCulture));
        }
        if (layers.Count == 0)
            throw new InvalidOperationException("В текущем проекте нет видимых слоёв.");
        return String.Join(",", layers.ToArray());
    }

    internal static void CheckDxf(string path, string expectedAcad)
    {
        if (!File.Exists(path) || new FileInfo(path).Length == 0)
            throw new IOException("Штатный экспортер NX не создал DXF.");

        // В фоне проверяем только закрытый переводчиком файл.
        using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.None))
        using (StreamReader reader = new StreamReader(stream, Encoding.UTF8, true))
        {
            string first = reader.ReadLine();
            if (first != null && first.StartsWith("AutoCAD Binary DXF", StringComparison.Ordinal))
            {
                stream.Position = 0;
                ReadBinaryDxf(stream, expectedAcad);
                return;
            }

            string codeLine = first;
            string section = "", acad = null;
            bool versionFollows = false;
            bool sectionNameFollows = false;
            bool hasGeometry = false;
            bool hasEnd = false;
            while (codeLine != null)
            {
                string value = reader.ReadLine();
                int code;
                if (value == null || !Int32.TryParse(codeLine.Trim(), out code))
                    throw new IOException("NX создал неполный или некорректный файл DXF.");
                value = value.Trim();
                if (versionFollows && code == 1) acad = value;
                versionFollows = section == "HEADER" && code == 9 && value == "$ACADVER";
                if (sectionNameFollows && code == 2)
                {
                    section = value;
                    sectionNameFollows = false;
                }
                if (code == 0)
                {
                    if (value == "SECTION") sectionNameFollows = true;
                    else if (value == "ENDSEC") section = "";
                    else if (value == "EOF") { hasEnd = true; break; }
                    else if (section == "ENTITIES" && CurveEntity(value))
                        hasGeometry = true;
                }
                codeLine = reader.ReadLine();
            }
            if (!hasEnd || !hasGeometry)
                throw new IOException("NX не вывел контур в DXF. Проверьте видимость геометрии модели.");
            VerifyAcad(acad, expectedAcad);
        }
    }

    private static bool Range(int c,int lo,int hi) { return c>=lo && c<=hi; }
    private static void ReadBinaryDxf(FileStream stream, string requested)
    {
        byte[] signature=Encoding.ASCII.GetBytes("AutoCAD Binary DXF\r\n\u001a\0");
        using(BinaryReader r=new BinaryReader(stream,Encoding.ASCII,true))
        {
            foreach(byte b in signature) if(r.ReadByte()!=b) throw new IOException("Некорректный заголовок бинарного DXF.");
            if(r.ReadByte()!=0)throw new IOException("Нет начала секции бинарного DXF.");
            bool wide=r.ReadByte()==0; // (0, "SECTION"): 1-byte codes in R12, 2 in R13+
            stream.Position=signature.Length;
            string section="", actual=null; bool sectionNext=false,versionNext=false,geometry=false,end=false;
            while(stream.Position<stream.Length)
            {
                int c=BinCode(r,wide); string value=null;
                if(c==0 || (c==2 && sectionNext) || (c==9 && section=="HEADER") || (c==1 && versionNext)) value=BinString(r);
                else SkipBinaryValue(r,c);
                if(versionNext && c==1) actual=value;
                versionNext=c==9 && section=="HEADER" && value=="$ACADVER";
                if(sectionNext && c==2)section=value;
                sectionNext=c==0 && value=="SECTION";
                if(c==0)
                {
                    if(value=="ENDSEC")section="";
                    else if(value=="EOF"){end=true;break;}
                    else if(section=="ENTITIES" && CurveEntity(value))geometry=true;
                }
            }
            if(!end || !geometry)throw new IOException("Бинарный DXF не завершён или не содержит кривых.");
            VerifyAcad(actual,requested);
        }
    }

    private static bool CurveEntity(string s)
    { return s=="LINE"||s=="ARC"||s=="CIRCLE"||s=="ELLIPSE"||s=="SPLINE"||s=="LWPOLYLINE"||s=="POLYLINE"||s=="INSERT"; }

    private static void SkipBinaryValue(BinaryReader r,int c)
    {
        int n;
        if(Range(c,310,319)||c==1004)n=r.ReadByte();
        else if(Range(c,290,299))n=1;
        else if(Range(c,60,79)||Range(c,170,179)||Range(c,270,289)||Range(c,370,389)||Range(c,400,409)||Range(c,1060,1070))n=2;
        else if(Range(c,90,99)||Range(c,420,429)||Range(c,440,459)||c==1071)n=4;
        else if(Range(c,10,59)||Range(c,110,149)||Range(c,160,169)||Range(c,210,239)||Range(c,460,469)||Range(c,1010,1059))n=8;
        else {while(r.ReadByte()!=0){} return;} // text / symbol / handle; no decoding needed
        if(r.BaseStream.Position>r.BaseStream.Length-n)throw new EndOfStreamException("Обрезанная группа бинарного DXF.");
        // BinaryReader uses the FileStream buffer; avoid a file seek for small scalar tags.
        for(int i=0;i<n;i++)r.ReadByte();
    }

    private static int BinCode(BinaryReader r, bool wide)
    { if (wide) return r.ReadUInt16(); int c=r.ReadByte(); return c==255 ? r.ReadUInt16() : c; }
    private static string BinString(BinaryReader r)
    {
        var s=new StringBuilder(); int v;
        while ((v=r.ReadByte())!=0) { if(s.Length>255)throw new IOException("Некорректное поле заголовка DXF."); s.Append((char)v); }
        return s.ToString();
    }
    private sealed class DxfRevisionError : IOException
    { internal DxfRevisionError(string message) : base(message) { } }
    private static void VerifyAcad(string actual,string expected)
    {
        if (!String.Equals(actual,expected,StringComparison.Ordinal))
            throw new DxfRevisionError("Запрошенная редакция DXF: "+expected+"; в файле: "+(actual??"не определена")+".");
    }

    // Этот помощник не хранит объекты NX и не вызывает NXOpen/UF, даже для сообщений.
    // Геометрия и интерфейс обслуживаются только основным потоком в ExportCurrentView.
    private sealed class BackgroundLogCleanup
    {
        private const string RegistryKey = "NX.CurrentViewDxf.BackgroundFiles.v1";
        private const string WarningsKey = RegistryKey + ".Warnings";
        private readonly string outputPath, expectedAcad;
        private readonly string jobId = Guid.NewGuid().ToString("N");
        private readonly string[] reservedPaths;
        private FileSnapshot[] logs = new FileSnapshot[0];
        private volatile bool scriptReturned;
        private volatile bool translationLaunched;

        // Общие BCL-объекты позволяют согласовать повторные запуски журнала,
        // даже если NX загружает каждый запуск в новую сборку .NET.
        private static object RegistryLock { get { return String.Intern(RegistryKey); } }

        private static Dictionary<string, string> Jobs()
        {
            Dictionary<string, string> jobs = AppDomain.CurrentDomain.GetData(RegistryKey)
                as Dictionary<string, string>;
            if (jobs == null)
            {
                jobs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                AppDomain.CurrentDomain.SetData(RegistryKey, jobs);
            }
            return jobs; // Вызывается только под RegistryLock.
        }

        public static string[] TakeWarnings()
        {
            lock (RegistryLock)
            {
                List<string> warnings = AppDomain.CurrentDomain.GetData(WarningsKey)
                    as List<string>;
                if (warnings == null) return new string[0];
                string[] result = warnings.ToArray();
                warnings.Clear();
                return result;
            }
        }

        private static void RememberWarning(string message)
        {
            lock (RegistryLock)
            {
                List<string> warnings = AppDomain.CurrentDomain.GetData(WarningsKey)
                    as List<string>;
                if (warnings == null)
                {
                    warnings = new List<string>();
                    AppDomain.CurrentDomain.SetData(WarningsKey, warnings);
                }
                warnings.Add(message);
            }
        }

        public BackgroundLogCleanup(string filename, string requestedAcad)
        {
            expectedAcad = requestedAcad;
            outputPath = Path.GetFullPath(filename);
            reservedPaths = new string[] { outputPath,
                Path.ChangeExtension(outputPath, ".log"), outputPath + ".log" };
            lock (RegistryLock)
            {
                Dictionary<string, string> jobs = Jobs();
                foreach (string path in reservedPaths)
                    if (jobs.ContainsKey(path))
                        throw new InvalidOperationException(
                            "Предыдущий фоновый экспорт с этим именем ещё не завершён.\n"
                            + "Дождитесь его завершения или введите другое имя файла.");
                foreach (string path in reservedPaths) jobs.Add(path, jobId);
            }
            try
            {
                // Запускаем файловый помощник ДО передачи задания переводчику.
                // Если поток создать нельзя, никаких изменений модели ещё нет.
                System.Threading.Thread worker = new System.Threading.Thread(Run);
                worker.IsBackground = true;
                worker.Name = "NX DXF file cleanup";
                worker.Start();
            }
            catch
            {
                ReleasePaths();
                throw;
            }
        }

        public void SetLogs(FileSnapshot[] snapshots) { logs = snapshots; }
        public void TranslationLaunched() { translationLaunched = true; }
        public void ScriptReturned() { scriptReturned = true; }

        private void ReleasePaths()
        {
            lock (RegistryLock)
            {
                Dictionary<string, string> jobs = Jobs();
                foreach (string path in reservedPaths)
                {
                    string owner;
                    if (jobs.TryGetValue(path, out owner) && owner == jobId)
                        jobs.Remove(path);
                }
            }
        }

        private static string FileStamp(string filename)
        {
            FileInfo info = new FileInfo(filename);
            if (!info.Exists) return "missing";
            return info.Length.ToString(CultureInfo.InvariantCulture) + ":"
                + info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        }

        private void Run()
        {
            // Ни одно исключение файлового помощника не должно выйти в процесс NX.
            try
            {
                while (!scriptReturned) System.Threading.Thread.Sleep(100);
                if (!translationLaunched) return;

                System.Diagnostics.Stopwatch elapsed = System.Diagnostics.Stopwatch.StartNew();
                string previousStamp = null;
                string verifiedOutputStamp = null;
                int quietPolls = 0;
                bool[] restored = new bool[logs.Length];
                string lastProblem = "Файл DXF пока не завершён.";
                while (elapsed.Elapsed < TimeSpan.FromMinutes(30))
                {
                    System.Threading.Thread.Sleep(500);
                    try
                    {
                        string outputStamp = FileStamp(outputPath);
                        string stamp = outputStamp;
                        for (int i = 0; i < logs.Length; i++)
                            if (!restored[i]) stamp += "|" + FileStamp(logs[i].Filename);
                        quietPolls = stamp == previousStamp ? quietPolls + 1 : 0;
                        previousStamp = stamp;
                        // Не трогаем файлы во время записи. После двух секунд покоя
                        // проверяем DXF до EOF, открывая его с исключительным доступом.
                        if (quietPolls < 4) continue;
                        if (verifiedOutputStamp != outputStamp)
                        {
                            CheckDxf(outputPath, expectedAcad);
                            verifiedOutputStamp = outputStamp;
                        }
                        for (int i = 0; i < logs.Length; i++)
                        {
                            if (restored[i]) continue;
                            if (File.Exists(logs[i].Filename))
                                using (FileStream probe = new FileStream(logs[i].Filename,
                                    FileMode.Open, FileAccess.Read, FileShare.None)) { }
                            logs[i].Restore();
                            restored[i] = true;
                        }
                        return;
                    }
                    catch (DxfRevisionError ex) { RememberWarning(outputPath + "\n" + ex.Message); return; }
                    catch (IOException ex) { lastProblem = ex.Message; }
                    catch (UnauthorizedAccessException ex) { lastProblem = ex.Message; }
                }
                RememberWarning("Не удалось подтвердить завершение фонового экспорта "
                    + "или убрать его служебный журнал:\n" + outputPath + "\n" + lastProblem
                    + "\nПроверьте состояние штатной задачи NX. Файл DXF не изменялся помощником.");
            }
            catch (Exception ex)
            {
                try { RememberWarning("Ошибка файловой очистки после фонового экспорта:\n"
                    + outputPath + "\n" + ex.Message); }
                catch (Exception) { }
            }
            finally
            {
                try { ReleasePaths(); }
                catch (Exception) { }
            }
        }
    }

    private sealed class FileSnapshot
    {
        public readonly string Filename;
        public readonly bool Existed;
        private readonly byte[] bytes;
        private readonly DateTime writeTime;
        private readonly DateTime creationTime;
        private readonly FileAttributes attributes;

        public FileSnapshot(string filename)
        {
            Filename = filename;
            Existed = File.Exists(filename);
            if (!Existed) return;
            attributes = File.GetAttributes(filename);
            if ((attributes & FileAttributes.ReadOnly) != 0)
                throw new IOException("Файл доступен только для чтения:\n" + filename);
            writeTime = File.GetLastWriteTimeUtc(filename);
            creationTime = File.GetCreationTimeUtc(filename);
            bytes = File.ReadAllBytes(filename);
        }

        public void Restore()
        {
            if (!Existed)
            {
                if (File.Exists(Filename)) File.Delete(Filename);
                return;
            }
            // Не переписываем старые журналы, если переводчик их не изменял.
            if (File.Exists(Filename)
                && File.GetLastWriteTimeUtc(Filename) == writeTime
                && new FileInfo(Filename).Length == bytes.LongLength)
            {
                byte[] current = File.ReadAllBytes(Filename);
                bool equal = current.Length == bytes.Length;
                for (int i = 0; equal && i < current.Length; i++)
                    equal = current[i] == bytes[i];
                if (equal) return;
            }
            File.WriteAllBytes(Filename, bytes);
            File.SetCreationTimeUtc(Filename, creationTime);
            File.SetLastWriteTimeUtc(Filename, writeTime);
            File.SetAttributes(Filename, attributes);
        }
    }

    public static int GetUnloadOption(string dummy)
    {
        // Файловая очистка может завершиться после возврата Main.
        return (int)Session.LibraryUnloadOption.AtTermination;
    }
}
