using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// All input is addressed to windows from this fixture's own UI thread.
// No desktop-wide keyboard, mouse or clipboard writes.
internal partial class Journal
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]static extern IntPtr FindWindowW(string cls,string title);
    [DllImport("user32.dll",ExactSpelling=true)]static extern uint GetWindowThreadProcessId(IntPtr h,out uint process);
    [DllImport("kernel32.dll",ExactSpelling=true)]static extern uint GetCurrentThreadId();
    [DllImport("user32.dll",ExactSpelling=true)]static extern IntPtr GetDlgItem(IntPtr h,int id);
    [DllImport("user32.dll",ExactSpelling=true)]static extern bool PostMessageW(IntPtr h,uint m,IntPtr w,IntPtr l);
    [DllImport("user32.dll",ExactSpelling=true)]static extern IntPtr SendMessageW(IntPtr h,uint m,IntPtr w,IntPtr l);
    [DllImport("user32.dll",ExactSpelling=true)]static extern int GetWindowLongW(IntPtr h,int i);
    [DllImport("user32.dll",ExactSpelling=true)]static extern int GetWindowRgn(IntPtr h,IntPtr rgn);
    [DllImport("user32.dll",ExactSpelling=true)]static extern bool GetWindowRect(IntPtr h,out Box r);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]static extern int GetWindowTextW(IntPtr h,StringBuilder b,int len);
    [DllImport("user32.dll",EntryPoint="SendMessageW",ExactSpelling=true)]static extern IntPtr ItemRect(IntPtr h,uint m,IntPtr w,out Box r);
    [DllImport("gdi32.dll",ExactSpelling=true)]static extern bool PtInRegion(IntPtr r,int x,int y);
    [DllImport("gdi32.dll",ExactSpelling=true)]static extern IntPtr CreateRectRgn(int x,int y,int r,int b);
    [DllImport("gdi32.dll",ExactSpelling=true)]static extern bool DeleteObject(IntPtr r);
    [StructLayout(LayoutKind.Sequential)]struct Box{internal int l,t,r,b;}
    static void Need(bool ok,string what){if(!ok)throw new Exception(what);}
    static uint thread,pid;
    static IntPtr Mine(string cls,string title)
    {
        IntPtr h=FindWindowW(cls,title);uint proc;
        return h!=IntPtr.Zero&&GetWindowThreadProcessId(h,out proc)==thread&&proc==pid?h:IntPtr.Zero;
    }
    static void Wait(Func<bool> f,string message)
    {
        Stopwatch limit=Stopwatch.StartNew();
        while(!f()){if(limit.ElapsedMilliseconds>5500)throw new TimeoutException(message);Thread.Sleep(25);}
    }
    static IntPtr Window(string cls,string title){IntPtr h=IntPtr.Zero;Wait(delegate{return (h=Mine(cls,title))!=IntPtr.Zero;},title);return h;}
    static void Post(IntPtr h,uint m,int w,int l){Need(h!=IntPtr.Zero&&PostMessageW(h,m,(IntPtr)w,(IntPtr)l),"Posting to fixture HWND");}
    static string Caption(IntPtr h){var b=new StringBuilder(160);GetWindowTextW(h,b,b.Capacity);return b.ToString();}
    static void VerifyRounding(IntPtr h)
    {
        // GetWindowRgn == ERROR (0) for the old stock rectangular frame.
        IntPtr region=CreateRectRgn(0,0,0,0);
        try{Wait(delegate{return GetWindowRgn(h,region)>1;},"rounded HWND region");
            Box b;Need(GetWindowRect(h,out b),"bounds");int w=b.r-b.l,ht=b.b-b.t;
            Need(!PtInRegion(region,0,0)&&!PtInRegion(region,w-1,ht-1)&&PtInRegion(region,0,ht/2)&&PtInRegion(region,w/2,ht/2),"rounded corners/straight sides");
            Need((GetWindowLongW(h,-16)&0x00c00000)==0,"unexpected Windows title bar");
        }finally{DeleteObject(region);}
    }
    static void Dialog(string suffix,Action<IntPtr> drive,Action show)
    {
        Exception failure=null;string title=Title+" — "+suffix;
        Thread worker=new Thread(delegate(){
            IntPtr h=IntPtr.Zero;
            try{h=Window("#32770",title);VerifyRounding(h);drive(h);}
            catch(Exception ex){failure=ex;if(h!=IntPtr.Zero&&Mine("#32770",title)==h)PostMessageW(h,0x10,IntPtr.Zero,IntPtr.Zero);}
        });worker.IsBackground=true;worker.Start();show();Need(worker.Join(6500),"fixture worker");if(failure!=null)throw new Exception(suffix,failure);
    }
    static IntPtr OpenList(IntPtr h,string suffix)
    {
        Post(h,0x111,61,0);
        return Window("STATIC",Title+" — "+suffix+" — Редакция DXF");
    }
    static void Dismissed(string title){Wait(delegate{return Mine("STATIC",title)==IntPtr.Zero;},"dismissed menu");}
    static void Windows()
    {
        thread=GetCurrentThreadId();pid=(uint)Process.GetCurrentProcess().Id;
        int answer=0;
        Dialog("Поверхность",delegate(IntPtr h){Post(h,0x111,3,0);},delegate{answer=Neo.Surface(IntPtr.Zero,"");});
        Need(answer==3,"current view");
        List<DxfFormat> formats=DxfFormat.Available();int index=0;var mode=ExportMode.VisibleEdges;string name="Деталь";
        Dialog("Параметры",delegate(IntPtr h){
            IntPtr edit=GetDlgItem(h,60),format=GetDlgItem(h,61);
            Need(Caption(edit)=="Деталь"&&GetDlgItem(h,12)!=IntPtr.Zero,"prefilled filename / selected mode");
            Need(SendMessageW(edit,0xb0,IntPtr.Zero,IntPtr.Zero).ToInt64()==((long)"Деталь".Length<<16),"filename selected");
            string menuTitle=Title+" — Параметры — Редакция DXF";
            IntPtr fly=OpenList(h,"Параметры");VerifyRounding(fly);
            IntPtr list=GetDlgItem(fly,96);Need(list!=IntPtr.Zero&&SendMessageW(list,0x18b,IntPtr.Zero,IntPtr.Zero).ToInt32()==formats.Count,"list content");
            Post(list,0x100,0x23,0);Post(list,0x100,0x1b,0);Dismissed(menuTitle);
            Need(Caption(format)==formats[0].Label,"Escape changed format");
            fly=OpenList(h,"Параметры");list=GetDlgItem(fly,96);
            Box row;Need(ItemRect(list,0x198,(IntPtr)1,out row).ToInt32()!=-1,"second row rectangle");
            int point=((row.l+row.r)/2)|(((row.t+row.b)/2)<<16);
            Post(list,0x200,0,point);Post(list,0x201,1,point);Post(list,0x202,0,point);
            Wait(delegate{return Caption(format)==formats[1].Label;},"mouse accepted row");
            fly=OpenList(h,"Параметры");list=GetDlgItem(fly,96);
            Post(list,0x100,0x23,0);Post(list,0x100,0x0d,0);
            Wait(delegate{return Caption(format)==formats[formats.Count-1].Label;},"Enter accepted format");
            Post(edit,0x7b,0,-1);string editMenu=Title+" — Параметры — Текст";
            fly=Window("STATIC",editMenu);VerifyRounding(fly);list=GetDlgItem(fly,96);
            Need(SendMessageW(list,0x18b,IntPtr.Zero,IntPtr.Zero).ToInt32()==6,"name context commands");
            Post(list,0x100,0x1b,0);Dismissed(editMenu);
            Post(h,0x111,12,0);Post(h,0x111,1,0);
        },delegate{answer=Neo.Settings(IntPtr.Zero,"Текущий вид",2,formats,ref index,ref mode,ref name,"");});
        Need(answer==1&&index==formats.Count-1&&mode==ExportMode.SelectedCurves&&name=="Деталь","committed settings");
        bool replace=true;
        Dialog("Замена файла",delegate(IntPtr h){Post(GetDlgItem(h,74),0x100,13,0);},delegate{replace=Neo.Confirm(IntPtr.Zero,"C:\\Чертежи\\Деталь.dxf");});
        Need(!replace,"close button must not overwrite");
        Dialog("Ошибка",delegate(IntPtr h){
            IntPtr report=GetDlgItem(h,62);Need(Caption(report).Contains("Диагностика"),"copyable report");
            Post(report,0x7b,0,-1);string menu=Title+" — Ошибка — Текст";IntPtr fly=Window("STATIC",menu);
            VerifyRounding(fly);IntPtr list=GetDlgItem(fly,96);
            Need(SendMessageW(list,0x18b,IntPtr.Zero,IntPtr.Zero).ToInt32()==2,"read-only menu");
            Post(list,0x100,0x1b,0);Dismissed(menu);Post(h,0x10,0,0);
        },delegate{Neo.Report(IntPtr.Zero,"Диагностика","A\nB\nC",true);});
        Console.WriteLine("Win32 modal and popup checks passed");
    }
    static int Run()
    {
        foreach(int dpi in new[]{96,120,144,192}){
            int w=200*dpi/96,h=36*dpi/96;var skin=new ButtonSkin(w,h,dpi,true,10);
            int[] idle=skin.Palette(0xf7f6fa,0xffffff,0xd4d4d7,false,0x292631);
            Need(idle[0]==0xf7f6fa&&idle[(h/2)*w+w/2]==0xffffff&&idle[(h/2)*w]==0xd4d4d7,"rest/straight edge");
            int[] hot=skin.Palette(0xffffff,0xebe7f5,0xbcaed1,true,0x44345d);
            Need(hot[0]==0xffffff&&hot[(h/2)*w+w/2]==0xebe7f5&&Array.Exists(hot,delegate(int c){return c==0x44345d;}),"hover/mark");
            Need(skin.Palette(0xe1e1e1,0xffffff,0xd4d4d7,false,0x292631)[0]==0xe1e1e1,"updated corner background");
        }
        var below=Neo.FlyLayout.Place(0,0,800,600,500,20,690,50,190,9,30,6,4);
        var above=Neo.FlyLayout.Place(-800,0,0,600,-80,550,-10,580,190,9,30,6,4);
        var small=Neo.FlyLayout.Place(0,0,240,210,120,100,220,120,190,9,30,6,4);
        Need(below.Y==54&&below.Rows==9,"open below");
        Need(above.X==-190&&above.Y+above.H<=550&&above.Rows==9,"open above/clamp negative monitor");
        Need(small.X+small.W<=240&&small.Y>=0&&small.Y+small.H<=210&&small.Rows>0&&small.Rows<9,"small screen scroll");
        if(Environment.OSVersion.Platform==PlatformID.Win32NT)Windows();
        Console.WriteLine("DXF dialog checks passed");return 0;
    }
    [STAThread]public static int Main(){return ManagedTestHost.Run(Run);}
}
