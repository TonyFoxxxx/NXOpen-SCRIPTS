// NX_PlanarMill_Select_Curves.cs - centerlines from planar engraving faces.
// SCRIPT_VERSION: V1.25
// Select an existing PLANAR_MILL or choose the parents for a new engraving operation.
// At an enlarged bend, two independently measured wall offsets preserve the angle of its straight inner flanks.
// Reconstructs engraving axes; a proven circular band and tangent stem form one open line-and-arc pass.
// Measures both stem walls and the entire outline of near-circular font profiles before routing their return.
// Bounds the full fitted spline against the measured axis and follows proven elliptic returns tangentially.
// Free physical ends stop half the local stroke width before the terminal boundary.
// Trims medial spurs on rounded ends from measured outline contact; preserves real branches and islands.
// Restores sharp bevels and curved serifs from their walls, preserving tangential fillets.
// Part Boundary type follows each chain: Closed for loops, Open for separated/open strokes.
// Existing operations keep their cutting settings. Floor for a new operation is selected in NX.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using NXOpen;
using NXOpen.CAM;
using NXOpen.Features;
using NXOpen.UF;
using NXOpen.Utilities;
using CamOperation = NXOpen.CAM.Operation;
using V = PlanarCurveChains.V;
using P = EngravingCenterlines.P;
using B = EngravingCenterlines.Bezier;
using R = EngravingCenterlines.Region;

public class NXPlanarMillSelectCurves
{
    private const string SCRIPT_VERSION = "V1.25";
    private const string GroupAttribute = "NX_PM_AXIS_GROUP", ShapeAttribute = "NX_PM_AXIS_SHAPE";
    private const string SourceAttribute = "NX_PM_AXIS_FACE", CountAttribute = "NX_PM_AXIS_COUNT";
    private const string RevisionAttribute = "NX_PM_AXIS_REVISION", GeometryRevision = "25";
    private static readonly string Title = "Оси гравировки для PLANAR_MILL — " + SCRIPT_VERSION + " — "
        + Encoding.UTF8.GetString(Convert.FromBase64String("YnkgQFRvbnlfRm94eHggKFRHKQ=="));
    private sealed class CurveInfo
    {
        internal Curve Curve;
        internal V Start, End;
        internal readonly List<V> PlanePoints = new List<V>();
    }
    private sealed class EdgeData
    {
        internal string Key;
        internal List<V> Points;
    }
    private sealed class FaceData
    {
        internal string Key, Shape;
        internal Face SelectedFace;
        internal readonly List<EdgeData> Edges = new List<EdgeData>();
    }
    private sealed class FaceGroup
    {
        internal string Key, Shape;
        internal readonly List<FaceData> Faces = new List<FaceData>();
        internal readonly List<EngravingCenterlines.Result> Results = new List<EngravingCenterlines.Result>();
    }
    private sealed class Existing
    {
        internal string Shape, Revision;
        internal int Expected, Count;
        internal readonly HashSet<string> Faces = new HashSet<string>();
    }
    private sealed class FaceGeometryException : InvalidOperationException
    {
        internal readonly List<Face> Faces = new List<Face>();
        internal FaceGeometryException(FaceGroup group, int index, int count, Exception error)
            : base("Группа граней гравировки " + index + " из " + count + ":\n" + error.Message, error)
        { foreach (FaceData face in group.Faces) Faces.Add(face.SelectedFace); }
    }
    public static void Main(string[] args)
    {
        Session session = null; UFSession uf = null;
        Session.UndoMarkId mark = default(Session.UndoMarkId); bool hasMark = false, committed = false;
        string stage = "Подключение к NX", status = "";
        try
        {
            session = Session.GetSession(); uf = UFSession.GetUFSession();
            Tag workTag = Tag.Null;
            Part part;
            try
            {
                part = ReadCamPart(uf, ref workTag, ref stage);
                stage = "Проверка запроса остановки NX при запуске";
                CheckInterrupt(uf);
            }
            catch (Exception startError)
            {
                if (!IsUserAbort(startError)) throw;
                string notice = SaveDiagnostic("NX прервал запуск на этапе «" + stage + "».\n" + ErrorDetails(startError));
                bool retry;
                try { retry = AskToResume(notice + "\n\n«Повторить» снимет запрос остановки NX и ещё раз прочитает рабочую деталь. «Отмена» завершит журнал."); }
                catch (Exception windowError)
                { throw new InvalidOperationException(notice + "\nНе удалось открыть окно продолжения. " + windowError.Message, startError); }
                if (!retry) return;
                // Only an explicit Retry at startup acknowledges the pending interrupt.
                // No selection, undo mark or CAM edit has taken place.
                stage = "Снятие запроса остановки NX по кнопке «Повторить»";
                uf.Abort.ClearAbort();
                part = ReadCamPart(uf, ref workTag, ref stage);
            }
            stage = "Определение операции гравировки";
            NCGroup selectedGroup;
            PlanarMilling operation = SelectedOperation(uf, part, out selectedGroup);
            EngravingParents parents = null;
            HashSet<Tag> assigned = new HashSet<Tag>();
            if (operation == null)
            {
                parents = EngravingParents.Choose(uf, part, selectedGroup, Title);
                if (parents == null) return;
            }
            else
            {
                EnsureNoInheritedBoundaries(uf, operation);
                assigned = AssignedCurves(uf, operation);
            }
            stage = "Выбор граней";
            Face[] faces = SelectFaces(); if (faces == null) return;
            stage = "Построение осей";
            double unit = part.PartUnits == BasePart.Units.Inches ? 1 / 25.4 : 1;
            double tolerance = 0.002 * unit, joinTolerance = 0.000001 * unit;
            PlanarCurveChains.Frame frame; int skipped;
            List<FaceGroup> groups = Prepare(uf, part, faces, assigned, tolerance, joinTolerance, out frame, out skipped);
            if (groups.Count == 0) { status = ShowCompleted(session, uf, part, unit, "Средние линии выбранных граней уже назначены этой операции."); return; }
            stage = "Проверка рабочей детали перед записью";
            CheckInterrupt(uf);
            if (uf.Assem.AskWorkPart() != workTag)
                throw new InvalidOperationException("Рабочая деталь изменилась. Запустите скрипт заново.");
            stage = "Запись операции и границ";
            mark = session.SetUndoMark(Session.MarkVisibility.Visible, "Оси гравировки: " + (operation == null ? "GRAVIROVKA" : operation.Name));
            hasMark = true;
            if (parents != null) operation = parents.Create(part);
            string report = AssignAxes(uf, part, operation, parents, groups, frame, assigned, skipped, unit, joinTolerance);
            committed = true; hasMark = false;
            try { uf.UiOnt.Refresh(); } catch { }
            status = ShowCompleted(session, uf, part, unit, report);
        }
        catch (Exception ex)
        {
            string state = committed ? "Изменения уже внесены. Их можно отменить через Ctrl+Z." : "Операция не изменена.";
            bool undoProblem = false;
            if (hasMark)
            {
                bool undone = false;
                try
                {
                    session.UndoToMark(mark, null); undone = true; state = "Изменения этого запуска отменены.";
                    session.DeleteUndoMark(mark, null);
                }
                catch (Exception undoError)
                {
                    undoProblem = true;
                    state = (undone ? state + " Не удалось удалить метку отмены." : "Не удалось полностью отменить изменения.")
                        + "\n" + ErrorDetails(undoError);
                }
            }
            if (!undoProblem && IsUserAbort(ex))
            {
                status = NativeReport(NXMessageBox.DialogType.Information,
                    "NX прервал выполнение на этапе «" + stage + "». " + state + "\n" + ErrorDetails(ex));
                return;
            }
            // Highlight only the failed source group while its error is visible.
            // This is display feedback, not a partial commit or a geometry edit.
            var highlighted = new List<Face>(); FaceGeometryException geometry = ex as FaceGeometryException;
            if (geometry != null) foreach (Face face in geometry.Faces)
                try { face.Highlight(); highlighted.Add(face); } catch { }
            try { status = ShowReport(NXMessageBox.DialogType.Error, stage + "\n" + ErrorDetails(ex)
                + (highlighted.Count > 0 ? "\n\nПроблемные грани подсвечены на время этого сообщения." : "") + "\n\n" + state); }
            finally { foreach (Face face in highlighted) try { face.Unhighlight(); } catch { } }
        }
        finally { if (uf != null) try { uf.Ui.SetStatus(status); } catch { } }
    }
    private static Part ReadCamPart(UFSession uf, ref Tag workTag, ref string stage)
    {
        stage = "Получение идентификатора рабочей детали (UFAssem.AskWorkPart)";
        Tag current = uf.Assem.AskWorkPart();
        if (workTag != Tag.Null && current != workTag) throw new InvalidOperationException("Рабочая деталь изменилась. Запустите журнал заново.");
        if (current == Tag.Null) throw new InvalidOperationException("Откройте CAM-проект в Manufacturing.");
        workTag = current;
        stage = "Получение объекта рабочей детали (NXObjectManager.Get)";
        Part part = NXObjectManager.Get(current) as Part;
        if (part == null) throw new InvalidOperationException("NX не вернул рабочую деталь по её идентификатору.");
        stage = "Чтение CAM-установки (Part.CAMSetup)";
        if (part.CAMSetup == null) throw new InvalidOperationException("Откройте CAM-проект в Manufacturing.");
        return part;
    }
    private static void CheckInterrupt(UFSession uf)
    {
        bool interrupted; uf.Abort.AskFlagStatus(out interrupted);
        if (interrupted) throw new OperationCanceledException("От NX поступил запрос остановки.");
    }
    private static bool IsUserAbort(Exception error)
    {
        if (error is OperationCanceledException) return true;
        NXException native = NativeError(error);
        return native != null && (native.ErrorCode == 66 || native.ErrorCode == UFConstants.UF_STD_ERR_USER_ABORT || native.ErrorCode == UFConstants.USER_ABORT
            || String.Equals(native.Message.Trim().TrimEnd('.'), "User abort", StringComparison.OrdinalIgnoreCase));
    }
    private static NXException NativeError(Exception error)
    {
        for (; error != null; error = error.InnerException)
            if (error is NXException) return (NXException)error;
        return null;
    }
    private static string ErrorDetails(Exception error)
    {
        NXException native = NativeError(error);
        if (native == null) return error.Message;
        string message = error.Message;
        if (!message.Contains(native.Message)) message += "\n" + native.Message;
        return message + "\nКод NX " + native.ErrorCode.ToString(CultureInfo.InvariantCulture);
    }
    private static string ShowCompleted(Session session, UFSession uf, Part part, double unit, string report)
    {
        // Curve display is a part preference. Offer it only for the visible work
        // part, after the CAM transaction, and never loosen an existing tolerance.
        try
        {
            var display = session.Parts.Display;
            double target = 0.001 * unit;
            if (display == null || display.Tag != part.Tag) return ShowReport(NXMessageBox.DialogType.Information, report);
            var lines = part.Preferences.LineVisualization;
            double current = lines.CurveTolerance;
            if (!(current > target) || double.IsInfinity(current)) return ShowReport(NXMessageBox.DialogType.Information, report);

            var buttons = new UFUi.MessageButtons { button1 = true, label1 = "Закрыть", response1 = 41,
                button2 = true, label2 = "Сгладить показ", response2 = 42 };
            string[] rows = (report + "\n\n«Сгладить показ» повысит точность отображения кривых во всей рабочей детали.").Split('\n');
            int answer;
            uf.Ui.MessageDialog(Title, UiMessageDialogType.UiMessageInformation, rows, rows.Length, false, ref buttons, out answer);
            if (answer != buttons.response2) return "";
            display = session.Parts.Display;
            if (uf.Assem.AskWorkPart() != part.Tag || display == null || display.Tag != part.Tag)
                return "Активная деталь изменилась. Сглаживание пропущено.";
            current = lines.CurveTolerance;
            if (!(current > target) || double.IsInfinity(current)) return "";
            bool studio = part.ModelingViews.WorkView.RenderingStyle == View.RenderingStyleType.Studio;
            try
            {
                lines.CurveTolerance = target;
                double applied = lines.CurveTolerance;
                if (applied == current) return "NX сохранил прежнюю точность отображения кривых.";
                if (!(applied > 0 && applied < current))
                    throw new InvalidOperationException("NX вернул недопустимое значение точности показа.");
                lines.RegenerateFromToleranceChange(false, studio);
                return "Повышена точность отображения кривых рабочей детали.";
            }
            catch (Exception applyError)
            {
                try { lines.CurveTolerance = current; lines.RegenerateFromToleranceChange(false, studio); }
                catch (Exception restoreError)
                {
                    throw new InvalidOperationException(ErrorDetails(applyError)
                        + "\nОшибка восстановления прежнего показа. " + ErrorDetails(restoreError), applyError);
                }
                throw;
            }
        }
        catch (Exception error)
        {
            report += "\n\nНастройка отображения кривых. " + ErrorDetails(error);
        }
        return ShowReport(NXMessageBox.DialogType.Information, report);
    }
    private static string ShowReport(NXMessageBox.DialogType type, string report)
    {
        try { Show(type, report); return ""; }
        catch (Exception error)
        {
            return NativeReport(type, report + "\n\nОшибка окна отчёта NX. " + ErrorDetails(error));
        }
    }
    private static string NativeReport(NXMessageBox.DialogType type, string report)
    {
        string text = SaveDiagnostic(report);
        try { ShowWindowsReport(type, text); return ""; }
        catch (Exception error) { return text.Replace("\n", " ") + " Ошибка окна Windows. " + error.Message; }
    }
    private static string SaveDiagnostic(string report)
    {
        // NXOpen.LogFile.WriteLine can itself raise error 66 while an abort is pending.
        try
        {
            string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "NXOpen-SCRIPTS", "engraving");
            Directory.CreateDirectory(directory);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
            string path = System.IO.Path.Combine(directory, "NX_Engraving_" + stamp + "_" + Guid.NewGuid().ToString("N") + ".log");
            File.WriteAllText(path, Title + Environment.NewLine + report, new UTF8Encoding(false));
            return report + "\n\nФайл отчёта\n" + path;
        }
        catch (Exception error) { return report + "\n\nНе удалось записать файл отчёта. " + error.Message; }
    }
    private static string AssignAxes(UFSession uf, Part part, PlanarMilling operation, EngravingParents parents,
        List<FaceGroup> groups, PlanarCurveChains.Frame frame, HashSet<Tag> assigned, int skipped, double unit, double joinTolerance)
    {
        EnsureNoInheritedBoundaries(uf, operation);
        if (parents == null && !assigned.SetEquals(AssignedCurves(uf, operation))) throw new InvalidOperationException("Границы операции изменились во время выбора. Повторите запуск.");
        IntPtr[] oldBoundaries = Boundaries(uf, operation.Tag);
        if (parents != null && oldBoundaries.Length != 0)
            throw new InvalidOperationException("Шаблон уже содержит границы детали. Проверьте родительскую геометрию.");
        List<Tag[]> oldMembers = new List<Tag[]>();
        foreach (IntPtr boundary in oldBoundaries) oldMembers.Add(MemberTags(uf, boundary));
        List<CurveInfo> curves = new List<CurveInfo>(); List<PlanarCurveChains.Chain> chains = new List<PlanarCurveChains.Chain>();
        int dots = 0, junctions = 0, circularReturns = 0, offsetCorners = 0;
        int wallRegions = 0, mixedRegions = 0, medialRegions = 0;
        int lines = 0, arcs = 0, splines = 0;
        double minimumGap = double.MaxValue, maximumGap = 0;
        foreach (FaceGroup group in groups)
        {
            int expected = 0;
            foreach (EngravingCenterlines.Result result in group.Results)
            { expected += result.Circles.Count; foreach (List<EngravingCenterlines.Bezier> stroke in result.Curves) expected += stroke.Count; }
            foreach (EngravingCenterlines.Result result in group.Results)
            {
                if (result.Curves.Count > 0)
                {
                    if (result.WallReconstruction) wallRegions++;
                    else if (result.LocalWallArcs) mixedRegions++;
                    else medialRegions++;
                }
                offsetCorners += result.OffsetCorners;
                junctions += result.SeparatedJunctions;
                if (result.CircularReturn) circularReturns++;
                if (result.SeparatedJunctions > 0) { minimumGap = Math.Min(minimumGap, result.JunctionGap / unit); maximumGap = Math.Max(maximumGap, result.JunctionGap / unit); }
                for (int j = 0; j < result.Curves.Count; j++)
                {
                    PlanarCurveChains.Chain chain = new PlanarCurveChains.Chain { Closed = result.Strokes[j].Closed };
                    foreach (EngravingCenterlines.Bezier data in result.Curves[j])
                    {
                        if (data.Line) lines++;
                        else if (data.Sweep != 0) arcs++;
                        else splines++;
                        Curve curve = CreateCurve(uf, part, frame, data); Stamp(curve, group, expected);
                        AddCurve(uf, curve, curves, chain, joinTolerance);
                    }
                    CheckChain(curves, chain, joinTolerance); chains.Add(chain);
                }
                foreach (EngravingCenterlines.Circle circle in result.Circles)
                {
                    Arc arc = part.Curves.CreateArc(World(frame, circle.Center),
                        new Vector3d(frame.X.X, frame.X.Y, frame.X.Z), new Vector3d(frame.Y.X, frame.Y.Y, frame.Y.Z), circle.Radius, 0, 2 * Math.PI);
                    Stamp(arc, group, expected);
                    PlanarCurveChains.Chain chain = new PlanarCurveChains.Chain { Closed = true };
                    AddCurve(uf, arc, curves, chain, joinTolerance); CheckChain(curves, chain, joinTolerance); chains.Add(chain); dots++;
                }
            }
        }
        if (chains.Count == 0) throw new InvalidOperationException("По выбранным граням не построено ни одной цепочки.");
        Plane boundaryPlane = part.Planes.CreatePlane(new Point3d(frame.Origin.X, frame.Origin.Y, frame.Origin.Z),
            new Vector3d(frame.Z.X, frame.Z.Y, frame.Z.Z), SmartObject.UpdateOption.WithinModeling);
        Matrix3x3 matrix = new Matrix3x3 { Xx = frame.X.X, Xy = frame.X.Y, Xz = frame.X.Z,
            Yx = frame.Y.X, Yy = frame.Y.Y, Yz = frame.Y.Z, Zx = frame.Z.X, Zy = frame.Z.Y, Zz = frame.Z.Z };
        string target = parents == null ? "Операция: " + operation.Name : "Создана операция: " + operation.Name + parents.Report();
        CommitBoundaries(uf, part, operation, parents, unit, boundaryPlane, matrix, curves, chains, oldMembers, assigned);
        int closed = chains.FindAll(delegate(PlanarCurveChains.Chain c) { return c.Closed; }).Count;
        return target + "\nСоздано кривых: " + curves.Count
            + "\nПрямых — " + lines + ", дуг — " + arcs + ", сплайнов — " + splines
            + "\nОбластей по стенкам — " + wallRegions + ", смешанно — " + mixedRegions + ", по средней линии — " + medialRegions
            + "\nУглов по смещению стенок — " + offsetCorners
            + "\nЦепочек кривых: " + chains.Count + " (разомкнутых: " + (chains.Count - closed) + ", замкнутых: " + closed + ")"
            + "\nТочек (окружностей D/2): " + dots + (skipped > 0 ? "\nРанее обработанных граней пропущено: " + skipped : "")
            + "\nКруговых возвратов (прямая + дуга, Open): " + circularReturns
            + "\nСуществующих границ сохранено: " + oldBoundaries.Length
            + "\nРазделено узлов: " + junctions + (junctions > 0 ? "; зазор: " + minimumGap.ToString("0.###")
                + (maximumGap > minimumGap * 1.001 ? "–" + maximumGap.ToString("0.###") : "") + " мм." : "")
            + "\n\nНовые кривые созданы в плоскости выбранных граней. Tool Position: ON; Stock: 0. Допуск задаётся в операции."
            + "\nДопуск подгонки сплайна к расчётной оси — до 0,002 мм, на тонких участках до 5% местной ширины."
            + "\nПроверьте средние линии, уровни резания и рассчитайте траекторию штатной командой NX.\nОтмена: Ctrl+Z.";
    }

    private static void CommitBoundaries(UFSession uf, Part part, PlanarMilling operation, EngravingParents parents,
        double unit, Plane boundaryPlane, Matrix3x3 matrix, List<CurveInfo> curves, List<PlanarCurveChains.Chain> chains,
        List<Tag[]> oldMembers, HashSet<Tag> assigned)
    {
        if (parents != null) EngravingPreset.SetUfParameters(uf, operation, unit);
        PlanarMillingBuilder builder = part.CAMSetup.CAMOperationCollection.CreatePlanarMillingBuilder(operation);
        try
        {
            if (parents != null)
            {
                EngravingPreset.Apply(builder, unit, parents.ReferenceTool);
                foreach (BoundarySet item in builder.PartBoundary.BoundaryList.GetContents())
                {
                    BoundarySetPlanarMill placeholder = item as BoundarySetPlanarMill;
                    if (placeholder == null || placeholder.BoundaryMemberList.GetContents().Length != 0)
                        throw new InvalidOperationException("У новой операции уже есть непустая граница детали.");
                    builder.PartBoundary.BoundaryList.Erase(item);
                }
            }
            foreach (PlanarCurveChains.Chain chain in chains)
            {
                NXObject[] objects = new NXObject[chain.Items.Count];
                for (int i = 0; i < objects.Length; i++) objects[i] = curves[chain.Items[i]].Curve;
                V startPoint = curves[chain.Items[0]].Start;
                BoundarySetPlanarMill set = EngravingCamBoundary.Append(builder.PartBoundary, objects,
                    new Point3d(startPoint.X, startPoint.Y, startPoint.Z), matrix, boundaryPlane, chain.Closed);
                if (parents == null) EngravingCamBoundary.Verify(set, chain.Closed);
            }
            builder.Commit();
        }
        finally { builder.Destroy(); }
        if (parents != null) return;

        // An existing operation may already contain user boundaries. Preserve the append-mode checks.
        VerifyNewBoundaries(part, operation, oldMembers, curves, chains);
        HashSet<Tag> expectedTags = new HashSet<Tag>(assigned);
        foreach (CurveInfo curve in curves) expectedTags.Add(curve.Curve.Tag);
        if (!AssignedCurves(uf, operation).SetEquals(expectedTags) || Boundaries(uf, operation.Tag).Length != oldMembers.Count + chains.Count)
            throw new InvalidOperationException("NX сохранил другой состав границ. Изменение отменяется.");
    }

    private static Face[] SelectFaces()
    {
        TaggedObject[] objects;
        Selection.Response response = UI.GetUI().SelectionManager.SelectTaggedObjects(
            "Выберите плоские грани ДНА букв и круглых точек (не боковые стенки)", Title,
            Selection.SelectionScope.AnyInAssembly, Selection.SelectionAction.ClearAndEnableSpecific,
            false, false, new Selection.MaskTriple[] { new Selection.MaskTriple(UFConstants.UF_solid_type, 0, UFConstants.UF_UI_SEL_FEATURE_ANY_FACE) }, out objects);
        if (response == Selection.Response.Cancel || response == Selection.Response.Back || objects == null || objects.Length == 0) return null;
        Dictionary<Tag, Face> result = new Dictionary<Tag, Face>();
        foreach (TaggedObject item in objects)
        {
            Face face = item as Face;
            if (face == null || face.SolidFaceType != Face.FaceType.Planar)
                throw new InvalidOperationException("Выбирайте только плоские грани дна гравировки. Наклонные стенки, скругления и цилиндрические грани не подходят.");
            result[face.Tag] = face;
        }
        return new List<Face>(result.Values).ToArray();
    }
    private static List<FaceGroup> Prepare(UFSession uf, Part part, Face[] selected, HashSet<Tag> assigned,
        double tolerance, double joinTolerance, out PlanarCurveChains.Frame frame, out int skipped)
    {
        Dictionary<string, EdgeData> edgeCache = new Dictionary<string, EdgeData>(); List<FaceData> faces = new List<FaceData>(); List<V> all = new List<V>();
        for (int i = 0; i < selected.Length; i++)
        {
            uf.Ui.SetStatus("Чтение граней гравировки: " + (i + 1) + " / " + selected.Length);
            Face face = selected[i], prototype = face.IsOccurrence ? face.Prototype as Face : face;
            if (prototype == null) throw new InvalidOperationException("Не удалось прочитать исходную грань компонента.");
            if (!face.IsOccurrence && (face.OwningPart == null || face.OwningPart.Tag != part.Tag))
                throw new InvalidOperationException("Выбрана грань другой открытой детали. Выбирайте геометрию рабочей детали или её компонентов.");
            double[,] transform = null; string occurrence = "work";
            if (face.IsOccurrence)
            {
                if (Session.GetSession().Parts.Display.Tag != part.Tag)
                    throw new InvalidOperationException("Для выбора граней компонентов сделайте CAM-деталь одновременно рабочей и отображаемой.");
                Part sourcePart = prototype.OwningPart as Part;
                if (sourcePart == null || sourcePart.PartUnits != part.PartUnits)
                    throw new InvalidOperationException("Компонент и CAM-деталь должны иметь одинаковые единицы длины.");
                transform = new double[4, 4]; uf.Assem.AskTransformOfOcc(face.Tag, transform);
                occurrence = face.OwningComponent.JournalIdentifier;
            }
            FaceData data = new FaceData { SelectedFace = face, Key = Hash(occurrence + "|" + prototype.OwningPart.Leaf + "|" + prototype.JournalIdentifier) };
            List<string> shape = new List<string>();
            foreach (Edge edge in prototype.GetEdges())
            {
                string key = occurrence + "|" + ((uint)edge.Tag).ToString(CultureInfo.InvariantCulture); EdgeData entry;
                if (!edgeCache.TryGetValue(key, out entry))
                {
                    entry = new EdgeData { Key = key, Points = SampleEdge(uf, edge, transform, tolerance * 0.1) }; edgeCache.Add(key, entry);
                    all.AddRange(entry.Points);
                }
                data.Edges.Add(entry);
                StringBuilder points = new StringBuilder(); foreach (V p in entry.Points)
                    points.Append(p.X.ToString("R", CultureInfo.InvariantCulture)).Append(',').Append(p.Y.ToString("R", CultureInfo.InvariantCulture)).Append(',').Append(p.Z.ToString("R", CultureInfo.InvariantCulture)).Append(';');
                shape.Add(points.ToString());
            }
            shape.Sort(StringComparer.Ordinal); data.Shape = Hash(string.Join("|", shape.ToArray())); faces.Add(data);
        }
        Matrix3x3 wcs = part.WCS.CoordinateSystem.Orientation.Element;
        frame = PlanarCurveChains.FindPlane(all, new V(wcs.Zx, wcs.Zy, wcs.Zz), tolerance * 0.25);
        List<FaceGroup> groups = GroupFaces(faces); Dictionary<string, Existing> existing = ReadExisting(assigned);
        List<FaceGroup> pending = new List<FaceGroup>(); skipped = 0;
        foreach (FaceGroup group in groups)
        {
            Existing previous;
            if (existing.TryGetValue(group.Key, out previous))
            {
                if (previous.Revision != GeometryRevision)
                    throw new InvalidOperationException("Для этих граней остались оси из прежней версии скрипта. Удалите их из границ операции и модели либо отмените прежний запуск через Undo, затем создайте оси заново.");
                if (previous.Shape != group.Shape || previous.Count != previous.Expected)
                    throw new InvalidOperationException("Для выбранной грани уже есть осевые кривые, но модель или состав границ изменился. Удалите прежний набор осей из операции и модели либо отмените предыдущий запуск, затем повторите расчёт.");
                skipped += group.Faces.Count; continue;
            }
            foreach (Existing old in existing.Values) foreach (FaceData face in group.Faces) if (old.Faces.Contains(face.Key))
                throw new InvalidOperationException("Часть выбранных граней уже использована в другом наборе осей. Выберите прежний набор целиком или удалите его перед новым расчётом.");
            pending.Add(group);
        }
        for (int i = 0; i < pending.Count; i++)
        {
            uf.Ui.SetStatus("Построение осей гравировки: " + (i + 1) + " / " + pending.Count);
            double unit = part.PartUnits == BasePart.Units.Inches ? 1 / 25.4 : 1;
            try
            {
                foreach (EngravingCenterlines.Region region in GroupRegions(pending[i], frame, joinTolerance))
                    pending[i].Results.Add(EngravingRoutes.Build(EngravingCenterlines.Build(region, tolerance), region, 0.02 * unit, tolerance));
            }
            catch (Exception ex) { throw new FaceGeometryException(pending[i], i + 1, pending.Count, ex); }
        }
        return pending;
    }
    private static List<V> SampleEdge(UFSession uf, Edge edge, double[,] transform, double tolerance)
    {
        IntPtr eval = IntPtr.Zero;
        try
        {
            uf.Eval.Initialize2(edge.Tag, out eval); double[] limits = new double[2]; uf.Eval.AskLimits(eval, limits);
            bool line; uf.Eval.IsLine(eval, out line); int parts = line ? 1 : 16;
            List<V> result = new List<V>(); V a = Evaluate(uf, eval, limits[0], transform); result.Add(a);
            for (int i = 0; i < parts; i++)
            {
                double t0 = limits[0] + (limits[1] - limits[0]) * i / parts, t1 = limits[0] + (limits[1] - limits[0]) * (i + 1) / parts;
                V b = Evaluate(uf, eval, t1, transform); Subdivide(uf, eval, transform, t0, t1, a, b, tolerance, result, 0); a = b;
            }
            return result;
        }
        finally { if (eval != IntPtr.Zero) uf.Eval.Free(eval); }
    }
    private static V Evaluate(UFSession uf, IntPtr evaluator, double t, double[,] m)
    {
        double[] a = new double[3]; uf.Eval.Evaluate(evaluator, 0, t, a, new double[3]);
        V p = m == null ? new V(a[0], a[1], a[2]) : new V(m[0, 0] * a[0] + m[0, 1] * a[1] + m[0, 2] * a[2] + m[0, 3],
            m[1, 0] * a[0] + m[1, 1] * a[1] + m[1, 2] * a[2] + m[1, 3], m[2, 0] * a[0] + m[2, 1] * a[1] + m[2, 2] * a[2] + m[2, 3]);
        if (!p.Finite) throw new InvalidOperationException("Ребро содержит некорректные координаты."); return p;
    }
    private static void Subdivide(UFSession uf, IntPtr evaluator, double[,] transform, double t0, double t1, V a, V b,
        double tolerance, List<V> points, int depth)
    {
        V middle = Evaluate(uf, evaluator, (t0 + t1) * 0.5, transform);
        double error = Math.Max(PointLine(middle, a, b), Math.Max(PointLine(Evaluate(uf, evaluator, t0 * 0.75 + t1 * 0.25, transform), a, b),
            PointLine(Evaluate(uf, evaluator, t0 * 0.25 + t1 * 0.75, transform), a, b)));
        if (error <= tolerance) { points.Add(b); return; }
        if (depth >= 18 || points.Count >= 50000) throw new InvalidOperationException("Не удалось точно прочитать сложное ребро грани.");
        Subdivide(uf, evaluator, transform, t0, (t0 + t1) * 0.5, a, middle, tolerance, points, depth + 1);
        Subdivide(uf, evaluator, transform, (t0 + t1) * 0.5, t1, middle, b, tolerance, points, depth + 1);
    }
    private static double PointLine(V p, V a, V b)
    {
        V d = b - a; double n = V.Dot(d, d), t = n > 0 ? Math.Max(0, Math.Min(1, V.Dot(p - a, d) / n)) : 0;
        return (p - a - d * t).Length;
    }
    private static int Root(int[] p, int i) { while (p[i] != i) { p[i] = p[p[i]]; i = p[i]; } return i; }
    private static List<FaceGroup> GroupFaces(List<FaceData> faces)
    {
        int[] parent = new int[faces.Count]; for (int i = 0; i < parent.Length; i++) parent[i] = i;
        Dictionary<string, int> owner = new Dictionary<string, int>();
        for (int i = 0; i < faces.Count; i++) foreach (EdgeData edge in faces[i].Edges)
        { int j; if (owner.TryGetValue(edge.Key, out j)) parent[Root(parent, i)] = Root(parent, j); else owner.Add(edge.Key, i); }
        Dictionary<int, FaceGroup> groups = new Dictionary<int, FaceGroup>();
        for (int i = 0; i < faces.Count; i++) { int root = Root(parent, i); FaceGroup group; if (!groups.TryGetValue(root, out group)) { group = new FaceGroup(); groups.Add(root, group); } group.Faces.Add(faces[i]); }
        foreach (FaceGroup group in groups.Values)
        {
            group.Faces.Sort(delegate(FaceData a, FaceData b) { return StringComparer.Ordinal.Compare(a.Key, b.Key); });
            List<string> keys = new List<string>(), shapes = new List<string>(); foreach (FaceData face in group.Faces) { keys.Add(face.Key); shapes.Add(face.Shape); }
            group.Key = Hash(string.Join(";", keys.ToArray())); group.Shape = Hash(string.Join(";", shapes.ToArray()));
        }
        return new List<FaceGroup>(groups.Values);
    }
    private static List<EngravingCenterlines.Region> GroupRegions(FaceGroup group, PlanarCurveChains.Frame frame, double tolerance)
    {
        Dictionary<string, int> counts = new Dictionary<string, int>(); Dictionary<string, EdgeData> entries = new Dictionary<string, EdgeData>();
        foreach (FaceData face in group.Faces) foreach (EdgeData edge in face.Edges)
        { int count; counts.TryGetValue(edge.Key, out count); counts[edge.Key] = count + 1; entries[edge.Key] = edge; }
        List<EdgeData> edges = new List<EdgeData>(); List<PlanarCurveChains.Ends> ends = new List<PlanarCurveChains.Ends>();
        foreach (KeyValuePair<string, int> entry in counts)
        {
            if (entry.Value > 2) throw new InvalidOperationException("Неоднозначное общее ребро выбранных граней.");
            if (entry.Value != 1) continue;
            EdgeData edge = entries[entry.Key]; edges.Add(edge); ends.Add(new PlanarCurveChains.Ends(edge.Points[0], edge.Points[edge.Points.Count - 1]));
        }
        List<List<P>> loops = new List<List<P>>();
        foreach (PlanarCurveChains.Chain chain in PlanarCurveChains.Build(ends, tolerance))
        {
            if (!chain.Closed) throw new InvalidOperationException("Контур выбранных граней не замкнут. Выберите полные плоские грани дна букв.");
            List<P> loop = new List<P>();
            for (int i = 0; i < chain.Items.Count; i++)
            {
                List<V> points = edges[chain.Items[i]].Points;
                for (int j = 0; j < points.Count - 1; j++)
                {
                    V p = points[chain.Reversed[i] ? points.Count - 1 - j : j] - frame.Origin;
                    loop.Add(new P(V.Dot(p, frame.X), V.Dot(p, frame.Y)));
                }
            }
            loops.Add(loop);
        }
        return EngravingCenterlines.Regions(loops);
    }
    private static Dictionary<string, Existing> ReadExisting(HashSet<Tag> assigned)
    {
        Dictionary<string, Existing> result = new Dictionary<string, Existing>();
        foreach (Tag tag in assigned)
        {
            NXObject item = NXObjectManager.Get(tag) as NXObject;
            if (item == null || !item.HasUserAttribute(GroupAttribute, NXObject.AttributeType.String, -1)) continue;
            string key = item.GetStringUserAttribute(GroupAttribute, -1), shape = item.GetStringUserAttribute(ShapeAttribute, -1);
            string revision = item.HasUserAttribute(RevisionAttribute, NXObject.AttributeType.String, -1) ? item.GetStringUserAttribute(RevisionAttribute, -1) : "1";
            int count = int.Parse(item.GetStringUserAttribute(CountAttribute, -1), CultureInfo.InvariantCulture); Existing entry;
            if (!result.TryGetValue(key, out entry)) { entry = new Existing { Shape = shape, Expected = count, Revision = revision }; result.Add(key, entry); }
            if (entry.Shape != shape || entry.Expected != count || entry.Revision != revision) throw new InvalidOperationException("Несогласованные метки ранее созданных осей гравировки.");
            entry.Count++;
            foreach (NXObject.AttributeInformation attribute in item.GetUserAttributes()) if (attribute.Title == SourceAttribute && attribute.Type == NXObject.AttributeType.String) entry.Faces.Add(attribute.StringValue);
        }
        return result;
    }
    private static void Stamp(Curve curve, FaceGroup group, int count)
    {
        curve.SetName("PM_ENGRAVING_CENTER");
        curve.SetUserAttribute(GroupAttribute, -1, group.Key, Update.Option.Now);
        curve.SetUserAttribute(ShapeAttribute, -1, group.Shape, Update.Option.Now);
        curve.SetUserAttribute(CountAttribute, -1, count.ToString(CultureInfo.InvariantCulture), Update.Option.Now);
        curve.SetUserAttribute(RevisionAttribute, -1, GeometryRevision, Update.Option.Now);
        for (int i = 0; i < group.Faces.Count; i++) curve.SetUserAttribute(SourceAttribute, i, group.Faces[i].Key, Update.Option.Now);
    }
    private static string Hash(string text)
    {
        // NX journal compilers use different standard assembly references in .NET Framework and .NET 10.
        Type type = typeof(object).Assembly.GetType("System.Security.Cryptography.SHA256", false);
        if (type == null) type = Type.GetType("System.Security.Cryptography.SHA256, System.Security.Cryptography", false);
        if (type == null) type = Type.GetType("System.Security.Cryptography.SHA256, System.Security.Cryptography.Algorithms", false);
        if (type == null) throw new InvalidOperationException("Не найден системный SHA-256 для проверки повторного выбора.");
        System.Reflection.MethodInfo factory = type.GetMethod("Create", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
        System.Reflection.MethodInfo compute = type.GetMethod("ComputeHash", new Type[] { typeof(byte[]) });
        if (factory == null || compute == null) throw new InvalidOperationException("Не удалось получить системный SHA-256.");
        object algorithm = factory.Invoke(null, null);
        using ((IDisposable)algorithm)
        { byte[] data = (byte[])compute.Invoke(algorithm, new object[] { Encoding.UTF8.GetBytes(text) }); return BitConverter.ToString(data).Replace("-", "").ToLowerInvariant(); }
    }
    private static Point3d World(PlanarCurveChains.Frame frame, P point)
    {
        return new Point3d(frame.Origin.X + frame.X.X * point.X + frame.Y.X * point.Y,
            frame.Origin.Y + frame.X.Y * point.X + frame.Y.Y * point.Y, frame.Origin.Z + frame.X.Z * point.X + frame.Y.Z * point.Y);
    }
    private static Vector3d WorldDirection(PlanarCurveChains.Frame frame, P direction)
    {
        return new Vector3d(frame.X.X*direction.X + frame.Y.X*direction.Y, frame.X.Y*direction.X + frame.Y.Y*direction.Y,
            frame.X.Z*direction.X + frame.Y.Z*direction.Y);
    }
    private static Curve CreateCurve(UFSession uf, Part part, PlanarCurveChains.Frame frame, EngravingCenterlines.Bezier curve)
    {
        Point3d a = World(frame, curve.A), d = World(frame, curve.D);
        if (curve.Line) return part.Curves.CreateLine(a, d);
        if (curve.Sweep != 0)
        {
            P radial = curve.A - curve.Center, x = radial.Unit(), y = new P(-x.Y,x.X)*Math.Sign(curve.Sweep);
            return part.Curves.CreateArc(World(frame, curve.Center), WorldDirection(frame,x), WorldDirection(frame,y),
                radial.Length, 0, Math.Abs(curve.Sweep));
        }
        Point3d[] points = new Point3d[] { a, World(frame, curve.B), World(frame, curve.C), d }; double[,] poles = new double[4, 4];
        for (int i = 0; i < 4; i++) { poles[i, 0] = points[i].X; poles[i, 1] = points[i].Y; poles[i, 2] = points[i].Z; poles[i, 3] = 1; }
        UFCurve.Spline data = new UFCurve.Spline { num_poles = 4, order = 4, is_rational = 0,
            knots = new double[] { 0, 0, 0, 0, 1, 1, 1, 1 }, poles = poles, start_param = 0, end_param = 1 };
        Tag tag; int statesCount; UFCurve.State[] states; uf.Curve.CreateSpline(ref data, out tag, out statesCount, out states);
        Curve result = tag == Tag.Null ? null : NXObjectManager.Get(tag) as Curve;
        if (result == null || statesCount != 0) throw new InvalidOperationException("NX не подтвердил создание сплайна."); return result;
    }
    private static void AddCurve(UFSession uf, Curve curve, List<CurveInfo> curves, PlanarCurveChains.Chain chain, double tolerance)
    { chain.Items.Add(curves.Count); chain.Reversed.Add(false); curves.Add(InspectCurve(uf, curve, tolerance)); }
    private static void CheckChain(List<CurveInfo> curves, PlanarCurveChains.Chain chain, double tolerance)
    {
        for (int i = 1; i < chain.Items.Count; i++) if ((curves[chain.Items[i - 1]].End - curves[chain.Items[i]].Start).Length > tolerance)
            throw new InvalidOperationException("NX создал разрыв средней линии.");
        if (chain.Closed && (curves[chain.Items[0]].Start - curves[chain.Items[chain.Items.Count - 1]].End).Length > tolerance)
            throw new InvalidOperationException("NX не замкнул среднюю линию.");
    }
    private static PlanarMilling SelectedOperation(UFSession uf, Part part, out NCGroup group)
    {
        group = null;
        int count; Tag[] tags;
        uf.UiOnt.AskSelectedNodes(out count, out tags);
        if (count == 0 && (tags == null || tags.Length == 0)) return null;
        if (count != 1 || tags == null || tags.Length != 1 || tags[0] == Tag.Null)
            throw new InvalidOperationException("Неоднозначное выделение. Выделите одну PLANAR_MILL или снимите выделение для создания операции.");
        NXObject item = NXObjectManager.Get(tags[0]) as NXObject;
        if (item == null || item.IsOccurrence || item.OwningPart == null || item.OwningPart.Tag != part.Tag)
            throw new InvalidOperationException("Выберите объект навигатора из рабочей CAM-детали.");
        PlanarMilling operation = item as PlanarMilling;
        if (operation != null) return operation;
        group = item as NCGroup;
        if (group == null) throw new InvalidOperationException("Выбранный объект не подходит. Выделите одну PLANAR_MILL или снимите выделение.");
        return null;
    }

    private static CurveInfo InspectCurve(UFSession uf, Curve curve, double tolerance)
    {
        if (!(curve is Line) && !(curve is Arc) && !(curve is Spline) && !(curve is Ellipse))
            throw new InvalidOperationException("В V1 поддерживаются отрезки, дуги, окружности, эллипсы и сплайны.");
        if (curve.GetLength() <= tolerance)
            throw new InvalidOperationException("Обнаружена кривая нулевой длины. Уберите её из выбора.");
        CurveInfo info = new CurveInfo { Curve = curve };
        IntPtr evaluator = IntPtr.Zero;
        try
        {
            uf.Eval.Initialize2(curve.Tag, out evaluator);
            double[] limits = new double[2]; uf.Eval.AskLimits(evaluator, limits);
            for (int i = 0; i <= 16; i++)
            {
                double[] p = new double[3];
                uf.Eval.Evaluate(evaluator, 0, limits[0] + (limits[1] - limits[0]) * i / 16.0, p, new double[3]);
                V point = new V(p[0], p[1], p[2]);
                if (!point.Finite) throw new InvalidOperationException("Кривая содержит некорректные координаты.");
                info.PlanePoints.Add(point);
                if (i == 0) info.Start = point;
                if (i == 16) info.End = point;
            }
            Spline spline = curve as Spline;
            // Control points make the coplanarity check exact for supported splines.
            if (spline != null) foreach (Point3d pole in spline.Get3DPoles())
                info.PlanePoints.Add(new V(pole.X, pole.Y, pole.Z));
        }
        finally { if (evaluator != IntPtr.Zero) uf.Eval.Free(evaluator); }
        return info;
    }

    private static IntPtr[] Boundaries(UFSession uf, Tag tag)
    {
        int count; IntPtr[] data;
        uf.Cambnd.AskBoundaries(tag, CamGeomType.CamPart, out count, out data);
        if (count == 0) return new IntPtr[0];
        if (data == null || data.Length != count) throw new InvalidOperationException("Не удалось прочитать границы операции.");
        return data;
    }

    private static void EnsureNoInheritedBoundaries(UFSession uf, PlanarMilling operation)
    {
        bool inherited; uf.Cambnd.IsInherited(operation.Tag, CamGeomType.CamPart, out inherited);
        if (!inherited) return;
        if (Boundaries(uf, operation.Tag).Length > 0)
            throw new InvalidOperationException("Операция наследует границы детали. Сначала задайте для неё локальные границы в окне PLANAR_MILL.");
        NCGroup parent = operation.GetParent(CAMSetup.View.Geometry);
        HashSet<Tag> seen = new HashSet<Tag>();
        Tag root = ((Part)operation.OwningPart).CAMSetup.GetRoot(CAMSetup.View.Geometry).Tag;
        while (parent != null)
        {
            if (!seen.Add(parent.Tag)) throw new InvalidOperationException("Цикл в дереве родительской геометрии.");
            if (Boundaries(uf, parent.Tag).Length > 0)
                throw new InvalidOperationException("У родительской геометрии есть наследуемые границы. Сначала задайте для этой операции локальные границы.");
            if (parent.Tag == root) break;
            parent = parent.GetParent();
        }
    }

    private static Tag[] MemberTags(UFSession uf, IntPtr boundary)
    {
        int count; IntPtr[] members;
        uf.Cambnd.AskBoundaryItems(boundary, out count, out members);
        if (count == 0) return new Tag[0];
        if (members == null || members.Length != count) throw new InvalidOperationException("Не удалось прочитать элементы границы.");
        Tag[] result = new Tag[count];
        for (int i = 0; i < count; i++) uf.Cambnd.AskItemEntity(members[i], out result[i]);
        return result;
    }

    private static HashSet<Tag> AssignedCurves(UFSession uf, PlanarMilling operation)
    {
        HashSet<Tag> result = new HashSet<Tag>();
        foreach (IntPtr boundary in Boundaries(uf, operation.Tag))
            foreach (Tag tag in MemberTags(uf, boundary)) if (tag != Tag.Null) result.Add(tag);
        return result;
    }

    private static void VerifyNewBoundaries(Part part, PlanarMilling operation, List<Tag[]> old,
        List<CurveInfo> curves, List<PlanarCurveChains.Chain> chains)
    {
        PlanarMillingBuilder reader = part.CAMSetup.CAMOperationCollection.CreatePlanarMillingBuilder(operation);
        try
        {
            BoundarySet[] sets = reader.PartBoundary.BoundaryList.GetContents();
            if (sets.Length != old.Count + chains.Count) throw new InvalidOperationException("NX изменил количество границ операции.");
            Dictionary<Tag, int> chainByTag = new Dictionary<Tag, int>();
            for (int i = 0; i < chains.Count; i++) foreach (int index in chains[i].Items) chainByTag.Add(curves[index].Curve.Tag, i);
            HashSet<int> verifiedChains = new HashSet<int>(), verifiedOld = new HashSet<int>();
            foreach (BoundarySet item in sets)
            {
                BoundarySetPlanarMill set = item as BoundarySetPlanarMill;
                if (set == null) throw new InvalidOperationException("NX вернул неподдерживаемый набор границ.");
                Tag[] tags = EngravingCamBoundary.Tags(set, true);
                bool previous = false;
                for (int i = 0; i < old.Count; i++) if (!verifiedOld.Contains(i) && SameMembers(tags, old[i]))
                { verifiedOld.Add(i); previous = true; break; }
                if (previous) continue;
                tags = EngravingCamBoundary.Tags(set);
                int index;
                if (tags.Length == 0 || !chainByTag.TryGetValue(tags[0], out index) || !verifiedChains.Add(index))
                    throw new InvalidOperationException("NX изменил состав цепочек гравировки.");
                Tag[] expected = new Tag[chains[index].Items.Count];
                for (int i = 0; i < expected.Length; i++) expected[i] = curves[chains[index].Items[i]].Curve.Tag;
                if (!SameMembers(tags, expected)) throw new InvalidOperationException("NX добавил или пропустил элемент границы гравировки.");
                EngravingCamBoundary.Verify(set, chains[index].Closed);
            }
            if (verifiedOld.Count != old.Count || verifiedChains.Count != chains.Count)
                throw new InvalidOperationException("NX не сохранил все прежние и новые границы.");
        }
        finally { reader.Destroy(); }
    }

    private static bool SameMembers(Tag[] a, Tag[] b)
    {
        if (a.Length != b.Length) return false;
        Dictionary<Tag, int> counts = new Dictionary<Tag, int>();
        foreach (Tag tag in a) { int count; counts.TryGetValue(tag, out count); counts[tag] = count + 1; }
        foreach (Tag tag in b) { int count; if (!counts.TryGetValue(tag, out count) || count == 0) return false; counts[tag] = count - 1; }
        return true;
    }

    private static void Show(NXMessageBox.DialogType type, string message) { UI.GetUI().NXMessageBox.Show(Title, type, message); }
    private static bool AskToResume(string message)
    {
        const uint retryCancel = 5, warning = 0x30, defaultCancel = 0x100;
        return WindowsMessage(message, retryCancel | warning | defaultCancel) == 4; // IDRETRY
    }
    private static void ShowWindowsReport(NXMessageBox.DialogType type, string message)
    {
        WindowsMessage(message, type == NXMessageBox.DialogType.Error ? 0x10u : 0x40u);
    }
    private static int WindowsMessage(string message, uint style)
    {
        const uint foreground = 0x10000, taskModal = 0x2000;
        IntPtr owner = GetActiveWindow();
        int result = MessageBoxW(owner, message, Title, style | foreground | (owner == IntPtr.Zero ? taskModal : 0u));
        if (result == 0 && owner != IntPtr.Zero)
            result = MessageBoxW(IntPtr.Zero, message, Title, style | foreground | taskModal);
        if (result == 0) throw new InvalidOperationException("Windows не открыла окно. Код " + Marshal.GetLastWin32Error());
        return result;
    }
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern int MessageBoxW(IntPtr owner, string message, string caption, uint style);
    public static int GetUnloadOption(string unused) { return (int)Session.LibraryUnloadOption.Immediately; }
}

// CAM parents belong to the target setup. A tag never leaves the current NX session.
internal sealed class EngravingParents
{
    internal const string ToolName = "BALL_D1_HVOST_D2";
    private static readonly CAMSetup.View[] Views = { CAMSetup.View.ProgramOrder, CAMSetup.View.MachineMethod,
        CAMSetup.View.MachineTool, CAMSetup.View.Geometry };
    private static readonly string[] Labels = { "Программа", "Метод", "Инструмент", "Геометрия (MCS)" };
    private sealed class Choice { internal NCGroup Group; internal string Path; }
    private readonly NCGroup[] groups = new NCGroup[4];
    internal bool ReferenceTool { get { return string.Equals(groups[2].Name, ToolName, StringComparison.OrdinalIgnoreCase); } }

    internal static EngravingParents Choose(UFSession uf, Part part, NCGroup hint, string title)
    {
        List<Choice>[] lists = new List<Choice>[Views.Length];
        string[][] names = new string[Views.Length][];
        int[] selected = new int[Views.Length];
        bool usedHint = false;
        for (int i = 0; i < Views.Length; i++)
        {
            NCGroup root = part.CAMSetup.GetRoot(Views[i]);
            lists[i] = new List<Choice>();
            Collect(root, "", Views[i], new HashSet<Tag>(), lists[i]);
            if (lists[i].Count == 0) throw new InvalidOperationException("В рабочей детали нет доступной группы: " + Labels[i] + ".");
            List<string> captions = new List<string>();
            List<string> shortNames = new List<string>();
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var repeated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Choice entry in lists[i])
            {
                captions.Add(entry.Path);
                shortNames.Add(entry.Group.Name);
                if (!paths.Add(entry.Path)) repeated.Add(entry.Path);
            }
            for (int j = 0; j < captions.Count; j++) if (repeated.Contains(captions[j]))
                captions[j] += " [Tag " + ((uint)lists[i][j].Group.Tag).ToString(CultureInfo.InvariantCulture) + "]";
            names[i] = captions.ToArray();
            selected[i] = i == 2 ? UniqueTool(shortNames) : lists[i].Count == 1 ? 0 : -1;
            if (i == 1 && root is Method) selected[i] = lists[i].FindIndex(delegate(Choice c) { return c.Group.Tag == root.Tag; });
            if (hint != null)
            {
                int match = lists[i].FindIndex(delegate(Choice c) { return c.Group.Tag == hint.Tag; });
                if (match >= 0) { selected[i] = match; usedHint = true; }
            }
        }
        if (hint != null && !usedHint)
            throw new InvalidOperationException("Для новой операции выделите программу, метод, инструмент или MCS либо снимите выделение.");
        if (!EngravingParentDialog.Choose(uf.Ui.GetDefaultParent(), title, Labels, names, selected)) return null;
        EngravingParents result = new EngravingParents();
        for (int i = 0; i < lists.Length; i++) result.groups[i] = lists[i][selected[i]].Group;
        return result;
    }

    private static void Collect(NCGroup group, string parent, CAMSetup.View view, HashSet<Tag> visited, List<Choice> choices)
    {
        if (group == null || !visited.Add(group.Tag)) return;
        string path = parent.Length == 0 ? group.Name : parent + " / " + group.Name;
        if (view == CAMSetup.View.ProgramOrder || view == CAMSetup.View.MachineMethod ||
            (view == CAMSetup.View.MachineTool && group is Tool) || (view == CAMSetup.View.Geometry && group is OrientGeometry))
            choices.Add(new Choice { Group = group, Path = path });
        foreach (CAMObject item in group.GetMembers())
        {
            NCGroup child = item as NCGroup;
            if (child != null) Collect(child, path, view, visited, choices);
        }
    }

    internal static int UniqueTool(List<string> names)
    {
        int match = -1;
        for (int i = 0; i < names.Count; i++) if (string.Equals(names[i], ToolName, StringComparison.OrdinalIgnoreCase))
        {
            if (match >= 0) return -1;
            match = i;
        }
        return match;
    }

    internal static string FreeName(HashSet<string> used)
    {
        string name = "GRAVIROVKA";
        for (int i = 1; used.Contains(name); i++) name = "GRAVIROVKA_" + i.ToString(CultureInfo.InvariantCulture);
        return name;
    }

    internal PlanarMilling Create(Part part)
    {
        OperationCollection operations = part.CAMSetup.CAMOperationCollection;
        HashSet<string> used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (CamOperation op in operations.ToArray()) used.Add(op.Name);
        foreach (NCGroup group in part.CAMSetup.CAMGroupCollection.ToArray()) used.Add(group.Name);
        PlanarMilling operation = operations.Create(groups[0], groups[1], groups[2], groups[3],
            "mill_planar", "PLANAR_MILL", OperationCollection.UseDefaultName.False, FreeName(used)) as PlanarMilling;
        if (operation == null) throw new InvalidOperationException("NX не создал PLANAR_MILL из шаблона mill_planar.");
        return operation;
    }

    internal string Report()
    {
        return "\nПрограмма: " + groups[0].Name + " · Метод: " + groups[1].Name
            + "\nИнструмент: " + groups[2].Name + " · MCS: " + groups[3].Name
            + "\nРезание: 350 мм/мин, 7000 об/мин."
            + (ReferenceTool ? "" : " Для выбранного инструмента проверьте подачу на зуб и скорость резания.")
            + "\nОткройте операцию и задайте Floor. Проверьте плоскость безопасности выбранной MCS.";
    }
}

// A standard modal Win32 dialog uses the NX owner and the journal compiler's default references.
internal static class EngravingParentDialog
{
    private delegate IntPtr DialogProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern IntPtr DialogBoxIndirectParamW(IntPtr instance, IntPtr template, IntPtr owner, DialogProc proc, IntPtr param);
    [DllImport("user32.dll")] private static extern bool EndDialog(IntPtr window, IntPtr result);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr window, int id);
    [DllImport("user32.dll")] private static extern bool EnableWindow(IntPtr window, bool enable);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr SendMessageW(IntPtr window, uint message, IntPtr param, IntPtr data);
    [DllImport("user32.dll", EntryPoint = "SendMessageW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr SendText(IntPtr window, uint message, IntPtr param, string data);

    internal static bool Choose(IntPtr owner, string title, string[] labels, string[][] names, int[] selected)
    {
        if (owner == IntPtr.Zero) throw new InvalidOperationException("Не найдено главное окно NX.");
        Exception error = null;
        DialogProc callback = delegate(IntPtr window, uint message, IntPtr wp, IntPtr lp)
        {
            try
            {
                int id = (int)(wp.ToInt64() & 0xffff);
                if (message == 0x0010 || (message == 0x0111 && id == 2))
                { EndDialog(window, new IntPtr(2)); return new IntPtr(1); }
                bool initialize = message == 0x0110;
                if (initialize || (message == 0x0111 && (id == 1 || ((wp.ToInt64() >> 16) & 0xffff) == 1)))
                {
                    bool complete = true;
                    for (int i = 0; i < names.Length; i++)
                    {
                        IntPtr combo = GetDlgItem(window, 100 + i);
                        if (combo == IntPtr.Zero) throw new InvalidOperationException("Недоступен список: " + labels[i]);
                        if (initialize)
                        {
                            for (int j = 0; j < names[i].Length; j++)
                                if (SendText(combo, 0x0143, IntPtr.Zero, names[i][j]).ToInt64() != j)
                                    throw new InvalidOperationException("Не удалось заполнить список: " + labels[i]);
                            if (selected[i] >= 0) SendMessageW(combo, 0x014e, new IntPtr(selected[i]), IntPtr.Zero);
                        }
                        selected[i] = (int)SendMessageW(combo, 0x0147, IntPtr.Zero, IntPtr.Zero).ToInt64();
                        if (selected[i] < 0 || selected[i] >= names[i].Length) complete = false;
                    }
                    EnableWindow(GetDlgItem(window, 1), complete);
                    if (!initialize && id == 1 && complete) EndDialog(window, new IntPtr(1));
                    return new IntPtr(1);
                }
            }
            catch (Exception ex) { error = ex; EndDialog(window, new IntPtr(2)); return new IntPtr(1); }
            return IntPtr.Zero;
        };
        byte[] template = Template(title, labels, selected[2] < 0);
        IntPtr memory = Marshal.AllocHGlobal(template.Length);
        try
        {
            Marshal.Copy(template, 0, memory, template.Length);
            long result = DialogBoxIndirectParamW(IntPtr.Zero, memory, owner, callback, IntPtr.Zero).ToInt64();
            int nativeError = Marshal.GetLastWin32Error();
            if (error != null) throw new InvalidOperationException("Ошибка выбора групп: " + error.Message, error);
            if (result != 1 && result != 2) throw new InvalidOperationException("Не удалось открыть выбор групп. Код Windows: " + nativeError);
            return result == 1;
        }
        finally { GC.KeepAlive(callback); Marshal.FreeHGlobal(memory); }
    }

    private static byte[] Template(string title, string[] labels, bool chooseTool)
    {
        using (MemoryStream stream = new MemoryStream())
        using (BinaryWriter writer = new BinaryWriter(stream, Encoding.Unicode))
        {
            writer.Write(0x80c808c0u); writer.Write(0u); writer.Write((ushort)(2 * labels.Length + 3));
            writer.Write((short)0); writer.Write((short)0); writer.Write((short)380); writer.Write((short)139);
            writer.Write((ushort)0); writer.Write((ushort)0); Text(writer, title);
            writer.Write((ushort)9); Text(writer, "Segoe UI");
            Control(writer, 0x50000000u, 8, 6, 364, 21, 10, 0x82, chooseTool
                ? "Выберите существующий инструмент и родительские группы новой PLANAR_MILL."
                : "Подтвердите родительские группы новой PLANAR_MILL.");
            for (int i = 0; i < labels.Length; i++)
            {
                short y = (short)(29 + i * 20);
                Control(writer, 0x50000000u, 8, (short)(y + 2), 75, 12, (ushort)(20 + i), 0x82, labels[i]);
                Control(writer, 0x50210003u, 87, y, 285, 114, (ushort)(100 + i), 0x85, "");
            }
            Control(writer, 0x50010001u, 211, 115, 78, 16, 1, 0x80, "Далее");
            Control(writer, 0x50010000u, 294, 115, 78, 16, 2, 0x80, "Отмена");
            return stream.ToArray();
        }
    }

    private static void Control(BinaryWriter writer, uint style, short x, short y, short width, short height,
        ushort id, ushort classId, string text)
    {
        while ((writer.BaseStream.Position & 3) != 0) writer.Write((byte)0);
        writer.Write(style); writer.Write(0u); writer.Write(x); writer.Write(y); writer.Write(width); writer.Write(height);
        writer.Write(id); writer.Write((ushort)0xffff); writer.Write(classId); Text(writer, text); writer.Write((ushort)0);
    }

    private static void Text(BinaryWriter writer, string value)
    { writer.Write(Encoding.Unicode.GetBytes(value)); writer.Write((ushort)0); }
}

// Values are operation settings in the reference part's metric units. No model tags or planes.
internal sealed class EngravingPreset
{
    private readonly double unit;
    private EngravingPreset(double lengthUnit) { unit = lengthUnit; }

    private static bool Close(double a, double b)
    { return !double.IsNaN(a) && !double.IsInfinity(a) && Math.Abs(a - b) <= 1e-8 * Math.Max(1, Math.Abs(b)); }

    private void Setting<T>(string name, T actual, T expected, Action<T> write)
    {
        if (EqualityComparer<T>.Default.Equals(actual, expected)) return;
        try { write(expected); }
        catch (Exception ex) { throw new InvalidOperationException("Не удалось задать " + name + ": " + ex.Message, ex); }
    }

    private void Number(string name, double actual, double expected, Action<double> write)
    { if (!Close(actual, expected)) Setting(name, actual, expected, write); }

    private void Inherit(string name, InheritableBuilder field, bool inherit)
    {
        Setting(name + ".InheritanceStatus", field.InheritanceStatus, inherit, v => field.InheritanceStatus = v);
    }

    private void Local(string name, InheritableDoubleBuilder field, double value)
    {
        Inherit(name, field, false);
        Setting(name + ".ValueIntent", field.ValueIntent, ValueIntent.PartUnits, v => field.ValueIntent = v);
        Number(name, field.Value, value, v => field.Value = v);
    }

    private void Distance(string name, InheritableToolDepBuilder field, double value, bool toolDependent)
    {
        Inherit(name, field, false);
        Setting(name + ".Intent", field.Intent, toolDependent ? ParamValueIntent.ToolDep : ParamValueIntent.PartUnits, v => field.Intent = v);
        Setting(name + ".ValueIntent", field.ValueIntent, toolDependent ? ValueIntent.Function : ValueIntent.PartUnits, v => field.ValueIntent = v);
        Number(name, field.Value, toolDependent ? value : unit * value, v => field.Value = v);
    }

    internal static void Apply(PlanarMillingBuilder builder, double unit, bool referenceTool)
    {
        EngravingPreset preset = new EngravingPreset(unit);
        preset.Cut(builder);
        preset.Moves(builder.NonCuttingBuilder);
        preset.Feeds(builder.FeedsBuilder, referenceTool);
    }

    private void Cut(PlanarMillingBuilder builder)
    {
        var cut = builder.CutParameters;
        var levels = builder.CutLevel;
        Setting("Cut Pattern", builder.CutPattern.CutPattern, CutPatternBuilder.Types.Profile, v => builder.CutPattern.CutPattern = v);
        Setting("Cut Direction", cut.CutDirection.Type, CutDirection.Types.Climb, v => cut.CutDirection.Type = v);
        Setting("Cut Levels", levels.CutLevelType, CutLevelPlanar.Types.Constant, v => levels.CutLevelType = v);
        Setting("Top Off Critical Depths", levels.TopOffCriticalDepths, true, v => levels.TopOffCriticalDepths = v);
        Setting("Description", builder.Description, "", v => builder.Description = v);
        Setting("Post Tool Path Exit", builder.PostToolPathExit, "", v => builder.PostToolPathExit = v);
        Setting("Defer Cutting", builder.DeferCuttingStatus, false, v => builder.DeferCuttingStatus = v);
        Setting("Save 2D IPW", builder.Save2dIpw, false, v => builder.Save2dIpw = v);
        Setting("Gouge Checking", builder.GougeChecking, false, v => builder.GougeChecking = v);
        Setting("Additional Passes", builder.AdditionalPasses, 0, v => builder.AdditionalPasses = v);
        Number("Z Depth Offset", builder.ZdepthOffset, 0, v => builder.ZdepthOffset = v);
        Inherit("Common Depth", levels.CommonDepth, true);
        Inherit("Distance From Floor", levels.DistanceFromFloor, true);
        Inherit("Distance From Top", levels.DistanceFromTop, true);
        Inherit("Minimum Depth", levels.MinimumDepth, true);
        Inherit("Incremental Side Stock", levels.IncrementalSideStock, true);
        Setting("Floor Same As Part Stock", cut.FloorSameAsPartStock, false, v => cut.FloorSameAsPartStock = v);
        Inherit("Part Stock", cut.PartStock, true);
        Inherit("Floor Stock", cut.FloorStock, true);
        Inherit("Cut Tolerances", cut.Tolerances, true);
        Local("Part Stock Offset", cut.PartStockOffset, 0);
        Distance("Holder Clearance", cut.HolderClearance, 3, false);
        Distance("Shank Clearance", cut.ShankClearance, 3, false);
        Distance("Neck Clearance", cut.NeckClearance, 0, false);
        Distance("Max Cut Step", cut.MaxCutStep, 0.1, false);
        Distance("Filleting Radius", cut.CornerControl.FilletingRadius, 50, true);
        Distance("Finish Stepover", cut.FinishPasses.FinishStepoverBuilder, 5, true);
        Distance("Max Cut Traverse", cut.MaxCutTraverse.Distance, 150, true);
        Distance("Trochoidal Width", cut.TrochoidalSettings.Width, 60, true);
        Distance("Trochoidal Min Width", cut.TrochoidalSettings.MinWidth, 20, true);
        Distance("Trochoidal Step Ahead", cut.TrochoidalSettings.StepAhead, 40, true);
        Stepover(builder.BndStepover);
        Stepover(cut.Stepover);
    }

    private void Stepover(StepoverBuilder step)
    {
        Setting("Stepover", step.StepoverType, StepoverBuilder.StepoverTypes.PercentToolFlat, v => step.StepoverType = v);
        Setting("Stepover Additional Passes", step.AdditionalPasses, 0, v => step.AdditionalPasses = v);
        Distance("Stepover Distance", step.DistanceBuilder, 15, false);
        Local("Percent Tool Flat", step.PercentToolFlatBuilder, 40);
        Local("Stepover Scallop", step.ScallopBuilder, 0.3 * unit);
    }

    private void Feeds(FeedsBuilder feeds, bool referenceTool)
    {
        Setting("Optimize Feed Rate", feeds.OptimizeFeedRateWhenGenerating, false, v => feeds.OptimizeFeedRateWhenGenerating = v);
        Setting("Spindle RPM Toggle", feeds.SpindleRpmToggle, 1, v => feeds.SpindleRpmToggle = v);
        if (referenceTool)
        {
            Local("Surface Speed", feeds.SurfaceSpeedBuilder, unit == 1 ? 21.991148575128552 : 21.991148575128552 / 0.3048);
            Local("Feed Per Tooth", feeds.FeedPerToothBuilder, 0.025 * unit);
        }
        Local("Spindle RPM", feeds.SpindleRpmBuilder, 7000);
        if (!referenceTool) feeds.RecalculateData(FeedsBuilder.RecalculateBasedOn.SpindleSpeed);
        InheritableFeedBuilder feed = feeds.FeedCutBuilder;
        Inherit("Feed Cut", feed, false);
        Setting("Feed Cut Unit", feed.Unit, FeedRateUnit.PerMinute, v => feed.Unit = v);
        Number("Feed Cut", feed.Value, 350 * unit, v => feed.Value = v);
        if (!referenceTool) feeds.RecalculateData(FeedsBuilder.RecalculateBasedOn.CutFeedRate);
        Inherit("Rapid Output", feeds.FeedRapidOutput, true);
    }

    private void Moves(NcmPlanarBuilder moves)
    {
        Setting("Clearance", moves.ClearanceBuilder.ClearanceType, NcmClearanceBuilder.ClearanceTypes.UseCommon, v => moves.ClearanceBuilder.ClearanceType = v);
        Setting("Initial", moves.InitialType, NcmPlanarBuilder.InitialTypes.Clearance, v => moves.InitialType = v);
        Setting("Final", moves.FinalType, NcmPlanarBuilder.FinalTypes.Clearance, v => moves.FinalType = v);
        var regions = moves.TransferBetweenRegionsBuilder;
        Setting("Between Regions Transfer", regions.Type, NcmTransfer.TransferTypes.Clearance, v => regions.Type = v);
        Setting("Within Levels", moves.TransferWithinLevelsType, NcmPlanarBuilder.TransferWithinLevelsTypes.Clearance, v => moves.TransferWithinLevelsType = v);
        Setting("Within Levels With", moves.TransferWithinLevelsWith, NcmPlanarBuilder.TransferWithinLevelsWiths.UseEngret, v => moves.TransferWithinLevelsWith = v);
        Setting("Between Levels", moves.TransferBetweenLevelsType, NcmPlanarBuilder.TransferBetweenLevelsTypes.PrevPlane, v => moves.TransferBetweenLevelsType = v);
        Setting("Collision Check", moves.CollisionCheck, true, v => moves.CollisionCheck = v);
        Setting("Cutter Compensation", moves.CutcomType, NcmPlanarBuilder.CutcomTypes.None, v => moves.CutcomType = v);
        Distance("Initial Safe Distance", moves.InitialSafeDistanceBuilder, 3, false);
        Distance("Final Safe Distance", moves.FinalSafeDistanceBuilder, 3, false);
        Distance("Between Regions Safe Distance", regions.SafeDistanceBuilder, 3, false);
        Distance("Within Levels Height", moves.TransferWithinLevelsHeightBuilder, 3, false);
        Distance("Within Levels Safe Distance", moves.TransferWithinLevelsSafeDistanceBuilder, 3, false);
        Distance("Within Levels Max Follow", moves.TransferWithinLevelsMaxFollowDistanceBuilder, 500, true);
        Distance("Start Points Effective Distance", moves.StartPointsEffectDistBuilder, 500, true);
        Distance("Predrill Effective Distance", moves.PredrillPointsEffectDistBuilder, 300, true);
        EngageOrRetract(moves.EngageClosedAreaBuilder, NcmPlanarEngRetBuilder.EngRetTypes.PlungeLift, false, false, false);
        EngageOrRetract(moves.EngageOpenAreaBuilder, NcmPlanarEngRetBuilder.EngRetTypes.SameAsClosed, true, false, false);
        EngageOrRetract(moves.EngageInitialClosedBuilder, NcmPlanarEngRetBuilder.EngRetTypes.SameAsDefault, false, false, true);
        EngageOrRetract(moves.EngageInitialOpenBuilder, NcmPlanarEngRetBuilder.EngRetTypes.SameAsDefault, true, false, true);
        EngageOrRetract(moves.RetractAreaBuilder, NcmPlanarEngRetBuilder.EngRetTypes.SameAsEngage, false, true, false);
        EngageOrRetract(moves.RetractFinalBuilder, NcmPlanarEngRetBuilder.EngRetTypes.SameAsDefault, false, true, true);
    }

    private void EngageOrRetract(NcmPlanarEngRetBuilder move, NcmPlanarEngRetBuilder.EngRetTypes type,
        bool open, bool retract, bool firstOrLast)
    {
        string name = (retract ? "Retract" : open ? "Engage Open" : "Engage Closed") + (firstOrLast ? " Initial/Final" : "");
        bool closedEngage = !open && !retract;
        Setting(name, move.EngRetType, type, v => move.EngRetType = v);
        Setting(name + " Height From", move.HeightFrom, NcmPlanarEngRetBuilder.MeasureHeightFrom.PreviousLevel, v => move.HeightFrom = v);
        var clearance = NcmPlanarEngRetBuilder.MinClearanceTypes.ExtendAndTrim;
        if (retract) clearance = firstOrLast ? NcmPlanarEngRetBuilder.MinClearanceTypes.SameAsRetract : NcmPlanarEngRetBuilder.MinClearanceTypes.ExtendOnly;
        else if (open && firstOrLast) clearance = NcmPlanarEngRetBuilder.MinClearanceTypes.SameAsOpenEngage;
        Setting(name + " Minimum Clearance", move.MinimumClearance, clearance, v => move.MinimumClearance = v);
        Setting(name + " If Engage Does Not Fit", move.IfEngageDoesNotFit, NcmPlanarEngRetBuilder.IfEngageDoesNotFitTypes.Plunge, v => move.IfEngageDoesNotFit = v);
        Setting(name + " Ignore Blank On Trim Side", move.IgnoreBlankOnTrimSide, closedEngage, v => move.IgnoreBlankOnTrimSide = v);
        Setting(name + " Use Effective Distance", move.UseEffectDist, true, v => move.UseEffectDist = v);
        Setting(name + " Use Max Width", move.UseMaxWidth, false, v => move.UseMaxWidth = v);
        Setting(name + " Start At Arc Center", move.StartAtArcCenter, false, v => move.StartAtArcCenter = v);
        Number(name + " Arc Angle", move.ArcAngle, 90, v => move.ArcAngle = v);
        Number(name + " Swing Angle", move.SwingAngle, 0, v => move.SwingAngle = v);
        Number(name + " Ramp Angle", move.RampAngle, closedEngage ? 15 : 0, v => move.RampAngle = v);
        Distance(name + " Height", move.HeightBuilder, retract ? 50 : 3, retract);
        Distance(name + " Length", move.LengthBuilder, open ? 50 : 90, true);
        Distance(name + " Radius", move.RadiusBuilder, open ? 7 : 90, !open);
        Distance(name + " Effective Distance", move.EffectDistBuilder, 500, true);
        Distance(name + " Max Width", move.MaxWidthBuilder, 500, true);
        Distance(name + " Min Clearance", move.MinClearanceBuilder, closedEngage ? 0 : 50, !closedEngage);
        if (firstOrLast)
        {
            Inherit(name + " Diameter", move.DiameterBuilder, true);
            Inherit(name + " Min Ramp Length", move.MinRampLengthBuilder, true);
            Inherit(name + " Helical Ramp Angle", move.HelicalRampAngleBuilder, true);
        }
        else
        {
            Distance(name + " Diameter", move.DiameterBuilder, 90, true);
            Distance(name + " Min Ramp Length", move.MinRampLengthBuilder, 10, true);
            Local(name + " Helical Ramp Angle", move.HelicalRampAngleBuilder, closedEngage ? 3 : 0);
        }
        if (!closedEngage)
        {
            Distance(name + " Extend Before Arc", move.ExtendBeforeArc, 0, false);
            Distance(name + " Extend After Arc", move.ExtendAfterArc, 0, false);
        }
    }

    // Public UF operation parameters not covered by the builder, including the separate
    // boundary tolerance pair. Only documented scalar kinds are written, never pointers or object tags.
    internal static void SetUfParameters(UFSession uf, PlanarMilling operation, double unit)
    {
        var fields = new UfFields(uf.Param, operation.Tag);
        // Retain the source's inheritance of the tool, geometry, method and clearance. A target
        // group may supply a different value or fall back to the system default.
        int[] inherited = { 5, 6, 7, 10, 11, 12, 13, 14, 16, 18, 19, 59, 62, 66, 67, 109, 220, 380, 382,
            430, 1000, 1001, 1002, 1005, 1017, 1038, 1040, 1041, 1042, 1200, 3000, 4000, 4001, 6108, 6113,
            6125, 7361, 7386, 7387, 8708, 10410, 10412, 16010 };
        foreach (int index in inherited) fields.FromParent(index);

        fields.Pair(37, "Boundary Tolerances", 0.03 * unit, 0.03 * unit);
        fields.Integer(30, "Return Method", 1);
        fields.Integer(45, "Start Method", 1);
        fields.Real(42, "Min Clearance", 3 * unit);
        fields.Real(57, "NURBS Fitting Tolerance", 0.03 * unit);
        fields.Real(58, "NURBS Angular Tolerance", 1);
        fields.Integer(107, "Post Commands", 1);
        fields.Flag(116, "Suppressed", false);
        fields.Flag(141, "Split Toolpath by Holder Collision", true);
        fields.Integer(202, "Corner Control Fillet Flag", 0);
        fields.Integer(210, "Corner Control Slowdown Steps Number", 1);
        fields.Real(211, "Corner Control Previous Tool Diameter", 30 * unit);
        fields.Real(215, "Engage Auto Overlap", 0);
        fields.Real(216, "Engage Auto Arc Radius", 7 * unit);
        fields.Real(217, "Engage Auto Activation Range", 3 * unit);
        fields.Integer(218, "Engage Auto Ramp On Arc Flag", 1);
        fields.Real(219, "Engage Auto Ramp Angle", 15);
        fields.Real(224, "Engage Auto Min Ramp Length", 0);
        fields.Real(232, "Cutcom Distance", unit);
        fields.Integer(239, "Active Range Usage", 1);
        fields.Integer(247, "Engage Pre-Drilled Flag", 1);
        fields.Real(257, "Retract Clearance", 1.25 * unit);
        fields.Real(258, "Horizontal Clearance", 3 * unit);
        fields.Real(259, "Vertical Clearance", 3 * unit);
        fields.Integer(260, "Island Cleanup", 2);
        fields.Integer(285, "Material Side", 2);
        fields.Integer(302, "Region Cut Traverse Type", 1);
        fields.Integer(303, "Region Cut Order", 1);
        fields.Integer(307, "Region Display Flag", 0);
        fields.Integer(308, "Region Pause Flag", 0);
        fields.Real(317, "Cut Angle", 180);
        fields.Pair(323, "Stepover Variable Max/Min", 15 * unit, 15 * unit);
        fields.Real(326, "Uncut Area Overlap", 2 * unit);
        fields.Integer(329, "Undercut Handle Flag", 0);
        fields.Integer(332, "Check Geometry Followed Flag", 1);
        fields.Integer(337, "Boundary Approximation", 1);
        fields.Integer(351, "IPW Type", 0);
        fields.Real(392, "Trochoidal Path Width Percent", 60);
        fields.Integer(394, "Corner Loops", 0);
        fields.Integer(397, "Max Cut Traverse Specification Type", 1);
        fields.Real(399, "Max Cut Traverse Percent Tool Diameter", 200);
        fields.Real(453, "Tool Embedding Limit", 150);
        fields.Integer(1107, "Tool Adjust Register Toggle", 1);
        fields.Integer(1108, "Tool Cutcom Register Toggle", 1);
        fields.Integer(1159, "Tool Number Toggle", 1);
        fields.Integer(3042, "Region Effective Distance Usage", 1);
        fields.Integer(3052, "Predrill Effective Distance Usage", 1);
        fields.Real(5792, "Z Axis Smoothing Radius", 0);
        fields.Integer(6134, "Uncut Blank Safeshape", 1);
        fields.Integer(6150, "Pillar Control", 0);
        fields.Real(6151, "Minimum Curvature Radius", 10 * unit);
        fields.Integer(7200, "Feed Rate Optimize Status", 0);
        fields.Integer(7201, "Feed Rate Optimize Range", 0);
        fields.Real(7202, "Feed Rate Optimize Upper Limit Percent", 200);
        fields.Real(7203, "Feed Rate Optimize Lower Limit Percent", 50);
        fields.Real(7204, "Feed Rate Optimize Upper Limit Constant", 1000 * unit);
        fields.Real(7205, "Feed Rate Optimize Lower Limit Constant", unit);
        fields.Real(7206, "Feed Rate Optimize Interval Length", 10 * unit);
        fields.Integer(7207, "Feed Rate Optimize On Generate Status", 2);
        fields.Real(7208, "Feed Rate Optimize Stepover", 15 * unit);
        fields.Real(17000, "Conventional Stepover Percentage", 100);

        foreach (UdeSetType set in new UdeSetType[] { UdeSetType.UdeStartSet, UdeSetType.UdeEndSet })
        {
            int count; IntPtr[] events;
            uf.Param.AskUdes(operation.Tag, set, out count, out events);
            if (count < 0 || (count > 0 && (events == null || events.Length < count)))
                throw new InvalidOperationException("Не удалось прочитать события операции: " + set + ".");
            if (count == 0) continue;
            uf.Param.DeleteAllUdes(operation.Tag, set);
        }

        ParamClrplaneUsage usage;
        uf.Cam.AskClearPlaneUsage(operation.Tag, out usage);
        var expected = ParamClrplaneUsage.ParamClrplaneUsageAtOperationStartAndEnd;
        if (usage != expected || !fields.Overridden(221))
            uf.Cam.SetClearPlaneUsage(operation.Tag, expected);
    }

    private sealed class UfFields
    {
        private readonly UFParam api;
        private readonly Tag tag;
        internal UfFields(UFParam param, Tag operation) { api = param; tag = operation; }
        internal bool Overridden(int index)
        {
            UFParam.Status status; api.AskParamStatus(tag, index, out status);
            if (status == UFParam.Status.InvalidIndex) throw new InvalidOperationException("Недоступен параметр UF " + index + ".");
            return status == UFParam.Status.Overridden;
        }
        internal void FromParent(int index)
        {
            if (Overridden(index)) api.InheritValue(tag, index);
        }
        private void Field(int index, string name, Func<bool> matches, Action write)
        {
            try
            {
                if (Overridden(index) && matches()) return;
                write();
            }
            catch (Exception ex) { throw new InvalidOperationException(name + " (UF " + index + "): " + ex.Message, ex); }
        }
        internal void Integer(int index, string name, int expected)
        {
            Field(index, name, delegate { int actual; api.AskIntValue(tag, index, out actual); return actual == expected; },
                delegate { api.SetIntValue(tag, index, expected); });
        }
        internal void Flag(int index, string name, bool expected)
        {
            Field(index, name, delegate { bool actual; api.AskLogicalValue(tag, index, out actual); return actual == expected; },
                delegate { api.SetLogicalValue(tag, index, expected); });
        }
        internal void Real(int index, string name, double expected)
        {
            Field(index, name, delegate { double actual; api.AskDoubleValue(tag, index, out actual); return Close(actual, expected); },
                delegate { api.SetDoubleValue(tag, index, expected); });
        }
        internal void Pair(int index, string name, double first, double second)
        {
            Field(index, name, delegate { double[] actual = new double[2]; api.Ask2dValue(tag, index, actual);
                    return Close(actual[0], first) && Close(actual[1], second); },
                delegate { api.Set2dValue(tag, index, new double[] { first, second }); });
        }
    }
}

// BEGIN PORTABLE ENGRAVING ROUTING CORE
public static class EngravingRoutes
{
    private sealed class GapFitException : InvalidOperationException
    { internal GapFitException(string message) : base(message) { } }
    private sealed class Junction
    {
        internal P Point;
        internal double Radius, Limit;
        internal readonly List<int> Ports = new List<int>();
    }
    private sealed class Edge
    {
        internal List<B> Curves;
        internal int Start, End;
        internal bool Closed;
    }
    private sealed class Piece
    {
        internal P A, B;
        internal Piece(P a, P b) { A = a; B = b; }
    }
    public static EngravingCenterlines.Result Build(EngravingCenterlines.Result source, R region, double gap, double tolerance)
    {
        if (!(gap > tolerance * 4) || double.IsInfinity(gap)) throw new ArgumentException("The junction gap must exceed four fitting tolerances.");
        if (source.ConsolidatedFlanks)
        {
            try { return RouteWithGap(source, region, gap, tolerance); }
            catch (InvalidOperationException)
            {
                source = EngravingCenterlines.BuildCore(region, tolerance, true, true, false);
            }
        }
        if (source.MeasuredProfile)
        {
            try { return RouteWithGap(source, region, gap, tolerance); }
            catch (InvalidOperationException)
            {
                // A sound centerline can still be unsuitable for the requested junction gap.
                source = EngravingCenterlines.BuildCore(region, tolerance, false, true);
            }
        }
        if (source.LocalWallArcs)
        {
            try { return RouteWithGap(source,region,gap,tolerance); }
            catch (InvalidOperationException)
            {
                // Try the original geometry before rejecting a face on which a
                // wall model did not survive the requested junction clearance.
                source = EngravingCenterlines.BuildCore(region, tolerance, false, false);
            }
        }
        return RouteWithGap(source,region,gap,tolerance);
    }
    private static EngravingCenterlines.Result RouteWithGap(EngravingCenterlines.Result source, R region, double gap, double tolerance)
    {
        if (region.Loops.Count == 1) source = MergeSplitJunctions(source, region, tolerance);
        // Retry only a geometric gap-fit failure, always from the original curves. Never lose a stroke.
        // The minimum geometric gap is 0.004 mm, converted with the requested gap.
        double minimum = gap * 0.2, current = gap;
        while (true)
        {
            try { return ApplyWallOffsets(BuildAtGap(source, region, current, tolerance), region, tolerance, current); }
            catch (GapFitException ex)
            {
                if (current <= minimum * (1 + 1e-10))
                    throw new InvalidOperationException("Не удалось разделить узлы даже с минимальным зазором 0,004 мм. "
                        + ex.Message + " Выберите проблемный символ отдельно для проверки.");
                current = Math.Max(minimum, current * 0.5);
            }
        }
    }
    private sealed class BendCut
    {
        internal int Path;
        internal double At;
        internal bool OutAfter;
        internal EngravingCenterlines.OffsetSide Side;
    }
    // Projection onto a straight shaft is monotone between these extrema.
    // Splitting there finds every section crossing on native arcs and cubics.
    private static List<double> ProjectionKnots(B curve, P direction)
    {
        var t = new List<double> { 0, 1 };
        if (curve.Sweep != 0)
        {
            P r = curve.A - curve.Center;
            double angle = Math.Atan2(P.Cross(r, direction), P.Dot(r, direction));
            for (int k = -3; k <= 3; k++)
            {
                double x = (angle + k * Math.PI) / curve.Sweep;
                if (x > 0 && x < 1) t.Add(x);
            }
        }
        else if (!curve.Line)
        {
            double first = P.Dot(curve.B - curve.A, direction), middle = P.Dot(curve.C - curve.B, direction);
            double last = P.Dot(curve.D - curve.C, direction);
            double a = first - 2 * middle + last, b = middle - first;
            if (Math.Abs(a) <= 1e-14 * (Math.Abs(first) + Math.Abs(middle) + Math.Abs(last)))
            {
                if (b != 0) { double x = -first / (2 * b); if (x > 0 && x < 1) t.Add(x); }
            }
            else
            {
                double disc = b * b - a * first;
                if (disc > 0)
                {
                    double root = -b - (b >= 0 ? 1 : -1) * Math.Sqrt(disc);
                    double left = root / a, right = first / root;
                    if (left > 0 && left < 1) t.Add(left);
                    if (right > 0 && right < 1) t.Add(right);
                }
            }
        }
        t.Sort();
        return t;
    }
    private static bool FindBendCut(EngravingCenterlines.Result source, EngravingCenterlines.OffsetSide side, out BendCut cut)
    {
        cut = null;
        for (int p = 0; p < source.Curves.Count; p++)
            for (int i = 0; i < source.Curves[p].Count; i++)
            {
                B curve = source.Curves[p][i];
                var knots = ProjectionKnots(curve, side.Along);
                for (int j = 1; j < knots.Count; j++)
                {
                    double lo = knots[j - 1], hi = knots[j];
                    double start = P.Dot(curve.At(lo) - side.Section, side.Along);
                    double end = P.Dot(curve.At(hi) - side.Section, side.Along);
                    if ((start > 0 && end > 0) || (start < 0 && end < 0) || start == end) continue;
                    bool rising = end > start;
                    if (start == 0) hi = lo;
                    else if (end == 0) lo = hi;
                    else for (int k = 0; k < 45; k++)
                    {
                        double m = (lo + hi) * 0.5;
                        if ((P.Dot(curve.At(m) - side.Section, side.Along) < 0) == rising) lo = m; else hi = m;
                    }
                    double t = (lo + hi) * 0.5;
                    double separation = (curve.At(t) - side.Section).Length;
                    if (separation > 0.75 * side.Radius) continue;
                    if (separation > 0.18 * side.Radius) return false;
                    if (cut != null)
                    {
                        if (cut.Path == p && Math.Abs(cut.At - (i + t)) < 1e-8 && cut.OutAfter == rising) continue;
                        return false;
                    }
                    cut = new BendCut { Path = p, At = i + t, Side = side, OutAfter = rising };
                }
            }
        return true;
    }
    private static List<B> PathSection(List<B> path, double start, double end)
    {
        var result = new List<B>();
        for (int i = (int)start; i < end && i < path.Count; i++)
        {
            double lo = Math.Max(0, start - i), hi = Math.Min(1, end - i);
            if (hi - lo < 1e-10) continue;
            B span = path[i], unused;
            if (hi < 1) Split(span, hi, out span, out unused);
            if (lo > 0) Split(span, lo / hi, out unused, out span);
            result.Add(span);
        }
        return result;
    }
    private static bool InsideBend(List<B> curves, EngravingCenterlines.OffsetBend bend)
    {
        double r = Math.Max(bend.First.Radius, bend.Second.Radius);
        var pieces = new List<Piece>();
        foreach (B curve in curves) Flatten(curve, 0.02 * r, pieces, 0);
        var a = new EngravingCenterlines.Segment(bend.Vertex, bend.First.Section);
        var b = new EngravingCenterlines.Segment(bend.Vertex, bend.Second.Section);
        foreach (Piece piece in pieces)
        {
            double length = (piece.B - piece.A).Length;
            if (length > bend.First.Reach + bend.Second.Reach + 3 * r) return false;
            int count = Math.Max(1, (int)Math.Ceiling(length / (0.3 * r)));
            for (int i = 0; i <= count; i++)
            {
                P p = piece.A + (piece.B - piece.A) * ((double)i / count);
                if (Math.Min((p - EngravingCenterlines.Closest(a, p)).Length,
                    (p - EngravingCenterlines.Closest(b, p)).Length) > 1.3 * r) return false;
            }
        }
        return true;
    }
    private static List<B> ApproachCorner(List<B> path, BendCut cut, P vertex)
    {
        var side = cut.Side;
        var wing = cut.OutAfter ? Reverse(PathSection(path, cut.At, path.Count)) : PathSection(path, 0, cut.At);
        return EngravingCenterlines.ExtendOffset(wing, side, vertex);
    }

    private static bool AlreadySharp(EngravingCenterlines.Result source, EngravingCenterlines.OffsetBend bend, double tolerance)
    {
        if (source.Curves.Count != 1 || source.SeparatedJunctions != 0) return false;
        var curves = source.Curves[0];
        for (int i = 1; i < curves.Count; i++)
        {
            B a = curves[i - 1], b = curves[i];
            double r = Math.Min(bend.First.Radius, bend.Second.Radius);
            if (!a.Line || !b.Line || Math.Min((a.D - a.A).Length, (b.D - b.A).Length) < 0.65 * r
                || (b.A - bend.Vertex).Length > Math.Max(tolerance, 0.12 * r)) continue;
            P back = curves[i - 1].EndTangent() * -1, forward = curves[i].StartTangent();
            if ((P.Dot(back, bend.First.Along) > 0.995 && P.Dot(forward, bend.Second.Along) > 0.995)
                || (P.Dot(back, bend.Second.Along) > 0.995 && P.Dot(forward, bend.First.Along) > 0.995)) return true;
        }
        return false;
    }
    private static EngravingCenterlines.Result OffsetCorner(EngravingCenterlines.Result source,
        EngravingCenterlines.OffsetBend bend, R region, double tolerance, double flat)
    {
        if (AlreadySharp(source, bend, tolerance)) return source;
        BendCut a, b;
        if (!FindBendCut(source, bend.First, out a) || !FindBendCut(source, bend.Second, out b)) return source;
        if (a == null || b == null)
        {
            BendCut cut = a ?? b;
            if (cut == null || source.Curves.Count != 1 || source.SeparatedJunctions != 0) return source;
            var path = source.Curves[0];
            P tip = cut.OutAfter ? path[0].A : path[path.Count - 1].D;
            if ((tip - bend.Vertex).Length > 1.3 * Math.Max(bend.First.Radius, bend.Second.Radius)) return source;
            var interior = cut.OutAfter ? PathSection(path, 0, cut.At) : PathSection(path, cut.At, path.Count);
            if (!InsideBend(interior, bend)) return source;
            B cap = EngravingCenterlines.OffsetEnd(region, a == null ? bend.First : bend.Second, bend.Vertex, tolerance);
            if (cap == null) return source;
            List<B> wing = ApproachCorner(path, cut, bend.Vertex);
            if (wing == null) return source;
            wing.Add(cap);
            return CheckedBend(source, cut.OutAfter ? Reverse(wing) : wing, region, tolerance, flat);
        }
        if (a.OutAfter && !b.OutAfter) { BendCut swap = a; a = b; b = swap; }
        if (a.Path == b.Path && (a.OutAfter || !b.OutAfter || a.At >= b.At)) return source;
        for (int i = 0; i < source.Curves.Count; i++)
        {
            var path = source.Curves[i];
            List<B> interior;
            if (i == a.Path && i == b.Path) interior = PathSection(path, a.At, b.At);
            else if (i == a.Path || i == b.Path)
            {
                BendCut c = i == a.Path ? a : b;
                interior = c.OutAfter ? PathSection(path, 0, c.At) : PathSection(path, c.At, path.Count);
            }
            else interior = path;
            if (!InsideBend(interior, bend)) return source;
        }
        List<B> incoming = ApproachCorner(source.Curves[a.Path], a, bend.Vertex);
        List<B> outgoing = ApproachCorner(source.Curves[b.Path], b, bend.Vertex);
        if (incoming == null || outgoing == null) return source;
        incoming.AddRange(Reverse(outgoing));
        return CheckedBend(source, incoming, region, tolerance, flat);
    }
    private static EngravingCenterlines.Result CheckedBend(EngravingCenterlines.Result source, List<B> path, R region, double tolerance, double flat)
    {
        var trial = new EngravingCenterlines.Result { SamplingStep = source.SamplingStep, WidthEstimate = source.WidthEstimate,
            BoundarySamples = source.BoundarySamples, WallReconstruction = source.WallReconstruction, LocalWallArcs = source.LocalWallArcs,
            OffsetCorners = source.OffsetCorners + 1 };
        trial.AddPath(path, false);
        Validate(trial, region, tolerance, flat);
        return trial;
    }
    private static EngravingCenterlines.Result ApplyWallOffsets(EngravingCenterlines.Result source, R region, double tolerance, double gap)
    {
        if (region.Loops.Count != 1 || source.Circles.Count != 0 || source.Curves.Count == 0 || source.Curves.Count > 2
            || source.SeparatedJunctions > 1 || source.Strokes.Exists(delegate(EngravingCenterlines.Stroke s) { return s.Closed; })) return source;
        double flat = Math.Min(tolerance * 0.125, gap * 0.01);
        // Completed geometry is never edited in place. If an optional fit
        // cannot be measured or validated, retain the successful route.
        try
        {
            foreach (var bend in EngravingCenterlines.OffsetBends(region, tolerance))
                source = OffsetCorner(source, bend, region, tolerance, flat);
        }
        catch (InvalidOperationException) { return source; }
        catch (OverflowException) { return source; }
        return source;
    }
    private static EngravingCenterlines.Result BuildAtGap(EngravingCenterlines.Result source, R region, double gap, double tolerance)
    {
        double flat = Math.Min(tolerance * 0.125, gap * 0.01);
        if (source.Ellipse != null)
            return RouteTangentReturn(source, region, source.Curves[0][0], null, gap, tolerance, flat);
        if (source.Curves.Count == 1 && source.Curves[0].Count == 2)
        {
            B stem = source.Curves[0][0], circle = source.Curves[0][1];
            if (stem.Line && stem.D.Equals(circle.A) && Math.Abs(circle.Sweep) == 2*Math.PI
                && P.Dot(stem.StartTangent(), circle.StartTangent()) > 1-1e-10)
                return RouteTangentReturn(source, region, stem, circle, gap, tolerance, flat);
        }
        List<Junction> nodes = new List<Junction>(); List<Edge> edges = new List<Edge>();
        for (int i = 0; i < source.Curves.Count; i++)
        {
            List<B> path = source.Curves[i]; if (path.Count == 0) throw new InvalidOperationException("Пустая цепочка гравировки.");
            int a = Node(nodes, path[0].A, tolerance * 0.01), b = Node(nodes, path[path.Count - 1].D, tolerance * 0.01);
            nodes[a].Ports.Add(2 * i); nodes[b].Ports.Add(2 * i + 1);
            edges.Add(new Edge { Curves = path, Start = a, End = b, Closed = source.Strokes[i].Closed });
        }
        int[] pairs = new int[edges.Count * 2], parent = new int[edges.Count]; bool[] through = new bool[pairs.Length];
        for (int i = 0; i < pairs.Length; i++) pairs[i] = -1;
        for (int i = 0; i < parent.Length; i++) parent[i] = i;
        int junctions = 0;
        foreach (Junction node in nodes) if (node.Ports.Count > 2)
        {
            // Start with the clearance actually required by a perpendicular branch.
            // A blanket 1.5-gap radius consumes short arms even when the gap fits.
            // Oblique branches/elbows still grow below until their measured clearance fits.
            junctions++; node.Radius = gap + flat * 4; node.Limit = region.Distance(node.Point) * 0.85;
            if (node.Radius > node.Limit) throw new GapFitException("Зазор не помещается по ширине штриха.");
            PairPorts(node, edges, pairs, parent, region.Loops.Count > 1);
            // Retain one through-pair at the original node. Only the other arms need a gap from it.
            // At a symmetric plus both 90-degree elbows are rounded and separated as before.
            int keep = -1; double best = -0.5;
            foreach (int port in node.Ports) if (pairs[port] > port)
            {
                double score = P.Dot(Direction(edges, port), Direction(edges, pairs[port]));
                if (score < best) { best = score; keep = port; }
            }
            if (keep >= 0) { through[keep] = true; through[pairs[keep]] = true; }
        }
        List<List<B>> trimmed = null; Dictionary<int, B> links = null;
        for (int attempt = 0; attempt < 10; attempt++)
        {
            trimmed = new List<List<B>>();
            for (int i = 0; i < edges.Count; i++)
            {
                Edge edge = edges[i];
                List<B> path = new List<B>(edge.Curves);
                if (nodes[edge.Start].Ports.Count > 2 && !through[2 * i]) path = TrimStart(path, nodes[edge.Start].Point, nodes[edge.Start].Radius, flat);
                if (nodes[edge.End].Ports.Count > 2 && !through[2 * i + 1]) path = Reverse(TrimStart(Reverse(path), nodes[edge.End].Point, nodes[edge.End].Radius, flat));
                trimmed.Add(path);
            }
            links = new Dictionary<int, B>();
            foreach (Junction node in nodes) if (node.Ports.Count > 2)
                foreach (int port in node.Ports) if (pairs[port] > port)
                {
                    SharpSeparateElbow(node, port, pairs[port], trimmed, through, region, flat);
                    P a = EndPoint(trimmed, port), b = EndPoint(trimmed, pairs[port]);
                    B connector = Join(a, node.Point, b, tolerance);
                    links.Add(port, connector); links.Add(pairs[port], Reverse(connector));
                }
            bool valid = true;
            foreach (Junction node in nodes) if (node.Ports.Count > 2 && !Separated(node, trimmed, pairs, links, gap, flat))
            {
                // Keep all nine earlier search radii after trying the smaller first
                // cut, so tight-angle junctions do not lose their previous reach.
                valid = false; node.Radius = Math.Max(gap * 1.5, node.Radius * 1.4);
                if (node.Radius > node.Limit) throw new GapFitException("Разделение узла выходит за ширину штриха.");
            }
            if (valid) break;
            if (attempt == 9) throw new GapFitException("Не удалось разделить узел без касаний.");
        }
        var result = new EngravingCenterlines.Result { WidthEstimate = source.WidthEstimate, SamplingStep = source.SamplingStep,
            OffsetCorners = source.OffsetCorners, LocalWallArcs = source.LocalWallArcs, BoundarySamples = source.BoundarySamples, SeparatedJunctions = junctions, JunctionGap = junctions > 0 ? gap : 0,
            WallReconstruction = source.WallReconstruction };
        result.Circles.AddRange(source.Circles); bool[] used = new bool[edges.Count];
        for (int port = 0; port < pairs.Length; port++) if (pairs[port] < 0 && !used[port / 2])
            Walk(port, edges, trimmed, pairs, links, used, result, tolerance);
        for (int i = 0; i < edges.Count; i++) if (!used[i])
            throw new InvalidOperationException("Соединение ветвей создало неожиданный замкнутый маршрут.");
        Validate(result, region, tolerance, flat);
        return result;
    }
    private static EngravingCenterlines.Result RouteTangentReturn(EngravingCenterlines.Result source, R region,
        B stem, B circle, double gap, double tolerance, double flat)
    {
        P towardsTip = (stem.A-stem.D).Unit();
        P radial = source.Ellipse == null ? circle.A-circle.Center : source.Ellipse.Cosine;
        double height = Math.Abs(P.Cross(towardsTip,radial)), clearance = gap+4*flat;
        // The sine coefficient is parallel to the tangent. Thus the true perpendicular
        // clearance is height*(1-cos(angle)), also for a rotated or sheared ellipse.
        if (clearance >= height || clearance > region.Distance(stem.D)*0.85)
            throw new GapFitException("Недостаточно места для зазора у касательного возврата.");
        double omit = 2*Math.Asin(Math.Sqrt(clearance/(2*height))), sweep = 2*Math.PI-omit;
        var path = source.Ellipse == null ? new List<B> { stem, B.Circular(circle.Center,circle.A,Math.Sign(circle.Sweep)*sweep) }
            : source.Ellipse.Path(stem,sweep,flat);
        double projection = P.Dot(path[path.Count-1].D-stem.D,towardsTip);
        if (projection <= 0 || projection >= (stem.A-stem.D).Length)
            throw new GapFitException("Конец возврата выходит за длину прямого штриха.");
        var result = new EngravingCenterlines.Result { WidthEstimate = source.WidthEstimate, SamplingStep = source.SamplingStep,
            WallReconstruction = true, CircularReturn = source.Ellipse == null, SeparatedJunctions = 1, JunctionGap = gap };
        result.AddPath(path, false);
        Validate(result, region, tolerance, flat);
        return result;
    }
    private static int Node(List<Junction> nodes, P point, double tolerance)
    {
        for (int i = 0; i < nodes.Count; i++) if ((nodes[i].Point - point).Length <= tolerance) return i;
        nodes.Add(new Junction { Point = point }); return nodes.Count - 1;
    }
    private sealed class Guide
    {
        internal int Port, Index;
        internal List<B> Path;
        internal B Line;
    }
    private static EngravingCenterlines.Result MergeSplitJunctions(EngravingCenterlines.Result source, R region, double tolerance)
    {
        // A K-shaped junction has two medial T nodes. Reconstruct one junction only if
        // four straight guides prove a through-stem and two arms on the same side of it.
        for (int pass = 0; pass < source.Curves.Count; pass++)
        {
            var nodes = new List<Junction>(); var edges = new List<Edge>();
            for (int i = 0; i < source.Curves.Count; i++)
            {
                var path = source.Curves[i]; int a = Node(nodes, path[0].A, tolerance * 0.01), b = Node(nodes, path[path.Count - 1].D, tolerance * 0.01);
                nodes[a].Ports.Add(2 * i); nodes[b].Ports.Add(2 * i + 1); edges.Add(new Edge { Curves = path, Start = a, End = b });
            }
            bool merged = false;
            for (int bridge = 0; bridge < edges.Count && !merged; bridge++)
            {
                Edge edge = edges[bridge]; Junction a = nodes[edge.Start], b = nodes[edge.End];
                if (edge.Start == edge.End || a.Ports.Count < 3 || b.Ports.Count < 3) continue;
                double width = region.Distance(a.Point) + region.Distance(b.Point);
                if ((a.Point - b.Point).Length > width * 1.5) continue;
                var bridgePieces = new List<Piece>();
                foreach (B c in edge.Curves) Flatten(c, tolerance * 0.125, bridgePieces, 0);
                P middle = (a.Point + b.Point) * 0.5; bool local = true;
                foreach (Piece piece in bridgePieces)
                    if ((piece.A - middle).Length > width || (piece.B - middle).Length > width) local = false;
                if (!local) continue;
                var ports = new List<int>(a.Ports); ports.AddRange(b.Ports); var guides = new List<Guide>(); bool valid = true;
                foreach (int port in ports) if (port / 2 != bridge)
                {
                    var path = port % 2 == 0 ? edges[port / 2].Curves : Reverse(edges[port / 2].Curves);
                    int best = -1; double longest = width * 0.25, before = 0;
                    for (int i = 0; i < path.Count; i++)
                    {
                        B c = path[i]; if (before > width * 2) break; double size = (c.D - c.A).Length;
                        if (c.Line && size > longest) { best = i; longest = size; }
                        before += size;
                    }
                    if (best < 0) { valid = false; break; }
                    guides.Add(new Guide { Port = port, Index = best, Path = path, Line = path[best] });
                }
                if (!valid || guides.Count != 4) continue;
                P center = new P(); bool found = false;
                double concurrence = Math.Max(tolerance * 0.25, width * 0.04);
                for (int i = 0; i < guides.Count && !found; i++) for (int j = i + 1; j < guides.Count && !found; j++)
                {
                    B x = guides[i].Line, y = guides[j].Line;
                    if (P.Dot((x.D - x.A).Unit(), (y.D - y.A).Unit()) > -0.995) continue;
                    P stem = (y.D - x.D).Unit();
                    if (Math.Abs(P.Cross(stem, x.A - x.D)) > concurrence
                        || Math.Abs(P.Cross(stem, y.A - x.D)) > concurrence) continue;
                    int k = -1, m = -1;
                    for (int n = 0; n < guides.Count; n++) if (n != i && n != j) { if (k < 0) k = n; else m = n; }
                    B armA = guides[k].Line, armB = guides[m].Line;
                    if (P.Cross(stem, armA.D - x.D) * P.Cross(stem, armB.D - x.D) <= 0) continue;
                    P u = (armA.D - armA.A).Unit(), v = (armB.D - armB.A).Unit(); double cross = P.Cross(u, v);
                    if (Math.Abs(cross) < 0.2) continue;
                    P apex = armA.A + u * (P.Cross(armB.A - armA.A, v) / cross);
                    center = x.D + stem * P.Dot(apex - x.D, stem);
                    if ((apex - center).Length > concurrence) continue;
                    found = true;
                }
                if (!found || (center - a.Point).Length > width * 1.25 || (center - b.Point).Length > width * 1.25 || !region.Inside(center)) continue;
                foreach (Guide guide in guides)
                {
                    P d = (guide.Line.D - guide.Line.A).Unit();
                    if (Math.Abs(P.Cross(d, center - guide.Line.A)) > concurrence || !region.SegmentInside(center, guide.Line.D, tolerance)) valid = false;
                }
                if (!valid) continue;
                var replacements = new Dictionary<int, List<B>>();
                foreach (Guide guide in guides)
                {
                    if (replacements.ContainsKey(guide.Port / 2)) { valid = false; break; }
                    var path = new List<B> { new B { A = center, D = guide.Line.D, Line = true } };
                    for (int i = guide.Index + 1; i < guide.Path.Count; i++) path.Add(guide.Path[i]);
                    replacements.Add(guide.Port / 2, guide.Port % 2 == 0 ? path : Reverse(path));
                }
                if (!valid) continue;
                var next = new EngravingCenterlines.Result { WidthEstimate = source.WidthEstimate, SamplingStep = source.SamplingStep,
                    BoundarySamples = source.BoundarySamples, LocalWallArcs = source.LocalWallArcs, WallReconstruction = source.WallReconstruction };
                next.Circles.AddRange(source.Circles);
                for (int i = 0; i < source.Curves.Count; i++) if (i != bridge)
                {
                    List<B> path; if (!replacements.TryGetValue(i, out path)) path = source.Curves[i];
                    next.Curves.Add(path); next.Strokes.Add(source.Strokes[i]);
                }
                source = next; merged = true;
            }
            if (!merged) break;
        }
        return source;
    }
    private static int Root(int[] p, int i) { while (p[i] != i) { p[i] = p[p[i]]; i = p[i]; } return i; }
    private static void SharpSeparateElbow(Junction node, int a, int b, List<List<B>> paths,
        bool[] through, R region, double flat)
    {
        // K-like junction: a continuous straight stem and two straight arms on one side.
        // Give the two arms ONE sharp vertex clear of the stem, retaining their terminal ends.
        // Curved branches and the two-elbow layout of a plus retain their own construction.
        if (through[a] || through[b]) return;
        int stem = -1; foreach (int port in node.Ports) if (through[port]) { stem = port; break; }
        if (stem < 0) return;
        List<B> stemPath = paths[stem / 2];
        if (!(stem % 2 == 0 ? stemPath[0] : stemPath[stemPath.Count - 1]).Line) return;
        List<B> pa = paths[a / 2], pb = paths[b / 2];
        int ia = a % 2 == 0 ? 0 : pa.Count - 1, ib = b % 2 == 0 ? 0 : pb.Count - 1;
        B ca = pa[ia], cb = pb[ib]; if (!ca.Line || !cb.Line) return;
        P farA = a % 2 == 0 ? ca.D : ca.A, farB = b % 2 == 0 ? cb.D : cb.A;
        P u = (farA - node.Point).Unit(), v = (farB - node.Point).Unit();
        if (Math.Abs(P.Cross(u, v)) < 0.15) return;
        P bisector = (u + v).Unit(), apex = node.Point + bisector * node.Radius;
        if ((farA - node.Point).Length <= node.Radius * 2 || (farB - node.Point).Length <= node.Radius * 2
            || !region.SegmentInside(apex, farA, flat) || !region.SegmentInside(apex, farB, flat))
            throw new GapFitException("Недостаточно места для углового соединения двух прямых штрихов.");
        // Do not mutate source Bezier instances: gap retries start with the original geometry.
        pa[ia] = new B { A = a % 2 == 0 ? apex : farA, D = a % 2 == 0 ? farA : apex, Line = true };
        pb[ib] = new B { A = b % 2 == 0 ? apex : farB, D = b % 2 == 0 ? farB : apex, Line = true };
    }
    private static P Direction(List<Edge> edges, int port)
    {
        List<B> p = edges[port / 2].Curves; B b = port % 2 == 0 ? p[0] : Reverse(p[p.Count - 1]);
        return b.StartTangent();
    }
    private static void PairPorts(Junction node, List<Edge> edges, int[] pairs, int[] parent, bool hasHoles)
    {
        List<int> available = new List<int>(node.Ports);
        available.Sort(delegate(int a, int b) { P x = Direction(edges, a), y = Direction(edges, b); return Math.Atan2(x.Y, x.X).CompareTo(Math.Atan2(y.Y, y.X)); });
        // Without a loop, adjacent angular pairs give non-crossing elbows (+) or a stem and V (K).
        // At loops, retain one through-stroke and leave the other arms short, opening P/4/Phi junctions.
        while (available.Count >= 2)
        {
            int bestA = -1, bestB = -1; double cost = double.MaxValue, support = -1;
            for (int i = 0; i < available.Count; i++) for (int j = i + 1; j < available.Count; j++)
            {
                if (!hasHoles && available.Count > 3 && j != i + 1 && !(i == 0 && j == available.Count - 1)) continue;
                int a = available[i], b = available[j]; if (Root(parent, a / 2) == Root(parent, b / 2)) continue;
                double score = 1 + P.Dot(Direction(edges, a), Direction(edges, b));
                double length = StraightReach(edges, a) + StraightReach(edges, b);
                if (score < cost - 1e-8 || (Math.Abs(score - cost) <= 1e-8 && length > support))
                { cost = score; support = length; bestA = a; bestB = b; }
            }
            if (bestA < 0) break;
            pairs[bestA] = bestB; pairs[bestB] = bestA; parent[Root(parent, bestA / 2)] = Root(parent, bestB / 2);
            available.Remove(bestA); available.Remove(bestB);
            if (hasHoles || node.Ports.Count == 3) break;
        }
    }
    private static double StraightReach(List<Edge> edges, int port)
    {
        List<B> path = port % 2 == 0 ? edges[port / 2].Curves : Reverse(edges[port / 2].Curves);
        P direction = Direction(edges, port); double length = 0;
        foreach (B curve in path)
        {
            if (!curve.Line || P.Dot((curve.D - curve.A).Unit(), direction) < 1 - 1e-8) break;
            length += (curve.D - curve.A).Length;
        }
        return length;
    }
    private static P EndPoint(List<List<B>> paths, int port)
    { List<B> p = paths[port / 2]; return port % 2 == 0 ? p[0].A : p[p.Count - 1].D; }
    private static B Reverse(B b)
    {
        return b.Reversed();
    }
    private static List<B> Reverse(List<B> path)
    { var result = new List<B>(); for (int i = path.Count - 1; i >= 0; i--) result.Add(Reverse(path[i])); return result; }
    private static void Split(B b, double t, out B left, out B right)
    {
        if (b.Sweep != 0)
        {
            left = B.Circular(b.Center, b.A, b.Sweep*t);
            right = B.Circular(b.Center, left.D, b.Sweep*(1-t)); right.D = b.D;
            return;
        }
        if (b.Line) { P m = b.At(t); left = new B { A = b.A, D = m, Line = true }; right = new B { A = m, D = b.D, Line = true }; return; }
        P ab = b.A * (1 - t) + b.B * t, bc = b.B * (1 - t) + b.C * t, cd = b.C * (1 - t) + b.D * t;
        P abc = ab * (1 - t) + bc * t, bcd = bc * (1 - t) + cd * t, middle = abc * (1 - t) + bcd * t;
        left = new B { A = b.A, B = ab, C = abc, D = middle }; right = new B { A = middle, B = bcd, C = cd, D = b.D };
    }
    private static List<B> TrimStart(List<B> path, P center, double radius, double flat)
    {
        for (int i = 0; i < path.Count; i++)
        {
            B b = path[i]; double previous = 0;
            // Control-polygon length bounds the number of probes even for a looping cubic.
            double length = b.Line ? (b.D - b.A).Length : (b.B - b.A).Length + (b.C - b.B).Length + (b.D - b.C).Length;
            if (b.Sweep != 0) length = Math.Abs(b.Sweep)*(b.A-b.Center).Length;
            int count = Math.Max(8, (int)Math.Ceiling(length / Math.Max(radius * 0.2, flat)));
            if (count > 100000) throw new InvalidOperationException("Слишком длинный сегмент для разделения узла.");
            for (int k = 1; k <= count; k++)
            {
                double t = (double)k / count;
                if ((b.At(t) - center).Length >= radius)
                {
                    double low = previous, high = t;
                    for (int n = 0; n < 45; n++) { double m = (low + high) * 0.5; if ((b.At(m) - center).Length < radius) low = m; else high = m; }
                    B left, right; Split(b, high, out left, out right); var result = new List<B>();
                    if ((right.D - right.A).Length > flat * 0.001 || !right.Line) result.Add(right);
                    for (int j = i + 1; j < path.Count; j++) result.Add(path[j]);
                    if (result.Count == 0) break; return result;
                }
                previous = t;
            }
        }
        throw new GapFitException("Недостаточно длины короткой ветви для разделения.");
    }
    private static B Join(P a, P center, P b, double tolerance)
    {
        if ((a - b).Length < tolerance * 0.001) return new B { A = a, D = b, Line = true };
        var chord = new EngravingCenterlines.Segment(a, b);
        if ((center - EngravingCenterlines.Closest(chord, center)).Length < tolerance * 0.001)
            return new B { A = a, D = b, Line = true };
        return new B { A = a, B = a + (center - a) * (2.0 / 3), C = b + (center - b) * (2.0 / 3), D = b };
    }
    private static List<Piece> Nearby(List<List<B>> paths, int port, Junction node, double flat)
    {
        var result = new List<Piece>(); List<B> curves = port % 2 == 0 ? paths[port / 2] : Reverse(paths[port / 2]);
        foreach (B b in curves)
        {
            var pieces = new List<Piece>(); Flatten(b, flat, pieces, 0);
            foreach (Piece piece in pieces) { result.Add(piece); if ((piece.B - node.Point).Length >= node.Radius * 2.5) return result; }
        }
        return result;
    }
    private static bool Separated(Junction node, List<List<B>> paths, int[] pairs, Dictionary<int, B> links, double gap, double flat)
    {
        var groups = new List<List<Piece>>(); var seen = new HashSet<int>();
        foreach (int port in node.Ports) if (seen.Add(port))
        {
            List<Piece> pieces = Nearby(paths, port, node, flat);
            if (pairs[port] >= 0) { seen.Add(pairs[port]); pieces.AddRange(Nearby(paths, pairs[port], node, flat)); Flatten(links[port], flat, pieces, 0); }
            groups.Add(pieces);
        }
        for (int i = 0; i < groups.Count; i++) for (int j = i + 1; j < groups.Count; j++)
            foreach (Piece a in groups[i]) foreach (Piece b in groups[j]) if (Distance(a, b) < gap + flat * 2) return false;
        return true;
    }
    private static void Walk(int firstPort, List<Edge> edges, List<List<B>> paths, int[] pairs, Dictionary<int, B> links,
        bool[] used, EngravingCenterlines.Result result, double tolerance)
    {
        var curves = new List<B>(); int port = firstPort, count = 0; bool closed = false;
        while (true)
        {
            int edge = port / 2; if (used[edge]) throw new InvalidOperationException("Повторный проход по штриху гравировки.");
            used[edge] = true; count++; curves.AddRange(port % 2 == 0 ? paths[edge] : Reverse(paths[edge]));
            int exitPort = port ^ 1;
            if (pairs[exitPort] < 0) { closed = count == 1 && edges[edge].Closed && pairs[port] < 0 && (curves[0].A - curves[curves.Count - 1].D).Length < 1e-12; break; }
            B link = links[exitPort]; if (!link.Line || (link.D - link.A).Length > 1e-12) curves.Add(link);
            port = pairs[exitPort];
        }
        // A through-stroke remains one geometric line, regardless of its medial graph nodes.
        for (int i = curves.Count - 1; i > 0; i--)
        {
            B a = curves[i - 1], b = curves[i]; P direction = b.D - a.A;
            var chord = new EngravingCenterlines.Segment(a.A, b.D);
            double t = P.Dot(a.D - a.A, direction), length2 = P.Dot(direction, direction);
            if (a.Line && b.Line && t > 0 && t < length2
                && (a.D - EngravingCenterlines.Closest(chord, a.D)).Length <= tolerance * 0.01
                && (b.A - EngravingCenterlines.Closest(chord, b.A)).Length <= tolerance * 0.01)
            { curves[i - 1] = new B { A = a.A, D = b.D, Line = true }; curves.RemoveAt(i); }
        }
        result.AddPath(curves, closed);
    }
    private static void Flatten(B b, double tolerance, List<Piece> output, int depth)
    {
        if (b.Sweep != 0)
        {
            double radius = (b.A - b.Center).Length;
            double angle = 4*Math.Asin(Math.Sqrt(Math.Min(1,tolerance/(2*radius))));
            int count = checked((int)Math.Ceiling(Math.Abs(b.Sweep)/Math.Min(Math.PI/2,angle)));
            if (count > 100000) throw new InvalidOperationException("Слишком длинная дуга для проверки гравировки.");
            P last = b.A;
            for (int i = 1; i <= count; i++) { P p = b.At((double)i/count); output.Add(new Piece(last,p)); last = p; }
            return;
        }
        var chord = new EngravingCenterlines.Segment(b.A, b.D);
        double error = b.Line ? 0 : Math.Max((b.B - EngravingCenterlines.Closest(chord, b.B)).Length, (b.C - EngravingCenterlines.Closest(chord, b.C)).Length);
        if (error <= tolerance) { if ((b.D - b.A).Length > tolerance * 0.00001) output.Add(new Piece(b.A, b.D)); return; }
        if (depth >= 24) throw new InvalidOperationException("Не удалось проверить пересечения кривых.");
        B left, right; Split(b, 0.5, out left, out right); Flatten(left, tolerance, output, depth + 1); Flatten(right, tolerance, output, depth + 1);
    }
    private static double Distance(Piece a, Piece b)
    {
        P u = a.B - a.A, v = b.B - b.A; double denominator = P.Cross(u, v);
        // Nearly parallel segments have a noisy determinant. Do not turn rounding error into
        // a fictitious intersection; their endpoint-to-segment distance is stable in this case.
        if (Math.Abs(denominator) > Math.Max(1e-30, u.Length * v.Length * 1e-12))
        {
            double t = P.Cross(b.A - a.A, v) / denominator, s = P.Cross(b.A - a.A, u) / denominator;
            if (t >= 0 && t <= 1 && s >= 0 && s <= 1) return 0;
        }
        var x = new EngravingCenterlines.Segment(a.A, a.B); var y = new EngravingCenterlines.Segment(b.A, b.B);
        return Math.Min(Math.Min((a.A - EngravingCenterlines.Closest(y, a.A)).Length, (a.B - EngravingCenterlines.Closest(y, a.B)).Length),
            Math.Min((b.A - EngravingCenterlines.Closest(x, b.A)).Length, (b.B - EngravingCenterlines.Closest(x, b.B)).Length));
    }
    public static void Validate(EngravingCenterlines.Result result, R region, double tolerance, double flat)
    {
        var paths = new List<List<Piece>>();
        foreach (List<B> curves in result.Curves)
        {
            var pieces = new List<Piece>();
            for (int i = 0; i < curves.Count; i++)
            {
                if (i > 0 && (curves[i - 1].D - curves[i].A).Length > tolerance * 0.001) throw new InvalidOperationException("Разрыв внутри цепочки гравировки.");
                Flatten(curves[i], flat, pieces, 0);
            }
            foreach (Piece p in pieces) if (!region.SegmentInside(p.A, p.B, flat)) throw new InvalidOperationException("Разделённая ось вышла за границу буквы.");
            paths.Add(pieces);
        }
        for (int i = 0; i < paths.Count; i++)
        {
            List<Piece> p = paths[i];
            for (int a = 0; a < p.Count; a++) for (int b = a + 2; b < p.Count; b++)
            {
                if (result.Strokes[i].Closed && a == 0 && b == p.Count - 1) continue;
                if (Distance(p[a], p[b]) < flat * 0.01) throw new InvalidOperationException("Самопересечение цепочки гравировки.");
            }
            for (int j = i + 1; j < paths.Count; j++) foreach (Piece a in p) foreach (Piece b in paths[j])
                if (Distance(a, b) < tolerance + flat * 2) throw new InvalidOperationException("Цепочки гравировки пересекаются или касаются друг друга.");
        }
    }
}
// END PORTABLE ENGRAVING ROUTING CORE

// BEGIN ENGRAVING CAM BOUNDARY ADAPTER
public static class EngravingCamBoundary
{
    // BoundaryMemberSetPlanarMill uses its own integer convention: 0 = On.
    // This is also the setting used by the recorded journal in PlanarCHIK.cs; UF uses a different enum.
    private const int MemberOn = 0;
    public static BoundarySetPlanarMill Append(BoundaryPlanarMill target, NXObject[] curves, Point3d start, Matrix3x3 matrix, Plane plane, bool geometricLoop)
    {
        if (curves == null || curves.Length == 0) throw new ArgumentException("Invalid engraving boundary.");
        BoundarySet.BoundaryTypes type = geometricLoop ? BoundarySet.BoundaryTypes.Closed : BoundarySet.BoundaryTypes.Open;
        BoundarySetPlanarMill set = target.CreateBoundarySetPlanarMill();
        set.PlaneType = BoundarySet.PlaneTypes.UserDefined; set.Plane = plane;
        set.BoundaryType = type; set.ToolPosition = BoundarySet.ToolPositionTypes.On;
        set.ToolSide = BoundarySet.ToolSideTypes.InsideOrLeft;
        BoundaryPlanarMill.ToolPositionTypes initial = target.InitialToolPosition;
        try { target.InitialToolPosition = BoundaryPlanarMill.ToolPositionTypes.On; set.AppendCurves(curves, start, matrix); }
        finally { target.InitialToolPosition = initial; }
        // AppendCurves can infer defaults. Apply the engraving settings after the members exist.
        set.BoundaryType = type; set.ToolPosition = BoundarySet.ToolPositionTypes.On;
        set.CustomStock = true; set.Stock = 0; set.CustomTolerance = false;
        foreach (BoundaryMemberSet item in set.BoundaryMemberList.GetContents())
        {
            BoundaryMemberSetPlanarMill member = item as BoundaryMemberSetPlanarMill;
            if (member == null) throw new InvalidOperationException("NX создал неподдерживаемый элемент границы.");
            member.ToolPosition = MemberOn; member.CustomStock = true; member.Stock = 0;
            member.CustomTolerance = false;
        }
        target.BoundaryList.Append(set); return set;
    }
    public static Tag[] Tags(BoundarySetPlanarMill set, bool allowMissing = false)
    {
        BoundaryMemberSet[] members = set.BoundaryMemberList.GetContents(); Tag[] tags = new Tag[members.Length];
        for (int i = 0; i < tags.Length; i++)
        {
            if (members[i] == null || members[i].Geometry == null)
            {
                if (!allowMissing) throw new InvalidOperationException("NX добавил элемент границы без исходной кривой.");
                tags[i] = Tag.Null;
            }
            else tags[i] = members[i].Geometry.Tag;
        }
        return tags;
    }
    public static void Verify(BoundarySetPlanarMill set, bool geometricLoop)
    {
        // Require an exact match both before Commit and when the saved builder is reopened.
        // Closed curves must be Closed boundaries; separated/open strokes must remain Open.
        BoundarySet.BoundaryTypes expected = geometricLoop ? BoundarySet.BoundaryTypes.Closed : BoundarySet.BoundaryTypes.Open;
        if (set.BoundaryType != expected)
            throw new InvalidOperationException("NX не сохранил тип границы гравировки: требуется " + expected
                + ", получен " + set.BoundaryType + ".");
        CheckStock(set.CustomStock, set.Stock);
        BoundaryMemberSet[] members = set.BoundaryMemberList.GetContents();
        if (members.Length == 0) throw new InvalidOperationException("NX сохранил пустую границу гравировки.");
        foreach (BoundaryMemberSet item in members)
        {
            BoundaryMemberSetPlanarMill member = item as BoundaryMemberSetPlanarMill;
            if (member == null || member.ToolPosition != MemberOn)
                throw new InvalidOperationException("NX не сохранил Tool Position = On у элемента границы.");
            CheckStock(member.CustomStock, member.Stock);
        }
    }
    private static void CheckStock(bool customStock, double stock)
    {
        if (!customStock || double.IsNaN(stock) || Math.Abs(stock) > 1e-12) throw new InvalidOperationException("NX не сохранил нулевой припуск границы гравировки.");
    }
}
// END ENGRAVING CAM BOUNDARY ADAPTER


// BEGIN PORTABLE CURVE CHAIN CORE
public static class PlanarCurveChains
{
    public struct V
    {
        public double X, Y, Z;
        public V(double x, double y, double z) { X = x; Y = y; Z = z; }
        public bool Finite { get { return !(double.IsNaN(X) || double.IsNaN(Y) || double.IsNaN(Z) || double.IsInfinity(X) || double.IsInfinity(Y) || double.IsInfinity(Z)); } }
        public double Length { get { return Math.Sqrt(Dot(this, this)); } }
        public static V operator -(V a, V b) { return new V(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static V operator *(V a, double b) { return new V(a.X * b, a.Y * b, a.Z * b); }
        public static double Dot(V a, V b) { return a.X * b.X + a.Y * b.Y + a.Z * b.Z; }
        public static V Cross(V a, V b) { return new V(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X); }
        public V Unit() { double length = Length; if (length <= 1e-30) throw new InvalidOperationException("Не удалось определить плоскость кривых."); return this * (1 / length); }
    }
    public struct Ends { public V A, B; public Ends(V a, V b) { A = a; B = b; } }
    public sealed class Chain
    {
        public readonly List<int> Items = new List<int>();
        public readonly List<bool> Reversed = new List<bool>();
        public bool Closed;
    }
    public sealed class Frame { public V Origin, X, Y, Z; }
    private sealed class Node { public readonly List<V> Points = new List<V>(); public readonly List<int> Edges = new List<int>(); }
    private struct Cell : IEquatable<Cell>
    {
        public long X, Y, Z;
        public Cell(long x, long y, long z) { X = x; Y = y; Z = z; }
        public bool Equals(Cell o) { return X == o.X && Y == o.Y && Z == o.Z; }
        public override bool Equals(object o) { return o is Cell && Equals((Cell)o); }
        public override int GetHashCode() { unchecked { return X.GetHashCode() * 73856093 ^ Y.GetHashCode() * 19349663 ^ Z.GetHashCode() * 83492791; } }
    }
    public static Frame FindPlane(List<V> points, V preferredNormal, double tolerance)
    {
        if (points.Count < 2) throw new InvalidOperationException("Недостаточно точек для определения плоскости.");
        V origin = points[0], x = new V(); double longest = 0;
        foreach (V point in points)
        {
            if (!point.Finite) throw new InvalidOperationException("Некорректные координаты кривой.");
            V delta = point - origin; if (delta.Length > longest) { longest = delta.Length; x = delta; }
        }
        if (longest <= tolerance) throw new InvalidOperationException("Выбрана геометрия нулевого размера.");
        x = x.Unit(); V z = new V(); double widest = 0;
        foreach (V point in points) { V cross = V.Cross(x, point - origin); if (cross.Length > widest) { widest = cross.Length; z = cross; } }
        if (widest <= tolerance)
        {
            z = preferredNormal - x * V.Dot(preferredNormal, x);
            if (z.Length <= 1e-8) z = V.Cross(x, Math.Abs(x.X) < 0.8 ? new V(1, 0, 0) : new V(0, 1, 0));
        }
        z = z.Unit(); if (V.Dot(z, preferredNormal) < 0) z = z * -1;
        foreach (V point in points) if (Math.Abs(V.Dot(point - origin, z)) > tolerance)
            throw new InvalidOperationException("Кривые должны лежать в одной плоскости. Выберите одну плоскую надпись или эскиз.");
        return new Frame { Origin = origin, X = x, Y = V.Cross(z, x).Unit(), Z = z };
    }
    public static List<Chain> Build(List<Ends> curves, double tolerance)
    {
        if (!(tolerance > 0) || double.IsInfinity(tolerance)) throw new ArgumentException("tolerance");
        List<Node> nodes = new List<Node>(); Dictionary<Cell, List<int>> grid = new Dictionary<Cell, List<int>>();
        int[] a = new int[curves.Count], b = new int[curves.Count]; bool[] used = new bool[curves.Count];
        for (int i = 0; i < curves.Count; i++)
        {
            a[i] = FindNode(nodes, grid, curves[i].A, tolerance); b[i] = FindNode(nodes, grid, curves[i].B, tolerance);
            nodes[a[i]].Edges.Add(i); nodes[b[i]].Edges.Add(i);
        }
        List<Chain> result = new List<Chain>();
        for (int i = 0; i < nodes.Count; i++) if (nodes[i].Edges.Count != 2)
            foreach (int edge in nodes[i].Edges) if (!used[edge]) result.Add(Walk(nodes, a, b, used, i, edge));
        for (int i = 0; i < curves.Count; i++) if (!used[i]) result.Add(Walk(nodes, a, b, used, a[i], i));
        return result;
    }
    private static int FindNode(List<Node> nodes, Dictionary<Cell, List<int>> grid, V point, double tolerance)
    {
        if (!point.Finite) throw new ArgumentException("Non-finite curve endpoint");
        Cell cell = new Cell(checked((long)Math.Floor(point.X / tolerance)), checked((long)Math.Floor(point.Y / tolerance)), checked((long)Math.Floor(point.Z / tolerance)));
        for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++)
        {
            List<int> bucket;
            if (!grid.TryGetValue(new Cell(cell.X + dx, cell.Y + dy, cell.Z + dz), out bucket)) continue;
            foreach (int index in bucket)
            {
                bool nearAll = true;
                foreach (V other in nodes[index].Points) if ((other - point).Length > tolerance) { nearAll = false; break; }
                if (nearAll) { nodes[index].Points.Add(point); return index; }
            }
        }
        int id = nodes.Count; Node node = new Node(); node.Points.Add(point); nodes.Add(node);
        List<int> target; if (!grid.TryGetValue(cell, out target)) { target = new List<int>(); grid.Add(cell, target); } target.Add(id);
        return id;
    }
    private static Chain Walk(List<Node> nodes, int[] a, int[] b, bool[] used, int start, int edge)
    {
        Chain chain = new Chain(); int node = start;
        while (!used[edge])
        {
            used[edge] = true; chain.Items.Add(edge); chain.Reversed.Add(a[edge] != node);
            node = a[edge] == node ? b[edge] : a[edge];
            if (node == start) { chain.Closed = true; break; }
            if (nodes[node].Edges.Count != 2) break;
            int next = -1; foreach (int candidate in nodes[node].Edges) if (!used[candidate]) { next = candidate; break; }
            if (next < 0) break; edge = next;
        }
        return chain;
    }
}
// END PORTABLE CURVE CHAIN CORE

// BEGIN PORTABLE ENGRAVING CENTERLINE CORE
public static class EngravingCenterlines
{
    public struct P
    {
        public double X, Y;
        public P(double x, double y) { X = x; Y = y; }
        public double Length { get { return Math.Sqrt(X * X + Y * Y); } }
        public static P operator +(P a, P b) { return new P(a.X + b.X, a.Y + b.Y); }
        public static P operator -(P a, P b) { return new P(a.X - b.X, a.Y - b.Y); }
        public static P operator *(P a, double s) { return new P(a.X * s, a.Y * s); }
        public static double Dot(P a, P b) { return a.X * b.X + a.Y * b.Y; }
        public static double Cross(P a, P b) { return a.X * b.Y - a.Y * b.X; }
        public P Unit() { double d = Length; return d > 1e-20 ? this * (1 / d) : new P(); }
    }
    public sealed class Segment
    {
        public P A, B;
        public Segment(P a, P b) { A = a; B = b; }
    }
    public sealed class Stroke
    {
        public readonly List<P> Points = new List<P>();
        public bool Closed;
        internal bool ContractedJunction, IndependentLoop;
        internal readonly List<P> MeasuredCorners = new List<P>();
        public readonly HashSet<int> Corners = new HashSet<int>();
    }
    public sealed class Bezier
    {
        public P A, B, C, D;
        public bool Line;
        public P Center;
        public double Sweep; // signed radians for an exact circular arc
        public static Bezier Circular(P center, P start, double sweep)
        {
            var arc = new Bezier { Center = center, A = start, Sweep = sweep };
            arc.D = Math.Abs(sweep) == 2*Math.PI ? start : arc.OnCircle(sweep);
            return arc;
        }
        internal P StartTangent()
        {
            if (Sweep != 0) { P r = (A-Center).Unit(); return new P(-r.Y, r.X)*Math.Sign(Sweep); }
            P d = Line ? D-A : B-A;
            return (d.Length < 1e-12 ? D-A : d).Unit();
        }
        internal Bezier Reversed()
        { return new Bezier { A=D, B=C, C=B, D=A, Line=Line, Center=Center, Sweep=-Sweep }; }
        internal P EndTangent()
        {
            if (Sweep != 0) { P r=(D-Center).Unit(); return new P(-r.Y,r.X)*Math.Sign(Sweep); }
            P d=Line ? D-A : D-C;
            return (d.Length < 1e-12 ? D-A : d).Unit();
        }
        private P OnCircle(double angle)
        {
            P r = A - Center; double c = Math.Cos(angle), s = Math.Sin(angle);
            return Center + new P(r.X*c - r.Y*s, r.X*s + r.Y*c);
        }
        public P At(double t)
        {
            if (Sweep != 0) return t == 1 ? D : OnCircle(t * Sweep);
            if (Line) return A * (1 - t) + D * t;
            double s = 1 - t;
            return A * (s * s * s) + B * (3 * s * s * t) + C * (3 * s * t * t) + D * (t * t * t);
        }
    }
    public sealed class Circle
    {
        public P Center;
        public double Radius;
    }
    public sealed class Result
    {
        public readonly List<Stroke> Strokes = new List<Stroke>();
        public readonly List<List<Bezier>> Curves = new List<List<Bezier>>();
        public readonly List<Circle> Circles = new List<Circle>();
        public int BoundarySamples, SeparatedJunctions, OffsetCorners;
        public double JunctionGap;
        public double WidthEstimate, SamplingStep;
        public bool WallReconstruction;
        internal EllipticBand Ellipse;
        internal bool CircularReturn, MeasuredProfile, LocalWallArcs, ConsolidatedFlanks;
        internal void AddPath(List<Bezier> path, bool closed)
        {
            var stroke = new Stroke { Closed = closed };
            stroke.Points.Add(path[0].A);
            foreach (Bezier curve in path) stroke.Points.Add(curve.D);
            Strokes.Add(stroke); Curves.Add(path);
        }
    }
    public sealed class Region
    {
        public readonly List<List<P>> Loops = new List<List<P>>();
        public readonly List<Segment> Edges = new List<Segment>();
        public double Area, Perimeter;
        public P Min, Max;
        public Region(List<List<P>> loops)
        {
            if (loops == null || loops.Count == 0) throw new InvalidOperationException("Нет контуров грани.");
            Min = new P(double.MaxValue, double.MaxValue); Max = new P(-double.MaxValue, -double.MaxValue);
            for (int k = 0; k < loops.Count; k++)
            {
                List<P> loop = new List<P>(loops[k]);
                if (loop.Count > 1 && (loop[0] - loop[loop.Count - 1]).Length < 1e-10) loop.RemoveAt(loop.Count - 1);
                if (loop.Count < 3) throw new InvalidOperationException("Контур грани вырожден.");
                Loops.Add(loop); Area += (k == 0 ? 1 : -1) * Math.Abs(SignedArea(loop));
                for (int i = 0; i < loop.Count; i++)
                {
                    P a = loop[i], b = loop[(i + 1) % loop.Count];
                    if (double.IsNaN(a.X) || double.IsInfinity(a.X) || double.IsNaN(a.Y) || double.IsInfinity(a.Y))
                        throw new InvalidOperationException("Некорректная геометрия грани.");
                    if ((b - a).Length <= 1e-12) continue;
                    Edges.Add(new Segment(a, b)); Perimeter += (b - a).Length;
                    Min.X = Math.Min(Min.X, a.X); Min.Y = Math.Min(Min.Y, a.Y);
                    Max.X = Math.Max(Max.X, a.X); Max.Y = Math.Max(Max.Y, a.Y);
                }
            }
            if (Area <= 1e-16 || Perimeter <= 1e-10) throw new InvalidOperationException("Площадь выбранной грани равна нулю.");
        }
        public bool Inside(P p)
        {
            bool inside = false;
            foreach (List<P> loop in Loops) if (InLoop(loop, p)) inside = !inside;
            return inside;
        }
        public double Distance(P p)
        {
            double d = double.MaxValue;
            foreach (Segment e in Edges) d = Math.Min(d, (p - Closest(e, p)).Length);
            return d;
        }
        // Clip the search at the distance that can actually tighten the fitting tolerance.
        internal double WallClearance(P a, P b, double limit)
        {
            double xmin = Math.Min(a.X,b.X)-limit, xmax = Math.Max(a.X,b.X)+limit;
            double ymin = Math.Min(a.Y,b.Y)-limit, ymax = Math.Max(a.Y,b.Y)+limit;
            foreach (Segment edge in Edges)
            {
                if (Math.Max(edge.A.X,edge.B.X) < xmin || Math.Min(edge.A.X,edge.B.X) > xmax
                    || Math.Max(edge.A.Y,edge.B.Y) < ymin || Math.Min(edge.A.Y,edge.B.Y) > ymax) continue;
                if (Crosses(a,b,edge)) return 0;
                limit = Math.Min(limit, Math.Min(Math.Min((a-Closest(edge,a)).Length, (b-Closest(edge,b)).Length),
                    Math.Min((edge.A-Closest(a,b,edge.A)).Length, (edge.B-Closest(a,b,edge.B)).Length)));
            }
            return limit;
        }
        public bool SegmentInside(P a, P b, double step)
        {
            if (!Inside(a) || !Inside(b)) return false;
            foreach (Segment edge in Edges)
            {
                if (Crosses(a,b,edge)) return false;
            }
            return true;
        }
        private static bool Crosses(P a, P b, Segment edge)
        {
            if (Math.Max(a.X,b.X) < Math.Min(edge.A.X,edge.B.X) || Math.Min(a.X,b.X) > Math.Max(edge.A.X,edge.B.X)
                || Math.Max(a.Y,b.Y) < Math.Min(edge.A.Y,edge.B.Y) || Math.Min(a.Y,b.Y) > Math.Max(edge.A.Y,edge.B.Y)) return false;
            double c = P.Cross(b - a, edge.A - a), d = P.Cross(b - a, edge.B - a);
            double e = P.Cross(edge.B - edge.A, a - edge.A), f = P.Cross(edge.B - edge.A, b - edge.A);
            return ((c <= 0 && d >= 0) || (c >= 0 && d <= 0)) && ((e <= 0 && f >= 0) || (e >= 0 && f <= 0));
        }
    }
    private struct Pair : IEquatable<Pair>
    {
        public int A, B;
        public Pair(int a, int b) { A = Math.Min(a, b); B = Math.Max(a, b); }
        public bool Equals(Pair p) { return A == p.A && B == p.B; }
        public override bool Equals(object p) { return p is Pair && Equals((Pair)p); }
        public override int GetHashCode() { unchecked { return A * 73856093 ^ B * 19349663; } }
    }
    private sealed class Triangle
    {
        public int A, B, C;
        public P Center;
        public double R2;
        public Triangle(int a, int b, int c, List<P> p)
        {
            A = a; B = b; C = c;
            P u = p[b] - p[a], v = p[c] - p[a]; double d = 2 * P.Cross(u, v);
            if (Math.Abs(d) < 1e-18) { R2 = -1; return; }
            double uu = P.Dot(u, u), vv = P.Dot(v, v);
            Center = p[a] + new P((uu * v.Y - vv * u.Y) / d, (u.X * vv - v.X * uu) / d);
            P r = Center - p[a]; R2 = P.Dot(r, r);
        }
        public Pair[] Sides() { return new Pair[] { new Pair(A, B), new Pair(B, C), new Pair(C, A) }; }
    }
    private sealed class Node
    {
        public P Point;
        public readonly HashSet<int> Links = new HashSet<int>();
        public double Radius;
    }
    public static double SignedArea(List<P> loop)
    {
        double s = 0; P o = loop[0];
        for (int i = 1; i + 1 < loop.Count; i++) s += P.Cross(loop[i] - o, loop[i + 1] - o);
        return s * 0.5;
    }
    public static bool InLoop(List<P> loop, P p)
    {
        bool inside = false;
        for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
        {
            P a = loop[j], b = loop[i];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < a.X + (p.Y - a.Y) * (b.X - a.X) / (b.Y - a.Y)) inside = !inside;
        }
        return inside;
    }
    public static P Closest(Segment s, P p) { return Closest(s.A, s.B, p); }
    private static P Closest(P a, P b, P p)
    {
        P d = b - a; double d2 = P.Dot(d, d);
        return a + d * (d2 > 0 ? Math.Max(0, Math.Min(1, P.Dot(p - a, d) / d2)) : 0);
    }
    public static List<Region> Regions(List<List<P>> loops)
    {
        loops.Sort(delegate(List<P> a, List<P> b) { return Math.Abs(SignedArea(b)).CompareTo(Math.Abs(SignedArea(a))); });
        int[] parent = new int[loops.Count], depth = new int[loops.Count];
        for (int i = 0; i < loops.Count; i++)
        {
            parent[i] = -1;
            for (int j = i - 1; j >= 0; j--) if (InLoop(loops[j], loops[i][0])) { parent[i] = j; depth[i] = depth[j] + 1; break; }
        }
        List<Region> result = new List<Region>();
        for (int i = 0; i < loops.Count; i++) if (depth[i] % 2 == 0)
        {
            List<List<P>> group = new List<List<P>>(); group.Add(loops[i]);
            for (int j = i + 1; j < loops.Count; j++) if (parent[j] == i) group.Add(loops[j]);
            result.Add(new Region(group));
        }
        return result;
    }
    private sealed class TerminalSetbackException : InvalidOperationException
    {
        internal TerminalSetbackException() : base("Недостаточно длины до угла или узла для отступа на половину ширины штриха.") { }
    }
    public static Result Build(Region region, double tolerance)
    {
        try { return BuildCore(region, tolerance, true, true); }
        catch (TerminalSetbackException)
        {
            // A false medial spur can fail its setback before a CAM route exists.
            // Recover only a fully measured bend with a proven physical end.
            try
            {
                var bends = OffsetBends(region, tolerance);
                if (bends.Count == 1)
                {
                    OffsetBend bend = bends[0];
                    Result recovered = RecoverOffsetEnd(region, bend.Vertex, bend.First, bend.Second, tolerance)
                        ?? RecoverOffsetEnd(region, bend.Vertex, bend.Second, bend.First, tolerance);
                    if (recovered != null) return recovered;
                }
            }
            catch (InvalidOperationException) { /* Preserve the originating geometry diagnostic. */ }
            catch (OverflowException) { /* The optional fit exceeded its numerical range. */ }
            throw;
        }
    }
    internal sealed class OffsetSide
    {
        internal P Along, Section;
        internal double Radius, Reach;
        internal int OuterEdge;
    }
    internal sealed class OffsetBend
    {
        internal P Vertex;
        internal OffsetSide First, Second;
    }
    // Measure the two shafts independently, away from the enlarged part of
    // the bend. The inner walls vote by physical length, not by spline knots.
    private static OffsetSide OffsetSideAt(Region region, OffsetLoop ring, int vertex, int step, double half, double tolerance)
    {
        P start = ring.Points[vertex];
        double station = ring.Lengths[vertex];
        P direction = (ring.At((station + step * half) / ring.Total) - start).Unit();
        P previous = start;
        double span = 0;
        for (int i = 1; i <= 24; i++)
        {
            double travel = half * i / 4;
            P q = ring.At((station + step * travel) / ring.Total);
            if (P.Dot((q - previous).Unit(), direction) < 0.995
                || Math.Abs(P.Cross(q - start, direction)) > 0.045 * half) break;
            span = travel;
            previous = q;
        }
        if (span < 1.5 * half) return null;
        // Stay short of a tangent transition at the far end of the side.
        span *= 0.85;
        direction = (ring.At((station + step * span) / ring.Total) - start).Unit();
        int n = ring.Points.Count - 1;
        P incident = ring.Points[(vertex + step + n) % n] - start;
        if (P.Dot(direction, incident.Unit()) < 0.995) return null;
        P normal = new P(-direction.Y, direction.X) * step;
        var offsets = new List<double>();
        for (int i = 1; i <= 5; i++)
        {
            double along = span * (0.20 + 0.15 * i);
            P point = start + direction * along + normal * half;
            WallHits hits = CrossSection(point, normal, region, tolerance * 0.001);
            if (!hits.Both || Math.Abs(hits.Negative - half) > 0.06 * half
                || Math.Abs(P.Dot(hits.PositiveWall.Unit(), direction)) < 0.985
                || Math.Abs(P.Dot(hits.NegativeWall.Unit(), direction)) < 0.99) continue;
            offsets.Add(half + (hits.Positive - hits.Negative) * 0.5);
        }
        if (offsets.Count < 3) return null;
        offsets.Sort();
        double radius = offsets[offsets.Count / 2];
        if (radius < 0.48 * half || radius > 1.8 * half || offsets[offsets.Count - 1] - offsets[0] > 0.12 * radius) return null;
        double reach = Math.Min(0.7 * span, 2.0 * radius);
        // Reject a short branch or fillet between arclength samples. Both
        // original inner flanks must support the offset up to the section.
        for (int i = vertex, count = 0; count < n; count++)
        {
            int next = (i + step + n) % n;
            P d = ring.Points[next] - ring.Points[i], relative = ring.Points[i] - start;
            double progress = P.Dot(d, direction);
            if (P.Dot(d.Unit(), direction) < 0.992) return null;
            double remaining = reach - P.Dot(relative, direction);
            P tip = relative + d * Math.Min(1, remaining / progress);
            if (Math.Abs(P.Cross(tip, direction)) > 0.055 * half) return null;
            if (progress >= remaining) break;
            i = next;
        }
        P section = start + direction * reach + normal * radius;
        WallHits atCut = CrossSection(section, normal, region, tolerance * 0.001);
        if (!atCut.Both || Math.Abs(atCut.Positive - radius) > 0.14 * radius
            || Math.Abs(atCut.Negative - radius) > 0.10 * radius) return null;
        P outer = section + normal * atCut.Positive;
        int edge = -1;
        double best = tolerance * 0.1;
        for (int i = 0; i < n; i++)
        {
            P a = ring.Points[i], b = ring.Points[i + 1];
            if (Math.Abs(P.Dot((b - a).Unit(), direction)) < 0.985) continue;
            double distance = (outer - Closest(a, b, outer)).Length;
            if (distance <= best) { best = distance; edge = i; }
        }
        return edge < 0 ? null : new OffsetSide { Along = direction, Section = section, Radius = radius, OuterEdge = edge };
    }
    internal static List<Bezier> ExtendOffset(List<Bezier> wing, OffsetSide side, P vertex)
    {
        if (wing.Count == 0) return null;
        Bezier last = wing[wing.Count - 1];
        P end = last.D, tangent = last.EndTangent();
        if (P.Dot(tangent, side.Along) > -0.985) return null;
        // A measured straight approach can continue directly to the miter.
        // Otherwise a short tangent transition rejoins the untouched old curve.
        if (Math.Abs(P.Cross(end - vertex, side.Along)) > 1e-8 * side.Radius
            || P.Dot(tangent, side.Along) > -0.999999)
        {
            double length = Math.Min(side.Radius, side.Reach * 0.32);
            P join = side.Section - side.Along * length;
            wing.Add(new Bezier { A = end, B = end + tangent * (length / 3),
                C = join + side.Along * (length / 3), D = join });
            end = join;
        }
        else if (last.Line && Math.Abs(P.Cross(last.A - vertex, side.Along)) <= 1e-9 * side.Radius)
        {
            wing.RemoveAt(wing.Count - 1); end = last.A;
        }
        wing.Add(new Bezier { A = end, D = vertex, Line = true });
        return wing;
    }
    internal static Bezier OffsetEnd(Region region, OffsetSide side, P vertex, double tolerance)
    {
        double half = side.Radius, form = 0.065 * half;
        double depth = RayBoundary(side.Section, side.Along, region, tolerance * 0.001);
        // The entire outline beyond this section must be a single straight
        // terminal. Reuse the physical half-width setback at its actual cap.
        if (depth <= 1.25 * half || depth > 12 * half
            || !ProfileCap(region, side.Section, side.Along, half, form, depth)) return null;
        var end = new List<Bezier> { new Bezier { Line = true, A = vertex,
            D = side.Section + side.Along * (depth - half) } };
        return SetProfileEnd(end, true, region, half, form, tolerance) ? end[0] : null;
    }
    private static Result RecoverOffsetEnd(Region region, P vertex, OffsetSide approach, OffsetSide terminal, double tolerance)
    {
        Bezier end = OffsetEnd(region, terminal, vertex, tolerance);
        if (end == null) return null;
        List<P> wall = ForwardWall(region, approach.Section, approach.Along, approach.Radius, 0.065 * approach.Radius);
        if (wall == null || wall.Count < 4) return null;
        P first = wall[0], last = wall[wall.Count - 1], center = (first + last) * 0.5, normal = (first - last).Unit();
        double radius = (first - last).Length * 0.5;
        // Close the measured remaining wall with a temporary semicircle. Its
        // half-width setback lands at the cut, where the true shafts take over.
        int intervals = ArcIntervals(radius, Math.PI, tolerance * 0.1);
        if (intervals < 2) return null;
        for (int i = 1; i < intervals; i++)
        {
            double angle = Math.PI * i / intervals;
            wall.Add(center - normal * (radius * Math.Cos(angle)) - approach.Along * (radius * Math.Sin(angle)));
        }
        var wingRegion = new Region(new List<List<P>> { wall });
        Result wing = BuildCore(wingRegion, tolerance, true, true);
        if (wing.Curves.Count != 1 || wing.Strokes[0].Closed || wing.Circles.Count != 0) return null;
        var path = new List<Bezier>(wing.Curves[0]);
        double from = (path[0].A - center).Length, to = (path[path.Count - 1].D - center).Length;
        if (Math.Min(from, to) > 0.12 * radius || Math.Max(from, to) < 1.5 * radius) return null;
        if (from < to) { path.Reverse(); path = path.ConvertAll(delegate(Bezier c) { return c.Reversed(); }); }
        if (ExtendOffset(path, approach, vertex) == null) return null;
        path.Add(end);
        var result = new Result { WidthEstimate = 2 * region.Area / region.Perimeter, SamplingStep = wing.SamplingStep,
            BoundarySamples = wing.BoundarySamples, WallReconstruction = wing.WallReconstruction,
            LocalWallArcs = wing.LocalWallArcs, MeasuredProfile = true, OffsetCorners = 1 };
        result.AddPath(path, false);
        return result;
    }
    // The opposite outline must make one convex turn between the two measured
    // cross sections. A re-entrant wall, independent tip or long projecting
    // serif is evidence of another stroke in this neighborhood.
    private static bool OuterBend(List<P> wall, OffsetBend bend)
    {
        OffsetSide a = bend.First, b = bend.Second;
        if (a.OuterEdge == b.OuterEdge) return false;
        P previous = b.Along * -1;
        double reverse = 0, radius = Math.Max(a.Radius, b.Radius);
        for (int i = b.OuterEdge; ; i = (i + 1) % wall.Count)
        {
            P next = wall[(i + 1) % wall.Count], along = (next - wall[i]).Unit();
            double turn = Math.Atan2(P.Cross(previous, along), P.Dot(previous, along));
            reverse += Math.Max(0, -turn);
            // A distinct clipped or pointed outside corner belongs to the existing
            // serif/miter construction. This correction is for a rounded outside.
            if (reverse > 0.20 || turn > 0.57) return false;
            if (i == a.OuterEdge) return P.Dot(along, a.Along) > 0.98;
            if (Math.Min((next - Closest(bend.Vertex, a.Section, next)).Length,
                (next - Closest(bend.Vertex, b.Section, next)).Length) > 2.15 * radius) return false;
            previous = along;
        }
    }
    internal static List<OffsetBend> OffsetBends(Region region, double tolerance)
    {
        var bends = new List<OffsetBend>();
        double half = region.Area / region.Perimeter;
        if (region.Loops.Count != 1 || region.Edges.Count > 10000 || half < 4 * tolerance) return bends;
        List<P> wall = BoundaryVertices(region.Loops[0], tolerance);
        if (SignedArea(wall) < 0) wall.Reverse();
        var ring = new OffsetLoop(new List<P>(wall));
        for (int i = 0; i < wall.Count; i++)
        {
            P u = FlankDirection(wall, (i + wall.Count - 1) % wall.Count), v = FlankDirection(wall, i);
            if (P.Cross(u, v) >= -0.32 || P.Dot(u, v) > 0.14) continue;
            OffsetSide a = OffsetSideAt(region, ring, i, -1, half, tolerance);
            if (a == null) continue;
            OffsetSide b = OffsetSideAt(region, ring, i, 1, half, tolerance);
            if (b == null) continue;
            double cross = P.Cross(a.Along, b.Along);
            if (cross < 0.32) continue;
            P root = a.Section + a.Along * (P.Cross(b.Section - a.Section, b.Along) / cross);
            a.Reach = P.Dot(a.Section - root, a.Along);
            b.Reach = P.Dot(b.Section - root, b.Along);
            if (a.Reach < a.Radius || b.Reach < b.Radius || !region.Inside(root)
                || region.Distance(root) < 0.46 * Math.Min(a.Radius, b.Radius)
                || !region.SegmentInside(root, a.Section, tolerance) || !region.SegmentInside(root, b.Section, tolerance)) continue;
            var bend = new OffsetBend { Vertex = root, First = a, Second = b };
            if (OuterBend(wall, bend)) bends.Add(bend);
        }
        return bends;
    }
    internal static Result BuildCore(Region region, double tolerance, bool measureProfiles, bool measureArcs, bool consolidateFlanks = true)
    {
        if (!(tolerance > 0) || double.IsInfinity(tolerance)) throw new ArgumentException("tolerance");
        Result result = new Result();
        double width = 2 * region.Area / region.Perimeter;
        result.WidthEstimate = width;
        if (width < tolerance * 8) throw new InvalidOperationException("Штрих слишком узкий относительно допуска 0,002 мм.");
        double step = Math.Min(width / 8, Math.Sqrt(width * tolerance) * 0.7);
        result.SamplingStep = step;
        Circle dot;
        if (RoundDot(region, tolerance, out dot) || SquareDot(region, tolerance, out dot)) { result.Circles.Add(dot); return result; }
        List<StraightAxis> axes = StraightAxes(region, tolerance);
        if (TangentReturn(region, axes, tolerance, result) || EllipticReturn(region, axes, tolerance, result)
            || MeasuredTangentReturn(region,tolerance,result) || WallGraph(region, tolerance, axes, result)) return result;
        if (measureProfiles && region.Edges.Count <= 10000)
        {
            // Trial geometry stays separate until the entire outline agrees.
            var profile = new Result { WidthEstimate = width, SamplingStep = step };
            try
            {
                if (JoinedCircularBands(region, tolerance, profile) || PairedWallProfile(region, axes, tolerance, consolidateFlanks, profile))
                {
                    profile.MeasuredProfile = true;
                    return profile;
                }
            }
            catch (InvalidOperationException)
            {
                // A candidate fit can exceed its geometric bound. The general
                // construction below still gets the complete, unmodified region.
            }
        }
        List<P> samples = Sample(region, step);
        result.BoundarySamples = samples.Count;
        if (samples.Count > 10000) throw new InvalidOperationException("Слишком сложная грань: более 10000 точек контура. Выбирайте отдельные грани букв.");
        P offset = (region.Min + region.Max) * 0.5; double scale = Math.Max(region.Max.X - region.Min.X, region.Max.Y - region.Min.Y);
        List<P> normalized = new List<P>(); foreach (P p in samples) normalized.Add((p - offset) * (1 / scale));
        List<Triangle> triangles = Delaunay(normalized);
        List<Node> nodes = new List<Node>(); int[] map = new int[triangles.Count];
        for (int i = 0; i < triangles.Count; i++)
        {
            map[i] = -1; P p = triangles[i].Center * scale + offset;
            if (!region.Inside(p)) continue;
            double radius = region.Distance(p);
            if (radius < tolerance * 0.05) continue;
            map[i] = nodes.Count; nodes.Add(new Node { Point = p, Radius = radius });
        }
        Dictionary<Pair, int> owners = new Dictionary<Pair, int>();
        for (int i = 0; i < triangles.Count; i++) foreach (Pair edge in triangles[i].Sides())
        {
            int other;
            if (!owners.TryGetValue(edge, out other)) { owners.Add(edge, i); continue; }
            int a = map[i], b = map[other];
            if (a >= 0 && b >= 0 && region.SegmentInside(nodes[a].Point, nodes[b].Point, step))
            { nodes[a].Links.Add(b); nodes[b].Links.Add(a); }
        }
        nodes = MergeNearNodes(nodes, tolerance * 0.05, region);
        PruneCorners(nodes, step, region, tolerance);
        nodes = MergeNearNodes(nodes, step * 2, region, true);
        nodes = MergeNearNodes(nodes, tolerance * 2, region);
        // Merging nearby medial nodes exposes the two continuing strokes of a
        // rounded/bevelled corner. Recheck wall support on that consolidated graph.
        PruneSideWallLeaves(nodes, region, step, tolerance);
        PruneRoundedFlanks(nodes, region, step, tolerance);
        CheckTopology(nodes, region.Loops.Count - 1);
        List<Stroke> strokes = Trace(nodes);
        if (strokes.Count == 0)
        {
            throw new InvalidOperationException("Не удалось получить устойчивую среднюю линию этой грани.");
        }
        foreach (Stroke stroke in strokes)
        {
            Refine(stroke, region, step, tolerance);
            CenterWallExcursions(stroke, region, tolerance);
        }
        RestoreStraightStrokes(strokes, region, axes, tolerance);
        RestoreCurvedCorners(strokes, region, axes, tolerance);
        CleanSnappedJunctions(strokes, region, tolerance);
        RestoreClippedCorners(strokes, region, axes, tolerance, true);
        InsetTerminals(strokes, region, axes, tolerance);
        foreach (Stroke stroke in strokes)
        {
            if (stroke.Points.Count < 2) continue;
            List<Bezier> curves = FitStroke(stroke, region, tolerance, measureArcs);
            if (curves.Exists(delegate(Bezier c) { return c.Sweep != 0; })) result.LocalWallArcs = true;
            if (curves.Count == 0) throw new InvalidOperationException("Пустая средняя линия.");
            result.Strokes.Add(stroke); result.Curves.Add(curves);
        }
        if (result.Curves.Count == 0) throw new InvalidOperationException("На грани не осталось кривых.");
        return result;
    }
    // Reconstruct a circular band with a tangent extension only when its hole,
    // exposed outer arc, both straight sides and a single terminal cap account
    // for the entire boundary, including the portion without an opposite wall.
    private sealed class TangentGuide
    {
        internal P Center, Join, Forward;
        internal StraightAxis Axis;
    }
    private static TangentGuide CircularGuide(Region region, List<StraightAxis> axes, double tolerance)
    {
        if (region.Loops.Count != 2 || axes.Count == 0) return null;
        List<P> hole = region.Loops[1];
        if (hole.Count < 8) return null;
        P a = hole[0], b = a, c = a;
        foreach (P p in hole) if ((p-a).Length > (b-a).Length) b = p;
        P u = b - a;
        foreach (P p in hole) if (Math.Abs(P.Cross(u, p-a)) > Math.Abs(P.Cross(u, c-a))) c = p;
        P v = c - a; double det = 2 * P.Cross(u, v);
        if (u.Length <= 8*tolerance || Math.Abs(det) <= u.Length * tolerance) return null;
        P center = a + new P(P.Dot(u,u)*v.Y - P.Dot(v,v)*u.Y, P.Dot(v,v)*u.X - P.Dot(u,u)*v.X) * (1 / det);
        double inner = (a - center).Length;
        if (inner <= 8*tolerance || !InLoop(hole, center)
            || !CircularWall(hole, 0, 1, 0, center, inner, tolerance)) return null;

        List<P> outer = BoundaryVertices(region.Loops[0], tolerance);
        TangentGuide guide = null;
        foreach (StraightAxis axis in axes)
        {
            P join = axis.Project(center); double radius = (join - center).Length;
            if (Math.Abs(radius - inner - axis.Radius) > tolerance) continue;
            P normal = (join - center).Unit();
            int outside = TangentWall(outer, axis, join, normal, axis.Radius, tolerance);
            int inside = TangentWall(outer, axis, join, normal, -axis.Radius, tolerance);
            if (outside < 0 || inside < 0) continue;
            P forward = axis.Direction;
            if (P.Dot((outer[outside]+outer[(outside+1)%outer.Count])*0.5-join, forward) < 0) forward = forward * -1;
            int farA = outside, nearA = (outside+1)%outer.Count, farB = inside, nearB = (inside+1)%outer.Count;
            if (P.Dot(outer[farA]-outer[nearA], forward) < 0) { farA = nearA; nearA = outside; }
            if (P.Dot(outer[farB]-outer[nearB], forward) < 0) { farB = nearB; nearB = inside; }
            int step = nearA == outside ? -1 : 1;
            if (step != (nearB == inside ? 1 : -1) || P.Dot(outer[nearB]-join,forward) <= 0) continue;
            if (!CircularWall(outer, nearA, step, nearB, center, radius + axis.Radius, tolerance)
                || !SingleCap(outer, farA, -step, farB, join, forward, normal, axis.Radius, tolerance)) continue;

            if (guide != null && ((guide.Join-join).Length > tolerance || P.Dot(guide.Forward,forward) < 1-1e-8))
                return null;
            guide = new TangentGuide { Center=center, Join=join, Forward=forward, Axis=axis };
        }
        return guide;
    }
    private static bool TangentReturn(Region region, List<StraightAxis> axes, double tolerance, Result result)
    {
        TangentGuide guide = CircularGuide(region,axes,tolerance);
        if (guide == null) return false;
        Bezier stem = TangentStem(region,guide.Axis,guide.Join,guide.Forward,tolerance);
        if (stem == null) return false;
        double sign = Math.Sign(P.Cross(guide.Join-guide.Center,guide.Join-stem.A));
        Bezier circle = Bezier.Circular(guide.Center,guide.Join,sign*2*Math.PI);
        result.AddPath(new List<Bezier> { stem, circle },false); result.WallReconstruction = true;
        return true;
    }
    private static Bezier TangentStem(Region region, StraightAxis axis, P join, P forward, double tolerance)
    {
        double distance = RayBoundary(join,forward,region,tolerance*0.001);
        if (distance == double.MaxValue || distance <= axis.Radius+tolerance) return null;
        var end = new List<P> { join+forward*(distance-axis.Radius), join };
        double inset = TerminalInset(end,(end[0]-join).Length,new List<StraightAxis> {axis},region,tolerance);
        P unused, tip = PathPoint(end,inset,out unused);
        return region.SegmentInside(tip,join,tolerance) ? new Bezier { A=tip, D=join, Line=true } : null;
    }
    internal sealed class EllipticBand
    {
        internal P Center, Cosine, Sine;
        internal List<Bezier> Path(Bezier stem, double sweep, double accuracy)
        {
            var curves = new List<Bezier> { stem };
            // Cubic Hermite interpolation: max error <= max|fourth derivative| * h^4 / 384.
            double angle = Math.Min(Math.PI/2,Math.Pow(384*accuracy/(Cosine.Length+Sine.Length),0.25));
            int count = (int)Math.Ceiling(sweep/angle); double h = sweep/count;
            P a = stem.D, tangent = Sine;
            for (int i = 1; i <= count; i++)
            {
                double t = i*h, c = Math.Cos(t), s = Math.Sin(t);
                P d = i == count && sweep == 2*Math.PI ? stem.D : Center+Cosine*c+Sine*s;
                P next = Sine*c-Cosine*s;
                curves.Add(new Bezier { A=a, B=a+tangent*(h/3), C=d-next*(h/3), D=d });
                a = d; tangent = next;
            }
            return curves;
        }
    }
    private static EllipticBand MomentEllipse(List<P> hole, double tolerance)
    {
        // Polygon area moments propose a change of coordinates. Uneven outline
        // tessellation must not weight a frequently sampled sector more heavily.
        double area2;
        P center = AreaCenter(hole, out area2);
        if (Math.Abs(area2) < tolerance * tolerance) return null;
        double xx = 0, xy = 0, yy = 0;
        for (int i = 0; i < hole.Count; i++)
        {
            P a = hole[i] - center, b = hole[(i + 1) % hole.Count] - center; double cross = P.Cross(a, b);
            xx += cross * (a.X * a.X + a.X * b.X + b.X * b.X); yy += cross * (a.Y * a.Y + a.Y * b.Y + b.Y * b.Y);
            xy += cross * (2 * a.X * a.Y + a.X * b.Y + b.X * a.Y + 2 * b.X * b.Y) * 0.5;
        }
        xx /= 6 * area2; xy /= 6 * area2; yy /= 6 * area2;
        double delta = Math.Sqrt((xx - yy) * (xx - yy) + 4 * xy * xy);
        double lo = (xx + yy - delta) * 0.5, hi = (xx + yy + delta) * 0.5;
        if (lo <= 16 * tolerance * tolerance) return null;
        double angle = Math.Atan2(2 * xy, xx - yy) * 0.5;
        P major = new P(Math.Cos(angle), Math.Sin(angle)), minor = new P(-major.Y, major.X);
        return new EllipticBand { Center = center, Cosine = major * (2 * Math.Sqrt(hi)), Sine = minor * (2 * Math.Sqrt(lo)) };
    }
    private static bool EllipticReturn(Region region, List<StraightAxis> axes, double tolerance, Result result)
    {
        if (region.Loops.Count != 2 || axes.Count == 0 || region.Loops[1].Count < 8) return false;
        EllipticBand estimate = MomentEllipse(region.Loops[1], tolerance);
        if (estimate == null || estimate.Cosine.Length - estimate.Sine.Length <= tolerance) return false;
        P center = estimate.Center, major = estimate.Cosine.Unit(), minor = estimate.Sine.Unit();
        double ratio = estimate.Cosine.Length / estimate.Sine.Length;
        var loops = new List<List<P>>();
        foreach (List<P> ring in region.Loops)
        {
            var mapped = new List<P>(); foreach (P p in ring)
                mapped.Add(new P(P.Dot(p-center,major)/ratio,P.Dot(p-center,minor)));
            loops.Add(mapped);
        }
        // Both complete wall profiles, the straight flanks and their cap must
        // pass the circular construction in this frame, within physical tolerance.
        var flat = new Region(loops); double fit = tolerance/ratio;
        TangentGuide guide = CircularGuide(flat,StraightAxes(flat,fit),fit);
        if (guide == null) return false;
        Func<P,P> expand = delegate(P v) { return major*(ratio*v.X)+minor*v.Y; };
        StraightAxis axis = guide.Axis; P along = expand(axis.Direction), direction = along.Unit();
        // Transfer the same measured side segments, then solve the cap setback in
        // physical coordinates. Length along the stem and width across it scale differently.
        var physical = new StraightAxis { Origin=center+expand(axis.Origin), Direction=direction,
            Low=axis.Low*along.Length, High=axis.High*along.Length,
            Radius=axis.Radius*Math.Abs(P.Cross(direction,expand(new P(-axis.Direction.Y,axis.Direction.X)))) };
        foreach (Segment side in axis.Sides)
            physical.Sides.Add(new Segment(center+expand(side.A),center+expand(side.B)));
        P join = center+expand(guide.Join);
        Bezier stem = TangentStem(region,physical,join,expand(guide.Forward).Unit(),tolerance);
        if (stem == null) return false;
        P r = guide.Join-guide.Center;
        var ellipse = new EllipticBand { Center=center+expand(guide.Center), Cosine=expand(r),
            Sine=expand(new P(-r.Y,r.X)*Math.Sign(P.Cross(guide.Forward,r))) };
        result.Ellipse = ellipse;
        result.AddPath(ellipse.Path(stem,2*Math.PI,tolerance*0.1),false); result.WallReconstruction = true;
        return true;
    }
    // Parallel wall offsets of an open strip trace its axis once in each direction.
    // For an independent ring, the outer wall and the hole each trace one turn.
    private sealed class OffsetLoop
    {
        internal readonly List<P> Points;
        internal readonly double[] Lengths;
        internal readonly double Total;
        internal OffsetLoop(List<P> points)
        {
            Points = points; points.Add(points[0]);
            Lengths = Stations(points); Total = Lengths[Lengths.Length - 1];
        }
        internal P At(double phase)
        {
            double s = (phase - Math.Floor(phase)) * Total;
            int i = Array.BinarySearch(Lengths, s);
            if (i >= 0) return Points[i];
            i = ~i - 1;
            return Points[i] + (Points[i + 1] - Points[i]) * ((s - Lengths[i]) / (Lengths[i + 1] - Lengths[i]));
        }
    }
    private static double StripHalfWidth(Region region, double tolerance)
    {
        // Use equal lengths of perimeter rather than a vote per tessellation vertex.
        double stride = region.Perimeter / 96, next = stride * 0.5, walked = 0;
        var widths = new List<double>();
        foreach (List<P> loop in region.Loops)
        {
            double side = Math.Sign(SignedArea(loop)) * (loop == region.Loops[0] ? 1 : -1);
            for (int i = 0; i < loop.Count; i++)
            {
                P a = loop[i], d = loop[(i + 1) % loop.Count] - a;
                double length = d.Length;
                if (length <= 1e-12) continue;
                P tangent = d * (1 / length), normal = new P(-tangent.Y * side, tangent.X * side);
                while (next < walked + length)
                {
                    WallHits hits = CrossSection(a + tangent * (next - walked), normal, region, tolerance * 0.001);
                    if (hits.Positive < double.MaxValue && Math.Abs(P.Dot(tangent, hits.PositiveWall.Unit())) > 0.97)
                        widths.Add(hits.Positive);
                    next += stride;
                }
                walked += length;
            }
        }
        if (widths.Count < 32) return 0;
        widths.Sort(); double w = widths[widths.Count / 2];
        int matches = widths.FindAll(delegate (double x) { return Math.Abs(x - w) <= w * 0.05; }).Count;
        return matches >= 32 && w > 8 * tolerance ? w * 0.5 : 0;
    }
    private static OffsetLoop InsetLoop(List<P> wall, bool hole, double half, double tolerance)
    {
        var original = new List<P>();
        foreach (P p in wall) AddDistinct(original, p, tolerance * 0.001);
        if (original.Count < 3) return null;
        if ((original[0] - original[original.Count - 1]).Length <= tolerance * 0.001) original.RemoveAt(original.Count - 1);
        if (original.Count < 3) return null;
        if ((SignedArea(original) > 0) == hole) original.Reverse();
        var points = new List<P>();
        for (int i = 0; i < original.Count; i++)
        {
            P p = original[i];
            P u = (p - original[(i + original.Count - 1) % original.Count]).Unit();
            P v = (original[(i + 1) % original.Count] - p).Unit();
            double divisor = 1 + P.Dot(u, v);
            if (divisor < 0.035) return null;
            P q = p + new P(-u.Y - v.Y, u.X + v.X) * (half / divisor);
            AddDistinct(points, q, tolerance * 0.001);
        }
        if (points.Count > 1 && (points[0] - points[points.Count - 1]).Length <= tolerance * 0.001) points.RemoveAt(points.Count - 1);
        return points.Count >= 2 ? new OffsetLoop(points) : null;
    }
    private static double MatchPhase(OffsetLoop a, OffsetLoop b)
    {
        const int count = 64;
        P[] p = new P[count], q = new P[count];
        for (int i = 0; i < count; i++) { p[i] = a.At((double)i / count); q[i] = b.At((double)i / count); }
        double best = double.MaxValue; int phase = 0;
        for (int k = 0; k < count; k++)
        {
            double error = 0;
            for (int i = 0; i < count; i++) { P d = p[i] - q[(k + count - i) % count]; error += P.Dot(d, d); }
            if (error < best) { best = error; phase = k; }
        }
        Func<double, double> residual = delegate (double t)
        {
            double error = 0;
            for (int i = 0; i < count; i++) { P d = p[i] - b.At(t - (double)i / count); error += P.Dot(d, d); }
            return error;
        };
        double lo = (phase - 1.0) / count, hi = (phase + 1.0) / count;
        for (int i = 0; i < 33; i++)
        {
            double left = (2 * lo + hi) / 3, right = (lo + 2 * hi) / 3;
            if (residual(left) <= residual(right)) hi = right; else lo = left;
        }
        return (lo + hi) * 0.5;
    }
    private static void AddPhases(List<double> phases, OffsetLoop loop, double start, double sign, double span)
    {
        foreach (double length in loop.Lengths)
        {
            double t = (length / loop.Total - start) * sign;
            t -= Math.Floor(t);
            if (t > 0 && t < span) phases.Add(t);
        }
    }
    private static List<P> WallTrack(OffsetLoop loop, double start, int sign, double span, double trim)
    {
        var stations = new List<double>();
        AddPhases(stations, loop, start, sign, span); stations.Sort();
        var path = new List<P> { loop.At(start + sign * trim) };
        foreach (double t in stations) if (t > trim && t < span - trim)
                AddDistinct(path, loop.At(start + sign * t), loop.Total * 1e-12);
        AddDistinct(path, loop.At(start + sign * (span - trim)), loop.Total * 1e-12);
        return path;
    }
    private static P AtEdge(List<P> path, double edge)
    {
        int j = Math.Min((int)edge, path.Count - 2);
        return path[j] + (path[j + 1] - path[j]) * (edge - j);
    }
    private static bool PairedSection(P a, P b, P travel, Region region, List<StripCorner> corners, double half, double form)
    {
        double difference = (a - b).Length;
        if (difference <= 2 * form) return true;
        foreach (StripCorner corner in corners)
            if ((a - corner.Point).Length < 0.8 * half && (b - corner.Point).Length < 0.8 * half && difference < 0.45 * half)
            { corner.Needed = true; return true; }
        // Slightly tapered flanks can have compatible normals but a different
        // local width. Confirm both wall hits at their midpoint before accepting.
        if (difference > 0.40 * half || travel.Length == 0) return false;
        P dir = travel.Unit(), normal = new P(-dir.Y, dir.X);
        if (Math.Abs(P.Dot(a - b, dir)) > form) return false;
        WallHits hits = CrossSection((a + b) * 0.5, normal, region, half * 1e-6);
        return hits.Both && Math.Abs(hits.Positive - hits.Negative) <= form
            && Math.Abs(0.5 * (hits.Positive + hits.Negative) - half) <= 0.24 * half
            && Math.Abs(P.Dot(normal, hits.PositiveWall.Unit())) < 0.20
            && Math.Abs(P.Dot(normal, hits.NegativeWall.Unit())) < 0.20;
    }
    private sealed class StripCorner
    {
        internal P Point, Before, After;
        internal bool Needed, Restored;
    }
    // Walk a physical length of a flank. STEP can represent an almost straight
    // side with many spline spans, so the length of one edge is not evidence.
    private static bool CornerFlank(List<P> wall, int vertex, int step, double half, out P direction)
    {
        P origin = wall[vertex], first = wall[(vertex + step + wall.Count) % wall.Count] - origin;
        direction = first.Unit();
        if (first.Length >= 0.65 * half) return true;
        double reach = 0.95 * half, travel = 0;
        var flank = new List<P> { origin };
        for (int i = vertex, k = 1; k < wall.Count && travel < reach; k++)
        {
            int next = (i + step + wall.Count) % wall.Count;
            P d = wall[next] - wall[i]; double length = d.Length;
            if (length > 0)
            {
                double use = Math.Min(reach - travel, length);
                flank.Add(wall[i] + d * (use / length)); travel += use;
            }
            i = next;
        }
        if (travel < reach * 0.99) return false;
        P end = flank[flank.Count - 1], along = (end - origin).Unit();
        for (int i = 1; i < flank.Count; i++)
            if ((flank[i] - Closest(origin, end, flank[i])).Length > 0.018 * half
                || P.Dot((flank[i] - flank[i - 1]).Unit(), along) < 0.998) return false;
        direction = along;
        return true;
    }
    private static List<StripCorner> StripCorners(List<P> loop, List<StraightAxis> axes, Region region, double half, double tolerance)
    {
        List<P> wall = BoundaryVertices(loop, tolerance);
        if (SignedArea(wall) < 0) wall.Reverse();
        var corners = new List<StripCorner>();
        for (int i = 0; i < wall.Count; i++)
        {
            P p = wall[i], a = p - wall[(i + wall.Count - 1) % wall.Count], b = wall[(i + 1) % wall.Count] - p;
            if (P.Cross(a.Unit(), b.Unit()) >= -0.20) continue;
            P back, v;
            if (!CornerFlank(wall, i, -1, half, out back) || !CornerFlank(wall, i, 1, half, out v)) continue;
            P u = back * -1;
            double cross = P.Cross(u, v), divisor = 1 + P.Dot(u, v);
            if (cross >= -0.20 || divisor < 0.08) continue;
            P corner = p + new P(-u.Y - v.Y, u.X + v.X) * (half / divisor);
            if (!region.Inside(corner)) continue;
            // Prefer the independently measured midlines if both wall pairs reach this vertex.
            StraightAxis before = CornerGuide(axes, corner, u, half);
            StraightAxis after = CornerGuide(axes, corner, v, half);
            P exact;
            if (before != null && after != null && before != after
                && SharpIntersection(before, after, region, tolerance, out exact)
                && (exact - corner).Length <= 0.20 * half) corner = exact;
            corners.Add(new StripCorner { Point = corner, Before = u, After = v });
        }
        return corners;
    }
    private static StraightAxis CornerGuide(List<StraightAxis> axes, P corner, P direction, double half)
    {
        StraightAxis best = null;
        double distance = 0.20 * half;
        foreach (StraightAxis axis in axes)
        {
            if (Math.Abs(P.Dot(direction, axis.Direction)) < 0.995) continue;
            double separation = (corner - axis.Project(corner)).Length;
            if (separation < distance) { best = axis; distance = separation; }
        }
        return best;
    }
    private static bool RestoreStripCorners(List<P> axis, List<StripCorner> corners, double half, double form)
    {
        foreach (StripCorner c in corners)
        {
            P corner = c.Point; int near = 0;
            for (int k = 1; k < axis.Count; k++) if ((axis[k] - corner).Length < (axis[near] - corner).Length) near = k;
            if ((axis[near] - corner).Length > half * 0.55) continue;
            int left = near, right = near;
            while (left > 0 && (axis[left] - corner).Length < half * 0.88) left--;
            while (right + 1 < axis.Count && (axis[right] - corner).Length < half * 0.88) right++;
            if (left >= near || right <= near) continue;
            P before = axis[left] - corner, after = axis[right] - corner;
            if (!(Math.Abs(P.Cross(before, c.Before)) <= form && Math.Abs(P.Cross(after, c.After)) <= form)
                && !(Math.Abs(P.Cross(before, c.After)) <= form && Math.Abs(P.Cross(after, c.Before)) <= form)) continue;
            axis.RemoveRange(left + 1, right - left - 1); axis.Insert(left + 1, corner); c.Restored = true;
        }
        foreach (StripCorner c in corners) if (c.Needed && !c.Restored) return false;
        return true;
    }
    private static List<P> PairedAxis(OffsetLoop a, OffsetLoop b, bool closed, Region region, List<StripCorner> corners, double half, double form, double tolerance)
    {
        if (Math.Abs(a.Total - b.Total) > Math.Max(half, 0.03 * a.Total)) return null;
        double phase = MatchPhase(a, b), start = closed ? 0 : phase * 0.5, span = closed ? 1 : 0.5;
        double margin = closed ? 0 : Math.Min(half * 0.72, a.Total * 0.05) / a.Total;
        var p = WallTrack(a, start, 1, span, margin);
        var q = WallTrack(b, phase - start, -1, span, 0);
        if (p.Count < 2 || q.Count < 2) return null;
        double[] sp = Stations(p), sq = Stations(q);
        var axis = new List<P>(); double last = 0;
        for (int i = 0; i < p.Count; i++)
        {
            double predicted = (margin + (span - 2 * margin) * sp[i] / sp[p.Count - 1]) * b.Total;
            int low = Array.BinarySearch(sq, predicted - 2 * half), high = Array.BinarySearch(sq, predicted + 2 * half);
            if (low < 0) low = Math.Max(0, ~low - 1);
            if (high < 0) high = Math.Min(q.Count - 1, ~high);
            double best = double.MaxValue, match = -1;
            for (int j = Math.Max(low, (int)last); j < high; j++)
            {
                P v = q[j + 1] - q[j]; double vv = P.Dot(v, v);
                if (vv == 0) continue;
                double t = Math.Min(1, Math.Max(Math.Max(0, last - j), P.Dot(p[i] - q[j], v) / vv));
                double distance = (p[i] - (q[j] + v * t)).Length;
                if (distance < best) { best = distance; match = j + t; }
            }
            if (closed && i == 0) match = 0;
            if (closed && i == p.Count - 1) match = q.Count - 1;
            P travel = p[Math.Min(i + 1, p.Count - 1)] - p[Math.Max(0, i - 1)];
            if (match < last || !PairedSection(p[i], AtEdge(q, match), travel, region, corners, half, form)) return null;
            if (i > 0)
            {
                P edge = p[i] - p[i - 1]; double length2 = P.Dot(edge, edge), progress = 0;
                for (int k = (int)Math.Floor(last) + 1; k < match; k++)
                {
                    double t = length2 > 0 ? P.Dot(q[k] - p[i - 1], edge) / length2 : 0;
                    progress = Math.Max(progress, Math.Min(1, t));
                    P at = p[i - 1] + edge * progress;
                    if (!PairedSection(at, q[k], edge, region, corners, half, form)) return null;
                    AddDistinct(axis, (at + q[k]) * 0.5, tolerance * 0.025);
                }
            }
            // Both wall tracks are linear between the paired vertices visited above.
            // Monotone correspondence bounds the complete intervals even if edge sampling differs.
            AddDistinct(axis, (p[i] + AtEdge(q, match)) * 0.5, tolerance * 0.025); last = match;
        }
        if (axis.Count < 2) return null;
        if (closed) axis[axis.Count - 1] = axis[0];
        return axis;
    }
    private static List<P> ForwardWall(Region region, P origin, P outward, double half, double form)
    {
        List<P> loop = region.Loops[0]; P normal = new P(-outward.Y, outward.X);
        double lower = double.MaxValue, upper = double.MaxValue;
        var high = new ProfileCut(); var low = new ProfileCut();
        for (int i = 0; i < loop.Count; i++)
        {
            P a = loop[i], b = loop[(i + 1) % loop.Count];
            double x = P.Dot(a - origin, outward), y = P.Dot(b - origin, outward);
            if ((x > 0) == (y > 0)) continue;
            P hit = a + (b - a) * (x / (x - y)); double t = P.Dot(hit - origin, normal);
            if (t > 0 && t < upper) { upper = t; high = new ProfileCut { Point = hit, Edge = i }; }
            if (t < 0 && -t < lower) { lower = -t; low = new ProfileCut { Point = hit, Edge = i }; }
        }
        if (Math.Abs(lower - half) > 2 * form || Math.Abs(upper - half) > 2 * form) return null;
        int step = P.Dot(loop[high.Edge] - origin, outward) > 0 ? -1 : 1;
        return CutPath(loop, high, low, step);
    }
    private static bool ProfileCap(Region region, P origin, P outward, double half, double form, double maximumDepth = 0)
    {
        List<P> cap = ForwardWall(region, origin, outward, half, form);
        if (cap == null) return false;
        P normal = new P(-outward.Y, outward.X);
        // The discarded folds must enclose a single local end. A second arm
        // between these two wall stations disqualifies the open-strip model.
        return SingleCap(cap, 0, 1, cap.Count - 1, origin, outward, normal, half, 2 * form, maximumDepth);
    }
    private static P FlankDirection(List<P> wall, int index)
    {
        return (wall[(index + 1) % wall.Count] - wall[index]).Unit();
    }
    private static bool HardWallVertex(List<P> wall, int index)
    {
        return P.Dot(FlankDirection(wall, (index + wall.Count - 1) % wall.Count),
            FlankDirection(wall, index)) < 0.96;
    }
    // Measure nearly straight flanks over physical distances. A CAD spline can
    // have a different number of stations on either side of the same sharp joint.
    // Only the recognition copy uses these chords; clearance uses the original wall.
    private static List<P> ConsolidateWallRuns(List<P> original, double half, double tolerance)
    {
        var wall = new List<P>();
        foreach (P p in original) AddDistinct(wall, p, tolerance * 0.001);
        if (wall.Count > 1 && (wall[0] - wall[wall.Count - 1]).Length <= tolerance * 0.001)
            wall.RemoveAt(wall.Count - 1);
        int n = wall.Count;
        if (n < 5) return original;
        var ring = new OffsetLoop(new List<P>(wall));
        var flat = new bool[n];
        int start = -1;
        double look = 0.65 * half, limit = 0.024 * half;
        for (int i = 0; i < n; i++)
        {
            P a = wall[i], b = wall[(i + 1) % n], delta = b - a, midpoint = (a + b) * 0.5;
            double station = ring.Lengths[i] + delta.Length * 0.5;
            P left = ring.At((station - look) / ring.Total), right = ring.At((station + look) / ring.Total);
            flat[i] = delta.Length > 1.25 * half || (P.Dot((midpoint - left).Unit(), (right - midpoint).Unit()) > 0.9992
                && P.Dot(delta.Unit(), (right - left).Unit()) > 0.9988);
            if (!flat[i]) start = i;
        }
        if (start < 0) return original;
        var removed = new bool[n];
        int consumed = 0;
        while (consumed < n)
        {
            int i = (start + consumed) % n;
            if (!flat[i]) { consumed++; continue; }
            int count = 1;
            while (consumed + count < n && flat[(i + count) % n]
                && P.Dot(FlankDirection(wall, (i + count - 1) % n), FlankDirection(wall, (i + count) % n)) > 0.995)
                count++;
            consumed += count;
            int end = (i + count) % n;
            if ((wall[end] - wall[i]).Length < 0.08 * half) continue;
            P direction = (wall[end] - wall[i]).Unit();
            int first = i, last = end;
            // Include the transition only while its direction and lateral error
            // agree with this flank. Validate the entire chord again afterwards.
            for (int side = -1; side <= 1; side += 2)
            {
                int index = side < 0 ? first : last;
                double walked = 0;
                for (int j = 0; j + count < n - 1 && walked < look * 1.8; j++)
                {
                    int neighbor = (index + side + n) % n;
                    P step = wall[neighbor] - wall[index];
                    if (P.Dot(step.Unit(), direction) * side < 0.9992
                        || Math.Abs(P.Cross(wall[neighbor] - wall[i], direction)) > limit) break;
                    walked += step.Length;
                    index = neighbor;
                }
                if (side < 0) first = index; else last = index;
            }
            P from = wall[first], to = wall[last], along = (to - from).Unit();
            bool atCorner = HardWallVertex(wall, first) || HardWallVertex(wall, last);
            if ((to - from).Length < (atCorner ? 0.68 : 1.25) * half) continue;
            bool supported = first != last && !removed[first] && !removed[last];
            for (int k = first; supported && k != last; k = (k + 1) % n)
                supported = P.Dot(FlankDirection(wall, k), along) >= 0.998
                    && (wall[k] - Closest(from, to, wall[k])).Length <= limit;
            if (supported)
                for (int k = (first + 1) % n; k != last; k = (k + 1) % n) removed[k] = true;
        }
        var profile = new List<P>();
        for (int i = 0; i < n; i++) if (!removed[i]) profile.Add(wall[i]);
        return profile.Count >= 3 && profile.Count < n ? profile : original;
    }
    // Keep an already explicit line-line corner on its original walls. Try
    // consolidating sampled sides only at a re-entrant vertex that needs it.
    private static bool HasSampledCorner(List<P> loop, double half, double tolerance)
    {
        // Merge only numerical collinearity here. Geometric simplification
        // would hide the very spline curvature this test is looking for.
        List<P> wall = BoundaryVertices(loop, Math.Min(1e-5 * tolerance, 1e-8 * half));
        double orientation = Math.Sign(SignedArea(wall));
        for (int i = 0; i < wall.Count; i++)
        {
            P incoming = wall[i] - wall[(i + wall.Count - 1) % wall.Count];
            P outgoing = wall[(i + 1) % wall.Count] - wall[i];
            if (Math.Min(incoming.Length, outgoing.Length) < 0.65 * half
                && P.Cross(incoming.Unit(), outgoing.Unit()) * orientation < -0.20) return true;
        }
        return false;
    }
    private static bool PairedWallProfile(Region region, List<StraightAxis> guides, double tolerance, bool consolidateFlanks, Result result)
    {
        if (region.Loops.Count > 2) return false;
        double half = StripHalfWidth(region, tolerance);
        if (half == 0) return false;
        if (consolidateFlanks && region.Loops.Count == 1 && HasSampledCorner(region.Loops[0], half, tolerance))
        {
            var wall = ConsolidateWallRuns(region.Loops[0], half, tolerance);
            if (wall != region.Loops[0])
            {
                var candidate = new Region(new List<List<P>> { wall });
                try
                {
                    if (PairWallTracks(candidate, region, StraightAxes(candidate, tolerance), tolerance, half, result))
                    {
                        result.ConsolidatedFlanks = true;
                        return true;
                    }
                }
                catch (InvalidOperationException)
                {
                    // The original walls still get their own reconstruction attempt.
                }
            }
        }
        return PairWallTracks(region, region, guides, tolerance, half, result);
    }
    private static bool PairWallTracks(Region profile, Region region, List<StraightAxis> guides, double tolerance, double half, Result result)
    {
        bool closed = profile.Loops.Count == 2;
        OffsetLoop outer = InsetLoop(profile.Loops[0], false, half, tolerance);
        OffsetLoop other = closed ? InsetLoop(profile.Loops[1], true, half, tolerance) : outer;
        if (outer == null || other == null || outer.Total < 5 * half) return false;
        double form = 0.08 * half;
        List<StripCorner> corners = closed ? new List<StripCorner>() : StripCorners(profile.Loops[0], guides, region, half, tolerance);
        List<P> axis = PairedAxis(outer, other, closed, region, corners, half, form, tolerance);
        if (axis == null) return false;
        if (!RestoreStripCorners(axis, corners, half, form)) return false;
        // Every segment must remain in material, also around a concave corner or a hole.
        for (int i = 1; i < axis.Count; i++)
            if (!region.SegmentInside(axis[i - 1], axis[i], tolerance)) return false;
        double fit = Math.Max(Math.Min(tolerance, form * 0.5), half * 0.05);
        var curves = closed ? OvalProfile(axis, Math.Min(fit, tolerance)) : null;
        if (curves == null) curves = ProfilePrimitives(axis, fit, half, closed, guides, tolerance);
        if (curves == null || (!closed && (!SetProfileEnd(curves, false, region, half, form, tolerance)
            || !SetProfileEnd(curves, true, region, half, form, tolerance))))
            curves = FitWallSpine(axis, corners, region, closed, half, form, tolerance);
        if (curves == null || curves.Count == 0) return false;
        result.AddPath(curves, closed); result.WallReconstruction = true;
        return true;
    }
    private static bool ExtendProfileEnd(List<P> points, Region region, double half, double form, double tolerance)
    {
        // Estimate the tangent/curvature from a local section before extending
        // to the physical cap. Long straight segments keep their own direction.
        var local = new List<P> { points[0] }; double walked = 0, reach = half * 1.3;
        for (int i = 1; i < points.Count && walked < reach; i++)
        {
            P d = points[i] - points[i - 1]; double length = d.Length;
            if (length <= tolerance * 0.001) continue;
            local.Add(points[i - 1] + d * (Math.Min(length, reach - walked) / length)); walked += length;
        }
        if (local.Count < 2) return false;
        double error;
        Bezier guide = ProfilePrimitive(local, 0, local.Count - 1, Math.Min(tolerance, form), out error);
        if (guide == null) return false;
        var trial = new List<Bezier> { guide };
        if (!SetProfileEnd(trial, false, region, half, form, tolerance)) return false;
        Bezier adjusted = trial[0];
        double oldLength = guide.Line ? (guide.D - guide.A).Length : (guide.A - guide.Center).Length * Math.Abs(guide.Sweep);
        double lengthNow = adjusted.Line ? (adjusted.D - adjusted.A).Length : (adjusted.A - adjusted.Center).Length * Math.Abs(adjusted.Sweep);
        if (lengthNow < oldLength - tolerance * 0.02) return false;
        if (lengthNow > oldLength + tolerance * 0.02)
        {
            double t = 1 - oldLength / lengthNow;
            int count = adjusted.Line ? 1 : ArcIntervals((guide.A - guide.Center).Length,
                adjusted.Sweep * t, tolerance * 0.07);
            if (count == 0) return false;
            var extra = new List<P>();
            for (int i = 0; i < count; i++) extra.Add(adjusted.At(t * i / count));
            points.InsertRange(0, extra);
        }
        return true;
    }
    private static List<Bezier> FitWallSpine(List<P> axis, List<StripCorner> corners, Region region,
        bool closed, double half, double form, double tolerance)
    {
        var stroke = new Stroke { Closed = closed }; stroke.Points.AddRange(axis);
        if (!closed)
        {
            if (!ExtendProfileEnd(stroke.Points, region, half, form, tolerance)) return null;
            stroke.Points.Reverse();
            if (!ExtendProfileEnd(stroke.Points, region, half, form, tolerance)) return null;
            stroke.Points.Reverse();
        }
        foreach (StripCorner c in corners) if (c.Restored)
            {
                int index = stroke.Points.IndexOf(c.Point);
                if (index > 0 && index + 1 < stroke.Points.Count) stroke.Corners.Add(index);
            }
        return FitStroke(stroke, region, tolerance, true);
    }
    private static bool SetProfileEnd(List<Bezier> path, bool last, Region region, double half, double form, double tolerance)
    {
        int i = last ? path.Count - 1 : 0;
        Bezier c = path[i];
        double span = c.Line ? (c.D - c.A).Length : (c.A - c.Center).Length * Math.Abs(c.Sweep);
        if ((!c.Line && c.Sweep == 0) || span < tolerance) return false;
        P tipPoint = last ? c.D : c.A;
        P radial = tipPoint - c.Center;
        P tangentAtTip = c.Line ? (c.D - c.A).Unit() : new P(-radial.Y, radial.X).Unit() * Math.Sign(c.Sweep);
        if (!ProfileCap(region, tipPoint, tangentAtTip * (last ? 1 : -1), half, form)) return false;
        Func<double, double> clearance = delegate (double offset)
        {
            double t = last ? 1 - offset / span : offset / span;
            P p = c.At(t), tangent = c.Line ? (c.D - c.A).Unit() : new P(c.Center.Y - p.Y, p.X - c.Center.X).Unit() * Math.Sign(c.Sweep);
            P outward = tangent * (last ? 1 : -1), normal = new P(-outward.Y, outward.X);
            WallHits hits = CrossSection(p, normal, region, tolerance * 0.001);
            double end = RayBoundary(p, outward, region, tolerance * 0.001);
            if (!hits.Both || end == double.MaxValue || Math.Abs((hits.Positive + hits.Negative) * 0.5 - half) > 2 * form)
                return double.NaN;
            return end - (hits.Positive + hits.Negative) * 0.5;
        };
        double error = clearance(0);
        if (double.IsNaN(error)) return false;
        if (Math.Abs(error) < tolerance * 0.1) return true;
        double lo = -1.6 * half, hi = Math.Min(half, span * 0.3);
        // Bracket from the material side so a trial beyond the cap cannot
        // measure a different stroke on the other side of the glyph.
        double distance = 0;
        for (int k = 1; k <= 32 && error > 0; k++)
        {
            double trial = lo * k / 32, value = clearance(trial);
            if (double.IsNaN(value)) break;
            distance = trial;
            if (value <= 0) break;
        }
        lo = distance;
        if (!(clearance(lo) <= 0 && clearance(hi) >= 0)) return false;
        for (int k = 0; k < 35; k++)
        {
            double mid = (lo + hi) * 0.5, f = clearance(mid);
            if (double.IsNaN(f)) return false;
            if (f < 0) lo = mid; else hi = mid;
        }
        double trim = (lo + hi) / (2 * span);
        if (!(Math.Abs(clearance(trim * span)) <= tolerance)) return false;
        P tip = c.At(last ? 1 - trim : trim);
        if (c.Line) path[i] = new Bezier { A = last ? c.A : tip, D = last ? tip : c.D, Line = true };
        else { path[i] = Bezier.Circular(c.Center, last ? c.A : tip, c.Sweep * (1 - trim)); path[i].D = last ? tip : c.D; }
        return true;
    }
    // Both primitives interpolate the ends. An arc is certified on *every chord*
    // by monotone polar angle and the minimum/maximum radius along that chord.
    private static Bezier ProfilePrimitive(List<P> p, int first, int last, double tol, out double error)
    {
        P a = p[first], d = p[last], chord = d - a;
        double length = chord.Length; error = 0;
        if (length <= tol * 0.1) return null;
        P along = chord * (1 / length), normal = new P(-along.Y, along.X);
        bool line = true; double previous = 0, worst = 0;
        for (int i = first + 1; i <= last; i++)
        {
            double s = P.Dot(p[i] - a, along), e = (p[i] - Closest(a, d, p[i])).Length;
            if (s < previous - tol * 0.01 || e > tol) { line = false; break; }
            worst = Math.Max(worst, e); previous = s;
        }
        if (line) { error = worst; return new Bezier { A = a, D = d, Line = true }; }
        if (last - first < 3) return null;
        P mid = a + chord * 0.5; double sum = 0, scale = 0;
        for (int i = first + 1; i < last; i++)
        {
            P u = p[i] - mid; double y = 2 * P.Dot(u, normal);
            double weight = (p[i] - p[i - 1]).Length + (p[i + 1] - p[i]).Length;
            sum += weight * y * (P.Dot(u, u) - length * length * 0.25); scale += weight * y * y;
        }
        if (scale <= tol * tol * length * 0.001) return null;
        P center = mid + normal * (sum / scale);
        return ProfileArc(p, first, last, center, tol, out error);
    }
    private static Bezier ProfileArc(List<P> points, int first, int last, P center, double tolerance, out double error)
    {
        P a = points[first] - center; double radius = a.Length, sweep = 0;
        error = 0;
        if (radius < 2 * tolerance) return null;
        for (int i = first + 1; i <= last; i++)
        {
            P b = points[i] - center;
            double turn = Math.Atan2(P.Cross(a, b), P.Dot(a, b));
            if (Math.Abs(turn) >= Math.PI * 0.9 || (turn * sweep < 0 && Math.Abs(turn) * radius > tolerance * 0.01)) return null;
            double min = (Closest(points[i - 1], points[i], center) - center).Length;
            error = Math.Max(error, Math.Max(Math.Abs(b.Length - radius), radius - min));
            if (error > tolerance) return null;
            sweep += turn; a = b;
        }
        if (Math.Abs(sweep) < 0.15 || Math.Abs(sweep) >= 2 * Math.PI) return null;
        var arc = Bezier.Circular(center, points[first], sweep);
        if ((arc.D - points[last]).Length > tolerance * 0.001) return null;
        arc.D = points[last]; return arc;
    }
    private static bool HasCircularWalls(Bezier arc, Region region, double tolerance)
    {
        double radius = (arc.A - arc.Center).Length, width = 2 * region.Area / region.Perimeter;
        double stations = Math.Ceiling(Math.Abs(arc.Sweep) * radius / width * 4);
        if (!(stations <= 128) || Math.Abs(arc.Sweep) < 0.32) return false;
        int n = Math.Max(5, (int)stations);
        for (int i = 0; i < n; i++)
        {
            P p = arc.At((i + 0.5) / n), normal = (p - arc.Center).Unit();
            WallHits hit = CrossSection(p, normal, region, tolerance * 0.001);
            if (!hit.Both || Math.Min(hit.Positive, hit.Negative) <= 4 * tolerance
                || Math.Abs(hit.Positive - hit.Negative) > (hit.Positive + hit.Negative) * 0.055
                || Math.Abs(P.Dot(normal, hit.PositiveWall.Unit())) > 0.18
                || Math.Abs(P.Dot(normal, hit.NegativeWall.Unit())) > 0.18) return false;
        }
        return true;
    }
    private static List<int> ProfileKnots(List<P> p, double tolerance)
    {
        int last = p.Count - 1;
        var knots = new List<int> { 0, last };
        var spans = new List<Pair> { new Pair(0, last) };
        while (spans.Count > 0)
        {
            int tail = spans.Count - 1;
            Pair span = spans[tail];
            spans.RemoveAt(tail);
            int split = -1; double far = tolerance;
            for (int i = span.A + 1; i < span.B; i++)
            {
                double error = (p[i] - Closest(p[span.A], p[span.B], p[i])).Length;
                if (error > far) { far = error; split = i; }
            }
            if (split < 0) continue;
            knots.Add(split);
            if (knots.Count > 160) return null;
            spans.Add(new Pair(span.A, split)); spans.Add(new Pair(split, span.B));
        }
        knots.Sort(); return knots;
    }
    // At an inflection, two genuine circular spans can share a tangent even
    // though no single circle fits their union. Test the whole of both spans.
    private static List<Bezier> InflectedArcs(List<P> points, double tolerance)
    {
        var candidates = new List<int>();
        int previousSign = 0;
        for (int i = 1; i + 1 < points.Count; i++)
        {
            P a = points[i] - points[i - 1], b = points[i + 1] - points[i];
            double turn = P.Cross(a.Unit(), b.Unit());
            if (Math.Abs(turn) < 0.0005) continue;
            int sign = Math.Sign(turn);
            if (previousSign != 0 && previousSign != sign)
            {
                for (int j = i - 2; j <= i + 1; j++)
                    if (j >= 3 && j + 3 < points.Count && !candidates.Contains(j)) candidates.Add(j);
                if (candidates.Count > 40) return null;
            }
            previousSign = sign;
        }
        List<Bezier> best = null;
        double residual = double.MaxValue;
        foreach (int i in candidates)
        {
            double e, f;
            Bezier first = ProfilePrimitive(points, 0, i, tolerance, out e);
            if (first == null || first.Sweep == 0) continue;
            Bezier last = ProfilePrimitive(points, i, points.Count - 1, tolerance, out f);
            if (last == null || last.Sweep * first.Sweep >= 0 || P.Dot(first.EndTangent(), last.StartTangent()) < .9995) continue;
            P tangent = (first.EndTangent() + last.StartTangent()).Unit();
            Bezier backwards = TangentArc(points[i], points[0], tangent * -1);
            Bezier forwards = TangentArc(points[i], points[points.Count - 1], tangent);
            if (backwards == null || forwards == null || backwards.Sweep * forwards.Sweep <= 0) continue;
            var pair = new List<Bezier> { backwards.Reversed(), forwards };
            if (e + f < residual && CertifiedArcs(points, pair, tolerance)) { best = pair; residual = e + f; }
        }
        return best;
    }
    private static List<Bezier> OvalProfile(List<P> axis, double tolerance)
    {
        EllipticBand oval = MomentEllipse(axis, tolerance);
        if (oval == null) return null;
        double major = oval.Cosine.Length, minor = oval.Sine.Length;
        P center = oval.Center;
        double radius = (major + minor) * 0.5;
        int direction = Math.Sign(SignedArea(axis));
        if (direction == 0) return null;
        if (major - minor < 2 * tolerance && CircularWall(axis, 0, 1, 0, center, radius, tolerance))
        {
            P first = center + (axis[0] - center).Unit() * radius;
            Bezier half = Bezier.Circular(center, first, direction * Math.PI);
            Bezier second = Bezier.Circular(center, half.D, direction * Math.PI);
            second.D = first;
            return new List<Bezier> { half, second };
        }
        var normalized = new List<P>();
        foreach (P p in axis)
            normalized.Add(new P(P.Dot(p - center, oval.Cosine) / (major * major), P.Dot(p - center, oval.Sine) / (minor * minor)));
        if (!CircularWall(normalized, 0, 1, 0, new P(), 1, 0.6 * tolerance / major)) return null;

        // For the tangent cubic of a unit circular arc, |B(t)|² - 1 equals
        // |leading cubic coefficient|² * t²(1-t)²(t-1/2)². Its radial error
        // is therefore bounded by |coefficient|²/864. Affine scaling to the
        // physical ellipse can magnify that distance by at most its major radius.
        int count = 4;
        double step, handle;
        while (true)
        {
            step = direction * 2 * Math.PI / count;
            handle = (4.0 / 3) * Math.Tan(step / 4);
            P end = new P(Math.Cos(step), Math.Sin(step));
            P coefficient = (new P(1, 0) - end) * 2 + new P(-end.Y, 1 + end.X) * (3 * handle);
            if (major * P.Dot(coefficient, coefficient) / 864 <= 0.4 * tolerance) break;
            if (count >= 256) return null;
            count *= 2;
        }
        double start = Math.Atan2(normalized[0].Y, normalized[0].X);
        var curves = new List<Bezier>();
        P firstPoint = center + oval.Cosine * Math.Cos(start) + oval.Sine * Math.Sin(start);
        P point = firstPoint, tangent = oval.Sine * Math.Cos(start) - oval.Cosine * Math.Sin(start);
        for (int i = 1; i <= count; i++)
        {
            double t = start + i * step, c = Math.Cos(t), u = Math.Sin(t);
            P end = i == count ? firstPoint : center + oval.Cosine * c + oval.Sine * u;
            P next = oval.Sine * c - oval.Cosine * u;
            curves.Add(new Bezier { A = point, B = point + tangent * handle, C = end - next * handle, D = end });
            point = end; tangent = next;
        }
        return curves;
    }
    private static List<Bezier> ProfilePrimitives(List<P> p, double tolerance, double half, bool closed, List<StraightAxis> guides, double splineTolerance)
    {
        if (!closed)
        {
            double error;
            Bezier whole = ProfilePrimitive(p, 0, p.Count - 1, tolerance, out error);
            if (whole != null) return new List<Bezier> { whole };
            var inflection = InflectedArcs(p, Math.Min(tolerance, splineTolerance));
            if (inflection != null) return inflection;
        }
        List<int> knots = ProfileKnots(p, tolerance * 0.40);
        if (knots == null || knots.Count < 2) return null;
        // A long original chord is also a possible line/arc transition. Its
        // endpoints need not maximize the deviation used in polyline reduction.
        var candidates = new HashSet<int>(knots);
        for (int i = 1; i < p.Count; i++) if ((p[i] - p[i - 1]).Length > half * 0.65)
            { candidates.Add(i - 1); candidates.Add(i); }
        if (candidates.Count > 220) return null;
        knots = new List<int>(candidates);
        knots.Sort();
        int n = knots.Count;
        var corner = new bool[n];
        for (int k = 1; k + 1 < n; k++)
        {
            P before = p[knots[k]] - p[knots[k - 1]], after = p[knots[k + 1]] - p[knots[k]];
            corner[k] = Math.Min(before.Length, after.Length) > tolerance * 2
                && P.Dot(before.Unit(), after.Unit()) < 0.88;
        }
        var cost = new double[n]; var from = new int[n]; var pieces = new Bezier[n];
        for (int end = 1; end < n; end++)
        {
            cost[end] = double.MaxValue;
            for (int start = end - 1; start >= 0; start--)
            {
                if (cost[start] < double.MaxValue && cost[start] + 1 < cost[end])
                {
                    double error;
                    Bezier c = ProfilePrimitive(p, knots[start], knots[end], tolerance, out error);
                    if (c != null)
                    {
                        double price = cost[start] + 1 + (c.Line ? 0 : 0.01) + 0.12 * error / tolerance;
                        if (price < cost[end]) { cost[end] = price; from[end] = start; pieces[end] = c; }
                    }
                }
                if (corner[start]) break;
            }
        }
        if (pieces[n - 1] == null) return null;
        var path = new List<Bezier>(); var starts = new List<int>();
        for (int k = n - 1; k > 0; k = from[k]) { path.Add(pieces[k]); starts.Add(knots[from[k]]); }
        path.Reverse(); starts.Reverse(); starts.Add(p.Count - 1);
        // A corner in the measured walls stays a corner. At a smooth line/arc
        // transition, solve the circle tangent to the line and through the far end.
        for (int k = 0; k < path.Count; k++)
        {
            Bezier arc = path[k]; if (arc.Sweep == 0) continue;
            for (int end = 0; end < 2; end++)
            {
                int j = k + (end == 0 ? -1 : 1);
                if (closed) j = (j + path.Count) % path.Count;
                if (j < 0 || j >= path.Count || !path[j].Line) continue;
                P join = end == 0 ? arc.A : arc.D, far = end == 0 ? arc.D : arc.A;
                P direction = (path[j].D - path[j].A).Unit(), radial = join - arc.Center;
                P tang = new P(-radial.Y, radial.X).Unit() * Math.Sign(arc.Sweep);
                if (P.Dot(direction, tang) < 0.996) continue;
                P normal = new P(-direction.Y, direction.X), chord = far - join;
                double denominator = 2 * P.Dot(normal, chord);
                if (Math.Abs(denominator) < tolerance) continue;
                P center = join + normal * (P.Dot(chord, chord) / denominator); double error;
                Bezier tangent = ProfileArc(p, starts[k], starts[k + 1], center, tolerance, out error);
                if (tangent != null) { path[k] = tangent; break; }
            }
        }
        var sharp = new HashSet<int>();
        for (int k = 1; k + 1 < n; k++) if (corner[k]) sharp.Add(knots[k]);
        return SmoothProfile(p, path, starts, sharp, guides, closed, tolerance, splineTolerance);
    }
    private static Bezier ExposedArc(P center, P first, P last, P away)
    {
        P u = first - center, v = last - center;
        double s = Math.Atan2(P.Cross(u, v), P.Dot(u, v));
        var arc = Bezier.Circular(center, first, s);
        if (P.Dot(arc.At(0.5) - center, away) < 0)
            arc = Bezier.Circular(center, first, s > 0 ? s - 2 * Math.PI : s + 2 * Math.PI);
        arc.D = last; return arc;
    }
    private static bool OutlineOfBowls(List<P> outer, Bezier upper, Bezier lower, double form)
    {
        // The two outer arcs meet at real vertices. Near-circular spline walls
        // can change arclength along one side while staying inside the radial
        // tolerance. Walk both complete sides in outline order and bound each
        // chord, including its interior, independently of station spacing.
        int first = 0, last = 0;
        for (int i = 1; i < outer.Count; i++)
        {
            if ((outer[i] - upper.A).Length < (outer[first] - upper.A).Length) first = i;
            if ((outer[i] - upper.D).Length < (outer[last] - upper.D).Length) last = i;
        }
        if (first != last && (outer[first] - upper.A).Length <= form && (outer[last] - upper.D).Length <= form)
        {
            double r = (upper.A - upper.Center).Length, s = (lower.A - lower.Center).Length;
            for (int step = -1; step <= 1; step += 2)
                if (CircularWall(outer, first, step, last, upper.Center, r, form)
                    && CircularWall(outer, last, step, first, lower.Center, s, form)) return true;
        }
        var model = new List<P>();
        foreach (Bezier arc in new Bezier[] { upper, lower })
        {
            double radius = (arc.A - arc.Center).Length;
            int count = ArcIntervals(radius, arc.Sweep, 0.08 * form);
            if (count == 0) return false;
            for (int i = 0; i < count; i++) model.Add(arc.At((double)i / count));
        }
        if ((SignedArea(model) > 0) == (SignedArea(outer) > 0)) model.Reverse();
        var a = new OffsetLoop(new List<P>(outer)); var b = new OffsetLoop(model);
        double phase = MatchPhase(a, b), limit = 0.92 * form;
        foreach (double s in a.Lengths) if ((a.At(s / a.Total) - b.At(phase - s / a.Total)).Length > limit) return false;
        foreach (double s in b.Lengths) if ((b.At(s / b.Total) - a.At(phase - s / b.Total)).Length > limit) return false;
        return true;
    }
    // At height t the two distances to circular walls are equal on a hyperbola.
    // The same formula covers a corner treated as a circle of zero radius.
    private sealed class WallBisector
    {
        internal P Middle, Along, Across;
        internal double A, B;
        internal WallBisector(P first, double r, P second, double s)
        {
            P delta = second - first; Along = delta.Unit(); Across = new P(-Along.Y, Along.X);
            Middle = first + delta * 0.5; A = (r - s) * 0.5;
            B = Math.Sqrt(P.Dot(delta, delta) * 0.25 - A * A);
        }
        internal P At(double t)
        { return Middle + Across * t + Along * (A * Math.Sqrt(1 + (t / B) * (t / B))); }
        private P Tangent(double t)
        { return Across + Along * (A * t / (B * Math.Sqrt(B * B + t * t))); }
        internal void Append(List<Bezier> path, P first, P last, double tol)
        {
            if (Math.Abs(A) < tol * 1e-6) { path.Add(new Bezier { A = first, D = last, Line = true }); return; }
            double t0 = P.Dot(first - Middle, Across), t1 = P.Dot(last - Middle, Across);
            // Cubic Hermite error <= max(|f''''|)*dt^4/384, with |f''''| <= 3*|A|/B^4.
            double maxStep = B * Math.Pow(128 * tol / Math.Abs(A), 0.25);
            double intervals = Math.Ceiling(Math.Abs(t1 - t0) / maxStep);
            if (!(intervals <= 10000)) throw new InvalidOperationException("Недостаточное разрешение для стыка круговых стенок.");
            int count = Math.Max(1, (int)intervals);
            double step = (t1 - t0) / count; P p = first;
            for (int i = 0; i < count; i++)
            {
                double t = t0 + i * step; P q = i + 1 == count ? last : At(t + step);
                path.Add(new Bezier { A = p, B = p + Tangent(t) * (step / 3), C = q - Tangent(t + step) * (step / 3), D = q });
                p = q;
            }
        }
    }
    private static bool JoinedCircularBands(Region region, double tolerance, Result result)
    {
        if (region.Loops.Count != 3) return false;
        double half = StripHalfWidth(region, tolerance), form = half * 0.05;
        if (half == 0) return false;
        P[] center = new P[2]; double[] radius = new double[2];
        for (int i = 0; i < 2; i++)
        {
            List<P> hole = region.Loops[i + 1]; double area;
            center[i] = AreaCenter(hole, out area); radius[i] = Math.Sqrt(Math.Abs(area) / (2 * Math.PI));
            if (hole.Count < 8 || radius[i] <= 4 * tolerance || !CircularWall(hole, 0, 1, 0, center[i], radius[i], form)) return false;
        }
        P along = (center[1] - center[0]).Unit(), normal = new P(-along.Y, along.X);
        double distance = (center[1] - center[0]).Length, r = radius[0] + 2 * half, s = radius[1] + 2 * half;
        if (distance <= radius[0] + radius[1] + 4 * tolerance || distance >= r + s - form) return false;
        double x = (distance * distance + (r - s) * (r + s)) / (2 * distance);
        if (x <= 0 || x >= distance || x >= r) return false;
        double y = Math.Sqrt((r - x) * (r + x)); P middle = center[0] + along * x;
        P plus = middle + normal * y, minus = middle - normal * y;
        if (!OutlineOfBowls(region.Loops[0], ExposedArc(center[0], plus, minus, along * -1),
            ExposedArc(center[1], minus, plus, along), form)) return false;
        var bridge = new WallBisector(center[0], radius[0], center[1], radius[1]);
        Func<double, double> residual = delegate (double height)
        {
            P p = bridge.At(height);
            return (p - plus).Length - ((p - center[0]).Length - radius[0]);
        };
        double lo = 0, hi = y;
        if (residual(lo) <= 0 || residual(hi) >= 0) return false;
        for (int i = 0; i < 55; i++)
        {
            double mid = (lo + hi) * 0.5;
            if (residual(mid) > 0) lo = mid; else hi = mid;
        }
        P high = bridge.At((lo + hi) * 0.5), low = bridge.At(-(lo + hi) * 0.5);
        var candidate = new Result();
        for (int i = 0; i < 2; i++)
        {
            P c = center[i];
            P highArc = c + (plus - c).Unit() * (radius[i] + half), lowArc = c + (minus - c).Unit() * (radius[i] + half);
            var path = new List<Bezier>();
            new WallBisector(c, radius[i], plus, 0).Append(path, high, highArc, tolerance * 0.1);
            path.Add(ExposedArc(c, highArc, lowArc, c - center[1 - i]));
            new WallBisector(c, radius[i], minus, 0).Append(path, lowArc, low, tolerance * 0.1);
            candidate.AddPath(path, false);
        }
        var crossbar = new List<Bezier>(); bridge.Append(crossbar, high, low, tolerance * 0.1);
        candidate.AddPath(crossbar, false);
        // The three branches share the same two nodes. CAM routing chooses the
        // through path and clearances in the same way as for other junctions.
        foreach (List<Bezier> path in candidate.Curves) result.AddPath(path, false);
        result.WallReconstruction = true;
        return true;
    }
    private static Bezier TangentArc(P start, P end, P direction)
    {
        P chord = end - start, normal = new P(-direction.Y, direction.X);
        double rise = P.Dot(chord, normal), length = chord.Length;
        if (length == 0) return null;
        if (Math.Abs(rise) < length * 1e-8)
            return P.Dot(chord, direction) > 0 ? new Bezier { A = start, D = end, Line = true } : null;
        double signedRadius = P.Dot(chord, chord) / (2 * rise);
        P center = start + normal * signedRadius, u = start - center, v = end - center;
        double angle = Math.Atan2(P.Cross(u, v), P.Dot(u, v));
        if (signedRadius * angle < 0) angle += Math.Sign(signedRadius) * 2 * Math.PI;
        if (Math.Abs(angle) > 1.75 * Math.PI) return null;
        var arc = Bezier.Circular(center, start, angle); arc.D = end; return arc;
    }
    private static int ArcIntervals(double radius, double sweep, double sagitta)
    {
        double angle = 4 * Math.Asin(Math.Sqrt(Math.Min(1, sagitta / (2 * radius))));
        double intervals = Math.Ceiling(Math.Abs(sweep) / Math.Min(angle, Math.PI / 2));
        return intervals >= 0 && intervals <= 10000 ? Math.Max(1, (int)intervals) : 0;
    }
    private static bool CertifiedArcs(List<P> measured, List<Bezier> curves, double tolerance)
    {
        var points = new List<P> { curves[0].A };
        foreach (Bezier c in curves)
        {
            int count = 1;
            if (c.Sweep != 0)
            {
                double r = (c.A - c.Center).Length;
                count = ArcIntervals(r, c.Sweep, tolerance * 0.08);
                if (count == 0) return false;
            }
            for (int i = 1; i <= count; i++) points.Add(c.At((double)i / count));
        }
        double[] a = Stations(points), b = Stations(measured);
        return MatchesStations(points, a, measured, b, tolerance * 0.92) && MatchesStations(measured, b, points, a, tolerance * 0.92);
    }
    private static List<Bezier> TangentSpan(List<P> p, P start, P end, double tolerance)
    {
        P a = p[0], b = p[p.Count - 1], chord = b - a;
        Bezier arc = TangentArc(a, b, start);
        if (arc != null && P.Dot(arc.EndTangent(), end) > 1 - 1e-10)
        {
            var single = new List<Bezier> { arc };
            if (CertifiedArcs(p, single, tolerance)) return single;
        }
        // Equal tangent distances give the join of two circular arcs with a
        // common tangent (a biarc). Endpoints and the two prescribed tangents are exact.
        double length2 = P.Dot(chord, chord), c = 2 * (1 - P.Dot(start, end)), d = P.Dot(chord, start + end);
        double divisor = d + Math.Sqrt(Math.Max(0, d * d + c * length2));
        if (divisor <= chord.Length * 1e-8) return null;
        P join = a + (chord + (start - end) * (length2 / divisor)) * 0.5;
        Bezier left = TangentArc(a, join, start), reverse = TangentArc(b, join, end * -1);
        if (left == null || reverse == null) return null;
        Bezier right = reverse.Reversed();
        if (P.Dot(left.EndTangent(), right.StartTangent()) < 1 - 1e-9) return null;
        var pair = new List<Bezier> { left, right };
        return CertifiedArcs(p, pair, tolerance) ? pair : null;
    }
    private static bool GuidedLine(Bezier line, List<StraightAxis> guides, double tolerance)
    {
        if (!line.Line) return false;
        foreach (StraightAxis guide in guides)
            if ((line.A - guide.Project(line.A)).Length <= tolerance && (line.D - guide.Project(line.D)).Length <= tolerance
                && guide.Outside((line.A + line.D) * 0.5) <= guide.Radius) return true;
        return false;
    }
    private static List<Bezier> SmoothProfile(List<P> p, List<Bezier> path, List<int> starts,
        HashSet<int> corners, List<StraightAxis> guides, bool closed, double tolerance, double splineTolerance)
    {
        var first = new P[path.Count]; var last = new P[path.Count]; var fixedLine = new bool[path.Count];
        for (int i = 0; i < path.Count; i++)
        {
            first[i] = path[i].StartTangent(); last[i] = path[i].EndTangent();
            fixedLine[i] = GuidedLine(path[i], guides, tolerance * 1.5);
        }
        for (int i = closed ? 0 : 1; i < path.Count; i++)
        {
            int prev = (i + path.Count - 1) % path.Count;
            if (corners.Contains(starts[i]) || P.Dot(last[prev], first[i]) < 0.94 || (fixedLine[i] && fixedLine[prev])) continue;
            P tangent = fixedLine[i] ? first[i] : fixedLine[prev] ? last[prev] : (last[prev] + first[i]).Unit();
            last[prev] = tangent; first[i] = tangent;
        }
        var output = new List<Bezier>();
        for (int i = 0; i < path.Count; i++)
        {
            Bezier c = path[i];
            if (P.Dot(c.StartTangent(), first[i]) > 1 - 1e-10 && P.Dot(c.EndTangent(), last[i]) > 1 - 1e-10)
            { output.Add(c); continue; }
            List<P> span = p.GetRange(starts[i], starts[i + 1] - starts[i] + 1);
            List<Bezier> curves = TangentSpan(span, first[i], last[i], tolerance);
            if (curves == null)
            {
                // Keep the measured smooth junction even on a noncircular font.
                // Fit a cubic to the same stations and demand the prescribed end tangents.
                var limits = new double[span.Count - 1];
                for (int j = 0; j < limits.Length; j++) limits[j] = Math.Min(tolerance, splineTolerance);
                curves = new List<Bezier>();
                try { FitRange(span, 0, span.Count - 1, first[i], last[i] * -1, Math.Min(splineTolerance, tolerance), limits, null, curves, 0, false, true); }
                catch (InvalidOperationException) { return null; }
                if (curves.Count == 0 || P.Dot(curves[0].StartTangent(), first[i]) < 1 - 1e-7
                    || P.Dot(curves[curves.Count - 1].EndTangent(), last[i]) < 1 - 1e-7) return null;
            }
            output.AddRange(curves);
        }
        return output;
    }
    private struct ProfileCut
    {
        internal P Point;
        internal int Edge;
    }
    // Intersect a transverse station with the outline. The half-open convention
    // counts a vertex on the station once when the edge crosses it.
    private static bool CutProfile(List<P> loop, P center, P along, P normal, double station,
        out ProfileCut high, out ProfileCut low)
    {
        high = new ProfileCut(); low = new ProfileCut(); int count = 0;
        for (int i = 0; i < loop.Count; i++)
        {
            P a = loop[i], b = loop[(i+1)%loop.Count];
            double x = P.Dot(a-center, along), y = P.Dot(b-center, along);
            if ((x > station) == (y > station)) continue;
            var hit = new ProfileCut { Point = a + (b-a)*((station-x)/(y-x)), Edge = i };
            if (count == 0) high = hit; else if (count == 1) low = hit; else return false;
            count++;
        }
        if (count != 2) return false;
        if (P.Dot(high.Point-low.Point, normal) < 0) { ProfileCut swap = high; high = low; low = swap; }
        return true;
    }
    private static List<P> CutPath(List<P> loop, ProfileCut from, ProfileCut to, int step)
    {
        var path = new List<P> { from.Point };
        int i = step > 0 ? (from.Edge+1)%loop.Count : from.Edge;
        int last = step > 0 ? to.Edge : (to.Edge+1)%loop.Count;
        for (;; i = (i+step+loop.Count)%loop.Count)
        {
            path.Add(loop[i]); if (i == last) break;
        }
        path.Add(to.Point); return path;
    }
    private static double[] Stations(List<P> path)
    {
        var s = new double[path.Count];
        for (int i = 1; i < path.Count; i++) s[i] = s[i-1] + (path[i]-path[i-1]).Length;
        return s;
    }
    private static bool MatchesStations(List<P> a, double[] sa, List<P> b, double[] sb, double error)
    {
        double ratio = sb[b.Count-1]/sa[a.Count-1]; int j = 0;
        for (int i = 0; i < a.Count; i++)
        {
            double t = sa[i]*ratio;
            while (j+2 < b.Count && sb[j+1] <= t) j++;
            double span = sb[j+1]-sb[j];
            P q = span > 0 ? b[j]+(b[j+1]-b[j])*((t-sb[j])/span) : b[j+1];
            if ((q-a[i]).Length > error) return false;
        }
        return true;
    }
    private static bool MatchesBowl(List<P> body, P center, P forward, P normal, double radius, double halfWidth,
        double cut, double form)
    {
        double outside = radius+halfWidth;
        double sweep = 2*Math.PI-Math.Acos((radius-halfWidth)/outside);
        // Reserve part of the form allowance for the sagitta between reference
        // stations. Both polylines are linear between consecutive paired stations.
        double chordError = form*0.05;
        double maxAngle = 4*Math.Asin(Math.Sqrt(chordError/(2*outside)));
        double intervals = Math.Ceiling(sweep/maxAngle);
        // A matching polygon needs comparable resolution. Decline an extremely thin
        // band before allocating a reference finer than the project sampling budget.
        if (intervals > 10000) return false;
        int count = (int)intervals;
        var model = new List<P> { center+forward*cut+normal*outside };
        for (int i = 0; i <= count; i++)
        {
            double a = sweep*i/count;
            model.Add(center + (normal*Math.Cos(a)-forward*Math.Sin(a))*outside);
        }
        model.Add(center+forward*cut+normal*(radius-halfWidth));
        double[] s = Stations(body), t = Stations(model);
        return MatchesStations(body,s,model,t,form-chordError) && MatchesStations(model,t,body,s,form-chordError);
    }
    // Font splines need not be exact conics. Prove a swept circular stroke
    // against the complete, ordered measured profile before replacing its medial junction.
    private static bool MeasuredTangentReturn(Region region, double tolerance, Result result)
    {
        if (region.Loops.Count != 2) return false;
        List<P> outer = region.Loops[0], hole = region.Loops[1];
        if (hole.Count < 8) return false;
        double area2;
        P center = AreaCenter(hole,out area2);
        if (!InLoop(hole,center)) return false;
        double inner = Math.Sqrt(Math.Abs(area2)/(2*Math.PI));
        P far = outer[0]; foreach (P p in outer) if ((p-center).Length > (far-center).Length) far = p;
        P guess = (far-center).Unit(), transverse = new P(-guess.Y,guess.X);
        double back = 0;
        foreach (P p in outer) back = Math.Max(back, P.Dot(center-p,guess));
        double estimatedHalf = (back-inner)*0.5, exposed = (far-center).Length-back-1.25*estimatedHalf;
        if (estimatedHalf < 4*tolerance || exposed <= estimatedHalf) return false;
        ProfileCut a0,b0,a1,b1;
        if (!CutProfile(outer,center,guess,transverse,back+0.2*exposed,out a0,out b0)
            || !CutProfile(outer,center,guess,transverse,back+0.8*exposed,out a1,out b1)) return false;
        // Even an oblique cut through parallel walls has its midpoint on their axis.
        P middle = (a0.Point+b0.Point)*0.5, dir = ((a1.Point+b1.Point)*0.5-middle).Unit();
        double firstHalf = Math.Abs(P.Cross(dir,a0.Point-b0.Point))*0.5;
        double secondHalf = Math.Abs(P.Cross(dir,a1.Point-b1.Point))*0.5;
        double halfWidth = (firstHalf+secondHalf)*0.5;
        double form = halfWidth*0.05; // 2.5% of the full measured stroke width
        if (halfWidth < 4*tolerance || Math.Abs(firstHalf-secondHalf) > form) return false;
        var axis = new StraightAxis { Origin = middle, Direction = dir, Radius = halfWidth };
        axis.Sides.Add(new Segment(a0.Point,a1.Point)); axis.Sides.Add(new Segment(b0.Point,b1.Point));
        P join = axis.Project(center), normal = (join-center).Unit();
        double radius = (join-center).Length;
        if (radius-halfWidth <= 4*tolerance || Math.Abs(radius-halfWidth-inner) > form
            || !CircularWall(hole,0,1,0,center,radius-halfWidth,form)) return false;
        double tipStation = 0;
        foreach (P p in outer) tipStation = Math.Max(tipStation,P.Dot(p-center,dir));
        double cut = tipStation-1.55*halfWidth;
        if (cut <= 2*Math.Sqrt(radius*halfWidth)+form) return false;
        ProfileCut high, low;
        if (!CutProfile(outer,center,dir,normal,cut,out high,out low)) return false;
        int step = P.Dot(outer[high.Edge]-center,dir) <= cut ? -1 : 1;
        var cap = CutPath(outer,high,low,-step);
        if (!SingleCap(cap,0,1,cap.Count-1,join,dir,normal,halfWidth,form)) return false;
        if (!MatchesBowl(CutPath(outer,high,low,step),center,dir,normal,radius,halfWidth,cut,form)) return false;

        axis.Low = axis.Parameter(join); axis.High = axis.Low+tipStation;
        Bezier stem = TangentStem(region,axis,join,dir,tolerance);
        if (stem == null) return false;
        Bezier circle = Bezier.Circular(center,join,Math.Sign(P.Cross(dir,normal))*2*Math.PI);
        result.AddPath(new List<Bezier> { stem,circle },false); result.WallReconstruction = true;
        return true;
    }
    private static bool CircularWall(List<P> loop, int first, int step, int last, P center, double radius, double tolerance)
    {
        int i = first; double turn = 0, travel = 0;
        do
        {
            int next = (i + step + loop.Count) % loop.Count;
            P a = loop[i] - center, b = loop[next] - center;
            // The chord midpoint can be well inside the circle even if both
            // vertices lie on it. Check the whole chord against the radial band.
            if (a.Length > radius + tolerance || b.Length > radius + tolerance
                || (Closest(loop[i], loop[next], center) - center).Length < radius - tolerance) return false;
            double angle = Math.Atan2(P.Cross(a,b), P.Dot(a,b));
            turn += angle; travel += Math.Abs(angle); i = next;
        } while (i != last);
        double sweep = Math.Abs(turn), angularTolerance = tolerance / radius;
        if (first == last && Math.Abs(sweep - 2*Math.PI) > angularTolerance) return false;
        return sweep > Math.PI && sweep <= 2*Math.PI + angularTolerance && travel - sweep <= angularTolerance;
    }
    private static int TangentWall(List<P> loop, StraightAxis axis, P join, P normal, double offset, double tolerance)
    {
        int best = -1; double longest = 0;
        for (int i = 0; i < loop.Count; i++)
        {
            P a = loop[i], b = loop[(i+1)%loop.Count];
            if ((b-a).Length > longest && axis.Supports(a,b) && Math.Abs(P.Dot(a-join,normal)-offset) <= tolerance
                && Math.Abs(P.Dot(b-join,normal)-offset) <= tolerance) { longest = (b-a).Length; best = i; }
        }
        return best;
    }
    private static bool SingleCap(List<P> loop, int first, int step, int last, P join, P forward, P normal, double halfWidth, double tolerance, double maximumDepth = 0)
    {
        double a = P.Dot(loop[first]-join,forward), b = P.Dot(loop[last]-join,forward);
        double depth = maximumDepth > 0 ? maximumDepth : 2 * halfWidth;
        double side = halfWidth, peak = a, descending = double.MaxValue;
        for (int i = first; ; i = (i + step + loop.Count) % loop.Count)
        {
            P p = loop[i]-join; double x = P.Dot(p,forward), y = P.Dot(p,normal);
            if (y > side+tolerance || y < -halfWidth-tolerance || x < Math.Min(a,b)-tolerance
                || x > Math.Max(a, b) + depth + tolerance || x > descending+tolerance) return false;
            side = Math.Min(side,y); peak = Math.Max(peak,x);
            if (x < peak-tolerance) descending = Math.Min(descending,x);
            if (i == last) return true;
        }
    }
    // Apply the same end convention to both reconstruction engines, BEFORE splitting
    // junctions for CAM. Only degree-one ends are physical terminals of the engraving.
    private static void InsetTerminals(List<Stroke> strokes, Region region, List<StraightAxis> axes, double tolerance)
    {
        var ends = new List<P>();
        foreach (Stroke s in strokes) { ends.Add(s.Points[0]); ends.Add(s.Points[s.Points.Count - 1]); }
        for (int n = 0; n < strokes.Count; n++)
        {
            Stroke s = strokes[n]; if (s.Closed) continue;
            var p = new List<P>(s.Points); double start = 0, finish = 0;
            for (int end = 0; end < 2; end++)
            {
                int degree = 0; P tip = ends[2 * n + end];
                foreach (P q in ends) if ((q - tip).Length <= tolerance * 0.01) degree++;
                if (degree != 1) continue;
                var oriented = new List<P>(p); if (end == 1) oriented.Reverse();
                double limit = 0;
                for (int i = 1; i < oriented.Count; i++)
                {
                    limit += (oriented[i] - oriented[i - 1]).Length;
                    int original = end == 0 ? i : p.Count - 1 - i;
                    bool measuredCorner = false;
                    foreach (P corner in s.MeasuredCorners) if ((corner - oriented[i]).Length <= tolerance * 0.01) measuredCorner = true;
                    if (s.Corners.Contains(original) && (measuredCorner || IsWallCorner(oriented[i], axes, region, tolerance))) break;
                }
                double inset = TerminalInset(oriented, limit, axes, region, tolerance);
                if (end == 0) start = inset; else finish = inset;
            }
            double total = 0; foreach (double length in PathLengths(p)) total += length;
            if (total - start - finish <= tolerance * 0.02)
                throw new InvalidOperationException("Штрих слишком короткий для отступов на половину его ширины. Кривые не созданы.");
            P unused; P first = PathPoint(p, start, out unused), last;
            var reverse = new List<P>(p); reverse.Reverse(); last = PathPoint(reverse, finish, out unused);
            var output = new List<P> { first }; var corners = new HashSet<int>(); double distance = 0;
            for (int i = 0; i < p.Count; i++)
            {
                if (i > 0) distance += (p[i] - p[i - 1]).Length;
                if (distance > start + tolerance * 0.001 && distance < total - finish - tolerance * 0.001)
                { output.Add(p[i]); if (s.Corners.Contains(i)) corners.Add(output.Count - 1); }
            }
            output.Add(last);
            for (int i = 1; i < output.Count; i++)
                if (!region.SegmentInside(output[i - 1], output[i], tolerance))
                    throw new InvalidOperationException("Отступ конца штриха выходит за выбранную грань.");
            s.Points.Clear(); s.Points.AddRange(output); s.Corners.Clear();
            foreach (int corner in corners) s.Corners.Add(corner);
        }
    }
    private static IEnumerable<double> PathLengths(List<P> path)
    { for (int i = 1; i < path.Count; i++) yield return (path[i] - path[i - 1]).Length; }
    private static bool IsWallCorner(P point, List<StraightAxis> axes, Region region, double tolerance)
    {
        for (int i = 0; i < axes.Count; i++) for (int j = i + 1; j < axes.Count; j++)
        { P corner; if (SharpIntersection(axes[i], axes[j], region, tolerance, out corner) && (corner - point).Length <= tolerance) return true; }
        return false;
    }
    // Positive distance trims the existing centerline; negative distance extends its
    // terminal tangent. An already inset medial endpoint is never shortened twice.
    private static P PathPoint(List<P> path, double distance, out P inward)
    {
        for (int i = 1; i < path.Count; i++)
        {
            P v = path[i] - path[i - 1]; double length = v.Length;
            if (length <= 1e-20) continue;
            if (distance <= length || i == path.Count - 1)
            { inward = v * (1 / length); return path[i - 1] + inward * distance; }
            distance -= length;
        }
        throw new InvalidOperationException("Вырожденный конец штриха.");
    }
    private struct WallHits
    {
        internal double Positive, Negative;
        internal P PositiveWall, NegativeWall;
        internal bool Both { get { return Positive < double.MaxValue && Negative < double.MaxValue; } }
    }
    private static WallHits CrossSection(P p, P direction, Region region, double epsilon)
    {
        var hits = new WallHits { Positive = double.MaxValue, Negative = double.MaxValue };
        foreach (Segment edge in region.Edges)
        {
            P side = edge.B - edge.A;
            double det = P.Cross(direction, side);
            if (Math.Abs(det) <= side.Length * 1e-12) continue;
            P from = edge.A - p;
            double u = P.Cross(from, direction) / det;
            if (u < -1e-9 || u > 1 + 1e-9) continue;
            double t = P.Cross(from, side) / det;
            if (t > epsilon && t < hits.Positive) { hits.Positive = t; hits.PositiveWall = side; }
            if (t < -epsilon && -t < hits.Negative) { hits.Negative = -t; hits.NegativeWall = side; }
        }
        return hits;
    }
    private static double RayBoundary(P p, P direction, Region region, double epsilon)
    { return CrossSection(p,direction,region,epsilon).Positive; }
    private static double TerminalInset(List<P> path, double limit, List<StraightAxis> axes, Region region, double tolerance)
    {
        P inward; PathPoint(path, 0, out inward); StraightAxis wall = null; double best = double.MaxValue;
        foreach (StraightAxis a in axes)
        {
            double score = (a.Project(path[0]) - path[0]).Length;
            P unused; P probe = PathPoint(path, Math.Min(limit * 0.5, a.Radius * 2), out unused);
            if (score < Math.Max(tolerance * 2, a.Radius * 0.8) && (a.Project(probe) - probe).Length < tolerance * 2
                && a.Outside(path[0]) < a.Radius * 2 && score < best) { best = score; wall = a; }
        }
        double epsilon = tolerance * 0.001;
        double tangentSpan = region.Distance(path[0]) * 0.25;
        Func<double, double> clearance = delegate(double distance)
        {
            P direction; P p = PathPoint(path, distance, out direction);
            if (!region.Inside(p)) return -1;
            if (wall != null) direction = wall.Direction * (P.Dot(inward, wall.Direction) < 0 ? -1 : 1);
            else if (distance > 0 && distance < limit)
            {
                // A curved ridge is sampled as a polyline. Its single-segment tangent
                // jumps at a vertex and can jump over the half-width solution.
                double span = Math.Min(tangentSpan, Math.Min(distance, limit - distance));
                if (span > epsilon)
                {
                    P unused;
                    P chord = PathPoint(path, distance + span, out unused) - PathPoint(path, distance - span, out unused);
                    if (chord.Length > epsilon) direction = chord.Unit();
                }
            }
            P normal = new P(-direction.Y, direction.X);
            double radius;
            if (wall != null)
            {
                // Intersect the supporting side walls, not the oblique terminal cap.
                // This also measures local width for slightly tapered straight strokes.
                double positive = double.MaxValue, negative = double.MaxValue;
                foreach (Segment side in wall.Sides)
                {
                    P v = side.B - side.A; double d = P.Cross(normal, v);
                    if (Math.Abs(d) < v.Length * 0.5) continue;
                    double t = P.Cross(side.A - p, v) / d;
                    if (t > 0) positive = Math.Min(positive, t); else negative = Math.Min(negative, -t);
                }
                if (positive == double.MaxValue || negative == double.MaxValue)
                    throw new InvalidOperationException("Не найдены обе стенки у конца штриха.");
                radius = (positive + negative) * 0.5;
            }
            else
            {
                WallHits hits = CrossSection(p, normal, region, epsilon);
                if (!hits.Both) throw new InvalidOperationException("Не найдены обе стенки у конца штриха.");
                radius = (hits.Positive + hits.Negative) * 0.5;
            }
            double forward = RayBoundary(p, direction * -1, region, epsilon);
            if (!(radius > epsilon) || double.IsInfinity(radius) || radius == double.MaxValue || forward == double.MaxValue)
                throw new InvalidOperationException("Не удалось измерить местную ширину у конца штриха.");
            return forward - radius;
        };
        double f = clearance(0), low = 0, high = 0;
        if (Math.Abs(f) <= epsilon) return 0;
        double step = Math.Max(tolerance, Math.Min(region.Distance(path[0]) + Math.Abs(f), limit) / 8);
        if (f > 0)
        {
            // Search outward only as far as the first boundary of this same terminal.
            double reach = RayBoundary(path[0], inward * -1, region, epsilon);
            low = -reach;
            if (reach == double.MaxValue) throw new InvalidOperationException("Не найден торец штриха.");
        }
        else
        {
            double maximum = limit - epsilon;
            for (high = Math.Min(step, maximum); high < maximum && clearance(high) < 0; high = Math.Min(high + step, maximum)) { }
            if (high <= 0 || clearance(high) < 0)
                throw new TerminalSetbackException();
        }
        for (int i = 0; i < 50; i++)
        { double mid = (low + high) * 0.5; if (clearance(mid) < 0) low = mid; else high = mid; }
        double inset = (low + high) * 0.5;
        if (Math.Abs(clearance(inset)) > tolerance)
            throw new InvalidOperationException("Не удалось выдержать отступ на половину ширины у конца штриха.");
        return inset;
    }
    private static bool SquareDot(Region region, double tolerance, out Circle circle)
    {
        circle = null; if (region.Loops.Count != 1) return false;
        var p = new List<P>(region.Loops[0]); bool changed = true;
        while (changed && p.Count > 4)
        {
            changed = false;
            for (int i = p.Count - 1; i >= 0 && p.Count > 4; i--)
                if ((p[i] - Closest(new Segment(p[(i + p.Count - 1) % p.Count], p[(i + 1) % p.Count]), p[i])).Length <= tolerance * 0.01)
                { p.RemoveAt(i); changed = true; }
        }
        if (p.Count != 4) return false;
        P a = p[1] - p[0], b = p[2] - p[1], c = p[3] - p[2], d = p[0] - p[3];
        // A compact square/near-square parallelogram, including the shear of italic
        // text. A long dash, a triangular serif and a counter are not punctuation.
        double min = Math.Min(Math.Min(a.Length, b.Length), Math.Min(c.Length, d.Length));
        double max = Math.Max(Math.Max(a.Length, b.Length), Math.Max(c.Length, d.Length));
        if (min <= tolerance * 8 || max > min * 1.25 || Math.Abs(P.Dot(a.Unit(), b.Unit())) > 0.45
            || (a + c).Length > min * 0.02 || (b + d).Length > min * 0.02
            || P.Cross(a, b) * P.Cross(b, c) <= 0 || P.Cross(c, d) * P.Cross(d, a) <= 0) return false;
        P center = (p[0] + p[1] + p[2] + p[3]) * 0.25;
        double halfWidth = region.Distance(center);
        if (!region.Inside(center) || halfWidth <= tolerance * 4) return false;
        circle = new Circle { Center = center, Radius = halfWidth * 0.5 }; return true;
    }
    private static P AreaCenter(List<P> loop, out double area2)
    {
        P origin = loop[0], sum = new P(); area2 = 0;
        for (int i = 0; i < loop.Count; i++)
        {
            P a = loop[i]-origin, b = loop[(i+1)%loop.Count]-origin; double cross = P.Cross(a,b);
            sum += (a+b)*cross; area2 += cross;
        }
        return area2 == 0 ? origin : origin+sum*(1/(3*area2));
    }
    private static bool RoundDot(Region region, double tolerance, out Circle circle)
    {
        circle = null; if (region.Loops.Count != 1) return false;
        List<P> loop = region.Loops[0]; double area2; P center = AreaCenter(loop,out area2);
        if (Math.Abs(3*area2) < 1e-20) return false;
        double r = 0; foreach (P p in loop) r += (p - center).Length; r /= loop.Count;
        if (r < tolerance * 4 || !region.Inside(center)) return false;
        // Imported outline fonts often encode punctuation as a slightly oval spline.
        // Accept compact near-circles by dimensionless shape tests, independently of CAM
        // tolerance. Elongated marks, polygons and counters remain ordinary geometry.
        bool nearCircle = loop.Count >= 16 && 4 * Math.PI * region.Area / (region.Perimeter * region.Perimeter) >= 0.985;
        // The arithmetic mean of vertex radii is biased by adaptive spline sampling.
        // Test a near-circle against its area radius: subdividing a boundary segment
        // cannot change this radius, the area centroid or the accepted shape envelope.
        double areaRadius = Math.Sqrt(region.Area / Math.PI), referenceRadius = nearCircle ? areaRadius : r;
        double radialLimit = nearCircle ? Math.Max(tolerance * 0.5, areaRadius * 0.08) : tolerance * 0.5;
        bool exactCircle = true;
        foreach (P p in loop)
        {
            double radius = (p - center).Length;
            if (Math.Abs(radius - referenceRadius) > radialLimit) return false;
            if (Math.Abs(radius - r) > tolerance * 0.5) exactCircle = false;
        }
        // Check segment midpoints as well: vertices of a polygon alone may lie on a circle.
        foreach (Segment e in region.Edges) if (Math.Abs(((e.A + e.B) * 0.5 - center).Length - referenceRadius) > Math.Max(tolerance, radialLimit)) return false;
        // The requested convention for a round punctuation mark: path diameter = face diameter / 2.
        circle = new Circle { Center = center, Radius = (exactCircle ? r : areaRadius) / 2 }; return true;
    }
    private static void CheckTopology(List<Node> nodes, int holes)
    {
        HashSet<int> visited = new HashSet<int>(); int components = 0, edges = 0, vertices = 0;
        for (int i = 0; i < nodes.Count; i++) if (nodes[i].Links.Count > 0)
        {
            vertices++; edges += nodes[i].Links.Count;
            if (visited.Contains(i)) continue;
            components++; Queue<int> queue = new Queue<int>(); queue.Enqueue(i); visited.Add(i);
            while (queue.Count > 0) foreach (int next in nodes[queue.Dequeue()].Links) if (visited.Add(next)) queue.Enqueue(next);
        }
        if (components > 1 || (components == 1 && edges / 2 - vertices + components != holes))
            throw new InvalidOperationException("Средняя линия потеряла связность или замкнутый контур. Изменения не выполняются.");
    }
    private static List<P> Sample(Region region, double step)
    {
        List<P> result = new List<P>();
        foreach (List<P> loop in region.Loops)
        {
            // Uniform spacing along the whole loop avoids a different sampling phase on every tiny STEP edge.
            double length = 0; for (int i = 0; i < loop.Count; i++) length += (loop[(i + 1) % loop.Count] - loop[i]).Length;
            int count = Math.Max(8, (int)Math.Ceiling(length / step));
            if (result.Count + count > 10000) throw new InvalidOperationException("Контур слишком большой для расчёта средней линии за один запуск.");
            int edge = 0; double before = 0, edgeLength = (loop[1] - loop[0]).Length;
            for (int j = 0; j < count; j++)
            {
                double distance = length * j / count;
                while (edge + 1 < loop.Count && before + edgeLength < distance)
                { before += edgeLength; edge++; edgeLength = (loop[(edge + 1) % loop.Count] - loop[edge]).Length; }
                result.Add(loop[edge] + (loop[(edge + 1) % loop.Count] - loop[edge]) * (edgeLength > 0 ? (distance - before) / edgeLength : 0));
            }
        }
        return result;
    }
    private static List<Triangle> Delaunay(List<P> points)
    {
        int count = points.Count;
        List<P> all = new List<P>(points); all.Add(new P(-32, -16)); all.Add(new P(32, -16)); all.Add(new P(0, 32));
        List<Triangle> triangles = new List<Triangle>(); triangles.Add(new Triangle(count, count + 1, count + 2, all));
        int[] order = new int[count]; for (int i = 0; i < count; i++) order[i] = i;
        Random random = new Random(82371);
        for (int i = count - 1; i > 0; i--) { int j = random.Next(i + 1), swap = order[i]; order[i] = order[j]; order[j] = swap; }
        foreach (int index in order)
        {
            Dictionary<Pair, int> boundary = new Dictionary<Pair, int>();
            for (int i = triangles.Count - 1; i >= 0; i--)
            {
                Triangle t = triangles[i]; P d = all[index] - t.Center;
                if (P.Dot(d, d) > t.R2 + 1e-13) continue;
                foreach (Pair edge in t.Sides()) { int n; boundary.TryGetValue(edge, out n); boundary[edge] = n + 1; }
                triangles.RemoveAt(i);
            }
            foreach (KeyValuePair<Pair, int> entry in boundary) if (entry.Value == 1)
            {
                Triangle t = new Triangle(entry.Key.A, entry.Key.B, index, all);
                if (t.R2 >= 0) triangles.Add(t);
            }
        }
        triangles.RemoveAll(delegate(Triangle t) { return t.A >= count || t.B >= count || t.C >= count; });
        return triangles;
    }
    private static int Root(int[] parent, int a) { while (parent[a] != a) { parent[a] = parent[parent[a]]; a = parent[a]; } return a; }
    private static List<Node> MergeNearNodes(List<Node> nodes, double distance, Region region, bool junctionsOnly = false)
    {
        int[] parent = new int[nodes.Count]; for (int i = 0; i < parent.Length; i++) parent[i] = i;
        for (int i = 0; i < nodes.Count; i++) foreach (int j in nodes[i].Links)
            if ((!junctionsOnly || (nodes[i].Links.Count >= 3 && nodes[j].Links.Count >= 3)) && (nodes[i].Point - nodes[j].Point).Length <= distance)
                parent[Root(parent, j)] = Root(parent, i);
        Dictionary<int, int> ids = new Dictionary<int, int>(); List<Node> merged = new List<Node>(); List<int> counts = new List<int>();
        for (int i = 0; i < nodes.Count; i++)
        {
            int root = Root(parent, i), id;
            if (!ids.TryGetValue(root, out id)) { id = merged.Count; ids.Add(root, id); merged.Add(new Node()); counts.Add(0); }
            merged[id].Point = merged[id].Point + nodes[i].Point; counts[id]++;
        }
        for (int i = 0; i < merged.Count; i++) { merged[i].Point = merged[i].Point * (1.0 / counts[i]); merged[i].Radius = region.Distance(merged[i].Point); }
        for (int i = 0; i < nodes.Count; i++) foreach (int j in nodes[i].Links)
        {
            int a = ids[Root(parent, i)], b = ids[Root(parent, j)];
            if (a != b) merged[a].Links.Add(b);
        }
        return merged;
    }
    // The skeleton of a filleted end can contain two ridges into the flanks of
    // the same cap. Follow shrinking inscribed disks on a single convex wall
    // only. Between opposite stroke walls the two contacts face different ways.
    private static void PruneRoundedFlanks(List<Node> nodes, Region region, double step, double tolerance)
    {
        var rings = new List<List<P>>();
        foreach (List<P> loop in region.Loops)
        {
            var ring = new List<P>();
            for (int i = 0; i < loop.Count; i++)
                if ((loop[(i + 1) % loop.Count] - loop[i]).Length > 1e-12) ring.Add(loop[i]);
            rings.Add(ring);
        }
        var leaves = new Queue<int>();
        for (int i = 0; i < nodes.Count; i++) if (nodes[i].Links.Count == 1) leaves.Enqueue(i);
        while (leaves.Count > 0)
        {
            int tip = leaves.Dequeue();
            if (nodes[tip].Links.Count != 1) continue;
            int next = -1; foreach (int id in nodes[tip].Links) next = id;
            Node leaf = nodes[tip], root = nodes[next];
            if (root.Links.Count < 2) continue;
            P delta = leaf.Point - root.Point; double length = delta.Length;
            if (length == 0 || root.Radius - leaf.Radius < length * 0.30) continue;
            P outward = delta * (1 / length);
            // Sample inside the branch. At the shared node a third wall can also
            // touch the disk. The spacing of boundary samples bounds radial error.
            P p = leaf.Point - delta * 0.25;
            double radius = region.Distance(p);
            double error = Math.Min(tolerance, step * step / (4 * radius));
            if (!TouchesOneRoundedFlank(rings, p, radius, outward, error)) continue;
            leaf.Links.Clear(); root.Links.Remove(tip);
            if (root.Links.Count == 1) leaves.Enqueue(next);
        }
    }
    private static bool TouchesOneRoundedFlank(List<List<P>> rings, P center, double radius, P outward, double error)
    {
        bool found = false;
        foreach (List<P> loop in rings)
        {
            int start = -1, end = -1, count = loop.Count;
            double minAngle = double.MaxValue, maxAngle = -double.MaxValue;
            for (int i = 0; i < count; i++)
            {
                P a = loop[i], b = loop[(i + 1) % count];
                P contact = Closest(a, b, center) - center;
                if (contact.Length > radius + error) continue;
                if (P.Dot(contact, outward) < radius * 0.20) return false;
                double angle = Math.Atan2(P.Cross(outward, contact), P.Dot(outward, contact));
                if (angle < minAngle) { minAngle = angle; start = i; }
                if (angle > maxAngle) { maxAngle = angle; end = i; }
            }
            if (start < 0) continue;
            if (found || start == end) return false;
            found = true;
            // The contact arc must fit on one forward-facing flank. A small
            // reverse turn allows a fillet to join a curved wall. A shoulder,
            // an opposing wall or contact on another loop ends the proof.
            int direction = Math.Sign(P.Cross(loop[(start + 1) % count] - loop[start], center - loop[start]));
            if (direction == 0) return false;
            int edge = start; double walked = 0, turn = 0, maxTurn = 0;
            while (edge != end)
            {
                int next = (edge + direction + count) % count;
                P u = loop[(edge + 1) % count] - loop[edge], v = loop[(next + 1) % count] - loop[next];
                P a = u.Unit(), b = v.Unit();
                if (P.Dot(a, b) < 0.45 || P.Cross(outward, a) * direction <= 0
                    || P.Cross(outward, b) * direction <= 0) return false;
                turn += Math.Atan2(P.Cross(a, b), P.Dot(a, b));
                maxTurn = Math.Max(maxTurn, turn);
                if (turn < maxTurn - Math.PI / 6) return false;
                if (edge != start) walked += u.Length;
                if (walked > 3 * radius) return false;
                edge = next;
            }
        }
        return found;
    }
    private static void PruneCorners(List<Node> nodes, double step, Region region, double tolerance)
    {
        // Remove only short terminal branches whose radius collapses towards a convex outline corner.
        // Genuine short strokes with a full-width rounded end survive this condition.
        List<StraightAxis> axes = StraightAxes(region, tolerance);
        for (int pass = 0; pass < 4; pass++)
        {
            List<Pair> remove = new List<Pair>();
            for (int i = 0; i < nodes.Count; i++) if (nodes[i].Links.Count == 1)
            {
                List<Pair> branch = new List<Pair>(); int previous = -1, current = i; double length = 0;
                while (true)
                {
                    int next = -1; foreach (int j in nodes[current].Links) if (j != previous) { next = j; break; }
                    if (next < 0) break;
                    branch.Add(new Pair(current, next)); length += (nodes[current].Point - nodes[next].Point).Length;
                    previous = current; current = next;
                    if (nodes[current].Links.Count != 2) break;
                }
                // Acute miter corners create longer medial spurs than a right angle.
                // Retain the radius-collapse test so full-width short stems survive.
                if (nodes[current].Links.Count >= 3 &&
                    ((nodes[i].Radius < nodes[current].Radius * 0.35 && (length < nodes[current].Radius * 4 + step
                        || IsMiterSpur(nodes, branch, i, current, axes, region, step, tolerance)))
                    || ConvexCornerBranch(nodes, branch, i, current, length, region, step, tolerance))) remove.AddRange(branch);
            }
            if (remove.Count == 0) break;
            foreach (Pair p in remove) { nodes[p.A].Links.Remove(p.B); nodes[p.B].Links.Remove(p.A); }
        }
        PruneSideWallLeaves(nodes, region, step, tolerance);
    }
    private static void PruneSideWallLeaves(List<Node> nodes, Region region, double step, double tolerance)
    {
        var walls = new List<Segment>();
        var before = new Dictionary<Segment, Segment>(); var after = new Dictionary<Segment, Segment>();
        foreach (List<P> loop in region.Loops)
        {
            List<P> p = BoundaryVertices(loop, tolerance); int first = walls.Count;
            for (int i = 0; i < p.Count; i++) walls.Add(new Segment(p[i], p[(i + 1) % p.Count]));
            for (int i = 0; i < p.Count; i++)
            { before[walls[first + i]] = walls[first + (i + p.Count - 1) % p.Count]; after[walls[first + i]] = walls[first + (i + 1) % p.Count]; }
        }
        for (int pass = 0; pass < 4; pass++)
        {
            var remove = new List<Pair>();
            for (int tip = 0; tip < nodes.Count; tip++) if (nodes[tip].Links.Count == 1)
            {
                var branch = new List<Pair>(); int previous = -1, current = tip; double length = 0;
                while (true)
                {
                    int next = -1; foreach (int n in nodes[current].Links) if (n != previous) { next = n; break; }
                    if (next < 0) break;
                    branch.Add(new Pair(current, next)); length += (nodes[next].Point - nodes[current].Point).Length;
                    previous = current; current = next; if (nodes[current].Links.Count != 2) break;
                }
                double radius = nodes[current].Radius;
                if (nodes[current].Links.Count != 3 || length > radius * 1.5 || nodes[tip].Radius < radius * 0.4) continue;
                P origin = nodes[tip].Point, outward = (origin - nodes[current].Point).Unit();
                if (outward.Length < 0.5) continue;
                Segment hit = null; double distance = double.MaxValue;
                foreach (Segment wall in walls)
                {
                    P v = wall.B - wall.A; double cross = P.Cross(outward, v); if (Math.Abs(cross) < v.Length * 1e-12) continue;
                    double t = P.Cross(wall.A - origin, v) / cross, u = P.Cross(wall.A - origin, outward) / cross;
                    if (t > 0 && t < distance && u >= 0 && u <= 1) { hit = wall; distance = t; }
                }
                if (hit == null) continue;
                // A genuine cap terminates both side walls. A false corner leaf runs
                // into a wall that demonstrably continues along a neighbouring stroke.
                bool sideWall = false;
                List<Segment> left = BoundaryArm(hit, before, radius), right = BoundaryArm(hit, after, radius);
                var leftSupport = new List<double>(); var rightSupport = new List<double>();
                foreach (int neighbour in nodes[current].Links) if (neighbour != previous)
                {
                    int a = current, b = neighbour; double walked = 0, supported = 0, ls = 0, rs = 0;
                    while (true)
                    {
                        P u = nodes[b].Point - nodes[a].Point; double size = u.Length; walked += size;
                        P mid = (nodes[a].Point + nodes[b].Point) * 0.5;
                        if (Math.Abs(P.Dot(u.Unit(), (hit.B - hit.A).Unit())) > 0.92
                            && Math.Abs((mid - Closest(hit, mid)).Length - region.Distance(mid)) <= Math.Max(tolerance * 2, step * 0.25)) supported += size;
                        if (walked > radius * 0.3)
                        {
                            if (WallSupports(left, mid, u.Unit(), region, step, tolerance)) ls += size;
                            if (WallSupports(right, mid, u.Unit(), region, step, tolerance)) rs += size;
                        }
                        if (supported >= radius * 1.5 && (hit.B - hit.A).Length >= radius * 2) sideWall = true;
                        if (walked > radius * 5 || nodes[b].Links.Count != 2) break;
                        int next = -1; foreach (int n in nodes[b].Links) if (n != a) { next = n; break; }
                        if (next < 0) break; a = b; b = next;
                    }
                    leftSupport.Add(ls); rightSupport.Add(rs);
                }
                // A bevel between TWO continuing strokes is a joint, not a third cap.
                // For a real short arm, its side walls stop at that arm's junction and
                // cannot support the two other branches over their own stroke widths.
                if (leftSupport.Count == 2 && ((leftSupport[0] > radius && rightSupport[1] > radius)
                    || (leftSupport[1] > radius && rightSupport[0] > radius))) sideWall = true;
                if (sideWall) remove.AddRange(branch);
            }
            if (remove.Count == 0) break;
            foreach (Pair p in remove) { nodes[p.A].Links.Remove(p.B); nodes[p.B].Links.Remove(p.A); }
        }
    }
    private static List<Segment> BoundaryArm(Segment cap, Dictionary<Segment, Segment> next, double radius)
    {
        var result = new List<Segment>(); Segment edge = next[cap]; double length = 0;
        while (edge != cap && result.Count <= next.Count)
        {
            result.Add(edge); length += (edge.B - edge.A).Length; if (length > radius * 6) break;
            Segment following = next[edge];
            if (P.Dot((edge.B - edge.A).Unit(), (following.B - following.A).Unit()) < 0.5) break;
            edge = following;
        }
        return result;
    }
    private static bool WallSupports(List<Segment> walls, P point, P tangent, Region region, double step, double tolerance)
    {
        double radius = region.Distance(point), error = Math.Max(tolerance * 2, step * 0.25);
        foreach (Segment wall in walls)
            if (Math.Abs(P.Dot(tangent, (wall.B - wall.A).Unit())) > 0.85
                && Math.Abs((point - Closest(wall, point)).Length - radius) <= error) return true;
        return false;
    }
    private static bool ConvexCornerBranch(List<Node> nodes, List<Pair> branch, int tip, int junction,
        double length, Region region, double step, double tolerance)
    {
        double radius = nodes[junction].Radius, error = Math.Max(tolerance, step * 0.1);
        if (length > radius * 1.5 + step * 2 || nodes[tip].Radius > radius * 0.95) return false;
        for (int k = 0; k < region.Loops.Count; k++)
        {
            List<P> loop = BoundaryVertices(region.Loops[k], tolerance); double orientation = Math.Sign(SignedArea(loop)) * (k == 0 ? 1 : -1);
            for (int i = 0; i < loop.Count; i++)
            {
                P vertex = loop[i], a = loop[(i + loop.Count - 1) % loop.Count], b = loop[(i + 1) % loop.Count];
                P u = (vertex - a).Unit(), v = (b - vertex).Unit();
                // Adjacent walls of an obtuse convex corner support this entire leaf.
                // Opposite stroke walls, pointed arms, concave corners and cap centers
                // cannot pass this support test just by having a short branch.
                if (P.Cross(u, v) * orientation <= 1e-8 || P.Dot(u, v) < 0.1
                    || (vertex - nodes[junction].Point).Length > radius * 2 + step
                    || (vertex - nodes[tip].Point).Length >= (vertex - nodes[junction].Point).Length) continue;
                var x = new Segment(a, vertex); var y = new Segment(vertex, b); bool supported = true;
                foreach (Pair edge in branch) foreach (int n in new int[] { edge.A, edge.B })
                    if (Math.Abs((nodes[n].Point - Closest(x, nodes[n].Point)).Length - nodes[n].Radius) > error
                        || Math.Abs((nodes[n].Point - Closest(y, nodes[n].Point)).Length - nodes[n].Radius) > error) supported = false;
                if (supported) return true;
            }
        }
        return false;
    }
    private static bool IsMiterSpur(List<Node> nodes, List<Pair> branch, int tip, int junction,
        List<StraightAxis> axes, Region region, double step, double tolerance)
    {
        // An acute corner can have a long medial branch, even on a thin triangular ring.
        // Prove it belongs to the miter of TWO constant-width strokes: both outline walls
        // must have an opposite parallel wall and their center axes must meet inside the face.
        // A real tapered arm or a short flat-ended stem does not satisfy this construction.
        for (int i = 0; i < axes.Count; i++) for (int j = i + 1; j < axes.Count; j++)
        {
            StraightAxis a = axes[i], b = axes[j]; P center;
            if (!SharpIntersection(a, b, region, tolerance, out center)) continue;
            double radius = Math.Max(a.Radius, b.Radius);
            double miterReach = (a.Radius + b.Radius) / Math.Abs(P.Cross(a.Direction, b.Direction));
            if ((nodes[junction].Point - center).Length > Math.Max(radius * 3, miterReach)) continue;
            foreach (Segment x in a.Sides) foreach (Segment y in b.Sides)
                foreach (P vertex in new P[] { x.A, x.B })
                {
                    if (Math.Min((vertex - y.A).Length, (vertex - y.B).Length) > tolerance * 0.1) continue;
                    if ((nodes[tip].Point - vertex).Length > step * 3) continue;
                    P alongX = ((vertex - x.A).Length < tolerance * 0.1 ? x.B : x.A) - vertex;
                    P alongY = ((vertex - y.A).Length < tolerance * 0.1 ? y.B : y.A) - vertex;
                    P direction = (alongX.Unit() + alongY.Unit()).Unit(); double reach = (center - vertex).Length;
                    if (reach <= radius || direction.Length < 0.5 || P.Dot(nodes[junction].Point - center, direction) < -radius) continue;
                    bool miter = true;
                    foreach (Pair edge in branch) foreach (int index in new int[] { edge.A, edge.B })
                    {
                        P p = nodes[index].Point; double along = P.Dot(p - vertex, direction);
                        if (along < -step || along > reach + Math.Max(radius * 3, miterReach)
                            || Math.Abs(P.Cross(direction, p - vertex)) > step * 2
                            || Math.Abs((p - Closest(x, p)).Length - nodes[index].Radius) > step
                            || Math.Abs((p - Closest(y, p)).Length - nodes[index].Radius) > step) miter = false;
                    }
                    if (miter) return true;
                }
        }
        return false;
    }
    private static List<Stroke> Trace(List<Node> nodes)
    {
        List<Stroke> result = new List<Stroke>(); HashSet<Pair> used = new HashSet<Pair>();
        for (int i = 0; i < nodes.Count; i++) if (nodes[i].Links.Count != 2)
            foreach (int next in nodes[i].Links) if (!used.Contains(new Pair(i, next))) result.Add(Walk(nodes, used, i, next));
        for (int i = 0; i < nodes.Count; i++) foreach (int next in nodes[i].Links)
            if (!used.Contains(new Pair(i, next))) result.Add(Walk(nodes, used, i, next));
        return result;
    }
    private static Stroke Walk(List<Node> nodes, HashSet<Pair> used, int start, int next)
    {
        Stroke stroke = new Stroke(); stroke.Points.Add(nodes[start].Point); int current = start;
        while (used.Add(new Pair(current, next)))
        {
            stroke.Points.Add(nodes[next].Point);
            if (next == start) { stroke.Closed = true; stroke.IndependentLoop = nodes[start].Links.Count == 2; break; }
            if (nodes[next].Links.Count != 2) break;
            int previous = current; current = next;
            foreach (int candidate in nodes[current].Links) if (candidate != previous) { next = candidate; break; }
        }
        return stroke;
    }
    private static void Refine(Stroke stroke, Region region, double step, double tolerance)
    {
        List<P> p = stroke.Points;
        // Keep branch junctions shared exactly. Interior points are moved to the equal-distance ridge of the actual segments.
        for (int pass = 0; pass < 2; pass++)
        {
            List<P> old = new List<P>(p);
            for (int i = 1; i + 1 < p.Count; i++)
            {
                P tangent = (old[i + 1] - old[i - 1]).Unit(); if (tangent.Length < 0.5) continue;
                P normal = new P(-tangent.Y, tangent.X), center = old[i];
                WallHits hits = CrossSection(center, normal, region, 1e-10);
                if (!hits.Both) continue;
                double move = (hits.Positive - hits.Negative) * 0.5;
                if (Math.Abs(move) <= Math.Max(step * 0.8, tolerance) && hits.Positive + hits.Negative < region.Distance(center) * 3)
                { P q = center + normal * move; if (region.Inside(q)) p[i] = q; }
            }
        }
        // Remove numerical duplicate points only, not short engraving strokes.
        for (int i = p.Count - 2; i > 0; i--) if ((p[i] - p[i - 1]).Length < tolerance * 0.02) p.RemoveAt(i);
        if (stroke.Closed) p[p.Count - 1] = p[0];
    }
    // Estimate the direction across a short noisy run, without crossing a
    // protected corner or a shared end. Use distances in the engraving plane.
    private static P Shoulder(Stroke stroke, int index, int direction, double reach)
    {
        var p = stroke.Points;
        int last = p.Count-1;
        for (int visited = 0; visited < last; visited++)
        {
            int next = index+direction;
            if (stroke.IndependentLoop) next = (next+last)%last;
            else if (next < 0 || next > last) break;
            P delta = p[next]-p[index]; double length = delta.Length;
            if (length > reach) return p[index]+delta*(reach/length);
            reach -= length; index = next;
            if (stroke.Corners.Contains(index)) break;
        }
        return p[index];
    }
    private static bool MeasuredSection(Region region, P p, P travel, out P mid, out double width)
    {
        P normal = new P(-travel.Y,travel.X);
        WallHits hits = CrossSection(p,normal,region,0);
        mid = p; width = 0;
        if (!hits.Both) return false;
        P wallA = hits.PositiveWall.Unit(), wallB = hits.NegativeWall.Unit();
        if (Math.Abs(P.Dot(wallA,travel)) < 0.94 || Math.Abs(P.Dot(wallB,travel)) < 0.94
            || Math.Abs(P.Dot(wallA,wallB)) < 0.96) return false;
        mid = p+normal*((hits.Positive-hits.Negative)*0.5); width = hits.Positive+hits.Negative;
        return true;
    }
    internal static void CenterWallExcursions(Stroke stroke, Region region, double tolerance)
    {
        List<P> raw = stroke.Points, points = raw;
        int last = raw.Count-1;
        for (int i = stroke.IndependentLoop ? 0 : 1; i < last; i++)
        {
            if (stroke.Corners.Contains(i)) continue;
            double reach = 2*region.Distance(raw[i]);
            P back = Shoulder(stroke,i,-1,reach), ahead = Shoulder(stroke,i,1,reach);
            P travel = (ahead-back).Unit(), mid; double width;
            if ((ahead-back).Length < reach*0.5 || !MeasuredSection(region,raw[i],travel,out mid,out width)) continue;
            int prev = i == 0 ? last-1 : i-1;
            int next = stroke.IndependentLoop && i+1 == last ? 0 : i+1;
            double previousStation = P.Dot(points[prev]-mid,travel), nextStation = P.Dot(points[next]-mid,travel);
            bool backtrack = nextStation > previousStation && (previousStation > 0 || nextStation < 0);
            if (!backtrack && (mid-raw[i]).Length <= Math.Min(tolerance,0.05*width)) continue;

            // A broad junction can put a cap or another stroke across the normal.
            // Require the same two-sided corridor on both shoulders of the excursion.
            double span = width*0.3;
            if (P.Dot(raw[i]-back,travel) < span || P.Dot(ahead-raw[i],travel) < span) continue;
            P before, after; double w0, w1;
            if (!MeasuredSection(region,mid-travel*span,travel,out before,out w0)
                || !MeasuredSection(region,mid+travel*span,travel,out after,out w1)
                || Math.Max(Math.Abs(w0-width),Math.Abs(w1-width)) > width*0.15
                || (mid-(before+after)*0.5).Length > Math.Max(tolerance,span*0.15)) continue;
            if (backtrack)
            {
                // Restore the local order as well as the lateral position. Use a new
                // physical cross-section between its neighboring stations.
                P station = (points[prev]+points[next])*0.5;
                double localWidth;
                if (!MeasuredSection(region,station,travel,out mid,out localWidth)
                    || Math.Abs(localWidth-width) > width*0.15) continue;
            }
            if ((mid-points[prev]).Length <= tolerance*0.02 || (mid-points[next]).Length <= tolerance*0.02
                || !region.SegmentInside(points[prev],mid,tolerance) || !region.SegmentInside(mid,points[next],tolerance)) continue;
            if (points == raw) points = new List<P>(raw);
            points[i] = mid;
        }
        if (points != raw)
        {
            if (stroke.IndependentLoop) points[last] = points[0];
            raw.Clear(); raw.AddRange(points);
        }
    }

    private static void CleanSnappedJunctions(List<Stroke> strokes, Region region, double tolerance)
    {
        // Snapping two nearby branch nodes to the same straight-axis intersection contracts
        // their connecting edge. Retaining it would create a false out-and-back loop.
        // Keep loops around islands. In a simply connected face, an explicitly contracted
        // connector may also be removed within a small neighborhood visible from its new node.
        for (int i = strokes.Count - 1; i >= 0; i--)
        {
            Stroke stroke = strokes[i]; List<P> p = stroke.Points;
            if (stroke.Closed || p.Count < 2 || (p[0] - p[p.Count - 1]).Length > tolerance * 0.01) continue;
            bool contracted = stroke.ContractedJunction && region.Loops.Count == 1;
            double radius = region.Distance(p[0]) * (contracted ? 1.5 : 0.8); bool insideDisk = radius > tolerance;
            foreach (P point in p)
                if ((point - p[0]).Length > radius || (contracted && (point - p[0]).Length > tolerance * 0.01
                    && !region.SegmentInside(p[0], point, tolerance))) insideDisk = false;
            int incident = 0;
            for (int j = 0; j < strokes.Count; j++) if (j != i)
            {
                List<P> other = strokes[j].Points;
                if ((other[0] - p[0]).Length <= tolerance * 0.01) incident++;
                if ((other[other.Count - 1] - p[0]).Length <= tolerance * 0.01) incident++;
            }
            // A terminal medial spur can also collapse onto an ordinary corner (two
            // remaining incident strokes). It is not a new island or a real short arm:
            // its originally distinct ends were explicitly snapped to the same node.
            // In a face with holes the smaller inscribed disk proves that no island
            // lies in the discarded loop, even if there are other holes elsewhere.
            if (insideDisk && (incident >= 3 || (stroke.ContractedJunction && incident == 2)))
            {
                strokes.RemoveAt(i);
                // Removing a false spur at an ordinary corner leaves two pieces of the
                // SAME stroke. Join them now; otherwise CAM sees two chains touching.
                if (incident == 2) JoinOrdinaryCorner(strokes, p[0], tolerance);
                i = Math.Min(i, strokes.Count);
            }
        }
        // Projection can also duplicate a protected corner. Compact those points before fitting,
        // preserving endpoint coordinates and remapping corner indices instead of fitting zero spans.
        foreach (Stroke stroke in strokes)
        {
            List<P> old = new List<P>(stroke.Points), points = new List<P>(); HashSet<int> corners = new HashSet<int>();
            for (int i = 0; i < old.Count; i++)
            {
                if (points.Count == 0 || (old[i] - points[points.Count - 1]).Length > tolerance * 0.02) points.Add(old[i]);
                else if (i == old.Count - 1) points[points.Count - 1] = old[i];
                if (stroke.Corners.Contains(i)) corners.Add(points.Count - 1);
            }
            if (points.Count < 2) throw new InvalidOperationException("Неразличимый короткий штрих после выпрямления оси. Увеличьте размер надписи или проверьте исходную грань.");
            stroke.Points.Clear(); stroke.Points.AddRange(points); stroke.Corners.Clear();
            foreach (int corner in corners) stroke.Corners.Add(corner);
        }
    }
    private static void JoinOrdinaryCorner(List<Stroke> strokes, P point, double tolerance)
    {
        var indices = new List<int>(); var ends = new List<int>();
        for (int i = 0; i < strokes.Count; i++) for (int end = 0; end < 2; end++)
        {
            List<P> p = strokes[i].Points;
            if ((p[end == 0 ? 0 : p.Count - 1] - point).Length <= tolerance * 0.01)
            { indices.Add(i); ends.Add(end); }
        }
        if (indices.Count != 2 || indices[0] == indices[1]) return;
        Stroke joined = new Stroke();
        for (int side = 0; side < 2; side++)
        {
            Stroke old = strokes[indices[side]]; bool reverse = ends[side] == side;
            for (int k = 0; k < old.Points.Count; k++)
            {
                int source = reverse ? old.Points.Count - 1 - k : k;
                if (side == 1 && k == 0) continue;
                joined.Points.Add(old.Points[source]);
                if (old.Corners.Contains(source)) joined.Corners.Add(joined.Points.Count - 1);
            }
            if (side == 0) joined.Corners.Add(joined.Points.Count - 1);
            joined.MeasuredCorners.AddRange(old.MeasuredCorners);
        }
        joined.Closed = (joined.Points[0] - joined.Points[joined.Points.Count - 1]).Length <= tolerance * 0.01;
        strokes[indices[0]] = joined; strokes.RemoveAt(indices[1]);
    }
    private sealed class StraightAxis
    {
        internal P Origin, Direction;
        internal double Low, High, Radius;
        internal readonly List<Segment> Sides = new List<Segment>();
        internal double Parameter(P p) { return P.Dot(p - Origin, Direction); }
        internal P Project(P p) { return Origin + Direction * Parameter(p); }
        internal bool OnLine(P p, double tolerance) { return (p - Project(p)).Length <= tolerance * 0.1; }
        internal bool Supports(P a, P b)
        {
            foreach (Segment s in Sides)
                if ((s.A.Equals(a) && s.B.Equals(b)) || (s.B.Equals(a) && s.A.Equals(b))) return true;
            return false;
        }
        internal double Outside(P p) { double t = Parameter(p); return Math.Max(0, Math.Max(Low - t, t - High)); }
    }
    private sealed class StraightRun
    {
        internal int First, Last;
        internal StraightAxis Axis;
        internal bool JoinNext;
        internal P Corner;
    }
    private static List<P> BoundaryVertices(List<P> loop, double tolerance)
    {
        List<P> p = new List<P>(loop); bool changed = true;
        while (changed && p.Count > 3)
        {
            changed = false;
            for (int i = p.Count - 1; i >= 0 && p.Count > 3; i--)
            {
                P a = p[(i + p.Count - 1) % p.Count], b = p[i], c = p[(i + 1) % p.Count];
                if ((b - Closest(new Segment(a, c), b)).Length <= tolerance * 0.01)
                { p.RemoveAt(i); changed = true; }
            }
        }
        return p;
    }
    private static IEnumerable<Segment> BoundarySegments(Region region, double tolerance)
    {
        foreach (List<P> loop in region.Loops)
        {
            List<P> p = BoundaryVertices(loop, tolerance);
            for (int i = 0; i < p.Count; i++) yield return new Segment(p[i], p[(i + 1) % p.Count]);
        }
    }
    private static List<StraightAxis> StraightAxes(Region region, double tolerance)
    {
        List<Segment> sides = new List<Segment>(); double width = 2 * region.Area / region.Perimeter;
        // Join only collinear outline pieces. Tessellated arcs must not become straight strokes.
        foreach (List<P> loop in region.Loops)
        {
            List<P> p = BoundaryVertices(loop, tolerance);
            for (int i = 0; i < p.Count; i++)
            {
                Segment side = new Segment(p[i], p[(i + 1) % p.Count]);
                if ((side.B - side.A).Length >= Math.Max(width * 0.65, tolerance * 12)) sides.Add(side);
            }
        }
        List<StraightAxis> axes = new List<StraightAxis>();
        for (int i = 0; i < sides.Count; i++) for (int j = i + 1; j < sides.Count; j++)
        {
            Segment a = sides[i], b = sides[j]; P ua = (a.B - a.A).Unit(), ub = (b.B - b.A).Unit();
            if (P.Dot(ua, ub) < 0) ub = ub * -1;
            // Font outlines can have slightly tapered walls. Use their internal angle bisector,
            // not an exact-parallel test which discards otherwise straight letter strokes.
            if (Math.Abs(P.Cross(ua, ub)) > 0.30) continue;
            P direction = (ua + ub).Unit(), normal = new P(-direction.Y, direction.X);
            P na = new P(-ua.Y, ua.X), nb = new P(-ub.Y, ub.X);
            P origin = a.A + normal * (P.Dot(nb, b.A - a.A) / P.Dot(na + nb, normal));
            double a0 = P.Dot(a.A - origin, direction), a1 = P.Dot(a.B - origin, direction);
            double b0 = P.Dot(b.A - origin, direction), b1 = P.Dot(b.B - origin, direction);
            double low = Math.Max(Math.Min(a0, a1), Math.Min(b0, b1)), high = Math.Min(Math.Max(a0, a1), Math.Max(b0, b1));
            double r0 = Math.Abs(P.Cross(ua, origin + direction * low - a.A));
            double r1 = Math.Abs(P.Cross(ua, origin + direction * high - a.A)), radius = (r0 + r1) * 0.5;
            if (Math.Min(r0, r1) < tolerance * 4 || Math.Max(r0, r1) > width
                || Math.Max(r0, r1) > Math.Min(r0, r1) * 2.5 || high - low < radius * 0.9) continue;
            bool inside = true;
            for (int k = 1; k <= 3; k++)
            {
                P q = origin + direction * (low + (high - low) * k / 4);
                P footA = a.A + ua * P.Dot(q - a.A, ua), footB = b.A + ub * P.Dot(q - b.A, ub);
                // The cap of a short stroke can be nearer than either wall. Require visible
                // opposite walls, not a constant nearest-boundary distance near that cap.
                if ((footA - Closest(a, footA)).Length > tolerance * 2 || (footB - Closest(b, footB)).Length > tolerance * 2
                    || !region.SegmentInside(q, q + (footA - q) * 0.999, tolerance)
                    || !region.SegmentInside(q, q + (footB - q) * 0.999, tolerance)) inside = false;
            }
            if (!inside) continue;
            StraightAxis axis = new StraightAxis { Origin = origin, Direction = direction, Low = low, High = high, Radius = radius };
            axis.Sides.Add(a); axis.Sides.Add(b); axes.Add(axis);
        }
        // Collinear arms may be split by a crossing stroke. Keep one axis across that junction.
        for (int i = 0; i < axes.Count; i++) for (int j = axes.Count - 1; j > i; j--)
        {
            StraightAxis a = axes[i], b = axes[j];
            double angle = Math.Abs(P.Cross(a.Direction, b.Direction));
            if (angle > 0.035 || Math.Abs(a.Radius - b.Radius) > Math.Max(tolerance, Math.Min(a.Radius, b.Radius) * 0.15)) continue;
            double t0 = a.Parameter(b.Origin + b.Direction * b.Low), t1 = a.Parameter(b.Origin + b.Direction * b.High);
            double low = Math.Min(t0, t1), high = Math.Max(t0, t1);
            P middle = b.Origin + b.Direction * ((b.Low + b.High) * 0.5);
            if ((a.Project(middle) - middle).Length > Math.Max(tolerance * 0.1, Math.Min(a.Radius, b.Radius) * 0.08)) continue;
            if (Math.Max(low - a.High, a.Low - high) > a.Radius * 6) continue;
            P bFirst = b.Origin + b.Direction * (t0 < t1 ? b.Low : b.High), bLast = b.Origin + b.Direction * (t0 < t1 ? b.High : b.Low);
            P first = low < a.Low ? bFirst : a.Origin + a.Direction * a.Low;
            P last = high > a.High ? bLast : a.Origin + a.Direction * a.High;
            // Extents can lie exactly on a terminal cap. Test the interior of the stroke,
            // since a boundary point has no stable inside/outside classification after rotation.
            P direction = (last - first).Unit(); double inset = Math.Min((last - first).Length * 0.1, Math.Min(a.Radius, b.Radius) * 0.1);
            if (!region.SegmentInside(first + direction * inset, last - direction * inset, tolerance)) continue;
            a.Origin = first; a.Direction = (last - first).Unit(); a.Low = 0; a.High = (last - first).Length;
            a.Radius = (a.Radius + b.Radius) * 0.5; a.Sides.AddRange(b.Sides); axes.RemoveAt(j);
        }
        return axes;
    }
    // Reconstruct the stroke graph from pairs of visible boundary walls. This path does
    // not sample or prune a medial axis: pointed miters cannot introduce terminal spurs.
    private sealed class WallJunction
    {
        internal P Point;
        internal readonly HashSet<int> Axes = new HashSet<int>();
    }
    private static bool WallGraph(Region region, double tolerance, List<StraightAxis> axes, Result result)
    {
        if (axes.Count == 0 || axes.Count > 100) return false;
        double width = 2 * region.Area / region.Perimeter;
        // Every long boundary run must have a measured opposite wall. Unmatched short
        // runs are end caps; a curved/unpaired outline uses the curved-stroke solver.
        double covered = 0;
        foreach (List<P> loop in region.Loops)
        {
            bool[] supported = new bool[loop.Count]; double[] lengths = new double[loop.Count];
            for (int i = 0; i < loop.Count; i++)
            {
                P a = loop[i], b = loop[(i + 1) % loop.Count]; lengths[i] = (b - a).Length;
                foreach (StraightAxis axis in axes) foreach (Segment side in axis.Sides)
                    if ((a - Closest(side, a)).Length <= tolerance * 0.1 && (b - Closest(side, b)).Length <= tolerance * 0.1) supported[i] = true;
                if (supported[i]) covered += lengths[i];
            }
            int start = Array.FindIndex(supported, delegate(bool value) { return value; });
            if (start < 0) return false;
            double gap = 0;
            for (int k = 1; k <= loop.Count; k++)
            {
                int i = (start + k) % loop.Count;
                gap = supported[i] ? 0 : gap + lengths[i];
                if (gap > width * 2.1) return false;
            }
        }
        if (covered < region.Perimeter * 0.55) return false;
        var junctions = new List<WallJunction>();
        for (int i = 0; i < axes.Count; i++) for (int j = i + 1; j < axes.Count; j++)
        {
            StraightAxis a = axes[i], b = axes[j]; double cross = P.Cross(a.Direction, b.Direction);
            if (Math.Abs(cross) < 0.08) continue;
            P p = a.Origin + a.Direction * (P.Cross(b.Origin - a.Origin, b.Direction) / cross);
            double reach = (a.Radius + b.Radius) / Math.Abs(cross) + tolerance;
            if (a.Outside(p) > reach || b.Outside(p) > reach || !region.Inside(p)
                || !region.SegmentInside(p, a.Origin + a.Direction * ((a.Low + a.High) * 0.5), tolerance)
                || !region.SegmentInside(p, b.Origin + b.Direction * ((b.Low + b.High) * 0.5), tolerance)) continue;
            var node = new WallJunction { Point = p }; node.Axes.Add(i); node.Axes.Add(j); junctions.Add(node);
        }
        // Several pairwise intersections can describe one finite-width junction. Merge
        // only locally, never across a hole. The longest supported wall pair fixes the
        // through direction; the remaining branches are fitted to that common junction.
        for (int i = 0; i < junctions.Count; i++) for (int j = junctions.Count - 1; j > i; j--)
        {
            WallJunction a = junctions[i], b = junctions[j]; bool shared = false;
            foreach (int k in a.Axes) if (b.Axes.Contains(k)) shared = true;
            double distance = (a.Point - b.Point).Length;
            if (!shared || distance > (region.Loops.Count == 1 ? width * 1.1 : tolerance * 0.01)
                || (distance > tolerance * 0.01 && !region.SegmentInside(a.Point, b.Point, tolerance))) continue;
            foreach (int k in b.Axes) a.Axes.Add(k);
            P middle = (a.Point + b.Point) * 0.5; int longest = -1; double span = -1;
            foreach (int k in a.Axes) if (axes[k].High - axes[k].Low > span) { longest = k; span = axes[k].High - axes[k].Low; }
            a.Point = axes[longest].Project(middle); junctions.RemoveAt(j);
        }
        var nodes = new List<Node>();
        foreach (WallJunction junction in junctions) nodes.Add(new Node { Point = junction.Point, Radius = region.Distance(junction.Point) });
        for (int i = 0; i < axes.Count; i++)
        {
            StraightAxis axis = axes[i]; var sequence = new List<int>();
            for (int j = 0; j < junctions.Count; j++) if (junctions[j].Axes.Contains(i)) sequence.Add(j);
            sequence.Sort(delegate(int a, int b) { return axis.Parameter(nodes[a].Point).CompareTo(axis.Parameter(nodes[b].Point)); });
            for (int end = 0; end < 2; end++)
            {
                double value = end == 0 ? axis.Low : axis.High; P cap;
                bool hasCap = WallCap(axis, value, end == 0 ? -1 : 1, region, tolerance, out cap);
                bool connected = sequence.Count > 0 && (end == 0
                    ? axis.Parameter(nodes[sequence[0]].Point) <= value + axis.Radius * 2
                    : axis.Parameter(nodes[sequence[sequence.Count - 1]].Point) >= value - axis.Radius * 2);
                if (connected && !hasCap) continue;
                P endpoint = hasCap ? cap : axis.Origin + axis.Direction * (value + (end == 0 ? 1 : -1) * axis.Radius * 0.1);
                if (!region.Inside(endpoint)) return false;
                int index = nodes.Count; nodes.Add(new Node { Point = endpoint, Radius = axis.Radius });
                if (end == 0) sequence.Insert(0, index); else sequence.Add(index);
            }
            // A short pair of walls can end in a fillet close to a junction. If
            // neither end produced an edge, let the medial solver trace that arm.
            if (sequence.Count < 2) return false;
            for (int j = 1; j < sequence.Count; j++)
            {
                int a = sequence[j - 1], b = sequence[j];
                if ((nodes[a].Point - nodes[b].Point).Length < tolerance * 0.01) continue;
                if (!region.SegmentInside(nodes[a].Point, nodes[b].Point, tolerance)) return false;
                nodes[a].Links.Add(b); nodes[b].Links.Add(a);
            }
        }
        try { CheckTopology(nodes, region.Loops.Count - 1); } catch (InvalidOperationException) { return false; }
        List<Stroke> strokes = Trace(nodes); if (strokes.Count == 0) return false;
        double restoredArea = 0;
        foreach (Stroke stroke in strokes)
        {
            for (int i = 1; i < stroke.Points.Count; i++)
            {
                P a = stroke.Points[i - 1], b = stroke.Points[i]; double r = region.Distance((a + b) * 0.5);
                restoredArea += 2 * r * (b - a).Length;
            }
        }
        // Forward area consistency rejects an incomplete or excessive stroke network.
        // Wall coverage and hole count above test the shape, not only its total area.
        if (restoredArea < region.Area * 0.65 || restoredArea > region.Area * 1.4) return false;
        RestoreClippedCorners(strokes, region, axes, tolerance, false);
        foreach (Stroke stroke in strokes) for (int i = 1; i + 1 < stroke.Points.Count; i++) stroke.Corners.Add(i);
        InsetTerminals(strokes, region, axes, tolerance);
        foreach (Stroke stroke in strokes)
        {
            var path = new List<Bezier>();
            for (int i = 1; i < stroke.Points.Count; i++)
            {
                path.Add(new Bezier { A = stroke.Points[i - 1], D = stroke.Points[i], Line = true });
                stroke.Corners.Add(i - 1); stroke.Corners.Add(i);
            }
            result.Strokes.Add(stroke); result.Curves.Add(path);
        }
        result.WallReconstruction = true;
        return true;
    }
    private static bool WallCap(StraightAxis axis, double parameter, int sign, Region region, double tolerance, out P endpoint)
    {
        endpoint = new P(); double best = double.MaxValue;
        foreach (Segment edge in BoundarySegments(region, tolerance))
        {
            P v = edge.B - edge.A; double cross = P.Cross(axis.Direction, v);
            if (v.Length > axis.Radius * 4 || Math.Abs(cross) < v.Length * 0.5) continue;
            double t = P.Cross(edge.A - axis.Origin, v) / cross;
            double u = P.Cross(edge.A - axis.Origin, axis.Direction) / cross;
            double distance = Math.Abs(t - parameter);
            if (u < 0 || u > 1 || distance > axis.Radius * 1.5 || distance >= best) continue;
            bool sideA = false, sideB = false;
            foreach (Segment side in axis.Sides)
            {
                if ((edge.A - Closest(side, edge.A)).Length <= tolerance * 0.1) sideA = true;
                if ((edge.B - Closest(side, edge.B)).Length <= tolerance * 0.1) sideB = true;
            }
            if (!sideA || !sideB) continue;
            P cap = axis.Origin + axis.Direction * (t - sign * Math.Max(tolerance * 0.1, axis.Radius * 0.1));
            if (!region.Inside(cap)) continue;
            best = distance; endpoint = cap;
        }
        return best < double.MaxValue;
    }

    private static int NearestAxis(P p, List<StraightAxis> axes, double tolerance)
    {
        int best = -1; double score = double.MaxValue;
        for (int i = 0; i < axes.Count; i++)
        {
            StraightAxis a = axes[i]; double perpendicular = (p - a.Project(p)).Length, outside = a.Outside(p);
            if (perpendicular > Math.Max(tolerance * 4, a.Radius * 0.35) || outside > a.Radius * 2) continue;
            double distance = perpendicular + outside * 0.15;
            if (distance < score) { score = distance; best = i; }
        }
        return best;
    }
    private static bool SharpIntersection(StraightAxis a, StraightAxis b, Region region, double tolerance, out P corner)
    {
        corner = new P(); double cross = P.Cross(a.Direction, b.Direction);
        if (Math.Abs(cross) < 0.15) return false;
        // Require an actual sharp outline vertex shared by the two directions. Preserve fillets.
        if (!ShareWallVertex(a, b, tolerance)) return false;
        corner = a.Origin + a.Direction * (P.Cross(b.Origin - a.Origin, b.Direction) / cross);
        // A fixed four-radius reach clips the miter of acute triangles (e.g. the digit 4).
        // Offset-line intersections have an angle-dependent reach, bounded by these two widths.
        double reach = (a.Radius + b.Radius) / Math.Abs(cross) + tolerance;
        return a.Outside(corner) <= reach && b.Outside(corner) <= reach
            && region.Inside(corner) && region.Distance(corner) >= Math.Min(a.Radius, b.Radius) * 0.5;
    }
    private static void RestoreStraightStrokes(List<Stroke> strokes, Region region, List<StraightAxis> axes, double tolerance)
    {
        if (axes.Count == 0) return;
        List<P> before = new List<P>(), after = new List<P>();
        foreach (Stroke stroke in strokes) foreach (int index in new int[] { 0, stroke.Points.Count - 1 })
        {
            P p = stroke.Points[index]; if (before.Contains(p)) continue;
            int nearest = NearestAxis(p, axes, tolerance); if (nearest < 0) continue;
            StraightAxis axis = axes[nearest]; P q = axis.Project(p); double distance = double.MaxValue;
            foreach (StraightAxis other in axes)
            {
                P corner; if (!SharpIntersection(axis, other, region, tolerance, out corner)) continue;
                double d = (corner - p).Length;
                if (d <= Math.Min(axis.Radius, other.Radius) && d < distance) { q = corner; distance = d; }
            }
            if (!region.Inside(q)) continue;
            bool safe = true;
            foreach (Stroke s in strokes)
            {
                if (s.Points[0].Equals(p) && !region.SegmentInside(q, s.Points[1], tolerance)) safe = false;
                if (s.Points[s.Points.Count - 1].Equals(p) && !region.SegmentInside(q, s.Points[s.Points.Count - 2], tolerance)) safe = false;
            }
            if (safe) { before.Add(p); after.Add(q); }
        }
        // All incident branches must receive exactly the same new junction position.
        foreach (Stroke stroke in strokes)
        {
            bool distinct = (stroke.Points[0] - stroke.Points[stroke.Points.Count - 1]).Length > tolerance * 0.01;
            foreach (int index in new int[] { 0, stroke.Points.Count - 1 })
            { int found = before.IndexOf(stroke.Points[index]); if (found >= 0) stroke.Points[index] = after[found]; }
            stroke.ContractedJunction = distinct && (stroke.Points[0] - stroke.Points[stroke.Points.Count - 1]).Length <= tolerance * 0.01;
        }
        foreach (Stroke stroke in strokes)
        {
            List<P> p = stroke.Points; List<StraightRun> runs = new List<StraightRun>();
            for (int i = 0; i < p.Count; )
            {
                int label = NearestAxis(p[i], axes, tolerance), first = i++;
                while (i < p.Count && NearestAxis(p[i], axes, tolerance) == label) i++;
                if (label < 0) continue;
                StraightAxis axis = axes[label]; int last = i - 1;
                if (Math.Abs(axis.Parameter(p[last]) - axis.Parameter(p[first])) >= Math.Max(axis.Radius * 0.5, tolerance * 8))
                    runs.Add(new StraightRun { First = first, Last = last, Axis = axis });
            }
            if (runs.Count > 0)
            {
                StraightRun firstRun = runs[0], lastRun = runs[runs.Count - 1];
                if (AxisReachesEndpoint(firstRun.Axis, p, 0, firstRun.First, strokes, axes, region, tolerance)) firstRun.First = 0;
                if (AxisReachesEndpoint(lastRun.Axis, p, p.Count - 1, lastRun.Last, strokes, axes, region, tolerance)) lastRun.Last = p.Count - 1;
            }
            for (int i = 0; i + 1 < runs.Count; i++)
            {
                StraightRun a = runs[i], b = runs[i + 1]; P corner;
                if (!SharpIntersection(a.Axis, b.Axis, region, tolerance, out corner)) continue;
                double radius = Math.Max(a.Axis.Radius, b.Axis.Radius), distance = double.MaxValue, length = 0;
                for (int k = a.Last; k < b.First; k++)
                { distance = Math.Min(distance, (corner - Closest(new Segment(p[k], p[k + 1]), corner)).Length); length += (p[k + 1] - p[k]).Length; }
                double cornerReach = Math.Max(radius, Math.Max(a.Axis.Outside(corner), b.Axis.Outside(corner)));
                if (length <= Math.Max(radius * 8, cornerReach * 4) && distance <= cornerReach + tolerance * 2
                    && region.SegmentInside(a.Axis.Project(p[a.First]), corner, tolerance)
                    && region.SegmentInside(corner, b.Axis.Project(p[b.Last]), tolerance))
                { a.JoinNext = true; a.Corner = corner; }
            }
            List<P> output = new List<P>(); HashSet<int> corners = new HashSet<int>(); int cursor = 0;
            for (int i = 0; i < runs.Count; i++)
            {
                StraightRun run = runs[i]; bool joined = i > 0 && runs[i - 1].JoinNext;
                int first = run.First, last = run.Last;
                // A join to a genuinely curved part is adjusted only within the fitting tolerance.
                if (!joined && first != 0) while (first < last && (p[first] - run.Axis.Project(p[first])).Length > tolerance) first++;
                if (!run.JoinNext && last != p.Count - 1) while (last > first && (p[last] - run.Axis.Project(p[last])).Length > tolerance) last--;
                // Protect the endpoints of each recovered straight run as well as sharp corners:
                // a subsequent spline fit must not absorb a long line into a junction's bend.
                if (!joined)
                {
                    while (cursor < first) AddDistinct(output, p[cursor++], tolerance);
                    AddDistinct(output, run.Axis.Project(p[first]), tolerance); corners.Add(output.Count - 1);
                }
                if (run.JoinNext) { AddDistinct(output, run.Corner, tolerance); corners.Add(output.Count - 1); cursor = runs[i + 1].First; }
                else { AddDistinct(output, run.Axis.Project(p[last]), tolerance); corners.Add(output.Count - 1); cursor = last + 1; }
            }
            while (cursor < p.Count) AddDistinct(output, p[cursor++], tolerance);
            if (output.Count < 2) continue;
            // Keep protected shared junctions and geometric loop closure exact.
            output[0] = p[0]; output[output.Count - 1] = p[p.Count - 1];
            bool safeOutput = true;
            for (int i = 1; i < output.Count; i++) if (!region.SegmentInside(output[i - 1], output[i], tolerance)) safeOutput = false;
            if (!safeOutput) continue;
            p.Clear(); p.AddRange(output); foreach (int corner in corners) if (corner > 0 && corner < p.Count - 1) stroke.Corners.Add(corner);
        }
    }
    // At a sharp line/curve joint the medial ridge rounds the inner outline vertex.
    // Continue the curved wall locally and measure across to the actual opposite wall;
    // intersect that midline with the proven straight axis. Tangential fillets do not qualify.
    private sealed class CurvedWall
    {
        internal P Origin, Direction, Center;
        internal double Span, Radius, Angle, Turn, Inward;
        internal readonly double[] Coefficients = new double[3];
        internal readonly HashSet<Segment> Edges = new HashSet<Segment>();
        internal P At(double t)
        {
            if (Radius > 0) { double a = Angle + Turn * t / Radius; return Center + new P(Math.Cos(a), Math.Sin(a)) * Radius; }
            double x = t / Span, y = x * (Coefficients[0] + x * (Coefficients[1] + x * Coefficients[2]));
            return Origin + Direction * t + new P(-Direction.Y, Direction.X) * y;
        }
        internal P Tangent(double t)
        {
            if (Radius > 0) { double a = Angle + Turn * t / Radius; return new P(-Math.Sin(a), Math.Cos(a)) * Turn; }
            double x = t / Span, y = (Coefficients[0] + x * (2 * Coefficients[1] + x * 3 * Coefficients[2])) / Span;
            return (Direction + new P(-Direction.Y, Direction.X) * y).Unit();
        }
    }
    private static CurvedWall FitCurvedWall(List<P> p, double radius, double tolerance)
    {
        if (p.Count < 5 || (p[p.Count - 1] - p[0]).Length < radius * 1.5) return null;
        P a = p[0], b = p[p.Count / 2] - a, c = p[p.Count - 1] - a; double cross = P.Cross(b, c);
        if (Math.Abs(cross) > c.Length * c.Length * 1e-5)
        {
            P center = a + new P((P.Dot(b, b) * c.Y - P.Dot(c, c) * b.Y) / (2 * cross),
                (b.X * P.Dot(c, c) - c.X * P.Dot(b, b)) / (2 * cross));
            double r = (a - center).Length, turn = Math.Sign(cross), angle = Math.Atan2(a.Y - center.Y, a.X - center.X);
            double delta = Math.Atan2(P.Cross(a - center, p[p.Count - 1] - center), P.Dot(a - center, p[p.Count - 1] - center));
            bool valid = r > radius && delta * turn > 0 && Math.Abs(delta) < 1.5;
            foreach (P point in p) if (Math.Abs((point - center).Length - r) > tolerance * 0.5) valid = false;
            if (valid) return new CurvedWall { Origin = a, Center = center, Radius = r, Angle = angle, Turn = turn, Span = Math.Abs(delta) * r };
        }
        var wall = new CurvedWall { Origin = a, Direction = c.Unit(), Span = c.Length };
        P normal = new P(-wall.Direction.Y, wall.Direction.X); double[,] matrix = new double[3, 4];
        // Arc-length weights make the fit insensitive to uneven STEP subdivisions.
        for (int i = 1; i < p.Count; i++)
        {
            double t = P.Dot(p[i] - a, wall.Direction) / wall.Span, y = P.Dot(p[i] - a, normal);
            if (t <= 0 || t > 1.000001) return null;
            double weight = ((p[i] - p[i - 1]).Length + (i + 1 < p.Count ? (p[i + 1] - p[i]).Length : 0)) / wall.Span;
            for (int row = 0; row < 3; row++)
            { for (int col = 0; col < 3; col++) matrix[row, col] += weight * Math.Pow(t, row + col + 2); matrix[row, 3] += weight * Math.Pow(t, row + 1) * y; }
        }
        for (int col = 0; col < 3; col++)
        {
            int pivot = col; for (int row = col + 1; row < 3; row++) if (Math.Abs(matrix[row, col]) > Math.Abs(matrix[pivot, col])) pivot = row;
            if (Math.Abs(matrix[pivot, col]) < 1e-12) return null;
            for (int k = col; k < 4; k++) { double value = matrix[col, k]; matrix[col, k] = matrix[pivot, k]; matrix[pivot, k] = value; }
            double divisor = matrix[col, col]; for (int k = col; k < 4; k++) matrix[col, k] /= divisor;
            for (int row = 0; row < 3; row++) if (row != col)
            { double factor = matrix[row, col]; for (int k = col; k < 4; k++) matrix[row, k] -= factor * matrix[col, k]; }
        }
        for (int i = 0; i < 3; i++) wall.Coefficients[i] = matrix[i, 3];
        foreach (P point in p) if ((wall.At(P.Dot(point - a, wall.Direction)) - point).Length > tolerance * 2) return null;
        return wall;
    }
    private static bool CurvedMidpoint(CurvedWall wall, StraightAxis axis, List<Segment> edges, Region region, double t, double tolerance, out P mid)
    {
        mid = new P(); P p = wall.At(t), tangent = wall.Tangent(t), normal = new P(-tangent.Y, tangent.X) * wall.Inward;
        Segment hit = null; double distance = double.MaxValue;
        foreach (Segment edge in edges) if (!wall.Edges.Contains(edge))
        {
            P v = edge.B - edge.A; double cross = P.Cross(normal, v); if (Math.Abs(cross) < v.Length * 1e-10) continue;
            double d = P.Cross(edge.A - p, v) / cross, u = P.Cross(edge.A - p, normal) / cross;
            if (d > tolerance * 0.01 && d < distance && u >= -1e-9 && u <= 1 + 1e-9) { distance = d; hit = edge; }
        }
        if (hit == null || distance < axis.Radius * 0.4 || distance > axis.Radius * 5
            || Math.Abs(P.Dot((hit.B - hit.A).Unit(), tangent)) < 0.65) return false;
        foreach (Segment side in axis.Sides)
            if (((hit.A - side.A).Length < tolerance * 0.1 && (hit.B - side.B).Length < tolerance * 0.1)
                || ((hit.B - side.A).Length < tolerance * 0.1 && (hit.A - side.B).Length < tolerance * 0.1)) return false;
        mid = p + normal * (distance * 0.5); return region.Inside(mid);
    }
    private static void RestoreCurvedCorners(List<Stroke> strokes, Region region, List<StraightAxis> axes, double tolerance)
    {
        if (axes.Count == 0) return;
        var edges = new List<Segment>(); var loops = new List<List<Segment>>();
        foreach (List<P> loop in region.Loops)
        {
            var chain = new List<Segment>(); List<P> p = BoundaryVertices(loop, tolerance);
            for (int i = 0; i < p.Count; i++) chain.Add(new Segment(p[i], p[(i + 1) % p.Count]));
            loops.Add(chain); edges.AddRange(chain);
        }
        for (int loopIndex = 0; loopIndex < loops.Count; loopIndex++)
        {
            List<Segment> loop = loops[loopIndex]; double orientation = Math.Sign(SignedArea(region.Loops[loopIndex])) * (loopIndex == 0 ? 1 : -1);
            for (int index = 0; index < loop.Count; index++)
            {
                Segment previous = loop[(index + loop.Count - 1) % loop.Count], next = loop[index]; P vertex = next.A;
                if (P.Cross((previous.B - previous.A).Unit(), (next.B - next.A).Unit()) * orientation >= -0.15) continue;
                foreach (StraightAxis axis in axes) foreach (int sign in new int[] { -1, 1 })
                {
                    Segment line = sign == 1 ? previous : next; bool attached = false;
                    foreach (Segment side in axis.Sides)
                        if (((side.A - vertex).Length < tolerance * 0.1 || (side.B - vertex).Length < tolerance * 0.1)
                            && Math.Abs(P.Dot((line.B - line.A).Unit(), axis.Direction)) > 0.95
                            && (line.B - line.A).Length >= axis.Radius * 2) attached = true;
                    if (!attached) continue;
                    var points = new List<P> { vertex }; var owned = new List<Segment>(); double length = 0; P direction = new P();
                    int edgeIndex = sign == 1 ? index : (index + loop.Count - 1) % loop.Count;
                    for (int count = 0; count < loop.Count; count++)
                    {
                        Segment edge = loop[edgeIndex]; P end = sign == 1 ? edge.B : edge.A, u = (end - points[points.Count - 1]).Unit();
                        if (count > 0 && P.Dot(u, direction) < 0.85) break;
                        owned.Add(edge); double size = (end - points[points.Count - 1]).Length, left = axis.Radius * 6 - length;
                        if (size > left) end = points[points.Count - 1] + u * left;
                        points.Add(end); length += Math.Min(size, left); direction = u;
                        if (length >= axis.Radius * 6) break;
                        edgeIndex = (edgeIndex + sign + loop.Count) % loop.Count;
                    }
                    CurvedWall wall = FitCurvedWall(points, axis.Radius, tolerance); if (wall == null) continue;
                    if (Math.Abs(P.Cross(wall.Tangent(0), axis.Direction)) < 0.2) continue;
                    foreach (Segment edge in owned) wall.Edges.Add(edge);
                    P sample = wall.At(wall.Span * 0.6), tangent = wall.Tangent(wall.Span * 0.6), normal = new P(-tangent.Y, tangent.X) * (axis.Radius * 0.1);
                    bool leftInside = region.Inside(sample + normal), rightInside = region.Inside(sample - normal);
                    if (leftInside == rightInside) continue; wall.Inward = leftInside ? 1 : -1;
                    P first; if (!CurvedMidpoint(wall, axis, edges, region, 0, tolerance, out first)) continue;
                    double lastT = 0, lastCross = P.Cross(first - axis.Origin, axis.Direction), rootT = double.NaN;
                    double reach = Math.Min(axis.Radius * 4, wall.Span * 0.8); P root = new P();
                    for (int k = 1; k <= 64; k++)
                    {
                        double t = -reach * k / 64; P mid;
                        if (!CurvedMidpoint(wall, axis, edges, region, t, tolerance, out mid)) break;
                        double cross = P.Cross(mid - axis.Origin, axis.Direction);
                        if (cross * lastCross <= 0)
                        {
                            double low = t, high = lastT; bool valid = true;
                            for (int j = 0; j < 40; j++)
                            {
                                double u = (low + high) * 0.5;
                                if (!CurvedMidpoint(wall, axis, edges, region, u, tolerance, out mid)) { valid = false; break; }
                                if (P.Cross(mid - axis.Origin, axis.Direction) * lastCross > 0) high = u; else low = u;
                            }
                            if (valid) { rootT = (low + high) * 0.5; root = axis.Project(mid); } break;
                        }
                        lastT = t; lastCross = cross;
                    }
                    if (double.IsNaN(rootT) || (root - vertex).Length > axis.Radius * 4 || !region.Inside(root)) continue;
                    foreach (Stroke stroke in strokes) SpliceCurvedCorner(stroke, wall, axis, edges, region, rootT, root, tolerance);
                }
            }
        }
    }
    private static void SpliceCurvedCorner(Stroke stroke, CurvedWall wall, StraightAxis axis, List<Segment> edges, Region region, double rootT, P root, double tolerance)
    {
        var samples = new List<P>(); var parameters = new List<double>();
        for (int k = 0; k <= 64; k++)
        { double t = wall.Span * 0.9 * k / 64; P p; if (!CurvedMidpoint(wall, axis, edges, region, t, tolerance, out p)) break; samples.Add(p); parameters.Add(t); }
        for (int reversed = 0; reversed < 2; reversed++)
        {
            var old = new List<P>(stroke.Points); var oldCorners = new HashSet<int>();
            if (reversed != 0) old.Reverse(); foreach (int c in stroke.Corners) oldCorners.Add(reversed == 0 ? c : old.Count - 1 - c);
            for (int i = 0; i + 2 < old.Count; i++)
            {
                if ((old[i] - axis.Project(old[i])).Length > tolerance * 0.1 || (old[i + 1] - axis.Project(old[i + 1])).Length > tolerance * 0.1
                    || (old[i + 1] - old[i]).Length < axis.Radius || (root - old[i + 1]).Length > axis.Radius * 4
                    || (root - old[i + 1]).Length < tolerance || !region.SegmentInside(old[i], root, tolerance)) continue;
                int join = -1; double joinT = 0, walked = 0;
                for (int k = i + 2; k < old.Count - 1; k++)
                {
                    walked += (old[k] - old[k - 1]).Length; if (walked > axis.Radius * 8 || oldCorners.Contains(k)) break;
                    if ((old[k] - axis.Project(old[k])).Length < axis.Radius * 1.2) continue;
                    double best = double.MaxValue, t = 0;
                    for (int n = 1; n < samples.Count; n++)
                    {
                        P v = samples[n] - samples[n - 1]; if (v.Length <= tolerance * 0.001) continue;
                        double u = Math.Max(0, Math.Min(1, P.Dot(old[k] - samples[n - 1], v) / P.Dot(v, v)));
                        double d = (samples[n - 1] + v * u - old[k]).Length;
                        if (d < best) { best = d; t = parameters[n - 1] + (parameters[n] - parameters[n - 1]) * u; }
                    }
                    if (best <= tolerance * 2 && t > Math.Min(axis.Radius * 1.5, wall.Span * 0.25)) { join = k; joinT = t; break; }
                }
                if (join < 0) continue;
                var output = new List<P>(); var corners = new HashSet<int>();
                for (int k = 0; k <= i; k++) { output.Add(old[k]); if (oldCorners.Contains(k)) corners.Add(output.Count - 1); }
                output.Add(root); corners.Add(output.Count - 1); bool valid = true;
                int count = Math.Max(4, (int)Math.Ceiling((joinT - rootT) / Math.Sqrt(axis.Radius * tolerance) * 2));
                for (int k = 1; k < count; k++)
                { P p; if (!CurvedMidpoint(wall, axis, edges, region, rootT + (joinT - rootT) * k / count, tolerance, out p)) { valid = false; break; } output.Add(p); }
                for (int k = join; k < old.Count; k++) { output.Add(old[k]); if (oldCorners.Contains(k)) corners.Add(output.Count - 1); }
                for (int k = 1; k < output.Count; k++) if (!region.SegmentInside(output[k - 1], output[k], tolerance)) valid = false;
                if (!valid) continue;
                if (reversed != 0) { output.Reverse(); var mapped = new HashSet<int>(); foreach (int c in corners) mapped.Add(output.Count - 1 - c); corners = mapped; }
                stroke.Points.Clear(); stroke.Points.AddRange(output); stroke.Corners.Clear(); foreach (int c in corners) stroke.Corners.Add(c);
                stroke.MeasuredCorners.Add(root);
                return;
            }
        }
    }
    // A flat edge can clip the outside of a sharp turn. Match the consecutive walls
    // on either side of that bevel before replacing any part of the medial path.
    private static void RestoreClippedCorners(List<Stroke> strokes, Region region, List<StraightAxis> axes, double tolerance, bool includeSerifs)
    {
        foreach (List<P> loop in region.Loops)
        {
            List<P> wall = BoundaryVertices(loop, tolerance);
            for (int orientation = 0; orientation < 2; orientation++, wall.Reverse())
            {
                int n = wall.Count;
                for (int i = 0; i < n; i++)
                {
                    P start = wall[i], end = wall[(i + 1) % n], lip = wall[(i + 2) % n], next = wall[(i + 3) % n];
                    P along = (start - end).Unit(), bevel = lip - end;
                    if (Math.Abs(P.Dot(along, bevel.Unit())) > 0.35 || P.Dot((next - lip).Unit(), along) < 0.45) continue;
                    foreach (StraightAxis stem in axes)
                    {
                        if (!stem.Supports(start, end) || bevel.Length < stem.Radius || bevel.Length > stem.Radius * 3) continue;
                        foreach (StraightAxis slope in axes)
                        {
                            if (slope == stem || !slope.Supports(lip, next) || !ShareWallVertex(stem, slope, tolerance)) continue;
                            P across = bevel.Unit(), normal = new P(-across.Y, across.X);
                            if (P.Dot(normal, along) < 0) normal = normal * -1;
                            double cross = P.Cross(stem.Direction, slope.Direction);
                            if (Math.Abs(cross) < 0.15 || Math.Abs(P.Dot(slope.Direction, normal)) >= Math.Abs(P.Dot(stem.Direction, normal))) continue;
                            P miter = stem.Origin + stem.Direction * (P.Cross(slope.Origin - stem.Origin, slope.Direction) / cross);
                            double radius = Math.Min(stem.Radius, slope.Radius), clearance = P.Dot(miter - end, normal);
                            double station = P.Dot(miter - end, across);
                            if (station < 0 || station > bevel.Length || clearance < -radius || clearance >= radius) continue;
                            P corner = miter + stem.Direction * ((radius - clearance) / P.Dot(stem.Direction, normal));
                            double reach = (stem.Radius + slope.Radius) / Math.Abs(cross) + tolerance;
                            if (stem.Outside(corner) > reach || slope.Outside(corner) > reach || !region.Inside(corner)) continue;
                            // Rejoin the diagonal at the near end of its measured pair of walls.
                            double near = Math.Max(slope.Low, Math.Min(slope.High, slope.Parameter(corner)));
                            P contact = slope.Origin + slope.Direction * near;
                            foreach (Stroke stroke in strokes)
                                SpliceBevel(stroke, stem, slope, along, (next - lip).Unit(), corner, contact, reach, region, tolerance);
                        }
                        if (includeSerifs) RestoreSerif(strokes, stem, wall, i, region, tolerance);
                    }
                }
            }
        }
    }
    private static bool ShareWallVertex(StraightAxis a, StraightAxis b, double tolerance)
    {
        foreach (Segment x in a.Sides) foreach (Segment y in b.Sides)
            if (Math.Min(Math.Min((x.A - y.A).Length, (x.A - y.B).Length),
                Math.Min((x.B - y.A).Length, (x.B - y.B).Length)) < tolerance * 0.1) return true;
        return false;
    }
    private static void SpliceBevel(Stroke stroke, StraightAxis stem, StraightAxis slope, P along, P up,
        P corner, P contact, double reach, Region region, double tolerance)
    {
        var p = new List<P>(stroke.Points);
        for (int order = 0; order < 2; order++, p.Reverse())
        {
            for (int i = 0; i + 2 < p.Count; i++)
            {
                if (!stem.OnLine(p[i], tolerance) || !stem.OnLine(p[i + 1], tolerance)
                    || P.Dot(p[i] - p[i + 1], along) < stem.Radius || (p[i + 1] - corner).Length > reach) continue;
                double length = 0;
                for (int j = i + 1; j + 1 < p.Count && length <= 2 * reach; j++)
                {
                    if ((p[j] - corner).Length > reach) break;
                    if (slope.OnLine(p[j], tolerance) && slope.OnLine(p[j + 1], tolerance)
                        && P.Dot(p[j + 1] - p[j], up) >= slope.Radius && P.Dot(p[j + 1] - corner, up) > 0)
                    {
                        var replacement = new List<P> { corner };
                        if (!slope.OnLine(corner, tolerance) && P.Dot(contact - corner, up) > tolerance
                            && P.Dot(p[j + 1] - contact, up) > tolerance) replacement.Add(contact);
                        if (ReplaceCorner(stroke, i + 1, j, order != 0, replacement, 0, true, region, tolerance)) return;
                    }
                    length += (p[j + 1] - p[j]).Length;
                }
            }
        }
    }
    private static void RestoreSerif(List<Stroke> strokes, StraightAxis stem, List<P> loop, int i, Region region, double tolerance)
    {
        int n = loop.Count, first = (i + 2) % n;
        P lip = loop[first], along = (loop[i] - loop[(i + 1) % n]).Unit();
        double wallLength = 0;
        var wall = new List<P> { lip }; P direction = (loop[(first + 1) % n] - lip).Unit();
        if (P.Dot(direction, along) < 0.9) return;
        // Follow the curved flank to its flat terminal cap. Its return wall must end
        // on the other side of the same measured straight stroke.
        for (int k = 1; k < n - 3; k++)
        {
            int j = (first + k) % n; P p = loop[j], q = loop[(j + 1) % n];
            wallLength += (p - wall[wall.Count - 1]).Length;
            wall.Add(p); P next = (q - p).Unit();
            if (P.Dot(direction, next) >= 0.8) { direction = next; continue; }
            P inner = loop[(j + 2) % n], outer = loop[(j + 3) % n];
            if (wall.Count < 5 || !stem.Supports(inner, outer) || P.Dot(outer - inner, along) <= 0
                || P.Dot(direction, along) > 0.6 || P.Dot(direction, (q - inner).Unit()) < 0.9
                || Math.Abs(P.Dot(direction, next)) > 0.3 || Math.Abs(P.Dot(next, (q - inner).Unit())) > 0.3) return;
            double radius = (q - p).Length * 0.5;
            if (radius < stem.Radius * 0.4 || radius > stem.Radius * 1.6 || (inner - q).Length < 2 * radius) return;
            wall.Reverse();
            List<P> axis = SerifAxis(wall, (p + q) * 0.5, radius, stem, tolerance);
            if (axis == null || (axis[axis.Count - 1] - lip).Length > radius * 2.5) return;
            foreach (Stroke stroke in strokes)
            {
                if (stroke.Closed) continue;
                var old = new List<P>(stroke.Points);
                for (int order = 0; order < 2; order++, old.Reverse())
                {
                    // Replace only the free arm leading from this cap onto the stem.
                    if ((old[0] - axis[0]).Length > radius * 1.8 || Math.Abs(P.Cross(old[0] - axis[0], direction)) > radius * 0.6) continue;
                    int degree = 0;
                    foreach (Stroke arm in strokes)
                    {
                        if ((arm.Points[0] - old[0]).Length <= tolerance * 0.01) degree++;
                        if ((arm.Points[arm.Points.Count - 1] - old[0]).Length <= tolerance * 0.01) degree++;
                    }
                    if (degree != 1) continue;
                    double length = 0;
                    for (int m = 1; m + 1 < old.Count; m++)
                    {
                        length += (old[m] - old[m - 1]).Length;
                        if (length > wallLength + (lip - inner).Length + stem.Radius) break;
                        if (!stem.OnLine(old[m], tolerance) || !stem.OnLine(old[m + 1], tolerance)
                            || (old[m] - stem.Project(inner)).Length > 2 * stem.Radius
                            || P.Dot(old[m + 1] - old[m], along) < stem.Radius) continue;
                        if (ReplaceCorner(stroke, 0, m, order != 0, axis, axis.Count - 1, false, region, tolerance)) return;
                    }
                }
            }
            return;
        }
    }
    private static List<P> SerifAxis(List<P> wall, P cap, double radius, StraightAxis stem, double tolerance)
    {
        var points = new List<P> { cap }; P tangent = (wall[1] - wall[0]).Unit();
        int side = Math.Sign(P.Cross(tangent, cap - wall[0]));
        if (side == 0) return null;
        double previous = P.Cross(stem.Direction, cap - stem.Origin);
        for (int i = 1; i < wall.Count; i++)
        {
            P next = i + 1 == wall.Count ? tangent : (wall[i + 1] - wall[i]).Unit();
            P u = (tangent + next).Unit();
            P point = wall[i] + new P(-u.Y, u.X) * (side * radius);
            double distance = P.Cross(stem.Direction, point - stem.Origin);
            if (previous * distance <= 0)
            {
                if (points.Count < 2 || previous == distance) return null;
                P last = points[points.Count - 1];
                AddDistinct(points, stem.Project(last + (point - last) * (previous / (previous - distance))), tolerance);
                // Start inside the cap. The common terminal rule sets the final setback.
                points[0] += (points[1] - cap).Unit() * Math.Min(tolerance * 0.1, (points[1] - cap).Length * 0.1);
                return points;
            }
            AddDistinct(points, point, tolerance); previous = distance; tangent = next;
        }
        return null;
    }
    private static bool ReplaceCorner(Stroke stroke, int first, int last, bool reverse, List<P> replacement,
        int vertex, bool straight, Region region, double tolerance)
    {
        var insert = new List<P>(replacement);
        if (reverse)
        {
            insert.Reverse(); vertex = insert.Count - 1 - vertex;
            int end = stroke.Points.Count - 1 - first; first = stroke.Points.Count - 1 - last; last = end;
        }
        var points = stroke.Points;
        if (first > 0 && !region.SegmentInside(points[first - 1], insert[0], tolerance)) return false;
        for (int i = 1; i < insert.Count; i++) if (!region.SegmentInside(insert[i - 1], insert[i], tolerance)) return false;
        if (last + 1 < points.Count && !region.SegmentInside(insert[insert.Count - 1], points[last + 1], tolerance)) return false;
        var corners = new List<int>(stroke.Corners); stroke.Corners.Clear();
        int removed = last - first + 1;
        foreach (int c in corners)
        {
            if (c < first) stroke.Corners.Add(c);
            if (c > last) stroke.Corners.Add(c + insert.Count - removed);
        }
        points.RemoveRange(first, removed); points.InsertRange(first, insert);
        for (int i = 0; i < insert.Count; i++) if (straight || i == vertex) stroke.Corners.Add(first + i);
        stroke.MeasuredCorners.Add(insert[vertex]);
        return true;
    }
    private static void AddDistinct(List<P> points, P point, double tolerance)
    { if (points.Count == 0 || (points[points.Count - 1] - point).Length > tolerance * 0.001) points.Add(point); }
    private static bool AxisReachesEndpoint(StraightAxis axis, List<P> p, int endpoint, int runEnd,
        List<Stroke> strokes, List<StraightAxis> axes, Region region, double tolerance)
    {
        P end = p[endpoint];
        if (!axis.OnLine(end, tolerance)) return false;
        double length = 0, offset = 0; int first = Math.Min(endpoint, runEnd), last = Math.Max(endpoint, runEnd);
        for (int i = first; i <= last; i++)
        {
            offset = Math.Max(offset, (p[i] - axis.Project(p[i])).Length);
            if (i > first) length += (p[i] - p[i - 1]).Length;
        }
        if (offset <= axis.Radius * 0.6 && length <= axis.Radius * 3) return true;

        // A thin straight serif crossing a thicker stem can pull its medial
        // samples into the stem. Restore its measured line only within the
        // intersection and only when a continuous wall backs the whole interval.
        if (offset > axis.Radius + tolerance) return false;
        int incident = 0;
        foreach (Stroke s in strokes)
        {
            if (s.Points[0].Equals(end)) incident++;
            if (s.Points[s.Points.Count - 1].Equals(end)) incident++;
        }
        if (incident < 3) return false;
        foreach (StraightAxis stem in axes)
        {
            P junction;
            if (!SharpIntersection(axis, stem, region, tolerance, out junction) || (end - junction).Length > tolerance) continue;
            double reach = stem.Radius / Math.Abs(P.Cross(axis.Direction, stem.Direction));
            if (length > 2 * reach + tolerance || (axis.Project(p[runEnd]) - end).Length > reach + tolerance) continue;
            foreach (Segment wall in axis.Sides)
            {
                P along = (wall.B - wall.A).Unit();
                double a = P.Dot(end - wall.A, along), b = P.Dot(p[runEnd] - wall.A, along);
                if (Math.Min(a, b) >= -tolerance && Math.Max(a, b) <= (wall.B - wall.A).Length + tolerance
                    && region.SegmentInside(end, axis.Project(p[runEnd]), tolerance)) return true;
            }
        }
        return false;
    }

    public static List<Bezier> Fit(Stroke stroke, Region region, double tolerance)
    { return FitStroke(stroke,region,tolerance,false); }
    private static List<Bezier> FitStroke(Stroke stroke, Region region, double tolerance, bool measureArcs)
    {
        List<Bezier> result = new List<Bezier>();
        if (stroke.Points.Count < 2) return result;
        List<P> p = stroke.Points;
        // Five percent of the local thickness, capped at the journal's fitting
        // tolerance. The nearest wall along an interval gives a conservative half-width.
        double[] limits = new double[p.Count-1];
        for (int i = 0; i < limits.Length; i++)
            limits[i] = region == null ? tolerance : 0.1 * region.WallClearance(p[i], p[i+1], 10*tolerance);
        if (stroke.Corners.Count > 0)
        {
            int first = 0;
            for (int last = 1; last < p.Count; last++) if (stroke.Corners.Contains(last) || last == p.Count - 1)
            {
                FitRange(p, first, last, (p[first + 1] - p[first]).Unit(),
                    (p[last - 1] - p[last]).Unit(), tolerance, limits, region, result, 0, measureArcs);
                first = last;
            }
        }
        else if (stroke.Closed && p.Count >= 5)
        {
            int middle = (p.Count - 1) / 2;
            P t0 = (p[1] - p[p.Count - 2]).Unit(), tm = (p[middle + 1] - p[middle - 1]).Unit();
            FitRange(p, 0, middle, t0, tm * -1, tolerance, limits, region, result, 0, measureArcs);
            FitRange(p, middle, p.Count - 1, tm, t0 * -1, tolerance, limits, region, result, 0, measureArcs);
        }
        else FitRange(p, 0, p.Count - 1, Tangent(p, 0, 1), Tangent(p, p.Count - 1, -1), tolerance, limits, region, result, 0, measureArcs);
        return result;
    }
    private static P Tangent(List<P> p, int i, int direction)
    {
        int j = i + direction * Math.Min(4, direction > 0 ? p.Count - 1 - i : i);
        return (p[j] - p[i]).Unit();
    }
    private static void FitRange(List<P> p, int first, int last, P start, P end, double tol, double[] limits, Region region, List<Bezier> result, int depth, bool measureArcs, bool preserveTangents = false)
    {
        P a = p[first], d = p[last]; double chord = (d - a).Length;
        if (last - first < 1 || depth > 40) throw new InvalidOperationException("Не удалось сгладить среднюю линию.");
        Segment line = new Segment(a, d); double lastProjection = -1;
        bool monotone = chord > tol * 0.02;
        for (int i = first; i <= last; i++)
        {
            double limit = Math.Min(limits[Math.Max(first,i-1)], limits[Math.Min(last-1,i)]);
            if ((p[i] - Closest(line, p[i])).Length > limit) { monotone = false; break; }
            double projection = chord > 0 ? P.Dot(p[i] - a, d - a) / (chord * chord) : 0;
            if (projection + 1e-5 < lastProjection) monotone = false; lastProjection = projection;
        }
        bool tangentLine = true;
        if (preserveTangents)
        {
            P direction = (d - a).Unit();
            tangentLine = P.Dot(start,direction) > 1 - 1e-9 && P.Dot(end,direction) < -1 + 1e-9;
        }
        if (monotone && tangentLine && SafeCurve(new Bezier { A = a, D = d, Line = true }, region, tol))
        { result.Add(new Bezier { A = a, D = d, Line = true }); return; }
        if (measureArcs && last-first >= 4)
        {
            double limit = tol, arcError;
            for (int i = first; i < last; i++) limit = Math.Min(limit,limits[i]);
            Bezier arc = ProfilePrimitive(p,first,last,limit,out arcError);
            if (arc != null && arc.Sweep != 0
                && P.Dot(arc.StartTangent(),start)>0.995
                && P.Dot(arc.EndTangent(),end)<-0.995
                && HasCircularWalls(arc,region,tol))
            { result.Add(arc); return; }
        }
        int count = last - first + 1; double[] u = new double[count];
        for (int i = 1; i < count; i++) u[i] = u[i - 1] + (p[first + i] - p[first + i - 1]).Length;
        if (u[count - 1] < tol * 0.02) throw new InvalidOperationException("Кривая вырождена.");
        double total = u[count - 1]; for (int i = 1; i < count; i++) u[i] /= total;
        double aa = 0, ab = 0, bb = 0, ra = 0, rb = 0;
        for (int i = 0; i < count; i++)
        {
            double t = u[i], s = 1 - t, b1 = 3 * s * s * t, b2 = 3 * s * t * t;
            P va = start * b1, vb = end * b2, residual = p[first + i] - a * (s * s * s + b1) - d * (b2 + t * t * t);
            aa += P.Dot(va, va); ab += P.Dot(va, vb); bb += P.Dot(vb, vb); ra += P.Dot(va, residual); rb += P.Dot(vb, residual);
        }
        double determinant = aa * bb - ab * ab;
        double alpha = determinant > 1e-20 ? (ra * bb - rb * ab) / determinant : chord / 3;
        double beta = determinant > 1e-20 ? (rb * aa - ra * ab) / determinant : chord / 3;
        if (alpha <= tol * 0.01 || beta <= tol * 0.01 || alpha > total || beta > total) alpha = beta = chord / 3;
        Bezier curve = new Bezier { A = a, B = a + start * alpha, C = d + end * beta, D = d };
        double error = 0; int split = (first + last) / 2;
        for (int i = 1; i < count - 1; i++)
        {
            double e = (curve.At(u[i]) - p[first + i]).Length;
            if (e > error) { error = e; split = first + i; }
        }
        if ((count > 2 || preserveTangents) && error <= tol)
        {
            bool bounded = true;
            for (int i = 0; i+1 < count; i++)
            {
                double t0 = u[i], t1 = u[i+1], dt = t1-t0;
                // Restrict the cubic exactly to these two consecutive measured stations.
                P left = curve.At(t0), right = curve.At(t1);
                P h1 = left + CubicHandle(curve,t0)*dt, h2 = right - CubicHandle(curve,t1)*dt;
                if (WithinAxis(left,h1,h2,right,p[first+i],p[first+i+1],limits[first+i],0)) continue;
                split = (first+last)/2; bounded = false; break;
            }
            if (bounded && SafeCurve(curve, region, tol)) { result.Add(curve); return; }
        }
        if (count == 2)
        {
            if (preserveTangents && !tangentLine)
            {
                // Two sparse stations still admit a tangent-preserving cubic
                // inside their permitted corridor. Bound its full control polygon.
                double handle = Math.Min(chord / 3, limits[first] * 0.8);
                curve.B = a + start * handle;
                curve.C = d + end * handle;
                if (handle <= 0 || !WithinAxis(a,curve.B,curve.C,d,a,d,limits[first],0))
                    throw new InvalidOperationException("Касательная выходит за пределы измеренного участка штриха.");
                result.Add(curve);
                return;
            }
            if (!SafeCurve(new Bezier { A = a, D = d, Line = true }, region, tol)) throw new InvalidOperationException("Средняя линия выходит за выбранную грань.");
            result.Add(new Bezier { A = a, D = d, Line = true }); return;
        }
        if (split <= first || split >= last) split = (first + last) / 2;
        P tangent = (p[split + 1] - p[split - 1]).Unit();
        FitRange(p, first, split, start, tangent * -1, tol, limits, region, result, depth + 1, measureArcs, preserveTangents);
        FitRange(p, split, last, tangent, end, tol, limits, region, result, depth + 1, measureArcs, preserveTangents);
    }
    // One third of the cubic derivative, used to recover its exact subinterval handles.
    private static P CubicHandle(Bezier curve, double t)
    {
        double s = 1-t;
        return (curve.B-curve.A)*(s*s) + (curve.C-curve.B)*(2*s*t) + (curve.D-curve.C)*(t*t);
    }
    private static bool WithinAxis(P a, P b, P c, P d, P start, P end, double limit, int depth)
    {
        // A finite segment with a constant-radius neighborhood is convex. If all
        // four controls are in it, every point of this subcurve is in it as well.
        if ((a-Closest(start,end,a)).Length > limit || (d-Closest(start,end,d)).Length > limit) return false;
        P along = end-start; double epsilon = 1e-12*P.Dot(along,along);
        // Subdivision also bounds the projection of the quadratic derivative.
        // A fit may not introduce a reversal between two forward stations.
        if (P.Dot(b-a,along) < -epsilon || P.Dot(d-c,along) < -epsilon) return false;
        if (P.Dot(c-b,along) >= -epsilon && (b-Closest(start,end,b)).Length <= limit
            && (c-Closest(start,end,c)).Length <= limit) return true;
        if (depth >= 8) return false;
        P ab = (a+b)*0.5, bc = (b+c)*0.5, cd = (c+d)*0.5;
        P abc = (ab+bc)*0.5, bcd = (bc+cd)*0.5, middle = (abc+bcd)*0.5;
        return WithinAxis(a,ab,abc,middle,start,end,limit,depth+1)
            && WithinAxis(middle,bcd,cd,d,start,end,limit,depth+1);
    }
    private static bool SafeCurve(Bezier curve, Region region, double tolerance)
    {
        if (region == null) return true;
        if (curve.Line) return region.SegmentInside(curve.A, curve.D, tolerance);
        return SafePiece(curve.A, curve.B, curve.C, curve.D, region, tolerance, 0);
    }
    private static bool SafePiece(P a, P b, P c, P d, Region region, double tolerance, int depth)
    {
        if (!region.Inside(a) || !region.Inside(d)) return false;
        Segment chord = new Segment(a, d);
        double flatness = Math.Max((b - Closest(chord, b)).Length, (c - Closest(chord, c)).Length);
        if (flatness <= tolerance * 0.125 && region.SegmentInside(a, d, tolerance))
        {
            double required = flatness+tolerance*0.001;
            if (region.WallClearance(a,d,required*2) > required) return true;
        }
        if (depth >= 20) return false;
        P ab = (a + b) * 0.5, bc = (b + c) * 0.5, cd = (c + d) * 0.5, abc = (ab + bc) * 0.5, bcd = (bc + cd) * 0.5, middle = (abc + bcd) * 0.5;
        return SafePiece(a, ab, abc, middle, region, tolerance, depth + 1) && SafePiece(middle, bcd, cd, d, region, tolerance, depth + 1);
    }
}
// END PORTABLE ENGRAVING CENTERLINE CORE
