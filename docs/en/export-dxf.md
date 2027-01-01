# DXF export

[Русский](../export-dxf.md) | **English**

Script: [NX_Export_Current_View_To_DXF.cs](../../scripts/NX_Export_Current_View_To_DXF.cs). [All scripts](../../README.en.md#scripts).

## Latest release

**V1.24 · 2027-01-02**

If you have not saved a preference, the first menu you open displays **Быстрый запуск скриптов**. The **Оставить WebView2 работать в фоне** checkbox is initially checked. Select **Продолжить** to save your choice. Clear the checkbox first to release WebView2 when the script closes. Closing the prompt with × or Esc leaves the choice unsaved and shows the prompt again on the next launch.

When enabled, WebView2 uses some RAM until NX exits. The first menu can still take time to load. The scripts start WebView2 on demand. Windows and NX startup settings stay unchanged.

To change your choice, use the sliders next to the close button in the main menu. Select **Применить** to save the change. All scripts that support fast startup share the Windows user preference `HKCU\Software\NXOpen-Scripts\WebView2\KeepAlive`.

### Previous release

**V1.22 · 2026-12-22.** Pick a planar face to export its outer boundary or all its edges, including holes. The menu shows edge counts and previews the chosen set. Curve selection leads straight to file settings. Whole-model projections are available under Current View.

Requires the **Microsoft Edge WebView2 Runtime for x64** ([Microsoft installer](https://developer.microsoft.com/microsoft-edge/webview2/)). The journal works offline. HTML and styles are embedded in C#; it creates no HTML file and opens no external browser. On first use it installs the bundled Microsoft loader in a permanent per-user directory; WebView2 maintains its own profile. Both are under `%LOCALAPPDATA%\NXOpen-Scripts\DXF`. Only the export result belongs in the project directory. If the Runtime is unavailable, NX reports the cause without starting the export.

## Use

1. Open a saved PRT with exact geometry loaded. Run the journal with **Alt+F8**.
2. Choose a geometry source in **«Источник геометрии»**. The second section adapts to that choice.
   - **By Face («По грани»).** Click a planar face in the NX graphics window. Planar sheet faces and visible assembly occurrences are supported. In **«Рёбра грани»**, compare the edge counts and choose one of the two options. Use **«Сменить грань в NX…»** to replace the face. Escape keeps the previous selection.
   - **By Curves («По кривым»).** Check the preselected objects or build a set in the preview. Click **«Принять выбор»** to go straight to file settings. Reopen the set with **«Изменить набор кривых»**.
   - **Current View («По текущему виду»).** Rotate the preview to the desired view. In **«Проекция»**, choose visible edges or the outer model outline.
3. Inspect the 2D preview. Reopen the second section to change the geometry. To change methods, click **«Сменить источник»**.
4. In **«Файл DXF»**, the PRT base name is preselected. Edit the name, choose a revision (2007 by default) and click **«Вывести DXF»**. The output is saved alongside the displayed PRT. Replacing an existing file requires confirmation.
5. Wait for background translation to finish before opening the DXF. **«Копировать всё»** copies the result or diagnostics.

## Export modes

| Source | Option | Included geometry |
| --- | --- | --- |
| By Face | Outer face boundary («Внешний контур грани») | The perimeter of the selected face. Enclosed holes and inner loops are excluded. Notches that reach the perimeter remain. |
| By Face | All face edges («Все рёбра грани») | The perimeter and every inner loop of that face, including hole and pocket openings. Edges belonging only to neighbouring faces or pocket floors are excluded. |
| By Curves | Accept selection («Принять выбор») | The selected edges and curves, including open ones. |
| Current View | All visible edges («Все видимые рёбра») | An NX drafting projection with hidden lines removed. Visible holes, steps and pockets remain. |
| Current View | Outer model outline («Внешний контур модели») | Exterior boundaries of the visible solids in projection. Separate outlines remain. Holes and enclosed loops are excluded. |

**Face geometry.** The journal reads the selected face boundaries from NX and projects along the face normal. Rotating the model in the preview keeps this direction fixed. If there are no inner loops, both options give the same result. If NX cannot identify a perimeter, choose all edges or select another face. The journal rechecks the face edges before export.

**Scale and direction.** All modes use orthographic projection at 1:1 in part units. The preview is approximate. For By Curves and Current View, the model orientation sets the projection direction. Pan and zoom do not crop or scale the DXF. The outer model outline is checked for closed loops and nesting within part tolerance.

**Model controls.** Drag to rotate, **Shift-drag** to pan and use the wheel to zoom. Hold the **right mouse button**, point at an icon and release. The left icon invokes **F8** to align with the selected planar face or the nearest standard view. The lower left icon fits the model (Home). The remaining icons control display styles. Release in the centre or outside the menu, or press Escape, to cancel. With keyboard focus on the model, Shift+F10 also opens the menu.

**Curve selection.** The toolbar over the model has Single, Tangent and Connected shortcuts. Its full list contains Single Curve, Connected Curves, Tangent Curves, Feature Curves, Face Edges, Outer Edges of Faces, Rib Top Face Edges, Sheet Edges, Body Edges, Region Boundary Curves and Tangent Edges of the Same Convexity. For a tangent chain, click one curve or edge: NX follows it in both directions using the part tolerances. The same-convexity option requires a body edge. You can change the rule while picking. Cancelling an edit preserves the previous set. A face or current-view export never consumes that curve set. For Face Edges, Outer Edges of Faces, Body Edges and the other face-based rules, click **«Указать грань в NX…»**. You can pick successive faces; picking a group whose members are already selected removes it. For Region Boundary, click inside the region on the NX face, or pick a sketch curve in the preview. Single or tangent edges and curves are still picked in the preview.

The NX picker title starts with the action. The NX status line explains where to click and what the rule selects. For Region Boundary, click **inside** the region: selection by name supplies no pick point. Escape or Back keeps the previous choice. A Stop request reported by NX ends this run without exporting.

The menu hides while you select geometry in NX. There is no time limit on selecting a face. Once NX returns control, the journal positions the menu on an available monitor and waits up to 10 seconds for WebView2 to confirm it can accept input. This check cannot interrupt a native NX call that has not returned.

## Choosing a DXF revision

The list is built from the installed NX revisions: **R12, R13, R14, 2000, 2004/2005, 2007, 2010, 2013 and 2018**. The default remains **2007** when available. Each entry shows its file revision code; 2004 and 2005 share AC1018.

If the control does not read 2007, try **R12** first. In R12, the translator outputs splines as 2D polylines, which approximate their shape. The other revisions request native splines. After translation, a background file check compares the actual revision in the header to the requested one. Import also depends on which entity types the particular controller supports.

## Settings and restoration

Drag any edge, including the bottom, or any corner to resize the window. Its size is remembered for the current Windows user on this PC. Only the content scrolls. The arrow button next to **1:1** expands the model inside the same window. Press it again or Escape to return without losing the camera, selection or filename. The page extends to the single outer outline. The resize targets overlap it and take up no visible space.

The journal uses the installed `DXFDWG/dxfdwg.def`; there is no personal INI. Geometry preparation and restoration run on the NX main thread; translation is submitted to the background. The journal restores the camera and zoom, then enables Fully Shaded with the previous Face Edges setting. It does not save the PRT. Temporary NX views, sheets and curves exist in the session and are removed after submission.

The journal does not write diagnostic files of its own. The native NX translator uses its own service files. If replacement has started and submission fails, the journal tries to restore the previous DXF; once translation is launched the file worker does not overwrite its output. A background verification or cleanup warning may be shown on the next run in the same NX session.

## Checking the export in Designcenter 2606

Select a 40 × 26 mm rectangular pocket floor with two Ø6 holes. The face boundary should contain four lines. All face edges should add exactly two Ø6 circles to those lines. Neither file should include the plate outline or holes outside the face.

Use a saved test part with a sloped face, an offset hole and a known dimension. Compare F8 in the preview and NX (side, up and right), with and without a planar face. Rotate once more before a current-view export; pan and zoom without changing its dimensions. Compare the resulting DXF with NX at 1:1; inspect both R12 and 2007 when offered. Check separate component instances, open curves, Face Edges vs Outer Edges of Faces, holes vs exterior contours, and cancellation of a replacement. Reopen the menu at 100% and 150% Windows display scaling. The menu runs in WebView2; its mouse bindings are shown beside the model and do not implement every workstation-specific NX input mapping.

Repeat face selection, then press Escape. Check that the direction, file name and revision are unchanged. Move the menu to a second display, change the Windows display layout during selection, then cancel. Verify that the menu is visible and that NX accepts input when you close it.
