# NXOpen-SCRIPTS

[Русский](README.md) | **English**

Scripts for Siemens NX / Designcenter: CAM preparation, setup sheets, postprocessing, drawing formatting and export. Run them inside NX as journals or through custom ribbon buttons.

Author: **by @Tony_Foxxx**. Source code is available under the [MIT License](LICENSE). See [third-party notices](THIRD_PARTY_NOTICES.en.md) for separately licensed resources.

## Compatibility

Target versions: **NX 2506.8100** and **Designcenter 2606 Build 4002** on Windows. Other builds have not been confirmed compatible. Each guide describes its requirements and limitations. This is English documentation; labels shown in Russian in the scripts are retained below to help you find the controls.

## Scripts

| File | Version | Purpose | Guide |
| --- | --- | --- | --- |
| [NX_Setup_Prototype.py](scripts/NX_Setup_Prototype.py) | V2.73 | Editable sheets with views, tools, operations and per-setup times on the first sheet. | [All features](docs/en/setup-card.md) |
| [Setup_card.py](scripts/Setup_card.py) | V3.08 | Setup_card_V3.08 with WebView2, search, setup numbers, per-setup times and SmartBook styling. | [All features](docs/en/setup-card-v3.md) |
| [NX_Postprocess_To_Machine.cs](scripts/NX_Postprocess_To_Machine.cs) | V1.50 | NC programs and FANUC BIN output to machine folders or removable media. | [All features](docs/en/postprocess.md) |
| [POSTPROCESSING_MENU.cs](scripts/POSTPROCESSING_MENU.cs) | V2.02 | Separate WebView2 menu with background retries for machine folders. | [All features](docs/en/postprocess.md) |
| [NX_Operation_Zmin.py](scripts/NX_Operation_Zmin.py) | V1.09 | Add minimum Z to operation names, including supported spot-drilling and through-hole drilling cycles. | [All features](docs/en/zmin.md) |
| [NX_Rename_Operations_In_Selected_Folder.cs](scripts/NX_Rename_Operations_In_Selected_Folder.cs) | V1.04 | Rename operations in CAM tree order. | [All features](docs/en/rename-operations.md) |
| [NX_Clean_Operation_Names.cs](scripts/NX_Clean_Operation_Names.cs) | V1.01 | Remove COPY and INSTANCE, number operations by base name across depths and preserve each Z suffix. | [All features](docs/en/clean-operation-names.md) |
| [PlanarCHIK.cs](scripts/PlanarCHIK.cs) | V1.01 | Set Tool Position On for selected PLANAR_MILL boundaries and optionally apply a shared Stock value. | [All features](docs/en/planarchik.md) |
| [NX_Planar_Add_Curves.cs](scripts/NX_Planar_Add_Curves.cs) | V1.12 | One boundary per curve in Part and/or Blank, ON/TANTO, plane offsets and a live theme and colour picker. | [All features](docs/en/planar-add-curves.md) |
| [NX_Spiral_Pocket.cs](scripts/NX_Spiral_Pocket.cs) | V1.15 | Circular pockets with tangent arcs and configurable Intol and Outtol. Test release for NX 2606. Requires NX Open Author. | [All features](docs/en/spiral-pocket.md) |
| [PATTERN_CURVE.cs](scripts/PATTERN_CURVE.cs) | V1.17 | Assign or pattern curves and model edges in Part and Blank. Tool side for TANTO and optional Part stock. | [All features](docs/en/pattern-curve.md) |
| [REST_BOUNDARY.cs](scripts/REST_BOUNDARY.cs) | V1.02 | Outline remaining stock as a closed cubic spline or line chain. Select the region and set the outward offset. | [All features](docs/en/rest-boundary.md) |
| [NX_PlanarMill_Select_Curves.cs](scripts/NX_PlanarMill_Select_Curves.cs) | V1.25 | Engraving centerlines and D/2 dots for an existing or new PLANAR_MILL. | [Full guide](docs/en/planar-mill-curves.md) |
| [NX_Engraving_Operation_Diagnostic.cs](scripts/NX_Engraving_Operation_Diagnostic.cs) | V1.01 | Engraving-operation settings snapshot with a text report and JSON export. | [All features](docs/en/engraving-operation-diagnostic.md) |
| [NX_GOST_Smooth_Text.cs](scripts/NX_GOST_Smooth_Text.cs) | V1.01 | Create single-stroke GOST A text from lines and smooth splines using an external FON. | [All features](docs/en/gost-smooth-text.md) |
| [NX_Number_Program_Folders.cs](scripts/NX_Number_Program_Folders.cs) | V1.08 | Number O folders with direct operations and create a missing XLSX register in a folder of your choice. | [All features](docs/en/number-program-folders.md) |
| [NX_Tool_D_To_Description.cs](scripts/NX_Tool_D_To_Description.cs) | V1.06 | Fill tool descriptions with diameter and T, H, D numbers. | [All features](docs/en/tool-description.md) |
| [NX_Delete_Empty_Tools.cs](scripts/NX_Delete_Empty_Tools.cs) | V1 | Delete empty CAM tools without operations, with a preview and one undo step. | [All features](docs/en/delete-empty-tools.md) |
| [NX_ESKD_Format_GOST_A.cs](scripts/NX_ESKD_Format_GOST_A.cs) | V1.47 | ESKD drawing borders, title blocks and annotation formatting. | [All features](docs/en/eskd.md) |
| [NX_Export_Drawing_To_PDF.cs](scripts/NX_Export_Drawing_To_PDF.cs) | V1.13 | Export the current sheet to PDF with adjustable line weights. | [All features](docs/en/export-pdf.md) |
| [NX_Export_Current_View_To_DXF.cs](scripts/NX_Export_Current_View_To_DXF.cs) | V1.24 | Pick a face in NX, a curve chain or the current view; export a 1:1 DXF in the selected revision. | [All features](docs/en/export-dxf.md) |
| [NX_Rename_Assemblies.cs](scripts/NX_Rename_Assemblies.cs) | V1.05 | Rename part and assembly files and update component references. | [All features](docs/en/rename-assemblies.md) |
| [NX_Save_Project_And_Archive.py](scripts/NX_Save_Project_And_Archive.py) | V1 | Save the work-part PRT and replace one sibling ZIP without temporary files. | [All features](docs/en/save-project-archive.md) |
| [NX_Open_Project_Folder.cs](scripts/NX_Open_Project_Folder.cs) | V1.01 | Open the current PRT folder in Windows Explorer. | [All features](docs/en/open-project-folder.md) |
| [NX_Open_Setup_Cards_Folder.py](scripts/NX_Open_Setup_Cards_Folder.py) | V1.01 | Open the current project's setup-sheet folder. | [All features](docs/en/open-setup-cards-folder.md) |
| [NX_Mirror_Project.py](scripts/NX_Mirror_Project.py) | V1.30.10 | CAM-copy trial; historical-support access and one-body experiments with mandatory rollback. No components or automatic save. | [All features](docs/en/mirror-project.md) |
| [NX_Update_Scripts.py](scripts/NX_Update_Scripts.py) | V1.28 | Install and update selected scripts from GitHub or a folder. | [All features](docs/en/updater.md) |

Each guide covers features, use, settings, output files and limitations. See the [changelog](CHANGELOG.en.md) for release history.

### Latest update — Setup_card_V3.08 · 2027-01-02

Checked programs now show **Установ 1**, **Установ 2** and so on beside the operation count. The numbers follow Program Order and update as you change the selection. [Details](docs/en/setup-card-v3.md#latest-release).

### Also released — POSTPROCESSING_MENU V2.02 · 2027-01-02

[POSTPROCESSING_MENU](docs/en/postprocess.md) now shares the WebView2 startup preference. The MCS check shows counts per program and highlights operations to review. The prompt uses the same wording in NX_Update_Scripts V1.28, Setup_card V3.07, PATTERN_CURVE V1.17, DXF V1.24.

If you have not saved a preference, the first menu you open displays **Быстрый запуск скриптов**. The **Оставить WebView2 работать в фоне** checkbox is initially checked. Select **Продолжить** to save your choice. Clear the checkbox first to release WebView2 when the script closes. Closing the prompt with × or Esc leaves the choice unsaved and shows the prompt again on the next launch.

When enabled, WebView2 uses some RAM until NX exits. The first menu can still take time to load. The scripts start WebView2 on demand. Windows and NX startup settings stay unchanged.

To change the shared preference, open updater settings or use the sliders next to the close button in other menus that support fast startup.

### Also released — Script updater V1.26 · 2027-01-01

Click one checkbox to check or clear all highlighted updates. The rows stay highlighted. [Details](docs/en/updater.md#latest-release).

### Also released — Script updater V1.25 · 2027-01-01

Drag across catalog rows to highlight them. The highlight spans the full width without a stripe on the left. Installation checkboxes stay unchanged. [Details](docs/en/updater.md#latest-release).

### Also released — Setup_card_V3.05 · 2027-01-01

3D mesh reading is faster with the same tolerances. The slider remembers the selected precision. The journal can run again after an NX stop. A focus ring identifies the active button. [Details](docs/en/setup-card-v3.md#latest-release).

### Also released — Setup_card_V3.04 · 2027-01-01

The menu and autosave service no longer leave background threads in the NX journal. The menu stays closed during NX shutdown. [Details](docs/en/setup-card-v3.md#latest-release).

### Also released — Setup_card_V3.03 · 2026-12-31

The image grid picker highlights the selected rows and columns again. A4 tables and the final report buttons have updated styling. [Details](docs/en/setup-card-v3.md#latest-release).

### Also released — Setup_card_V3.02 · 2026-12-31

Updated A4 sheets and SmartBook controls. Within an NX session, the journal reuses the WebView2 window even across Python interpreter resets. Progress stays above NX and the first panel explains whether assembly components are available. [Details](docs/en/setup-card-v3.md#latest-release).

### Also released — Setup_card_V3.01 · 2026-12-31

The journal reuses the loaded WebView2 process in the same NX session. The panel runs separately from NX and keeps selections when switching to a screenshot tool. The tool description list uses SmartBook styling. [Details](docs/en/setup-card-v3.md#latest-release).

### Also released — Setup sheets V2.73 and Setup_card_V3.0 · 2026-12-30

The first sheet shows a time for each setup and a total. The separate **Setup_card_V3.0** journal adds searchable WebView2 menus and a SmartBook interface. [Timing rules](docs/en/setup-card.md#latest-release) · [V3 installation and interface](docs/en/setup-card-v3.md#latest-release).

### Also released — Number program folders V1.08 · 2026-12-24

After you delete a numbered folder, the next run restores tree order and removes unused reserve numbers for the current project from Excel. Emptying a folder preserves its number. [Guide](docs/en/number-program-folders.md#latest-release).

### Also released — REST_BOUNDARY V1.02 · 2026-12-24

[REST_BOUNDARY](docs/en/rest-boundary.md) · Smoothing produces a closed cubic spline with continuous curvature across the seam. It fits long straight runs separately and adds control points near tight turns. The IPW search and offset are unchanged.

### Also released — REST_BOUNDARY V1.01 · 2026-12-24

[REST_BOUNDARY](docs/en/rest-boundary.md) · Optional smoothing creates a closed NX spline. The search checks four points per XY cell, then joins regions across strips before filtering by area.

### Also released — PATTERN_CURVE V1.15 · 2026-12-23

Select **Inside** or **Outside** separately for Part and Blank with **TANTO**. **ON** hides the selector and clears the pending choice. This release also includes edge selection from V1.14. Use **Single Curve** for one edge or **Face Edges** for all edges of a face. **Припуск Part** remains available. [Guide](docs/en/pattern-curve.md#latest-release).

### Also released — PATTERN_CURVE V1.13 · 2026-12-23

Use **Припуск Part** to set member stock for selected Part contours and their copies in Planar Mill and Planar Profiling. The option works with model curves and existing operation boundaries. It leaves the ON/TANTO choice intact. [Guide](docs/en/pattern-curve.md#latest-release).

### Also released — PATTERN_CURVE V1.12 · 2026-12-23

Fixed NX error **580079** when closing a part after adding or replacing CAM boundaries from model curves. The journal now releases the temporary boundary used to read the default tool side. [Guide](docs/en/pattern-curve.md#latest-release).

### Also released — DXF export V1.21 · 2026-12-22

Face picking now uses the NX selection manager without loading `Select Object.dlx`. After a pick or cancellation, the journal checks that the menu is on screen and responds. [Guide](docs/en/export-dxf.md#latest-release).

### Also released — PATTERN_CURVE V1.11 · 2026-12-22

When you reopen PATTERN_CURVE in the same NX session, the settings panels and report can reuse WebView2. The journal reads the current CAM operation and its boundaries again. Previous selections are cleared. [Guide](docs/en/pattern-curve.md#latest-release).

### Also released — PATTERN_CURVE V1.10 · 2026-12-22

The **Что добавить?** menu now opens before WebView2 finishes loading. Choose a mode immediately. The journal starts reading the CAM operation and opens the selected panel as soon as it is ready. Double-clicking opens the panel only once. [Guide](docs/en/pattern-curve.md#latest-release).

### Also released — NX_Spiral_Pocket V1.15 · 2026-12-21

**SPIRAL_POCKET** fits tangent arcs to the cutting spiral in circular pockets. Posts that preserve G2/G3 can produce much smaller NC files. Fixed a check that rejected **Intol** or **Outtol** values other than 0.001 mm, including 0.030 mm. Clear the selection, run the updated journal once, choose **Да** (Yes), restart NX and run **Generate**. [Guide](docs/en/spiral-pocket.md#latest-release).

### Also released — NX_Spiral_Pocket V1.14 · 2026-12-20

New **SPIRAL_POCKET** operations show **Progressive Stepover** and **Linearize Helix** below the stepover fields in **Main → Start Events → Spiral Pocket**. Keep **Status = Inactive**. The tool can enter the **Open Area** arc directly after descending into a concentric opening. Clear the selection, run the updated journal once, choose **Да** (Yes), restart NX and create a new operation. [Guide](docs/en/spiral-pocket.md#latest-release).

### Also released — Number program folders V1.07 · 2026-12-20

Fixed the NX journal compilation error on line 510 of V1.06. The range parser now accepts all three separators without enabling C# Preview. [Guide](docs/en/number-program-folders.md#latest-release).

### Also released — NX_Spiral_Pocket V1.13 · 2026-12-20

**SPIRAL_POCKET** starts automatic entry at the edge of a **Blank Boundaries** hole, accounting for tool radius, stock and clearance. **Open Area** controls the arc. The template includes a dedicated image. **Retract → Arc** and a separate **Final** control the exit. Refresh automatic loading, restart NX and regenerate the toolpath. [Guide](docs/en/spiral-pocket.md#latest-release).

### Also released — NX_Spiral_Pocket V1.12 · 2026-12-20

**SPIRAL_POCKET** uses one helical move per level with the center at the end of the descent. **Start of Path Events → Spiral Pocket** has two dedicated checkboxes, **Progressive Stepover** and **Linearize Helix**. Keep **Status = Inactive**. Update the journal, refresh automatic loading, restart NX and regenerate the path. [Guide](docs/en/spiral-pocket.md#latest-release).

### Also released — NX_Spiral_Pocket V1.11 · 2026-12-20

**SPIRAL_POCKET** now writes a constant-diameter entry as short helical arcs. For progressive roughing, create a new operation, select **Follow Periphery** and enable **Island Cleanup**. XY pitch increases towards the **Stepover** limit. For a pre-existing circular opening, use **Blank Boundaries → Outside**, **Outward** and **Open Area → Arc**. [Guide](docs/en/spiral-pocket.md#latest-release).

### Also released — NX_Spiral_Pocket V1.10 · 2026-12-20

Choose **Outward** or **Inward** under **Follow Periphery → Pattern Direction**. For **Ramp on Shape** from the center, **Minimum Ramp Length** sets the diameter of a fixed helix with a tangent arc to the spiral. From the outside, the cutter descends along the outer pass. Run the updated journal to refresh automatic loading and restart NX. [Guide](docs/en/spiral-pocket.md#latest-release).

### Also released — Clean operation names V1.01 · 2026-12-20

A change in depth no longer restarts numbering. After `CHIST_15_Z-0.611`, the next operation with the same base name and a depth of −4.988 becomes `CHIST_16_Z-4.988`. This applies to any base name and includes operations without Z. [Numbering rules and examples](docs/en/clean-operation-names.md#latest-release).

### Also released — Number program folders V1.06 · 2026-12-20

If the XLSX register is missing, the journal offers to create it. Choose a folder once and the journal saves the path in the INI. Only O folders with direct operations receive numbers. A parent keeps its name if all operations are in subfolders. [Guide](docs/en/number-program-folders.md#latest-release).

### Also released — PATTERN_CURVE V1.09 · 2026-12-20

In **Кривые с модели** (model curves), the counts next to **Part Boundaries** and **Blank Boundaries** show how many contours the selected operation already has. They update when you switch operations so you can decide whether to replace existing contours. [Guide](docs/en/pattern-curve.md#latest-release).

### Also released — NX_Spiral_Pocket V1.09 · 2026-12-20

In NX 2606, run the journal once in **Manufacturing**, choose **Да** (Yes) and restart NX. You can then create **SPIRAL_POCKET** from **Create Operation → QM_SPIRAL** in future sessions. Run the journal again and choose **Нет** (No) to turn this off. [Guide](docs/en/spiral-pocket.md#latest-release).

### Also released — PATTERN_CURVE V1.08 · 2026-12-20

In **Кривые с модели** (model curves), **Удалить существующие кривые** replaces the selected operation’s curve contours in Part, Blank or both. It is off by default and works with or without a pattern. The model curves remain in the part. [Guide](docs/en/pattern-curve.md#latest-release).

### Also released — NX_Spiral_Pocket V1.08 · 2026-12-20

**Ramp on Shape** now follows an inward spiral to the first cutting point without reversing. **Cut Direction** sets the winding direction. **Common Depth = 0** produces one cutting level at the floor plus stock. [Guide](docs/en/spiral-pocket.md#latest-release).

### Also released — Script updater V1.24 · 2026-12-20

The window opens before WebView2 finishes starting. The catalog loads in parallel and unchanged scripts are checked faster. A light blur replaces the gray overlay behind dialogs. [Guide](docs/en/updater.md#latest-release).

### Also released — NX_Spiral_Pocket V1.07 · 2026-12-20

Fixed the **Material Side** error for closed edges with **Tool Side → Inside**. Restart NX, load the updated journal and click **Generate** in the same V1.06 operation. [Guide](docs/en/spiral-pocket.md#latest-release).

### Also released — PATTERN_CURVE V1.07 · 2026-12-20

In **Кривые с модели** (model curves), choose **Без массива** to assign the original curves to Part, Blank or both without points or copies. The NX **Specify Plane** selector is back. Select a planar face or plane in the model and use **Plane Dialog** for offsets. [Guide](docs/en/pattern-curve.md#latest-release).

### Also released — NX_Spiral_Pocket V1.06 · 2026-12-20

The new **SPIRAL_POCKET** reads stepover, cut levels, feeds, stock, corner radius and entry from NX on **Generate** without a separate settings dialog. **Region Start Points** sets the entry location. After updating, restart NX, load the journal and create a new operation. Existing configured operations keep their saved parameters. [Guide](docs/en/spiral-pocket.md#latest-release).

### Also released — NX_Spiral_Pocket V1.05 · 2026-12-20

**SPIRAL_POCKET** accepts automatic and user-defined boundary planes parallel to MCS XY. **Specify Floor** sets the bottom independently. In NX keep **Follow Part** and **Floor Only**. Select **Spiral Pocket · Авто** in the spiral editor. Restart NX, run the updated journal and reuse the V1.04 operation. [Guide](docs/en/spiral-pocket.md#latest-release).

### Also released — NX_Spiral_Pocket V1.04 · 2026-12-20

Define the pocket and islands in **Part Boundaries** inside `SPIRAL_POCKET` and set the bottom using **Floor**. The first **Generate** opens spiral settings. Regeneration preserves NX system events. You can enter X and Y for the entry point. When upgrading from V1.03, restart NX and create a new operation. [Guide](docs/en/spiral-pocket.md#latest-release).

### Also released — NX_Spiral_Pocket V1.03 · 2026-12-19

Added `QM_SPIRAL → SPIRAL_POCKET`. Define the pocket in MILL_BND Part Boundaries, set entry and stepover in User Parameters and rebuild the path with Generate. Run the journal once per NX session. The DLL requires an NX Open Author license. [Guide](docs/en/spiral-pocket.md#latest-release).

### Also released — Script updater V1.23 · 2026-12-19

Changing the accent color now immediately updates the window background, table header, selected row, scrollbar, controls and dialogs, even when all scripts are up to date. [Guide](docs/en/updater.md#latest-release).

### Also released — Script updater V1.22 · 2026-12-19

Choose a script destination from the gear menu. The updater saves the path in its INI and scans the selected folder immediately. If the previous folder is unavailable, choose a new one directly in the catalog. Existing files stay in place. [Guide](docs/en/updater.md#latest-release).

### Also released — NX_Spiral_Pocket V1.02 · 2026-12-19

Fixed an InvalidCastException on startup when the geometry tree includes a group outside an MCS. The dialog now opens with or without an operation selected. If the selected operation lacks a usable MCS, choose one explicitly. [Guide](docs/en/spiral-pocket.md#latest-release).

### Also released — NX_Spiral_Pocket V1.01 · 2026-12-19

New operations use 0.001 mm each for inside and outside tolerances. The journal verifies both after writing the path. This reduces the error when a postprocessor converts arcs to line segments. Recreate existing V1 operations to apply the fix. [Guide](docs/en/spiral-pocket.md#latest-release).

### Also released — NX_Spiral_Pocket V1 · 2026-12-19

Test release for NX 2606. Select a pocket floor to calculate an Archimedean spiral, a rectangular spiral or passes around islands. Choose a helical, ramp or plunge entry and pick its location or use automatic placement. The XY preview shows the path before a locked CAM operation is created. [Guide](docs/en/spiral-pocket.md#latest-release).

### Also released — PATTERN_CURVE V1.06 · 2026-12-13

The start window now has a taller title bar with even spacing above and below the icon and close button. Both choices fit when you shrink the window. [Guide](docs/en/pattern-curve.md#latest-release).

### Also released — Script updater V1.21 · 2026-12-09

The light R10 HTML window opens inside NX with WebView2. The catalog loads on launch; separate filters show updates and new scripts, with a sortable release date. Files absent from the catalog stay hidden. A click inspects a row; a checkbox or double-click marks it for application. [Guide](docs/en/updater.md#latest-release).

### Also released — DXF export V1.20 · 2026-12-09

The picker explains which face or region to click in NX. The HTML pages now meet the rounded window outline without a gap. [Guide](docs/en/export-dxf.md#latest-release).

### Also released — PATTERN_CURVE V1.02 · 2026-12-09

The complete panel opens in one window. It hides during geometry selection and marks confirmed picks when it returns. Part and Blank have independent ON/TANTO settings. Results open in a separate report window. [Details](docs/en/pattern-curve.md#latest-release).

### Also released — PATTERN_CURVE V1.01 · 2026-12-08

Curve and point selection is available while WebView2 starts. The operation list loads on demand. The window has a circular SmartBook close button and NX offers connected and tangent curve selection. [Details](docs/en/pattern-curve.md#latest-release).

### Also released — DXF export V1.16 · 2026-12-08

Fixed the error after pressing **OK** in “По кривым…” when NX returned the selected edges and curves through the dialog without a separate model collector. [Details](docs/en/export-dxf.md#latest-release).

### Also released — DXF export V1.15 · 2026-12-08

“По кривым…” now opens the native NX curve-rule menu. The first screen accepts clicks while WebView2 starts; no button is selected on entry. The close button is circular. [Details](docs/en/export-dxf.md#latest-release).

### Also released — PATTERN_CURVE V1 · 2026-12-08

Use one panel to pick curves, a common origin and two independent steps. The counts include the original position. Both boundary sets can share the same copies. [Details](docs/en/pattern-curve.md#latest-release).

### Also released — DXF export V1.14 · 2026-12-08

One WebView2 window stays open across steps. It appears after the first page is ready and remembers manual resizing on this PC. Pick individual curves or edges in NX without preselecting them. [Details](docs/en/export-dxf.md#latest-release).

### Also released — DXF export V1.13 · 2026-12-08

Fixed the “Journal syntax error” reported when starting V1.12 in Designcenter 2606. The HTML dialog no longer requires extra .NET assembly references or preview C# features. [Details](docs/en/export-dxf.md#latest-release).

### Also released — DXF export V1.12 · 2026-12-08

The NX export dialogs now render real HTML/CSS in WebView2. The first page gives two instructions for picking a face; the native NX prompt repeats the instruction during selection. [Details](docs/en/export-dxf.md#latest-release).

### Also released — DXF export V1.11 · 2026-12-08

The dialogs, filename field and open menus now use SmartBook Neo styling. The DXF revision list marks the selected year and supports both mouse and keyboard. [Details](docs/en/export-dxf.md#latest-release).

### Also released — DXF export V1.10 · 2026-12-08

Export buttons are white at rest and turn light lavender on hover. Antialiased corners retain straight sides. A check mark identifies the selected mode. [Details](docs/en/export-dxf.md#latest-release).

### Also released — DXF export V1.09 · 2026-12-08

Pick a planar face or keep the current view. Coincident outlines no longer interrupt outer-contour export. Select a DXF revision from R12 through 2018 for the machine control. [Guide and format selection](docs/en/export-dxf.md#latest-release).

### Also released — Engraving centerlines for PLANAR_MILL V1.25 · 2026-12-07

At a widened bend such as the foot of a 2, the journal measures the diagonal and base widths separately before they enter the bend. It offsets each straight inner wall by half its local stroke width. The two axis lines meet at the same angle as the walls. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.25 source SHA-256 is `5919b56c687dad27a754404b67daefa3697f7ec1f9f9946f4f6c629d13b69a90`.

### Also released — Engraving centerlines for PLANAR_MILL V1.24 · 2026-12-07

The diagonal and base of a 2 now meet at a sharp vertex even when its flanks are represented by slightly bowed spline spans. On an 8 the journal reconstructs two long circular arcs from the outer wall and the two holes. The same rules apply to other outlines with these features. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.24 source SHA-256 is `abdb0077409ab13a5d092a9e695ca861a93b1824acde53dd2fa2fd5fa6480bd8`.

### Also released — Engraving centerlines for PLANAR_MILL V1.23 · 2026-12-07

The journal follows both walls along a complete open stroke or independent loop. Straight runs and circular turns become native NX lines and arcs. The same geometry rules apply to digits, letters and symbols at any rotation. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.23 source SHA-256 is `0f41ac93806f338cfaa48eade076ffc1b1c46a085119eae95b09ae8a127d5ac9`.

### Also released — Engraving centerlines for PLANAR_MILL V1.22 · 2026-12-06

Fixed a spike where the straight stem of a 6 meets a nearly circular bowl. The journal builds one **Open** boundary from a line and a tangent circular arc. The returning end stops short of the stem. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.22 source SHA-256 is `03d91baa6c70c83e7136bdfbf078a499d796b3ebc3cf81acc78d90cfcda0c448`.

### Also released — Engraving centerlines for PLANAR_MILL V1.21 · 2026-12-06

The fitted curve stays within 0.002 mm of the reconstructed polyline along its entire length. Thin sections have a tighter limit of 5% of the local stroke width. A confirmed elliptical bowl and its tangent stem form one **Open** pass. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.21 source SHA-256 is `47db69345d36eb629bcc1b722a8d1dcf43b5aa8ab2f95a7b961606cd64bed556`.

### Also released — Engraving centerlines for PLANAR_MILL V1.20 · 2026-12-04

On a circular 6, the straight stem joins the bowl tangentially. The journal adds one **Open** Part Boundary starting at the free end of the stem. The returning arc stops short of the stem. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.20 source SHA-256 is `ae7bd698c9d01fc1594935d03f15bc166943f1a83ea69ec3ee0ed556d7f06805`.

### Also released — Engraving centerlines for PLANAR_MILL V1.19 · 2026-12-04

A rounded tip on a digit such as 2 could split one centerline into two branches and stop the setback calculation. V1.19 uses the face outline to identify branches that belong to one cap. The free end sits half the local stroke width from the cap. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.19 source SHA-256 is `78efe5caa3110c6f94c1ca89c7aaa6de15f9a087c55ecfa069e3bea2dbc00b63`.

### Also released — ESKD drawing formatting V1.47 · 2026-12-03

The public updater installs ESKD with the exact GOST type A Italic v111 font inside the journal. A new PC needs no GitHub sign-in, separate TTF or personal build. Existing INI settings are retained. [Setup](docs/en/eskd.md#latest-release).

Public source SHA-256 for V1.47: `764aaf980b1ec703dc3904dafec3b64e49f97f0a0422c673044009815abdca5f`.

### Also released — ESKD drawing formatting V1.45 · 2026-12-03

On sheets with stale views in a dimensioned drawing, formatting no longer forces geometry updates. Live dimensions can still receive the ESKD style. If editing one breaks a known dimension link, its edit is rolled back and verified before work continues. [Guide](docs/en/eskd.md#latest-release).

Source SHA-256 for V1.45 is `1efd424442ca8e0204860e5bf6f2ac91d9e1e9431e4cd98cecce2bf64cbc92fa`.

### Also released — ESKD drawing formatting V1.44 · 2026-12-03

An out-of-date view is updated before line widths are edited. If a dimension still has no live geometry reference, the journal leaves it untouched and lists it by sheet. [Checking an existing drawing](docs/en/eskd.md#existing-drawings). [Latest release](docs/en/eskd.md#latest-release).

Source SHA-256 for V1.44 is `dfd92a64cc0f45cb3313c8f23393e6afd4ed8c06bd08b449ba80bdfb3495c065`.

### Also released — ESKD drawing formatting V1.43 · 2026-12-03

Fixed the `SortedDictionary` compilation error. The journal no longer needs a manual reference to `System.Collections.dll`. The warning summary, group order and full details are unchanged. [Guide](docs/en/eskd.md#latest-release).

Source SHA-256 for V1.43 is `70678854f7b9cca3304b52df496d76c684cbf1ce2c1fc0efebad50f073a9d8f0`.

### Also released — ESKD drawing formatting V1.42 · 2026-12-03

On existing drawings, the journal checks the displayed arrows and precision on each dimension. If a view cannot update, its edit is rolled back and formatting continues with the remaining views. Details can be copied from the warnings dialog. [Guide](docs/en/eskd.md#latest-release).

Source SHA-256 for V1.42 is `31ed8d624fa6c3510bf1cce1d7002114f04fc119aeb9d47a48784a08dfd9caad`.

### Also released — Curves for PLANAR V1.12 · 2026-11-24

The options dialog, palette and report headings now use DirectWrite at the monitor’s pixel resolution. Small text has more distinct strokes, and secondary labels have higher contrast in both themes. [Guide](docs/en/planar-add-curves.md#latest-release).

Source SHA-256 for V1.12 is `28c50a902f426f5c7438c5bb6213e6aabf9ab110a9e9af456acd81efe7e1312a`.

### Also released — Curves for PLANAR V1.11 · 2026-11-24

Small labels use larger type and grayscale antialiasing. The journal paints each selection button in all states, including when it is pressed or focused, to prevent the extra Windows radio dot. [Guide](docs/en/planar-add-curves.md#latest-release).

Source SHA-256 for V1.11 is `c89dc93783fed90f1b617f6405bdaca74024a86d786c90fceb3de95a81e26b93`.

### Also released — Curves for PLANAR V1.10 · 2026-11-24

The header gear opens light and dark themes, a continuous colour picker and HEX input. Dragging the marker immediately updates the buttons and checkboxes. The compact ON dialog expands the two side selectors in TANTO. [Guide](docs/en/planar-add-curves.md#latest-release).

Source SHA-256 for V1.10 is `19973515bc537f3920759e30d0e805a20be15bb62947617a04c3d66163bc4fc9`.

### Also released — Curves for PLANAR V1.09 · 2026-11-24

The rounded start dialog remembers confirmed settings. Select **Part Boundaries**, **Blank Boundaries**, or both. With both checked, pick the part curves first and the blank curves second. One Undo step covers both sets. [Guide](docs/en/planar-add-curves.md#latest-release).

V1.09 source SHA-256 is `34bfd81c0f8065032c0a6440fed4d2b8804e959f69b7e65472c3530ad89dbb8a`.

### Also released — Engraving centerlines for PLANAR_MILL V1.18 · 2026-11-24

An NX interrupt during startup now opens a Windows **Retry / Cancel** dialog. Retry acknowledges the interrupt and reads the work part once more. Cancel ends the journal before any CAM edit. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.18 source SHA-256 is `05355bc3f2fa5d50799292b41571b4a645be5e72a9c782f258d3d82fc41a809d`.

### Also released — Engraving centerlines for PLANAR_MILL V1.17 · 2026-11-24

The journal now reads the work part by its UF tag. If NX reports **User abort** at startup, the journal exits normally. An interruption during editing rolls back the curves, boundaries and any new operation from that run. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.17 source SHA-256 is `9470e594d7f6a105d2031025c533f29c2e61224ce62295a6e6af13bb37a3a5aa`.

### Also released — Engraving centerlines for PLANAR_MILL V1.16 · 2026-11-24

The diagonal meets the crossbar of a bevelled ‘4’ at a sharp corner. The curved serif of a ‘1’ reaches the nose before turning onto the stem. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.16 source SHA-256 is `c470268a5e5d1f111604d247e9514c98cc4d5ab06f4436954d19e76700358a03`.

### Also released — Curves for PLANAR V1.08 · 2026-11-24

The NX Plane constructor now sets the common boundary plane. Choose **At Distance** for an offset, or use a construction method such as **At Angle** or **Bisector**. [Guide](docs/en/planar-add-curves.md#latest-release).

### Also released — Curves for PLANAR V1.07 · 2026-11-24

The NX selection dialogs now start with “Выберите плоскость в модели” (Select a plane in the model) and “Выберите кривые в модели” (Select curves in the model). The action stays at the front of a narrow window. [Guide](docs/en/planar-add-curves.md#latest-release).

### Also released — Engraving operation diagnostic V1.01 · 2026-11-23

Select one operation and click **Save JSON** to capture the settings. [Guide](docs/en/engraving-operation-diagnostic.md).

V1.01 source SHA-256 is `27edbd5b40c68ec73b3525f443966e2afa83bfc42ef5d0331cf6c51a031f03b8`.

### Also released — Curves for PLANAR V1.05 · 2026-11-23

Fixed the journal compilation error on line 425 in Designcenter 2606. The journal now counts and sorts the boundary type codes using the collections available to the NX journal compiler. [Guide](docs/en/planar-add-curves.md#latest-release).

### Also released — Setup sheets V2.72 · 2026-11-19

The × in the upper-right corner removes one sheet after confirmation. Ctrl+Z restores it. Re-export replaces each selected setup at its saved position. The script resolves short paths from older cards against Program Order. Selecting a subfolder of a saved setup shows which folder to select to update it.

V2.72 preserves the original line endings in the markup and notes of unselected setups during partial updates on Windows. Update **«Карта наладки»** to **V2.72** in the updater and regenerate the HTML. [Sheet deletion and partial updates](docs/en/setup-card.md#latest-release).

### Also released — Mirrored CAM project trial V1.30.10 · 2026-11-16

V1.30.09 passed historical contexts without 821049 and rolled back. The edge was traced to Blend selection; Part Box and two historical inputs were absent from the separate map. V1.30.10 tests a smaller original-history selection in an independent editor without assignment, Validate or Commit. Primary blockers remain. [Result and limits](docs/en/mirror-project.md#map-selection-v13010).

All **855 focused checks outside NX** pass, including **147 using C fixtures**. Next run: **V1.30.10** from the saved source PRT with the same plane. Return parent-path, reduced-view and rollback results; do not save the experimental copy. Complete CAM transfer remains unconfirmed.

## Installation

1. Create a writable script folder. The default is `C:\ProgramData\NX_SCRIPTS`.
2. [Download the updater](https://raw.githubusercontent.com/TonyFoxxxx/NXOpen-SCRIPTS/main/scripts/NX_Update_Scripts.py) into that folder as `NX_Update_Scripts.py`.
3. In NX, open **Tools → Journal → Play**, select the updater and run it.
4. To change the destination, open **Settings → Script destination → Choose…**. If the folder is unavailable, click **Choose folder…** in the catalog.
5. Select the scripts you need and click **«Применить выбранное» (Apply selected)**.
6. Configure them using their guides. For postprocessing, select TCL/DEF files through **«Пути к постпроцессорам» (Postprocessor paths)** and machine roots through **«Папки со станками…» (Machine folders)** in the destination window. For numbering, connect the existing register or set a range and choose a folder on first use. The ESKD journal installs its font on first use.

The default working folder does not require an updater INI. Updates preserve existing settings for other scripts. Installed scripts run through the same Journal menu or ribbon buttons.

## Create a launch button once

**Create each script's button only once.** It points to a local file at a fixed path. The updater replaces that file's contents, so the button keeps working.

1. Right-click an empty area of the NX ribbon and choose **Customize**.
2. On **Commands**, select **New Item** (called **New Button** in some versions), then drag **New User Command** onto the required toolbar.
3. Keep Customize open, right-click the new button and select **Edit Action**.
4. Choose **Execute an Action** or **Journal File**, depending on NX version. Browse to `C:\ProgramData\NX_SCRIPTS\NX_Update_Scripts.py`. For another script, select its `.py` or `.cs` file.
5. Set a name and optional icon, confirm, close Customize and test the button.

[Detailed button and role instructions](docs/en/installation.md#buttons). Moving the scripts to a different folder requires updating button paths.

The old updater filename, `NX_Update_Script_Buttons.py`, requires a [one-time migration](docs/en/installation.md#migrating-from-the-old-updater-name). Subsequent updates use `NX_Update_Scripts.py`.

## INI settings

Files in `config/` ending in `.example.ini` are examples. On a new GitHub installation, the updater creates a working INI if it is absent.

| Script | Example | Working settings |
| --- | --- | --- |
| Setup sheets | [Download](https://raw.githubusercontent.com/TonyFoxxxx/NXOpen-SCRIPTS/main/config/NX_Setup_Prototype.example.ini) | `NX_Setup_Prototype.ini` beside the script; `[SetupCard] programmer`. |
| Postprocessing | [Download](https://raw.githubusercontent.com/TonyFoxxxx/NXOpen-SCRIPTS/main/config/NX_Postprocess_To_Machine.example.ini) | `NX_Postprocess_To_Machine.ini` beside the script; your posts and machine folders. |
| ESKD | [Download](https://raw.githubusercontent.com/TonyFoxxxx/NXOpen-SCRIPTS/main/config/NX_ESKD_Settings.example.ini) | `NX_ESKD_Settings.ini` beside the script; title-block text and formatting. |
| Numbering | [Download](https://raw.githubusercontent.com/TonyFoxxxx/NXOpen-SCRIPTS/main/config/NX_Numbering_Settings_v1.0.example.ini) | `NX_Numbering_Settings_v1.0.ini` beside the script and the register specified by `RegistryFile`; the updater migrates the old pair when updating. |
| Updater | [Download](https://raw.githubusercontent.com/TonyFoxxxx/NXOpen-SCRIPTS/main/config/NX_Update_Scripts.example.ini) | `NX_Update_Scripts.ini` beside the script; source and working folder. |

For manual installation, remove `.example` from the filename and fill in your settings. Do not replace existing INI files or numbering history with examples. See [configuration](docs/en/configuration.md).

## Updates

Open the updater to compare installed and available versions automatically. Select the required rows and click **«Применить выбранное» (Apply selected)**.

Stable filenames keep NX buttons working. New scripts and locally modified files require manual selection. Downgrades are blocked. The updater replaces itself after its window closes; its new version runs next time.

[Updater features, file states and troubleshooting](docs/en/updater.md).

## Repository layout

| Path | Contents |
| --- | --- |
| `scripts/` | Scripts with stable filenames. |
| `config/` | Example INI files. |
| `templates/` | Empty register for the first numbering installation. |
| `manifest.json` | Updater catalog. |
| `docs/` | Russian script, installation and configuration guides. |
| `docs/en/` | English versions of the guides. |
| `tools/`, `tests/`, `.github/workflows/` | Validation tools and automated tests. |

## Development

See [publishing instructions](docs/en/publishing.md) for adding scripts, versioning and release checks. Keep the Russian and English documentation in sync when changing user-visible behavior.

[GitHub Actions](https://github.com/TonyFoxxxx/NXOpen-SCRIPTS/actions) checks the catalog and updater logic on Windows and Linux. Windows checks also exercise postprocessor drawing in a real TreeView. These tests do not run NXOpen; execution inside NX must be tested separately.

