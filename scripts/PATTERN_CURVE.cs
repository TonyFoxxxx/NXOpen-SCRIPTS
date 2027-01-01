// PATTERN_CURVE — добавление кривых и создание массива границ CAM.
// SCRIPT_VERSION: V1.16
// Рабочее имя: PATTERN_CURVE.cs. Siemens NX / Designcenter, Windows x64.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Path = System.IO.Path;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using NXOpen;
using NXOpen.CAM;
using NXOpen.UF;
using NXOpen.Utilities;
using Operation = NXOpen.CAM.Operation;
using V = PatternChains.V;
using ToolSide = NXOpen.CAM.BoundarySet.ToolSideTypes;

public class PATTERN_CURVE
{
    private const string SCRIPT_VERSION = "V1.16";
    internal static readonly string Title = "PATTERN_CURVE — " + SCRIPT_VERSION + " — " +
        Encoding.UTF8.GetString(Convert.FromBase64String("YnkgQFRvbnlfRm94eHggKFRHKQ=="));

    public static void Main(string[] args)
    {
        try
        {
            var session = Session.GetSession();
            if (session.IsBatch) { session.ListingWindow.Open(); session.ListingWindow.WriteLine(Title + Environment.NewLine + "Запустите журнал в окне NX Manufacturing."); return; }
            ShowWorkflow(UFSession.GetUFSession().Ui.GetDefaultParent(),args);
        }
        catch (Exception error)
        {
            string message = ErrorDetails(error);
            Session.GetSession().ListingWindow.Open();
            Session.GetSession().ListingWindow.WriteLine(Title + Environment.NewLine + message);
            UFSession.GetUFSession().Ui.DisplayMessage(Title + Environment.NewLine + error.Message, 1);
        }
    }

    private sealed class RunReport
    {
        internal readonly string Text, Summary;
        internal readonly bool Success;
        internal readonly string Heading;
        internal RunReport(string text, string summary, bool success, bool direct=false) {
            Text=text; Summary=summary; Success=success;
            Heading=direct ? (success ? "Границы обработаны" : "Не удалось добавить границы")
                           : (success ? "Массив обработан" : "Не удалось добавить массив");
        }
    }

    private static void ShowWorkflow(IntPtr owner,string[] args)
    {
        var flow=new Workflow("menu");
        if(args!=null)foreach(string arg in args){
            if(arg=="--boundaries"||arg=="--curves"){try{flow.Enter(arg.Substring(2));}catch(Exception e){flow.Page="menu";flow.Notice=e.Message;}break;}
        }
        using(var browser=new BrowserSession()){
            new Panel(flow,browser).Show(owner);
            if(flow.Result!=null)new Panel(new Workflow("report",flow.Result),browser).Show(owner);
        }
    }

    internal static string ErrorDetails(Exception error)
    {
        NXException nx = error as NXException;
        return (nx == null ? "" : "Код NX: " + nx.ErrorCode + Environment.NewLine) + error.ToString();
    }

    public static int GetUnloadOption(string arg) { return (int)Session.LibraryUnloadOption.AtTermination; }

    private sealed class Workflow
    {
        internal string Page;
        internal RunReport Result;
        internal string Notice="";
        private readonly Dictionary<string,PatternJob> jobs=new Dictionary<string,PatternJob>();
        private PatternJob job;
        private AssignedCatalog catalog;
        private int sourceRevision;
        internal Workflow(string start,RunReport report=null){Page=start;Result=report;}
        internal void Enter(string mode)
        {
            if(mode!="curves"&&mode!="boundaries")throw new ArgumentException("Неизвестный раздел.");
            Page=mode;
            if(!jobs.TryGetValue(mode,out job)){
                job=new PatternJob();jobs.Add(mode,job);
            }else if(mode=="curves"&&job.Selected>=0)job.ChooseOperation(job.Selected);
            job.CheckPart();
            job.OperationNames();
            Refresh();
        }
        private void Refresh()
        {
            if(Page!="boundaries"||job.Selected<0)return;
            if(catalog!=null && catalog.OperationTag==job.SelectedOperation.Tag){
                try{catalog.CheckCurrent(job);return;}catch(InvalidOperationException){}
            }
            catalog=AssignedCatalog.Read(job);++sourceRevision;
        }
        internal void Action(string action,string data)
        {
            Notice="";
            if(action=="home"){Page="menu";return;}
            if(action=="enter"){Enter(data);return;}
            if(Page!="curves"&&Page!="boundaries"||job==null)throw new InvalidOperationException("Выберите раздел.");
            job.CheckPart();
            if(action=="operation"){
                int index=Number(data);catalog=null;job.ChooseOperation(index);Refresh();return;
            }
            if(action=="curves"&&Page=="curves"){job.Note="";job.PickCurves();Notice=job.Note;return;}
            if(action=="plane"&&Page=="curves"){job.PickPlane();return;}
            if(action=="auto-plane"&&Page=="curves"){job.Plane=null;return;}
            if(action=="point"){
                string[] args=data.Split(',');if(args.Length!=3)throw new ArgumentException("Параметры точки не распознаны.");
                int i=Number(args[0]);if(i<0||i>2)throw new ArgumentOutOfRangeException("index");
                if(job.PickPoint(i)&&i==0){
                    if(args[1]=="1"&&!job.Points[1].HasValue&&!job.PickPoint(1))return;
                    if(args[2]=="1"&&!job.Points[2].HasValue)job.PickPoint(2);
                }
                return;
            }
            bool replaceCurves=action=="replace" && Page=="curves";
            if(action!="apply" && !replaceCurves)throw new ArgumentException("Неизвестное действие.");
            bool direct=false;
            job.Report="";job.Stage="Проверка параметров";
            try{
                string[] a=data.Split(';');if(a.Length!=8&&a.Length!=9)throw new ArgumentException("Неверные параметры добавления границ.");
                int nx=Number(a[0]),ny=Number(a[1]);bool auto=Bit(a[2]);bool[] dest={Bit(a[3]),Bit(a[4])};
                direct=Page=="curves" && nx==1 && ny==1;
                if(job.Selected<0)throw new InvalidOperationException("Выберите CAM-операцию.");
                ToolSide? partSide,blankSide;
                int[] modes={BoundarySides.Parse(a[5],out partSide),BoundarySides.Parse(a[6],out blankSide)};
                double? stock=a.Length==9?(double?)MemberStock.Parse(a[8]):null;
                if(Page=="curves"){
                    if(modes[0]<0||modes[1]<0)throw new ArgumentException("Укажите ON или TANTO для границ.");
                    PatternEngine.Apply(job,nx,ny,dest[0],dest[1],modes[0]==1,modes[1]==1,replaceCurves,stock,partSide,blankSide);
                }else{
                    if(catalog==null)throw new InvalidOperationException("Исходные границы операции не загружены.");
                    int[] ids=a[7].Length==0?new int[0]:Array.ConvertAll(a[7].Split(','),Number);
                    AssignedPattern.Apply(job,catalog,ids,nx,ny,auto,dest,modes,stock,partSide,blankSide);
                }
                Result=new RunReport(job.Report,job.Note,true,direct);
            }catch(Exception ex){
                Result=new RunReport((String.IsNullOrEmpty(job.Report)?Title+"\r\nЭтап: "+job.Stage+"\r\n"+ErrorDetails(ex):job.Report),ex.Message,false,direct);
            }
        }
        private static int Number(string s){int n;if(!Int32.TryParse(s,NumberStyles.None,CultureInfo.InvariantCulture,out n))throw new ArgumentException("Ожидалось целое неотрицательное число.");return n;}
        private static bool Bit(string s){if(s=="1")return true;if(s=="0")return false;throw new ArgumentException("Неверное состояние флажка.");}
        internal string State()
        {
            var b=new StringBuilder("{\"page\":").Append(J(Page)).Append(",\"notice\":").Append(J(Notice));
            if(Page=="report"){
                b.Append(",\"heading\":").Append(J(Result.Heading)).Append(",\"summary\":").Append(J(Result.Summary)).Append(",\"text\":").Append(J(Result.Text));
            }else if((Page=="curves"||Page=="boundaries")&&job!=null){
                b.Append(",\"operations\":[");
                var names=job.OperationNames();for(int i=0;i<names.Count;i++){if(i>0)b.Append(',');b.Append(J(names[i]));}
                b.Append("],\"selected\":").Append(job.Selected).Append(",\"rev\":").Append(Page=="boundaries"?sourceRevision:0).Append(",\"roles\":[").Append(job.HasPart?"true":"false").Append(',').Append(job.HasBlank?"true":"false").Append(']');
                if(job.Selected>=0&&job.HasPart&&job.SelectedOperation is PlanarMilling)
                b.Append(",\"stockUnit\":").Append(J(MemberStock.Unit(job.Part)));
            if(Page=="curves")b.Append(",\"existing\":[").Append(Count(job.PartCount)).Append(',').Append(Count(job.BlankCount)).Append(']');
                b.Append(",\"geometry\":").Append(job.Sources.Count).Append(",\"plane\":").Append(J(job.Plane==null?"":job.Plane.Description)).Append(",\"points\":[");
                for(int i=0;i<3;i++){if(i>0)b.Append(',');var p=job.Points[i];if(p.HasValue)b.Append('[').Append(F(p.Value.X)).Append(',').Append(F(p.Value.Y)).Append(',').Append(F(p.Value.Z)).Append(']');else b.Append("null");}
                b.Append("],\"rows\":[");
                if(Page=="boundaries"&&catalog!=null)foreach(var row in catalog.Rows){
                    if(row.Id>0)b.Append(',');b.Append("{\"id\":").Append(row.Id).Append(",\"ordinal\":").Append(row.Ordinal).Append(",\"role\":").Append(row.Role).Append(",\"label\":").Append(J(row.Label))
                       .Append(",\"count\":").Append(row.Raw.Tags.Length).Append(",\"closed\":").Append(row.Closed?"true":"false")
                       .Append(",\"mode\":").Append(J(row.Mode)).Append(",\"problem\":").Append(J(row.Problem)).Append('}');
                }
                b.Append(']');
                if(String.IsNullOrEmpty(Notice)&&!String.IsNullOrEmpty(job.Note))b.Append(",\"info\":").Append(J(job.Note));
            }
            return b.Append('}').ToString();
        }
        private static string Count(int? n){return n.HasValue?n.Value.ToString(CultureInfo.InvariantCulture):"null";}
        private static string F(double n){return n.ToString("R",CultureInfo.InvariantCulture);}
    }

    internal static string J(string text)
    {
        var b=new StringBuilder("\"");
        foreach(char c in text??""){
            if(c=='"'||c=='\\')b.Append('\\').Append(c);
            else if(c<' '||c=='\u2028'||c=='\u2029'||c=='<')b.Append("\\u").Append(((int)c).ToString("x4",CultureInfo.InvariantCulture));
            else b.Append(c);
        }
        return b.Append('"').ToString();
    }

    private sealed class BrowserSession : IDisposable
    {
        internal IntPtr Environment;
        internal void Remember(IntPtr value) { if(Environment==IntPtr.Zero){Marshal.AddRef(value);Environment=value;} }
        public void Dispose(){if(Environment!=IntPtr.Zero){Marshal.Release(Environment);Environment=IntPtr.Zero;}}
    }
    private sealed class Panel
    {
        private const uint ReadyFrame=0x8051, Wake=0x8052, Drag=0x8053, StartBrowser=0x8054;
        private const string LocalPage="https://pattern-curve.nx.invalid/panel";
        private readonly string nonce=Guid.NewGuid().ToString("N");
        private readonly Workflow flow;
        private readonly BrowserSession browser;
        private readonly Frame frame=new Frame();
        private readonly List<Hook> hooks=new List<Hook>();
        private readonly Queue<string[]> requests=new Queue<string[]>();
        private IntPtr window,ownerWindow,container,environment,controller,web;
        private DialogProc handler;
        private WebCallbacks callbacks;
        private string stage="создание окна", sizePage;
        private Exception problem;
        private int wantedW,wantedH,dpi=96;
        private bool closing,done,ready,presented,blockedOwner,placing,manualSize,hasPosition,controllerRequested,inAction;
        private Rect position,dragStart;
        internal Panel(Workflow form,BrowserSession session){flow=form;browser=session;}
        internal void Show(IntPtr owner)
        {
            using(new DpiContext())
            {
                int hr=CoInitializeEx(IntPtr.Zero,2);
                Check(hr);
                try{
                    ownerWindow=owner;handler=Handle;
                    ConfigureSize(flow.Page);
                    if(owner!=IntPtr.Zero){uint actual=GetDpiForWindow(owner);if(actual>0)dpi=(int)actual;}
                    callbacks=new WebCallbacks(GotEnvironment,GotController,
                        delegate(IntPtr a){if(ReadString(a,3)!=LocalPage)Check(Method<IntOp>(a,8)(a,1));},
                        delegate(IntPtr a){Check(Method<IntOp>(a,6)(a,1));},
                        delegate(IntPtr a){Failed(new InvalidOperationException("Процесс WebView2 завершился."));},Message,Resource,Failed);
                    using(var ms=new MemoryStream())using(var wr=new BinaryWriter(ms,Encoding.Unicode)){
                        wr.Write(0x82040840u);wr.Write(0u);wr.Write((ushort)0);wr.Write((short)0);wr.Write((short)0);wr.Write((short)280);wr.Write((short)145);
                        wr.Write((ushort)0);wr.Write((ushort)0);W(wr,(flow.Page=="report"?"Отчёт · ":"")+Title);wr.Write((ushort)9);W(wr,"Segoe UI");
                        var pin=GCHandle.Alloc(ms.ToArray(),GCHandleType.Pinned);
                        try{if(CreateDialogIndirectParamW(IntPtr.Zero,pin.AddrOfPinnedObject(),owner,handler,IntPtr.Zero)==IntPtr.Zero)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());}
                        finally{pin.Free();}
                    }
                    Frame.UseCustomOutline(window);
                    BlockOwner();
                    if(flow.Page=="menu"&&String.IsNullOrEmpty(flow.Notice)&&WarmView.Choice()>=0)OpenQuickMenu();
                    else{
                        var bounds=Bounds(false,new Rect());placing=true;
                        try{SetWindowPos(window,IntPtr.Zero,GetSystemMetrics(76)-bounds.W-64,bounds.top,bounds.W,bounds.H,0x14);ShowWindow(window,4);}
                        finally{placing=false;}
                    }
                    SetTimer(window,(UIntPtr)23,45000,IntPtr.Zero);
                    PostMessageW(window,StartBrowser,IntPtr.Zero,IntPtr.Zero);
                    // NX selectors and CAM edits run on the journal's STA outside COM and HWND callbacks.
                    while(!done&&!closing){
                        // Recover outside event callbacks, before any WebView command can run.
                        if(problem!=null){
                            if(!reused||ready)break;
                            reused=false;
                            ReleaseBrowser();
                            browser.Dispose();
                            problem=null;
                            SetTimer(window,(UIntPtr)23,45000,IntPtr.Zero);
                            StartCold();
                            continue;
                        }
                        if(requests.Count!=0){Dispatch(requests.Dequeue());continue;}
                        Msg m;int code=GetMessageW(out m,IntPtr.Zero,0,0);
                        if(code<0)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                        if(code==0){PostQuitMessage(m.wParam.ToInt32());break;}
                        if(MenuKey(ref m))continue;
                        TranslateMessage(ref m);DispatchMessageW(ref m);
                    }
                    if(problem!=null)throw new InvalidOperationException("Интерфейс WebView2, этап «"+stage+"». "+problem.Message,problem);
                }finally{
                    closing=true;
                    try{Park();Shutdown();frame.Dispose();if(window!=IntPtr.Zero&&IsWindow(window))DestroyWindow(window);}
                    finally{ReleaseOwner();GC.KeepAlive(callbacks);GC.KeepAlive(handler);if(!parked)CoUninitialize();}
                }
            }
        }
        // The first frame is a working Win32 menu. WebView2 is created on the same STA
        // after that paint. No NX object survives this invocation.
        private const uint SwitchPage=0x8055;
        private QuickMenu quick;
        private void OpenQuickMenu()
        {
            quick=new QuickMenu();
            Present();
            SetFocus(window);
            InvalidateRect(window,IntPtr.Zero,false);
            UpdateWindow(window);
        }
        private void Choose(int button)
        {
            if(quick==null||closing||done||inAction)return;
            if(button==3){done=true;PostMessageW(window,Wake,IntPtr.Zero,IntPtr.Zero);return;}
            if(button==4&&quick.Selected==0){
                quick.Selected=4;quick.Prepared=true;openPreferences=true;SendFirstPage();return;
            }
            if(button<1||button>2||quick.Selected!=0)return;
            quick.Selected=button;
            InvalidateRect(window,IntPtr.Zero,false);
            UpdateWindow(window);
            // Use the normal workflow outside both the window procedure and COM callbacks.
            requests.Enqueue(new[]{"enter",button==1?"curves":"boundaries"});
            PostMessageW(window,Wake,IntPtr.Zero,IntPtr.Zero);
        }
        private void SendFirstPage()
        {
            if(!ready||quick==null||!quick.Prepared||quick.Sent||done||closing)return;
            quick.Sent=true;
            stage="открытие раздела";
            SetTimer(window,(UIntPtr)23,45000,IntPtr.Zero);
            Send(flow.State());
        }
        private void SwitchToWeb()
        {
            if(quick==null||!quick.Sent||!ready||closing||done)return;
            KillTimer(window,(UIntPtr)23);
            quick=null;
            if(openPreferences){openPreferences=false;Send("{\"wvOpen\":true}");}
            ResizePage();
            SizeWeb();
            if(controller!=IntPtr.Zero)Check(Method<IntOp>(controller,12)(controller,0));
        }
        private void ResizePage()
        {
            if(sizePage==flow.Page)return;
            ConfigureSize(flow.Page);
            Rect b;
            if(presented&&GetWindowRect(window,out b)){
                position=Bounds(true,b);
                SetWindowPos(window,IntPtr.Zero,position.left,position.top,position.W,position.H,0x14);
            }
        }
        private bool MenuKey(ref Msg m)
        {
            if(quick==null||m.message!=0x100||(m.hwnd!=window&&!IsChild(window,m.hwnd)))return false;
            int key=m.wParam.ToInt32();
            if(key==27){Choose(3);return true;}
            if(key==13||key==32){
                if((m.lParam.ToInt64()&0x40000000)==0)Choose(quick.Focus==0?1:quick.Focus);
                return true;
            }
            if(key!=9&&key!=38&&key!=40)return false;
            bool back=key==38||(key==9&&GetKeyState(16)<0);
            int n=quick.Selected==0?4:1;
            quick.Focus=n==1?3:quick.Focus==0?(back?n:1):1+(quick.Focus-1+(back?n-1:1))%n;
            InvalidateRect(window,IntPtr.Zero,false);
            return true;
        }
        private bool MenuMessage(uint msg,IntPtr w,IntPtr l)
        {
            if(msg==0x14)return true; // erase together with the double-buffered paint
            if(msg==5){InvalidateRect(window,IntPtr.Zero,false);return false;}
            if(msg==15){
                PaintData data;
                IntPtr dc=BeginPaint(window,out data);
                try{
                    Rect r;
                    if(dc!=IntPtr.Zero&&GetClientRect(window,out r)&&r.W>0&&r.H>0)
                        quick.Paint(dc,r.W,r.H,dpi);
                }finally{EndPaint(window,ref data);}
                return true;
            }
            if(msg==0x2a3||msg==0x215){
                if(msg==0x215)quick.Down=0;
                quick.Hot=0;InvalidateRect(window,IntPtr.Zero,false);return true;
            }
            if(msg!=0x200&&msg!=0x201&&msg!=0x202&&msg!=0x203&&msg!=0x20)return false;
            PixelPoint p;
            if(msg==0x20){
                if(!GetCursorPos(out p)||!ScreenToClient(window,ref p))return false;
            }else{p.X=(short)l.ToInt64();p.Y=(short)(l.ToInt64()>>16);}
            int hit=quick.Hit(p.X,p.Y);
            if(msg==0x20){
                int id=hit>0?32649:hit==-1||hit==-2?32644:hit==-3||hit==-6?32645:
                    hit==-4||hit==-8?32642:hit==-5||hit==-7?32643:32512;
                SetCursor(LoadCursorW(IntPtr.Zero,(IntPtr)id));return true;
            }
            if(msg==0x200){
                if(quick.Hot!=hit){
                    quick.Hot=hit;
                    var track=new MouseTrack{size=(uint)Marshal.SizeOf(typeof(MouseTrack)),flags=2,hwnd=window};
                    TrackMouseEvent(ref track);InvalidateRect(window,IntPtr.Zero,false);
                }
                return true;
            }
            if(msg==0x202){
                int before=quick.Down;quick.Down=0;
                if(before!=0){ReleaseCapture();if(hit==before)Choose(hit);}
                return true;
            }
            if(hit>0){
                quick.Focus=0;quick.Down=hit;
                SetCapture(window);InvalidateRect(window,IntPtr.Zero,false);
            }else if(hit<0||p.Y<quick.Bar){
                PostMessageW(window,Drag,(IntPtr)(-hit),IntPtr.Zero);
            }
            return true;
        }
        [StructLayout(LayoutKind.Sequential)]private struct PaintData{
            internal IntPtr hdc;internal int erase;internal Rect rect;internal int restore,update;
            internal long reserved0,reserved1,reserved2,reserved3;
        }
        [StructLayout(LayoutKind.Sequential)]private struct MouseTrack{
            internal uint size,flags;internal IntPtr hwnd;internal uint time;
        }
        private const string U32="user32.dll",G32="gdi32.dll";
        [DllImport(U32)]private static extern IntPtr BeginPaint(IntPtr h,out PaintData data);
        [DllImport(U32)]private static extern bool EndPaint(IntPtr h,ref PaintData data);
        [DllImport(U32)]private static extern bool InvalidateRect(IntPtr h,IntPtr r,bool erase);
        [DllImport(U32)]private static extern bool UpdateWindow(IntPtr h);
        [DllImport(U32)]private static extern bool IsChild(IntPtr h,IntPtr child);
        [DllImport(U32)]private static extern IntPtr SetFocus(IntPtr h);
        [DllImport(U32)]private static extern short GetKeyState(int key);
        [DllImport(U32)]private static extern IntPtr SetCapture(IntPtr h);
        [DllImport(U32)]private static extern bool TrackMouseEvent(ref MouseTrack track);
        [DllImport(U32)]private static extern bool ScreenToClient(IntPtr h,ref PixelPoint pt);
        [DllImport(U32,ExactSpelling=true)]private static extern IntPtr LoadCursorW(IntPtr h,IntPtr id);
        [DllImport(U32)]private static extern IntPtr SetCursor(IntPtr cursor);
        [DllImport(U32,ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern int DrawTextW(IntPtr dc,string str,int n,ref Rect r,uint flags);
        [DllImport(G32,ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern IntPtr CreateFontW(int height,int width,int esc,int angle,int weight,uint italic,uint under,uint strike,uint charset,uint output,uint clip,uint quality,uint pitch,string face);
        [DllImport(G32)]private static extern uint SetTextColor(IntPtr dc,uint colour);
        [DllImport(G32)]private static extern int SetBkMode(IntPtr dc,int mode);
        [DllImport(G32)]private static extern bool BitBlt(IntPtr dc,int x,int y,int w,int h,IntPtr src,int sx,int sy,int how);

        private sealed class QuickMenu
        {
            internal int Hot,Down,Focus,Selected,Bar;
            internal bool Prepared,Sent;
            private int width,height,density;
            private readonly Rect[] buttons=new Rect[4];
            private int D(int v){return Px(v,density);}
            internal int Hit(int x,int y)
            {
                if(x<0||x>=width||y<0||y>=height)return 0;
                int edge=D(5),corner=D(15);
                if(y<edge||y<corner&&(x<edge||x>=width-edge))
                    return x<corner?-4:x>=width-corner?-5:-3;
                if(y>=height-edge||y>=height-corner&&(x<edge||x>=width-edge))
                    return x<corner?-7:x>=width-corner?-8:-6;
                if(x<edge||x>=width-edge)return x<edge?-1:-2;
                for(int i=0;i<buttons.Length;i++){
                    Rect b=buttons[i];
                    if(x>=b.left&&x<b.right&&y>=b.top&&y<b.bottom)
                        return Selected==0||i==2?i+1:0;
                }
                return 0;
            }
            private static Rect Box(int x,int y,int w,int h){return new Rect{left=x,top=y,right=x+w,bottom=y+h};}
            private static uint Bgr(int c){return (uint)((c&255)<<16|(c&0xff00)|(c>>16&255));}
            private void Text(IntPtr dc,Rect r,string label,int size,int weight,int color,bool center)
            {
                if(r.W<=0||r.H<=0)return;
                IntPtr font=CreateFontW(-D(size),0,0,0,weight,0,0,0,1,0,0,5,0,weight>=600?"Segoe UI Semibold":"Segoe UI");
                IntPtr prior=SelectObject(dc,font);
                try{
                    SetTextColor(dc,Bgr(color));
                    DrawTextW(dc,label,-1,ref r,0x8824u|(center?1u:0u));
                }finally{SelectObject(dc,prior);DeleteObject(font);}
            }
            // The bitmap contains only the short-lived launcher. Text is drawn at monitor DPI.
            private int[] pixels;
            private void Dot(int x,int y,int color,double coverage)
            {
                if(coverage<=0||x<0||y<0||x>=width||y>=height)return;
                int i=y*width+x;
                if(coverage>=1){pixels[i]=color;return;}
                int a=(int)(coverage*256),b=256-a,old=pixels[i];
                pixels[i]=(int)((((uint)(old&0xff00ff)*(uint)b+(uint)(color&0xff00ff)*(uint)a)>>8)&0xff00ff)
                    |(((old&0xff00)*b+(color&0xff00)*a)>>8&0xff00);
            }
            private void Fill(Rect r,int rad,int color)
            {
                if(r.H<1||r.W<1)return;
                rad=Math.Min(rad,Math.Min(r.W,r.H)/2);
                for(int y=Math.Max(0,r.top);y<Math.Min(height,r.bottom);y++){
                    double dy=rad-Math.Min(y-r.top+.5,r.bottom-y-.5);
                    double inset=dy>0?rad-Math.Sqrt(rad*rad-dy*dy):0;
                    int k=(int)inset,l=r.left+k,h=r.right-k;
                    if(inset>k){Dot(l++,y,color,1-inset+k);Dot(--h,y,color,1-inset+k);}
                    int start=y*width+Math.Max(0,l),end=y*width+Math.Min(width,h);
                    for(int i=start;i<end;i++)pixels[i]=color;
                }
            }
            private void Card(Rect r,int rad,int fill,int edge,int line)
            {
                Fill(r,rad,edge);
                Fill(Box(r.left+line,r.top+line,r.W-2*line,r.H-2*line),Math.Max(0,rad-line),fill);
            }
            private void Stroke(int x,int y,double size,int color,double pen,params double[] points)
            {
                double scale=size/24.0;
                for(int i=2;i<points.Length;i+=2){
                    double a=x+scale*points[i-2],b=y+scale*points[i-1],c=x+scale*points[i],d=y+scale*points[i+1];
                    double u=c-a,v=d-b,len=u*u+v*v;
                    if(len==0)continue;
                    double radius=pen*scale*.5+.5;
                    for(int py=(int)(Math.Min(b,d)-radius);py<=Math.Max(b,d)+radius;py++)
                        for(int px=(int)(Math.Min(a,c)-radius);px<=Math.Max(a,c)+radius;px++){
                            double dx=px+.5-a,dy=py+.5-b,t=Math.Max(0,Math.Min(1,(u*dx+v*dy)/len));
                            dx-=t*u;dy-=t*v;Dot(px,py,color,radius-Math.Sqrt(dx*dx+dy*dy));
                        }
                }
            }
            private void Layers(int x,int y,int size,int color)
            {
                Stroke(x,y,size,color,1.6,3,9,12,4,21,9,12,14,3,9);
                Stroke(x,y,size,color,1.6,3,13.5,12,18.5,21,13.5);
            }
            private const int Ink=0x282632,Soft=0x605d6d,Accent=0x5d4479,Line=0xdfdce5;
            private void Button(int n,Rect r,int radius)
            {
                buttons[n-1]=r;
                bool hot=Hot==n||Selected==n,focused=Focus==n;
                Card(r,radius,hot?(Down==n?0xe1d4f0:0xf1ebf8):0xffffff,
                    focused?0x70548d:hot?0xb8a2d0:Line,D(focused?2:1));
            }
            internal void Paint(IntPtr dest,int w,int h,int dpi)
            {
                width=w;height=h;density=dpi;
                bool slim=w<D(452),low=h<D(279),tight=w<D(398);
                Bar=D(slim||low?52:63);
                int pad=D(slim?13:21),gap=D(low?5:7),row=D(low?60:62),head=D(low?35:46);
                int y=Bar+Math.Max(D(3),(h-Bar-head-2*row-gap)/2);
                int badge=D(slim?29:34),cy=Bar/2,close=D(slim?29:33);
                int left=pad+D(1),name=left+badge+D(tight?5:slim?7:11),ver=name+D(slim?123:135);
                int bleft=w-left-close,vw=D(tight?39:47);
                BitmapHeader info=BitmapHeader.For(w,h);
                IntPtr bits,dc=CreateCompatibleDC(dest),image=CreateDIBSection(dest,ref info,0,out bits,IntPtr.Zero,0);
                IntPtr prior=IntPtr.Zero;
                try{
                    if(dc==IntPtr.Zero||image==IntPtr.Zero||bits==IntPtr.Zero)throw new InvalidOperationException("Не удалось отрисовать меню.");
                    prior=SelectObject(dc,image);
                    pixels=new int[checked(w*h)];
                    Fill(Box(0,0,w,h),0,0xf7f6fa);
                    Fill(Box(0,0,w,Bar),0,0xeae8ee);
                    Fill(Box(0,0,w,Bar-D(1)),0,0xfbfafd);
                    Card(Box(left,cy-badge/2,badge,badge),D(10),0xede9f4,0xdcd6e6,D(1));
                    Layers(left+(badge-D(21))/2,cy-D(11),D(21),0x5f506f);
                    Card(Box(ver,cy-D(12),vw,D(24)),D(6),0xeeedf3,0xe4e1ea,D(1));
                    int settings=bleft-close-D(7);
                    Button(4,Box(settings,cy-close/2,close,close),close/2);
                    int gx=settings+(close-D(18))/2,gy=cy-D(9);
                    for(int k=0;k<3;k++){
                        int s=k==0?10:k==1?15:9,a=6+k*6;
                        Stroke(gx,gy,D(18),Ink,1.7,4,a,s-2,a);
                        Stroke(gx,gy,D(18),Ink,1.7,s+2,a,20,a);
                        Stroke(gx,gy,D(18),Ink,1.6,s-2,a,s-1,a-2,s+1,a-2,s+2,a,s+1,a+2,s-1,a+2,s-2,a);
                    }
                    Button(3,Box(bleft,cy-close/2,close,close),close/2);
                    int cross=bleft+(close-D(16))/2;
                    Stroke(cross,cy-D(8),D(16),Ink,1.8,6,6,18,18);
                    Stroke(cross,cy-D(8),D(16),Ink,1.8,6,18,18,6);
                    for(int i=0;i<2;i++){
                        Rect r=Box(pad,y+head+i*(row+gap),w-2*pad,row);
                        Button(i+1,r,D(12));
                        int ix=pad+D(slim?10:13),iy=r.top+row/2-D(11),ic=Hot==i+1?Accent:0x5c5867;
                        if(i==1)Layers(ix,iy,D(21),ic);
                        else{
                            Stroke(ix,iy,D(21),ic,1.6,5,16,6,13,17,8,18,6);
                            Stroke(ix,iy,D(21),ic,1.6,3,16,7,16,7,20,3,20,3,16);
                            Stroke(ix,iy,D(21),ic,1.6,16,3,20,3,20,7,16,7,16,3);
                        }
                        Stroke(r.right-D(25),r.top+row/2-D(7),D(14),0x777382,1.6,9,6,15,12,9,18);
                    }
                    Marshal.Copy(pixels,0,bits,pixels.Length);
                    SetBkMode(dc,1);
                    string signature=Title.Substring(Title.LastIndexOf(" — ",StringComparison.Ordinal)+3);
                    Text(dc,Box(name,tight?cy-D(19):0,ver-name,tight?D(22):Bar),"PATTERN_CURVE",tight?13:slim?15:16,650,Ink,false);
                    Text(dc,Box(ver,0,vw,Bar),SCRIPT_VERSION,tight?11:12,500,0x777382,true);
                    int by=ver+vw+D(slim?7:11);
                    if(tight)Text(dc,Box(name,cy+D(1),ver-name,D(17)),signature,10,400,0x777382,false);
                    else Text(dc,Box(by,0,settings-by-D(4),Bar),signature,slim?11:12,400,0x777382,false);
                    Text(dc,Box(left,y-D(3),w-2*left,head),"Что добавить?",slim||low?24:29,650,Ink,false);
                    for(int i=0;i<2;i++){
                        Rect r=buttons[i];int tx=pad+D(slim?37:45),tw=r.right-tx-D(slim?23:30),mid=r.top+r.H/2;
                        Text(dc,Box(tx,mid-D(22),tw,D(23)),i==0?"Кривые с модели":"Границы из операции",slim?15:16,550,Hot==i+1?Accent:Ink,false);
                        string note=i==0?"Кривые и кромки по одной или массивом.":"Взять уже назначенные кривые из Part или Blank.";
                        if(w<D(430))note=i==0?"Добавить как есть или создать массив.":"Взять границы из Part или Blank.";
                        if(Selected==i+1)note="Открываю раздел…";
                        Text(dc,Box(tx,mid+D(1),tw,D(20)),note,slim?12:13,400,Selected==i+1?Accent:Soft,false);
                    }
                    BitBlt(dest,0,0,w,h,dc,0,0,0xcc0020);
                }finally{
                    pixels=null;
                    if(prior!=IntPtr.Zero)SelectObject(dc,prior);
                    if(image!=IntPtr.Zero)DeleteObject(image);
                    if(dc!=IntPtr.Zero)DeleteDC(dc);
                }
            }
        }

        private void Message(IntPtr args)
        {
            if(closing||done||inAction||ReadString(args,3)!=LocalPage)return;
            string t=ReadString(args,5);if(t==null||t.Length>4000000)return;
            string[] a=t.Split(new[]{'|'},3);
            if(a.Length!=3||a[0]!=nonce)return;
            string cmd=a[1];
            if(cmd=="ready"){if(!ready){ready=true;KillTimer(window,(UIntPtr)23);PostMessageW(window,ReadyFrame,IntPtr.Zero,IntPtr.Zero);
                if(flow.Page!="report")Send("{\"wv\":"+WarmView.Choice()+"}");}return;}
            if(!ready)return;
            if(quick!=null){
                if(cmd=="opened"&&quick.Sent)PostMessageW(window,SwitchPage,IntPtr.Zero,IntPtr.Zero);
                return;
            }
            if(cmd=="wv"&&flow.Page!="report"){
                Send("{\"wvResult\":"+(WarmView.Choose(a[2])?a[2]:"null")+"}");return;
            }
            if(cmd=="list-height" && flow.Page=="boundaries"){
                int h;
                if(Int32.TryParse(a[2],NumberStyles.None,CultureInfo.InvariantCulture,out h))WindowSize.SaveListHeight(h);
                return;
            }
            if(cmd=="drag"||cmd=="size"){
                int direction=0;if(cmd=="size"&&(!Int32.TryParse(a[2],out direction)||direction<1||direction>8))return;
                PostMessageW(window,Drag,(IntPtr)direction,IntPtr.Zero);return;
            }
            if(cmd=="close"){done=true;PostMessageW(window,Wake,IntPtr.Zero,IntPtr.Zero);return;}
            if(cmd=="copyreport"&&flow.Page=="report"){bool ok=Copy(flow.Result.Text);Send("{\"copied\":"+(ok?"true":"false")+"}");return;}
            if(cmd=="copy"){Copy(a[2]);return;}
            if(cmd=="paste"){Send("{\"paste\":"+J(Paste())+"}");return;}
            if(flow.Page=="report"||requests.Count!=0)return;
            requests.Enqueue(new[]{cmd,a[2]});PostMessageW(window,Wake,IntPtr.Zero,IntPtr.Zero);
        }
        private void Dispatch(string[] request)
        {
            string cmd=request[0];
            bool pick=cmd=="curves"||cmd=="point"||cmd=="plane";
            inAction=true;
            try{
                if(pick)Park();
                try{flow.Action(cmd,request[1]);}
                catch(Exception e){flow.Notice=e.Message;if(cmd=="enter")flow.Page="menu";}
                if(flow.Result!=null){done=true;return;}
                if(quick!=null){quick.Prepared=true;SendFirstPage();return;}
                ResizePage();
                Send(flow.State());
            }finally{
                inAction=false;
                if(pick&&!done&&!closing){BlockOwner();Present();}
            }
        }
        private void ConfigureSize(string page){
            sizePage=page;
            if(!WindowSize.Read(page,out wantedW,out wantedH) &&
               !((page=="curves"||page=="boundaries")&&WindowSize.Read("setup",out wantedW,out wantedH))){
                wantedW=sizePage=="menu"?465:sizePage=="report"?535:510;
                wantedH=sizePage=="menu"?288:sizePage=="report"?570:805;
            }
        }
        private void BlockOwner(){if(ownerWindow!=IntPtr.Zero&&IsWindowEnabled(ownerWindow)){EnableWindow(ownerWindow,false);blockedOwner=true;}}
        private void ReleaseOwner(){if(blockedOwner){blockedOwner=false;if(IsWindow(ownerWindow)){EnableWindow(ownerWindow,true);SetActiveWindow(ownerWindow);}}}
        private void Park(){
            if(window!=IntPtr.Zero&&IsWindow(window)&&presented){
                GetWindowRect(window,out position);hasPosition=true;presented=false;frame.Show(false);ShowWindow(window,0);
            }
            ReleaseOwner();
        }
        private void Present(){
            if((!ready&&quick==null)||closing||done)return;
            if(!presented){
                Rect b=Bounds(hasPosition,position);placing=true;
                try{SetWindowPos(window,IntPtr.Zero,b.left,b.top,b.W,b.H,0x14);
                    uint d=GetDpiForWindow(window);if(d>0&&d!=dpi){dpi=(int)d;b=Bounds(hasPosition,position);SetWindowPos(window,IntPtr.Zero,b.left,b.top,b.W,b.H,0x14);}
                    presented=true;FitFrame();ShowWindow(window,5);frame.Show(true);SetActiveWindow(window);
                }finally{placing=false;}
            }
            SizeWeb();if(controller!=IntPtr.Zero)Check(Method<IntOp>(controller,12)(controller,0));
        }
        private void FitFrame(){Rect b;if(presented&&GetWindowRect(window,out b))frame.Fit(window,b.W,b.H,Px(wantedW<=400?20:26,dpi),0xD1CED9);}
        private void SizeWeb(){
            Rect r;if(window==IntPtr.Zero||!GetClientRect(window,out r)||r.W<=0||r.H<=0)return;
            if(container!=IntPtr.Zero)SetWindowPos(container,IntPtr.Zero,quick==null?0:r.W+8,0,r.W,r.H,0x14);
            if(controller!=IntPtr.Zero)Check(Method<BoundsOp>(controller,6)(controller,r));
        }
        private IntPtr Handle(IntPtr hwnd,uint msg,IntPtr w,IntPtr l){
            try{
                if(msg==0x83){SetWindowLongPtrW(hwnd,0,IntPtr.Zero);return (IntPtr)1;}
                if(msg==0x110){window=hwnd;return IntPtr.Zero;}
                if(msg==2){done=true;window=IntPtr.Zero;return IntPtr.Zero;}
                if(closing||window==IntPtr.Zero)return IntPtr.Zero;
                if(msg==Wake)return (IntPtr)1;
                if(msg==StartBrowser){if(!done)Start();return (IntPtr)1;}
                if(msg==ReadyFrame){if(quick==null)Present();else SendFirstPage();return (IntPtr)1;}
                if(msg==SwitchPage){SwitchToWeb();return (IntPtr)1;}
                if(quick!=null&&MenuMessage(msg,w,l))return (IntPtr)1;
                if(msg==0x10||(msg==0x111&&(w.ToInt64()&65535)==2)){if(!inAction)done=true;return (IntPtr)1;}
                if(msg==0x113&&w.ToInt64()==23&&(!ready||(quick!=null&&quick.Sent))){Failed(new TimeoutException("Не удалось открыть WebView2 за 45 секунд."));return (IntPtr)1;}
                if(msg==0x18){frame.Show(presented&&w!=IntPtr.Zero);return IntPtr.Zero;}
                if(msg==3||msg==0x47){if(presented)frame.Move(hwnd);if(controller!=IntPtr.Zero)Check(Method<NoArgs>(controller,23)(controller));return IntPtr.Zero;}
                if(msg==5){SizeWeb();if(presented&&!placing)FitFrame();return IntPtr.Zero;}
                if(msg==0x24&&presented){var limits=(MinMax)Marshal.PtrToStructure(l,typeof(MinMax));var area=Work(MonitorFromWindow(hwnd,2));
                    limits.minSize.X=Math.Min(area.W,Px(332,dpi));limits.minSize.Y=Math.Min(area.H,Px(sizePage=="menu"?245:270,dpi));Marshal.StructureToPtr(limits,l,false);return (IntPtr)1;}
                if(msg==0x231&&presented){manualSize=GetWindowRect(hwnd,out dragStart);return IntPtr.Zero;}
                if(msg==0x232&&manualSize){manualSize=false;Rect b;if(GetWindowRect(hwnd,out b)&&(b.W!=dragStart.W||b.H!=dragStart.H)){
                    wantedW=(b.W*96+dpi/2)/dpi;wantedH=(b.H*96+dpi/2)/dpi;WindowSize.Write(sizePage,wantedW,wantedH);}FitFrame();return IntPtr.Zero;}
                if(msg==0x2e0&&presented&&!placing){dpi=(int)(w.ToInt64()&65535);var b=Bounds(true,(Rect)Marshal.PtrToStructure(l,typeof(Rect)));placing=true;
                    try{SetWindowPos(hwnd,IntPtr.Zero,b.left,b.top,b.W,b.H,0x14);FitFrame();}finally{placing=false;}return (IntPtr)1;}
                if(msg==Drag&&(quick!=null||ready)&&presented&&!inAction){PixelPoint pt;if(GetCursorPos(out pt)){ReleaseCapture();SendMessageW(hwnd,0x112,(IntPtr)(w==IntPtr.Zero?0xf012:0xf000+w.ToInt32()),(IntPtr)((pt.X&65535)|((pt.Y&65535)<<16)));}return (IntPtr)1;}
            }catch(Exception e){Failed(e);}return IntPtr.Zero;
        }
        private void Failed(Exception ex){if(closing)return;if(problem==null)problem=ex;if(window!=IntPtr.Zero)PostMessageW(window,Wake,IntPtr.Zero,IntPtr.Zero);}
        private void Send(string data){Check(Method<StringOp>(web,33)(web,data));}
        private string Render(){
            return Document.Replace("@KEY@",nonce).Replace("@VERSION@",SCRIPT_VERSION)
                .Replace("@LIST_HEIGHT@",WindowSize.ListHeight().ToString(CultureInfo.InvariantCulture))
                .Replace("@AUTHOR@",Title.Substring(Title.LastIndexOf(" — ",StringComparison.Ordinal)+3)).Replace("@STARTUP@",quick!=null?"true":"false")
                .Replace("@STATE@",quick!=null?"{\"page\":\"menu\",\"notice\":\"\"}":flow.State());
        }
        private void Start(){
            stage="загрузка WebView2";Rect r;GetClientRect(window,out r);
            container=CreateWindowExW(0,"STATIC","",0x56000000u,quick==null?0:r.W+8,0,r.W,r.H,window,IntPtr.Zero,GetModuleHandleW(null),IntPtr.Zero);
            if(container==IntPtr.Zero)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            if(!ResumeBrowser())StartCold();
        }
        private void StartCold(){
            if(browser.Environment!=IntPtr.Zero){GotEnvironment(0,browser.Environment);return;}
            string folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NXOpen-Scripts","DXF","WebView2");
            var cb=Marshal.GetComInterfaceForObject(callbacks,typeof(IEnvDone));
            try{Check(Loader.Create(null,folder,IntPtr.Zero,cb));}finally{Marshal.Release(cb);}
        }

        private static class WindowSize
        {
            // One packed size per user, machine and window.
            private const string PathKey=@"Software\NXOpen-Scripts\PATTERN_CURVE";
            private static string Value(string page) {
                string key=page=="report"?"ReportSizeDip-":page=="menu"?"MenuSizeDip-":
                    page=="boundaries"?"BoundariesSizeDip-":page=="curves"?"CurvesSizeDip-":"WindowSizeDip-";
                return key+Environment.MachineName;
            }
            internal static int ListHeight(){
                uint data=0,bytes=4,type;
                return RegGetValueW(User,PathKey,"ContourListDip-"+Environment.MachineName,16,out type,ref data,ref bytes)==0
                    && bytes==4 && data>=48 && data<=16384 ? (int)data : 0;
            }
            internal static void SaveListHeight(int h){
                if(h<48||h>16384)return;
                uint data=(uint)h;
                RegSetKeyValueW(User,PathKey,"ContourListDip-"+Environment.MachineName,4,ref data,4);
            }
            private static readonly IntPtr User=(IntPtr)unchecked((int)0x80000001);
            internal static bool Read(string page,out int w,out int h){
                uint data=0,bytes=4,type;bool ok=RegGetValueW(User,PathKey,Value(page),16,out type,ref data,ref bytes)==0&&bytes==4;
                w=(int)(data&65535);h=(int)(data>>16);return ok&&w>0&&h>0&&w<=16384&&h<=16384;
            }
            internal static void Write(string page,int w,int h){
                if(w<=0||h<=0||w>16384||h>16384)return;uint data=(uint)w|((uint)h<<16);
                RegSetKeyValueW(User,PathKey,Value(page),4,ref data,4); // Preferences are optional on locked-down PCs.
            }
            [DllImport("advapi32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern int RegGetValueW(IntPtr key,string sub,string value,uint flags,out uint type,ref uint data,ref uint size);
            [DllImport("advapi32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern int RegSetKeyValueW(IntPtr key,string sub,string value,uint type,ref uint data,uint size);
        }
        private sealed class DpiContext : IDisposable
        {
            private IntPtr previous;
            internal DpiContext(){try{previous=SetThreadDpiAwarenessContext((IntPtr)(-4));}catch(EntryPointNotFoundException){}}
            public void Dispose(){if(previous!=IntPtr.Zero)SetThreadDpiAwarenessContext(previous);}
        }
        private static void W(BinaryWriter w,string s){w.Write(Encoding.Unicode.GetBytes(s));w.Write((ushort)0);}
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
            int w=Math.Min(Math.Max(1,area.W-8),Px(wantedW,dpi)),h=Math.Min(Math.Max(1,area.H-8),Px(wantedH,dpi));
            int x=Math.Max(area.left,Math.Min(area.right-w,hasAnchor?a.left:a.left+(a.W-w)/2));
            int y=Math.Max(area.top,Math.Min(area.bottom-h,hasAnchor?a.top:a.top+(a.H-h)/2));
            return new Rect{left=x,top=y,right=x+w,bottom=y+h};
        }
        private void GotEnvironment(int hr,IntPtr env)
        {
            if(closing||problem!=null)return;if(hr<0)throw new InvalidOperationException("Microsoft Edge WebView2 Runtime не запустился (0x"+hr.ToString("X8")+"). Проверьте, что установлен WebView2 Runtime x64 и доступна папка LocalAppData.",Marshal.GetExceptionForHR(hr));if(env==IntPtr.Zero)throw new InvalidOperationException("WebView2 Runtime не установлен.");
            browser.Remember(env);stage="подключение дочернего окна";Marshal.AddRef(env);environment=env;RequestControllerWhenVisible();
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
            // Match the HTML canvas even while Chromium composites the first frame (A,R,G,B in memory).
            Guid iid=new Guid("c979903e-d4ca-4228-92eb-47ee3fa96eab");IntPtr c2;
            if(Method<Query>(c,0)(c,ref iid,out c2)>=0){try{Method<IntOp>(c2,27)(c2,unchecked((int)0xfaf6f7ff));}finally{Marshal.Release(c2);}}
            Check(Method<GetPtr>(c,25)(c,out web));IntPtr settings;Check(Method<GetPtr>(web,3)(web,out settings));
            try{foreach(int i in new[]{8,10,12,14,16,18,20})Check(Method<IntOp>(settings,i)(settings,0));}finally{Marshal.Release(settings);}
            OpenDocument();
        }
        private void OpenDocument(){
            stage="загрузка HTML из памяти";
            Attach(55,typeof(IResource));Check(Method<Filter>(web,57)(web,"*",0));filtered=true;
            Attach(7,typeof(INav));Attach(44,typeof(INewWindow));Attach(25,typeof(IProcess));Attach(34,typeof(IMessage));
            SizeWeb();Check(Method<IntOp>(controller,4)(controller,1));Check(Method<StringOp>(web,5)(web,LocalPage));
        }
        private void Resource(IntPtr args)
        {
            IntPtr request=IntPtr.Zero,response=IntPtr.Zero,stream=IntPtr.Zero;
            try{
                Check(Method<GetPtr>(args,3)(args,out request));bool allowed=ReadString(request,3)==LocalPage;
                string html=allowed?Render():"";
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


        private bool reused,parked,filtered,openPreferences;
        private bool ResumeBrowser(){
            if(!WarmView.Take(container,out environment,out controller,out web))return false;
            reused=true;controllerRequested=true;
            try{
                stage="повторное подключение WebView2";
                browser.Remember(environment);
                SetTimer(window,(UIntPtr)23,5000,IntPtr.Zero);
                OpenDocument();
                return true;
            }catch(Exception ex){Failed(ex);return true;}
        }
        private void KeepBrowser(){
            parked=WarmView.Park(ownerWindow,environment,controller,web);
            if(!parked)return;
            Marshal.Release(web);Marshal.Release(controller);Marshal.Release(environment);
            environment=controller=web=IntPtr.Zero;
        }
        private bool Detach()
        {
            bool ok=true;
            foreach(Hook h in hooks)if(Method<Unsubscribe>(web,h.remove)(web,h.token)<0)ok=false;
            hooks.Clear();
            if(filtered){filtered=false;if(Method<Filter>(web,58)(web,"*",0)<0)ok=false;}
            return ok;
        }
        private void Shutdown()
        {
            try{
                if(done&&ready&&problem==null&&controller!=IntPtr.Zero&&Detach())KeepBrowser();
            }finally{if(!parked)ReleaseBrowser();}
        }
        private void ReleaseBrowser()
        {
            Detach();
            if(controller!=IntPtr.Zero)Method<NoArgs>(controller,24)(controller);
            if(web!=IntPtr.Zero){Marshal.Release(web);web=IntPtr.Zero;}
            if(controller!=IntPtr.Zero){Marshal.Release(controller);controller=IntPtr.Zero;}
            if(environment!=IntPtr.Zero){Marshal.Release(environment);environment=IntPtr.Zero;}
            controllerRequested=false;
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
        private bool Copy(string text)
        {
            if(!OpenClipboard(window))return false;IntPtr mem=IntPtr.Zero;
            try{byte[] raw=Encoding.Unicode.GetBytes((text??"")+"\0");mem=GlobalAlloc(2,(UIntPtr)(uint)raw.Length);if(mem==IntPtr.Zero)return false;
                IntPtr addr=GlobalLock(mem);if(addr==IntPtr.Zero)return false;try{Marshal.Copy(raw,0,addr,raw.Length);}finally{GlobalUnlock(mem);}
                if(!EmptyClipboard()||SetClipboardData(13,mem)==IntPtr.Zero)return false;mem=IntPtr.Zero;return true;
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
            private static MakeEnvironment FromInstallation(string file){
                IntPtr module=LoadLibraryExW(file,IntPtr.Zero,0x00000800|0x00000100);
                if(module==IntPtr.Zero)return null;
                IntPtr fn=GetProcAddress(module,"CreateCoreWebView2EnvironmentWithOptions");
                return fn==IntPtr.Zero?null:(MakeEnvironment)Marshal.GetDelegateForFunctionPointer(fn,typeof(MakeEnvironment));
            }
            private static MakeEnvironment Load(){
                if(IntPtr.Size!=8||String.Equals(Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE"),"ARM64",StringComparison.OrdinalIgnoreCase))
                    throw new PlatformNotSupportedException("Этот журнал рассчитан на NX для Windows x64.");
                string installed=Path.Combine(Path.GetDirectoryName(typeof(Session).Assembly.Location),"..","WebView2Loader.dll");
                installed=Path.GetFullPath(installed);
                if(File.Exists(installed)){var factory=FromInstallation(installed);if(factory!=null)return factory;}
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
        private const string Document=@"<!doctype html><html lang=""ru""><head><meta charset=""utf-8""><meta name=""viewport"" content=""width=device-width,initial-scale=1""><title>PATTERN_CURVE</title><style>:root{--ink:#282632;--soft:#605d6d;--muted:#777382;--line:#dfdce5;--fine:#eae8ee;--bg:#f7f6fa;--paper:#fff;--lav:#f0eaf9;--lavline:#bca8d5;--accent:#70548d;--accent2:#5d4479;--ui:""Segoe UI Variable Text"",""Segoe UI"",-apple-system,BlinkMacSystemFont,Inter,Arial,sans-serif;color-scheme:light;font:16px/1.42 var(--ui);color:var(--ink);background:#e4e3eb;font-synthesis:none}
*{box-sizing:border-box}
body{margin:0;min-height:100vh;min-height:100dvh;background:radial-gradient(ellipse at 85% 15%,#e2dfef 0,transparent 55%),radial-gradient(ellipse at 0 90%,#d8dbe6 0,transparent 56%),#eae9ef;-webkit-font-smoothing:antialiased}
[hidden]{display:none!important}
button,input{font:inherit;color:inherit}
button{cursor:pointer;-webkit-tap-highlight-color:transparent}
button:disabled{cursor:default}
button:not(:focus-visible){outline:0}
button:focus-visible,[tabindex]:focus-visible{outline:1px solid var(--accent);outline-offset:0}
::selection{background:#e4d8f3;color:#31283c}
button svg{pointer-events:none}
.icons{position:absolute;width:0;height:0;overflow:hidden}
.ic{width:20px;height:20px;flex:none;fill:none;stroke:currentColor;stroke-width:1.65;stroke-linecap:round;stroke-linejoin:round}
.window{width:min(100%,1064px);height:min(724px,calc(100dvh - clamp(28px,7.2vmin,84px)));max-height:100dvh;display:flex;flex-direction:column;overflow:hidden;background:var(--bg);border:1px solid #d1ced9;border-radius:26px;box-shadow:0 28px 80px -28px #39334555,0 6px 20px -10px #36303e29,0 1px 0 #ffffffed inset}
.bar{display:flex;align-items:center;gap:11px;min-height:63px;padding:0 23px;border-bottom:1px solid var(--fine);background:rgba(255,255,255,.48);flex:none}
.appmark{height:34px;width:34px;border-radius:10px;display:grid;place-items:center;background:linear-gradient(145deg,#f6f4f9,#e7e2ef);border:1px solid #dcd6e6;color:#5f506f}
.appmark .ic{width:22px;height:22px}
.appname{font-weight:675;letter-spacing:-.025em;font-size:1.01rem}
.version,.project{font-size:.76rem;font-weight:520;color:var(--muted)}
.version{padding:3px 7px;background:#eeedf3;border:1px solid #e4e1ea;border-radius:6px;font-variant-numeric:tabular-nums;white-space:nowrap}
.author{font-size:.76rem;color:var(--muted)}
.round{width:33px;height:33px;padding:0;border-radius:50%;display:grid;place-items:center;border:1px solid var(--line);background:var(--paper);transition:background .16s,border-color .16s}
.round .ic{width:15px;height:15px;stroke-width:1.9}
.flow{min-width:0;border:1px solid var(--line);border-radius:19px;background:var(--paper);overflow:clip;box-shadow:0 2px 5px #342b4204}
h1,h2,h3,p,figure{margin:0}
h1,h2{font-size:clamp(1.5rem,2.1vw,1.88rem);line-height:1.16;letter-spacing:-.042em;font-weight:655;text-wrap:balance}
.lead{margin:7px 0 15px;color:var(--soft);font-size:.92rem}
.choices{display:grid;grid-template-columns:minmax(0,1fr);gap:7px}
.choice{width:100%;min-height:46px;background:#fff;border:1px solid var(--line);border-radius:12px;display:flex;align-items:center;gap:11px;padding:9px 13px;text-align:left;font-weight:580;font-size:.96rem;transition:background .16s,border-color .16s,box-shadow .16s}
.choice>.ic:first-child{width:21px;height:21px;color:#5c5867}
.over,.tiny{font-size:.72rem;line-height:1.2;letter-spacing:.095em;text-transform:uppercase;font-weight:650;color:var(--muted)}
.smallbtn,.btn{border:1px solid #d7d3dd;border-radius:10px;background:#fff;transition:background .16s,border-color .16s;line-height:1.24;font-weight:560}
.smallbtn{min-height:33px;padding:5px 10px;font-size:.8rem}
.btn{min-height:40px;padding:8px 15px;font-size:.9rem}
.mutelink{background:transparent;border:0;color:var(--soft);font-size:.8rem;padding:6px 3px}
.smallbtn:disabled,.btn:disabled{background:#f4f3f6;color:#8d8994;border-color:#e2dfe6}
.inputbox,.selectbar{border:1px solid #d5d1dc;border-radius:10px;background:#fff;display:flex;align-items:center;gap:8px}
.selectbar{width:100%;padding:8px 11px;min-height:39px;text-align:left;font-size:.9rem;justify-content:space-between;font-weight:540}
.selectbar>.ic{width:13px;height:13px}
.selectwrap{position:relative;min-width:0}
.optlist{list-style:none;padding:4px;margin:5px 0 0;max-height:165px;overflow:auto;border:1px solid var(--line);border-radius:11px;background:#fff;scrollbar-width:thin}
.opt{display:flex;align-items:center;justify-content:space-between;gap:6px;border:0;background:white;color:var(--ink);border-radius:7px;width:100%;padding:6px 8px;text-align:left;min-height:30px;font-size:.85rem}
.opt[aria-selected=true]{font-weight:650;background:#f4f1f7}
.opt .ic{width:14px;height:14px}
.dock{border:1px solid var(--line);border-radius:16px;background:#eeedf3d9;display:flex;align-items:center;gap:8px;padding:9px 10px 9px 15px;box-shadow:0 1px 1px #fff8 inset;backdrop-filter:blur(12px)}
.btn.export{display:inline-flex;align-items:center;justify-content:center;gap:7px;font-weight:630}
.btn.export:not(:disabled){background:#46414f;color:#fff;border-color:#46414f}
.endpanel{border:1px solid var(--line);border-radius:17px;background:#fff;text-align:center;padding:26px 18px}
.endpanel .bigicon{display:grid;place-items:center;margin:0 auto 12px;width:42px;height:42px;border-radius:13px;background:#f0ebf6;color:var(--accent)}
.rulekeys{display:flex;flex-wrap:wrap;gap:5px}
.rulekeys button{border-radius:7px;padding:5px 8px;line-height:1.2;font-size:.76rem}
.rulekeys button[aria-pressed=true]{border-color:#84768f;box-shadow:inset 0 0 0 1px #84768f}
@media (hover:hover){.choice:hover,.round:hover,.btn:not(:disabled):hover,.smallbtn:not(:disabled):hover,.opt:hover,.selectbar:hover{background:#eee6f7;border-color:#b8a2d0;color:#42344f}
.btn.export:not(:disabled):hover{background:#e7d9f5;color:#42344f;border-color:#b8a2d0}}
:root{
  --review-height: 54px;
  --scene-pad: clamp(14px, 2vw, 30px);
  --hover: #eee6f7;
  --hover-line: #b8a2d0;
  --hover-ink: #42344f;
}
body{ min-width: 280px; }
button, input, a{ -webkit-tap-highlight-color: transparent; }
a{ color: inherit; }
button:disabled{ cursor: default; }
h3{ font-size: .94rem; line-height: 1.3; font-weight: 625; letter-spacing: -.012em; }
#workspace{
  max-width: 1340px; margin: auto; padding: var(--scene-pad);
  display: grid; grid-template-columns: minmax(408px,510px) minmax(0,1fr);
  align-items: start; gap: clamp(13px,2vw,28px);
}
.dialog.window{
  width: 100%; height: auto; min-width: 0; position: relative;
  max-height: calc(100dvh - var(--review-height) - 2 * var(--scene-pad));
  /* The window itself owns the outline, including the corners. */
  isolation: isolate;
}
.caption.bar{ flex-shrink: 0; }
.caption .round{ margin-left: auto; flex: none; }
.caption .appmark{ flex: none; }
.caption .author{ white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.dialog-body{
  min-height: 0; overflow: auto; overscroll-behavior: contain;
  display: flex; flex-direction: column; gap: 9px; padding: 14px 16px 12px;
}
.dialog-body > *{ flex-shrink: 0; }
.dialog-body > h1{ margin: 1px 1px 5px; }
.card{ padding: 12px 15px; }
.cardhead{ display: flex; min-width: 0; justify-content: space-between; align-items: center; gap: 9px; margin-bottom: 8px; }
.cardhead:last-child{ margin-bottom: 0; }
.cardhead h3{ min-width: 0; }
.selectbar{ cursor: pointer; color: var(--ink); line-height: 1.24; }
.selectbar > span{ min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.selectbar.compact{ min-height: 31px; padding-block: 5px; font-size: .82rem; }
.selectbar .arrow{ transition: transform .16s ease; }
.selectbar[aria-expanded=true] .arrow{ transform: rotate(180deg); }
.selectbar:disabled{ color: #8d8994; background: #f4f3f6; border-color: #e2dfe6; cursor: default; }
#route-mode{ width: 10.3rem; max-width: 58%; flex: none; }
.dest-row .selectbar{ width: 8.6rem; max-width: 48%; }
#choice-popup{
  position: fixed; z-index: 20; width: max-content; margin: 0;
  box-shadow: 0 5px 18px #33263e22; overscroll-behavior: contain;
}
.opt{ cursor: pointer; user-select: none; }
.opt > span{ min-width: 0; overflow-wrap: anywhere; }
.opt .ic{ color: var(--accent2); stroke-width: 2; }
.opt[aria-selected=false] .ic{ visibility: hidden; }
.opt.current{ background: var(--hover); color: var(--hover-ink); }
@media (hover:hover){}
.segment, .position-pair{ display: flex; align-items: center; gap: 5px; }
.segment button, .position-pair button{
  background: var(--paper); color: var(--ink); border: 1px solid var(--line);
  white-space: nowrap; cursor: pointer;
}
.segment button[aria-pressed=true], .position-pair button[aria-pressed=true]{
  border-color: #84768f; background: #f4f1f7; color: var(--accent2); font-weight: 630;
  box-shadow: none;
}
.segment button:disabled, .position-pair button:disabled{ color: #8d8994; background: #f4f3f6; border-color: #e2dfe6; }
.source-tabs{ flex-wrap: nowrap; width: 100%; }
.source-tabs button{ flex: 1; min-height: 31px; }
.curve-mode{ margin-bottom: 6px; }
@media (hover:hover){
  .curve-mode button:hover{ background: var(--hover); border-color: var(--hover-line); color: var(--hover-ink); }
}
.source-tabs .n{ font-size: .69rem; color: var(--muted); font-variant-numeric: tabular-nums; margin-left: 3px; }
.contours{ margin-top: 5px; height: var(--list-height,auto); max-height: min(var(--list-height,128px),max(128px,calc(100vh - 100px))); overflow: auto; }
.list-grip{ display: grid; place-items: center; height: 14px; cursor: ns-resize; touch-action: none; user-select: none; border-radius: 6px; }
.list-grip::after{ content: ''; width: 32px; height: 3px; border-radius: 4px; background: var(--line); }
.list-grip:hover::after, .list-grip:focus-visible::after, .list-grip:active::after{ background: var(--accent2); }
.boundary-number{ color: var(--soft); font-size: .78rem; font-variant-numeric: tabular-nums; margin-right: 5px; }
.source-row, .checkrow{ display: flex; align-items: center; min-width: 0; gap: 9px; cursor: pointer; }
.source-row{ padding: 6px 2px; border-bottom: 1px solid var(--fine); }
.source-row:last-child{ border-bottom: 0; padding-bottom: 1px; }
.source-row strong{ display: block; font-size: .87rem; font-weight: 600; }
.data-sub{ display: block; margin-top: 1px; font-size: .77rem; color: var(--soft); }
.mode-tag{ margin-left: auto; border: 1px solid #e4e1ea; background: #eeedf3; color: var(--soft); border-radius: 6px; padding: 1px 6px; font-size: .72rem; font-weight: 600; }
input[type=checkbox]{ appearance: none; width: 17px; height: 17px; flex: none; margin: 0; border: 1px solid #aaa3b3; border-radius: 5px; background: #fff; cursor: inherit; position: relative; }
input[type=checkbox]:checked{ background: #66606e; border-color: #66606e; }
input[type=checkbox]:checked::after{ content: """"; position: absolute; left: 5px; top: 2px; width: 4px; height: 8px; transform: rotate(45deg); border: solid white; border-width: 0 1.5px 1.5px 0; }
input:disabled{ opacity: .55; cursor: default; }
.text-btn{ color: var(--soft); border: 1px solid transparent; background: transparent; padding: 3px 5px; font-size: .8rem; border-radius: 7px; }
.empty, .aux, .note, .route-note, .hint{ color: var(--soft); font-size: .81rem; }
.empty{ padding: 8px 2px; }
.step, .dest-row, .point-row{ display: flex; align-items: center; min-height: 36px; gap: 8px; }
.step + .step, .point-row + .point-row, .dest-row + .dest-row{ border-top: 1px solid var(--fine); }
.step-info{ display: flex; align-items: center; gap: 7px; flex: 1; min-width: 0; font-size: .87rem; }
.circle-check{ width: 17px; height: 17px; flex: none; display: inline-grid; place-items: center; border-radius: 50%; border: 1px solid #66606e; background: #66606e; color: white; }
.circle-check .ic{ width: 13px; height: 13px; stroke-width: 2; }
.step .value, .classic .step-info small{ color: var(--soft); font-size: .75rem; }
.classic .step-info small{ display: block; }
.step .value{ overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.classic{ min-height: 39px; }
.pick-btn{ flex: none; }
.classic .pick-btn{ min-width: 127px; }
.position-pair button{ min-width: 43px; }
.point-name, .point-val, .role-label, .checkrow{ font-size: .84rem; }
.point-name{ min-width: 69px; }
.point-val{ font-variant-numeric: tabular-nums; color: var(--soft); }
.point-row .pick-btn{ margin-left: auto; }
.none{ color: var(--muted); }
.counts{ display: flex; flex-wrap: wrap; gap: 8px 13px; align-items: center; }
.counts label{ display: inline-flex; align-items: center; gap: 7px; color: var(--soft); font-size: .84rem; }
.counts input, .stock-value{ width: 64px; min-width: 0; height: 35px; border: 1px solid #d5d1dc; border-radius: 10px; padding: 6px 10px; background: white; font: inherit; font-size: .93rem; color: var(--ink); font-variant-numeric: tabular-nums; }
.stock-row{ display:flex; flex-wrap:wrap; align-items:center; justify-content:space-between; gap:6px 10px; padding:7px 0 3px; border-top:1px solid var(--fine); }
.stock-field{ display:inline-flex; align-items:center; gap:7px; color:var(--soft); font-size:.84rem; }
.stock-value{ width:96px; text-align:right; }
.stock-value:disabled{ background:var(--paper); }
.counts input[aria-invalid=true], .stock-value[aria-invalid=true]{ border-color: #97444f; }
.total{ margin-left: auto; font-size: .83rem; color: var(--accent2); font-weight: 600; font-variant-numeric: tabular-nums; }
.coord-rows{ margin-top: 7px; padding-top: 3px; border-top: 1px solid var(--fine); }
.dest-row{ justify-content: space-between; }
.side-row{ display:flex; flex-wrap:wrap; align-items:center; justify-content:space-between; gap:4px 7px; padding:0 0 7px; color:var(--soft); font-size:.82rem; }
.side-row + .dest-row{ border-top:1px solid var(--fine); }
.side-row .segment{ margin-left:auto; }
.side-row button{ min-width:48px; }
.side-row button:hover{ border-color:var(--hover-line); background:var(--hover); color:var(--hover-ink); }
.side-help{ color:var(--soft); font-size:.76rem; margin:0 0 6px; line-height:1.35; }
.dest-row .boundary-count{ margin-left: 0; flex: none; min-width: 1.6rem; text-align: center; font-variant-numeric: tabular-nums; white-space: nowrap; }
.boundary-count.has-rows{ color: var(--accent2); background: var(--lav); border-color: var(--lavline); }
.route-note{ margin: 6px 0 0; line-height: 1.45; }
.replace-curves{ border-top: 1px solid var(--fine); padding-top: 10px; margin-top: 4px; align-items: flex-start; }
.replace-curves input{ margin-top: 1px; }
.replace-curves small{ display: block; color: var(--soft); font-size: .76rem; margin-top: 2px; }
@media (hover:hover){
  .replace-curves:hover input:enabled{ border-color: var(--accent); }
  .replace-curves:hover input:enabled + span{ color: var(--accent2); }
}
.hint{ color: var(--accent2); margin: 0 2px; }
.hint:empty, .actions:empty{ display: none; }
.actions{ flex: none; margin: 0 12px 12px; justify-content: flex-end; }
.actions .left{ margin-right: auto; }
#workspace.is-home{
  position: relative; isolation: isolate; max-width: none; min-height: calc(100dvh - var(--review-height));
  display: grid; grid-template-columns: minmax(0,1fr); place-items: center;
}
.is-home > .dialog{ z-index: 1; width: min(100%,465px); }
.is-home .dialog-body{ padding: 19px 20px 21px; gap: 7px; }
.is-home .dialog-body > h1{ margin-bottom: 8px; }
.route-choice{ min-height: 61px; }
.choice-text{ flex: 1; min-width: 0; }
.choice-text strong{ display: block; font: inherit; }
.choice-text small{ display: block; font-size: .8rem; font-weight: 400; margin-top: 2px; line-height: 1.4; color: var(--soft); }
.route-choice .forward{ width: 13px; height: 13px; color: var(--muted); transform: rotate(-90deg); }
.report-body{ padding: 18px; }
.report-intro{ margin-top: -4px; color: var(--soft); font-size: .92rem; }
.report-text{ border: 1px solid var(--line); border-radius: 16px; padding: 14px 16px; margin: 4px 0 0; background: #fff; color: var(--ink); white-space: pre-wrap; overflow-wrap: anywhere; overflow: auto; max-height: 51vh; font: .87rem/1.55 var(--ui); user-select: text; }
#report-heading:focus{ outline: none; }
#notice{ position: fixed; z-index: 30; right: 16px; bottom: 16px; padding: 9px 13px; max-width: calc(100vw - 32px); background: var(--paper); color: var(--accent2); border: 1px solid var(--line); border-radius: 12px; font-size: .81rem; box-shadow: 0 5px 18px #33263e22; opacity: 0; pointer-events: none; }
#notice.show{ opacity: 1; }
:where(button, input, a, [tabindex]){ outline-offset: 0; }
:is(button,input,a,.report-text):focus-visible,
input:is([type=text],[type=checkbox]):focus,
.selectbar[aria-expanded=true], .selectbar[aria-expanded=true]:hover{
  outline: none; outline-offset: 0; border-color: var(--accent);
  box-shadow: none;
}
.selectbar[aria-expanded=true]{ color: var(--ink); background: var(--paper); }
input[type=checkbox]:focus-visible{ box-shadow: inset 0 0 0 1px var(--paper); }
.dialog-body, .report-text, .contours, #choice-popup{ scrollbar-width: thin; scrollbar-color: #c8c0d1 transparent; }
@media (forced-colors:active){:is(button,input,a,.report-text):focus-visible, .selectbar[aria-expanded=true]{ border-color: Highlight; }
.opt.current{ outline: 1px solid Highlight; outline-offset: 0; }
input[type=checkbox]:checked{ background: Highlight; forced-color-adjust: none; }
.circle-check{ color: ButtonText; }}
@media (prefers-reduced-motion:reduce){*, *::before, *::after{ transition: none !important; }}
@media (max-width:455px){#workspace{ grid-template-columns: minmax(365px,1.13fr) minmax(0,1fr); gap: 12px; }
.caption.bar{ gap: 8px; padding-inline: 15px; }
.dialog-body{ padding-inline: 11px; }
.card{ padding-inline: 12px; }
.actions .btn{ padding-inline: 10px; }}
@media (max-width:416px){:root{ --scene-pad: 10px; --review-height: 48px; }
#workspace{ display: flex; flex-direction: column; gap: 12px; }
.caption.bar{ min-height: 52px; padding-inline: 12px; }
.caption .appmark, .caption .round{ width: 29px; height: 29px; }
.caption .appname{ font-size: .92rem; }
.caption .author{ font-size: .69rem; }
.dialog.window{ border-radius: 20px; }
.dialog-body{ padding: 11px; gap: 7px; }
.card{ padding: 10px 11px; }
.actions.dock{ margin: 0 6px 6px; padding: 7px; border-radius: 13px; gap: 6px; }
.actions .btn{ min-height: 36px; padding: 7px 10px; font-size: .81rem; }
.point-name{ min-width: 61px; }
.point-row{ gap: 6px; }}
@media (max-width:365px){.caption.bar{ padding-inline: 10px; gap: 6px; }
.counts{ gap: 5px 8px; }
.counts input{ width: 48px; }
.source-tabs{ gap: 3px; }
.source-tabs button{ padding-inline: 4px; }
.point-val, .point-name{ font-size: .76rem; }
.actions.dock{ gap: 4px; }
.actions .btn{ padding-inline: 7px; }
.is-home .dialog-body{ padding: 15px 13px; }}
@media (max-height:390px){
  #workspace:not(.is-home) .caption.bar{ min-height: 36px; }
  .dialog-body{ padding-block: 7px; }
  .is-home .dialog-body{ padding-block: 6px; }
}
@media (max-height:279px){
  .is-home .dialog-body{ gap: 5px; }
  .is-home .dialog-body > h1{ margin-block: 0; font-size: 1.5rem; }
  .is-home .route-choice{ padding-block: 4px; }
}
html,body,#workspace,#workspace.is-home{margin:0;padding:0;width:100%;height:100%;min-height:0;max-width:none;display:block;background:var(--bg);overflow:hidden}
#workspace>.window{margin:0;width:100%;height:100%;max-width:none;max-height:none;border:0;border-radius:0;box-shadow:none}
.dialog-body{flex:1;scrollbar-gutter:auto}.dialog-body>h1{font-size:1.88rem}
#workspace.is-home .dialog-body{justify-content:safe center}.bar{user-select:none}.caption .appname{white-space:nowrap}
.compact.selectbar{flex-shrink:0}.counts .total{white-space:nowrap}
.report-text{min-height:8em;flex:1;max-height:none}.report-body{min-height:0}.bar,.actions{flex:none}
[aria-busy=true] #panel,[aria-busy=true] .actions{pointer-events:none}
.grip{position:fixed;z-index:8;touch-action:none;user-select:none}.grip[data-size=""1""],.grip[data-size=""2""]{top:16px;bottom:16px;width:4px;cursor:ew-resize}.grip[data-size=""1""]{left:0}.grip[data-size=""2""]{right:0}
.grip[data-size=""3""],.grip[data-size=""6""]{left:16px;right:16px;height:4px;cursor:ns-resize}.grip[data-size=""3""]{top:0}.grip[data-size=""6""]{bottom:0}
.grip.corner{width:13px;height:13px}.grip[data-size=""4""]{left:2px;top:2px;cursor:nwse-resize}.grip[data-size=""5""]{right:2px;top:2px;cursor:nesw-resize}.grip[data-size=""7""]{left:2px;bottom:2px;cursor:nesw-resize}.grip[data-size=""8""]{right:2px;bottom:2px;cursor:nwse-resize}
@media(max-width:410px){.dialog-body>h1{font-size:1.5rem}.caption .author{font-size:.69rem}}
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

</style></head><body><svg class=""icons"" aria-hidden=""true"" xmlns=""http://www.w3.org/2000/svg""><defs><symbol id=""i-layers"" viewBox=""0 0 24 24""><path d=""m3.5 9 8.5-5 8.5 5-8.5 5-8.5-5Z""/><path d=""m3.5 13.2 8.5 5 8.5-5""/></symbol><symbol id=""i-x"" viewBox=""0 0 24 24""><path d=""m6.5 6.5 11 11m0-11-11 11""/></symbol><symbol id=""i-curves"" viewBox=""0 0 24 24""><path d=""M5 17c2.9-8.7 8.1-3 14-11""/><rect x=""2.8"" y=""15"" width=""4.1"" height=""4.1"" rx="".6""/><rect x=""17.1"" y=""3.8"" width=""4.1"" height=""4.1"" rx="".6""/></symbol><symbol id=""i-down"" viewBox=""0 0 24 24""><path d=""m6 9 6 6 6-6""/></symbol><symbol id=""i-check"" viewBox=""0 0 24 24""><path d=""m5 12 4.1 4.1L19 6.8""/></symbol></defs></svg><main id=""workspace""><section class=""dialog window"" id=""dialog"" aria-label=""Панель PATTERN_CURVE"">
  <header class=""caption bar""><span class=""appmark"" aria-hidden=""true""><svg class=""ic""><use href=""#i-layers""></use></svg></span><span class=""appname"">PATTERN_CURVE</span><span class=""version"">@VERSION@</span><span class=""author"">@AUTHOR@</span><button type=""button"" class=""round"" id=""close-x"" data-action=""close"" aria-label=""Закрыть окно""><svg class=""ic"" aria-hidden=""true""><use href=""#i-x""></use></svg></button></header>
  <div class=""dialog-body"" id=""panel""></div><footer class=""actions dock"" id=""actions""></footer>
</section>
<section class=""dialog window"" id=""report-dialog"" role=""region"" aria-labelledby=""report-heading"" hidden>
  <header class=""caption bar""><span class=""appmark"" aria-hidden=""true""><svg class=""ic""><use href=""#i-layers""></use></svg></span><span class=""appname"">PATTERN_CURVE</span><span class=""version"">@VERSION@</span><span class=""author"">@AUTHOR@</span><button type=""button"" class=""round"" data-action=""close"" aria-label=""Закрыть отчёт""><svg class=""ic"" aria-hidden=""true""><use href=""#i-x""></use></svg></button></header>
  <div class=""dialog-body report-body"">
    <h1 id=""report-heading"" tabindex=""-1"">Массив обработан</h1><p class=""report-intro"" id=""report-summary""></p>
    <pre class=""report-text"" id=""report-text"" tabindex=""0"" aria-label=""Текст отчёта""></pre>
  </div>
  <footer class=""actions dock""><button type=""button"" class=""btn left"" data-action=""copy"">Копировать всё</button><button type=""button"" class=""btn export"" data-action=""close"">Закрыть</button></footer>
</section>
</main><div id=""notice"" role=""status""></div><div id=""choice-popup"" class=""optlist"" role=""listbox"" hidden></div><i aria-hidden=""true"" class=""grip"" data-size=""1""></i><i aria-hidden=""true"" class=""grip"" data-size=""2""></i><i aria-hidden=""true"" class=""grip"" data-size=""3""></i><i aria-hidden=""true"" class=""grip corner"" data-size=""4""></i><i aria-hidden=""true"" class=""grip corner"" data-size=""5""></i><i aria-hidden=""true"" class=""grip"" data-size=""6""></i><i aria-hidden=""true"" class=""grip corner"" data-size=""7""></i><i aria-hidden=""true"" class=""grip corner"" data-size=""8""></i><script>const $=id=>document.getElementById(id);
const eText=x=>String(x==null?'':x).replace(/[&<>""']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','""':'&quot;',""'"":'&#39;'}[c]));
const flag=(yes,attr)=>yes?' '+attr:'';
const number=new Intl.NumberFormat('ru-RU',{maximumFractionDigits:3});
const key='@KEY@';
let s=@STATE@,busy=false,starting=@STARTUP@;
let listHeight=@LIST_HEIGHT@;
if(listHeight)document.documentElement.style.setProperty('--list-height',listHeight+'px');
const memory=new Map();
const send=(action,data='')=>window.chrome.webview.postMessage(key+'|'+action+'|'+data);
function run(action,data=''){
  if(busy)return;
  closeChoice();busy=true;document.body.setAttribute('aria-busy','true');send(action,data);
}
const roles=['Part','Blank'],axis=['Начало','Точка по X','Точка по Y'];
function prefs(){
  if(!memory.has(s.page))memory.set(s.page,{op:null,counts:['2','2'],direct:false});
  const p=memory.get(s.page);
  if(p.op!==s.selected||p.rev!==s.rev){
    const first=s.roles.findIndex((available,i)=>available&&s.rows.some(r=>r.role===i&&!r.problem));
    const role=first>=0?first:Math.max(0,s.roles.indexOf(true));
    Object.assign(p,{op:s.selected,rev:s.rev,scope:String(role),replace:false,useStock:false,stock:'0',checked:new Set(s.rows.filter(r=>!r.problem).map(r=>r.id)),auto:s.page==='boundaries',
      dest:s.roles.map((v,i)=>v&&i===role),sides:['auto','auto'],modes:roles.map(()=>s.page==='curves'?'ON':'source')});
  }
  return p;
}
// Shared controls are inserted here from the approved reference.
 const popup = $('choice-popup');
const choiceSets = new Map();
let openChoice = null;
let placementFrame = 0;

const icon = (name, extra='') => '<svg class=""ic '+extra+'"" aria-hidden=""true"" focusable=""false""><use href=""#i-'+name+'""></use></svg>';

function boxSelect(id, label, choices, value, small=false, disabled=false) {
  choiceSets.set(id, choices);
  const selected = choices.find(item=>item[0]===value);
  return '<button type=""button"" role=""combobox"" class=""selectbar'+(small?' compact':'')+
    '"" id=""'+id+'"" value=""'+eText(value)+'"" aria-label=""'+eText(label)+'"" aria-haspopup=""listbox""'+
    ' aria-controls=""choice-popup"" aria-expanded=""false""'+(disabled?' disabled':'')+'><span>'+
    eText(selected[1])+'</span>'+icon('down','arrow')+'</button>';
}
function closeChoice() {
  if (!openChoice) return;
  const {trigger} = openChoice;
  trigger.setAttribute('aria-expanded', 'false');
  trigger.removeAttribute('aria-activedescendant');
  openChoice = null;
  cancelAnimationFrame(placementFrame);
  placementFrame = 0;
  popup.hidden = true;
  popup.replaceChildren();
}
function positionChoice() {
  if (!openChoice) return;
  const trigger = openChoice.trigger;
  if (!trigger.isConnected) {closeChoice();return;}
  const box = trigger.getBoundingClientRect();
  const scroller = trigger.closest('.dialog-body');
  const clip = scroller.getBoundingClientRect();
  const frame = trigger.closest('.window').getBoundingClientRect();
  const viewW = document.documentElement.clientWidth, viewH = window.innerHeight;
  if (box.bottom <= Math.max(0,clip.top) || box.top >= Math.min(viewH,clip.bottom)) {
    closeChoice(); return;
  }
  const pad = 6, gap = 5;
  const leftEdge = Math.max(pad,frame.left+1), rightEdge = Math.min(viewW-pad,frame.right-1);
  const topEdge = Math.max(pad,frame.top+1), bottomEdge = Math.min(viewH-pad,frame.bottom-1);
  const limitW = Math.max(1,rightEdge-leftEdge);
  popup.style.minWidth = Math.min(box.width,limitW)+'px';
  popup.style.maxWidth = limitW+'px';
  const border = popup.offsetHeight-popup.clientHeight;
  const ideal = Math.min(165,popup.scrollHeight+border);
  const below = bottomEdge-box.bottom-gap, above = box.top-gap-topEdge;
  const up = below<ideal && above>below;
  popup.style.maxHeight = Math.min(165, Math.max(1,up?above:below))+'px';
  const menu = popup.getBoundingClientRect();
  const left = Math.max(leftEdge,Math.min(box.left,rightEdge-menu.width));
  const top = up ? box.top-gap-menu.height : box.bottom+gap;
  popup.style.left = left+'px';
  popup.style.top = Math.max(topEdge,Math.min(top,bottomEdge-menu.height))+'px';
}
function schedulePlacement() {
  if (openChoice && !placementFrame) placementFrame = requestAnimationFrame(()=>{
    placementFrame=0; positionChoice();
  });
}
function markOption(index, scroll=false) {
  const menu = openChoice;
  if (!menu || index<0 || index>=popup.children.length) return;
  popup.children[menu.index]?.classList.remove('current');
  const row = popup.children[index];
  menu.index = index;
  row.classList.add('current');
  menu.trigger.setAttribute('aria-activedescendant',row.id);
  if (scroll) {
    if (row.offsetTop < popup.scrollTop) popup.scrollTop=row.offsetTop;
    else if (row.offsetTop+row.offsetHeight > popup.scrollTop+popup.clientHeight)
      popup.scrollTop=row.offsetTop+row.offsetHeight-popup.clientHeight;
  }
}
function showChoice(trigger) {
  closeChoice();
  const options = choiceSets.get(trigger.id);
  if (!options || trigger.disabled) return;
  trigger.focus({preventScroll:true});
  popup.setAttribute('aria-label',trigger.getAttribute('aria-label'));
  const rows = options.map(([value,label],i)=>{
    const row = document.createElement('div');
    row.className='opt'; row.id=trigger.id+'-opt-'+i; row.dataset.value=value;
    row.setAttribute('role','option'); row.setAttribute('aria-selected',String(value===trigger.value));
    const text = document.createElement('span'); text.textContent=label; row.append(text);
    row.insertAdjacentHTML('beforeend',icon('check'));
    return row;
  });
  popup.replaceChildren(...rows);
  popup.hidden=false; popup.scrollTop=0;
  trigger.setAttribute('aria-expanded','true');
  openChoice={trigger,options,index:-1,prefix:'',lastTyped:0};
  positionChoice();
  markOption(options.findIndex(([v])=>v===trigger.value),true);
}
function commitChoice(index) {
  if (!openChoice) return;
  const {trigger,options}=openChoice, id=trigger.id;
  const [value]=options[index];
  closeChoice();
  if (trigger.value!==value) {
    trigger.value=value;
    trigger.dispatchEvent(new Event('change',{bubbles:true}));
  }
  $(id)?.focus({preventScroll:true});
}
document.addEventListener('pointerdown',e=>{
  if (openChoice && !popup.contains(e.target) && !openChoice.trigger.contains(e.target)) closeChoice();
},true);
document.addEventListener('click',e=>{
  const row = e.target.closest('#choice-popup [role=option]');
  if (row && openChoice) { commitChoice(Array.from(popup.children).indexOf(row)); return; }
  const trigger = e.target.closest('button[role=combobox]');
  if (trigger && !trigger.disabled) {
    if (openChoice?.trigger===trigger) closeChoice(); else showChoice(trigger);
  }
});
popup.addEventListener('pointermove',e=>{
  const row=e.target.closest('[role=option]');
  if (row && e.pointerType!=='touch') markOption(Array.from(popup.children).indexOf(row));
});
// Keep DOM focus on the combobox during a click so focus/Tab navigation stays native.
popup.addEventListener('mousedown',e=>e.preventDefault());
document.addEventListener('focusin',e=>{
  if (openChoice && e.target!==openChoice.trigger) closeChoice();
});
document.addEventListener('keydown',e=>{
  const trigger=e.target.closest('button[role=combobox]');
  if (!trigger || trigger.disabled || e.ctrlKey || e.metaKey || e.isComposing) return;
  const key=e.key, menu=openChoice, typing=key.length===1 && key!==' ' && !e.altKey;
  if (key==='Tab') {closeChoice();return;}
  if (key==='Escape') {
    if (!menu) return;
    e.preventDefault();e.stopPropagation();closeChoice();return;
  }
  if (!['Enter',' ','ArrowDown','ArrowUp','Home','End'].includes(key) && !typing) return;
  e.preventDefault();e.stopPropagation();
  if (menu && (key==='Enter' || key===' ' || (e.altKey && key==='ArrowUp'))) {
    commitChoice(menu.index); return;
  }
  if (!menu) showChoice(trigger);
  if (!openChoice) return;
  const n=openChoice.options.length;
  if (key==='Home') markOption(0,true);
  else if (key==='End') markOption(n-1,true);
  else if (menu && (key==='ArrowDown'||key==='ArrowUp'))
    markOption(Math.max(0,Math.min(n-1,menu.index+(key==='ArrowDown'?1:-1))),true);
  else if (typing) {
    const now=performance.now(), letter=key.toLocaleLowerCase('ru');
    openChoice.prefix=(now-openChoice.lastTyped<650?openChoice.prefix:'')+letter;
    openChoice.lastTyped=now;
    const prefix=[...openChoice.prefix].every(c=>c===letter)?letter:openChoice.prefix;
    const start=prefix.length===1?openChoice.index+1:openChoice.index;
    for (let offset=0;offset<n;offset++) {
      const i=(start+offset)%n;
      if (openChoice.options[i][1].toLocaleLowerCase('ru').startsWith(prefix)) {markOption(i,true);break;}
    }
  }
},true);
document.addEventListener('scroll',e=>{if (e.target!==popup) schedulePlacement();},true);
window.addEventListener('resize',schedulePlacement);
window.addEventListener('blur',closeChoice);

 const checkMark=ok=>ok?'<span class=""circle-check"" role=""img"" aria-label=""Выбрано"">'+icon('check')+'</span>':'';
const button=(action,label,css='smallbtn',extra='')=>'<button type=""button"" data-action=""'+action+'"" class=""'+css+'"" '+extra+'>'+label+'</button>';
const section=(head,body,extra='')=>'<div class=""card flow '+extra+'"">'+head+body+'</div>';
const heading=(name,side='')=>'<div class=""cardhead""><h3>'+name+'</h3>'+side+'</div>';
function routeChoice(target,caption,subtitle){
  return '<button type=""button"" class=""choice route-choice"" data-action=""enter-'+target+'"">'+icon(target==='curves'?'curves':'layers')+'<span class=""choice-text""><strong>'+caption+'</strong><small>'+subtitle+'</small></span>'+icon('down','forward')+'</button>';
}

function visibleRows(p){return s.rows.filter(r=>p.scope==='both'||p.scope===String(r.role));}
function pickedRows(p){return visibleRows(p).filter(r=>!r.problem&&p.checked.has(r.id));}
function targets(p){return p.auto?roles.map((_,i)=>pickedRows(p).some(r=>r.role===i)):p.dest;}
function positive(value){if(!/^\d+$/.test(value))return 0;const n=Number(value);return Number.isSafeInteger(n)&&n>0&&n<=2147483647?n:0;}
const point=p=>p?'('+p.map(n=>number.format(n)).join(' / ')+')':'Не задана';
// Keep the array inputs intact when assigning just the original model curves.
const dimensions=p=>p.direct?[1,1]:p.counts.map(positive);
function stockValid(p){
  const v=p.stock.trim().replace(',','.');
  return /^[+-]?(?:\d+(?:\.\d*)?|\.\d+)$/.test(v)&&v.length<=32&&Number.isFinite(Number(v));
}
function error(p){
  if(s.selected<0)return 'Выберите CAM-операцию.';
  if(!s.roles.some(Boolean))return 'В этой операции NX не предоставляет Part или Blank Boundaries.';
  if(p.useStock&&!stockValid(p))return 'Введите припуск для Part, например 0,2 или -0,05.';
  if(s.page==='curves'?!s.geometry:!pickedRows(p).length)return s.page==='curves'?'Выберите кривые или кромки на модели.':'Отметьте хотя бы один исходный контур.';
  const [nx,ny]=dimensions(p);
  if(!nx||!ny||nx*ny>2147483647)return 'Введите положительные целые количества в пределах счётчика NX.';
  if(!s.points[0]&&(s.page==='boundaries'||nx>1||ny>1))return 'Укажите начало массива.';
  for(const [i,n] of [[1,nx],[2,ny]])if(n>1&&(!s.points[i]||s.points[i].every((v,k)=>v===s.points[0][k])))return 'Укажите следующую точку по '+(i===1?'X':'Y')+', отличную от начала.';
  if(nx>1&&ny>1){
    const x=s.points[1].map((v,i)=>v-s.points[0][i]),y=s.points[2].map((v,i)=>v-s.points[0][i]);
    if(Math.hypot(x[1]*y[2]-x[2]*y[1],x[2]*y[0]-x[0]*y[2],x[0]*y[1]-x[1]*y[0])===0)
      return 'Три точки лежат на одной прямой. Укажите другое направление.';
  }
  if(!targets(p).some(Boolean))return 'Отметьте Part Boundaries или Blank Boundaries.';
  return '';
}
function numbers(){
  const p=prefs(),issue=error(p);
  if(!p.direct){
    const [nx,ny]=dimensions(p),n=nx*ny;
    $('total').textContent='Позиций: '+(n&&n<=2147483647?number.format(n):'—');
    for(let i=0;i<2;i++)$('count-'+i).setAttribute('aria-invalid',String(!positive(p.counts[i])||n>2147483647));
  }
  if($('stock-value'))$('stock-value').setAttribute('aria-invalid',String(p.useStock&&!stockValid(p)));
  $('hint').textContent=issue||s.info||'';$('apply').disabled=!!issue;
}
function operation(){
  const choices=s.operations.map((name,i)=>[String(i),name]);
  if(s.selected<0)choices.unshift(['-1','Выбрать операцию']);
  return section(heading('Операция CAM'),boxSelect('operation','Операция CAM',choices,String(s.selected)));
}
function srcCard(p){
  const tabs=roles.concat('Оба набора').map((label,i)=>{
    const k=i===2?'both':String(i),off=i===2?!s.roles.every(Boolean):!s.roles[i];
    return button('scope-'+k,i===2?label:label+' <span class=""n"">'+s.rows.filter(row=>row.role===i).length+'</span>','','aria-pressed=""'+(p.scope===k)+'""'+flag(off,'disabled'));
  }).join('');
  const rows=visibleRows(p),valid=rows.filter(row=>!row.problem),selected=pickedRows(p);
  const list=rows.map(r=>'<label class=""source-row""><input type=""checkbox"" data-src=""'+r.id+'""'+flag(p.checked.has(r.id),'checked')+flag(!!r.problem,'disabled')+'><span><strong><span class=""boundary-number"">№'+r.ordinal+'</span> '+eText(r.label)+'</strong><span class=""data-sub"">'+
    (p.scope==='both'?roles[r.role]+' · ':'')+(r.problem?eText(r.problem):(r.closed?'Замкнутый':'Открытый')+' · Кривых: '+r.count)+'</span></span>'+(r.problem?'':'<span class=""mode-tag"">'+r.mode+'</span>')+'</label>').join('');
  return section(heading('Исходные границы',valid.length>1?button('all',selected.length===valid.length?'Снять все':'Выбрать все','text-btn'):''),
    '<div class=""segment source-tabs rulekeys"">'+tabs+'</div><div class=""contours"" id=""contour-list"">'+(list||'<p class=""empty"">'+(s.selected<0?'Выберите операцию.':'В этом наборе пока нет контуров.')+'</p>')+'</div>'+
    '<div id=""list-grip"" class=""list-grip"" tabindex=""0"" role=""separator"" aria-orientation=""horizontal"" aria-controls=""contour-list"" aria-label=""Высота списка границ"" title=""Потяните, чтобы изменить высоту списка""></div>');
}
function bindListGrip(){
  const grip=$('list-grip'),list=$('contour-list');
  const limit=()=>Math.min(16384,Math.max(128,window.innerHeight-100));
  const height=()=>Math.round(list.getBoundingClientRect().height);
  const updateAria=()=>{grip.setAttribute('aria-valuemin','48');grip.setAttribute('aria-valuemax',limit());grip.setAttribute('aria-valuenow',Math.max(48,height()));};
  function resize(h){
    listHeight=Math.round(Math.max(48,Math.min(limit(),h)));
    document.documentElement.style.setProperty('--list-height',listHeight+'px');updateAria();
  }
  let drag=null;
  grip.onpointerdown=e=>{
    if(e.button!==0||drag)return;
    grip.setPointerCapture(e.pointerId);drag={id:e.pointerId,y:e.clientY,h:height(),original:listHeight};e.preventDefault();
  };
  grip.onpointermove=e=>{if(drag&&e.pointerId===drag.id)resize(drag.h+e.clientY-drag.y);};
  grip.onpointerup=e=>{
    if(!drag||e.pointerId!==drag.id)return;
    if(e.clientY!==drag.y||listHeight!==drag.original){resize(drag.h+e.clientY-drag.y);send('list-height',String(listHeight));}
    drag=null;
  };
  grip.onlostpointercapture=()=>{
    if(!drag)return;
    listHeight=drag.original;drag=null;
    if(listHeight)document.documentElement.style.setProperty('--list-height',listHeight+'px');
    else document.documentElement.style.removeProperty('--list-height');
    updateAria();
  };
  grip.onkeydown=e=>{
    if(!['Home','End','ArrowUp','ArrowDown'].includes(e.key))return;
    e.preventDefault();
    resize(e.key==='Home'?48:e.key==='End'?limit():height()+(e.key==='ArrowDown'?16:-16));
    send('list-height',String(listHeight));
  };
  updateAria();
}
function curveCard(p){
  function row(label,value,action,caption){
    return '<div class=""step classic""><span class=""step-info"">'+checkMark(!!value)+'<span>'+label+(value?'<small>'+eText(value)+'</small>':'')+'</span></span>'+button(action,caption,'pick-btn smallbtn')+'</div>';
  }
  const mode='<div class=""segment source-tabs rulekeys curve-mode"" role=""group"" aria-label=""Как добавить кривые"">'+
    button('curve-array','Массив по X и Y','','aria-pressed=""'+!p.direct+'""')+
    button('curve-direct','Без массива','','aria-pressed=""'+p.direct+'""')+'</div>';
  const points=p.direct?'':s.points.map((v,i)=>row(['Начало','Следующая по X','Следующая по Y'][i],v?point(v):'','point-'+i,['Указать начало','Указать X','Указать Y'][i])).join('');
  return section(heading('Исходная геометрия'),mode+row('Кривые и кромки',s.geometry?'Выбрано: '+s.geometry:'','curves','Выбрать')+points);
}
function counts(p){
  const inputs=p.counts.map((v,i)=>'<label>По '+(i?'Y':'X')+' <input id=""count-'+i+'"" type=""text"" inputmode=""numeric"" maxlength=""12"" autocomplete=""off"" value=""'+eText(v)+'"" aria-label=""Количество по '+(i?'Y':'X')+'""></label>').join('');
  const points=s.page==='boundaries'?'<div class=""coord-rows"">'+s.points.map((v,i)=>'<div class=""point-row""><span class=""point-name"">'+axis[i]+'</span>'+checkMark(!!v)+'<span class=""point-val"">'+point(v)+'</span>'+button('point-'+i,v?'Изменить':'Указать','pick-btn smallbtn','aria-label=""'+axis[i]+'""')+'</div>').join('')+'</div>':'';
  return section(heading('Количество с учётом исходной позиции'),'<div class=""counts"">'+inputs+'<span class=""total"" id=""total""></span></div>'+points);
}
function boundaryCount(r){
  const n=s.existing[r],value=Number.isInteger(n)?number.format(n):'—';
  const hint=s.selected<0?'Выберите операцию':!s.roles[r]?'Набор недоступен в этой операции':
    n===null?'NX не вернул количество границ':'Границ в '+roles[r]+' до применения: '+value;
  return '<span class=""mode-tag boundary-count'+(n>0?' has-rows':'')+'"" title=""'+hint+'"" aria-label=""'+hint+'"">'+value+'</span>';
}
function sideRow(p,r,curves){
  const role=roles[r],selected=curves?[]:pickedRows(p).filter(row=>!p.auto||row.role===r);
  const openOnly=selected.length>0&&selected.every(row=>!row.closed);
  const options=[['auto','Авто',curves?'Для новых границ — по настройкам NX. Для существующих — без смены стороны.':'Сохранить сторону исходного контура.'],
    ['Inside',openOnly?'Left':'Inside','Внутри замкнутого контура или слева от открытого.'],
    ['Outside',openOnly?'Right':'Outside','Снаружи замкнутого контура или справа от открытого.']];
  return '<div class=""side-row"" id=""side-row-'+r+'""><span>Сторона '+role+'</span>'+
    '<div class=""segment rulekeys"" role=""group"" aria-label=""Сторона инструмента '+role+'"">'+
    options.map(([value,label,tip])=>button('side-'+r+'-'+value,label,'','title=""'+tip+'"" aria-pressed=""'+(p.sides[r]===value)+'""')).join('')+'</div></div>';
}
function positionTokens(p){
  const active=targets(p);
  return p.modes.map((m,r)=>m==='TANTO'&&active[r]&&s.roles[r]&&p.sides[r]!=='auto'?m+'/'+p.sides[r]:m);
}
function destination(p){
  const curves=s.page==='curves',active=targets(p);
  const route=curves?'':boxSelect('route-mode','Назначение границ',[['inherit','Как в операции'],['custom','Выбрать вручную']],p.auto?'inherit':'custom',true);
  let rows=curves?'<div class=""step""><span class=""step-info"">'+checkMark(!!s.plane)+'<span>Плоскость</span><span class=""value"" title=""'+eText(s.plane)+'"">'+eText(s.plane||'Автоматически')+'</span></span>'+
    (s.plane?button('auto-plane','Авто','pick-btn smallbtn'):'')+button('plane','Выбрать плоскость','pick-btn smallbtn')+'</div>':'';
  roles.forEach((role,r)=>{
    if(!active[r]||!s.roles[r]||p.modes[r]!=='TANTO')p.sides[r]='auto';
    if(p.auto&&!active[r])return;
    const off=!s.roles[r]||!active[r],label=p.auto?'<span class=""role-label"">'+role+' Boundaries</span>':
      '<label class=""checkrow""><input type=""checkbox"" data-dest=""'+r+'""'+flag(active[r],'checked')+flag(!s.roles[r],'disabled')+'>'+
      '<span>'+role+' Boundaries</span>'+(curves?boundaryCount(r):'')+'</label>';
    const pos=curves?'<div class=""position-pair rulekeys"" role=""group"" aria-label=""Положение '+role+'"">'+['ON','TANTO'].map(k=>button('pos-'+r+'-'+k,k,'','aria-pressed=""'+(p.modes[r]===k)+'""'+flag(off,'disabled'))).join('')+'</div>':
      boxSelect('mode-'+r,'Положение контура '+role,[['source','Из контура'],['ON','ON'],['TANTO','TANTO']],p.modes[r],true,off);
    rows+='<div class=""dest-row"">'+label+pos+'</div>';
    if(!off&&p.modes[r]==='TANTO')rows+=sideRow(p,r,curves);
  });
  if(active.some((on,r)=>{
    if(!on||p.modes[r]!=='TANTO')return false;
    if(curves)return true;
    const src=pickedRows(p).filter(x=>!p.auto||x.role===r);
    return src.some(x=>x.closed)&&src.some(x=>!x.closed);
  }))
    rows+='<p class=""side-help"">Для открытого контура Inside означает Left, Outside — Right.</p>';
  if(!active[0]||!s.stockUnit)p.useStock=false;
  if(s.stockUnit){
    rows+='<div class=""stock-row""><label class=""checkrow"" title=""Для каждого элемента выбранных контуров Part и их копий"">'+
      '<input id=""use-stock"" type=""checkbox""'+flag(p.useStock,'checked')+flag(!active[0],'disabled')+'><span>Припуск Part</span></label>'+
      '<label class=""stock-field""><input id=""stock-value"" class=""stock-value"" type=""text"" inputmode=""decimal"" maxlength=""32"" autocomplete=""off"" '+
      'aria-label=""Припуск Part, '+eText(s.stockUnit)+'"" value=""'+eText(p.stock)+'""'+flag(!p.useStock,'disabled')+'>'+eText(s.stockUnit)+'</label></div>';
  }
  if(curves){
    const names=roles.filter((_,i)=>active[i]).join(' и ');
    rows+='<label class=""checkrow replace-curves""><input id=""replace-curves"" type=""checkbox""'+flag(p.replace,'checked')+flag(!names,'disabled')+
      '><span>Удалить существующие кривые<small>'+(names?'Только из '+names+'. Кривые на модели останутся.':'Сначала отметьте Part или Blank.')+'</small></span></label>';
  }else rows+='<p class=""route-note"">Плоскость и тип Open/Closed берутся из исходной границы.</p>';
  return section(heading(curves?'Границы операции':'Куда добавить',route),rows,'routing');
}
function render(){
  const oldList=$('contour-list'),oldScroll=oldList?oldList.scrollTop:0;
  closeChoice();choiceSets.clear();
  const home=s.page==='menu',report=s.page==='report';
  document.body.dataset.page=s.page;$('workspace').className=home?'is-home':'';
  $('dialog').hidden=report;$('report-dialog').hidden=!report;
  if(report){
    $('report-heading').textContent=s.heading;$('report-summary').textContent=s.summary;$('report-text').textContent=s.text;return;
  }
  if(home){
    $('panel').innerHTML='<h1>Что добавить?</h1>'+routeChoice('curves','Кривые с модели','Кривые и кромки по одной или массивом.')+
      routeChoice('boundaries','Границы из операции','Взять уже назначенные кривые из Part или Blank.')+(s.notice?'<p class=""hint"">'+eText(s.notice)+'</p>':'');
    $('actions').replaceChildren();return;
  }
  const p=prefs(),curves=s.page==='curves';
  $('panel').innerHTML='<h1>'+(curves?'Кривые с модели':'Массив границ операции')+'</h1>'+operation()+(curves?curveCard(p):srcCard(p))+
    (p.direct?'':counts(p))+destination(p)+'<p id=""hint"" class=""hint"" aria-live=""polite""></p>';
  $('actions').innerHTML=button('home','Назад','btn left')+button('close','Закрыть','btn')+button('apply',p.replace?'Заменить границы':'Добавить в операцию','btn export','id=""apply""');numbers();
  if(!curves){
    const list=$('contour-list');list.dataset.group=[s.selected,s.rev,p.scope].join('/');
    if(oldList&&oldList.dataset.group===list.dataset.group)list.scrollTop=oldScroll;
    bindListGrip();
  }
}
document.addEventListener('click',e=>{
  const b=e.target.closest('[data-action]');if(!b||b.disabled||busy)return;
  const a=b.dataset.action;
  if(a==='close'||a==='copy'){send(a==='copy'?'copyreport':'close');return;}
  if(a.startsWith('enter-')){run('enter',a.slice(6));return;}
  if(a==='home'){run('home');return;}
  const p=prefs();
  if(s.page==='curves'&&(a==='curve-direct'||a==='curve-array')){
    p.direct=a==='curve-direct';render();
    $('panel').querySelector('[data-action=""'+a+'""]').focus({preventScroll:true});return;
  }
  if(a.startsWith('scope-')){p.scope=a.slice(6);s.notice='';render();return;}
  if(a.startsWith('pos-')||a.startsWith('side-')){
    const [kind,r,value]=a.split('-');
    if(kind==='pos')p.modes[r]=value;
    else if(targets(p)[r]&&p.modes[r]==='TANTO')p.sides[r]=value;
    render();$('panel').querySelector('[data-action=""'+a+'""]')?.focus({preventScroll:true});return;
  }
  if(a==='all'){const rows=visibleRows(p).filter(r=>!r.problem),remove=rows.every(r=>p.checked.has(r.id));rows.forEach(r=>remove?p.checked.delete(r.id):p.checked.add(r.id));render();return;}
  if(a.startsWith('point-')){run('point',[a.slice(6),...p.counts.map(v=>positive(v)>1?'1':'0')].join(','));return;}
  if(a==='apply'){
    if(!error(p))run(s.page==='curves'&&p.replace?'replace':'apply',
      [...dimensions(p),p.auto?1:0,...p.dest.map(v=>v?1:0),...positionTokens(p),pickedRows(p).map(r=>r.id).join(','),
       ...(p.useStock?[p.stock.trim()]:[])].join(';'));
    return;
  }
  run(a);
});
document.addEventListener('change',e=>{
  const t=e.target;if(busy)return;const p=prefs();s.notice='';
  if(t.id==='operation'){if(t.value!=='-1')run('operation',t.value);return;}
  if(t.id==='route-mode'){if(p.auto&&t.value==='custom')p.dest=targets(p);p.auto=t.value==='inherit';}
  else if(t.id.startsWith('mode-'))p.modes[Number(t.id.slice(5))]=t.value;
  else if(t.id==='use-stock')p.useStock=t.checked;
  else if(t.id==='replace-curves')p.replace=t.checked;
  else if(t.dataset.dest!==undefined){
    p.dest[Number(t.dataset.dest)]=t.checked;
    if(!p.dest.some(Boolean))p.replace=false;
  }
  else if(t.dataset.src!==undefined)t.checked?p.checked.add(Number(t.dataset.src)):p.checked.delete(Number(t.dataset.src));
  else return;
  render();
  if(t.id==='use-stock'){
    const field=$(p.useStock?'stock-value':'use-stock');
    field.focus({preventScroll:true});if(p.useStock)field.select();
  }
  if(t.id==='replace-curves')$('replace-curves').focus({preventScroll:true});
});
document.addEventListener('input',e=>{
  const t=e.target;if(busy)return;
  if(t.id==='stock-value')prefs().stock=t.value;
  else if(t.id.startsWith('count-'))prefs().counts[Number(t.id.slice(-1))]=t.value;
  else return;
  s.notice='';numbers();
});
let pressX=null;
document.addEventListener('pointerdown',e=>{pressX=e.clientX;
  if(e.button!==0)return;
  const edge=e.target.closest('[data-size]');
  if(edge){e.preventDefault();send('size',edge.dataset.size);}
  else if(e.target.closest('.bar')&&!e.target.closest('button')){e.preventDefault();send('drag');}
});
document.addEventListener('focusin',e=>{if(e.target.id?.startsWith('count-'))e.target.select();});
document.addEventListener('click',e=>{if(e.target.id?.startsWith('count-')&&(pressX==null||Math.abs(e.clientX-pressX)<4))e.target.select();});
document.addEventListener('keydown',e=>{
  if(e.defaultPrevented||busy)return;
  if(e.key==='Escape'){e.preventDefault();if(s.page==='menu'||s.page==='report')send('close');else run('home');return;}
  if((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==='v'&&e.target.matches('.counts input,.stock-value')){e.preventDefault();send('paste');}
  if((e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==='c'&&getSelection().toString()){e.preventDefault();send('copy',getSelection().toString());}
});
let noticeTimer;
function showNotice(text,duration){
  clearTimeout(noticeTimer);
  const box=$('notice');box.textContent=text;box.classList.toggle('show',!!text);
  if(text)noticeTimer=setTimeout(()=>box.classList.remove('show'),duration);
}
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

const wv=backgroundOption('PATTERN_CURVE — @VERSION@','#close-x',enabled=>send('wv',enabled?'1':'0'));
window.chrome.webview.addEventListener('message',event=>{
  const next=JSON.parse(event.data);
  if('wv' in next){wv.update(next.wv);return;}
  if('wvResult' in next){wv.result(next.wvResult);return;}
  if(next.wvOpen){wv.open();return;}
  if('paste' in next){const t=document.activeElement;if(t.matches('.counts input,.stock-value')){t.setRangeText(next.paste,t.selectionStart,t.selectionEnd,'end');t.dispatchEvent(new Event('input',{bubbles:true}));}return;}
  if('copied' in next){showNotice(next.copied?'Отчёт скопирован':'Не удалось открыть буфер обмена.',1700);return;}
  const scroll=s.page===next.page?$('panel').scrollTop:0;
  if((s.page==='curves'||s.page==='boundaries')&&next.page!==s.page){
    const old=prefs();old.useStock=false;old.sides=['auto','auto'];
  }
  if(s.page==='curves'&&next.page!=='curves')prefs().replace=false;
  s=next;busy=false;document.body.removeAttribute('aria-busy');render();$('panel').scrollTop=scroll;
  showNotice(s.page==='menu'?'':s.notice,6000);
  if(starting){starting=false;afterLayout('opened');}
});
// An off-screen WebView may delay animation frames. A prepared DOM is sufficient
// for the native menu handshake. Allow visible pages one paint before the swap.
function afterLayout(event){
  let sent=false;
  const finish=()=>{if(!sent){sent=true;send(event);}};
  requestAnimationFrame(()=>requestAnimationFrame(finish));
  setTimeout(finish,90);
}
render();if(starting)send('ready');else afterLayout('ready');
</script></body></html>";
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
        private const string LoaderBase64=@"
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
D29MJBBmD29UJCBmD29cJDBIg8RIQVlBWFpZ/+DMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzM
zMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzM
zMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzM
zMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzMzM
AAAAAAAAAAB4+AGAAQAAANBCAIABAAAAsEIAgAEAAABVbmtub3duIGV4Y2VwdGlvbgAAAAAAAADw+AGAAQAAANBCAIABAAAAsEIAgAEAAABiYWQgYWxsb2NhdGlvbgAA
cPkBgAEAAADQQgCAAQAAALBCAIABAAAAYmFkIGFycmF5IG5ldyBsZW5ndGgAAAAA+PkBgAEAAAAgRACAAQAAAAAAAAAAAAAASwBFAFIATgBFAEwAMwAyAC4ARABMAEwA
AAAAAAAAAABBY3F1aXJlU1JXTG9ja0V4Y2x1c2l2ZQBSZWxlYXNlU1JXTG9ja0V4Y2x1c2l2ZQAAAAAAAAAAAEABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABAMAKAAQAAAAAAAAAAAAAAAAAAAAAAAAD4AQKAAQAAAAACAoABAAAA
qAACgAEAAABUAAAAAAAAAAAFAQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIAgKAAQAAABACAoABAAAAGAICgAEAAAAgAgKAAQAAACgCAoABAAAA
/////////////////////wAAAAAAAAAAAAAAAAAAAAD//v/9//7//P/+//3//v/7GRIZCxkSGQQZEhkLGRIZACkAAIABAAAAAAAAAAAAAAAAAAAAAAAAAA8AAAAAAAAA
IAWTGQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAApAACAAQAAAAAAAAAAAAAAAAAAAAAAAAAPAAAAAAAAACAFkxkAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAHBlAIABAAAA
EGkAgAEAAAAAAAAAAAAAALBpAIABAAAAAAAAAAAAAAAgwACAAQAAAFDAAIABAAAAkGkAgAEAAACgaQCAAQAAANDEAIABAAAAIMUAgAEAAACQxQCAAQAAALDFAIABAAAA
AAAAAAAAAADwaQCAAQAAAMDFAIABAAAAAMYAgAEAAADwzACAAQAAADDNAIABAAAAcM8AgAEAAACgzwCAAQAAAMDPAIABAAAAAAAAAAAAAAAAAAAAAAAAAKBqAIABAAAA
AAAAAAAAAABAagCAAQAAAAAAAAAAAAAAAGoAgAEAAABwaQCAAQAAAIBpAIABAAAAMGkAgAEAAABgaQCAAQAAAG0AcwBjAG8AcgBlAGUALgBkAGwAbAAAAENvckV4aXRQ
cm9jZXNzAAAiBZMZAAAAAAAAAAAAAAAAAAAAAAEAAAAQFQIAIAAAAAAAAAAFAAAAIgWTGQEAAAAsFQIAAAAAAAAAAAABAAAAOBUCADAAAAAAAAAABQAAACIFkxkBAAAA
LBUCAAAAAAAAAAAAAQAAAMgVAgAoAAAAAAAAAAEAAAAiBZMZAQAAACwVAgAAAAAAAAAAAAAAAAAAAAAAIAAAAAAAAAABAAAAAAAAAAAAAAAFAADACwAAAAAAAAAAAAAA
HQAAwAQAAAAAAAAAAAAAAJYAAMAEAAAAAAAAAAAAAACNAADACAAAAAAAAAAAAAAAjgAAwAgAAAAAAAAAAAAAAI8AAMAIAAAAAAAAAAAAAACQAADACAAAAAAAAAAAAAAA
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
kH8BgAEAAAAIAAAAAAAAAFCEAYABAAAAFQAAAAAAAABfX2Jhc2VkKAAAAAAAAAAAX19jZGVjbABfX3Bhc2NhbAAAAAAAAAAAX19zdGRjYWxsAAAAAAAAAF9fdGhpc2Nh
bGwAAAAAAABfX2Zhc3RjYWxsAAAAAAAAX192ZWN0b3JjYWxsAAAAAF9fY2xyY2FsbAAAAF9fZWFiaQAAAAAAAF9fc3dpZnRfMQAAAAAAAABfX3N3aWZ0XzIAAAAAAAAA
X19zd2lmdF8zAAAAAAAAAF9fcHRyNjQAX19yZXN0cmljdAAAAAAAAF9fdW5hbGlnbmVkAAAAAAByZXN0cmljdCgAAAAgbmV3AAAAAAAAAAAgZGVsZXRlAD0AAAA+PgAA
PDwAACEAAAA9PQAAIT0AAFtdAAAAAAAAb3BlcmF0b3IAAAAALT4AACoAAAArKwAALS0AAC0AAAArAAAAJgAAAC0+KgAvAAAAJQAAADwAAAA8PQAAPgAAAD49AAAsAAAA
KCkAAH4AAABeAAAAfAAAACYmAAB8fAAAKj0AACs9AAAtPQAALz0AACU9AAA+Pj0APDw9ACY9AAB8PQAAXj0AAGB2ZnRhYmxlJwAAAAAAAABgdmJ0YWJsZScAAAAAAAAA
YHZjYWxsJwBgdHlwZW9mJwAAAAAAAAAAYGxvY2FsIHN0YXRpYyBndWFyZCcAAAAAYHN0cmluZycAAAAAAAAAAGB2YmFzZSBkZXN0cnVjdG9yJwAAAAAAAGB2ZWN0b3Ig
ZGVsZXRpbmcgZGVzdHJ1Y3RvcicAAAAAYGRlZmF1bHQgY29uc3RydWN0b3IgY2xvc3VyZScAAABgc2NhbGFyIGRlbGV0aW5nIGRlc3RydWN0b3InAAAAAGB2ZWN0b3Ig
Y29uc3RydWN0b3IgaXRlcmF0b3InAAAAYHZlY3RvciBkZXN0cnVjdG9yIGl0ZXJhdG9yJwAAAABgdmVjdG9yIHZiYXNlIGNvbnN0cnVjdG9yIGl0ZXJhdG9yJwAAAAAA
YHZpcnR1YWwgZGlzcGxhY2VtZW50IG1hcCcAAAAAAABgZWggdmVjdG9yIGNvbnN0cnVjdG9yIGl0ZXJhdG9yJwAAAAAAAAAAYGVoIHZlY3RvciBkZXN0cnVjdG9yIGl0
ZXJhdG9yJwBgZWggdmVjdG9yIHZiYXNlIGNvbnN0cnVjdG9yIGl0ZXJhdG9yJwAAYGNvcHkgY29uc3RydWN0b3IgY2xvc3VyZScAAAAAAABgdWR0IHJldHVybmluZycA
YEVIAGBSVFRJAAAAAAAAAGBsb2NhbCB2ZnRhYmxlJwBgbG9jYWwgdmZ0YWJsZSBjb25zdHJ1Y3RvciBjbG9zdXJlJwAgbmV3W10AAAAAAAAgZGVsZXRlW10AAAAAAAAA
YG9tbmkgY2FsbHNpZycAAGBwbGFjZW1lbnQgZGVsZXRlIGNsb3N1cmUnAAAAAAAAYHBsYWNlbWVudCBkZWxldGVbXSBjbG9zdXJlJwAAAABgbWFuYWdlZCB2ZWN0b3Ig
Y29uc3RydWN0b3IgaXRlcmF0b3InAAAAYG1hbmFnZWQgdmVjdG9yIGRlc3RydWN0b3IgaXRlcmF0b3InAAAAAGBlaCB2ZWN0b3IgY29weSBjb25zdHJ1Y3RvciBpdGVy
YXRvcicAAABgZWggdmVjdG9yIHZiYXNlIGNvcHkgY29uc3RydWN0b3IgaXRlcmF0b3InAAAAAABgZHluYW1pYyBpbml0aWFsaXplciBmb3IgJwAAAAAAAGBkeW5hbWlj
IGF0ZXhpdCBkZXN0cnVjdG9yIGZvciAnAAAAAAAAAABgdmVjdG9yIGNvcHkgY29uc3RydWN0b3IgaXRlcmF0b3InAAAAAAAAYHZlY3RvciB2YmFzZSBjb3B5IGNvbnN0
cnVjdG9yIGl0ZXJhdG9yJwAAAAAAAAAAYG1hbmFnZWQgdmVjdG9yIGNvcHkgY29uc3RydWN0b3IgaXRlcmF0b3InAAAAAAAAYGxvY2FsIHN0YXRpYyB0aHJlYWQgZ3Vh
cmQnAAAAAABvcGVyYXRvciAiIiAAAAAAb3BlcmF0b3IgY29fYXdhaXQAAAAAAAAAb3BlcmF0b3I8PT4AAAAAACBUeXBlIERlc2NyaXB0b3InAAAAAAAAACBCYXNlIENs
YXNzIERlc2NyaXB0b3IgYXQgKAAAAAAAIEJhc2UgQ2xhc3MgQXJyYXknAAAAAAAAIENsYXNzIEhpZXJhcmNoeSBEZXNjcmlwdG9yJwAAAAAgQ29tcGxldGUgT2JqZWN0
IExvY2F0b3InAAAAAAAAAGBhbm9ueW1vdXMgbmFtZXNwYWNlJwAAAAAAAAAAAAAAIIUBgAEAAABghQGAAQAAAJiFAYABAAAA0IUBgAEAAAAghgGAAQAAAICGAYABAAAA
0IYBgAEAAAAQhwGAAQAAAFCHAYABAAAAkIcBgAEAAADQhwGAAQAAABCIAYABAAAAYIgBgAEAAADAiAGAAQAAABCJAYABAAAAYIkBgAEAAAB4iQGAAQAAAJCJAYABAAAA
qIkBgAEAAADAiQGAAQAAAAiKAYABAAAAAAAAAAAAAABhAHAAaQAtAG0AcwAtAHcAaQBuAC0AYwBvAHIAZQAtAGQAYQB0AGUAdABpAG0AZQAtAGwAMQAtADEALQAxAAAA
YQBwAGkALQBtAHMALQB3AGkAbgAtAGMAbwByAGUALQBmAGkAbABlAC0AbAAxAC0AMgAtADQAAABhAHAAaQAtAG0AcwAtAHcAaQBuAC0AYwBvAHIAZQAtAGYAaQBsAGUA
LQBsADEALQAyAC0AMgAAAGEAcABpAC0AbQBzAC0AdwBpAG4ALQBjAG8AcgBlAC0AbABvAGMAYQBsAGkAegBhAHQAaQBvAG4ALQBsADEALQAyAC0AMQAAAAAAAAAAAAAA
YQBwAGkALQBtAHMALQB3AGkAbgAtAGMAbwByAGUALQBsAG8AYwBhAGwAaQB6AGEAdABpAG8AbgAtAG8AYgBzAG8AbABlAHQAZQAtAGwAMQAtADIALQAwAAAAAAAAAAAA
YQBwAGkALQBtAHMALQB3AGkAbgAtAGMAbwByAGUALQBwAHIAbwBjAGUAcwBzAHQAaAByAGUAYQBkAHMALQBsADEALQAxAC0AMgAAAAAAAABhAHAAaQAtAG0AcwAtAHcA
aQBuAC0AYwBvAHIAZQAtAHMAdAByAGkAbgBnAC0AbAAxAC0AMQAtADAAAAAAAAAAYQBwAGkALQBtAHMALQB3AGkAbgAtAGMAbwByAGUALQBzAHkAbgBjAGgALQBsADEA
LQAyAC0AMAAAAAAAAAAAAGEAcABpAC0AbQBzAC0AdwBpAG4ALQBjAG8AcgBlAC0AcwB5AHMAaQBuAGYAbwAtAGwAMQAtADIALQAxAAAAAABhAHAAaQAtAG0AcwAtAHcA
aQBuAC0AYwBvAHIAZQAtAHcAaQBuAHIAdAAtAGwAMQAtADEALQAwAAAAAAAAAAAAYQBwAGkALQBtAHMALQB3AGkAbgAtAGMAbwByAGUALQB4AHMAdABhAHQAZQAtAGwA
MgAtADEALQAwAAAAAAAAAGEAcABpAC0AbQBzAC0AdwBpAG4ALQByAHQAYwBvAHIAZQAtAG4AdAB1AHMAZQByAC0AdwBpAG4AZABvAHcALQBsADEALQAxAC0AMAAAAAAA
YQBwAGkALQBtAHMALQB3AGkAbgAtAHMAZQBjAHUAcgBpAHQAeQAtAHMAeQBzAHQAZQBtAGYAdQBuAGMAdABpAG8AbgBzAC0AbAAxAC0AMQAtADAAAAAAAAAAAAAAAAAA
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
SgB1AG4AAABKAHUAbAAAAEEAdQBnAAAAUwBlAHAAAABPAGMAdAAAAE4AbwB2AAAARABlAGMAAABKAGEAbgB1AGEAcgB5AAAARgBlAGIAcgB1AGEAcgB5AAAAAAAAAAAA
TQBhAHIAYwBoAAAAAAAAAEEAcAByAGkAbAAAAAAAAABKAHUAbgBlAAAAAAAAAAAASgB1AGwAeQAAAAAAAAAAAEEAdQBnAHUAcwB0AAAAAABTAGUAcAB0AGUAbQBiAGUA
cgAAAAAAAABPAGMAdABvAGIAZQByAAAATgBvAHYAZQBtAGIAZQByAAAAAAAAAAAARABlAGMAZQBtAGIAZQByAAAAAABBAE0AAAAAAFAATQAAAAAAAAAAAE0ATQAvAGQA
ZAAvAHkAeQAAAAAAAAAAAGQAZABkAGQALAAgAE0ATQBNAE0AIABkAGQALAAgAHkAeQB5AHkAAABIAEgAOgBtAG0AOgBzAHMAAAAAAAAAAABlAG4ALQBVAFMAAAAAAAAA
AQAAABYAAAACAAAAAgAAAAMAAAACAAAABAAAABgAAAAFAAAADQAAAAYAAAAJAAAABwAAAAwAAAAIAAAADAAAAAkAAAAMAAAACgAAAAcAAAALAAAACAAAAAwAAAAWAAAA
DQAAABYAAAAPAAAAAgAAABAAAAANAAAAEQAAABIAAAASAAAAAgAAACEAAAANAAAANQAAAAIAAABBAAAADQAAAEMAAAACAAAAUAAAABEAAABSAAAADQAAAFMAAAANAAAA
VwAAABYAAABZAAAACwAAAGwAAAANAAAAbQAAACAAAABwAAAAHAAAAHIAAAAJAAAAgAAAAAoAAACBAAAACgAAAIIAAAAJAAAAgwAAABYAAACEAAAADQAAAJEAAAApAAAA
ngAAAA0AAAChAAAAAgAAAKQAAAALAAAApwAAAA0AAAC3AAAAEQAAAM4AAAACAAAA1wAAAAsAAABZBAAAKgAAABgHAAAMAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIAAgACAAIAAgACAAIAAgACAAKAAoACgAKAAoACAAIAAgACAAIAAgACAAIAAgACAA
IAAgACAAIAAgACAAIAAgAEgAEAAQABAAEAAQABAAEAAQABAAEAAQABAAEAAQABAAhACEAIQAhACEAIQAhACEAIQAhAAQABAAEAAQABAAEAAQAIEAgQCBAIEAgQCBAAEA
AQABAAEAAQABAAEAAQABAAEAAQABAAEAAQABAAEAAQABAAEAAQAQABAAEAAQABAAEACCAIIAggCCAIIAggACAAIAAgACAAIAAgACAAIAAgACAAIAAgACAAIAAgACAAIA
AgACAAIAEAAQABAAEAAgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAACAgYKDhIWGh4iJiouMjY6P
kJGSk5SVlpeYmZqbnJ2en6ChoqOkpaanqKmqq6ytrq+wsbKztLW2t7i5uru8vb6/wMHCw8TFxsfIycrLzM3Oz9DR0tPU1dbX2Nna29zd3t/g4eLj5OXm5+jp6uvs7e7v
8PHy8/T19vf4+fr7/P3+/wABAgMEBQYHCAkKCwwNDg8QERITFBUWFxgZGhscHR4fICEiIyQlJicoKSorLC0uLzAxMjM0NTY3ODk6Ozw9Pj9AYWJjZGVmZ2hpamtsbW5v
cHFyc3R1dnd4eXpbXF1eX2BhYmNkZWZnaGlqa2xtbm9wcXJzdHV2d3h5ent8fX5/gIGCg4SFhoeIiYqLjI2Oj5CRkpOUlZaXmJmam5ydnp+goaKjpKWmp6ipqqusra6v
sLGys7S1tre4ubq7vL2+v8DBwsPExcbHyMnKy8zNzs/Q0dLT1NXW19jZ2tvc3d7f4OHi4+Tl5ufo6err7O3u7/Dx8vP09fb3+Pn6+/z9/v+AgYKDhIWGh4iJiouMjY6P
kJGSk5SVlpeYmZqbnJ2en6ChoqOkpaanqKmqq6ytrq+wsbKztLW2t7i5uru8vb6/wMHCw8TFxsfIycrLzM3Oz9DR0tPU1dbX2Nna29zd3t/g4eLj5OXm5+jp6uvs7e7v
8PHy8/T19vf4+fr7/P3+/wABAgMEBQYHCAkKCwwNDg8QERITFBUWFxgZGhscHR4fICEiIyQlJicoKSorLC0uLzAxMjM0NTY3ODk6Ozw9Pj9AQUJDREVGR0hJSktMTU5P
UFFSU1RVVldYWVpbXF1eX2BBQkNERUZHSElKS0xNTk9QUVJTVFVWV1hZWnt8fX5/gIGCg4SFhoeIiYqLjI2Oj5CRkpOUlZaXmJmam5ydnp+goaKjpKWmp6ipqqusra6v
sLGys7S1tre4ubq7vL2+v8DBwsPExcbHyMnKy8zNzs/Q0dLT1NXW19jZ2tvc3d7f4OHi4+Tl5ufo6err7O3u7/Dx8vP09fb3+Pn6+/z9/v8AACAAIAAgACAAIAAgACAA
IAAgACgAKAAoACgAKAAgACAAIAAgACAAIAAgACAAIAAgACAAIAAgACAAIAAgACAAIABIABAAEAAQABAAEAAQABAAEAAQABAAEAAQABAAEAAQAIQAhACEAIQAhACEAIQA
hACEAIQAEAAQABAAEAAQABAAEACBAYEBgQGBAYEBgQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBEAAQABAAEAAQABAAggGCAYIBggGCAYIB
AgECAQIBAgECAQIBAgECAQIBAgECAQIBAgECAQIBAgECAQIBAgECARAAEAAQABAAIAAgACAAIAAgACAAKAAgACAAIAAgACAAIAAgACAAIAAgACAAIAAgACAAIAAgACAA
IAAgACAAIAAgACAAIAAgACAACAAQABAAEAAQABAAEAAQABAAEAASARAAEAAwABAAEAAQABAAFAAUABAAEgEQABAAEAAUABIBEAAQABAAEAAQAAEBAQEBAQEBAQEBAQEB
AQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEQAAEBAQEBAQEBAQEBAQEBAgECAQIBAgECAQIBAgECAQIBAgECAQIBAgECAQIBAgECAQIBAgECAQIBAgECAQIB
EAACAQIBAgECAQIBAgECAQIBAQEAAAAAUJsBgAEAAAAQhwGAAQAAAHiJAYABAAAAYQBwAGkALQBtAHMALQB3AGkAbgAtAGMAbwByAGUALQBmAGkAYgBlAHIAcwAtAGwA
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
RQBCAFcAZQBiAFYAaQBlAHcAAAAAAAAARQBCAFcAZQBiAFYAaQBlAHcAXAB4ADYANABcAEUAbQBiAGUAZABkAGUAZABCAHIAbwB3AHMAZQByAFcAZQBiAFYAaQBlAHcA
LgBkAGwAbAAAAHsARgAzADAAMQA3ADIAMgA2AC0ARgBFADIAQQAtADQAMgA5ADUALQA4AEIARABGAC0AMAAwAEMAMwBBADkAQQA3AEUANABDADUAfQAAAHsAMgBDAEQA
OABBADAAMAA3AC0ARQAxADgAOQAtADQAMAA5AEQALQBBADIAQwA4AC0AOQBBAEYANABFAEYAMwBDADcAMgBBAEEAfQAAAHsAMABEADUAMABCAEYARQBDAC0AQwBEADYA
QQAtADQARgA5AEEALQA5ADYANABDAC0AQwA3ADQAMQA2AEUAMwBBAEMAQgAxADAAfQAAAHsANgA1AEMAMwA1AEIAMQA0AC0ANgBDADEARAAtADQAMQAyADIALQBBAEMA
NAA2AC0ANwAxADQAOABDAEMAOQBEADYANAA5ADcAfQAAAHsAQgBFADUAOQBFADgARgBEAC0AMAA4ADkAQQAtADQAMQAxAEIALQBBADMAQgAwAC0AMAA1ADEARAA5AEUA
NAAxADcAOAAxADgAfQAAAFMAbwBmAHQAdwBhAHIAZQBcAE0AaQBjAHIAbwBzAG8AZgB0AFwARQBkAGcAZQBVAHAAZABhAHQAZQBcAEMAbABpAGUAbgB0AHMAXAB7ADUA
NgBFAEIAMQA4AEYAOAAtAEIAMAAwADgALQA0AEMAQgBEAC0AQgA2AEQAMgAtADgAQwA5ADcARgBFADcARQA5ADAANgAyAH0AAAAAAAAAAABTAG8AZgB0AHcAYQByAGUA
XABNAGkAYwByAG8AcwBvAGYAdABcAEUAZABnAGUAVQBwAGQAYQB0AGUAXABDAGwAaQBlAG4AdABTAHQAYQB0AGUAXAAAAAAAYgBlAHQAYQAAAGQAZQB2AAAAYwBhAG4A
YQByAHkAAABpAG4AdABlAHIAbgBhAGwAAABcAAAAV2ViVmlldzI6IEZhaWxlZCB0byBmaW5kIHRoZSBhcHAgZXhlIHBhdGguCgBXZWJWaWV3MjogRmFpbGVkIHRvIGZp
bmQgdGhlIFdlYlZpZXcyIGNsaWVudCBkbGwgYXQ6IAAKAEdldEZpbGVWZXJzaW9uSW5mb1NpemVXAEdldEZpbGVWZXJzaW9uSW5mb1cAVmVyUXVlcnlWYWx1ZVcAAFwA
UwB0AHIAaQBuAGcARgBpAGwAZQBJAG4AZgBvAFwAMAA0ADAAOQAwADQAQgAwAFwAUAByAG8AZAB1AGMAdABWAGUAcgBzAGkAbwBuAAAAAABMOaIO5pbjSo+ahHOr7zcy
IAAAAFdlYlZpZXcyOiBGYWlsZWQgdG8gZmluZCBhbiBpbnN0YWxsZWQgV2ViVmlldzIgcnVudGltZSBvciBub24tc3RhYmxlIE1pY3Jvc29mdCBFZGdlIGluc3RhbGxh
dGlvbi4KAACfU43En+McRK5oH2blcL3FV2ViVmlldzI6IHNraXBwZWQgaW5hY2Nlc3NpYmxlIABhAHAAaQAtAG0AcwAtAHcAaQBuAC0AYwBvAHIAZQAtAHYAZQByAHMA
aQBvAG4ALQBsADEALQAxAC0AMAAuAGQAbABsAAAAdgBlAHIAcwBpAG8AbgAuAGQAbABsAAAATQBpAGMAcgBvAHMAbwBmAHQALgBXAGUAYgBWAGkAZQB3ADIAUgB1AG4A
dABpAG0AZQAuAFMAdABhAGIAbABlAF8AOAB3AGUAawB5AGIAMwBkADgAYgBiAHcAZQAAAE0AaQBjAHIAbwBzAG8AZgB0AC4AVwBlAGIAVgBpAGUAdwAyAFIAdQBuAHQA
aQBtAGUALgBCAGUAdABhAF8AOAB3AGUAawB5AGIAMwBkADgAYgBiAHcAZQAAAE0AaQBjAHIAbwBzAG8AZgB0AC4AVwBlAGIAVgBpAGUAdwAyAFIAdQBuAHQAaQBtAGUA
LgBEAGUAdgBfADgAdwBlAGsAeQBiADMAZAA4AGIAYgB3AGUAAABNAGkAYwByAG8AcwBvAGYAdAAuAFcAZQBiAFYAaQBlAHcAMgBSAHUAbgB0AGkAbQBlAC4AQwBhAG4A
YQByAHkAXwA4AHcAZQBrAHkAYgAzAGQAOABiAGIAdwBlAAAATQBpAGMAcgBvAHMAbwBmAHQALgBXAGUAYgBWAGkAZQB3ADIAUgB1AG4AdABpAG0AZQAuAEkAbgB0AGUA
cgBuAGEAbABfADgAdwBlAGsAeQBiADMAZAA4AGIAYgB3AGUAAAAAAGwAbwBjAGEAdABpAG8AbgAAAAAAcAB2AAAAAAAAAAAAVgAAAAAAAABoAgAAAAAAAFdlYlZpZXcy
OiBza2lwcGVkIGFuIGluY29tcGF0aWJsZSB2ZXJzaW9uIAAALgAAAFRyeUNyZWF0ZVBhY2thZ2VEZXBlbmRlbmN5AABrAGUAcgBuAGUAbABiAGEAcwBlAC4AZABsAGwA
AABBZGRQYWNrYWdlRGVwZW5kZW5jeQBHZXRDdXJyZW50UGFja2FnZUluZm8AAEEARABWAEEAUABJADMAMgAuAGQAbABsAAAARXZlbnRSZWdpc3RlcgAAAF51bbkZA5JO
opYjQ29GofxHZXRDdXJyZW50QXBwbGljYXRpb25Vc2VyTW9kZWxJZAAASwBlAHIAbgBlAGwAMwAyAC4AZABsAGwAAABCAHIAbwB3AHMAZQByAEUAeABlAGMAdQB0AGEA
YgBsAGUARgBvAGwAZABlAHIAAABXAEUAQgBWAEkARQBXADIAXwBCAFIATwBXAFMARQBSAF8ARQBYAEUAQwBVAFQAQQBCAEwARQBfAEYATwBMAEQARQBSAAAAVQBzAGUA
cgBEAGEAdABhAEYAbwBsAGQAZQByAAAAVwBFAEIAVgBJAEUAVwAyAF8AVQBTAEUAUgBfAEQAQQBUAEEAXwBGAE8ATABEAEUAUgAAAFIAZQBsAGUAYQBzAGUAQwBoAGEA
bgBuAGUAbABzAAAAVwBFAEIAVgBJAEUAVwAyAF8AUgBFAEwARQBBAFMARQBfAEMASABBAE4ATgBFAEwAUwAAAEMAaABhAG4AbgBlAGwAUwBlAGEAcgBjAGgASwBpAG4A
ZAAAAFcARQBCAFYASQBFAFcAMgBfAEMASABBAE4ATgBFAEwAXwBTAEUAQQBSAEMASABfAEsASQBOAEQAAABSAGUAbABlAGEAcwBlAEMAaABhAG4AbgBlAGwAUAByAGUA
ZgBlAHIAZQBuAGMAZQAAAFcARQBCAFYASQBFAFcAMgBfAFIARQBMAEUAQQBTAEUAXwBDAEgAQQBOAE4ARQBMAF8AUABSAEUARgBFAFIARQBOAEMARQAAAHMAaABlAGwA
bAAzADIALgBkAGwAbAAAAEdldEN1cnJlbnRQcm9jZXNzRXhwbGljaXRBcHBVc2VyTW9kZWxJRABTAG8AZgB0AHcAYQByAGUAXABQAG8AbABpAGMAaQBlAHMAXABNAGkA
YwByAG8AcwBvAGYAdABcAEUAZABnAGUAXABXAGUAYgBWAGkAZQB3ADIAXAAAAAAAKgAAAFcARQBCAFYASQBFAFcAMgBfAFUAUwBFAF8ARQBEAEcARQBfAFYASQBFAFcA
AAAxAAAAAAAwMTIzNDU2Nzg5QUJDREVGAENyZWF0ZVdlYlZpZXdFbnZpcm9ubWVudFdpdGhPcHRpb25zSW50ZXJuYWwAAFcAZQBiAFYAaQBlAHcAMgA6ACAAQwBvAHIA
ZQBXAGUAYgBWAGkAZQB3ADIARQBuAHYAaQByAG8AbgBtAGUAbgB0ACAAZgBhAGkAbABlAGQAIAB3AGgAZQBuACAAdAByAHkAaQBuAGcAIAB0AG8AIABjAGEAbABsACAA
aQBuAHQAbwAgAEUAbQBiAGUAZABkAGUAZABCAHIAbwB3AHMAZQByAFcAZQBiAFYAaQBlAHcALgBkAGwAbAAuACAAaAByAD0AMAB4AAAACgAAAERsbENhblVubG9hZE5v
dwBXAGUAYgBWAGkAZQB3ADIAOgAgAEMAbwByAGUAVwBlAGIAVgBpAGUAdwAyAEUAbgB2AGkAcgBvAG4AbQBlAG4AdAAgAGYAYQBpAGwAZQBkACAAdwBoAGUAbgAgAHQA
cgB5AGkAbgBnACAAdABvACAATABvAGEAZABMAGkAYgByAGEAcgB5ADoAIABoAHIAPQAwAHgAAAAgAHAAYQB0AGgAPQAAAAAAAAAAAAAAAAASWwEADlsBABtbAQAJWwEA
RFsBADRbAQAXWwEABVsBAGpbAQBXWwEAYFsBAElbAQBAWwEAMFsBABNbAQABWwEAm1wBAJRcAQCNXAEAhlwBAH9cAQB1XAEAa1wBAGFcAQBXXAEAW10BAFRdAQBNXQEA
Rl0BAD9dAQA1XQEAK10BACFdAQAXXQEAQ14BADxeAQA1XgEALl4BACdeAQAgXgEAGV4BABJeAQALXgEAAAAAAK5eAQCUXwEA6F4BAB9fAQCaXwEAf18BAHBfAQDwXgEA
jV8BAFVfAQBGXwEA0F4BAGNfAQAwXwEACF8BALBeAQB2YQEAb2EBAGFhAQBTYQEARWEBADFhAQAdYQEACWEBAPVgAQCmYgEAn2IBAJFiAQCDYgEAdWIBAGFiAQBNYgEA
OWIBACViAQACZAEA+2MBAO1jAQDfYwEA0WMBAMNjAQC1YwEAp2MBAJljAQAAAAAAAKACgAEAAAAIoAKAAQAAAOA7AoABAAAAcAICgAEAAAAAAAAAAAAwAAEAAAAAAAAA
AAAAAMA6AgCg+AEAePgBAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEAAAC4+AEAAAAAAAAAAADI+AEAAAAAAAAAAAAAAAAAwDoCAAAAAAAAAAAA/////wAAAABAAAAA
oPgBAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAJg6AgAY+QEA8PgBAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIAAAAw+QEAAAAAAAAAAABI+QEAyPgBAAAAAAAAAAAA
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
cCwAAIAsAACgLAAAAC0AAAAuAABQLgAAsEIAANBCAAAgRAAA8EUAAIBHAADgVQAAcGUAADBoAAAQaQAAMGkAAGBpAABwaQAAgGkAAJBpAACgaQAAsGkAAPBpAAAAagAA
QGoAAKBqAADAigAA4IoAAPCKAAAgjQAAgJYAAICbAAAgvwAAIMAAAFDAAADQxAAAIMUAAJDFAACwxQAAwMUAAADGAABwyQAA8MwAADDNAABwzwAAoM8AAMDPAADA5gAA
4OcAAED0AAAQ/AAA8AABADABAQBgAQEAkAEBABADAQAQBQEA8BIBAAAwAQAwNAEAYDgBABA7AQCQPwEAIEUBAEBFAQAwRgEAUEYBACBKAQBwTAEAkFQBAKBVAQDQVQEA
YFoBAIBaAQCwWgEAwFoBAHBeAQCAXgEA4FUAgAEAAABgWgGAAQAAAOBVAIABAAAAgFoBgAEAAACAWgGAAQAAAAAAAAAAAAAAgF4BgAEAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAADwEgGAAQAAAMDmAIABAAAAkFQBgAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABD8AIABAAAAIEoBgAEAAADg5wCAAQAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAEAAAAiBAIAYDsCAHA7AgAQAwIAAAAAAAAAAAAAAAAAAQAAAC8EAgBoOwIAuDsCAFgDAgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAHADAgAAAAAAgAMCAAAAAACWAwIAAAAAAKgDAgAAAAAAvgMCAAAAAADMAwIAAAAAANwDAgAAAAAA7AMCAAAAAAAAAAAAAAAAAAAEAgAAAAAA
EgQCAAAAAAAAAAAAAAAAAAAARXZlbnRSZWdpc3RlcgAAAEV2ZW50U2V0SW5mb3JtYXRpb24AAABFdmVudFVucmVnaXN0ZXIAAABFdmVudFdyaXRlVHJhbnNmZXIAAAAA
UmVnQ2xvc2VLZXkAAABSZWdHZXRWYWx1ZVcAAAAAUmVnT3BlbktleUV4VwAAAFJlZ1F1ZXJ5VmFsdWVFeFcAAAAAQ29UYXNrTWVtQWxsb2MAAAAAQ29UYXNrTWVtRnJl
ZQBBRFZBUEkzMi5kbGwAb2xlMzIuZGxsAAAAAAAAAAAAAAAAAGEEAgABAAAABQAAAAUAAAB0BAIAiAQCAJwEAgBXZWJWaWV3MkxvYWRlci5kbGwAkCgAAAAqAAAgIgAA
MCcAAEAnAACmBAIAvQQCANsEAgAEBQIAMQUCAAAAAQACAAMABABDb21wYXJlQnJvd3NlclZlcnNpb25zAENyZWF0ZUNvcmVXZWJWaWV3MkVudmlyb25tZW50AENyZWF0
ZUNvcmVXZWJWaWV3MkVudmlyb25tZW50V2l0aE9wdGlvbnMAR2V0QXZhaWxhYmxlQ29yZVdlYlZpZXcyQnJvd3NlclZlcnNpb25TdHJpbmcAR2V0QXZhaWxhYmxlQ29y
ZVdlYlZpZXcyQnJvd3NlclZlcnNpb25TdHJpbmdXaXRoT3B0aW9ucwAAAACYBQIAAAAAAAAAAABEEQIASAgCAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAPgKAgAAAAAA
EgsCAAAAAAAgCwIAAAAAAC4LAgAAAAAARgsCAAAAAABWCwIAAAAAAG4LAgAAAAAAfAsCAAAAAACICwIAAAAAAJwLAgAAAAAArAsCAAAAAAC4CwIAAAAAAMILAgAAAAAA
0AsCAAAAAADeCwIAAAAAAPILAgAAAAAADAwCAAAAAAAaDAIAAAAAACQMAgAAAAAAMAwCAAAAAABCDAIAAAAAAFQMAgAAAAAAZgwCAAAAAAB8DAIAAAAAAJAMAgAAAAAA
pgwCAAAAAAC8DAIAAAAAANYMAgAAAAAA8AwCAAAAAAAGDQIAAAAAABQNAgAAAAAAJA0CAAAAAAA6DQIAAAAAAFANAgAAAAAAZA0CAAAAAABwDQIAAAAAAIINAgAAAAAA
lA0CAAAAAACmDQIAAAAAALYNAgAAAAAAyA0CAAAAAADYDQIAAAAAAPINAgAAAAAA/g0CAAAAAAAKDgIAAAAAABgOAgAAAAAAJA4CAAAAAABMDgIAAAAAAGIOAgAAAAAA
eg4CAAAAAACODgIAAAAAAKoOAgAAAAAAvA4CAAAAAADMDgIAAAAAAOQOAgAAAAAA9g4CAAAAAAAIDwIAAAAAABgPAgAAAAAALg8CAAAAAABEDwIAAAAAAFoPAgAAAAAA
dA8CAAAAAACGDwIAAAAAAKAPAgAAAAAAtA8CAAAAAADODwIAAAAAAOIPAgAAAAAA8A8CAAAAAAAEEAIAAAAAABgQAgAAAAAAKBACAAAAAAA4EAIAAAAAAFYQAgAAAAAA
chACAAAAAACGEAIAAAAAAJIQAgAAAAAAnBACAAAAAACqEAIAAAAAALgQAgAAAAAA1BACAAAAAADmEAIAAAAAAPYQAgAAAAAAEhECAAAAAAAoEQIAAAAAADgRAgAAAAAA
AAAAAAAAAAD4CgIAAAAAABILAgAAAAAAIAsCAAAAAAAuCwIAAAAAAEYLAgAAAAAAVgsCAAAAAABuCwIAAAAAAHwLAgAAAAAAiAsCAAAAAACcCwIAAAAAAKwLAgAAAAAA
uAsCAAAAAADCCwIAAAAAANALAgAAAAAA3gsCAAAAAADyCwIAAAAAAAwMAgAAAAAAGgwCAAAAAAAkDAIAAAAAADAMAgAAAAAAQgwCAAAAAABUDAIAAAAAAGYMAgAAAAAA
fAwCAAAAAACQDAIAAAAAAKYMAgAAAAAAvAwCAAAAAADWDAIAAAAAAPAMAgAAAAAABg0CAAAAAAAUDQIAAAAAACQNAgAAAAAAOg0CAAAAAABQDQIAAAAAAGQNAgAAAAAA
cA0CAAAAAACCDQIAAAAAAJQNAgAAAAAApg0CAAAAAAC2DQIAAAAAAMgNAgAAAAAA2A0CAAAAAADyDQIAAAAAAP4NAgAAAAAACg4CAAAAAAAYDgIAAAAAACQOAgAAAAAA
TA4CAAAAAABiDgIAAAAAAHoOAgAAAAAAjg4CAAAAAACqDgIAAAAAALwOAgAAAAAAzA4CAAAAAADkDgIAAAAAAPYOAgAAAAAACA8CAAAAAAAYDwIAAAAAAC4PAgAAAAAA
RA8CAAAAAABaDwIAAAAAAHQPAgAAAAAAhg8CAAAAAACgDwIAAAAAALQPAgAAAAAAzg8CAAAAAADiDwIAAAAAAPAPAgAAAAAABBACAAAAAAAYEAIAAAAAACgQAgAAAAAA
OBACAAAAAABWEAIAAAAAAHIQAgAAAAAAhhACAAAAAACSEAIAAAAAAJwQAgAAAAAAqhACAAAAAAC4EAIAAAAAANQQAgAAAAAA5hACAAAAAAD2EAIAAAAAABIRAgAAAAAA
KBECAAAAAAA4EQIAAAAAAAAAAAAAAAAAAABBY3F1aXJlU1JXTG9ja0V4Y2x1c2l2ZQCUAENsb3NlSGFuZGxlANoAQ3JlYXRlRmlsZVcAIwFEZWxldGVDcml0aWNhbFNl
Y3Rpb24ARQFFbmNvZGVQb2ludGVyAEkBRW50ZXJDcml0aWNhbFNlY3Rpb24AAHgBRXhpdFByb2Nlc3MAjwFGaW5kQ2xvc2UAlQFGaW5kRmlyc3RGaWxlRXhXAACmAUZp
bmROZXh0RmlsZVcAtAFGbHNBbGxvYwAAtQFGbHNGcmVlALYBRmxzR2V0VmFsdWUAtwFGbHNTZXRWYWx1ZQC5AUZsdXNoRmlsZUJ1ZmZlcnMAAMQBRnJlZUVudmlyb25t
ZW50U3RyaW5nc1cAxQFGcmVlTGlicmFyeQDMAUdldEFDUAAA2wFHZXRDUEluZm8A8AFHZXRDb21tYW5kTGluZUEA8QFHZXRDb21tYW5kTGluZVcAFgJHZXRDb25zb2xl
TW9kZQAAGgJHZXRDb25zb2xlT3V0cHV0Q1AAADICR2V0Q3VycmVudFByb2Nlc3MAMwJHZXRDdXJyZW50UHJvY2Vzc0lkADcCR2V0Q3VycmVudFRocmVhZElkAABTAkdl
dEVudmlyb25tZW50U3RyaW5nc1cAAFUCR2V0RW52aXJvbm1lbnRWYXJpYWJsZVcAYQJHZXRGaWxlQXR0cmlidXRlc1cAAGoCR2V0RmlsZVR5cGUAfQJHZXRMYXN0RXJy
b3IAAJECR2V0TW9kdWxlRmlsZU5hbWVXAACUAkdldE1vZHVsZUhhbmRsZUV4VwAAlQJHZXRNb2R1bGVIYW5kbGVXAAC2AkdldE9FTUNQAADNAkdldFByb2NBZGRyZXNz
AADUAkdldFByb2Nlc3NIZWFwAADxAkdldFN0YXJ0dXBJbmZvVwDzAkdldFN0ZEhhbmRsZQAA+AJHZXRTdHJpbmdUeXBlVwAABANHZXRTeXN0ZW1JbmZvAAoDR2V0U3lz
dGVtVGltZUFzRmlsZVRpbWUAbANIZWFwQWxsb2MAcANIZWFwRnJlZQAAcwNIZWFwUmVBbGxvYwB1A0hlYXBTaXplAACGA0luaXRpYWxpemVDcml0aWNhbFNlY3Rpb25B
bmRTcGluQ291bnQAigNJbml0aWFsaXplU0xpc3RIZWFkAI4DSW50ZXJsb2NrZWRGbHVzaFNMaXN0AKADSXNEZWJ1Z2dlclByZXNlbnQAqANJc1Byb2Nlc3NvckZlYXR1
cmVQcmVzZW50AK4DSXNWYWxpZENvZGVQYWdlANQDTENNYXBTdHJpbmdXAADgA0xlYXZlQ3JpdGljYWxTZWN0aW9uAADlA0xvYWRMaWJyYXJ5RXhBAADmA0xvYWRMaWJy
YXJ5RXhXAADnA0xvYWRMaWJyYXJ5VwAAEgRNdWx0aUJ5dGVUb1dpZGVDaGFyADkET3V0cHV0RGVidWdTdHJpbmdBAAA6BE91dHB1dERlYnVnU3RyaW5nVwAAcARRdWVy
eVBlcmZvcm1hbmNlQ291bnRlcgCHBFJhaXNlRXhjZXB0aW9uAADYBFJlbGVhc2VTUldMb2NrRXhjbHVzaXZlAPUEUnRsQ2FwdHVyZUNvbnRleHQA/QRSdGxMb29rdXBG
dW5jdGlvbkVudHJ5AAD/BFJ0bFBjVG9GaWxlSGVhZGVyAAMFUnRsVW53aW5kRXgABAVSdGxWaXJ0dWFsVW53aW5kAABVBVNldEZpbGVQb2ludGVyRXgAAGQFU2V0TGFz
dEVycm9yAAB/BVNldFN0ZEhhbmRsZQAApAVTZXRVbmhhbmRsZWRFeGNlcHRpb25GaWx0ZXIAtgVTbGVlcENvbmRpdGlvblZhcmlhYmxlU1JXAMQFVGVybWluYXRlUHJv
Y2VzcwAA1gVUbHNBbGxvYwAA1wVUbHNGcmVlANgFVGxzR2V0VmFsdWUA2QVUbHNTZXRWYWx1ZQDmBVVuaGFuZGxlZEV4Y2VwdGlvbkZpbHRlcgAABQZWaXJ0dWFsUHJv
dGVjdAAABwZWaXJ0dWFsUXVlcnkAABgGV2FrZUFsbENvbmRpdGlvblZhcmlhYmxlAAA3BldpZGVDaGFyVG9NdWx0aUJ5dGUASgZXcml0ZUNvbnNvbGVXAEsGV3JpdGVG
aWxlAEtFUk5FTDMyLmRsbAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAZBAEABEIAAABkAACIEQIAeJURAgCYEQIAqBECAAQIEAIAAAKgEQIA
AhGAAGUBABYCCAIAGQoCAAoyBlAAZAAAvBECAGnGEQIAyBECAHACCAAAAAABBgIABjICMAEKBAAKNAYACjIGcAEEAQAEggAAERUIABV0CQAVZAcAFTQGABUyEeCYVgAA
AgAAAIREAADzRAAAHmUBAAAAAABWRQAAYUUAAB5lAQAAAAAAAQYCAAYyAlARCgQACjQIAApSBnCYVgAABAAAAJtFAAC6RQAANWUBAAAAAACQRQAAzkUAAE5lAQAAAAAA
10UAAOJFAAA1ZQEAAAAAANdFAADjRQAATmUBAAAAAAABBAEABEIAAAkaBgAaNA8AGnIW4BRwE2CYVgAAAQAAAHVGAABbRwAAYmUBAFtHAAABBgIABlICUAEPBgAPZAcA
DzQGAA8yC3ABDwYAD3QDAApkAgAFNAEAAQ0EAA00EgAN8gZwARAGABBkBwAQNAYAEDIMcAEfDAAfdBcAH2QWAB80FQAf0hjwFuAU0BLAEFABDQQADTQKAA1SBlAJBAEA
BCIAAJhWAAABAAAAN08AAMFPAACYZQEAwU8AAAECAQACUAAAARQIABRkCAAUVAcAFDQGABQyEHABFQUAFTS6ABUBuAAGUAAAAQ8GAA9kBgAPNAUADxILcAEAAAAAAAAA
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
MqLfLZkrAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAM1dINJm1P//AQAAAAIAAAAAAAgAAAAAAAAAAAIAAAAA
AgAAAP////8AAAAAAAAAAP////8AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEAAAAAAAACAgICAgICAgICAgICAgICAgICAgICAgICAgAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAYWJjZGVm
Z2hpamtsbW5vcHFyc3R1dnd4eXoAAAAAAABBQkNERUZHSElKS0xNTk9QUVJTVFVWV1hZWgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABAQEBAQEBAQEBAQEBAQ
EBAQEBAQEBAQEBAQAAAAAAAAICAgICAgICAgICAgICAgICAgICAgICAgICAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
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
AVAAAIASAgAEUAAAKFAAAMwRAgAoUAAAYlAAAIASAgBkUAAAjVAAAMwRAgCQUAAAG1EAAMwRAgAcUQAAfFEAAEQTAgB8UQAAkVEAAIASAgCUUQAAyFEAAIASAgDIUQAA
+FEAAIASAgD4UQAADFIAAIASAgAMUgAANFIAAIASAgA0UgAASVIAAIASAgBcUgAApFMAAFgTAgCkUwAA4FMAANQRAgDgUwAAHFQAANQRAgAcVAAAyFUAAGgTAgDwVQAA
l1YAAIQTAgCYVgAAr1gAAJQTAgCwWAAA4lkAALATAgCoWwAAClwAAEQTAgAMXAAANlwAAMwRAgA4XAAAnFwAALgSAgCcXAAAbF0AAMgTAgBsXQAAb14AAOATAgBwXgAA
oV8AAJQTAgCsXwAA3l8AAIASAgDgXwAA/2AAAOATAgAkYQAAjWIAAPQTAgCQYgAAomIAAIASAgCkYgAAvGIAAMwRAgC8YgAAzmIAAIASAgDQYgAA6GIAAMwRAgDoYgAA
ImMAAMwRAgAkYwAAd2MAANQRAgB4YwAA/mMAABAUAgAAZAAAv2QAACQUAgDAZAAAEWUAADgUAgAUZQAAZWUAAGQUAgBwZQAA3WUAAIQUAgDgZQAA6mUAAIASAgDwZQAA
H2YAAMwRAgBEZgAAqmYAANQRAgCsZgAAOWcAALAUAgA8ZwAAYWcAAMwRAgBkZwAAjmcAAMwRAgC4ZwAA4GcAAIASAgDgZwAA+WcAAIASAgD8ZwAADGgAAIASAgAMaAAA
IGgAAIASAgAgaAAAMGgAAIASAgAwaAAASmgAAIASAgAwaQAAU2kAAIASAgCAaQAAkGkAAIASAgCwaQAA7WkAAMwRAgAAagAAQGoAAMwRAgBAagAAm2oAAIASAgC4agAA
7WoAAIASAgDwagAAAGsAAIASAgAAawAAFGsAAIASAgAUawAAJGsAAIASAgAkawAAYmsAANQRAgBsawAAo2sAANwUAgDQawAAP2wAAPwUAgBAbAAAYWwAAIASAgBkbAAA
lmwAAMwRAgCYbAAAXW0AABgVAgBgbQAAK24AAEAVAgAsbgAAZG4AAGAVAgBkbgAA6m8AAIQVAgDsbwAASXAAAMwRAgBMcAAAEXIAAJgVAgA8cgAAf3IAALQVAgCAcgAA
oHMAANAVAgCgcwAA23MAAOgVAgDkcwAAJ3QAAAwWAgAodAAAm3QAANQRAgCcdAAAtnQAAIASAgC4dAAA0nQAAIASAgDUdAAAFXUAABwWAgAYdQAAWXUAABwWAgBcdQAA
a3YAACgWAgBsdgAArXYAABwWAgCwdgAA93YAANQRAgAMdwAAjXgAAEQTAgCQeAAAo3gAAEAWAgCkeAAADXkAAEgWAgAQeQAA9HkAANAVAgD0eQAAOnoAAIASAgA8egAA
bXsAAFAWAgCwewAAS3wAALgSAgBMfAAA/HwAAGgWAgAAfQAAD30AAHgWAgAPfQAAWH0AAIAWAgBYfQAAZ30AAJQWAgBwfQAA5n0AALgSAgDofQAAgoUAAKQWAgCghQAA
yoUAAMAWAgAIiQAAuYkAAGgWAgBAigAAjYoAAOAWAgDAigAA24oAANgUAgDgigAA4YoAANgUAgDwigAA8YoAANgUAgAsiwAAgosAAIASAgCEiwAAy4sAAIASAgDMiwAA
7osAAIASAgDwiwAACYwAAIASAgAMjAAAy4wAALgSAgDMjAAAEY0AAMwRAgAgjQAAP40AAIASAgBIjQAAro0AAMwRAgCwjQAA140AAIASAgDkjQAAH44AANQRAgAgjgAA
SY4AAMwRAgBUjgAAQY8AALATAgBEjwAAEpAAAAgXAgAUkAAAxJAAACAXAgBEkgAAxpIAAMwRAgBclAAA5pUAADAXAgDolQAAfpYAAEQTAgCAlgAAapgAAHwXAgBsmAAA
c5sAALgXAgCAmwAA0J0AAAAYAgAMngAASJ4AAMwRAgBIngAAy54AAMwRAgDMngAA/J4AANQRAgD8ngAA6Z8AAFwYAgDsnwAAdKAAAEQTAgB8oAAAx6AAAHgYAgDIoAAA
BaIAAKAYAgAIogAAU6MAANAVAgBUowAAUqUAALgYAgBUpQAAVacAAPgYAgBYpwAAGKgAADgZAgAYqAAA2agAAGQZAgDcqAAAE6sAAJAZAgAUqwAAqK0AAKgZAgCorQAA
drIAAMAZAgB4sgAAebcAAOAZAgB8twAATbgAAAAaAgBQuAAAvboAABgaAgDAugAAkbsAAAAaAgCUuwAAiL4AADQaAgCIvgAA474AAFQaAgDkvgAAAb8AAIASAgAgvwAA
Pr8AAGAaAgBAvwAAn78AAMwRAgCgvwAA5r8AAMwRAgDovwAAH8AAAMwRAgAgwAAAQ8AAAHQaAgBQwAAAkcAAAMwRAgCUwAAA2MAAAIASAgD4wAAAaMEAALgSAgBowQAA
VMIAAHwaAgBUwgAAscIAANQRAgC0wgAADMMAAMwRAgAMwwAAyMQAAJgVAgDQxAAAGMUAAMwRAgAgxQAAV8UAAMwRAgCQxQAArMUAAIASAgDAxQAA+cUAAIASAgAAxgAA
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
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAC4wAQAUMQEAaDABAJ8wAQAaMQEA/zABAPAwAQBwMAEA
DTEBANUwAQDGMAEAUDABAOMwAQCwMAEAiDABADAwAQDWMgEAzzIBAMEyAQCzMgEApTIBAJEyAQB9MgEAaTIBAFUyAQAGNAEA/zMBAPEzAQDjMwEA1TMBAMEzAQCtMwEA
mTMBAIUzAQAAAAAAAAAAAF40AQBENQEAmDQBAM80AQBKNQEALzUBACA1AQCgNAEAPTUBAAU1AQD2NAEAgDQBABM1AQDgNAEAuDQBAGA0AQAGNwEA/zYBAPE2AQDjNgEA
1TYBAME2AQCtNgEAmTYBAIU2AQA2OAEALzgBACE4AQATOAEABTgBAPE3AQDdNwEAyTcBALU3AQAAAAAAAAAAAI44AQB0OQEAyDgBAP84AQB6OQEAXzkBAFA5AQDQOAEA
bTkBADU5AQAmOQEAsDgBAEM5AQAQOQEA6DgBAJA4AQDyOgEA6zoBAN06AQDPOgEAwToBALM6AQClOgEAlzoBAIk6AQAAAAAAAAAAAAAAAAA+OwEAJDwBAHg7AQCvOwEA
KjwBAA88AQAAPAEAgDsBAB08AQDlOwEA1jsBAGA7AQDzOwEAwDsBAJg7AQBAOwEAoj0BAJs9AQCNPQEAfz0BAHE9AQBjPQEAVT0BAEc9AQA5PQEAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAABABAAAAAYAACAAAAAAAAAAAAAAAAAAAABAAEAAAAwAACAAAAAAAAAAAAAAAAAAAABAAkEAABIAAAAYMACACgFAAAAAAAAAAAAAAAAAAAAAAAA
KAU0AAAAVgBTAF8AVgBFAFIAUwBJAE8ATgBfAEkATgBGAE8AAAAAAL0E7/4AAAEAAAABACgAVwsAAAEAKABXCz8AAAAAAAAABAAAAAIAAAAAAAAAAAAAAAAAAACIBAAA
AQBTAHQAcgBpAG4AZwBGAGkAbABlAEkAbgBmAG8AAABkBAAAAQAwADQAMAA5ADAANABiADAAAABMABYAAQBDAG8AbQBwAGEAbgB5AE4AYQBtAGUAAAAAAE0AaQBjAHIA
bwBzAG8AZgB0ACAAQwBvAHIAcABvAHIAYQB0AGkAbwBuAAAAhgAvAAEARgBpAGwAZQBEAGUAcwBjAHIAaQBwAHQAaQBvAG4AAAAAAE0AaQBjAHIAbwBzAG8AZgB0ACAA
RQBkAGcAZQAgAEUAbQBiAGUAZABkAGUAZAAgAEIAcgBvAHcAcwBlAHIAIABXAGUAYgBWAGkAZQB3ACAATABvAGEAZABlAHIAAAAAADgADAABAEYAaQBsAGUAVgBlAHIA
cwBpAG8AbgAAAAAAMQAuADAALgAyADkAMAAzAC4ANAAwAAAARgATAAEASQBuAHQAZQByAG4AYQBsAE4AYQBtAGUAAABXAGUAYgBWAGkAZQB3ADIATABvAGEAZABlAHIA
LgBkAGwAbAAAAAAAkAA2AAEATABlAGcAYQBsAEMAbwBwAHkAcgBpAGcAaAB0AAAAQwBvAHAAeQByAGkAZwBoAHQAIABNAGkAYwByAG8AcwBvAGYAdAAgAEMAbwByAHAA
bwByAGEAdABpAG8AbgAuACAAQQBsAGwAIAByAGkAZwBoAHQAcwAgAHIAZQBzAGUAcgB2AGUAZAAuAAAATgATAAEATwByAGkAZwBpAG4AYQBsAEYAaQBsAGUAbgBhAG0A
ZQAAAFcAZQBiAFYAaQBlAHcAMgBMAG8AYQBkAGUAcgAuAGQAbABsAAAAAAB+AC8AAQBQAHIAbwBkAHUAYwB0AE4AYQBtAGUAAAAAAE0AaQBjAHIAbwBzAG8AZgB0ACAA
RQBkAGcAZQAgAEUAbQBiAGUAZABkAGUAZAAgAEIAcgBvAHcAcwBlAHIAIABXAGUAYgBWAGkAZQB3ACAATABvAGEAZABlAHIAAAAAADwADAABAFAAcgBvAGQAdQBjAHQA
VgBlAHIAcwBpAG8AbgAAADEALgAwAC4AMgA5ADAAMwAuADQAMAAAADwACgABAEMAbwBtAHAAYQBuAHkAUwBoAG8AcgB0AE4AYQBtAGUAAABNAGkAYwByAG8AcwBvAGYA
dAAAAIYALwABAFAAcgBvAGQAdQBjAHQAUwBoAG8AcgB0AE4AYQBtAGUAAABNAGkAYwByAG8AcwBvAGYAdAAgAEUAZABnAGUAIABFAG0AYgBlAGQAZABlAGQAIABCAHIA
bwB3AHMAZQByACAAVwBlAGIAVgBpAGUAdwAgAEwAbwBhAGQAZQByAAAAAABuACkAAQBMAGEAcwB0AEMAaABhAG4AZwBlAAAAMwBhADIANQBmADkAOABiADEAZQAwADQA
NABlADQAMgAyAGIAMABmADUANQA2ADkANgA5ADYAOQA5ADUAMgAyADcAYQBhAGUANwA1ADMANgAAAAAAKAACAAEATwBmAGYAaQBjAGkAYQBsACAAQgB1AGkAbABkAAAA
MQAAAEQAAAABAFYAYQByAEYAaQBsAGUASQBuAGYAbwAAAAAAJAAEAAAAVAByAGEAbgBzAGwAYQB0AGkAbwBuAAAAAAAJBLAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AHABAEwBAAAIoBCgGKA4oECgSKBgoGigcKCQoJigWKFwoXihgKEYoiCiKKIwojiiuKPAo9Cj4KPoo/Cj+KMApAikEKQYpCikMKQ4pECkSKRQpFikYKR4pIikmKSgpKik
sKS4pGimcKZ4ppCmoKawpsCm0KbgpvCmAKcQpyCnMKdAp1CnYKdwp4CnkKegp7CnwKfQp+Cn8KcAqBCoIKgwqECoUKhgqHCogKiQqKCosKjAqNCo4KjwqACpEKkgqTCp
QKlQqWCpcKmAqZCpoKmwqcCp0KngqfCpAKoQqiCqMKpAqlCqYKpwqoCqkKqgqrCqwKrQquCq8KoAqxCrIKswq0CrUKtgq3CrgKuQq6CrsKvAq9Cr4KvwqwCsEKwgrDCs
QKxQrGCscKyArJCsoKywrMCs0KzgrPCsAK0QrSCtMK1ArVCtYK1wrYCtkK0AgAEA6AAAAHCkeKSApIikkKSYpKCkqKSwpLikwKTIpNCk2KTgpOik8KT4pAClCKUQpdiq
4KroqvCqQKtIq1CrWKtgq2ircKt4q4CriKuQq5iroKuoq7CruKvAq8ir0KvYq+Cr6Kvwq/irAKwIrBCsGKwgrCisMKw4rECsSKxQrFisYKxorHCseKyArIiskKygrKis
sKy4rMCsyKzQrNis4KzorPCs+KwArQitEK0YrSCtKK0wrTitQK1IrVCtWK1grWitcK14rYCtiK2QrZitoK2orbCtuK3Arcit0K3YreCt6K3wrfitAJABAJQAAAA4q0Cr
SKvwq/irCKwYrCisOKxIrFisaKx4rIismKyorLisyKzYrOis+KwIrRitKK04rUitWK1orXitiK2YraituK3Irdit6K34rQiuGK4orjiuSK5YrmiueK6IrpiuqK64rsiu
2K7orviuCK8YryivOK9Ir1ivaK94r4ivmK+or7ivyK/Yr+iv+K8AAACgAQBQAQAACKAYoCigOKBIoFigaKB4oIigmKCooLigyKDYoOig+KAIoRihKKE4oUihWKFooXih
iKGYoaihuKHIodih6KH4oQiiGKIoojiiSKJYomiieKKIopiiqKK4osii2KLooviiCKMYoyijOKNIo1ijaKN4o4ijmKOoo7ijyKPYo+ij+KMIpBikKKQ4pEikWKRopHik
iKSYpKikuKTIpNik6KT4pAilGKUopTilSKVYpWileKWIpZilqKW4pcil2KXopfilCKYYpiimOKZIplimaKZ4poimmKaoprimyKbYpuim+KYIpxinKKc4p0inWKdop3in
iKeYp6inuKfIp9in6Kf4pwioGKgoqDioSKhYqGioeKiIqJioqKi4qMio2KjoqPioCKkYqSipOKlIqVipaKl4qYipmKmoqbipyKnYqeip+KkIqhiqKKo4qgCwAQA8AQAA
YKZwpoCmkKagprCmwKbQpuCm8KYApxCnIKcwp0CnUKdgp3CngKeQp6CnsKfAp9Cn4KfwpwCoEKggqDCoQKhQqGCocKiAqJCooKiwqMCo0KjgqPCoAKkQqSCpMKlAqVCp
YKlwqYCpkKmgqbCpwKnQqeCp8KkAqhCqIKowqkCqUKpgqnCqgKqQqqCqsKrAqtCq4KrwqgCrEKsgqzCrQKtQq2CrcKuAq5CroKuwq8Cr0Kvgq/CrAKwQrCCsMKxArFCs
YKxwrICskKygrLCswKzQrOCs8KwArRCtIK0wrUCtUK1grXCtgK2QraCtsK3ArdCt4K3wrQCuEK4grjCuQK5QrmCucK6ArpCuoK6wrsCu0K7grvCuAK8QryCvMK9Ar1Cv
YK9wr4CvkK+gr7CvwK/Qr+Cv8K8AwAEAnAAAAACgEKAgoDCgQKBQoGCgcKCAoJCgoKCwoMCg0KDgoPCgAKEQoSChMKFAoVChYKFwoYChkKGgobChwKHQoeCh8KEAohCi
IKIwokCiUKJgonCigKKQoqCisKLAotCi4KLwogCjEKMgozCjQKNQo2CjcKOAo5CjoKOwo8Cj0KPgo/CjAKQQpCCkMKRApFCkYKRwpICkkKQA4AEAHAAAANCp2Kngqeip
8KkAqgiqEKoYqiCqAPABABAAAABQqFioYKhoqAAAAgAgAAAA+KEAogiiEKIYoiiiSKJQoliigKKIopCiADACAGgAAAAApkimaKaIpqimyKb4phCnGKcgp1inYKeAqKCo
qKiwqLiowKjIqNCo2KjgqOio+KgAqQipEKkYqSCpKKkwqWCqmKrAquiqGKtAq3CreKuAq4irkKuYq6CrqKu4q8CrAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA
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
Ly9jcmwubWljcm9zb2Z0LmNvbS9wa2kvY3JsL3Byb2R1Y3RzL01pY1Jvb0NlckF1dDIwMTFfMjAxMV8wM18yMi5jcmwwXgYIKwYBBQUHAQEEUjBQME4GCCsGAQUFBzAC
hkJodHRwOi8vd3d3Lm1pY3Jvc29mdC5jb20vcGtpL2NlcnRzL01pY1Jvb0NlckF1dDIwMTFfMjAxMV8wM18yMi5jcnQwgZ8GA1UdIASBlzCBlDCBkQYJKwYBBAGCNy4D
MIGDMD8GCCsGAQUFBwIBFjNodHRwOi8vd3d3Lm1pY3Jvc29mdC5jb20vcGtpb3BzL2RvY3MvcHJpbWFyeWNwcy5odG0wQAYIKwYBBQUHAgIwNB4yIB0ATABlAGcAYQBs
AF8AcABvAGwAaQBjAHkAXwBzAHQAYQB0AGUAbQBlAG4AdAAuIB0wDQYJKoZIhvcNAQELBQADggIBAGfyhqWY4FR5Gi7T2HRnIpsLlhHhY5KZQpZ90nkMkMFlXy4sPvjD
ctFtg/6+P+gKyju/R6mj82nbY78iNaWXXWWEkH2LRlBV2AySfNIaSxzzPEKLUtCw/WvjPgcuKZvmPRul1LUdd5Q54ulkyUQ9eHoj8xN9ppB0g430yyYCRirCihC7pKkF
DJvtaPpoLpWgKj8qa1hJYx8JaW5amJbkg/TAj/NGK978O9C9Ne9uJa7lryft0N3zDq+ZKJeYTQ49C/IIidYfwzIY4vDFLc5bnrRJOQrGCsLGra7lstnbFYhRRVg4MnEn
Gn+x9Cf43iw6IGmYslmJaG5vp7d0w0AFBqYBKig+gj8TTWYLwLNN9eGPfxxvFX1Fp3blQCplo8NdUmKGwx1jNpeG39rz+PIWoZon4c2ll9DuXWNB41sHnIc+BncG0Qax
dR8UvmFhtfDcxhsEvt9Bxw4o7t5lL+yX9qFcltgA1qFGvVnzl6UJS0gQmYAf0AApxbGbpT9Fdx41xtKiop96eiL6SJUfq/tHI4D1nvi/a7dLl+LrdXga7Oo3mXkYS//W
syNodeav+vyL6wuA6mk7r/ww7QRMjt/fdW1jkT3RnVZOT7+AVyKheBEyIXrvQQqxP/uozKRdwaGIm1dxVk5IRcBCyZt2WwqASGv9eZ/BvW1taslScxMNelDNMYIaMDCC
GiwCAQEwgZUwfjELMAkGA1UEBhMCVVMxEzARBgNVBAgTCldhc2hpbmd0b24xEDAOBgNVBAcTB1JlZG1vbmQxHjAcBgNVBAoTFU1pY3Jvc29mdCBDb3Jwb3JhdGlvbjEo
MCYGA1UEAxMfTWljcm9zb2Z0IENvZGUgU2lnbmluZyBQQ0EgMjAxMQITMwAAA/02RDlzDdwCKAAAAAAD/TANBglghkgBZQMEAgEFAKCB1DAZBgkqhkiG9w0BCQMxDAYK
KwYBBAGCNwIBBDAcBgorBgEEAYI3AgELMQ4wDAYKKwYBBAGCNwIBFTAvBgkqhkiG9w0BCQQxIgQgOrQJLrkNAd3e1TvCDpOpjPAZKO7Wl+Hd85jfMG0AFEUwaAYKKwYB
BAGCNwIBDDFaMFigOIA2AE0AaQBjAHIAbwBzAG8AZgB0ACAARQBkAGcAZQAgAFcAZQBiAFYAaQBlAHcAMgAgAFMARABLoRyAGmh0dHBzOi8vd3d3Lm1pY3Jvc29mdC5j
b20gMA0GCSqGSIb3DQEBAQUABIIBADsfguj+zTdj+tp0rDANIQoz65lXH7t/F4uFf0Gb54CvZdH3eoBIbkqTMSLd3rXvEMqLVORy2MqVLOmiviOsVxAl7j4w6TAwr/eQ
emsRja9lsthmduwZO3H2FI7VOHEumQyIwYVIIh62YdYAyOtN2eYMdEDyU0zaPhPe25FFPX+HKeuhOPLUEvu+fbginZSOSKG1M7BLxVajlmgaVPrbDB/1Szu1MyYGfycz
xbtdLb2UT/z9OCFXUNC98UIUK3wbWCGKoyQKqQtLCN9zlwNYfW9VauiaWIEYWlamP/fV0QpMDeve7IgdZUHZe0d4rHc0LDOa09Dm8/buyMEtyPMTVcuhgheUMIIXkAYK
KwYBBAGCNwMDATGCF4Awghd8BgkqhkiG9w0BBwKgghdtMIIXaQIBAzEPMA0GCWCGSAFlAwQCAQUAMIIBUgYLKoZIhvcNAQkQAQSgggFBBIIBPTCCATkCAQEGCisGAQQB
hFkKAwEwMTANBglghkgBZQMEAgEFAAQgAcXzdanRs4GIRHVw3R2Ku13iz6nsdWiQbLqZcgDdh6YCBmcadpfojRgTMjAyNDExMTAwODU2MjYuMjk3WjAEgAIB9KCB0aSB
zjCByzELMAkGA1UEBhMCVVMxEzARBgNVBAgTCldhc2hpbmd0b24xEDAOBgNVBAcTB1JlZG1vbmQxHjAcBgNVBAoTFU1pY3Jvc29mdCBDb3Jwb3JhdGlvbjElMCMGA1UE
CxMcTWljcm9zb2Z0IEFtZXJpY2EgT3BlcmF0aW9uczEnMCUGA1UECxMeblNoaWVsZCBUU1MgRVNOOkE5MzUtMDNFMC1EOTQ3MSUwIwYDVQQDExxNaWNyb3NvZnQgVGlt
ZS1TdGFtcCBTZXJ2aWNloIIR6jCCByAwggUIoAMCAQICEzMAAAHpD3Ewfl3xEjYAAQAAAekwDQYJKoZIhvcNAQELBQAwfDELMAkGA1UEBhMCVVMxEzARBgNVBAgTCldh
c2hpbmd0b24xEDAOBgNVBAcTB1JlZG1vbmQxHjAcBgNVBAoTFU1pY3Jvc29mdCBDb3Jwb3JhdGlvbjEmMCQGA1UEAxMdTWljcm9zb2Z0IFRpbWUtU3RhbXAgUENBIDIw
MTAwHhcNMjMxMjA2MTg0NTI2WhcNMjUwMzA1MTg0NTI2WjCByzELMAkGA1UEBhMCVVMxEzARBgNVBAgTCldhc2hpbmd0b24xEDAOBgNVBAcTB1JlZG1vbmQxHjAcBgNV
BAoTFU1pY3Jvc29mdCBDb3Jwb3JhdGlvbjElMCMGA1UECxMcTWljcm9zb2Z0IEFtZXJpY2EgT3BlcmF0aW9uczEnMCUGA1UECxMeblNoaWVsZCBUU1MgRVNOOkE5MzUt
MDNFMC1EOTQ3MSUwIwYDVQQDExxNaWNyb3NvZnQgVGltZS1TdGFtcCBTZXJ2aWNlMIICIjANBgkqhkiG9w0BAQEFAAOCAg8AMIICCgKCAgEArJqMMUEVYKeE0nN502us
qwDyZ1egO2mWJ08P8sfdLtQ0h/PZ730Dc2/uX5gSvKaR++k5ic4x1HCJnfOOQP6b2WOTvDwgbuxqvseV3uqZULeMcFVFHECE8ZJTmdUZvXyeZ4fIJ8TsWnsxTDONbAyO
yzKSsCCkDMFw3LWCrwskMupDtrFSwetpBfPdmcHGKYiFcdy09Sz3TLdSHkt+SmOTMcpUXU0uxNSaHJd9DYHAYiX6pzHHtOXhIqSLEzuAyJ//07T9Ucee1V37wjvDUgof
XcbMr54NJVFWPrq6vxvEERaDpf+6DiNEX/EIPt4cmGsh7CPcLbwxxp099Da+Ncc06cNiOmVmiIT8DLuQ73ZBBs1e72E97W/bU74mN6bLpdU+Q/d/PwHzS6mp1QibT+Ms
9FSQUhlfoeumXGlCTsaW0iIyJmjixdfDTo5n9Z8A2rbAaLl1lxSuxOUtFS0cqE6gwsRxuJlt5qTUKKTP1NViZ47LFkJbivHm/jAypZPRP4TgWCrNin3kOBxu3TnCvsDD
mphn8L5CHu3ZMpc5vAXgFEAvC8awEMpIUh8vhWkPdwwJX0GKMGA7cxl6hOsDgE3ihSN9LvWJcQ08wLiwytO93J3TFeKmg93rlwOsVDQqM4O64oYh1GjONwJm/RBrkZdN
tvsj8HJZspLLJN9GuEad7/UCAwEAAaOCAUkwggFFMB0GA1UdDgQWBBSRfjOJxQh2I7iI9Frr/o3I7QfsTjAfBgNVHSMEGDAWgBSfpxVdAF5iXYP05dJlpxtTNRnpcjBf
BgNVHR8EWDBWMFSgUqBQhk5odHRwOi8vd3d3Lm1pY3Jvc29mdC5jb20vcGtpb3BzL2NybC9NaWNyb3NvZnQlMjBUaW1lLVN0YW1wJTIwUENBJTIwMjAxMCgxKS5jcmww
bAYIKwYBBQUHAQEEYDBeMFwGCCsGAQUFBzAChlBodHRwOi8vd3d3Lm1pY3Jvc29mdC5jb20vcGtpb3BzL2NlcnRzL01pY3Jvc29mdCUyMFRpbWUtU3RhbXAlMjBQQ0El
MjAyMDEwKDEpLmNydDAMBgNVHRMBAf8EAjAAMBYGA1UdJQEB/wQMMAoGCCsGAQUFBwMIMA4GA1UdDwEB/wQEAwIHgDANBgkqhkiG9w0BAQsFAAOCAgEAVrEqfq5rMRS3
utQBPdCnp9lz4EByQ4kuEmy4b831Ywzw5jnURO+bkKIWIRTHRsBym1ZiytJR1dQKc/x3ImaKMnqAL5B0Gh5i4cARpKMgAFcXGmlJxzSFEvS73i9ND8JnEgy4DdFfxcpN
tEKRwxLpMCkfJH2gRF/NwMr0M5X/26AzaFihIKXQLC/Esws1xS5w6M8wiRqtEc8EIHhAa/BOCtsENllyP2ScWUv/ndxXcBuBKwRc81Ikm1dpt8bDD93KgkRQ7SdQt/yZ
41zAoZ5vWyww9cGie0z6ecGHb9DpffmjdLdQZjswo/A5qirlMM4AivU47cOSlI2jukI3oB853V/7Wa2O/dnX0QF6+XRqypKbLCB6uq61juD5S9zkvuHIi/5fKZvqDSV1
hl2CS+R+izZyslyVRMP9RWzuPhs/lOHxRcbNkvFML6wW2HHFUPTvhZY+8UwHiEybB6bQL0RKgnPv2Mc4SCpAPPEPEISSlA7Ws2rSR+2TnYtCwisIKkDuB/NSmRg0i5LR
bzUYYfGQQHp59aVvuVARmM9hqYHMVVyk9QrlGHZR0fQ+ja1YRqnYRk4OzoP3f/KDJTxt2I7qhcYnYiLKAMNvjISNc16yIuereiZCe+SevRfpZIfZsiSaTZMeNbEgdVyt
oyVoKu1ZQbj9Qbl42d6oMpva9cL9DLUwggdxMIIFWaADAgECAhMzAAAAFcXna54Cm0mZAAAAAAAVMA0GCSqGSIb3DQEBCwUAMIGIMQswCQYDVQQGEwJVUzETMBEGA1UE
CBMKV2FzaGluZ3RvbjEQMA4GA1UEBxMHUmVkbW9uZDEeMBwGA1UEChMVTWljcm9zb2Z0IENvcnBvcmF0aW9uMTIwMAYDVQQDEylNaWNyb3NvZnQgUm9vdCBDZXJ0aWZp
Y2F0ZSBBdXRob3JpdHkgMjAxMDAeFw0yMTA5MzAxODIyMjVaFw0zMDA5MzAxODMyMjVaMHwxCzAJBgNVBAYTAlVTMRMwEQYDVQQIEwpXYXNoaW5ndG9uMRAwDgYDVQQH
EwdSZWRtb25kMR4wHAYDVQQKExVNaWNyb3NvZnQgQ29ycG9yYXRpb24xJjAkBgNVBAMTHU1pY3Jvc29mdCBUaW1lLVN0YW1wIFBDQSAyMDEwMIICIjANBgkqhkiG9w0B
AQEFAAOCAg8AMIICCgKCAgEA5OGmTOe0ciELeaLL1yR5vQ7VgtP97pwHB9KpbE51yMo1V/YBf2xK4OK9uT4XYDP/XE/HZveVU3Fa4n5KWv64NmeFRiMMtY0Tz3cywBAY
6GB9alKDRLemjkZrBxTzxXb1hlDcwUTIcVxRMTegCjhuje3XD9gmU3w5YQJ6xKr9cmmvHaus9ja+NSZk2pg7uhp7M62AW36MEBydUv626GIl3GoPz130/o5Tz9bshVZN
7928jaTjkY+yOSxRnOlwaQ3KNi1wjjHINSi947SHJMPgyY9+tVSP3PoFVZhtaDuaRr3tpK56KTesy+uDRedGbsoy1cCGMFxPLOJiss254o2I5JasAUq7vnGpF1tnYN74
kpEeHT39IM9zfUGaRnXNxF803RKJ1v2lIH1+/NmeRd+2ci/bfV+AutuqfjbsNkz2K26oElHovwUDo9Fzpk03dJQcNIIP8BDyt0cY7afomXw/TNuvXsLz1dhzPUNOwTM5
TI4CvEJoLhDqhFFG4tG9ahhaYQFzymeiXtcodgLiMxhy16cg8ML6EgrXY28MyTZki1ugpoMhXV8wdJGUlNi5UPkLiWHzNgY1GIRH29wb0f2y1BzFa/ZcUlFdEtsluq9Q
BXpsxREdcu+N+VLEhReTwDwV2xo3xwgVGD94q0W29R6HXtqPnhZyacaue7e3PmriLq0CAwEAAaOCAd0wggHZMBIGCSsGAQQBgjcVAQQFAgMBAAEwIwYJKwYBBAGCNxUC
BBYEFCqnUv5kxJq+gpE8RjUpzxD/LwTuMB0GA1UdDgQWBBSfpxVdAF5iXYP05dJlpxtTNRnpcjBcBgNVHSAEVTBTMFEGDCsGAQQBgjdMg30BATBBMD8GCCsGAQUFBwIB
FjNodHRwOi8vd3d3Lm1pY3Jvc29mdC5jb20vcGtpb3BzL0RvY3MvUmVwb3NpdG9yeS5odG0wEwYDVR0lBAwwCgYIKwYBBQUHAwgwGQYJKwYBBAGCNxQCBAweCgBTAHUA
YgBDAEEwCwYDVR0PBAQDAgGGMA8GA1UdEwEB/wQFMAMBAf8wHwYDVR0jBBgwFoAU1fZWy4/oolxiaNE9lJBb186aGMQwVgYDVR0fBE8wTTBLoEmgR4ZFaHR0cDovL2Ny
bC5taWNyb3NvZnQuY29tL3BraS9jcmwvcHJvZHVjdHMvTWljUm9vQ2VyQXV0XzIwMTAtMDYtMjMuY3JsMFoGCCsGAQUFBwEBBE4wTDBKBggrBgEFBQcwAoY+aHR0cDov
L3d3dy5taWNyb3NvZnQuY29tL3BraS9jZXJ0cy9NaWNSb29DZXJBdXRfMjAxMC0wNi0yMy5jcnQwDQYJKoZIhvcNAQELBQADggIBAJ1VffwqreEsH2cBMSRb4Z5yS/yp
b+pcFLY+TkdkeLEGk5c9MTO1OdfCcTY/2mRsfNB1OW27DzHkwo/7bNGhlBgi7ulmZzpTTd2YurYeeNg2LpypglYAA7AFvonoaeC6Ce5732pvvinLbtg/SHUB2RjebYIM
9W0jVOR4U3UkV7ndn/OOPcbzaN9l9qRWqveVtihVJ9AkvUCgvxm2EhIRXT0n4ECWOKz3+SmJw7wXsFSFQrP8DJ6LGYnn8AtqgcKBGUIZUnWKNsIdw2FzLixre24/LAl4
FOmRsqlb30mjdAy87JGA0j3mSj5mO0+7hvoyGtmW9I/2kQH2zsZ0/fZMcm8Qq3UwxTSwethQ/gpY3UA8x1RtnWN0SCyxTkctwRQEcb9k+SS+c23Kjgm9swFXSVRk2XPX
fx5bRAGOWhmRaw2fpCjcZxkoJLo4S5pu+yFUa2pFEUep8beuyOiJXk+d0tBMdrVXVAmxaQFEfnyhYWxz/gq77EFmPWn9y8FBSX5+k77L+DvktxW/tM4+pTFRhLy/AsGC
onsXHRWJjXD+57XQKBqJC4822rpM+Zv/Cuk0+CQ1ZyvgDbjmjJnW4SLq8CdCPSWU5nR0W2rRnj7tfqAxM328y+l7vzhwRNGQ8cirOoo6CGJ/2XBjU02N7oJtpQUQwXEG
ahC0HVUzWLOhcGbyoYIDTTCCAjUCAQEwgfmhgdGkgc4wgcsxCzAJBgNVBAYTAlVTMRMwEQYDVQQIEwpXYXNoaW5ndG9uMRAwDgYDVQQHEwdSZWRtb25kMR4wHAYDVQQK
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";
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

}

internal sealed class PatternJob
{
    internal readonly Session Session = Session.GetSession();
    internal readonly UFSession Uf = UFSession.GetUFSession();
    internal readonly Part Part;
    private readonly List<Operation> knownOperations = new List<Operation>();
    private readonly List<string> names = new List<string>();
    private bool allOperationsLoaded;
    internal string SelectedName { get { return Selected < 0 ? "" : names[Selected]; } }
    internal Operation SelectedOperation { get { return knownOperations[Selected]; } }
    internal List<Operation> Operations { get { OperationNames(); return knownOperations; } }
    internal List<string> OperationNames()
    {
        if (allOperationsLoaded) return names;
        CheckPart();
        var rows = new List<KeyValuePair<string,Operation>>();
        Tag first = knownOperations.Count == 0 ? Tag.Null : knownOperations[0].Tag;
        foreach (Operation op in Part.CAMSetup.CAMOperationCollection)
            if (op.Tag != first) rows.Add(new KeyValuePair<string,Operation>(op.Name,op));
        if (rows.Count == 0 && knownOperations.Count == 0)
            throw new InvalidOperationException("В рабочей детали нет CAM-операций.");
        rows.Sort(delegate(KeyValuePair<string,Operation> a, KeyValuePair<string,Operation> b) {
            return StringComparer.CurrentCultureIgnoreCase.Compare(a.Key,b.Key);
        });
        foreach (var row in rows) { names.Add(row.Key); knownOperations.Add(row.Value); }
        allOperationsLoaded = true;
        return names;
    }
    internal readonly List<NXObject> Sources = new List<NXObject>();
    internal readonly Point3d?[] Points = new Point3d?[3];
    private readonly PlaneOptions planeChoices = new PlaneOptions();
    internal PlanarBoundaryPlane Plane;
    internal int Selected = -1;
    internal bool HasPart, HasBlank, Finished, UndoUncertain;
    internal int? PartCount, BlankCount;
    internal string Stage = "Выбор операции", Note = "", Report = "";

    internal PatternJob()
    {
        Part = Session.Parts.Work;
        if (Part == null || Part.CAMSetup == null)
            throw new InvalidOperationException("Откройте рабочую деталь с CAM-операциями в Manufacturing.");
        int count; Tag[] tags;
        // A closed navigator still allows choosing the operation in the panel.
        try { Uf.UiOnt.AskSelectedNodes(out count, out tags); }
        catch (NXException) { return; }
        if (count == 1 && tags != null && tags.Length == 1)
        {
            var op = NXObjectManager.Get(tags[0]) as Operation;
            if (op != null && op.OwningPart != null && op.OwningPart.Tag == Part.Tag)
            {
                knownOperations.Add(op); names.Add(op.Name); ChooseOperation(0);
            }
        }
    }

    internal void CheckPart()
    {
        if (Session.Parts.Work == null || Session.Parts.Work.Tag != Part.Tag)
            throw new InvalidOperationException("Рабочая деталь изменилась. Откройте PATTERN_CURVE для нужного проекта.");
    }

    internal void ChooseOperation(int index)
    {
        CheckPart();
        if (index < 0 || index >= knownOperations.Count) throw new ArgumentOutOfRangeException("index");
        Selected = index;
        HasPart = HasBlank = false;
        PartCount = BlankCount = null;
        var builder = Part.CAMSetup.CAMOperationCollection.CreateBuilder(knownOperations[index]);
        try
        {
            var part = PatternEngine.BoundaryFor(builder, true);
            var blank = PatternEngine.BoundaryFor(builder, false);
            HasPart = part != null;
            HasBlank = blank != null;
            if (HasPart) PartCount = PatternEngine.BoundaryCount(Uf.Cambnd, SelectedOperation, CamGeomType.CamPart, part);
            if (HasBlank) BlankCount = PatternEngine.BoundaryCount(Uf.Cambnd, SelectedOperation, CamGeomType.CamBlank, blank);
            Note = HasPart || HasBlank ? "" : "В этой операции NX не предоставляет Part Boundaries или Blank Boundaries. Выберите другую операцию.";
        }
        finally { builder.Destroy(); }
    }

    internal bool PickCurves()
    {
        List<NXObject> fresh;
        using (var picker = new CurvePicker(Part,PATTERN_CURVE.Title + " — Кривые и кромки"))
            fresh = picker.Open();
        if (fresh == null) return false;
        if (fresh.Count == 0)
        {
            Note = "Ничего не выбрано. " + (Sources.Count == 0 ? "Укажите кривые или кромки в NX и нажмите ОК." : "Прежний набор сохранён.");
            return false;
        }
        Sources.Clear();
        Sources.AddRange(fresh);
        return true;
    }

    internal bool PickPoint(int index)
    {
        Session.UndoMarkId id = Session.SetUndoMark(Session.MarkVisibility.Invisible, "Выбор опорной точки");
        Point3d? next = null;
        try
        {
            next = PatternPointPicker.Open(index);
        }
        catch (TargetInvocationException error)
        {
            Exception cause = error.GetBaseException();
            var nx = cause as NXException;
            throw new InvalidOperationException((nx == null ? "" : "NX " + nx.ErrorCode + ": ") + cause.Message, error);
        }
        finally { Session.UndoToMark(id, null); Session.DeleteUndoMark(id, null); }
        if (next.HasValue) Points[index] = next;
        return next.HasValue;
    }

    internal bool PickPlane()
    {
        var selected = PlanarBoundaryPlane.Choose(Session, Part, Uf, "Выберите плоскость границ — " + PATTERN_CURVE.Title, planeChoices);
        if (selected == null) return false;
        Plane = selected;
        return true;
    }
}

// Custom Member Data > Stock. The checkbox is independent of ON/TANTO.
// A missing value preserves source settings. An explicit zero is a real override.
internal static class MemberStock
{
    internal static string Unit(Part part) { return part.PartUnits == BasePart.Units.Inches ? "in" : "мм"; }

    internal static double Parse(string text)
    {
        string value = text.Trim().Replace(',', '.');
        double n;
        if (value.Length > 32 || value.IndexOf('\0') >= 0 ||
            !Double.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                             CultureInfo.InvariantCulture, out n) || Double.IsInfinity(n) || Double.IsNaN(n))
            throw new ArgumentException("Введите числовой припуск, например 0,2 или -0,05.");
        return n == 0 ? 0 : n;
    }

    internal static void Validate(PatternJob job, bool partTarget, double? value, StringBuilder log)
    {
        if (!value.HasValue) return;
        if (!partTarget || !job.HasPart || !(job.SelectedOperation is PlanarMilling))
            throw new ArgumentException("Припуск доступен для Part Boundaries в операциях Planar Milling.");
        if (Double.IsNaN(value.Value) || Double.IsInfinity(value.Value))
            throw new ArgumentException("Недопустимое значение припуска.");
        log.AppendLine("Припуск Part: " + value.Value.ToString("G", CultureInfo.CurrentCulture) + " " +
                       Unit(job.Part) + ". Только обрабатываемые контуры, включая исходную позицию.");
    }

    internal static UFCambnd.AppData With(UFCambnd.AppData data, double? value)
    {
        if (value.HasValue) { data.has_stock = 1; data.stock = value.Value; }
        return data;
    }

    internal static bool Matches(BoundaryMemberSetPlanarMill member, double? value)
    {
        return !value.HasValue || (member != null && member.CustomStock && member.Stock == value.Value);
    }

    internal static bool Set(BoundaryMemberSetPlanarMill member, double? value)
    {
        if (Matches(member, value)) return false;
        if (member == null) throw new InvalidOperationException("NX не поддерживает припуск на этом элементе границы.");
        member.CustomStock = true;
        member.Stock = value.Value;
        return true;
    }
}

internal static class BoundarySides
{
    // The plain position tokens keep the NX default or the existing side.
    // A choice belongs to TANTO only. It cannot be sent independently of it.
    internal static int Parse(string value, out ToolSide? side)
    {
        side = null;
        switch (value)
        {
            case "source": return -1;
            case "ON": return 0;
            case "TANTO": return 1;
            case "TANTO/Inside": side = ToolSide.InsideOrLeft; return 1;
            case "TANTO/Outside": side = ToolSide.OutsideOrRight; return 1;
            default: throw new ArgumentException("Неверное положение или сторона инструмента.");
        }
    }

    // UF stores material side, whereas BoundarySet exposes tool side.
    // In NX the two are opposite for Part and coincide for Blank.
    internal static CamMaterialSide Material(bool part, ToolSide side)
    {
        bool outside = side == ToolSide.OutsideOrRight;
        return outside != part ? CamMaterialSide.CamMaterialSideOutRight : CamMaterialSide.CamMaterialSideInLeft;
    }

    internal static string Name(ToolSide side, bool closed)
    {
        return side == ToolSide.InsideOrLeft ? (closed ? "Inside" : "Left") : (closed ? "Outside" : "Right");
    }
}

internal static class PatternEngine
{
    internal static string P(Point3d value)
    {
        return String.Format(CultureInfo.CurrentCulture, "({0:0.###}, {1:0.###}, {2:0.###})", value.X, value.Y, value.Z);
    }
    internal static V AsV(Point3d p) { return new V(p.X, p.Y, p.Z); }
    internal static V Offset(V x, V y, int i, int j)
    {
        return new V(i*x.X + j*y.X, i*x.Y + j*y.Y, i*x.Z + j*y.Z);
    }
    private static Point3d Translate(V p, V d) { return new Point3d(p.X+d.X, p.Y+d.Y, p.Z+d.Z); }
    private static Matrix3x3 Identity()
    {
        var result = new Matrix3x3();
        result.Xx = result.Yy = result.Zz = 1;
        return result;
    }

    internal static Boundary BoundaryFor(OperationBuilder builder, bool part)
    {
        // CreateBuilder returns the actual template-specific editor, even for a renamed operation.
        // Some turning editors expose their part boundary as CustomPartBoundary.
        string[] names = part ? new[] { "PartBoundary", "CustomPartBoundary" } : new[] { "BlankBoundary" };
        foreach (string name in names)
        {
            PropertyInfo prop = builder.GetType().GetProperty(name);
            if (prop == null || !typeof(Boundary).IsAssignableFrom(prop.PropertyType)) continue;
            try { return prop.GetValue(builder, null) as Boundary; }
            catch (TargetInvocationException e) { throw new InvalidOperationException("NX не смог открыть " + name + ".", e.InnerException ?? e); }
        }
        return null;
    }

    internal static void Steps(Point3d?[] points, int nx, int ny, double tolerance, out V x, out V y)
    {
        if (nx < 1 || ny < 1 || (long)nx * ny > Int32.MaxValue)
            throw new ArgumentException("Введите целое положительное количество по каждой оси в пределах счётчика NX.");
        if (points == null || points.Length != 3 || !points[0].HasValue ||
            (nx > 1 && !points[1].HasValue) || (ny > 1 && !points[2].HasValue))
            throw new InvalidOperationException("Укажите начало и следующую точку каждого используемого направления.");
        V o = AsV(points[0].Value);
        x = nx > 1 ? AsV(points[1].Value) - o : new V();
        y = ny > 1 ? AsV(points[2].Value) - o : new V();
        if (!o.Finite || !x.Finite || !y.Finite || !Offset(x, y, nx-1, ny-1).Finite)
            throw new ArgumentException("Координаты массива выходят за допустимый диапазон.");
        if ((nx > 1 && x.Length <= tolerance) || (ny > 1 && y.Length <= tolerance))
            throw new ArgumentException("Следующая точка должна отстоять от начала больше допуска модели.");
        if (nx > 1 && ny > 1 && V.Cross(x, y).Length <= tolerance * Math.Max(x.Length, y.Length))
            throw new ArgumentException("Три точки лежат на одной прямой в пределах допуска модели. Укажите другое направление.");
    }

    internal sealed class Source
    {
        internal NXObject Geometry;
        internal int Type, Subtype;
        internal V A, Mid, B;
    }

    internal static Source ReadSource(Part part, UFSession uf, Tag tag, bool needCopy = true)
    {
        var geometry = NXObjectManager.Get(tag) as NXObject;
        if (!(geometry is ICurve) || geometry.IsOccurrence || geometry.OwningPart == null || geometry.OwningPart.Tag != part.Tag)
            throw new InvalidOperationException("Нужна кривая или кромка рабочей детали. Объект " + tag + ".");
        V[] p = Samples(uf, tag);
        var source = new Source { Geometry = geometry, A = p[0], Mid = p[1], B = p[2] };
        if (geometry is Edge)
        {
            // Direct assignments use the edge itself and require no extracted curve.
            if (!needCopy) return source;
            // An edge's UF type describes topology. The extractor takes the underlying curve type.
            var session = Session.GetSession();
            var mark = session.SetUndoMark(Session.MarkVisibility.Invisible, "Тип кривой кромки");
            try {
                Tag curve; uf.Modl.CreateCurveFromEdge(tag, out curve);
                uf.Obj.AskTypeAndSubtype(curve, out source.Type, out source.Subtype);
            } finally { session.UndoToMark(mark,null); session.DeleteUndoMark(mark,null); }
        }
        else uf.Obj.AskTypeAndSubtype(tag, out source.Type, out source.Subtype);
        return source;
    }

    internal static Tag[] TagsAt(Part part, UFSession uf, IList<Source> sources, bool original, V delta, double tol, List<Tag> copies)
    {
        var result = new Tag[sources.Count];
        Xform xf = original ? null : part.Xforms.CreateXform(Translate(new V(), delta), Identity(), SmartObject.UpdateOption.AfterModeling, 1.0);
        for (int i = 0; i < sources.Count; ++i)
        {
            var source = sources[i];
            if (original) { result[i] = source.Geometry.Tag; continue; }
            var copy = part.Curves.CreateExtractedCurve((ICurve)source.Geometry, source.Type, source.Subtype, xf, tol, SmartObject.UpdateOption.AfterModeling) as Curve;
            if (copy == null || copy.Tag == source.Geometry.Tag) throw new InvalidOperationException("NX не создал копию " + source.Geometry.Tag + ".");
            result[i] = copy.Tag;
            copies.Add(copy.Tag);
            copy.SetVisibility(SmartObject.VisibilityOption.Visible);
            V[] p = Samples(uf, copy.Tag);
            if ((p[0]-source.A-delta).Length > tol || (p[1]-source.Mid-delta).Length > tol || (p[2]-source.B-delta).Length > tol)
                throw new InvalidOperationException("Смещение копии отличается от заданного для " + source.Geometry.Tag + ".");
        }
        return result;
    }

    internal static PatternSnapshot.Saved EffectiveRows(UFSession uf, Operation op, CamGeomType role, PatternSnapshot.Saved before)
    {
        return Effective(uf, op, new Target { Kind = role, Before = before });
    }
    internal static void RestoreDefaults(UFCambnd api, Tag op, CamGeomType role, PatternSnapshot.Saved untouched)
    {
        RestoreMemberDefaults(api, op, new Target { Kind = role, Effective = untouched }, null);
    }

    // UF evaluator limits are native parameters, also for trimmed arcs and rational splines.
    private static V[] Samples(UFSession uf, Tag curve)
    {
        IntPtr evaluator;
        uf.Eval.Initialize2(curve, out evaluator);
        try
        {
            var limits = new double[2];
            uf.Eval.AskLimits(evaluator, limits);
            V[] result = new V[3];
            for (int i = 0; i < 3; i++)
            {
                double[] pt = new double[3];
                uf.Eval.Evaluate(evaluator, 0, limits[0]+(limits[1]-limits[0])*i*0.5, pt, new double[3]);
                result[i] = new V(pt[0], pt[1], pt[2]);
                if (!result[i].Finite) throw new InvalidOperationException("NX вернул некорректную точку кривой " + curve + ".");
            }
            return result;
        }
        finally { uf.Eval.Free(evaluator); }
    }

    internal static string Key(IEnumerable<Tag> tags)
    {
        var numbers = new List<uint>();
        foreach (Tag tag in tags) numbers.Add((uint)tag);
        numbers.Sort();
        return String.Join(",", numbers);
    }

    private sealed class Target
    {
        internal string Name;
        internal CamGeomType Kind;
        internal bool Enabled, Tanto;
        internal ToolSide? Side;
        internal CamMaterialSide? RequestedMaterial
        {
            get { return Side.HasValue ? (CamMaterialSide?)BoundarySides.Material(Kind == CamGeomType.CamPart, Side.Value) : null; }
        }
        internal double? Stock;
        internal string Mode { get { return Tanto ? "TANTO" : "ON"; } }
        internal BoundarySet.ToolPositionTypes Position { get { return Tanto ? BoundarySet.ToolPositionTypes.Contact : BoundarySet.ToolPositionTypes.On; } }
        internal bool MatchesSettings(BoundarySet row)
        {
            if (row.ToolPosition != Position || (Side.HasValue && row.ToolSide != Side.Value))
                return false;
            foreach (var member in row.BoundaryMemberList.GetContents())
            {
                var planar = member as BoundaryMemberSetPlanarMill;
                if (!MemberStock.Matches(planar, Stock)) return false;
                if (planar != null && planar.ToolPosition != (Tanto ? 1 : 0)) return false;
            }
            return true;
        }
        internal PatternSnapshot.Saved Before, Effective;
        internal readonly Dictionary<string,bool> Expected = new Dictionary<string,bool>();
        internal readonly HashSet<string> Existing = new HashSet<string>();
        internal readonly Dictionary<string,bool> Revise = new Dictionary<string,bool>();
        internal int Reused, Removed;
        internal CamMaterialSide MaterialSide;
    }

    private static IEnumerable<Tag> GeometryParents(Operation op)
    {
        var visited = new HashSet<Tag>();
        for (NCGroup parent = op.GetParent(CAMSetup.View.Geometry); parent != null && visited.Add(parent.Tag); parent = parent.GetParent())
            yield return parent.Tag;
    }

    // Count contours, not their member curves. Do not read every member or its cutting data just to draw a badge.
    private static int? LocalCount(UFCambnd api, Tag owner, CamGeomType kind)
    {
        int count; IntPtr[] handles;
        api.AskBoundaries(owner, kind, out count, out handles);
        if (count > 0) return count;
        bool inherited;
        api.IsInherited(owner, kind, out inherited);
        return inherited ? (int?)null : 0;
    }

    internal static int? BoundaryCount(UFCambnd api, Operation op, CamGeomType kind, Boundary editor)
    {
        try
        {
            int? count = LocalCount(api, op.Tag, kind);
            if (count.HasValue) return count;
            foreach (Tag parent in GeometryParents(op))
            {
                count = LocalCount(api, parent, kind);
                if (count.HasValue) return count;
            }
            return 0;
        }
        catch (NXException)
        {
            // Some editors (e.g. PLANAR_TEXT) have no UF list. Their initial empty row is a placeholder.
            try
            {
                int count = 0;
                foreach (var row in editor.BoundaryList.GetContents())
                    if (row.BoundaryMemberList.Length > 0 || row.PointList.Size > 0 || row.SelectObject.Value != null) ++count;
                return count;
            }
            catch (NXException) { return null; }
        }
    }

    private static PatternSnapshot.Saved Effective(UFSession uf, Operation op, Target target)
    {
        var local = target.Before;
        if (!local.Inherited || local.Boundaries.Count != 0) return local;
        foreach (Tag parent in GeometryParents(op))
        {
            var saved = PatternSnapshot.Read(uf.Cambnd, parent, target.Kind);
            if (saved.Boundaries.Count > 0) return saved;
            if (!saved.Inherited) break;
        }
        return local;
    }

    internal static string Members(BoundarySet row, bool requireEdge = false)
    {
        var tags = new List<Tag>();
        foreach (BoundaryMemberSet item in row.BoundaryMemberList.GetContents())
        {
            var geometry = item == null ? null : item.Geometry;
            if (geometry == null) return null;
            if (geometry is Edge) requireEdge = false;
            tags.Add(geometry.Tag);
        }
        return tags.Count == 0 || requireEdge ? null : Key(tags);
    }

    private static BoundarySet.BoundaryTypes Shape(bool closed)
    {
        return closed ? BoundarySet.BoundaryTypes.Closed : BoundarySet.BoundaryTypes.Open;
    }

    private static void Append(UFSession uf, Operation op, Target target, Tag[] tags, bool closed, PlanarBoundaryPlane plane)
    {
        var definition = new UFCambnd.BoundaryData {
            boundary_type = closed ? CamBoundaryType.CamBoundaryTypeClosed : CamBoundaryType.CamBoundaryTypeOpen,
            material_side = target.MaterialSide,
            plane_type = 1, origin = new double[3], matrix = new double[] {1,0,0, 0,1,0, 0,0,1}
        };
        if (plane != null) plane.SetDefinition(ref definition);
        var memberData = new UFCambnd.AppData[tags.Length];
        for (int i=0; i<tags.Length; i++) memberData[i] = new UFCambnd.AppData {
            has_stock = target.Stock.HasValue ? 1 : 0, stock = target.Stock.GetValueOrDefault(),
            // Non-planar editors may only accept the position at boundary level.
            tolerances = new double[2], has_tool_position = op is PlanarMilling ? 1 : 0,
            tool_position = target.Tanto ? CamToolPosition.CamToolPositionTanto : CamToolPosition.CamToolPositionOn
        };
        uf.Cambnd.AppendBndFromCurve(op.Tag, target.Kind, tags.Length, tags, ref definition, memberData);
    }

    private static void SetPositions(Part part, UFSession uf, Operation op, Target[] targets, PlanarBoundaryPlane plane)
    {
        bool changed = false;
        var editor = part.CAMSetup.CAMOperationCollection.CreateBuilder(op);
        try
        {
            foreach (var target in targets)
            {
                if (!target.Enabled || target.Expected.Count + target.Revise.Count == 0) continue;
                var rows = BoundaryFor(editor, target.Kind == CamGeomType.CamPart).BoundaryList.GetContents();
                foreach (var row in rows)
                {
                    string key = Members(row);
                    bool closed;
                    if (key == null || !(target.Expected.TryGetValue(key, out closed) || target.Revise.TryGetValue(key,out closed))
                        || row.BoundaryType != Shape(closed) || (plane != null && !plane.SamePlane(row)) || target.MatchesSettings(row)) continue;
                    if (row.ToolPosition != target.Position) row.ToolPosition = target.Position;
                    if (target.Side.HasValue && row.ToolSide != target.Side.Value) row.ToolSide = target.Side.Value;
                    foreach (var item in row.BoundaryMemberList.GetContents())
                    {
                        var planar = item as BoundaryMemberSetPlanarMill;
                        if (planar != null && planar.ToolPosition != (target.Tanto ? 1 : 0)) planar.ToolPosition = target.Tanto ? 1 : 0;
                        MemberStock.Set(planar, target.Stock);
                    }
                    changed = true;
                }
            }
            if (changed) editor.Commit();
        }
        finally { editor.Destroy(); }
        if (changed)
            foreach (var target in targets)
                RestoreMemberDefaults(uf.Cambnd, op.Tag, target, plane);
    }

    // A builder commit can turn an unset member position into an explicit override on other boundaries.
    // Only restore an unambiguous original with the same geometry, definition and non-position settings.
    private static void RestoreMemberDefaults(UFCambnd api, Tag operation, Target target, PlanarBoundaryPlane plane)
    {
        var prior = target.Effective ?? target.Before;
        if (prior == null || prior.Boundaries.Count == 0) return;
        var previous = new Dictionary<string,PatternSnapshot.Entry>();
        foreach (var old in prior.Boundaries)
        {
            string id = old.Definition.boundary_type + "|" + old.WithoutPosition;
            if (previous.ContainsKey(id)) previous[id] = null;
            else previous.Add(id, old);
        }
        var current = PatternSnapshot.Read(api, operation, target.Kind);
        if (current.Inherited) return;
        foreach (var row in current.Boundaries)
        {
            PatternSnapshot.Entry old;
            if (!previous.TryGetValue(row.Definition.boundary_type + "|" + row.WithoutPosition, out old)
                || old == null || old.Key == row.Key || (target.Revise.ContainsKey(Key(row.Tags)) && (plane == null || plane.SamePlane(row.Definition)))) continue;
            int count; IntPtr[] items;
            api.AskBoundaryItems(row.Handle, out count, out items);
            if (count != old.Members.Length) throw new InvalidOperationException(target.Name + ": изменилось число элементов исходной границы.");
            for (int i=0; i<count; i++)
                if (old.Members[i].has_tool_position == 0 && row.Members[i].has_tool_position != 0)
                {
                    var settings = old.Members[i];
                    api.SetItemAppData(operation, target.Kind, row.Handle, items[i], ref settings);
                }
        }
    }

    private static void Verify(Part part, UFSession uf, Operation op, Target[] targets, PlanarBoundaryPlane plane)
    {
        var check = part.CAMSetup.CAMOperationCollection.CreateBuilder(op);
        try
        {
            foreach (var target in targets)
            {
                if (target.Before == null) continue;
                var after = PatternSnapshot.Read(uf.Cambnd, op.Tag, target.Kind);
                if (!target.Enabled || target.Expected.Count + target.Revise.Count + target.Removed == 0)
                {
                    if (!target.Before.SameAs(after)) throw new InvalidOperationException(target.Name + ": изменились прежние границы.");
                    continue;
                }
                var prior = target.Effective.Keys(target.Revise, plane, target.Stock, target.RequestedMaterial);
                var actual = after.Keys(target.Revise, plane);
                var counts = new Dictionary<string,int>();
                foreach (string key in actual) { int n; counts.TryGetValue(key, out n); counts[key] = n + 1; }
                foreach (string key in prior)
                {
                    int n;
                    if (!counts.TryGetValue(key, out n) || n == 0)
                        throw new InvalidOperationException(target.Name + ": NX не сохранил исходную или наследуемую границу с прежними параметрами.");
                    counts[key] = n-1;
                }
                if (actual.Count != prior.Count + target.Expected.Count)
                    throw new InvalidOperationException(target.Name + ": ожидалось границ " + (prior.Count+target.Expected.Count) + ", прочитано " + actual.Count + ".");
                var collection = BoundaryFor(check, target.Kind == CamGeomType.CamPart);
                if (collection == null) throw new InvalidOperationException(target.Name + ": редактор недоступен при повторной проверке.");
                var found = new HashSet<string>();
                var unmatched = new List<string>();
                foreach (var row in collection.BoundaryList.GetContents())
                {
                    string key = Members(row);
                    bool closed;
                    if (key == null) continue;
                    if (!(target.Expected.TryGetValue(key, out closed) || target.Revise.TryGetValue(key,out closed)) || row.BoundaryType != Shape(closed) || !target.MatchesSettings(row) || (plane != null && !plane.SamePlane(row)))
                    {
                        if (unmatched.Count < 4) unmatched.Add("[" + key + "] " + row.BoundaryType + ", " + row.ToolPosition + ", " + row.PlaneType +
                            (plane != null && row.PlaneType == BoundarySet.PlaneTypes.UserDefined && row.Plane != null ?
                               ", точка " + P(row.Plane.Origin) + ", нормаль " + row.Plane.Normal.ToString() : ""));
                        continue;
                    }
                    found.Add(key);
                }
                if (found.Count != target.Expected.Count + target.Revise.Count)
                {
                    var missing = new List<string>();
                    var required = new Dictionary<string,bool>(target.Expected);
                    foreach (var item in target.Revise) required.Add(item.Key,item.Value);
                    foreach (var item in required)
                        if (!found.Contains(item.Key) && missing.Count < 4) missing.Add("[" + item.Key + "] " + Shape(item.Value));
                    throw new InvalidOperationException(target.Name + ": NX подтвердил состав кривых, плоскость, тип Open/Closed и параметры элементов, положение " + target.Mode + " для " +
                        found.Count + " из " + required.Count + " назначенных границ. Ожидались: " + String.Join(" / ",missing) +
                        ". Прочитаны: " + String.Join(" / ",unmatched) + ".");
                }
            }
        }
        finally { check.Destroy(); }
    }

    // Remove only complete curve contours owned by this operation. Never edit a parent group
    // or split a boundary containing edges, faces or unresolved geometry.
    private static void RemoveCurveBoundaries(UFCambnd api, Tag operation, Target target)
    {
        if (!target.Enabled || target.Before.Inherited || target.Before.Boundaries.Count == 0) return;
        var local = PatternSnapshot.Read(api, operation, target.Kind);
        if (!local.SameAs(target.Before))
            throw new InvalidOperationException(target.Name + ": состав границ изменился перед заменой.");
        var keep = new PatternSnapshot.Saved();
        var remove = new List<int>();
        for (int i=0; i<local.Boundaries.Count; ++i)
        {
            var row = local.Boundaries[i];
            if (row.Tags.Length > 0 && Array.TrueForAll(row.Tags, tag => tag != Tag.Null && NXObjectManager.Get(tag) is Curve))
                remove.Add(i);
            else keep.Boundaries.Add(row);
        }
        if (remove.Count == 0) return;
        if (keep.Boundaries.Count == 0) api.DeleteBoundaries(operation, target.Kind);
        else
        {
            // UF handles belong to the current boundary list. Recheck them after each deletion.
            for (int k=remove.Count-1; k>=0; --k)
            {
                int i=remove[k], count;
                IntPtr[] handles;
                api.AskBoundaries(operation, target.Kind, out count, out handles);
                if (i >= count || handles == null || handles.Length != count || handles[i] != local.Boundaries[i].Handle)
                    throw new InvalidOperationException(target.Name + ": NX изменил список границ во время замены.");
                api.DeleteBoundary(operation, target.Kind, handles[i]);
            }
        }
        var remaining = PatternSnapshot.Read(api, operation, target.Kind);
        if (!keep.SameAs(remaining))
            throw new InvalidOperationException(target.Name + ": не удалось подтвердить состав оставшихся границ.");
        // The original snapshot remains intact for rollback. Only the retained rows must survive the new assignment.
        target.Effective = remaining;
        target.Removed = remove.Count;
    }

    internal static void Apply(PatternJob job, int nx, int ny, bool usePart, bool useBlank, bool partTanto = false, bool blankTanto = false, bool replaceCurves = false, double? stock = null,
                               ToolSide? partSide = null, ToolSide? blankSide = null)
    {
        job.CheckPart();
        if (job.Finished || job.UndoUncertain) throw new InvalidOperationException("Этот запуск завершён.");
        if (job.Selected < 0 || (!usePart && !useBlank) || usePart && !job.HasPart || useBlank && !job.HasBlank)
            throw new InvalidOperationException("Выберите операцию и доступные наборы границ.");
        if (job.Sources.Count == 0) throw new InvalidOperationException("Сначала выберите кривые или кромки.");
        var part = job.Part;
        var uf = job.Uf;
        var op = job.SelectedOperation;
        var log = new StringBuilder(PATTERN_CURVE.Title).AppendLine().AppendLine("Операция: " + op.Name + " [" + op.Tag + "] " + op.GetType().Name);
        var targets = new[] {
            new Target { Name = "Part Boundaries", Kind = CamGeomType.CamPart, Enabled = usePart, Tanto = partTanto, Stock = stock, Side = partTanto ? partSide : null },
            new Target { Name = "Blank Boundaries", Kind = CamGeomType.CamBlank, Enabled = useBlank, Tanto = blankTanto, Side = blankTanto ? blankSide : null }
        };
        var copies = new List<Tag>();
        Session.UndoMarkId mark = default(Session.UndoMarkId);
        bool marked = false;
        try
        {
            MemberStock.Validate(job, usePart, stock, log);
            bool direct = nx == 1 && ny == 1;
            job.Stage = direct ? "Проверка кривых и кромок" : "Проверка геометрии массива";
            double tol;
            uf.Modl.AskDistanceToleranceOfPart(part.Tag, out tol);
            if (!(tol > 0) || Double.IsInfinity(tol)) throw new InvalidOperationException("Не удалось прочитать допуск рабочей детали.");
            V dx = new V(), dy = new V();
            if (!direct) Steps(job.Points, nx, ny, tol, out dx, out dy);
            if ((long)nx*ny*job.Sources.Count > Int32.MaxValue)
                throw new ArgumentException("Количество выбранных элементов с учётом копий превышает диапазон NX.");
            int edges = 0;
            foreach (var item in job.Sources) if (item is Edge) ++edges;
            log.AppendLine("Кривых: " + (job.Sources.Count-edges) + ". Кромок: " + edges + ".");
            if (direct) log.AppendLine("Без массива.");
            else
            {
                log.AppendLine("Массив: " + nx + " × " + ny + " = " + ((long)nx*ny) + " позиций.");
                for (int k=0; k<3; k++) log.AppendLine(new[] {"Начало", "Точка X", "Точка Y"}[k] + ": " +
                    (job.Points[k].HasValue ? P(job.Points[k].Value) : "не используется"));
            }
            log.AppendLine("Плоскость: " + (job.Plane == null ? "Automatic" : job.Plane.Description));
            log.AppendLine("Назначение: " + String.Join(", ", Array.ConvertAll(Array.FindAll(targets, t => t.Enabled), t => t.Name + " — " + t.Mode)));
            var sources = new List<Source>();
            var ends = new List<PatternChains.Ends>();
            foreach (NXObject curve in job.Sources)
            {
                var src = ReadSource(part, uf, curve.Tag, !direct);
                sources.Add(src);
                ends.Add(new PatternChains.Ends(src.A, src.B));
            }
            var chains = PatternChains.Build(ends, tol);
            if (chains.Count == 0) throw new InvalidOperationException("Нет контуров для добавления в операцию.");
            log.AppendLine((direct ? "Исходных контуров: " : "Контуров в одной позиции: ") + chains.Count + ".");
            foreach (var target in targets)
                if (target.Enabled && target.Side.HasValue)
                {
                    var labels = new List<string>();
                    if (chains.Exists(x => x.Closed)) labels.Add(BoundarySides.Name(target.Side.Value, true));
                    if (chains.Exists(x => !x.Closed)) labels.Add(BoundarySides.Name(target.Side.Value, false));
                    log.AppendLine(target.Name + " — сторона инструмента: " + String.Join(" / ", labels.ToArray()) + ".");
                }
            mark = job.Session.SetUndoMark(Session.MarkVisibility.Visible, "PATTERN_CURVE");
            marked = true;
            job.Stage = "Чтение границ операции";
            var builder = part.CAMSetup.CAMOperationCollection.CreateBuilder(op);
            try
            {
                for (int k=0; k<2; k++)
                {
                    var target = targets[k];
                    var boundary = BoundaryFor(builder, k == 0);
                    if (boundary == null)
                    {
                        if (target.Enabled) throw new InvalidOperationException(target.Name + " недоступны.");
                        continue;
                    }
                    target.Before = PatternSnapshot.Read(uf.Cambnd, op.Tag, target.Kind);
                    if (!target.Enabled) continue;
                    target.Effective = Effective(uf, op, target);
                    var list = boundary.BoundaryList;
                    // Replacement keeps contours that contain an edge. Match those before
                    // appending, even when other (curve-only) rows will be removed.
                    bool replaceLocal = replaceCurves && !target.Before.Inherited;
                    if (!replaceLocal || edges > 0)
                    {
                        foreach (var row in list.GetContents())
                        {
                            string key = Members(row, replaceLocal);
                            if (key != null && (job.Plane == null || job.Plane.SamePlane(row)))
                            {
                                string match = key + "/" + row.BoundaryType;
                                if (!target.Existing.Add(match) && (target.Stock.HasValue || target.Side.HasValue)) target.Existing.Add(match + "/ambiguous");
                                if (!target.MatchesSettings(row)) target.Existing.Add(match + "/change");
                            }
                        }
                    }
                    if (target.Side.HasValue)
                    {
                        target.MaterialSide = target.RequestedMaterial.Value;
                        continue;
                    }
                    // Give the temporary set to this uncommitted builder before reading ToolSide.
                    // Otherwise its member list can survive Destroy() and block part close (NX 580079).
                    BoundarySet defaults;
                    if (boundary is BoundaryPlanarMill) defaults = boundary.CreateBoundarySetPlanarMill();
                    else if (builder.GetType().Name.IndexOf("Turning", StringComparison.OrdinalIgnoreCase) >= 0)
                        defaults = boundary.CreateBoundaryTurnSet();
                    else defaults = boundary.CreateBoundaryMillingSet();
                    list.Append(defaults);
                    target.MaterialSide = defaults.ToolSide == BoundarySet.ToolSideTypes.OutsideOrRight
                        ? CamMaterialSide.CamMaterialSideOutRight : CamMaterialSide.CamMaterialSideInLeft;
                }
            }
            finally { builder.Destroy(); }
            if (replaceCurves)
            {
                job.Stage = "Замена контуров из кривых";
                foreach (var target in targets) RemoveCurveBoundaries(uf.Cambnd, op.Tag, target);
            }
            for (int j=0; j<ny; j++)
            for (int i=0; i<nx; i++)
            {
                job.Stage = direct ? "Добавление исходных контуров" : "Позиция X " + (i+1) + ", Y " + (j+1);
                bool original = i == 0 && j == 0;
                V d = Offset(dx, dy, i, j);
                var position = TagsAt(part, uf, sources, original, d, tol, copies);
                foreach (var chain in chains)
                {
                    var tags = new Tag[chain.Items.Count];
                    for (int k=0; k<tags.Length; k++) tags[k] = position[chain.Items[k]];
                    string key = Key(tags);
                    for (int k=0; k<2; k++)
                    {
                        var target = targets[k];
                        if (!target.Enabled) continue;
                        string match = key + "/" + Shape(chain.Closed);
                        if (original && target.Existing.Contains(match))
                        {
                            if (target.Existing.Contains(match + "/ambiguous"))
                                throw new InvalidOperationException("Найдено несколько совпадающих контуров в " + target.Name + ". Уточните плоскость или выберите границу из операции.");
                            if (target.Existing.Contains(match + "/change")) target.Revise.Add(key, chain.Closed);
                            else target.Reused++;
                            continue;
                        }
                        Append(uf, op, target, tags, chain.Closed, job.Plane);
                        target.Expected.Add(key, chain.Closed);
                    }
                }
            }
            job.Stage = "Положение инструмента и припуск на контурах";
            SetPositions(part, uf, op, targets, job.Plane);
            job.Stage = "Повторное чтение границ";
            Verify(part, uf, op, targets, job.Plane);
            foreach (var target in targets) if (target.Enabled)
            {
                if (replaceCurves)
                    log.AppendLine(target.Name + ": удалено прежних контуров из кривых " + target.Removed +
                        (target.Before.Inherited ? ". Унаследованные границы сохранены." : "."));
                log.AppendLine(target.Name + ": добавлено " + target.Expected.Count + ", уже назначено " + target.Reused + ", обновлено контуров: " + target.Revise.Count + ". Положение: " + target.Mode + ".");
            }
            log.AppendLine("Создано копий кривых: " + copies.Count + ".");
            if (Array.TrueForAll(targets,t => t.Expected.Count == 0 && t.Revise.Count == 0 && t.Removed == 0))
                job.Session.DeleteUndoMark(mark, null);
            marked = false;
            job.Finished = true;
            job.Note = (direct ? "Готово. " : "Готово. Позиций: " + ((long)nx*ny) + ". ") +
                       (replaceCurves ? "Удалено границ: " + (targets[0].Removed+targets[1].Removed) + ". " : "") +
                       "Добавлено границ: " + (targets[0].Expected.Count+targets[1].Expected.Count) + ".";
            int revised = targets[0].Revise.Count + targets[1].Revise.Count;
            if (revised != 0) job.Note += " Обновлено контуров: " + revised + ".";
            log.AppendLine(job.Note);
            try { uf.UiOnt.Refresh(); } catch (Exception e) { log.AppendLine("Обновление навигатора: " + e.Message); }
        }
        catch (Exception error)
        {
            log.AppendLine("Этап: " + job.Stage).AppendLine(PATTERN_CURVE.ErrorDetails(error));
            if (marked)
            {
                try
                {
                    job.Session.UndoToMark(mark, null);
                    foreach (var target in targets)
                        if (target.Before != null && !target.Before.SameAs(PatternSnapshot.Read(uf.Cambnd, op.Tag, target.Kind)))
                            throw new InvalidOperationException("После отката отличается " + target.Name + ".");
                    foreach (Tag tag in copies)
                        if (uf.Obj.AskStatus(tag) == UFConstants.UF_OBJ_ALIVE)
                            throw new InvalidOperationException("После отката осталась кривая " + tag + ".");
                    job.Session.DeleteUndoMark(mark, null);
                    log.AppendLine("Откат проверен. Исходные границы восстановлены, созданные копии удалены.");
                }
                catch (Exception undo)
                {
                    job.UndoUncertain = true;
                    log.AppendLine("Полный откат не подтверждён. Проверьте операцию перед сохранением.").AppendLine(PATTERN_CURVE.ErrorDetails(undo));
                }
            }
            throw;
        }
        finally { job.Report = log.ToString(); }
    }
}

internal sealed class PlanarBoundaryPlane
{
    private readonly Point3d origin;
    private readonly Vector3d normal;
    private readonly double[] rotation = new double[9];

    internal PlanarBoundaryPlane(Part part, UFSession uf, Point3d point, Vector3d direction)
    {
        origin = point;
        if (!Finite(point.X) || !Finite(point.Y) || !Finite(point.Z) || !TryUnit(direction, out normal))
            throw new InvalidOperationException("NX не вернул корректную точку и нормаль выбранной плоскости.");
        uf.Mtx3.InitializeZ(new double[] { normal.X, normal.Y, normal.Z }, rotation);
    }

    internal static PlanarBoundaryPlane Choose(Session session, Part part, UFSession uf, string title, PlaneOptions options)
    {
        // Keep only the solved plane. Native preview objects and expressions belong to the picker.
        var mark = session.SetUndoMark(Session.MarkVisibility.Invisible, "Выбор плоскости границ");
        try { using (var dialog = new PlaneUI(part,uf,title,options)) return dialog.Open(); }
        finally { session.UndoToMark(mark,null); session.DeleteUndoMark(mark,null); }
    }

    public void SetDefinition(ref UFCambnd.BoundaryData data)
    {
        data.plane_type = 0; // UF_CAMBND user defined
        data.origin = new double[] { origin.X, origin.Y, origin.Z };
        data.matrix = (double[])rotation.Clone();
    }

    private static bool Finite(double value) { return !Double.IsNaN(value) && !Double.IsInfinity(value); }

    private static bool TryUnit(Vector3d direction, out Vector3d unit)
    {
        double length = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z);
        unit = new Vector3d();
        if (!Finite(length) || length <= 0) return false;
        unit = new Vector3d(direction.X / length, direction.Y / length, direction.Z / length);
        return true;
    }

    private bool Matches(Point3d point, Vector3d direction)
    {
        Vector3d unit;
        if (!TryUnit(direction, out unit)) return false;
        // Multiple origins and in-plane X axes describe the same plane. Its normal sense matters for TANTO.
        double distance = (point.X - origin.X) * normal.X + (point.Y - origin.Y) * normal.Y + (point.Z - origin.Z) * normal.Z;
        double dx = unit.X - normal.X, dy = unit.Y - normal.Y, dz = unit.Z - normal.Z;
        return Math.Abs(distance) <= 1e-6 && dx * dx + dy * dy + dz * dz <= 1e-12;
    }

    private static string Describe(Point3d point, Vector3d direction)
    {
        return String.Format(CultureInfo.InvariantCulture, "точка ({0:G12}, {1:G12}, {2:G12}), нормаль ({3:G12}, {4:G12}, {5:G12})",
            new object[] { point.X, point.Y, point.Z, direction.X, direction.Y, direction.Z });
    }
    public string Description { get { return Describe(origin, normal); } }

    internal bool SamePlane(UFCambnd.BoundaryData data)
    {
        return data.plane_type == 0 && Matches(new Point3d(data.origin[0], data.origin[1], data.origin[2]),
            new Vector3d(data.matrix[6], data.matrix[7], data.matrix[8]));
    }

    internal bool SamePlane(BoundarySet row)
    {
        Plane actual = row.PlaneType == BoundarySet.PlaneTypes.UserDefined ? row.Plane : null;
        return actual != null && Matches(actual.Origin, actual.Normal);
    }
}

internal sealed class PlaneOptions
{
    internal const string PlanePickPrompt = "Укажите плоскую грань или плоскость в модели.";
    internal string LastMethod;
    internal double? OffsetMm;
}

internal sealed class PlaneUI : NxPicker
{
    private object block, hint, repeat;
    private readonly Part part;
    private readonly UFSession uf;
    private readonly string title;
    private readonly PlaneOptions options;
    private Exception callbackError, repeatError;
    private bool changing;
    private readonly double mmPerUnit;
    private readonly double? previous;
    private PlanarBoundaryPlane selected;
    private string methodName;
    private double? offset;

    internal PlaneUI(Part work, UFSession api, string caption, PlaneOptions settings) : base(caption)
    {
        part = work; uf = api; title = caption; options = settings;
        mmPerUnit = part.PartUnits == BasePart.Units.Inches ? 25.4 : 1.0;
        if (options.LastMethod == "Distance" && options.OffsetMm.HasValue) previous = options.OffsetMm.Value / mmPerUnit;
    }

    internal PlanarBoundaryPlane Open()
    {
        Call(dialog,"AddItem","Specify Plane","plane");
        Call(dialog,"AddItem","Label","hint");
        Call(dialog,"AddItem","Label","methods");
        if (previous.HasValue) Call(dialog,"AddItem","Button","repeatOffset");
        On("AddInitializeHandler","Initialize");
        On("AddDialogShownHandler","Shown");
        On("AddOkHandler","Confirm");
        if (previous.HasValue) On("AddUpdateHandler","Update");
        string result = Launch();
        if (callbackError != null) throw new InvalidOperationException("Конструктор плоскости NX: " + callbackError.GetBaseException().Message, callbackError);
        if (result == "Cancel" || result == "Back") return null;
        if (result != "Ok" || selected == null) throw new InvalidOperationException("NX не подтвердил плоскость: " + result);
        options.LastMethod = methodName;
        options.OffsetMm = offset;
        return selected;
    }

    private void Initialize()
    {
        try
        {
            object top = dialog.GetType().GetProperty("TopBlock").GetValue(dialog, null);
            Set(top,"Label",title);
            block = Call(top,"FindBlock","plane");
            hint = Call(top,"FindBlock","hint");
            Set(block,"LabelString","Задайте плоскость границ");
            Set(block,"StepStatusAsString","Required");
            Set(block,"ShowShortcuts",true);
            Set(block,"BalloonTooltipText",PlaneOptions.PlanePickPrompt);
            Set(hint,"Label",PlaneOptions.PlanePickPrompt);
            Set(Call(top,"FindBlock","methods"),"Label","Для смещения откройте Plane Dialog → At Distance.");
            if (previous.HasValue)
            {
                repeat = Call(top,"FindBlock","repeatOffset");
                Set(repeat,"Label","Повторить смещение " + previous.Value.ToString("G12",CultureInfo.CurrentCulture) + (mmPerUnit==1 ? " мм" : " in"));
                Set(repeat,"Enable",false);
            }
        }
        catch (Exception e) { callbackError=e; }
    }
    private void Shown()
    {
        if (callbackError != null) try { Call(dialog,"PerformCancel"); } catch (TargetInvocationException) { }
    }
    private Plane Current()
    {
        var objects = (TaggedObject[])Call(block,"GetSelectedObjects");
        return objects != null && objects.Length == 1 ? objects[0] as Plane : null;
    }
    private int Update(object changed)
    {
        if (changing || repeat == null) return 0;
        try
        {
            changing = true;
            Plane basis = Current();
            Set(repeat,"Enable",basis != null);
            if (Object.Equals(changed,block)) repeatError=null;
            if (basis != null && Object.Equals(changed,repeat))
            {
                basis.Evaluate();
                NXObject[] refs = basis.Method == PlaneTypes.MethodType.Distance ? basis.GetGeometry() : new NXObject[] {basis};
                if (refs == null || refs.Length == 0) throw new InvalidOperationException("Укажите опорную геометрию.");
                Plane preview = part.Planes.CreatePlane(basis.Origin,basis.Normal,SmartObject.UpdateOption.AfterModeling);
                preview.SetMethod(PlaneTypes.MethodType.Distance);
                preview.SetGeometry(refs);
                preview.SetExpression(previous.Value.ToString("R", CultureInfo.InvariantCulture));
                preview.Evaluate();
                Call(block,"SetSelectedObjects",(object)new TaggedObject[] {preview});
                repeatError=null;
                Set(hint,"Label","Проверьте смещение в модели и нажмите OK.");
            }
        }
        catch (Exception e) { repeatError=e; Set(hint,"Label",e.Message); }
        finally { changing=false; }
        return 0;
    }
    private int Confirm()
    {
        try
        {
            if (callbackError != null) return 0;
            if (repeatError != null) throw repeatError;
            Plane value = Current();
            if (value == null) throw new InvalidOperationException("Выберите плоскость в модели.");
            value.Evaluate();
            selected = new PlanarBoundaryPlane(part,uf,value.Origin,value.Normal);
            methodName = value.Method.ToString();
            if (value.Method == PlaneTypes.MethodType.Distance)
            {
                try
                {
                    if (value.Expression != null)
                        offset = value.Expression.GetValueUsingUnits(Expression.UnitsOption.Base) * (value.OffsetFlip ? -1 : 1) * mmPerUnit;
                }
                catch (NXException) { offset = null; }
            }
        }
        catch (Exception e) { callbackError=e; }
        return 0;
    }
}

internal sealed class PatternPointPicker : NxPicker
{
    private readonly int axis;
    private readonly string heading, title;
    private object field;
    private Point3d? result;
    private Exception failure;

    private PatternPointPicker(int index, string instruction) : base(instruction + " — " + PATTERN_CURVE.Title)
    {
        axis = index;
        heading = instruction;
        title = heading + " — " + PATTERN_CURVE.Title;
    }

    internal static Point3d? Open(int axis)
    {
        string[] headings = { "Укажите начало массива", "Укажите следующую точку по X", "Укажите следующую точку по Y" };
        using (var picker = new PatternPointPicker(axis, headings[axis])) return picker.Choose();
    }

    private Point3d? Choose()
    {
        Call(dialog,"AddItem","Label","pointHeading");
        Call(dialog,"AddItem","Label","pointDetail");
        if (axis != 0) Call(dialog,"AddItem","Label","pointFromOrigin");
        Call(dialog,"AddItem","Specify Point","patternPoint");
        On("AddInitializeHandler","Initialize");
        On("AddDialogShownHandler","Shown");
        On("AddOkHandler","Confirm");
        string response = Launch();
        if (failure != null) throw new InvalidOperationException(heading + ". " + failure.GetBaseException().Message, failure);
        if (response == "Cancel" || response == "Back") return null;
        if (response != "Ok" || !result.HasValue) throw new InvalidOperationException(heading + ". NX не подтвердил точку.");
        return result;
    }

    private void Initialize()
    {
        try
        {
            object top = dialog.GetType().GetProperty("TopBlock").GetValue(dialog,null);
            string direction = axis == 1 ? "X" : "Y";
            string detail = axis == 0 ? "Выберите опорную точку в исходной позиции." :
                "Выберите ту же опорную точку в соседней позиции по " + direction + ".";
            Set(top,"Label",title);
            Set(Call(top,"FindBlock","pointHeading"),"Label",heading);
            Set(Call(top,"FindBlock","pointDetail"),"Label",detail);
            if (axis != 0) Set(Call(top,"FindBlock","pointFromOrigin"),"Label","Шаг отсчитывается от начала массива.");
            field = Call(top,"FindBlock","patternPoint");
            Set(field,"LabelString",axis == 0 ? "Начало массива" : "Точка по " + direction);
            Set(field,"ShowShortcuts",true);
            Set(field,"StepStatusAsString","Required");
        }
        catch (Exception error) { failure = error; }
    }

    private void Shown()
    {
        if (failure != null) try { Call(dialog,"PerformCancel"); } catch (TargetInvocationException) { }
    }

    private int Confirm()
    {
        if (failure != null) return 0;
        try
        {
            var objects = (TaggedObject[])Call(field,"GetSelectedObjects");
            var pt = objects != null && objects.Length == 1 ? objects[0] as NXOpen.Point : null;
            if (pt != null && !pt.IsOccurrence && pt.OwningPart != null && pt.OwningPart.Tag == Session.GetSession().Parts.Work.Tag)
                result = pt.Coordinates;
            else
                result = (Point3d)field.GetType().GetProperty("Point").GetValue(field,null);
        }
        catch (Exception error) { failure = error; }
        return 0;
    }
}

internal abstract class NxPicker : IDisposable
{
    protected readonly object dialog;
    private readonly List<Delegate> handlers = new List<Delegate>();
    protected NxPicker(string title)
    {
        Type uiType = Assembly.Load("NXOpenUI").GetType("NXOpen.UI", true);
        object ui = uiType.GetMethod("GetUI", Type.EmptyTypes).Invoke(null, null);
        dialog = Call(ui, "CreateSnapDialog", title);
    }

    protected static object Call(object instance, string name, params object[] args)
    {
        return instance.GetType().InvokeMember(name, BindingFlags.Public|BindingFlags.Instance|BindingFlags.InvokeMethod, null, instance, args);
    }
    protected static void Set(object instance, string name, object value)
    {
        instance.GetType().GetProperty(name).SetValue(instance, value, null);
    }
    protected void On(string method, string callback)
    {
        var registration = dialog.GetType().GetMethod(method);
        var callbackType = registration.GetParameters()[0].ParameterType;
        var function = GetType().GetMethod(callback, BindingFlags.NonPublic|BindingFlags.Instance);
        var handler = Delegate.CreateDelegate(callbackType, this, function);
        handlers.Add(handler);
        registration.Invoke(dialog, new object[] {handler});
    }

    protected string Launch()
    {
        MethodInfo launch = dialog.GetType().GetMethod("LaunchInDialogMode");
        var edit = Enum.Parse(launch.GetParameters()[0].ParameterType, "Edit");
        return launch.Invoke(dialog, new object[] {edit}).ToString();
    }
    public void Dispose() { ((IDisposable)dialog).Dispose(); GC.KeepAlive(handlers); }
}

internal sealed class CurvePicker : NxPicker
{
    private readonly Part part;
    private readonly string title;
    private object block;
    private Exception failure;
    private List<NXObject> result;

    internal CurvePicker(Part work, string caption) : base(caption) { part = work; title = caption; }

    internal List<NXObject> Open()
    {
        Call(dialog,"AddItem","Label","hint");
        Call(dialog,"AddItem","Curve Collector","curves");
        On("AddInitializeHandler","Initialize");
        On("AddOkHandler","Confirm");
        string response = Launch();
        if (failure != null) throw new InvalidOperationException("Выбор кривых и кромок в NX. " + failure.Message, failure);
        if (response == "Cancel" || response == "Back") return null;
        if (response != "Ok" || result == null) throw new InvalidOperationException("NX не подтвердил выбор кривых и кромок.");
        return result;
    }
    private void Initialize()
    {
        try
        {
            object top = dialog.GetType().GetProperty("TopBlock").GetValue(dialog,null);
            Set(top,"Label",title);
            Set(Call(top,"FindBlock","hint"),"Label","Правило выбора — на панели NX.");
            block = Call(top,"FindBlock","curves");
            Set(block,"LabelString","Кривые и кромки");
            Set(block,"Cue","Укажите кривые или кромки рабочей детали. Для отдельной кромки выберите Single Curve. Нажмите ОК.");
            Set(block,"EntityType",1|4); // AllowEdges | AllowCurves, including sketch curves.
            Set(block,"CurveRules",1|2|4|8|64); // Single, connected, tangent, face edges, feature curves.
            Set(block,"DefaultCurveRulesAsString","Single Curve");
            Set(block,"SelectModeAsString","Multiple");
            Set(block,"MaximumScopeAsString","Within Work Part Only");
            Set(block,"CreateInterpartLink",false);
            Set(block,"StepStatusAsString","Required");
        }
        catch (Exception error) { failure = error; }
    }
    private int Confirm()
    {
        if (failure != null) return 0;
        try
        {
            // In a stand-alone Curve Collector NX can return evaluated curves directly,
            // without allocating a separate ScCollector. Read them before closing the block.
            ScCollector collector = null;
            try { collector = (ScCollector)Call(block,"GetCollectorObjectOfCurveCollector"); }
            catch (TargetInvocationException error) { if (!(error.InnerException is NXException)) throw; }
            result = ReadSelection(part,collector,delegate { return (TaggedObject[])Call(block,"GetSelectedObjects"); });
        }
        catch (Exception error) { failure = error; }
        return 0;
    }
    internal static List<NXObject> ReadSelection(Part part, ScCollector collector, Func<TaggedObject[]> directSelection)
    {
        var members = new List<TaggedObject>();
        TaggedObject[] selected = collector == null ? null : collector.GetObjects();
        if (selected == null || selected.Length == 0) selected = directSelection();
        if (selected != null) members.AddRange(selected);
        var result = new List<NXObject>();
        var visited = new HashSet<Tag>();
        for (int i=0; i<members.Count; i++)
        {
            var obj = members[i];
            if (obj == null || !visited.Add(obj.Tag)) continue;
            var group = obj as ScCollector;
            if (group != null) { members.AddRange(group.GetObjects()); continue; }
            var section = obj as Section;
            if (section != null)
            {
                NXObject[] curves; section.EvaluateAndAskOutputEntities(out curves);
                if (curves != null) members.AddRange(curves);
                continue;
            }
            var curve = obj as NXObject;
            if (!(curve is Curve || curve is Edge) || curve.IsOccurrence || curve.OwningPart == null || curve.OwningPart.Tag != part.Tag)
                throw new InvalidOperationException("Выберите кривые, элементы эскиза или кромки рабочей детали.");
            result.Add(curve);
        }
        return result;
    }
}

internal static class PatternChains
{
    public struct V
    {
        public double X, Y, Z;
        public V(double x, double y, double z) { X = x; Y = y; Z = z; }
        public bool Finite { get { return !(double.IsNaN(X) || double.IsNaN(Y) || double.IsNaN(Z) || double.IsInfinity(X) || double.IsInfinity(Y) || double.IsInfinity(Z)); } }
        public double Length { get { return Math.Sqrt(Dot(this, this)); } }
        public static V operator -(V a, V b) { return new V(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static V operator *(V a, double b) { return new V(a.X * b, a.Y * b, a.Z * b); }
        public static double Dot(V a, V b) { return a.X * b.X + a.Y * b.Y + a.Z * b.Z; }
        public static V Cross(V a, V b) { return new V(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X); }
    }
    public struct Ends { public V A, B; public Ends(V a, V b) { A = a; B = b; } }
    public sealed class Chain
    {
        public readonly List<int> Items = new List<int>();
        public bool Closed;
    }
    private sealed class Node { public readonly List<V> Points = new List<V>(); public readonly List<int> Edges = new List<int>(); }
    private struct Cell : IEquatable<Cell>
    {
        public long X, Y, Z;
        public Cell(long x, long y, long z) { X = x; Y = y; Z = z; }
        public bool Equals(Cell o) { return X == o.X && Y == o.Y && Z == o.Z; }
        public override bool Equals(object o) { return o is Cell && Equals((Cell)o); }
        public override int GetHashCode() { unchecked { return X.GetHashCode() * 73856093 ^ Y.GetHashCode() * 19349663 ^ Z.GetHashCode() * 83492791; } }
    }
    public static List<Chain> Build(List<Ends> curves, double tolerance)
    {
        if (!(tolerance > 0) || double.IsInfinity(tolerance)) throw new ArgumentException("tolerance");
        List<Node> nodes = new List<Node>(); Dictionary<Cell, List<int>> grid = new Dictionary<Cell, List<int>>();
        int[] a = new int[curves.Count], b = new int[curves.Count]; bool[] used = new bool[curves.Count];
        for (int i = 0; i < curves.Count; i++)
        {
            a[i] = FindNode(nodes, grid, curves[i].A, tolerance); b[i] = FindNode(nodes, grid, curves[i].B, tolerance);
            nodes[a[i]].Edges.Add(i); nodes[b[i]].Edges.Add(i);
        }
        List<Chain> result = new List<Chain>();
        for (int i = 0; i < nodes.Count; i++) if (nodes[i].Edges.Count != 2)
            foreach (int edge in nodes[i].Edges) if (!used[edge]) result.Add(Walk(nodes, a, b, used, i, edge));
        for (int i = 0; i < curves.Count; i++) if (!used[i]) result.Add(Walk(nodes, a, b, used, a[i], i));
        return result;
    }
    private static int FindNode(List<Node> nodes, Dictionary<Cell, List<int>> grid, V point, double tolerance)
    {
        if (!point.Finite) throw new ArgumentException("Non-finite curve endpoint");
        Cell cell = new Cell(checked((long)Math.Floor(point.X / tolerance)), checked((long)Math.Floor(point.Y / tolerance)), checked((long)Math.Floor(point.Z / tolerance)));
        for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++)
        {
            List<int> bucket;
            if (!grid.TryGetValue(new Cell(cell.X + dx, cell.Y + dy, cell.Z + dz), out bucket)) continue;
            foreach (int index in bucket)
            {
                bool nearAll = true;
                foreach (V other in nodes[index].Points) if ((other - point).Length > tolerance) { nearAll = false; break; }
                if (nearAll) { nodes[index].Points.Add(point); return index; }
            }
        }
        int id = nodes.Count; Node node = new Node(); node.Points.Add(point); nodes.Add(node);
        List<int> target; if (!grid.TryGetValue(cell, out target)) { target = new List<int>(); grid.Add(cell, target); } target.Add(id);
        return id;
    }
    private static Chain Walk(List<Node> nodes, int[] a, int[] b, bool[] used, int start, int edge)
    {
        Chain chain = new Chain(); int node = start;
        while (!used[edge])
        {
            used[edge] = true; chain.Items.Add(edge);
            node = a[edge] == node ? b[edge] : a[edge];
            if (node == start) { chain.Closed = true; break; }
            if (nodes[node].Edges.Count != 2) break;
            int next = -1; foreach (int candidate in nodes[node].Edges) if (!used[candidate]) { next = candidate; break; }
            if (next < 0) break; edge = next;
        }
        return chain;
    }
}

internal static class PatternSnapshot
{
    public sealed class Entry
    {
        internal IntPtr Handle;
        internal UFCambnd.BoundaryData Definition;
        internal UFCambnd.AppData Settings;
        internal Tag[] Tags;
        internal UFCambnd.AppData[] Members;
        internal string Key, WithoutPosition;
        internal string ExpectedSettings(double? stock, CamMaterialSide? material = null)
        {
            if (!stock.HasValue && !material.HasValue && WithoutPosition != null) return WithoutPosition;
            StringBuilder key = new StringBuilder();
            key.Append(material ?? Definition.material_side)
                .Append('|').Append(Definition.plane_type);
            if (Definition.plane_type == 0)
            {
                AppendNumbers(key, Definition.origin, 3);
                AppendNumbers(key, Definition.matrix, 9);
            }
            key.Append('|').Append(Definition.ignore_holes).Append('|').Append(Definition.ignore_islands)
                .Append('|').Append(Definition.ignore_chamfers);
            AppendSettings(key, Settings);
            for (int j=0; j<Tags.Length; j++)
            {
                key.Append(';').Append(Tags[j]);
                AppendSettings(key, MemberStock.With(Members[j], stock));
            }
            return key.ToString();
        }
    }

    public sealed class Saved
    {
        internal bool Inherited;
        internal readonly List<Entry> Boundaries = new List<Entry>();
        internal readonly HashSet<Tag> Sources = new HashSet<Tag>();
        internal List<string> Keys(Dictionary<string,bool> revised = null, PlanarBoundaryPlane plane = null, double? stock = null, CamMaterialSide? material = null)
        {
            List<string> keys = new List<string>();
            foreach (Entry entry in Boundaries)
            {
                bool closed;
                bool adjust = revised != null && revised.Count > 0 && revised.TryGetValue(PatternEngine.Key(entry.Tags),out closed)
                    && (plane == null || plane.SamePlane(entry.Definition));
                keys.Add(adjust ? entry.ExpectedSettings(stock, material) : entry.Key);
            }
            keys.Sort(StringComparer.Ordinal);
            return keys;
        }
        internal bool SameAs(Saved other)
        { return Inherited == other.Inherited && SameKeys(Keys(), other.Keys()); }
    }

    internal static bool SameKeys(List<string> a, List<string> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++) if (a[i] != b[i]) return false;
        return true;
    }

    public static Saved Read(UFCambnd api, Tag operation, CamGeomType kind)
    {
        Saved result = new Saved();
        api.IsInherited(operation, kind, out result.Inherited);
        int count; IntPtr[] boundaries;
        api.AskBoundaries(operation, kind, out count, out boundaries);
        CheckHandles(count, boundaries, "границ");
        for (int i = 0; i < count; i++)
        {
            Entry entry = new Entry { Handle = boundaries[i] };
            api.AskBoundaryData(boundaries[i], out entry.Definition);
            api.AskBoundaryAppData(boundaries[i], out entry.Settings);
            int size; IntPtr[] members;
            api.AskBoundaryItems(boundaries[i], out size, out members);
            CheckHandles(size, members, "элементов границы");
            entry.Tags = new Tag[size]; entry.Members = new UFCambnd.AppData[size];
            StringBuilder positions = new StringBuilder();
            AppendPosition(positions, entry.Settings);
            for (int j = 0; j < size; j++)
            {
                api.AskItemEntity(members[j], out entry.Tags[j]);
                api.AskItemAppData(members[j], out entry.Members[j]);
                if (entry.Tags[j] != Tag.Null) result.Sources.Add(entry.Tags[j]);
                AppendPosition(positions, entry.Members[j]);
            }
            entry.WithoutPosition = entry.ExpectedSettings(null);
            // UF may encode tool position in the raw boundary type. The editor supplies Open/Closed.
            entry.Key = entry.Definition.boundary_type + "|" + entry.WithoutPosition + "#" + positions;
            result.Boundaries.Add(entry);
        }
        return result;
    }

    private static void CheckHandles(int count, IntPtr[] values, string what)
    {
        if (count == 0) return;
        if (count < 0 || values == null || values.Length != count)
            throw new InvalidOperationException("NX вернул неполный список " + what + " (заявлено " + count + ").");
        for (int i = 0; i < count; i++) if (values[i] == IntPtr.Zero)
            throw new InvalidOperationException("Пустая ссылка в списке " + what + " на позиции " + (i + 1) + ".");
    }

    private static void AppendNumbers(StringBuilder key, double[] values, int size)
    {
        if (values == null || values.Length != size) throw new InvalidOperationException("NX вернул неполные параметры границы.");
        foreach (double value in values) key.Append('|').Append(value.ToString("R", CultureInfo.InvariantCulture));
    }

    internal static string SettingsKey(UFCambnd.AppData data)
    {
        var key = new StringBuilder();
        AppendSettings(key, data);
        return key.ToString();
    }

    private static void AppendSettings(StringBuilder key, UFCambnd.AppData data)
    {
        // Inactive fields are not overrides. Their numeric defaults may be recomputed by NX.
        key.Append('|').Append(data.has_stock).Append('|').Append(data.has_tolerances)
            .Append('|').Append(data.has_feedrate).Append('|').Append(data.has_blank_distance);
        if (data.has_stock != 0) key.Append('|').Append(data.stock.ToString("R", CultureInfo.InvariantCulture));
        if (data.has_tolerances != 0) AppendNumbers(key, data.tolerances, 2);
        if (data.has_feedrate != 0) key.Append('|').Append(data.feedrate_unit).Append('|').Append(data.feedrate_value.ToString("R", CultureInfo.InvariantCulture));
        if (data.has_blank_distance != 0) key.Append('|').Append(data.blank_distance.ToString("R", CultureInfo.InvariantCulture));
    }

    private static void AppendPosition(StringBuilder key, UFCambnd.AppData data)
    {
        key.Append('|').Append(data.has_tool_position);
        if (data.has_tool_position != 0) key.Append('|').Append(data.tool_position);
    }

}

internal sealed class AssignedCatalog
{
    internal static readonly CamGeomType[] Kinds = { CamGeomType.CamPart, CamGeomType.CamBlank };
    internal static readonly string[] Names = { "Part", "Blank" };
    internal sealed class Row
    {
        internal int Id, Role, Ordinal;
        internal bool Closed, Tanto;
        internal string Label, Problem;
        internal PatternSnapshot.Entry Raw;
        internal BoundarySet.ToolSideTypes Side;
        internal int[] Positions;
        internal bool Mixed { get { return Positions != null && Array.Exists(Positions, p => p != (Tanto ? 1 : 0)); } }
        internal string Mode { get { return Mixed ? "ON / TANTO" : Tanto ? "TANTO" : "ON"; } }
    }
    internal readonly List<Row> Rows = new List<Row>();
    internal readonly PatternSnapshot.Saved[] Before = new PatternSnapshot.Saved[2], Effective = new PatternSnapshot.Saved[2];
    internal readonly Tag OperationTag;
    private AssignedCatalog(Tag operation) { OperationTag = operation; }

    internal static AssignedCatalog Read(PatternJob job)
    {
        job.CheckPart();
        var op = job.SelectedOperation;
        var result = new AssignedCatalog(op.Tag);
        var editor = job.Part.CAMSetup.CAMOperationCollection.CreateBuilder(op);
        try
        {
            for (int role = 0; role < 2; ++role)
            {
                var boundary = PatternEngine.BoundaryFor(editor, role == 0);
                if (boundary == null) continue;
                var before = PatternSnapshot.Read(job.Uf.Cambnd, op.Tag, Kinds[role]);
                result.Before[role] = before;
                var effective = PatternEngine.EffectiveRows(job.Uf, op, Kinds[role], before);
                result.Effective[role] = effective;
                var byGeometry = new Dictionary<string,List<BoundarySet>>();
                foreach (var nxRow in boundary.BoundaryList.GetContents())
                {
                    var key = PatternEngine.Members(nxRow);
                    if (key == null) continue;
                    List<BoundarySet> group;
                    if (!byGeometry.TryGetValue(key, out group)) byGeometry.Add(key, group = new List<BoundarySet>());
                    group.Add(nxRow);
                }
                int ordinal = 0;
                foreach (var raw in effective.Boundaries)
                {
                    var row = new Row { Id = result.Rows.Count, Role = role, Raw = raw, Ordinal = ++ordinal, Label = "Контур" };
                    result.Rows.Add(row);
                    List<BoundarySet> matches;
                    if (raw.Tags.Length == 0 || !byGeometry.TryGetValue(PatternEngine.Key(raw.Tags), out matches) || matches.Count == 0)
                    { row.Problem = "NX не предоставляет контур как список кривых или кромок."; continue; }
                    int ix = matches.FindIndex(candidate => PlaneMatches(raw.Definition, candidate));
                    if (ix < 0) { row.Problem = "Не удалось сопоставить плоскость с редактором операции."; continue; }
                    var source = matches[ix]; matches.RemoveAt(ix);
                    row.Closed = source.BoundaryType == BoundarySet.BoundaryTypes.Closed;
                    row.Tanto = source.ToolPosition == BoundarySet.ToolPositionTypes.Contact;
                    row.Side = source.ToolSide;
                    var positions = new Dictionary<Tag,Queue<int>>();
                    var members = source.BoundaryMemberList.GetContents();
                    foreach (var member in members)
                    {
                        var obj = member.Geometry as NXObject;
                        if (!(obj is ICurve) || obj.IsOccurrence || obj.OwningPart == null || obj.OwningPart.Tag != job.Part.Tag)
                        { row.Problem = "В составе есть объект, отличный от кривой или кромки рабочей детали."; break; }
                        var planar = member as BoundaryMemberSetPlanarMill;
                        Queue<int> queue;
                        if (!positions.TryGetValue(obj.Tag, out queue)) positions.Add(obj.Tag, queue = new Queue<int>());
                        int position = planar == null ? (row.Tanto ? 1 : 0) : planar.ToolPosition;
                        if (position != 0 && position != 1) { row.Problem = "Особое положение инструмента у элемента контура."; break; }
                        queue.Enqueue(position);
                    }
                    if (row.Problem != null) continue;
                    row.Positions = Array.ConvertAll(raw.Tags, tag => positions[tag].Dequeue());
                    string name = members.Length == 0 ? null : ((NXObject)members[0].Geometry).Name;
                    if (!String.IsNullOrWhiteSpace(name)) row.Label = name;
                }
            }
        }
        finally { editor.Destroy(); }
        return result;
    }
    internal static bool SamePlane(UFCambnd.BoundaryData a, UFCambnd.BoundaryData b)
    {
        if (a.plane_type != b.plane_type) return false;
        if (a.plane_type != 0) return true;
        double offset = 0;
        for (int k=0; k<3; ++k) {
            if (Math.Abs(a.matrix[6+k]-b.matrix[6+k]) > 1e-6) return false;
            offset += (a.origin[k]-b.origin[k])*a.matrix[6+k];
        }
        return Math.Abs(offset) <= 1e-6;
    }
    internal static bool PlaneMatches(UFCambnd.BoundaryData def, BoundarySet row)
    {
        if (def.plane_type != 0) return row.PlaneType != BoundarySet.PlaneTypes.UserDefined;
        if (row.PlaneType != BoundarySet.PlaneTypes.UserDefined || row.Plane == null) return false;
        var p = row.Plane.Origin; var n = row.Plane.Normal;
        return SamePlane(def, new UFCambnd.BoundaryData {plane_type=0, origin=new[]{p.X,p.Y,p.Z}, matrix=new[]{0.0,0,0,0,0,0,n.X,n.Y,n.Z}});
    }
    internal void CheckCurrent(PatternJob job)
    {
        job.CheckPart();
        if (OperationTag != job.SelectedOperation.Tag) throw new InvalidOperationException("Выберите границы текущей операции.");
        for (int r=0; r<2; ++r)
        {
            if (Before[r]==null) continue;
            var saved=PatternSnapshot.Read(job.Uf.Cambnd, OperationTag, Kinds[r]);
            if (!Before[r].SameAs(saved) || !Effective[r].SameAs(PatternEngine.EffectiveRows(job.Uf,job.SelectedOperation,Kinds[r],saved)))
                throw new InvalidOperationException(Names[r]+" Boundaries изменились после выбора. Откройте раздел заново.");
        }
    }
}

internal static class AssignedPattern
{
    private sealed class Route
    {
        internal AssignedCatalog.Row Source, Existing;
        internal double? Stock;
        internal ToolSide? Side;
        internal ToolSide CopySide { get { return Side ?? Source.Side; } }
        internal CamMaterialSide? RequestedMaterial
        {
            get { return Side.HasValue ? (CamMaterialSide?)BoundarySides.Material(Role == 0, Side.Value) : null; }
        }
        internal int Role, Mode; // -1 = source, 0 = ON, 1 = TANTO
        internal bool Tanto { get { return Mode < 0 ? Source.Tanto : Mode == 1; } }
        internal int Member(int index) { return Mode < 0 ? Source.Positions[index] : Mode; }
    }
    private sealed class Wanted
    {
        internal Route Route;
        internal Tag[] Tags;
        internal UFCambnd.BoundaryData Plane;
        internal bool Added;
    }
    private static bool SameContour(AssignedCatalog.Row a, AssignedCatalog.Row b)
    {
        return a.Closed==b.Closed && PatternEngine.Key(a.Raw.Tags)==PatternEngine.Key(b.Raw.Tags) &&
            AssignedCatalog.SamePlane(a.Raw.Definition,b.Raw.Definition);
    }
    private static bool HasPositions(AssignedCatalog.Row row, Route route, Tag[] expectedTags)
    {
        if (row.Tanto!=route.Tanto || (route.Side.HasValue && row.Side!=route.Side.Value) || row.Positions.Length!=expectedTags.Length) return false;
        var desired = MemberOrder(expectedTags, route);
        for(int i=0;i<row.Raw.Tags.Length;++i) if (row.Positions[i]!=desired[row.Raw.Tags[i]].Dequeue()) return false;
        return true;
    }
    private static Dictionary<Tag,Queue<int>> MemberOrder(Tag[] tags,Route route)
    {
        var map=new Dictionary<Tag,Queue<int>>();
        for(int i=0;i<tags.Length;i++) {
            Queue<int> values;
            if(!map.TryGetValue(tags[i],out values))map.Add(tags[i],values=new Queue<int>());
            values.Enqueue(route.Member(i));
        }
        return map;
    }
    private static List<Route> Routes(AssignedCatalog catalog, int[] selected, bool automatic, bool[] dest, int[] modes)
    {
        if (selected.Length==0) throw new ArgumentException("Отметьте хотя бы один исходный контур.");
        var routes=new List<Route>();
        foreach(int id in new HashSet<int>(selected))
        {
            if (id<0 || id>=catalog.Rows.Count) throw new ArgumentException("Неизвестный исходный контур.");
            var source=catalog.Rows[id];
            if (source.Problem!=null) throw new InvalidOperationException(source.Label+" — "+source.Problem);
            for (int r=0;r<2;r++)
            {
                if (automatic ? r!=source.Role : !dest[r]) continue;
                if (catalog.Before[r]==null) throw new InvalidOperationException(AssignedCatalog.Names[r]+" Boundaries недоступны.");
                if (modes[r]<-1 || modes[r]>1) throw new ArgumentException("Неизвестное положение контура.");
                var route=new Route{Source=source,Role=r,Mode=modes[r]};
                if (source.Role==r) route.Existing=source;
                else {
                    var matches=catalog.Rows.FindAll(row=>row.Role==r&&row.Problem==null&&SameContour(row,source));
                    if(matches.Count>1)throw new InvalidOperationException("Несколько исходных назначений для "+source.Label+" в "+AssignedCatalog.Names[r]+". Уточните набор.");
                    if(matches.Count==1)route.Existing=matches[0];
                }
                var other=routes.Find(item=>item.Role==r&&SameContour(item.Source,source));
                if (other!=null) {
                    if (other.Tanto!=route.Tanto || !SameMemberModes(other,route))
                        throw new InvalidOperationException("Для "+AssignedCatalog.Names[r]+" выберите ON или TANTO: положения исходных контуров различаются.");
                    if (other.Source.Side!=source.Side || other.Source.Raw.WithoutPosition!=source.Raw.WithoutPosition || other.Existing!=route.Existing)
                        throw new InvalidOperationException("Для одного назначения выбраны два контура с разными параметрами. Выберите нужный источник.");
                } else routes.Add(route);
            }
        }
        if (routes.Count==0) throw new ArgumentException("Отметьте Part Boundaries или Blank Boundaries.");
        return routes;
    }
    private static bool SameMemberModes(Route a,Route b)
    {
        var desired=MemberOrder(a.Source.Raw.Tags,a);
        for(int i=0;i<b.Source.Raw.Tags.Length;i++)if(desired[b.Source.Raw.Tags[i]].Dequeue()!=b.Member(i))return false;
        return true;
    }
    private static UFCambnd.BoundaryData Definition(Route route,V shift)
    {
        var seed=route.Source.Raw.Definition;
        var origin=seed.plane_type==0?(double[])seed.origin.Clone():new double[3];
        if(seed.plane_type==0){origin[0]+=shift.X;origin[1]+=shift.Y;origin[2]+=shift.Z;}
        return new UFCambnd.BoundaryData {
            boundary_type=route.Source.Closed?CamBoundaryType.CamBoundaryTypeClosed:CamBoundaryType.CamBoundaryTypeOpen,
            material_side=BoundarySides.Material(route.Role==0,route.CopySide),
            plane_type=seed.plane_type, origin=origin,
            matrix=seed.plane_type==0?(double[])seed.matrix.Clone():new double[]{1,0,0,0,1,0,0,0,1},
            ignore_holes=seed.ignore_holes, ignore_islands=seed.ignore_islands, ignore_chamfers=seed.ignore_chamfers
        };
    }
    private static bool HasOverrides(UFCambnd.AppData data)
    { return data.has_stock!=0 || data.has_tolerances!=0 || data.has_feedrate!=0 || data.has_blank_distance!=0 || data.has_tool_position!=0; }

    private static string IndexKey(int role, Tag[] tags) { return role+"|"+PatternEngine.Key(tags); }
    private static Dictionary<string,List<Wanted>> Index(List<Wanted> changes)
    {
        var index=new Dictionary<string,List<Wanted>>();
        foreach(var w in changes){
            string key=IndexKey(w.Route.Role,w.Tags);List<Wanted> list;
            if(!index.TryGetValue(key,out list)) index.Add(key,list=new List<Wanted>());
            list.Add(w);
        }
        return index;
    }
    private static void SetProperties(PatternJob job, Dictionary<string,List<Wanted>> index, AssignedCatalog catalog, HashSet<AssignedCatalog.Row> revised)
    {
        var api=job.Uf.Cambnd;var op=job.SelectedOperation;
        for(int r=0;r<2;r++){
            if(catalog.Before[r]==null)continue;
            foreach(var row in PatternSnapshot.Read(api,op.Tag,AssignedCatalog.Kinds[r]).Boundaries){
                List<Wanted> matches;if(!index.TryGetValue(IndexKey(r,row.Tags),out matches))continue;
                foreach(var w in matches){
                    var settings=w.Route.Source.Raw.Settings;
                    if(w.Added && AssignedCatalog.SamePlane(w.Plane,row.Definition) && HasOverrides(settings))
                        api.SetBoundaryAppData(op.Tag,AssignedCatalog.Kinds[r],row.Handle,ref settings);
                }
            }
        }
        var editor=job.Part.CAMSetup.CAMOperationCollection.CreateBuilder(op);
        bool changed=false;
        try{
            for(int r=0;r<2;r++){
                if(catalog.Before[r]==null)continue;
                foreach(var row in PatternEngine.BoundaryFor(editor,r==0).BoundaryList.GetContents()){
                    string key=PatternEngine.Members(row);List<Wanted> list;
                    if(key==null||!index.TryGetValue(r+"|"+key,out list))continue;
                    foreach(var w in list){
                        var route=w.Route;
                        if((row.BoundaryType==BoundarySet.BoundaryTypes.Closed)!=route.Source.Closed||!AssignedCatalog.PlaneMatches(w.Plane,row))continue;
                        var mode=route.Tanto?BoundarySet.ToolPositionTypes.Contact:BoundarySet.ToolPositionTypes.On;
                        if(row.ToolPosition!=mode){row.ToolPosition=mode;changed=true;}
                        if((w.Added || route.Side.HasValue) && row.ToolSide!=route.CopySide){row.ToolSide=route.CopySide;changed=true;}
                        var positions=MemberOrder(w.Tags,route);
                        foreach(var member in row.BoundaryMemberList.GetContents()){
                            int target=positions[member.Geometry.Tag].Dequeue();
                            var planar=member as BoundaryMemberSetPlanarMill;
                            if(planar!=null && planar.ToolPosition!=target){planar.ToolPosition=target;changed=true;}
                        if(MemberStock.Set(planar,route.Stock))changed=true;
                        }
                    }
                }
            }
            if(changed)editor.Commit();
        }finally{editor.Destroy();}
        if(changed)for(int r=0;r<2;r++){
            if(catalog.Before[r]==null)continue;
            var untouched=new PatternSnapshot.Saved();
            foreach(var row in catalog.Rows)if(row.Role==r && !revised.Contains(row))untouched.Boundaries.Add(row.Raw);
            PatternEngine.RestoreDefaults(api,op.Tag,AssignedCatalog.Kinds[r],untouched);
        }
    }
    private static void Verify(AssignedCatalog before, AssignedCatalog after, List<Wanted> changes, HashSet<AssignedCatalog.Row> revised, int[] added)
    {
        var checkedRows=new HashSet<AssignedCatalog.Row>();
        var lookup=new Dictionary<string,List<AssignedCatalog.Row>>();
        foreach(var row in after.Rows){
            string k=IndexKey(row.Role,row.Raw.Tags);List<AssignedCatalog.Row> group;
            if(!lookup.TryGetValue(k,out group))lookup.Add(k,group=new List<AssignedCatalog.Row>());group.Add(row);
        }
        foreach(var w in changes){
            var route=w.Route;List<AssignedCatalog.Row> group;
            var found=lookup.TryGetValue(IndexKey(route.Role,w.Tags),out group)?group.Find(row=>
                !checkedRows.Contains(row)&&row.Problem==null&&row.Closed==route.Source.Closed&&
                AssignedCatalog.SamePlane(row.Raw.Definition,w.Plane)&&HasPositions(row,route,w.Tags)&&
                (!w.Added||row.Side==route.CopySide)):null;
            if(found==null)throw new InvalidOperationException(AssignedCatalog.Names[route.Role]+": NX не подтвердил состав, плоскость или положение "+route.Source.Label+".");
            if(w.Added){
                if(PatternSnapshot.SettingsKey(found.Raw.Settings)!=PatternSnapshot.SettingsKey(route.Source.Raw.Settings))
                    throw new InvalidOperationException("Изменились параметры скопированной границы "+route.Source.Label+".");
                var byTag=new Dictionary<Tag,Queue<string>>();
                for(int i=0;i<w.Tags.Length;i++){
                    Queue<string> q;if(!byTag.TryGetValue(w.Tags[i],out q))byTag.Add(w.Tags[i],q=new Queue<string>());
                    q.Enqueue(PatternSnapshot.SettingsKey(MemberStock.With(route.Source.Raw.Members[i],route.Stock)));
                }
                for(int i=0;i<found.Raw.Tags.Length;i++)
                    if(byTag[found.Raw.Tags[i]].Dequeue()!=PatternSnapshot.SettingsKey(found.Raw.Members[i]))
                        throw new InvalidOperationException("Изменились параметры элемента "+route.Source.Label+".");
            }else if(found.Raw.WithoutPosition!=route.Existing.Raw.ExpectedSettings(route.Stock,route.RequestedMaterial))
                throw new InvalidOperationException("NX изменил дополнительные параметры исходного контура.");
            checkedRows.Add(found);
        }
        for(int r=0;r<2;r++){
            if(before.Before[r]==null)continue;
            bool written=added[r]>0||changes.Exists(w=>w.Route.Role==r);
            if(!written&&!before.Before[r].SameAs(after.Before[r]))throw new InvalidOperationException("Изменился исходный набор "+AssignedCatalog.Names[r]+".");
            if(before.Effective[r].Boundaries.Count+added[r]!=after.Effective[r].Boundaries.Count)
                throw new InvalidOperationException("Число границ после записи отличается от ожидаемого в "+AssignedCatalog.Names[r]+".");
            var oldKeys=new List<string>();var newKeys=new List<string>();
            foreach(var row in before.Rows)if(row.Role==r&&!revised.Contains(row))oldKeys.Add(row.Raw.Key);
            foreach(var row in after.Rows)if(row.Role==r&&!checkedRows.Contains(row))newKeys.Add(row.Raw.Key);
            oldKeys.Sort(StringComparer.Ordinal);newKeys.Sort(StringComparer.Ordinal);
            if(!PatternSnapshot.SameKeys(oldKeys,newKeys))throw new InvalidOperationException("NX изменил прежние границы "+AssignedCatalog.Names[r]+".");
        }
    }

    internal static void Apply(PatternJob job, AssignedCatalog catalog, int[] selected, int nx, int ny, bool automatic, bool[] dest, int[] modes, double? stock = null,
                               ToolSide? partSide = null, ToolSide? blankSide = null)
    {
        if(job.Finished||job.UndoUncertain)throw new InvalidOperationException("Этот запуск завершён.");
        var op=job.SelectedOperation;var uf=job.Uf;var part=job.Part;
        var log=new StringBuilder(PATTERN_CURVE.Title).AppendLine().AppendLine("Раздел: Границы из операции")
            .AppendLine("Операция: "+op.Name+" ["+op.Tag+"] "+op.GetType().Name);
        var copies=new List<Tag>();bool marked=false;
        Session.UndoMarkId mark=default(Session.UndoMarkId);
        try{
            job.Stage="Проверка исходных границ";
            catalog.CheckCurrent(job);
            var routes=Routes(catalog,selected,automatic,dest,modes);
            MemberStock.Validate(job,routes.Exists(x=>x.Role==0),stock,log);
            foreach(var route in routes){
                if(route.Role==0)route.Stock=stock;
                if(route.Mode==1)route.Side=route.Role==0?partSide:blankSide;
            }
            var prepared=new List<PatternEngine.Source>();var indices=new Dictionary<Tag,int>();
            foreach(var route in routes)foreach(var tag in route.Source.Raw.Tags)if(!indices.ContainsKey(tag)){
                indices.Add(tag,prepared.Count);prepared.Add(PatternEngine.ReadSource(part,uf,tag));
            }
            double tol;uf.Modl.AskDistanceToleranceOfPart(part.Tag,out tol);
            if(!(tol>0)||Double.IsInfinity(tol))throw new InvalidOperationException("Не удалось прочитать допуск рабочей детали.");
            V dx,dy;PatternEngine.Steps(job.Points,nx,ny,tol,out dx,out dy);
            long n=(long)nx*ny;
            if(n*Math.Max(routes.Count,prepared.Count)>Int32.MaxValue)throw new ArgumentException("Размер массива превышает диапазон NX.");
            log.AppendLine("Массив: "+nx+" × "+ny+" = "+n+" позиций, включая исходную.");
            for(int k=0;k<3;k++)if(job.Points[k].HasValue)log.AppendLine(new[]{"Начало","Точка X","Точка Y"}[k]+": "+PatternEngine.P(job.Points[k].Value));
            foreach(int id in selected){var row=catalog.Rows[id];log.AppendLine("Источник "+AssignedCatalog.Names[row.Role]+" №"+row.Ordinal+": "+row.Label+" · "+(row.Closed?"Closed":"Open")+" · "+row.Mode);}
            foreach(var route in routes)if(route.Side.HasValue)
                log.AppendLine(AssignedCatalog.Names[route.Role]+" — "+route.Source.Label+" · TANTO · "+BoundarySides.Name(route.Side.Value,route.Source.Closed));
            log.AppendLine("Плоскости: из исходных контуров, со смещением каждой позиции.");
            var changes=new List<Wanted>();var revised=new HashSet<AssignedCatalog.Row>();
            int[] added=new int[2],kept=new int[2],updates=new int[2];
            mark=job.Session.SetUndoMark(Session.MarkVisibility.Visible,"PATTERN_CURVE — границы операции");marked=true;
            for(int j=0;j<ny;j++)for(int i=0;i<nx;i++){
                job.Stage="Позиция X "+(i+1)+", Y "+(j+1);
                bool original=i==0&&j==0;
                V delta=PatternEngine.Offset(dx,dy,i,j);
                Tag[] at=PatternEngine.TagsAt(part,uf,prepared,original,delta,tol,copies);
                foreach(var route in routes){
                    int r=route.Role;var seed=route.Source.Raw;
                    Tag[] tags=Array.ConvertAll(seed.Tags,t=>at[indices[t]]);
                    var w=new Wanted{Route=route,Tags=tags,Plane=Definition(route,delta),Added=!original||route.Existing==null};
                    if(!w.Added){
                        if(HasPositions(route.Existing,route,tags) && (!route.Stock.HasValue ||
                           Array.TrueForAll(route.Existing.Raw.Members,m=>m.has_stock!=0&&m.stock==route.Stock.Value))){++kept[r];continue;}
                        revised.Add(route.Existing);++updates[r];
                    }else{
                        var app=(UFCambnd.AppData[])seed.Members.Clone();
                        for(int k=0;k<app.Length;k++) {
                            app[k]=MemberStock.With(app[k],route.Stock);
                        if(app[k].tolerances==null)app[k].tolerances=new double[2];
                            if(op is PlanarMilling || app[k].has_tool_position!=0){
                                app[k].has_tool_position=1;app[k].tool_position=route.Member(k)==1?CamToolPosition.CamToolPositionTanto:CamToolPosition.CamToolPositionOn;
                            }
                        }
                        uf.Cambnd.AppendBndFromCurve(op.Tag,AssignedCatalog.Kinds[r],tags.Length,tags,ref w.Plane,app);
                        ++added[r];
                    }
                    changes.Add(w);
                }
            }
            job.Stage="Параметры и повторное чтение операции";
            if(changes.Count>0)SetProperties(job,Index(changes),catalog,revised);
            Verify(catalog,AssignedCatalog.Read(job),changes,revised,added);
            for(int r=0;r<2;r++)if(routes.Exists(item=>item.Role==r))
                log.AppendLine(AssignedCatalog.Names[r]+" Boundaries: добавлено "+added[r]+", уже назначено "+kept[r]+", обновлено контуров "+updates[r]+". Всего "+(catalog.Effective[r].Boundaries.Count+added[r])+".");
            log.AppendLine("Создано копий кривых: "+copies.Count+".").AppendLine("Новых операций: 0.");
            if(changes.Count==0)job.Session.DeleteUndoMark(mark,null);
            marked=false;job.Finished=true;job.Note="Позиций: "+n+". Добавлено границ: "+(added[0]+added[1])+".";
            try{uf.UiOnt.Refresh();}catch(Exception refresh){log.AppendLine(refresh.Message);}
        }catch(Exception ex){
            log.AppendLine("Этап: "+job.Stage).AppendLine(PATTERN_CURVE.ErrorDetails(ex));
            if(marked)try{
                job.Session.UndoToMark(mark,null);catalog.CheckCurrent(job);
                foreach(var tag in copies)if(uf.Obj.AskStatus(tag)==UFConstants.UF_OBJ_ALIVE)throw new InvalidOperationException("После отмены осталась копия "+tag+".");
                job.Session.DeleteUndoMark(mark,null);log.AppendLine("Откат проверен. Исходные границы восстановлены, копии удалены.");
            }catch(Exception undo){job.UndoUncertain=true;log.AppendLine("Полный откат не подтверждён.").AppendLine(PATTERN_CURVE.ErrorDetails(undo));}
            throw;
        }finally{job.Report=log.ToString();}
    }
}
