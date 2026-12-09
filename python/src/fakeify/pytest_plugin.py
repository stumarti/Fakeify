"""pytest integration — installed automatically with the package.

    def test_signup(fakeify):
        user = fakeify({"name": "Sarah Connor", "email": "sarah@corp.com"})
        assert "@" in user["email"]

The ``fakeify`` fixture is seeded from the test's id, so each test gets stable fake data across runs
(change it with ``fakeify.reseed(n)`` or ``--fakeify-seed``).
"""
from __future__ import annotations

import os
import zlib
from typing import Any, Optional

import pytest

import fakeify as _fakeify


class FakeifyFixture:
    """Callable returned by the ``fakeify`` fixture."""

    def __init__(self, seed: Optional[int], level: Optional[int] = None):
        self.seed = seed
        self.level = level

    def _defaults(self, kwargs):
        kwargs.setdefault("seed", self.seed)
        if self.level is not None:
            kwargs.setdefault("level", self.level)
        return kwargs

    def __call__(self, data: Any, format: Optional[str] = None, **kwargs: Any) -> Any:
        return _fakeify.fakeify(data, format, **self._defaults(kwargs))

    def text(self, data: Any, format: Optional[str] = None, **kwargs: Any) -> str:
        return _fakeify.fakeify_text(data, format, **self._defaults(kwargs))

    def file(self, path: Any, format: Optional[str] = None, **kwargs: Any) -> str:
        return _fakeify.fakeify_file(path, format, **self._defaults(kwargs))

    def detailed(self, data: Any, format: Optional[str] = None, **kwargs: Any) -> _fakeify.FakeifyResult:
        return _fakeify.fakeify_detailed(data, format, **self._defaults(kwargs))

    def reseed(self, seed: Optional[int]) -> None:
        self.seed = seed


def pytest_addoption(parser):
    group = parser.getgroup("fakeify")
    group.addoption("--fakeify-seed", type=int, default=None,
                    help="Base seed for the fakeify fixture (default: derived from each test id).")
    group.addoption("--fakeify-level", type=int, default=None,
                    help="Aggressiveness for the fakeify fixture: 1 Light … 5 Maximum (default 3).")
    group.addoption("--fakeify-random", action="store_true",
                    help="Give the fakeify fixture new random values on every run.")


@pytest.fixture
def fakeify(request) -> FakeifyFixture:
    """Fake data generator: ``fakeify(real)`` returns a fake version with the same structure and types."""
    level = request.config.getoption("--fakeify-level")
    if request.config.getoption("--fakeify-random"):
        return FakeifyFixture(None, level)
    base = request.config.getoption("--fakeify-seed")
    if base is None:
        base = int(os.environ.get("FAKEIFY_SEED", "0") or 0)
    seed = (zlib.crc32(request.node.nodeid.encode("utf-8")) ^ base) & 0x7FFFFFFF
    return FakeifyFixture(seed, level)
