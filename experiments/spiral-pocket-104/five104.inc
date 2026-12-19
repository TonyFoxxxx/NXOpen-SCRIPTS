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
 var setup=p.CAMSetup;uf=UFSession.GetUFSession();Op src=(Op)setup.CAMOperationCollection.FindObject("PLANAR_MILL");
 var g=src.GetParent(CAMSetup.View.Geometry);var tool=(CamTool)src.GetParent(CAMSetup.View.MachineTool);
 uf.Param.SetDoubleValue(tool.Tag,1000,10);uf.Param.SetIntValue(tool.Tag,1038,7);uf.Param.SetIntValue(tool.Tag,1040,7);
 SPInstall.Register(p,dir+@"\new\Проверка NX V1.04"); var frame=SPFrame.Read(p,g);SPJob prior=null;
 for(int tix=-1;tix<4;tix++){
 int n=tix;
 var marker=s.SetUndoMark(Session.MarkVisibility.Visible,"qa");
 if(n==2){var orient=setup.CAMGroupCollection.CreateMillOrientGeomBuilder(g);
 try{orient.Mcs=p.CoordinateSystems.CreateCoordinateSystem(new Point3d(20,10,10),new Vector3d(0,1,0),new Vector3d(-1,0,0));orient.Commit();}finally{orient.Destroy();}}
 frame=SPFrame.Read(p,g);
 Tag body=Block(-65,-45,0,"130","90","10");
 Tag cut=n==-1?Block(-30,-30,6,"60","60","8"):n==1?Cyl(6,"60"):Block(-55,-30,6,"110","60","8");
 if(n==2)Sub(cut,Block(-10,-2,5,"70","40","12"));
 if(n==3)Sub(cut,Cyl(4,"18"));
 Sub(body,cut);
 Face face=Find(body);
 var op=setup.CAMOperationCollection.Create(src.GetParent(CAMSetup.View.ProgramOrder),src.GetParent(CAMSetup.View.MachineMethod),tool,g,"QM_SPIRAL","SPIRAL_POCKET",OperationCollection.UseDefaultName.False,"SPIRAL_POCKET");
 Check(SPJob.Ours(op)&&op is PlanarMilling&&op.GetParent(CAMSetup.View.Geometry).Tag==g.Tag,"wrong subtype or Geometry");
 var builder=setup.CAMOperationCollection.CreatePlanarMillingBuilder(op);
 try{
 Check(builder.PostToolPathExit=="QM_SPIRAL_PLANAR","lost exit");
 builder.Geometry.FloorPlane=p.Planes.CreatePlane(new Point3d(0,0,6),new Vector3d(0,0,1),SmartObject.UpdateOption.WithinModeling);
 builder.PartBoundary.AppendFaceBoundary(face,false,false,false,BoundarySet.ToolSideTypes.OutsideOrRight);builder.Commit();}finally{builder.Destroy();}
 int boundaryCount;IntPtr[] rows;uf.Cambnd.AskBoundaries(op.Tag,CamGeomType.CamPart,out boundaryCount,out rows);
 Check(boundaryCount>0,"no native operation boundaries");Say("inline Part Boundaries "+boundaryCount);
 var sh=frame.Boundaries(op);
 Check(Math.Abs(frame.Floor-(n==2?-4:6))<1e-6,"native Floor "+frame.Floor);
 Say("MODEL "+n+" profile="+sh.Kind+" loops="+sh.Loops.Count+" floor="+frame.Floor+" center="+sh.O+" size "+sh.A+" "+sh.B);
 Check(sh.Kind==(n<=0?2:n==1?1:3)&&sh.Loops.Count==(n==3?2:1),"shape recognition");
 var c=new SPConfig{D=10,Step=3,Depth=4,Dz=2,Side=.1,Bottom=.08,Feed=810,Plunge=190,Rpm=2680,Safe=10,Blend=3,EntryR=2,Angle=2,Run=6,Entry=n<0?0:n%3};
 if(n==3)c.Pick=new SPV(-33,4);
 var plan=new SPPlan(sh,c);SPJob job=new SPJob{Part=p,Geom=g,Method=src.GetParent(CAMSetup.View.MachineMethod),Program=src.GetParent(CAMSetup.View.ProgramOrder),Tool=tool,Plan=plan,Frame=frame};
 job.Build();Say("PATH "+job.Moves.Count+" entry "+plan.Entry+" groups "+plan.Spirals);
 Tag original=op.Tag;job.Apply(op,false);Say("CREATED "+op.Name+" "+op.GetStatus()+" locked="+setup.IsToolPathLocked(op));
 Check(job.Summary(true).Contains("SPIRAL_POCKET")&&job.Summary(true).Contains("2680"),"report summary");
 setup.OutputClsf(new CAMObject[]{op},"CLSF_STANDARD",dir+@"\op"+n+".cls",CAMSetup.OutputUnits.Metric);
 string data=System.IO.File.ReadAllText(dir+@"\op"+n+".cls");
 Check(data.Contains("SPINDL/RPM,2680,CLW")&&(data.Contains("FEDRAT/MMPM,810")||data.Contains("FEDRAT/810"))&&data.Contains("FEDRAT/MMPM,190"),"feed spindle");
 Say("CLS "+data.Length);prior=job;
 setup.GenerateToolPath(new CAMObject[]{op});
 job.Verify(op);Check(op.Tag==original,"new operation on regeneration");Say("unchanged Generate verified");
 var changed=SPJob.Load(p,op);var alt=changed.Plan.C;alt.Step=2.5;changed.Plan=new SPPlan(changed.Plan.S,alt);changed.Build();changed.Apply(op,false);changed.Verify(op);
 Check(op.Tag==original&&SPJob.Load(p,op).Plan.C.Step==2.5,"lost change");Say("changed step verified "+changed.Moves.Count);
 job.Apply(op,false);job.Verify(op);Say("step restored");
 try{setup.PostprocessWithSetting(new CAMObject[]{op},"3_Axis_Fanuc",dir+@"\op"+n+".ptp",CAMSetup.OutputUnits.Metric,CAMSetup.PostprocessSettingsOutputWarning.No,CAMSetup.PostprocessSettingsReviewTool.Off);string code=System.IO.File.ReadAllText(dir+@"\op"+n+".ptp");Check(code.Contains("S2680 M03")&&!code.Contains("S0 M03")&&code.Contains("F810")&&code.Contains("F190"),"post validation");Say("post ok");}catch(Exception ex){Say("post "+ex.ToString());throw;}
 if(n<3){s.UndoToMark(marker,null);s.DeleteUndoMark(marker,null);
 foreach(Op o in setup.CAMOperationCollection)if(o.Name=="SPIRAL_POCKET")throw new Exception("Undo failed");Say("undo ok");}
 }
 var status=p.Save(BasePart.SaveComponents.False,BasePart.CloseAfterSave.False);status.Dispose();
 p.Close(BasePart.CloseWholeTree.False,BasePart.CloseModified.CloseModified,null);
 p=(Part)s.Parts.OpenBaseDisplay(file,out load);load.Dispose();
 Op again=(Op)p.CAMSetup.CAMOperationCollection.FindObject("SPIRAL_POCKET");
 Check(again.AskPathExists()&&!p.CAMSetup.IsToolPathLocked(again),"persist");prior.Verify(again);var prev=again.Tag;var t=again.GetPath();int n0=t.NumberOfToolpathEvents;again.SavePath(t);
 again.SetUserAttribute("QM_SP_STEP",-1,2.2,Update.Option.Now);p.CAMSetup.DeleteToolPath(new CAMObject[]{again});
 p.CAMSetup.GenerateToolPath(new CAMObject[]{again});var j=SPJob.Load(p,again);j.Verify(again);
 Say("Original events "+n0+" new moves "+j.Moves.Count);Check(again.Tag==prev&&j.Moves.Count>n0,"regenerate");Say("PASS save reopen verify");
 }catch(Exception e){Say(e.ToString());throw;}
 }
}
