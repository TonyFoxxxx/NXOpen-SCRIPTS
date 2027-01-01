using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public partial class Journal
{
    static void Need(bool ok,string message){if(!ok)throw new Exception(message);}
    [DllImport("user32.dll",EntryPoint="GetUserObjectInformationW",CharSet=CharSet.Unicode)]static extern bool ObjectName(IntPtr h,int index,StringBuilder b,int size,out int needed);
    [DllImport("user32.dll")]static extern IntPtr GetThreadDesktop(uint tid);
    [DllImport("kernel32.dll")]static extern uint GetCurrentThreadId();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern IntPtr FindWindowW(string cls,string title);
    [StructLayout(LayoutKind.Sequential)]struct Bounds{public int left,top,right,bottom;public int W{get{return right-left;}}public int H{get{return bottom-top;}}}
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern IntPtr FindWindowExW(IntPtr parent,IntPtr after,string cls,string title);
    [DllImport("user32.dll")]static extern bool GetClientRect(IntPtr h,out Bounds b);
    [DllImport("user32.dll")]static extern int MapWindowPoints(IntPtr from,IntPtr to,ref Bounds b,uint count);
    static void FlushWebView(IntPtr h){
        Bounds wanted,got;
        IntPtr child=FindWindowExW(h,IntPtr.Zero,"STATIC",null);
        Need(child!=IntPtr.Zero,"WebView2 container");Need(GetClientRect(h,out wanted),"client bounds");
        Need(GetWindowRect(child,out got),"WebView2 container bounds");
        MapWindowPoints(IntPtr.Zero,h,ref got,2);
        Need(got.left==0&&got.top==0&&got.right==wanted.right&&got.bottom==wanted.bottom,"zero inset on all four sides");
    }
    [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr h,out Bounds b);
    [DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr h,IntPtr z,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll")]static extern IntPtr SendMessageW(IntPtr h,uint msg,IntPtr w,IntPtr l);
    [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")]static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern IntPtr CreateWindowExW(uint ex,string cls,string title,uint style,int x,int y,int w,int h,IntPtr parent,IntPtr menu,IntPtr module,IntPtr param);
    [DllImport("user32.dll")]static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")]static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
    static void CheckScreens(){
        var left=new Neo.Rect{left=-1920,top=-180,right=0,bottom=860};
        var first=new Neo.Rect{left=0,top=0,right=1366,bottom=728};
        var old=new Neo.Rect{left=-1700,top=-80,right=-636,bottom=644};
        var scaled=Neo.FitToWorkArea(left,old,true,1064,600,144);
        Need(scaled.left==-1700&&scaled.top==-80&&scaled.W==1596&&scaled.H==900,"left display at 150%");
        var moved=Neo.FitToWorkArea(first,scaled,true,1064,600,96);
        Need(moved.left==0&&moved.top==0&&moved.W==1064&&moved.H==600,"removed display back to primary");
        var small=Neo.FitToWorkArea(first,old,true,1064,724,192);
        Need(small.W==1358&&small.H==720&&small.left==0&&small.top==0,"oversize at 200%");
    }
    static bool PrivateFixtureDesktop(){var b=new StringBuilder(256);int n;return ObjectName(GetThreadDesktop(GetCurrentThreadId()),2,b,512,out n)&&b.ToString().StartsWith("NXOpenTests_",StringComparison.Ordinal);}
    static IntPtr Window(string suffix){IntPtr h=FindWindowW("#32770",Title+" — "+suffix);Need(h!=IntPtr.Zero,"missing host "+suffix);return h;}
    [DllImport("user32.dll")]static extern IntPtr GetDlgItem(IntPtr window,int id);
    [DllImport("user32.dll")]static extern bool PostMessageW(IntPtr window,uint msg,IntPtr w,IntPtr l);
    static void ColdButton(){
        Exception failed=null;bool usable=false;
        var observer=new System.Threading.Thread(delegate(){
            try{
                var clock=System.Diagnostics.Stopwatch.StartNew();
                while(clock.ElapsedMilliseconds<10000){
                    IntPtr h=FindWindowW("#32770",Title+" — Поверхность"),c=h==IntPtr.Zero?IntPtr.Zero:GetDlgItem(h,6103);
                    if(c!=IntPtr.Zero&&IsWindowVisible(c)){
                        usable=PostMessageW(c,0x00f5,IntPtr.Zero,IntPtr.Zero);return; // BM_CLICK: real early Curves button
                    }
                    System.Threading.Thread.Sleep(10);
                }
            }catch(Exception e){failed=e;}
        });observer.IsBackground=true;observer.Start();
        using(Neo.BeginRun())Need(Neo.Surface(IntPtr.Zero,"cold-probe")==4,"curves usable before Edge starts");
        Need(observer.Join(1200)&&failed==null&&usable,"early button completion");
    }
    static int Run()
    {
        CheckScreens();
        var formats=DxfFormat.Available();int index=0;var mode=ExportMode.VisibleEdges;
        string name="Деталь & №5";string surface=Neo.SurfacePage("").Render();
        string settings=Neo.SettingsPage("Текущий вид",0,formats,index,mode,"<img src=x onerror=alert(1)>","@TITLE@").Render();
        Need(surface.Contains("щёлкните плоскую поверхность")&&surface.Contains("По кривым…"),"directions and curve shortcut");
        Need(settings.Contains("&lt;img src=x onerror=alert(1)&gt;")&&!settings.Contains("<img src=x")&&settings.Contains(">@TITLE@</p>"),"literal user/model data");
        Need(settings.Contains("AC1009")&&settings.Contains("AC1032")&&settings.Contains("data-mode-id='selection'"),"all formats and selection without preselection");
        if(Environment.OSVersion.Platform==PlatformID.Win32NT){
            ColdButton();Bounds changed;IntPtr host;
            using(Neo.BeginRun()){
                try{Need(Neo.Surface(IntPtr.Zero,"")==1,"HTML face action");}
                catch(InvalidOperationException e){
                    if(e.ToString().Contains("Контроллер WebView2")&&e.GetBaseException().HResult==unchecked((int)0x80070578)&&PrivateFixtureDesktop())
                    {Console.WriteLine("WebView2 controller cannot attach to an alternate Win32 desktop; the hosted WebView2 fixture runs separately.");return 77;}
                    throw;}
                host=Window("Поверхность");Bounds b;Need(GetWindowRect(host,out b)&&b.W>450&&b.H>320,"read enlarged bounds");
                FlushWebView(host);
                // The native hit-test areas overlap the page; neither reserves visible space.
                int y=b.bottom-2;
                foreach(int[] hit in new int[][]{new int[]{b.left+13,16},new int[]{b.left+b.W/2,15},new int[]{b.right-14,17}}){
                    IntPtr at=(IntPtr)((hit[0]&65535)|((y&65535)<<16));
                    Need(SendMessageW(host,0x84,IntPtr.Zero,at).ToInt32()==hit[1],"native lower resize direction "+hit[1]);
                }
                int w=b.W-37,h=b.H-31;
                SendMessageW(host,0x231,IntPtr.Zero,IntPtr.Zero);
                Need(SetWindowPos(host,IntPtr.Zero,0,0,w,h,0x16),"manual resize");
                SendMessageW(host,0x232,IntPtr.Zero,IntPtr.Zero);Need(GetWindowRect(host,out changed)&&changed.W==w&&changed.H==h,"user size");
                FlushWebView(host);Neo.Suspend();Need(!IsWindowVisible(host),"hide for native selection");
                Need(Neo.Surface(IntPtr.Zero,"Повторный выбор")==4,"curve shortcut");
                Need(Neo.Settings(IntPtr.Zero,"Текущий вид",0,formats,ref index,ref mode,ref name,"")==4,"open NX curve picker without preselection");
                Need(name=="Набор 1"&&mode==ExportMode.SelectedCurves,"settings kept across pick");
                Neo.Suspend();
                Need(Neo.Settings(IntPtr.Zero,"Текущий вид",2,formats,ref index,ref mode,ref name,"")==1,"HTML settings and popup");
                Need(host==Window("Параметры"),"same native host across all actions");
                Need(index==formats.Count-1&&name=="Фреза %2F + Б | A || 🔩"&&mode==ExportMode.SelectedCurves,"committed browser message");
                Need(!Neo.Confirm(IntPtr.Zero,"C:\\Контроль.dxf"),"cancel never overwrites");
                Neo.Suspend();Neo.Report(IntPtr.Zero,"Диагностика","Проверка HTML",true);
            }
            Need(!IsWindowVisible(host),"run disposes host");
            using(Neo.BeginRun()){
                Need(Neo.Surface(IntPtr.Zero,"Проверка размера")==3,"fresh run");
                Bounds again;Need(GetWindowRect(Window("Поверхность"),out again)&&Math.Abs(again.W-changed.W)<=1&&Math.Abs(again.H-changed.H)<=1,"saved size restored on a fresh controller");
            }
            int submitCount=0,picks=0;int thread=System.Threading.Thread.CurrentThread.ManagedThreadId;
            IntPtr liveHost=IntPtr.Zero,owner=CreateWindowExW(0,"STATIC","DXF fixture owner",0x10000000u,10,10,120,50,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
            Need(owner!=IntPtr.Zero,"create test-only owner");
            try{
              foreach(string scenario in new[]{"normal","stop","closed","noReply"}){
                picks=0;int result=-1;bool timedOut=false;
                try{using(Neo.BeginRun()){
                result=Neo.Live(owner,delegate(string op,string data){
                    Need(System.Threading.Thread.CurrentThread.ManagedThreadId==thread,"live bridge runs on the owner STA");
                    if(op=="init"){liveHost=Window("Экспорт");return "{\"name\":\"Test PRT\",\"file\":\"Test PRT.prt\",\"years\":[[\"2007\",\"AC1021\"]],\"matrix\":[1,0,0,0,1,0,0,0,1]}";}
                    if(op=="begin")return "1";
                    if(op=="chunk")return "{\"faces\":[],\"edges\":[[1,[0,0,0,1,2,3]]]}";
                    if(op=="end"){
                        if(scenario=="normal")Need(SetWindowPos(liveHost,IntPtr.Zero,-29000,-28000,0,0,0x15),"simulate detached screen");
                        return "[]";
                    }
                    if(op=="pickFace"&&data=="projection"){
                        Need(!IsWindowVisible(liveHost)&&IsWindowEnabled(owner),"host hidden and NX owner enabled throughout native selection");
                        picks++;
                        if(scenario=="stop")throw new OperationCanceledException();
                        if(scenario=="closed"){SendMessageW(liveHost,0x10,IntPtr.Zero,IntPtr.Zero);return "null";}
                        if(scenario=="noReply")throw new InvalidOperationException("drop receipt");
                        if(picks==1)return "null";if(picks==2)throw new InvalidOperationException("fixture pick failure");
                        return "{\"id\":3,\"perimeter\":[1],\"allEdges\":[1],\"matrix\":[1,0,0,0,1,0,0,0,1]}";
                    }
                    if(op=="export"&&data.StartsWith("face;faceAll;3;;1,0,0,0,1,0,0,0,1;0;")){
                        Need(liveHost==Window("Экспорт")&&IsWindowVisible(liveHost)&&!IsWindowEnabled(owner),"same host restored after modal selection");
                        Need(MonitorFromWindow(liveHost,0)!=IntPtr.Zero,"returned to a live monitor");
                        FlushWebView(liveHost);submitCount++;return "{\"accepted\":true}";}
                    throw new Exception("Unexpected live message: "+op);
                });
                }}catch(InvalidOperationException e){
                    if(scenario!="noReply"||!(e.GetBaseException() is TimeoutException)||!e.Message.Contains("после выбора грани"))throw;
                    timedOut=true;
                }
                if(scenario=="normal")Need(result==1&&picks==3,"cancel, exception, confirmed native face");
                else if(scenario=="noReply")Need(timedOut&&picks==1,"lost receipt must exit instead of blocking");
                else Need(result==2&&picks==1,"exit on "+scenario);
                Need(submitCount==1&&IsWindowEnabled(owner),"one export and owner restored: "+scenario);
              }
            }finally{DestroyWindow(owner);}
            Console.WriteLine("WebView2 host and HTML bridge checks passed");
        }
        Console.WriteLine("DXF dialog checks passed");return 0;
    }
    [STAThread] public static int Main(){return ManagedTestHost.Run(Run);}
}
