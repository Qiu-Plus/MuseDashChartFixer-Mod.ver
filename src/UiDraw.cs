namespace MuseDashChartFixer;

using UnityEngine;

/// <summary>
/// IMGUI 绘制小工具：用预生成的抗锯齿蒙版纹理绘制圆角面板/描边/阴影/圆点，
/// 避免逐行矩形填充在圆角处出现的锯齿（"毛躁"感）。
/// </summary>
internal static class UiDraw
{
    private enum MaskKind
    {
        Fill,
        Border,
        Shadow,
    }

    private readonly struct MaskKey : IEquatable<MaskKey>
    {
        private readonly int _width;
        private readonly int _height;
        private readonly int _radiusX4;
        private readonly int _borderX4;
        private readonly int _spread;
        private readonly MaskKind _kind;

        internal MaskKey(int width, int height, float radius, float borderWidth, float spread, MaskKind kind)
        {
            _width = Mathf.Max(1, width);
            _height = Mathf.Max(1, height);
            _radiusX4 = Mathf.RoundToInt(radius * 4f);
            _borderX4 = Mathf.RoundToInt(borderWidth * 4f);
            _spread = Mathf.Max(0, Mathf.RoundToInt(spread));
            _kind = kind;
        }

        public bool Equals(MaskKey other) =>
            _width == other._width && _height == other._height && _radiusX4 == other._radiusX4
            && _borderX4 == other._borderX4 && _spread == other._spread && _kind == other._kind;

        public override bool Equals(object? obj) => obj is MaskKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = _width;
                hash = (hash * 397) ^ _height;
                hash = (hash * 397) ^ _radiusX4;
                hash = (hash * 397) ^ _borderX4;
                hash = (hash * 397) ^ _spread;
                hash = (hash * 397) ^ (int)_kind;
                return hash;
            }
        }
    }

    private static readonly Dictionary<MaskKey, Texture2D> Masks = new();
    private static readonly Color32 White32 = new(255, 255, 255, 255);

    internal static Texture2D White => Texture2D.whiteTexture;

    // ---------------------------------------------------------------- 基础矩形

    internal static void Fill(Rect rect, Color color)
    {
        if (rect.width <= 0.5f || rect.height <= 0.5f)
        {
            return;
        }

        var old = GUI.color;
        GUI.color = Multiply(old, color);
        GUI.DrawTexture(rect, White);
        GUI.color = old;
    }

    // ---------------------------------------------------------------- 圆角面板

    internal static void Panel(Rect rect, Color fill, float radius)
    {
        DrawMask(rect, fill, GetMask(rect, radius, 0f, 0f, MaskKind.Fill), 0);
    }

    internal static void PanelWithBorder(Rect rect, Color fill, float radius, Color border, float borderWidth)
    {
        DrawMask(rect, fill, GetMask(rect, radius, 0f, 0f, MaskKind.Fill), 0);
        DrawMask(rect, border, GetMask(rect, radius, borderWidth, 0f, MaskKind.Border), 0);
    }

    internal static void Border(Rect rect, Color border, float radius, float borderWidth)
    {
        DrawMask(rect, border, GetMask(rect, radius, borderWidth, 0f, MaskKind.Border), 0);
    }

    internal static void Shadow(Rect rect, Color color, float radius, float spread)
    {
        var mask = GetMask(rect, radius, 0f, spread, MaskKind.Shadow);
        var pad = Mathf.Max(0, Mathf.RoundToInt(spread));
        DrawMask(rect, color, mask, pad);
    }

    internal static void Circle(Vector2 center, float radius, Color color)
    {
        Panel(new Rect(center.x - radius, center.y - radius, radius * 2f, radius * 2f), color, radius);
    }

    internal static void Ring(Vector2 center, float radius, float thickness, Color color)
    {
        Border(new Rect(center.x - radius, center.y - radius, radius * 2f, radius * 2f), color, radius, thickness);
    }

    // ---------------------------------------------------------------- 文本 / 按钮

    /// <summary>把文本裁到指定宽度（超出时加省略号），避免中文被硬切。</summary>
    internal static string Fit(string text, GUIStyle style, float maxWidth)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 1f)
        {
            return "";
        }

        if (style.CalcSize(new GUIContent(text)).x <= maxWidth)
        {
            return text;
        }

        const string ellipsis = "…";
        var length = text.Length;
        while (length > 0)
        {
            var candidate = text[..length].TrimEnd() + ellipsis;
            if (style.CalcSize(new GUIContent(candidate)).x <= maxWidth)
            {
                return candidate;
            }

            length--;
        }

        return ellipsis;
    }

    /// <summary>按钮绘制（点击判定由窗口统一处理）；hover 为 0~1 的平滑悬停值。</summary>
    internal static void Button(Rect rect, string text, GUIStyle style, bool primary, bool enabled, float hover)
    {
        hover = Mathf.Clamp01(hover);
        float radius = Mathf.Min(10f, rect.height * 0.32f);
        Color background;
        Color border;
        Color textColor;

        if (!enabled)
        {
            background = new Color(0.18f, 0.20f, 0.26f, 0.75f);
            border = new Color(0.28f, 0.31f, 0.38f, 0.6f);
            textColor = new Color(0.55f, 0.60f, 0.68f, 0.9f);
        }
        else if (primary)
        {
            background = Color.Lerp(new Color(0.34f, 0.82f, 0.96f, 1f), new Color(0.47f, 0.93f, 1f, 1f), hover);
            border = Color.Lerp(new Color(0.24f, 0.65f, 0.80f, 0.9f), new Color(0.36f, 0.78f, 0.92f, 1f), hover);
            textColor = new Color(0.03f, 0.09f, 0.13f, 1f);
        }
        else
        {
            background = Color.Lerp(new Color(1f, 1f, 1f, 0.045f), new Color(1f, 1f, 1f, 0.11f), hover);
            border = Color.Lerp(new Color(0.36f, 0.42f, 0.52f, 0.65f), new Color(0.45f, 0.78f, 0.92f, 0.7f), hover);
            textColor = new Color(0.86f, 0.90f, 0.96f, 1f);
        }

        PanelWithBorder(rect, background, radius, border, 1f);

        var old = style.normal.textColor;
        style.normal.textColor = textColor;
        GUI.Label(rect, text, style);
        style.normal.textColor = old;
    }

    // ---------------------------------------------------------------- 蒙版纹理

    /// <summary>提前生成弹窗会用到的主要蒙版，避免第一次弹出时卡一下。</summary>
    internal static void PrewarmPanel(Rect rect, float radius, float borderWidth, float spread)
    {
        GetMask(rect, radius, 0f, 0f, MaskKind.Fill);
        if (borderWidth > 0f)
        {
            GetMask(rect, radius, borderWidth, 0f, MaskKind.Border);
        }

        if (spread > 0f)
        {
            GetMask(rect, radius, 0f, spread, MaskKind.Shadow);
        }
    }

    private static Texture2D GetMask(Rect rect, float radius, float borderWidth, float spread, MaskKind kind)
    {
        var width = Mathf.Max(1, Mathf.CeilToInt(rect.width));
        var height = Mathf.Max(1, Mathf.CeilToInt(rect.height));
        var key = new MaskKey(width, height, radius, borderWidth, spread, kind);
        if (Masks.TryGetValue(key, out var cached) && cached != null)
        {
            return cached;
        }

        var texture = BuildMask(key, width, height, radius, borderWidth, Mathf.Max(0, Mathf.RoundToInt(spread)), kind);
        if (Masks.Count > 160)
        {
            foreach (var old in Masks.Values)
            {
                if (old != null)
                {
                    UnityEngine.Object.Destroy(old);
                }
            }

            Masks.Clear();
        }

        Masks[key] = texture;
        return texture;
    }

    private static Texture2D BuildMask(MaskKey key, int width, int height, float radius, float borderWidth, int spread, MaskKind kind)
    {
        var pad = kind == MaskKind.Shadow ? spread : 0;
        var totalWidth = width + pad * 2;
        var totalHeight = height + pad * 2;
        var pixels = new Color32[totalWidth * totalHeight];

        var radiusClamped = Mathf.Clamp(radius, 0f, Mathf.Min(width, height) * 0.5f);
        var halfWidth = width * 0.5f;
        var halfHeight = height * 0.5f;
        var centerX = totalWidth * 0.5f;
        var centerY = totalHeight * 0.5f;

        for (var y = 0; y < totalHeight; y++)
        {
            var localY = y + 0.5f - centerY;
            for (var x = 0; x < totalWidth; x++)
            {
                var localX = x + 0.5f - centerX;
                var distance = RoundedBoxDistance(localX, localY, halfWidth, halfHeight, radiusClamped);

                float alpha;
                switch (kind)
                {
                    case MaskKind.Border:
                    {
                        var ring = Mathf.Abs(distance + borderWidth * 0.5f);
                        alpha = Mathf.Clamp01(borderWidth * 0.5f - ring + 0.5f);
                        break;
                    }

                    case MaskKind.Shadow:
                    {
                        // 只在面板外侧投影，边缘用 smoothstep 过渡，得到柔和阴影
                        var outside = Mathf.Max(distance, 0f);
                        var t = Mathf.Clamp01(1f - outside / Mathf.Max(1f, spread));
                        alpha = t * t * (3f - 2f * t);
                        alpha *= 0.9f;
                        break;
                    }

                    default:
                        alpha = Mathf.Clamp01(0.5f - distance);
                        break;
                }

                var a = (byte)Mathf.RoundToInt(alpha * 255f);
                pixels[y * totalWidth + x] = new Color32(255, 255, 255, a);
            }
        }

        var texture = new Texture2D(totalWidth, totalHeight, TextureFormat.RGBA32, false)
        {
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp,
            hideFlags = HideFlags.DontUnloadUnusedAsset,
            name = $"MDCF_Panel_{kind}_{totalWidth}x{totalHeight}",
        };
        texture.SetPixels32(pixels);
        texture.Apply(false, false);
        return texture;
    }

    private static float RoundedBoxDistance(float x, float y, float halfWidth, float halfHeight, float radius)
    {
        var qx = Mathf.Abs(x) - (halfWidth - radius);
        var qy = Mathf.Abs(y) - (halfHeight - radius);
        var outsideX = Mathf.Max(qx, 0f);
        var outsideY = Mathf.Max(qy, 0f);
        var outside = Mathf.Sqrt(outsideX * outsideX + outsideY * outsideY);
        var inside = Mathf.Min(Mathf.Max(qx, qy), 0f);
        return outside + inside - radius;
    }

    private static void DrawMask(Rect rect, Color tint, Texture2D texture, int pad)
    {
        var old = GUI.color;
        GUI.color = Multiply(old, tint);
        GUI.DrawTexture(new Rect(rect.x - pad, rect.y - pad, rect.width + pad * 2f, rect.height + pad * 2f),
            texture, ScaleMode.StretchToFill, true);
        GUI.color = old;
    }

    private static Color Multiply(Color left, Color right) =>
        new(left.r * right.r, left.g * right.g, left.b * right.b, left.a * right.a);
}
