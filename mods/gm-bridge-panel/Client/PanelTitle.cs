using System.Text;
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

    sealed record TitleTemplate(string Key, string Label, string FileName, float InnerX0, float InnerY0, float InnerX1, float InnerY1);

    // Template-style title backgrounds (animated GIF frames) with an editable text box inside the frame's
    // dark centre panel. Inner fractions are measured on the 960x411 source (safe area inside the artwork).
    static readonly TitleTemplate[] TitleTemplates =
    [
        new("crimson", "赤红魔纹 Crimson", "template-crimson.gif", 0.250f, 0.360f, 0.750f, 0.700f),
        new("abyss", "深渊触手 Abyss", "template-abyss.gif", 0.250f, 0.360f, 0.750f, 0.700f),
    ];

    sealed record TitleFontOption(string Key, string Label, string[] Paths);

    // Art/display fonts enumerated for template titles. Only options whose font file exists on this Windows
    // install are offered in the picker; common CJK art fonts (Office / founder packs) are picked up when present.
    static readonly TitleFontOption[] TitleFontOptions =
    [
        new("kai", "楷体 KaiTi", ["C:\\Windows\\Fonts\\simkai.ttf"]),
        new("xingkai", "行楷 XingKai", ["C:\\Windows\\Fonts\\STXINGKA.TTF"]),
        new("lishu", "隶书 LiShu", ["C:\\Windows\\Fonts\\SIMLI.TTF", "C:\\Windows\\Fonts\\STLITI.TTF"]),
        new("xinwei", "新魏 XinWei", ["C:\\Windows\\Fonts\\STXINWEI.TTF"]),
        new("shuti", "舒体 ShuTi", ["C:\\Windows\\Fonts\\FZSTK.TTF"]),
        new("hupo", "琥珀 HuPo", ["C:\\Windows\\Fonts\\STHUPO.TTF"]),
        new("youyuan", "幼圆 YouYuan", ["C:\\Windows\\Fonts\\SIMYOU.TTF"]),
        new("fangsong", "仿宋 FangSong", ["C:\\Windows\\Fonts\\simfang.ttf"]),
        new("hei", "黑体 HeiTi", ["C:\\Windows\\Fonts\\simhei.ttf"]),
        new("deng", "等线 DengXian", ["C:\\Windows\\Fonts\\Deng.ttf"]),
        new("song", "宋体 SongTi", ["C:\\Windows\\Fonts\\simsun.ttc", "C:\\Windows\\Fonts\\NotoSerifSC-VF.ttf"]),
        new("yahei", "雅黑 YaHei", ["C:\\Windows\\Fonts\\msyh.ttc"]),
    ];

    sealed class TitleGif
    {
        public string Path = "";
        public string Format = "GIF";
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

    /// <summary>Result of a background title-image build (decode + optional black-canvas key + content
    /// measure); applied to a <see cref="TitleGif"/> on the game thread.</summary>
    sealed class TitleGifBuild
    {
        public bool Ok;
        public string Error = "";
        public string Format = "GIF";
        public int Width, Height;
        public int TotalMs;
        public string BgKey = "";
        public int ContentX0, ContentY0, ContentX1, ContentY1;
        public List<GifDecoder.Frame> Frames = [];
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
    bool _titleShowTemplate;
    // Master switch for the template-style title section (test feature): off by default; while off the
    // template is neither displayed nor editable and the "显示模板称号" checkbox is hidden.
    bool _titleTplEnable;
    string _titleTplKey = "crimson";
    string _titleTplText = "流放之路";
    string _titleTplFont = "kai";
    float _titleTplFontPx = 30f;
    float _titleTplOffsetXPx;
    float _titleTplOffsetYPx;
    float _titleTplR = 1f, _titleTplG = 0.88f, _titleTplB = 0.62f;
    int _titleTplStyle = 2;
    string _titleTplGifLoadedKey = "";
    bool _titleTplGifDirty;
    TitleGif? _titleTplGif;
    long _titleTplAnimStartMs;
    string _titleTplFontLoadedPath = "";
    OverlayFontHandle _titleTplFontHandle;
    int _titleTplFontAttempts;
    bool _titleGifKeyBg = true;
    float _titleOpacity = 1f;
    string _titleGifBgInfo = "";
    string _titleText = "★ 破晓者 ★";
    float _titleR = 1f, _titleG = 0.83f, _titleB = 0.35f;
    float _titleSize = 26f;
    // Position policy. World Z points down (protocol 08: z negative = up), so "H above the feet" is pos.Z - H.
    // AnchorBar (default): the title is glued above the character's overhead life bar by projecting the model's
    // head top (2 * Render bounding-box Z extent from GetEntityExtra) through the live camera every frame. The
    // mini life bar is a fixed-size screen widget (~19 px tall at 1080p) centred on that world point, so its
    // top edge is ~10 px above headY; Title's bottom edge is placed there, so this keeps the title just
    // above it under the stock mouse-wheel zoom AND under client zoom mods (Zoom / ZoomOverride / SetOverrides),
    // because only the live projection matrix is trusted, never a stock-zoom distance formula. OffsetYPx is then
    // a small pixel nudge above the bar (0 = touching its top edge, positive = higher); OffsetXPx is horizontal.
    // AnchorBar off = legacy fixed screen offset from the feet projection (centred at the offset point).
    // 文字与图片（GIF/PNG/JPG 及模板背景）各自独立的像素偏移（1080p 基准）：X 正值向右，Y 正值向上。
    // 旧版共用偏移 titleOffsetXPx/YPx 在加载时迁移为两者的初值；标准位置由贴合血量条的实时投影决定。
    float _titleTextOffsetXPx;
    float _titleTextOffsetYPx;
    float _titleImageOffsetXPx;
    float _titleImageOffsetYPx;
    bool _titleAnchorBar = true;
    bool _titleSettingsDirty;
    // Live camera readout (CameraState: wheel zoom writes ZoomTarget, smoothed into Zoom; zoom mods also set
    // ZoomOverride / overrides). Read every 200 ms for anchoring diagnostics and the zoom change log.
    long _titleLastCamMs;
    float _titleCamZoom, _titleCamZoomTarget, _titleCamZoomOverride;
    float _titleCamPosX, _titleCamPosY, _titleCamPosZ, _titleCamTgtX, _titleCamTgtY, _titleCamTgtZ;
    bool _titleCamValid;
    float _titleUpPx1080, _titleCamDist, _titleHeadWorldH;
    float _titleExtraBoundsX, _titleExtraBoundsY, _titleExtraBoundsZ;
    long _titleLastExtraMs;
    float _titleLastLoggedZoomTarget = -1f;
    float _titleLastLoggedZoom = -1f;
    float _titleLastLoggedZoomOverride = -999f;
    // Head-top fallback if GetEntityExtra bounds are unavailable (live player Render bounds measured 95.73
    // half-height = 191.5 world units tall). The overhead mini life bar is a fixed-pixel widget (~19 px tall
    // at 1080p) whose CENTRE sits on the projected head-top point (verified live: bar rows 386-401 around
    // headY 396), so its top edge is headY - half height (~10 px). Title's bottom edge goes there.
    const float TitleFallbackHeadWorldHeight = 191.5f;
    // 1080p reference pixels above the head-top projection for the title's bottom edge. Measured: the mini
    // life bar is ~19 px tall and its centre sits on headY (top edge = headY - 10); tuning on the live client
    // asked for 13 px more above the bar top, so the standard (vertical nudge 0) is headY - 23 px = 13 px
    // clear of the bar's top edge. OffsetYPx is a nudge relative to this standard (positive = higher).
    const float TitleLifeBarHalfPx = 10f;
    const float TitleStandardLiftPx = TitleLifeBarHalfPx + 13f;
    // Persisted so the earlier 19:40 build's manual +13 nudge can be folded into the new standard once.
    const float TitleStandardLiftVersionPx = TitleStandardLiftPx;
    string _titleGifPath = "";
    float _titleGifHeight = 64f;
    bool _titleGifNormalize = true;
    float _titleGifMaxWidth = 360f;
    bool _titleGifLegacyHeight;
    bool _titleGifDirty;
    readonly object _titleGifLoadLock = new();
    TitleGifBuild? _titleGifLoadResult;
    int _titleGifLoadSeq, _titleGifLoadDoneSeq;
    string _titleGifLoadPath = "";
    readonly object _titleTplLoadLock = new();
    TitleGifBuild? _titleTplLoadResult;
    int _titleTplLoadSeq, _titleTplLoadDoneSeq;
    string _titleTplLoadPath = "";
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
    bool _titleNpcRawTalkVisible;
    string _titleNpcRawTalkDesc = "";
    // Fast NPC chat detection: NPC dialogue option rows are visible Frame#main_frame controls (present in
    // in-dialogue UI snapshots, absent in normal HUD snapshots). Same fast probe idea as the shop/atlas page
    // probe: latch after consecutive hits, clear after consecutive misses (~0.2 s each way).
    bool _titleNpcChatOpen;
    string _titleNpcChatDesc = "";
    long _titleLastNpcScanMs;
    int _titleNpcChatStreak, _titleNpcChatMissStreak;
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
    string _titlePageLastLog = "";
    // Anonymous full-screen page host detection (the in-game shop, atlas map and other pages use large
    // anonymous controls that only become visible while open, e.g. Control@(40,80) 2764x1361, and never
    // register in ActivePanels). Baseline = handles of big anonymous controls visible during clean
    // gameplay; a new one that persists across two scans is treated as a full-screen page.
    readonly HashSet<ulong> _titleBigBaseline = new();
    bool _titleBigBaselineReady;
    ulong _titleBigPendingHandle;
    ulong _titleBigFoundHandle;
    // Fast shallow page detection (runs every ~50 ms, well under the 0.5 s hide/show budget): scans root's
    // anonymous grandchildren/great-grandchildren for new big visible controls. Slow full scan still handles
    // named pages + baseline learning; once the fast probe has run, anonymous detection in the slow scan is
    // skipped so its 700 ms cadence can never delay showing the title again after a page closes.
    bool _titleFastScanEverRan;
    long _titleLastFastScanMs;
    ulong _titleFastPendingHandle;
    string _titleFastPendingDesc = "";
    ulong _titleFastPageHandle;
    string _titleFastPageDesc = "";
    // Area-priority probe also catches large anonymous pages buried under named parents / depth > 3
    // (e.g. the Kingsmarch town-management overview Frame@(-60,0) 2965x1600) and NPC chat main_frame.
    ulong _titleDeepPageHandle;
    ulong _titleDeepPagePending;
    string _titleDeepPageDesc = "";
    int _titleDeepPageMiss;
    string _titleHoverDesc = "", _titleHoverLogged = "";
    long _titleHoverLoggedAt;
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
        // 文字与图片各自独立的 XY 偏移；旧版共用偏移 titleOffsetXPx/YPx 作为回退迁移（两者都套用旧值，
        // 保持旧视觉，之后可分别调整）。
        float legacyOffX = 0f, legacyOffY = 0f;
        if (root.TryGetProperty("titleOffsetXPx", out JsonElement ox) && ox.ValueKind == JsonValueKind.Number
            && ox.TryGetDouble(out double oxd))
            legacyOffX = (float)Math.Clamp(oxd, -800d, 800d);
        // "titleOffsetYPx" is the pixel offset; the old 0–6 world-unit "titleOffsetY" from the first prototype
        // is intentionally ignored so existing test settings fall back to the new default.
        if (root.TryGetProperty("titleOffsetYPx", out JsonElement oy) && oy.ValueKind == JsonValueKind.Number
            && oy.TryGetDouble(out double od))
            legacyOffY = (float)Math.Clamp(od, -600d, 1200d);
        bool hasTextOffset = false, hasImageOffset = false;
        if (root.TryGetProperty("titleTextOffsetXPx", out JsonElement tox) && tox.ValueKind == JsonValueKind.Number
            && tox.TryGetDouble(out double toxd))
        {
            _titleTextOffsetXPx = (float)Math.Clamp(toxd, -800d, 800d);
            hasTextOffset = true;
        }
        if (root.TryGetProperty("titleTextOffsetYPx", out JsonElement toy) && toy.ValueKind == JsonValueKind.Number
            && toy.TryGetDouble(out double toyd))
        {
            _titleTextOffsetYPx = (float)Math.Clamp(toyd, -300d, 600d);
            hasTextOffset = true;
        }
        if (root.TryGetProperty("titleImageOffsetXPx", out JsonElement iox) && iox.ValueKind == JsonValueKind.Number
            && iox.TryGetDouble(out double ioxd))
        {
            _titleImageOffsetXPx = (float)Math.Clamp(ioxd, -800d, 800d);
            hasImageOffset = true;
        }
        if (root.TryGetProperty("titleImageOffsetYPx", out JsonElement ioy) && ioy.ValueKind == JsonValueKind.Number
            && ioy.TryGetDouble(out double ioyd))
        {
            _titleImageOffsetYPx = (float)Math.Clamp(ioyd, -300d, 600d);
            hasImageOffset = true;
        }
        if (!hasTextOffset)
        {
            _titleTextOffsetXPx = legacyOffX;
            _titleTextOffsetYPx = Math.Clamp(legacyOffY, -300f, 600f);
        }
        if (!hasImageOffset)
        {
            _titleImageOffsetXPx = legacyOffX;
            _titleImageOffsetYPx = Math.Clamp(legacyOffY, -300f, 600f);
        }
        bool oldZoomFollow = true;
        if (root.TryGetProperty("titleZoomFollow", out JsonElement tz) && tz.ValueKind is JsonValueKind.True or JsonValueKind.False)
            oldZoomFollow = tz.GetBoolean();
        if (root.TryGetProperty("titleAnchorBar", out JsonElement ab) && ab.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            _titleAnchorBar = ab.GetBoolean();
        }
        else
        {
            // Migrate the 2.4.x / zoom-follow test settings: bar anchoring replaces the old pixel height from the
            // feet. The old OffsetYPx (e.g. 158-201) was a feet offset and would push the bar-anchored title far
            // above the screen, so reset it to 0 = bottom edge right on the life bar's top edge.
            _titleAnchorBar = oldZoomFollow;
            if (_titleAnchorBar) { _titleTextOffsetYPx = 0f; _titleImageOffsetYPx = 0f; }
            _titleSettingsDirty = true;
        }
        // The 19:40 build anchored at headY - 10 px and the user's manual +13 px nudge produced the desired
        // placement; that nudge is now the built-in standard (23 px). Fold old values once: reset any saved
        // nudge on the first load without the version key so the standard isn't applied twice.
        bool stdVersion = root.TryGetProperty("titleBarStandardPx", out JsonElement tsp)
            && tsp.ValueKind == JsonValueKind.Number && tsp.TryGetDouble(out double tspd)
            && Math.Abs(tspd - TitleStandardLiftPx) < 0.5;
        if (!stdVersion)
        {
            if (_titleAnchorBar) { _titleTextOffsetYPx = 0f; _titleImageOffsetYPx = 0f; }
            _titleSettingsDirty = true;
        }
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
        if (root.TryGetProperty("titleShowTemplate", out JsonElement stp) && stp.ValueKind is JsonValueKind.True or JsonValueKind.False)
            _titleShowTemplate = stp.GetBoolean();
        if (root.TryGetProperty("titleTplEnable", out JsonElement tpe) && tpe.ValueKind is JsonValueKind.True or JsonValueKind.False)
            _titleTplEnable = tpe.GetBoolean();
        if (root.TryGetProperty("titleTplKey", out JsonElement tpk) && tpk.ValueKind == JsonValueKind.String)
        {
            string k = (tpk.GetString() ?? "").Trim();
            if (TitleTemplates.Any(t => string.Equals(t.Key, k, StringComparison.OrdinalIgnoreCase))) _titleTplKey = k;
        }
        if (root.TryGetProperty("titleTplText", out JsonElement tpt) && tpt.ValueKind == JsonValueKind.String)
            _titleTplText = (tpt.GetString() ?? "").Replace("\r", "").Trim();
        if (root.TryGetProperty("titleTplFont", out JsonElement tpf) && tpf.ValueKind == JsonValueKind.String)
            _titleTplFont = (tpf.GetString() ?? "").Trim();
        if (root.TryGetProperty("titleTplFontPx", out JsonElement tpp) && tpp.ValueKind == JsonValueKind.Number
            && tpp.TryGetDouble(out double tppd))
            _titleTplFontPx = (float)Math.Clamp(tppd, 8d, 33d);
        if (root.TryGetProperty("titleTplOffsetXPx", out JsonElement tpox) && tpox.ValueKind == JsonValueKind.Number
            && tpox.TryGetDouble(out double tpoxd))
            _titleTplOffsetXPx = (float)Math.Clamp(tpoxd, -400d, 400d);
        if (root.TryGetProperty("titleTplOffsetYPx", out JsonElement tpoy) && tpoy.ValueKind == JsonValueKind.Number
            && tpoy.TryGetDouble(out double tployd))
            _titleTplOffsetYPx = (float)Math.Clamp(tployd, -250d, 250d);
        // titleTplLines is fixed to 1 (single-line template titles); old multi-line settings are ignored.
        if (root.TryGetProperty("titleTplColor", out JsonElement tpc) && tpc.ValueKind == JsonValueKind.String
            && TryParseHexColor(tpc.GetString(), out float tr, out float tg, out float tb))
        {
            _titleTplR = tr;
            _titleTplG = tg;
            _titleTplB = tb;
        }
        if (root.TryGetProperty("titleTplStyle", out JsonElement tps) && tps.ValueKind == JsonValueKind.Number
            && tps.TryGetInt32(out int tpsi))
        {
            // v1 style list (0-8) included standalone 发光 (2) and 霓虹 (5); those two were removed, so old
            // settings fold into the closest surviving style. New settings carry titleTplStyleRev=2.
            bool legacy = !(root.TryGetProperty("titleTplStyleRev", out JsonElement tsr)
                && tsr.ValueKind == JsonValueKind.Number && tsr.TryGetInt32(out int tsri) && tsri >= 2);
            if (legacy)
            {
                tpsi = tpsi switch
                {
                    2 => 2, // 发光 -> 描边+发光
                    3 => 2, // 描边+发光
                    4 => 3, // 立体
                    5 => 2, // 霓虹 -> 描边+发光
                    6 => 4, // 熔岩
                    7 => 5, // 浮雕
                    8 => 6, // 双描边
                    _ => tpsi,
                };
            }
            _titleTplStyle = Math.Clamp(tpsi, 0, 6);
        }
        _titleTplGifDirty = true;
        if (_titleText.Length == 0) _titleText = "★ 破晓者 ★";
        _titleGifDirty = _titleGifPath.Length > 0;
    }

    void AddTitleSettings(Dictionary<string, object?> map)
    {
        map["titleOverlay"] = _titleOn;
        map["titleText"] = _titleText;
        map["titleColor"] = DpsToHex(_titleR, _titleG, _titleB);
        map["titleSize"] = Math.Round(_titleSize, 1);
        map["titleTextOffsetXPx"] = Math.Round(_titleTextOffsetXPx, 0);
        map["titleTextOffsetYPx"] = Math.Round(_titleTextOffsetYPx, 0);
        map["titleImageOffsetXPx"] = Math.Round(_titleImageOffsetXPx, 0);
        map["titleImageOffsetYPx"] = Math.Round(_titleImageOffsetYPx, 0);
        map["titleAnchorBar"] = _titleAnchorBar;
        map["titleZoomFollow"] = _titleAnchorBar;
        map["titleBarStandardPx"] = Math.Round(TitleStandardLiftPx, 1);
        map["titleGifPath"] = _titleGifPath;
        map["titleGifHeight"] = Math.Round(_titleGifHeight, 1);
        map["titleGifNormalize"] = _titleGifNormalize;
        map["titleGifMaxWidth"] = Math.Round(_titleGifMaxWidth, 1);
        map["titleGifNormalized"] = true;
        map["titleOpacity"] = Math.Round(_titleOpacity, 2);
        map["titleShowText"] = _titleShowText;
        map["titleShowGif"] = _titleShowGif;
        map["titleGifKeyBg"] = _titleGifKeyBg;
        map["titleShowTemplate"] = _titleShowTemplate;
        map["titleTplEnable"] = _titleTplEnable;
        map["titleTplKey"] = _titleTplKey;
        map["titleTplText"] = _titleTplText;
        map["titleTplFont"] = _titleTplFont;
        map["titleTplFontPx"] = Math.Round(_titleTplFontPx, 1);
        map["titleTplOffsetXPx"] = Math.Round(_titleTplOffsetXPx, 0);
        map["titleTplOffsetYPx"] = Math.Round(_titleTplOffsetYPx, 0);
        map["titleTplLines"] = 1;
        map["titleTplColor"] = DpsToHex(_titleTplR, _titleTplG, _titleTplB);
        map["titleTplStyle"] = _titleTplStyle;
        map["titleTplStyleRev"] = 2;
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
        // Saved path may be stale after an upgrade / mod move: the data gif folder is authoritative, and an
        // old mod-folder path (Mods/<id>/gif/name) is redirected to the migrated copy by file name.
        try
        {
            string fileName = Path.GetFileName(path);
            if (fileName.Length > 0)
            {
                string alt = Path.Combine(TitleGifDirectory(ctx), fileName);
                string legacyDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(ctx.ModDirectory, "gif"))) + Path.DirectorySeparatorChar;
                bool isLegacy = Path.GetFullPath(path).StartsWith(legacyDir, StringComparison.OrdinalIgnoreCase);
                if ((!File.Exists(path) || isLegacy) && File.Exists(alt) &&
                    !string.Equals(Path.GetFullPath(path), Path.GetFullPath(alt), StringComparison.OrdinalIgnoreCase))
                {
                    path = alt;
                    if (!string.Equals(_titleGifPath, path, StringComparison.OrdinalIgnoreCase))
                    {
                        _titleGifPath = path;
                        SavePanelSettings();
                    }
                }
            }
        }
        catch (Exception) { }
        var gif = new TitleGif { Path = path };
        _titleGif = gif;
        // Decode / key / measure on a worker thread: multi-frame GIFs take hundreds of milliseconds and would
        // freeze the game thread when switching titles or right after logging in.
        StartTitleGifBuild(path, gifOnly: false, _titleGifKeyBg, template: false);
    }

    /// <summary>Queues a background decode for the regular (template=false) or template (template=true) GIF.
    /// Only the newest request is kept; the result is applied by the poll methods on the game thread.</summary>
    void StartTitleGifBuild(string path, bool gifOnly, bool keyBg, bool template)
    {
        if (!template)
        {
            int seq = ++_titleGifLoadSeq;
            Task.Run(() =>
            {
                TitleGifBuild b = BuildTitleGifWorker(path, gifOnly, keyBg);
                lock (_titleGifLoadLock)
                {
                    if (seq > _titleGifLoadDoneSeq)
                    {
                        _titleGifLoadDoneSeq = seq;
                        _titleGifLoadResult = b;
                        _titleGifLoadPath = path;
                    }
                }
            });
        }
        else
        {
            int seq = ++_titleTplLoadSeq;
            Task.Run(() =>
            {
                TitleGifBuild b = BuildTitleGifWorker(path, gifOnly, keyBg);
                lock (_titleTplLoadLock)
                {
                    if (seq > _titleTplLoadDoneSeq)
                    {
                        _titleTplLoadDoneSeq = seq;
                        _titleTplLoadResult = b;
                        _titleTplLoadPath = path;
                    }
                }
            });
        }
    }

    static readonly object TitleGifDecodeGate = new();

    /// <summary>Reads, decodes, optionally keys out the baked background and measures a title image.
    /// Runs on a worker thread and never touches UI/host state; serialized so the decoders see one call at a
    /// time.</summary>
    static TitleGifBuild BuildTitleGifWorker(string path, bool gifOnly, bool keyBg)
    {
        var b = new TitleGifBuild();
        try
        {
            lock (TitleGifDecodeGate)
            {
                if (!File.Exists(path))
                {
                    b.Error = "文件不存在";
                    return b;
                }
                long size = new FileInfo(path).Length;
                if (size > 32L * 1024 * 1024)
                {
                    b.Error = "文件过大（上限 32 MB）";
                    return b;
                }
                byte[] bytes = File.ReadAllBytes(path);
                string format = RasterImageDecoder.FormatOf(bytes);
                b.Format = format.Length > 0 ? format : "?";
                if (gifOnly && format != "GIF")
                {
                    b.Error = "模板背景仅支持 GIF 动画";
                    return b;
                }
                GifDecoder.Result r = format == "GIF"
                    ? GifDecoder.Decode(bytes)
                    : format is "PNG" or "JPEG"
                        ? RasterImageDecoder.Decode(bytes, path)
                        : new GifDecoder.Result { Error = "不支持的图片格式（支持 GIF / PNG / JPG / JPEG）" };
                if (!r.Ok)
                {
                    b.Error = r.Error.Length > 0 ? r.Error : "解码失败";
                    return b;
                }
                b.Width = r.Width;
                b.Height = r.Height;
                b.TotalMs = r.TotalMs;
                if (keyBg) b.BgKey = TitleKeyGifBackground(r);
                b.Frames = r.Frames;
                MeasureTitleGifContent(r.Width, r.Height, r.Frames, out b.ContentX0, out b.ContentY0, out b.ContentX1, out b.ContentY1);
                b.Ok = true;
            }
        }
        catch (Exception ex)
        {
            b.Ok = false;
            b.Error = ex.Message;
        }
        return b;
    }

    static void ApplyTitleGifBuild(TitleGif gif, TitleGifBuild b)
    {
        gif.Format = b.Format;
        gif.Width = b.Width;
        gif.Height = b.Height;
        gif.TotalMs = b.TotalMs;
        if (b.ContentX1 > 0)
        {
            gif.ContentX0 = b.ContentX0;
            gif.ContentY0 = b.ContentY0;
            gif.ContentX1 = b.ContentX1;
            gif.ContentY1 = b.ContentY1;
        }
        gif.Frames.Clear();
        foreach (GifDecoder.Frame f in b.Frames)
            gif.Frames.Add(new TitleGifFrame { DelayMs = f.DelayMs, Rgba = f.Rgba });
        if (gif.Frames.Count == 0 && b.Error.Length > 0) gif.Error = b.Error;
    }

    /// <summary>Applies a finished background decode of the regular title image (game thread only).</summary>
    void ApplyPendingTitleGifLoad(IClientContext ctx)
    {
        TitleGifBuild? b;
        string path;
        lock (_titleGifLoadLock)
        {
            if (_titleGifLoadResult is null || _titleGifLoadDoneSeq != _titleGifLoadSeq) return;
            b = _titleGifLoadResult;
            path = _titleGifLoadPath;
            _titleGifLoadResult = null;
        }
        if (_titleGif is not { } gif) return;
        if (!string.Equals(gif.Path, path, StringComparison.OrdinalIgnoreCase)) return;
        if (gif.Frames.Count > 0 || gif.Error.Length > 0) return;
        ApplyTitleGifBuild(gif, b);
        if (gif.Frames.Count == 0)
        {
            try { ctx.Logger.Info($"gm-bridge-panel title GIF load failed: {Path.GetFileName(path)}: {gif.Error}"); } catch (Exception) { }
            return;
        }
        _titleGifAnimStartMs = Environment.TickCount64;
        _titleGifBgInfo = _titleGifKeyBg ? b.BgKey : "";
        try
        {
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
            ctx.Logger.Info($"gm-bridge-panel title GIF loaded: {Path.GetFileName(path)} [{gif.Format}] {gif.Width}x{gif.Height} {gif.Frames.Count} frames {gif.TotalMs}ms bgKey={(_titleGifKeyBg ? (_titleGifBgInfo.Length > 0 ? _titleGifBgInfo : "none") : "off")} content=({gif.ContentX0},{gif.ContentY0})-({gif.ContentX1},{gif.ContentY1}) vis={gif.ContentW:0}x{gif.ContentH:0} norm={_titleGifNormalize}");
        }
        catch (Exception) { }
    }

    /// <summary>Applies a finished background decode of the template background (game thread only).</summary>
    void ApplyPendingTitleTemplateGifLoad(IClientContext ctx)
    {
        TitleGifBuild? b;
        string path;
        lock (_titleTplLoadLock)
        {
            if (_titleTplLoadResult is null || _titleTplLoadDoneSeq != _titleTplLoadSeq) return;
            b = _titleTplLoadResult;
            path = _titleTplLoadPath;
            _titleTplLoadResult = null;
        }
        if (_titleTplGif is not { } gif) return;
        if (!string.Equals(gif.Path, path, StringComparison.OrdinalIgnoreCase)) return;
        if (gif.Frames.Count > 0 || gif.Error.Length > 0) return;
        ApplyTitleGifBuild(gif, b);
        if (gif.Frames.Count == 0)
        {
            try { ctx.Logger.Info($"gm-bridge-panel title template load failed: {Path.GetFileName(path)}: {gif.Error}"); } catch (Exception) { }
            return;
        }
        _titleTplAnimStartMs = Environment.TickCount64;
        try
        {
            ctx.Logger.Info($"gm-bridge-panel title template loaded: {_titleTplGifLoadedKey} [{gif.Format}] {gif.Width}x{gif.Height} {gif.Frames.Count} frames {gif.TotalMs}ms bgKey={(b.BgKey.Length > 0 ? b.BgKey : "none")} content=({gif.ContentX0},{gif.ContentY0})-({gif.ContentX1},{gif.ContentY1})");
        }
        catch (Exception) { }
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
        int br = (bestKey >> 16) & 255, bg = (bestKey >> 8) & 255, bb = bestKey & 255;
        // The canvas background often quantizes into a few near-identical dark colours (e.g. 0,0,0 and
        // 1,0,2), so count every border colour within a small distance of the dominant one.
        int nearCount = 0;
        foreach (KeyValuePair<int, int> kv in counts)
        {
            int r0 = (kv.Key >> 16) & 255, g0 = (kv.Key >> 8) & 255, b0 = kv.Key & 255;
            if (Math.Max(Math.Abs(r0 - br), Math.Max(Math.Abs(g0 - bg), Math.Abs(b0 - bb))) <= 8)
                nearCount += kv.Value;
        }
        if (nearCount * 100 < borderCount * 60) return "";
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

    /// <summary>Measures the visible artwork rectangle (union over all frames, robust to sparse sparkle
    /// pixels: rows need at least ~2.5% width opaque pixels). GIF canvases often carry large transparent
    /// margins; normalizing against this rectangle keeps different GIFs at the same visible size on switch.
    /// Pure function of the decoded frames, safe on a worker thread.</summary>
    static void MeasureTitleGifContent(int w, int h, IReadOnlyList<GifDecoder.Frame> frames,
        out int x0, out int y0, out int x1, out int y1)
    {
        x0 = 0;
        y0 = 0;
        x1 = Math.Max(1, w);
        y1 = Math.Max(1, h);
        if (w <= 0 || h <= 0 || frames.Count == 0) return;
        int minX = w, minY = h, maxX = -1, maxY = -1;
        int rowThreshold = Math.Max(3, w / 40);
        foreach (GifDecoder.Frame f in frames)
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
            x0 = Math.Max(0, minX - Pad);
            y0 = Math.Max(0, minY - Pad);
            x1 = Math.Min(w, maxX + 1 + Pad);
            y1 = Math.Min(h, maxY + 1 + Pad);
            if (x1 <= x0) x1 = x0 + 1;
            if (y1 <= y0) y1 = y0 + 1;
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
        ApplyPendingTitleGifLoad(ctx);
        if (!_titleGifDirty) return;
        LoadTitleGif(ctx);
    }

    // ────────────────────────────── template title (animated background + styled text) ──────────────────────────────

    TitleTemplate CurrentTitleTemplate =>
        TitleTemplates.FirstOrDefault(t => string.Equals(t.Key, _titleTplKey, StringComparison.OrdinalIgnoreCase))
        ?? TitleTemplates[0];

    string TitleTemplatePath(IClientContext ctx) =>
        Path.Combine(TitleGifDirectory(ctx), CurrentTitleTemplate.FileName);

    static string ResolveTitleFontPath(string key)
    {
        TitleFontOption opt = TitleFontOptions.FirstOrDefault(o => string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase))
            ?? TitleFontOptions[0];
        foreach (string p in opt.Paths)
            if (File.Exists(p)) return p;
        return "";
    }

    static List<(TitleFontOption Option, string Path)> TitleFontMenu()
    {
        var list = new List<(TitleFontOption, string)>();
        foreach (TitleFontOption opt in TitleFontOptions)
        {
            foreach (string p in opt.Paths)
            {
                if (File.Exists(p))
                {
                    list.Add((opt, p));
                    break;
                }
            }
        }
        return list;
    }

    void DisposeTitleTemplate(IClientContext ctx, bool destroyFont)
    {
        if (_titleTplGif is { } old)
        {
            try
            {
                IOverlayService? ov = ctx.Game.Overlay;
                if (ov is not null)
                    foreach (TitleGifFrame f in old.Frames)
                        if (f.Texture.IsValid) ov.DestroyTexture(f.Texture);
            }
            catch (Exception) { }
        }
        _titleTplGif = null;
        _titleTplGifLoadedKey = "";
        _titleTplGifDirty = true;
        if (destroyFont)
        {
            try
            {
                IOverlayService? ov = ctx.Game.Overlay;
                if (ov is not null && _titleTplFontHandle.IsValid) ov.DestroyFont(_titleTplFontHandle);
            }
            catch (Exception) { }
            _titleTplFontHandle = default;
            _titleTplFontLoadedPath = "";
            _titleTplFontAttempts = 0;
        }
    }

    void LoadTitleTemplateGif(IClientContext ctx)
    {
        TitleTemplate tpl = CurrentTitleTemplate;
        if (_titleTplGif is { } cur && string.Equals(_titleTplGifLoadedKey, tpl.Key, StringComparison.OrdinalIgnoreCase)
            && (cur.Frames.Count > 0 || cur.Error.Length > 0))
        {
            _titleTplGifDirty = false;
            return;
        }
        DisposeTitleTemplate(ctx, destroyFont: false);
        string path = TitleTemplatePath(ctx);
        var gif = new TitleGif { Path = path };
        _titleTplGif = gif;
        _titleTplGifLoadedKey = tpl.Key;
        _titleTplGifDirty = false;
        _titleTplAnimStartMs = Environment.TickCount64;
        if (!File.Exists(path)) SeedStockTitleGifs(ctx);
        // Template frames carry an opaque black canvas: decode, flood-fill key and measure on a worker
        // thread so switching templates or logging in never blocks the game thread (~0.5 s for 76 frames).
        StartTitleGifBuild(path, gifOnly: true, keyBg: true, template: true);
    }

    void EnsureTitleTemplateGifLoaded(IClientContext ctx)
    {
        TitleTemplate tpl = CurrentTitleTemplate;
        if (_titleTplGif is null || !string.Equals(_titleTplGifLoadedKey, tpl.Key, StringComparison.OrdinalIgnoreCase))
            _titleTplGifDirty = true;
        if (_titleTplGifDirty)
        {
            LoadTitleTemplateGif(ctx);
            return;
        }
        ApplyPendingTitleTemplateGifLoad(ctx);
    }

    OverlayFontHandle EnsureTitleTemplateFont(IClientContext ctx, string path)
    {
        if (path.Length == 0) return default;
        if (_titleTplFontHandle.IsValid && string.Equals(_titleTplFontLoadedPath, path, StringComparison.OrdinalIgnoreCase))
            return _titleTplFontHandle;
        if (!string.Equals(_titleTplFontLoadedPath, path, StringComparison.OrdinalIgnoreCase))
        {
            if (_titleTplFontHandle.IsValid)
            {
                try { ctx.Game.Overlay?.DestroyFont(_titleTplFontHandle); } catch (Exception) { }
            }
            _titleTplFontHandle = default;
            _titleTplFontLoadedPath = path;
            _titleTplFontAttempts = 0;
        }
        if (_titleTplFontAttempts >= 3) return default;
        _titleTplFontAttempts++;
        try
        {
            IOverlayService? ov = ctx.Game.Overlay;
            if (ov is null) return default;
            OverlayFontHandle h = ov.LoadFontFromFile(path, 32f, OverlayFontGlyphRange.ChineseSimplified);
            if (h.IsValid)
            {
                _titleTplFontHandle = h;
                ctx.Logger.Info("gm-bridge-panel title template font loaded: " + path);
                return h;
            }
        }
        catch (Exception ex)
        {
            try { ctx.Logger.Info("gm-bridge-panel title template font failed: " + ex.Message); } catch (Exception) { }
        }
        return default;
    }

    static bool IsTitleBreakPunct(char c) => "，。！？、；：,.!?;:|".IndexOf(c) >= 0;

    static List<string> SplitTitleTemplateLines(string raw, int lines)
    {
        var output = new List<string>();
        string text = (raw ?? "").Replace("\r", "").Trim();
        if (text.Length == 0) return output;
        string[] explicitLines = text.Split('\n');
        if (explicitLines.Length > 1)
        {
            foreach (string line in explicitLines)
            {
                string v = line.Trim();
                if (v.Length > 0) output.Add(v);
            }
            if (output.Count > 0) return output;
            text = text.Replace('\n', ' ');
        }
        int n = Math.Clamp(lines, 1, 3);
        if (n <= 1 || text.Length <= n)
        {
            output.Add(text);
            return output;
        }
        int start = 0;
        for (int li = 0; li < n - 1; li++)
        {
            int remainingLines = n - li;
            int remainingChars = text.Length - start;
            int ideal = start + Math.Max(1, remainingChars / remainingLines);
            int cut = ideal;
            int search = Math.Min(4, Math.Max(1, remainingChars / 2 - 1));
            for (int d = 1; d <= search; d++)
            {
                if (ideal + d < text.Length && IsTitleBreakPunct(text[ideal + d - 1])) { cut = ideal + d; break; }
                if (ideal - d > start && IsTitleBreakPunct(text[ideal - d - 1])) { cut = ideal - d; break; }
            }
            string part = text.Substring(start, Math.Max(0, cut - start)).Trim();
            if (part.Length > 0) output.Add(part);
            start = cut;
        }
        string tail = text.Substring(start).Trim();
        if (tail.Length > 0) output.Add(tail);
        return output;
    }

    /// <summary>Advances a decoded GIF (regular title or template) to its current frame, uploading that frame's
    /// RGBA to a GPU texture on first use, and returns its display size plus normalized UV crop.</summary>
    bool TryPrepareTitleGifFrame(IClientContext ctx, TitleGif? gif, long animStartMs, long now,
        out OverlayTextureHandle tex, out float gw, out float gh,
        out float gu0, out float gv0, out float gu1, out float gv1, out float bottomFrac)
    {
        tex = default;
        gw = gh = 0f;
        gu0 = gv0 = 0f;
        gu1 = gv1 = 1f;
        bottomFrac = 1f;
        if (gif is null || gif.Frames.Count == 0) return false;
        if (!_titleGifNormalize)
            bottomFrac = Math.Clamp(gif.ContentY1 / (float)Math.Max(1, gif.Height), 0.05f, 1f);
        int idx = 0;
        if (gif.TotalMs > 0)
        {
            long elapsed = Math.Max(0L, now - animStartMs) % gif.TotalMs;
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
        if (!frame.Texture.IsValid) return false;
        tex = frame.Texture;
        (gw, gh) = TitleGifDisplaySize(gif);
        if (_titleGifNormalize)
        {
            gu0 = gif.ContentX0 / (float)gif.Width;
            gv0 = gif.ContentY0 / (float)gif.Height;
            gu1 = gif.ContentX1 / (float)gif.Width;
            gv1 = gif.ContentY1 / (float)gif.Height;
        }
        return true;
    }

    // Stable layout cache for the template text: probing the width inside a trial PushFont and then
    // re-pushing the fitted size every frame made the text scale / placement jitter (visible flicker).
    // The fit is computed once per parameter set and quantized to whole pixels; each frame then pushes one
    // fixed font size and draws centred text with the cached measurements.
    string _titleTplTextSig = "";
    float _titleTplTextPx;
    float _titleTplTextLineH;
    float[] _titleTplTextWidths = [];

    /// <summary>Displayable width budget of the template text by font size, in half-width character units
    /// (a CJK glyph counts 2, ASCII 1): 33px ≈ 4 CJK chars (8 units), 21px ≈ 6 (12), 15px ≈ 8 (16),
    /// 10px ≈ 11 (22); interpolated in between. Characters beyond the budget are not displayed.</summary>
    static int TitleTemplateMaxUnits(float px)
    {
        if (px >= 33f) return 8;
        if (px >= 21f) return (int)MathF.Floor(8f + (33f - px) * (4f / 12f));
        if (px >= 15f) return (int)MathF.Floor(12f + (21f - px) * (4f / 6f));
        if (px >= 10f) return (int)MathF.Floor(16f + (15f - px) * (6f / 5f));
        return 24;
    }

    static int TitleTemplateCharUnits(char c)
    {
        if (c <= 0x7F) return 1;
        return 2; // CJK / full-width / other non-ASCII glyphs count as a full-width char
    }

    /// <summary>Single-line text truncated to the unit budget for the current font size.</summary>
    static string TruncateTitleTemplateText(string text, int maxUnits)
    {
        if (text.Length == 0 || maxUnits <= 0) return "";
        int units = 0, i = 0;
        for (; i < text.Length; i++)
        {
            char c = text[i];
            if (c is '\r' or '\n') continue;
            int u = TitleTemplateCharUnits(c);
            if (units + u > maxUnits) break;
            units += u;
        }
        return text[..i].Replace('\r', ' ').Replace('\n', ' ').Trim();
    }

    void DrawTitleTemplateText(IOverlayDraw ui, IClientContext ctx, TitleGif gif,
        float gx, float gy, float gw, float gh,
        float gu0, float gv0, float gu1, float gv1,
        float resScale, byte alphaByte)
    {
        string raw = (_titleTplText ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        int maxUnits = TitleTemplateMaxUnits(_titleTplFontPx);
        string text = TruncateTitleTemplateText(raw, maxUnits);
        if (text.Length == 0) return;
        List<string> lines = [text]; // single line; long text is cut by the font-size based budget above
        TitleTemplate tpl = CurrentTitleTemplate;
        float w = gif.Width, h = gif.Height;
        float imgX0 = gu0 * w, imgX1 = gu1 * w, imgY0 = gv0 * h, imgY1 = gv1 * h;
        if (imgX1 - imgX0 < 1f || imgY1 - imgY0 < 1f) return;
        float boxX0 = gx + (tpl.InnerX0 * w - imgX0) / (imgX1 - imgX0) * gw;
        float boxX1 = gx + (tpl.InnerX1 * w - imgX0) / (imgX1 - imgX0) * gw;
        float boxY0 = gy + (tpl.InnerY0 * h - imgY0) / (imgY1 - imgY0) * gh;
        float boxY1 = gy + (tpl.InnerY1 * h - imgY0) / (imgY1 - imgY0) * gh;
        float boxW = Math.Max(4f, boxX1 - boxX0);
        float boxH = Math.Max(4f, boxY1 - boxY0);

        string fontPath = ResolveTitleFontPath(_titleTplFont);
        OverlayFontHandle artFont = fontPath.Length > 0 ? EnsureTitleTemplateFont(ctx, fontPath) : default;
        OverlayFontHandle useFont = artFont.IsValid ? artFont : _font;
        bool useHandle = useFont.IsValid;
        float baseFontPx = Math.Clamp(17f * FontScale, 9f, 48f);
        float px = Math.Clamp(_titleTplFontPx * resScale, 8f, 80f);

        // Round the box to whole pixels in the signature so sub-pixel camera/scale jitter doesn't invalidate it.
        string sig = $"{_titleTplFont}|{useHandle}|{baseFontPx:0.##}|{px:0.##}|{text}|{MathF.Round(boxW)}x{MathF.Round(boxH)}";

        if (_titleTplTextSig != sig || _titleTplTextWidths.Length != 1)
        {
            bool pushed = false;
            void MeasureLine(float size, out float width, out float height)
            {
                if (pushed) { ui.PopFont(); pushed = false; }
                float scale = 1f;
                if (useHandle) { ui.PushFont(useFont, size); pushed = true; }
                else scale = size / baseFontPx;
                OverlayVec2 m = ui.CalcTextSize(lines[0], 0f);
                width = m.X * scale;
                height = m.Y * scale;
            }
            try
            {
                MeasureLine(px, out float lineW, out float lineH);
                float fit = 1f;
                if (lineW > boxW) fit = Math.Min(fit, boxW / Math.Max(1f, lineW));
                if (lineH > boxH) fit = Math.Min(fit, boxH / Math.Max(1f, lineH));
                if (fit < 0.98f)
                {
                    float fitted = Math.Max(7f, MathF.Floor(px * fit));
                    px = fitted;
                    MeasureLine(fitted, out lineW, out lineH);
                }
                _titleTplTextPx = px;
                _titleTplTextWidths = [lineW];
                _titleTplTextLineH = lineH;
                _titleTplTextSig = sig;
            }
            finally
            {
                if (pushed) ui.PopFont();
            }
        }

        float usePx = _titleTplTextPx;
        float lineWidth = _titleTplTextWidths.Length > 0 ? _titleTplTextWidths[0] : 0f;
        float lineHgt = _titleTplTextLineH;
        float textScale = useHandle ? 1f : usePx / baseFontPx;

        bool drawPushed = false;
        if (useHandle) { ui.PushFont(useFont, usePx); drawPushed = true; }
        try
        {
            // Centred both horizontally and vertically in the template's inner frame (plus the X/Y fine-tune sliders).
            float x = MathF.Round(boxX0 + (boxW - lineWidth) * 0.5f + _titleTplOffsetXPx * resScale);
            float y = MathF.Round(boxY0 + Math.Max(0f, boxH - lineHgt) * 0.5f + _titleTplOffsetYPx * resScale);

            float rr = _titleTplR, rg = _titleTplG, rb = _titleTplB;
            uint main = DpsRgba(rr, rg, rb, alphaByte);
            byte outA = (byte)Math.Clamp((int)(alphaByte * 0.95f), 8, 255);
            uint outline = DpsRgba(0.03f, 0.01f, 0.04f, outA);
            byte glowA = (byte)Math.Clamp((int)(alphaByte * 0.36f), 8, 140);
            uint glow = DpsRgba(Math.Clamp(rr * 1.1f + 0.08f, 0f, 1f), Math.Clamp(rg * 1.1f + 0.08f, 0f, 1f), Math.Clamp(rb * 1.1f + 0.08f, 0f, 1f), glowA);
            uint deep = DpsRgba(rr * 0.26f + 0.02f, rg * 0.26f + 0.02f, rb * 0.26f + 0.02f, alphaByte);
            byte hiA = (byte)Math.Clamp((int)(alphaByte * 0.6f), 8, 190);
            uint highlight = DpsRgba(1f, 1f, 1f, hiA);
            byte fireA = (byte)Math.Clamp((int)(alphaByte * 0.62f), 8, 200);
            uint fireHot = DpsRgba(1f, 0.42f, 0.08f, fireA);
            uint fireOuter = DpsRgba(0.92f, 0.12f, 0.03f, (byte)Math.Clamp((int)(alphaByte * 0.34f), 8, 140));
            uint doubleInner = DpsRgba(Math.Clamp(rr * 0.55f + 0.72f, 0f, 1f), Math.Clamp(rg * 0.55f + 0.72f, 0f, 1f), Math.Clamp(rb * 0.55f + 0.72f, 0f, 1f), alphaByte);
            uint lavaShadow = DpsRgba(0.35f, 0.04f, 0.01f, (byte)Math.Clamp((int)(alphaByte * 0.85f), 8, 220));

            int style = Math.Clamp(_titleTplStyle, 0, 6);
            float unit = Math.Max(1f, resScale);
            float shadowOff = Math.Max(1f, 1.5f * unit);
            float outlineR = Math.Max(1f, 1.4f * unit);
            float glowR = Math.Max(2f, 4f * unit);

            void Ring(float radius, uint col)
            {
                for (int k = 0; k < 8; k++)
                {
                    float ang = k * MathF.PI / 4f;
                    ui.DrawText(x + MathF.Cos(ang) * radius, y + MathF.Sin(ang) * radius, col, text, textScale);
                }
            }
            void At(float dx, float dy, uint col) => ui.DrawText(x + dx, y + dy, col, text, textScale);

            switch (style)
            {
                case 0: // 纯净: soft drop shadow + solid fill
                    At(shadowOff, shadowOff, outline);
                    At(0f, 0f, main);
                    break;
                case 1: // 描边
                    Ring(outlineR, outline);
                    At(0f, 0f, main);
                    break;
                case 2: // 描边 + 发光
                    Ring(glowR * 1.8f, glow);
                    Ring(glowR, glow);
                    Ring(outlineR, outline);
                    At(0f, 0f, main);
                    break;
                case 3: // 立体: extruded block towards bottom-right
                    for (int d = 5; d >= 1; d--)
                        At(d * 0.85f * unit, d * 0.85f * unit, deep);
                    Ring(outlineR, outline);
                    At(0f, 0f, main);
                    break;
                case 4: // 熔岩: flame halo below + hot core
                    Ring(glowR * 2.4f, fireOuter);
                    Ring(glowR * 1.4f, fireHot);
                    At(0f, 1.2f * unit, fireHot);
                    At(1.2f * unit, 1.2f * unit, lavaShadow);
                    At(0f, 0f, main);
                    break;
                case 5: // 浮雕: top-left highlight + bottom-right shade
                    At(-outlineR, -outlineR, highlight);
                    At(-outlineR, 0f, highlight);
                    At(0f, -outlineR, highlight);
                    At(outlineR, outlineR, outline);
                    At(outlineR, 0f, outline);
                    At(0f, outlineR, outline);
                    At(0f, 0f, main);
                    break;
                default: // 6 双描边: thick dark outer + bright inner ring
                    Ring(outlineR * 2.4f, outline);
                    Ring(outlineR * 1.3f, outline);
                    Ring(outlineR, doubleInner);
                    At(0f, 0f, main);
                    break;
            }
        }
        finally
        {
            if (drawPushed) ui.PopFont();
        }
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
        MigrateLegacyTitleGifs(ctx);
        SeedStockTitleGifs(ctx);
        _titleFullscreenPage = false;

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

    /// <summary>Detects a full-screen native page covering the world (in-game shop, atlas / world map, town
    /// overview, vault, temple planning...). Those pages sit deep in the native UI tree while ActivePanels
    /// stays Hud|Minimap and the HUD control stays visible. The tree has thousands of small HUD controls, so
    /// visit the biggest visible controls first (area-priority best-first search): full-screen page windows
    /// rise to the top instead of being buried behind HUD items. Only unmistakable page signals count: a
    /// visible large pages_container / client_area control, or a visible large control named "*_window" /
    /// "*_screen". Permanent full-screen overlays / managers (root, HUD, map_overlay, buff_display,
    /// minion_display, pvp_notification_manager, debuff_display, ...) never match. Budgeted; an inconclusive
    /// walk reports conclusive=false so the caller keeps the previous state. Never throws.</summary>
    /// <summary>Fast shallow page probe (called every frame, throttled to ~45 ms): looks only at root's
    /// anonymous children/grandchildren/great-grandchildren for a visible large anonymous control that is
    /// not in the clean-play baseline (e.g. the shop host Control@(40,80) 2764x1361 or the atlas host
    /// Control@(0,0) 2560x1600). A candidate must be seen on two consecutive probes (~90 ms) before it
    /// latches as the current page; once it disappears the page clears on the very next probe. Never throws.</summary>
    void TitleFastPageScan(IClientContext ctx, long now)
    {
        if (!_titleBigBaselineReady) return;
        if (_titleAreaLoading || _titleInTransition) return;
        if (_titleFastScanEverRan && now - _titleLastFastScanMs < 45) return;
        _titleLastFastScanMs = now;
        ulong found = 0;
        string fdesc = "";
        try
        {
            IUiControl? root = ctx.Game.Ui.GetRootControl();
            if (root is null) return;
            UiRect rr;
            try { rr = root.Rect; } catch (Exception) { return; }
            if (rr.Width <= 10f || rr.Height <= 10f) return;
            float bigW = rr.Width * 0.45f, bigH = rr.Height * 0.40f;
            int visited = 0;
            var stack = new Stack<(IUiControl Ctl, int Depth)>(16);
            stack.Push((root, 0));
            while (stack.Count > 0 && found == 0 && visited < 400)
            {
                (IUiControl c, int depth) = stack.Pop();
                visited++;
                try
                {
                    if (!c.Visible) continue;
                    UiRect r = c.Rect;
                    string id = c.Id ?? "";
                    string path = c.Path ?? "";
                    string seg = path;
                    int sl = seg.LastIndexOf('/');
                    if (sl >= 0) seg = seg[(sl + 1)..];
                    bool anon = id.Length == 0 && seg.Length == 0;
                    if (depth > 0 && anon && r.Width >= bigW && r.Height >= bigH
                        && r.Width < rr.Width * 8f && r.Height < rr.Height * 8f)
                    {
                        string ct = c.ControlType ?? "";
                        string ctL = ct.ToLowerInvariant();
                        if (ctL is not ("label" or "button" or "textbox" or "checkbox" or "combobox" or "scrollbar"))
                        {
                            long hRaw = c.NativeHandle.ToInt64();
                            if (hRaw != 0)
                            {
                                ulong hu = (ulong)hRaw;
                                if (!_titleBigBaseline.Contains(hu))
                                {
                                    found = hu;
                                    fdesc = $"{ct}#@({r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}) h=0x{hu:X}";
                                    break;
                                }
                            }
                        }
                    }
                    // Only descend through anonymous layout wrappers (named HUD subtrees are never pages).
                    if (depth >= 3 || (depth > 0 && !anon)) continue;
                    IReadOnlyList<IUiControl>? kids = c.Children;
                    if (kids is null) continue;
                    int n = 0;
                    foreach (IUiControl k in kids)
                    {
                        if (k is null) continue;
                        if (++n > 120) break;
                        stack.Push((k, depth + 1));
                    }
                }
                catch (Exception) { }
            }
            _titleFastScanEverRan = true;
        }
        catch (Exception) { return; }

        if (found != 0)
        {
            if (_titleFastPageHandle == found)
            {
                _titleFastPageDesc = fdesc;
                _titleFastPendingHandle = 0;
            }
            else if (_titleFastPendingHandle == found)
            {
                _titleFastPageHandle = found;
                _titleFastPageDesc = fdesc;
                _titleFastPendingHandle = 0;
                try { ctx.Logger.Info("gm-bridge-panel title fast page: " + fdesc); } catch (Exception) { }
            }
            else
            {
                _titleFastPendingHandle = found;
                _titleFastPendingDesc = fdesc;
            }
        }
        else
        {
            _titleFastPendingHandle = 0;
            if (_titleFastPageHandle != 0)
            {
                _titleFastPageHandle = 0;
                _titleFastPageDesc = "";
                try { ctx.Logger.Info("gm-bridge-panel title fast page cleared"); } catch (Exception) { }
            }
        }
    }

    /// <summary>Fast area-priority probe (called every frame, throttled to ~140 ms), covers two cases:
    /// (1) NPC dialogue option rows are visible Frame#main_frame controls while the dialogue is open (seen
    /// in every historical in-dialogue UI snapshot and never in normal HUD snapshots), but they sit beyond
    /// the shallow BFS budget of the page probe; (2) large anonymous page hosts buried under named parents
    /// or deeper than the shallow probe can descend (e.g. the Kingsmarch town-management overview
    /// Frame@(-60,0) 2965x1600), found as any visible non-text anonymous control >=45%W x 40%H that is not
    /// in the clean-play baseline. Largest-first walk: <= 3000 nodes / 6 ms. Two consecutive hits latch,
    /// two clean passes clear (~0.3 s each way, inside the 0.5 s budget). Never throws.</summary>
    void TitleFastAreaScan(IClientContext ctx, long now)
    {
        if (_titleLastNpcScanMs != 0 && now - _titleLastNpcScanMs < 140) return;
        _titleLastNpcScanMs = now;
        bool chatFound = false;
        string chatDesc = "";
        ulong pageHandle = 0;
        string pageDesc = "";
        try
        {
            IUiControl? root = ctx.Game.Ui.GetRootControl();
            if (root is null) return;
            UiRect rr;
            try { rr = root.Rect; } catch (Exception) { return; }
            if (rr.Width <= 10f || rr.Height <= 10f) return;
            float maxW = rr.Width * 0.75f, maxH = rr.Height * 0.75f;
            float bigW = rr.Width * 0.45f, bigH = rr.Height * 0.40f;
            var pq = new PriorityQueue<(IUiControl Ctl, int Depth), float>(256);
            pq.Enqueue((root, 0), -1e12f);
            int visited = 0;
            long t0 = Environment.TickCount64;
            while (pq.Count > 0 && visited < 3000 && !chatFound && pageHandle == 0)
            {
                if ((visited & 31) == 0 && Environment.TickCount64 - t0 > 6) break;
                (IUiControl c, int depth) = pq.Dequeue();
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
                    ct = c.ControlType ?? "";
                }
                catch (Exception) { continue; }
                if (!vis) continue;
                string seg = path;
                int sl = seg.LastIndexOf('/');
                if (sl >= 0) seg = seg[(sl + 1)..];
                if ((id == "main_frame" || seg == "main_frame")
                    && r.Width >= 40f && r.Height >= 20f
                    && r.Width <= maxW && r.Height <= maxH)
                {
                    chatFound = true;
                    chatDesc = $"{ct}#{id}@({r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}) d={depth}";
                    break;
                }
                if (depth > 0 && _titleBigBaselineReady
                    && r.Width >= bigW && r.Height >= bigH
                    && r.Width < rr.Width * 8f && r.Height < rr.Height * 8f)
                {
                    string ctL = ct.ToLowerInvariant();
                    bool anon = id.Length == 0 && seg.Length == 0;
                    if (anon && ctL is not ("label" or "button" or "textbox" or "checkbox" or "combobox" or "scrollbar"))
                    {
                        long hRaw = 0;
                        try { hRaw = c.NativeHandle.ToInt64(); } catch (Exception) { }
                        if (hRaw != 0)
                        {
                            ulong hu = (ulong)hRaw;
                            if (!_titleBigBaseline.Contains(hu))
                            {
                                pageHandle = hu;
                                pageDesc = $"{ct}#@({r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}) d={depth} h=0x{hu:X}";
                                break;
                            }
                        }
                    }
                }
                if (depth >= 10 || ct == "Label") continue;
                IReadOnlyList<IUiControl>? kids;
                try { kids = c.Children; } catch (Exception) { continue; }
                if (kids is null) continue;
                int n = 0;
                foreach (IUiControl k in kids)
                {
                    if (k is null) continue;
                    if (++n > 160) break;
                    float prio = 1e9f;
                    try
                    {
                        if (k.Visible)
                        {
                            if ((k.ControlType ?? "") == "Label") continue;
                            UiRect kr = k.Rect;
                            float a = kr.Width * kr.Height;
                            prio = a > 0f ? -a : 1e8f;
                        }
                    }
                    catch (Exception) { }
                    pq.Enqueue((k, depth + 1), prio);
                }
            }
        }
        catch (Exception) { return; }

        if (chatFound)
        {
            _titleNpcChatMissStreak = 0;
            _titleNpcChatStreak++;
            if (_titleNpcChatStreak >= 2)
            {
                _titleNpcChatDesc = chatDesc;
                if (!_titleNpcChatOpen)
                {
                    _titleNpcChatOpen = true;
                    try { ctx.Logger.Info("gm-bridge-panel title fast npc: " + chatDesc); } catch (Exception) { }
                }
            }
        }
        else
        {
            _titleNpcChatStreak = 0;
            _titleNpcChatMissStreak++;
            if (_titleNpcChatMissStreak >= 2 && _titleNpcChatOpen)
            {
                _titleNpcChatOpen = false;
                _titleNpcChatDesc = "";
                try { ctx.Logger.Info("gm-bridge-panel title fast npc cleared"); } catch (Exception) { }
            }
        }

        if (_titleBigBaselineReady)
        {
            if (pageHandle != 0)
            {
                _titleDeepPageMiss = 0;
                if (_titleDeepPageHandle == pageHandle)
                {
                    _titleDeepPagePending = 0;
                    _titleDeepPageDesc = pageDesc;
                }
                else if (_titleDeepPagePending == pageHandle)
                {
                    _titleDeepPageHandle = pageHandle;
                    _titleDeepPageDesc = pageDesc;
                    _titleDeepPagePending = 0;
                    try { ctx.Logger.Info("gm-bridge-panel title fast deep page: " + pageDesc); } catch (Exception) { }
                }
                else
                {
                    _titleDeepPagePending = pageHandle;
                }
            }
            else
            {
                _titleDeepPagePending = 0;
                if (_titleDeepPageHandle != 0)
                {
                    _titleDeepPageMiss++;
                    if (_titleDeepPageMiss >= 2)
                    {
                        _titleDeepPageHandle = 0;
                        _titleDeepPageDesc = "";
                        _titleDeepPageMiss = 0;
                        try { ctx.Logger.Info("gm-bridge-panel title fast deep page cleared"); } catch (Exception) { }
                    }
                }
            }
        }
    }

    /// <summary>Bounded descendant check for a visible main_frame under one wrapped control (the raw
    /// NPCDialogueWindow object has only a tiny subtree, so this is cheap as a fallback). Never throws.</summary>
    static bool TitleSubtreeHasMainFrame(IUiControl root, out string desc)
    {
        desc = "";
        try
        {
            var stack = new Stack<(IUiControl Ctl, int Depth)>(16);
            stack.Push((root, 0));
            int visited = 0;
            while (stack.Count > 0 && visited < 300)
            {
                (IUiControl c, int depth) = stack.Pop();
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
                    ct = c.ControlType ?? "";
                }
                catch (Exception) { continue; }
                string seg = path;
                int sl = seg.LastIndexOf('/');
                if (sl >= 0) seg = seg[(sl + 1)..];
                // Only the option frame itself must be visible; descend even through a wrapper whose own
                // Visible flag does not track the dialogue state (observed on NPCDialogueWindow).
                if (vis && (id == "main_frame" || seg == "main_frame") && r.Width >= 24f && r.Height >= 16f)
                {
                    desc = $"{ct}#{id}@({r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0})";
                    return true;
                }
                if (depth >= 8) continue;
                IReadOnlyList<IUiControl>? kids;
                try { kids = c.Children; } catch (Exception) { continue; }
                if (kids is null) continue;
                int n = 0;
                foreach (IUiControl k in kids)
                {
                    if (k is null) continue;
                    if (++n > 100) break;
                    stack.Push((k, depth + 1));
                }
            }
        }
        catch (Exception) { }
        return false;
    }

    void TitlePageScan(IClientContext ctx, bool canLearn, out bool found, out bool conclusive, out string desc)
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
            // Start from the topmost UI ancestor: GetRootControl() is the gameplay/HUD root; full-screen pages
            // (shop, atlas map...) may live under sibling containers of an outer UI root instead of its tree.
            IUiControl top = root;
            string topChain = "";
            try
            {
                var chain = new List<string> { $"{root.ControlType}#{root.Id}" };
                for (int up = 0; up < 4; up++)
                {
                    IUiControl? par = top.Parent;
                    if (par is null) break;
                    top = par;
                    chain.Add($"{par.ControlType}#{par.Id}");
                }
                if (chain.Count > 1) topChain = string.Join(">", chain);
            }
            catch (Exception) { top = root; }
            float needW = 1200f, needH = 700f, rootArea = 1f;
            float bigW = 1100f, bigH = 640f;
            if (rr.Width > 10f && rr.Height > 10f)
            {
                needW = rr.Width * 0.55f;
                needH = rr.Height * 0.50f;
                bigW = rr.Width * 0.45f;
                bigH = rr.Height * 0.40f;
                rootArea = rr.Width * rr.Height;
            }
            long t0 = Environment.TickCount64;
            int visited = 0;
            bool cut = false;
            string hit = "";
            var seen = new List<string>(8);
            var bigSeen = new List<ulong>(48);
            ulong bigNew = 0;
            string bigNewDesc = "";
            var pq = new PriorityQueue<(IUiControl Ctl, int Depth, bool IsRoot), float>();
            pq.Enqueue((top, 0, true), -1e12f);
            while (pq.Count > 0 && !cut && hit.Length == 0)
            {
                (IUiControl c, int depth, bool isRoot) = pq.Dequeue();
                if (visited >= 8000) { cut = true; break; }
                if ((visited & 63) == 0 && Environment.TickCount64 - t0 > 8) { cut = true; break; }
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
                    ct = c.ControlType ?? "";
                }
                catch (Exception) { continue; }
                string pathSeg = path;
                int slash = pathSeg.LastIndexOf('/');
                if (slash >= 0) pathSeg = pathSeg[(slash + 1)..];
                string idL = id.ToLowerInvariant(), segL = pathSeg.ToLowerInvariant();
                // Permanent HUD overlays / managers (small or transparent full-screen widgets): never a page,
                // skip their subtrees.
                bool permanentOverlay = idL is "buff_display" or "minion_display" or "pvp_notification_manager" or "debuff_display" or "performance_overlay" or "edge_fade_overlay" or "foreground_overlay"
                    || segL is "buff_display" or "minion_display" or "pvp_notification_manager" or "debuff_display" or "performance_overlay" or "edge_fade_overlay" or "foreground_overlay";
                if (!isRoot && permanentOverlay) continue;
                // Wrapper containers themselves are never the page (only their children can be).
                bool wrapperSelf = idL is "root" or "hud" or "map_overlay" || segL is "root" or "hud" or "map_overlay";
                bool isPageContainer = idL is "client_area" or "pages_container" || segL is "client_area" or "pages_container";
                bool isNamedWindow = idL.EndsWith("_window", StringComparison.Ordinal) || segL.EndsWith("_window", StringComparison.Ordinal)
                    || idL.EndsWith("_screen", StringComparison.Ordinal) || segL.EndsWith("_screen", StringComparison.Ordinal)
                    || idL.Contains("atlas", StringComparison.Ordinal) || segL.Contains("atlas", StringComparison.Ordinal)
                    || idL.Contains("shop", StringComparison.Ordinal) || segL.Contains("shop", StringComparison.Ordinal)
                    || idL.Contains("store", StringComparison.Ordinal) || segL.Contains("store", StringComparison.Ordinal)
                    || idL.EndsWith("_page", StringComparison.Ordinal) || segL.EndsWith("_page", StringComparison.Ordinal)
                    || idL.StartsWith("page_", StringComparison.Ordinal) || segL.StartsWith("page_", StringComparison.Ordinal)
                    || idL.EndsWith("_panel", StringComparison.Ordinal) || segL.EndsWith("_panel", StringComparison.Ordinal)
                    || idL.StartsWith("panel_", StringComparison.Ordinal) || segL.StartsWith("panel_", StringComparison.Ordinal);
                bool large = vis && r.Width >= needW && r.Height >= needH && !wrapperSelf;
                if (large && (isPageContainer || isNamedWindow))
                {
                    hit = $"{ct}#{id}['{path}']@{r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}";
                    break;
                }
                if (vis && !isRoot && !wrapperSelf && !permanentOverlay && bigNew == 0 && !_titleFastScanEverRan
                    && r.Width >= bigW && r.Height >= bigH && r.Width < rr.Width * 8f && r.Height < rr.Height * 8f)
                {
                    string ctL = ct.ToLowerInvariant();
                    bool anon = idL.Length == 0 && segL.Length == 0;
                    bool plainType = ctL is not ("label" or "button" or "textbox" or "checkbox" or "combobox" or "scrollbar");
                    if (anon && plainType)
                    {
                        long hRaw = 0;
                        try { hRaw = c.NativeHandle.ToInt64(); } catch (Exception) { }
                        if (hRaw != 0)
                        {
                            ulong hu = (ulong)hRaw;
                            if (_titleBigBaselineReady && !_titleBigBaseline.Contains(hu))
                            {
                                bigNew = hu;
                                bigNewDesc = $"{ct}#@({r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}) h=0x{hu:X}";
                            }
                            else if (bigSeen.Count < 64) bigSeen.Add(hu);
                        }
                    }
                }
                if (vis && !isRoot && !wrapperSelf && !permanentOverlay && seen.Count < 10 && r.Width * r.Height >= rootArea * 0.10f)
                {
                    string label = idL.Length > 0 ? idL : segL;
                    string d0 = $"{ct}#{label}@{r.X:0},{r.Y:0} {r.Width:0}x{r.Height:0}";
                    if (!seen.Contains(d0)) seen.Add(d0);
                }
                if (depth >= 16) continue;
                IReadOnlyList<IUiControl>? kids;
                try { kids = c.Children; }
                catch (Exception) { continue; }
                if (kids is null) continue;
                int n = 0;
                foreach (IUiControl k in kids)
                {
                    if (k is null) continue;
                    if (++n > 200) break;
                    float prio = 1e9f; // unknown / invisible: lowest priority
                    try
                    {
                        if (k.Visible) { UiRect kr = k.Rect; float a = kr.Width * kr.Height; prio = a > 0f ? -a : 1e8f; }
                    }
                    catch (Exception) { }
                    pq.Enqueue((k, depth + 1, false), prio);
                }
            }
            bool pendingNew = false;
            if (hit.Length == 0 && bigNew != 0)
            {
                if (_titleBigPendingHandle == bigNew)
                {
                    hit = bigNewDesc;
                    _titleBigFoundHandle = bigNew;
                    _titleBigPendingHandle = 0;
                }
                else
                {
                    _titleBigPendingHandle = bigNew;
                    pendingNew = true;
                }
            }
            else if (bigNew == 0)
            {
                _titleBigPendingHandle = 0;
                _titleBigFoundHandle = 0;
            }
            if (hit.Length > 0) _titleBigPendingHandle = 0;
            // Clean gameplay walk: remember the handles of big anonymous controls that are normally visible
            // (HUD wrappers etc.) so pages opening later show up as new; only learn once baseline is ready.
            if (canLearn && !pendingNew && hit.Length == 0)
            {
                foreach (ulong hu in bigSeen) _titleBigBaseline.Add(hu);
                if (!_titleBigBaselineReady)
                {
                    _titleBigBaselineReady = true;
                    desc += $";bigBase={_titleBigBaseline.Count}";
                }
            }
            found = hit.Length > 0;
            conclusive = pendingNew ? false : (found || !cut || visited >= 6000);
            desc = $"vis={visited};{(found ? hit : "none")}{(cut && !found ? ";cut" : "")}"
                + (bigNew != 0 && !found ? $";bigNew={bigNewDesc}" : "")
                + (seen.Count > 0 && !found ? ";seen=" + string.Join("|", seen) : "") + desc;
            if (topChain.Length > 0 && !found) desc += ";top=" + topChain;
            if (!found)
            {
                // Visible native panel controls that are not ordinary HUD side panels (diagnostic only: shows
                // whether a page like the shop / atlas map registers as a GamePanel control while open).
                var pnl = new List<string>(4);
                try
                {
                    foreach (GamePanel gp in Enum.GetValues<GamePanel>())
                    {
                        if (gp is GamePanel.None or GamePanel.Hud or GamePanel.Minimap or GamePanel.LeftSide or GamePanel.RightSide) continue;
                        IUiControl? pc = ctx.Game.Screens.GetPanelControl(gp);
                        if (pc is null || !pc.Visible) continue;
                        UiRect pr = pc.Rect;
                        if (pr.Width < 600f || pr.Height < 400f) continue;
                        pnl.Add($"{gp}@{pr.X:0},{pr.Y:0} {pr.Width:0}x{pr.Height:0}");
                    }
                }
                catch (Exception) { }
                if (pnl.Count > 0) desc += ";pnl=" + string.Join("|", pnl);
                // Hovered control chain (diagnostic): reveals which UI tree / container hosts the page the
                // cursor is over, including trees that are not children of GetRootControl().
                try
                {
                    IUiControl? hv = ctx.Game.Hover?.HoveredControl;
                    var chain = new List<string>(4);
                    for (int i = 0; i < 4 && hv is not null; i++)
                    {
                        UiRect hr = hv.Rect;
                        chain.Add($"{hv.ControlType}#{hv.Id}[{hv.Path}]@{hr.X:0},{hr.Y:0} {hr.Width:0}x{hr.Height:0}");
                        hv = hv.Parent;
                    }
                    _titleHoverDesc = chain.Count > 0 ? string.Join(" > ", chain) : "";
                }
                catch (Exception) { _titleHoverDesc = ""; }
                // Known-vtable control pointers held by the UIManager (root+0x148): other UI roots (pages,
                // overlays...). Only pointers whose vtable matches a live control class ("Frame" etc.) are
                // wrapped/inspected, so reading them is safe; other struct pointers are only listed by offset.
                try
                {
                    IntPtr rootH = root.NativeHandle;
                    ulong rootVt = root.VtableAddress;
                    long bits = rootH.ToInt64();
                    if (bits > 0x10000 && bits < 0x7FFFFFFFFFFF && rootVt != 0)
                    {
                        var knownVt = new HashSet<ulong> { rootVt };
                        foreach (GamePanel gp0 in new[] { GamePanel.Hud, GamePanel.Minimap, GamePanel.Inventory, GamePanel.Stash, GamePanel.CharacterSheet, GamePanel.MapDevice, GamePanel.Cosmetics, GamePanel.PassiveTree, GamePanel.AtlasPassiveTree })
                        {
                            try
                            {
                                IUiControl? pc0 = ctx.Game.Screens.GetPanelControl(gp0);
                                if (pc0 is not null && pc0.VtableAddress != 0) knownVt.Add(pc0.VtableAddress);
                            }
                            catch (Exception) { }
                        }
                        IntPtr mgr = IntPtr.Zero;
                        if (!ctx.Raw.TryRead(rootH + 0x148, out mgr)) mgr = IntPtr.Zero;
                        long mbits = mgr.ToInt64();
                        if (mbits > 0x10000 && mbits < 0x7FFFFFFFFFFF)
                        {
                            var parts = new List<string>(8);
                            for (int off = 0; off < 0x800 && parts.Count < 10; off += 8)
                            {
                                if (!ctx.Raw.TryRead(mgr + off, out IntPtr cand) || cand == IntPtr.Zero) continue;
                                long cb = cand.ToInt64();
                                if (cb <= 0x10000 || cb >= 0x7FFFFFFFFFFF || cand == rootH) continue;
                                if (!ctx.Raw.TryRead(cand, out ulong cvt) || cvt == 0) continue;
                                if (knownVt.Contains(cvt))
                                {
                                    try
                                    {
                                        IUiControl? cc = ctx.Game.Ui.WrapControl(cand);
                                        if (cc is null) continue;
                                        UiRect cr = cc.Rect;
                                        if (cr.Width < 300f || cr.Height < 200f) continue;
                                        parts.Add($"0x{off:X}:{cc.ControlType}#{cc.Id}[{cc.Path}]@{cr.X:0},{cr.Y:0} {cr.Width:0}x{cr.Height:0} vis={cc.Visible}");
                                    }
                                    catch (Exception) { }
                                }
                                else if ((cvt >> 32) == (rootVt >> 32))
                                {
                                    string u = $"0x{off:X}:vt=0x{cvt:X}";
                                    if (!parts.Contains(u)) parts.Add(u);
                                }
                            }
                            if (parts.Count > 0) desc += ";mgr=" + string.Join("|", parts);
                        }
                    }
                }
                catch (Exception) { }
            }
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

    /// <summary>Directory holding title images (supported GIF/PNG/JPG/JPEG files are offered in the picker).
    /// Lives in the mod data directory (Client/Mods/.data/&lt;id&gt;/gif), which survives mod upgrades/reinstalls,
    /// so user-added images are never wiped by a new release; falls back to the mod directory only when the
    /// host exposes no data directory.</summary>
    string TitleGifDirectory(IClientContext ctx)
    {
        string root = ctx.ModDataDirectory;
        if (string.IsNullOrWhiteSpace(root)) root = ctx.ModDirectory;
        return Path.Combine(root, "gif");
    }

    bool _titleGifMigrated;

    /// <summary>Copies title images left in legacy locations (the old gif/ folder beside the panel DLL and mod
    /// backups under Mods/.replaced/) into the persistent data gif/ folder after an upgrade. Existing files in
    /// the data folder are never overwritten and nothing is deleted from the legacy folders.</summary>
    void MigrateLegacyTitleGifs(IClientContext ctx)
    {
        if (_titleGifMigrated) return;
        _titleGifMigrated = true;
        try
        {
            string target = TitleGifDirectory(ctx);
            Directory.CreateDirectory(target);
            var sources = new List<string>();
            sources.Add(Path.Combine(ctx.ModDirectory, "gif"));
            try
            {
                string modDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ctx.ModDirectory));
                string modsRoot = Path.GetDirectoryName(modDir) ?? "";
                string modFolder = Path.GetFileName(modDir);
                string replacedRoot = modsRoot.Length > 0 ? Path.Combine(modsRoot, ".replaced") : "";
                if (replacedRoot.Length > 0 && Directory.Exists(replacedRoot))
                {
                    foreach (string stamp in Directory.GetDirectories(replacedRoot))
                    {
                        sources.Add(Path.Combine(stamp, "gif"));
                        if (modFolder.Length > 0) sources.Add(Path.Combine(stamp, modFolder, "gif"));
                        foreach (string inner in Directory.GetDirectories(stamp))
                            sources.Add(Path.Combine(inner, "gif"));
                    }
                }
            }
            catch (Exception) { }
            int copied = 0;
            foreach (string src in sources)
            {
                if (string.IsNullOrEmpty(src) || !Directory.Exists(src)) continue;
                if (string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(src)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(target)), StringComparison.OrdinalIgnoreCase)) continue;
                foreach (string file in Directory.GetFiles(src, "*", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        if (!RasterImageDecoder.IsSupportedExtension(file)) continue;
                        string name = Path.GetFileName(file);
                        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
                        string dest = Path.Combine(target, name);
                        if (File.Exists(dest)) continue;
                        File.Copy(file, dest, overwrite: false);
                        copied++;
                    }
                    catch (Exception) { }
                }
            }
            if (copied > 0)
                ctx.Logger.Info($"gm-bridge-panel title GIF migrate: copied {copied} image(s) into {target}");
        }
        catch (Exception ex)
        {
            try { ctx.Logger.Info("gm-bridge-panel title GIF migrate failed: " + ex.Message); } catch (Exception) { }
        }
    }

    /// <summary>Logical name prefix of the stock GIF titles embedded into the panel DLL at build time
    /// (one EmbeddedResource per file in the source gif/ folder, named "<prefix><file name>").</summary>
    const string StockGifResourcePrefix = "gm-bridge-panel.gif.";

    /// <summary>Writes the bundled stock GIF titles into the gif/ folder when missing, so the release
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
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly))
            {
                if (!RasterImageDecoder.IsSupportedExtension(f)) continue;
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
            bool rawTalk = false;
            string rawTalkDesc = "";
            try
            {
                IntPtr bp = _titleHudEventPtr;
                if (bp != IntPtr.Zero && ctx.Addresses.TryGetOffset("ui.ingame_ui.npc_dialogue", out uint npcOff))
                {
                    IntPtr win = IntPtr.Zero;
                    if (!ctx.Raw.TryRead(bp + (nint)npcOff, out win)) win = IntPtr.Zero;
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
                                rawTalk = TitleSubtreeHasMainFrame(nc, out rawTalkDesc);
                            }
                        }
                        catch (Exception) { }
                        _titleRawProbe = $"win=0x{win.ToInt64():X};npVt={isNpcVt};vis={wvis};flags=0x{fl:X};{ww:0}x{wh:0};{kidInfo}" + (rawTalk ? ";talk=" + rawTalkDesc : "");
                        rawVisible = isNpcVt && wvis && ww >= 150f && wh >= 80f;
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
            _titleNpcRawTalkVisible = rawTalk;
            _titleNpcRawTalkDesc = rawTalkDesc;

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
                    IntPtr mgr = IntPtr.Zero;
                    if (!ctx.Raw.TryRead(rootH + 0x148, out mgr)) mgr = IntPtr.Zero;
                    long mgrBits = mgr.ToInt64();
                    mdesc += $";mgr=0x{mgrBits:X}";
                    if (mgrBits > 0x10000 && mgrBits < 0x7FFFFFFFFFFF)
                    {
                        IntPtr modal = IntPtr.Zero;
                        if (!ctx.Raw.TryRead(mgr + 0x278, out modal)) modal = IntPtr.Zero;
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
            if (nowGate - _titleLastPageScanMs > 700)
            {
                _titleLastPageScanMs = nowGate;
                bool canLearn = pre == PreGameScreen.InGame && connected
                    && _titleHudCacheHasCtl && _titleHudCacheCtlVis
                    && !_titleAreaLoading && !_titleInTransition && !_titleModalOpen
                    && (panels & TitleBlockingPanels) == 0;
                TitlePageScan(ctx, canLearn, out bool pageFound, out bool pageConclusive, out string pageDesc);
                _titleFullscreenDesc = pageDesc;
                if (pageFound) _titleFullscreenPage = true;
                else if (pageConclusive) _titleFullscreenPage = false;
                bool interesting = pageFound || pageDesc.Contains("bigNew=", StringComparison.Ordinal) || pageDesc.Contains("bigBase=", StringComparison.Ordinal)
                    || pageDesc.Contains("seen=", StringComparison.Ordinal) || pageDesc.Contains(";mgr=", StringComparison.Ordinal)
                    || pageDesc.Contains(";pnl=", StringComparison.Ordinal) || pageDesc.Contains(";top=", StringComparison.Ordinal);
                string pageLog = interesting ? pageDesc : "";
                if (pageLog.Length > 0 && pageLog != _titlePageLastLog)
                {
                    _titlePageLastLog = pageLog;
                    try { ctx.Logger.Info("gm-bridge-panel title page: " + pageLog); } catch (Exception) { }
                }
                if (!pageFound && _titleHoverDesc.Length > 0 && _titleHoverDesc != _titleHoverLogged && nowGate - _titleHoverLoggedAt > 2500)
                {
                    _titleHoverLogged = _titleHoverDesc;
                    _titleHoverLoggedAt = nowGate;
                    try { ctx.Logger.Info("gm-bridge-panel title hover: " + _titleHoverDesc); } catch (Exception) { }
                }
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

        TitleFastPageScan(ctx, nowGate);
        TitleFastAreaScan(ctx, nowGate);
        bool fastPage = _titleFastPageHandle != 0;
        bool deepPage = _titleDeepPageHandle != 0;
        bool fullPageNow = _titleFullscreenPage || fastPage || deepPage;
        string fullPageDesc = fastPage ? _titleFastPageDesc : deepPage ? _titleDeepPageDesc : _titleFullscreenDesc;

        long loadingAge = _titleAreaLoadingAt > 0 ? nowGate - _titleAreaLoadingAt : 0;
        bool areaLoading = _titleAreaLoading && loadingAge >= 0 && loadingAge < 30000;
        bool npcHookBlocked = _titleNpcHookSeen && _titleNpcHookVisible;

        string hiddenReason = (panels & TitleBlockingPanels) != 0 ? $"system panel open ({DescribePanels(panels)})"
            : (_titleNpcOpen || _titleNpcCtlVisible) ? "npc dialogue panel open"
            : npcHookBlocked ? $"npc dialogue (SetVisible hook ptr=0x{_titleNpcHookPtr:X})"
            : _titleNpcRawVisible ? $"npc dialogue window ({_titleRawProbe})"
            : _titleNpcChatOpen ? $"npc chat window ({_titleNpcChatDesc})"
            : _titleNpcRawTalkVisible ? $"npc chat window (raw {_titleNpcRawTalkDesc})"
            : _titleModalOpen ? $"modal window ({_titleModalDesc})"
            : fullPageNow ? $"full-screen page ({fullPageDesc})"
            : areaLoading ? "native loading screen (AreaLoadingState)"
            : connDown ? "not connected to instance (loading / transition)"
            : !hudVisible ? "hud hidden (full-screen screen / loading)"
            : _titleInTransition ? "area transition / loading screen"
            : "";

        WorldEntitySnapshot? player = null;
        try { player = ctx.Game.World.GetLocalPlayer(); }
        catch (Exception) { }

        string stateKey = $"pre={pre};conn={connected};panels={panels};hudCtl={(hudHasCtl ? (hudCtlVisible ? "vis" : "hidden") : "null")};npcOpen={_titleNpcOpen};npcCtlVis={_titleNpcCtlVisible};rawNpcVis={_titleNpcRawVisible};npcChat={_titleNpcChatOpen};rawTalk={_titleNpcRawTalkVisible};deepPage={deepPage};hookSeen={_titleNpcHookSeen};hookVis={_titleNpcHookVisible};modal={_titleModalOpen};fullPage={fullPageNow};trans={_titleInTransition};loading={_titleAreaLoading};area={areaId};player={(player is null ? "null" : player.IsAlive ? "alive" : "dead")};hidden={hiddenReason}";
        if (stateKey != _titleLastStateKey || nowGate - _titleLastStateLogMs > 30000)
        {
            _titleLastStateKey = stateKey;
            _titleLastStateLogMs = nowGate;
            try
            {
                ctx.Logger.Info("gm-bridge-panel title state: " + stateKey + ";raw=" + _titleRawProbe + ";page=" + fullPageDesc + ";modal=" + _titleModalDesc);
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
        // 基准锚点（不含偏移）：贴合时是头顶投影/血量条上沿，旧式是脚底投影；文字与图片再各自加自己的 XY 偏移。
        float baseX = feetX;
        float baseY = feetY;
        bool bottomAnchored = false;
        float barScreenY = feetY;

        long now = Environment.TickCount64;
        // ── Live camera / zoom readout ────────────────────────────────────────────────────────────
        // CameraState exposes the stock mouse-wheel zoom (ZoomTarget eased into Zoom) and the per-mod zoom
        // override that client zoom mods set (ZoomOverride >= 0, stock = -1; SetOverrides can also move the
        // camera). We never assume a stock zoom curve: anchoring always projects the bar world point through
        // the live camera, so any wheel or zoom-mod camera change keeps tracking. The readout is for logging.
        if (now - _titleLastCamMs >= 200)
        {
            _titleLastCamMs = now;
            try
            {
                CameraState cs = ctx.Game.Camera.GetState();
                _titleCamValid = cs.IsValid;
                if (cs.IsValid)
                {
                    _titleCamZoom = cs.Zoom;
                    _titleCamZoomTarget = cs.ZoomTarget;
                    _titleCamZoomOverride = cs.ZoomOverride;
                    _titleCamPosX = cs.Position.X; _titleCamPosY = cs.Position.Y; _titleCamPosZ = cs.Position.Z;
                    _titleCamTgtX = cs.Target.X; _titleCamTgtY = cs.Target.Y; _titleCamTgtZ = cs.Target.Z;
                }
            }
            catch (Exception) { _titleCamValid = false; }
        }
        // Character height from the live Render bounding-box extent (half-height in Z; live player = 95.73 ->
        // 191.5 world units tall). The overhead mini life bar is a fixed-pixel widget whose CENTRE sits on
        // the projected head top, so its top edge is TitleLifeBarHalfPx (10 px) higher; that edge is the anchor.
        if (now - _titleLastExtraMs >= 500)
        {
            _titleLastExtraMs = now;
            try
            {
                if (ctx.Game.World.GetEntityExtra(p.EntityId) is { } ex)
                {
                    _titleExtraBoundsX = ex.BoundsX;
                    _titleExtraBoundsY = ex.BoundsY;
                    _titleExtraBoundsZ = ex.BoundsZ;
                    float h = ex.BoundsZ > 1f && ex.BoundsZ < 1000f ? ex.BoundsZ * 2f : 0f;
                    _titleHeadWorldH = h > 30f ? h : TitleFallbackHeadWorldHeight;
                }
            }
            catch (Exception) { }
        }
        float headH = _titleHeadWorldH > 0f ? _titleHeadWorldH : TitleFallbackHeadWorldHeight;
        // Vertical px-per-world at the feet for diagnostics (1080p-normalised).
        float upPx1080 = 0f;
        if (ctx.Game.Camera.TryWorldToScreen(pos.X, pos.Y, pos.Z - 1f, out float upX, out float upY))
        {
            float dux = upX - feetX, duy = upY - feetY;
            upPx1080 = (float)Math.Sqrt(dux * dux + duy * duy) / Math.Max(0.01f, resScale);
        }
        _titleUpPx1080 = upPx1080;
        if (_titleCamValid)
        {
            float ddx = _titleCamPosX - _titleCamTgtX, ddy = _titleCamPosY - _titleCamTgtY, ddz = _titleCamPosZ - _titleCamTgtZ;
            _titleCamDist = (float)Math.Sqrt(ddx * ddx + ddy * ddy + ddz * ddz);
        }

        if (_titleAnchorBar)
        {
            float headX = float.NaN, headY = float.NaN;
            if (ctx.Game.Camera.TryWorldToScreen(pos.X, pos.Y, pos.Z - headH, out float hx, out float hy)
                && !float.IsNaN(hx) && !float.IsNaN(hy) && !float.IsInfinity(hx) && !float.IsInfinity(hy))
            {
                headX = hx;
                headY = hy;
                // The life bar is centred on the head-top projection: its top edge is half a bar (~10 px at
                // 1080p). Standard puts the title's bottom edge 13 px above that top edge (headY - 23 px);
                // +OffsetYPx raises it further, negative lets it come closer/overlap the bar.
                float barTopY = headY - TitleStandardLiftPx * resScale;
                barScreenY = barTopY;
                baseX = headX;
                baseY = barTopY;
                bottomAnchored = true;
            }
        }
        // 文字与图片各自独立的 XY 偏移（1080p 像素 × 分辨率比例）：X 正值向右；Y 正值向上（抬高）。
        // 文字基准 = 文字底边（bar 模式）/ 文字中心（旧式）；图片基准 = 图片可见底边（bar）/ 图片中心（旧式）。
        float textAnchorX = baseX + _titleTextOffsetXPx * resScale;
        float textAnchorY = baseY - _titleTextOffsetYPx * resScale;
        float imgAnchorX = baseX + _titleImageOffsetXPx * resScale;
        float imgAnchorY = baseY - _titleImageOffsetYPx * resScale;
        // 日志里沿用 draw= 报文字锚点；img= 报图片锚点。
        float sx = textAnchorX, sy = textAnchorY;

        if (now - _titleLastLogMs > 5000)
        {
            _titleLastLogMs = now;
            try
            {
                float pxPerWorld = 0f;
                if (ctx.Game.Camera.TryWorldToScreen(pos.X + 1f, pos.Y, pos.Z, out float ux, out float uy))
                    pxPerWorld = (float)Math.Sqrt((ux - feetX) * (ux - feetX) + (uy - feetY) * (uy - feetY));
                ctx.Logger.Info($"gm-bridge-panel title: feet=({feetX:0},{feetY:0}) draw=({sx:0},{sy:0}) bottomAnchor={bottomAnchored} anchorBar={_titleAnchorBar} barY={barScreenY:0} headH={headH:0.#} extraBounds=({_titleExtraBoundsX:0.00},{_titleExtraBoundsY:0.00},{_titleExtraBoundsZ:0.00}) offsetPx=(text {_titleTextOffsetXPx:0},{_titleTextOffsetYPx:0}; img {_titleImageOffsetXPx:0},{_titleImageOffsetYPx:0}) img=({imgAnchorX:0},{imgAnchorY:0}) resScale={resScale:0.##} zoom={_titleCamZoom:0.###} zoomTarget={_titleCamZoomTarget:0.###} zoomOverride={_titleCamZoomOverride:0.###} upPx1080={_titleUpPx1080:0.###} camDist={_titleCamDist:0.#} pxPerWorld={pxPerWorld:0.0} pos=({pos.X:0.0},{pos.Y:0.0},{pos.Z:0.0}) display={ui.State.DisplayWidth}x{ui.State.DisplayHeight} scale={ui.Scale:0.##} panels={DescribePanels(panels)} hudVisible={hudVisible} conn={connected} area={areaId}");
            }
            catch (Exception) { }
        }
        // Log wheel-zoom / zoom-mod changes (CameraState) so live runs can confirm the readout follows them.
        if (Math.Abs(_titleCamZoomTarget - _titleLastLoggedZoomTarget) > 0.02f
            || Math.Abs(_titleCamZoom - _titleLastLoggedZoom) > 0.02f
            || Math.Abs(_titleCamZoomOverride - _titleLastLoggedZoomOverride) > 0.02f)
        {
            _titleLastLoggedZoomTarget = _titleCamZoomTarget;
            _titleLastLoggedZoom = _titleCamZoom;
            _titleLastLoggedZoomOverride = _titleCamZoomOverride;
            try
            {
                ctx.Logger.Info($"gm-bridge-panel title zoom: current={_titleCamZoom:0.###} target={_titleCamZoomTarget:0.###} override={_titleCamZoomOverride:0.###} upPx1080={_titleUpPx1080:0.###} camDist={_titleCamDist:0.#} headH={headH:0.#} barY={barScreenY:0} draw=({sx:0},{sy:0}) bottomAnchor={bottomAnchored}");
            }
            catch (Exception) { }
        }

        float basePx = Math.Max(1f, 17f * FontScale);
        float rel = Math.Max(0.1f, _titleSize / basePx);
        bool templateMode = _titleTplEnable && _titleShowTemplate;
        bool showText = !templateMode && _titleShowText && text.Length > 0;
        float tw = 0f, th = 0f;
        if (showText)
        {
            OverlayVec2 ts = ui.CalcTextSize(text, 0f);
            tw = ts.X * rel;
            th = ts.Y * rel;
            // 长文字称号：超过屏幕宽度时自动等比缩小显示（不改保存的字号），避免左右出屏
            float maxW = Math.Max(120f, ui.State.DisplayWidth - 24f * resScale);
            if (tw > maxW && tw > 0f)
            {
                float shrink = maxW / tw;
                tw *= shrink;
                th *= shrink;
                rel *= shrink;
            }
        }

        bool hasGif = false;
        OverlayTextureHandle tex = default;
        float gw = 0f, gh = 0f, gu0 = 0f, gv0 = 0f, gu1 = 1f, gv1 = 1f, gifBottomFrac = 1f;
        if (!templateMode && _titleShowGif && _titleGif is { } gif && gif.Frames.Count > 0)
            hasGif = TryPrepareTitleGifFrame(ctx, gif, _titleGifAnimStartMs, now, out tex, out gw, out gh, out gu0, out gv0, out gu1, out gv1, out gifBottomFrac);

        bool hasTemplate = false;
        OverlayTextureHandle tplTex = default;
        float tplW = 0f, tplH = 0f, tplU0 = 0f, tplV0 = 0f, tplU1 = 1f, tplV1 = 1f, tplBottomFrac = 1f;
        if (templateMode)
        {
            EnsureTitleTemplateGifLoaded(ctx);
            if (_titleTplGif is { } tplGif && tplGif.Frames.Count > 0)
                hasTemplate = TryPrepareTitleGifFrame(ctx, tplGif, _titleTplAnimStartMs, now, out tplTex, out tplW, out tplH, out tplU0, out tplV0, out tplU1, out tplV1, out tplBottomFrac);
        }

        if (!hasGif && !showText && !hasTemplate) return;
        byte alphaByte = (byte)Math.Clamp((int)Math.Round(_titleOpacity * 255f), 13, 255);
        try
        {
            ui.BeginScreenDraw(OverlayDrawLayer.Foreground);
            try
            {
                if (hasTemplate && _titleTplGif is { } tplGif)
                {
                    // 模板背景（图片）按图片偏移移动；模板文字在框内的偏移仍由模板文字 X/Y 偏移控制。
                    float gx = imgAnchorX - tplW * 0.5f;
                    float gy = bottomAnchored ? imgAnchorY - tplH * tplBottomFrac : imgAnchorY - tplH * 0.5f;
                    ui.DrawImage(tplTex, gx, gy, gx + tplW, gy + tplH, DpsRgba(1f, 1f, 1f, alphaByte), tplU0, tplV0, tplU1, tplV1);
                    DrawTitleTemplateText(ui, ctx, tplGif, gx, gy, tplW, tplH, tplU0, tplV0, tplU1, tplV1, resScale, alphaByte);
                }
                else
                {
                    if (hasGif)
                    {
                        float gx = imgAnchorX - gw * 0.5f;
                        // 图片用自己的图片偏移（imgAnchorY）；同显时默认贴在文字上方 2px（按文字标准位置算，
                        // 不随文字偏移移动，文字与图片各自独立可调）；旧式模式保持中心锚定。
                        float gy;
                        if (bottomAnchored)
                            gy = (showText ? imgAnchorY - th + 2f : imgAnchorY) - gh * gifBottomFrac;
                        else if (showText)
                            gy = imgAnchorY - th * 0.5f + 2f - gh * gifBottomFrac;
                        else
                            gy = imgAnchorY - gh * 0.5f;
                        ui.DrawImage(tex, gx, gy, gx + gw, gy + gh, DpsRgba(1f, 1f, 1f, alphaByte), gu0, gv0, gu1, gv1);
                    }
                    if (showText)
                    {
                        float x = textAnchorX - tw * 0.5f;
                        float y = bottomAnchored ? textAnchorY - th : textAnchorY - th * 0.5f;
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

    /// <summary>称号文字粘贴：保留长文字里的空格（压缩连续空白/换行），去掉控制字符，最长 200 字（与输入框一致）。
    /// 普通称号文字是自由文本，不用搜索框的 PowerShell-query 清洗以免长句被截断或空格被折叠。</summary>
    bool PasteTitleButton(IOverlayDraw ui, IClientContext ctx, string id, ref string target, int maxLength)
    {
        if (!ui.SmallButton("粘贴##" + id)) return false;
        string raw;
        try { raw = ctx.Game.Clipboard?.GetText() ?? ""; }
        catch (Exception ex)
        {
            Notify("读取剪贴板失败：" + ex.Message, OverlayColors.Bad);
            return false;
        }
        var sb = new StringBuilder(Math.Min(raw.Length, maxLength));
        foreach (char c in raw)
        {
            if (c is '\r' or '\n' or '\t')
            {
                if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
                continue;
            }
            if (char.IsControl(c)) continue;
            sb.Append(c);
            if (sb.Length >= maxLength) break;
        }
        string text = sb.ToString().Trim();
        if (text.Length == 0)
        {
            Notify("剪贴板里没有文字：先复制称号文字再点「粘贴」", OverlayColors.Warn);
            return false;
        }
        if (string.Equals(target, text, StringComparison.Ordinal)) return false;
        target = text;
        return true;
    }

    // ────────────────────────────── page UI ──────────────────────────────

    void DrawTitlePage(IOverlayDraw ui, IClientContext ctx)
    {
        float scale = LayoutScale(ui);
        ui.SeparatorText("称号");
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
                    : _titleNpcChatOpen || _titleNpcRawTalkVisible ? "NPC对话"
                    : _titleModalOpen || _titleFullscreenPage || _titleFastPageHandle != 0 || _titleDeepPageHandle != 0 ? "全屏界面"
                    : _titleAreaLoading ? "加载界面"
                    : connDown ? "未连接（加载/切换区域）"
                    : _titleInTransition ? "区域切换中"
                    : "";
                ui.TextColored(why.Length > 0 ? OverlayColors.Warn : OverlayColors.Muted,
                    why.Length > 0 ? $"称号已隐藏（{why}）" : "称号可显示");
            }
        }
        catch (Exception) { }

        ui.Spacing();
        ui.SeparatorText("称号方案（普通称号 / 模板称号）");
        bool showTextCb = _titleShowText;
        if (ui.Checkbox("显示文字称号（普通）##title_show_text", ref showTextCb))
        {
            _titleShowText = showTextCb;
            if (showTextCb && _titleShowTemplate)
            {
                _titleShowTemplate = false;
                DisposeTitleTemplate(ctx, destroyFont: false);
            }
            SavePanelSettings();
        }
        ui.SameLine(0f, 10f);
        bool showGifCb = _titleShowGif;
        if (ui.Checkbox("显示 GIF 称号（普通）##title_show_gif", ref showGifCb))
        {
            _titleShowGif = showGifCb;
            if (showGifCb && _titleShowTemplate)
            {
                _titleShowTemplate = false;
                DisposeTitleTemplate(ctx, destroyFont: false);
            }
            SavePanelSettings();
        }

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
            hint: "输入称号文字（中文可复制后点右侧粘贴按钮，支持长文字）", maxLength: 200);
        if (tr.Changed) SavePanelSettings();
        ui.SameLine(0f, 6f);
        if (PasteTitleButton(ui, ctx, "title_text_paste", ref _titleText, 200)) SavePanelSettings();
        ui.SameLine(0f, 8f);
        ui.TextWrapped("最多 200 字（过长自动缩小显示），可点「粘贴」贴入长文字称号", OverlayColors.Muted);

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
        ui.TextWrapped("字号相对角色头顶投影点", OverlayColors.Muted);

        ui.Text("称号透明度");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(200f * scale);
        float opPct = _titleOpacity * 100f;
        bool opChanged = ui.SliderFloat("##title_opacity", ref opPct, 5f, 100f, "%.0f%%");
        if (opChanged) _titleOpacity = Math.Clamp(opPct / 100f, 0.05f, 1f);
        if (opChanged && !ui.IsItemActive()) SavePanelSettings();
        ui.SameLine(0f, 8f);
        ui.TextWrapped("文字与 GIF 称号统一调节", OverlayColors.Muted);

        ui.Spacing();
        ui.SeparatorText(_titleAnchorBar ? "位置（贴合人物血量条；可微调）" : "位置偏移（旧式固定屏幕像素，1080p 基准）");
        ui.Spacing();
        bool abCb = _titleAnchorBar;
        if (ui.Checkbox("贴合人物血量条（实时相机投影，支持滚轮与缩放模组）##title_anchor_bar", ref abCb))
        {
            _titleAnchorBar = abCb;
            _titleLastLoggedZoomTarget = -1f;
            SavePanelSettings();
            Notify(_titleAnchorBar ? "已贴合人物血量条：称号底边按角色头顶世界坐标实时投影，任意缩放自动保持" : "已切换为旧式固定屏幕像素偏移", OverlayColors.Ok);
        }
        ui.Text(_titleAnchorBar ? "文字竖直微调 Y（相对血量条上沿）" : "文字竖直偏移 Y");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(260f * scale);
        float textOffY = _titleTextOffsetYPx;
        bool textOffChanged = ui.SliderFloat("##title_text_offset_y", ref textOffY, -300f, 600f, "%.0f px");
        if (textOffChanged) _titleTextOffsetYPx = textOffY;
        ui.SameLine(0f, 6f);
        ui.SetNextItemWidth(90f * scale);
        if (ui.InputFloat("##title_text_offset_y_num", ref textOffY, 1f, 10f, "%.0f", OverlayInputTextFlags.None))
        {
            _titleTextOffsetYPx = Math.Clamp(textOffY, -300f, 600f);
            textOffChanged = true;
        }
        if (textOffChanged && !ui.IsItemActive()) SavePanelSettings();

        ui.Text("文字水平偏移 X");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(260f * scale);
        float textOffX = _titleTextOffsetXPx;
        bool textOffXChanged = ui.SliderFloat("##title_text_offset_x", ref textOffX, -800f, 800f, "%.0f px");
        if (textOffXChanged) _titleTextOffsetXPx = textOffX;
        ui.SameLine(0f, 6f);
        ui.SetNextItemWidth(90f * scale);
        if (ui.InputFloat("##title_text_offset_x_num", ref textOffX, 1f, 10f, "%.0f", OverlayInputTextFlags.None))
        {
            _titleTextOffsetXPx = Math.Clamp(textOffX, -800f, 800f);
            textOffXChanged = true;
        }
        if (textOffXChanged && !ui.IsItemActive()) SavePanelSettings();
        ui.SameLine(0f, 8f);
        if (ui.SmallButton("重置文字位置##title_text_offset_reset"))
        {
            _titleTextOffsetXPx = 0f;
            _titleTextOffsetYPx = 0f;
            SavePanelSettings();
            Notify("文字位置已重置", OverlayColors.Ok);
        }

        ui.Spacing();
        ui.Text("图片位置（GIF / PNG / JPG 与模板背景）");
        ui.Spacing();
        ui.Text(_titleAnchorBar ? "图片竖直微调 Y（相对血量条上沿；与文字同显时默认在文字上方 2px）" : "图片竖直偏移 Y");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(260f * scale);
        float imageOffY = _titleImageOffsetYPx;
        bool imageOffChanged = ui.SliderFloat("##title_image_offset_y", ref imageOffY, -300f, 600f, "%.0f px");
        if (imageOffChanged) _titleImageOffsetYPx = imageOffY;
        ui.SameLine(0f, 6f);
        ui.SetNextItemWidth(90f * scale);
        if (ui.InputFloat("##title_image_offset_y_num", ref imageOffY, 1f, 10f, "%.0f", OverlayInputTextFlags.None))
        {
            _titleImageOffsetYPx = Math.Clamp(imageOffY, -300f, 600f);
            imageOffChanged = true;
        }
        if (imageOffChanged && !ui.IsItemActive()) SavePanelSettings();

        ui.Text("图片水平偏移 X");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(260f * scale);
        float imageOffX = _titleImageOffsetXPx;
        bool imageOffXChanged = ui.SliderFloat("##title_image_offset_x", ref imageOffX, -800f, 800f, "%.0f px");
        if (imageOffXChanged) _titleImageOffsetXPx = imageOffX;
        ui.SameLine(0f, 6f);
        ui.SetNextItemWidth(90f * scale);
        if (ui.InputFloat("##title_image_offset_x_num", ref imageOffX, 1f, 10f, "%.0f", OverlayInputTextFlags.None))
        {
            _titleImageOffsetXPx = Math.Clamp(imageOffX, -800f, 800f);
            imageOffXChanged = true;
        }
        if (imageOffXChanged && !ui.IsItemActive()) SavePanelSettings();
        ui.SameLine(0f, 8f);
        if (ui.SmallButton("重置图片位置##title_image_offset_reset"))
        {
            _titleImageOffsetXPx = 0f;
            _titleImageOffsetYPx = 0f;
            SavePanelSettings();
            Notify("图片位置已重置", OverlayColors.Ok);
        }

        ui.TextWrapped("文字与图片的 XY 偏移互相独立（1080p 像素）：Y 正值向上、负值向下；X 正值向右、负值向左。", OverlayColors.Muted);

        ui.Spacing();
        ui.SeparatorText("称号图片（GIF 动画 / PNG / JPG / JPEG 静态）");
        ui.Spacing();
        string gifDir = TitleGifDirectory(ctx);
        ui.TextWrapped("把 .gif / .png / .jpg / .jpeg 图片放进数据目录的 gif 文件夹（升级不会清空），点「读取 GIF 列表」后从列表里选择（已内置 7 张 GIF，含 2 张模板背景，首次启动自动放入）：", OverlayColors.Muted);
        ui.TextWrapped("存放路径：" + gifDir);
        ui.SameLine(0f, 8f);
        ui.CopyButton("复制路径##title_gif_dir_copy", gifDir);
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
                ui.TextWrapped("gif 文件夹里还没有支持的图片（.gif / .png / .jpg / .jpeg）。把文件放进去后点「刷新列表」。", OverlayColors.Muted);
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
                        Notify("已选择称号图片：" + gname, OverlayColors.Ok);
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

        bool normCb = _titleGifNormalize;
        if (ui.Checkbox("统一按可见内容约束大小（忽略透明留白，切换 GIF 高度一致）##title_gif_normalize", ref normCb))
        {
            _titleGifNormalize = normCb;
            SavePanelSettings();
        }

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
            if (mwChanged && !ui.IsItemActive()) SavePanelSettings();
        }

        ui.Spacing();
        ui.SeparatorText("模板样式称号（GIF 动态背景 + 可编辑艺术字）");
        ui.Spacing();
        bool tplEnable = _titleTplEnable;
        if (ui.Checkbox("启用模板样式称号（测试阶段）##title_tpl_enable", ref tplEnable))
        {
            _titleTplEnable = tplEnable;
            if (!tplEnable) DisposeTitleTemplate(ctx, destroyFont: false);
            SavePanelSettings();
        }
        ui.TextWrapped("测试阶段，效果不完美，默认关闭；打开后可像现在一样继续编辑模板样式称号。", OverlayColors.Muted);
        if (_titleTplEnable)
        {
        ui.Spacing();
        bool tplCb = _titleShowTemplate;
        if (ui.Checkbox("显示模板称号##title_show_template", ref tplCb))
        {
            _titleShowTemplate = tplCb;
            if (tplCb)
            {
                _titleShowText = false;
                _titleShowGif = false;
                _titleTplGifDirty = true;
            }
            else
            {
                DisposeTitleTemplate(ctx, destroyFont: false);
            }
            SavePanelSettings();
        }
        ui.Spacing();
        ui.TextWrapped("选择背景模板，在红框区域编辑文字；背景保持 GIF 动画。模板称号与普通文字/GIF 称号互斥。", OverlayColors.Muted);
        ui.TextWrapped("模板背景大小沿用上方「GIF 可见高度 / 最大宽度」，字号按 1080p 像素计。", OverlayColors.Muted);
        for (int i = 0; i < TitleTemplates.Length; i++)
        {
            TitleTemplate tpl = TitleTemplates[i];
            if (i > 0) ui.SameLine(0f, 6f);
            bool curTpl = string.Equals(_titleTplKey, tpl.Key, StringComparison.OrdinalIgnoreCase);
            if (ui.Button($"{(curTpl ? "● " : "")}{tpl.Label}##title_tpl_pick_{tpl.Key}", 0f, 0f))
            {
                _titleTplKey = tpl.Key;
                _titleTplGifDirty = true;
                SavePanelSettings();
                Notify("已选择模板称号背景：" + tpl.Label, OverlayColors.Ok);
            }
        }

        ui.Text("模板文字");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(420f * scale);
        OverlayInputTextResult tplTr = ui.InputTextMultiline("##title_tpl_text", ref _titleTplText,
            420f * scale, 54f * scale, 60);
        if (tplTr.Changed) SavePanelSettings();
        ui.SameLine(0f, 8f);
        ui.TextWrapped("单行显示；字数上限随字号变化：33px≈4 字 / 21px≈6 字 / 15px≈8 字 / 10px≈11 字，超出部分不显示", OverlayColors.Muted);

        List<(TitleFontOption Option, string Path)> tplFonts = TitleFontMenu();
        if (tplFonts.Count > 0)
        {
            var fontLabels = new List<string>(tplFonts.Count);
            int fontIdx = 0;
            for (int i = 0; i < tplFonts.Count; i++)
            {
                fontLabels.Add(tplFonts[i].Option.Label);
                if (string.Equals(tplFonts[i].Option.Key, _titleTplFont, StringComparison.OrdinalIgnoreCase)) fontIdx = i;
            }
            ui.Text("艺术字体");
            ui.SameLine(0f, 8f);
            ui.SetNextItemWidth(240f * scale);
            if (ui.Combo("##title_tpl_font", ref fontIdx, fontLabels))
            {
                _titleTplFont = tplFonts[Math.Clamp(fontIdx, 0, tplFonts.Count - 1)].Option.Key;
                SavePanelSettings();
            }
        }
        else
        {
            ui.TextWrapped("未检测到可用的中文字体文件（C:\\Windows\\Fonts），将使用面板默认字体", OverlayColors.Muted);
        }

        ui.Text("字号");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(220f * scale);
        float tplPx = Math.Clamp(_titleTplFontPx, 10f, 33f);
        bool tplPxChanged = ui.SliderFloat("##title_tpl_font_px", ref tplPx, 10f, 33f, "%.0f px");
        if (tplPxChanged) _titleTplFontPx = Math.Clamp(tplPx, 10f, 33f);
        if (tplPxChanged && !ui.IsItemActive()) SavePanelSettings();
        ui.SameLine(0f, 8f);
        ui.TextWrapped("超出红框会自动缩小以适配", OverlayColors.Muted);

        ui.Text("模板文字 X 偏移");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(220f * scale);
        float tplOffX = Math.Clamp(_titleTplOffsetXPx, -400f, 400f);
        bool tplOffXChanged = ui.SliderFloat("##title_tpl_offset_x", ref tplOffX, -400f, 400f, "%.0f px");
        if (tplOffXChanged) _titleTplOffsetXPx = tplOffX;
        if (tplOffXChanged && !ui.IsItemActive()) SavePanelSettings();
        ui.SameLine(0f, 8f);
        ui.Text("模板文字 Y 偏移");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(220f * scale);
        float tplOffY = Math.Clamp(_titleTplOffsetYPx, -250f, 250f);
        bool tplOffYChanged = ui.SliderFloat("##title_tpl_offset_y", ref tplOffY, -250f, 250f, "%.0f px");
        if (tplOffYChanged) _titleTplOffsetYPx = tplOffY;
        if (tplOffYChanged && !ui.IsItemActive()) SavePanelSettings();
        ui.SameLine(0f, 8f);
        if (ui.SmallButton("重置文字位置##title_tpl_offset_reset") && (_titleTplOffsetXPx != 0f || _titleTplOffsetYPx != 0f))
        {
            _titleTplOffsetXPx = 0f;
            _titleTplOffsetYPx = 0f;
            SavePanelSettings();
        }

        ui.Text("文字颜色");
        ui.SameLine(0f, 8f);
        float tplR = _titleTplR, tplG = _titleTplG, tplB = _titleTplB;
        ui.SetNextItemWidth(160f * scale);
        bool tplColorChanged = ui.ColorEdit3("##title_tpl_color", ref tplR, ref tplG, ref tplB, OverlayColorEditFlags.NoAlpha);
        if (tplColorChanged)
        {
            _titleTplR = tplR;
            _titleTplG = tplG;
            _titleTplB = tplB;
        }
        if (tplColorChanged && !ui.IsItemActive()) SavePanelSettings();

        ui.Text("文字特效");
        ui.SameLine(0f, 8f);
        string[] styleNames = ["纯净", "描边", "描边+发光", "立体", "熔岩", "浮雕", "双描边"];
        for (int i = 0; i < styleNames.Length; i++)
        {
            if (i > 0) ui.SameLine(0f, 6f);
            bool curStyle = _titleTplStyle == i;
            if (ui.Button($"{(curStyle ? "● " : "")}{styleNames[i]}##title_tpl_style_{i}", 0f, 0f))
            {
                _titleTplStyle = i;
                SavePanelSettings();
            }
        }
        if (_titleTplGif is { } tgif && tgif.Frames.Count == 0 && tgif.Error.Length > 0)
            ui.TextColored(OverlayColors.Bad, "模板背景加载失败：" + tgif.Error);
        } // _titleTplEnable

        EnsureTitleGifLoaded(ctx);
        if (_titleGif is { } gif)
        {
            if (gif.Frames.Count == 0 && gif.Error.Length > 0)
                ui.TextColored(OverlayColors.Bad, "图片加载失败：" + gif.Error);
        }
        else
        {
            ui.TextWrapped("当前未选择称号图片（也可只显示文字称号）。支持 GIF（动画，GIF87a/89a：透明、多帧、隔行）与 PNG / JPG / JPEG（静态图），上限 4096×4096 / 32 MB。", OverlayColors.Muted);
        }
    }
}
