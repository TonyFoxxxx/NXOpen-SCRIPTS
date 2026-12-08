# DXF export

[Русский](../export-dxf.md) | **English**

Script: [NX_Export_Current_View_To_DXF.cs](../../scripts/NX_Export_Current_View_To_DXF.cs). [All scripts](../../README.en.md#scripts).

## Latest release

**V1.13 · 2026-12-08.** Fixed the “Journal syntax error” reported when starting V1.12 in Designcenter 2606. The HTML dialog no longer requires extra .NET assembly references or preview C# features. The HTML dialog passes filenames and text directly as Unicode. The journal uses the same WebView2 loader and verifies its SHA-256 with Windows. The interface, supported DXF revisions, output paths and background translation are unchanged.

Requires the **Microsoft Edge WebView2 Runtime for x64** ([Microsoft installer](https://developer.microsoft.com/microsoft-edge/webview2/)). The journal works offline. HTML and styles are embedded in C#; it creates no HTML file and opens no external browser. On first use it installs the bundled Microsoft loader in a permanent per-user directory; WebView2 maintains its own profile. Both are under `%LOCALAPPDATA%\NXOpen-Scripts\DXF`. Only the export result belongs in the project directory. If the Runtime is unavailable, NX reports the cause without starting the export.

## Use

1. Open a saved PRT. To export specific curves or edges, select them **before** starting the journal.
2. Run the journal (Alt+F8). Choose **«Выбрать грань в NX» (Select face in NX)**, then click the flat face on the side from which you want to view the part. This sets the direction for the whole visible model; the perimeter of the face itself may differ from the silhouette. Choose **Current view** to keep the on-screen orientation. The journal UI is in Russian.
3. Select an export mode and DXF revision. The **file name** initially contains the selected PRT name without its extension. Choose **Change view** to pick another face. Picking geometry itself uses the native NX selection UI.
4. Choose **Export DXF** to create `<displayed PRT folder>\<name>.dxf`. Replacing an existing file requires confirmation. Cancelling before submitting the job creates no DXF.
5. The submission message means that NX has accepted the job. Wait for the native background task to finish before opening the DXF. **Copy all** copies the entire result or error report.

## Export modes

| Mode | Included geometry |
| --- | --- |
| All visible edges | An NX drafting projection with hidden lines removed; visible holes, steps and pockets are retained. |
| Outer model outline only | Exterior boundaries of the visible solids in projection. Holes and enclosed loops are excluded. Separate exterior outlines remain. |
| Selected curves only | Projections of preselected edges and curves, including open ones. The third button appears only when such objects were selected. |

All modes use orthographic projection at 1:1 in part units. Nesting is classified on a common plane within model tolerance; the translator receives NX curves. No temporary bounded-plane fill or 402-segment limit is involved. A chain that does not close within tolerance is rejected.

## Choosing a DXF revision

The list is built from the installed NX revisions: **R12, R13, R14, 2000, 2004/2005, 2007, 2010, 2013 and 2018**. The default remains **2007** when available. Each entry shows its file revision code; 2004 and 2005 share AC1018.

If the control does not read 2007, try **R12** first. In R12, the translator outputs splines as 2D polylines, which approximate their shape. The other revisions request native splines. After translation, a background file check compares the actual revision in the header to the requested one. Import also depends on which entity types the particular controller supports.

## Settings and restoration

The journal uses the installed `DXFDWG/dxfdwg.def`; there is no personal INI. Geometry preparation and restoration run on the NX main thread; translation is submitted to the background. The journal restores the camera and zoom, then enables Fully Shaded with the previous Face Edges setting. It does not save the PRT. Temporary NX views, sheets and curves exist in the session and are removed after submission.

The journal does not write diagnostic files of its own. The native NX translator uses its own service files. If replacement has started and submission fails, the journal tries to restore the previous DXF; once translation is launched the file worker does not overwrite its output. A background verification or cleanup warning may be shown on the next run in the same NX session.
