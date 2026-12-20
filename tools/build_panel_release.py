#!/usr/bin/env python3
"""Build and package the gm-bridge-panel 2.3.1 release.

Waypoint installs a mod from the release ``<id>-v<version>`` whose asset is ``<id>-<version>.zip``; for a dual-side
mod (LECE ``nativeClient`` in mod.json) that zip holds the server half (mod.json, gm-bridge-panel.dll) and the client
half (mod.json, gm-bridge-panel.Client.dll) at its root. Waypoint splits them into ``Mods/Binaries/gm-bridge-panel/``
and ``Client/Mods/gm-bridge-panel/`` itself.

  # build both halves and package (what .github/workflows/panel-release.yml runs)
  python tools/build_panel_release.py --build --checkout ../LocalExile --sdk-feed client-sdk

  # optionally also write a manual bundle: unzip at the LocalExile checkout root, with the gm-bridge 1.26.1 backend
  python tools/build_panel_release.py --build --checkout ../LocalExile --sdk-feed client-sdk \
      --backend-zip out/gm-bridge-1.26.1.zip

The server half is a no-op IMod (Server/GmBridgePanelHost.cs): it only gives the client panel a proper dual-side
package. The panel's backend is the gm-bridge 1.26.1 server mod (its /api/* routes, including /api/dps, /api/buffs, /api/buff_apply and /api/buff_clear), which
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
BACKEND_VERSION = "1.26.1"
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

    It lays out the gm-bridge 1.26.1 backend under Mods/Binaries/gm-bridge/, the panel's no-op server half under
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

gm-bridge {BACKEND_VERSION} 配套的游戏内窗口（LECE 原生客户端框架 + ImGui Overlay），不依赖浏览器：角色编辑、发物品/珠宝、装备词缀、背包、升华、藏身处、指令参考、测试木桩、增益减益 buff、实时伤害 DPS 悬浮窗与左侧「实时伤害设置」页。

**需 LECE（LocalExile Client Extender）与 gm-bridge {BACKEND_VERSION} 服务端模组（127.0.0.1:6125）**：面板是 LECE 原生客户端模组，必须先装好 LECE 与后端才能使用。

## 本版更新（2.3.1）

- **实时伤害 DPS 悬浮窗改版**：改为每项独占一行（标签 + 数值），不再横向堆叠把窗口撑宽；可显示项目包括实时伤害（5 秒）、平均伤害（DPS）、总伤害、暴击数、命中次数、平均单次伤害、暴击率、持续伤害次数、最高单次伤害、击杀数、目标数、持续时间、距清零时间、伤害类型分布（非零项分行）。移除了窗口里的「10 秒无伤害清零」「10 秒内未造成伤害，造成伤害后重新计数」固定文字。
- **左侧新增「实时伤害设置」页**：开关悬浮窗、立即清零计数；设置**无伤害清零时间**（3–120 秒，默认 10 秒，调用 `POST /api/dps {{"action":"config","idleResetSeconds":N}}` 立即生效并保存到 `dps-settings.json`）；勾选需要显示的项目、逐项用调色板设置文字颜色并实时预览，支持全部显示/隐藏与恢复默认项目/颜色（保存到 `panel-settings.json`）。
- **增益减益 buff 页更新**：列表清洗为 1001 条（增益 680 / 减益 321），隐藏全部带客户端原生行为、GM 直接赋予会闪退的条目（Aegis 守护、念动壁垒、血液屏障等）；每栏新增「赋予筛选（N）」按当前搜索批量赋予（先点一次确认、4 秒内再点执行，跳过原生行为与已赋予条目）；GM 赋予的 buff 按角色记录到 `gm-buffs.json`，切换地图/重进区域/重新登录后自动重新赋予，模块热重载后也能自动找回，不再误显示为「已赋予 · 游戏」，清除按钮始终可用。
- **模组清单汉化**：Waypoint 列表与详情页改为中文名称「GM 桥 · 游戏内面板」与中文功能简介，并明确标注需要 LECE 与 gm-bridge；`nativeClient.required = true`。
- 保留 2.3.0 的拼音首字母检索、buff 汉化/单条解除/分页、字体大小滑块（60%–160%）与 4K/高 DPI 修复。
- 后端需 gm-bridge {BACKEND_VERSION}（`/api/dps`、`POST /api/dps` 配置清零时间、`/api/buffs`、`/api/buff_apply`、`/api/buff_apply_many`、`/api/buff_clear`）。

## 安装（两种方式任选）

1. **Waypoint（推荐）**：在 Waypoint 的 Mods → Browse 右上角添加仓库 `https://github.com/tutu-5456/LocalExile-GM-Bridge`，安装「GM 桥 · 游戏内面板」；Waypoint 会提示一并安装它所依赖的「GM 外置修改器桥」(gm-bridge {BACKEND_VERSION})。需要本机已装好 LECE。
2. **手动一次包**：下载 `gm-bridge-panel-{version}-manual.zip`，解压到 LocalExile 检出根目录（内含 `Mods/Binaries/gm-bridge/`（{BACKEND_VERSION} 后端）、`Mods/Binaries/gm-bridge-panel/`、`Client/Mods/gm-bridge-panel/`），然后按平时方式启动游戏。

进入游戏后按 **F8**（默认，可在面板「设置」页改键）或 **Insert** 显示/隐藏窗口；首次使用会从系统字体（等线/黑体/微软雅黑）加载中文字体。设置页可调界面透明度（25%–100%）、字体大小（60%–160%）与服务端端口（默认 6125）。

## 说明

- `gm-bridge-panel-{version}.zip` 是 Waypoint 双半模组发布包（服务端小桩 + 客户端 DLL），`gm-bridge-panel-{version}-manual.zip` 是一次解压包（内含 gm-bridge {BACKEND_VERSION} 后端）。
- 配套版本：LocalExile 0.7.3-beta 至 0.9.1-beta，客户端 3.29.3c / 3.29.3d，LECE SDK >=1.5.0 <2.0.0（构建使用 1.8.1）。

---

**English**: GM Bridge Panel {version} is the in-game ImGui GM panel (a LECE native client mod) for LocalExile 0.9.1-beta (clients 3.29.3c/d, LECE 1.8.1). **It requires LECE (LocalExile Client Extender) and the gm-bridge {BACKEND_VERSION} backend (127.0.0.1:6125).** New in 2.3.1: the real-time DPS overlay lists every metric on its own line so the window stays narrow, with selectable metrics, per-metric colors and a configurable idle timeout (3-120 s) on a new "实时伤害设置" sidebar page (`POST /api/dps {{"action":"config","idleResetSeconds":N}}`); the gain/debuff buff page is curated to 1001 entries (native-behaviour rows that crash the client are hidden), adds per-column bulk apply of the current filter, remembers GM-given buffs per character in `gm-buffs.json` and re-applies them after area changes or relogin (and recovers state after a mod hot reload). The Waypoint manifest is now localized to Chinese. Install with Waypoint from `https://github.com/tutu-5456/LocalExile-GM-Bridge`, or extract `gm-bridge-panel-{version}-manual.zip` at the LocalExile checkout root. Press F8 (or Insert) in game to toggle the panel.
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
                        help="also write the manual all-in-one zip using this gm-bridge 1.26.1 release zip")
    parser.add_argument("--out", type=Path, default=REPO / "out", help="where the release files go (default: out/)")
    args = parser.parse_args()

    version = manifest_version()
    out_dir = args.out.resolve()
    out_dir.mkdir(parents=True, exist_ok=True)

    if args.build:
        if not args.sdk_feed:
            fail("--build needs --sdk-feed <folder with LocalExile.Client.Sdk.1.8.1.nupkg>")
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
