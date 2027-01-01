# Changelog

[Русский](CHANGELOG.md) | **English**

## 2027-01-02 — Setup_card_V3.08

Checked programs now show **Установ 1**, **Установ 2** and so on beside the operation count. The numbers follow Program Order and update as you change the selection. Search and collapsed folders preserve the numbering. [Details](docs/en/setup-card-v3.md#latest-release).

## 2027-01-02 — POSTPROCESSING_MENU V2.02

- The menu now shares the WebView2 preference and reuses an idle controller on the same NX UI thread. Closing the menu stops machine discovery and releases project data and handlers. Use the sliders beside the close button to change the preference.
- The MCS check groups operations by program, displays counts and highlights differences. If one MCS covers more than half of the resolved operations, the table initially shows exceptions. Unresolved entries stay visible. The Back button now highlights on hover.
- NX_Update_Scripts V1.28, Setup_card V3.07, PATTERN_CURVE V1.17, DXF V1.24 use the same first-run text, which applies to all scripts that support fast startup. Existing choices remain valid.

## 2027-01-01 — WebView2 background setting

NX_Update_Scripts V1.27, Setup_card V3.06, PATTERN_CURVE V1.16, DXF V1.23

A single confirmation controls whether WebView2 stays in memory between launches. Each journal still works as a standalone file. DXF includes the V1.22 face edge choices.

## 2027-01-01 — POSTPROCESSING_MENU V2.01

The new WebView2 menu installs alongside V1.50. If a machine folder takes more than three seconds to respond, its last known entries appear dimmed. The list refreshes automatically when access returns. [Details](docs/en/postprocess.md).

## 2027-01-01 — Script updater V1.26

One checkbox controls all highlighted updates. Click an empty box to check the group or a checked box to clear it. The rows stay highlighted. New installations and checkmarks outside the group are unaffected. [Details](docs/en/updater.md#latest-release).

## 2027-01-01 — Script updater V1.25

Catalog rows now have a full-width highlight without a stripe on the left in all four color schemes. Drag or use Shift to highlight a range and Ctrl to toggle individual rows. The list scrolls at its edges. Dragging neither selects text nor changes installation checkboxes. [Details](docs/en/updater.md#latest-release).

## 2027-01-01 — Setup_card_V3.05

3D mesh reading is faster with the same tolerances. The slider remembers the selected precision. The journal can run again after an NX stop. A focus ring identifies the active button. [Details](docs/en/setup-card-v3.md#latest-release).

## 2027-01-01 — Setup_card_V3.04

The menu and autosave service no longer leave background threads in the NX journal. The menu stays closed during NX shutdown. [Details](docs/en/setup-card-v3.md#latest-release).

## 2026-12-31 — Setup_card_V3.03

The image grid picker highlights the selected rows and columns again. A4 tables and the final report buttons have updated styling. [Details](docs/en/setup-card-v3.md#latest-release).

## 2026-12-31 — Setup_card_V3.02

Updated A4 sheets and SmartBook controls. Within an NX session, the journal reuses the WebView2 window even across Python interpreter resets. Progress stays above NX and the first panel explains whether assembly components are available. [Details](docs/en/setup-card-v3.md#latest-release).

## 2026-12-31 — Setup_card_V3.01

The journal reuses the loaded WebView2 process in the same NX session. The panel runs separately from NX and keeps selections when switching to a screenshot tool. The tool description list uses SmartBook styling. [Details](docs/en/setup-card-v3.md#latest-release).

## 2026-12-30 — Setup sheets V2.73 and Setup_card_V3.0

The first sheet shows a time for each setup and a total. The separate **Setup_card_V3.0** journal adds searchable WebView2 menus and a SmartBook interface. [Timing rules](docs/en/setup-card.md#latest-release) · [V3 installation and interface](docs/en/setup-card-v3.md#latest-release).

## 2026-12-24 — Number program folders V1.08

After you delete a numbered folder, the next run restores tree order and removes unused reserve numbers for the current project from Excel. Emptying a folder preserves its number. [Guide](docs/en/number-program-folders.md#latest-release).

## 2026-12-24 — REST_BOUNDARY V1.02

- Smoothing produces a closed cubic spline with continuous curvature across the seam. It fits long straight runs separately and adds control points near tight turns. The IPW search and offset are unchanged.
- The journal bounds the deviation of the fitted spline from the detected, expanded contour. At the default XY step of 0.05 mm and offset of 0.5 mm, the limit is 0.024 mm. The IPW mesh and the search grid also affect how closely the contour represents the stock. [Guide](docs/en/rest-boundary.md)

## 2026-12-24 — REST_BOUNDARY V1.01

- Optional smoothing creates a closed NX spline. The search checks four points per XY cell, then joins regions across strips before filtering by area.
- The XY step of 0.05 mm uses a 0.025 mm sample pitch. A 420 × 280 mm test plate passed at this setting. Check the [guide](docs/en/rest-boundary.md) for the smoothing fallback and limits.

## 2026-12-23 — REST_BOUNDARY V1

- Compare IPW and Part along the Z axis of the operation MCS or the current WCS. Set the stock threshold, XY grid step and minimum area.
- Select areas in the preview and create closed chains of line segments on one plane. Overlapping offsets merge. A single Undo removes the new curves.
- [Guide](docs/en/rest-boundary.md) with instructions for selecting a saved IPW if automatic retrieval is unavailable.

## 2026-12-23 — PATTERN_CURVE V1.15

Select **Inside** or **Outside** separately for Part and Blank with **TANTO**. **ON** hides the selector and clears the pending choice. This release also includes edge selection from V1.14. Use **Single Curve** for one edge or **Face Edges** for all edges of a face. **Припуск Part** remains available. [Guide](docs/en/pattern-curve.md#latest-release).

## 2026-12-23 — PATTERN_CURVE V1.13

Use **Припуск Part** to set member stock for selected Part contours and their copies in Planar Mill and Planar Profiling. The option works with model curves and existing operation boundaries. It leaves the ON/TANTO choice intact. [Guide](docs/en/pattern-curve.md#latest-release).

## 2026-12-23 — PATTERN_CURVE V1.12

Fixed NX error **580079** when closing a part after adding or replacing CAM boundaries from model curves. The journal now releases the temporary boundary used to read the default tool side. [Guide](docs/en/pattern-curve.md#latest-release).

## 2026-12-22 — DXF export V1.21

Face picking now uses the NX selection manager without loading `Select Object.dlx`. After a pick or cancellation, the journal checks that the menu is on screen and responds. If the panel cannot be restored, the journal releases its lock on NX and cancels the export. [Guide](docs/en/export-dxf.md#latest-release).

## 2026-12-22 — PATTERN_CURVE V1.11

When you reopen PATTERN_CURVE in the same NX session, the settings panels and report can reuse WebView2. The journal reads the current CAM operation and its boundaries again. Previous selections are cleared. [Guide](docs/en/pattern-curve.md#latest-release).

## 2026-12-22 — PATTERN_CURVE V1.10

The **Что добавить?** menu now opens before WebView2 finishes loading. Choose a mode immediately. The journal starts reading the CAM operation and opens the selected panel as soon as it is ready. Double-clicking opens the panel only once. [Guide](docs/en/pattern-curve.md#latest-release).

## 2026-12-21 — NX_Spiral_Pocket V1.15

**SPIRAL_POCKET** fits tangent arcs to the cutting spiral in circular pockets. Posts that preserve G2/G3 can produce much smaller NC files. Fixed a check that rejected **Intol** or **Outtol** values other than 0.001 mm, including 0.030 mm. Clear the selection, run the updated journal once, choose **Да** (Yes), restart NX and run **Generate**. [Guide](docs/en/spiral-pocket.md#latest-release).

## 2026-12-20 — NX_Spiral_Pocket V1.14

New **SPIRAL_POCKET** operations show **Progressive Stepover** and **Linearize Helix** below the stepover fields in **Main → Start Events → Spiral Pocket**. Keep **Status = Inactive**. The tool can enter the **Open Area** arc directly after descending into a concentric opening. Clear the selection, run the updated journal once, choose **Да** (Yes), restart NX and create a new operation. [Guide](docs/en/spiral-pocket.md#latest-release).

The template includes both checkboxes on **Main**. Installation compares its contents with the file on disk. If the template for this version has been edited, installation stops and preserves the existing file.

## 2026-12-20 — Number program folders V1.07

Fixed the NX journal compilation error on line 510 of V1.06. The range parser now accepts all three separators without enabling C# Preview. [Guide](docs/en/number-program-folders.md#latest-release).

## 2026-12-20 — NX_Spiral_Pocket V1.13

**SPIRAL_POCKET** starts automatic entry at the edge of a **Blank Boundaries** hole, accounting for tool radius, stock and clearance. **Open Area** controls the arc. The template includes a dedicated image. **Retract → Arc** and a separate **Final** control the exit. Refresh automatic loading, restart NX and regenerate the toolpath. [Guide](docs/en/spiral-pocket.md#latest-release).

## 2026-12-20 — NX_Spiral_Pocket V1.12

**SPIRAL_POCKET** uses one helical move per level with the center at the end of the descent. **Start of Path Events → Spiral Pocket** has two dedicated checkboxes, **Progressive Stepover** and **Linearize Helix**. Keep **Status = Inactive**. Update the journal, refresh automatic loading, restart NX and regenerate the path. [Guide](docs/en/spiral-pocket.md#latest-release).

## 2026-12-20 — NX_Spiral_Pocket V1.11

**SPIRAL_POCKET** now writes a constant-diameter entry as short helical arcs. For progressive roughing, create a new operation, select **Follow Periphery** and enable **Island Cleanup**. XY pitch increases towards the **Stepover** limit. For a pre-existing circular opening, use **Blank Boundaries → Outside**, **Outward** and **Open Area → Arc**. [Guide](docs/en/spiral-pocket.md#latest-release).

## 2026-12-20 — NX_Spiral_Pocket V1.10

Choose **Outward** or **Inward** under **Follow Periphery → Pattern Direction**. For **Ramp on Shape** from the center, **Minimum Ramp Length** sets the diameter of a fixed helix with a tangent arc to the spiral. From the outside, the cutter descends along the outer pass. Run the updated journal to refresh automatic loading and restart NX. [Guide](docs/en/spiral-pocket.md#latest-release).

## 2026-12-20 — Clean operation names V1.01

- Operations with the same base name share one counter in Program Order. The sequence continues across different or missing Z values, folders and intervening operations with other names.
- An existing number directly before Z on the first operation sets the starting index. Counters following COPY and INSTANCE do not. The journal preserves the exact Z text for each operation without recalculation.
- Verified numbering across depths, repeat execution and undo on a copy of a CAM template in a Designcenter 2606 batch session. [Guide](docs/en/clean-operation-names.md#latest-release).

## 2026-12-20 — Number program folders V1.06

If the XLSX register is missing, the journal offers to create it. Choose a folder once and the journal saves the path in the INI. Only O folders with direct operations receive numbers. A parent keeps its name if all operations are in subfolders. [Guide](docs/en/number-program-folders.md#latest-release).

## 2026-12-20 — PATTERN_CURVE V1.09

In **Кривые с модели** (model curves), the counts next to **Part Boundaries** and **Blank Boundaries** show how many contours the selected operation already has. They update when you switch operations so you can decide whether to replace existing contours. [Guide](docs/en/pattern-curve.md#latest-release).

## 2026-12-20 — NX_Spiral_Pocket V1.09

In NX 2606, run the journal once in **Manufacturing**, choose **Да** (Yes) and restart NX. You can then create **SPIRAL_POCKET** from **Create Operation → QM_SPIRAL** in future sessions. Run the journal again and choose **Нет** (No) to turn this off. [Guide](docs/en/spiral-pocket.md#latest-release).

## 2026-12-20 — PATTERN_CURVE V1.08

In **Кривые с модели** (model curves), **Удалить существующие кривые** replaces the selected operation’s curve contours in Part, Blank or both. It is off by default and works with or without a pattern. The model curves remain in the part. [Guide](docs/en/pattern-curve.md#latest-release).

## 2026-12-20 — NX_Spiral_Pocket V1.08

- **Ramp on Shape** now follows an inward spiral in the selected **Cut Direction**. Entry ends at the first cutting point at layer depth, with its last segment aligned to the initial cutting tangent. The calculation accounts for **Region Start Points**, walls and islands.
- In **Constant** mode, **Common Depth = 0** produces one level with **Final Floor Stock**, just like **Floor Only**. Positive values retain multiple depth passes as needed.

## 2026-12-20 — Script updater V1.24

The window opens before WebView2 finishes starting. The catalog loads in parallel and unchanged scripts are checked faster. A light blur replaces the gray overlay behind dialogs. [Guide](docs/en/updater.md#latest-release).

## 2026-12-20 — NX_Spiral_Pocket V1.07

Fixed a false rejection of **Tool Side → Inside** on a closed outer boundary. The module uses the enclosing loop and excludes inner loops without modifying boundary settings. Restart NX and load the journal to regenerate an existing V1.06 operation. Verified repeated generation on a saved operation with one circular edge and **Plane → Specify**.

## 2026-12-20 — PATTERN_CURVE V1.07

In **Кривые с модели** (model curves), choose **Без массива** to assign the original curves to Part, Blank or both without points or copies. The NX **Specify Plane** selector is back. Select a planar face or plane in the model and use **Plane Dialog** for offsets. [Guide](docs/en/pattern-curve.md#latest-release).

## 2026-12-20 — NX_Spiral_Pocket V1.06

The new **SPIRAL_POCKET** reads stepover, cut levels, feeds, stock, corner radius and entry from NX on **Generate** without a separate settings dialog. **Region Start Points** sets the entry location. After updating, restart NX, load the journal and create a new operation. Existing configured operations keep their saved parameters. [Guide](docs/en/spiral-pocket.md#latest-release).

## 2026-12-20 — NX_Spiral_Pocket V1.05

**SPIRAL_POCKET** accepts automatic and user-defined boundary planes parallel to MCS XY. **Specify Floor** sets the bottom independently. In NX keep **Follow Part** and **Floor Only**. Select **Spiral Pocket · Авто** in the spiral editor. Restart NX, run the updated journal and reuse the V1.04 operation. [Guide](docs/en/spiral-pocket.md#latest-release).

## 2026-12-20 — NX_Spiral_Pocket V1.04

Define the pocket and islands in **Part Boundaries** inside `SPIRAL_POCKET` and set the bottom using **Floor**. The first **Generate** opens spiral settings. Regeneration preserves NX system events. You can enter X and Y for the entry point. When upgrading from V1.03, restart NX and create a new operation. [Guide](docs/en/spiral-pocket.md#latest-release).

## 2026-12-19 — NX_Spiral_Pocket V1.03

Added `QM_SPIRAL → SPIRAL_POCKET`. Define the pocket in MILL_BND Part Boundaries, set entry and stepover in User Parameters and rebuild the path with Generate. Run the journal once per NX session. The DLL requires an NX Open Author license. [Guide](docs/en/spiral-pocket.md#latest-release).

## 2026-12-19 — Script updater V1.23

Changing the accent color now immediately updates the window background, table header, selected row, scrollbar, controls and dialogs, even when all scripts are up to date. [Guide](docs/en/updater.md#latest-release).

## 2026-12-19 — Script updater V1.22

Choose a script destination from the gear menu. The updater saves the path in its INI and scans the selected folder immediately. If the previous folder is unavailable, choose a new one directly in the catalog. Existing files stay in place. [Guide](docs/en/updater.md#latest-release).

## 2026-12-19 — NX_Spiral_Pocket V1.02

Fixed an InvalidCastException on startup when the geometry tree includes a group outside an MCS. The dialog now opens with or without an operation selected. If the selected operation lacks a usable MCS, choose one explicitly. [Guide](docs/en/spiral-pocket.md#latest-release).

## 2026-12-19 — NX_Spiral_Pocket V1.01

New operations use 0.001 mm each for inside and outside tolerances. The journal verifies both after writing the path. This reduces the error when a postprocessor converts arcs to line segments. Recreate existing V1 operations to apply the fix. [Guide](docs/en/spiral-pocket.md#latest-release).

## 2026-12-19 — NX_Spiral_Pocket V1

Test release for NX 2606. Select a pocket floor to calculate an Archimedean spiral, a rectangular spiral or passes around islands. Choose a helical, ramp or plunge entry and pick its location or use automatic placement. The XY preview shows the path before a locked CAM operation is created. [Guide](docs/en/spiral-pocket.md#latest-release).

## 2026-12-13 — PATTERN_CURVE V1.06

The start window now has a taller title bar with even spacing above and below the icon and close button. Both choices fit when you shrink the window.

## 2026-12-09 — PATTERN_CURVE V1.05

The NX point picker now identifies the pattern origin or the next X or Y position in its title and above the point field. Cancelling a pick silently restores the setup panel with the last confirmed coordinates and scroll position.

## 2026-12-09 — PATTERN_CURVE V1.04

The origin, X and Y buttons now acquire NX UI access before opening the point constructor. Each Part and Blank contour has a number. Drag the handle below the list to resize it. The journal remembers the list height and the size of each window.

## 2026-12-09 — PATTERN_CURVE V1.03

The launcher opens two workflows. The operation-boundaries workflow patterns the selected contours within the same CAM operation and retains their planes, Open/Closed type and ON/TANTO position. Keep the original destination or choose Part and Blank manually. The windows use the Export DXF design.

## 2026-12-09 — Script updater V1.21

The light R10 HTML window opens inside NX with WebView2. The catalog loads on launch; separate filters show updates and new scripts, with a sortable release date. Files absent from the catalog stay hidden. A click inspects a row; a checkbox or double-click marks it for application.

## 2026-12-09 — DXF export V1.20

The NX picker now tells you where to click: on a planar face for the projection, or inside the required area for a region boundary. Each surface rule has its own instructions. The main window, report and confirmation pages now meet their rounded outline without an inset strip. Dragging any edge or corner still resizes the window.

## 2026-12-09 — DXF export V1.19

By Face now hides the menu so you can click a planar solid or sheet face in the NX graphics window. The menu returns to the contour options. Cancelling a replacement keeps the previous face. Curve rules that need a face also use the native NX picker.

## 2026-12-09 — DXF export V1.18

Hold the right mouse button in the preview, point at a command and release. The command to the left is F8. You can expand the preview and resize the window from its bottom edge or corners. Tangent and connected curves have shortcuts above the model. For face and current-view projections, step 02 only offers visible edges or the outer outline.

## 2026-12-09 — DXF export V1.17

One SmartBook Neo menu displays the open NX model. Rotate it, align it with F8, select a face or individual curves, and set the DXF revision in the same window. V1.17 is available through the NX script updater. [Guide](docs/en/export-dxf.md#latest-release).

## 2026-12-09 — PATTERN_CURVE V1.02

Windows draws the complete panel at startup. Clicking an X or Y count selects the whole number. The operation list has a vector chevron. The panel hides while you pick curves, points or a plane, and checkmarks identify confirmed picks. The plane button opens the NX plane constructor directly. Part and Blank have independent ON/TANTO settings. Applying closes the setup panel and opens a matching report window with a copy button. [Details](docs/en/pattern-curve.md#latest-release).

## 2026-12-08 — PATTERN_CURVE V1.01

The first buttons are available as soon as the window opens. Pick an operation, curves, points or a plane while WebView2 starts. The operation list loads on demand. The circular close button, lavender hover states and keyboard focus match Export DXF. In the NX selection bar, pick individual, connected, tangent or feature curves. Cancelling or confirming an empty selection keeps the previous set. [Details](docs/en/pattern-curve.md#latest-release).

## 2026-12-08 — DXF export V1.16

Fixed the error after pressing **OK** in “По кривым…” when NX returned the selected edges and curves through the dialog without a separate model collector. For chains and face edges, the script uses the members returned by NX and counts each edge or curve once. An empty selection leaves you on the same step and keeps any previous set. [Details](docs/en/export-dxf.md#latest-release).

## 2026-12-08 — DXF export V1.15

“По кривым…” now opens the native NX curve-rule menu. The first screen accepts clicks while WebView2 starts; no button is selected on entry. The close button is circular. Use the Selection Bar to switch from a single curve to a chain, tangent curves, face or body edges, or a region boundary. Confirm with OK to export the unique edges and curves evaluated by NX. Tab still shows keyboard focus. The saved window size and the selected filename are preserved. [Details](docs/en/export-dxf.md#latest-release).

## 2026-12-08 — PATTERN_CURVE V1

Pattern curves from three points into Part Boundaries, Blank Boundaries or both. Use one panel to pick curves, a common origin and two independent steps. The counts include the original position. Both boundary sets can share the same copies. [Details](docs/en/pattern-curve.md#latest-release).

## 2026-12-08 — DXF export V1.14

One WebView2 window stays open across steps. It appears after the first page is ready and remembers manual resizing on this PC. Pick individual curves or edges in NX without preselecting them. The larger window fits both steps at the default size. Drag any edge or corner to resize it. The keyboard focus border is 1 px and sits flush with the button. “По кривым…” starts a multi-selection in the current view. To project normal to a face, select the face first and choose “Только выбранные кривые” in Settings. Canceling a new pick keeps the previous set. [Details](docs/en/export-dxf.md#latest-release).

## 2026-12-08 — DXF export V1.13

Fixed the “Journal syntax error” reported when starting V1.12 in Designcenter 2606. The HTML dialog no longer requires extra .NET assembly references or preview C# features. The HTML dialog passes filenames and text directly as Unicode. The journal uses the same WebView2 loader and verifies its SHA-256 with Windows. The interface, supported DXF revisions, output paths and background translation are unchanged. [Details](docs/en/export-dxf.md#latest-release).

## 2026-12-08 — DXF export V1.12

The NX export dialogs now render real HTML/CSS in WebView2. The first page gives two instructions for picking a face; the native NX prompt repeats the instruction during selection. Buttons, the revision list, filename field, overwrite confirmation and reports share the SmartBook Neo theme. Click a year or use arrows and Enter; Escape dismisses the list without changing it. Face picking remains native to NX. [Details](docs/en/export-dxf.md#latest-release).

## 2026-12-08 — DXF export V1.11

Export dialogs now have rounded SmartBook Neo frames, title bars and fields. Open DXF revision lists and text context menus have rounded corners and light lavender highlights. Geometry and background translation are unchanged. [Details](docs/en/export-dxf.md#latest-release).

## 2026-12-08 — DXF export V1.10

Only the DXF dialogs changed. Buttons are white by default, light lavender under the pointer, and return to neutral on exit. Antialiased corners keep straight sides at different Windows scale factors; a check mark shows the selected mode. DXF geometry and file revisions are unchanged. [Guide](docs/en/export-dxf.md#latest-release).

## 2026-12-08 — DXF export V1.09

A planar face can now set the projection direction for the entire model. The current view and preselected-curve export remain available. The SmartBook Neo dialogs include a copyable result or diagnostic.

Coincident projected boundaries no longer stop outline export. Loop classification no longer requires filled sheet regions: it keeps one copy of duplicate outlines, removes interior loops and keeps separate exterior ones. The native translator receives the selected DXF revision; R12 requests 2D polylines for splines. The file revision is checked after translation. [Guide](docs/en/export-dxf.md#latest-release).

## 2026-12-07 — Engraving centerlines for PLANAR_MILL V1.25

At a widened bend such as the foot of a 2, the journal measures the diagonal and base widths separately before they enter the bend. It offsets each straight inner wall by half its local stroke width. The two axis lines meet at the same angle as the walls.

On 491 previously accepted outlines, V1.24 and V1.25 produced identical curve coordinates, member order, Open/Closed types and junction gaps. The same four outlines were rejected by both versions. All 144 variants of the widened 2 gave one open chain. They used a traced outline, different widths, heights, orientations and wall sampling densities. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.25 source SHA-256 is `5919b56c687dad27a754404b67daefa3697f7ec1f9f9946f4f6c629d13b69a90`.

## 2026-12-07 — Engraving centerlines for PLANAR_MILL V1.24

The diagonal and base of a 2 now meet at a sharp vertex even when its flanks are represented by slightly bowed spline spans. On an 8 the journal reconstructs two long circular arcs from the outer wall and the two holes. The same rules apply to other outlines with these features.

If a curve still looks faceted when zoomed in, the completion report offers **Сгладить показ** (smooth display). It tightens the curve display tolerance and redraws the whole work part. The button appears when the work part is displayed and its current display tolerance can be tightened. Choose **Закрыть** (close) to keep the current preference. The line, arc and spline counts in the report describe the geometry sent to Part Boundaries.

Checks covered 96 variations of the traced 2 and 5 and 12 variations of the traced 8. Additional scenarios cover true fillets, perturbed walls, declining a display change and restoring the previous preference after a redraw failure. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.24 source SHA-256 is `abdb0077409ab13a5d092a9e695ca861a93b1824acde53dd2fa2fd5fa6480bd8`.

## 2026-12-07 — Engraving centerlines for PLANAR_MILL V1.23

The journal follows both walls along a complete open stroke or independent loop. Straight runs and circular turns become native NX lines and arcs. The same geometry rules apply to digits, letters and symbols at any rotation.

Where the walls support only part of an outline, the journal reconstructs the medial branches and looks for supported circular sections along each one. Splines follow sections of varying curvature. Free ends retain their half-width setback. Independent loops use Closed and open chains use Open.

130 scenarios outside NX cover caps, arc directions and joins, fillets, ring closure, junction clearance, an offset hole and a protruding wall. They include rotation, reflection, uneven wall sampling, millimeters and inches. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.23 source SHA-256 is `0f41ac93806f338cfaa48eade076ffc1b1c46a085119eae95b09ae8a127d5ac9`.

## 2026-12-06 — Engraving centerlines for PLANAR_MILL V1.22

Fixed a spike where the straight stem of a 6 meets a nearly circular bowl. The journal builds one **Open** boundary from a line and a tangent circular arc. The returning end stops short of the stem.

The journal finds the stem axis from the midpoints of two wall cross-sections and uses the hole center to locate tangency. It checks the entire inner wall, exposed outer arc and both stem flanks. A font outline may deviate from these walls by up to 2.5% of the full measured stroke width. The end cap has a separate shape check. A distinct protrusion, an offset hole or an extra branch calls for reconstruction from the original outline.

On a profile traced from the black walls in the screenshot and scaled to a test height of 6 mm, V1.21 produced 37 curves and a spike. V1.22 produced a line and an arc. The 74 scenarios outside NX cover three heights, rotations, reflections, millimeter and inch units, unevenly sampled walls, an offset hole and a real protrusion. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.22 source SHA-256 is `03d91baa6c70c83e7136bdfbf078a499d796b3ebc3cf81acc78d90cfcda0c448`.

## 2026-12-06 — Engraving centerlines for PLANAR_MILL V1.21

The fitted curve stays within 0.002 mm of the reconstructed polyline along its entire length. Thin sections have a tighter limit of 5% of the local stroke width. A confirmed elliptical bowl and its tangent stem form one **Open** pass.

The journal measures cross-sections between the walls. An off-center sample is corrected when both walls also support the stroke on either side of that sample. The journal then bounds the whole spline on each interval and splits it into shorter curves where needed. For the 5% limit it takes twice the smallest distance from the reference segment to the nearest wall as the local width. At broad junctions, the position of the reference line itself depends on which walls establish the continuation.

For an elliptical bowl the journal checks the inner contour, the exposed outer arc, both sides of the straight stem and the physical cap. The stem starts half its local width back from the cap. Return clearance is measured to the straight stem in the part plane. The target is 0.02 mm, with the existing 0.01, 0.005 and 0.004 mm options for tight junctions. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.21 source SHA-256 is `47db69345d36eb629bcc1b722a8d1dcf43b5aa8ab2f95a7b961606cd64bed556`.

## 2026-12-04 — Engraving centerlines for PLANAR_MILL V1.20

On a circular 6, the straight stem joins the bowl tangentially. The journal adds one **Open** Part Boundary starting at the free end of the stem. The returning arc stops short of the stem.

The journal checks the circular inner wall, the concentric exposed outer arc, both straight stem walls and the end cap. The centerline follows the middle radius. NX receives one line and one circular arc. The return clearance is the shortest distance to the straight stem. The target is 0.02 mm, with the existing 0.01, 0.005 and 0.004 mm options for a tight junction. The free stem end retains its half-local-width setback. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.20 source SHA-256 is `ae7bd698c9d01fc1594935d03f15bc166943f1a83ea69ec3ee0ed556d7f06805`.

## 2026-12-04 — Engraving centerlines for PLANAR_MILL V1.19

A rounded tip on a digit such as 2 could split one centerline into two branches and stop the setback calculation. V1.19 uses the face outline to identify branches that belong to one cap. The free end sits half the local stroke width from the cap.

On a curved stroke the terminal direction uses adjacent points of the centerline up to the nearest corner or junction. If a measured pair of walls on a short arm produced only one junction point in the straight-wall reconstruction, the journal traces the medial axis of the complete face. A straight outer wall across a T-junction carries a thin serif through to the center of its stem. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.19 source SHA-256 is `78efe5caa3110c6f94c1ca89c7aaa6de15f9a087c55ecfa069e3bea2dbc00b63`.

## 2026-12-03 — ESKD drawing formatting V1.47

- The GitHub/updater journal now contains the exact v111 font (57,764 bytes). On first application it verifies the payload and installs it for the current Windows user; it reuses identical installed copies. A clean PC does not need a GitHub account, separate TTF or personal journal. Existing drawing settings and INI files are preserved.

## 2026-12-03 — ESKD drawing formatting V1.46

- A personal journal can carry a verified v111 or compatible v110 font. It installs v111 for the current Windows user without a separate TTF; future public updates reuse it. The public source and updater still ship no font. A local packaging tool creates just the requested journal outside the checkout.

## 2026-12-03 — ESKD drawing formatting V1.45

- Stale views on dimensioned drawings no longer have to rebuild to format dimensions and the current sheet. Implicit view updates are temporarily delayed; the original setting is checked on exit. Sheet curves recognized as dimension references are excluded from loose template cleanup.
- A failed dimension edit on a protected sheet is rolled back individually. Known links are checked, including dimensions not yet visited. If the rollback cannot be verified the run stops; the result distinguishes the NX undo call from verification of the original retention states.

## 2026-12-03 — ESKD drawing formatting V1.44

- Out-of-date regular views update before line widths are written. If NX reports a current view but raises 731018 during styling, the journal rolls back that edit, updates only that view and retries once. Failed steps identify the source model and its load state when NX provides them.
- Dimensions still marked Retained keep their values, tolerances and references. They are listed separately by sheet and type. If a checked live reference is lost during the run, the journal rolls back the formatting operation.

## 2026-12-03 — ESKD drawing formatting V1.43

- Fixed the V1.42 journal compiler error on NX installations without a reference to `System.Collections.dll` and the related `>` errors on warning counts. Group names are sorted when displaying warnings. Counts, tags, full details, message order, drawing formatting and INI handling are unchanged.

## 2026-12-03 — ESKD drawing formatting V1.42

- Fixed verification of arrowheads and three-place precision on existing dimensions. Only displayed ends and applicable formats and tolerances are checked; unconfirmed values are retried against the object and read back.
- Current views are not rebuilt unnecessarily. A failed view edit is isolated; grouped warnings include actual values and can be copied in full without creating a file.

## 2026-11-24 — Curves for PLANAR V1.12

The options dialog, palette and report headings now use DirectWrite at the monitor’s pixel resolution. Small text has more distinct strokes, and secondary labels have higher contrast in both themes. Long labels use an ellipsis. The diagnostic report uses a larger monospace font and supports text selection and copying. [Guide](docs/en/planar-add-curves.md#latest-release).

Source SHA-256 for V1.12 is `28c50a902f426f5c7438c5bb6213e6aabf9ab110a9e9af456acd81efe7e1312a`.

## 2026-11-24 — Curves for PLANAR V1.11

Small labels use larger type and grayscale antialiasing. The journal paints each selection button in all states, including when it is pressed or focused, to prevent the extra Windows radio dot. The start window and palette scale to the monitor DPI. Tab, the arrow keys and Space support keyboard selection. [Guide](docs/en/planar-add-curves.md#latest-release).

Source SHA-256 for V1.11 is `c89dc93783fed90f1b617f6405bdaca74024a86d786c90fceb3de95a81e26b93`.

## 2026-11-24 — Curves for PLANAR V1.10

The header gear opens light and dark themes, a continuous colour picker and HEX input. Dragging the marker immediately updates the buttons and checkboxes. The compact ON dialog expands the two side selectors in TANTO. The milling icon has three fixed blue toolpaths. The shared style button saves a default for scripts that support it. [Guide](docs/en/planar-add-curves.md#latest-release).

Source SHA-256 for V1.10 is `19973515bc537f3920759e30d0e805a20be15bb62947617a04c3d66163bc4fc9`.

## 2026-11-24 — Curves for PLANAR V1.09

The rounded start dialog remembers confirmed settings. Select **Part Boundaries**, **Blank Boundaries**, or both. With both checked, pick the part curves first and the blank curves second. One Undo step covers both sets. [Guide](docs/en/planar-add-curves.md#latest-release).

V1.09 source SHA-256 is `34bfd81c0f8065032c0a6440fed4d2b8804e959f69b7e65472c3530ad89dbb8a`.

## 2026-11-24 — Engraving centerlines for PLANAR_MILL V1.18

An NX interrupt during startup now opens a Windows **Retry / Cancel** dialog. Retry acknowledges the interrupt and reads the work part once more. Cancel ends the journal before any CAM edit. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.18 source SHA-256 is `05355bc3f2fa5d50799292b41571b4a645be5e72a9c782f258d3d82fc41a809d`.

## 2026-11-24 — Engraving centerlines for PLANAR_MILL V1.17

The journal now reads the work part by its UF tag. If NX reports **User abort** at startup, the journal exits normally. An interruption during editing rolls back the curves, boundaries and any new operation from that run. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.17 source SHA-256 is `9470e594d7f6a105d2031025c533f29c2e61224ce62295a6e6af13bb37a3a5aa`.

## 2026-11-24 — Engraving centerlines for PLANAR_MILL V1.16

The diagonal meets the crossbar of a bevelled ‘4’ at a sharp corner. The curved serif of a ‘1’ reaches the nose before turning onto the stem. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.16 source SHA-256 is `c470268a5e5d1f111604d247e9514c98cc4d5ab06f4436954d19e76700358a03`.

## 2026-11-24 — Curves for PLANAR V1.08

The NX Plane constructor now sets the common boundary plane. Choose **At Distance** for an offset, or use a construction method such as **At Angle** or **Bisector**. [Guide](docs/en/planar-add-curves.md#latest-release).

Every new boundary uses the position and normal evaluated by NX. Cancelling the constructor or the following curve selection discards the preview.

## 2026-11-24 — Engraving centerlines for PLANAR_MILL V1.15

A new `GRAVIROVKA` receives its settings and boundaries in one edit. The journal reports the result as soon as Commit succeeds. NX controls **Coolant Type (UF 9703)**. This fixes the V1.14 rollback when NX kept the coolant setting as inherited or default. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.15 source SHA-256 is `090e802123b798471315131533cdbc89c890970cff6c7c6e0949ee6209cb0306`.

## 2026-11-24 — Engraving centerlines for PLANAR_MILL V1.14

The journal accepts one selected PLANAR_MILL or creates an operation from `mill_planar / PLANAR_MILL` after confirmation of its four CAM parents. The reference profile uses 350 mm/min, 7000 rpm and common MCS clearance. Select Floor inside the operation. If the named tool is unavailable, choose an existing tool. Mixed selections stop before editing. A failed edit rolls back the operation, curves and boundaries together. [Guide](docs/en/planar-mill-curves.md#latest-release).

V1.14 source SHA-256 is `84296d240ae6beb2fea7fc50953ebc8cf614f17d1a18f645a6ada61f86711759`.

## 2026-11-24 — Curves for PLANAR V1.07

The NX selection dialogs now start with “Выберите плоскость в модели” (Select a plane in the model) and “Выберите кривые в модели” (Select curves in the model). The action stays at the front of a narrow window. [Guide](docs/en/planar-add-curves.md#latest-release).

For the plane, click a planar face or a Datum Plane in the graphics window. The Name field can be left blank.

## 2026-11-24 — Curves for PLANAR V1.06

Pick one planar face or Datum Plane before selecting curves. All new Part Boundaries use that plane. Clear the plane checkbox to let NX choose a plane for each boundary. [Guide](docs/en/planar-add-curves.md#latest-release).

The report includes the selected plane in work-part coordinates and the number of new boundaries confirmed on it.

## 2026-11-23 — Engraving operation diagnostic V1.01

The diagnostic accepts a single PLANAR_MILL or PLANAR_PROFILE. JSON now includes custom points, plane status and usage, the owners and counts of boundaries, and UDE order. UF parameters retain their units when known, source status and available value. A failed read records the reason and the available NX error code.

Fixed `CS1069` on the restricted .NET references by sorting the unique UF indices in a list. Saving over an existing JSON now keeps its original contents in memory for restoration after a write error. Background tests cover empty and inherited values, partial reads, locked files and interrupted writes. [Guide](docs/en/engraving-operation-diagnostic.md#latest-release).

V1.01 source SHA-256 is `27edbd5b40c68ec73b3525f443966e2afa83bfc42ef5d0331cf6c51a031f03b8`.

## 2026-11-23 — Curves for PLANAR V1.05

Fixed the journal compilation error on line 425 in Designcenter 2606. The journal now counts and sorts the boundary type codes using the collections available to the NX journal compiler. [Guide](docs/en/planar-add-curves.md#latest-release).

A regression test compiles the complete journal with a restricted set of .NET assemblies. Reports continue to list each unknown type code and its count in numeric order.

## 2026-11-23 — Curves for PLANAR V1.04

Fixed a rollback after NX had saved all selected curves. When the CAM API returns boundary type code `2`, the journal now reopens the operation editor and verifies Open or Closed for each saved source curve. [Guide](docs/en/planar-add-curves.md#latest-release).

Project tests now run on a private Windows desktop with timeouts and diagnostic logs. Managed PLANAR tests record exceptions and exit after one attempt.

## 2026-11-23 — Engraving operation diagnostic V1

A separate journal reads the selected PLANAR_MILL / PLANAR_PROFILE, inheritance, groups, tool, geometry and available editor properties. Save JSON writes to a chosen location; Copy all copies the complete report. The main engraving script does not yet create operations automatically.

JSON preserves typed values and explicit unavailable-data markers. The journal never commits, creates operations or saves the PRT. Compilation for both DC 2606 runtimes, readers, JSON and failure handling were checked outside NX. Live execution is still unverified.

## 2026-11-23 — Curves for PLANAR V1.03

TANTO now has two independent pairs of checkboxes. Select Inside or Outside for closed curves and Left or Right for open curves. A mixed selection can use any of the four combinations in a single run. ON remains the default. [Guide](docs/en/planar-add-curves.md#latest-release).

## 2026-11-23 — Curves for PLANAR V1.02

Each selected curve is appended to the operation as its own Part Boundary. The journal counts saved CAM boundaries. An empty entry row in the editor no longer adds one to the expected total. Selecting 36 curves in an empty operation gives an expected total of 36. [Guide](docs/en/planar-add-curves.md#latest-release).

## 2026-11-23 — Curves for PLANAR V1.01

Fixed startup in Designcenter 2606 when its journal compiler cannot resolve `System.Drawing.Common`. The ON / TANTO selector and report now use standard Windows controls. The complete V1.01 journal compiles against .NET 10 and the installed NXOpen libraries. [Guide](docs/en/planar-add-curves.md#latest-release).

## 2026-11-23 — Curves for PLANAR V1

- Added standalone `NX_Planar_Add_Curves.cs` for existing curves in PLANAR_MILL and PLANAR_PROFILE. Each curve receives its own Part Boundary; adjacent curves are not chained.
- Choose ON / TANTO after launch; TANTO includes Inside / Left and Outside / Right. Closed curves use Closed, while other curves use Open.
- Existing assignments are skipped; new boundaries are verified after Commit. Includes one undo step, rollback on errors and a report window with Copy all.
- Checked compilation, 106 fixture assertions and windows outside NX. A live NX run remains unverified. [Guide](docs/en/planar-add-curves.md).

## 2026-11-19 — Setup sheets V2.72

Partial updates on Windows preserve the original line endings in unselected setups, including multiline notes, across repeated exports. When consolidating confirmed copies of a folder, the script accepts matching annotations with CRLF or LF line endings. [Guide](docs/en/setup-card.md#latest-release).

## 2026-11-19 — Setup sheets V2.71

- Added a × button to delete individual HTML sheets with Yes/No confirmation. Deletion supports undo, saving, renumbering and printing. Rows from a deleted operation sheet are excluded from subsequent pagination.
- Re-export identifies setups by Program Order folder and resolves unique short paths from older cards. Matching copies of the selected folder are consolidated at their saved position. Selecting a subfolder of an existing setup displays the folder to use for the update. [Guide](docs/en/setup-card.md#regenerating).

## 2026-11-16 — Mirrored CAM project trial V1.30.10

V1.30.09 passed three historical contexts without 821049, checked candidates and rolled back. After the primary failure, 4591 diagnostic checks passed (including repetitions), with 0 additional errors. Edge 461444 was traced to Blend 472016 selection; the unique map lacked Part Box 468565 and historical inputs 461533/461565. V1.30.10 derives a nonempty proper subset of original features from captured parent paths for a separate map view, after the full view/Destroy and successful audit. Incomplete paths, cycles, partial reads and integrity failures block the extra view. Retained features cannot be selected; the primary removal list/errors remain unchanged. Assignment, Validate, Commit and forced Type/status are forbidden; audit integrity and perform mandatory rollback afterwards.

Add 20 regressions: 855 focused checks outside NX, including the existing 147 using C fixtures. These do not establish DC 2606 map behavior. Version, SHA-256, README and RU/EN guides are aligned. [Result and current stage](docs/en/mirror-project.md#map-selection-v13010).

## 2026-11-16 — Mirrored CAM project trial V1.30.09

V1.30.08 stopped before the map on 821049 — Tag limit would be exceeded — during exact bounds, after a successful first local historical restoration. Outer Undo and copy closure then failed; session recovery is unconfirmed. Additional map/audit errors collected: 0. Remove only the repeated full check between verified Undo and the next historical context; retain every post-Stop/Undo check. Code 821049 stops further diagnostics/object creation while retaining owned cleanup/rollback attempts. Report the object, CSYS and bounds call number, preserve primary errors across WCS cleanup failures and distinguish an Undo API return from unverified model integrity.

Add 20 regressions: 835 focused checks outside NX, including the existing 147 using C fixtures. The cause of tag exhaustion and resolution in DC 2606 are unconfirmed; the next trial requires a new NX session with the source PRT from disk. Unknown-edge/Part Box blockers, no historical-map Commit and mandatory rollback remain. Version, SHA-256, README and RU/EN guides are aligned. [Result and current stage](docs/en/mirror-project.md#resource-failure-v13009).

## 2026-11-16 — Mirrored CAM project trial V1.30.08

The V1.30.07 report identified two map blockers: ownerless/unmatched Edge 757371 and missing Part Box collector 750348. Then 1367 independent checks passed and rollback was confirmed. Add accessible nested Section/ScCollector reference search with consumer context and a separate diagnostic ReplaceFeatureBuilder using DisplayUniqueInputsToMap=True. Sources, connectors and internal output curves remain distinct; rules/filters stay unchanged, and Dispose is restricted to confirmed transient objects. Audit integrity before/after the separate view and retain both primary failures. The additional editor cannot assign matches, Validate or Commit; rollback remains mandatory.

Add 29 regressions: 815 focused checks outside NX, including the existing 147 using C fixtures. These do not establish new-reader compatibility with DC 2606 or CAM transfer. Both blockers still require resolution from actual dependencies. V1.30.08, SHA-256, README and RU/EN guides are aligned. [Result and next run](docs/en/mirror-project.md#reference-provenance-v13008).

## 2026-11-16 — Mirrored CAM project trial V1.30.07

After a map-row failure, read the remaining accessible rows and preserve every error's stage/object, full message, NX/API code and traceback. Unknown Face/Edge inputs receive direct-consumer, final-topology and UF-owner diagnostics without automatic mapping. Dependent assignments, expansion and further filter clones require successful prerequisite checks; the unfiltered proof remains mandatory. After an error and editor destruction, continue independent history, geometry, sketch, MCS/stock/CAM and candidate checks. Losing the active copy stops diagnostics immediately; rollback is verified separately. No Commit is added.

V1.30.06 confirmed Part Box MultiComponent=True, NonFeatureMode=False and stopped at unmatched Edge 581793. Its origin and target remain unknown; new diagnostics require DC 2606 verification. Add 23 regressions: 786 focused checks outside NX, including the existing 147 using C fixtures. These do not validate Siemens binaries or CAM transfer. V1.30.07, SHA-256, README and RU/EN guides are aligned. [Result and next run](docs/en/mirror-project.md#batch-diagnostics-v13007).

## 2026-11-16 — Mirrored CAM project trial V1.30.06

V1.30.05 confirmed UF cycling, first-collector copying/unfiltered comparison, destruction and preserved original settings. It then stopped at Part Box collector modes without printing their actual values. V1.30.06 prints/preserves both bools and checks them before/after reading and across later stages. Locality is established from each exact BodyDumb object's ownership, not an option permitting broader selection. Errors/non-booleans, foreign bodies, occurrences, unknown rules and incomplete maps still stop progress. Tooling Box modes/offsets remain unchanged; no Commit is added.

Add 19 regressions: 763 focused checks outside NX in total, including the existing 147 using C fixtures. Actual Part Box options and the map remain unconfirmed in DC 2606. V1.30.06, SHA-256, README and RU/EN guides are aligned. [Result and next run](docs/en/mirror-project.md#collector-modes-v13006).

## 2026-11-16 — Mirrored CAM project trial V1.30.05

V1.30.04 confirmed SleepyEntity=True and one BodyDumb read through AskRulesAndCollectedEntities, then stopped before CopyCollector: the internal source collector was absent from Part.ScCollectors. Replace that inventory with read-only UF_OBJ_cycle_all / UF_OBJ_ask_type_and_subtype using the installed UF_smart_container_type. Check complete/bounded cycling, freshness against all preexisting tags, exactly one new internal container, destruction and no remnants after Undo. Unreadable data is never empty; original rules/filters remain untouched and no Commit is added.

Add 15 collector regressions and 10 separately compiled C-contract checks: 744 focused checks in total, including 147 using C fixtures. New cycling and CopyCollector/Destroy lifecycle remain unconfirmed in DC 2606. V1.30.05, SHA-256, README and RU/EN guides are aligned. [Result and next run](docs/en/mirror-project.md#collector-inventory-v13005).

## 2026-11-16 — Mirrored CAM project trial V1.30.04

V1.30.03 stopped at its SleepyEntity guard before calling AskRulesAndCollectedEntities. Print exact filter values/types and include them in snapshots. For base wrappers with enabled filters, CopyCollector creates a separately verified collector: preserve original settings, remove filters only from the new object, and require each BodyDumb selection to remain identical. Check fresh identity/ownership, hidden extra inputs, Destroy and no leftovers after Undo. Partial failure never authorizes destroying an unverified object. Preserve primary/cleanup errors; no replacement Commit added.

Add 25 regressions; 719 focused checks outside NX, including the existing 137 using C fixtures. These do not test Siemens DLLs; new ScCollector reads/copy/destruction in DC 2606 remain unconfirmed. Patch release V1.30.04, SHA-256, README and RU/EN guides are synchronized. [Result and next run](docs/en/mirror-project.md#filter-copy-v13004).

## 2026-11-16 — Mirrored CAM project trial V1.30.03

The DC 2606 report confirmed rule Type equals installed BodyDumb, but the GetData descriptor rejects the base SelectionIntentRule wrapper. Remove that call route; base wrappers now use the published per-rule object query AskRulesAndCollectedEntities. Validate both rule lists, a complete partition, exact bodies, repeated selection, GetData on available specialized wrappers, and absence of enabled filters. Do not bypass errors or rewrite rules/filters. Retain map, history, sketch, MCS/stock/CAM, active-copy and rollback guards; no Commit added.

694 focused checks outside NX, including the existing 137 using C fixtures; the reader suite has 29 scenarios instead of 14. The GetData fixture reproduces real base-wrapper rejection. These do not test Siemens DLLs. The Python contract comes from NX 2512 files; DC 2606 availability/semantics need verification. Patch release V1.30.03, SHA-256, README and RU/EN guides are synchronized. [Result and next run](docs/en/mirror-project.md#rule-members-v13003).

## 2026-11-16 — Setup sheets V2.70

Fix the source body appearing beside mirrored IPW: before each set of views, show existing Part Geometry bodies of the current Workpiece and hide part bodies of other Workpieces. Support shared bodies, face/edge selections and inherited parent Workpiece geometry. Preserve blank/fixture bodies outside Part Geometry and selected components. Restore original visibility after capture and on failure; restoration errors stop export.

Add 11 regressions. A PRT in a background NX 2606 session confirms actual visible bodies for both setups and restoration after normal switching and an injected error. Geometry, topology, model features, MCS, operations and the PRT file remain unchanged. Final IPW screenshots require interactive verification. Synchronize the SHA-256 manifest, README and RU/EN guides; the Zmin algorithm is unchanged.

## 2026-11-16 — Mirrored CAM project trial V1.30.02

The V1.30.01 report exposed a base SelectionIntentRule wrapper, Type=34, instead of the expected BodyDumbRule class. Require SelectionIntentRule and the installed BodyDumb enum, then try the public BodyDumbRule.GetData reader with an explicit receiver for a base wrapper. No numeric type is hardcoded and rules/pointers are not substituted. Read errors are not replaced by GetObjects or retried through alternate calls; preserve code/traceback, definition/map checks and rollback without Commit.

14 new regressions; 679 focused checks outside NX, including 137 using C fixtures. Acceptance of the base wrapper by real Python DC 2606 is still unconfirmed. Patch release V1.30.02, SHA-256 and both documentation languages are synchronized. [Result and next trial](docs/en/mirror-project.md#rule-reader-v13002).

## 2026-11-16 — Setup sheets V2.69

Fix mirrored-operation ownership: NX `Operation.GetParent(Geometry)` may return the source MCS. Build one actual Geometry membership index through `GetMembers()` and use it for setup names, operation-table MCS, Workpiece/blank geometry and separate view/IPW operation lists. Preserve Program Order and distinguish identically named MCS objects. Missing nodes, cycles and ambiguous membership stop ownership resolution with an explanation.

Add 9 regressions; all 166 setup-sheet checks pass. A PRT read in a background NX 2606 session confirms separate MCS, origins/axes, Workpiece, blank dimensions and operation lists for both setups; the source file remains unchanged. Final IPW and screenshots still require an interactive check. The Zmin algorithm was not updated. Synchronize the SHA-256 manifest, README and RU/EN guides.

## 2026-11-16 — Mirrored CAM project trial V1.30.01

V1.30 confirmed separate BREP extraction/reflection and matching of 118 faces / 298 edges, then stopped at a retained EXTRACT_BODY ScCollector. Add a checked unique-parent map through DisplayUniqueInputsToMap. Read BodyDumb definitions and collector membership before UpdateMap; expansion must not lose/add parents, change types/directions or conceal unreadable data. Original rules are not rewritten and replacement Commit is never called; definition checks continue after Destroy and local Undo.

30 new regressions; 665 focused checks outside NX, including 137 using C fixtures. The actual collector rule and new map remain unconfirmed in DC 2606. The updater sees patch release V1.30.01; SHA-256 and both documentation languages are synchronized. [Result and next trial](docs/en/mirror-project.md#collector-map-v13001).

## 2026-11-16 — Mirrored CAM project trial V1.30

The V1.29 report confirms two standalone reflected Arcs, native readback with deviation 0.0, local/outer Undo and successful source checks. V1.30 extends this branch with an independent reflected BREP and explicit final/historical-support map in ReplaceFeatureBuilder. Require complete available rows, exact targets, Curve type and unchanged historical-reference direction, resolved status, both selections and Validate. Recheck candidate curves/body after map preparation and builder destruction.

Do not call replacement Commit or rebind original history, sketches or CAM. The owned mark undoes all candidates, then verifies original membership/positions/references/MCS/stock/CAM before outer rollback. Preserve errors, codes, tracebacks and other-part protection. Add 34 regressions; all 635 focused checks outside NX pass, including 137 using C fixtures. The real map and actual replacement in DC 2606 remain unconfirmed. Synchronize version, SHA-256 and both documentation languages. [Result and limits](docs/en/mirror-project.md#historical-map-v130).

## 2026-11-16 — Mirrored CAM project trial V1.29

The V1.28 report establishes two historical Arc definitions with radii near 0.5 mm across three contexts, in-memory reflection checks and all restoration/source checks. After context cleanup, V1.29 creates one standalone Curve per unique edge, reads it back through UF_EVAL and compares its complete available definition and sample points. Line/Arc/Ellipse use CurveCollection; Spline uses UF_CURVE_create_spline with explicit parameter normalization and rejection of automatic fixes.

New curves are not assigned to sketches or CAM; a Curve is not declared an Edge replacement. An owned visible mark, local Undo with collection/history/MCS/stock/CAM restoration checks and outer rollback are mandatory. Preserve errors, codes and tracebacks; source/file rules are unchanged.

Add 39 checks; all 601 focused checks outside NX pass, including 137 using C fixtures. DC 2606 creation remains untested. Synchronize version, catalog SHA-256 and documentation. [Result, next run and SDK methods](docs/en/mirror-project.md#native-curves-v129).

## 2026-11-16 — Mirrored CAM project trial V1.28

The V1.27.02 report confirms two historical-edge reads across three contexts, local restoration and outer rollback with successful source checks. The next experiment reads Line/Arc/Ellipse/Spline definitions through UF_EVAL_initialize_2 and checks reflection in memory. Validate parameters, sample evaluations, endpoints, weights/knots and repeated reads of one tag; no approximating fallback, geometry creation or reference replacement. Preserve model/MCS/stock/CAM checks and mandatory rollback.

Add 44 checks; all 562 focused tests outside NX pass, including 122 using C fixtures. New C calls remain untested in DC 2606. Synchronize source, catalog version, SHA-256 and documentation. [Result and limits](docs/en/mirror-project.md#curve-definitions-v128).

## 2026-11-16 — Mirrored CAM project trial V1.27.02

Fix confirmed error 690037: supply Session.MarkVisibility.Visible instead of Invisible to StartEditWithRollbackManager. Each context owns its mark; the outer copy mark is not reused. Preserve manager cleanup order, local Undo with restoration checks before mark deletion, rejection after incomplete restoration and mandatory outer rollback. Include the mark kind in diagnostics.

The fixture now reproduces NX rejection of invisible marks. Add four regressions; all 518 focused checks outside NX pass, including 97 using C fixtures. The V1.27.01 report establishes the initial MCS check, first Start rejection, verified local return, outer Undo and successful source checks; historical-edge access and successful manager operation remain unconfirmed. Align the version, SHA-256 and documentation. [Details](docs/en/mirror-project.md#visible-undo-v12702).

## 2026-11-16 — Mirrored CAM project trial V1.27.01

Fix premature comparison of unchanged Three Planes supports with reflected positions. For X = −79, V1.27 expected x = −158 from an original support near x = 0 and stopped before StartEditWithRollbackManager. Candidate preparation and history-context restoration now require original supports; post-replacement validation still requires reflected supports. Preserve exact ordered face selections, Plane methods, CSYS graphs/origins/axes, live-object checks and rollback. Attribute failures to the actual CSYS/axis/support rather than the previous frame.

Add 15 regressions; all 514 focused checks outside NX pass, including 97 using C fixtures. New tests reproduce the error against published V1.27 and verify rejection of damage before/after Stop and Undo. The real report establishes preliminary state reads, internal Datum CSYS and three external sketches, outer Undo and successful source checks; historical-manager operation and reflection remain untested. Update the revision, SHA-256 and both documentation languages. [Details](docs/en/mirror-project.md#mcs-phase-v12701).

## 2026-11-16 — Mirrored CAM project trial V1.27

After V1.26.02 stopped on two intermediate edges, add a separate EditWithRollbackManager access check. External direct consumers open with their own Undo marks; read exact tags, owners, current topology, ABS bounds and edge endpoints. Internal features are not edited separately, but their references remain checked. After Stop/Destroy and local Undo, verify the current feature, history/expression state, selected objects, sketches, CAM, MCS and stock. Failed restoration blocks the next context; loss of Work/Display prevents Undo in another part.

Even successful access ends with outer copy rollback. Complete curves/surfaces, sketch constraints and reflected correspondence are not yet built; body replacement, MCS/stock transfer and toolpath deletion do not follow this branch. Preserve existing guards, file behavior and no automatic saving. Align V1.27, SHA-256 and documentation so the updater detects the new revision.

All 499 focused checks outside NX pass, including 97 using C fixtures; add 35 regressions for reading, transitions, restoration and failure paths. These do not test Siemens DLLs, SDK 2606 or the real PRT. The next check is a user V1.27 run and complete report; successful CAM mirroring remains unconfirmed. [Experiment and SDK checklist](docs/en/mirror-project.md#historical-probe-v127).

## 2026-11-16 — V1.26.02 report analysis; journal unchanged

Confirm two inaccessible Edge supports with six links from three Datum CSYS and three sketches. They are absent from final topology; after UF_MODL_ask_edge_body the owner tag remains zero without a nonzero UF error. Do not attribute the preceding GetBody 630003 code to this failure. Both R1 arcs belong to SKETCH_000 and read as Tool Position On; they remain untested after reflection because candidate creation was never reached. The report records Undo and successful source checks.

Add a regression with this dependency shape and null-owner C responses: 464 focused checks outside NX, including 92 using C fixtures. This verifies rejection, not successful transfer in NX. Further work requires an exact intermediate-support map; final-body mapping is insufficient. Keep the journal, V1.26.02 and catalog SHA-256 unchanged; another run on the same PRT is not currently needed. [Analysis and research APIs](docs/en/mirror-project.md#result-v12602).

## 2026-11-16 — Mirrored CAM project trial V1.26.02

Repair geometric-reference ownership reading after GetBody error 630003: exact tags/types from all bodies' captured final topology replace the redundant owner call. Other objects use preflighted UF_MODL_ask_face_body/ask_edge_body exports. Errors, null outputs, unknown bodies and intermediate supports without candidate correspondence stop the trial before candidate creation. List every affected consumer and role together; retain the primary UF error, code and traceback. Correct the stale stage that incorrectly named CAM_MAIN.

Add 16 regressions; all 463 focused checks outside NX pass, including 91 using C fixtures. The V1.26.01 report confirmed nonempty UF references and four sketch memberships but never reached body creation/replacement. This does not promise suppressed-geometry access or intermediate-support reconstruction in DC 2606. Preserve exact selections, history, MCS/stock, boundaries and mandatory rollback; a complete mirrored CAM project remains unconfirmed. Align the suffixed version, SHA-256 and bilingual documentation. [Details and SDK checklist](docs/en/mirror-project.md#reference-ownership-v12602).

## 2026-11-15 — Mirrored CAM project trial V1.26.01

Fix the observed AttributeError before candidate creation: read references using `UF_MODL_ask_references_of_features`, with separate tag/string-array ownership and raw-name identity. The other UF prototype calls also use their C contracts; check all exports before changing bodies. Parameter removal takes a verified single-candidate linked list. Missing outputs, invalid counts, partial errors and cleanup failures remain errors; no geometry/history guard is disabled.

All 447 focused checks outside NX pass, including 86 using compiled C fixtures. The V1.26 NX report confirms initial On reads for the four R1 boundaries, rollback and source checks, but never reached extraction/replacement. Real 2606 C exports and history preservation remain unconfirmed. Source, suffixed catalog version/checksum and bilingual documentation are aligned. [Details](docs/en/mirror-project.md#uf-api-v12601).

## 2026-11-15 — Mirrored CAM project trial V1.26

Add a one-body replacement experiment for retained model dependencies: read exact references and sketch membership, create an independent body, require a complete unique face/edge map, reflect only the candidate and try explicit ReplaceFeatureBuilder mapping. Missing intermediate references, changed geometry tags, sketch definitions, MCS selections, stock settings or new warnings cause rejection. Success and failure both use the existing copy-only rollback; no MCS/stock transfer or toolpath deletion follows this branch.

Preserve boundary/member application data independently, including the groove-centerline member's Tool Position On separately from Tool Side Outside. Fail on unreadable flags, active values and API errors. Add 32 regressions; all 427 focused checks pass, including 67 using compiled C fixtures. These are not NX/SDK 2606 compatibility checks. Full sketch constraints, complete CAM transfer and real-PRT success remain unconfirmed. Update source, catalog checksum and bilingual documentation coherently; V1.26 is detected as newer than V1.25.02. [Prototype and SDK checklist](docs/en/mirror-project.md#replacement-probe-v126).

## 2026-11-15 — V1.25.02 report analysis; journal unchanged

The user run confirms the same eight damaged retained features after the common transformation of three bodies and 23 points. All those points returned no modeling parents; both sketch arcs were excluded. V1.25.02 target-selection changes did not resolve the failure. Record the evidence limits: no individual culprit has been isolated, final CAM boundaries were not checked, and a successful empty UF result does not verify the nonempty-array branch in DC 2606.

Add a regression using these target categories/counts; all 395 focused checks outside NX pass, including the previous 61 using C fixtures. Preserve rejection before MCS/stock transfer and toolpath deletion. Journal source, V1.25.02 and catalog SHA-256 are unchanged. Dependency-history transfer has no ready fix; rerunning the same revision is unnecessary. [Details](docs/en/mirror-project.md#v125-result-in-nx).

## 2026-11-15 — Mirrored CAM project trial V1.25.02

Query modeling parents with `UF_MODL_ask_entity_parents` before separately transforming curves/points outside sketches and UF Smart Objects. Exclude dependent geometry from direct targets while retaining position, parent and CAM-reference checks. Selected Smart curves/points also require position verification. Report exact input tags and classes for the common transform. Read errors never mean no parents; authorized history changes are not expanded.

All 394 focused checks outside NX pass, including 61 using test C libraries; 23 scenarios were added. The repeated V1.25.01 report shows the same eight damaged retained features. This release fixes a target-selection gap; resolution of that damage on the user PRT remains unconfirmed. SDK 2606 is unavailable; methods requiring verification and test limits are listed in the [guide](docs/en/mirror-project.md#modeling-parents-of-curves-and-points--v12502). Journal, catalog version and SHA-256 agree; the updater remains V1.20.

## 2026-11-15 — Updater V1.20: suffixed releases

Support suffixed releases such as V1.25.01. The full version drives table labels, update highlighting and downloaded-source validation. The catalog remains readable by the old updater: update the updater to V1.20 first, then restart to update the journal. SHA-256 checks, downgrade prevention and local-edit protection remain in place.

## 2026-11-15 — Mirrored CAM project trial V1.25.01

Release V1.25.01 so the updater recognizes an update from V1.25. Align the journal header and version constant, catalog and SHA-256. The mirroring algorithm is unchanged; the known sketch/projection dependency damage reported for V1.25 is not fixed. Small publications within the same main revision use .01, .02 and subsequent suffixes; the working filename remains NX_Mirror_Project.py.

## 2026-11-15 — V1.25 NX report analysis; journal unchanged

The real NX report confirms that excluding the two selected sketch arcs did not prevent retained-history damage during the common model transform. Record the eight changed features and three warned sketches, including one with no structural change. The stop occurred before MCS/stock transfer and toolpath deletion; final CAM boundary preservation was not checked. Add three failure-pattern regressions; all 371 focused checks pass, including 53 using test C libraries. Keep journal version V1.25, its source and catalog checksum unchanged. No replacement transformation or complete NX compatibility is claimed. [Evidence and remaining blocker](docs/en/mirror-project.md#v125-result-in-nx).

## 2026-11-15 — Mirrored CAM project trial V1.25

Fix reflection target selection: query curve/point sketch membership independently of UF Smart Object status. Exclude sketch geometry from separate transformation, then verify its reflected bounds, original sketch membership and CAM references. Edges move with their bodies. Add an early stop for damaged retained history and checks for new NX warnings. All 368 focused checks outside NX passed, including 53 using test C libraries and 40 new scenarios. The fix remains unverified on the user PRT; safe transfer of every dependent sketch is not claimed.

The V1.24 report showed lost Part boundaries in four PlanarMilling operations. The user confirmed sketch-curve selections; model-edge selections remain an intended case too. History snapshots immediately after reflection showed lost sketch parents and expressions, and the NX update report warned about lost point parents and an under-constrained sketch. These are unacceptable retained-history changes. Whether excluding curves from separate transformation resolves them still requires an NX test; the effects of transforming the body and its parents remain unresolved.

Keep MCS/RCS orientation, exact selected faces, Tooling Box parameters, CAM comparisons, source checks and rollback. No automatic save or extra runtime files. This release does not expand operation families.

## 2026-11-15 — Mirrored CAM project trial V1.24

Diagnostic revision after V1.23 stopped while comparing CAM references. Replace the generic error and last-read operation label with the actual changed node, channel, field and before/after values. Keep the existing exact snapshot comparisons; add no tolerance, normalization or skipped differences. All 328 focused checks outside NX passed, including 50 using test C libraries and 21 new diagnostic scenarios. The cause of the user PRT’s CAM-data change remains unknown; a V1.24 report is needed.

The V1.23 report passed the earlier MCS “2” stop and both Three Planes rebuilds, then stopped before custom-point transfer on a general CAM-snapshot mismatch. The message lacked differences, while the stage incorrectly named the last-read operation/Drive channel. That does not establish a fault in that operation or a change specifically to custom points.

Describe channel availability/providers, reference and boundary-member positions/order, six boundary parameters and point references/active depths. Distinguish missing, unavailable and empty. The 80-record/16-changed-position limits abbreviate only text with explicit counts; exact comparisons of all data remain. Build diagnostics from memory snapshots, preserve read errors and create no extra files. MCS, geometry, history, Tooling Box, rollback and source-integrity behavior remain unchanged.

## 2026-11-15 — Mirrored CAM project trial V1.23

Add transfer for a recognized associative plane–X/Y direction–point CSYS after V1.22 stopped at MCS “2”. Retain the existing CSYS, Plane/Direction/Point objects and their selections; set orientation flags on a new Xform. Verify the candidate before replacement and the installed definition after replacement, model update and CAM reads. Keep Y′ = R(Y), Z′ = R(Z), X′ = Y′ × Z′. All 307 focused checks outside NX passed, including 50 using test C libraries; 22 new scenarios exercise the definition and protection failures. SDK 2606 compatibility and a complete NX result remain unconfirmed.

Recognition requires the exact direct-input pattern, unit numerical scale and matching original projected direction/point and axes/origin. Keep shared Plane/Direction/Point objects and selected faces/edges. Verify live supports, their graphs, plane method and direct selection; reject coplanar substitutions, incorrect candidates and late drift. Retain model-history, Tooling Box, Three Planes, custom-point, boundary, source-integrity and rollback checks.

The V1.22 report passed the earlier depth check and reached geometry reflection before stopping at MCS transfer. Final history and geometry checks did not complete; observed sketch/datum changes receive no new authorization. The report records successful Undo, source checksum and modification-flag checks. Save/reopen and toolpath regeneration remain unverified.

## 2026-11-15 — Mirrored CAM project trial V1.22

Fix V1.21's false stop: a Cut Region Start point had zero upper_depth/lower_depth, but validation also considered its unused depth field containing a value around 1e-310. This is not a rounding fix: determine field applicability from operation class and channel according to the available uf_camgeom.h contract. Planar/Cavity uses upper_depth/lower_depth for Cut Region Start and depth for Predrill Engage. Face and valid Surface Contour points use no depth fields.

Do not load unused fields as numbers or include them in settings snapshots; mark them in the report. Unknown applicability remains separately unverified and does not authorize transfer. Writes initialize a new C structure and assign only applicable fields. Active nonzero values, even around 1e-310, still stop the trial; missing or NaN/Infinity active values are errors too. Retain the Planar/Cavity plane restriction, coordinate/reference/order checks, MCS, model history, stock, source integrity and rollback.

All 285 focused checks outside NX passed, including 50 using test C libraries; add 10 field-applicability/protection scenarios. A complete V1.22 run, SDK 2606 compatibility, save/reopen and toolpath regeneration remain unverified. The V1.21 report stopped before reflection.

## 2026-11-15 — Mirrored CAM project trial V1.21

V1.20 completed initial reads of 35 operation editors, including CavityMilling, then stopped before reflection on a PlanarMilling Cut Region Start point. V1.21 reads full UF records instead of only their count: tag, ABS coordinates, upper_depth, lower_depth and depth. Referenced Points retain their selection and follow the geometry transfer; shared points transform once. Reflect numerical points by replacing the same channel's list with order and references preserved. Do not reflect coordinates twice when NX has already moved them; unexpected motion, lost references, changed depths or late movement stop the trial.

Limited admission covers PlanarMilling, CavityMilling, FaceMilling and SurfaceContour with zero depth fields only. Planar/Cavity requires a plane preserving ABS Z: even zero depth cannot be assumed inactive without documentation. Nonzero depths, nonempty lists on other classes and unverified definitions stop with recorded values. Other spatial operation parameters remain unreflected. SDK 2606 is unavailable; the implementation uses the published older uf_camgeom.h contract, not proof of 2606 compatibility.

Add record/pointer-array validation, correct memory cleanup, and verification after model updates and final CAM reads. Resolve both write functions before deleting the list; append failure reaches the existing copy Undo. Retain model-history, geometry, MCS, face-selection, stock and source-integrity checks. All 275 focused checks outside NX passed, including 43 using test C libraries; add 31 scenarios. These are API simulations. A complete V1.21 run, save/reopen and toolpath regeneration still require NX.

## 2026-11-15 — Mirrored CAM project trial V1.20

The user's V1.19 test stopped before reflection on the DELETE FACE model feature. Remove both modeling-name allowlists: initialization and history-to-BREP validation. Every Part.Features item undergoes common validation; permitted history replacement uses NXOpen.Features.BodyFeature membership, Body.GetFeatures, exclusive single-body ownership through GetBodies and a frozen expression-consumer snapshot. New modeling command names need no catalog entry. Unavailable ownership/dependency APIs stop the trial, as does an expression-inventory change before reflection.

Retain full-history replacement by one new BREP, unchanged body/face/edge identifiers and absence of external consumers of removed parameters. Features outside BodyFeature remain covered by whole-history validation; sketches, datum/MCS features, groups and protected Tooling Box features receive no deletion permission. Shared multi-body ownership and partial replacement remain rejected. Ownership errors now identify the feature and returned bodies or protection reason. Preserve geometry reflection, MCS/stock dependency order, face selections, CAM, rollback and file behavior.

All 244 focused checks outside NX passed, including 32 using a test C library. Add 16 admission/protection-failure tests, with an unknown modeling label tested separately from DELETE FACE. These API simulations do not certify every modeling command, the Python BodyFeature contract or DC 2606 compatibility. The guides now explain general admission and list methods requiring SDK verification. A complete V1.20 run, manual save/reopen and toolpath regeneration still require verification in NX.

## 2026-11-15 — Mirrored CAM project trial V1.19

Close V1.18's specialized-factory catalog bypass: check returned Builders for both CavityMilling and generic CreateBuilder. Do not hide factory exceptions by retrying with another editor. Compare operation/Builder classes and availability of seven geometry fields; losing a field fails even when Validate passes. Getter errors are not absent properties, and incomplete dir output does not prevent reading an accessible field. Report absent, null and unhandled fields separately from empty geometry. Also check collection operations absent from the Geometry traversal. Flag complete hole/FBM definitions for generic dispatch without GetFeatureGeometry as well.

Report objects, actual classes, factories, read fields and limitations. On failure, retain available NX/API codes, the original traceback and previously discovered unverified data. Check source checksum and modification flag after failure; unavailable diagnostics do not hide the original error. Retain geometry, MCS/RCS, face-selection, stock, boundary and rollback algorithms; no automatic save or extra files.

All 228 mirror checks outside NX passed, including 32 using a test C library. Add 18 editor-admission, traversal-coverage, data-loss and failure-diagnostic scenarios. The [coverage audit](docs/en/mirror-operations.md) distinguishes 21 dispatch routes/31 recognized Builders from complete settings transfer and lists methods/definitions requiring SDK 2606 verification. Do not expand the catalog without evidence; SDK 2606 compatibility, real PRT execution, saving/reopening and toolpath regeneration remain untested.

## 2026-11-15 — Mirrored CAM project trial V1.18

Expand NXOpen milling and hole-making families. Use specialized editors for known classes, otherwise OperationCollection.CreateBuilder with an explicit concrete-editor catalog. Do not automatically accept turning, WEDM, additive, inspection or user-defined motion. Check available geometry, Validate and custom points; report complete hole/FBM definitions separately as unverified. Retain the V1.17 axis convention. All 210 checks outside NX passed; actual projects still require verification and regenerated toolpaths.

## 2026-11-14 — Mirrored CAM project trial V1.17

After confirming retained face selections in V1.16, the user reported an unwanted Y reversal. Change MCS/RCS transfer: Y and Z follow the reflection, and X = Y × Z ensures a right-handed frame. This replaces the previous reflected X/Z convention with its extra Y inversion. For X=0 reflection and ABS-aligned setups, all original axis directions remain unchanged while the origin is reflected. With an oblique mirror, Y/Z follow the selected plane.

Apply the common rule to Three Planes, numerical CSYS/Xform, the root MCS and result checks. Report the rule and original/verified final ABS axes. Retain direct face selections, Plane lifetime handling and the separate boundary-plane transformation.

All 205 checks outside NX passed, including 31 with a separately compiled C library. Add four cases for the axis convention: expected upper/lower setup directions, other axis-aligned and oblique mirrors, complete Three Planes transfer followed by old-support cleanup, and rejection of the previous unwanted Y reversal. Check handedness, reflected Y/Z and double-reflection reversibility. Selection, object lifetime, stock, BREP, CAM, boundary and rollback checks remain. These emulate API behavior; V1.17 still requires an NX test and toolpath regeneration.

## 2026-11-14 — Mirrored CAM project trial V1.16

Fix `Object no longer exists` during post-update Three Planes verification: V1.15 read original Plane objects after replacing the definition even though NX had already removed an unused support. Verification and bounded orientation correction use the active CSYS planes, reacquired by identifier, and frozen original selection/placement data.

Retain strict checks of the current dependency graph, object type/ownership, method, ordered selections, placement and axes. Do not retain or read unused old Plane objects. Shared and intentionally selected intermediate supports remain checked dependencies. Report original and current support identifiers.

All 201 checks outside NX passed, including 31 with a separately compiled C library. Add 12 object-lifetime cases: old Plane removal during ReplaceParameters and update, orientation correction after removal, a stale Python wrapper, nested/shared supports, and loss of an active plane, selection, method or placement. Axis, stock, BREP, CAM and rollback checks remain. These emulate API behavior; they do not validate the NX kernel, actual dialog highlighting or toolpath generation on the user's PRT.

## 2026-11-14 — Mirrored CAM project trial V1.15

V1.14 passed automated checks and the user confirmed correct Workpiece selection, but reported missing selected faces in Three Planes. An extra Coincident → original Plane → face layer was identified. Replace that wrapper with CopyPlane of the original definition, retaining its method and direct geometry. Original Face/DatumPlane inputs still use one coincident plane with a direct reference. Intentional intermediate supports are not flattened to faces.

Before reflection, freeze each original Plane's method and ordered direct selection. Verify them during construction and orientation, after installing the definition, after model update and at final verification, independently of coordinates and the UF graph. Missing/substituted geometry or a changed method stops the trial. Verify that CopyPlane returned a separate object in the same part. The report lists directly selected X/Y/Z objects. Axis, original-support, stock, CAM and rollback checks remain.

All 189 checks outside NX passed, including 31 with a C library. Add 12 scenarios covering direct choices, definition copying and selection loss despite unchanged coordinates. Face highlighting/editing in the actual NX dialog, saving/reopening and toolpath generation on the user's PRT still need validation.

## 2026-11-14 — Mirrored CAM project trial V1.14

In the user's V1.13 run, candidate MCS axes matched expectations but its origin stayed at X = +60 instead of −60; Undo returned Internal error. Correct premature MCS transfer before protected-stock updates. Before reflection, derive an order from actual references to CSYS, bodies, faces, edges and stock features. Handle both MCS depending on stock and stock depending on CSYS. A cycle stops the trial before transformation.

Before Three Planes transfer, evaluate original linked supports in parent order. Verify each as a geometric plane against its expected reflection: normal sign may be reversed and the representation point may move within the same plane. Wrong placement stops before candidate construction and reports expected/actual data. Final support, axis, associativity, CAM and stock checks remain. Do not move supports by substituting numerical coordinates.

After Undo failure, attempt to restore the original and close without saving exclusively the copy created by this invocation, using CloseRetainUndoMarks. Verify separate identity, path, absence of components, actual closure and the original's active state. Failed closure or unavailable API leaves an explicit instruction to close the copy manually. Other parts, files and undo marks are not closed or deleted.

All 177 checks outside NX passed, including 31 with a C library. Cases cover dependency order, nested supports, the stale-origin scenario, cycles before reflection, late support drift and Undo/close failures. These emulate API behavior, not the NX kernel. A complete V1.14 run, Workpiece/operation dialogs and toolpath generation on the user's PRT remain unconfirmed.

## 2026-11-14 — Mirrored CAM project trial V1.13

V1.12 passed model-history conversion to BREP, geometry and CAM editor checks. Final MCS validation found the correct origin (-60, -25, 16) but reversed X and Z directions. Previously, immediate Three Planes rebuilding checked the dependency graph without checking the actual frame; the old report does not locate the stage where orientation changed.

Seed linked planes with the expected origin/direction and evaluate planes before Xform, then CSYS. Check the candidate through UF before ReplaceParameters and recheck the installed CSYS. If axes differ, consider at most eight Flip combinations of the same three planes without changing support references or their order. Verify geometric coincidence and retained source definitions; do not attempt to correct a wrong origin by flipping normals. After model update, allow a bounded correction using the same linked planes. It must survive one control update or the trial stops. Final verification after CAM reads remains in place. No numerical replacement of an associative CSYS or conversion to Dynamic is used.

All 162 checks outside NX passed, including 31 with a C library. New cases cover X/Z reversal, an oblique plane, stale Xform values before Evaluate, a wrong origin, damaged support definitions, post-update orientation drift and unstable correction failure. These emulate API behavior rather than running the NX kernel; a complete V1.13 result, actual dialogs and toolpath generation on the user's PRT remain unconfirmed. Geometry and CAM mode from V1.12 is retained.

## 2026-11-14 — Mirrored CAM project trial V1.12

V1.11 identified the cause: transformation replaced EXTRUDE and two BLEND features with one BREP and remapped Part Box parents. The user chose to preserve geometry and CAM without requiring editable model construction history in the copy. V1.12 retains the existing reflection mechanism and permits only a verified complete replacement of one model body's history with one new BREP. It does not restore Extrude/Blend: they are absent from the converted body in the copy; the original project remains unchanged.

Capture feature/body ownership and expression users before reflection. An accepted conversion must retain the body and all face/edge identifiers; source features must belong exclusively to that body, and the new BREP must have no parents or expressions. A removed parameter with users outside the replaced history stops the trial. A protected Tooling Box may only remap its parents exactly to the same body's BREP while retaining its type and expression membership. Arbitrary changes to stock, MCS, sketches and other features are not allowed. Stock settings, CAM editors/references, reflected positions, MCS definitions and rollback checks remain in place. The report states the mode and actual conversions explicitly.

All 149 checks outside NX passed, including 31 with a C library. New cases reproduce the observed conversion and reject changed body/face/edge identities, partial history removal, external parameter dependencies and changes to stock/MCS/CAM. A complete V1.12 run on the user's PRT, actual dialogs and NX toolpath generation remain unconfirmed.

## 2026-11-14 — Mirrored CAM project trial V1.11

V1.10 passed CAM settings validation but stopped at the final model-history comparison. CAM_WORKPIECE was the last read stage, not an established source of the discrepancy. Report specific added, deleted and changed features, types, parents and expression membership before/after. Freeze names and available formulas in memory before objects can be deleted; read units only for numeric expressions. Explicitly mark unavailable optional descriptions while retaining the identifier in validation.

Capture history after preparation, geometry reflection, MCS/RCS transfer, stock update, path removal/model update, boundary-plane transfer and CAM reads. Show only new differences between stages and compare the final result with the unchanged original baseline. Additional reads do not update the model; feature errors are checked at the original initial/final checkpoints. Do not automatically permit feature/parameter deletion, changed parents or replacement expressions with identical formulas. A formula change under the same identifier did not and does not itself count as parameter loss; this checks history membership, not every CAD value.

All 125 checks outside NX passed, including 31 with a C library. New cases cover locating differences, lost parameters, frozen descriptions of deleted objects, temporary changes and validation inside the full trial workflow. This is a diagnostic release: the exact cause in the user's PRT, its correction, a complete run and NX toolpath generation remain unconfirmed.

## 2026-11-14 — Mirrored CAM project trial V1.10

The V1.09 report identified the GEOMETRY root CSYS as backed by a numerical Xform and the two MCS definitions as Three Planes. Execution reached the second read and Validate of Workpiece/MCS/operation editors, then stopped at the aggregate settings comparison. The last inspected operation's name did not identify the source of the difference, and the changed field was not reported.

Snapshots now store individual named values. Freeze enum members as integer codes and names, without int(enum) or dependence on Python wrapper instances. Compare modes and flags exactly; only lengths use an absolute tolerance of 1e-8 part units, with no relative tolerance. Keep the original baseline across repeated checks. Reject nonfinite numbers. On mismatch, list all affected nodes/fields, before/after values and numerical deltas; the stage identifies the first affected node. Validation neither overwrites changed settings nor drops previously checked fields.

All 110 checks outside NX passed, including 31 with a C library. New coverage includes fresh enum wrappers, floating-point roundoff, real allowance/MCS changes, multiple affected nodes, missing fields/editors, invalid/nonfinite values and accumulated drift. The specific V1.09 discrepancy cannot be established from the old report; a complete V1.10 run and actual NX dialogs/toolpaths still require validation.

## 2026-11-14 — Engraving centerlines for PLANAR_MILL V1.13

Closed chains and dot circles now use Boundary Type = Closed in Part Boundaries; open strokes and chains with junction gaps use Open. Set the type before and after appending curves, then verify the exact type after committing the operation.

Keep the centerline geometry. Pass 492 CAM adapter contract checks and compilation against DC 2606 libraries for .NET Framework and .NET 10. Not run in NX. Recreate retained V1.01–V1.12 axes together with their boundaries when recalculating.

## 2026-11-14 — Mirrored CAM project trial V1.09

The V1.08 test recognized two protected stock features and two Three Planes CSYS definitions, but stopped while transferring a third associative CSYS. Its exact definition was absent from the old report; Workpiece editability and Three Planes transfer after reflection remain unconfirmed.

Support a CSYS with one numerical Xform that has no parametric parents, unit scale and matching initial origin/axes. Update origin and directions inside the existing Xform through UF; retain the CSYS, Xform and CAM references. Recheck coordinates, axes and the dependency graph. Do not reflect shared or already transferred Xforms twice. Reject numerical setters for parameterized Xforms even if their parent list is empty. Report CAM nodes, parameter status/provider and object types in unrecognized definitions.

All 98 checks outside NX passed, including 31 with a C library. New coverage includes a numerical root CSYS together with two Three Planes definitions, shared and inherited references, avoiding double reflection, retaining objects, rejecting unknown definitions and errors from both UF setters. V1.09 on the user's PRT and toolpath generation require validation in NX.

## 2026-11-14 — Mirrored CAM project trial V1.08

The V1.07 test retained selected faces, but bounding-geometry errors blocked Workpiece and dependent operations, and Three Planes MCS definitions changed to Dynamic. Exclude Tooling Box solids from direct transformation and update their existing parametric features. Check type, offsets, references, bounds and model-history preservation.

Retain the existing CSYS. When needed, rebuild supported Three Planes definitions on the same three supports using associative coincident planes, with reflected X/Z and a right-handed frame. Do not replace unknown associative definitions with numerical CSYS. Verify the dependency graph, inheritance and available RCS/MCS link flag. Read Workpiece/MCS/operation editor data before and after reflection; editor creation or Validate errors fail the trial. A modified test copy no longer prompts the user to save it before retesting.

Eighty-six checks passed outside NX, including 28 with a C library. V1.08 on a real PRT, actual NX dialogs and toolpath generation remain unconfirmed. Retest from a healthy original. The guide records future two-plane selection, component checkboxes and a Setup Card-style selection window; these features are not implemented yet.

## 2026-11-14 — Engraving centerlines for PLANAR_MILL V1.12

Fix reproduced short-branch failures near corners. Recheck continuing wall support after merging nearby nodes; remove artificial loops produced by corner snapping and reconnect the main stroke. Trim genuine short arms only as much as clearance requires, increasing the trim after measuring curve separation. Errors identify and highlight the failed face group.

Add 582 corner and island scenarios; additional short-branch cases increase routing checks to 602. Existing tests, 1104 variants of the previously supplied STEP model, and compilation against DC 2606 for .NET Framework and .NET 10 pass. The latest model is available only as a screenshot; its STEP/PRT geometry and a V1.12 run in NX remain untested. Recreate any V1.01–V1.11 axes.

## 2026-11-14 — Mirrored CAM project trial V1.07

Follow actual MCS/RCS parameter providers through UF. NX defaults now receive reflected bindings alongside local definitions; inherited nodes are not overwritten. Replace mandatory CSYS-tag equality with origin, axes, status and inheritance-provider checks, plus the available RCS/MCS link flag. Reject unresolved or cyclic providers. Diagnostics identify the node and expected/actual values; correct the stale boundary-reading stage in MCS failures.

Reactivate the source after successful Undo. Leave the copy active if Undo fails; report restoration failures separately. Collapse repeated copy suffixes to one. Reserve names of open parts even after their files were deleted from disk. Do not automatically delete or close older copies; the data source remains the work part at launch.

All 69 checks passed outside NX, including 25 with a C library. A complete V1.07 run and the specific reason for the V1.06 node mismatch still require validation in NX.

## 2026-11-14 — Mirrored CAM project trial V1.06

Fix passing a tuple instead of a list to `Csys.CreateMatrix` during topology capture. Apply the same correction to origin coordinates in the subsequent `Csys.CreateTempCsys` call. Pass the selected plane's matrix and origin as lists of floats without changing the stored plane data.

Two new checks reproduced the V1.05 error and passed after the fix. Check argument types for temporary coordinate system creation and subsequent MCS transfer, including an oblique plane. All 55 checks passed outside NX, including 16 with a C library. A complete V1.06 run in NX remains unconfirmed.

## 2026-11-14 — Mirrored CAM project trial V1.05

Fix `int(NXOpen.UF.ParamStatusMemberType)` when reading MCS/RCS and local spatial parameters. Read status through `UF_PARAM_ask_param_status` using its documented C type. Preserve the distinction between local and inherited coordinate systems, including root handling; invalid/unknown statuses and API errors stop the trial. The report identifies the CAM node and parameter index.

Fifty-three checks passed outside NX, including 16 with a separately compiled C library. Add status, MCS/RCS inheritance, local 3D parameter filtering and stop-before-transform error checks. A complete V1.05 run in NX remains unconfirmed.

## 2026-11-14 — Mirrored CAM project trial V1.04

Transfer user-defined boundary planes: reflect origin and X/Y, reconstruct Z to preserve a right-handed frame and material-side meaning. Check parameters and references; update a shared boundary once from its original coordinates. Temporarily align the copy's WCS with ABS and restore it on completion or failure.

Replace single-object selection with its name entry field by geometry selection: one planar face or datum plane, then OK. Explain empty or multiple selection. Forty-seven checks passed outside NX, including ten with a C library. A complete run and the V1.04 interface remain unconfirmed in NX.

## 2026-11-14 — Engraving centerlines for PLANAR_MILL V1.11

Fix unintended rounding where a straight stroke meets a curved stroke. When the outline confirms a sharp joint, reconstruct it from the supporting walls while retaining the curved portion. Genuine tangential fillets stay smooth; terminal setbacks and circles for dots are retained.

Add 168 checks for circular and noncircular joints, genuine fillet retention and terminal setbacks. Existing geometry checks and all 1104 variants of the previously supplied STEP model pass outside NX. An approximate outline reproduces the new screenshot; its STEP/PRT model was not supplied. Compile against DC 2606 SDK for .NET Framework and .NET 10; native NX execution and toolpaths remain untested. Recreate previous V1.01–V1.10 axes.

## 2026-11-14 — Mirrored CAM project trial V1.03

Replace the Python `Cambnd.AskBoundaryData` call that reported a memory access violation. Use `UF_CAMBND_ask_boundary_data` with a full-width pointer and a C structure; do not dereference application data. Boundary-plane validation and stopping on read errors are retained; the report identifies the boundary number and stage.

Thirty-nine checks passed outside NX, including six with a separate C library for layout, handles, array lifetime and Blank reads. Rollback on an access-violation exception is covered. A complete V1.03 run in NX remains unconfirmed.

## 2026-11-14 — Mirrored CAM project trial V1.02

Fix the missing Python `Modl.AskFaceData` method after picking a face. Face and exact-bound reads, geometry transformation and model update call documented UF functions in the NX library. Entry points are checked before creating a copy; error codes and rollback are retained.

Thirty-two portable checks passed, including ctypes calls without Python modelling methods. A complete V1.02 run in NX remains unverified. The single-part trial restrictions are retained.

## 2026-11-14 — Mirrored CAM project trial V1.01

Pick a planar face or datum plane directly in NX, including oblique planes. Check bounds in the selected-plane frame. On wrong-type error 1345005, query the geometry provider; explicitly record unavailable channels instead of treating them as empty. Other errors stop the trial.

Twenty-six portable checks passed. A complete successful V1.01 run in NX remains unconfirmed; numerical spatial settings are still not transformed.

## 2026-11-14 — Engraving centerlines for PLANAR_MILL V1.10

Rework junction handling from the supporting outline walls. Distinguish an outer corner bevel from a true stroke cap and extend support for tapering straight strokes. Remove short false branches on curved portions only when neighbouring boundary walls support that classification. These rules do not depend on character or font names.

Add 360 checks for bevelled corners, straight-to-arc transitions and retention of genuine short arms. V1.09 fails the new bevelled-corner regression. Existing terminal, punctuation and routing tests remain green; all 1104 variants of the previously supplied STEP model pass outside NX. Synthetic outlines represent the new engraving: its STEP/PRT model was not supplied. Compile against DC 2606 SDK for .NET Framework and .NET 10; native NX execution and toolpaths remain untested. Recreate previous V1.01–V1.09 axes.

## 2026-11-14 — Mirrored CAM project trial V1

First experiment for a saved part without components: a separate PRT copy, geometry reflection with identifier and CAM-reference checks, MCS/RCS transfer, calculated-toolpath removal and attempted rollback on failure. No automatic save or path generation. Numerical spatial parameters are not transformed; supported types and limits are listed in the guide.

Fifteen portable checks passed. NX kernel execution and Windows dialogs remain unverified.


## 2026-11-14 — Engraving centerlines for PLANAR_MILL V1.09

Free centerline ends now stop half the local stroke width before the terminal boundary. Both reconstruction engines measure the setback from the source outline, without shortening already inset ends twice. Square and near-square dots, including sheared italic shapes, become circles with a diameter equal to half their smaller width.

Add 277 geometry regressions. Existing routing checks and all 1104 face variants from the previously supplied STEP model pass outside NX. CAM tolerances and junction separation rules are unchanged. Compile against DC 2606 SDK for .NET Framework and .NET 10; native NX execution and toolpaths remain untested.

## 2026-11-13 — Engraving centerlines for PLANAR_MILL V1.08

Fix punctuation failures reporting insufficient room for a sharp connection. With uneven spline sampling, V1.07 could mistake a slightly oval dot for a branching stroke. Shape validation now uses the equal-area-circle radius, which is independent of the number of samples on individual boundary segments. D/2 circles are retained.

Add 108 sampling-density regressions. Offline STEP tests reproduce 144 V1.07 failures on three dots; V1.08 passes all 1104 variants of 23 faces. K/4 geometry, clearance rules and CAM tolerances are unchanged. Total: 586 routing scenarios. Compile against DC 2606 SDK for .NET Framework and .NET 10. Native NX execution and toolpaths remain untested.

## 2026-11-13 — Engraving centerlines for PLANAR_MILL V1.07

Straight strokes are now reconstructed directly from pairs of opposite outline walls. Validate wall coverage, connectivity, hole count and area consistency. Sharp vertices are intersections of the recovered axes, without a branch towards the outer tip. Curved portions retain medial reconstruction. Slightly oval imported punctuation becomes D/2 circles. CAM tolerance remains inherited from the operation.

The source compiles against Designcenter 2606 libraries for .NET Framework and .NET 10. Validation includes 478 routing scenarios, 122 centerline scenarios, 118 CAM adapter contract checks and 21 chain/plane checks. The 97 new scenarios cover five independent straight-stroke layouts with rotation, slant, reflection and mm/inch units, slightly oval dots, and retention of an elongated mark. The 228 existing acute-triangle and branching-stroke cases additionally require wall-based reconstruction.

Outlines were also read directly from a supplied STEP model outside NX. V1.06 reproduced the unwanted terminal branch on both triangular symbols. All 23 inscription faces passed V1.07 construction and route validation: each 4 has three-line and one-line chains, K has one-line and two-line chains, and each of three dots has a circle. The source model is not included in the repository.

**Interactive V1.07 execution and the resulting NX toolpath remain untested.** The installed NX batch launcher failed before journal execution, and window automation could not attach to the working window. Geometry tests and compilation do not validate native CAM behavior. Inspect the result and the normally generated NX toolpath before machining.

## 2026-11-13 — Engraving centerlines for PLANAR_MILL V1.06

- K: create the through-stem as one line and the diagonals as a separate sharp checkmark clear of the stem. Merge nearby junctions only with four confirmed straight guides; preserve independent adjacent junctions.
- 4: recover straight axes between slightly nonparallel walls and retain short external strokes. Prefer the longer of equally straight through-strokes and separate the other arms on both sides. Keep sharp triangle corners without a false branch towards the outer vertex.
- Protect recovered straight runs from subsequent spline fitting. Remove residual connectors after node contraction and redundant splits of a single line. Retain containment, intersection, genuine-loop and terminal-endpoint checks.
- CAM tolerances remain inherited from the operation; D/2 circles for dots are retained. Recreate previous V1.01–V1.05 axes.
- Add 192 K/4 shape checks with quantized wall coordinates, rotation, slant, reflection, smaller size and mm/inch units. V1.05 fails the new regression. Total: 381 routing scenarios, 122 centerline scenarios, 118 adapter checks and 21 chain checks. Compiles against DC 2606 SDK for .NET Framework and .NET 10. The user's STEP/PRT model and final toolpath remain unverified.

## 2026-11-13 — Engraving centerlines for PLANAR_MILL V1.05

- Remove the forced 0.001 mm tolerance. New boundaries and their members inherit operation tolerance; numeric Intol / Outtol values are neither read nor written nor checked. Remove the resulting tolerance rollback.
- Fix the false branch towards the outer vertex of an acute triangular 4. Removal requires two pairs of constant-width walls; genuine pointed arms remain intact.
- Use the angle between sides to reconstruct acute corners instead of a fixed stroke-width limit. The triangle has three straight sides, retains the stem and crossbar, and keeps junction gaps.
- Add 36 acute-4 variants checking shape, corners and absence of extra branches, plus a retained long pointed-arm case. The new regression reproduces the V1.04 defect. Total: 189 routing scenarios, 122 centerline scenarios, 118 adapter checks and 21 chain checks. Compiles against DC 2606 SDK for .NET Framework and .NET 10; the user model and final toolpath remain unverified.

## 2026-11-13 — Engraving centerlines for PLANAR_MILL V1.04

- Fix the short-stroke gap failure by leaving through-pairs untrimmed, including short connectors between nearby junctions.
- Remove collapsed connectors left by straight-axis snapping. The removal condition excludes genuine loops around holes and independent short strokes; compact duplicate points before fitting.
- Adapt the requested 0.02 mm gap within 0.004–0.02 mm when needed, without changing the 0.001 mm CAM tolerance. Retry from the original curves and report the selected gap range. Never silently omit an unresolvable branch.
- Fix false intersection detection caused by floating-point error on nearly parallel segments.
- Add 93 scenarios, including slanted 4/plus/K/P/Phi outlines reproducing V1.03 failures. Total: 152 routing scenarios, 122 centerline scenarios, 102 adapter checks and 21 chain checks. Compiles against DC 2606 SDK for .NET Framework and .NET 10; the user model and final toolpath remain unverified.

## 2026-11-13 — Engraving centerlines for PLANAR_MILL V1.03

- Separate junctions into nonintersecting chains with at least 0.02 mm clearance: two elbows for plus, a stem and diagonals for K, and gaps at loop returns in P/4/Phi.
- Merge nearby K junctions only when every external straight guide agrees on their intersection. Retain standalone rings and D/2 dot circles.
- Replace UF appends with NXOpen BoundarySetPlanarMill creation and fresh post-Commit readback. Open chains must remain Open; Closed is accepted only for actually closed source chains with unchanged curve membership.
- Set Tool Position On using the NXOpen convention already used in PlanarCHIK; retain zero stock, 0.001 mm tolerance and whole-run Undo. V1.01/V1.02 axes must be recreated.
- 59 new routing scenarios, 102 adapter checks, 122 centerline scenarios and 21 chain checks. Compiles against DC 2606 SDK for .NET Framework and .NET 10. The user model and generated NX toolpath remain unverified.

## 2026-11-13 — Engraving centerlines for PLANAR_MILL V1.02

- Separate geometric curve closure from CAM boundary type: all new engraving profiles use Open / On. Remove the previous comparison against letter closure that caused rollback.
- Preserve exact midlines between parallel sides and their sharp intersections while retaining real outline fillets.
- Explicit local 0.001 mm Intol / Outtol and zero stock on new boundaries and members; verify saved settings again after Commit.
- Match retained boundaries by member identity rather than temporary NX pointers. Previous V1.01 axes require recreation instead of being silently skipped.
- 122 geometry scenarios, 70 UF adapter checks and 21 chain checks; compilation against DC 2606 SDK for .NET Framework and .NET 10. The user model and generated toolpath still need native NX validation.

## 2026-11-13 — Engraving centerlines for PLANAR_MILL V1.01

- Select engraving bottom faces instead of existing curves; reconstruct medial curves while retaining holes and letter placement.
- Filled round dots use concentric circles of diameter D/2.
- Adjacent faces, same-unit assembly components, repeat-selection checks and a single undo transaction for curves and boundaries.
- Existing working filename retained; new boundaries use Tool Position On and Stock 0.
- .NET Framework/.NET 10 compilation and geometry scenarios checked; the user model and resulting toolpath are not yet validated.

## 2026-11-12 — Smooth GOST A text V1.01

- Fixed .NET 10 journal compilation errors mentioning `IPersist.Interface`, `IHandle<>`, `System.Private.Windows.Core` and `System.Drawing.Common`.
- Creates the dialog through the Windows Forms assembly available in NX without compile-time references to its types. No additional DLL downloads or manual library installation are required.
- Reads Windows-1251 Cyrillic when the host has not registered legacy encodings, using the runtime provider without changing NX process-wide encoding settings.
- Compiled the complete journal against DC 2606 SDKs for .NET Framework and .NET 10. Exercised real dialog inputs, accept/cancel and repeated opening in both runtimes without visible windows.

## 2026-11-12 — Smooth GOST A text V1

- Added `NX_GOST_Smooth_Text.cs` and the updater entry «Гладкий текст ГОСТ А».
- Reads an external vector GOST_A.FON locally. Does not change or redistribute the source font.
- Reconstructs rounded sections as cubic splines with matching tangent directions. Preserves straight strokes and intentional corners; removes retraced source segments within glyphs.
- Accepts one line, height in mm and rotation. Pick the origin on WCS XY; letter slant is 15 degrees from vertical. Creates ordinary curves with one undo step.
- Passed DC 2606 SDK compilation, 10 portable geometry scenarios and a local 180-glyph source-font check. Interactive NX execution remains unconfirmed.

## 2026-11-12 — Curves for PLANAR_MILL V1

- Added `NX_PlanarMill_Select_Curves.cs` and the updater entry «Кривые для PLANAR_MILL».
- Adds Text, sketch or directly selected curves to an existing operation. Skips reference geometry and repeated selections of the same object.
- Builds open and closed chains without connecting disconnected strokes. Does not add curves already assigned to the operation again.
- New boundary members use Tool Position On and stock 0. Preserves existing boundaries and machining parameters; handled errors roll back the current run.
- Checks coplanarity, work-part ownership and the new boundary contents. Nonempty inherited boundaries require switching to local boundaries first.
- Passed compilation against the installed DC 2606 SDK and 21 chain/plane scenarios. Native NX execution is not confirmed: the background process failed before running the journal.

## 2026-11-11 - Save project and archive V1

- Added `NX_Save_Project_And_Archive.py` and its updater entry. Native Save saves the work part and modified components; only the main work-part `.prt` is archived.
- One `<project name>.zip` next to the `.prt` is replaced on subsequent runs. The original path is preserved; no temporary files, INI, logs or additional copies are created.
- Checks NX save status, remaining modifications, CRC, size and SHA-256 of the archived copy. Releases handles and protects unrelated existing ZIP files.
- Keeps the old ZIP in memory for recovery from handled write failures. Replacement without a staging file is not atomic on power loss or forced termination. Archiving never writes to the original `.prt`.
- Added creation, repeated replacement, normal-write alternation, NX failure, locking, memory-exhaustion and ZIP restoration checks.
- Passed 22 dedicated tests and native Designcenter 2606 execution: journal → native Save → journal. The path and Work/Display Part were preserved, ZIP matches the latest `.prt`, and only two files remain in the project folder.

## 2026-11-09 — Setup sheets V2.68

- Operation headings wrap at word boundaries; sizing uses the longest heading word instead of the complete phrase.
- Automatic widths for all columns except Operations follow the longest value across all setup operations. Fixed minima for empty and short columns are removed.
- Operations receives remaining space; when the minimum total exceeds the sheet, the whole table scales to fit. Manual widths, their persistence and Ctrl + wheel scaling are preserved.
- Checked width calculation, hidden columns, long values on later sheets, HTML generation and saving. Browser visual verification was not performed because the environment blocks Chrome launch.

## 2026-11-08 — Clean operation names V1

- Added `NX_Clean_Operation_Names.cs` and the «Очистка названий операций» entry to the updater.
- Removes trailing COPY, INSTANCE, INSTANT, DUPLICATE and Russian equivalents; replaces old numeric suffixes with sequential duplicate counters in Program Order.
- Numeric Z suffixes retain their exact text without calculation or rounding. Duplicate counters precede Z; different Z suffixes form different names.
- Covers all work-part operations, including nested groups and instances. Includes CAM group name collision checks, stable repeat runs, one undo step and verified rollback on errors.
- Checked executable naming, traversal, collision and failure scenarios, 5000 mixed names, compilation against Designcenter 2606 libraries and updater installation. Native execution on a production part has not yet been performed.

## 2026-11-07 — Zmin V1.09

- Z in operation names is rounded to three decimal places: `CHIST_1_Z-2.5375` with a calculated Z of −2.5375 becomes `CHIST_1_Z-2.538`.
- Trailing zeros are omitted and negative zero is displayed as `Z0`. Names that collide after rounding receive a counter before Z under the existing rules.
- Only the standalone journal's Z formatting is changed. Depth calculation, Setup sheets and Postprocessing are unchanged.

## 2026-11-07 — Zmin V1.08

- Fixed a false skip of a constant-Z circular toolpath caused by a small difference between the stored endpoint radii. When the arc plane is perpendicular to the current tool axis, that difference does not affect depth.
- Constant Z is verified from the arc-axis direction, radii and endpoint levels. Tilted arcs retain analytic interior minima and radius validation; helix checks are unchanged.
- This release updates only the standalone Zmin journal. Setup sheets V2.67 and Postprocessing V1.50 retain the V1.07 calculation for now; integration of further fixes is deferred.
- Checked outside NX: reproduced the failure from the complete diagnostic export; the corrected minimum matches reference NC output. Added checks for rotated axes, tilted arcs with equal endpoint Z, tiny tilts at large radii, noncoplanar endpoints and helices. This revision has not been executed inside NX.

## 2026-11-06 — Zmin V1.07, Setup sheets V2.67 and Postprocessing V1.50

- Added `Drill,Deep` support for `SPOT_DRILLING` / `NXHOLECENTER` spot drilling, using local `DEPTH` to the tip.
- Fixed skipped through-hole drilling when local FBM and model entrances lie at different levels along the same axis. Type confirmation requires one uniquely linked model feature on the same axis with the same direction.
- The fix is shared by the standalone journal, the setup-sheet Zmin column and renaming, and postprocessing. Each `Cycle` point must still match the local entrance strictly; model depth is never substituted.
- Checked outside NX: the reported skips were reproduced from the diagnostic export; the corrected Python and compiled production C# calculations agree with reference NC depths for all three operations, to NC output precision. Synthetic tests cover different model levels, rotation, both axis-storage formats, transverse offsets, opposite axes and coaxial ambiguity. Native NX execution has not been performed. COPY cleanup and collision numbering are retained.

## 2026-11-06 — Zmin V1.06, Setup sheets V2.66 and Postprocessing V1.49

- Added cleanup of leading `COPY_` prefixes and trailing COPY / old-Z chains, including repeated copies. Names retain one current Z suffix.
- Colliding final names receive `_1`, `_2`, and so on before Z. Allocation considers occupied names across the project; reruns keep the result.
- The same rule applies to the standalone journal, setup-sheet renaming and postprocessing. Naming, selection scope, reruns and rollback were checked in Python/C# outside NX.
- Depth calculation, rotary handling and drilling support are unchanged. Operation-order numbering retains its existing conflict checks.

## 2026-11-06 — Zmin V1.05, Setup sheets V2.65 and Postprocessing V1.48

- Fixed skipped through-hole drilling when the local entrance differs from its linked model feature by a positive `TopOffset.Distance` along the axis. If no direct match exists, only that exact offset with type `Distance` is accepted; ambiguous links are rejected.
- Each `Cycle` point still matches the local entrance. Calculation uses local `DEPTH`, bottom offset and point length, without adding top offset again or substituting model depth.
- Updated the shared algorithm in the standalone journal, setup-sheet table and renaming, and postprocessing. Working filenames and selection rules are retained.
- Checked outside NX: reproduced the original skip from diagnostic data; corrected Python and C# calculations match reference NC rounding. Synthetic checks cover rotations, both axis storage modes, prior profiles, incorrect offsets and ambiguous links. Native execution inside NX was not performed.

## 2026-11-06 — Delete empty tools V1

- Added `NX_Delete_Empty_Tools.cs` and «Удаление пустых инструментов» (Delete empty tools) to the updater catalog.
- Deletes only empty tools in the current work part: no child nodes and no association with CAM operations. Tools with ungenerated operations and folders are preserved; tree selection does not limit the scope.
- Preview, explicit confirmation, one Ctrl+Z undo step, a second check before deletion, result verification and an attempt to roll back the entire run on failure. Creates no files and does not save the PRT automatically.
- Compiled against the Designcenter 2606 libraries and checked 31 scenarios using an NX API test model: deletion, cancellation, nested associations, errors and rollback. Execution on a real CAM project in NX has not yet been checked.
- Added Russian and English guides and an automated journal check.

## 2026-11-05 — PlanarCHIK V1.01

- First publication of PlanarCHIK in the updater catalog, using the stable filename `PlanarCHIK.cs` and SHA-256 verification.
- The script sets Tool Position On for every boundary member of selected PLANAR_MILL operations. Answering Yes to «Добавить припуск?» (Add stock?) enables Stock for each member and applies one entered value in work-part units; No preserves the Stock settings.
- V1.01 appears in the opening comment and a single version constant used by message titles. The native NX numeric input includes the version in its prompt. Added Russian and English guides; publication does not change script behavior.
- Checked catalog validity, matching versions and SHA-256, and installation and updating through the updater code. Execution inside NX / Designcenter was not performed here.

## 2026-10-23 — ESKD V1.41

- Fixed the NX journal `SHA256` compilation error: the system algorithm is resolved at runtime without an additional assembly reference.
- Retained SHA-256 and CRC32 checks for original and corrected external-font copies, `v110` → `v111` metadata repair and rejection of invalid data. Formatting, chamfer spacing, tolerance precision, paths and INI behavior are unchanged.
- Extended font checks with known SHA-256 values and compilation without cryptographic assembly references. Updated the updater catalog and both documentation languages. This revision was not executed in NX / Designcenter here.

## 2026-10-22 — Setup sheets V2.64

- On additional setup sheets, the Setup row is replaced by MCS and shows the full name of the coordinate system used for that sheet's views.
- This row has no setup counter. Long MCS names wrap, and the name is retained when editing the setup number, saving HTML and printing.

## 2026-10-22 — Setup sheets V2.63

- Additional MCS sheets now include X, Y and Z datum fields with the same suggestions and free-text input as the setup cover.
- XYZ values belong to each setup/MCS pair and are restored from saved HTML when the script runs again, including reordered sheets or a different MCS on the cover.
- Values for a temporarily unchecked MCS remain inside the HTML and return when it is selected again. Deliberately cleared fields stay empty.
- When updating a V2.62 card, existing XYZ values follow the MCS shown on the cover, even when the first operation's MCS was unchecked.

## 2026-10-22 — Setup sheets V2.62

- The multiple-MCS warning now includes «Выводить несколько MCS» (Output multiple MCS).
- A tree lists every selected setup with independent MCS checkboxes. Keep at least one MCS per setup; Select all and Clear all are available.
- Each checked MCS gets top, side and isometric views with paired IPW / NO IPW variants, its own axes and its full name in the image's upper-left corner.
- The first selected view set appears on the setup cover; further sets use additional sheets before operation continuations. Operations and the setup tool list remain shared.
- Additional views support IPW switching, zoom, pan, Original view, HTML saving and printing. Distinct MCS objects are separate choices, including `1` and `1S`.

## 2026-10-21 — Setup sheets V2.61

- Added Ctrl + wheel scaling for the operation table or tool list under the pointer in 5-percentage-point steps, without browser zoom. Table sliders are removed; their 60–300% range is preserved.
- Separate lists and sheets retain independent scales; both columns of the shared tool catalog keep one common scale. HTML saving, undo and Original view preserve these settings.
- The faceted-model wheel and +/− keys change scale by 5 percentage points instead of jumps dependent on wheel-delta magnitude and current scale.
- MCS-arrow, outline and model controls are retained. Regenerate the HTML to apply the new behavior.

## 2026-10-21 — ESKD V1.40 and PDF export V1.13

- ESKD repairs glyph bounds and associated metrics in the exact compatible external `v110` font, installing `v111` with a distinct family name. Outlines, advance widths, hinting and the character map are retained; the original copy is not overwritten.
- Added SHA-256 checks before and after repair, reuse of an already corrected `v111`, and lookup of both names in existing font directories. The font itself is not included in the public package.
- PDF uses `Output Text = Text` with search and copy support; the temporary V1.12 Polylines workaround is removed. Apply ESKD first, then export the PDF again to use the correction.
- Retained ESKD V1.38 formatting, INI behavior, line-weight settings and drawing restoration. Updated the catalog and both languages of the guides, configuration and home pages.
- Setup-sheet Zmin checks locate the column by its header after the column reorder; setup-sheet application code is unchanged.
- Checked syntax, the repair recipe, outline/advance preservation, the font with OpenType Sanitizer and repository checks. A corrected sample PDF opened in Acrobat without the previous error. The new journals were not executed in NX / Designcenter here.

## 2026-10-21 — Setup sheets V2.60

- Fixed saved setup checkmarks appearing unchecked on first opening: checkbox support is enabled before populating the tree and restoring selections.
- The first click clears only the clicked checkmark; other saved setups remain checked.
- Added first-display and first-click regression coverage. Preference storage, component selection and HTML sheets are unchanged.

## 2026-10-21 — Setup sheets V2.59

- Swapped the «СКС» (MCS) and Zmin columns in the operation table: Zmin follows the operation name, and MCS is the last column.
- Headers, values and widths move together. Saved visibility and width settings follow the new order when updating a sheet.

## 2026-10-21 — ESKD V1.38

- Chamfer Dimension now sets separator spacing independently: 1/7 of text height, nominally 0.5 mm at 3.5 mm. Chamfer form, angle and values are retained.
- Added 3-place tolerance precision for primary, dual and angular dimensions. Settings cover existing dimensions on drawing sheets and future dimensions in the current part; stored deviations and the trailing-zero setting are retained.
- Extended read-back verification after application. Updated the updater catalog and both documentation languages. INI handling, the font and other formatting are retained.
- Checked syntax, API properties, catalog consistency and the existing repository test suite. Execution and visual verification in NX / Designcenter remain necessary.

## 2026-10-21 — Numbering V1.05 and updater V1.19

- Numbering now includes deleted folders when restoring tree order. Confirmed unused allocations are reused only in their original project; the unused tail stays reserved with an XLSX note.
- Retained protection of foreign, cancelled and unconfirmed allocations, CAM name checks, manual renames, repeat-run stability and failure rollback.
- Missing/invalid INI and missing Excel no longer block code updates. Data migration follows the code transaction; migration errors cannot roll back the script.
- Added separate setup: connect an existing register, start new numbering with an explicit range, or defer. Empty templates require an explicit choice; existing workbooks are never overwritten.
- Added recovery instructions and the separate V1 journal for available saved PRT attributes. The updater opens the instructions without executing that journal.
- Updated the catalog and Russian/English guides; added real-XLSX, folder-deletion and native Windows setup-dialog checks.

## 2026-10-16 — Setup sheets V2.58

- Removed automatic font fitting to operation and tool table contents, including the two-space reserve. Existing sliders set the scale manually.
- Only the operation name uses a single-line ellipsis when name wrapping is off. Enabling the checkbox wraps only that name; other operation and tool columns stay on one line without wrapping or ellipses.
- The table beside the faceted model continues moving in real time, without automatic font fitting after mouse release.
- Retained Carrier and Tools groups, collapsing and printing, menu memory, D columns and Zmin calculation. Regenerate HTML to apply the new text rules.
- Updated source, updater catalog and documentation in Russian and English.

## 2026-10-16 — Setup sheets V2.57

- First-menu settings are saved separately for each Windows user in `%APPDATA%\NX_Scripts\NX_Setup_Prototype.ini`: preparation checkboxes, Description format, faceted model, coefficient and triangle limit.
- Setup-folder and per-setup component selections are stored in one `NX_Setup_Prototype.project.json` beside the PRT, separately for each user and part.
- Next saves settings and folders; Create sheet saves components. Cancel does not write unconfirmed changes in the current dialog. Menus still appear for review; As in NX uses current NX visibility.
- Retained the adjacent programmer-name INI, V2.56 features, D columns and Zmin calculation. Menu memory needs only the updated script to run; no NX restart is required.
- Updated source, updater catalog and documentation in Russian and English.

## 2026-10-16 — Setup sheets V2.56

- Removed unnecessary operation and image layout work from Carrier toggles; only the relevant tool list is updated.
- Enlarged arrows and click areas while retaining smooth 160 ms rotation, down when expanded and right when collapsed.
- Added an independent «Инструмент» (Tools) block for tools outside Carriers only. Collapsing it neither hides Carriers nor changes their states.
- Retained independent setup-list and project-catalog states, restoration after save/reopen, retention on re-export and expansion through Original view. Collapsed blocks keep their headings on screen and are omitted entirely from print.
- Regenerate HTML to get the new features. Updated source, updater catalog and documentation in Russian and English.

## 2026-10-16 — Setup sheets V2.55

- Added Carrier group collapsing through the arrow in tool lists. A collapsed group's heading stays on screen while its tools and nested groups are hidden.
- Printing omits the entire collapsed group, including its heading. HTML saves and restores the state on reopening, separately for each setup's tool list and the shared project catalog.
- The arrow rotates smoothly down when expanded and right when collapsed.
- Retained D columns, Zmin calculation, manual editing and smooth model/table movement. Updated source, updater catalog and documentation in Russian and English.

## 2026-10-15 — Setup sheets V2.54

- Added a D column for Cutcom registers to every tool list. Each tool occupies one row; used registers are deduplicated and sorted in ascending order, for example `D5 / D12`.
- The operation D column is immediately after T. It reads each operation's own parameter and is populated in every row of that tool number when two or more distinct D values are used across the CAM project. Tool changes and D = T do not affect visibility. With only one D, operation cells remain blank even if D ≠ T.
- Partial re-exports also refresh D in retained setups and the project catalog while preserving the rest of those sections' formatting. Operations require an unambiguous match; a required D cell shows `—` if its value is unavailable or matching is ambiguous.
- Includes changes from the previously delivered V2.53: while the 3D model rotates or pans, the table keeps moving and fitting the available space. Precise shared-font fitting and final layout run after mouse release; both catalog columns scale equally.
- Retained V2.52 Zmin fixes, faceted model quality, manual editing and saving. Regenerate the HTML to get the new columns and improved viewer.
- Updated source, updater catalog, README and guide in Russian and English.

## 2026-10-15 — Zmin V1.04, Setup sheets V2.52 and Postprocessing V1.47

- Extended machine-cycle support in all three scripts. `SPOT_DRILLING` / `NXHOLECENTER` spot drilling accepts `Drill` and `Drill,Csink`; depth to the tip is operation-local FBM `DEPTH`.
- Through-hole drilling now supports `SYS_CL_SHOULDER` with `IgnoreToolTip` enabled and retains `SYS_CL_TIP` with it disabled. Both use full local `DEPTH` + bottom offset + verified standard conical point length. Enabling `IgnoreToolTip` does not exclude point length from Zmin.
- A linked `STEP1HOLE` or `STEP2HOLE` feature confirms the through-hole type. The master feature's first-step `DEPTH_1` does not replace the full operation-local depth.
- Increased the base FBM coordinate matching tolerance to `0.00001` model units to allow small roundoff. Entrance-point and axis matching must still be unique; ambiguous holes are not selected by order.
- The sheet applies the correction to its Zmin column and optional renaming; postprocessing applies it to optional renaming before NC output. Rotary CL projection is retained. HTML, table formatting, layout, preparation, rollback and NC/BIN output are unchanged.
- Blind holes, unsupported depth policies, custom tracking points and pilot/compound tips remain unsupported. Incomplete data does not produce partial minima or substituted Z0. [Full limitations](docs/en/zmin.md#spot-drilling-and-drilling).
- Outside NX, new and previous diagnostic data agreed with all five reference NC Z values at NC output precision. Target NX / Designcenter checks remain necessary. Updated sources, updater catalog, README and guides in both languages.

## 2026-10-15 — Setup sheets V2.51

- Ported the standalone Zmin V1.03 machine-cycle correction to the Zmin column and optional operation renaming. A Cycle entrance point is no longer treated as the hole bottom.
- Supported spot drilling uses operation-local FBM `DEPTH` to the tip; through-hole drilling adds bottom offset and the verified length of a standard conical point. Holes are matched to path coordinates and axes independently of order.
- Unsupported cycles and incomplete data leave Zmin blank and its suffix unchanged. With renaming enabled, the skip reason is shown in the NX result. Partial minima and substituted Z0 are excluded; [supported scope](docs/en/zmin.md#spot-drilling-and-drilling) matches the standalone journal.
- Retained rotary calculation along actual Three/Five ToolAxis vectors relative to the MCS origin, including constant-axis arcs and helices. Selection scope, preparation rollback and reuse of calculated Zmin in the sheet are retained.
- Based on V2.50: a shared maximum fitting font for each table, equal font sizes in both project tool-catalog columns, complete names without ellipses and room for two spaces after the longest operation name in Auto width. Existing layouts and manual widths are retained.
- Updated source, updater catalog, README and guides in both languages. A control run of this revision inside the target NX / Designcenter environment remains necessary.

## 2026-10-15 — Postprocessing V1.46

- Ported the standalone Zmin V1.03 cycle correction to optional Zmin naming before NC output: local spot-drilling depth and through-hole drilling depth with bottom offset and standard conical point length.
- Holes are matched by position and axis. Unsupported cycles or incomplete data skip Zmin for the whole operation with a reason in the result; neither false Z0 nor a partial minimum is written to the name.
- Retained rotary calculation along actual ToolAxis vectors, selection scope, numbering, Description, preparation rollback, paths, INI and NC/BIN output. Zmin defaults are unchanged; its calculation adds no files.
- Updated source, updater catalog, README and guides in both languages. A control run of this revision inside the target NX / Designcenter environment remains necessary.

## 2026-10-14 — Zmin V1.03

- Fixed false Z0 results for supported `HoleDrilling` machine cycles: a saved Cycle entrance point is no longer treated as the hole bottom.
- Spot drilling uses operation-local FBM `DEPTH` to the tip. Through-hole drilling includes local depth, bottom offset and drill point length. Master-model depth and the old name suffix are not used as operation depth.
- Holes are matched to path coordinates and axes regardless of order. Projection uses the actual ToolAxis, including rotary orientations.
- Blind/stepped holes and unsupported cycle settings are skipped with reasons. Incomplete data preserves the operation name instead of writing a partial minimum or substituted Z0. See the [guide](docs/en/zmin.md#spot-drilling-and-drilling) for the exact supported scope.
- Checked outside NX: diagnostic-data replay agrees with final reference NC Z values at NC output precision; regressions cover different depths, rotations, invalid data and unchanged ordinary CL results. Native V1.03 execution in NX / Designcenter is not yet confirmed.
- Source, updater manifest, README and guides are updated in both languages. The cycle-depth correction is published in the standalone journal; setup-sheet V2.49 retains its earlier CL-point calculation.

## 2026-10-09 — ESKD V1.37

- Previous current-sheet borders, title/auxiliary tables and their labels are deleted before the new format is built, including hidden Siemens elements and objects from earlier runs.
- Cleanup respects sheet membership, cascading table/child deletion and the prohibition on cleanup after new formatting starts. A deletion failure rolls back this run.
- Material text now has an explicit break before GOST/OST/TU, followed by wrapping of long entries and font reduction if the block is too tall. Final checks verify that line breaks survived the sheet refresh.
- Retained table sizes, INI handling, the external font and section geometry. Updated the catalog and Russian/English documentation.
- Added executable C# algorithm checks for text placement, border areas, deletion order and failure handling. Checks without NX do not replace object/rendering verification in the target application.

## 2026-10-09 — Setup sheets V2.49

- Added an optional first-sheet faceted 3D model. With it off, NX fits the current orientation and captures a screenshot; camera and display settings are restored afterwards.
- Enabling it reveals an accuracy coefficient (0 < k ≤ 1) and combined triangle limit (default 500,000). Lower coefficients reduce detail; higher triangle limits are supported by both export and the browser.
- Exceeding the limit shows a concise instruction to reduce accuracy or increase the limit. The previous document is retained.
- Re-export switches between screenshot and mesh, including partial setup updates. Updated the updater catalog and Russian/English documentation.
- 30 portable checks and the browser mesh → screenshot → mesh scenario passed. Four native Windows checks were skipped on Linux; target NX / Designcenter execution still requires separate validation.

## 2026-10-09 — Updater V1.18 and numbering V1.04

- Numbering INI/XLSX files are installed beside the script in the selected working folder. Numbering locates its INI using the running NX journal path instead of the former fixed data directory.
- The updater migrates the old settings/history pair, preserving ranges, comments and records. Existing destination files are retained; lost history is never replaced with an empty template.
- Migration sources are checked again and guarded against writes while copying. Ordinary write failures roll back changes; old source files remain untouched.
- The catalog requires updater V1.18: update and restart it before installing the new numbering script. Missing companion files can be restored manually even when the script version is current.
- Added scenarios for installation into a folder with spaces, history migration, custom paths, repeat runs, missing/conflicting history, source changes and write rollback. Execution inside NX / Designcenter remains to be checked in the target environment.

## 2026-10-09 — ESKD V1.36

- Restored the horizontal 70 × 14 mm upper box for all supported formats and both sheet orientations; duplicate-designation text remains rotated by 180°.
- Long title-block text wraps before font reduction. Added wrapping for codes without spaces and full line-height checks while retaining the 185 × 55 mm title block.
- Cells use native Wrap followed by AutoSizeText. After the sheet refresh, the script checks fitting settings and evaluated overflow hashes. It warns if measured text cannot fit even at 2.5 mm and needs further fitting.
- Retained the public external-font workflow, INI handling, menus and section geometry. Updated the catalog and Russian/English documentation.
- Checked C# syntax, box dimensions and catalog consistency. Local full-suite run: 111 tests passed and 20 were skipped; one postprocessor test stopped because the validation environment lacks the .NET SDK. Repository checks do not replace NX execution; rendering in the target NX / Designcenter builds remains unverified.

## 2026-10-07 — English documentation

- Added an English repository overview, installation/configuration instructions and guides for all 13 scripts.
- Added English publishing instructions, release history and third-party notices, with language links to the Russian originals.
- Script source, versions, settings and updater catalog are unchanged.

## 2026-10-07 — Postprocessing V1.45

- Multiple-offset parsing inherits modal state from headers and previous blocks. Known G modes are restored only when needed; coordinates and tool/spindle/coolant commands are not invented. Moves and final modes are checked with optional-block skipping on and off.
- Added separate X and Y blocks before the first separate Z approach with G43/H, numbered O headers, and G80 with G00/G01/G02/G03 in either order. A header-only offset is inserted before every repeated section.
- Explicit post entries support `Auto`, `ISO_G28` and `ISO_G53` in the existing INI. G53 requires `WorkOffsetG53Z` matching the original retract, G49, G90/G00/G40 and one explicit G20/G21 unit mode. The script neither chooses a machine-safe height nor adds retract moves.
- Errors show post, profile, offsets, the failed condition and neighboring original NC lines. Copy error details includes the version; Close/Escape dismisses the window. A native error fallback remains if Windows Forms fails. No report/backup files were added.
- Existing paths, INI editors, selection UI, Description, Zmin, numbering, subprogram calls and BIN behavior were retained. Added numeric ISO and Windows error-window checks. Original O1261/O5555 cases were checked privately. Target NX/controller validation remains necessary.

## 2026-10-07 — Setup sheets V2.48

- Added startup checkboxes matching postprocessor V1.44: operation numbering, tool Description and Zmin naming. All reset to off. Inline Description formats are mutually exclusive and retain the choice when hidden/shown during a run.
- Numbering restarts in each selected Program Order folder, replaces old leading numbers and uses two/three digits at the 100-operation threshold. Description updates both fields for supported tools throughout the part without changing diameter or T/H/D; missing D is not invented.
- Zmin uses selection captured before the menu. Empty selection covers the project; unreliable selection never expands scope. It uses the standalone algorithm, replaces numeric suffixes and reports unsupported paths/conflicts in NX. Calculated values are reused in the sheet.
- Preparation begins after setup/component confirmation. Cancellation or failure before HTML publication restores names/descriptions. Successful export leaves one NX Undo mark; no automatic PRT save.
- Added option-combination, repeat-run, 99/100 boundary, conflict, Description, missing/invalid D, partial-write restoration and HTML-write failure checks. Real Windows dialogs test mouse/keyboard input, double-click, inline formats, repeated show/hide alignment and cancellation.
- Existing selection drawing, HTML editor, paths and INI were retained without extra service files. Target NX validation is still required.

## 2026-10-07 — Setup sheets V2.47

- Checkboxes and text in setup/component dialogs share the actual Windows row center. Tree connectors/expand icons are aligned; state sizes come from the native image list.
- Preserved hit areas, selection, scrolling, double-click, keyboard behavior, parent/descendant exclusion, initially collapsed NONE, disabled suppressed components and independent per-setup component choices.
- Added real Windows-dialog pixel/input checks with normal/enlarged fonts, themes, scrolling, Space and component previews when switching setups.
- A green Sheet saved message appears for three seconds after a confirmed manual save, overlaying the UI without shifting it. It is neither embedded in saved HTML nor printed. Autosave, cancellation, errors and unconfirmed downloads do not show it.
- Calculations, view generation, paths and INI were unchanged; no extra runtime files. Target NX validation remains necessary.

## 2026-10-07 — Postprocessing V1.44

- Replaced the separate Description-format dialog with inline radio buttons below its checkbox: diameter only by default, or diameter plus T/H/D.
- Disabling the option hides its formats and restores the Zmin/tree positions without accumulating offsets. The current format survives show/hide; a new run defaults to diameter. INI is unchanged.
- Retained V1.43 tree drawing and preparation/postprocessing algorithms. Model changes still occur only before output; no extra runtime files.
- Added real Windows Forms checks for selection, absence of a second window, repeated show/hide and scaling. The full journal was compiled as C# 7.3 against NX API models; target NX execution requires separate checking.

## 2026-10-07 — Postprocessing V1.43

- Full tree rows now draw checkboxes, labels, connectors and expansion icons around one vertical center, fixing the native-checkbox offset left by V1.42's text-only adjustment.
- Native TreeView nodes, selection handlers, hit areas, mouse/keyboard behavior, scrolling, collapsed NONE and the operations tree without checkboxes were retained. State sizes use the actual Windows image list; row bounds come from Win32.
- Added a real Windows TreeView regression test covering pixels, normal/enlarged fonts, two themes, scrolling, mouse/Space selection, BeforeCheck cancellation and expansion. It does not launch NX or change desktop DPI.
- Full C# 7.3 compilation against NX API models, Windows/Linux repository checks and 815 real-tree checks per theme passed. Postprocessing, Description, Zmin, numbering, paths and INI were unchanged; no additional runtime files.

## 2026-10-07 — Setup sheets V2.46

- Added direct percentage input for every slider. Click the number; Enter/blur applies it and Esc cancels. Integer steps and existing ranges are retained; the logarithmic model slider accepts an exact percentage without rounding it to a slider position.
- Incomplete input stays in the UI rather than autosaved HTML. Label double-click, independent controls, exact saved values and Undo are retained.
- Original view restores the current sheet's initial layout, deleted original images, sizes/scales/settings and removes added cells. The first setup sheet also restores operation placement/limit; the project sheet restores the initial model view.
- Initial state is embedded in HTML, retaining deleted original images without duplicating remaining ones. Restoration survives save/reopen. Old HTML without the lost original data needs regeneration to restore those elements.
- The reset is one Undo step. Notes, locating information, global column settings and other sheets remain. No extra files, notifications or INI changes.
- Chromium checks covered sheet/setup variations, all percentage inputs and limits, exact model scale, Undo, repeated save, deleted-cell restoration, real autosave and printing. Windows/Linux repository checks passed; target NX execution remains outstanding.

## 2026-10-07 — Postprocessing V1.42

- Tree label alignment now uses the complete row returned by Win32 TVM_GETITEMRECT instead of text-top and configured ItemHeight. Actual scaled/scrolled coordinates are respected; native checkboxes and selection are retained.
- Renamed the Description option to “Add tool parameters to description”. Enabling it opened a choice of diameter only or diameter with T/H/D. Cancel/close/dialog failure unchecked the option while keeping the first window open.
- Passed the chosen format directly into preparation, removing the repeated prompt immediately before output. Re-enabling allowed another choice. Model changes remained deferred until output; algorithms, INI, paths and shared rollback were retained.
- Checked full C# 7.3 compilation against NX API models, format-selection flows, output without another prompt, rollback and alignment at 100/150/200%. Actual NX-window visual validation remained necessary.

## 2026-10-07 — Postprocessing V1.41

- Added initially disabled Description and Zmin-name options. Description format was selected each time the option was enabled: `⌀*_T*_H*_D*` or `⌀*`, filling both description fields from actual tool parameters.
- Retained standalone-script scopes: Description for tools in the work part; Zmin for preselected operations or, only with empty selection, all project operations. Unreliable selection blocks Zmin rather than widening scope.
- Zmin uses actual Three/Five ToolAxis and analytical arc/helix minima. Only terminal numeric Z suffixes are replaced; repeated runs do not duplicate them. Conflicts/unsupported paths are included in the result.
- Preparation runs alongside numbering before output. Cancellation/failure before the first saved file restores descriptions/names; partial publication retains changes.
- Adjusted vertical tree-label alignment while retaining native interaction. Paths, INI and postprocessing code were unchanged; no extra files.
- Checked full C# 7.3 compilation against NX API models, Description, combined numbering, cancellation/errors, 160 arc/helix comparisons and 72 suffix/rounding cases against standalone Zmin. Drawing geometry was checked at 100/150/200%; live NX/window checks remained necessary.

## 2026-10-07 — Updater V1.17

- Available-version cells for newer versions of installed scripts now have green RGB 0, 205, 134 (`#00CD86`) backgrounds and black text, independent of checkbox/row selection.
- Numeric internal versions determine highlighting. Equal/older/unknown versions and new installations are not highlighted. Successful update followed by Check removes the highlight.
- Correct cells remain highlighted through sorting, scrolling and resizing. Native checkboxes, grid, paths, INI, validation and installation order were retained without new service files.
- Added version-comparison/drawing-handler checks and pixel checks on a real Windows list.

## 2026-10-07 — Setup sheets V2.45

- Original view was added to every physical sheet's toolbar: project tool catalog, setup start and operation continuation. It replaces the old model-only button without duplication.
- Reset restores that sheet's table scale to 100%, operation wrapping and manual note height. The first setup sheet also restores tool scale, MCS arrows/outline and image scale/center; the project sheet restores the model/static image view and scale.
- Text, locating information, IPW choices, cell contents/layout, global column settings and other sheets are retained. Operation pagination is recalculated.
- Reset is one Undo step. No additional files/notifications; paths and INI retained.
- Chromium checks covered multiple sheets/setups, input, reset/Undo, data preservation, save/reopen, migration from the old button, static images and printing. Windows/Linux checks passed; target NX execution remained outstanding.

## 2026-10-07 — Postprocessing V1.40

- Added leading zeros: `01_`–`99_` for output programs with at most 99 numbered operations; `001_`, `002_`, … from the first operation when there are 100 or more.
- Width is based on the full numbered set for each output program independently. Selected-operation mode counts only that set. Renumbering replaces old prefixes and recalculates width across 99/100.
- Updated the checkbox tooltip. With numbering disabled, current names remain unchanged. Order, cancellation, restoration, paths, INI and other postprocessing functions were retained.
- Checked C# 7.3 compilation against NX API models; counts 1/9/10/99/100/101/999; mixed-size programs; selected sets; repeated runs; cancelled transition to three digits; earlier error/output scenarios. This revision had not run in target NX. Manifest, README and guide updated.

## 2026-10-06 — Postprocessing V1.39

- Restyled diameter errors with a white background, red Segoe UI text, even spacing and two equal buttons. Added Continue? and removed old labels/icon.
- Green No stops; bright-red Yes continues while bypassing this check's errors for the current run. Original messages/full mismatch list remain. No is initially selected; Escape stops.
- Only this dialog class and version changed. Tool/MCS checks, NC output, paths, INI and other windows were retained without extra files.
- Checked C# 7.3 compilation with NX API models, controls/layout, choices, default state, resource disposal and previous postprocessing/INI-preservation cases. Native appearance/scaling still required NX validation. Manifest, README and guide updated.

## 2026-10-06 — Postprocessing V1.38

- Added Machine folders to destination selection: multiple local/network roots, labels and removal; supports Browse and pasted paths including Windows Copy as path quotes.
- Save updates only `[MachineRoots]` in the existing INI, retaining other sections, post paths, comments, encoding and line endings. Cancel writes nothing; removing an entry does not delete directories/programs.
- Saving refreshes/resizes machine buttons immediately and requires selecting the destination again. BIN, numbering, names, offsets and manual-folder behavior remain. Discovery still uses immediate all-digit subfolders and explicit `[Machines]` entries.
- Invalid/inaccessible new paths, no numbered subfolders, invalid labels or an INI write conflict block saving. Unchanged unavailable roots can remain with warnings. No extra service files.
- Checked C# 7.3 compilation with NX API models, UTF-8/UTF-16 settings, cancellation, multiple roots, refresh/reselection, access errors and write conflicts. Target NX/network validation remained necessary. Manifest, README and guides updated.

## 2026-10-06 — Setup sheets V2.44

- Added shared Undo history of up to 100 actions, top-bar Undo, Ctrl+Z outside text fields and a setup-level Undo action button. Text fields keep normal typing Undo.
- Undo covers text/locating data, arrow/scale parameters, column widths/visibility, operation moves, cells/images and model view. A drag or slider movement becomes one step.
- Deleted original views and pasted images are restored with grid, dimensions, scale, pan and IPW variant. History stays in memory without extra files or per-step copies of model geometry.
- Save/autosave retain open-sheet history; an undone state is saved as a new revision, including after an in-flight save. Reopening clears history.
- Chromium checks covered editor actions, image deletion/restoration, text Ctrl+Z, model, save/reopen and printing; real autosave and Windows/Linux checks passed. Target NX validation remained necessary.

## 2026-10-06 — Postprocessing V1.37

- Added an initially unchecked Number operations option. Without it, original names/prefixes remain and no extra numbering Undo mark is created. It applies to full and selected-operation output and is not stored in INI.
- When enabled, NX operation names received `1_`, `2_`, … in tree order, restarting for each output program. Old leading numbers were replaced; selected-operation mode renamed only selected operations.
- Cancellation/failure before the first saved NC file restores names. Successful/partial publication retains names and an NX Undo mark. NC transformations, output paths, offsets and BIN were unchanged.
- Added Postprocessor paths for common/per-program post selection: named entries, add/remove and TCL/DEF selection with automatic matching DEF.
- Save writes post settings to the main INI and reloads the list, retaining other settings/comments/encoding/line endings. Cancel writes nothing; removal does not delete post files. First save can create a missing INI.
- Checked C# 7.3 compilation with NX API models, both numbering states, repeat/rollback, post settings/INI and different-post output. Target NX validation remained necessary. Manifest/guides updated; stable filename retained.

## 2026-10-06 — Setup sheets V2.43

- Fixed a one-way coupling between global sliders: MCS-arrow size and outline thickness no longer change operation row/text scale. The scale handler accepts only its intended controls.
- Double-clicking a label resets only that parameter to 100%. Independent sheet/setup settings, tool scale and first-sheet image scale are retained.
- Chromium checks covered keyboard adjustment, double-click without text selection, arrow/outline geometry, saved HTML reopened without a draft and printing. Windows/Linux checks passed; target NX validation remained necessary.
- Auto-width allocation to Operation, paths, INI and autosave remain, without extra files.

## 2026-10-06 — Setup sheets V2.42

- Changed operation-table auto-width priority: Tool and other columns get their full content width; Operation receives the remaining space.
- Operation names may use ellipses or wrap when the sheet option is enabled; pagination accounts for wrapped row height.
- The priority also applies to saved tables in automatic mode. Separate tool lists, manual widths, paths, INI, notes, locating data and autosave were retained.
- Chromium checks covered full tool names/numeric values, wrapping, 60–300% scale, column hiding, absence of internal scrolling, save/reopen and printing. Target NX validation remained necessary.

## 2026-10-06 — Setup sheets V2.41

- Changed auto-width to reserve full values first, leaving remaining width for tool names with ellipses. Measurement uses the actual font, units, indentation and repeated group headings.
- Tables fit to the sheet on screen and in print when space is insufficient. Removed internal horizontal scrolling; navigation between sheets remains. Fitting repeats when scale or column visibility changes.
- Numeric values are no longer artificially shortened because of measurement error. Pagination accounts for fitting and rounded row boundaries at screen scale.
- Manual widths, restoring auto width, notes, locating data, paths, INI and autosave retained; no extra files.
- Chromium checks covered 60–300% scales, column switching, long values, save/reopen and printing. Target NX validation remained necessary.

## 2026-10-06 — Setup sheets V2.40

- Added autosave-helper fallback when NX's embedded Python has no working standalone `python.exe`. It uses the already loaded interpreter DLL/libraries in a separate standard Windows PowerShell process.
- The launcher uses in-memory Reflection.Emit, without extra PS1/EXE/DLL/log/INI/temp files, Python installation or changes to PATH, registry or execution policy.
- HTTP service, address/origin/key checks, revision protection and coordination with regeneration remain. If startup is unavailable, completed HTML still opens directly.
- Startup errors now include available helper diagnostics from memory. Added real Windows DLL-launch checks, blocked-primary-interpreter cases, long paths, repeated journal runs and save conflicts.
- Stable filename, output paths, INI, notes, locating data and editor retained. Target NX validation remained necessary.

## 2026-10-06 — Setup sheets V2.39

- Reduced staging-path nesting that caused WinError 206 for long project names. One short staging folder sits beside the PRT while remaining on the required volume for atomic replacement. Final HTML path, PRT path and INI format are unchanged.
- Python file operations, INI, regeneration and autosave use extended Unicode Windows paths. Normal/existing short capture paths are checked before NX model building/capture; excessive paths without 8.3 support stop early. No registry, drive or project-name changes.
- Moved the local helper out of NX Python threads into a separate process of already available Python. An HTTP check precedes browser opening; failure automatically opens HTML directly. No helper installation/files.
- Reading/replacing an old sheet is coordinated with autosave through memory/process channels rather than lock files. Revision checks, notes, locating data, UI and Zmin are retained.
- Added Windows long-path, compact-staging, repeated-run, automatic-opening, concurrent export/autosave and blocked-main-interpreter response checks. A control run in target NX remained necessary.

## 2026-10-06 — Setup sheets V2.38

- Aligned the Zmin column with `NX_Operation_Zmin.py` V1.02, using actual ToolAxis for both Three and Five motions. Operation names were unchanged.
- Added a local helper: browser access through `127.0.0.1` with autosave to the original HTML without first selecting a file. In this release the helper ran in NX process memory, without installation/logs/service files.
- Autosave waits for editing/dragging to pause. Identity/revision checks prevent overwriting another tab or fresh export; retry after a lost response does not create copies.
- The helper accepts writes only from its page to a registered file. Draft/download-copy remain if unavailable; direct HTML opening retains browser saving. No new HTML notifications.
- Checked portable code, Zmin trajectory models, local HTTP protocol and Chromium editor. Target NX execution still required checking.

## 2026-10-06 — Updater V1.16

- All five column headers sort rows; repeated clicks reverse direction and show an arrow. Versions sort numerically.
- Sorting retains checkboxes/selected row; another Check in the same window retains sort order.
- Double-clicking any row cell toggles selection; double-click directly on the checkbox counts once.
- Unavailable-row restrictions and selection lock during installation remain. Added sorting, selection-retention, mouse-event and real Windows-list checks.
- Manifest version/hash updated. V1.15 WinHTTP fix retained; minimum updater remains V1.13.

## 2026-10-06 — Updater V1.15

- Fixed fallback-download error `WinHttpSetOption(TLS): 12018` from V1.14 by passing `WINHTTP_OPTION_SECURE_PROTOCOLS = 84` for the session instead of unrelated option `31`.
- The WinHTTP test model now checks option validity for the handle type: old code reproduces error 12018 and the fix passes.
- Added a real Windows WinHTTP test creating native handles and configuring TLS while intercepting send before network exchange. Skipped on Linux.
- TLS 1.2, certificate/hash checks and existing INI are retained without system changes. Manifest version/hash updated; minimum remains V1.13.

## 2026-10-06 — Updater V1.14

- NX Python `CERTIFICATE_VERIFY_FAILED` triggers a Windows WinHTTP retry using system certificate-chain validation, proxy settings and TLS 1.2. Certificate verification is not disabled.
- Fallback accepts only the original repository raw HTTPS address, rejects redirects and retains size/completeness limits, cancellation and SHA-256 checks. Downloads remain in memory without extra files.
- A Windows certificate failure explains that an administrator should check trust, date and antivirus/proxy HTTPS inspection.
- Added 12 download/handle-release regression tests; 43 tests passed outside NX. The affected PC still required validation.
- Manifest version/hash updated; minimum remains V1.13. Script name and INI format retained.

## 2026-10-05 — Updater V1.13

- Renamed the updater to `NX_Update_Scripts.py` and main settings to `NX_Update_Scripts.ini`. Updated example INI, catalog, links, validators and tests.
- If the new INI is absent, the old `NX_Update_Script_Buttons.ini` is read/written without creating a second copy.
- Raised catalog minimum to V1.13. Old clients need a one-time manual filename migration; installation instructions cover INI and button-path changes.
- Added step-by-step NX button instructions. Create a button once at a stable path; updates replace contents.
- Both updater names are excluded from ordinary folder updates. GitHub self-update of the new name remains deferred until the window closes.

## 2026-10-05 — Updater V1.12

- Changed the default working folder to `C:\ProgramData\NX_SCRIPTS` and updated examples/guides.
- Existing INI paths are retained. Relocation and button-path changes remain manual.
- Updated updater/example-INI hashes and version in the manifest. Minimum remained V1.10.

## 2026-10-05 — User documentation

- README became the catalog/installation entry point, with detailed separate script guides.
- Removed internal bundle notes and private-conversation links; instructions are written for new users.
- Clarified installation, configuration, error reporting and Zmin requirements.
- Script source, versions and settings were unchanged.

## 2026-10-05 — Updater V1.11

- Fixed redraw during rapid resizing: controls move in one batch without copying stale pixels, then background, child controls and borders repaint. Drag end also triggers full redraw.
- Added sibling clipping, minimized-window handling and fallback control movement if batch layout fails.
- Added seven resize-handler checks. Minimum-version testing now models an old client independently of current source version. Total: 29 tests; NX pixel drawing remained a separate check.
- Manifest version/hash updated; minimum remained V1.10 so self-update was available.

## 2026-10-05 — Zmin V1.02

- Fixed rotated-part Z calculations: Three-format paths can carry a tilted ToolAxis, which V1.01 replaced with MCS Z. Both Three and Five now use the actual motion vector.
- The MCS origin must lie on the part's rotation axis. Ordinary three-axis results remain when tool axis aligns with MCS Z. Unavailable axes and varying-axis arcs/helices are skipped with explanations.
- Passed 25 tests outside NX; checked 8,346 saved CL points from 35 operations and replayed 17 full paths including arcs/helices. A control run of the new version inside NX remained necessary.
- Updated catalog version/hash, README and guide; stable filename retained.

## 2026-10-05 — Script guides

- Short descriptions in README/manifest now describe functionality without revision history.
- Added detailed guides for all 13 journals: features, use, settings, output and limitations.
- Clarified postprocessing modes, sheet editing, eight PDF line groups, three DXF modes, numbering file operations and assembly renaming.
- Added an NX walkthrough for updater V1.10; Windows/Linux automated checks passed.
- Source, script versions, INI and register template were unchanged.

## 2026-10-05 — Updater V1.10

- Fixed Windows CI `WinError 5` when replacing an existing script or updater INI: close the updater's own protective handle immediately before atomic replacement of that file.
- Retained pre-write hash checks, protection of other files and ordinary-error rollback. The rollback test now verifies that the first replacement really happened before simulating failure of the second.
- Raised minimum to V1.10. V1.08/V1.09 users needed a one-time manual updater replacement while keeping their INI.

## 2026-10-05 — First public GitHub bundle

Published 13 journals for CAM, setup sheets, drawings, export and file management. Working filenames are stable; versions are inside each source file.

### Updater V1.09

- GitHub uses one manifest for Check, then downloads selected sources for installation.
- Validates schema, paths, SHA-256 and internal versions; blocks downgrades.
- Retains selection UI and working paths. Folder mode is manual, without automatic fallback on errors.
- User INI and numbering history are not updated alongside scripts. Examples are created only for an absent script with absent settings.
- Writes through a checked adjacent file with atomic replacement and in-memory rollback for ordinary errors. Pending files are removed afterwards; leftovers from ended processes are removed next launch.
- Self-update follows window closure/thread completion. V1.08 required one-time manual replacement.
- Blocks a second window in the same Windows session. Does not create NX buttons/New User Commands.
- Added data-preservation tests and Linux/Windows CI; these do not replace NX/Win32-window validation.

### Setup sheets V2.37

- Notes grow vertically without shrinking the font and can be resized from the bottom; height is saved.
- `NX_Setup_Prototype.ini` supplies the programmer name; blank leaves the field empty.
- Clarified INI-read errors.
- Included toolpath Zmin relative to operation MCS.

### Minimum Z in operation names V1.01

- Incorrect Z for some rotated-part paths was discovered in V1.01 and corrected in V1.02.
- Added renaming for selected operations or all project operations with empty selection.
- Adds/replaces a terminal numeric `_Z` suffix. Four-axis calculation uses the current tool direction; the MCS origin must lie on the part's rotation axis.
- Retained path/name-conflict checks and NX Undo without separate settings/service files.

### ESKD V1.35

- Removed embedded ASCON font bytes because redistribution permission was not established.
- Loads a compatible external copy the user is permitted to use, from the script folder or supported NX/Windows locations.
- Retained size, CRC and actual-family checks. No automatic substitution of a similar font; formatting does not run without a compatible file.

### Other journals

Included postprocessing V1.35, operation renaming V1.04, numbering V1.03, tool descriptions V1.06, PDF V1.11, DXF V1.08, assembly renaming V1.05, project folder V1.01 and setup-sheet folder V1.01. Filenames were normalized and text saved as UTF-8 with LF.

Added schema-1 manifest, example INI files, an empty register, guides, third-party notices and publishing checks.

