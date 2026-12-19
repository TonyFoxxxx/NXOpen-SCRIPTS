public class Accept {
 static string dir=Environment.GetEnvironmentVariable("SP_QA");static UFSession uf;
 static void Say(string s){System.IO.File.AppendAllText(System.IO.Path.Combine(dir,"result.txt"),s+Environment.NewLine);}
 static void Check(bool ok,string s){if(!ok)throw new Exception(s);}
 static Tag Block(double x,double y,double z,string w,string h,string depth){
 Tag f,b;uf.Modl.CreateBlock1(FeatureSigns.Nullsign,new double[]{x,y,z},new[]{w,h,depth},out f);uf.Modl.AskFeatBody(f,out b);return b;}
 static Tag Cyl(double z,string d){
 Tag f,b;uf.Modl.CreateCyl1(FeatureSigns.Nullsign,new double[]{0,0,z},"12",d,new double[]{0,0,1},out f);uf.Modl.AskFeatBody(f,out b);return b;}
 static void Sub(Tag x,Tag y){Tag[] tags;int count;uf.Modl.SubtractBodies(x,y,out count,out tags);}
 static Face Find(Tag body){
 Tag[] faces;uf.Modl.AskBodyFaces(body,out faces);
 foreach(Tag tag in faces){var face=(Face)NXOpen.Utilities.NXObjectManager.Get(tag);
 double[] o=new double[3],v=new double[3],b=new double[6];int i,sgn;double d,e;
 uf.Modl.AskFaceData(tag,out i,o,v,b,out d,out e,out sgn);
 if(face.SolidFaceType==Face.FaceType.Planar&&Math.Abs(o[2]-6)<.0001)return face;}
 throw new Exception("No floor");}
 public static void Main(string[] args){
 try{
 var s=Session.GetSession();PartLoadStatus load;string file=dir+@"\sample.prt";
 Part p=(Part)s.Parts.OpenBaseDisplay(file,out load);load.Dispose();
 if(!s.IsCamSessionInitialized())s.CreateCamSession();
 SPInstall.Register(p,dir+@"\package");SPInstall.Register(p,dir+@"\package");
 var setup=p.CAMSetup;uf=UFSession.GetUFSession();Op src=(Op)setup.CAMOperationCollection.FindObject("PLANAR_MILL");
 var g=src.GetParent(CAMSetup.View.Geometry);var tool=(CamTool)src.GetParent(CAMSetup.View.MachineTool);
 uf.Param.SetDoubleValue(tool.Tag,1000,10);

 Tag body=Block(-65,-45,0,"130","90","10");
 Tag cut=Block(-55,-30,6,"110","60","8");
 Sub(cut,Cyl(4,"18"));Sub(body,cut);Face face=Find(body);
 Say("source ok");


 var op=setup.CAMOperationCollection.Create(src.GetParent(CAMSetup.View.ProgramOrder),src.GetParent(CAMSetup.View.MachineMethod),tool,g,"QM_SPIRAL","SPIRAL_POCKET",OperationCollection.UseDefaultName.False,"SPIRAL_POCKET");
 Check(SPJob.Ours(op)&&op is PlanarMilling&&op.GetParent(CAMSetup.View.Geometry).Tag==g.Tag,"wrong subtype or Geometry");
 var builder=setup.CAMOperationCollection.CreatePlanarMillingBuilder(op);
 try{
 Check(builder.PostToolPathExit=="QM_SPIRAL_PLANAR","lost exit");
 builder.Geometry.FloorPlane=p.Planes.CreatePlane(new Point3d(0,0,6),new Vector3d(0,0,1),SmartObject.UpdateOption.WithinModeling);
 builder.PartBoundary.AppendFaceBoundary(face,false,false,false,BoundarySet.ToolSideTypes.OutsideOrRight);builder.Commit();}finally{builder.Destroy();}
 int boundaryCount;IntPtr[] rows;uf.Cambnd.AskBoundaries(op.Tag,CamGeomType.CamPart,out boundaryCount,out rows);
 Check(boundaryCount>0,"no native operation boundaries");Say("inline Part Boundaries "+boundaryCount);
 var f=new SPForm(p,op,false);
 int n=f.Show(IntPtr.Zero);Check(n==8,"automatic dialog failed: "+n);f.TestCommit();
 Say("PASS native dialog and bindings");
 }catch(Exception e){Say(e.ToString());throw;}
 }
}
internal sealed partial class SPForm{

 internal void TestCommit(){
 if(approved.Plan.C.Step!=3||approved.Plan.C.Levels!=2||(approved.Plan.Entry-new SPV(-33,4)).Len>.0001)throw new Exception("wrong preview");
 var op=approved.Apply(editing,false);if(!op.AskPathExists())throw new Exception("UI to path");
 var again=new SPForm(part,op,true);
 if(again.entry==null||again.values[30]!="30"||again.values[43]!="190"||again.Group(13).Tag!=approved.Geom.Tag)throw new Exception("state lost");
 Report(IntPtr.Zero,NX_Spiral_Pocket.Title+" — Результат",approved.Summary(true));
 }
 [DllImport(U)]static extern bool PostMessageW(IntPtr a,int b,IntPtr c,IntPtr d);
 [DllImport(G)]static extern IntPtr CreateCompatibleDC(IntPtr dc);
 [DllImport(G)]static extern IntPtr CreateCompatibleBitmap(IntPtr dc,int w,int h);
 [DllImport(G)]static extern bool DeleteDC(IntPtr dc);
 [DllImport(G)]static extern int GetDIBits(IntPtr dc,IntPtr bitmap,uint line,uint count,byte[] bits,byte[] info,uint t);
 [DllImport(U)]static extern bool PrintWindow(IntPtr a,IntPtr dc,int flags);
 [DllImport(U)]static extern bool GetWindowRect(IntPtr a,out Rect box);
 [DllImport(U)]static extern bool ShowWindow(IntPtr h,int how);
 [DllImport(U)]static extern bool RedrawWindow(IntPtr h,IntPtr rect,IntPtr region,uint opt);
 void Cap(){
 ShowWindow(form,5);RedrawWindow(form,Zero,Zero,0x185);
 Rect r;GetWindowRect(form,out r);int w=r.r-r.l,h=r.b-r.t;
 IntPtr dc=GetDC(form),m=CreateCompatibleDC(dc),bit=CreateCompatibleBitmap(dc,w,h),first=SelectObject(m,bit);
 try{
 SendMessageW(form,0x0317,m,(IntPtr)30);SelectObject(m,first);byte[] arr=new byte[4*w*h],info=new byte[40];
 Buffer.BlockCopy(BitConverter.GetBytes(40),0,info,0,4);Buffer.BlockCopy(BitConverter.GetBytes(w),0,info,4,4);Buffer.BlockCopy(BitConverter.GetBytes(h),0,info,8,4);info[12]=1;info[14]=32;
 if(GetDIBits(m,bit,0,(uint)h,arr,info,0)!=h)throw new Exception("snapshot");int count=0;foreach(byte t in arr)if(t!=0)count++;if(count<10000)throw new Exception("No pixels");
 using(var outp=new System.IO.BinaryWriter(System.IO.File.Create(System.IO.Path.Combine(Environment.GetEnvironmentVariable("SP_QA"),report==null?"window.bmp":report.Contains("SPIRAL_POCKET")?"report.bmp":"diagnostic.bmp")))){
 outp.Write((short)19778);outp.Write(54+arr.Length);outp.Write(0);outp.Write(54);outp.Write(info);outp.Write(arr);}
 }finally{DeleteObject(bit);DeleteDC(m);ReleaseDC(form,dc);}
 }
 void QA(){
 if(report!=null){
 var sb=new StringBuilder(report.Length+1);GetWindowTextW(ct[90],sb,sb.Capacity);if(sb.ToString()!=report)throw new Exception("truncated report");
 if(!ct.ContainsKey(91))throw new Exception("missing copy all");
 Cap();Command(2,0);return;}
 Set(45,"-33");Set(46,"4");
 Set(31,"4");Set(32,"2");Set(41,"2680");Set(42,"810");Set(43,"190");Set(30,"30");
 Set(37,"33");SendMessageW(form,0x111,(IntPtr)6,Zero);
 if(!bad||approved!=null||!diagnostic.Contains("Exception"))throw new Exception("missing error report");
 Command(9,0);Set(37,"2");
 Stale();Calculate();Cap();if(approved==null||approved.Plan.S.Loops.Count!=2)throw new Exception("model/preview");
 for(int i=1;i<=2;i++){Send(19,0x14e,i);Command(19,1);if(approved!=null)throw new Exception("stale");Calculate();if(approved.Plan.C.Entry!=i)throw new Exception("entry");}
 Send(19,0x14e,0);Command(19,1);Calculate();Command(8,0);
 }
}
