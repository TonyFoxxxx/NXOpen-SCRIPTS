// Экспорт DXF
// SCRIPT_VERSION: V1.10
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
    private const string SCRIPT_VERSION = "V1.10";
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
                        "Щёлкните плоскую грань детали, со стороны которой нужен вид DXF.",
                        Title + " — Выберите плоскую грань", Selection.SelectionScope.AnyInAssembly,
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
        try { Neo.Report(UFSession.GetUFSession().Ui.GetDefaultParent(), heading, text, error); }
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

    // Managed pixel coverage; no native callbacks or browser resources are needed for painting.
    // Rasterized at the destination DPI and copied 1:1 into the button's device context.
    internal sealed class ButtonSkin
    {
        internal const int Canvas = 0xF7F6FA, Ink = 0x262626, HoverInk = 0x44345D;
        private const int RestFill = 0xFFFFFF, RestBorder = 0xD4D4D7;
        private const int HotFill = 0xEBE7F5, HotBorder = 0xBCAED1;
        private const int PressFill = 0xDCD3EA, PressBorder = 0xA995C2;
        private const int Samples = 16, Full = Samples * Samples;
        internal readonly int Width, Height, Dpi;
        private readonly double scale;
        private readonly int[] pixels, xMap, rows, tile;
        private readonly ushort[] outer, inner;
        private readonly bool choice;
        private List<MarkPixel> mark;
        private int lastState = -1;
        private struct MarkPixel { internal int Index, Weight; }

        internal ButtonSkin(int width, int height, int dpi, bool isChoice)
        {
            if (width <= 0 || height <= 0 || dpi <= 0) throw new ArgumentOutOfRangeException("button size");
            Width = width; Height = height; Dpi = dpi; choice = isChoice; scale = dpi / 96.0;
            // 12 logical pixels at most, also capped at 30%: both ends keep a straight vertical side.
            double radius = Math.Min(12 * scale, Math.Min(width,height) * 0.30);
            double border = Math.Min(scale, Math.Min(width,height) * 0.25);
            int size = (int)Math.Ceiling(Math.Max(radius,border)) + 1;
            int tw = Math.Min((width+1)/2,size), th = Math.Min((height+1)/2,size);
            tile = new int[tw*th]; outer = new ushort[tile.Length]; inner = new ushort[tile.Length];
            for (int y=0; y<th; y++)
                for (int x=0; x<tw; x++)
                {
                    int j=y*tw+x;
                    outer[j]=Coverage(x,y,0,radius);
                    inner[j]=Coverage(x,y,border,Math.Max(0,radius-border));
                }
            xMap = new int[width]; rows = new int[height]; pixels = new int[checked(width*height)];
            for(int x=0;x<width;x++) xMap[x]=Math.Min(Math.Min(x,width-1-x),tw-1);
            for(int y=0;y<height;y++) rows[y]=tw*Math.Min(Math.Min(y,height-1-y),th-1);
        }

        private static bool Inside(double x, double y, double inset, double r)
        {
            if(x<inset || y<inset)return false;
            double dx=Math.Max(0,inset+r-x), dy=Math.Max(0,inset+r-y);
            return dx*dx+dy*dy<=r*r;
        }

        private static ushort Coverage(int x,int y,double inset,double r)
        {
            // In this reflected corner quadrant coverage increases in both coordinates.
            if(Inside(x,y,inset,r))return Full;
            if(!Inside(x+1,y+1,inset,r))return 0;
            int n=0;
            for(int j=0;j<Samples;j++)for(int i=0;i<Samples;i++)
                if(Inside(x+(i+0.5)/Samples,y+(j+0.5)/Samples,inset,r))n++;
            return (ushort)n;
        }

        private static int Mix(int a,int b,int c,int wa,int wb,int wc)
        {
            int r=((a>>16)*wa+(b>>16)*wb+(c>>16)*wc+Full/2)/Full;
            int g=(((a>>8)&255)*wa+((b>>8)&255)*wb+((c>>8)&255)*wc+Full/2)/Full;
            int bl=((a&255)*wa+(b&255)*wb+(c&255)*wc+Full/2)/Full;
            return (r<<16)|(g<<8)|bl;
        }

        private static double SegmentDistance2(double x,double y,double ax,double ay,double bx,double by)
        {
            double vx=bx-ax,vy=by-ay;
            double f=Math.Max(0,Math.Min(1,((x-ax)*vx+(y-ay)*vy)/(vx*vx+vy*vy)));
            double dx=x-ax-f*vx,dy=y-ay-f*vy;return dx*dx+dy*dy;
        }

        private List<MarkPixel> MakeMark()
        {
            // Unselected rows reserve the same label inset; toggling cannot shift text.
            var result=new List<MarkPixel>(); double cy=Height*0.5;
            double ax=12*scale,ay=cy, bx=15.3*scale,by=cy+3*scale, cx=21.5*scale,ey=cy-4*scale;
            double r=1.05*scale,r2=r*r;
            for(int y=Math.Max(0,(int)Math.Floor(ey-r));y<Math.Min(Height,(int)Math.Ceiling(by+r));y++)
                for(int x=Math.Max(0,(int)Math.Floor(ax-r));x<Math.Min(Width,(int)Math.Ceiling(cx+r));x++)
                {
                    int n=0;
                    for(int j=0;j<Samples;j++)for(int i=0;i<Samples;i++)
                    {
                        double px=x+(i+0.5)/Samples,py=y+(j+0.5)/Samples;
                        if(SegmentDistance2(px,py,ax,ay,bx,by)<=r2 || SegmentDistance2(px,py,bx,by,cx,ey)<=r2)n++;
                    }
                    if(n!=0)result.Add(new MarkPixel {Index=y*Width+x,Weight=n});
                }
            return result;
        }

        internal int[] Render(bool hot, bool down, bool selected)
        {
            selected=choice&&selected;
            int state=(hot?1:0)|(down?2:0)|(selected?4:0);
            if(state==lastState)return pixels;
            int fill=hot?(down?PressFill:HotFill):(down?0xEEEEEF:RestFill);
            int border=hot?(down?PressBorder:HotBorder):RestBorder;
            for(int i=0;i<tile.Length;i++)
                tile[i]=Mix(Canvas,border,fill,Full-outer[i],outer[i]-inner[i],inner[i]);
            for(int y=0,p=0;y<Height;y++)
            {
                int row=rows[y];
                for(int x=0;x<Width;x++)pixels[p++]=tile[row+xMap[x]];
            }
            if(selected)
            {
                if(mark==null)mark=MakeMark();
                int text=hot?HoverInk:Ink;
                foreach(MarkPixel m in mark)pixels[m.Index]=Mix(pixels[m.Index],text,0,Full-m.Weight,m.Weight,0);
            }
            lastState=state;
            return pixels;
        }
    }

    // Modal Win32 dialogs: standard keyboard, combo/edit and NX owner. Templates and
    // GDI objects live only for the dialog; no WinForms/WPF runtime or resource files.
    private sealed class Neo
    {
        private const uint Static=0x50000000, Button=0x5001000b, Edit=0x50810080, Combo=0x50210003;
        private const ushort Label=0x82, Push=0x80, Field=0x81, List=0x85;
        private const int Badge=50, Head=51, Sub=52, Hint=53, Name=60, Year=61, BodyText=62;
        private enum Page { Surface, Settings, Confirm, Report }
        private sealed class Item
        {
            internal uint Style; internal ushort Class, Id; internal string Caption;
            internal short X,Y,W,H; internal uint Ex;
            internal IntPtr Handle; internal ButtonSkin Skin;
        }
        private readonly List<Item> items=new List<Item>();
        private readonly Page page;
        private readonly string caption;
        private short width=336, height;
        private ExportMode mode;
        private int year;
        private string name, report;
        private List<DxfFormat> formats;
        private readonly Dictionary<int,IntPtr> brushes=new Dictionary<int,IntPtr>();
        private List<IntPtr> fonts=new List<IntPtr>();
        private IntPtr hTitle,hBody,hSmall,hBold,hKey,hKeyBold,hovered;
        private UIntPtr hoverTimer;
        private int dpi=96;
        private const int Bg=ButtonSkin.Canvas, Ink=ButtonSkin.Ink, Muted=0x625B70, Accent=0x635080, White=0xFFFFFF;
        // Private messages of this dialog; never posted to the NX owner or its controls.
        private const uint ApplyDpi=0x8000+14, HoverTick=17;
        private Neo(Page p,string suffix){page=p;caption=Title+" — "+suffix;}
        private void Add(ushort cls,int id,uint style,int x,int y,int w,int h,string text,uint ex)
        {
            items.Add(new Item {Class=cls,Id=(ushort)id,Style=style,X=(short)x,Y=(short)y,W=(short)w,H=(short)h,Caption=text,Ex=ex});
        }
        private void L(int id,int x,int y,int w,int h,string text)
        { Add(Label,id,Static|0x80u,x,y,w,h,text,0); } // SS_NOPREFIX: '&' in part names is literal.
        private void B(int id,int x,int y,int w,int h,string text)
        { Add(Push,id,Button,x,y,w,h,text,0); }
        private void Header(string badge,string head,string sub)
        { L(Badge,14,9,width-28,11,badge); L(Head,13,22,width-26,20,head); L(Sub,14,47,width-28,24,sub); }

        internal static int Surface(IntPtr owner,string note)
        {
            Neo d=new Neo(Page.Surface,"Поверхность"); d.height=167;
            d.Header("ПРОЕКЦИЯ     /     01 ИЗ 02", "С какой стороны вывести деталь?",
                "Нажмите «Выбрать плоскую грань в NX», затем щёлкните по поверхности на модели. DXF будет построен при взгляде прямо на неё.");
            d.B(1,14,77,197,23,"Выбрать плоскую грань в NX");
            d.B(3,216,77,106,23,"Текущий вид");
            d.L(Hint,14,109,308,24,String.IsNullOrEmpty(note) ?
                "Грань задаёт только направление. Чтобы сохранить ракурс на экране, выберите «Текущий вид»." : note);
            d.B(2,249,138,73,19,"Отмена");
            return d.Show(owner);
        }

        internal static int Settings(IntPtr owner,string source,int selected,List<DxfFormat> fs,ref int idx,
            ref ExportMode chosen,ref string filename,string note)
        {
            Neo d=new Neo(Page.Settings,"Параметры");
            d.formats=fs; d.year=idx; d.name=filename; d.mode=chosen;
            d.Header("ПАРАМЕТРЫ     /     02 ИЗ 02","Что вывести в DXF?",source+"  ·  Ортогональная проекция 1:1");
            d.B(10,14,66,308,20,ModeLabel(ExportMode.VisibleEdges));
            d.B(11,14,89,308,20,ModeLabel(ExportMode.OuterContour));
            int y=112;
            if (selected>0) {d.B(12,14,y,308,20,ModeLabel(ExportMode.SelectedCurves)+"  ("+selected+")"); y+=23;}
            d.L(65,14,y+1,308,14,ModeHint(d.mode)); y+=20;
            d.L(70,14,y,169,11,"Введите имя файла"); d.L(71,195,y,127,11,"Редакция DXF");
            d.Add(Field,Name,Edit,14,y+13,174,17,"",0x200);
            d.Add(List,Year,Combo,195,y+13,127,122,"",0);
            d.L(Hint,14,y+37,308,26,String.IsNullOrEmpty(note)
                ? "Для старой стойки попробуйте R12: сплайны будут преобразованы в 2D-полилинии. Расширение .dxf добавится автоматически." : note);
            d.B(3,14,y+68,101,21,"Сменить вид"); d.B(2,151,y+68,66,21,"Отмена");
            d.B(1,222,y+68,100,21,"Вывести DXF"); d.height=(short)(y+100);
            int result=d.Show(owner); idx=d.year; filename=d.name; chosen=d.mode; return result;
        }
        private static string ModeHint(ExportMode m)
        {return m==ExportMode.OuterContour ? "Наружные границы всех видимых тел. Без отверстий и внутренних линий."
            : m==ExportMode.SelectedCurves ? "В DXF попадут только рёбра и кривые, выделенные до запуска."
            : "С видимыми отверстиями, уступами и карманами. Скрытые рёбра исключены.";}

        internal static bool Confirm(IntPtr owner,string path)
        {
            Neo d=new Neo(Page.Confirm,"Замена файла"); d.height=158;
            d.Header("ФАЙЛ    /    ПОДТВЕРЖДЕНИЕ","Заменить существующий DXF?","Файл с таким именем уже есть. Можно вернуться и ввести другое имя.");
            d.report=path; d.Add(Field,BodyText,0x50A10844u,14,70,308,40,"",0x200);
            d.B(2,112,124,96,21,"Назад"); d.B(1,214,124,108,21,"Заменить"); return d.Show(owner)==1;
        }
        internal static void Report(IntPtr owner,string title,string message,bool error)
        {
            Neo d=new Neo(Page.Report,error ? "Ошибка" : "Результат"); d.height=212; d.width=366;
            d.Header("ЭКСПОРТ    /    "+(error?"ДИАГНОСТИКА":"РЕЗУЛЬТАТ"),title,
                error ? "Подробности ниже можно скопировать целиком." : "Сведения о задании и состоянии NX.");
            d.report=Title+"\r\n"+title+"\r\n\r\n"+message;
            d.Add(Field,BodyText,0x50A10844u,14,67,338,102,"",0x200); // read-only, multiline, vertical scroll
            d.B(4,14,180,109,21,"Копировать всё"); d.B(1,267,180,85,21,"Закрыть"); d.Show(owner);
        }

        private delegate IntPtr DialogProc(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
        private int Show(IntPtr owner)
        {
            byte[] data=Template(); Exception failure=null;
            DialogProc callback=delegate(IntPtr hwnd,uint msg,IntPtr w,IntPtr l) {
                try { return Handle(hwnd,msg,w,l); }
                catch(Exception ex) { failure=ex; EndDialog(hwnd,(IntPtr)2); return (IntPtr)1; }
            };
            GCHandle pin=GCHandle.Alloc(data,GCHandleType.Pinned);
            IntPtr previousDpi=IntPtr.Zero;
            try
            {
                // Scope DPI awareness to this dialog. Restore the NX thread before picking or export.
                try { previousDpi=SetThreadDpiAwarenessContext((IntPtr)(-4)); } // Per-monitor V2
                catch(EntryPointNotFoundException) { }
                long result=DialogBoxIndirectParamW(IntPtr.Zero,pin.AddrOfPinnedObject(),owner,callback,IntPtr.Zero).ToInt64();
                int code=Marshal.GetLastWin32Error();
                if(failure!=null)throw new InvalidOperationException("Ошибка окна: "+failure.Message,failure);
                if(result<1 || result>3)throw new InvalidOperationException("Не удалось открыть окно Windows (код "+code+").");
                return (int)result;
            }
            finally
            {
                if(previousDpi!=IntPtr.Zero)SetThreadDpiAwarenessContext(previousDpi);
                GC.KeepAlive(callback); pin.Free();
                foreach(IntPtr f in fonts)DeleteObject(f);
                foreach(IntPtr b in brushes.Values)DeleteObject(b);
            }
        }
        private static uint RGB(int v) {return (uint)(((v&255)<<16)|(v&0xff00)|((v>>16)&255));}
        private IntPtr Brush(int color)
        {
            IntPtr b;
            if(!brushes.TryGetValue(color,out b)) {b=CreateSolidBrush(RGB(color)); if(b==IntPtr.Zero)throw new InvalidOperationException("Не удалось создать кисть окна."); brushes[color]=b;}
            return b;
        }
        private IntPtr Font(int size,int weight,bool underline)
        {
            IntPtr f=CreateFontW(-(int)Math.Round(size*dpi/72.0),0,0,0,weight,0,underline?1u:0u,0,1,0,0,5,0,"Segoe UI");
            if(f!=IntPtr.Zero)fonts.Add(f); return f;
        }
        private void ApplyFonts(IntPtr window)
        {
            int next=96;
            try {uint value=GetDpiForWindow(window);if(value>0)next=(int)value;} catch(EntryPointNotFoundException) { }
            if(next==dpi && fonts.Count!=0)return;
            List<IntPtr> previous=fonts; fonts=new List<IntPtr>(); dpi=next;
            hTitle=Font(15,600,false); hBody=Font(9,400,false); hSmall=Font(8,600,false);
            hBold=Font(9,600,false); hKey=Font(9,400,true); hKeyBold=Font(9,600,true);
            foreach(Item a in items)
            {
                a.Handle=GetDlgItem(window,a.Id); a.Skin=null;
                IntPtr f=a.Id==Head?hTitle:a.Id==Badge?hSmall:(a.Id==70||a.Id==71)?hBold:hBody;
                // On allocation failure keep the original font alive until all child windows are gone.
                if(f!=IntPtr.Zero)SendMessageW(a.Handle,0x30,f,IntPtr.Zero);
                InvalidateRect(a.Handle,IntPtr.Zero,false);
            }
            if(hTitle==IntPtr.Zero || hBody==IntPtr.Zero || hSmall==IntPtr.Zero || hBold==IntPtr.Zero)
                fonts.AddRange(previous);
            else foreach(IntPtr f in previous)DeleteObject(f);
        }

        private void RefreshHover(IntPtr window)
        {
            PixelPoint point; IntPtr next=IntPtr.Zero;
            if(GetCursorPos(out point))
            {
                IntPtr under=WindowFromPoint(point);
                foreach(Item item in items)
                    if(item.Class==Push && item.Handle!=IntPtr.Zero && item.Handle==under)
                    {next=under;break;}
            }
            if(hovered==next)return;
            IntPtr old=hovered; hovered=next;
            if(old!=IntPtr.Zero)InvalidateRect(old,IntPtr.Zero,false);
            if(next!=IntPtr.Zero)InvalidateRect(next,IntPtr.Zero,false);
        }

        private static void PaintScanlines(IntPtr dc,Rect bounds,int[] pixels,int width,int height)
        {
            // Some display/remote DCs decline a DIB transfer. Use the same covered pixels,
            // grouped into solid spans; never fall back to an aliased outline or square box.
            IntPtr brush=GetStockObject(18); // DC_BRUSH, owned by Windows.
            uint previous=SetDCBrushColor(dc,0);
            try
            {
                for(int y=0;y<height;y++)
                {
                    int row=y*width;
                    for(int x=0;x<width;)
                    {
                        int start=x,color=pixels[row+x++];
                        while(x<width && pixels[row+x]==color)x++;
                        Rect span=new Rect(); span.left=bounds.left+start;span.right=bounds.left+x;
                        span.top=bounds.top+y;span.bottom=span.top+1;
                        SetDCBrushColor(dc,RGB(color));FillRect(dc,ref span,brush);
                    }
                }
            }
            finally {SetDCBrushColor(dc,previous);}
        }

        private void PaintButton(IntPtr window,Item item,DrawItem draw)
        {
            Rect rc=draw.rect; int w=rc.right-rc.left, h=rc.bottom-rc.top;
            if(w<=0||h<=0)return;
            bool choice=item.Id>=10&&item.Id<=12, active=choice&&item.Id==ModeId(), hot=draw.hwnd==hovered;
            if(item.Skin==null || item.Skin.Width!=w || item.Skin.Height!=h || item.Skin.Dpi!=dpi)
                item.Skin=new ButtonSkin(w,h,dpi,choice);
            int[] pixels=item.Skin.Render(hot,(draw.state&1)!=0,active);
            BitmapHeader info=new BitmapHeader();info.Size=(uint)Marshal.SizeOf(typeof(BitmapHeader));
            info.Width=w; info.Height=-h; info.Planes=1; info.Bits=32; // top-down 32bpp BGRX, BI_RGB
            // A pinned buffer avoids unmanaged copies. The font is drawn at native resolution afterwards.
            GCHandle pin=GCHandle.Alloc(pixels,GCHandleType.Pinned);
            try
            {
                int written=SetDIBitsToDevice(draw.dc,rc.left,rc.top,(uint)w,(uint)h,0,0,0,(uint)h,
                    pin.AddrOfPinnedObject(),ref info,0);
                if(written==0)PaintScanlines(draw.dc,rc,pixels,w,h);
            }
            finally{pin.Free();}
            bool keyFocus=(draw.state&0x10)!=0 && (draw.state&0x200)==0
                && (SendMessageW(window,0x129,IntPtr.Zero,IntPtr.Zero).ToInt64()&1)==0; // keyboard focus only
            bool bold=item.Id==1;
            IntPtr font=keyFocus?(bold?hKeyBold:hKey):(bold?hBold:hBody);
            IntPtr old=font==IntPtr.Zero?IntPtr.Zero:SelectObject(draw.dc,font);
            try
            {
                SetBkMode(draw.dc,1); SetTextColor(draw.dc,RGB(hot?ButtonSkin.HoverInk:ButtonSkin.Ink));
                if(choice)rc.left+=(int)Math.Round(31*dpi/96.0);
                DrawTextW(draw.dc,item.Caption,-1,ref rc,(uint)((choice?0:1)|4|32|0x800));
            }
            finally {if(old!=IntPtr.Zero)SelectObject(draw.dc,old);}
        }

        private IntPtr Handle(IntPtr window,uint msg,IntPtr w,IntPtr l)
        {
            if(msg==0x110)
            {
                ApplyFonts(window);
                RefreshHover(window);
                // Window-owned WM_TIMER: no subclass, hooks, worker thread or callback after dialog destruction.
                hoverTimer=SetTimer(window,(UIntPtr)HoverTick,40,IntPtr.Zero);
                SendMessageW(window,0x127,(IntPtr)0x10001,IntPtr.Zero); // hide initial focus underline
                if(page==Page.Settings) {
                    IntPtr combo=GetDlgItem(window,Year);
                    foreach(DxfFormat f in formats)SendText(combo,0x143,IntPtr.Zero,f.Label);
                    SendMessageW(combo,0x14e,(IntPtr)year,IntPtr.Zero);
                    SetWindowTextW(GetDlgItem(window,Name),name);
                    UpdateMode(window);
                    SetFocus(GetDlgItem(window,Name));
                    SendMessageW(GetDlgItem(window,Name),0xb1,IntPtr.Zero,(IntPtr)(-1));
                    return IntPtr.Zero;
                }
                if(report!=null) {
                    IntPtr edit=GetDlgItem(window,BodyText);
                    SendMessageW(edit,0xc5,(IntPtr)0x7ffffffe,IntPtr.Zero);
                    SetWindowTextW(edit,report.Replace("\r\n","\n").Replace("\n","\r\n"));
                }
                if(page==Page.Confirm)SendMessageW(window,0x401,(IntPtr)2,IntPtr.Zero); // Enter defaults to Back.
                SetFocus(GetDlgItem(window,page==Page.Confirm?2:1));return IntPtr.Zero;
            }
            if(msg==0x113 && hoverTimer!=UIntPtr.Zero && w.ToInt64()==(long)HoverTick)
            {RefreshHover(window);return (IntPtr)1;}
            if(msg==0x20 || msg==0x200 || msg==0x4e)RefreshHover(window); // cursor, mouse move or hot-item notification
            if(msg==0x02) // WM_DESTROY: stop hover tracking before returning control to NX.
            {
                if(hoverTimer!=UIntPtr.Zero)KillTimer(window,hoverTimer);
                hoverTimer=UIntPtr.Zero; hovered=IntPtr.Zero; return IntPtr.Zero;
            }
            if(msg==0x2e0) // let the per-monitor dialog manager resize the template and controls first.
            {PostMessageW(window,ApplyDpi,IntPtr.Zero,IntPtr.Zero);return IntPtr.Zero;}
            if(msg==ApplyDpi){ApplyFonts(window);RefreshHover(window);return (IntPtr)1;}
            if(msg==0x138 || msg==0x136 || msg==0x133) // static, dialog, edit
            {
                int id=msg==0x136 ? 0 : GetDlgCtrlID(l);
                int bg=(id==BodyText||id==Name||msg==0x133)?White:Bg;
                SetBkColor(w,RGB(bg)); SetTextColor(w,RGB(id==Badge?Accent:id==Sub||id==Hint||id==65?Muted:Ink));
                return Brush(bg);
            }
            if(msg==0x2b) // WM_DRAWITEM
            {
                DrawItem draw=(DrawItem)Marshal.PtrToStructure(l,typeof(DrawItem));
                Item item=items.Find(delegate(Item a){return a.Id==draw.id && a.Class==Push;});
                if(item==null)return IntPtr.Zero;
                PaintButton(window,item,draw);
                return (IntPtr)1;
            }
            if(msg==0x10) {EndDialog(window,(IntPtr)2);return (IntPtr)1;}
            if(msg==0x111) {
                int param=unchecked((int)w.ToInt64()),id=param&0xffff, notification=(param>>16)&0xffff;
                if(notification!=0)return IntPtr.Zero;
                if(page==Page.Settings && id>=10&&id<=12) {
                    mode=id==10?ExportMode.VisibleEdges:id==11?ExportMode.OuterContour:ExportMode.SelectedCurves;
                    UpdateMode(window);return (IntPtr)1;
                }
                if(page==Page.Report && id==4) {
                    IntPtr edit=GetDlgItem(window,BodyText);
                    SetFocus(edit); SendMessageW(edit,0xb1,IntPtr.Zero,(IntPtr)(-1));SendMessageW(edit,0x301,IntPtr.Zero,IntPtr.Zero);
                    return (IntPtr)1;
                }
                if(id>=1 && id<=3) {
                    if(page==Page.Settings && id!=2) {
                        IntPtr edit=GetDlgItem(window,Name); var b=new StringBuilder(GetWindowTextLengthW(edit)+1);
                        GetWindowTextW(edit,b,b.Capacity);name=b.ToString();
                        year=SendMessageW(GetDlgItem(window,Year),0x147,IntPtr.Zero,IntPtr.Zero).ToInt32();
                        if(year<0||year>=formats.Count)throw new InvalidOperationException("Выберите редакцию DXF.");
                    }
                    EndDialog(window,(IntPtr)id);return (IntPtr)1;
                }
            }
            return IntPtr.Zero;
        }
        private int ModeId(){return mode==ExportMode.OuterContour?11:mode==ExportMode.SelectedCurves?12:10;}
        private void UpdateMode(IntPtr window)
        {
            SetWindowTextW(GetDlgItem(window,65),ModeHint(mode));
            foreach(Item a in items)if(a.Id>=10&&a.Id<=12)InvalidateRect(GetDlgItem(window,a.Id),IntPtr.Zero,true);
        }
        private static void W(BinaryWriter w,string s){w.Write(Encoding.Unicode.GetBytes(s));w.Write((ushort)0);}
        private byte[] Template()
        {
            using(MemoryStream stream=new MemoryStream())
            using(BinaryWriter w=new BinaryWriter(stream,Encoding.Unicode)){
                w.Write(0x80c808c0u);w.Write(0u);w.Write((ushort)items.Count);
                w.Write((short)0);w.Write((short)0);w.Write(width);w.Write(height);
                w.Write((ushort)0);w.Write((ushort)0);W(w,caption);w.Write((ushort)9);W(w,"Segoe UI");
                foreach(Item a in items) {
                    while((stream.Position&3)!=0)w.Write((byte)0);
                    w.Write(a.Style);w.Write(a.Ex);w.Write(a.X);w.Write(a.Y);w.Write(a.W);w.Write(a.H);
                    w.Write(a.Id);w.Write((ushort)0xffff);w.Write(a.Class);W(w,a.Caption);w.Write((ushort)0);
                }
                return stream.ToArray();
            }
        }
        [StructLayout(LayoutKind.Sequential)] private struct Rect {internal int left,top,right,bottom;}
        [StructLayout(LayoutKind.Sequential)] private struct PixelPoint {internal int X,Y;}
        [StructLayout(LayoutKind.Sequential)] private struct BitmapHeader
        {
            internal uint Size; internal int Width,Height; internal ushort Planes,Bits;
            internal uint Compression,ImageBytes; internal int Xppm,Yppm; internal uint Colors,ImportantColors;
        }
        [DllImport("gdi32.dll",ExactSpelling=true)] private static extern int SetDIBitsToDevice(IntPtr dc,int x,int y,uint w,uint h,
            int srcX,int srcY,uint first,uint lines,IntPtr bits,ref BitmapHeader info,uint usage);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern bool GetCursorPos(out PixelPoint point);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern IntPtr WindowFromPoint(PixelPoint point);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern UIntPtr SetTimer(IntPtr window,UIntPtr id,uint interval,IntPtr proc);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern bool KillTimer(IntPtr window,UIntPtr id);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern bool PostMessageW(IntPtr window,uint msg,IntPtr w,IntPtr l);
        [DllImport("user32.dll",ExactSpelling=true)] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
        [StructLayout(LayoutKind.Sequential)] private struct DrawItem {internal uint type,id,index,action,state;internal IntPtr hwnd,dc;internal Rect rect;internal UIntPtr data;}
        [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr DialogBoxIndirectParamW(IntPtr module,IntPtr data,IntPtr owner,DialogProc cb,IntPtr arg);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool EndDialog(IntPtr hwnd,IntPtr result);
        [DllImport("user32.dll")]private static extern uint GetDpiForWindow(IntPtr hwnd);
        [DllImport("user32.dll")]private static extern IntPtr SetFocus(IntPtr hwnd);
        [DllImport("user32.dll")]private static extern int GetDlgCtrlID(IntPtr hwnd);
        [DllImport("user32.dll")]private static extern IntPtr GetDlgItem(IntPtr hwnd,int id);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr SendMessageW(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
        [DllImport("user32.dll",EntryPoint="SendMessageW",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern IntPtr SendText(IntPtr hwnd,uint msg,IntPtr w,string l);
        [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern bool SetWindowTextW(IntPtr hwnd,string s);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern int GetWindowTextLengthW(IntPtr hwnd);
        [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern int GetWindowTextW(IntPtr hwnd,StringBuilder s,int max);
        [DllImport("user32.dll")]private static extern bool InvalidateRect(IntPtr hwnd,IntPtr rect,bool erase);
        [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern int DrawTextW(IntPtr dc,string s,int count,ref Rect r,uint flags);
        [DllImport("user32.dll")]private static extern int FillRect(IntPtr dc,ref Rect rect,IntPtr brush);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern IntPtr GetStockObject(int index);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern uint SetDCBrushColor(IntPtr dc,uint color);
        [DllImport("gdi32.dll")]private static extern IntPtr CreateSolidBrush(uint rgb);
        [DllImport("gdi32.dll")]private static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")]private static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
        [DllImport("gdi32.dll")]private static extern uint SetTextColor(IntPtr dc,uint rgb);
        [DllImport("gdi32.dll")]private static extern uint SetBkColor(IntPtr dc,uint rgb);
        [DllImport("gdi32.dll")]private static extern int SetBkMode(IntPtr dc,int mode);
        [DllImport("gdi32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern IntPtr CreateFontW(int h,int w,int esc,int orient,int weight,uint italic,uint underline,uint strike,uint charset,uint prec,uint clip,uint quality,uint pitch,string face);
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
