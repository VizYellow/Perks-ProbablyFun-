# 更多特质：可能是神人 / Perks: Probably Fun

《Probably Stolen》（Steam appid 4348910）的社区 mod，为游戏新增 2 个开局专精与 116 个可选特质，以及一个 50 格的特质预设管理器。

- 创意工坊条目：<https://steamcommunity.com/sharedfiles/filedetails/?id=3834226532>（id `3834226532`）
- 游戏版本：0.46D
- 模组 ID：`traits_probably_fun`

## 下载安装（玩家）

- **最简单：创意工坊订阅**（上方链接），Steam 会自动更新。
- **手动安装（GitHub Release）**：到 [Releases](../../releases/latest) 下载 `PerksProbablyFun-<版本>.zip`，解压到游戏目录的 `Mods\` 下，使最终得到 `Mods\TraitsProbablyFun\manifest.xml`、`TraitsProbablyFun.dll`、`Localization\`、`Textures\`、`Sounds\`。重启游戏（或重启 Steam）后生效。
- 需要游戏稳定版 **1.0.1.5**（Steam 的 open_beta 分支未正式验证）。
- 已装过旧版：先退出游戏，用压缩包里的整个 `TraitsProbablyFun` 文件夹覆盖 `Mods\TraitsProbablyFun\`，再启动。
- 当前 GitHub Release 版本：**0.9.1005**（最新 Release，含 zip 资产；历史版本见 [Releases](../../releases)）。

## 想参与？

欢迎修 bug、加自己的特质、或提反馈：

- **报告问题 / 提特质点子** → 到 [GitHub Issues](https://github.com/VizYellow/Perks-ProbablyFun-/issues) 开 Issue，选对应模板（附版本号、Player.log 与复现步骤能省很多来回）。标签含义：`P0` 线上事故 / `needs-log` 等补充日志 / `duplicate` 重复 / `fixed-in-next` 已修待发版
- **自己动手改** → 先看 [CONTRIBUTING.md](CONTRIBUTING.md)：分支约定、新增特质清单、本地构建、自检脚本，照着做即可开 PR

## 这个仓库是什么

一个 Unity / Harmony 补丁式 mod 的源码与打包工程，用 `build.ps1` 编译成 `mod/TraitsProbablyFun.dll`，
连同 `mod/Localization/*.csv`（12 种语言）与 `mod/Textures/Items/*.png`（特质图标）一起构成可直接放进游戏 `Mods/` 的 mod 目录。

> 说明：这是作者自用的开发仓库，包含大量中文注释与内部笔记式注释。发布用的产物在 `mod/` 目录。

## 目录结构

```
src/                  C# 源码（Harmony 补丁 + 各特质实现）
mod/                  交付目录：manifest.xml + Localization/ + Textures/（+ 编译出的 DLL）
  Localization/       12 份 CSV：zh / zh-Hant / en / de / fr / es / it / ja / ko / pl / ptBR / ru
  Textures/Items/     特质图标（32×32 纯白剪影、透明底，游戏自己染色）
tools/                Harmony 补丁相关检查脚本
_tools/               CSV 校验脚本（键集一致、解析正确性）
build.ps1             构建脚本（含多道门禁）
```

## 构建

需要 .NET SDK（项目按 `netstandard2.1`/Unity 兼容目标编译）与游戏本体的托管程序集引用。

```powershell
.\build.ps1              # 编译，产物落到 .\mod\TraitsProbablyFun.dll
.\build.ps1 -Deploy      # 编译 + 同步到 游戏\Mods\TraitsProbablyFun\
.\build.ps1 -Clean       # 先清理
```

构建带门禁：Harmony 重载歧义检查、补丁形参名检查、本地化键集一致性检查、图标数量检查。
基线要求 **0 警告 0 错误**。

> `-Deploy` 需要先关闭游戏（DLL 被占用时拷贝会失败）。

## 本地化

`mod/Localization/<lang>.csv`，格式为 `key,value`（只按**第一个逗号**切分；值里含 ASCII 逗号需用双引号包起来）。
12 份文件的**键集必须完全一致**，否则某语言下特质名会显示成 key。

## 许可 / 使用

代码与文案版权归作者所有。欢迎通过[创意工坊页面](https://steamcommunity.com/sharedfiles/filedetails/?id=3834226532)或[GitHub Issues](https://github.com/VizYellow/Perks-ProbablyFun-/issues)反馈 bug。
如需在其它项目里复用代码片段，请先联系作者。
