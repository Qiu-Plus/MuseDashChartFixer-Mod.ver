# MuseDashChartFixer-Mod

> Muse Dash / Euterpe 自制谱急救箱（MelonLoader 模组版）。
> 在 Euterpe 自检结束、玩家进入主界面时，如果 `Custom_Albums` 里有被喵斯兔（MuseDashTOOL）转坏的旧版 CAM 谱面，
> 会弹出一个居中的修复窗口，提供两种修复方案，一键处理。

![弹窗效果](docs/screenshots/01-popup.png)

## 功能

- **自动检测**：游戏启动、Euterpe 完成自检进入主界面后，后台扫描 `Custom_Albums`，
  找出 info.json 损坏（清单型 / 带 BOM / 缺字段 / bpm=0 / scene 非法 / 难度槽不一致……）的旧版 CAM 谱面；
- **居中弹窗**：列出损坏谱面（名称 / 作者 / 问题摘要），右侧选择修复方案，右下角「我再想想」/「就这么办」；
- **方案 1 · 就地修复 .mdm**：自动备份原 info.json，把包内 info.json 重写为合法 CAM 格式；
  重启游戏后 Euterpe 会把它作为「Euterpe 离线」谱面导入；
- **方案 2 · 转换为 Euterpe 离线谱**：生成 `Euterpe_Charts/Offline/<谱面名>/`（原生 manifest.epk 格式），
  不改原 `.mdm`；转换过的谱面会被记录，下次启动不会重复提示；
- **修复过程可视化**：列表逐项显示修复状态，完成后显示成功/失败统计；可一键打开备份/输出目录；
- **安全**：不联网、不上传数据、不修改游戏本体；方案 1 所有改写都先自动备份。

| 方案 1 完成 | 方案 2 选择 |
|---|---|
| ![方案1完成](docs/screenshots/02-plan1-done.png) | ![方案2选择](docs/screenshots/03-plan2-selected.png) |

## 环境要求

- Muse Dash（Steam 版；开发与实测版本 6.9.0）
- [MelonLoader](https://github.com/LavaGang/MelonLoader) 0.7.3+（.NET 6）
- [Euterpe](https://euterpe-org.com/) v1（开发与实测版本 1.1.3）
- 仅支持 Windows

## 安装

1. 确认游戏已安装 MelonLoader 并能正常加载 Mods；
2. 把 `MuseDashChartFixer.dll` 放进游戏目录的 `Mods` 文件夹（单文件，无额外依赖）；
3. 重启游戏。

发布包里的 `dist/MuseDashChartFixer.dll` 即编译好的模组；也可以自行从源码构建（见下）。

## 使用

1. 启动游戏，等 Euterpe 自检结束、进入主界面；
2. 如果检测到损坏谱面，会弹出「谱面急救箱」窗口：
   - 左侧是损坏谱面列表（名称、作者、问题摘要）；
   - 右侧选择「方案 1 · 就地修复 .mdm」（推荐）或「方案 2 · 转换为 Euterpe 离线谱」；
   - 点「就这么办」开始修复；点「我再想想」或按 Esc 关闭（下次启动还会再提示）；
3. 修复完成后点「好的」，**重启游戏**让 Euterpe 重新导入谱面。

### 两种方案怎么选？

| | 方案 1 · 就地修复 .mdm | 方案 2 · 转换为 Euterpe 离线谱 |
|---|---|---|
| 原理 | 把 `.mdm` 内的 info.json 改写为合法 CAM 格式 | 复制为 `Euterpe_Charts/Offline/<谱面名>/` + `manifest.epk` |
| 源文件 | 改写包内 info.json（先备份） | 完全不动源 `.mdm` |
| 生效方式 | 重启游戏后 Euterpe 导入为离线谱 | 重启游戏后 Euterpe 直接读取 |
| 已知限制 | `.mdm` 只导入前三个难度（map4/map5 会丢） | 无此限制，兼容性最好 |
| 重复提示 | 修复后不再提示 | 转换结果会记录，不再提示 |

一般先用方案 1；如果谱面含 map4/map5、或方案 1 后仍看不到，就改用方案 2。

### 备份与恢复

- 方案 1 的备份目录：`<游戏目录>/_ChartFixerBackup/<Custom_Albums 内相对目录>/<来源名>/`
  （`info.json` 为原始 info.json，`record.json` 记录原路径、sha256 与时间）；
- 备份按源文件在 `Custom_Albums` 中的相对目录隔离，不同子目录下的同名谱面各自备份、不会互相覆盖；
  复用已有备份前会校验其内容与当前原件一致，无法确认时保留原谱不动并提示失败；
- 需要还原时：把备份的 `info.json` 替换回 `.mdm` 包内（任意 zip 工具），或直接用原始 `.mdm` 覆盖；
- 方案 2 的输出可以直接删除对应 `Euterpe_Charts/Offline/<谱面名>` 目录来撤销。

## 配置

配置文件：`UserData/MelonPreferences.cfg` 的 `[MuseDashChartFixer]` 段落。

| 项 | 默认 | 说明 |
|---|---|---|
| `ShowOnStart` | `true` | 进入主界面时是否自动检测并弹窗 |
| `DebugLog` | `false` | 输出检测/修复细节日志；开启后可用 F8 快速执行当前方案（调试用） |

方案 2 的转换记录：`UserData/MuseDashChartFixer/converted.json`（删除它会让已转换的谱面重新参与检测）。

## 常见问题

**Q：进主界面没弹窗？**
A：说明没有检测到损坏的旧版 CAM 谱面（日志会输出「检测完成：… 0 个需要修复」）。
如果确实有坏谱：检查游戏目录是否正确、`Custom_Albums` 是否存在；开启 `DebugLog` 查看 `[MDCF]` 日志。

**Q：修复完游戏里还是看不到？**
A：需要重启游戏；方案 1 只导入 `.mdm` 的前三个难度，谱面含 map4/map5 时请用方案 2；
另外确认 Euterpe 版本为 v1（旧版 CAM 谱面导入需要 Euterpe 本身支持）。

**Q：会不会误报 / 改坏别的谱面？**
A：只扫描 `Custom_Albums` 下的 `.mdm` 和含 `info.json` 的 CAM 文件夹；合法谱面不会被列入；
方案 1 只改 info.json 且先备份；方案 2 只新增文件。

**Q：会不会影响正版游戏 / 联机 / 排行？**
A：不会。模组只处理本地自制谱文件，不联网、不碰存档与排行、不修改游戏本体。

**Q：为什么弹窗和我画的不完全一样？**
A：按参考草图的布局实现（左列表、右方案、右下两个按钮），并参考了 Euterpe 模组的深色半透明 + 青色强调风格，
做了抗锯齿圆角、柔和阴影、悬停过渡和淡入动画。

## 从源码构建

需要 [.NET 10 SDK](https://dotnet.microsoft.com/download)（目标框架 `net6.0`，由 MuseDash.Mod.Sdk 自动处理）：

```powershell
cd src
dotnet build -c Release
```

- SDK 会自动在 Steam 库中查找 Muse Dash，并引用 MelonLoader 与游戏程序集；
- 游戏不在默认位置时，设置环境变量 `MD_DIRECTORY` 指向游戏目录，或在 `src/MuseDashChartFixer.csproj.user` 里写 `<GameFolder>…</GameFolder>`；
- 构建产物：`artifacts/bin/MuseDashChartFixer/release/MuseDashChartFixer.dll`，构建后会自动复制到游戏的 `Mods` 目录。

## 代码结构

```
src/
  Main.cs                 模组入口：场景/主界面触发、后台扫描与弹窗时机
  FixerWindow.cs          居中修复窗口（IMGUI，抗锯齿面板、动画、交互）
  UiDraw.cs               圆角/描边/阴影/按钮等绘制工具
  FixerService.cs         后台扫描与修复服务
  FixerCore.cs            检测/修复核心（与 Python 版 core.py 对齐）
  JsonUtil.cs / MsgPack.cs  JSON、MessagePack 工具
  ConvertedRegistry.cs    方案 2 转换记录（避免重复提示）
  Model.cs / Settings.cs  数据模型与配置
docs/
  CHANGELOG.md            更新日志
  技术说明.md             损坏判定、修复规则与验证结果
  screenshots/            游戏内截图
dist/
  MuseDashChartFixer.dll  编译好的模组（单文件）
```

## 致谢

- Euterpe 团队：提供自制谱系统与格式参考；
- [MuseDash.Mod.Template](https://www.nuget.org/packages/MuseDash.Mod.Template)：Mod 工程模板 / MSBuild SDK；
- 桌面版 MuseDashChartFixer（Python/tkinter）：检测与修复逻辑的参考实现。

## 许可

[MIT](LICENSE) © 2026 巯_QiuPlus

本仓库不包含、不修改 Muse Dash 或 Euterpe 的任何文件。第三方组件见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
