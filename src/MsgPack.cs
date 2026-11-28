namespace MuseDashChartFixer;

using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

/// <summary>MessagePack 编解码（仅用于 manifest.epk），与 Python 版 core.py 的编码器逐字节兼容。</summary>
internal static class MsgPack
{
    internal static byte[] Encode(JsonNode? node)
    {
        var output = new List<byte>(1024);
        Pack(node, output);
        return output.ToArray();
    }

    internal static JsonNode? Decode(byte[] data)
    {
        var offset = 0;
        var value = Unpack(data, ref offset);
        if (offset != data.Length)
        {
            throw new InvalidDataException($"msgpack 数据末尾有 {data.Length - offset} 字节多余内容");
        }

        return value;
    }

    private static void Pack(JsonNode? node, List<byte> output)
    {
        switch (node)
        {
            case null:
                output.Add(0xC0);
                return;
            case JsonObject map:
                PackMapHeader(map.Count, output);
                foreach (var pair in map)
                {
                    PackString(pair.Key, output);
                    Pack(pair.Value, output);
                }

                return;
            case JsonArray array:
                PackArrayHeader(array.Count, output);
                foreach (var item in array)
                {
                    Pack(item, output);
                }

                return;
            case JsonValue value:
                PackValue(value, output);
                return;
            default:
                throw new InvalidOperationException("无法编码的 JSON 节点：" + node.GetType().Name);
        }
    }

    private static void PackValue(JsonValue value, List<byte> output)
    {
        if (value.TryGetValue<JsonElement>(out var element))
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Null:
                case JsonValueKind.Undefined:
                    output.Add(0xC0);
                    return;
                case JsonValueKind.True:
                    output.Add(0xC3);
                    return;
                case JsonValueKind.False:
                    output.Add(0xC2);
                    return;
                case JsonValueKind.String:
                    PackString(element.GetString() ?? "", output);
                    return;
                case JsonValueKind.Number:
                    if (element.TryGetInt64(out var integer))
                    {
                        PackInt(integer, output);
                    }
                    else
                    {
                        PackFloat(element.GetDouble(), output);
                    }

                    return;
            }
        }

        if (value.TryGetValue<bool>(out var boolean))
        {
            output.Add(boolean ? (byte)0xC3 : (byte)0xC2);
            return;
        }

        if (value.TryGetValue<string>(out var text))
        {
            PackString(text, output);
            return;
        }

        if (value.TryGetValue<long>(out var longValue))
        {
            PackInt(longValue, output);
            return;
        }

        if (value.TryGetValue<double>(out var doubleValue))
        {
            PackFloat(doubleValue, output);
            return;
        }

        // 兜底：JsonValue.Create(int/short/...) 之类没有直接命中的数字节点，按原始 JSON 文本解析。
        var raw = value.ToJsonString();
        if (raw == "null")
        {
            output.Add(0xC0);
            return;
        }

        if (raw is "true" or "false")
        {
            output.Add(raw == "true" ? (byte)0xC3 : (byte)0xC2);
            return;
        }

        if (raw.Length >= 2 && raw[0] == '"')
        {
            PackString(JsonSerializer.Deserialize<string>(raw) ?? "", output);
            return;
        }

        if (long.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var rawInteger))
        {
            PackInt(rawInteger, output);
            return;
        }

        if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var rawReal))
        {
            PackFloat(rawReal, output);
            return;
        }

        throw new InvalidOperationException("无法编码的 JsonValue：" + raw);
    }

    private static void PackString(string text, List<byte> output)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var length = bytes.Length;
        if (length <= 31)
        {
            output.Add((byte)(0xA0 | length));
        }
        else if (length <= byte.MaxValue)
        {
            output.Add(0xD9);
            output.Add((byte)length);
        }
        else if (length <= ushort.MaxValue)
        {
            output.Add(0xDA);
            output.Add((byte)(length >> 8));
            output.Add((byte)length);
        }
        else
        {
            output.Add(0xDB);
            output.Add((byte)(length >> 24));
            output.Add((byte)(length >> 16));
            output.Add((byte)(length >> 8));
            output.Add((byte)length);
        }

        output.AddRange(bytes);
    }

    private static void PackInt(long value, List<byte> output)
    {
        if (value >= 0)
        {
            if (value <= 0x7F)
            {
                output.Add((byte)value);
            }
            else if (value <= byte.MaxValue)
            {
                output.Add(0xCC);
                output.Add((byte)value);
            }
            else if (value <= ushort.MaxValue)
            {
                output.Add(0xCD);
                output.Add((byte)(value >> 8));
                output.Add((byte)value);
            }
            else if (value <= uint.MaxValue)
            {
                output.Add(0xCE);
                output.Add((byte)(value >> 24));
                output.Add((byte)(value >> 16));
                output.Add((byte)(value >> 8));
                output.Add((byte)value);
            }
            else
            {
                output.Add(0xCF);
                output.Add((byte)(value >> 56));
                output.Add((byte)(value >> 48));
                output.Add((byte)(value >> 40));
                output.Add((byte)(value >> 32));
                output.Add((byte)(value >> 24));
                output.Add((byte)(value >> 16));
                output.Add((byte)(value >> 8));
                output.Add((byte)value);
            }

            return;
        }

        if (value >= -32)
        {
            output.Add((byte)(value & 0xFF));
        }
        else if (value >= -128)
        {
            output.Add(0xD0);
            output.Add((byte)(value & 0xFF));
        }
        else if (value >= -32768)
        {
            output.Add(0xD1);
            output.Add((byte)((value >> 8) & 0xFF));
            output.Add((byte)(value & 0xFF));
        }
        else if (value >= int.MinValue)
        {
            output.Add(0xD2);
            output.Add((byte)((value >> 24) & 0xFF));
            output.Add((byte)((value >> 16) & 0xFF));
            output.Add((byte)((value >> 8) & 0xFF));
            output.Add((byte)(value & 0xFF));
        }
        else
        {
            output.Add(0xD3);
            output.Add((byte)((value >> 56) & 0xFF));
            output.Add((byte)((value >> 48) & 0xFF));
            output.Add((byte)((value >> 40) & 0xFF));
            output.Add((byte)((value >> 32) & 0xFF));
            output.Add((byte)((value >> 24) & 0xFF));
            output.Add((byte)((value >> 16) & 0xFF));
            output.Add((byte)((value >> 8) & 0xFF));
            output.Add((byte)(value & 0xFF));
        }
    }

    private static void PackFloat(double value, List<byte> output)
    {
        output.Add(0xCB);
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(buffer, value);
        output.AddRange(buffer.ToArray());
    }

    private static void PackMapHeader(int count, List<byte> output)
    {
        if (count <= 15)
        {
            output.Add((byte)(0x80 | count));
        }
        else if (count <= ushort.MaxValue)
        {
            output.Add(0xDE);
            output.Add((byte)(count >> 8));
            output.Add((byte)count);
        }
        else
        {
            output.Add(0xDF);
            output.Add((byte)(count >> 24));
            output.Add((byte)(count >> 16));
            output.Add((byte)(count >> 8));
            output.Add((byte)count);
        }
    }

    private static void PackArrayHeader(int count, List<byte> output)
    {
        if (count <= 15)
        {
            output.Add((byte)(0x90 | count));
        }
        else if (count <= ushort.MaxValue)
        {
            output.Add(0xDC);
            output.Add((byte)(count >> 8));
            output.Add((byte)count);
        }
        else
        {
            output.Add(0xDD);
            output.Add((byte)(count >> 24));
            output.Add((byte)(count >> 16));
            output.Add((byte)(count >> 8));
            output.Add((byte)count);
        }
    }

    private static JsonNode? Unpack(byte[] data, ref int offset)
    {
        if (offset >= data.Length)
        {
            throw new InvalidDataException("msgpack 数据不完整");
        }

        var tag = data[offset++];
        if (tag <= 0x7F)
        {
            return JsonValue.Create((long)tag);
        }

        if (tag >= 0xE0)
        {
            return JsonValue.Create((long)(sbyte)tag);
        }

        if ((tag & 0xF0) == 0x80)
        {
            return UnpackMap(data, ref offset, tag & 0x0F);
        }

        if ((tag & 0xF0) == 0x90)
        {
            return UnpackArray(data, ref offset, tag & 0x0F);
        }

        if ((tag & 0xE0) == 0xA0)
        {
            return JsonValue.Create(ReadString(data, ref offset, tag & 0x1F));
        }

        switch (tag)
        {
            case 0xC0:
                return null;
            case 0xC2:
                return JsonValue.Create(false);
            case 0xC3:
                return JsonValue.Create(true);
            case 0xC4:
                return JsonValue.Create(Convert.ToBase64String(ReadBytes(data, ref offset, data[offset])));
            case 0xC5:
            {
                var length = (data[offset] << 8) | data[offset + 1];
                offset += 2;
                return JsonValue.Create(Convert.ToBase64String(ReadBytes(data, ref offset, length)));
            }

            case 0xC6:
            {
                var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
                offset += 4;
                return JsonValue.Create(Convert.ToBase64String(ReadBytes(data, ref offset, (int)length)));
            }

            case 0xCA:
            {
                var raw = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset, 4));
                offset += 4;
                return JsonValue.Create((double)BitConverter.Int32BitsToSingle(raw));
            }

            case 0xCB:
            {
                var raw = BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(offset, 8));
                offset += 8;
                return JsonValue.Create(BitConverter.Int64BitsToDouble(raw));
            }

            case 0xCC:
                return JsonValue.Create((long)data[offset++]);
            case 0xCD:
            {
                var value = (data[offset] << 8) | data[offset + 1];
                offset += 2;
                return JsonValue.Create((long)value);
            }

            case 0xCE:
            {
                var value = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
                offset += 4;
                return JsonValue.Create((long)value);
            }

            case 0xCF:
            {
                var value = BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(offset, 8));
                offset += 8;
                return JsonValue.Create((long)value);
            }

            case 0xD0:
                return JsonValue.Create((long)(sbyte)data[offset++]);
            case 0xD1:
            {
                var value = BinaryPrimitives.ReadInt16BigEndian(data.AsSpan(offset, 2));
                offset += 2;
                return JsonValue.Create((long)value);
            }

            case 0xD2:
            {
                var value = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset, 4));
                offset += 4;
                return JsonValue.Create((long)value);
            }

            case 0xD3:
            {
                var value = BinaryPrimitives.ReadInt64BigEndian(data.AsSpan(offset, 8));
                offset += 8;
                return JsonValue.Create(value);
            }

            case 0xD9:
            {
                var length = data[offset++];
                return JsonValue.Create(ReadString(data, ref offset, length));
            }

            case 0xDA:
            {
                var length = (data[offset] << 8) | data[offset + 1];
                offset += 2;
                return JsonValue.Create(ReadString(data, ref offset, length));
            }

            case 0xDB:
            {
                var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
                offset += 4;
                return JsonValue.Create(ReadString(data, ref offset, (int)length));
            }

            case 0xDC:
            {
                var length = (data[offset] << 8) | data[offset + 1];
                offset += 2;
                return UnpackArray(data, ref offset, length);
            }

            case 0xDD:
            {
                var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
                offset += 4;
                return UnpackArray(data, ref offset, (int)length);
            }

            case 0xDE:
            {
                var length = (data[offset] << 8) | data[offset + 1];
                offset += 2;
                return UnpackMap(data, ref offset, length);
            }

            case 0xDF:
            {
                var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset, 4));
                offset += 4;
                return UnpackMap(data, ref offset, (int)length);
            }

            default:
                throw new InvalidDataException($"不支持的 msgpack 类型标记：0x{tag:X2}");
        }
    }

    private static JsonArray UnpackArray(byte[] data, ref int offset, int length)
    {
        var array = new JsonArray();
        for (var i = 0; i < length; i++)
        {
            array.Add(Unpack(data, ref offset));
        }

        return array;
    }

    private static JsonObject UnpackMap(byte[] data, ref int offset, int length)
    {
        var map = new JsonObject();
        for (var i = 0; i < length; i++)
        {
            var key = Unpack(data, ref offset)?.GetValue<string>() ?? "";
            map[key] = Unpack(data, ref offset);
        }

        return map;
    }

    private static string ReadString(byte[] data, ref int offset, int length)
    {
        var bytes = ReadBytes(data, ref offset, length);
        return Encoding.UTF8.GetString(bytes);
    }

    private static byte[] ReadBytes(byte[] data, ref int offset, int length)
    {
        if (offset + length > data.Length)
        {
            throw new InvalidDataException("msgpack 数据不完整");
        }

        var bytes = new byte[length];
        Array.Copy(data, offset, bytes, 0, length);
        offset += length;
        return bytes;
    }
}
