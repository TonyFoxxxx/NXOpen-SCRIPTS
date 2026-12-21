# Spiral pocket milling

[Русский](../spiral-pocket.md) | **English** · [Journal](../../scripts/NX_Spiral_Pocket.cs) · [All scripts](../../README.en.md)

## Latest release

**V1.15 · 2026-12-21 · Test release for Designcenter 2606 on Windows.**

- For a circular pocket, the module writes tangent arc pairs along the XY cutting spiral. The change applies automatically when you regenerate the operation.
- Fixed the check in **Tol. & Clearance**. The module now reads both **Intol** and **Outtol**, accepts positive values such as 0.030 mm and checks that NX kept the original values when writing the path.
- **Linearize Helix** controls the helical descent only. Both positions keep arc fitting enabled on the cutting spiral.

**Updating to V1.15.** Save your work. Update the journal, clear the navigator selection, run the journal once and choose **Да** (Yes). Restart NX. Open your V1.14 operation and run **Generate**. Previously saved paths stay unchanged until you regenerate. Verify the result in NX and with your postprocessor.

## Getting started

1. Open a metric CAM part in Manufacturing with the same work and displayed part. You need the stock `mill_planar` template and an NX Open Author license to load the unsigned DLL. Save your part before installation. When loading a new event directory, the journal reloads the current CAM configuration.
2. Clear the navigator selection and run `NX_Spiral_Pocket.cs` via **Journal → Play**. Choose **Да** (Yes) to enable automatic loading. Save your work and restart NX. If you use a launcher that stays open, restart it as well. If the change is still missing, sign out of Windows and sign in again.
3. Choose **Create Operation → QM_SPIRAL → SPIRAL_POCKET**. Set the program, method, tool and MCS. +Z must point out of the pocket. Use a right-hand, flat, cylindrical end mill without a corner radius.
4. In **Specify Part Boundaries**, select the top edges of the pocket and islands. For the outer edge, use **Boundary Type → Closed** and **Tool Side → Inside**. With **Plane → Specify**, set the boundary plane at the top of the cut. Alternatively, select a floor face with loops and set the same top plane. Regardless of the side setting, the spiral stays inside the outer loop and excludes all inner loops. Leave **Check** and **Trim Boundaries** empty. Use **Blank Boundaries** only for entry through an existing hole.
5. Set the bottom in **Specify Floor**. Review feeds, spindle speed, entry and clearance. Keep **Follow Periphery** in the stock **Main → Cut Pattern** list, set **Pattern Direction** and review the checkboxes in **Main → Start Events**. Keep `PostToolPathExit = QM_SPIRAL_PLANAR`. Click **Generate** and verify the result in NX.

## Managing automatic loading

- **One session only.** Choose **Нет** (No) the first time you run the journal. Windows settings remain unchanged. This mode also needs the event directory.
- **Refresh.** After updating the journal or changing the original CAM template lists or events, clear the navigator selection, run the journal again and choose **Да** (Yes). Restart NX. If the previous DLL is already loaded, it will remain active until you restart.
- **Disable.** Once automatic loading is configured, run the journal again and choose **Нет** (No). The next NX session will use the original template lists. The current session and local files stay intact. Choose **Отмена** (Cancel) to leave settings unchanged.

The journal creates `QMSpiral115.dll` and `QM_SPIRAL.prt` in `%LOCALAPPDATA%\QMilling\NX2606\SpiralPocket\V1.15`. If the template in that version folder differs from the embedded file, installation stops and preserves the existing file. For automatic loading it copies the CAM template lists (`.opt`) into a local folder and adds `QM_SPIRAL` to lists containing the standard metric `mill_planar`. Siemens files remain unchanged. The journal does not save the work part. For the checkboxes, the journal copies stock `.cdl` and `.tcl` files from `MACH\resource\user_def_event` to a per-user `Events-…` subfolder and adds the `qm_spiral_settings` event to the local `ude.cdl`.

Automatic loading uses the Windows user variables `UGII_CAM_TEMPLATE_SET_DIR`, `UGII_CAM_USER_DEF_EVENT_DIR`, `QM_SPIRAL_PLANAR` and `QM_SPIRAL_POCKET`. **Other NX versions under this account will see these variables.** Tests used the stock NX 2606 configuration. Conflicting variables stop the update. A custom event directory or a nonstandard `USER_DEFINED_EVENTS` entry may stop installation in either mode. Preserve site settings and consult your CAM administrator.

The journal creates `Icons\SPIRAL_POCKET.bmp` and references it in the template's `CAM_PICTURE`. If `UGII_BITMAP_PATH` is free, the journal registers this folder for the selected loading mode. It preserves a preconfigured third-party path and removes only its own settings when disabled. The operation image shows a teal spiral and an orange disc. Its appearance in Create Operation depends on how NX loads bitmaps. The Siemens `mill_planar` icon stays unchanged.

## Operation parameters

| NX control | How the spiral uses it |
| --- | --- |
| **Part Boundaries** and **Floor** | The boundary plane defines the top of the cut. The difference between the top and bottom determines the depth. Equal levels stop generation. |
| **Stepover** | Choose **% Tool Flat** or **Constant** in mm. The default is 25% of tool diameter. Percentage stepover updates with the tool diameter. |
| **Progressive Stepover** | Gradually increases pitch from the starting side up to the **Stepover** limit. |
| **Linearize Helix** | Replaces the helical descent with short linear moves. The transition arc and cutting path stay the same. |
| **Cut Depth** | In **Constant** mode, set the Z step in **Common Depth**. A positive value sets the depth increment, initially 1 mm. Zero gives one level at the floor plus **Final Floor Stock**, as in **Floor Only**. Negative steps are invalid. |
| **Part Stock** and **Final Floor Stock** | Nonnegative side and floor allowances. The last level is raised above Floor by the floor allowance. |
| **Pattern Direction** | **Outward** is the default. **Inward** starts on the outer pass. If the control is hidden in an existing **Follow Part** operation, switch to **Follow Periphery**. Both patterns are supported. **Automatic** is unsupported. |
| **Cut Direction** | For round pockets viewed from +Z, **Climb** travels counterclockwise outward and clockwise inward. **Conventional** reverses both directions. |
| **Corner Control** | Enable smoothing and set a tool-center radius in mm or % D. The template uses 3 mm. The radius can decrease in tight areas. **None** disables extra smoothing. |
| **Feeds & Speeds** | Active clockwise RPM, **Cut** and **Engage**. Use mm/min or mm/rev. Engage also accepts % Cut. The module converts mm/rev to mm/min using the set RPM. Set a cutting feed for **Retract** when using an arc. **Departure** controls the remaining move after lifting. |
| **Clearance** | **Use Common** takes the setting from the MCS. Select **Automatic** with positive clearance or a **Plane** above the boundary and body extents, parallel to MCS XY. |
| **Retract** and **Final** | **Arc** defines an arc before lifting. The last level can use **Same as Retract** or its own arc. |

For a top at Z0 and floor at Z−5, a 1 mm step with zero floor stock gives Z−1, −2, −3, −4 and −5. A zero step with 0.2 mm of floor stock gives one level at Z−4.8. XY stepover is independent. At 25%, a 10 mm end mill gives a 2.5 mm stepover. Check that the tool and cutting conditions allow full-depth cutting.

## Circular output

For a single circular pocket without islands, **Generate** approximates the XY spiral with arcs of varying radius. The module subdivides a section if an arc pair fails the deviation or clearance check. Short straight segments may remain. Rectangles, complex boundaries and pockets with islands keep their previous cutting paths.

In **Tol. & Clearance**, set positive **Intol** and **Outtol** values in millimetres. Fitting uses 95% of the smaller value, capped at 0.030 mm and 5% of the XY stepover. For example, 0.001 and 0.030 mm together give the same fitting threshold as two values of 0.001 mm. The check applies to the reference spiral in NX. Boundary offsets and stock allowances are separate.

A postprocessor may split arcs, convert them to lines or round coordinates. Check the NC file for G2/G3 moves, verify the accuracy after rounding and run the simulation before machining. A modal command can apply to multiple blocks.

## Finding the checkboxes

1. In a new **SPIRAL_POCKET**, open **Main** and expand **Start Events** between the **Stepover** fields and **Stock**.
2. Under **Spiral Pocket**, select either or both checkboxes. Both are off by default.
3. Keep **Status = Inactive** and click **Generate**. NX stores the options in the operation and skips the event during posting. Any other status stops path generation. Keep exactly one copy of this event.

If **Main** has no such block, check the template version and create a new operation after restarting NX. In V1.12 and V1.13 operations, edit the same settings under **Tool, Prg & Machine Control → Start of Path Events → Spiral Pocket**. In V1.06–V1.11 operations, you can add the event once from the list.

## Progressive pitch for roughing

1. Select **Main → Cut Pattern → Follow Periphery**. Enable **Progressive Stepover** in the **Spiral Pocket** event.
2. Set **Stepover** and select **Outward** or **Inward**. With the checkbox on, pitch increases from the starting side. **Inward** still begins with a complete wall pass. **Cut Direction** sets the milling direction.
3. Click **Generate**. Following successful regeneration, the status line shows **Progressive XY** or **Standard XY**. Clear the checkbox to restore standard pitch.

The initial local pitch is 20% of the applicable XY limit. It increases towards that limit with distance from the starting side. For tool radius `a`, normal travel `d` and limit `s`, the local pitch is `s × (d + a/4) / (d + 5a/4)`. Pitch varies continuously on circles. Elsewhere the same calculation sets the offsets between turns. Pitch can decrease at a wall blend. The limit applies to turn spacing. Local engagement on links and in corners can be higher.

In a 60 mm pocket with a 10 mm tool and **25% Stepover**, measured turn spacing along the +X ray grew from 0.64 to 2.06 mm. Results depend on geometry. The algorithm does not calculate actual contact angle against evolving stock, modulate feed or guarantee constant load.

## Arc entry through a pre-existing hole

1. Keep the pocket perimeter and islands in **Part Boundaries**. Exclude the entry hole from that list. When selecting a floor face, review any inner loops added by NX.
2. Under **Specify Blank Boundaries**, select **one** closed circular opening, preferably its actual edge. Use **Closed** and **Outside** (material outside). Use complete circular edges or arcs in a plane parallel to MCS XY without offsets. Set a nonnegative **Blank Stock**.
3. Select **Pattern Direction → Outward**. Under **Non Cutting Moves → Engage → Open Area**, select **Engage Type → Arc**, set **Radius** in mm or % D and set **Arc Angle** between 1° and 180°. The template defaults to 20% D and 90°. Keep **Initial Open Area → Same as Default**, **Height from → Previous Level** and zero ramp and swing angles. The entry uses the **Engage** feed.
4. For automatic entry, clear **Region Start Points** and turn off **Start at Arc Center**. The tool center descends inside the hole at a distance from the rim equal to the tool radius plus **Blank Stock**, **Minimum Clearance** and a small numerical margin. For a concentric opening, the module adjusts the tangent at the start of the spiral when possible to begin the arc directly at the descent point. Otherwise, a straight lead may remain before the horizontal arc. The arc ends tangent to the first cutting move. One **Region Start Point** or **Start at Arc Center** takes priority if the tool fits inside the opening with clearance.
5. Confirm the hole already exists down to the lowest cut level. Its boundary supplies XY information only. The module neither drills the hole nor infers clear depth from a solid. It checks tool fit including stock and a 0.005 mm radial margin, descent location and arc clearance. If the lead does not fit, adjust radius, angle or start point. For solid stock clear **Blank Boundaries** and configure **Closed Area**.

With a 20 mm opening, a 10 mm tool and zero stock and clearance, the tool center descended approximately 4.994 mm from the axis of the opening. The reference is the axis of the actual opening even when it is offset. In a concentric circular pocket the spiral starts at the opening edge. An offset opening may use a tangent connection to the spiral start. A link crossing an island or a wall stops calculation.

## Entry into solid stock

Leave **Blank Boundaries** empty. Under **Non Cutting Moves → Engage**, select the method for **Closed Area**. Leave the initial entry at **Same as Default** and measure entry height from **Previous Level**. Each layer uses the same method.

| Method | Motion |
| --- | --- |
| **Helical** | Use **Helical Diameter**. Defaults are 40% D and 2°. With **Outward** a tangent arc joins the helix to the first cut. With **Inward** the helix touches the outer pass from inside the pocket. |
| **Ramp on Shape · Outward** | Set the helix diameter in **Minimum Ramp Length**, in mm or % D. With a 10 mm cutter, 10% gives a 1 mm helix and 40% gives 4 mm. The tool descends with constant pitch and diameter. At layer depth a semicircle in XY joins the first cut tangentially. |
| **Ramp on Shape · Inward** | The descent follows the outer tool-center pass offset by tool radius and stock. **Minimum Ramp Length** sets the minimum XY travel during the ramp. The tool repeats the pass in the same direction when needed. At layer depth it follows the wall and spirals inward. |
| **Plunge** | Axial entry. Check that your cutter can plunge. The module never switches from a failed helix to a plunge automatically. |

Helix diameter describes the tool-center path. It must be positive and smaller than the cutter diameter. The module calculates the revolution count from the Z drop including **Height**, the diameter and **Ramp Angle**. The starting point can rotate to preserve the slope and tangent join. The last turn may be partial. When a very short arc could disappear through coordinate rounding, the module reduces the slope slightly. For a concentric start, the transition radius is one quarter of the helix diameter.

With **Outward**, the selected point defines the helix center. For an offset point in a round pocket, the module rotates the Archimedean spiral to join the arc at the pocket center. With **Inward**, the point selects a side of the outer pass. **Ramp on Shape** starts from the nearest point on that pass and adjusts the slope to meet the first cutting point. **Helical** uses the point of tangency. If the helix or arc does not fit, reduce the diameter or move the point.

By default the post receives a helical move. If a particular post or viewer distorts the helix, enable **Linearize Helix** and regenerate. The calculated maximum chord sag in NX is 0.0005 mm. NC rounding can introduce additional error. Linearization may produce many blocks. This option has no effect on **Ramp on Shape → Inward**, **Plunge** or **Open Area → Arc**.

Select **one** point under **Region Start Points** for manual placement. Its MCS X and Y define the location. Its height has no effect on cut levels. Remove the point for automatic placement. The module checks entry clearance against walls and islands, including tool radius. **Predrill Points** are unsupported. The tested NX build rejects **Zigzag Ramp** for this operation type.

## Arc retract

1. Under **Non Cutting Moves → Retract**, select **Retract Type → Arc**. Set **Radius** in mm or % D, **Arc Angle** from 1° to 180°, and **Height**. Set a feed for **Retract** under **Feeds & Speeds**.
2. In **Final**, keep **Same as Retract** to reuse the regular retract. To use a different arc on the last level, select **Arc** and enter its parameters. Select **Lift** for a vertical retract. **Same as Engage** and **None** retain the module's vertical lift.
3. **Minimum Clearance** supports **None**, **Extend Only** and **Extend and Trim**. For a nonzero clearance the module may extend the endpoint along the tangent. **Extend and Trim** also allows a shorter arc. Check clearance, radius and angle if the retract cannot fit.
4. The XY arc stays at cutting depth. The lift at the **Retract** feed continues at least to the specified height above that level and to the top of both the part and the cut. The **Departure** feed then takes the tool to **Clearance**. A requested lift above **Clearance** stops calculation.

With a 10 mm cutter, **Radius 90% D**, **Arc Angle 90°** and **Height 50% D** give a 9 mm radius quarter circle followed by a lift of at least 5 mm.

## Geometry and limitations

- Each source loop must be planar and closed. Use whole edges or curves, one loop per row. The boundary planes and the floor must be parallel to MCS XY. Automatic and user-defined planes are supported. Projected boundary heights must agree within 0.001 mm.
- Use one outer loop. The spiral excludes all inner loops, including holes. Avoid intersecting or touching loops and nested islands. Per-item allowances and commands are ignored.
- With standard pitch, circles use an Archimedean spiral with smooth transitions. Rectangular turns follow the sides of the pocket. For L-shaped and other complex pockets, offset contours connect wherever geometry permits. Separate sections and cutting-feed links across remaining material are possible.
- The input stepover limit is 80% D. The rectangular pattern caps it at 66% D and the general contour method at 40% D. The Z level limit is 1,000. Very large or finely detailed shapes can exceed calculation limits. A numerical margin adds 0.005 mm on simple shapes or at least 0.014 mm for grid-based contours. Expect residual stock in sharp corners and narrow passages. Check remaining material even with zero allowance.
- The module controls links between passes, corner transitions and the wall pass at the start or end of each layer. Verify these motions in NX. Other settings of the underlying PLANAR_MILL operation may have no effect on the spiral. Avoid cutter compensation, 2D IPW cutting, additional passes and separate UDEs.

## Older operations

Without the **Spiral Pocket** event, V1.06–V1.10 operations keep constant pitch. V1.11 retains the previous **Follow Periphery** and **Island Cleanup** mapping. Once you add the event, **Progressive Stepover** takes precedence. If you used progressive pitch before, enable it in the event too. Check direction and entry settings before regenerating.

V1.04 and V1.05 operations with saved parameters continue to use them on **Generate**. Their older editor opens only when you run the journal separately with one such operation selected. For an unconfigured old operation, create a new one through **Create Operation**. V1.03 MILL_USER operations retain their geometry group workflow. Parameters are not transferred automatically between versions.

## Verification before posting

**Do not post after an error.** Even an empty path may show Repost. With the DLL disconnected, NX can produce an empty path or a standard PLANAR_MILL path. Check that the DLL is loaded, correct the settings and repeat **Generate**. Use **Копировать всё** (Copy all) in the error report for diagnostics.

Use NX Verify to check the spiral, cut levels, actual stock, remaining material, entries and retracts, holder and fixtures. Check the output from your machine postprocessor. Standalone curves provide no information about surrounding body heights. Only flat floors and vertical walls are supported.

Isolated NX 2606 sessions covered fresh installation and upgrade from V1.14 in a test profile, operation creation after restart, reopening the part, all four checkbox combinations and 24 edit and undo cycles. Tests included five pocket shapes, concentric and offset openings, arc retracts, all four combinations of 0.001 and 0.030 mm tolerances and the `3_Axis_Fanuc` sample post. The saved template and new operations were inspected for the **Main** layout. Tests did not cover the installed dialog in the interactive UI, switching NX applications with the dialog open, the production Windows profile, your post or the machine.

### Developer build

The journal contains the source and two embedded files. `SPLayout` contains an empty NX 2606 template with one operation and one `qm_spiral_settings` event. `SPPayload` contains the unsigned DLL. Compile as a library defining `SPIRAL_MODULE`, referencing NXOpen, NXOpen.UF, NXOpenUI and NXOpen.Utilities from NX 2606. When shipping a new library, update the Base64 data and SHA-256 in `SPPayload`. Distribution to workstations without an Author license requires an authorized developer to sign the library using NX Open tools.
