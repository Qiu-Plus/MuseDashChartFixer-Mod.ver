# 更新日志

## 1.0.0

首个公开版本：

- 进入主界面（Euterpe 自检结束、`UISystem_PC` 场景）后自动检测 `Custom_Albums` 里被喵斯兔（MuseDashTOOL）转坏的旧版 CAM 谱面；
- 检测到损坏谱面时弹出居中的修复窗口（检测列表 + 两种方案 + 「我再想想 / 就这么办」）；
- 方案 1「就地修复 .mdm」：备份原 info.json 后，把包内 info.json 重写为合法 CAM 格式；重启游戏后由 Euterpe 重新导入；
- 方案 2「转换为 Euterpe 离线谱」：生成 `Euterpe_Charts/Offline/<谱面名>/`（cover/demo/mapN.bms/music.ogg + manifest.epk），不改原 .mdm；转换结果会被记录，下次启动不再重复提示；
- 自动清理被中断修复留下的临时文件，重复运行安全；
- 不联网、不改游戏本体，所有写操作前自动备份（方案 1）。
