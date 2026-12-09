# DXF export

[Русский](../export-dxf.md) | **English**

Script: [NX_Export_Current_View_To_DXF.cs](../../scripts/NX_Export_Current_View_To_DXF.cs). [All scripts](../../README.en.md#scripts).

## Latest release

**V1.17 · 2026-12-09.** The journal embeds the approved HTML interface. The live preview uses faces and edges of the displayed part, including component occurrences. The preview mesh is used for display and hit testing; the actual DXF uses NX geometry. The journal is available through the NX script updater. F8 alignment and the exported DXF have not yet been verified in a live Designcenter 2606 session.

Requires the **Microsoft Edge WebView2 Runtime for x64** ([Microsoft installer](https://developer.microsoft.com/microsoft-edge/webview2/)). The journal works offline. HTML and styles are embedded in C#; it creates no HTML file and opens no external browser. On first use it installs the bundled Microsoft loader in a permanent per-user directory; WebView2 maintains its own profile. Both are under `%LOCALAPPDATA%\NXOpen-Scripts\DXF`. Only the export result belongs in the project directory. If the Runtime is unavailable, NX reports the cause without starting the export.

## Use

1. Open a saved PRT with exact geometry loaded. Run the journal with **Alt+F8**. An existing curve/edge selection is available in the menu.
2. Choose **«По грани»** (by face), **«По кривым»** (by curves) or **«По текущему виду»** (by current view). For a face, click a plane on the model in the preview and press **«Принять выбор»**. For curves, choose a rule, click the geometry, check the count and accept it. Clicking a selected group toggles it. The current-view route goes straight to the contour options.
3. Drag in the preview to rotate; Shift-drag or right-drag to pan; use the wheel to zoom. Click the preview to give it keyboard focus. **F8** without a face asks NX for the closest canned view; with a planar face it aligns to the normal. **Home** fits the preview. Click **«К модели»** to rotate again and **«К контуру»** to return to the 2D preview. For the current-view and curve routes the last camera is used. By-face exports keep the accepted face orientation even if the preview is rotated later.
4. Choose visible edges, exterior outlines or selected curves. The File section preselects the PRT base name. Choose an available DXF revision (2007 by default) and click **«Вывести DXF»**. A file with the same name is replaced only after confirmation. The output is stored alongside the displayed PRT.
5. The 2D preview is approximate. Pan and zoom do not change the exported geometry or its 1:1 scale. A submission notice means NX accepted the background job; wait for its completion before opening the DXF. **«Копировать всё»** copies the result or diagnostics.

## Export modes

| Mode | Included geometry |
| --- | --- |
| All visible edges | An NX drafting projection with hidden lines removed; visible holes, steps and pockets are retained. |
| Outer model outline only | Exterior boundaries of the visible solids in projection. Holes and enclosed loops are excluded. Separate exterior outlines remain. |
| Selected curves only | Only the chosen curves or edges, including open ones. The mode is always available. Use preselected items or pick directly on the model in the menu. The count and **«Изменить выбор в NX…»** are shown before export; a new confirmed pick replaces the set. |

All modes use orthographic projection at 1:1 in part units. Nesting is classified on a common plane within model tolerance; the translator receives NX curves. No temporary bounded-plane fill or 402-segment limit is involved. A chain that does not close within tolerance is rejected.

**Selection rules in the menu:** Single Curve, Connected Curves, Tangent Curves, Feature Curves, Face Edges, Outer Edges of Faces, Rib Top Face Edges, Sheet Edges, Body Edges and Region Boundary Curves. The picker stays active while you change rules. Availability depends on the selected geometry. The direction of projection is still the previously chosen face normal or current view. To change an existing set, click **«Изменить выбор в NX…»**; Canceling or confirming an empty selection keeps the previous set. After a successful pick, check the displayed count before exporting.

## Choosing a DXF revision

The list is built from the installed NX revisions: **R12, R13, R14, 2000, 2004/2005, 2007, 2010, 2013 and 2018**. The default remains **2007** when available. Each entry shows its file revision code; 2004 and 2005 share AC1018.

If the control does not read 2007, try **R12** first. In R12, the translator outputs splines as 2D polylines, which approximate their shape. The other revisions request native splines. After translation, a background file check compares the actual revision in the header to the requested one. Import also depends on which entity types the particular controller supports.

## Settings and restoration

Drag an edge or corner to resize. Width and height are stored in logical pixels for this Windows user and PC. They are available before the browser starts; an existing V1.14 size is adopted from its local profile. The window fits within the current monitor’s work area; if you make it smaller, the content scrolls and the bottom buttons stay accessible.

The journal uses the installed `DXFDWG/dxfdwg.def`; there is no personal INI. Geometry preparation and restoration run on the NX main thread; translation is submitted to the background. The journal restores the camera and zoom, then enables Fully Shaded with the previous Face Edges setting. It does not save the PRT. Temporary NX views, sheets and curves exist in the session and are removed after submission.

The journal does not write diagnostic files of its own. The native NX translator uses its own service files. If replacement has started and submission fails, the journal tries to restore the previous DXF; once translation is launched the file worker does not overwrite its output. A background verification or cleanup warning may be shown on the next run in the same NX session.

## Checking the export in Designcenter 2606

Use a saved test part with a sloped face, an offset hole and a known dimension. Compare F8 in the preview and NX (side, up and right), with and without a planar face. Rotate once more before a current-view export; pan and zoom without changing its dimensions. Compare the resulting DXF with NX at 1:1; inspect both R12 and 2007 when offered. Check separate component instances, open curves, Face Edges vs Outer Edges of Faces, holes vs exterior contours, and cancellation of a replacement. Reopen the menu at 100% and 150% Windows display scaling. The menu runs in WebView2; its mouse bindings are shown beside the model and do not implement every workstation-specific NX input mapping.
