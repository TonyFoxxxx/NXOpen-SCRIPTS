using System;
using System.Collections.Generic;

// A standalone UI block can hold the entire selection with no model ScCollector.
// When a rule collector is present, its membership can be larger than the seed on the UI block.
partial class Journal
{
    const string Title="Экспорт DXF — fixture";
    class NXException:Exception {internal NXException(string m):base(m){}}
    struct Tag {internal int Value;}
    class TaggedObject {}
    class NXObject:TaggedObject {internal Tag Tag;internal NXObject(int n){Tag=new Tag{Value=n};}}
    class Edge:NXObject{internal Edge(int n):base(n){}}
    class Curve:NXObject{internal Curve(int n):base(n){}}
    class Face:NXObject{internal Face(int n):base(n){}}
    class UI {internal RuleDialog CreateSnapDialog(string t){Need(t.StartsWith(Title)&&Neo.Parked,"title and NX owner");return new RuleDialog();}}
    static class Neo {internal static bool Parked;internal static void Suspend(){Parked=true;}}
    class ScCollector
    {
        internal TaggedObject[] GetObjects(){
            Need(IsOpen,"evaluate inside OK");
            if(EvaluationError)throw new NXException("rule evaluation failed");
            return Members;
        }
    }
    class Block {
        internal string Label;readonly Dictionary<string,Block> labels=new Dictionary<string,Block>();
        internal Block FindBlock(string id){if(id=="dxfCurves")return Picker;if(!labels.ContainsKey(id))labels[id]=new Block();return labels[id];}
    }
    class CurveBlock:Block
    {
        internal string LabelString,Cue,DefaultCurveRulesAsString,SelectModeAsString,MaximumScopeAsString,InterpartSelectionAsString,StepStatusAsString;
        internal int EntityType,CurveRules;internal bool CreateInterpartLink=true;
        internal ScCollector GetCollectorObjectOfCurveCollector(){
            Need(IsOpen,"read collector inside OK");
            if(LookupError)throw new NXException("no bound model collector");
            return Bound?new ScCollector():null;
        }
        internal TaggedObject[] GetSelectedObjects(){Need(IsOpen,"read UI selection inside OK");return Selected;}
    }
    class RuleDialog:IDisposable
    {
        internal enum DialogMode{Edit}internal enum DialogResponse{Ok,Cancel,Back}
        internal Block TopBlock=new Block();readonly List<string> added=new List<string>();Action init;Func<int> ok;
        internal void AddItem(string type,string id){added.Add(type+":"+id);}
        internal void AddInitializeHandler(Action cb){init=cb;}internal void AddOkHandler(Func<int> cb){ok=cb;}
        internal DialogResponse LaunchInDialogMode(DialogMode m)
        {
            Need(added.Contains("Curve Collector:dxfCurves"),"actual native collector");init();
            Need(added.Contains("Label:curveHeading")&&added.Contains("Label:ruleHelp")&&added.Contains("Label:ruleConfirm")
                &&TopBlock.FindBlock("curveHeading").Label.Contains("кривые")&&TopBlock.FindBlock("ruleHelp").Label.Contains("панели NX")
                &&TopBlock.FindBlock("ruleConfirm").Label.Contains("ОК"),"visible instructions in native dialog body");
            Need(Picker.CurveRules==(1|2|4|8|16|32|64|2048|8192|16384)&&Picker.EntityType==5,"ten NX rules; edge/curve result");
            Need(Picker.DefaultCurveRulesAsString=="Single Curve" && Picker.SelectModeAsString=="Multiple"&&Picker.MaximumScopeAsString=="Entire Assembly","native menu and assembly multi-selection");
            Need(Picker.InterpartSelectionAsString=="Simple"&&!Picker.CreateInterpartLink&&Picker.StepStatusAsString=="Required","selection cannot make links");
            if(Response==DialogResponse.Ok){IsOpen=true;ok();IsOpen=false;}return Response;
        }
        public void Dispose(){Disposed=true;}
    }
    static void Need(bool v,string m){if(!v)throw new Exception(m);}
    static bool IsOpen,Disposed,Bound,LookupError,EvaluationError;static CurveBlock Picker;
    static RuleDialog.DialogResponse Response;static TaggedObject[] Selected,Members;
    static NXObject[] Pick(params TaggedObject[] a){Selected=a;Disposed=false;Neo.Parked=false;Picker=new CurveBlock();try{return PickCurves(new UI());}finally{Need(Disposed,"dialog disposed");}}
    static void Same(NXObject[] got,params NXObject[] want){
        Need(got!=null&&got.Length==want.Length,"confirmed count");
        for(int i=0;i<want.Length;i++)Need(Object.ReferenceEquals(got[i],want[i]),"original ordered occurrence");
    }
    static int Run(){
        Edge e=new Edge(9),e2=new Edge(18);Curve c=new Curve(38);
        Response=RuleDialog.DialogResponse.Ok;
        Bound=false;Same(Pick(e),e); // Regression: V1.15 threw before it read the block.
        Same(Pick(e,e2,c,new Edge(9)),e,e2,c);
        LookupError=true;Same(Pick(c),c);LookupError=false;
        Bound=true;Members=new TaggedObject[]{e,e2,c,new Edge(9)};
        Same(Pick(e),e,e2,c); // A rule's evaluated chain, not just the clicked seed.
        Same(Pick(new Face(7)),e,e2,c); // Face rule must yield edges/curves, never the face.
        EvaluationError=true;
        try{Pick(e);throw new Exception("unexpected export of seed after failed evaluation");}catch(InvalidOperationException){}
        EvaluationError=false;
        Members=new TaggedObject[0];Same(Pick(e,c),e,c);
        Members=null;Same(Pick(e,e2,c),e,e2,c);
        foreach(var cancel in new[]{RuleDialog.DialogResponse.Back,RuleDialog.DialogResponse.Cancel}){Response=cancel;Need(Pick(e)==null,"no replacement on Back or Cancel");}
        Response=RuleDialog.DialogResponse.Ok;
        Bound=false;Same(Pick());Same(Pick(null));
        try{Pick(e,new Face(7));throw new Exception("unexpected partial export");}catch(InvalidOperationException){}
        Bound=true;Members=new TaggedObject[]{e,new Face(7)};
        try{Pick(e);throw new Exception("unexpected partial evaluated set");}catch(InvalidOperationException){}

        Bound=false;Selected=new TaggedObject[0];string hint;
        NXObject[] previous=new NXObject[]{e2},current=previous;
        Need(!TryUpdateCurveSelection(new UI(),ref current,out hint)&&Object.ReferenceEquals(current,previous)
            &&hint.Contains("Кривые не выбраны")&&hint.Contains("Прежний набор сохранён"),"empty OK keeps existing set");
        current=new NXObject[0];
        Need(!TryUpdateCurveSelection(new UI(),ref current,out hint)&&current.Length==0
            &&!hint.Contains("сохранён"),"empty first pick stays on selection step");
        Response=RuleDialog.DialogResponse.Cancel;current=previous;Selected=new TaggedObject[]{c};
        Need(!TryUpdateCurveSelection(new UI(),ref current,out hint)&&Object.ReferenceEquals(current,previous)
            &&hint.Contains("отменён"),"cancel cannot replace existing set");
        Response=RuleDialog.DialogResponse.Ok;Selected=new TaggedObject[]{c,e};
        Need(TryUpdateCurveSelection(new UI(),ref current,out hint)&&hint=="","confirmed retry accepts selection");
        Same(current,c,e);
        Console.WriteLine("native curve rule contract passed");return 0;
    }
    public static int Main(){return ManagedTestHost.Run(Run);}
}
