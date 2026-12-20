using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

/// <summary>
/// Real-time damage overlay. It is a second, draggable ImGui window (always drawn while <see cref="_dpsOn"/>, even when
/// the main panel is hidden) backed by the gm-bridge <c>/api/dps</c> endpoint. That endpoint counts character damage
/// separately from the test dummy meter; after 10 seconds without damage the server clears the burst and this overlay
/// hides the numbers until the next hit starts a new count.
/// </summary>
public sealed partial class GmBridgePanelMod
{
    bool _dpsOn;
    bool _dpsInFlight;
    long _lastDpsPollMs;
    JsonElement? _dpsData;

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
        if (!force && !_dpsOn) return;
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

    static string DpsTypeSplit(JsonElement data)
    {
        if (Prop(data, "byType") is not { } byType) return "";
        return string.Join(" · ", DamageTypes
            .Where(t => Dbl(byType, t.Key) > 0)
            .Select(t => $"{t.Label} {Dbl(byType, t.Key):N0}"));
    }

    /// <summary>The floating in-game window. Normal title bar so ImGui drags it; position is saved by the host's overlay.ini.</summary>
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

            ui.TextColored(OverlayColors.Gold, "实时伤害（独立统计）");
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
            ui.TextDisabled("按住标题栏拖动 · 10 秒无伤害清零");
            ui.Separator();

            if (_dpsData is not { } s)
            {
                ui.TextDisabled("正在读取伤害数据…");
            }
            else if (!Bool(s, "online"))
            {
                ui.TextDisabled("没有角色在线");
            }
            else if (!Bool(s, "active"))
            {
                ui.TextColored(OverlayColors.Muted, "计数已清零");
                ui.TextDisabled("10 秒内未造成伤害，造成伤害后重新计数");
            }
            else
            {
                ui.TextColored(OverlayColors.Ok, $"实时 DPS（5 秒）{Dbl(s, "recentDps"):N1}");
                ui.Text($"总伤害  {Long(s, "total"):N0} · 战斗平均 {Dbl(s, "dps"):N1}");
                ui.Text($"持续 {Dbl(s, "elapsedSeconds"):0.0}s · 命中 {Int(s, "hits"):N0} · 持续伤害 {Int(s, "dots"):N0}");
                ui.TextDisabled($"暴击 {Int(s, "criticalHits"):N0} · 目标 {Int(s, "targets")} · 最高单次 {Int(s, "peakHit"):N0}");
                string split = DpsTypeSplit(s);
                if (split.Length > 0) ui.Text(split);
                ui.TextDisabled($"距清零还有 {Dbl(s, "resetInSeconds", 10d):0.0} 秒");
            }

            ui.EndWindow();
        }
        finally
        {
            ui.PopStyleColor(5);
        }
    }
}
