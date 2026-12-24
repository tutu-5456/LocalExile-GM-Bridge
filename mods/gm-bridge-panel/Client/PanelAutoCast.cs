using System.Text;
using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

/// <summary>
/// Auto-cast test page, server-side variant (route B, local test build).
/// The panel no longer sends synthetic input or scans the camera/world: it only reports which skill-bar slots are
/// enabled and heartbeats that configuration about three times a second. gm-bridge runs its own area-frame driver:
/// it selects the nearest living monster inside each skill's live maximum range (buffs included) and casts that slot
/// on the skill's own release cadence (cast/attack/channel timing and cooldown, also buff-inclusive), as long as the
/// skill is ready, mana allows and a target is in range. The player's own mouse/keyboard commands (walking) are
/// never touched.
/// </summary>
public sealed partial class GmBridgePanelMod
{
    const string AutoCastBindId = "gm-bridge-panel.autocast";
    const int DefaultAutoCastVk = 0x78; // F9

    /// <summary>Slot order matches the server: 0 LMB, 1 MMB, 2 RMB, 3-7 Q W E R T.</summary>
    sealed record AutoSlotSpec(string Key, int Slot, string Label, int Vk, bool IsMouse, uint MouseCode);

    static readonly AutoSlotSpec[] AutoSlots =
    [
        new("lmb", 0, "鼠标左键", 0, true, 1),
        new("rmb", 2, "鼠标右键", 0, true, 2),
        new("mmb", 1, "鼠标中键", 0, true, 3),
        new("q", 3, "Q", 0x51, false, 0),
        new("w", 4, "W", 0x57, false, 0),
        new("e", 5, "E", 0x45, false, 0),
        new("r", 6, "R", 0x52, false, 0),
        new("t", 7, "T", 0x54, false, 0),
    ];

    static readonly string[] AutoModeNames = ["自动（按技能类型）", "点按（非引导）", "长按（仅引导技能）"];

    // settings (persisted in panel-settings.json)
    bool _autoOn;
    volatile bool _pendingAutoToggle;
    bool _capturingAutoKey;
    bool _autoExcludeDummy;
    bool _autoFreqCustom;
    float _autoFreqPct = 100f;
    readonly bool[] _autoSlotEnabled = new bool[8];
    readonly int[] _autoSlotMode = new int[8]; // 0 auto, 1 press, 2 hold

    // runtime state (never persisted)
    JsonElement? _skillBar;
    long _skillBarLastPollMs;
    bool _skillBarInFlight;
    string _autoStatus = "未开启";
    JsonElement? _autoServer;
    string _autoSyncError = "";
    bool _autoSyncInFlight;
    bool _autoStopPending;
    long _autoLastSyncTicks;
    string _autoLastSignature = "";

    // Client-native hold (route C, local test build): channelled skills (Cyclone, ...) and Flicker Strike are driven
    // by holding the real skill key on the client while a monster is inside the skill's live maximum range. The game
    // itself then runs the held channel / repeated attack: it follows the mouse cursor, plays its animation and pays
    // its own costs. The server only handles the remaining slots.
    readonly bool[] _autoNativeHeld = new bool[8];
    readonly bool[] _autoNativeReal = new bool[8]; // true: held via SendInput (real key state); false: synthetic window message
    readonly bool[] _autoNativeFailLogged = new bool[8];
    bool _autoNativeHolding;
    long _autoNativeScanMs;
    bool _autoHasNearest;
    float _autoNearestDist;
    string _autoNearestName = "";
    uint _autoNearestId;
    string _autoNativeStatus = "";
    // Monster ids currently projected inside the game viewport (client camera); sent in the heartbeat so the server
    // only casts at monsters the player can actually see on screen. Valid=false means "no report" (no filter).
    readonly List<uint> _autoVisibleIds = new();
    bool _autoVisibleValid;

    // ────────────────────────────── settings ──────────────────────────────

    void LoadAutoCastSettings(JsonElement root)
    {
        if (root.TryGetProperty("autoExcludeDummy", out JsonElement dv) && dv.ValueKind is JsonValueKind.True or JsonValueKind.False)
            _autoExcludeDummy = dv.GetBoolean();
        if (root.TryGetProperty("autoFreqCustom", out JsonElement fc) && fc.ValueKind is JsonValueKind.True or JsonValueKind.False)
            _autoFreqCustom = fc.GetBoolean();
        if (root.TryGetProperty("autoFreqPct", out JsonElement fp) && fp.ValueKind == JsonValueKind.Number
            && fp.TryGetDouble(out double fpd))
            _autoFreqPct = (float)Math.Clamp(fpd, 25d, 500d);
        if (root.TryGetProperty("autoSlots", out JsonElement slots) && slots.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty row in slots.EnumerateObject())
            {
                int index = Array.FindIndex(AutoSlots, s => s.Key == row.Name);
                if (index < 0 || row.Value.ValueKind != JsonValueKind.Object) continue;
                if (row.Value.TryGetProperty("enabled", out JsonElement en) && en.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    _autoSlotEnabled[index] = en.GetBoolean();
                if (row.Value.TryGetProperty("mode", out JsonElement md) && md.TryGetInt32(out int mode))
                    _autoSlotMode[index] = Math.Clamp(mode, 0, 2);
            }
        }
    }

    void AddAutoCastSettings(Dictionary<string, object?> settings)
    {
        settings["autoExcludeDummy"] = _autoExcludeDummy;
        settings["autoFreqCustom"] = _autoFreqCustom;
        settings["autoFreqPct"] = Math.Round(Math.Clamp(_autoFreqPct, 25f, 500f), 0);
        var slots = new Dictionary<string, object?>();
        for (int i = 0; i < AutoSlots.Length; i++)
            slots[AutoSlots[i].Key] = new Dictionary<string, object?>
            {
                ["enabled"] = _autoSlotEnabled[i],
                ["mode"] = Math.Clamp(_autoSlotMode[i], 0, 2),
            };
        settings["autoSlots"] = slots;
    }

    void ResetAutoCastSettingsDefaults()
    {
        _autoExcludeDummy = false;
        _autoFreqCustom = false;
        _autoFreqPct = 100f;
        Array.Clear(_autoSlotEnabled);
        Array.Clear(_autoSlotMode);
        _autoOn = false;
        _autoServer = null;
        _autoSyncError = "";
        _autoSyncInFlight = false;
        _autoStopPending = false;
        _autoLastSignature = "";
        Array.Clear(_autoNativeHeld);
        Array.Clear(_autoNativeReal);
        Array.Clear(_autoNativeFailLogged);
        _autoNativeHolding = false;
        _autoNativeStatus = "";
        _autoHasNearest = false;
        _autoNearestDist = 0f;
        _autoNearestName = "";
        _autoNearestId = 0;
        _autoVisibleIds.Clear();
        _autoVisibleValid = false;
    }

    // ────────────────────────────── hotkey ──────────────────────────────

    string CurrentAutoCastBindingText(IClientContext ctx)
    {
        try
        {
            if (ctx.Game.Input.Keybinds.GetBinding(AutoCastBindId) is { } c && !c.IsEmpty) return DescribeChord(c);
        }
        catch (Exception)
        {
            // fall through to the default label
        }
        return VkName(DefaultAutoCastVk);
    }

    /// <summary>Called from <see cref="OnHotkeyCaptured"/> when the auto-cast page asked for a new key.</summary>
    void RebindAutoCastHotkey(IClientContext ctx, int key)
    {
        try
        {
            bool ok = ctx.Game.Input.Keybinds.Rebind(AutoCastBindId, KeyChord.FromKey(key, KeyModifiers.None),
                out IReadOnlyList<KeybindConflict> conflicts);
            if (!ok)
            {
                Notify("修改自走施法快捷键失败（该按键可能不可用）", OverlayColors.Bad);
                return;
            }
            if (conflicts is { Count: > 0 })
                Notify($"自走施法开关已改为 {VkName(key)}，注意：{conflicts[0].Message}", OverlayColors.Warn);
            else
                Notify($"自走施法开关已改为 {VkName(key)}", OverlayColors.Ok);
        }
        catch (Exception ex)
        {
            Notify("修改自走施法快捷键失败：" + ex.Message, OverlayColors.Bad);
        }
    }

    void ResetAutoCastBinding(IClientContext ctx)
    {
        try
        {
            if (ctx.Game.Input.Keybinds.ResetBinding(AutoCastBindId))
                Notify($"自走施法开关已恢复默认 {VkName(DefaultAutoCastVk)}", OverlayColors.Ok);
            else
                Notify("恢复自走施法快捷键失败", OverlayColors.Bad);
        }
        catch (Exception ex)
        {
            Notify("恢复自走施法默认快捷键失败：" + ex.Message, OverlayColors.Bad);
        }
    }

    // ────────────────────────────── skill bar poll ──────────────────────────────

    void PollSkillBar(bool force)
    {
        long now = Environment.TickCount64;
        // While auto-casting, refresh faster: the native hold checks live max range (buff-inclusive) and mana status.
        long minInterval = _autoOn ? 300 : 2000;
        if (_skillBarInFlight || (!force && now - _skillBarLastPollMs < minInterval)) return;
        _skillBarInFlight = true;
        _skillBarLastPollMs = now;
        Get("/api/skillbar", el =>
        {
            _skillBarInFlight = false;
            if (IsOk(el) || !IsTransport(el)) _skillBar = el;
        });
    }

    static JsonElement? FindBarSlot(JsonElement? bar, int slot)
    {
        if (bar is not { } b) return null;
        if (Prop(b, "slots") is not { } rows || rows.ValueKind != JsonValueKind.Array) return null;
        foreach (JsonElement row in rows.EnumerateArray())
            if (Int(row, "slot", -1) == slot) return row;
        return null;
    }

    // ────────────────────────────── toggle / server sync ──────────────────────────────

    void SetAutoCast(bool on, IClientContext ctx)
    {
        if (_autoOn == on) return;
        _autoOn = on;
        _autoLastSignature = "";
        _autoLastSyncTicks = 0;
        if (on)
        {
            _autoStatus = "已开启：等待技能栏与索敌…";
            _autoSyncError = "";
            _autoServer = null;
            _autoNativeScanMs = 0;
            _autoHasNearest = false;
            _autoVisibleIds.Clear();
            _autoVisibleValid = false;
            PollSkillBar(true);
            Notify($"自走施法：开（{CurrentAutoCastBindingText(ctx)} 关闭）", OverlayColors.Ok);
        }
        else
        {
            ReleaseAllNativeHolds(ctx);
            _autoNativeStatus = "";
            _autoStatus = "已关闭";
            _autoStopPending = true;
            SyncAutoCastToServer(false, false, force: true);
            Notify("自走施法：关", OverlayColors.Muted);
        }
    }

    /// <summary>Stops the server half on unload (the 1.5 s stale reaper is the fallback when this cannot be sent).</summary>
    void ShutdownAutoCast()
    {
        if (_ctx is { } ctx) ReleaseAllNativeHolds(ctx);
        if (!_autoOn && !_autoStopPending) return;
        _autoOn = false;
        _autoStopPending = false;
        try { _api.PostAsync("/api/autocast", new { enabled = false }).Wait(400); }
        catch (Exception) { }
    }

    // ────────────────────────────── client-native hold ──────────────────────────────

    static bool AutoMouseHeld(IClientContext ctx)
    {
        try
        {
            IInputService? input = ctx.Game.Input;
            if (input is null) return false;
            return input.IsMouseButtonDown(MouseButton.Left) || input.IsMouseButtonDown(MouseButton.Right);
        }
        catch (Exception) { return false; }
    }

    bool AutoSlotNative(int index)
    {
        AutoSlotSpec spec = AutoSlots[index];
        if (spec.IsMouse || !_autoSlotEnabled[index]) return false;
        if (_autoSlotMode[index] == 1) return false; // 点按模式：不原生长按（交给服务端规则/跳过）
        if (_skillBar is not { } bar || !IsOk(bar)) return false;
        JsonElement? entry = FindBarSlot(bar, spec.Slot);
        return entry is { } e && Bool(e, "nativeHold");
    }

    void ReleaseNativeHold(IOverlayService? ov, int index)
    {
        if (!_autoNativeHeld[index]) return;
        _autoNativeHeld[index] = false;
        uint vk = (uint)AutoSlots[index].Vk;
        if (_autoNativeReal[index])
        {
            _autoNativeReal[index] = false;
            NativeKeyInput.Release(vk);
            return;
        }
        if (ov is null) return;
        try { ov.SendSyntheticInput(OverlaySyntheticInputKind.KeyUp, vk, 0, 0, 0); }
        catch (Exception) { }
    }

    void ReleaseAllNativeHolds(IClientContext ctx)
    {
        IOverlayService? ov = null;
        try { ov = ctx.Game.Overlay; } catch (Exception) { }
        for (int i = 0; i < _autoNativeHeld.Length; i++)
        {
            ReleaseNativeHold(ov, i);
            _autoNativeFailLogged[i] = false;
        }
        _autoNativeHolding = false;
    }

    static bool IsDummyDisplayName(string name) =>
        name.Contains("木桩", StringComparison.Ordinal) || name.Contains("Dummy", StringComparison.OrdinalIgnoreCase);

    static void AutoDiag(IClientContext ctx, string line)
    {
        try
        {
            string dir = ctx.ModDataDirectory;
            if (string.IsNullOrEmpty(dir)) return;
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "autocast-debug.log"),
                DateTime.Now.ToString("HH:mm:ss.fff ") + line + "\n");
        }
        catch (Exception) { }
    }

    void ScanAutoNearest(IClientContext ctx, IWorldService world, WorldEntitySnapshot player)
    {
        _autoHasNearest = false;
        _autoNearestDist = float.MaxValue;
        _autoNearestName = "";
        _autoNearestId = 0;
        _autoVisibleIds.Clear();
        _autoVisibleValid = false;
        try
        {
            var query = new WorldEntityQuery(
                WorldEntityKind.Monster | WorldEntityKind.Alive | WorldEntityKind.Targetable,
                WorldEntityKind.None, null, null, null, false, null);
            IReadOnlyList<WorldEntitySnapshot> entities = world.GetEntities(query);
            if (entities is null) return;
            ICameraService? camera = null;
            CameraState? cam = null;
            bool canProject = false;
            try
            {
                camera = ctx.Game.Camera;
                if (camera is not null)
                {
                    cam = camera.GetState();
                    canProject = cam.IsValid && cam.ViewportWidth > 0f && cam.ViewportHeight > 0f;
                }
            }
            catch (Exception) { canProject = false; }
            float vw = cam?.ViewportWidth ?? 0f, vh = cam?.ViewportHeight ?? 0f;
            float best = float.MaxValue;
            foreach (WorldEntitySnapshot e in entities)
            {
                if (e is null || !e.IsMonster || !e.IsAlive || !e.IsTargetable || e.IsPlayer) continue;
                string label = e.DisplayName ?? "";
                if (_autoExcludeDummy && IsDummyDisplayName(label)) continue;
                if (canProject)
                {
                    try
                    {
                        // Screen visibility: the monster's own world position must project in front of the camera and
                        // inside the render viewport (the same rule as "can the player see it on screen").
                        if (camera!.TryWorldToScreen(e.Position, out float sx, out float sy)
                            && sx >= 0f && sx <= vw && sy >= 0f && sy <= vh && _autoVisibleIds.Count < 128)
                            _autoVisibleIds.Add(e.EntityId);
                    }
                    catch (Exception) { }
                }
                float dx = e.GridX - player.GridX;
                float dy = e.GridY - player.GridY;
                float d = MathF.Sqrt(dx * dx + dy * dy);
                if (d >= best) continue;
                best = d;
                _autoHasNearest = true;
                _autoNearestDist = d;
                _autoNearestName = label;
                _autoNearestId = e.EntityId;
            }
            _autoVisibleValid = canProject;
        }
        catch (Exception) { _autoVisibleIds.Clear(); _autoVisibleValid = false; }
    }

    void UpdateNativeHolds(IClientContext ctx)
    {
        IWorldService? world = ctx.Game.World;
        IOverlayService? ov = ctx.Game.Overlay;
        WorldEntitySnapshot? player = null;
        if (world is not null)
        {
            try { player = world.GetLocalPlayer(); } catch (Exception) { }
        }
        if (world is null || ov is null || !ov.IsAvailable || player is null)
        {
            _autoVisibleIds.Clear();
            _autoVisibleValid = false;
            ReleaseAllNativeHolds(ctx);
            _autoNativeStatus = world is null || ov is null || !ov.IsAvailable
                ? "客户端世界/Overlay 服务不可用"
                : "不在游戏区域（没有本地角色）";
            return;
        }
        if (!NativeKeyInput.GameHasForeground())
        {
            // Never leave a real held key behind (or inject it into another foreground app) after alt-tab / loss.
            _autoVisibleIds.Clear();
            _autoVisibleValid = false;
            ReleaseAllNativeHolds(ctx);
            _autoNativeStatus = "游戏窗口不在前台（已松开按键）";
            return;
        }
        long now = Environment.TickCount64;
        if (now - _autoNativeScanMs >= 30)
        {
            _autoNativeScanMs = now;
            ScanAutoNearest(ctx, world, player);
        }
        bool mouseHeld = AutoMouseHeld(ctx);
        var sb = new StringBuilder();
        bool anyHeld = false;
        bool anyNative = false;
        for (int i = 0; i < AutoSlots.Length; i++)
        {
            AutoSlotSpec spec = AutoSlots[i];
            if (!AutoSlotNative(i))
            {
                ReleaseNativeHold(ov, i);
                continue;
            }
            anyNative = true;
            JsonElement? entry = FindBarSlot(_skillBar, spec.Slot);
            int range = entry is { } er ? Int(er, "range", 0) : 0;
            bool channelled = entry is { } ec && Bool(ec, "channelled");
            bool manaOk = entry is { } em && Bool(em, "manaOk");
            bool inRange = range > 0 && _autoHasNearest && _autoNearestDist <= range + 0.01f;
            // Flicker Strike (held repeat attack, not channelled): only while the mouse is not held for walking; the
            // moment the player stops, it starts and stays held. Cyclone (channelled) is held even while moving.
            bool stationaryOk = channelled || !mouseHeld;
            bool want = inRange && manaOk && stationaryOk;
            if (want)
            {
                if (!_autoNativeHeld[i])
                {
                    // Channelled skills (Cyclone, ...) hold the skill key with a real OS-level key press (SendInput)
                    // so the client's own key state sees it as held while the mouse button stays down for walking:
                    // the game then runs its native channel (moves with the cursor, animation, cadence, costs) and
                    // stops sending plain Move orders that would cancel the channel. Non-channelled holds
                    // (Flicker Strike) keep the lighter synthetic window-message key hold.
                    uint vk = (uint)spec.Vk;
                    bool ok;
                    if (channelled)
                    {
                        ok = NativeKeyInput.Hold(vk);
                        if (ok) _autoNativeReal[i] = true;
                    }
                    else
                    {
                        try { ok = ov.SendSyntheticInput(OverlaySyntheticInputKind.KeyDown, vk, 0, 0, 0); }
                        catch (Exception) { ok = false; }
                    }
                    string nm0 = entry is { } ed ? Str(ed, "name") : "";
                    if (ok)
                    {
                        _autoNativeHeld[i] = true;
                        _autoNativeFailLogged[i] = false;
                        AutoDiag(ctx, $"native down {spec.Label} {nm0} kind={(channelled ? "real" : "msg")} dist={_autoNearestDist:0.00} range={range} manaOk={manaOk} near={_autoNearestName}");
                    }
                    else if (!_autoNativeFailLogged[i])
                    {
                        _autoNativeFailLogged[i] = true;
                        AutoDiag(ctx, $"native down FAILED {spec.Label} {nm0} kind={(channelled ? "real" : "msg")} foreground={NativeKeyInput.GameHasForeground()} dist={_autoNearestDist:0.00} range={range}");
                    }
                }
                if (_autoNativeHeld[i])
                {
                    anyHeld = true;
                    string nm = entry is { } en ? Str(en, "name") : "";
                    if (sb.Length > 0) sb.Append(" · ");
                    sb.Append($"长按 {spec.Label} {nm}（最近 {_autoNearestName} {_autoNearestDist:0.0}/{range} 格）");
                    continue;
                }
            }
            else
            {
                if (_autoNativeHeld[i])
                {
                    string sk0 = entry is { } ex ? Str(ex, "name") : "";
                    string why = range <= 0 ? "no-range" : !manaOk ? "no-mana" : !inRange
                        ? $"out-of-range dist={_autoNearestDist:0.00} range={range} has={_autoHasNearest}" : "stationary";
                    AutoDiag(ctx, $"native up {spec.Label} {sk0} reason={why}");
                }
                _autoNativeFailLogged[i] = false;
                ReleaseNativeHold(ov, i);
            }
            if (sb.Length > 0) sb.Append(" · ");
            string sk = entry is { } es ? Str(es, "name") : "";
            if (range <= 0) sb.Append($"{spec.Label} {sk}：无范围数据");
            else if (!manaOk) sb.Append($"{spec.Label} {sk}：蓝耗/资源不足");
            else if (!inRange)
                sb.Append(_autoHasNearest
                    ? $"等待范围内怪物 {spec.Label} {sk}（最近 {_autoNearestName} {_autoNearestDist:0.0}/{range} 格）"
                    : $"范围内没有怪物 {spec.Label} {sk}（范围 {range} 格）");
            else if (!stationaryOk) sb.Append($"{spec.Label} {sk}：移动中不施放（松开鼠标后长按）");
            else sb.Append($"{spec.Label} {sk}：长按失败（请确认游戏窗口在前台）");
        }
        _autoNativeHolding = anyHeld;
        _autoNativeStatus = anyNative ? sb.ToString() : "";
    }

    string AutoSignature(bool paused)
    {
        var sb = new StringBuilder(96);
        sb.Append(_autoExcludeDummy ? '1' : '0').Append(paused ? 'p' : 'r');
        sb.Append(_autoNativeHolding ? 'h' : '-');
        sb.Append("|f").Append(_autoFreqCustom ? '1' : '0').Append(':').Append(Math.Round(Math.Clamp(_autoFreqPct, 25f, 500f)));
        for (int i = 0; i < AutoSlots.Length; i++)
            sb.Append('|').Append(_autoSlotEnabled[i] ? '1' : '0').Append(':').Append(_autoSlotMode[i])
              .Append(AutoSlotNative(i) ? 'N' : 'd');
        return sb.ToString();
    }

    /// <summary>Order-independent digest of the on-screen monster ids; changing it re-syncs the heartbeat right away
    /// so the server stops casting at a monster the moment it leaves the viewport.</summary>
    string VisibleSignature()
    {
        if (!_autoVisibleValid) return "vx";
        if (_autoVisibleIds.Count == 0) return "v0";
        ulong sum = 0;
        uint mix = 0;
        for (int i = 0; i < _autoVisibleIds.Count; i++)
        {
            ulong id = _autoVisibleIds[i];
            sum += id * 2654435761UL;
            mix ^= (uint)(id ^ (id >> 17));
        }
        return $"v{_autoVisibleIds.Count}:{sum:x}:{mix:x}";
    }

    string AutoCastSignature(bool paused) => AutoSignature(paused) + "|" + VisibleSignature();

    void SyncAutoCastToServer(bool enabled, bool paused, bool force)
    {
        if (_autoSyncInFlight)
        {
            if (!enabled) _autoStopPending = true;
            return;
        }
        if (!enabled && !_autoStopPending && !force) return;
        _autoSyncInFlight = true;
        _autoLastSyncTicks = Environment.TickCount64;
        if (!enabled)
        {
            _autoStopPending = false;
            _autoLastSignature = "";
        }
        else
        {
            _autoLastSignature = AutoCastSignature(paused);
        }
        object body;
        if (enabled)
        {
            var slots = new List<object>(AutoSlots.Length);
            for (int i = 0; i < AutoSlots.Length; i++)
                slots.Add(new
                {
                    slot = AutoSlots[i].Slot,
                    enabled = _autoSlotEnabled[i],
                    mode = _autoSlotMode[i],
                    native = AutoSlotNative(i),
                });
            // The monsters the player can actually see in the viewport right now (server entity ids). The server
            // only targets ids in this list, so a monster off-screen (or behind the viewport edge) is never cast at.
            // While the camera report is not valid an empty list is sent: the server must not cast blind.
            uint[] visible = _autoVisibleValid ? _autoVisibleIds.ToArray() : Array.Empty<uint>();
            body = new
            {
                enabled = true,
                paused,
                excludeDummy = _autoExcludeDummy,
                nativeHolding = _autoNativeHolding && !paused,
                freqPct = _autoFreqCustom ? (int)Math.Round(Math.Clamp(_autoFreqPct, 25f, 500f)) : 100,
                visibleMonsters = visible,
                slots,
            };
        }
        else
        {
            body = new { enabled = false };
        }
        _ = _api.PostAsync("/api/autocast", body).ContinueWith(t =>
        {
            JsonElement el = t.IsCompletedSuccessfully ? t.Result
                : JsonSerializer.SerializeToElement(new Dictionary<string, object?> { ["ok"] = false, ["error"] = "请求失败", ["transport"] = true });
            Enqueue(() =>
            {
                _autoSyncInFlight = false;
                if (IsOk(el))
                {
                    _autoServer = el;
                    _autoSyncError = "";
                }
                else
                {
                    _autoSyncError = Err(el);
                    if (IsTransport(el)) { _connected = false; _connError = Err(el); }
                }
            });
        }, TaskScheduler.Default);
    }

    // ────────────────────────────── per-frame tick ──────────────────────────────

    void AutoCastTick(IClientContext ctx, bool uiWantsTextInput)
    {
        if (_pendingAutoToggle)
        {
            _pendingAutoToggle = false;
            SetAutoCast(!_autoOn, ctx);
        }
        if (!_autoOn || _unloading)
        {
            ReleaseAllNativeHolds(ctx);
            _autoNativeStatus = "";
            if (_autoStopPending && !_autoSyncInFlight)
                SyncAutoCastToServer(false, false, force: true);
            return;
        }

        PollSkillBar(false);
        string paused = "";
        if (uiWantsTextInput) paused = "面板输入框聚焦，暂停";
        else if (_capturingAutoKey) paused = "正在设置快捷键，暂停";
        else
        {
            bool textFocused = false;
            try { textFocused = ctx.Game.Input.IsTextInputFocused; } catch (Exception) { }
            if (textFocused) paused = "游戏聊天/搜索框聚焦，暂停";
            else
            {
                try
                {
                    IScreensService? screens = ctx.Game.Screens;
                    if (screens is not null && (screens.ActivePanels & TitleBlockingPanels) != 0)
                        paused = "系统界面打开（背包/天赋/商店等），暂停";
                }
                catch (Exception) { }
            }
        }

        if (paused.Length > 0)
        {
            ReleaseAllNativeHolds(ctx);
            _autoNativeStatus = paused;
        }
        else if (_skillBar is not { } bar || !IsOk(bar))
        {
            // Until the skill bar (skill traits, live range, native-hold flags) is known the server must not cast:
            // otherwise it could direct-cast a held channel before the panel takes it over.
            ReleaseAllNativeHolds(ctx);
            _autoNativeStatus = "等待技能栏数据（角色需在线）";
            paused = "等待技能栏数据（角色需在线）";
        }
        else
        {
            UpdateNativeHolds(ctx);
        }

        string signature = AutoCastSignature(paused.Length > 0);
        long tickNow = Environment.TickCount64;
        bool sigChanged = signature != _autoLastSignature;
        if ((sigChanged && tickNow - _autoLastSyncTicks >= 60) || tickNow - _autoLastSyncTicks >= 300)
            SyncAutoCastToServer(true, paused.Length > 0, force: sigChanged);

        if (paused.Length > 0)
            _autoStatus = paused;
        else
        {
            string nativePart = _autoNativeStatus.Length > 0 ? "原生长按：" + _autoNativeStatus : "";
            string serverPart = _autoServer is { } srv && IsOk(srv) ? "服务端：" + Str(srv, "note") : "等待服务端状态…";
            _autoStatus = nativePart.Length > 0 ? nativePart + " ｜ " + serverPart : serverPart;
        }
    }

    // ────────────────────────────── page ──────────────────────────────

    static string AutoSkillTags(JsonElement? entry)
    {
        if (entry is not { } e) return "未读到";
        if (Bool(e, "empty")) return "空";
        var tags = new List<string>();
        if (Bool(e, "reservation")) tags.Add("保留/增益");
        if (Bool(e, "channelled")) tags.Add("引导");
        if (Bool(e, "nativeHold")) tags.Add("客户端长按");
        if (Bool(e, "instant")) tags.Add("即时");
        if (Bool(e, "aura")) tags.Add("光环");
        if (Bool(e, "movement")) tags.Add("位移");
        else if (Bool(e, "attack")) tags.Add("攻击");
        else if (Bool(e, "spell")) tags.Add("法术");
        if (!Bool(e, "hasRow")) tags.Add("动作");
        else if (!Bool(e, "manuallyCasted")) tags.Add("不可手动");
        return tags.Count > 0 ? string.Join(" · ", tags) : "—";
    }

    string AutoSkillCadence(JsonElement? entry)
    {
        if (entry is not { } e || Bool(e, "empty")) return "—";
        int nativePeriod = Int(e, "periodMs", 0);
        int period = nativePeriod;
        bool scaled = _autoFreqCustom && nativePeriod > 0 && !Bool(e, "instant") && !Bool(e, "reservation")
            && !Bool(e, "channelled") && !Bool(e, "nativeHold");
        if (scaled)
            period = (int)Math.Max(33, Math.Round(nativePeriod * 100.0 / Math.Clamp(_autoFreqPct, 25f, 500f)));
        int range = Int(e, "range", 0);
        int cd = Int(e, "cooldownMs", 0);
        int rem = Int(e, "remainingMs", 0);
        var sb = new StringBuilder();
        if (period > 0)
        {
            sb.Append($"释放间隔 {period} ms");
            if (scaled && period != nativePeriod) sb.Append($"（原生 {nativePeriod}）");
        }
        if (cd > 0)
        {
            if (sb.Length > 0) sb.Append(" · ");
            sb.Append($"冷却 {cd} ms");
            if (rem > 0) sb.Append($"（剩 {rem}）");
            else if (rem < 0) sb.Append("（冻结）");
        }
        if (range > 0)
        {
            if (sb.Length > 0) sb.Append(" · ");
            sb.Append($"最大范围 {range} 格");
        }
        if (!Bool(e, "manaOk") && !Bool(e, "reservation"))
        {
            if (sb.Length > 0) sb.Append(" · ");
            sb.Append("蓝耗不足");
        }
        return sb.Length > 0 ? sb.ToString() : "—";
    }

    void DrawAutoCastPage(IOverlayDraw ui, IClientContext ctx)
    {
        float scale = LayoutScale(ui);
        PollSkillBar(false);

        ui.SeparatorText("自走施法");
        ui.Spacing();

        ui.BadgeChip(_autoOn ? "自走施法：开" : "自走施法：关",
            _autoOn ? OverlayColors.ChipOkBg : OverlayColors.ChipBg,
            _autoOn ? OverlayColors.Ok : OverlayColors.Muted);
        ui.SameLine(0f, 8f);
        if (ui.Button(_autoOn ? "关闭自走施法" : "开启自走施法", 0f, 0f))
            SetAutoCast(!_autoOn, ctx);
        ui.SameLine(0f, 12f);
        ui.Text("开关快捷键");
        ui.SameLine(0f, 6f);
        ui.BadgeChip(CurrentAutoCastBindingText(ctx), OverlayColors.ChipBg, OverlayColors.Accent);
        ui.SameLine(0f, 8f);
        if (!_capturingKey)
        {
            if (ui.Button("修改快捷键##auto_key_edit", 0f, 0f))
            {
                _capturingAutoKey = true;
                _capturingKey = true;
                Notify("请按下自走施法的新快捷键…（Esc 取消）", OverlayColors.Warn);
            }
            ui.SameLine(0f, 6f);
            if (ui.Button("恢复默认 F9##auto_key_reset", 0f, 0f)) ResetAutoCastBinding(ctx);
        }
        else
        {
            ui.TextColored(OverlayColors.Warn, "请按新按键…（Esc 取消）");
            ui.SameLine(0f, 6f);
            if (ui.Button("取消##auto_key_cancel", 0f, 0f))
            {
                _capturingKey = false;
                _capturingAutoKey = false;
            }
        }
        ui.Spacing();
        ui.SeparatorText("行为设置");
        ui.Spacing();
        ui.BadgeChip("释放频率与最大范围：自动读取各技能（已计入增益）", OverlayColors.ChipBg, OverlayColors.Accent);
        bool excludeDummy = _autoExcludeDummy;
        if (ui.Checkbox("索敌时排除测试木桩##auto_dummy", ref excludeDummy))
        {
            _autoExcludeDummy = excludeDummy;
            SavePanelSettings();
        }
        ui.TextWrapped("默认不排除：测试木桩也是合法目标；勾上后索敌会跳过名字含「木桩 / Dummy」的怪物。", OverlayColors.Muted);

        ui.Spacing();
        bool freqOn = _autoFreqCustom;
        if (ui.Checkbox("自定义技能释放频率（按倍率缩放原生释放间隔）##auto_freq_on", ref freqOn))
        {
            _autoFreqCustom = freqOn;
            SavePanelSettings();
        }
        if (_autoFreqCustom)
        {
            ui.SameLine(0f, 10f);
            ui.Text("释放频率倍率");
            ui.SameLine(0f, 6f);
            ui.SetNextItemWidth(240f * scale);
            float pct = _autoFreqPct;
            bool pctChanged = ui.SliderFloat("##auto_freq_pct", ref pct, 25f, 500f, "%.0f %%");
            if (pctChanged) _autoFreqPct = Math.Clamp(pct, 25f, 500f);
            ui.SameLine(0f, 6f);
            ui.SetNextItemWidth(88f * scale);
            if (ui.InputFloat("##auto_freq_pct_num", ref pct, 5f, 25f, "%.0f %%", OverlayInputTextFlags.None))
            {
                _autoFreqPct = Math.Clamp(pct, 25f, 500f);
                pctChanged = true;
            }
            ui.SameLine(0f, 6f);
            if (ui.SmallButton("-##auto_freq_minus"))
            {
                _autoFreqPct = Math.Clamp(_autoFreqPct - 25f, 25f, 500f);
                pctChanged = true;
            }
            ui.SameLine(0f, 4f);
            if (ui.SmallButton("+##auto_freq_plus"))
            {
                _autoFreqPct = Math.Clamp(_autoFreqPct + 25f, 25f, 500f);
                pctChanged = true;
            }
            if (pctChanged && !ui.IsItemActive()) SavePanelSettings();
        }
        ui.TextWrapped("100% = 原生释放间隔；>100% 更快（原生间隔 × 100 / 倍率，最低 33 ms），<100% 更慢。", OverlayColors.Muted);

        ui.Spacing();
        ui.SeparatorText("技能栏");
        ui.Spacing();
        if (ui.SmallButton("立即刷新技能栏##auto_refresh")) PollSkillBar(true);
        ui.SameLine(0f, 8f);
        if (_skillBar is { } bar && IsOk(bar))
            ui.TextWrapped($"武器套装 {Int(bar, "weaponSet") + 1} · {Int(bar, "slotCount")} 个槽位（0=左键 1=中键 2=右键 3–7=Q W E R T）", OverlayColors.Muted);
        else if (_skillBar is { } bad)
            ui.TextWrapped("读取技能栏失败：" + Err(bad), OverlayColors.Muted);
        else
            ui.TextWrapped("尚未读取技能栏（需要角色在线）", OverlayColors.Muted);

        ui.Spacing();
        ui.BeginTable("gbp_auto_tbl", 6,
            OverlayTableFlags.BordersInnerH | OverlayTableFlags.RowBg | OverlayTableFlags.SizingStretchProp, 0f, 0f);
        {
            ui.TableSetupColumn("按键", OverlayTableColumnFlags.WidthFixed, 86f);
            ui.TableSetupColumn("技能", OverlayTableColumnFlags.WidthStretch, 1.1f);
            ui.TableSetupColumn("类型（服务端）", OverlayTableColumnFlags.WidthStretch, 1.1f);
            ui.TableSetupColumn("释放频率 / 最大范围（含增益）", OverlayTableColumnFlags.WidthStretch, 1.8f);
            ui.TableSetupColumn("启用", OverlayTableColumnFlags.WidthFixed, 64f);
            ui.TableSetupColumn("模式", OverlayTableColumnFlags.WidthFixed, 200f);
            ui.TableHeadersRow();
            for (int i = 0; i < AutoSlots.Length; i++)
            {
                AutoSlotSpec spec = AutoSlots[i];
                JsonElement? entry = FindBarSlot(_skillBar, spec.Slot);
                ui.TableNextRow(0, 0);
                ui.TableNextColumn();
                ui.Text(spec.Label);
                ui.TableNextColumn();
                if (entry is { } e && !Bool(e, "empty"))
                {
                    string nm = Str(e, "name");
                    ui.Text(nm.Length > 0 ? nm : Str(e, "effect"));
                }
                else
                {
                    ui.TextWrapped("空", OverlayColors.Muted);
                }
                ui.TableNextColumn();
                ui.TextWrapped(AutoSkillTags(entry), OverlayColors.Muted);
                ui.TableNextColumn();
                ui.TextWrapped(AutoSkillCadence(entry), OverlayColors.Muted);
                ui.TableNextColumn();
                bool enabled = _autoSlotEnabled[i];
                if (ui.Checkbox($"##auto_en_{spec.Key}", ref enabled))
                {
                    _autoSlotEnabled[i] = enabled;
                    SavePanelSettings();
                }
                ui.TableNextColumn();
                ui.SetNextItemWidth(150f * scale);
                int mode = _autoSlotMode[i];
                if (ui.Combo($"##auto_mode_{spec.Key}", ref mode, AutoModeNames))
                {
                    _autoSlotMode[i] = Math.Clamp(mode, 0, 2);
                    SavePanelSettings();
                }
            }
            ui.EndTable();
        }

        ui.Spacing();
        ui.SeparatorText("运行状态（面板）");
        ui.Spacing();
        ui.BadgeChip(_autoOn ? "开关：开" : "开关：关",
            _autoOn ? OverlayColors.ChipOkBg : OverlayColors.ChipBg,
            _autoOn ? OverlayColors.Ok : OverlayColors.Muted);
        ui.Spacing();
        ui.TextColored(_autoOn ? OverlayColors.Ok : OverlayColors.Muted, _autoStatus);
        if (_autoNativeStatus.Length > 0 && _autoOn)
        {
            ui.TextWrapped("原生长按（客户端按键）：" + _autoNativeStatus, OverlayColors.Muted);
            float nd = _autoNearestDist;
            uint nid = _autoNearestId;
            ui.TextWrapped(_autoHasNearest
                ? $"最近怪物：#{nid} {_autoNearestName} · 网格距离 {nd:0.0} 格（严格 ≤ 技能最大范围才按键）"
                : "当前没有可索敌的存活怪物", OverlayColors.Muted);
        }

        ui.Spacing();
        ui.SeparatorText("服务端 /api/autocast");
        ui.Spacing();
        if (_autoSyncError.Length > 0)
            ui.TextColored(OverlayColors.Bad, "上报错误：" + _autoSyncError);
        if (_autoServer is { } srv && IsOk(srv))
        {
            ui.BadgeChip(Bool(srv, "enabled") ? "服务端：运行中" : "服务端：已停止",
                Bool(srv, "enabled") ? OverlayColors.ChipOkBg : OverlayColors.ChipBg,
                Bool(srv, "enabled") ? OverlayColors.Ok : OverlayColors.Muted);
            ui.SameLine(0f, 8f);
            ui.BadgeChip($"累计施放 {Long(srv, "totalCasts")}", OverlayColors.ChipBg, OverlayColors.Gold);
            if (Bool(srv, "paused"))
            {
                ui.SameLine(0f, 8f);
                ui.BadgeChip("已暂停", OverlayColors.ChipBg, OverlayColors.Warn);
            }
            else
            {
                ui.SameLine(0f, 8f);
                int lastPeriod = Int(srv, "lastPeriodMs", 0);
                int lastRange = Int(srv, "lastRange", 0);
                if (lastPeriod > 0)
                    ui.BadgeChip($"最近：间隔 {lastPeriod} ms · 范围 {lastRange} 格", OverlayColors.ChipBg, OverlayColors.Accent);
            }
            ui.SameLine(0f, 8f);
            uint srvTarget = (uint)Math.Max(0, Long(srv, "targetId"));
            ui.TextWrapped(srvTarget != 0
                ? $"目标 #{srvTarget} {Str(srv, "targetName")} · {Int(srv, "targetHp")}/{Int(srv, "targetMaxHp")}"
                : "当前无目标", OverlayColors.Muted);
            ui.SameLine(0f, 8f);
            int ch = Int(srv, "channelSlot", -1);
            if (ch >= 0)
            {
                ui.BadgeChip("引导中槽位 " + ch, OverlayColors.ChipOkBg, OverlayColors.Ok);
                ui.SameLine(0f, 8f);
            }
            ui.Text($"服务端状态：{Str(srv, "note")}");
            if (Prop(srv, "attempts") is { } attempts && attempts.ValueKind == JsonValueKind.Object)
            {
                var parts = new List<string>();
                foreach (JsonProperty row in attempts.EnumerateObject())
                    if (row.Value.ValueKind == JsonValueKind.Number && row.Value.TryGetInt64(out long n))
                    {
                        int slot = int.TryParse(row.Name, out int s) ? s : -1;
                        string key = AutoSlots.FirstOrDefault(a => a.Slot == slot)?.Label ?? ("槽" + (slot + 1));
                        parts.Add($"{key}×{n}");
                    }
                if (parts.Count > 0) ui.TextWrapped("各槽位尝试次数：" + string.Join(" · ", parts), OverlayColors.Muted);
            }
        }
        else
        {
            ui.TextWrapped("等待服务端回复…", OverlayColors.Muted);
        }
    }
}
