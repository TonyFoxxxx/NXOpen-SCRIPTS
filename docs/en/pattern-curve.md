# PATTERN_CURVE

[Русский](../pattern-curve.md) | **English**

## Latest release

**V1.07 · 2026-12-20.** In **Кривые с модели** (model curves), choose **Без массива** to assign the original curves to Part, Blank or both without points or copies. The NX **Specify Plane** selector is back. Select a planar face or plane in the model and use **Plane Dialog** for offsets.

## Launch

Preselect an operation in the Operation Navigator or select it from the journal. Choose «Кривые с модели» (model curves) or «Границы из операции» (assigned operation boundaries). When invoking the journal from another interactive journal, pass `--boundaries` or `--curves` to open that workflow directly.

When creating an array, choose an identifiable point at the original position. At the X and Y prompts, pick the corresponding point one step from the origin along the requested direction. Confirm each point with OK. Esc returns to the setup panel.

## Assigned operation boundaries

1. Select **Part**, **Blank** or **Оба набора** (both). Check the source contours. Numbering starts at 1 in each source set. When both sets are visible, each contour keeps its number. Each row shows the shape, curve count and tool position. A row explains when NX cannot expose its members as curves or edges of the work part.
2. Pick the pattern origin and one next point for each active direction. The X and Y counts include the original position.
3. Under **Куда добавить** (destination), **Как в операции** keeps each contour in its source role. Choose **Выбрать вручную** to send the checked contours to Part, Blank or both. **Из контура** preserves the source tool position. Select **ON** or **TANTO** to override it for a destination. If two source sets supply conflicting positions for the same contour, choose one position or one source.
4. Click **Добавить в операцию**. A 10 × 10 pattern of one engraving contour already assigned to Part adds 99 copies, giving 100 contours in a single operation. A new destination also receives the original position. Part and Blank share copied geometry when both are selected.

The journal preserves curve membership, material side, Open/Closed and the boundary plane. A user-defined plane follows each translation, including Z steps. An automatic plane stays automatic. The journal reads the boundaries back from NX to verify the result.

## Model curves

1. In NX Manufacturing, select an operation in the Operation Navigator and launch **PATTERN_CURVE**. You can also choose the operation in the panel. Install it through the **NX_Update_Scripts** new-scripts filter or download the journal directly. [Journal file](../../scripts/PATTERN_CURVE.cs)
2. In **Исходная геометрия**, select **Без массива** to use only the original curves. The point and count controls disappear. **Массив по X и Y** is the default. Switching back restores the points and counts you entered during this run.
3. Click **Выбрать кривые** (pick curves). The panel hides while NX takes the selection. Choose **Single Curve**, **Connected Curves**, **Tangent Curves** or **Feature Curves** and confirm with **OK**. When the panel returns, a checkmark and count identify the selected curves. Cancelling a replacement keeps the previous set. Separate contours become separate boundaries.
4. For **Массив по X и Y** only, enter the counts first. Each count includes the original position. **4 × 3** gives 12 positions and 11 copies of each curve. **1 × 3** needs only the origin and the next point along Y. Click **Указать начало** and follow the NX prompts for the active directions. **1 × 1** also assigns the original curves without asking for an origin.
5. Leave the plane on automatic or click **Выбрать плоскость**. Select a planar face or a plane in the NX **Specify Plane** block. For an offset, open **Plane Dialog**, choose **At Distance** and set the distance. Confirm the plane and click **OK** in the selection window. You can reuse the last offset within this run. Cancel keeps the confirmed plane. **Авто** restores automatic selection.
6. Check **Part Boundaries**, **Blank Boundaries** or both. Pick **ON** or **TANTO** for each checked type. Both default to **ON**. With both types enabled, the same curves are shared between Part and Blank. If the source contour is already assigned with a different position, the journal updates its position for that type.
7. Click **Добавить в операцию** (add to operation). The setup panel closes and a separate report displays each boundary type, position and counts. Use **Копировать всё** to copy the full report.

## Geometry and compatibility

The translation at zero-based indices `i, j` is `i × (X − origin) + j × (Y − origin)`. These are actual work-part vectors, so the pattern may be tilted or skewed. A two-dimensional grid requires two independent steps. The manual plane controls the CAM boundary plane. The two step vectors determine the positions of the model curves.

The journal accepts work-part curves, including sketch segments. It reads boundary support from the selected operation's NX editor. PLANAR_MILL and PLANAR_PROFILING expose both Part and Blank. Some templates, including FACE_MILLING_MANUAL, expose only Blank. Each template also determines whether it accepts open boundaries.

After applying, the journal reopens the editor and checks curve membership, Open/Closed, ON/TANTO and the selected manual plane. An existing matching source contour counts as already assigned. If NX rejects a boundary or loses a pre-existing boundary, the journal rolls back the run and checks the result. One **Ctrl+Z** undoes a successful addition.

The interface requires the x64 Microsoft Edge WebView2 Runtime. The HTML and report are served from memory. The journal uses the NX-supplied loader when available and otherwise the verified loader shared with Export DXF. The WebView2 profile is shared with Export DXF. The launcher, setup panel and report remember their own sizes.
