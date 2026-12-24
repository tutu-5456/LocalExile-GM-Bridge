using System.Globalization;
using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

/// <summary>
/// Real-time damage overlay. It is a second, draggable ImGui window (always drawn while <see cref="_dpsOn"/>, even when
/// the main panel is hidden) backed by the gm-bridge <c>/api/dps</c> endpoint. That endpoint counts character damage
/// separately from the test dummy meter. Each metric is drawn on its own line (label + value) in a per-item color
/// chosen on the "实时伤害设置" page; which metrics are shown is chosen there too, along with the idle timeout that
/// clears the counters.
/// </summary>
public sealed partial class GmBridgePanelMod
{
    sealed record DpsItemDef(string Id, string Label, string DefaultHex, bool DefaultShow, string Hint);

    // Order here is the order of the lines in the overlay and of the rows on the settings page.
    static readonly DpsItemDef[] DpsItems =
    [
        new("recent", "实时伤害（5 秒）", "#8CE68C", true, "最近 5 秒窗口内的每秒伤害"),
        new("dps", "平均伤害（DPS）", "#8CD9FF", true, "整段战斗的每秒平均伤害"),
        new("total", "总伤害", "#FFD970", true, "本段战斗造成的总伤害"),
        new("crit", "暴击数", "#FF8F73", true, "本段战斗的暴击命中次数"),
        new("hits", "命中次数", "#E0E0E0", true, "本段战斗的命中次数"),
        new("avgHit", "平均单次伤害", "#FFC48C", false, "总伤害 ÷ 命中次数"),
        new("critRate", "暴击率", "#FFA36B", false, "暴击数 ÷ 命中次数"),
        new("dots", "持续伤害次数", "#C7A6FF", false, "持续伤害的跳数"),
        new("peak", "最高单次伤害", "#FFD24D", true, "单次命中造成的最高伤害"),
        new("kills", "击杀数", "#FF7A7A", false, "本段战斗击杀的目标数"),
        new("targets", "目标数", "#C0CCE6", false, "本段战斗命中的不同目标数"),
        new("elapsed", "持续时间", "#B3DCFF", true, "本段战斗从第一次伤害到现在的时长"),
        new("resetIn", "距清零时间", "#A0A0A0", true, "距离无伤害自动清零还剩多少秒"),
        new("types", "伤害类型分布", "#CFCFCF", false, "物理 / 火焰 / 冰霜 / 闪电 / 混沌各自造成的伤害（非零项分行显示）"),
    ];

    bool _dpsOn;
    bool _dpsInFlight;
    long _lastDpsPollMs;
    JsonElement? _dpsData;

    int _dpsIdleSeconds = 10;
    bool _dpsIdleDirty;
    bool _dpsStyleDirty;
    readonly Dictionary<string, bool> _dpsShow = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> _dpsColorHex = new(StringComparer.Ordinal);

    static DpsItemDef DpsItem(string id)
    {
        foreach (DpsItemDef item in DpsItems)
            if (item.Id == id) return item;
        return DpsItems[0];
    }

    bool DpsShown(string id) =>
        _dpsShow.TryGetValue(id, out bool show) ? show : DpsItem(id).DefaultShow;

    static bool TryParseHexColor(string? hex, out float r, out float g, out float b)
    {
        r = g = b = 1f;
        if (hex is not { Length: 7 } || hex[0] != '#') return false;
        if (!byte.TryParse(hex.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte cr)
            || !byte.TryParse(hex.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte cg)
            || !byte.TryParse(hex.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte cb))
            return false;
        r = cr / 255f; g = cg / 255f; b = cb / 255f;
        return true;
    }

    static string DpsToHex(float r, float g, float b) =>
        $"#{ToByte(r):X2}{ToByte(g):X2}{ToByte(b):X2}";

    static byte ToByte(float channel) => (byte)Math.Clamp((int)Math.Round(channel * 255f), 0, 255);

    static uint DpsRgba(float r, float g, float b, byte a = 255) =>
        OverlayColors.Rgba(ToByte(r), ToByte(g), ToByte(b), a);

    (float R, float G, float B) DpsItemColor(string id)
    {
        DpsItemDef def = DpsItem(id);
        if (_dpsColorHex.TryGetValue(id, out string? hex) && TryParseHexColor(hex, out float r, out float g, out float b))
            return (r, g, b);
        TryParseHexColor(def.DefaultHex, out float dr, out float dg, out float db);
        return (dr, dg, db);
    }

    void ToggleDpsOverlay()
    {
        _dpsOn = !_dpsOn;
        SavePanelSettings();
        if (_dpsOn)
        {
            _lastDpsPollMs = 0;
            PollDps(true);
            Notify("伤害 DPS 悬浮窗已打开：可拖动标题栏，关闭主面板后仍显示在游戏画面", OverlayColors.Ok);
        }
        else
        {
            Notify("伤害 DPS 悬浮窗已关闭", OverlayColors.Muted);
        }
    }

    void PollDps(bool force)
    {
        if (!force && !_dpsOn && _page != "dpscfg") return;
        long now = Environment.TickCount64;
        if (_dpsInFlight || (!force && now - _lastDpsPollMs < 250)) return;
        _dpsInFlight = true;
        _lastDpsPollMs = now;
        Get("/api/dps", el =>
        {
            _dpsInFlight = false;
            if (IsOk(el)) _dpsData = el;
            else if (IsTransport(el)) _dpsData = null;
        });
    }

    /// <summary>Pushes the chosen idle timeout to the server (persisted there as dps-settings.json) and saves it in
    /// the panel settings too.</summary>
    void ApplyDpsIdleSeconds()
    {
        SavePanelSettings();
        int wanted = Math.Clamp(_dpsIdleSeconds, 3, 120);
        Post("/api/dps", new { action = "config", idleResetSeconds = wanted }, el =>
        {
            if (!IsOk(el))
            {
                Notify("设置计数清零时间失败：" + Err(el), OverlayColors.Bad);
                return;
            }
            int applied = Math.Clamp(Int(el, "idleResetSeconds", wanted), 3, 120);
            _dpsIdleSeconds = applied;
            SavePanelSettings();
            PollDps(true);
            Notify($"计数清零时间已设为 {applied} 秒", OverlayColors.Ok);
        });
    }

    static string DpsMetricValue(JsonElement s, string id)
    {
        long hits = Int(s, "hits");
        long crits = Int(s, "criticalHits");
        return id switch
        {
            "recent" => $"{Dbl(s, "recentDps"):N1}",
            "dps" => $"{Dbl(s, "dps"):N1}",
            "total" => $"{Long(s, "total"):N0}",
            "crit" => $"{crits:N0}",
            "hits" => $"{hits:N0}",
            "avgHit" => hits > 0 ? $"{(double)Long(s, "total") / hits:N0}" : "0",
            "critRate" => hits > 0 ? $"{100d * crits / hits:0.0}%" : "0.0%",
            "dots" => $"{Int(s, "dots"):N0}",
            "peak" => $"{Int(s, "peakHit"):N0}",
            "kills" => $"{Int(s, "kills"):N0}",
            "targets" => $"{Int(s, "targets"):N0}",
            "elapsed" => $"{Dbl(s, "elapsedSeconds"):0.0} 秒",
            "resetIn" => $"{Dbl(s, "resetInSeconds"):0.0} 秒",
            _ => "",
        };
    }

    static List<string> DpsTypeLines(JsonElement s)
    {
        var lines = new List<string>();
        if (Prop(s, "byType") is not { } byType) return lines;
        foreach ((string key, string label) in DamageTypes)
        {
            long value = (long)Math.Round(Dbl(byType, key));
            if (value > 0) lines.Add($"{label}伤害  {value:N0}");
        }
        return lines;
    }

    static string DpsTypeInline(JsonElement s)
    {
        List<string> lines = DpsTypeLines(s);
        return lines.Count > 0 ? string.Join(" · ", lines.ConvertAll(l => l.Replace("  ", " "))) : "—";
    }

    /// <summary>One metric per line, in each item's chosen color; nothing else is drawn when idle except "计数已清零".</summary>
    void DrawDpsWindow(IOverlayDraw ui, IClientContext ctx)
    {
        float scale = LayoutScale(ui);
        OverlayState st = ui.State;
        float dispW = st.DisplayWidth > 0 ? st.DisplayWidth : 1600f;
        PollDps(false);

        ui.SetNextWindowPos(Math.Max(16f, dispW - 340f * scale), 48f * scale, OverlayCond.FirstUseEver);
        float alpha = Math.Max(0.8f, Math.Clamp(_opacityPct / 100f, 0.25f, 1f));
        PushPanelBackdrop(ui, alpha);
        try
        {
            ui.BeginWindow("实时伤害 DPS###gbp_dps_window",
                OverlayWindowFlags.NoCollapse | OverlayWindowFlags.AlwaysAutoResize);

            (float hr, float hg, float hb) = DpsItemColor("total");
            ui.TextColored(DpsRgba(hr, hg, hb), "实时伤害（独立统计）");
            ui.SameLine(0f, 10f);
            if (ui.SmallButton("重置##dps_reset"))
            {
                Post("/api/dps", new { action = "reset" }, el =>
                {
                    _dpsData = null;
                    PollDps(true);
                    if (!IsOk(el)) Notify("重置失败：" + Err(el), OverlayColors.Bad);
                });
            }
            ui.SameLine(0f, 6f);
            if (ui.SmallButton("关闭##dps_close")) ToggleDpsOverlay();
            ui.TextWrapped("按住标题栏拖动", OverlayColors.Muted);
            ui.Separator();

            if (_dpsData is not { } s)
            {
                ui.TextWrapped("正在读取伤害数据…", OverlayColors.Muted);
            }
            else if (!Bool(s, "online"))
            {
                ui.TextWrapped("没有角色在线", OverlayColors.Muted);
            }
            else if (!Bool(s, "active"))
            {
                ui.TextColored(OverlayColors.Muted, "计数已清零");
            }
            else
            {
                bool any = false;
                foreach (DpsItemDef item in DpsItems)
                {
                    if (!DpsShown(item.Id)) continue;
                    (float r, float g, float b) = DpsItemColor(item.Id);
                    uint color = DpsRgba(r, g, b);
                    if (item.Id == "types")
                    {
                        List<string> lines = DpsTypeLines(s);
                        if (lines.Count == 0) continue;
                        foreach (string line in lines)
                        {
                            ui.TextColored(color, line);
                            any = true;
                        }
                        continue;
                    }
                    ui.TextColored(color, $"{item.Label}  {DpsMetricValue(s, item.Id)}");
                    any = true;
                }
                if (!any)
                    ui.TextWrapped("未勾选任何显示项目（左侧「实时伤害设置」）", OverlayColors.Muted);
            }

            ui.EndWindow();
        }
        finally
        {
            ui.PopStyleColor(5);
        }
    }
}
