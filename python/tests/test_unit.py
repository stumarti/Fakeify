"""Unit tests for the Python wrapper. No real fakeify binary needed: the CLI and server are faked."""
import json
import subprocess
import threading
from http.server import BaseHTTPRequestHandler, HTTPServer

import pytest

import fakeify
from fakeify.pytest_plugin import FakeifyFixture


class FakeProc:
    def __init__(self, stdout=b"", stderr=b"", returncode=0):
        self.stdout, self.stderr, self.returncode = stdout, stderr, returncode


@pytest.fixture
def fake_cli(monkeypatch):
    """Replace subprocess.run with a recorder that returns a canned fakeify --json answer."""
    calls = []

    def run(cmd, input=None, capture_output=None, timeout=None):
        calls.append({"cmd": cmd, "input": input.decode("utf-8")})
        text = input.decode("utf-8")
        out = text.replace("sarah@corp.com", "noah@example.com").replace("41", "37")
        return FakeProc(json.dumps({"output": out, "format": "Json", "formatName": "JSON", "replaced": 2, "warning": None}).encode())

    monkeypatch.setattr(subprocess, "run", run)
    monkeypatch.setenv("FAKEIFY_CLI", "/opt/fakeify/fakeify")
    monkeypatch.delenv("FAKEIFY_SERVER", raising=False)
    return calls


def test_dict_round_trips_as_dict(fake_cli):
    out = fakeify.fakeify({"email": "sarah@corp.com", "age": 41})
    assert out == {"email": "noah@example.com", "age": 37}
    assert fake_cli[0]["cmd"][-2:] == ["--format", "json"]


def test_list_round_trips_as_list(fake_cli):
    assert isinstance(fakeify.fakeify([{"age": 41}]), list)


def test_text_returns_text(fake_cli):
    assert fakeify.fakeify("email=sarah@corp.com", "env") == "email=noah@example.com"


def test_bytes_are_decoded(fake_cli):
    assert fakeify.fakeify_text(b"sarah@corp.com") == "noah@example.com"


def test_options_become_cli_arguments(fake_cli):
    fakeify.fakeify_text("x,y\n1,2", "csv", seed=42, consistent=False)
    cmd = fake_cli[0]["cmd"]
    assert cmd[0] == "/opt/fakeify/fakeify"
    assert "--json" in cmd
    assert cmd[cmd.index("--format") + 1] == "csv"
    assert cmd[cmd.index("--seed") + 1] == "42"
    assert "--no-consistent" in cmd
    assert "--fake-keys" not in cmd


def test_level_becomes_flag(fake_cli):
    fakeify.fakeify_text("x", level="maximum")
    cmd = fake_cli[0]["cmd"]
    assert cmd[cmd.index("--level") + 1] == "5"
    with pytest.raises(ValueError):
        fakeify.fakeify_text("x", level=9)


def test_preserve_keys_off_becomes_flag(fake_cli):
    fakeify.fakeify({"a@b.com": 1}, preserve_keys=False)
    assert "--fake-keys" in fake_cli[0]["cmd"]


def test_auto_format_passes_no_format(fake_cli):
    fakeify.fakeify_text("hello sarah@corp.com", "auto")
    assert "--format" not in fake_cli[0]["cmd"]


def test_detailed_result(fake_cli):
    r = fakeify.fakeify_detailed('{"email": "sarah@corp.com"}')
    assert r.replaced == 2 and r.format == "Json" and r.warning is None


def test_empty_input_is_returned_untouched(fake_cli):
    assert fakeify.fakeify_text("   ") == "   "
    assert fake_cli == []


def test_unknown_format_is_rejected(fake_cli):
    with pytest.raises(ValueError):
        fakeify.fakeify_text("a", "excel")


def test_wrong_type_is_rejected(fake_cli):
    with pytest.raises(TypeError):
        fakeify.fakeify_detailed(123)


def test_file_uses_extension(fake_cli, tmp_path):
    src = tmp_path / "users.csv"
    src.write_text("email\nsarah@corp.com\n", encoding="utf-8")
    dst = tmp_path / "fake.csv"
    fakeify.fakeify_file(src, out=dst)
    assert dst.read_text(encoding="utf-8") == "email\nnoah@example.com\n"
    cmd = fake_cli[0]["cmd"]
    assert cmd[cmd.index("--format") + 1] == "csv"


def test_dotenv_file_detected(fake_cli, tmp_path):
    src = tmp_path / ".env.local"
    src.write_text("A=1\n", encoding="utf-8")
    fakeify.fakeify_file(src)
    cmd = fake_cli[0]["cmd"]
    assert cmd[cmd.index("--format") + 1] == "env"


def test_cli_error_is_raised(monkeypatch):
    monkeypatch.setenv("FAKEIFY_CLI", "/opt/fakeify/fakeify")
    monkeypatch.delenv("FAKEIFY_SERVER", raising=False)
    monkeypatch.setattr(subprocess, "run", lambda *a, **k: FakeProc(json.dumps({"error": "bad input"}).encode(), returncode=1))
    with pytest.raises(fakeify.FakeifyError, match="bad input"):
        fakeify.fakeify_text("x")


def test_cli_crash_reports_stderr(monkeypatch):
    monkeypatch.setenv("FAKEIFY_CLI", "/opt/fakeify/fakeify")
    monkeypatch.delenv("FAKEIFY_SERVER", raising=False)
    monkeypatch.setattr(subprocess, "run", lambda *a, **k: FakeProc(b"", b"fakeify: Unknown option --x", 2))
    with pytest.raises(fakeify.FakeifyError, match="Unknown option"):
        fakeify.fakeify_text("x")


def test_missing_cli_gives_helpful_error(monkeypatch):
    monkeypatch.delenv("FAKEIFY_CLI", raising=False)
    monkeypatch.delenv("FAKEIFY_SERVER", raising=False)
    monkeypatch.setattr(fakeify.shutil, "which", lambda name: None)
    with pytest.raises(fakeify.FakeifyNotFound, match="releases"):
        fakeify.fakeify_text("x")


def test_cli_command_string_is_split(monkeypatch):
    monkeypatch.setenv("FAKEIFY_CLI", "dotnet /build/fakeify.dll")
    assert fakeify.find_cli() == ["dotnet", "/build/fakeify.dll"]


def test_fixture_is_seeded_and_overridable(fake_cli):
    f = FakeifyFixture(seed=123)
    f("a@b.com")
    assert "123" in fake_cli[-1]["cmd"]
    f("a@b.com", seed=9)
    assert "9" in fake_cli[-1]["cmd"]
    f.reseed(None)
    f("a@b.com")
    assert "--seed" not in fake_cli[-1]["cmd"]


def test_fixture_seed_is_stable_per_test(fakeify):
    # Seeded from this test's id, so it's the same on every run.
    from fakeify.pytest_plugin import FakeifyFixture as F
    import zlib
    assert isinstance(fakeify, F)
    assert fakeify.seed == zlib.crc32(b"tests/test_unit.py::test_fixture_seed_is_stable_per_test") & 0x7FFFFFFF


# ───────────── server backend, against a tiny stand-in server ─────────────

class _StubHandler(BaseHTTPRequestHandler):
    def do_POST(self):
        body = self.rfile.read(int(self.headers["Content-Length"])).decode("utf-8")
        if self.headers.get("X-Fakeify-Key") != "k":
            self.send_response(401)
            self.end_headers()
            self.wfile.write(b"Missing or wrong X-Fakeify-Key header.")
            return
        _StubHandler.last_path = self.path
        out = body.replace("real", "fake").encode("utf-8")
        self.send_response(200)
        self.send_header("X-Fakeify-Format", "PlainText")
        self.send_header("X-Fakeify-Replaced", "1")
        self.send_header("Content-Length", str(len(out)))
        self.end_headers()
        self.wfile.write(out)

    def log_message(self, *args):
        pass


@pytest.fixture
def stub_server():
    httpd = HTTPServer(("127.0.0.1", 0), _StubHandler)
    t = threading.Thread(target=httpd.serve_forever, daemon=True)
    t.start()
    yield f"http://127.0.0.1:{httpd.server_port}"
    httpd.shutdown()


def test_server_backend(stub_server):
    r = fakeify.fakeify_detailed("real value", "text", seed=5, consistent=False, server=stub_server, api_key="k")
    assert r.output == "fake value" and r.replaced == 1 and r.format == "PlainText"
    assert "format=text" in _StubHandler.last_path and "seed=5" in _StubHandler.last_path and "consistent=false" in _StubHandler.last_path


def test_server_backend_auth_error(stub_server):
    with pytest.raises(fakeify.FakeifyError, match="401"):
        fakeify.fakeify_text("real", server=stub_server, api_key="wrong")


def test_server_unreachable():
    with pytest.raises(fakeify.FakeifyNotFound):
        fakeify.fakeify_text("real", server="http://127.0.0.1:9", timeout=2)
