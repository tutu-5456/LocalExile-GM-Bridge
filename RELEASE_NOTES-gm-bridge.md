gm-bridge 1.25.0

- 新增「增益 / 减益 Buff」网页页签：分左右两栏（左增益、右减益），列出客户端 `BuffDefinitions` 中全部具名可见 buff（1381 条：增益 872 / 减益 509），每条显示图标、名称、id、是否「数值生效」以及中文效果说明（由 `GrantedStats` + `BuffTemplates` 渲染）。
- 点击条目即可把该 buff 赋予当前角色并立即生效（属性通过 `PlayerStatSources` 叠加并重算属性池）；两栏各有独立搜索与「清除 GM 增益/减益」按钮，**只清除本工具赋予的 buff**，游戏技能、装备、天赋、升华赋予的 buff 不会被清除；已由游戏赋予的 buff 不再重复赋予，已赋予的条目标记「已赋予 · GM」或「已赋予 · 游戏」。
- 新接口：`GET /api/buffs`（可选 `q=`、`side=gain|loss`）、`POST /api/buff_apply {"id":"onslaught","seconds":0}`、`POST /api/buff_clear {"side":"gain|loss|all"}`（或 `{"id":...}`）。GM 赋予的 buff 使用独立来源与 tag（`0x474D4252` / `0x474D`），与服务端自身来源隔离。
- 图标包新增 1112 个 buff 图标（`bv_<BuffVisuals 行号>`，来自客户端 BuffVisuals 的 DDS），`/api/icon?k=bv_220` 可取。
- 供 gm-bridge-panel 2.2.0 的「增益减益 buff」页使用；网页与面板同步同一套页面与接口规则。
- 适配官方最新版 LocalExile 0.9.1-beta（`compatibleClientVersions` 增加 `0.9.0-beta` / `0.9.1-beta`，客户端 3.29.3c / 3.29.3d）。
- 其余接口与网页界面行为不变。

安装：Waypoint 添加仓库 https://github.com/tutu-5456/LocalExile-GM-Bridge 后安装「GM 外置修改器桥」，或把 `gm-bridge-<版本>.zip` 解压到 `Mods/Binaries/gm-bridge/`；浏览器打开 http://127.0.0.1:6125/ 使用网页界面。
