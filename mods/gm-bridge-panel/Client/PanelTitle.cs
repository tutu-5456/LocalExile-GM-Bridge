using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;
using LocalExile.Client.Sdk.Raw;

namespace LocalExile.Mods.GmBridgePanel;

/// <summary>
/// Experimental "称号(测试)" page: a DNF-style decorative title that follows the local character's head.
/// It is drawn entirely by this client mod through the LECE overlay: the character's world position
/// (IWorldService.GetLocalPlayer) is projected with ICameraService.TryWorldToScreen and then rendered into the
/// click-through Foreground screen draw list (text + optional animated GIF banner uploaded as GPU textures).
/// It never changes the game's native nameplate, chat name, character save or server state, and is only
/// visible on this client.
/// </summary>
public sealed partial class GmBridgePanelMod
{
    sealed record TitlePreset(string Name, string Text, string Hex);

    static readonly TitlePreset[] TitlePresets =
    [
        new("破晓者", "★ 破晓者 ★", "#FFD35A"),
        new("虚空行者", "『 虚空行者 』", "#B48CFF"),
        new("流放之王", "【 流放之王 】", "#FF8259"),
        new("无双战神", "☆ 无双战神 ☆", "#7FD9FF"),
    ];

    sealed class TitleGifFrame
    {
        public int DelayMs;
        public byte[] Rgba = [];
        public OverlayTextureHandle Texture;
        public bool Failed;
    }

    sealed class TitleGif
    {
        public string Path = "";
        public int Width;
        public int Height;
        public int TotalMs;
        // Visible artwork rect measured after decoding/keying (pixels, union over all frames):
        // [ContentX0, ContentX1) x [ContentY0, ContentY1). Transparent canvas margins are excluded so different
        // GIFs can be normalized to the same visible size when switching titles.
        public int ContentX0, ContentY0, ContentX1, ContentY1;
        public float ContentW => Math.Max(1f, ContentX1 - ContentX0);
        public float ContentH => Math.Max(1f, ContentY1 - ContentY0);
        public float ContentFractionX => ContentW / Math.Max(1f, Width);
        public float ContentFractionY => ContentH / Math.Max(1f, Height);
        public List<TitleGifFrame> Frames = [];
        public string Error = "";
    }

    /// <summary>System panels that cover the world (inventory, stash, passive/atlas tree, vendors, settings,
    /// character sheet, map device, trade, etc.). While any of these is open the title is hidden so it never
    /// floats over system UI. HUD / minimap / chat box are deliberately not in this mask.</summary>
    const GamePanel TitleBlockingPanels =
        GamePanel.Inventory | GamePanel.Stash | GamePanel.MapStash | GamePanel.BlightStash
        | GamePanel.PassiveTree | GamePanel.Vendor | GamePanel.AtlasPassiveTree | GamePanel.NpcDialogue
        | GamePanel.PlayerTrade | GamePanel.EscapeMenu | GamePanel.DeathScreen | GamePanel.CharacterSheet
        | GamePanel.MapDevice | GamePanel.CraftingBench | GamePanel.TradeMarket | GamePanel.CurrencyExchange
        | GamePanel.VendorBuy | GamePanel.VendorSell | GamePanel.Cosmetics | GamePanel.GuildStash
        | GamePanel.TradeStash | GamePanel.MapReceptacle | GamePanel.DynamicCraftingBench
        | GamePanel.MercenaryEncounter;

    static string DescribePanels(GamePanel panels)
    {
        if (panels == GamePanel.None) return "None";
        var names = new List<string>();
        foreach (GamePanel flag in Enum.GetValues<GamePanel>())
        {
            if (flag == GamePanel.None) continue;
            if ((panels & flag) == flag) names.Add(flag.ToString());
        }
        return names.Count > 0 ? string.Join(" | ", names) : panels.ToString();
    }

    bool _titleOn;
    bool _titleShowText = true;
    bool _titleShowGif = true;
    bool _titleGifKeyBg = true;
    float _titleOpacity = 1f;
    string _titleGifBgInfo = "";
    string _titleText = "★ 破晓者 ★";
    float _titleR = 1f, _titleG = 0.83f, _titleB = 0.35f;
    float _titleSize = 26f;
    // Screen-pixel offsets in 1080p reference pixels, scaled by the overlay display height. The world Position
    // from GetLocalPlayer() is the feet/ground point; +Z is not a reliable "up" for the overlay, so the title
    // is anchored in screen space: feet projection minus OffsetYPx (negative Y is up on screen). The test
    // range is deliberately far wider than the final tuned range (Y -600..1200, X -800..800 at 1080p).
    float _titleOffsetXPx;
    float _titleOffsetYPx = 135f;
    string _titleGifPath = "";
    float _titleGifHeight = 64f;
    bool _titleGifNormalize = true;
    float _titleGifMaxWidth = 360f;
    bool _titleGifLegacyHeight;
    bool _titleGifDirty;
    TitleGif? _titleGif;
    long _titleGifAnimStartMs;
    long _titleLastLogMs;
    long _titleLastHiddenLogMs;
    bool _titleInTransition;
    long _titleTransitionAt;
    long _titleAreaEnteredAt;
    Action<string>? _titleOnAreaLeft;
    Action<AreaEventArgs>? _titleOnAreaEntered;
    // Diagnostics / extra gates (NPC dialogue window + loading state):
    string _titleLastStateKey = "";
    long _titleLastStateLogMs;
    long _titleLastDialogueScanMs;
    bool _titleNpcOpen;
    bool _titleNpcHasCtl;
    bool _titleNpcCtlVisible;
    string _titleNpcRect = "";
    bool _titleConnSeen;
    IntPtr _titleHudHandle;
    // Native loading-screen hooks (AreaLoadingState::Enter/Leave via ctx.Raw) and read-only NPCDialogueWindow probe.
    IDisposable? _titleLoadingEnterHook;
    IDisposable? _titleLoadingLeaveHook;
    volatile bool _titleAreaLoading;
    long _titleAreaLoadingAt;
    string _titleRawProbe = "-";
    bool _titleNpcRawVisible;
    Action<HudChangedEventArgs>? _titleOnHudChanged;
    IntPtr _titleHudEventPtr;
    IntPtr _titleNpcVtable;
    IDisposable? _titleSetVisibleHook;
    volatile bool _titleNpcHookSeen;
    volatile bool _titleNpcHookVisible;
    long _titleNpcHookPtr;
    long _titleNpcHookCalls;
    long _titleNpcHookHits;
    long _titleNpcHookTrueCalls;
    long _titleNpcHookFalseCalls;
    long _titleNpcHookLastArg;
    long _titleNpcHookLastFlags;
    long _titleHookLoggedHits;
    bool _titleFullscreenPage;
    string _titleFullscreenDesc = "-";
    long _titleLastPageScanMs;
    bool _titleModalOpen;
    string _titleModalDesc = "-";
    long _titleLastSurfaceLogMs;
    bool _titleGifListOpen;
    readonly List<(string Name, string Path, long Size)> _titleGifFiles = new();
    bool _titleHudCacheOpen, _titleHudCacheHasCtl, _titleHudCacheCtlVis;

    // ────────────────────────────── settings ──────────────────────────────

    void LoadTitleSettings(JsonElement root)
    {
        if (root.TryGetProperty("titleOverlay", out JsonElement on)
            && on.ValueKind is JsonValueKind.True or JsonValueKind.False)
            _titleOn = on.GetBoolean();
        if (root.TryGetProperty("titleText", out JsonElement txt) && txt.ValueKind == JsonValueKind.String)
            _titleText = (txt.GetString() ?? "").Trim();
        if (root.TryGetProperty("titleColor", out JsonElement col) && col.ValueKind == JsonValueKind.String
            && TryParseHexColor(col.GetString(), out float cr, out float cg, out float cb))
        {
            _titleR = cr;
            _titleG = cg;
            _titleB = cb;
        }
        if (root.TryGetProperty("titleSize", out JsonElement sz) && sz.ValueKind == JsonValueKind.Number
            && sz.TryGetDouble(out double sd))
            _titleSize = (float)Math.Clamp(sd, 14d, 72d);
        if (root.TryGetProperty("titleOffsetXPx", out JsonElement ox) && ox.ValueKind == JsonValueKind.Number
            && ox.TryGetDouble(out double oxd))
            _titleOffsetXPx = (float)Math.Clamp(oxd, -800d, 800d);
        // "titleOffsetYPx" is the pixel offset; the old 0–6 world-unit "titleOffsetY" from the first prototype
        // is intentionally ignored so existing test settings fall back to the new 135 px default.
        if (root.TryGetProperty("titleOffsetYPx", out JsonElement oy) && oy.ValueKind == JsonValueKind.Number
            && oy.TryGetDouble(out double od))
            _titleOffsetYPx = (float)Math.Clamp(od, -600d, 1200d);
        if (root.TryGetProperty("titleGifPath", out JsonElement gp) && gp.ValueKind == JsonValueKind.String)
            _titleGifPath = (gp.GetString() ?? "").Trim();
        if (root.TryGetProperty("titleGifHeight", out JsonElement gh) && gh.ValueKind == JsonValueKind.Number
            && gh.TryGetDouble(out double gd))
            _titleGifHeight = (float)Math.Clamp(gd, 16d, 400d);
        if (root.TryGetProperty("titleGifNormalize", out JsonElement gn) && gn.ValueKind is JsonValueKind.True or JsonValueKind.False)
            _titleGifNormalize = gn.GetBoolean();
        if (root.TryGetProperty("titleGifMaxWidth", out JsonElement mw) && mw.ValueKind == JsonValueKind.Number
            && mw.TryGetDouble(out double mwd))
            _titleGifMaxWidth = (float)Math.Clamp(mwd, 40d, 1200d);
        // Older settings stored the GIF height as the whole-canvas height; convert it once to visible-content
        // height when the first GIF loads so the existing tuning keeps its look under normalization.
        _titleGifLegacyHeight = !(root.TryGetProperty("titleGifNormalized", out JsonElement gnv) && gnv.ValueKind == JsonValueKind.True);
        if (root.TryGetProperty("titleOpacity", out JsonElement op) && op.ValueKind == JsonValueKind.Number
            && op.TryGetDouble(out double opd))
            _titleOpacity = (float)Math.Clamp(opd, 0.05d, 1d);
        if (root.TryGetProperty("titleShowText", out JsonElement st) && st.ValueKind is JsonValueKind.True or JsonValueKind.False)
            _titleShowText = st.GetBoolean();
        if (root.TryGetProperty("titleShowGif", out JsonElement sg) && sg.ValueKind is JsonValueKind.True or JsonValueKind.False)
            _titleShowGif = sg.GetBoolean();
        if (root.TryGetProperty("titleGifKeyBg", out JsonElement kb) && kb.ValueKind is JsonValueKind.True or JsonValueKind.False)
            _titleGifKeyBg = kb.GetBoolean();
        if (_titleText.Length == 0) _titleText = "★ 破晓者 ★";
        _titleGifDirty = _titleGifPath.Length > 0;
    }

    void AddTitleSettings(Dictionary<string, object?> map)
    {
        map["titleOverlay"] = _titleOn;
        map["titleText"] = _titleText;
        map["titleColor"] = DpsToHex(_titleR, _titleG, _titleB);
        map["titleSize"] = Math.Round(_titleSize, 1);
        map["titleOffsetXPx"] = Math.Round(_titleOffsetXPx, 0);
        map["titleOffsetYPx"] = Math.Round(_titleOffsetYPx, 0);
        map["titleGifPath"] = _titleGifPath;
        map["titleGifHeight"] = Math.Round(_titleGifHeight, 1);
        map["titleGifNormalize"] = _titleGifNormalize;
        map["titleGifMaxWidth"] = Math.Round(_titleGifMaxWidth, 1);
        map["titleGifNormalized"] = true;
        map["titleOpacity"] = Math.Round(_titleOpacity, 2);
        map["titleShowText"] = _titleShowText;
        map["titleShowGif"] = _titleShowGif;
        map["titleGifKeyBg"] = _titleGifKeyBg;
    }

    // ────────────────────────────── GIF ──────────────────────────────

    void DisposeTitleGifTextures(IClientContext ctx)
    {
        if (_titleGif is { } old)
        {
            try
            {
                IOverlayService? ov = ctx.Game.Overlay;
                if (ov is not null)
                    foreach (TitleGifFrame f in old.Frames)
                        if (f.Texture.IsValid) ov.DestroyTexture(f.Texture);
            }
            catch (Exception)
            {
                // the host tears textures down itself during shutdown / unload
            }
        }
        _titleGif = null;
        _titleGifDirty = false;
        _titleGifBgInfo = "";
    }

    void LoadTitleGif(IClientContext ctx)
    {
        DisposeTitleGifTextures(ctx);
        _titleGifAnimStartMs = Environment.TickCount64;
        string path = (_titleGifPath ?? "").Trim().Trim('"');
        if (path.Length == 0) return;
        if (!File.Exists(path))
        {
            // Saved path may be a bare file name / stale folder: also look in the mod's gif folder.
            try
            {
                string alt = Path.Combine(TitleGifDirectory(ctx), Path.GetFileName(path));
                if (File.Exists(alt)) path = alt;
            }
            catch (Exception) { }
        }
        var gif = new TitleGif { Path = path };
        _titleGif = gif;
        try
        {
            if (!File.Exists(path))
            {
                gif.Error = "文件不存在";
                return;
            }
            long size = new FileInfo(path).Length;
            if (size > 32L * 1024 * 1024)
            {
                gif.Error = "文件过大（上限 32 MB）";
                return;
            }
            GifDecoder.Result r = GifDecoder.Decode(File.ReadAllBytes(path));
            if (!r.Ok)
            {
                gif.Error = r.Error.Length > 0 ? r.Error : "解码失败";
                return;
            }
            gif.Width = r.Width;
            gif.Height = r.Height;
            gif.TotalMs = r.TotalMs;
            _titleGifBgInfo = _titleGifKeyBg ? TitleKeyGifBackground(r) : "";
            foreach (GifDecoder.Frame f in r.Frames)
                gif.Frames.Add(new TitleGifFrame { DelayMs = f.DelayMs, Rgba = f.Rgba });
            TitleMeasureGifContent(gif);
            if (_titleGifLegacyHeight)
            {
                float oldCanvasHeight = _titleGifHeight;
                if (_titleGifNormalize)
                {
                    // Old value was the full GIF canvas height; typical title banners occupy ~40% of their canvas
                    // (measured 0.34-0.68 across the sample GIFs). Convert once to a unified visible height so
                    // the look stays close while switching GIFs no longer changes the displayed size.
                    _titleGifHeight = (float)Math.Round(Math.Clamp(oldCanvasHeight * 0.4f, 48f, 160f), 1);
                    ctx.Logger.Info($"gm-bridge-panel title GIF height migrated: legacy canvas {oldCanvasHeight:0}px -> unified visible height {_titleGifHeight:0.#}px (loaded GIF {gif.Width}x{gif.Height}, content {gif.ContentW:0}x{gif.ContentH:0}, norm={_titleGifNormalize})");
                }
                _titleGifLegacyHeight = false;
                SavePanelSettings();
            }
            ctx.Logger.Info($"gm-bridge-panel title GIF loaded: {Path.GetFileName(path)} {gif.Width}x{gif.Height} {gif.Frames.Count} frames {gif.TotalMs}ms bgKey={(_titleGifKeyBg ? (_titleGifBgInfo.Length > 0 ? _titleGifBgInfo : "none") : "off")} content=({gif.ContentX0},{gif.ContentY0})-({gif.ContentX1},{gif.ContentY1}) vis={gif.ContentW:0}x{gif.ContentH:0} norm={_titleGifNormalize}");
        }
        catch (Exception ex)
        {
            gif.Error = ex.Message;
        }
        if (gif.Frames.Count == 0 && gif.Error.Length > 0)
        {
            try { ctx.Logger.Info($"gm-bridge-panel title GIF load failed: {Path.GetFileName(path)}: {gif.Error}"); }
            catch (Exception) { }
        }
    }

    /// <summary>Removes a solid baked-in GIF background (GIFs without a transparency channel often carry a flat
    /// canvas colour). The dominant border colour is sampled from frame 0; when it covers most of the border and
    /// all four corners agree, every frame is flood-filled from its border through pixels close to that colour
    /// (so interior artwork pixels that merely resemble the background are kept) and those pixels are keyed out
    /// with a soft alpha ramp for the anti-aliased glow edge. Returns "R,G,B" when keyed, "" otherwise.</summary>
    static string TitleKeyGifBackground(GifDecoder.Result r)
    {
        if (r.Frames.Count == 0) return "";
        int w = r.Width, h = r.Height;
        int total = w * h;
        if (w < 4 || h < 4 || total <= 0) return "";
        byte[] first = r.Frames[0].Rgba;
        if (first.Length < total * 4) return "";
        int transparent = 0;
        for (int i = 3; i < first.Length; i += 4)
            if (first[i] == 0) transparent++;
        if (transparent * 50 >= total) return ""; // already has transparency: leave it to the GIF palette

        var counts = new Dictionary<int, int>();
        int borderCount = 0;
        void Sample(int x, int y)
        {
            int i = (y * w + x) * 4;
            if (first[i + 3] < 250) return;
            int key = (first[i] << 16) | (first[i + 1] << 8) | first[i + 2];
            counts[key] = counts.TryGetValue(key, out int c) ? c + 1 : 1;
            borderCount++;
        }
        for (int x = 0; x < w; x++) { Sample(x, 0); Sample(x, h - 1); }
        for (int y = 1; y < h - 1; y++) { Sample(0, y); Sample(w - 1, y); }
        if (borderCount < 8) return "";
        int bestKey = 0, bestCount = 0;
        foreach (KeyValuePair<int, int> kv in counts)
            if (kv.Value > bestCount) { bestKey = kv.Key; bestCount = kv.Value; }
        if (bestCount * 100 < borderCount * 60) return "";
        int br = (bestKey >> 16) & 255, bg = (bestKey >> 8) & 255, bb = bestKey & 255;
        foreach ((int cx, int cy) in new[] { (0, 0), (w - 1, 0), (0, h - 1), (w - 1, h - 1) })
        {
            int i = (cy * w + cx) * 4;
            if (first[i + 3] < 250) return "";
            int d = Math.Max(Math.Abs(first[i] - br), Math.Max(Math.Abs(first[i + 1] - bg), Math.Abs(first[i + 2] - bb)));
            if (d > 24) return "";
        }

        const int Inner = 12;
        const int Outer = 26;
        var visited = new byte[total];
        var queue = new int[total];
        foreach (GifDecoder.Frame fr in r.Frames)
        {
            byte[] px = fr.Rgba;
            if (px.Length < total * 4) continue;
            Array.Clear(visited, 0, total);
            int head = 0, tail = 0;
            void Push(int x, int y)
            {
                int p = y * w + x;
                if (visited[p] != 0) return;
                int i = p * 4;
                if (px[i + 3] == 0) return;
                int d = Math.Max(Math.Abs(px[i] - br), Math.Max(Math.Abs(px[i + 1] - bg), Math.Abs(px[i + 2] - bb)));
                if (d > Outer) return;
                visited[p] = 1;
                queue[tail++] = p;
            }
            for (int x = 0; x < w; x++) { Push(x, 0); Push(x, h - 1); }
            for (int y = 1; y < h - 1; y++) { Push(0, y); Push(w - 1, y); }
            while (head < tail)
            {
                int p = queue[head++];
                int i = p * 4;
                int d = Math.Max(Math.Abs(px[i] - br), Math.Max(Math.Abs(px[i + 1] - bg), Math.Abs(px[i + 2] - bb)));
                if (d <= Inner)
                {
                    px[i] = px[i + 1] = px[i + 2] = px[i + 3] = 0;
                }
                else
                {
                    int na = (px[i + 3] * (d - Inner)) / (Outer - Inner);
                    px[i + 3] = (byte)Math.Clamp(na, 0, 255);
                }
                int x0 = p % w, y0 = p / w;
                if (x0 > 0) Push(x0 - 1, y0);
                if (x0 + 1 < w) Push(x0 + 1, y0);
                if (y0 > 0) Push(x0, y0 - 1);
                if (y0 + 1 < h) Push(x0, y0 + 1);
            }
        }
        return $"{br},{bg},{bb}";
    }

    /// <summary>Measures the visible artwork rectangle of the GIF (union over all frames, robust to sparse
    /// sparkle pixels: rows need at least ~2.5% width opaque pixels). GIF canvases often carry large transparent
    /// margins; normalizing against this rectangle keeps different GIFs at the same visible size on switch.</summary>
    static void TitleMeasureGifContent(TitleGif gif)
    {
        int w = gif.Width, h = gif.Height;
        gif.ContentX0 = 0;
        gif.ContentY0 = 0;
        gif.ContentX1 = Math.Max(1, w);
        gif.ContentY1 = Math.Max(1, h);
        if (w <= 0 || h <= 0 || gif.Frames.Count == 0) return;
        int minX = w, minY = h, maxX = -1, maxY = -1;
        int rowThreshold = Math.Max(3, w / 40);
        foreach (TitleGifFrame f in gif.Frames)
        {
            byte[] px = f.Rgba;
            if (px.Length < w * h * 4) continue;
            for (int y = 0; y < h; y++)
            {
                int row = y * w * 4;
                int cnt = 0;
                for (int x = 0; x < w; x++)
                {
                    if (px[row + x * 4 + 3] > 16)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        cnt++;
                    }
                }
                if (cnt >= rowThreshold)
                {
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }
        if (minY >= 0 && maxY >= minY && maxX >= minX)
        {
            const int Pad = 2; // keep glow / anti-aliased fringe just outside the robust bounds
            gif.ContentX0 = Math.Max(0, minX - Pad);
            gif.ContentY0 = Math.Max(0, minY - Pad);
            gif.ContentX1 = Math.Min(w, maxX + 1 + Pad);
            gif.ContentY1 = Math.Min(h, maxY + 1 + Pad);
            if (gif.ContentX1 <= gif.ContentX0) gif.ContentX1 = gif.ContentX0 + 1;
            if (gif.ContentY1 <= gif.ContentY0) gif.ContentY1 = gif.ContentY0 + 1;
        }
    }

    /// <summary>Display size of the GIF's visible artwork in normalized mode: the measured content rect is fit
    /// ("contain") into the constraint box (max width x visible height), preserving the content aspect ratio.
    /// With normalization disabled, the legacy whole-canvas scaling is returned.</summary>
    (float W, float H) TitleGifDisplaySize(TitleGif gif)
    {
        if (!_titleGifNormalize)
        {
            float texH = Math.Clamp(_titleGifHeight, 16f, 400f);
            return (texH * gif.Width / Math.Max(1, gif.Height), texH);
        }
        float cw = gif.ContentW, ch = gif.ContentH;
        float vh = Math.Clamp(_titleGifHeight, 16f, 400f);
        float vw = vh * cw / ch;
        float maxW = Math.Clamp(_titleGifMaxWidth, 40f, 1200f);
        if (vw > maxW)
        {
            vw = maxW;
            vh = vw * ch / cw;
        }
        return (vw, vh);
    }

    void EnsureTitleGifLoaded(IClientContext ctx)
    {
        if (!_titleGifDirty) return;
        LoadTitleGif(ctx);
    }

    // ────────────────────────────── area transition tracking ──────────────────────────────

    void DisposeTitleRawHooks()
    {
        try { _titleLoadingEnterHook?.Dispose(); } catch (Exception) { }
        try { _titleLoadingLeaveHook?.Dispose(); } catch (Exception) { }
        try { _titleSetVisibleHook?.Dispose(); } catch (Exception) { }
        _titleLoadingEnterHook = null;
        _titleLoadingLeaveHook = null;
        _titleSetVisibleHook = null;
        _titleAreaLoading = false;
        _titleNpcHookSeen = false;
        _titleNpcHookVisible = false;
    }

    void InstallTitleLoadingHook(IClientContext ctx, string symbol, bool entering)
    {
        try
        {
            IDisposable h = ctx.Raw.InstallHookChain(symbol, HookPhase.Pre, _ =>
            {
                // Game thread, pre-original: only flip a flag (no logging/allocation here).
                if (entering)
                {
                    _titleAreaLoadingAt = Environment.TickCount64;
                    _titleAreaLoading = true;
                }
                else
                {
                    _titleAreaLoading = false;
                }
            }, 0);
            if (entering) _titleLoadingEnterHook = h;
            else _titleLoadingLeaveHook = h;
            ctx.Logger.Info($"gm-bridge-panel title: native loading hook installed ({symbol})");
        }
        catch (Exception ex)
        {
            ctx.Logger.Info($"gm-bridge-panel title: native loading hook failed ({symbol}): {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>Hides the title through area changes: from AreaLeft until AreaEntered and the HUD is visible
    /// again (loading screen / fade), so it never floats on the "进入区域" loading screen.</summary>
    void InitTitleEvents(IClientContext ctx)
    {
        try
        {
            IGameLifecycle lc = ctx.Game.Lifecycle;
            _titleOnAreaLeft = areaId =>
            {
                _titleInTransition = true;
                _titleAreaEnteredAt = 0;
                _titleTransitionAt = Environment.TickCount64;
                try { ctx.Logger.Info($"gm-bridge-panel title: area left ({areaId}) -> hidden during transition"); }
                catch (Exception) { }
            };
            _titleOnAreaEntered = e =>
            {
                _titleInTransition = true;
                _titleAreaEnteredAt = Environment.TickCount64;
                _titleTransitionAt = _titleAreaEnteredAt;
                try { ctx.Logger.Info($"gm-bridge-panel title: area entered ({e.AreaId}) -> hidden until HUD visible"); }
                catch (Exception) { }
            };
            lc.AreaLeft += _titleOnAreaLeft;
            lc.AreaEntered += _titleOnAreaEntered;
        }
        catch (Exception ex)
        {
            ctx.Logger.Info("gm-bridge-panel title: lifecycle hook failed: " + ex.Message);
        }
        // Exact loading-screen window: AreaLoadingState::Enter/Leave are the client's loading state callbacks
        // (address symbols frame.area_loading_enter / frame.area_loading_leave via the address library).
        InstallTitleLoadingHook(ctx, "frame.area_loading_enter", entering: true);
        InstallTitleLoadingHook(ctx, "frame.area_loading_leave", entering: false);
        SeedStockTitleGifs(ctx);

        // Native HUD root pointer (InGameUI*) from the SDK's HudChanged event.
        try
        {
            IScreensService scr = ctx.Game.Screens;
            _titleOnHudChanged = e =>
            {
                IntPtr p = e.NewHud != IntPtr.Zero ? e.NewHud : e.OldHud;
                _titleHudEventPtr = p;
                try { ctx.Logger.Info($"gm-bridge-panel title: hud changed old=0x{e.OldHud.ToInt64():X} new=0x{e.NewHud.ToInt64():X}"); }
                catch (Exception) { }
            };
            scr.HudChanged += _titleOnHudChanged;
        }
        catch (Exception ex)
        {
            ctx.Logger.Info("gm-bridge-panel title: HudChanged subscribe failed: " + ex.Message);
        }

        // NPCDialogueWindow vtable + Control::SetVisible hook: exact visibility tracking of the dialogue window.
        try
        {
            if (ctx.Addresses.TryResolveAddress("ui.vtable_npc_dialogue", out IntPtr vt) && vt != IntPtr.Zero)
            {
                _titleNpcVtable = vt;
                ctx.Logger.Info($"gm-bridge-panel title: npc dialogue vtable=0x{vt.ToInt64():X}");
            }
            else
            {
                ctx.Logger.Info("gm-bridge-panel title: npc dialogue vtable unresolved");
            }
        }
        catch (Exception ex)
        {
            ctx.Logger.Info("gm-bridge-panel title: npc dialogue vtable resolve failed: " + ex.Message);
        }
        try
        {
            IRawMemory raw = ctx.Raw;
            IntPtr npcVt = _titleNpcVtable;
            _titleSetVisibleHook = raw.InstallHookChain("ui.set_visible", HookPhase.Pre, h =>
            {
                // Game thread, pre-original. Only flag transitions for controls whose vtable is NPCDialogueWindow.
                try
                {
                    _titleNpcHookCalls++;
                    if (npcVt == IntPtr.Zero) return;
                    IntPtr self = (IntPtr)h.Args[0];
                    if (self == IntPtr.Zero) return;
                    if (!raw.TryRead(self, out IntPtr selfVt) || selfVt != npcVt) return;
                    bool vis = ((byte)h.Args[1]) != 0;
                    _titleNpcHookSeen = true;
                    _titleNpcHookVisible = vis;
                    _titleNpcHookPtr = self.ToInt64();
                    _titleNpcHookHits++;
                    bool hvis = ((byte)h.Args[1]) != 0;
                    if (hvis) _titleNpcHookTrueCalls++;
                    else _titleNpcHookFalseCalls++;
                    _titleNpcHookLastArg = (byte)h.Args[1];
                    if (raw.TryRead(self + 0x1e8, out uint hflags)) _titleNpcHookLastFlags = hflags;
                }
                catch (Exception) { }
            }, 0);
            ctx.Logger.Info("gm-bridge-panel title: ui.set_visible hook installed");
        }
        catch (Exception ex)
        {
            ctx.Logger.Info("gm-bridge-panel title: ui.set_visible hook failed: " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    void DisposeTitleEvents(IClientContext ctx)
    {
        try
        {
            IGameLifecycle lc = ctx.Game.Lifecycle;
            if (_titleOnAreaLeft is not null) lc.AreaLeft -= _titleOnAreaLeft;
            if (_titleOnAreaEntered is not null) lc.AreaEntered -= _titleOnAreaEntered;
        }
        catch (Exception) { }
        try
        {
            if (_titleOnHudChanged is not null) ctx.Game.Screens.HudChanged -= _titleOnHudChanged;
        }
        catch (Exception) { }
        _titleOnAreaLeft = null;
        _titleOnAreaEntered = null;
        _titleOnHudChanged = null;
        DisposeTitleRawHooks();
    }

    static bool QueryPanel(IClientContext ctx, GamePanel panel, out bool open, out bool hasCtl, out bool ctlVisible, out string rectText, out IntPtr handle)
    {
        open = false;
        hasCtl = false;
        ctlVisible = false;
        rectText = "";
        handle = IntPtr.Zero;
        try
        {
            IScreensService? s = ctx.Game.Screens;
            if (s is null) return false;
            open = (s.ActivePanels & panel) != 0;
            IUiControl? c = s.GetPanelControl(panel);
            if (c is not null)
            {
                hasCtl = true;
                ctlVisible = c.Visible;
                IntPtr nh = c.NativeHandle;
                handle = nh;
                UiRect r = c.Rect;
                rectText = $"{r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}";
            }
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    static bool TitleHudVisible(IClientContext ctx)
    {
        try
        {
            IUiControl? hud = ctx.Game.Screens.GetPanelControl(GamePanel.Hud);
            return hud is null || hud.Visible;
        }
        catch (Exception)
        {
            return true;
        }
    }

    /// <summary>Detects a full-screen native page covering the world (Kingsmarch/town overview, atlas map, reward
    /// vault, temple planning...): these are pages rendered inside the client's page container, expanded to
    /// (almost) the whole screen, while ActivePanels stays Hud|Minimap and the HUD control stays visible. A
    /// shallow breadth-first walk looks for a visible "client_area"/"pages_container" control spanning at least
    /// 60% of the root width and 50% of its height; side panels (970 wide) and the world overlay are excluded.
    /// Budgeted; an inconclusive walk reports conclusive=false so the caller keeps the previous state. Never throws.</summary>
    static void TitlePageScan(IClientContext ctx, out bool found, out bool conclusive, out string desc)
    {
        found = false;
        conclusive = false;
        desc = "-";
        try
        {
            IUiControl? root = ctx.Game.Ui.GetRootControl();
            if (root is null) { conclusive = true; return; }
            UiRect rr;
            try { rr = root.Rect; } catch (Exception) { conclusive = true; return; }
            float needW = 1200f, needH = 700f;
            if (rr.Width > 10f && rr.Height > 10f)
            {
                needW = rr.Width * 0.6f;
                needH = rr.Height * 0.5f;
            }
            long t0 = Environment.TickCount64;
            int visited = 0;
            bool cut = false;
            string hit = "";
            var cur = new List<IUiControl>(64) { root };
            for (int depth = 0; depth <= 7 && cur.Count > 0 && !cut && hit.Length == 0; depth++)
            {
                var next = new List<IUiControl>(64);
                for (int i = 0; i < cur.Count; i++)
                {
                    IUiControl c = cur[i];
                    if (visited >= 600) { cut = true; break; }
                    if ((visited & 63) == 0 && Environment.TickCount64 - t0 > 6) { cut = true; break; }
                    visited++;
                    bool vis;
                    UiRect r;
                    string id, path;
                    try
                    {
                        vis = c.Visible;
                        r = c.Rect;
                        id = c.Id ?? "";
                        path = c.Path ?? "";
                    }
                    catch (Exception) { continue; }
                    if (vis && r.Width >= needW && r.Height >= needH
                        && (id == "client_area" || path == "client_area" || id == "pages_container" || path == "pages_container"))
                    {
                        hit = $"{c.ControlType}#{id}['{path}']@{r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}";
                        break;
                    }
                    if (depth == 7) continue;
                    IReadOnlyList<IUiControl>? kids;
                    try { kids = c.Children; }
                    catch (Exception) { continue; }
                    if (kids is null) continue;
                    int n = 0;
                    foreach (IUiControl k in kids)
                    {
                        if (k is null) continue;
                        next.Add(k);
                        if (++n >= 120) break;
                    }
                }
                cur = next;
            }
            found = hit.Length > 0;
            conclusive = found || !cut;
            desc = $"vis={visited};{(found ? hit : "none")}{(cut && !found ? ";cut" : "")}";
        }
        catch (Exception ex)
        {
            desc = "pageScanErr:" + ex.GetType().Name;
        }
    }

    /// <summary>Compact diagnostic of the visible native UI surface (named controls / large regions), logged
    /// every ~5s while the title is actually drawn, so a screen that still lets the title through can be
    /// identified from logs. Bounded; never throws.</summary>
    static string TitleSurfaceDiag(IClientContext ctx)
    {
        try
        {
            IUiControl? root = ctx.Game.Ui.GetRootControl();
            if (root is null) return "root=null";
            float rootArea = 1f;
            try { UiRect rr = root.Rect; rootArea = Math.Max(1f, rr.Width * rr.Height); } catch (Exception) { }
            long t0 = Environment.TickCount64;
            int visited = 0;
            var found = new List<string>(16);
            var cur = new List<IUiControl>(64) { root };
            for (int depth = 0; depth <= 5 && cur.Count > 0 && visited < 400; depth++)
            {
                var next = new List<IUiControl>(64);
                for (int i = 0; i < cur.Count; i++)
                {
                    if (visited >= 400 || ((visited & 31) == 0 && Environment.TickCount64 - t0 > 5)) break;
                    IUiControl c = cur[i];
                    visited++;
                    bool vis;
                    UiRect r;
                    string id, path, ct;
                    try
                    {
                        vis = c.Visible;
                        r = c.Rect;
                        id = c.Id ?? "";
                        path = c.Path ?? "";
                        ct = c.ControlType ?? "?";
                    }
                    catch (Exception) { continue; }
                    if (vis)
                    {
                        bool named = id.Length > 0 || path.Length > 0;
                        bool big = r.Width > 0f && r.Height > 0f && r.Width * r.Height >= rootArea * 0.08f;
                        if (named || big)
                        {
                            string d = $"{ct}#{id}['{path}']@{r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}";
                            if (!found.Contains(d))
                            {
                                found.Add(d);
                                if (found.Count >= 18) return "vis=" + visited + ";[" + string.Join(" ; ", found) + "]";
                            }
                        }
                    }
                    if (depth == 5) continue;
                    IReadOnlyList<IUiControl>? kids;
                    try { kids = c.Children; }
                    catch (Exception) { continue; }
                    if (kids is null) continue;
                    int n = 0;
                    foreach (IUiControl k in kids)
                    {
                        if (k is null) continue;
                        next.Add(k);
                        if (++n >= 100) break;
                    }
                }
                cur = next;
            }
            return "vis=" + visited + ";[" + string.Join(" ; ", found) + "]";
        }
        catch (Exception ex)
        {
            return "surfaceErr:" + ex.GetType().Name;
        }
    }

    /// <summary>Directory (beside the panel DLL) whose *.gif files are offered in the GIF title picker.</summary>
    string TitleGifDirectory(IClientContext ctx) => Path.Combine(ctx.ModDirectory, "gif");

    /// <summary>Logical name prefix of the stock GIF titles embedded into the panel DLL at build time
    /// (one EmbeddedResource per file in the source gif/ folder, named "<prefix><file name>").</summary>
    const string StockGifResourcePrefix = "gm-bridge-panel.gif.";

    /// <summary>Writes the bundled stock GIF titles into the mod's gif/ folder when missing, so the release
    /// DLL is self-contained for every install method (Waypoint dual-side zip and the manual bundle alike)
    /// and the gif picker lists them right away. Existing files are never overwritten.</summary>
    void SeedStockTitleGifs(IClientContext ctx)
    {
        try
        {
            string dir = TitleGifDirectory(ctx);
            Directory.CreateDirectory(dir);
            var asm = typeof(GmBridgePanelMod).Assembly;
            int wrote = 0;
            foreach (string res in asm.GetManifestResourceNames())
            {
                if (!res.StartsWith(StockGifResourcePrefix, StringComparison.Ordinal)) continue;
                string name = res.Substring(StockGifResourcePrefix.Length);
                if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
                string dest = Path.Combine(dir, name);
                if (File.Exists(dest)) continue;
                using Stream? stream = asm.GetManifestResourceStream(res);
                if (stream is null) continue;
                using (var fs = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    stream.CopyTo(fs);
                wrote++;
            }
            if (wrote > 0)
                ctx.Logger.Info($"gm-bridge-panel title GIF seed: extracted {wrote} stock GIF(s) to {dir}");
        }
        catch (Exception ex)
        {
            try { ctx.Logger.Info("gm-bridge-panel title GIF seed failed: " + ex.Message); } catch (Exception) { }
        }
    }

    void RefreshTitleGifList(IClientContext ctx)
    {
        _titleGifFiles.Clear();
        try
        {
            SeedStockTitleGifs(ctx);
            string dir = TitleGifDirectory(ctx);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            foreach (string f in Directory.GetFiles(dir, "*.gif", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var fi = new FileInfo(f);
                    _titleGifFiles.Add((fi.Name, fi.FullName, fi.Length));
                }
                catch (Exception) { }
            }
            _titleGifFiles.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            try { ctx.Logger.Info("gm-bridge-panel title GIF list failed: " + ex.Message); } catch (Exception) { }
        }
    }

    // ────────────────────────────── overlay draw ──────────────────────────────

    void DrawTitleOverlay(IOverlayDraw ui, IClientContext ctx)
    {
        if (!_titleOn || _unloading) return;
        string text = (_titleText ?? "").Trim();
        EnsureTitleGifLoaded(ctx);

        // Only show inside a live game area (town / hideout / overworld / map instance / atlas map) and hide
        // whenever a system panel covers the world (atlas or passive tree, inventory, stash, settings, vendor,
        // character sheet, map device, trade...). This keeps the title from floating over system UI screens.
        IScreensService? screens = ctx.Game.Screens;
        if (screens is null) return;
        bool inGame = true;
        PreGameScreen pre = PreGameScreen.Unknown;
        try { inGame = screens.IsInGame; pre = screens.CurrentPreGameScreen; } catch (Exception) { }
        if (!inGame) return;
        GamePanel panels = GamePanel.None;
        try { panels = screens.ActivePanels; } catch (Exception) { }
        bool connected = true;
        try { connected = ctx.Game.Lifecycle.IsConnected; } catch (Exception) { }
        if (connected) _titleConnSeen = true;
        // Only trust the disconnect signal after it has been observed true at least once (guards against an SDK
        // build whose IsConnected is permanently false, which would otherwise hide the title everywhere).
        bool connDown = _titleConnSeen && !connected;
        string areaId = "";
        try { areaId = ctx.Game.Lifecycle.CurrentAreaId ?? ""; } catch (Exception) { }

        long nowGate = Environment.TickCount64;
        if (nowGate - _titleLastDialogueScanMs > 200)
        {
            _titleLastDialogueScanMs = nowGate;
            QueryPanel(ctx, GamePanel.Hud, out _titleHudCacheOpen, out _titleHudCacheHasCtl, out _titleHudCacheCtlVis, out _, out _titleHudHandle);
            QueryPanel(ctx, GamePanel.NpcDialogue, out _titleNpcOpen, out _titleNpcHasCtl, out bool npcVis, out _titleNpcRect, out _);
            _titleNpcCtlVisible = _titleNpcHasCtl && npcVis;

            // Raw probe on the real InGameUI root (HudChanged NewHud): NPCDialogueWindow* at the address-library offset.
            bool rawVisible = false;
            try
            {
                IntPtr bp = _titleHudEventPtr;
                if (bp != IntPtr.Zero && ctx.Addresses.TryGetOffset("ui.ingame_ui.npc_dialogue", out uint npcOff))
                {
                    IntPtr win = ctx.Raw.Read<IntPtr>(bp + (nint)npcOff);
                    if (win == IntPtr.Zero) _titleRawProbe = "win=0";
                    else
                    {
                        IntPtr vt = IntPtr.Zero;
                        ctx.Raw.TryRead(win, out vt);
                        bool isNpcVt = _titleNpcVtable != IntPtr.Zero && vt == _titleNpcVtable;
                        uint fl = 0;
                        ctx.Raw.TryRead(win + 0x1e8, out fl);
                        bool wvis = false;
                        float ww = 0f, wh = 0f;
                        string kidInfo = "kids=?";
                        try
                        {
                            IUiControl? nc = ctx.Game.Ui.WrapControl(win);
                            if (nc is not null)
                            {
                                wvis = nc.Visible;
                                UiRect r = nc.Rect;
                                ww = r.Width;
                                wh = r.Height;
                                IReadOnlyList<IUiControl>? kids = nc.Children;
                                int kidCount = kids?.Count ?? 0;
                                int frameKids = 0;
                                string firstKid = "";
                                if (kids is not null)
                                {
                                    int scanned = 0;
                                    foreach (IUiControl kc in kids)
                                    {
                                        if (kc is null) continue;
                                        if (++scanned > 40) break;
                                        try
                                        {
                                            string kid = kc.Id ?? "";
                                            string kpath = kc.Path ?? "";
                                            if (kid == "main_frame" || kpath == "main_frame") frameKids++;
                                            if (firstKid.Length == 0)
                                            {
                                                UiRect kr = kc.Rect;
                                                firstKid = $"{kc.ControlType}#{kid}['{kpath}']@{kr.X:0},{kr.Y:0} {kr.Width:0}x{kr.Height:0} vis={kc.Visible}";
                                            }
                                        }
                                        catch (Exception) { }
                                    }
                                }
                                kidInfo = $"kids={kidCount};frameKids={frameKids}" + (firstKid.Length > 0 ? ";kid0=" + firstKid : "");
                            }
                        }
                        catch (Exception) { }
                        _titleRawProbe = $"win=0x{win.ToInt64():X};npVt={isNpcVt};vis={wvis};flags=0x{fl:X};{ww:0}x{wh:0};{kidInfo}";
                        rawVisible = isNpcVt && wvis && ww >= 400f && wh >= 150f;
                    }
                }
                else
                {
                    _titleRawProbe = bp == IntPtr.Zero ? "no-hud-evt" : "offset-missing";
                }
            }
            catch (Exception rex)
            {
                _titleRawProbe = "rawErr:" + rex.GetType().Name;
            }
            _titleNpcRawVisible = rawVisible;

            if (_titleNpcHookHits != _titleHookLoggedHits)
            {
                _titleHookLoggedHits = _titleNpcHookHits;
                try
                {
                    ctx.Logger.Info($"gm-bridge-panel title hookhit: hits={_titleNpcHookHits} true={_titleNpcHookTrueCalls} false={_titleNpcHookFalseCalls} lastArg={_titleNpcHookLastArg} lastFlags=0x{_titleNpcHookLastFlags:X} ptr=0x{_titleNpcHookPtr:X}");
                }
                catch (Exception) { }
            }

            // Active modal UI::Control* from the UIManager (root control +0x148 -> UIManager, +0x278 -> modal):
            // native screens opened through OpenScreen (KalguurTownMapWindow / atlas / temple planning / vault...)
            // are modal UI windows tracked here. Verified live: normal play keeps modal == 0.
            try
            {
                IntPtr rootH = IntPtr.Zero;
                try { IUiControl? rootCtl = ctx.Game.Ui.GetRootControl(); if (rootCtl is not null) rootH = rootCtl.NativeHandle; } catch (Exception) { }
                long rootBits = rootH.ToInt64();
                bool modalOpen = false;
                string mdesc = rootBits > 0 ? $"root=0x{rootBits:X}" : "root=0";
                if (rootBits > 0x10000 && rootBits < 0x7FFFFFFFFFFF)
                {
                    IntPtr mgr = ctx.Raw.Read<IntPtr>(rootH + 0x148);
                    long mgrBits = mgr.ToInt64();
                    mdesc += $";mgr=0x{mgrBits:X}";
                    if (mgrBits > 0x10000 && mgrBits < 0x7FFFFFFFFFFF)
                    {
                        IntPtr modal = ctx.Raw.Read<IntPtr>(mgr + 0x278);
                        long mBits = modal.ToInt64();
                        mdesc += $";modal=0x{mBits:X}";
                        if (mBits > 0x10000 && mBits < 0x7FFFFFFFFFFF)
                        {
                            IntPtr mvt = IntPtr.Zero;
                            ctx.Raw.TryRead(modal, out mvt);
                            bool sane = mvt.ToInt64() > 0x10000;
                            string cdesc = "";
                            try
                            {
                                IUiControl? mc = ctx.Game.Ui.WrapControl(modal);
                                if (mc is not null)
                                {
                                    UiRect mr = mc.Rect;
                                    cdesc = $" [{mc.ControlType}#{mc.Id}['{mc.Path}']@{mr.X:0},{mr.Y:0} {mr.Width:0}x{mr.Height:0} vis={mc.Visible}]";
                                }
                            }
                            catch (Exception wex) { cdesc = " [wrapErr:" + wex.GetType().Name + "]"; }
                            mdesc += $";vt=0x{mvt.ToInt64():X}{cdesc}";
                            modalOpen = sane;
                        }
                    }
                }
                _titleModalDesc = mdesc;
                _titleModalOpen = modalOpen;
            }
            catch (Exception mex)
            {
                _titleModalDesc = "modalErr:" + mex.GetType().Name;
                _titleModalOpen = false;
            }

            // Full-screen native page covering the world (Kingsmarch overview, atlas map, vault, temple planning):
            // a visible client_area / pages_container expanded to nearly the whole screen. Keep the previous state
            // when the walk was cut short so the title cannot flicker.
            if (nowGate - _titleLastPageScanMs > 500)
            {
                _titleLastPageScanMs = nowGate;
                TitlePageScan(ctx, out bool pageFound, out bool pageConclusive, out string pageDesc);
                _titleFullscreenDesc = pageDesc;
                if (pageFound) _titleFullscreenPage = true;
                else if (pageConclusive) _titleFullscreenPage = false;
            }
        }
        bool hudOpen = _titleHudCacheOpen;
        bool hudHasCtl = _titleHudCacheHasCtl;
        bool hudCtlVisible = _titleHudCacheCtlVis;
        IntPtr hudHandle = _titleHudHandle;
        bool hudVisible = !hudHasCtl || hudCtlVisible;
        if (_titleInTransition)
        {
            bool settled = hudVisible && _titleAreaEnteredAt > 0 && nowGate - _titleAreaEnteredAt > 400;
            bool timedOut = nowGate - _titleTransitionAt > 15000;
            if (settled || timedOut)
            {
                _titleInTransition = false;
                try { ctx.Logger.Info($"gm-bridge-panel title: transition ({(_titleAreaEnteredAt > 0 ? "area entered" : "area left")}) ended ({(settled ? "HUD visible" : "timeout")})"); }
                catch (Exception) { }
            }
        }

        long loadingAge = _titleAreaLoadingAt > 0 ? nowGate - _titleAreaLoadingAt : 0;
        bool areaLoading = _titleAreaLoading && loadingAge >= 0 && loadingAge < 30000;
        bool npcHookBlocked = _titleNpcHookSeen && _titleNpcHookVisible;

        string hiddenReason = (panels & TitleBlockingPanels) != 0 ? $"system panel open ({DescribePanels(panels)})"
            : (_titleNpcOpen || _titleNpcCtlVisible) ? "npc dialogue panel open"
            : npcHookBlocked ? $"npc dialogue (SetVisible hook ptr=0x{_titleNpcHookPtr:X})"
            : _titleNpcRawVisible ? $"npc dialogue window ({_titleRawProbe})"
            : _titleModalOpen ? $"modal window ({_titleModalDesc})"
            : _titleFullscreenPage ? $"full-screen page ({_titleFullscreenDesc})"
            : areaLoading ? "native loading screen (AreaLoadingState)"
            : connDown ? "not connected to instance (loading / transition)"
            : !hudVisible ? "hud hidden (full-screen screen / loading)"
            : _titleInTransition ? "area transition / loading screen"
            : "";

        WorldEntitySnapshot? player = null;
        try { player = ctx.Game.World.GetLocalPlayer(); }
        catch (Exception) { }

        string stateKey = $"pre={pre};conn={connected};panels={panels};hudCtl={(hudHasCtl ? (hudCtlVisible ? "vis" : "hidden") : "null")};npcOpen={_titleNpcOpen};npcCtlVis={_titleNpcCtlVisible};rawNpcVis={_titleNpcRawVisible};hookSeen={_titleNpcHookSeen};hookVis={_titleNpcHookVisible};modal={_titleModalOpen};fullPage={_titleFullscreenPage};trans={_titleInTransition};loading={_titleAreaLoading};area={areaId};player={(player is null ? "null" : player.IsAlive ? "alive" : "dead")};hidden={hiddenReason}";
        if (stateKey != _titleLastStateKey || nowGate - _titleLastStateLogMs > 30000)
        {
            _titleLastStateKey = stateKey;
            _titleLastStateLogMs = nowGate;
            try
            {
                ctx.Logger.Info("gm-bridge-panel title state: " + stateKey + ";raw=" + _titleRawProbe + ";page=" + _titleFullscreenDesc + ";modal=" + _titleModalDesc);
            }
            catch (Exception) { }
        }
        if (hiddenReason.Length > 0)
        {
            if (nowGate - _titleLastHiddenLogMs > 15000)
            {
                _titleLastHiddenLogMs = nowGate;
                try { ctx.Logger.Info($"gm-bridge-panel title hidden: {hiddenReason}; area={areaId}"); }
                catch (Exception) { }
            }
            return;
        }

        if (nowGate - _titleLastSurfaceLogMs > 5000)
        {
            _titleLastSurfaceLogMs = nowGate;
            try { ctx.Logger.Info("gm-bridge-panel title surface: " + TitleSurfaceDiag(ctx)); }
            catch (Exception) { }
        }

        if (player is not { IsAlive: true } p) return;
        WorldPosition3D pos = p.Position;
        if (!ctx.Game.Camera.TryWorldToScreen(pos.X, pos.Y, pos.Z, out float feetX, out float feetY)) return;
        float resScale = ui.State.DisplayHeight > 0 ? ui.State.DisplayHeight / 1080f : 1f;
        float sx = feetX + _titleOffsetXPx * resScale;
        float sy = feetY - _titleOffsetYPx * resScale;

        long now = Environment.TickCount64;
        if (now - _titleLastLogMs > 5000)
        {
            _titleLastLogMs = now;
            try
            {
                float pxPerWorld = 0f;
                if (ctx.Game.Camera.TryWorldToScreen(pos.X + 1f, pos.Y, pos.Z, out float ux, out float uy))
                    pxPerWorld = (float)Math.Sqrt((ux - feetX) * (ux - feetX) + (uy - feetY) * (uy - feetY));
                ctx.Logger.Info($"gm-bridge-panel title: feet=({feetX:0},{feetY:0}) draw=({sx:0},{sy:0}) offsetPx=({_titleOffsetXPx:0},{_titleOffsetYPx:0}) resScale={resScale:0.##} bounds=({p.BoundsX:0.00},{p.BoundsY:0.00},{p.BoundsZ:0.00}) pxPerWorld={pxPerWorld:0.0} pos=({pos.X:0.0},{pos.Y:0.0},{pos.Z:0.0}) display={ui.State.DisplayWidth}x{ui.State.DisplayHeight} scale={ui.Scale:0.##} panels={DescribePanels(panels)} hudVisible={hudVisible} conn={connected} area={areaId}");
            }
            catch (Exception) { }
        }

        float basePx = Math.Max(1f, 17f * FontScale);
        float rel = Math.Max(0.1f, _titleSize / basePx);
        bool showText = _titleShowText && text.Length > 0;
        float tw = 0f, th = 0f;
        if (showText)
        {
            OverlayVec2 ts = ui.CalcTextSize(text, 0f);
            tw = ts.X * rel;
            th = ts.Y * rel;
        }

        bool hasGif = false;
        OverlayTextureHandle tex = default;
        float gw = 0f, gh = 0f, gu0 = 0f, gv0 = 0f, gu1 = 1f, gv1 = 1f, gifBottomFrac = 1f;
        if (_titleShowGif && _titleGif is { } gif && gif.Frames.Count > 0)
        {
            if (!_titleGifNormalize)
                gifBottomFrac = Math.Clamp(gif.ContentY1 / (float)Math.Max(1, gif.Height), 0.05f, 1f);
            int idx = 0;
            if (gif.TotalMs > 0)
            {
                long elapsed = Math.Max(0L, now - _titleGifAnimStartMs) % gif.TotalMs;
                long acc = 0;
                for (int i = 0; i < gif.Frames.Count; i++)
                {
                    acc += Math.Max(20, gif.Frames[i].DelayMs);
                    if (elapsed < acc)
                    {
                        idx = i;
                        break;
                    }
                }
            }
            TitleGifFrame frame = gif.Frames[idx];
            if (!frame.Texture.IsValid && !frame.Failed)
            {
                try
                {
                    IOverlayService? ov = ctx.Game.Overlay;
                    if (ov is not null)
                    {
                        frame.Texture = ov.CreateOrUpdateTexture((uint)gif.Width, (uint)gif.Height, frame.Rgba, frame.Texture);
                        if (!frame.Texture.IsValid) frame.Failed = true;
                    }
                }
                catch (Exception ex)
                {
                    frame.Failed = true;
                    ctx.Logger.Info("gm-bridge-panel title GIF upload failed: " + ex.Message);
                }
            }
            if (frame.Texture.IsValid)
            {
                hasGif = true;
                tex = frame.Texture;
                (gw, gh) = TitleGifDisplaySize(gif);
                if (_titleGifNormalize)
                {
                    // Draw only the visible artwork rect (UV-cropped) so transparent canvas margins neither
                    // inflate the size nor shift the position between different GIF files.
                    gu0 = gif.ContentX0 / (float)gif.Width;
                    gv0 = gif.ContentY0 / (float)gif.Height;
                    gu1 = gif.ContentX1 / (float)gif.Width;
                    gv1 = gif.ContentY1 / (float)gif.Height;
                }
            }
        }

        if (!hasGif && !showText) return;
        byte alphaByte = (byte)Math.Clamp((int)Math.Round(_titleOpacity * 255f), 13, 255);
        try
        {
            ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
            try
            {
                float centerY = sy - th * 0.5f;
                if (hasGif)
                {
                    float gx = sx - gw * 0.5f;
                    // Combined mode tucks the visible artwork bottom 2px above the text; GIF-only centers the
                    // visible artwork on the anchor. UV crop draws the content rect only.
                    float gy = showText
                        ? centerY + 2f - gh * gifBottomFrac
                        : sy - gh * 0.5f;
                    ui.DrawImage(tex, gx, gy, gx + gw, gy + gh, DpsRgba(1f, 1f, 1f, alphaByte), gu0, gv0, gu1, gv1);
                }
                if (showText)
                {
                    float x = sx - tw * 0.5f;
                    float y = centerY;
                    byte shadowAlpha = (byte)Math.Clamp((int)Math.Round(220f * _titleOpacity), 8, 220);
                    uint shadow = DpsRgba(0f, 0f, 0f, shadowAlpha);
                    float o = Math.Max(1f, 1.5f * ui.Scale);
                    ui.DrawText(x - o, y, shadow, text, rel);
                    ui.DrawText(x + o, y, shadow, text, rel);
                    ui.DrawText(x, y - o, shadow, text, rel);
                    ui.DrawText(x, y + o, shadow, text, rel);
                    ui.DrawText(x, y, DpsRgba(_titleR, _titleG, _titleB, alphaByte), text, rel);
                }
            }
            finally
            {
                ui.EndScreenDraw();
            }
        }
        catch (Exception ex)
        {
            ctx.Logger.Info("gm-bridge-panel title draw failed: " + ex.Message);
        }
    }

    // ────────────────────────────── page UI ──────────────────────────────

    void DrawTitlePage(IOverlayDraw ui, IClientContext ctx)
    {
        float scale = LayoutScale(ui);
        ui.SeparatorText("称号（实验性 · LECE Overlay）");
        ui.TextWrapped("用 LECE 客户端 Overlay 把称号绘制在角色头顶：支持自定义文字、预设更换、文字颜色/字号、屏幕像素偏移，以及 GIF 动画横幅。仅本机画面可见，不改游戏原生名牌、聊天名或存档。仅在城镇/藏身处/地图等可活动区域显示；打开背包、仓库、天赋/异界天赋树、设置、角色面板、地图装置等系统面板，或 HUD 被全屏界面（异界地图、宝库、神庙规划、区域加载）隐藏时自动隐藏。");
        ui.Spacing();

        bool on = _titleOn;
        if (ui.Checkbox("显示称号（跟随角色头顶）##title_on", ref on))
        {
            _titleOn = on;
            _titleLastLogMs = 0;
            SavePanelSettings();
            if (_titleOn) Notify("称号已开启：隐藏面板（F8）后观察角色头顶", OverlayColors.Ok);
        }
        ui.SameLine(0f, 10f);
        WorldEntitySnapshot? player = null;
        try { player = ctx.Game.World.GetLocalPlayer(); }
        catch (Exception) { }
        if (player is { } p)
        {
            ui.TextDisabled($"角色实体 {p.EntityId} · 位置 ({p.Position.X:0.0}, {p.Position.Y:0.0}, {p.Position.Z:0.0}) · 包围盒 ({p.BoundsX:0.00}, {p.BoundsY:0.00}, {p.BoundsZ:0.00})");
            if (ctx.Game.Camera.TryWorldToScreen(p.Position.X, p.Position.Y, p.Position.Z, out float fx, out float fy))
            {
                float rs = ui.State.DisplayHeight > 0 ? ui.State.DisplayHeight / 1080f : 1f;
                ui.SameLine(0f, 8f);
                ui.TextDisabled($"脚底投影 ({fx:0},{fy:0}) → 称号中心 ({fx + _titleOffsetXPx * rs:0},{fy - _titleOffsetYPx * rs:0})");
            }
        }
        else
        {
            ui.TextDisabled("当前不在区域中（进入游戏/藏身处后生效）");
        }
        try
        {
            IScreensService? scr = ctx.Game.Screens;
            if (scr is not null)
            {
                GamePanel ap = scr.ActivePanels;
                bool blocked = (ap & TitleBlockingPanels) != 0;
                bool conn = true;
                try { conn = ctx.Game.Lifecycle.IsConnected; } catch (Exception) { }
                bool connDown = _titleConnSeen && !conn;
                string why = blocked ? "系统面板"
                    : _titleModalOpen || _titleFullscreenPage ? "全屏界面"
                    : _titleAreaLoading ? "加载界面"
                    : connDown ? "未连接（加载/切换区域）"
                    : _titleInTransition ? "区域切换中"
                    : "";
                ui.SameLine(0f, 8f);
                ui.TextColored(why.Length > 0 ? OverlayColors.Warn : OverlayColors.Muted,
                    why.Length > 0 ? $"称号已隐藏（{why}）" : "称号可显示");
            }
        }
        catch (Exception) { }

        ui.Spacing();
        bool showTextCb = _titleShowText;
        if (ui.Checkbox("显示文字称号##title_show_text", ref showTextCb))
        {
            _titleShowText = showTextCb;
            SavePanelSettings();
        }
        ui.SameLine(0f, 10f);
        bool showGifCb = _titleShowGif;
        if (ui.Checkbox("显示 GIF 称号##title_show_gif", ref showGifCb))
        {
            _titleShowGif = showGifCb;
            SavePanelSettings();
        }
        ui.SameLine(0f, 10f);
        ui.TextDisabled("可单独显示文字或 GIF；两项都关则不画任何称号");

        ui.Spacing();
        ui.SeparatorText("更换称号（预设）");
        ui.Spacing();
        for (int i = 0; i < TitlePresets.Length; i++)
        {
            TitlePreset preset = TitlePresets[i];
            if (i > 0) ui.SameLine(0f, 6f);
            if (ui.Button($"{preset.Name}##title_preset_{i}", 0f, 0f))
            {
                _titleText = preset.Text;
                if (TryParseHexColor(preset.Hex, out float pr, out float pg, out float pb))
                {
                    _titleR = pr;
                    _titleG = pg;
                    _titleB = pb;
                }
                SavePanelSettings();
                Notify("已更换称号：" + preset.Name, OverlayColors.Ok);
            }
        }

        ui.Spacing();
        ui.SeparatorText("自定义称号");
        ui.Spacing();
        ui.Text("称号文字");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(320f * scale);
        OverlayInputTextResult tr = ui.InputText("##title_text", ref _titleText,
            hint: "输入称号文字（中文可复制后点右键粘贴按钮）", maxLength: 40);
        if (tr.Changed) SavePanelSettings();
        ui.SameLine(0f, 6f);
        if (PasteQueryButton(ui, ctx, "title_text_paste", ref _titleText, 40)) SavePanelSettings();
        ui.SameLine(0f, 8f);
        ui.TextDisabled("最多 40 字");

        ui.Text("文字颜色");
        ui.SameLine(0f, 8f);
        float r = _titleR, g = _titleG, b = _titleB;
        ui.SetNextItemWidth(160f * scale);
        bool colorChanged = ui.ColorEdit3("##title_color", ref r, ref g, ref b, OverlayColorEditFlags.NoAlpha);
        if (colorChanged)
        {
            _titleR = r;
            _titleG = g;
            _titleB = b;
        }
        if (colorChanged && !ui.IsItemActive()) SavePanelSettings();

        ui.Text("文字大小");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(200f * scale);
        float size = _titleSize;
        bool sizeChanged = ui.SliderFloat("##title_size", ref size, 14f, 56f, "%.0f px");
        if (sizeChanged) _titleSize = size;
        if (sizeChanged && !ui.IsItemActive()) SavePanelSettings();
        ui.SameLine(0f, 8f);
        ui.TextDisabled("字号相对角色头顶投影点");

        ui.Text("称号透明度");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(200f * scale);
        float opPct = _titleOpacity * 100f;
        bool opChanged = ui.SliderFloat("##title_opacity", ref opPct, 5f, 100f, "%.0f%%");
        if (opChanged) _titleOpacity = Math.Clamp(opPct / 100f, 0.05f, 1f);
        if (opChanged && !ui.IsItemActive()) SavePanelSettings();
        ui.SameLine(0f, 8f);
        ui.TextDisabled("文字与 GIF 称号统一调节");

        ui.Spacing();
        ui.SeparatorText("位置偏移（屏幕像素，1080p 基准；正值 = 向右 / 向上）");
        ui.Spacing();
        ui.Text("竖直偏移 Y");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(260f * scale);
        float offY = _titleOffsetYPx;
        bool offChanged = ui.SliderFloat("##title_offset_y", ref offY, -600f, 1200f, "%.0f px");
        if (offChanged) _titleOffsetYPx = offY;
        ui.SameLine(0f, 6f);
        ui.SetNextItemWidth(90f * scale);
        if (ui.InputFloat("##title_offset_y_num", ref offY, 1f, 10f, "%.0f", OverlayInputTextFlags.None))
        {
            _titleOffsetYPx = Math.Clamp(offY, -600f, 1200f);
            offChanged = true;
        }
        if (offChanged && !ui.IsItemActive()) SavePanelSettings();
        ui.SameLine(0f, 8f);
        ui.TextDisabled("负值向下；默认 135 ≈ 人物血量条上方");

        ui.Text("水平偏移 X");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(260f * scale);
        float offX = _titleOffsetXPx;
        bool offXChanged = ui.SliderFloat("##title_offset_x", ref offX, -800f, 800f, "%.0f px");
        if (offXChanged) _titleOffsetXPx = offX;
        ui.SameLine(0f, 6f);
        ui.SetNextItemWidth(90f * scale);
        if (ui.InputFloat("##title_offset_x_num", ref offX, 1f, 10f, "%.0f", OverlayInputTextFlags.None))
        {
            _titleOffsetXPx = Math.Clamp(offX, -800f, 800f);
            offXChanged = true;
        }
        if (offXChanged && !ui.IsItemActive()) SavePanelSettings();
        ui.SameLine(0f, 8f);
        if (ui.SmallButton("重置位置偏移##title_offset_reset"))
        {
            _titleOffsetXPx = 0f;
            _titleOffsetYPx = 135f;
            SavePanelSettings();
            Notify("称号位置已重置（脚底投影上方 135 px）", OverlayColors.Ok);
        }

        ui.Spacing();
        ui.SeparatorText("GIF 称号（动画横幅）");
        ui.Spacing();
        ui.TextDisabled($"把 .gif 文件放进模组目录的 gif 文件夹，点「读取 GIF 列表」后从列表里选择（已内置 5 张 GIF，首次启动自动放入）：{TitleGifDirectory(ctx)}");
        if (ui.Button("读取 GIF 列表##title_gif_list_open", 0f, 0f))
        {
            RefreshTitleGifList(ctx);
            _titleGifListOpen = true;
        }
        ui.SameLine(0f, 6f);
        if (ui.Button("清除 GIF##title_gif_clear", 0f, 0f))
        {
            _titleGifPath = "";
            _titleGifListOpen = false;
            DisposeTitleGifTextures(ctx);
            SavePanelSettings();
            Notify("已清除 GIF 称号", OverlayColors.Muted);
        }
        if (_titleGifListOpen)
        {
            ui.SameLine(0f, 6f);
            if (ui.SmallButton("刷新列表##title_gif_list_refresh")) RefreshTitleGifList(ctx);
            ui.SameLine(0f, 6f);
            if (ui.SmallButton("收起##title_gif_list_close")) _titleGifListOpen = false;
            ui.BeginChild("##title_gif_list", 520f * scale, 130f * scale, OverlayChildFlags.Borders, OverlayWindowFlags.None);
            if (_titleGifFiles.Count == 0)
            {
                ui.TextDisabled("gif 文件夹里还没有 .gif 文件。把文件放进去后点「刷新列表」。");
            }
            else
            {
                for (int i = 0; i < _titleGifFiles.Count; i++)
                {
                    (string gname, string gpath, long gbytes) = _titleGifFiles[i];
                    bool current = string.Equals(_titleGifPath, gpath, StringComparison.OrdinalIgnoreCase);
                    if (ui.Selectable($"{gname}  ({gbytes / 1024.0:0.#} KB){(current ? "  ● 当前" : "")}##title_gif_item_{i}", current, OverlaySelectableFlags.None, 0f, 0f))
                    {
                        _titleGifPath = gpath;
                        LoadTitleGif(ctx);
                        SavePanelSettings();
                        _titleGifListOpen = false;
                        Notify("已选择 GIF 称号：" + gname, OverlayColors.Ok);
                    }
                }
            }
            ui.EndChild();
        }

        bool keyBgCb = _titleGifKeyBg;
        if (ui.Checkbox("去除 GIF 自带底色（自动识别纯色边缘背景）##title_gif_keybg", ref keyBgCb))
        {
            _titleGifKeyBg = keyBgCb;
            SavePanelSettings();
            if (_titleGifPath.Length > 0) LoadTitleGif(ctx);
        }
        if (_titleGif is { Frames.Count: > 0 } && _titleGifKeyBg)
        {
            if (_titleGifBgInfo.Length > 0)
                ui.TextDisabled($"已自动去除 GIF 底色：RGB({_titleGifBgInfo})（边缘背景键透明 + 柔化过渡）");
            else
                ui.TextDisabled("未检测到纯色边缘底色（GIF 可能已自带透明或背景不规则），保持原样显示");
        }

        bool normCb = _titleGifNormalize;
        if (ui.Checkbox("统一按可见内容约束大小（忽略透明留白，切换 GIF 高度一致）##title_gif_normalize", ref normCb))
        {
            _titleGifNormalize = normCb;
            SavePanelSettings();
        }
        if (_titleGifNormalize)
            ui.TextDisabled("所有 GIF 先裁出可见画面，再等比缩放放入「可见高度 × 最大宽度」约束框并居中；画布四周透明留白不计入大小");

        ui.Text(_titleGifNormalize ? "GIF 可见高度" : "GIF 显示高度");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(240f * scale);
        float gh = _titleGifHeight;
        bool ghChanged = ui.SliderFloat("##title_gif_height", ref gh, 16f, 400f, "%.0f px");
        if (ghChanged) _titleGifHeight = Math.Clamp(gh, 16f, 400f);
        ui.SameLine(0f, 6f);
        ui.SetNextItemWidth(84f * scale);
        if (ui.InputFloat("##title_gif_height_num", ref gh, 1f, 10f, "%.0f", OverlayInputTextFlags.None))
        {
            _titleGifHeight = Math.Clamp(gh, 16f, 400f);
            ghChanged = true;
        }
        ui.SameLine(0f, 6f);
        if (ui.SmallButton("-##title_gif_height_minus"))
        {
            _titleGifHeight = Math.Clamp(_titleGifHeight - 4f, 16f, 400f);
            ghChanged = true;
        }
        ui.SameLine(0f, 4f);
        if (ui.SmallButton("+##title_gif_height_plus"))
        {
            _titleGifHeight = Math.Clamp(_titleGifHeight + 4f, 16f, 400f);
            ghChanged = true;
        }
        ui.SameLine(0f, 8f);
        ui.TextDisabled(_titleGifNormalize ? "GIF 可见画面高度（不影响文字字号）" : "GIF 独立高度（不影响文字字号）");
        if (ghChanged && !ui.IsItemActive()) SavePanelSettings();

        if (_titleGifNormalize)
        {
            bool mwChanged = false;
            ui.Text("GIF 最大宽度");
            ui.SameLine(0f, 8f);
            ui.SetNextItemWidth(240f * scale);
            float mw = _titleGifMaxWidth;
            mwChanged = ui.SliderFloat("##title_gif_max_width", ref mw, 40f, 1200f, "%.0f px");
            if (mwChanged) _titleGifMaxWidth = Math.Clamp(mw, 40f, 1200f);
            ui.SameLine(0f, 6f);
            ui.SetNextItemWidth(84f * scale);
            if (ui.InputFloat("##title_gif_max_width_num", ref mw, 4f, 20f, "%.0f", OverlayInputTextFlags.None))
            {
                _titleGifMaxWidth = Math.Clamp(mw, 40f, 1200f);
                mwChanged = true;
            }
            ui.SameLine(0f, 8f);
            ui.TextDisabled("宽横幅超过此宽度时等比缩小（与可见高度取更严格者）");
            if (mwChanged && !ui.IsItemActive()) SavePanelSettings();
        }

        EnsureTitleGifLoaded(ctx);
        if (_titleGif is { } gif)
        {
            if (gif.Frames.Count > 0)
            {
                (float dispW, float dispH) = TitleGifDisplaySize(gif);
                ui.TextColored(OverlayColors.Ok, $"当前 GIF 称号：{Path.GetFileName(gif.Path)}（画布 {gif.Width}×{gif.Height}，可见内容 {gif.ContentW:0}×{gif.ContentH:0}，{gif.Frames.Count} 帧，{gif.TotalMs} ms，循环播放）");
                if (_titleGifNormalize)
                    ui.TextDisabled($"实际显示尺寸：{dispW:0}×{dispH:0} px（约束框：可见高度 {_titleGifHeight:0} × 最大宽度 {_titleGifMaxWidth:0}，等比缩放居中）");
            }
            else if (gif.Error.Length > 0)
                ui.TextColored(OverlayColors.Bad, "GIF 加载失败：" + gif.Error);
        }
        else
        {
            ui.TextDisabled("当前未选择 GIF 称号（也可只显示文字称号）。支持 GIF87a/89a：透明、多帧、隔行，上限 1024×1024 / 240 帧 / 32 MB。");
        }
    }
}
