# Setup sheets

[Русский](../setup-card.md) | **English**

Script: [NX_Setup_Prototype.py](../../scripts/NX_Setup_Prototype.py). [All scripts](../../README.en.md#scripts).

Creates one standalone HTML document containing the selected setups, CAM tables and embedded images. Edit, save and print it in a browser.

## Latest release

**V2.73 · 2026-12-30**

The **Время по установам** (Setup times) block above the project tools lists the sequence number, first MCS name and machining time as **hh:mm:ss**. Matching MCS names also show the folder. Hover over an entry for its full path.

- Each selected Program Order folder contributes its top-level time once, including known tool changes. Nested groups, continued tables and extra MCS views belong to that same setup.
- **Σ** marks active toolpaths without tool changes. **—** means time is unavailable. An unknown entry makes the total unknown. A measured zero is shown as **00:00:00**.
- The total adds the displayed seconds and can exceed 24 hours. It covers CAM machining time. Manual setup and loading the blank are excluded.
- Regenerate the HTML in NX to add the summary. A partial export updates selected folders and reads the other times from the saved master tables. Regenerate an old setup if its master time is missing. Hiding sheets or editing the browser layout leaves CAM times unchanged.
- The summary prints on the shared first sheet. Deleting this sheet also hides the summary. Use **Ctrl+Z** immediately to bring it back.

[Setup_card_V3.08](setup-card-v3.md) is installed separately and uses the same timing rules.

### Previous release V2.72 · 2026-11-19

Partial updates on Windows now preserve the original line endings in the markup and multiline notes of unselected setups across repeated exports. Matching notes in two copies of a selected folder are recognized even when Windows and the browser used different line endings.

**Sheet deletion and setup updates since V2.71**

- Each sheet has a **×** in its upper-right corner, including the project catalog, setup cover, additional MCS views and operation continuations. Choose **«Да» (Yes)** to delete the sheet or **«Нет» (No)** to dismiss the dialog. Use **Ctrl+Z** or **Undo** to restore it.
- Rows from a deleted sheet are excluded from subsequent pagination and printing. The remaining sheets are renumbered. Saving the HTML retains the deletion.
- Re-export replaces each selected Program Order folder at its saved position even if its first MCS has changed. A short path from an older card is matched when unique across the whole tree. If a selected subfolder belongs to an already saved setup, the script displays the parent folder to select for replacement.

Update the script in the updater and regenerate the HTML to get the deletion controls in an existing card.

### Previous release V2.70 · 2026-11-16

- Fix part visibility when capturing a mirrored setup. Show existing bodies from the current Workpiece's Part Geometry, including initially hidden bodies, and temporarily hide part bodies belonging to other Workpieces.
- Resolve this selection separately for each captured MCS and use it for both IPW and NO IPW images. Shared bodies remain visible when used by the current Workpiece; face/edge selections resolve to their containing bodies. An empty local Part Geometry selection can inherit from an enclosing Workpiece.
- Restore every affected body's original visibility after each set of views and on failure. A restoration error stops export. Bodies are not moved or copied, and CAM references are unchanged. Blank/fixture bodies outside Part Geometry and the selected component visibility are preserved.

Add 11 checks for body selection, shared bodies, inheritance, components, switching MCS and restoration on failure. A PRT in a background NX 2606 session confirms the actual visible bodies for source/mirrored Workpieces, restored visibility and unchanged coordinates, faces/edges, model features, MCS and operations. The original PRT is unchanged. Final IPW and screenshots still require interactive NX verification. The Zmin algorithm was not updated.

Regenerate the HTML after updating.

## Building the sheet in NX

- Select one or more setups in the script's Program Order tree. A selected folder includes all its operations and nested folders. A parent and its descendant cannot both be selected. Preselection in the NX navigator does not select setups; only the Zmin naming option uses it.
- The setup name comes from the first operation's MCS in the selected folder. Views and IPW use that MCS by default; the multiple-MCS mode lets you select further coordinate systems independently for each setup.
- Operation membership in MCS and Workpiece comes from the Geometry tree, including mirrored operations. The tree is read again for each export.
- Each set of MCS views shows its Workpiece's Part Geometry. Other part bodies are temporarily hidden and original visibility is restored after capture. Bodies on hidden layers or inside unchecked components still follow layer and component visibility settings.
- Choose visible part and fixture components separately for each setup. NX immediately previews the selection. Original visibility is restored after selection and capture.
- Top, side and isometric views are created relative to the MCS, each with matching-camera IPW and NO IPW variants.
- X/Y/Z arrows are anchored at the MCS origin. Geometry is fitted with margins.
- The document includes tools for each setup and a project-wide tool catalog. Duplicate T numbers trigger a warning and are marked.
- The first sheet contains the project tool catalog. Enabling the startup option adds a rotatable 3D model of the initially visible project geometry in the original NX view. Images and model geometry are embedded in the HTML.
- Progress shows the current stage and percentage. If generation is incomplete, the previously completed HTML is retained.

### Multiple MCS in one setup

When operations in a selected folder belong to several MCS objects, the warning offers three actions:

- «Да» (Yes): the existing mode, using the first operation's MCS for views and IPW.
- «Выводить несколько MCS» (Output multiple MCS): select coordinate systems for all checked setups together.
- «Нет» (No) or closing the dialog: cancel generation.

The MCS selection tree lists each setup, its folder path and the MCS objects used by its operations. The first MCS of each setup is checked initially; you can clear it and select others. Checkboxes are independent, including when the same MCS occurs in multiple setups. Different objects with identical names show their IDs in the list. Next is disabled if any setup has no checked MCS. MCS selection applies to the current run.

Each checked MCS produces three views. Its IPW uses only its own operations inside the selected folder, in Program Order. The setup's selected components are used for all its view sets. The full MCS name remains in the upper-left corner when switching IPW, zooming, panning, saving and printing.

Sets follow MCS order in the operation tree. The first appears on the setup cover with its tool list; every further set occupies a separate sheet with three images. The setup name and blank data continue to come from its first operation. Additional MCS do not duplicate operations or tools. If any image pair fails, the new card does not replace the previously completed HTML.

Each additional sheet identifies its coordinate system in the MCS row of the header, using its full name without a setup counter. The setup cover and every additional MCS sheet have their own XYZ fields. Choose a suggestion or enter custom text. Editing one MCS does not change another MCS, including in a different setup. Saved HTML retains each setup/MCS association: regeneration restores values after sheet reordering, moving an MCS to the cover, or temporarily excluding and later selecting it again. An empty field is preserved too. When using an ordinary local HTML file, click Save sheet before regenerating; cards opened through the helper save automatically. Regenerate the same card in the same output folder.

### Remembering selections

On the next launch, the first menu restores the current Windows user's last confirmed settings. Setup-folder and component selections belong to a specific PRT; another user's saved settings are not applied. Both menus still appear so you can review and change the selection.

«Далее» (Next) saves the first-menu settings and selected folders. «Создать карту» (Create sheet) saves each setup's component choices. Cancelling or closing a dialog does not write its unconfirmed changes; an earlier confirmed stage remains saved. «Как в NX» (As in NX) replaces the component selection with the current visibility in NX.

An intentionally empty component selection is also remembered. Answering No to “Add assembly components for display?” does not erase the previous selection. Deleted, unavailable or ambiguously matched folders and components are not checked automatically. Settings read/write errors show a warning and do not prevent sheet generation.

### First-sheet model

“Create a faceted 3D model on the first sheet” is off on the first launch; later launches restore the user's last confirmed choice. With it off, NX fits the current view without changing its orientation, captures it and embeds the image in the first sheet. The camera and display settings are restored after capture, including on failure. The PNG uses the existing sheet staging folder and is deleted immediately after embedding.

Enabling the option reveals the coefficient on its right and the triangle limit below. Smaller coefficients produce coarser meshes and normally smaller HTML files. Triangle counts depend on the geometry and are not specified by multiplying the limit by the coefficient. The coefficient does not change part dimensions, IPW or setup views.

The default is 500,000 triangles for the entire model, including repeated components. Enter any integer from 1 to 2,147,483,647, with or without spaces. Actual capacity depends on NX and browser resources. The coefficient controls solid/sheet body tessellation; existing NX facet bodies retain their existing mesh. Confirmed values are saved in the user's settings.

### Preparation options

All three checkboxes are off on the first launch; later launches restore the user's last confirmed choices. They change the current CAM project, so review their state before clicking Next. The generated sheet uses the resulting names and descriptions.

| Option | Effect |
| --- | --- |
| «Нумеровать операции» (Number operations) | Renumbers all operations in each selected folder, including nested folders, in Program Order. Up to 99 operations: `01_`, `02_`…; from 100: `001_`, `002_`… Existing leading numbers are replaced. With the option off, numbering is left unchanged. |
| «Добавить параметры инструмента в описание (description)» (Add tool parameters to description) | Writes General Description and Cutter Description for supported tools throughout the current part, including unused tools. Format: `⌀6` or `⌀6_T2_H3_D4`. Missing D is omitted; a readable zero remains `D0`. Geometry and T/H/D parameters themselves do not change. |
| Add Zmin to operation names | Uses selection captured before opening the menu. Selected operations restrict the scope; a completely empty selection means all project operations. Cleans COPY / old-Z chains and adds the current Z; collisions receive a counter before Z, for example `MILL_1_Z-3.125`. Folder-only selection or a selection-reading error does not authorize renaming the entire project. |

Use the mouse or Space to toggle checkboxes. Double-clicking a label toggles it once. Description formats appear in the same window without another dialog.

Supported tool families are Mill, Drill, Barrel, Tcutter and MillForm with an accessible positive diameter. Other descriptions remain unchanged. A per-tool error rolls back that tool's partial write while allowing other tools to be processed. Unavailable/out-of-date toolpaths are skipped with explanations in the NX result. Zmin name collisions receive a counter before Z. Numbering conflicts or a general preparation error stop generation and roll back preparation. These diagnostics are not inserted into the HTML.

### COPY and Zmin name collisions

Names are cleaned of leading `COPY_` / `COPY_COPY_` prefixes and trailing `_COPY` / numeric `_Z` chains in any order; `COPY1` and `COPY_1` markers are also supported. For example, `MILL_R0.5_Z-6_COPY_COPY_Z7.75` with a calculated Z of 7.75 becomes `MILL_R0.5_Z7.75`. Fragments inside the core name, such as `MILL_COPY_TOOL` or `MILL_Z1_part`, are retained.

If the final name is occupied, the first available number is inserted **before Z**: `MILL_1_Z-6`, `MILL_2_Z-6`, and so on. All project operations and groups are considered, including unselected objects. The same core name with different final Z values needs no counter. Natural targets of other planned renames are reserved before generated counters. Already correct names are retained; rerunning with the same depths adds no counters. Existing numeric parts of the core name are preserved.

## Operation and tool data

The operation table retains program-folder hierarchy.

| Column | Data |
| --- | --- |
| Operation | Name and toolpath state: calculated, missing, needs recalculation, suppressed or unavailable. |
| Zmin | Minimum calculated toolpath position along the actual tool axis, relative to the operation's MCS origin, in CAM-part units. |
| Tool change | Marks a transition to a different tool. |
| Tool / T | Tool name and number. |
| D | The operation's own Cutcom register. Immediately after T; populated only when the tool number uses two or more distinct D values across the CAM project. |
| Time | Toolpath time. Groups include active toolpaths and tool changes where available. Σ marks a total without changes. |
| Feed / spindle speed | CAM machining parameters. |
| Wall / floor stock | Stock values where supported by the operation. |
| MCS | Operation machining coordinate system. |

The project catalog and setup tool lists show the same complete set of Cutcom registers used by a tool number T across the CAM project, deduplicated and sorted in ascending order: `D5 / D12`. Operations outside the selected setups and suppressed operations are included. Different D values do not create extra rows for the same tool.

An operation's register is read from its own parameters and can differ from the tool's Cutcom register and from T. An unused tool-level register is not added to the set of registers read from operations. Only when no operation register could be read does the tool list use the tool's available default; missing data is shown as `—`. D is never substituted with T.

Operation D visibility is determined by tool number T across the whole CAM project. With two or more distinct registers, every operation shows its own D, including D = T and rows without a tool-change mark. With one register, operation cells are blank even if it differs from T; that register remains visible in the tool list.

Available tool information includes overhang H, cutting length L and relieved length HL; the sheet explains these labels. Toolpath time does not include every machine overhead.

The Zmin column and optional renaming share the [standalone Zmin journal](zmin.md) V1.07 algorithm. Ordinary motions use `dot(P - O, unit(ToolAxis))` at saved CL points; both Three and Five motions supply their actual tool vectors. For rotary machining, the MCS origin must lie on the part's rotation axis. Constant-axis arcs/helices include internal extrema; varying-axis arcs without interpolation data and compound paths are unsupported. This is not a simulation of postprocessed machine movement.

Supported `Drill` / `Drill,Csink` / `Drill,Deep` spot drilling calculates final Z from operation-local FBM `DEPTH` to the tip. Through-hole `STEP1HOLE` / `STEP2HOLE` features use full local operation depth, bottom offset and standard conical point length, both for `SYS_CL_TIP` with `IgnoreToolTip` disabled and for `SYS_CL_SHOULDER` with it enabled. Each hole's position and axis are matched uniquely to the path, allowing small FBM coordinate roundoff. Master-model depth, including `DEPTH_1`, and old operation names are not used as depth sources. The standard settings in the [machine-cycle limitations](zmin.md#spot-drilling-and-drilling) are required.

Through-hole confirmation requires exactly one model feature linked to the operation, of type `STEP1HOLE` or `STEP2HOLE`, on the same axis with the same direction. Local FBM and model entrances may lie at different axial levels; their difference need not equal `TopOffset`. The transverse distance to both axes uses the existing tolerance. Multiple linked coaxial features, including unsupported types, remain ambiguous even if one entrance matches exactly. This check only classifies the hole: each `Cycle` point must still match the actual local entrance in all three coordinates. Local entry, axis and `DEPTH` are neither moved nor replaced with model values; top offset is not added again.

If even one Cycle point has no resolved depth, Zmin stays blank for the whole operation; neither a partial minimum nor a substituted Z0 is displayed. With renaming enabled, that operation's Zmin suffix is left unchanged. Zmin suffixes are added or replaced only when the startup option is enabled; the NX result then shows reasons for skipped renames.

## Editing in the browser

- Fill in programmer, part/setup names, date, stock and notes.
- Enter X/Y/Z locating information manually or choose supplied wording.
- Notes grow without shrinking the font. Drag the lower boundary to set a height, which is saved.
- Jump to a setup using the top-bar list.
- Click the enlarged arrow before a Carrier name to collapse it: its heading stays in the list while all tools and nested groups are hidden. Click again to expand. The arrow rotates smoothly over 160 ms, down when expanded and right when collapsed. Only the relevant tool list is updated.
- The separate «Инструмент» (Tools) block contains only tools outside Carriers. Its arrow hides or shows only those rows, leaving Carriers and their nested groups in their current states.
- Collapsing is independent in each setup's tool list and the shared project catalog, and is saved with the HTML. Printing omits the entire collapsed Tools block or Carrier, including the heading that remains on screen. **Original view** expands the blocks in the corresponding list.
- Hide operation columns and set table scale and column widths manually. New cards and **«Автоширина» (Auto width)** use the minimum operation-column widths needed for complete cell values and the longest heading word; Operations receives the remaining space. Headings wrap at word boundaries. If the combined minimum exceeds the sheet, the entire table scales down to fit. Ctrl + wheel over a table changes its selected row/text scale in 5-percentage-point steps. Saved manual widths take priority until Auto width is selected.
- **Wrap operation names** affects only the operation name: with it off, the name stays on one line with an ellipsis when space runs out; with it on, the name wraps. All other values in operation and tool tables stay on one line without wrapping or ellipses. Manually narrowed columns and tool-table cells clip overflow at the cell edge; adjust width or scale to make room. These settings are saved in HTML.
- Move selected operations onto the setup's first sheet or back using buttons or drag-and-drop. The optional limit is 25 operations on the first sheet; available space also limits placement.
- Operations paginate automatically, with repeated group headings and continuous page numbers.
- Click an image to switch IPW / NO IPW; pan, zoom and reset to 100% or center.
- Adjust MCS-arrow size, outline color and outline thickness independently of table scale.
- Double-click any slider label to reset only that parameter to 100%, without selecting text. Hover for its tooltip. Click the percentage to type an integer within the control's range; Enter or leaving the field applies it, Esc cancels.
- Add image cells up to a 6 × 6 grid where space permits. Paste your own images with Ctrl+V; delete, move or swap cells. Multiple cells can be selected. Add/delete/move operations participate in Undo.
- Resize cell boundaries and image-block height, or align cells.
- Rotate the overall 3D model with the mouse, pan with Shift and zoom with the wheel in 5-percentage-point steps. **«Вписать» (Fit)** and **«Исходный вид» (Original view)** are available. Model scale and placement are saved and appear in print.
- While the model rotates or pans, the tool table's position and available area update in real time. Automatic font fitting runs neither during movement nor after mouse release; use Ctrl + wheel over the table to set its scale.
- **Original view** above a sheet restores that sheet's original elements, sizes, layout and settings. Deleted original images return and subsequently added cells are removed. The project sheet restores its initial model view; a setup sheet also restores MCS arrows, images and operation placement. Notes, locating information, global column settings and other sheets are retained. The original state is embedded in HTML, and the reset can be undone in one step.
- Use **«Отменить» (Undo)** in the top bar, **«Отменить действие» (Undo action)** by a setup, or Ctrl+Z outside a text field. Up to 100 actions, including image deletion, can be undone in sequence. Saving retains history; closing or reloading the HTML clears it. Inside a text field, Ctrl+Z undoes typing.
- When opened by NX, the sheet saves back to its source HTML automatically about a second after editing pauses. No initial file selection is needed. **«Сохранить карту» (Save sheet)** or Ctrl+S saves immediately.
- When HTML is opened directly from a folder, Save sheet asks you to select the original file if the browser supports file access; otherwise it downloads HTML. **«Скачать копию» (Download copy)** is available on a save error.
- **«Печать» (Print)** opens browser printing with A4 pages. A system PDF printer can produce PDF.

### Autosave conditions

Edit the tab opened by the script at `http://127.0.0.1:<port>/card/…/`. A helper starts automatically as a separate process and stays active while the launching NX process remains open. It performs file operations only, without NXOpen, so browser service does not depend on Python threads continuing inside NX after the journal finishes. Repeated runs reuse the helper.

It first tries the existing `python.exe` from NX's environment. If unavailable or unable to start, it identifies the DLL of NX's already loaded Python and uses standard Windows PowerShell to launch it. The launcher works in memory and uses NX's existing library locations. Nothing is installed; Python is not searched for on PATH. No separate helper file, new INI, log, backup or other service file is created, and Windows/PowerShell policies are not changed.

A real HTTP response is checked before opening the browser. If both launch methods fail, policy blocks startup or the helper does not respond, the completed HTML opens directly with normal browser saving. In that mode, autosave without first selecting a file is unavailable. NX shows the explanation; the HTML does not add a warning.

The helper keeps the output path in memory; a page cannot supply an arbitrary write path. Its session key is not saved into HTML. When upgrading from V2.38, use the new tab opened by V2.39 or later; the old in-NX helper is stopped.

Requests are accepted only over loopback, from the same origin and with the page's key. Identity and revision checks prevent an old tab from overwriting another tab or a fresh NX export. On conflict, automatic retries stop: download a copy before reloading, then merge your edits into the current sheet manually.

After a confirmed manual Save sheet or Ctrl+S, a green **«Карта сохранена» (Sheet saved)** message appears for three seconds beside the button without moving the layout. Cancellation, failure or merely handing a download to the browser does not confirm a saved file. Autosave does not show this message.

During writing, the button shows **«Сохранение…» (Saving)**. On failure, it offers **«Повторить сохранение» (Retry save)** and Download copy, without pop-ups or yellow warnings. A draft remains in browser storage where possible, but it does not replace the saved HTML. Closing NX stops autosave; launching the journal again opens a sheet through the helper. Saved HTML remains standalone and suitable for sharing and printing.

Before closing the tab/NX or exporting again, click Save sheet and wait for the write to finish. Closing immediately before the delay expires may lose the last edit. Autosave writes the existing file without a temporary copy; ordinary write failures restore previous bytes from memory, but power-loss recovery is not guaranteed. One saved HTML is limited to 256 MiB; larger sheets can still be downloaded as a copy.

## Regenerating

For a partial update, select the folders of the setups that changed. All sheets of each selected folder are regenerated at its saved position, including previously deleted sheets. Unselected setups retain their formatting and sheet deletions. Page numbers are recalculated and D cells are refreshed from the current CAM project. Deleting the shared catalog applies to the whole card and carries over to the next export.

Selecting a parent folder merges previously saved subfolder entries into one setup. If the saved setup was the parent, select that parent again to update it. Different folders can share an MCS name. For an older card without a saved path, the script looks up the original group in the operation table. Duplicate entries for one confirmed folder are consolidated when their transferable settings agree. Conflicting notes or datums stop the export. If the setup name matches but its old path has disappeared from Program Order, the message identifies both the old and the selected path. Both cases preserve the previous HTML.

To refresh D, a saved operation must match an NX operation by identifier, name and T, or by a unique name-and-T combination. Ambiguous matches or unreadable registers display `—` when D is required for that tool instead of guessing a value. Manually changed or outdated names can prevent matching; regenerate the relevant setup in that case.

Regenerated setups retain saved notes, their headings and heights, and X/Y/Z locating information. Re-export also retains the collapsed state of the Tools block and surviving Carrier groups. The rest of the selected setup's layout is rebuilt; not every manual layout change is preserved.

## Use

1. Open a saved CAM project as both work and displayed part. Prepare toolpaths and the required IPW geometry.
2. Run the journal, choose setup folders, review warnings and enable preparation options only if needed.
3. Select visible components for each setup and wait for generation.
4. The sheet and output folder open; the folder path is copied to the clipboard.
5. Edit the opened tab, wait for saving and print. Keep NX open while editing.

## Settings and output

- `NX_Setup_Prototype.ini` beside the script: `[SetupCard] programmer` sets the default programmer name; blank means an empty field.
- `%APPDATA%\NX_Scripts\NX_Setup_Prototype.ini`: the current Windows user's confirmed first-menu settings. This is separate from the programmer-name INI beside the script.
- `NX_Setup_Prototype.project.json` in the PRT folder: one file storing setup-folder and component selections separately for users and PRT files in that folder.
- Output: `<PRT folder>\Карты Наладки\<project name>\<project name>.html`. The Russian folder name is literal; invalid Windows filename characters are replaced.
- Capture and working files are removed after generation. The finished document embeds its images.
- A single staging folder with a short `.nx_…` name is used beside the PRT instead of the old nested `.capture/setup-…` layout. If output is redirected to another volume, staging stays on the output volume to permit atomic HTML replacement.
- Python file operations, regeneration, INI and autosave support extended Windows paths without registry changes or renaming final files. NX receives a normal image path or an existing 8.3 short path. All capture paths are checked before model building and capture. If even the PRT folder path is too long and no short names exist, generation stops and asks you to save the project through NX into a shallower folder; the previous HTML is retained. Explorer and other applications have their own path limits.
- The PRT is not saved and toolpaths are not recalculated. After capture, visibility is restored, the triad is enabled and the NX view is fitted.
- Missing, unavailable, out-of-date or unsupported paths leave Zmin blank. An unavailable ToolAxis is never replaced with fixed MCS Z. Check values on a known control project; live execution in the target NX / Designcenter requires separate validation.

[Configuration](configuration.md#setup-sheets).
