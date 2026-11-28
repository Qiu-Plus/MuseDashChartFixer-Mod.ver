namespace MuseDashChartFixer;

using System.Text.Json.Nodes;

/// <summary>一个候选谱面（.mdm 压缩包或 CAM 文件夹）的扫描结果。</summary>
internal sealed class ScanItem
{
    public string Path = "";
    public string Kind = "mdm"; // "mdm" | "folder"
    public string ChartName = "";
    public string Author = "";
    public readonly List<string> Errors = new();
    public readonly List<string> Warnings = new();

    public bool NeedsFix => Errors.Count > 0;

    /// <summary>UI 上显示的一行问题摘要。</summary>
    public string IssueSummary
    {
        get
        {
            if (Errors.Count == 0)
            {
                return Warnings.Count == 0 ? "info.json 合法" : Warnings[0];
            }

            return Errors[0];
        }
    }

    // UI 状态（修复过程/结果）
    public string Status = "pending"; // pending | fixing | ok | fail
    public string StatusMessage = "";
    public string StatusDetail = "";

    internal ItemPayload Payload = new();
}

/// <summary>扫描时缓存的包数据，供转换阶段直接使用。</summary>
internal sealed class ItemPayload
{
    public string FallbackName = "";
    public bool InfoPresent;
    public byte[]? InfoBytes;
    public bool Bom;
    public List<string> Entries = new();
    public Dictionary<string, long> Sizes = new(StringComparer.Ordinal);
    public Dictionary<string, string> BmsTexts = new(StringComparer.Ordinal);
    public JsonObject? Manifest;
    public JsonObject? CamInfo;
}

/// <summary>单个谱面的修复结果。</summary>
internal sealed class FixResult
{
    public ScanItem? Item;
    public bool Ok;
    public string? Target;
    public string Message = "";
}

/// <summary>修复进度（后台线程 → 主线程）。</summary>
internal sealed class FixProgress
{
    public int Index;
    public int Total;
    public string Label = "";
    public string Message = "";
    public bool Finished;
    public int Ok;
    public int Fail;
}

/// <summary>可选的修复方案。</summary>
internal enum FixPlan
{
    Cam,
    Euterpe,
}

internal static class FixPlanNames
{
    internal const string Cam = "cam";
    internal const string Euterpe = "euterpe";

    internal static FixPlan Parse(string plan) => plan == Euterpe ? FixPlan.Euterpe : FixPlan.Cam;

    internal static string Id(FixPlan plan) => plan == FixPlan.Euterpe ? Euterpe : Cam;
}
