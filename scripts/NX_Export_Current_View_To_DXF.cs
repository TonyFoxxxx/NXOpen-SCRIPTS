// Экспорт DXF
// SCRIPT_VERSION: V1.12
// Рабочий файл: NX_Export_Current_View_To_DXF.cs
// Siemens NX / Designcenter • Windows • Alt+F8
// Ортогональная проекция по плоской грани или текущему виду; масштаб 1:1.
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
    private const string SCRIPT_VERSION = "V1.12";
    private static readonly string Title = "Экспорт DXF — " + SCRIPT_VERSION + " — "
        + Encoding.UTF8.GetString(Convert.FromBase64String("YnkgQFRvbnlfRm94eHggKFRHKQ=="));
    private enum ExportMode { Cancel, VisibleEdges, OuterContour, SelectedCurves }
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

            ExportChoices choices = AskChoices(ui, projectDirectory,
                Path.GetFileNameWithoutExtension(projectPath), selectedCurves.Length);
            if (choices == null) return;
            string outputPath = choices.Path;
            TraceStep("BEGIN FindSettingsFile");
            string settingsPath = FindSettingsFile(session);
            TraceStep("END FindSettingsFile");
            TraceStep("BEGIN ExportCurrentView");
            BackgroundLogCleanup background = new BackgroundLogCleanup(outputPath, choices.Format.Acad);
            try
            {
                ExportCurrentView(session, part, currentView, settingsPath, outputPath, choices, ui,
                    background, selectedCurves);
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
        internal DxfFormat Format;
        internal string Path;
    }

    private static ExportChoices AskChoices(UI ui, string directory, string projectName, int selectedCount)
    {
        var choices = new ExportChoices();
        var formats = DxfFormat.Available();
        int formatIndex = formats.FindIndex(delegate(DxfFormat f) { return f.Key == "R2007"; });
        if (formatIndex < 0) formatIndex = 0;
        string name = projectName, hint = "";
        bool onSurfacePage = true;
        IntPtr owner = UFSession.GetUFSession().Ui.GetDefaultParent();
        while (true)
        {
            if (onSurfacePage)
            {
                int action = Neo.Surface(owner, hint);
                if (action == 2) return null;
                if (action == 1)
                {
                    var masks = new Selection.MaskTriple[] { new Selection.MaskTriple(
                        UFConstants.UF_solid_type, 0, UFConstants.UF_UI_SEL_FEATURE_PLANAR_FACE) };
                    TaggedObject picked;
                    Point3d cursor;
                    Selection.Response pick = ui.SelectionManager.SelectTaggedObject(
                        "Щёлкните плоскую поверхность детали с нужной стороны. DXF будет построен при взгляде прямо на неё.",
                        Title + " — Щёлкните плоскую грань детали", Selection.SelectionScope.AnyInAssembly,
                        Selection.SelectionAction.ClearAndEnableSpecific, false, false, masks, out picked, out cursor);
                    if (pick != Selection.Response.ObjectSelected && pick != Selection.Response.ObjectSelectedByName)
                    { hint = "Грань не выбрана. Повторите выбор или используйте текущий вид."; continue; }
                    Face face = picked as Face;
                    if (face == null || face.SolidFaceType != Face.FaceType.Planar)
                    { hint = "Нужна плоская грань. Выберите плоскость, а не скругление."; continue; }
                    choices.PlaneFace = face; // Keep occurrence tag; do not substitute the prototype.
                }
                else choices.PlaneFace = null;
                onSurfacePage = false;
                hint = "";
            }
            string source = choices.PlaneFace == null ? "Текущий вид NX" : "По нормали к выбранной плоской грани";
            int next = Neo.Settings(owner, source, selectedCount, formats, ref formatIndex, ref choices.Mode, ref name, hint);
            if (next == 2) return null;
            if (next == 3) { onSurfacePage = true; hint = ""; continue; }
            string error;
            string file = NormalizeFilename(name, out error);
            if (file == null) { hint = error; continue; }
            string target = Path.Combine(directory, file);
            if (Directory.Exists(target)) { hint = "Папка с таким именем уже существует. Измените имя."; continue; }
            if (File.Exists(target) && !Neo.Confirm(owner, target)) { hint = ""; continue; }
            choices.Path = target; choices.Format = formats[formatIndex];
            return choices;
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
        double[] uv = new double[4], p = new double[3], normal = new double[3];
        uf.Modl.AskFaceUvMinmax(face.Tag, uv);
        uf.Modl.AskFaceProps(face.Tag, new double[] { 0.5*(uv[0]+uv[1]), 0.5*(uv[2]+uv[3]) },
            p, new double[3], new double[3], new double[3], new double[3], normal, new double[2]);
        return Frame(previous, normal);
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

    // SmartBook Neo: each dialog is an NX-owned HWND with a real, windowed WebView2 controller.
    private sealed class Neo
    {
        internal static string Unavailable;
        private string page,caption,badge,heading,sub,hint,body,footer,reportText,name,html;
        private readonly string key=Guid.NewGuid().ToString("N");
        private int year,selected,logicalHeight,answer=2;
        private ExportMode mode;private List<DxfFormat> formats;
        private IntPtr window,container,environment,controller,web;private const string LocalPage="https://dxf.nx.invalid/panel";private string stage="создание окна";private bool closing,ready,leaving;private Exception problem;
        private readonly List<Hook> hooks=new List<Hook>();private WebCallbacks callbacks;
        private const uint Finish=0x8000+123,Drag=Finish+1,Fail=Finish+2,Resize=Finish+3,FocusWeb=Finish+4;
        private Neo(string id,string suffix,string section,string title,string description,int height)
        {page=id;caption=Title+" — "+suffix;badge=section;heading=title;sub=description;logicalHeight=height;}
        private static string E(string s){return (s??"").Replace("&","&amp;").Replace("<","&lt;").Replace(">","&gt;").Replace("\"","&quot;").Replace("'","&#39;");}
        private static string Button(string command,string label,string cls,bool initial)
        {return "<button type='button' data-act='"+command+"' class='"+cls+"'"+(initial?" data-initial":"")+">"+E(label)+"</button>";}
        internal static Neo SurfacePage(string note)
        {
            var d=new Neo("surface","Поверхность","ПРОЕКЦИЯ   /   01 ИЗ 02","С какой стороны вывести деталь?",
                "Плоская грань задаёт направление взгляда на всю деталь.",348);
            d.hint=note;d.body="<section class='card'><ol class='steps'><li>Нажмите «Выбрать грань в NX».</li><li>В окне NX щёлкните плоскую поверхность детали с нужной стороны.</li></ol><div class='pair'>"
                +Button("face","Выбрать грань в NX","primary",true)+Button("view","Текущий вид","",false)+"</div><p class='hint'>DXF будет построен при взгляде прямо на выбранную грань. «Текущий вид» сохраняет ракурс с экрана.</p></section>";
            d.footer=Button("cancel","Отмена","",false);return d;
        }
        internal static int Surface(IntPtr owner,string note){return SurfacePage(note).Show(owner);}
        private static string Hint(ExportMode v)
        {return v==ExportMode.OuterContour?"Наружные границы видимых тел, без отверстий и внутренних линий.":v==ExportMode.SelectedCurves?
            "Только рёбра и кривые, выделенные перед запуском.":"Видимые отверстия, уступы и карманы остаются. Скрытые рёбра исключены.";}
        private static string Choice(ExportMode m,string id,int n)
        {return "<button type='button' class='choice' data-mode-id='"+id+"' data-hint='"+E(Hint(m))+"'><span class='tick' aria-hidden='true'>✓</span>"+E(ModeLabel(m))+(n>0?" ("+n+")":"")+"</button>";}
        private static string ModeKey(ExportMode m){return m==ExportMode.OuterContour?"outer":m==ExportMode.SelectedCurves?"selection":"visible";}
        internal static Neo SettingsPage(string source,int count,List<DxfFormat> fs,int idx,ExportMode chosen,string file,string note)
        {
            var d=new Neo("settings","Параметры","ПАРАМЕТРЫ   /   02 ИЗ 02","Что вывести в DXF?",source+"  ·  Ортогональная проекция 1:1",count>0?507:469);
            d.year=idx;d.formats=fs;d.mode=chosen;d.name=file;d.selected=count;d.hint=note;
            var b=new StringBuilder("<section class='card'><div class='modes'>");
            b.Append(Choice(ExportMode.VisibleEdges,"visible",0)).Append(Choice(ExportMode.OuterContour,"outer",0));
            if(count>0)b.Append(Choice(ExportMode.SelectedCurves,"selection",count));
            b.Append("</div><p id='modehint' class='hint'></p><div class='fields'><label>Введите имя файла<input id='name' maxlength='255' autocomplete='off' spellcheck='false' value='")
                .Append(E(file)).Append("'></label><div><span id='yearlabel'>Редакция DXF</span><button id='year' type='button' data-act='year' aria-label='Редакция DXF' aria-haspopup='listbox' aria-controls='pop' aria-expanded='false'><span id='current'></span><svg class='chev' viewBox='0 0 16 16' fill='none' stroke='currentColor' stroke-width='1.5' aria-hidden='true'><path d='m4 6 4 4 4-4'/></svg></button></div></div><select id='years' hidden aria-hidden='true'>");
            foreach(DxfFormat f in fs)b.Append("<option>").Append(E(f.Label)).Append("</option>");
            d.body=b.Append("</select><p class='hint'>Для старой стойки попробуйте R12. Расширение .dxf добавится автоматически.</p></section>").ToString();
            d.footer=Button("back","Сменить вид","left",false)+Button("cancel","Отмена","",false)+Button("go","Вывести DXF","primary",false);return d;
        }
        internal static int Settings(IntPtr owner,string source,int count,List<DxfFormat> fs,ref int idx,ref ExportMode chosen,ref string file,string note)
        {Neo d=SettingsPage(source,count,fs,idx,chosen,file,note);int result=d.Show(owner);if(result!=2){idx=d.year;chosen=d.mode;file=d.name;}return result;}
        internal static bool Confirm(IntPtr owner,string path)
        {
            var d=new Neo("confirm","Замена файла","ФАЙЛ   /   ПОДТВЕРЖДЕНИЕ","Заменить существующий DXF?","Файл с таким именем уже есть. Чтобы изменить имя, нажмите «Назад».",314);
            d.body="<section class='card'><label for='text'>Файл</label><textarea readonly id='text' style='height:68px;min-height:56px'>"+E(path)+"</textarea></section>";
            d.footer=Button("cancel","Назад","",true)+Button("replace","Заменить","primary",false);return d.Show(owner)==1;
        }
        internal static void Report(IntPtr owner,string title,string message,bool error)
        {
            var d=new Neo("report",error?"Ошибка":"Результат",error?"ЭКСПОРТ   /   ДИАГНОСТИКА":"ЭКСПОРТ   /   РЕЗУЛЬТАТ",title,
                error?"Подробности ниже можно выделить и скопировать.":"Сведения о задании и состоянии NX.",410);
            d.reportText=Title+"\r\n"+title+"\r\n\r\n"+message;
            d.body="<label for='text' class='eyebrow'>СВЕДЕНИЯ</label><textarea readonly id='text'>"+E(d.reportText)+"</textarea>";
            d.footer=Button("copyreport","Копировать всё","left",false)+Button("done","Закрыть","primary",true);d.Show(owner);
        }
        internal string Render()
        {
            var fields=new Dictionary<string,string>{{"TITLE",E(caption)},{"BADGE",E(badge)},{"HEAD",E(heading)},{"SUB",E(sub)},
                {"NOTE",String.IsNullOrEmpty(hint)?"":"<p class='note' role='status'>"+E(hint)+"</p>"},{"BODY",body},{"FOOT",footer},
                {"PAGE",page},{"YEAR",year.ToString(CultureInfo.InvariantCulture)},{"MODE",ModeKey(mode)},{"NONCE",key}};
            // One pass: input containing a marker is never interpreted as another substitution.
            return System.Text.RegularExpressions.Regex.Replace(Document,"@([A-Z]+)@",delegate(System.Text.RegularExpressions.Match m){return fields[m.Groups[1].Value];});
        }
        private void Message(IntPtr args)
        {
            if(closing||leaving||ReadString(args,3)!=LocalPage)return;
            string t=ReadString(args,5);if(t==null||t.Length>1800000)return;
            string[] a=t.Split('|');if(a.Length<2||a[0]!=key)return;string cmd=a[1];
            if(a.Length==2&&cmd=="ready"){if(!ready){ready=true;KillTimer(window,(UIntPtr)23);PostMessageW(window,FocusWeb,IntPtr.Zero,IntPtr.Zero);}return;}
            if(!ready)return;
            if(cmd=="drag"&&a.Length==2){PostMessageW(window,Drag,IntPtr.Zero,IntPtr.Zero);return;}
            if(cmd=="copy"&&a.Length==3){Copy(Uri.UnescapeDataString(a[2]));return;}
            if(cmd=="paste"&&a.Length==2&&page=="settings"){Check(Method<StringOp>(web,33)(web,"paste|"+Paste()));return;}
            if(cmd=="copyreport"&&a.Length==2&&page=="report"){Copy(reportText);return;}
            int result=0;
            if(cmd=="cancel"&&a.Length==2)result=2;
            else if(page=="surface"&&a.Length==2)result=cmd=="face"?1:cmd=="view"?3:0;
            else if(page=="confirm"&&a.Length==2&&cmd=="replace")result=1;
            else if(page=="report"&&a.Length==2&&cmd=="done")result=1;
            else if(page=="settings"&&(cmd=="go"||cmd=="back")&&a.Length==5){
                int idx;if(!Int32.TryParse(a[3],out idx)||idx<0||idx>=formats.Count)return;
                if(a[2]!="visible"&&a[2]!="outer"&&!(a[2]=="selection"&&selected>0))return;
                string filename=Uri.UnescapeDataString(a[4]);if(filename.Length>255)return;
                name=filename;year=idx;mode=a[2]=="outer"?ExportMode.OuterContour:a[2]=="selection"?ExportMode.SelectedCurves:ExportMode.VisibleEdges;
                result=cmd=="go"?1:3;}
            if(result!=0){leaving=true;answer=result;PostMessageW(window,Finish,IntPtr.Zero,IntPtr.Zero);}
        }
        internal int Show(IntPtr owner)
        {
            html=Render();callbacks=new WebCallbacks(GotEnvironment,GotController,
                delegate(IntPtr args){if(ReadString(args,3)!=LocalPage)Check(Method<IntOp>(args,8)(args,1));},
                delegate(IntPtr args){Check(Method<IntOp>(args,6)(args,1));},
                delegate(IntPtr args){Failed(new InvalidOperationException("Процесс отображения WebView2 остановился."));},Message,Resource,Failed);
            int com=CoInitializeEx(IntPtr.Zero,2);if(com<0)throw new InvalidOperationException("Для WebView2 требуется основной поток интерфейса NX (STA).",Marshal.GetExceptionForHR(com));
            IntPtr awareness=IntPtr.Zero;GCHandle pin=new GCHandle();DialogProc handler=Handle;
            try{
                try{awareness=SetThreadDpiAwarenessContext((IntPtr)(-4));}catch(EntryPointNotFoundException){}
                using(var ms=new MemoryStream())using(var wr=new BinaryWriter(ms,Encoding.Unicode)){
                    wr.Write(0x82000840u);wr.Write(0u);wr.Write((ushort)0);wr.Write((short)0);wr.Write((short)0);wr.Write((short)280);wr.Write((short)145);
                    wr.Write((ushort)0);wr.Write((ushort)0);W(wr,caption);wr.Write((ushort)9);W(wr,"Segoe UI");pin=GCHandle.Alloc(ms.ToArray(),GCHandleType.Pinned);}
                long r=DialogBoxIndirectParamW(IntPtr.Zero,pin.AddrOfPinnedObject(),owner,handler,IntPtr.Zero).ToInt64();
                if(problem!=null)throw new InvalidOperationException("HTML-интерфейс WebView2: "+problem.Message,problem);
                if(r<1||r>3)throw new InvalidOperationException("Не удалось открыть окно WebView2 (Win32 "+Marshal.GetLastWin32Error()+").");return (int)r;
            }finally{closing=true;Shutdown();frame.Dispose();if(pin.IsAllocated)pin.Free();if(awareness!=IntPtr.Zero)SetThreadDpiAwarenessContext(awareness);
                GC.KeepAlive(handler);GC.KeepAlive(callbacks);CoUninitialize();}
        }
        private static void W(BinaryWriter w,string s){w.Write(Encoding.Unicode.GetBytes(s));w.Write((ushort)0);}
        private readonly Frame frame=new Frame();private int dpi=96;
        private void Fit(bool first,IntPtr suggested)
        {
            uint pd=GetDpiForWindow(window);dpi=pd==0?96:(int)pd;
            Rect b;GetWindowRect(window,out b);IntPtr owner=GetWindow(window,4);
            if(suggested!=IntPtr.Zero)b=(Rect)Marshal.PtrToStructure(suggested,typeof(Rect));
            Rect anchor=b;if(first&&owner!=IntPtr.Zero)GetWindowRect(owner,out anchor);
            MonitorData m=new MonitorData();m.Size=Marshal.SizeOf(typeof(MonitorData));if(!GetMonitorInfoW(MonitorFromWindow(first&&owner!=IntPtr.Zero?owner:window,2),ref m))m.Work=anchor;
            Rect work=m.Work;if(first&&owner==IntPtr.Zero)anchor=work;
            int w=Math.Min(Math.Max(1,work.W-12),600*dpi/96),h=Math.Min(Math.Max(1,work.H-12),logicalHeight*dpi/96);
            int x=Math.Max(work.left,Math.Min(work.right-w,first?anchor.left+(anchor.W-w)/2:b.left));
            int y=Math.Max(work.top,Math.Min(work.bottom-h,first?anchor.top+(anchor.H-h)/2:b.top));
            SetWindowPos(window,IntPtr.Zero,x,y,w,h,0x14);frame.Fit(window,w,h,Math.Max(2,22*dpi/96),0xCFCAD8);SizeWeb();
        }
        private void SizeWeb(){Rect r;GetClientRect(window,out r);
            if(container!=IntPtr.Zero)SetWindowPos(container,IntPtr.Zero,0,0,r.W,r.H,0x14);
            if(controller!=IntPtr.Zero)Check(Method<BoundsOp>(controller,6)(controller,r));}
        private IntPtr Handle(IntPtr hwnd,uint msg,IntPtr w,IntPtr l)
        {
            try{
                if(msg==0x110){window=hwnd;Fit(true,IntPtr.Zero);SetTimer(hwnd,(UIntPtr)23,45000,IntPtr.Zero);PostMessageW(hwnd,Resize,IntPtr.Zero,IntPtr.Zero);return (IntPtr)1;}
                if(msg==2){closing=true;KillTimer(hwnd,(UIntPtr)23);Shutdown();frame.Dispose();return IntPtr.Zero;}
                if(closing||window==IntPtr.Zero)return IntPtr.Zero;
                if(msg==0x18){frame.Show(w!=IntPtr.Zero);return IntPtr.Zero;}
                if(msg==3||msg==0x47){frame.Move(hwnd);if(controller!=IntPtr.Zero)Check(Method<NoArgs>(controller,23)(controller));return IntPtr.Zero;}
                if(msg==5){SizeWeb();return IntPtr.Zero;}
                if(msg==0x2e0){Fit(false,l);return (IntPtr)1;}
                if(msg==0x113&&w.ToInt64()==23&&!ready){Failed(new TimeoutException("Панель не загрузилась за 45 секунд. Этап: "+stage+". Проверьте Microsoft Edge WebView2 Runtime."));return (IntPtr)1;}
                if(msg==Resize){Start();return (IntPtr)1;}
                if(msg==FocusWeb){if(controller!=IntPtr.Zero)Check(Method<IntOp>(controller,12)(controller,0));return (IntPtr)1;}
                if(msg==Drag){PixelPoint p;if(GetCursorPos(out p)){ReleaseCapture();SendMessageW(hwnd,0x00a1,(IntPtr)2,(IntPtr)((p.X&65535)|((p.Y&65535)<<16)));}return (IntPtr)1;}
                if(msg==Finish||msg==Fail||msg==0x10||(msg==0x111&&(w.ToInt64()&65535)==2)){
                    closing=true;EndDialog(hwnd,(IntPtr)(msg==Finish?answer:2));return (IntPtr)1;}
            }catch(Exception e){Failed(e);}return IntPtr.Zero;
        }
        private void Failed(Exception e){if(closing||window==IntPtr.Zero)return;if(problem==null){problem=e;Unavailable=e.Message;}PostMessageW(window,Fail,IntPtr.Zero,IntPtr.Zero);}
        private void Start()
        {
            stage="загрузка WebView2 Runtime";ShowWindow(window,5);Rect r;GetClientRect(window,out r);
            container=CreateWindowExW(0,"STATIC","",0x56000000u,0,0,r.W,r.H,window,IntPtr.Zero,GetModuleHandleW(null),IntPtr.Zero);
            if(container==IntPtr.Zero||!IsWindowVisible(container))throw new InvalidOperationException("Не удалось открыть дочернее окно WebView2.");
            string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NXOpen-Scripts","DXF","WebView2");
            IntPtr cb=Marshal.GetComInterfaceForObject(callbacks,typeof(IEnvDone));
            try{Check(Loader.Create(null,folder,IntPtr.Zero,cb));}finally{Marshal.Release(cb);}
        }
        private void GotEnvironment(int hr,IntPtr env)
        {
            if(closing||problem!=null)return;if(hr<0)throw new InvalidOperationException("Microsoft Edge WebView2 Runtime не запустился (0x"+hr.ToString("X8")+"). Проверьте, что установлен WebView2 Runtime x64 и доступна папка LocalAppData.",Marshal.GetExceptionForHR(hr));if(env==IntPtr.Zero)throw new InvalidOperationException("WebView2 Runtime не установлен.");
            stage="подключение дочернего окна";Marshal.AddRef(env);environment=env;
            IntPtr cb=Marshal.GetComInterfaceForObject(callbacks,typeof(ICtrlDone));
            try{Check(Method<NewControl>(env,3)(env,container,cb));}finally{Marshal.Release(cb);}
        }
        private void GotController(int hr,IntPtr c)
        {
            if(closing||problem!=null){if(hr>=0&&c!=IntPtr.Zero)Method<NoArgs>(c,24)(c);return;}
            if(hr<0)throw new InvalidOperationException("Контроллер WebView2 не подключился к окну NX (0x"+hr.ToString("X8")+").",Marshal.GetExceptionForHR(hr));
            if(c==IntPtr.Zero)throw new InvalidOperationException("WebView2 не создал контроллер.");Marshal.AddRef(c);controller=c;
            Check(Method<GetPtr>(c,25)(c,out web));IntPtr settings;Check(Method<GetPtr>(web,3)(web,out settings));
            try{foreach(int i in new[]{8,10,12,14,16,18,20})Check(Method<IntOp>(settings,i)(settings,0));}finally{Marshal.Release(settings);}
            stage="загрузка HTML из памяти";Attach(55,typeof(IResource));Check(Method<Filter>(web,57)(web,"*",0));
            Attach(7,typeof(INav));Attach(44,typeof(INewWindow));Attach(25,typeof(IProcess));Attach(34,typeof(IMessage));
            SizeWeb();Check(Method<IntOp>(c,4)(c,1));Check(Method<StringOp>(web,5)(web,LocalPage));
        }
        private void Resource(IntPtr args)
        {
            IntPtr request=IntPtr.Zero,response=IntPtr.Zero,stream=IntPtr.Zero;
            try{
                Check(Method<GetPtr>(args,3)(args,out request));bool allowed=ReadString(request,3)==LocalPage;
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
        private void Shutdown()
        {
            if(web!=IntPtr.Zero){foreach(Hook h in hooks)Method<Unsubscribe>(web,h.remove)(web,h.token);hooks.Clear();}
            if(controller!=IntPtr.Zero)Method<NoArgs>(controller,24)(controller);
            if(web!=IntPtr.Zero){Marshal.Release(web);web=IntPtr.Zero;}if(controller!=IntPtr.Zero){Marshal.Release(controller);controller=IntPtr.Zero;}if(environment!=IntPtr.Zero){Marshal.Release(environment);environment=IntPtr.Zero;}
        }
        private static void Check(int h){if(h<0)Marshal.ThrowExceptionForHR(h);}
        private static string ReadString(IntPtr obj,int slot){IntPtr p=IntPtr.Zero;try{if(Method<GetPtr>(obj,slot)(obj,out p)<0||p==IntPtr.Zero)return null;return Marshal.PtrToStringUni(p);}finally{if(p!=IntPtr.Zero)Marshal.FreeCoTaskMem(p);}}
        private static T Method<T>(IntPtr obj,int slot) where T:class
        {return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj),IntPtr.Size*slot),typeof(T));}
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
        private string Paste(){if(!OpenClipboard(window))return "";try{IntPtr m=GetClipboardData(13);if(m==IntPtr.Zero)return "";IntPtr p=GlobalLock(m);if(p==IntPtr.Zero)return "";try{return (Marshal.PtrToStringUni(p)??"").Split('\r','\n')[0];}finally{GlobalUnlock(m);}}finally{CloseClipboard();}}
        [UnmanagedFunctionPointer(CallingConvention.StdCall,CharSet=CharSet.Unicode)]internal delegate int MakeEnvironment(
            [MarshalAs(UnmanagedType.LPWStr)]string browser,[MarshalAs(UnmanagedType.LPWStr)]string folder,IntPtr options,IntPtr callback);
        private static class Loader
        {
            private const string Hash="462b36fd1be6ca9f7563466a89e57c41ef4a4def3e0a84fa885d203aea4a3aaf";
            private static readonly object Gate=new object();private static MakeEnvironment cached;
            internal static MakeEnvironment Create{get{lock(Gate){if(cached==null)cached=Load();return cached;}}}
            private static string Digest(System.IO.Stream s){using(var sha=System.Security.Cryptography.SHA256.Create())return BitConverter.ToString(sha.ComputeHash(s)).Replace("-","").ToLowerInvariant();}
            private static MakeEnvironment Load(){
                if(IntPtr.Size!=8||String.Equals(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE"),"ARM64",StringComparison.OrdinalIgnoreCase))
                    throw new PlatformNotSupportedException("Этот журнал рассчитан на NX для Windows x64.");
                string root=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if(String.IsNullOrWhiteSpace(root))throw new InvalidOperationException("Windows не вернула путь LocalAppData.");
                string folder=Path.Combine(root,"NXOpen-Scripts","DXF","WebView2SDK",Hash.Substring(0,16));Directory.CreateDirectory(folder);
                string path=Path.Combine(folder,"WebView2Loader.dll");
                using(var mutex=new System.Threading.Mutex(false,@"Local\NXOpen_DXF_WebView2_462b36fd")){
                    bool owns=false;try{try{owns=mutex.WaitOne(12000);}catch(System.Threading.AbandonedMutexException){owns=true;}
                        if(!owns)throw new TimeoutException("Загрузчик WebView2 занят другой копией NX.");
                        if(!File.Exists(path)){
                            byte[] bytes;using(var packed=new MemoryStream(Convert.FromBase64String(LoaderGzip)))
                            using(var gz=new System.IO.Compression.GZipStream(packed,System.IO.Compression.CompressionMode.Decompress))
                            using(var plain=new MemoryStream()){gz.CopyTo(plain);bytes=plain.ToArray();plain.Position=0;if(Digest(plain)!=Hash)throw new InvalidDataException("Неверная контрольная сумма загрузчика WebView2.");}
                            using(var dest=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){dest.Write(bytes,0,bytes.Length);dest.Flush();}
                        }
                        // Keep this handle open without write/delete sharing during verification and native load.
                        using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                            if(Digest(f)!=Hash)throw new InvalidDataException("Повреждён загрузчик WebView2. Закройте NX и удалите этот файл, чтобы восстановить его при следующем запуске: "+path);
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

        [StructLayout(LayoutKind.Sequential)] private struct Rect {internal int left,top,right,bottom; internal int W{get{return right-left;}} internal int H{get{return bottom-top;}}}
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
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool GetClientRect(IntPtr hwnd,out Rect rect);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern bool GetCursorPos(out PixelPoint point);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool ReleaseCapture();
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr SendMessageW(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool EndDialog(IntPtr hwnd,IntPtr result);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern bool PostMessageW(IntPtr window,uint msg,IntPtr w,IntPtr l);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern UIntPtr SetTimer(IntPtr window,UIntPtr id,uint interval,IntPtr proc);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern bool KillTimer(IntPtr window,UIntPtr id);
        [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr DialogBoxIndirectParamW(IntPtr module,IntPtr data,IntPtr owner,DialogProc cb,IntPtr arg);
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
        private const string Document=@"<!doctype html><html lang=""ru""><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""><meta http-equiv=""Content-Security-Policy"" content=""default-src 'none'; script-src 'nonce-@NONCE@'; style-src 'unsafe-inline'; connect-src 'none'; object-src 'none'; frame-src 'none'; base-uri 'none'; form-action 'none'""><title>@TITLE@</title>
<style>
:root{color-scheme:light;--bg:#f8f7fb;--paper:#fff;--ink:#282532;--soft:#625c6e;--line:#dedbe5;--hover:#ebe7f5;--violet:#57456f;--ring:#b9a9cf;font:14px/1.45 ""Segoe UI"",system-ui,sans-serif;color:var(--ink)}*{box-sizing:border-box}html,body{height:100%;margin:0;overflow:hidden;background:var(--bg)}body{display:flex;flex-direction:column;border-radius:22px}button,input,textarea{font:inherit;color:inherit}button{cursor:pointer;border:1px solid var(--line);border-radius:12px;background:var(--paper);min-height:38px;padding:7px 16px;text-align:center}button:hover,.choice:hover,.popup button:hover{background:var(--hover);border-color:var(--ring);color:var(--violet)}button:active{background:#ded5ea}button:focus-visible,input:focus-visible,textarea:focus-visible,.keyboard{outline:2px solid #9886af;outline-offset:2px}button:disabled{opacity:.46;cursor:default}button:disabled:hover{border-color:transparent;background:transparent;color:inherit}[hidden]{display:none!important}
.chrome{display:flex;align-items:center;gap:10px;padding:11px 15px 9px 19px;user-select:none;min-height:48px}.logo{display:grid;place-items:center;width:28px;height:28px;background:#eae6f1;color:#635377;border:1px solid #dad4e3;border-radius:8px;flex:none}.logo svg{width:19px;height:19px}.caption{font-weight:600;color:var(--soft);font-size:12px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis}.x{margin-left:auto;padding:0;min-height:29px;width:30px;border-radius:8px;font-size:20px;line-height:1}
main{padding:8px 22px 16px;overflow:auto;min-height:0;flex:1}h1{margin:4px 0 7px;font-size:clamp(21px,4vw,27px);line-height:1.19;font-weight:630;letter-spacing:-.025em}.eyebrow{color:#655474;font-weight:700;font-size:11px;letter-spacing:.10em}p{margin:0 0 14px;color:var(--soft)}.card{background:var(--paper);border:1px solid var(--line);border-radius:16px;padding:13px 14px}.steps{margin:0 0 12px;padding:0;list-style:none;counter-reset:step}.steps li{counter-increment:step;display:flex;align-items:baseline;gap:9px;margin:6px 0}.steps li:before{content:counter(step);width:19px;height:19px;flex:none;display:grid;place-items:center;border-radius:6px;background:#f1eef5;color:#675971;font:600 12px/1 ""Segoe UI"",sans-serif}.pair,.fields,footer{display:flex;align-items:center;gap:10px}.pair button:first-child{flex:1.45}.pair button:last-child{flex:1}.primary{font-weight:600}.hint{font-size:12px;color:var(--soft);margin:10px 0 0}.note{border-left:3px solid #b6a5c9;padding:5px 10px;margin:5px 0 12px;font-size:13px;color:var(--violet)}.modes{display:grid;gap:5px}.choice{text-align:left;padding:6px 12px;min-height:34px}.tick{display:inline-block;width:19px;font-weight:700}.choice[aria-pressed=false] .tick{visibility:hidden}.fields{align-items:end;margin-top:12px}.fields label,.fields>div{display:flex;flex:1;min-width:0;flex-direction:column;gap:4px;font-size:12px;font-weight:600}.fields label{flex:1.28}input,textarea{width:100%;background:white;border:1px solid var(--line);border-radius:10px;padding:8px 11px;font-weight:400;font-size:14px}input:hover,textarea:hover{border-color:var(--ring)}#year{font-weight:400;text-align:left;display:flex;align-items:center;justify-content:space-between;gap:6px;white-space:nowrap;font-size:14px}.chev{width:15px;height:15px;flex:none}#year[aria-expanded=true] .chev{transform:rotate(180deg)}textarea{resize:none;min-height:84px;height:clamp(90px,40vh,235px);font:13px/1.5 ""Segoe UI"",sans-serif;user-select:text}.path{margin:0;overflow-wrap:anywhere;white-space:pre-wrap;user-select:text}
footer{flex:none;margin:0 12px 12px;padding:8px 10px;justify-content:flex-end;border:1px solid var(--line);background:#f2f0f6;border-radius:14px}footer button{min-height:34px}.left{margin-right:auto}.popup{position:fixed;z-index:5;overflow:auto;padding:5px;border:1px solid #d7d1df;border-radius:13px;background:white;box-shadow:0 5px 18px #33263e22;outline:none}.popup button{display:flex;align-items:center;gap:3px;width:100%;min-height:29px;text-align:left;padding:5px 8px;border:1px solid transparent;border-radius:8px;font-size:13px;white-space:nowrap}.popup button.keyboard{outline:0;background:var(--hover);border-color:var(--ring)}*::-webkit-scrollbar{width:9px;height:9px}*::-webkit-scrollbar-thumb{border:2px solid var(--paper);background:#c8c0d1;border-radius:4px}*::-webkit-scrollbar-track{background:var(--paper)}@media(max-width:460px){main{padding:6px 12px 12px}.pair,.fields{flex-wrap:wrap}.fields>*{min-width:145px!important}footer{gap:5px}footer button{padding:5px 9px}}@media(forced-colors:active){button:focus-visible,.keyboard{outline:2px solid Highlight}}
</style></head><body data-page=""@PAGE@"" data-key=""@NONCE@"" data-year=""@YEAR@"" data-mode=""@MODE@""><header class=""chrome"" id=""chrome""><span class=""logo""><svg viewBox=""0 0 24 24"" fill=""none"" stroke=""currentColor"" stroke-width=""1.6"" aria-hidden=""true""><path d=""m3 10 9-5 9 5-9 5z M3 14l9 5 9-5""/></svg></span><span class=""caption"">@TITLE@</span><button type=""button"" class=""x"" aria-label=""Закрыть окно"" title=""Закрыть"" data-act=""cancel"">×</button></header><main><div class=""eyebrow"">@BADGE@</div><h1>@HEAD@</h1><p>@SUB@</p>@NOTE@@BODY@</main><footer>@FOOT@</footer><div class=""popup"" id=""pop"" role=""listbox"" aria-label=""Редакция DXF"" tabindex=""-1"" hidden></div>
<script nonce=""@NONCE@"">
'use strict';(()=>{const $=q=>document.querySelector(q), $$=q=>[...document.querySelectorAll(q)], b=document.body,pop=$('#pop'),year=$('#year'),name=$('#name');
const bridge=window.chrome.webview,key=b.dataset.key,page=b.dataset.page,send=(cmd,...data)=>bridge.postMessage([key,cmd,...data].join('|'));
let yi=+b.dataset.year,mode=b.dataset.mode,menu=null,back=null,active=-1,deadline=0,prefix='',target=null,pasteTo=null;
const entries=$$('#years option').map(o=>o.textContent),btn=(s)=>{let x=document.createElement('button');x.type='button';x.textContent=s;return x};
function update(){if(year)$('#current').textContent=entries[yi];$$('[data-mode-id]').forEach(x=>{let on=x.dataset.modeId===mode;x.setAttribute('aria-pressed',on);if(on)$('#modehint').textContent=x.dataset.hint})}
function closeMenu(focus=true){if(!menu)return;menu=null;pop.hidden=true;pop.replaceChildren();if(year)year.setAttribute('aria-expanded','false');if(focus&&back)back.focus({preventScroll:true});back=null;active=-1}
function place(x,y,above,width){let gap=4,edge=8;pop.style.width=Math.min(width,innerWidth-2*edge)+'px';let needed=pop.scrollHeight+2,down=innerHeight-y-edge-gap,up=above-edge-gap,below=down>=needed||down>=up,space=Math.max(36,below?down:up);pop.style.maxHeight=Math.min(innerHeight-edge*2,space)+'px';let h=pop.getBoundingClientRect().height;pop.style.left=Math.max(edge,Math.min(x,innerWidth-pop.offsetWidth-edge))+'px';pop.style.top=Math.max(edge,Math.min(below?y+gap:above-h-gap,innerHeight-h-edge))+'px'}
function focusRow(i,keyboard){const rows=[...pop.children];if(!rows[i]||rows[i].disabled)return;active=i;rows.forEach((e,n)=>e.classList.toggle('keyboard',keyboard&&n===i));pop.setAttribute('aria-activedescendant',rows[i].id);if(keyboard)rows[i].scrollIntoView({block:'nearest'})}
function openMenu(kind,anchor,labels,allowed,current,choose,x,y,above,width){closeMenu(false);menu=kind;back=anchor;active=-1;prefix='';pop.replaceChildren();pop.scrollTop=0;pop.style.maxHeight='none';pop.setAttribute('role',kind==='year'?'listbox':'menu');pop.setAttribute('aria-label',kind==='year'?'Редакция DXF':'Действия с текстом');
 labels.forEach((s,i)=>{const e=btn('');e.tabIndex=-1;e.id='item'+i;e.setAttribute('role',kind==='year'?'option':'menuitem');if(kind==='year'){e.setAttribute('aria-selected',String(i===yi));const mark=document.createElement('span');mark.className='tick';mark.textContent=i===yi?'✓':'';mark.setAttribute('aria-hidden','true');e.append(mark)}e.append(document.createTextNode(s));e.disabled=!allowed[i];e.onpointermove=()=>focusRow(i,false);e.onmousedown=v=>v.preventDefault();e.onclick=()=>{closeMenu(true);choose(i)};pop.append(e)});
 pop.hidden=false;place(x,y,above,width);if(kind==='year')year.setAttribute('aria-expanded','true');pop.focus({preventScroll:true});focusRow(current,false);if(current>=0)pop.children[current].scrollIntoView({block:'nearest'})}
function formats(){if(menu==='year'){closeMenu();return}let r=year.getBoundingClientRect();openMenu('year',year,entries,entries.map(()=>true),yi,i=>{yi=i;update()},r.left,r.bottom,r.top,Math.max(r.width,182))}
function editMenu(e,x,y){let ro=e.readOnly,sel=e.selectionEnd>e.selectionStart,all=e.value.length>0;let items=ro?['Копировать','Выделить всё']:['Отменить ввод','Вырезать','Копировать','Вставить','Удалить','Выделить всё'];let ok=ro?[sel,all]:[document.queryCommandEnabled('undo'),sel,sel,true,sel,all];let start=e.selectionStart,end=e.selectionEnd;openMenu('text',e,items,ok,ok.indexOf(true),i=>{e.focus();e.setSelectionRange(start,end);switch(items[i]){case 'Выделить всё':e.select();break;case 'Копировать':send('copy',encodeURIComponent(e.value.substring(start,end)));break;case 'Вырезать':send('copy',encodeURIComponent(e.value.substring(start,end)));document.execCommand('delete');break;case 'Удалить':document.execCommand('delete');break;case 'Отменить ввод':document.execCommand('undo');break;case 'Вставить':pasteTo=e;send('paste');break}},x,y,y,178)}
document.addEventListener('contextmenu',e=>{e.preventDefault();let f=e.target.closest('input,textarea');if(f){let r=f.getBoundingClientRect();editMenu(f,e.clientX||r.left+8,e.clientY||r.top+10)}});
bridge.addEventListener('message',e=>{if(typeof e.data==='string'&&e.data.indexOf('paste|')===0&&pasteTo===name&&name){name.focus();document.execCommand('insertText',false,e.data.slice(6));pasteTo=null}});
document.addEventListener('pointerdown',e=>{if(menu&&!pop.contains(e.target)&&!e.target.closest('#year'))closeMenu(false);if(e.button===0&&e.target.closest('#chrome')&&!e.target.closest('button')){e.preventDefault();send('drag')}});
function action(cmd){if(cmd==='year'){formats();return}if(cmd==='go'||cmd==='back'){send(cmd,mode,String(yi),encodeURIComponent(name.value));return}if(cmd==='copyreport'){send(cmd);return}send(cmd)}
document.addEventListener('click',e=>{let x=e.target.closest('button');if(!x)return;if(x.dataset.modeId){mode=x.dataset.modeId;update()}else if(x.dataset.act)action(x.dataset.act)});
document.addEventListener('keydown',e=>{let k=e.key;if(menu){const rows=[...pop.children];if(k==='Escape'||k==='F4'||(k==='ArrowUp'&&e.altKey)){e.preventDefault();closeMenu();return}if(k==='Tab'){closeMenu();return}if(k==='Enter'||k===' '){e.preventDefault();if(active>=0)rows[active].click();return}let dir=k==='ArrowDown'?1:k==='ArrowUp'?-1:0;let j=active;if(k==='Home'||k==='End'){dir=k==='Home'?1:-1;j=dir>0?-1:rows.length}if(dir){e.preventDefault();do{j+=dir}while(rows[j]&&rows[j].disabled);focusRow(j,true);return}if(k.length===1&&menu==='year'){let now=Date.now();prefix=(now<deadline?prefix:'')+k.toLowerCase();deadline=now+800;let i=entries.findIndex(s=>s.toLowerCase().startsWith(prefix));if(i>=0)focusRow(i,true)}return}
 if(k==='Escape'){e.preventDefault();action('cancel')}else if(year&&document.activeElement===year&&['ArrowDown','ArrowUp','F4'].includes(k)){e.preventDefault();formats()}else if(k==='Enter'&&name&&document.activeElement===name){e.preventDefault();action('go')}});
window.addEventListener('resize',()=>closeMenu(false));document.querySelector('main').addEventListener('scroll',()=>{if(menu)closeMenu(false)});
update();if(name){name.focus();name.select()}else{let el=$('[data-initial]');if(el)el.focus({preventScroll:true})}send('ready');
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
        private const string LoaderGzip=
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
        return mode == ExportMode.OuterContour ? "Только внешний контур модели"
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

            if (choices.PlaneFace != null)
                currentView.SetRotationTranslationScale(FaceView(uf, choices.PlaneFace, originalMatrix), originalOrigin, originalScale);
            // Запрашиваем видимость ровно один раз, пока исходный вид отображается.
            // После SaveAs/перехода в черчение этот же объект View может уже не быть
            // отображаемым; повторный AskVisibleObjects тогда вызывает ошибку NX.
            TraceStep("BEGIN currentView.AskVisibleObjects snapshot");
            DisplayableObject[] visibleObjects = mode == ExportMode.SelectedCurves
                ? new DisplayableObject[0] : currentView.AskVisibleObjects();
            TraceStep("END currentView.AskVisibleObjects snapshot");
            // Размер листа зависит от габарита модели, а масштаб проекции всегда 1:1.
            TraceStep("BEGIN GetVisibleBodies");
            Body[] visibleBodies = mode == ExportMode.SelectedCurves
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
            else if (mode == ExportMode.SelectedCurves)
            {
                stage = "Проекция выбранных кривых";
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
                + (mode == ExportMode.VisibleEdges ? "Все видимые рёбра"
                    : mode == ExportMode.OuterContour ? "Только внешний контур модели"
                    : "Только выбранные кривые")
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
            throw new InvalidOperationException("Перед запуском выделите нужные рёбра или кривые.");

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
