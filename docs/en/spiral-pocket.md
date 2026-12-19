# Spiral pocket milling

[Русский](../spiral-pocket.md) | **English** · [Journal](../../scripts/NX_Spiral_Pocket.cs) · [All scripts](../../README.en.md)

## Latest release

**V1.09 · 2026-12-20 · Test release for Designcenter 2606 on Windows.**

You can now set up **SPIRAL_POCKET** once for your Windows account. In subsequent NX sessions, go directly to **Manufacturing → Create Operation → QM_SPIRAL**. You can generate the spiral without running the journal again.

**For V1.06–V1.08 operations**, click **Generate** after loading the new version. Your boundary and floor selections are preserved. The V1.08 toolpath algorithm is unchanged. For V1.04 and V1.05, create a new operation to use the NX dialog for settings.

## Getting started

1. Open a metric CAM part in Manufacturing with the same work and displayed part. You need the stock `mill_planar` template and an NX Open Author license to load the unsigned DLL.
2. Clear the navigator selection and run `NX_Spiral_Pocket.cs` via **Journal → Play**. Choose **Да** (Yes) to enable automatic loading. Save your work and restart NX. If you use a launcher that stays open, restart it as well. If the change is still missing, sign out of Windows and sign in again.
3. Choose **Create Operation → QM_SPIRAL → SPIRAL_POCKET**. Set the program, method, tool and MCS. +Z must point out of the pocket. Use a right-hand, flat, cylindrical end mill without a corner radius.
4. In **Specify Part Boundaries**, select the top edges of the pocket and islands. For the outer edge, use **Boundary Type → Closed** and **Tool Side → Inside**. With **Plane → Specify**, set the boundary plane at the top of the cut. Alternatively, select a floor face with loops and set the same top plane. Regardless of the side setting, the spiral stays inside the outer loop and excludes all inner loops. Leave **Blank**, **Check** and **Trim Boundaries** empty.
5. Set the bottom in **Specify Floor**. Review feeds, spindle speed, entry and clearance. Keep **Cut Pattern → Follow Part** and `PostToolPathExit = QM_SPIRAL_PLANAR`. Click **Generate** and verify the result in NX.

## Managing automatic loading

- **One session only.** Choose **Нет** (No) the first time you run the journal. This option is useful if you run several versions of NX or a custom CAM configuration.
- **Refresh.** After updating the journal or changing the original CAM template lists, clear the navigator selection, run the journal again and choose **Да** (Yes). Restart NX. If the previous DLL is already loaded, it will remain active until you restart.
- **Disable.** Once automatic loading is configured, run the journal again and choose **Нет** (No). The next NX session will use the original template lists. The current session and local files stay intact. Choose **Отмена** (Cancel) to leave settings unchanged.

The journal creates `QMSpiral109.dll` and `QM_SPIRAL.prt` in `%LOCALAPPDATA%\QMilling\NX2606\SpiralPocket\V1.09`. For automatic loading it copies the CAM template lists (`.opt`) into a local folder and adds `QM_SPIRAL` to lists containing the standard metric `mill_planar`. Siemens files remain unchanged. The journal does not save the work part.

Choosing **Да** sets the Windows user variables `UGII_CAM_TEMPLATE_SET_DIR`, `QM_SPIRAL_PLANAR` and `QM_SPIRAL_POCKET`. **Other NX versions under this account will also see these variables.** Automatic loading is intended for the standard NX 2606 CAM configuration. The journal refuses to overwrite conflicting settings. In that case, choose the single-session option.

## Operation parameters

| NX control | How the spiral uses it |
| --- | --- |
| **Part Boundaries** and **Floor** | The boundary plane defines the top of the cut. The difference between the top and bottom determines the depth. Equal levels stop generation. |
| **Stepover** | Choose **% Tool Flat** or **Constant** in mm. The default is 25% of tool diameter. Percentage stepover updates with the tool diameter. |
| **Cut Depth** | In **Constant** mode, set the Z step in **Common Depth**. A positive value sets the depth increment, initially 1 mm. Zero gives one level at the floor plus **Final Floor Stock**, as in **Floor Only**. Negative steps are invalid. |
| **Part Stock** and **Final Floor Stock** | Nonnegative side and floor allowances. The last level is raised above Floor by the floor allowance. |
| **Cut Direction** | **Climb** or **Conventional**. |
| **Corner Control** | Enable smoothing and set a tool-center radius in mm or % D. The template uses 3 mm. The radius can decrease in tight areas. **None** disables extra smoothing. |
| **Feeds & Speeds** | Active clockwise RPM, **Cut** and **Engage**. Use mm/min or mm/rev. Engage also accepts % Cut. The module converts mm/rev to mm/min using the set RPM. Approach and retract use the selected feeds or Rapid. |
| **Clearance** | **Use Common** takes the setting from the MCS. Select **Automatic** with positive clearance or a **Plane** above the boundary and body extents, parallel to MCS XY. |

For a top at Z0 and floor at Z−5, a 1 mm step with zero floor stock gives Z−1, −2, −3, −4 and −5. A zero step with 0.2 mm of floor stock gives one level at Z−4.8. XY stepover is independent. At 25%, a 10 mm end mill gives a 2.5 mm stepover. Check that the tool and cutting conditions allow full-depth cutting.

## Entry

Under **Non Cutting Moves → Engage**, select the method for **Closed Area**. Leave the initial entry at **Same as Default** and measure entry height from **Previous Level**. Each layer uses the same method.

| Method | Motion |
| --- | --- |
| **Helical** | Set the helix **diameter** of the tool center and the ramp angle. The diameter must be positive and less than D. Defaults are 40% D and 2°. The selected point defines the helix center. The first move is offset by the helix radius along MCS +X. |
| **Ramp on Shape** | Set the descent angle. The cutter spirals inward with the winding set by **Climb** or **Conventional**. The last segment aligns with the first cutting tangent. On every level, the descent ends exactly at the first cutting point. |
| **Plunge** | Axial entry. Check that your cutter can plunge. The module never switches from a failed helix to a plunge automatically. |

For **Ramp on Shape**, **Region Start Points** sets the XY end of the descent. The approach begins on the outer turn, offset from that point. Radius and turn count depend on the height change, angle, XY stepover and clearance to walls and islands. If the ramp cannot fit, generation stops. Move the point farther from the boundary or adjust the entry parameters.

Select **one** point under **Region Start Points** for manual placement. Its MCS X and Y define the location. Its height has no effect on cut levels. Remove the point for automatic placement. The module checks entry clearance against walls and islands, including tool radius. **Predrill Points** are unsupported. The tested NX build rejects **Zigzag Ramp** for this operation type.

## Geometry and limitations

- Each source loop must be planar and closed. Use whole edges or curves, one loop per row. The boundary planes and the floor must be parallel to MCS XY. Automatic and user-defined planes are supported. Projected boundary heights must agree within 0.001 mm.
- Use one outer loop. The spiral excludes all inner loops, including holes. Avoid intersecting or touching loops and nested islands. Per-item allowances and commands are ignored.
- Circles use a linear approximation of an Archimedean spiral. Rectangular turns follow the sides of the pocket. For L-shaped and other complex pockets, offset contours connect wherever geometry permits. Separate sections and cutting-feed links across remaining material are possible.
- The input stepover limit is 80% D. The rectangular pattern caps it at 66% D and the general contour method at 40% D. The Z level limit is 1,000. Very large or finely detailed shapes can exceed calculation limits. A numerical margin adds 0.005 mm on simple shapes or at least 0.014 mm for grid-based contours. Expect residual stock in sharp corners and narrow passages. Check remaining material even with zero allowance.
- The module controls links between passes, vertical retracts, corner transitions and the final wall pass. Verify these motions in NX. Other settings of the underlying PLANAR_MILL operation may have no effect on the spiral. Avoid cutter compensation, 2D IPW cutting, additional passes and separate UDEs. Keep the template tolerances at 0.001 mm.

## Older operations

V1.04 and V1.05 operations with saved parameters continue to use them on **Generate**. Their older editor opens only when you run the journal separately with one such operation selected. For an unconfigured old operation, create a new one through **Create Operation**. V1.03 MILL_USER operations retain their geometry group workflow. Parameters are not transferred automatically between versions.

## Verification before posting

**Do not post after an error.** Even an empty path may show Repost. With the DLL disconnected, NX can produce an empty path or a standard PLANAR_MILL path. Check that the DLL is loaded, correct the settings and repeat **Generate**. Use **Копировать всё** (Copy all) in the error report for diagnostics.

Use NX Verify to check the spiral, cut levels, actual stock, remaining material, entries and retracts, holder and fixtures. Check the output from your machine postprocessor. Standalone curves provide no information about surrounding body heights. Only flat floors and vertical walls are supported.

In isolated NX 2606 sessions we created the operation, then reopened the saved test part in a new session without running the journal. Each of two **Generate** calls per session produced 4,073 moves. We used an isolated process environment and simulated the Windows account writes. We did not test real account changes, manual interaction with the connection dialog or machine operation.

### Developer build

The journal contains the source and an embedded unsigned library. Compile as a library defining `SPIRAL_MODULE`, referencing NXOpen, NXOpen.UF, NXOpenUI and NXOpen.Utilities from NX 2606. When shipping a new library, update the Base64 data and SHA-256 in SPPayload. Distribution to workstations without an Author license requires an authorized developer to sign the library using NX Open tools.
