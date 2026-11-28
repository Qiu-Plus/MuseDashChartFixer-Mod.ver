namespace MuseDashChartFixer;

using System.Globalization;
using System.Text.Json.Nodes;

/// <summary>
/// 记录已经用方案 2（转换为 Euterpe 离线谱）处理过的源谱面。
/// 源 .mdm 不会被修改，所以下次启动扫描仍会看到它损坏；有了这份记录就不会重复弹窗。
/// </summary>
internal static class ConvertedRegistry
{
    private sealed class Entry
    {
        internal string Key = "";
        internal string Source = "";
        internal string Target = "";
        internal string Time = "";
    }

    private static readonly object Sync = new();
    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.Ordinal);
    private static bool _loaded;

    private static string FilePath
    {
        get
        {
            var directory = Path.Combine(MelonEnvironment.UserDataDirectory, "MuseDashChartFixer");
            return Path.Combine(directory, "converted.json");
        }
    }

    internal static void Load()
    {
        lock (Sync)
        {
            if (_loaded)
            {
                return;
            }

            _loaded = true;
            try
            {
                var path = FilePath;
                if (!File.Exists(path))
                {
                    return;
                }

                var text = File.ReadAllText(path);
                if (!JsonUtil.TryParse(text, out var node, out _) || node is not JsonObject obj
                    || obj["entries"] is not JsonArray array)
                {
                    return;
                }

                foreach (var row in array)
                {
                    if (row is not JsonObject record)
                    {
                        continue;
                    }

                    var key = JsonUtil.Text(record["key"]);
                    if (key.Length == 0)
                    {
                        continue;
                    }

                    Entries[key] = new Entry
                    {
                        Key = key,
                        Source = JsonUtil.Text(record["source"]),
                        Target = JsonUtil.Text(record["target"]),
                        Time = JsonUtil.Text(record["time"]),
                    };
                }
            }
            catch (Exception ex)
            {
                MelonLogger.Warning("[MDCF] 读取转换记录失败：" + ex.Message);
            }
        }
    }

    private static string KeyFor(ScanItem item)
    {
        var info = item.Payload.InfoBytes;
        if (info is { Length: > 0 })
        {
            return "info:" + FixerCore.Sha256Hex(info);
        }

        try
        {
            var fileInfo = new FileInfo(item.Path);
            var length = fileInfo.Exists ? fileInfo.Length : 0;
            return $"missing:{item.Kind}:{item.Path.ToLowerInvariant()}:{length}";
        }
        catch
        {
            return "missing:" + item.Kind + ":" + item.Path.ToLowerInvariant();
        }
    }

    /// <summary>若该谱面已经转换过且输出目录仍在，返回 true。</summary>
    internal static bool TryFind(ScanItem item, out string target)
    {
        Load();
        target = "";
        try
        {
            lock (Sync)
            {
                if (!Entries.TryGetValue(KeyFor(item), out var entry))
                {
                    return false;
                }

                if (entry.Target.Length > 0 && !Directory.Exists(entry.Target))
                {
                    Entries.Remove(entry.Key);
                    Save();
                    return false;
                }

                target = entry.Target;
                return true;
            }
        }
        catch
        {
            return false;
        }
    }

    internal static void Add(ScanItem item, string target)
    {
        Load();
        lock (Sync)
        {
            var key = KeyFor(item);
            Entries[key] = new Entry
            {
                Key = key,
                Source = item.Path,
                Target = target,
                Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            };
            Save();
        }
    }

    private static void Save()
    {
        try
        {
            var array = new JsonArray();
            foreach (var entry in Entries.Values.OrderBy(entry => entry.Key, StringComparer.Ordinal))
            {
                array.Add(new JsonObject
                {
                    ["key"] = entry.Key,
                    ["source"] = entry.Source,
                    ["target"] = entry.Target,
                    ["time"] = entry.Time,
                });
            }

            var path = FilePath;
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllBytes(path, JsonUtil.SerializePretty(new JsonObject { ["entries"] = array }));
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("[MDCF] 保存转换记录失败：" + ex.Message);
        }
    }
}
