gm-bridge 1.26.0

- **增益 / 减益 Buff 汉化**：新增 `i18n/zh-buffs.json`（来自客户端汉化补丁的 `BuffDefinitions`，1579 条），buff 名称与说明默认显示中文（补丁缺说明时回退到中文属性说明，再缺才用英文）；`/api/buffs` 同时返回 `name`（中文）/ `nameEn`（英文）/ `effect`（中文说明）/ `effectEn`（英文说明）。客户端里的 `[DNT]`/占位条目保持客户端原文。
- **单条解除**：网页 buff 页签每行左侧新增明确的操作按钮；已由 GM 赋予的 buff 在原位置变为「解除」，点击调用 `POST /api/buff_clear {"id":"..."}` 只解除这一条，不再需要清除整栏；游戏技能/装备/天赋/升华赋予的 buff 显示禁用的「已赋予 · 游戏」，不会重复赋予或清除。
- **翻页**：网页两栏 buff 列表分页显示，每页 50 条，底部「上一页 / 第 x/y 页 · 共 N 条 / 下一页」；搜索后自动回到第 1 页。
- **首拼检索**：所有搜索（物品/基底/珠宝/精华/地图/buff 及面板本地指令、词缀筛选）支持中文拼音首字母：`md` 查「磨刀石」、`mg` 查「猛攻」、`sd` 查「设定等级」；`/api/buffs` 返回 `py` 供前端本地筛选。内置首字母表覆盖 U+4E00–U+9FFF（由开源 mozillazg/pinyin-data 生成，见 `GmBridgePinyin.cs` 文件头）。
- 网页 buff 页签搜索支持中文/首拼/英文/id/效果，界面说明与中英切换同步更新。
- 供 gm-bridge-panel 2.3.0 的「增益减益 buff」页使用；其余接口与行为不变。适配 LocalExile 0.9.1-beta（客户端 3.29.3c / 3.29.3d）。

安装：Waypoint 添加仓库 https://github.com/tutu-5456/LocalExile-GM-Bridge 后安装「GM 外置修改器桥」，或把 `gm-bridge-<版本>.zip` 解压到 `Mods/Binaries/gm-bridge/`；浏览器打开 http://127.0.0.1:6125/ 使用网页界面。
