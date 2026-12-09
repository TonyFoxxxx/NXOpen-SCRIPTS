using System;
using System.Collections.Generic;

partial class Journal
{
    const string Title="Экспорт DXF — test";
    class NXException:Exception{}
    class TaggedObject{}
    class Face:TaggedObject{}
    struct Point3d{public double X,Y,Z;}
    static class UFConstants{internal const int UF_solid_type=70,UF_UI_SEL_FEATURE_PLANAR_FACE=101,UF_UI_SEL_FEATURE_ANY_FACE=102;}
    class Selection{
        internal enum SelectionAction{ClearAndEnableSpecific}
        internal struct MaskTriple{internal int Kind;internal MaskTriple(int type,int sub,int kind){Need(type==70&&sub==0,"only solid faces");Kind=kind;}}
    }
    class UI{
        internal PickDialog CreateSnapDialog(string title){Need(title.StartsWith(Title+" — "),"script title");return Last=new PickDialog();}
    }
    class Block{
        internal string Label;
        internal readonly Dictionary<string,Block> Items=new Dictionary<string,Block>();
        internal Block FindBlock(string id){return Items[id];}
    }
    class FaceBlock:Block{
        internal string LabelString,Cue,SelectModeAsString,MaximumScopeAsString,InterpartSelectionAsString,StepStatusAsString;
        internal bool CreateInterpartLink=true;internal TaggedObject[] Objects;internal int Mask;
        internal void SetSelectionFilter(Selection.SelectionAction action,Selection.MaskTriple[] mask){Mask=mask[0].Kind;}
        internal void SetSelectedObjects(TaggedObject[] a){Objects=a;}
        internal TaggedObject[] GetSelectedObjects(){Need(!Last.Disposed,"no reads after Dispose");return Objects;}
        internal Point3d PickPoint{get{Need(Last.InOk&&Intent=="region","query the displayed point only for region, during OK");return Hit;}}
    }
    class PickDialog:IDisposable{
        internal enum DialogMode{Edit} internal enum DialogResponse{Ok,Cancel,Back}
        internal Block TopBlock=new Block();internal FaceBlock Field;internal bool Disposed,InOk;int accepted;
        Action init,shown;Func<Block,int> update;Func<int> ok;
        internal void AddItem(string type,string id){
            if(type=="Label")TopBlock.Items.Add(id,new Block());
            else{Need(type=="Select Object","native selector");TopBlock.Items.Add(id,Field=new FaceBlock());}
        }
        internal void AddInitializeHandler(Action f){init=f;}internal void AddDialogShownHandler(Action f){shown=f;}
        internal void AddUpdateHandler(Func<Block,int> f){update=f;}internal void AddOkHandler(Func<int> f){ok=f;}
        internal void PerformOK(){accepted++;}
        internal void PerformCancel(){throw new Exception("unexpected failed initialization");}
        internal DialogResponse LaunchInDialogMode(DialogMode mode){
            init();string title=TopBlock.FindBlock("pickHeading").Label;
            Need(TopBlock.FindBlock("pickWhere").Label.Contains("NX")&&TopBlock.FindBlock("pickKeys").Label.Contains("Esc"),"instructions rendered in native labels");
            Need(TopBlock.FindBlock("pickEffect").Label.Contains(ExpectedEffect),"rule-specific visible effect");
            if(Intent=="projection")Need(title=="Выберите грань"&&Field.Cue.Contains("плоскую"),"projection heading and target");
            Need(Field.MaximumScopeAsString=="Entire Assembly"&&Field.SelectModeAsString=="Single"&&!Field.CreateInterpartLink&&Field.InterpartSelectionAsString=="Simple","single occurrence, no links");
            Need(Field.Mask==(Intent=="projection"?101:102),"intent face filter");
            update(Field);shown();update(TopBlock);update(Field);Need(accepted==0,"not accepted on opening, help update, or empty selection");
            Field.Objects=new TaggedObject[]{Occurrence};update(Field);update(Field);Need(accepted==1,"one click, one acceptance request");
            if(Outcome==DialogResponse.Ok){
                InOk=true;try{Need(ok()==0,"valid face");}finally{InOk=false;}
            }
            return Outcome;
        }
        public void Dispose(){Disposed=true;}
    }
    static PickDialog Last;static string Intent,ExpectedEffect;
    static PickDialog.DialogResponse Outcome;static readonly Face Occurrence=new Face();
    static Point3d Hit=new Point3d{X=-11.5,Y=27,Z=35.5};
    static void Need(bool value,string message){if(!value)throw new Exception(message);}
    static int Run(){
        string[][] cases={new[]{"projection","DXF"},new[]{"face","все рёбра"},new[]{"outer","внешние"},new[]{"rib","верхней"},new[]{"sheet","листового тела"},new[]{"body","этого тела"},new[]{"region","Точка щелчка"}};
        foreach(var row in cases){
            Intent=row[0];ExpectedEffect=row[1];
            foreach(PickDialog.DialogResponse answer in Enum.GetValues(typeof(PickDialog.DialogResponse))){
                Outcome=answer;Point3d p;Face f=AskModelFace(new UI(),Intent,out p);
                Need(Last.Disposed,"native blocks disposed");
                if(answer!=PickDialog.DialogResponse.Ok){Need(f==null&&p.X==0,"cancel does not commit selection or pick point");continue;}
                Need(Object.ReferenceEquals(f,Occurrence),"exact occurrence, not prototype");
                if(Intent=="region")Need(p.X==Hit.X&&p.Y==Hit.Y&&p.Z==Hit.Z,"actual region click, not a default origin");
            }
        }
        Console.WriteLine("native face picker contract passed");return 0;
    }
    public static int Main(){return ManagedTestHost.Run(Run);}
}
