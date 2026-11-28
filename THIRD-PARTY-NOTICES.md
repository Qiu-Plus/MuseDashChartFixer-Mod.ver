# 第三方组件声明

本仓库代码以 MIT 协议发布（见 `LICENSE`）。运行时/构建时依赖以下第三方组件，它们都不包含在本仓库源码中：

| 组件 | 用途 | 许可 | 来源 |
|---|---|---|---|
| [MelonLoader](https://github.com/LavaGang/MelonLoader) 0.7.3+ | Mod 加载器 / Harmony 运行时 | Apache-2.0 | 玩家自行安装的游戏环境 |
| [MuseDash.Mod.Template / MuseDash.Mod.Sdk](https://www.nuget.org/packages/MuseDash.Mod.Sdk) 2.0.0 | MSBuild 工程模板：自动查找游戏、引用 MelonLoader 与游戏程序集 | MIT | 构建依赖（NuGet） |
| [Euterpe](https://euterpe-org.com/) v1 | 本模组服务的自制谱系统；模组只读取/写入谱面文件 | 由 Euterpe 官方发布 | 玩家自行安装的 Mod |
| .NET 6 运行时（System.Text.Json 等） | JSON 解析、压缩包处理 | MIT | 随 MelonLoader / 游戏运行环境提供 |

说明：

- 本模组**不包含、不修改** Muse Dash 游戏本体与 Euterpe 的任何文件；
- 修复谱面时只动 `Custom_Albums` 里的自制谱与 `Euterpe_Charts/Offline` 下的输出目录；
- 不联网、不上传任何数据，也不读写游戏存档/排行。
