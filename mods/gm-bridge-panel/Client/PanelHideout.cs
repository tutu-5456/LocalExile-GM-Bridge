using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

public sealed partial class GmBridgePanelMod
{
    JsonElement? _hideout;
    bool _hideoutLoaded;
    bool _hideoutInFlight;
    bool _hideoutClearArm;
    long _hideoutClearAt;
    bool _hideoutResetArm;
    long _hideoutResetAt;

    void LoadHideout()
    {
        if (_hideoutInFlight) return;
        _hideoutInFlight = true;
        Get("/api/hideout", el =>
        {
            _hideoutInFlight = false;
            if (IsOk(el))
            {
                _hideout = el;
                _hideoutLoaded = true;
            }
            else if (!IsTransport(el))
            {
                Notify("读取藏身处失败：" + Err(el), OverlayColors.Bad);
            }
        });
    }

    void DrawHideoutPage(IOverlayDraw ui, IClientContext ctx)
    {
        if (!_online)
        {
            ui.TextWrapped("没有角色在线：进入游戏角色后才能管理藏身处。", OverlayColors.Muted);
            ui.Spacing();
            if (ui.Button("重新连接 / 刷新", 170f, 0f)) PollState(true);
            return;
        }
        if (!_hideoutLoaded && !_hideoutInFlight) LoadHideout();

        if (ui.Button("刷新藏身处", 0f, 0f)) LoadHideout();
        ui.SameLine(0f, 8f);
        if (_hideoutInFlight) ui.TextWrapped("读取中…", OverlayColors.Muted);

        ui.Spacing();
        if (_hideout is not { } h)
        {
            ui.TextWrapped("尚未读取到藏身处数据。", OverlayColors.Muted);
            return;
        }
        if (!Bool(h, "inHideout"))
        {
            string note = Str(h, "note");
            ui.TextWrapped(note.Length > 0 ? note : "当前不在藏身处。", OverlayColors.Muted);
            return;
        }

        ui.BadgeChip("藏身处 " + (Str(h, "areaName") is { Length: > 0 } an ? an : Str(h, "area")), OverlayColors.ChipBg, OverlayColors.Gold);
        ui.SameLine(0f, 8f);
        ui.BadgeChip($"装饰 {Int(h, "count")} / 上限 {Int(h, "limit")}", OverlayColors.ChipBg, OverlayColors.Text);
        ui.SameLine(0f, 8f);
        ui.BadgeChip($"已放置 {Int(h, "placements")} · 雕像 {Int(h, "statues")}", OverlayColors.ChipBg, OverlayColors.Text);
        if (Bool(h, "displayCaseHoldsItem"))
        {
            ui.Spacing();
            ui.TextColored(OverlayColors.Warn, "展示柜里还存有物品，清理前请先在游戏里取走。");
        }

        ui.Spacing();
        bool clearArmed = _hideoutClearArm && Environment.TickCount64 - _hideoutClearAt < 5000;
        if (ui.Button(clearArmed ? "再次点击确认清空装饰" : "清空装饰…", 0f, 0f))
        {
            if (!clearArmed)
            {
                _hideoutClearArm = true;
                _hideoutClearAt = Environment.TickCount64;
            }
            else
            {
                _hideoutClearArm = false;
                Post("/api/hideout_clear", new { }, el =>
                {
                    Report(el, "已清空藏身处装饰");
                    LoadHideout();
                });
            }
        }
        ui.SameLine(0f, 8f);
        bool resetArmed = _hideoutResetArm && Environment.TickCount64 - _hideoutResetAt < 5000;
        if (ui.Button(resetArmed ? "再次点击确认重置藏身处" : "重置藏身处（清空装饰并复位摆放）…", 0f, 0f))
        {
            if (!resetArmed)
            {
                _hideoutResetArm = true;
                _hideoutResetAt = Environment.TickCount64;
            }
            else
            {
                _hideoutResetArm = false;
                Post("/api/hideout_reset", new { }, el =>
                {
                    Report(el, "已重置藏身处");
                    LoadHideout();
                });
            }
        }

        ui.Spacing();
        if (Prop(h, "decorations") is not { } decos || decos.ValueKind != JsonValueKind.Array)
        {
            ui.TextWrapped("没有可列出的装饰。", OverlayColors.Muted);
            return;
        }
        if (decos.GetArrayLength() == 0)
        {
            ui.TextWrapped("当前藏身处没有已保存的装饰。", OverlayColors.Muted);
            return;
        }
        foreach (JsonElement d in decos.EnumerateArray())
        {
            string key = Str(d, "key");
            string name = Str(d, "name");
            ui.PushId("hideout_" + key);
            ui.Text($"{name}  [{Str(d, "type")}]  ({Int(d, "x")}, {Int(d, "y")})  {Dbl(d, "degrees"):0.#}°");
            ui.SameLine(0f, 8f);
            if (ui.SmallButton("删除"))
            {
                Post("/api/hideout_delete", new { key }, el =>
                {
                    Report(el, IsOk(el) ? $"已删除 {name}" : "");
                    LoadHideout();
                });
            }
            ui.PopId();
        }
    }
}
