#!/usr/bin/env python3
"""Build and package the gm-bridge-panel 2.17.1 release.

Waypoint installs a mod from the release ``<id>-v<version>`` whose asset is ``<id>-<version>.zip``; for a dual-side
mod (LECE ``nativeClient`` in mod.json) that zip holds the server half (mod.json, gm-bridge-panel.dll) and the client
half (mod.json, gm-bridge-panel.Client.dll) at its root. Waypoint splits them into ``Mods/Binaries/gm-bridge-panel/``
and ``Client/Mods/gm-bridge-panel/`` itself.

  # build both halves and package (what .github/workflows/panel-release.yml runs)
  python tools/build_panel_release.py --build --checkout ../LocalExile --sdk-feed client-sdk

  # optionally also write a manual bundle: unzip at the LocalExile checkout root, with the gm-bridge 1.39.1 backend
  python tools/build_panel_release.py --build --checkout ../LocalExile --sdk-feed client-sdk \
      --backend-zip out/gm-bridge-1.39.1.zip

The server half is a no-op IMod (Server/GmBridgePanelHost.cs): it only gives the client panel a proper dual-side
package. The panel's backend is the gm-bridge 1.39.1 server mod (its /api/* routes, including /api/dps, /api/buffs, /api/buff_apply and /api/buff_clear), which
Waypoint installs alongside the panel through the repository index mods.json.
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
MOD_ID = "gm-bridge-panel"
MOD_ROOT = REPO / "mods" / MOD_ID
SERVER_PROJECT = MOD_ROOT / "Server" / f"{MOD_ID}.csproj"
CLIENT_PROJECT = MOD_ROOT / "Client" / "GmBridgePanel.Client.csproj"
BACKEND_ID = "gm-bridge"
BACKEND_VERSION = "1.39.1"
SKIP_SUFFIXES = (".pdb", ".nupkg", ".user")
SKIP_PREFIXES = ("GameServer.",)


def say(msg: str) -> None:
    print(msg, flush=True)


def fail(msg: str) -> None:
    say("ERROR: " + msg)
    sys.exit(1)


def manifest_version() -> str:
    path = MOD_ROOT / "mod.json"
    if not path.is_file():
        fail(f"{path} is missing")
    manifest = json.loads(path.read_text(encoding="utf-8-sig"))
    if manifest.get("id") != MOD_ID:
        fail(f"{path} says id '{manifest.get('id')}', expected '{MOD_ID}'")
    version = str(manifest.get("version", ""))
    if not re.fullmatch(r"\d+\.\d+\.\d+", version):
        fail(f"{path} has version '{version}', not <major>.<minor>.<patch>")
    index = REPO / "mods.json"
    if index.is_file():
        entries = json.loads(index.read_text(encoding="utf-8-sig")).get("mods", [])
        for entry in entries:
            if entry.get("id") == MOD_ID and str(entry.get("version")) != version:
                fail(f"mods.json says {MOD_ID} is {entry.get('version')}, but the mod is {version}: "
                     f"bump it in both places")
            if entry.get("id") == MOD_ID and entry.get("path") != f"mods/{MOD_ID}":
                fail(f"mods.json says {MOD_ID} lives at '{entry.get('path')}', expected 'mods/{MOD_ID}'")
    return version


def run(cmd: list[str]) -> None:
    say("$ " + " ".join(str(c) for c in cmd))
    if subprocess.call([str(c) for c in cmd]) != 0:
        fail(f"command failed: {cmd[0]}")


def build_server(checkout: Path, out_dir: Path) -> None:
    if not (checkout / "src" / "GameServer.Modding" / "GameServer.Modding.csproj").is_file():
        fail(f"{checkout} does not look like a LocalExile checkout (no src/GameServer.Modding)")
    if out_dir.exists():
        shutil.rmtree(out_dir)
    out_dir.mkdir(parents=True)
    run([
        "dotnet", "build", SERVER_PROJECT, "-c", "Release", "-v", "q", "--nologo",
        f"-p:LocalExileRoot={checkout}",
        f"-p:ModReleaseOutput={out_dir}{os.sep}",
    ])
    if not (out_dir / f"{MOD_ID}.dll").is_file():
        fail(f"server build produced no {MOD_ID}.dll in {out_dir}")


def build_client(sdk_feed: Path, out_dir: Path) -> None:
    if not sdk_feed.is_dir():
        fail(f"client SDK feed '{sdk_feed}' is not a folder")
    if not any(sdk_feed.glob("LocalExile.Client.Sdk.*.nupkg")):
        fail(f"client SDK feed '{sdk_feed}' holds no LocalExile.Client.Sdk.*.nupkg")
    if out_dir.exists():
        shutil.rmtree(out_dir)
    out_dir.mkdir(parents=True)
    run([
        "dotnet", "build", CLIENT_PROJECT, "-c", "Release", "-v", "q", "--nologo",
        f"-p:ClientSdkFeed={sdk_feed}",
        f"-p:ModClientOutput={out_dir}{os.sep}",
    ])
    if not (out_dir / f"{MOD_ID}.Client.dll").is_file():
        fail(f"client build produced no {MOD_ID}.Client.dll in {out_dir}")


def keep(path: Path) -> bool:
    name = path.name
    return not (name.endswith(SKIP_SUFFIXES) or name.startswith(SKIP_PREFIXES))


def stage_release(server_out: Path, client_out: Path, stage: Path) -> None:
    if stage.exists():
        shutil.rmtree(stage)
    stage.mkdir(parents=True)

    # Root manifest and optional assets are authoritative from the repository (never the stale copies in build output).
    shutil.copy2(MOD_ROOT / "mod.json", stage / "mod.json")
    for extra in ("settings.json", "icon.png"):
        if (MOD_ROOT / extra).is_file():
            shutil.copy2(MOD_ROOT / extra, stage / extra)

    copied: set[str] = {"mod.json"}
    server_dll = server_out / f"{MOD_ID}.dll"
    shutil.copy2(server_dll, stage / server_dll.name)
    copied.add(server_dll.name)
    for file in sorted(server_out.iterdir()):
        if not file.is_file() or file.name in copied or not keep(file):
            continue
        if file.name in {"settings.json", "icon.png"}:
            continue                      # repository copy already staged
        shutil.copy2(file, stage / file.name)
        copied.add(file.name)

    client_dll = client_out / f"{MOD_ID}.Client.dll"
    if not client_dll.is_file():
        fail(f"client output is missing {client_dll.name}")
    shutil.copy2(client_dll, stage / client_dll.name)

    # Optional declared client payload folder (none today; kept for completeness).
    manifest = json.loads((MOD_ROOT / "mod.json").read_text(encoding="utf-8-sig"))
    payload_dir = (manifest.get("nativeClient") or {}).get("payloadDir")
    if payload_dir and (MOD_ROOT / payload_dir).is_dir():
        shutil.copytree(MOD_ROOT / payload_dir, stage / payload_dir, dirs_exist_ok=True)


def write_zip(stage: Path, target: Path) -> tuple[int, int]:
    target.parent.mkdir(parents=True, exist_ok=True)
    if target.exists():
        target.unlink()
    entries = sorted(p for p in stage.rglob("*") if p.is_file())
    total = 0
    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
        for path in entries:
            arc = path.relative_to(stage).as_posix()
            z.write(path, arc)
            total += path.stat().st_size
    return len(entries), total


def write_sha256(target: Path) -> str:
    digest = hashlib.sha256(target.read_bytes()).hexdigest()
    target.with_suffix(target.suffix + ".sha256").write_text(digest + "\n", encoding="utf-8")
    return digest


def write_manual_bundle(stage: Path, backend_zip: Path, target: Path, version: str) -> None:
    """A single zip for players who do not use Waypoint: extract it at the LocalExile checkout root.

    It lays out the gm-bridge 1.39.1 backend under Mods/Binaries/gm-bridge/, the panel's no-op server half under
    Mods/Binaries/gm-bridge-panel/ and the LECE client half under Client/Mods/gm-bridge-panel/.
    """
    if not backend_zip.is_file():
        fail(f"backend zip '{backend_zip}' does not exist")
    with zipfile.ZipFile(backend_zip) as backend:
        names = [n for n in backend.namelist() if not n.endswith("/")]
        if "mod.json" not in names or f"{BACKEND_ID}.dll" not in names:
            fail(f"{backend_zip} is not the gm-bridge release zip (expected mod.json and {BACKEND_ID}.dll at its root)")
        manifest = json.loads(backend.read("mod.json").decode("utf-8-sig"))
        if str(manifest.get("version")) != BACKEND_VERSION:
            fail(f"{backend_zip} holds gm-bridge {manifest.get('version')}, expected {BACKEND_VERSION}")

        target.parent.mkdir(parents=True, exist_ok=True)
        if target.exists():
            target.unlink()

        def add(z: zipfile.ZipFile, arc: str, data: bytes) -> None:
            info = zipfile.ZipInfo(arc, date_time=(2026, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            info.external_attr = 0o644 << 16
            z.writestr(info, data)

        with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
            for name in sorted(names):
                add(z, f"Mods/Binaries/{BACKEND_ID}/{name}", backend.read(name))

            mod_json = (stage / "mod.json").read_bytes()
            add(z, f"Mods/Binaries/{MOD_ID}/mod.json", mod_json)
            add(z, f"Mods/Binaries/{MOD_ID}/{MOD_ID}.dll", (stage / f"{MOD_ID}.dll").read_bytes())
            add(z, f"Client/Mods/{MOD_ID}/mod.json", mod_json)
            add(z, f"Client/Mods/{MOD_ID}/{MOD_ID}.Client.dll", (stage / f"{MOD_ID}.Client.dll").read_bytes())


def write_notes(out_dir: Path, version: str) -> Path:
    notes = f"""GM Bridge Panel (gm-bridge-panel) {version}

gm-bridge {BACKEND_VERSION} 配套的游戏内窗口（LECE 客户端模组 + ImGui）：角色编辑、发物品、珠宝、装备与词缀编辑（含外观颜色闪箔样式）、背包、升华、藏身处、147 条 Gateway 指令参考、测试木桩、增益/减益 buff、实时 DPS 悬浮窗、自走施法、称号 Overlay 与娱乐挑战「命运之塔」；支持中文 / EN 切换、自定义快捷键、透明度与字体大小。

**需 LECE（LocalExile Client Extender）与 gm-bridge {BACKEND_VERSION} 服务端模组（127.0.0.1:6125）**；面板只做界面，所有修改经 gm-bridge 接口写入存档（写入前自动快照）。

## 本版更新（{version}）

- 模组说明改为中英双语并精简（中文在前、英文在后），包含功能介绍、使用说明与风险告知。
- 使用说明补充内置面板安装方式：在 Waypoint 添加自定义仓库地址 `https://github.com/tutu-5456/LocalExile-GM-Bridge`（Mods → Browse → 右上角 ⋮ → Add repository by URL）后再安装。
- 无功能改动；同步配套后端 gm-bridge {BACKEND_VERSION}。

## 使用说明

- **Waypoint（推荐）**：在 Waypoint 的 Mods → Browse 右上角 ⋮ → Add repository by URL 添加 `https://github.com/tutu-5456/LocalExile-GM-Bridge`，确认信任提示；在列表找到「GM 桥 · 游戏内面板」点 Install（会提示一并安装 gm-bridge 后端）。网页版 gm-bridge 已在 Waypoint 社区模组列表，可直接安装。安装/升级询问 rawAccess（称号 Overlay 只读探测原生 UI）时请选择允许。
- **手动**：下载 `gm-bridge-panel-{version}-manual.zip`，解压到 LocalExile 检出根目录（内含 `Mods/Binaries/gm-bridge/`（{BACKEND_VERSION} 后端）、`Mods/Binaries/gm-bridge-panel/`、`Client/Mods/gm-bridge-panel/`）。
- 进游戏按 **F8**（默认，可在面板「设置」页改键）或 **Insert** 显示/隐藏；「设置」页可改界面透明度（25%–100%）、字体大小（60%–160%）、语言（中文 / EN）与后端端口（默认 6125）。

## 风险告知

- 面板只做界面，所有修改由 gm-bridge 后端直接写入游戏存档且无二次确认；自动快照不保证可恢复，请先自行备份并在测试角色上使用。
- 称号 Overlay 使用 `rawAccess`（只读探测原生 UI 状态，不修改游戏逻辑或存档）。
- 仅限本机回环使用，请勿将端口暴露到局域网或公网；更新面板 DLL 后需完全退出并重启游戏客户端。

## 说明

- `gm-bridge-panel-{version}.zip` 为 Waypoint 双半包（服务端小桩 + 客户端 DLL）；`gm-bridge-panel-{version}-manual.zip` 为一次解压包（含 gm-bridge {BACKEND_VERSION} 后端）。
- 配套：LocalExile 0.7.3-beta 至 0.10.0-beta，客户端 3.29.3c / 3.29.3d，LECE SDK >=1.5.0 <2.0.0（构建使用 1.9.0）。

---

**English**: GM Bridge Panel {version} is the in-game ImGui panel (LECE client mod) for LocalExile 0.7.3-beta–0.10.0-beta (clients 3.29.3c/d, LECE 1.9.0) and requires the gm-bridge {BACKEND_VERSION} backend (127.0.0.1:6125). Features: character editing, item and jewel spawning, equipment and affix editing (including appearance colour / foil styles), inventory, ascendancy, hideout, 147 Gateway commands, test dummy, gain/loss buffs, real-time DPS overlay, auto-cast, title overlay and the "Fortune Tower" challenge; 中文 / EN UI, rebindable hotkey, opacity and font-size settings.

New in {version}: bilingual (Chinese + English) mod description; usage notes for installing the panel via a custom Waypoint repository; risk notice. No gameplay changes; ships with the gm-bridge {BACKEND_VERSION} backend.

Usage: add the custom repository https://github.com/tutu-5456/LocalExile-GM-Bridge in Waypoint (Mods → Browse → top-right ⋮ → Add repository by URL), then install GM Bridge Panel (Waypoint offers the gm-bridge backend too). Allow rawAccess when asked (read-only native UI probes for the title overlay). Press F8 (or Insert) in game to toggle the panel; the Settings page has opacity, font size, language (中文 / EN) and backend port (default 6125). The manual zip extracts at the LocalExile checkout root.

Risk notice: the panel is only the UI; all changes are written to game saves by the backend without confirmation. Snapshots are taken before writes but are not guaranteed recoverable — back up your saves first and use a test character. Loopback only; never expose the port; fully restart the game client after updating the panel DLL.
"""
    path = out_dir / f"{MOD_ID}-{version}.md"
    path.write_text(notes, encoding="utf-8")
    return path


def main() -> None:
    parser = argparse.ArgumentParser(description=f"Build and package {MOD_ID} as a Waypoint dual-side release zip.")
    parser.add_argument("--build", action="store_true", help="build the server and client halves first")
    parser.add_argument("--checkout", type=Path, default=REPO.parent / "LocalExile",
                        help="LocalExile checkout (with --build, for the server stub's references)")
    parser.add_argument("--sdk-feed", type=Path, help="folder holding LocalExile.Client.Sdk.<version>.nupkg (with --build)")
    parser.add_argument("--backend-zip", type=Path,
                        help="also write the manual all-in-one zip using this gm-bridge 1.39.1 release zip")
    parser.add_argument("--out", type=Path, default=REPO / "out", help="where the release files go (default: out/)")
    args = parser.parse_args()

    version = manifest_version()
    out_dir = args.out.resolve()
    out_dir.mkdir(parents=True, exist_ok=True)

    if args.build:
        if not args.sdk_feed:
            fail("--build needs --sdk-feed <folder with LocalExile.Client.Sdk.1.9.0.nupkg>")
        checkout = args.checkout.resolve()
        sdk_feed = args.sdk_feed.resolve()
        build_dir = out_dir / f"build-{MOD_ID}"
        server_out = build_dir / "server"
        client_out = build_dir / "client"
        build_server(checkout, server_out)
        build_client(sdk_feed, client_out)
    else:
        build_dir = out_dir / f"build-{MOD_ID}"
        server_out = build_dir / "server"
        client_out = build_dir / "client"
        if not (server_out / f"{MOD_ID}.dll").is_file() or not (client_out / f"{MOD_ID}.Client.dll").is_file():
            fail("no build output found; pass --build --checkout <LocalExile> --sdk-feed <folder>")

    stage = out_dir / MOD_ID
    stage_release(server_out, client_out, stage)

    target = out_dir / f"{MOD_ID}-{version}.zip"
    count, total = write_zip(stage, target)
    digest = write_sha256(target)
    say(f"tag      {MOD_ID}-v{version}")
    say(f"asset    {target.name}  ({count} files, {total / 1048576:.2f} MB unpacked, "
        f"{target.stat().st_size / 1048576:.2f} MB zipped)")
    say(f"sha256   {digest}")
    for file in sorted(p for p in stage.rglob("*") if p.is_file()):
        say(f"  {file.relative_to(stage).as_posix()}")

    if args.backend_zip:
        manual = out_dir / f"{MOD_ID}-{version}-manual.zip"
        write_manual_bundle(stage, args.backend_zip.resolve(), manual, version)
        manual_digest = write_sha256(manual)
        say(f"manual   {manual.name}  ({manual.stat().st_size / 1048576:.2f} MB zipped, "
            f"sha256 {manual_digest})")

    notes = write_notes(out_dir, version)
    say(f"notes    {notes.name}")


if __name__ == "__main__":
    main()
