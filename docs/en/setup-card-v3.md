# Setup_card_V3.0

[Русский](../setup-card-v3.md) | **English**

[Setup_card.py](../../scripts/Setup_card.py) · [All scripts](../../README.en.md#scripts)

## Latest release

**V3 · 2026-12-30**

This standalone SmartBook edition shows individual setup times and the card total on the first sheet. Its WebView2 panel handles searchable folder selection, preparation options, MCS choices, components, progress and the report. The HTML editor has a new screen theme and retains A4 printing.

## Installation and launch

1. In the updater, select the new **Setup_card_V3.0** entry and apply it. The catalog uses the major version **V3**. Point a second NX button at `Setup_card.py`. The original `NX_Setup_Prototype.py` stays in place.
2. Open the CAM project on Windows x64 and use **Journal → Play**. The new panel requires Microsoft Edge WebView2 Runtime and a compatible Designcenter 2606 or NX updater loader. The journal uses the existing loader and the shared NX scripts WebView2 profile. If WebView2 is unavailable, the native dialogs remain available.
3. Both editions share the project HTML, user options and component selections. The next export applies the selected edition’s styling. Save manual changes before exporting again.

## Create a card

1. Find **Program Order** folders by name or path. Search preserves checked items. Each checked folder produces a single setup. Clear a parent to choose a child.
2. On the right, set operation numbering, Description, Zmin and the faceted model. The first three options can edit NX data. With the model off, NX uses the current view. Choose **Далее** (Next) to confirm.
3. When several MCS frames are present, keep the first or choose **Выводить несколько MCS**. Select at least one frame for each setup.
4. If assembly components are required, specify them per setup. **Как в NX** restores the original visibility for the active setup. Check the preview in NX and choose **Создать карту**. Closing the dialog cancels selection.
5. Copy the full report if needed. The card opens in a browser for saving and printing. See [regenerating an existing card](setup-card.md#regenerating).

[Timing rules](setup-card.md#latest-release) · [Options, editing, saving and printing](setup-card.md)
