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

1. Edit the file, or copy `en.json` to a new `<code>.json` for a new language and add it to `Lang.Languages` in `src/GmmPanel/Data/Lang.cs`. A new language also needs these, or it gets English's:
   - The order of a date: `Lang.Date` in the same file, and the short one in `Format.Short` in `src/GmmPanel/Pages/Format.cs`.
   - Its number marks: `Marks` in `Lang.cs` (see [Numbers](#numbers)).
   - Its plural forms: `Category` and `Needed` in `src/GmmPanel/Data/Plurals.cs` (see [Counts](#counts)).
   - Its words for the checks below: `tools/LangTool/Words.cs`.
2. Check that every file has every key:
   ```bash
   dotnet run --project tools/LangTool -- check
   ```
   It also warns about a second word for something the language already has a word for, the wrong form of address (*du* and
   *Sie*) and straight quotes. The words each language uses are in `tools/LangTool/Words.cs`.
3. `missing` lists texts in the pages that no file has yet, and `add rows.json` adds new texts to every file at once
   (`--after "Key"` puts them after that key, next to related texts):
   ```json
   { "Send reply": { "de": "Antwort senden", "es": "Enviar respuesta", "fr": "Envoyer la réponse" } }
   ```

4. `unused` lists texts nothing shows any more. The panel also translates what the plugin sends, so give it the plugin's source:
   ```bash
   dotnet run --project tools/LangTool -- unused ../GameModeManager/src
   ```

Please send a pull request with your translation. See [Contributing](https://github.com/nickj609/GameModeManager-WebPanel/blob/main/CONTRIBUTING.md).

## Counts
A text with a count, like `{0} new players`, has a one form and a plural. Polish, Russian and Ukrainian also have a form for 2-4, 22-24 and so on (`few`), and Latvian one for counts ending in 0 or 11-19 (`zero`). Each is its own key, the plural with `|` and the form:
```json
"{0} new players": "{0} nowych graczy",
"{0} new players|few": "{0} nowi gracze",
```
The plural's own text covers every other count. `check` lists the forms a language still needs. Which count takes which form follows Unicode's CLDR rules (`src/GmmPanel/Data/Plurals.cs`).

Lengths of time are whole words in every form (`{0} minutes ago`, `{0} days`), not abbreviations, so each language can give the count its grammar.

## One Word, Two Uses
An English word can need two translations: **Next** is the next page in one place and the next map in another. The second use has a key of its own, the word with `|` and what it's for (`T("Next", "map")` in the code):
```json
"Next": "Weiter",
"Next|map": "Als Nächstes",
```
In `en.json` the text is only the word (`"Next|map": "Next"`). A `|` with a space before it isn't a use but part of the text, as in the samples Site settings shows (`Perk | explanation`): translate the words around it and keep the `|`.

## Numbers
Counts, points and sizes are written with each language's own marks, from CLDR (`Lang.Num`, `Lang.Percent` in `src/GmmPanel/Data/Lang.cs`):

| | Thousands | Decimal | Percent |
| --- | --- | --- | --- |
| `en`, `zh-Hans` | 1,234 | 1.5 | 42% |
| `de` | 1.234 | 1,5 | 42 % |
| `es` | 1234, 12.345 | 1,5 | 42 % |
| `fr` | 1 234 (narrow space) | 1,5 | 42 % |
| `nl`, `pt-BR` | 1.234 | 1,5 | 42% |
| `tr` | 1.234 | 1,5 | %42 |
| `pl` | 1234, 12 345 | 1,5 | 42% |
| `hu`, `lv`, `uk` | 1 234 | 1,5 | 42% |
| `ru` | 1 234 | 1,5 | 42 % |

The spaces don't break. Units are texts like any other (`{0} KB`, `{0} ms`), so French can say `Ko`.

## Words
One word for each thing, on every page, in the fewest words of the term well-known products use. A translation keeps
the same one throughout too.

| Say | Not |
| --- | --- |
| Connect (to a server) | Join |
| Last seen | Last online, Last on |
| Online for | On for |
| Top players this week | Regulars this week, Most played this week |
| Linked accounts | Shared IPs |
| Appeals & reports | Tickets |
| Dashboard (staff, all servers) | Servers, All servers |
| Sign in through Steam | Sign in with Steam |
| Site name | Community name |
| Display name | — |
| Mute and gag (both at once) | Silence |
| Expired (a ban or mute whose end has passed) | Ended |

No colons or semicolons in the panel's texts, in any language.

## What `check` Looks For
Besides missing keys, plural forms and a text in `en.json` that isn't its key, `check` reads the pages for text that would stay English:

- Text between tags, and `title`, `aria-label`, `placeholder`, `alt` and confirm texts, not given to `T()`.
- Sentences left in a page's code, and words in CSS `content` (put them in the page and use `content: attr(data-...)`).
- Words a page's own helper returns (`@Applies(...)`), and names drawn from a list in the panel's code (`foreach (var (id, name) in SiteLook.Fonts)`, then `@name`).
- `F()` with a count before a plural noun (`F("{0} days", n)`): use `N(n, "{0} day", "{0} days")`.
- A colon or semicolon in a translation whose English has none. The panel's texts use neither, in any language: say it
  the way the language does (Hungarian `a(z) {0} szerveren`, Russian `{0} в игре`), or with a dash.

It also warns, without failing, about:

- A word the [glossary](#words) replaces, in the English texts (`tools/LangTool/Glossary.cs`, which lists the exceptions).
- English that a page's C# hands to the page without `T()`: a `Label`, `Title`, `Message` or `Problem` set to a text,
  a form's or command's answer (`Done("Saved.")`), or a label of two words or more given to a new record.

Names and code stay as they are: GameModeManager, Steam, SteamID, CS2, K/D, HS%, RCON, commands like `@css/ban` and
`mp_teamname_1`, URLs and numbers. The list is `Names` in `tools/LangTool/Razor.cs`.

It also measures labels that sit in a fixed width in every language, in the panel's font, as GameModeManager's menu rows
fit 24 characters. A longer one is cut with "..." or wraps:

| Where | Room |
| --- | --- |
| Admin sidebar links | 164 px, 130 px with a waiting count |
| Site settings' section rail | 164 px |
| My profile and a player's page, section rail | 194 px, 160 px with a count |
| Header links | 110 px |

When one is too wide, `check` names the language and its width: use a shorter word for the same thing.
