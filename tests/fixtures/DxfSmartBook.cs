using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

public partial class Journal
{
    static void Need(bool ok,string message){if(!ok)throw new Exception(message);}
    [DllImport("user32.dll",EntryPoint="GetUserObjectInformationW",CharSet=CharSet.Unicode)]static extern bool ObjectName(IntPtr h,int index,StringBuilder b,int size,out int needed);
    [DllImport("user32.dll")]static extern IntPtr GetThreadDesktop(uint tid);
    [DllImport("kernel32.dll")]static extern uint GetCurrentThreadId();
    static bool PrivateFixtureDesktop(){var b=new StringBuilder(256);int n;return ObjectName(GetThreadDesktop(GetCurrentThreadId()),2,b,512,out n)&&b.ToString().StartsWith("NXOpenTests_",StringComparison.Ordinal);}
    static int Run()
    {
        var formats=DxfFormat.Available();int index=0;var mode=ExportMode.VisibleEdges;
        string name="Деталь & №5";string surface=Neo.SurfacePage("").Render();
        string settings=Neo.SettingsPage("Текущий вид",2,formats,index,mode,"<img src=x onerror=alert(1)>","@TITLE@").Render();
        Need(surface.Contains("щёлкните плоскую поверхность")&&surface.Contains("Выбрать грань в NX"),"action instructions");
        Need(settings.Contains("&lt;img src=x onerror=alert(1)&gt;")&&!settings.Contains("<img src=x")&&settings.Contains(">@TITLE@</p>"),"literal user/model data");
        Need(settings.Contains("AC1009")&&settings.Contains("AC1032")&&settings.Contains("data-mode-id='selection'"),"all formats and optional selection");
        Need(!Neo.SettingsPage("Вид",0,formats,0,mode,name,"").Render().Contains("data-mode-id='selection'"),"no unselected curve mode");
        if(Environment.OSVersion.Platform==PlatformID.Win32NT){
            try{Need(Neo.Surface(IntPtr.Zero,"")==1,"HTML face action");}
            catch(InvalidOperationException e){
                if(e.ToString().Contains("Контроллер WebView2")&&e.GetBaseException().HResult==unchecked((int)0x80070578)&&PrivateFixtureDesktop())
                {Console.WriteLine("WebView2 controller cannot attach to an alternate Win32 desktop; the hosted WebView2 fixture runs separately.");return 77;}
                throw;}
            Need(Neo.Settings(IntPtr.Zero,"Текущий вид",2,formats,ref index,ref mode,ref name,"")==1,"HTML settings and popup");
            Need(index==formats.Count-1&&name=="Фреза %2F + Б | A || 🔩"&&mode==ExportMode.SelectedCurves,"committed browser message");
            Need(!Neo.Confirm(IntPtr.Zero,"C:\\Контроль.dxf"),"cancel never overwrites");
            Neo.Report(IntPtr.Zero,"Диагностика","Проверка HTML",true);
            Console.WriteLine("WebView2 host and HTML bridge checks passed");
        }
        Console.WriteLine("DXF dialog checks passed");return 0;
    }
    [STAThread] public static int Main(){return ManagedTestHost.Run(Run);}
}
