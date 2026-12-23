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
    internal sealed class PointBlock
    {
        public string Label {get;set;}
        public string LabelString {get;set;}
        public string StepStatusAsString {get;set;}
        public bool ShowShortcuts {get;set;}
        public Point3d Point {get;set;}
        internal NXOpen.Point Object;
        public TaggedObject[] GetSelectedObjects(){return Object==null?new TaggedObject[0]:new TaggedObject[]{Object};}
    }
    internal sealed class PointDialog : IDisposable
    {
        public enum Mode { Edit }
        public enum Response { Ok, Cancel, Back }
        private readonly Dictionary<string,PointBlock> blocks=new Dictionary<string,PointBlock>();
        private readonly string title;
        private Action init,shown;
        private Func<int> ok;
        internal static int Axis,Answer;
        internal static bool Closed;
        public PointDialog(string caption){title=caption;Closed=false;}
        public PointDialog TopBlock {get{return this;}}
        public string Label {get;set;}
        public void AddItem(string kind,string id){
            Check(kind==(id=="patternPoint"?"Specify Point":"Label"),"NX block type "+id);
            blocks.Add(id,new PointBlock());
        }
        public PointBlock FindBlock(string id){return blocks[id];}
        public void AddInitializeHandler(Action callback){init=callback;}
        public void AddDialogShownHandler(Action callback){shown=callback;}
        public void AddOkHandler(Func<int> callback){ok=callback;}
        public void Dispose(){Closed=true;}
        public Response LaunchInDialogMode(Mode mode){
            init();shown();
            string heading=new[]{"Укажите начало массива","Укажите следующую точку по X","Укажите следующую точку по Y"}[Axis];
            var field=blocks["patternPoint"];
            Check(title.StartsWith(heading)&&Label==title&&blocks["pointHeading"].Label==heading,"visible heading "+Axis);
            Check(blocks["pointDetail"].Label.Contains(Axis==0?"исходной":Axis==1?"по X":"по Y"),"visible instruction "+Axis);
            if(Axis!=0)Check(blocks["pointFromOrigin"].Label.Contains("от начала массива"),"step reference");
            Check(field.LabelString==(Axis==0?"Начало массива":Axis==1?"Точка по X":"Точка по Y")&&field.StepStatusAsString=="Required","point collector");
            field.Point=new Point3d(Axis,2*Axis,3*Axis);
            var work=Session.GetSession().Parts.Work;
            var created=work.Points.CreatePoint(field.Point);
            // A coordinate entry can have no selected model point.
            if(Axis!=1)field.Object=created;
            if(Answer<0)throw new InvalidOperationException("Picker interrupted");
            if(Answer>0)return Answer==1?Response.Cancel:Response.Back;
            Check(ok()==0,"OK");return Response.Ok;
        }
    }
    private static void TestPointPicking(PatternJob j,Part p){
        int before=p.Points.ToArray().Length;PointDialog.Answer=0;
        for(int i=0;i<3;i++){
            PointDialog.Axis=i;
            Check(j.PickPoint(i)&&j.Points[i].Value.X==i&&j.Points[i].Value.Z==3*i&&PointDialog.Closed,"confirmed point "+i);
        }
        for(int i=1;i<=2;i++){
            PointDialog.Axis=i;PointDialog.Answer=i;
            Check(!j.PickPoint(i)&&j.Points[i].Value.X==i&&PointDialog.Closed,"cancel/back preserves coordinate");
        }
        PointDialog.Answer=-1;PointDialog.Axis=0;
        try{j.PickPoint(0);throw new Exception("missing picker exception");}
        catch(InvalidOperationException e){Check(e.Message=="Picker interrupted"&&PointDialog.Closed,"picker exception");}
        Check(p.Points.ToArray().Length==before&&j.Points[0].Value.X==0,"temporary point cleanup");
    }
    // Batch NX cannot display a selection window. Only its callbacks are simulated.
    internal sealed class PlaneDialog : IDisposable
    {
        public sealed class Field {
            public string Label {get;set;}
            public string LabelString {get;set;}
            public string StepStatusAsString {get;set;}
            public string BalloonTooltipText {get;set;}
            public bool ShowShortcuts {get;set;}
            public bool Enable {get;set;}
            internal TaggedObject[] Objects;
            public TaggedObject[] GetSelectedObjects(){return Objects;}
            public void SetSelectedObjects(TaggedObject[] objects){Objects=objects;}
        }
        private readonly Dictionary<string,Field> fields=new Dictionary<string,Field>();
        private Action init,shown;
        private Func<int> ok;
        private Func<object,int> update;
        internal static int Answer;
        internal static bool Closed;
        internal static Tag Preview;
        public PlaneDialog(string caption){Check(caption.StartsWith("Выберите плоскость"),"plane title");Closed=false;}
        public PlaneDialog TopBlock {get{return this;}}
        public string Label {get;set;}
        public void AddItem(string kind,string id){
            Check(kind==(id=="plane"?"Specify Plane":id=="repeatOffset"?"Button":"Label"),"plane block type "+id);
            fields.Add(id,new Field());
        }
        public Field FindBlock(string id){return fields[id];}
        public void AddInitializeHandler(Action callback){init=callback;}
        public void AddDialogShownHandler(Action callback){shown=callback;}
        public void AddOkHandler(Func<int> callback){ok=callback;}
        public void AddUpdateHandler(Func<object,int> callback){update=callback;}
        public void Dispose(){Closed=true;}
        public PointDialog.Response LaunchInDialogMode(PointDialog.Mode mode){
            init();shown();
            var field=fields["plane"];
            Check(field.ShowShortcuts && field.StepStatusAsString=="Required" && fields["methods"].Label.Contains("Plane Dialog"),"plane controls");
            var work=Session.GetSession().Parts.Work;
            var basis=work.Planes.CreatePlane(new Point3d(0,0,12.33),new Vector3d(0,0,-1),SmartObject.UpdateOption.AfterModeling);
            field.Objects=new TaggedObject[]{basis};
            if(Answer==0){
                var shifted=work.Planes.CreatePlane(basis.Origin,basis.Normal,SmartObject.UpdateOption.AfterModeling);
                shifted.SetMethod(PlaneTypes.MethodType.Distance);shifted.SetGeometry(new NXObject[]{basis});
                shifted.SetExpression("1");shifted.Evaluate();field.Objects[0]=shifted;
            }else if(Answer==3){
                update(field);Check(fields["repeatOffset"].Enable,"offset available");
                update(fields["repeatOffset"]);update(fields["repeatOffset"]);
            }
            Preview=field.Objects[0].Tag;
            if(Answer==1||Answer==2)return Answer==1?PointDialog.Response.Cancel:PointDialog.Response.Back;
            Check(ok()==0,"plane OK");return PointDialog.Response.Ok;
        }
    }
    // Use the real collector, edges and CAM editors. Batch NX only needs a stand-in
    // for the window receiving the callbacks and the user's direct picks.
    internal sealed class CurvesDialog : IDisposable
    {
        internal static TaggedObject[] Picked;
        internal static ScCollector Collector;
        internal static bool Cancelled, Closed;
        public string Label {get;set;}
        public string LabelString {get;set;}
        public string Cue {get;set;}
        public int EntityType {get;set;}
        public int CurveRules {get;set;}
        public string DefaultCurveRulesAsString {get;set;}
        public string SelectModeAsString {get;set;}
        public string MaximumScopeAsString {get;set;}
        public bool CreateInterpartLink {get;set;}
        public string StepStatusAsString {get;set;}
        private Action init;
        private Func<int> ok;
        public CurvesDialog(){Closed=false;CreateInterpartLink=true;}
        public CurvesDialog TopBlock {get{return this;}}
        public void AddItem(string kind,string id){Check(kind==(id=="curves"?"Curve Collector":"Label"),"picker block");}
        public CurvesDialog FindBlock(string id){return this;}
        public void AddInitializeHandler(Action callback){init=callback;}
        public void AddOkHandler(Func<int> callback){ok=callback;}
        public void Dispose(){Closed=true;}
        public ScCollector GetCollectorObjectOfCurveCollector(){return Collector;}
        public TaggedObject[] GetSelectedObjects(){Check(!Closed && Collector==null,"read direct picks only when required");return Picked;}
        public PointDialog.Response LaunchInDialogMode(PointDialog.Mode mode){
            init();
            Check(EntityType==(1|4)&&CurveRules==(1|2|4|8|64)&&DefaultCurveRulesAsString=="Single Curve"&&
                LabelString.Contains("кромки")&&SelectModeAsString=="Multiple"&&StepStatusAsString=="Required"&&
                MaximumScopeAsString=="Within Work Part Only"&&!CreateInterpartLink,"curve and edge selection options");
            if(Cancelled)return PointDialog.Response.Cancel;
            Check(ok()==0,"edge selection OK");return PointDialog.Response.Ok;
        }
    }
    private static void TestModelEdges(Part p, string op){
        var j=Job(op);var uf=j.Uf;
        var mark=j.Session.SetUndoMark(Session.MarkVisibility.Visible,"edge test");
        Tag feature,body;
        uf.Modl.CreateCyl1(FeatureSigns.Nullsign,new double[]{5,0,0},"6","12",new double[]{0,0,1},out feature);
        uf.Modl.AskFeatBody(feature,out body);
        var top=Array.Find(((Body)NXObjectManager.Get(body)).GetEdges(),e=>e.SolidEdgeType==Edge.EdgeType.Circular&&
            PatternEngine.ReadSource(p,uf,e.Tag,false).A.Z>5.99);
        Check(top!=null,"top ring");
        int curves=Curves(p);
        CurvesDialog.Picked=new TaggedObject[]{top,top};
        Check(j.PickCurves()&&CurvesDialog.Closed&&j.Sources.Count==1&&j.Sources[0].Tag==top.Tag,"deduplicate edge");
        CurvesDialog.Cancelled=true;CurvesDialog.Picked=null;
        Check(!j.PickCurves()&&j.Sources.Count==1&&j.Sources[0].Tag==top.Tag,"cancel keeps edge");
        CurvesDialog.Cancelled=false;
        Check(!j.PickCurves()&&j.Sources.Count==1,"empty selection keeps edge");
        Array.Clear(j.Points,0,3);
        PatternEngine.Apply(j,1,1,true,true,true,false,false,.25);
        var rows=AssignedCatalog.Read(j).Rows;
        Check(rows.Count==2 && Curves(p)==curves && rows.TrueForAll(x=>x.Closed&&x.Raw.Tags.Length==1&&
            x.Raw.Tags[0]==top.Tag&&x.Tanto==(x.Role==0)),"original edge only, without extracted curves");
        var grid=Job(op);grid.Sources.Add(top);
        PatternEngine.Apply(grid,2,2,true,true,false,true,false,-.075);
        rows=AssignedCatalog.Read(grid).Rows;
        Check(rows.Count==8&&Curves(p)==curves+3&&rows.FindAll(x=>x.Raw.Tags[0]==top.Tag).Count==2&&
            rows.TrueForAll(x=>x.Closed && x.Raw.Tags.Length==1 && x.Tanto==(x.Role==1) &&
            (x.Role==0 ? x.Raw.Members[0].has_stock==1&&x.Raw.Members[0].stock==-.075 : x.Raw.Members[0].has_stock==0)),
            "2x2 ring, shared copies, updated stock and positions");
        var trim=Job(op);trim.Sources.Add(top);
        PatternEngine.Apply(trim,1,1,true,false,false,false,true,-.075);
        rows=AssignedCatalog.Read(trim).Rows;
        Check(rows.Count==5&&rows.FindAll(x=>x.Role==0&&x.Raw.Tags[0]==top.Tag).Count==1&&Curves(p)==curves+3,
            "replacement retains the original edge exactly once");
        var revise=Job(op);revise.Sources.Add(top);
        PatternEngine.Apply(revise,1,1,true,false,true,false,true,.09);
        rows=AssignedCatalog.Read(revise).Rows;
        Check(rows.Count==5&&rows.Exists(x=>x.Role==0&&x.Raw.Tags[0]==top.Tag&&x.Tanto&&x.Raw.Members[0].stock==.09),
            "reselect edge in replacement mode");
        uf.Modl.CreateBlock1(FeatureSigns.Nullsign,new double[]{50,0,0},new[]{"10","12","14"},out feature);
        uf.Modl.AskFeatBody(feature,out body);
        var box=(Body)NXObjectManager.Get(body);
        var face=Array.Find(box.GetFaces(),f=>Array.TrueForAll(f.GetEdges(),e=>{
            Point3d start,end;e.GetVertices(out start,out end);return Math.Abs(start.Z-14)<1e-7&&Math.Abs(end.Z-14)<1e-7;}));
        var loop=Job(op);
        CurvesDialog.Collector=p.ScCollectors.CreateCollector();
        try{
            CurvesDialog.Collector.ReplaceRules(new SelectionIntentRule[]{p.ScRuleFactory.CreateRuleEdgeFace(new[]{face})},false);
            Check(loop.PickCurves()&&loop.Sources.Count==4&&loop.Sources.TrueForAll(x=>x is Edge),"Face Edges collector");
        }finally{CurvesDialog.Collector.Destroy();CurvesDialog.Collector=null;}
        PatternEngine.Apply(loop,2,1,true,false,true,false,false,.17);
        rows=AssignedCatalog.Read(loop).Rows;
        Check(rows.FindAll(x=>x.Role==0&&x.Closed&&x.Raw.Tags.Length==4&&Array.TrueForAll(x.Raw.Members,
            m=>m.has_stock==1&&m.stock==.17)).Count==2,"edge loop and copy");
        var mixed=Job(op);
        var side=face.GetEdges()[0];Point3d a,b;side.GetVertices(out a,out b);
        var line=p.Curves.CreateLine(b,new Point3d(b.X+5,b.Y+5,b.Z));
        CurvesDialog.Picked=new TaggedObject[]{side,line,side,null,line};
        Check(mixed.PickCurves()&&mixed.Sources.Count==2&&mixed.Sources[0].Tag==side.Tag&&mixed.Sources[1].Tag==line.Tag,
              "mixed curves and edges, selection order");
        CurvesDialog.Picked=new TaggedObject[]{side,face};
        bool rejected=false;
        try{mixed.PickCurves();}catch(InvalidOperationException){rejected=true;}
        Check(rejected&&mixed.Sources.Count==2&&mixed.Sources[1].Tag==line.Tag,"unsupported raw face must not truncate previous picks");
        CurvesDialog.Picked=null;
        PatternEngine.Apply(mixed,2,1,true,false,false,false,false,.08);
        rows=AssignedCatalog.Read(mixed).Rows;
        Check(rows.FindAll(x=>x.Role==0&&!x.Closed&&x.Raw.Tags.Length==2&&Array.TrueForAll(x.Raw.Members,
            m=>m.has_stock==1&&m.stock==.08)).Count==2,"connected edge and line with copy");
        var retry=Job(op);retry.Sources.Add(side);retry.Sources.Add(line);
        PatternEngine.Apply(retry,1,1,true,false,true,false,true,.04);
        rows=AssignedCatalog.Read(retry).Rows;
        Check(rows.FindAll(x=>x.Role==0).Count==3 && rows.Exists(x=>x.Tanto&&x.Raw.Tags.Length==2&&
            Array.IndexOf(x.Raw.Tags,side.Tag)>=0&&Array.IndexOf(x.Raw.Tags,line.Tag)>=0&&
            Array.TrueForAll(x.Raw.Members,m=>m.stock==.04)),"reselect retained mixed contour");
        j.Session.UndoToMark(mark,null);j.Session.DeleteUndoMark(mark,null);
        Check(AssignedCatalog.Read(Job(op)).Rows.Count==0,"undo model edge cases");
        Say("PASS "+op+" circular edge, Face Edges, mixed picks, cancel, direct, pattern, selective replacement and stock.");
    }

    private static void TestSides(Part p, string op){
        ToolSide? side;
        var inside=ToolSide.InsideOrLeft;var outside=ToolSide.OutsideOrRight;
        Check(BoundarySides.Parse("TANTO/Inside",out side)==1&&side==inside,"parse inside");
        Check(BoundarySides.Parse("TANTO/Outside",out side)==1&&side==outside,"parse outside");
        Check(BoundarySides.Parse("ON",out side)==0&&!side.HasValue,"ON has no side token");
        Check(BoundarySides.Parse("source",out side)==-1&&!side.HasValue,"inherit original side");
        Check(BoundarySides.Parse("TANTO",out side)==1&&!side.HasValue,"automatic side");
        foreach(string value in new[]{"ON/Inside","source/Outside","TANTO/invalid"}){
            bool bad=false;
            try{BoundarySides.Parse(value,out side);}catch(ArgumentException){bad=true;}
            Check(bad,"invalid side "+value);
        }
        var j=Job(op);var session=j.Session;
        var start=session.SetUndoMark(Session.MarkVisibility.Visible,"sides test");
        var circle=p.Curves.CreateArc(new Point3d(20,20,0),new Vector3d(1,0,0),new Vector3d(0,1,0),3,0,2*Math.PI);
        var line=p.Curves.CreateLine(new Point3d(2,0,0),new Point3d(6,0,0));
        j.Sources.Add(circle);j.Sources.Add(line);
        var count=Curves(p);
        PatternEngine.Apply(j,1,1,true,true,true,true,false,.14,inside,outside);
        var original=AssignedCatalog.Read(j);
        Check(original.Rows.Count==4&&original.Rows.TrueForAll(x=>x.Tanto&&x.Side==(x.Role==0?inside:outside))&&
              original.Rows.FindAll(x=>x.Closed).Count==2&&j.Report.Contains("Inside / Left")&&j.Report.Contains("Outside / Right"),"closed and open role sides");
        var flip=Job(op);flip.Sources.Add(circle);
        PatternEngine.Apply(flip,1,1,true,true,true,true,false,null,outside,inside);
        var changed=AssignedCatalog.Read(flip);
        Check(changed.Rows.Count==4&&Curves(p)==count&&changed.Rows.TrueForAll(x=>x.Side==(x.Closed==(x.Role==0)?outside:inside)),
              "side-only change, no duplicate");
        Check(changed.Rows.TrueForAll(x=>x.Role!=0||x.Raw.Members[0].stock==.14),"keep stock during side change");
        var grid=Job(op);grid.Sources.Add(circle);
        PatternEngine.Apply(grid,2,1,true,true,true,true,false,-.03,inside,outside);
        var mid=AssignedCatalog.Read(grid);
        Check(mid.Rows.Count==6 && Curves(p)==count+1 &&mid.Rows.TrueForAll(x=>x.Side==(x.Role==0?inside:outside))&&
            mid.Rows.TrueForAll(x=>x.Role!=0||x.Raw.Members[0].stock==(x.Closed?-.03:.14)),"model copies and selective stock");
        var on=Job(op);on.Sources.Add(circle);
        PatternEngine.Apply(on,1,1,true,true,false,false,false,null,outside,inside);
        var off=AssignedCatalog.Read(on);
        Check(off.Rows.Count==6 && off.Rows.TrueForAll(x=>x.Side==(x.Role==0?inside:outside)&&
             x.Tanto==(x.Raw.Tags[0]!=circle.Tag)),"ON keeps existing side even if stale values were passed");
        var pick=off.Rows.Find(x=>x.Role==0&&x.Raw.Tags[0]==circle.Tag);
        var assign=Job(op);
        AssignedPattern.Apply(assign,off,new[]{pick.Id},2,1,false,new[]{true,true},new[]{1,1},.075,outside,inside);
        var after=AssignedCatalog.Read(assign);
        Check(after.Rows.Count==8&&after.Rows.FindAll(x=>x.Closed&&x.Tanto&&x.Side==(x.Role==0?outside:inside)).Count==4&&
              after.Rows.FindAll(x=>x.Role==0&&x.Raw.Members[0].stock==.075).Count==2,"existing and copied operation boundaries");
        var open=after.Rows.Find(x=>x.Role==0&&!x.Closed);
        var right=Job(op);
        AssignedPattern.Apply(right,after,new[]{open.Id},1,1,true,new[]{false,false},new[]{1,-1},null,outside,null);
        var latest=AssignedCatalog.Read(right);
        Check(latest.Rows.Count==8&&latest.Rows.Exists(x=>x.Role==0&&!x.Closed&&x.Side==outside&&x.Raw.Members[0].stock==.14),
              "operation side only");
        var old=latest.Rows.Find(x=>x.Role==0&&x.Raw.Tags[0]==circle.Tag);
        var keep=Job(op);
        AssignedPattern.Apply(keep,latest,new[]{old.Id},2,1,true,new[]{false,false},new[]{-1,-1},null,inside,null);
        var kept=AssignedCatalog.Read(keep);
        Check(kept.Rows.Count==9&&kept.Rows.FindAll(x=>x.Role==0&&x.Closed&&x.Side==outside&&x.Raw.Members[0].stock==.075).Count==3,
              "source mode keeps original side");
        var switchOff=Job(op);
        var current=kept.Rows.Find(x=>x.Role==0&&x.Raw.Tags[0]==circle.Tag);
        AssignedPattern.Apply(switchOff,kept,new[]{current.Id},1,1,true,new[]{false,false},new[]{0,0},null,inside,outside);
        Check(AssignedCatalog.Read(switchOff).Rows.Exists(x=>x.Role==0&&x.Raw.Tags[0]==circle.Tag&&!x.Tanto&&x.Side==outside),
              "ON in operation section ignores hidden side");
        session.UndoToMark(start,null);session.DeleteUndoMark(start,null);
        Check(AssignedCatalog.Read(Job(op)).Rows.Count==0,"undo sides test");
        Say("PASS "+op+" independent Inside/Outside and Left/Right in both sections, ON, source, stock, copies and undo.");
    }

    private static void TestDirect(Part p,string op){
        var j=Job(op);
        Array.Clear(j.Points,0,3);
        var start=j.Session.SetUndoMark(Session.MarkVisibility.Visible,"direct test");
        var circle=p.Curves.CreateArc(new Point3d(12,8,11.33),new Vector3d(1,0,0),new Vector3d(0,1,0),2,0,2*Math.PI);
        j.Sources.Add(circle);
        int curves=Curves(p),ops=Operations(p);
        for(int answer=0;answer<4;answer++){
            PlaneDialog.Answer=answer;
            var before=j.Plane;
            if(answer==1||answer==2)Check(!j.PickPlane() && before==j.Plane,"plane cancel/back");
            else Check(j.PickPlane(),"plane confirmation");
            Check(PlaneDialog.Closed && j.Uf.Obj.AskStatus(PlaneDialog.Preview)!=UFConstants.UF_OBJ_ALIVE,"preview cleanup");
            var data=new UFCambnd.BoundaryData();j.Plane.SetDefinition(ref data);
            Check(Math.Abs(data.origin[2]-11.33)<1e-6 && data.matrix[8]<-.999,"evaluated offset "+j.Plane.Description);
        }
        try{PatternEngine.Apply(j,1,1,true,true,false,true);}finally{Say(j.Report);}
        var read=AssignedCatalog.Read(j);
        Check(read.Rows.Count==2 && read.Rows.TrueForAll(a=>a.Closed&&a.Raw.Tags.Length==1&&a.Raw.Tags[0]==circle.Tag&&
            a.Tanto==(a.Role==1)&&j.Plane.SamePlane(a.Raw.Definition)),"direct Part ON and Blank TANTO");
        Check(Curves(p)==curves && Operations(p)==ops && j.Report.Contains("Без массива") && !j.Report.Contains("Точка X"),"no copies or points");
        var again=Job(op);again.Sources.Add(circle);again.Plane=j.Plane;
        PatternEngine.Apply(again,1,1,true,true,false,true);
        Check(AssignedCatalog.Read(again).Rows.Count==2 && Curves(p)==curves,"direct reuse");
        j.Session.UndoToMark(start,null);j.Session.DeleteUndoMark(start,null);
        Check(AssignedCatalog.Read(j).Rows.Count==0,"undo direct");
        Say("PASS direct assignment, offset and repeat, undo and no extra curves.");
    }
    private static void TestCounts(Part p,string op){
        var j=Job(op);
        Check(j.PartCount==0 && j.BlankCount==0,"empty sets must ignore the editor placeholder");
        var start=j.Session.SetUndoMark(Session.MarkVisibility.Visible,"counts fixture");
        j.Sources.Add(p.Curves.CreateLine(new Point3d(2,0,11.33),new Point3d(3,0,11.33)));
        j.Sources.Add(p.Curves.CreateLine(new Point3d(3,0,11.33),new Point3d(3,2,11.33)));
        j.Sources.Add(p.Curves.CreateLine(new Point3d(3,2,11.33),new Point3d(4,2,11.33)));
        PatternEngine.Apply(j,3,1,true,false);
        var saved=AssignedCatalog.Read(j);
        Check(saved.Rows.Count==3 && saved.Rows.TrueForAll(row=>row.Raw.Tags.Length==3),"three contours of three curves");
        var view=Job(op);
        Check(view.PartCount==3 && view.BlankCount==0,"count contours independent of member count");
        int original=view.Selected;
        view.ChooseOperation(view.Operations.FindIndex(o=>o.Name=="PLANAR_MILL"));
        Check(view.PartCount==0 && view.BlankCount==0,"reset on operation change");
        view.ChooseOperation(original);
        Check(view.PartCount==3 && view.BlankCount==0,"read again on return");
        saved.CheckCurrent(view);
        j.Session.UndoToMark(start,null);j.Session.DeleteUndoMark(start,null);
        view.ChooseOperation(original);
        Check(view.PartCount==0 && view.BlankCount==0,"re-read empty operation after undo");
        Say("PASS existing boundary counts, multi-curve contours, switching operations and undo.");
    }
    private static void TestReplace(Part p,string op){
        var s=Session.GetSession();
        var start=s.SetUndoMark(Session.MarkVisibility.Visible,"replace fixture");
        var a=p.Curves.CreateArc(new Point3d(2,3,11.33),new Vector3d(1,0,0),new Vector3d(0,1,0),1,0,2*Math.PI);
        var b=p.Curves.CreateArc(new Point3d(8,3,11.33),new Vector3d(1,0,0),new Vector3d(0,1,0),1,0,2*Math.PI);
        var c=p.Curves.CreateArc(new Point3d(14,3,11.33),new Vector3d(1,0,0),new Vector3d(0,1,0),1,0,2*Math.PI);
        int curves=Curves(p),ops=Operations(p);
        var seed=Job(op);seed.Sources.Add(a);
        PatternEngine.Apply(seed,1,1,true,true);
        var append=Job(op);append.Sources.Add(b);
        PatternEngine.Apply(append,1,1,true,true);
        var prior=AssignedCatalog.Read(append);
        Check(prior.Rows.Count==4,"normal mode must append");
        for(int r=0;r<2;r++){
            var j=Job(op);j.Sources.Add(b);Array.Clear(j.Points,0,3);
            PatternEngine.Apply(j,1,1,r==0,r==1,true,true,true);
            var after=AssignedCatalog.Read(j);
            var current=Job(op);
            Check(current.PartCount==(r==0?1:2) && current.BlankCount==(r==1?1:2),"independent counts after replacement");
            Check(after.Before[1-r].SameAs(prior.Before[1-r]) && after.Rows.Count==3,"only selected destination");
            Check(after.Rows.Exists(x=>x.Role==r && x.Tanto && x.Raw.Tags[0]==b.Tag) && j.Note.Contains("Удалено границ: 2."),"reselect an old curve");
            Check(Curves(p)==curves && j.Uf.Obj.AskStatus(a.Tag)==UFConstants.UF_OBJ_ALIVE,"original geometry retained");
            bool recycled,unavailable;s.UndoLastNVisibleMarks(1,out recycled,out unavailable);
            Check(!unavailable && Curves(p)==curves,"one undo");prior.CheckCurrent(j);
        }
        var grid=Job(op);grid.Sources.Add(c);
        grid.Plane=new PlanarBoundaryPlane(p,grid.Uf,new Point3d(0,0,11.33),new Vector3d(0,0,-1));
        Remaining=3;bool interrupted=false;
        try{PatternEngine.Apply(grid,2,2,true,true,true,false,true);}
        catch(InvalidOperationException e){interrupted=e.Message=="Injected append interruption";}
        Check(interrupted && !grid.UndoUncertain && !grid.Finished && Curves(p)==curves,"replacement rollback");
        prior.CheckCurrent(grid);
        PatternEngine.Apply(grid,2,2,true,true,true,false,true);
        var result=AssignedCatalog.Read(grid);
        Check(result.Rows.Count==8 && Curves(p)==curves+3 && Operations(p)==ops,"replace both with shared grid");
        Check(result.Rows.TrueForAll(row=>row.Tanto==(row.Role==0) && grid.Plane.SamePlane(row.Raw.Definition) &&
            row.Raw.Tags[0]!=a.Tag && row.Raw.Tags[0]!=b.Tag),"old assignments removed, new plane and positions verified");
        s.UndoToMark(start,null);s.DeleteUndoMark(start,null);
        Say("PASS curve replacement in one or both roles, shared grid, original geometry, single undo and rollback.");
    }
    private static void TestStock(Part p,string op){
        Check(MemberStock.Parse(" +0,12 ")==.12 && MemberStock.Parse("-.3")==-.3 && MemberStock.Parse("0")==0,"stock decimals");
        foreach(var invalid in new[]{"", "1.2,3", "1e3", "NaN", "Infinity", "0\0"}){
            bool refused=false;
            try{MemberStock.Parse(invalid);}catch(ArgumentException){refused=true;}
            Check(refused,"bad stock input "+invalid);
        }
        var first=Job(op);
        var mark=first.Session.SetUndoMark(Session.MarkVisibility.Visible,"member stock fixture");
        var circle=p.Curves.CreateArc(new Point3d(0,12,11.33),new Vector3d(1,0,0),new Vector3d(0,1,0),2,0,2*Math.PI);
        first.Sources.Add(circle);
        PatternEngine.Apply(first,1,1,true,true,false,true,false,.33);
        var seed=AssignedCatalog.Read(first);
        Check(seed.Rows.Count==2 && seed.Rows[0].Raw.Members[0].has_stock==1 &&
              seed.Rows[0].Raw.Members[0].stock==.33 && seed.Rows[1].Raw.Members[0].has_stock==0,"only Part has Stock");
        var line=p.Curves.CreateLine(new Point3d(0,4,0),new Point3d(5,4,0));
        var end=p.Curves.CreateLine(new Point3d(5,4,0),new Point3d(5,6,0));
        var add=Job(op);add.Sources.Add(line);add.Sources.Add(end);
        PatternEngine.Apply(add,2,1,true,true,true,false,false,.15);
        var mid=AssignedCatalog.Read(add);
        Check(mid.Rows.Count==6 && mid.Rows.FindAll(x=>x.Role==0 && x.Raw.Tags.Length==2 && x.Tanto &&
              Array.TrueForAll(x.Raw.Members,m=>m.has_stock==1&&m.stock==.15)).Count==2,"stock on entire TANTO chain and copy");
        Check(mid.Rows.Exists(x=>x.Raw.Key==seed.Rows[0].Raw.Key)&&mid.Rows.Exists(x=>x.Raw.Key==seed.Rows[1].Raw.Key),"unrelated contours");
        var repeat=Job(op);repeat.Sources.Add(line);repeat.Sources.Add(end);
        PatternEngine.Apply(repeat,1,1,true,false,true,false,false,-.025);
        var orig=AssignedCatalog.Read(repeat);
        var source=orig.Rows.Find(x=>x.Role==0&&Array.IndexOf(x.Raw.Tags,line.Tag)>=0);
        Check(orig.Rows.Count==6 && source.Tanto && Array.TrueForAll(source.Raw.Members,m=>m.has_stock==1&&m.stock==-.025),"revise original without duplicate");
        Check(mid.Before[1].SameAs(orig.Before[1]),"Blank untouched on revision");
        var again=Job(op);
        var inner=first.Session.SetUndoMark(Session.MarkVisibility.Visible,"member stock only");
        AssignedPattern.Apply(again,orig,new[]{source.Id},1,1,true,new[]{false,false},new[]{-1,-1},0);
        var zero=AssignedCatalog.Read(again);
        Check(zero.Rows.Count==6 && zero.Rows.Exists(x=>x.Role==0 && x.Tanto && Array.IndexOf(x.Raw.Tags,line.Tag)>=0 &&
              Array.TrueForAll(x.Raw.Members,m=>m.has_stock==1&&m.stock==0)),"explicit zero");
        first.Session.UndoToMark(inner,null);first.Session.DeleteUndoMark(inner,null);
        orig.CheckCurrent(Job(op));
        var keep=Job(op);
        AssignedPattern.Apply(keep,orig,new[]{source.Id},2,1,true,new[]{false,false},new[]{-1,-1});
        var clone=AssignedCatalog.Read(keep);
        Check(clone.Rows.FindAll(x=>x.Role==0&&x.Raw.Tags.Length==2&&Array.TrueForAll(x.Raw.Members,m=>m.has_stock==1&&m.stock==-.025)).Count==2,
              "without override source stock copied");
        var selected=clone.Rows.Find(x=>x.Role==0&&Array.IndexOf(x.Raw.Tags,line.Tag)>=0);
        var edit=Job(op);
        AssignedPattern.Apply(edit,clone,new[]{selected.Id},2,1,false,new[]{true,true},new[]{0,1},.2);
        var after=AssignedCatalog.Read(edit);
        Check(after.Rows.Count==9 && after.Rows.FindAll(x=>x.Role==0&&!x.Tanto&&x.Raw.Tags.Length==2&&
              Array.TrueForAll(x.Raw.Members,m=>m.has_stock==1&&m.stock==.2)).Count==2,"explicit new and existing Part stock");
        Check(after.Rows.FindAll(x=>x.Role==1&&Array.Exists(x.Raw.Members,m=>m.has_stock!=0&&m.stock==.2)).Count==0,"never apply Part override to Blank");
        Check(after.Rows.Exists(x=>x.Raw.Key==seed.Rows[0].Raw.Key),"nonselected Part unchanged");
        var blocked=Job(op);blocked.Sources.Add(circle);bool refusedBlank=false;
        try{PatternEngine.Apply(blocked,1,1,false,true,false,false,true,.1);}catch(ArgumentException){refusedBlank=true;}
        Check(refusedBlank,"stock with no Part destination");
        after.CheckCurrent(Job(op));
        var rollback=Job(op);rollback.Sources.Add(circle);
        int total=Curves(p);Remaining=2;bool interrupted=false;
        try{PatternEngine.Apply(rollback,2,1,true,false,false,false,true,.17);}
        catch(InvalidOperationException ex){interrupted=ex.Message.Contains("Injected");}
        Check(interrupted&&!rollback.UndoUncertain&&total==Curves(p),"rollback stock replacement");
        after.CheckCurrent(Job(op));
        first.Session.UndoToMark(mark,null);first.Session.DeleteUndoMark(mark,null);
        Check(AssignedCatalog.Read(Job(op)).Rows.Count==0,"undo stock fixture");
        Say("PASS "+op+" custom member stock, signed inputs, OFF, zero, copy, selective override, blank protection and rollback.");
    }

    internal static void Run(){
        var s=Session.GetSession();PartLoadStatus load;
        var p=(Part)s.Parts.OpenBaseDisplay(Path.Combine(Environment.GetEnvironmentVariable("PC_QA"),"sample.prt"),out load);load.Dispose();
        if(!s.IsCamSessionInitialized())s.CreateCamSession();var uf=UFSession.GetUFSession();
        string op="PLANAR_PROFILING";var job=Job(op);
        TestPointPicking(Job(op),p);
        TestModelEdges(p,op);
        TestModelEdges(p,"PLANAR_MILL");
        TestSides(p,op);
        TestSides(p,"PLANAR_MILL");
        TestDirect(p,op);
        TestCounts(p,op);
        TestStock(p,op);
        TestStock(p,"PLANAR_MILL");
        TestReplace(p,op);
        var line=p.Curves.CreateLine(new Point3d(214,0,11.33),new Point3d(216,0,11.33));line.SetName("Engraving S");
        job.Sources.Add(line);job.Plane=new PlanarBoundaryPlane(p,uf,new Point3d(108,-108,11.33),new Vector3d(0,0,-1));
        PatternEngine.Apply(job,1,1,true,false,false,false);
        var again=Job(op);var cat=AssignedCatalog.Read(again);
        Check(cat.Rows.Count==1 && cat.Rows[0].Problem==null && !cat.Rows[0].Closed && !cat.Rows[0].Tanto,"Open source "+(cat.Rows.Count>0?cat.Rows[0].Problem:"none"));
        int curves=Curves(p),ops=Operations(p);var begin=s.SetUndoMark(Session.MarkVisibility.Visible,"100 test");
        try{AssignedPattern.Apply(again,cat,new[]{0},10,10,true,new[]{false,false},new[]{-1,-1});}finally{Say(again.Report);}
        var check=AssignedCatalog.Read(again);Check(check.Rows.Count==100 && Curves(p)==curves+99 && Operations(p)==ops,"100 positions, 99 curves, same operations");
        var full=Job(op);Check(full.PartCount==100 && full.BlankCount==0,"100 existing Part contours");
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
        var replace=Job("PLANAR_MILL");replace.Sources.Add(circle);
        PatternEngine.Apply(replace,1,1,true,false,false,false,true,.075);
        var mixed=AssignedCatalog.Read(replace).Rows;
        Check(mixed.Count==2 && mixed.Exists(row=>row.Raw.Tags[0]==circle.Tag) &&
              mixed.Exists(row=>row.Raw.Tags[0]==edges[0] && row.Raw.Members[0].has_stock==1 &&
                Math.Abs(row.Raw.Members[0].stock-.12)<1e-6),"preserve edge and member stock during replacement");
        // An orphaned boundary can survive a successful save and fail only on explicit unload (NX 580079).
        string file=p.FullPath;
        using(var save=p.Save(BasePart.SaveComponents.False,BasePart.CloseAfterSave.False))
            Check(save.NumberUnsavedParts==0,"save disposable part");
        p.Close(BasePart.CloseWholeTree.True,BasePart.CloseModified.CloseModified,null);
        Check(s.Parts.Work==null,"part still loaded after PATTERN_CURVE");
        p=(Part)s.Parts.OpenBaseDisplay(file,out load);
        using(load) Check(load.NumberUnloadedParts==0,"reopen saved part");
        var restored=Job("PLANAR_MILL");
        Check(restored.PartCount==2 && AssignedCatalog.Read(restored).Rows.Count==2,
              "expected only the original edge and the replacement circle after reload");
        var savedRows=AssignedCatalog.Read(restored).Rows;
        Check(savedRows.Exists(x=>x.Raw.Members[0].has_stock==1&&Math.Abs(x.Raw.Members[0].stock-.075)<1e-8)&&
              savedRows.Exists(x=>x.Raw.Members[0].has_stock==1&&Math.Abs(x.Raw.Members[0].stock-.12)<1e-8),"old and new stocks after reopen");
        p.Close(BasePart.CloseWholeTree.True,BasePart.CloseModified.CloseModified,null);
        Check(s.Parts.Work==null,"reloaded part still open");
        Say("PASS save, explicit close, reopen, persisted boundaries and second close.");
        Say("ALL CHECKS PASSED");
    }
}
