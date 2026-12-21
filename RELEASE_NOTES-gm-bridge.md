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
