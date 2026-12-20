# Languages
The panel comes in 13 languages:

| Code | Language | Code | Language |
| --- | --- | --- | --- |
| `en` | English | `nl` | Nederlands |
| `de` | Deutsch | `pl` | Polski |
| `es` | Español | `pt-BR` | Português (Brasil) |
| `fr` | Français | `ru` | Русский |
| `hu` | Magyar | `tr` | Türkçe |
| `lv` | Latviešu | `uk` | Українська |
| | | `zh-Hans` | 简体中文 |

## Which Language People See
1. The language they picked with the picker in the footer (remembered in their browser).
2. Else the site's default language, set under **Site settings → Appearance** (Auto = each browser's own).
3. Else their browser's language, if the panel has it, else English.

Names that come from the servers, like map, mode and setting names, are shown as the server sends them. Country names come from the browser, in the page's language.

## Changing or Adding a Translation
The texts are in `src/GmmPanel/lang/<code>.json`: each key is the English text, and its value is the translation.

1. Edit the file, or copy `en.json` to a new `<code>.json` for a new language and add it to `Lang.Languages` in `src/GmmPanel/Data/Lang.cs`.
2. Check that every file has every key:
   ```bash
   dotnet run --project tools/LangTool -- check
   ```
3. `missing` lists texts in the pages that no file has yet, and `add rows.json` adds new texts to every file at once
   (`--after "Key"` puts them after that key, next to related texts):
   ```json
   { "Send reply": { "de": "Antwort senden", "es": "Enviar respuesta", "fr": "Envoyer la réponse" } }
   ```

Please send a pull request with your translation. See [Contributing](https://github.com/nickj609/GameModeManager-WebPanel/blob/main/CONTRIBUTING.md).

## Counts
A text with a count, like `{0} new players`, has a one form and a plural. Polish, Russian and Ukrainian also have a form for 2-4, 22-24 and so on (`few`), and Latvian one for counts ending in 0 or 11-19 (`zero`). Each is its own key, the plural with `|` and the form:
```json
"{0} new players": "{0} nowych graczy",
"{0} new players|few": "{0} nowi gracze",
```
The plural's own text covers every other count. `check` lists the forms a language still needs. Which count takes which form follows Unicode's CLDR rules (`src/GmmPanel/Data/Plurals.cs`).
