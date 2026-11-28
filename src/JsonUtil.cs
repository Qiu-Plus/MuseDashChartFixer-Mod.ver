namespace MuseDashChartFixer;

using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>JsonNode 动态读写辅助，行为对齐 Python 版 core.py 里的 _text/_pick_text/_parse_positive_number。</summary>
internal static class JsonUtil
{
    internal readonly struct NumValue
    {
        public readonly double Value;
        public readonly bool IsInteger;

        public NumValue(double value, bool isInteger)
        {
            Value = value;
            IsInteger = isInteger;
        }
    }

    private static readonly JsonSerializerOptions CamJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    internal static JsonObject? Obj(JsonNode? node) => node as JsonObject;

    internal static JsonArray? Arr(JsonNode? node) => node as JsonArray;

    internal static JsonNode? Get(JsonObject? obj, string key)
    {
        if (obj is null)
        {
            return null;
        }

        return obj.TryGetPropertyValue(key, out var value) ? value : null;
    }

    internal static bool Has(JsonObject? obj, string key) => obj is not null && obj.ContainsKey(key);

    /// <summary>数字格式化成不带多余 0 的文本（94.1 → "94.1"，160.0 → "160"）。</summary>
    internal static string NumberText(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return "";
        }

        if (value == Math.Floor(value) && Math.Abs(value) < 1e16)
        {
            return ((long)value).ToString(CultureInfo.InvariantCulture);
        }

        var text = value.ToString("0.######", CultureInfo.InvariantCulture);
        return text.Length == 0 ? "0" : text;
    }

    /// <summary>把任意 JSON 值安全地转成文本（None/bool/对象/数组 → 空串）。</summary>
    internal static string Text(JsonNode? node)
    {
        if (node is null)
        {
            return "";
        }

        if (node is JsonValue value)
        {
            if (TryGetElement(value, out var element))
            {
                return element.ValueKind switch
                {
                    JsonValueKind.String => element.GetString() ?? "",
                    JsonValueKind.Number => NumberText(element.GetDouble()),
                    _ => "",
                };
            }

            if (value.TryGetValue<string>(out var text))
            {
                return text;
            }

            if (TryGetNumber(value, out var number, out var isInteger))
            {
                return isInteger ? ((long)number).ToString(CultureInfo.InvariantCulture) : NumberText(number);
            }
        }

        return "";
    }

    /// <summary>按顺序取第一个非空文本。</summary>
    internal static string PickText(params JsonNode?[] values)
    {
        foreach (var value in values)
        {
            var text = Text(value).Trim();
            if (text.Length > 0)
            {
                return text;
            }
        }

        return "";
    }

    internal static string PickText(string fallback, params JsonNode?[] values)
    {
        var text = PickText(values);
        return text.Length > 0 ? text : fallback;
    }

    /// <summary>解析正数（bpm 等）；非法/非正返回 null。整数保持整数标记。</summary>
    internal static NumValue? ParsePositiveNumber(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var text))
            {
                return ParsePositiveText(text);
            }

            if (TryGetNumber(value, out var number, out var isInteger))
            {
                if (double.IsNaN(number) || double.IsInfinity(number) || number <= 0)
                {
                    return null;
                }

                return new NumValue(number, isInteger);
            }
        }

        return null;
    }

    internal static NumValue? ParsePositiveText(string text)
    {
        var normalized = text.Trim().Replace(",", "");
        if (normalized.Length == 0)
        {
            return null;
        }

        if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return null;
        }

        if (double.IsNaN(number) || double.IsInfinity(number) || number <= 0)
        {
            return null;
        }

        return new NumValue(number, number == Math.Floor(number) && Math.Abs(number) < 1e16);
    }

    /// <summary>难度值文本：字符串原样（去空白），数字转文本，其他为空。</summary>
    internal static string RatingText(JsonNode? node)
    {
        if (node is null)
        {
            return "";
        }

        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var text))
            {
                return text.Trim();
            }

            if (TryGetNumber(value, out var number, out var isInteger))
            {
                return isInteger ? ((long)number).ToString(CultureInfo.InvariantCulture) : NumberText(number);
            }
        }

        return "";
    }

    internal static bool TryGetBool(JsonNode? node, out bool result)
    {
        result = false;
        if (node is JsonValue value && value.TryGetValue<bool>(out var b))
        {
            result = b;
            return true;
        }

        return false;
    }

    internal static bool TryNumber(JsonNode? node, out double number, out bool isInteger)
    {
        if (node is JsonValue value)
        {
            return TryGetNumber(value, out number, out isInteger);
        }

        number = 0;
        isInteger = false;
        return false;
    }

    internal static JsonValue NumNode(double value, bool isInteger)
    {
        return isInteger ? JsonValue.Create((long)value) : JsonValue.Create(value);
    }

    internal static JsonNode? Clone(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }

        return JsonNode.Parse(node.ToJsonString(CompactJsonOptions));
    }

    /// <summary>解析 JSON 文本（严格，与 Python json.loads 大致一致）。</summary>
    internal static bool TryParse(string text, out JsonNode? node, out string error)
    {
        node = null;
        error = "";
        try
        {
            node = JsonNode.Parse(text);
            return true;
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>CAM info.json 序列化：UTF-8 无 BOM、2 空格缩进、非 ASCII 原样、CRLF 换行。</summary>
    internal static byte[] SerializeCamInfo(JsonObject info)
    {
        var text = info.ToJsonString(CamJsonOptions).Replace("\r\n", "\n").Replace("\n", "\r\n");
        if (!text.EndsWith("\r\n", StringComparison.Ordinal))
        {
            text += "\r\n";
        }

        return new UTF8Encoding(false).GetBytes(text);
    }

    internal static byte[] SerializePretty(JsonObject obj)
    {
        var text = obj.ToJsonString(CamJsonOptions).Replace("\r\n", "\n");
        return new UTF8Encoding(false).GetBytes(text);
    }

    private static bool TryGetElement(JsonValue value, out JsonElement element)
    {
        element = default;
        try
        {
            if (value.TryGetValue<JsonElement>(out var parsed))
            {
                element = parsed;
                return true;
            }
        }
        catch
        {
            // 忽略：非 Element 支持的节点
        }

        return false;
    }

    private static bool TryGetNumber(JsonValue value, out double number, out bool isInteger)
    {
        number = 0;
        isInteger = false;

        if (value.TryGetValue<long>(out var integer))
        {
            number = integer;
            isInteger = true;
            return true;
        }

        if (value.TryGetValue<double>(out var real))
        {
            number = real;
            isInteger = number == Math.Floor(number) && Math.Abs(number) < 1e16;
            return true;
        }

        if (TryGetElement(value, out var element) && element.ValueKind == JsonValueKind.Number)
        {
            if (element.TryGetInt64(out var elementInteger))
            {
                number = elementInteger;
                isInteger = true;
                return true;
            }

            if (element.TryGetDouble(out var elementReal))
            {
                number = elementReal;
                isInteger = number == Math.Floor(number) && Math.Abs(number) < 1e16;
                return true;
            }
        }

        return false;
    }
}
