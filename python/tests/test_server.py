"""Tests against a running Fakeify server (FAKEIFY_SERVER), including proxying a live URL."""
import json
import os
import threading
import urllib.request
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path

import pytest

import fakeify

pytestmark = pytest.mark.server

REAL = {"customer": {"name": "Jonathan Harker", "email": "jharker@exeter-law.co.uk", "total": 104.48}}


class _Upstream(BaseHTTPRequestHandler):
    def do_GET(self):
        body = json.dumps(REAL).encode()
        self.send_response(200)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def log_message(self, *args):
        pass


@pytest.fixture
def upstream():
    httpd = HTTPServer(("127.0.0.1", 0), _Upstream)
    threading.Thread(target=httpd.serve_forever, daemon=True).start()
    yield f"http://127.0.0.1:{httpd.server_port}"
    httpd.shutdown()


def _headers():
    key = os.environ.get("FAKEIFY_API_KEY")
    return {"X-Fakeify-Key": key} if key else {}


def test_fakeify_through_server():
    fake = fakeify.fakeify(REAL, seed=1, server=os.environ["FAKEIFY_SERVER"])
    assert fake["customer"].keys() == REAL["customer"].keys()
    assert fake["customer"]["email"] != REAL["customer"]["email"]


def _proxy_opener(cafile=None):
    import ssl
    proxy = os.environ["FAKEIFY_PROXY"]
    handlers = [urllib.request.ProxyHandler({"http": proxy, "https": proxy})]
    if cafile:
        handlers.append(urllib.request.HTTPSHandler(context=ssl.create_default_context(cafile=cafile)))
    return urllib.request.build_opener(*handlers)


@pytest.mark.skipif(not os.environ.get("FAKEIFY_PROXY"), reason="proxy mode not running (FAKEIFY_PROXY)")
def test_proxy_mode_http(upstream):
    with _proxy_opener().open(upstream + "/api/orders/1", timeout=30) as resp:
        assert resp.headers["X-Fakeify-Format"] == "Json"
        body = json.loads(resp.read())
    assert body["customer"].keys() == REAL["customer"].keys()
    assert body["customer"]["email"] != REAL["customer"]["email"]


@pytest.mark.skipif(not os.environ.get("FAKEIFY_PROXY_CA"), reason="no Fakeify CA (FAKEIFY_PROXY_CA)")
def test_proxy_mode_https_live():
    # A real HTTPS API, decrypted with the Fakeify certificate, faked, re-encrypted.
    try:
        with _proxy_opener(os.environ["FAKEIFY_PROXY_CA"]).open("https://pypi.org/pypi/requests/json", timeout=60) as resp:
            assert int(resp.headers["X-Fakeify-Replaced"]) > 100
            info = json.loads(resp.read())["info"]
    except urllib.error.URLError as e:
        if "CERTIFICATE_VERIFY_FAILED" in str(e):
            raise
        pytest.skip(f"no internet: {e}")
    assert info["name"] != "requests"
    assert "kennethreitz" not in json.dumps(info)


@pytest.mark.skipif(not os.environ.get("FAKEIFY_PROXY"), reason="proxy mode not running (FAKEIFY_PROXY)")
def test_proxy_mode_https_untrusted_certificate_is_rejected():
    import ssl
    try:
        _proxy_opener(cafile=None).open("https://pypi.org/simple/", timeout=30)
    except urllib.error.URLError as e:
        assert isinstance(e.reason, ssl.SSLCertVerificationError) or "CERTIFICATE_VERIFY_FAILED" in str(e)
        return
    pytest.fail("an agent that doesn't trust the Fakeify certificate must not get a response")


def test_proxy_live_url(upstream):
    # The CI server runs with FAKEIFY_ALLOW_PRIVATE=true so it may reach this local upstream.
    url = os.environ["FAKEIFY_SERVER"].rstrip("/") + "/proxy/" + upstream + "/api/orders/1?envelope=json"
    with urllib.request.urlopen(urllib.request.Request(url, headers=_headers()), timeout=30) as resp:
        env = json.loads(resp.read())
    assert env["status"] == 200 and env["format"] == "Json" and env["replaced"] >= 3
    body = json.loads(env["body"])
    assert body["customer"].keys() == REAL["customer"].keys()
    assert body["customer"]["name"] != REAL["customer"]["name"]
    assert isinstance(body["customer"]["total"], float)


def test_document_through_server(tmp_path):
    samples = Path(__file__).resolve().parents[2] / "samples" / "documents"
    out = tmp_path / "statement.pdf"
    result = fakeify.fakeify_document(samples / "bank-statement.pdf", out, seed=5)
    assert out.read_bytes().startswith(b"%PDF-") and result.replaced > 40
    assert "Ashcombe" not in result.text and "GB33 BUKB" not in result.text


def test_document_upload_page():
    req = urllib.request.Request(os.environ["FAKEIFY_SERVER"].rstrip("/") + "/documents")
    with urllib.request.urlopen(req, timeout=10) as resp:
        assert "Fake a document" in resp.read().decode("utf-8")
