# Spiral pocket milling

[Русский](../spiral-pocket.md) | **English** · [Journal](../../scripts/NX_Spiral_Pocket.cs) · [All scripts](../../README.en.md)

## Latest release

**V1.02 · 2026-12-19 · Test release for Designcenter 2606 on Windows.** Fixed an InvalidCastException on startup when the geometry tree includes a group outside an MCS. The dialog now opens with or without an operation selected. If the selected operation lacks a usable MCS, choose one explicitly.

The journal walks down the CAM tree and uses the closest MCS on the same branch. It omits geometry groups that have no MCS. Tests in NX 2606 covered multiple setups, a selection under a second MCS, a group directly below the root, manual selection and creation of a new operation. The toolpath calculation is unchanged.

### Arc tolerances since V1.01

New operations use 0.001 mm each for inside and outside tolerances. The journal verifies both after writing the path. This reduces the error when a postprocessor converts arcs to line segments. Recreate existing V1 operations to apply the fix.

In a test using a 60 mm diameter pocket and `3_Axis_Fanuc`, the minimum radial stock calculated from the posted coordinates changed from 0.0944 to 0.1034 mm with a 0.10 mm allowance. Other postprocessors can produce different results. Check your posted coordinates.

## Features

Select a flat floor to create an Archimedean spiral, a rectangular spiral or contour passes around islands. Choose the entry method and location before calculating the path. The dialog provides an XY preview and a report with a **Копировать всё** (Copy all) button.

## Before you start

Open Manufacturing. The metric CAM part must be both the work part and the displayed part. Provide a program, a method, a geometry group with an MCS, the `generic_motion / GENERIC_MOTION` template and a right-hand cylindrical flat end mill with zero corner radius. The journal checks diameter, spindle direction and flute length.

Select **one planar floor face** in a closed pocket with vertical walls. The selected MCS +Z axis must point out of the pocket. Every inner loop on the floor, including a hole, is excluded. The journal does not detect overhangs or changes in cross section at other heights.

## Create an operation

1. Optionally highlight one operation in the Operation Navigator. Launch the journal to preselect its available parent groups. Review the program, method, geometry and cutter in the lists. If the geometry field asks you to select an MCS, set it before picking the floor. Existing geometry groups stay unchanged.
2. Click **Выбрать дно…** (Select floor). Enter the full depth from stock top to the selected floor or click **Верх по точке…** (Pick top). Only the MCS Z of the top point is used. Re-enter depth and entry location after changing geometry.
3. Set the shape, milling direction, XY stepover in mm or percent of tool diameter, Z increment, corner treatment, stock allowances and clearance. A 25% D stepover spaces turns a quarter of a diameter apart. Floor stock raises the last level. Retract Z is the specified clearance above the higher of stock top and the selected body's bounding box in MCS.
4. Set the entry parameters, RPM, cutting feed and entry feed. Supply cutting data appropriate to the job. Each Z level has a separate entry.
5. Click **Рассчитать** (Calculate). The blue line represents the tool centre. Light blue approximates the swept width. Orange identifies the entry and areas outside the sweep, including allowances. Review the effective stepover and warnings. Recalculate after any change.
6. Click **Создать операцию** (Create operation) to add a uniquely named `SPIRAL_POCKET`. The journal reads the path back to compare movements, positions, arcs, feedrates and RPM with the plan. It locks the path and shows a report. Use Undo to reverse the change. The journal does not save the part.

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

**The toolpath is a locked snapshot.** Recreate the operation after changing the model, tool, setup or settings. Run Verify with the actual stock before posting. Inspect entry and linking moves, holder and fixture clearances, and output from the intended postprocessor. The XY preview does not simulate 3D material removal.

Batch tests in NX 2606 covered a circle, a square, a rectangle, an L-shaped pocket, a pocket with an island and output from `3_Axis_Fanuc`. Interactive mouse picking and the machine-specific post need separate verification. On calculation errors, use **Отчёт…** (Report). Diagnostics stay in memory and are copied only on request.
