# Postprocessing

[Русский](../postprocess.md) | **English**

[POSTPROCESSING_MENU.cs](../../scripts/POSTPROCESSING_MENU.cs) · V2.02 · WebView2

[NX_Postprocess_To_Machine.cs](../../scripts/NX_Postprocess_To_Machine.cs) · V1.50 · Windows Forms

[All scripts](../../README.en.md#scripts)

Outputs NC programs to machine folders, removable media or a manually selected folder. Supports post assignment, optional CAM preparation, sequential subprogram calls, repeated machining at multiple work offsets and FANUC BIN output.

## Latest release

**POSTPROCESSING_MENU V2.02 · 2027-01-02**

Choose **POSTPROCESSING_MENU_V2.02** in the updater. You can install `POSTPROCESSING_MENU.cs` alongside V1.50. It requires 64-bit Windows and the Microsoft Edge WebView2 Runtime. It uses the loader in NXBIN or the shared loader from the updater.

Both versions read `NX_Postprocess_To_Machine.ini` next to the journal. Installing them in the same folder shares edits to the post and machine paths. To create the INI, select programs, open **«Пути к постам»** and save a post. On the output page, use **«Папки станков»** to add the parent folder.

You can adjust output settings while the connection is pending. After three seconds, unavailable folders from the last known list appear dimmed and cannot be selected. With no saved list, the page displays «Пожалуйста, подождите» (Please wait). The menu keeps retrying while the output page is open and refreshes the list automatically. To write the files, choose a destination and click **«Вывести»**.

**Fast startup**

If you have not saved a preference, the first menu you open displays **Быстрый запуск скриптов**. The **Оставить WebView2 работать в фоне** checkbox is initially checked. Select **Продолжить** to save your choice. Clear the checkbox first to release WebView2 when the script closes. Closing the prompt with × or Esc leaves the choice unsaved and shows the prompt again on the next launch.

To change the setting, select the sliders beside the close button and confirm with **Применить**. The current Windows user’s shared preference is stored in `HKCU\Software\NXOpen-Scripts\WebView2\KeepAlive` (REG_DWORD). With fast startup enabled, WebView2 can stay in memory until NX exits. Journals on the same NX UI thread can reuse the idle controller. The setup card viewer runs in a separate process and shares the preference and browser profile. Closing the postprocessing menu stops machine discovery and releases its project references.

**Checking MCS assignments**

Each program shows its folder and operation counts per MCS. If one MCS covers more than half of the operations with known assignments, **Только расхождения** shows only the exceptions and unresolved operations. Clear the checkbox to review all rows in their original order. Without a majority the full list is shown. The comparison does not change any assignments.

## Windows Forms release

**V1.50 · 2026-11-06**

- Added `Drill,Deep` support for `SPOT_DRILLING` / `NXHOLECENTER` spot drilling, using local `DEPTH` to the tip.
- Fixed skipped through-hole drilling when local FBM and model entrances lie at different levels along the same axis. Type confirmation requires one uniquely linked model feature on the same axis with the same direction.
- The fix is shared by the standalone journal, the setup-sheet Zmin column and renaming, and postprocessing. Each `Cycle` point must still match the local entrance strictly; model depth is never substituted.

## Program selection and posts

- The program tree recognizes folders beginning with uppercase `O`. Selection cascades through nested folders, while nested programs remain separate output jobs without duplicates.
- Operations selected in NX before launch can be output as a selected set. The window shows their own names.
- Choose a common post or assign posts separately to output programs. The list supports searching by names and paths, opening the INI and refreshing the catalog/INI.
- **«Пути к постпроцессорам» (Postprocessor paths)** is available from post selection. Add a named post and choose TCL; a matching DEF is filled automatically if available, otherwise select it manually.
- Save writes only the relevant settings and refreshes the list, preserving unrelated parameters, comments, encoding and line endings. Cancel writes nothing; removing a list entry does not delete post files. If the INI is absent, a successful first save creates it when the location is writable.

## Machine folders and destinations

Choose a machine folder, removable medium or manual destination. A separate button searches for removable media. To configure machine buttons, open **«Папки со станками…» (Machine folders)** in the destination window.

1. Add a local or network root folder using Browse or by pasting its path. Quoted Windows **Copy as path** values are supported.
2. Give the entry a label. You can add multiple roots or remove entries.
3. Click **«Сохранить» (Save)**. The script validates the settings, writes `[MachineRoots]` in the existing INI and refreshes/resizes the machine-button list.
4. Select the output destination again after saving.

Only **immediate subfolders named entirely with digits** become machine buttons through a root. Other names can be added explicitly in `[Machines]`. Removing a root entry does not delete folders or NC programs. Cancel does not save edits and keeps the existing destination.

Windows must be able to access the network share; the INI and output location must be writable. Existing unchanged roots that are temporarily unavailable can be retained with a warning. Invalid new roots, missing numbered subfolders or concurrent INI changes can block saving.

## Optional CAM preparation

The first window offers three options. They start unchecked on every launch and are not stored as persistent choices.

### Operation numbering

**«Нумеровать операции» (Number operations)** adds leading numbers in Program Order, restarting for each output program.

- Up to 99 operations: `01_`, `02_`, …, `99_`.
- From 100 operations: `001_`, `002_`, …, starting with the first operation.
- The width is calculated separately for each output program.
- In selected-operation mode, only selected operations are counted and renamed.
- Repeated numbering replaces old leading numbers and recalculates the width when crossing 99/100.

When unchecked, this option preserves existing names and prefixes; the separate Zmin option may still change the end of a name.

### Tool descriptions

**«Добавить параметры инструмента в описание (description)» (Add tool parameters to description)** reveals two inline radio buttons:

- Diameter only, the default on each launch: `⌀6.5`.
- Diameter with T/H/D: `⌀6.5_T2_H3_D4`.

Hiding and showing the options retains the format for this window. Selecting a format does not immediately change the model and opens no additional dialog.

Both General Description and Cutter Description are filled from actual parameters for all supported tools in the work part, including unused tools. Supported families are Mill, Drill, Barrel, Tcutter and MillForm with an accessible positive diameter. Missing CutcomRegister omits D; a readable zero remains `D0`. Geometry, tool numbers and registers are checked and left unchanged.

An individual tool error rolls back its partial write and is reported in the output result. A general NX update failure stops output and rolls back preparation. There is no separate success dialog.

### Zmin in operation names

This option uses NX selection captured **before the first window opens**:

- If operations were selected, it processes those operations.
- A completely empty selection means all CAM operations in the project, not just programs selected for NC output.
- Folder-only selection or a selection-reading error does not expand the scope to the whole project.
- Work and displayed part must be the same.

Existing, current toolpaths are evaluated using actual Three/Five ToolAxis vectors and `dot(P - O, unit(ToolAxis))`. Values are rounded to four decimal places without unnecessary zeros. For rotary machining the MCS origin must lie on the part's rotation axis. Constant-axis arcs/helices include analytical internal minima; unsupported varying-axis or compound paths, missing data and out-of-date paths are skipped with reasons. This is a CL calculation, not controller simulation.

Supported `HoleDrilling` machine cycles use the standalone Zmin V1.07 algorithm: `Drill` / `Drill,Csink` / `Drill,Deep` spot drilling uses operation-local FBM `DEPTH` to the tip; through-hole `STEP1HOLE` / `STEP2HOLE` features use full local `DEPTH` + bottom offset + the verified length of a standard conical point. Drilling accepts `SYS_CL_TIP` with `IgnoreToolTip` disabled and `SYS_CL_SHOULDER` with it enabled; both include point length. The master feature's `DEPTH_1` is not substituted for operation-local depth. Each hole is uniquely matched to the path point and axis, allowing small FBM coordinate roundoff. Unsupported cycles/settings or even one unresolved Cycle depth leave the whole operation's Zmin suffix unchanged, with a reason in the output result. No partial minimum or substituted Z0 is written. See [spot-drilling and drilling limitations](zmin.md#spot-drilling-and-drilling) for the exact supported profiles.

Through-hole confirmation requires exactly one model feature linked to the operation, of type `STEP1HOLE` or `STEP2HOLE`, on the same axis with the same direction. Local FBM and model entrances may lie at different axial levels; their difference need not equal `TopOffset`. The transverse distance to both axes uses the existing tolerance. Multiple linked coaxial features, including unsupported types, remain ambiguous even if one entrance matches exactly. This check only classifies the hole: each `Cycle` point must still match the actual local entrance in all three coordinates. Local entry, axis and `DEPTH` are neither moved nor replaced with model values; top offset is not added again.

Names are cleaned of leading `COPY_` / `COPY_COPY_` prefixes and trailing `_COPY` / numeric `_Z` chains in any order; `COPY1` and `COPY_1` markers are also supported. For example, `MILL_R0.5_Z-6_COPY_COPY_Z7.75` with a calculated Z of 7.75 becomes `MILL_R0.5_Z7.75`. Fragments inside the core name, such as `MILL_COPY_TOOL` or `MILL_Z1_part`, are retained.

If the final name is occupied, the first available number is inserted **before Z**: `MILL_1_Z-6`, `MILL_2_Z-6`, and so on. All project operations and groups are considered, including unselected objects. The same core name with different final Z values needs no counter. Natural targets of other planned renames are reserved before generated counters. Already correct names are retained; rerunning with the same depths adds no counters. Existing numeric parts of the core name are preserved.

### Order and rollback

Preparation runs just before output, in this order: **Description → numbering of output operations → Zmin in its own selection scope**.

Cancellation or an error before the first NC program is published restores prepared descriptions and names. After successful or partial publication, the NX changes remain with an Undo mark. The result includes changed/current/skipped counts and reasons. Save the PRT manually to retain the changes. Undo in NX does not modify already exported NC files.

## Pre-output checks and program names

The script compares diameters in tool names with actual parameters for all CAM tools, including unused tools. Mismatches appear in a white dialog with red text and a **Continue?** question. Green **«Нет» (No)** is the default and stops; Escape also stops. Red **«Да» (Yes)** skips this check's errors for the current run only.

Mixed or unavailable MCS data also requires an explicit choice to continue. These checks do not repair tool data or coordinate systems.

Post paths, output names, destinations and media are checked. Output is staged before publication; unexpected extra files produced by a post block publication.

You can enter an O number of 1–8 digits with a nonzero value; the O prefix is added automatically. This changes the output filename and NC header, not the NX program-folder name. The extension follows post/configuration settings. An optional second copy of both NC programs and BIN can be written beside the saved project. Click **«Вывести» (Output)** to begin; replacing existing results requires confirmation.

## Sequential subprogram calls

The first program becomes the main program, calls the remaining programs with M98 and ends with M30. Subprograms end with M99. Use O numbers from 1 to 9999. Change the call order with drag-and-drop or the ordering buttons.

**This function was tailored to the author's postprocessor and is not guaranteed to work with another post or controller.** Check the resulting code for your system. If an error occurs, send the message/screenshot and a suitable source NC example so the format can be investigated.

## Multiple work offsets

Choose one to six unique offsets from **G54–G59**, adding/removing them and setting their order. The selection applies to each output program. Machining is repeated at the chosen offsets **tool by tool**; NX MCS objects are not changed.

This transformation has been checked on specific numeric ISO examples and the author's post output. It is not a general converter for every postprocessor or controller.

### Supported structure

The parser expects three-axis numeric ISO with an O header, M06 tool changes and one original G54–G59 selection. It reads modal commands rather than depending on fixed line numbers, whitespace, case or comments.

Each original tool section retains one M06, and the program retains one final M30/M02. Original coordinates, feeds, spindle speeds and compensation values are preserved.

Known modes can be inherited from the header, including G40, and restored where necessary: for example G90 after G91 G28, units, plane, feed and motion modes, and return to G00 after G80. Unknown state is not invented. Tool, H, spindle and coolant commands are not synthesized. A header-only work-offset selection is inserted for each repeat. The legacy initial G94 handling is accepted only where later explicit state establishes it and there is no G95.

The approach must establish **explicit X and Y**, together or in separate blocks, before a **separate absolute rapid Z approach with explicit G43/H in the section**. A combined first XYZ approach, unknown axes, macros, rotations, extra coordinate transformations or unverified G/M commands are rejected.

Each section must have a confirmed Z retract, with canned cycles and cutter compensation cancelled. A retract present only in a `/` optional block is insufficient: both block-skip states are checked. Modal validation is not collision simulation.

### Per-post profiles

Set the following keys in the explicit post's `[Post name]` section of the existing INI. Standard NX catalog posts use Auto; add an explicit post entry to customize its profile. Older INI files default to Auto.

| `WorkOffsetProfile` | Accepted retract |
| --- | --- |
| `Auto` | G91 G28 Z0; G53 only when `WorkOffsetG53Z` is configured. |
| `ISO_G28` | G91 G28 Z0 only; G53 is rejected. |
| `ISO_G53` | G53 only, with required `WorkOffsetG53Z`; G28 is rejected. |

`WorkOffsetG53Z` must be the **verified machine-coordinate Z of a separate retract already produced by the post**, in the NC program's units, using a decimal point. It must match the original output.

Do not guess this value or assume zero is safe. It is not a work-coordinate Z height and does not ask the script to create or change a retract. G53 requires effective G90/G00/G40/G49, explicit G20 or G21 and no unit change. A separate Z retract must precede the XY return.

Controller semantics must be checked against the actual controller documentation. The source guide references the [Haas mill programming workbook](https://www.haascnc.com/content/dam/haascnc/en/service/reference/programming-workbooks/mill---programming-workbook.pdf); that does not establish compatibility with every machine.

### Errors and reports

Unrecognized or ambiguous structure blocks the whole package before NC/BIN publication. The error window shows post, profile, offset list, failed condition and the relevant original NC line with up to two neighboring lines on either side. It shows the original code, not the expanded result.

**«Скопировать данные ошибки» (Copy error details)** copies the diagnostic and script version only when you click it. Text can also be selected/copied, with horizontal scrolling for long lines. Close or Escape dismisses the window. No logs or backups are created and nothing is sent externally.

For investigation, provide the copied error, controller name and **original NC output generated without multiple offsets and without sequential subprogram calls**. A screenshot is useful, but alone may not show enough program structure to fix the issue.

## FANUC BIN

The container filename is `FANUCPRG.BIN`. Choose no BIN output, **«Добавить / обновить» (Add / update)** or **«Новый BIN» (New BIN)**:

- Merge retains other programs and replaces matching O numbers.
- New contains only the selected programs.
- Choose 2, 4, 8 MB or a custom capacity. The full resulting file size is checked; capacity is not increased automatically.
- If several destinations are used, each existing BIN is handled independently.

## Workflow

1. Open and prepare the CAM project. Select individual operations before launching if that mode or the Zmin selection scope is needed.
2. Run the script, select output programs/operations and optionally enable preparation.
3. Review diameter/MCS checks and choose a common post or assign posts individually. Configure paths if needed.
4. Choose the machine, medium or manual folder; add machine roots if required and reselect the destination after saving them.
5. Set output names and any project copy, subprogram calls, offsets or BIN options.
6. Confirm output. Preparation runs, then postprocessing and publication.
7. Review output files and the result, including skipped operations or partial-output errors. Save the PRT separately if required.

## Settings and files

Main settings: `NX_Postprocess_To_Machine.ini` beside the script. Use [configuration](configuration.md#postprocessing) for examples. Post paths and machine roots can be edited in the UI; other settings and explicit machine entries are edited in the INI. Relative paths are resolved from its location. Posts are not bundled.

The last manual folder and project-copy choice are stored in `%LOCALAPPDATA%\NX_Postprocess_To_Machine\LastChoice.ini`. Temporary working folders are cleaned up. The INI editors do not add report or backup files. There are no persistent NC/BIN backups.

A write failure can occur after some outputs have already been published; the error lists saved files. A project copy means an additional output copy, not an automatic PRT save.
