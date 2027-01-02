# LocalExile-GM-Bridge

LocalExile 的 GM 工具，同一个仓库里有两个模组：

- **gm-bridge（1.39.0）**：服务端起在本机回环 `127.0.0.1:6125` 上的 JSON 接口，外加一个单文件网页界面，用来改角色属性、编辑装备词缀、发物品、清背包与藏身处，每次写存档前自动快照。**1.39.0 更新**：装备编辑新增「外观颜色」（闪箔样式）——网页装备编辑底部按钮行新增紧凑下拉，可选「无（不设置）」「默认闪箔」与 12 种颜色（6 种天界色：Celestial Quartz 天界石英 / Celestial Ruby 天界红宝石 / Celestial Emerald 天界翡翠 / Celestial Aureate 天界金黄 / Celestial Pearl 天界珍珠 / Celestial Amethyst 天界紫水晶；6 种经典色：Amethyst 紫水晶色 / Verdant 翠绿色 / Ruby 红宝石色 / Cobalt 钴蓝色 / Sunset 日落色 / Aureate 金黄色），值对应客户端 `RelicItemEffectVariations` 行号（0 默认闪箔、1–12 颜色），随 `spec.relicStyle` 发送到 `/api/equip_set` 写入装备 `RelicStyle`，`/api/equipment` 读取时回显；网页词缀区删除「花园和野兽词缀」旁冗余的「选择花园/野兽」下拉，添加花园/野兽工艺词缀改为按词缀选择器当前筛选（「花园」/「野兽」）判定类别（复选框仍需勾选）；适配最新版 LocalExile **0.10.0-beta**。**1.38.0 已含**：物品制作新增花园/野兽/忆境词缀与修复——`GET /api/catalog/extras` 返回花园工艺 14 条、野兽工艺 23 条、忆境词缀 1341 条；装备词缀编辑页新增「花园和野兽词缀」开关与类型选择（花园按附魔、野兽按显式词缀发送）、筛选新增「忆境（腐化）」（勾选「已腐化」才可添加）且筛选栏下移独占一行；腐化词缀非双瓦默认限 1 条、双瓦默认限 2 条（「无限词缀」解除）；「拥有 X 个深渊插槽」词缀按装备限制数量（戒指/项链 1，其余 1–2）且禁止重复添加，发送/复制时按数量真实生成深渊孔并相应减少普通孔位，总孔数不超过装备实际孔位数（修复深渊腰带复制失败）；守望之眼词缀编辑改版——默认随机 2 条光环词缀、腐化后随机 3 条并标记已腐化，可手动指定 2/3 条并读取词缀最小/最大范围。1.37.0–1.37.2 已含：「娱乐挑战（测试）· 命运之塔」10 层挑战（小型 Boss 房间苦难之塔；每层 5 波、每波 49 只普通/魔法/稀有怪 + 1 只随机地图等阶 Boss，怪物整场分散生成（碰撞净空校验、每批 10 只分帧下发），清完一波 5 秒后出下一波、未清完 30 秒后也自动出下一波；Boss 池 1–5 层 T1–T6、6 层 T7–T10、7–8 层 T11–T14、9 层 T15–T16、10 层 Pinnacle 名录，6 层起随机增益；1–9 层 Boss 额外生命 +40%–130%，6–10 层 Boss 存活时每 10 秒增援 10 只小兵；每层难度递增；入口传送门、禁传送门卷轴与技能、原地无敌移动取消；每层稀有掉落上限 12 件、只掉通货与自动鉴定的稀有/传奇装备；大仓库1/2 收纳、标红「一键清空大仓库」、「删除命运仓库页」与 `GET/POST /api/stash_tabs` 个人仓库页管理；每层奖励 1–6 层随机 1 种通货 ×20 + 额外 86 物等随机稀有装备（第 N 层至少 N 条 T1/T2 词缀）、7–9 层 2 选 1、10 层 3 选 2，已取消腐化；兼容 necropolis 模组灵柩自动入库；网页与面板新增「娱乐挑战（测试）」页，聊天仅提示层/波与无敌）。1.28.1 已含：网页物品发送页「全局按最好发（满 roll / 最高等级，等同 /item_max）」复选框，开启后所有分类的发送统一携带 `max: true`，勾选状态记在浏览器 `localStorage`（`gm-bridge-give-max`）。**1.28.0 已含**：新增自走施法后端接口 `GET /api/skillbar`（技能栏实时频率/范围/冷却/资源快照）与 `POST /api/autocast`（按各技能原生释放频率/冷却/最大范围与资源自动施放，仅对屏幕可见且在最大范围内的怪物，支持 25–500% 频率倍率与客户端原生长按联动；龙卷射击等服务端直放投射技能由服务端投射物对象显示箭矢特效、不驱动角色动作）。1.27.0 已含：物品发送里的「裂界守卫：…占领的地图」「征服者：…占领的地图」不再发送交易站占位基底，改为生成真实 16 阶地图并附带对应守卫隐式词缀（`MapElderContainsBoss1..4` / `MapConquerorContainsBoss1..4`，可在「地图 · 特殊」搜到并放进地图装置开启）；网页界面全英文化（补全测试木桩页、命令参数字段/选项、清除旗标与词缀选项等译文，EN 下不再残留界面中文）。此前 1.26.2 已含：测试木桩生命值提升至约 100,001 倍基础生命；1.26.1 已含：增益/减益 buff 列表清洗为 1001 条（剔除 DNT/UNUSED/WIP 占位、test/cheat、同名无效重复与全部带客户端原生行为、GM 直接赋予会闪退的条目）；批量赋予 `/api/buff_apply_many`；GM 赋予的 buff 按角色记入 `gm-buffs.json`，换图/重登自动重新赋予，模块热重载后可自动找回；`/api/dps` 支持配置无伤害清零时间（3–120 秒，`POST /api/dps {"action":"config","idleResetSeconds":N}`）。
- **gm-bridge-panel（2.17.0，游戏内面板）**：基于 **LECE（LocalExile Client Extender）** 的原生客户端 ImGui 窗口，不依赖浏览器，在游戏里直接完成角色编辑、发物品/珠宝、装备词缀编辑、背包管理、升华/藏身处、指令、测试木桩、增益减益 buff、实时伤害 DPS 悬浮窗等操作。**2.17.0 更新**：装备编辑页在「插槽」下方新增「外观颜色」下拉（不占整行，不设置 / 默认闪箔 + 12 种天界与经典色，与网页同步），读取装备回显 `spec.relicStyle`、保存/复制时随 `spec.relicStyle` 发送；中英词典增至 2066 条；配合 gm-bridge 1.39.0 并适配最新版 LocalExile 0.10.0-beta（`serverHalf.minVersion` 2.17.0）。**2.16.0 已含**：称号文字上限由 40 字提升到 200 字并新增「粘贴」长文字（空格保留、换行转空格、超屏自动等比缩小）；文字与图片（GIF/PNG/JPG 及模板背景）的 XY 偏移拆分为独立设置（`titleTextOffsetXPx/YPx`、`titleImageOffsetXPx/YPx`，旧版 `titleOffsetXPx/YPx` 自动迁移为两者初值），称号页拆分为「文字位置」「图片位置」两组滑块与各自重置按钮；中英词典 2046 条（2.17.0 增至 2066 条）。**2.15.3 已含**：升级到 LECE 1.9.0 / SDK 1.9.0 构建并同步最新版 LocalExile；娱乐挑战（测试）页新增「删除命运仓库页」按钮（5 秒二次确认）与 necropolis 检测状态；背包管理新增「个人仓库页管理」（添加指定类型仓库页 / 删除任意可见仓库页）；称号模板文字新增 X/Y 偏移滑块与重置按钮；称号原生探测改用 `TryRead` 防悬空指针。2.6.1 已含：模板样式称号（两张动态 GIF 背景 + 红框内可编辑艺术字，支持艺术字体/字号 10–33px/颜色/7 种文字特效/随字号变化的字数上限，模板区总开关默认关闭、测试阶段）；修复并加速称号隐藏，现覆盖系统面板、商城、异界图鉴、君锋镇管理界面、NPC 对话与区域加载过场（约 0.3 秒内隐藏/恢复）；称号 GIF 改存数据目录 `Client/Mods/.data/gm-bridge-panel/gif/` 并有旧目录自动迁移，升级不再清空用户图片；内置 GIF 增至 7 张（含 2 张模板背景）；GIF 后台线程解码去底、文字布局缓存，切换模板不再卡顿/闪动；装备编辑页新增内置编辑开关（默认关闭，关闭时提示使用网页 `127.0.0.1:6125` 编辑）；面板长说明全部自动换行。2.6.0 已含：自走施法页、技能栏面板、称号 4096×4096 大图与 GIF 列表连续切换、整面板「中文 / EN」切换；2.5.0 已含 PNG/JPG/JPEG 称号与贴合血量条；2.4.0 已含文字/GIF 称号、去底色、统一大小与自动隐藏。称号 Overlay 声明 `rawAccess: true`（只读探测 UI 状态与加载状态钩子，不改游戏逻辑/存档），Waypoint 安装时需选择允许。后端调用本机 gm-bridge 1.39.0 的 `/api/*` 接口，需同时安装并启用 gm-bridge。

- 仓库地址：`https://github.com/tutu-5456/LocalExile-GM-Bridge`
- 版本：`gm-bridge` 1.39.0（服务端 + 网页） / `gm-bridge-panel` 2.17.0（游戏内面板）
- 适配：LocalExile `0.10.0-beta`（`compatibleClientVersions` 兼容 `0.7.3-beta` 至 `0.10.0-beta`），客户端 3.29.3c / 3.29.3d，LECE 1.9.0（SDK `>=1.5.0 <2.0.0`，构建使用 SDK 1.9.0）
- 作者：圖圖（面板清单作者为 `Tutu`）
- **前置要求**：游戏内面板必须安装 **LECE**（LocalExile Client Extender）并启用 `gm-bridge` 服务端模组；只用网页版则只需 `gm-bridge`。

## 游戏内面板（gm-bridge-panel 2.17.0）

进入游戏后按 **F8**（默认）或 **Insert** 显示/隐藏主面板；面板「设置」页可改快捷键、界面透明度（25%–100%）和
服务端端口（默认 6125）。首次运行会从系统字体加载中文（等线 / 黑体 / NotoSansSC / 微软雅黑）。

页签：角色（等级/金币/重置点/天赋点/异界点/重置角色/18 项属性加成/存档快照）、发物品（分类搜索、右侧属性说明、
药剂等阶、按最好的发）、珠宝（普通/星团与传奇切换、手动词缀、星团主题/天赋数/孔数/瓦尔、永恒基石与种子）、
装备编辑（词缀启停/改值/移除/添加、状态与势力、复制到背包）、背包管理、升华、藏身处、指令（内嵌 147 条 Gateway
指令参考）、测试木桩（召唤/取消/清空与伤害统计）、**增益减益 buff**（左增益/右减益两栏、独立搜索（中文/首拼）、分页（上一页/下一页）、点击赋予、批量赋予、已赋予行原位「解除」、清除 GM 增益/减益、已赋予标记）、**娱乐挑战（测试）**（10 层命运之塔：开始/中止、同层继续/全新挑战/撤退结算、生成下一层传送门、层数/波次/Boss/奖励物品领取、大仓库1/2 统计与标红「一键清空大仓库」）、**实时伤害设置**。完整页签与接口对照见
[`mods/gm-bridge-panel/README.md`](mods/gm-bridge-panel/README.md)。

**实时伤害 DPS 悬浮窗**：主面板顶栏右侧的「伤害 DPS 窗：开/关」打开，是独立可拖动窗口（位置保存在 `Client/Mods/overlay.ini`），关闭主面板后仍显示，带「重置」「关闭」按钮。2.3.1 起改为**每项独占一行**（标签 + 数值），可显示项目包括实时伤害（5 秒）、平均伤害（DPS）、总伤害、暴击数、命中次数、平均单次伤害、暴击率、持续伤害次数、最高单次伤害、击杀数、目标数、持续时间、距清零时间、伤害类型分布（非零项分行），避免横向堆叠把窗口撑宽；窗口内不再显示「10 秒无伤害清零」「10 秒内未造成伤害…」固定文字。计数与「测试木桩」分开。

**实时伤害设置页（2.3.1 新增）**：开关悬浮窗、立即清零；设置**无伤害清零时间**（3–120 秒，默认 10 秒，滑块松开即调用 `POST /api/dps {"action":"config","idleResetSeconds":N}` 写入服务端 `dps-settings.json`）；勾选需要显示的项目、逐项用调色板设置文字颜色并实时预览，可全部显示/隐藏或恢复默认项目/颜色（保存在 `panel-settings.json` 的 `dpsIdleSeconds`、`dpsShow`、`dpsColors`）。

**娱乐挑战（测试）· 命运之塔页**：测试阶段玩法（页签与网页标题带「（测试）」标记）。10 层挑战，场地为小型 Boss 房间「苦难之塔 / The Tower of Ordeals」，进入后持续清除场地自带原生怪物/Boss/NPC；每层 5 波，每波 49 只普通/魔法/稀有怪 + 1 只随机对应地图等阶 Boss（共 250 只），清完一波 5 秒后生成下一波、未清完 30 秒后也会自动生成下一波；Boss 池：1–5 层 T1–T6，6 层 T7–T10，7–8 层 T11–T14，9 层 T15–T16，10 层 Pinnacle Boss 名录（塑界者/裂界者/希鲁斯/贤主/灼烙总督/吞噬天地/维纳留斯/漠视化身/恐惧化身/恐慌化身）；6 层起 Boss 带随机增益，1–9 层 Boss 生命额外 +40%–130%，6–10 层 Boss 存活期间每 10 秒增援 10 只带随机增益小兵（计入清场）；每层按层数提升怪物生命/伤害难度。点击开始生成入口传送门，进入后入口门关闭、场地内禁止传送门卷轴与传送门技能；原地不动保持无敌、移动取消；全部清空才生成返回藏身处/下一层传送门（两门间距加大）；阵亡可选同层继续/全新挑战（重置为全新第 1 层）/撤退结算。场地内不掉普通/魔法物品（通货除外），稀有/传奇自动鉴定；掉落通货与全部奖励存入「命运之塔大仓库2」，稀有/传奇装备存入「命运之塔大仓库」（24×24 大仓库页）；进塔/全新挑战/标红「一键清空大仓库」同时清空两个大仓库。每层通关生成奖励物品（手动点选领取）：1–6 层每层随机 1 种通货（锐变/改造/剥离/点金/重铸/富豪/链接/幻色/神圣）20 个 + 1 件 86 物等 6 词缀随机稀有装备（第 N 层保证至少 N 条 T1/T2 数值词缀）；7–9 层 2 件 86 物等 6 词缀随机词缀装备选 1 件（已取消腐化）；第 10 层 3 件选 2 件。聊天只提示「第 X 层 · 第 Y/Z 波」与无敌，开始仅提示「挑战开始，请进入传送门」。

**称号(测试)页（2.4.0 新增，2.5.0 增强，2.6.1 扩展，2.16.0 增强）**：用 LECE 客户端 Overlay 在角色头顶绘制 DNF 风格称号（只在本机画面可见，不改游戏原生名牌、聊天名或存档）。支持文字称号（预设与自定义文字、颜色、字号；2.16.0 起上限 200 字并支持「粘贴」长文字，超屏自动等比缩小）与图片称号（GIF87a/89a 动画：透明/多帧/隔行，上限 4096×4096、240 帧、32 MB；PNG / JPG / JPEG 静态图，上限 4096×4096、32 MB），文字与图片可分别开关、共用透明度滑块（5%–100%）。**2.5.0 起称号底边贴合角色头顶血量条**：用角色 Render 身高（约 191.5 世界单位）实时投影，标准位在血条上沿上方 13 px（`titleBarStandardPx=23`），滚轮缩放或安装缩放模组时仍自动保持；「竖直微调 Y」「水平偏移 X」为相对血条上沿的像素微调（2.16.0 起文字与图片分别独立偏移），也可关闭贴合退回固定屏幕像素模式。图片自动去除纯色边缘底色（可关），并按「可见高度 × 最大宽度」约束框等比缩放：先裁出可见内容、忽略透明留白，切换不同图片时显示大小/位置一致；文字+图片同显时画面底边贴合文字上方。**内置 7 张 GIF**（5 张称号 GIF：`1755946390-…`、`1755946515-…`、`1758284992-…`、`169381414499520.gif`、`R-C.gif`；2 张模板背景：`template-crimson.gif`、`template-abyss.gif`）已编译进面板 DLL，首次启动自动释放到数据目录 `Client/Mods/.data/gm-bridge-panel/gif/`（旧 `Client/Mods/gm-bridge-panel/gif/` 的图片启动时自动复制迁移）；页面「读取 GIF 列表」可点选 `.gif/.png/.jpg/.jpeg`，也可自行放入图片后刷新，「gif/」存放路径完整显示并带「复制路径」按钮。打开背包/仓库/天赋树/设置/角色面板等系统界面、全屏页面（商城、异界图鉴、君锋镇总览等）、NPC 对话、HUD 隐藏与区域加载过场时自动隐藏称号（快速探测约 0.3 秒内隐藏/恢复）。2.6.1 新增**模板样式称号**：两张动态背景上可在红框内编辑单行艺术字，可选 12 种字体、字号 10–33px、颜色与 7 种文字特效（字数上限随字号变化）；模板区总开关默认关闭（测试阶段），打开后才显示编辑控件与「显示模板称号」。

**界面语言切换（2.5.0 新增）**：主窗口顶栏右上角有 `中文` / `EN` 两个小按钮（当前语言前带 `●`），「设置」页同步显示；切换后整个面板的标题、页签、说明、按钮、标签、下拉项与提示都变为英文（内置 2000+ 条翻译词典，保留 ImGui 控件 ID；服务端返回的物品名、词缀、角色名等游戏数据保持原文）。选择保存在 `panel-settings.json` 的 `lang`（`"zh"` 默认 / `"en"`）。

**增益减益 buff 页（与网页同规则）**：左「增益 Buff」、右「减益 Buff」两栏，各带搜索框、分页与「清除 GM 增益/减益」「赋予筛选（N）」按钮；每行显示操作按钮、图标、中文名称、id、`数值生效` 徽章、`已赋予 · GM` / `已赋予 · 游戏` 徽章与中文效果说明（来自客户端汉化补丁）。列表已清洗为 1001 条（增益 680 / 减益 321），带客户端原生行为、GM 直接赋予会闪退的条目已隐藏。点「赋予」立即生效并原位变为「解除」可单条解除；「赋予筛选」按当前搜索框结果批量赋予（先点一次确认、4 秒内再点执行，跳过已赋予）；两栏底部「上一页 / 下一页」翻页（每页 50 条）。GM 赋予的 buff 按角色记录到 `gm-buffs.json`，切换地图/重进区域/重新登录后自动恢复，模块热重载后也能从区域 buff 自动找回。

**4K / 高 DPI 与中文搜索**：字号改为未缩放像素（`17 × 字体比例`），布局缩放封顶 2.0、窗口初始尺寸按显示器像素钳制，修复高分辨率下字体过大与显示不全；「设置 → 界面外观」有字体大小滑块（60%–160%，默认 100%）。所有搜索框支持**拼音首字母**（`md`=磨刀石、`mg`=猛攻、`sd`=设定等级），完整中文仍可先在别处 `Ctrl+C` 复制，再点搜索框旁的「粘贴」按钮填入。

> **清单与 LECE 说明**：`mod.json` 的 `name` / `description` 已汉化为「GM 桥 · 游戏内面板」与中文功能简介，并写明需 LECE 与 gm-bridge；`nativeClient.required = true`。Waypoint 列表与详情页均可正常显示中文。若游戏内 LECE 的 Mod Configuration Menu 因宿主默认字体不含中文字形出现乱码，不影响面板窗口内显示（面板自带中文字体）与 F8 快捷键使用。
>
> **依赖说明**：面板本身 `mod.json` 的 `depends` 只写 `["Game"]`（客户端 DLL 的加载依赖）；Waypoint 安装时“一并安装 gm-bridge”的提示来自仓库索引 `mods.json` 的 `"depends": ["Game", "gm-bridge"]`。
>
> **rawAccess 说明**：面板的「称号」Overlay 通过 `rawAccess: true` 只读读取原生 UI 状态（UIManager modal 指针、HUD 可见性）并挂载共享的区域加载状态钩子，用于在全屏界面/加载过场时隐藏称号；不修改游戏逻辑或存档。Waypoint 安装/升级时会弹出允许 rawAccess 的确认，请选择允许；若不允许，面板其余功能仍可使用，但称号 Overlay 的原生隐藏判断不可用。

## 安装

### 一、用 Waypoint（推荐）

本仓库的两个模组在 Waypoint 里有两条安装途径：

**A. 网页版 gm-bridge：从社区模组列表直接装**

Waypoint 的 **Mods → Browse** 社区模组列表里已收录 **GM 外置修改器桥（gm-bridge）**，直接点 **Install** 即可，无需添加地址。装好后浏览器打开 `http://127.0.0.1:6125/` 使用网页界面。

**B. 内置面板 gm-bridge-panel（或想一次装好两个模组）：添加自定义仓库地址**

内置面板声明了 `rawAccess: true`（称号 Overlay 需只读探测原生 UI），不在社区模组列表中，需要把本仓库作为自定义地址添加：

1. 打开 Waypoint → **Mods** → **Browse**；
2. 点右上角 **⋮** → **Add repository by URL**（添加仓库 / 自定义地址），填
   `https://github.com/tutu-5456/LocalExile-GM-Bridge`；
3. 会出现一次信任警告——这是自己加的源都会有的提示，确认即可；
4. 列表里出现 **GM 外置修改器桥**（1.39.0）与 **GM 桥 · 游戏内面板**（2.17.0）：
   - 装内置面板：点 **GM 桥 · 游戏内面板** 的 **Install**。面板在 `mods.json` 中依赖 gm-bridge，Waypoint（开启高级模组界面时）会
     提示一并安装 **GM 外置修改器桥**；也可以先装 **GM 外置修改器桥** 再装面板。需要本机已安装 **LECE**。
   - 只装网页版：点 **GM 外置修改器桥** 的 **Install** 即可（已从社区列表装过时是同一个模组，不会重复安装）。
   - 之后有新版本会显示 **Update**。

> 内置面板与网页版的关系：网页版 `gm-bridge` = 服务端 + 单文件网页界面；内置面板 `gm-bridge-panel` = 游戏内窗口（LECE 原生客户端模组），它只调用 gm-bridge 的 `/api/*` 接口，因此必须先有并启用 gm-bridge。两个模组可以同时使用。

有已发布稳定版（非草稿、非预发布）时，Waypoint 会直接下载对应 Release 资产 `<id>-<version>.zip`
（`gm-bridge-1.39.0.zip` / `gm-bridge-panel-2.17.0.zip`）；没有 Release 的模组才会拉仓库源码并要求本地构建。
仓库本身仍是同布局源码：`mods/<id>/` + `mods.json`。Waypoint 不接受超过 2000 个文件的模组，所以**仓库里不放散图**：
物品图标是单个 `mods/gm-bridge/icons/icons.pak`（内容即 zip，改后缀是因为包里禁止出现 `.zip`；键表 `icons/map.json`）。
游戏内面板是双半模组：Waypoint 把服务端小桩装到 `Mods/Binaries/gm-bridge-panel/`，把 LECE 客户端 DLL 装到
`Client/Mods/gm-bridge-panel/`；本机需要已安装 LECE。

> 注意：官方 `LocalExile/LocalExile-Mods` 仓库仍不收录这两个模组（见文末「社区模组与官方仓库」）；网页版已由社区模组列表收录，内置面板需按上面 **B** 的步骤添加本仓库地址。

### 二、手动装

- **只装网页版**：从 Releases 下载 `gm-bridge-<version>.zip`，把**里面的文件**（`mod.json` 在这一层，外面没有
  套文件夹）解压到 `<LocalExile 检出>/Mods/Binaries/gm-bridge/`。
- **一次装齐游戏内面板（推荐手动方式）**：下载 `gm-bridge-panel-2.17.0-manual.zip`，直接解压到 `<LocalExile 检出>` 根目录。
  包里已按目录放好：`Mods/Binaries/gm-bridge/`（1.39.0 后端）、`Mods/Binaries/gm-bridge-panel/`（面板服务端小桩）、
  `Client/Mods/gm-bridge-panel/`（LECE 客户端面板 DLL）。需要本机已装好 LECE。
- **单独更新面板**：下载 `gm-bridge-panel-2.17.0.zip`，把 `gm-bridge-panel.Client.dll` 与 `mod.json` 放进
  `Client/Mods/gm-bridge-panel/`，把 `gm-bridge-panel.dll` 与 `mod.json` 放进 `Mods/Binaries/gm-bridge-panel/`。
  首次启动会自动把内置的 7 张 GIF 释放到数据目录 `Client/Mods/.data/gm-bridge-panel/gif/`（已存在的文件不会覆盖，旧 `Client/Mods/gm-bridge-panel/gif/` 的图片会自动复制迁移）。

网关会自动热载服务端模组（面板客户端 DLL 在下次启动游戏时由 LECE 加载）；改过端口等设置后 `/mod_reload gm-bridge`。

### 三、从源码构建

在仓库根目录：

```bash
# 需要一个 LocalExile 源码检出；默认取本仓库旁边的 ../LocalExile
python tools/build_release.py --build --checkout ../LocalExile

# 游戏内面板（LECE SDK 包从 LocalExile/ClientExtender 的 1.9.0 release 取 .nupkg 放到一个目录）
python tools/build_panel_release.py --build --checkout ../LocalExile \
  --sdk-feed <含 LocalExile.Client.Sdk.1.9.0.nupkg 的目录> --backend-zip out/gm-bridge-1.39.0.zip
```

构建会把服务端模组写进那个检出的 `Mods/Binaries/<id>/`（运行中的网关随即热载），发布包生成在 `out/`。

## 使用

### 网页界面（gm-bridge 1.39.0）

装好后在浏览器打开 `http://127.0.0.1:6125/`（端口可在设置里改）。界面右上角有 **中文 / EN** 开关（选中的语言记在
`localStorage`）。切到 EN 时，界面文案、物品与词缀名、词缀说明、物品说明与风味文本都会换成客户端自己的英文原文；
游戏数据那几行仍会在下面用灰色小字保留中文原名，方便对着游戏里的汉化找东西。切语言会重新加载一次页面。
没有汉化补丁（`i18n/` 目录）时两种语言显示的都是英文原文。

物品发送：`POST /api/item_give` 支持把「裂界守卫/征服者：…占领的地图」这类 TradeProxy 占领地图代理基底转成真实 16 阶地图 + 守卫隐式词缀发出（`/api/catalog/items?q=裂界守卫&cat=地图` 可在「地图 · 特殊」搜到，共 8 条：4 裂界守卫 + 4 征服者）。

娱乐挑战（测试）：`GET /api/challenge/status` 返回挑战状态（层数/波次/Boss/难度/大仓库1/2 统计/奖励物品/缓存清理等）；`POST /api/challenge` 动作 `start`（生成入口传送门）、`stop`、`next`、`continue`、`restart`（全新挑战=重置为全新第 1 层）、`retreat`、`reward`（`{"action":"reward","floor":N,"choice":"..."}` 手动领取奖励物品，层数兼容数字与字符串）、`clearstash`（一键清空两个大仓库）。

物品制作词缀：`GET /api/catalog/extras` 返回花园工艺 14 条、野兽工艺 23 条、忆境词缀 1341 条；`GET /api/catalog/mods` 对装备基底返回 `abyssSocketMax`，深渊插槽词缀行带 `abyssSocket`/`abyssMax`；`GET /api/catalog/unique_mods?cat=珠宝` 与 `/api/catalog/inspect` 返回守望之眼 87 条光环词缀的 `aura`/`auraZh` 与 17 个光环列表（`auras`）；`POST /api/jewel_send` 对守望之眼支持 `corrupted`（默认随机 2 条光环词缀 / 腐化 3 条）与 `watcherManual`（手动 0–2 / 腐化 0–3 条）。

物品发送页「查找物品」上方新增 **全局按最好发（满 roll / 最高等级，等同 /item_max）** 复选框：勾选后所有分类的发送都会带 `max: true`（装备词缀取最高值、技能石默认最高等级等），勾选状态保存在浏览器 `localStorage`（`gm-bridge-give-max`），刷新后保持。

实时 DPS 接口：`GET /api/dps`（返回 JSON：`dps` 战斗平均、`recentDps` 5 秒滑窗、`total`、`hits`、`dots`、`criticalHits`、`byType`、`elapsedSeconds`、`resetInSeconds`、`idleResetSeconds` 等；连续无伤害达到清零秒数后 `active:false` 并清零）；`POST /api/dps {"action":"reset"}` 清零；`POST /api/dps {"action":"config","idleResetSeconds":N}` 设置无伤害清零时间（3–120 秒，默认 10 秒，保存到 `dps-settings.json`）。它与木桩的 `/api/damage` 分开计数。

增益/减益 Buff 接口（网页与面板 buff 页使用）：`GET /api/buffs`（返回清洗后的全部 buff：`id`、`name` 中文名、`nameEn` 英文名、`icon`、`effect` 中文说明、`effectEn` 英文说明、`py` 拼音首字母、`native`、是否已赋予 `gm`/`game`，可带 `q=`、`side=gain|loss`）、`POST /api/buff_apply {"id":"onslaught","seconds":0}`、`POST /api/buff_apply_many {"side":"gain|loss","q":"..."}`（按当前筛选批量赋予，跳过原生行为与已赋予）、`POST /api/buff_clear {"side":"gain|loss|all"}` 或 `{"id":...}`（单条解除）。GM 赋予的 buff 用独立来源，游戏已赋予的不重复赋予，清除只删 GM 赋予的。物品/基底/珠宝/buff 等搜索支持中文与首拼（`q=md` 查磨刀石）。

### 游戏内面板（gm-bridge-panel 2.17.0）

**怎么用（快速上手）**

1. 装好 **LECE**（LocalExile Client Extender 1.9.0）与 **gm-bridge** 1.39.0 服务端模组（面板只调用 gm-bridge 的 `/api/*`，两者缺一不可；Waypoint 装面板时会提示一并装 gm-bridge）。
2. 安装面板：Waypoint 添加本仓库自定义地址（见「安装 → 一、B」）后点 **GM 桥 · 游戏内面板** 的 Install；或解压 `gm-bridge-panel-2.17.0-manual.zip` 到 LocalExile 根目录。
3. 启动游戏并登录角色（gm-bridge 随网关运行，日志出现 `GM 桥已就绪`）；面板客户端 DLL 由 LECE 在客户端启动时加载。
4. 按 **F8**（默认；可在面板「设置」页改键）或 LECE 默认的 **Insert** 显示/隐藏主面板。Waypoint 安装/升级若询问是否允许 `rawAccess`，请选允许（否则称号 Overlay 的原生隐藏判断不可用）。
5. 左侧选页签操作，例如：
   - **发物品**：选分类 → 搜索/选中物品 → 填数量、物品等级、品质等 → 「发送到背包」。
   - **装备编辑**：先打开页顶的内置编辑开关（默认关闭）→ 刷新装备 → 选装备位 → 改基底、词缀、状态或「外观颜色」→「复制到背包」或放入空位。
   - **实时伤害 DPS 悬浮窗**：点主面板顶栏的「伤害 DPS 窗：开/关」；「实时伤害设置」页可设清零时间、显示项目与颜色。
   - **增益减益 buff / 测试木桩 / 自走施法 / 称号 / 娱乐挑战（测试）**：按各页按钮操作；称号从数据目录 `gif/` 读图。
6. 面板与网页版可同时使用（同一后端 `127.0.0.1:6125`，网页界面在浏览器打开）；面板「设置」页可改连接端口与界面透明度、字体大小、语言（中文 / EN）。
7. 更新与排查：面板 DLL 更新后需完全退出并重开游戏客户端才加载新版本；gm-bridge 服务端更新由网关热载。打不开时检查 LECE 是否已装（`logs/nativemods-shim.log` 有面板加载行）、gm-bridge 是否在运行、面板端口是否与服务端 `settings.json` 的 `port` 一致（默认 6125）。

**功能细节**

- 进入游戏后按 **F8**（默认快捷键，可在面板「设置」页点「修改快捷键」后按下新键，宿主保存到
  `Client/Mods/keybinds.json`）或 LECE 的 **Insert** 显示/隐藏。
- 需要 **LECE** 与 `gm-bridge` 1.39.0 服务端模组正在运行（默认 `127.0.0.1:6125`）；面板「设置」页可改端口并重连。
- 「设置」页的界面透明度（25%–100%）、字体大小（60%–160%）、端口与 DPS 悬浮窗开关保存在 `<ModDataDirectory>/panel-settings.json`（`opacityPct`、`fontScalePct`/`fontScale`、`port`、`dpsOverlay`）；「实时伤害设置」页另存 `dpsIdleSeconds`、`dpsShow`、`dpsColors`。
- 中文搜索：各搜索框支持拼音首字母（`md`=磨刀石、`mg`=猛攻）；完整中文仍可用旁侧「粘贴」按钮（面板输入框没有输入法组合层，复制中文关键词后点粘贴即可）。
- 称号页（2.6.1，2.16.0 增强）：GIF/图片存放在数据目录 `Client/Mods/.data/gm-bridge-panel/gif/`（升级保留；旧 `Client/Mods/gm-bridge-panel/gif/` 的图片启动时自动复制迁移）；新增模板样式称号区块，测试阶段总开关默认关闭，打开后可编辑两张动态背景上的艺术字与 7 种特效；打开商城、异界图鉴、君锋镇管理界面、NPC 对话、系统界面或加载过场时称号自动隐藏。
- 装备编辑页（2.6.1）：内置编辑开关默认关闭，关闭时提示使用网页 `http://127.0.0.1:6125/` 编辑装备，打开后才显示原有内置编辑功能。
- 娱乐挑战（测试）页：10 层命运之塔（苦难之塔小型 Boss 房间，每层 5 波 × 49 只怪 + 1 只地图等阶 Boss，清完 5 秒/未清完 30 秒下一波；Boss 池与 1–9 层额外生命 +40%–130%、6 层起随机增益与 6–10 层每 10 秒 10 只增援；1–6 层每层随机 1 种通货 ×20 + 1 件随机稀有装备、7–9 层 2 选 1、10 层 3 选 2，全部入「命运之塔大仓库2」；掉落通货入大仓库2、稀有/传奇入大仓库；标红「一键清空大仓库」同时清空两个大仓库、新增「删除命运仓库页」按钮；怪物整场分散生成、每层稀有掉落上限 12；背包管理支持添加/删除仓库页；聊天仅提示层/波与无敌）。
- 其余说明与限制（尚未迁移的网页版功能等）见 [`mods/gm-bridge-panel/README.md`](mods/gm-bridge-panel/README.md)。

### 增益 / 减益 Buff（gm-bridge 1.39.0 网页 + 面板 2.17.0）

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
git tag gm-bridge-v1.39.0 && git push origin gm-bridge-v1.39.0
```

`.github/workflows/release.yml` 会在推 `gm-bridge-v*` tag 时克隆 LocalExile、构建并**直接发布** release（说明取自
`RELEASE_NOTES-gm-bridge.md`），Waypoint 随后即可拉取资产。

**gm-bridge-panel（游戏内面板）**：

```bash
# 1. 改 mods/gm-bridge-panel/mod.json 和 mods.json 里 gm-bridge-panel 的 version，以及 tools/build_panel_release.py 的说明
# 2. 打 tag 并推送；工作流会自动构建并直接发布（非草稿）
git add -A && git commit -m "feat(gm-bridge-panel): ..." && git push
git tag gm-bridge-panel-v2.17.0 && git push origin gm-bridge-panel-v2.17.0
```

`.github/workflows/panel-release.yml` 会克隆 LocalExile、下载并校验 LECE SDK 1.9.0 的 `.nupkg`、构建服务端小桩与
客户端 DLL，发布 `gm-bridge-panel-<version>.zip`（Waypoint 双半包）与 `gm-bridge-panel-<version>-manual.zip`
（含 gm-bridge 1.39.0 后端的一次解压包）。发布面板前需先发布对应的 `gm-bridge-v<backend>` release（手动一次包要下载它）。

## 目录

```
mods.json                      仓库索引，Waypoint 的 Browse 读它（列出 gm-bridge 1.39.0 与 gm-bridge-panel 2.17.0）
RELEASE_NOTES-gm-bridge.md     gm-bridge release 的发布说明（release.yml 用它做 --notes-file）
mods/Directory.Build.props     模组项目的构建属性（LocalExileRoot / 输出到 Mods/Binaries）
mods/gm-bridge/                服务端模组（1.39.0）
  mod.json  settings.json  README.md  icon.png
  *.cs                         服务端源码（共享层；GmBridgeDps.cs = 独立的实时 DPS 统计）
  gm-bridge.html               单文件网页界面
  Server/gm-bridge.csproj      服务端项目
  i18n/                        汉化数据（物品名/词缀/风味/说明，zh-buffs.json = 1579 条 buff 中文名/说明）
  GmBridgePinyin.cs            中文拼音首字母检索表（U+4E00–U+9FFF，pinyin-data 生成）
  icons/                       物品与 buff 图标（icons.pak，5413 项，256 色调色板压缩）
mods/gm-bridge-panel/          2.17.0 游戏内面板（双半模组）
  mod.json                     2.17.0 清单（name: GM 桥 · 游戏内面板；depends: Game；nativeClient.required: true；Waypoint 依赖见 mods.json）
  README.md                    面板功能/接口对照/未迁移项
  Server/gm-bridge-panel.csproj + GmBridgePanelHost.cs   服务端小桩（空 IMod，仅为满足双半包）
  Client/GmBridgePanel.Client.csproj + *.cs               LECE ImGui 面板源码（PanelDps.cs = 伤害 DPS 悬浮窗，PanelDpsSettings.cs = 实时伤害设置页，PanelBuff.cs = 增益减益 buff，PanelAutoCast.cs + NativeKeyInput.cs = 自走施法页与系统级按键长按，PanelPinyin.cs = 本地首拼检索，PanelText.cs + LocalizedOverlayDraw.cs = 界面中/英词典与绘制代理）
  Client/PanelTitle.cs + GifDecoder.cs + RasterImageDecoder.cs  称号 Overlay 页与纯 C# GIF/PNG/GDI+ JPEG 解码器（自动去底色、可见内容约束框、贴合血量条）
  GmBridgeSkillBar.cs / GmBridgeAutoCast*.cs（gm-bridge）            技能栏快照与自走施法驱动
  GmBridgeChallenge.cs（gm-bridge）                                  娱乐挑战（测试）· 命运之塔（10 层挑战、波次/Boss、掉落与大仓库、奖励物品）
  Client/PanelChallenge.cs（gm-bridge-panel）                       娱乐挑战（测试）页（状态、按钮、奖励领取、一键清空大仓库）
  gif/                                                    随发布内置的 7 张 GIF（5 张称号 + 2 张模板背景，作为 EmbeddedResource 编译进面板 DLL，不含测试图）
tools/build_release.py         打 gm-bridge 扁平发布包 + sha256
tools/build_panel_release.py   构建面板双半 + 打 gm-bridge-panel 发布包/手动一次包 + 说明
```

图标是原始 PNG 降到 256 色（保留 alpha）的结果，实测画质在列表尺寸下看不出差别；想要原始画质，用检出里的
`Mods/Source/gm-bridge/icons/` 整目录覆盖后重新打包即可（仓库会到 ~80 MB）。

## 社区模组与官方仓库

- **官方 `LocalExile/LocalExile-Mods` 仓库**：不收录。其 `AGENTS.md` 明文禁止 mod 起本地 HTTP/TCP 监听或托管浏览器界面
  （"No embedded web servers or listening sockets"），并把独立编辑器/网页 UI 归给 Waypoint 而不属于 mod；本工具是
  「本机回环网页桥 + 游戏内面板」，因此不提交官方仓库。
- **社区模组列表（Waypoint Browse 的社区目录）**：网页版 **gm-bridge** 已被收录（社区目录自动发现带 `localexile-mod` topic、
  采用 `mods.json` + `mods/<id>` 布局并提供 `<id>-v<version>` 标签与资产包的仓库）。在 Waypoint 的社区列表里可直接安装
  **GM 外置修改器桥**。
- **内置面板 gm-bridge-panel**：因为 `rawAccess: true` 不在社区目录的收录范围内，不会出现在社区列表里；需要按上面
  「添加自定义仓库地址」的步骤添加 `https://github.com/tutu-5456/LocalExile-GM-Bridge` 后安装。

## English

Two mods live in this repository for [LocalExile](https://github.com/LocalExile/LocalExile) `0.10.0-beta`
(also listed for `0.7.3-beta`–`0.10.0-beta`; clients 3.29.3c / 3.29.3d, LECE 1.9.0, SDK `>=1.5.0 <2.0.0`):

- **gm-bridge 1.39.0**: a loopback JSON API (`127.0.0.1:6125`) plus a single-file web UI for character stats, item
  affixes, spawning items, clearing inventory/hideout, ascendancy points, with an automatic save snapshot before every
  write. New in 1.39.0: an appearance colour (foil style) option for the equipment editor — a compact dropdown on the
  web editor's bottom button row with None / Default foil plus 12 colours (Celestial Quartz, Celestial Ruby, Celestial
  Emerald, Celestial Aureate, Celestial Pearl, Celestial Amethyst, Amethyst, Verdant, Ruby, Cobalt, Sunset, Aureate),
  stored as `spec.relicStyle` (RelicItemEffectVariations rows 0-12: 0 default foil, 1-12 colours), written to the item's
  `RelicStyle` by `POST /api/equip_set` and returned by `GET /api/equipment`; the redundant "select Harvest/Beast"
  dropdown beside the "Harvest and Beastcraft affixes" checkbox is removed (that category is now taken from the affix
  picker's current Harvest/Beast filter); compatibility with LocalExile 0.10.0-beta. It includes 1.38.0's: Harvest / Beastcraft / Synthesis affix pools via `GET /api/catalog/extras` (14 / 23 / 1341 mods)
  with a "Harvest and Beastcraft affixes" toggle and type selector, a separate Synthesis (corrupted) filter that
  requires the corrupted state, corruption limits of 1 non-double-vaal and 2 double-vaal mods (unlimited with the
  unlimited-affixes toggle); the "Has X Abyssal Socket(s)" implicit now caps at 1 for rings/amulets and 1-2 for other
  gear, rejects duplicates, and actually generates that many abyssal sockets while reducing ordinary sockets so the
  total never exceeds the base's socket capacity (also fixes copying abyssal belts); Watcher's Eye editing now rolls 2
  aura mods by default, 3 when corrupted, or a manual 2 / 3 selection with min-max ranges, exposed through
  `GET /api/catalog/unique_mods`, `/api/catalog/inspect` and `POST /api/jewel_send` (`corrupted`, `watcherManual`).
  It includes 1.37.0-1.37.2's **Fun Challenge (Test) - Fortune Tower** mode (10 floors in the small boss room The
  Tower of Ordeals; 5 waves per floor, each wave 49 normal/magic/rare monsters plus 1 random map-tier boss, scattered
  spawns with collision clearance and staggered batches, the next wave after 5 seconds when cleared or a 30-second
  timeout; boss pools T1-T6 / T7-T10 / T11-T14 / T15-T16 / Pinnacle bosses on floor 10, random boss buffs from floor 6,
  +40%-130% extra boss life on floors 1-9, 10 buffed minions every 10 seconds while a floor 6-10 boss lives, per-floor
  scaling; entry portal, blocked portal scrolls and skills, move-to-cancel invulnerability, wider exit portals; drops
  limited to currency plus auto-identified rare/unique items with a cap of 12 rares per floor; currency drops and all
  rewards go to the 24x24 "Fortune Tower Big Stash 2" while rare/unique equipment goes to "Fortune Tower Big Stash";
  both stashes clear on entry, new challenge or the red "Clear big stashes" button, plus "Delete Fortune stash tab" and
  `GET/POST /api/stash_tabs` tab management; floors 1-6 give 1 random currency x20 plus 1 extra item-level-86 6-affix
  rare item per floor, floors 7-9 offer 2 affixed items to pick 1, floor 10 offers 3 to pick 2, corruption removed;
  Necropolis coffins are stored in the Coffin Locker when that mod is installed; chat only announces floor/wave and
  invulnerability). It also keeps 1.28.1's global "send everything at its best" checkbox, 1.28.0's `/api/skillbar` and
  `/api/autocast` server-side auto-casting, 1.27.0's real tier-16 occupied maps with guardian implicits, the fully
  English web UI, curated 1001 buffs, `/api/dps` idle-reset configuration, 100,001x test dummy life and the 147 Gateway
  commands.
- **gm-bridge-panel 2.17.0**: an in-game ImGui panel built on LECE (LocalExile Client Extender), built with LECE 1.9.0 /
  SDK 1.9.0. New in 2.17.0: an "Appearance colour" dropdown (None / Default foil plus the same 12 foil colours) below
  the Sockets field of the equipment editor, read back from `spec.relicStyle` and sent with `spec.relicStyle` when
  saving or duplicating; the Chinese/English dictionary grows to 2066 entries; compatibility with LocalExile
  0.10.0-beta and the gm-bridge 1.39.0 backend (`serverHalf.minVersion` 2.17.0). 2.16.0 added the 200-character title
  limit with a "Paste" button, separate X/Y pixel offsets for title text and title images
  (`titleTextOffsetXPx/YPx`, `titleImageOffsetXPx/YPx`) with separate Text/Image position controls, and a 2046-entry
  dictionary. It includes 2.15.3's LECE 1.9.0 / SDK 1.9.0 rebuild
  against the latest LocalExile checkout, the "Delete Fortune stash tab" button and Necropolis status on the challenge
  page, personal stash-tab management in the bag page, template-title X/Y offset sliders and hardened native title
  probes (`TryRead`). It carries over 2.6.1's template-style titles in a test-phase section that is off by default
  (two bundled animated GIF backgrounds, editable single-line art text, 12 fonts, 10-33px size, 7 effects, per-size
  character limits), fast title hiding over system panels, shop, atlas, Kingsmarch town overview, NPC dialogue and
  loading screens (about 0.3 s), title GIFs in the data directory with automatic migration, background GIF decoding
  and cached text layout, the default-off built-in equipment editor switch, wrapped long notes and the 中文 / EN
  switch; 2.6.0's auto-cast page, 4096x4096 titles, staying-open GIF list and whole-panel 中文 / EN switch; 2.5.0's
  PNG/JPG/JPEG titles and life-bar-snapped anchoring; and 2.4.0's animated GIF titles, background removal, size
  normalization and auto-hiding. The manifest requires LECE and gm-bridge 1.39.0 and declares `rawAccess: true` (allow
  it when Waypoint asks). Toggle the panel with **F8** (or Insert) in game.

Install with Waypoint: the web-only **gm-bridge** is now listed in Waypoint's community mod list (install it directly,
no URL needed). The in-game panel declares `rawAccess: true` and is not eligible for the community list, so add this
repository as a custom source: **Mods → Browse → ⋮ → add repository by URL** →
`https://github.com/tutu-5456/LocalExile-GM-Bridge`, then install **GM 桥 · 游戏内面板** (Waypoint offers its required
**GM 外置修改器桥** dependency too) — or just **GM 外置修改器桥** for the web UI. Releases: `gm-bridge-v1.39.0` /
`gm-bridge-1.39.0.zip` and `gm-bridge-panel-v2.17.0` / `gm-bridge-panel-2.17.0.zip` (Waypoint dual-side package) or
`gm-bridge-panel-2.17.0-manual.zip` (extract at the LocalExile checkout root; includes the 1.39.0 backend). The panel
needs LECE installed on the client. It is not submitted to the official `LocalExile-Mods` repository: that repository
forbids mods hosting local listening sockets or browser UIs, which is what the gm-bridge backend is.
## 免责

只在本机使用；接口不对局域网开放。改存档前请自行备份，脚本已尽量自动快照但不保证。
