using System;
using System.Collections.Generic;
using System.IO;

public partial class Journal
{
    static void Need(bool ok,string message){if(!ok)throw new Exception(message);}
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
            Need(Neo.Surface(IntPtr.Zero,"")==1,"HTML face action");
            Need(Neo.Settings(IntPtr.Zero,"Текущий вид",2,formats,ref index,ref mode,ref name,"")==1,"HTML settings and popup");
            Need(index==formats.Count-1&&name=="Фреза | A & Б"&&mode==ExportMode.SelectedCurves,"committed browser message");
            Need(!Neo.Confirm(IntPtr.Zero,"C:\\Контроль.dxf"),"cancel never overwrites");
            Neo.Report(IntPtr.Zero,"Диагностика","Проверка HTML",true);
            Console.WriteLine("WebView2 host and HTML bridge checks passed");
        }
        Console.WriteLine("DXF dialog checks passed");return 0;
    }
    [STAThread] public static int Main(){return ManagedTestHost.Run(Run);}
}
