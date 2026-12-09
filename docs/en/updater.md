# Script updater V1.21

[Русский](../updater.md) | **English** · [Script](../../scripts/NX_Update_Scripts.py) · [Installation and buttons](installation.md)

## Latest release

**V1.21 · 2026-12-09.** The light R10 HTML window opens inside NX with WebView2. The catalog loads on launch; separate filters show updates and new scripts, with a sortable release date. Files absent from the catalog stay hidden. A click inspects a row; a checkbox or double-click marks it for application.

## Launch and selection

1. Save the journal as `NX_Update_Scripts.py` in your writable working directory (default: `C:\ProgramData\NX_SCRIPTS`). Run the existing button or **Tools → Journal → Play** in NX 2606 on Windows x64.
2. The journal reads its INI and the GitHub catalog on launch. Click a row to see its description, versions and paths. The entire inspected row is highlighted. The detail panel expands below the list in a narrow window.
3. The two filters show eligible updates or new installations. Press an active filter again to return to all entries. Click column headers to sort. Release date sorts newest first; unknown dates stay last. Sorting or filtering does not discard checkmarks.
4. Check a box or double-click a row. Normal known updates are preselected. New scripts, unknown versions or provenance, local edits, same-version different content and the updater itself require an explicit check. Ambiguous copies and downgrades are blocked.
5. Choose **Apply selected** and confirm the whole list, including hidden selections. Before writing, the journal checks the catalog, INI and local files again. Changed selections require a new review. Success reloads the list. Errors provide detail, copy and retry.

## Sources and INI

[The GitHub manifest](../../manifest.json) is the default. No INI is necessary for a default installation. For a different folder, place the [example](../../config/NX_Update_Scripts.example.ini) next to the journal as `NX_Update_Scripts.ini` and edit `[Paths] working_folder`. Opening the panel does not rewrite existing settings or other sections. Legacy INI names and recursive scanning settings are supported. Reopen after changing the settings. The gear changes the control accent for the open window only.

If `[Source] type=folder` is explicitly set, script content comes from `update_folder`, but identities must still appear in the published GitHub catalog. Both modes require catalog access. Private/retired scripts are neither listed nor deleted. A different folder release has no GitHub date. Folder mode does not replace the running updater or download example INI files.

## Installation, self-update and data

Only the confirmed scripts and necessary initial data are downloaded. GitHub file paths, SHA-256, header and internal release versions are verified. Downloaded journal code is never executed by the updater. Staged writes guard against target changes, keep user INIs and roll back on normal write failures. Incomplete rollback is reported as an error. New scripts have stable filenames; NX buttons and commands are not created.

**Self-update:** explicitly check the updater and confirm. Other selected files are installed first. Close the result window, then reopen the journal using the same button to see the new version; NX does not need restarting. Use the old UI when upgrading from V1.20.

## Numbering data setup

Numbering journal code and its INI/workbook are handled separately. You can connect an existing workbook, explicitly start a new range or defer setup. Existing history is never replaced with an empty template. [Numbering guide](number-program-folders.md).

## Upgrading to V1.20

V1.20 introduced extended versions such as V1.30.10. From V1.13–V1.19, select only the updater in the old window and install the current V1.21. Close and reopen it to load the full catalog. V1.12 and older require [one manual migration](installation.md).

## Runtime and catalog

Requires Microsoft Edge WebView2 Runtime x64. The journal reuses the DXF exporter's verified loader and LocalAppData profile. On the first use the loader is unpacked from the journal. HTML, SVG and the Inter font are supplied from memory without an external browser, HTTP server or temporary HTML. If the renderer cannot start, Windows shows the cause; repair the Runtime and retry. The updater does not open or save the NX part.

The catalog stays at schema 1. `version` is the base release; optional `release_version` is its full version. Optional `release_date` (YYYY-MM-DD) belongs to that specific release. Missing or invalid dates display as a dash. The date field does not raise the minimum version for old clients. [Publishing](publishing.md).
