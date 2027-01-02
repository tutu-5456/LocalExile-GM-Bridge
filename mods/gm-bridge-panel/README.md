# GM 桥 · 游戏内面板（gm-bridge-panel）

作者：Tutu

## 修改器说明

gm-bridge 的游戏内窗口：基于 LECE（LocalExile Client Extender）的 ImGui 面板，在游戏里直接操作 gm-bridge 的 GM 功能，不用开浏览器。面板只负责界面，通过本机回环 `127.0.0.1:6125` 调用 gm-bridge 后端；需同时安装并启用 LECE 与 gm-bridge。依赖项：`Game`（可选依赖 `gm-bridge`，面板功能所需的游戏外修改器桥）。

- **角色编辑**：等级、金币、天赋重置点、额外天赋点、异界点、18 项属性加成、升华（职业与试炼点数）、重置角色与存档快照。
- **物品发送**：分类/关键字搜索（支持拼音首字母），发送装备、地图、传奇、通货、精华、碎片、药剂、命运卡等；右侧属性说明与药剂等阶，支持「按最好发」。
- **珠宝**：普通/星团与传奇珠宝切换；手动词缀、星团主题/天赋数/孔数/瓦尔、永恒珠宝基石与种子。
- **装备编辑**：各装备位切换；稀有度、物品等级、品质、插槽、外观颜色（闪箔样式）、状态、势力与词缀编辑（启停、改值、移除、添加，含花园/野兽/忆境等）；复制到背包或放入空位。
- **背包管理**：按行列出物品（删除单件 / 清空 / 清空全部）与藏身处建筑（拆除 / 清空 / 重置）；支持离线角色清理与个人仓库页管理。
- **升华 / 藏身处**：选择或回退升华、通过试炼；藏身处建筑管理。
- **指令**：输入 `/` 指令执行，内嵌 147 条 Gateway 指令参考（分类、搜索、参数说明、填入 / 执行）。
- **增益 / 减益 buff**：左右两栏 1,001 条清洗后的 buff，支持搜索（中文 / 首拼）、分页、赋予 / 解除 / 批量赋予与清除 GM buff。
- **测试木桩**：召唤 / 取消木桩与伤害统计（总伤害、DPS、命中 / 暴击 / 持续伤害、五系拆分、逐次明细）。
- **实时 DPS 悬浮窗**：独立可拖动窗口，实时伤害、DPS、暴击、持续伤害、击杀与伤害类型；可选项与配色、无伤害清零时间。
- **自走施法**：按技能栏自动施放（原生技能键长按或服务端直放），可改热键、暂停、排除木桩、自定义频率倍率。
- **称号（测试）**：文字 / GIF / PNG / JPG 与模板样式称号，贴合角色头顶血条；文字与图片独立位置、透明度、字号与颜色，内置 GIF 与模板样式。
- **娱乐挑战（测试）· 命运之塔**：10 层 Boss 挑战页——开始 / 中止、继续 / 重开 / 撤退、下一层传送门、层数波次 Boss 统计、奖励领取与清空大仓库、删除命运仓库页。
- **界面**：中文 / EN 切换、自定义快捷键（默认 F8 / Insert）、界面透明度（25%–100%）、字体大小（60%–160%）、后端端口（默认 6125）；设置保存在 `panel-settings.json`。

**English**: GM Bridge Panel — the in-game ImGui panel for gm-bridge (LECE client mod). It is only the UI and calls the gm-bridge backend at `127.0.0.1:6125`, so LECE and gm-bridge must both be installed and enabled. Dependencies: `Game` (optional dependency `gm-bridge`, the backend the panel needs to work).

- **Character**: level, gold, passive respec / extra points, atlas points, 18 stat bonuses, ascendancy (class and trial points), character reset and save snapshots.
- **Item spawning**: category / keyword search (pinyin initials supported) for equipment, maps, uniques, currency, essences, fragments, flasks, divination cards and more; item details and flask tiers; "give max".
- **Jewels**: normal / cluster vs unique jewels; manual affixes, cluster theme / count / sockets / Vaal, timeless jewel keystones and seeds.
- **Equipment**: every slot; rarity, item level, quality, sockets, appearance colour (foil styles), states, influences and affix editing (toggle, edit, remove, add, including Harvest / Beastcraft / Synthesis); copy to bag or equip into an empty slot.
- **Inventory**: items by row (delete one / clear / clear all) and hideout decorations (remove / clear / reset); offline character cleaning and personal stash tab management.
- **Ascendancy / hideout**: choose or revert ascendancy and trials; hideout decoration management.
- **Commands**: run `/` commands with a built-in reference of 147 Gateway commands (categories, search, parameters, fill / run).
- **Gain / loss buffs**: two columns with 1,001 cleaned buffs; search (Chinese / pinyin initials), paging, apply / remove / batch apply and clear GM buffs.
- **Test dummy**: summon / remove the dummy and damage stats (total, DPS, hit / crit / DoT, five-element split, per-hit list).
- **Real-time DPS overlay**: a separate draggable window with real-time damage, DPS, crits, DoT, kills and damage types; selectable stats and colours, idle reset seconds.
- **Auto-cast**: casts from the skill bar (native held keys or server-side casts), rebindable hotkey, pause, exclude dummy, custom frequency multiplier.
- **Title overlay (beta)**: text / GIF / PNG / JPG and template styles attached above the character's health bar; separate text / image offsets, opacity, size and colour; bundled GIFs and template styles.
- **Challenge (beta) · Fortune Tower**: the 10-floor boss challenge page — start / stop, continue / restart / retreat, next-floor portal, floor / wave / boss stats, reward claims and stash clearing, delete Fortune stash tab.
- **UI**: Chinese / EN switch, rebindable hotkeys (default F8 / Insert), opacity (25%–100%), font size (60%–160%) and backend port (default 6125); settings are kept in `panel-settings.json`.

## 使用说明

**Waypoint 安装**：网页版 gm-bridge 已在 Waypoint 社区模组列表（**Mods → Browse** 直接安装）。游戏内置面板需要在 Waypoint 里添加自定义仓库地址 https://github.com/tutu-5456/LocalExile-GM-Bridge（**Mods → Browse → 右上角 ⋮ → Add repository by URL**）后再安装，即可使用内置面板功能，功能详见模组面板。安装面板时 Waypoint 会提示一并安装 gm-bridge 后端；需要本机已安装 **LECE**（1.9.0，SDK 范围 `>=1.5.0 <2.0.0`）。

- 进游戏后按 **F8**（默认，可在「设置」页点「修改快捷键」后按新键，一键恢复默认）或 **Insert** 显示 / 隐藏主面板。
- 顶栏右上角可切 **中文 / EN**、开关 **伤害 DPS 悬浮窗**；「设置」页可改快捷键、界面透明度、字体大小与后端端口。
- 面板通过本机回环 `127.0.0.1:6125` 调用 gm-bridge 后端（日志出现 `GM 桥已就绪` 即已启动），两者需同时启用；网页版与内置面板可同时使用。

## 风险告知

- 面板只负责界面，所有修改通过 gm-bridge 后端写入游戏存档且无二次确认；写入前自动快照不保证可恢复，请先自行备份并在测试角色上使用。
- 称号 Overlay 需要 `rawAccess`（只读探测原生 UI 状态，不修改游戏逻辑或存档）；不允许时面板其余功能仍可用。
- 仅限本机回环使用（默认 `127.0.0.1:6125`），请勿将端口暴露到局域网或公网；更新面板 DLL 后需完全退出并重启客户端。

## 其他

- 开发、构建与发布、页签与接口对照、更新历史等见 [`DEVELOPMENT.md`](DEVELOPMENT.md)。
