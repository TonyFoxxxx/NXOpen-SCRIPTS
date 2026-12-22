# DXF export

[Русский](../export-dxf.md) | **English**

Script: [NX_Export_Current_View_To_DXF.cs](../../scripts/NX_Export_Current_View_To_DXF.cs). [All scripts](../../README.en.md#scripts).

## Latest release

**V1.21 · 2026-12-22.** Face picking now uses the NX selection manager without loading `Select Object.dlx`. After a pick or cancellation, the journal checks that the menu is on screen and responds. If the panel cannot be restored, the journal releases its lock on NX and cancels the export.

Requires the **Microsoft Edge WebView2 Runtime for x64** ([Microsoft installer](https://developer.microsoft.com/microsoft-edge/webview2/)). The journal works offline. HTML and styles are embedded in C#; it creates no HTML file and opens no external browser. On first use it installs the bundled Microsoft loader in a permanent per-user directory; WebView2 maintains its own profile. Both are under `%LOCALAPPDATA%\NXOpen-Scripts\DXF`. Only the export result belongs in the project directory. If the Runtime is unavailable, NX reports the cause without starting the export.

## Use

1. Open a saved PRT with exact geometry loaded. Run the journal with **Alt+F8**. An existing curve/edge selection is available in the menu.
2. Choose **«По грани»** (By Face), then follow the “Выберите грань” prompt and click a planar face of the real model in the NX graphics window. Planar sheet faces and visible assembly occurrences are supported. The same menu reappears without a second confirmation. Choose **«Сменить грань в NX…»** in step 02 to replace the face; Escape returns without replacing it. Cylinders and blends do not define a unique planar projection. **«По текущему виду»** opens the contour options; **«По кривым»** opens curve selection.
3. Drag to rotate, **Shift-drag** to pan and use the wheel to zoom. **Hold the right mouse button** in the preview, point at an icon and release. **Left of the pointer is F8**: align to the selected planar face, or ask NX for the nearest standard view. **Lower left fits the model** (also Home). The other icons control preview shading, face edges, wireframe and normal colouring. Release in the centre or outside the menu, or press Escape, to cancel. With keyboard focus on the preview, Shift+F10 also opens the menu.
4. For face or current-view projections, choose visible edges or the exterior outline. In the curve route, accept the set to proceed to the file. The File section preselects the PRT base name. Choose an available DXF revision (2007 by default) and click **«Вывести DXF»**. A file with the same name is replaced only after confirmation. The output is stored alongside the displayed PRT.
5. The 2D preview is approximate. Pan and zoom do not change the exported geometry or its 1:1 scale. A submission notice means NX accepted the background job; wait for its completion before opening the DXF. **«Копировать всё»** copies the result or diagnostics.

## Export modes

| Mode | Included geometry |
| --- | --- |
| All visible edges | An NX drafting projection with hidden lines removed; visible holes, steps and pockets are retained. |
| Outer model outline only | Exterior boundaries of the visible solids in projection. Holes and enclosed loops are excluded. Separate exterior outlines remain. |
| Selected curves only | Only the chosen curves or edges, including open ones. Only the by-curves method offers this mode. Use preselected items or pick directly on the model in the menu. The count and **«Изменить выбор в NX…»** are shown before export; a new confirmed pick replaces the set. |

All modes use orthographic projection at 1:1 in part units. Nesting is classified on a common plane within model tolerance; the translator receives NX curves. No temporary bounded-plane fill or 402-segment limit is involved. A chain that does not close within tolerance is rejected.

**Curve selection.** The toolbar over the model has Single, Tangent and Connected shortcuts. Its full list contains Single Curve, Connected Curves, Tangent Curves, Feature Curves, Face Edges, Outer Edges of Faces, Rib Top Face Edges, Sheet Edges, Body Edges, Region Boundary Curves and Tangent Edges of the Same Convexity. For a tangent chain, click one curve or edge: NX follows it in both directions using the part tolerances. The same-convexity option requires a body edge. You can change the rule while picking. Reopen a set with «Изменить выбор в NX…»; cancelling preserves it. A face or current-view export never consumes that curve set. For Face Edges, Outer Edges of Faces, Body Edges and the other face-based rules, click **«Указать грань в NX…»**. You can pick successive faces; picking a group whose members are already selected removes it. For Region Boundary, click inside the region on the NX face, or pick a sketch curve in the preview. Single or tangent edges and curves are still picked in the preview.

The NX picker title starts with the action. The NX status line explains where to click and what the rule selects. For Region Boundary, click **inside** the region: selection by name supplies no pick point. Escape or Back keeps the previous choice. A Stop request reported by NX ends this run without exporting.

The menu hides while you select geometry in NX. There is no time limit on selecting a face. Once NX returns control, the journal positions the menu on an available monitor and waits up to 10 seconds for WebView2 to confirm it can accept input. This check cannot interrupt a native NX call that has not returned.

## Choosing a DXF revision

The list is built from the installed NX revisions: **R12, R13, R14, 2000, 2004/2005, 2007, 2010, 2013 and 2018**. The default remains **2007** when available. Each entry shows its file revision code; 2004 and 2005 share AC1018.

If the control does not read 2007, try **R12** first. In R12, the translator outputs splines as 2D polylines, which approximate their shape. The other revisions request native splines. After translation, a background file check compares the actual revision in the header to the requested one. Import also depends on which entity types the particular controller supports.

## Settings and restoration

Drag any edge, including the bottom, or any corner to resize the window. Its size is remembered for the current Windows user on this PC. Only the content scrolls. The arrow button next to **1:1** expands the model inside the same window. Press it again or Escape to return without losing the camera, selection or filename.The page extends to the single outer outline. The resize targets overlap it and take up no visible space.

The journal uses the installed `DXFDWG/dxfdwg.def`; there is no personal INI. Geometry preparation and restoration run on the NX main thread; translation is submitted to the background. The journal restores the camera and zoom, then enables Fully Shaded with the previous Face Edges setting. It does not save the PRT. Temporary NX views, sheets and curves exist in the session and are removed after submission.

The journal does not write diagnostic files of its own. The native NX translator uses its own service files. If replacement has started and submission fails, the journal tries to restore the previous DXF; once translation is launched the file worker does not overwrite its output. A background verification or cleanup warning may be shown on the next run in the same NX session.

## Checking the export in Designcenter 2606

Use a saved test part with a sloped face, an offset hole and a known dimension. Compare F8 in the preview and NX (side, up and right), with and without a planar face. Rotate once more before a current-view export; pan and zoom without changing its dimensions. Compare the resulting DXF with NX at 1:1; inspect both R12 and 2007 when offered. Check separate component instances, open curves, Face Edges vs Outer Edges of Faces, holes vs exterior contours, and cancellation of a replacement. Reopen the menu at 100% and 150% Windows display scaling. The menu runs in WebView2; its mouse bindings are shown beside the model and do not implement every workstation-specific NX input mapping.

Repeat face selection, then press Escape. Check that the direction, file name and revision are unchanged. Move the menu to a second display, change the Windows display layout during selection, then cancel. Verify that the menu is visible and that NX accepts input when you close it.
