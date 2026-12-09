"""Fakeify for Python — realistic fake data with the same structure and types as your real data.

    from fakeify import fakeify

    fakeify({"email": "sarah@corp.com", "age": 41})
    # → {"email": "<a fake email>", "age": <another age>}

Works with dicts/lists (as JSON) and with text in any format Fakeify understands: JSON, CSV, XML, YAML,
SQL, .env/INI/TOML, HTML, Markdown tables, query strings, raw HTTP and plain text/logs.

It runs the ``fakeify`` command-line tool (download it from the GitHub releases) or, if you set
``FAKEIFY_SERVER`` / pass ``server=``, a running Fakeify server.
"""
from __future__ import annotations

import json
import os
import shlex
import shutil
import subprocess
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Optional, Sequence, Union

__all__ = [
    "fakeify",
    "fakeify_text",
    "fakeify_file",
    "fakeify_detailed",
    "FakeifyResult",
    "FakeifyError",
    "FakeifyNotFound",
    "FORMATS",
    "LEVELS",
]
__version__ = "1.0.0"

#: Format names accepted by ``format=`` (``None`` or ``"auto"`` = detect automatically).
FORMATS = (
    "auto", "json", "jsonl", "xml", "html", "csv", "tsv", "yaml",
    "ini", "toml", "env", "properties", "sql", "md", "query", "http", "js", "python", "text",
)

_EXTENSIONS = {
    ".json": "json", ".jsonl": "jsonl", ".ndjson": "jsonl", ".xml": "xml", ".html": "html", ".htm": "html",
    ".csv": "csv", ".tsv": "tsv", ".yaml": "yaml", ".yml": "yaml", ".ini": "ini", ".toml": "toml",
    ".env": "env", ".properties": "properties", ".sql": "sql", ".md": "md", ".log": "text",
    ".js": "js", ".mjs": "js", ".ts": "js", ".py": "python",
}

Data = Union[str, bytes, dict, list]


class FakeifyError(RuntimeError):
    """Fakeify could not process the input."""


class FakeifyNotFound(FakeifyError):
    """Neither the fakeify CLI nor a Fakeify server could be found."""


@dataclass(frozen=True)
class FakeifyResult:
    output: str
    format: str
    replaced: int
    warning: Optional[str] = None


def fakeify(
    data: Data,
    format: Optional[str] = None,
    *,
    seed: Optional[int] = None,
    consistent: bool = True,
    preserve_keys: bool = True,
    level: Optional[int] = None,
    cli: Union[str, Sequence[str], None] = None,
    server: Optional[str] = None,
    api_key: Optional[str] = None,
    timeout: float = 60,
) -> Any:
    """Return a fake version of ``data`` of the same type.

    - ``dict`` / ``list`` → faked as JSON and returned as ``dict`` / ``list``
    - ``str`` / ``bytes`` → returned as ``str`` in the same format

    ``seed`` makes the output reproducible. With ``consistent=True`` (default) the same real value always
    maps to the same fake value, so IDs and emails still line up across records. Keys are never changed unless
    ``preserve_keys=False``, which also fakes keys that are data (e.g. a dict keyed by email address).

    ``level`` sets the aggressiveness: 1 Light, 2 Gentle, 3 Balanced (default), 4 Aggressive, 5 Maximum
    (Maximum replaces all text including every key; the structure is kept).
    """
    if isinstance(data, (dict, list)):
        text = json.dumps(data, ensure_ascii=False)
        result = fakeify_detailed(text, format or "json", seed=seed, consistent=consistent, preserve_keys=preserve_keys, level=level,
                                  cli=cli, server=server, api_key=api_key, timeout=timeout)
        return json.loads(result.output)
    return fakeify_text(data, format, seed=seed, consistent=consistent, preserve_keys=preserve_keys, level=level,
                        cli=cli, server=server, api_key=api_key, timeout=timeout)


def fakeify_text(data: Union[str, bytes], format: Optional[str] = None, **kwargs: Any) -> str:
    """Fake a string in any supported format and return the fake string."""
    return fakeify_detailed(data, format, **kwargs).output


def fakeify_file(path: Union[str, os.PathLike], format: Optional[str] = None, *, out: Union[str, os.PathLike, None] = None, **kwargs: Any) -> str:
    """Fake a file. The format is taken from the extension unless given. Writes to ``out`` if set."""
    p = Path(path)
    fmt = format or _EXTENSIONS.get(p.suffix.lower()) or ("env" if p.name.startswith(".env") else None)
    text = fakeify_text(p.read_text(encoding="utf-8"), fmt, **kwargs)
    if out is not None:
        Path(out).write_text(text, encoding="utf-8")
    return text


def fakeify_detailed(
    data: Union[str, bytes],
    format: Optional[str] = None,
    *,
    seed: Optional[int] = None,
    consistent: bool = True,
    preserve_keys: bool = True,
    level: Optional[int] = None,
    cli: Union[str, Sequence[str], None] = None,
    server: Optional[str] = None,
    api_key: Optional[str] = None,
    timeout: float = 60,
) -> FakeifyResult:
    """Like :func:`fakeify_text` but also returns the detected format and how many values were replaced."""
    if isinstance(data, bytes):
        data = data.decode("utf-8")
    if not isinstance(data, str):
        raise TypeError(f"fakeify_detailed() needs str or bytes, not {type(data).__name__}")
    if format is not None and format.lower().lstrip(".") not in FORMATS and format.lower() not in ("dotenv", "yml", "markdown", "ndjson", "kv", "log", "txt"):
        raise ValueError(f"Unknown format {format!r}. Use one of: {', '.join(FORMATS)}")
    if not data.strip():
        return FakeifyResult(data, "PlainText", 0)

    server = server or os.environ.get("FAKEIFY_SERVER")
    if server and cli is None:
        return _via_server(data, format, seed, consistent, preserve_keys, level, server, api_key or os.environ.get("FAKEIFY_API_KEY"), timeout)
    return _via_cli(data, format, seed, consistent, preserve_keys, level, cli, timeout)


#: Aggressiveness levels.
LEVELS = {1: "Light", 2: "Gentle", 3: "Balanced", 4: "Aggressive", 5: "Maximum"}


def _check_level(level) -> int:
    if isinstance(level, str):
        names = {v.lower(): k for k, v in LEVELS.items()}
        if level.lower() in names:
            return names[level.lower()]
        level = int(level)
    if level not in LEVELS:
        raise ValueError("level must be 1-5 (Light, Gentle, Balanced, Aggressive, Maximum)")
    return int(level)


# ───────────────────────────── backends ─────────────────────────────

def find_cli(cli: Union[str, Sequence[str], None] = None) -> list:
    """Work out how to run the fakeify CLI. Order: ``cli`` argument, ``FAKEIFY_CLI``, ``fakeify`` on PATH."""
    candidate = cli if cli is not None else os.environ.get("FAKEIFY_CLI")
    if candidate:
        if isinstance(candidate, str):
            # Allows "dotnet /path/fakeify.dll" as well as a plain path with spaces.
            return [candidate] if Path(candidate).exists() else shlex.split(candidate, posix=os.name != "nt")
        return list(candidate)
    for name in ("fakeify", "fakeify.exe", "fakeify-cli"):
        found = shutil.which(name)
        if found:
            return [found]
    raise FakeifyNotFound(
        "Couldn't find the fakeify command-line tool. Download fakeify-cli-<platform> from "
        "https://github.com/stumarti/Fakeify/releases and put it on your PATH (as 'fakeify'), "
        "or set FAKEIFY_CLI to its path, or set FAKEIFY_SERVER to a running Fakeify server URL."
    )


def _via_cli(data, format, seed, consistent, preserve_keys, level, cli, timeout) -> FakeifyResult:
    cmd = find_cli(cli) + ["--json"]
    if format and format.lower() != "auto":
        cmd += ["--format", format]
    if seed is not None:
        cmd += ["--seed", str(int(seed))]
    if not consistent:
        cmd.append("--no-consistent")
    if not preserve_keys:
        cmd.append("--fake-keys")
    if level is not None:
        cmd += ["--level", str(_check_level(level))]
    try:
        proc = subprocess.run(cmd, input=data.encode("utf-8"), capture_output=True, timeout=timeout)
    except FileNotFoundError as e:
        raise FakeifyNotFound(f"Couldn't run {cmd[0]!r}: {e}") from e
    except subprocess.TimeoutExpired as e:
        raise FakeifyError(f"fakeify took longer than {timeout} s") from e

    stdout = proc.stdout.decode("utf-8", errors="replace")
    try:
        payload = json.loads(stdout) if stdout.strip() else {}
    except json.JSONDecodeError:
        payload = {}
    if payload.get("error"):
        raise FakeifyError(payload["error"])
    if proc.returncode != 0 or "output" not in payload:
        msg = proc.stderr.decode("utf-8", errors="replace").strip() or f"fakeify exited with code {proc.returncode}"
        raise FakeifyError(msg)
    return FakeifyResult(payload["output"], payload.get("format", ""), int(payload.get("replaced", 0)), payload.get("warning"))


def _via_server(data, format, seed, consistent, preserve_keys, level, server, api_key, timeout) -> FakeifyResult:
    query = {}
    if format and format.lower() != "auto":
        query["format"] = format
    if seed is not None:
        query["seed"] = str(int(seed))
    if not consistent:
        query["consistent"] = "false"
    if not preserve_keys:
        query["keys"] = "fake"
    if level is not None:
        query["level"] = str(_check_level(level))
    url = server.rstrip("/") + "/fakeify" + ("?" + urllib.parse.urlencode(query) if query else "")
    req = urllib.request.Request(url, data=data.encode("utf-8"), method="POST",
                                 headers={"Content-Type": "text/plain; charset=utf-8"})
    if api_key:
        req.add_header("X-Fakeify-Key", api_key)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as resp:
            body = resp.read().decode("utf-8")
            return FakeifyResult(body, resp.headers.get("X-Fakeify-Format", ""),
                                 int(resp.headers.get("X-Fakeify-Replaced", "0") or 0),
                                 resp.headers.get("X-Fakeify-Warning"))
    except urllib.error.HTTPError as e:
        raise FakeifyError(f"Fakeify server returned {e.code}: {e.read().decode('utf-8', 'replace').strip()}") from e
    except urllib.error.URLError as e:
        raise FakeifyNotFound(f"Couldn't reach the Fakeify server at {server}: {e.reason}") from e
