using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

enum Tag { Null = 0 }
class NXException : Exception {
    public int ErrorCode;
    public NXException(int code, string message) : base(message) { ErrorCode=code; }
}
namespace NXOpen.Utilities {
    static class NXObjectManager {
        internal static readonly Dictionary<Tag, object> Objects = new Dictionary<Tag, object>();
        internal static object Get(Tag tag) { return Objects[tag]; }
    }
}
namespace NXOpen.Annotations {
    struct Value { public int ValuePrecision; public double ItemValue; public string ValueExpression; }
}
class Disposable : IDisposable { public void Dispose() {} }
class Support { public Tag Tag; }
class Associativity : Disposable { public Support FirstObject, SecondObject; }
enum ArrowheadType { NoArrow, OpenArrow, ClosedArrow, ClosedSolidArrow, FilledArrow, TickMark }
enum ArrowDisplay { First, Second, Two, None }
enum ToleranceType { None, BilateralOneLine, BilateralTwoLines, UnilateralAbove, UnilateralBelow,
    LimitOneLine, LimitTwoLines, LimitLargerFirst, LimitLargerBelow, LimitsAndFits }
enum DimensionTextFormat { Decimal, Fraction }
enum DualDimensionPlacement { None, Below }
enum AngularDimensionFormat { FractionalDegrees, DegreesMinutes }
enum DimensionUnit { Millimeters, Meters, Inches }
class DisplayableObject { public enum ObjectFont { Dashed, Solid } }
struct LineCfw { public DisplayableObject.ObjectFont Font; public int Color, Width; }
class LineAndArrowPreferences : Disposable {
    public ArrowheadType FirstArrowType, SecondArrowType;
    public double ArrowheadLength, ArrowheadIncludedAngle;
    public LineCfw First, Second;
    public LineCfw GetFirstArrowheadCfw() { return First; }
    public LineCfw GetSecondArrowheadCfw() { return Second; }
    public void SetFirstArrowheadCfw(LineCfw x) { First=x; }
    public void SetSecondArrowheadCfw(LineCfw x) { Second=x; }
    public LineAndArrowPreferences Copy() { return (LineAndArrowPreferences)MemberwiseClone(); }
}
class UnitsFormatPreferences : Disposable {
    public DimensionTextFormat PrimaryDimensionTextFormat, DualDimensionTextFormat;
    public DimensionUnit PrimaryDimensionUnit;
    public DualDimensionPlacement DualDimensionPlacement;
    public AngularDimensionFormat AngularToleranceFormat;
    public bool FractionalDisplay;
}
class DimensionPreferences : Disposable {
    public ArrowDisplay ArrowDisplay;
    public UnitsFormatPreferences Units = new UnitsFormatPreferences();
    public UnitsFormatPreferences GetUnitsFormatPreferences() { return Units; }
}
class Dimension {
    public List<Associativity> Supports=new List<Associativity>();
    public int NumberOfAssociativities { get { return Supports.Count; } }
    public Associativity GetAssociativity(int i) { return Supports[i-1]; }
    public Tag Tag; public ToleranceType ToleranceType; public bool RejectArrows, IsRetained, IsOutOfDate;
    public int Nom=2, Tol=2, Dual=2, Writes, EnglishWrites;
    public LineAndArrowPreferences Arrows = new LineAndArrowPreferences();
    public DimensionPreferences Mode = new DimensionPreferences();
    public DimensionPreferences GetDimensionPreferences() { return Mode; }
    public LineAndArrowPreferences GetLineAndArrowPreferences() { return Arrows.Copy(); }
    public void SetLineAndArrowPreferences(LineAndArrowPreferences style) { Writes++; if (!RejectArrows) Arrows=style.Copy(); }
    public int MetricNominalDecimalPlaces { set { Nom=value; } }
    public int NominalDecimalPlaces { set { Nom=value; EnglishWrites++; } }
    public int MetricToleranceDecimalPlaces { set { Tol=value; } }
    public int ToleranceDecimalPlaces { set { Tol=value; EnglishWrites++; } }
}
interface ILinearTolerance { LinearTolerance GetTolerance(); void SetTolerance(LinearTolerance x); }
class LinearTolerance : Disposable { public int DualToleranceDecimalPlaces; }
class Linear : Dimension, ILinearTolerance {
    public LinearTolerance GetTolerance() { return new LinearTolerance { DualToleranceDecimalPlaces=Dual }; }
    public void SetTolerance(LinearTolerance x) { Dual=x.DualToleranceDecimalPlaces; }
}
class BaseChamferDimension : Linear {}
interface IAngularTolerance { AngularTolerance GetTolerance(); void SetTolerance(AngularTolerance x); }
class AngularTolerance : Disposable {
    public NXOpen.Annotations.Value Upper, Lower;
    public NXOpen.Annotations.Value GetUpperToleranceDegrees() { return Upper; }
    public NXOpen.Annotations.Value GetLowerToleranceDegrees() { return Lower; }
    public void SetUpperToleranceDegrees(NXOpen.Annotations.Value v) { Upper=v; }
    public void SetLowerToleranceDegrees(NXOpen.Annotations.Value v) { Lower=v; }
    public AngularTolerance Copy() { return (AngularTolerance)MemberwiseClone(); }
}
class Angle : Dimension, IAngularTolerance {
    public AngularTolerance Values = new AngularTolerance();
    public AngularTolerance GetTolerance() { return Values.Copy(); }
    public void SetTolerance(AngularTolerance x) { Values=x.Copy(); }
}
class UF {
    public UF Drf { get { return this; } } public UF Draw { get { return this; } }
    public UF Part { get { return this; } }
    public UF Disp { get { return this; } }
    public bool Suppressed, RejectChange;
    public int SuppressWrites, Redraws;
    public void AskSuppressViewUpdat(out bool value) { value=Suppressed; }
    public void SetSuppressViewUpdat(bool value) { SuppressWrites++; if (!RejectChange) Suppressed=value; }
    public void RegenerateDisplay() { Redraws++; }
    public Dictionary<string,int> Loads = new Dictionary<string,int>();
    public void GetViewModelViewPart(Tag t, out string source) {
        var v=(DraftingView)NXOpen.Utilities.NXObjectManager.Get(t);
        if (v.Source==null) throw new Exception("unavailable model reference");
        source=v.Source;
    }
    public int IsLoaded(string source) { return Loads[source]; }
    public void AskObjectPreferences(Tag t, int[] i, double[] r, out string radius, out string diameter) {
        Dimension d=(Dimension)NXOpen.Utilities.NXObjectManager.Get(t); i[3]=d.Nom; i[4]=d.Tol; i[23]=d.Dual; radius=diameter="";
    }
    public void UpdateOneView(Tag sheet, Tag tag) {
        DraftingView v=(DraftingView)NXOpen.Utilities.NXObjectManager.Get(tag); v.Updates++;
        if (sheet!=v.Owner) throw new Exception("Updated wrong sheet");
        if (v.Retains!=null) v.Retains.IsRetained=true;
        if (v.Broken) throw new NXException(731018,"legacy view cannot update");
        v.IsOutOfDate=v.StaysStale;
        if (!v.IsOutOfDate && v.Recovers!=null) v.Recovers.IsRetained=v.Recovers.IsOutOfDate=false;
    }
    public void AskDrawingOfView(Tag tag,out Tag owner) { owner=((DraftingView)NXOpen.Utilities.NXObjectManager.Get(tag)).Owner; }
    public void AskSxviewDisplay(Tag tag,out UFDraw.SxviewPrfs state) {
        var v=(SectionView)NXOpen.Utilities.NXObjectManager.Get(tag);
        state=new UFDraw.SxviewPrfs{sx_background=v.Background ? UFDraw.SxBackground.SxBackgroundOn : UFDraw.SxBackground.Off};
    }
}
class UFDraw { public enum SxBackground { Off,SxBackgroundOn } public struct SxviewPrfs { public SxBackground sx_background; } }
class DraftingView {
    public Tag Tag,Owner=(Tag)100; public string Name; public bool IsDecoration, IsSlave, IsOutOfDate, Broken;
    public bool Background,Foreground=true,CrossHatch=true; public DraftingView Section {get{return this;}}
    public string Source=""; public bool StaysStale, RejectStale, RejectFirstUntilRefresh, FailCommit;
    public Dimension Recovers, Retains;
    public int VisibleWidth=5, HiddenlineWidth=2, Updates, Commits;
    public DraftingView Style { get { return this; } } public DraftingView VisibleLines { get { return this; } }
    public DraftingView HiddenLines { get { return this; } }
    public void Commit() {
        Commits++;
        if (FailCommit || (RejectStale && IsOutOfDate) || (RejectFirstUntilRefresh && Updates==0))
            throw new NXException(731018,"731018: commit cannot update view");
        IsOutOfDate=true;
    }
}
class SectionView : DraftingView {}
class DrawingSheet {
    public Tag Tag=(Tag)100; public string Name="Sheet 1"; public int Opens;
    public List<DraftingView> Views=new List<DraftingView>();
    public List<DraftingView> GetDraftingViews() { return Views; }
    public Action<DrawingSheet> Activate; public void Open() { Opens++; Activate(this); }
}
class SheetManager {
    public SheetManager DrawingSheets { get { return this; } }
    public DrawingSheet CurrentDrawingSheet; public int Refreshes;
    public Action OnRefresh; public void RefreshCurrentSheet() { Refreshes++; if (OnRefresh!=null) OnRefresh(); }
}
class LineProfile { public int Contour=5, ThinView=2; public LineProfile(DrawingSheet sheet) {} }
class Session {
    public enum MarkVisibility { Invisible } public class UndoMarkId { public List<Action> Undo=new List<Action>(); }
    public int Rollbacks; public bool IncompleteUndo;
    public UndoMarkId SetUndoMark(MarkVisibility v, string description) {
        UndoMarkId mark=new UndoMarkId();
        var original=new Dictionary<Tag,object>(NXOpen.Utilities.NXObjectManager.Objects);
        mark.Undo.Add(delegate { NXOpen.Utilities.NXObjectManager.Objects.Clear();
            foreach(var pair in original) NXOpen.Utilities.NXObjectManager.Objects.Add(pair.Key,pair.Value); });
        foreach (object o in NXOpen.Utilities.NXObjectManager.Objects.Values) {
            Dimension dim=o as Dimension;
            if (dim!=null) {
                bool r=dim.IsRetained, s=dim.IsOutOfDate; int nom=dim.Nom,tol=dim.Tol; var arrows=dim.Arrows.Copy();
                mark.Undo.Add(delegate { dim.IsRetained=r; dim.IsOutOfDate=s; dim.Nom=nom; dim.Tol=tol; dim.Arrows=arrows; });
            }
            DraftingView view=o as DraftingView; if (view==null) continue;
            int a=view.VisibleWidth, b=view.HiddenlineWidth; bool stale=view.IsOutOfDate,bg=view.Background;
            mark.Undo.Add(delegate { view.VisibleWidth=a; view.HiddenlineWidth=b; view.IsOutOfDate=stale; view.Background=bg; });
        }
        return mark;
    }
    public void UndoToMark(UndoMarkId mark, object name) { Rollbacks++; if (!IncompleteUndo) foreach (Action undo in mark.Undo) undo(); }
    public void DeleteUndoMark(UndoMarkId mark, object name) {}
}

class Checks {
    const string Title="ESKD";
    static DrawingSheet Sheet=new DrawingSheet(); static UF U=new UF(); static Session S=new Session();
    static SheetManager P=new SheetManager();
    static int StyledDimensions, NormalizedSymmetricTolerances;
    static int UpdatedSectionViews;
    class SectionVisibilityState { public int Visible, SystemErasedBodies; }
    static SectionVisibilityState ReadSectionVisibility(Tag tag) {return new SectionVisibilityState{Visible=10,SystemErasedBodies=0};}
    static void SetNativeSectionBackground(Tag tag,bool visible) {((SectionView)NXOpen.Utilities.NXObjectManager.Get(tag)).Background=visible;}
    static bool IsLiveTag(Tag tag) {return NXOpen.Utilities.NXObjectManager.Objects.ContainsKey(tag);}
    static void NormalizeSymmetricTolerance(Tag t, string context) { }
    static double DimensionArrowHeadLength=3, DimensionArrowAngle=20; const int ToleranceDisplayPrecision=3;
    static List<string> warnings=new List<string>();
    static string ExplainException(Exception e) { return e.Message; }
    static void AddStyleWarning(string context,Tag tag, Exception ex) { warnings.Add(context+" "+(int)tag+" "+ex.Message); }
    // PRODUCTION_METHODS
    static void Require(bool ok, string what) { if(!ok) throw new Exception(what); }
    static T Register<T>(T d, int id) where T : Dimension {
        d.Tag=(Tag)id; NXOpen.Utilities.NXObjectManager.Objects[d.Tag]=d; return d;
    }
    static T View<T>(T v, int id, string name) where T : DraftingView {
        v.Tag=(Tag)id; v.Owner=Sheet.Tag; v.Name=name; NXOpen.Utilities.NXObjectManager.Objects[v.Tag]=v; Sheet.Views.Add(v); return v;
    }
    static void RequireLinkFailure(Action action, string marker) {
        try { action(); }
        catch (DimensionLinkFailure e) { Require(e.Message.Contains(marker),"wrong association guard"); return; }
        throw new Exception("missing association guard for "+marker);
    }
    static void ProtectedSheetScenarios() {
        Warnings.Clear(); ObjectWarnings.Clear(); ResetDimensionLinks();
        U=new UF(); S=new Session(); P=new SheetManager(); StyledDimensions=0;
        Sheet=new DrawingSheet { Name="Archive" }; P.CurrentDrawingSheet=Sheet;
        var other=new DrawingSheet { Tag=(Tag)101, Name="Other" };
        var dim=Register(new Linear { Tol=2, ToleranceType=ToleranceType.BilateralTwoLines },4001);
        dim.Mode.ArrowDisplay=ArrowDisplay.Two;
        dim.Arrows.FirstArrowType=dim.Arrows.SecondArrowType=ArrowheadType.ClosedSolidArrow;
        dim.Arrows.ArrowheadLength=3.5; dim.Arrows.ArrowheadIncludedAngle=30;
        var sibling=Register(new Linear(),4002);
        var oldRetained=Register(new Linear { IsRetained=true },4003);
        dim.Supports.Add(new Associativity { FirstObject=new Support{Tag=(Tag)91}, SecondObject=new Support{Tag=(Tag)92} });
        var baseView=View(new DraftingView { IsOutOfDate=true, StaysStale=true, Retains=dim, VisibleWidth=8 },4100,"archive master");
        Action implicitUpdate=delegate { if (!U.Suppressed) dim.IsRetained=true; };
        Sheet.Activate=other.Activate=delegate(DrawingSheet selected) { P.CurrentDrawingSheet=selected; implicitUpdate(); };
        P.OnRefresh=implicitUpdate;
        CaptureInitialDimensionLinks(new Dimension[]{dim,sibling,oldRetained});
        // An untreated update returns success, leaves the view stale and detaches a previously live dimension.
        var probe=S.SetUndoMark(Session.MarkVisibility.Invisible,"reproduce");
        U.UpdateOneView(Sheet.Tag,baseView.Tag);
        Require(dim.IsRetained && baseView.IsOutOfDate,"fixture did not reproduce the reported stale-but-loaded case");
        S.UndoToMark(probe,null); CheckOriginalRetention();
        int updates=baseView.Updates;
        Require(PreserveSheetGeometry(Sheet) && !PreserveSheetGeometry(other),"protection must be sheet-specific");
        var delay=new DrawingUpdateDelay(); delay.Begin();
        RememberDimensionSupports(new Dimension[]{dim,sibling,oldRetained});
        Require(DimensionSupports.ContainsKey((Tag)91) && DimensionSupports.ContainsKey((Tag)92),"lost dimension support before cleanup");
        RefreshFormatSheet("layout"); OpenFormatSheet(Sheet); ApplyCurrentViewLineWidths("Archive");
        Require(Sheet.Opens==0 && baseView.Updates==updates && baseView.Commits==0 && baseView.VisibleWidth==8 &&
            U.Redraws==1 && P.Refreshes==0 && !dim.IsRetained && ObjectWarnings.Count==1,"protected view was rebuilt or reopened");
        OpenFormatSheet(other); OpenFormatSheet(Sheet); Require(other.Opens==1 && Sheet.Opens==1 && !dim.IsRetained,"sheet switch updated geometry");
        var savedSheet=Sheet; Sheet=other; RefreshFormatSheet("other sheet"); Sheet=savedSheet;
        Require(P.Refreshes==1 && !dim.IsRetained,"healthy sheet no longer refreshes or suppression ineffective");
        Sheet=other;
        var cut=View(new SectionView {VisibleWidth=8},4105,"linked cut");
        var beforeLineEdit=CurrentLinkedSections(new Tag[]{cut.Tag});
        cut.IsOutOfDate=true; RecordSectionLineEffect(beforeLineEdit);
        ApplyCurrentViewLineWidths("Other"); UpdateCurrentSectionGeometry("Other");
        Require(!PreserveSheetGeometry(other) && cut.VisibleWidth==5 && cut.Background && cut.Foreground && cut.CrossHatch &&
            !cut.IsOutOfDate && cut.Updates==1 && cut.Commits==1 && !PendingSectionUpdates.ContainsKey(cut.Tag),
            "a previously healthy section was mistaken for an unsafe view after editing its own line or widths");
        cut.IsOutOfDate=true; RecordSectionLineEffect(CurrentLinkedSections(new Tag[]{cut.Tag}));
        UpdateCurrentSectionGeometry("Other");
        Require(PreserveSheetGeometry(other) && cut.Updates==1,"a preexisting stale section was treated as a journal effect");
        Sheet=savedSheet;
        Require(DeferIfRetained(oldRetained,"Archive") && !DeferIfRetained(dim,"Archive"),"wrong dimension chosen");
        Tag got;
        Func<Tag,List<string>> inspect=delegate(Tag t){return CheckExistingDimension(t,new DimensionTargets(LiveDimension(t)));};
        Require(EditDimensionStyle(dim.Tag,"Archive","dim",true,delegate {return dim.Tag;},inspect,out got) &&
            got==dim.Tag && dim.Tol==3 && dim.Arrows.ArrowheadLength==3 && StyledDimensions==1,"live dimension was not formatted on stale sheet");
        // The sibling has never been visited. A mutating builder creates a replacement tag as well.
        Require(!EditDimensionStyle(dim.Tag,"Archive","dim",true,delegate {
            var replace=Register(new Linear(),4800); NXOpen.Utilities.NXObjectManager.Objects.Remove(dim.Tag);
            sibling.IsRetained=true; return replace.Tag;
        },inspect,out got) && got==dim.Tag && !sibling.IsRetained &&
            NXOpen.Utilities.NXObjectManager.Objects.ContainsKey(dim.Tag) && !NXOpen.Utilities.NXObjectManager.Objects.ContainsKey((Tag)4800) &&
            StyledDimensions==1 && ReplacedDimensions.Count==0,"partial rollback lost original or falsely counted success");
        CheckDrawingLinks("after isolated dimension");
        Require(!EditDimensionStyle(dim.Tag,"Archive","dim",true,delegate {dim.Nom=1;dim.IsRetained=true;return dim.Tag;},inspect,out got) &&
            !dim.IsRetained && dim.Nom==3 && StyledDimensions==1,"offending dimension not rolled back");
        Require(!DeferIfRetained(sibling,"Other") && EditDimensionStyle(sibling.Tag,"Other","dim",false,
            delegate {return sibling.Tag;},inspect,out got) && StyledDimensions==2,"another sheet was blocked");
        var global=S.SetUndoMark(Session.MarkVisibility.Invisible,"global");
        S.IncompleteUndo=true;
        RequireLinkFailure(delegate { Tag outTag; EditDimensionStyle(dim.Tag,"Archive","dim",true,
            delegate {sibling.IsRetained=true;return dim.Tag;},inspect,out outTag); },"Локальный откат");
        RequireLinkFailure(delegate {CheckOriginalRetention();},"4002");
        S.IncompleteUndo=false; S.UndoToMark(global,null); CheckOriginalRetention();
        delay.Restore(); Require(!U.Suppressed && U.SuppressWrites==2,"initial delay not restored");
        U.Suppressed=true; int before=U.SuppressWrites; var already=new DrawingUpdateDelay(); already.Begin(); already.Restore();
        Require(U.Suppressed && U.SuppressWrites==before,"preexisting user setting changed");
        U.Suppressed=false; var refused=new DrawingUpdateDelay(); U.RejectChange=true;
        try { refused.Begin(); throw new Exception("unverified suppression was accepted"); } catch (InvalidOperationException) {}
        U.RejectChange=false; refused.Restore();
        var refusedRestore=new DrawingUpdateDelay(); refusedRestore.Begin(); U.RejectChange=true;
        try { refusedRestore.Restore(); throw new Exception("unverified restoration was accepted"); } catch (InvalidOperationException) {}
        U.RejectChange=false; refusedRestore.Restore(); Require(!U.Suppressed,"recovery did not restore setting");
        // View that became stale only after preflight still receives protection.
        var later=new DrawingSheet { Tag=(Tag)102, Name="Later" }; var laterView=new DraftingView {Tag=(Tag)4101, Name="late view"};
        later.Views.Add(laterView); Require(!PreserveSheetGeometry(later),"healthy view preflight");
        laterView.IsOutOfDate=true; Require(PreserveSheetGeometry(later),"late stale view not protected");
        ResetDimensionLinks(); Require(!PreserveSheetGeometry(Sheet) && DimensionSupports.Count==0,"protection leaked into next run");
    }
    static int Scenarios() {
        string nl=Environment.NewLine;
        Require(WarningText("OK")=="ESKD"+nl+"OK","unexpected empty warning section");
        Warnings.Add("Проекция сохранена");
        AddObjectIssue("B", (Tag)9, "первое"); AddObjectIssue("A", (Tag)3, "единственное");
        AddObjectIssue("B", (Tag)7, "второе");
        string grouped=String.Join(nl, new string[] { "ESKD", "Итог", "", "Проекция сохранена", "",
            "Замечания по объектам:", "A — 1", "B — 2", "", "Подробности:", "A", "tag 3: единственное",
            "", "B", "tag 9: первое", "tag 7: второе" });
        Require(WarningText("Итог")==grouped,"warning counts, group order or tag details changed");
        Linear d=Register(new Linear(),1);
        d.Mode.ArrowDisplay=ArrowDisplay.First; d.Arrows.FirstArrowType=ArrowheadType.ClosedSolidArrow;
        d.Arrows.SecondArrowType=ArrowheadType.TickMark;
        d.Arrows.First=new LineCfw { Color=7, Width=2 }; d.ToleranceType=ToleranceType.BilateralTwoLines;
        var target=new DimensionTargets(d);
        Require(CheckExistingDimension(d.Tag,target).Count==0,"failed to repair legacy linear dimension");
        Require(d.Writes==1 && d.Arrows.FirstArrowType==ArrowheadType.FilledArrow && d.Arrows.ArrowheadLength==3 &&
            d.Arrows.ArrowheadIncludedAngle==20 && d.Arrows.First.Font==DisplayableObject.ObjectFont.Solid &&
            d.Arrows.First.Color==7 && d.Arrows.First.Width==2,"arrow geometry or CFW");
        Require(d.Arrows.SecondArrowType==ArrowheadType.TickMark && d.Arrows.Second.Font==DisplayableObject.ObjectFont.Dashed &&
            d.Nom==3 && d.Tol==3 && d.Dual==2 && d.EnglishWrites==0,"hidden end or disabled dual format changed");
        Require(CheckExistingDimension(d.Tag,target).Count==0 && d.Writes==1,"non-idempotent retry");
        d.Mode.Units.DualDimensionPlacement=DualDimensionPlacement.Below;
        d.Mode.Units.PrimaryDimensionUnit=DimensionUnit.Inches; d.Nom=d.Tol=2;
        d.Arrows.FirstArrowType=ArrowheadType.TickMark; target=new DimensionTargets(d);
        d.Arrows.FirstArrowType=ArrowheadType.NoArrow; d.RejectArrows=true;
        Require(ExistingDimensionStatus(d.Tag)=="","spurious retained/stale status");
        d.IsRetained=d.IsOutOfDate=true;
        Require(ExistingDimensionStatus(d.Tag).Contains("Retained") && ExistingDimensionStatus(d.Tag).Contains("Out of Date"),"missing NX state");
        d.IsRetained=d.IsOutOfDate=false;
        var issues=CheckExistingDimension(d.Tag,target);
        Require(issues.Count==1 && issues[0].Contains("NoArrow") && issues[0].Contains("TickMark") && d.Writes==2,
            "unchanged/failed writes must be reported with wanted and actual end");
        Require(d.Dual==3 && d.Tol==3 && d.Nom==3 && d.EnglishWrites==2,"arrow mismatch hid precision");
        d.RejectArrows=false; d.Arrows.ArrowheadLength=7;
        Require(CheckExistingDimension(d.Tag,target).Count==0 && d.Arrows.FirstArrowType==ArrowheadType.TickMark &&
            d.Arrows.ArrowheadLength==7,"special end replaced or given normal head geometry");
        d.Mode.ArrowDisplay=ArrowDisplay.None; d.Mode.Units.PrimaryDimensionTextFormat=DimensionTextFormat.Fraction;
        d.Mode.Units.DualDimensionTextFormat=DimensionTextFormat.Fraction; d.Nom=d.Tol=d.Dual=1;
        int writes=d.Writes;
        Require(CheckExistingDimension(d.Tag,new DimensionTargets(d)).Count==0 && d.Nom==1 && d.Tol==1 && d.Dual==1 &&
            d.Writes==writes,"inactive arrows or fractional/dual units touched");
        d.Mode.Units.PrimaryDimensionTextFormat=DimensionTextFormat.Decimal; d.ToleranceType=ToleranceType.None;
        Require(CheckExistingDimension(d.Tag,new DimensionTargets(d)).Count==0 && d.Nom==3 && d.Tol==1,"inactive tolerance changed");
        Angle a=Register(new Angle(),2); a.Mode.ArrowDisplay=ArrowDisplay.None; a.ToleranceType=ToleranceType.UnilateralBelow;
        a.Values.Upper=new NXOpen.Annotations.Value { ValuePrecision=7, ItemValue=0.55, ValueExpression="p1" };
        a.Values.Lower=new NXOpen.Annotations.Value { ValuePrecision=1, ItemValue=-0.075, ValueExpression="p2" };
        Require(CheckExistingDimension(a.Tag,new DimensionTargets(a)).Count==0 && a.Values.Upper.ValuePrecision==7 &&
            a.Values.Lower.ValuePrecision==3 && a.Values.Lower.ItemValue==-0.075 && a.Values.Lower.ValueExpression=="p2" &&
            a.Nom==2 && a.Tol==2,"one-sided angular tolerance, expression or value changed");
        a.Mode.Units.AngularToleranceFormat=AngularDimensionFormat.DegreesMinutes; a.Values.Lower.ValuePrecision=1;
        Require(CheckExistingDimension(a.Tag,new DimensionTargets(a)).Count==0 && a.Values.Lower.ValuePrecision==1,"DMS precision changed");
        a.Mode.Units.AngularToleranceFormat=AngularDimensionFormat.FractionalDegrees; a.Mode.Units.FractionalDisplay=true;
        Require(CheckExistingDimension(a.Tag,new DimensionTargets(a)).Count==0 && a.Values.Lower.ValuePrecision==1,"fractional angle changed");

        Warnings.Clear(); ObjectWarnings.Clear(); ResetDimensionLinks();
        var old=new Dimension[42];
        for (int i=0;i<old.Length;i++) {
            old[i]=Register(new Linear { IsRetained=true, IsOutOfDate=true, ToleranceType=ToleranceType.BilateralTwoLines },1000+i);
            old[i].Arrows.ArrowheadLength=3.5; old[i].Arrows.ArrowheadIncludedAngle=30;
        }
        Linear revived=Register(new Linear { IsRetained=true, IsOutOfDate=true },2000);
        Linear stillLive=Register(new Linear { IsOutOfDate=true },2001);
        var current=View(new DraftingView(),10,"current");
        var broken=View(new DraftingView { Broken=true, IsOutOfDate=true, VisibleWidth=9, Source="base.prt" },11,"old base");
        var stale=View(new DraftingView { IsOutOfDate=true },12,"stale");
        var changed=View(new DraftingView { HiddenlineWidth=6 },13,"different");
        var section=View(new SectionView { IsOutOfDate=true },14,"cut");
        var decoration=View(new DraftingView { IsDecoration=true, VisibleWidth=8 },15,"decoration");
        var slave=View(new DraftingView { IsSlave=true, HiddenlineWidth=8 },16,"slave");
        var recovered=View(new DraftingView { RejectStale=true, IsOutOfDate=true, VisibleWidth=8, Recovers=revived },17,"recovered");
        var rejected=View(new DraftingView { FailCommit=true, IsOutOfDate=true, VisibleWidth=9, Source="partial.prt" },18,"style rejected");
        var noChange=View(new DraftingView { StaysStale=true, IsOutOfDate=true, HiddenlineWidth=9, Source=null },19,"unsettled");
        var unexpected=View(new DraftingView { RejectFirstUntilRefresh=true, VisibleWidth=9 },20,"flag said current");
        var twice=View(new DraftingView { FailCommit=true, HiddenlineWidth=9 },21,"persistent error");
        U.Loads["base.prt"]=0; U.Loads["partial.prt"]=2;
        ApplyCurrentViewLineWidths("Sheet 1");
        Require(current.Commits==0 && current.Updates==0 && broken.Commits==0 && broken.Updates==1 &&
            broken.VisibleWidth==9 && broken.IsOutOfDate,"unnecessary rebuild or failed rollback");
        Require(recovered.Updates==2 && recovered.Commits==1 && recovered.VisibleWidth==5 && !revived.IsRetained,
            "must refresh stale source before writing widths");
        Require(rejected.Updates==1 && rejected.Commits==1 && !rejected.IsOutOfDate && rejected.VisibleWidth==9,
            "width failure undid successful geometry refresh");
        Require(noChange.Updates==1 && noChange.Commits==0 && noChange.HiddenlineWidth==9,
            "wrote to an unresolved stale view");
        Require(unexpected.Commits==2 && unexpected.Updates==2 && unexpected.VisibleWidth==5 &&
            twice.Commits==2 && twice.Updates==1 && twice.HiddenlineWidth==9 && S.Rollbacks==6,"731018 recovery was not bounded or failed to isolate");
        string vw=WarningText("Views");
        Require(ObjectWarnings.Count==4 && vw.Contains("legacy view cannot update") &&
            vw.Contains("base.prt» — не загружена в сеансе") && vw.Contains("partial.prt» — загружена частично") &&
            vw.Contains("обновление исходного вида до оформления") && vw.Contains("запись и проверка толщин линий") &&
            vw.Contains("повторная запись толщин после ошибки NX 731018") && vw.Contains("unavailable model reference") &&
            vw.Contains("tag 11:") && !vw.Contains("flag said current"),"view diagnostic lost real failure or reported a recovered failure");
        Require(stale.Updates==1 && !stale.IsOutOfDate && stale.Commits==0 && changed.Commits==1 && changed.Updates==1 &&
            changed.HiddenlineWidth==2 && section.Updates==0 && decoration.Commits==0 && slave.Commits==0,"view isolation");

        Warnings.Clear(); ObjectWarnings.Clear();
        CaptureInitialDimensionLinks(old); CaptureInitialDimensionLinks(new Dimension[]{ revived,stillLive });
        for (int i=0;i<old.Length;i++) {
            Dimension x=old[i];
            if (!DeferIfRetained(x,i<40 ? "Sheet 1" : "Sheet 2")) CheckExistingDimension(x.Tag,new DimensionTargets(x));
            Require(x.Writes==0 && x.Tol==2 && x.Arrows.ArrowheadLength==3.5 && x.Arrows.ArrowheadIncludedAngle==30,
                "unassociated dimension was restyled");
        }
        Require(!DeferIfRetained(revived,"Sheet 1") && !DeferIfRetained(stillLive,"Sheet 2"),"skipped recovered or only stale dimension");
        Require(CheckExistingDimension(revived.Tag,new DimensionTargets(revived)).Count==0 && revived.Nom==3,"revived dimension not restyled");
        VerifyWatchedDimensionLinks();
        string skipped=WarningText("Dimensions");
        Require(DeferredDimensionCount==42 && skipped.Contains("Лист «Sheet 1» — 40:") && skipped.Contains("Лист «Sheet 2» — 2:") &&
            skipped.Contains("Linear — 2; tag: 1040, 1041") && !skipped.Contains("Замечания по объектам") &&
            !skipped.Contains("исходное состояние не прочитано") && skipped.Contains("Edit Associativity"),"incorrect retained grouping or recovery advice");
        Linear unknown=Register(new Linear { IsRetained=true },3000);
        Require(DeferIfRetained(unknown,"Sheet 3") && WarningText("Unknown").Contains("3000 (исходное состояние не прочитано)"),
            "unknown initial state was asserted to be initially retained");
        stillLive.IsRetained=true;
        RequireLinkFailure(delegate { DeferIfRetained(stillLive,"Sheet 2"); },"2001");
        RequireLinkFailure(delegate { VerifyWatchedDimensionLinks(); },"2001");
        stillLive.IsRetained=false;
        Linear replacement=Register(new Linear(),3001);
        TrackCommittedDimension(stillLive.Tag,replacement.Tag,"Sheet 2");
        NXOpen.Utilities.NXObjectManager.Objects.Remove(stillLive.Tag);
        VerifyWatchedDimensionLinks();
        replacement.IsRetained=true;
        RequireLinkFailure(delegate { TrackCommittedDimension(revived.Tag,replacement.Tag,"Sheet 2"); },"3001");
        NXOpen.Utilities.NXObjectManager.Objects.Remove(replacement.Tag);
        RequireLinkFailure(delegate { VerifyWatchedDimensionLinks(); },"3001");
        ResetDimensionLinks(); VerifyWatchedDimensionLinks();
        Require(DeferredDimensionCount==0 && !WarningText("Fresh run").Contains("Retained"),"states leaked between runs");
        ProtectedSheetScenarios();
        return 0;
    }
    public static int Main() { return ManagedTestHost.Run(Scenarios); }
}
