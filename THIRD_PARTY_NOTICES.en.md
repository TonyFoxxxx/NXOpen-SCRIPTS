# Third-party notices

[Русский](THIRD_PARTY_NOTICES.md) | **English**

The repository's [MIT License](LICENSE) applies to its source code. Separately licensed resources retain their own terms.

## Twemoji

Postprocessing versions before V1.39 embedded the Twemoji folded-hands image (`1f64f`). It was removed in V1.39; this notice is retained for repository history.

- Copyright: Twitter, Inc. and contributors.
- [Original PNG, Twemoji v14.0.2](https://github.com/twitter/twemoji/blob/v14.0.2/assets/72x72/1f64f.png).
- Graphics license: [Creative Commons Attribution 4.0](https://creativecommons.org/licenses/by/4.0/).
- [Upstream graphics license](https://github.com/twitter/twemoji/blob/v14.0.2/LICENSE-GRAPHICS).

The original graphic was unmodified and scaled for display in the UI. The repository's MIT License does not replace the graphic's license.

## ESKD font

The project owner confirmed the right to publicly distribute the exact GOST type A Italic v111 in the ESKD journal. Since V1.47 the GitHub source contains the 57,764-byte font with SHA-256 `373668d649781dc756f7a623f3e411cb4532f0d51e243e583f4a65fffbee368b`. The font retains its original ASCON Ltd. copyright notice. The repository's MIT license covers the code and does not relicense the font. See [font setup](docs/en/configuration.md#bundled-font).

## Siemens NX / NXOpen

NXOpen is provided with Siemens software. This repository does not distribute Siemens software, production postprocessors, models or corporate data. Product names identify the intended software environment.

## Microsoft WebView2

The DXF, PATTERN_CURVE and script updater journals include the unmodified Microsoft x64 WebView2 loader from the official [Microsoft.Web.WebView2 1.0.2903.40](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.2903.40). The delivered source file includes the original Microsoft copyright and license. The WebView2 Runtime is installed separately.

## Inter

The updater, `scripts/Setup_card.py` and `scripts/POSTPROCESSING_MENU.cs` include unmodified Latin and Cyrillic WOFF2 subsets of Inter 4.001. Copyright 2016 The Inter Project Authors. The full SIL Open Font License 1.1 is included in the bundled CSS: [fonts.css](tools/updater_ui/fonts.css).
