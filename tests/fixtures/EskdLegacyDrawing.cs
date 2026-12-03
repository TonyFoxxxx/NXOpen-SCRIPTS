using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

enum Tag { Null = 0 }
class NXException : Exception {}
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
    public void AskObjectPreferences(Tag t, int[] i, double[] r, out string radius, out string diameter) {
        Dimension d=(Dimension)NXOpen.Utilities.NXObjectManager.Get(t); i[3]=d.Nom; i[4]=d.Tol; i[23]=d.Dual; radius=diameter="";
    }
    public void UpdateOneView(Tag sheet, Tag tag) {
        if (sheet!=(Tag)100) throw new Exception("Updated wrong sheet");
        DraftingView v=(DraftingView)NXOpen.Utilities.NXObjectManager.Get(tag); v.Updates++;
        if (v.Broken) throw new Exception("legacy view cannot update");
        v.IsOutOfDate=false;
    }
}
class DraftingView {
    public Tag Tag; public string Name; public bool IsDecoration, IsSlave, IsOutOfDate, Broken;
    public int VisibleWidth=5, HiddenlineWidth=2, Updates, Commits;
    public DraftingView Style { get { return this; } } public DraftingView VisibleLines { get { return this; } }
    public DraftingView HiddenLines { get { return this; } }
    public void Commit() { Commits++; IsOutOfDate=true; }
}
class SectionView : DraftingView {}
class SheetStub { public Tag Tag=(Tag)100; public List<DraftingView> Views=new List<DraftingView>(); public List<DraftingView> GetDraftingViews() { return Views; } }
class LineProfile { public int Contour=5, ThinView=2; public LineProfile(SheetStub sheet) {} }
class Session {
    public enum MarkVisibility { Invisible } public class UndoMarkId { public List<Action> Undo=new List<Action>(); }
    public int Rollbacks;
    public UndoMarkId SetUndoMark(MarkVisibility v, string description) {
        UndoMarkId mark=new UndoMarkId();
        foreach (object o in NXOpen.Utilities.NXObjectManager.Objects.Values) {
            DraftingView view=o as DraftingView; if (view==null) continue;
            int a=view.VisibleWidth, b=view.HiddenlineWidth; bool stale=view.IsOutOfDate;
            mark.Undo.Add(delegate { view.VisibleWidth=a; view.HiddenlineWidth=b; view.IsOutOfDate=stale; });
        }
        return mark;
    }
    public void UndoToMark(UndoMarkId mark, object name) { Rollbacks++; foreach (Action undo in mark.Undo) undo(); }
    public void DeleteUndoMark(UndoMarkId mark, object name) {}
}

class Checks {
    const string Title="ESKD";
    static SheetStub Sheet=new SheetStub(); static UF U=new UF(); static Session S=new Session();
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
        v.Tag=(Tag)id; v.Name=name; NXOpen.Utilities.NXObjectManager.Objects[v.Tag]=v; Sheet.Views.Add(v); return v;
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

        var current=View(new DraftingView(),10,"current");
        var broken=View(new DraftingView { Broken=true, IsOutOfDate=true, VisibleWidth=9 },11,"old base");
        var stale=View(new DraftingView { IsOutOfDate=true },12,"stale");
        var changed=View(new DraftingView { HiddenlineWidth=6 },13,"different");
        var section=View(new SectionView { IsOutOfDate=true },14,"cut");
        var decoration=View(new DraftingView { IsDecoration=true, VisibleWidth=8 },15,"decoration");
        var slave=View(new DraftingView { IsSlave=true, HiddenlineWidth=8 },16,"slave");
        ApplyCurrentViewLineWidths("Sheet 1");
        Require(current.Commits==0 && current.Updates==0 && broken.Commits==1 && broken.Updates==1 &&
            broken.VisibleWidth==9 && broken.IsOutOfDate && S.Rollbacks==1,"unnecessary rebuild or failed rollback");
        Require(warnings.Count==1 && warnings[0].Contains("old base") && warnings[0].Contains("Sheet 1") &&
            warnings[0].Contains("11") && warnings[0].Contains("legacy view cannot update"),"missing meaningful view warning");
        Require(stale.Updates==1 && !stale.IsOutOfDate && stale.Commits==0 && changed.Commits==1 && changed.Updates==1 &&
            changed.HiddenlineWidth==2 && section.Updates==0 && decoration.Commits==0 && slave.Commits==0,"view isolation");
        return 0;
    }
    public static int Main() { return ManagedTestHost.Run(Scenarios); }
}
