# LocalExile-GM-Bridge

LocalExile 的 GM 工具，同一个仓库里有两个模组（互相独立，可只装其一）：

- **gm-bridge（1.26.0）**：服务端起在本机回环 `127.0.0.1:6125` 上的 JSON 接口，外加一个单文件网页界面，用来改角色属性、编辑装备词缀、发物品、清背包与藏身处，每次写存档前自动快照；1.24.0 新增独立的实时 DPS 统计接口 `/api/dps`；1.26.0 新增「增益减益 buff」页签与接口（`/api/buffs`、`/api/buff_apply`、`/api/buff_clear`）；**1.26.0** 将 buff 名称与说明按客户端汉化补丁显示中文，已由 GM 赋予的条目原位变为「解除」按钮可单独解除，两栏列表分页（上一页/下一页），全部搜索支持中文拼音首拼（如 `md`=磨刀石、`mg`=猛攻）。
- **gm-bridge-panel（2.3.0，游戏内面板）**：基于 LECE（LocalExile Client Extender）的原生客户端 ImGui 窗口，不依赖浏览器，在游戏里直接完成角色编辑、发物品/珠宝、装备词缀编辑、背包管理、升华/藏身处、指令、测试木桩、增益减益 buff 等操作；顶栏保留可拖动的实时 DPS 悬浮窗开关（与测试木桩分开计数）。2.3.0 把左侧「伤害 DPS」页改为「增益减益 buff」页，设置新增字体大小滑块（60%–160%）并修复 4K/高 DPI 字体过大、显示不全；2.3.0 进一步汉化 buff 名称与说明、已赋予行原位变「解除」单条解除、两栏底部分页（每页 50 条，上一页/下一页）、所有搜索支持拼音首字母（无需输入法），并保留各搜索框旁的「粘贴」按钮。后端调用本机 gm-bridge 1.26.0 的 `/api/*` 接口，需同时安装并启用 gm-bridge。

- 仓库地址：`https://github.com/tutu-5456/LocalExile-GM-Bridge`
- 版本：`gm-bridge` 1.26.0（服务端 + 网页） / `gm-bridge-panel` 2.3.0（游戏内面板）
- 适配：LocalExile `0.9.1-beta`（`compatibleClientVersions` 兼容 `0.7.3-beta` 至 `0.9.1-beta`），客户端 3.29.3c / 3.29.3d，LECE 1.8.1（SDK `>=1.5.0 <2.0.0`，构建使用 SDK 1.8.1）
- 作者：圖圖（面板清单为英文作者名 `Tutu`，见下方说明）

## 游戏内面板（gm-bridge-panel 2.3.0）

进入游戏后按 **F8**（默认）或 **Insert** 显示/隐藏主面板；面板「设置」页可改快捷键、界面透明度（25%–100%）和
服务端端口（默认 6125）。首次运行会从系统字体加载中文（等线 / 黑体 / NotoSansSC / 微软雅黑）。

页签：角色（等级/金币/重置点/天赋点/异界点/重置角色/18 项属性加成/存档快照）、发物品（分类搜索、右侧属性说明、
药剂等阶、按最好的发）、珠宝（普通/星团与传奇切换、手动词缀、星团主题/天赋数/孔数/瓦尔、永恒基石与种子）、
装备编辑（词缀启停/改值/移除/添加、状态与势力、复制到背包）、背包管理、升华、藏身处、指令（内嵌 147 条 Gateway
指令参考）、测试木桩（召唤/取消/清空与伤害统计）、**增益减益 buff**（左增益/右减益两栏、独立搜索（中文/首拼）、分页（上一页/下一页）、点击赋予、已赋予行原位「解除」、清除 GM 增益/减益、已赋予标记）。完整页签与接口对照见
[`mods/gm-bridge-panel/README.md`](mods/gm-bridge-panel/README.md)。

**伤害 DPS 悬浮窗**：主面板顶栏右侧的「伤害 DPS 窗：开/关」打开（2.3.0 起左侧导航不再设「伤害 DPS」页，该位置改为「增益减益 buff」页）。悬浮窗是独立
窗口，实时显示 5 秒滑窗 DPS、战斗平均 DPS、总伤害、命中/持续伤害次数、暴击、目标数、最高单次、五系拆分与距清零倒计时；
按住标题栏拖动位置（保存到 `Client/Mods/overlay.ini`），关闭主面板后仍显示，带「重置」「关闭」按钮。它与「测试木桩」
分开计数；**10 秒内没有造成伤害时计数清零、数值消失，下一次造成伤害后从零重新计数**。

**增益减益 buff 页（2.3.0 新增，2.3.0 增强，与网页同规则）**：左「增益 Buff」、右「减益 Buff」两栏，各带搜索框、分页与「清除 GM 增益/减益」按钮；每行显示操作按钮、图标、中文名称、id、`数值生效` 徽章、`已赋予 · GM` / `已赋予 · 游戏` 徽章与中文效果说明（来自客户端汉化补丁）。点「赋予」立即生效；随后该行原位变为「解除」按钮，可单独解除这一条；游戏技能/装备/天赋/升华已赋予的 buff 显示禁用的「已赋予 · 游戏」，不会重复赋予也不受清除影响；两栏底部「上一页 / 下一页」翻页（每页 50 条）。

**4K / 高 DPI 与中文搜索（2.3.0 / 2.3.0）**：宿主已按 DPI 缩放 ImGui，字号改为未缩放像素（`17 × 字体比例`）不再乘 DPI 系数，布局缩放封顶 2.0、窗口初始尺寸按显示器像素钳制，修复高分辨率下字体过大与显示不全；「设置 → 界面外观」新增字体大小滑块（60%–160%，默认 100%）。面板输入框没有输入法组合层：2.3.0 起所有搜索框支持**拼音首字母**（`md`=磨刀石、`mg`=猛攻、`sd`=设定等级），完整中文仍可先在别处 `Ctrl+C` 复制，再点搜索框旁的「粘贴」按钮填入。

> **模组名称用英文**：LECE 的 Mod Configuration Menu 用宿主默认字体（不含中文字形）绘制模组列表，中文会乱码，
> 所以 `mod.json` 的 `name` / `author` / `description` 使用纯英文（`GM Bridge Panel` / `Tutu`），快捷键显示名为
> `GM Bridge Panel: Show/Hide`；面板窗口内仍由自带中文字体正常显示中文。
>
> **依赖说明**：`mod.json` 的 `depends` 只写 `["Game"]`——LECE 客户端加载器只把客户端模组当硬依赖，写
> `gm-bridge` 会报 `MissingDependency` 并拒绝加载面板。Waypoint 安装时「一并安装 gm-bridge」的提示来自仓库索引
> `mods.json` 的 `"depends": ["Game", "gm-bridge"]`，不受影响。

## 安装

### 一、用 Waypoint（推荐）

Waypoint 的 **Mods → Browse** 除了官方仓库，也能读任意同布局仓库的 `mods.json`，按 URL 添加即可：

1. 打开 Waypoint → **Mods** → **Browse**；
2. 点右上角 **⋮** → 添加仓库（add repository by URL），填
   `https://github.com/tutu-5456/LocalExile-GM-Bridge`；
3. 会出现一次信任警告——这是自己加的源都会有的提示，确认即可；
4. 列表里出现 **GM 外置修改器桥**（1.26.0）与 **GM Bridge Panel**（2.3.0）：
   - 装游戏内面板：点 **GM Bridge Panel** 的 **Install**。面板在 `mods.json` 中依赖 gm-bridge，Waypoint（开启高级模组界面时）会
     提示一并安装 **GM 外置修改器桥**；也可以先装 **GM 外置修改器桥** 再装面板。
   - 只用网页版：点 **GM 外置修改器桥** 的 **Install** 即可。
   - 之后有新版本会显示 **Update**。

有已发布稳定版（非草稿、非预发布）时，Waypoint 会直接下载对应 Release 资产 `<id>-<version>.zip`
（`gm-bridge-1.26.0.zip` / `gm-bridge-panel-2.3.0.zip`）；没有 Release 的模组才会拉仓库源码并要求本地构建。
仓库本身仍是同布局源码：`mods/<id>/` + `mods.json`。Waypoint 不接受超过 2000 个文件的模组，所以**仓库里不放散图**：
物品图标是单个 `mods/gm-bridge/icons/icons.pak`（内容即 zip，改后缀是因为包里禁止出现 `.zip`；键表 `icons/map.json`）。
游戏内面板是双半模组：Waypoint 把服务端小桩装到 `Mods/Binaries/gm-bridge-panel/`，把 LECE 客户端 DLL 装到
`Client/Mods/gm-bridge-panel/`；本机需要已安装 LECE。

> 注意：本仓库是**自建源**，不进入官方 `LocalExile/LocalExile-Mods` 的默认 Browse 列表，需要按上面的步骤添加 URL。

### 二、手动装

- **只装网页版**：从 Releases 下载 `gm-bridge-<version>.zip`，把**里面的文件**（`mod.json` 在这一层，外面没有
  套文件夹）解压到 `<LocalExile 检出>/Mods/Binaries/gm-bridge/`。
- **一次装齐游戏内面板（推荐手动方式）**：下载 `gm-bridge-panel-2.3.0-manual.zip`，直接解压到 `<LocalExile 检出>` 根目录。
  包里已按目录放好：`Mods/Binaries/gm-bridge/`（1.26.0 后端）、`Mods/Binaries/gm-bridge-panel/`（面板服务端小桩）、
  `Client/Mods/gm-bridge-panel/`（LECE 客户端面板 DLL）。需要本机已装好 LECE。
- **单独更新面板**：下载 `gm-bridge-panel-2.3.0.zip`，把 `gm-bridge-panel.Client.dll` 与 `mod.json` 放进
  `Client/Mods/gm-bridge-panel/`，把 `gm-bridge-panel.dll` 与 `mod.json` 放进 `Mods/Binaries/gm-bridge-panel/`。

网关会自动热载服务端模组（面板客户端 DLL 在下次启动游戏时由 LECE 加载）；改过端口等设置后 `/mod_reload gm-bridge`。

### 三、从源码构建

在仓库根目录：

```bash
# 需要一个 LocalExile 源码检出；默认取本仓库旁边的 ../LocalExile
python tools/build_release.py --build --checkout ../LocalExile

# 游戏内面板（LECE SDK 包从 LocalExile/ClientExtender 的 1.8.1 release 取 .nupkg 放到一个目录）
python tools/build_panel_release.py --build --checkout ../LocalExile \
  --sdk-feed <含 LocalExile.Client.Sdk.1.8.1.nupkg 的目录> --backend-zip out/gm-bridge-1.26.0.zip
```

构建会把服务端模组写进那个检出的 `Mods/Binaries/<id>/`（运行中的网关随即热载），发布包生成在 `out/`。

## 使用

### 网页界面（gm-bridge 1.26.0）

装好后在浏览器打开 `http://127.0.0.1:6125/`（端口可在设置里改）。界面右上角有 **中文 / EN** 开关（选中的语言记在
`localStorage`）。切到 EN 时，界面文案、物品与词缀名、词缀说明、物品说明与风味文本都会换成客户端自己的英文原文；
游戏数据那几行仍会在下面用灰色小字保留中文原名，方便对着游戏里的汉化找东西。切语言会重新加载一次页面。
没有汉化补丁（`i18n/` 目录）时两种语言显示的都是英文原文。

1.24.0 新增的实时 DPS 接口：`GET /api/dps`（返回 JSON：`dps` 战斗平均、`recentDps` 5 秒滑窗、`total`、`hits`、`dots`、`criticalHits`、`byType`、`elapsedSeconds`、`resetInSeconds` 等；无伤害 10 秒后 `active:false` 并清零），
`POST /api/dps` body `{"action":"reset"}` 清零。它与木桩的 `/api/damage` 分开计数。

1.26.0 的增益/减益 Buff 接口（网页与面板 buff 页使用）：`GET /api/buffs`（返回全部具名可见 buff 的 id、`name` 中文名、`nameEn` 英文名、图标、`effect` 中文说明、`effectEn` 英文说明、`py` 拼音首字母、是否已赋予，可带 `q=`、`side=gain|loss`）、`POST /api/buff_apply {"id":"onslaught","seconds":0}`、`POST /api/buff_clear {"side":"gain|loss|all"}` 或 `{"id":...}`（单条解除）。GM 赋予的 buff 用独立来源，游戏已赋予的不重复赋予，清除只删 GM 赋予的。物品/基底/珠宝/buff 等搜索支持中文与首拼（`q=md` 查磨刀石）。

### 游戏内面板（gm-bridge-panel 2.3.0）

- 进入游戏后按 **F8**（默认快捷键，可在面板「设置」页点「修改快捷键」后按下新键，宿主保存到
  `Client/Mods/keybinds.json`）或 LECE 的 **Insert** 显示/隐藏。
- 需要 `gm-bridge` 1.26.0 服务端模组正在运行（默认 `127.0.0.1:6125`）；面板「设置」页可改端口并重连。
- 「设置」页的界面透明度（25%–100%）、字体大小（60%–160%）、端口与 DPS 悬浮窗开关保存在 `<ModDataDirectory>/panel-settings.json`（`opacityPct`、`fontScalePct`/`fontScale`、`port`、`dpsOverlay`）。
- 中文搜索：2.3.0 起各搜索框直接支持拼音首字母（`md`=磨刀石、`mg`=猛攻）；完整中文仍可用旁侧「粘贴」按钮（面板输入框没有输入法组合层，复制中文关键词后点粘贴即可）。
- 其余说明与限制（尚未迁移的网页版功能等）见 [`mods/gm-bridge-panel/README.md`](mods/gm-bridge-panel/README.md)。

### 增益 / 减益 Buff（gm-bridge 1.26.0 网页 + 面板 2.3.0）

左右两栏（左增益、右减益）列出客户端全部具名可见 buff（1381 条）；名称与说明已按客户端汉化补丁显示中文（中英切换时网页显示英文名/英文说明）。点「赋予」给当前角色挂上该 buff，属性类 buff 立即计入并重算属性池；
已由 GM 赋予的行在原位置变为「解除」按钮，可单条解除；列表显示「数值生效」「已赋予 · 游戏」标记与中文效果说明。两栏各自分页（每页 50 条，上一页/下一页），
各自的「清除 GM 增益/减益」只清除本工具赋予的 buff，游戏技能/装备/天赋/升华赋予的 buff 不受影响；已由游戏赋予的 buff 不会重复赋予。搜索支持名称、id、效果与中文首拼（如 `mg`=猛攻）。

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
# 1. 改 mods/gm-bridge/mod.json、mods.json 的 version，并更新 RELEASE_NOTES-gm-bridge.md
# 2. 打包
python tools/build_release.py --source <LocalExile 检出>/Mods/Binaries/gm-bridge
# 3. 打 tag 并发 release（资产名必须是 gm-bridge-<version>.zip）
git add -A && git commit -m "feat(gm-bridge): ..." && git push
git tag gm-bridge-v1.26.0 && git push origin gm-bridge-v1.26.0
```

`.github/workflows/release.yml` 会在推 `gm-bridge-v*` tag 时克隆 LocalExile、构建并**直接发布** release（说明取自
`RELEASE_NOTES-gm-bridge.md`），Waypoint 随后即可拉取资产。

**gm-bridge-panel（游戏内面板）**：

```bash
# 1. 改 mods/gm-bridge-panel/mod.json 和 mods.json 里 gm-bridge-panel 的 version，以及 tools/build_panel_release.py 的说明
# 2. 打 tag 并推送；工作流会自动构建并直接发布（非草稿）
git add -A && git commit -m "feat(gm-bridge-panel): ..." && git push
git tag gm-bridge-panel-v2.3.0 && git push origin gm-bridge-panel-v2.3.0
```

`.github/workflows/panel-release.yml` 会克隆 LocalExile、下载并校验 LECE SDK 1.8.1 的 `.nupkg`、构建服务端小桩与
客户端 DLL，发布 `gm-bridge-panel-<version>.zip`（Waypoint 双半包）与 `gm-bridge-panel-<version>-manual.zip`
（含 gm-bridge 1.26.0 后端的一次解压包）。发布面板前需先发布对应的 `gm-bridge-v<backend>` release（手动一次包要下载它）。

## 目录

```
mods.json                      仓库索引，Waypoint 的 Browse 读它（列出 gm-bridge 1.26.0 与 gm-bridge-panel 2.3.0）
RELEASE_NOTES-gm-bridge.md     gm-bridge release 的发布说明（release.yml 用它做 --notes-file）
mods/Directory.Build.props     模组项目的构建属性（LocalExileRoot / 输出到 Mods/Binaries）
mods/gm-bridge/                服务端模组（1.26.0）
  mod.json  settings.json  README.md  icon.png
  *.cs                         服务端源码（共享层；GmBridgeDps.cs = 独立的实时 DPS 统计）
  gm-bridge.html               单文件网页界面
  Server/gm-bridge.csproj      服务端项目
  i18n/                        汉化数据（物品名/词缀/风味/说明，zh-buffs.json = 1579 条 buff 中文名/说明）
  GmBridgePinyin.cs            中文拼音首字母检索表（U+4E00–U+9FFF，pinyin-data 生成）
  icons/                       物品图标，256 色调色板压缩（75.2 MB → 20.3 MB）
mods/gm-bridge-panel/          2.3.0 游戏内面板（双半模组）
  mod.json                     2.3.0 清单（name: GM Bridge Panel；depends: Game；Waypoint 依赖见 mods.json）
  README.md                    面板功能/接口对照/未迁移项
  Server/gm-bridge-panel.csproj + GmBridgePanelHost.cs   服务端小桩（空 IMod，仅为满足双半包）
  Client/GmBridgePanel.Client.csproj + *.cs               LECE ImGui 面板源码（PanelDps.cs = 伤害 DPS 悬浮窗，PanelBuff.cs = 增益减益 buff，PanelPinyin.cs = 本地首拼检索）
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

Two mods live in this repository for [LocalExile](https://github.com/LocalExile/LocalExile) `0.9.1-beta`
(also listed for `0.7.3-beta`–`0.9.1-beta`; clients 3.29.3c / 3.29.3d, LECE 1.8.1, SDK `>=1.5.0 <2.0.0`):

- **gm-bridge 1.26.0**: a loopback JSON API (`127.0.0.1:6125`) plus a single-file web UI for character stats, item
  affixes, spawning items, clearing the inventory/hideout, ascendancy points, with an automatic save snapshot before
  every write. 1.24.0 added an independent real-time DPS endpoint `GET /api/dps` (plus `POST /api/dps
  {"action":"reset"}`), counted separately from the test dummy meter and cleared after 10 s without damage. 1.25.0
  added a gain/debuff buff tab (`GET /api/buffs`, `POST /api/buff_apply`, `POST /api/buff_clear`) with two columns
  (left gain, right loss). New in 1.26.0: buff names and descriptions are localized to Chinese from the client patch
  (`i18n/zh-buffs.json`; `/api/buffs` returns `name`/`effect` in Chinese and `nameEn`/`effectEn` in English);
  GM-applied rows show a Remove button in place for single-buff clearing (`POST /api/buff_clear {"id":...}`), both
  columns paginate at 50 per page, and every search accepts pinyin initials (`md` = 磨刀石, `mg` = 猛攻) with an
  embedded initials table covering U+4E00–U+9FFF.
- **gm-bridge-panel 2.3.0**: an in-game ImGui panel built on LECE (LocalExile Client Extender) that replaces the
  browser for the same GM actions. It has a gain/debuff buff page (two columns: left gain, right loss) where the old
  left-nav DPS page used to be, while the draggable real-time DPS overlay (5 s rolling DPS, burst average, total
  damage, hits/DoTs, crits, targets, damage types; stays visible while the main panel is hidden; resets after 10 s
  idle) stays available from the header toggle. New in 2.3.0: buff names and descriptions are Chinese; a GM-applied
  buff's row swaps Apply for a Remove button in place for single-buff removal; both columns paginate (Prev/Next, 50
  per page); and every search box supports pinyin initials (`md` = 磨刀石, `mg` = 猛攻) so Chinese keywords work
  without an IME, with clipboard paste buttons still available for full Chinese text. Also from 2.2.0: a font-size
  slider (60-160%) in Settings > Appearance plus display-clamped window sizing and unscaled font sizes that fix
  oversized/clipped text on 4K/high-DPI screens. Its manifest name/author/description are English (`GM Bridge Panel` /
  `Tutu`) because the LECE Mod Configuration Menu cannot draw Chinese, and its `mod.json` hard-depends only on `Game`
  (the gm-bridge dependency is declared in `mods.json` so Waypoint installs both). It calls the gm-bridge 1.26.0
  `/api/*` routes and needs the gm-bridge mod installed and enabled. Toggle the panel with **F8** (or Insert) in game.

Install with Waypoint: add `https://github.com/tutu-5456/LocalExile-GM-Bridge` as a source in **Mods → Browse → ⋮ →
add repository by URL**, then install **GM Bridge Panel** (Waypoint offers its required **GM 外置修改器桥**
dependency too) or just **GM 外置修改器桥** for the web UI. Releases: `gm-bridge-v1.26.0` /
`gm-bridge-1.26.0.zip` and `gm-bridge-panel-v2.3.0` / `gm-bridge-panel-2.3.0.zip` (Waypoint dual-side package) or
`gm-bridge-panel-2.3.0-manual.zip` (extract at the LocalExile checkout root; includes the 1.26.0 backend). The panel
needs LECE installed on the client. It is not submitted to the official `LocalExile-Mods` repository: that repository
forbids mods hosting local listening sockets or browser UIs, which is what the gm-bridge backend is.

## 免责

只在本机使用；接口不对局域网开放。改存档前请自行备份，脚本已尽量自动快照但不保证。
