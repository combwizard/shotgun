# File names

Every image saved to the folder is named from a pattern: text with tokens in braces, such as `{yyyy}`, that are filled in when the image is saved. This page lists the tokens and the rules that keep every name safe for Windows.

The pattern is the **File name** row under **Settings > Output > Folder**. The extension is always `.png`.

## The pattern

The default pattern is:

```text
{yyyy}-{MM}-{dd}_{HH}-{mm}-{ss}
```

An image captured on 12 November 2026 at 14:03:22 is saved as `2026-11-12_14-03-22.png`.

Anything in the pattern that is not a token is copied as it is, then cleaned up by the [rules below](#what-a-name-may-contain). The date and time are when the screen froze, that is, when you pressed the shortcut, not when you pressed **Done**.

## Tokens

Tokens are case-sensitive: `{MM}` is the month and `{mm}` the minute. The examples are for 12 November 2026 at 14:03:22.517, on the second monitor, with the counter at 7.

| Token | Meaning | Example |
| --- | --- | --- |
| `{yyyy}` | Year, 4 digits | `2026` |
| `{yy}` | Year, 2 digits | `26` |
| `{MM}` | Month, 01 to 12 | `11` |
| `{dd}` | Day, 01 to 31 | `12` |
| `{HH}` | Hour, 00 to 23 | `14` |
| `{hh}` | Hour, 01 to 12 | `02` |
| `{tt}` | `AM` or `PM` | `PM` |
| `{mm}` | Minute | `03` |
| `{ss}` | Second | `22` |
| `{fff}` | Millisecond | `517` |
| `{counter}` | A number that increases with every saved image that uses it | `7` |
| `{monitor}` | The monitor the region is on (1 = primary) | `2` |

Every number but the counter and the monitor has a fixed width with leading zeros. `{tt}` is always the English `AM` or `PM`, whatever your Windows language.

There is no token for the window title.

### The counter

The counter starts at 1. Each image saved with a pattern that contains `{counter}` takes the current number, and the counter moves on by one. It does not move:

- when the pattern has no `{counter}`,
- when you only copy to the clipboard,
- when the image could not be written to the spool on this PC (the number is given back, so there is no gap).

An image that waits in the spool because the save folder is unreachable already has its number and its name.

The counter never resets by itself. It is stored in `settings.json` as `nextCounter` (see [Files and logs](files.md#editing-settingsjson-by-hand)). It is app state, not a setting: Undo, Redo and reset to default in Settings leave it alone. To start again at 1, quit Shotgun, set `"nextCounter": 1` and start Shotgun.

### The monitor number

`{monitor}` is the number of the monitor that holds the centre of the region. Monitor 1 is the primary monitor; the others are numbered from left to right, and top to bottom where two share a left edge. A region that spans two monitors gets the number of the one under its centre.

## The preview and the chips

Under the pattern box, the row shows:

- **Token chips**, one per token. A click inserts the token where the text cursor is. Each chip's tooltip says what it means. You can also type tokens.
- **Preview**, the name an image saved now would get, with `.png`. It uses the current time, monitor 1 and the counter's next value, and does not take a number.
- A note in italics when the name had to be changed to be safe, for example "Characters other than letters, digits, space and -\_.() were replaced with \_."

Every valid change applies at once. **Esc** puts back the pattern in use.

## What a name may contain

After the tokens are filled in, the name is cleaned up:

| Rule | Example |
| --- | --- |
| Letters and digits of any script are kept, with their accents. | `Ärger`, `スクリーン` |
| Space, `-`, `_`, `.`, `(` and `)` are kept. | `shot (2)` |
| Every other run of characters becomes one `_`. This includes `\`, `/`, `:`, `*`, `?`, `"`, `<`, `>`, the vertical bar, `#`, `{`, `}` and emoji. | `bug #42: x` becomes `bug _42_ x` |
| Any kind of space becomes a plain space, and several in a row become one. | |
| Dots and spaces at the start and end are removed. | `..notes.` becomes `notes` |
| Windows' reserved device names get a `_` in front, with or without an extension: `CON`, `PRN`, `AUX`, `NUL`, `COM0` to `COM9` and `LPT0` to `LPT9`, in any case. | `CON` becomes `_CON`, `nul.x` becomes `_nul.x` |
| The name is cut to 120 characters (before `-1` and `.png`). | |

Because `\` and `/` are always replaced, a pattern cannot create subfolders. Every file lands directly in the save folder.

## Patterns Settings refuses

The **File name** row refuses a pattern in these cases and shows why under the row. Files keep the pattern in use until the new one is valid, and the preview is dimmed meanwhile.

| You type | Message |
| --- | --- |
| Nothing | "Enter a pattern, for example {yyyy}-{MM}-{dd}_{HH}-{mm}-{ss}. Files are still named with the pattern in use until this one is valid." |
| An unknown token, such as `{date}` or `{YYYY}` | "Unknown token {date}. Files are still named with the pattern in use until this one is valid." |
| Only characters that are removed, such as `...` | "Nothing is left of this pattern after removing characters Windows does not allow. Files are still named with the pattern in use until this one is valid." |

A pattern written into `settings.json` by hand is used as it is, even one the row would refuse:

- An unknown token is written into the name as text, cleaned up like any text: `{date}` becomes `_date_`.
- A pattern that leaves nothing usable falls back to the default pattern.
- An empty pattern is replaced by the default when Shotgun starts.

The row then says so, for example: "This saved pattern is the one in use: Shotgun does not know {date}, so it is written into file names as text. Edit it, or reset it to the default."

## Collisions

If the save folder already holds a file with the same name, the new file gets `-1`, then `-2` and so on, before `.png`. Shotgun never overwrites a file, and it checks the name again at the moment of the rename, so two images saved at the same second are both kept:

```text
2026-11-12_14-03-22.png
2026-11-12_14-03-22-1.png
2026-11-12_14-03-22-2.png
```

If you save often within one second, add `{fff}` to the pattern to avoid the suffixes.

## Examples

All for 12 November 2026 at 14:03:22.517, on monitor 2, with the counter at 7:

| Pattern | File name |
| --- | --- |
| `{yyyy}-{MM}-{dd}_{HH}-{mm}-{ss}` | `2026-11-12_14-03-22.png` |
| `Shotgun {yyyy}{MM}{dd}-{counter}` | `Shotgun 20261112-7.png` |
| `{dd}.{MM}.{yy} {hh}.{mm} {tt}` | `12.11.26 02.03 PM.png` |
| `screen{monitor}_{HH}{mm}{ss}{fff}` | `screen2_140322517.png` |
| `Ticket 1234 ({counter})` | `Ticket 1234 (7).png` |
| `bug #42: {yyyy}-{MM}-{dd}` | `bug _42_ 2026-11-12.png` |
| `CON` | `_CON.png` |
