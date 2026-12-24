using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

public sealed partial class GmBridgePanelMod
{
    /// <summary>Left-nav "实时伤害设置" page: overlay on/off, the idle timeout that clears the counters, which
    /// metrics the DPS window lists, and each metric's text color (saved in panel-settings.json).</summary>
    void DrawDpsSettingsPage(IOverlayDraw ui, IClientContext ctx)
    {
        float scale = LayoutScale(ui);
        PollDps(false);

        ui.SeparatorText("实时伤害悬浮窗");
        ui.Spacing();
        bool on = _dpsOn;
        if (ui.Checkbox("显示实时伤害悬浮窗##dps_cfg_on", ref on)) ToggleDpsOverlay();
        ui.SameLine(0f, 10f);
        if (ui.Button("立即清零计数##dps_cfg_reset", 0f, 0f))
        {
            Post("/api/dps", new { action = "reset" }, el =>
            {
                _dpsData = null;
                PollDps(true);
                if (!IsOk(el)) Notify("重置失败：" + Err(el), OverlayColors.Bad);
                else Notify("伤害计数已清零", OverlayColors.Ok);
            });
        }
        ui.SameLine(0f, 10f);
        if (_dpsData is { } live)
            ui.TextWrapped(Bool(live, "active")
                ? $"当前：总伤害 {Long(live, "total"):N0} · 命中 {Int(live, "hits"):N0} · 暴击 {Int(live, "criticalHits"):N0}"
                : "当前：计数已清零（等待造成伤害）", OverlayColors.Muted);

        ui.Spacing();
        ui.SeparatorText("计数清零时间");
        ui.Spacing();
        ui.Text("无伤害清零时间");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(220f * scale);
        int secs = _dpsIdleSeconds;
        if (ui.SliderInt("##dps_cfg_idle", ref secs, 3, 120, "%d 秒"))
        {
            _dpsIdleSeconds = Math.Clamp(secs, 3, 120);
            _dpsIdleDirty = true;
        }
        if (_dpsIdleDirty && !ui.IsItemActive())
        {
            _dpsIdleDirty = false;
            ApplyDpsIdleSeconds();
        }
        ui.SameLine(0f, 10f);
        if (_dpsIdleDirty)
            ui.BadgeChip("松开后生效", OverlayColors.ChipWarnBg, OverlayColors.Warn);
        else if (_dpsData is { } cur && Prop(cur, "idleResetSeconds") is not null)
            ui.BadgeChip($"服务端当前 {Dbl(cur, "idleResetSeconds", _dpsIdleSeconds):0.#} 秒", OverlayColors.ChipBg, OverlayColors.Accent);
        ui.TextWrapped("连续无伤害达到该秒数后自动清零，下次造成伤害重新从 0 计数（3–120 秒，默认 10 秒）。修改后立即对服务端生效并保存到 dps-settings.json。", OverlayColors.Muted);

        ui.Spacing();
        ui.SeparatorText("显示项目与颜色");
        ui.Spacing();
        if (ui.SmallButton("全部显示##dps_cfg_showall"))
        {
            foreach (DpsItemDef item in DpsItems) _dpsShow[item.Id] = true;
            SavePanelSettings();
        }
        ui.SameLine(0f, 6f);
        if (ui.SmallButton("全部隐藏##dps_cfg_hideall"))
        {
            foreach (DpsItemDef item in DpsItems) _dpsShow[item.Id] = false;
            SavePanelSettings();
        }
        ui.SameLine(0f, 6f);
        if (ui.SmallButton("恢复默认项目##dps_cfg_resetitems"))
        {
            _dpsShow.Clear();
            SavePanelSettings();
        }
        ui.SameLine(0f, 6f);
        if (ui.SmallButton("恢复默认颜色##dps_cfg_resetcolors"))
        {
            _dpsColorHex.Clear();
            _dpsStyleDirty = false;
            SavePanelSettings();
        }
        ui.Spacing();
        ui.TextWrapped("勾选要显示在悬浮窗里的项目；每项独占一行，右侧颜色即该项文字颜色（点色块可打开调色板）。「示例」按当前颜色预览。", OverlayColors.Muted);

        bool hasData = _dpsData is { } s && Bool(s, "active");
        foreach (DpsItemDef item in DpsItems)
        {
            bool show = DpsShown(item.Id);
            if (ui.Checkbox($"{item.Label}##dps_show_{item.Id}", ref show))
            {
                _dpsShow[item.Id] = show;
                SavePanelSettings();
            }
            ui.SameLine(0f, 12f);
            (float r, float g, float b) = DpsItemColor(item.Id);
            ui.SetNextItemWidth(150f * scale);
            if (ui.ColorEdit3($"##dps_col_{item.Id}", ref r, ref g, ref b, OverlayColorEditFlags.NoAlpha))
            {
                _dpsColorHex[item.Id] = DpsToHex(r, g, b);
                _dpsStyleDirty = true;
            }
            if (_dpsStyleDirty && !ui.IsItemActive())
            {
                _dpsStyleDirty = false;
                SavePanelSettings();
            }
            ui.SameLine(0f, 10f);
            string sample = item.Id == "types"
                ? (hasData ? DpsTypeInline(_dpsData!.Value) : "物理伤害 1234")
                : hasData
                    ? $"{item.Label}  {DpsMetricValue(_dpsData!.Value, item.Id)}"
                    : $"{item.Label}  1234";
            ui.TextColored(DpsRgba(r, g, b), sample);
            if (item.Hint.Length > 0)
            {
                ui.SameLine(0f, 8f);
                ui.TextWrapped(item.Hint, OverlayColors.Muted);
            }
        }
    }
}
