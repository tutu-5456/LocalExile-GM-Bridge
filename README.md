# LocalExile-GM-Bridge

LocalExile 的 GM 工具，同一个仓库里有两个模组（互相独立，可只装其一）：

- **gm-bridge（1.28.0）**：服务端起在本机回环 `127.0.0.1:6125` 上的 JSON 接口，外加一个单文件网页界面，用来改角色属性、编辑装备词缀、发物品、清背包与藏身处，每次写存档前自动快照。**1.28.0 更新**：新增自走施法后端接口 `GET /api/skillbar`（技能栏实时频率/范围/冷却/资源快照）与 `POST /api/autocast`（按各技能原生释放频率/冷却/最大范围与资源自动施放，仅对屏幕可见且在最大范围内的怪物，支持 25–500% 频率倍率与客户端原生长按联动；龙卷射击等服务端直放投射技能由服务端投射物对象显示箭矢特效、不驱动角色动作）。1.27.0 已含：物品发送里的「裂界守卫：…占领的地图」「征服者：…占领的地图」不再发送交易站占位基底，改为生成真实 16 阶地图并附带对应守卫隐式词缀（`MapElderContainsBoss1..4` / `MapConquerorContainsBoss1..4`，可在「地图 · 特殊」搜到并放进地图装置开启）；网页界面全英文化（补全测试木桩页、命令参数字段/选项、清除旗标与词缀选项等译文，EN 下不再残留界面中文）。此前 1.26.2 已含：测试木桩生命值提升至约 100,001 倍基础生命；1.26.1 已含：增益/减益 buff 列表清洗为 1001 条（剔除 DNT/UNUSED/WIP 占位、test/cheat、同名无效重复与全部带客户端原生行为、GM 直接赋予会闪退的条目）；批量赋予 `/api/buff_apply_many`；GM 赋予的 buff 按角色记入 `gm-buffs.json`，换图/重登自动重新赋予，模块热重载后可自动找回；`/api/dps` 支持配置无伤害清零时间（3–120 秒，`POST /api/dps {"action":"config","idleResetSeconds":N}`）。
- **gm-bridge-panel（2.6.0，游戏内面板）**：基于 **LECE（LocalExile Client Extender）** 的原生客户端 ImGui 窗口，不依赖浏览器，在游戏里直接完成角色编辑、发物品/珠宝、装备词缀编辑、背包管理、升华/藏身处、指令、测试木桩、增益减益 buff、实时伤害 DPS 悬浮窗等操作。**2.6.0 更新**：新增「自走施法」页——引导/连击技能（旋风斩、闪现打击）由面板以系统级真实按键长按（按技能最大范围严格触发、随鼠标方向移动、原生动画/频率/扣费），其余技能由服务端按实时频率/最大范围自动施放并支持自定义频率倍率滑块；称号支持 4096×4096 大图（GIF/PNG/JPG/JPEG）与 GIF 列表连续切换；精简自走施法/称号页冗长说明；面板全部界面（含自走施法页与服务端状态文案）支持顶栏「中文 / EN」切换。2.5.0 已含：称号 PNG / JPG / JPEG 支持、称号底边贴合血量条（实时投影，标准位在血条上沿上方 13px）、整面板英文切换与 `gif/` 路径复制按钮。2.4.0 已含「称号(测试)」页：文字/GIF 动画称号、统一透明度、GIF 去底色、按可见内容统一约束大小，内置 5 张 GIF 首次启动自动释放到 `Client/Mods/gm-bridge-panel/gif/`；打开系统界面、全屏页面或区域加载过场时自动隐藏（NPC 对话遮挡仍为实验性）。称号 Overlay 声明 `rawAccess: true`（只读探测 UI 状态与加载状态钩子，不改游戏逻辑/存档），Waypoint 安装时需选择允许。后端调用本机 gm-bridge 1.28.0 的 `/api/*` 接口，需同时安装并启用 gm-bridge。

- 仓库地址：`https://github.com/tutu-5456/LocalExile-GM-Bridge`
- 版本：`gm-bridge` 1.28.0（服务端 + 网页） / `gm-bridge-panel` 2.6.0（游戏内面板）
- 适配：LocalExile `0.9.1-beta`（`compatibleClientVersions` 兼容 `0.7.3-beta` 至 `0.9.1-beta`），客户端 3.29.3c / 3.29.3d，LECE 1.8.1（SDK `>=1.5.0 <2.0.0`，构建使用 SDK 1.8.1）
- 作者：圖圖（面板清单作者为 `Tutu`）
- **前置要求**：游戏内面板必须安装 **LECE**（LocalExile Client Extender）并启用 `gm-bridge` 服务端模组；只用网页版则只需 `gm-bridge`。

## 游戏内面板（gm-bridge-panel 2.6.0）

进入游戏后按 **F8**（默认）或 **Insert** 显示/隐藏主面板；面板「设置」页可改快捷键、界面透明度（25%–100%）和
服务端端口（默认 6125）。首次运行会从系统字体加载中文（等线 / 黑体 / NotoSansSC / 微软雅黑）。

页签：角色（等级/金币/重置点/天赋点/异界点/重置角色/18 项属性加成/存档快照）、发物品（分类搜索、右侧属性说明、
药剂等阶、按最好的发）、珠宝（普通/星团与传奇切换、手动词缀、星团主题/天赋数/孔数/瓦尔、永恒基石与种子）、
装备编辑（词缀启停/改值/移除/添加、状态与势力、复制到背包）、背包管理、升华、藏身处、指令（内嵌 147 条 Gateway
指令参考）、测试木桩（召唤/取消/清空与伤害统计）、**增益减益 buff**（左增益/右减益两栏、独立搜索（中文/首拼）、分页（上一页/下一页）、点击赋予、批量赋予、已赋予行原位「解除」、清除 GM 增益/减益、已赋予标记）、**实时伤害设置**。完整页签与接口对照见
[`mods/gm-bridge-panel/README.md`](mods/gm-bridge-panel/README.md)。

**实时伤害 DPS 悬浮窗**：主面板顶栏右侧的「伤害 DPS 窗：开/关」打开，是独立可拖动窗口（位置保存在 `Client/Mods/overlay.ini`），关闭主面板后仍显示，带「重置」「关闭」按钮。2.3.1 起改为**每项独占一行**（标签 + 数值），可显示项目包括实时伤害（5 秒）、平均伤害（DPS）、总伤害、暴击数、命中次数、平均单次伤害、暴击率、持续伤害次数、最高单次伤害、击杀数、目标数、持续时间、距清零时间、伤害类型分布（非零项分行），避免横向堆叠把窗口撑宽；窗口内不再显示「10 秒无伤害清零」「10 秒内未造成伤害…」固定文字。计数与「测试木桩」分开。

**实时伤害设置页（2.3.1 新增）**：开关悬浮窗、立即清零；设置**无伤害清零时间**（3–120 秒，默认 10 秒，滑块松开即调用 `POST /api/dps {"action":"config","idleResetSeconds":N}` 写入服务端 `dps-settings.json`）；勾选需要显示的项目、逐项用调色板设置文字颜色并实时预览，可全部显示/隐藏或恢复默认项目/颜色（保存在 `panel-settings.json` 的 `dpsIdleSeconds`、`dpsShow`、`dpsColors`）。

**称号(测试)页（2.4.0 新增，2.5.0 增强）**：用 LECE 客户端 Overlay 在角色头顶绘制 DNF 风格称号（只在本机画面可见，不改游戏原生名牌、聊天名或存档）。支持文字称号（预设与自定义文字、颜色、字号）与图片称号（GIF87a/89a 动画：透明/多帧/隔行，上限 4096×4096、240 帧、32 MB；PNG / JPG / JPEG 静态图，上限 4096×4096、32 MB），文字与图片可分别开关、共用透明度滑块（5%–100%）。**2.5.0 起称号底边贴合角色头顶血量条**：用角色 Render 身高（约 191.5 世界单位）实时投影，标准位在血条上沿上方 13 px（`titleBarStandardPx=23`），滚轮缩放或安装缩放模组时仍自动保持；「竖直微调 Y」「水平偏移 X」为相对血条上沿的像素微调，也可关闭贴合退回固定屏幕像素模式。图片自动去除纯色边缘底色（可关），并按「可见高度 × 最大宽度」约束框等比缩放：先裁出可见内容、忽略透明留白，切换不同图片时显示大小/位置一致；文字+图片同显时画面底边贴合文字上方。**内置 5 张 GIF 称号**（`1755946390-…`、`1755946515-…`、`1758284992-…`、`169381414499520.gif`、`R-C.gif`）已编译进面板 DLL，首次启动自动释放到 `Client/Mods/gm-bridge-panel/gif/`；页面「读取 GIF 列表」可点选 `.gif/.png/.jpg/.jpeg`，也可自行放入图片后刷新，「gif/」存放路径完整显示并带「复制路径」按钮。打开背包/仓库/天赋树/设置/角色面板等系统界面、全屏页面（异界地图、君锋镇总览等）、HUD 隐藏与区域加载过场时自动隐藏称号；与 NPC 对话时的自动隐藏仍为实验性。

**界面语言切换（2.5.0 新增）**：主窗口顶栏右上角有 `中文` / `EN` 两个小按钮（当前语言前带 `●`），「设置」页同步显示；切换后整个面板的标题、页签、说明、按钮、标签、下拉项与提示都变为英文（内置 1400+ 条翻译词典，保留 ImGui 控件 ID；服务端返回的物品名、词缀、角色名等游戏数据保持原文）。选择保存在 `panel-settings.json` 的 `lang`（`"zh"` 默认 / `"en"`）。

**增益减益 buff 页（与网页同规则）**：左「增益 Buff」、右「减益 Buff」两栏，各带搜索框、分页与「清除 GM 增益/减益」「赋予筛选（N）」按钮；每行显示操作按钮、图标、中文名称、id、`数值生效` 徽章、`已赋予 · GM` / `已赋予 · 游戏` 徽章与中文效果说明（来自客户端汉化补丁）。列表已清洗为 1001 条（增益 680 / 减益 321），带客户端原生行为、GM 直接赋予会闪退的条目已隐藏。点「赋予」立即生效并原位变为「解除」可单条解除；「赋予筛选」按当前搜索框结果批量赋予（先点一次确认、4 秒内再点执行，跳过已赋予）；两栏底部「上一页 / 下一页」翻页（每页 50 条）。GM 赋予的 buff 按角色记录到 `gm-buffs.json`，切换地图/重进区域/重新登录后自动恢复，模块热重载后也能从区域 buff 自动找回。

**4K / 高 DPI 与中文搜索**：字号改为未缩放像素（`17 × 字体比例`），布局缩放封顶 2.0、窗口初始尺寸按显示器像素钳制，修复高分辨率下字体过大与显示不全；「设置 → 界面外观」有字体大小滑块（60%–160%，默认 100%）。所有搜索框支持**拼音首字母**（`md`=磨刀石、`mg`=猛攻、`sd`=设定等级），完整中文仍可先在别处 `Ctrl+C` 复制，再点搜索框旁的「粘贴」按钮填入。

> **清单与 LECE 说明**：`mod.json` 的 `name` / `description` 已汉化为「GM 桥 · 游戏内面板」与中文功能简介，并写明需 LECE 与 gm-bridge；`nativeClient.required = true`。Waypoint 列表与详情页均可正常显示中文。若游戏内 LECE 的 Mod Configuration Menu 因宿主默认字体不含中文字形出现乱码，不影响面板窗口内显示（面板自带中文字体）与 F8 快捷键使用。
>
> **依赖说明**：面板本身 `mod.json` 的 `depends` 只写 `["Game"]`（客户端 DLL 的加载依赖）；Waypoint 安装时“一并安装 gm-bridge”的提示来自仓库索引 `mods.json` 的 `"depends": ["Game", "gm-bridge"]`。
>
> **rawAccess 说明**：面板的「称号」Overlay 通过 `rawAccess: true` 只读读取原生 UI 状态（UIManager modal 指针、HUD 可见性）并挂载共享的区域加载状态钩子，用于在全屏界面/加载过场时隐藏称号；不修改游戏逻辑或存档。Waypoint 安装/升级时会弹出允许 rawAccess 的确认，请选择允许；若不允许，面板其余功能仍可使用，但称号 Overlay 的原生隐藏判断不可用。

## 安装

### 一、用 Waypoint（推荐）

Waypoint 的 **Mods → Browse** 除了官方仓库，也能读任意同布局仓库的 `mods.json`，按 URL 添加即可：

1. 打开 Waypoint → **Mods** → **Browse**；
2. 点右上角 **⋮** → 添加仓库（add repository by URL），填
   `https://github.com/tutu-5456/LocalExile-GM-Bridge`；
3. 会出现一次信任警告——这是自己加的源都会有的提示，确认即可；
4. 列表里出现 **GM 外置修改器桥**（1.28.0）与 **GM 桥 · 游戏内面板**（2.6.0）：
   - 装游戏内面板：点 **GM 桥 · 游戏内面板** 的 **Install**。面板在 `mods.json` 中依赖 gm-bridge，Waypoint（开启高级模组界面时）会
     提示一并安装 **GM 外置修改器桥**；也可以先装 **GM 外置修改器桥** 再装面板。需要本机已安装 **LECE**。
   - 只用网页版：点 **GM 外置修改器桥** 的 **Install** 即可。
   - 之后有新版本会显示 **Update**。

有已发布稳定版（非草稿、非预发布）时，Waypoint 会直接下载对应 Release 资产 `<id>-<version>.zip`
（`gm-bridge-1.28.0.zip` / `gm-bridge-panel-2.6.0.zip`）；没有 Release 的模组才会拉仓库源码并要求本地构建。
仓库本身仍是同布局源码：`mods/<id>/` + `mods.json`。Waypoint 不接受超过 2000 个文件的模组，所以**仓库里不放散图**：
物品图标是单个 `mods/gm-bridge/icons/icons.pak`（内容即 zip，改后缀是因为包里禁止出现 `.zip`；键表 `icons/map.json`）。
游戏内面板是双半模组：Waypoint 把服务端小桩装到 `Mods/Binaries/gm-bridge-panel/`，把 LECE 客户端 DLL 装到
`Client/Mods/gm-bridge-panel/`；本机需要已安装 LECE。

> 注意：本仓库是**自建源**，不进入官方 `LocalExile/LocalExile-Mods` 的默认 Browse 列表，需要按上面的步骤添加 URL。

### 二、手动装

- **只装网页版**：从 Releases 下载 `gm-bridge-<version>.zip`，把**里面的文件**（`mod.json` 在这一层，外面没有
  套文件夹）解压到 `<LocalExile 检出>/Mods/Binaries/gm-bridge/`。
- **一次装齐游戏内面板（推荐手动方式）**：下载 `gm-bridge-panel-2.6.0-manual.zip`，直接解压到 `<LocalExile 检出>` 根目录。
  包里已按目录放好：`Mods/Binaries/gm-bridge/`（1.28.0 后端）、`Mods/Binaries/gm-bridge-panel/`（面板服务端小桩）、
  `Client/Mods/gm-bridge-panel/`（LECE 客户端面板 DLL）。需要本机已装好 LECE。
- **单独更新面板**：下载 `gm-bridge-panel-2.6.0.zip`，把 `gm-bridge-panel.Client.dll` 与 `mod.json` 放进
  `Client/Mods/gm-bridge-panel/`，把 `gm-bridge-panel.dll` 与 `mod.json` 放进 `Mods/Binaries/gm-bridge-panel/`。
  首次启动会自动把内置的 5 张 GIF 称号释放到 `Client/Mods/gm-bridge-panel/gif/`（已存在的文件不会覆盖）。

网关会自动热载服务端模组（面板客户端 DLL 在下次启动游戏时由 LECE 加载）；改过端口等设置后 `/mod_reload gm-bridge`。

### 三、从源码构建

在仓库根目录：

```bash
# 需要一个 LocalExile 源码检出；默认取本仓库旁边的 ../LocalExile
python tools/build_release.py --build --checkout ../LocalExile

# 游戏内面板（LECE SDK 包从 LocalExile/ClientExtender 的 1.8.1 release 取 .nupkg 放到一个目录）
python tools/build_panel_release.py --build --checkout ../LocalExile \
  --sdk-feed <含 LocalExile.Client.Sdk.1.8.1.nupkg 的目录> --backend-zip out/gm-bridge-1.28.0.zip
```

构建会把服务端模组写进那个检出的 `Mods/Binaries/<id>/`（运行中的网关随即热载），发布包生成在 `out/`。

## 使用

### 网页界面（gm-bridge 1.28.0）

装好后在浏览器打开 `http://127.0.0.1:6125/`（端口可在设置里改）。界面右上角有 **中文 / EN** 开关（选中的语言记在
`localStorage`）。切到 EN 时，界面文案、物品与词缀名、词缀说明、物品说明与风味文本都会换成客户端自己的英文原文；
游戏数据那几行仍会在下面用灰色小字保留中文原名，方便对着游戏里的汉化找东西。切语言会重新加载一次页面。
没有汉化补丁（`i18n/` 目录）时两种语言显示的都是英文原文。

物品发送：`POST /api/item_give` 支持把「裂界守卫/征服者：…占领的地图」这类 TradeProxy 占领地图代理基底转成真实 16 阶地图 + 守卫隐式词缀发出（`/api/catalog/items?q=裂界守卫&cat=地图` 可在「地图 · 特殊」搜到，共 8 条：4 裂界守卫 + 4 征服者）。

实时 DPS 接口：`GET /api/dps`（返回 JSON：`dps` 战斗平均、`recentDps` 5 秒滑窗、`total`、`hits`、`dots`、`criticalHits`、`byType`、`elapsedSeconds`、`resetInSeconds`、`idleResetSeconds` 等；连续无伤害达到清零秒数后 `active:false` 并清零）；`POST /api/dps {"action":"reset"}` 清零；`POST /api/dps {"action":"config","idleResetSeconds":N}` 设置无伤害清零时间（3–120 秒，默认 10 秒，保存到 `dps-settings.json`）。它与木桩的 `/api/damage` 分开计数。

增益/减益 Buff 接口（网页与面板 buff 页使用）：`GET /api/buffs`（返回清洗后的全部 buff：`id`、`name` 中文名、`nameEn` 英文名、`icon`、`effect` 中文说明、`effectEn` 英文说明、`py` 拼音首字母、`native`、是否已赋予 `gm`/`game`，可带 `q=`、`side=gain|loss`）、`POST /api/buff_apply {"id":"onslaught","seconds":0}`、`POST /api/buff_apply_many {"side":"gain|loss","q":"..."}`（按当前筛选批量赋予，跳过原生行为与已赋予）、`POST /api/buff_clear {"side":"gain|loss|all"}` 或 `{"id":...}`（单条解除）。GM 赋予的 buff 用独立来源，游戏已赋予的不重复赋予，清除只删 GM 赋予的。物品/基底/珠宝/buff 等搜索支持中文与首拼（`q=md` 查磨刀石）。

### 游戏内面板（gm-bridge-panel 2.6.0）

- 进入游戏后按 **F8**（默认快捷键，可在面板「设置」页点「修改快捷键」后按下新键，宿主保存到
  `Client/Mods/keybinds.json`）或 LECE 的 **Insert** 显示/隐藏。
- 需要 **LECE** 与 `gm-bridge` 1.28.0 服务端模组正在运行（默认 `127.0.0.1:6125`）；面板「设置」页可改端口并重连。
- 「设置」页的界面透明度（25%–100%）、字体大小（60%–160%）、端口与 DPS 悬浮窗开关保存在 `<ModDataDirectory>/panel-settings.json`（`opacityPct`、`fontScalePct`/`fontScale`、`port`、`dpsOverlay`）；「实时伤害设置」页另存 `dpsIdleSeconds`、`dpsShow`、`dpsColors`。
- 中文搜索：各搜索框支持拼音首字母（`md`=磨刀石、`mg`=猛攻）；完整中文仍可用旁侧「粘贴」按钮（面板输入框没有输入法组合层，复制中文关键词后点粘贴即可）。
- 其余说明与限制（尚未迁移的网页版功能等）见 [`mods/gm-bridge-panel/README.md`](mods/gm-bridge-panel/README.md)。

### 增益 / 减益 Buff（gm-bridge 1.28.0 网页 + 面板 2.6.0）

左右两栏（左增益、右减益）列出清洗后的 1001 条具名可见 buff（增益 680 / 减益 321）；名称与说明已按客户端汉化补丁显示中文（中英切换时网页显示英文名/英文说明）。点「赋予」给当前角色挂上该 buff，属性类 buff 立即计入并重算属性池；
已由 GM 赋予的行在原位置变为「解除」按钮，可单条解除；列表显示「数值生效」「已赋予 · 游戏」标记与中文效果说明。两栏各自分页（每页 50 条，上一页/下一页），
各自的「清除 GM 增益/减益」只清除本工具赋予的 buff，游戏技能/装备/天赋/升华赋予的 buff 不受影响；已由游戏赋予的 buff 不会重复赋予。带客户端原生行为、GM 直接赋予会闪退的条目（Aegis 守护、念动壁垒、血液屏障等）已从列表隐藏。搜索支持名称、id、效果与中文首拼（如 `mg`=猛攻）。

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
git tag gm-bridge-v1.28.0 && git push origin gm-bridge-v1.28.0
```

`.github/workflows/release.yml` 会在推 `gm-bridge-v*` tag 时克隆 LocalExile、构建并**直接发布** release（说明取自
`RELEASE_NOTES-gm-bridge.md`），Waypoint 随后即可拉取资产。

**gm-bridge-panel（游戏内面板）**：

```bash
# 1. 改 mods/gm-bridge-panel/mod.json 和 mods.json 里 gm-bridge-panel 的 version，以及 tools/build_panel_release.py 的说明
# 2. 打 tag 并推送；工作流会自动构建并直接发布（非草稿）
git add -A && git commit -m "feat(gm-bridge-panel): ..." && git push
git tag gm-bridge-panel-v2.6.0 && git push origin gm-bridge-panel-v2.6.0
```

`.github/workflows/panel-release.yml` 会克隆 LocalExile、下载并校验 LECE SDK 1.8.1 的 `.nupkg`、构建服务端小桩与
客户端 DLL，发布 `gm-bridge-panel-<version>.zip`（Waypoint 双半包）与 `gm-bridge-panel-<version>-manual.zip`
（含 gm-bridge 1.28.0 后端的一次解压包）。发布面板前需先发布对应的 `gm-bridge-v<backend>` release（手动一次包要下载它）。

## 目录

```
mods.json                      仓库索引，Waypoint 的 Browse 读它（列出 gm-bridge 1.28.0 与 gm-bridge-panel 2.6.0）
RELEASE_NOTES-gm-bridge.md     gm-bridge release 的发布说明（release.yml 用它做 --notes-file）
mods/Directory.Build.props     模组项目的构建属性（LocalExileRoot / 输出到 Mods/Binaries）
mods/gm-bridge/                服务端模组（1.28.0）
  mod.json  settings.json  README.md  icon.png
  *.cs                         服务端源码（共享层；GmBridgeDps.cs = 独立的实时 DPS 统计）
  gm-bridge.html               单文件网页界面
  Server/gm-bridge.csproj      服务端项目
  i18n/                        汉化数据（物品名/词缀/风味/说明，zh-buffs.json = 1579 条 buff 中文名/说明）
  GmBridgePinyin.cs            中文拼音首字母检索表（U+4E00–U+9FFF，pinyin-data 生成）
  icons/                       物品与 buff 图标（icons.pak，5413 项，256 色调色板压缩）
mods/gm-bridge-panel/          2.6.0 游戏内面板（双半模组）
  mod.json                     2.6.0 清单（name: GM 桥 · 游戏内面板；depends: Game；nativeClient.required: true；Waypoint 依赖见 mods.json）
  README.md                    面板功能/接口对照/未迁移项
  Server/gm-bridge-panel.csproj + GmBridgePanelHost.cs   服务端小桩（空 IMod，仅为满足双半包）
  Client/GmBridgePanel.Client.csproj + *.cs               LECE ImGui 面板源码（PanelDps.cs = 伤害 DPS 悬浮窗，PanelDpsSettings.cs = 实时伤害设置页，PanelBuff.cs = 增益减益 buff，PanelAutoCast.cs + NativeKeyInput.cs = 自走施法页与系统级按键长按，PanelPinyin.cs = 本地首拼检索，PanelText.cs + LocalizedOverlayDraw.cs = 界面中/英词典与绘制代理）
  Client/PanelTitle.cs + GifDecoder.cs + RasterImageDecoder.cs  称号 Overlay 页与纯 C# GIF/PNG/GDI+ JPEG 解码器（自动去底色、可见内容约束框、贴合血量条）
  GmBridgeSkillBar.cs / GmBridgeAutoCast*.cs（gm-bridge）            技能栏快照与自走施法驱动
  gif/                                                    随发布内置的 5 张 GIF 称号（作为 EmbeddedResource 编译进面板 DLL，不含测试图）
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

- **gm-bridge 1.28.0**: a loopback JSON API (`127.0.0.1:6125`) plus a single-file web UI for character stats, item
  affixes, spawning items, clearing inventory/hideout, ascendancy points, with an automatic save snapshot before every
  write. New in 1.28.0: `GET /api/skillbar` (live skill-bar snapshot of release interval, cooldown, max range, mana and
  native-hold flags) and `POST /api/autocast` drive server-side auto-casting through the game native admission gates,
  only at monsters inside the skill max range and reported visible on screen, with a 25-500% rate multiplier;
  direct-cast projectile skills such as Tornado Shot show their arrows from server projectile objects without
  driving a local player action (walking is unaffected). 1.27.0 added: the Elder Guardian / Conqueror "occupied map" TradeProxy entries are no longer sent as
  placeholder bases — `/api/item_give` converts them into a real tier-16 map with the matching guardian implicit
  (`MapElderContainsBoss1..4` / `MapConquerorContainsBoss1..4`, listed by `/api/catalog/items` under 地图 · 特殊), and
  the web UI is fully translated to English (test dummy page, command field labels/options, flag and mod options).
  Earlier 1.26.2 raised the test dummy life to about 100,001x base life; 1.26.1 curated the buff list to 1001 entries,
  added `POST /api/buff_apply_many`, per-character `gm-buffs.json` re-application and `/api/dps` config.
- **gm-bridge-panel 2.6.0**: an in-game ImGui panel built on LECE (LocalExile Client Extender). New in 2.6.0: an
  auto-cast page holds channelled/combo skills (Cyclone, Flicker Strike) with real system-level key presses while a
  monster is strictly inside the skill max range, and lets the server auto-cast the rest of the bar with live release
  cadence/range, screen-visible targeting and a custom rate multiplier; the title overlay accepts images up to
  4096x4096, keeps the GIF list open for switching, and both pages drop verbose explanations; the whole panel UI
  (auto-cast page and server status notes included) is translated by the 中文 / EN switch. 2.5.0 added: PNG / JPG /
  JPEG still title images, title bottom snapped to the overhead life bar via live Render-height projection (standard
  13 px above the bar top, stable under wheel zoom and zoom mods), the 中文 / EN switch and a Copy-path button for
  the gif folder.
  It carries over 2.4.0's animated GIF titles, five bundled GIFs extracted to `Client/Mods/gm-bridge-panel/gif/` on
  first run, background removal, visible-content size normalization and automatic hiding over system panels,
  full-screen pages, a hidden HUD and loading screens (NPC dialogue hiding is still experimental). The manifest
  requires LECE and gm-bridge 1.28.0 and declares `rawAccess: true` (allow it when Waypoint asks). Toggle the panel
  with **F8** (or Insert) in game.

Install with Waypoint: add `https://github.com/tutu-5456/LocalExile-GM-Bridge` as a source in **Mods → Browse → ⋮ →
add repository by URL**, then install **GM 桥 · 游戏内面板** (Waypoint offers its required **GM 外置修改器桥**
dependency too) or just **GM 外置修改器桥** for the web UI. Releases: `gm-bridge-v1.28.0` /
`gm-bridge-1.28.0.zip` and `gm-bridge-panel-v2.6.0` / `gm-bridge-panel-2.6.0.zip` (Waypoint dual-side package) or
`gm-bridge-panel-2.6.0-manual.zip` (extract at the LocalExile checkout root; includes the 1.28.0 backend). The panel
needs LECE installed on the client. It is not submitted to the official `LocalExile-Mods` repository: that repository
forbids mods hosting local listening sockets or browser UIs, which is what the gm-bridge backend is.

## 免责

只在本机使用；接口不对局域网开放。改存档前请自行备份，脚本已尽量自动快照但不保证。
