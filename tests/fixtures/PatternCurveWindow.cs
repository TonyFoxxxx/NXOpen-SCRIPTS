using System;
using System.Runtime.InteropServices;

// The Windows runner supplies the real WebView2. Only the CAM selections are supplied by the fixture.
public partial class PATTERN_CURVE
{
    private const string SCRIPT_VERSION="V1.16";
    private const string Title="PATTERN_CURVE — " + SCRIPT_VERSION + " — WebView2 fixture";
    private static IntPtr owner;
    private static bool picked, directChecked, replaced, applied;
    private sealed partial class Panel
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetZoom(IntPtr self,double zoom);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetInt(IntPtr self,out int value);
        [DllImport("user32.dll",ExactSpelling=true)]
        private static extern bool PeekMessageW(out Msg m,IntPtr h,uint first,uint last,uint flags);
        private readonly System.Diagnostics.Stopwatch startup=System.Diagnostics.Stopwatch.StartNew();
        internal IntPtr Active;
        internal bool WasReused;
        private void RecordStart(){
            if(ready)return;
            Active=controller;WasReused=reused;
            string mode=flow.Page=="report"?"report":reopening?(reused?"warm":"recovery"):"cold";
            Console.WriteLine("WebView2 "+mode+" "+startup.ElapsedMilliseconds+" ms");
        }
        private static partial class WarmView{
            internal static Tuple<IntPtr,IntPtr,IntPtr,IntPtr,IntPtr> Snapshot(){
                IntPtr host,table,ctrl,web;uint first,second;
                if(!Read(out host,out first,out second)||!IsWindow(host)||IsWindowVisible(host))
                    throw new Exception("Expected a hidden WebView2 on this STA");
                Check(CoCreateInstance(ref cls,IntPtr.Zero,1,ref tableId,out table));
                try{
                    Check(Method<Retrieve>(table,5)(table,second,ref ctrlId,out ctrl));
                    try{
                        Check(Method<GetPtr>(ctrl,25)(ctrl,out web));
                        return Tuple.Create(host,owner,IntPtr.Zero,ctrl,web);
                    }catch{Marshal.Release(ctrl);throw;}
                }finally{Marshal.Release(table);}
            }
        }
        private static Tuple<IntPtr,IntPtr,IntPtr,IntPtr,IntPtr> Saved(){
            var p=WarmView.Snapshot();
            int visible;IntPtr parent;
            if(Method<GetPtr>(p.Item4,21)(p.Item4,out parent)<0||parent!=p.Item1||
               Method<GetInt>(p.Item4,3)(p.Item4,out visible)<0||visible!=0)
                throw new Exception("Expected one hidden WebView2 on the owner thread");
            return p;
        }
        internal static void WaitIdle(IntPtr expected,bool measure){
            var p=Saved();
            if(p.Item4!=expected)throw new Exception("The controller changed when parked");
            var clock=System.Diagnostics.Stopwatch.StartNew();
            do{
                Msg m;
                while(PeekMessageW(out m,IntPtr.Zero,0,0,1)){TranslateMessage(ref m);DispatchMessageW(ref m);}
                System.Threading.Thread.Sleep(10);
            }while(clock.ElapsedMilliseconds<2500 && (clock.ElapsedMilliseconds<(measure?1500:100)||ReadString(p.Item5,4)!="about:blank"));
            if(ReadString(p.Item5,4)!="about:blank")throw new Exception("Old document still active while idle");
            if(measure){
                int pid;Check(Method<GetInt>(p.Item5,37)(p.Item5,out pid));
                MeasureMemory(pid);
            }
            Marshal.Release(p.Item5);Marshal.Release(p.Item4);
        }
        private static void MeasureMemory(int pid){
            // English Windows hosted image. Count only this browser and its WebView2 subprocesses.
            try{
                var sample=new System.Diagnostics.PerformanceCounterCategory("Process").ReadCategory();
                var ids=sample["ID Process"];var parents=sample["Creating Process ID"];
                var memory=sample["Working Set - Private"];
                var tree=new System.Collections.Generic.HashSet<long>{pid};
                long bytes=0;
                int before;
                do{
                    before=tree.Count;
                    foreach(string key in ids.Keys)
                        if(key.StartsWith("msedgewebview2",StringComparison.OrdinalIgnoreCase)&&tree.Contains(parents[key].RawValue))
                            tree.Add(ids[key].RawValue);
                }while(before!=tree.Count);
                foreach(string key in ids.Keys)if(tree.Contains(ids[key].RawValue))bytes+=memory[key].RawValue;
                if(bytes>0&&tree.Count>1)Console.WriteLine("WebView2 idle "+(bytes/1024)+" KiB");
            }catch(Exception e){Console.WriteLine("Performance counter unavailable: "+e.Message);}
        }
        internal static void Invalidate(){
            var p=Saved();
            Check(Method<NoArgs>(p.Item4,24)(p.Item4));
            Marshal.Release(p.Item5);Marshal.Release(p.Item4);
        }
        internal static void Finish(){
            IntPtr host,e,c,v;uint a,b;
            if(!WarmView.Read(out host,out a,out b))throw new Exception("Missing last idle host");
            Check(CoInitializeEx(IntPtr.Zero,2));
            try{WarmView.Take(IntPtr.Zero,out e,out c,out v);}finally{CoUninitialize();}
            if(IsWindow(host)||WarmView.Read(out host,out a,out b))throw new Exception("Idle host leaked");
        }
        internal void QuickCheck()
        {
            if(quick==null||quick.Bar==0||!presented||!NativeVisible(window)||NativeEnabled(owner)||
               ready||web!=IntPtr.Zero||controller!=IntPtr.Zero)
                throw new InvalidOperationException("Menu must be painted and interactive before WebView2");
            if(nativeCase==3){
                PostMessageW(window,0x100,(IntPtr)27,IntPtr.Zero);return;
            }
            if(nativeCase==4){
                PostMessageW(window,0x100,(IntPtr)40,IntPtr.Zero);
                PostMessageW(window,0x100,(IntPtr)40,IntPtr.Zero);
                PostMessageW(window,0x100,(IntPtr)13,IntPtr.Zero);return;
            }
            Rect r;GetClientRect(window,out r);
            int y=r.H/2+(nativeCase==2?Px(78,dpi):0);
            IntPtr point=(IntPtr)(r.W/2+y*65536);
            for(int i=0;i<2;i++){
                SendMessageW(window,0x201,(IntPtr)1,point);
                SendMessageW(window,0x202,IntPtr.Zero,point);
            }
            if(requests.Count!=1)throw new Exception("An early double click must queue exactly one action");
        }
        internal void CheckWindowSize(string page)
        {
            if(sizePage=="menu" && (page=="menu-2x" || page=="menu-min")){
                // Exercise the real WebView2 at twice the pixel density, then restore zoom.
                bool twice=page=="menu-2x";
                Check(Method<SetZoom>(controller,8)(controller,twice?2.0:1.0));
                SetWindowPos(window,IntPtr.Zero,0,0,Px(twice?930:332,dpi),Px(twice?576:245,dpi),0x16);
                return;
            }
            int w=page=="menu"?398:page=="curves"?435:page=="report"?485:508;
            int h=page=="menu"?261:page=="curves"?482:page=="report"?390:545;
            if(sizePage!=page)throw new Exception("Wrong window size key "+sizePage);
            Rect rect;
            if(!GetWindowRect(window,out rect))throw new Exception("Missing window");
            if(Environment.GetEnvironmentVariable("PATTERN_TEST_RESTART")=="1"){
                if(Math.Abs(rect.W-Px(w,dpi))>1||Math.Abs(rect.H-Px(h,dpi))>1)
                    throw new Exception("Window did not restore "+page+": "+rect.W+" x "+rect.H);
                return;
            }
            SendMessageW(window,0x231,IntPtr.Zero,IntPtr.Zero);
            SetWindowPos(window,IntPtr.Zero,rect.left,rect.top,Px(w,dpi),Px(h,dpi),0x14);
            SendMessageW(window,0x232,IntPtr.Zero,IntPtr.Zero);
        }
    }
    private sealed class Workflow
    {
        internal string Page="menu", Notice="";
        internal RunReport Result;
        private readonly string[] coords={"null","null","null"};
        private string plane="";
        private int selected;
        internal void Action(string action,string data)
        {
            Notice="";
            if(action=="enter"){Page=data;selected=0;for(int i=0;i<3;i++)coords[i]="null";return;}
            if(action=="home"){Page="menu";return;}
            if(action=="operation"){selected=int.Parse(data);return;}
            if(action=="curves"){
                if(NativeVisible(FindWindowW(null,Title))||!NativeEnabled(owner))throw new InvalidOperationException("NX owner or hidden picker window");
                picked=true;return;
            }
            if(action=="plane"){
                if(NativeVisible(FindWindowW(null,Title))||!NativeEnabled(owner))throw new Exception("Plane picker owner");
                plane="Z = 11.33";return;
            }
            if(action=="auto-plane"){plane="";return;}
            if(action=="point"){
                if(NativeVisible(FindWindowW(null,Title))||!NativeEnabled(owner))throw new Exception("Point picker owner");
                int axis=int.Parse(data.Substring(0,1));
                if(data!=axis+",1,1")throw new Exception("Point action: "+data);
                if(coords[axis]!="null")return;
                coords[axis]=new[]{"[216,0,11.33]","[192,0,11.33]","[216,-24,11.33]"}[axis];
                return;
            }
            if(action=="apply"||action=="replace"){
                if(Page=="curves"){
                    if(NativeEnabled(owner)||plane==""||data!=("1;1;0;1;1;ON;TANTO/Outside;"+(action=="replace"?";-0,025":""))||Array.Exists(coords,v=>v!="null"))
                        throw new InvalidOperationException("Direct curve assignment: "+data);
                    if(action=="replace")replaced=true;else directChecked=true;
                    return; // Continue testing the array in this fixture.
                }
                if(action!="apply"||NativeEnabled(owner)||data!="10;10;1;1;0;TANTO/Inside;source;0;0.12")throw new InvalidOperationException("Apply payload or blocked owner: "+data);
                applied=true;Result=new RunReport("fixture report","100",true);return;
            }
            throw new InvalidOperationException(action);
        }
        internal string State(){
            if(Page=="report")return "{\"page\":\"report\",\"heading\":\"Массив обработан\",\"summary\":\"100\",\"text\":\"fixture report\",\"notice\":\"\"}";
            string rows=Page=="boundaries"?
                "[{\"id\":0,\"ordinal\":1,\"role\":0,\"count\":1,\"closed\":false,\"mode\":\"ON\",\"label\":\"Engraving\",\"problem\":\"\"},"+
                "{\"id\":1,\"ordinal\":1,\"role\":1,\"count\":1,\"closed\":false,\"mode\":\"ON\",\"label\":\"Engraving\",\"problem\":\"\"}]":"[]";
            string counts=reopening?"[7,2]":selected==0?"[31,0]":selected==1?"[0,100]":"[null,3100]";
            string roles=selected==2?"[false,true]":"[true,true]";
            return "{\"page\":"+J(Page)+",\"notice\":"+J(Notice)+",\"rev\":1,\"operations\":[\"ENGRAVE\",\"FASKA\",\"FACE_MILLING_MANUAL\"],\"selected\":"+selected+",\"roles\":"+roles+",\"stockUnit\":"+J(selected==2?"":selected==1?"in":"мм")+",\"existing\":"+counts+",\"points\":["+String.Join(",",coords)+"],\"geometry\":"+(picked?1:0)+",\"plane\":"+J(plane)+",\"rows\":"+rows+"}";
        }
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern IntPtr FindWindowW(string cls,string name);
    [DllImport("user32.dll",EntryPoint="IsWindowVisible")]private static extern bool NativeVisible(IntPtr hwnd);
    [DllImport("user32.dll",EntryPoint="IsWindowEnabled")]private static extern bool NativeEnabled(IntPtr hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern IntPtr CreateWindowExW(uint ex,string cls,string text,uint style,int x,int y,int w,int h,IntPtr parent,IntPtr menu,IntPtr instance,IntPtr param);
    [DllImport("user32.dll")]private static extern bool DestroyWindow(IntPtr hwnd);
    private static readonly string[] Expected={"menu","curves","boundaries","report"};
    private static int steps;
    private static bool reopening,clean;
    public static void Reopen(IntPtr parent,IntPtr previous,bool recover){
        owner=parent;reopening=true;
        using(var session=new BrowserSession()){
            var again=new Panel(new Workflow(),session);
            again.Show(owner);
            if(!clean||again.WasReused==recover||(!recover&&again.Active!=previous)||!NativeEnabled(owner))
                throw new Exception("Wrong WebView reuse or stale state in next journal");
            Panel.WaitIdle(again.Active,false);
        }
    }
    private static void NextJournal(IntPtr previous,bool recover){
        // Fresh static fields and runtime types, same NX UI thread.
        var image=System.IO.File.ReadAllBytes(typeof(PATTERN_CURVE).Assembly.Location);
        var copy=System.Reflection.Assembly.Load(image).GetType("PATTERN_CURVE",true);
        if(copy==typeof(PATTERN_CURVE))throw new Exception("Expected a separate assembly");
        copy.GetMethod("Reopen").Invoke(null,new object[]{owner,previous,recover});
    }
    private static int nativeCase;
    private static void TraceProbe(string value){
        if(reopening&&value=="fresh"){clean=true;return;}
        if(steps>=Expected.Length||Expected[steps]!=value)throw new InvalidOperationException("Browser check: "+value+" at "+steps);
        Console.WriteLine("PASS "+value);++steps;
    }
    [STAThread] public static int Main(){return ManagedTestHost.Run(Test);}
    private static int Test(){
        owner=CreateWindowExW(0,"STATIC","Pattern fixture owner",0x80000000u,0,0,100,100,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
        if(owner==IntPtr.Zero)throw new InvalidOperationException("No fixture owner");
        try{
            using(var browser=new BrowserSession()){
                if(Environment.GetEnvironmentVariable("PATTERN_NATIVE_TEST")=="1"){
                    foreach(int i in new[]{1,2,3,4}){
                        nativeCase=i;
                        var early=new Workflow();
                        new Panel(early,browser).Show(owner);
                        string expected=i==3?"menu":i==1?"curves":"boundaries";
                        if(!NativeEnabled(owner)||early.Page!=expected||FindWindowW(null,Title)!=IntPtr.Zero)
                            throw new Exception("Early action "+i+" owner or route failed: "+early.Page);
                    }
                    Console.WriteLine("NATIVE MENU PASSED");return 0;
                }
                var flow=new Workflow();var setup=new Panel(flow,browser);setup.Show(owner);
                if(setup.WasReused||setup.Active==IntPtr.Zero)throw new Exception("No cold start");
                if(!picked||!directChecked||!replaced||!applied||flow.Result==null||!NativeEnabled(owner)||FindWindowW(null,Title)!=IntPtr.Zero)throw new InvalidOperationException("Setup did not finish cleanly");
                var report=new Workflow{Page="report",Result=flow.Result};
                var summary=new Panel(report,browser);summary.Show(owner);
                if(steps!=4||!NativeEnabled(owner)||!summary.WasReused||summary.Active!=setup.Active)
                    throw new InvalidOperationException("Report did not reuse the setup controller");
                Panel.WaitIdle(setup.Active,true);
                NextJournal(setup.Active,false);
                Panel.Invalidate();
                NextJournal(IntPtr.Zero,true);
            }
            Panel.Finish();
        }finally{DestroyWindow(owner);}
        Console.WriteLine("PATTERN WINDOW PASSED");return 0;
    }
}
