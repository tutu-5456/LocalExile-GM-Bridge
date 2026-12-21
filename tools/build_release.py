#!/usr/bin/env python3
"""Build one flat release zip for Waypoint: out/<id>-<version>.zip

Waypoint installs a mod from the release asset ``<id>-<version>.zip`` on the tag ``<id>-v<version>``,
and unpacks it straight into ``Mods/Binaries/<id>/`` -- so the zip holds mod.json at its root, not a
folder. This script copies a built mod folder into that shape, leaves out what must never ship (the
checkout's own assemblies, .pdb, local editor state), and writes the sha256 beside it.

  # package what a checkout already built
  python tools/build_release.py --source ../LocalExile/Mods/Binaries/gm-bridge

  # build the mod from this repository first, then package it
  python tools/build_release.py --build --checkout ../LocalExile

Needs nothing but Python 3 and (for --build) the .NET 10 SDK.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import subprocess
import sys
import zipfile
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
MOD_ID = "gm-bridge"

# Never in a release: the checkout's own assemblies (the Gateway has them), debug symbols, the mod's
# local UI state, and anything that would overwrite the player's data.
# Never ship local runtime state from the checkout's build folder: DPS idle config and per-character GM buff
# selections belong to the player and are created at runtime.
SKIP_FILES = {"editor-state.json", "dps-settings.json", "gm-buffs.json"}
SKIP_SUFFIXES = (".pdb", ".zip", ".nupkg", ".user")
SKIP_PREFIXES = ("GameServer.",)


def say(msg: str) -> None:
    print(msg, flush=True)


def fail(msg: str) -> "NoReturn":  # type: ignore[name-defined]
    say("ERROR: " + msg)
    sys.exit(1)


def manifest_version(folder: Path) -> str:
    path = folder / "mod.json"
    if not path.is_file():
        fail(f"{path} is missing: {folder} is not a mod folder")
    manifest = json.loads(path.read_text(encoding="utf-8-sig"))
    version = str(manifest.get("version", ""))
    if not re.fullmatch(r"\d+\.\d+\.\d+", version):
        fail(f"{path} has version '{version}', not <major>.<minor>.<patch>")
    return version


def checkout_version(index_version: str) -> None:
    """The index must name the version it ships; a stale mods.json is the one mistake Waypoint shows."""
    index = REPO / "mods.json"
    if not index.is_file():
        return
    entries = json.loads(index.read_text(encoding="utf-8-sig")).get("mods", [])
    for entry in entries:
        if entry.get("id") == MOD_ID and str(entry.get("version")) != index_version:
            fail(f"mods.json says {MOD_ID} is {entry.get('version')}, but the mod is {index_version}: "
                 f"bump it in both places")


def build(checkout: Path) -> Path:
    if not (checkout / "GameServer.slnx").is_file() and not (checkout / "src").is_dir():
        fail(f"{checkout} does not look like a LocalExile checkout (no src/)")
    project = REPO / "mods" / MOD_ID / "Server" / f"{MOD_ID}.csproj"
    cmd = ["dotnet", "build", str(project), "-c", "Release", "-v", "q", "--nologo",
           f"-p:LocalExileRoot={checkout}"]
    say("$ " + " ".join(cmd))
    if subprocess.call(cmd) != 0:
        fail("dotnet build failed")
    return checkout / "Mods" / "Binaries" / MOD_ID


# Assets the repository owns and the build does not produce: i18n/, icons/ and the like. A checkout that
# was packaged by hand before may hold uncompressed copies of them in Mods/Binaries/<id>/, so they are
# never taken from the build output -- the repository's version is the one that ships.
ASSET_DIRS = {p.name for p in (REPO / "mods" / MOD_ID).iterdir()
              if p.is_dir() and p.name not in {"Server", "bin", "obj"}}


def keep(path: Path) -> bool:
    name = path.name
    return not (name in SKIP_FILES or name.endswith(SKIP_SUFFIXES) or name.startswith(SKIP_PREFIXES))


def built_files(source: Path) -> dict[str, Path]:
    """What the build produced: the .dll, mod.json, settings.json, the page, icon.png."""
    out: dict[str, Path] = {}
    for root, dirs, names in os.walk(source):
        dirs[:] = sorted(d for d in dirs if d not in {"data", "Client", "bin", "obj", "__pycache__"})
        for name in sorted(names):
            path = Path(root) / name
            rel = path.relative_to(source)
            if rel.parts and rel.parts[0] in ASSET_DIRS:
                continue
            if keep(path):
                out[rel.as_posix()] = path
    return out


def asset_files() -> dict[str, Path]:
    """What the build does not carry: the mod's own assets (i18n/, icons/ and any other non-source file).

    A build only copies mod.json, settings.json, icon.png and the page; the translation data and the item
    icons are the mod's own payload and live in this repository, so they are added here.
    """
    root = REPO / "mods" / MOD_ID
    out: dict[str, Path] = {}
    for path in sorted(root.rglob("*")):
        if not path.is_file():
            continue
        parts = path.relative_to(root).parts
        if parts[0] in {"Server", "bin", "obj", "__pycache__", ".vs"}:
            continue
        if path.name in {"README.md", "CHANGELOG.md"} or path.suffix in {".cs", ".csproj"}:
            continue
        if parts[0] == "icons" and path.suffix == ".png":
            continue                        # shipped inside icons.pak, not as loose files
        if not keep(path):
            continue
        out[path.relative_to(root).as_posix()] = path
    return out


def pack_icons(out_dir: Path) -> "Path | None":
    """Zip the loose artwork into one icons.pak.

    Waypoint refuses to install a mod holding more than 2000 files, and ~4300 loose PNGs spend that budget on artwork
    alone. The pack is a zip by content but a .pak by name: a .zip inside a release package is forbidden, and the mod
    opens it as an archive regardless of the extension. Stored, not deflated -- PNG is already compressed.
    """
    root = REPO / "mods" / MOD_ID / "icons"
    pngs = sorted(root.glob("*.png"))
    if not pngs:
        return None
    out_dir.mkdir(parents=True, exist_ok=True)
    dest = out_dir / "icons.pak"
    if dest.exists():
        dest.unlink()
    with zipfile.ZipFile(dest, "w", zipfile.ZIP_STORED) as z:
        for png in pngs:
            z.write(png, png.name)          # flat: <key>.png sits at the pack root
    say(f"icons    {dest.name}  ({len(pngs)} icons, {dest.stat().st_size / 1048576:.2f} MB)")
    return dest


def write_zip(source: Path, out_dir: Path, version: str) -> tuple[Path, int, int]:
    out_dir.mkdir(parents=True, exist_ok=True)
    target = out_dir / f"{MOD_ID}-{version}.zip"
    if target.exists():
        target.unlink()

    files = asset_files()
    pack = pack_icons(out_dir)
    if pack is not None:
        files["icons/icons.pak"] = pack
    files.update(built_files(source))       # the build wins on anything it produces
    if "mod.json" not in files:
        fail(f"{source}/mod.json is missing")
    if f"{MOD_ID}.dll" not in files:
        fail(f"{source}/{MOD_ID}.dll is missing: build the mod first")

    total = 0
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for arc in sorted(files):
            z.write(files[arc], arc)        # flat: mod.json sits at the zip root
            total += files[arc].stat().st_size
    return target, len(files), total


def main() -> None:
    parser = argparse.ArgumentParser(description=f"Package {MOD_ID} as a Waypoint release zip.")
    parser.add_argument("--source", type=Path, help="a built mod folder, e.g. <checkout>/Mods/Binaries/gm-bridge")
    parser.add_argument("--build", action="store_true", help="build the mod from this repository first")
    parser.add_argument("--checkout", type=Path, default=None, help="LocalExile checkout (with --build)")
    parser.add_argument("--out", type=Path, default=REPO / "out", help="where the zip goes (default: out/)")
    args = parser.parse_args()

    version = manifest_version(REPO / "mods" / MOD_ID)
    checkout_version(version)

    source: Path
    if args.build:
        checkout = (args.checkout or REPO.parent / "LocalExile").resolve()
        source = build(checkout)
    elif args.source:
        source = args.source.resolve()
    else:
        guess = REPO.parent / "LocalExile" / "Mods" / "Binaries" / MOD_ID
        if not guess.is_dir():
            fail("pass --source <built mod folder>, or --build --checkout <LocalExile checkout>")
        source = guess

    if not source.is_dir():
        fail(f"{source} is not a folder: build the mod first")
    if manifest_version(source) != version:
        fail(f"{source}/mod.json is not version {version}: rebuild it, or bump mods/gm-bridge/mod.json")

    target, count, total = write_zip(source, args.out.resolve(), version)
    digest = hashlib.sha256(target.read_bytes()).hexdigest()
    (target.with_suffix(".zip.sha256")).write_text(digest + "\n", encoding="utf-8")

    say(f"tag      {MOD_ID}-v{version}")
    say(f"asset    {target.name}  ({count} files, {total / 1048576:.2f} MB unpacked, "
        f"{target.stat().st_size / 1048576:.2f} MB zipped)")
    say(f"sha256   {digest}")


if __name__ == "__main__":
    main()
