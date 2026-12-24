using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

public sealed partial class GmBridgePanelMod
{
    JsonElement? _asc;
    bool _ascLoaded;
    bool _ascInFlight;
    bool _ascRevertArm;
    long _ascRevertAt;

    void LoadAscendancy()
    {
        if (_ascInFlight) return;
        _ascInFlight = true;
        Get("/api/ascendancy", el =>
        {
            _ascInFlight = false;
            if (IsOk(el))
            {
                _asc = el;
                _ascLoaded = true;
            }
            else if (!IsTransport(el))
            {
                Notify("读取升华失败：" + Err(el), OverlayColors.Bad);
            }
        });
    }

    void DrawAscendancyPage(IOverlayDraw ui, IClientContext ctx)
    {
        if (!_online)
        {
            ui.TextWrapped("没有角色在线：进入游戏角色后才能读取与修改升华。", OverlayColors.Muted);
            ui.Spacing();
            if (ui.Button("重新连接 / 刷新", 170f, 0f)) PollState(true);
            return;
        }
        if (!_ascLoaded && !_ascInFlight) LoadAscendancy();
        if (ui.Button("刷新升华", 0f, 0f)) LoadAscendancy();
        ui.SameLine(0f, 8f);
        if (_ascInFlight) ui.TextWrapped("读取中…", OverlayColors.Muted);
        else ui.TextWrapped("选择升华前需先退掉已分配的升华点；修改后客户端会重新加载当前区域。", OverlayColors.Muted);

        ui.Spacing();
        if (_asc is not { } a)
        {
            ui.TextWrapped("尚未读取到升华数据。", OverlayColors.Muted);
            return;
        }

        if (Prop(a, "baseClass") is { } bc)
        {
            ui.BadgeChip("基础职业 " + Str(bc, "name"), OverlayColors.ChipBg, OverlayColors.Text);
            ui.SameLine(0f, 8f);
        }
        bool ascended = Bool(a, "ascended");
        if (ascended && Prop(a, "ascendancy") is { } asc)
        {
            ui.BadgeChip("升华 " + Str(asc, "name"), OverlayColors.ChipBg, OverlayColors.Gold);
            ui.SameLine(0f, 8f);
            ui.BadgeChip($"已点 {Int(asc, "nodes")} 个节点", OverlayColors.ChipBg, OverlayColors.Text);
        }
        else
        {
            ui.BadgeChip("未升华", OverlayColors.ChipWarnBg, OverlayColors.Warn);
        }
        if (Prop(a, "points") is { } pts)
        {
            ui.SameLine(0f, 8f);
            ui.BadgeChip($"升华点 已获 {Int(pts, "earned")} · 已用 {Int(pts, "spent")} · 可用 {Int(pts, "available")}",
                OverlayColors.ChipBg, OverlayColors.Accent);
        }

        string problem = Str(a, "problem");
        if (problem.Length > 0)
        {
            ui.Spacing();
            ui.TextColored(OverlayColors.Warn, "当前升华数据有问题：" + problem);
        }

        ui.Spacing();

        // ── lab trials ──
        ui.BeginCollapsingHeader("试炼（升华点）", OverlayTreeNodeFlags.DefaultOpen, null);
        if (Prop(a, "trials") is { } trials && trials.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty trial in trials.EnumerateObject())
            {
                bool done = Bool(trial.Value, "done");
                string label = Str(trial.Value, "label");
                if (label.Length == 0) label = trial.Name;
                ui.BadgeChip($"{label}：{(done ? "已通过" : "未通过")}", done ? OverlayColors.ChipOkBg : OverlayColors.ChipBg,
                    done ? OverlayColors.Ok : OverlayColors.Muted);
                ui.SameLine(0f, 8f);
                if (ui.SmallButton($"通过 {label}（+2 点）##asc_trial_{trial.Name}"))
                {
                    string tier = trial.Name;
                    Post("/api/ascendancy_trial", new { tier }, el =>
                    {
                        Report(el, IsOk(el) ? $"已通过试炼（+{Int(el, "earned")} 点，当前 {Int(el, "points")} 点）" : "");
                        LoadAscendancy();
                    });
                }
                ui.Spacing();
            }
            if (ui.SmallButton("全部试炼通过##asc_trial_all"))
            {
                Post("/api/ascendancy_trial", new { tier = "all" }, el =>
                {
                    Report(el, IsOk(el) ? $"四个试炼全部通过（+{Int(el, "earned")} 点，当前 {Int(el, "points")} 点）" : "");
                    LoadAscendancy();
                });
            }
            ui.SameLine(0f, 8f);
            ui.TextWrapped("需要先选择升华职业。", OverlayColors.Muted);
        }
        ui.EndCollapsingHeader();

        ui.Spacing();

        // ── choices ──
        ui.BeginCollapsingHeader("升华职业", OverlayTreeNodeFlags.DefaultOpen, null);
        if (Prop(a, "choices") is { } choices && choices.ValueKind == JsonValueKind.Array)
        {
            if (ascended)
            {
                ui.TextWrapped("已选择升华职业；要换/清空先点下方「回退升华」。", OverlayColors.Muted);
                ui.Spacing();
            }
            foreach (JsonElement c in choices.EnumerateArray())
            {
                string id = Str(c, "id");
                string name = Str(c, "name");
                if (name.Length == 0) name = id;
                ui.PushId("asc_choice_" + id);
                ui.BeginDisabled(ascended);
                if (ui.Button($"选择 {name}（{Int(c, "nodes")} 个节点）##asc_pick_{id}", 0f, 0f))
                {
                    Post("/api/ascendancy_select", new { id }, el =>
                    {
                        Report(el, IsOk(el) ? $"已选择升华 {Str(el, "selected")}（{Int(el, "points")} 点）" : "");
                        LoadAscendancy();
                        PollState(true);
                    });
                }
                ui.EndDisabled();
                ui.PopId();
                ui.Spacing();
            }
        }
        else
        {
            ui.TextWrapped("服务端没有返回可选升华。", OverlayColors.Muted);
        }
        ui.EndCollapsingHeader();

        ui.Spacing();
        bool armed = _ascRevertArm && Environment.TickCount64 - _ascRevertAt < 5000;
        ui.BeginDisabled(!ascended);
        if (ui.Button(armed ? "再次点击确认回退升华" : "回退升华（清空升华与升华点）…", 0f, 0f))
        {
            if (!armed)
            {
                _ascRevertArm = true;
                _ascRevertAt = Environment.TickCount64;
            }
            else
            {
                _ascRevertArm = false;
                Post("/api/ascendancy_revert", new { }, el =>
                {
                    Report(el, "已回退升华：可以重新选择");
                    LoadAscendancy();
                    PollState(true);
                });
            }
        }
        ui.EndDisabled();
    }
}
