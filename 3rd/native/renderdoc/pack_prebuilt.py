"""Pack the current runtime into optional offline bundles in `prebuilt/`.

`setup.ps1` normally downloads the interpreter from python.org and installs the
pinned packages with pip, so a plain checkout needs neither archive. Pack them
only when the runtime has to reach a machine without network access: drop both
archives into `prebuilt/` and setup.ps1 prefers them over the network.

Inputs:
  python/                         runtime built by setup.ps1 (git-ignored)

Outputs (git-ignored; `git add -f` only if a bundle must ship with the repo):
  prebuilt/python313.zip          interpreter, without Lib/ (site-packages)
  prebuilt/deps.zip               Lib/site-packages, minus the custom binaries

Usage:  py -3.13 pack_prebuilt.py
"""

import os
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent
PREBUILT = ROOT / "prebuilt"
PYTHON_SRC = ROOT / "python"
DEPS_SRC = PYTHON_SRC / "Lib" / "site-packages"

PYTHON_SKIP_DIRS = {"Lib", "__pycache__"}
DEPS_SKIP_DIRS = {"__pycache__"}
# Shipped as loose files in prebuilt/ so the custom build stays visible in git.
DEPS_SKIP_IN_LIB = {"renderdoc.pyd", "renderdoc.dll", "d3dcompiler_47.dll"}


def pack_python() -> Path:
    out = PREBUILT / "python313.zip"
    if not (PYTHON_SRC / "python.exe").is_file():
        raise SystemExit(f"missing runtime: {PYTHON_SRC} (run setup.ps1 first)")
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for root, dirs, files in os.walk(PYTHON_SRC):
            dirs[:] = sorted(d for d in dirs if d not in PYTHON_SKIP_DIRS)
            for name in sorted(files):
                path = Path(root) / name
                z.write(path, path.relative_to(PYTHON_SRC).as_posix())
    return out


def pack_deps() -> Path:
    out = PREBUILT / "deps.zip"
    if not DEPS_SRC.is_dir():
        raise SystemExit(f"missing site-packages: {DEPS_SRC} (run setup.ps1 first)")
    count = 0
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for root, dirs, files in os.walk(DEPS_SRC):
            dirs[:] = sorted(d for d in dirs if d not in DEPS_SKIP_DIRS)
            for name in sorted(files):
                if name.endswith(".pyc"):
                    continue
                path = Path(root) / name
                rel = path.relative_to(DEPS_SRC).as_posix()
                if rel.startswith("renderdoc_mcp/lib/") and name in DEPS_SKIP_IN_LIB:
                    continue
                z.write(path, rel)
                count += 1
    print(f"  {count} files packed")
    return out


def main() -> None:
    PREBUILT.mkdir(exist_ok=True)
    for packer in (pack_python, pack_deps):
        out = packer()
        print(f"{out.name}: {out.stat().st_size / (1024 * 1024):.1f} MB")


if __name__ == "__main__":
    main()
