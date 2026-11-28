namespace MuseDashChartFixer;

/// <summary>
/// MuseDashChartFixer：Euterpe 自检完成、玩家进入主界面时，若 Custom_Albums 里有
/// 被喵斯兔转坏的旧版 CAM 谱面，就弹出居中窗口提供两种修复方案。
/// </summary>
internal class Main : MelonMod
{
    private static bool _menuSeen;
    private static float _menuEnterAt = -1f;
    private static bool _prompted;
    private static string _activeScene = "";
    private static bool _euterpeLogged;

    public override void OnInitializeMelon()
    {
        try
        {
            Settings.Register();
            MelonEvents.OnGUI.Subscribe(FixerWindow.OnGUI);
            FixerWindow.RequestPrewarm();

            FixerService.DebugLog = message =>
            {
                if (Settings.DebugLog)
                {
                    LoggerInstance.Msg(message);
                }
            };

            FixerService.StartScan();
            LoggerInstance.Msg($"{Name} {ModVersion} initialized.");
        }
        catch (Exception ex)
        {
            LoggerInstance.Error("[MDCF] initialize failed: " + ex);
        }
    }

    public override void OnDeinitializeMelon()
    {
        MelonEvents.OnGUI.Unsubscribe(FixerWindow.OnGUI);
    }

    public override void OnSceneWasInitialized(int buildIndex, string sceneName)
    {
        try
        {
            _activeScene = sceneName;
            if (Settings.DebugLog)
            {
                LoggerInstance.Msg($"[MDCF] scene {buildIndex} '{sceneName}'");
            }

            if (IsMenuScene(sceneName))
            {
                _menuSeen = true;
                _menuEnterAt = Time.realtimeSinceStartup;
                FixerWindow.RequestPrewarm();
            }
        }
        catch (Exception ex)
        {
            LoggerInstance.Warning("[MDCF] scene handler failed: " + ex.Message);
        }
    }

    public override void OnUpdate()
    {
        try
        {
            FixerWindow.Tick();

            if (Settings.DebugLog && FixerWindow.Visible && Input.GetKeyDown(KeyCode.F8))
            {
                LoggerInstance.Msg("[MDCF] F8 调试：自动点击「就这么办」");
                FixerWindow.DebugConfirm();
            }

            if (_prompted || !Settings.ShowOnStart)
            {
                return;
            }

            if (!_menuSeen || !IsMenuScene(_activeScene) || _menuEnterAt < 0f)
            {
                return;
            }

            if (!FixerService.ScanFinished)
            {
                return;
            }

            // 给 Euterpe 的菜单期初始化/自检收尾留一点时间（同时避免和场景切换抢帧）
            if (Time.realtimeSinceStartup - _menuEnterAt < 1.8f)
            {
                return;
            }

            _prompted = true;
            if (FixerService.ScanFailed)
            {
                LoggerInstance.Warning("[MDCF] 扫描失败：" + FixerService.ScanError);
                return;
            }

            var euterpe = EuterpePresent();
            if (!_euterpeLogged)
            {
                _euterpeLogged = true;
                LoggerInstance.Msg($"[MDCF] Euterpe {(euterpe ? "已加载" : "未检测到（仍可修复谱面）")}");
            }

            if (FixerService.Items.Count == 0)
            {
                LoggerInstance.Msg("[MDCF] 主界面检测完成：" + FixerService.ScanSummary + "，无需弹窗");
                return;
            }

            LoggerInstance.Msg($"[MDCF] 主界面检测到 {FixerService.Items.Count} 个损坏谱面，弹出修复窗口");
            FixerWindow.Show(FixerService.Items);
        }
        catch (Exception ex)
        {
            LoggerInstance.Warning("[MDCF] update failed: " + ex.Message);
        }
    }

    private static bool IsMenuScene(string sceneName) =>
        sceneName == "UISystem_PC" || sceneName.StartsWith("UISystem", StringComparison.Ordinal);

    private static bool EuterpePresent()
    {
        try
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var name = assembly.GetName().Name ?? "";
                if (name.StartsWith("Euterpe", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch
        {
            // ignore
        }

        try
        {
            return File.Exists(Path.Combine(MelonEnvironment.GameRootDirectory, "Mods", "Euterpe.dll"));
        }
        catch
        {
            return false;
        }
    }
}
