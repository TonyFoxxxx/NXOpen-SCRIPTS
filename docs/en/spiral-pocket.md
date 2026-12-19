# Spiral pocket milling

[Русский](../spiral-pocket.md) | **English** · [Journal](../../scripts/NX_Spiral_Pocket.cs) · [All scripts](../../README.en.md)

## Latest release

**V1.03 · 2026-12-19 · Test release for Designcenter 2606 on Windows.**

Create Operation now offers `QM_SPIRAL → SPIRAL_POCKET` based on `MILL_USER`. The operation stores its parameters in the part and supports Generate. **Part Boundaries belongs to the parent MILL_BND geometry group.** Edit the boundaries in that group. The MILL_USER dialog has no separate Part Boundaries selector.

### Connect the operation

1. Open a metric CAM part in Manufacturing. Make it both the work and display part. The `mill_planar` and `generic_motion / MILL_USER` templates must be available. The included unsigned DLL requires an NX Open Author license.
2. Install V1.03 with the updater or download `NX_Spiral_Pocket.cs`. Run it once per NX session through Journal → Play before creating, editing or regenerating a spiral operation. Clear the navigator selection to register the template without opening the editor.
3. On first use the journal places `QMSpiral103.dll` in `%LOCALAPPDATA%\QMilling\NX2606\SpiralPocket\V1.03`. NX briefly opens a new blank part, creates `QM_SPIRAL.prt` in that directory and returns to the original part. Only the template is saved. Template and DLL registration are process-local. Install and run the journal on each workstation that will regenerate operations.
4. Older GENERIC_MOTION snapshots stay locked. To regenerate a legacy pocket, create a new SPIRAL_POCKET. Exclude the duplicate path from the NC program.

## Select the pocket with Part Boundaries

1. Choose **Create Geometry → mill_planar → MILL_BND** under the intended MCS. Its +Z direction must point out of the pocket. Use separate groups for separate pockets.
2. Under **Part Boundaries** define one closed outer loop and any island loops. Use a planar face with loops or chains of complete edges and curves. Each row must form one closed loop. Use the automatic plane. All entities must share a single Z level in the local MCS.
3. Check all loops. The operation cuts inside the outer contour and excludes every inner loop, including holes. The calculation ignores loop orientation, Material Side, per-member allowances and events. Avoid trimmed selections, gaps, intersections, nested islands and multiple outer loops.
4. Confirm the group. To revise the pocket, edit **Part Boundaries** in that group. Changes affect all operations sharing the geometry.

## Create and regenerate

1. In **Create Operation**, choose **QM_SPIRAL → SPIRAL_POCKET**, the program, milling method, tool and the **MILL_BND** group as **Geometry**. Use a right-hand cylindrical flat end mill without corner radius. Diameter, handedness and cutting length are checked.
2. Open **User Parameters**. Check the group and loop count. For floor boundaries leave **Дно Z, MCS** (Floor Z) blank. **По контуру** restores this default. For top edges type the floor Z explicitly. With top Z10 and floor Z6, enter 6 for the floor and 4 mm for depth. **Верх по точке…** (Top by point) computes depth once. Recheck it if the model changes.
3. Set the pattern, milling direction, XY stepover in mm or percent of diameter, Z step, rounding, allowances and clearance. A 25% D stepover changes from 2.5 to 2 mm when switching from Ø10 to Ø8. Floor stock raises the last level. Clearance is added above the highest of the specified top, boundary Z and bounding boxes of bodies linked by edges, as measured in MCS. With standalone curves the surrounding body height is unknown.
4. Choose entry type and location, RPM, cutting feed and entry feed. Press **Рассчитать** (Calculate). Dark blue marks the tool centre path, light blue the approximate swept area and orange the entry and uncovered regions including stock. Review stepover, floor Z, retract height and warnings. Entry repeats at each level.
5. Choose **Сохранить** (Save), confirm the operation dialog and run **Generate**. Settings are operation attributes. Save your part normally. After changing MCS, tool, boundaries or model, check the entry and levels and regenerate. A failed generation may leave an old path marked **Regen**. Never post that path.
6. Alternatively select a populated **MILL_BND** in the navigator, run the journal and use **Создать операцию** (Create operation) after calculating. Select an existing **SPIRAL_POCKET** and use **Пересчитать** (Recalculate) to update it in place. The direct journal route checks moves, coordinates, feeds and arcs against the plan. Use Undo to revert.

## Entry

| Method | Meaning of **Точка в NX…** (Pick point) | Parameters |
| --- | --- | --- |
| Винтовое (Helical) | Helix centre. The first tool centre position is offset along the azimuth by the helix radius. | Tool centre radius strictly between 0 and D/2, ramp angle and azimuth. Turn count rounds up. |
| Наклонное · зигзаг (Ramp) | Start of the ramp. The cutter descends in both directions. | Stroke length, ramp angle and azimuth. |
| Вертикальное (Plunge) | Axial entry position. | Verify that the tool can plunge or that there is a suitable pilot hole. |

The journal takes XY in the selected MCS and ignores the entry point's height. Azimuth runs from +X towards +Y. **Авто** (Auto) clears a manual pick. The journal uses the centre for simple shapes and searches for free space in more complex pockets. An invalid manual point produces an error. The check covers the entire helix or ramp, including cutter radius and wall stock.

## Patterns and transitions

- **Circle.** Radius increases linearly with angle. Short line segments approximate the Archimedean spiral, blending into the outer circle.
- **Square and rectangle.** Turns follow the orientation of the sides. Lines and tangent arcs form the inner turns. **R в XY** specifies a tool centre radius. Wall shape, tool radius and stock determine the perimeter pass. Large corner radii can trigger the general contour method.
- **По контуру с островками** (Contour with islands). The journal computes offsets for L-shaped and other irregular pockets. It blends compatible turns into spirals. Branches can produce individual loops and multiple sections with cutting-feed links. If no feasible link exists, calculation stops. Links can cross uncut stock.
- **Скругления** (Corner rounding). Adaptive mode may reduce the radius. Fixed mode checks the main internal turns. If the radius does not fit, change the value or mode. Links and approximated curves can use a different radius. **Обход стенки в конце** (Final wall pass) adds a perimeter pass where a spiral reaches the wall. Turning it off may leave stock.

## Limits and verification

The input stepover limit is 80% D. The rectangular pattern caps it at 66% D and the general contour method at 40% D. The Z level limit is 1,000. Very large or finely detailed shapes can exceed calculation limits. A numerical margin adds 0.005 mm on simple shapes or at least 0.014 mm for grid-based contours. Expect residual stock in sharp corners and narrow passages. Check remaining material even with zero allowance.

Use flat floors with vertical walls only. The preview does not simulate 3D stock removal, overhangs, holders or fixtures. Before posting, run Verify with the actual stock and check entries, links, retracts, remaining material, workholding and output from your machine postprocessor.

Isolated NX 2606 tests covered a circle, square, rectangle, L-shaped pocket with rotated MCS, a pocket with an island, output from `3_Axis_Fanuc`, boundary and tool changes, reopening and in-place regeneration. Dialog checks were automated. Test the actual User Parameters click in interactive NX on your workstation. **Отчёт…** (Report) displays diagnostics that can be copied on request.

### Developer build

The journal contains the source and an embedded unsigned library. Compile as a library defining `SPIRAL_MODULE`, referencing NXOpen, NXOpen.UF, NXOpenUI and NXOpen.Utilities from NX 2606. When shipping a new library, update the Base64 data and SHA-256 in SPPayload. Distribution to workstations without an Author license requires an authorized developer to sign the library using NX Open tools.
