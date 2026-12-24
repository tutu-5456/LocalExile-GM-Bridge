using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

public sealed partial class GmBridgePanelMod
{
    static readonly (string Key, string Label)[] DamageTypes =
    [
        ("physical", "物理"),
        ("fire", "火焰"),
        ("cold", "冰霜"),
        ("lightning", "闪电"),
        ("chaos", "混沌"),
    ];

    JsonElement? _damage;
    long _lastDamagePollMs;
    bool _damageInFlight;
    int _damageSeconds = 10;

    static double Dbl(JsonElement el, string name, double fallback = 0)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out JsonElement v)) return fallback;
        return v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) ? d : fallback;
    }

    void PollDamage(bool force)
    {
        long now = Environment.TickCount64;
        if (_damageInFlight || (!force && now - _lastDamagePollMs < 1000)) return;
        _damageInFlight = true;
        _lastDamagePollMs = now;
        Get("/api/damage?seconds=" + Math.Clamp(_damageSeconds, 1, 3600), el =>
        {
            _damageInFlight = false;
            if (IsOk(el)) _damage = el;
            else if (!IsTransport(el)) Notify("读取伤害统计失败：" + Err(el), OverlayColors.Bad);
        });
    }

    void LoadDamage() => PollDamage(true);

    void DrawDummyPage(IOverlayDraw ui, IClientContext ctx)
    {
        float scale = LayoutScale(ui);
        PollDamage(false);

        if (ui.Button("召唤木桩", 0f, 0f))
        {
            Post("/api/dummy", new { action = "spawn" }, el =>
            {
                Report(el, IsOk(el) ? $"木桩已召唤（目标 #{Int(el, "targetId")}）" : "");
                PollDamage(true);
            });
        }
        ui.SameLine(0f, 8f);
        if (ui.Button("取消召唤", 0f, 0f))
        {
            Post("/api/dummy", new { action = "clear" }, el =>
            {
                Report(el, IsOk(el) ? $"已取消召唤 {Int(el, "removed")} 个测试木桩" : "");
                PollDamage(true);
            });
        }
        ui.SameLine(0f, 8f);
        if (ui.Button("清空统计", 0f, 0f))
        {
            Post("/api/dummy", new { action = "reset" }, el =>
            {
                Report(el, IsOk(el) ? "伤害统计已清空" : "");
                PollDamage(true);
            });
        }
        ui.SameLine(0f, 14f);
        ui.Text("统计窗口(秒)");
        ui.SameLine(0f, 6f);
        ui.SetNextItemWidth(128f * scale);
        int seconds = _damageSeconds;
        if (ui.InputInt("##dummy_window", ref seconds, 1)) _damageSeconds = Math.Clamp(seconds, 1, 3600);
        ui.SameLine(0f, 8f);
        if (ui.Button("刷新", 0f, 0f)) PollDamage(true);

        ui.Spacing();
        if (_damage is not { } s)
        {
            ui.TextWrapped("正在读取木桩与伤害统计…", OverlayColors.Muted);
            return;
        }
        if (!Bool(s, "online"))
        {
            ui.TextWrapped("没有角色在线：进入游戏后即可召唤木桩并记录伤害。", OverlayColors.Muted);
            return;
        }
        if (!Bool(s, "active"))
        {
            ui.TextWrapped("当前没有测试木桩。点「召唤木桩」放到角色面前，木桩固定不动、不会死亡也不会被击退。", OverlayColors.Muted);
            ui.Spacing();
            ui.TextWrapped("召唤后这里会显示总伤害 / DPS / 命中次数 / 暴击 / 持续伤害与逐次命中明细。", OverlayColors.Muted);
            return;
        }

        ui.BadgeChip($"目标 #{Int(s, "targetId")} · {Str(s, "variety")}", OverlayColors.ChipBg, OverlayColors.Accent);
        ui.SameLine(0f, 8f);
        ui.BadgeChip($"区域木桩 {Int(s, "dummyCount", 1)} 个", OverlayColors.ChipBg, OverlayColors.Muted);
        ui.SameLine(0f, 8f);
        ui.TextWrapped($"统计窗口 {Int(s, "seconds", _damageSeconds)} 秒", OverlayColors.Muted);

        ui.Spacing();
        ui.BadgeChip("总伤害 " + Dbl(s, "total").ToString("N0"), OverlayColors.ChipBg, OverlayColors.Gold);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("DPS " + Dbl(s, "dps").ToString("N0"), OverlayColors.ChipBg, OverlayColors.Ok);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("命中 " + Dbl(s, "hits").ToString("N0"), OverlayColors.ChipBg, OverlayColors.Text);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("暴击 " + Dbl(s, "criticalHits").ToString("N0"), OverlayColors.ChipBg, OverlayColors.Text);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("持续伤害跳数 " + Dbl(s, "damageOverTimeTicks").ToString("N0"), OverlayColors.ChipBg, OverlayColors.Text);

        if (Prop(s, "byType") is { } byType)
        {
            ui.Spacing();
            bool first = true;
            foreach ((string key, string label) in DamageTypes)
            {
                if (!first) ui.SameLine(0f, 10f);
                first = false;
                ui.BadgeChip($"{label} {Dbl(byType, key):N0}", OverlayColors.ChipBg, OverlayColors.Text);
            }
        }

        ui.Spacing();
        JsonElement? detail = Prop(s, "detail");
        if (detail is not { } rows || rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() == 0)
        {
            ui.TextWrapped($"统计窗口 {Int(s, "seconds", _damageSeconds)} 秒内暂无伤害事件。", OverlayColors.Muted);
            return;
        }

        ui.TextWrapped($"最近 {rows.GetArrayLength()} 条命中 · 时间为本地时间 · 扣除＝实际减少的生命 / 能量护盾", OverlayColors.Muted);
        ui.Spacing();
        ui.BeginChild("##dummy_detail", 0f, 0f, OverlayChildFlags.Borders, OverlayWindowFlags.None);
        ui.BeginTable("gbp_damage_tbl", 6,
            OverlayTableFlags.BordersInnerH | OverlayTableFlags.RowBg | OverlayTableFlags.SizingStretchProp, 0f, 0f);
        {
            ui.TableSetupColumn("时间", OverlayTableColumnFlags.WidthFixed, 86f);
            ui.TableSetupColumn("方式", OverlayTableColumnFlags.WidthFixed, 96f);
            ui.TableSetupColumn("来源", OverlayTableColumnFlags.WidthStretch, 1.1f);
            ui.TableSetupColumn("伤害", OverlayTableColumnFlags.WidthFixed, 86f);
            ui.TableSetupColumn("扣除（生命/护盾）", OverlayTableColumnFlags.WidthFixed, 130f);
            ui.TableSetupColumn("类型拆分", OverlayTableColumnFlags.WidthStretch, 1.4f);
            ui.TableHeadersRow();

            int shown = 0;
            foreach (JsonElement row in rows.EnumerateArray())
            {
                if (++shown > 80) break;
                ui.TableNextRow(0, 0);
                ui.TableNextColumn(); ui.Text(Str(row, "at"));
                ui.TableNextColumn(); ui.Text(Str(row, "kind") + (Bool(row, "critical") ? " · 暴击" : ""));
                ui.TableNextColumn(); ui.Text(Str(row, "source"));
                ui.TableNextColumn(); ui.TextColored(OverlayColors.Gold, Long(row, "damage").ToString("N0"));
                ui.TableNextColumn(); ui.Text($"{Long(row, "lifeLost"):N0} / {Long(row, "shieldLost"):N0}");
                ui.TableNextColumn();
                if (Prop(row, "types") is { } types)
                {
                    string split = string.Join(" · ", DamageTypes
                        .Where(t => Dbl(types, t.Key) > 0)
                        .Select(t => $"{t.Label} {Dbl(types, t.Key):N0}"));
                    ui.Text(split.Length > 0 ? split : "—");
                }
                else
                {
                    ui.Text("—");
                }
            }
            ui.EndTable();
        }
        ui.EndChild();
    }
}
