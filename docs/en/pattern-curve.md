# PATTERN_CURVE

[Русский](../pattern-curve.md) | **English**

## Latest release

**V1.17 · 2027-01-02**

If you have not saved a preference, the first menu you open displays **Быстрый запуск скриптов**. The **Оставить WebView2 работать в фоне** checkbox is initially checked. Select **Продолжить** to save your choice. Clear the checkbox first to release WebView2 when the script closes. Closing the prompt with × or Esc leaves the choice unsaved and shows the prompt again on the next launch.

When enabled, WebView2 uses some RAM until NX exits. The first menu can still take time to load. The scripts start WebView2 on demand. Windows and NX startup settings stay unchanged.

To change your choice, use the sliders next to the close button in the main menu. Select **Применить** to save the change. All scripts that support fast startup share the Windows user preference `HKCU\Software\NXOpen-Scripts\WebView2\KeepAlive`.

### Previous release

**V1.15 · 2026-12-23.** Select **Inside** or **Outside** separately for Part and Blank with **TANTO**. **ON** hides the selector and clears the pending choice. This release also includes edge selection from V1.14. Use **Single Curve** for one edge or **Face Edges** for all edges of a face. **Припуск Part** remains available.

## Tool side

1. Select **Кривые с модели** (model curves) or **Границы из операции** (operation boundaries). Choose a destination and set its tool position to **TANTO**. Each active destination has its own tool side. You can use **Inside** for Part and **Outside** for Blank on the same geometry.
2. **Inside** places the tool inside a closed contour. **Outside** places it outside. For open chains the two settings correspond to **Left** and **Right** in the direction of the chain. If only open operation boundaries are selected, the buttons read **Left** and **Right**.
3. Leave **Авто** selected to keep the existing side. The journal uses its NX defaults for new model boundaries and the source side for copies of operation boundaries. **Из контура** also keeps the source tool position. Choose **TANTO** to set a side explicitly.
4. **ON** hides the side selector and discards the pending choice for that destination. Returning to **TANTO** starts with **Авто**. Unchecking a destination or switching operations resets the side choice. Part stock is independent of the tool position.

The explicit side applies to the selected contours and their copies. The journal reuses a matching original, checks the tool side after writing and leaves unrelated contours unchanged. To cut two concentric rims on different sides within Part, select each rim separately and apply its side in a separate run.

## Selecting model edges

1. In **Кривые с модели**, click **Выбрать** in the **Кривые и кромки** row. Keep **Single Curve** on the NX selection bar and click the circular edge of a hole or boss. You can select several edges, curves and sketch segments in one pass.
2. To select the edges of a face, switch to **Face Edges** and click the face. This can include inner loops. Use **Single Curve** for just one rim. Confirm with **OK**. The selection count excludes repeated picks.
3. **Без массива** assigns the original edges to Part, Blank or both without creating extra curves. For a pattern, the first position also uses the selected edges. Only the other positions need translated curves. The journal never duplicates the body.

**Удалить существующие кривые** keeps contours containing model edges, including mixed contours. Reselecting a matching contour in the same plane reuses it. To change its tool position or Part stock, select the contour and set the new values.

## Previous release

**V1.13 · 2026-12-23.** Use **Припуск Part** to set member stock for selected Part contours and their copies in Planar Mill and Planar Profiling. The option works with model curves and existing operation boundaries. It leaves the ON/TANTO choice intact.

## Part stock

1. In **Кривые с модели** or **Границы из операции**, choose an operation with a Planar Milling editor and include **Part Boundaries** in the destination. For **Как в операции**, select a Part contour.
2. Turn on **Припуск Part** and enter the value in work part units (mm or in). For example, both **0.2** and **0,2** set the same stock. Negative values are accepted. An explicit **0** enables a zero override.
3. Apply the change. NX stores **Custom Member Data → Stock** on every member of each targeted Part contour, including the original position. This also works with **Без массива**. Selecting an existing contour again updates its stock without duplicating it.
4. The option is off by default. Leave it off to preserve the existing settings when copying contours. It resets when you change operations. The entered value does not apply to Blank or unrelated contours. The separate replacement option still removes existing curve contours in the chosen destinations.

The report shows the requested stock and unit. The journal checks the saved settings. You can undo the entire edit with **Ctrl+Z**.

## Closing a part

**V1.12 · 2026-12-23.** Fixed NX error **580079** when closing a part after adding or replacing CAM boundaries from model curves. The journal now releases the temporary boundary used to read the default tool side.

If NX already reported “Attempt to delete an object which is still referenced” with an earlier version, save your work, verify the saved files and restart NX. Updating the journal leaves objects created earlier in that session in memory.

Tested in Designcenter 2606 with Planar Mill and Planar Profiling. The tests covered Part and Blank, repeated selections, replacement, undo, saving, closing, reopening and checking the saved boundaries. Other NX builds and turning operations were not tested for this release.

## Menu and WebView2

With this option enabled, the settings panels and report can reuse WebView2. The journal reads the current CAM operation and its boundaries again. Previous selections are cleared.

After saving the choice, the initial menu can appear before WebView2 finishes loading. When reuse is enabled, the journal clears the page, removes its event handlers and requests reduced idle memory use. If the controller fails, the journal can start a new one.

Use the mouse or the arrow keys and **Enter** to choose a mode. **Esc** closes the menu, including during startup. When you see **Открываю раздел…**, your choice has been accepted. The menu remembers its size. The `--curves` and `--boundaries` shortcuts still skip the menu. NX compiles the C# journal before showing the menu.

## Launch

Preselect an operation in the Operation Navigator or select it from the journal. Choose «Кривые с модели» (model curves) or «Границы из операции» (assigned operation boundaries). When invoking the journal from another interactive journal, pass `--boundaries` or `--curves` to open that workflow directly.

When creating an array, choose an identifiable point at the original position. At the X and Y prompts, pick the corresponding point one step from the origin along the requested direction. Confirm each point with OK. Esc returns to the setup panel.

## Assigned operation boundaries

1. Select **Part**, **Blank** or **Оба набора** (both). Check the source contours. Numbering starts at 1 in each source set. When both sets are visible, each contour keeps its number. Each row shows the shape, curve count and tool position. A row explains when NX cannot expose its members as curves or edges of the work part.
2. Pick the pattern origin and one next point for each active direction. The X and Y counts include the original position.
3. Under **Куда добавить** (destination), **Как в операции** keeps each contour in its source role. Choose **Выбрать вручную** to send the checked contours to Part, Blank or both. **Из контура** preserves the source tool position. Select **ON** or **TANTO** to override it for a destination. If two source sets supply conflicting positions for the same contour, choose one position or one source.
4. Click **Добавить в операцию**. A 10 × 10 pattern of one engraving contour already assigned to Part adds 99 copies, giving 100 contours in a single operation. A new destination also receives the original position. Part and Blank share copied geometry when both are selected.

The journal preserves curve membership, Open/Closed and the boundary plane. It keeps the original tool side unless you set a different side under TANTO. A user-defined plane follows each translation, including Z steps. An automatic plane stays automatic. The journal reads the boundaries back from NX to verify the result.

## Model curves

1. In NX Manufacturing, select an operation in the Operation Navigator and launch **PATTERN_CURVE**. You can also choose the operation in the panel. Install it through the **NX_Update_Scripts** new-scripts filter or download the journal directly. [Journal file](../../scripts/PATTERN_CURVE.cs)
2. In **Исходная геометрия**, select **Без массива** to use only the original curves and edges. The point and count controls disappear. **Массив по X и Y** is the default. Switching back restores the points and counts you entered during this run.
3. In **Кривые и кромки**, click **Выбрать**. The panel hides while you select geometry in NX. Use **Single Curve** for an edge or curve, **Connected Curves** for a chain, **Tangent Curves** for tangent segments, **Face Edges** for the edges of a face or **Feature Curves** for feature curves. Confirm with **OK** to see the selection count. Cancel keeps the previous selection. Each disconnected contour becomes a separate boundary.
4. For **Массив по X и Y** only, enter the counts first. Each count includes the original position. **4 × 3** gives 12 positions and 11 copies of each curve. **1 × 3** needs only the origin and the next point along Y. Click **Указать начало** and follow the NX prompts for the active directions. **1 × 1** also assigns the original curves and edges without asking for an origin.
5. Leave the plane on automatic or click **Выбрать плоскость**. Select a planar face or a plane in the NX **Specify Plane** block. For an offset, open **Plane Dialog**, choose **At Distance** and set the distance. Confirm the plane and click **OK** in the selection window. You can reuse the last offset within this run. Cancel keeps the confirmed plane. **Авто** restores automatic selection.
6. Check **Part Boundaries**, **Blank Boundaries** or both. Pick **ON** or **TANTO** for each checked type. Both default to **ON**. **TANTO** shows the [tool side](#tool-side) setting. With both types enabled, the same curves are shared between Part and Blank. If the source contour is already assigned with a different position, the journal updates its position for that type.

   The counts show existing boundaries before applying changes, with or without a pattern. A contour containing three curves counts as one. **0** means the set is empty. **—** means no operation is selected, the set is unavailable or NX could not provide the count. The totals include inherited contours and those containing edges or faces, which replacement preserves.

7. To replace existing assignments, check **Удалить существующие кривые**. The text below the checkbox shows which sets will change. Only local contours made entirely of curves are removed from the selected sets. The journal preserves model geometry, inherited contours and boundaries that include faces or edges. Choosing another operation clears the checkbox.
8. Click **Заменить границы** (replace boundaries) to apply the change. With the checkbox off, **Добавить в операцию** (add to operation) keeps the existing contours. The setup panel closes and a separate report shows the number of contours removed and added for each selected set. Use **Копировать всё** to copy the report.

## Geometry and compatibility

The translation at zero-based indices `i, j` is `i × (X − origin) + j × (Y − origin)`. These are actual work-part vectors, so the pattern may be tilted or skewed. A two-dimensional grid requires two independent steps. The manual plane controls the CAM boundary plane. The two step vectors determine the positions of the model curves.

The journal accepts edges, curves and sketch segments in the work part. Edges from assembly occurrences are outside the selection scope. It reads boundary support from the selected operation's NX editor. PLANAR_MILL and PLANAR_PROFILING expose both Part and Blank. Some templates, including FACE_MILLING_MANUAL, expose only Blank. Each template also determines whether it accepts open boundaries.

After applying, the journal reopens the editor and checks curve membership, Open/Closed, ON/TANTO, the requested tool side and the selected manual plane. When appending, a matching source contour counts as already assigned. If NX rejects a boundary or loses a contour that should have been kept, the journal rolls back the run and checks the result. One **Ctrl+Z** undoes the entire addition or replacement.

The settings panels and report require the x64 Microsoft Edge WebView2 Runtime. The HTML and report are served from memory. The journal uses the NX-supplied loader when available and otherwise the verified loader shared with Export DXF. The WebView2 profile is shared with Export DXF. The launcher, setup panel and report remember their own sizes.
