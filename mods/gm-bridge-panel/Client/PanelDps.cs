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
        if (!force && !_dpsOn && _page != "dps") return;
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
        float scale = Math.Max(0.7f, ui.Scale);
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

    void DrawDpsPage(IOverlayDraw ui, IClientContext ctx)
    {
        PollDps(false);

        ui.SeparatorText("实时伤害 DPS 悬浮窗");
        ui.Spacing();
        ui.TextWrapped("独立于「测试木桩」的实时伤害统计：记录当前角色对敌人造成的所有击中与持续伤害（含召唤物、图腾等代理伤害），与木桩页的统计分开计数、互不影响。");
        ui.Spacing();
        if (ui.Button(_dpsOn ? "关闭伤害 DPS 悬浮窗" : "打开伤害 DPS 悬浮窗", 0f, 0f)) ToggleDpsOverlay();
        ui.SameLine(0f, 8f);
        if (ui.Button("清空计数", 0f, 0f))
        {
            Post("/api/dps", new { action = "reset" }, el =>
            {
                _dpsData = null;
                Report(el, IsOk(el) ? "DPS 计数已清空" : "");
                PollDps(true);
            });
        }
        ui.SameLine(0f, 8f);
        if (ui.Button("立即刷新", 0f, 0f)) PollDps(true);
        ui.SameLine(0f, 10f);
        ui.BadgeChip(_dpsOn ? "悬浮窗：显示中" : "悬浮窗：未打开",
            _dpsOn ? OverlayColors.ChipOkBg : OverlayColors.ChipBg, _dpsOn ? OverlayColors.Ok : OverlayColors.Muted);

        ui.Spacing();
        ui.TextWrapped("打开后悬浮窗独立显示在游戏画面右上方：按住标题栏即可拖动（位置自动保存到 Client/Mods/overlay.ini）；即使按 F8 隐藏了主面板，悬浮窗仍会保留，可用悬浮窗上的「关闭」按钮或本页按钮关掉。");
        ui.TextWrapped("10 秒内没有造成任何伤害时，服务端会把计数清零，悬浮窗上的数值消失，下一次造成伤害后从零重新计数。");

        ui.Spacing();
        ui.SeparatorText("当前计数");
        ui.Spacing();
        if (_dpsData is not { } s)
        {
            ui.TextDisabled("正在读取伤害数据…");
            return;
        }
        if (!Bool(s, "online"))
        {
            ui.TextDisabled("没有角色在线：进入游戏后造成伤害即可看到实时 DPS。");
            return;
        }
        if (!Bool(s, "active"))
        {
            ui.TextDisabled("当前没有进行中的伤害统计（10 秒空闲已清零）。对敌人造成伤害后会自动开始计数。");
            return;
        }
        ui.BadgeChip("实时 DPS " + Dbl(s, "recentDps").ToString("N1"), OverlayColors.ChipBg, OverlayColors.Ok);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("平均 DPS " + Dbl(s, "dps").ToString("N1"), OverlayColors.ChipBg, OverlayColors.Ok);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("总伤害 " + Long(s, "total").ToString("N0"), OverlayColors.ChipBg, OverlayColors.Gold);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("命中 " + Int(s, "hits").ToString("N0"), OverlayColors.ChipBg, OverlayColors.Text);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("持续伤害 " + Int(s, "dots").ToString("N0"), OverlayColors.ChipBg, OverlayColors.Text);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("暴击 " + Int(s, "criticalHits").ToString("N0"), OverlayColors.ChipBg, OverlayColors.Text);

        ui.Spacing();
        ui.Text($"持续时间 {Dbl(s, "elapsedSeconds"):0.0} 秒 · 目标 {Int(s, "targets")} 个 · 最高单次击中 {Int(s, "peakHit"):N0} · 击杀 {Int(s, "kills"):N0}");
        string split = DpsTypeSplit(s);
        if (split.Length > 0) ui.Text("伤害类型：" + split);
        ui.TextDisabled($"实际扣除 生命 {Long(s, "lifeLost"):N0} / 能量护盾 {Long(s, "shieldLost"):N0} · 距 10 秒清零还有 {Dbl(s, "resetInSeconds", 10d):0.0} 秒");
    }
}
