# gm-bridge-panel 开发文档（2.17.1）

> 面向玩家/安装使用的说明见 [`README.md`](README.md)；本文件保留结构、构建与发布、页签对照、更新历史等开发细节。

gm-bridge 的游戏内窗口：基于 LECE（LocalExile Client Extender）的 `IClientMod` + ImGui Overlay，在游戏里直接操作
gm-bridge 的 GM 功能，脱离浏览器网页。客户端面板只负责界面，通过本机回环 HTTP 调 `gm-bridge` 1.39.1 服务端模组的
`/api/*` 接口（网页版仍可在浏览器打开继续使用）。

> 版本对应：本仓库 2.17.1 / 1.39.1 面向官方最新版 LocalExile **0.10.0-beta**（`compatibleClientVersions` 含
> `0.7.3-beta`–`0.10.0-beta`）、客户端 **3.29.3c / 3.29.3d**、LECE **1.9.0**（SDK 范围 `>=1.5.0 <2.0.0`，构建使用 SDK 1.9.0；
> 在 LECE 1.5.0+ 的宿主上均可加载）。

## 安装

- **Waypoint（推荐）**：网页版 **gm-bridge** 已在社区模组列表（Waypoint 的 Mods → Browse 社区列表里可直接安装）；**本面板不在社区列表**（声明了 `rawAccess: true`，社区目录不收录），需要用自定义地址安装：
  1. 打开 Waypoint → **Mods** → **Browse** → 右上角 **⋮** → **Add repository by URL**（添加仓库 / 自定义地址）；
  2. 填入 `https://github.com/tutu-5456/LocalExile-GM-Bridge`，出现信任警告时确认；
  3. 列表出现 **GM Bridge Panel / GM 桥 · 游戏内面板**，点 Install。面板依赖 **gm-bridge**（1.39.1），Waypoint 会提示一并安装（或先手动装好 gm-bridge 再装面板）。
  Waypoint 会把本模组的服务端小桩装到 `Mods/Binaries/gm-bridge-panel/`、客户端 DLL 装到 `Client/Mods/gm-bridge-panel/`。
- **手动一次包**：从 Release `gm-bridge-panel-v2.17.1` 下载 `gm-bridge-panel-2.17.1-manual.zip`，解压到 LocalExile 检出根目录
  （包内已放好 `Mods/Binaries/gm-bridge/`（1.39.1 后端）、`Mods/Binaries/gm-bridge-panel/`、`Client/Mods/gm-bridge-panel/`）。
- 需要本机已安装 **LECE**（当前官方 1.9.0；SDK 范围 `>=1.5.0 <2.0.0`）。

> **依赖说明**：`mod.json` 的 `depends` 只写 `["Game"]`——LECE 客户端加载器只把 *客户端* 模组当作硬依赖，而 `gm-bridge` 是纯服务端模组；若写 `depends: ["gm-bridge"]`，客户端会报 `MissingDependency: Dependency 'gm-bridge' of 'gm-bridge-panel' was not found` 并拒绝加载面板（LECE 日志 `nativemods-shim.log` 可见）。对 `gm-bridge` 的依赖改用 `optionalDepends: ["gm-bridge"]`（LECE 作为软依赖处理，不会阻塞加载），Waypoint 的「依赖关系」页会显示 gm-bridge 依赖；仓库索引 `mods.json` 里另写 `depends: ["Game","gm-bridge"]` 与 `recommended`（含最低版本 1.39.1 与原因）供列表页/安装提示使用。

> `mod.json` 里的 `name` / `author` / `description` 使用纯英文（`GM Bridge Panel` / `Tutu`）：LECE 的 Mod Configuration
> Menu 用宿主默认字体绘制模组列表，不含中文字形，中文名称/作者/描述会乱码；面板自身窗口内仍由自带中文字体正常显示中文。
> 面板注册的快捷键显示名同样为英文 `GM Bridge Panel: Show/Hide`。

## 结构

| 层 | 位置 | 说明 |
|---|---|---|
| 客户端半部（2.17.1） | `Client/`（`GmBridgePanel.Client.csproj` + `*.cs`） | LECE `IClientMod`（`GmBridgePanelMod`），ImGui 窗口经 `IOverlayService.RegisterRenderer(..., drawWhenHidden: true)` 绘制，中文字体由 `LoadFontFromFile` 加载；发布后为 `Client/Mods/gm-bridge-panel/gm-bridge-panel.Client.dll` |
| 服务端小桩（2.17.1） | `Server/gm-bridge-panel.csproj` + `GmBridgePanelHost.cs` | 空 `IMod`（不注册指令/钩子/内容），只为让面板成为合法的 Waypoint 双半模组；发布为 `Mods/Binaries/gm-bridge-panel/gm-bridge-panel.dll` |
| 清单 | `mod.json` | `version: 2.17.1`、`depends: ["Game"]`、`optionalDepends: ["gm-bridge"]`（见下方说明）、`enabled: true`、`nativeClient.assembly: gm-bridge-panel.Client.dll`、`supportedBuilds: 3.29.3d / 3.29.3c`、`sdkVersionRange: >=1.5.0 <2.0.0`、`serverHalf.id: gm-bridge-panel` |
| 后端 | 同一仓库的 `mods/gm-bridge/`（gm-bridge 1.39.1） | 监听 `127.0.0.1:6125` 的 `/api/*`（含 `/api/dps`、`/api/buffs`、`/api/buff_apply`、`/api/buff_clear`、`/api/skillbar`、`/api/autocast`），同时继续托管旧版网页 `http://127.0.0.1:6125/` |

- LECE 在客户端启动时自动扫描 `Client/Mods/<id>/mod.json`，`enabled: true` 即加载；日志见 `logs/nativemods-shim.log`
  （`[loader]` 行与面板的 `Logger.Info`）。
- `Client/Directory.Build.props` 是空的，用来阻止 LocalExile 根 `Directory.Build.props` / 发布仓 `mods/Directory.Build.props`
  把客户端工程当成服务端模组工程编译。

## 构建与发布

客户端工程解析 `LocalExile.Client.Sdk` 的顺序（与官方 LECE 模组一致）：`NativeModsRoot`（LECE 源码检出）→ `ClientSdkFeed`
（含 `LocalExile.Client.Sdk.1.9.0.nupkg` 的目录，发布工作流用这个）→ 本地 LocalExile 检出的
`Client/nativemods-host/LocalExile.Client.Sdk.dll`。三者都没有时该工程不执行编译。

```powershell
# 在 LocalExile 检出里（Mods/Source/gm-bridge-panel）：直接引用本地 Client/nativemods-host 的 SDK，
# 输出落到 Client/Mods/gm-bridge-panel/
dotnet build Mods/Source/gm-bridge-panel/Client/GmBridgePanel.Client.csproj -c Debug

# 使用官方 SDK 1.9.0 包构建（发布工作流的方式）：
dotnet build Mods/Source/gm-bridge-panel/Client/GmBridgePanel.Client.csproj -c Release `
  -p:ClientSdkFeed=<含 LocalExile.Client.Sdk.1.9.0.nupkg 的目录> -p:ModClientOutput=<输出目录>/

# 在发布仓里构建双半包（服务端小桩 + 客户端 DLL）并生成发布 zip：
#   out/gm-bridge-panel-2.17.1.zip、.sha256、.md；带 --backend-zip 时另生成 -manual.zip
python tools/build_panel_release.py --build --checkout ../LocalExile --sdk-feed client-sdk --backend-zip out/gm-bridge-1.39.1.zip
```

发布：修改 `mods/gm-bridge-panel/mod.json` 与 `mods.json` 里的 `version`，提交后推送 tag
`gm-bridge-panel-v<version>`。`.github/workflows/panel-release.yml` 会检出 LocalExile、下载并校验 LECE SDK 1.9.0 的
`.nupkg`（sha256 `ead68d6af8c4202f13c9d33bd47f4fcc510fea2774c8118543d386f404a27cf3`）、调用 `tools/build_panel_release.py`，
然后发布带 `gm-bridge-panel-<version>.zip`（Waypoint 双半包）与 `gm-bridge-panel-<version>-manual.zip`
（含 gm-bridge 1.39.1 后端的手动一次包）的 Release。

## 使用

**快速上手**：① 确认已安装 LECE、gm-bridge 1.39.1 服务端模组运行中（日志出现 `GM 桥已就绪`）→ ② 启动游戏并登录角色 → ③ 按 **F8**（或 Insert）打开主面板（Waypoint 安装/升级询问 `rawAccess` 时选允许）→ ④ 左侧选页签操作（发物品、装备编辑需先打开该页的内置编辑开关、buff、测试木桩、自走施法、称号、娱乐挑战等），顶栏右上角可切 **中文 / EN**、开关 **伤害 DPS 悬浮窗** → ⑤ 「设置」页可改快捷键、界面透明度、字体大小、语言与后端端口（默认 6125）。面板只做界面，所有改动都通过 gm-bridge 的 `/api/*` 落到服务端（写入前自动快照）；面板与网页版可同时使用。

- 进入游戏后按 **F8**（默认；也可在面板「设置」页点「修改快捷键」后按下任意新按键，绑定由宿主保存到
  `Client/Mods/keybinds.json` 并持久生效，可一键恢复默认 F8）或 LECE 默认的 **Insert** 显示/隐藏主面板。
- 「设置」页的 **界面透明度** 滑块（25%–100%，保存在 `<ModDataDirectory>/panel-settings.json` 的 `opacityPct`）只调整面板背景与标题栏透明度，文字保持不透明。
- 「设置 → 界面外观」的 **字体大小** 滑块（60%–160%，默认 100%，保存在 `panel-settings.json` 的 `fontScalePct` / `fontScale`）只改变文字大小，不改窗口与控件尺寸。
- **4K / 高 DPI 显示适配（2.4.0 修复）**：宿主已按 DPI 缩放 ImGui，`PushFont` 现在传未缩放字号（`17 × 字体比例`），之前再乘 `ui.Scale` 导致 4K 下字体过大、显示不全；布局缩放上限为 2.0，主窗口初始尺寸按显示器像素尺寸钳制，不再超出屏幕。
- 需要 `gm-bridge` 1.39.1 服务端模组正在运行（端口默认 6125，可在面板「设置」页修改端口后重连）。
- **2.4.0**：buff 名称与说明按客户端汉化补丁显示中文；buff 行在已由 GM 赋予后原位变为「解除」按钮（单条解除）；两栏底部新增「上一页 / 下一页」分页（每页 50 条，页脚显示页码与命中/总数）；搜索支持拼音首字母（如 `md`=磨刀石、`mg`=猛攻）。
- **2.5.0**：顶栏右上角新增「中文 / EN」界面语言切换（设置键 `lang` 存 `panel-settings.json`），整个面板的标题、页签、说明、按钮、标签、下拉项与提示提示均在 EN 下显示英文（服务器返回的物品/词缀/角色名等数据保持原文）；称号支持 PNG / JPG / JPEG 静态图片（纯 C# PNG 解码 + 系统 GDI+ JPEG 解码）；称号改为**贴合角色头顶血量条**（按角色 Render 身高实时投影，滚轮与缩放模组下自动保持，竖直微调以标准位为 0）；`gif/` 存放路径单独一行完整显示并带「复制路径」按钮。
- 第一次运行会加载 `C:\Windows\Fonts\Deng.ttf`（等线）并合并常用简体中文字形；缺失时依次尝试 `simhei.ttf` / `NotoSansSC-VF.ttf` / `msyh.ttc`。

### 2.17.1 更新

- 模组说明改为中英双语并精简（中文在前、英文在后），包含功能介绍、使用说明与风险告知；README 同步内置面板安装方式与功能说明。
- 无功能改动；同步服务端 gm-bridge 1.39.1 版本号。

### 2.17.0 更新

- **装备编辑 · 外观颜色**：面板装备编辑页在「插槽」下方新增「外观颜色」下拉（不占整行），可选「无（不设置）」「默认闪箔」以及 12 种闪箔样式颜色——6 种天界色（Celestial Quartz 天界石英 / Celestial Ruby 天界红宝石 / Celestial Emerald 天界翡翠 / Celestial Aureate 天界金黄 / Celestial Pearl 天界珍珠 / Celestial Amethyst 天界紫水晶）与 6 种经典色（Amethyst 紫水晶色 / Verdant 翠绿色 / Ruby 红宝石色 / Cobalt 钴蓝色 / Sunset 日落色 / Aureate 金黄色）；读取装备时回显 `spec.relicStyle`，保存/复制时随 `spec.relicStyle` 发送（0 默认闪箔、1–12 颜色，对应客户端 `RelicItemEffectVariations` 行号），网页版同步。
- **网页物品编辑**：删除「花园和野兽词缀」复选框旁冗余的「选择花园/野兽」下拉，添加花园/野兽工艺词缀时改为按词缀选择器当前筛选的「花园 / 野兽」判定（复选框仍需勾选）。
- **词典更新**：中/英翻译词典增至 2066 条。
- **服务端 1.39.0 / 版本适配**：配合 gm-bridge 1.39.0（`spec.relicStyle` 读写外观颜色）；适配最新版 LocalExile **0.10.0-beta**（`compatibleClientVersions` 追加 `0.10.0-beta`，面板 `serverHalf.minVersion` 提至 2.17.0）。

### 2.16.0 更新

- **称号文字**：文字称号上限由 40 字提升到 200 字，新增长文字「粘贴」按钮（保留空格、换行转空格），超屏自动等比缩小。
- **称号位置**：文字与图片（GIF/PNG/JPG 及模板背景）各自独立的 X/Y 像素偏移（`panel-settings.json` 的 `titleTextOffsetXPx/YPx`、`titleImageOffsetXPx/YPx`，旧版 `titleOffsetXPx/YPx` 首次加载迁移为两者初值）；称号页拆分为「文字位置」「图片位置」两组滑块/数值与各自重置按钮；模板背景走图片偏移、模板文字走文字偏移。
- **词典更新**：中/英翻译词典增至 2046 条。
- **服务端 1.38.0**：配合 gm-bridge 1.38.0（花园/野兽/忆境词缀、守望之眼词缀改版、深渊插槽词缀修复）。

### 2.15.3 更新

- 升级到 **LECE 1.9.0 / SDK 1.9.0** 构建（`LocalExile.Client.Sdk 1.9.0`），同步最新版 LocalExile 游戏仓库（客户端 3.29.3c / 3.29.3d 不变；`sdkVersionRange` 仍为 `>=1.5.0 <2.0.0`，在 LECE 1.5.0+ 宿主上均可加载）。

### 2.15.2 更新

- 命运之塔（服务端 1.37.2）：1–6 层奖励调整——通货奖励改为每层随机 1 种通货 ×20 个（锐变/改造/剥离/点金/重铸/富豪/链接/幻色/神圣），并恢复每层 1 件额外随机稀有装备奖励（物等 86、6 词缀，第 N 层至少 N 条 T1/T2 词缀）；奖励说明文案同步更新（中/英）。

### 2.15.1 更新

- 称号原生探测加固：`ui.ingame_ui.npc_dialogue` 窗口指针、UI 管理器子控件列表（`root+0x148`）、模态窗口指针（`mgr+0x278`）的读取由无保护的 `IRawMemory.Read` 改为 `TryRead`（越界/失效指针返回 0 并跳过），避免在 UI 控件已销毁时解引用悬空指针。
- 命运之塔（服务端 1.37.1）：怪物分散落点增加碰撞净空校验与逐圈兜底；每波怪物分帧生成（每批 10 只、间隔 40ms）。

### 2.15.0 更新

- 娱乐挑战（测试）：1–6 层通货奖励改为锐变/改造/剥离/点金/重铸/富豪/链接/幻色/神圣 9 种各半组，7 层起随机词缀装备奖励取消腐化；新增「删除命运仓库页」按钮（5 秒二次确认，下次开始挑战/领奖自动重建）；状态栏显示是否检测到「尸体玩法」模组及已自动存入 Coffin Locker 的灵柩数。
- 背包管理：新增「个人仓库页管理」——可添加指定类型的仓库页（普通/高级/交易/通货/传奇/地图/命运卡/大仓四倍/精华/碎片/地心/菌潮/试炼/谵妄/药剂/宝石/裂隙），可删除任意可见仓库页（5 秒二次确认，提示页内物品数）。
- 称号模板文字：新增「模板文字 X 偏移 / Y 偏移」滑块（X ±400px、Y ±250px）与「重置文字位置」按钮，随面板设置保存。

### 娱乐挑战（测试）· 命运之塔（2.15.0 更新）

- 左侧导航「娱乐挑战（测试）」页（`challenge`，测试阶段名称带「（测试）」标记）：调用 `GET /api/challenge/status` 与 `POST /api/challenge`（`start`、`stop`、`next`、`continue`、`restart`、`retreat`、`reward`、`clearstash`）。
- 页面内容：开始挑战（生成入口传送门）、中止并结算、同层继续 / 全新挑战（重置为全新第 1 层）/ 撤退结算、生成下一层传送门，以及层数/波次/Boss/已生成/待生成/存活怪物/增援/击杀/用时/评分/难度/大仓库1与2 统计/缓存清理状态；标红「一键清空大仓库」按钮同时清空「命运之塔大仓库」与「命运之塔大仓库2」，以及「删除命运仓库页」按钮。
- 奖励物品列表：1–6 层显示 9 种通货各半组（锐变/改造/剥离/点金/重铸/富豪/链接/幻色/神圣），7–9 层为 2 件随机词缀装备选 1 件，第 10 层为 3 件选 2 件（装备已取消腐化）；手动点击领取入「命运之塔大仓库2」（仓位不足退回背包），第 10 层多领条目显示剩余可领数。
- 规则（与网页一致）：每层 5 波，每波 49 只普通/魔法/稀有怪 + 1 只随机地图等阶 Boss（1–5 层 T1–T6、6 层 T7–T10、7–8 层 T11–T14、9 层 T15–T16、10 层 Pinnacle 名录；6 层起随机增益；1–9 层 Boss 额外生命 +40%–130%；6–10 层 Boss 存活期间每 10 秒增援 10 只带随机增益小兵；每层难度递增）；场地为小型 Boss 房间苦难之塔，进入后持续清理原生怪物/Boss/NPC；清完一波 5 秒/未清完 30 秒下一波；入口门进入后关闭、场地内禁止传送门卷轴与技能；原地无敌移动取消；全清才开传送门（两门间距加大）；返回藏身处清缓存；掉落仅通货与自动鉴定的稀有/传奇装备，通货与奖励入大仓库2、装备入大仓库。

### 自走施法（2.6.0 新增）

- 入口：左侧导航「自走施法」页；开关默认热键 **F9**（可在页内改键/恢复默认，`gm-bridge-panel.autocast` 绑定，写入 `keybinds.json`），页头也提供「开启/关闭自走施法」。
- 槽位：`鼠标左键 / 鼠标右键 / 鼠标中键 / Q / W / E / R / T` 对应服务端槽位 0/2/1/3..7；每槽可选启用与模式（`自动（按技能类型）` / `点按（非引导）` / `长按（仅引导技能）`）。
- **客户端原生长按**：引导技能（如旋风斩）与连击技能（如闪现打击）在技能最大范围（严格按服务端返回的实时范围含增益，如 54 格）内、目标屏幕可见时，面板用系统级 `SendInput` 按住真实技能键（`NativeKeyInput.cs`，仅当游戏窗口在前台），由游戏原生运行引导/连击/动画/移动/扣费；最近存活怪距离超过范围、离开屏幕、蓝耗不足、暂停或关闭时立即松开。闪现打击在鼠标移动中不施放，松开鼠标后长按连发。
- **服务端直放**：其余技能由服务端按各技能原生释放频率/冷却/消费与最大范围施放（`/api/autocast` 心跳每 300 ms 一次，屏幕可见怪物变化时立即重报）；面板上报 `visibleMonsters` 屏幕内可见怪物 id，服务端只对范围内且屏幕可见的怪物施放；保留/光环类增益只激活一次。
- **自定义频率倍率**：勾选后出现 25%–500% 滑块/数值框/± 按钮（`panel-settings.json` 的 `autoFreqCustom`、`autoFreqPct`），对服务端直放的攻击/法术生效（原生间隔 × 100 / 倍率，最低 33 ms）；客户端长按、冷却、资源扣除与引导每跳间隔仍按游戏原生规则。
- 技能表实时显示每个槽位的技能名、类型标签（`客户端长按 / 引导 / 位移 / 攻击 / 法术 / 保留·增益 …`）、`释放间隔`、`冷却`、`最大范围`、蓝耗是否足够；运行状态与 `/api/autocast` 区域显示客户端原生长按状态、最近怪物距离与服务器状态。
- 2.6.0 起自走施法页与称号页精简了冗余说明文案；面板全部界面（含自走施法页）均支持顶栏 `中文 / EN` 切换，服务端状态文案也经 `PanelText` 词典译为英文。

### 称号(测试)（2.4.0 新增，2.5.0 增强，2.6.1 扩展，2.16.0 增强）

- **2.6.1 更新**：
  - **模板样式称号**：两张内嵌动态背景（赤红魔纹 / 深渊触手，960×411、76 帧）可在红框内编辑单行艺术字，背景保持 GIF 动画；支持 12 种系统艺术字体、字号 10–33px、文字颜色、7 种特效（纯净 / 描边 / 描边+发光 / 立体 / 熔岩 / 浮雕 / 双描边）与自动居中/超框缩小；字数上限随字号变化（33px≈4 字 / 21px≈6 字 / 15px≈8 字 / 10px≈11 字），超出部分不显示；模板区带测试阶段总开关（默认关闭），打开后才显示「显示模板称号」与全部编辑控件。
  - **称号隐藏修复与加速**：修复商城 / 异界图鉴界面仍显示称号的问题，并新增 **NPC 对话**与**君锋镇管理界面**自动隐藏；快速检测打开/关闭约 0.3 秒内隐藏或恢复。系统面板、全屏页面、加载过场、NPC 对话等均会隐藏，不再在 UI 上方显示。
  - **GIF 目录升级保留**：称号图片改存到数据目录 `Client/Mods/.data/gm-bridge-panel/gif/`（`<ModDataDirectory>/gif`，升级/重装不覆盖）；首次启动会把旧 `Client/Mods/gm-bridge-panel/gif/` 与 `Mods/.replaced/*` 里的旧图片复制迁移到新目录（不覆盖不删除），旧设置路径按文件名自动重定向；内置 7 张 GIF（5 张普通 + 2 张模板背景）首次启动释放到新目录。
  - **性能与稳定性**：模板/普通 GIF 改后台线程解码去底，切换模板或登录不再卡顿；模板文字布局按参数缓存并整像素绘制，放大字号或长文本不再闪动。
- 入口：左侧导航「称号(测试)」页（`title`）。用 LECE 客户端 Overlay 在角色头顶绘制 DNF 风格称号：**只在本机画面可见，不改游戏原生名牌、聊天名、角色存档或服务端数据**。
- 文字称号：主开关「显示称号（跟随角色头顶）」，预设（破晓者/虚空行者/流放之王/无双战神）或自定义文字（旁有「粘贴」）、文字颜色、字号（14–72）、与 GIF 共用的「称号透明度」滑块（5%–100%）。2.16.0 起自定义文字上限 200 字，支持「粘贴」长文字（空格保留、换行转空格），超屏自动等比缩小。
- 图片称号：支持 GIF87a/89a（透明、多帧、隔行；上限 4096×4096、240 帧、32 MB）与 PNG / JPG / JPEG 静态图片（上限 4096×4096、32 MB；PNG 由 `RasterImageDecoder.cs` 纯 C# 解码，JPEG 经系统 GDI+ 解码）。点「读取 GIF 列表」列出数据目录 `gif/` 文件夹（`<ModDataDirectory>/gif`，即 `Client/Mods/.data/gm-bridge-panel/gif/`；无数据目录时回退 `<ModDirectory>/gif`）中的全部 `.gif/.png/.jpg/.jpeg`，点选即加载并保存；列表带「刷新列表」「收起」，「清除 GIF」清空选择；页面单独一行显示完整存放路径并带「复制路径」按钮。
- **内置 7 张 GIF**：5 张普通称号 GIF（`1755946390-c4ca4238a0b9238.gif`、`1755946515-c4ca4238a0b9238.gif`、`1758284992-c4ca4238a0b9238.gif`、`169381414499520.gif`、`R-C.gif`）与 2 张模板背景（`template-crimson.gif`、`template-abyss.gif`）编译在 DLL 内嵌资源中，面板启动时自动释放到数据目录 `gif/` 文件夹（已存在不覆盖）；也可自行放入图片后刷新列表。
- **自动去除图片底色**：检测首帧边缘多数纯色（≥60% 边框且四角一致）后，从边框向内只清除与该色连通的背景（≤12 直接透明、12–26 软过渡），保留画面内部同色美术像素；页面显示识别到的 `RGB(...)`。可关闭。GIF / PNG / JPEG 共用同一套逻辑。
- **统一大小约束**：`统一按可见内容约束大小`（默认开）先统计所有帧的可见内容包围盒（忽略透明留白），把内容裁剪出来再等比放入「**GIF 可见高度**（16–400 px，默认随旧设置迁移）× **GIF 最大宽度**（40–1200 px，默认 360 px）」约束框并居中；仅图片时可见画面中心对齐称号锚点，文字+图片同时显示时可见画面底边贴在文字上方 2px。切换不同画布/留白的图片时显示大小与位置一致；页面显示画布、可见内容与实际显示尺寸（如 `207×96 px`）。关闭复选框则回到旧的整画布缩放。
- 位置（2.5.0 改为贴合血量条）：**贴合人物血量条**默认开启，每帧用角色 Render 身高（`GetEntityExtra().BoundsZ × 2`，约 191.5 世界单位）投影到头顶，称号底边对齐血量条上沿上方 13 px（`titleBarStandardPx = 23`，即血条半高 10 + 标准间距 13）；滚轮缩放或安装缩放模组时仍由当前相机投影自动保持。**竖直微调 Y**（-300..600 px，默认 0 = 标准位，正值上移）与**水平偏移 X**（-800..800 px，默认 0）为相对血量条的像素微调；2.16.0 起文字与图片（GIF/PNG/JPG 及模板背景）各自独立的 X/Y 偏移（「文字位置」「图片位置」两组，旧 `titleOffsetXPx`/`titleOffsetYPx` 首次加载迁移为两者初值；模板背景走图片偏移、模板文字走文字偏移）；关闭「贴合人物血量条」则退回旧的固定屏幕像素偏移模式（`titleOffsetYPx` 默认 158）。另有「重置位置偏移」。设置保存在 `panel-settings.json` 的 `titleOverlay`、`titleText`、`titleColor`、`titleSize`、`titleTextOffsetXPx`、`titleTextOffsetYPx`、`titleImageOffsetXPx`、`titleImageOffsetYPx`、`titleGifPath`、`titleGifHeight`、`titleGifNormalize`、`titleGifMaxWidth`、`titleGifNormalized`、`titleOpacity`、`titleShowText`、`titleShowGif`、`titleGifKeyBg`、`titleAnchorBar`、`titleBarStandardPx`；界面语言存 `lang`（`"zh"` / `"en"`）。
- 显示范围与隐藏：仅在城镇/藏身处/地图等可活动区域显示；打开背包、仓库、天赋树/异界天赋树、设置、角色面板、商人、地图装置、交易等系统面板时隐藏；HUD 控件隐藏、全屏页面（`client_area`/`pages_container` 占屏，以及商城 / 异界图鉴 / 君锋镇管理界面等匿名大控件宿主）、NPC 对话窗口（检测 `Frame#main_frame` 对话选项行）、UIManager 模态窗口、区域加载过场（`frame.area_loading_enter/leave` 钩子）时隐藏；快速探测在页面打开/关闭后约 0.3 秒内隐藏或恢复。
- 实现依赖 LECE 的 `rawAccess: true`（只读探测原生 UI 状态 + 客户端加载状态钩子）；`mod.json` 已声明并写明理由，Waypoint 安装/升级时会询问是否允许。像素位置投影用 `GetLocalPlayer().Position` → `TryWorldToScreen`，绘制走 `BeginScreenDraw(OverlayDrawLayer.Foreground)`，图片帧经 `CreateOrUpdateTexture` 上传并用 UV 裁剪绘制。

### 其他 2.6.1 调整

- **内置装备编辑开关**：面板「装备编辑」页新增开关（`equipBuiltin`，默认关闭）；关闭时显示说明并引导使用网页方式编辑装备（浏览器地址 `127.0.0.1:6125`），打开后才显示原有内置编辑功能，「刷新装备」按钮独占一行不再遮挡开关。
- **说明自动换行**：所有面板页的说明文字改为按窗口宽度自动换行（`TextWrapped`），长说明可完整查看。

### 界面语言（2.5.0 新增）

- 主窗口顶栏右上角有 **`中文` / `EN`** 两个小按钮（当前语言前带 `●`），「设置」页也显示语言项；选择存 `panel-settings.json` 的 `lang`（`"zh"` 默认 / `"en"`）。
- 实现：`Client/PanelText.cs` 内置翻译词典（共用网页 EN 词典 + 面板专用词条，支持精确匹配、长片段替换以覆盖 `$"..."` 拼接串、保留 ImGui `##`/`###` id、全角标点转 ASCII）；`Client/LocalizedOverlayDraw.cs` 包装整个 `IOverlayDraw`，统一翻译所有可见文本/按钮/标签/提示/下拉项。服务端返回的物品名、词缀、角色名等游戏数据保持原文。

### 伤害 DPS 悬浮窗

- 入口：主面板顶栏右侧的「伤害 DPS 窗：开/关」小按钮（2.4.0 起左侧导航不再单独设「伤害 DPS」页，该位置改为「增益减益 buff」页，悬浮窗开关仍保留在顶栏）。
- 独立于「测试木桩」页：服务端 `/api/dps` 单独累计当前角色对**所有敌人**造成的击中与持续伤害（包含召唤物/图腾等代理伤害），
  与木桩页的 `/api/damage` 统计互不影响、分开计数。
- 悬浮窗是独立的 ImGui 窗口（`实时伤害 DPS###gbp_dps_window`），在主面板隐藏（按 F8）后仍显示在游戏画面右上方；
  **按住标题栏可拖动**，位置由宿主自动保存到 `Client/Mods/overlay.ini`。窗口上有「重置」「关闭」按钮。
- 显示内容：每项独占一行（标签 + 数值，避免横向堆叠撑宽窗口），按顺序列出：实时伤害（5 秒）、平均伤害（DPS）、总伤害、暴击数、命中次数、平均单次伤害、暴击率、持续伤害次数、最高单次伤害、击杀数、目标数、持续时间、距清零时间、伤害类型分布（非零项分行）。可在左侧「实时伤害设置」页勾选要显示的项目并逐项设置文字颜色；未造成伤害时只显示「计数已清零」，不再显示固定 10 秒的说明文字。
- 左侧「实时伤害设置」页（`dpscfg`）：开关悬浮窗、立即清零、设置无伤害清零时间（3–120 秒，滑块松开后 `POST /api/dps {"action":"config","idleResetSeconds":N}` 写到服务端并保存 `dps-settings.json`）、勾选显示项目（全部显示/全部隐藏/恢复默认项目）、逐项 `ColorEdit3` 调色与实时预览（恢复默认颜色）。这些设置保存在 `panel-settings.json` 的 `dpsIdleSeconds`、`dpsShow`、`dpsColors`。
- **10 秒内没有造成任何伤害时**：服务端清零，悬浮窗上的数值消失并显示「计数已清零」，下一次造成伤害后从零重新计数。
  悬浮窗开关状态保存在 `<ModDataDirectory>/panel-settings.json` 的 `dpsOverlay` 字段（重启后保持）。

### 增益 / 减益 Buff 页（2.2.0 新增，2.4.0 增强）

- 位于左侧导航原「伤害 DPS」位置（「测试木桩」与「设置」之间），与网页版的「增益减益 buff」页签同一套接口与规则；服务端已剔除 DNT/UNUSED/WIP/TEMP 占位、test/cheat 条目和同名无效重复（1381 → 1001 条：增益 680 / 减益 321；已隐藏全部带 `Id2` 客户端原生行为的条目及 Aegis 同系行——它们缺少专属状态会触发客户端 0x1415c77a3 / 0x1f8400b 闪退）；GM 赋予的 buff 按角色记录到 `gm-buffs.json`，切换地图/重新进入区域或重新登录后自动重新赋予，直到解除或清除；GM 状态以 `AreaBuffs` 里 GM 来源（`0x474D4252`）的活跃行为准，模块重载后也能找回，不会把 GM buff 误显示为「已赋予 · 游戏」，同名但英文名不同的有效 buff 以中文名（英文名）区分，图标全部补齐（含 5 个技能/辅助宝石图标兜底）。每栏另提供「赋予筛选（N）」按钮：按该栏搜索框当前筛选结果调用 `POST /api/buff_apply_many` 批量赋予（先点一次确认、4 秒内再点执行），跳过 `Id2` 非空的客户端原生行为 buff 与已赋予 buff，并显示可赋予数量。
- 两栏：左「增益 Buff」、右「减益 Buff」，窗口较窄（可用宽度不足 860×布局比例）时自动改为上下排列。
- 每行：操作按钮（赋予/解除/已赋予·游戏）、buff 图标（`/api/icon?k=bv_<BuffVisuals 行号>`）、中文名称、id、`数值生效`/`仅状态`、`增益`/`减益`、当前状态徽章与中文效果说明（名称与说明来自客户端汉化补丁 `BuffDefinitions`；补丁缺说明时回退到 `GrantedStats` + `BuffTemplates` 渲染的中文属性说明）。
- 点击「赋予」→ `POST /api/buff_apply {"id":...}`：立即给当前角色挂上该 buff（数值生效的通过 `PlayerStatSources` 叠加属性，重算后重启属性池）；若该 buff 已由游戏技能/装备/天赋/升华赋予，则服务端返回 `already`，该行按钮为禁用的「已赋予 · 游戏」，不重复赋予；已由 GM 赋予的行在原位置显示「解除」按钮（`POST /api/buff_clear {"id":...}`），点击即可单独解除该 buff。
- 「清除 GM 增益」/「清除 GM 减益」→ 需二次点击确认，`POST /api/buff_clear {"side":"gain"|"loss"}`：只清除 GM 工具赋予的该类 buff，游戏给予的一律保留。
- 每 4 秒自动刷新状态（仅当前页为 buff 页时轮询），赋予/解除/清除后立即刷新；两栏各自分页，每页 50 条，列表底部有「上一页」「第 x/y 页 · 命中 m/t 条」「下一页」。
- 搜索框可用中文、id、首拼（如 `mg`=猛攻）或效果关键字筛选，翻页会回到第 1 页。

### 中文搜索（2.2.0 新增，2.4.0 首拼增强）

- 面板输入框由宿主直接接收键盘消息，没有输入法组合层，中文 IME 无法上屏。**首拼检索**（2.4.0）：所有搜索框都支持中文拼音首字母，如 `md` 查「磨刀石」、`mg` 查「猛攻」、`sd` 查「设定等级」——物品/基底/珠宝/精华/地图/buff 走服务端匹配（`GmBridgePinyin.cs`），指令参考、词缀筛选与 buff 本地筛选走客户端 `PanelPinyin.cs` / 服务端返回的 `py` 字段。
- 需要输入完整中文关键词时，发物品、珠宝、装备基底、指令参考与 buff 页的搜索框旁仍有「粘贴」按钮：先在浏览器/记事本里 `Ctrl+C` 复制中文，再点「粘贴」填入并触发搜索（读取 `IGameServices.Clipboard.GetText()`，自动去除控制字符、折叠空白并截断到 64 字符）。
- 英文 id 可直接键盘输入。

## 页签

| 页签 | 对接接口 | 能力 |
|---|---|---|
| 角色 | `/api/state`、`/api/level`、`/api/gold`、`/api/refund`、`/api/passive`、`/api/atlas`、`/api/reset`、`/api/stat`、`/api/snapshot(s)` | 状态徽标；改等级/金币/点数；重置角色（二次确认）；18 项属性加成逐项编辑；存档快照创建/列表/删除 |
| 发物品 | `/api/catalog/items`、`/api/catalog/inspect`、`/api/catalog/flask_tiers`、`/api/icon`、`/api/item_give` | 分类/子类/关键字搜索；左列表 + 右侧属性说明区（inspect：伤害/攻速/暴击/范围、需求、防御/格挡、堆叠、药剂恢复与充能、技能石类型/等级上限/品质上限、萃取物、说明、风味、词缀）；数量、物品等级、品质、宝石等级、腐化、词缀数、功能词缀；**药剂等阶下拉**（生命/魔力/复合换档位即换基底，功能药剂单档提示）；**按最好的发**（`max=true` + 药剂最高等阶/满品质、装备自动 6 条稀有取最高值、地图 8 条取最高值、技能石满级满品质）；发送到背包 |
| 珠宝 | `/api/catalog/items?cat=珠宝`、`/api/catalog/inspect`、`/api/catalog/mods`、`/api/icon`、`/api/jewel_send` | **顶部切换「普通珠宝 / 星团」与「传奇珠宝」**（默认普通，列表按 kind 过滤）；选中后显示属性说明。普通基底：随机词缀开关；关闭后稀有度 + 手动词缀（`/api/catalog/mods` 按基底词缀库添加/启停/改值/移除，「最高的发」按 T1 最高值发送）；星团基底：主题（随机/none/各主题）、天赋数（0=随机，min–max）、孔数（0–sockets）、瓦尔；传奇珠宝：按定义发送，永恒珠宝可选基石（默认/n 个编号）与种子。数量/物品等级 |
| 装备编辑 | `/api/equipment`、`/api/catalog/mods`、`/api/catalog/bases`、`/api/equip_set` | 装备位列表与同位置多件切换；读取/复制当前 spec；稀有度/物品等级/品质/插槽/**外观颜色（闪箔样式：默认闪箔 + 12 色）**/腐化·镜像·分裂·合成·秽生·退化/六势力/最高值/超范围数值/保留原外观；词缀逐条启停、数值修改、移除、从该基底词缀库添加；复制到背包（原装备保留）或放入空位 |
| 背包管理 | `/api/bag`、`/api/bag_delete`、`/api/bag_clear` | 按背包行分组列出（图标/名称/堆叠/孔数）；单件删除；清空全部（二次确认） |
| 升华 | `/api/ascendancy`、`/api/ascendancy_select`、`/api/ascendancy_revert`、`/api/ascendancy_trial` | 基础职业/当前升华/点数/试炼状态；选择升华；通过单项或全部试炼；回退升华（二次确认） |
| 藏身处 | `/api/hideout`、`/api/hideout_delete`、`/api/hideout_clear`、`/api/hideout_reset` | 当前藏身处摘要；装饰列表逐件删除；清空/重置（均二次确认） |
| 指令 | `/api/run_command` | 输入 `/` 指令并提交（结果见游戏内聊天）；历史记录与常用指令；**内嵌 147 条 Gateway 指令参考**（来源 1.x 指令页）：分类筛选 + 搜索，列表选中后在右侧显示功能说明、用法示例、参数（默认值/范围/可选项），可「填入输入框 / 仅填指令名 / 填入并执行」 |
| 测试木桩 | `/api/damage?seconds=`、`/api/dummy` | 召唤木桩 / 取消召唤 / 清空统计；总伤害、DPS、命中、暴击、持续伤害与五系拆分；逐次命中明细表（1 秒自动刷新）。**与「伤害 DPS」页/悬浮窗分开计数** |
| 增益减益 buff | `/api/buffs`、`/api/buff_apply`、`/api/buff_clear`、`/api/icon` | 左增益、右减益两栏，各自独立搜索（支持中文/首拼如 mg）/分页（每页 50 条，上一页/下一页）与「清除 GM 增益/减益」按钮（二次确认）；每行显示图标、中文名称、id、`数值生效` 徽章、`已赋予 · GM` / `已赋予 · 游戏` 徽章与中文效果；点「赋予」即把该 buff 赋给当前角色（游戏已赋予的不重复赋予并显示禁用按钮），已由 GM 赋予的原位变为「解除」按钮可单独解除；清除只移除 GM 赋予的 buff，游戏技能/装备/天赋/升华赋予的不受影响；4 秒自动刷新，操作后立即刷新 |
| 娱乐挑战（测试） | `/api/challenge/status`、`/api/challenge` | 命运之塔 10 层挑战：开始/中止、同层继续/全新挑战/撤退结算、生成下一层传送门；层数/波次/Boss/难度/大仓库1与2/缓存清理状态；奖励物品列表手动领取（1–6 层通货 + 额外装备，7–9 层 2 选 1，10 层 3 选 2）入大仓库2；标红「一键清空大仓库」 |
| 称号(测试) | 无（纯客户端 Overlay） | 文字/GIF/PNG/JPG 称号开关、预设与自定义文字/颜色/字号、统一透明度、贴合人物头顶血量条（滚轮/缩放模组跟随）与像素微调、图片列表选择/底色去除/可见内容约束（可见高度×最大宽度）、内置 7 张 GIF 自动释放到数据目录 `Client/Mods/.data/gm-bridge-panel/gif/`（旧目录自动迁移）、存放路径完整显示与复制、模板样式称号（测试阶段总开关默认关闭、两张动态背景、可编辑艺术字/字体/字号/颜色/7 种特效）、商城/异界图鉴/君锋镇管理界面/NPC 对话自动隐藏 |
| 设置 | `/api/ping`（经 `/api/state`） | 界面透明度滑块（25%–100%）、**字体大小滑块（60%–160%）**、**界面语言（中文 / EN，顶栏右上角亦有快捷切换）**；显示/隐藏快捷键修改与恢复默认 F8；修改服务端端口；连接/版本/写入/字体状态与路径（均持久化到 `<ModDataDirectory>/panel-settings.json` / 宿主 `keybinds.json`） |

## 2.5.0 暂未迁移（后续版本）

- 传奇珠宝的手动词缀编辑（inspect 已带 spec，当前传奇珠宝按自身定义发送；普通基底、星团与永恒已支持）。
- 手动词缀编辑时使用基底词缀的「等级档位/多选一」筛选；装备页的「复制到背包后立刻在同页选中新件」。
- 离线（角色选择界面）模式：离线背包/藏身处读写（`/api/offline/*`）与离线角色目标切换。
- 暗色/亮色主题切换（面板跟随 LECE Overlay 的 `OverlayColors` 主题色；网页版的中/英切换已在 2.5.0 移植到面板）。
- 服务端 `/api/catalog/items` 的二级/三级装备部位过滤（武器/护甲/饰品/副手及具体部位），当前用关键字与子类搜索替代。

## rawAccess 说明

称号 Overlay 需要 LECE 的 `rawAccess`：`PanelTitle.cs` 只读探测原生 UI 状态（`GetRootControl()` / `Screens.GetPanelControl(Hud)` / `root.NativeHandle → UIManager → modal` 指针）并挂载共享的加载状态钩子（`frame.area_loading_enter/leave`，以及调试用的 `ui.set_visible` 钩子），用于在系统界面、全屏页面与区域加载过场时隐藏称号；不修改游戏逻辑、存档或服务端状态。Waypoint 对 `rawAccess: true` 的模组默认会先询问玩家，安装/升级时选择允许即可。

## 风险告知

- 面板只负责界面，所有修改通过 gm-bridge 后端写入游戏存档且无二次确认；写入前自动快照不保证可恢复，请先自行备份并在测试角色上使用。
- 称号 Overlay 需要 `rawAccess`（只读探测原生 UI 状态，不修改游戏逻辑或存档）；不允许时面板其余功能仍可用。
- 仅限本机回环使用（默认 `127.0.0.1:6125`），请勿将端口暴露到局域网或公网；更新面板 DLL 后需完全退出并重启客户端。

## 约束

- 面板只调用 `gm-bridge` 服务端已有接口；1.x 网页界面保持原样（1.24.0 只新增了独立的 `/api/dps` 接口，不改旧接口行为）。
- 端口改动只影响客户端请求地址，服务端端口仍由 `Mods/Binaries/gm-bridge/settings.json` 的 `port` 决定。
