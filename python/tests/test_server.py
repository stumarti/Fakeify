"""Tests against a running Fakeify server (FAKEIFY_SERVER), including proxying a live URL."""
import json
import os
import threading
import urllib.request
from http.server import BaseHTTPRequestHandler, HTTPServer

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
