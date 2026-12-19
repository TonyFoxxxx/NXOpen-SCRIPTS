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

 string old=System.IO.Path.Combine(System.IO.Directory.GetParent(dir).FullName,"five104-final");
 string saved=dir+@"\reopened.prt";
 System.IO.File.Copy(old+@"\sample.prt",saved);
 Part p=(Part)s.Parts.OpenBaseDisplay(saved,out load);load.Dispose();
 if(!s.IsCamSessionInitialized())s.CreateCamSession();
 var setup=p.CAMSetup;uf=UFSession.GetUFSession();
 var op=(Op)setup.CAMOperationCollection.FindObject("SPIRAL_POCKET");Tag before=op.Tag;
 Say("opened "+op.Name+" on cold start, status "+op.GetStatus());
 var folder=dir+@"\core";System.IO.Directory.CreateDirectory(folder);
 System.IO.File.Copy(old+@"\new\Проверка NX V1.04\QM_SPIRAL.prt",folder+@"\QM_SPIRAL.prt");
 SPInstall.Register(p,folder);
 var resolved=SPJob.Load(p,op);resolved.Verify(op);Say("path restored "+resolved.Moves.Count+" last step="+resolved.Plan.C.Step);
 Check(resolved.Plan.S.Loops.Count==2&&resolved.Plan.C.Step==3,"reopened parameters");
 op.SetUserAttribute("QM_SP_STEP",-1,2.2,Update.Option.Now);setup.DeleteToolPath(new CAMObject[]{op});setup.GenerateToolPath(new CAMObject[]{op});
 var j=SPJob.Load(p,op);j.Verify(op);
 Check(before==op.Tag&&op.GetStatus()!=CAMObject.Status.Regen&&j.Moves.Count>resolved.Moves.Count,"rebuild after restart");
 Say("PASS "+j.Moves.Count+" after full session restart");
 }catch(Exception ex){Say(ex.ToString());throw;}
 }
}
