# Number program folders

[Русский](../number-program-folders.md) | **English**

Script: [NX_Number_Program_Folders.cs](../../scripts/NX_Number_Program_Folders.cs). [All scripts](../../README.en.md#scripts).

Numbers program folders using an XLSX register to retain allocation history.

## Latest release

**V1.07 · 2026-12-20**

The NX journal compiler could reject V1.06 before it opened a dialog, reporting `params collections` on line 510. The script now passes an explicit character array to `Split`. You can use `5000-5999`, `5000–5999` or `5000—5999` without changing compiler settings. Existing INI files, workbooks and numbering rules stay the same.

## Register creation and folder selection

**V1.06 · 2026-12-20**

- If the XLSX file is missing, confirm creation and select a folder. The journal creates the workbook from an embedded template, remembers the path and continues numbering. On a first run without an INI, it also asks for a number range.
- Only O folders containing at least one operation directly receive numbers. Empty folders and folders containing only subfolders keep their names and attributes. The journal adds no rows for them.

## Features

- Walks the entire Program Order tree regardless of selection. It checks nested folders under every parent and numbers only folders whose names start with uppercase Latin `O`.
- Uses the configured prefix and number range in tree order.
- A repeat run on an unchanged project retains its numbering. Inserting, deleting or reordering folders redistributes this project's available numbers in tree order.
- Checks CAM name conflicts and the available number pool.
- Uses NX attributes together with the project path to identify allocations. Copied attributes alone do not allow another project to reuse those IDs.
- Records number, project, path, date, old name, status and ID in XLSX.
- Reserves numbers before changing NX. Confirmed allocations of deleted folders can be reused only by the same project; an unused tail is marked as a project reserve in the note. Other projects' numbers and cancelled/unconfirmed allocations remain occupied.
- Protects the register against concurrent use and detects external changes. Microsoft Excel is not required.

## Use

1. Save the CAM project as a PRT and check Program Order. If numbers have already been issued, connect the working register through the updater.
2. Run the journal. If there are no eligible folders, the journal reports this and exits without accessing the register.
3. If the workbook is missing and you are starting a new sequence, choose **Yes**. If the INI is also missing, enter your unused range with a hyphen, for example `5000-5999`. The new INI uses the prefix `O`. An existing INI retains its prefix, range and workbook filename.
4. Select the XLSX destination folder. Numbering continues automatically. Declining or cancelling leaves files and NX folders unchanged.
5. Review the result, including the count of skipped O folders without direct operations, and save the PRT.

**Example.** The folder `O_top` contains only two subfolders. `O_rough` contains an operation and `O_finish` is empty. If 5000 is the first available number, only `O_rough` becomes `O5000`. A previously numbered folder that loses all its direct operations keeps its name and number.

A failure rolls back NX changes and updates the register's status where possible. Reserved numbers are not silently released. **NX Undo does not roll back the XLSX history.**

## Files and limitations

The journal looks for `NX_Numbering_Settings_v1.0.ini` beside the running `.cs` file, for example in `C:\ProgramData\2. NX_Scripts`. With no INI, it saves settings beside the script and creates `NX_Numbering_Register_v1.0.xlsx` in the chosen folder. No Excel installation, internet access or separate template is required. Changing the path updates only `RegistryFile` in an existing INI. Use the [updater](configuration.md#program-folder-numbering) to connect an existing workbook or migrate an older pair.

`Prefix`, `StartNumber` and `EndNumber` define the numbering format and range. `RegistryFile` is an absolute path or a path relative to the INI folder. The current implementation creates a `.lock` lock file and a `.bak` previous version beside the register. Writing uses a `.tmp` file, which is removed after replacement. The script also writes CAM attributes; it does not save the PRT automatically.

The journal never replaces an existing register with an empty one. If the chosen folder contains the target workbook, its `.bak` or its `.lock`, creation stops. Check your existing history and connect it through the updater. The journal leaves malformed settings and incompatible workbooks untouched.

## Deletion and project reserve

Each run compares the full tree with the register. Only confirmed records with the same PRT path and current prefix qualify for reuse, provided their ID no longer occurs in the tree and their name is not occupied by another CAM object. A marked folder manually renamed without `O` is not treated as deleted.

| Before deletion | After deleting O1689 and running the journal |
| --- | --- |
| O1686, O1687, O1688, O1689, O1690 | O1686, O1687, O1688, O1689 |

The `O1690` row stays allocated to this project and can number its next new folder. The record ID moves with the number. The row retains the `Присвоен` status; its note identifies the reserve, so the workbook format stays compatible. Other projects' records are unchanged. Gaps are closed using the project's available slots; numbers occupied by other projects/objects or cancelled allocations are not reused.

<a id="recovery"></a>

## Recovery from NX

Updater V1.21 includes a short recovery note in its numbering setup. The full procedure follows. The updater itself neither reconstructs history nor executes downloaded code.

1. Prefer a surviving filled or older workbook. Save the [V1 recovery journal](../../tools/NX_Recover_Numbering_Register.py) beside the numbering INI as `NX_Recover_Numbering_Register.py`.
2. If the workbook is completely lost, open the original marked PRT and run the numbering journal. It offers to create an empty recovery workbook and stops without changing folders. If the INI is missing, specify the previous range. Choose a folder without any previous register files. You can also connect an [empty workbook](../../templates/NX_Numbering_Register_v1.0.xlsx) through the updater. Continue with the recovery journal.
3. Open the saved original CAM project containing numbering attributes, close Excel and other numbering runs, and run the recovery journal through Alt+F8. Review and confirm the missing rows.
4. Repeat for every project with missing history before allocating new numbers. The recovery journal adds missing records, preserves existing rows, leaves NX unchanged and stops on conflicts.

Only saved attributes in the open PRT can be recovered. Original allocation dates, deleted folders and their reserve, and cancelled/interrupted allocations in a lost workbook cannot be reconstructed from the current tree. If complete history cannot be established, assign a known unused range for new allocations. New rows contain the recovery date.
