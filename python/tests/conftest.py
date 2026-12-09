import os
from pathlib import Path

import pytest

import fakeify

SAMPLES = Path(__file__).resolve().parents[2] / "samples"


def _cli_available() -> bool:
    try:
        fakeify.find_cli()
        return True
    except fakeify.FakeifyNotFound:
        return False


def pytest_collection_modifyitems(config, items):
    has_cli = _cli_available()
    has_server = bool(os.environ.get("FAKEIFY_SERVER"))
    skip_cli = pytest.mark.skip(reason="fakeify CLI not found (set FAKEIFY_CLI or put fakeify on PATH)")
    skip_server = pytest.mark.skip(reason="no Fakeify server (set FAKEIFY_SERVER)")
    for item in items:
        if "integration" in item.keywords and not has_cli:
            item.add_marker(skip_cli)
        if "server" in item.keywords and not has_server:
            item.add_marker(skip_server)


@pytest.fixture
def samples() -> Path:
    return SAMPLES


@pytest.fixture
def cli_only(monkeypatch):
    """Make sure integration tests use the CLI even when FAKEIFY_SERVER is set."""
    monkeypatch.delenv("FAKEIFY_SERVER", raising=False)
