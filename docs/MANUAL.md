<p align="center"><img src="icon.png" width="88" alt="Fakeify icon"></p>

# Fakeify user manual

Fakeify turns real data into realistic fake data. The structure, field names, formatting and types stay exactly the same,
and every value is swapped for a believable fake one. Use it whenever you want to show data to an AI agent, a colleague,
a bug report or a demo without showing the real thing.

**Contents**

1. [Install](#1-install)
2. [The Windows app](#2-the-windows-app)
3. [Options](#3-options) · [Aggressiveness](#aggressiveness)
4. [Seeing what changed](#4-seeing-what-changed)
5. [The agent server](#5-the-agent-server)
6. [VS Code extension](#6-vs-code-extension)
7. [Command line](#7-command-line)
8. [Standalone server and Docker](#8-standalone-server-and-docker)
   · [Python and pytest](#python-and-pytest)
9. [Supported formats](#9-supported-formats)
10. [How values are faked](#10-how-values-are-faked)
11. [Privacy and safety](#11-privacy-and-safety)
12. [Troubleshooting](#12-troubleshooting)
13. [Keyboard shortcuts](#13-keyboard-shortcuts)

---

## 1. Install

Download from the [Releases page](https://github.com/stumarti/Fakeify/releases).

**The easy way: `Fakeify-Setup-<version>.exe`.** Run it and pick what you want:

- **Fakeify app** (always), with Start menu and optional desktop shortcuts
- **Command line** — `fakeify`, added to your PATH
- **Agent server** — `fakeify-server` (the app has it built in too), with a Start menu shortcut
- **VS Code extension** — offered when VS Code is installed
- **Python package and pytest fixture** — offered when Python is installed (`pip install --user`)

It installs for your user only, without admin rights; choose *Install for all users* when asked to install machine-wide.
Uninstall from **Settings → Apps** — it also removes the PATH entry, the VS Code extension and the Python package.
Silent install: `Fakeify-Setup-<version>.exe /VERYSILENT /COMPONENTS=app,cli,server,vscode,python /TASKS=addtopath`.

Or download the pieces individually:

| File | What it is |
|---|---|
| `Fakeify.exe` | The Windows app. Runs on any 64-bit Windows 10/11 PC, nothing to install. **Start here.** |
| `Fakeify-small.exe` | The same app as a tiny download. Needs Microsoft's free [.NET 8 Desktop Runtime and ASP.NET Core Runtime](https://dotnet.microsoft.com/download/dotnet/8.0). |
| `fakeify-vscode-<platform>.vsix` | The VS Code extension. |
| `fakeify-server-<platform>` | The agent server without the app (for servers, Docker, other OSes). |
| `fakeify-cli-<platform>` | The command-line tool. |

The standalone `Fakeify.exe` needs no installation: put it anywhere (Desktop, `C:\Tools`…) and double-click it.
Either way, nothing is written outside the install folder and `%APPDATA%\Fakeify`, where your preferences are kept.

> **Windows SmartScreen** may say "Windows protected your PC" because the files aren't code-signed.
> Click **More info → Run anyway**. You only need to do this once.

### Updates

Fakeify checks GitHub once a day for a newer **published** release (drafts don't count). When there is one, an
**⬆ Update to x.y.z** link appears on the right of the status bar. Click it to see what's new, then **Install now**,
**Later** or **Skip this version**.

- Installed with `Fakeify-Setup`: the new installer runs silently, closes Fakeify and reopens it.
- Running a standalone `Fakeify.exe`: the new exe replaces the old one and Fakeify restarts. (It needs to be in a folder you can write to.)

Downloads come only from this repository's GitHub releases and are checked against the SHA-256 GitHub publishes for
each file. **About → Check for updates** checks right away; untick *Check automatically once a day* to stop the daily
check. The VS Code extension shows a notice for new releases too (setting `fakeify.checkForUpdates`).


## 2. The Windows app

![The Fakeify window](screenshot.png)

The window has four parts, top to bottom:

1. **Action bar** — what you do most:
   - **Paste & Fakeify** — takes whatever is on your clipboard, puts it on the left, fakeifies it and (by default) copies the fake version back to your clipboard. One click and you can paste straight into your AI chat.
   - **Fakeify** — run again on what's on the left. You get fresh random values each time.
   - **Copy result** — copy the fake data.
   - **Clear** — empty both sides.
   - On the right: **Agent server** (see [section 5](#5-the-agent-server)), **Manual** (this page) and **About**.
2. **Options bar** — how Fakeify behaves and what you see (see [section 3](#3-options)).
3. **Real data** (left) and **Fake data** (right). You can type, paste or drop a file into the left side. The right side is read-only.
4. **Status bar** — what just happened ("Replaced 15 values…") and, on the right, the format that was detected.

### The quickest way to use it

- Copy something → click **Paste & Fakeify** → paste into your chat. Done.
- Or just paste into the left side with `Ctrl+V` — with **Live fakeify** on (the default), the right side updates immediately.
- Or type on the left — the right side updates a moment after you stop typing.
- Or drag a file from Explorer onto the window.

## 3. Options

| Option | What it does |
|---|---|
| **Format** | *Auto-detect* (default) works out the format by itself. Pick a format if the guess is wrong — for example a CSV that only has one column. |
| **View** | *Side by side* (default), *Real data only* or *Fake data only*. Single views give you the full width for wide data. |
| **Aggressiveness** | From *Light* to *Maximum* — see [below](#aggressiveness). |
| **Live fakeify** | Fakeify automatically on paste and a moment after you stop typing. Turn it off to only fakeify when you click a button. Live updates while you type never overwrite your clipboard. |
| **Highlight** | Colour every replaced value (see [section 4](#4-seeing-what-changed)). |
| **Keep keys** | On (default): keys, property names, nested keys and column headers are **never** changed. Off: keys that are themselves data — emails, IDs like `C-5521`, UUIDs, dates, IPs, phone numbers — are faked too (for example `{"sarah@corp.com": {...}}` becomes `{"lreed@example.org": {...}}`). Ordinary names like `first_name` are always kept. |
| **Consistent** | The same real value always becomes the same fake value within one run. Customer `C-5521` in one row and `C-5521` in another row both become, say, `C-9083`, so joins, IDs and repeated emails still make sense. Turn it off to make every occurrence different. |
| **Auto-copy** | Put the fake version on your clipboard straight after **Paste & Fakeify**, **Fakeify** or a paste. |

Your choices are remembered the next time you open Fakeify.

### Aggressiveness

Click the **Aggressiveness** button in the options bar (the five coloured bars). Drag or click along the line to pick a
level, or flip individual switches. Higher levels switch more of them on; any hand-made mix shows as **Custom**.

![Aggressiveness panel](screenshot-aggressiveness.png)

| Level | What changes |
|---|---|
| **1 · Light** | Only personal and identifying values: names, emails, phones, addresses, IDs, dates, money, free-text names. Statuses, flags, small numbers, code prefixes and sentence wording stay. |
| **2 · Gentle** | + statuses and categories are swapped (`active` → `pending`). |
| **3 · Balanced** *(default)* | + booleans and small numbers (0/1 flags, counts) change too. |
| **4 · Aggressive** | + every occurrence gets its own fake value, every word in sentences is replaced, code prefixes and URL paths change, dates can move anywhere, and keys that are data (emails, IDs) are faked. |
| **5 · Maximum** | + every key, property name, column header and XML element name is renamed. Nothing readable from the original is left — only the structure. |

| Switch | On from |
|---|---|
| Replace statuses and categories | Gentle |
| Replace true / false | Balanced |
| Replace small numbers and flags | Balanced |
| Different fake for every occurrence *(the opposite of consistent values)* | Aggressive |
| Replace every word in sentences | Aggressive |
| Replace code prefixes (`ORD-`, `sk_test_`) | Aggressive |
| Replace URL paths and versions | Aggressive |
| Move dates anywhere (1970–2035) | Aggressive |
| Fake keys that are data | Aggressive |
| Rename every key and header | Maximum |

Renamed keys are always consistent (the same key gets the same new name everywhere), so the structure still holds together
even when values aren't consistent. The agent server started from the app uses the same aggressiveness.

## 4. Seeing what changed

With **Highlight changes** on, every value Fakeify replaced is coloured:

- **red** on the real side — what was there,
- **green** on the fake side — what it became.

Keys, column names, punctuation and anything that wasn't changed stay uncoloured, so you can check at a glance that
nothing sensitive slipped through.

- Press **F8** to jump to the next change, **Shift+F8** for the previous one. Click in either side first to choose which side to jump in.
- In **side by side** view, both sides scroll together.
- Editing the left side removes its colours until the next fakeify (the colours would no longer match).
- Very large texts (several MB) skip highlighting to keep the app fast.

## 5. The agent server

The agent server lets an AI agent **fetch live websites and APIs through Fakeify**. The agent gets the real response
back — same structure, same fields, same types — but with every value faked.

![How the agent server works](how-it-works.svg)

### Start it

1. Click **Agent server** in the action bar. A panel opens at the bottom.
2. Click **Start server**. The status turns green: *Running at http://127.0.0.1:5577*.
3. Click **Copy agent instructions** and paste the text into your agent's system prompt or task.

![The agent server panel](screenshot-server.png)

### How agents use it

Put the server address and `/proxy/` in front of any URL:

```
http://127.0.0.1:5577/proxy/https://api.example.com/users/42
```

- Any method works (`GET`, `POST`, `PUT`…); the request body and headers are forwarded.
- Alternative form: `http://127.0.0.1:5577/fetch?url=https://api.example.com/users/42&method=GET`
- Fake something you already have: `POST http://127.0.0.1:5577/fakeify` with the data as the body.
- Add `?envelope=json` to get one JSON object with `status`, `contentType`, `format`, `replaced` and `body` — useful for agents that can't see response headers.
- Add `?level=1`…`?level=5` to choose the aggressiveness (or single switches like `?replaceAllWords=on`). Add `?seed=42` for the same fake values every time, `?consistent=false` to turn off consistent values, `?keys=fake` to also fake data-like keys, or `?format=csv` to force a format.

### The request log

Every request appears in the list with its time, status, URL, format, how many values were faked and how long it took.
Failed requests are shown in red. **Click a request** to load its real response on the left and the fake response on the
right, with the changes highlighted — this is the easiest way to check what your agent is actually seeing.

### Server settings

| Setting | Default | Meaning |
|---|---|---|
| **Port** | 5577 | Change it if another program uses 5577. |
| **API key** | empty | If set, agents must send the header `X-Fakeify-Key: <key>` (or `?key=<key>`). Requests without it get `401`. |
| **Allow localhost / private sites** | off | When off, the server refuses to fetch `localhost`, `10.x`, `172.16–31.x`, `192.168.x` and cloud metadata addresses such as `169.254.169.254`. This is checked after DNS lookup and on every redirect, so a public name that points to a private address is blocked too. Turn it on to test against an API running on your own PC. |
| **Allow other computers** | off | When off, only programs on this PC can reach the server. When on, other machines on your network can too — set an API key first (Fakeify warns you if you don't). Windows Firewall may ask for permission. |

Settings can't be changed while the server is running — stop it first. Closing Fakeify stops the server.

### Proxy mode — agents use Fakeify as their proxy

Instead of rewriting URLs, agents can point their HTTP client at Fakeify as a normal proxy and call real URLs.

1. **Agent server → Settings… → Proxy mode**: tick **Let agents use Fakeify as their proxy** (port 5578 by default)
   and **Fake HTTPS too**.
2. Start the server. The status shows *· proxy http://127.0.0.1:5578*.
3. Give the agent `HTTP_PROXY=http://127.0.0.1:5578` and `HTTPS_PROXY=http://127.0.0.1:5578`
   (with an API key: `http://fakeify:<key>@127.0.0.1:5578`).
4. For HTTPS the agent must trust the **Fakeify certificate**:
   - Windows programs: **Settings… → Proxy mode → Trust on this PC** (Windows asks you to confirm).
   - Node: `NODE_EXTRA_CA_CERTS=%APPDATA%\Fakeify\fakeify-ca.pem` · Python requests: `REQUESTS_CA_BUNDLE=…` ·
     curl: `--cacert …` · others: `SSL_CERT_FILE=…`. The app writes the file to `%APPDATA%\Fakeify\fakeify-ca.pem`
     when the server starts, or use **Export certificate…**. **Copy agent instructions** includes all of this.

![Proxy mode settings](screenshot-settings-proxy.png)

How HTTPS works: when an agent asks the proxy for `https://api.example.com`, Fakeify presents a certificate for
`api.example.com` signed by its own local certificate authority, reads the request, sends it to the real site over a
normal, fully verified HTTPS connection, fakes the response and sends that back. HTTPS is **never tunnelled through
unfaked**: if *Fake HTTPS too* is off, HTTPS requests are refused. An agent that doesn't trust the certificate gets a
TLS error, not data. The certificate authority is created on first use and kept in your Windows certificate store
(*Current User → Personal*); its private key never leaves this PC. **Stop trusting** removes the trust again.

WebSockets and other connection upgrades can't be faked and are refused.

### Going out through your company proxy

**Settings… → Connection** decides how Fakeify reaches the live sites:

- **Through my system proxy** (default) — the Windows proxy settings, including auto-config (PAC) scripts, and the
  `HTTP_PROXY` / `HTTPS_PROXY` / `NO_PROXY` environment variables.
- **Directly** — no proxy.
- **Through this proxy** — e.g. `http://proxy.company.com:8080`.

The proxy login is **as me** (your current Windows login, via Kerberos/NTLM — no password needed) by default, or a
user name and password (stored encrypted with your Windows account), or none. Requests to the proxy itself are allowed
even though company proxies usually sit on private addresses; the *real* target is still checked.

![Connection settings](screenshot-settings-connection.png)

### Credentials

**Settings… → Sign-in** has three ways to get agents signed in, which can be combined:

| | What it does | Safety |
|---|---|---|
| **Sign in to intranet sites as me** | Answers Kerberos/NTLM challenges with your current Windows login — for SharePoint, intranet APIs and the like. | Only offered to intranet names (no dots, `.local`, `.corp`, `.internal`…), private addresses, or the sites you list. Never to an arbitrary site that asks, so a page can't harvest your login. |
| **The agent's own credentials** | The agent's `Authorization` header always goes to the site it asked for. Tick **Pass cookies through** to forward its `Cookie` header and return `Set-Cookie`. | Dropped when a redirect leads to another site. |
| **Saved logins** | Per site: a bearer token, a user name and password, a custom header (e.g. `X-Api-Key`), or *Windows login*. Added when the agent doesn't send its own. | Stored encrypted with your Windows account (DPAPI); matched by host, `*.domain` or URL prefix; never sent after a redirect to another site; never shown in the request log. |

![Sign-in settings](screenshot-settings-signin.png)

Reaching intranet sites usually also needs **Allow localhost / private sites**, because they're on private addresses.

### What the server will and won't pass on

- Text responses (JSON, XML, HTML, CSV, YAML, plain text…) are faked and returned with the upstream status code.
- **Binary responses** (images, PDFs, zips, downloads) are **refused** with status `415` instead of being passed through, because they can't be faked.
- Cookies and most upstream headers are dropped. A few harmless ones (`Cache-Control`, rate-limit headers, `Link`) are kept.
- Responses larger than 10 MB are refused (`413`). The upstream timeout is 30 seconds (`504`).
- Response headers added by Fakeify: `X-Fakeify-Format`, `X-Fakeify-Replaced`, `X-Fakeify-Upstream-Status`.

## 6. VS Code extension

1. Download the `.vsix` for your computer from [Releases](https://github.com/stumarti/Fakeify/releases):
   `win32-x64` for most Windows PCs, `win32-arm64` for Windows on ARM, `darwin-arm64` for Apple Silicon Macs,
   `darwin-x64` for Intel Macs, `linux-x64` / `linux-arm64` for Linux.
2. In VS Code open the **Extensions** view, click **`…`** at the top → **Install from VSIX…** and pick the file.

Right-click in any editor and choose **Fakeify**:

| Command | What it does | Shortcut |
|---|---|---|
| **Open Fake Copy** | Fakeify the selection (or whole file) into a new tab beside it. Your file is not changed. | `Ctrl+Alt+F` (`Cmd+Alt+F` on Mac) |
| **Replace With Fake Data** | Replace the selection (or file) in place. Undo with `Ctrl+Z`. | |
| **Copy Fake Version** | Put a fake version on the clipboard. | |
| **Paste Clipboard as Fake Data** | Paste the clipboard, fakeified. | `Ctrl+Alt+Shift+V` |

You can also right-click a file in the Explorer → **Open Fake Copy**. The file's language picks the format; a selection is auto-detected.

Settings (**File → Preferences → Settings**, search "Fakeify"): *Consistent Values*, *Preserve Keys*, *Seed* (for reproducible output) and *Cli Path* (to use your own `fakeify` binary).

## 7. Command line

```bash
fakeify customers.json                 # result to the screen; format from the file extension
fakeify customers.json -o fake.json    # write to a file
cat dump.sql | fakeify -f sql          # read from a pipe, force a format
fakeify data.csv -s 42                 # same fake values every time
fakeify --json < input.txt             # machine-readable: {"output", "format", "replaced", "warning"}
fakeify --fake-keys data.json          # also fake keys that are data (emails, IDs…)
fakeify -l 5 data.json                 # aggressiveness 1 Light … 5 Maximum (default 3)
fakeify -l 2 --set replaceAllWords=on  # a level plus individual switches
fakeify --list-switches
fakeify --list-formats
fakeify --help
```

On macOS and Linux, make the file executable first: `chmod +x fakeify-cli-*`.

## 8. Standalone server and Docker

The same agent server, without the Windows app:

```bash
./fakeify-server-linux-x64                       # or fakeify-server-win-x64.exe
./fakeify-server-linux-x64 --port 8080 --api-key s3cret
```

With Docker, from a copy of the repository:

```bash
docker build -f src/Fakeify.Server/Dockerfile -t fakeify-server .
docker run -p 5577:5577 -e FAKEIFY_API_KEY=s3cret fakeify-server
```

| Setting | Argument | Environment variable | Default |
|---|---|---|---|
| Listen address | `--urls` | `FAKEIFY_URLS` | `http://127.0.0.1:5577` (Docker: `0.0.0.0:5577`) |
| Port only | `--port` | `FAKEIFY_PORT` | 5577 |
| API key | `--api-key` | `FAKEIFY_API_KEY` | none |
| Allowed hosts | `--allowed-hosts` | `FAKEIFY_ALLOWED_HOSTS` | any, e.g. `api.github.com,*.example.com` |
| Allow private targets | `--allow-private` | `FAKEIFY_ALLOW_PRIVATE` | `false` |
| Max body size (bytes) | `--max-bytes` | `FAKEIFY_MAX_BYTES` | 10485760 |
| Upstream timeout (s) | `--timeout` | `FAKEIFY_TIMEOUT` | 30 |
| Default aggressiveness | `--level` | `FAKEIFY_LEVEL` | 3 |
| Proxy mode port | `--proxy-port` | `FAKEIFY_PROXY_PORT` | off |
| Fake HTTPS in proxy mode | `--intercept-https` | `FAKEIFY_INTERCEPT_HTTPS` | `true` |
| Certificate authority file | `--ca-file` | `FAKEIFY_CA_FILE` | Windows store / `~/.fakeify/fakeify-ca.pfx` (PEM written next to it) |
| Upstream proxy | `--upstream-proxy` | `FAKEIFY_UPSTREAM_PROXY` | `system` (or `none`, or `http://proxy:port`) |
| Upstream proxy login | `--upstream-proxy-user` / `--upstream-proxy-password` | `FAKEIFY_UPSTREAM_PROXY_USER` / `_PASSWORD` | current Windows login |
| Windows login for sites | `--windows-login` | `FAKEIFY_WINDOWS_LOGIN` | `false` |
| …only for these hosts | `--windows-login-hosts` | `FAKEIFY_WINDOWS_LOGIN_HOSTS` | intranet names / private addresses |
| Pass cookies | `--pass-cookies` | `FAKEIFY_PASS_COOKIES` | `false` |
| Saved logins file | `--credentials` | `FAKEIFY_CREDENTIALS` | none — JSON: `[{"site": "api.example.com", "kind": "Bearer", "secret": "env:EXAMPLE_TOKEN"}]` (`kind`: `Bearer`, `Basic` + `name`, `Header` + `name`, `WindowsLogin`; `env:NAME` reads a variable) |

Each request is printed to the console. Open `http://127.0.0.1:5577/` in a browser for a short help page.

### Python and pytest

Install `fakeify-<version>-py3-none-any.whl` from the releases with `pip install`, and put the `fakeify` CLI on your
`PATH` (rename `fakeify-cli-<platform>` to `fakeify`), or set `FAKEIFY_CLI` to its path, or `FAKEIFY_SERVER` to a
running server.

```python
from fakeify import fakeify, fakeify_text, fakeify_file

fakeify({"email": "sarah@corp.com", "age": 41})       # dict/list in → dict/list out
fakeify_text(sql_dump, "sql", seed=42)               # any format as text, reproducible
fakeify_file("export.csv", out="tests/data/export.csv")
```

The package adds a **`fakeify` pytest fixture**, seeded from each test's id so the fake data is the same on every run:

```python
def test_parser(fakeify):
    rows = fakeify(load("customers.json"))
```

`pytest --fakeify-seed 7` gives every test different (but still stable) data; `pytest --fakeify-random` gives new data every run;
`pytest --fakeify-level 5` fakes at Maximum. In code: `fakeify(data, level=5)` or `level="maximum"`.

## 9. Supported formats

| Format | What's faked | What's kept |
|---|---|---|
| JSON | String, number and boolean values | Keys (at every level), nesting, order, indentation, minified layout, `null` |
| JavaScript / TypeScript objects, JSON5, Python dicts | String, number and boolean values | Unquoted and quoted keys, quote style, comments, trailing commas, `null` / `None` / `undefined`, surrounding code like `const user = …;` |
| JSON Lines / NDJSON | Each line as JSON | One object per line |
| XML / SOAP | Element text and attribute values | Tags, namespaces, `xsi:*` attributes, declaration |
| HTML | Text and `value`, `title`, `alt`, `placeholder`, `href` (http/mailto/tel), `data-*` | Tags, scripts, styles, table headers, labels, buttons |
| CSV / TSV (also `;` and `\|`) | Every cell below the header row | Header row (including headers like `q1_2024`), quoting, separators |
| YAML | Scalar values, list items, block text | Keys, comments, anchors/aliases, indentation |
| INI / TOML / .env / .properties | Values | Keys, sections, comments, quoting, `export` |
| SQL | Literals in `INSERT … VALUES` (matched to column names) and `UPDATE … SET … WHERE` | Statements, identifiers, `NULL`, comments |
| Markdown tables | Body cells | Header, alignment row, column widths, surrounding text (identifiers in it are faked) |
| Query strings / form data | Parameter values | Parameter names, URL before the `?` |
| Raw HTTP | Dates, cookies, request IDs, auth tokens, `Location`, and the body in its own format | Status line, other headers; `Content-Length` is recalculated |
| Plain text / logs | Emails, URLs, IPs, UUIDs, dates, times, phone and card numbers, money, numbers, `key=value` pairs, `Name: value` lines | Everything else |

## 10. How values are faked

Fakeify looks at both the **value** and its **key** (property, column, element or attribute name).

| Real | Fake | Rule |
|---|---|---|
| `sarah.connor@cyberdyne.com` | `noah.okafor@fakemail.dev` | Email → email on a reserved example domain |
| `+1 (555) 201-8842` | `+1 (849) 418-4838` | Country code and layout kept |
| `2024-03-15T09:42:17Z` | `2025-01-28T18:30:46Z` | Same date format, shifted up to ±2 years |
| `03/14/2019`, `15 Oct 2024`, `Tue, 15 Oct 2024 08:12:31 GMT` | same format | Most common date formats |
| `1717171717` on a `*_at` / `time` key | another Unix timestamp | Seconds or milliseconds |
| `2450.75`, `"98,500.00"` | `3110.08`, `"35,332.50"` | Same digits, decimals and separators |
| `1042` on an `id` key | `4860` | IDs stay consistent across the whole input |
| `4111 1111 1111 1111` | `4986 1059 7581 2873` | Card network digit kept, still Luhn-valid |
| `3f1c2a9e-7b4d-…` | new UUID | Same case and braces |
| `ORD-2024-00017`, `sk_test_ab12…` | `ORD-6115-12751`, `sk_test_x9Q…` | Prefixes kept |
| `Sarah` on `first_name`, `Los Angeles` on `city` | another first name, city | Also last name, full name, username, company, street, state, country, ZIP, job title, colour, product… |
| `active` on `status` | `pending` | Picks from the same set of values |
| `true`, `null`, `""` | random boolean, `null`, `""` | Empty and null values are left alone |
| `Leather-bound journal` | `Castle-birch thunder` | Free text: word shapes kept |
| `Contact Diana Prince at diana@x.com` | `Contact Ava Moore at lreed@example.org` | Long sentences keep their wording; names and identifiers are replaced |

**Not changed:** keys and column names (unless you turn **Keep keys** off), structure, `null`, empty values.

## 11. Privacy and safety

- **Everything runs on your computer.** The app, the VS Code extension and the command line never send your data anywhere.
- The agent server only connects to the URLs your agents ask for, and only while it's running.
- Fake emails use reserved domains (`example.com`, `.test`) so they can never reach a real inbox.
- Fakeify is designed for **samples** — copy/paste-sized data — not for anonymising whole databases. Always glance at the highlighted output before sharing something important; F8 makes that quick.
- Fake data looks real. Don't present it as real records.

## 12. Troubleshooting

| Problem | Fix |
|---|---|
| "Windows protected your PC" | Click **More info → Run anyway**. The exe isn't code-signed. |
| `Fakeify-small.exe` won't start | Install the .NET 8 Desktop Runtime and ASP.NET Core Runtime, or use `Fakeify.exe`. |
| The wrong format was detected | Pick the right one from **Format**. Switch back to Auto-detect for the next paste. |
| "Could not parse as JSON… treated as plain text" | The input isn't valid JSON/XML (often a snippet cut mid-way). Identifiers are still faked as plain text; complete the snippet for a full fakeify. |
| Values jump around while typing | That's expected for text after the point you're editing. Turn off **Live fakeify** if it's distracting. |
| "Port 5577 is already in use" | Another program (or a second Fakeify) has the port. Choose another port. |
| Agent gets `403 Blocked: … private or local address` | The target is on your own PC or network. Tick **Allow localhost / private sites** if that's intended. |
| Agent gets `401` | The server has an API key; the agent must send `X-Fakeify-Key`. **Copy agent instructions** includes it. |
| Agent gets `415` | The site returned an image, PDF or other binary file, which Fakeify refuses to pass through. |
| Agent gets `407` from the proxy port | The server has an API key: use `http://fakeify:<key>@127.0.0.1:5578` as the proxy. |
| Agent says *certificate verify failed* / *self-signed certificate in chain* | It doesn't trust the Fakeify certificate yet — see [Proxy mode](#proxy-mode--agents-use-fakeify-as-their-proxy). |
| `502 … (407)` in the log | Your company proxy refused the login. Check **Settings… → Connection → Log in to the proxy**. |
| Intranet site still asks for a login | Tick **Sign in to intranet sites as me**, list the site if its name has dots, and allow private sites. |
| VS Code: "bundled fakeify binary is missing" | You installed the `.vsix` for a different platform. Install the one matching your computer. |
| macOS: "cannot be opened because the developer cannot be verified" | Right-click the file → **Open**, or run `xattr -d com.apple.quarantine fakeify-cli-osx-arm64`. |

Still stuck? [Open an issue](https://github.com/stumarti/Fakeify/issues) with the input format and what you expected (fake the example first!).

## 13. Keyboard shortcuts

| Keys | Action |
|---|---|
| `Ctrl+Shift+V` | Paste & Fakeify |
| `Ctrl+Enter` | Fakeify again (new values) |
| `Ctrl+Shift+C` | Copy result |
| `Ctrl+V` | Paste into the real side (fakeifies immediately with Live fakeify on) |
| `F8` / `Shift+F8` | Next / previous highlighted change |
| `Ctrl+1` / `Ctrl+2` / `Ctrl+3` | Side by side / real only / fake only |
| `F1` | Open this manual |

---

<p align="center"><img src="screenshot-about.png" width="420" alt="About Fakeify"></p>
