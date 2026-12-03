# ESKD drawing formatting

[Русский](../eskd.md) | **English**

Script: [NX_ESKD_Format_GOST_A.cs](../../scripts/NX_ESKD_Format_GOST_A.cs). [All scripts](../../README.en.md#scripts).

Creates an ESKD border and title block on the current metric drawing sheet and updates annotation formatting. ESKD is the Unified System for Design Documentation used by GOST standards.

## Latest release

**V1.47 · 2026-12-03**

The public GitHub journal contains the exact GOST type A Italic v111. In the updater select **GitHub**, click **«Проверить» (Check)**, select **«ЕСКД» (ESKD)** and click **«Применить выбранное» (Apply selected)**. No sign-in, separate TTF or personal journal is needed.

Then open a drawing sheet in NX and run ESKD as usual. On **«Применить» (Apply)** the journal verifies the embedded font and installs it for the current Windows user, or reuses an identical copy. If NX asks for a restart, save your work, restart NX and run ESKD again. [Font and INI settings](configuration.md#bundled-font).

## Existing drawings

On dimensioned parts, the journal temporarily delays implicit view updates and restores the original setting on exit. A sheet with a stale view retains its view geometry, sections and hatching. If editing a dimension breaks a known link, the journal undoes that edit and checks the links. If it cannot verify their restoration, it rolls back the run.

- You can run the journal without manually updating a stale view. To repair its geometry separately, select only the affected view and run **Update Views**. If it fails, check the source part identified by NX. “Not loaded in this session” does not mean that the file is missing.
- If a dimension remains Retained, use **Edit Associativity** or open its dimension editor and select the geometry intended by the design. Check the measurement and run the journal again. An **Out of Date** flag alone does not exclude a dimension from styling.
- Existing dimensions with live references are read back from the object after editing. Verification follows the displayed arrow ends and preserves ticks, dots and other special ends. When NX retains the old value, the journal applies one targeted edit and reads the object again.
- Precision is checked independently of arrows. Decimal linear dimensions use three nominal places; numeric tolerances use three places in the applicable format. Inactive dual dimensions, unused angular tolerance bounds and fractional formats do not have to match decimal precision. Tolerance values and expressions are not replaced.
- A current non-section view with the requested widths is not rebuilt. If another view cannot update, its edit is rolled back, its name and sheet are reported and the remaining views continue. Sheets containing views retain their projection. The journal does not repair geometry or broken model references.
- The warnings dialog groups issues and provides scrollable details including object type or view name, sheet, tag and either the unconfirmed values or the NX error. **Copy all** copies the text on request; no diagnostic file is created.

## Features

- A4 and larger metric sheets, with portrait/landscape choices. Standard A4 is portrait; a custom landscape option is available.
- Margins of 20/5/5/5 mm, a 185 × 55 mm title block and additional format boxes.
- A horizontal 70 × 14 mm upper duplicate-designation box, with text rotated by 180° in both sheet orientations.
- Long title text wraps to measured widths before trying smaller font sizes; cells keep their dimensions. Text that still cannot fit at 2.5 mm uses further NX fitting with a readability warning.
- Editable part number and descriptive name derived from the PRT filename on each launch; if it cannot split the name, it uses the full filename as the description.
- Material groups/grades or free text, with grade/standard line breaks and wrapping before font reduction; organization and signature fields, mass, designation letter and sheet data.
- Apply deletes the previous current-sheet border, title block, auxiliary boxes and their labels before creating the new format. It recognizes script object names, title-block containers and title/auxiliary areas. Tables outside these areas and drawing views are outside the cleanup scope.
- Existing drawing-view positions, scales and projection are retained; a sheet without views is set to first-angle projection.
- Optional numbered technical requirements. Each launch starts with three default items; base values can be reloaded from INI. An existing requirements block is updated.
- General surface roughness with Ra and a choice of parenthesized symbol.
- GOST A Italic text, sizes and spacing; line weights, dimension arrows/leaders, tables, view and section labels.
- Chamfer-separator spacing is 1/7 of text height. Linear nominal values and tolerances use 3 decimal places; stored tolerances are retained.
- Checks section letters, lines and arrow positions; retains hatch spacing/directions and supports symmetric tolerances.

Annotation styling covers existing annotations on all sheets and future annotations in the part. On a protected sheet, view-dependent annotations other than eligible dimensions are left as they are. The border and title block are created on the current sheet only.

## Use

1. Open the part as both work and displayed part and activate the required Drafting sheet.
2. Run the journal and check the fields.
3. Reload base INI values if required, then apply.
4. Inspect the drawing and save the PRT.

Cancel leaves the drawing unchanged. Successful choices are stored in `LastUsed` in the INI and in sheet attributes. Errors roll back NX changes; the PRT is not saved automatically.

## Configuration and limits

Keep `NX_ESKD_Settings.ini` beside the script. The font comes inside the GitHub journal. See [font setup](configuration.md#bundled-font) and [third-party notices](../../THIRD_PARTY_NOTICES.en.md).

Cleanup also deletes loose labels and lines within the old title/auxiliary areas. Script-created technical requirements are handled separately; dimensions and view geometry are not deleted. A single Undo operation restores the drawing changes.

After updating, apply ESKD formatting to the drawing before using [PDF exporter V1.13](export-pdf.md). If NX requests a restart, save your work, restart NX and apply ESKD again. Previously created PDFs must be exported again. Automatic formatting does not verify the engineering correctness of dimensions, technical requirements or drawing layout.
