using System;
using System.Collections.Generic;

// Exercise the production picker against NX-shaped callback lifetimes. The seed of a rule is
// deliberately not the membership of the chain; only the evaluated ScCollector has the three curves.
partial class Journal
{
    const string Title="Экспорт DXF — fixture";
    struct Tag {internal int Value;}
    class TaggedObject {}
    class NXObject:TaggedObject {internal Tag Tag;internal NXObject(int n){Tag=new Tag{Value=n};}}
    class Edge:NXObject{internal Edge(int n):base(n){}}
    class Curve:NXObject{internal Curve(int n):base(n){}}
    class Face:NXObject{internal Face(int n):base(n){}}
    class UI {internal RuleDialog CreateSnapDialog(string t){Need(t.StartsWith(Title)&&Neo.Parked,"title and NX owner");return new RuleDialog();}}
    static class Neo {internal static bool Parked;internal static void Suspend(){Parked=true;}}
    class ScCollector {internal TaggedObject[] GetObjects(){Need(IsOpen,"read expanded membership inside OK");return Items;}}
    class Block {internal string Label;internal Block FindBlock(string id){return id=="ruleHelp"?new Block():Picker;}}
    class CurveBlock:Block
    {
        internal string LabelString,Cue,DefaultCurveRulesAsString,SelectModeAsString,MaximumScopeAsString,InterpartSelectionAsString,StepStatusAsString;
        internal int EntityType,CurveRules;internal bool CreateInterpartLink=true;
        internal ScCollector GetCollectorObjectOfCurveCollector(){return new ScCollector();}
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
            Need(Picker.CurveRules==(1|2|4|8|16|32|64|2048|8192|16384)&&Picker.EntityType==5,"ten NX rules; edge/curve result");
            Need(Picker.DefaultCurveRulesAsString=="Single Curve" && Picker.SelectModeAsString=="Multiple"&&Picker.MaximumScopeAsString=="Entire Assembly","native menu and assembly multi-selection");
            Need(Picker.InterpartSelectionAsString=="Simple"&&!Picker.CreateInterpartLink&&Picker.StepStatusAsString=="Required","selection cannot make links");
            if(Response==DialogResponse.Ok){IsOpen=true;ok();IsOpen=false;}return Response;
        }
        public void Dispose(){Disposed=true;}
    }
    static void Need(bool v,string m){if(!v)throw new Exception(m);}
    static bool IsOpen,Disposed;static CurveBlock Picker;static RuleDialog.DialogResponse Response;static TaggedObject[] Items;
    static NXObject[] Pick(params TaggedObject[] a){Items=a;Disposed=false;Neo.Parked=false;Picker=new CurveBlock();try{return PickCurves(new UI());}finally{Need(Disposed,"dialog disposed");}}
    static int Run(){
        Edge e=new Edge(9),e2=new Edge(18);Curve c=new Curve(38);
        Response=RuleDialog.DialogResponse.Ok;var set=Pick(e,e2,c,new Edge(9));
        Need(set.Length==3&&set[0]==e&&set[1]==e2&&set[2]==c,"snapshot distinct occurrence tags; no seed substitution");
        foreach(var cancel in new[]{RuleDialog.DialogResponse.Back,RuleDialog.DialogResponse.Cancel}){Response=cancel;Need(Pick(e)==null,"no replacement on Back or Cancel");}
        Response=RuleDialog.DialogResponse.Ok;
        foreach(var bad in new TaggedObject[][]{new TaggedObject[0],new TaggedObject[]{e,new Face(7)}}){
            try{Pick(bad);throw new Exception("unexpected partial/empty export");}catch(InvalidOperationException){}}
        Console.WriteLine("native curve rule contract passed");return 0;
    }
    public static int Main(){return ManagedTestHost.Run(Run);}
}
