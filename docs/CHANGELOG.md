# 更新日志

## 1.0.1（2026-12-07）

修复方案 1 的备份串用问题（审核驳回项）。

### 修复

- 备份目录改为按源文件在 `Custom_Albums` 中的相对路径镜像：`<游戏目录>/_ChartFixerBackup/<相对目录>/<来源名>/`。
  不同子目录下的同名谱面（如 `A/Song.mdm` 与 `B/Song.mdm`）不再共用备份，两份原始 `info.json` 都能分别恢复；
- 复用或覆盖已有备份前，校验 `info.json` 是否与当前原件字节一致；备份目录被其它源占用、
  记录存在但备份文件缺失、备份内容对不上时，保持原谱不动并提示「备份冲突」失败，不再静默写坏；
- 备份目录名发生冲突时追加路径哈希；`record.json` 仍记录完整原路径，便于人工恢复。

### 验证

- 与桌面版 Python 参考实现的逐字节对比扩展到 502 项检查（新增 M5 备份隔离/冲突回归），全部通过；
- 复现审核场景：两个不同子目录、文件名同为 `Song.mdm`、info.json 内容不同；修复后备份分别位于
  `_ChartFixerBackup/A/Song` 与 `_ChartFixerBackup/B/Song`，两份原始 info.json 均可恢复；
  人为制造不一致备份时，源谱面哈希不变并提示失败；
- 游戏内复测（Muse Dash 6.9.0 + MelonLoader 0.7.3 + Euterpe 1.1.3 + 本模组 1.0.1）：
  在 `Custom_Albums/reviewtest/A/Song.mdm` 与 `Custom_Albums/reviewtest/B/Song.mdm` 放置两份 info.json
  内容不同的损坏谱面；弹窗正常出现并显示 2 个损坏谱面，修复后备份分别位于
  `_ChartFixerBackup/reviewtest/A/Song` 与 `.../B/Song`，两份备份字节均等于各自原始 info.json，
  分别写回后都能恢复原谱；日志显示「修复结束：成功 2，失败 0」。

## 1.0.0（2026-11-28）

首个公开版本：在 Euterpe 自检结束、玩家进入主界面后自动检测 Custom_Albums 里被喵斯兔（MuseDashTOOL）转坏的旧版 CAM 谱面，并提供两种一键修复方案。

### 新增

- 进入主界面自动检测：Euterpe 自检结束、玩家到达主界面后，后台扫描 `Custom_Albums` 下的旧版 CAM 谱面（`.mdm` 文件与含 `info.json` 的文件夹），只有存在损坏谱面时才弹出修复窗口，没有损坏谱面时不打扰；
- 居中修复窗口：左侧为损坏谱面列表（名称、作者、问题摘要），右侧为「方案 1 / 方案 2」二选一，右下角为「我再想想」和「就这么办」；按 Esc 等同「我再想想」，窗口为模态、点击不会穿透到游戏；
- 方案 1「就地修复 .mdm」：自动备份原 `info.json` 到游戏目录的 `_ChartFixerBackup`（附带 record.json 记录原路径、sha256 与时间），再把包内 `info.json` 重写为合法 CAM 格式，其余条目字节与顺序不变；
- 方案 2「转换为 Euterpe 离线谱」：在 `Euterpe_Charts/Offline/<谱面名>/` 生成原生格式（cover、demo、mapN.bms、music.ogg 与 `manifest.epk`），完全不改动原 `.mdm`；转换记录保存到 `UserData/MuseDashChartFixer/converted.json`，下次启动不再重复提示，输出目录被删除后会自动重新提示；
- 修复过程显示逐项进度与成功/失败统计，完成后可直接打开备份目录或输出目录；
- 自动清理被中断修复留下的临时文件，重复执行安全。

### 界面

- 参考 Euterpe 模组的深色半透明 + 青色强调风格：抗锯齿圆角面板、柔和阴影、淡入上浮动画、平滑的悬停与进度过渡；
- 问题摘要改为短标签（如「清单型 info.json」「缺 N 个 CAM 字段」「bpm 非法」），列表更易读；
- 分辨率自适应：窗口随游戏分辨率缩放并保持居中。

### 安全

- 不联网、不上传任何数据，只读写本地自制谱文件、Euterpe 离线谱目录与备份目录；
- 不修改游戏本体、存档与排行，也不修改 Euterpe 自身文件；方案 1 保留原始 info.json 备份，方案 2 只新增文件，两者都能手动恢复。

### 验证

- 与桌面版 MuseDashChartFixer 的 Python 参考实现做了 473 项逐字节对比：扫描结果一致，方案 1 生成的 info.json 5 个样本全部字节一致，方案 2 的 manifest.epk 7 个样本全部字节一致，幂等与安全项全部通过；
- 游戏内实测（Muse Dash 6.9.0、MelonLoader 0.7.3、Euterpe 1.1.3）：方案 1 修复后重启，Euterpe 不再拒绝该谱面；方案 2 生成的离线谱可正常载入；已转换的谱面不会重复弹窗。

### 环境

- MelonLoader 0.7.3 及以上（.NET 6）与 Euterpe v1。

### 已知限制

- 方案 1 对 .mdm 只保留前三个难度，包含 map4、map5 的谱面建议使用方案 2；
- 两种方案都需要重启游戏后才会生效。
