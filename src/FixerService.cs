namespace MuseDashChartFixer;

using System.Linq;

/// <summary>后台扫描 / 修复服务：供 UI 轮询状态。</summary>
internal static class FixerService
{
    internal static string GameDirectory = "";
    internal static string? CustomAlbumsDirectory;
    internal static string OfflineDirectory = "";

    internal static volatile bool ScanFinished;
    internal static volatile bool ScanFailed;
    internal static string ScanError = "";
    internal static volatile string ScanSummary = "";
    internal static List<ScanItem> Items = new();

    internal static volatile bool FixRunning;
    internal static volatile bool FixFinished;
    internal static string FixError = "";
    internal static List<FixResult> Results = new();

    internal static volatile int FixIndex;
    internal static volatile int FixTotal;
    internal static volatile string FixLabel = "";
    internal static volatile int FixOkCount;
    internal static volatile int FixFailCount;

    internal static Action<string>? DebugLog;

    internal static string BackupRoot =>
        string.IsNullOrEmpty(GameDirectory) ? "" : Path.Combine(GameDirectory, "_ChartFixerBackup");

    internal static void StartScan()
    {
        Task.Run(() =>
        {
            try
            {
                GameDirectory = MelonEnvironment.GameRootDirectory;
                CustomAlbumsDirectory = FixerCore.FindCustomAlbums(GameDirectory);
                OfflineDirectory = FixerCore.DefaultOfflineDir(GameDirectory);
                if (CustomAlbumsDirectory is null)
                {
                    ScanError = "找不到 Custom_Albums 目录";
                    ScanFailed = true;
                    ScanFinished = true;
                    return;
                }

                DebugLog?.Invoke("[MDCF] 开始扫描 " + CustomAlbumsDirectory);
                var all = FixerCore.Scan(new[] { CustomAlbumsDirectory });
                var broken = all.Where(item => item.NeedsFix).ToList();
                var pending = new List<ScanItem>();
                var skipped = 0;
                foreach (var item in broken)
                {
                    if (ConvertedRegistry.TryFind(item, out var convertedTarget))
                    {
                        skipped++;
                        DebugLog?.Invoke("[MDCF] 跳过已转换的谱面：" + item.ChartName + " -> " + convertedTarget);
                        continue;
                    }

                    pending.Add(item);
                }

                Items = pending;
                ScanSummary = skipped > 0
                    ? $"共 {all.Count} 个谱面，{pending.Count} 个需要修复，{skipped} 个已转换跳过"
                    : $"共 {all.Count} 个谱面，{pending.Count} 个需要修复";
                DebugLog?.Invoke("[MDCF] 扫描完成：" + ScanSummary);
                ScanFinished = true;
            }
            catch (Exception ex)
            {
                ScanError = ex.Message;
                ScanFailed = true;
                ScanFinished = true;
                DebugLog?.Invoke("[MDCF] 扫描失败：" + ex);
            }
        });
    }

    internal static void StartFix(FixPlan plan)
    {
        if (FixRunning)
        {
            return;
        }

        FixRunning = true;
        FixFinished = false;
        FixError = "";
        FixIndex = 0;
        FixTotal = Items.Count;
        FixOkCount = 0;
        FixFailCount = 0;

        var items = Items.ToList();
        Task.Run(() =>
        {
            try
            {
                DebugLog?.Invoke($"[MDCF] 开始修复：方案 {(plan == FixPlan.Euterpe ? "2" : "1")}，共 {items.Count} 项");
                var results = FixerCore.Convert(items, plan, GameDirectory, CustomAlbumsDirectory, OfflineDirectory,
                    progress =>
                    {
                        FixIndex = progress.Index;
                        FixTotal = progress.Total;
                        FixLabel = progress.Label;
                        FixOkCount = progress.Ok;
                        FixFailCount = progress.Fail;
                        if (progress.Message.Length > 0)
                        {
                            DebugLog?.Invoke($"[MDCF] ({progress.Index}/{progress.Total}) {progress.Message}");
                        }
                    });
                Results = results;
                if (plan == FixPlan.Euterpe)
                {
                    foreach (var result in results)
                    {
                        if (result.Ok && result.Item is not null && !string.IsNullOrEmpty(result.Target))
                        {
                            ConvertedRegistry.Add(result.Item, result.Target!);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                FixError = ex.Message;
                DebugLog?.Invoke("[MDCF] 修复异常：" + ex);
            }
            finally
            {
                FixRunning = false;
                FixFinished = true;
            }
        });
    }
}
