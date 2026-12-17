# LocalExile-GM-Bridge

LocalExile 的外置修改器桥（mod id: `gm-bridge`）：服务端起在本机回环上的一个 JSON 接口，外加一个单文件网页界面，
用来改角色属性、编辑装备词缀、发物品、清背包与藏身处，每次写存档前自动快照。

- 仓库地址：`https://github.com/tutu-5456/LocalExile-GM-Bridge`
- 当前版本：`1.23.3`，适配 LocalExile `0.7.3-beta` / `0.8.0-beta`
- 作者：圖圖

界面右上角有 **中文 / EN** 开关（选中的语言记在 `localStorage`）。切到 EN 时，界面文案、物品与词缀名、
词缀说明、物品说明与风味文本都会换成客户端自己的英文原文；游戏数据那几行仍会在下面用灰色小字保留中文原名，
方便对着游戏里的汉化找东西。切语言会重新加载一次页面（数据文本是渲染时按语言挑边的）。没有汉化补丁
（`i18n/` 目录）时两种语言显示的都是英文原文。

## 安装

### 一、用 Waypoint（推荐）

Waypoint 的 **Mods → Browse** 除了官方仓库，也能读任意同布局仓库的 `mods.json`，按 URL 添加即可：

1. 打开 Waypoint → **Mods** → **Browse**；
2. 点右上角 **⋮** → 添加仓库（add repository by URL），填
   `https://github.com/tutu-5456/LocalExile-GM-Bridge`；
3. 会出现一次信任警告——这是自己加的源都会有的提示，确认即可；
4. 列表里出现 **GM 外置修改器桥**，点 **Install**；之后有新版本会显示 **Update**。

Waypoint 安装时拉的是 **仓库本身**（`codeload.github.com/.../zip/refs/heads/main`），再从里面取
`mods/gm-bridge/`，不是取 Release 资产。它不接受超过 2000 个文件的模组，所以**仓库里也不能放散图**：
物品图标在本仓库里就是单个 `mods/gm-bridge/icons/icons.pak`（内容即 zip，改后缀是因为包里禁止出现 `.zip`；
键表仍是 `icons/map.json`）。模组运行期从 pak 取图，开发时若把散图放回 `icons/` 也认。
Release 里的 `gm-bridge-<version>.zip` 是给手动安装用的，内容与 `Mods/Binaries/gm-bridge/` 一一对应。

> 注意：本仓库是**自建源**，不进入官方 `LocalExile/LocalExile-Mods` 的默认 Browse 列表。

### 二、手动装

从 Releases 下载 `gm-bridge-<version>.zip`，把**里面的文件**（`mod.json` 在这一层，外面没有套文件夹）
解压到 `<LocalExile 检出>/Mods/Binaries/gm-bridge/`。网关会自动热载；改过端口等设置后 `/mod_reload gm-bridge`。

### 三、从源码构建

在仓库根目录：

```bash
# 需要一个 LocalExile 源码检出；默认取本仓库旁边的 ../LocalExile
python tools/build_release.py --build --checkout ../LocalExile
```

构建会写进那个检出的 `Mods/Binaries/gm-bridge/`（运行中的网关随即热载），发布包生成在 `out/`。

## 使用

装好后在浏览器打开 `http://127.0.0.1:6125/`（端口可在设置里改）。

设置项（`settings.json`，Waypoint 的模组设置里也能改）：

| 键 | 默认 | 作用 |
|---|---|---|
| `port` | `6125` | 只在本机回环 `127.0.0.1` 上监听 |
| `allowEdits` | `true` | 关掉后接口只读，所有修改请求都被拒 |
| `snapshot` | `true` | 写存档前先把 `characters.db`/`auth.db` 在线备份到 `data/gm-backups/` |
| `snapshotMinutes` | `10` | 一份快照在该窗口内复用，`0` = 每次写入都单独快照 |
| `snapshotKeep` | `10` | `data/gm-backups/` 最多保留份数 |

界面支持白天/夜间与中/英切换，选择记在浏览器里。游戏数据（物品名、词缀、风味文本、装饰名）按客户端原文显示，不翻译。

## 发布新版本

`mod.json` 与 `mods.json` 里的 `version` 必须一起改（打包脚本会检查，不一致直接报错）：

```bash
# 1. 改 mods/gm-bridge/mod.json 和 mods.json 的 version
# 2. 打包
python tools/build_release.py --source <LocalExile 检出>/Mods/Binaries/gm-bridge
# 3. 打 tag 并发 release（资产名必须是 gm-bridge-<version>.zip）
git add -A && git commit -m "feat(gm-bridge): ..." && git push
git tag gm-bridge-v1.13.6 && git push origin gm-bridge-v1.13.6
gh release create gm-bridge-v1.13.6 out/gm-bridge-1.13.6.zip out/gm-bridge-1.13.6.zip.sha256 \
  --title "gm-bridge 1.13.6" --notes "（写清改了什么、对哪个 LocalExile 版本测过）"
```

`.github/workflows/release.yml` 会在推 `gm-bridge-v*` tag 时克隆 LocalExile、构建并建一个**草稿** release
（已实跑通过：`Mod release #1`，约 3.5 分钟）。草稿要人工填 notes 后 Publish，Waypoint 才拉得到资产。

## 目录

```
mods.json                      仓库索引，Waypoint 的 Browse 读它
mods/Directory.Build.props     模组项目的构建属性（LocalExileRoot / 输出到 Mods/Binaries）
mods/gm-bridge/
  mod.json  settings.json  README.md  icon.png
  *.cs                         服务端源码（共享层）
  gm-bridge.html               单文件界面
  Server/gm-bridge.csproj      服务端项目
  i18n/                        汉化数据（物品名/词缀/风味/说明）
  icons/                       物品图标，256 色调色板压缩（75.2 MB → 20.3 MB）
tools/build_release.py         打扁平发布包 + sha256
```

图标是原始 PNG 降到 256 色（保留 alpha）的结果，实测画质在列表尺寸下看不出差别；想要原始画质，用检出里的
`Mods/Source/gm-bridge/icons/` 整目录覆盖后重新打包即可（仓库会到 ~80 MB）。

## 为什么不投官方仓库

`LocalExile/LocalExile-Mods` 的 `AGENTS.md` 明文禁止 mod 起本地 HTTP/TCP 监听或托管浏览器界面
（"No embedded web servers or listening sockets"），并且明确「独立的编辑器与网页 UI 属于 Waypoint，不属于 mod」；
发物品这类脚本也被 `gm-commands` / Waypoint 的 Item Crafter 覆盖。这套东西的设计前提就是外置网页桥，
所以按本仓库自建源分发、不提交官方。

## English

An out-of-tree mod for [LocalExile](https://github.com/LocalExile/LocalExile): a loopback JSON API
(`127.0.0.1:6125`) plus a single-file web UI for character stats, item affixes, spawning items, clearing the
inventory/hideout, and ascendancy points, with an automatic save snapshot before every write.

Add this repository as a source in Waypoint (**Mods → Browse → ⋮ → add repository by URL**), then install
**GM 外置修改器桥**. Requires LocalExile `0.7.3-beta` / `0.8.0-beta`. Built for the 3.29.3c/3.29.3d clients.

It is not submitted to the official `LocalExile-Mods` repository: that repository forbids mods hosting local
listening sockets or browser UIs, which is exactly what this mod is.

## 免责

只在本机使用；接口不对局域网开放。改存档前请自行备份，脚本已尽量自动快照但不保证。
