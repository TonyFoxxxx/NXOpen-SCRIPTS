using System;

partial class Journal
{
    const string Title="Экспорт DXF — test";
    class NXException:Exception{internal int ErrorCode;internal NXException(int code){ErrorCode=code;}}
    class TaggedObject{}
    class Face:TaggedObject{}
    struct Point3d{public double X,Y,Z;}
    static class UFConstants{
        internal const int UF_solid_type=70,UF_UI_SEL_FEATURE_PLANAR_FACE=21,UF_UI_SEL_FEATURE_ANY_FACE=20;
        internal const int UF_STD_ERR_USER_ABORT=1570003,USER_ABORT=875127;
    }
    class UFSession{
        static readonly UFSession session=new UFSession();
        internal static UFSession GetUFSession(){return session;}
        internal UFSession Abort{get{return this;}}
        internal void AskFlagStatus(out bool flag){flag=stopped;}
    }
    class UI{internal readonly Selection SelectionManager=new Selection();}
    // No SNAP factory or DLX stubs: only the typed, single-object overload is available.
    class Selection{
        internal enum SelectionScope{AnyInAssembly}
        internal enum SelectionAction{ClearAndEnableSpecific}
        internal enum Response{Cancel,Back,Ok,ObjectSelected,ObjectSelectedByName}
        internal struct MaskTriple{internal int Kind;internal MaskTriple(int type,int sub,int kind){Need(type==70&&sub==0,"solid only");Kind=kind;}}
        internal Response SelectTaggedObject(string cue,string title,SelectionScope scope,SelectionAction action,
            bool features,bool keep,MaskTriple[] mask,out TaggedObject obj,out Point3d hit){
            calls++;
            Need(title.StartsWith(heading)&&title.EndsWith(Title)&&cue.Contains("NX")&&cue.Contains("Esc")&&cue.Contains(effect),"instructions and title for "+intent);
            Need(!features&&!keep&&mask.Length==1&&mask[0].Kind==(intent=="projection"?21:20),"single face mask");
            if(error!=null)throw error;
            obj=selected;hit=cursor;stopped=stopOnReturn;return outcome;
        }
    }
    static int calls;
    static string intent,heading,effect;
    static Selection.Response outcome;
    static TaggedObject selected;
    static Point3d cursor;
    static bool stopped,stopOnReturn;
    static Exception error;
    static void Need(bool value,string message){if(!value)throw new Exception(message);}
    static Face Pick(){Point3d point;return AskModelFace(new UI(),intent,out point);}
    static void Expect<T>() where T:Exception{
        try{Pick();}catch(T){return;}
        throw new Exception("Expected "+typeof(T).Name);
    }
    static int Run(){
        var occurrence=new Face();
        foreach(string spec in new[]{"projection|Выберите грань|только рёбра","face|Выберите грань|все рёбра",
            "outer|Выберите грань|внешние","rib|Выберите верхнюю|верхней","sheet|Выберите листовую|граничные",
            "body|Выберите грань нужного|этого тела","region|Укажите область|Точка"}){
            string[] parts=spec.Split('|');intent=parts[0];heading=parts[1];effect=parts[2];
            cursor=new Point3d{X=0,Y=-37,Z=2};selected=occurrence;outcome=Selection.Response.ObjectSelected;
            Point3d point;Need(AskModelFace(new UI(),intent,out point)==occurrence&&point.Y==-37&&point.Z==2,"occurrence and click");
            outcome=Selection.Response.Cancel;Need(Pick()==null,"cancel ignores stale selection");
            outcome=Selection.Response.Back;Need(Pick()==null,"back ignores stale selection");
            outcome=Selection.Response.Ok;selected=null;Need(Pick()==null,"empty OK");
            outcome=Selection.Response.ObjectSelected;selected=new TaggedObject();Expect<InvalidOperationException>();
            selected=occurrence;outcome=Selection.Response.ObjectSelectedByName;
            if(intent=="region")Expect<InvalidOperationException>();else Need(Pick()==occurrence,"named face");
        }
        outcome=Selection.Response.ObjectSelected;cursor=new Point3d();Need(Pick()==occurrence,"region at origin");
        cursor.Z=Double.NaN;Expect<InvalidOperationException>();
        cursor.Z=Double.PositiveInfinity;Expect<InvalidOperationException>();
        error=new NXException(123);Expect<NXException>();
        foreach(int code in new[]{66,875127,1570003}){error=new NXException(code);Expect<OperationCanceledException>();}
        error=null;stopped=true;int before=calls;Expect<OperationCanceledException>();Need(calls==before,"Stop before picker");
        stopped=false;stopOnReturn=true;Expect<OperationCanceledException>();Need(stopped&&calls==before+1,"preserve NX Stop");
        intent="invalid";Expect<ArgumentException>();Need(calls==before+1,"unknown rule");
        Console.WriteLine("Face picker contract passed");return 0;
    }
    public static int Main(){return ManagedTestHost.Run(Run);}
}
