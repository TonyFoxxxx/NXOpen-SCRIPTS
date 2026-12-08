# PATTERN_CURVE

[Русский](../pattern-curve.md) | **English**

## Latest release

**V1.01 · 2026-12-08.** The first buttons are available as soon as the window opens. Pick an operation, curves, points or a plane while WebView2 starts. The operation list loads on demand. The circular close button, lavender hover states and keyboard focus match Export DXF. In the NX selection bar, pick individual, connected, tangent or feature curves. Cancelling or confirming an empty selection keeps the previous set.

## Using the journal

1. In NX Manufacturing, select an operation in the Operation Navigator and launch **PATTERN_CURVE**. You can also choose the operation in the panel. Install it through the **NX_Update_Scripts** new-scripts filter or download the journal directly. [Journal file](../../scripts/PATTERN_CURVE.cs)
2. Click **Выбрать кривые**. In the NX selection bar open **Single Curve** to choose **Connected Curves**, **Tangent Curves** or **Feature Curves**. Select the source curves in the work part and confirm with **OK**. Separate contours become separate boundaries.
3. Click **Указать начало** (pick origin). Pick the common origin, the next position along X and the next position along Y. NX point snaps include arc centres and curve endpoints. Each point has its own button for changing it. Cancelling a pick keeps the previous coordinates.
4. Enter the total number of positions on each axis including the original. **4 × 3** gives 12 positions, the original and 11 copies. **1 × 3** forms a row along Y. A direction with a count of one needs no step point. **1 × 1** assigns just the source geometry.
5. Use automatic boundary planes or click **Выбрать плоскость** (choose plane). The native **Plane Dialog** includes Inferred, At Distance, At Angle, Bisector and other NX methods. Reopening the picker in the same panel lets you reuse the last confirmed distance. **Авто** restores automatic mode.
6. Check **Part Boundaries**, **Blank Boundaries** or both, then click **Добавить в операцию** (add to operation). Both sets share the same curve objects. Read the report in the same panel or use **Копировать всё** to copy it.

## Geometry and compatibility

The translation at zero-based indices `i, j` is `i × (X − origin) + j × (Y − origin)`. These are actual work-part vectors, so the pattern may be tilted or skewed. A two-dimensional grid requires two independent steps. The manual plane controls the CAM boundary plane. The two step vectors determine the positions of the model curves.

The journal accepts work-part curves, including sketch segments. It reads boundary support from the selected operation's NX editor. PLANAR_MILL and PLANAR_PROFILING expose both Part and Blank. Some templates, including FACE_MILLING_MANUAL, expose only Blank. Each template also determines whether it accepts open boundaries.

After applying, the journal reopens the editor and checks curve membership, Open/Closed and the selected manual plane. An existing matching source contour counts as already assigned. If NX rejects a boundary or loses a pre-existing boundary, the journal rolls back the run and checks the result. One **Ctrl+Z** undoes a successful addition.

The panel requires Microsoft Edge WebView2 Runtime x64. PATTERN_CURVE shares the loader and profile under `%LOCALAPPDATA%\NXOpen-Scripts\DXF` with Export DXF. The report stays in memory. [Microsoft installer](https://developer.microsoft.com/microsoft-edge/webview2/)
