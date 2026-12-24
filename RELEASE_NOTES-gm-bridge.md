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
