gm-bridge 1.24.0

- 新增独立的实时 DPS 统计接口：`GET /api/dps` 返回当前角色造成的实时伤害（5 秒滑窗实时 DPS、战斗平均 DPS、总伤害、命中/持续伤害次数、暴击、目标数、最高单次、五系拆分、实际扣除与距清零倒计时）；`POST /api/dps {"action":"reset"}` 清零。该统计与测试木桩的 `/api/damage` 完全分开计数，10 秒内没有造成伤害时自动清零，下一次造成伤害后从零重新计数。
- 供 gm-bridge-panel 2.1.0 的「伤害 DPS」悬浮窗使用。
- 适配官方最新版 LocalExile 0.9.1-beta（`compatibleClientVersions` 增加 `0.9.0-beta` / `0.9.1-beta`，客户端 3.29.3c / 3.29.3d）。
- 其余接口与网页界面行为不变。

安装：Waypoint 添加仓库 https://github.com/tutu-5456/LocalExile-GM-Bridge 后安装「GM 外置修改器桥」，或把 `gm-bridge-<版本>.zip` 解压到 `Mods/Binaries/gm-bridge/`；浏览器打开 http://127.0.0.1:6125/ 使用网页界面。
