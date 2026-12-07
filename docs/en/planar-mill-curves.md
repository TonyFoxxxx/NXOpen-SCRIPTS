# Engraving centerlines for PLANAR_MILL

[Русский](../planar-mill-curves.md) | **English**

## Latest release

**V1.25 · 2026-12-07**

At a widened bend such as the foot of a 2, the journal measures the diagonal and base widths separately before they enter the bend. It offsets each straight inner wall by half its local stroke width. The two axis lines meet at the same angle as the walls.

The measured walls must meet at a real inside corner. Both straight flanks need a stable width and the outside wall must describe a single convex turn. The correction replaces only the local bend between those straight runs. When recovering a missing terminal run, the journal also identifies its full wall and cap and applies the usual half-width setback. Where the outline is ambiguous, the previous reconstruction applies. The report shows the number of corrected bends under **Углов по смещению стенок**.

On 491 previously accepted outlines, V1.24 and V1.25 produced identical curve coordinates, member order, Open/Closed types and junction gaps. The same four outlines were rejected by both versions. [Compare the same traced bend in V1.24 and V1.25](../images/engraving-offset-corner-v125.png).

V1.25 source SHA-256 is `5919b56c687dad27a754404b67daefa3697f7ec1f9f9946f4f6c629d13b69a90`.

### Sharp joints and circular arcs (V1.24)

The journal measures the direction of a nearly straight flank over a distance proportional to the stroke width. Where both pairs of walls support a sharp joint, their centerlines meet at their intersection. Genuine fillets retain their tangency. The final chain is checked against the original outline.

For two joined bowls the journal locates both junctions on the outer wall and follows each arc between them. The radial tolerance covers entire wall segments, including their interiors. Small differences in wall arclength can now coexist with a recognized circular shape.

If a curve still looks faceted when zoomed in, the completion report offers **Сгладить показ** (smooth display). It tightens the curve display tolerance and redraws the whole work part. The button appears when the work part is displayed and its current display tolerance can be tightened. Choose **Закрыть** (close) to keep the current preference. The line, arc and spline counts in the report describe the geometry sent to Part Boundaries.

On a 3 mm traced 2, V1.23 produced two open chains. V1.24 produced a single open chain with a vertex at the intersection of the two strokes. On the traced 8 at the same height, the curve count fell from 28 to 8. The output contains two long native circular arcs and six splines through the remaining transitions. [Compare the V1.23 and V1.24 centerlines](../images/engraving-corner-arcs-v124.png).

V1.24 source SHA-256 is `abdb0077409ab13a5d092a9e695ca861a93b1824acde53dd2fa2fd5fa6480bd8`.

### Reconstructing axes from both walls (V1.23)

The journal follows both walls along a complete open stroke or independent loop. Straight runs and circular turns become native NX lines and arcs. The same geometry rules apply to digits, letters and symbols at any rotation.

Two arcs that change curvature direction are checked for a common tangent. A standalone oval ring is checked over a full turn and represented by a closed chain of smooth cubics. For two joined round bowls the journal verifies both holes and the entire outer wall, then constructs their long arcs and shoulders leading to the bridge. Short serifs, sharp vertices and real branches participate in the choice of geometry.

Where the walls support only part of an outline, the journal reconstructs the medial branches and looks for supported circular sections along each one. Splines follow sections of varying curvature. Free ends retain their half-width setback. Independent loops use Closed and open chains use Open.

The Russian NX report row **“Прямых — …, дуг — …, сплайнов — …”** counts the lines, arcs and splines created. The next row counts connected regions reconstructed entirely from their walls, with locally recognized arcs, or from the medial axis. D/2 dot circles have their own count.

On model profiles with known axes, the curve count fell from 9 to 3 on the 2, from 10 to 5 on the 5 and from 36 to 7 on the 8. The numbers in the figure count NX objects and the dots mark their endpoints. Separate outlines traced from the screenshot walls of the 2 and 5 used wall reconstruction at all three test heights of 1.5, 3 and 6 mm. [Compare V1.22 and V1.23 on model profiles for 2, 5 and 8](../images/engraving-wall-profiles-v123.png).

V1.23 source SHA-256 is `0f41ac93806f338cfaa48eade076ffc1b1c46a085119eae95b09ae8a127d5ac9`.

### Circular return on a 6 (V1.22)

Fixed a spike where the straight stem of a 6 meets a nearly circular bowl. The journal builds one **Open** boundary from a line and a tangent circular arc. The returning end stops short of the stem.

The journal finds the stem axis from the midpoints of two wall cross-sections and uses the hole center to locate tangency. It checks the entire inner wall, exposed outer arc and both stem flanks. A font outline may deviate from these walls by up to 2.5% of the full measured stroke width. The end cap has a separate shape check. A distinct protrusion, an offset hole or an extra branch calls for reconstruction from the original outline.

The Russian report entry **“Круговых возвратов (прямая + дуга, Open)”** counts these passes. A single selected 6 should show 1. The free end starts half a stroke width back from the cap. The target return clearance is 0.02 mm. [Compare V1.21 and V1.22 on the same profile](../images/engraving-six-v122.png).

V1.22 source SHA-256 is `03d91baa6c70c83e7136bdfbf078a499d796b3ebc3cf81acc78d90cfcda0c448`.

### Axis fitting and elliptical bowls (V1.21)

The fitted curve stays within 0.002 mm of the reconstructed polyline along its entire length. Thin sections have a tighter limit of 5% of the local stroke width. A confirmed elliptical bowl and its tangent stem form one **Open** pass.

The journal measures cross-sections between the walls. An off-center sample is corrected when both walls also support the stroke on either side of that sample. The journal then bounds the whole spline on each interval and splits it into shorter curves where needed. For the 5% limit it takes twice the smallest distance from the reference segment to the nearest wall as the local width. At broad junctions, the position of the reference line itself depends on which walls establish the continuation.

For an elliptical bowl the journal checks the inner contour, the exposed outer arc, both sides of the straight stem and the physical cap. The stem starts half its local width back from the cap. Return clearance is measured to the straight stem in the part plane. The target is 0.02 mm, with the existing 0.01, 0.005 and 0.004 mm options for tight junctions.

V1.21 source SHA-256 is `47db69345d36eb629bcc1b722a8d1dcf43b5aa8ab2f95a7b961606cd64bed556`.

### Circular bowl with a tangent stem (V1.20)

On a circular 6, the straight stem joins the bowl tangentially. The journal adds one **Open** Part Boundary starting at the free end of the stem. The returning arc stops short of the stem.

The journal checks the circular inner wall, the concentric exposed outer arc, both straight stem walls and the end cap. The centerline follows the middle radius. NX receives one line and one circular arc. The return clearance is the shortest distance to the straight stem. The target is 0.02 mm, with the existing 0.01, 0.005 and 0.004 mm options for a tight junction. The free stem end retains its half-local-width setback.

V1.20 source SHA-256 is `ae7bd698c9d01fc1594935d03f15bc166943f1a83ea69ec3ee0ed556d7f06805`.

### Rounded terminals (V1.19)

A rounded tip on a digit such as 2 could split one centerline into two branches and stop the setback calculation. V1.19 uses the face outline to identify branches that belong to one cap. The free end sits half the local stroke width from the cap.

On a curved stroke the terminal direction uses adjacent points of the centerline up to the nearest corner or junction. If a measured pair of walls on a short arm produced only one junction point in the straight-wall reconstruction, the journal traces the medial axis of the complete face. A straight outer wall across a T-junction carries a thin serif through to the center of its stem.

V1.19 source SHA-256 is `78efe5caa3110c6f94c1ca89c7aaa6de15f9a087c55ecfa069e3bea2dbc00b63`.

### Startup after an NX interrupt (V1.18)

An NX interrupt during startup now opens a Windows **Retry / Cancel** dialog. Retry acknowledges the interrupt and reads the work part once more. Cancel ends the journal before any CAM edit.

The interruption report names the NX call and includes the error code when NX supplies one. The dialog shows the full path to a diagnostic file in `%TEMP%\NXOpen-SCRIPTS\engraving`. A second interruption ends the attempt and displays its cause. An interruption during editing rolls back that run. If the NX report window fails, a Windows dialog shows the original report.

V1.18 source SHA-256 is `05355bc3f2fa5d50799292b41571b4a645be5e72a9c782f258d3d82fc41a809d`.

Source and working filename remain [NX_PlanarMill_Select_Curves.cs](../../scripts/NX_PlanarMill_Select_Curves.cs). Existing buttons need no change. The updater entry is now **«Оси гравировки для PLANAR_MILL»**. No Windows font or original text is required.

## Workflow

1. Open the CAM work part. The engraving must have selectable planar bottom faces.
2. To append to an existing PLANAR_MILL, close its editor and select just that operation in Operation Navigator. To create an operation, clear the selection. A single selected program, method, tool or MCS can supply that group in the creation dialog. A mixed selection, multiple nodes or an incompatible operation stops the journal.
3. Run `NX_PlanarMill_Select_Curves.cs`. For a new operation, confirm the four parents. The journal preselects a uniquely named `BALL_D1_HVOST_D2`. If it is missing or the name is ambiguous, choose an existing tool. Cancel or Escape closes the dialog.
4. Select the coplanar bottom faces of the letters and dots. Leave out groove walls, solid islands and the front face of the part.
5. Confirm the faces. The journal creates curves in the work part and adds a local Part Boundary for each chain. If the operation name is in use, NX receives the next available name, such as `GRAVIROVKA_1`.
6. Open a newly created operation and **select Floor yourself**. Check the MCS clearance, tool and cut levels, then calculate and verify the toolpath in NX when ready. Ctrl+Z undoes the complete journal edit.

For assembly components, the CAM part must be both the work part and the displayed part. Component and CAM-part length units must match. Component placement is applied when reading geometry.

## Settings of a new operation

| Setting | Value or source |
| --- | --- |
| Template and cutting | `mill_planar / PLANAR_MILL`, Profile, Climb, Constant levels, Top Off Critical Depths enabled, zero additional passes. The operation description, post-toolpath exit and both start/end UDE sets are empty. |
| Feed and speed | 350 mm/min and 7000 rpm. With the reference tool name, 0.025 mm/tooth and 21.991148575128552 m/min. A replacement tool uses NX feed/speed recalculation from the cutting feed and rpm. |
| Tolerances and stock | Local UF Boundary Tolerances of 0.03/0.03 mm. Cut tolerances, part and floor stock, common depth and offsets from floor/top inherit their values. Each new boundary and member has zero stock. |
| Step and clearance | 40% of tool flat, with stored distance 15 mm and scallop 0.3 mm. Holder and shank clearance 3 mm, neck clearance 0. Tool-dependent percentages are preserved in inch parts. |
| Non-cutting moves | Common clearance from the selected MCS at operation start and end. Transfers within levels and between regions use clearance, between levels use the previous plane. Safety distances are 3 mm. Closed engage uses Plunge/Lift from the previous level, open engage follows closed, retract follows engage. Collision Check is enabled. |

The journal applies the new operation settings in one Commit. NX controls Coolant Type (UF 9703).

**Settings that need attention in the target part**

- Select Floor in the operation editor. The common clearance plane and workpiece geometry come from the chosen MCS and its parents. The plane constructed through the selected engraving faces belongs to the boundaries.
- The reference tool's UF diameter was 0, while the operation's cached last diameter was 1 mm. The journal uses the tool already in the target part, including its actual diameter, flute count, registers and tool number. Confirm the feed per tooth and surface speed after a tool substitution.
- The diagnostic could not read the custom start and predrill point lists or the composite list for variable stepover. Variable stepover is inactive in this profile. The orientation of an inactive zig pattern and NX's internal smart points, vectors, tilt/region objects, move identifiers and generated-path state are specific to the source. Review any custom motion references needed in the target.
- Values marked inherited follow the selected parents and site defaults. To compare the result, close the operation editor, select the new operation and save a report with **Save JSON**. [Diagnostic guide](engraving-operation-diagnostic.md).

## Geometry

- On a ‘4’ with a bevel at the junction of the diagonal and crossbar, the centerline reaches a sharp vertex inside the bevel and returns to the measured diagonal. On a ‘1’ with a curved serif, the centerline follows the curved flank to its intersection with the straight stem.
- First find visible pairs of straight walls. Build their center axes and intersection graph without character identities, font names or orientation rules. Rectangular, angled and branching strokes share the same method. Short unmatched outline runs can be end caps. Accept the reconstruction only after wall-coverage, connectivity, hole-count and area-consistency checks.
- This supported outline bypasses skeletonization: a sharp corner is constructed directly as the intersection of two stroke axes. No terminal branch towards the outer outline vertex is created. Moderately tapering walls use their internal angle bisector. A short edge is accepted as a cap only when it meets both walls of the same stroke; a bevel between neighbouring strokes does not create an extra endpoint.
- For an open stroke or independent loop the journal matches the opposing walls over their full length. It also measures cross-sections where the width varies. Confirmed spans become lines, arcs and smooth transitions. On complex junctions it builds medial branches and looks for circular sections supported by both walls. Splines remain available for other curved portions.
- Medial reconstruction checks false leaves at convex corners and bevels. Removal requires support from two adjacent walls or proof that the walls continue along neighbouring strokes; short length alone is insufficient. Collinear boundary pieces are merged first so subdividing STEP edges does not change this classification. Genuine short arms are retained.
- Recheck false leaves after merging nearby nodes, when both continuing strokes are visible. Remove a corner-snapping artifact only after explicit endpoint contraction and a local face check; reconnect its two remaining incident pieces as one stroke. On faces with holes the removed loop must fit inside a boundary-free disk, so a real island cannot be discarded.
- At a straight/curved stroke joint with a confirmed sharp inner outline vertex, locally continue the curved wall and measure the midline to the actual opposite wall. Intersect that midline with the reconstructed straight axis. Circular and noncircular walls are supported; validate the local fit, containment and splice to the remaining curve. Genuine tangential fillets are not converted into corners. Protect the reconstructed corner from subsequent fitting and terminal trimming. Insufficient geometric evidence retains the previous medial reconstruction.
- Adjacent selected faces are merged across shared edges; separate letters are not connected. Circular text placement in a common plane is retained.
- CAM junction separation follows axis reconstruction. K has a straight stem and a separate sharp checkmark. In 4, preserve the straight triangular sides and longer through-crossbar, ending the crossing stroke short on both sides. A plus has two separate elbows; P loop returns and Phi arcs stop short of the through-stroke. Connections depend on geometry, with no character lookup table.
- Before junction routing, each free physical end is positioned half the local stroke width before the cap, measured along the terminal axis/tangent. A 0.4 mm stroke leaves 0.2 mm. Width comes from the supporting side walls or local cross-section, not cutter diameter. Existing medial setbacks are accounted for. Shared nodes, sharp corners and closed paths are preserved; new gap endpoints are not treated as physical terminals. If insufficient length remains, calculation stops without silently deleting the stroke.
- Target chain clearance is **0.02 mm**, retried at **0.01 / 0.005 / 0.004 mm** if needed. Validate containment, self-intersections and contacts between different chains. Independent rings remain closed. Set CAM tolerance in the operation. Trimming starts at the requested clearance plus the curve-check margin, instead of a blanket 1.5 times the gap. Oblique branches increase the trim only when measured separation is insufficient.
- A filled round dot becomes a concentric **D/2** circle: Ø0.6 mm face → Ø0.3 mm curve. A compact, slightly oval dot uses the area centroid and half the equal-area-circle diameter. Its radial shape check also uses the area radius, rather than the sampling-dependent mean of vertex radii. A compact square or near-square parallelogram without a hole becomes a central circle of diameter half its smaller width: a 0.6 mm square gives Ø0.3 mm. Italic shear and subdivided straight sides are supported. Elongated bars, other polygons and counters are not replaced by this rule. This is a geometric convention, not cutter compensation.
- Curves are named `PM_ENGRAVING_CENTER`. Source bodies and faces are retained. Output is not associative; recreate it after changing the model.

## Boundaries and reruns

Each chain is a separate **NXOpen BoundarySetPlanarMill**. Loops and dot circles use **Closed**, open strokes use **Open**. The journal sets the type before and after appending curves. It sets **Tool Position = On** and **Stock = 0** and turns off **Custom Tolerance** for new boundaries and members so they inherit the operation tolerance. The new operation gets its local boundary tolerance pair and a single Commit.

When appending to a **preselected operation**, the journal reopens the builder to check the previous and added boundaries, their member curves and the Open/Closed types. A changed type or an extra closing member triggers rollback. The result shows the number of existing boundaries retained. The selected operation keeps its tool, feeds, depths, compensation and smoothing. Use **Cut Pattern = Profile**. A height difference between the curves and the cut level can look like an offset in perspective.

**To rebuild just the 2 from V1.24 or an earlier release**, remove its old chains from Part Boundaries and its generated axes from the model, then select the bottom face of the 2 in the current journal. Leave the other face groups in the operation. If you want to rebuild the entire inscription, you can also undo its original run in NX and select its faces again.

An unchanged face group processed by the current algorithm is skipped. Changed source geometry, changed generated boundary membership or a partially selected previous group causes an explanatory stop. For a recalculation, remove the previous axes from the operation and model, or undo the previous run. Repeat detection uses attributes on generated curves; no attributes are added to source faces.

Operations inheriting existing boundaries first require local boundary geometry. Errors after the edit starts trigger a single Undo rollback of generated curves and new boundaries.

A construction error reports the failed selected face group. Highlight its source faces while the message is visible, then clear the highlight when it closes. Stop before editing the operation, without silently skipping the failed character.

## Limits

- Supports planar engraving with planar bottom faces. V grooves without a flat bottom, cylindrical surfaces, different-depth inscriptions and side-wall-only selections are unsupported. A single planar side wall cannot be distinguished automatically from a bottom face; selecting the intended faces is the user's responsibility.
- Numerical medial-axis reconstruction does not recover the exact original font path. Variable stroke widths, serifs, acute corners and short strokes can produce extra branches or different endpoints; inspect the actual model result.
- Fitting parameter: 0.002 mm; outline sampling: 0.0002 mm; endpoint joining: 0.000001 mm. Values are converted for inch parts. These are internal geometry calculation parameters, not CAM tolerance overrides. They do not guarantee the overall medial reconstruction error.
- Under-resolved, degenerate, excessively complex or disconnected results are rejected before editing. Maximum 10000 boundary samples per region; accuracy is never silently reduced.
- If even the minimum 0.004 mm gap cannot fit inside a stroke, consumes a genuine short branch or leaves an intersection, reject the calculation without silently skipping that branch. This is geometric clearance: it does not account for cutter diameter or guarantee continuous engraved coverage.
- The D/2 rule is not automatically applied to elongated marks or dots of other cross sections.
- The journal creates model curves, one shared boundary plane and the operation boundaries. The creation workflow adds one operation. Toolpath calculation and PRT saving are separate NX commands.

## Validation

All 144 variants of the widened 2 gave one open chain. They used a traced outline, different widths, heights, orientations and wall sampling densities. The compatibility comparison covered 495 inputs, including 380 glyph/font combinations, 108 earlier screenshot-based profiles and seven model profiles. Each accepted result was compared using its native curve parameters, chain order, closure and gaps.

All 96 variations of the traced 2 and 5 produced one Open chain each. Sharp vertices were within 1% of the full stroke width of the independently measured intersections. All 12 variations of the traced 8 produced two long circular arcs. The test heights were 1.5, 3 and 6 mm. The outlines were reconstructed from screenshots. The original PRT requires a live NX run.

202 scenarios outside NX cover caps, arc directions and joins, genuine fillets, widened bends, ring closure, junction clearance, an offset hole, a chamfer and a real branch. They include rotation, reflection, uneven wall sampling, millimeters and inches.

In a separate run at a 3 mm em size, 376 of 380 glyph and font combinations completed, including all 50 variants of digits 0–9. Each completed case retained the V1.23 chain counts and Open/Closed types. In both versions, italic osifont Э had a degenerate contour, Latin K in DejaVu Serif failed junction clearance, Й in the same font had insufficient terminal setback, and the branches of У in Liberation Sans Italic intersected. The set also included upright osifont and DejaVu Sans.

In 21 NXOpen API double scenarios, 72 lines, arcs and splines were transferred to an inclined plane. The checks covered curve coordinates, member order and Open/Closed boundary types. The complete C# 5 journal compiled against NXOpen 2412 with .NET Framework 4.8 and Windows .NET 10.0.7. Live confirmation of V1.25 boundaries on the original part in Designcenter 2606 is pending.

On a profile traced from the black walls in the screenshot and scaled to a test height of 6 mm, V1.21 produced 37 curves and a spike. V1.22 produced a line and an arc. The 74 scenarios outside NX cover three heights, rotations, reflections, millimeter and inch units, unevenly sampled walls, an offset hole and a real protrusion.

The 120 new scenarios cover lateral spikes, backtracking, closed-ring seams, sparse stations, narrow strokes and protected corners. Another 48 check stretched and sheared elliptical bowls, tangency, direction of the single pass, terminal setback and return clearance. They include rotations, reflections and millimeter/inch parts. These tests ran outside NX.

The 104 synthetic cases cover the tangent point, radius, stem-first traversal, arc direction and measured return clearance. They include rotation, reflection, millimeters and inches, three cap shapes, circular outlines and their cubic approximations. Separate checks cover an independent closed ring, an oval or eccentric inner wall, a modified outer wall, a secant stem and two stems. On the reference construction, V1.19 left the straight stem before reaching the tangent point.

In a separate test covering 12 arc placements on a tilted plane, the NXOpen API double received the line and arc in order, the free stem endpoint as the starting point, Open and Tool Position On. All 115 font outlines from the V1.19 check also completed. The C# 5 source compiled against NXOpen 2412 for .NET Framework 4.8 and Windows .NET 10.0.7. Live verification on the original part in Designcenter 2606 is pending.

The 96 synthetic cases cover an open 2 with dissimilar caps, a U-shaped stroke, a short T arm and thin straight serifs on wide stems. They check endpoint positions, open boundary counts, coverage of the bend and intersections. The matrix includes millimeters and inches, rotation and reflection, different contour starts and winding, and three curve subdivisions.

A separate background run covered 115 outlines at a 3 mm em size across five faces. The set included upright and italic osifont, DejaVu Sans, DejaVu Serif and Liberation Sans Italic. V1.18 completed 110 of the 115. V1.19 built and validated routes for all 115, including italic 2, Ф and Д.

The new open-2 regression reproduces the insufficient setback length error in V1.18. The complete V1.19 C# 5 source compiled against NXOpen 2412 for .NET Framework 4.8 and Windows .NET 10.0.7. A live check on the original part in Designcenter 2606 is pending.

The V1.17 regression reproduces a pending interrupt together with error 66 in NXOpen.LogFile.WriteLine. V1.18 background tests use dialog and NX API doubles to exercise Retry, Cancel, a repeated native error, failure to clear the interrupt, a changed work part and interruption during CAM editing. They also read the saved diagnostic from an isolated temporary directory. The complete C# 5 journal compiled against NXOpen 2412 for .NET Framework 4.8 and Windows .NET 10. Interactive verification in Designcenter 2606 is pending.

The V1.16 entry point reproduced the reported User abort in PartCollection.get_Work in an NX API double. V1.17 cases cover startup, a pending interrupt, a changed or closed work part before editing, cancellation during creation or Commit, failed undo and report-window failure. The full journal compiled as C# 5 against NXOpen 2412 for .NET Framework 4.8 and Windows .NET 10.

144 synthetic cases cover the curved serif and clipped triangular corner, variations in wall shape, rotation, reflection, millimetres and inches, and uneven boundary subdivision. The checks measure the corner and fitted curve, physical end setbacks, and the continuity and separation of the routed strokes. The V1.16 journal compiled against NXOpen 2412 for .NET Framework 4.8 and Windows .NET 10. The screenshots provided the shape references. Verification on the original part in Designcenter 2606 is pending.

V1.13 passes 492 Part Boundaries contract checks: Open/Closed with single and multiple curves, opposite inference during AppendCurves, rejection of a mismatched saved type, member identities, Tool Position On, zero stock, inherited tolerances and restoration of initial settings on failure. These use an API double without running NX. The centerline, junction-routing and chain/plane cores are identical to V1.12.

Retain 582 scenarios for two-island contours with rounded outer corners and for retention of genuine closed rings. Assert branch and node counts, preservation of both islands, corner positions, coverage of original strokes after routing, and absence of intersections. Include three heights, two widths, three fillet radii, rotations, reflections, mm/inch units and different loop starting points. V1.11 fails the new regression. Additional routing checks retain the free endpoint of genuine 0.0045 and 0.005 mm branches with at least 0.004 mm clearance; a 0.003 mm branch is still rejected, never silently removed.

Retain 168 checks for sharp straight/circular and straight/noncircular joints, asymmetric walls and retention of tangential fillets. Include rotation, reflection, mm/inch units, reversed winding and uneven wall subdivision. Assert corner location, analytical axis deviation, terminal setbacks, continuity, sharp-joint count and containment. V1.10 fails the new corner-location regression.

Retain 360 junction checks: bevelled bends with different angles and wall taper, curved bands with varying subdivision density, straight-to-arc transitions, an unevenly sampled outline, and genuine short arms with flat and round caps. Assert branch counts, sharp two-line intersections, absence of reversing hooks, and containment. Include rotation, reflection, mm/inch units, a shifted starting vertex and subdivided straight edges. V1.09 fails the new bevelled-corner regression.

Retain 277 terminal/punctuation scenarios, 602 routing scenarios, 122 centerline scenarios, 492 CAM adapter contract checks and 21 chain/plane checks.

For a 0.4 mm wide bar, V1.08 leaves 0.02 mm before the cap; V1.09 leaves 0.2 mm. A 0.6×0.6 mm square now yields one Ø0.3 mm circle instead of a branched axis. Closed counters and previously tested round dots are retained.

For V1.12, all 1104 variants of 23 faces from the previously supplied STEP model passed outside NX. Spline sampling follows the journal: 16 initial intervals and adaptive subdivision. The source model is not included in the repository. For the new engraving shown in screenshots, synthetic contours exercise similar joint types; its STEP/PRT model was not supplied. These tests do not validate that actual new model or arbitrary fonts.

An additional local sweep of 456 outlines from four fonts produced 387 results and 69 rejections by existing terminal-setback checks. All three previous routing failures in that set were resolved with no new rejections. This does not establish universal font support. Font files and their outlines are not distributed.

The V1.15 source compiled against NXOpen 2412 with .NET Framework 4.8 and restricted Windows .NET 10 references. Background tests reproduced the V1.14 coolant rollback. A simulated NX commit that normalizes operation settings now succeeds with one builder and one Commit. Both a pre-existing coolant value and an inherited coolant setting are covered.
