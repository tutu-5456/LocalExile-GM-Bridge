using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

/// <summary>
/// gm-bridge-panel 2.6.1 — the in-game panel (LECE native client mod).
/// A single ImGui window (drawn through IOverlayService.RegisterRenderer) that calls the gm-bridge
/// server half over loopback HTTP, so the old web page and its backend keep working as-is. The optional
/// real-time DPS overlay is a second, draggable window that stays on screen while the main panel is hidden.
/// </summary>
public sealed partial class GmBridgePanelMod : IClientMod
{
    public const string PanelVersion = "2.15.3";
    const string WindowTitle = "GM 桥 · 游戏内面板###gm_bridge_panel_main";
    const string ToggleBindId = "gm-bridge-panel.toggle";
    const int DefaultToggleVk = 0x77; // F8

    static readonly string[] FontCandidates =
    [
        @"C:\Windows\Fonts\Deng.ttf",
        @"C:\Windows\Fonts\simhei.ttf",
        @"C:\Windows\Fonts\NotoSansSC-VF.ttf",
        @"C:\Windows\Fonts\msyh.ttc",
    ];

    static readonly (string Id, string Label)[] Pages =
    [
        ("char", "角色"),
        ("give", "发物品"),
        ("jewel", "珠宝"),
        ("equip", "装备编辑"),
        ("bag", "背包管理"),
        ("asc", "升华"),
        ("hideout", "藏身处"),
        ("cmd", "指令"),
        ("dummy", "测试木桩"),
        ("challenge", "娱乐挑战（测试）"),
        ("autocast", "自走施法"),
        ("buff", "增益减益 buff"),
        ("dpscfg", "实时伤害设置"),
        ("title", "称号(测试)"),
        ("settings", "设置"),
    ];

    sealed class TexState
    {
        public OverlayTextureHandle Handle;
        public bool Requested;
        public bool Failed;
    }

    IClientContext? _ctx;
    bool _unloading;
    OverlayFontHandle _font;
    int _fontAttempts;
    long _lastFontAttemptMs;
    BridgeClient _api = new("http://127.0.0.1:6125");
    readonly ConcurrentQueue<Action> _uiQueue = new();
    readonly Dictionary<string, TexState> _icons = new(StringComparer.Ordinal);

    string _settingsPath = "";
    int _port = 6125;
    int _opacityPct = 100;
    bool _opacityDirty;
    int _fontScalePct = 100;
    bool _fontScaleDirty;
    bool _langEn;
    string _page = "char";
    volatile bool _pendingToggle;
    bool _capturingKey;

    // connection / state (from /api/state)
    long _lastStatePollMs;
    bool _stateInFlight;
    bool _connected;
    string _connError = "";
    JsonElement? _state;
    bool _online;
    bool _allowEdits = true;
    string _serverVersion = "";
    JsonElement? _catalog;

    // in-window message bar
    string _msg = "";
    uint _msgColor;
    long _msgExpiresMs;

    bool _sizedOnce;

    // ────────────────────────────── lifecycle ──────────────────────────────

    public void Load(IClientContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _ctx = context;
        _unloading = false;

        _settingsPath = Path.Combine(context.ModDataDirectory, "panel-settings.json");
        LoadPanelSettings();
        InitTitleEvents(context);

        IOverlayService ov = context.Game.Overlay;
        if (ov is not null)
        {
            context.TrackDisposable(ov.RegisterRenderer("gm-bridge-panel.shell", DrawFrame, priority: 0, drawWhenHidden: true));
            ov.HotkeyCaptured += OnHotkeyCaptured;
            ov.VisibilityChanged += OnVisibilityChanged;
            try { TryLoadFont(context, ov); }
            catch (Exception ex) { context.Logger.Info("gm-bridge-panel: font preload skipped: " + ex.Message); }
        }

        try
        {
            context.TrackDisposable(context.Game.Input.Keybinds.Register(
                ToggleBindId,
                "GM Bridge Panel: Show/Hide",
                KeyChord.FromKey(DefaultToggleVk, KeyModifiers.None),
                () => _pendingToggle = true,
                allowWhenTextInputFocused: false,
                suppressGameInput: false));
        }
        catch (Exception ex)
        {
            context.Logger.Info("gm-bridge-panel: keybind F8 not registered: " + ex.Message);
        }

        try
        {
            context.TrackDisposable(context.Game.Input.Keybinds.Register(
                AutoCastBindId,
                "GM Bridge Panel: Auto-Cast",
                KeyChord.FromKey(DefaultAutoCastVk, KeyModifiers.None),
                () => _pendingAutoToggle = true,
                allowWhenTextInputFocused: false,
                suppressGameInput: true));
        }
        catch (Exception ex)
        {
            context.Logger.Info("gm-bridge-panel: keybind F9 not registered: " + ex.Message);
        }

        context.Logger.Info($"gm-bridge-panel {PanelVersion} loaded (backend {_api.BaseUrl}).");
    }

    public void Unload()
    {
        _unloading = true;
        _capturingKey = false;
        if (_ctx is { } ctx)
        {
            try
            {
                ShutdownAutoCast();
                IOverlayService ov = ctx.Game.Overlay;
                if (ov is not null)
                {
                    ov.HotkeyCaptured -= OnHotkeyCaptured;
                    ov.VisibilityChanged -= OnVisibilityChanged;
                    DisposeTitleGifTextures(ctx);
                    DisposeTitleTemplate(ctx, destroyFont: true);
                    DisposeTitleEvents(ctx);
                    foreach (TexState tex in _icons.Values)
                        if (tex.Handle.IsValid) ov.DestroyTexture(tex.Handle);
                    if (_font.IsValid) ov.DestroyFont(_font);
                }
            }
            catch (Exception)
            {
                // the host tears the overlay down itself during shutdown
            }
        }
        _icons.Clear();
        _font = default;
        _ctx = null;
        _api.Dispose();
    }

    // ────────────────────────────── settings ──────────────────────────────

    /// <summary>User font-size multiplier (60%–160%). The host already applies DPI scaling to ImGui, so this is
    /// NOT multiplied by <see cref="IOverlayDraw.Scale"/>; it is the user's own readability preference.</summary>
    float FontScale => Math.Clamp(_fontScalePct / 100f, 0.6f, 1.6f);

    /// <summary>Layout unit multiplier. Capped so a 4K display at 200–300% Windows scaling doesn't produce
    /// oversized, clipped windows and controls; the panel is also clamped to the display size below.</summary>
    static float LayoutScale(IOverlayDraw ui) => Math.Clamp(ui.Scale, 0.7f, 2.0f);

    void LoadPanelSettings()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(_settingsPath));
                JsonElement root = doc.RootElement;
                if (root.TryGetProperty("port", out JsonElement p) && p.TryGetInt32(out int port)
                    && port is >= 1024 and <= 65535)
                    _port = port;
                if (root.TryGetProperty("opacityPct", out JsonElement op) && op.TryGetInt32(out int pct))
                    _opacityPct = Math.Clamp(pct, 25, 100);
                else if (root.TryGetProperty("opacity", out JsonElement opf) && opf.TryGetDouble(out double alpha))
                    _opacityPct = Math.Clamp((int)Math.Round(alpha * 100d), 25, 100);
                if (root.TryGetProperty("fontScalePct", out JsonElement fp) && fp.TryGetInt32(out int fpct))
                    _fontScalePct = Math.Clamp(fpct, 60, 160);
                else if (root.TryGetProperty("fontScale", out JsonElement ff) && ff.TryGetDouble(out double fscale))
                    _fontScalePct = Math.Clamp((int)Math.Round(fscale * 100d), 60, 160);
                if (root.TryGetProperty("equipBuiltin", out JsonElement equipBuiltin) && equipBuiltin.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    _equipBuiltin = equipBuiltin.GetBoolean();
                if (root.TryGetProperty("dpsOverlay", out JsonElement dps)
                    && dps.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    _dpsOn = dps.GetBoolean();
                if (root.TryGetProperty("dpsIdleSeconds", out JsonElement dpsIdle)
                    && dpsIdle.ValueKind == JsonValueKind.Number && dpsIdle.TryGetInt32(out int idleSecs))
                    _dpsIdleSeconds = Math.Clamp(idleSecs, 3, 120);
                if (root.TryGetProperty("dpsShow", out JsonElement dpsShow) && dpsShow.ValueKind == JsonValueKind.Object)
                    foreach (JsonProperty row in dpsShow.EnumerateObject())
                        if (row.Value.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            _dpsShow[row.Name] = row.Value.GetBoolean();
                if (root.TryGetProperty("dpsColors", out JsonElement dpsColors) && dpsColors.ValueKind == JsonValueKind.Object)
                    foreach (JsonProperty row in dpsColors.EnumerateObject())
                        if (row.Value.ValueKind == JsonValueKind.String
                            && TryParseHexColor(row.Value.GetString(), out _, out _, out _))
                            _dpsColorHex[row.Name] = row.Value.GetString()!;
                LoadTitleSettings(root);
                LoadAutoCastSettings(root);
            }
            // Persist one-time title anchor migration (titleAnchorBar / reset old feet pixel offset) right away so
            // the reset OffsetYPx does not look like a manual setting on the next launch.
            if (_titleSettingsDirty)
            {
                _titleSettingsDirty = false;
                SavePanelSettings();
            }
        }
        catch (Exception)
        {
            _port = 6125;
            _opacityPct = 100;
            _fontScalePct = 100;
            _dpsOn = false;
            _dpsIdleSeconds = 10;
            _dpsShow.Clear();
            _dpsColorHex.Clear();
            _titleOn = false;
            _titleGifDirty = false;
            _langEn = false;
            _equipBuiltin = false;
            ResetAutoCastSettingsDefaults();
        }
        PanelText.En = _langEn;
        _api.SetBaseUrl($"http://127.0.0.1:{_port}");
        _portDraft = _port;
    }

    void SavePanelSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
            var settings = new Dictionary<string, object?>
            {
                ["port"] = _port,
                ["lang"] = _langEn ? "en" : "zh",
                ["opacityPct"] = Math.Clamp(_opacityPct, 25, 100),
                ["fontScalePct"] = Math.Clamp(_fontScalePct, 60, 160),
                ["fontScale"] = Math.Round(Math.Clamp(_fontScalePct, 60, 160) / 100d, 2),
                ["equipBuiltin"] = _equipBuiltin,
                ["dpsOverlay"] = _dpsOn,
                ["dpsIdleSeconds"] = Math.Clamp(_dpsIdleSeconds, 3, 120),
                ["dpsShow"] = new Dictionary<string, bool>(_dpsShow, StringComparer.Ordinal),
                ["dpsColors"] = new Dictionary<string, string>(_dpsColorHex, StringComparer.Ordinal),
            };
            AddTitleSettings(settings);
            AddAutoCastSettings(settings);
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(settings));
        }
        catch (Exception ex)
        {
            Notify("保存设置失败：" + ex.Message, OverlayColors.Bad);
        }
    }

    // ────────────────────────────── toggle hotkey ──────────────────────────────

    /// <summary>Raised on the game thread by the host while <c>SetHotkeyCapture(true)</c> is active.</summary>
    void OnHotkeyCaptured(ushort vk)
    {
        if (!_capturingKey || _unloading) return;
        int key = vk;
        if (key == 0x1B)
        {
            _capturingKey = false;
            _capturingAutoKey = false;
            Notify("已取消修改快捷键", OverlayColors.Muted);
            return;
        }
        if (IsModifierVk(key)) return; // wait for an actual key, ignore bare Shift/Ctrl/Alt/Win
        if (_capturingAutoKey)
        {
            _capturingAutoKey = false;
            _capturingKey = false;
            if (_ctx is { } actx) RebindAutoCastHotkey(actx, key);
            return;
        }
        _capturingKey = false;
        if (_ctx is not { } ctx) return;
        try
        {
            IKeybindRegistry kb = ctx.Game.Input.Keybinds;
            bool ok = kb.Rebind(ToggleBindId, KeyChord.FromKey(key, KeyModifiers.None), out IReadOnlyList<KeybindConflict> conflicts);
            if (!ok)
            {
                Notify("修改快捷键失败（该按键可能不可用）", OverlayColors.Bad);
                return;
            }
            if (conflicts is { Count: > 0 })
                Notify($"面板显示/隐藏已改为 {VkName(key)}，注意：{conflicts[0].Message}", OverlayColors.Warn);
            else
                Notify($"面板显示/隐藏已改为 {VkName(key)}", OverlayColors.Ok);
        }
        catch (Exception ex)
        {
            Notify("修改快捷键失败：" + ex.Message, OverlayColors.Bad);
        }
    }

    void OnVisibilityChanged(bool visible)
    {
        if (!visible)
        {
            _capturingKey = false;
            _capturingAutoKey = false;
        }
    }

    void ResetToggleBinding(IClientContext ctx)
    {
        try
        {
            if (ctx.Game.Input.Keybinds.ResetBinding(ToggleBindId))
                Notify($"已恢复默认快捷键 {VkName(DefaultToggleVk)}", OverlayColors.Ok);
            else
                Notify("恢复默认快捷键失败", OverlayColors.Bad);
        }
        catch (Exception ex)
        {
            Notify("恢复默认快捷键失败：" + ex.Message, OverlayColors.Bad);
        }
    }

    string CurrentToggleBindingText(IClientContext ctx)
    {
        try
        {
            KeyChord? chord = ctx.Game.Input.Keybinds.GetBinding(ToggleBindId);
            if (chord is { } c && !c.IsEmpty) return DescribeChord(c);
        }
        catch (Exception)
        {
            // fall through to the default label
        }
        return VkName(DefaultToggleVk);
    }

    static string DescribeChord(KeyChord chord)
    {
        var parts = new List<string>(3);
        if (chord.Modifiers.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (chord.Modifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (chord.Modifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (chord.IsMouseChord) parts.Add(chord.MouseButton.ToString());
        else parts.Add(VkName(chord.VirtualKey));
        return string.Join(" + ", parts);
    }

    static bool IsModifierVk(int vk) => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C || (vk >= 0xA0 && vk <= 0xA5);

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyW", CharSet = CharSet.Unicode)]
    static extern uint MapVirtualKey(uint code, uint mapType);

    [DllImport("user32.dll", EntryPoint = "GetKeyNameTextW", CharSet = CharSet.Unicode)]
    static extern int GetKeyNameText(int lParam, StringBuilder buffer, int maxCount);

    static string VkName(int vk)
    {
        if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString(); // 0-9
        if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString(); // A-Z
        if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x70 + 1); // F1-F24
        string name = vk switch
        {
            0x08 => "Backspace",
            0x09 => "Tab",
            0x0D => "Enter",
            0x13 => "Pause",
            0x14 => "CapsLock",
            0x1B => "Esc",
            0x20 => "Space",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x23 => "End",
            0x24 => "Home",
            0x25 => "←",
            0x26 => "↑",
            0x27 => "→",
            0x28 => "↓",
            0x2C => "PrintScreen",
            0x2D => "Insert",
            0x2E => "Delete",
            0x90 => "NumLock",
            0x91 => "ScrollLock",
            0xA0 => "LShift",
            0xA1 => "RShift",
            0xA2 => "LCtrl",
            0xA3 => "RCtrl",
            0xA4 => "LAlt",
            0xA5 => "RAlt",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            _ => "",
        };
        if (name.Length > 0) return name;
        try
        {
            uint scan = MapVirtualKey((uint)vk, 0) << 16;
            var sb = new StringBuilder(64);
            if (GetKeyNameText((int)scan, sb, sb.Capacity) > 0 && sb.Length > 0)
                return sb.ToString().Trim();
        }
        catch (Exception)
        {
            // fall back to the raw virtual-key code
        }
        return "VK_" + vk.ToString("X2");
    }

    // ────────────────────────────── JSON helpers ──────────────────────────────

    static bool IsOk(JsonElement el) => el.ValueKind == JsonValueKind.Object
        && el.TryGetProperty("ok", out JsonElement ok) && ok.ValueKind == JsonValueKind.True;

    static bool IsTransport(JsonElement el) => Bool(el, "transport");

    static bool Bool(JsonElement el, string name) => el.ValueKind == JsonValueKind.Object
        && el.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;

    static string Str(JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out JsonElement v)) return "";
        return v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    }

    static int Int(JsonElement el, string name, int fallback = 0)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out JsonElement v)) return fallback;
        return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : fallback;
    }

    static long Long(JsonElement el, string name, long fallback = 0)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out JsonElement v)) return fallback;
        return v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : fallback;
    }

    static string Err(JsonElement el)
    {
        string e = Str(el, "error");
        return e.Length > 0 ? e : "未知错误";
    }

    static JsonElement? Prop(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out JsonElement v) && v.ValueKind != JsonValueKind.Null
            ? v : null;

    // ────────────────────────────── messaging ──────────────────────────────

    void Notify(string text, uint color = 0)
    {
        _msg = text;
        _msgColor = color == 0 ? OverlayColors.Text : color;
        _msgExpiresMs = Environment.TickCount64 + 6000;
    }

    void Report(JsonElement result, string okText)
    {
        if (IsOk(result))
        {
            string snapshot = Str(result, "snapshot");
            string stamp = Str(result, "snapshotStamp");
            string suffix = snapshot == "fresh" && stamp.Length > 0 ? $"（已快照 {stamp}）"
                : snapshot == "failed" ? $"（快照失败：{(Str(result, "snapshotError") is { Length: > 0 } se ? se : "未知")}）" : "";
            Notify(okText + suffix, OverlayColors.Ok);
        }
        else
        {
            Notify("失败：" + Err(result), OverlayColors.Bad);
        }
    }

    // ────────────────────────────── search input helpers ──────────────────────────────

    /// <summary>Flattens arbitrary clipboard text into a single-line search query (control chars dropped, runs of
    /// whitespace collapsed, length capped).</summary>
    static string CleanQueryText(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || maxLength <= 0) return "";
        var sb = new StringBuilder(Math.Min(text.Length, maxLength));
        foreach (char c in text)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
                continue;
            }
            sb.Append(c);
            if (sb.Length >= maxLength) break;
        }
        return sb.ToString().Trim();
    }

    /// <summary>
    /// The overlay receives keystrokes straight from the host window and has no IME composition layer, so Chinese
    /// keywords typed with a Chinese IME never reach <see cref="IOverlayDraw.InputText"/>. This button reads the
    /// system clipboard (UTF-16, e.g. copied from the browser or Notepad) and fills the query field directly.
    /// Returns true when the field actually changed.
    /// </summary>
    bool PasteQueryButton(IOverlayDraw ui, IClientContext ctx, string id, ref string target, int maxLength)
    {
        if (!ui.SmallButton("粘贴##" + id)) return false;
        string raw = "";
        try { raw = ctx.Game.Clipboard?.GetText() ?? ""; }
        catch (Exception ex)
        {
            Notify("读取剪贴板失败：" + ex.Message, OverlayColors.Bad);
            return false;
        }
        string text = CleanQueryText(raw, maxLength);
        if (text.Length == 0)
        {
            Notify("剪贴板里没有文字：先复制要搜索的关键词再点「粘贴」", OverlayColors.Warn);
            return false;
        }
        if (string.Equals(target, text, StringComparison.Ordinal)) return false;
        target = text;
        return true;
    }

    // ────────────────────────────── HTTP dispatch onto the draw thread ──────────────────────────────

    void Enqueue(Action action)
    {
        if (!_unloading) _uiQueue.Enqueue(action);
    }

    void DrainQueue()
    {
        while (_uiQueue.TryDequeue(out Action? action))
        {
            try { action(); }
            catch (Exception ex) { Notify("内部错误：" + ex.Message, OverlayColors.Bad); }
        }
    }

    void Get(string path, Action<JsonElement> done)
    {
        _ = _api.GetAsync(path).ContinueWith(t =>
        {
            JsonElement el = t.IsCompletedSuccessfully ? t.Result
                : JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "请求失败", ["transport"] = true });
            Enqueue(() =>
            {
                if (_unloading) return;
                if (IsTransport(el)) { _connected = false; _connError = Err(el); _state = null; _online = false; _character = null; }
                done(el);
            });
        }, TaskScheduler.Default);
    }

    void Post(string path, object? body, Action<JsonElement> done)
    {
        _ = _api.PostAsync(path, body).ContinueWith(t =>
        {
            JsonElement el = t.IsCompletedSuccessfully ? t.Result
                : JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "请求失败", ["transport"] = true });
            Enqueue(() =>
            {
                if (_unloading) return;
                if (IsTransport(el)) { _connected = false; _connError = Err(el); _state = null; _online = false; _character = null; }
                done(el);
            });
        }, TaskScheduler.Default);
    }

    void PollState(bool force)
    {
        long now = Environment.TickCount64;
        if (_stateInFlight || (!force && now - _lastStatePollMs < 1200)) return;
        _stateInFlight = true;
        _lastStatePollMs = now;
        Get("/api/state", el =>
        {
            _stateInFlight = false;
            if (IsOk(el))
            {
                _connected = true;
                _connError = "";
                _state = el;
                _online = Bool(el, "online");
                _allowEdits = Bool(el, "allowEdits");
                _serverVersion = Str(el, "version");
                _catalog = Prop(el, "catalog");
                OnStateApplied(el);
            }
            else if (!IsTransport(el))
            {
                _connected = true;
                _connError = Err(el);
            }
        });
    }

    // ────────────────────────────── icons ──────────────────────────────

    void RequestIcon(IClientContext ctx, string key)
    {
        key = (key ?? "").Trim();
        if (key.Length == 0 || _icons.ContainsKey(key)) return;
        var tex = new TexState { Requested = true };
        _icons[key] = tex;
        _ = _api.GetBytesAsync("/api/icon?k=" + Uri.EscapeDataString(key)).ContinueWith(t =>
        {
            byte[]? bytes = t.IsCompletedSuccessfully ? t.Result : null;
            Enqueue(() =>
            {
                if (bytes is not { Length: > 0 })
                {
                    tex.Failed = true;
                    return;
                }
                try
                {
                    tex.Handle = ctx.Game.Overlay.CreateTextureFromPng(bytes, tex.Handle);
                    if (!tex.Handle.IsValid) tex.Failed = true;
                }
                catch (Exception)
                {
                    tex.Failed = true;
                }
            });
        }, TaskScheduler.Default);
    }

    /// <summary>Draws one item icon at <paramref name="size"/> square, or a muted placeholder while it loads.</summary>
    void DrawIcon(IOverlayDraw ui, IClientContext ctx, string iconKey, float size = 0f)
    {
        if (size <= 0f) size = 36f * LayoutScale(ui);
        iconKey = (iconKey ?? "").Trim();
        if (iconKey.Length == 0)
        {
            ui.Dummy(size, size);
            return;
        }
        RequestIcon(ctx, iconKey);
        if (_icons.TryGetValue(iconKey, out TexState? tex) && tex.Handle.IsValid)
            ui.Image(tex.Handle, size, size, 0f, 0f, 1f, 1f);
        else
            ui.Dummy(size, size);
    }

    // ────────────────────────────── draw entry ──────────────────────────────

    void DrawFrame(IOverlayDraw ui)
    {
        DrainQueue();
        if (_unloading || _ctx is not { } ctx) return;
        IOverlayService ov = ctx.Game.Overlay;
        if (ov is null) return;
        PanelText.En = _langEn;
        // Route-A auto-cast runs on the game thread every overlay frame (drawWhenHidden keeps it alive while hidden).
        AutoCastTick(ctx, ui.State.WantTextInput);
        ui = new LocalizedOverlayDraw(ui);

        if (_pendingToggle)
        {
            _pendingToggle = false;
            ov.IsVisible = !ov.IsVisible;
        }

        bool pushed = false;
        if (EnsureFont(ctx, ov, ui.Scale))
        {
            // The host applies DPI scaling to the overlay itself, so PushFont takes the UNSCALED pixel size:
            // multiplying by ui.Scale here doubled the font on 4K/high-DPI screens (oversized, clipped text).
            ui.PushFont(_font, Math.Clamp(17f * FontScale, 9f, 48f));
            pushed = true;
        }
        try
        {
            if (ov.IsVisible && _capturingKey)
                ui.SetHotkeyCapture(true);
            else
            {
                if (!ov.IsVisible) _capturingKey = false;
                ui.SetHotkeyCapture(false);
            }

            if (ov.IsVisible) DrawMainWindow(ui, ctx);
            // The DPS overlay is its own window: it stays on screen (and stays draggable) while the main panel is hidden.
            if (_dpsOn) DrawDpsWindow(ui, ctx);
            // Experimental title overlay: local-only decorative title above the character (screen DrawList).
            if (_titleOn) DrawTitleOverlay(ui, ctx);
        }
        catch (Exception ex)
        {
            // Never let a draw fault take the host's overlay down; report it once per frame.
            Notify("界面绘制失败：" + ex.Message, OverlayColors.Bad);
        }
        finally
        {
            if (pushed) ui.PopFont();
        }
    }

    bool EnsureFont(IClientContext ctx, IOverlayService ov, float scale)
    {
        if (_font.IsValid) return true;
        return TryLoadFont(ctx, ov);
    }

    bool TryLoadFont(IClientContext ctx, IOverlayService ov)
    {
        if (_font.IsValid) return true;
        if (ov is null || !ov.IsAvailable) return false;
        long now = Environment.TickCount64;
        if (_fontAttempts >= 5 || (_fontAttempts > 0 && now - _lastFontAttemptMs < 2000)) return false;
        _fontAttempts++;
        _lastFontAttemptMs = now;
        foreach (string path in FontCandidates)
        {
            try
            {
                if (!File.Exists(path)) continue;
                OverlayFontHandle h = ov.LoadFontFromFile(path, 18f, OverlayFontGlyphRange.ChineseSimplified,
                    mergeIntoPrevious: false, customRangeMin: 0, customRangeMax: 0);
                if (h.IsValid)
                {
                    _font = h;
                    ctx.Logger.Info("gm-bridge-panel: Chinese font loaded from " + path);
                    return true;
                }
            }
            catch (Exception ex)
            {
                ctx.Logger.Info($"gm-bridge-panel: font {path} failed: {ex.Message}");
            }
        }
        if (_fontAttempts >= 5)
            ctx.Logger.Info("gm-bridge-panel: no Chinese font could be loaded; falling back to the default font.");
        return false;
    }

    void DrawMainWindow(IOverlayDraw ui, IClientContext ctx)
    {
        float scale = LayoutScale(ui);
        OverlayState st = ui.State;
        float dispW = st.DisplayWidth > 0 ? st.DisplayWidth : 1600f;
        float dispH = st.DisplayHeight > 0 ? st.DisplayHeight : 900f;

        PollState(false);

        if (!_sizedOnce)
        {
            // Never exceed the display: on 4K/high-DPI screens a 1180×760 logical window scaled by the Windows
            // factor could overflow and clip the bottom rows, so clamp against the real display size (minus margin).
            float w = Math.Clamp(1180f * scale, 720f, Math.Max(720f, dispW - 60f));
            float h = Math.Clamp(760f * scale, 480f, Math.Max(480f, dispH - 80f));
            ui.SetNextWindowPos((dispW - w) * 0.5f, (dispH - h) * 0.5f, OverlayCond.FirstUseEver);
            ui.SetNextWindowSize(w, h, OverlayCond.FirstUseEver);
            _sizedOnce = true;
        }

        bool open = true;
        float alpha = Math.Clamp(_opacityPct / 100f, 0.25f, 1f);
        PushPanelBackdrop(ui, alpha);
        try
        {
            ui.BeginWindow(WindowTitle, ref open, OverlayWindowFlags.NoCollapse);
            if (!open) ctx.Game.Overlay.IsVisible = false;

            DrawHeader(ui, ctx);
            ui.Separator();

            float navW = Math.Clamp(128f * scale, 100f, 190f);
            ui.BeginChild("##gbp_nav", navW, 0f, OverlayChildFlags.Borders, OverlayWindowFlags.None);
            DrawNav(ui);
            ui.EndChild();

            ui.SameLine(0f, 8f);

            ui.BeginChild("##gbp_body", 0f, 0f, OverlayChildFlags.Borders, OverlayWindowFlags.None);
            switch (_page)
            {
                case "char": DrawCharPage(ui, ctx); break;
                case "give": DrawGivePage(ui, ctx); break;
                case "jewel": DrawJewelPage(ui, ctx); break;
                case "equip": DrawEquipPage(ui, ctx); break;
                case "bag": DrawBagPage(ui, ctx); break;
                case "asc": DrawAscendancyPage(ui, ctx); break;
                case "hideout": DrawHideoutPage(ui, ctx); break;
                case "cmd": DrawCmdPage(ui, ctx); break;
                case "dummy": DrawDummyPage(ui, ctx); break;
                case "challenge": DrawChallengePage(ui, ctx); break;
                case "autocast": DrawAutoCastPage(ui, ctx); break;
                case "buff": DrawBuffPage(ui, ctx); break;
                case "dpscfg": DrawDpsSettingsPage(ui, ctx); break;
                case "title": DrawTitlePage(ui, ctx); break;
                case "settings": DrawSettingsPage(ui, ctx); break;
                default: DrawCharPage(ui, ctx); break;
            }
            ui.EndChild();

            if (_msg.Length > 0 && Environment.TickCount64 < _msgExpiresMs)
            {
                ui.Separator();
                ui.TextColored(_msgColor, _msg);
            }

            ui.EndWindow();
        }
        finally
        {
            ui.PopStyleColor(5);
        }
    }

    /// <summary>
    /// Backgrounds only scale with the opacity slider; text and controls stay fully opaque for readability.
    /// Child windows are left transparent so they show the main window background underneath.
    /// </summary>
    static void PushPanelBackdrop(IOverlayDraw ui, float alpha)
    {
        byte A(float baseAlpha) => (byte)Math.Clamp((int)Math.Round(baseAlpha * alpha * 255f), 0, 255);
        ui.PushStyleColor(OverlayStyleColor.WindowBg, OverlayColors.Rgba(24, 25, 29, A(0.96f)));
        ui.PushStyleColor(OverlayStyleColor.ChildBg, OverlayColors.Rgba(0, 0, 0, 0));
        ui.PushStyleColor(OverlayStyleColor.PopupBg, OverlayColors.Rgba(24, 25, 29, A(0.98f)));
        ui.PushStyleColor(OverlayStyleColor.TitleBg, OverlayColors.Rgba(34, 62, 96, A(1f)));
        ui.PushStyleColor(OverlayStyleColor.TitleBgActive, OverlayColors.Rgba(40, 74, 114, A(1f)));
    }

    void DrawHeader(IOverlayDraw ui, IClientContext ctx)
    {
        ui.TextColored(OverlayColors.Gold, $"GM 桥 · 游戏内面板  v{PanelVersion}");
        ui.SameLine(0f, 12f);
        if (_connected)
            ui.BadgeChip($"已连接 :{_port}", OverlayColors.ChipOkBg, OverlayColors.Ok);
        else
            ui.BadgeChip("未连接服务端", OverlayColors.ChipBadBg, OverlayColors.Bad);
        ui.SameLine(0f, 8f);
        if (_serverVersion.Length > 0)
            ui.BadgeChip("服务端 " + _serverVersion, OverlayColors.ChipBg, OverlayColors.Accent);
        if (_state is { } state)
        {
            ui.SameLine(0f, 8f);
            if (_online && Prop(state, "character") is { } ch)
                ui.BadgeChip("角色 " + Str(ch, "name") + " · Lv" + Int(ch, "level"), OverlayColors.ChipBg, OverlayColors.Text);
            else
                ui.BadgeChip("没有角色在线", OverlayColors.ChipWarnBg, OverlayColors.Warn);
            if (!_allowEdits)
            {
                ui.SameLine(0f, 8f);
                ui.BadgeChip("写入已关闭", OverlayColors.ChipWarnBg, OverlayColors.Warn);
            }
        }
        else if (_connError.Length > 0)
        {
            ui.SameLine(0f, 8f);
            ui.TextColored(OverlayColors.Bad, _connError);
        }
        ui.SameLine(0f, 12f);
        if (ui.SmallButton(_dpsOn ? "伤害 DPS 窗：开" : "伤害 DPS 窗：关"))
            ToggleDpsOverlay();

        // Top-right language switch (中文 / EN). Labels carry ## ids so ImGui widget state survives toggling,
        // and "中文" is intentionally left untranslated in EN mode.
        float langX = ui.GetWindowSize().X - 104f * LayoutScale(ui);
        ui.SameLine(Math.Max(0f, langX), 4f);
        if (ui.SmallButton((_langEn ? "中文" : "● 中文") + "##gbp_lang_zh"))
        {
            if (_langEn) SetUiLanguage(false);
        }
        ui.SameLine(0f, 4f);
        if (ui.SmallButton((_langEn ? "● EN" : "EN") + "##gbp_lang_en"))
        {
            if (!_langEn) SetUiLanguage(true);
        }
    }

    void SetUiLanguage(bool en)
    {
        _langEn = en;
        PanelText.En = en;
        SavePanelSettings();
    }

    void DrawNav(IOverlayDraw ui)
    {
        ui.Spacing();
        foreach ((string id, string label) in Pages)
        {
            if (ui.Selectable(label, _page == id, OverlaySelectableFlags.None, 0f, 0f))
            {
                if (_page != id) OnPageOpened(id);
                _page = id;
            }
        }
        ui.Spacing();
        ui.Separator();
        ui.TextWrapped("F8 / Insert 显示或隐藏", OverlayColors.Muted);
        ui.TextWrapped("后端：gm-bridge 1.x", OverlayColors.Muted);
    }

    void OnPageOpened(string page)
    {
        switch (page)
        {
            case "equip": EnsureEquipmentLoaded(); break;
            case "bag": LoadBag(); break;
            case "asc": LoadAscendancy(); break;
            case "hideout": LoadHideout(); break;
            case "dummy": LoadDamage(); break;
            case "challenge": LoadChallenge(); break;
            case "autocast": PollSkillBar(true); break;
            case "buff": PollBuffs(true); break;
            case "dpscfg": PollDps(true); break;
            case "char": LoadSnapshots(); break;
            default: break;
        }
    }
}
