# fakeify for Python

Realistic fake data for your **unit tests** and **AI agents** — same structure, same field names, same types,
none of the real values. Python wrapper around [Fakeify](https://github.com/stumarti/Fakeify).

```python
from fakeify import fakeify

real = {"id": 1042, "email": "sarah.connor@cyberdyne.com", "balance": 2450.75, "active": True}
fake = fakeify(real)
# e.g. {'id': 4860, 'email': 'noah.okafor@fakemail.dev', 'balance': 3110.08, 'active': False}
```

## Install

```bash
pip install fakeify-1.0.0-py3-none-any.whl     # from the GitHub release
```

It needs the `fakeify` command-line tool: download `fakeify-cli-<platform>` from the
[releases](https://github.com/stumarti/Fakeify/releases), rename it to `fakeify` (`fakeify.exe` on Windows) and put it
on your `PATH` — or set `FAKEIFY_CLI=/path/to/fakeify`. Alternatively point it at a running Fakeify server with
`FAKEIFY_SERVER=http://127.0.0.1:5577` (and `FAKEIFY_API_KEY` if the server has one).

## Documents

```python
from fakeify import fakeify_document

r = fakeify_document("statement.pdf")          # writes "statement (fake).pdf"; also .docx, .xlsx, .pptx
print(r.summary)                               # "Replaced 24 amounts, 15 dates, 6 names, 2 IBANs …"
fakeify_document("ledger.xlsx", "tests/data/ledger.xlsx", seed=1, keep_totals=True, remove_images=False)
```

## Use

```python
from fakeify import fakeify, fakeify_text, fakeify_file, fakeify_detailed

fakeify({"user": {"email": "a@corp.com"}})          # dict/list in → dict/list out
fakeify_text(open("dump.sql").read(), "sql")        # any format, as text
fakeify_file("customers.csv", out="fake.csv")       # format from the extension
fakeify(data, seed=42)                              # reproducible
fakeify(rows, consistent=False)                     # don't map repeated values to the same fake
fakeify({"sarah@corp.com": {...}}, preserve_keys=False)  # also fake keys that are data
fakeify(data, level=5)                              # aggressiveness: 1 Light … 5 Maximum (or "maximum")
r = fakeify_detailed(text); r.format, r.replaced    # what was detected and how much changed
```

Formats: `json`, `jsonl`, `xml`, `html`, `csv`, `tsv`, `yaml`, `ini`, `toml`, `env`, `properties`, `sql`, `md`,
`query`, `http`, `js`, `python`, `text` — or leave it out to auto-detect. Keys are never changed by default.

## pytest

Installing the package registers a `fakeify` fixture. It's seeded from each test's id, so a test gets the same fake
data every run (stable snapshots, no flaky tests):

```python
def test_export_hides_customers(fakeify):
    customers = fakeify(load_fixture("customers.json"))
    report = build_report(customers)
    assert "sarah.connor@cyberdyne.com" not in report

def test_parser_handles_real_world_csv(fakeify, tmp_path):
    fake_csv = fakeify.file("tests/data/real_export.csv")   # commit fake data, never real data
    assert parse(fake_csv).row_count == 3
```

Options: `pytest --fakeify-seed 7` (different stable data), `pytest --fakeify-random` (new data every run),
`fakeify.reseed(n)` inside a test.

## Developing

```bash
pip install -e ".[test]"
pytest                       # unit tests always run; integration tests run when the CLI is found
FAKEIFY_SERVER=http://127.0.0.1:5577 pytest -m server
```
