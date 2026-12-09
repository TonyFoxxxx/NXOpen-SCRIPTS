using System;
using System.Runtime.InteropServices;

// The Windows runner supplies the real WebView2. Only the CAM selections are supplied by the fixture.
public partial class PATTERN_CURVE
{
    private const string SCRIPT_VERSION="V1.03";
    private const string Title="PATTERN_CURVE — V1.03 — WebView2 fixture";
    private sealed class Session { }
    private static IntPtr owner;
    private static bool picked, applied;
    private sealed class Workflow
    {
        internal string Page="menu", Notice="";
        internal RunReport Result;
        internal void Action(string action,string data)
        {
            if(action=="enter"){Page=data;return;}
            if(action=="home"){Page="menu";return;}
            if(action=="curves"){
                if(NativeVisible(FindWindowW(null,Title))||!NativeEnabled(owner))throw new InvalidOperationException("NX owner or hidden picker window");
                picked=true;return;
            }
            if(action=="apply"){
                if(NativeEnabled(owner)||data!="10;10;1;1;0;source;source;0")throw new InvalidOperationException("Apply payload or blocked owner: "+data);
                applied=true;Result=new RunReport("fixture report","100",true);return;
            }
            throw new InvalidOperationException(action);
        }
        internal string State(){
            if(Page=="report")return "{\"page\":\"report\",\"heading\":\"Массив обработан\",\"summary\":\"100\",\"text\":\"fixture report\",\"notice\":\"\"}";
            return "{\"page\":"+J(Page)+",\"notice\":"+J(Notice)+",\"rev\":1,\"operations\":[\"ENGRAVE\"],\"selected\":0,\"roles\":[true,true],\"points\":[[216,0,11.33],[192,0,11.33],[216,-24,11.33]],\"geometry\":"+(picked?1:0)+",\"plane\":\"\",\"rows\":[{\"id\":0,\"role\":0,\"count\":1,\"closed\":false,\"mode\":\"ON\",\"label\":\"Engraving\",\"problem\":\"\"}]}";
        }
    }
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern IntPtr FindWindowW(string cls,string name);
    [DllImport("user32.dll",EntryPoint="IsWindowVisible")]private static extern bool NativeVisible(IntPtr hwnd);
    [DllImport("user32.dll",EntryPoint="IsWindowEnabled")]private static extern bool NativeEnabled(IntPtr hwnd);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern IntPtr CreateWindowExW(uint ex,string cls,string text,uint style,int x,int y,int w,int h,IntPtr parent,IntPtr menu,IntPtr instance,IntPtr param);
    [DllImport("user32.dll")]private static extern bool DestroyWindow(IntPtr hwnd);
    private static readonly string[] Expected={"menu","curves","boundaries","report"};
    private static int steps;
    private static void TraceProbe(string value){
        if(steps>=Expected.Length||Expected[steps]!=value)throw new InvalidOperationException("Browser check: "+value+" at "+steps);
        Console.WriteLine("PASS "+value);++steps;
    }
    [STAThread] public static int Main(){return ManagedTestHost.Run(Test);}
    private static int Test(){
        owner=CreateWindowExW(0,"STATIC","Pattern fixture owner",0x80000000u,0,0,100,100,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
        if(owner==IntPtr.Zero)throw new InvalidOperationException("No fixture owner");
        try{
            using(var browser=new BrowserSession()){
                var flow=new Workflow();new Panel(flow,browser).Show(owner);
                if(!picked||!applied||flow.Result==null||!NativeEnabled(owner)||FindWindowW(null,Title)!=IntPtr.Zero)throw new InvalidOperationException("Setup did not finish cleanly");
                var report=new Workflow{Page="report",Result=flow.Result};new Panel(report,browser).Show(owner);
                if(steps!=4||!NativeEnabled(owner))throw new InvalidOperationException("Report did not finish");
            }
        }finally{DestroyWindow(owner);}
        Console.WriteLine("PATTERN WINDOW PASSED");return 0;
    }
}
