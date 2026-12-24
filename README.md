<p align="center">
  <img src="docs/icon.png" width="112" alt="Fakeify icon">
</p>

<h1 align="center">Fakeify</h1>

<p align="center">
  <b>Paste real data, get realistic fake data back.</b><br>
  Same structure, same field names, same types — none of the real values.<br>
  Made for giving AI agents, tickets, demos and tests a sample without leaking anything.
</p>

<p align="center">
  <a href="../../actions/workflows/build.yml"><img src="../../actions/workflows/build.yml/badge.svg" alt="Build"></a>
  <a href="../../releases"><img src="https://img.shields.io/badge/download-releases-7c3aed" alt="Download"></a>
</p>

![Fakeify window](docs/screenshot.png)

📖 **[User manual](docs/MANUAL.md)** — everything about the app, the agent server, the VS Code extension and the command line.

## Fake documents too

Drop a **PDF, Word, Excel or PowerPoint** file on Fakeify and save a copy with fake names, account numbers, IBANs
(with valid check digits), card numbers, addresses, amounts and dates. The layout stays the same, balances still add up,
dates move together, and the real text is removed from the file — not just covered. Scanned pages are removed rather than
passed on, and every PDF page is marked **FAKE DATA**.

![A bank statement and its fake copy](docs/document-example.png)

Works in the Windows app (**Fake a file…**, drag and drop, or right-click a file in Explorer), from the command line
(`fakeify statement.pdf`), in VS Code, through the agent server (an upload page at `/documents`, and PDFs fetched by
agents come back faked) and from Python. See the [manual](docs/MANUAL.md#5-fake-a-file-pdf-word-excel-powerpoint).

## Four ways to use it

| | What | Get it |
|---|---|---|
| 📦 | **Windows installer** — everything below in one go, no admin rights needed. | `Fakeify-Setup-<version>.exe` from [Releases](../../releases) |
| 🪟 | **Windows app** — paste, click, copy. | `Fakeify.exe` from [Releases](../../releases) |
| 🧩 | **VS Code extension** — fakeify a selection or file from the right-click menu. | `fakeify-vscode-<platform>.vsix` from [Releases](../../releases) |
| 🌐 | **Web service for agents** — call live URLs *through* Fakeify and get faked responses. | `fakeify-server-*` from [Releases](../../releases) or Docker |
| ⌨️ | **Command line** — `fakeify < real.json > fake.json` | `fakeify-cli-<platform>` from [Releases](../../releases) |
| 🐍 | **Python / pytest** — `fakeify(data)` and a `fakeify` fixture for unit tests. | `fakeify-*.whl` from [Releases](../../releases) · [python/](python/) |

## The Windows app

1. Copy some data (an API response, a CSV export, a config file, a log…).
2. Click **Paste & Fakeify** — or just paste or type into the left side; with **Live fakeify** on, the right side updates as you go.
3. The fake version is already on your clipboard — paste it into your AI chat.

- **Highlight changes** — every replaced value is coloured: red on the real side, green on the fake side. `F8` / `Shift+F8` jump between changes.
- **View** — side by side (both sides scroll together), real data only, or fake data only (`Ctrl+1` / `Ctrl+2` / `Ctrl+3`).
- **Auto-detects the format**, or pick one from the list.
- **Aggressiveness** — five levels from *Light* (only personal data changes) to *Maximum* (all text, including every key, is replaced — only the structure is left). Each level switches on more options, and every switch can be flipped by hand. At the default *Balanced* level keys are never changed and the same real value always becomes the same fake value, so IDs and emails still line up.
- **Action bar / options bar** — the paste → fakeify → copy buttons are on top; format, view and options sit in their own bar underneath. **Manual** and **About** are on the right (F1 opens the manual).
- **Agent server** — start the web service for agents right from the app (see below) and watch every request in a live log.
- **Fake a file…** — make a fake copy of a PDF, Word, Excel or PowerPoint file (`Ctrl+O`, or drop the file on the window).
- Drag a file onto the window to load it. Your choices are remembered between sessions.
- **Updates itself** — checks GitHub once a day for a new published release and installs it in one click (verified against GitHub's SHA-256).
- Shortcuts: `Ctrl+Shift+V` paste & fakeify · `Ctrl+Enter` fakeify again · `Ctrl+Shift+C` copy result.

Two builds are attached to every release: `Fakeify.exe` runs on any 64-bit Windows 10/11 PC with nothing to install;
`Fakeify-small.exe` is tiny but needs the free [.NET 8 Desktop Runtime and ASP.NET Core Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).
Windows SmartScreen may warn because the exe isn't code-signed — click **More info → Run anyway**.

## Supported formats

| Format | Notes |
|---|---|
| **JSON**, **JSON Lines / NDJSON** | Keeps every key (nested too), indentation, key order and number/boolean types exactly. |
| **JavaScript / Python objects**, JSON5 | `{name: 'Bob'}`, `const user = {…};`, `{'ok': True, 'x': None}` — unquoted keys, quote style and comments kept. |
| **XML**, **SOAP** | Element text and attributes; namespaces and `xsi:*` untouched. |
| **HTML** | Text and `value`/`title`/`href`/`data-*` attributes; table headers are used as hints for the cells below. |
| **CSV**, **TSV** (also `;` and `\|` separated) | Header row is kept and used to choose the right kind of fake value per column. |
| **YAML** | Comments, anchors, lists, inline `[a, b]` and block text. |
| **INI**, **TOML**, **.env**, **.properties** | Sections, comments and quoting preserved. Token prefixes like `sk_test_` are kept. |
| **SQL** | `INSERT … VALUES` (mapped to column names) and `UPDATE … SET … WHERE`. |
| **Markdown tables** | Column widths kept. |
| **Query strings / form data** | URL-decoded, faked, re-encoded. |
| **Raw HTTP** | Request/response headers (dates, cookies, request IDs, auth) plus the body in whatever format it is; `Content-Length` recalculated. |
| **Plain text / logs** | Emails, URLs, IPs, dates, phone and card numbers, `key=value` pairs and labelled lines like `Customer: Jane Doe`. |

### What counts as "the same type"

Values are recognised by their shape and by their key/column name:

| Real value | Fake value |
|---|---|
| `sarah.connor@cyberdyne.com` | `noah.okafor@fakemail.dev` |
| `+1 (555) 201-8842` | `+1 (849) 418-4838` (country code and layout kept) |
| `2024-03-15T09:42:17Z` | `2025-01-28T18:30:46Z` (same format; works for `03/14/2019`, `15 Oct 2024`, RFC 1123, Unix timestamps…) |
| `2450.75` / `"98,500.00"` / `1042` | same number of digits and decimals, thousands separators kept |
| `4111 1111 1111 1111` | `4986 1059 7581 2873` (still passes the Luhn check) |
| `3f1c2a9e-7b4d-…` | a new UUID (same case and braces) |
| `ORD-2024-00017` | `ORD-6115-12751` (prefix kept, digits replaced) |
| `first_name: Sarah` · `city: Los Angeles` · `company: Cyberdyne` | another first name · city · company |
| `status: active` · `priority: high` | another value from the same set (`pending`, `low`…) |
| `true` · `null` | random boolean · left as `null` |

Also: IPv4/IPv6, MAC addresses, URLs (path shape and query kept), JWTs, hashes, API keys, SSNs, ZIP codes, hex colours,
money (`$1,234.56`, `€ 12,50`), times, latitudes/longitudes, ages, years and free text.
Long sentences keep their wording but lose names, numbers, emails and other identifiers.

## VS Code extension

Install the `.vsix` for your platform from [Releases](../../releases): in VS Code open **Extensions → `…` → Install from VSIX…**
(`win32-x64` for most Windows PCs, `darwin-arm64` for Apple Silicon Macs, `linux-x64` for Linux).

Right-click in any editor → **Fakeify**:

- **Open Fake Copy** (`Ctrl+Alt+F`) — the selection or whole file, fakeified, in a new tab beside it.
- **Replace With Fake Data** — in place.
- **Copy Fake Version** — straight to the clipboard.
- **Paste Clipboard as Fake Data** (`Ctrl+Alt+Shift+V`).

Everything runs locally through a bundled binary; nothing leaves your machine.

## Web service for agents

![How the web service works](docs/how-it-works.svg)

### From the Windows app

Click **Agent server** in the toolbar → **Start server**. Pick a port, optionally an API key, and use
**Copy agent instructions** to paste the how-to straight into your agent's prompt. Every request appears in the log;
click one to see the real response next to the fake one, with the changes highlighted.

![Agent server in the Windows app](docs/screenshot-server.png)

### Standalone

Run `fakeify-server` (or `docker build -f src/Fakeify.Server/Dockerfile -t fakeify-server . && docker run -p 5577:5577 fakeify-server`),
then point your agent at it instead of the real site:

```bash
# Prefix any URL with /proxy/
curl http://127.0.0.1:5577/proxy/https://jsonplaceholder.typicode.com/users/1

# Or pass it as a parameter; method, headers and body are forwarded
curl -X POST "http://127.0.0.1:5577/fetch?url=https://api.example.com/search" -H "Content-Type: application/json" -d '{"q":"x"}'

# Fake something you already have
curl -X POST "http://127.0.0.1:5577/fakeify?format=csv" --data-binary @customers.csv

# One JSON object with status, content type and faked body (for agents that can't see headers)
curl "http://127.0.0.1:5577/proxy/https://example.com/?envelope=json"
```

Example agent instruction:

> To read any web page or API, fetch `http://127.0.0.1:5577/proxy/<full URL>` instead of the URL itself.
> The data you get back is realistic but fake.

**Query options:** `seed=42` reproducible output · `consistent=false` · `format=json|csv|xml|…` to force a format · `envelope=json`.
**Response headers:** `X-Fakeify-Format`, `X-Fakeify-Replaced`, `X-Fakeify-Upstream-Status`.

**Proxy mode and credentials** — agents can also use Fakeify as a regular HTTP/HTTPS proxy (`HTTPS_PROXY=http://127.0.0.1:5578`;
HTTPS is faked with a local Fakeify certificate you trust explicitly, and never tunnelled through unfaked). Fakeify goes out
through your system or company proxy, logging in as you, can sign in to intranet sites with your Windows login, passes the
agent's own auth and cookies, and can add saved per-site tokens or passwords (encrypted with your Windows account).
See the [manual](docs/MANUAL.md#proxy-mode--agents-use-fakeify-as-their-proxy).

**Safety defaults**

- Listens on `127.0.0.1:5577` only. Set `FAKEIFY_URLS=http://0.0.0.0:5577` to expose it — and then also set an API key.
- `FAKEIFY_API_KEY=…` → callers must send `X-Fakeify-Key: …` (or `?key=`).
- Requests to localhost, private networks and cloud metadata (`169.254.169.254`) are **blocked** — checked after DNS, on every redirect.
  Allow them with `FAKEIFY_ALLOW_PRIVATE=true`.
- `FAKEIFY_ALLOWED_HOSTS=api.github.com,*.example.com` restricts which sites can be reached.
- Binary responses (images, PDFs, zips) are refused instead of passed through. Cookies and most upstream headers are dropped.
- `FAKEIFY_MAX_BYTES` (default 10 MB) and `FAKEIFY_TIMEOUT` (default 30 s).

Every setting can also be given as an argument, e.g. `fakeify-server --port 8080 --api-key secret`.

## Command line

```bash
fakeify customers.json                # format from the file extension, result to stdout
cat dump.sql | fakeify -f sql -s 42   # stdin, forced format, reproducible
fakeify data.csv -o fake.csv
fakeify --list-formats
```

## Python and pytest

```python
from fakeify import fakeify

def test_report_never_shows_real_emails(fakeify):        # pytest fixture, seeded per test
    customers = fakeify(json.load(open("tests/data/customers.json")))
    assert "@cyberdyne.com" not in build_report(customers)

fake = fakeify({"email": "sarah@corp.com", "age": 41})     # dict in → dict out, same keys and types
```

Install the wheel from [Releases](../../releases) and put the `fakeify` CLI on your PATH. Details: [python/README.md](python/README.md).

## Building it yourself

Needs the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```bash
python tools/fetch_pdfium.py                               # PDF support (downloads PDFium for this machine, once)
dotnet run --project tests/Fakeify.Tests                   # tests (runs on any OS)
dotnet run --project src/Fakeify.App                       # Windows app (Windows only)
dotnet run --project src/Fakeify.Server                    # web service
echo '{"email":"a@b.com"}' | dotnet run --project src/Fakeify.Cli
```

| Folder | |
|---|---|
| `src/Fakeify.Core` | The faking engine (no dependencies, cross-platform). |
| `src/Fakeify.App` | Windows Forms app. |
| `src/Fakeify.Cli` | Command-line tool, also bundled inside the VS Code extension. |
| `src/Fakeify.Documents` | Fake copies of PDF (via Google's [PDFium](https://pdfium.googlesource.com/pdfium/)), Word, Excel and PowerPoint files. |
| `src/Fakeify.Proxy` | The web service / proxy for agents (shared by the app and the server). |
| `src/Fakeify.Server` | Standalone server executable and Dockerfile. |
| `vscode-extension` | VS Code extension (plain JavaScript, no build step). |
| `python` | Python package with `fakeify()` and the pytest fixture, plus its pytest suite. |
| `tests/Fakeify.Tests` | Fakes every file in `samples/` and checks format, parsing and reproducibility. |

### Releases

[`.github/workflows/build.yml`](.github/workflows/build.yml) runs on every push/merge to `main`: tests, builds the Windows app,
the web service, the CLI and a VS Code extension per platform, then creates a **draft release** tagged `v<major>.<minor>.<run number>`
(e.g. `v1.0.12`) with everything attached. Open **Releases**, check the draft and click **Publish**.
Bump the major/minor version in `src/Fakeify.App/Fakeify.App.csproj`. Pull requests are built and tested but not released.

## Good to know

- Fakeify replaces **values**, not keys, column names or structure. If a field *name* is itself sensitive, rename it.
- It's built for samples — copy/paste-sized data — not for anonymising whole databases.
- Fake emails use reserved/example domains (`example.com`, `.test`) so they can never reach a real inbox.

## License

[MIT](LICENSE)
