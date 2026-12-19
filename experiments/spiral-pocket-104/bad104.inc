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
 Say("fresh Generate before parameters");
 var set=new CAMObject[]{op};
 setup.GenerateToolPath(set);
 Empty(op);
 var config=new SPConfig{D=10,Step=3,Depth=4,Dz=2,Side=.1,Bottom=.08,Feed=810,Plunge=190,Rpm=2680,Safe=10,Blend=3,EntryR=2,Angle=2,Run=6,Entry=0,Pick=new SPV(-33,4)};
 new SPState{C=config,Percent=false}.Save(op);
 var job=SPJob.Load(p,op);job.Apply(op,false);job.Verify(op);Say("valid after empty path");
 Tag original=op.Tag;
 op.SetUserAttribute("QM_SP_X",-1,0.0,Update.Option.Now);op.SetUserAttribute("QM_SP_Y",-1,0.0,Update.Option.Now);
 setup.GenerateToolPath(set);
 Empty(op);
 Say("bad entry rejected, no native profile");
 op.SetUserAttribute("QM_SP_X",-1,-33.0,Update.Option.Now);op.SetUserAttribute("QM_SP_Y",-1,4.0,Update.Option.Now);
 setup.GenerateToolPath(set);
 SPJob.Load(p,op).Verify(op);Check(original==op.Tag,"different operation");
 Say("PASS recovered after invalid settings");
 }catch(Exception e){Say(e.ToString());throw;}
 }
 static void Empty(Op op){
 if(!op.AskPathExists()){Say("path absent");return;}
 var path=op.GetPath();int motions=0;
 try{for(int i=1;i<=path.NumberOfToolpathEvents;i++){CamPathMotionType motion;CamPathMotionShapeType shape;if(path.IsToolpathEventAMotion(i,out motion,out shape))motions++;}}
 finally{op.SavePath(path);}
 Say("motion count "+motions+" status "+op.GetStatus());Check(motions==0,"unexpected fallback motion");
 }
}
