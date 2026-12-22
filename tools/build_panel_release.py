#!/usr/bin/env python3
"""Build and package the gm-bridge-panel 2.5.0 release.

Waypoint installs a mod from the release ``<id>-v<version>`` whose asset is ``<id>-<version>.zip``; for a dual-side
mod (LECE ``nativeClient`` in mod.json) that zip holds the server half (mod.json, gm-bridge-panel.dll) and the client
half (mod.json, gm-bridge-panel.Client.dll) at its root. Waypoint splits them into ``Mods/Binaries/gm-bridge-panel/``
and ``Client/Mods/gm-bridge-panel/`` itself.

  # build both halves and package (what .github/workflows/panel-release.yml runs)
  python tools/build_panel_release.py --build --checkout ../LocalExile --sdk-feed client-sdk

  # optionally also write a manual bundle: unzip at the LocalExile checkout root, with the gm-bridge 1.27.0 backend
  python tools/build_panel_release.py --build --checkout ../LocalExile --sdk-feed client-sdk \
      --backend-zip out/gm-bridge-1.27.0.zip

The server half is a no-op IMod (Server/GmBridgePanelHost.cs): it only gives the client panel a proper dual-side
package. The panel's backend is the gm-bridge 1.27.0 server mod (its /api/* routes, including /api/dps, /api/buffs, /api/buff_apply and /api/buff_clear), which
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
BACKEND_VERSION = "1.27.0"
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

    It lays out the gm-bridge 1.27.0 backend under Mods/Binaries/gm-bridge/, the panel's no-op server half under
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

gm-bridge {BACKEND_VERSION} 配套的游戏内窗口（LECE 原生客户端框架 + ImGui Overlay），不依赖浏览器：角色编辑、发物品/珠宝、装备词缀、背包、升华、藏身处、指令参考、测试木桩、增益减益 buff、实时伤害 DPS 悬浮窗、实时伤害设置页，以及实验性「称号」Overlay。

**需 LECE（LocalExile Client Extender）与 gm-bridge {BACKEND_VERSION} 服务端模组（127.0.0.1:6125）**：面板是 LECE 原生客户端模组，必须先装好 LECE 与后端才能使用。本版为称号 Overlay 声明 `rawAccess: true`（只读读取原生 UI 状态与客户端加载状态钩子，用于在系统界面/全屏页面/加载过场时自动隐藏称号），Waypoint 安装时会请求允许，请选择允许；不改游戏逻辑或存档。

## 本版更新（2.5.0）

- **界面中/英切换**：主窗口顶栏右上角新增「中文 / EN」按钮（「设置」页同步显示），整个面板的标题、页签、说明、按钮、标签、下拉项与提示在 EN 下显示英文（`PanelText.cs` 1400+ 条翻译词典 + `LocalizedOverlayDraw.cs` 绘制代理，保留 ImGui 控件 ID；服务端返回的物品名、词缀、角色名等游戏数据保持原文）；选择存 `panel-settings.json` 的 `lang`（`"zh"` 默认 / `"en"`）。
- **称号支持 PNG / JPG / JPEG**：除 GIF 动画外，`gif/` 文件夹里的 `.png/.jpg/.jpeg` 静态图片也可作为称号（上限 1024×1024 / 32 MB；PNG 由 `RasterImageDecoder.cs` 纯 C# 解码，JPEG 经系统 GDI+ 解码），共用自动去底色、可见内容约束框、透明度与位置设置。
- **称号贴合人物头顶血量条**：称号底边按角色 Render 身高（`GetEntityExtra().BoundsZ × 2`，约 191.5 世界单位）实时投影，标准位在血量条上沿上方 13 px（`titleBarStandardPx = 23` = 血条半高 10 + 标准间距 13），滚轮缩放与缩放模组（zoom）下自动保持；「竖直微调 Y」「水平偏移 X」为相对血条的像素微调，也可关闭「贴合人物血量条」退回固定屏幕像素偏移；旧 `titleZoomFollow` / `titleOffsetYPx` 设置自动迁移。
- **称号存放路径**：`gif/` 存放路径单独一行完整显示并带「复制路径」按钮，不再被长说明截断。
- 保留 2.4.0 的「称号(测试)」页（文字/GIF 称号、分别开关、统一透明度、GIF 去底色、可见内容约束框、内置 5 张 GIF 首次启动释放到 `Client/Mods/gm-bridge-panel/gif/`，系统界面/全屏页面/加载过场自动隐藏，NPC 对话隐藏仍为实验性）、2.3.1 的 DPS 悬浮窗与「实时伤害设置」页、增益减益 buff 页（清洗 1001 条、批量赋予、换图自动恢复、单条解除、拼音首字母搜索分页）。
- 后端需 gm-bridge {BACKEND_VERSION}：修复物品发送里的裂界守卫/征服者「占领的地图」（转为真实 16 阶地图 + 守卫隐式词缀），网页界面全英文化；木桩生命值约 100,001 倍基础生命。

## 安装（两种方式任选）

1. **Waypoint（推荐）**：在 Waypoint 的 Mods → Browse 右上角添加仓库 `https://github.com/tutu-5456/LocalExile-GM-Bridge`，安装「GM 桥 · 游戏内面板」；Waypoint 会提示一并安装它所依赖的「GM 外置修改器桥」(gm-bridge {BACKEND_VERSION})。需要本机已装好 LECE；安装时若询问是否允许 rawAccess（称号 Overlay 需要），请选择允许。
2. **手动一次包**：下载 `gm-bridge-panel-{version}-manual.zip`，解压到 LocalExile 检出根目录（内含 `Mods/Binaries/gm-bridge/`（{BACKEND_VERSION} 后端）、`Mods/Binaries/gm-bridge-panel/`、`Client/Mods/gm-bridge-panel/`），然后按平时方式启动游戏。

进入游戏后按 **F8**（默认，可在面板「设置」页改键）或 **Insert** 显示/隐藏窗口；首次使用会从系统字体（等线/黑体/微软雅黑）加载中文字体。设置页可调界面透明度（25%–100%）、字体大小（60%–160%）、界面语言（中文 / EN）与服务端端口（默认 6125）。

## 说明

- `gm-bridge-panel-{version}.zip` 是 Waypoint 双半模组发布包（服务端小桩 + 客户端 DLL，DLL 内置 5 张 GIF 称号），`gm-bridge-panel-{version}-manual.zip` 是一次解压包（内含 gm-bridge {BACKEND_VERSION} 后端）。
- 配套版本：LocalExile 0.7.3-beta 至 0.9.1-beta，客户端 3.29.3c / 3.29.3d，LECE SDK >=1.5.0 <2.0.0（构建使用 1.8.1）。

---

**English**: GM Bridge Panel {version} is the in-game ImGui GM panel (a LECE native client mod) for LocalExile 0.9.1-beta (clients 3.29.3c/d, LECE 1.8.1). **It requires LECE and the gm-bridge {BACKEND_VERSION} backend (127.0.0.1:6125)**, and declares `rawAccess: true` for the experimental title overlay (read-only native UI probes plus shared loading-state hooks; allow it when Waypoint asks). New in 2.5.0: a 中文 / EN switch in the panel header translates the whole panel UI to English; the title overlay accepts PNG / JPG / JPEG still images and snaps its bottom edge above the character's overhead life bar (projected live from the Render height, standard position 13 px above the bar top, stable under wheel zoom and zoom mods); the gif folder path is shown in full with a Copy button. It carries over the 2.4.0 title page (text and animated GIF titles, five bundled GIFs extracted to `Client/Mods/gm-bridge-panel/gif/` on first run, automatic flat-background removal, visible-content size normalization, hiding over system panels / full-screen pages / hidden HUD / loading screens; NPC dialogue hiding is still experimental) and the DPS overlay/settings and curated buff pages. Backend {BACKEND_VERSION} fixes sending the Elder Guardian / Conqueror occupied maps (real tier-16 maps with guardian implicits) and translates the web UI to English. Install with Waypoint from `https://github.com/tutu-5456/LocalExile-GM-Bridge`, or extract `gm-bridge-panel-{version}-manual.zip` at the LocalExile checkout root. Press F8 (or Insert) in game to toggle the panel.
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
                        help="also write the manual all-in-one zip using this gm-bridge 1.27.0 release zip")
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
