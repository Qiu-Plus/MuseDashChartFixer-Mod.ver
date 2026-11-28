namespace MuseDashChartFixer;

using System.Diagnostics;
using UnityEngine;

/// <summary>居中的谱面修复弹窗（IMGUI）。风格参考 Euterpe 模组的深色半透明面板。</summary>
internal static class FixerWindow
{
    private enum UiState
    {
        Hidden,
        Idle,
        Fixing,
        Done,
    }

    // 配色：深蓝黑底 + 青色强调，与 Euterpe / AccLineChart 风格一致
    private static readonly Color WindowColor = new(0.055f, 0.063f, 0.090f, 0.975f);
    private static readonly Color HeaderColor = new(0.085f, 0.098f, 0.140f, 0.99f);
    private static readonly Color CardColor = new(0.080f, 0.092f, 0.128f, 0.96f);
    private static readonly Color BorderColor = new(0.245f, 0.285f, 0.375f, 0.85f);
    private static readonly Color Accent = new(0.36f, 0.84f, 0.98f, 1f);
    private static readonly Color AccentSoft = new(0.36f, 0.84f, 0.98f, 0.14f);
    private static readonly Color AccentLine = new(0.36f, 0.84f, 0.98f, 0.75f);
    private static readonly Color TextColor = new(0.90f, 0.93f, 0.98f, 1f);
    private static readonly Color TextDim = new(0.58f, 0.64f, 0.75f, 1f);
    private static readonly Color TextFaint = new(0.40f, 0.46f, 0.56f, 1f);
    private static readonly Color WarnColor = new(1f, 0.74f, 0.30f, 1f);
    private static readonly Color GoodColor = new(0.40f, 0.91f, 0.60f, 1f);
    private static readonly Color BadColor = new(1f, 0.38f, 0.42f, 1f);
    private static readonly Color OverlayColor = new(0.008f, 0.012f, 0.024f, 0.58f);
    private static readonly Color ShadowColor = new(0f, 0f, 0f, 0.38f);

    private static readonly string[] PlanTitles = { "方案 1 · 就地修复 .mdm", "方案 2 · 转换为 Euterpe 离线谱" };
    private static readonly string[] PlanDescriptions =
    {
        "把包内 info.json 重写为合法 CAM 格式（自动备份原件）。重启游戏后由 Euterpe 重新导入；.mdm 只保留前三个难度。",
        "复制为 Euterpe_Charts/Offline/<谱面名>/ 并写入 manifest.epk（原生格式，不改原 .mdm）。已转换的谱面下次启动不再重复提示。",
    };
    private static readonly string[] PlanTags = { "推荐", "更稳" };

    private static bool _visible;
    private static UiState _state = UiState.Hidden;
    private static List<ScanItem> _items = new();
    private static FixPlan _plan = FixPlan.Cam;
    private static FixPlan _appliedPlan = FixPlan.Cam;
    private static bool _pendingConfirm;
    private static float _shownAt;
    private static float _appearAlpha = 1f;
    private static float _progressShown;
    private static readonly float[] _hover = new float[6];
    private static List<FixResult>? _results;

    private static Rect _windowRect;
    private static Rect _headerRect;
    private static Rect _listCard;
    private static Rect _planCard;
    private static Rect _listView;
    private static Rect _cancelRect;
    private static Rect _confirmRect;
    private static Rect _backupRect;
    private static readonly Rect[] _planRects = new Rect[2];
    private static float _scale = 1f;

    private static float _listContentHeight;
    private static float _listScroll;

    private static GUIStyle? _titleStyle;
    private static GUIStyle? _subtitleStyle;
    private static GUIStyle? _sectionStyle;
    private static GUIStyle? _rowTitleStyle;
    private static GUIStyle? _rowSubStyle;
    private static GUIStyle? _bodyStyle;
    private static GUIStyle? _smallStyle;
    private static GUIStyle? _buttonStyle;
    private static GUIStyle? _centerStyle;
    private static GUIStyle? _wrapStyle;
    private static GUIStyle? _rightStyle;
    private static Font? _font;
    private static bool _stylesReady;
    private static bool _stylesDirty = true;
    private static float _styleScale = -1f;
    private static bool _prewarmRequested;

    internal static bool Visible => _visible;

    internal static void RequestPrewarm()
    {
        if (_visible)
        {
            return;
        }

        _prewarmRequested = true;
        _stylesDirty = true;
    }

    internal static void Show(List<ScanItem> items)
    {
        try
        {
            _items = items.ToList();
            foreach (var item in _items)
            {
                item.Status = "pending";
                item.StatusMessage = "";
                item.StatusDetail = "";
            }

            _results = null;
            _plan = FixPlan.Cam;
            _pendingConfirm = false;
            _listScroll = 0f;
            _state = UiState.Idle;
            _shownAt = Time.realtimeSinceStartup;
            _appearAlpha = 0f;
            _progressShown = 0f;
            for (var i = 0; i < _hover.Length; i++)
            {
                _hover[i] = 0f;
            }

            _visible = true;
            RequestPrewarm();

            MelonLogger.Msg($"[MDCF] 弹出修复窗口：{_items.Count} 个损坏谱面");
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("[MDCF] 显示修复窗口失败：" + ex.Message);
        }
    }

    internal static void Hide()
    {
        _visible = false;
        _state = UiState.Hidden;
        _pendingConfirm = false;
    }

    /// <summary>调试用：相当于点击「就这么办」。</summary>
    internal static void DebugConfirm()
    {
        if (_visible && _state == UiState.Idle)
        {
            _pendingConfirm = true;
        }
    }

    internal static void Tick()
    {
        try
        {
            if (!_visible)
            {
                return;
            }

            if (_pendingConfirm && _state == UiState.Idle)
            {
                _pendingConfirm = false;
                StartFixing();
            }

            if (_state == UiState.Fixing && FixerService.FixFinished)
            {
                ApplyResults();
            }
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("[MDCF] UI tick failed: " + ex.Message);
        }
    }

    private static void StartFixing()
    {
        _appliedPlan = _plan;
        _state = UiState.Fixing;
        foreach (var item in _items)
        {
            item.Status = "pending";
            item.StatusMessage = "";
            item.StatusDetail = "";
        }

        FixerService.StartFix(_plan);
    }

    private static void ApplyResults()
    {
        var results = FixerService.Results;
        _results = results;

        var byItem = new Dictionary<ScanItem, FixResult>();
        foreach (var result in results)
        {
            if (result.Item is not null)
            {
                byItem[result.Item] = result;
            }
        }

        foreach (var item in _items)
        {
            if (byItem.TryGetValue(item, out var result))
            {
                item.Status = result.Ok ? "ok" : "fail";
                item.StatusMessage = result.Message;
            }
            else
            {
                item.Status = "fail";
                item.StatusMessage = "未处理";
            }
        }

        _state = UiState.Done;
        var ok = results.Count(result => result.Ok);
        var fail = results.Count - ok;
        MelonLogger.Msg($"[MDCF] 修复结束：成功 {ok}，失败 {fail}" + (FixerService.FixError.Length > 0 ? "，异常：" + FixerService.FixError : ""));
    }

    private static void OpenFolder(string path, string label)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "\"" + path + "\"",
                    UseShellExecute = true,
                });
            }
        }
        catch (Exception ex)
        {
            MelonLogger.Warning($"[MDCF] 打开{label}失败：" + ex.Message);
        }
    }

    private static void OpenResultFolder()
    {
        if (_appliedPlan == FixPlan.Euterpe)
        {
            OpenFolder(FixerService.OfflineDirectory, "输出目录");
        }
        else
        {
            OpenFolder(FixerService.BackupRoot, "备份目录");
        }
    }

    internal static void OnGUI()
    {
        try
        {
            if (_prewarmRequested && !_visible)
            {
                ComputeLayout();
                EnsureStyles();
                PrewarmMasks();
                _prewarmRequested = false;
                return;
            }

            if (!_visible)
            {
                return;
            }

            if (!_stylesReady || Mathf.Abs(_scale - _styleScale) > 0.02f)
            {
                _stylesDirty = true;
            }

            ComputeLayout();
            EnsureStyles();
            UpdateHover(Event.current);
            HandleInput(Event.current);

            if (Event.current.type != EventType.Repaint)
            {
                return;
            }

            Draw();
        }
        catch (Exception ex)
        {
            MelonLogger.Warning("[MDCF] OnGUI failed: " + ex.Message);
            Hide();
        }
    }

    // ------------------------------------------------------------------ 样式

    private static void EnsureStyles()
    {
        if (_stylesReady && !_stylesDirty)
        {
            return;
        }

        _font = ResolveFont();
        var s = Mathf.Clamp(_scale, 0.62f, 1.7f);
        int F(float size) => Mathf.Max(9, Mathf.RoundToInt(size * s));

        _titleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = F(20f),
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleLeft,
            clipping = TextClipping.Overflow,
            normal = { textColor = TextColor },
        };
        _subtitleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = F(11.5f),
            alignment = TextAnchor.MiddleLeft,
            clipping = TextClipping.Overflow,
            normal = { textColor = TextDim },
        };
        _sectionStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = F(14f),
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleLeft,
            clipping = TextClipping.Overflow,
            normal = { textColor = TextColor },
        };
        _rowTitleStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = F(13.5f),
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleLeft,
            clipping = TextClipping.Clip,
            normal = { textColor = TextColor },
        };
        _rowSubStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = F(11.5f),
            alignment = TextAnchor.MiddleLeft,
            clipping = TextClipping.Clip,
            normal = { textColor = TextDim },
        };
        _bodyStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = F(12.5f),
            alignment = TextAnchor.MiddleLeft,
            clipping = TextClipping.Overflow,
            normal = { textColor = TextDim },
        };
        _smallStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = F(11f),
            alignment = TextAnchor.MiddleLeft,
            clipping = TextClipping.Overflow,
            normal = { textColor = TextFaint },
        };
        _buttonStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = F(14.5f),
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter,
            clipping = TextClipping.Clip,
            normal = { textColor = TextColor },
        };
        _centerStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = F(13f),
            alignment = TextAnchor.MiddleCenter,
            clipping = TextClipping.Overflow,
            normal = { textColor = TextDim },
        };
        _rightStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = F(11.5f),
            alignment = TextAnchor.MiddleRight,
            clipping = TextClipping.Overflow,
            normal = { textColor = TextDim },
        };
        _wrapStyle = new GUIStyle(GUI.skin.label)
        {
            fontSize = F(11.5f),
            wordWrap = true,
            alignment = TextAnchor.UpperLeft,
            clipping = TextClipping.Clip,
            normal = { textColor = TextDim },
        };

        if (_font is null)
        {
            return;
        }

        foreach (var style in new[]
                 {
                     _titleStyle, _subtitleStyle, _sectionStyle, _rowTitleStyle, _rowSubStyle, _bodyStyle,
                     _smallStyle, _buttonStyle, _centerStyle, _rightStyle, _wrapStyle,
                 })
        {
            style.font = _font;
        }

        _stylesReady = true;
        _stylesDirty = false;
        _styleScale = _scale;
        MelonLogger.Msg("[MDCF] 样式就绪，字体：" + (_font.name.Length > 0 ? _font.name : "default"));
    }

    private static Font ResolveFont()
    {
        try
        {
            var fonts = Resources.FindObjectsOfTypeAll<Font>();
            Font? best = null;
            var bestScore = int.MinValue;
            foreach (var font in fonts)
            {
                if (font == null || string.IsNullOrEmpty(font.name))
                {
                    continue;
                }

                var name = font.name;
                var score = 0;
                if (name.Contains("SourceHanSans") || name.Contains("Source Han Sans"))
                {
                    score += 4;
                    if (name.Contains("CN") || name.Contains("SC") || name.Contains("Chinese"))
                    {
                        score += 4;
                    }

                    if (name.Contains("Normal") || name.Contains("Regular") || name.Contains("Medium"))
                    {
                        score += 3;
                    }
                    else if (name.Contains("Bold") || name.Contains("Heavy"))
                    {
                        score -= 1;
                    }
                }
                else if (name.Contains("YaHei") || name.Contains("SimHei") || name.Contains("Noto Sans"))
                {
                    score += 3;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    best = font;
                }
            }

            if (best is not null && bestScore > 0)
            {
                return best;
            }
        }
        catch
        {
            // ignore
        }

        foreach (var name in new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "Noto Sans CJK SC", "Segoe UI", "Arial" })
        {
            try
            {
                var font = Font.CreateDynamicFontFromOSFont(name, 18);
                if (font is not null)
                {
                    return font;
                }
            }
            catch
            {
                // try next
            }
        }

        return GUI.skin.font;
    }

    // ------------------------------------------------------------------ 布局

    private static void ComputeLayout()
    {
        const float baseWidth = 920f;
        const float baseHeight = 560f;
        var k = Mathf.Clamp(Mathf.Min(Screen.width / 1920f, Screen.height / 1080f), 0.62f, 1.75f);
        var width = baseWidth * k;
        var height = baseHeight * k;
        if (width > Screen.width - 24f)
        {
            var ratio = (Screen.width - 24f) / width;
            width *= ratio;
            height *= ratio;
        }

        if (height > Screen.height - 24f)
        {
            var ratio = (Screen.height - 24f) / height;
            width *= ratio;
            height *= ratio;
        }

        _scale = width / baseWidth;
        var s = _scale;
        _windowRect = new Rect((Screen.width - width) * 0.5f, (Screen.height - height) * 0.5f - 6f * s, width, height);

        var pad = 18f * s;
        var headerHeight = 66f * s;
        var footerHeight = 74f * s;
        _headerRect = new Rect(_windowRect.x, _windowRect.y, _windowRect.width, headerHeight);

        var bodyTop = _windowRect.y + headerHeight;
        var bodyHeight = _windowRect.height - headerHeight - footerHeight - 4f * s;
        var leftWidth = 500f * s;
        var gap = 16f * s;
        _listCard = new Rect(_windowRect.x + pad, bodyTop, leftWidth, bodyHeight);
        _planCard = new Rect(_listCard.xMax + gap, bodyTop, _windowRect.xMax - pad - (_listCard.xMax + gap), bodyHeight);
        _listView = new Rect(_listCard.x + 10f * s, _listCard.y + 46f * s, _listCard.width - 20f * s,
            _listCard.height - 56f * s);

        var optionWidth = _planCard.width - 24f * s;
        var optionHeight = 96f * s;
        for (var index = 0; index < 2; index++)
        {
            _planRects[index] = new Rect(_planCard.x + 12f * s, _planCard.y + 52f * s + index * (optionHeight + 10f * s),
                optionWidth, optionHeight);
        }

        var buttonHeight = 42f * s;
        var confirmWidth = 148f * s;
        var cancelWidth = 128f * s;
        var buttonY = _windowRect.yMax - 16f * s - buttonHeight;
        _confirmRect = new Rect(_windowRect.xMax - pad - confirmWidth, buttonY, confirmWidth, buttonHeight);
        _cancelRect = new Rect(_confirmRect.x - 12f * s - cancelWidth, buttonY, cancelWidth, buttonHeight);
        _backupRect = _cancelRect;

        // 出现动画：轻微上浮 + 淡入，避免弹出瞬间显得生硬
        var appear = Mathf.Clamp01((Time.realtimeSinceStartup - _shownAt) / 0.18f);
        var eased = 1f - Mathf.Pow(1f - appear, 3f);
        _appearAlpha = 0.15f + 0.85f * eased;
        if (eased < 0.999f)
        {
            var offset = (1f - eased) * 12f * s;
            _windowRect.y += offset;
            _headerRect.y += offset;
            _listCard.y += offset;
            _planCard.y += offset;
            _listView.y += offset;
            _confirmRect.y += offset;
            _cancelRect.y += offset;
            _backupRect.y += offset;
            for (var index = 0; index < _planRects.Length; index++)
            {
                var rect = _planRects[index];
                rect.y += offset;
                _planRects[index] = rect;
            }
        }
    }

    private static void PrewarmMasks()
    {
        try
        {
            UiDraw.PrewarmPanel(_windowRect, 13f * _scale, 1f, 18f * _scale);
            UiDraw.PrewarmPanel(_listCard, 9f * _scale, 1f, 0f);
            UiDraw.PrewarmPanel(_planCard, 9f * _scale, 1f, 0f);
            foreach (var rect in _planRects)
            {
                UiDraw.PrewarmPanel(rect, 8f * _scale, 1f, 0f);
            }

            UiDraw.PrewarmPanel(_confirmRect, 10f * _scale, 1f, 0f);
            UiDraw.PrewarmPanel(_cancelRect, 10f * _scale, 1f, 0f);
        }
        catch
        {
            // 预热失败不影响实际绘制
        }
    }

    private static void UpdateHover(Event e)
    {
        var step = Mathf.Min(0.05f, Time.unscaledDeltaTime) * 16f;
        var mouse = e.mousePosition;
        var idle = _state == UiState.Idle;
        var done = _state == UiState.Done;
        Span<float> targets = stackalloc float[6];
        targets[0] = idle && _cancelRect.Contains(mouse) ? 1f : 0f;
        targets[1] = (idle || done) && _confirmRect.Contains(mouse) ? 1f : 0f;
        targets[2] = idle && _planRects[0].Contains(mouse) ? 1f : 0f;
        targets[3] = idle && _planRects[1].Contains(mouse) ? 1f : 0f;
        targets[4] = done && _cancelRect.Contains(mouse) ? 1f : 0f;
        for (var i = 0; i < _hover.Length; i++)
        {
            _hover[i] = Mathf.MoveTowards(_hover[i], targets[i], step);
        }

        if (_state == UiState.Fixing)
        {
            var target = FixerService.FixTotal <= 0
                ? 0f
                : Mathf.Clamp01((float)FixerService.FixIndex / FixerService.FixTotal);
            _progressShown = Mathf.MoveTowards(_progressShown, target, Mathf.Min(0.05f, Time.unscaledDeltaTime) * 2.5f);
        }
    }

    // ------------------------------------------------------------------ 输入

    private static void HandleInput(Event e)
    {
        switch (e.type)
        {
            case EventType.KeyDown when e.keyCode == KeyCode.Escape:
                if (_state != UiState.Fixing)
                {
                    Hide();
                }

                e.Use();
                return;

            case EventType.ScrollWheel:
                if (_listView.Contains(e.mousePosition))
                {
                    var maxScroll = Mathf.Max(0f, _listContentHeight - _listView.height);
                    _listScroll = Mathf.Clamp(_listScroll + e.delta.y * 34f * _scale, 0f, maxScroll);
                    e.Use();
                }

                return;

            case EventType.MouseDown when e.button == 0:
                HandleClick(e.mousePosition);
                e.Use();
                return;

            case EventType.MouseUp:
            case EventType.MouseDrag:
                if (e.button == 0)
                {
                    e.Use();
                }

                return;
        }
    }

    private static void HandleClick(Vector2 mouse)
    {
        if (_state == UiState.Idle)
        {
            for (var index = 0; index < 2; index++)
            {
                if (_planRects[index].Contains(mouse))
                {
                    _plan = index == 0 ? FixPlan.Cam : FixPlan.Euterpe;
                    return;
                }
            }
        }

        if (_confirmRect.Contains(mouse))
        {
            switch (_state)
            {
                case UiState.Idle:
                    _pendingConfirm = true;
                    break;
                case UiState.Done:
                    Hide();
                    break;
            }

            return;
        }

        if (_cancelRect.Contains(mouse) && _state != UiState.Fixing)
        {
            Hide();
            return;
        }

        if (_state == UiState.Done && _cancelRect.Contains(mouse))
        {
            OpenResultFolder();
            return;
        }

        // 点击窗口外：仍吞掉事件，保证弹窗是模态的
    }

    // ------------------------------------------------------------------ 绘制

    private static void Draw()
    {
        var tint = GUI.color;
        GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01(_appearAlpha));
        try
        {
            DrawContent(_scale);
        }
        finally
        {
            GUI.color = tint;
        }
    }

    private static void DrawContent(float s)
    {
        UiDraw.Fill(new Rect(0f, 0f, Screen.width, Screen.height), OverlayColor);

        // 柔和阴影 + 主体
        UiDraw.Shadow(new Rect(_windowRect.x, _windowRect.y + 5f * s, _windowRect.width, _windowRect.height),
            ShadowColor, 13f * s, 18f * s);
        UiDraw.PanelWithBorder(_windowRect, WindowColor, 13f * s, new Color(0.22f, 0.27f, 0.36f, 0.82f), 1f);

        // 标题栏
        UiDraw.Panel(new Rect(_headerRect.x, _headerRect.y, _headerRect.width, _headerRect.height + 10f * s),
            HeaderColor, 13f * s);
        UiDraw.Fill(new Rect(_headerRect.x + 12f * s, _headerRect.y + _headerRect.height - 1f,
            _headerRect.width - 24f * s, 1f), new Color(1f, 1f, 1f, 0.055f));
        UiDraw.Fill(new Rect(_windowRect.x + 20f * s, _windowRect.y + 20f * s, 3.5f * s, 26f * s), Accent);
        GUI.Label(new Rect(_windowRect.x + 32f * s, _windowRect.y + 10f * s, _windowRect.width - 260f * s, 30f * s),
            "谱面急救箱", _titleStyle);
        GUI.Label(new Rect(_windowRect.x + 33f * s, _windowRect.y + 36f * s, _windowRect.width - 260f * s, 18f * s),
            "MuseDashChartFixer · Euterpe 谱面修复", _subtitleStyle);

        var statusText = _state switch
        {
            UiState.Fixing => "正在修复",
            UiState.Done => "修复完成",
            _ => "检测到 " + _items.Count + " 个损坏谱面",
        };
        var statusColor = _state switch
        {
            UiState.Fixing => Accent,
            UiState.Done => GoodColor,
            _ => WarnColor,
        };
        var oldSub = _subtitleStyle!.normal.textColor;
        _subtitleStyle.normal.textColor = statusColor;
        GUI.Label(new Rect(_windowRect.xMax - 240f * s - 20f * s, _windowRect.y + 34f * s, 240f * s, 20f * s),
            statusText, _rightStyle);
        _subtitleStyle.normal.textColor = oldSub;

        // 左卡：损坏谱面列表
        UiDraw.PanelWithBorder(_listCard, CardColor, 9f * s, BorderColor, 1f);
        GUI.Label(new Rect(_listCard.x + 16f * s, _listCard.y + 12f * s, 260f * s, 24f * s), "损坏谱面", _sectionStyle);
        DrawBadge(new Rect(_listCard.x + 92f * s, _listCard.y + 15f * s, 34f * s, 18f * s), _items.Count.ToString(),
            WarnColor);
        GUI.Label(new Rect(_listCard.xMax - 210f * s - 16f * s, _listCard.y + 15f * s, 210f * s, 18f * s),
            "扫描自 Custom_Albums", _rightStyle);
        DrawList(s);

        // 右卡：修复方案
        UiDraw.PanelWithBorder(_planCard, CardColor, 9f * s, BorderColor, 1f);
        GUI.Label(new Rect(_planCard.x + 16f * s, _planCard.y + 12f * s, 260f * s, 24f * s), "修复方案", _sectionStyle);
        GUI.Label(new Rect(_planCard.xMax - 190f * s - 14f * s, _planCard.y + 15f * s, 190f * s, 18f * s),
            "二选一 · 完成后重启生效", _rightStyle);
        DrawPlanOptions(s);
        DrawPlanStatus(s);

        // 底栏
        DrawFooter(s);
    }

    private static void DrawBadge(Rect rect, string text, Color color)
    {
        UiDraw.PanelWithBorder(rect, new Color(color.r, color.g, color.b, 0.16f), rect.height * 0.5f,
            new Color(color.r, color.g, color.b, 0.55f), 1f);
        var old = _centerStyle!.normal.textColor;
        _centerStyle.normal.textColor = color;
        _centerStyle.fontSize = Mathf.Max(9, Mathf.RoundToInt(11f * _scale));
        GUI.Label(rect, text, _centerStyle);
        _centerStyle.normal.textColor = old;
    }

    private static void DrawList(float s)
    {
        var rowHeight = 58f * s;
        var view = _listView;
        _listContentHeight = _items.Count * (rowHeight + 6f * s);

        UiDraw.Fill(new Rect(view.x, view.y, view.width, view.height), new Color(1f, 1f, 1f, 0.015f));

        var content = new Rect(view.x, view.y, view.width, view.height);
        GUI.BeginClip(content);
        var mouse = Event.current.mousePosition;
        var y = 2f * s - _listScroll;
        foreach (var item in _items)
        {
            var row = new Rect(4f * s, y, content.width - 8f * s, rowHeight);
            if (y + rowHeight >= 0f && y <= content.height)
            {
                var hovered = view.Contains(mouse) && new Rect(content.x + row.x, content.y + row.y, row.width, row.height)
                    .Contains(mouse);
                UiDraw.Panel(row, hovered ? new Color(1f, 1f, 1f, 0.055f) : new Color(1f, 1f, 1f, 0.028f), 7f * s);

                var iconCenter = new Vector2(row.x + 22f * s, row.y + row.height * 0.5f);
                DrawStatusIcon(item, iconCenter, s);

                var textX = row.x + 42f * s;
                var textWidth = row.width - 42f * s - 12f * s;
                var nameRect = new Rect(textX, row.y + 8f * s, textWidth, 20f * s);
                var subRect = new Rect(textX, row.y + 30f * s, textWidth, 18f * s);

                GUI.Label(nameRect, UiDraw.Fit(item.ChartName, _rowTitleStyle!, nameRect.width), _rowTitleStyle);
                var subtitle = item.Status switch
                {
                    "ok" => _appliedPlan == FixPlan.Euterpe
                        ? "已转换 · " + ShortTarget(item.StatusDetail)
                        : "已修复 · 原 info.json 已备份",
                    "fail" => "失败 · " + FirstLine(item.StatusMessage),
                    _ => JoinAuthorIssue(item),
                };
                var subStyle = item.Status switch
                {
                    "ok" => GoodColor,
                    "fail" => BadColor,
                    _ => TextDim,
                };
                var old = _rowSubStyle!.normal.textColor;
                _rowSubStyle.normal.textColor = subStyle;
                GUI.Label(subRect, UiDraw.Fit(subtitle, _rowSubStyle, subRect.width), _rowSubStyle);
                _rowSubStyle.normal.textColor = old;
            }

            y += rowHeight + 6f * s;
        }

        GUI.EndClip();

        // 滚动条
        if (_listContentHeight > view.height + 1f)
        {
            var track = new Rect(view.xMax - 5f * s, view.y + 2f * s, 3f * s, view.height - 4f * s);
            UiDraw.Panel(track, new Color(1f, 1f, 1f, 0.07f), 2f * s);
            var maxScroll = Mathf.Max(1f, _listContentHeight - view.height);
            var thumbHeight = Mathf.Max(24f * s, track.height * (view.height / _listContentHeight));
            var thumbY = track.y + (track.height - thumbHeight) * Mathf.Clamp01(_listScroll / maxScroll);
            UiDraw.Panel(new Rect(track.x, thumbY, track.width, thumbHeight), new Color(1f, 1f, 1f, 0.24f), 2f * s);
        }
    }

    private static string JoinAuthorIssue(ScanItem item)
    {
        var author = item.Author.Length > 0 ? item.Author : "未知作者";
        var summary = SummarizeIssues(item);
        return summary.Length > 0 ? author + " · " + summary : author;
    }

    private static string SummarizeIssues(ScanItem item)
    {
        var parts = new List<string>(4);
        foreach (var error in item.Errors)
        {
            var label = error switch
            {
                _ when error.Contains("清单型") => "清单型 info.json",
                _ when error.Contains("JSON 解析失败") => "info.json 解析失败",
                _ when error.Contains("缺少 info.json") => "缺少 info.json",
                _ when error.Contains("无法读取") => "压缩包读取失败",
                _ when error.Contains("缺少 CAM 顶层字段") => "缺 " + CountMissingFields(error) + " 个 CAM 字段",
                _ when error.Contains("bpm") => "bpm 非法",
                _ when error.Contains("scene") => "scene 非法",
                _ when error.Contains("difficulty") => "难度槽与文件不一致",
                _ => "格式异常",
            };
            if (!parts.Contains(label))
            {
                parts.Add(label);
            }
        }

        if (item.Errors.Count == 0 && item.Warnings.Count > 0)
        {
            parts.Add("仅有警告");
        }

        return string.Join(" · ", parts.Take(3));
    }

    private static int CountMissingFields(string error)
    {
        var index = error.IndexOf('：');
        if (index < 0 || index + 1 >= error.Length)
        {
            return 0;
        }

        return error[(index + 1)..].Split('、').Length;
    }

    private static string FirstLine(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "未知原因";
        }

        var index = text.IndexOfAny(new[] { '\r', '\n' });
        return index >= 0 ? text[..index] : text;
    }

    private static string ShortTarget(string target)
    {
        if (string.IsNullOrEmpty(target))
        {
            return "Euterpe 离线谱";
        }

        var name = Path.GetFileName(target.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return name.Length > 0 ? "「" + name + "」" : "Euterpe 离线谱";
    }

    private static void DrawStatusIcon(ScanItem item, Vector2 center, float s)
    {
        switch (item.Status)
        {
            case "ok":
                UiDraw.Circle(center, 9f * s, new Color(GoodColor.r, GoodColor.g, GoodColor.b, 0.18f));
                UiDraw.Circle(center, 3.4f * s, GoodColor);
                break;
            case "fail":
                UiDraw.Circle(center, 9f * s, new Color(BadColor.r, BadColor.g, BadColor.b, 0.18f));
                UiDraw.Circle(center, 3.4f * s, BadColor);
                break;
            case "fixing":
                UiDraw.Ring(center, 8f * s, 2f * s, Accent);
                break;
            default:
                UiDraw.Ring(center, 8f * s, 2f * s, WarnColor);
                UiDraw.Circle(center, 3f * s, WarnColor);
                break;
        }
    }

    private static void DrawPlanOptions(float s)
    {
        for (var index = 0; index < 2; index++)
        {
            var rect = _planRects[index];
            var selected = (_plan == FixPlan.Cam) == (index == 0);
            var hover = Mathf.Clamp01(_hover[2 + index]);
            var baseFill = selected ? AccentSoft : new Color(1f, 1f, 1f, 0.025f);
            var hoverFill = selected ? AccentSoft : new Color(1f, 1f, 1f, 0.065f);
            var fill = Color.Lerp(baseFill, hoverFill, hover);
            var border = selected
                ? new Color(Accent.r, Accent.g, Accent.b, 0.85f)
                : Color.Lerp(new Color(0.27f, 0.31f, 0.40f, 0.7f), new Color(0.42f, 0.56f, 0.68f, 0.75f), hover);
            UiDraw.PanelWithBorder(rect, fill, 8f * s, border, 1f);

            var radioCenter = new Vector2(rect.x + 24f * s, rect.y + 25f * s);
            if (selected)
            {
                UiDraw.Circle(radioCenter, 8.5f * s, Accent);
                UiDraw.Circle(radioCenter, 3.6f * s, new Color(0.03f, 0.06f, 0.09f, 1f));
            }
            else
            {
                UiDraw.Ring(radioCenter, 8.5f * s, 1.6f * s, new Color(0.45f, 0.52f, 0.62f, 0.9f));
            }

            var textX = rect.x + 44f * s;
            var titleRect = new Rect(textX, rect.y + 10f * s, rect.width - 52f * s, 22f * s);
            GUI.Label(titleRect, PlanTitles[index], _rowTitleStyle);

            // 小标签
            var tagRect = new Rect(rect.xMax - 52f * s, rect.y + 12f * s, 38f * s, 17f * s);
            var tagColor = index == 0 ? Accent : GoodColor;
            UiDraw.PanelWithBorder(tagRect, new Color(tagColor.r, tagColor.g, tagColor.b, 0.14f), 4f * s,
                new Color(tagColor.r, tagColor.g, tagColor.b, 0.5f), 1f);
            var oldCenter = _centerStyle!.normal.textColor;
            _centerStyle.normal.textColor = tagColor;
            _centerStyle.fontSize = Mathf.Max(9, Mathf.RoundToInt(10f * _scale));
            GUI.Label(tagRect, PlanTags[index], _centerStyle);
            _centerStyle.normal.textColor = oldCenter;

            var descRect = new Rect(textX, rect.y + 34f * s, rect.width - 64f * s, 54f * s);
            GUI.Label(descRect, PlanDescriptions[index], _wrapStyle);
        }
    }

    private static void DrawPlanStatus(float s)
    {
        var top = _planRects[1].yMax + 14f * s;
        var area = new Rect(_planCard.x + 16f * s, top, _planCard.width - 32f * s,
            _planCard.yMax - top - 12f * s);
        if (area.height <= 10f)
        {
            return;
        }

        UiDraw.Fill(new Rect(area.x, area.y, area.width, 1f), new Color(1f, 1f, 1f, 0.06f));

        switch (_state)
        {
            case UiState.Fixing:
            {
                var label = FixerService.FixLabel.Length > 0 ? FixerService.FixLabel : "准备中";
                GUI.Label(new Rect(area.x, area.y + 8f * s, area.width, 20f * s),
                    $"正在修复（{Mathf.Min(FixerService.FixIndex, FixerService.FixTotal)}/{FixerService.FixTotal}）· " +
                    UiDraw.Fit(label, _bodyStyle!, area.width - 150f * s), _bodyStyle);

                var track = new Rect(area.x, area.y + 34f * s, area.width, 8f * s);
                UiDraw.Panel(track, new Color(1f, 1f, 1f, 0.09f), 4f * s);
                if (_progressShown > 0.001f)
                {
                    UiDraw.Panel(new Rect(track.x, track.y, Mathf.Max(4f * s, track.width * _progressShown), track.height),
                        Accent, 4f * s);
                }

                GUI.Label(new Rect(area.x, area.y + 50f * s, area.width, 18f * s),
                    "修复期间请不要关闭游戏。", _smallStyle);
                break;
            }

            case UiState.Done:
            {
                var ok = _results?.Count(result => result.Ok) ?? 0;
                var fail = _results?.Count ?? 0;
                fail -= ok;
                var old = _sectionStyle!.normal.textColor;
                _sectionStyle.normal.textColor = fail > 0 ? WarnColor : GoodColor;
                GUI.Label(new Rect(area.x, area.y + 8f * s, area.width, 24f * s),
                    fail > 0 ? "修复完成（有失败项）" : "修复完成", _sectionStyle);
                _sectionStyle.normal.textColor = old;

                GUI.Label(new Rect(area.x, area.y + 34f * s, area.width, 20f * s),
                    $"成功 {ok} 项" + (fail > 0 ? $" · 失败/跳过 {fail} 项" : " · 全部成功"), _bodyStyle);
                var doneHint = _appliedPlan == FixPlan.Euterpe
                    ? "请重启游戏，Euterpe 会从 Euterpe_Charts/Offline 载入新谱面。\n源 .mdm 未被修改；已记录转换结果，下次启动不再重复提示。"
                    : "请重启游戏，Euterpe 才会重新导入修复后的谱面。";
                GUI.Label(new Rect(area.x, area.y + 56f * s, area.width, 58f * s), doneHint, _wrapStyle);
                break;
            }

            default:
            {
                GUI.Label(new Rect(area.x, area.y + 8f * s, area.width, 20f * s), "说明", _sectionStyle);
                GUI.Label(new Rect(area.x, area.y + 32f * s, area.width, 54f * s),
                    "· 方案 1：先备份原 info.json，再就地改写 .mdm\n" +
                    "· 方案 2：只新增 Euterpe 离线谱，不改原 .mdm\n" +
                    "· 已转换过的谱面下次启动不再重复提示", _wrapStyle);
                GUI.Label(new Rect(area.x, area.y + 86f * s, area.width, 20f * s),
                    "· 修复后需要重启游戏才会生效", _smallStyle);
                break;
            }
        }
    }

    private static void DrawFooter(float s)
    {
        var hintY = _confirmRect.y + (_confirmRect.height - 18f * s) * 0.5f;
        GUI.Label(new Rect(_windowRect.x + 20f * s, hintY, _windowRect.width - 360f * s, 20f * s),
            "MuseDashChartFixer · 本模组只处理本地自制谱面，不联网、不改游戏本体", _smallStyle);

        switch (_state)
        {
            case UiState.Idle:
                UiDraw.Button(_cancelRect, "我再想想", _buttonStyle!, false, true, _hover[0]);
                UiDraw.Button(_confirmRect, "就这么办", _buttonStyle!, true, true, _hover[1]);
                break;

            case UiState.Fixing:
                UiDraw.Button(_cancelRect, "再等等", _buttonStyle!, false, false, 0f);
                UiDraw.Button(_confirmRect, "修复中…", _buttonStyle!, true, false, 0f);
                break;

            default:
                var openLabel = _appliedPlan == FixPlan.Euterpe ? "打开输出目录" : "打开备份目录";
                UiDraw.Button(_cancelRect, openLabel, _buttonStyle!, false, true, _hover[4]);
                UiDraw.Button(_confirmRect, "好的", _buttonStyle!, true, true, _hover[1]);
                break;
        }
    }
}
