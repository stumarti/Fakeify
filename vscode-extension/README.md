# Fakeify for VS Code

Turn real data into realistic fake data without leaving the editor — same structure, same types,
safe to paste into AI agents, tickets, tests and docs.

![Fakeify](https://raw.githubusercontent.com/stumarti/Fakeify/main/docs/icon.png)

## Commands

Right-click in an editor → **Fakeify**, or use the Command Palette (`Ctrl+Shift+P` → "Fakeify"):

| Command | What it does | Shortcut |
|---|---|---|
| **Open Fake Copy** | Fakeify the selection (or the whole file) into a new tab beside it. Your file is untouched. | `Ctrl+Alt+F` |
| **Replace With Fake Data** | Replace the selection (or file) in place. | |
| **Copy Fake Version** | Put a fake version on the clipboard. | |
| **Paste Clipboard as Fake Data** | Paste the clipboard, fakeified. | `Ctrl+Alt+Shift+V` |

Also available from the Explorer: right-click a file → **Open Fake Copy**.

## Formats

JSON, JSON Lines, XML/SOAP, HTML, CSV, TSV, YAML, INI, TOML, .env, .properties, SQL inserts/updates,
Markdown tables, query strings, raw HTTP requests/responses and plain text / logs. The file's language
picks the format; selections are auto-detected.

## Settings

- `fakeify.consistentValues` — the same real value always maps to the same fake value (default on).
- `fakeify.seed` — set a number for reproducible output.
- `fakeify.cliPath` — use your own `fakeify` binary instead of the bundled one.

Everything runs locally; nothing is sent anywhere.
