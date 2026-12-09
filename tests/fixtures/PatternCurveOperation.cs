internal static class AssignedFixture
{
    internal static int Remaining;
    internal static void AfterAppend(){if(Remaining>0 && --Remaining==0)throw new InvalidOperationException("Injected append interruption");}
    internal static void Say(string s){File.AppendAllText(Path.Combine(Environment.GetEnvironmentVariable("PC_QA"),"result.txt"),s+Environment.NewLine,Encoding.UTF8);}
    private static void Check(bool ok,string detail){if(!ok)throw new InvalidOperationException(detail);}
    private static PatternJob Job(string name){
        var j=new PatternJob();int ix=j.Operations.FindIndex(o=>o.Name==name);Check(ix>=0,name);j.ChooseOperation(ix);
        j.Points[0]=new Point3d(216,0,11.33);j.Points[1]=new Point3d(192,0,11.33);j.Points[2]=new Point3d(216,-24,11.33);return j;
    }
    private static int Curves(Part p){int n=0;foreach(var c in p.Curves)n++;return n;}
    private static int Operations(Part p){int n=0;foreach(var o in p.CAMSetup.CAMOperationCollection)n++;return n;}
    private static bool pointLocked, denyPoint;
    private static int pointResponse, pointCalls;
    internal static int LockUgAccess(int from){
        Check(from==UFConstants.UF_UI_FROM_CUSTOM&&!pointLocked,"point dialog lock");
        if(denyPoint)return UFConstants.UF_UI_LOCK_ERROR;
        pointLocked=true;return UFConstants.UF_UI_LOCK_SET;
    }
    internal static int UnlockUgAccess(int from){
        Check(pointLocked&&from==UFConstants.UF_UI_FROM_CUSTOM,"unexpected unlock");
        pointLocked=false;return UFConstants.UF_UI_UNLOCK_SET;
    }
    internal static void PointConstruct(string cue,ref UFUi.PointBaseMethod method,out Tag tag,double[] xyz,out int answer){
        Check(pointLocked && cue.StartsWith("Specify") && method==UFUi.PointBaseMethod.PointInferred,"constructor needs NX UI access");
        ++pointCalls;
        xyz[0]=pointCalls;xyz[1]=4;xyz[2]=11.33;
        tag=Session.GetSession().Parts.Work.Points.CreatePoint(new Point3d(xyz[0],xyz[1],xyz[2])).Tag;
        if(pointResponse==-1)throw new InvalidOperationException("Picker interrupted");
        answer=pointResponse;
    }
    private static void TestPointPicking(PatternJob j,Part p){
        int before=p.Points.ToArray().Length;
        pointResponse=UFConstants.UF_UI_OK;
        for(int i=0;i<3;i++)Check(j.PickPoint(i)&&j.Points[i].Value.X==i+1&&!pointLocked,"confirmed point "+i);
        pointResponse=UFConstants.UF_UI_CANCEL;
        Check(!j.PickPoint(1)&&j.Points[1].Value.X==2&&!pointLocked,"cancel preserves X");
        denyPoint=true;
        try{j.PickPoint(2);throw new Exception("missing lock failure");}
        catch(InvalidOperationException e){Check(e.Message.Contains("занят")&&!pointLocked&&pointCalls==4,"busy NX");}
        denyPoint=false;pointResponse=-1;
        try{j.PickPoint(0);throw new Exception("missing picker exception");}
        catch(InvalidOperationException e){Check(e.Message=="Picker interrupted"&&!pointLocked,"unlock on exception");}
        Check(p.Points.ToArray().Length==before && j.Points[0].Value.X==1,"point cleanup and prior coordinate");
    }
    internal static void Run(){
        var s=Session.GetSession();PartLoadStatus load;
        var p=(Part)s.Parts.OpenBaseDisplay(Path.Combine(Environment.GetEnvironmentVariable("PC_QA"),"sample.prt"),out load);load.Dispose();
        if(!s.IsCamSessionInitialized())s.CreateCamSession();var uf=UFSession.GetUFSession();
        string op="PLANAR_PROFILING";var job=Job(op);
        TestPointPicking(Job(op),p);
        var line=p.Curves.CreateLine(new Point3d(214,0,11.33),new Point3d(216,0,11.33));line.SetName("Engraving S");
        job.Sources.Add(line);job.Plane=new PlanarBoundaryPlane(p,uf,new Point3d(108,-108,11.33),new Vector3d(0,0,-1));
        PatternEngine.Apply(job,1,1,true,false,false,false);
        var again=Job(op);var cat=AssignedCatalog.Read(again);
        Check(cat.Rows.Count==1 && cat.Rows[0].Problem==null && !cat.Rows[0].Closed && !cat.Rows[0].Tanto,"Open source "+(cat.Rows.Count>0?cat.Rows[0].Problem:"none"));
        int curves=Curves(p),ops=Operations(p);var begin=s.SetUndoMark(Session.MarkVisibility.Visible,"100 test");
        try{AssignedPattern.Apply(again,cat,new[]{0},10,10,true,new[]{false,false},new[]{-1,-1});}finally{Say(again.Report);}
        var check=AssignedCatalog.Read(again);Check(check.Rows.Count==100 && Curves(p)==curves+99 && Operations(p)==ops,"100 positions, 99 curves, same operations");
        foreach(var src in check.Rows)Check(src.Problem==null && src.Role==0 && !src.Closed && !src.Tanto && src.Raw.Definition.plane_type==0 && src.Raw.Definition.matrix[8]<-.999,"Shape/ON/down");
        s.UndoToMark(begin,null);s.DeleteUndoMark(begin,null);
        Check(Curves(p)==curves && AssignedCatalog.Read(again).Rows.Count==1,"Undo restored grid");
        Say("PASS 10x10 open engraving, downward plane, preserved originals, single operation, undo.");
        var extra=Job(op);var circle=p.Curves.CreateArc(new Point3d(201,-4,20),new Vector3d(1,0,0),new Vector3d(0,1,0),2,0,2*Math.PI);
        extra.Sources.Add(circle);extra.Plane=new PlanarBoundaryPlane(p,uf,new Point3d(0,0,20),new Vector3d(0,0,1));
        PatternEngine.Apply(extra,1,1,false,true,false,true);
        again=Job(op);again.Points[1]=new Point3d(192,0,13.33);cat=AssignedCatalog.Read(again);
        try{AssignedPattern.Apply(again,cat,new[]{0,1},2,1,true,new[]{false,false},new[]{-1,-1});}finally{Say(again.Report);}
        check=AssignedCatalog.Read(again);
        Check(check.Rows.Count==4 && check.Rows.Exists(a=>a.Role==0&&!a.Closed&&!a.Tanto&&Math.Abs(a.Raw.Definition.origin[2]-13.33)<1e-5) &&
            check.Rows.Exists(a=>a.Role==1&&a.Closed&&a.Tanto&&Math.Abs(a.Raw.Definition.origin[2]-22)<1e-5),"Different planes, shapes and modes");
        Say("PASS independent Part/Blank, open/closed, ON/TANTO, translated planes with Z steps.");
        again=Job(op);cat=AssignedCatalog.Read(again);int partId=cat.Rows.Find(a=>a.Role==0&&a.Raw.Tags[0]==line.Tag).Id;curves=Curves(p);
        try{AssignedPattern.Apply(again,cat,new[]{partId},2,1,false,new[]{true,true},new[]{1,0});}finally{Say(again.Report);}
        check=AssignedCatalog.Read(again);Check(check.Rows.Count==7&&Curves(p)==curves+1,"shared copy, cross-assignment and source revision");
        Check(check.Rows.Exists(a=>a.Role==0&&a.Raw.Tags[0]==line.Tag&&a.Tanto)&&check.Rows.Exists(a=>a.Role==1&&a.Raw.Tags[0]==line.Tag&&!a.Tanto),"override ON/TANTO");
        again=Job(op);cat=AssignedCatalog.Read(again);partId=cat.Rows.Find(a=>a.Role==0&&a.Raw.Tags[0]==line.Tag).Id;
        AssignedPattern.Apply(again,cat,new[]{partId},1,1,false,new[]{true,true},new[]{1,0});
        Check(AssignedCatalog.Read(again).Rows.Count==7&&Curves(p)==curves+1,"1x1 idempotent");
        Say("PASS both destinations share one copy, update and reuse existing boundary, 1x1.");
        again=Job(op);cat=AssignedCatalog.Read(again);curves=Curves(p);
        partId=cat.Rows.Find(a=>a.Role==0&&a.Raw.Tags[0]==line.Tag).Id;
        Remaining=2;bool interrupted=false;
        try{AssignedPattern.Apply(again,cat,new[]{partId},3,2,true,new[]{false,false},new[]{-1,-1});}
        catch(InvalidOperationException e){interrupted=e.Message=="Injected append interruption";}
        Check(interrupted&&!again.UndoUncertain&&!again.Finished&&Curves(p)==curves && again.Report.Contains("Откат проверен"),"rollback after an append");
        cat.CheckCurrent(again);
        AssignedPattern.Apply(again,cat,new[]{partId},2,1,true,new[]{false,false},new[]{-1,-1});
        Check(Curves(p)==curves+1,"retry after rollback");
        Say("PASS populated Part and Blank restored after interrupted append, retry completed.");
        Tag feature,body;Tag[] edges;uf.Modl.CreateBlock1(FeatureSigns.Nullsign,new double[]{0,0,0},new[]{"10","12","14"},out feature);
        uf.Modl.AskFeatBody(feature,out body);uf.Modl.AskBodyEdges(body,out edges);
        var faceJob=Job("PLANAR_MILL");
        var def=new UFCambnd.BoundaryData{boundary_type=CamBoundaryType.CamBoundaryTypeOpen,material_side=CamMaterialSide.CamMaterialSideInLeft,
            plane_type=1,origin=new double[3],matrix=new double[]{1,0,0,0,1,0,0,0,1}};
        uf.Cambnd.AppendBndFromCurve(faceJob.SelectedOperation.Tag,CamGeomType.CamPart,1,new[]{edges[0]},ref def,
            new[]{new UFCambnd.AppData{tolerances=new double[2],has_stock=1,stock=0.12}});
        cat=AssignedCatalog.Read(faceJob);
        int edgeId=cat.Rows.Find(a=>Array.IndexOf(a.Raw.Tags,edges[0])>=0).Id;
        try{AssignedPattern.Apply(faceJob,cat,new[]{edgeId},2,1,true,new[]{false,false},new[]{-1,-1});}finally{Say(faceJob.Report);}
        check=AssignedCatalog.Read(faceJob);
        Check(check.Rows.Count==2&&check.Rows.TrueForAll(row=>row.Raw.Members[0].has_stock==1&&Math.Abs(row.Raw.Members[0].stock-.12)<1e-6),"model edge and custom stock");
        Say("PASS work-part edge and member stock copied.");
        Say("ALL CHECKS PASSED");
    }
}
