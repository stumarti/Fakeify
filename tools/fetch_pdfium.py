"""Download the PDFium library (PDF support) for each platform into src/Fakeify.Documents/native/<rid>/.

PDFium is Google's PDF engine (BSD/Apache licensed). The builds come from the pypdfium2 project's wheels on PyPI,
pinned to one version so every build uses the same library.

    python tools/fetch_pdfium.py                 # this machine's platform
    python tools/fetch_pdfium.py win-x64 linux-x64 osx-arm64
    python tools/fetch_pdfium.py all
"""
import io, json, os, platform, sys, urllib.request, zipfile

VERSION = "5.16.0"   # pypdfium2 release (PDFium build 161.0.8216)
WHEELS = {
    "win-x64": ("win_amd64", "pdfium.dll"),
    "win-arm64": ("win_arm64", "pdfium.dll"),
    "linux-x64": ("manylinux_2_17_x86_64", "libpdfium.so"),
    "linux-arm64": ("manylinux_2_17_aarch64", "libpdfium.so"),
    "osx-x64": ("macosx_13_0_x86_64", "libpdfium.dylib"),
    "osx-arm64": ("macosx_13_0_arm64", "libpdfium.dylib"),
}
ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src", "Fakeify.Documents", "native")


def host_rid():
    arch = "arm64" if platform.machine().lower() in ("arm64", "aarch64") else "x64"
    system = {"Windows": "win", "Darwin": "osx"}.get(platform.system(), "linux")
    return f"{system}-{arch}"


def main(rids):
    with urllib.request.urlopen(f"https://pypi.org/pypi/pypdfium2/{VERSION}/json", timeout=60) as r:
        files = json.load(r)["urls"]
    for rid in rids:
        tag, lib = WHEELS[rid]
        target = os.path.join(ROOT, rid, lib)
        if os.path.exists(target):
            print(f"{rid}: already there")
            continue
        wheel = next(f for f in files if f["filename"].endswith(".whl") and tag in f["filename"])
        print(f"{rid}: downloading {wheel['filename']}")
        with urllib.request.urlopen(wheel["url"], timeout=300) as r:
            data = r.read()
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
