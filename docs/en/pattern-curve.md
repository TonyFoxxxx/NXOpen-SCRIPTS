# PATTERN_CURVE

[Русский](../pattern-curve.md) | **English**

## Latest release

**V1.05 · 2026-12-09.** The NX point picker now identifies the pattern origin or the next X or Y position in its title and above the point field. Cancelling a pick silently restores the setup panel with the last confirmed coordinates and scroll position.

## Launch

Preselect an operation in the Operation Navigator or select it from the journal. Choose «Кривые с модели» (model curves) or «Границы из операции» (assigned operation boundaries). When invoking the journal from another interactive journal, pass `--boundaries` or `--curves` to open that workflow directly.

For either workflow, choose an identifiable point on the original position. At the X and Y prompts, pick the corresponding point one step from the origin along the requested direction. Confirm each point with OK. Esc returns to the setup panel.

## Assigned operation boundaries

1. Select **Part**, **Blank** or **Оба набора** (both). Check the source contours. Numbering starts at 1 in each source set. When both sets are visible, each contour keeps its number. Each row shows the shape, curve count and tool position. A row explains when NX cannot expose its members as curves or edges of the work part.
2. Pick the pattern origin and one next point for each active direction. The X and Y counts include the original position.
3. Under **Куда добавить** (destination), **Как в операции** keeps each contour in its source role. Choose **Выбрать вручную** to send the checked contours to Part, Blank or both. **Из контура** preserves the source tool position. Select **ON** or **TANTO** to override it for a destination. If two source sets supply conflicting positions for the same contour, choose one position or one source.
4. Click **Добавить в операцию**. A 10 × 10 pattern of one engraving contour already assigned to Part adds 99 copies, giving 100 contours in a single operation. A new destination also receives the original position. Part and Blank share copied geometry when both are selected.

The journal preserves curve membership, material side, Open/Closed and the boundary plane. A user-defined plane follows each translation, including Z steps. An automatic plane stays automatic. The journal reads the boundaries back from NX to verify the result.

## Model curves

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

The interface requires the x64 Microsoft Edge WebView2 Runtime. The HTML and report are served from memory. The journal uses the NX-supplied loader when available and otherwise the verified loader shared with Export DXF. The WebView2 profile is shared with Export DXF. The launcher, setup panel and report remember their own sizes.
