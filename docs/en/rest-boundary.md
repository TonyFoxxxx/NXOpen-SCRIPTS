# REST_BOUNDARY

[Русский](../rest-boundary.md) | **English**

## Latest release

**V1.01 · 2026-12-24.** [REST_BOUNDARY.cs](../../scripts/REST_BOUNDARY.cs) outlines selected areas of excess material by comparing the IPW after an operation with the nominal Part. Optional smoothing creates a closed NX spline. The search checks four points per XY cell, then joins regions across strips before filtering by area.

## Outline stock left by a D6 R0.5 cutter

1. Open **Manufacturing** in NX 2606 on Windows. Use the same work and display part. Check that **Part Geometry** contains the intended solid bodies and that the toolpath is current.
2. Select one operation in **Operation Navigator**. If the cutter ran several operations, select the last operation whose result you need. Update the IPW with **Show 3D**.
3. Run **REST_BOUNDARY.cs**. Select an IPW source and coordinate system. Align +Z with the fixed tool axis.
4. Start with the **0.5 mm** outward offset and click **Рассчитать** (Calculate). To reduce the margin, choose **Назад** (Back) and decrease the offset.
5. Blue shows remaining stock. Orange marks selected boundaries. Use the mouse wheel to zoom and click the area near the boss. A single region is selected automatically.
6. Click **Создать кривые** (Create curves). Assign the spline or chain to the cleanup operation, for example in **Trim Boundaries**. Check the cutting side, tool position and simulation in **Verify**.

## IPW source

**После операции · автоматически** (Automatic) calls `Show3dWorkpiece` and `CreateFacetBodyForShow3d` for the selected operation. The NX 2606 batch session returned error 1990054 for this request. Interactive retrieval still needs verification.

**Saved body selection** was tested in NX 2606. If NX cannot return the IPW, simulate through the selected operation and create a facet body using **Verify → 3D Dynamic → IPW → Create**. Select the same operation again, run the journal and choose that body under **Источник IPW**. Give the body a distinct name if several are present. Confirm that it matches the correct setup and operation.

## Settings

| Parameter | Default | Effect |
|---|---|---|
| +Z projection | Operation MCS | The current WCS is also available if its +Z follows the tool axis. |
| Stock threshold | 0.02 mm | Deviations at or below the threshold are ignored. |
| Outward offset | 0.5 mm | Adds clearance around each region. Overlapping offsets merge. Interior loops remain if the opening survives the offset. |
| XY grid step | 0.05 mm | The search pitch is half the setting on both axes (0.025 mm by default). Halving this setting checks roughly four times as many samples. |
| Minimum area | 0.05 mm² | Filters small regions. |
| Contour Z | Blank | Uses the top of Part in the chosen frame unless a height is entered. |
| Smoothing | On | Use a closed quadratic spline with a smooth seam. Clear the checkbox to create line chains. |

## Validation and limits

Tests in NX 2606 covered selecting a region, closed chains, Undo and reopening a saved copy of a sample part. The journal leaves the operation intact and does not save the part. One **Undo** removes all the curves from a run.

The offset is applied before smoothing. The journal checks the curve orientation, intersections and the clearance between neighboring loops. Very small, complex or closely spaced loops may remain line chains. The preview reports the number of splines and line segments. One run can create up to 25,000 curves.

Only upper surfaces in the common XY projection are compared. Hidden undercuts remain outside the search. Results depend on the input mesh. The search limit is one billion samples and 400,000 points along each axis. A 420 × 280 mm synthetic test passed with a 0.05 mm XY step. This is a test case, not a guaranteed accuracy rating.
