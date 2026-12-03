// NX_ESKD_Format_GOST_A.cs — Оформление чертежа ЕСКД
// SCRIPT_VERSION: V1.47
// The public GitHub journal carries the verified v111 font; no external download is needed.
// Format dimensioned sheets with stale views without forcing their geometry to rebuild.
// Compatible v110 input to the optional packager is normalized to the v111 face.
// Corrected glyph bounds/metrics preserve outlines and searchable PDF text.
// Distribution filename: NX_ESKD_Format_GOST_A_V1.47.cs.
// Chamfer separator spacing: h/7 on either side; tolerance precision: 3 places.
// Apply to part defaults and existing dimensions on every drawing sheet.
// Delete previous current-sheet frames, title/auxiliary tables and their labels.
// Material grade and standard use explicit wrapped lines before reducing text.
// Upper duplicate designation stays horizontal on every supported sheet.
// Title cells wrap first, then reduce text size; native fitting prevents overflow hashes.
// The embedded ASCON font has its own rights notice; see THIRD_PARTY_NOTICES.md.
// Working filename: NX_ESKD_Format_GOST_A.cs (constant across updates).
// Designation and name start from the current part filename on every launch.
// Saved sheet attributes and INI LastUsed values cannot override these two fields.
// A descriptive filename without a recognizable code fills the complete name.
// The user can still edit both fields in the existing settings menu.
// Siemens NX / Designcenter 2606. CURRENT millimeter drawing sheet, A4 or larger.
// v1.32: unified editable menu for all INI fields, technical requirements and roughness.
// Baseline INI reload is explicit/read-only. Last successful values use [LastUsed]
// in the same INI; write only after the complete NX formatting operation succeeds.
// Cancel makes no changes. No new state/log/report/temp files.
// TT text starts with the agreed three requirements on every launch; user edits
// apply to this run only. Orientation starts from the actual current sheet.
// v1.31: support A4 from either initial orientation; preserve the current selection.
// A4 format label and 180-degree duplicate designation; no title-block scaling.
// Landscape A4 is an optional custom layout; its upper auxiliary panel moves
// to the top strip to avoid overlap. The unified menu identifies portrait as GOST A4.
// Existing A3-A0 layouts, view placement and scale behavior are retained.
// v1.30: restore the approved v1.25 title-block grid and native table line settings.
// No separate version cell; the stored version attribute is retained unchanged.
// Keep the unified dialog, now with six visible fields, and the nested material picker.
// v1.29: one native settings dialog for orientation and drawing fields.
// The existing material picker opens as an owned child; Cancel returns to settings.
// Required fields show inline errors. Apply starts all mutations; Cancel writes nothing.
// INI preview is read-only; the same authorized INI is created/migrated after Apply.
// v1.28: set First Angle Projection on sheets without drafting views.
// Existing views retain their projection; warn once per sheet and continue.
// A rejected projection edit is rolled back locally, without undoing formatting.
// v1.27: fix "Fit method is invalid" for both sheet orientations.
// Compact active table fit methods and recalculate their count; None is padding
// only. Explicit measured sizes precede native Wrap/AutoSizeText fitting.
// v1.26: GOST type-A character spacing for existing and future annotations;
// separate M-prefix gap=0.5 mm at h=3.5; live NX spacing measurements.
// GOST 2.304-81: h=3.5, d=h/14, a=2d; type-A italic outlines are preserved.
// GOST 2.303-68: explicit contour/thin line widths 0.50/0.25 or 0.70/0.35 mm.
// GOST R 2.316-2023: view/section lettering 7 mm for dimension lettering 3.5 mm.
// Main title block 185 x 55, with the earlier grid requested by the user; format designation,
// 20/5/5/5 margins; the chosen column 26 layout is horizontal (180-degree text).
// User chooses horizontal/vertical sheet before any file/model changes.
// Sheet dimensions swap; existing view scale and placement are retained.
// New technical requirements replace the old block; existing INI migrates once.
// Table text prefers discrete GOST sizes and measured wrapping, with native fitting as fallback.
// GOST 2.307-2011: 3-mm/20-degree dimension arrows, 2-mm extension overruns,
// 7-mm baseline/chain intervals. Actual dimension placement still needs review:
// contour-to-first dimension >=10 mm; parallel dimension lines >=7 mm.
// GOST 2.305-2008: section arrows 5+5 mm, 20 degrees, 2.5-mm stroke overhang.
// Letter clearance 2 mm is a chosen layout value, not a numerical GOST mandate.
// GOST 2.306-68: 2-mm section hatch spacing; preserve existing hatch directions.
// GOST 2.309-73: native general Ra 6.3 symbol, 7.5 mm from the inner frame.
// Preserve the confirmed v1.18 section geometry logic: Background=true,
// Medium creation quality, UseOffset=false, one guarded section-view update.
// Apply font/annotation defaults to the current part and existing annotations
// on all its drawing sheets; current-sheet frame/title are rebuilt only here.
// All previous-format cleanup precedes new frame/title creation.
// No reports, logs or temporary files. Only the authorized INI/font installation.
// Dialogs use native Unicode Win32; no Forms or System.Drawing dependencies.
// Run: Tools (Инструменты) > Journal (Журнал) > Play (Воспроизвести).
// One visible Undo mark; no automatic part save. Delete the old sheet format.
// Formatting automation cannot certify engineering contents, geometry or layout.
// Standards 2.303/2.304/2.307 dated 2026 start on 2027-10-01, not yet applicable
// at this revision's review date 2026-09-24.
// Primary API source: Siemens NXOpen/UF headers (NX 2406):
// https://github.com/ugopen/nxopen_lib/tree/main/NX2406/UGOPEN

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using NXOpen;
using NXOpen.Annotations;
using NXOpen.Drawings;
using NXOpen.UF;

public class NX_ESKD_Format_GOST_A
{
    private const string SCRIPT_VERSION = "V1.47";
    private static readonly string Title = "ЕСКД: GOST type A Italic — " + SCRIPT_VERSION +
        " — " + Encoding.UTF8.GetString(Convert.FromBase64String("YnkgQFRvbnlfRm94eHggKFRHKQ=="));
    private const string FontName = "NX_ESKD_GOST_A_Italic_v111";
    private const string FontFaceName = "NX_ESKD_GOST_A_Italic_v111";
    private const string OwnerAttribute = "NX_ESKD_FORMAT_OWNER";
    private const string SettingsFileName = "NX_ESKD_Settings.ini";
    private static string SettingsPath;
    private static Session S;
    private static UFSession U;
    private static Part P;
    private static DrawingSheet Sheet;
    private static int FontIndex;
    private static int ObjectNumber;
    private static string Prefix;
    private static readonly List<string> Warnings = new List<string>();
    private static readonly Dictionary<string, List<string>> ObjectWarnings =
        new Dictionary<string, List<string>>(StringComparer.Ordinal);
    private static readonly List<Tag> SheetViews = new List<Tag>();
    private static readonly List<Tag> Visible = new List<Tag>();
    private static readonly HashSet<Tag> CreatedFormatObjects = new HashSet<Tag>();
    private static readonly List<Tag> CreatedTables = new List<Tag>();
    private static readonly Dictionary<Tag, int> ExpectedCellLineCounts = new Dictionary<Tag, int>();
    private const string TechnicalRequirementsAttribute = "NX_ESKD_TECH_REQUIREMENTS";
    private const string GeneralRoughnessAttribute = "NX_ESKD_GENERAL_ROUGHNESS";
    private static DrawingExtras Extras;
    private static Tag TechnicalRequirementsSheet;

    public static void Main(string[] args)
    {
        S = Session.GetSession();
        U = UFSession.GetUFSession();
        Session.UndoMarkId mark = default(Session.UndoMarkId);
        bool started = false;
        bool fontInstalled = false;
        DrawingUpdateDelay delay = new DrawingUpdateDelay();
        string step = "проверка открытого листа";
        Warnings.Clear(); ObjectWarnings.Clear(); ResetDimensionLinks(); SheetViews.Clear(); Visible.Clear(); ObjectNumber = 0; SettingsPath = "";
        SiemensTemplateFound = false; Prefix = "";
        CreatedFormatObjects.Clear(); CreatedTables.Clear(); ExpectedCellLineCounts.Clear();
        CharacterSpacingFactor = 1.0; GeneralLineFactor = 1.0; LinePitchBaseRatio = 0.0; LinePitchSlopeRatio = 0.0; StyledSheets = 0; StyledTables = 0; StyledViewLabels = 0; StyledSectionLines = 0; StyledDimensions = 0; StyledSectionLabels = 0;
        SectionDefaultsVerified = false;
        SectionGeometryDefaultsVerified = false; UpdatedSectionViews = 0; PositionedSectionLetters = 0; SectionLetterPlacements.Clear(); NormalizedSymmetricTolerances = 0;
        StyledSectionHatches = 0; HatchDefaultsVerified = false;
        ProcessedSectionHatches.Clear(); SectionHatchTargets.Clear();
        Extras = null; TechnicalRequirementsSheet = Tag.Null;
        try
        {
            P = S.Parts.Work;
            if (P == null || S.Parts.Display == null || P.Tag != S.Parts.Display.Tag)
                throw new InvalidOperationException("Откройте чертеж как рабочую деталь.");
            if (S.ApplicationName != "UG_APP_DRAFTING")
                throw new InvalidOperationException("Перейдите в Drafting (Черчение) и откройте лист.");
            Sheet = P.DrawingSheets.CurrentDrawingSheet;
            if (Sheet == null) throw new InvalidOperationException("Откройте нужный лист чертежа.");
            if (P.PartUnits != BasePart.Units.Millimeters || Sheet.Units != DrawingSheet.Unit.Millimeters)
                throw new InvalidOperationException("Нужны единицы Millimeters (Миллиметры) у детали и листа.");
            // Check the sorted sides so the current orientation never affects support.
            if (!IsSupportedSheetSize(Sheet.Length, Sheet.Height))
                throw new InvalidOperationException("Нужен лист А4 (210 × 297 мм) или больше. " +
                    "Текущая ориентация может быть горизонтальной или вертикальной.");

            step = "получение объектов текущего листа";
            CollectSheetObjects();
            step = "чтение постоянных данных из INI";
            Fields fields = ReadFields();
            Fields iniSeed = Fields.From(fields.Values());
            SettingsPath = GetSettingsPath();
            IniSettings settings = IniSettings.Load(SettingsPath, iniSeed);
            settings.ApplyTo(fields, Sheet.HasUserAttribute("NX_ESKD_FIELD_2", NXObject.AttributeType.String, -1));
            Extras = settings.ReadDrawingExtras();
            fields = settings.ApplyLastUsed(fields, Extras);
            // TT text always starts from the approved three items, regardless of the last run.
            // The explicit INI button can load a different baseline for this run.
            Extras.Requirements = IniSettings.InitialRequirements();
            step = "ввод параметров чертежа";
            bool portrait;
            if (!DraftingSetupDialog.Show(U.Ui.GetDefaultParent(), fields, Extras, iniSeed, Sheet.Length, Sheet.Height,
                out fields, out Extras, out portrait)) return;
            double shortSide = Math.Min(Sheet.Length, Sheet.Height), longSide = Math.Max(Sheet.Length, Sheet.Height);
            double targetWidth = portrait ? shortSide : longSide;
            double targetHeight = portrait ? longSide : shortSide;

            // Use exactly the fields accepted in the unified dialog. No INI write
            // occurs until all drawing changes succeed; Cancel is entirely read-only.
            // Snapshot before the first write to the drawing, without opening other sheets.
            step = "чтение исходного состояния размеров";
            Dimension[] startingDimensions = P.Dimensions.ToArray();
            CaptureInitialDimensionLinks(startingDimensions);
            step = "подключение шрифта GOST type A Italic";
            string installedFontPath = FontInstaller.Install();
            fontInstalled = true;
            step = "настройка каталога шрифтов NX";
            string nxFontDirectory = FontInstaller.ConfigureNxFontDirectory(installedFontPath);

            mark = S.SetUndoMark(Session.MarkVisibility.Visible, Title);
            started = true;
            step = "временная задержка автоматического обновления видов";
            if (HasDrawingDimensions)
            {
                delay.Begin();
                CheckDrawingLinks(step);
                step = "проверка видов без открытия листов";
                foreach (DrawingSheet candidate in P.DrawingSheets.ToArray()) PreserveSheetGeometry(candidate);
                CheckDrawingLinks(step);
                step = "определение объектов, на которые опираются размеры";
                RememberDimensionSupports(startingDimensions);
                CheckDrawingLinks(step);
            }
            step = "подключение GOST type A Italic";
            FontIndex = ConnectDrawingFont(nxFontDirectory);

            TechnicalRequirementsSheet = FindTechnicalRequirementsSheet(fields);

            string owner = ReadAttribute(Sheet, OwnerAttribute, "");
            if (owner.Length == 0)
            {
                owner = Guid.NewGuid().ToString("N").Substring(0, 12);
                Sheet.SetUserAttribute(OwnerAttribute, -1, owner, Update.Option.Now);
            }
            Prefix = "ESKD_" + owner + "_";
            step = "настройка рамки";
            DisableNativeBorder();
            CheckDrawingLinks(step);
            step = "удаление прежних рамок, таблиц оформления и надписей";
            DeleteCurrentSheetFormat();
            CheckDrawingLinks(step);
            // Discover the old template at its original size first. The next
            // refresh pass also removes any objects regenerated by resizing.
            step = "изменение ориентации текущего листа";
            ApplySheetOrientation(targetWidth, targetHeight, mark);
            CheckDrawingLinks(step);
            // Settle and clean the OLD template before creating anything new.
            step = "обновление листа перед созданием оформления";
            RefreshFormatSheet(step);
            step = "удаление остатков прежнего оформления";
            DeleteCurrentSheetFormat();
            CheckDrawingLinks(step);
            step = "проверка межбуквенного интервала шрифта";
            CalibrateCharacterSpacing();
            CheckDrawingLinks(step);
            step = "проверка межстрочного интервала шрифта";
            CalibrateGeneralLineSpacing();
            CheckDrawingLinks(step);
            step = "настройки новых аннотаций в текущей детали";
            ApplyProjectDraftingPreferences();
            CheckDrawingLinks(step);
            step = "стрелки разрезов и отступы букв по ЕСКД";
            ApplyStylesToExistingSectionLines();
            CheckDrawingLinks(step);
            step = "геометрия разрезов и оформление аннотаций на всех листах текущей детали";
            ApplyStylesToAllDrawingSheets();
            // Opening other sheets can regenerate the active sheet's template.
            // Complete this last cleanup before creating any ESKD objects.
            step = "удаление остатков оформления после обхода листов";
            RefreshFormatSheet(step);
            DeleteCurrentSheetFormat();
            CheckDrawingLinks(step);
            step = "создание рамки";
            BeginTableTextMeasurement();
            try
            {
                BuildFrame();
                CheckDrawingLinks(step);
                step = "создание основной надписи";
                BuildTitleTable(fields);
                CheckDrawingLinks(step);
                step = "создание служебных граф";
                BuildAuxiliaryTables(fields);
            }
            finally { EndTableTextMeasurement(); }
            CheckDrawingLinks(step);
            step = "общая шероховатость по ГОСТ 2.309";
            BuildGeneralRoughness();
            CheckDrawingLinks(step);
            step = "обновление листа";
            SaveFields(fields);
            RefreshFormatSheet(step);
            // No old-format discovery or deletion is allowed after BuildFrame.
            step = "проверка видимости созданных таблиц ЕСКД";
            EnsureCreatedTablesVisible();
            step = "закрепление настроек новых размеров и обозначений";
            ApplyProjectDraftingPreferences();
            VerifyPartDefaults();
            step = "перерисовка листа";
            U.Disp.RegenerateDisplay();

            AuditFinalSectionLetters();
            AuditFinalSectionHatches();
            step = "проверка текста основной надписи";
            AuditCreatedTableText();
            CheckDrawingLinks(step);
            step = "возврат исходной настройки обновления видов";
            delay.Restore();
            CheckDrawingLinks(step);

            // A persistence problem must not undo a successfully formatted drawing.
            // No LastUsed update is attempted on Cancel or an NX formatting failure.
            try { IniSettings.SaveLastUsed(SettingsPath, iniSeed, fields, Extras); }
            catch (Exception saved)
            {
                Warnings.Add("Чертёж оформлен, но последний ввод не удалось сохранить в INI:\n" +
                    SettingsPath + "\n" + saved.Message);
            }
        }
        catch (Exception ex)
        {

            string status = "Изменения чертежа не выполнялись.";
            if (started)
            {
                try
                {
                    S.UndoToMark(mark, null);
                    status = "NX выполнил общий откат этого запуска.";
                    S.DeleteUndoMark(mark, null);
                }
                catch (Exception undo) { status = "Отмена не завершена: " + undo.Message; }
                try { delay.Restore(); }
                catch (Exception setting) { status += "\nНе удалось восстановить исходную задержку обновления видов: " + ExplainException(setting); }
                try { CheckOriginalRetention(); if (InitialRetention.Count > 0) status += "\nИсходный статус Retained проверен у размеров: " + InitialRetention.Count + "."; }
                catch (Exception check) { status += "\nИсходное состояние размеров не подтверждено: " + ExplainException(check); }
            }
            if (fontInstalled) status += "\nGOST type A Italic установлен для текущего пользователя Windows.";
            ShowDrawingMessage(true, "Этап: " + step + ".\n" + status + "\n\n" + ExplainException(ex));
            return;
        }

        if (Warnings.Count > 0 || ObjectWarnings.Count > 0 || DeferredDimensionCount > 0)
            ShowDrawingMessage(false, "Оформление завершено с замечаниями. Листов обработано: " + StyledSheets +
                ". Размеров с подтверждённым стилем: " + StyledDimensions + ".");

    }

    private static bool OnSheet(Annotation a)
    {
        if (a == null || a.OwningPart == null || a.OwningPart.Tag != P.Tag) return false;
        bool onCurrentSheet;
        if (TrySheetMembership(a.Tag, out onCurrentSheet)) return onCurrentSheet;

        // A table section and its UF tabular note have different tags. NX can
        // report visibility/view dependence on the parent instead of the section.
        TableSection section = a as TableSection;
        if (section != null)
        {
            Tag table;
            U.Tabnot.AskTabularNoteOfSection(section.Tag, out table);
            if (TrySheetMembership(table, out onCurrentSheet)) return onCurrentSheet;
        }

        // UF_DRAW_ask_view_of_note is for notes associated with drawing views.
        // Annotation.GetViews() is PMI-only and must not be used here (3655004).
        if (a is BaseNote)
        {
            try
            {
                Tag ownerView;
                U.Draw.AskViewOfNote(a.Tag, out ownerView);
                if (ownerView != Tag.Null) return SheetViews.Contains(ownerView);
            }
            catch (NXException) { } // Sheet notes need not have an associated member view.
        }
        return false; // Do not modify annotations whose sheet cannot be established.
    }

    private static void Mark(Tag tag, string kind)
    {
        ObjectNumber++;
        U.Obj.SetName(tag, Prefix + kind + ObjectNumber.ToString(CultureInfo.InvariantCulture));
        CreatedFormatObjects.Add(tag);
    }

    private static readonly HashSet<Tag> SheetLayoutObjects = new HashSet<Tag>();
    private static bool SiemensTemplateFound;
    private static readonly HashSet<string> SheetViewNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> AllCurrentViewNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    private static string ViewKey(string name)
    {
        string value = (name ?? "").Trim();
        // uc6409 returns drafting view names with the suffix @0.
        if (value.EndsWith("@0", StringComparison.Ordinal)) value = value.Substring(0, value.Length - 2);
        return value;
    }

    private static void CollectSheetObjects()
    {
        // Rebuild membership after deletions, sheet refreshes and orientation changes.
        SheetViews.Clear(); Visible.Clear(); SheetLayoutObjects.Clear();
        SheetViewNames.Clear(); AllCurrentViewNames.Clear();
        SheetViewNames.Add(ViewKey(Sheet.Name));
        SheetViewNames.Add(ViewKey(Sheet.View.Name));
        foreach (string name in SheetViewNames) AllCurrentViewNames.Add(name);
        SheetViews.Add(Sheet.View.Tag);
        foreach (DraftingView view in Sheet.GetDraftingViews())
        {
            SheetViews.Add(view.Tag);
            AllCurrentViewNames.Add(ViewKey(view.Name));
        }
        foreach (Tag view in SheetViews)
        {
            int nv, nc; Tag[] visible, clipped;
            U.View.AskVisibleObjects(view, out nv, out visible, out nc, out clipped);
            if (visible != null) foreach (Tag tag in visible) if (!Visible.Contains(tag)) Visible.Add(tag);
            if (clipped != null) foreach (Tag tag in clipped) if (!Visible.Contains(tag)) Visible.Add(tag);
            // Unlike the visible-object query this also returns blanked layout
            // objects, and does not depend on zoom or the current sheet crop.
            Tag item = Tag.Null;
            do
            {
                U.View.CycleObjects(view, UFView.CycleObjectsEnum.DependentObjects, ref item);
                if (item == Tag.Null) break;
                if (!Visible.Contains(item)) Visible.Add(item);
                if (view == Sheet.View.Tag) SheetLayoutObjects.Add(item);
            } while (item != Tag.Null);
        }
        ExpandLayoutContainers();
    }

    private static void ExpandLayoutContainers()
    {
        List<Tag> pending = new List<Tag>(SheetLayoutObjects);
        for (int i = 0; i < pending.Count; i++)
        {
            int type, subtype; U.Obj.AskTypeAndSubtype(pending[i], out type, out subtype);
            if (type != UFConstants.UF_group_type) continue;
            int count; Tag[] members; U.Group.AskGroupData(pending[i], out members, out count);
            foreach (Tag member in members)
                if (SheetLayoutObjects.Add(member)) pending.Add(member);
        }
        foreach (TitleBlock block in P.DraftingManager.TitleBlocks.ToArray())
        {
            if (!IsSheetLayoutObject(block.Tag)) continue;
            DefineTitleBlockBuilder builder = P.DraftingManager.TitleBlocks.CreateDefineTitleBlockBuilder(block);
            try
            {
                foreach (TableSection component in builder.Components.GetArray())
                {
                    Tag table; U.Tabnot.AskTabularNoteOfSection(component.Tag, out table);
                    SheetLayoutObjects.Add(component.Tag); SheetLayoutObjects.Add(table);
                }
            }
            finally { builder.Destroy(); }
        }
    }

    private static bool TrySheetMembership(Tag tag, out bool onCurrentSheet)
    {
        onCurrentSheet = false;
        if (tag == Tag.Null) return false;
        if (SheetLayoutObjects.Contains(tag)) { onCurrentSheet = true; return true; }
        try
        {
            int dependent; string name;
            U.View.AskViewDependentStatus(tag, out dependent, out name);
            if (dependent == 1 && !String.IsNullOrEmpty(name))
            {
                if (AllCurrentViewNames.Contains(ViewKey(name))) { onCurrentSheet = true; return true; }
                Tag owner; U.View.AskTagOfViewName(name, out owner);
                if (owner != Tag.Null) { onCurrentSheet = SheetViews.Contains(owner); return true; }
            }
        }
        catch (NXException) { } // Internal table tags can lack this property.
        if (Visible.Contains(tag)) { onCurrentSheet = true; return true; }
        return false;
    }

    private static bool IsSheetLayoutObject(Tag tag)
    {
        if (SheetLayoutObjects.Contains(tag)) return true;
        try
        {
            int dependent; string name;
            U.View.AskViewDependentStatus(tag, out dependent, out name);
            return dependent == 1 && SheetViewNames.Contains(ViewKey(name));
        }
        catch (NXException) { return false; }
    }

    private static string PlainTemplateText(string text)
    {
        return System.Text.RegularExpressions.Regex.Replace(
            System.Text.RegularExpressions.Regex.Replace(text ?? "", "<[^>]*>", " "), "\\s+", " ").ToUpperInvariant();
    }

    private static bool SiemensText(string text)
    {
        string s = PlainTemplateText(text);
        if (s.Contains("SIEMENS") || s.Contains("THIS DRAWING HAS BEEN PRODUCED") ||
            s.Contains("EXAMPLE TEMPLATE") || s.Contains("ALL DIMENSIONS IN") || s.Contains("SH_PROJECTION")) return true;
        int matches = 0;
        foreach (string key in new string[] { "FIRST ISSUED", "DRAWN BY", "CHECKED BY", "APPROVED BY", "SHEET REV" })
            if (s.Contains(key)) matches++;
        return matches >= 2;
    }

    private sealed class ExistingTable
    {
        public Tag Tag;
        public readonly List<Tag> Sections = new List<Tag>();
        public string Text;
        public bool Current;
    }

    private static string TableText(Tag table)
    {
        int nr, nc; U.Tabnot.AskNmRows(table, out nr); U.Tabnot.AskNmColumns(table, out nc);
        StringBuilder text = new StringBuilder();
        for (int r = 0; r < nr; r++)
        {
            Tag row; U.Tabnot.AskNthRow(table, r, out row);
            for (int c = 0; c < nc; c++)
            {
                Tag column, cell; string value;
                U.Tabnot.AskNthColumn(table, c, out column);
                U.Tabnot.AskCellAtRowCol(row, column, out cell);
                U.Tabnot.AskCellText(cell, out value); text.Append(value).Append(" ");
                U.Tabnot.AskEvaluatedCellText(cell, out value); text.Append(value).Append(" ");
            }
        }
        return text.ToString();
    }

    private static List<ExistingTable> ExistingTables(bool includePreviousFormat = false)
    {
        List<ExistingTable> result = new List<ExistingTable>();
        Tag tag = Tag.Null;
        do
        {
            U.Obj.CycleObjsInPart(P.Tag, UFConstants.UF_tabular_note_type, ref tag);
            if (tag == Tag.Null) break;
            int type, subtype; U.Obj.AskTypeAndSubtype(tag, out type, out subtype);
            if (subtype != UFConstants.UF_tabular_note_subtype ||
                (!includePreviousFormat && IsOwnFormatTag(tag))) continue;
            ExistingTable table = new ExistingTable(); table.Tag = tag;
            bool current;
            if (TrySheetMembership(tag, out current) && current) table.Current = true;
            int count; U.Tabnot.AskNmSections(tag, out count);
            for (int i = 0; i < count; i++)
            {
                Tag section; U.Tabnot.AskNthSection(tag, i, out section); table.Sections.Add(section);
                if (TrySheetMembership(section, out current) && current) table.Current = true;
            }
            if (table.Current) { table.Text = TableText(tag); result.Add(table); }
        } while (tag != Tag.Null);
        return result;
    }

    private static bool InTitleArea(Point3d at)
    { return at.X >= Sheet.Length - 190.0 && at.X <= Sheet.Length + 0.5 && at.Y >= -0.5 && at.Y <= 65.0; }

    private static bool TryOrigin(Tag tag, out Point3d origin)
    {
        origin = new Point3d();
        try
        {
            Annotation a = NXOpen.Utilities.NXObjectManager.Get(tag) as Annotation;
            if (a != null) { origin = a.AnnotationOrigin; return true; }
            double[] pt = new double[3]; U.Drf.AskOrigin(tag, pt);
            origin = new Point3d(pt[0], pt[1], pt[2]); return true;
        }
        catch (NXException) { }
        try
        {
            double[] box = new double[6]; U.Modl.AskBoundingBox(tag, box);
            origin = new Point3d(box[0], box[1], box[2]); return true;
        }
        catch (NXException) { return false; }
    }

    private static bool IsLiveTag(Tag tag)
    {
        if (tag == Tag.Null) return false;
        // UF_OBJ_cycle_all also returns temporary/condemned internal objects.
        // Siemens documents that NX may delete or reuse these at any time.
        try { return U.Obj.AskStatus(tag) == UFConstants.UF_OBJ_ALIVE; }
        catch (NXException) { return false; }
    }

    private static bool HasOwnFormatName(Tag tag)
    {
        if (tag == Tag.Null || String.IsNullOrEmpty(Prefix)) return false;
        try
        {
            string name; U.Obj.AskName(tag, out name);
            return name != null && name.StartsWith(Prefix, StringComparison.Ordinal);
        }
        catch (NXException) { return false; }
    }

    private static bool IsOwnFormatTag(Tag tag)
    {
        if (CreatedFormatObjects.Contains(tag) || HasOwnFormatName(tag)) return true;
        // Technical requirements can live on the first sheet while the format
        // is rebuilt on another sheet. Never classify them as Siemens content.
        if (IsLiveTag(tag))
        {
            try
            {
                NXObject owned = NXOpen.Utilities.NXObjectManager.Get(tag) as NXObject;
                if (owned != null && owned.HasUserAttribute(TechnicalRequirementsAttribute, NXObject.AttributeType.String, -1))
                    return true;
            }
            catch (NXException) { } // Some native layout objects have no managed wrapper.
        }
        // The visible TableSection need not inherit the name of its UF table.
        try
        {
            TableSection section = NXOpen.Utilities.NXObjectManager.Get(tag) as TableSection;
            if (section == null) return false;
            Tag parent; U.Tabnot.AskTabularNoteOfSection(tag, out parent);
            return HasOwnFormatName(parent);
        }
        catch (NXException) { return false; }
    }

    private static bool HasPreviousFormatName(Tag tag)
    {
        string name;
        try { U.Obj.AskName(tag, out name); }
        catch (NXException) { return false; }
        // Copied sheets can retain a different owner's names. Membership,
        // established separately, is mandatory even for a matching prefix.
        return System.Text.RegularExpressions.Regex.IsMatch(name ?? "",
            @"^ESKD_[0-9a-fA-F]{12}_(L[0-9]+|T[0-9]+|FORMAT_[0-9]+|R_(MAIN|OTHER)_[0-9]+)$");
    }

    private static bool IsProtectedLayoutAnnotation(TaggedObject obj)
    {
        if (obj is Dimension || obj is DraftingView || obj is DrawingSheet) return true;
        if (obj != null && DimensionSupports.ContainsKey(obj.Tag)) return true;
        NXObject named = obj as NXObject;
        return named != null && named.HasUserAttribute(TechnicalRequirementsAttribute, NXObject.AttributeType.String, -1);
    }

    private static bool InAuxiliaryArea(Point3d at)
    {
        double top = Sheet.Height - 5.0;
        bool side = at.X >= 4.5 && at.X <= 20.5 && at.Y >= 4.5 && at.Y <= top + 0.5;
        bool duplicate = at.X >= 19.5 && at.X <= 90.5 && at.Y >= top - 14.5 && at.Y <= top + 0.5;
        // Also remove the vertical duplicate produced by older revisions.
        bool oldDuplicate = at.X >= 19.5 && at.X <= 34.5 && at.Y >= top - 70.5 && at.Y <= top + 0.5;
        bool landscapeA4 = Sheet.Height < 280.0 && at.X >= 99.5 && at.X <= 220.5 &&
            at.Y >= top - 12.5 && at.Y <= top + 0.5;
        return side || duplicate || oldDuplicate || landscapeA4;
    }

    private static bool InFormatArea(Point3d at)
    { return InTitleArea(at) || InAuxiliaryArea(at); }

    private static bool TableInFormatArea(ExistingTable table)
    {
        foreach (Tag section in table.Sections)
        {
            Point3d at;
            if (IsSheetLayoutObject(section) && TryOrigin(section, out at) && InFormatArea(at)) return true;
        }
        return false;
    }

    private static bool IsBorderLine(TaggedObject obj)
    {
        NXOpen.Line line = obj as NXOpen.Line;
        if (line == null) return false;
        Point3d a = line.StartPoint, b = line.EndPoint;
        double width = Sheet.Length, height = Sheet.Height;
        // Only long sheet-owned edge lines; never infer a border from an
        // arbitrary drawing curve or an edge projected into a member view.
        if (Math.Abs(a.X - b.X) < 0.01 && Math.Abs(a.Y - b.Y) >= height * 0.5)
            return (a.X >= -0.5 && a.X <= 20.5) || (a.X >= width - 5.5 && a.X <= width + 0.5);
        if (Math.Abs(a.Y - b.Y) < 0.01 && Math.Abs(a.X - b.X) >= width * 0.5)
            return (a.Y >= -0.5 && a.Y <= 5.5) || (a.Y >= height - 5.5 && a.Y <= height + 0.5);
        return false;
    }

    private static bool CurveInFormatArea(Tag tag, bool siemens)
    {
        double[] box = new double[6];
        U.Modl.AskBoundingBox(tag, box);
        Point3d low = new Point3d(box[0], box[1], 0), high = new Point3d(box[3], box[4], 0);
        if ((InTitleArea(low) && InTitleArea(high)) ||
            (InAuxiliaryArea(low) && InAuxiliaryArea(high))) return true;
        return siemens && box[0] >= Sheet.Length - 250 && box[3] <= Sheet.Length - 170 &&
            box[1] >= 5 && box[4] <= 50;
    }

    private static void DeleteCurrentSheetFormat()
    {
        RequireTemplateCleanupPhase();
        CollectSheetObjects();
        List<ExistingTable> tables = ExistingTables(true);
        HashSet<Tag> parents = new HashSet<Tag>();
        HashSet<Tag> tableTags = new HashSet<Tag>();
        HashSet<Tag> details = new HashSet<Tag>();
        bool siemens = SiemensTemplateFound;
        foreach (ExistingTable table in tables)
        {
            bool recognized = SiemensText(table.Text);
            if (recognized) siemens = true;
            if (recognized || HasPreviousFormatName(table.Tag) || TableInFormatArea(table))
            {
                tableTags.Add(table.Tag);
                foreach (Tag section in table.Sections) details.Add(section);
            }
        }

        // Collect all components first. Never delete an object while its
        // DefineTitleBlockBuilder or the native object iterator is active.
        foreach (TitleBlock block in P.DraftingManager.TitleBlocks.ToArray())
        {
            DefineTitleBlockBuilder builder = P.DraftingManager.TitleBlocks.CreateDefineTitleBlockBuilder(block);
            try
            {
                TableSection[] components = builder.Components.GetArray();
                bool current = IsSheetLayoutObject(block.Tag);
                foreach (TableSection component in components)
                    foreach (ExistingTable table in tables)
                        if (table.Sections.Contains(component.Tag)) current = true;
                if (!current) continue;
                parents.Add(block.Tag);
                foreach (TableSection component in components)
                    foreach (ExistingTable table in tables)
                        if (table.Sections.Contains(component.Tag))
                        {
                            tableTags.Add(table.Tag);
                            foreach (Tag section in table.Sections) details.Add(section);
                        }
            }
            finally { builder.Destroy(); }
        }

        List<Tag> layout = new List<Tag>();
        Tag item = Tag.Null;
        while ((item = U.Obj.CycleAll(P.Tag, item)) != Tag.Null)
            if (IsLiveTag(item) && IsSheetLayoutObject(item)) layout.Add(item);
        foreach (Tag tag in layout)
        {
            TaggedObject obj;
            try { obj = NXOpen.Utilities.NXObjectManager.Get(tag); }
            catch (NXException) { continue; }
            if (IsProtectedLayoutAnnotation(obj)) continue;
            BaseNote note = obj as BaseNote;
            if (note != null && SiemensText(String.Join(" ", note.GetText()))) siemens = true;
        }
        foreach (Tag tag in layout)
        {
            if (parents.Contains(tag) || tableTags.Contains(tag) || details.Contains(tag)) continue;
            TaggedObject obj;
            try { obj = NXOpen.Utilities.NXObjectManager.Get(tag); }
            catch (NXException) { continue; }
            if (IsProtectedLayoutAnnotation(obj)) continue;
            if (HasPreviousFormatName(tag) || IsBorderLine(obj)) { details.Add(tag); continue; }
            DisplayableObject display = obj as DisplayableObject;
            if (display == null) continue;
            string typeName = obj.GetType().Name;
            bool symbol = typeName.IndexOf("CustomSymbol", StringComparison.OrdinalIgnoreCase) >= 0;
            bool image = typeName.IndexOf("Image", StringComparison.OrdinalIgnoreCase) >= 0 ||
                typeName.IndexOf("Raster", StringComparison.OrdinalIgnoreCase) >= 0;
            BaseNote note = obj as BaseNote;
            bool format = note != null || symbol || image;
            if (format)
            {
                Point3d at;
                bool knownText = SiemensText(display.Name) ||
                    (note != null && SiemensText(String.Join(" ", note.GetText())));
                if (knownText) { details.Add(tag); continue; }
                if (TryOrigin(tag, out at))
                {
                    bool projection = siemens && symbol && at.X >= Sheet.Length - 250 &&
                        at.X <= Sheet.Length - 170 && at.Y >= 0 && at.Y <= 50;
                    bool formatLabel = note != null && at.Y >= -0.5 && at.Y <= 5.0 &&
                        PlainTemplateText(String.Join(" ", note.GetText())).TrimStart().StartsWith("ФОРМАТ", StringComparison.Ordinal);
                    if (InFormatArea(at) || projection || formatLabel) details.Add(tag);
                }
            }
            if (obj is NXOpen.Curve && CurveInFormatArea(tag, siemens)) details.Add(tag);
        }

        // Delete definitions, complete tables (including cell text), then any
        // surviving loose lines/labels/images. A parent can delete its children.
        DeleteFormatObjects(parents);
        DeleteFormatObjects(tableTags);
        DeleteFormatObjects(details);
        SiemensTemplateFound = siemens;
        CollectSheetObjects();
    }

    private static void DeleteFormatObjects(IEnumerable<Tag> tags)
    {
        foreach (Tag tag in tags)
        {
            if (!IsLiveTag(tag)) continue;
            try { U.Obj.DeleteObject(tag); }
            catch (NXException ex)
            {
                if (IsLiveTag(tag))
                    throw new InvalidOperationException("Не удалось удалить элемент прежнего оформления. " +
                        "Новая рамка не будет наложена поверх старой: " + ex.Message, ex);
            }
            if (IsLiveTag(tag))
                throw new InvalidOperationException("NX оставил элемент прежнего оформления после удаления.");
        }
    }

    private static void RequireTemplateCleanupPhase()
    {
        // A second search by position cannot reliably distinguish regenerated
        // NX table display objects from the old Siemens template. Close the
        // entire cleanup phase as soon as the first ESKD object is created.
        if (CreatedFormatObjects.Count != 0)
            throw new InvalidOperationException("Удаление старого оформления вызвано после создания нового оформления ЕСКД.");
    }

    private static void EnsureCreatedTablesVisible()
    {
        foreach (Tag table in CreatedTables)
        {
            if (!IsLiveTag(table))
                throw new InvalidOperationException("NX не сохранил созданную таблицу ЕСКД после обновления листа.");
            U.Tabnot.Update(table);
            // A UF table may have a non-displayable parent; its current sections
            // are the visible objects. Resolve them again after the refresh.
            UnblankCreatedObject(table, false);
            int count; U.Tabnot.AskNmSections(table, out count);
            if (count < 1)
                throw new InvalidOperationException("У созданной таблицы ЕСКД нет отображаемых секций.");
            for (int i = 0; i < count; i++)
            {
                Tag section; U.Tabnot.AskNthSection(table, i, out section);
                CreatedFormatObjects.Add(section);
                UnblankCreatedObject(section, true);
            }
        }

    }

    private static void UnblankCreatedObject(Tag tag, bool requiredSection)
    {
        if (!CreatedFormatObjects.Contains(tag) || !IsLiveTag(tag))
            throw new InvalidOperationException("Не найдена секция созданной таблицы ЕСКД.");
        DisplayableObject display = null;
        try { display = NXOpen.Utilities.NXObjectManager.Get(tag) as DisplayableObject; }
        catch (NXException) { } // A native table parent need not have an NXOpen wrapper.
        if (display != null)
        {
            display.Unblank();
            if (display.IsBlanked)
                throw new InvalidOperationException("NX оставил созданную таблицу ЕСКД скрытой.");
        }
        else if (requiredSection)
        {
            // Only the known new table section is allowed through this fallback.
            U.Obj.SetBlankStatus(tag, UFConstants.UF_OBJ_NOT_BLANKED);
        }
    }

    private const double SheetSizeTolerance = 0.01;

    private static bool IsSupportedSheetSize(double width, double height)
    {
        if (Double.IsNaN(width) || Double.IsInfinity(width) ||
            Double.IsNaN(height) || Double.IsInfinity(height)) return false;
        return Math.Min(width, height) >= 210.0 - SheetSizeTolerance &&
            Math.Max(width, height) >= 297.0 - SheetSizeTolerance;
    }

    private static string BasicSheetFormat(double width, double height)
    {
        double shorter = Math.Min(width, height), longer = Math.Max(width, height);
        double[,] basic = new double[,] { { 210, 297 }, { 297, 420 }, { 420, 594 }, { 594, 841 }, { 841, 1189 } };
        string[] names = new string[] { "А4", "А3", "А2", "А1", "А0" };
        for (int i = 0; i < names.Length; i++)
            if (Math.Abs(shorter - basic[i, 0]) < SheetSizeTolerance &&
                Math.Abs(longer - basic[i, 1]) < SheetSizeTolerance) return names[i];
        return "";
    }

    private static void ApplySheetOrientation(double width, double height, Session.UndoMarkId mark)
    {
        if (Math.Abs(Sheet.Length - width) < 0.001 && Math.Abs(Sheet.Height - height) < 0.001) return;
        RequireTemplateCleanupPhase();
        Tag sheetTag = Sheet.Tag;
        double numerator, denominator;
        Sheet.GetScale(out numerator, out denominator);
        DraftingDrawingSheet drawingSheet = Sheet as DraftingDrawingSheet;
        if (drawingSheet == null)
            throw new InvalidOperationException("Текущий лист не является листом Drafting (Черчение).");
        DraftingDrawingSheetBuilder builder = P.DraftingDrawingSheets.CreateDraftingDrawingSheetBuilder(drawingSheet);
        try
        {
            // Edit the same sheet. Keep its scale, projection method, name,
            // number and associated views; no replacement template is inserted.
            builder.Option = DrawingSheetBuilder.SheetOption.CustomSize;
            builder.Height = height;
            builder.Length = width;
            builder.Commit();
        }
        finally { builder.Destroy(); }
        int errors = S.UpdateManager.DoUpdate(mark);
        if (errors != 0)
            throw new InvalidOperationException("NX сообщил ошибки при изменении формата листа: " +
                errors.ToString(CultureInfo.InvariantCulture) + ".");
        Sheet = NXOpen.Utilities.NXObjectManager.Get(sheetTag) as DrawingSheet;
        if (Sheet == null || Math.Abs(Sheet.Length - width) > 0.001 || Math.Abs(Sheet.Height - height) > 0.001)
            throw new InvalidOperationException("NX не подтвердил выбранные ширину и высоту листа.");
        double afterNumerator, afterDenominator;
        Sheet.GetScale(out afterNumerator, out afterDenominator);
        if (Math.Abs(afterNumerator - numerator) > 0.000001 || Math.Abs(afterDenominator - denominator) > 0.000001)
            throw new InvalidOperationException("NX изменил масштаб при смене ориентации листа. Изменения будут отменены.");
        DisableNativeBorder();
    }

    private static void ApplyFirstAngleProjection(string sheetName)
    {
        Tag sheetTag = Sheet.Tag;
        Session.UndoMarkId localMark = default(Session.UndoMarkId);
        bool marked = false;
        try
        {
            if (Sheet.ProjectionAngle == DrawingSheet.ProjectionAngleType.FirstAngle) return;

            // Treat a sheet with any real drafting view as an existing drawing.
            // Do this before creating a builder or an Undo mark. Do not remove,
            // move or convert views to work around NX's projected-view lock.
            // Decoration views belonging to a sheet template do not count.
            foreach (DraftingView view in Sheet.GetDraftingViews())
            {
                if (view.IsDecoration) continue;
                Warnings.Add("Лист «" + sheetName + "»: уже содержит виды. " +
                    "Сохранено 3rd Angle Projection (Проецирование в третьем угле). " +
                    "Журнал не меняет проекцию листа с существующими видами. " +
                    "На новом листе запускайте скрипт до добавления видов — первый угол установится автоматически.");
                return;
            }

            DraftingDrawingSheet drawingSheet = Sheet as DraftingDrawingSheet;
            if (drawingSheet == null)
                throw new InvalidOperationException("NX не предоставил редактируемый лист Drafting (Черчение).");
            double width = Sheet.Length, height = Sheet.Height;
            double numerator, denominator;
            Sheet.GetScale(out numerator, out denominator);
            localMark = S.SetUndoMark(Session.MarkVisibility.Invisible, "Первый угол проецирования ЕСКД");
            marked = true;
            DraftingDrawingSheetBuilder builder =
                P.DraftingDrawingSheets.CreateDraftingDrawingSheetBuilder(drawingSheet);
            try
            {
                // Change only projection. The chosen portrait/landscape size,
                // scale, sheet name and existing sheet contents stay in place.
                builder.ProjectionAngle = DrawingSheetBuilder.SheetProjectionAngle.First;
                builder.Commit();
            }
            finally { builder.Destroy(); }
            int errors = S.UpdateManager.DoUpdate(localMark);
            if (errors != 0)
                throw new InvalidOperationException("NX сообщил ошибки обновления листа: " +
                    errors.ToString(CultureInfo.InvariantCulture) + ".");
            Sheet = NXOpen.Utilities.NXObjectManager.Get(sheetTag) as DrawingSheet;
            if (Sheet == null || Sheet.ProjectionAngle != DrawingSheet.ProjectionAngleType.FirstAngle)
                throw new InvalidOperationException("NX не подтвердил 1st Angle Projection (Проецирование в первом угле).");
            double afterNumerator, afterDenominator;
            Sheet.GetScale(out afterNumerator, out afterDenominator);
            if (Math.Abs(Sheet.Length - width) > 0.001 || Math.Abs(Sheet.Height - height) > 0.001 ||
                Math.Abs(afterNumerator - numerator) > 0.000001 ||
                Math.Abs(afterDenominator - denominator) > 0.000001)
                throw new InvalidOperationException("NX изменил размер или масштаб листа вместе с проецированием.");
        }
        catch (Exception ex)
        {
            // A rejected edit must not undo the main script. Only revert this
            // optional projection change; the caller continues styling the sheet.
            if (marked)
            {
                S.UndoToMark(localMark, null);
                Sheet = (DrawingSheet)NXOpen.Utilities.NXObjectManager.Get(sheetTag);
            }
            Warnings.Add("Лист «" + sheetName + "»: не удалось установить " +
                "1st Angle Projection (Проецирование в первом угле). " +
                "Исходное проецирование сохранено; остальное оформление продолжено. Причина: " + ex.Message);
        }
        finally { if (marked) S.DeleteUndoMark(localMark, null); }
    }

    private static void DisableNativeBorder()
    {
        if (Sheet.BordersAndZones == null) return;
        BordersAndZonesBuilder b = P.Drafting.BordersAndZonesObjects.CreateBordersAndZonesBuilder(Sheet.BordersAndZones);
        try
        {
            // Method.None is rejected by NX 2606 (580048). Keep the existing
            // method and disable the border/mark/zone features individually.
            b.BorderAndZoneStyle.SheetBorderSettingsStyle.CreateBorders = false;
            b.BorderAndZoneStyle.SheetBorderSettingsStyle.CreateTrimmingMarks = false;
            b.BorderAndZoneStyle.SheetZoneSettingsStyle.CreateZones = false;
            b.BorderAndZoneStyle.SheetZoneSettingsStyle.CreateZoneLabels = false;
            b.BorderAndZoneStyle.SheetZoneSettingsStyle.CreateZoneMarkings = false;
            b.BorderAndZoneStyle.SheetMarginSettingsStyle.CreateUntrimmedMargins = false;
            b.Commit();
        }
        finally { b.Destroy(); }
    }

    private static Lettering FontLettering(Lettering text, double height)
    {
        text.Cfw.Font = FontIndex;
        text.Cfw.Color = 216;
        text.Cfw.Width = LineWidth.Thin;
        // The sole face already contains the user's inclined glyph contours.
        text.Italic = false;
        text.AspectRatio = 1.0;
        text.SymbolAspectRatio = 1.0;
        text.CharacterSpaceFactor = CharacterSpacingFactor;
        text.Size = height;
        return text;
    }

    // Values are in millimeters on the drawing, independent of view scale.
    private const double MainTextHeight = 3.5;
    private const double StackedToleranceHeight = 2.5;
    private const double DimensionLineGap = 1.0;
    private const double AppendedTextGapFactor = 1.0 / 7.0;
    // Chamfer spacing is an independent native factor of text height, not
    // the font-dependent CharacterSpacingFactor below. h/7 = 0.5 mm at h=3.5.
    private const double ChamferTextGapFactor = 1.0 / 7.0;
    private const int ToleranceDisplayPrecision = 3;
    // GOST 2.304-81, table 1: type A has a=2d=h/7, d=h/14.
    // NX exposes a font-dependent multiplier, NOT a distance in millimeters.
    // Calibrate against the supplied font's H and M advances before applying it.
    private static double CharacterSpacingFactor = 1.0;
    private static double GeneralLineFactor = 1.0;
    private static double LinePitchBaseRatio = 0.0, LinePitchSlopeRatio = 0.0;
    private sealed class LineProfile
    {
        public readonly NXOpen.Preferences.Width Contour, ThinView;
        public readonly DisplayableObject.ObjectWidth ContourObject, ThinObject;
        public readonly LineWidth ThinAnnotation, GeneralRoughness;
        public readonly int NativeThin;
        public LineProfile(DrawingSheet sheet)
        {
            // Standard NX widths: Three=0.25, Four=0.35, Five=0.50, Six=0.70 mm.
            // GOST 2.303: s=0.5..1.4 mm; thin=s/3..s/2. Table 2 requires
            // at least 0.3 mm when the longer sheet side is >=841 mm.
            bool large = Math.Max(sheet.Length, sheet.Height) >= 840.999;
            Contour = large ? NXOpen.Preferences.Width.Six : NXOpen.Preferences.Width.Five;
            ThinView = large ? NXOpen.Preferences.Width.Four : NXOpen.Preferences.Width.Three;
            ContourObject = large ? DisplayableObject.ObjectWidth.Six : DisplayableObject.ObjectWidth.Five;
            ThinObject = large ? DisplayableObject.ObjectWidth.Four : DisplayableObject.ObjectWidth.Three;
            ThinAnnotation = large ? LineWidth.Four : LineWidth.Three;
            GeneralRoughness = large ? LineWidth.Five : LineWidth.Four;
            NativeThin = large ? 9 : 8; // UF_DRF widths, NOT UF_OBJ widths.
        }
    }

    private static void ApplyAnnotationLineWidths(StyleBuilder style)
    {
        LineWidth thin = new LineProfile(Sheet).ThinAnnotation;
        LineArrowStyleBuilder lines = style.LineArrowStyle;
        lines.FirstArrowheadWidth = thin; lines.SecondArrowheadWidth = thin;
        lines.FirstArrowLineWidth = thin; lines.SecondArrowLineWidth = thin;
        lines.FirstExtensionLineWidth = thin; lines.SecondExtensionLineWidth = thin;
        SymbolStyleBuilder symbols = style.SymbolStyle;
        symbols.CenterlineSymbolWidth = thin;
        symbols.GdtSymbolWidth = thin; symbols.GdtSymbolFont = DisplayableObject.ObjectFont.Solid;
        symbols.IdSymbolWidth = thin; symbols.IdSymbolFont = DisplayableObject.ObjectFont.Solid;
        symbols.IntersectionSymbolWidth = thin; symbols.TargetSymbolWidth = thin;
        symbols.SurfaceFinishWidth = thin; symbols.SurfaceFinishFont = DisplayableObject.ObjectFont.Solid;
        symbols.DraftingSurfaceFinishStandard = SurfaceFinishStandard.Eskd;
        symbols.EdgeConditionWidth = thin;
    }

    // UF_DRAW suppression controls implicit member-view regeneration in the displayed root part.
    // Explicit UpdateOneView calls must still be excluded on protected sheets.
    private sealed class DrawingUpdateDelay
    {
        private bool captured, original;
        private static bool Read() { bool value; U.Draw.AskSuppressViewUpdat(out value); return value; }
        public void Begin()
        {
            original = Read(); captured = true;
            if (!original) U.Draw.SetSuppressViewUpdat(true);
            if (!Read()) throw new InvalidOperationException("NX не подтвердил временную задержку обновления видов.");
        }
        public void Restore()
        {
            if (!captured) return;
            if (Read() != original) U.Draw.SetSuppressViewUpdat(original);
            if (Read() != original) throw new InvalidOperationException("NX не подтвердил возврат исходной настройки обновления видов.");
        }
    }

    private static readonly Dictionary<Tag, bool> ProtectedSheets = new Dictionary<Tag, bool>();
    private static readonly Dictionary<Tag, bool> PendingSectionUpdates = new Dictionary<Tag, bool>();
    private static List<Tag> CurrentLinkedSections(Tag[] children)
    {
        List<Tag> current = new List<Tag>();
        if (HasDrawingDimensions && children != null)
            foreach (Tag tag in children)
            {
                SectionView section = NXOpen.Utilities.NXObjectManager.Get(tag) as SectionView;
                if (section != null && !section.IsOutOfDate) current.Add(tag);
            }
        return current;
    }
    private static void RecordSectionLineEffect(List<Tag> previouslyCurrent)
    {
        // Only a section that was current immediately before its OWN line edit can use the normal section pass.
        foreach (Tag tag in previouslyCurrent)
        {
            SectionView section = NXOpen.Utilities.NXObjectManager.Get(tag) as SectionView;
            if (section != null && section.IsOutOfDate) PendingSectionUpdates[tag] = true;
        }
    }
    private static bool PreserveSheetGeometry(DrawingSheet sheet)
    {
        if (!HasDrawingDimensions) return false;
        if (ProtectedSheets.ContainsKey(sheet.Tag)) return true;
        List<string> reasons = new List<string>();
        try
        {
            foreach (DraftingView v in sheet.GetDraftingViews())
            {
                if (v.IsDecoration || v.IsSlave || !v.IsOutOfDate) continue;
                if (v is SectionView && PendingSectionUpdates.ContainsKey(v.Tag)) continue;
                reasons.Add("Вид «" + v.Name + "» (tag " + v.Tag + ") — Out of Date (не обновлён).");
            }
        }
        catch (Exception ex) { reasons.Add("Состояние видов не удалось прочитать: " + ExplainException(ex)); }
        if (reasons.Count == 0) return false;
        ProtectedSheets.Add(sheet.Tag, true);
        AddObjectIssue("Сохранение геометрии, лист «" + sheet.Name + "»", sheet.Tag, String.Join("\n", reasons.ToArray()) +
            " Геометрия видов, разрезы и их обозначения на этом листе оставлены без перестроения. " +
            "Оформление связанных размеров проверяется отдельно.");
        return true;
    }

    private static void RefreshFormatSheet(string stage)
    {
        // RefreshCurrentSheet is unnecessary for sheet graphics if the member views must stay as-is.
        if (PreserveSheetGeometry(Sheet)) U.Disp.RegenerateDisplay();
        else P.DrawingSheets.RefreshCurrentSheet();
        CheckDrawingLinks(stage);
    }

    private static void OpenFormatSheet(DrawingSheet sheet)
    {
        DrawingSheet current = P.DrawingSheets.CurrentDrawingSheet;
        if (current != null && current.Tag == sheet.Tag) return;
        string name = sheet.Name;
        sheet.Open();
        if (P.DrawingSheets.CurrentDrawingSheet == null || P.DrawingSheets.CurrentDrawingSheet.Tag != sheet.Tag)
            throw new InvalidOperationException("NX не подтвердил открытие листа «" + name + "».");
        CheckDrawingLinks("открытие листа «" + name + "»");
    }

    private static void ApplyCurrentViewLineWidths(string sheetName)
    {
        if (PreserveSheetGeometry(Sheet)) return;
        LineProfile widths = new LineProfile(Sheet);
        Tag sheetTag = Sheet.Tag;
        List<Tag> tags = new List<Tag>();
        foreach (DraftingView view in Sheet.GetDraftingViews())
        {
            try { tags.Add(view.Tag); }
            catch (NXException ex) { AddStyleWarning("Список видов, лист «" + sheetName + "»", Tag.Null, ex); }
        }
        foreach (Tag tag in tags)
        {
            string context = "Вид, лист «" + sheetName + "»";
            bool section, stale;
            try
            {
                DraftingView v = (DraftingView)NXOpen.Utilities.NXObjectManager.Get(tag);
                if (v.IsDecoration || v.IsSlave) continue;
                context = "Вид «" + v.Name + "», лист «" + sheetName + "»";
                section = v is SectionView;
                if (section && HasDrawingDimensions) continue; // Its widths and geometry share one checked section update.
                stale = !section && v.IsOutOfDate;
            }
            catch (Exception ex) { AddStyleWarning(context, tag, ex); continue; }

            // On an old drawing Commit can try to rebuild the view itself (NX 731018).
            // Resolve the model first. A later cosmetic failure must not undo that refresh.
            Action refresh = delegate { UpdateOneViewChecked(sheetTag, tag); };
            if (stale && PreserveSheetGeometry(Sheet)) return;
            if (stale && TryViewStep(tag, context, "обновление исходного вида до оформления", refresh) != ViewStep.Done) continue;

            bool visible, hidden;
            try
            {
                DraftingView v = (DraftingView)NXOpen.Utilities.NXObjectManager.Get(tag);
                visible = v.Style.VisibleLines.VisibleWidth != widths.Contour;
                hidden = v.Style.HiddenLines.HiddenlineWidth != widths.ThinView;
            }
            catch (Exception ex) { AddStyleWarning(context, tag, ex); continue; }
            if (!visible && !hidden) continue;
            Action writeWidths = delegate
            {
                DraftingView v = (DraftingView)NXOpen.Utilities.NXObjectManager.Get(tag);
                bool changeVisible = v.Style.VisibleLines.VisibleWidth != widths.Contour;
                bool changeHidden = v.Style.HiddenLines.HiddenlineWidth != widths.ThinView;
                if (!changeVisible && !changeHidden) return;
                if (changeVisible) v.Style.VisibleLines.VisibleWidth = widths.Contour;
                if (changeHidden) v.Style.HiddenLines.HiddenlineWidth = widths.ThinView;
                v.Commit();
                v = (DraftingView)NXOpen.Utilities.NXObjectManager.Get(tag);
                // Sections are updated by the existing dedicated geometry pass.
                if (!section && v.IsOutOfDate) v = UpdateOneViewChecked(sheetTag, tag);
                if (v.Style.VisibleLines.VisibleWidth != widths.Contour || v.Style.HiddenLines.HiddenlineWidth != widths.ThinView)
                    throw new InvalidOperationException("NX не сохранил заданные толщины линий вида.");
            };
            // Only a regular view that claimed to be current gets one forced refresh on 731018.
            if (TryViewStep(tag, context, "запись и проверка толщин линий", writeWidths, !stale && !section)
                != ViewStep.NeedsRefresh) continue;
            if (PreserveSheetGeometry(Sheet)) return;
            if (TryViewStep(tag, context, "обновление исходного вида после ошибки NX 731018", refresh) == ViewStep.Done)
                TryViewStep(tag, context, "повторная запись толщин после ошибки NX 731018", writeWidths);
        }
    }

    private static DraftingView UpdateOneViewChecked(Tag sheetTag, Tag tag)
    {
        U.Draw.UpdateOneView(sheetTag, tag);
        DraftingView fresh = (DraftingView)NXOpen.Utilities.NXObjectManager.Get(tag);
        if (fresh.IsOutOfDate) throw new InvalidOperationException("Вид остался Out of Date (не обновлён).");
        return fresh;
    }

    private enum ViewStep { Done, Failed, NeedsRefresh }

    private static ViewStep TryViewStep(Tag tag, string context, string stage, Action action, bool retryOnUpdateError = false)
    {
        Session.UndoMarkId mark = default(Session.UndoMarkId);
        bool marked = false;
        try
        {
            mark = S.SetUndoMark(Session.MarkVisibility.Invisible, stage); marked = true;
            action();
            CheckDrawingLinks(context + ": " + stage);
            return ViewStep.Done;
        }
        catch (Exception ex)
        {
            if (marked)
            {
                try { S.UndoToMark(mark, null); CheckDrawingLinks("локальный откат: " + context + ": " + stage); }
                catch (Exception undo)
                {
                    throw new InvalidOperationException(context + ", этап: " + stage +
                        ". Не удалось отменить изменение вида. Исходная ошибка: " + ExplainException(ex), undo);
                }
            }
            NXException nx = ex as NXException;
            if (marked && retryOnUpdateError && nx != null && nx.ErrorCode == 731018) return ViewStep.NeedsRefresh;
            AddObjectIssue(context, tag, "Этап: " + stage + ". " +
                (marked ? "Изменения этого этапа отменены." : "Изменения этого этапа не начаты.") +
                "\n" + ViewModelStatus(tag) +
                "\nПроверьте исходную модель и выполните Update Views (Обновить виды) для этого вида.\n" + ExplainException(ex));
            return ViewStep.Failed;
        }
        finally { if (marked) S.DeleteUndoMark(mark, null); }
    }

    private static string ViewModelStatus(Tag tag)
    {
        string source;
        try { U.Draw.GetViewModelViewPart(tag, out source); }
        catch (Exception ex) { return "Ссылка на исходную модель недоступна: " + ex.Message; }
        if (String.IsNullOrWhiteSpace(source)) return "NX не вернул имя исходной модели вида.";
        string state;
        try
        {
            // UF_PART_is_loaded: 0 not loaded, 1 fully loaded, 2 partially loaded.
            int code = U.Part.IsLoaded(source);
            state = code == 0 ? "не загружена в сеансе" : code == 1 ? "полностью загружена" :
                code == 2 ? "загружена частично" : "статус загрузки не определён (код " + code + ")";
        }
        catch (Exception ex) { state = "статус загрузки недоступен: " + ex.Message; }
        return "Исходная модель вида: «" + source + "» — " + state + ".";
    }

    private static void SetNativeThinLine(Tag tag, int parameterIndex)
    {
        int[] integers = new int[100]; double[] reals = new double[70];
        string radius, diameter;
        U.Drf.AskObjectPreferences(tag, integers, reals, out radius, out diameter);
        int width = new LineProfile(Sheet).NativeThin;
        integers[parameterIndex] = width;
        U.Drf.SetObjectPreferences(tag, integers, reals, radius, diameter);
        U.Drf.AskObjectPreferences(tag, integers, reals, out radius, out diameter);
        if (integers[parameterIndex] != width)
            throw new InvalidOperationException("NX не подтвердил толщину осевой линии.");
    }
    private static int StyledSheets;
    private static int StyledTables;
    private static int StyledViewLabels;
    private static int StyledDimensions;
    private static int StyledSectionLabels;
    // GOST 2.307-2011, figure 25: approximately 20 degrees; head >= 2.5 mm.
    // 3 mm is the chosen common drawing value (also in the recorded journal).
    private const double DimensionArrowHeadLength = 3.0;
    private const double DimensionArrowAngle = 20.0;

    private static void ApplyLetteringStyle(LetteringStyleBuilder b)
    {
        NXColor black = P.Colors.Find(216);
        // This family contains the user's already inclined outlines as its only
        // face. Synthetic Italic would incline them a second time.
        b.GeneralTextFont = FontIndex;
        b.DimensionTextFont = FontIndex;
        b.AppendedTextFont = FontIndex;
        b.ToleranceTextFont = FontIndex;
        b.GeneralTextItalicized = false;
        b.DimensionTextItalicized = false;
        b.AppendedTextItalicized = false;
        b.ToleranceTextItalicized = false;
        b.GeneralTextSize = MainTextHeight;
        b.DimensionTextSize = MainTextHeight;
        b.AppendedTextSize = MainTextHeight;
        // +/- on one line uses the same height as the nominal (GOST 2.307).
        b.ToleranceTextSize = MainTextHeight;
        b.TwoLineToleranceTextSize = StackedToleranceHeight;
        b.GeneralTextAspectRatio = 1.0;
        b.DimensionTextAspectRatio = 1.0;
        b.AppendedTextAspectRatio = 1.0;
        b.ToleranceTextAspectRatio = 1.0;
        b.GeneralTextSymbolAspectRatio = 1.0;
        b.DimensionTextSymbolAspectRatio = 1.0;
        b.AppendedTextSymbolAspectRatio = 1.0;
        b.ToleranceTextSymbolAspectRatio = 1.0;
        b.GeneralStandardTextCharacterSpaceFactor = CharacterSpacingFactor;
        b.DimensionStandardTextCharacterSpaceFactor = CharacterSpacingFactor;
        b.AppendedStandardTextCharacterSpaceFactor = CharacterSpacingFactor;
        b.ToleranceStandardTextCharacterSpaceFactor = CharacterSpacingFactor;
        // StandardText... only covers preferences/create mode. Current-font
        // properties are also required to change ALREADY EXISTING annotations.
        b.GeneralTextCharSpaceFactor = CharacterSpacingFactor;
        b.DimensionTextCharSpaceFactor = CharacterSpacingFactor;
        b.AppendedTextCharSpaceFactor = CharacterSpacingFactor;
        b.ToleranceTextCharSpaceFactor = CharacterSpacingFactor;
        b.GeneralTextLineSpaceFactor = GeneralLineFactor;
        b.DimensionTextLineSpaceFactor = GeneralLineFactor;
        b.AppendedTextLineSpaceFactor = GeneralLineFactor;
        // Stacked upper/lower deviations are a separate layout, not prose lines.
        b.ToleranceTextLineSpaceFactor = 0.2;
        // A typed prefix M may be a separate appended-text block, not part of
        // the nominal string. Its gap has a DIFFERENT control in NX: factor*h.
        b.AppendedTextSpaceFactor = AppendedTextGapFactor;
        b.ToleranceTextSpaceFactor = ToleranceTextGapFactor;
        b.DimLineSpaceFactor = DimensionLineGap / MainTextHeight;
        b.GeneralTextColor = black;
        b.DimensionTextColor = black;
        b.AppendedTextColor = black;
        b.ToleranceTextColor = black;
        b.GeneralTextLineWidth = LineWidth.Thin;
        b.DimensionTextLineWidth = LineWidth.Thin;
        b.AppendedTextLineWidth = LineWidth.Thin;
        b.ToleranceTextLineWidth = LineWidth.Thin;
    }

    private static ArrowheadType NormalizeDimensionArrow(ArrowheadType original)
    {
        if (original == ArrowheadType.OpenArrow || original == ArrowheadType.ClosedArrow ||
            original == ArrowheadType.ClosedSolidArrow) return ArrowheadType.FilledArrow;
        // GOST 2.307 permits dots/ticks for crowded chains. Preserve those and
        // special ordinate origins; changing their meaning is not a style edit.
        return original;
    }

    private static void ApplyDimensionAppearance(StyleBuilder b, DimensionTargets target = null)
    {
        LineArrowStyleBuilder a = b.LineArrowStyle;
        if (target == null || target.HasArrowHead)
        {
            a.ArrowheadLength = DimensionArrowHeadLength;
            a.ArrowheadIncludedAngle = DimensionArrowAngle;
        }
        a.DotArrowheadDiameter = 1.0;
        ApplyAnnotationLineWidths(b);
        if (target == null || target.First) a.FirstArrowType = target == null ? ArrowheadType.FilledArrow : target.FirstType;
        if (target == null || target.Second) a.SecondArrowType = target == null ? ArrowheadType.FilledArrow : target.SecondType;
        NXColor black = P.Colors.Find(216);
        a.FirstArrowheadColor = black;
        a.SecondArrowheadColor = black;
        a.FirstArrowLineColor = black;
        a.SecondArrowLineColor = black;
        a.FirstExtensionLineColor = black;
        a.SecondExtensionLineColor = black;
        if (target == null || (target.First && target.FirstType != ArrowheadType.NoArrow))
            a.FirstArrowheadFont = DisplayableObject.ObjectFont.Solid;
        if (target == null || (target.Second && target.SecondType != ArrowheadType.NoArrow))
            a.SecondArrowheadFont = DisplayableObject.ObjectFont.Solid;
        a.FirstArrowLineFont = DisplayableObject.ObjectFont.Solid;
        a.SecondArrowLineFont = DisplayableObject.ObjectFont.Solid;
        a.FirstExtensionLineFont = DisplayableObject.ObjectFont.Solid;
        a.SecondExtensionLineFont = DisplayableObject.ObjectFont.Solid;
        a.FirstPosToExtensionLineDistance = 0.0;
        a.SecondPosToExtensionLineDistance = 0.0;
        a.LinePastArrowDistance = 2.0;
        a.LinePastArrowDistance2 = 2.0;
        b.DimensionStyle.BaselineOffset = 7.0;
        b.DimensionStyle.ChainOffset = 7.0;
        b.DimensionStyle.Orientation = TextOrientation.OverDimensionLine;
        b.DimensionStyle.DimZeroToleranceDisplayStyle = ZeroToleranceDisplayStyle.Omitted;
        b.UnitsStyle.DecimalPointCharacter = DecimalPointCharacter.Comma;
        // Dimension > Text > Units > Decimal Places (the user's screenshot).
        // Tolerance precision has separate primary, dual and angular controls.
        if (target == null || target.LinearDecimal) b.DimensionStyle.DimensionValuePrecision = 3;
        if (target == null || (target.LinearDecimal && NumericDeviation(target.Tolerance))) b.DimensionStyle.ToleranceValuePrecision = ToleranceDisplayPrecision;
        if (target == null || (target.DualDecimal && NumericDeviation(target.Tolerance))) b.DimensionStyle.DualToleranceValuePrecision = ToleranceDisplayPrecision;
        if (target == null || (target.AngularDecimal && NumericDeviation(target.Tolerance))) b.DimensionStyle.AngularToleranceValuePrecision = ToleranceDisplayPrecision;
        // Compact equal gaps around the existing chamfer separator (x).
        // Keep the native dimension, its form, values, angle and separator.
        b.DimensionStyle.ChamferSpaceFactor = ChamferTextGapFactor;
        b.UnitsStyle.DisplayLeadingDimensionZeros = true;
        b.UnitsStyle.DisplayTrailingZeros = false;
        // Preserve tolerance values/type, unit conversion and associativity.
    }

    private static bool DimensionPrecisionMatches(StyleBuilder b)
    {
        return b.DimensionStyle.DimensionValuePrecision == 3 &&
            b.DimensionStyle.ToleranceValuePrecision == ToleranceDisplayPrecision &&
            b.DimensionStyle.DualToleranceValuePrecision == ToleranceDisplayPrecision &&
            b.DimensionStyle.AngularToleranceValuePrecision == ToleranceDisplayPrecision &&
            b.UnitsStyle.DecimalPointCharacter == DecimalPointCharacter.Comma &&
            b.UnitsStyle.DisplayLeadingDimensionZeros && !b.UnitsStyle.DisplayTrailingZeros;
    }

    private static bool ChamferSpacingMatches(DimensionStyleBuilder b)
    {
        return Math.Abs(b.ChamferSpaceFactor - ChamferTextGapFactor) < 0.0001;
    }

    private static bool DimensionArrowStyleMatches(LineArrowStyleBuilder b)
    {
        const double eps = 0.0001;
        return b.FirstArrowType == ArrowheadType.FilledArrow && b.SecondArrowType == ArrowheadType.FilledArrow &&
            Math.Abs(b.ArrowheadLength - DimensionArrowHeadLength) < eps &&
            Math.Abs(b.ArrowheadIncludedAngle - DimensionArrowAngle) < eps &&
            b.FirstArrowheadFont == DisplayableObject.ObjectFont.Solid &&
            b.SecondArrowheadFont == DisplayableObject.ObjectFont.Solid;
    }

    // Capture intent before Commit: comparing each returned arrow to itself can
    // both reject a hidden end and accept a lost special (tick/dot/origin) end.
    private sealed class DimensionTargets
    {
        public readonly bool First, Second, LinearDecimal, DualDecimal, AngularDecimal, Metric, Chamfer;
        public readonly ArrowheadType FirstType, SecondType;
        public readonly ToleranceType Tolerance;
        public bool HasArrowHead { get { return (First && FirstType == ArrowheadType.FilledArrow) ||
            (Second && SecondType == ArrowheadType.FilledArrow); } }
        public bool HasDecimalText { get { return LinearDecimal || DualDecimal || AngularDecimal; } }
        public DimensionTargets(Dimension d)
        {
            Tolerance = d.ToleranceType; Chamfer = d is BaseChamferDimension;
            using (DimensionPreferences prefs = d.GetDimensionPreferences())
            using (UnitsFormatPreferences u = prefs.GetUnitsFormatPreferences())
            using (LineAndArrowPreferences a = d.GetLineAndArrowPreferences())
            {
                ArrowDisplay display = prefs.ArrowDisplay;
                if (display != ArrowDisplay.First && display != ArrowDisplay.Second && display != ArrowDisplay.Two && display != ArrowDisplay.None)
                    throw new InvalidOperationException("Неизвестный режим показа стрелок: " + display);
                First = display == ArrowDisplay.First || display == ArrowDisplay.Two;
                Second = display == ArrowDisplay.Second || display == ArrowDisplay.Two;
                if (First) FirstType = NormalizeDimensionArrow(a.FirstArrowType);
                if (Second) SecondType = NormalizeDimensionArrow(a.SecondArrowType);
                bool angular = d is IAngularTolerance;
                LinearDecimal = !angular && u.PrimaryDimensionTextFormat == DimensionTextFormat.Decimal;
                DualDecimal = !angular && u.DualDimensionPlacement != DualDimensionPlacement.None &&
                    u.DualDimensionTextFormat == DimensionTextFormat.Decimal;
                AngularDecimal = angular && u.AngularToleranceFormat == AngularDimensionFormat.FractionalDegrees && !u.FractionalDisplay;
                Metric = u.PrimaryDimensionUnit == DimensionUnit.Millimeters || u.PrimaryDimensionUnit == DimensionUnit.Meters;
            }
        }
    }

    private static void Difference<T>(List<string> list, string field, T actual, T expected)
    {
        if (!EqualityComparer<T>.Default.Equals(actual, expected))
            list.Add(field + ": " + Convert.ToString(actual, CultureInfo.InvariantCulture) + " → " +
                Convert.ToString(expected, CultureInfo.InvariantCulture) + " (требуется)");
    }

    private static void CheckArrowEnd(LineAndArrowPreferences a, bool first, ArrowheadType expected, bool repair, List<string> diff)
    {
        string end = first ? "Стрелка 1" : "Стрелка 2";
        ArrowheadType actual = first ? a.FirstArrowType : a.SecondArrowType;
        Difference(diff, end, actual, expected);
        if (repair && actual != expected)
        {
            if (first) a.FirstArrowType = expected; else a.SecondArrowType = expected;
        }
        if (expected == ArrowheadType.NoArrow) return;
        LineCfw cfw = first ? a.GetFirstArrowheadCfw() : a.GetSecondArrowheadCfw();
        Difference(diff, end + ", линия", cfw.Font, DisplayableObject.ObjectFont.Solid);
        if (repair && cfw.Font != DisplayableObject.ObjectFont.Solid)
        {
            cfw.Font = DisplayableObject.ObjectFont.Solid; // Keep the current color and width.
            if (first) a.SetFirstArrowheadCfw(cfw); else a.SetSecondArrowheadCfw(cfw);
        }
    }

    private static List<string> ObjectArrows(Dimension d, DimensionTargets t, bool repair)
    {
        List<string> diff = new List<string>();
        if (!t.First && !t.Second) return diff;
        using (LineAndArrowPreferences a = d.GetLineAndArrowPreferences())
        {
            if (t.First) CheckArrowEnd(a, true, t.FirstType, repair, diff);
            if (t.Second) CheckArrowEnd(a, false, t.SecondType, repair, diff);
            if (t.HasArrowHead)
            {
                if (!(Math.Abs(a.ArrowheadLength - DimensionArrowHeadLength) < 0.0001))
                {
                    Difference(diff, "Длина стрелки, мм", a.ArrowheadLength, DimensionArrowHeadLength);
                    if (repair) a.ArrowheadLength = DimensionArrowHeadLength;
                }
                if (!(Math.Abs(a.ArrowheadIncludedAngle - DimensionArrowAngle) < 0.0001))
                {
                    Difference(diff, "Угол стрелки, °", a.ArrowheadIncludedAngle, DimensionArrowAngle);
                    if (repair) a.ArrowheadIncludedAngle = DimensionArrowAngle;
                }
            }
            if (repair && diff.Count != 0) d.SetLineAndArrowPreferences(a);
        }
        return diff;
    }

    private static bool NumericDeviation(ToleranceType type)
    {
        return type == ToleranceType.BilateralOneLine || type == ToleranceType.BilateralTwoLines ||
            type == ToleranceType.UnilateralAbove || type == ToleranceType.UnilateralBelow ||
            type == ToleranceType.LimitOneLine || type == ToleranceType.LimitTwoLines ||
            type == ToleranceType.LimitLargerFirst || type == ToleranceType.LimitLargerBelow || type == ToleranceType.LimitsAndFits;
    }

    private static List<string> ObjectPrecision(Dimension d, DimensionTargets t, bool repair)
    {
        List<string> diff = new List<string>();
        bool numeric = NumericDeviation(t.Tolerance);
        if (t.LinearDecimal || (t.DualDecimal && numeric))
        {
            // UF reports effective PRIMARY and DUAL precision, regardless of which
            // units happen to be primary. Read only; never write its whole 100/70
            // tables back to a legacy dimension (includes values, fonts and symbols).
            int[] i = new int[100]; double[] reals = new double[70]; string r, dia;
            U.Drf.AskObjectPreferences(d.Tag, i, reals, out r, out dia);
            if (t.LinearDecimal)
            {
                Difference(diff, "Номинал, знаков", i[3], 3);
                if (repair && i[3] != 3)
                {
                    if (t.Metric) d.MetricNominalDecimalPlaces = 3; else d.NominalDecimalPlaces = 3;
                }
                if (numeric)
                {
                    Difference(diff, "Основной допуск, знаков", i[4], ToleranceDisplayPrecision);
                    if (repair && i[4] != ToleranceDisplayPrecision)
                    {
                        if (t.Metric) d.MetricToleranceDecimalPlaces = ToleranceDisplayPrecision;
                        else d.ToleranceDecimalPlaces = ToleranceDisplayPrecision;
                    }
                }
            }
            if (t.DualDecimal && numeric)
            {
                Difference(diff, "Двойной допуск, знаков", i[23], ToleranceDisplayPrecision);
                if (repair && i[23] != ToleranceDisplayPrecision && d is ILinearTolerance)
                {
                    ILinearTolerance owner = (ILinearTolerance)d;
                    using (LinearTolerance values = owner.GetTolerance())
                    {
                        values.DualToleranceDecimalPlaces = ToleranceDisplayPrecision;
                        owner.SetTolerance(values);
                    }
                }
            }
        }
        if (t.AngularDecimal && numeric)
        {
            // Keep the numeric values and any expressions in the returned Value
            // structs. Some one-sided modes have no meaningful opposite bound.
            IAngularTolerance owner = (IAngularTolerance)d;
            using (AngularTolerance values = owner.GetTolerance())
            {
                if (t.Tolerance != ToleranceType.UnilateralBelow)
                {
                    NXOpen.Annotations.Value upper = values.GetUpperToleranceDegrees();
                    Difference(diff, "Верхний угловой допуск, знаков", upper.ValuePrecision, ToleranceDisplayPrecision);
                    if (repair && upper.ValuePrecision != ToleranceDisplayPrecision)
                    { upper.ValuePrecision = ToleranceDisplayPrecision; values.SetUpperToleranceDegrees(upper); }
                }
                if (t.Tolerance != ToleranceType.UnilateralAbove && t.Tolerance != ToleranceType.BilateralOneLine)
                {
                    NXOpen.Annotations.Value lower = values.GetLowerToleranceDegrees();
                    Difference(diff, "Нижний угловой допуск, знаков", lower.ValuePrecision, ToleranceDisplayPrecision);
                    if (repair && lower.ValuePrecision != ToleranceDisplayPrecision)
                    { lower.ValuePrecision = ToleranceDisplayPrecision; values.SetLowerToleranceDegrees(lower); }
                }
                if (repair && diff.Count != 0) owner.SetTolerance(values);
            }
        }
        return diff;
    }

    private sealed class LocalUndoFailure : Exception
    {
        public LocalUndoFailure(Exception error) : base("Не удалось отменить локальную правку размера: " + error.Message, error) { }
    }

    private delegate List<string> DimensionCheck(Dimension dimension, DimensionTargets target, bool repair);
    private static Dimension LiveDimension(Tag tag)
    {
        Dimension d = NXOpen.Utilities.NXObjectManager.Get(tag) as Dimension;
        if (d == null) throw new InvalidOperationException("Размер больше недоступен.");
        return d;
    }

    private static void VerifyObjectFields(Tag tag, DimensionTargets target, DimensionCheck check, string name, List<string> result)
    {
        Session.UndoMarkId mark = default(Session.UndoMarkId); bool marked = false;
        List<string> before = null;
        try
        {
            Dimension d = LiveDimension(tag);
            before = check(d, target, false);
            if (before.Count == 0) return;
            mark = S.SetUndoMark(Session.MarkVisibility.Invisible, name); marked = true;
            check(d, target, true); // At most one targeted retry; always verify on a fresh object.
            result.AddRange(check(LiveDimension(tag), target, false));
        }
        catch (Exception ex)
        {
            if (marked)
            {
                try { S.UndoToMark(mark, null); }
                catch (Exception undo) { throw new LocalUndoFailure(undo); }
            }
            if (before != null) result.AddRange(before);
            result.Add(name + (marked ? ": повторная правка отменена: " : ": не проверено: ") + ExplainException(ex));
        }
        finally { if (marked) S.DeleteUndoMark(mark, null); }
    }

    private static List<string> CheckExistingDimension(Tag tag, DimensionTargets target)
    {
        List<string> result = new List<string>();
        VerifyObjectFields(tag, target, ObjectArrows, "Стрелки", result);
        VerifyObjectFields(tag, target, ObjectPrecision, "Точность", result);
        return result;
    }

    // Stale/retained status can explain what the operator sees on old prints.
    // It is context for an actual mismatch, never a reason to detach or delete a dimension.
    private static string ExistingDimensionStatus(Tag tag)
    {
        try
        {
            Dimension d = LiveDimension(tag);
            List<string> states = new List<string>();
            if (d.IsRetained) states.Add("Retained (сохранённый размер)");
            if (d.IsOutOfDate) states.Add("Out of Date (не обновлён)");
            return states.Count == 0 ? "" : "Состояние NX: " + String.Join(", ", states.ToArray()) + ". ";
        }
        catch (Exception) { return ""; } // The original, specific mismatch is still reported.
    }

    private sealed class DimensionLinkFailure : InvalidOperationException
    {
        public DimensionLinkFailure(string message, Exception inner) : base(message, inner) { }
    }

    private static readonly Dictionary<Tag, bool> InitialRetention = new Dictionary<Tag, bool>();
    private static readonly Dictionary<Tag, string> WatchedDimensions = new Dictionary<Tag, string>();
    private static readonly Dictionary<Tag, Tag> ReplacedDimensions = new Dictionary<Tag, Tag>();
    private static readonly Dictionary<Tag, bool> DimensionSupports = new Dictionary<Tag, bool>();
    private static bool HasDrawingDimensions;
    private static readonly Dictionary<string, Dictionary<string, List<string>>> DeferredDimensions =
        new Dictionary<string, Dictionary<string, List<string>>>(StringComparer.Ordinal);
    private static int DeferredDimensionCount;

    private static void ResetDimensionLinks()
    {
        InitialRetention.Clear(); WatchedDimensions.Clear(); ReplacedDimensions.Clear(); ProtectedSheets.Clear();
        PendingSectionUpdates.Clear(); DimensionSupports.Clear();
        DeferredDimensions.Clear(); DeferredDimensionCount = 0; HasDrawingDimensions = false;
    }

    private static void CaptureInitialDimensionLinks(Dimension[] dimensions)
    {
        if (dimensions.Length != 0) HasDrawingDimensions = true;
        foreach (Dimension d in dimensions)
        {
            if (d == null) continue;
            try { InitialRetention[d.Tag] = d.IsRetained; }
            catch (NXException) { } // Unknown is distinct from an initially good link.
        }
    }

    private static void RememberDimensionSupports(Dimension[] dimensions)
    {
        foreach (Dimension d in dimensions)
        {
            if (d == null) continue;
            // A loose sheet curve used by a dimension is not a template line, even in the stamp area.
            // Some retained/PMI objects expose no native support; the status guards still apply.
            try
            {
                int n = d.NumberOfAssociativities;
                for (int i = 1; i <= n; i++)
                {
                    try
                    {
                        using (Associativity a = d.GetAssociativity(i))
                        {
                            if (a == null) continue;
                            if (a.FirstObject != null) DimensionSupports[a.FirstObject.Tag] = true;
                            if (a.SecondObject != null) DimensionSupports[a.SecondObject.Tag] = true;
                        }
                    }
                    catch (NXException) { }
                }
            }
            catch (NXException) { }
        }
    }

    private static DimensionLinkFailure LostDimensionLink(Tag tag, string sheet)
    {
        return new DimensionLinkFailure("Размер tag " + tag + (String.IsNullOrEmpty(sheet) ? "" : ", лист «" + sheet + "»") +
            ": ранее NX возвращал IsRetained=false, теперь Retained (потеря привязки).", null);
    }

    private static bool DeferIfRetained(Dimension d, string sheet)
    {
        Tag tag = d.Tag;
        if (!d.IsRetained) { WatchedDimensions[tag] = sheet; return false; }
        bool initial;
        bool known = InitialRetention.TryGetValue(tag, out initial);
        if ((known && !initial) || WatchedDimensions.ContainsKey(tag)) throw LostDimensionLink(tag, sheet);
        Dictionary<string, List<string>> kinds;
        if (!DeferredDimensions.TryGetValue(sheet, out kinds))
            DeferredDimensions.Add(sheet, kinds = new Dictionary<string, List<string>>(StringComparer.Ordinal));
        string kind = d.GetType().Name;
        List<string> notes;
        if (!kinds.TryGetValue(kind, out notes)) kinds.Add(kind, notes = new List<string>());
        notes.Add(tag.ToString() + (known ? "" : " (исходное состояние не прочитано)"));
        DeferredDimensionCount++;
        return true;
    }

    private static void RequireLiveAssociation(Tag tag, string sheet)
    {
        bool retained;
        try { retained = LiveDimension(tag).IsRetained; }
        catch (Exception ex)
        {
            throw new DimensionLinkFailure("Не удалось проверить ранее доступный размер tag " + tag +
                (String.IsNullOrEmpty(sheet) ? "." : ", лист «" + sheet + "»."), ex);
        }
        if (retained) throw LostDimensionLink(tag, sheet);
    }

    private static void TrackCommittedDimension(Tag oldTag, Tag liveTag, string sheet)
    {
        RequireLiveAssociation(liveTag, sheet);
        if (oldTag != liveTag) { WatchedDimensions.Remove(oldTag); ReplacedDimensions[oldTag] = liveTag; }
        WatchedDimensions[liveTag] = sheet;
    }

    private static void VerifyWatchedDimensionLinks()
    {
        foreach (KeyValuePair<Tag, string> d in WatchedDimensions) RequireLiveAssociation(d.Key, d.Value);
    }

    private static void CheckDrawingLinks(string stage)
    {
        if (!HasDrawingDimensions) return;
        try
        {
            // Includes the initially live dimensions on sheets we have not opened or styled yet.
            foreach (KeyValuePair<Tag, bool> item in InitialRetention)
                if (!item.Value && !ReplacedDimensions.ContainsKey(item.Key) && !WatchedDimensions.ContainsKey(item.Key))
                    RequireLiveAssociation(item.Key, "");
            VerifyWatchedDimensionLinks();
        }
        catch (DimensionLinkFailure ex) { throw new DimensionLinkFailure("Проверка после этапа «" + stage + "»: " + ex.Message, ex); }
    }

    private static void CheckOriginalRetention()
    {
        // A whole-run undo must restore the original tags, not their post-commit replacements.
        foreach (KeyValuePair<Tag, bool> item in InitialRetention)
        {
            bool retained;
            try { retained = LiveDimension(item.Key).IsRetained; }
            catch (Exception ex) { throw new DimensionLinkFailure("Не удалось перечитать исходный размер tag " + item.Key + ".", ex); }
            if (retained != item.Value)
                throw new DimensionLinkFailure("Размер tag " + item.Key + ": исходный статус Retained=" + item.Value + " не восстановлен.", null);
        }
    }

    private static bool EditDimensionStyle(Tag tag, string sheet, string context, bool protect,
        Func<Tag> write, Func<Tag, List<string>> check, out Tag live)
    {
        live = tag;
        Session.UndoMarkId mark = default(Session.UndoMarkId);
        int oldNormalized = NormalizedSymmetricTolerances;
        if (protect) mark = S.SetUndoMark(Session.MarkVisibility.Invisible, "Оформление размера без потери привязок");
        try
        {
            live = write();
            RequireLiveAssociation(live, sheet);
            List<string> diff = check(live);
            NormalizeSymmetricTolerance(live, context);
            TrackCommittedDimension(tag, live, sheet);
            if (protect) CheckDrawingLinks("оформление размера tag " + tag + ", лист «" + sheet + "»");
            if (diff.Count == 0) StyledDimensions++;
            else AddObjectIssue(context, live, ExistingDimensionStatus(live) + String.Join("; ", diff.ToArray()));
            return true;
        }
        catch (Exception ex)
        {
            if (!protect) throw;
            try
            {
                S.UndoToMark(mark, null);
                if (live != tag) { ReplacedDimensions.Remove(tag); WatchedDimensions.Remove(live); }
                live = tag; WatchedDimensions[tag] = sheet; NormalizedSymmetricTolerances = oldNormalized;
                CheckDrawingLinks("откат правки размера tag " + tag + ", лист «" + sheet + "»");
            }
            catch (Exception undo)
            {
                throw new DimensionLinkFailure("Локальный откат размера tag " + tag + " не подтверждён. Исходная ошибка: " +
                    ExplainException(ex) + "\nПроверка отката: " + ExplainException(undo), undo);
            }
            AddObjectIssue(context, tag, "Оформление этого размера пропущено. Локальная правка отменена; " +
                "ранее действующие привязки проверены. " + ExplainException(ex));
            return false;
        }
        finally { if (protect) S.DeleteUndoMark(mark, null); }
    }

    private static void AppendDeferredDimensions(StringBuilder text)
    {
        if (DeferredDimensionCount == 0) return;
        text.AppendLine().AppendLine("Оформление отложено: размеры Retained (без действующей привязки) — " +
            DeferredDimensionCount + ". Они не входят в число размеров с подтверждённым стилем.");
        List<string> sheets = new List<string>(DeferredDimensions.Keys); sheets.Sort(StringComparer.Ordinal);
        foreach (string sheet in sheets)
        {
            Dictionary<string, List<string>> kinds = DeferredDimensions[sheet];
            List<string> names = new List<string>(kinds.Keys); names.Sort(StringComparer.Ordinal);
            int count = 0; foreach (string name in names) count += kinds[name].Count;
            text.AppendLine("Лист «" + sheet + "» — " + count + ":");
            foreach (string name in names)
                text.AppendLine("  " + name + " — " + kinds[name].Count + "; tag: " + String.Join(", ", kinds[name].ToArray()));
        }
        text.AppendLine("Без отдельной пометки NX показывал Retained уже перед этим запуском.");
        text.AppendLine("Проверьте исходную модель и выполните Update Views (Обновить виды). Если размер остался Retained, " +
            "укажите правильные элементы в Edit Associativity (Изменить привязки) или в редакторе размера и повторите ЕСКД.");
    }

    private static bool SectionLabelStyleMatches(ViewSectionLabelBuilder b)
    {
        return String.IsNullOrWhiteSpace(b.LabelPrefix) && !b.CustomizedViewLabel &&
            b.ViewLabelOption == ViewLabelTypes.Letter && b.LetterFormat == LetterFormatTypes.AA;
    }

    private static void ApplySectionLabelStyle(ViewSectionLabelBuilder b)
    {
        // Use NX's associative letter-dash-letter label, not literal note text.
        b.CustomizedViewLabel = false;
        b.ViewLabelOption = ViewLabelTypes.Letter;
        b.LetterFormat = LetterFormatTypes.AA;
        b.LabelPrefix = "";
        b.LabelPosition = LabelPositionTypes.Above;
        b.LabelCharacterHeightFactor = SectionLetterHeight / MainTextHeight;
        b.PrefixCharacterHeightFactor = SectionLetterHeight / MainTextHeight;
        b.ScaleCharacterHeightFactor = SectionLetterHeight / MainTextHeight;
        b.ScalePrefix = "";
        b.IncludeParentheses = true;
        // Keep the actual section letter and existing scale/show choices;
        // only the label format becomes automatic A-A without SECTION.
    }

    private static void ApplyViewLetterSizes(ViewLabelBuilder b)
    {
        b.LabelCharacterHeightFactor = SectionLetterHeight / MainTextHeight;
        b.PrefixCharacterHeightFactor = SectionLetterHeight / MainTextHeight;
        b.ScaleCharacterHeightFactor = SectionLetterHeight / MainTextHeight;
        b.ScalePrefix = ""; b.IncludeParentheses = true;
        string prefix = (b.LabelPrefix ?? "").Trim();
        if (prefix.Equals("VIEW", StringComparison.OrdinalIgnoreCase)) b.LabelPrefix = "";
        // Keep customized label contents, references and the actual letters.
    }

    private static void ApplyDetailLetterSizes(ViewDetailLabelBuilder b)
    {
        b.LabelCharacterHeightFactor = SectionLetterHeight / MainTextHeight;
        b.PrefixCharacterHeightFactor = SectionLetterHeight / MainTextHeight;
        b.ScaleCharacterHeightFactor = SectionLetterHeight / MainTextHeight;
        b.ScalePrefix = ""; b.IncludeParentheses = true;
        if ((b.LabelPrefix ?? "").Trim().Equals("DETAIL", StringComparison.OrdinalIgnoreCase)) b.LabelPrefix = "";
        if ((b.ParentLabelPrefix ?? "").Trim().Equals("DETAIL", StringComparison.OrdinalIgnoreCase)) b.ParentLabelPrefix = "";
    }

    // GOST 2.305-2008, figure 14: head >= 5 mm, shaft >= 5 mm,
    // included angle 15..20 degrees. Clause 6.5: arrow meets the cutting
    // stroke 2..3 mm from its end. Clause 6.6 places letters near arrows;
    // letter clearance is our 2 mm layout choice, not a prescribed value.
    // It is implemented by PositionCurrentSectionLetters, NEVER by Gap/UseOffset.
    private const double SectionArrowHeadLength = 5.0;
    private const double SectionArrowTotalLength = 10.0;
    private const double SectionArrowAngle = 20.0;
    private const double SectionStrokeOverhang = 2.5;
    private const double SectionEndStrokeLength = 10.0;
    private static int StyledSectionLines;

    private static void ApplySectionArrowStyle(ViewSectionLineBuilder b)
    {
        b.TypeStandard = ViewSectionLineBuilder.DisplayType.ThickEndsArrowstowardsLine;
        b.Style = ViewSectionLineBuilder.StyleType.Filled;
        b.ArrowheadAngle = SectionArrowAngle;
        b.ArrowheadLength = SectionArrowHeadLength;
        b.ArrowLength = SectionArrowTotalLength;
        b.Overhang = SectionStrokeOverhang;
        b.UseLineLength = true;
        b.LineLength = SectionEndStrokeLength;
        // LabelLocation is for ISO128 lines, not this ESKD line type.
        // UseOffset enables a GEOMETRIC section corridor. v1.11-v1.17
        // wrongly treated it as a label offset, clipping background geometry.
        b.UseOffset = false;
        // Gap belongs to that corridor; leave its inactive value untouched.
        b.LineColorFontWidth.LineColor = P.Colors.Find(216);
        b.LineColorFontWidth.LineWidth = new LineProfile(Sheet).ContourObject;
        b.BendAndEndSegmentWidthFactor = 1.0;
        // Preserve the section plane, view direction, letter, display choices,
        // parent view and all existing segment geometry/associativity.
    }

    private static bool SectionDefaultsVerified;

    private static string SectionNumber(double value)
    {
        return value.ToString("0.######", CultureInfo.InvariantCulture);
    }

    private static void AddSectionNumberDifference(List<string> differences, string name,
        double actual, double requested)
    {
        if (Double.IsNaN(actual) || Double.IsInfinity(actual) || Math.Abs(actual - requested) > 0.0001)
            differences.Add(name + ": задано " + SectionNumber(requested) + ", получено " + SectionNumber(actual));
    }

    private static bool CheckSectionArrowStyle(ViewSectionLineBuilder b, string context)
    {
        // Compare the requested ESKD properties. LabelLocation is documented
        // for ISO128 section lines only, so it is neither assigned nor tested.
        ViewSectionLineBuilder.DisplayType type = b.TypeStandard;
        ViewSectionLineBuilder.StyleType style = b.Style;
        bool useLength = b.UseLineLength;
        bool useOffset = b.UseOffset;
        double angle = b.ArrowheadAngle;
        double head = b.ArrowheadLength;
        double length = b.ArrowLength;
        double overhang = b.Overhang;
        double endLength = b.LineLength;
        List<string> differences = new List<string>();
        if (type != ViewSectionLineBuilder.DisplayType.ThickEndsArrowstowardsLine)
            differences.Add("Type Standard (Тип линии): задано ThickEndsArrowstowardsLine, получено " + type.ToString());
        if (style != ViewSectionLineBuilder.StyleType.Filled)
            differences.Add("Style (Форма наконечника): задано Filled, получено " + style.ToString());
        if (!useLength) differences.Add("Use Line Length (Использовать длину штриха): задано True, получено False");
        if (useOffset) differences.Add("Use Offset (Геометрическое смещение разреза): задано False, получено True");
        AddSectionNumberDifference(differences, "Arrowhead Angle (Угол наконечника), градусы", angle, SectionArrowAngle);
        AddSectionNumberDifference(differences, "Arrowhead Length (Длина наконечника), мм", head, SectionArrowHeadLength);
        AddSectionNumberDifference(differences, "Arrow Length (Длина стрелки), мм", length, SectionArrowTotalLength);
        AddSectionNumberDifference(differences, "Overhang (Выступ штриха), мм", overhang, SectionStrokeOverhang);
        AddSectionNumberDifference(differences, "Line Length (Длина концевого штриха), мм", endLength, SectionEndStrokeLength);

        if (differences.Count == 0) return true;
        Warnings.Add(context + ": параметры подтверждены не полностью.\n" +
            String.Join("\n", differences.ToArray()) + "\nПроверьте стрелки и буквы на чертеже.");
        return false;
    }

    private static void ApplyStylesToExistingSectionLines()
    {
        StyledSectionLines = 0;
        List<Tag> tags = new List<Tag>();
        foreach (SectionLine item in P.Drafting.SectionLines.ToArray())
        {
            try { tags.Add(item.Tag); }
            catch (NXException ex) { AddStyleWarning("Список линий разрезов", Tag.Null, ex); }
        }
        foreach (Tag tag in tags)
        {
            try
            {
                if (!IsLiveTag(tag)) continue;
                SectionLine line = NXOpen.Utilities.NXObjectManager.Get(tag) as SectionLine;
                if (line == null || line.OwningPart == null || line.OwningPart.Tag != P.Tag) continue;
                Tag parent; Tag[] children; ReadSectionSegments(tag, out parent, out children);
                if (HasDrawingDimensions)
                {
                    bool preserve = ViewBelongsToProtectedSheet(parent);
                    foreach (Tag child in children ?? new Tag[0])
                        if (ViewBelongsToProtectedSheet(child)) { preserve = true; break; }
                    if (preserve) continue;
                }
                Tag updatedTag = tag;
                List<Tag> currentChildren = CurrentLinkedSections(children);
                EditSectionLineSettingsBuilder b = P.SettingsManager.CreateDrawingEditSectionLineSettingsBuilder(
                    new SectionLine[] { line });
                try
                {

                    ApplySectionArrowStyle(b.ViewSectionLine);
                    foreach (DrawingSheet owner in P.DrawingSheets.ToArray())
                        foreach (DraftingView candidate in owner.GetDraftingViews())
                            if (candidate.Tag == parent)
                                b.ViewSectionLine.LineColorFontWidth.LineWidth = new LineProfile(owner).ContourObject;
                    NXObject committed = b.Commit();
                    if (committed is SectionLine) updatedTag = committed.Tag;
                }
                finally { b.Destroy(); }
                RecordSectionLineEffect(currentChildren);

                if (!IsLiveTag(updatedTag))
                    throw new InvalidOperationException("Линия разреза изменилась при обновлении; оформление не подтверждено.");
                SectionLine fresh = NXOpen.Utilities.NXObjectManager.Get(updatedTag) as SectionLine;
                if (fresh == null) throw new InvalidOperationException("Не удалось перечитать линию разреза.");
                EditSectionLineSettingsBuilder check = P.SettingsManager.CreateDrawingEditSectionLineSettingsBuilder(
                    new SectionLine[] { fresh });
                bool verified;
                try
                {
                    verified = CheckSectionArrowStyle(check.ViewSectionLine,
                        "Линия разреза (tag " + updatedTag.ToString() + ")");
                }
                finally { check.Destroy(); }
                if (verified) StyledSectionLines++;
            }
            catch (Exception ex) { AddStyleWarning("Линия разреза", tag, ex); }
        }
    }

    private const double SectionLetterClearance = 2.0;
    // GOST R 2.316-2023, 5.10: lettering identifying views is about twice
    // the dimension lettering. 7 mm is a standard size and exactly 2 x 3.5.
    private const double SectionLetterHeight = 7.0;
    private static int PositionedSectionLetters;
    private static readonly List<SectionLetterPlacement> SectionLetterPlacements = new List<SectionLetterPlacement>();

    private sealed class SectionArrowTarget
    {
        public Tag LineTag, SegmentTag, CurveTag, ParentView;
        public Tag[] LineSegments;
        public Point3d Start, End;
        public double NX, NY, HeadHalfWidth;
        public string Letter;
        public Point3d Center { get { return new Point3d((Start.X + End.X) / 2.0, (Start.Y + End.Y) / 2.0, 0.0); } }
    }

    private sealed class SectionLetterPlacement
    {
        public Tag NoteTag;
        public SectionArrowTarget Arrow;
        public string Context;
    }

    private static Tag[] ReadSectionSegments(Tag lineTag, out Tag parent)
    {
        Tag[] views; return ReadSectionSegments(lineTag, out parent, out views);
    }

    private static bool ViewBelongsToProtectedSheet(Tag view)
    {
        Tag owner; U.Draw.AskDrawingOfView(view, out owner);
        if (owner == Tag.Null) throw new InvalidOperationException("Не определён лист для связанного вида tag " + view + ".");
        return PreserveSheetGeometry((DrawingSheet)NXOpen.Utilities.NXObjectManager.Get(owner));
    }

    private static Tag[] ReadSectionSegments(Tag lineTag, out Tag parent, out Tag[] views)
    {
        // Read only: these routines do not move the section plane or its segments.
        UFDraw.SxlineType type;
        U.Draw.AskSxlineType(lineTag, out type);
        double[] step = new double[3], arrow = new double[3];
        int viewCount, segmentCount;
        Tag[] segments;
        UFDraw.SxlineStatus status;
        switch (type)
        {
            case UFDraw.SxlineType.SimpleSxline:
                U.Draw.AskSimpleSxline(lineTag, step, arrow, out parent, out viewCount, out views, out segmentCount, out segments, out status); break;
            case UFDraw.SxlineType.SteppedSxline:
                U.Draw.AskSteppedSxline(lineTag, step, arrow, out parent, out viewCount, out views, out segmentCount, out segments, out status); break;
            case UFDraw.SxlineType.HalfSxline:
                U.Draw.AskHalfSxline(lineTag, step, arrow, out parent, out viewCount, out views, out segmentCount, out segments, out status); break;
            case UFDraw.SxlineType.FoldedSxline:
                U.Draw.AskFoldedSxline(lineTag, step, arrow, out parent, out viewCount, out views, out segmentCount, out segments, out status); break;
            case UFDraw.SxlineType.UnfoldedSxline:
                U.Draw.AskUnfoldedSxline(lineTag, step, arrow, out parent, out viewCount, out views, out segmentCount, out segments, out status); break;
            case UFDraw.SxlineType.RevolvedSxline:
                UFDrf.Object rotation;
                int firstLegCount;
                UFDraw.SxlineLeg leg;
                U.Draw.AskRevolvedSxline(lineTag, step, arrow, out parent, out rotation, out viewCount, out views,
                    out segmentCount, out firstLegCount, out leg, out segments, out status); break;
            default:
                throw new InvalidOperationException("Не поддержан тип линии для размещения букв: " + type.ToString());
        }
        return segments ?? new Tag[0];
    }

    private static List<SectionArrowTarget> ReadCurrentSectionArrows(string sheetName)
    {
        List<SectionArrowTarget> result = new List<SectionArrowTarget>();
        List<Tag> lineTags = new List<Tag>();
        foreach (SectionLine line in P.Drafting.SectionLines.ToArray()) lineTags.Add(line.Tag);
        foreach (Tag lineTag in lineTags)
        {
            try
            {
                if (!IsLiveTag(lineTag)) continue;
                SectionLine line = NXOpen.Utilities.NXObjectManager.Get(lineTag) as SectionLine;
                if (line == null || line.IsBlanked) continue;
                Tag parent;
                Tag[] segments = ReadSectionSegments(lineTag, out parent);
                if (!SheetViews.Contains(parent)) continue;
                string letter;
                double halfWidth;
                EditSectionLineSettingsBuilder b = P.SettingsManager.CreateDrawingEditSectionLineSettingsBuilder(new SectionLine[] { line });
                try
                {
                    if (!b.ViewSectionLine.Display) continue;
                    letter = b.ViewCommonViewLabel.Letter;
                    halfWidth = b.ViewSectionLine.ArrowheadLength * Math.Tan(b.ViewSectionLine.ArrowheadAngle * Math.PI / 360.0);
                }
                finally { b.Destroy(); }
                List<SectionArrowTarget> lineArrows = new List<SectionArrowTarget>();
                foreach (Tag segment in segments)
                {
                    UFDraw.SxsegInfo info;
                    Tag curveTag;
                    UFDrf.Object[] associations;
                    U.Draw.AskSxlineSxseg(segment, out info, out curveTag, out associations);
                    if (info.sxseg_type != UFDraw.SxsegType.SxsegArrow || !IsLiveTag(curveTag)) continue;
                    NXOpen.Line curve = NXOpen.Utilities.NXObjectManager.Get(curveTag) as NXOpen.Line;
                    if (curve == null) continue;
                    SectionArrowTarget target = new SectionArrowTarget();
                    target.LineTag = lineTag; target.SegmentTag = segment; target.CurveTag = curveTag;
                    target.LineSegments = segments;
                    target.ParentView = parent; target.Start = curve.StartPoint; target.End = curve.EndPoint;
                    target.Letter = letter; target.HeadHalfWidth = halfWidth;
                    double dx = target.End.X - target.Start.X, dy = target.End.Y - target.Start.Y;
                    double length = Math.Sqrt(dx * dx + dy * dy);
                    if (length < 0.0001 || Math.Abs(target.Start.Z) > 0.001 || Math.Abs(target.End.Z) > 0.001)
                        throw new InvalidOperationException("Стрелка не представлена линией в плоскости листа.");
                    target.NX = -dy / length; target.NY = dx / length;
                    lineArrows.Add(target);
                }
                if (lineArrows.Count < 2)
                    throw new InvalidOperationException("Не найдены две концевые стрелки; расположение букв не изменено.");
                // Choose the outside of the section line, separately for each end.
                double cx = 0.0, cy = 0.0;
                foreach (SectionArrowTarget target in lineArrows) { cx += target.Center.X; cy += target.Center.Y; }
                cx /= lineArrows.Count; cy /= lineArrows.Count;
                foreach (SectionArrowTarget target in lineArrows)
                {
                    double side = (target.Center.X - cx) * target.NX + (target.Center.Y - cy) * target.NY;
                    if (Math.Abs(side) < 0.001)
                        throw new InvalidOperationException("Неоднозначна внешняя сторона стрелки; буквы требуют проверки.");
                    if (side < 0.0) { target.NX = -target.NX; target.NY = -target.NY; }
                }
                result.AddRange(lineArrows);
            }
            catch (Exception ex) { AddStyleWarning("Стрелки для размещения букв, лист " + sheetName, lineTag, ex); }
        }
        return result;
    }

    private static SectionArrowTarget FindLetterArrow(Note note, List<SectionArrowTarget> arrows, AssociativeText text)
    {
        // Identify letters by their native geometric dependency AND evaluated
        // section letter. Do not parse internal <W...> control sequences, and
        // never treat an arbitrary note containing "A" as a section letter.
        if (!note.HasAssociativeOrigin) return null;
        Point3d origin;
        Annotation.AssociativeOriginData data = note.GetAssociativeOrigin(out origin);
        if (data.OriginType != AssociativeOriginType.RelativeToGeometry || data.PointOnGeometry == null) return null;
        int count;
        Tag[] parents;
        HashSet<Tag> dependencies = new HashSet<Tag>();
        dependencies.Add(data.PointOnGeometry.Tag);
        string stored = String.Join("", note.GetText());
        try
        {
            NXObject referenced;
            string attribute;
            if (text.GetObjectAttribute(stored, out referenced, out attribute) && referenced != null)
                dependencies.Add(referenced.Tag);
        }
        catch (NXException) { } // A note may not consist of one attribute reference.
        try
        {
            U.So.AskParents(data.PointOnGeometry.Tag,
                UFConstants.UF_SO_ASK_ALL_PARENTS | UFConstants.UF_SO_ASK_PARENTS_RECURSIVELY, out count, out parents);
            if (parents != null) foreach (Tag parent in parents) dependencies.Add(parent);
        }
        catch (NXException) { } // The referenced object may already identify the line.
        string evaluated = text.GetEvaluatedText(note, stored).Trim();
        SectionArrowTarget best = null;
        double bestDistance = Double.MaxValue;
        Tag matchedLine = Tag.Null;
        foreach (SectionArrowTarget target in arrows)
        {
            bool linked = dependencies.Contains(target.LineTag) || dependencies.Contains(target.CurveTag);
            foreach (Tag segment in target.LineSegments) if (dependencies.Contains(segment)) linked = true;
            if (!linked) continue;
            if (!String.Equals(evaluated, target.Letter, StringComparison.Ordinal))
            {

                continue;
            }
            if (matchedLine != Tag.Null && matchedLine != target.LineTag)
                throw new InvalidOperationException("Надпись связана с несколькими линиями разрезов; перенос отменён.");
            matchedLine = target.LineTag;
            double dx = origin.X - target.Center.X, dy = origin.Y - target.Center.Y;
            double distance = dx * dx + dy * dy;
            if (distance < bestDistance) { bestDistance = distance; best = target; }
        }
        return best;
    }

    private static double ReadLetterClearance(Tag noteTag, SectionArrowTarget arrow, out Point3d center, out double support)
    {
        double[] upperLeft = new double[3];
        double width, height;
        U.Drf.AskAnnotationTextBox(noteTag, upperLeft, out width, out height);
        if (width <= 0.0 || height <= 0.0 || Double.IsNaN(width) || Double.IsNaN(height) ||
            Double.IsInfinity(width) || Double.IsInfinity(height))
            throw new InvalidOperationException("NX не вернул измеримый габарит буквы.");
        center = new Point3d(upperLeft[0] + width / 2.0, upperLeft[1] - height / 2.0, upperLeft[2]);
        support = (Math.Abs(arrow.NX) * width + Math.Abs(arrow.NY) * height) / 2.0;
        return (center.X - arrow.Center.X) * arrow.NX + (center.Y - arrow.Center.Y) * arrow.NY - support - arrow.HeadHalfWidth;
    }

    private static void PositionCurrentSectionLetters(string sheetName)
    {
        List<SectionArrowTarget> arrows = ReadCurrentSectionArrows(sheetName);
        if (arrows.Count == 0) return;
        List<Tag> notes = new List<Tag>();
        foreach (BaseNote note in P.Notes.ToArray()) notes.Add(note.Tag);
        HashSet<Tag> usedArrows = new HashSet<Tag>();
        using (AssociativeText text = P.Annotations.CreateAssociativeText())
        {
            foreach (Tag tag in notes)
            {
                Session.UndoMarkId localMark = default(Session.UndoMarkId);
                bool marked = false;
                string context = "Буква разреза, лист " + sheetName;
                try
                {
                    if (!IsLiveTag(tag)) continue;
                    Note note = NXOpen.Utilities.NXObjectManager.Get(tag) as Note;
                    if (note == null || note.IsBlanked || !OnSheet(note)) continue;
                    SectionArrowTarget arrow = FindLetterArrow(note, arrows, text);
                    if (arrow == null) continue;
                    if (usedArrows.Contains(arrow.SegmentTag))
                        throw new InvalidOperationException("Для одной стрелки обнаружено несколько букв; проверьте обозначение.");
                    localMark = S.SetUndoMark(Session.MarkVisibility.Invisible, "Буква у стрелки ЕСКД"); marked = true;
                    using (LetteringPreferences lp = note.GetLetteringPreferences())
                    {
                        lp.SetGeneralText(FontLettering(lp.GetGeneralText(), SectionLetterHeight));
                        lp.Angle = 0.0;
                        note.SetLetteringPreferences(lp);
                    }
                    if (S.UpdateManager.DoUpdate(localMark) != 0)
                        throw new InvalidOperationException("NX не обновил размер буквы перед проверкой отступа.");
                    note = NXOpen.Utilities.NXObjectManager.Get(tag) as Note;
                    if (note == null) throw new InvalidOperationException("Не удалось перечитать букву после оформления.");
                    Point3d origin;
                    Annotation.AssociativeOriginData data = note.GetAssociativeOrigin(out origin);
                    if (data.PointOnGeometry == null)
                        throw new InvalidOperationException("У буквы нет штатной привязки к геометрии стрелки.");
                    Tag associatedPoint = data.PointOnGeometry.Tag;
                    Point3d center;
                    double support;
                    double before = ReadLetterClearance(tag, arrow, out center, out support);
                    double offset = SectionLetterClearance + arrow.HeadHalfWidth + support;
                    Point3d wanted = new Point3d(arrow.Center.X + arrow.NX * offset, arrow.Center.Y + arrow.NY * offset, center.Z);
                    Point3d moved = new Point3d(origin.X + wanted.X - center.X, origin.Y + wanted.Y - center.Y, origin.Z);
                    note.SetAssociativeOrigin(data, moved);
                    if (S.UpdateManager.DoUpdate(localMark) != 0)
                        throw new InvalidOperationException("NX не обновил положение буквы разреза.");
                    note = NXOpen.Utilities.NXObjectManager.Get(tag) as Note;
                    if (note == null || !note.HasAssociativeOrigin)
                        throw new InvalidOperationException("Не сохранилась ассоциативная привязка буквы.");
                    Annotation.AssociativeOriginData afterData = note.GetAssociativeOrigin(out origin);
                    if (afterData.OriginType != data.OriginType || afterData.PointOnGeometry == null || afterData.PointOnGeometry.Tag != associatedPoint)
                        throw new InvalidOperationException("Изменилась геометрическая привязка буквы.");
                    double actual = ReadLetterClearance(tag, arrow, out center, out support);
                    if (Math.Abs(actual - SectionLetterClearance) > 0.05)
                        throw new InvalidOperationException("NX не подтвердил зазор до буквы: " + SectionNumber(actual) + " мм вместо 2 мм.");

                    SectionLetterPlacement placement = new SectionLetterPlacement();
                    placement.NoteTag = tag; placement.Arrow = arrow; placement.Context = context;
                    SectionLetterPlacements.Add(placement);
                    usedArrows.Add(arrow.SegmentTag); PositionedSectionLetters++;
                }
                catch (Exception ex)
                {
                    if (marked) S.UndoToMark(localMark, null);
                    AddStyleWarning(context, tag, ex);
                }
                finally { if (marked) S.DeleteUndoMark(localMark, null); }
            }
        }
        foreach (SectionArrowTarget arrow in arrows)
            if (!usedArrows.Contains(arrow.SegmentTag))
                Warnings.Add("Лист " + sheetName + ": не подтверждено положение буквы у стрелки " + arrow.SegmentTag.ToString() +
                    ". Не удалось однозначно найти штатную ассоциативную надпись.");
    }

    private static void AuditFinalSectionLetters()
    {
        foreach (SectionLetterPlacement placement in SectionLetterPlacements)
        {
            try
            {
                if (!IsLiveTag(placement.NoteTag)) throw new InvalidOperationException("Буква была пересоздана при обновлении листа.");
                NXOpen.Line curve = NXOpen.Utilities.NXObjectManager.Get(placement.Arrow.CurveTag) as NXOpen.Line;
                if (curve == null) throw new InvalidOperationException("Стрелка была пересоздана при обновлении листа.");
                placement.Arrow.Start = curve.StartPoint; placement.Arrow.End = curve.EndPoint;
                Point3d center;
                double support;
                double gap = ReadLetterClearance(placement.NoteTag, placement.Arrow, out center, out support);

                if (Math.Abs(gap - SectionLetterClearance) > 0.05)
                    throw new InvalidOperationException("После обновления листа зазор до буквы стал " + SectionNumber(gap) + " мм.");
            }
            catch (Exception ex) { AddStyleWarning(placement.Context + ", итоговая проверка", placement.NoteTag, ex); }
        }
    }

    private static int UpdatedSectionViews;
    private static bool SectionGeometryDefaultsVerified;
    // The confirmed working setup uses Medium in part preferences and in the
    // new-section builder. Both existing GOOD/BAD sections already use Medium.
    // This matches that working baseline; it is not an ESKD quality requirement
    // or proof that Fine alone caused the missing geometry.
    private const NXOpen.Preferences.GeneralViewQualityOption SectionCreationQuality =
        NXOpen.Preferences.GeneralViewQualityOption.Medium;

    private sealed class SectionVisibilityState
    {
        public int Visible;
        public int Clipped;
        public int Erased;
        public int ErasedEdges;
        public int ErasedBodies;
        public int SystemErasedBodies;
    }

    private static SectionVisibilityState ReadSectionVisibility(Tag viewTag)
    {
        SectionVisibilityState state = new SectionVisibilityState();
        Tag[] visible, clipped;
        U.View.AskVisibleObjects(viewTag, out state.Visible, out visible, out state.Clipped, out clipped);
        // Cycle only while reading. NX forbids changing VDEs during a cycle.
        Tag objectTag = Tag.Null;
        HashSet<Tag> visited = new HashSet<Tag>();
        while (true)
        {
            U.View.CycleObjects(viewTag, UFView.CycleObjectsEnum.ErasedObjects, ref objectTag);
            if (objectTag == Tag.Null) break;
            if (!visited.Add(objectTag))
                throw new InvalidOperationException("NX повторил объект при чтении скрытий разреза.");
            state.Erased++;
            TaggedObject item = NXOpen.Utilities.NXObjectManager.Get(objectTag);
            if (item is Edge) state.ErasedEdges++;
            if (!(item is Body)) continue;
            state.ErasedBodies++;
            int editCount;
            UFView.VdeDataAndType[] edits;
            U.View.AskVdeDataWithType(objectTag, out editCount, out edits);
            bool fullSystemErase = false;
            bool userEdit = false;
            if (edits != null)
                for (int i = 0; i < editCount && i < edits.Length; i++)
                {
                    UFView.VdeDataAndType edit = edits[i];
                    if (edit.view_tag != viewTag) continue;
                    if (edit.vde_type == UFView.VdeType.VdeUser) userEdit = true;
                    // Here font=0 belongs to a VDE erase record, NOT to
                    // ViewPrfs.visible_line_font (where 0 means Original).
                    if (edit.vde_type == UFView.VdeType.VdeSystem && edit.font == 0 &&
                        Math.Abs(edit.start_parameter) < 0.000001 &&
                        Math.Abs(edit.end_parameter - 1.0) < 0.000001)
                        fullSystemErase = true;
                }
            if (fullSystemErase && !userEdit)
            {
                state.SystemErasedBodies++;
            }
        }
        return state;
    }

    private static void SetNativeSectionBackground(Tag viewTag, bool enabled)
    {
        // Read/modify/write ONLY sx_background. Do not replace the entire
        // preferences structure with defaults or remove any VDE records.
        UFDraw.SxviewPrfs prefs;
        U.Draw.AskSxviewDisplay(viewTag, out prefs);
        prefs.sx_background = enabled ? UFDraw.SxBackground.SxBackgroundOn :
            UFDraw.SxBackground.SxBackgroundOff;
        U.Draw.SetSxviewDisplay(viewTag, ref prefs);
    }

    private static void UpdateCurrentSectionGeometry(string sheetName)
    {
        if (PreserveSheetGeometry(Sheet)) return;
        // This pass runs after section-line styling and before annotation tags
        // are collected, because updating a section can regenerate its labels.
        List<Tag> tags = new List<Tag>();
        foreach (DraftingView view in Sheet.GetDraftingViews())
        {
            try { if (view is SectionView) tags.Add(view.Tag); }
            catch (NXException ex) { AddStyleWarning("Список разрезов, лист " + sheetName, Tag.Null, ex); }
        }
        foreach (Tag tag in tags)
        {
            if (PreserveSheetGeometry(Sheet)) return;
            Session.UndoMarkId localMark = default(Session.UndoMarkId);
            bool marked = false;
            string context = "Геометрия разреза, лист " + sheetName;
            try
            {
                if (!IsLiveTag(tag)) continue;
                SectionView view = NXOpen.Utilities.NXObjectManager.Get(tag) as SectionView;
                if (view == null) continue;
                context = "Разрез " + view.Name + ", лист " + sheetName;
                bool originalForeground = view.Style.Section.Foreground;
                bool originalCrosshatch = view.Style.Section.CrossHatch;
                SectionVisibilityState before = ReadSectionVisibility(tag);

                Tag drawingTag;
                U.Draw.AskDrawingOfView(tag, out drawingTag);
                if (drawingTag == Tag.Null)
                    throw new InvalidOperationException("Не найден лист, которому принадлежит разрез.");
                localMark = S.SetUndoMark(Session.MarkVisibility.Invisible, "Восстановление фона разреза ЕСКД");
                marked = true;

                LineProfile widths = new LineProfile(Sheet);
                if (HasDrawingDimensions)
                {
                    bool vis = view.Style.VisibleLines.VisibleWidth != widths.Contour;
                    bool hid = view.Style.HiddenLines.HiddenlineWidth != widths.ThinView;
                    if (vis) view.Style.VisibleLines.VisibleWidth = widths.Contour;
                    if (hid) view.Style.HiddenLines.HiddenlineWidth = widths.ThinView;
                    if (vis || hid) view.Commit();
                }
                // Preserve the fix for missing background geometry caused by the
                // section-line UseOffset corridor. It has now been disabled
                // for existing lines and part defaults before this update.
                // Do not toggle Background Off or delete VDE records.
                SetNativeSectionBackground(tag, true);
                U.Draw.UpdateOneView(drawingTag, tag);

                SectionView fresh = NXOpen.Utilities.NXObjectManager.Get(tag) as SectionView;
                if (fresh == null) throw new InvalidOperationException("Не удалось перечитать обновлённый разрез.");
                if (HasDrawingDimensions && (fresh.IsOutOfDate || fresh.Style.VisibleLines.VisibleWidth != widths.Contour ||
                    fresh.Style.HiddenLines.HiddenlineWidth != widths.ThinView))
                    throw new InvalidOperationException("После обновления не подтверждены состояние или толщины линий разреза.");
                UFDraw.SxviewPrfs native;
                U.Draw.AskSxviewDisplay(tag, out native);
                if (!fresh.Style.Section.Background || native.sx_background != UFDraw.SxBackground.SxBackgroundOn)
                    throw new InvalidOperationException("NX не подтвердил Background (Геометрия за секущей плоскостью).");
                if (fresh.Style.Section.Foreground != originalForeground ||
                    fresh.Style.Section.CrossHatch != originalCrosshatch)
                    throw new InvalidOperationException("При восстановлении изменились передний план или штриховка.");
                SectionVisibilityState after = ReadSectionVisibility(tag);

                if (before.SystemErasedBodies == 0 && after.SystemErasedBodies > 0 && after.Visible < before.Visible)
                    throw new InvalidOperationException("После пересчёта появилось системное скрытие тела и уменьшилось число видимых объектов. Пересчёт отменён.");
                CheckDrawingLinks(context);
                UpdatedSectionViews++;

                if (after.SystemErasedBodies > 0)
                    Warnings.Add(context + ": NX системно скрывает тел: " + after.SystemErasedBodies.ToString() +
                        ". Проверьте внутренние кромки.");
                // Visibility counts alone do not certify drawing correctness.
            }
            catch (Exception ex)
            {
                if (marked)
                {
                    S.UndoToMark(localMark, null);
                    CheckDrawingLinks("локальный откат: " + context);
                }

                AddStyleWarning(context, tag, ex);
            }
            finally { PendingSectionUpdates.Remove(tag); if (marked) S.DeleteUndoMark(localMark, null); }
        }
    }

    private static void VerifyNewSectionDefaults(bool savedBackground,
        NXOpen.Preferences.GeneralViewQualityOption savedQuality)
    {
        SectionGeometryDefaultsVerified = false;

        // Independently read actual part preferences and an uncommitted creation
        // builder. No test view is inserted. The initial builder has no parent;
        // these checks do not certify the geometry of a future placed section.
        try
        {
            bool directBackground = P.ViewPreferences.Section.Background;
            NXOpen.Preferences.GeneralViewQualityOption directQuality = P.ViewPreferences.General.ViewQuality;

            SectionViewBuilder probe = P.DraftingViews.CreateSectionViewBuilder(null);
            try
            {
                ViewStyleSectionBuilder style = probe.ViewStyle.ViewStyleSection;
                NXOpen.Preferences.GeneralViewQualityOption newQuality = probe.ViewStyle.ViewStyleGeneral.ViewQuality;
                bool corridorOff = !probe.ViewStyle.ViewSectionLineStyleBuilder.UseOffset;
                SectionGeometryDefaultsVerified = corridorOff && savedBackground && directBackground && style.Background &&
                    savedQuality == SectionCreationQuality && directQuality == SectionCreationQuality &&
                    newQuality == SectionCreationQuality;

                if (!SectionGeometryDefaultsVerified)
                    Warnings.Add("Не все настройки новых видов подтверждены: требуются " +
                        "View Quality (Качество вида) = Medium (Среднее) и " +
                        "Background (Геометрия за секущей плоскостью) = On (Включено), " +
                        "Use Offset (Геометрическое смещение) = Off (Выключено).");
            }
            finally { probe.Destroy(); }
        }
        catch (Exception ex)
        {

            AddStyleWarning("Не удалось проверить настройки будущего разреза", Tag.Null, ex);
        }
    }

    private static int NormalizedSymmetricTolerances;
    // NX multiplies this by the tolerance character height. Doubling the old
    // 0.2 increases the nominal-to-tolerance gap without spreading glyphs.
    // This is a layout choice, not a millimeter value prescribed by GOST.
    private const double ToleranceTextGapFactor = 0.4;

    private static bool IsSymmetricPair(double upper, double lower)
    {
        // Require exact equality of the stored magnitudes, not equality after
        // display rounding. Unequal engineering limits must never be collapsed.
        return !Double.IsNaN(upper) && !Double.IsNaN(lower) &&
            !Double.IsInfinity(upper) && !Double.IsInfinity(lower) &&
            upper > 0.0 && lower < 0.0 && upper == -lower;
    }

    private static void NormalizeSymmetricToleranceDefaults(DimensionStyleBuilder b)
    {
        // This builder stores defaults for both linear units and angles. Only
        // switch the shared presentation if every stored pair is symmetric.
        // Never enable tolerances where the current default is None.
        if (b.ToleranceType == ToleranceType.BilateralTwoLines &&
            IsSymmetricPair(b.UpperToleranceMetric, b.LowerToleranceMetric) &&
            IsSymmetricPair(b.UpperToleranceEnglish, b.LowerToleranceEnglish) &&
            IsSymmetricPair(b.UpperToleranceDegrees, b.LowerToleranceDegrees))
            b.ToleranceType = ToleranceType.BilateralOneLine;
    }

    private static void NormalizeSymmetricTolerance(Tag tag, string context)
    {
        // One-line bilateral means +/- the upper value in NX. Use it only
        // where both effective limits are already equal and opposite.
        Session.UndoMarkId localMark = default(Session.UndoMarkId);
        bool marked = false;
        try
        {
            Dimension dimension = NXOpen.Utilities.NXObjectManager.Get(tag) as Dimension;
            if (dimension == null || dimension.ToleranceType != ToleranceType.BilateralTwoLines) return;
            double upper = dimension.UpperToleranceValue;
            double lower = dimension.LowerToleranceValue;
            double upperMetric = dimension.UpperMetricToleranceValue;
            double lowerMetric = dimension.LowerMetricToleranceValue;
            if (!IsSymmetricPair(upper, lower) || !IsSymmetricPair(upperMetric, lowerMetric)) return;
            double nominal = dimension.ComputedSize;
            int nominalPlaces = dimension.NominalDecimalPlaces;
            int metricNominalPlaces = dimension.MetricNominalDecimalPlaces;
            int tolerancePlaces = dimension.ToleranceDecimalPlaces;
            int metricTolerancePlaces = dimension.MetricToleranceDecimalPlaces;

            localMark = S.SetUndoMark(Session.MarkVisibility.Invisible, "Симметричный допуск ЕСКД");
            marked = true;
            dimension.ToleranceType = ToleranceType.BilateralOneLine;
            Dimension fresh = NXOpen.Utilities.NXObjectManager.Get(tag) as Dimension;
            if (fresh == null || fresh.ToleranceType != ToleranceType.BilateralOneLine ||
                fresh.UpperToleranceValue != upper || fresh.UpperMetricToleranceValue != upperMetric ||
                fresh.ComputedSize != nominal || fresh.NominalDecimalPlaces != nominalPlaces ||
                fresh.MetricNominalDecimalPlaces != metricNominalPlaces ||
                fresh.ToleranceDecimalPlaces != tolerancePlaces ||
                fresh.MetricToleranceDecimalPlaces != metricTolerancePlaces)
                throw new InvalidOperationException("Не подтверждена запись через ± с сохранением номинала, пределов и точности.");
            NormalizedSymmetricTolerances++;

        }
        catch (Exception ex)
        {
            if (marked) S.UndoToMark(localMark, null);
            AddStyleWarning("Запись симметричного допуска: " + context, tag, ex);
        }
        finally { if (marked) S.DeleteUndoMark(localMark, null); }
    }

    private static bool DimensionSpacingMatches(LetteringStyleBuilder b)
    {
        return Math.Abs(b.DimensionTextCharSpaceFactor - CharacterSpacingFactor) < 0.0001 &&
            Math.Abs(b.AppendedTextCharSpaceFactor - CharacterSpacingFactor) < 0.0001 &&
            Math.Abs(b.ToleranceTextCharSpaceFactor - CharacterSpacingFactor) < 0.0001 &&
            Math.Abs(b.AppendedTextSpaceFactor - AppendedTextGapFactor) < 0.0001 &&
            Math.Abs(b.ToleranceTextSpaceFactor - ToleranceTextGapFactor) < 0.0001 &&
            Math.Abs(b.DimLineSpaceFactor - DimensionLineGap / MainTextHeight) < 0.0001;
    }

    // Native crosshatch parameters from uf_drf.h use zero-based indices:
    // mpr[11] angle, mpr[12] distance, mpr[13] boundary tolerance;
    // mpi[31] material, mpi[67] color, mpi[68] line width/density.
    private const double SectionHatchDistance = 2.0;
    private const int HatchDistanceIndex = 12;
    private static int StyledSectionHatches;
    private static bool HatchDefaultsVerified;
    private static readonly HashSet<Tag> ProcessedSectionHatches = new HashSet<Tag>();
    private static readonly List<SectionHatchTarget> SectionHatchTargets = new List<SectionHatchTarget>();

    private sealed class SectionHatchTarget
    {
        public Tag HatchTag;
        public Tag ViewTag;
        public string Context;
        public int ExpectedWidth;
    }

    private sealed class HatchSettingsSnapshot
    {
        public Tag HatchTag;
        public readonly int[] Integers = new int[100];
        public readonly double[] Reals = new double[70];
        public string RadiusText, DiameterText;
        public double Distance { get { return Reals[HatchDistanceIndex]; } }
    }

    private static bool IsCrosshatchObject(Tag tag)
    {
        if (!IsLiveTag(tag)) return false;
        int type, subtype;
        U.Obj.AskTypeAndSubtype(tag, out type, out subtype);
        return type == UFConstants.UF_drafting_entity_type &&
            subtype == UFConstants.UF_draft_crosshatch_subtype;
    }

    private static HatchSettingsSnapshot ReadSectionHatchSettings(Tag hatchTag)
    {
        // Input is the actual annotation tag, never a section solid or a
        // cutting-line segment. No HatchBuilder is opened for existing hatches.
        if (!IsCrosshatchObject(hatchTag))
            throw new InvalidOperationException("Объект не является штриховкой: " + hatchTag.ToString());
        HatchSettingsSnapshot value = new HatchSettingsSnapshot();
        value.HatchTag = hatchTag;
        U.Drf.AskObjectPreferences(hatchTag, value.Integers, value.Reals,
            out value.RadiusText, out value.DiameterText);
        if (Double.IsNaN(value.Distance) || Double.IsInfinity(value.Distance) || value.Distance <= 0.0)
            throw new InvalidOperationException("NX вернул недопустимый шаг штриховки.");
        return value;
    }

    private static bool SameHatchAppearance(HatchSettingsSnapshot a, HatchSettingsSnapshot b)
    {
        return a.Integers[31] == b.Integers[31] &&
            a.Integers[67] == b.Integers[67] &&
            Math.Abs(a.Reals[11] - b.Reals[11]) < 0.000001 &&
            Math.Abs(a.Reals[13] - b.Reals[13]) < 0.000001;
    }

    private static List<SectionHatchTarget> FindCurrentSectionHatches(string sheetName)
    {
        Dictionary<Tag, string> contexts = new Dictionary<Tag, string>();
        Dictionary<string, Tag> viewNames = new Dictionary<string, Tag>(StringComparer.OrdinalIgnoreCase);
        Dictionary<Tag, HashSet<Tag>> viewObjects = new Dictionary<Tag, HashSet<Tag>>();
        Dictionary<Tag, bool> hatchEnabled = new Dictionary<Tag, bool>();
        foreach (DraftingView view in Sheet.GetDraftingViews())
        {
            SectionView section = view as SectionView;
            if (section == null) continue;
            Tag viewTag = section.Tag;
            contexts[viewTag] = "Штриховка разреза " + section.Name + ", лист " + sheetName;
            viewNames[ViewKey(section.Name)] = viewTag;
            hatchEnabled[viewTag] = section.Style.Section.CrossHatch;
            HashSet<Tag> objects = new HashSet<Tag>();
            try
            {
                int visibleCount, clippedCount;
                Tag[] visible, clipped;
                U.View.AskVisibleObjects(viewTag, out visibleCount, out visible, out clippedCount, out clipped);
                if (visible != null) foreach (Tag tag in visible) objects.Add(tag);
                if (clipped != null) foreach (Tag tag in clipped) objects.Add(tag);
            }
            catch (Exception)
            {
                // View dependency is the primary owner test and remains usable.

            }
            viewObjects[viewTag] = objects;
        }

        List<SectionHatchTarget> result = new List<SectionHatchTarget>();
        Dictionary<Tag, int> matched = new Dictionary<Tag, int>();
        foreach (Tag view in contexts.Keys) matched[view] = 0;
        if (contexts.Count == 0) return result;
        // Cycle actual drafting entities. The old SX-solid-to-hatch route
        // failed in the user's NX 2606 with "Tag is not a section line segment".
        Tag candidate = Tag.Null;
        for (;;)
        {
            U.Obj.CycleObjsInPart(P.Tag, UFConstants.UF_drafting_entity_type, ref candidate);
            if (candidate == Tag.Null) break;
            try
            {
                if (!IsCrosshatchObject(candidate)) continue;
                Tag ownerView = Tag.Null;
                string ownerName = "";
                int dependent = 0;
                try { U.View.AskViewDependentStatus(candidate, out dependent, out ownerName); }
                catch (NXException)
                {  }
                if (dependent == 1 && !String.IsNullOrEmpty(ownerName))
                {
                    if (!viewNames.TryGetValue(ViewKey(ownerName), out ownerView))
                    {
                        Tag namedView;
                        U.View.AskTagOfViewName(ownerName, out namedView);
                        if (contexts.ContainsKey(namedView)) ownerView = namedView;
                    }
                }
                if (ownerView == Tag.Null)
                {
                    foreach (KeyValuePair<Tag, HashSet<Tag>> pair in viewObjects)
                        if (pair.Value.Contains(candidate))
                        {
                            if (ownerView != Tag.Null)
                                throw new InvalidOperationException("Штриховка найдена сразу в нескольких разрезах.");
                            ownerView = pair.Key;
                        }
                }

                if (ownerView == Tag.Null) continue;
                SectionHatchTarget target = new SectionHatchTarget();
                target.HatchTag = candidate; target.ViewTag = ownerView; target.Context = contexts[ownerView];
                result.Add(target); matched[ownerView]++;
            }
            catch (Exception ex)
            {

                AddStyleWarning("Поиск штриховки, лист " + sheetName, candidate, ex);
            }
        }
        foreach (Tag view in contexts.Keys)
        {

            if (hatchEnabled[view] && matched[view] == 0)
                Warnings.Add(contexts[view] + ": штриховка включена, но её объект не найден. Шаг существующей штриховки не подтверждён.");
        }
        return result;
    }

    private static void StyleCurrentSectionHatches(string sheetName)
    {
        List<SectionHatchTarget> targets;
        try { targets = FindCurrentSectionHatches(sheetName); }
        catch (Exception ex)
        {

            AddStyleWarning("Поиск штриховок, лист " + sheetName, Tag.Null, ex);
            return;
        }
        foreach (SectionHatchTarget target in targets)
        {
            if (ProcessedSectionHatches.Contains(target.HatchTag)) continue;
            Session.UndoMarkId localMark = default(Session.UndoMarkId);
            bool marked = false;
            string stage = "чтение параметров штриховки";
            try
            {
                HatchSettingsSnapshot before = ReadSectionHatchSettings(target.HatchTag);
                target.ExpectedWidth = new LineProfile(Sheet).NativeThin;
                if (Math.Abs(before.Distance - SectionHatchDistance) >= 0.000001 ||
                    before.Integers[68] != target.ExpectedWidth)
                {
                    stage = "запись шага штриховки";
                    localMark = S.SetUndoMark(Session.MarkVisibility.Invisible, "Шаг штриховки 2 мм");
                    marked = true;
                    double[] parameters = (double[])before.Reals.Clone();
                    int[] integers = (int[])before.Integers.Clone();
                    parameters[HatchDistanceIndex] = SectionHatchDistance;
                    integers[68] = target.ExpectedWidth;
                    // Change only distance and physical line width. Preserve
                    // material, angle, colors, boundary tolerance and geometry.
                    U.Drf.SetObjectPreferences(target.HatchTag, integers, parameters,
                        before.RadiusText, before.DiameterText);
                }
                stage = "проверка записанного шага";
                HatchSettingsSnapshot after = ReadSectionHatchSettings(target.HatchTag);
                if (!(Math.Abs(after.Distance - SectionHatchDistance) < 0.000001))
                    throw new InvalidOperationException("NX не подтвердил шаг штриховки 2 мм.");
                if (after.Integers[68] != target.ExpectedWidth)
                    throw new InvalidOperationException("NX не подтвердил тонкую линию штриховки.");
                if (!SameHatchAppearance(before, after))
                    throw new InvalidOperationException("Изменились угол, материал, цвет или точность границы штриховки.");
                ProcessedSectionHatches.Add(target.HatchTag);
                SectionHatchTargets.Add(target);

            }
            catch (Exception ex)
            {
                if (marked) S.UndoToMark(localMark, null);

                AddStyleWarning(target.Context + ", этап: " + stage, target.HatchTag, ex);
            }
            finally { if (marked) S.DeleteUndoMark(localMark, null); }
        }
    }

    private static void VerifyHatchDefaults(double savedDistance)
    {
        HatchDefaultsVerified = false;
        try
        {
            UFDrf.HatchFillPreferences native = new UFDrf.HatchFillPreferences();
            U.Drf.AskHatchFillPreferences(ref native);
            // An uncommitted creation builder checks the defaults seen by the
            // Crosshatch command. No test annotation or section is inserted.
            HatchBuilder probe = P.Annotations.Hatches.CreateHatchBuilder(null);
            double creationDistance;
            try { creationDistance = probe.HatchFillSettings.Distance; }
            finally { probe.Destroy(); }
            HatchDefaultsVerified = Math.Abs(savedDistance - SectionHatchDistance) < 0.000001 &&
                Math.Abs(native.hatch_distance - SectionHatchDistance) < 0.000001 &&
                Math.Abs(creationDistance - SectionHatchDistance) < 0.000001;

            if (!HatchDefaultsVerified)
                throw new InvalidOperationException("Не все настройки новой штриховки подтверждены как 2 мм. Проверьте шаг штриховки разреза.");
        }
        catch (Exception ex) { AddStyleWarning("Проверка шага новой штриховки", Tag.Null, ex); }
    }

    private static void AuditFinalSectionHatches()
    {
        // Read only after the final sheet refresh. Do not reopen sheets or
        // rebuild views after the new ESKD tables have been created.
        StyledSectionHatches = 0;
        foreach (SectionHatchTarget target in SectionHatchTargets)
        {
            try
            {
                HatchSettingsSnapshot value = ReadSectionHatchSettings(target.HatchTag);

                if (!(Math.Abs(value.Distance - SectionHatchDistance) < 0.000001))
                    throw new InvalidOperationException("После итогового обновления шаг штриховки отличается от 2 мм.");
                if (value.Integers[68] != target.ExpectedWidth)
                    throw new InvalidOperationException("После итогового обновления изменилась толщина штриховки.");
                StyledSectionHatches++;
            }
            catch (Exception ex)
            {

                AddStyleWarning(target.Context + ", итоговая проверка", target.HatchTag, ex);
            }
        }
    }

    private static void ApplyProjectDraftingPreferences()
    {
        NXOpen.Drafting.PreferencesBuilder b = P.SettingsManager.CreatePreferencesBuilder();
        try
        {
            ApplyLetteringStyle(b.AnnotationStyle.LetteringStyle);
            ApplyDimensionAppearance(b.AnnotationStyle);
            NormalizeSymmetricToleranceDefaults(b.AnnotationStyle.DimensionStyle);
            b.TableCellStyle.SlantAngle = 0.0;

            b.AnnotationStyle.HatchStyle.HatchDistance = SectionHatchDistance;
            b.AnnotationStyle.HatchStyle.LineWidth = new LineProfile(Sheet).ThinAnnotation;
            // GOST 2.306, 5: default 45 degrees. Existing 30/60-degree or
            // opposite-direction hatches remain valid and keep their angles.
            b.AnnotationStyle.HatchStyle.HatchAngle = 45.0;
            b.AnnotationStyle.SymbolStyle.DraftingSurfaceFinishStandard = SurfaceFinishStandard.Eskd;
            ApplySectionLabelStyle(b.ViewSectionLabel);
            ApplyViewLetterSizes(b.ViewLabel);
            ApplyViewLetterSizes(b.ViewProjectedLabel);
            ApplyDetailLetterSizes(b.ViewDetailLabel);
            b.ViewWorkflow.UseLineAntialiasing = true;

            // Match the supplied correct-section creation defaults. Do not
            // reintroduce Fine from the older recorded appearance journal.
            b.ViewStyle.ViewStyleGeneral.ViewQuality = SectionCreationQuality;
            b.ViewStyle.ViewStyleVisibleLines.VisibleWidth = new LineProfile(Sheet).Contour;
            b.ViewStyle.ViewStyleHiddenLines.Width = new LineProfile(Sheet).ThinView;
            ApplySectionArrowStyle(b.ViewStyle.ViewSectionLineStyleBuilder);

            // GOST 2.305-2008, 4.7: a section may show geometry behind the
            // cutting plane. Explicitly enable it for the requested full view.
            b.ViewStyle.ViewStyleSection.Background = true;
            b.Commit();
        }
        finally { b.Destroy(); }

        // Write through the direct per-part preference as well, after the
        // composite preferences builder has been destroyed. Existing views
        // have their own display state and are rebuilt separately below.
        P.ViewPreferences.Section.Background = true;

        // Set tabular-note creation defaults explicitly as well.
        UFTabnot.CellPrefs cp;
        U.Tabnot.AskDefaultCellPrefs(out cp);
        SetTableFont(ref cp);
        cp.text_height = StackedToleranceHeight;
        cp.line_space_factor = LineFactorForHeight(cp.text_height);
        try { U.Tabnot.SetDefaultCellPrefs(ref cp); }
        catch (NXException ex)
        {
            throw new InvalidOperationException("Настройки текста новых таблиц: " + ex.Message, ex);
        }
        VerifyDefaultTableFitMethods();

        // Exact display switch from Drawing settings.cs and the user's message.
        // It reveals existing object colors; it does not recolor model geometry.
        P.Preferences.ColorSettingVisualization.MonochromeDisplay = false;
        P.Preferences.LineVisualization.SetPixelWidths(new int[] { 1, 1, 1, 1, 2, 2, 3, 3, 3 });
    }

    private static double[] MeasureCalibrationText(Tag tag, string[] lines, double height,
        double characterFactor, double lineFactor, Session.UndoMarkId mark)
    {
        Note note = NXOpen.Utilities.NXObjectManager.Get(tag) as Note;
        if (note == null) throw new InvalidOperationException("NX не создал контрольную строку шрифта.");
        note.SetText(lines);
        using (LetteringPreferences lp = note.GetLetteringPreferences())
        {
            Lettering text = FontLettering(lp.GetGeneralText(), height);
            text.CharacterSpaceFactor = characterFactor;
            text.LineSpaceFactor = lineFactor;
            lp.SetGeneralText(text); lp.Angle = 0; lp.HorizTextJust = TextJustification.Left;
            note.SetLetteringPreferences(lp);
        }
        // SetText/SetLetteringPreferences edits must be updated before measuring.
        // The temporary NX note is deleted below; no diagnostic files are created.
        if (S.UpdateManager.DoUpdate(mark) != 0 || !IsLiveTag(tag))
            throw new InvalidOperationException("NX не обновил контрольный текст перед измерением.");
        double width, measuredHeight;
        U.Drf.AskAnnotationTextBox(tag, new double[3], out width, out measuredHeight);
        if (Double.IsNaN(width) || Double.IsInfinity(width) || width <= 0 ||
            Double.IsNaN(measuredHeight) || Double.IsInfinity(measuredHeight) || measuredHeight <= 0)
            throw new InvalidOperationException("NX вернул пустой габарит контрольного текста.");
        return new double[] { width, measuredHeight };
    }

    private static double MeasureAdvance(Tag tag, string glyph, double height,
        double factor, Session.UndoMarkId mark)
    {
        double one = MeasureCalibrationText(tag, new string[] { glyph }, height, factor, 1.0, mark)[0];
        double two = MeasureCalibrationText(tag, new string[] { glyph + glyph }, height, factor, 1.0, mark)[0];
        return two - one;
    }

    private static void CalibrateCharacterSpacing()
    {
        // Measured from the actual embedded type-A font: cap height=700 units,
        // H/Н advance=450 (7d glyph + 2d gap), M/М advance=550 (9d + 2d), d=50.
        // Subtracting single/double-glyph rectangles cancels italic overhang.
        // It is wrong to compare the horizontal bounding boxes of inclined glyphs:
        // those boxes can overlap even when the GOST inter-glyph gap is correct.
        Tag probe = Tag.Null;
        Session.UndoMarkId mark = S.SetUndoMark(Session.MarkVisibility.Invisible, "Интервал шрифта ГОСТ А");
        try
        {
            U.Drf.CreateNote(1, new string[] { "Н" }, new double[] { 25, 25, 0 }, 0, out probe);
            double atZero = MeasureAdvance(probe, "Н", MainTextHeight, 0.0, mark);
            double atOne = MeasureAdvance(probe, "Н", MainTextHeight, 1.0, mark);
            double target = MainTextHeight * 9.0 / 14.0;
            double factor;
            if (Math.Abs(atOne - target) <= 0.02) factor = 1.0;
            else
            {
                double slope = atOne - atZero;
                if (Math.Abs(slope) < 0.00001)
                    throw new InvalidOperationException("NX не меняет измеримый межбуквенный шаг.");
                factor = (target - atZero) / slope;
            }
            if (Double.IsNaN(factor) || Double.IsInfinity(factor) || factor < 0 || factor > 10)
                throw new InvalidOperationException("NX вернул недопустимый коэффициент межбуквенного интервала.");
            if (Math.Abs(MeasureAdvance(probe, "Н", MainTextHeight, factor, mark) - target) > 0.02 ||
                Math.Abs(MeasureAdvance(probe, "M", MainTextHeight, factor, mark) - MainTextHeight * 11.0 / 14.0) > 0.03 ||
                Math.Abs(MeasureAdvance(probe, "Н", StackedToleranceHeight, factor, mark) - StackedToleranceHeight * 9.0 / 14.0) > 0.02)
                throw new InvalidOperationException("Контрольные строки не подтвердили пропорциональный интервал для размеров 3,5 и 2,5 мм.");
            CharacterSpacingFactor = factor;
        }
        catch (Exception ex)
        {
            // Keep the font's documented standard spacing, never restore the
            // old zero spacing and never insert literal spaces into dimensions.
            CharacterSpacingFactor = 1.0;
            Warnings.Add("Установлен стандартный межбуквенный интервал шрифта (коэффициент 1). " +
                "Измерительная проверка NX не завершилась: " + ex.Message +
                " Проверьте просвет в М6: для высоты 3,5 мм номинальное значение по ГОСТ — 0,5 мм.");
        }
        finally
        {
            if (probe != Tag.Null && IsLiveTag(probe)) U.Obj.DeleteObject(probe);
            S.DeleteUndoMark(mark, null);
        }
    }

    private static void CalibrateGeneralLineSpacing()
    {
        Tag probe = Tag.Null;
        Session.UndoMarkId mark = S.SetUndoMark(Session.MarkVisibility.Invisible, "Шаг строк ГОСТ А");
        try
        {
            U.Drf.CreateNote(1, new string[] { "Н" }, new double[] { 25, 25, 0 }, 0, out probe);
            double h = MeasureCalibrationText(probe, new string[] { "Н" }, MainTextHeight, CharacterSpacingFactor, 1, mark)[1];
            double p1 = MeasureCalibrationText(probe, new string[] { "Н", "Н" }, MainTextHeight, CharacterSpacingFactor, 1, mark)[1] - h;
            double p2 = MeasureCalibrationText(probe, new string[] { "Н", "Н" }, MainTextHeight, CharacterSpacingFactor, 2, mark)[1] - h;
            if (p1 <= 0 || Math.Abs(p2 - p1) < 0.00001)
                throw new InvalidOperationException("NX не вернул измеримый шаг строк.");
            double factor = 1.0 + (5.5 - p1) / (p2 - p1);
            if (factor < 0 || factor > 10 || Double.IsNaN(factor) || Double.IsInfinity(factor))
                throw new InvalidOperationException("NX вернул недопустимый коэффициент шага строк.");
            double measured = MeasureCalibrationText(probe, new string[] { "Н", "Н" }, MainTextHeight, CharacterSpacingFactor, factor, mark)[1] - h;
            if (Math.Abs(measured - 5.5) > 0.02)
                throw new InvalidOperationException("Контрольный шаг строк отличается от 5,5 мм.");
            GeneralLineFactor = factor;
            LinePitchBaseRatio = (2.0 * p1 - p2) / MainTextHeight;
            LinePitchSlopeRatio = (p2 - p1) / MainTextHeight;
        }
        catch (Exception ex)
        {
            GeneralLineFactor = 1.0;
            Warnings.Add("Не удалось автоматически подтвердить шаг строк 5,5 мм: " + ex.Message +
                " Проверьте межстрочный интервал технических требований.");
        }
        finally
        {
            if (probe != Tag.Null && IsLiveTag(probe)) U.Obj.DeleteObject(probe);
            S.DeleteUndoMark(mark, null);
        }
    }

    private static string NormalizeInlineFont(string text)
    {
        if (String.IsNullOrEmpty(text)) return text;
        // Replace only NX's explicit numeric font token, leaving attributes,
        // dimension control codes, symbols, wording and numerical values intact.
        return System.Text.RegularExpressions.Regex.Replace(text, @"<F[0-9]+>",
            "<F" + FontIndex.ToString(CultureInfo.InvariantCulture) + ">",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private static void NormalizeNoteFonts(BaseNote note)
    {
        string[] lines = note.GetText();
        bool changed = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string replacement = NormalizeInlineFont(lines[i]);
            if (replacement != lines[i]) { lines[i] = replacement; changed = true; }
        }
        if (changed) note.SetText(lines);
    }

    private static void SetTableFont(ref UFTabnot.CellPrefs cp)
    {
        cp.text_font = FontIndex;
        cp.text_aspect_ratio = 1.0;
        cp.text_slant = 0.0;
        cp.is_italic = false;
        cp.char_space_factor = CharacterSpacingFactor;
        double[] standard = new double[] { 2.5, 3.5, 5, 7, 10, 14, 20, 28, 40 };
        foreach (double height in standard)
            if (cp.text_height <= height + 0.001) { cp.text_height = height; break; }
        cp.line_space_factor = LineFactorForHeight(cp.text_height);
        NormalizeTableFitMethods(ref cp);
        cp.text_density = 3;
        cp.text_color = 216;
        // Keep the table's rotation, grid and contents. Do not silently shrink
        // below type-A sizes or remove spaces to make a crowded cell fit.
    }

    private static void StyleExistingTable(Tag table)
    {
        int nr, nc;
        U.Tabnot.AskNmRows(table, out nr);
        U.Tabnot.AskNmColumns(table, out nc);
        for (int r = 0; r < nr; r++)
        {
            Tag row; U.Tabnot.AskNthRow(table, r, out row);
            for (int c = 0; c < nc; c++)
            {
                Tag column, cell;
                U.Tabnot.AskNthColumn(table, c, out column);
                U.Tabnot.AskCellAtRowCol(row, column, out cell);
                UFTabnot.CellPrefs cp; U.Tabnot.AskCellPrefs(cell, out cp);
                SetTableFont(ref cp);
                U.Tabnot.SetCellPrefs(cell, ref cp);
                if (!cp.is_a_formula && cp.referenced_spreadsheet == Tag.Null && !cp.is_protected)
                {
                    string text; U.Tabnot.AskCellText(cell, out text);
                    string normalized = NormalizeInlineFont(text);
                    if (normalized != text) U.Tabnot.SetCellText(cell, normalized);
                }
            }
        }
        U.Tabnot.Update(table);
    }

    private static string ExplainException(Exception ex)
    {
        NXException nx = ex as NXException;
        return (nx == null ? "" : "Код NX " + nx.ErrorCode.ToString(CultureInfo.InvariantCulture) + ". ") + ex.ToString();
    }

    private static void AddObjectIssue(string context, Tag tag, string reason)
    {
        List<string> group;
        if (!ObjectWarnings.TryGetValue(context, out group))
            ObjectWarnings.Add(context, group = new List<string>());
        group.Add("tag " + tag.ToString() + ": " + reason);
    }

    private static void AddStyleWarning(string context, Tag tag, Exception ex)
    {
        // Tags and names were captured while the NX objects were still valid.
        if (tag != Tag.Null) AddObjectIssue(context, tag, ExplainException(ex));
        else Warnings.Add(context + ": " + ExplainException(ex));
    }

    private static string WarningText(string headline)
    {
        StringBuilder text = new StringBuilder(Title).AppendLine().AppendLine(headline);
        foreach (string message in Warnings) text.AppendLine().AppendLine(message);
        AppendDeferredDimensions(text);
        if (ObjectWarnings.Count > 0)
        {
            // Some NX journal hosts do not reference System.Collections.dll.
            // Sort the group names once for both the summary and its details.
            List<string> contexts = new List<string>(ObjectWarnings.Keys);
            contexts.Sort(StringComparer.Ordinal);
            text.AppendLine().AppendLine("Замечания по объектам:");
            foreach (string context in contexts)
                text.AppendLine(context + " — " + ObjectWarnings[context].Count.ToString(CultureInfo.InvariantCulture));
            text.AppendLine().AppendLine("Подробности:");
            foreach (string context in contexts)
            {
                text.AppendLine(context);
                foreach (string detail in ObjectWarnings[context]) text.AppendLine(detail);
                text.AppendLine();
            }
        }
        return text.ToString().TrimEnd();
    }

    private static void ShowDrawingMessage(bool error, string headline)
    {
        string text = WarningText(headline);
        try { DraftingSetupDialog.ShowDrawingMessage(U.Ui.GetDefaultParent(), text, error); }
        catch (Exception)
        {
            UI.GetUI().NXMessageBox.Show(Title, error ? NXMessageBox.DialogType.Error : NXMessageBox.DialogType.Warning, text);
        }
    }

    private static List<Tag> CurrentAnnotationTags()
    {
        // Opening a sheet and editing labels can delete/regenerate annotations.
        // Collect AFTER those operations, and keep native tag values only.
        List<Tag> result = new List<Tag>();
        Tag tag = Tag.Null;
        while ((tag = U.Obj.CycleAll(P.Tag, tag)) != Tag.Null)
        {
            if (!IsLiveTag(tag)) continue;
            try
            {
                Annotation a = NXOpen.Utilities.NXObjectManager.Get(tag) as Annotation;
                if (a != null && !(a is TableSection) && !a.IsBlanked && OnSheet(a)) result.Add(tag);
            }
            catch (NXException) { } // Temporary/non-wrapped UF objects are not candidates.
        }
        return result;
    }

    private static void StyleCurrentViewLabels(HashSet<Tag> processed, string sheetName, bool preserve)
    {
        List<Tag> viewTags = new List<Tag>();
        foreach (DraftingView view in Sheet.GetDraftingViews())
        {
            try { viewTags.Add(view.Tag); }
            catch (NXException ex) { AddStyleWarning("Список видов, лист " + sheetName, Tag.Null, ex); }
        }
        foreach (Tag viewTag in viewTags)
        {
            string context = "Подпись вида, лист " + sheetName;
            try
            {
                if (!IsLiveTag(viewTag)) continue;
                DraftingView view = NXOpen.Utilities.NXObjectManager.Get(viewTag) as DraftingView;
                if (view == null) continue;
                context = "Подпись вида " + view.Name + ", лист " + sheetName;
                bool isSection = view is SectionView;
                Tag label;
                U.Draw.AskViewLabel(viewTag, out label);
                if (!IsLiveTag(label)) continue;
                processed.Add(label); // Exclude generated labels from the generic note editor.
                if (preserve) continue;
                DisplayableObject obj = NXOpen.Utilities.NXObjectManager.Get(label) as DisplayableObject;
                if (obj == null || obj.IsBlanked) continue;
                EditViewLabelSettingsBuilder b = P.SettingsManager.CreateDrawingEditViewLabelSettingsBuilder(
                    new DisplayableObject[] { obj });
                try
                {
                    ApplyLetteringStyle(b.AnnotationStyle.LetteringStyle);
                    if (isSection) ApplySectionLabelStyle(b.ViewSectionLabel);
                    else if (view is DetailView) ApplyDetailLetterSizes(b.ViewDetailLabel);
                    else if (view is ProjectedView) ApplyViewLetterSizes(b.ViewProjectedLabel);
                    else ApplyViewLetterSizes(b.ViewLabel);
                    b.Commit();
                }
                finally { b.Destroy(); }

                // A regenerated label can have a new tag. Ask its parent view
                // again; do not dereference obj or view after the commit.
                Tag updatedLabel;
                U.Draw.AskViewLabel(viewTag, out updatedLabel);
                if (!IsLiveTag(updatedLabel))
                    throw new InvalidOperationException("Не найдена подпись вида после обновления.");
                processed.Add(updatedLabel);
                if (isSection)
                {
                    DisplayableObject fresh = NXOpen.Utilities.NXObjectManager.Get(updatedLabel) as DisplayableObject;
                    if (fresh == null) throw new InvalidOperationException("Не удалось перечитать подпись разреза.");
                    EditViewLabelSettingsBuilder check = P.SettingsManager.CreateDrawingEditViewLabelSettingsBuilder(
                        new DisplayableObject[] { fresh });
                    try
                    {
                        if (!SectionLabelStyleMatches(check.ViewSectionLabel))
                            throw new InvalidOperationException("NX не подтвердил формат А-А без префикса SECTION.");
                    }
                    finally { check.Destroy(); }
                    StyledSectionLabels++;
                }
                StyledViewLabels++;
            }
            catch (Exception ex) { AddStyleWarning(context, viewTag, ex); }
        }
    }

    private static Tag WriteAnnotationStyle(Annotation a, DimensionTargets target)
    {
        Tag updatedTag = a.Tag;
        EditSettingsBuilder b = P.SettingsManager.CreateAnnotationEditSettingsBuilder(
            new DisplayableObject[] { a });
        try
        {
            ApplyLetteringStyle(b.AnnotationStyle.LetteringStyle);
            if (target != null) ApplyDimensionAppearance(b.AnnotationStyle, target);
            else ApplyAnnotationLineWidths(b.AnnotationStyle);
            NXObject committed = b.Commit();
            if (committed is Annotation) updatedTag = committed.Tag;
        }
        finally { b.Destroy(); }

        if (!IsLiveTag(updatedTag) || !(NXOpen.Utilities.NXObjectManager.Get(updatedTag) is Annotation))
            throw new InvalidOperationException("Не удалось перечитать аннотацию после оформления.");
        return updatedTag;
    }

    private static List<string> ReadFormattedDimension(Tag updatedTag, DimensionTargets target)
    {
        List<string> differences = CheckExistingDimension(updatedTag, target);
        EditSettingsBuilder check = null;
        try
        {
            check = P.SettingsManager.CreateAnnotationEditSettingsBuilder(new DisplayableObject[] { LiveDimension(updatedTag) });
            if (!DimensionSpacingMatches(check.AnnotationStyle.LetteringStyle))
                differences.Add("NX не подтвердил межбуквенный интервал или отступы префикса и отклонений.");
            if (target.HasDecimalText)
            {
                UnitsStyleBuilder u = check.AnnotationStyle.UnitsStyle;
                Difference(differences, "Десятичный разделитель", u.DecimalPointCharacter, DecimalPointCharacter.Comma);
                Difference(differences, "Показывать ведущий ноль", u.DisplayLeadingDimensionZeros, true);
                Difference(differences, "Показывать завершающие нули", u.DisplayTrailingZeros, false);
            }
            if (target.Chamfer && !ChamferSpacingMatches(check.AnnotationStyle.DimensionStyle))
                Difference(differences, "Интервал у x фаски", check.AnnotationStyle.DimensionStyle.ChamferSpaceFactor, ChamferTextGapFactor);
        }
        catch (Exception ex) { differences.Add("Проверка текста размера: " + ExplainException(ex)); }
        finally { if (check != null) check.Destroy(); }
        return differences;
    }

    private static int ApplyStylesToAllDrawingSheets()
    {
        Tag originalTag = Sheet.Tag;
        List<Tag> sheetTags = new List<Tag>();
        foreach (DrawingSheet current in P.DrawingSheets.ToArray()) sheetTags.Add(current.Tag);
        HashSet<Tag> processed = new HashSet<Tag>();
        HashSet<Tag> tables = new HashSet<Tag>();
        int count = 0;
        StyledSheets = 0; StyledTables = 0; StyledViewLabels = 0;
        StyledDimensions = 0; StyledSectionLabels = 0;
        Exception interrupted = null;
        try
        {
            foreach (Tag sheetTag in sheetTags)
            {
                if (!IsLiveTag(sheetTag)) continue;
                DrawingSheet current = NXOpen.Utilities.NXObjectManager.Get(sheetTag) as DrawingSheet;
                if (current == null) continue;
                string sheetName = current.Name;
                if (current.Units != DrawingSheet.Unit.Millimeters)
                {
                    Warnings.Add("Пропущен немиллиметровый лист: " + sheetName + ".");
                    continue;
                }
                OpenFormatSheet(current);
                Sheet = (DrawingSheet)NXOpen.Utilities.NXObjectManager.Get(sheetTag);
                ApplyFirstAngleProjection(sheetName);
                CheckDrawingLinks("проекция листа «" + sheetName + "»");
                CollectSheetObjects();
                ApplyCurrentViewLineWidths(sheetName);
                bool preserve = PreserveSheetGeometry(Sheet);
                if (!preserve) UpdateCurrentSectionGeometry(sheetName);
                CheckDrawingLinks("геометрия видов и разрезов, лист «" + sheetName + "»");
                preserve = PreserveSheetGeometry(Sheet);
                CollectSheetObjects();
                StyleCurrentViewLabels(processed, sheetName, preserve);
                CheckDrawingLinks("подписи видов, лист «" + sheetName + "»");
                CollectSheetObjects(); // Refresh membership after generated labels change.

                foreach (Tag tag in CurrentAnnotationTags())
                {
                    string context = "Аннотация, лист " + sheetName;
                    try
                    {
                        // In v1.12 even a.Tag in IsLiveTag(a.Tag) could throw:
                        // a was a cached, already invalid managed object.
                        if (!IsLiveTag(tag) || processed.Contains(tag)) continue;
                        Annotation a = NXOpen.Utilities.NXObjectManager.Get(tag) as Annotation;
                        if (a == null || a is TableSection || a.IsBlanked || !OnSheet(a)) continue;
                        // General roughness has an enlarged main symbol (GOST 2.309,
                        // 2.6). Keep its dedicated height on the other sheets.
                        if (a.HasUserAttribute(GeneralRoughnessAttribute, NXObject.AttributeType.String, -1)) continue;
                        context = a.GetType().Name + ", лист " + sheetName;
                        bool isDimension = a is Dimension;
                        if (preserve && !isDimension)
                        {
                            Note loose = a as Note;
                            if (loose == null || !IsSheetLayoutObject(tag) || loose.HasAssociativeOrigin) continue;
                        }
                        if (a is Centerline)
                        {
                            SetNativeThinLine(tag, 66);
                            processed.Add(tag); count++;
                            continue;
                        }
                        if (isDimension && DeferIfRetained((Dimension)a, sheetName))
                        {
                            processed.Add(tag);
                            continue; // No style builder, precision write, tolerance conversion or guessed replacement.
                        }
                        Tag updatedTag = tag;
                        if (isDimension)
                        {
                            DimensionTargets target = new DimensionTargets((Dimension)a);
                            if (!EditDimensionStyle(tag, sheetName, context, preserve,
                                delegate { return WriteAnnotationStyle(a, target); },
                                delegate(Tag id) { return ReadFormattedDimension(id, target); }, out updatedTag))
                            { processed.Add(tag); continue; }
                        }
                        else
                        {
                            updatedTag = WriteAnnotationStyle(a, null);
                            BaseNote note = NXOpen.Utilities.NXObjectManager.Get(updatedTag) as BaseNote;
                            if (note != null) NormalizeNoteFonts(note);
                        }
                        processed.Add(tag); processed.Add(updatedTag);
                        count++;
                    }
                    catch (LocalUndoFailure) { throw; }
                    catch (DimensionLinkFailure) { throw; }
                    catch (Exception ex) { AddStyleWarning(context, tag, ex); }
                }
                foreach (ExistingTable table in ExistingTables())
                {
                    try
                    {
                        if (!IsLiveTag(table.Tag) || tables.Contains(table.Tag)) continue;
                        bool shown = false;
                        foreach (Tag section in table.Sections)
                        {
                            if (!IsLiveTag(section)) continue;
                            DisplayableObject obj = NXOpen.Utilities.NXObjectManager.Get(section) as DisplayableObject;
                            if (obj != null && !obj.IsBlanked) shown = true;
                        }
                        if (!shown) continue;
                        StyleExistingTable(table.Tag);
                        tables.Add(table.Tag); StyledTables++;
                    }
                    catch (Exception ex) { AddStyleWarning("Таблица, лист " + sheetName, table.Tag, ex); }
                }
                if (!preserve)
                {
                    StyleCurrentSectionHatches(sheetName);
                    PositionCurrentSectionLetters(sheetName);
                }
                CheckDrawingLinks("аннотации и таблицы листа «" + sheetName + "»");
                if (sheetTag == TechnicalRequirementsSheet)
                {
                    try { BuildTechnicalRequirements(); }
                    catch (Exception ex)
                    { throw new InvalidOperationException("Технические требования на листе " + sheetName + ": " + ex.Message, ex); }
                }
                CheckDrawingLinks("технические требования листа «" + sheetName + "»");
                StyledSheets++;
            }
        }
        catch (Exception ex) { interrupted = ex; throw; }
        finally
        {
            try
            {
                OpenFormatSheet((DrawingSheet)NXOpen.Utilities.NXObjectManager.Get(originalTag));
                Sheet = (DrawingSheet)NXOpen.Utilities.NXObjectManager.Get(originalTag);
                CollectSheetObjects();
            }
            catch (Exception restore)
            {
                if (interrupted == null) throw;
                Warnings.Add("Возврат на исходный лист: " + ExplainException(restore));
            }
        }
        return count;
    }

    private static void VerifyPartDefaults()
    {
        bool savedSectionBackground = false;
        double savedHatchDistance = Double.NaN;
        NXOpen.Preferences.GeneralViewQualityOption savedViewQuality =
            default(NXOpen.Preferences.GeneralViewQualityOption);
        NXOpen.Drafting.PreferencesBuilder b = P.SettingsManager.CreatePreferencesBuilder();
        try
        {
            LetteringStyleBuilder l = b.AnnotationStyle.LetteringStyle;
            if (l.GeneralTextFont != FontIndex || l.DimensionTextFont != FontIndex ||
                l.AppendedTextFont != FontIndex || l.ToleranceTextFont != FontIndex ||
                Math.Abs(l.GeneralStandardTextCharacterSpaceFactor - CharacterSpacingFactor) > 0.0001 ||
                Math.Abs(l.DimensionStandardTextCharacterSpaceFactor - CharacterSpacingFactor) > 0.0001 ||
                Math.Abs(l.AppendedStandardTextCharacterSpaceFactor - CharacterSpacingFactor) > 0.0001 ||
                Math.Abs(l.ToleranceStandardTextCharacterSpaceFactor - CharacterSpacingFactor) > 0.0001 ||
                Math.Abs(l.DimensionTextSize - MainTextHeight) > 0.001 ||
                Math.Abs(l.TwoLineToleranceTextSize - StackedToleranceHeight) > 0.001 ||
                Math.Abs(l.ToleranceTextSize - MainTextHeight) > 0.001 ||
                !DimensionSpacingMatches(l))
                throw new InvalidOperationException("NX не сохранил настройки новых аннотаций в текущей детали.");
            if (!DimensionArrowStyleMatches(b.AnnotationStyle.LineArrowStyle))
                throw new InvalidOperationException("NX не сохранил настройки стрелок для новых размеров.");
            if (!DimensionPrecisionMatches(b.AnnotationStyle))
                throw new InvalidOperationException("NX не сохранил Decimal Places (Знаков после запятой) = 3 для новых размеров и допусков.");
            if (!ChamferSpacingMatches(b.AnnotationStyle.DimensionStyle))
                throw new InvalidOperationException("NX не сохранил интервалы вокруг x для новых Chamfer Dimension (Размеров фасок).");
            if (!SectionLabelStyleMatches(b.ViewSectionLabel))
                throw new InvalidOperationException("NX не сохранил подпись новых разрезов А-А без SECTION.");
            savedHatchDistance = b.AnnotationStyle.HatchStyle.HatchDistance;
            savedSectionBackground = b.ViewStyle.ViewStyleSection.Background;
            savedViewQuality = b.ViewStyle.ViewStyleGeneral.ViewQuality;

            // A section-style mismatch is reported with actual values. It
            // must not undo already formatted dimensions, labels and tables.
            try
            {
                SectionDefaultsVerified = CheckSectionArrowStyle(b.ViewStyle.ViewSectionLineStyleBuilder,
                    "Настройки новых линий разрезов текущего .prt");
            }
            catch (Exception ex)
            {
                SectionDefaultsVerified = false;

                AddStyleWarning("Проверка настроек новых линий разрезов", Tag.Null, ex);
            }
        }
        finally { b.Destroy(); }
        VerifyNewSectionDefaults(savedSectionBackground, savedViewQuality);
        VerifyHatchDefaults(savedHatchDistance);
        if (P.Preferences.ColorSettingVisualization.MonochromeDisplay)
            throw new InvalidOperationException("NX не отключил Monochrome Display (Монохромное отображение).");
    }

    private static void Line(double x1, double y1, double x2, double y2)
    {
        NXOpen.Line line = P.Curves.CreateLine(new Point3d(x1, y1, 0), new Point3d(x2, y2, 0));
        line.Color = 216;
        line.LineFont = DisplayableObject.ObjectFont.Solid;
        line.LineWidth = new LineProfile(Sheet).ContourObject;
        int dependent; string viewName;
        U.View.AskViewDependentStatus(line.Tag, out dependent, out viewName);
        if (dependent == 0) U.View.ConvertToView(Sheet.View.Tag, line.Tag);
        Mark(line.Tag, "L");
    }

    // GOST R 2.316-2023, 6.2, 6.6, 6.9, 6.11; GOST R 2.105-2019, 5.1.4.
    // Engineering text is an editable template, not a universal GOST prescription.
    private sealed class DrawingExtras
    {
        public bool RequirementsEnabled, RoughnessEnabled, RoughnessExceptions;
        public string RoughnessRa;
        public string[] Requirements;
    }

    private static Tag FindTechnicalRequirementsSheet(Fields fields)
    {
        if (!Extras.RequirementsEnabled) return Tag.Null;
        int count;
        if (Int32.TryParse(fields.SheetCount, out count) && count <= 1) return Sheet.Tag;
        if (fields.SheetNumber == "1") return Sheet.Tag;
        DrawingSheet[] sheets = P.DrawingSheets.ToArray();
        if (sheets.Length == 1) return Sheet.Tag;
        foreach (DrawingSheet candidate in sheets)
        {
            string number = ReadAttribute(candidate, "NX_ESKD_FIELD_8", "");
            if (number.Length == 0)
            {
                DraftingDrawingSheet ds = candidate as DraftingDrawingSheet;
                if (ds == null) continue;
                DraftingDrawingSheetBuilder b = P.DraftingDrawingSheets.CreateDraftingDrawingSheetBuilder(ds);
                try { number = b.Number; } finally { b.Destroy(); }
            }
            if (number.Trim() == "1")
            {
                if (candidate.Units != DrawingSheet.Unit.Millimeters)
                    throw new InvalidOperationException("Первый лист для технических требований должен быть в миллиметрах.");
                return candidate.Tag;
            }
        }
        throw new InvalidOperationException("Для технических требований не найден лист с номером 1. " +
            "Задайте номер первого листа в Sheet (Лист) или укажите один лист в основной надписи, если это отдельный чертёж.");
    }

    private static Note FindRequirementsNote()
    {
        List<Note> owned = new List<Note>(), candidates = new List<Note>();
        foreach (BaseNote item in P.Notes.ToArray())
        {
            Note note = item as Note;
            if (note == null || note.IsBlanked || !OnSheet(note)) continue;
            if (note.HasUserAttribute(TechnicalRequirementsAttribute, NXObject.AttributeType.String, -1))
            { owned.Add(note); continue; }
            if (note.HasAssociativeOrigin || !IsSheetLayoutObject(note.Tag)) continue;
            string value = String.Join("\n", note.GetText());
            bool numbered = System.Text.RegularExpressions.Regex.IsMatch(value, @"(?m)^\s*(?:<[^>]+>)*1[.)]\s+");
            bool requirements = System.Text.RegularExpressions.Regex.IsMatch(value,
                "неуказан|заусен|изготов|выполнить|шероховат|гравиров|технические требования",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (numbered && requirements && note.AnnotationOrigin.Y > 60 && note.AnnotationOrigin.Y < Sheet.Height * 0.65)
                candidates.Add(note);
        }
        if (owned.Count > 1 || (owned.Count == 0 && candidates.Count > 1))
            throw new InvalidOperationException("На первом листе найдено несколько блоков технических требований. " +
                "Объедините их в одну заметку перед запуском, чтобы не потерять пункты.");
        return owned.Count == 1 ? owned[0] : candidates.Count == 1 ? candidates[0] : null;
    }

    private static Note UpdateRequirementsNote(Tag tag, Session.UndoMarkId updateMark)
    {
        // Siemens documents that SimpleDraftingAid edits are not applied until
        // Update.DoUpdate. Reading a text rectangle immediately after SetText
        // returned the previous width in v1.24 (and a zero space-width delta).
        // No display-only regeneration or file write can replace this update.
        int errors = S.UpdateManager.DoUpdate(updateMark);
        if (errors != 0)
            throw new InvalidOperationException("NX сообщил ошибки при обновлении текста технических требований: " +
                errors.ToString(CultureInfo.InvariantCulture) + ".");
        // Updating annotations can invalidate a cached managed handle.
        Note updated = IsLiveTag(tag) ? NXOpen.Utilities.NXObjectManager.Get(tag) as Note : null;
        if (updated == null)
            throw new InvalidOperationException("После обновления NX не найдена заметка технических требований.");
        return updated;
    }

    private static double NoteWidth(ref Note note, string value, Session.UndoMarkId updateMark)
    {
        Tag tag = note.Tag;
        note.SetText(new string[] { value });
        note = UpdateRequirementsNote(tag, updateMark);
        double width, height;
        U.Drf.AskAnnotationTextBox(tag, new double[3], out width, out height);
        if (Double.IsNaN(width) || Double.IsInfinity(width) || width <= 0)
            throw new InvalidOperationException("NX не вернул ширину текста технических требований.");
        return width;
    }

    private static void BuildTechnicalRequirements()
    {
        // One local mark for all TT text updates. The existing visible mark
        // still undoes the whole script; no extra user-visible Undo steps.
        Session.UndoMarkId updateMark = S.SetUndoMark(Session.MarkVisibility.Invisible, "Обновление технических требований");
        try { BuildTechnicalRequirementsCore(updateMark); }
        finally { S.DeleteUndoMark(updateMark, null); }
    }

    private static void BuildTechnicalRequirementsCore(Session.UndoMarkId updateMark)
    {
        Note previous = FindRequirementsNote();
        // The requested template is authoritative for both new and existing TT.
        // Edit the same note so rerunning does not add a second block.
        string[] paragraphs = Extras.Requirements;
        if (paragraphs.Length == 0)
        {
            if (previous != null && ReadAttribute(previous, TechnicalRequirementsAttribute, "preserve") == "template")
                U.Obj.DeleteObject(previous.Tag);
            return;
        }
        // A single native editable note; measurement does not create any files.
        DraftingNoteBuilder builder = P.Annotations.CreateDraftingNoteBuilder(previous);
        Tag noteTag;
        try
        {
            ApplyLetteringStyle(builder.Style.LetteringStyle);
            builder.Style.LetteringStyle.HorizontalTextJustification = TextJustification.Left;
            builder.TextAlignment = DraftingNoteBuilder.TextAlign.Top;
            builder.VerticalText = false;
            builder.Origin.Plane.PlaneMethod = PlaneBuilder.PlaneMethodType.XyPlane;
            builder.Origin.SetInferRelativeToGeometry(false);
            builder.Origin.Anchor = OriginBuilder.AlignmentPosition.TopLeft;
            builder.Origin.OriginPoint = new Point3d(Sheet.Length - 187, 100, 0);
            builder.Text.SetEditorText(new string[] { "НН" });
            NXObject made = builder.Commit();
            noteTag = made != null ? made.Tag : previous != null ? previous.Tag : Tag.Null;
        }
        finally { builder.Destroy(); }
        Note note = IsLiveTag(noteTag) ? NXOpen.Utilities.NXObjectManager.Get(noteTag) as Note : null;
        if (note == null) throw new InvalidOperationException("NX не создал заметку технических требований.");
        using (LetteringPreferences lp = note.GetLetteringPreferences())
        {
            Lettering text = FontLettering(lp.GetGeneralText(), MainTextHeight);
            text.LineSpaceFactor = GeneralLineFactor;
            lp.SetGeneralText(text); lp.Angle = 0; lp.HorizTextJust = TextJustification.Left;
            note.SetLetteringPreferences(lp);
        }
        double plain = NoteWidth(ref note, "НН", updateMark);
        double space = (NoteWidth(ref note, "Н          Н", updateMark) - plain) / 10.0;
        if (!(space > 0.05 && space < 5.0))
            throw new InvalidOperationException("Не удалось измерить абзацный отступ технических требований.");
        int count = (int)Math.Round(15.0 / space);
        if (count * space < 12.5 || count * space > 17.0)
            throw new InvalidOperationException("Абзацный отступ не попадает в диапазон 12,5–17 мм.");
        string indent = new String(' ', count);
        List<string> lines = new List<string>();
        bool needsHeading = false;
        foreach (BaseNote other in P.Notes.ToArray())
            if (other.Tag != noteTag && !other.IsBlanked && OnSheet(other) &&
                String.Join(" ", other.GetText()).IndexOf("Техническая характеристика", StringComparison.OrdinalIgnoreCase) >= 0)
                needsHeading = true;
        if (needsHeading) lines.Add("Технические требования");
        const double columnWidth = 179.0; // 185 mm title block minus 3 mm on each side.
        for (int i = 0; i < paragraphs.Length; i++)
        {
            string line = indent + (i + 1).ToString(CultureInfo.InvariantCulture) + ".";
            string[] words = NormalizeTitleText(paragraphs[i]).Split(new char[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string word in words)
            {
                string proposed = line.Length == 0 ? word : line + " " + word;
                if (NoteWidth(ref note, proposed, updateMark) <= columnWidth) { line = proposed; continue; }
                if (line.Length > 0) lines.Add(line);
                if (NoteWidth(ref note, word, updateMark) > columnWidth)
                    throw new InvalidOperationException("В технических требованиях есть слово шире колонки 179 мм: " + word);
                line = word;
            }
            if (line.Length > 0) lines.Add(line);
        }
        note.SetText(lines.ToArray());
        note = UpdateRequirementsNote(noteTag, updateMark);
        double[] upperLeft = new double[3]; double length, height;
        U.Drf.AskAnnotationTextBox(noteTag, upperLeft, out length, out height);
        if (!(height > 0) || length > columnWidth + 0.1 || height + 80.0 > Sheet.Height - 20.0)
            throw new InvalidOperationException("Технические требования не помещаются над основной надписью. Сократите блок в INI.");
        // Leave 20 mm above the 55 mm title block for spacing/change-table rows.
        Point3d origin = note.AnnotationOrigin;
        note.AnnotationOrigin = new Point3d(origin.X + Sheet.Length - 187.0 - upperLeft[0],
            origin.Y + 80.0 + height - upperLeft[1], origin.Z);
        note = UpdateRequirementsNote(noteTag, updateMark);
        int dependent; string viewName;
        U.View.AskViewDependentStatus(noteTag, out dependent, out viewName);
        if (dependent == 0) U.View.ConvertToView(Sheet.View.Tag, noteTag);
        note.SetUserAttribute(TechnicalRequirementsAttribute, -1, "template", Update.Option.Now);
        note.SetName("ESKD_TECH_REQUIREMENTS");
        note.Unblank();
        // These are document contents, not title-frame objects. Their own
        // attribute protects them during the subsequent template cleanup.
    }

    private static DraftingSurfaceFinish NewRoughness(string value, bool companion)
    {
        DraftingSurfaceFinishBuilder b = P.Annotations.DraftingSurfaceFinishSymbols.CreateDraftingSurfaceFinishBuilder(null);
        Tag tag;
        try
        {
            ApplyLetteringStyle(b.Style.LetteringStyle);
            b.Style.LetteringStyle.GeneralTextSize = companion ? MainTextHeight : 5.0;
            b.Style.SymbolStyle.DraftingSurfaceFinishStandard = SurfaceFinishStandard.Eskd;
            b.Style.SymbolStyle.SurfaceFinishColor = P.Colors.Find(216);
            b.Style.SymbolStyle.SurfaceFinishFont = DisplayableObject.ObjectFont.Solid;
            LineProfile widths = new LineProfile(Sheet);
            b.Style.SymbolStyle.SurfaceFinishWidth = companion ? widths.ThinAnnotation : widths.GeneralRoughness;
            b.Finish = companion ? DraftingSurfaceFinishBuilder.FinishType.Basic : DraftingSurfaceFinishBuilder.FinishType.Modifier;
            b.Parentheses = companion ? BaseSurfaceFinishBuilder.ParenthesesType.Both : BaseSurfaceFinishBuilder.ParenthesesType.None;
            b.A1 = value; b.A2 = ""; b.B = ""; b.C = ""; b.D = ""; b.E = ""; b.F1 = ""; b.F2 = "";
            b.SingleRoughnessValue = true;
            b.Angle = 0; b.InvertSymbol = false; b.InvertText = false;
            b.Leader.Leaders.Clear();
            b.Origin.Plane.PlaneMethod = PlaneBuilder.PlaneMethodType.XyPlane;
            b.Origin.SetInferRelativeToGeometry(false);
            b.Origin.Anchor = OriginBuilder.AlignmentPosition.TopLeft;
            b.Origin.OriginPoint = new Point3d(Sheet.Length - 65, Sheet.Height - 25, 0);
            NXObject created = b.Commit();
            tag = created == null ? Tag.Null : created.Tag;
        }
        finally { b.Destroy(); }
        DraftingSurfaceFinish result = IsLiveTag(tag) ? NXOpen.Utilities.NXObjectManager.Get(tag) as DraftingSurfaceFinish : null;
        if (result == null) throw new InvalidOperationException("NX не создал обозначение общей шероховатости.");
        result.SetUserAttribute(GeneralRoughnessAttribute, -1, companion ? "exceptions" : "Ra", Update.Option.Now);
        Mark(tag, companion ? "R_OTHER_" : "R_MAIN_");
        int dependent; string viewName;
        U.View.AskViewDependentStatus(tag, out dependent, out viewName);
        if (dependent == 0) U.View.ConvertToView(Sheet.View.Tag, tag);
        result.Unblank();
        return result;
    }

    private static double[] RoughnessBounds(DraftingSurfaceFinish symbol)
    {
        // UF_MODL_ask_bounding_box supports wireframe/solid objects, not
        // annotations. Query the native annotation layout rectangle instead.
        double[] upperLeft = new double[3]; double length, height;
        U.Drf.AskAnnotationTextBox(symbol.Tag, upperLeft, out length, out height);
        double[] bounds = new double[] { upperLeft[0], upperLeft[1] - height, upperLeft[2],
            upperLeft[0] + length, upperLeft[1], upperLeft[2] };
        for (int i = 0; i < bounds.Length; i++)
            if (Double.IsNaN(bounds[i]) || Double.IsInfinity(bounds[i]))
                throw new InvalidOperationException("Не удалось измерить обозначение общей шероховатости.");
        if (bounds[3] <= bounds[0] || bounds[4] <= bounds[1])
            throw new InvalidOperationException("NX вернул пустой габарит обозначения шероховатости.");
        return bounds;
    }

    private static void MoveRoughness(DraftingSurfaceFinish symbol, double dx, double dy)
    {
        Point3d origin = symbol.AnnotationOrigin;
        symbol.AnnotationOrigin = new Point3d(origin.X + dx, origin.Y + dy, origin.Z);
    }

    private static void BuildGeneralRoughness()
    {
        if (!Extras.RoughnessEnabled) return;
        // Replace an existing unattached sheet-level general symbol, keeping
        // surface-specific symbols belonging to drawing views untouched.
        foreach (DraftingSurfaceFinish old in P.Annotations.DraftingSurfaceFinishSymbols.ToArray())
        {
            if (old.IsBlanked || !OnSheet(old) || !IsSheetLayoutObject(old.Tag) || old.HasAssociativeOrigin) continue;
            Point3d p = old.AnnotationOrigin;
            if (p.X < Sheet.Length - 90 || p.Y < Sheet.Height - 45) continue;
            DraftingSurfaceFinishBuilder check = P.Annotations.DraftingSurfaceFinishSymbols.CreateDraftingSurfaceFinishBuilder(old);
            bool noLeader;
            try { noLeader = check.Leader.Leaders.Length == 0; } finally { check.Destroy(); }
            if (noLeader) old.Blank();
        }
        DraftingSurfaceFinish main = NewRoughness("Ra " + Extras.RoughnessRa, false);
        double[] a = RoughnessBounds(main);
        DraftingSurfaceFinish companion = null;
        if (Extras.RoughnessExceptions)
        {
            companion = NewRoughness("", true);
            double[] c = RoughnessBounds(companion);
            MoveRoughness(companion, a[3] + 3.0 - c[0], a[1] - c[1]);
        }
        double right = a[3], top = a[4];
        if (companion != null)
        {
            double[] c = RoughnessBounds(companion);
            right = Math.Max(right, c[3]); top = Math.Max(top, c[4]);
        }
        // Figure 12 of GOST 2.309-73: 5-10 mm from the INNER drawing frame.
        double dx = Sheet.Length - 5.0 - 7.5 - right;
        double dy = Sheet.Height - 5.0 - 7.5 - top;
        MoveRoughness(main, dx, dy);
        if (companion != null) MoveRoughness(companion, dx, dy);
        double[] placed = RoughnessBounds(main);
        if (companion != null)
        {
            double[] c = RoughnessBounds(companion);
            placed[3] = Math.Max(placed[3], c[3]); placed[4] = Math.Max(placed[4], c[4]);
        }
        if (Math.Abs(Sheet.Length - 5 - placed[3] - 7.5) > 0.1 ||
            Math.Abs(Sheet.Height - 5 - placed[4] - 7.5) > 0.1)
            throw new InvalidOperationException("NX не подтвердил отступ общей шероховатости от рамки 7,5 мм.");
    }

    private static void BuildFrame()
    {
        double right = Sheet.Length - 5.0, top = Sheet.Height - 5.0;
        Line(20, 5, right, 5); Line(right, 5, right, top);
        Line(right, top, 20, top); Line(20, top, 20, 5);
    }

    private static int[] Cfw(bool thick)
    {
        // Use the same native table line settings as the approved v1.25.
        // This applies to the title block, duplicate designation and side tables.
        return new int[] { 216, 1, thick ? 1 : 3 };
    }

    private sealed class Table
    {
        public Tag Tag;
        public Tag[] Rows;
        public Tag[] Columns;
        public double Width;
        public double Height;
    }

    private static Table NewTable(double x, double top, double[] widths, double[] heights)
    {
        UFTabnot.SectionPrefs sp;
        U.Tabnot.AskDefaultSectionPrefs(out sp);
        sp.attach_point = UFTabnot.AttachPoint.AttachPointTopLeft;
        sp.header_location = UFTabnot.HeaderLocation.HeaderLocationNone;
        sp.max_height = 1000.0;
        sp.use_double_width_border = false;
        Tag tag; U.Tabnot.Create(ref sp, new double[] { x, top, 0 }, out tag);
        Mark(tag, "T");
        CreatedTables.Add(tag);

        int nr, nc; U.Tabnot.AskNmRows(tag, out nr); U.Tabnot.AskNmColumns(tag, out nc);
        for (int r = nr - 1; r >= heights.Length; r--)
        { Tag row; U.Tabnot.AskNthRow(tag, r, out row); U.Tabnot.RemoveRow(row); U.Obj.DeleteObject(row); }
        for (int c = nc - 1; c >= widths.Length; c--)
        { Tag col; U.Tabnot.AskNthColumn(tag, c, out col); U.Tabnot.RemoveColumn(col); U.Obj.DeleteObject(col); }
        for (int r = nr; r < heights.Length; r++)
        { Tag row; U.Tabnot.CreateRow(heights[r], out row); U.Tabnot.AddRow(tag, row, UFConstants.UF_TABNOT_APPEND); }
        for (int c = nc; c < widths.Length; c++)
        { Tag col; U.Tabnot.CreateColumn(widths[c], out col); U.Tabnot.AddColumn(tag, col, UFConstants.UF_TABNOT_APPEND); }

        Table table = new Table(); table.Tag = tag;
        table.Rows = new Tag[heights.Length]; table.Columns = new Tag[widths.Length];
        Tag section; U.Tabnot.AskNthSection(tag, 0, out section);
        CreatedFormatObjects.Add(section);
        for (int c = 0; c < widths.Length; c++)
        {
            U.Tabnot.AskNthColumn(tag, c, out table.Columns[c]);
            U.Tabnot.SetColumnWidth(table.Columns[c], widths[c]);
            U.Tabnot.SetColumnHeadCfw(table.Columns[c], section, Cfw(true));
            table.Width += widths[c];
        }
        for (int r = 0; r < heights.Length; r++)
        {
            U.Tabnot.AskNthRow(tag, r, out table.Rows[r]);
            U.Tabnot.SetRowHeight(table.Rows[r], heights[r]);
            U.Tabnot.SetRowHeadCfw(table.Rows[r], Cfw(true));
            table.Height += heights[r];
            for (int c = 0; c < widths.Length; c++)
            {
                Tag cell = Cell(table, r, c);
                UFTabnot.CellPrefs cp; U.Tabnot.AskCellPrefs(cell, out cp);
                cp.format = UFTabnot.Format.FormatText;
                cp.text_font = FontIndex; cp.text_height = 2.5;
                cp.text_aspect_ratio = 1.0; cp.text_slant = 0.0;
                cp.is_italic = false; cp.is_vertical = false; cp.text_angle = 0.0;
                cp.text_density = 3; cp.text_color = 216;
                cp.char_space_factor = CharacterSpacingFactor; cp.line_space_factor = GeneralLineFactor;
                cp.horiz_just = UFTabnot.Just.JustCenter; cp.vert_just = UFTabnot.Just.JustMiddle;
                cp.is_hidden = false; cp.is_a_formula = false; cp.is_protected = false;
                cp.prefix = ""; cp.suffix = ""; cp.formula_suffix = "";
                cp.referenced_spreadsheet = Tag.Null;
                SetCellFit(ref cp);
                cp.bottom_line_cfw = Cfw(r == heights.Length - 1);
                cp.right_line_cfw = Cfw(c == widths.Length - 1);
                U.Tabnot.SetCellPrefs(cell, ref cp);
            }
        }
        return table;
    }

    // Native UF_TABNOT_fit_method_max is 8. Do not use the erroneous zero
    // exposed by some generated UFConstants assemblies for this array size.
    private const int TableFitMethodCapacity = 8;

    private static bool IsAllowedTableFitMethod(UFTabnot.FitMethod method)
    {
        // Siemens TableCellStyleBuilder lists actual methods as 1..8.
        // UF FitMethodNone (0) is only unused-array padding, never active.
        int value = (int)method;
        return value >= (int)UFTabnot.FitMethod.FitMethodOverwriteBorder &&
            value <= (int)UFTabnot.FitMethod.FitMethodTruncate &&
            method != UFTabnot.FitMethod.FitMethodRemoveSpaces;
    }

    private static void NormalizeTableFitMethods(ref UFTabnot.CellPrefs cp)
    {
        // Only the first nm_fit_methods entries are active. Do not activate
        // stale entries from the unused tail or leave None holes in that prefix.
        UFTabnot.FitMethod[] source = cp.fit_methods;
        int count = source == null ? 0 : Math.Min(Math.Max(cp.nm_fit_methods, 0),
            Math.Min(source.Length, TableFitMethodCapacity));
        List<UFTabnot.FitMethod> kept = new List<UFTabnot.FitMethod>();
        for (int i = 0; i < count; i++)
            if (IsAllowedTableFitMethod(source[i]) && !kept.Contains(source[i]))
                kept.Add(source[i]);
        if (kept.Count == 0)
        {
            SetCellFit(ref cp);
            return;
        }
        // Allocate a new array: copied CellPrefs structs may share the original.
        cp.fit_methods = new UFTabnot.FitMethod[TableFitMethodCapacity];
        kept.CopyTo(cp.fit_methods);
        cp.nm_fit_methods = kept.Count;
    }

    private static void SetCellFit(ref UFTabnot.CellPrefs cp)
    {
        cp.fit_methods = new UFTabnot.FitMethod[TableFitMethodCapacity];
        cp.fit_methods[0] = UFTabnot.FitMethod.FitMethodWrap;
        cp.fit_methods[1] = UFTabnot.FitMethod.FitMethodAutoSizeText;
        cp.nm_fit_methods = 2;
        // Keep this order: wrap first, then reduce text if NX's own cell
        // layout still does not fit. Never resize rows/columns, truncate text
        // or remove spaces. None occurs only in the inactive array tail.
    }

    private static void VerifyDefaultTableFitMethods()
    {
        UFTabnot.CellPrefs saved;
        U.Tabnot.AskDefaultCellPrefs(out saved);
        bool valid = saved.fit_methods != null &&
            saved.fit_methods.Length == TableFitMethodCapacity &&
            saved.nm_fit_methods >= 1 && saved.nm_fit_methods <= TableFitMethodCapacity;
        if (valid)
            for (int i = 0; i < saved.nm_fit_methods; i++)
                if (!IsAllowedTableFitMethod(saved.fit_methods[i])) { valid = false; break; }
        if (!valid)
            throw new InvalidOperationException("NX не сохранил допустимые способы подгонки текста новых таблиц.");
    }

    private static bool IsOverflowHashText(string text)
    {
        int count = 0;
        foreach (char ch in text ?? "")
        {
            if (Char.IsWhiteSpace(ch)) continue;
            if (ch != '#') return false;
            count++;
        }
        return count >= 3;
    }

    private static void AuditCreatedTableText()
    {
        // Check the final evaluated cell text after the sheet refresh, not
        // merely the stored input or the bounds of the separate measuring note.
        foreach (Tag table in CreatedTables)
        {
            U.Tabnot.Update(table);
            int rows, columns;
            U.Tabnot.AskNmRows(table, out rows); U.Tabnot.AskNmColumns(table, out columns);
            for (int r = 0; r < rows; r++)
            {
                Tag row; U.Tabnot.AskNthRow(table, r, out row);
                for (int c = 0; c < columns; c++)
                {
                    Tag column, cell;
                    U.Tabnot.AskNthColumn(table, c, out column);
                    U.Tabnot.AskCellAtRowCol(row, column, out cell);
                    string source; U.Tabnot.AskCellText(cell, out source);
                    int expectedLines;
                    if (ExpectedCellLineCounts.TryGetValue(cell, out expectedLines) &&
                        (source ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').Length < expectedLines)
                        throw new InvalidOperationException("NX не сохранил переносы строк в графе основной надписи.");
                    if (String.IsNullOrWhiteSpace(source)) continue;
                    UFTabnot.CellPrefs cp; U.Tabnot.AskCellPrefs(cell, out cp);
                    if (cp.fit_methods == null || cp.fit_methods.Length < 2 || cp.nm_fit_methods != 2 ||
                        cp.fit_methods[0] != UFTabnot.FitMethod.FitMethodWrap ||
                        cp.fit_methods[1] != UFTabnot.FitMethod.FitMethodAutoSizeText)
                        throw new InvalidOperationException("NX не сохранил перенос и уменьшение текста ячейки: «" + source + "».");
                    string evaluated; U.Tabnot.AskEvaluatedCellText(cell, out evaluated);
                    if (IsOverflowHashText(evaluated) && !IsOverflowHashText(source))
                        throw new InvalidOperationException("NX не смог разместить текст в графе после переноса и уменьшения: «" +
                            source + "». Сократите эту запись в меню.");
                }
            }
        }
    }

    private static double TableLinePitch(double height)
    {
        // Rounded minimum pitches from GOST 2.304-81 table 1.
        return height <= 2.5 ? 4.0 : height <= 3.5 ? 5.5 : height <= 5.0 ? 8.0 :
            height <= 7.0 ? 11.0 : height <= 10.0 ? 16.0 : height <= 14.0 ? 22.0 :
            height <= 20.0 ? 31.0 : Math.Ceiling(height * 22.0 / 14.0);
    }

    private static double TableTextWidth(string text, double height, double lineFactor)
    {
        return MeasureCalibrationText(TableTextProbe, new string[] { text }, height,
            CharacterSpacingFactor, lineFactor, TableTextMark)[0];
    }

    private static string[] WrapTableText(string text, double width, double height, double lineFactor)
    {
        List<string> lines = new List<string>();
        foreach (string paragraph in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string line = "";
            foreach (string word in paragraph.Split(new char[] { ' ', '\t', '\u00a0', '\u202f' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string proposed = line.Length == 0 ? word : line + " " + word;
                if (TableTextWidth(proposed, height, lineFactor) <= width + 0.01)
                { line = proposed; continue; }
                if (line.Length > 0) { lines.Add(line); line = ""; }
                string remaining = word;
                while (TableTextWidth(remaining, height, lineFactor) > width + 0.01)
                {
                    int length = TableWordBreak(remaining, width, height, lineFactor);
                    // A single wide glyph or an NX control token is left
                    // intact for the next font size/native fitting pass.
                    if (length <= 0 || length >= remaining.Length) break;
                    lines.Add(remaining.Substring(0, length));
                    remaining = remaining.Substring(length);
                }
                line = remaining;
            }
            // Preserve explicit paragraph breaks, including intentional blank lines.
            lines.Add(line);
        }
        return lines.ToArray();
    }

    private static int TableWordBreak(string word, double width, double height, double lineFactor)
    {
        // Do not cut NX embedded annotation codes or split Unicode text elements.
        if (word.IndexOf('<') >= 0 && word.IndexOf('>') >= 0) return 0;
        int[] starts = StringInfo.ParseCombiningCharacters(word);
        int low = 1, high = starts.Length, best = 0;
        while (low <= high)
        {
            int count = low + (high - low) / 2;
            int end = count == starts.Length ? word.Length : starts[count];
            if (TableTextWidth(word.Substring(0, end), height, lineFactor) <= width + 0.01)
            { best = end; low = count + 1; }
            else high = count - 1;
        }
        // Prefer an existing separator near the end of the fitting prefix.
        // Never add a hyphen or discard punctuation from the designation.
        for (int i = starts.Length - 1; i >= 0; i--)
        {
            int end = i + 1 < starts.Length ? starts[i + 1] : word.Length;
            if (end > best) continue;
            if (end < best / 2) break;
            char ch = word[starts[i]];
            if (ch == '-' || ch == '.' || ch == '/' || ch == '_' ||
                Char.GetUnicodeCategory(ch) == UnicodeCategory.DashPunctuation)
                return end;
        }
        return best;
    }

    private static Tag Cell(Table t, int r, int c)
    { Tag cell; U.Tabnot.AskCellAtRowCol(t.Rows[r], t.Columns[c], out cell); return cell; }

    private static void Merge(Table t, int r1, int c1, int r2, int c2, string text, double height, double angle)
    {
        Tag first = Cell(t, r1, c1);
        if (r1 != r2 || c1 != c2) U.Tabnot.MergeCells(first, Cell(t, r2, c2));
        UFTabnot.CellPrefs cp; U.Tabnot.AskCellPrefs(first, out cp);
        double width = 0, cellHeight = 0, value;
        for (int c = c1; c <= c2; c++) { U.Tabnot.AskColumnWidth(t.Columns[c], out value); width += value; }
        for (int r = r1; r <= r2; r++) { U.Tabnot.AskRowHeight(t.Rows[r], out value); cellHeight += value; }
        if (Math.Abs(Math.Sin(angle * Math.PI / 180.0)) > 0.5)
        { double swap = width; width = cellHeight; cellHeight = swap; }
        string fitted = FitTableText(NormalizeTitleText(text), height, width - 2.0, cellHeight - 2.0, out height);
        cp.text_height = height; cp.text_angle = angle * Math.PI / 180.0;
        cp.line_space_factor = LineFactorForHeight(height);
        SetCellFit(ref cp);
        U.Tabnot.SetCellPrefs(first, ref cp);
        U.Tabnot.SetCellText(first, fitted);
        // Store actual LF-separated text, not just an instruction to NX's
        // alternative fit methods, which can otherwise select a single tiny line.
        if (fitted.IndexOf('\n') >= 0) ExpectedCellLineCounts[first] = fitted.Split('\n').Length;
    }

    private static Tag TableTextProbe = Tag.Null;
    private static Session.UndoMarkId TableTextMark;

    private static void BeginTableTextMeasurement()
    {
        TableTextProbe = Tag.Null;
        TableTextMark = S.SetUndoMark(Session.MarkVisibility.Invisible, "Размещение текста основной надписи");
        try { U.Drf.CreateNote(1, new string[] { "Н" }, new double[] { 25, 25, 0 }, 0, out TableTextProbe); }
        catch { S.DeleteUndoMark(TableTextMark, null); throw; }
    }

    private static void EndTableTextMeasurement()
    {
        try { if (TableTextProbe != Tag.Null && IsLiveTag(TableTextProbe)) U.Obj.DeleteObject(TableTextProbe); }
        finally { TableTextProbe = Tag.Null; S.DeleteUndoMark(TableTextMark, null); }
    }

    private static double LineFactorForHeight(double height)
    {
        if (Math.Abs(LinePitchSlopeRatio) < 0.00001) return GeneralLineFactor;
        return Math.Max(0.0, (TableLinePitch(height) / height - LinePitchBaseRatio) / LinePitchSlopeRatio);
    }

    private static string FitTableText(string text, double requestedHeight, double width,
        double availableHeight, out double height)
    {
        height = requestedHeight;
        if (String.IsNullOrWhiteSpace(text)) return "";
        // Try wrapping at each standard size before selecting a smaller one.
        // The real native cell also has Wrap -> AutoSizeText as a final guard:
        // measuring a separate NX note alone did not prevent hash overflow.
        double[] sizes = new double[] { 7.0, 5.0, 3.5, 2.5 };
        string smallestWrapped = text;
        foreach (double candidate in sizes)
        {
            if (candidate > requestedHeight + 0.001) continue;
            double lineFactor = LineFactorForHeight(candidate);
            string[] lines = WrapTableText(text, width, candidate, lineFactor);
            smallestWrapped = String.Join("\n", lines);
            double[] measured = MeasureCalibrationText(TableTextProbe, lines, candidate,
                CharacterSpacingFactor, lineFactor, TableTextMark);
            // Include the full line pitch even when the note's ink bounds
            // understate the height needed by a multiline table cell.
            double blockHeight = Math.Max(measured[1], candidate + (lines.Length - 1) * TableLinePitch(candidate));
            if (measured[0] <= width + 0.01 && blockHeight <= availableHeight + 0.01)
            { height = candidate; return smallestWrapped; }
        }
        // Preserve every character for exceptional text that cannot fit at
        // 2.5 mm. Let NX reduce it instead of producing ######## or truncating.
        // Report the concrete readability/standard-size exception once at end.
        height = Math.Min(requestedHeight, 2.5);
        Warnings.Add("Длинный текст не помещается в графе шрифтом 2,5 мм после переноса: «" + text +
            "». Включено дополнительное уменьшение шрифта NX. Чтобы сохранить размер не менее 2,5 мм, сократите запись.");
        return smallestWrapped;
    }

    private static void HeavyEdge(Table t, int r, int c, bool right, bool bottom)
    {
        Tag cell = Cell(t, r, c); UFTabnot.CellPrefs cp; U.Tabnot.AskCellPrefs(cell, out cp);
        if (right) cp.right_line_cfw = Cfw(true);
        if (bottom) cp.bottom_line_cfw = Cfw(true);
        U.Tabnot.SetCellPrefs(cell, ref cp);
    }

    private static void CheckSize(Table table, double width, double height)
    {
        double w = 0, h = 0, value;
        foreach (Tag col in table.Columns) { U.Tabnot.AskColumnWidth(col, out value); w += value; }
        foreach (Tag row in table.Rows) { U.Tabnot.AskRowHeight(row, out value); h += value; }
        if (Math.Abs(w - width) > 0.001 || Math.Abs(h - height) > 0.001)
            throw new InvalidOperationException("NX изменил размеры таблицы. Ожидалось " + width + " x " + height + " мм.");
    }

    private static void BuildTitleTable(Fields f)
    {
        // Restore the approved v1.25 grid, without a separate version cell.
        // X boundaries: 0,7,17,40,55,65,135,140,145,150,155,167,185.
        // Eleven rows, 5 mm each, indexed downwards from the top.
        Table t = NewTable(Sheet.Length - 190.0, 60.0,
            new double[] { 7, 10, 23, 15, 10, 70, 5, 5, 5, 5, 12, 18 },
            new double[] { 5, 5, 5, 5, 5, 5, 5, 5, 5, 5, 5 });
        for (int r = 0; r < 11; r++) HeavyEdge(t, r, 4, true, false);
        for (int r = 3; r < 11; r++) HeavyEdge(t, r, 5, true, false);
        for (int c = 5; c < 12; c++) { HeavyEdge(t, 2, c, false, true); HeavyEdge(t, 7, c, false, true); }
        for (int c = 6; c < 12; c++) { HeavyEdge(t, 3, c, false, true); HeavyEdge(t, 6, c, false, true); }
        for (int r = 3; r < 7; r++) { HeavyEdge(t, r, 8, true, false); HeavyEdge(t, r, 10, true, false); }
        HeavyEdge(t, 7, 9, true, false);

        Merge(t, 0, 5, 2, 11, f.Designation, 5, 0);
        Merge(t, 3, 5, 7, 5, f.Name, 5, 0);
        Merge(t, 8, 5, 10, 5, MaterialCellText(f.Material), 3.5, 0);
        Merge(t, 3, 6, 3, 8, "Лит.", 2.5, 0);
        Merge(t, 3, 9, 3, 10, "Масса", 2.5, 0);
        Merge(t, 3, 11, 3, 11, "Масштаб", 2.5, 0);
        for (int i = 0; i < 3; i++)
            Merge(t, 4, 6 + i, 6, 6 + i, i < f.Letter.Length ? f.Letter[i].ToString() : "", 3.5, 0);
        Merge(t, 4, 9, 6, 10, f.Mass, 3.5, 0);
        double n, d; Sheet.GetScale(out n, out d);
        string scale = n.ToString("0.###", CultureInfo.GetCultureInfo("ru-RU")) + ":" + d.ToString("0.###", CultureInfo.GetCultureInfo("ru-RU"));
        Merge(t, 4, 11, 6, 11, scale, 3.5, 0);
        Merge(t, 7, 6, 7, 9, "Лист " + f.SheetNumber, 2.5, 0);
        Merge(t, 7, 10, 7, 11, "Листов " + f.SheetCount, 2.5, 0);
        Merge(t, 8, 6, 10, 11, f.Company, 3.5, 0);
        string[] revisionHeaders = new string[] { "Изм.", "Лист", "№ докум.", "Подп.", "Дата" };
        for (int c = 0; c < 5; c++) Merge(t, 4, c, 4, c, revisionHeaders[c], 2.5, 0);
        string[] roles = new string[] { "Разраб.", "Пров.", "Т. контр.", "", "Н. контр.", "Утв." };
        for (int r = 5; r < 11; r++) Merge(t, r, 0, r, 1, roles[r - 5], 2.5, 0);
        Merge(t, 5, 2, 5, 2, f.Developer, 2.5, 0);
        Merge(t, 6, 2, 6, 2, f.Checker, 2.5, 0);
        Merge(t, 7, 2, 7, 2, f.TechnicalControl, 2.5, 0);
        Merge(t, 9, 2, 9, 2, f.NormControl, 2.5, 0);
        Merge(t, 10, 2, 10, 2, f.Approver, 2.5, 0);
        U.Tabnot.Update(t.Tag);
        CheckSize(t, 185, 55);
        AddFormatDesignation();
    }

    private static void AddFormatDesignation()
    {
        double shorter = Math.Min(Sheet.Length, Sheet.Height), longer = Math.Max(Sheet.Length, Sheet.Height);
        string format = BasicSheetFormat(Sheet.Length, Sheet.Height);
        if (format.Length == 0)
        {
            Warnings.Add("Лист имеет нестандартные для основного ряда размеры " + shorter + " × " + longer +
                " мм. Уточните обозначение дополнительного формата по ГОСТ 2.301 и заполните графу «Формат».");
        }
        Tag tag;
        U.Drf.CreateNote(1, new string[] { "Формат " + format }, new double[] { Sheet.Length - 45, 4, 0 }, 0, out tag);
        Mark(tag, "FORMAT_");
        MeasureCalibrationText(tag, new string[] { "Формат " + format }, 2.5,
            CharacterSpacingFactor, LineFactorForHeight(2.5), TableTextMark);
        double[] upperLeft = new double[3]; double width, height;
        U.Drf.AskAnnotationTextBox(tag, upperLeft, out width, out height);
        Note note = (Note)NXOpen.Utilities.NXObjectManager.Get(tag);
        Point3d origin = note.AnnotationOrigin;
        note.AnnotationOrigin = new Point3d(origin.X + Sheet.Length - 7 - upperLeft[0] - width,
            origin.Y + 4.0 - upperLeft[1], origin.Z);
        int dependent; string viewName;
        U.View.AskViewDependentStatus(tag, out dependent, out viewName);
        if (dependent == 0) U.View.ConvertToView(Sheet.View.Tag, tag);
        note.Unblank();
    }

    private static void BuildAuxiliaryTables(Fields f)
    {
        // Restore the horizontal 70 x 14 upper frame requested by the user,
        // independently of the sheet format and its initial/final orientation.
        // The duplicate designation remains upside down, as in the earlier layout.
        Table reverse = NewTable(20, Sheet.Height - 5, new double[] { 70.0 }, new double[] { 14.0 });
        Merge(reverse, 0, 0, 0, 0, f.Designation, 5, 180);
        U.Tabnot.Update(reverse.Tag); CheckSize(reverse, 70, 14);

        Table bottom = NewTable(8, 150, new double[] { 5, 7 }, new double[] { 35, 25, 25, 35, 25 });
        string[] labels = new string[] { "Подп. и дата", "Инв. № дубл.", "Взам. инв. №", "Подп. и дата", "Инв. № подл." };
        for (int r = 0; r < 5; r++)
        {
            Merge(bottom, r, 0, r, 0, labels[r], 2.5, 90);
            HeavyEdge(bottom, r, 0, false, true); HeavyEdge(bottom, r, 1, false, true);
        }
        U.Tabnot.Update(bottom.Tag); CheckSize(bottom, 12, 145);

        if (Sheet.Height - 5.0 - 120.0 >= 155.0)
        {
            // A4 portrait and all previously supported standard sheet sizes.
            // Keep both 60-mm fields and a gap above the lower 145-mm panel.
            Table upper = NewTable(8, Sheet.Height - 5, new double[] { 5, 7 }, new double[] { 60, 60 });
            Merge(upper, 0, 0, 0, 0, "Перв. примен.", 2.5, 90);
            Merge(upper, 1, 0, 1, 0, "Справ. №", 2.5, 90);
            HeavyEdge(upper, 0, 0, false, true); HeavyEdge(upper, 0, 1, false, true);
            U.Tabnot.Update(upper.Tag); CheckSize(upper, 12, 120);
        }
        else
        {
            // User-selected landscape A4 is a custom layout, not GOST A4.
            // The two side panels cannot both fit its 200-mm inner height.
            // Transpose the upper panel into the top strip, preserving its
            // 60-mm fields and 5/7-mm label/value bands. The designation at
            // x=20..90 remains separate; the lower left panel is unchanged.
            Table upper = NewTable(100, Sheet.Height - 5, new double[] { 60, 60 }, new double[] { 5, 7 });
            Merge(upper, 0, 0, 0, 0, "Перв. примен.", 2.5, 0);
            Merge(upper, 0, 1, 0, 1, "Справ. №", 2.5, 0);
            HeavyEdge(upper, 0, 0, true, false); HeavyEdge(upper, 1, 0, true, false);
            U.Tabnot.Update(upper.Tag); CheckSize(upper, 120, 12);
        }
    }

    private static string NormalizeTitleText(string value)
    {
        // The supplied log contains Cyrillic "и" followed by U+0306 in the
        // part name. The GOST font has precomposed "й", not that separate mark.
        // Canonical composition also handles "е" + U+0308 as "ё". Form C
        // preserves engineering symbols, punctuation, spacing and line breaks.
        return (value ?? "").Normalize(NormalizationForm.FormC);
    }

    private static string MaterialCellText(string value)
    {
        string text = NormalizeTitleText(value).Replace("\r\n", "\n").Replace('\r', '\n');
        if (text.IndexOf('\n') >= 0) return text; // Honor user-entered paragraphs.
        // Keep the grade readable on its own line. The general measured
        // wrapper then splits the standard/long tokens across further lines
        // and only reduces the font if the complete block exceeds the cell.
        // This is display text only: the material field and INI stay unchanged.
        System.Text.RegularExpressions.Regex standard = new System.Text.RegularExpressions.Regex(
            @"(?<=\S)[ \t\u00a0\u202f]+(?=(?:ГОСТ|GOST|ОСТ|ТУ)\b)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return standard.Replace(text, "\n", 1);
    }

    private static string ReadAttribute(NXObject obj, string key, string fallback)
    {
        return obj.HasUserAttribute(key, NXObject.AttributeType.String, -1)
            ? obj.GetStringUserAttribute(key, -1) : fallback;
    }

    private sealed class Fields
    {
        public string Designation, Name, Material, Company, Developer, Checker, Mass, Letter, SheetNumber, SheetCount;
        public string TechnicalControl, NormControl, Approver, Version; // Retain the v1.26-v1.29 attribute; no visible version cell.
        public string[] Values()
        {
            return new string[] { Designation, Name, Material, Company, Developer, Checker, Mass, Letter,
                SheetNumber, SheetCount, TechnicalControl, NormControl, Approver, Version };
        }
        public static Fields From(string[] v)
        {
            // Normalize values read from existing attributes, part names,
            // INI defaults and input dialogs; do not rename the physical file.
            v = (string[])v.Clone();
            for (int i = 0; i < v.Length; i++) v[i] = NormalizeTitleText(v[i]);
            // The first ten indices remain compatible with v1.4 sheet attributes.
            Fields f = new Fields(); f.Designation = v[0]; f.Name = v[1]; f.Material = v[2]; f.Company = v[3];
            f.Developer = v[4]; f.Checker = v[5]; f.Mass = v[6]; f.Letter = v[7]; f.SheetNumber = v[8]; f.SheetCount = v[9];
            f.TechnicalControl = v[10]; f.NormControl = v[11]; f.Approver = v[12]; f.Version = v.Length > 13 ? v[13] : "1"; return f;
        }
    }

    private static Fields ReadFields()
    {
        string fileName = Path.GetFileName(P.FullPath);
        if (String.IsNullOrWhiteSpace(fileName)) fileName = P.Name;
        string designation, name;
        SplitDrawingFileName(fileName, out designation, out name);
        string number = "";
        DraftingDrawingSheet draftingSheet = Sheet as DraftingDrawingSheet;
        if (draftingSheet == null)
            throw new InvalidOperationException("Текущий лист не является листом Drafting (Черчение).");
        DraftingDrawingSheetBuilder b = P.DraftingDrawingSheets.CreateDraftingDrawingSheetBuilder(draftingSheet);
        try { number = b.Number; } finally { b.Destroy(); }
        string[] defaults = new string[] { designation, name, "", "", "", "", "", "", number,
            P.DrawingSheets.ToArray().Length.ToString(CultureInfo.InvariantCulture), "", "", "", "1" };
        // Slots 0 and 1 always come from the current filename, even after Save As
        // or an earlier manual edit of the title block. Keep other saved fields.
        for (int i = 2; i < defaults.Length; i++) defaults[i] = ReadAttribute(Sheet, "NX_ESKD_FIELD_" + i, defaults[i]);
        return Fields.From(defaults);
    }

    private static void SplitDrawingFileName(string fileName, out string designation, out string name)
    {
        string stem = NormalizeTitleText(fileName).Trim();
        // Strip only the NX part extension: dots inside a designation are data.
        // P.Name may already have no extension, including for a new unsaved part.
        if (stem.EndsWith(".prt", StringComparison.OrdinalIgnoreCase))
            stem = stem.Substring(0, stem.Length - 4).TrimEnd();
        designation = "";
        name = stem;
        int end = 0;
        while (end < stem.Length && !Char.IsWhiteSpace(stem[end])) end++;
        string candidate = stem.Substring(0, end);
        if (!IsDesignationToken(candidate)) return;
        designation = candidate;
        name = stem.Substring(end).Trim();
    }

    private static bool IsDesignationToken(string value)
    {
        if (String.IsNullOrEmpty(value) || !Char.IsLetterOrDigit(value[0]) ||
            !Char.IsLetterOrDigit(value[value.Length - 1])) return false;
        bool hasDigit = false, hasLetter = false, hasSeparator = false;
        foreach (char c in value)
        {
            if (Char.IsDigit(c)) { hasDigit = true; continue; }
            if (Char.IsLetter(c)) { hasLetter = true; continue; }
            if (c == '.' || c == '_' || Char.GetUnicodeCategory(c) == UnicodeCategory.DashPunctuation)
            { hasSeparator = true; continue; }
            return false;
        }
        // Numeric or separated codes: 20027, TXF-20027, НЛС-ПФ-4723.03,
        // АБВГ.123456.001. Ordinary words (including Втулка2) remain a name.
        // This is filename recognition, not validation of an ESKD designation.
        return hasDigit && (hasSeparator || !hasLetter);
    }

    private static void SaveFields(Fields f)
    {
        string[] values = f.Values();
        for (int i = 0; i < values.Length; i++) Sheet.SetUserAttribute("NX_ESKD_FIELD_" + i, -1, values[i], Update.Option.Now);
    }

    private static class DraftingSetupDialog
    {
        private const int ApplyId = 1, CancelId = 2;
        private const int LandscapeId = 20, PortraitId = 21, MaterialButtonId = 30, IniButtonId = 31, StatusId = 90;
        private const int EditBase = 101, LabelBase = 201, MaxTextLength = 1024;
        private const int RequirementsEnabledId = 401, RequirementsHintId = 402, RequirementsEditId = 403;
        private const int RoughnessEnabledId = 411, RaLabelId = 412, RaEditId = 413, ExceptionsId = 414;
        private const int MaxRequirementsLength = 24000, MaxRaLength = 64;
        private const short DialogWidth = 740, DialogHeight = 390;

        private sealed class FieldSpec
        {
            public readonly int ValueIndex;
            public readonly string Label;
            public readonly bool Required, Inline;
            public readonly short X, Y, Width;
            public FieldSpec(int index, string label, bool required, short x, short y, short width, bool inline)
            { ValueIndex = index; Label = label; Required = required; X = x; Y = y; Width = width; Inline = inline; }
        }

        private static readonly FieldSpec[] Inputs = new FieldSpec[] {
            new FieldSpec(0, "Обозначение", true, 108, 70, 254, true),
            new FieldSpec(1, "Наименование", true, 108, 94, 254, true),
            new FieldSpec(2, "Материал", false, 108, 118, 137, true),
            new FieldSpec(6, "Масса, кг", false, 12, 162, 80, false),
            new FieldSpec(8, "Номер листа", false, 102, 162, 80, false),
            new FieldSpec(9, "Листов всего", true, 192, 162, 80, false),
            new FieldSpec(7, "Литера", false, 282, 162, 80, false),
            new FieldSpec(3, "Организация", false, 108, 193, 254, true),
            new FieldSpec(4, "Разработал", false, 108, 217, 254, true),
            new FieldSpec(5, "Проверил", false, 108, 241, 254, true),
            new FieldSpec(10, "Тех. контроль", false, 108, 265, 254, true),
            new FieldSpec(11, "Нормоконтроль", false, 108, 289, 254, true),
            new FieldSpec(12, "Утвердил", false, 108, 313, 254, true)
        };

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr DialogProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr DialogBoxIndirectParamW(IntPtr instance, IntPtr template,
            IntPtr parent, DialogProcedure procedure, IntPtr parameter);
        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EndDialog(IntPtr window, IntPtr result);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr GetDlgItem(IntPtr window, int id);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern int GetDlgCtrlID(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetDlgItemTextW(IntPtr window, int id, string text);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint GetDlgItemTextW(IntPtr window, int id, StringBuilder text, int capacity);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr SetFocus(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr SendMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool CheckRadioButton(IntPtr window, int first, int last, int selected);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern uint IsDlgButtonChecked(IntPtr window, int id);
        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool InvalidateRect(IntPtr window, IntPtr rectangle, [MarshalAs(UnmanagedType.Bool)] bool erase);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr GetSysColorBrush(int index);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern uint SetTextColor(IntPtr hdc, uint color);
        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern int SetBkMode(IntPtr hdc, int mode);

        public static bool Show(IntPtr parent, Fields initial, DrawingExtras initialExtras, Fields iniSeed,
            double width, double height, out Fields acceptedFields, out DrawingExtras acceptedExtras, out bool acceptedPortrait)
        {
            acceptedFields = initial; acceptedExtras = initialExtras; acceptedPortrait = height > width;
            if (parent == IntPtr.Zero) throw new InvalidOperationException("Не удалось получить главное окно NX.");
            string[] values = initial.Values();
            foreach (FieldSpec input in Inputs)
                if ((values[input.ValueIndex] ?? "").Length > MaxTextLength)
                    throw new InvalidOperationException("Поле «" + input.Label + "» содержит более 1024 символов.");
            bool selectedPortrait = height > width, showValidation = false, statusError = false, loading = false;
            DrawingExtras selectedExtras = initialExtras;
            HashSet<int> errorLabels = new HashSet<int>();
            byte[] template = BuildTemplate(width, height);
            Exception callbackError = null;
            DialogProcedure callback = delegate(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
            {
                try
                {
                    if (message == 0x0110) // WM_INITDIALOG
                    {
                        loading = true;
                        try
                        {
                            for (int i = 0; i < Inputs.Length; i++)
                                SendMessageW(GetDlgItem(window, EditBase + i), 0x00C5, new IntPtr(MaxTextLength), IntPtr.Zero);
                            SendMessageW(GetDlgItem(window, RequirementsEditId), 0x00C5, new IntPtr(MaxRequirementsLength), IntPtr.Zero);
                            SendMessageW(GetDlgItem(window, RaEditId), 0x00C5, new IntPtr(MaxRaLength), IntPtr.Zero);
                            WriteInputs(window, values, selectedExtras);
                        }
                        finally { loading = false; }
                        CheckRadioButton(window, LandscapeId, PortraitId, selectedPortrait ? PortraitId : LandscapeId);
                        FocusControl(window, EditBase);
                        return IntPtr.Zero;
                    }
                    if (message == 0x0138) // WM_CTLCOLORSTATIC
                    {
                        int id = GetDlgCtrlID(lParam);
                        if (errorLabels.Contains(id) || (id == StatusId && statusError))
                        {
                            SetTextColor(wParam, 0x002222B8u); // COLORREF: dark red.
                            SetBkMode(wParam, 1);
                            return GetSysColorBrush(15); // Borrowed COLOR_3DFACE brush.
                        }
                    }
                    if (message == 0x0010) // WM_CLOSE
                    { EndDialog(window, new IntPtr(CancelId)); return new IntPtr(1); }
                    if (message == 0x0111) // WM_COMMAND
                    {
                        int id = (int)(wParam.ToInt64() & 0xFFFF);
                        int notification = (int)((wParam.ToInt64() >> 16) & 0xFFFF);
                        if (id == CancelId && notification == 0)
                        { EndDialog(window, new IntPtr(CancelId)); return new IntPtr(1); }
                        bool editChanged = notification == 0x0300 &&
                            ((id >= EditBase && id < EditBase + Inputs.Length) || id == RequirementsEditId || id == RaEditId);
                        bool checkChanged = notification == 0 &&
                            (id == RequirementsEnabledId || id == RoughnessEnabledId || id == ExceptionsId);
                        if (!loading && showValidation && (editChanged || checkChanged))
                        {
                            ReadInputs(window, values);
                            DrawingExtras ignored; string error;
                            statusError = UpdateValidation(window, values, errorLabels, out ignored, out error) >= 0;
                            SetDlgItemTextW(window, StatusId, statusError ? error : "Параметры заполнены. Можно применить.");
                            InvalidateRect(window, IntPtr.Zero, true);
                            return new IntPtr(1);
                        }
                        if (notification == 0 && id == MaterialButtonId)
                        {
                            // The owned picker leaves all other controls and orientation intact.
                            ReadInputs(window, values);
                            string chosen;
                            int response = MaterialPicker.Show(window, values[2], out chosen);
                            if (response == 5)
                            {
                                values[2] = NormalizeTitleText(chosen ?? "").Trim();
                                SetDlgItemTextW(window, EditBase + 2, values[2]);
                            }
                            FocusControl(window, EditBase + 2);
                            return new IntPtr(1);
                        }
                        if (notification == 0 && id == IniButtonId)
                        {
                            // Read-only baseline reload. LastUsed must never mask this button.
                            // Stage all values before changing any control, so a bad INI loses no input.
                            try
                            {
                                if (!File.Exists(SettingsPath))
                                    throw new InvalidOperationException("INI ещё не создан. Он появится после успешного оформления.");
                                ReadInputs(window, values);
                                Fields reloaded = Fields.From(values);
                                IniSettings baseline = IniSettings.Load(SettingsPath, iniSeed);
                                baseline.ApplyTo(reloaded, false);
                                DrawingExtras reloadedExtras = baseline.ReadDrawingExtras();
                                loading = true;
                                try { WriteInputs(window, reloaded.Values(), reloadedExtras); }
                                finally { loading = false; }
                                values = reloaded.Values();
                                string error = ""; DrawingExtras ignored;
                                errorLabels.Clear();
                                statusError = showValidation && UpdateValidation(window, values, errorLabels, out ignored, out error) >= 0;
                                SetDlgItemTextW(window, StatusId, statusError ? error : "Загружены базовые значения INI.\r\nДля оформления нажмите «Применить».");
                            }
                            catch (Exception ex)
                            {
                                statusError = true;
                                // Keep the error inside the same menu; no cascade of message boxes.
                                SetDlgItemTextW(window, StatusId, ShortIniError(ex));
                            }
                            InvalidateRect(window, IntPtr.Zero, true);
                            return new IntPtr(1);
                        }
                        if (notification == 0 && id == ApplyId)
                        {
                            ReadInputs(window, values);
                            showValidation = true;
                            string error;
                            int invalid = UpdateValidation(window, values, errorLabels, out selectedExtras, out error);
                            statusError = invalid >= 0;
                            if (statusError)
                            {
                                SetDlgItemTextW(window, StatusId, error);
                                InvalidateRect(window, IntPtr.Zero, true);
                                FocusControl(window, invalid);
                                return new IntPtr(1);
                            }
                            selectedPortrait = IsDlgButtonChecked(window, PortraitId) == 1;
                            EndDialog(window, new IntPtr(ApplyId));
                            return new IntPtr(1);
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Managed exceptions must not cross the native callback boundary.
                    callbackError = ex; EndDialog(window, new IntPtr(CancelId)); return new IntPtr(1);
                }
                return IntPtr.Zero;
            };
            IntPtr memory = Marshal.AllocHGlobal(template.Length);
            try
            {
                Marshal.Copy(template, 0, memory, template.Length);
                IntPtr response = DialogBoxIndirectParamW(IntPtr.Zero, memory, parent, callback, IntPtr.Zero);
                int nativeError = Marshal.GetLastWin32Error();
                if (callbackError != null)
                    throw new InvalidOperationException("Ошибка окна настройки чертежа: " + callbackError.Message, callbackError);
                long code = response.ToInt64();
                if (code == CancelId) return false;
                if (code != ApplyId)
                    throw new InvalidOperationException("Не удалось открыть настройки чертежа. Код Windows: " + nativeError + ".");
                acceptedFields = Fields.From(values); acceptedExtras = selectedExtras; acceptedPortrait = selectedPortrait;
                return true;
            }
            finally { GC.KeepAlive(callback); Marshal.FreeHGlobal(memory); }
        }

        private static string ShortIniError(Exception ex)
        {
            // The full path is already known to the user; show the actionable inner cause.
            string message = (ex.InnerException ?? ex).Message.Replace('\r', ' ').Replace('\n', ' ');
            if (message.Length > 150) message = message.Substring(0, 147) + "...";
            return "INI: " + message;
        }

        private static void WriteInputs(IntPtr window, string[] values, DrawingExtras extras)
        {
            for (int i = 0; i < Inputs.Length; i++)
                if (!SetDlgItemTextW(window, EditBase + i, values[Inputs[i].ValueIndex] ?? ""))
                    throw new InvalidOperationException("Не удалось заполнить поле «" + Inputs[i].Label + "».");
            SetDlgItemTextW(window, RequirementsEditId, FormatRequirements(extras.Requirements));
            SetDlgItemTextW(window, RaEditId, extras.RoughnessRa ?? "6,3");
            SendMessageW(GetDlgItem(window, RequirementsEnabledId), 0x00F1, new IntPtr(extras.RequirementsEnabled ? 1 : 0), IntPtr.Zero);
            SendMessageW(GetDlgItem(window, RoughnessEnabledId), 0x00F1, new IntPtr(extras.RoughnessEnabled ? 1 : 0), IntPtr.Zero);
            SendMessageW(GetDlgItem(window, ExceptionsId), 0x00F1, new IntPtr(extras.RoughnessExceptions ? 1 : 0), IntPtr.Zero);
        }

        private static string ReadText(IntPtr window, int id, int limit)
        {
            StringBuilder text = new StringBuilder(limit + 1);
            GetDlgItemTextW(window, id, text, text.Capacity);
            return NormalizeTitleText(text.ToString()).Trim();
        }

        private static void ReadInputs(IntPtr window, string[] values)
        {
            for (int i = 0; i < Inputs.Length; i++)
                values[Inputs[i].ValueIndex] = ReadText(window, EditBase + i, MaxTextLength);
        }

        private static string FormatRequirements(string[] requirements)
        {
            List<string> lines = new List<string>();
            foreach (string text in requirements ?? new string[0])
                lines.Add((lines.Count + 1).ToString(CultureInfo.InvariantCulture) + ". " + text);
            return String.Join("\r\n", lines.ToArray());
        }

        private static bool ParseRequirements(string text, out string[] requirements, out string error)
        {
            List<string> items = new List<string>();
            error = "";
            foreach (string line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string item = line.Trim();
                // Remove a displayed list number only when followed by whitespace.
                // A requirement starting with a decimal such as 0.3 must stay intact.
                item = System.Text.RegularExpressions.Regex.Replace(item, @"^\d+[.)]\s+", "").Trim();
                if (item.Length == 0) continue;
                if (item.Length > MaxTextLength) { error = "Тех. требования: в одном пункте не более 1024 символов."; break; }
                items.Add(item);
                if (items.Count > 20) { error = "Тех. требования: допускается не более 20 пунктов."; break; }
            }
            requirements = items.ToArray();
            return error.Length == 0;
        }

        private static int UpdateValidation(IntPtr window, string[] values, HashSet<int> errorLabels,
            out DrawingExtras extras, out string message)
        {
            errorLabels.Clear();
            int first = -1; message = "";
            for (int i = 0; i < Inputs.Length; i++)
            {
                FieldSpec input = Inputs[i]; string value = values[input.ValueIndex] ?? "";
                string error = input.Required && String.IsNullOrWhiteSpace(value) ? "Заполните поле «" + input.Label + "»." : "";
                if (input.ValueIndex == 7 && value.Length > 3) error = "Литера: допускается не более трёх символов.";
                if (error.Length == 0) continue;
                errorLabels.Add(LabelBase + i);
                if (first < 0) { first = EditBase + i; message = error; }
            }
            extras = new DrawingExtras();
            extras.RequirementsEnabled = IsDlgButtonChecked(window, RequirementsEnabledId) == 1;
            extras.RoughnessEnabled = IsDlgButtonChecked(window, RoughnessEnabledId) == 1;
            extras.RoughnessExceptions = IsDlgButtonChecked(window, ExceptionsId) == 1;
            string requirementsError;
            if (!ParseRequirements(ReadText(window, RequirementsEditId, MaxRequirementsLength), out extras.Requirements, out requirementsError))
            {
                errorLabels.Add(RequirementsHintId);
                if (first < 0) { first = RequirementsEditId; message = requirementsError; }
            }
            if (extras.RequirementsEnabled && extras.Requirements.Length == 0)
            {
                errorLabels.Add(RequirementsHintId);
                if (first < 0) { first = RequirementsEditId; message = "Введите тех. требования или снимите флажок их добавления."; }
            }
            if (!IniSettings.TryNormalizeRa(ReadText(window, RaEditId, MaxRaLength), out extras.RoughnessRa))
            {
                errorLabels.Add(RaLabelId);
                if (first < 0) { first = RaEditId; message = "Ra: введите положительное число, например 6,3."; }
            }
            return first;
        }

        private static void FocusControl(IntPtr window, int id)
        {
            IntPtr edit = GetDlgItem(window, id);
            SetFocus(edit);
            SendMessageW(edit, 0x00B1, IntPtr.Zero, new IntPtr(-1)); // EM_SETSEL
        }

        // Reuse the dialog's native Unicode controls; no Forms, files or clipboard
        // changes on open. The existing warning/error window is the only result UI.
        public static void ShowDrawingMessage(IntPtr parent, string message, bool error)
        {
            const int body = 501, copy = 502;
            string full = message.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
            byte[] template;
            using (MemoryStream stream = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(stream, Encoding.Unicode))
            {
                writer.Write(0x80C808C0u); writer.Write(0u); writer.Write((ushort)3);
                writer.Write((short)0); writer.Write((short)0); writer.Write((short)440); writer.Write((short)238);
                writer.Write((ushort)0); writer.Write((ushort)0); WriteString(writer, Title + (error ? " — Ошибка" : " — Замечания"));
                writer.Write((ushort)9); WriteString(writer, "Segoe UI"); ushort count = 0;
                AddControl(writer, ref count, 0x50A10844u, 8, 8, 424, 192, body, 0x0081, ""); // read-only multiline with scroll
                AddControl(writer, ref count, 0x50010000u, 202, 209, 120, 20, copy, 0x0080, "Копировать всё");
                AddControl(writer, ref count, 0x50010001u, 330, 209, 102, 20, 1, 0x0080, "Закрыть");
                writer.Flush(); template = stream.ToArray();
            }
            Exception problem = null;
            DialogProcedure callback = delegate(IntPtr window, uint msg, IntPtr wParam, IntPtr lParam)
            {
                try
                {
                    if (msg == 0x0110)
                    {
                        IntPtr edit = GetDlgItem(window, body);
                        SendMessageW(edit, 0x00C5, new IntPtr(full.Length + 1), IntPtr.Zero); // EM_SETLIMITTEXT
                        if (!SetDlgItemTextW(window, body, full) || SendMessageW(edit, 0x000E, IntPtr.Zero, IntPtr.Zero).ToInt64() != full.Length)
                            throw new InvalidOperationException("Не удалось отобразить полный текст замечаний.");
                        SetFocus(GetDlgItem(window, 1)); return IntPtr.Zero;
                    }
                    int id = (int)(wParam.ToInt64() & 0xffff);
                    if (msg == 0x0010 || (msg == 0x0111 && (id == 1 || id == 2)))
                    { EndDialog(window, new IntPtr(1)); return new IntPtr(1); }
                    if (msg == 0x0111 && id == copy)
                    {
                        IntPtr edit = GetDlgItem(window, body);
                        SendMessageW(edit, 0x00B1, IntPtr.Zero, new IntPtr(-1)); // EM_SETSEL: entire text, including off-screen lines
                        SendMessageW(edit, 0x0301, IntPtr.Zero, IntPtr.Zero); // WM_COPY
                        return new IntPtr(1);
                    }
                }
                catch (Exception ex) { problem = ex; EndDialog(window, new IntPtr(2)); return new IntPtr(1); }
                return IntPtr.Zero;
            };
            IntPtr memory = Marshal.AllocHGlobal(template.Length);
            try
            {
                Marshal.Copy(template, 0, memory, template.Length);
                IntPtr outcome = DialogBoxIndirectParamW(IntPtr.Zero, memory, parent, callback, IntPtr.Zero);
                if (problem != null) throw problem;
                if (outcome.ToInt64() != 1) throw new InvalidOperationException("Не удалось открыть окно замечаний.");
            }
            finally { GC.KeepAlive(callback); Marshal.FreeHGlobal(memory); }
        }

        private static byte[] BuildTemplate(double width, double height)
        {
            string shortSide = Math.Min(width, height).ToString("0.###", CultureInfo.InvariantCulture);
            string longSide = Math.Max(width, height).ToString("0.###", CultureInfo.InvariantCulture);
            string format = BasicSheetFormat(width, height);
            string orientationLabel = format == "А4"
                ? "Ориентация — ширина × высота. А4 по ЕСКД: вертикальный"
                : "Ориентация — ширина × высота";
            using (MemoryStream stream = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(stream, Encoding.Unicode))
            {
                writer.Write(0x80C808C0u); // Unicode modal dialog, centered, with a system font.
                writer.Write(0u);
                long countPosition = stream.Position;
                writer.Write((ushort)0);
                writer.Write((short)0); writer.Write((short)0);
                writer.Write(DialogWidth); writer.Write(DialogHeight);
                writer.Write((ushort)0); writer.Write((ushort)0);
                WriteString(writer, Title + " — Настройки");
                writer.Write((ushort)9); WriteString(writer, "Segoe UI");
                ushort controls = 0;
                AddControl(writer, ref controls, 0x50000080u, 12, 8, 716, 14, 80, 0x0082,
                    (format.Length > 0 ? format + " — " : "") + "Данные листа, основной надписи и технические требования");
                AddControl(writer, ref controls, 0x50000007u, 12, 26, 716, 37, 81, 0x0080, orientationLabel);
                AddControl(writer, ref controls, 0x50030009u, 24, 41, 330, 18, LandscapeId, 0x0080,
                    "Горизонтальный — " + longSide + " × " + shortSide + " мм");
                AddControl(writer, ref controls, 0x50010009u, 384, 41, 330, 18, PortraitId, 0x0080,
                    "Вертикальный — " + shortSide + " × " + longSide + " мм");
                for (int i = 0; i < Inputs.Length; i++)
                {
                    FieldSpec input = Inputs[i];
                    short labelX = input.Inline ? (short)12 : input.X;
                    short labelY = (short)(input.Inline ? input.Y + 2 : input.Y - 17);
                    short labelWidth = input.Inline ? (short)90 : input.Width;
                    AddControl(writer, ref controls, 0x50000080u, labelX, labelY, labelWidth, 14,
                        LabelBase + i, 0x0082, input.Label + (input.Required ? " *" : ""));
                    AddControl(writer, ref controls, 0x50810080u | (i == 0 ? 0x00020000u : 0u),
                        input.X, input.Y, input.Width, 18, EditBase + i, 0x0081, "");
                    if (i == 2)
                        AddControl(writer, ref controls, 0x50010000u, 251, 117, 111, 20,
                            MaterialButtonId, 0x0080, "Выбрать материал...");
                }
                AddControl(writer, ref controls, 0x50010003u, 380, 70, 348, 18, RequirementsEnabledId, 0x0080,
                    "Добавлять технические требования");
                AddControl(writer, ref controls, 0x50000080u, 380, 94, 348, 22, RequirementsHintId, 0x0082,
                    "Каждый пункт — с новой строки.\r\nНумерация добавляется автоматически.");
                // ES_MULTILINE | ES_AUTOVSCROLL | ES_WANTRETURN, WS_VSCROLL.
                // No ES_AUTOHSCROLL: soft wrapping; Enter inserts a real new paragraph.
                AddControl(writer, ref controls, 0x50A11044u, 380, 118, 348, 139, RequirementsEditId, 0x0081, "");
                AddControl(writer, ref controls, 0x50000080u, 380, 263, 348, 12, 404, 0x0082,
                    "При каждом запуске — исходные 3 пункта.");
                AddControl(writer, ref controls, 0x50000007u, 380, 279, 348, 54, 410, 0x0080, "Общая шероховатость");
                AddControl(writer, ref controls, 0x50010003u, 392, 291, 318, 16, RoughnessEnabledId, 0x0080,
                    "Добавлять в правом верхнем углу");
                AddControl(writer, ref controls, 0x50000080u, 392, 315, 30, 14, RaLabelId, 0x0082, "Ra, мкм");
                AddControl(writer, ref controls, 0x50810080u, 428, 311, 74, 18, RaEditId, 0x0081, "");
                AddControl(writer, ref controls, 0x50010003u, 513, 311, 203, 18, ExceptionsId, 0x0080, "Знак в скобках");
                AddControl(writer, ref controls, 0x50010000u, 12, 350, 230, 24, IniButtonId, 0x0080,
                    "Взять из настроек файла .ini");
                AddControl(writer, ref controls, 0x50000080u, 252, 344, 272, 39, StatusId, 0x0082,
                    "* Обязательные поля.\r\n«Применить» — оформить и запомнить ввод.");
                AddControl(writer, ref controls, 0x50010001u, 536, 350, 92, 24, ApplyId, 0x0080, "Применить");
                AddControl(writer, ref controls, 0x50010000u, 636, 350, 92, 24, CancelId, 0x0080, "Отмена");
                writer.Flush();
                long end = stream.Position; stream.Position = countPosition;
                writer.Write(controls); writer.Flush(); stream.Position = end;
                return stream.ToArray();
            }
        }

        private static void AddControl(BinaryWriter writer, ref ushort count, uint style,
            short x, short y, short width, short height, int id, ushort classId, string text)
        {
            while ((writer.BaseStream.Position & 3) != 0) writer.Write((byte)0);
            writer.Write(style); writer.Write(0u);
            writer.Write(x); writer.Write(y); writer.Write(width); writer.Write(height);
            writer.Write((ushort)id); writer.Write((ushort)0xFFFF); writer.Write(classId);
            WriteString(writer, text); writer.Write((ushort)0); count++;
        }

        private static void WriteString(BinaryWriter writer, string text)
        { writer.Write(Encoding.Unicode.GetBytes(text ?? "")); writer.Write((ushort)0); }
    }

    private static string GetSettingsPath()
    {
        // A journal is compiled into a temporary DLL; Assembly.Location is NOT
        // the directory of the user's .cs file. NX provides the original path.
        string journal = S.ExecutingJournal;
        if (String.IsNullOrEmpty(journal) || !Path.IsPathRooted(journal))
            throw new InvalidOperationException("NX не сообщил полный путь к скрипту. Запустите файл .cs через " +
                "Tools (Инструменты) > Journal (Журнал) > Play (Воспроизвести).");
        return Path.Combine(Path.GetDirectoryName(journal), SettingsFileName);
    }

    private sealed class IniSettings
    {
        private const int MaxIniBytes = 262144;
        private const string RequirementsTemplateMarker = "; NX_ESKD_TECH_REQUIREMENTS_TEMPLATE=H12_3_ITEMS_V1";
        private static readonly string[] RequirementsTemplate = new string[] {
            "* Размер для справок",
            "Неуказанные предельные отклонения размеров: H12, h12, ±IT12/2",
            "Острые кромки притупить"
        };
        // Same indices as Fields.Values(); the legacy hidden Version attribute is not editable.
        private static readonly string[] LastFieldNames = new string[] {
            "Designation", "Name", "Material", "Company", "Developer", "Checker", "Mass", "Letter",
            "SheetNumber", "SheetCount", "TechnicalControl", "NormControl", "Approver"
        };
        private readonly Dictionary<string, string> entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly string[] AllowedKeys = new string[] {
            "TitleBlock.Company", "TitleBlock.Developer", "TitleBlock.Checker", "TitleBlock.TechnicalControl",
            "TitleBlock.NormControl", "TitleBlock.Approver", "TitleBlock.Letter", "Defaults.Material",
            "TechnicalRequirements.Enabled", "SurfaceRoughness.Enabled", "SurfaceRoughness.Ra", "SurfaceRoughness.Exceptions",
            "LastUsed.RequirementsEnabled", "LastUsed.RoughnessEnabled", "LastUsed.RoughnessRa", "LastUsed.RoughnessExceptions" };

        public static string[] InitialRequirements()
        { return (string[])RequirementsTemplate.Clone(); }

        public static IniSettings Load(string path, Fields previous)
        {
            try
            {
                bool exists = File.Exists(path);
                if (exists && new FileInfo(path).Length > MaxIniBytes)
                    throw new InvalidOperationException("Файл настроек больше 256 КБ. Проверьте, что выбран правильный INI.");
                // Loading and reloading are always read-only. An absent INI is previewed in memory.
                string content = exists ? new UTF8Encoding(false, true).GetString(File.ReadAllBytes(path)) : Template(previous);
                if (content.Length > 0 && content[0] == '\uFEFF') content = content.Substring(1);
                IniSettings settings = Parse(SplitLines(content));
                settings.AddDrawingDefaults();
                if (settings.Get("TitleBlock.Letter").Length > 3)
                    throw new InvalidOperationException("Параметр Letter (Литера) должен содержать не более трёх символов.");
                settings.ReadDrawingExtras();
                return settings;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Не удалось прочитать настройки:\n" + path +
                    "\n" + ex.Message + "\nСохраните INI в кодировке UTF-8.", ex);
            }
        }

        private static string[] SplitLines(string content)
        { return content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'); }

        private static IniSettings Parse(string[] lines)
        {
            IniSettings settings = new IniSettings();
            string section = "";
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line.Length == 0 || line.StartsWith(";") || line.StartsWith("#")) continue;
                if (line.StartsWith("["))
                {
                    if (!line.EndsWith("]")) throw IniError(i, "Не закрыта секция в квадратных скобках.");
                    section = line.Substring(1, line.Length - 2).Trim();
                    if (!String.Equals(section, "TitleBlock", StringComparison.OrdinalIgnoreCase) &&
                        !String.Equals(section, "Defaults", StringComparison.OrdinalIgnoreCase) &&
                        !String.Equals(section, "TechnicalRequirements", StringComparison.OrdinalIgnoreCase) &&
                        !String.Equals(section, "SurfaceRoughness", StringComparison.OrdinalIgnoreCase) &&
                        !String.Equals(section, "LastUsed", StringComparison.OrdinalIgnoreCase))
                        throw IniError(i, "Неизвестная секция: " + section + ".");
                    continue;
                }
                int separator = line.IndexOf('=');
                if (separator <= 0 || section.Length == 0)
                    throw IniError(i, "Нужна строка Параметр=Значение внутри секции.");
                string key = section + "." + line.Substring(0, separator).Trim();
                bool known = false;
                foreach (string allowed in AllowedKeys)
                    if (String.Equals(key, allowed, StringComparison.OrdinalIgnoreCase)) { known = true; break; }
                if (!known && section.Equals("LastUsed", StringComparison.OrdinalIgnoreCase))
                    foreach (string name in LastFieldNames)
                        if (key.Equals("LastUsed." + name, StringComparison.OrdinalIgnoreCase)) { known = true; break; }
                if (!known && key.StartsWith("TechnicalRequirements.Item", StringComparison.OrdinalIgnoreCase))
                {
                    int item;
                    known = Int32.TryParse(key.Substring("TechnicalRequirements.Item".Length), out item) && item >= 1 && item <= 20 &&
                        key.Equals("TechnicalRequirements.Item" + item.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
                }
                if (!known) throw IniError(i, "Неизвестный параметр: " + key + ".");
                if (settings.entries.ContainsKey(key)) throw IniError(i, "Параметр указан дважды: " + key + ".");
                // Quotes, semicolons, backslashes and '=' inside a value are literal data.
                // Comments must be on separate lines.
                string value = line.Substring(separator + 1).Trim();
                if (value.Length > 1024) throw IniError(i, "Значение длиннее 1024 символов.");
                settings.entries.Add(key, value);
            }
            return settings;
        }

        private static InvalidOperationException IniError(int index, string message)
        { return new InvalidOperationException("Строка INI " + (index + 1).ToString(CultureInfo.InvariantCulture) + ": " + message); }

        private string Get(string key)
        { string value; return entries.TryGetValue(key, out value) ? value : ""; }

        private void AddDefault(string key, string value)
        { if (!entries.ContainsKey(key)) entries.Add(key, value); }

        private void AddDrawingDefaults()
        {
            // Fill older INI versions in memory only. Never rewrite their baseline sections.
            AddDefault("TechnicalRequirements.Enabled", "1");
            AddDefault("SurfaceRoughness.Enabled", "1");
            AddDefault("SurfaceRoughness.Ra", "6.3");
            AddDefault("SurfaceRoughness.Exceptions", "1");
            bool hasItems = false;
            for (int i = 1; i <= 20; i++)
                if (entries.ContainsKey("TechnicalRequirements.Item" + i.ToString(CultureInfo.InvariantCulture)))
                { hasItems = true; break; }
            // An explicitly shortened or blank baseline list must not grow new items on reload.
            if (!hasItems)
                for (int i = 0; i < RequirementsTemplate.Length; i++)
                    AddDefault("TechnicalRequirements.Item" + (i + 1).ToString(CultureInfo.InvariantCulture), RequirementsTemplate[i]);
        }

        private bool BooleanValue(string key)
        {
            string value = Get(key);
            if (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
            if (value == "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
            throw new InvalidOperationException("В INI параметр " + key + " должен быть 1 или 0.");
        }

        public static bool TryNormalizeRa(string text, out string normalized)
        {
            normalized = "";
            double ra;
            if (!Double.TryParse((text ?? "").Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out ra) || !(ra > 0) || Double.IsInfinity(ra)) return false;
            normalized = ra.ToString("0.############", CultureInfo.InvariantCulture).Replace('.', ',');
            return normalized != "0";
        }

        public DrawingExtras ReadDrawingExtras()
        {
            DrawingExtras value = new DrawingExtras();
            value.RequirementsEnabled = BooleanValue("TechnicalRequirements.Enabled");
            value.RoughnessEnabled = BooleanValue("SurfaceRoughness.Enabled");
            value.RoughnessExceptions = BooleanValue("SurfaceRoughness.Exceptions");
            if (!TryNormalizeRa(Get("SurfaceRoughness.Ra"), out value.RoughnessRa))
                throw new InvalidOperationException("В INI параметр SurfaceRoughness.Ra должен быть положительным числом, например 6.3.");
            List<string> requirements = new List<string>();
            for (int i = 1; i <= 20; i++)
            {
                string text = NormalizeTitleText(Get("TechnicalRequirements.Item" + i.ToString(CultureInfo.InvariantCulture))).Trim();
                if (text.Length > 0) requirements.Add(text);
            }
            value.Requirements = requirements.ToArray();
            return value;
        }

        public void ApplyTo(Fields fields, bool hasSavedMaterial)
        {
            // This method applies only baseline sections, including intentionally blank values.
            fields.Company = Get("TitleBlock.Company");
            fields.Developer = Get("TitleBlock.Developer");
            fields.Checker = Get("TitleBlock.Checker");
            fields.TechnicalControl = Get("TitleBlock.TechnicalControl");
            fields.NormControl = Get("TitleBlock.NormControl");
            fields.Approver = Get("TitleBlock.Approver");
            fields.Letter = Get("TitleBlock.Letter");
            if (!hasSavedMaterial) fields.Material = Get("Defaults.Material");
        }

        public Fields ApplyLastUsed(Fields fields, DrawingExtras extras)
        {
            string[] values = fields.Values();
            // Legacy Designation/Name keys remain accepted when parsing older INI
            // files, but cannot replace the values read from this part's filename.
            for (int i = 2; i < LastFieldNames.Length; i++)
            {
                string saved;
                if (entries.TryGetValue("LastUsed." + LastFieldNames[i], out saved)) values[i] = saved;
            }
            if (entries.ContainsKey("LastUsed.RequirementsEnabled")) extras.RequirementsEnabled = BooleanValue("LastUsed.RequirementsEnabled");
            if (entries.ContainsKey("LastUsed.RoughnessEnabled")) extras.RoughnessEnabled = BooleanValue("LastUsed.RoughnessEnabled");
            if (entries.ContainsKey("LastUsed.RoughnessExceptions")) extras.RoughnessExceptions = BooleanValue("LastUsed.RoughnessExceptions");
            if (entries.ContainsKey("LastUsed.RoughnessRa") && !TryNormalizeRa(Get("LastUsed.RoughnessRa"), out extras.RoughnessRa))
                throw new InvalidOperationException("В INI параметр LastUsed.RoughnessRa должен быть положительным числом, например 6.3.");
            // No saved TT text or orientation: startup restores the agreed text and actual sheet orientation.
            return Fields.From(values);
        }

        private static string SingleLine(string text)
        { return (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim(); }

        private static string WithoutLastUsed(string content)
        {
            StringBuilder retained = new StringBuilder();
            bool skip = false;
            // Preserve the exact baseline characters and line endings, including comments.
            foreach (System.Text.RegularExpressions.Match match in
                System.Text.RegularExpressions.Regex.Matches(content, @"[^\r\n]*(?:\r\n|\r|\n|$)"))
            {
                string original = match.Value;
                if (original.Length == 0) continue;
                string line = original.Trim();
                if (line.StartsWith("[") && line.EndsWith("]"))
                    skip = line.Substring(1, line.Length - 2).Trim().Equals("LastUsed", StringComparison.OrdinalIgnoreCase);
                if (!skip) retained.Append(original);
            }
            return retained.ToString();
        }

        private static string LastUsedSection(Fields fields, DrawingExtras extras, string newline)
        {
            List<string> lines = new List<string>();
            lines.Add("[LastUsed]");
            lines.Add("; Последний успешно применённый ввод. Базовые секции выше не изменяются.");
            lines.Add("; Текст ТТ не запоминается: при запуске всегда используются согласованные 3 пункта.");
            lines.Add("; Ориентация при запуске определяется по текущему листу NX.");
            lines.Add("; Обозначение и наименование при запуске берутся из имени текущего файла .prt.");
            string[] values = fields.Values();
            for (int i = 2; i < LastFieldNames.Length; i++) lines.Add(LastFieldNames[i] + "=" + SingleLine(values[i]));
            lines.Add("RequirementsEnabled=" + (extras.RequirementsEnabled ? "1" : "0"));
            lines.Add("RoughnessEnabled=" + (extras.RoughnessEnabled ? "1" : "0"));
            lines.Add("RoughnessRa=" + SingleLine(extras.RoughnessRa));
            lines.Add("RoughnessExceptions=" + (extras.RoughnessExceptions ? "1" : "0"));
            return String.Join(newline, lines.ToArray()) + newline;
        }

        public static void SaveLastUsed(string path, Fields seed, Fields fields, DrawingExtras extras)
        {
            // Called only after every NX formatting step and final audit succeeds.
            // Re-read under the write lock to preserve baseline edits made while the dialog was open.
            // No separate state, temporary, backup, log or report files are created.
            using (FileStream file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
            {
                if (file.Length > MaxIniBytes) throw new InvalidOperationException("Размер INI превышает 256 КБ.");
                byte[] original = new byte[(int)file.Length];
                int read = 0;
                while (read < original.Length)
                {
                    int count = file.Read(original, read, original.Length - read);
                    if (count == 0) throw new EndOfStreamException("Не удалось полностью прочитать INI.");
                    read += count;
                }
                bool withBom = original.Length == 0 || (original.Length >= 3 && original[0] == 0xEF && original[1] == 0xBB && original[2] == 0xBF);
                string content = original.Length == 0 ? Template(seed) : new UTF8Encoding(false, true).GetString(original);
                if (content.Length > 0 && content[0] == '\uFEFF') content = content.Substring(1);
                string baseline = WithoutLastUsed(content);
                string newline = content.IndexOf("\r\n", StringComparison.Ordinal) >= 0 ? "\r\n" : content.IndexOf('\n') >= 0 ? "\n" : "\r\n";
                if (baseline.Length > 0 && !baseline.EndsWith("\r") && !baseline.EndsWith("\n")) baseline += newline;
                string updated = baseline + LastUsedSection(fields, extras, newline);
                // Validate the full result before touching any existing bytes.
                IniSettings checkedSettings = Parse(SplitLines(updated));
                checkedSettings.AddDrawingDefaults();
                DrawingExtras checkedExtras = checkedSettings.ReadDrawingExtras();
                checkedSettings.ApplyLastUsed(Fields.From(fields.Values()), checkedExtras);
                byte[] payload = new UTF8Encoding(false, true).GetBytes((withBom ? "\uFEFF" : "") + updated);
                if (payload.Length > MaxIniBytes) throw new InvalidOperationException("Настройки не помещаются в INI размером 256 КБ.");
                try
                {
                    file.Position = 0; file.Write(payload, 0, payload.Length); file.SetLength(payload.Length); file.Flush();
                }
                catch
                {
                    // Best-effort recovery uses the original bytes already held in memory.
                    try { file.Position = 0; file.Write(original, 0, original.Length); file.SetLength(original.Length); file.Flush(); }
                    catch { }
                    throw;
                }
            }
        }

        private static string Template(Fields f)
        {
            return String.Join("\r\n", new string[] {
                "; NX ESKD — базовые настройки и последний применённый ввод, " + SCRIPT_VERSION + ".",
                "; Храните NX_ESKD_Settings.ini в одной папке со скриптом .cs. Кодировка UTF-8.",
                "; Базовые секции загружаются кнопкой «Взять из настроек файла .ini».",
                "; При запуске поверх базовых значений загружается секция [LastUsed].",
                "; Обозначение и наименование всегда берутся из имени текущего файла .prt; их можно изменить в окне.",
                "; [LastUsed] обновляется только после успешного оформления. Базовые значения не перезаписываются.",
                "; Все поля можно изменить в общем окне. Пустое значение означает пустую графу.",
                "; Кавычки и знак = внутри значений сохраняются. Комментарии пишите отдельными строками.",
                "; При обновлении скрипта сохраняйте этот заполненный INI.", "",
                "[TitleBlock]",
                "Company=" + SingleLine(f.Company),
                "Developer=" + SingleLine(f.Developer),
                "Checker=" + SingleLine(f.Checker),
                "TechnicalControl=" + SingleLine(f.TechnicalControl),
                "NormControl=" + SingleLine(f.NormControl),
                "Approver=" + SingleLine(f.Approver),
                "; Литера — до трёх символов. Если не назначена, оставьте пустым.",
                "Letter=" + SingleLine(f.Letter), "",
                "[Defaults]",
                "; Материал можно ввести вручную или выбрать кнопкой в общем окне.",
                "Material=" + SingleLine(f.Material), "",
                "[TechnicalRequirements]",
                "; Enabled=1: добавлять/обновлять ТТ на первом листе; 0: не добавлять/не обновлять.",
                "; При каждом запуске редактор начинает с согласованных трёх пунктов.",
                "; Item1...Item20 загружаются только по кнопке чтения базового INI.",
                "; Текст без номера; пустые пункты пропускаются. Это редактируемые требования к детали.",
                "Enabled=1",
                "Item1=" + RequirementsTemplate[0], "Item2=" + RequirementsTemplate[1], "Item3=" + RequirementsTemplate[2],
                RequirementsTemplateMarker, "",
                "[SurfaceRoughness]",
                "; Enabled=1: добавлять общую шероховатость на текущем листе; 0: отключить добавление.",
                "; Ra в мкм; допустимы 6.3 и 6,3. Exceptions=1: дополнительный знак в скобках.",
                "Enabled=1", "Ra=6.3", "Exceptions=1", "" });
        }
    }

    private static int ConnectDrawingFont(string nxFontDirectory)
    {
        try
        {
            int index = P.Fonts.AddFont(FontName, FontCollection.Type.Standard);
            if (!P.Fonts.DoesFontExist(index) || P.Fonts.GetFontType(index) != FontCollection.Type.Standard ||
                !String.Equals(P.Fonts.GetFontName(index), FontName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("NX вернул другое имя или тип шрифта.");
            return index;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Шрифт " + FontName + " установлен, но NX пока не подтвердил его подключение.\n" +
                "Сохраните работу, полностью закройте NX и откройте его заново, затем повторите запуск " + SCRIPT_VERSION + ".\n" +
                "Каталог для NX уже настроен: " + nxFontDirectory + ".\n" +
                "Параметры введены; оформление чертежа ещё не выполнено.\nПричина NX: " + ex.Message, ex);
        }
    }

    // A Unicode Win32 dialog has a visible label inside the window. The legacy
    // UF AskStringInput cue is displayed in NX's status area, not in the dialog.
    // No System.Windows.Forms or System.Drawing reference is required.
    // https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-dialogboxindirectparamw
    private sealed class MaterialGroup
    {
        public readonly string Category, Label, Standard, Prefix, Note;
        public readonly string[] Grades;
        public MaterialGroup(string category, string label, string standard, string prefix, string grades, string note)
        {
            Category = category; Label = label; Standard = standard; Prefix = prefix; Note = note;
            Grades = grades.Split('|');
        }
        public string MaterialText(string grade)
        { return (Prefix.Length == 0 ? "" : Prefix + " ") + grade + " ГОСТ " + Standard; }
    }

    private static class MaterialPicker
    {
        // Catalog is embedded; the drawing workstation needs no Internet connection.
        // Scope/status checked against Rosstandart on 2026-09-22. See the supplied catalog.
        private static readonly MaterialGroup[] Groups = new MaterialGroup[]
        {
            new MaterialGroup("Конструкционные стали", "Качественные углеродистые", "1050-2013", "Сталь", "10|15|20|25|30|35|40|45|50|55|60", ""),
            new MaterialGroup("Конструкционные стали", "Легированные", "4543-2016", "Сталь", "20Х|40Х|45Х|30ХГСА|40ХН|40ХН2МА|30ХН2МА|38Х2МЮА|18ХГТ|20ХГР|20ХН3А|20Х2Н4А|12ХН3А|12Х2Н4А|30ХМА|35ХМ|38ХН3МФА", ""),
            new MaterialGroup("Конструкционные стали", "Обыкновенного качества", "380-2005", "Сталь", "Ст3сп|Ст3пс|Ст5сп", "ГОСТ на марки и химический состав; требования к прокату задаются отдельно."),
            new MaterialGroup("Конструкционные стали", "Повышенной прочности", "19281-2014", "Сталь", "09Г2С|10ХСНД|15ХСНД|17Г1С", "На 22.09.2026 действует редакция 2014. ГОСТ 19281-2025 вводится с 01.12.2026; после этой даты уточните запись вручную."),
            new MaterialGroup("Конструкционные стали", "Автоматные", "1414-75", "Сталь", "А12|А20|А30|А40Г|АС14|АС35Г2", ""),
            new MaterialGroup("Конструкционные стали", "Рессорно-пружинные", "14959-2016", "Сталь", "65Г|60С2А|50ХФА|60С2ХА", ""),
            new MaterialGroup("Конструкционные стали", "Подшипниковые", "801-2022", "Сталь", "ШХ15|ШХ15СГ|ШХ20СГ", ""),
            new MaterialGroup("Инструментальные стали", "Нелегированные", "1435-99", "Сталь", "У7|У8|У8А|У9|У10|У10А|У12|У12А", ""),
            new MaterialGroup("Инструментальные стали", "Легированные и штамповые", "5950-2000", "Сталь", "9ХС|ХВГ|Х12|Х12МФ|Х6ВФ|4Х5МФС|4Х5В2ФС|5ХНМ|5ХНВ|3Х2В8Ф|7Х3", ""),
            new MaterialGroup("Инструментальные стали", "Быстрорежущие", "19265-73", "Сталь", "Р6М5|Р18|Р6М5К5|Р9К5|Р6М5Ф3", ""),
            new MaterialGroup("Нержавеющие и жаропрочные", "Нержавеющие и жаростойкие", "5632-2014", "Сталь", "12Х18Н10Т|08Х18Н10|08Х18Н10Т|08Х17Н13М2Т|10Х17Н13М2Т|12Х13|20Х13|30Х13|40Х13|14Х17Н2|95Х18|20Х23Н18|12Х18Н9|03Х17Н14М3", "ГОСТ на марки. Состояние поставки и ГОСТ на пруток, лист или поковку уточняются отдельно."),
            new MaterialGroup("Нержавеющие и жаропрочные", "Жаропрочные никелевые", "5632-2014", "Сплав", "ХН77ТЮР|ХН78Т", "ГОСТ на марки. Не назначает термообработку и форму полуфабриката."),
            new MaterialGroup("Нержавеющие и жаропрочные", "Теплоустойчивые", "20072-74", "Сталь", "12Х1МФ|15Х5|12МХ|15Х5М", ""),
            new MaterialGroup("Чугуны и стальное литьё", "Серый чугун", "1412-85", "", "СЧ15|СЧ20|СЧ25|СЧ30|СЧ35", ""),
            new MaterialGroup("Чугуны и стальное литьё", "Высокопрочный чугун", "7293-85", "", "ВЧ40|ВЧ50|ВЧ60|ВЧ70|ВЧ80", ""),
            new MaterialGroup("Чугуны и стальное литьё", "Ковкий чугун", "1215-79", "", "КЧ30-6|КЧ35-10|КЧ45-7|КЧ60-3", ""),
            new MaterialGroup("Чугуны и стальное литьё", "Сталь для отливок", "977-88", "Сталь", "20Л|25Л|35Л|45Л|35ХГСЛ|110Г13Л", ""),
            new MaterialGroup("Алюминий", "Деформируемые сплавы", "4784-2019", "Сплав", "АМг2|АМг3|АМг5|АМг6|АМц|АД31|АД33|Д1|Д16|Д19|Д20|В95|АК4-1|АК6|АК8", "ГОСТ на марку и состав. Например, Д16 — марка; Т, Т1, М — состояния полуфабриката, которые задают отдельно по его стандарту."),
            new MaterialGroup("Алюминий", "Литейные сплавы", "1583-93", "Сплав", "АК12|АК9ч|АК7ч|АК5М2|АК12М2|АК12М2МгН|АМг5Мц", "АК12 также обозначался АЛ2, АК9ч — АЛ4, АК7ч — АЛ9. Способ литья и термообработку указывают по требованиям детали."),
            new MaterialGroup("Латуни и бронзы", "Латуни деформируемые", "15527-2004", "Латунь", "Л63|Л68|Л70|Л90|ЛС59-1|ЛС63-3|ЛЖМц59-1-1|ЛАЖ60-1-1", ""),
            new MaterialGroup("Латуни и бронзы", "Латуни литейные", "17711-93", "Латунь", "ЛЦ40С|ЛЦ40Мц3Ж|ЛЦ40Мц1,5|ЛЦ16К4", ""),
            new MaterialGroup("Латуни и бронзы", "Безоловянные деформируемые", "18175-78", "Бронза", "БрАЖ9-4|БрАЖМц10-3-1,5|БрБ2|БрКМц3-1|БрХ1|БрАМц9-2", ""),
            new MaterialGroup("Латуни и бронзы", "Оловянные деформируемые", "5017-2006", "Бронза", "БрОФ6,5-0,15|БрОФ7-0,2|БрОЦ4-3|БрОЦС4-4-2,5|БрОФ4-0,25", ""),
            new MaterialGroup("Латуни и бронзы", "Оловянные литейные", "613-79", "Бронза", "БрО5Ц5С5|БрО4Ц4С17|БрО6Ц6С3|БрО10Ф1|БрО10С10", ""),
            new MaterialGroup("Латуни и бронзы", "Безоловянные литейные", "493-79", "Бронза", "БрА9Ж3Л|БрА10Ж3Мц2|БрА10Ж4Н4Л", ""),
            new MaterialGroup("Титан и магний", "Титановые деформируемые", "19807-91", "Титан", "ВТ1-0|ВТ1-00|ВТ6|ВТ5|ВТ8|ВТ14|ВТ20|ВТ22|ОТ4|ОТ4-1|ПТ-3В", ""),
            new MaterialGroup("Титан и магний", "Магниевые деформируемые", "14957-76", "Сплав", "МА2|МА2-1|МА5|МА8|МА14", ""),
            new MaterialGroup("Титан и магний", "Магниевые литейные", "2856-79", "Сплав", "МЛ5|МЛ6|МЛ10|МЛ12|МЛ19", ""),
            new MaterialGroup("Другие металлы и сплавы", "Медь", "859-2014", "Медь", "М1|М1р|М2|М3|М0б", ""),
            new MaterialGroup("Другие металлы и сплавы", "Никель и медно-никелевые", "492-2006", "Сплав", "НП2|НП3|МН19|МНЖМц30-1-1|МНЦ15-20|МНМц3-12", ""),
            new MaterialGroup("Другие металлы и сплавы", "Цинковые литейные", "25140-93", "Сплав", "ЦА4|ЦА4М1|ЦА4М3|ЦА8М1|ЦА30М5", "Марки отливок по ГОСТ 25140. ГОСТ 19424-97 относится к литейным сплавам в чушках."),
            new MaterialGroup("Другие металлы и сплавы", "Баббиты", "1320-74", "Баббит", "Б83|Б88|Б16|БН|БС6", ""),
            new MaterialGroup("Другие металлы и сплавы", "Припои оловянно-свинцовые", "21930-76", "Припой", "ПОС30|ПОС40|ПОС61|ПОС90", "ГОСТ на припои в чушках. Проволока и прутки — отдельный стандарт ГОСТ 21931-76."),
            new MaterialGroup("Твёрдые сплавы", "Спечённые твёрдые сплавы", "3882-74", "Сплав", "ВК6|ВК8|ВК10|ВК15|ВК20|Т5К10|Т15К6|Т30К4|ТТ7К12", ""),
        };

        public static int Show(IntPtr parent, string initial, out string value)
        {
            value = initial ?? "";
            List<string> categories = new List<string>();
            foreach (MaterialGroup group in Groups)
                if (!categories.Contains(group.Category)) categories.Add(group.Category);
            string category = null;
            MaterialGroup selectedGroup = null;
            int page = 0;
            while (true)
            {
                List<MaterialGroup> filtered = new List<MaterialGroup>();
                if (category != null)
                    foreach (MaterialGroup group in Groups) if (group.Category == category) filtered.Add(group);
                if (selectedGroup == null && filtered.Count == 1) selectedGroup = filtered[0];
                List<string> choices = new List<string>();
                string heading, help, back;
                if (category == null)
                {
                    choices.AddRange(categories);
                    heading = "Материал: выберите группу";
                    help = "Далее выберите тип сплава и марку. Название и ГОСТ будут подставлены в основную надпись.";
                    back = "К настройкам";
                }
                else if (selectedGroup == null)
                {
                    foreach (MaterialGroup group in filtered) choices.Add(group.Label + "\nГОСТ " + group.Standard);
                    heading = category + ": выберите тип";
                    help = "Для деформируемых и литейных сплавов используются разные стандарты.";
                    back = "К группам";
                }
                else
                {
                    choices.AddRange(selectedGroup.Grades);
                    heading = selectedGroup.Label + " — ГОСТ " + selectedGroup.Standard;
                    help = "Выберите марку. Перед применением будет показана полная запись материала.";
                    back = "Назад";
                }
                int response = ButtonMenuDialog.Show(parent, heading, help, value, choices.ToArray(), page, back, value.Length > 0);
                if (response == ButtonMenuDialog.Cancel) return 2;
                if (response == ButtonMenuDialog.PreviousPage) { page--; continue; }
                if (response == ButtonMenuDialog.NextPage) { page++; continue; }
                if (response == ButtonMenuDialog.KeepCurrent) return 5;
                if (response == ButtonMenuDialog.Empty) { value = ""; return 5; }
                if (response == ButtonMenuDialog.Manual)
                {
                    string entered;
                    int manual = ManualEntry(parent, value, out entered);
                    value = entered;
                    if (manual == 2 || manual == 5) return manual;
                    continue;
                }
                if (response == ButtonMenuDialog.Back)
                {
                    if (selectedGroup != null && filtered.Count > 1) selectedGroup = null;
                    else if (category != null) { category = null; selectedGroup = null; }
                    else return 1;
                    page = 0;
                    continue;
                }
                int chosen = response - ButtonMenuDialog.FirstChoice;
                if (chosen < 0 || chosen >= choices.Count)
                    throw new InvalidOperationException("Окно материала вернуло неизвестную кнопку.");
                if (category == null) { category = categories[chosen]; page = 0; continue; }
                if (selectedGroup == null) { selectedGroup = filtered[chosen]; page = 0; continue; }
                string proposed = selectedGroup.MaterialText(selectedGroup.Grades[chosen]);
                string confirmed;
                int confirmation = Confirm(parent, selectedGroup, proposed, out confirmed);
                if (confirmation == 2) return 2;
                if (confirmation == 5) { value = confirmed; return 5; }
                // Back from confirmation returns to the same page of grades.
            }
        }

        private static int Confirm(IntPtr parent, MaterialGroup group, string proposed, out string value)
        {
            value = proposed;
            while (true)
            {
                string help = group.Note.Length > 0 ? group.Note :
                    "Проверьте запись. Состояние поставки, термообработку и дополнительные требования можно уточнить вручную по документации детали.";
                int response = ButtonMenuDialog.Show(parent, "Запись в графу «Материал»", help, value,
                    new string[] { "Использовать эту запись" }, 0, "К маркам", false);
                if (response == ButtonMenuDialog.FirstChoice) return 5;
                if (response == ButtonMenuDialog.Back) return 1;
                if (response == ButtonMenuDialog.Cancel) return 2;
                if (response == ButtonMenuDialog.Empty) { value = ""; return 5; }
                if (response == ButtonMenuDialog.Manual)
                {
                    string entered;
                    int manual = ManualEntry(parent, value, out entered);
                    value = entered;
                    if (manual == 2 || manual == 5) return manual;
                }
            }
        }

        private static int ManualEntry(IntPtr parent, string initial, out string value)
        {
            return LabeledInputDialog.Show(parent, "Материал — ручной ввод",
                "Введите полную запись материала, включая нужный ГОСТ или ТУ. Например: Сталь 40Х ГОСТ 4543-2016. " +
                "«Назад» возвращает к выбору материала; «Применить» принимает введённый текст.",
                initial, out value);
        }
    }

    private static class ButtonMenuDialog
    {
        public const int Cancel = 2, Back = 3, PreviousPage = 4, NextPage = 5;
        public const int KeepCurrent = 6, Manual = 7, Empty = 8, FirstChoice = 100;
        private const int PageSize = 12;

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr DialogProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr DialogBoxIndirectParamW(IntPtr instance, IntPtr template,
            IntPtr parent, DialogProcedure procedure, IntPtr parameter);
        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EndDialog(IntPtr window, IntPtr result);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr GetDlgItem(IntPtr window, int id);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr SetFocus(IntPtr window);

        public static int Show(IntPtr parent, string heading, string help, string current,
            string[] choices, int page, string backLabel, bool canKeep)
        {
            if (parent == IntPtr.Zero) throw new InvalidOperationException("Не удалось получить главное окно NX.");
            if (choices == null || choices.Length == 0) throw new InvalidOperationException("Список материалов пуст.");
            int pages = (choices.Length + PageSize - 1) / PageSize;
            if (page < 0 || page >= pages) throw new InvalidOperationException("Неверный номер страницы каталога.");
            int first = page * PageSize;
            int visible = Math.Min(PageSize, choices.Length - first);
            byte[] template = BuildTemplate(heading, help, current, choices, first, visible, page, pages, backLabel, canKeep);
            Exception callbackError = null;
            DialogProcedure callback = delegate(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
            {
                try
                {
                    if (message == 0x0110) // WM_INITDIALOG
                    {
                        SetFocus(GetDlgItem(window, FirstChoice + first));
                        return IntPtr.Zero;
                    }
                    if (message == 0x0010) // WM_CLOSE
                    {
                        EndDialog(window, new IntPtr(Cancel)); return new IntPtr(1);
                    }
                    if (message == 0x0111) // WM_COMMAND
                    {
                        int id = (int)(wParam.ToInt64() & 0xFFFF);
                        int notification = (int)((wParam.ToInt64() >> 16) & 0xFFFF);
                        bool allowed = id == Cancel || id == Back || id == Manual || id == Empty ||
                            (id == KeepCurrent && canKeep) ||
                            (id == PreviousPage && page > 0) || (id == NextPage && page + 1 < pages) ||
                            (id >= FirstChoice + first && id < FirstChoice + first + visible);
                        if (notification == 0 && allowed) // BN_CLICKED; Escape also yields IDCANCEL.
                        {
                            EndDialog(window, new IntPtr(id)); return new IntPtr(1);
                        }
                    }
                }
                catch (Exception ex)
                {
                    callbackError = ex; EndDialog(window, new IntPtr(Cancel)); return new IntPtr(1);
                }
                return IntPtr.Zero;
            };
            IntPtr memory = Marshal.AllocHGlobal(template.Length);
            try
            {
                Marshal.Copy(template, 0, memory, template.Length);
                IntPtr answer = DialogBoxIndirectParamW(IntPtr.Zero, memory, parent, callback, IntPtr.Zero);
                int nativeError = Marshal.GetLastWin32Error();
                if (callbackError != null) throw new InvalidOperationException("Ошибка окна материалов: " + callbackError.Message, callbackError);
                long code = answer.ToInt64();
                if (code < 2 || code > FirstChoice + choices.Length - 1)
                    throw new InvalidOperationException("Не удалось открыть окно материалов. Код Windows: " + nativeError + ".");
                return (int)code;
            }
            finally { GC.KeepAlive(callback); Marshal.FreeHGlobal(memory); }
        }

        private static byte[] BuildTemplate(string heading, string help, string current, string[] choices,
            int first, int visible, int page, int pages, string backLabel, bool canKeep)
        {
            int rows = (visible + 2) / 3;
            int navigationY = 110 + rows * 36;
            int bottomY = navigationY + 26;
            using (MemoryStream stream = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(stream, Encoding.Unicode))
            {
                writer.Write(0x80C808C0u); // Modal, caption, system menu, centered, chosen font.
                writer.Write(0u);
                writer.Write((ushort)(visible + 11)); // Three text controls, choices, page label and seven buttons.
                writer.Write((short)0); writer.Write((short)0);
                writer.Write((short)524); writer.Write((short)(bottomY + 34));
                writer.Write((ushort)0); writer.Write((ushort)0);
                WriteString(writer, Title + " — Материал");
                writer.Write((ushort)10); WriteString(writer, "Segoe UI");
                AddControl(writer, 0x50000080u, 12, 9, 500, 18, 201, 0x0082, heading);
                AddControl(writer, 0x50000080u, 12, 31, 500, 36, 202, 0x0082, help);
                string display = String.IsNullOrEmpty(current) ? "Материал пока не указан" : current;
                if (display.Length > 200) display = display.Substring(0, 197) + "...";
                AddControl(writer, 0x50000080u, 12, 73, 500, 30, 203, 0x0082, "Запись: " + display);
                for (int i = 0; i < visible; i++)
                {
                    uint style = 0x50012000u; // Child, visible, tab stop, multiline push button.
                    if (i == 0) style |= 1u; // Default button for keyboard navigation.
                    AddControl(writer, style, (short)(12 + (i % 3) * 170), (short)(110 + (i / 3) * 36),
                        160, 30, (ushort)(FirstChoice + first + i), 0x0080, choices[first + i]);
                }
                AddControl(writer, 0x50000080u, 12, (short)(navigationY + 4), 240, 16, 204, 0x0082,
                    "Страница " + (page + 1) + " из " + pages);
                AddControl(writer, 0x50010000u | (page > 0 ? 0u : 0x08000000u), 272, (short)navigationY, 116, 20,
                    PreviousPage, 0x0080, "Предыдущая");
                AddControl(writer, 0x50010000u | (page + 1 < pages ? 0u : 0x08000000u), 396, (short)navigationY, 116, 20,
                    NextPage, 0x0080, "Следующая");
                AddControl(writer, 0x50010000u, 12, (short)bottomY, 94, 22, Back, 0x0080, backLabel);
                AddControl(writer, 0x50012000u | (canKeep ? 0u : 0x08000000u), 112, (short)bottomY, 108, 22,
                    KeepCurrent, 0x0080, "Оставить текущее");
                AddControl(writer, 0x50010000u, 226, (short)bottomY, 92, 22, Manual, 0x0080, "Вручную / ТУ");
                AddControl(writer, 0x50010000u, 324, (short)bottomY, 92, 22, Empty, 0x0080, "Без материала");
                AddControl(writer, 0x50010000u, 422, (short)bottomY, 90, 22, Cancel, 0x0080, "Отмена");
                writer.Flush(); return stream.ToArray();
            }
        }

        private static void AddControl(BinaryWriter writer, uint style, short x, short y, short width,
            short height, ushort id, ushort classId, string text)
        {
            while ((writer.BaseStream.Position & 3) != 0) writer.Write((byte)0);
            writer.Write(style); writer.Write(0u);
            writer.Write(x); writer.Write(y); writer.Write(width); writer.Write(height);
            writer.Write(id); writer.Write((ushort)0xFFFF); writer.Write(classId);
            WriteString(writer, text); writer.Write((ushort)0);
        }

        private static void WriteString(BinaryWriter writer, string text)
        { writer.Write(Encoding.Unicode.GetBytes(text ?? "")); writer.Write((ushort)0); }
    }

    private static class LabeledInputDialog
    {
        private const int EditId = 101;
        private const int BackId = 3;
        private const int MaxTextLength = 1024;

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate IntPtr DialogProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr DialogBoxIndirectParamW(IntPtr instance, IntPtr template,
            IntPtr parent, DialogProcedure procedure, IntPtr parameter);
        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EndDialog(IntPtr window, IntPtr result);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr GetDlgItem(IntPtr window, int id);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetDlgItemTextW(IntPtr window, int id, string text);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern uint GetDlgItemTextW(IntPtr window, int id, StringBuilder text, int capacity);
        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnableWindow(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool enabled);
        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern IntPtr SetFocus(IntPtr window);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr SendMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        // Material text entry: 5 = Apply, 1 = Back, 2 = Cancel/close/Escape.
        public static int Show(IntPtr parent, string label, string hint,
            string initialValue, out string enteredValue)
        {
            string currentValue = initialValue ?? "";
            enteredValue = currentValue;
            if (currentValue.Length > MaxTextLength)
                throw new InvalidOperationException("Поле «" + label + "» содержит более " +
                    MaxTextLength.ToString(CultureInfo.InvariantCulture) + " символов.");
            if (parent == IntPtr.Zero)
                throw new InvalidOperationException("Не удалось получить главное окно NX для ввода данных.");

            string caption = Title + " — " + label;
            byte[] template = BuildTemplate(caption, label, hint);
            Exception callbackError = null;
            DialogProcedure callback = delegate(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
            {
                try
                {
                    if (message == 0x0110) // WM_INITDIALOG
                    {
                        IntPtr edit = GetDlgItem(window, EditId);
                        if (edit == IntPtr.Zero || !SetDlgItemTextW(window, EditId, currentValue))
                            throw new InvalidOperationException("Не удалось создать поле ввода «" + label + "».");
                        EnableWindow(GetDlgItem(window, BackId), true);
                        SendMessageW(edit, 0x00C5, new IntPtr(MaxTextLength), IntPtr.Zero); // EM_LIMITTEXT
                        SetFocus(edit);
                        SendMessageW(edit, 0x00B1, IntPtr.Zero, new IntPtr(-1)); // EM_SETSEL
                        return IntPtr.Zero; // Focus was assigned explicitly.
                    }
                    if (message == 0x0010) // WM_CLOSE
                    {
                        EndDialog(window, new IntPtr(2));
                        return new IntPtr(1);
                    }
                    if (message == 0x0111) // WM_COMMAND
                    {
                        int id = (int)(wParam.ToInt64() & 0xFFFF);
                        if (id == 2) // IDCANCEL also handles Escape.
                        {
                            EndDialog(window, new IntPtr(2));
                            return new IntPtr(1);
                        }
                        if (id == 1 || id == BackId)
                        {
                            StringBuilder text = new StringBuilder(MaxTextLength + 1);
                            GetDlgItemTextW(window, EditId, text, text.Capacity);
                            currentValue = text.ToString();
                            EndDialog(window, new IntPtr(id == BackId ? 1 : 5));
                            return new IntPtr(1);
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Never let a managed exception cross the native callback boundary.
                    callbackError = ex;
                    EndDialog(window, new IntPtr(2));
                    return new IntPtr(1);
                }
                return IntPtr.Zero;
            };

            IntPtr memory = Marshal.AllocHGlobal(template.Length);
            try
            {
                Marshal.Copy(template, 0, memory, template.Length);
                // DialogBox disables/re-enables its NX owner and runs the modal loop.
                IntPtr response = DialogBoxIndirectParamW(IntPtr.Zero, memory, parent, callback, IntPtr.Zero);
                int nativeError = Marshal.GetLastWin32Error();
                if (callbackError != null)
                    throw new InvalidOperationException("Ошибка окна «" + label + "»: " + callbackError.Message, callbackError);
                long code = response.ToInt64();
                if (code != 1 && code != 2 && code != 5)
                    throw new InvalidOperationException("Не удалось открыть окно «" + label +
                        "». Код Windows: " + nativeError.ToString(CultureInfo.InvariantCulture) + ".");
                enteredValue = currentValue;
                return (int)code;
            }
            finally
            {
                GC.KeepAlive(callback);
                Marshal.FreeHGlobal(memory);
            }
        }

        private static byte[] BuildTemplate(string caption, string label, string hint)
        {
            // Standard DLGTEMPLATE followed by six aligned DLGITEMTEMPLATE records.
            // All sizes are dialog units; Windows scales them with the chosen UI font.
            using (MemoryStream stream = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(stream, Encoding.Unicode))
            {
                // WS_POPUP | WS_CAPTION | WS_SYSMENU | DS_MODALFRAME | DS_SETFONT | DS_CENTER.
                writer.Write(0x80C808C0u);
                writer.Write(0u);
                writer.Write((ushort)6);
                writer.Write((short)0); writer.Write((short)0);
                writer.Write((short)360); writer.Write((short)132);
                writer.Write((ushort)0); // No menu.
                writer.Write((ushort)0); // Default dialog class.
                WriteString(writer, caption);
                writer.Write((ushort)10);
                WriteString(writer, "Segoe UI");

                // Label and hint are separate, always-visible STATIC controls.
                AddControl(writer, 0x50000080u, 0u, 12, 10, 336, 16, 201, 0x0082, label + ":");
                AddControl(writer, 0x50810080u, 0u, 12, 31, 336, 16, EditId, 0x0081, "");
                AddControl(writer, 0x50000080u, 0u, 12, 54, 336, 42, 202, 0x0082, hint);
                AddControl(writer, 0x50010000u, 0u, 100, 106, 76, 16, BackId, 0x0080, "Назад");
                AddControl(writer, 0x50010001u, 0u, 182, 106, 80, 16, 1, 0x0080, "Применить");
                AddControl(writer, 0x50010000u, 0u, 268, 106, 80, 16, 2, 0x0080, "Отмена");
                writer.Flush();
                return stream.ToArray();
            }
        }

        private static void AddControl(BinaryWriter writer, uint style, uint extendedStyle,
            short x, short y, short width, short height, ushort id, ushort classId, string text)
        {
            while ((writer.BaseStream.Position & 3) != 0) writer.Write((byte)0);
            writer.Write(style); writer.Write(extendedStyle);
            writer.Write(x); writer.Write(y); writer.Write(width); writer.Write(height);
            writer.Write(id);
            writer.Write((ushort)0xFFFF); writer.Write(classId);
            WriteString(writer, text);
            writer.Write((ushort)0); // No creation data.
        }

        private static void WriteString(BinaryWriter writer, string text)
        {
            writer.Write(Encoding.Unicode.GetBytes(text ?? ""));
            writer.Write((ushort)0);
        }
    }

    // User-supplied GOST type A Italic.ttf. Glyph outlines and effective metrics are preserved.
    // Internal family name matches InstalledStem; the only face has Regular style metadata.
    // It is visually inclined by the original outlines, without synthetic italics.
    // Bounds and horizontal bearings are repaired without altering glyph programs.
    // The public repair recipe contains metadata only.
    // Original SHA-256: 2dc556a737c16eb93f0776b753a58f123fbadaff8aea5d00e1fad8008e09f3bd
    // Repaired SHA-256: 373668d649781dc756f7a623f3e411cb4532f0d51e243e583f4a65fffbee368b
    // https://learn.microsoft.com/windows/win32/api/wingdi/nf-wingdi-getfontdata
    private static class FontInstaller
    {
        // Public single-file distribution of the approved v111 face. Preserve its original notices.
        private const string BundledFontBase64 =
            "AAEAAAAOAIAAAwBgT1MvMgdYKsoAAADsAAAATmNtYXDhZQcEAAABPAAAA/xjdnQgCtgF8AAABTgAAADIZnBnbVvym9QAAAYAAAACQWdseWYpYtgDAAAIRAAA" +
            "wKBoZWFkY3BDWQAAyOQAAAA2aGhlYQcgBHQAAMkcAAAAJGhtdHiy/E0YAADJQAAABBRrZXJur3/z2wAAzVQAAAuCbG9jYdAmAA8AANjYAAACDG1heHADUQGg" +
            "AADa5AAAACBuYW1lyPwXywAA2wQAAAH4cG9zdBV/RNEAANz8AAAES3ByZXAFLVHLAADhSAAAAFkAAADhAZAABQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAIL" +
            "BQAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABAACAiGQK8/zgAAANTAOAAAAAAAAIAAQAAAAAAFAADAAEAAAEaAAABBgAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAABAgMEBQYHCAkKCwwNDg8QERITFBUWFxgZGhscHR4fICEiIyQlJicoKSorLC0uLzAxMjM0NTY3ODk6Ozw9Pj9AAEFCQ0RFRkdISUpL" +
            "TE1OT1BRUlNUVVZXWFlaW1xdXgAAAAAAX2AAAGFiAAAAAAAAAAAAAABjAAAAAAAAAAAAAGQAAAAAAABlZgBnaGkAAGoAa2xtAABub3BxcnMAAAB0dXZ3eHl6" +
            "e3x9fn+AgYKDhIWGh4iJiouMjY6PkJGSk5SVlpeYmZqbnJ2en6ChoqOkpaanqKmqq6ytrq+wsbKztAAEAuIAAAAyACAABAASAF8AfgCgAKgArACvALMAuwD/" +
            "ASQCxgQBBAQEBwRPBFEEVARXIB4gIiAmIDAhFiIZ//8AAAAgAGEAoACnAKoArwCxALYAvwEfAsYEAQQEBAYEEARRBFQEViAeICIgJiAwIRYiGf//AAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAEAMgCwAOoA6gDsAPAA8AD0AP4BfgGIAYgBiAGIAYoCCAIIAggCCgIKAgoCCgIK" +
            "AgoAAAABAAIAAwAEAAUABgAHAAgACQAKAAsADAANAA4ADwAQABEAEgATABQAFQAWABcAGAAZABoAGwAcAB0AHgAfACAAIQAiACMAJAAlACYAJwAoACkAKgAr" +
            "ACwALQAuAC8AMAAxADIAMwA0ADUANgA3ADgAOQA6ADsAPAA9AD4APwBAAEEAQgBDAEQARQBGAEcASABJAEoASwBMAE0ATgBPAFAAUQBSAFMAVABVAFYAVwBY" +
            "AFkAWgBbAFwAXQBeAGQAZQBmAGcAaABpAGoAawBsAG0AbgBvAHAAcQByAHMAdAB1AHYAdwB4AHkAegB7AHwAfQB+AH8AgACBAIIAgwCEAIUAhgCHAIgAiQCK" +
            "AIsAjACNAI4AjwCQAJEAkgCTAJQAlQCWAJcAmACZAJoAmwCcAJ0AngCfAKAAoQCiAKMApAClAKYApwCoAKkAqgCrAKwArQCuAK8AsACxALIAswC0AP8BAAEB" +
            "AQIBAwEEAGEAtQC2ALgAtwC/AMAAwQDCAMMAxADFAMYAxwDIAMkAygDLAMwAzQDOAM8A0ADRANIA0wDUANUA1gDXANgA2QDaANsA3ADdAN4A3wDgAOEA4gDj" +
            "AOQA5QDmAOcA6ADpAOoA6wDsAO0A7gDvAPAA8QDyAPMA9AD1APYA9wD4APkA+gD7APwA/QD+ALsAvQC5AL4AXwBjAGAAYgC8ALoAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAA//wABAH0AAECvAABAAAAAAAAAAAAAAAAAAAAAP84AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAADQANAA0ADQANAA0ADQANABIACUAMgAy" +
            "ADIAMgBMAFEAZABmAHwAlgCWAJYAlgCvAMgA7AD6ARMBXgAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAsAAssAErsAIrWliwAUMgZmGwBSNCsAJDsAFDZmGwBiNCsAVDsCBRWLAGQ7AgUFiwAysbsAZDsF9TWLADK1lZG7AGQ7BgUFiwAysbsAZDsF9TWLAD" +
            "K1lZWRuwCCuwCSuwBUOwBkNVWLAFQ1ZYGRsYWbACQ7ABQ2CwgGJoILAFQ7CAYiCKYLAEQyNEYbADQyNEGFlZLbABLLAARbACQ7ABQ2FhZLAgUS2wAiywAEWw" +
            "YFEtsAMssAJDsAFDYbCAYiCwIFJYIbAgWbAKI0KwAUOwAkNgsIBiGWgYILAKQ2CwBEMjRLAKQ2GwA0MjRC2wBCwgILAJQ2AjRUQgsAFgILAJQ2AjRUQgsAlD" +
            "YCCwAyNCsAFgsAQjQiBFsAEjQrABYEWwAiNCLbAKLLAAI3AtsAYssAcjQrAIQ1iwCCuwBEOwB0NFRLADQ7AHQ0WwBUOwQGNhRBuwACtZLbAHLLAHI0ItsAgs" +
            "sAErWLAARWgbsAJDsAFDYWZZILBAUFghsEBZsEBisAUjQi2wCSywAUMgZmGwIFFYsAEbsABZsAJDIGZhsCBTWLABG7AAWbACQ7ABQ2ZhsEBisAFhYGCwBiNC" +
            "LbAFLCAgRRhoRCCwAWAgRbBGdmiKRWBELbAOLCAgsAFgRYpFYBhoILADJbABYEWwRnZoYbADJSNEI7ABYCNELbALLGKwBENFsANDRWFjsANDRWCwASNEsAE+" +
            "LbAMLGKwBEOwAWBFsARDRWFjsARDRWCwASNEsAE+LbANLAEYILABYC8vLQAAAAACACgAAAGfAfQAAwAHAEABsAAvsAE8sAewJ/2wBDywAi+wAzywBbAn/bAG" +
            "PACwA7ALP7AAPLAEsDD9sAU8sAGwDT+wAjywBrAw/bAHPDEwMxEhESUhESEoAXf+sQEn/tkB9P4MKAGkAAIAMwAAARwCvAAKABkAJQEAsAqwCz+wADywATyw" +
            "BLAz/bAFPLAGPLAOsA8/sA88sBA8MTAzIjc2NjMyFgcGBjcTNjYzMhYHAwYGIyInJkoXBQIRDAkNAwIRCoYCFAoKCwOGAhMLBQoHGAYUEQkJD68B9AgRDA3+" +
            "DAcSBgYAAAIAsAImAYICvAANABsAHQEAsBKwDz+wBDywBTywBjywEzywFDywBLAPPzEwEzc3NiYjIgcHBwYWMzI3Nzc2JiMiBwcHBhYzMuMzAwUPCRMLMwMC" +
            "CQwRcTMDBQ8JEwszAwIJDBECOmIICg4UYggHERRiCAoOFGIIBxEAAgBj//4ClQK8AEMARwB8AQCwRy+wAjywAzywBDywITywIjywIzywRDywCLAz/bAJPLAK" +
            "PLASPLATPLAbPLAcPLAdPLA4sA8/sC88sDA8sDE8sDk8sDo8sEOwQf2wADywATywJDywJTywJjywRTywRjywKi+wKzywLDywNDywNTywPTywPjywPzwxMAEj" +
            "BzMyFgcGBiMjBwYHBwYmNzcjBwYHBwYmNzcjIiY3NjYzMzcjIiY3NjYzMzc2NjMyFgcHMzc2NjMyFgcHMzIWBwYGBzcjBwJySW4+CQsCAhEMSFEDChAHEANO" +
            "hlEDChAHEANOPgwJAgESDUhvPgsJAgIRDUhQBBIICQ0DTYZQBBIICQ0DTT4JDAMCEvdvh24B0OQRCQkPpggHBQIODKKmCAcFAg4Mog4KBhTkEAoFE6YKCg0L" +
            "oqYKCg0Log8JCRHk5OQAAwBA/54CPQMgAEEATABVAI0BsDMvsDQ8sDU8sFKwKf2wUzywVDywSC+wSTywSjywFLAp/bAVPACwLi+wLzywMDywQzywRDywHrA7" +
            "/bAfPLAgPLANL7AOPLAPPLBOPLBPPLA+sD39sD88sEA8sDqwDz+wATywAjywAzywOzywI7ALP7AaPLAbPLAkPLAlPLAqsDf9sCs8sEU8sCMQMTABBzMyFhcW" +
            "FgYGIyInJiMjAxcWFxcVBwcGBwYjBwYGIyImNzcjIicnNzY2MxcWFjMzEycmNTQ3NjY3NjM3NjYzMhYDBzI3Njc2NTQmJyc3IgYHBhUUFwHKFBkZOxUEAQYO" +
            "CwgFHzEZTk0QAwEBBBA0N0ETAhgJCAsDFBk/KQcBARYIDRYeGxlOTBUFCCIaN0IUAhMKCQ2FQSsmIQsEBghEQCpICwQPAwdLEhEDDxANBRv+3mgWHAsTDA49" +
            "Ky5GCRMMC0skCAwIEQUIEgEiaBsrEBQdNRYuSwgRDf4P8B8bKgwPDBcIvvA9Jw8PFhIABQC/AAADTwK8ABcAJwA9AE0AXgCGAbAwL7AxPLAyPLBXsCr9sFg8" +
            "sFk8sAovsAs8sAw8sEewKv2wSDywSTywFS+wFjywFzywP7Ar/bBAPLBBPLA6L7A7PLA8PLBPsCv9sFA8sFE8ALAasAs/sAU8sAY8sAc8sBs8sBw8sAWwCz+w" +
            "NrAPP7AiPLAjPLAkPLA3PLA4PLAisA8/MTAlBgYHBgYjIiYnJjU0NzY3NjMyFhcWFRQDAQYjIiY3NjcBNjMyFgcGBQYHBiMiJicmNTQ3Njc2MzIXFhUUBgE2" +
            "NTQmIyIGBwYVFBYzMjYBNjU0JiMiBgcGFRQWMzI3NgNICCcdGTseGzASFwYTOTU9GzASGBj9wwoOCwsCAwUCPgoOCgwDAf6zEjszPhswEhcGEzkzQDgjGQQB" +
            "IgQqIytIDAQpJCtJ/rQEKiMsRwwEKiQpISiWIDsWExISExgrFhhFKyYSExkpGQHq/XYMDgoJBQKKDA4KB3dFKyYSFBgrFRhFKyYmHCcLFv5kDRAgJzgsDw8g" +
            "JjgBvA0QICc4LA0QICcYHAADAFsAAAI3ArwACwAYAFAARAGwRy+wSDywSTywErAt/bATPLAUPACwQrALP7BDPLBEPLAVsDP9sBY8sBc8sCOwDz+wJDywJTyw" +
            "BrAz/bAHPLAIPDEwARc3Nzc2JiMiBgcGEzcnBwYHBhUUFjMyNic3JyY1NDc2NjY2MzIWFRQGBwYHBxc3NjMyFgcGBwcXFQYGIyInJwcGBiMiJiYmNTQ3NzQ3" +
            "NzY2AT4eRwkGCSAZFikGBCJBWYYeCQQ5KRE9p5YkBgQFHCUqFScxAgIIFlpdRAkMCQwCBAhQJgEYBw0EIjQiSyMbMycYCAkFBwMSAjFNTg4OFiYjFg/+Gjjy" +
            "kiElDQ8oOBTJpmEPEQ8MFCYeEzEjBw0HHRhj+zoIDwoLBkRmDgkPDFouHB4UIy8cFRgZBAcNBxkAAQCiAfQBHgK8AAwAGgEAsAqwDT+wCzywDDywBLAPP7AF" +
            "PLAGPDEwEzc3NiYjIgcHBhYzMtVBAwUPCRMLRAIKDBACCJQICg4UnAcRAAEAX//OAWAC7gAlABUBsAcvsAg8sAk8sACwLP2wATwAMTA3FQcGBiMiJjU0Njc3" +
            "Nzc2Njc2NzIWBwcGBgcHBgYHBwcGBgcGB5UBAhUIDAoLBAsKERVTMgcWCgsCBBAvFRMFCQIPDQ0TBgYDGiwICg4iGiJTHUwqTF7EXA8DDgoIKVk0MA4VCi4v" +
            "L10uJzQAAAEAJ//OAScC7gAeAA8BsBovsBOwK/2wHDwAMTAXBiMiJjc3NjY3Nzc3NzY2NzY3Nyc3NjYzMhcWBwYGWQgUCgwDAxEuFhMQBxUNEgcGAwMBAgIT" +
            "Cg0GATQZTSASDQsIKlg0MC0ZRC1eLy0uLywICQ8Su8NewAABAPkBwgH8ArwAMwBVAQCwIC+wATywAjywAzywITywIjywFLA9/bAOPLAPPLAQPLAVPLAWPLAn" +
            "sA8/sCg8sCk8sC48sC88sDA8sBuwPf2wBzywCDywCTywHDywHTywGxAxMAEHMzIWBwYGIyMXFgcGBiMiJycHBiMiJjc2NzcjIjc2NjMzJyY3NjYzMhcXNzY2" +
            "MzIWBwYB3jE7CQsCAhIMOw8BAgIUCgoJDCoKDwsMAwIDMTsZBwIRDTsPAQICFAsJCQwqBQ8GCwsDAgKYQBAJCRBABgYKDg43Nw4OCggEQBkFFEAGBgkPDjc3" +
            "CAYOCggAAAEAXABkAY0BkAAeAEEBALAWL7ABPLACPLADPLAXPLAYPLALsD/9sAw8sA08sAcvsAg8sAk8sBA8sBE8sBI8sBuwP/2wHDywHTywBxAxMAEHMzIW" +
            "BwYGIyMHBiMiJjc3IyImNzY2MzM3NjYzMhYBLhpkCQwCAhMMZBsGGAcQAxtkCgoDARIMZBoCFAsJDAF3ZBAJCRBkGQwNZA4LBRRkCBENAAH//v+XAG4ALQAN" +
            "AAQBADEwFzc3NiYjIgcHBwYWMzIzNAMEEAgTCjQDBA4KD1ZkBwsNE2QHCQ8AAQBZAOEBvAETAA0AHgEAsA0vsAA8sAE8sAI8sAawM/2wBzywCDywCTwxMCUh" +
            "IiY3NjYzITIWBwYGAZr+1AwJAwIRDQEsCQsCAhLhDwoFFBAJCRAAAQAyAAAAbQAyAAoAGgEAsAWwCz+wBjywBzywCrAz/bAAPLABPDEwNzIWBwYGIyI3NjZY" +
            "CQwCAxEMGQcBETIQCQkQGQUUAAEAGv+XAscDHwASAAQBADEwAQEGBgciJjc2NjcBNzc2FgcGBgLA/YoGCwkLCwMBAgECdggSCgwCAQMC+PyuCAYBDgsDBQID" +
            "UggHBBQIAwYAAgBVAAACKAK8ABkALgBkAbAJL7AKPLALPLAnsCr9sCg8sCk8sBYvsBc8sBg8sB2wKf2wHjywHzwAsAWwCz+wBjywBzywCDywKrAz/bArPLAs" +
            "PLAtPLASsA8/sBM8sBQ8sBU8sCCwM/2wITywIjywIzwxMAEDBgYGBiMjIiY1NDY3EzY2NjYzMzIWFRQGAxM2NjU0JiMjIgYHAwYVFBYzMzI2AiNrCCczPR8y" +
            "MkEDAmsIJzQ9HzI0PgKgawEDKyIyKUsLawMqIjIpSwIm/nAfNikYQjAJEQoBkB43KRg/MAkU/mYBkAcNBiAqOyn+cAwMICw5AAEAvAAAAbICvAAUACUBALAC" +
            "sAs/sAM8sAQ8sAmwDT+wCjywCzywEbAPP7ASPLATPDEwAQMGIyImNxMHBiMiJjc0Nzc2MzIWAa+uCBgHDwSeiAgLCgwDDL4KCQoMAqP9dhkMDQJOawgQCgIO" +
            "lggOAAABADcAAAInArwAMABHAbAjL7AkPLAlPLANsCz9sA48sA88ALAwsAs/sAA8sAE8sAI8sCqwM/2wKzywLDywH7APP7AgPLAhPLAQsDP9sBE8sBI8MTAh" +
            "ISImNzY2NwE3NzY3NjU0JiMiBgcGBgciJjc3NjY3NjMyFxYVFAcGBgcBMzIWBwYGAXb+1QoKAgEEAgGCEAwKBQQ7LCJGIAUMCgsLAgUONhYuNUcsHwYGGxz+" +
            "o/wJDAIDEREKBAYCAZ8UEhISDBAoNiguCAYCDgoKHDINGzAjLxUVFzId/ogQCQkQAAEAMgAAAd4CvAA7AGoBsAIvsAM8sAQ8sCU8sBewKf2wGDywGTwAsAqw" +
            "Cz+wCzywDDywDTywELAz/bARPLASPLATPLAvsA8/sDA8sDE8sDI8sCmwM/2wKjywKzywLDywGi+wGzywHDywHTywILAz/bAhPLAiPDEwARYWFRQHBwYGBgYj" +
            "IyI3NjYzMzI2Nzc2NTQmIyMiNzY2MzI2Nzc2NTQmIyMiNzY2MzMyFhUUBwcHBwYGAXUXGgUbCCczPR99GQcBEQ19KkoLGwQqIxkaBwIRDSpKCw0EKiNkGQcB" +
            "Eg1kND8GDQgGDSIBfw00Hw8WZB82KRgZBRQ6KmQMDx8qGQUUOioyDA8fKhkFFD8vExUyGgoYJgAAAQBeAAABwQK/ACUAMgEAsAuwCz+wDDywDTywHrBA/bAB" +
            "PLACPLADPLAfPLAQL7AHPLAIPLAJPLARPLASPDEwAQczMhYHBgYjIwcGIyImNzcjIiY3NxM2Nzc2FgcHAzM3NjYzMhYBgyFMCQoCAhEMTCEIGAcPBCGvCwoD" +
            "AeoHBhEKCwIB3JAhAhQKCQ0BRn4QCQkQfRkMDX0OCgYB9AwDBQMTCAb+Kn4IEAwAAAEAMgAAAhUCvAAsAGQBsCkvsCo8sCs8sBOwKf2wFDywFTwAsAWwCz+w" +
            "BjywBzywCDywC7Az/bAMPLANPLAOPLAcsA8/sB08sB48sB88sCOwM/2wJDywJTywFi+wFzywGDywGTywJrAz/bAnPLAoPDEwJQcGBgYGIyMiNzY2MzMyNjc3" +
            "NjY1NCYjIyI3EzYzMzIWBwYGIyMHMzIWFRQGAaEbCCczPR99GQcBEQ19KkoLGwEDKiN9GQZRBhr6CQsCAhIM4UNkND8C+mQfNikYGQUUOipkBw0GICoYAS0Z" +
            "EAkJEPpAMAkTAAACAFUAAAHjAr4AEAA6AFwBsDcvsDg8sDk8sAOwKv2wBDywBTywKi+wKzywLDywDbAp/bAOPLAPPACwM7ALP7A0PLA1PLA2PLAGsDP9sAc8" +
            "sAg8sAk8sCcvsCg8sCk8sBCwM/2wADywATwxMAEjBwYVFBYzMzI2Nzc2NTQmBTc2NzY3NzYWBwYGBwcGBgcGBgcGBgczMhYVFAYHBwYGBgYjIyImNTQ2AViW" +
            "NgMqIjIqSgsbBCr+3zwaT1J0CwoJAgIJCzAKFwoTJxQaLwmVNT4CAxsIJzM9HzIyQQMBXsgMDCAsOipkDA8fKsjeZ1ldKQICEwkHCgUUBA8HDSIWHUwgPzAJ" +
            "FApkHzYpGEIwCREAAAEAzP/8Ak0CvAAWACgBALATsA8/sBQ8sBU8sBY8sA2wOv2wDjywDzywExCwCrAz/bALPDEwAQcBBgcHBiY3NwEjBwYjIiY3NzYzITIC" +
            "RgL+uwENDwoMAgIBNvQNBxkHDwQUBhoBLRkCpQf9dgQLBQQTCQYCbDIYDAxLGQADAFUAAAIQAr8AKAA8AFAAhAGwPy+wQDywQTywJrAp/bAnPLAoPLAqPLAJ" +
            "L7AKPLALPLBJsCr9sEo8sEs8sCwvsC08sC48sB+wKv2wEi+wEzywFDywNrAq/bA3PLA4PACwBbALP7AGPLAHPLAIPLBMsDP9sE08sE48sE88sEIvsEM8sEQ8" +
            "sEU8sDmwM/2wOjywOzwxMCUHBgYGBiMjIiY1NDY3NzY2NyY1NDc3NjY3Nzc3NhYXFwcHBgcWFhUUJzc2NjU0JiMiBgcHBgYVFBYzMjYDNzY1NCYjIyIGBwcG" +
            "FRQWMzMyNgHTGwgnMz0fMjJBAwIbCzwtHgYNC0cvHBEQLUEFAQYNE0MXGg0NAgIqIipLCw0BAykjKUw6GwQqIzIpSwsbAyoiMipK+mQfNikYQjAJEQpkJkYZ" +
            "IC0TFTIqTxIHAwEDOCcaIDJHLg00Hw/kMgcNByApOioyBw0HICk5/s1kDA8fKjspZAwMICw6AAIAmv/+AigCvAAQADYAXAGwJy+wKDywKTywDbAr/bAOPLAP" +
            "PLADL7AEPLAFPLA0sCn9sDU8ALAkL7AlPLAmPLAQsDP9sAA8sAE8sC+wDz+wMDywMTywMjywBrAz/bAHPLAIPLAJPLAzPDEwATM3NjU0JiMjIgYHBwYVFBYl" +
            "BwYHBgcHBiY3NjY3NzY2NzY2NyMiJjU0Nzc2NjY2MzMyFhcVBwEmljUEKiMyKkoLGgMqAR87HU1RdAsIDAMFKRYsEioTGi8IlTQ/BhoIJzQ9HzIrQgUBAV7I" +
            "DA8fKjoqZA4LICvI3mpWXSkCAhAMEBAKGgwjFh5LID8vExVkHjcpGDIqGhAAAgBlAK8A3wHbAAsAFwAEAQAxMBMiBgcGFjMyNjc2JgciBgcGFjMyNjc2JskM" +
            "EQEDCgoMEgMCDUwMEAIDCQsMEgMCDQHbEgcLDhAJCRD6EgcLDhAJCRAAAAIAKv+cAN0BMQANABkABAEAMTAXNzc2JiMiBwcHBhYzMhMiBgcGFjMyNjc2Jl0z" +
            "AwURCBEMMwMCCgsReg0TAQMLCwwRAgIKUGMHCg4TYwgFEwGVEgcLDhAJCRAAAQB4AGQByQGQABcABAEAMTA3FxYHBgYjIicnJic1JjY3JTYzMhYHBgfLsQwD" +
            "AxILCATYBgIBDwYBHAUHCQsDAhL6ZgkNCw8CfgQEDgcNAn4CEAoKDAACAEgAlgGhAV4ADQAbADgBALAbL7AOPLAPPLAQPLAUsDP9sBU8sBY8sBc8sA0vsAA8" +
            "sAE8sAI8sAawM/2wBzywCDywCTwxMAEjIiY3NjYzMzIWBwYGByMiJjc2NjMzMhYHBgYBfvoKCgMBEgz6CQwCAhM0+goKAwESDPoJDAICEwEsDgsFFBAJCRCW" +
            "DgsFFBAJCRAAAQBSAGQBpgGQABYABAEAMTAlBQYjIiY3Njc3JyY3NjYzMhcXFgcGBgGN/uQECAkKAgET6bMLAwMRCwgE2A0EAgnkfgIRCQgOZmYIDgsPAn4H" +
            "DwQOAAACALQAAAIQArwALgA6AEcBsC0vsBewKv2wGDywGTwAsDqwCz+wLzywMDywNLAz/bA1PLA2PLAosA8/sCk8sCo8sCs8sBqwM/2wGzywHDywHTywLDwx" +
            "MAEHBgYHBgcHBwcGIyImNzc2Njc2Njc3NjU0JiMjIgcGBiMiJjc2NjY2MzMyFhcXASImNzY2MzIWBwYGAgoGDlY7CxEJBioGGgYQBCkJNCIiQAoGBCojMhgY" +
            "ECMPBREDBCQuLg8yK0IFAf64DAgDAREMBw4CAxECJhkzUhADDQ4OnRkLDpsgNwgIOCUYDA8fKgoGIg0MERsUCzIqGv26DgsFFA4LCRAAAAIAhP/+A1gCvABV" +
            "AGIAngGwRy+wSDywSTywL7Aq/bAwPLAxPLBTL7BUPLBVPLAjsCr9sCQ8sCU8ALBCsAs/sDSwNf2wNTywNjywTrAPP7BPPLBQPLAosDP9sCk8sCo8sAovsAM8" +
            "sAQ8sAU8sAY8sAs8sAw8sA08sF6wM/2wGzywHDywHTywHjywXzywYDywYTywFC+wFTywFjywFzywV7Az/bATPLBYPLBZPDEwAQYHBiMjIiYnBgYjIyImNTQ3" +
            "NzY2MzMyBwMGFjMzMjY2Njc2NTQmJiYjIgYGBgcGFRQWFhYzMjY3NzIWBwYGBgYHBwcGJiYmNTQ3NjY2NjMyFhYWFRQFEyMiBgcHBhYzMzI2A0wWPj5MIQ8d" +
            "CQonElAdIwNACj4jjBoHUAQODiEbMyofCAohPFU0PnloTRAKHzlRMj1VLgYLEQQDGCInEjVAPF9DJAwTWnmOSDxjRyb+uEl0Ch0EQAQODlAPGwFeVjo9DA0J" +
            "ECUbCwrwIzIZ/tQOFRorOB4lJzBSPCIwUW0+JCcvUT4jDxQBCBAJEQ4KAggCAihHYTcsLUh/YDcoRl84K6YBExUO8A4VFAACADUAAAHJArwAFQAYAEgBsAwv" +
            "sA08sBewK/2wFDywFTywDBAAsBUvsAA8sAE8sBawM/2wFzywA7ALP7AEPLAFPLARPLASPLATPLAKsA8/sAs8sAw8MTA3IwcGIyImNzcBNjMyFRMHBgYjIic1" +
            "JzMDywJiChMKCwMDAVsMExEDAgITChIBsrIByLUTDgsHAoUXF/17CAgQE7UyAUoAAAMAMgAAAhACvAALABcAMgByAbAqL7AGPLArPLAsPLATsCr9sBQ8sBU8" +
            "sAcvsAg8sAk8sCKwKv0AsDKwCz+wGDywGTywGjywDbAz/bAOPLAPPLAdsA8/sB48sB88sCA8sAqwM/2wADywCzywITywFi+wDDywFzywAbAz/bACPLADPDEw" +
            "AQczMjY3NzY1NCYjAwMzMjY3NzY1NCYjAyMiNxM2MzMyFhcXBwcGBgcWFhUUBwcGBgYGARJDfSlLCw0EKiPNUZYpSwsbAyoiXq8ZB64GGpYrQgUBBg0KKiMX" +
            "GwUbCCg0PQKK+jspMgwPHyr+1P7UOStkDAsfLv6iGQKKGTIqGiAyJTcZDjUfDxRkHTYqGQABAFUAAAIVArwAJABQAbADL7AEPLAFPLAasCn9sBs8sBw8ALAk" +
            "sAs/sAA8sAE8sAI8sB2wM/2wHjywHzywIDywC7APP7AMPLANPLAOPLASsDP9sBM8sBQ8sBU8MTAhIyImNTQ3EzY2NjYzMzIWBwYGIyMiBgcDBgYVFBYzMzIW" +
            "BwYGAUV9MkEFawgnND0ffQkLAgISDH0pSgxrAgIqI30JDAIDEUMwDxQBkB43KRgQCQkQOSv+cAcNBiAqEAkJEAACADIAAAIoArwAEgAfAEoBsA8vsBA8sBE8" +
            "sBawKf2wFzywGDwAsAWwCz+wBjywBzywCDywHLAz/bAdPLAePLALsA8/sAw8sA08sA48sBmwM/2wGjywGzwxMAEDBgYGBiMjIjcTNjMzMhYVFAYDEzY2NTQm" +
            "IyMDMzI2AiNrCCczPR+vGQeuBhqvND4CoGsBAysilqGWKUsCJv5wHzYpGBkCihk/MAkU/mYBkAcNBiAq/ag5AAABADIAAAIVArwAHgBKAQCwCLALP7AJPLAK" +
            "PLALPLACsDP9sAM8sAQ8sA6wDz+wDzywEDywETywFbAz/bAWPLAXPLAeL7AAPLABPLAYsDP9sBk8sBo8MTABIwMzMhYHBgYjIyI3EzYzMzIWBwYGIyMHMzIW" +
            "BwYGAUB+UeIJCwIDEAz6GgeuBhv6CQoCAhEM4kN+CQoCAhABXv7UEAkJEBkCihkQCQkQ+hEJCQ8AAQA1AAACFQK8ABkAPAEAsAcvsAg8sAk8sAGwM/2wAjyw" +
            "AzywEbAPP7ASPLATPLAUPLAYsDP9sAA8sBk8sAuwCz+wDDywDTwxMAEHMzIWBwYGIyMDBiMiJjcTNjMzMhYHBgYjARJD4QkLAgIRDOFXCBgHDwSuBhr6CQsC" +
            "AhIMAor6EQkJD/67GQwNAooZEAkJEAABAFUAAAJHArwALABkAbAGL7AHPLAIPLAdsCr9sB48sB88ALACsAs/sAM8sAQ8sAU8sCCwM/2wITywIjywD7APP7AQ" +
            "PLARPLASPLAWsDP9sBc8sBg8sBk8sCkvsCo8sCs8sCw8sCOwM/2wJDywJTwxMAEDBiMjIiY1NDY3EzY2NjYzMzIWBwYGIyMiBgcDBhUUFjMzEyMiJjc2NjMz" +
            "MgH0XQcZrzJBAwJrCCc0PR+vCQsCAhIMrylLC2sDKiKWUUoMCwMCEg1jGgF2/qMZQjAJEQoBkB43KRgQCQkQOyn+cAwMICwBLA4KBhQAAAEANQAAAkgCvAAd" +
            "ADoBALAAL7ABPLAPsDP9sBA8sBmwDz+wBDywBTywBjywGjywGzywErALP7AKPLALPLAMPLATPLAUPDEwEzMTNjYzMhYHAwYjIiY3EyMDBiMiJjcTNjYzMhYH" +
            "z/pKAhUKCQsDrggXBxAEV/pXCBgHDwSuAhQKCQwDAZABEwgRDQz9dhkMDQFF/rsZDA0CiggRDQwAAQA1AAABHAK8AAwAGgEAsAKwCz+wAzywBDywCbAPP7AK" +
            "PLALPDEwAQMGIyImNxM2NjMyFgEZrggYBw8ErgIUCgkMAqP9dhkMDQKKCBENAAABADIAAAHkArwAFgArAQCwBbALP7AGPLAHPLAIPLALsDP9sAw8sA08sA48" +
            "sBOwDz+wFDywFTwxMAEDBgYGBiMjIjc2NjMzMjY3EzY2MzIWAeGNCCczPR9LGQcBEQ1LKUsLjQIUCgkMAqP98x82KRgZBRQ7KQINCBENAAEANQAAAkgCvAAi" +
            "ACkBALADsAs/sAQ8sAU8sB88sCA8sBGwDz+wCjywCzywDDywEjywEzwxMAEHBwYjIiY3EzY2MzIWBwMBNjMyFgcGBwcTFQYUBwYGIycnAR1xQQgYBw8ErgIU" +
            "CgkMA1cBWwoMCQwCAQjxTAEBAhQKCgcBem/yGQwNAooIEQ0M/rsBVAoPCgUK7P58BwEDAQoOAwsAAQAyAAABNQK8ABEAKAEAsBGwCz+wADywATywAjywC7Az" +
            "/bAMPLANPLAGsA8/sAc8sAg8MTAhIyI3EzY2MzIWBwMzMhYHBgYBE8gZB64CFAoJDAOorwkMAgMRGQKKCBENDP2PEAkJEAABADUAAAKsAsAAIAAYAQCwArAL" +
            "P7ADPLAEPLAPPLAQPLARPDEwAQMGIyImNxMHBiMiJycDBiMiJjcTNjYzMhYXEwE2MzIWAqmuBxoHDgSW3QwOCwZWlgcZCA4ErgMRCggHBGUBABANCQkCov14" +
            "GgwOAjD5Dw/5/dAaDQ0CiA4QBgr+3gEiEBAAAQA1AAACSAK8ABsAKQEAsAmwCz+wAzywBDywCjywCzywGLAPP7AQPLARPLASPLAZPLAaPDEwAQMGBiMnJwMD" +
            "BiMiJjcTNjYzMhYXExM2NjMyFgJFrgIRDAwHapAIGAcPBK4CFAoGCwJpkAIVCgkLAqP9dgcSAwsCJP3nGQwNAooIEQYI/dwCGQgRDQACAFUAAAIoArwAGQAu" +
            "AGQBsAkvsAo8sAs8sCewKv2wKDywKTywFi+wFzywGDywHbAp/bAePLAfPACwBbALP7AGPLAHPLAIPLAqsDP9sCs8sCw8sC08sBKwDz+wEzywFDywFTywILAz" +
            "/bAhPLAiPLAjPDEwAQMGBgYGIyMiJjU0NjcTNjY2NjMzMhYVFAYDEzY2NTQmIyMiBgcDBhUUFjMzMjYCI2sIJzM9HzIyQQMCawgnND0fMjQ+AqBrAQMrIjIp" +
            "SwtrAyoiMilLAib+cB82KRhCMAkRCgGQHjcpGD8wCRT+ZgGQBw0GICo7Kf5wDAwgLDkAAgA1AAACKQK8AA4AJABNAbAdL7AePLAKsCr9sAs8sAw8ALAkL7AP" +
            "PLAQPLABsDP9sAI8sAM8sBiwDz+wGTywGjywGzywDbAz/bAAPLAOPLASsAs/sBM8sBQ8MTABAzMyNjY2Nzc2NjU0JiMDIwMGIyImNxM2MzMyFhcVBwcGBgYG" +
            "ARJQlhQpIhoGGgEDKyJelkkHGQgOBK4GGq8sQAcBHwkmND0Civ7UEBolFWQHDQYgKv6i/u4aDQ0CiBozKRoQdB83KBgAAgBVAAACKAK8AB0ARABqAbAvL7Aw" +
            "PLAxPLAXsCr9sBg8sBk8sDwvsD08sD48sA2wKf2wDjywDzwAsCywCz+wIzywJDywJTywLTywLjywGrAz/bAbPLAcPLAdPLA4sA8/sDk8sDo8sDs8sBCwM/2w" +
            "ETywEjywEzwxMCUnJjc2NjMyFxc3EzY2NTQmIyMiBgcDBhUUFjMzMjcXFgcGBiMiJycGBgcHByMiJjU0NjcTNjY2NjMzMhYVFAYHAwcGBgFgWAYCAxMLBQlN" +
            "BmsBAyojMilLC2sDKiIyMGklBgIDFAoFCSESNBgQETIyQQMCawgnND0fMjM/AgNwBgEHWHgICAoQCGoOAZAHDQYgKjsp/nAMDCAsLjYJBwoQCCwSGgQDAUIw" +
            "CREKAZAeNykYQDAJEwr+Xg4CCwAAAgA1AAACKAK8AAwALQBfAbAkL7AlPLAmPLAIsCn9sAk8sAo8ALABL7ACPLADPLAXsDP9sA08sA48sBg8sC08sCCwDz+w" +
            "ITywIjywIzywC7Az/bAAPLAMPLAasAs/sBM8sBQ8sBU8sBs8sBw8MTABAzMyNjc3NjY1NCYjAyMTFgcGBiMiJwMjAwYjIiY3EzYzMzIWFRQGBwcGBgYGARJQ" +
            "lihLDBoBAysiXgZTAgMCFAoLBltWSQgYBw8ErgYarzQ+AgMaCCc0PQKK/tQ5K2QHDQYgKv6i/voGCAoODAEg/u0ZDA0Cihk/MAkUCmQfNikYAAABAEAAAAI9" +
            "ArwAQwBHAQCwH7ALP7AgPLAhPLAiPLAnsDf9sCg8sD+wDz+wQDywQTywQjywCLAz/bAJPLAKPLALPLAfELArsDP9sCw8sC08sC48MTABFhYGBiMnJiYjIyIG" +
            "BgYHBwcXFhYXFxYXFxUHBwYHBiMjIicnNzY2MxcWFjMzMjY2Njc3NiYnJyYmNTQ3Njc2MzMyFgI4BAEGDwoNFh4cSRUqIhkFBAEBAQkFoxADAQEEEDQ5QUk/" +
            "KQcBARYIDRYeG0kUKSMaBQQECgijCgwFETQ5QkkZOwKZAw8QDQUJEhAbJRQUCggHEQnfFhwLEwwOPiouJAgMCBEFCBIQGyUUEg0bDd8NJRUPFD0rLhIAAQDL" +
            "AAACRwK8ABQAMQEAsAawDz+wBzywCDywCTywAbAz/bACPLADPLANPLAOPLAPPLARsAs/sBI8sBM8MTA3EyMiNzY2MyEyFgcGBiMjAwYjIibPp30ZBwESDQEt" +
            "CQoCAhEMfqcIGAcPGQJxGQUUEAkJEP2PGQwAAQBVAAACSAK8ACQASAGwCS+wCjywCzywFrAq/bAXPLAYPACwBbALP7AGPLAHPLAIPLAZsDP9sBo8sBs8sBw8" +
            "sCGwDz+wEDywETywEjywIjywIzwxMAEDBgYGBiMjIiY1NDY3EzY2MzIWBwMGFRQWMzMyNjcTNjYzMhYCRY0IJzM9HzIyQQMCjQIUCgkMA40DKiIyKUsLjQIV" +
            "CgkLAqP98x82KRhCMAkRCgINCBENDP3zDAwgLDkrAg0IEQ0AAAEA5QAAAnoCvgATACgBsAUvsAY8sAk8sA2wK/0AsAOwCz+wBDywBTywCrAPP7ALPLAMPDEw" +
            "AQcBBiMiNQM3NjYzMhcTATY3NhYCdgP+pA0REgIBARQKDwQCASwECA4aAqIG/XoWFgKGBwkPE/3UAiwHBgkLAAABALYAAANEArwAHwApAQCwCbALP7AEPLAF" +
            "PLAKPLALPLAdsA8/sBE8sBI8sBM8sB48sB88MTABBwEGByInAwMGIyInJxM3NjYzMgcDEzYzMhcTEzYzMgM+Av7WCRUQAhnjDhACCwUwAQIUCRUCKdgOEAsG" +
            "GP8JFRgCpAb9ehUDFQF7/oUVBhIChgYIEBT91wFoFRX+mAIpFAAAAQA2AAACewK9ACQALAEAsBWwCz+wDzywEDywETywFjywFzywA7APP7AEPLAFPLAhPLAi" +
            "PLAjPDEwARMTNjMyFgcGBwMTFgcGBiMiJwMDBiMiJjc2NjcTAycmNjMyFgEaTOYKDwsLAwIE/VUCAwIVCg8BTuQLDwsLAgIDA/xUAQEYCggHArD+5AEcDQ8K" +
            "Bgb+xv7IBggKDg4BHP7kDg4KAwcEATgBOgwGEwcAAAEA5QAAAnsCvAAXACMBALAUsAs/sBU8sBY8sAuwDz+wBTywBjywBzywDDywDTwxMDcTAyc0NjMyFxMT" +
            "NjMyFgcGBwEDBiMiJulVVgEXCgwGTOYKDwsLAwEF/v5VBxoGDxkBPwE/DQUTDf7kARwNDgoFCP7B/sEZDAAAAQAyAAACTwK8ABkANgEAsAiwCz+wCTywCjyw" +
            "CzywArAz/bADPLAEPLAVsA8/sBY8sBc8sBg8sA+wM/2wEDywETwxMAEHASEyFgcGBiMhIjc3NwEhIiY3NjYzITIHAkUE/j8BBQkNAgMSDP7UGgUDBgHA/voM" +
            "CQMCEQ0BLBsGAp0F/ZoQCQkQFAsFAmYOCwUUFAABACX/zgFzAu4AFQA2AQCwD7ALP7AQPLARPLAVsDP9sAA8sAE8sAI8sAywDz+wDTywDjywBbAz/bAGPLAH" +
            "PLAIPDEwFyMiNxM2MzMyFgcGBiMjAzMyFgcGBolLGQbJBxlLCQsCAhEMMrwyCQwDAhEyGQLuGRAJCRD9RA8KCRAAAAEBAP+XAeEDGwANAAQBADEwARMHFAYj" +
            "IicDNzY2MzIBM64BGAgQAq4BARUKDwMM/K4LCw0PA1ILCQ8AAAEAD//OAV8C7gAVADYBALAJsAs/sAo8sAs8sAKwM/2wAzywBDywBTywDLAPP7ANPLAOPLAS" +
            "sDP9sBM8sBQ8sBU8MTABAwYjIyImNzY2MzMTIyImNzY2MzMyAVjJBhlLBw8DAhENMrwyDAkCARINSxkC1f0SGQ4LBxICvA4LBRQAAQD/Au4B/gNUABwABAEA" +
            "MTABFgcGBiMiJicnJiMiBgcGIyImNzY2Nzc3Nzc2FgH7AwMCEwsNEg0UCA4YKxcKDAoMAwQuFw4WERMjOAMWBwkJDx4ICAQSFgoOCxEfCwYGAwECIgAAAf/l" +
            "/5wBg//OAAMAEgEAsAEvsAI8sAOwM/2wADwxMAUHITcBgw7+cA4yMjIAAAIAQ//+Ad4B9AAMACgAPAEAsBewCz+wEzywGDywGTywGjywCLAz/bAJPLAKPLAL" +
            "PLAisA0/sCM8sCQ8sCU8sAGwM/2wAjywAzwxMCUTIyIGBwMGFjMzMjYXFgcGBiMnJiYnBiMjIiY1NDY3EzY2MzMyBwMGAUFelhUlBlAGFRVkFSVMEQYCEgsH" +
            "Cw8JJi9kIyoDAVALSSuwGAdkCmQBXh0V/tQVHR0fBhIKEAIDDxAiKSAHDQcBLCY+Gf6JIQACADIAAAHNArwACQAfAD4BALAVsAs/sBY8sBc8sBg8sAKwM/2w" +
            "AzywBDywHLAPP7AdPLAePLAJsEL9sAA8sAE8sAuwDT+wDDywDTwxMAEjAzMyNjcTNiYnBzMyFhUUBgcDBgYjIyI3EzY2MzIWAXOWbJYVJgVQBhVvL5YjKgMB" +
            "UAtJK68ZB64CFAoJDAHC/nAeFAEsFR3hrykgBw0H/tQpOxkCiggRDQABAEkAAAHfAfQAIAA8AQCwILALP7AAPLABPLACPLAZsDP9sBo8sBs8sBw8sAqwDT+w" +
            "CzywDDywDTywEbAz/bASPLATPLAUPDEwISMiJjU0NjcTNjYzMzIWBwYGIyMiBgcDBhYzMzIWBwYGAUWvIyoDAVALSSuvCQsCAhEMrxUlBlAGFRWvCQwCAxEp" +
            "IAcNBwEsJj4QCQkQHRX+1BUdEAkJEAACAEkAAAIWArwACQAfAD4BALAUsAs/sBU8sBY8sBc8sAiwM/2wADywCTywH7ANP7AKPLALPLABsDP9sAI8sAM8sA6w" +
            "Dz+wDzywEDwxMCUTIyIGBwMGFjMTMzc2NjMyFgcDBiMjIiY1NDY3EzY2ATlslhUmBVAGFRV5li8CFAoJDAOuBxmvIisDAVALSjIBkB4U/tQVHQHCrwgRDQz9" +
            "dhkqIAYNBwEsKjoAAAIASQAAAc0B9AAJACoATQEAsBWwCz+wFjywFzywGDywDrAz/bAPPLAQPLARPLAgsA0/sCE8sCI8sCM8sAWwM/2wBjywBzywCDywKi+w" +
            "CjywCzywAbAy/bACPDEwEwczNzYmIyMiBhcjBwYWMzMyFgcGBiMjIiY1NDY3EzY2MzMyFhUUBgcHBs8iyCIGFRVkFSWr4CEGFRWuCQ0CAxIMriMqAwFQC0kr" +
            "ZCMqAwEoBwGQfn4VHR3EfRUdEAkJECkgBw0HASwmPikgBw0HlhkAAQBmAAABsQK8ACcAUwEAsAGwDT+wAjywAzywFTywFjywFzywB7Az/bAIPLAJPLAQPLAR" +
            "PLASPLAcsA8/sB08sB48sB88sCOwM/2wJDywJTywJjywC7ALP7AMPLANPDEwAQczMhYHBgYjIwMGIyImNxMjIjc2NjMzNzY2NjYzMzIWBwYGIyMiBgE2G0sJ" +
            "DAICEgxLcggYBhAEchgaBwESDRgbBRojKRUYCQwCAhMMGBUmAlhkEAkJEP5XGQsOAakZBRRkFCUbEBAJCRAdAAACAAD/OAHkAfQACQAnAE8BALAcsBg/sB08" +
            "sB48sB88sCOwM/2wJDywJTywJjywFbANP7AWPLAXPLAYPLACsDP9sAM8sAQ8sAuwCz+wDDywDTywCbAz/bAAPLABPDEwNzMTIyIGBwMGFhc3IyImNTQ2NxM2" +
            "NjMzMgcDBgYjIyImNzY2MzMyNqOWbJYUJgZQBheBG5YiKwMBUAtKKq8ZBpsLSiqvBw4DAhENrxUlMgGQHRT+0xUdlmQqIAYNBwEtKToY/cAoPA0NBhIdAAAB" +
            "ADUAAAHNArwAHwA5AQCwHLAPP7AdPLAePLARsEL9sBI8sBM8sAGwDT+wAjywAzywCrALP7ALPLAMPLAVPLAWPLAXPDEwAQczMhYVFAYHAwYjIiY3EzYmIyMD" +
            "BiMiJjcTNjYzMhYBGS+WIyoDAWQIGAcPBGQGFRWWcggYBw8ErgIUCgkMAqOvKSAHDQf+iRkMDQF3FR3+VxkMDQKKCBENAAACADUAAAEcArwACwAZADABALAL" +
            "sA8/sAA8sAE8sAWwM/2wBjywBzywD7ALP7AQPLARPLAWsA0/sBc8sBg8MTABMhYHBgYjIiY3NjYHAwYGIyImNxM2NjMyFgEHBw4DAhENDAkDARMXeQISCwcQ" +
            "BHkCFAoJDAK8DgsJEA4LBRTg/j0HEgwNAcMGEgwAAAL/lP8gAR0CvQAJACEANAEAsBYvsBc8sBg8sBk8sA+wM/2wEDywETywEjywBLAPP7AFPLAGPLAJsDT9" +
            "sAA8sAE8MTATIjc2NjMyFgcGBwMGBgYGIyMiJjc2NjMzMjY3EzY2MzIW+RkGAxAOCwsCBzKfBRkjKhYaCAwDAhAMGhUoBZ8CFAoJDAKKGgoPEAkatP2wFCQd" +
            "EQ4LCRAfFQJQCBENAAEANQAAAeICvAAfAC4BALAMsAs/sAU8sAY8sAc8sA08sA48sBqwDT+wGzywHDywE7APP7AUPLAVPDEwAQcXFQYGIyInJwcHBiMiJjcT" +
            "NjYzMhYHAyU2MzIWBwYB08hZARYJDAVWRysIFwcQBK4CFQoJCwNvAQ4JCwkNAwEByqz4DgkPDOw8oxkMDQKKCBENDP5j5gkPCwgAAQBKAAABHAK8ABcAKwEA" +
            "sBewCz+wADywATywAjywELAz/bARPLASPLATPLAJsA8/sAo8sAs8MTAzIyImNTQ3EzY2MzIWBwMGFjMzMhYHBgawGiIqA5oCFAoJDAOaBhUVGgkLAgMQLCAM" +
            "DAI/CBENDP3BFR0QCQkQAAABADUAAAJjAfQAIgBFAQCwCrANP7ALPLAMPLANPLABsDP9sAI8sBs8sBw8sB08sB+wCz+wBDywBTywBjywFDywFTywFjywIDyw" +
            "ITywFLALPzEwJRMjAwYjIiY3EzYzITIWFRQGBwMGIyImNxM2JiMjAwYjIiYBAXKWcggYBw8EeAcZAUUiKwMBZAgYBw8EZAYVFWRyCBgHDxkBqf5XGQwNAcIZ" +
            "KSAGDgf+iRkMDQF3FR3+VxkMAAEANQAAAc0B9AAaADEBALATsA0/sBQ8sBU8sBY8sAmwM/2wCjywCzywArALP7ADPLAEPLANPLAOPLAPPDEwAQMGIyImNxM2" +
            "JiMjAwYjIiY3EzYzMzIWFRQGAclkCBgHDwRkBhUVlnIIGAcPBHgHGa8iKwMBkP6JGQwNAXcVHf5XGQwNAcIZKSAGDgAAAgBJAAABzQH0ABUAJQA8AQCwA7AL" +
            "P7AEPLAFPLAGPLAhsDP9sCI8sCM8sCQ8sA6wDT+wDzywEDywETywGbAz/bAaPLAbPLAcPDEwAQMGBiMjIiY1NDY3EzY2MzMyFhUUBgMTNiYjIyIGBwMGFjMz" +
            "MjYByVALSipkIyoDAVALSStkIisDg1AGFRVkFSUGUAYVFWQVJQGQ/tQqOikgBw0HASwmPikgBg7+zQEsFR0dFf7UFR0dAAACAAD/OAHNAfQACQAfAD4BALAf" +
            "sAs/sAo8sAs8sAGwM/2wAjywAzywFLANP7AVPLAWPLAXPLAIsDP9sAA8sAk8sA6wGD+wDzywEDwxMBMDMzI2NxM2JiMDIwcGBiMiJjcTNjMzMhYVFAYHAwYG" +
            "3WyWEygFUAYVFXmWLwIVCQkMA64HGa8iKwMBUAtKAcL+cB4UASwVHf4+rwkQDQwCihkqIAYNB/7UKTsAAAIASf84AeQB9AAJACEAPgEAsB6wGD+wHzywIDyw" +
            "CbBC/bAAPLABPLAXsA0/sBg8sBk8sBo8sAKwM/2wAzywBDywC7ALP7AMPLANPDEwNzMTIyIGBwMGFhc3IyImNTQ2NxM2NjY2MzMyBwMGBiMiJqOWbJYUJgZQ" +
            "BhdtL5YiKwMBUAYZIikVrxkHrgIVCQkMMgGQHRX+1BUd4a8qIAYNBwEsFCUbEBn9dgkQDQABADUAAAGdAfQAFgAoAQCwErANP7ATPLAUPLAVPLAIsDP9sAk8" +
            "sAo8sAywCz+wDTywDjwxMAEHBgYjIiYmJiMjAwYjIiY3EzYzMzIWAZ0BAhQKCQkLDw9kcggYBw8EeAcZfSIrAa8JCg4QFBD+VxkMDQHCGSYAAQBGAAAB1QH0" +
            "AD8AVQEAsBqwCz+wGzywHDywHTywKLAz/bApPLAqPLArPLA7sA0/sDw8sD08sD48sAuwM/2wDDywDTywDjywGhCwIrA4/bAjPLAkPLA7ELAEsDj9sAU8MTAB" +
            "FwcGBiMnIiYnJyYjIyIGBwYXFxYVFAcGBwYjIyInJzc2NjMyFhcWFjMzMjY3NiYnJyYmJzc0NDc2NzYzMzIWAdMCAQMSCwsFFAgVDApFGioGCBGXFQQMJSgw" +
            "REsfAgEBFAsGCgEIJRpEGSsGAgIJlwcKAwECDCUoMEUkNwG4CAgJDwEhBQgDIxcaEp0TIxANKx8iPAgIBRMDBw4aIxcJGgmdBxUKGQULBCsfIh8AAAEAZwAA" +
            "AXsCvAAeAEIBALABsA0/sAI8sAM8sBY8sBc8sBg8sAewM/2wCDywCTywEDywETywEjywG7APP7AcPLAdPLALsAs/sAw8sA08MTABBzMyFgcGBiMjAwYjIiY3" +
            "EyMiJjc2NjMzNzY2MzIWAUsvTAkKAgIQDExyCBgHDwRyGAwJAgIRDRgvAhQKCQwCo68QCQkQ/lcZDA0BqQ4LBRSvCBENAAABAEkAAAHhAfQAHAAxAQCwArAL" +
            "P7ADPLAEPLAFPLAUsDP9sBU8sBY8sBmwDT+wDTywDjywDzywGjywGzwxMAEDBiMjIiY1NDY3EzY2MzIWBwMGFjMzEzY2MzIWAd14BxmvIyoDAWQCFAoJDQRk" +
            "BhUVlnICFAoJDQHb/j4ZKSAHDQcBdwgRDQz+iRUdAakIEQ0AAAEAsP//AeQB9AAVACgBsAYvsA2wLv0AsAKwCz+wAzywBDywEbANP7AKPLALPLAMPLASPDEw" +
            "AQMGIyImJwM3NjYzMhcTEzY3MgcGFAHa9AwSCAkBBgICFAoNBQTGCBQaBgIB1P5BFgkNAb8IBhIS/pYBag8DGAMEAAEAnAAAAqgB9AAgADQBsAwvsA08sBSw" +
            "MP0AsAOwCz+wBDywBTywCjywCzywHbANP7ARPLASPLATPLAePLAfPDEwAQcDBiMiJwMDBwciJjUTNzY2MzIXAxM2MzIXExM2MzIWAqYD3AoUEAMZsg4PBwsU" +
            "AgITCw8DEKgMEQoIGLIJFAoMAdwG/kIYFAEc/uQPBQ0LAb4GCQ8U/pcBDRQU/vMBaRQOAAABADb//AHgAfgAJAAdAQCwBrALP7AHPLAIPLANPLAYsA0/sBk8" +
            "sBo8MTABBxcWBwYGIyInJwcHBwYmNzY2NzcnNzQ2MzIXFzc3NzYWBwYGAdewPgIDAhQKDgQ1mQsNCwsCAgMCsD4BFgoOBDWYDA0LCwICAwHP1dUGBwoODbm5" +
            "CQQEFAgDBwPV1g0JDw26uQkEBBQIAwcAAAH///84Ad8B9AAeADkBsAEvsAiwL/0AsBOwGD+wFDywFTywFjywGrAz/bAbPLAcPLAdPLAFsA0/sAY8sAc8sAw8" +
            "sA08MTAXNwM3NjYzMhcTEzY3MhYHBwEGBiMjIiY3NjYzMzI2bkcGAgEUCwwGBcUHFgoLAgT+wRBCIhIHDgMCEQ0SECFxhQHACAkPEv6QAXAPAw4KCP2uICoO" +
            "CwcSFAABADAAAAHmAfQAGAA2AQCwB7ALP7AIPLAJPLAKPLABsDP9sAI8sAM8sBOwDT+wFDywFTywFjywDrAz/bAPPLAQPDEwAQEzMhYHBgYjIyI3NjcBIyI3" +
            "NjYzMzIHBgHX/qzPCQwCAxEM+hsFAwcBVM8aBwESDfobBQMBz/5jEAkJEBQICQGdGQUUFAgAAAEAbv/OAZIC7gAvAEQBALAgsAs/sCE8sCI8sCawM/2wJzyw" +
            "KDywErAPP7ATPLAUPLAMsDP9sA08sA48sC8vsAA8sAE8sAWwM/2wBjywBzwxMBMiJjc2NjMyNjcTNjYzMhYHBgYjIgYHAwYHBxcWBwMGFjMyFgcGBiMiJjU0" +
            "NxM2JqMMCQMBEQ0IGwJKCDgfCQsCAhEMCBYCSgUNGA4HBkkBCAsJDAIDEQwaIANJAw8BRQ8KBRQPCgETHywQCQkQEAn+7RQMEhIKFv7uBhQOCgkRHxgKCgET" +
            "CRAAAQA1AAABHAK8AAwAGgEAsAKwCz+wAzywBDywCbAPP7AKPLALPDEwAQMGIyImNxM2NjMyFgEZrggYBw8ErgIUCgkMAqP9dhkMDQKKCBENAAABAA7/zgE5" +
            "Au4ALABEAQCwDLALP7ANPLAOPLAGsDP9sAc8sAg8sBqwDz+wGzywHDywH7Az/bAgPLAhPLAsL7AAPLABPLAmsDP9sCc8sCg8MTATIgYHAwYGIyImNzY2MzI2" +
            "NxM2NzcnJjcTNiYjIjc2NjMyFgcDBhYzMhYHBgbxCxcDSQc5HwgOBAIQDQsSA0kGDRgOCAZKAgoKGgcCEQ0fIAhKAQsNCQwCAhIBRRAJ/u0bMA0NBhIQCgES" +
            "FgoSEgoWARMIERkFFCwf/u0HEhAJCRAAAAEAcgDIAdYBLAAdADsBALABL7ACPLADPLAYsDb9sBk8sBo8sAUvsAY8sAc8sAw8sBU8sBY8sBc8sBw8sBCwM/2w" +
            "ETywEjwxMCUGIyInJiMiBiMiJjc2NjY2MzIWFhYzMjYzMhYHBgHEMDIxIRYhFisRBw4DAx0jJAoWIh4fFBcsEAkLAgPmHh4UGhAKDRMMBhASEBoQCg0AAv/+" +
            "/5cBBQAtAA0AGwAEAQAxMBc3NzYmIyIHBwcGFjMyNzc3NiYjIgcHBwYWMzIzNAMEEAgTCjQDBA4KD6QzBAURCBMKNQICCwsPVmQHCw0TZAcJDxNkBwsNE2QH" +
            "CQ8AAwAyAAABmAAyAAoAFgAiAD4BALAcsAs/sAU8sAY8sAc8sBA8sBE8sBI8sB08sB48sCKwM/2wADywATywCjywCzywDDywFjywFzywGDwxMDcyFgcGBiMi" +
            "NzY2MzIWBwYGIyImNzY2MzIWBwYGIyImNzY2WAkMAgMRDBkHARGiCQ0CAxIMCgoDARGiCQwCAxEMDAkDAhAyEAkJEBkFFBAJCRAOCwUUEAkJEA4LBRQAAQBx" +
            "AJYCbQFeADUAKgEAsAIvsAM8sAQ8sBU8sBY8sBc8sCOwM/2wDzywEDywETywJDywJTwxMCUGBiMiJicnJyYjIgYHBhYzMhYHBgYjIiY1NDY3NjYzMhcXFjMy" +
            "Njc2JiMiJjc2NjMyFhUUBgJpC0oqChgMvgkIBxUlBQYWFQkLAgISDCMqAwELSioaFL4KDhUkBgUVFQwJAwIRDSMqA/oqOgYIggQCHRUVHRAJCRApIAcNByo6" +
            "DoEHHRUVHQ4LBRQpIAcNAAAHAL8AAATGArwAFwAnAD0ATQBeAHQAhADGAbAwL7AxPLAyPLBXsCr9sFg8sFk8sGcvsGg8sGk8sH6wKv2wfzywgDywCi+wCzyw" +
            "DDywR7Aq/bBIPLBJPLByL7BzPLB0PLB2sCv9sHc8sHg8sDovsDs8sDw8sE+wK/2wUDywUTywFS+wFjywFzywP7Ar/bBAPLBBPACwBbALP7AGPLAHPLAaPLAb" +
            "PLAcPLBiPLBjPLBkPLBKsDP9sEs8sEw8sIE8sII8sIM8sDawDz+wIjywIzywJDywNzywODywIrAPPzEwJQYGBwYGIyImJyY1NDc2NzYzMhYXFhUUAwEGIyIm" +
            "NzY3ATYzMhYHBgUGBwYjIiYnJjU0NzY3NjMyFxYVFAYBNjU0JiMiBgcGFRQWMzI2ATY1NCYjIgYHBhUUFjMyNzYBBgcGIyImJyY1NDc2NzYzMhYXFhUUBzY1" +
            "NCYjIgYHBhUUFjMyNgNICCcdGTseGzASFwYTOTU9GzASGBj9wwoOCwsCAwUCPgoOCgwDAf6zEjszPhswEhcGEzkzQDgjGQQBIgQqIytIDAQpJCtJ/rQEKiMs" +
            "RwwEKiQpISgDDBE8Mj8bMBIXBhQ5Mz4bMBIYOQQqIytIDAQpJCtIliA7FhMSEhMYKxYYRSsmEhMZKRkB6v12DA4KCQUCigwOCgd3RSsmEhQYKxUYRSsmJhwn" +
            "Cxb+ZA0QICc4LA8PICY4AbwNECAnOCwNECAnGBz+oEQtJRITGCsWGEcpJhITGSkZFg0QICc3LQ8PICY4AAEAOQBfAa4BiwAlAAQBADEwExc3NjMyFgcGBwcX" +
            "FgcGBiMiJicnBwYjIiY3Njc3JyY3NjYzMhauT4gJCgoMAwILiE8GAwMTCwIHBk6JCwgKCwMCCohPBQMDEgsCBwGEbGwHDwoFDWtrCAoKDwQDbGwHDwoEDmtr" +
            "CQkKDwQAAAIAVv/OAfcC7gAPAFsAkQGwVi+wVzywWDywDbAo/bAOPLAPPLAwL7AxPLAyPLAFsCj9sAY8sAc8sBIvsBM8sBQ8sCuwKP2wLDwAsEqwCz+wSzyw" +
            "TDywTTywPrAz/bA/PLBAPLBBPLAksA8/sCU8sCY8sCc8sBewM/2wGDywGTywGjywPhCwRbA5/bBGPLBHPLAXELAfsDn9sCA8sCE8MTATFzY2NzY1NCcnBgYH" +
            "BhUUNycmNTQ3NjYzMzIWFwcGBiMiJiYmIyMiBgcHBxUXFhYHFRQHBgYHFxYWFRQHBgYjIyInNzY2MzIWFhYzMzI2Nzc2NDUnJyY1NDc2NthJIjIIBQxKITMJ" +
            "BU0WCgMLSSsyICgEAQEWCQoJCQ0PMgojCgkDewcKAQULQC0WBQUEC0soMkEMAQEVCwgJCw4OMhAeCQgCBXURBQw9AUCBETwgFA4ZFYAQOiIUDRbLJhAXCw4o" +
            "PCQgCgkPEBQQEBASDAjaChoQHg0RLE8ZJgoSCw0MJz1ECQUUEBQQEQ8SBQkCEM4dLBMULEwAAAMAMgAAAhUDUgAeACoANgBwAQCwCLALP7AJPLAKPLALPLAC" +
            "sDP9sAM8sAQ8sC0vsCE8sCI8sCM8sC48sC88sDOwNf2wJzywKDywKTywNDywNTywHi+wADywATywGLAz/bAZPLAaPLAOsA8/sA88sBA8sBE8sBWwM/2wFjyw" +
            "FzwxMAEjAzMyFgcGBiMjIjcTNjMzMhYHBgYjIwczMhYHBgYDNjYzMhYHBgYjIiY3NjYzMhYHBgYjIiYBQH5R4gkLAgMQDPoaB64GG/oJCgICEQziQ34JCgIC" +
            "EAsBFgoJDQMDFAoJDZcBFQsJDQMDFAoJDQFe/tQQCQkQGQKKGRAJCRD6EQkJDwHaBRUQCgoQEAoFFRAKChAQAAABAFUAAAJFArwALQBkAbAHL7AIPLAJPLAm" +
            "sCr9sCc8sCg8ALABsAs/sAI8sAM8sAQ8sCmwM/2wKjywKzywLDywEbAPP7ASPLATPLAUPLAXsDP9sBg8sBk8sBo8sCIvsCM8sCQ8sB2wM/2wHjywHzwxMCUG" +
            "IyMiJyYmNTQ2NxM2Njc2NjMzMhYVBiMjIgYHBzMyFhUGIyMHBhUUFjMzMhYBlwcZrz4gCwoDAmsIJRwcPhyvDAYHGa8pSwsorwwGBxivNgMqIq8MBxkZLA8j" +
            "EgoSCgGQHjYWFhYOCxk7KZYPCxjIDAwgLA4AAgB3AC4B7wHGABYALQAEAQAxMCUXFgcGBiMiJycmNzY3NzYzMhYHBgYHBRcWBwYGIyInJyY3Njc3NjMyFgcG" +
            "BgcBPU8EAwIVCgsFVQQCAQm1CwsJDAIBBAT+zU8EAwIVCgsFVQQCAQm1CwsJDAIBBAT6pAYJCRAKswcIBgmyCxAKBAcEo6QGCQkQCrMHCAYJsgsQCgQHBAAB" +
            "AHMAnwHCATsAEAAmAQCwDi+wDzywEDywArA+/bADPLAEPLAOELAGsDH9sAc8sAg8MTABBwYjIjc3ISImJzY2NzchMgG+IAYREwYa/u0JAwIBCgQJASUSASl3" +
            "ExNkCggECwICAAADAIAAAAHLAxsADAAZACUAQAEAsCIvsBU8sBY8sBc8sCM8sCQ8sBywNf2wDzywEDywETywHTywHjywArALP7ADPLAEPLAJsA8/sAo8sAs8" +
            "MTABAwYjIiY3EzY2MzIWJzY2MzIWBwYGIyInJjc2NjMyFgcGBiMiJgFkrggYBhAErgIUCgkMZwIUCwkNAwIUCwcJBZYCFAsJDQMCFQoLCwKj/XYZCw4CiggR" +
            "DVIFFQ8LChAHCwgFFQ8LChAPAAIAOAAZAbEBwgAMACoAUgEAsAwvsAA8sAE8sAI8sAWwM/2wBjywBzywCDywHS+wFDywFTywFjywHjywHzywIrAz/bAOPLAP" +
            "PLAQPLAjPLAkPLAiELAYsD/9sBk8sBo8MTAlIyI3NjYzMzIWBwYGAwczMhYHBgYjIwcGIyImNzcjIjc2NjMzNzY2MzIWAUz6GgcBEg36CQwDAhEFG2QJDAMC" +
            "EQxkGwYaBhAEG2QaBwIRDWQbAhQKCQwZGQUUEAkJEAGQZBAJCRBkGQsOZBkFFGQIEQ0AAQA1AAABHAK8AAwAGgEAsAKwCz+wAzywBDywCbAPP7AKPLALPDEw" +
            "AQMGIyImNxM2NjMyFgEZrggYBw8ErgIUCgkMAqP9dhkMDQKKCBENAAACADUAAAEcArwACwAZADABALALsA8/sAA8sAE8sAWwM/2wBjywBzywD7ALP7AQPLAR" +
            "PLAWsA0/sBc8sBg8MTABMhYHBgYjIiY3NjYHAwYGIyImNxM2NjMyFgEHBw4DAhENDAkDARMXeQISCwcQBHkCFAoJDAK8DgsJEA4LBRTg/j0HEgwNAcMGEgwA" +
            "AAEAsP84Aq0CvAAiADcBALAKsA8/sAs8sAw8sA08sBuwM/2wETywEjywEzywHDywH7AYP7AWPLAXPLAYPLAgPLAhPDEwFxMmJjU0Njc2NzYzMzIWBwYGIyMD" +
            "BgYjIiY3EyMDBgYjIia1fj5FAwQYQEdk3wkLAgISDC3cAhUJCQwD3WndAhQJCQ2vAdUGVDoNGw5bNTwPCQkR/McJEA0MAzn8xwkQDQABAHYBAACyATIACgAY" +
            "AQCwBS+wBjywBzywCrAz/bAAPLABPDEwEzIWBwYGIyI3NjadCQwDAhEMGgcBEgEyEAkJEBkFFAAABABJAAAB4wK8AAkAKgA2AEIAdQEAsBWwCz+wFjywFzyw" +
            "GDywDrAz/bAPPLAQPLARPLA5sA8/sC08sC48sC88sDo8sDs8sD+wNf2wMzywNDywNTywQDywQTywKi+wCjywCzywAbAz/bACPLAgsA0/sCE8sCI8sCM8sAWw" +
            "M/2wBjywBzywCDwxMBMHMzc2JiMjIgYXIwcGFjMzMhYHBgYjIyImNTQ2NxM2NjMzMhYVFAYHBwYDNjYzMhYHBgYjIiY3NjYzMhYHBgYjIibPIcghBhUVZBUl" +
            "rOEhBhUVrwkMAgMRDK8jKgMBUAtJK2QiKwMBKAeBARYKCQwCAxQKCQ2XARULCQwCAxQKCQ0BkH19FR0dxH0VHRAJCRApIAcNBwEsJj4pIAYOB5YZAcEFFRAK" +
            "ChAQCgUVEAoKEBAAAAMANQAAAy8CvAARAC0APAA9AQCwDLAPP7ANPLAOPLAiPLAjPLAkPLAqPLArPLAsPLAxsDP9sDI8sDM8sBuwCz+wFTywFjywHDywHTwx" +
            "MAEHBgYjIiY1NDc3NjYzMhYVFCcDBgYjJycDAwYjIiY3EzY2MzIWFxMTNjYzMhYXNzYmIyIGBwcGFjMyNzYDKygMSCskKQQoC0krJCnqrgITCwwHaZAIGAcP" +
            "BK4CFAoGCwJpkAIUCgkMiSgGFxQWIgcoBhMXDxYTAliWLDgmIA8Pliw4KCAPPv12BxIDCwIk/ecZDA0CiggRBgj93AIZCBEN7ZYWHBkZlhYcDA0AAAEASQAA" +
            "AeQB9AAqAE0BALAUsAs/sBU8sBY8sAywM/2wDTywDjywDzywILANP7AhPLAiPLAjPLAmsDP9sCc8sCg8sCk8sAcvsAg8sAk8sAGwM/2wAjywAzwxMBMHMzIW" +
            "BwYGIyMHBhYzMzIHBgcHByMiJicmJjU0NxM2NjMzMgcGBiMjIgbPIWQMCQMCEgxkIQYVFa8aBwMICw+vFRkLBwgEUAtKKq8ZBwIRDK8VJQGQfQ8KCRB9FR0Z" +
            "CQgGAg4QChUNDgwBLCo6GQkQHQAAAgBDAC4BuQHGABYALQAEAQAxMCUHBiMiJjc2Njc3JyY3NjYzMhcXFxQGBwcGIyImNzY2NzcnJjc2NjMyFxcXFAYBr7UM" +
            "CgoLAgEEBKdPBAMBFgoLBVUCB4+1DAoKCwIBBASnTwQDARYKCwVVAgfrswoQCgQHA6SjBwgGFAuyDwMJA7MKEAoEBwOkowcIBhQLsg8DCQAABACBAAABsQK8" +
            "AA0AGQAlADUAVAEAsBywDz+wEDywETywEjywHTywHjywMjywMzywNDywIrA1/bAWPLAXPLAYPLAjPLAkPLAoPLApPLAqPLADsAs/sAQ8sAU8sAqwDT+wCzyw" +
            "DDwxMAEDBgYjIiY3EzY2MzIWJzY2MzIWBwYGIyImNzY2MzIWBwYGIyImJwYWMzI3NzY3NicnJiMiBgEveQMTCgYPBHkCEgoJDUsBFgoJDAIDFAoGEJcBFQsJ" +
            "DAIDFAoJDZEDDggJCwgDAgIGBQQGCRYB3P49CRAMDQHDBhIMugcTEAoKEA8LBRUQCgoQEAoKEAgIAwcMBgQEEQACADUAAAHJArwAFQAYAEgBsAwvsA08sBew" +
            "K/2wFDywFTywDBAAsBUvsAA8sAE8sBawM/2wFzywA7ALP7AEPLAFPLARPLASPLATPLAKsA8/sAs8sAw8MTA3IwcGIyImNzcBNjMyFRMHBgYjIic1JzMDywJi" +
            "ChMKCwMDAVsMExEDAgITChIBsrIByLUTDgsHAoUXF/17CAgQE7UyAUoAAAIAMgAAAi4CvAALACYAWwGwES+wEjywB7Ar/bAIPLAJPACwGLALP7AZPLAaPLAb" +
            "PLABsDP9sAI8sAM8sB6wDz+wHzywIDywITywJbAz/bAMPLAmPLANL7AOPLAPPLAKsDP9sAA8sAs8MTATAzMyNjc3NjU0JiMDBzMyFhcVBwcGBgYGIyMiNxM2" +
            "MyEyFgcGBiPCUZYpSwsbAyoiRkOWLEAIAh8IJzM9H68ZB64GGgETCQsCAhIMAV7+1DkrZAwLHy4BLPozKRoQdB82KRgZAooZEAkJEAADADIAAAIQArwACwAX" +
            "ADIAcgGwKi+wBjywKzywLDywE7Aq/bAUPLAVPLAHL7AIPLAJPLAisCr9ALAysAs/sBg8sBk8sBo8sA2wM/2wDjywDzywHbAPP7AePLAfPLAgPLAKsDP9sAA8" +
            "sAs8sCE8sBYvsAw8sBc8sAGwM/2wAjywAzwxMAEHMzI2Nzc2NTQmIwMDMzI2Nzc2NTQmIwMjIjcTNjMzMhYXFwcHBgYHFhYVFAcHBgYGBgESQ30pSwsNBCoj" +
            "zVGWKUsLGwMqIl6vGQeuBhqWK0IFAQYNCiojFxsFGwgoND0Civo7KTIMDx8q/tT+1DkrZAwLHy7+ohkCihkyKhogMiU3GQ41Hw8UZB02KhkAAQA1AAACFQK8" +
            "ABAAKAEAsAmwDz+wCjywCzywDDywELAz/bAAPLABPLADsAs/sAQ8sAU8MTABIwMGIyImNxM2MzMyFgcGBgHz4acIGAcPBK4GGvoJCwICEgKK/Y8ZDA0CihkQ" +
            "CQkQAAACACj/zgJLArwAHwAjAEsBALAhL7AAPLABPLACPLAVPLAWPLAXPLAiPLAGsDj9sAc8sAg8sA88sBA8sBE8sBywDz+wHTywHjywI7Az/bAgPLALsAs/" +
            "sAw8MTAlMzIHBwYGIyImNzchBwYGIyImNzc2MzMTNjc3NzMyBwcDMxMBnRkZBg0DFAkJDQQG/tQGAxQJCQ0EDQYZG9kCCAgNyRcG0c/GoTIZMQkRDgwYGAkR" +
            "DgwxGQJ0CQcEAhga/agCWAABADIAAAIVArwAHgBKAQCwCLALP7AJPLAKPLALPLACsDP9sAM8sAQ8sA6wDz+wDzywEDywETywFbAz/bAWPLAXPLAeL7AAPLAB" +
            "PLAYsDP9sBk8sBo8MTABIwMzMhYHBgYjIyI3EzYzMzIWBwYGIyMHMzIWBwYGAUB+UeIJCwIDEAz6GgeuBhv6CQoCAhEM4kN+CQoCAhABXv7UEAkJEBkCihkQ" +
            "CQkQ+hEJCQ8AAQA1//0CrAK8ADAANAEAsBWwCz+wFjywFzywHjywLrAPP7ADPLAEPLAFPLAnPLAoPLApPLAvPLAwPLADsA8/MTABAxM2MzIWBwYHAxMUBwYG" +
            "IyInAwMGIyImNxMDBgcHBiY3NxMDNTQ2MzIXExM2NjMyAeBJ5QoQCwsDAgXqQwECFAkQA0FVCBgGEARV8AQIDgsLAgf3TxcLDQNOSAMTChgCo/7wARwNDgoG" +
            "B/7f/q4KBAkODwFK/sEZCw4BPf64BQUEAxMIDAFSASENBRMN/uYBDgsOAAEAUgAAAiYCvABRAIYBsEsvsEw8sE08sDewKf2wODywOTywIy+wJDywJTywArAq" +
            "/bAQL7ASPLAXsCv9sBg8ALAKsAs/sAs8sAw8sA08sBqwM/2wGzywHDywHTywR7APP7BIPLBJPLBKPLA6sDP9sDs8sDw8sD08sCYvsCc8sCg8sCk8sC2wM/2w" +
            "LjywLzywMDwxMAEWFgcHBwcGBgYGIyMiJyYmJzc2NjMyFhUGFjMzMjY2Njc3NjU0JiMjIiY3NjYzMzI2NjY3NzY2NTQmIyMiBwYjIiY3NjY2NjMzMhYVFAYH" +
            "BwYBrg8ZAQEDGwgnND0fMhkYICACAgIUCwgKAisiMhQpIxoGGwMrIksLCgMCEQxLFSkiGgYNAQMrIyM9LgwPCgwDBikzNBEjND8CAw0UAXcOLR0SE2QfNikY" +
            "CBA2KwYFFA0IHzIPGyUVZAwLHy4OCgYUEBskFTIHDQYgKjwPDgsWJRoPQDAJEwoyTQAAAQA3AAICSgLEABoABAEAMTABAwYjIiY3EwEGIyImNxM2NjMyFgcD" +
            "ATYzMhYCRq4GGQcQBJD+cQ0QCwgDrgIUCgkMA48Bjw4QCAoCqP12GQsOAhj93hIQDAKKCBENDP3oAiISDwAAAgA1//wCSAMgAAwAJwApAQCwDC+wADywATyw" +
            "AjywBbAz/bAGPLAHPLAIPLAPsAs/sBA8sBE8MTABIyI3NjYzMzIWBwYGFwMGIyImNxMBBiMiJjcTNjYzMhYHAwE2MzIWAd1lGQcCEA1lCQsCAxBcrggYBw8E" +
            "kP5xDhAKCQSuAhQKCQwDkAGPDhAICgLuGQUUEAkJEEr9dRkMDQIZ/dwSEA0CiwgQDAz95gIkEhAAAQA1AAACSAK8ACIAKQEAsAOwCz+wBDywBTywHzywIDyw" +
            "EbAPP7AKPLALPLAMPLASPLATPDEwAQcHBiMiJjcTNjYzMhYHAwE2MzIWBwYHBxMVBhQHBgYjJycBHXFBCBgHDwSuAhQKCQwDVwFbCgwJDAIBCPFMAQECFAoK" +
            "BwF6b/IZDA0CiggRDQz+uwFUCg8KBQrs/nwHAQMBCg4DCwABADUAAAJ9ArwAFAAuAQCwEbAPP7ASPLATPLAUPLAHsDP9sAg8sAKwCz+wAzywBDywCjywCzyw" +
            "DDwxMAEDBiMiJjcTIwEGIyImNzcBNjMzMgJ3rggYBw8Ep2r+lAoSCg0DBAF3CxKVGAKj/XYZDA0Ccf2IEg0LCAKKEgAAAQA1AAACrALAAB8AGAEAsAKwCz+w" +
            "AzywBDywDzywEDywETwxMAEDBiMiJjcTBwYjIicnAwYjIiY3EzYzMhYXEwE2MzIWAqmuCBgHDwSW3QwOCwZWlggYBw8ErggXBwYFZQEBDRAJCAKj/XYZDA0C" +
            "MfkPD/n9zxkMDQKKHQYK/t4BIhAQAAABADUAAAJIArwAHQA6AQCwAC+wATywD7Az/bAQPLAZsA8/sAQ8sAU8sAY8sBo8sBs8sBKwCz+wCjywCzywDDywEzyw" +
            "FDwxMBMzEzY2MzIWBwMGIyImNxMjAwYjIiY3EzY2MzIWB8/6SgIVCgkLA64IFwcQBFf6VwgYBw8ErgIUCgkMAwGQARMIEQ0M/XYZDA0BRf67GQwNAooIEQ0M" +
            "AAIAVQAAAigCvAAZAC4AZAGwCS+wCjywCzywJ7Aq/bAoPLApPLAWL7AXPLAYPLAdsCn9sB48sB88ALAFsAs/sAY8sAc8sAg8sCqwM/2wKzywLDywLTywErAP" +
            "P7ATPLAUPLAVPLAgsDP9sCE8sCI8sCM8MTABAwYGBgYjIyImNTQ2NxM2NjY2MzMyFhUUBgMTNjY1NCYjIyIGBwMGFRQWMzMyNgIjawgnMz0fMjJBAwJrCCc0" +
            "PR8yND4CoGsBAysiMilLC2sDKiIyKUsCJv5wHzYpGEIwCREKAZAeNykYPzAJFP5mAZAHDQYgKjsp/nAMDCAsOQABADUAAAJLArwAEwAuAQCwELAPP7ARPLAS" +
            "PLATPLAHsDP9sAg8sAqwCz+wAjywAzywBDywCzywDDwxMAEDBiMiJjcTIwMGIyImNxM2MyEyAkWuCBcHEASn+qcIGAcPBK4GGgEtFwKj/XYZDA0Ccf2PGQwN" +
            "AooZAAACADUAAAIoArwADAAjAFABsBovsBs8sBw8sAiwKf2wCTywCjwAsAEvsAI8sAM8sCOwM/2wDTywDjywFrAPP7AXPLAYPLAZPLALsDP9sAA8sAw8sBCw" +
            "Cz+wETywEjwxMAEDMzI2Nzc2NjU0JiMDIwMGIyImNxM2MzMyFhUUBgcHBgYGBgESUJYoSwwaAQMrIl6WSQgYBw8ErgYarzQ+AgMaCCc0PQKK/tQ5K2QHDQYg" +
            "Kv6i/u0ZDA0Cihk/MAkUCmQfNikYAAABAFUAAAIVArwAJABQAbADL7AEPLAFPLAasCn9sBs8sBw8ALAksAs/sAA8sAE8sAI8sB2wM/2wHjywHzywIDywC7AP" +
            "P7AMPLANPLAOPLASsDP9sBM8sBQ8sBU8MTAhIyImNTQ3EzY2NjYzMzIWBwYGIyMiBgcDBgYVFBYzMzIWBwYGAUV9MkEFawgnND0ffQkLAgISDH0pSgxrAgIq" +
            "I30JDAIDEUMwDxQBkB43KRgQCQkQOSv+cAcNBiAqEAkJEAABAMsAAAJHArwAFAAxAQCwBrAPP7AHPLAIPLAJPLABsDP9sAI8sAM8sA08sA48sA88sBGwCz+w" +
            "EjywEzwxMDcTIyI3NjYzITIWBwYGIyMDBiMiJs+nfRkHARINAS0JCgICEQx+pwgYBw8ZAnEZBRQQCQkQ/Y8ZDAABAGQAAAJIArwALQBZAbAFL7AGPLASsCn9" +
            "sBM8sBQ8ALAjsAs/sCQ8sCU8sCY8sCmwM/2wKjywKzywLDywAS+wAjywAzywFbAz/bAWPLAXPLAasA8/sAs8sAw8sA08sBs8sBw8MTAlNyMiJic1Nzc3NjYz" +
            "MhYHBwYGFRQWMzMTNjYzMhYHAwYGBgYjIyI3NjYzMzI2AYYolio+CgEEPAIUCgkMAzwBAyojllcCFQoJCwONCCczPR99GQcBEQ19KUuWljAsGhAQ4QgRDQzh" +
            "Bw0GICoBRQgRDQz98x82KRgZBRQ5AAADAIkAAALKArwADgAdAEgAjgGwIy+wJDywJTywGrAq/bAbPLAcPLA5L7A6PLA7PLALsCr9sAw8sA08ALBFsAs/sEY8" +
            "sEc8sB2wQP2wAjywAzywBDywDzywEDywNi+wLDywLTywLjywNzywODywDrAz/bAAPLABPLARPLASPLATPLAfL7AgPLAhPLBBPLBCPLBDPLAxsA8/sDI8sDM8" +
            "MTABIwMzMjY2Njc3NjY1NCYBMxMjIgYHBwcHBgYVFBYXNyMiJyY1NDY3NzY3NjYzMzc2NjMyFgcHMzIWFRQHBwYHBgYjIwcGIyImAiMyXTIdPTQoCA0DAj/+" +
            "2TJdMi1aHQ4IEQMCPzchMlAtHAQDDRdJI1MoMhQCFAoJDAMUMkVUBw0WSiJSKjIhCBgHDwIm/qIYKjYeMgoTCTBA/qIBXjMpGhBCChMJMECvfTgnNw0YDTJT" +
            "OhwfSwgRDQxLVEAbGTJRPBsgfRkMAAABADYAAAJ7Ar0AJAAsAQCwFbALP7APPLAQPLARPLAWPLAXPLADsA8/sAQ8sAU8sCE8sCI8sCM8MTABExM2MzIWBwYH" +
            "AxMWBwYGIyInAwMGIyImNzY2NxMDJyY2MzIWARpM5goPCwsDAgT9VQIDAhUKDwFO5AsPCwsCAgMD/FQBARgKCAcCsP7kARwNDwoGBv7G/sgGCAoODgEc/uQO" +
            "DgoDBwQBOAE6DAYTBwAAAQAy/5wCSAK8AB4APQEAsAAvsAE8sAk8sAo8sAs8sA+wPf2wEDywETywFLALP7AVPLAWPLAasA8/sAQ8sAU8sAY8sBs8sBw8MTA3" +
            "MxM2NjMyFgcDMzIHBwYGIyImNzchIjcTNjYzMhYHcfqoAhUKCQsDqBkaCBoCFQkJDAMU/rsZBq8CFAoJDAMyAnEIEQ0M/Y8aYwkQDQxLGAKLCBENDAAAAQCm" +
            "AAACSAK8ACMASAGwBS+wBjywErAp/bATPLAUPACwILALP7AhPLAiPLAVsET9sBY8sBc8sAEvsAI8sAM8sBqwDz+wCzywDDywDTywGzywHDwxMCUTIyImJzU3" +
            "Nzc2NjMyFgcHBgYVFBYzMxM2NjMyFgcDBiMiJgFlSZYqPgoBBDwCFAoJDAM8AQMqI5ZXAhUKCQsDrggXBxAZARMwLBoQEOEIEQ0M4QcNBiAqAUUIEQ0M/XYZ" +
            "DAAAAQAyAAACrAK8AB4AQgEAsBOwCz+wFDywFTywFjywCbAz/bAAPLABPLAKPLAasA8/sAQ8sAU8sAY8sA08sA48sA88sBs8sBw8sASwDz8xMDczEzY2MzIW" +
            "BwMzEzY2MzIWBwMGIyEiNxM2NjMyFgdxlqgCEwoJDQOolqgCFAoJDAOuBxn+cBkHrgIUCgkMAzICcQgRDQz9jwJxCBENDP12GRkCiggRDQwAAQAy/5wCrAK8" +
            "ACcAUQEAsAkvsAA8sAE8sAo8sAs8sB88sCA8sA+wPf2wEDywETywFLALP7AVPLAWPLAasA8/sAQ8sAU8sAY8sBs8sBw8sCM8sCQ8sCU8sASwDz8xMCUzEzY2" +
            "MzIWBwMzMgcHBgYjIiY3NyEiNxM2NjMyFgcDMxM2NjMyFgcBOZaoAhUKCQsDqBkaCBoCFQkJDAMU/lcZBq8CFAoJDAOolqgCFAoJDAMyAnEIEQ0M/Y8aYwkQ" +
            "DQxLGAKLCBENDP2PAnEIEQ0MAAIAlgAAAjwCvAAMACcAWwGwEi+wEzywCbAp/bAKPLALPACwGrALP7AbPLAcPLAdPLACsDP9sAM8sAQ8sCSwDz+wJTywJjyw" +
            "JzywH7Az/bAgPLAhPLAOL7APPLAQPLAMsDP9sAA8sAE8MTABIwMzMjY3NzY2NTQmAwMzMhYXFQcHBwYGBgYjIyI3EyMiNzY2MzMyAbyWUZYpSwsbAQMqYkqW" +
            "KEYFAgMbCCczPR+vGQenSxkHARINZBgBXv7UOylkBw0GICoBRf7tMykaEBBkHzYpGBkCcRkFFAAAAwAyAAACegK8AAwAGAAvAFABsB4vsB88sBWwK/2wFjyw" +
            "FzwAsCWwCz+wAjywAzywBDywJjywJzywKDywD7Az/bAQPLARPLAssA8/sAk8sAo8sAs8sC08sC48sAmwDz8xMAEDBiMiJjcTNjYzMhYBIwMzMjY3NzY1NCYD" +
            "AzMyFhcVBwcGBgYGIyMiNxM2NjMyFgJ3rggYBw8ErgIUCgkM/qxkUWQpSwsbAyovSmQsQAgCHwgnMz0ffRkHrgIUCgkMAqP9dhkMDQKKCBEN/q/+1DkrZAwL" +
            "Hy4BRf7tMykaEHQfNikYGQKKCBENAAACADIAAAHZArwACwAiAE0BsBEvsBI8sAiwK/2wCTywCjwAsBiwCz+wGTywGjywGzywArAz/bADPLAEPLAfsA8/sCA8" +
            "sCE8sAuwRP2wADywATywDS+wDjywDzwxMAEjAzMyNjc3NjU0JgMDMzIWFxUHBwYGBgYjIyI3EzY2MzIWAViWUZYpSwsbAyphSpYsQAgCHwgnMz0frxkHrgIU" +
            "CgkMAV7+1DkrZAwLHy4BRf7tMykaEHQfNikYGQKKCBENAAABADIAAAIoArwAKwBkAbAYL7AZPLAaPLALsCn9sAw8sA08ALAhsAs/sCI8sCM8sCQ8sCewM/2w" +
            "KDywKTywKjywFLAPP7AVPLAWPLAXPLAOsDP9sA88sBA8sBE8sAEvsAI8sAM8sAawM/2wBzywCDwxMCU3IyI3NjYzMzc2NjU0JiMjIjc2NjMzMhYVFAYHAwYG" +
            "BgYjIyI3NjYzMzI2AYY2rxoHAhENrygBAysirxkHARINrzQ+AgNrCCczPR+vGQcBEQ2vKUuWyBgGFJYHDQYgKhkFFD8wCRQK/nAfNikYGQUUOQACADUAAAJc" +
            "ArwAEQA6AHgBsCkvsCo8sCs8sAuwKv2wDDywDTywHC+wHTywHjywArAr/bADPLAEPACwJLALP7AlPLAmPLAwPLAxPLAyPLAOsDP9sA88sBA8sBiwDz+wGTyw" +
            "GjywNzywODywOTywBbAz/bAGPLAHPLAtL7AuPLATsDP9sBQ8MTAlEzY1NCYjIgYHAwYVFBYzMjYDAzM3Njc2MzIXFhUUBgcDBgcGIyImJyY1NDc3IwMGIyIm" +
            "NxM2NjMyFgG4awQqIyxHDGsEKSQrSZRKMigTOTNAOSMYBANrEjozPxswEhcGNjJXCBgHDwSuAhQKCQyWAZANECAnOCz+cA8PICY4Ajn+7ZZFKyYmGikLFgz+" +
            "cEUrJhIUGCsVGMj+uxkMDQKKCBENAAACADYAAAJLArwADAAsAGEBsBovsBs8sBw8sAmwKv2wCjywCzwAsCiwCz+wEDywETywEjywKTywKjywDLBE/bAAPLAB" +
            "PLAisA8/sCM8sCQ8sCU8sAKwM/2wAzywBDywDBCwDbAz/bAOPLAYPLAZPDEwATMTIyIGBwcGBhUUFhcjAwYjIiY3NjY3EyImNTQ3NzY2NjYzMzIHAwYjIiY3" +
            "ASaWUJYpSwsaAQMqq2PnCg4LCwICAwLTMjsGGggnND0fsBcGrggXBxAEAV4BLDspZAcNBiAqMv7hDQ4KAwcDAQc+LxQVZB43KRgZ/XYZDA0AAgBJ//4B5AH0" +
            "AAwAKQA8AQCwF7ALP7ATPLAYPLAZPLAaPLAIsDP9sAk8sAo8sAs8sCKwDT+wIzywJDywJTywAbAz/bACPLADPDEwJRMjIgYHAwYWMzMyNhcWBwYGIycmJicG" +
            "IyMiJjU0NjcTNjYzMzIHAwYWAUdelhUlBlAGFRVkFSVMEQYCEgsICw8JJi5kIyoDAVALSSuvGQdkBQhkAV4dFf7UFR0dHwYSChACAw8QIikgBw0HASwmPhn+" +
            "iQ8cAAACAEkAAAIVArwADwA3AFUBALAcsAs/sB08sB48sB88sAuwM/2wDDywDTywDjywL7APP7AwPLAxPLAyPLA2sDP9sBA8sDc8sCewDT+wKDywKTywA7Az" +
            "/bAEPLAFPLAGPLAVPDEwJRM2JiMjIgYHAwYWMzMyNgMXFzMyFhUUBgcDBgYjIyImNTQ2NxM2NjMzJycmNzY2MzMyFgcGBiMBR1AGFRVkFSYFUAYVFWQVJgyI" +
            "AQEIBQMBUAtJK2QiKwMBUAtKKkR2BQIBAhQN+gkLAgISDGQBLBUdHhT+1BUdHgI6sgIUDQsWBP7UKTsqIAYNBwEsKjqdCwYFCQwQCQkQAAMASQAAAc0CvAAO" +
            "AB4APwBSAQCwKrALP7ArPLAsPLAtPLAasDP9sBs8sBw8sB08sDWwDz+wNjywNzywC7Az/bAMPLANPLAgsA0/sAE8sCE8sCI8sBKwM/2wEzywFDywFTwxMAEH" +
            "NzY2Nzc2Njc2JiMiBhMTNiYjIyIGBwMGFjMzMjYTBzMyFhUUBgcDBgYjIyImNTQ2NxM2NjMyFhUUBwcHBgYBBRstChoSEwMFAQYXFBYiO1AGFRVkFSYFUAYV" +
            "FWQVJhUbRCMqAwFQC0krZCIrAwGGC0krJCkEBgYIGAJYZBoGEg0TAwsEFhwZ/fMBLBUdHhT+1BUdHgG2EikgBw0H/tQpOyogBg0HAfQsOCggDw0SDA4YAAAB" +
            "AEoAAAHMAfQAOAA5AQCwBbALP7AGPLAHPLAvsDP9sDA8sDE8sDI8sCGwDT+wIjywIzywJDywErAz/bATPLAUPLAVPDEwJQcGBgcHIyImNTQ3Njc3Njc2JiMj" +
            "IgYGBiMiJjc3NjY2NjMzMhYVFAcGBwcGBwYWMzMyNjY2MzIWAXQEDi0bIGQkKAMLKP8SBgUSF2QPGRYTCQoMAwQGHCMjDmQkKAMKKP8TBgURGGQPGBYUCQsL" +
            "TAoWHgkFKiAMDioewA8VFB4QEhAOCgoNGBILKiAMDioewA8VECIQEhAOAAIASQAAAgICvAAMACwAUgEAsCGwCz+wIjywIzywJDywCLAz/bAJPLAKPLALPLAX" +
            "sA8/sBg8sBk8sBo8sBGwM/2wEjywEzywFDywLLANP7ANPLAOPLABsDP9sAI8sAM8MTAlEyMiBgcDBhYzMzI2AzM3NiYjIyI3NjYzMzIWFRQHAwYGIyMiJjU0" +
            "NjcTNjYBR16WFSYFUAYVFWQVJiaWGwUVFa8ZBwESDa8iKgOGC0krZCIrAwFQC0pkAV4eFP7UFR0eAaRkFR0ZBRQrIAsO/gwpOyogBg0HASwqOgACAEkAAAHN" +
            "AfQACQAqAE0BALAVsAs/sBY8sBc8sBg8sA6wM/2wDzywEDywETywILANP7AhPLAiPLAjPLAFsDP9sAY8sAc8sAg8sCovsAo8sAs8sAGwM/2wAjwxMBMHMzc2" +
            "JiMjIgYXIwcGFjMzMhYHBgYjIyImNTQ2NxM2NjMzMhYVFAYHBwbPIcghBhUVZBUlrOEhBhUVrwkMAgMRDK8jKgMBUAtJK2QiKwMBKAcBkH19FR0dxH0VHRAJ" +
            "CRApIAcNBwEsJj4pIAYOB5YZAAEANv/+AkQB9AAyADoBALAVsAs/sA88sBA8sBE8sBY8sBc8sB48sCiwDT+wBTywBjywKTywKjywLzywMDywMTywBbANPzEw" +
            "AQc3NzY3MhYHBwcXFwcGBiMiJycHBiMiJjc3BwYHBwYmNzc3Jyc3JjYzMhcXNzY2MzIWAZEwtgkDCwgOAgjHVQICAhQKCwZOMAcaBg8EMLMFBg0KDAMIw1EC" +
            "AQEXCw0ESzACEwoJDgHbtcMHAgIOCg/T0wcICg4Lw7UZDA2zwQUEAgISCQ7T0wcIBRMLwbMIEQ0AAQBEAAABswH0AEUAZAEAsAmwCz+wCjywCzywDDywFrAz" +
            "/bAXPLAYPLAZPLA7sA0/sDw8sD08sD48sC2wM/2wLjywLzywMDywCRCwEbA5/bASPLATPLAlL7AmPLAnPLAoPLAesDP9sB88sCA8sCE8MTAlFhUUBwcGBgYG" +
            "IyMiJic3NDYzMhYWFjMzMjY3NzYmIyMiJjc2NjMzMjY3NzYmIyMiBgcHBiY3NzY2NjYzMzIWFRQHBwYGAWYSBBQFGyQrFUweKgQBFgoKCAgOEEwUKwYUBRoV" +
            "MgsLAwETDTIUKwUUBRkVMhkaFA4KCwIEBhohIg4yJC0DFAYZ+hUaDw1LEyQcESMiCQkPEBQQHRVLEx8OCwUUHhRLFB4eEgQCEggKDxkSCiwgDAxLGCMAAQBJ" +
            "AAAB4QH0ABwAMQEAsAKwCz+wAzywBDywBTywFLAz/bAVPLAWPLAZsA0/sA08sA48sA88sBo8sBs8MTABAwYjIyImNTQ2NxM2NjMyFgcDBhYzMxM2NjMyFgHd" +
            "eAcZryMqAwFkAhQKCQ0EZAYVFZZyAhQKCQ0B2/4+GSkgBw0HAXcIEQ0M/okVHQGpCBENAAACAEkAAAHhArwADQAqAE0BALAQsAs/sBE8sBI8sBM8sCKwM/2w" +
            "IzywJDywBrAPP7AHPLAIPLAJPLANsDP9sAA8sAE8sAI8sCewDT+wGzywHDywHTywKDywKTwxMAEjIiY3NjYzMzIWBwYGFwMGIyMiJjU0NjcTNjYzMhYHAwYW" +
            "MzMTNjYzMhYBqGQKCgMBEgxkCQoCAhEpeAcZryIrAwFkAhQKCQ0EZAYVFZZyAhQKCQ0Cig4LBRQQCQkQr/4+GSogBg0HAXcIEQ0M/okVHQGpCBENAAEANQAA" +
            "AeEB9AAfACMBALAMsAs/sAU8sAY8sAc8sA08sA48sBqwDT+wGzywHDwxMAEHFxUGBiMiJycHBwYjIiY3EzY2MzIWBwclNjMyFgcGAdLHWQEWCQwFVkcrCBcH" +
            "EAR4AhUKCQwEOQENCwoJDAIDAciq+A4JDwzsPKMZDA0BwggRDQzV5AkPCwoAAQA2AAAB5AH0ABQALgEAsBGwDT+wEjywEzywFDywB7Az/bAIPLACsAs/sAM8" +
            "sAQ8sAo8sAs8sAw8MTABAwYjIiY3EyMDBiMiJjc3EzYzMzIB3XgIGAcPBHJp0wkUCgwCAt0JFZYZAdv+PhkMDQGp/lIUDgoGAcIUAAABADUAAAISAfUAHwAj" +
            "AQCwArALP7ADPLAEPLAPPLAQPLARPLAWsA0/sBc8sBg8MTABAwYjIiY3EwcGIyInJwMGIyImNxM2NjMyFxc3NjMyFgIPeAgYBw8EYpILDgsGPmIIGAcPBHgD" +
            "FAoNBE21DA0EEAHb/j4ZDA0Bb5wODpz+kRkMDQHCCw4LwcEMDwAAAQA1AAAB4QH0AB0AOgEAsAAvsAE8sA+wM/2wEDywGbANP7AEPLAFPLAGPLAaPLAbPLAS" +
            "sAs/sAo8sAs8sAw8sBM8sBQ8MTATMzc2NjMyFgcDBiMiJjc3IwcGIyImNxM2NjMyFgeuyDUCFAoJDQR4CBgHDwQ1yDUIGAcPBHgCFAoJDQQBE8gIEQ0M/j4Z" +
            "DA3IyBkMDQHCCBENDAAAAgBJAAABzQH0ABUAJQA8AQCwA7ALP7AEPLAFPLAGPLAhsDP9sCI8sCM8sCQ8sA6wDT+wDzywEDywETywGbAz/bAaPLAbPLAcPDEw" +
            "AQMGBiMjIiY1NDY3EzY2MzMyFhUUBgMTNiYjIyIGBwMGFjMzMjYByVALSipkIyoDAVALSStkIisDg1AGFRVkFSUGUAYVFWQVJQGQ/tQqOikgBw0HASwmPikg" +
            "Bg7+zQEsFR0dFf7UFR0dAAABADUAAAHNAfQAGgAxAQCwE7ANP7AUPLAVPLAWPLAJsDP9sAo8sAs8sAKwCz+wAzywBDywDTywDjywDzwxMAEDBiMiJjcTNiYj" +
            "IwMGIyImNxM2MzMyFhUUBgHJZAgYBw8EZAYVFZZyCBgHDwR4BxmvIisDAZD+iRkMDQF3FR3+VxkMDQHCGSkgBg4AAAIAAP84Ac0B9AAJAB8APgEAsB+wCz+w" +
            "CjywCzywAbAz/bACPLADPLAUsA0/sBU8sBY8sBc8sAiwM/2wADywCTywDrAYP7APPLAQPDEwEwMzMjY3EzYmIwMjBwYGIyImNxM2MzMyFhUUBgcDBgbdbJYT" +
            "KAVQBhUVeZYvAhUJCQwDrgcZryIrAwFQC0oBwv5wHhQBLBUd/j6vCRANDAKKGSogBg0H/tQpOwAAAQBJAAAB3wH0ACAAPAEAsCCwCz+wADywATywAjywGbAz" +
            "/bAaPLAbPLAcPLAKsA0/sAs8sAw8sA08sBGwM/2wEjywEzywFDwxMCEjIiY1NDY3EzY2MzMyFgcGBiMjIgYHAwYWMzMyFgcGBgFFryMqAwFQC0krrwkLAgIR" +
            "DK8VJQZQBhUVrwkMAgMRKSAHDQcBLCY+EAkJEB0V/tQVHRAJCRAAAQA1AAACYwH0ACIARQEAsAqwDT+wCzywDDywDTywAbAz/bACPLAbPLAcPLAdPLAfsAs/" +
            "sAQ8sAU8sAY8sBQ8sBU8sBY8sCA8sCE8sBSwCz8xMCUTIwMGIyImNxM2MyEyFhUUBgcDBiMiJjcTNiYjIwMGIyImAQFylnIIGAcPBHgHGQFFIisDAWQIGAcP" +
            "BGQGFRVkcggYBw8ZAan+VxkMDQHCGSkgBg4H/okZDA0BdxUd/lcZDAABABn/OAHhAfQAKQBKAQCwHrAYP7AfPLAgPLAhPLAlsDP9sCY8sCc8sCg8sAGwCz+w" +
            "AjywAzywErAz/bATPLAUPLAXsA0/sAs8sAw8sA08sBg8sBk8MTAFNyMiJjU0NjcTNjYzMhYHAwYWMzMTNjYzMhYHAwYGIyMiJjc2NjMzMjYBERuWIisDAWUC" +
            "EwoJDQNlBhcTlnMCEwoJDQObC0oqlgcOAwIQDpYVJWRkKiAGDQcBeAgQDAz+iBUdAaoIEAwM/cAoPA8LBhIdAAADAFX/OAJXAlgADgAcAEkAjwGwIS+wIjyw" +
            "IzywGbAq/bAaPLAbPLA3L7A4PLA5PLALsCn9sAw8sA08ALBGsBg/sEc8sEg8sBywQv2wAjywAzywBDywDzywEDywNLANP7ArPLAsPLA1PLA2PLAOsDP9sAA8" +
            "sAE8sBE8sBI8sBM8sB6wCz+wHzywIDywQjywQzywDhCwL7A8/bAwPLAxPDEwASMDMzI2NjY3NzY2NTQmATMTIyIGBgYHBwYVFBYXNyMiJjU0Njc3NjY3Nzcz" +
            "NzY2MzIWBwczMhYVFAYHBwYGBwcHByMHBgYjIiYB1zJsMhMpIxsFNgICKv7bMmwyEykjGwU2AygaLzI0PwIDNgxGLxwhMhQCFAoJDQQUMjQ/AgM2C0YwHBEQ" +
            "Mi8CFQkJDAHD/m8QHCQUyAcNByAq/m8BkRAcJRTIDAsfLuCuQDAJEwrILFAQCANLCBAMDEtBMAkTCsgsTBMHAwGuCREOAAABADb//AHgAfgAJAAdAQCwBrAL" +
            "P7AHPLAIPLANPLAYsA0/sBk8sBo8MTABBxcWBwYGIyInJwcHBwYmNzY2NzcnNzQ2MzIXFzc3NzYWBwYGAdewPgIDAhQKDgQ1mQsNCwsCAgMCsD4BFgoOBDWY" +
            "DA0LCwICAwHP1dUGBwoODbm5CQQEFAgDBwPV1g0JDw26uQkEBBQIAwcAAAEASf+cAeEB9AAlAEABALAlL7AAPLABPLAJPLAKPLALPLAPsD39sBA8sBE8sBSw" +
            "Cz+wFTywFjywHrANP7AEPLAFPLAGPLAfPLAgPDEwNzMTNjYzMhYHAzMyBwcGBiMiJjc3IyImNTQ2NxM2NjMyFgcDBhajlnICFQoJDARyGhkIGgIUCQkNAxTI" +
            "IyoDAWQCFAoJDQRkBhUyAakIEQ0M/lcaYwkQDQxLKSAHDQcBdwgRDQz+iRUdAAABAIUAAAHhAfQAIAA8AQCwCrALP7ALPLAMPLAgsEP9sAA8sAE8sBmwDT+w" +
            "BDywBTywBjywGjywGzywD7BD/bAQPLARPLAPEDEwEzM3NjYzMhYHAwYjIiY3NyMiJjU0Njc3NjYzMhYHBwYW4JY1AhQKCQ0EeAgYBw8ENZYjKgMBKAIUCgkN" +
            "BCgFFQETyAgRDQz+PhkMDcgpIAcNB5YIEQ0MlhUdAAEASQAAAncB9AAlAEUBALALsAs/sAw8sA08sA48sAGwM/2wAjywHTywHjywHzywIrANP7AFPLAGPLAH" +
            "PLAWPLAXPLAYPLAjPLAkPLAFsA0/MTABAzMTNjYzMhYHAwYjISImNTQ2NxM2NjMyFgcDBhYzMxM2NjMyFgGrcpZyAhQKCQ0EeAcZ/rsjKgMBZAIUCgkNBGQG" +
            "FRVkcgIUCgkNAdv+VwGpCBENDP4+GSkgBw0HAXcIEQ0M/okVHQGpCBENAAEASf+cAncB9AAuAFQBALAJL7AAPLABPLAKPLASPLATPLAUPLAuPLAYsD39sBk8" +
            "sBo8sB2wCz+wHjywHzywJ7ANP7AEPLAFPLAGPLANPLAOPLAPPLAoPLApPLAEsA0/MTA3MxM2NjMyFgcDMxM2NjMyFgcDMzIHBwYGIyImNzchIiY1NDY3EzY2" +
            "MzIWBwMGFqNkcwITCgkNA3OWcwIUCgkMA3MaGAYbAhQJCQ0DFP6iIyoDAWUCEwoJDQNlBhUyAaoIEAwM/lYBqggQDAz+VhljCREODEopIAcNBwF4CBAMDP6I" +
            "FR0AAgCWAAAB9QH0AAkAIgBKAQCwFbALP7AWPLAXPLAYPLACsDP9sAM8sAQ8sB+wDT+wIDywITywIjywGrAz/bAbPLAcPLALL7AMPLANPLAJsDP9sAA8sAE8" +
            "MTAlIwczMjY3NzYmJwczMhYVFAYHBwYGIyMiNxMjIjc2NjMzMgGali+WFSUGFAUVaDWWIisDARQLSiqvGQdySxoHARINZBnhrx0VSxUd+sgpIAYOB0sqOhkB" +
            "qRkFFAADADIAAAITAfQADAAWACwAPwEAsCKwCz+wAjywAzywBDywIzywJDywJTywD7Az/bAQPLARPLApsA0/sAk8sAo8sAs8sCo8sCs8sAmwDT8xMAEDBiMi" +
            "JjcTNjYzMhYBIwczMjY3NzYmJwczMhYVFAYHBwYGIyMiNxM2NjMyFgIPeAgYBw8EeAIUCgkN/vFkL2QVJQYUBRU2NWQiKwMBFAtKKn0ZB3gCFAoJDQHb/j4Z" +
            "DA0BwggRDf76rx0VSxUd+sgpIAYOB0sqOhkBwggRDQAAAgAyAAABkQH0AAkAHwA8AQCwFbALP7AWPLAXPLAYPLACsDP9sAM8sAQ8sBywDT+wHTywHjywCbBD" +
            "/bAAPLABPLALL7AMPLANPDEwJSMHMzI2Nzc2JicHMzIWFRQGBwcGBiMjIjcTNjYzMhYBNpYvlhUlBhQFFWg1liIrAwEUC0oqrxkHeAIUCgkN4a8dFUsVHfrI" +
            "KSAGDgdLKjoZAcIIEQ0AAQAyAAABzQH0ACcAUAEAsB2wCz+wHjywHzywIDywI7Az/bAkPLAlPLAmPLASsA0/sBM8sBQ8sBU8sAywM/2wDTywDjywDzywBy+w" +
            "CDywCTywAbAz/bACPLADPDEwJTcjIiY3NjYzMzc2JiMjIjc2NjMzMhYVFAYHAwYGIyMiNzY2MzMyNgFHIWQMCQMCEQ1kIQYVFa8aBwESDa8iKwMBUAtKKq8Z" +
            "BwERDa8VJWR9DwoFFH0VHRkFFCkgBg4H/tQqOhkFFB0AAgA1AAAB/wH0AA8ANgBcAQCwILALP7AhPLAiPLAjPLAsPLAtPLAuPLALsDP9sAw8sA08sA48sBWw" +
            "DT+wFjywFzywGDywMzywNDywNTywA7Az/bAEPLAFPLAGPLApL7AqPLARsDP9sBI8MTAlEzYmIyMiBgcDBhYzMzI2AwczNzY2MzMyFhUUBgcDBgYjIyImNTQ2" +
            "NzcjBwYjIiY3EzY2MzIWAXlQBhUVMhUlBlAGFRUyFSWQNTIhC0krMiIrAwFQC0spMiMqAwEhMjUIGAcPBHgCFAoJDWQBLBUdHRX+1BUdHQGMyH0mPiogBg0H" +
            "/tQpOykgBw0HfcgZDA0BwggRDQAAAgA2//wB5AH0AB8AKQBKAQCwArALP7ADPLAEPLALPLApsEP9sCA8sCE8sBywDT+wHTywHjywHzywIrAz/bAjPLAkPLAp" +
            "ELAHsDP9sAg8sBI8sBM8sBQ8MTABAwYjIiY3NyMHBwcGJjc2Njc3IyImNTQ2Nzc2NjMzMgUzNyMiBgcHBhYB3XgIGAcPBDVWrgsNCwsCAgMCmwgjKgMBFAtJ" +
            "K68Z/vyWL5YVJQYUBRUB2/4+GQwNyNQJBAQUCAMHA7wpIAcNB0smPuGvHRVLFR0AAAMAMgAAAhUDUgAeACoANgBwAQCwCLALP7AJPLAKPLALPLACsDP9sAM8" +
            "sAQ8sC0vsCE8sCI8sCM8sC48sC88sDOwNf2wJzywKDywKTywNDywNTywHi+wADywATywGLAz/bAZPLAaPLAOsA8/sA88sBA8sBE8sBWwM/2wFjywFzwxMAEj" +
            "AzMyFgcGBiMjIjcTNjMzMhYHBgYjIwczMhYHBgYDNjYzMhYHBgYjIiY3NjYzMhYHBgYjIiYBQH5R4gkLAgMQDPoaB64GG/oJCgICEQziQ34JCgICEAsBFgoJ" +
            "DQMDFAoJDZcBFQsJDQMDFAoJDQFe/tQQCQkQGQKKGRAJCRD6EQkJDwHaBRUQCgoQEAoFFRAKChAQAAABAFUAAAJFArwALQBkAbAHL7AIPLAJPLAmsCr9sCc8" +
            "sCg8ALABsAs/sAI8sAM8sAQ8sCmwM/2wKjywKzywLDywEbAPP7ASPLATPLAUPLAXsDP9sBg8sBk8sBo8sCIvsCM8sCQ8sB2wM/2wHjywHzwxMCUGIyMiJyYm" +
            "NTQ2NxM2Njc2NjMzMhYVBiMjIgYHBzMyFhUGIyMHBhUUFjMzMhYBlwcZrz4gCwoDAmsIJRwcPhyvDAYHGa8pSwsorwwGBxivNgMqIq8MBxkZLA8jEgoSCgGQ" +
            "HjYWFhYOCxk7KZYPCxjIDAwgLA4AAwCAAAABywMbAAwAGQAlAEABALAiL7AVPLAWPLAXPLAjPLAkPLAcsDX9sA88sBA8sBE8sB08sB48sAKwCz+wAzywBDyw" +
            "CbAPP7AKPLALPDEwAQMGIyImNxM2NjMyFic2NjMyFgcGBiMiJyY3NjYzMhYHBgYjIiYBZK4IGAYQBK4CFAoJDGcCFAsJDQMCFAsHCQWWAhQLCQ0DAhUKCwsC" +
            "o/12GQsOAooIEQ1SBRUPCwoQBwsIBRUPCwoQDwABADUAAAEcArwADAAaAQCwArALP7ADPLAEPLAJsA8/sAo8sAs8MTABAwYjIiY3EzY2MzIWARmuCBgHDwSu" +
            "AhQKCQwCo/12GQwNAooIEQ0AAAIANQAAARwCvAALABkAMAEAsAuwDz+wADywATywBbAz/bAGPLAHPLAPsAs/sBA8sBE8sBawDT+wFzywGDwxMAEyFgcGBiMi" +
            "Jjc2NgcDBgYjIiY3EzY2MzIWAQcHDgMCEQ0MCQMBExd5AhILBxAEeQIUCgkMArwOCwkQDgsFFOD+PQcSDA0BwwYSDAAAAQB2AQAAsgEyAAoAGAEAsAUvsAY8" +
            "sAc8sAqwM/2wADywATwxMBMyFgcGBiMiNzY2nQkMAwIRDBoHARIBMhAJCRAZBRQAAAQASQAAAeMCvAAJACoANgBCAHUBALAVsAs/sBY8sBc8sBg8sA6wM/2w" +
            "DzywEDywETywObAPP7AtPLAuPLAvPLA6PLA7PLA/sDX9sDM8sDQ8sDU8sEA8sEE8sCovsAo8sAs8sAGwM/2wAjywILANP7AhPLAiPLAjPLAFsDP9sAY8sAc8" +
            "sAg8MTATBzM3NiYjIyIGFyMHBhYzMzIWBwYGIyMiJjU0NjcTNjYzMzIWFRQGBwcGAzY2MzIWBwYGIyImNzY2MzIWBwYGIyImzyHIIQYVFWQVJazhIQYVFa8J" +
            "DAIDEQyvIyoDAVALSStkIisDASgHgQEWCgkMAgMUCgkNlwEVCwkMAgMUCgkNAZB9fRUdHcR9FR0QCQkQKSAHDQcBLCY+KSAGDgeWGQHBBRUQCgoQEAoFFRAK" +
            "ChAQAAADADUAAAMvArwAEQAtADwAPQEAsAywDz+wDTywDjywIjywIzywJDywKjywKzywLDywMbAz/bAyPLAzPLAbsAs/sBU8sBY8sBw8sB08MTABBwYGIyIm" +
            "NTQ3NzY2MzIWFRQnAwYGIycnAwMGIyImNxM2NjMyFhcTEzY2MzIWFzc2JiMiBgcHBhYzMjc2AysoDEgrJCkEKAtJKyQp6q4CEwsMB2mQCBgHDwSuAhQKBgsC" +
            "aZACFAoJDIkoBhcUFiIHKAYTFw8WEwJYliw4JiAPD5YsOCggDz79dgcSAwsCJP3nGQwNAooIEQYI/dwCGQgRDe2WFhwZGZYWHAwNAAABAEkAAAHkAfQAKgBN" +
            "AQCwFLALP7AVPLAWPLAMsDP9sA08sA48sA88sCCwDT+wITywIjywIzywJrAz/bAnPLAoPLApPLAHL7AIPLAJPLABsDP9sAI8sAM8MTATBzMyFgcGBiMjBwYW" +
            "MzMyBwYHBwcjIiYnJiY1NDcTNjYzMzIHBgYjIyIGzyFkDAkDAhIMZCEGFRWvGgcDCAsPrxUZCwcIBFALSiqvGQcCEQyvFSUBkH0PCgkQfRUdGQkIBgIOEAoV" +
            "DQ4MASwqOhkJEB0AAAQAgQAAAbECvAANABkAJQA1AFQBALAcsA8/sBA8sBE8sBI8sB08sB48sDI8sDM8sDQ8sCKwNf2wFjywFzywGDywIzywJDywKDywKTyw" +
            "KjywA7ALP7AEPLAFPLAKsA0/sAs8sAw8MTABAwYGIyImNxM2NjMyFic2NjMyFgcGBiMiJjc2NjMyFgcGBiMiJicGFjMyNzc2NzYnJyYjIgYBL3kDEwoGDwR5" +
            "AhIKCQ1LARYKCQwCAxQKBhCXARULCQwCAxQKCQ2RAw4ICQsIAwICBgUEBgkWAdz+PQkQDA0BwwYSDLoHExAKChAPCwUVEAoKEBAKChAICAMHDAYEBBEAAgA1" +
            "AAAByQK8ABUAGABIAbAML7ANPLAXsCv9sBQ8sBU8sAwQALAVL7AAPLABPLAWsDP9sBc8sAOwCz+wBDywBTywETywEjywEzywCrAPP7ALPLAMPDEwNyMHBiMi" +
            "Jjc3ATYzMhUTBwYGIyInNSczA8sCYgoTCgsDAwFbDBMRAwICEwoSAbKyAci1Ew4LBwKFFxf9ewgIEBO1MgFKAAACADIAAAIuArwACwAmAFsBsBEvsBI8sAew" +
            "K/2wCDywCTwAsBiwCz+wGTywGjywGzywAbAz/bACPLADPLAesA8/sB88sCA8sCE8sCWwM/2wDDywJjywDS+wDjywDzywCrAz/bAAPLALPDEwEwMzMjY3NzY1" +
            "NCYjAwczMhYXFQcHBgYGBiMjIjcTNjMhMhYHBgYjwlGWKUsLGwMqIkZDlixACAIfCCczPR+vGQeuBhoBEwkLAgISDAFe/tQ5K2QMCx8uASz6MykaEHQfNikY" +
            "GQKKGRAJCRAAAwAyAAACEAK8AAsAFwAyAHIBsCovsAY8sCs8sCw8sBOwKv2wFDywFTywBy+wCDywCTywIrAq/QCwMrALP7AYPLAZPLAaPLANsDP9sA48sA88" +
            "sB2wDz+wHjywHzywIDywCrAz/bAAPLALPLAhPLAWL7AMPLAXPLABsDP9sAI8sAM8MTABBzMyNjc3NjU0JiMDAzMyNjc3NjU0JiMDIyI3EzYzMzIWFxcHBwYG" +
            "BxYWFRQHBwYGBgYBEkN9KUsLDQQqI81RlilLCxsDKiJerxkHrgYalitCBQEGDQoqIxcbBRsIKDQ9Aor6OykyDA8fKv7U/tQ5K2QMCx8u/qIZAooZMioaIDIl" +
            "NxkONR8PFGQdNioZAAEANQAAAhUCvAAQACgBALAJsA8/sAo8sAs8sAw8sBCwM/2wADywATywA7ALP7AEPLAFPDEwASMDBiMiJjcTNjMzMhYHBgYB8+GnCBgH" +
            "DwSuBhr6CQsCAhICiv2PGQwNAooZEAkJEAAAAgAo/84CSwK8AB8AIwBLAQCwIS+wADywATywAjywFTywFjywFzywIjywBrA4/bAHPLAIPLAPPLAQPLARPLAc" +
            "sA8/sB08sB48sCOwM/2wIDywC7ALP7AMPDEwJTMyBwcGBiMiJjc3IQcGBiMiJjc3NjMzEzY3NzczMgcHAzMTAZ0ZGQYNAxQJCQ0EBv7UBgMUCQkNBA0GGRvZ" +
            "AggIDckXBtHPxqEyGTEJEQ4MGBgJEQ4MMRkCdAkHBAIYGv2oAlgAAQAyAAACFQK8AB4ASgEAsAiwCz+wCTywCjywCzywArAz/bADPLAEPLAOsA8/sA88sBA8" +
            "sBE8sBWwM/2wFjywFzywHi+wADywATywGLAz/bAZPLAaPDEwASMDMzIWBwYGIyMiNxM2MzMyFgcGBiMjBzMyFgcGBgFAflHiCQsCAxAM+hoHrgYb+gkKAgIR" +
            "DOJDfgkKAgIQAV7+1BAJCRAZAooZEAkJEPoRCQkPAAEANf/9AqwCvAAwADQBALAVsAs/sBY8sBc8sB48sC6wDz+wAzywBDywBTywJzywKDywKTywLzywMDyw" +
            "A7APPzEwAQMTNjMyFgcGBwMTFAcGBiMiJwMDBiMiJjcTAwYHBwYmNzcTAzU0NjMyFxMTNjYzMgHgSeUKEAsLAwIF6kMBAhQJEANBVQgYBhAEVfAECA4LCwIH" +
            "908XCw0DTkgDEwoYAqP+8AEcDQ4KBgf+3/6uCgQJDg8BSv7BGQsOAT3+uAUFBAMTCAwBUgEhDQUTDf7mAQ4LDgABAFIAAAImArwAUQCGAbBLL7BMPLBNPLA3" +
            "sCn9sDg8sDk8sCMvsCQ8sCU8sAKwKv2wEC+wEjywF7Ar/bAYPACwCrALP7ALPLAMPLANPLAasDP9sBs8sBw8sB08sEewDz+wSDywSTywSjywOrAz/bA7PLA8" +
            "PLA9PLAmL7AnPLAoPLApPLAtsDP9sC48sC88sDA8MTABFhYHBwcHBgYGBiMjIicmJic3NjYzMhYVBhYzMzI2NjY3NzY1NCYjIyImNzY2MzMyNjY2Nzc2NjU0" +
            "JiMjIgcGIyImNzY2NjYzMzIWFRQGBwcGAa4PGQEBAxsIJzQ9HzIZGCAgAgICFAsICgIrIjIUKSMaBhsDKyJLCwoDAhEMSxUpIhoGDQEDKyMjPS4MDwoMAwYp" +
            "MzQRIzQ/AgMNFAF3Di0dEhNkHzYpGAgQNisGBRQNCB8yDxslFWQMCx8uDgoGFBAbJBUyBw0GICo8Dw4LFiUaD0AwCRMKMk0AAAEANwACAkoCxAAaAAQBADEw" +
            "AQMGIyImNxMBBiMiJjcTNjYzMhYHAwE2MzIWAkauBhkHEASQ/nENEAsIA64CFAoJDAOPAY8OEAgKAqj9dhkLDgIY/d4SEAwCiggRDQz96AIiEg8AAAIANf/8" +
            "AkgDIAAMACcAKQEAsAwvsAA8sAE8sAI8sAWwM/2wBjywBzywCDywD7ALP7AQPLARPDEwASMiNzY2MzMyFgcGBhcDBiMiJjcTAQYjIiY3EzY2MzIWBwMBNjMy" +
            "FgHdZRkHAhANZQkLAgMQXK4IGAcPBJD+cQ4QCgkErgIUCgkMA5ABjw4QCAoC7hkFFBAJCRBK/XUZDA0CGf3cEhANAosIEAwM/eYCJBIQAAEANQAAAkgCvAAi" +
            "ACkBALADsAs/sAQ8sAU8sB88sCA8sBGwDz+wCjywCzywDDywEjywEzwxMAEHBwYjIiY3EzY2MzIWBwMBNjMyFgcGBwcTFQYUBwYGIycnAR1xQQgYBw8ErgIU" +
            "CgkMA1cBWwoMCQwCAQjxTAEBAhQKCgcBem/yGQwNAooIEQ0M/rsBVAoPCgUK7P58BwEDAQoOAwsAAQA1AAACfQK8ABQALgEAsBGwDz+wEjywEzywFDywB7Az" +
            "/bAIPLACsAs/sAM8sAQ8sAo8sAs8sAw8MTABAwYjIiY3EyMBBiMiJjc3ATYzMzICd64IGAcPBKdq/pQKEgoNAwQBdwsSlRgCo/12GQwNAnH9iBINCwgCihIA" +
            "AAEANQAAAqwCwAAfABgBALACsAs/sAM8sAQ8sA88sBA8sBE8MTABAwYjIiY3EwcGIyInJwMGIyImNxM2MzIWFxMBNjMyFgKprggYBw8Elt0MDgsGVpYIGAcP" +
            "BK4IFwcGBWUBAQ0QCQgCo/12GQwNAjH5Dw/5/c8ZDA0Cih0GCv7eASIQEAAAAQA1AAACSAK8AB0AOgEAsAAvsAE8sA+wM/2wEDywGbAPP7AEPLAFPLAGPLAa" +
            "PLAbPLASsAs/sAo8sAs8sAw8sBM8sBQ8MTATMxM2NjMyFgcDBiMiJjcTIwMGIyImNxM2NjMyFgfP+koCFQoJCwOuCBcHEARX+lcIGAcPBK4CFAoJDAMBkAET" +
            "CBENDP12GQwNAUX+uxkMDQKKCBENDAACAFUAAAIoArwAGQAuAGQBsAkvsAo8sAs8sCewKv2wKDywKTywFi+wFzywGDywHbAp/bAePLAfPACwBbALP7AGPLAH" +
            "PLAIPLAqsDP9sCs8sCw8sC08sBKwDz+wEzywFDywFTywILAz/bAhPLAiPLAjPDEwAQMGBgYGIyMiJjU0NjcTNjY2NjMzMhYVFAYDEzY2NTQmIyMiBgcDBhUU" +
            "FjMzMjYCI2sIJzM9HzIyQQMCawgnND0fMjQ+AqBrAQMrIjIpSwtrAyoiMilLAib+cB82KRhCMAkRCgGQHjcpGD8wCRT+ZgGQBw0GICo7Kf5wDAwgLDkAAQA1" +
            "AAACSwK8ABMALgEAsBCwDz+wETywEjywEzywB7Az/bAIPLAKsAs/sAI8sAM8sAQ8sAs8sAw8MTABAwYjIiY3EyMDBiMiJjcTNjMhMgJFrggXBxAEp/qnCBgH" +
            "DwSuBhoBLRcCo/12GQwNAnH9jxkMDQKKGQAAAgA1AAACKAK8AAwAIwBQAbAaL7AbPLAcPLAIsCn9sAk8sAo8ALABL7ACPLADPLAjsDP9sA08sA48sBawDz+w" +
            "FzywGDywGTywC7Az/bAAPLAMPLAQsAs/sBE8sBI8MTABAzMyNjc3NjY1NCYjAyMDBiMiJjcTNjMzMhYVFAYHBwYGBgYBElCWKEsMGgEDKyJelkkIGAcPBK4G" +
            "Gq80PgIDGggnND0Civ7UOStkBw0GICr+ov7tGQwNAooZPzAJFApkHzYpGAAAAQBVAAACFQK8ACQAUAGwAy+wBDywBTywGrAp/bAbPLAcPACwJLALP7AAPLAB" +
            "PLACPLAdsDP9sB48sB88sCA8sAuwDz+wDDywDTywDjywErAz/bATPLAUPLAVPDEwISMiJjU0NxM2NjY2MzMyFgcGBiMjIgYHAwYGFRQWMzMyFgcGBgFFfTJB" +
            "BWsIJzQ9H30JCwICEgx9KUoMawICKiN9CQwCAxFDMA8UAZAeNykYEAkJEDkr/nAHDQYgKhAJCRAAAQDLAAACRwK8ABQAMQEAsAawDz+wBzywCDywCTywAbAz" +
            "/bACPLADPLANPLAOPLAPPLARsAs/sBI8sBM8MTA3EyMiNzY2MyEyFgcGBiMjAwYjIibPp30ZBwESDQEtCQoCAhEMfqcIGAcPGQJxGQUUEAkJEP2PGQwAAQBk" +
            "AAACSAK8AC0AWQGwBS+wBjywErAp/bATPLAUPACwI7ALP7AkPLAlPLAmPLApsDP9sCo8sCs8sCw8sAEvsAI8sAM8sBWwM/2wFjywFzywGrAPP7ALPLAMPLAN" +
            "PLAbPLAcPDEwJTcjIiYnNTc3NzY2MzIWBwcGBhUUFjMzEzY2MzIWBwMGBgYGIyMiNzY2MzMyNgGGKJYqPgoBBDwCFAoJDAM8AQMqI5ZXAhUKCQsDjQgnMz0f" +
            "fRkHARENfSlLlpYwLBoQEOEIEQ0M4QcNBiAqAUUIEQ0M/fMfNikYGQUUOQAAAwCJAAACygK8AA4AHQBIAI4BsCMvsCQ8sCU8sBqwKv2wGzywHDywOS+wOjyw" +
            "OzywC7Aq/bAMPLANPACwRbALP7BGPLBHPLAdsED9sAI8sAM8sAQ8sA88sBA8sDYvsCw8sC08sC48sDc8sDg8sA6wM/2wADywATywETywEjywEzywHy+wIDyw" +
            "ITywQTywQjywQzywMbAPP7AyPLAzPDEwASMDMzI2NjY3NzY2NTQmATMTIyIGBwcHBwYGFRQWFzcjIicmNTQ2Nzc2NzY2MzM3NjYzMhYHBzMyFhUUBwcGBwYG" +
            "IyMHBiMiJgIjMl0yHT00KAgNAwI//tkyXTItWh0OCBEDAj83ITJQLRwEAw0XSSNTKDIUAhQKCQwDFDJFVAcNFkoiUioyIQgYBw8CJv6iGCo2HjIKEwkwQP6i" +
            "AV4zKRoQQgoTCTBAr304JzcNGA0yUzocH0sIEQ0MS1RAGxkyUTwbIH0ZDAAAAQA2AAACewK9ACQALAEAsBWwCz+wDzywEDywETywFjywFzywA7APP7AEPLAF" +
            "PLAhPLAiPLAjPDEwARMTNjMyFgcGBwMTFgcGBiMiJwMDBiMiJjc2NjcTAycmNjMyFgEaTOYKDwsLAwIE/VUCAwIVCg8BTuQLDwsLAgIDA/xUAQEYCggHArD+" +
            "5AEcDQ8KBgb+xv7IBggKDg4BHP7kDg4KAwcEATgBOgwGEwcAAAEAMv+cAkgCvAAeAD0BALAAL7ABPLAJPLAKPLALPLAPsD39sBA8sBE8sBSwCz+wFTywFjyw" +
            "GrAPP7AEPLAFPLAGPLAbPLAcPDEwNzMTNjYzMhYHAzMyBwcGBiMiJjc3ISI3EzY2MzIWB3H6qAIVCgkLA6gZGggaAhUJCQwDFP67GQavAhQKCQwDMgJxCBEN" +
            "DP2PGmMJEA0MSxgCiwgRDQwAAAEApgAAAkgCvAAjAEgBsAUvsAY8sBKwKf2wEzywFDwAsCCwCz+wITywIjywFbBE/bAWPLAXPLABL7ACPLADPLAasA8/sAs8" +
            "sAw8sA08sBs8sBw8MTAlEyMiJic1Nzc3NjYzMhYHBwYGFRQWMzMTNjYzMhYHAwYjIiYBZUmWKj4KAQQ8AhQKCQwDPAEDKiOWVwIVCgkLA64IFwcQGQETMCwa" +
            "EBDhCBENDOEHDQYgKgFFCBENDP12GQwAAAEAMgAAAqwCvAAeAEIBALATsAs/sBQ8sBU8sBY8sAmwM/2wADywATywCjywGrAPP7AEPLAFPLAGPLANPLAOPLAP" +
            "PLAbPLAcPLAEsA8/MTA3MxM2NjMyFgcDMxM2NjMyFgcDBiMhIjcTNjYzMhYHcZaoAhMKCQ0DqJaoAhQKCQwDrgcZ/nAZB64CFAoJDAMyAnEIEQ0M/Y8CcQgR" +
            "DQz9dhkZAooIEQ0MAAEAMv+cAqwCvAAnAFEBALAJL7AAPLABPLAKPLALPLAfPLAgPLAPsD39sBA8sBE8sBSwCz+wFTywFjywGrAPP7AEPLAFPLAGPLAbPLAc" +
            "PLAjPLAkPLAlPLAEsA8/MTAlMxM2NjMyFgcDMzIHBwYGIyImNzchIjcTNjYzMhYHAzMTNjYzMhYHATmWqAIVCgkLA6gZGggaAhUJCQwDFP5XGQavAhQKCQwD" +
            "qJaoAhQKCQwDMgJxCBENDP2PGmMJEA0MSxgCiwgRDQz9jwJxCBENDAACAJYAAAI8ArwADAAnAFsBsBIvsBM8sAmwKf2wCjywCzwAsBqwCz+wGzywHDywHTyw" +
            "ArAz/bADPLAEPLAksA8/sCU8sCY8sCc8sB+wM/2wIDywITywDi+wDzywEDywDLAz/bAAPLABPDEwASMDMzI2Nzc2NjU0JgMDMzIWFxUHBwcGBgYGIyMiNxMj" +
            "Ijc2NjMzMgG8llGWKUsLGwEDKmJKlihGBQIDGwgnMz0frxkHp0sZBwESDWQYAV7+1DspZAcNBiAqAUX+7TMpGhAQZB82KRgZAnEZBRQAAAMAMgAAAnoCvAAM" +
            "ABgALwBQAbAeL7AfPLAVsCv9sBY8sBc8ALAlsAs/sAI8sAM8sAQ8sCY8sCc8sCg8sA+wM/2wEDywETywLLAPP7AJPLAKPLALPLAtPLAuPLAJsA8/MTABAwYj" +
            "IiY3EzY2MzIWASMDMzI2Nzc2NTQmAwMzMhYXFQcHBgYGBiMjIjcTNjYzMhYCd64IGAcPBK4CFAoJDP6sZFFkKUsLGwMqL0pkLEAIAh8IJzM9H30ZB64CFAoJ" +
            "DAKj/XYZDA0CiggRDf6v/tQ5K2QMCx8uAUX+7TMpGhB0HzYpGBkCiggRDQAAAgAyAAAB2QK8AAsAIgBNAbARL7ASPLAIsCv9sAk8sAo8ALAYsAs/sBk8sBo8" +
            "sBs8sAKwM/2wAzywBDywH7APP7AgPLAhPLALsET9sAA8sAE8sA0vsA48sA88MTABIwMzMjY3NzY1NCYDAzMyFhcVBwcGBgYGIyMiNxM2NjMyFgFYllGWKUsL" +
            "GwMqYUqWLEAIAh8IJzM9H68ZB64CFAoJDAFe/tQ5K2QMCx8uAUX+7TMpGhB0HzYpGBkCiggRDQAAAQAyAAACKAK8ACsAZAGwGC+wGTywGjywC7Ap/bAMPLAN" +
            "PACwIbALP7AiPLAjPLAkPLAnsDP9sCg8sCk8sCo8sBSwDz+wFTywFjywFzywDrAz/bAPPLAQPLARPLABL7ACPLADPLAGsDP9sAc8sAg8MTAlNyMiNzY2MzM3" +
            "NjY1NCYjIyI3NjYzMzIWFRQGBwMGBgYGIyMiNzY2MzMyNgGGNq8aBwIRDa8oAQMrIq8ZBwESDa80PgIDawgnMz0frxkHARENrylLlsgYBhSWBw0GICoZBRQ/" +
            "MAkUCv5wHzYpGBkFFDkAAgA1AAACXAK8ABEAOgB4AbApL7AqPLArPLALsCr9sAw8sA08sBwvsB08sB48sAKwK/2wAzywBDwAsCSwCz+wJTywJjywMDywMTyw" +
            "MjywDrAz/bAPPLAQPLAYsA8/sBk8sBo8sDc8sDg8sDk8sAWwM/2wBjywBzywLS+wLjywE7Az/bAUPDEwJRM2NTQmIyIGBwMGFRQWMzI2AwMzNzY3NjMyFxYV" +
            "FAYHAwYHBiMiJicmNTQ3NyMDBiMiJjcTNjYzMhYBuGsEKiMsRwxrBCkkK0mUSjIoEzkzQDkjGAQDaxI6Mz8bMBIXBjYyVwgYBw8ErgIUCgkMlgGQDRAgJzgs" +
            "/nAPDyAmOAI5/u2WRSsmJhopCxYM/nBFKyYSFBgrFRjI/rsZDA0CiggRDQAAAgA2AAACSwK8AAwALABhAbAaL7AbPLAcPLAJsCr9sAo8sAs8ALAosAs/sBA8" +
            "sBE8sBI8sCk8sCo8sAywRP2wADywATywIrAPP7AjPLAkPLAlPLACsDP9sAM8sAQ8sAwQsA2wM/2wDjywGDywGTwxMAEzEyMiBgcHBgYVFBYXIwMGIyImNzY2" +
            "NxMiJjU0Nzc2NjY2MzMyBwMGIyImNwEmllCWKUsLGgEDKqtj5woOCwsCAgMC0zI7BhoIJzQ9H7AXBq4IFwcQBAFeASw7KWQHDQYgKjL+4Q0OCgMHAwEHPi8U" +
            "FWQeNykYGf12GQwNAAIASf/+AeQB9AAMACkAPAEAsBewCz+wEzywGDywGTywGjywCLAz/bAJPLAKPLALPLAisA0/sCM8sCQ8sCU8sAGwM/2wAjywAzwxMCUT" +
            "IyIGBwMGFjMzMjYXFgcGBiMnJiYnBiMjIiY1NDY3EzY2MzMyBwMGFgFHXpYVJQZQBhUVZBUlTBEGAhILCAsPCSYuZCMqAwFQC0krrxkHZAUIZAFeHRX+1BUd" +
            "HR8GEgoQAgMPECIpIAcNBwEsJj4Z/okPHAAAAgBJAAACFQK8AA8ANwBVAQCwHLALP7AdPLAePLAfPLALsDP9sAw8sA08sA48sC+wDz+wMDywMTywMjywNrAz" +
            "/bAQPLA3PLAnsA0/sCg8sCk8sAOwM/2wBDywBTywBjywFTwxMCUTNiYjIyIGBwMGFjMzMjYDFxczMhYVFAYHAwYGIyMiJjU0NjcTNjYzMycnJjc2NjMzMhYH" +
            "BgYjAUdQBhUVZBUmBVAGFRVkFSYMiAEBCAUDAVALSStkIisDAVALSipEdgUCAQIUDfoJCwICEgxkASwVHR4U/tQVHR4COrICFA0LFgT+1Ck7KiAGDQcBLCo6" +
            "nQsGBQkMEAkJEAADAEkAAAHNArwADgAeAD8AUgEAsCqwCz+wKzywLDywLTywGrAz/bAbPLAcPLAdPLA1sA8/sDY8sDc8sAuwM/2wDDywDTywILANP7ABPLAh" +
            "PLAiPLASsDP9sBM8sBQ8sBU8MTABBzc2Njc3NjY3NiYjIgYTEzYmIyMiBgcDBhYzMzI2EwczMhYVFAYHAwYGIyMiJjU0NjcTNjYzMhYVFAcHBwYGAQUbLQoa" +
            "EhMDBQEGFxQWIjtQBhUVZBUmBVAGFRVkFSYVG0QjKgMBUAtJK2QiKwMBhgtJKyQpBAYGCBgCWGQaBhINEwMLBBYcGf3zASwVHR4U/tQVHR4BthIpIAcNB/7U" +
            "KTsqIAYNBwH0LDgoIA8NEgwOGAAAAQBKAAABzAH0ADgAOQEAsAWwCz+wBjywBzywL7Az/bAwPLAxPLAyPLAhsA0/sCI8sCM8sCQ8sBKwM/2wEzywFDywFTwx" +
            "MCUHBgYHByMiJjU0NzY3NzY3NiYjIyIGBgYjIiY3NzY2NjYzMzIWFRQHBgcHBgcGFjMzMjY2NjMyFgF0BA4tGyBkJCgDCyj/EgYFEhdkDxkWEwkKDAMEBhwj" +
            "Iw5kJCgDCij/EwYFERhkDxgWFAkLC0wKFh4JBSogDA4qHsAPFRQeEBIQDgoKDRgSCyogDA4qHsAPFRAiEBIQDgACAEkAAAICArwADAAsAFIBALAhsAs/sCI8" +
            "sCM8sCQ8sAiwM/2wCTywCjywCzywF7APP7AYPLAZPLAaPLARsDP9sBI8sBM8sBQ8sCywDT+wDTywDjywAbAz/bACPLADPDEwJRMjIgYHAwYWMzMyNgMzNzYm" +
            "IyMiNzY2MzMyFhUUBwMGBiMjIiY1NDY3EzY2AUdelhUmBVAGFRVkFSYmlhsFFRWvGQcBEg2vIioDhgtJK2QiKwMBUAtKZAFeHhT+1BUdHgGkZBUdGQUUKyAL" +
            "Dv4MKTsqIAYNBwEsKjoAAgBJAAABzQH0AAkAKgBNAQCwFbALP7AWPLAXPLAYPLAOsDP9sA88sBA8sBE8sCCwDT+wITywIjywIzywBbAz/bAGPLAHPLAIPLAq" +
            "L7AKPLALPLABsDP9sAI8MTATBzM3NiYjIyIGFyMHBhYzMzIWBwYGIyMiJjU0NjcTNjYzMzIWFRQGBwcGzyHIIQYVFWQVJazhIQYVFa8JDAIDEQyvIyoDAVAL" +
            "SStkIisDASgHAZB9fRUdHcR9FR0QCQkQKSAHDQcBLCY+KSAGDgeWGQABADb//gJEAfQAMgA6AQCwFbALP7APPLAQPLARPLAWPLAXPLAePLAosA0/sAU8sAY8" +
            "sCk8sCo8sC88sDA8sDE8sAWwDT8xMAEHNzc2NzIWBwcHFxcHBgYjIicnBwYjIiY3NwcGBwcGJjc3NycnNyY2MzIXFzc2NjMyFgGRMLYJAwsIDgIIx1UCAgIU" +
            "CgsGTjAHGgYPBDCzBQYNCgwDCMNRAgEBFwsNBEswAhMKCQ4B27XDBwICDgoP09MHCAoOC8O1GQwNs8EFBAICEgkO09MHCAUTC8GzCBENAAEARAAAAbMB9ABF" +
            "AGQBALAJsAs/sAo8sAs8sAw8sBawM/2wFzywGDywGTywO7ANP7A8PLA9PLA+PLAtsDP9sC48sC88sDA8sAkQsBGwOf2wEjywEzywJS+wJjywJzywKDywHrAz" +
            "/bAfPLAgPLAhPDEwJRYVFAcHBgYGBiMjIiYnNzQ2MzIWFhYzMzI2Nzc2JiMjIiY3NjYzMzI2Nzc2JiMjIgYHBwYmNzc2NjY2MzMyFhUUBwcGBgFmEgQUBRsk" +
            "KxVMHioEARYKCggIDhBMFCsGFAUaFTILCwMBEw0yFCsFFAUZFTIZGhQOCgsCBAYaISIOMiQtAxQGGfoVGg8NSxMkHBEjIgkJDxAUEB0VSxMfDgsFFB4USxQe" +
            "HhIEAhIICg8ZEgosIAwMSxgjAAEASQAAAeEB9AAcADEBALACsAs/sAM8sAQ8sAU8sBSwM/2wFTywFjywGbANP7ANPLAOPLAPPLAaPLAbPDEwAQMGIyMiJjU0" +
            "NjcTNjYzMhYHAwYWMzMTNjYzMhYB3XgHGa8jKgMBZAIUCgkNBGQGFRWWcgIUCgkNAdv+PhkpIAcNBwF3CBENDP6JFR0BqQgRDQAAAgBJAAAB4QK8AA0AKgBN" +
            "AQCwELALP7ARPLASPLATPLAisDP9sCM8sCQ8sAawDz+wBzywCDywCTywDbAz/bAAPLABPLACPLAnsA0/sBs8sBw8sB08sCg8sCk8MTABIyImNzY2MzMyFgcG" +
            "BhcDBiMjIiY1NDY3EzY2MzIWBwMGFjMzEzY2MzIWAahkCgoDARIMZAkKAgIRKXgHGa8iKwMBZAIUCgkNBGQGFRWWcgIUCgkNAooOCwUUEAkJEK/+PhkqIAYN" +
            "BwF3CBENDP6JFR0BqQgRDQABADUAAAHhAfQAHwAjAQCwDLALP7AFPLAGPLAHPLANPLAOPLAasA0/sBs8sBw8MTABBxcVBgYjIicnBwcGIyImNxM2NjMyFgcH" +
            "JTYzMhYHBgHSx1kBFgkMBVZHKwgXBxAEeAIVCgkMBDkBDQsKCQwCAwHIqvgOCQ8M7DyjGQwNAcIIEQ0M1eQJDwsKAAEANgAAAeQB9AAUAC4BALARsA0/sBI8" +
            "sBM8sBQ8sAewM/2wCDywArALP7ADPLAEPLAKPLALPLAMPDEwAQMGIyImNxMjAwYjIiY3NxM2MzMyAd14CBgHDwRyadMJFAoMAgLdCRWWGQHb/j4ZDA0Bqf5S" +
            "FA4KBgHCFAAAAQA1AAACEgH1AB8AIwEAsAKwCz+wAzywBDywDzywEDywETywFrANP7AXPLAYPDEwAQMGIyImNxMHBiMiJycDBiMiJjcTNjYzMhcXNzYzMhYC" +
            "D3gIGAcPBGKSCw4LBj5iCBgHDwR4AxQKDQRNtQwNBBAB2/4+GQwNAW+cDg6c/pEZDA0BwgsOC8HBDA8AAAEANQAAAeEB9AAdADoBALAAL7ABPLAPsDP9sBA8" +
            "sBmwDT+wBDywBTywBjywGjywGzywErALP7AKPLALPLAMPLATPLAUPDEwEzM3NjYzMhYHAwYjIiY3NyMHBiMiJjcTNjYzMhYHrsg1AhQKCQ0EeAgYBw8ENcg1" +
            "CBgHDwR4AhQKCQ0EARPICBENDP4+GQwNyMgZDA0BwggRDQwAAAIASQAAAc0B9AAVACUAPAEAsAOwCz+wBDywBTywBjywIbAz/bAiPLAjPLAkPLAOsA0/sA88" +
            "sBA8sBE8sBmwM/2wGjywGzywHDwxMAEDBgYjIyImNTQ2NxM2NjMzMhYVFAYDEzYmIyMiBgcDBhYzMzI2AclQC0oqZCMqAwFQC0krZCIrA4NQBhUVZBUlBlAG" +
            "FRVkFSUBkP7UKjopIAcNBwEsJj4pIAYO/s0BLBUdHRX+1BUdHQAAAQA1AAABzQH0ABoAMQEAsBOwDT+wFDywFTywFjywCbAz/bAKPLALPLACsAs/sAM8sAQ8" +
            "sA08sA48sA88MTABAwYjIiY3EzYmIyMDBiMiJjcTNjMzMhYVFAYByWQIGAcPBGQGFRWWcggYBw8EeAcZryIrAwGQ/okZDA0BdxUd/lcZDA0BwhkpIAYOAAAC" +
            "AAD/OAHNAfQACQAfAD4BALAfsAs/sAo8sAs8sAGwM/2wAjywAzywFLANP7AVPLAWPLAXPLAIsDP9sAA8sAk8sA6wGD+wDzywEDwxMBMDMzI2NxM2JiMDIwcG" +
            "BiMiJjcTNjMzMhYVFAYHAwYG3WyWEygFUAYVFXmWLwIVCQkMA64HGa8iKwMBUAtKAcL+cB4UASwVHf4+rwkQDQwCihkqIAYNB/7UKTsAAAEASQAAAd8B9AAg" +
            "ADwBALAgsAs/sAA8sAE8sAI8sBmwM/2wGjywGzywHDywCrANP7ALPLAMPLANPLARsDP9sBI8sBM8sBQ8MTAhIyImNTQ2NxM2NjMzMhYHBgYjIyIGBwMGFjMz" +
            "MhYHBgYBRa8jKgMBUAtJK68JCwICEQyvFSUGUAYVFa8JDAIDESkgBw0HASwmPhAJCRAdFf7UFR0QCQkQAAEANQAAAmMB9AAiAEUBALAKsA0/sAs8sAw8sA08" +
            "sAGwM/2wAjywGzywHDywHTywH7ALP7AEPLAFPLAGPLAUPLAVPLAWPLAgPLAhPLAUsAs/MTAlEyMDBiMiJjcTNjMhMhYVFAYHAwYjIiY3EzYmIyMDBiMiJgEB" +
            "cpZyCBgHDwR4BxkBRSIrAwFkCBgHDwRkBhUVZHIIGAcPGQGp/lcZDA0BwhkpIAYOB/6JGQwNAXcVHf5XGQwAAQAZ/zgB4QH0ACkASgEAsB6wGD+wHzywIDyw" +
            "ITywJbAz/bAmPLAnPLAoPLABsAs/sAI8sAM8sBKwM/2wEzywFDywF7ANP7ALPLAMPLANPLAYPLAZPDEwBTcjIiY1NDY3EzY2MzIWBwMGFjMzEzY2MzIWBwMG" +
            "BiMjIiY3NjYzMzI2AREbliIrAwFlAhMKCQ0DZQYXE5ZzAhMKCQ0DmwtKKpYHDgMCEA6WFSVkZCogBg0HAXgIEAwM/ogVHQGqCBAMDP3AKDwPCwYSHQAAAwBV" +
            "/zgCVwJYAA4AHABJAI8BsCEvsCI8sCM8sBmwKv2wGjywGzywNy+wODywOTywC7Ap/bAMPLANPACwRrAYP7BHPLBIPLAcsEL9sAI8sAM8sAQ8sA88sBA8sDSw" +
            "DT+wKzywLDywNTywNjywDrAz/bAAPLABPLARPLASPLATPLAesAs/sB88sCA8sEI8sEM8sA4QsC+wPP2wMDywMTwxMAEjAzMyNjY2Nzc2NjU0JgEzEyMiBgYG" +
            "BwcGFRQWFzcjIiY1NDY3NzY2Nzc3Mzc2NjMyFgcHMzIWFRQGBwcGBgcHBwcjBwYGIyImAdcybDITKSMbBTYCAir+2zJsMhMpIxsFNgMoGi8yND8CAzYMRi8c" +
            "ITIUAhQKCQ0EFDI0PwIDNgtGMBwREDIvAhUJCQwBw/5vEBwkFMgHDQcgKv5vAZEQHCUUyAwLHy7grkAwCRMKyCxQEAgDSwgQDAxLQTAJEwrILEwTBwMBrgkR" +
            "DgAAAQA2//wB4AH4ACQAHQEAsAawCz+wBzywCDywDTywGLANP7AZPLAaPDEwAQcXFgcGBiMiJycHBwcGJjc2Njc3Jzc0NjMyFxc3Nzc2FgcGBgHXsD4CAwIU" +
            "Cg4ENZkLDQsLAgIDArA+ARYKDgQ1mAwNCwsCAgMBz9XVBgcKDg25uQkEBBQIAwcD1dYNCQ8NurkJBAQUCAMHAAABAEn/nAHhAfQAJQBAAQCwJS+wADywATyw" +
            "CTywCjywCzywD7A9/bAQPLARPLAUsAs/sBU8sBY8sB6wDT+wBDywBTywBjywHzywIDwxMDczEzY2MzIWBwMzMgcHBgYjIiY3NyMiJjU0NjcTNjYzMhYHAwYW" +
            "o5ZyAhUKCQwEchoZCBoCFAkJDQMUyCMqAwFkAhQKCQ0EZAYVMgGpCBENDP5XGmMJEA0MSykgBw0HAXcIEQ0M/okVHQAAAQCFAAAB4QH0ACAAPAEAsAqwCz+w" +
            "CzywDDywILBD/bAAPLABPLAZsA0/sAQ8sAU8sAY8sBo8sBs8sA+wQ/2wEDywETywDxAxMBMzNzY2MzIWBwMGIyImNzcjIiY1NDY3NzY2MzIWBwcGFuCWNQIU" +
            "CgkNBHgIGAcPBDWWIyoDASgCFAoJDQQoBRUBE8gIEQ0M/j4ZDA3IKSAHDQeWCBENDJYVHQABAEkAAAJ3AfQAJQBFAQCwC7ALP7AMPLANPLAOPLABsDP9sAI8" +
            "sB08sB48sB88sCKwDT+wBTywBjywBzywFjywFzywGDywIzywJDywBbANPzEwAQMzEzY2MzIWBwMGIyEiJjU0NjcTNjYzMhYHAwYWMzMTNjYzMhYBq3KWcgIU" +
            "CgkNBHgHGf67IyoDAWQCFAoJDQRkBhUVZHICFAoJDQHb/lcBqQgRDQz+PhkpIAcNBwF3CBENDP6JFR0BqQgRDQABAEn/nAJ3AfQALgBUAQCwCS+wADywATyw" +
            "CjywEjywEzywFDywLjywGLA9/bAZPLAaPLAdsAs/sB48sB88sCewDT+wBDywBTywBjywDTywDjywDzywKDywKTywBLANPzEwNzMTNjYzMhYHAzMTNjYzMhYH" +
            "AzMyBwcGBiMiJjc3ISImNTQ2NxM2NjMyFgcDBhajZHMCEwoJDQNzlnMCFAoJDANzGhgGGwIUCQkNAxT+oiMqAwFlAhMKCQ0DZQYVMgGqCBAMDP5WAaoIEAwM" +
            "/lYZYwkRDgxKKSAHDQcBeAgQDAz+iBUdAAIAlgAAAfUB9AAJACIASgEAsBWwCz+wFjywFzywGDywArAz/bADPLAEPLAfsA0/sCA8sCE8sCI8sBqwM/2wGzyw" +
            "HDywCy+wDDywDTywCbAz/bAAPLABPDEwJSMHMzI2Nzc2JicHMzIWFRQGBwcGBiMjIjcTIyI3NjYzMzIBmpYvlhUlBhQFFWg1liIrAwEUC0oqrxkHcksaBwES" +
            "DWQZ4a8dFUsVHfrIKSAGDgdLKjoZAakZBRQAAwAyAAACEwH0AAwAFgAsAD8BALAisAs/sAI8sAM8sAQ8sCM8sCQ8sCU8sA+wM/2wEDywETywKbANP7AJPLAK" +
            "PLALPLAqPLArPLAJsA0/MTABAwYjIiY3EzY2MzIWASMHMzI2Nzc2JicHMzIWFRQGBwcGBiMjIjcTNjYzMhYCD3gIGAcPBHgCFAoJDf7xZC9kFSUGFAUVNjVk" +
            "IisDARQLSip9GQd4AhQKCQ0B2/4+GQwNAcIIEQ3++q8dFUsVHfrIKSAGDgdLKjoZAcIIEQ0AAAIAMgAAAZEB9AAJAB8APAEAsBWwCz+wFjywFzywGDywArAz" +
            "/bADPLAEPLAcsA0/sB08sB48sAmwQ/2wADywATywCy+wDDywDTwxMCUjBzMyNjc3NiYnBzMyFhUUBgcHBgYjIyI3EzY2MzIWATaWL5YVJQYUBRVoNZYiKwMB" +
            "FAtKKq8ZB3gCFAoJDeGvHRVLFR36yCkgBg4HSyo6GQHCCBENAAEAMgAAAc0B9AAnAFABALAdsAs/sB48sB88sCA8sCOwM/2wJDywJTywJjywErANP7ATPLAU" +
            "PLAVPLAMsDP9sA08sA48sA88sAcvsAg8sAk8sAGwM/2wAjywAzwxMCU3IyImNzY2MzM3NiYjIyI3NjYzMzIWFRQGBwMGBiMjIjc2NjMzMjYBRyFkDAkDAhEN" +
            "ZCEGFRWvGgcBEg2vIisDAVALSiqvGQcBEQ2vFSVkfQ8KBRR9FR0ZBRQpIAYOB/7UKjoZBRQdAAIANQAAAf8B9AAPADYAXAEAsCCwCz+wITywIjywIzywLDyw" +
            "LTywLjywC7Az/bAMPLANPLAOPLAVsA0/sBY8sBc8sBg8sDM8sDQ8sDU8sAOwM/2wBDywBTywBjywKS+wKjywEbAz/bASPDEwJRM2JiMjIgYHAwYWMzMyNgMH" +
            "Mzc2NjMzMhYVFAYHAwYGIyMiJjU0Njc3IwcGIyImNxM2NjMyFgF5UAYVFTIVJQZQBhUVMhUlkDUyIQtJKzIiKwMBUAtLKTIjKgMBITI1CBgHDwR4AhQKCQ1k" +
            "ASwVHR0V/tQVHR0BjMh9Jj4qIAYNB/7UKTspIAcNB33IGQwNAcIIEQ0AAAIANv/8AeQB9AAfACkASgEAsAKwCz+wAzywBDywCzywKbBD/bAgPLAhPLAcsA0/" +
            "sB08sB48sB88sCKwM/2wIzywJDywKRCwB7Az/bAIPLASPLATPLAUPDEwAQMGIyImNzcjBwcHBiY3NjY3NyMiJjU0Njc3NjYzMzIFMzcjIgYHBwYWAd14CBgH" +
            "DwQ1Vq4LDQsLAgIDApsIIyoDARQLSSuvGf78li+WFSUGFAUVAdv+PhkMDcjUCQQEFAgDBwO8KSAHDQdLJj7hrx0VSxUdAAAC//7/lwDSAC0ADQAbAAQBADEw" +
            "Fzc3NiYjIgcHBwYWMzI3Nzc2JiMiBwcHBhYzMjM0AwQQCBMKNAMEDgoPcjQDBBAIEwo0AwQOCg9WZAcLDRNkBwkPE2QHCw0TZAcJDwADAGgAAAFnADIACwAX" +
            "ACMAPgEAsCCwCz+wCDywCTywCjywFDywFTywFjywITywIjywGrAz/bACPLADPLAEPLAOPLAPPLAQPLAbPLAcPDEwNzY2MzIWBwYGIyImNzY2MzIWBwYGIyIm" +
            "NzY2MzIWBwYGIyImawITCgYPAgMSCwsKZwITCgYPAgMSCwsKZwITCgYPAgMSCwsKGQsODgsLDg8KCw4OCwsODwoLDg4LCw4PAAEAcQCWAm0BXgA1ACoBALAC" +
            "L7ADPLAEPLAVPLAWPLAXPLAjsDP9sA88sBA8sBE8sCQ8sCU8MTAlBgYjIiYnJycmIyIGBwYWMzIWBwYGIyImNTQ2NzY2MzIXFxYzMjY3NiYjIiY3NjYzMhYV" +
            "FAYCaQtKKgoYDL4JCAcVJQUGFhUJCwICEgwjKgMBC0oqGhS+Cg4VJAYFFRUMCQMCEQ0jKgP6KjoGCIIEAh0VFR0QCQkQKSAHDQcqOg6BBx0VFR0OCwUUKSAH" +
            "DQAABwC/AAAExgK8ABcAJwA9AE0AXgB0AIQAxgGwMC+wMTywMjywV7Aq/bBYPLBZPLBnL7BoPLBpPLB+sCr9sH88sIA8sAovsAs8sAw8sEewKv2wSDywSTyw" +
            "ci+wczywdDywdrAr/bB3PLB4PLA6L7A7PLA8PLBPsCv9sFA8sFE8sBUvsBY8sBc8sD+wK/2wQDywQTwAsAWwCz+wBjywBzywGjywGzywHDywYjywYzywZDyw" +
            "SrAz/bBLPLBMPLCBPLCCPLCDPLA2sA8/sCI8sCM8sCQ8sDc8sDg8sCKwDz8xMCUGBgcGBiMiJicmNTQ3Njc2MzIWFxYVFAMBBiMiJjc2NwE2MzIWBwYFBgcG" +
            "IyImJyY1NDc2NzYzMhcWFRQGATY1NCYjIgYHBhUUFjMyNgE2NTQmIyIGBwYVFBYzMjc2AQYHBiMiJicmNTQ3Njc2MzIWFxYVFAc2NTQmIyIGBwYVFBYzMjYD" +
            "SAgnHRk7HhswEhcGEzk1PRswEhgY/cMKDgsLAgMFAj4KDgoMAwH+sxI7Mz4bMBIXBhM5M0A4IxkEASIEKiMrSAwEKSQrSf60BCojLEcMBCokKSEoAwwRPDI/" +
            "GzASFwYUOTM+GzASGDkEKiMrSAwEKSQrSJYgOxYTEhITGCsWGEUrJhITGSkZAer9dgwOCgkFAooMDgoHd0UrJhIUGCsVGEUrJiYcJwsW/mQNECAnOCwPDyAm" +
            "OAG8DRAgJzgsDRAgJxgc/qBELSUSExgrFhhHKSYSExkpGRYNECAnNy0PDyAmOAABADkAXwGuAYsAJQAEAQAxMBMXNzYzMhYHBgcHFxYHBgYjIiYnJwcGIyIm" +
            "NzY3NycmNzY2MzIWrk+ICQoKDAMCC4hPBgMDEwsCBwZOiQsICgsDAgqITwUDAxILAgcBhGxsBw8KBQ1rawgKCg8EA2xsBw8KBA5rawkJCg8EAAABAG0A/ACT" +
            "ASQACAAEAQAxMBMnNjcyFxcWBnADBRMIBAEBHAEFDQ8DBQ0IDgAAAQAAAAEAAAWfxMNfDzz1AAMD6AAAAAAAAAAAAAAAAAAAAAD/lP8gBMYDVAAAAAgAAQAA" +
            "AAAAAAABAAACvP84AAAEyf+U/1QExgAaAAcAAAAAAAAAAAAAAAABBQHHACgBLAAAAJYAMwD6ALACPwBjAcIAQANSAL8CJgBbAJYAogDIAF8AyAAnAcIA+QFe" +
            "AFwAlv/+AZAAWQCWADICJgAaAcIAVQEsALwBwgA3AZAAMgHCAF4BkAAyAcIAVQHCAMwBwgBVAcIAmgCTAGUA4QAqAZAAeAFeAEgBkABSAakAtAMgAIQB9AA1" +
            "AcIAMgGQAFUBwgAyAZAAMgGQADUBwgBVAcIANQCWADUBXgAyAcIANQFeADICJgA1AcIANQHCAFUBwgA1AfQAVQHCADUBwgBAAcIAywHCAFUB9ADlArwAtgH0" +
            "ADYB9ADlAcIAMgDIACUCJgEAAMgADwFeAP8BkP/lAZAAQwGQADIBkABJAZAASQGQAEkBLABmAZAAAAGQADUAlgA1AJb/lAGQADUA+gBKAiYANQGQADUBkABJ" +
            "AZAAAAGQAEkBXgA1AZAARgEsAGcBkABJAZAAsAJYAJwBkAA2AZD//wGQADAA5gBuAJQANQDmAA4BwgByASz//gHBADICWABxBMkAvwFeADkA+gAAAZAAVgGQ" +
            "ADIBwgBVAakAdwGSAHMBLgCAAZAAOACWADUAlgA1AiYAsACWAHYBkABJArwANQGQAEkBqQBDASwAgQH0ADUBwgAyAcIAMgGQADUB9AAoAZAAMgImADUBwgBS" +
            "AcIANwHCADUBwgA1AfQANQImADUBwgA1AcIAVQHCADUBwgA1AZAAVQHCAMsBwgBkAooAiQH0ADYB9AAyAcIApgImADICWAAyAiYAlgH0ADIBwgAyAcIAMgH0" +
            "ADUBwgA2AZAASQGQAEkBkABJAZAASgGQAEkBkABJAfQANgF3AEQBkABJAZAASQGQADUBkAA2AcIANQGQADUBkABJAZAANQGQAAABkABJAiYANQGQABkCJgBV" +
            "AZAANgHCAEkBkACFAiYASQJYAEkB9ACWAcIAMgGQADIBkAAyAcIANQGQADYBkAAyAcIAVQEuAIAAlgA1AJYANQCWAHYBkABJArwANQGQAEkBLACBAfQANQHC" +
            "ADIBwgAyAZAANQH0ACgBkAAyAiYANQHCAFIBwgA3AcIANQHCADUB9AA1AiYANQHCADUBwgBVAcIANQHCADUBkABVAcIAywHCAGQCigCJAfQANgH0ADIBwgCm" +
            "AiYAMgJYADICJgCWAfQAMgHCADIBwgAyAfQANQHCADYBkABJAZAASQGQAEkBkABKAZAASQGQAEkB9AA2AXcARAGQAEkBkABJAZAANQGQADYBwgA1AZAANQGQ" +
            "AEkBkAA1AZAAAAGQAEkCJgA1AZAAGQImAFUBkAA2AcIASQGQAIUCJgBJAlgASQH0AJYBwgAyAZAAMgGQADIBwgA1AZAANgD6//4BwgBoAlgAcQTJAL8BXgA5" +
            "AG4AbQAAAAEAAAt+AAEB6AIAAAgB0AAiAAv/ngAiACT/5QAiACj/4wAiADD/5QAiADL/5QAiADT/7gAiADX/ngAiADf/twAiADj/ngAiADr/ngAiAFb/ngAi" +
            "AFf/ngAiAFn/ngAnAA3/ngAnAA//ngAnABz/zwAnACL/zwAnACv/bgAsAFb/zwAsAFf/zwAsAFn/zwAtAAv/bgAtADX/zwAtADf/ngAtADj/zwAtADr/ngAt" +
            "AFb/zwAtAFf/zwAtAFn/zwAwACL/zwAwADf/6QAwADj/zwAwADn/zwAwADr/zwAxAA3/bgAxAA//bgAxACL/ngAxACv/bgAxADX/6gAxADf/5wAxADj/5wAx" +
            "ADn/6gAxADr/5wAxADv/6gAyACL/zwAyACT/5wAyACj/6gAyADD/5wAyADL/5wAyADX/0AAyADb/5wAyADf/zwAyADj/zwAyAEH/6gAyAEX/6gAyAE//6gAy" +
            "AFX/6gAyAFb/zwAyAFf/zwA1ACL/ngA1ACT/6gA1ACj/5gA1ACv/ngA1ADD/6gA1ADL/6gA1ADT/5gA1ADo5vgA1AEH/tAA1AEP/tAA1AET/tAA1AEX/tAA1" +
            "AEb/zAA1AEf/zAA1AE3/zwA1AE7/zwA1AE//tAA1AFD/zAA1AFH/tAA1AFL/zAA1AFP/tAA1AFT/6gA1AFX/zwA1AFb/zwA1AFf/zAA1AFj/zAA1AFn/zAA1" +
            "AFr/zwA3ACL/tAA3ACT/6gA3ACj/6gA3ACv/mgA3ADD/6gA3ADT/6gA3AEH/0wA3AEP/zwA3AET/zwA3AEX/zAA3AEf/0wA3AE3/6gA3AE7/6gA3AE//zwA3" +
            "AFD/6gA3AFH/zAA3AFL/6gA3AFX/5gA3AFb/6gA3AFj/6gA3AFn/zwA3AFr/6gA4AA3/ngA4AA//ngA4ABv/zwA4ABz/zwA4ACL/ngA4AEH/zwA4AEP/zwA4" +
            "AET/4gA4AEX/zwA4AEf/zwA4AE3/5gA4AE7/6QA4AE//zwA4AFD/5gA4AFH/zwA4AFL/5gA4AFP/zwA4AFX/5gA4AFb/6gA4AFf/5gA4AFj/5gA4AFn/5gA4" +
            "AFr/5gA5ACT/6gA5ADD/6gA5ADL/6gA6AA3/ngA6AA//ngA6ABv/zwA6ABz/zwA6ACL/ngA6ACT/6gA6ACj/6gA6ACv/mgA6ADD/6gA6ADL/6gA6ADT/6gA6" +
            "AEH/zwA6AEP/zwA6AET/zwA6AEX/zwA6AEf/zwA6AE3/5gA6AE7/5gA6AE//zwA6AFD/zwA6AFH/zAA6AFL/5gA6AFP/zwA6AFX/6QA6AFb/6QA6AFf/6gA6" +
            "AFj/6gA6AFn/6gA6AFr/5gBHAEoAFgBRAEoAMQBSAA3/zwBSAA//zwBWAA3/zwBWAA//zwBXAA3/zwBXAA//zwBZAA3/zwBZAA//zwB1AIf/oAB1AIj/5wB1" +
            "AIn/zQB1AIz/twB1AJX/5wB1AJb/5wB1AJf/6gB1AJj/5wB1AJn/6gB1AJr/5wB1AJz/6gB1AJ3/6gB1AJ7/5wB1AKP/6gB1AKb/6gB1AKj/5wB1AKn/5wB1" +
            "AKv/5wB1AKz/twB1AK3/5wB1AK7/5wB2AHX/5wB2AHn/5gB2AID/6gB2AJT/4wB2AKD/5wB2AKr/5wB2AKz/5wB3AHX/5wB3AHn/0AB3AHv/5wB3AID/zQB3" +
            "AIf/5wB3AIr/5wB3AJj/5wB3AJv/5wB3AKD/0AB3AKr/5wB4AHX/nAB4AHn/hgB4AHz/5wB4AID/hgB4AIP/5wB4AIb/5wB4AIn/0AB4AJT/5wB4AJX/oAB4" +
            "AJf/6gB4AJj/mQB4AJr/oAB4AJv/tgB4AJz/oAB4AJ3/tgB4AJ7/0AB4AJ//tgB4AKD/hgB4AKH/tgB4AKL/tgB4AKP/oAB4AKT/tgB4AKX/tgB4AKb/tgB4" +
            "AKf/tgB4AKj/tgB4AKn/oAB4AKv/tgB4AKz/tgB4AK3/tgB4AK7/tgB4ALD/tgB4ALL/tgB4ALP/tgB4ALT/tgB5AHz/5wB5AIP/6gB5AIb/5wB5AIf/zQB5" +
            "AIj/0AB5AIn/0AB5AIz/0AB5AI//0AB5AJX/5wB5AJb/5wB5AJf/5wB5AJj/5wB5AJn/5wB5AJr/6gB5AJz/5wB5AJ3/5wB5AJ7/5wB5AKP/5wB5AKb/6gB5" +
            "AKj/5wB5AKn/6gB5AKv/6gB5AKz/0AB5AK3/5wB5AK7/5wB5AK//0AB6AHz/5wB6AIP/5wB6AIb/5wB6AIn/0AB6AJz/5wB6AKn/5wB6AKz/zQB7AHz/zQB7" +
            "AIP/5wB7AIn/zQB7AJX/5wB7AJf/5wB7AJj/4wB7AJr/5wB7AJz/5wB7AJ3/5wB7AJ7/5wB7AKP/5wB7AKb/5wB7AKj/5wB7AKn/5wB7AKv/5wB7AKz/0AB8" +
            "AHX/5wB8AHn/5wB8AHv/5wB8AID/5wB8AIf/5wB8AIr/6gB/AHz/5wB/AIP/5wB/AIb/5wB/AIn/zQB/AJX/5wB/AJb/5wB/AJf/5wB/AJr/5wB/AJz/5wB/" +
            "AJ3/5wB/AJ7/5wB/AKP/5wB/AKb/5wB/AKj/5wB/AKn/5wB/AKz/0ACDAHn/5gCDAHv/5wCDAID/0ACDAIf/5wCDAIr/5wCDAKD/0QCFAHX/0ACFAHn/0ACF" +
            "AHv/5wCFAID/nQCFAIf/5wCFAIr/5wCFAI//0ACFAKD/twCGAHz/5wCGAIP/6gCGAIb/6gCGAIn/0ACGAJX/6gCGAJf/6gCGAJj/6gCGAJr/6gCGAJz/6gCG" +
            "AJ3/6gCGAKP/6gCGAKb/6gCGAKj/6gCGAKn/6gCGAK//nQCHAHX/oACHAHn/tgCHAHz/5wCHAID/oACHAIP/5wCHAIb/6gCHAIn/0ACHAJX/zQCHAJf/0ACH" +
            "AJj/zQCHAJr/0ACHAJv/1ACHAJz/zQCHAJ3/0ACHAJ7/0ACHAJ//zQCHAKD/oACHAKH/0ACHAKL/zQCHAKP/zQCHAKT/0ACHAKX/0ACHAKb/0ACHAKf/0ACH" +
            "AKj/zQCHAKn/0ACHAKr/0ACHAKv/zQCHAKz/0ACHAK3/0ACHAK7/zQCHAK//nQCHALD/zQCHALH/0ACHALL/0ACHALP/0ACHALT/0ACIAHX/6gCIAHn/6gCI" +
            "AID/5wCIAKD/5gCJAHX/0ACJAHn/zQCJAHz/6gCJAID/nACJAIr/zQCJAKD/twCKAHz/6gCKAIP/5wCKAIb/5wCKAIn/zQCKAJX/5wCKAJf/5wCKAJr/6gCK" +
            "AJz/5wCKAJ3/6gCKAJ7/5wCKAKP/5wCKAKb/6gCKAKj/6gCKAKz/zQCLAHz/5wCLAIP/5wCLAIb/6gCLAIf/zQCLAIj/0ACLAIn/0ACLAIz/zQCLAJX/5wCL" +
            "AJf/6gCLAJr/6gCLAJ3/5wCLAKP/5wCLAKb/6gCLAKj/5wCLAKn/5wCLAKz/0ACOAHz/5wCOAIP/5wCOAIb/5wCOAIj/0ACOAIn/zQCOAIz/zQCOAJX/5wCO" +
            "AJf/6gCOAJr/5wCOAJ3/5wCOAKP/5wCOAKb/5wCOAKj/5wCOAKz/0ACRAHv/5wCRAID/zQCRAIf/oACRAIj/0ACRAIz/0ACRAJT/0QCSAHX/5wCSAHv/5wCS" +
            "AID/0ACSAIr/5wCSAKD/0ACTAHX/5wCTAHn/0ACTAHv/5wCTAID/0ACTAIr/2wCTAKD/0ACbAJX/5wCfAJX/5wCfAJn/5wCfAJr/6gCfAJ3/5wCfAKP/5wCf" +
            "AKb/6gCfAKn/5wCqAJX/5wCrAJX/0ACrAJb/4wCrAJf/6gCrAJj/5wCrAJr/0QCrAJz/5wCrAJ3/0ACrAKP/zQCrAKb/6gCrAKj/0QCrAKn/5wCrAKz/zQCr" +
            "AK3/6gCrAK7/0QCuAJX/0QCuAJr/0ACuAJ3/zQCuAKP/0ACuAKn/0ACuAKv/0ACuAK3/zQCyAKD/6gCzAKD/0ACzALT/6wAAAAAANAA0AHMAsAFYAh4C7gOJ" +
            "A68D9wQyBKsE/AUYBUIFZQWNBgcGPwavBzoHkAgECIwIygmCCgQKMApeCokK0wr+C30MWgypDTINkg3sDkIOiw8BD1APeA+1EAQQOBB8EMIRPBGfEjsStBM9" +
            "E3kT2BQTFGAUthTzFTwVfBWaFdoWDRYkFoMW1xcoF30X5BhLGLEZAhlIGZkZ5RoiGn0awxseG3MbyRwEHI0c4B0pHWUduB4EHlQemh8HHy8fmR/lIBUgbCDQ" +
            "IfQiMyIzIv8jiyP/JEskfiTcJUYlbiW0JgcmKibIJ0YnrSf4KHcoxikxKbop7ipOKqQrDyvHK/osUSygLN4tIS1wLeouJi6JLukvJS+XMEswoTDyMU8xozIL" +
            "Mngy7jNOM8A0VjTNNS41rTY5Nqk3Fzd+N+s4gTjKOTQ5ejm3Of46TDqnOu07QjuTO+48VD0LPVc9sz4FPmU+2D8zP5s/7EBPQNBBOEHEQjhClkK+QwRDJ0PF" +
            "RENEqkUpRXhF40ZsRqBHAEdWR8FIeUisSQNJUkmQSdNKIkqcSthLO0ubS9dMSUz9TVNNpE4BTlVOvU8qT6BQAFByUQhRf1HgUl9S61NbU8lUMFSdVTNVfFXm" +
            "VixWaVawVv5XWVefV/RYRVigWQZZvVoJWmVat1sXW4pb5VxNXJ5dAV2CXepeGl5yXtZf+mA5YFAAAQAAAQUArQAHAAAAAAACACgAKAAoAAAB9ADGAAAAAwAA" +
            "ABAAxgABAAAAAAAAADUAAAABAAAAAAABABoANQABAAAAAAACAAcATwABAAAAAAADABoANQABAAAAAAAEABoANQABAAAAAAAFABAAVgABAAAAAAAGABoANQAD" +
            "AAEECQAAAGoAZgADAAEECQABADQA0AADAAEECQACAA4BBAADAAEECQADADQA0AADAAEECQAEADQA0AADAAEECQAFACABEgADAAEECQAGADQA0AADAAEECQAQ" +
            "ADQA0AADAAEECQARAA4BBENvcHlyaWdodCCpIDE5OTYtOTcuIEFTQ09OIEx0ZC4gQWxsIFJpZ2h0cyBSZXNlcnZlZC4gTlhfRVNLRF9HT1NUX0FfSXRhbGlj" +
            "X3YxMTFSZWd1bGFyMS40ICgwMy4wNi4xOTk3KQBDAG8AcAB5AHIAaQBnAGgAdAAgAKkAIAAxADkAOQA2AC0AOQA3AC4AIABBAFMAQwBPAE4AIABMAHQAZAAu" +
            "ACAAQQBsAGwAIABSAGkAZwBoAHQAcwAgAFIAZQBzAGUAcgB2AGUAZAAuACAATgBYAF8ARQBTAEsARABfAEcATwBTAFQAXwBBAF8ASQB0AGEAbABpAGMAXwB2" +
            "ADEAMQAxAFIAZQBnAHUAbABhAHIAMQAuADQAIAAoADAAMwAuADAANgAuADEAOQA5ADcAKQACAAD/8QAA/5wAMgAAAAAAAAAAAAAAAAAAAAAAAAAAAQUAAAAD" +
            "AAQABQAGAAcACAAJAAoACwAMAA0ADgAPABAAEQASABMAFAAVABYAFwAYABkAGgAbABwAHQAeAB8AIAAhACIAIwAkACUAJgAnACgAKQAqACsALAAtAC4ALwAw" +
            "ADEAMgAzADQANQA2ADcAOAA5ADoAOwA8AD0APgA/AEAAQQBCAEQARQBGAEcASABJAEoASwBMAE0ATgBPAFAAUQBSAFMAVABVAFYAVwBYAFkAWgBbAFwAXQBe" +
            "AF8AYABhAMUAqwDYAMYAhwCsAIYAjgCdAKkApADaAJMA8gDzAIgAwwDeAPEAngCqAKIArQDJAMcArgBiAGMAkABkAMsAZQDIAMoAzwDMAM0AzgDpAGYA0wDQ" +
            "ANEArwBnAPAAkQDWANQA1QBoAOsA7QCJAGoAaQBrAG0AbABuAKAAbwBxAHAAcgBzAHUAdAB2AHcA6gB4AHoAeQB7AH0AfAC4AKEAfwB+AIAAgQDsAO4AugEC" +
            "AQMBBAEFAQYBBwEIAQkBCgELAQwBDQEOAQ8BEAERARIBEwEUARUBFgEXARgBGQEaARsBHAEdAR4BHwEgASEBIgEjASQBJQEmAScBKAEpASoBKwEsAS0BLgEv" +
            "ATABMQEyATMBNAE1ATYBNwE4ATkBOgE7ATwBPQE+AT8BQAFBAUIBQwFEAUUBRgFHAUgBSQFKAUsA+QFMAU0BTgFPAVAGRkxXMjU2BkZMVzI1NwZGTFcyNTgG" +
            "RkxXMjU5BkZMVzI2MAZGTFcyNjEGRkxXMjYyBkZMVzI2MwZGTFcyNjQGRkxXMjY1BkZMVzI2NgZGTFcyNjcGRkxXMjY4BkZMVzI2OQZGTFcyNzAGRkxXMjcx" +
            "BkZMVzI3MgZGTFcyNzMGRkxXMjc0BkZMVzI3NQZGTFcyNzYGRkxXMjc3BkZMVzI3OAZGTFcyNzkGRkxXMjgwBkZMVzI4MQZGTFcyODIGRkxXMjgzBkZMVzI4" +
            "NAZGTFcyODUGRkxXMjg2BkZMVzI4NwZGTFcyODgGRkxXMjg5BkZMVzI5MAZGTFcyOTEGRkxXMjkyBkZMVzI5MwZGTFcyOTQGRkxXMjk1BkZMVzI5NgZGTFcy" +
            "OTcGRkxXMjk4BkZMVzI5OQZGTFczMDAGRkxXMzAxBkZMVzMwMgZGTFczMDMGRkxXMzA0BkZMVzMwNQZGTFczMDYGRkxXMzA3BkZMVzMwOAZGTFczMDkGRkxX" +
            "MzEwBkZMVzMxMQZGTFczMTIGRkxXMzEzBkZMVzMxNAZGTFczMTUGRkxXMzE2BkZMVzMxNwZGTFczMTgGRkxXMzE5BkZMVzMyMAZGTFczMjEGRkxXMzIyBkZM" +
            "VzMyMwZGTFczMjQGRkxXMzI1BkZMVzMyNgZGTFczMjcGRkxXMzI4BkZMVzMyOQRjMjc1BGMyNzYEYzI3NwRjMjc4BGMyNzkAuAH/hbAAjQC4AnpLIGAgYCBg" +
            "IGBTsAgjQrAMsAUrsA6wBSuwELAFK7ASsAUrsBSwBSuwFrAFK7AKsA4rsBiwDiuwGrAOK7AcsA4rsB6wDiuwILAOK7ABFhgAAAA=";
        private const string InstalledStem = "NX_ESKD_GOST_A_Italic_v111";
        private const string FontSha256 = "373668d649781dc756f7a623f3e411cb4532f0d51e243e583f4a65fffbee368b";
        private const string LegacyFontSha256 = "648fa9e071903291a0e707312aa44f1f4638309440087363ff752989eb9e0c7b";
        private const string LoadedMarker = "NX_ESKD_FONT_" + FontSha256;
        private const string RegistryPath = @"Software\Microsoft\Windows NT\CurrentVersion\Fonts";
        private const string RegistryName = "NX_ESKD_GOST_A_Italic_v111 (TrueType)";
        private const uint FontCrc32 = 0x4DD73259u;
        private const uint LegacyFontCrc32 = 0x582A8BB4u;
        private const int FontByteCount = 57764;
        private const uint FrPrivate = 0x10u;

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int AddFontResourceExW(string name, uint flags, IntPtr reserved);

        [DllImport("gdi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr CreateFontW(int height, int width, int escapement, int orientation,
            int weight, uint italic, uint underline, uint strikeout, uint charset,
            uint outputPrecision, uint clipPrecision, uint quality, uint pitchAndFamily, string faceName);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        private static extern uint GetFontData(IntPtr hdc, uint table, uint offset, [Out] byte[] buffer, uint bytes);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int RegCreateKeyExW(IntPtr root, string subKey, uint reserved, string keyClass,
            uint options, uint desiredAccess, IntPtr security, out IntPtr key, out uint disposition);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int RegSetValueExW(IntPtr key, string name, uint reserved,
            uint type, byte[] data, uint bytes);

        [DllImport("advapi32.dll", ExactSpelling = true)]
        private static extern int RegCloseKey(IntPtr key);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SendNotifyMessageW(IntPtr window, uint message, UIntPtr wParam, IntPtr lParam);

        public static string Install()
        {
            if (Environment.OSVersion.Platform != PlatformID.Win32NT)
                throw new InvalidOperationException("Подключение шрифта ЕСКД рассчитано на Windows.");

            byte[] fontBytes = ReadBundledFont(BundledFontBase64);

            string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (String.IsNullOrEmpty(localData))
                throw new InvalidOperationException("Windows не вернул папку локальных данных пользователя.");
            string folder = Path.Combine(localData, "Microsoft", "Windows", "Fonts");
            Directory.CreateDirectory(folder);
            string path = FindOrWriteFont(folder, fontBytes);

            bool loaded = String.Equals(AppDomain.CurrentDomain.GetData(LoadedMarker) as string,
                path, StringComparison.OrdinalIgnoreCase);
            if (!loaded)
            {
                // A process-private registration takes precedence over another file
                // with the same family name. It remains needed until NX exits.
                if (AddFontResourceExW(path, FrPrivate, IntPtr.Zero) == 0)
                    throw new InvalidOperationException("Windows не смог подключить шрифт ЕСКД к NX.");
                AppDomain.CurrentDomain.SetData(LoadedMarker, path);
            }

            VerifySelectedFont(fontBytes);
            RegisterForCurrentUser(path);

            if (!loaded && AddFontResourceExW(path, 0, IntPtr.Zero) == 0)
                Warnings.Add("Шрифт подключен к NX и зарегистрирован для пользователя. " +
                    "Другим открытым приложениям может потребоваться перезапуск для его отображения.");

            // Own-thread windows are notified synchronously; other threads do not
            // block the journal if an unrelated application has stopped responding.
            if (!SendNotifyMessageW(new IntPtr(0xffff), 0x001Du, UIntPtr.Zero, IntPtr.Zero))
                Warnings.Add("Шрифт установлен, но Windows не доставил уведомление всем окнам.");
            return path;
        }

        public static string ConfigureNxFontDirectory(string installedPath)
        {
            // NX Drafting also needs a font file in its standard-font search directory.
            // Registering a font with Windows GDI alone does not populate that directory.
            const string variable = "UGII_STANDARD_FONT_DIR";
            string activeDirectory = S.GetEnvironmentVariableValue(variable) ?? "";
            string userDirectory = Environment.GetEnvironmentVariable(variable, EnvironmentVariableTarget.User) ?? "";
            bool createUserSetting = String.IsNullOrWhiteSpace(activeDirectory) && String.IsNullOrWhiteSpace(userDirectory);
            string directory = String.IsNullOrWhiteSpace(activeDirectory) ? userDirectory : activeDirectory;
            if (String.IsNullOrWhiteSpace(directory))
                directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Siemens", "NX_ESKD", "Fonts");
            directory = Environment.ExpandEnvironmentVariables(directory.Trim().Trim('"'));
            if (!Path.IsPathRooted(directory) || directory.IndexOf(';') >= 0)
                throw new InvalidOperationException("NX использует нестандартную настройку каталога шрифтов: " + directory +
                    ". Она сохранена без замены. Шрифт установлен в Windows: " + installedPath);

            try
            {
                Directory.CreateDirectory(directory);
                FindOrWriteFont(directory, File.ReadAllBytes(installedPath));
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Не удалось поместить шрифт в каталог NX: " + directory +
                    ". Существующая настройка сохранена. " + ex.Message, ex);
            }
            if (createUserSetting)
                Environment.SetEnvironmentVariable(variable, directory, EnvironmentVariableTarget.User);
            S.SetEnvironmentVariableValue(variable, directory);
            return directory;
        }

        private static string FindOrWriteFont(string folder, byte[] bytes)
        {
            for (int i = 0; i < 100; i++)
            {
                string suffix = i == 0 ? "" : "_" + i.ToString(CultureInfo.InvariantCulture);
                string path = Path.Combine(folder, InstalledStem + suffix + ".ttf");
                if (File.Exists(path))
                {
                    if (BytesEqual(File.ReadAllBytes(path), bytes)) return path;
                    continue; // Leave a different existing file intact.
                }
                try
                {
                    using (FileStream stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
                        stream.Write(bytes, 0, bytes.Length);
                }
                catch (IOException)
                {
                    // Another simultaneous installer may have created this path.
                    if (File.Exists(path) && BytesEqual(File.ReadAllBytes(path), bytes)) return path;
                    throw;
                }
                if (!BytesEqual(File.ReadAllBytes(path), bytes))
                    throw new IOException("Не удалось проверить записанный файл шрифта: " + path);
                return path;
            }
            throw new IOException("Не удалось подобрать имя для файла шрифта.");
        }

        private static void RegisterForCurrentUser(string path)
        {
            IntPtr currentUser = new IntPtr(unchecked((int)0x80000001));
            IntPtr key; uint disposition;
            int error = RegCreateKeyExW(currentUser, RegistryPath, 0, null, 0, 0x0002u,
                IntPtr.Zero, out key, out disposition);
            if (error != 0)
                throw new InvalidOperationException("Не удалось открыть настройки шрифтов пользователя. Код Windows: " + error);
            try
            {
                // REG_SZ is UTF-16 and includes the terminating null character.
                byte[] value = Encoding.Unicode.GetBytes(path + "\0");
                error = RegSetValueExW(key, RegistryName, 0, 1, value, (uint)value.Length);
                if (error != 0)
                    throw new InvalidOperationException("Не удалось зарегистрировать шрифт для пользователя. Код Windows: " + error);
            }
            finally { RegCloseKey(key); }
        }

        private static void VerifySelectedFont(byte[] expected)
        {
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) throw new InvalidOperationException("Windows не создал контекст проверки шрифта.");
            IntPtr font = IntPtr.Zero, previous = IntPtr.Zero;
            bool selected = false;
            try
            {
                font = CreateFontW(-32, 0, 0, 0, 400, 0, 0, 0, 204, 4, 0, 0, 0, FontName);
                if (font == IntPtr.Zero) throw new InvalidOperationException("Windows не создал начертание " + FontFaceName + ".");
                previous = SelectObject(dc, font);
                if (previous == IntPtr.Zero || previous == new IntPtr(-1))
                    throw new InvalidOperationException("Windows не выбрал начертание " + FontFaceName + ".");
                selected = true;
                // Verify the selected face by its actual font tables. GDI can
                // repack a legacy TTF, so whole-file byte counts are not a reliable
                // face identity check. Glyphs, cmap, name and metrics must match.
                foreach (string table in new string[] { "name", "cmap", "glyf", "hmtx", "hhea", "maxp", "loca", "post" })
                {
                    int offset, length; FindFontTable(expected, table, out offset, out length);
                    if (table == "hmtx")
                    {
                        int hhea, ignored, maxp; FindFontTable(expected, "hhea", out hhea, out ignored);
                        FindFontTable(expected, "maxp", out maxp, out ignored);
                        int metrics = ReadFontUInt16(expected, hhea + 34);
                        int glyphs = ReadFontUInt16(expected, maxp + 4);
                        length = checked(4 * metrics + 2 * (glyphs - metrics));
                    }
                    uint id = (uint)table[0] | ((uint)table[1] << 8) | ((uint)table[2] << 16) | ((uint)table[3] << 24);
                    uint size = GetFontData(dc, id, 0, null, 0);
                    if (size == UInt32.MaxValue || size < (uint)length)
                        throw new InvalidOperationException("Windows выбрал другой файл вместо " + FontFaceName + ". Таблица: " + table + ".");
                    byte[] actual = new byte[length];
                    if (GetFontData(dc, id, 0, actual, (uint)length) != (uint)length)
                        throw new InvalidOperationException("Не удалось проверить шрифт " + FontFaceName + ".");
                    for (int i = 0; i < length; i++)
                        if (actual[i] != expected[offset + i])
                            throw new InvalidOperationException("Windows подставляет другое начертание вместо " + FontFaceName +
                                ". Перезапустите NX и повторите запуск " + SCRIPT_VERSION + ".");
                }
            }
            finally
            {
                if (selected) SelectObject(dc, previous);
                if (font != IntPtr.Zero) DeleteObject(font);
                DeleteDC(dc);
            }
        }

        private static int ReadFontUInt16(byte[] bytes, int offset)
        { return (bytes[offset] << 8) | bytes[offset + 1]; }

        private static int ReadFontInt32(byte[] bytes, int offset)
        { return (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3]; }

        private static void FindFontTable(byte[] bytes, string name, out int offset, out int length)
        {
            int count = ReadFontUInt16(bytes, 4);
            for (int i = 0; i < count; i++)
            {
                int row = 12 + i * 16;
                if (Encoding.ASCII.GetString(bytes, row, 4) != name) continue;
                offset = ReadFontInt32(bytes, row + 8); length = ReadFontInt32(bytes, row + 12);
                if (offset < 0 || length < 0 || offset > bytes.Length - length)
                    throw new InvalidOperationException("Повреждена таблица шрифта: " + name);
                return;
            }
            throw new InvalidOperationException("В шрифте нет таблицы: " + name);
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
            return true;
        }

        private static uint Crc32(byte[] bytes)
        {
            uint crc = 0xffffffffu;
            foreach (byte b in bytes)
            {
                crc ^= b;
                for (int bit = 0; bit < 8; bit++)
                    crc = (crc & 1u) != 0 ? (crc >> 1) ^ 0xedb88320u : crc >> 1;
            }
            return ~crc;
        }

        private static bool FontDigestMatches(byte[] bytes, string expected)
        {
            // NX journal references differ between .NET Framework and .NET 10.
            // Use the installed system implementation without a compile-time
            // dependency on its assembly; never skip the font identity check.
            Type type = typeof(object).Assembly.GetType("System.Security.Cryptography.SHA256", false);
            if (type == null) type = Type.GetType("System.Security.Cryptography.SHA256, System.Security.Cryptography", false);
            if (type == null) type = Type.GetType("System.Security.Cryptography.SHA256, System.Security.Cryptography.Algorithms", false);
            if (type == null)
                throw new InvalidOperationException("В среде NX не найден системный SHA-256 для проверки шрифта.");
            System.Reflection.MethodInfo factory = type.GetMethod("Create",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly,
                null, Type.EmptyTypes, null);
            if (factory == null) throw new MissingMethodException(type.FullName, "Create");
            System.Reflection.MethodInfo compute = type.GetMethod("ComputeHash", new Type[] { typeof(byte[]) });
            if (compute == null) throw new MissingMethodException(type.FullName, "ComputeHash");
            object algorithm = factory.Invoke(null, null);
            if (algorithm == null)
                throw new InvalidOperationException("Системный SHA-256 не создал алгоритм проверки шрифта.");
            using ((IDisposable)algorithm)
            {
                byte[] hash = (byte[])compute.Invoke(algorithm, new object[] { bytes });
                string digest = BitConverter.ToString(hash).Replace("-", "");
                return String.Equals(digest, expected, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static byte[] TryNormalizeFont(byte[] bytes)
        {
            if (bytes == null || bytes.Length != FontByteCount) return null;
            uint crc = Crc32(bytes);
            if (crc == FontCrc32 && FontDigestMatches(bytes, FontSha256)) return bytes;
            if (crc != LegacyFontCrc32 || !FontDigestMatches(bytes, LegacyFontSha256)) return null;

            byte[] corrected = ApplyFontMetadataRepair(bytes, Convert.FromBase64String(FontMetadataRepair));
            if (Crc32(corrected) != FontCrc32 || !FontDigestMatches(corrected, FontSha256))
                throw new InvalidOperationException("Не удалось проверить исправленную редакцию шрифта.");
            return corrected;
        }

        private static byte[] ApplyFontMetadataRepair(byte[] original, byte[] recipe)
        {
            // Big-endian: record count, then offset/length/payload for each record.
            // Only the exact SHA-256-matched legacy font reaches this method.
            if (recipe == null || recipe.Length < 2)
                throw new InvalidOperationException("Повреждены данные исправления шрифта.");
            int count = ReadFontUInt16(recipe, 0), cursor = 2, previousEnd = 0;
            byte[] corrected = (byte[])original.Clone();
            for (int i = 0; i < count; i++)
            {
                if (cursor > recipe.Length - 4)
                    throw new InvalidOperationException("Повреждены данные исправления шрифта.");
                int offset = ReadFontUInt16(recipe, cursor), length = ReadFontUInt16(recipe, cursor + 2);
                cursor += 4;
                if (length == 0 || offset < previousEnd || offset > corrected.Length - length || cursor > recipe.Length - length)
                    throw new InvalidOperationException("Недопустимые границы исправления шрифта.");
                Buffer.BlockCopy(recipe, cursor, corrected, offset, length);
                cursor += length; previousEnd = offset + length;
            }
            if (cursor != recipe.Length)
                throw new InvalidOperationException("Лишние данные в исправлении шрифта.");
            return corrected;
        }

        // Numeric bounds/bearings, family-name and SFNT checksum corrections only.
        // No outlines, contours, hinting, advance widths, character map or font file.
        private const string FontMetadataRepair =
            "AnkAUAAEKWLYAwBhAAFwAGMAAVkAcQADIAR0AIEAA/xNGADAAALI/AhLAAGfCK8AATMIsgACARwJLQABsAkwAAIBggmnAAFjCakAAf4JqwABlQr6AAICPQyG" +
            "AAIDTw4mAAICNw9ZAAGiD1wAAgEeD6kAAWAQNQABJxA4AAIBJxCrAAH5EK4AAgH8EZ0AAVwRoQABjRI+AAL//hJDAAFuEncAAVkSewABvBLLAAEyEs8AAW0T" +
            "EQABGhMVAAHHExcAAR8TZAACAigUVQABvBRYAAIBshTFAAE3FMgAAgInFaUAATIVqQAB3ha7AAFeFr8AAcEWwQABvxdnAAEyF2oAAgIVGFMAAeMYVQABvhlf" +
            "AAHMGWEAA/wCTRneAAICEBnhAAG/G0sAAZobTQAD/gIoHE8AAWUcUwAB3xynAAEqHKsAAd0dBwAByR1ZAAFIHV0AAaEd7QABUh3xAAGmHkMAAbQeRgACAhAf" +
            "QwAD/gNYIPsAATUg/wABySGZAAEyIZwAAgIQIq4AAgIVI2sAATIjbgACAigkHwABMiQiAAICFSTLAAE1JM4AAgIVJWAAAgJHJkkAATUmTQABSCbnAAE1JuoA" +
            "AgEcJzcAATInOwAB5CexAAE1J7UAAUgoTwABMihSAAIBNSi3AAE1KLsAAawpPwABNSlDAAFIKc4AAgIoKr8AATUqwgACAikriAACAigsvQABNSzAAAICKC2y" +
            "AAICPS7BAAHLLsQAAgJHLzwAAgJIL/oAAgJ6L/0AAb4wcAACA0QxBwABNjELAAF7MbMAAeUxtgACAnsyLQABMjIxAAFPMr8AASUywwABczNCAAEBM3sAAQ8z" +
            "fwABXzP6AAIA/zP+AAIB/jQBAAFUNGUAAYM0kwAB3jVNAAEyNVEAAc01+QAB3zaaAAICFjdFAAHNOA8AAWY4EwABsTjdAAEAOOEAAeQ5qQABNTmtAAHNOksA" +
            "ATU6TgACARw61wABlDrbAAEdO3kAATU7fQAB4jwUAAIBHDyLAAE1PI8AAWM9QQABNT1FAAHNPdEAAc0+gwABAD6HAAHNPzEAAeQ/2QABNT/dAAGdQFMAAdVB" +
            "YQABZ0FlAAF7QgsAAeFCnQAB5EMVAAGoQ7cAATZDuQAB/EO7AAHgQ70AAfhETgAC//9EUwAB30TvAAEwRPMAAeZFfwABkkZVAAE1RlgAAgEcRqUAAQ5GqQAB" +
            "OUd5AAFyR30AAdZIEAAC//5IFQABBUhxAAEySHUAAZhJIgACAm1J6wABxkwvAAE5TDMAAa5MsQAB905FAAEyTkgAAgIVT2AAAgJFUEkAAe9Q4QABwlFDAAGA" +
            "UUcAActR/wABOFIDAAGxUtMAATVS1gACARxTIwABNVMmAAIBHFOyAAICrVRVAAF2VFkAAbJUnwAB41XXAAE1VdoAAgMvVtcAAeRXoQABQ1elAAG5WDcAAYFY" +
            "OwABsVk1AAE1WTkAAclZ0wABMlnWAAICLlqpAAEyWqwAAgIQW7sAATVbvgACAhVcIwABKFwnAAFLXOMAATJc5gACAhVdjwABNV2RAAH9XZMAAaxeaAACAiZf" +
            "1QABN1/ZAAFKYDsAATVgPwABSGDpAAE1YO0AAUhhhwABNWGLAAF9YgMAATViBwABrGKJAAE1Yo0AAUhjKgACAihkGwABNWQfAAFLZJMAATVklgACAihlXAAC" +
            "AhVmGQABy2YcAAICR2aRAAFkZpQAAgJIZ3kAAcpo3QABNmjhAAF7aYkAATJpjQABSGouAAICSGrlAAEyaukAAaxrjQABMmuRAAGsbF0AAZZsYAACAjxtNwAB" +
            "Mm07AAF6biMAATJuJwAB2W7jAAEybuYAAgIob8cAATVvywABXHDzAAE2cPcAAUtx5QAB5HKmAAICFXOlAAHNdL0AAcx1nAACAgJ2eQABzXdDAAE2d0UAAf53" +
            "RwABRHghAAGzeU0AAeF53wAB4XqvAAE1erMAAeF7OwABNns/AAHke7UAATV7uAACAhJ8QwABNXxHAAHhfOMAAc19lQABNX2ZAAHNfiEAAQB+JQABzX7PAAHf" +
            "f20AATV/cQABY4AjAAEZgCcAAeGA8wABV4JdAAE2gl8AAfyCYQAB4IJjAAH4gvkAAeGDsQAB4YRVAAF3hRUAAXeF9wABloX7AAH1hq0AATKGsAACAhOHfQAB" +
            "MoeBAAGRiB8AATKIIwABzYjlAAE1iOkAAf+J5wABNonpAAH8iesAAeSKtwABMoq6AAICFYvSAAICRYy3AAGAjLsAAcuNcwABNY12AAIBHI3DAAE1jcYAAgEc" +
            "jk8AAXaOUwABso6ZAAHjj9EAATWP1AACAy+Q0QAB5JGbAAGBkZ8AAbGSmQABNZKdAAHJkzcAATKTOgACAi6UDQABMpQQAAICEJUfAAE1lSIAAgIVlYcAASiV" +
            "iwABS5ZHAAEylkoAAgIVlvMAATWW9QAB/Zb3AAGsl8wAAgImmTkAATeZPQABSpmfAAE1maMAAUiaTQABNZpRAAFImusAATWa7wABfZtnAAE1m2sAAayb7QAB" +
            "NZvxAAFInI4AAgIonX8AATWdgwABS533AAE1nfoAAgIonsAAAgIVn30AAcufgAACAkef9QABZJ/4AAICSKDdAAHKokEAATaiRQABe6LtAAEyovEAAUijkgAC" +
            "AkikSQABMqRNAAGspPEAATKk9QABrKXBAAGWpcQAAgI8ppsAATKmnwABeqeHAAEyp4sAAdmoRwABMqhKAAICKKkrAAE1qS8AAVyqVwABNqpbAAFLq0kAAeSs" +
            "CgACAhWtCQABza4hAAHMrwAAAgICr90AAc2wpwABNrCpAAH+sKsAAUSxhQABs7KxAAHhs0MAAeG0EwABNbQXAAHhtJ8AATa0owAB5LUZAAE1tRwAAgIStacA" +
            "ATW1qwAB4bZHAAHNtvkAATW2/QABzbeFAAEAt4kAAc24MwAB37jRAAE1uNUAAWO5hwABGbmLAAHhulcAAVe7wQABNrvDAAH8u8UAAeC7xwAB+LxdAAHhvRUA" +
            "AeG9uQABd755AAF3v1sAAZa/XwAB9cARAAEywBQAAgITwOEAATLA5QABkcGDAAEywYcAAc3CSQABNcJNAAH/w0sAATbDTQAB/MNPAAHkxBoAAv/+xB8AAdLE" +
            "ewABaMR+AAIBZ8UuAAICbcX3AAHGyDsAATnIPwABrsi6AAIA/Mi9AAGTyOwABAWfxMPJCQABlMkPAAFUySYAAgTJySkAAZTJKwABVMlLAAEzyU8AAbDJUwAB" +
            "Y8ljAAGiyWsAASfJbwAB+clzAAFcyXYAAv/+yXsAAVnJfwABMsmDAAEayYsAAbzJjwABN8mTAAEyyZcAAV7JmwABMsmjAAHMyasAAZrJrwABZcmzAAEqybsA" +
            "AUjJvwABUsnDAAG0ycsAATXJzwABMsnXAAEyydsAATLJ3wABNcnnAAE1yesAATXJ7wABMsnzAAE1yfcAATLJ+wABNcn/AAE1ygcAATXKDwABNcoXAAHLyicA" +
            "ATbKKwAB5covAAEyyjMAASXKOwABD8o+AAIA/8pLAAEyylsAAWbKXwABAMpjAAE1ymcAATXKawABlMpvAAE1yncAATXKewABNcqDAAEAyosAATXKkwABZ8qj" +
            "AAE2yqYAAv//yqsAATDKswABNcq3AAEOyrsAAXLKvgAC//7KwwABMsrPAAE5ytsAATLK6wABgMrvAAE4yvMAATXK9wABNcr/AAF2ywcAATXLDwABQ8sTAAGB" +
            "yxcAATXLGwABMssfAAEyyyMAATXLJwABKMsrAAEyyy8AATXLNwABN8s7AAE1yz8AATXLQwABNctHAAE1y0sAATXLUwABNctXAAE1y18AAcvLYwABZMtrAAE2" +
            "y28AATLLdwABMst7AAEyy38AAZbLgwABMsuHAAEyy4sAATLLjwABNcuTAAE2y68AATbLvwABNcvDAAE2y8cAATXLywABNcvTAAE1y9cAAQDL3wABNcvjAAEZ" +
            "y+sAATbL/wABlswDAAEyzAcAATLMCwABMswPAAE1zBMAATbMFwABMswfAAGAzCMAATXMJwABNcwrAAF2zDMAATXMOwABgcw/AAE1zEMAATLMRwABMsxLAAE1" +
            "zE8AASjMUwABMsxXAAE1zF8AATfMYwABNcxnAAE1zGsAATXMbwABNcxzAAE1zHsAATXMfwABNcyHAAHLzIsAAWTMkwABNsyXAAEyzJ8AATLMowABMsynAAGW" +
            "zKsAATLMrwABMsyzAAEyzLcAATXMuwABNszXAAE2zOcAATXM6wABNszvAAE1zPMAATXM+wABNcz/AAEAzQcAATXNCwABGc0TAAE2zScAAZbNKwABMs0vAAEy" +
            "zTMAATLNNwABNc07AAE2zT4AAv/+zUMAAWjNTwABOdwYAAEx3M0AATE=";

        // This is the only font source on first use; no file search or network request.
        private static byte[] ReadBundledFont(string packaged)
        {
            const string recovery = "Переустановите журнал ЕСКД из GitHub через обновлятор.";
            if (String.IsNullOrEmpty(packaged))
                throw new InvalidOperationException("В журнале отсутствуют данные встроенного шрифта. " + recovery);
            byte[] bytes;
            try { bytes = Convert.FromBase64String(packaged); }
            catch (FormatException ex)
            {
                throw new InvalidOperationException("Повреждены встроенные данные шрифта. " + recovery, ex);
            }
            byte[] verified = TryNormalizeFont(bytes);
            if (verified == null)
                throw new InvalidOperationException("Встроенный шрифт не совпадает с проверенной редакцией. " + recovery);
            return verified;
        }
    }

    public static int GetUnloadOption(string dummy) { return (int)Session.LibraryUnloadOption.Immediately; }
}
