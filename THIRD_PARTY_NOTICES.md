# Сторонние ресурсы

**Русский** | [English](THIRD_PARTY_NOTICES.en.md)

## Twemoji

В редакциях `scripts/NX_Postprocess_To_Machine.cs` до V1.39 использовался встроенный PNG Twemoji «folded hands» (`1f64f.png`). В V1.39 значок удалён; сведения ниже сохранены для предыдущих редакций в истории репозитория.

- Автор ресурса: Twitter, Inc. и участники проекта Twemoji.
- Источник: [Twemoji v14.0.2, 72×72, 1f64f.png](https://github.com/twitter/twemoji/blob/v14.0.2/assets/72x72/1f64f.png).
- Графика распространяется под [Creative Commons Attribution 4.0 International](https://creativecommons.org/licenses/by/4.0/); см. также [лицензию графики Twemoji](https://github.com/twitter/twemoji/blob/v14.0.2/LICENSE-GRAPHICS).
- PNG встраивался без изменений; при отображении масштабировался интерфейсом.

MIT проекта не заменяет лицензию этой графики.

## Шрифт ЕСКД

Владелец проекта подтвердил право открыто распространять точную редакцию GOST type A Italic v111 в составе журнала ЕСКД. Начиная с V1.47 публичный исходник содержит шрифт размером 57 764 байта с SHA-256 `373668d649781dc756f7a623f3e411cb4532f0d51e243e583f4a65fffbee368b`. Исходное уведомление об авторских правах ASCON Ltd. сохранено в шрифте. Лицензия MIT репозитория относится к коду и не меняет лицензию шрифта. См. [настройки шрифта](docs/configuration.md#встроенный-шрифт).

## Siemens NX / Designcenter

NXOpen предоставляется установленной Siemens NX / Designcenter. Программное обеспечение Siemens, модели, производственные постпроцессоры и корпоративные данные в этот репозиторий не входят. Названия продуктов используются для указания целевой среды проекта.

## Microsoft WebView2

Журналы DXF, PATTERN_CURVE и апдейтер скриптов включают неизменённый загрузчик Microsoft WebView2 для x64 из официального пакета [Microsoft.Web.WebView2 1.0.2903.40](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.2903.40). Уведомление Microsoft и полный текст лицензии сохранены в выдаваемом исходном файле. Сам WebView2 Runtime устанавливается отдельно.

## Inter

В апдейтере, `scripts/Setup_card.py` и `scripts/POSTPROCESSING_MENU.cs` используются неизменённые WOFF2-наборы Inter 4.001 с латиницей и кириллицей. Copyright 2016 The Inter Project Authors. Полная лицензия SIL Open Font License 1.1 включена в CSS: [fonts.css](tools/updater_ui/fonts.css).
