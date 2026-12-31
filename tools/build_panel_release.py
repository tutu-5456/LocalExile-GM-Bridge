#!/usr/bin/env python3
"""Build and package the gm-bridge-panel 2.17.0 release.

Waypoint installs a mod from the release ``<id>-v<version>`` whose asset is ``<id>-<version>.zip``; for a dual-side
mod (LECE ``nativeClient`` in mod.json) that zip holds the server half (mod.json, gm-bridge-panel.dll) and the client
half (mod.json, gm-bridge-panel.Client.dll) at its root. Waypoint splits them into ``Mods/Binaries/gm-bridge-panel/``
and ``Client/Mods/gm-bridge-panel/`` itself.

  # build both halves and package (what .github/workflows/panel-release.yml runs)
  python tools/build_panel_release.py --build --checkout ../LocalExile --sdk-feed client-sdk

  # optionally also write a manual bundle: unzip at the LocalExile checkout root, with the gm-bridge 1.39.0 backend
  python tools/build_panel_release.py --build --checkout ../LocalExile --sdk-feed client-sdk \
      --backend-zip out/gm-bridge-1.39.0.zip

The server half is a no-op IMod (Server/GmBridgePanelHost.cs): it only gives the client panel a proper dual-side
package. The panel's backend is the gm-bridge 1.39.0 server mod (its /api/* routes, including /api/dps, /api/buffs, /api/buff_apply and /api/buff_clear), which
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
BACKEND_VERSION = "1.39.0"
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

    It lays out the gm-bridge 1.39.0 backend under Mods/Binaries/gm-bridge/, the panel's no-op server half under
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

gm-bridge {BACKEND_VERSION} 配套的游戏内窗口（LECE 原生客户端框架 + ImGui Overlay），不依赖浏览器：角色编辑、发物品/珠宝、装备词缀、背包、升华、藏身处、指令参考、测试木桩、增益减益 buff、实时伤害 DPS 悬浮窗、实时伤害设置页、自走施法、角色称号 Overlay，以及「娱乐挑战（测试）· 命运之塔」页。

**需 LECE（LocalExile Client Extender）与 gm-bridge {BACKEND_VERSION} 服务端模组（127.0.0.1:6125）**：面板是 LECE 原生客户端模组，必须先装好 LECE 与后端才能使用。本版为称号 Overlay 声明 `rawAccess: true`（只读读取原生 UI 状态与客户端加载状态钩子，用于在系统界面/全屏页面/NPC 对话/加载过场时自动隐藏称号），Waypoint 安装时会请求允许，请选择允许；不改游戏逻辑或存档。

## 本版更新（{version}）

- **装备编辑 · 外观颜色**：装备编辑页在「插槽」下方新增「外观颜色」下拉（不占整行），可选「无（不设置）」「默认闪箔」以及 12 种闪箔样式颜色——6 种天界色（Celestial Quartz 天界石英 / Celestial Ruby 天界红宝石 / Celestial Emerald 天界翡翠 / Celestial Aureate 天界金黄 / Celestial Pearl 天界珍珠 / Celestial Amethyst 天界紫水晶）与 6 种经典色（Amethyst 紫水晶色 / Verdant 翠绿色 / Ruby 红宝石色 / Cobalt 钴蓝色 / Sunset 日落色 / Aureate 金黄色）；读取装备时回显 `spec.relicStyle`（0 默认闪箔、1–12 颜色，对应客户端 `RelicItemEffectVariations` 行号），发送/复制时随 `spec.relicStyle` 传给 `/api/equip_set` 写入装备 `RelicStyle`，网页版同步。
- **网页物品编辑**：删除「花园和野兽词缀」复选框旁冗余的「选择花园/野兽」下拉，添加花园/野兽工艺词缀时改为按词缀选择器当前筛选的「花园 / 野兽」判定类别（复选框仍需勾选）。
- **词典更新**：中/英翻译词典增至 2066 条。
- **配套后端 gm-bridge {BACKEND_VERSION}**：新增 `spec.relicStyle` 读写（`/api/equip_set` 写入装备 `RelicStyle`、`/api/equipment` 回显）；移除网页花园/野兽下拉。
- **版本适配**：适配最新版 LocalExile **0.10.0-beta**（客户端 3.29.3c / 3.29.3d，LECE 1.9.0 / SDK 1.9.0），`serverHalf.minVersion` 提至 {version}。
- **保留 2.17.0 能力**：称号文字上限 200 字与「粘贴」按钮、文字/图片独立 X/Y 像素偏移（`titleTextOffsetXPx/YPx`、`titleImageOffsetXPx/YPx`）；保留 2.15.3 / 2.15.x 的 LECE 1.9.0 构建、娱乐挑战「删除命运仓库页」、背包「个人仓库页管理」等能力。
- **娱乐挑战（测试）· 命运之塔页**（页签名称带「（测试）」标记）：10 层挑战，场地为小型 Boss 房间「苦难之塔 / The Tower of Ordeals」，进入后持续清除场地自带原生怪物/Boss/NPC；每层 5 波，每波 49 只普通/魔法/稀有怪 + 1 只随机对应地图等阶 Boss（共 250 只），清完一波 5 秒后下一波、未清完 30 秒后也自动出下一波；Boss 池：1–5 层 T1–T6、6 层 T7–T10、7–8 层 T11–T14、9 层 T15–T16、10 层 Pinnacle Boss 名录，6 层起带随机增益；1–9 层 Boss 生命随层数额外 +40%–130%；6–10 层 Boss 存活期间每 10 秒增援 10 只带随机增益的小兵并计入清场；每层按层数提升难度（怪物生命/伤害提高，普通怪概率带随机增益）。
- **页面功能**：开始/中止并结算、同层继续 / 全新挑战（重置为全新第 1 层）/ 撤退结算、生成下一层传送门，实时显示层数/波次/Boss 数量/已生成/待生成/存活怪物/增援/击杀/用时/评分/难度/大仓库统计/缓存清理；全部奖励物品列表（1–6 层每层随机 1 种通货 ×20 + 1 件额外随机稀有装备，7–9 层 2 件选 1，第 10 层 3 件选 2），可手动点击领取入「命运之塔大仓库2」（仓位不足退回背包）；标红「一键清空大仓库」按钮同时清空「命运之塔大仓库」与「命运之塔大仓库2」；奖励领取层数兼容 JSON 数字与字符串。
- **场地规则接入**：全部清空才生成传送门且两门间距加大；进入后入口门自动关闭、场地内禁止传送门卷轴与传送门技能；原地不动保持无敌、移动即取消；场地内不再掉落普通/魔法物品（通货除外），稀有/传奇自动鉴定；掉落通货与全部奖励入「命运之塔大仓库2」、稀有/传奇装备入「命运之塔大仓库」；聊天只提示「第 X 层 · 第 Y/Z 波」与无敌，开始挑战仅提示「挑战开始，请进入传送门」，面板/网页不再显示长篇规则说明。
- 保留 2.6.1 的模板样式称号（测试阶段默认关闭，总开关 `titleTplEnable`）、称号快速隐藏（商城/异界图鉴/君锋镇/系统面板/NPC 对话/加载约 0.3 秒内隐藏与恢复）、称号 GIF 改存数据目录并可自动迁移、GIF 后台解码去底与文字布局缓存、装备内置编辑开关、说明自动换行与中英切换；保留 2.6.0 的自走施法页、技能栏面板、4096×4096 称号大图与 GIF 列表连续切换；保留 2.5.0 的 PNG/JPG/JPEG 称号、贴合血量条与整面板中文/EN 切换；保留 2.4.0 的 GIF 称号、去底色、统一大小与自动隐藏。
- 后端需 gm-bridge {BACKEND_VERSION}：新增 `/api/catalog/extras`，`/api/catalog/mods` 的 `abyssSocketMax`/`abyssSocket`/`abyssMax` 与 `GET /api/catalog/unique_mods`、`/api/catalog/inspect` 的 `aura`/`auras`，`/api/jewel_send` 的 `corrupted`/`watcherManual`；娱乐挑战接口 `/api/challenge/status` 与 `POST /api/challenge` 等其余接口不变。

## 安装（两种方式任选）

1. **Waypoint（推荐）**：在 Waypoint 的 Mods → Browse 右上角添加仓库 `https://github.com/tutu-5456/LocalExile-GM-Bridge`，安装「GM 桥 · 游戏内面板」；Waypoint 会提示一并安装它所依赖的「GM 外置修改器桥」(gm-bridge {BACKEND_VERSION})。需要本机已装好 LECE；安装时若询问是否允许 rawAccess（称号 Overlay 需要），请选择允许。
2. **手动一次包**：下载 `gm-bridge-panel-{version}-manual.zip`，解压到 LocalExile 检出根目录（内含 `Mods/Binaries/gm-bridge/`（{BACKEND_VERSION} 后端）、`Mods/Binaries/gm-bridge-panel/`、`Client/Mods/gm-bridge-panel/`），然后按平时方式启动游戏。

进入游戏后按 **F8**（默认，可在面板「设置」页改键）或 **Insert** 显示/隐藏窗口；首次使用会从系统字体（等线/黑体/微软雅黑）加载中文字体。设置页可调界面透明度（25%–100%）、字体大小（60%–160%）、界面语言（中文 / EN）与服务端端口（默认 6125）。

## 说明

- `gm-bridge-panel-{version}.zip` 是 Waypoint 双半模组发布包（服务端小桩 + 客户端 DLL，DLL 内置 7 张 GIF），`gm-bridge-panel-{version}-manual.zip` 是一次解压包（内含 gm-bridge {BACKEND_VERSION} 后端）。
- 配套版本：LocalExile 0.7.3-beta 至 0.10.0-beta，客户端 3.29.3c / 3.29.3d，LECE SDK >=1.5.0 <2.0.0（构建使用 1.9.0）。

---

**English**: GM Bridge Panel {version} is the in-game ImGui GM panel (a LECE native client mod) for LocalExile 0.10.0-beta (clients 3.29.3c/d, LECE 1.9.0). **It requires LECE and the gm-bridge {BACKEND_VERSION} backend (127.0.0.1:6125)**, and declares `rawAccess: true` for the experimental title overlay (read-only native UI probes plus shared loading-state hooks; allow it when Waypoint asks). New in {version}: an "Appearance colour" (foil style) dropdown in the equipment editor (None / Default foil plus 12 foil colours — Celestial Quartz, Celestial Ruby, Celestial Emerald, Celestial Aureate, Celestial Pearl, Celestial Amethyst, Amethyst, Verdant, Ruby, Cobalt, Sunset, Aureate — stored in `spec.relicStyle` as RelicItemEffectVariations rows 0-12, read back from `/api/equipment` and saved via `/api/equip_set`); the redundant "select Harvest/Beast" dropdown on the web item editor is removed (the craft category now follows the affix picker's current Harvest/Beast filter); the Chinese/English dictionary grows to 2066 entries; and compatibility with LocalExile 0.10.0-beta and the gm-bridge {BACKEND_VERSION} backend (`spec.relicStyle`). It includes the "Fun Challenge (Test) - Fortune Tower" page (10 floors in the small boss room The Tower of Ordeals; 5 waves per floor, each wave 49 normal/magic/rare monsters plus 1 random map-tier boss, 5 seconds after a cleared wave or 30 seconds timeout for the next wave; boss pools T1-T6 / T7-T10 / T11-T14 / T15-T16 / Pinnacle bosses with random buffs from floor 6, +40%-130% extra boss life on floors 1-9, 10 minions every 10 seconds while a floor 6-10 boss lives; floor scaling, entry portal, portal-scroll/skill blocking, move-to-cancel invulnerability; floors 1-6 give 1 random currency x20 plus 1 extra item-level-86 6-affix rare item, floors 7-9 offer 2 affixed items to pick 1, floor 10 offers 3 to pick 2, all claimed manually into "Fortune Tower Big Stash 2"; red "Clear big stashes" button, "Delete Fortune stash tab" button, Necropolis status; reward floor parsing accepts both JSON numbers and strings), scattered monster spawns with collision clearance and staggered batches, a rare drop cap of 12 per floor, the floor-10 Pinnacle boss hidden-life fix, and Necropolis coffins stored in the Coffin Locker when that mod is installed. It also keeps personal stash-tab management in the bag page (add typed tabs / delete any visible tab), template title X/Y offset sliders and hardened title native probes (`TryRead`), 2.6.1's template-style titles in a test-phase section that is off by default (two bundled animated GIF backgrounds, editable single-line art text, 12 system fonts, 10-33px size, 7 text effects, per-size character limits), the fast title hiding over system panels, shop, atlas, Kingsmarch town overview, NPC dialogue and loading screens (about 0.3 s), title GIFs in the data directory with automatic migration, background GIF decoding and cached text layout, the default-off built-in equipment editor switch, wrapped long notes and the 中文 / EN switch; it carries over 2.6.0's auto-cast page, 4096x4096 titles, staying-open GIF list and whole-panel 中文 / EN switch, 2.5.0's PNG/JPG/JPEG titles, life-bar-snapped anchoring and 2.4.0's animated GIF titles, background removal, size normalization and auto-hiding. Install with Waypoint from `https://github.com/tutu-5456/LocalExile-GM-Bridge`, or extract `gm-bridge-panel-{version}-manual.zip` at the LocalExile checkout root. Press F8 (or Insert) in game to toggle the panel; F9 toggles auto-cast.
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
                        help="also write the manual all-in-one zip using this gm-bridge 1.39.0 release zip")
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
