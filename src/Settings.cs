namespace MuseDashChartFixer;

/// <summary>模组配置（MelonPreferences）。</summary>
internal static class Settings
{
    private static MelonPreferences_Entry<bool>? _debugLog;
    private static MelonPreferences_Entry<bool>? _showOnStart;

    internal static bool DebugLog => _debugLog?.Value ?? false;

    internal static bool ShowOnStart => _showOnStart?.Value ?? true;

    internal static void Register()
    {
        try
        {
            var category = MelonPreferences.CreateCategory("MuseDashChartFixer", "MuseDashChartFixer");
            _debugLog = category.CreateEntry("DebugLog", false, "调试日志（检测/修复细节，含 F8 快速执行）");
            _showOnStart = category.CreateEntry("ShowOnStart", true, "进入主界面时自动检测并弹窗");
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("[MDCF] preferences register failed: " + ex.Message);
        }
    }
}
