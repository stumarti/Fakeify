"""Integration tests against the real fakeify CLI (skipped when it isn't available)."""
import csv
import io
import json
import re
import sqlite3
import xml.etree.ElementTree as ET

import pytest

import fakeify

pytestmark = [pytest.mark.integration, pytest.mark.usefixtures("cli_only")]

EMAIL = re.compile(r"^[^@\s]+@[^@\s]+\.[a-z]{2,}$")


def test_dict_keeps_keys_and_types():
    real = {"id": 1042, "email": "sarah.connor@cyberdyne.com", "balance": 2450.75, "active": True,
            "tags": ["vip"], "manager": None, "address": {"city": "Los Angeles", "zip": "90012"}}
    fake = fakeify.fakeify(real, seed=1)
    assert fake.keys() == real.keys()
    assert fake["address"].keys() == real["address"].keys()
    assert isinstance(fake["id"], int) and isinstance(fake["balance"], float) and isinstance(fake["active"], bool)
    assert fake["manager"] is None
    assert EMAIL.match(fake["email"]) and fake["email"] != real["email"]
    assert re.fullmatch(r"\d{5}", fake["address"]["zip"])


def test_nested_keys_are_always_kept():
    real = {"customer": {"profile": {"first_name": "Sarah", "contacts": [{"email": "s@corp.com", "phone": "555-201-8842"}]}}}
    fake = fakeify.fakeify(real, seed=2)
    assert fake["customer"]["profile"].keys() == real["customer"]["profile"].keys()
    assert fake["customer"]["profile"]["contacts"][0].keys() == {"email", "phone"}


def test_data_keys_can_be_faked():
    real = {"sarah@corp.com": {"orders": 3}, "first_name": "Sarah"}
    kept = fakeify.fakeify(real, seed=2)
    assert "sarah@corp.com" in kept
    faked = fakeify.fakeify(real, seed=2, preserve_keys=False)
    assert "sarah@corp.com" not in faked and "first_name" in faked
    assert any(EMAIL.match(k) for k in faked)


def test_levels():
    real = {"status": "active", "is_active": True, "first_name": "Sarah", "notes": "Call Sarah about the renewal"}
    light = fakeify.fakeify(real, seed=4, level=1)
    assert light["status"] == "active" and light["is_active"] is True
    maximum = fakeify.fakeify(real, seed=4, level=5)
    assert not set(maximum) & set(real)            # every key renamed
    assert len(maximum) == len(real)
    assert "Sarah" not in json.dumps(maximum) and "renewal" not in json.dumps(maximum)


def test_python_dict_literal():
    out = fakeify.fakeify_text("{'name': 'Ada Lovelace', 'ok': True, 'parent': None}", "python", seed=1)
    import ast
    parsed = ast.literal_eval(out)
    assert parsed.keys() == {"name", "ok", "parent"} and parsed["parent"] is None and parsed["name"] != "Ada Lovelace"


def test_seed_is_reproducible():
    data = {"name": "Ada Lovelace", "email": "ada@analytical.org"}
    assert fakeify.fakeify(data, seed=7) == fakeify.fakeify(data, seed=7)
    assert fakeify.fakeify(data, seed=7) != fakeify.fakeify(data, seed=8)


def test_consistent_values_keep_relations():
    rows = [{"customer_id": "C-5521", "email": "x@corp.com"}, {"customer_id": "C-5521", "email": "x@corp.com"}]
    fake = fakeify.fakeify(rows, seed=3)
    assert fake[0] == fake[1]
    fake = fakeify.fakeify(rows, seed=3, consistent=False)
    assert fake[0]["email"] != fake[1]["email"]


@pytest.mark.parametrize("name, fmt", [
    ("customers.json", "Json"), ("orders.jsonl", "JsonLines"), ("invoice.xml", "Xml"), ("employees.csv", "Csv"),
    ("products.tsv", "Tsv"), ("config.yaml", "Yaml"), ("app.env", "KeyValue"), ("settings.toml", "KeyValue"),
    ("users.sql", "Sql"), ("table.md", "MarkdownTable"), ("http-response.txt", "Http"), ("page.html", "Html"),
    ("user.js", "JsObject"), ("settings.py", "JsObject"),
    ("server.log", "PlainText"),
])
def test_every_sample_is_detected_and_changed(samples, name, fmt):
    real = (samples / name).read_text(encoding="utf-8")
    r = fakeify.fakeify_detailed(real, seed=42)
    assert r.format == fmt
    assert r.replaced > 0 and r.output != real
    assert r.warning is None
    assert real.count("\n") == r.output.count("\n")  # layout kept


def test_csv_keeps_header_and_shape(samples):
    real = (samples / "employees.csv").read_text(encoding="utf-8")
    fake = fakeify.fakeify_file(samples / "employees.csv", seed=1)
    r_rows, f_rows = list(csv.reader(io.StringIO(real))), list(csv.reader(io.StringIO(fake)))
    assert f_rows[0] == r_rows[0]
    assert [len(r) for r in f_rows] == [len(r) for r in r_rows]
    emails = [r[3] for r in f_rows[1:]]
    assert all(EMAIL.match(e) for e in emails) and not set(emails) & {r[3] for r in r_rows[1:]}


def test_xml_still_parses(samples):
    fake = fakeify.fakeify_file(samples / "invoice.xml", seed=1)
    root = ET.fromstring(fake.split("?>", 1)[1])
    assert root.tag == "invoice" and root.find("customer/name") is not None
    assert root.find("customer/name").text != "Jonathan Harker"


def test_sql_still_runs(samples):
    fake = fakeify.fakeify_file(samples / "users.sql", seed=1)
    db = sqlite3.connect(":memory:")
    db.execute("CREATE TABLE users (id, full_name, email, phone, city, created_at, is_admin, balance)")
    db.executescript(fake)
    rows = db.execute("SELECT full_name, email FROM users").fetchall()
    assert len(rows) == 2
    assert all(EMAIL.match(email) for _, email in rows)
    assert "Margaret Hamilton" not in {name for name, _ in rows}


def test_fixture_in_a_real_test(fakeify):
    user = fakeify({"first_name": "Sarah", "email": "sarah@corp.com"})
    assert user["first_name"] != "" and EMAIL.match(user["email"])
    assert user == fakeify({"first_name": "Sarah", "email": "sarah@corp.com"})  # fixture is seeded


def test_bad_format_from_cli_raises():
    with pytest.raises(fakeify.FakeifyError):
        fakeify.fakeify_text("{not json", "json")


# ───────────────────────────── documents ─────────────────────────────

def _pdf_text(path):
    pypdfium2 = pytest.importorskip("pypdfium2")
    doc = pypdfium2.PdfDocument(str(path))
    return "\n".join(doc[i].get_textpage().get_text_range() for i in range(len(doc)))


def test_pdf_statement(samples, tmp_path):
    out = tmp_path / "fake.pdf"
    result = fakeify.fakeify_document(samples / "documents" / "bank-statement.pdf", out, seed=3)
    assert out.read_bytes().startswith(b"%PDF-")
    assert result.replaced > 40 and "IBAN" in result.summary
    text = _pdf_text(out)
    for real in ("Ashcombe", "GB33 BUKB 2020 1555 5555 55", "41823760", "Linden Grove", "KT2 6QH", "4,215.80", "HOLLOWAY"):
        assert real not in text and real not in result.text
    assert "FAKE DATA" in text
    assert "Sort code" in text and "Opening balance" in text      # labels stay


def test_word_and_excel(samples, tmp_path):
    docx = fakeify.fakeify_file(samples / "documents" / "loan-letter.docx", out=tmp_path / "loan.docx", seed=4)
    xlsx = fakeify.fakeify_file(samples / "documents" / "ledger.xlsx", out=tmp_path / "ledger.xlsx", seed=4)
    import zipfile
    for path, real in ((docx, ["Ashcombe", "41823760", "Priya", "12,500.00"]), (xlsx, ["Helena", "Voss", "DE89 3704"])):
        with zipfile.ZipFile(path) as z:
            blob = "".join(z.read(n).decode("utf-8", "replace") for n in z.namelist() if n.endswith(".xml"))
        for r in real:
            assert r not in blob, r


def test_document_default_name(samples, tmp_path):
    import shutil
    src = tmp_path / "invoice.pdf"
    shutil.copy(samples / "documents" / "invoice.pdf", src)
    result = fakeify.fakeify_document(src)
    assert result.path == tmp_path / "invoice (fake).pdf" and result.path.exists()
    assert src.read_bytes() == (samples / "documents" / "invoice.pdf").read_bytes()   # original untouched
