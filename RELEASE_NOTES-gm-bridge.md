gm-bridge 1.39.1

- 模组说明改为中英双语并精简（中文说明在前、英文说明在后），内容为功能介绍、使用说明与风险告知。
- 使用说明补充内置面板安装方式：在 Waypoint 添加自定义仓库地址 `https://github.com/tutu-5456/LocalExile-GM-Bridge`（Mods → Browse → 右上角 ⋮ → Add repository by URL）后再安装；网页版已在 Waypoint 社区模组列表，可直接安装。
- 无功能改动；仅同步模组说明、文档与配套版本号（面板 2.17.1）。

gm-bridge 1.39.1 (English)

- Mod descriptions are now bilingual (Chinese first, then English) and concise, covering features, usage and a risk notice.
- Usage notes now explain how to install the in-game panel via a custom Waypoint repository: add `https://github.com/tutu-5456/LocalExile-GM-Bridge` in Waypoint (Mods → Browse → top-right ⋮ → Add repository by URL), then install; the web version is listed in Waypoint's community mod list and can be installed directly.
- No gameplay changes; documentation, descriptions and version numbers only (panel 2.17.1).

gm-bridge 1.39.0

- **装备编辑 · 外观颜色（闪箔样式）**：网页装备编辑底部按钮行新增紧凑下拉「外观颜色」，可选「无（不设置）」「默认闪箔」以及 12 种颜色——6 种天界色（Celestial Quartz 天界石英 / Celestial Ruby 天界红宝石 / Celestial Emerald 天界翡翠 / Celestial Aureate 天界金黄 / Celestial Pearl 天界珍珠 / Celestial Amethyst 天界紫水晶）与 6 种经典色（Amethyst 紫水晶色 / Verdant 翠绿色 / Ruby 红宝石色 / Cobalt 钴蓝色 / Sunset 日落色 / Aureate 金黄色）；数值对应客户端 `RelicItemEffectVariations` 行号（0 默认闪箔、1–12 颜色），随 `spec.relicStyle` 提交到 `POST /api/equip_set` 写入装备 `RelicStyle`，`/api/equipment` 读取装备时回显 `spec.relicStyle`；面板装备编辑页同步新增该下拉。中英文案同步。
- **网页词缀区精简**：删除「花园和野兽词缀」复选框旁冗余的「选择花园/野兽」下拉；添加花园/野兽工艺词缀时改为按词缀选择器当前筛选的「花园」/「野兽」判定类别（复选框仍需勾选），文案与提示同步更新。
- **适配最新版 LocalExile 0.10.0-beta**：`mod.json` 的 `compatibleClientVersions` 追加 `0.10.0-beta`（兼容 `0.7.3-beta`–`0.10.0-beta`，客户端 3.29.3c / 3.29.3d），并在最新主仓编译通过（0 警告 0 错误）。
- 其余功能与 1.38.0 相同，详见下方：

gm-bridge 1.38.0

- **物品制作 · 词缀扩展与修复**：
  - **花园 / 野兽 / 忆境词缀**：新增 `GET /api/catalog/extras`（花园工艺 14 条、野兽工艺 23 条、忆境词缀 1341 条）；网页「物品制作」装备词缀编辑页新增「花园和野兽词缀」开关与类型选择（花园按附魔 `enchant` 发送、野兽按显式词缀发送），筛选新增「忆境（腐化）」（勾选状态「已腐化」才可添加，按 `implicit` 发送），筛选按钮整体下移独占一行。
  - **腐化词缀上限**：腐化词缀非双瓦默认限 1 条、双瓦默认限 2 条，计数显示「腐化 x/1 · 双瓦 y/2」，勾「无限词缀」解除上限；「忆境（腐化）」筛选只列忆境词缀。
  - **「拥有 X 个深渊插槽」词缀（`AbyssJewelSocketImplicit`）**：修复添加后标题重复显示、实际只 1 孔及深渊腰带复制失败的问题。所有装备基底均可选；数量戒指/项链为 1、其余装备 1–2；同一件装备只允许一条（网页禁止重复添加，服务端重复发送/复制报错）；发送/复制时按数量真实生成深渊孔并相应减少普通孔位，使总孔数不超过该装备实际孔位数（深渊腰带按数量生成深渊孔；复制含深渊孔装备时保持总孔数稳定；`/api/catalog/mods` 返回 `abyssSocketMax`，词缀行带 `abyssSocket`/`abyssMax`）。
  - **守望之眼词缀编辑改版**：`GET /api/catalog/unique_mods?cat=珠宝` 返回 87 条光环词缀（`aura`/`auraZh`）与 17 个光环列表（`auras`），`/api/catalog/inspect` 返回 `watcher.auras`；`POST /api/jewel_send` 对守望之眼默认随机 2 条光环词缀（按官方加权池不放回抽取、数值在各自最小–最大内随机），`corrupted: true` 时随机 3 条并标记已腐化，`watcherManual: true` 时按所选 0–2（腐化 0–3）条发送并保留页面数值，超限报错；网页珠宝页新增「腐化（3 条光环词缀）」与「手动指定光环词缀」开关，词缀输入框显示最小/最大范围，默认随机模式不显示手动词缀选择器；发送日志新增 `守望之眼发送：…`。
  - 网页复制/发送失败（HTTP 200 但 `ok:false`）时现在会正确提示错误，不再按成功处理。
- 其余功能与 1.37.2 相同，详见下方：

gm-bridge 1.37.2

- **命运之塔 1–6 层奖励调整**：每层通关改为**随机抽 1 种通货给 20 个**（锐变 / 改造 / 剥离 / 点金 / 重铸 / 富豪 / 链接 / 幻色 / 神圣）+ **1 件额外随机稀有装备**（物等 86、6 词缀、已鉴定，第 N 层保证至少 N 条 T1/T2 数值词缀）；两样各可领 1 次、都存入「命运之塔大仓库2」；7–10 层规则不变（2 选 1 / 3 选 2，已取消腐化）。
- **1.37.1 客户端闪退修复**：①分散落点按怪物碰撞净空校验（`WalkableFor(size ≥ 3)`，不再把怪放到仅最外圈可走的贴墙/角落边界格），找不到时逐圈向外兜底；②每波 49 只普通怪改为每批 10 只、批间 40ms 分帧下发（Boss 最后），不再同一帧创建 50 只实体。
- **1.37.0 命运之塔改版**：①怪物在整张场地分散随机位置生成（离玩家至少 8 格、同波彼此至少 3 格）；②每层稀有装备掉落上限 12 件、普通怪稀有概率降至 4%；③第 10 层 Pinnacle Boss（塑界者/贤主等）不再叠加苦难之塔的地图 Boss 隐藏倍率（此前 84 级 ×22.63 生命导致打不动）；④7–10 层装备奖励取消腐化；⑤检测到「尸体玩法」（necropolis）模组时，场地掉落的灵柩自动存入该模组 Coffin Locker；⑥新增「删除命运仓库页」（`POST /api/challenge {"action":"delstash"}`，下次开始挑战/领奖自动重建）；⑦新增个人仓库页管理 `GET/POST /api/stash_tabs`（列出可添加仓库类型、添加指定类型仓库页、删除仓库页，网页与面板背包页均可用）。
- 其余功能与 1.36.1 相同，详见下方：

gm-bridge 1.36.1

- **新增「娱乐挑战（测试）· 命运之塔」玩法**（网页新增「娱乐挑战（测试）」页签，面板同步新增「娱乐挑战（测试）」页；测试阶段功能，名称带「（测试）」标记）：
  - **10 层挑战**：场地固定为小型 Boss 房间「苦难之塔 / The Tower of Ordeals」（`MapWorldsUltimatumBossArena`，约 161×161 格圆形竞技场）；进入后持续清理场地自带原生怪物/Boss/NPC，只保留挑战刷出的怪物。
  - **波次**：每层 5 波，每波 49 只普通/魔法/稀有怪 + 1 只随机对应地图等阶 Boss（每层共 250 只）；清完一波 5 秒后生成下一波，未清完则本波生成 30 秒后也会自动生成下一波。
  - **Boss 池与难度**：1–5 层从 T1–T6 地图 Boss 抽取，6 层 T7–T10，7–8 层 T11–T14，9 层 T15–T16，10 层从 Pinnacle Boss 名录（塑界者 / 裂界者 / 希鲁斯 / 贤主 / 灼烙总督 / 吞噬天地 / 维纳留斯 / 漠视化身 / 恐惧化身 / 恐慌化身）随机；6 层起 Boss 带随机增益；1–9 层 Boss 生命随层数额外 +40%–130%；6–10 层 Boss 存活期间每 10 秒增援 10 只带随机增益的小兵（计入清场）；每层按层数递增怪物生命/伤害难度，普通怪概率带随机增益。
  - **入场与死亡**：点击开始挑战在身旁生成入口传送门，进入后入口门自动关闭，场地内禁止传送门卷轴与传送门技能；进入每层后原地不动保持无敌，移动即取消；全部清空（含增援）才生成返回藏身处与下一层的传送门（两门间距加大），返回藏身处立即清理挑战场地与关卡缓存；阵亡后可选择同层继续 / 全新挑战（重置为全新的第 1 层）/ 撤退结算。
  - **掉落与仓库**：场地内不再掉落普通/魔法物品（通货除外），稀有/传奇物品自动鉴定；场地内掉落的通货与全部通关奖励统一存入「命运之塔大仓库2」，稀有/传奇装备存入「命运之塔大仓库」（均为 24×24 大仓库页，按需创建）；下次开始挑战 / 全新挑战 / 面板与网页的标红「一键清空大仓库」按钮会同时清空两个大仓库。
  - **每层奖励物品**（面板/网页手动点选领取）：1–6 层为通货奖励（混沌石/崇高石/神圣石，数量随层数递增）并额外奖励 1 件 86 物等稀有随机装备（6 条随机词缀，第 N 层保证至少 N 条 T1/T2 数值词缀）；7–9 层为 2 件 86 物等 6 词缀随机词缀装备选 1 件；第 10 层为 3 件选 2 件（7 层起装备按 gm-bridge「物品发送·装备（普通）」随机词缀规则生成，已鉴定）；奖励领取存入大仓库2，仓位不足时退回背包。
  - **聊天提示精简**：刷怪只显示「第 X 层 · 第 Y/Z 波」并保留无敌提示；开始挑战仅提示「挑战开始，请进入传送门」；网页与面板不再显示长篇规则说明。
- 兼容官方网关：`InstanceStore.RemoveEmpty` / `ServerLevels.ForgetArea` 两个缓存清理接口改为可选反射调用——使用带该补丁的网关时返回藏身处会立即清理挑战场地实例与关卡缓存，官方 LocalExile 网关未提供时自动跳过（不影响挑战玩法与发布构建）。
- 修复领取层数解析：奖励领取的 `floor` 同时兼容 JSON 数字与字符串（面板/网页发送数字不再报「缺少要领取的层数」）。
- 其余功能与 1.28.1 相同，详见下方：

gm-bridge 1.28.1

- **物品发送「全局按最好发」开关**：网页物品发送页新增复选框「全局按最好发（满 roll / 最高等级，等同 /item_max）」，开启后所有分类的发送请求统一携带 `max: true`（装备词缀取自身最高值、技能石按最高等级等，等价于 `/item_max`）；勾选状态保存在浏览器 `localStorage`（`gm-bridge-give-max`），刷新页面后保持；中英文词条同步。
- 其余功能与 1.28.0 相同，详见下方：

gm-bridge 1.28.0

- **自走施法后端接口**：新增只读技能栏快照 `GET /api/skillbar`（返回 13 个槽位 `LMB/MMB/RMB/Q/W/E/R/T/…` 的实时释放间隔、冷却、最大范围、蓝耗、是否客户端原生长按等；供游戏内面板显示）与自动施法控制 `POST /api/autocast`（`enabled`、`paused`、`excludeDummy`、`nativeHolding`、`freqPct` 25–500%、`visibleMonsters` 屏幕可见怪物 id 列表、`slots` + `mode`）。服务端在角色区域帧驱动：按各技能原生释放频率/冷却/最大范围（含增益）与资源扣除自动施放（攻击走 `TryBeginAttackUse` 原生攻击间隔与扣费，冷却计划法术走 `TryBeginSkillCooldownUse`，其余法术走 `CastGemSkill`，即时技能走 `UseInstantSkill`）；目标必须严格位于技能最大范围内且属于面板上报的屏幕可见怪物；保留/光环类增益只激活一次；客户端原生长按槽位由面板驱动、服务端不重复施放；心跳超时 1.5 秒自动停止并松开引导。
- **投射技能服务端视觉**：龙卷射击等由客户端预测绘制的投射技能在服务端直放时，临时解除其投射物配方上的 `HideVisual`，由服务端投射物对象直接下发箭矢/子箭视觉，只显示技能特效动画、不下发会驱动本地角色动作的指令（不影响走位）。
- 其余功能与 1.27.0 相同，详见下方：

gm-bridge 1.27.0

- **裂界守卫 / 征服者「占领的地图」可正常发送**：物品发送里的「裂界守卫：…占领的地图」与「征服者：…占领的地图」（`Metadata/Items/TradeProxy/*OccupiedMap` / `*CitadelMap`）原先是交易站筛选用占位基底，发给角色后放进地图装置无法开启；现在发送这些条目时改为生成真实 16 阶地图（`Metadata/Items/Maps/MapKeyTier16`）并附带对应的守卫隐式词缀（裂界 `MapElderContainsBoss1..4`、征服者 `MapConquerorContainsBoss1..4`），词缀数照常生效。「地图 · 特殊」页可直接搜索并发送（4 条裂界守卫 + 4 条征服者），其余交易站占位基底不再列出。
- **网页界面全英文化**：补齐测试木桩页、伤害统计、命令参数字段/选项、清除旗标与词缀选项等英文翻译（页头 `中文 / EN` 切换）；除角色名、物品/词缀/指令目录等客户端数据保持原文外，EN 下不再残留中文界面文案。
- 其余功能与 1.26.2 相同，详见下方：

gm-bridge 1.26.2

- **测试木桩生命值再提升 100 倍**：`GmBridgeDamage.cs` 的 `[Stat.MaximumLifePlusPct]` 由 `100000` 提高到 `10000000`（约 100,001 倍基础生命，返回字段 `lifeMultiplier` 同步为 `10000001`），方便高伤害 Build 下测试伤害与 DPS；仅对新召唤的木桩生效，已有旧木桩请先「取消召唤」再重新召唤。
- 其余功能与 1.26.1 相同，详见下方：


- **增益 / 减益 Buff 列表清洗**：1381 → **1001 条（增益 680 / 减益 321）**。剔除 21 条 DNT/UNUSED/WIP/TEMP 占位、3 条 test/cheat 调试条目、184 条同名无效重复变体，以及全部带客户端原生行为（`BuffDefinitions.Id2` 非空）的条目与 Aegis 同系 Active/Depleted 行——这些状态机需要专属上下文，GM 直接赋予会导致客户端闪退（已实测 `AegisBuff` 在 `0x1415c77a3`，`KineticShellBuff` 念动壁垒与 `BloodBarrierBuff` 血液屏障在 `0x1f8400b`）。中文撞名的 22 组不同 buff 在显示名后加「（English）」区分；5 个空图标用技能/辅助宝石图标兜底，`icons.pak` 重建（5413 项）。
- **批量赋予**：新增 `POST /api/buff_apply_many {"side":"gain|loss","q":"..."}`，按当前栏位/搜索筛选结果分批（每批 16 条、100ms 间隔）赋予，跳过原生行为与已赋予的 buff；`/api/buffs` 新增 `native` 字段，并返回 `name`（中文）/`nameEn`/`effect`/`effectEn`/`py`/`icon`。
- **持久选择与换图恢复**：GM 赋予的 buff 按角色名记录到 `gm-buffs.json`；切换地图、重进区域或重新登录后由 `GameEvents.ClientReady` 自动重新赋予（当前区域已由游戏赋予的同名 buff 跳过，不重复）；单条「解除」或「清除 GM 增益/减益」会从记录中移除。
- **热重载恢复**：`EnsureGmSynced` 在模块重载或内存状态丢失后，从 `AreaBuffs` 里 GM 来源（`0x474D4252`）的活跃行自动找回 GM 状态、属性注入与 `gm-buffs.json` 记录；清除改为直接按当前 GM 来源行清除，不再出现误显示「已赋予 · 游戏」且清除按钮不可用的情况。
- **实时 DPS 清零时间可配置**：新增 `POST /api/dps {"action":"config","idleResetSeconds":N}`（3–120 秒，默认 10 秒，保存到 mod 目录 `dps-settings.json` 并立即生效），`GET /api/dps` 返回的 `idleResetSeconds` 为当前值；面板左侧新增「实时伤害设置」页使用该接口。
- 其余接口与行为不变；适配 LocalExile 0.9.1-beta（客户端 3.29.3c / 3.29.3d）。

安装：Waypoint 添加仓库 https://github.com/tutu-5456/LocalExile-GM-Bridge 后安装「GM 外置修改器桥」，或把 `gm-bridge-<版本>.zip` 解压到 `Mods/Binaries/gm-bridge/`；浏览器打开 http://127.0.0.1:6125/ 使用网页界面。
