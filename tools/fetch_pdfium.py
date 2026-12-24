"""Download the PDFium library (PDF support) for each platform into src/Fakeify.Documents/native/<rid>/.

PDFium is Google's PDF engine (BSD/Apache licensed). The builds come from the pypdfium2 project's wheels on PyPI,
pinned by exact file name and SHA-256: a wheel that doesn't match is refused and the build stops, so a changed or
added file on PyPI can never end up inside Fakeify. To update, change VERSION and every hash together.

    python tools/fetch_pdfium.py                 # this machine's platform
    python tools/fetch_pdfium.py win-x64 linux-x64 osx-arm64
    python tools/fetch_pdfium.py all
"""
import hashlib, io, os, platform, sys, urllib.request, zipfile

VERSION = "5.16.0"   # pypdfium2 release (PDFium build 161.0.8216)
WHEELS = {
    # rid: (wheel file name, SHA-256 of the wheel, library inside it)
    "win-x64": ("pypdfium2-5.16.0-py3-none-win_amd64.whl",
                "20b6c37a2e88c2f8a446f4c64fa782fb55851202026bff743583be7ea7be47dc", "pdfium.dll"),
    "win-arm64": ("pypdfium2-5.16.0-py3-none-win_arm64.whl",
                  "b16e74ee74b5390c96d446d8cb56ebb4f7056c4755ec4ea6a16e637515a21e59", "pdfium.dll"),
    "linux-x64": ("pypdfium2-5.16.0-py3-none-manylinux_2_17_x86_64.manylinux2014_x86_64.whl",
                  "0e3db86fab2a61f32fee081bad893fd7935bf2ff48f1dadd4d38d53d27058e75", "libpdfium.so"),
    "linux-arm64": ("pypdfium2-5.16.0-py3-none-manylinux_2_17_aarch64.manylinux2014_aarch64.whl",
                    "eed3dcd8ca89a4333ba55900ff3ffa69489a09baf36a508828754b1f913134a9", "libpdfium.so"),
    "osx-x64": ("pypdfium2-5.16.0-py3-none-macosx_13_0_x86_64.whl",
                "65aeda7bb1baa9b445b4a5e0312ad2e753f0d0b54f3a44628f7fdbf7c2b1cdd1", "libpdfium.dylib"),
    "osx-arm64": ("pypdfium2-5.16.0-py3-none-macosx_13_0_arm64.whl",
                  "c5da8b7dda11331208dc5678f06184ed87444078dd3cdc9830aa56c4f9c427cc", "libpdfium.dylib"),
}
ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src", "Fakeify.Documents", "native")


def host_rid():
    arch = "arm64" if platform.machine().lower() in ("arm64", "aarch64") else "x64"
    system = {"Windows": "win", "Darwin": "osx"}.get(platform.system(), "linux")
    return f"{system}-{arch}"


def main(rids):
    for rid in rids:
        if rid not in WHEELS:
            sys.exit(f"Unknown platform {rid!r}; known: {', '.join(WHEELS)}")
        wheel, sha256, lib = WHEELS[rid]
        target = os.path.join(ROOT, rid, lib)
        if os.path.exists(target):
            print(f"{rid}: already there")
            continue
        # PyPI's fixed download address for a file (no index lookup, so nothing can be swapped in there).
        url = f"https://files.pythonhosted.org/packages/py3/p/pypdfium2/{wheel}"
        print(f"{rid}: downloading {wheel}")
        with urllib.request.urlopen(url, timeout=300) as r:
            data = r.read()
        actual = hashlib.sha256(data).hexdigest()
        if actual != sha256:
            sys.exit(f"{rid}: SHA-256 mismatch for {wheel}\n  expected {sha256}\n  got      {actual}\nRefusing to use it.")
        with zipfile.ZipFile(io.BytesIO(data)) as z:
            name = next(n for n in z.namelist() if n.endswith("/" + lib))
            os.makedirs(os.path.dirname(target), exist_ok=True)
            with open(target, "wb") as out:
                out.write(z.read(name))
            licenses = [n for n in z.namelist() if "LICENSE" in n.upper() or "licenses/" in n.lower()]
            notice = [f"PDFium binaries from pypdfium2 {VERSION} (https://github.com/pypdfium2-team/pypdfium2).",
                      "PDFium: https://pdfium.googlesource.com/pdfium/ — BSD-3-Clause / Apache-2.0.", ""]
            for n in licenses:
                if n.endswith("/"):
                    continue
                notice += [f"==== {n}", z.read(n).decode("utf-8", "replace"), ""]
            with open(os.path.join(ROOT, "LICENSE-pdfium.txt"), "w", encoding="utf-8") as out:
                out.write("\n".join(notice))
    return 0


if __name__ == "__main__":
    args = sys.argv[1:] or [host_rid()]
    if args == ["all"]:
        args = list(WHEELS)
    sys.exit(main(args))
