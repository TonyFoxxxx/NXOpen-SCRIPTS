// PATTERN_CURVE — массив кривых по трём точкам в границы CAM.
// SCRIPT_VERSION: V1.02
// Рабочее имя: PATTERN_CURVE.cs. Siemens NX / Designcenter, Windows x64.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using NXOpen;
using NXOpen.CAM;
using NXOpen.UF;
using NXOpen.Utilities;
using Operation = NXOpen.CAM.Operation;
using V = PatternChains.V;

public class PATTERN_CURVE
{
    private const string SCRIPT_VERSION = "V1.02";
    internal static readonly string Title = "PATTERN_CURVE — " + SCRIPT_VERSION + " — " +
        Encoding.UTF8.GetString(Convert.FromBase64String("YnkgQFRvbnlfRm94eHggKFRHKQ=="));

    public static void Main(string[] args)
    {
        try
        {
            var session = Session.GetSession();
            if (session.IsBatch) { session.ListingWindow.Open(); session.ListingWindow.WriteLine(Title + Environment.NewLine + "Запустите журнал в окне NX Manufacturing."); return; }
            ShowWorkflow(UFSession.GetUFSession().Ui.GetDefaultParent());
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
        internal RunReport(string text, string summary, bool success) { Text=text; Summary=summary; Success=success; }
        internal string Heading { get { return Success ? "Массив обработан" : "Не удалось добавить массив"; } }
    }

    private static void ShowWorkflow(IntPtr owner)
    {
        var setup = new Panel();
        setup.Show(owner);
        if (setup.Result != null) new Panel(setup.Result).Show(owner);
    }

    internal static string ErrorDetails(Exception error)
    {
        NXException nx = error as NXException;
        return (nx == null ? "" : "Код NX: " + nx.ErrorCode + Environment.NewLine) + error.ToString();
    }

    public static int GetUnloadOption(string arg) { return (int)Session.LibraryUnloadOption.AtTermination; }

    private sealed class Panel
    {
        private const int Op=6101, Curves=6102, Origin=6103, X=6104, Y=6105, PlanePick=6106, Close=6107, CloseX=6108, Copy=6109, TextReport=6110,
            CountX=6111, CountY=6112, PartRole=6113, BlankRole=6114, PartOn=6115, PartTanto=6116, BlankOn=6117, BlankTanto=6118, Apply=6119, AutoPlane=6120, Options=6121;
        private const uint Boot=0x8061, Run=0x8062, ActivatePanel=0x8063;
        private const int Canvas=0xf8f7fb, White=0xffffff, Ink=0x282532, Muted=0x625c6e, Edge=0xdedbe5,
            Hover=0xebe7f5, Ring=0xb9a9cf, Violet=0x57456f, Accent=0x735f8e, Selected=0xe9e2f0, Footer=0xf2f0f6;
        private const int ContentHeight=553;
        private static readonly int[] SetupOrder={Op,Curves,Origin,X,Y,CountX,CountY,PlanePick,AutoPlane,PartRole,PartOn,PartTanto,BlankRole,BlankOn,BlankTanto,Copy,Close,Apply,CloseX};
        private static readonly int[] ReportOrder={TextReport,Copy,Close,CloseX};
        private readonly RunReport report;
        private readonly string caption;
        internal RunReport Result { get; private set; }
        private readonly Dictionary<int,IntPtr> controls=new Dictionary<int,IntPtr>();
        private readonly Dictionary<int,string> labels=new Dictionary<int,string>();
        private readonly Dictionary<int,int> bodyRows=new Dictionary<int,int>();
        private readonly Frame frame=new Frame();
        private readonly LabelPainter lettering=new LabelPainter();
        private IntPtr window, ownerWindow, body, brush, normal, small, bold, head;
        private DialogProc handler;
        private ChildProc childHandler;
        private UIntPtr graphicsToken;
        private PatternJob job;
        private Exception fatal;
        private string note="", diagnostic="";
        private bool usePart,useBlank,partTanto,blankTanto,done,blocked,visible,working,keyboard,menu,layingOut,manualSize;
        private int scroll,dpi=96,wantedW,wantedH,buttonHover,pending,viewportH,bodyW,editStart;
        private bool editDragged;
        private Rect dragStart;
        internal Panel(RunReport result=null){report=result;caption=result==null?Title:"Отчёт · "+Title;}

        internal void Show(IntPtr owner)
        {
            using(new DpiContext())
            try
            {
                ownerWindow=owner;
                if(!WindowSize.Read(report!=null,out wantedW,out wantedH)){wantedW=report==null?530:570;wantedH=report==null?670:460;}
                if(owner!=IntPtr.Zero){uint d=GetDpiForWindow(owner);if(d>0)dpi=(int)d;}
                var startup=new GraphicsStartup{Version=1};
                VectorInk.Check(GdiplusStartup(out graphicsToken,ref startup,IntPtr.Zero));
                handler=Handle; childHandler=ChildMessages;
                using(var bytes=new MemoryStream())using(var writer=new BinaryWriter(bytes,Encoding.Unicode))
                {
                    writer.Write(0x82040840u);writer.Write(0u);writer.Write((ushort)0);
                    writer.Write((short)0);writer.Write((short)0);writer.Write((short)280);writer.Write((short)145);
                    writer.Write((ushort)0);writer.Write((ushort)0);W(writer,caption);writer.Write((ushort)9);W(writer,"Segoe UI");
                    var pin=GCHandle.Alloc(bytes.ToArray(),GCHandleType.Pinned);
                    try{if(CreateDialogIndirectParamW(IntPtr.Zero,pin.AddrOfPinnedObject(),owner,handler,IntPtr.Zero)==IntPtr.Zero)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());}
                    finally{pin.Free();}
                }
                brush=CreateSolidBrush(Colour(White));
                Build(); RefreshFonts();
                Rect bounds=Bounds(false,new Rect());
                SetWindowPos(window,IntPtr.Zero,bounds.left,bounds.top,bounds.W,bounds.H,0x14);
                uint actual=GetDpiForWindow(window);
                if(actual!=0&&(int)actual!=dpi){dpi=(int)actual;RefreshFonts();bounds=Bounds(true,bounds);SetWindowPos(window,IntPtr.Zero,bounds.left,bounds.top,bounds.W,bounds.H,0x14);}
                Sync(); Layout();
                Visible(true);
                if(report==null)PostMessageW(window,Boot,IntPtr.Zero,IntPtr.Zero);
                while(!done&&fatal==null)
                {
                    Msg m;int code=GetMessageW(out m,IntPtr.Zero,0,0);
                    if(code<0)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                    if(code==0){PostQuitMessage(m.wParam.ToInt32());break;}
                    if((m.hwnd==window||IsChild(window,m.hwnd))&&FilterInput(m))continue;
                    TranslateMessage(ref m);DispatchMessageW(ref m);
                }
                if(fatal!=null)throw new InvalidOperationException("Окно PATTERN_CURVE: "+fatal.Message,fatal);
            }
            finally
            {
                done=true;
                if(window!=IntPtr.Zero&&IsWindow(window)){Visible(false);DestroyWindow(window);}
                frame.Dispose();lettering.Dispose();DeleteFonts();if(brush!=IntPtr.Zero)DeleteObject(brush);
                if(graphicsToken!=UIntPtr.Zero)GdiplusShutdown(graphicsToken);
                GC.KeepAlive(handler);GC.KeepAlive(childHandler);
            }
        }
        private bool NxIsForeground()
        {
            if(ownerWindow==IntPtr.Zero)return false;
            uint nx,foreground;
            GetWindowThreadProcessId(ownerWindow,out nx);
            GetWindowThreadProcessId(GetForegroundWindow(),out foreground);
            return nx!=0&&nx==foreground;
        }
        private void Visible(bool show)
        {
            if(show)
            {
                bool takeFocus=NxIsForeground();
                if(ownerWindow!=IntPtr.Zero&&IsWindowEnabled(ownerWindow)){EnableWindow(ownerWindow,false);blocked=true;}
                visible=true;FitFrame();ShowWindow(window,4);frame.Show(true);
                RedrawWindow(window,IntPtr.Zero,IntPtr.Zero,0x181); // RDW_INVALIDATE | ALLCHILDREN | UPDATENOW
                if(takeFocus)PostMessageW(window,ActivatePanel,IntPtr.Zero,IntPtr.Zero);
            }
            else
            {
                bool takeFocus=NxIsForeground();
                if(blocked&&IsWindow(ownerWindow))EnableWindow(ownerWindow,true);
                visible=false;frame.Show(false);ShowWindow(window,0);
                if(takeFocus&&IsWindow(ownerWindow))SetActiveWindow(ownerWindow);
                blocked=false;
            }
        }
        private void Build()
        {
            body=CreateWindowExW(0,"STATIC","",0x52000000u,0,0,1,1,window,IntPtr.Zero,GetModuleHandleW(null),IntPtr.Zero);
            if(body==IntPtr.Zero||!SetWindowSubclass(body,childHandler,(UIntPtr)1,UIntPtr.Zero))throw new System.ComponentModel.Win32Exception();
            Button(CloseX,"Закрыть окно",window);Button(Close,"Закрыть",window);Button(Copy,"Копировать всё",window);
            if(report!=null)
            {
                string lines=report.Text.Replace("\r\n","\n").Replace("\n","\r\n");
                Add(TextReport,"EDIT",lines,0x50210844u,body);
                return;
            }
            Button(Op,"Выбрать операцию",body);Button(Curves,"Выбрать кривые",body);Button(Origin,"Указать начало",body);
            Button(X,"Указать X",body);Button(Y,"Указать Y",body);Button(PlanePick,"Выбрать плоскость",body);Button(AutoPlane,"Авто",body);
            Add(CountX,"EDIT","2",0x50010080u,body);Add(CountY,"EDIT","2",0x50010080u,body);
            foreach(int id in new[]{CountX,CountY})SendMessageW(controls[id],0xc5,(IntPtr)12,IntPtr.Zero);
            Button(PartRole,"Part Boundaries",body);Button(BlankRole,"Blank Boundaries",body);
            Button(PartOn,"ON",body);Button(PartTanto,"TANTO",body);Button(BlankOn,"ON",body);Button(BlankTanto,"TANTO",body);
            Button(Apply,"Добавить в операцию",window);
            Add(Options,"LISTBOX","",0x50a10151u,body);ShowWindow(controls[Options],0);
        }
        private void Add(int id,string type,string text,uint style,IntPtr parent)
        {
            var h=CreateWindowExW(0,type,text,style,0,0,1,1,parent,(IntPtr)id,GetModuleHandleW(null),IntPtr.Zero);
            if(h==IntPtr.Zero||!SetWindowSubclass(h,childHandler,(UIntPtr)id,UIntPtr.Zero))throw new System.ComponentModel.Win32Exception();
            controls.Add(id,h);labels.Add(id,text);
        }
        private void Button(int id,string text,IntPtr parent){Add(id,"BUTTON",text,0x5001000bu,parent);}
        private void SetLabel(int id,string text){if(labels[id]!=text){labels[id]=text;SetWindowTextW(controls[id],text);}}
        private static int Dip(int pixel,int d){return (pixel*96+d/2)/d;}
        private void Place(int id,int x,int y,int width,int height,bool inside)
        {
            uint flags=0x14; // SWP_NOZORDER | SWP_NOACTIVATE
            if(inside)
            {
                bodyRows[id]=y;
                y-=scroll;
                bool inView=y+height>0&&y<viewportH;
                bool available=id!=AutoPlane||job!=null&&job.Plane!=null;
                flags|=inView&&available?0x40u:0x80u;
            }
            SetWindowPos(controls[id],IntPtr.Zero,Px(x,dpi),Px(y,dpi),Math.Max(1,Px(width,dpi)),Math.Max(1,Px(height,dpi)),flags);
        }
        private void Layout()
        {
            if(layingOut||body==IntPtr.Zero||!controls.ContainsKey(report==null?Options:TextReport))return;
            layingOut=true;
            try
            {
                Rect c;GetClientRect(window,out c);int w=Dip(c.W,dpi),h=Dip(c.H,dpi);
                viewportH=Math.Max(1,h-112);bodyW=w;
                scroll=report==null?Math.Max(0,Math.Min(scroll,ContentHeight-viewportH)):0;
                SetWindowPos(body,IntPtr.Zero,0,Px(46,dpi),c.W,Math.Max(1,Px(viewportH,dpi)),0x14);
                Place(CloseX,w-45,9,30,30,false);Place(Copy,22,h-49,130,34,false);
                if(report!=null)
                {
                    Place(Close,w-116,h-49,94,34,false);
                    Place(TextReport,34,93,w-68,Math.Max(30,viewportH-105),true);
                }
                else
                {
                    Place(Close,w-269,h-49,86,34,false);Place(Apply,w-177,h-49,155,34,false);
                    Place(Op,35,65,w-70,29,true);
                    foreach(int id in new[]{Curves,Origin,X,Y})Place(id,w-177,141+(id-Curves)*34,142,27,true);
                    Place(CountX,82,326,54,21,true);Place(CountY,196,326,54,21,true);
                    Place(PlanePick,w-183,392,148,29,true);Place(AutoPlane,w-238,393,49,27,true);
                    Place(PartRole,35,431,152,29,true);Place(BlankRole,35,466,152,29,true);
                    Place(PartOn,w-148,431,46,27,true);Place(PartTanto,w-100,431,65,27,true);
                    Place(BlankOn,w-148,466,46,27,true);Place(BlankTanto,w-100,466,65,27,true);
                    if(menu)LayoutMenu();
                }
                InvalidateRect(window,IntPtr.Zero,false);InvalidateRect(body,IntPtr.Zero,false);
            }
            finally{layingOut=false;}
        }
        private void RefreshFonts()
        {
            if(normal!=IntPtr.Zero)lettering.Dispose();
            IntPtr[] old={normal,small,bold,head};normal=Font(14,400);small=Font(12,400);bold=Font(13,600);head=Font(24,600);
            foreach(var e in controls)SendMessageW(e.Value,0x30,e.Key==TextReport?normal:e.Key==CountX||e.Key==CountY?normal:small,IntPtr.Zero);
            foreach(var f in old)if(f!=IntPtr.Zero)DeleteObject(f);
        }
        private IntPtr Font(int sz,int weight){return CreateFontW(-Px(sz,dpi),0,0,0,weight,0,0,0,1,0,0,5,0,"Segoe UI");}
        private void DeleteFonts(){foreach(var f in new[]{normal,small,bold,head})if(f!=IntPtr.Zero)DeleteObject(f);}
        private string Value(int id){var v=new StringBuilder(32);GetWindowTextW(controls[id],v,v.Capacity);return v.ToString().Trim();}
        private int Count(int id){int n;return Int32.TryParse(Value(id),NumberStyles.None,CultureInfo.InvariantCulture,out n)&&n>0?n:0;}
        private bool CanApply()
        {
            if(job==null||working||job.Selected<0||job.Sources.Count==0||!job.Points[0].HasValue||!usePart&&!useBlank)return false;
            int a=Count(CountX),b=Count(CountY);
            return a>0&&b>0&&(long)a*b<=Int32.MaxValue&&(a==1||job.Points[1].HasValue)&&(b==1||job.Points[2].HasValue);
        }
        private void Sync()
        {
            if(report==null)
            {
                bool available=job!=null;
                foreach(int id in new[]{Op,Curves,Origin,X,Y,PlanePick,CountX,CountY})EnableWindow(controls[id],available);
                SetLabel(Op,available&&job.Selected>=0?job.SelectedName:"Выбрать операцию");
                EnableWindow(controls[PartRole],available&&job.HasPart);EnableWindow(controls[BlankRole],available&&job.HasBlank);
                foreach(int id in new[]{PartOn,PartTanto})EnableWindow(controls[id],available&&job.HasPart&&usePart);
                foreach(int id in new[]{BlankOn,BlankTanto})EnableWindow(controls[id],available&&job.HasBlank&&useBlank);
                ShowWindow(controls[AutoPlane],available&&job.Plane!=null&&393-scroll<viewportH&&420-scroll>0?8:0);EnableWindow(controls[Apply],CanApply());
                ShowWindow(controls[Copy],diagnostic.Length>0?8:0);
            }
            foreach(var e in controls)if(IsWindowVisible(e.Value))InvalidateRect(e.Value,IntPtr.Zero,false);
            InvalidateRect(body,IntPtr.Zero,false);InvalidateRect(window,IntPtr.Zero,false);
        }
        private void BootJob()
        {
            try{job=new PatternJob();usePart=job.HasPart;useBlank=!usePart&&job.HasBlank;note=job.Note;}
            catch(Exception e){Problem(e);}
            Sync();
        }
        private void Problem(Exception e)
        {
            note=e.Message;diagnostic=Title+Environment.NewLine+"Этап: "+(job==null?"Выбор операции":job.Stage)+Environment.NewLine+ErrorDetails(e);
        }
        private void Queue(int id)
        {
            if(working||pending!=0||done)return;
            if(id==Close||id==CloseX){done=true;return;}
            if(id==Copy)
            {
                note=CopyText(report!=null?report.Text:diagnostic)?"Скопировано":"Буфер обмена занят";
                InvalidateRect(window,IntPtr.Zero,false);InvalidateRect(body,IntPtr.Zero,false);return;
            }
            if(job==null||!IsWindowEnabled(controls[id]))return;
            if(id!=Options&&id!=Op)CloseMenu(false);
            pending=id;PostMessageW(window,Run,IntPtr.Zero,IntPtr.Zero);
        }
        private void Action()
        {
            int id=pending;pending=0;if(id==0||working)return;
            bool pick=id==Curves||id==Origin||id==X||id==Y||id==PlanePick;
            working=true;note="";diagnostic="";
            try
            {
                job.CheckPart();job.Note="";
                if(pick)
                {
                    Visible(false);
                    bool accepted=Pick(id);
                    if(!accepted&&String.IsNullOrEmpty(job.Note))job.Note="Выбор отменён.";
                }
                else if(id==Op){if(menu)CloseMenu(true);else OpenMenu();}
                else if(id==Options)
                {
                    int index=SendMessageW(controls[Options],0x188,IntPtr.Zero,IntPtr.Zero).ToInt32();
                    CloseMenu(true);
                    if(index>=0){job.ChooseOperation(index);usePart=job.HasPart;useBlank=!usePart&&job.HasBlank;}
                }
                else if(id==AutoPlane)job.Plane=null;
                else if(id==PartRole)usePart=!usePart;
                else if(id==BlankRole)useBlank=!useBlank;
                else if(id==PartOn||id==PartTanto)partTanto=id==PartTanto;
                else if(id==BlankOn||id==BlankTanto)blankTanto=id==BlankTanto;
                else if(id==Apply)
                {
                    job.Report="";
                    PatternEngine.Apply(job,Count(CountX),Count(CountY),usePart,useBlank,partTanto,blankTanto);
                }
                note=job.Note;
            }
            catch(Exception e)
            {
                Problem(e);
                if(job!=null&&job.UndoUncertain)note="Полный откат не подтверждён. "+note;
            }
            finally
            {
                working=false;
                if(pick&&!done&&IsWindow(window)){Sync();Visible(true);}
            }
            if(id==Apply)
            {
                Result=new RunReport(String.IsNullOrEmpty(job.Report)?diagnostic:job.Report,note,job.Finished);
                done=true;return;
            }
            if(!pick)Sync();
        }
        private bool Pick(int id)
        {
            if(id==Curves){job.Stage="Выбор исходных кривых";return job.PickCurves();}
            if(id==PlanePick){job.Stage="Выбор плоскости";return job.PickPlane();}
            int code=job.Uf.Ui.LockUgAccess(UFConstants.UF_UI_FROM_CUSTOM);
            if(code!=UFConstants.UF_UI_LOCK_SET)throw new InvalidOperationException("Выбор в NX занят (код "+code+").");
            try
            {
                int first=id==Origin?0:id==X?1:2;
                job.Stage="Выбор точек массива";
                if(!job.PickPoint(first))return false;
                if(id==Origin)
                    for(int k=1;k<=2;k++)
                        if(!job.Points[k].HasValue&&Count(k==1?CountX:CountY)>1&&!job.PickPoint(k))return false;
                return true;
            }
            finally
            {
                if(job.Uf.Ui.UnlockUgAccess(UFConstants.UF_UI_FROM_CUSTOM)==UFConstants.UF_UI_UNLOCK_ERROR)
                    throw new InvalidOperationException("NX не снял блокировку после выбора точки.");
            }
        }
        private void OpenMenu()
        {
            var names=job.OperationNames();
            IntPtr list=controls[Options];SendMessageW(list,0x184,IntPtr.Zero,IntPtr.Zero);
            foreach(string s in names)SendString(list,0x180,IntPtr.Zero,s);
            SendMessageW(list,0x1a0,IntPtr.Zero,(IntPtr)Px(29,dpi));
            SendMessageW(list,0x186,(IntPtr)job.Selected,IntPtr.Zero);
            int top=65-scroll;if(top<0||top+62>viewportH)ScrollTo(36);
            menu=true;LayoutMenu();ShowWindow(list,8);SetFocus(list);InvalidateRect(controls[Op],IntPtr.Zero,false);
        }
        private void LayoutMenu()
        {
            int count=SendMessageW(controls[Options],0x18b,IntPtr.Zero,IntPtr.Zero).ToInt32();
            int y=96-scroll,height=Math.Max(32,Math.Min(Math.Min(213,29*count+4),viewportH-y-3));
            SetWindowPos(controls[Options],IntPtr.Zero,Px(35,dpi),Px(y,dpi),Px(bodyW-70,dpi),Px(height,dpi),0x10);
        }
        private void CloseMenu(bool focus)
        {
            if(!menu)return;menu=false;ShowWindow(controls[Options],0);
            if(focus)SetFocus(controls[Op]);InvalidateRect(controls[Op],IntPtr.Zero,false);
        }
        private void ScrollTo(int value){int next=Math.Max(0,Math.Min(value,ContentHeight-viewportH));if(scroll!=next){scroll=next;Layout();}}
        private void FocusNext(bool back)
        {
            var order=report==null?SetupOrder:ReportOrder;IntPtr focus=GetFocus();
            int from=Array.FindIndex(order,i=>controls[i]==focus);
            if(from<0)from=back?0:-1;
            for(int step=1;step<=order.Length;step++)
            {
                int id=order[(from+(back?-step:step)+2*order.Length)%order.Length];
                IntPtr h=controls[id];if(!IsWindowEnabled(h)||id==AutoPlane&&(job==null||job.Plane==null))continue;
                int y;
                if(report==null&&bodyRows.TryGetValue(id,out y)){if(y<scroll)ScrollTo(y-4);else if(y+30>scroll+viewportH)ScrollTo(y+34-viewportH);}
                if(!IsWindowVisible(h))continue;
                SetFocus(h);InvalidateRect(h,IntPtr.Zero,false);return;
            }
        }
        private bool FilterInput(Msg m)
        {
            if(m.message==0x201){keyboard=false;if(menu&&m.hwnd!=controls[Options]&&m.hwnd!=controls[Op])CloseMenu(false);}
            if(m.message!=0x100)return false;
            int k=m.wParam.ToInt32();
            if(menu)
            {
                if(k==27){CloseMenu(true);return true;}
                if(k==13||k==32){Queue(Options);return true;}
                if(k==9)CloseMenu(true);
                else return false;
            }
            if(k==27){Queue(Close);return true;}
            if(k==9){keyboard=true;FocusNext(GetKeyState(16)<0);return true;}
            IntPtr focus=GetFocus();
            foreach(var e in controls)if(e.Value==focus)
            {
                if(e.Key==CountX||e.Key==CountY||e.Key==TextReport)
                {if(k==65&&GetKeyState(17)<0){SelectAll(e.Value);return true;}return false;}
                if(k==13||k==32||k==40&&e.Key==Op){keyboard=true;Queue(e.Key);return true;}
            }
            if(report==null&&(k==33||k==34)){ScrollTo(scroll+(k==34?viewportH:-viewportH));return true;}
            return false;
        }
        private static void SelectAll(IntPtr h){SendMessageW(h,0xb1,IntPtr.Zero,(IntPtr)(-1));}


        private static uint Colour(int rgb){return (uint)((rgb>>16)|((rgb&255)<<16)|(rgb&0xff00));}
        private static void Clear(IntPtr dc,Rect r,int color)
        {
            if(r.W<=0||r.H<=0)return;
            IntPtr b=GetStockObject(18);SetDCBrushColor(dc,Colour(color));FillRect(dc,ref r,b);
        }
        private Rect BoxRect(int x,int y,int w,int h)
        {return new Rect{left=Px(x,dpi),top=Px(y,dpi),right=Px(x+w,dpi),bottom=Px(y+h,dpi)};}
        private void Text(IntPtr dc,string str,int x,int y,int w,int h,IntPtr font,int color,uint format=0x8824)
        {
            if(String.IsNullOrEmpty(str)||w<1||h<1)return;
            Rect r=BoxRect(x,y,w,h);
            if ((format&0x20)!=0 && lettering.Draw(dc,font,str,r.left,r.top,r.W,r.H,(int)Colour(color),format&3)) return;
            IntPtr old=SelectObject(dc,font);
            SetBkMode(dc,1);SetTextColor(dc,Colour(color));DrawTextW(dc,str,-1,ref r,format);SelectObject(dc,old);
        }
        private void Card(VectorInk ink,int y,int h)
        {ink.Round(22,y-scroll,bodyW-44,h,16,White,Edge);}
        private void Step(IntPtr dc,VectorInk ink,int i,string name,string val,bool chosen)
        {
            int y=140+34*i-scroll;
            if(i!=0)ink.Line(35,y-2,bodyW-35,y-2,0xf0edf4,1);
            if(chosen)Mark(ink,35,y+5);
            int left=chosen?58:35,width=bodyW-184-left;
            if(String.IsNullOrEmpty(val))Text(dc,name,left,y,width,27,normal,Ink);
            else{Text(dc,name,left,y-2,width,17,small,Ink);Text(dc,val,left,y+13,width,15,small,Muted);}
        }
        private static void Mark(VectorInk ink,float x,float y)
        {
            ink.Ellipse(x,y,17,0xede8f3,0xdbd1e5,1);
            ink.Line(x+4.3f,y+8.5f,x+7.2f,y+11.2f,Accent,1.6f);
            ink.Line(x+7.2f,y+11.2f,x+12.6f,y+5.9f,Accent,1.6f);
        }
        private void Surface(IntPtr dc,bool content)
        {
            Rect c;GetClientRect(content?body:window,out c);Clear(dc,c,Canvas);
            int w=Dip(c.W,dpi),h=Dip(c.H,dpi);
            using(var ink=new VectorInk(dc,dpi/96.0))
            {
                if(!content)
                {
                    ink.Round(18,10,28,28,8,0xeae6f1,0xdad4e3);
                    for(int j=0;j<2;j++)for(int i=0;i<2;i++)ink.Round(24+8*i,16+8*j,6,6,1.5f,0xeae6f1,0x635377);
                    Text(dc,caption,55,8,w-106,31,small,Muted);
                    ink.Round(12,h-57,w-24,49,14,Footer,Edge);
                    if(report!=null&&note.Length>0)Text(dc,note,160,h-50,w-290,34,small,Violet);
                    for(int k=0;k<3;k++)ink.Line(w-6-3*k,h-6,w-6,h-6-3*k,0xb9b2c0,1);
                    return;
                }
                if(report!=null)
                {
                    Text(dc,report.Heading,22,3,w-44,32,head,Ink);
                    Text(dc,report.Summary,22,41,w-44,38,normal,Muted,0x8810);
                    ink.Round(22,80,w-44,Math.Max(38,h-83),16,White,Edge);
                    return;
                }
                int o=-scroll;
                Text(dc,"Массив кривых",22,o,w-44,32,head,Ink);
                Card(ink,36,67);Text(dc,"Операция CAM",35,42+o,w-70,20,bold,Ink);
                Card(ink,111,171);Text(dc,"Исходная геометрия",35,117+o,w-70,20,bold,Ink);
                int count=job==null?0:job.Sources.Count;
                Step(dc,ink,0,"Кривые",count==0?"":"Выбрано: "+count,count!=0);
                string[] pt={"Начало","Следующая по X","Следующая по Y"};
                for(int i=0;i<3;i++){Point3d? p=job==null?(Point3d?)null:job.Points[i];Step(dc,ink,i+1,pt[i],p.HasValue?PatternEngine.P(p.Value):"",p.HasValue);}
                Card(ink,290,69);Text(dc,"Количество с учётом исходной позиции",35,296+o,w-70,19,bold,Ink);
                Text(dc,"По X",35,318+o,36,29,small,Ink);Text(dc,"По Y",149,318+o,38,29,small,Ink);
                ink.Round(73,320+o,70,30,9,White,GetFocus()==controls[CountX]?Ring:Edge);
                ink.Round(187,320+o,70,30,9,White,GetFocus()==controls[CountY]?Ring:Edge);
                int nx=Count(CountX),ny=Count(CountY);long total=(long)nx*ny;
                if(nx>0&&ny>0&&total<=Int32.MaxValue)Text(dc,"Позиций: "+total.ToString("N0",CultureInfo.CurrentCulture),263,318+o,w-298,29,bold,Violet,0x8826);
                Card(ink,367,136);Text(dc,"Границы операции",35,371+o,w-70,20,bold,Ink);
                bool plane=job!=null&&job.Plane!=null;
                if(plane)Mark(ink,35,397+o);
                int px=plane?58:35,limit=plane?w-244:w-189;
                Text(dc,"Плоскость",px,390+o,limit-px,17,small,Ink);
                Text(dc,plane?job.Plane.Description:"Автоматически",px,408+o,limit-px,17,small,Muted);
                ink.Line(35,462+o,w-35,462+o,0xf0edf4,1);
                Text(dc,Hint(),22,511+o,w-44,39,small,Violet,0x8810);
                if(ContentHeight>viewportH)
                {
                    int track=Math.Max(1,viewportH-12),thumb=Math.Max(18,track*viewportH/ContentHeight);
                    int y=6+(track-thumb)*scroll/Math.Max(1,ContentHeight-viewportH);
                    ink.Round(w-9,y,4,thumb,2,0xc8c0d1,0xc8c0d1);
                }
            }
        }
        private string Hint()
        {
            if(note.Length>0)return note;
            if(job==null)return "";
            if(job.Selected<0)return "Выберите операцию CAM.";
            if(!job.HasPart&&!job.HasBlank)return "В этой операции нет доступных Part или Blank Boundaries.";
            if(job.Sources.Count==0)return "Выберите исходные кривые в модели.";
            if(!job.Points[0].HasValue)return "Укажите общую начальную точку массива.";
            int x=Count(CountX),y=Count(CountY);
            if(x==0||y==0||(long)x*y>Int32.MaxValue)return "Введите допустимое количество позиций по X и Y.";
            if(x>1&&!job.Points[1].HasValue)return "Укажите следующую точку по X.";
            if(y>1&&!job.Points[2].HasValue)return "Укажите следующую точку по Y.";
            return !usePart&&!useBlank?"Отметьте Part Boundaries или Blank Boundaries.":"Можно добавить массив в выбранную операцию.";
        }
        private void Paint(IntPtr h,bool content)
        {
            PaintData p;IntPtr dc=BeginPaint(h,out p);
            if(dc==IntPtr.Zero)return;
            IntPtr memory=IntPtr.Zero,bmp=IntPtr.Zero,old=IntPtr.Zero;
            try
            {
                Rect r;GetClientRect(h,out r);if(r.W<=0||r.H<=0)return;
                memory=CreateCompatibleDC(dc);bmp=CreateCompatibleBitmap(dc,r.W,r.H);
                if(memory==IntPtr.Zero||bmp==IntPtr.Zero){Surface(dc,content);return;}
                old=SelectObject(memory,bmp);Surface(memory,content);
                BitBlt(dc,0,0,r.W,r.H,memory,0,0,0x00cc0020);
            }
            finally{if(old!=IntPtr.Zero)SelectObject(memory,old);if(bmp!=IntPtr.Zero)DeleteObject(bmp);if(memory!=IntPtr.Zero)DeleteDC(memory);EndPaint(h,ref p);}
        }
        private void DrawControl(IntPtr arg)
        {
            var item=(DrawInfo)Marshal.PtrToStructure(arg,typeof(DrawInfo));int id=(int)item.id;
            if(!controls.ContainsKey(id)||controls[id]!=item.child)return;
            int w=Dip(item.bounds.W,dpi),h=Dip(item.bounds.H,dpi);
            if(id==Options)
            {
                if(item.item==UInt32.MaxValue)return;
                bool selected=(item.state&1)!=0;
                Clear(item.dc,item.bounds,selected?Hover:White);
                Text(item.dc,job.OperationNames()[(int)item.item],11,Dip(item.bounds.top,dpi),w-19,h,normal,selected?Violet:Ink);
                return;
            }
            bool disabled=!IsWindowEnabled(item.child),hot=!disabled&&buttonHover==id;
            bool focus=keyboard&&GetFocus()==item.child,pressed=(item.state&1)!=0;
            bool role=id==PartRole||id==BlankRole,segment=id>=PartOn&&id<=BlankTanto;
            bool checkedRole=id==PartRole?usePart:useBlank;
            bool active=(id==PartOn&&!partTanto||id==PartTanto&&partTanto||id==BlankOn&&!blankTanto||id==BlankTanto&&blankTanto);
            int back=id==CloseX?Canvas:id==Close||id==Copy||id==Apply?Footer:White;
            Clear(item.dc,item.bounds,back);
            using(var ink=new VectorInk(item.dc,dpi/96.0))
            {
                int edge=focus?0x9886af:hot?Ring:Edge,text=disabled?0xa6a1ad:hot||active?Violet:Ink;
                int fill=disabled?(active?0xf1eef4:0xfaf9fb):pressed?0xded5ea:hot?Hover:active?Selected:White;
                if(id==CloseX)
                {
                    ink.Ellipse(.5f,.5f,w-1,fill,edge,1);
                    float cx=w/2f,cy=h/2f;ink.Line(cx-3.8f,cy-3.8f,cx+3.8f,cy+3.8f,text,1.45f);ink.Line(cx+3.8f,cy-3.8f,cx-3.8f,cy+3.8f,text,1.45f);
                }
                else if(role)
                {
                    if(hot||focus)ink.Round(0,0,w,h,8,hot?Hover:White,focus?Ring:Hover);
                    int y=(h-17)/2;int cb=disabled?0xe7e4eb:checkedRole?Accent:White;
                    ink.Round(2,y,17,17,4,cb,disabled?Edge:checkedRole?Accent:0xa397af);
                    if(checkedRole){ink.Line(5.8f,y+8.5f,9,y+11.6f,White,1.7f);ink.Line(9,y+11.6f,15,y+5.9f,White,1.7f);}
                    Text(item.dc,labels[id],26,0,w-26,h,normal,text);
                }
                else
                {
                    ink.Round(.5f,.5f,w-1,h-1,segment?8:11,fill,active&&!disabled?0xcfbfdc:edge);
                    if(id==Op)
                    {
                        Text(item.dc,labels[id],11,0,w-40,h,normal,text);
                        float cx=w-16f,cy=h*.5f,dy=menu?-2f:2f;
                        ink.Line(cx-4,cy-dy,cx,cy+dy,text,1.6f);ink.Line(cx,cy+dy,cx+4,cy-dy,text,1.6f);
                    }
                    else Text(item.dc,labels[id],3,0,w-6,h,segment||id==Apply||id==Close&&report!=null?bold:normal,text,0x8825);
                }
            }
        }


        private int wheelDelta,scrollAnchor,scrollStart;
        private bool scrolling;
        private void Wheel(IntPtr w)
        {
            if(report!=null||menu)return;
            wheelDelta+=unchecked((short)(w.ToInt64()>>16));
            int steps=wheelDelta/120;wheelDelta%=120;if(steps!=0)ScrollTo(scroll-steps*46);
        }
        private void Command(IntPtr w,IntPtr child)
        {
            int id=(int)(w.ToInt64()&65535),notification=(int)((w.ToInt64()>>16)&65535);
            if(!controls.ContainsKey(id)||controls[id]!=child)return;
            if(id==CountX||id==CountY)
            {
                if(notification==0x300&&!working&&job!=null){note="";Sync();}
                return;
            }
            if(id==Options||id==TextReport)return;
            if(notification==0)Queue(id);
        }
        private IntPtr ChildMessages(IntPtr h,uint msg,IntPtr w,IntPtr l,UIntPtr ident,UIntPtr data)
        {
            try
            {
                int id=(int)ident.ToUInt32();
                if(msg==0x82){RemoveWindowSubclass(h,childHandler,ident);return DefSubclassProc(h,msg,w,l);}
                if(done)return DefSubclassProc(h,msg,w,l);
                if(h==body)
                {
                    if(msg==0x318){Surface(w,true);return IntPtr.Zero;}
                    if(msg==0xf){Paint(h,true);return IntPtr.Zero;}
                    if(msg==0x14)return (IntPtr)1;
                    if(msg==0x111){Command(w,l);return IntPtr.Zero;}
                    if(msg==0x2b){DrawControl(l);return (IntPtr)1;}
                    if(msg==0x133||msg==0x138){SetTextColor(w,Colour(Ink));SetBkColor(w,Colour(White));return brush;}
                    if(msg==0x201)
                    {
                        CloseMenu(false);
                        if(report==null&&viewportH<ContentHeight&&Dip(unchecked((short)l.ToInt64()),dpi)>bodyW-16)
                        {scrolling=true;scrollAnchor=Dip(unchecked((short)(l.ToInt64()>>16)),dpi);scrollStart=scroll;SetCapture(h);return IntPtr.Zero;}
                    }
                    if(msg==0x200&&scrolling)
                    {
                        int y=Dip(unchecked((short)(l.ToInt64()>>16)),dpi);
                        ScrollTo(scrollStart+(y-scrollAnchor)*ContentHeight/Math.Max(1,viewportH-12));return IntPtr.Zero;
                    }
                    if(msg==0x202&&scrolling){scrolling=false;ReleaseCapture();return IntPtr.Zero;}
                    if(msg==0x215)scrolling=false;
                }
                if(msg==0x20a&&report==null&&id!=Options){Wheel(w);return IntPtr.Zero;}
                if(id==CountX||id==CountY)
                {
                    if(msg==0x201){editStart=unchecked((short)l.ToInt64());editDragged=false;}
                    if(msg==0x200&&(w.ToInt64()&1)!=0&&Math.Abs(unchecked((short)l.ToInt64())-editStart)>Px(3,dpi))editDragged=true;
                    if(msg==0x7||msg==0x202&&!editDragged)
                    {IntPtr result=DefSubclassProc(h,msg,w,l);SelectAll(h);InvalidateRect(body,IntPtr.Zero,false);return result;}
                    if(msg==0x8)InvalidateRect(body,IntPtr.Zero,false);
                }
                if(id==Options&&msg==0x202)
                {
                    IntPtr hit=SendMessageW(h,0x1a9,IntPtr.Zero,l);
                    IntPtr result=DefSubclassProc(h,msg,w,l);
                    if((hit.ToInt64()>>16)==0)Queue(Options);
                    return result;
                }
                if(id!=1&&id!=CountX&&id!=CountY&&id!=TextReport&&id!=Options)
                {
                    if(msg==0x200&&buttonHover!=id)
                    {
                        int previous=buttonHover;buttonHover=id;
                        var track=new Track{Size=(uint)Marshal.SizeOf(typeof(Track)),Flags=2,Window=h};TrackMouseEvent(ref track);
                        if(controls.ContainsKey(previous))InvalidateRect(controls[previous],IntPtr.Zero,false);
                        InvalidateRect(h,IntPtr.Zero,false);
                    }
                    if(msg==0x2a3&&buttonHover==id){buttonHover=0;InvalidateRect(h,IntPtr.Zero,false);}
                    if(msg==0x7||msg==0x8)InvalidateRect(h,IntPtr.Zero,false);
                }
            }
            catch(Exception e){Fatal(e);}
            return DefSubclassProc(h,msg,w,l);
        }
        private void Fatal(Exception e){if(fatal==null)fatal=e;if(window!=IntPtr.Zero)PostMessageW(window,0,IntPtr.Zero,IntPtr.Zero);}
        private void FitFrame()
        {
            Rect b;if(visible&&GetWindowRect(window,out b))frame.Fit(window,b.W,b.H,Math.Max(2,Px(22,dpi)),0xcfcad8);
        }
        private IntPtr Handle(IntPtr hwnd,uint msg,IntPtr w,IntPtr l)
        {
            try
            {
                if(msg==0x83){SetWindowLongPtrW(hwnd,0,IntPtr.Zero);return (IntPtr)1;}
                if(msg==0x110){window=hwnd;return IntPtr.Zero;}
                if(msg==2){done=true;return IntPtr.Zero;}
                if(done||window==IntPtr.Zero)return IntPtr.Zero;
                if(msg==ActivatePanel)
                {
                    if(visible&&!working&&NxIsForeground()&&!IsChild(window,GetFocus()))
                    {SetActiveWindow(window);SetFocus(window);}
                    return (IntPtr)1;
                }
                if(msg==Boot){BootJob();return (IntPtr)1;}
                if(msg==Run){Action();return (IntPtr)1;}
                if(msg==0x318&&body!=IntPtr.Zero){Surface(w,false);return (IntPtr)1;}
                if(msg==0xf&&body!=IntPtr.Zero){Paint(window,false);SetWindowLongPtrW(hwnd,0,IntPtr.Zero);return (IntPtr)1;}
                if(msg==0x14){SetWindowLongPtrW(hwnd,0,(IntPtr)1);return (IntPtr)1;}
                if(msg==0x2b){DrawControl(l);return (IntPtr)1;}
                if(msg==0x111){Command(w,l);return (IntPtr)1;}
                if(msg==0x10){if(!working)done=true;return (IntPtr)1;}
                if(msg==0x20a){Wheel(w);return (IntPtr)1;}
                if(msg==0x18){frame.Show(visible&&w!=IntPtr.Zero);return IntPtr.Zero;}
                if(msg==3||msg==0x47){if(visible)frame.Move(hwnd);return IntPtr.Zero;}
                if(msg==5){Layout();if(!manualSize)FitFrame();else SetTimer(window,(UIntPtr)24,24,IntPtr.Zero);return IntPtr.Zero;}
                if(msg==0x113&&w.ToInt64()==24){KillTimer(window,(UIntPtr)24);FitFrame();return (IntPtr)1;}
                if(msg==0x231){manualSize=GetWindowRect(window,out dragStart);return IntPtr.Zero;}
                if(msg==0x232)
                {
                    Rect b;if(manualSize&&GetWindowRect(window,out b)&&(b.W!=dragStart.W||b.H!=dragStart.H))
                    {wantedW=Dip(b.W,dpi);wantedH=Dip(b.H,dpi);WindowSize.Write(report!=null,wantedW,wantedH);}
                    manualSize=false;FitFrame();return IntPtr.Zero;
                }
                if(msg==0x2e0&&visible)
                {
                    dpi=(int)(w.ToInt64()&65535);RefreshFonts();
                    Rect b=(Rect)Marshal.PtrToStructure(l,typeof(Rect));b=Bounds(true,b);
                    SetWindowPos(window,IntPtr.Zero,b.left,b.top,b.W,b.H,0x14);Layout();FitFrame();return (IntPtr)1;
                }
                if(msg==0x24&&visible){Limits(l);return (IntPtr)1;}
                if(msg==0x84&&visible)
                {
                    Rect b;GetWindowRect(hwnd,out b);int x=unchecked((short)l.ToInt64())-b.left,y=unchecked((short)(l.ToInt64()>>16))-b.top;
                    int m=Px(6,dpi);int hit=x<m?(y<m?13:y>=b.H-m?16:10):x>=b.W-m?(y<m?14:y>=b.H-m?17:11):y<m?12:y>=b.H-m?15:y<Px(43,dpi)?2:1;
                    SetWindowLongPtrW(hwnd,0,(IntPtr)hit);return (IntPtr)1;
                }
            }
            catch(Exception e){Fatal(e);}
            return IntPtr.Zero;
        }
        [StructLayout(LayoutKind.Sequential)] private struct DrawInfo{internal uint type,id,item,action,state;internal IntPtr child,dc;internal Rect bounds;internal UIntPtr data;}
        [StructLayout(LayoutKind.Sequential)] private struct GraphicsStartup{internal uint Version;internal IntPtr Debug;internal int NoThread,NoCodecs;}
        [StructLayout(LayoutKind.Sequential)] private struct Track{internal uint Size,Flags;internal IntPtr Window;internal uint Time;}
        [StructLayout(LayoutKind.Sequential)] private struct PaintData{internal IntPtr dc;internal int erase;internal Rect bounds;internal int restore,update;[MarshalAs(UnmanagedType.ByValArray,SizeConst=32)]internal byte[] reserved;}
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]private delegate IntPtr DialogProc(IntPtr hwnd,uint msg,IntPtr w,IntPtr l);
        [UnmanagedFunctionPointer(CallingConvention.Winapi)]private delegate IntPtr ChildProc(IntPtr hwnd,uint msg,IntPtr w,IntPtr l,UIntPtr id,UIntPtr data);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool RedrawWindow(IntPtr h,IntPtr rect,IntPtr region,uint flags);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll",ExactSpelling=true)]private static extern uint GetWindowThreadProcessId(IntPtr h,out uint process);
        [DllImport("comctl32.dll",ExactSpelling=true)]private static extern bool SetWindowSubclass(IntPtr h,ChildProc cb,UIntPtr id,UIntPtr data);
        [DllImport("comctl32.dll",ExactSpelling=true)]private static extern bool RemoveWindowSubclass(IntPtr h,ChildProc cb,UIntPtr id);
        [DllImport("comctl32.dll",ExactSpelling=true)]private static extern IntPtr DefSubclassProc(IntPtr h,uint m,IntPtr w,IntPtr l);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr BeginPaint(IntPtr h,out PaintData data);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool EndPaint(IntPtr h,ref PaintData data);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr SetCapture(IntPtr h);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool TrackMouseEvent(ref Track track);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern IntPtr CreateCompatibleBitmap(IntPtr dc,int w,int h);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern bool BitBlt(IntPtr dest,int x,int y,int w,int h,IntPtr source,int sx,int sy,uint mode);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern IntPtr GetStockObject(int id);
        [DllImport("gdi32.dll",ExactSpelling=true)]private static extern uint SetDCBrushColor(IntPtr dc,uint color);
        [DllImport("user32.dll",EntryPoint="SendMessageW",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern IntPtr SendString(IntPtr h,uint m,IntPtr w,string s);


        private static class WindowSize
        {
            // One packed size per user, machine and window.
            private const string PathKey=@"Software\NXOpen-Scripts\PATTERN_CURVE";
            private static string Value(bool report) { return (report ? "ReportSizeDip-" : "WindowSizeDip-") + Environment.MachineName; }
            private static readonly IntPtr User=(IntPtr)unchecked((int)0x80000001);
            internal static bool Read(bool report,out int w,out int h){
                uint data=0,bytes=4,type;bool ok=RegGetValueW(User,PathKey,Value(report),16,out type,ref data,ref bytes)==0&&bytes==4;
                w=(int)(data&65535);h=(int)(data>>16);return ok&&w>=420&&h>=290&&w<=16384&&h<=16384;
            }
            internal static void Write(bool report,int w,int h){
                if(w<420||h<290||w>16384||h>16384)return;uint data=(uint)w|((uint)h<<16);
                RegSetKeyValueW(User,PathKey,Value(report),4,ref data,4); // Preferences are optional on locked-down PCs.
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
            int x=Math.Max(area.left,Math.Min(area.right-w,hasAnchor?a.left:a.right-w-Px(20,dpi)));
            int y=Math.Max(area.top,Math.Min(area.bottom-h,hasAnchor?a.top:a.top+(a.H-h)/2));
            return new Rect{left=x,top=y,right=x+w,bottom=y+h};
        }
        private void Limits(IntPtr l)
        {
            var limits=(MinMax)Marshal.PtrToStructure(l,typeof(MinMax));var area=Work(MonitorFromWindow(window,2));
            limits.minSize.X=Math.Min(area.W,Px(420,dpi));limits.minSize.Y=Math.Min(area.H,Px(290,dpi));
            limits.maxSize.X=area.W;limits.maxSize.Y=area.H;Marshal.StructureToPtr(limits,l,false);
        }
        private bool CopyText(string text)
        {
            if(!OpenClipboard(window))return false;IntPtr mem=IntPtr.Zero;
            try{byte[] raw=Encoding.Unicode.GetBytes((text??"")+"\0");mem=GlobalAlloc(2,(UIntPtr)(uint)raw.Length);if(mem==IntPtr.Zero)return false;
                IntPtr addr=GlobalLock(mem);if(addr==IntPtr.Zero)return false;try{Marshal.Copy(raw,0,addr,raw.Length);}finally{GlobalUnlock(mem);}
                if(!EmptyClipboard()||SetClipboardData(13,mem)==IntPtr.Zero)return false;
                mem=IntPtr.Zero;return true;
            }finally{if(mem!=IntPtr.Zero)GlobalFree(mem);CloseClipboard();}
        }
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
        [StructLayout(LayoutKind.Sequential)] private struct Msg {internal IntPtr hwnd;internal uint message;internal IntPtr wParam,lParam;internal uint time;internal PixelPoint pt;internal uint priv;}
        [StructLayout(LayoutKind.Sequential)] private struct MinMax {internal PixelPoint reserved,max,maxPos,minSize,maxSize;}
        [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern int GetMessageW(out Msg msg,IntPtr hwnd,uint first,uint last);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool TranslateMessage(ref Msg msg);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr DispatchMessageW(ref Msg msg);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern void PostQuitMessage(int code);

        [DllImport("user32.dll",ExactSpelling=true)]private static extern IntPtr MonitorFromRect(ref Rect b,uint flags);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool EnableWindow(IntPtr hwnd,bool enable);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern bool IsWindow(IntPtr hwnd);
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
        [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern bool CloseClipboard();
        [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern bool EmptyClipboard();
        [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr SetClipboardData(uint format,IntPtr data);
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr GlobalAlloc(uint flags,UIntPtr bytes);
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr GlobalLock(IntPtr h);
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]private static extern bool GlobalUnlock(IntPtr h);
        [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true)]private static extern IntPtr GlobalFree(IntPtr h);
        [DllImport("user32.dll",ExactSpelling=true,CharSet=CharSet.Unicode)]private static extern bool SetWindowTextW(IntPtr window,string text);
        [DllImport("gdi32.dll")]private static extern IntPtr CreateSolidBrush(uint c);
        [DllImport("gdi32.dll")]private static extern uint SetTextColor(IntPtr dc,uint c);
        [DllImport("gdi32.dll")]private static extern uint SetBkColor(IntPtr dc,uint c);
        [DllImport("gdi32.dll")]private static extern int SetBkMode(IntPtr dc,int mode);
        [DllImport("user32.dll",ExactSpelling=true)]private static extern int FillRect(IntPtr dc,ref Rect rect,IntPtr brush);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]private static extern int DrawTextW(IntPtr dc,string text,int length,ref Rect box,uint flags);
        [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]private static extern int GetWindowTextW(IntPtr w,StringBuilder text,int count);
        [DllImport("gdi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]private static extern IntPtr CreateFontW(int h,int w,int esc,int angle,int weight,uint italic,uint underline,uint strike,uint charset,uint op,uint clip,uint quality,uint pitch,string name);
    private sealed class VectorInk : IDisposable
    {
        private IntPtr graphics, pen, brush;
        internal static void Check(int status)
        {
            if (status != 0)
                throw new InvalidOperationException("Ошибка отрисовки окна Windows (" + status + ").");
        }
        internal VectorInk(IntPtr dc, double scale)
        {
            try
            {
                Check(GdipCreateFromHDC(dc, out graphics));
                Check(GdipSetPageUnit(graphics, 2)); // UnitPixel
                Check(GdipSetSmoothingMode(graphics, 4));
                Check(GdipScaleWorldTransform(graphics, (float)scale, (float)scale, 0));
                Check(GdipCreatePen1(-1, 1, 0, out pen));
                Check(GdipSetPenLineJoin(pen, 2));
                Check(GdipSetPenStartCap(pen, 2));
                Check(GdipSetPenEndCap(pen, 2));
                Check(GdipCreateSolidFill(-1, out brush));
            }
            catch
            {
                Dispose();
                throw;
            }
        }
        public void Dispose()
        {
            if (brush != IntPtr.Zero)
            {
                GdipDeleteBrush(brush);
                brush = IntPtr.Zero;
            }

            if (pen != IntPtr.Zero)
            {
                GdipDeletePen(pen);
                pen = IntPtr.Zero;
            }

            if (graphics != IntPtr.Zero)
            {
                GdipDeleteGraphics(graphics);
                graphics = IntPtr.Zero;
            }
        }
        private static int Argb(int color)
        {
            return unchecked((int)0xff000000) | color;
        }
        private void Pen(int color, float width)
        {
            Check(GdipSetPenColor(pen, Argb(color)));
            Check(GdipSetPenWidth(pen, width));
        }
        internal void Line(float x, float y, float endX, float endY, int color, float width)
        {
            Pen(color, width);
            Check(GdipDrawLine(graphics, pen, x, y, endX, endY));
        }
        internal void Outline(float[] xy, int color, float width)
        {
            Pen(color, width);
            Check(GdipDrawPolygon(graphics, pen, xy, xy.Length / 2));
        }
        internal void Round(float x, float y, float w, float h, float radius, int fill, int edge)
        {
            x += .5f;
            y += .5f;
            w -= 1;
            h -= 1;
            float d = Math.Min(2 * radius, Math.Min(w, h));
            if (d <= 0)
                return;
            IntPtr path;
            Check(GdipCreatePath(0, out path));
            try
            {
                Check(GdipAddPathArc(path, x, y, d, d, 180, 90));
                Check(GdipAddPathArc(path, x + w - d, y, d, d, 270, 90));
                Check(GdipAddPathArc(path, x + w - d, y + h - d, d, d, 0, 90));
                Check(GdipAddPathArc(path, x, y + h - d, d, d, 90, 90));
                Check(GdipClosePathFigure(path));
                if (fill >= 0)
                {
                    Check(GdipSetSolidFillColor(brush, Argb(fill)));
                    Check(GdipFillPath(graphics, brush, path));
                }

                Pen(edge, 1);
                Check(GdipDrawPath(graphics, pen, path));
            }
            finally
            {
                GdipDeletePath(path);
            }
        }
        internal void Ellipse(float x, float y, float diameter, int fill, int edge, float width)
        {
            float inset = width / 2, d = diameter - width;
            if (fill >= 0)
            {
                Check(GdipSetSolidFillColor(brush, Argb(fill)));
                Check(GdipFillEllipse(graphics, brush, x + inset, y + inset, d, d));
            }

            Pen(edge, width);
            Check(GdipDrawEllipse(graphics, pen, x + inset, y + inset, d, d));
        }
    }

        [DllImport("gdiplus.dll",ExactSpelling=true)] private static extern int GdiplusStartup(out UIntPtr token,ref GraphicsStartup input,IntPtr output);
        [DllImport("gdiplus.dll",ExactSpelling=true)] private static extern void GdiplusShutdown(UIntPtr token);
        [DllImport("gdiplus.dll")] private static extern int GdipCreateFromHDC(IntPtr dc,out IntPtr g);
        [DllImport("gdiplus.dll")] private static extern int GdipDeleteGraphics(IntPtr g);
        [DllImport("gdiplus.dll")] private static extern int GdipSetPageUnit(IntPtr g,int unit);
        [DllImport("gdiplus.dll")] private static extern int GdipSetSmoothingMode(IntPtr g,int mode);
        [DllImport("gdiplus.dll")] private static extern int GdipScaleWorldTransform(IntPtr g,float sx,float sy,int order);
        [DllImport("gdiplus.dll")] private static extern int GdipCreatePen1(int argb,float width,int unit,out IntPtr pen);
        [DllImport("gdiplus.dll")] private static extern int GdipDeletePen(IntPtr pen);
        [DllImport("gdiplus.dll")] private static extern int GdipSetPenWidth(IntPtr pen,float width);
        [DllImport("gdiplus.dll")] private static extern int GdipSetPenColor(IntPtr pen,int color);
        [DllImport("gdiplus.dll")] private static extern int GdipSetPenLineJoin(IntPtr pen,int join);
        [DllImport("gdiplus.dll")] private static extern int GdipSetPenStartCap(IntPtr pen,int cap);
        [DllImport("gdiplus.dll")] private static extern int GdipSetPenEndCap(IntPtr pen,int cap);
        [DllImport("gdiplus.dll")] private static extern int GdipCreateSolidFill(int argb,out IntPtr brush);
        [DllImport("gdiplus.dll")] private static extern int GdipSetSolidFillColor(IntPtr brush,int argb);
        [DllImport("gdiplus.dll")] private static extern int GdipDeleteBrush(IntPtr brush);
        [DllImport("gdiplus.dll")] private static extern int GdipDrawLine(IntPtr g,IntPtr pen,float x,float y,float x2,float y2);
        [DllImport("gdiplus.dll")] private static extern int GdipDrawPolygon(IntPtr g,IntPtr pen,[In] float[] xy,int points);
        [DllImport("gdiplus.dll")] private static extern int GdipCreatePath(int fillMode,out IntPtr path);
        [DllImport("gdiplus.dll")] private static extern int GdipAddPathArc(IntPtr path,float x,float y,float w,float h,float start,float sweep);
        [DllImport("gdiplus.dll")] private static extern int GdipClosePathFigure(IntPtr path);
        [DllImport("gdiplus.dll")] private static extern int GdipFillPath(IntPtr g,IntPtr brush,IntPtr path);
        [DllImport("gdiplus.dll")] private static extern int GdipDrawPath(IntPtr g,IntPtr pen,IntPtr path);
        [DllImport("gdiplus.dll")] private static extern int GdipDeletePath(IntPtr path);
        [DllImport("gdiplus.dll")] private static extern int GdipFillEllipse(IntPtr g,IntPtr brush,float x,float y,float w,float h);
        [DllImport("gdiplus.dll")] private static extern int GdipDrawEllipse(IntPtr g,IntPtr pen,float x,float y,float w,float h);
    }
    // IDWriteTextLayout calls this standard Windows interface after shaping the text.
    // Pixel snapping and glyph rendering share physical-pixel coordinates.
    [StructLayout(LayoutKind.Sequential)]
    public struct LabelTransform
    {
        public float XX, XY, YX, YY, X, Y;
    }

    [ComVisible(true), Guid("EF8A8135-5CC6-45FE-8825-C5A0724EB819"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface ILabelRenderer
    {
        [PreserveSig]
        int IsPixelSnappingDisabled(IntPtr context, out int disabled);
        [PreserveSig]
        int GetCurrentTransform(IntPtr context, out LabelTransform matrix);
        [PreserveSig]
        int GetPixelsPerDip(IntPtr context, out float pixelsPerDip);
        [PreserveSig]
        int DrawGlyphRun(IntPtr context, float x, float y, int measuring, IntPtr run, IntPtr description, IntPtr effect);
        [PreserveSig]
        int DrawUnderline(IntPtr context, float x, float y, IntPtr underline, IntPtr effect);
        [PreserveSig]
        int DrawStrikethrough(IntPtr context, float x, float y, IntPtr strike, IntPtr effect);
        [PreserveSig]
        int DrawInlineObject(IntPtr context, float x, float y, IntPtr item, int sideways, int rtl, IntPtr effect);
    }

    // The journal compiler has no DirectWrite wrapper. Bind the small subset of the
    // dwrite.h COM interfaces used here, retaining native ownership explicitly.
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class LabelPainter : ILabelRenderer, IDisposable
    {
        private struct LayoutKey : IEquatable<LayoutKey>
        {
            internal IntPtr Font;
            internal string Text;
            internal int Width, Height;
            internal uint Alignment;
            public bool Equals(LayoutKey other)
            {
                return Font == other.Font && Text == other.Text && Width == other.Width &&
                    Height == other.Height && Alignment == other.Alignment;
            }

            public override bool Equals(object value)
            {
                return value is LayoutKey && Equals((LayoutKey)value);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = Font.GetHashCode() * 31 + Text.GetHashCode();
                    return ((hash * 31 + Width) * 31 + Height) * 31 + (int)Alignment;
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Trimming
        {
            internal int Granularity, Delimiter, Count;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct LogFont
        {
            internal int Height, Width, Escapement, Orientation, Weight;
            internal byte Italic, Underline, Strike, Charset, OutputPrecision, ClipPrecision, Quality, Pitch;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            internal string Family;
        }

        [DllImport("dwrite.dll", ExactSpelling = true)]
        private static extern int DWriteCreateFactory(int kind, ref Guid iid, out IntPtr factory);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern int GetObjectW(IntPtr handle, int size, out LogFont font);
        [DllImport("gdi32.dll")]
        private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);
        [DllImport("gdi32.dll")]
        private static extern bool GdiFlush();

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int GetInterface(IntPtr self, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int NewTarget(IntPtr self, IntPtr dc, uint w, uint h, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate IntPtr GetDc(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int ResizeTarget(IntPtr self, uint w, uint h);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetScale(IntPtr self, float scale);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int NewParams(IntPtr self, float gamma, float contrast, float clearType, int geometry, int mode, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
        private delegate int NewFormat(IntPtr self, string family, IntPtr collection, int weight, int style,
            int stretch, float size, string locale, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
        private delegate int NewLayout(IntPtr self, string text, int length, IntPtr format, float width, float height,
            float pixelsPerDip, IntPtr transform, int useNatural, out IntPtr value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetValue(IntPtr self, int value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int NewEllipsis(IntPtr self, IntPtr format, out IntPtr sign);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int SetTrimming(IntPtr self, ref Trimming trimming, IntPtr sign);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int PaintLayout(IntPtr self, IntPtr context, IntPtr renderer, float x, float y);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int PaintRun(IntPtr self, float x, float y, int measuring, IntPtr run, IntPtr parameters, int colour, IntPtr bounds);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate int PaintInline(IntPtr self, IntPtr context, IntPtr renderer, float x, float y, int sideways, int rtl, IntPtr effect);

        private readonly Dictionary<IntPtr, IntPtr> formats = new Dictionary<IntPtr, IntPtr>();
        private readonly Dictionary<LayoutKey, IntPtr> layouts = new Dictionary<LayoutKey, IntPtr>();
        private IntPtr factory, target, parameters, renderer, memory;
        private NewLayout createLayout;
        private PaintLayout paintLayout;
        private PaintRun paintRun;
        private int bufferWidth, bufferHeight, ink;
        private bool unavailable;
        private const uint SrcCopy = 0x00cc0020;

        private static T Method<T>(IntPtr instance, int slot)
            where T : class
        {
            IntPtr address = Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address, typeof(T));
        }

        private static void Release(ref IntPtr value)
        {
            if (value != IntPtr.Zero)
                Marshal.Release(value);
            value = IntPtr.Zero;
        }

        private bool Initialize(IntPtr dc)
        {
            if (unavailable || renderer != IntPtr.Zero)
                return !unavailable;
            IntPtr gdiInterop = IntPtr.Zero;
            try
            {
                Guid iid = new Guid("B859EE5A-D838-4B5B-A2E8-1ADC7D93DB48");
                if (DWriteCreateFactory(0, ref iid, out factory) < 0 ||
                    Method<GetInterface>(factory, 17)(factory, out gdiInterop) < 0 || // GetGdiInterop
                    Method<NewTarget>(gdiInterop, 7)(gdiInterop, dc, 1, 1, out target) < 0 || // CreateBitmapRenderTarget
                    Method<SetScale>(target, 6)(target, 1) < 0) // SetPixelsPerDip
                    return false;
                // Flat pixel geometry and zero ClearType level give neutral edges on
                // RGB and BGR displays. GDI natural grid fitting keeps stems defined.
                if (Method<NewParams>(factory, 12)(factory, 1.8f, 1.0f, 0, 0, 3, out parameters) < 0)
                    return false;
                createLayout = Method<NewLayout>(factory, 19); // IDWriteFactory::CreateGdiCompatibleTextLayout
                paintRun = Method<PaintRun>(target, 3); // IDWriteBitmapRenderTarget::DrawGlyphRun
                renderer = Marshal.GetComInterfaceForObject(this, typeof(ILabelRenderer));
                return true;
            }
            catch (DllNotFoundException)
            {
                return false;
            }
            catch (PlatformNotSupportedException)
            {
                return false;
            }
            catch (COMException)
            {
                return false;
            }
            finally
            {
                Release(ref gdiInterop);
                if (renderer == IntPtr.Zero)
                {
                    Dispose();
                    unavailable = true;
                }
            }
        }

        private bool SizeBuffer(int width, int height)
        {
            if (width <= bufferWidth && height <= bufferHeight)
                return true;
            int w = Math.Max(width, bufferWidth), h = Math.Max(height, bufferHeight);
            if (Method<ResizeTarget>(target, 10)(target, (uint)w, (uint)h) < 0)
                return false;
            memory = Method<GetDc>(target, 4)(target);
            if (memory == IntPtr.Zero)
                return false;
            bufferWidth = w;
            bufferHeight = h;
            return true;
        }

        private IntPtr Format(IntPtr font)
        {
            IntPtr format;
            if (formats.TryGetValue(font, out format))
                return format;
            LogFont info;
            if (GetObjectW(font, Marshal.SizeOf(typeof(LogFont)), out info) == 0)
                return IntPtr.Zero;
            string locale = CultureInfo.CurrentUICulture.Name;
            if (Method<NewFormat>(factory, 15)(factory, info.Family, IntPtr.Zero, info.Weight, info.Italic == 0 ? 0 : 2,
                5, Math.Abs(info.Height), locale.Length == 0 ? "en-US" : locale, out format) < 0)
                return IntPtr.Zero;
            IntPtr sign = IntPtr.Zero;
            try
            {
                Trimming trim = new Trimming { Granularity = 1 }; // character granularity
                if (Method<SetValue>(format, 4)(format, 2) < 0 || // vertical center
                    Method<SetValue>(format, 5)(format, 1) < 0 || // single line
                    Method<NewEllipsis>(factory, 20)(factory, format, out sign) < 0 ||
                    Method<SetTrimming>(format, 9)(format, ref trim, sign) < 0)
                    return IntPtr.Zero;
                IntPtr cached = format;
                formats.Add(font, cached);
                format = IntPtr.Zero;
                return cached;
            }
            finally
            {
                Release(ref sign);
                Release(ref format);
            }
        }

        private IntPtr Layout(LayoutKey key)
        {
            IntPtr layout;
            if (layouts.TryGetValue(key, out layout))
                return layout;
            IntPtr format = Format(key.Font);
            if (format == IntPtr.Zero || createLayout(factory, key.Text, key.Text.Length, format, key.Width,
                key.Height, 1, IntPtr.Zero, 1, out layout) < 0)
                return IntPtr.Zero;
            int alignment = key.Alignment == 1 ? 2 : key.Alignment == 2 ? 1 : 0;
            if (Method<SetValue>(layout, 3)(layout, alignment) < 0)
            {
                Release(ref layout);
                return IntPtr.Zero;
            }

            if (layouts.Count >= 160)
                ClearLayouts();
            layouts.Add(key, layout);
            if (paintLayout == null)
                paintLayout = Method<PaintLayout>(layout, 58); // IDWriteTextLayout::Draw
            return layout;
        }

        internal bool Draw(IntPtr dc, IntPtr font, string text, int left, int top, int w, int h, int colour, uint align)
        {
            if (String.IsNullOrEmpty(text) || w <= 0 || h <= 0)
                return true;
            if (!Initialize(dc) || !SizeBuffer(w, h))
                return false;
            IntPtr layout = Layout(new LayoutKey { Font = font, Text = text, Width = w, Height = h, Alignment = align });
            if (layout == IntPtr.Zero || !BitBlt(memory, 0, 0, w, h, dc, left, top, SrcCopy))
                return false;
            // The bitmap target writes into the DIB also used by GDI. Synchronize the
            // copy and render directly at device resolution before copying it back.
            GdiFlush();
            ink = colour;
            return paintLayout(layout, IntPtr.Zero, renderer, 0, 0) >= 0 &&
                BitBlt(dc, left, top, w, h, memory, 0, 0, SrcCopy);
        }

        public int IsPixelSnappingDisabled(IntPtr context, out int disabled)
        {
            disabled = 0;
            return 0;
        }

        public int GetPixelsPerDip(IntPtr context, out float value)
        {
            value = 1;
            return 0;
        }

        public int GetCurrentTransform(IntPtr context, out LabelTransform matrix)
        {
            matrix = new LabelTransform
            {
                XX = 1,
                YY = 1
            };
            return 0;
        }

        public int DrawGlyphRun(IntPtr context, float x, float y, int measuring, IntPtr run, IntPtr description, IntPtr effect)
        {
            return paintRun(target, x, y, measuring, run, parameters, ink, IntPtr.Zero);
        }

        public int DrawInlineObject(IntPtr context, float x, float y, IntPtr item, int sideways, int rtl, IntPtr effect)
        {
            if (item == IntPtr.Zero)
                return unchecked((int)0x80070057);
            return Method<PaintInline>(item, 3)(item, context, renderer, x, y, sideways, rtl, effect);
        }

        // These labels have no underline or strikethrough ranges.
        public int DrawUnderline(IntPtr context, float x, float y, IntPtr underline, IntPtr effect)
        {
            return 0;
        }

        public int DrawStrikethrough(IntPtr context, float x, float y, IntPtr strike, IntPtr effect)
        {
            return 0;
        }

        private void ClearLayouts()
        {
            foreach (IntPtr layout in layouts.Values)
                Marshal.Release(layout);
            layouts.Clear();
        }

        public void Dispose()
        {
            ClearLayouts();
            foreach (IntPtr format in formats.Values)
                Marshal.Release(format);
            formats.Clear();
            Release(ref renderer);
            Release(ref target);
            Release(ref parameters);
            Release(ref factory);
            memory = IntPtr.Zero;
            bufferWidth = 0;
            bufferHeight = 0;
            paintLayout = null;
            paintRun = null;
            createLayout = null;
        }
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
    internal readonly List<Curve> Sources = new List<Curve>();
    internal readonly Point3d?[] Points = new Point3d?[3];
    private int lastPlaneMethod;
    internal PlanarBoundaryPlane Plane;
    internal int Selected = -1;
    internal bool HasPart, HasBlank, Finished, UndoUncertain;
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
        var builder = Part.CAMSetup.CAMOperationCollection.CreateBuilder(knownOperations[index]);
        try
        {
            HasPart = PatternEngine.BoundaryFor(builder, true) != null;
            HasBlank = PatternEngine.BoundaryFor(builder, false) != null;
            Note = HasPart || HasBlank ? "" : "В этой операции NX не предоставляет Part Boundaries или Blank Boundaries. Выберите другую операцию.";
        }
        finally { builder.Destroy(); }
    }

    internal bool PickCurves()
    {
        List<Curve> fresh;
        using (var picker = new CurvePicker(Part,PATTERN_CURVE.Title + " — Исходные кривые"))
            fresh = picker.Open();
        if (fresh == null) return false;
        if (fresh.Count == 0)
        {
            Note = "Кривые не выбраны. " + (Sources.Count == 0 ? "Укажите кривые в NX и нажмите ОК." : "Прежний набор сохранён.");
            return false;
        }
        Sources.Clear();
        Sources.AddRange(fresh);
        return true;
    }

    internal bool PickPoint(int index)
    {
        string[] prompts = { "Укажите общую начальную точку.", "Укажите следующую точку по X от начала.", "Укажите следующую точку по Y от начала." };
        Session.UndoMarkId id = Session.SetUndoMark(Session.MarkVisibility.Invisible, "Выбор опорной точки");
        Point3d? next = null;
        try
        {
            Tag point = Tag.Null;
            double[] xyz = new double[3];
            int answer;
            UFUi.PointBaseMethod method = UFUi.PointBaseMethod.PointInferred;
            Uf.Ui.PointConstruct(prompts[index] + " — " + PATTERN_CURVE.Title, ref method, out point, xyz, out answer);
            if (answer == UFConstants.UF_UI_OK) next = new Point3d(xyz[0], xyz[1], xyz[2]);
            else if (answer != UFConstants.UF_UI_CANCEL && answer != UFConstants.UF_UI_BACK)
                throw new InvalidOperationException("Конструктор точки вернул код " + answer + ".");
        }
        finally { Session.UndoToMark(id, null); Session.DeleteUndoMark(id, null); }
        if (next.HasValue) Points[index] = next;
        return next.HasValue;
    }

    internal bool PickPlane()
    {
        var selected = PlanarBoundaryPlane.Choose(Session, Part, Uf, ref lastPlaneMethod, Plane);
        if (selected == null) return false;
        Plane = selected;
        return true;
    }
}

internal static class PatternEngine
{
    internal static string P(Point3d value)
    {
        return String.Format(CultureInfo.CurrentCulture, "({0:0.###}, {1:0.###}, {2:0.###})", value.X, value.Y, value.Z);
    }
    internal static V AsV(Point3d p) { return new V(p.X, p.Y, p.Z); }
    private static V Offset(V x, V y, int i, int j)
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

    private sealed class Source
    {
        internal Curve Curve;
        internal int Type, Subtype;
        internal V A, Mid, B;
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
        internal string Mode { get { return Tanto ? "TANTO" : "ON"; } }
        internal BoundarySet.ToolPositionTypes Position { get { return Tanto ? BoundarySet.ToolPositionTypes.Contact : BoundarySet.ToolPositionTypes.On; } }
        internal bool MatchesPosition(BoundarySet row)
        {
            if (row.ToolPosition != Position)
                return false;
            foreach (var member in row.BoundaryMemberList.GetContents())
            {
                var planar = member as BoundaryMemberSetPlanarMill;
                if (planar != null && planar.ToolPosition != (Tanto ? 1 : 0)) return false;
            }
            return true;
        }
        internal PatternSnapshot.Saved Before, Effective;
        internal readonly Dictionary<string,bool> Expected = new Dictionary<string,bool>();
        internal readonly HashSet<string> Existing = new HashSet<string>();
        internal readonly Dictionary<string,bool> Revise = new Dictionary<string,bool>();
        internal int Reused;
        internal CamMaterialSide MaterialSide;
    }

    private static PatternSnapshot.Saved Effective(UFSession uf, Operation op, Target target)
    {
        var local = target.Before;
        if (!local.Inherited || local.Boundaries.Count != 0) return local;
        var visited = new HashSet<Tag>();
        for (NCGroup parent = op.GetParent(CAMSetup.View.Geometry); parent != null && visited.Add(parent.Tag); parent = parent.GetParent())
        {
            var saved = PatternSnapshot.Read(uf.Cambnd, parent.Tag, target.Kind);
            if (saved.Boundaries.Count > 0) return saved;
            if (!saved.Inherited) break;
        }
        return local;
    }

    private static string Members(BoundarySet row)
    {
        var tags = new List<Tag>();
        foreach (BoundaryMemberSet item in row.BoundaryMemberList.GetContents())
        {
            if (item == null || item.Geometry == null) return null;
            tags.Add(item.Geometry.Tag);
        }
        return tags.Count == 0 ? null : Key(tags);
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
                        || row.BoundaryType != Shape(closed) || (plane != null && !plane.SamePlane(row)) || target.MatchesPosition(row)) continue;
                    if (row.ToolPosition != target.Position) row.ToolPosition = target.Position;
                    foreach (var item in row.BoundaryMemberList.GetContents())
                    {
                        var planar = item as BoundaryMemberSetPlanarMill;
                        if (planar != null && planar.ToolPosition != (target.Tanto ? 1 : 0)) planar.ToolPosition = target.Tanto ? 1 : 0;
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
                if (!target.Enabled || target.Expected.Count + target.Revise.Count == 0)
                {
                    if (!target.Before.SameAs(after)) throw new InvalidOperationException(target.Name + ": изменились прежние границы.");
                    continue;
                }
                var prior = target.Effective.Keys(target.Revise, plane);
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
                    if (!(target.Expected.TryGetValue(key, out closed) || target.Revise.TryGetValue(key,out closed)) || row.BoundaryType != Shape(closed) || !target.MatchesPosition(row) || (plane != null && !plane.SamePlane(row)))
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
                    throw new InvalidOperationException(target.Name + ": NX подтвердил состав кривых, плоскость, тип Open/Closed и положение " + target.Mode + " для " +
                        found.Count + " из " + required.Count + " назначенных границ. Ожидались: " + String.Join(" / ",missing) +
                        ". Прочитаны: " + String.Join(" / ",unmatched) + ".");
                }
            }
        }
        finally { check.Destroy(); }
    }

    internal static void Apply(PatternJob job, int nx, int ny, bool usePart, bool useBlank, bool partTanto = false, bool blankTanto = false)
    {
        job.CheckPart();
        if (job.Finished || job.UndoUncertain) throw new InvalidOperationException("Этот запуск завершён.");
        if (job.Selected < 0 || (!usePart && !useBlank) || usePart && !job.HasPart || useBlank && !job.HasBlank)
            throw new InvalidOperationException("Выберите операцию и доступные наборы границ.");
        if (job.Sources.Count == 0) throw new InvalidOperationException("Сначала выберите исходные кривые.");
        var part = job.Part;
        var uf = job.Uf;
        var op = job.SelectedOperation;
        var log = new StringBuilder(PATTERN_CURVE.Title).AppendLine().AppendLine("Операция: " + op.Name + " [" + op.Tag + "] " + op.GetType().Name);
        var targets = new[] {
            new Target { Name = "Part Boundaries", Kind = CamGeomType.CamPart, Enabled = usePart, Tanto = partTanto },
            new Target { Name = "Blank Boundaries", Kind = CamGeomType.CamBlank, Enabled = useBlank, Tanto = blankTanto }
        };
        var copies = new List<Tag>();
        Session.UndoMarkId mark = default(Session.UndoMarkId);
        bool marked = false;
        try
        {
            job.Stage = "Проверка геометрии массива";
            double tol;
            uf.Modl.AskDistanceToleranceOfPart(part.Tag, out tol);
            if (!(tol > 0) || Double.IsInfinity(tol)) throw new InvalidOperationException("Не удалось прочитать допуск рабочей детали.");
            V dx, dy;
            Steps(job.Points, nx, ny, tol, out dx, out dy);
            if ((long)nx*ny*job.Sources.Count > Int32.MaxValue)
                throw new ArgumentException("Число кривых превышает диапазон NX.");
            log.AppendLine("Массив: " + nx + " × " + ny + " = " + ((long)nx*ny) + " позиций. Исходных кривых: " + job.Sources.Count + ".");
            for (int k=0; k<3; k++) log.AppendLine(new[] {"Начало", "Точка X", "Точка Y"}[k] + ": " +
                (job.Points[k].HasValue ? P(job.Points[k].Value) : "не используется"));
            log.AppendLine("Плоскость: " + (job.Plane == null ? "Automatic" : job.Plane.Description));
            log.AppendLine("Назначение: " + String.Join(", ", Array.ConvertAll(Array.FindAll(targets, t => t.Enabled), t => t.Name + " — " + t.Mode)));
            var sources = new List<Source>();
            var ends = new List<PatternChains.Ends>();
            foreach (Curve curve in job.Sources)
            {
                if (curve.OwningPart == null || curve.OwningPart.Tag != part.Tag || curve.IsOccurrence)
                    throw new InvalidOperationException("Кривая должна принадлежать рабочей детали.");
                V[] sample = Samples(uf, curve.Tag);
                var src = new Source { Curve=curve, A=sample[0], Mid=sample[1], B=sample[2] };
                uf.Obj.AskTypeAndSubtype(curve.Tag, out src.Type, out src.Subtype);
                sources.Add(src);
                ends.Add(new PatternChains.Ends(src.A, src.B));
            }
            var chains = PatternChains.Build(ends, tol);
            log.AppendLine("Контуров в одной позиции: " + chains.Count + ".");
            mark = job.Session.SetUndoMark(Session.MarkVisibility.Visible, "PATTERN_CURVE");
            marked = true;
            job.Stage = "Чтение границ операции";
            var builder = part.CAMSetup.CAMOperationCollection.CreateBuilder(op);
            try
            {
                var available = new Boundary[2];
                for (int k=0; k<2; k++)
                {
                    var target = targets[k];
                    available[k] = BoundaryFor(builder, k == 0);
                    if (available[k] == null)
                    {
                        if (target.Enabled) throw new InvalidOperationException(target.Name + " недоступны.");
                        continue;
                    }
                    target.Before = PatternSnapshot.Read(uf.Cambnd, op.Tag, target.Kind);
                    if (!target.Enabled) continue;
                    target.Effective = Effective(uf, op, target);
                    BoundarySet defaults;
                    if (available[k] is BoundaryPlanarMill) defaults = available[k].CreateBoundarySetPlanarMill();
                    else if (builder.GetType().Name.IndexOf("Turning", StringComparison.OrdinalIgnoreCase) >= 0)
                        defaults = available[k].CreateBoundaryTurnSet();
                    else defaults = available[k].CreateBoundaryMillingSet();
                    target.MaterialSide = defaults.ToolSide == BoundarySet.ToolSideTypes.OutsideOrRight
                        ? CamMaterialSide.CamMaterialSideOutRight : CamMaterialSide.CamMaterialSideInLeft;
                    foreach (var row in available[k].BoundaryList.GetContents())
                    {
                        string key = Members(row);
                        if (key != null && (job.Plane == null || job.Plane.SamePlane(row)))
                        {
                            string match = key + "/" + row.BoundaryType;
                            target.Existing.Add(match);
                            if (!target.MatchesPosition(row)) target.Existing.Add(match + "/change");
                        }
                    }
                }
            }
            finally { builder.Destroy(); }
            for (int j=0; j<ny; j++)
            for (int i=0; i<nx; i++)
            {
                job.Stage = "Позиция X " + (i+1) + ", Y " + (j+1);
                bool original = i == 0 && j == 0;
                V d = Offset(dx, dy, i, j);
                Xform transform = original ? null : part.Xforms.CreateXform(Translate(new V(), d), Identity(), SmartObject.UpdateOption.AfterModeling, 1.0);
                var position = new Curve[sources.Count];
                for (int k=0; k<sources.Count; k++)
                {
                    var src = sources[k];
                    if (original) { position[k] = src.Curve; continue; }
                    var copy = part.Curves.CreateExtractedCurve(src.Curve, src.Type, src.Subtype, transform, tol, SmartObject.UpdateOption.AfterModeling) as Curve;
                    if (copy == null || copy.Tag == src.Curve.Tag) throw new InvalidOperationException("NX не создал копию кривой " + src.Curve.Tag + ".");
                    copies.Add(copy.Tag);
                    copy.SetVisibility(SmartObject.VisibilityOption.Visible);
                    var samples = Samples(uf, copy.Tag);
                    if ((samples[0]-src.A-d).Length > tol || (samples[1]-src.Mid-d).Length > tol || (samples[2]-src.B-d).Length > tol)
                        throw new InvalidOperationException("Смещение копии не совпало с заданным для кривой " + src.Curve.Tag + ".");
                    position[k] = copy;
                }
                foreach (var chain in chains)
                {
                    var tags = new Tag[chain.Items.Count];
                    for (int k=0; k<tags.Length; k++) tags[k] = position[chain.Items[k]].Tag;
                    string key = Key(tags);
                    for (int k=0; k<2; k++)
                    {
                        var target = targets[k];
                        if (!target.Enabled) continue;
                        string match = key + "/" + Shape(chain.Closed);
                        if (original && target.Existing.Contains(match))
                        {
                            if (target.Existing.Contains(match + "/change")) target.Revise.Add(key, chain.Closed);
                            else target.Reused++;
                            continue;
                        }
                        Append(uf, op, target, tags, chain.Closed, job.Plane);
                        target.Expected.Add(key, chain.Closed);
                    }
                }
            }
            job.Stage = "Положение инструмента на контурах";
            SetPositions(part, uf, op, targets, job.Plane);
            job.Stage = "Повторное чтение границ";
            Verify(part, uf, op, targets, job.Plane);
            foreach (var target in targets) if (target.Enabled)
                log.AppendLine(target.Name + ": добавлено " + target.Expected.Count + ", уже назначено " + target.Reused + ", изменено положение: " + target.Revise.Count + ". Положение: " + target.Mode + ".");
            log.AppendLine("Создано копий кривых: " + copies.Count + ".");
            if (Array.TrueForAll(targets,t => t.Expected.Count == 0 && t.Revise.Count == 0))
                job.Session.DeleteUndoMark(mark, null);
            marked = false;
            job.Finished = true;
            job.Note = "Готово. Позиций: " + ((long)nx*ny) + ". Добавлено границ: " + (targets[0].Expected.Count+targets[1].Expected.Count) + ".";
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

    internal static PlanarBoundaryPlane Choose(Session session, Part part, UFSession uf, ref int lastMethod, PlanarBoundaryPlane previous)
    {
        // The native plane constructor returns an absolute origin and orientation. Only the solved plane is retained.
        var mark = session.SetUndoMark(Session.MarkVisibility.Invisible, "Выбор плоскости границ");
        try
        {
            int code = uf.Ui.LockUgAccess(UFConstants.UF_UI_FROM_CUSTOM);
            if (code != UFConstants.UF_UI_LOCK_SET)
                throw new InvalidOperationException("Конструктор плоскости NX занят (код " + code + ").");
            try
            {
                int method = lastMethod, response;
                double[] axes = previous == null ? new double[] {1,0,0,0,1,0,0,0,1} : (double[])previous.rotation.Clone();
                double[] point = previous == null ? new double[3] : new[] {previous.origin.X,previous.origin.Y,previous.origin.Z};
                Tag reference;
                uf.Ui.SpecifyPlane("Specify boundary plane", ref method, 0, out response, axes, point, out reference);
                if (response == UFConstants.UF_UI_CANCEL || response == UFConstants.UF_UI_BACK) return null;
                if (response != UFConstants.UF_UI_OK) throw new InvalidOperationException("Конструктор плоскости NX вернул код " + response + ".");
                var plane = new PlanarBoundaryPlane(part, uf, new Point3d(point[0],point[1],point[2]), new Vector3d(axes[6],axes[7],axes[8]));
                lastMethod = method;
                return plane;
            }
            finally
            {
                if (uf.Ui.UnlockUgAccess(UFConstants.UF_UI_FROM_CUSTOM) == UFConstants.UF_UI_UNLOCK_ERROR)
                    throw new InvalidOperationException("NX не снял блокировку после выбора плоскости.");
            }
        }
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
    private List<Curve> result;

    internal CurvePicker(Part work, string caption) : base(caption) { part = work; title = caption; }

    internal List<Curve> Open()
    {
        Call(dialog,"AddItem","Label","hint");
        Call(dialog,"AddItem","Curve Collector","curves");
        On("AddInitializeHandler","Initialize");
        On("AddOkHandler","Confirm");
        string response = Launch();
        if (failure != null) throw new InvalidOperationException("Выбор исходных кривых в NX. " + failure.Message, failure);
        if (response == "Cancel" || response == "Back") return null;
        if (response != "Ok" || result == null) throw new InvalidOperationException("NX не подтвердил исходные кривые.");
        return result;
    }
    private void Initialize()
    {
        try
        {
            object top = dialog.GetType().GetProperty("TopBlock").GetValue(dialog,null);
            Set(top,"Label",title);
            Set(Call(top,"FindBlock","hint"),"Label","В верхней панели NX раскройте Single Curve, выберите правило и укажите кривые.");
            block = Call(top,"FindBlock","curves");
            Set(block,"LabelString","Исходные кривые");
            Set(block,"Cue","Укажите кривые рабочей детали и нажмите ОК.");
            Set(block,"EntityType",4); // Allow curves, including sketch curves.
            Set(block,"CurveRules",1|2|4|64); // Single, connected, tangent, feature curves.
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
    internal static List<Curve> ReadSelection(Part part, ScCollector collector, Func<TaggedObject[]> directSelection)
    {
        var members = new List<TaggedObject>();
        TaggedObject[] selected = collector == null ? null : collector.GetObjects();
        if (selected == null || selected.Length == 0) selected = directSelection();
        if (selected != null) members.AddRange(selected);
        var result = new List<Curve>();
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
            var curve = obj as Curve;
            if (curve == null || curve.IsOccurrence || curve.OwningPart == null || curve.OwningPart.Tag != part.Tag)
                throw new InvalidOperationException("Выберите кривые или элементы эскиза рабочей детали.");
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
    }

    public sealed class Saved
    {
        internal bool Inherited;
        internal readonly List<Entry> Boundaries = new List<Entry>();
        internal readonly HashSet<Tag> Sources = new HashSet<Tag>();
        internal List<string> Keys(Dictionary<string,bool> revised = null, PlanarBoundaryPlane plane = null)
        {
            List<string> keys = new List<string>();
            foreach (Entry entry in Boundaries)
            {
                bool closed;
                bool adjust = revised != null && revised.Count > 0 && revised.TryGetValue(PatternEngine.Key(entry.Tags),out closed)
                    && (plane == null || plane.SamePlane(entry.Definition));
                keys.Add(adjust ? entry.WithoutPosition : entry.Key);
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
            StringBuilder key = new StringBuilder();
            key.Append(entry.Definition.material_side)
                .Append('|').Append(entry.Definition.plane_type);
            if (entry.Definition.plane_type == 0)
            {
                AppendNumbers(key, entry.Definition.origin, 3);
                AppendNumbers(key, entry.Definition.matrix, 9);
            }
            key.Append('|').Append(entry.Definition.ignore_holes).Append('|').Append(entry.Definition.ignore_islands)
                .Append('|').Append(entry.Definition.ignore_chamfers);
            StringBuilder withoutPosition = new StringBuilder(key.ToString());
            StringBuilder positions = new StringBuilder();
            AppendSettings(withoutPosition, entry.Settings);
            AppendPosition(positions, entry.Settings);
            for (int j = 0; j < size; j++)
            {
                api.AskItemEntity(members[j], out entry.Tags[j]);
                api.AskItemAppData(members[j], out entry.Members[j]);
                if (entry.Tags[j] != Tag.Null) result.Sources.Add(entry.Tags[j]);
                withoutPosition.Append(';').Append(entry.Tags[j]);
                AppendSettings(withoutPosition, entry.Members[j]);
                AppendPosition(positions, entry.Members[j]);
            }
            entry.WithoutPosition = withoutPosition.ToString();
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
