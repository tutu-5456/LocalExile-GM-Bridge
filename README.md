# LocalExile-GM-Bridge

LocalExile 的 GM 工具，同一个仓库里有两个模组（互相独立，可只装其一）：

- **gm-bridge（1.23.3，保持原样不再改动）**：服务端起在本机回环 `127.0.0.1:6125` 上的 JSON 接口，外加一个单文件
  网页界面，用来改角色属性、编辑装备词缀、发物品、清背包与藏身处，每次写存档前自动快照。
- **gm-bridge-panel（2.0.0，新增游戏内面板）**：基于 LECE（LocalExile Client Extender）的原生客户端 ImGui 窗口，
  不依赖浏览器，在游戏里直接完成角色编辑、发物品/珠宝、装备词缀编辑、背包管理、升华/藏身处、指令、测试木桩等操作；
  后端仍调用本机 gm-bridge 1.23.3 的 `/api/*` 接口，依赖 gm-bridge 模组已安装并启用。

- 仓库地址：`https://github.com/tutu-5456/LocalExile-GM-Bridge`
- 版本：`gm-bridge` 1.23.3（服务端 + 网页） / `gm-bridge-panel` 2.0.0（游戏内面板）
- 适配：LocalExile `0.7.3-beta` / `0.8.0-beta`，客户端 3.29.3c / 3.29.3d，LECE SDK `>=1.5.0 <2.0.0`
- 作者：圖圖

## 游戏内面板（gm-bridge-panel 2.0.0）

进入游戏后按 **F8**（默认）或 **Insert** 显示/隐藏窗口；面板「设置」页可改快捷键、界面透明度（25%–100%）和
服务端端口（默认 6125）。首次运行会从系统字体加载中文（等线 / 黑体 / NotoSansSC / 微软雅黑）。

页签：角色（等级/金币/重置点/天赋点/异界点/重置角色/18 项属性加成/存档快照）、发物品（分类搜索、右侧属性说明、
药剂等阶、按最好的发）、珠宝（普通/星团与传奇切换、手动词缀、星团主题/天赋数/孔数/瓦尔、永恒基石与种子）、
装备编辑（词缀启停/改值/移除/添加、状态与势力、复制到背包）、背包管理、升华、藏身处、指令（内嵌 147 条 Gateway
指令参考）、测试木桩（召唤/取消/清空与伤害统计）。完整页签与接口对照见 [`mods/gm-bridge-panel/README.md`](mods/gm-bridge-panel/README.md)。

## 安装

### 一、用 Waypoint（推荐）

Waypoint 的 **Mods → Browse** 除了官方仓库，也能读任意同布局仓库的 `mods.json`，按 URL 添加即可：

1. 打开 Waypoint → **Mods** → **Browse**；
2. 点右上角 **⋮** → 添加仓库（add repository by URL），填
   `https://github.com/tutu-5456/LocalExile-GM-Bridge`；
3. 会出现一次信任警告——这是自己加的源都会有的提示，确认即可；
4. 列表里出现 **GM 外置修改器桥**（1.23.3）与 **GM 桥 · 游戏内面板**（2.0.0）：
   - 装游戏内面板：点 **GM 桥 · 游戏内面板** 的 **Install**。面板依赖 gm-bridge，Waypoint（开启高级模组界面时）会
     提示一并安装 **GM 外置修改器桥**；也可以先装 **GM 外置修改器桥** 再装面板。
   - 只用网页版：点 **GM 外置修改器桥** 的 **Install** 即可。
   - 之后有新版本会显示 **Update**。

有已发布稳定版（非草稿、非预发布）时，Waypoint 会直接下载对应 Release 资产 `<id>-<version>.zip`
（`gm-bridge-1.23.3.zip` / `gm-bridge-panel-2.0.0.zip`）；没有 Release 的模组才会拉仓库源码并要求本地构建。
仓库本身仍是同布局源码：`mods/<id>/` + `mods.json`。Waypoint 不接受超过 2000 个文件的模组，所以**仓库里不放散图**：
物品图标是单个 `mods/gm-bridge/icons/icons.pak`（内容即 zip，改后缀是因为包里禁止出现 `.zip`；键表 `icons/map.json`）。
游戏内面板是双半模组：Waypoint 把服务端小桩装到 `Mods/Binaries/gm-bridge-panel/`，把 LECE 客户端 DLL 装到
`Client/Mods/gm-bridge-panel/`；本机需要已安装 LECE。

> 注意：本仓库是**自建源**，不进入官方 `LocalExile/LocalExile-Mods` 的默认 Browse 列表，需要按上面的步骤添加 URL。

### 二、手动装

- **只装 1.x 网页版**：从 Releases 下载 `gm-bridge-<version>.zip`，把**里面的文件**（`mod.json` 在这一层，外面没有
  套文件夹）解压到 `<LocalExile 检出>/Mods/Binaries/gm-bridge/`。
- **一次装齐游戏内面板（推荐手动方式）**：下载 `gm-bridge-panel-2.0.0-manual.zip`，直接解压到 `<LocalExile 检出>` 根目录。
  包里已按目录放好：`Mods/Binaries/gm-bridge/`（1.23.3 后端）、`Mods/Binaries/gm-bridge-panel/`（面板服务端小桩）、
  `Client/Mods/gm-bridge-panel/`（LECE 客户端面板 DLL）。需要本机已装好 LECE。
- **单独更新面板**：下载 `gm-bridge-panel-2.0.0.zip`，把 `gm-bridge-panel.Client.dll` 与 `mod.json` 放进
  `Client/Mods/gm-bridge-panel/`，把 `gm-bridge-panel.dll` 与 `mod.json` 放进 `Mods/Binaries/gm-bridge-panel/`。

网关会自动热载服务端模组（面板客户端 DLL 在下次启动游戏时由 LECE 加载）；改过端口等设置后 `/mod_reload gm-bridge`。

### 三、从源码构建

在仓库根目录：

```bash
# 需要一个 LocalExile 源码检出；默认取本仓库旁边的 ../LocalExile
python tools/build_release.py --build --checkout ../LocalExile

# 游戏内面板（LECE SDK 包从 LocalExile/ClientExtender 的 1.7.2 release 取 .nupkg 放到一个目录）
python tools/build_panel_release.py --build --checkout ../LocalExile \
  --sdk-feed <含 LocalExile.Client.Sdk.1.7.2.nupkg 的目录> --backend-zip out/gm-bridge-1.23.3.zip
```

构建会把服务端模组写进那个检出的 `Mods/Binaries/<id>/`（运行中的网关随即热载），发布包生成在 `out/`。

## 使用

### 网页界面（gm-bridge 1.23.3）

装好后在浏览器打开 `http://127.0.0.1:6125/`（端口可在设置里改）。界面右上角有 **中文 / EN** 开关（选中的语言记在
`localStorage`）。切到 EN 时，界面文案、物品与词缀名、词缀说明、物品说明与风味文本都会换成客户端自己的英文原文；
游戏数据那几行仍会在下面用灰色小字保留中文原名，方便对着游戏里的汉化找东西。切语言会重新加载一次页面。
没有汉化补丁（`i18n/` 目录）时两种语言显示的都是英文原文。

### 游戏内面板（gm-bridge-panel 2.0.0）

- 进入游戏后按 **F8**（默认快捷键，可在面板「设置」页点「修改快捷键」后按下新键，宿主保存到
  `Client/Mods/keybinds.json`）或 LECE 的 **Insert** 显示/隐藏。
- 需要 `gm-bridge` 1.x 服务端模组正在运行（默认 `127.0.0.1:6125`）；面板「设置」页可改端口并重连。
- 「设置」页的界面透明度（25%–100%）、端口保存在 `<ModDataDirectory>/panel-settings.json`。
- 其余说明与限制（尚未迁移的网页版功能等）见 [`mods/gm-bridge-panel/README.md`](mods/gm-bridge-panel/README.md)。

### 服务端设置

设置项（`settings.json`，Waypoint 的模组设置里也能改）：

| 键 | 默认 | 作用 |
|---|---|---|
| `port` | `6125` | 只在本机回环 `127.0.0.1` 上监听 |
| `allowEdits` | `true` | 关掉后接口只读，所有修改请求都被拒 |
| `snapshot` | `true` | 写存档前先把 `characters.db`/`auth.db` 在线备份到 `data/gm-backups/` |
| `snapshotMinutes` | `10` | 一份快照在该窗口内复用，`0` = 每次写入都单独快照 |
| `snapshotKeep` | `10` | `data/gm-backups/` 最多保留份数 |

网页界面支持白天/夜间与中/英切换，选择记在浏览器里；游戏数据（物品名、词缀、风味文本、装饰名）按客户端原文显示，不翻译。

## 发布新版本

每个模组各自发布，`mod.json` 与 `mods.json` 里的 `version` 必须一起改（打包脚本会检查，不一致直接报错）。

**gm-bridge（服务端 + 网页）**：

```bash
# 1. 改 mods/gm-bridge/mod.json 和 mods.json 的 version
# 2. 打包
python tools/build_release.py --source <LocalExile 检出>/Mods/Binaries/gm-bridge
# 3. 打 tag 并发 release（资产名必须是 gm-bridge-<version>.zip）
git add -A && git commit -m "feat(gm-bridge): ..." && git push
git tag gm-bridge-v1.13.6 && git push origin gm-bridge-v1.13.6
```

`.github/workflows/release.yml` 会在推 `gm-bridge-v*` tag 时克隆 LocalExile、构建并建一个**草稿** release
（已实跑通过），草稿要人工填 notes 后 Publish，Waypoint 才拉得到资产。

**gm-bridge-panel（游戏内面板）**：

```bash
# 1. 改 mods/gm-bridge-panel/mod.json 和 mods.json 里 gm-bridge-panel 的 version
# 2. 打 tag 并推送；工作流会自动构建并直接发布（非草稿）
git add -A && git commit -m "feat(gm-bridge-panel): ..." && git push
git tag gm-bridge-panel-v2.0.1 && git push origin gm-bridge-panel-v2.0.1
```

`.github/workflows/panel-release.yml` 会克隆 LocalExile、下载并校验 LECE SDK 1.7.2 的 `.nupkg`、构建服务端小桩与
客户端 DLL，发布 `gm-bridge-panel-<version>.zip`（Waypoint 双半包）与 `gm-bridge-panel-<version>-manual.zip`
（含 gm-bridge 1.23.3 后端的一次解压包）。

## 目录

```
mods.json                      仓库索引，Waypoint 的 Browse 读它（列出 gm-bridge 1.23.3 与 gm-bridge-panel 2.0.0）
mods/Directory.Build.props     模组项目的构建属性（LocalExileRoot / 输出到 Mods/Binaries）
mods/gm-bridge/                1.x 服务端模组（1.23.3，原样不动）
  mod.json  settings.json  README.md  icon.png
  *.cs                         服务端源码（共享层）
  gm-bridge.html               单文件网页界面
  Server/gm-bridge.csproj      服务端项目
  i18n/                        汉化数据（物品名/词缀/风味/说明）
  icons/                       物品图标，256 色调色板压缩（75.2 MB → 20.3 MB）
mods/gm-bridge-panel/          2.0.0 游戏内面板（双半模组）
  mod.json                     2.0.0 清单（depends: Game, gm-bridge；nativeClient + LECE SDK 范围）
  README.md                    面板功能/接口对照/未迁移项
  Server/gm-bridge-panel.csproj + GmBridgePanelHost.cs   服务端小桩（空 IMod，仅为满足双半包）
  Client/GmBridgePanel.Client.csproj + *.cs               LECE ImGui 面板源码
tools/build_release.py         打 gm-bridge 扁平发布包 + sha256
tools/build_panel_release.py   构建面板双半 + 打 gm-bridge-panel 发布包/手动一次包 + 说明
```

图标是原始 PNG 降到 256 色（保留 alpha）的结果，实测画质在列表尺寸下看不出差别；想要原始画质，用检出里的
`Mods/Source/gm-bridge/icons/` 整目录覆盖后重新打包即可（仓库会到 ~80 MB）。

## 为什么不投官方仓库

`LocalExile/LocalExile-Mods` 的 `AGENTS.md` 明文禁止 mod 起本地 HTTP/TCP 监听或托管浏览器界面
（"No embedded web servers or listening sockets"），并且明确「独立的编辑器与网页 UI 属于 Waypoint，不属于 mod」；
发物品这类脚本也被 `gm-commands` / Waypoint 的 Item Crafter 覆盖。这套东西的设计前提就是外置网页桥 + 本地面板，
所以按本仓库自建源分发、不提交官方。也正因如此，不建议给仓库加 `localexile-mod` topic 去进社区目录自动发现
（可能被规则检查拒绝）；让使用者按上面的步骤在 Waypoint 里添加本仓库 URL 即可。

## English

Two mods live in this repository for [LocalExile](https://github.com/LocalExile/LocalExile) `0.7.3-beta` / `0.8.0-beta`
(clients 3.29.3c / 3.29.3d):

- **gm-bridge 1.23.3** (unchanged): a loopback JSON API (`127.0.0.1:6125`) plus a single-file web UI for character
  stats, item affixes, spawning items, clearing the inventory/hideout, and ascendancy points, with an automatic save
  snapshot before every write.
- **gm-bridge-panel 2.0.0**: an in-game ImGui panel built on LECE (LocalExile Client Extender) that replaces the
  browser for the same GM actions. It depends on the unchanged gm-bridge 1.23.3 backend and uses its `/api/*` routes.
  Toggle it with **F8** (or Insert) in game.

Install with Waypoint: add `https://github.com/tutu-5456/LocalExile-GM-Bridge` as a source in **Mods → Browse → ⋮ →
add repository by URL**, then install **GM 桥 · 游戏内面板** (Waypoint offers its required **GM 外置修改器桥**
dependency too) or just **GM 外置修改器桥** for the web UI. Releases: `gm-bridge-v1.23.3` /
`gm-bridge-1.23.3.zip` and `gm-bridge-panel-v2.0.0` / `gm-bridge-panel-2.0.0.zip` (Waypoint dual-side package) or
`gm-bridge-panel-2.0.0-manual.zip` (extract at the LocalExile checkout root; includes the 1.23.3 backend). The panel
needs LECE installed on the client. It is not submitted to the official `LocalExile-Mods` repository: that repository
forbids mods hosting local listening sockets or browser UIs, which is what the gm-bridge backend is.

## 免责

只在本机使用；接口不对局域网开放。改存档前请自行备份，脚本已尽量自动快照但不保证。
