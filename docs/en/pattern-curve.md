# PATTERN_CURVE

[Русский](../pattern-curve.md) | **English**

## Latest release

**V1.02 · 2026-12-09.** The complete panel opens in one window. It hides during geometry selection and marks confirmed picks when it returns. Part and Blank have independent ON/TANTO settings. Results open in a separate report window.

## Using the journal

1. In NX Manufacturing, select an operation in the Operation Navigator and launch **PATTERN_CURVE**. You can also choose the operation in the panel. Install it through the **NX_Update_Scripts** new-scripts filter or download the journal directly. [Journal file](../../scripts/PATTERN_CURVE.cs)
2. Click **Выбрать кривые** (pick curves). The panel hides while NX takes the selection. Choose **Single Curve**, **Connected Curves**, **Tangent Curves** or **Feature Curves** and confirm with **OK**. When the panel returns, a checkmark and count identify the selected curves. Cancelling a replacement keeps the previous set. Separate contours become separate boundaries.
3. Click **Указать начало** (pick origin). Pick the common origin, the next position along X and the next position along Y. NX point snaps include arc centres and curve endpoints. Each point has its own button for changing it. Cancelling a pick keeps the previous coordinates.
4. Click the X or Y count and type its new value. The whole number is selected on click. Counts include the source position. **4 × 3** gives 12 positions and 11 copies. **1 × 3** forms a row along Y. A direction with a count of one needs no step point. **1 × 1** assigns just the source geometry.
5. Leave the boundary plane on automatic, or click **Выбрать плоскость** to open the NX plane constructor directly. Confirm the plane in NX. To change it, use the same button. Cancelling keeps the last confirmed plane. **Авто** returns to automatic mode.
6. Check **Part Boundaries**, **Blank Boundaries** or both. Pick **ON** or **TANTO** for each checked type. Both default to **ON**. With both types enabled, the same curves are shared between Part and Blank. If the source contour is already assigned with a different position, the journal updates its position for that type.
7. Click **Добавить в операцию** (add to operation). The setup panel closes and a separate report displays each boundary type, position and counts. Use **Копировать всё** to copy the full report.

## Geometry and compatibility

The translation at zero-based indices `i, j` is `i × (X − origin) + j × (Y − origin)`. These are actual work-part vectors, so the pattern may be tilted or skewed. A two-dimensional grid requires two independent steps. The manual plane controls the CAM boundary plane. The two step vectors determine the positions of the model curves.

The journal accepts work-part curves, including sketch segments. It reads boundary support from the selected operation's NX editor. PLANAR_MILL and PLANAR_PROFILING expose both Part and Blank. Some templates, including FACE_MILLING_MANUAL, expose only Blank. Each template also determines whether it accepts open boundaries.

After applying, the journal reopens the editor and checks curve membership, Open/Closed, ON/TANTO and the selected manual plane. An existing matching source contour counts as already assigned. If NX rejects a boundary or loses a pre-existing boundary, the journal rolls back the run and checks the result. One **Ctrl+Z** undoes a successful addition.

The panel uses native Windows controls. Its report stays in memory.
