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
    JsonElement? _stashTabs;
    JsonElement? _stashTypes;
    bool _stashLoaded;
    bool _stashInFlight;
    int _stashTypeIdx;
    string _stashName = "";
    int _stashDeleteArm = -1;
    long _stashDeleteArmAt;

    void LoadStashTabs()
    {
        if (_stashInFlight) return;
        _stashInFlight = true;
        Get("/api/stash_tabs", el =>
        {
            _stashInFlight = false;
            if (IsOk(el))
            {
                _stashTabs = Prop(el, "tabs");
                if (Prop(el, "types") is { } types) _stashTypes = types;
                _stashLoaded = true;
            }
            else if (!IsTransport(el))
            {
                Notify("读取仓库页失败：" + Err(el), OverlayColors.Bad);
            }
        });
    }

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
            DrawStashManager(ui, ctx);
            return;
        }
        if (rows.GetArrayLength() == 0)
        {
            ui.TextWrapped("背包是空的。", OverlayColors.Muted);
            DrawStashManager(ui, ctx);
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
        DrawStashManager(ui, ctx);
    }

    /// <summary>个人仓库页管理：添加指定类型的仓库页、删除已有仓库页（连同页内物品）。</summary>
    void DrawStashManager(IOverlayDraw ui, IClientContext ctx)
    {
        float scale = LayoutScale(ui);
        if (!_stashLoaded && !_stashInFlight) LoadStashTabs();
        ui.Spacing();
        ui.SeparatorText("个人仓库页管理（添加 / 删除仓库）");
        ui.Spacing();
        ui.TextWrapped("可为当前角色的个人仓库添加指定类型的仓库页（通货、普通、大仓等），也可删除已有仓库页（连同页内物品）。删除「命运之塔大仓库」页后，下次开始挑战/领取奖励时会自动重新生成。", OverlayColors.Muted);
        if (ui.Button("刷新仓库页", 0f, 0f)) LoadStashTabs();
        ui.SameLine(0f, 8f);
        if (_stashInFlight) ui.TextWrapped("读取中…", OverlayColors.Muted);
        else if (_stashTabs is { ValueKind: JsonValueKind.Array } tabsNow)
            ui.TextWrapped($"共 {tabsNow.GetArrayLength()} 个可见仓库页", OverlayColors.Muted);

        if (_stashTypes is { ValueKind: JsonValueKind.Array } types)
        {
            var labels = new List<string>();
            foreach (JsonElement t in types.EnumerateArray())
            {
                string zh = Str(t, "zh");
                if (zh.Length == 0) zh = Str(t, "name");
                string en = Str(t, "en");
                // The combo labels are shown as-is (no zh / en doubling): English mode uses the server's EN label.
                labels.Add(PanelText.En && en.Length > 0 ? en : zh);
            }
            if (labels.Count > 0)
            {
                _stashTypeIdx = Math.Clamp(_stashTypeIdx, 0, labels.Count - 1);
                ui.Spacing();
                ui.Text("仓库类型");
                ui.SameLine(0f, 8f);
                ui.SetNextItemWidth(230f * scale);
                ui.Combo("##stash_add_type", ref _stashTypeIdx, labels);
                ui.SameLine(0f, 8f);
                ui.Text("名称前缀");
                ui.SameLine(0f, 8f);
                ui.SetNextItemWidth(150f * scale);
                ui.InputText("##stash_add_name", ref _stashName, hint: "留空用类型名", maxLength: 40);
                ui.SameLine(0f, 8f);
                if (ui.Button("添加仓库", 0f, 0f))
                {
                    int typeId = -1, idx = 0;
                    foreach (JsonElement t in types.EnumerateArray())
                    {
                        if (idx == _stashTypeIdx) { typeId = Int(t, "id"); break; }
                        idx++;
                    }
                    if (typeId >= 0)
                    {
                        string prefix = _stashName;
                        Post("/api/stash_tabs", new { action = "add", type = typeId, name = prefix }, el =>
                        {
                            Report(el, IsOk(el) ? Str(el, "message") : "");
                            _stashName = "";
                            LoadStashTabs();
                        });
                    }
                }
            }
        }

        if (_stashTabs is not { ValueKind: JsonValueKind.Array } tabList) return;
        if (tabList.GetArrayLength() == 0)
        {
            ui.TextWrapped("没有读取到仓库页。", OverlayColors.Muted);
            return;
        }
        ui.Spacing();
        int shown = 0;
        foreach (JsonElement t in tabList.EnumerateArray())
        {
            int idx = Int(t, "index");
            string name = Str(t, "name");
            string type = Str(t, "type");
            int typeId = Int(t, "typeId", -1);
            if (_stashTypes is { ValueKind: JsonValueKind.Array } typeArr)
            {
                foreach (JsonElement ty in typeArr.EnumerateArray())
                {
                    if (Int(ty, "id", -2) != typeId) continue;
                    string tzh = Str(ty, "zh"), ten = Str(ty, "en");
                    string tl = PanelText.En && ten.Length > 0 ? ten : tzh;
                    if (tl.Length > 0) type = tl;
                    break;
                }
            }
            int items = Int(t, "items");
            bool armed = _stashDeleteArm == idx && Environment.TickCount64 - _stashDeleteArmAt < 5000;
            ui.PushId("stash_tab_" + idx);
            ui.TextWrapped($"{name}  ·  {type}  ·  {items} 件", OverlayColors.Text);
            ui.SameLine(0f, 8f);
            if (ui.SmallButton(armed ? "确认删除" : "删除"))
            {
                if (!armed)
                {
                    _stashDeleteArm = idx;
                    _stashDeleteArmAt = Environment.TickCount64;
                }
                else
                {
                    _stashDeleteArm = -1;
                    Post("/api/stash_tabs", new { action = "remove", tab = idx }, el =>
                    {
                        Report(el, IsOk(el) ? Str(el, "message") : "");
                        LoadStashTabs();
                    });
                }
            }
            if (armed && items > 0)
            {
                ui.SameLine(0f, 8f);
                ui.TextWrapped($"再次点击将删除该页及页内 {items} 件物品", OverlayColors.Warn);
            }
            ui.PopId();
            if (++shown >= 60) break;
        }
    }
}
