using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

public sealed partial class GmBridgePanelMod
{
    JsonElement? _bagRows;
    int _bagTotal;
    bool _bagLoaded;
    bool _bagInFlight;
    bool _bagClearArm;
    long _bagClearArmAt;

    void LoadBag()
    {
        if (_bagInFlight) return;
        _bagInFlight = true;
        Get("/api/bag", el =>
        {
            _bagInFlight = false;
            if (IsOk(el))
            {
                _bagRows = Prop(el, "rows");
                _bagTotal = Int(el, "total");
                _bagLoaded = true;
            }
            else if (!IsTransport(el))
            {
                Notify("读取背包失败：" + Err(el), OverlayColors.Bad);
            }
        });
    }

    void DrawBagPage(IOverlayDraw ui, IClientContext ctx)
    {
        float scale = LayoutScale(ui);
        if (!_online)
        {
            ui.TextWrapped("没有角色在线：进入游戏角色后才能查看与清理背包。", OverlayColors.Muted);
            ui.Spacing();
            if (ui.Button("重新连接 / 刷新", 170f, 0f)) PollState(true);
            return;
        }
        if (!_bagLoaded && !_bagInFlight) LoadBag();

        if (ui.Button("刷新背包", 0f, 0f)) LoadBag();
        ui.SameLine(0f, 8f);
        if (_bagInFlight) ui.TextWrapped("读取中…", OverlayColors.Muted);
        else ui.TextWrapped($"共 {_bagTotal} 件物品 · 删除会立即写回角色", OverlayColors.Muted);

        ui.SameLine(0f, 14f);
        bool armed = _bagClearArm && Environment.TickCount64 - _bagClearArmAt < 5000;
        if (ui.Button(armed ? "再次点击确认清空全部背包" : "清空背包…", 0f, 0f))
        {
            if (!armed)
            {
                _bagClearArm = true;
                _bagClearArmAt = Environment.TickCount64;
            }
            else
            {
                _bagClearArm = false;
                Post("/api/bag_clear", new { }, el =>
                {
                    Report(el, IsOk(el) ? $"已清空背包（共移除 {Int(el, "total")} 件）" : "");
                    LoadBag();
                });
            }
        }

        if (!_allowEdits)
        {
            ui.Spacing();
            ui.TextColored(OverlayColors.Warn, "服务端已关闭写入（allowEdits=false），删除会被拒绝。");
        }

        ui.Spacing();
        if (_bagRows is not { } rows || rows.ValueKind != JsonValueKind.Array)
        {
            ui.TextWrapped("尚未读取到背包数据。", OverlayColors.Muted);
            return;
        }
        if (rows.GetArrayLength() == 0)
        {
            ui.TextWrapped("背包是空的。", OverlayColors.Muted);
            return;
        }

        foreach (JsonElement row in rows.EnumerateArray())
        {
            int rowNum = Int(row, "row");
            string rowLabel = Str(row, "label");
            int count = Int(row, "count");
            ui.BeginCollapsingHeader($"{rowLabel} · {count} 件##bagrow_{rowNum}", OverlayTreeNodeFlags.DefaultOpen, null);
            if (Prop(row, "items") is { } items && items.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement it in items.EnumerateArray())
                {
                    long id = Long(it, "id");
                    string name = ItemLabel(it);
                    int stack = Int(it, "stack", 1);
                    int gems = Int(it, "gems");
                    DrawIcon(ui, ctx, Str(it, "icon"), 30f * scale);
                    ui.SameLine(0f, 8f);
                    ui.Text(stack > 1 ? $"{name}  ×{stack}" : name);
                    if (gems > 0)
                    {
                        ui.SameLine(0f, 6f);
                        ui.TextWrapped($"（{gems} 孔）", OverlayColors.Muted);
                    }
                    ui.SameLine(0f, 10f);
                    ui.PushId("bagrow_" + rowNum + "_" + id);
                    if (ui.SmallButton("删除"))
                    {
                        Post("/api/bag_delete", new { row = rowNum, itemId = id }, el =>
                        {
                            Report(el, IsOk(el) ? $"已删除 {name}" : "");
                            LoadBag();
                        });
                    }
                    ui.PopId();
                    if (id == 0) ui.SameLine(0f, 8f);
                }
            }
            ui.EndCollapsingHeader();
        }
    }
}
