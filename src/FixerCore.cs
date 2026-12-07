namespace MuseDashChartFixer;

using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

/// <summary>
/// 谱面检测 / 修复核心（对齐 MuseDashChartFixer 的 Python 版 core.py）。
/// 这里不做任何 Unity 调用，可安全地在后台线程执行，也方便独立测试。
/// </summary>
internal static class FixerCore
{
    // ---------------------------------------------------------------- 常量

    internal const string PlanCam = FixPlanNames.Cam;
    internal const string PlanEuterpe = FixPlanNames.Euterpe;

    private static readonly Regex ScenePattern = new("^scene_(0[1-9]|1[0-2])$", RegexOptions.Compiled);
    private static readonly Regex IllegalFilenameChars = new("[<>:\"/\\\\|?*\x00-\x1f]", RegexOptions.Compiled);
    private static readonly Regex BmsHeadLine = new("^([A-Za-z0-9_]+)\\s*(.*)$", RegexOptions.Compiled);

    private static readonly string[] CamTopKeys =
    {
        "name", "author", "bpm", "scene", "sceneEgg", "levelDesigner",
        "levelDesigner1", "levelDesigner2", "levelDesigner3", "levelDesigner4", "levelDesigner5",
        "difficulty1", "difficulty2", "difficulty3", "difficulty4", "difficulty5",
        "hideBmsMode", "hideBmsDifficulty", "hideBmsMessage", "unlockLevel", "searchTags", "battleUi",
    };

    private static readonly string[] HideModeValues = { "CLICK", "PRESS", "TOGGLE" };
    private static readonly int[] MapSlots = { 1, 2, 3, 4, 5 };
    private static readonly string[] CamDirNames = { "custom_albums", "customalbums", "custom albums", "custom_album" };

    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static readonly HashSet<string> IgnoredManifestFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "info.json", "manifest.epk",
    };

    private const string Map45Warning = "包含 map4/map5 难度：方案 1 的 .mdm 导入可能只保留前三个难度，更推荐方案 2";
    private const string BackupFolderName = "_ChartFixerBackup";

    // ---------------------------------------------------------------- 路径辅助

    internal static string? FindCustomAlbums(string gameDir)
    {
        if (string.IsNullOrEmpty(gameDir) || !Directory.Exists(gameDir))
        {
            return null;
        }

        try
        {
            var mapping = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var name in Directory.GetFileSystemEntries(gameDir))
            {
                var plain = Path.GetFileName(name);
                mapping.TryAdd(plain, plain);
            }

            foreach (var wanted in CamDirNames)
            {
                if (!mapping.TryGetValue(wanted, out var actual))
                {
                    continue;
                }

                var full = Path.Combine(gameDir, actual);
                if (Directory.Exists(full))
                {
                    return full;
                }
            }
        }
        catch
        {
            // ignore
        }

        return null;
    }

    internal static string DefaultOfflineDir(string gameDir) =>
        Path.Combine(gameDir ?? "", "Euterpe_Charts", "Offline");

    private static string NormPkgName(string? name) => (name ?? "").Replace('\\', '/').TrimStart('/');

    private static string BaseNameLower(string? name)
    {
        var normalized = NormPkgName(name);
        var index = normalized.LastIndexOf('/');
        var baseName = index >= 0 ? normalized[(index + 1)..] : normalized;
        return baseName.ToLowerInvariant();
    }

    /// <summary>Python str.casefold 风格的路径/名称比较（用于排序对齐参考实现）。</summary>
    private static int FoldCompare(string? left, string? right) =>
        string.Compare((left ?? "").ToLowerInvariant(), (right ?? "").ToLowerInvariant(), StringComparison.Ordinal);

    /// <summary>近似 Python repr：字符串带单引号，数字/bool/None 原样。</summary>
    private static string Repr(JsonNode? node)
    {
        if (node is null)
        {
            return "None";
        }

        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var text))
            {
                return "'" + text + "'";
            }

            if (JsonUtil.TryGetBool(value, out var boolean))
            {
                return boolean ? "True" : "False";
            }

            if (JsonUtil.TryNumber(value, out var number, out var isInteger))
            {
                return isInteger
                    ? ((long)number).ToString(CultureInfo.InvariantCulture)
                    : JsonUtil.NumberText(number);
            }
        }

        return node.ToJsonString();
    }

    private static string? FindEntry(IEnumerable<string> entries, string wantedLower)
    {
        foreach (var name in entries)
        {
            if (BaseNameLower(name) == wantedLower)
            {
                return name;
            }
        }

        return null;
    }

    private static string SafeComponent(string? name)
    {
        var text = (name ?? "").Replace("\uFEFF", "").Replace('\u3000', ' ');
        text = IllegalFilenameChars.Replace(text, "_").Trim().TrimEnd(' ', '.');
        if (text.Length == 0)
        {
            return "";
        }

        var stem = text.Split('.')[0].Trim();
        if (WindowsReservedNames.Contains(stem))
        {
            text = "_" + text;
        }

        if (text.Length > 120)
        {
            text = text[..120].TrimEnd(' ', '.');
        }

        return text;
    }

    private static string SafeFilename(string? name, string fallback = "Untitled")
    {
        var text = SafeComponent(name);
        return text.Length == 0 || text is "." or ".." ? fallback : text;
    }

    private static string? SafeMemberRelPath(string? name)
    {
        var normalized = NormPkgName(name);
        var parts = new List<string>();
        foreach (var part in normalized.Split('/'))
        {
            if (part.Length == 0 || part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                return null;
            }

            var clean = SafeComponent(part);
            if (clean.Length == 0)
            {
                continue;
            }

            parts.Add(clean);
        }

        return parts.Count == 0 ? null : string.Join("/", parts);
    }

    private static string JoinUnder(string root, string relative)
    {
        var path = root;
        foreach (var part in relative.Split('/'))
        {
            if (part.Length > 0)
            {
                path = Path.Combine(path, part);
            }
        }

        return path;
    }

    private static bool IsInside(string root, string target)
    {
        try
        {
            var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var targetFull = Path.GetFullPath(target);
            return targetFull.Equals(rootFull, StringComparison.OrdinalIgnoreCase)
                   || targetFull.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    // ---------------------------------------------------------------- 文本 / 文件辅助

    private static string DecodeTextBytes(byte[] data)
    {
        var offset = 0;
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
        {
            offset = 3;
        }

        try
        {
            return new UTF8Encoding(false, true).GetString(data, offset, data.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            // 非 UTF-8（例如 cp932）时退回 Latin1：BMS 头部字段（#BPM/#GENRE/#PLAYLEVEL）都是 ASCII。
            return Encoding.Latin1.GetString(data);
        }
    }

    private static string ReadTextFile(string path)
    {
        try
        {
            return DecodeTextBytes(File.ReadAllBytes(path));
        }
        catch
        {
            return "";
        }
    }

    private static void WriteBytesAtomic(string path, byte[] data)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = path + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            File.WriteAllBytes(temp, data);
            File.Move(temp, path, true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try
                {
                    File.Delete(temp);
                }
                catch
                {
                    // ignore
                }
            }
        }
    }

    internal static string Sha256Hex(byte[] data)
    {
        using var sha = SHA256.Create();
        return System.Convert.ToHexString(sha.ComputeHash(data)).ToLowerInvariant();
    }

    // ---------------------------------------------------------------- BMS 头部兜底解析

    private sealed class BmsHeader
    {
        internal JsonUtil.NumValue? Bpm;
        internal string? Genre;
        internal string? Title;
        internal string? Artist;
        internal string? PlayLevel;
        internal string? Designer;
    }

    private static BmsHeader ParseBmsHeader(string? text)
    {
        var header = new BmsHeader();
        if (string.IsNullOrEmpty(text))
        {
            return header;
        }

        foreach (var rawLine in text.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
        {
            var stripped = rawLine.Trim().TrimStart('\uFEFF');
            if (!stripped.StartsWith('#'))
            {
                continue;
            }

            var body = stripped[1..];
            var match = BmsHeadLine.Match(body);
            if (!match.Success)
            {
                continue;
            }

            var command = match.Groups[1].Value.ToUpperInvariant();
            var rest = match.Groups[2].Value.Trim();
            switch (command)
            {
                case "BPM" when header.Bpm is null:
                    header.Bpm = JsonUtil.ParsePositiveText(rest);
                    break;
                case "GENRE" when header.Genre is null:
                    header.Genre = rest;
                    break;
                case "TITLE" when header.Title is null:
                    header.Title = rest;
                    break;
                case "ARTIST" when header.Artist is null:
                    header.Artist = rest;
                    break;
                case "PLAYLEVEL" when header.PlayLevel is null:
                    header.PlayLevel = rest;
                    break;
                case "LEVELDESIGN" or "MAKER" when header.Designer is null:
                    header.Designer = rest;
                    break;
            }
        }

        return header;
    }

    private static BmsHeader PrimaryBmsInfo(Dictionary<string, string> bmsTexts)
    {
        foreach (var slot in MapSlots)
        {
            var wanted = "map" + slot + ".bms";
            foreach (var pair in bmsTexts)
            {
                if (BaseNameLower(pair.Key) == wanted)
                {
                    return ParseBmsHeader(pair.Value);
                }
            }
        }

        foreach (var pair in bmsTexts)
        {
            return ParseBmsHeader(pair.Value);
        }

        return ParseBmsHeader("");
    }

    private static BmsHeader BmsInfoForSlot(Dictionary<string, string> bmsTexts, int slot)
    {
        var wanted = "map" + slot + ".bms";
        foreach (var pair in bmsTexts)
        {
            if (BaseNameLower(pair.Key) == wanted)
            {
                return ParseBmsHeader(pair.Value);
            }
        }

        return ParseBmsHeader("");
    }

    // ---------------------------------------------------------------- 统一中间模型

    private static bool IsManifestInfoStyle(JsonObject raw)
    {
        if (raw["meta"] is JsonObject)
        {
            return true;
        }

        if (raw["files"] is JsonObject)
        {
            return true;
        }

        return raw.ContainsKey("schema") && !raw.ContainsKey("name");
    }

    internal static JsonObject ToManifest(JsonObject? rawInfo, Dictionary<string, string> bmsTexts,
        Dictionary<string, long> fileSizes, string fallbackName)
    {
        var raw = rawInfo ?? new JsonObject();
        var meta = JsonUtil.Obj(raw["meta"]) ?? new JsonObject();
        var primaryBms = PrimaryBmsInfo(bmsTexts);

        // 名称 / 作者
        var name = JsonUtil.PickText(meta["name"], raw["name"],
            fallbackName.Length > 0 ? JsonValue.Create(fallbackName) : null);
        if (name.Length == 0)
        {
            name = "Untitled";
        }

        var author = JsonUtil.PickText(meta["author"], raw["author"]);
        if (author.Length == 0)
        {
            author = "Unknown";
        }

        // bpm：meta.bpm / 顶层 bpm -> BMS #BPM -> 120
        JsonUtil.NumValue? bpm = null;
        foreach (var candidate in new[] { meta["bpm"], raw["bpm"] })
        {
            var parsed = JsonUtil.ParsePositiveNumber(candidate);
            if (parsed is not null)
            {
                bpm = parsed;
                break;
            }
        }

        if (bpm is null && primaryBms.Bpm is not null)
        {
            bpm = primaryBms.Bpm;
        }

        bpm ??= new JsonUtil.NumValue(120, true);

        // scene
        string scene = "";
        foreach (var candidate in new[] { meta["scene"], raw["scene"] })
        {
            var text = JsonUtil.Text(candidate).Trim();
            if (ScenePattern.IsMatch(text))
            {
                scene = text;
                break;
            }
        }

        if (scene.Length == 0)
        {
            var genre = (primaryBms.Genre ?? "").Trim();
            if (ScenePattern.IsMatch(genre))
            {
                scene = genre;
            }
        }

        if (scene.Length == 0)
        {
            scene = "scene_01";
        }

        // maps：只保留包内确实存在 mapN.bms 的槽位
        var maps = new JsonObject();
        var sourceMaps = JsonUtil.Obj(meta["maps"]) ?? new JsonObject();
        foreach (var slot in MapSlots)
        {
            if (FindEntry(fileSizes.Keys, "map" + slot + ".bms") is null)
            {
                continue;
            }

            var slotMeta = JsonUtil.Obj(sourceMaps["map" + slot]) ?? new JsonObject();
            var rating = "";
            foreach (var candidate in new[] { slotMeta["rating"], raw["difficulty" + slot] })
            {
                var text = JsonUtil.RatingText(candidate);
                if (text.Length > 0)
                {
                    rating = text;
                    break;
                }
            }

            if (rating.Length == 0)
            {
                rating = (BmsInfoForSlot(bmsTexts, slot).PlayLevel ?? "").Trim();
            }

            if (rating.Length == 0)
            {
                rating = "1";
            }

            var charters = new JsonArray();
            if (slotMeta["charters"] is JsonArray rawCharters)
            {
                foreach (var value in rawCharters)
                {
                    var text = JsonUtil.Text(value).Trim();
                    if (text.Length > 0)
                    {
                        charters.Add(JsonValue.Create(text));
                    }
                }
            }

            if (charters.Count == 0)
            {
                var designer = JsonUtil.PickText(raw["levelDesigner" + slot], raw["levelDesigner"], raw["charter"]);
                charters.Add(JsonValue.Create(designer.Length > 0 ? designer : "Unknown"));
            }

            var mapInfo = new JsonObject
            {
                ["rating"] = rating,
                ["charters"] = charters,
                ["predicted_rating"] = null,
            };
            maps["map" + slot] = mapInfo;
        }

        // 隐藏设置
        var modeText = JsonUtil.Text(meta["hide_mode"]).Trim();
        if (modeText.Length == 0)
        {
            modeText = JsonUtil.Text(raw["hideBmsMode"]).Trim();
        }

        var modeUpper = modeText.ToUpperInvariant();
        var hideMode = HideModeValues.Contains(modeUpper) ? modeUpper : "CLICK";
        var hideRatingOverride = JsonUtil.PickText(raw["hideBmsDifficulty"], meta["hide_rating_override"]);
        if (hideRatingOverride.Length == 0)
        {
            hideRatingOverride = "0";
        }

        var hideMessage = JsonUtil.PickText(raw["hideBmsMessage"], meta["hide_message"]);

        var keywordsRaw = raw["searchTags"] as JsonArray ?? meta["search_keywords"] as JsonArray;
        var searchKeywords = new JsonArray();
        if (keywordsRaw is not null)
        {
            foreach (var item in keywordsRaw)
            {
                if (item is JsonValue itemValue && itemValue.TryGetValue<string>(out var keyword) && keyword.Trim().Length > 0)
                {
                    searchKeywords.Add(JsonValue.Create(keyword));
                }
            }
        }

        // 其余 meta 字段
        var description = StrOrNull(meta["description"]);
        var safeForStreamer = JsonUtil.TryGetBool(meta["safe_for_streamer"], out var safeValue) && safeValue;
        var nameRomanized = JsonUtil.PickText(meta["name_romanized"]);
        var bpmMin = NumOrNull(meta["bpm_min"]);
        var bpmMax = NumOrNull(meta["bpm_max"]);
        var backgroundVideoOpacity = NumOrNull(meta["background_video_opacity"]);
        var coverDominantColor = StrOrNull(meta["cover_dominant_color"]);
        var uploader = meta["uploader"] is JsonObject ? JsonUtil.Clone(meta["uploader"]) : null;
        var createdAt = NumOrNull(meta["created_at"]);
        var updatedAt = NumOrNull(meta["updated_at"]);

        // files：只写包内实际存在的文件
        var files = new JsonObject();
        foreach (var pair in fileSizes)
        {
            var baseName = BaseNameLower(pair.Key);
            if (IgnoredManifestFiles.Contains(baseName) || baseName.StartsWith("info.json.bak", StringComparison.Ordinal)
                || baseName.StartsWith('.'))
            {
                continue;
            }

            files[NormPkgName(pair.Key)] = new JsonObject
            {
                ["version"] = 1,
                ["size"] = pair.Value,
            };
        }

        return new JsonObject
        {
            ["schema"] = 1,
            ["cid"] = null,
            ["meta"] = new JsonObject
            {
                ["name"] = name,
                ["name_romanized"] = nameRomanized,
                ["author"] = author,
                ["description"] = description,
                ["safe_for_streamer"] = safeForStreamer,
                ["bpm"] = JsonUtil.NumNode(bpm.Value.Value, bpm.Value.IsInteger),
                ["bpm_min"] = bpmMin,
                ["bpm_max"] = bpmMax,
                ["scene"] = scene,
                ["scene_egg"] = null,
                ["background_video_opacity"] = backgroundVideoOpacity,
                ["search_keywords"] = searchKeywords,
                ["maps"] = maps,
                ["hide_mode"] = hideMode,
                ["hide_rating_override"] = hideRatingOverride,
                ["hide_message"] = hideMessage,
                ["cover_dominant_color"] = coverDominantColor,
                ["uploader"] = uploader,
                ["created_at"] = createdAt,
                ["updated_at"] = updatedAt,
            },
            ["files"] = files,
        };
    }

    private static JsonNode? StrOrNull(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? JsonValue.Create(text) : null;

    private static JsonNode? NumOrNull(JsonNode? node) =>
        JsonUtil.TryNumber(node, out var number, out var isInteger)
            ? JsonUtil.NumNode(number, isInteger)
            : null;

    private static void ApplyMigrationQuirks(JsonObject manifest)
    {
        var meta = JsonUtil.Obj(manifest["meta"]);
        if (meta is null)
        {
            return;
        }

        var overrideText = JsonUtil.Text(meta["hide_rating_override"]).Trim();
        if (overrideText is not ("" or "0" or "0.0"))
        {
            return;
        }

        var maps = JsonUtil.Obj(meta["maps"]);
        if (maps is null)
        {
            return;
        }

        foreach (var slot in MapSlots)
        {
            var slotMeta = JsonUtil.Obj(maps["map" + slot]);
            if (slotMeta is null)
            {
                continue;
            }

            var rating = JsonUtil.RatingText(slotMeta["rating"]);
            if (rating.Length > 0 && rating is not ("0" or "0.0") && JsonUtil.ParsePositiveText(rating) is null)
            {
                meta["hide_rating_override"] = rating;
                break;
            }
        }
    }

    // ---------------------------------------------------------------- CAM info 生成

    internal static JsonObject BuildCamInfo(JsonObject manifest)
    {
        var meta = JsonUtil.Obj(manifest["meta"]) ?? new JsonObject();
        var maps = JsonUtil.Obj(meta["maps"]) ?? new JsonObject();

        JsonObject Map(int slot) => JsonUtil.Obj(maps["map" + slot]) ?? new JsonObject();

        var levelDesigner = "";
        foreach (var slot in MapSlots)
        {
            if (Map(slot)["charters"] is not JsonArray charters)
            {
                continue;
            }

            foreach (var value in charters)
            {
                var text = JsonUtil.Text(value).Trim();
                if (text.Length > 0)
                {
                    levelDesigner = text;
                    break;
                }
            }

            if (levelDesigner.Length > 0)
            {
                break;
            }
        }

        if (levelDesigner.Length == 0)
        {
            levelDesigner = "Unknown";
        }

        var name = JsonUtil.PickText(meta["name"]);
        if (name.Length == 0)
        {
            name = "Untitled";
        }

        var author = JsonUtil.PickText(meta["author"]);
        if (author.Length == 0)
        {
            author = "Unknown";
        }

        var scene = JsonUtil.Text(meta["scene"]).Trim();
        if (!ScenePattern.IsMatch(scene))
        {
            scene = "scene_01";
        }

        var info = new JsonObject
        {
            ["name"] = name,
            ["author"] = author,
            ["bpm"] = FormatBpm(meta["bpm"]),
            ["scene"] = scene,
            ["sceneEgg"] = "none",
            ["levelDesigner"] = levelDesigner,
        };

        foreach (var slot in MapSlots)
        {
            var designer = levelDesigner;
            if (Map(slot)["charters"] is JsonArray slotCharters)
            {
                foreach (var value in slotCharters)
                {
                    var text = JsonUtil.Text(value).Trim();
                    if (text.Length > 0)
                    {
                        designer = text;
                        break;
                    }
                }
            }

            info["levelDesigner" + slot] = designer;
        }

        foreach (var slot in MapSlots)
        {
            var rating = Map(slot).Count > 0 ? JsonUtil.RatingText(Map(slot)["rating"]) : "";
            info["difficulty" + slot] = rating.Length > 0 ? rating : "0";
        }

        var mode = JsonUtil.Text(meta["hide_mode"]).Trim().ToUpperInvariant();
        info["hideBmsMode"] = HideModeValues.Contains(mode) ? mode : "CLICK";
        var hideRating = JsonUtil.PickText(meta["hide_rating_override"]);
        info["hideBmsDifficulty"] = hideRating.Length > 0 ? hideRating : "0";
        info["hideBmsMessage"] = JsonUtil.Text(meta["hide_message"]);
        info["unlockLevel"] = "0";

        var tags = new JsonArray();
        if (meta["search_keywords"] is JsonArray keywords)
        {
            foreach (var value in keywords)
            {
                if (value is JsonValue item && item.TryGetValue<string>(out var text))
                {
                    tags.Add(JsonValue.Create(text));
                }
            }
        }

        info["searchTags"] = tags;
        info["battleUi"] = "default";
        return info;
    }

    private static string FormatBpm(JsonNode? bpmNode)
    {
        var parsed = JsonUtil.ParsePositiveNumber(bpmNode);
        if (parsed is null)
        {
            return "120";
        }

        return parsed.Value.IsInteger
            ? ((long)parsed.Value.Value).ToString(CultureInfo.InvariantCulture)
            : JsonUtil.NumberText(parsed.Value.Value);
    }

    // ---------------------------------------------------------------- 读取包

    private sealed class PackageData
    {
        internal List<string> Entries = new();
        internal Dictionary<string, long> Sizes = new(StringComparer.Ordinal);
        internal Dictionary<string, string> BmsTexts = new(StringComparer.Ordinal);
        internal string? InfoEntry;
        internal byte[]? InfoBytes;
        internal string? Error;
    }

    private static byte[] ReadEntryBytes(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static PackageData ReadZipPackage(string path)
    {
        var data = new PackageData();
        try
        {
            using var archive = ZipFile.OpenRead(path);
            var entryByName = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName.EndsWith('/'))
                {
                    continue;
                }

                var rel = NormPkgName(entry.FullName);
                if (rel.Length == 0)
                {
                    continue;
                }

                data.Entries.Add(rel);
                data.Sizes[rel] = entry.Length;
                entryByName[rel] = entry;
            }

            foreach (var rel in data.Entries)
            {
                if (!BaseNameLower(rel).EndsWith(".bms", StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    data.BmsTexts[rel] = entryByName.TryGetValue(rel, out var entry)
                        ? DecodeTextBytes(ReadEntryBytes(entry))
                        : "";
                }
                catch
                {
                    data.BmsTexts[rel] = "";
                }
            }

            data.InfoEntry = FindEntry(data.Entries, "info.json");
            if (data.InfoEntry is not null && entryByName.TryGetValue(data.InfoEntry, out var infoEntry))
            {
                data.InfoBytes = ReadEntryBytes(infoEntry);
            }
        }
        catch (Exception ex)
        {
            return new PackageData { Error = $"无法读取 .mdm 压缩包：{ex.Message}" };
        }

        return data;
    }

    private static PackageData ReadFolderPackage(string path)
    {
        var data = new PackageData();
        try
        {
            void Walk(string directory)
            {
                var subDirectories = Directory.GetDirectories(directory);
                Array.Sort(subDirectories, (left, right) => FoldCompare(left, right));
                var files = Directory.GetFiles(directory);
                Array.Sort(files, (left, right) => FoldCompare(left, right));

                foreach (var file in files)
                {
                    var rel = Path.GetRelativePath(path, file).Replace('\\', '/');
                    data.Entries.Add(rel);
                    try
                    {
                        data.Sizes[rel] = new FileInfo(file).Length;
                    }
                    catch
                    {
                        data.Sizes[rel] = 0;
                    }

                    if (Path.GetFileName(file).ToLowerInvariant().EndsWith(".bms", StringComparison.Ordinal))
                    {
                        data.BmsTexts[rel] = ReadTextFile(file);
                    }
                }

                foreach (var sub in subDirectories)
                {
                    Walk(sub);
                }
            }

            Walk(path);
            data.InfoEntry = FindEntry(data.Entries, "info.json");
            if (data.InfoEntry is not null)
            {
                data.InfoBytes = File.ReadAllBytes(JoinUnder(path, data.InfoEntry));
            }
        }
        catch (Exception ex)
        {
            return new PackageData { Error = $"无法读取文件夹：{ex.Message}" };
        }

        return data;
    }

    private static string? CompareManifestFiles(JsonObject? rawInfo, Dictionary<string, long> sizes)
    {
        var declared = JsonUtil.Obj(rawInfo?["files"]);
        if (declared is null)
        {
            return null;
        }

        var actual = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in sizes)
        {
            var baseName = BaseNameLower(pair.Key);
            if (!IgnoredManifestFiles.Contains(baseName))
            {
                actual[baseName] = pair.Value;
            }
        }

        var declaredSizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in declared)
        {
            var payload = JsonUtil.Obj(pair.Value);
            if (payload is null)
            {
                continue;
            }

            var baseName = BaseNameLower(pair.Key);
            if (IgnoredManifestFiles.Contains(baseName))
            {
                continue;
            }

            declaredSizes[baseName] = JsonUtil.TryNumber(payload["size"], out var declaredAmount, out var declaredIsInt)
                ? (long)(declaredIsInt ? declaredAmount : Math.Truncate(declaredAmount))
                : -1;
        }

        var missing = declaredSizes.Keys.Where(key => !actual.ContainsKey(key)).OrderBy(x => x.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        var extra = actual.Keys.Where(key => !declaredSizes.ContainsKey(key)).OrderBy(x => x.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        var mismatch = declaredSizes.Keys
            .Where(key => actual.ContainsKey(key) && declaredSizes[key] != actual[key])
            .OrderBy(x => x.ToLowerInvariant(), StringComparer.Ordinal)
            .ToList();

        if (missing.Count == 0 && extra.Count == 0 && mismatch.Count == 0)
        {
            return null;
        }

        var parts = new List<string>();
        if (missing.Count > 0)
        {
            parts.Add("包内缺少 " + string.Join("、", missing));
        }

        if (extra.Count > 0)
        {
            parts.Add("多出 " + string.Join("、", extra));
        }

        if (mismatch.Count > 0)
        {
            parts.Add("大小不符 " + string.Join("、", mismatch));
        }

        return "manifest.files 与包内文件不一致：" + string.Join("；", parts);
    }

    // ---------------------------------------------------------------- 扫描

    private static ScanItem FinishItem(ScanItem item, JsonObject? rawInfo, PackageData data,
        bool infoPresent, string fallbackName, List<string> errors, List<string> warnings)
    {
        var raw = rawInfo ?? new JsonObject();
        var bom = data.InfoBytes is { Length: >= 3 } && data.InfoBytes[0] == 0xEF && data.InfoBytes[1] == 0xBB
                  && data.InfoBytes[2] == 0xBF;

        var manifest = ToManifest(rawInfo, data.BmsTexts, data.Sizes, fallbackName);
        var camInfo = BuildCamInfo(manifest);

        var meta = JsonUtil.Obj(manifest["meta"])!;
        item.ChartName = JsonUtil.PickText(meta["name"]);
        item.Author = JsonUtil.PickText(meta["author"]);

        if (infoPresent && rawInfo is not null)
        {
            if (IsManifestInfoStyle(raw))
            {
                if (!errors.Any(message => message.Contains("清单") || message.ToLowerInvariant().Contains("manifest")))
                {
                    errors.Add("info.json 是清单型结构（含 schema/cid/meta/files），不是 CAM 谱面格式，无法识别");
                }
            }

            var missing = CamTopKeys.Where(key => !raw.ContainsKey(key)).ToList();
            if (missing.Count > 0)
            {
                errors.Add("缺少 CAM 顶层字段：" + string.Join("、", missing));
            }

            if (raw.ContainsKey("bpm") && JsonUtil.ParsePositiveNumber(raw["bpm"]) is null)
            {
                errors.Add("bpm 非正或非法：" + Repr(raw["bpm"]));
            }

            if (raw.ContainsKey("scene"))
            {
                var sceneValue = raw["scene"];
                if (sceneValue is not JsonValue sceneJson || !sceneJson.TryGetValue<string>(out var sceneText)
                    || !ScenePattern.IsMatch(sceneText.Trim()))
                {
                    errors.Add("scene 非法：" + Repr(sceneValue));
                }
            }

            foreach (var slot in MapSlots)
            {
                var hasBms = FindEntry(data.Sizes.Keys, "map" + slot + ".bms") is not null;
                var value = raw["difficulty" + slot];
                var isNumberValue = JsonUtil.TryNumber(value, out _, out _);
                var rating = isNumberValue ? "" : JsonUtil.RatingText(value);
                if (hasBms)
                {
                    if (isNumberValue)
                    {
                        errors.Add($"difficulty{slot} 应为字符串（当前为数字）");
                    }
                    else if (rating is "" or "0" or "0.0")
                    {
                        errors.Add($"map{slot}.bms 存在但 difficulty{slot} 为空或 0");
                    }
                }
                else if (rating is not ("" or "0" or "0.0"))
                {
                    errors.Add($"difficulty{slot} 非 0 但包内没有 map{slot}.bms");
                }
            }

            foreach (var key in new[] { "levelDesigner" }.Concat(MapSlots.Select(slot => "levelDesigner" + slot)))
            {
                if (!raw.ContainsKey(key))
                {
                    continue;
                }

                var designerNode = raw[key];
                if (designerNode is not JsonValue designerValue || !designerValue.TryGetValue<string>(out _))
                {
                    errors.Add(key + " 应为字符串");
                }
            }

            var mismatch = CompareManifestFiles(rawInfo, data.Sizes);
            if (mismatch is not null)
            {
                warnings.Add(mismatch);
            }
        }

        if (infoPresent && bom)
        {
            warnings.Add("info.json 带 UTF-8 BOM（Euterpe 解析严格，可能无法识别）");
        }

        if (FindEntry(data.Sizes.Keys, "music.ogg") is null)
        {
            warnings.Add("缺少 music.ogg（没有音乐的谱面可能无法载入）");
        }

        if (FindEntry(data.Sizes.Keys, "map4.bms") is not null || FindEntry(data.Sizes.Keys, "map5.bms") is not null)
        {
            warnings.Add(Map45Warning);
        }

        item.Errors.Clear();
        foreach (var message in errors)
        {
            if (!item.Errors.Contains(message))
            {
                item.Errors.Add(message);
            }
        }

        item.Warnings.Clear();
        foreach (var message in warnings)
        {
            if (!item.Errors.Contains(message) && !item.Warnings.Contains(message))
            {
                item.Warnings.Add(message);
            }
        }

        item.Payload = new ItemPayload
        {
            FallbackName = fallbackName,
            InfoPresent = infoPresent,
            InfoBytes = data.InfoBytes,
            Bom = bom,
            Entries = new List<string>(data.Entries),
            Sizes = data.Sizes,
            BmsTexts = data.BmsTexts,
            Manifest = manifest,
            CamInfo = camInfo,
        };

        return item;
    }

    private static ScanItem ScanMdm(string path, Action<string>? progress)
    {
        var item = new ScanItem
        {
            Path = System.IO.Path.GetFullPath(path),
            Kind = "mdm",
            ChartName = System.IO.Path.GetFileNameWithoutExtension(path),
        };
        progress?.Invoke("扫描：" + System.IO.Path.GetFileName(path));

        var errors = new List<string>();
        var warnings = new List<string>();
        var data = ReadZipPackage(path);
        if (data.Error is not null)
        {
            errors.Add(data.Error);
            return FinishItem(item, null, data, false, item.ChartName, errors, warnings);
        }

        JsonObject? rawInfo = null;
        if (data.InfoEntry is null)
        {
            errors.Add("缺少 info.json（可用 BMS 头补建）");
        }
        else
        {
            var jsonError = TryParseInfoJson(data.InfoBytes, out rawInfo);
            if (jsonError is not null)
            {
                errors.Add(jsonError);
            }
        }

        return FinishItem(item, rawInfo, data, data.InfoEntry is not null, item.ChartName, errors, warnings);
    }

    private static ScanItem ScanFolder(string path, Action<string>? progress)
    {
        var normalized = System.IO.Path.GetFullPath(path).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
        var item = new ScanItem
        {
            Path = normalized,
            Kind = "folder",
            ChartName = System.IO.Path.GetFileName(normalized),
        };
        progress?.Invoke("扫描：" + item.ChartName);

        var errors = new List<string>();
        var warnings = new List<string>();
        var data = ReadFolderPackage(normalized);
        if (data.Error is not null)
        {
            errors.Add(data.Error);
            return FinishItem(item, null, data, false, item.ChartName, errors, warnings);
        }

        JsonObject? rawInfo = null;
        if (data.InfoEntry is null)
        {
            errors.Add("缺少 info.json（可用 BMS 头补建）");
        }
        else
        {
            var jsonError = TryParseInfoJson(data.InfoBytes, out rawInfo);
            if (jsonError is not null)
            {
                errors.Add(jsonError);
            }
        }

        return FinishItem(item, rawInfo, data, data.InfoEntry is not null, item.ChartName, errors, warnings);
    }

    private static string? TryParseInfoJson(byte[]? infoBytes, out JsonObject? rawInfo)
    {
        rawInfo = null;
        if (infoBytes is null)
        {
            return "info.json JSON 解析失败：缺少内容";
        }

        var text = DecodeTextBytes(infoBytes);
        if (!JsonUtil.TryParse(text, out var node, out var parseError))
        {
            return "info.json JSON 解析失败：" + parseError;
        }

        if (node is not JsonObject obj)
        {
            return "info.json 不是 JSON 对象";
        }

        rawInfo = obj;
        return null;
    }

    private static bool DirHasInfo(string directory)
    {
        try
        {
            foreach (var name in Directory.EnumerateFiles(directory))
            {
                if (string.Equals(System.IO.Path.GetFileName(name), "info.json", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch
        {
            // ignore
        }

        return false;
    }

    /// <summary>扫描 Custom_Albums 等目录下的 .mdm 与 CAM 文件夹，返回全部候选项（不抛异常）。</summary>
    internal static List<ScanItem> Scan(IEnumerable<string> roots, Action<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var results = new List<ScanItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(ScanItem item)
        {
            if (!seen.Add(item.Path))
            {
                return;
            }

            results.Add(item);
            progress?.Invoke("发现 " + (item.Kind == "mdm" ? "压缩包" : "文件夹") + "：" + item.ChartName);
        }

        void Walk(string directory, int depth)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (depth > 12)
            {
                return;
            }

            if (DirHasInfo(directory))
            {
                try
                {
                    Add(ScanFolder(directory, progress));
                }
                catch (Exception ex)
                {
                    var broken = new ScanItem { Path = System.IO.Path.GetFullPath(directory), Kind = "folder" };
                    broken.Errors.Add("扫描失败：" + ex.Message);
                    Add(broken);
                }

                return;
            }

            string[] entries;
            try
            {
                entries = Directory.GetFileSystemEntries(directory);
            }
            catch
            {
                return;
            }

            Array.Sort(entries, (left, right) => FoldCompare(left, right));
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (Directory.Exists(entry))
                    {
                        var name = System.IO.Path.GetFileName(entry);
                        if (name.Equals(BackupFolderName, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        Walk(entry, depth + 1);
                    }
                    else if (entry.ToLowerInvariant().EndsWith(".mdm", StringComparison.Ordinal))
                    {
                        Add(ScanMdm(entry, progress));
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    // 单个条目异常不影响整体扫描
                }
            }
        }

        foreach (var root in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (File.Exists(root))
                {
                    if (root.ToLowerInvariant().EndsWith(".mdm", StringComparison.Ordinal))
                    {
                        Add(ScanMdm(root, progress));
                    }

                    continue;
                }

                if (!Directory.Exists(root))
                {
                    continue;
                }

                CleanStaleTemps(root);
                Walk(System.IO.Path.GetFullPath(root), 0);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // 单路径异常不影响其它路径
            }
        }

        results.Sort((left, right) => FoldCompare(left.Path, right.Path));
        progress?.Invoke($"扫描完成：共 {results.Count} 项候选，其中 {results.Count(item => item.NeedsFix)} 项需要修复");
        return results;
    }

    /// <summary>清理上次修复被强制中断时留下的临时文件（只删本模组自己的前缀）。</summary>
    private static void CleanStaleTemps(string directory)
    {
        try
        {
            foreach (var stale in Directory.EnumerateFiles(directory, ".chartfixer-*.tmp"))
            {
                try
                {
                    File.Delete(stale);
                }
                catch
                {
                    // ignore
                }
            }
        }
        catch
        {
            // ignore
        }
    }

    // ---------------------------------------------------------------- 备份

    private static string BackupRoot(string source, string? gameDir, string? customAlbumsDir)
    {
        if (!string.IsNullOrEmpty(gameDir) && Directory.Exists(gameDir))
        {
            return System.IO.Path.GetFullPath(gameDir);
        }

        if (!string.IsNullOrEmpty(customAlbumsDir))
        {
            var parent = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(customAlbumsDir));
            if (!string.IsNullOrEmpty(parent))
            {
                return parent;
            }
        }

        var baseDirectory = System.IO.Path.GetFullPath(source);
        if (File.Exists(baseDirectory))
        {
            baseDirectory = System.IO.Path.GetDirectoryName(baseDirectory) ?? baseDirectory;
        }

        return baseDirectory;
    }

    private sealed class BackupConflictException : Exception
    {
        internal BackupConflictException(string message) : base(message)
        {
        }
    }

    private static string PathToken(string path)
    {
        var normalized = System.IO.Path.GetFullPath(path).ToLowerInvariant();
        return Sha256Hex(Encoding.UTF8.GetBytes(normalized))[..8];
    }

    private static List<string>? BackupRelativeParts(string source, string? customAlbumsDir)
    {
        if (string.IsNullOrEmpty(customAlbumsDir))
        {
            return null;
        }

        try
        {
            var parent = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(source)) ?? "";
            var relative = System.IO.Path.GetRelativePath(System.IO.Path.GetFullPath(customAlbumsDir), parent);
            if (relative is "." or "")
            {
                return new List<string>();
            }

            if (System.IO.Path.IsPathRooted(relative) || relative == ".." ||
                relative.StartsWith(".." + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                relative.StartsWith(".." + System.IO.Path.AltDirectorySeparatorChar, StringComparison.Ordinal))
            {
                return null;
            }

            var parts = new List<string>();
            foreach (var part in relative.Split(
                         new[] { System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar },
                         StringSplitOptions.RemoveEmptyEntries))
            {
                if (part is "." or "..")
                {
                    return null;
                }

                parts.Add(SafeFilename(part, "dir"));
            }

            return parts;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static JsonObject? ReadBackupRecord(string backupDir)
    {
        try
        {
            var recordPath = System.IO.Path.Combine(backupDir, "record.json");
            if (!File.Exists(recordPath))
            {
                return null;
            }

            var text = Encoding.UTF8.GetString(File.ReadAllBytes(recordPath)).TrimStart('﻿');
            return JsonUtil.TryParse(text, out var node, out _) ? JsonUtil.Obj(node) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool SameSource(string? left, string right)
    {
        if (string.IsNullOrEmpty(left))
        {
            return false;
        }

        try
        {
            var leftPath = System.IO.Path.GetFullPath(left).TrimEnd(
                System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            var rightPath = System.IO.Path.GetFullPath(right).TrimEnd(
                System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            return string.Equals(leftPath, rightPath, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string UniqueBackupDir(string candidate, string source)
    {
        if (!Directory.Exists(candidate) && !File.Exists(candidate))
        {
            return candidate;
        }

        if (SameSource(JsonUtil.Text(JsonUtil.Get(ReadBackupRecord(candidate), "source_path")), source))
        {
            return candidate;
        }

        var token = PathToken(source);
        var alternative = candidate + "__" + token;
        var index = 2;
        while (Directory.Exists(alternative) || File.Exists(alternative))
        {
            if (SameSource(JsonUtil.Text(JsonUtil.Get(ReadBackupRecord(alternative), "source_path")), source))
            {
                return alternative;
            }

            alternative = candidate + "__" + token + "_" + index.ToString(CultureInfo.InvariantCulture);
            index++;
        }

        return alternative;
    }

    private static bool BytesEqual(byte[] left, byte[] right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (var index = 0; index < left.Length; index++)
        {
            if (left[index] != right[index])
            {
                return false;
            }
        }

        return true;
    }

    private static string? BackupConflict(string backupDir, string source, byte[]? infoBytes)
    {
        var record = ReadBackupRecord(backupDir);
        var recordSource = JsonUtil.Text(JsonUtil.Get(record, "source_path"));
        if (recordSource.Length > 0 && !SameSource(recordSource, source))
        {
            return "备份目录属于另一个源文件：" + recordSource;
        }

        var backupInfoPath = System.IO.Path.Combine(backupDir, "info.json");
        if (File.Exists(backupInfoPath))
        {
            if (infoBytes is null)
            {
                return "现有备份包含 info.json，但当前原谱没有 info.json，无法确认对应关系";
            }

            byte[] existing;
            try
            {
                existing = File.ReadAllBytes(backupInfoPath);
            }
            catch (Exception ex)
            {
                return "读取现有备份失败：" + ex.Message;
            }

            if (!BytesEqual(existing, infoBytes))
            {
                return "现有备份的 info.json 与当前原谱不一致，无法确认对应关系";
            }

            return null;
        }

        if (infoBytes is not null && record is not null)
        {
            var shaNode = JsonUtil.Get(record, "sha256");
            return shaNode is not null && JsonUtil.Text(shaNode).Length > 0
                ? "备份记录存在但 info.json 缺失，无法确认对应关系"
                : "现有备份记录对应没有 info.json 的原谱，无法确认对应关系";
        }

        if (record is null && Directory.Exists(backupDir))
        {
            try
            {
                var occupied = false;
                foreach (var _ in Directory.EnumerateFileSystemEntries(backupDir))
                {
                    occupied = true;
                    break;
                }

                if (occupied)
                {
                    return "备份目录已被占用且缺少 record.json，无法确认对应关系";
                }
            }
            catch (Exception)
            {
                return "备份目录无法读取，无法确认对应关系";
            }
        }

        return null;
    }

    private static string BackupDirFor(ScanItem item, string? gameDir, string? customAlbumsDir)
    {
        var source = System.IO.Path.GetFullPath(item.Path);
        var sourceName = item.Kind == "mdm"
            ? System.IO.Path.GetFileNameWithoutExtension(source)
            : System.IO.Path.GetFileName(source.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar));
        var safeName = SafeFilename(sourceName, "chart");
        var relativeParts = BackupRelativeParts(source, customAlbumsDir);
        if (relativeParts is null)
        {
            // 来源不在 Custom_Albums 内：用“名称 + 路径哈希”保证唯一
            relativeParts = new List<string> { safeName + "__" + PathToken(source) };
        }
        else
        {
            relativeParts.Add(safeName);
        }

        var candidate = System.IO.Path.Combine(
            BackupRoot(source, gameDir, customAlbumsDir),
            BackupFolderName,
            System.IO.Path.Combine(relativeParts.ToArray()));
        return UniqueBackupDir(candidate, source);
    }

    private static string? WriteBackup(string backupDir, ScanItem item, string source, byte[]? infoBytes, string note)
    {
        var conflict = BackupConflict(backupDir, source, infoBytes);
        if (conflict is not null)
        {
            throw new BackupConflictException(conflict);
        }

        Directory.CreateDirectory(backupDir);
        var backupInfoPath = System.IO.Path.Combine(backupDir, "info.json");
        var written = false;
        if (infoBytes is not null && !File.Exists(backupInfoPath))
        {
            WriteBytesAtomic(backupInfoPath, infoBytes);
            written = true;
        }

        var record = new JsonObject
        {
            ["source_path"] = System.IO.Path.GetFullPath(source),
            ["kind"] = item.Kind,
            ["chart_name"] = item.ChartName,
            ["sha256"] = infoBytes is not null ? Sha256Hex(infoBytes) : null,
            ["time"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ["note"] = note,
            ["backup_file"] = infoBytes is not null ? backupInfoPath : null,
            ["backup_written"] = written,
        };
        WriteBytesAtomic(System.IO.Path.Combine(backupDir, "record.json"), JsonUtil.SerializePretty(record));
        return infoBytes is not null ? backupInfoPath : null;
    }

    // ---------------------------------------------------------------- 方案 1：就地修复

    private static void RewriteMdmInfo(string source, byte[] infoBytes)
    {
        var directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(source))!;
        var temp = System.IO.Path.Combine(directory, ".chartfixer-" + Guid.NewGuid().ToString("N") + ".tmp");
        var replaced = false;
        try
        {
            using (var input = ZipFile.OpenRead(source))
            {
                using var output = new ZipArchive(File.Create(temp), ZipArchiveMode.Create);
                var foundInfo = false;
                foreach (var entry in input.Entries)
                {
                    var isDirectory = entry.FullName.EndsWith('/');
                    var rel = NormPkgName(entry.FullName);
                    var data = isDirectory ? Array.Empty<byte>() : ReadEntryBytes(entry);
                    if (!isDirectory && BaseNameLower(rel) == "info.json")
                    {
                        data = infoBytes;
                        foundInfo = true;
                    }

                    var newEntry = output.CreateEntry(entry.FullName,
                        data.Length == 0 ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
                    try
                    {
                        newEntry.LastWriteTime = entry.LastWriteTime;
                    }
                    catch
                    {
                        // ignore invalid timestamps
                    }

                    newEntry.ExternalAttributes = entry.ExternalAttributes;
                    if (data.Length > 0 && !isDirectory)
                    {
                        using var stream = newEntry.Open();
                        stream.Write(data, 0, data.Length);
                    }
                }

                if (!foundInfo)
                {
                    var infoEntry = output.CreateEntry("info.json", CompressionLevel.Optimal);
                    using var stream = infoEntry.Open();
                    stream.Write(infoBytes, 0, infoBytes.Length);
                }
            }

            File.Move(temp, source, true);
            replaced = true;
        }
        finally
        {
            if (!replaced && File.Exists(temp))
            {
                try
                {
                    File.Delete(temp);
                }
                catch
                {
                    // ignore
                }
            }
        }
    }

    private static FixResult ConvertCamInplace(ScanItem item, string? gameDir, string? customAlbumsDir)
    {
        var source = System.IO.Path.GetFullPath(item.Path);
        var payload = item.Payload;
        if (!item.NeedsFix)
        {
            return new FixResult { Item = item, Ok = false, Target = source, Message = "无需修复：info.json 已符合 CAM 规范" };
        }

        var canonical = JsonUtil.SerializeCamInfo(payload.CamInfo ?? new JsonObject());
        var backupDir = BackupDirFor(item, gameDir, customAlbumsDir);
        var note = payload.InfoPresent ? "备份原 info.json" : "原包内没有 info.json，已用 BMS 头/包内容补建";
        var conflict = BackupConflict(backupDir, source, payload.InfoBytes);
        if (conflict is not null)
        {
            return new FixResult
            {
                Item = item,
                Ok = false,
                Target = source,
                Message = "备份冲突：" + conflict + "；已保留原谱不动",
            };
        }

        if (item.Kind == "mdm")
        {
            WriteBackup(backupDir, item, source, payload.InfoBytes, note);
            RewriteMdmInfo(source, canonical);
            var tail = payload.InfoBytes is not null
                ? "；原 info.json 已备份到 " + System.IO.Path.Combine(backupDir, "info.json")
                : "；已补建 info.json";
            return new FixResult { Item = item, Ok = true, Target = source, Message = "已就地修复 .mdm 内的 info.json（CAM 规范）" + tail };
        }

        if (item.Kind != "folder")
        {
            return new FixResult { Item = item, Ok = false, Message = "不支持的谱面类型：" + item.Kind };
        }

        var infoPath = System.IO.Path.Combine(source, "info.json");
        WriteBackup(backupDir, item, source, payload.InfoBytes, note);
        WriteBytesAtomic(infoPath, canonical);
        var folderTail = payload.InfoBytes is not null
            ? "；原 info.json 已备份到 " + System.IO.Path.Combine(backupDir, "info.json")
            : "；已补建 info.json";
        return new FixResult { Item = item, Ok = true, Target = source, Message = "已修复文件夹内的 info.json（CAM 规范）" + folderTail };
    }

    // ---------------------------------------------------------------- 方案 2：转换为 Euterpe 离线谱

    private static string UniqueTarget(string root, string baseName)
    {
        var target = System.IO.Path.Combine(root, baseName);
        var index = 2;
        while (Directory.Exists(target) || File.Exists(target))
        {
            target = System.IO.Path.Combine(root, baseName + " (" + index + ")");
            index++;
        }

        return target;
    }

    private static FixResult ConvertEuterpe(ScanItem item, string? offlineDir)
    {
        if (string.IsNullOrEmpty(offlineDir))
        {
            return new FixResult { Item = item, Ok = false, Message = "找不到 Euterpe_Charts/Offline 目录，无法转换" };
        }

        var payload = item.Payload;
        var fallback = payload.FallbackName.Length > 0
            ? payload.FallbackName
            : System.IO.Path.GetFileNameWithoutExtension(item.Path);
        var baseName = SafeFilename(item.ChartName.Length > 0 ? item.ChartName : fallback);
        var target = UniqueTarget(offlineDir, baseName);

        var manifest = (JsonObject?)JsonUtil.Clone(payload.Manifest);
        if (manifest is null || JsonUtil.Obj(manifest["meta"]) is null)
        {
            return new FixResult { Item = item, Ok = false, Message = "缺少有效的 manifest 数据，无法转换" };
        }

        ApplyMigrationQuirks(manifest);
        Directory.CreateDirectory(target);
        ZipArchive? zip = null;
        try
        {
            zip = item.Kind == "mdm" ? ZipFile.OpenRead(item.Path) : null;
            var entryByName = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            if (zip is not null)
            {
                foreach (var entry in zip.Entries)
                {
                    if (!entry.FullName.EndsWith('/'))
                    {
                        entryByName[NormPkgName(entry.FullName)] = entry;
                    }
                }
            }

            var copiedNames = new List<string>();
            foreach (var rel in payload.Entries)
            {
                var baseNameLower = BaseNameLower(rel);
                if (IgnoredManifestFiles.Contains(baseNameLower) || baseNameLower.StartsWith("info.json.bak", StringComparison.Ordinal)
                    || baseNameLower.StartsWith('.'))
                {
                    continue;
                }

                var safeRel = SafeMemberRelPath(rel);
                if (safeRel is null)
                {
                    continue;
                }

                var targetPath = JoinUnder(target, safeRel);
                if (!IsInside(target, targetPath))
                {
                    continue;
                }

                var parent = System.IO.Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                if (item.Kind == "mdm")
                {
                    if (!entryByName.TryGetValue(rel, out var entry))
                    {
                        continue;
                    }

                    using var sourceStream = entry.Open();
                    using var targetStream = File.Create(targetPath);
                    sourceStream.CopyTo(targetStream);
                }
                else
                {
                    var fullPath = JoinUnder(item.Path, rel);
                    if (!File.Exists(fullPath))
                    {
                        continue;
                    }

                    File.Copy(fullPath, targetPath, true);
                }

                copiedNames.Add(safeRel);
            }

            var files = new JsonObject();
            foreach (var copiedName in copiedNames)
            {
                var fullPath = JoinUnder(target, copiedName);
                if (!File.Exists(fullPath))
                {
                    continue;
                }

                files[copiedName] = new JsonObject
                {
                    ["version"] = 1,
                    ["size"] = new FileInfo(fullPath).Length,
                };
            }

            manifest["files"] = files;
            WriteBytesAtomic(System.IO.Path.Combine(target, "manifest.epk"), MsgPack.Encode(manifest));
        }
        catch
        {
            try
            {
                Directory.Delete(target, true);
            }
            catch
            {
                // ignore
            }

            throw;
        }
        finally
        {
            zip?.Dispose();
        }

        var warnings = new List<string>();
        if (FindEntry(payload.Sizes.Keys, "music.ogg") is null)
        {
            warnings.Add("警告：缺少 music.ogg，Euterpe 可能跳过该谱面");
        }

        var message = "已转换为 Euterpe 离线谱：" + target;
        if (warnings.Count > 0)
        {
            message += "（" + string.Join("；", warnings) + "）";
        }

        return new FixResult { Item = item, Ok = true, Target = target, Message = message };
    }

    // ---------------------------------------------------------------- 执行转换

    internal static List<FixResult> Convert(IReadOnlyList<ScanItem> items, FixPlan plan, string gameDir,
        string? customAlbumsDir, string? offlineDir, Action<FixProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var results = new List<FixResult>();
        var customAlbums = customAlbumsDir ?? FindCustomAlbums(gameDir);
        var offline = offlineDir ?? DefaultOfflineDir(gameDir);
        var total = items.Count;
        var okCount = 0;
        var failCount = 0;

        for (var index = 0; index < items.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = items[index];
            var label = item.ChartName.Length > 0 ? item.ChartName : System.IO.Path.GetFileName(item.Path);
            progress?.Invoke(new FixProgress
            {
                Index = index + 1,
                Total = total,
                Label = label,
                Message = "开始处理：" + label,
                Ok = okCount,
                Fail = failCount,
            });

            FixResult result;
            try
            {
                result = plan == FixPlan.Euterpe
                    ? ConvertEuterpe(item, offline)
                    : ConvertCamInplace(item, gameDir, customAlbums);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                result = new FixResult { Item = item, Ok = false, Message = "转换失败：" + ex.Message };
            }

            results.Add(result);
            if (result.Ok)
            {
                okCount++;
            }
            else
            {
                failCount++;
            }

            progress?.Invoke(new FixProgress
            {
                Index = index + 1,
                Total = total,
                Label = label,
                Message = result.Message,
                Ok = okCount,
                Fail = failCount,
            });
        }

        progress?.Invoke(new FixProgress
        {
            Index = total,
            Total = total,
            Finished = true,
            Ok = okCount,
            Fail = failCount,
            Message = $"转换完成：成功 {okCount}，跳过/失败 {failCount}",
        });

        return results;
    }
}
