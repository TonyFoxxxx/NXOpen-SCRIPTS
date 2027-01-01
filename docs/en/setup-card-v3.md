# Setup_card_V3.08

[Русский](../setup-card-v3.md) | **English**

[Setup_card.py](../../scripts/Setup_card.py) · [All scripts](../../README.en.md#scripts)

## Latest release

**V3.08 · 2027-01-02**

The **Выбор установов** (Select setups) window shows **Установ 1** (Setup 1), **Установ 2** (Setup 2) and so on for checked programs. The operation count is still on the right.

The numbers follow the checked folders from top to bottom in **Program Order**, regardless of click order. Clearing a check closes the gap. Searching or collapsing a branch keeps the numbers of hidden selections. The labels appear only in the setup picker and leave program names and MCS labels unchanged.

### Previous release V3.07 · 2027-01-02

If you have not saved a preference, the first menu you open displays **Быстрый запуск скриптов**. The **Оставить WebView2 работать в фоне** checkbox is initially checked. Select **Продолжить** to save your choice. Clear the checkbox first to release WebView2 when the script closes. Closing the prompt with × or Esc leaves the choice unsaved and shows the prompt again on the next launch.

When enabled, WebView2 uses some RAM until NX exits. The first menu can still take time to load. The scripts start WebView2 on demand. Windows and NX startup settings stay unchanged.

To change your choice, use the sliders next to the close button in the main menu. Select **Применить** to save the change. All scripts that support fast startup share the Windows user preference `HKCU\Software\NXOpen-Scripts\WebView2\KeepAlive`.

The card viewer runs in its own process with the same browser profile. Browser autosave for an open card remains independent of this checkbox.

### Previous release

**V3.05 · 2027-01-01**

- Reading vertices and normals from triangular NX meshes is faster on Windows. The journal determines the buffer size once per model and falls back to the standard NXOpen reader when the fast path is unavailable. The selected precision is preserved.
- Enable **3D-модель на первом листе** and move the **Точность сетки** slider. Move left for speed or right for finer detail. The label shows the linear and angular tolerances. At 100% these are 0.01 mm and 3°, at 50% they are 0.02 mm and 6°. At 1–3% the angular tolerance is capped at 75° so NX accepts the setting. These settings affect the card preview only. Part geometry and machining tolerances stay unchanged.
- The slider remembers its last position even after **×**, **Отмена** (Cancel) or Esc. Other first-menu changes are saved only on confirmation. Legacy numeric precision values remain unrounded until the slider moves. The separate triangle limit still defaults to 500,000.
- Stopping mesh generation in **Work in Progress** acknowledges the abort and rolls back the temporary mesh. The journal skips per-face retries and leaves the existing card intact. If NX returns error 66 while reading the work part on the next launch, the journal clears the stop request and retries that read once.
- Tab focus is indicated by a purple ring with no underline. Press Enter to activate the focused button.

### Previous release V3.04 · 2027-01-01

- Closing the first menu with **×** cancels the run. Folder selections and option changes are discarded. The journal does not process operations or create HTML.
- The WebView2 window and browser autosave service run in separate processes. The journal communicates with them without background threads and closes its channels before returning to NX. Subsequent launches reuse the window. Browser autosave remains available until NX exits.
- When NX shuts down, the journal does not restart the menu or open a fallback dialog. Both helper processes exit with the session.
- If an older version ran in the current session, save changes to the part and any open cards. Test V3.04 in a fresh NX session. Existing cards do not need to be regenerated.

### Previous release V3.03 · 2026-12-31

- In **+ Ячейки изображений** (Add image cells), the grid highlights the selection as you move the pointer or use the arrow keys. Choosing **3 × 2** highlights six cells. Each selected cell also has a dot. Press **Esc** or click the close button to cancel the preview.
- A4 tables use rounded corners and fine grid lines. Lavender highlights mark the total time, **T** and **Time** column headers, XYZ datums and key setup fields. Timing calculations and operation order are unchanged.
- The **Копировать всё** (Copy all) and **Закрыть** (Close) buttons in the final report keep their original size and position on the right after removing the borders.
- To update an existing card, save manual HTML edits and export the required setups again from NX.

### Previous release V3.02 · 2026-12-31

- After the first run, the WebView2 window stays loaded and hidden between calls in the same NX session. When NX starts a new Python interpreter, the journal reconnects to that window and loads the current project. The viewer exits with NX.
- The settings pane shows the number of available assembly components. If any are unsuppressed, the journal offers per-setup selection after the tool number check. For a standalone part or a fully suppressed assembly, it explains why the prompt is skipped. Individual bodies are outside the assembly component list.
- Progress remains above NX without taking focus. The window hides before each capture and reappears afterwards.
- Three equally sized, borderless buttons span the multiple-MCS and duplicate-tool-number dialogs. The two final report actions stay compact on the right.
- The A4 sheets use updated headers, XYZ datums, time summaries, tool lists and operation tables. Editor buttons and close controls share SmartBook styling. Save manual edits before regenerating an existing card to apply the new layout.

### Previous release V3.01 · 2026-12-31

- Closing the panel hides it and keeps WebView2 loaded until NX exits. On the next run the journal reads the current project and confirmed settings again. It clears the filter and unconfirmed selections.
- The panel runs in a separate process. Switching to a screenshot tool and copying a capture preserves the current selection. A brief rendering pause or GPU restart no longer switches to the old UI.
- If the browser or renderer exits during selection, the journal tries once to restore the panel with the current selections and options. Another failure produces an error. Native dialogs remain available if WebView2 cannot start initially.
- Under **Описание инструмента**, choose **Только диаметр** (diameter only) or **Диаметр и номера** (diameter and numbers). A check mark indicates the current choice. Use the arrow keys to move, **Enter** to confirm and **Esc** to close the list without changing the format.

### Previous release V3 · 2026-12-30

This standalone SmartBook edition shows individual setup times and the card total on the first sheet. Its WebView2 panel handles searchable folder selection, preparation options, MCS choices, components, progress and the report. The HTML editor has a new screen theme and retains A4 printing.

## Installation and launch

1. Select **Setup_card_V3.08** in the updater and apply the update. Keep the NX button pointing at `Setup_card.py`. The original `NX_Setup_Prototype.py` stays in place.
2. Open the CAM project on Windows x64 and use **Journal → Play**. The new panel requires Microsoft Edge WebView2 Runtime and a compatible Designcenter 2606 or NX updater loader. The journal uses the existing loader and the shared NX scripts WebView2 profile.
3. Both editions share the project HTML, user options and component selections. The next export applies the selected edition’s styling. Save manual changes before exporting again.

## Create a card

1. Find **Program Order** folders by name or path. Search preserves checked items. Each checked folder produces a single setup. Its number appears next to the operation count. Clear a parent to choose a child.
2. On the right, set operation numbering, Description, Zmin and the faceted model. The first three options can edit NX data. With the model off, NX uses the current view. Choose **Далее** (Next) to confirm.
3. When several MCS frames are present, keep the first or choose **Выводить несколько MCS**. Select at least one frame for each setup.
4. If assembly components are required, specify them per setup. **Как в NX** restores the original visibility for the active setup. Check the preview in NX and choose **Создать карту**. Closing the dialog cancels selection.
5. Copy the full report if needed. The card opens in a browser for saving and printing. See [regenerating an existing card](setup-card.md#regenerating).

[Timing rules](setup-card.md#latest-release) · [Options, editing, saving and printing](setup-card.md)
