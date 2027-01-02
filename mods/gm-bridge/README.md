# GM 外置修改器（gm-bridge）

作者：圖圖
鸣谢：fzh

## 修改器说明

一个服务端模组（`gm-bridge.dll`）+ 一个单文件网页（`gm-bridge.html`）。模组在 `127.0.0.1` 上开 JSON 接口，网页从接口读角色状态、写修改；同一份 html 也可以脱离模组双击打开（右上角填端口）。

- **角色编辑**：等级、金币、天赋重置点、额外天赋点、异界点与 18 项属性加成（生命/魔力、护甲、格挡、暴击、移速、攻速、施法、掉落数量/稀有度等）；升华职业与试炼点数。
- **装备编辑**：读取角色身上各装备位（含第三戒指槽）的装备，可改基底、稀有度、物品等级、品质、插槽、外观颜色（闪箔样式：不设置 / 默认闪箔 / 12 种天界与经典色）与词缀；支持前缀/后缀计数、超物品等级词缀、同族互斥提示、「自定义数值」与「最高的发」；改已有装备时复制进背包（可保留传奇外观与原名），空位直接穿上。
- **装备词缀**：按基底词缀库挑选、启停、改值与移除；支持花园工艺、野兽工艺、忆境（腐化）、深渊插槽与守望之眼词缀；传奇装备词缀（默认关闭）。
- **物品发送**：分类或关键字搜索（支持中文拼音首字母），发送装备、地图（含裂界守卫与征服者占领地图）、传奇、通货、精华、碎片、药剂、命运卡等；可设数量、物品等级/宝石等级/品质、词缀数与档位，支持「全局按最好发」。
- **珠宝**：普通珠宝、传奇珠宝、星团珠宝与永恒珠宝（基石/种子）的词缀编辑与发送。
- **背包与藏身处**：查看并删除背包物品（单件 / 本行 / 全部）、拆除或重置藏身处建筑；可选择离线角色直接清理存档。
- **指令**：147 条 Gateway 指令，按分类列出用途、参数与命令预览，填写后执行。
- **增益 / 减益 Buff**：清洗后的 1001 条有效 buff（增益 680 / 减益 321），带中文名、图标与效果说明，支持搜索、赋予与解除。
- **实时 DPS**：统计当前角色（含召唤物/图腾）的实时伤害、DPS、暴击、持续伤害与元素拆分。
- **自走施法**：按技能栏各技能的释放频率、冷却与范围自动施放（面板可开关、暂停、排除木桩）。
- **测试木桩**：召唤约 100,001 倍基础生命的静止木桩，显示总伤害、平均 DPS、命中/暴击/持续伤害与五类元素拆分及最近 120 条命中记录。
- **娱乐挑战（测试）· 命运之塔**：10 层 Boss 竞速挑战，逐层清波与 Boss，按层数领取通货与随机装备奖励。
- **界面**：浅色/深色主题与中文 / EN 切换（选择记在浏览器）；写存档前自动快照到 `data/gm-backups/<时间戳>/`；只监听 `127.0.0.1`，拦截非本机 Host 请求。


**English**: GM Bridge — a LocalExile GM tool (loopback API + single-file web UI, usable with the optional in-game panel).

- **Character**: level, gold, passive respec points, extra passive points, atlas points and 18 stat bonuses (life/mana, armour, block, crit, movement/attack/cast speed, item quantity/rarity, etc.); ascendancy class and trial points.
- **Equipment**: read every equipped slot (including the third ring slot) and change base, rarity, item level, quality, sockets, appearance colour (foil styles: none / default foil / 12 celestial and classic colours) and affixes; prefix/suffix counts, above-item-level mods, mod-group conflict hints, custom values and "max values"; editing an existing item copies the result to the bag (keeping unique appearance and name if desired), empty slots equip directly.
- **Affixes**: pick, toggle, edit and remove mods from the base's mod pool; Harvest, Beastcraft, Synthesis (corrupted) affixes, abyss socket mods and Watcher's Eye aura mods; unique item mods (off by default).
- **Item spawning**: search by category or keyword (Chinese pinyin initials supported) and spawn equipment, maps (including Elder Guardian and Conqueror occupied maps), uniques, currency, essences, fragments, flasks, divination cards and more; quantity, item level / gem level / quality, mod count and tier, "give max".
- **Jewels**: edit and spawn normal, unique, cluster and timeless jewels (keystones / seeds).
- **Bag & hideout**: list and delete bag items (single / row / all), remove or reset hideout decorations; clean an offline character's save directly.
- **Commands**: 147 Gateway commands listed by category with uses, parameters and command previews.
- **Gain / loss buffs**: 1001 cleaned buffs (680 gain / 321 loss) with Chinese names, icons and descriptions; search, apply and remove.
- **Real-time DPS**: tracks the current character's real-time damage (including minions and totems), DPS, crits, damage over time and element split.
- **Auto-cast**: casts skills automatically by their release rate, cooldown and range (the panel can toggle, pause and exclude the dummy).
- **Test dummy**: a stationary dummy with about 100,001x base life; total damage, average DPS, hit / crit / DoT counts, five-element split and the last 120 hits.
- **Challenge (beta) · Fortune Tower**: a 10-floor boss gauntlet; clear the waves and bosses of each floor and claim currency and random equipment rewards.
- **UI**: light / dark theme and Chinese / EN switch (saved in the browser); automatic save snapshot to `data/gm-backups/<timestamp>/` before every write; loopback only (`127.0.0.1`), requests with a non-local Host are rejected.

## 使用说明

**Waypoint 安装**：网页版 gm-bridge 已在 Waypoint 的社区模组列表（**Mods → Browse** 直接安装）。游戏内置面板需要在 Waypoint 里添加自定义仓库地址 https://github.com/tutu-5456/LocalExile-GM-Bridge（Mods → Browse → 右上角 ⋮ → Add repository by URL）后再安装，即可使用内置面板功能，功能详见模组面板（[`../gm-bridge-panel/README.md`](../gm-bridge-panel/README.md)）。

**内置面板功能**：角色编辑、发物品、珠宝、装备与词缀编辑（含外观颜色「闪箔样式」）、背包管理、升华、藏身处、147 条 Gateway 指令参考、测试木桩、增益/减益 buff、实时伤害 DPS 悬浮窗、自走施法、称号 Overlay、娱乐挑战「命运之塔」；界面支持中文 / EN 切换。

1. 把 `gm-bridge/` 整个文件夹解压到 `Mods/Binaries/`（解压后就是 `Mods/Binaries/gm-bridge/…`，不要再套一层）。
2. 启动服务端（或让运行中的网关重载模组），日志出现 `GM 桥已就绪：http://127.0.0.1:6125/`。
3. 浏览器打开 `http://127.0.0.1:6125/`；或者双击任意位置的 `gm-bridge.html`，在右上角填端口后点「连接」。
4. 角色在线后页面每 2.5 秒刷新一次；改动即时下发给游戏。
5. 快照：写入前自动做（默认开），「维护 → 存档快照」可看上次时间、点「立即快照」、删除旧份。
6. 还原必须在网关**停止**时做：关网关 → 删掉 `data/characters.db-wal`、`characters.db-shm`、`auth.db-wal`、`auth.db-shm` → 把快照目录里的 `characters.db` 与 `auth.db` 复制回 `data/`（覆盖）→ 重启网关。
7. 包内容：完整（汉化）包 = `mod.json`、`gm-bridge.dll`、`gm-bridge.pdb`、`gm-bridge.html`、`settings.json`、`i18n/`（中文基底/词缀/词条名、zh-buffs.json buff 名称与说明）、`icons/`（物品图标）。不再单独发图标包。

`settings.json`：

| 键 | 默认 | 说明 |
| --- | --- | --- |
| `port` | 6125 | 回环监听端口，改完重载模组生效 |
| `allowEdits` | true | 关掉后接口只读，所有写请求被拒 |
| `snapshot` | true | 写入前自动快照存档 |
| `snapshotMinutes` | 10 | 一份快照服务后续写入的分钟数；0 表示每次写入都单独快照 |
| `snapshotKeep` | 10 | `data/gm-backups/` 最多保留几份，更旧的自动删 |

## 风险告知

- **会直接写存档**：等级、金币、重置点、发物品、改装备都会立刻落库，没有二次确认。改之前先确认备份可用。
- **快照不是免死金牌**：它和存档在同一台机器、同一块盘上，盘坏、误删目录、改错角色都会一起没。重要操作前另存一份到别处。
- **不提供在线还原**：网关运行中把数据库复制回去，会被内存里的角色存档在一次保存时盖掉，残留的 WAL 也可能让还原不完整。只能按上面的停服步骤做。
- **属性加成是注入**：数值存在模组目录的 `editor-state.json`，网关重启后自动恢复；只有点「清空全部属性加成」才真正归零。删掉这个文件就等于归零。
- **只给本机自用**：不要改端口、不要端口映射到局域网或公网；接口没有任何身份验证，只靠回环地址和 Host 校验挡外面。
- **客户端换版本后**：`i18n/` 的中文表与 `icons/` 的图标可能对不上新版内容，需要重导；缺 `i18n/` 时显示英文名，缺 `icons/` 时图标位留空，功能都不受影响。
- **未逐一实机核对**：装备改件在游戏内的双行词缀显示、地图/宝石等级与品质在客户端面板上的表现，只做过接口与页面层验证；复制到背包（保留外观、不带技能宝石）的写入、传奇词缀加上装备后在游戏里的生效情况（客户端面板、组冲突的实际表现）同样只做过接口与页面层验证。1.10.x 的「珠宝」页也只在接口与页面层验证：自组词缀的珠宝经服务端组装后写入背包，游戏内是否按预期显示（尤其是加传奇珠宝词缀、星团珠宝的固有词缀）、传奇珠宝改词缀后名字/外观是否仍按定义，尚未实机确认。改动存档前请自行在测试角色上确认。
