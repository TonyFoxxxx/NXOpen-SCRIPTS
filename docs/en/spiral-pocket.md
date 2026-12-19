# Spiral pocket milling

[Русский](../spiral-pocket.md) | **English** · [Journal](../../scripts/NX_Spiral_Pocket.cs) · [All scripts](../../README.en.md)

## Latest release

**V1.05 · 2026-12-20 · Test release for Designcenter 2606 on Windows.**

The spiral editor opens with **Part Boundaries** set to either an automatic or a user-defined plane parallel to MCS XY. A parallel offset changes the boundary level. **Specify Floor** controls the bottom independently. Retracts account for both the source geometry and the boundary plane.

### Which Cut Pattern to use

- In **Main** keep **Cut Pattern → Follow Part** and **Cut Depth → Floor Only**. The standard PLANAR_MILL menu stays unchanged. **Helical** selects a different NX pattern. If a different method reaches the spiral module, it rejects the calculation and requests Follow Part.
- In the spiral editor, **Cut Pattern · спираль → Spiral Pocket · Авто** selects an algorithm based on the geometry. Use the same list to force a circle, rectangle or general contour. Set the XY stepover and entry type in this editor.

### Upgrading from V1.04

Save your work, restart NX, then run V1.05 with no navigator selection. Reuse the existing SPIRAL_POCKET and press **Generate**. To review saved settings, select the operation in the navigator and run the journal again.

## Upgrading from V1.03

If the startup message directs you to **Create Geometry → MILL_BND**, check the version in the title. Update `NX_Spiral_Pocket.cs` through the updater, save your work and restart NX. The previous template with the same name stays in memory until the session ends.

Create a **new operation** from V1.05. Existing MILL_USER operations keep their group boundaries and their original handler remains available. The journal does not convert operations automatically.

## Connect the operation

1. Open a metric CAM part in Manufacturing with the same work and displayed part. This version requires the `mill_planar` template and an NX Open Author license to load the unsigned DLL.
2. Use **Journal → Play** in **each NX session** before generating a spiral. Clear the navigator selection to register the template without opening the editor. Look for V1.05 in the title.
3. The first run creates `QMSpiral105.dll` and `QM_SPIRAL.prt` under `%LOCALAPPDATA%\QMilling\NX2606\SpiralPocket\V1.05`. Registration is local to the current NX process. The journal leaves Siemens files unchanged and does not save your work part.

## Create the operation

1. Choose **Create Operation → QM_SPIRAL → SPIRAL_POCKET**. Assign a program, milling method, cutter and geometry with an MCS. You can use the MCS directly. The +Z axis must point out of the pocket. Use a right-hand cylindrical flat end mill with zero corner radius.
2. Open **Part Boundaries** in the operation. Select a planar floor face with loops or define one outer loop and islands from complete edges or curves. Put one closed loop in each row. Each source loop must be planar and parallel to MCS XY. Use the automatic plane or a user-defined plane parallel to it. All resulting boundary levels must agree within 0.001 mm.
3. Select **Material Side → Inside** for the outer loop. Leave **Blank Boundaries** empty. Retain **Follow Part**, **Floor Only** and `PostToolPathExit = QM_SPIRAL_PLANAR`. Material side affects the underlying PLANAR_MILL calculation. The spiral uses loop containment and excludes all inner loops, including holes.
4. Select **Floor** on the pocket bottom parallel to MCS XY. The boundaries may be at the top edges. Avoid open chains, trimmed items, intersecting or touching loops, nested islands and multiple outer loops. The spiral calculation ignores per-item commands and allowances.
5. Press **Generate**. The first interactive generation is designed to open the spiral editor. You can also confirm the operation, select it in the navigator and run the journal. Use that method to reopen the settings or pick points on the model.

## Configure and regenerate

1. Check the loop count and the MCS Z of the floor. Enter depth from the top to Floor. For a top of Z10 and a floor of Z6 enter 4 mm. The navigator editor offers **Верх по точке…** (Pick top). It calculates depth once. Recheck it after changes to model heights.
2. Set the pattern, direction, XY stepover in mm or percent of diameter, Z step, rounding, stock and clearance. With a 30% setting, replacing Ø10 with Ø8 changes stepover from 3 to 2.4 mm. Bottom stock raises the last pass. Clearance is measured above the highest of the specified top, source curve or edge heights, boundary plane levels and bounds of bodies owning the selected edges. Standalone curves provide no surrounding body heights.
3. Choose the entry method and location, spindle speed, cutting feed and entry feed. The spiral uses these values, steps and stock from its editor. Native PLANAR_MILL fields do not override them.
4. Press **Рассчитать** (Calculate). Blue shows the centreline, cyan estimates cutter coverage and orange marks entry and uncovered areas. Check levels, stepover and residual stock. For errors use **Отчёт… → Копировать всё** (Report → Copy all).
5. Press **Построить спираль** (Build spiral) at first Generate or **Пересчитать** (Regenerate) in the navigator editor. The module checks motion types, coordinates, arcs, spindle speed and feeds against the calculation. Settings are stored in operation attributes. Use NX Save to save the part.
6. After changing boundaries, floor, MCS or tool, review depth and entry and use **Generate**. Batch generation requires settings saved in advance.

**Inspect the actual path before posting.** Even an empty path can have Repost status. A missing DLL or modified base settings can leave an empty path or a standard PLANAR_MILL path. Do not post after an error or cancellation. Check registration, select the operation and run the journal to regenerate it. Make sure the path is a spiral with the expected levels.

## Entry

Leave both X and Y empty for automatic placement or enter both in MCS coordinates. To pick on the model, select the operation in the navigator and run the journal. During Generate use coordinates or **Авто** (Auto). Each level includes an entry.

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

Isolated NX 2606 tests covered automatic and explicitly offset planes on five shapes, including an L with a rotated MCS and a rectangle with an island. Checks included regeneration, curve edits, Floor and tool changes, reopening V1.04 and V1.03 samples in fresh processes, and recovery from a tilted plane and Zig. The tests sampled coordinates from ten `3_Axis_Fanuc` programs against the test contours. The editor was exercised with simulated input. Manual interaction in NX and machine trials remain untested.

### Developer build

The journal contains the source and an embedded unsigned library. Compile as a library defining `SPIRAL_MODULE`, referencing NXOpen, NXOpen.UF, NXOpenUI and NXOpen.Utilities from NX 2606. When shipping a new library, update the Base64 data and SHA-256 in SPPayload. Distribution to workstations without an Author license requires an authorized developer to sign the library using NX Open tools.
