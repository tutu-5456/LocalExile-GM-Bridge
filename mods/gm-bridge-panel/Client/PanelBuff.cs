using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

/// <summary>
/// 「增益减益 buff」page: mirrors the web page's buff tab on top of the gm-bridge 1.26.0 endpoints
/// <c>/api/buffs</c>, <c>/api/buff_apply</c> and <c>/api/buff_clear</c>. Two columns (left gain, right loss),
/// each with its own search box, its own "clear GM ..." button and rows showing icon, name, id, effect wording and
/// whether the buff is already on the character. Clicking a row gives that buff to the current character; buffs the
/// game already granted (skill/item/passive/ascendancy) are reported as already active and never given twice; the
/// clear buttons remove only buffs this tool gave.
/// </summary>
public sealed partial class GmBridgePanelMod
{
    /// <summary>Client-side filtered view of one column, rebuilt only when the data stamp or the query changes.</summary>
    sealed class BuffView
    {
        public int Stamp = -1;
        public string Query = "\0";
        public readonly List<JsonElement> Rows = new();
        public int Page;
        public int Total;
        public int GmActive;
        public int GameActive;
        public int BulkEligible;
    }

    const int BuffPageSize = 50;

    JsonElement? _buffData;
    int _buffStamp;
    bool _buffInFlight;
    long _lastBuffPollMs;
    string _buffQueryGain = "";
    string _buffQueryLoss = "";
    string _buffBusyId = "";
    bool _buffClearing;
    string _buffClearArmSide = "";
    long _buffClearArmAt;
    string _buffBulkSide = "";
    string _buffBulkArmSide = "";
    string _buffBulkArmQuery = "";
    long _buffBulkArmAt;
    readonly BuffView _buffGainView = new();
    readonly BuffView _buffLossView = new();

    /// <summary>GET <c>/api/buffs</c>. Auto-refreshes (4 s) only while the buff page is the current page; every
    /// apply/clear forces an immediate refresh. The payload is parsed off the draw thread by <see cref="Get"/>.</summary>
    void PollBuffs(bool force)
    {
        if (!force && _page != "buff") return;
        long now = Environment.TickCount64;
        if (_buffInFlight || (!force && now - _lastBuffPollMs < 4000)) return;
        _buffInFlight = true;
        _lastBuffPollMs = now;
        Get("/api/buffs", el =>
        {
            _buffInFlight = false;
            if (IsOk(el))
            {
                _buffData = el;
                _buffStamp++;
            }
            else if (IsTransport(el))
            {
                _buffData = null;
            }
        });
    }

    static bool BuffMatches(JsonElement b, string q) =>
        Str(b, "name").Contains(q, StringComparison.OrdinalIgnoreCase)
        || Str(b, "nameEn").Contains(q, StringComparison.OrdinalIgnoreCase)
        || Str(b, "id").Contains(q, StringComparison.OrdinalIgnoreCase)
        || Str(b, "effect").Contains(q, StringComparison.OrdinalIgnoreCase)
        || Str(b, "effectEn").Contains(q, StringComparison.OrdinalIgnoreCase)
        || Str(b, "py").Contains(q, StringComparison.OrdinalIgnoreCase);

    static void RefreshBuffView(BuffView view, JsonElement? data, string side, string query, int stamp)
    {
        query = (query ?? "").Trim();
        if (view.Stamp == stamp && string.Equals(view.Query, query, StringComparison.Ordinal)) return;
        if (!string.Equals(view.Query, query, StringComparison.Ordinal)) view.Page = 0;
        view.Rows.Clear();
        view.Total = 0;
        view.GmActive = 0;
        view.GameActive = 0;
        view.BulkEligible = 0;
        view.Stamp = stamp;
        view.Query = query;
        if (data is not { } d || Prop(d, "buffs") is not { } arr || arr.ValueKind != JsonValueKind.Array) return;
        foreach (JsonElement b in arr.EnumerateArray())
        {
            if (!string.Equals(Str(b, "side"), side, StringComparison.Ordinal)) continue;
            view.Total++;
            if (Bool(b, "gm")) view.GmActive++;
            else if (Bool(b, "game")) view.GameActive++;
            if (query.Length > 0 && !BuffMatches(b, query)) continue;
            view.Rows.Add(b);
            if (!Bool(b, "native") && !Bool(b, "gm") && !Bool(b, "game")) view.BulkEligible++;
        }
    }

    void ApplyBuff(JsonElement b)
    {
        string id = Str(b, "id");
        string name = Str(b, "name");
        string side = Str(b, "side");
        if (id.Length == 0) return;
        if (Bool(b, "gm"))
        {
            Notify($"该 buff 已由 GM 赋予：{name}（用「清除 GM {(side == "loss" ? "减益" : "增益")}」按钮移除）", OverlayColors.Muted);
            return;
        }
        if (Bool(b, "game"))
        {
            Notify($"游戏已赋予该 buff，不重复赋予：{name}", OverlayColors.Warn);
            return;
        }
        if (Bool(b, "native"))
        {
            Notify($"该 buff 带客户端原生行为，GM 直接赋予会闪退，仅可查看：{name}", OverlayColors.Warn);
            return;
        }
        if (!_online)
        {
            Notify("没有角色在线，无法赋予 buff", OverlayColors.Bad);
            return;
        }
        if (_buffBusyId.Length > 0 || _buffBulkSide.Length > 0) return;
        _buffBusyId = id;
        Post("/api/buff_apply", new { id }, el =>
        {
            _buffBusyId = "";
            if (!IsOk(el))
            {
                Notify("赋予失败：" + Err(el), OverlayColors.Bad);
                return;
            }
            string shown = Str(el, "name");
            if (shown.Length == 0) shown = name;
            if (Bool(el, "already"))
                Notify((Str(el, "source") == "game" ? "游戏已赋予该 buff，不重复赋予：" : "已由 GM 赋予：") + shown, OverlayColors.Warn);
            else
                Notify($"已赋予{(side == "loss" ? "减益" : "增益")}：{shown}（效果立即生效，列表中标记「已赋予」）", OverlayColors.Ok);
            PollBuffs(true);
        });
    }

    void ClearGmBuffs(string side)
    {
        if (_buffClearing || _buffBulkSide.Length > 0) return;
        if (!_online)
        {
            Notify("没有角色在线，无法清除 buff", OverlayColors.Bad);
            return;
        }
        _buffClearing = true;
        Post("/api/buff_clear", new { side }, el =>
        {
            _buffClearing = false;
            if (!IsOk(el))
            {
                Notify("清除失败：" + Err(el), OverlayColors.Bad);
                return;
            }
            string label = side == "loss" ? "减益" : "增益";
            Notify($"已清除 GM 赋予的{label} {Int(el, "cleared")} 个（游戏技能/装备/天赋/升华赋予的 {label} 不受影响）",
                OverlayColors.Ok);
            PollBuffs(true);
        });
    }

    /// <summary>POST <c>/api/buff_clear</c> <c>{"id":...}</c>: removes just this GM-given buff (the row's 解除 button).</summary>
    void ClearOneGmBuff(JsonElement b)
    {
        string id = Str(b, "id");
        string name = Str(b, "name");
        if (name.Length == 0) name = id;
        if (id.Length == 0) return;
        if (!_online)
        {
            Notify("没有角色在线，无法解除 buff", OverlayColors.Bad);
            return;
        }
        if (_buffBusyId.Length > 0 || _buffClearing || _buffBulkSide.Length > 0) return;
        _buffBusyId = id;
        Post("/api/buff_clear", new { id }, el =>
        {
            _buffBusyId = "";
            if (!IsOk(el))
            {
                Notify("解除失败：" + Err(el), OverlayColors.Bad);
                return;
            }
            int cleared = Int(el, "cleared");
            Notify(cleared > 0 ? $"已解除：{name}" : $"没有可解除的 GM buff：{name}", cleared > 0 ? OverlayColors.Ok : OverlayColors.Muted);
            PollBuffs(true);
        });
    }

    /// <summary>POST <c>/api/buff_apply_many</c>: applies every buff in this column matching its current search
    /// box, in server-side batches; buffs already held (GM or game) are skipped and each applied buff is logged.</summary>
    void ApplyBuffsFiltered(string side, string query)
    {
        if (_buffBulkSide.Length > 0) return;
        if (!_online)
        {
            Notify("没有角色在线，无法赋予 buff", OverlayColors.Bad);
            return;
        }
        _buffBulkSide = side;
        Post("/api/buff_apply_many", new { side, q = query }, el =>
        {
            _buffBulkSide = "";
            if (!IsOk(el))
            {
                Notify("批量赋予失败：" + Err(el), OverlayColors.Bad);
                PollBuffs(true);
                return;
            }
            Notify($"批量赋予完成：赋予 {Int(el, "applied")} 条（命中 {Int(el, "matched")}，跳过：原生行为 {Int(el, "skippedNative")} / 已有 GM {Int(el, "alreadyGm")} / 已有游戏 {Int(el, "alreadyGame")}）",
                OverlayColors.Ok);
            PollBuffs(true);
        });
    }

    void DrawBuffRow(IOverlayDraw ui, IClientContext ctx, JsonElement b, float scale)
    {
        string id = Str(b, "id");
        string name = Str(b, "name");
        if (name.Length == 0) name = id;
        string side = Str(b, "side");
        bool gm = Bool(b, "gm");
        bool game = Bool(b, "game");
        bool native = Bool(b, "native");
        bool active = gm || game;
        bool numeric = Bool(b, "hasTemplate");
        string effect = Str(b, "effect");
        if (effect.Length == 0) effect = Str(b, "effectEn");
        bool busy = _buffBusyId.Length > 0 || _buffClearing || _buffBulkSide.Length > 0;
        bool mine = string.Equals(_buffBusyId, id, StringComparison.Ordinal);

        ui.BeginGroup();

        float btnW = Math.Max(86f * scale,
            Math.Max(ui.CalcTextSize("已赋予 · 游戏", 0f).X, ui.CalcTextSize("原生行为 · 不可赋予", 0f).X) + 24f * scale);
        if (gm)
        {
            // Same slot as 赋予: a single-buff 解除 button that only clears GM-given buffs.
            ui.BeginDisabled(busy && !mine);
            if (ui.Button((mine ? "解除中…" : "解除") + "##buff_clear_one_" + id, btnW, 0f)) ClearOneGmBuff(b);
            ui.EndDisabled();
        }
        else if (game)
        {
            ui.BeginDisabled(true);
            ui.Button("已赋予 · 游戏##buff_apply_" + id, btnW, 0f);
            ui.EndDisabled();
        }
        else if (native)
        {
            ui.BeginDisabled(true);
            ui.Button("原生行为 · 不可赋予##buff_native_" + id, btnW, 0f);
            ui.EndDisabled();
        }
        else
        {
            ui.BeginDisabled(busy);
            if (ui.Button((mine ? "赋予中…" : "赋予") + "##buff_apply_" + id, btnW, 0f)) ApplyBuff(b);
            ui.EndDisabled();
        }
        ui.SameLine(0f, 6f);
        DrawIcon(ui, ctx, Str(b, "icon"), 36f * scale);
        ui.SameLine(0f, 8f);

        ui.BeginGroup();
        ui.TextColored(active ? OverlayColors.Ok : OverlayColors.Text, name);
        ui.SameLine(0f, 6f);
        ui.TextWrapped(id, OverlayColors.Muted);
        if (numeric)
        {
            ui.SameLine(0f, 6f);
            ui.BadgeChip("数值生效", OverlayColors.ChipBg, OverlayColors.Accent);
        }
        if (gm)
        {
            ui.SameLine(0f, 6f);
            ui.BadgeChip("已赋予 · GM", OverlayColors.ChipOkBg, OverlayColors.Ok);
        }
        else if (game)
        {
            ui.SameLine(0f, 6f);
            ui.BadgeChip("已赋予 · 游戏", OverlayColors.ChipBg, OverlayColors.Muted);
        }
        else
        {
            ui.SameLine(0f, 6f);
            ui.BadgeChip(side == "loss" ? "减益" : "增益",
                side == "loss" ? OverlayColors.ChipWarnBg : OverlayColors.ChipOkBg,
                side == "loss" ? OverlayColors.Warn : OverlayColors.Ok);
        }
        if (effect.Length > 0) ui.TextWrapped(effect);
        ui.EndGroup();

        ui.EndGroup();
        ui.Spacing();
    }

    void DrawBuffColumn(IOverlayDraw ui, IClientContext ctx, string side, string title, ref string search,
        BuffView view, float colW, float colH)
    {
        float scale = LayoutScale(ui);
        bool gain = side == "gain";
        string colId = gain ? "gain" : "loss";

        ui.BeginChild("##buff_col_" + colId, colW, colH, OverlayChildFlags.Borders, OverlayWindowFlags.None);

        // header: title, counts, apply-filtered button, clear button
        ui.TextColored(gain ? OverlayColors.Ok : OverlayColors.Bad, title);
        ui.SameLine(0f, 8f);
        ui.TextWrapped($"{view.Rows.Count}/{view.Total} 条", OverlayColors.Muted);
        ui.SameLine(0f, 10f);
        bool bulkBusy = _buffBulkSide.Length > 0;
        bool bulkArmed = _buffBulkArmSide == side && _buffBulkArmQuery == view.Query
            && Environment.TickCount64 - _buffBulkArmAt < 4000;
        ui.BeginDisabled(!_online || view.BulkEligible == 0 || bulkBusy || _buffClearing || _buffBusyId.Length > 0);
        string bulkLabel = _buffBulkSide == side
            ? "赋予中…"
            : bulkArmed ? $"再次点击确认赋予 {view.BulkEligible}" : $"赋予筛选（{view.BulkEligible}）";
        if (ui.SmallButton(bulkLabel + "##buff_apply_filtered_" + colId))
        {
            if (bulkArmed)
            {
                _buffBulkArmSide = "";
                ApplyBuffsFiltered(side, view.Query);
            }
            else
            {
                _buffBulkArmSide = side;
                _buffBulkArmQuery = view.Query;
                _buffBulkArmAt = Environment.TickCount64;
            }
        }
        ui.EndDisabled();
        ui.SameLine(0f, 6f);
        bool armed = _buffClearArmSide == side && Environment.TickCount64 - _buffClearArmAt < 4000;
        ui.BeginDisabled(!_online || view.GmActive == 0 || _buffClearing || bulkBusy || _buffBusyId.Length > 0);
        string clearLabel = armed
            ? $"再次点击确认清除 GM{(gain ? "增益" : "减益")}"
            : $"清除 GM{(gain ? "增益" : "减益")}（{view.GmActive}）";
        if (ui.SmallButton(clearLabel + "##buff_clear_" + colId))
        {
            if (armed)
            {
                _buffClearArmSide = "";
                ClearGmBuffs(side);
            }
            else
            {
                _buffClearArmSide = side;
                _buffClearArmAt = Environment.TickCount64;
            }
        }
        ui.EndDisabled();
        ui.SameLine(0f, 8f);
        if (view.GmActive > 0) ui.BadgeChip($"GM 赋予 {view.GmActive}", OverlayColors.ChipOkBg, OverlayColors.Ok);
        else if (view.GameActive > 0) ui.BadgeChip($"游戏赋予 {view.GameActive}", OverlayColors.ChipBg, OverlayColors.Muted);

        // search row: text input + clipboard paste (the overlay has no IME composition for Chinese)
        ui.Spacing();
        float pasteW = 58f * scale;
        ui.SetNextItemWidth(Math.Max(110f, colW - pasteW - 12f * scale));
        ui.InputText("##buff_q_" + colId, ref search, hint: "名称 / id / 首拼(如 mg=猛攻) / 效果（中文可复制后点粘贴）", maxLength: 64,
            flags: OverlayInputTextFlags.EnterReturnsTrue);
        ui.SameLine(0f, 6f);
        if (PasteQueryButton(ui, ctx, "buff_" + colId, ref search, 64))
            _lastBuffPollMs = 0;

        ui.Spacing();
        int pages = Math.Max(1, (view.Rows.Count + BuffPageSize - 1) / BuffPageSize);
        if (view.Page >= pages) view.Page = pages - 1;
        if (view.Page < 0) view.Page = 0;
        int start = view.Page * BuffPageSize;
        int count = Math.Min(BuffPageSize, view.Rows.Count - start);
        float footerH = 34f * scale;
        float listH = Math.Max(140f, ui.GetContentRegionAvail().Y - footerH);
        ui.BeginChild("##buff_list_" + colId, 0f, listH, OverlayChildFlags.None, OverlayWindowFlags.None);
        if (_buffData is null)
        {
            ui.TextWrapped(_buffInFlight || !_connected ? "正在读取 buff 列表…" : "没有 buff 数据，请点上方「刷新」重试", OverlayColors.Muted);
        }
        else if (view.Rows.Count == 0)
        {
            ui.TextWrapped(view.Total == 0 ? "没有可用的 buff" : "没有匹配的 buff：可搜名称、id、首拼（如 mg=猛攻），中文可复制后点「粘贴」", OverlayColors.Muted);
        }
        else
        {
            for (int i = 0; i < count; i++) DrawBuffRow(ui, ctx, view.Rows[start + i], scale);
        }
        ui.EndChild();

        // pager footer: prev / page info / next
        ui.BeginDisabled(view.Page <= 0);
        if (ui.SmallButton("上一页##buff_prev_" + colId)) view.Page--;
        ui.EndDisabled();
        ui.SameLine(0f, 8f);
        ui.TextWrapped($"第 {view.Page + 1}/{pages} 页 · 命中 {view.Rows.Count}/{view.Total}", OverlayColors.Muted);
        ui.SameLine(0f, 8f);
        ui.BeginDisabled(view.Page >= pages - 1);
        if (ui.SmallButton("下一页##buff_next_" + colId)) view.Page++;
        ui.EndDisabled();

        ui.EndChild();
    }

    void DrawBuffPage(IOverlayDraw ui, IClientContext ctx)
    {
        float scale = LayoutScale(ui);
        if (_buffData is null && !_buffInFlight) PollBuffs(true);
        PollBuffs(false);

        ui.TextColored(OverlayColors.Gold, "增益 / 减益 Buff");
        ui.SameLine(0f, 10f);
        if (_buffData is { } d)
        {
            if (Bool(d, "online"))
                ui.BadgeChip("角色在线", OverlayColors.ChipOkBg, OverlayColors.Ok);
            else
                ui.BadgeChip("没有角色在线", OverlayColors.ChipWarnBg, OverlayColors.Warn);
            if (!Bool(d, "allowEdits"))
            {
                ui.SameLine(0f, 6f);
                ui.BadgeChip("写入已关闭", OverlayColors.ChipWarnBg, OverlayColors.Warn);
            }
            ui.SameLine(0f, 10f);
            ui.TextWrapped($"共 {Int(d, "total")} 条 · 增益 {Int(d, "gain")} · 减益 {Int(d, "loss")}", OverlayColors.Muted);
        }
        else
        {
            ui.TextWrapped(_buffInFlight ? "正在读取 buff 列表…" : "尚未读取 buff 列表", OverlayColors.Muted);
        }
        ui.SameLine(0f, 10f);
        if (ui.SmallButton("刷新##buff_refresh")) PollBuffs(true);
        if (_buffInFlight) { ui.SameLine(0f, 8f); ui.TextWrapped("读取中…", OverlayColors.Muted); }
        if (!_online) { ui.SameLine(0f, 8f); ui.TextWrapped("进入游戏后才能赋予/清除", OverlayColors.Muted); }

        ui.Spacing();

        RefreshBuffView(_buffGainView, _buffData, "gain", _buffQueryGain, _buffStamp);
        RefreshBuffView(_buffLossView, _buffData, "loss", _buffQueryLoss, _buffStamp);

        OverlayVec2 avail = ui.GetContentRegionAvail();
        float gap = 10f * scale;
        bool stacked = avail.X < 860f * scale;
        float reserve = 54f * scale;
        float usableH = Math.Max(300f, avail.Y - reserve);
        if (stacked)
        {
            float w = Math.Max(280f, avail.X);
            float half = Math.Max(220f, (usableH - gap) / 2f);
            DrawBuffColumn(ui, ctx, "gain", "增益 Buff", ref _buffQueryGain, _buffGainView, w, half);
            ui.Spacing();
            DrawBuffColumn(ui, ctx, "loss", "减益 Buff", ref _buffQueryLoss, _buffLossView, w, half);
        }
        else
        {
            float colW = Math.Max(300f, (avail.X - gap - 6f * scale) / 2f);
            DrawBuffColumn(ui, ctx, "gain", "增益 Buff", ref _buffQueryGain, _buffGainView, colW, usableH);
            ui.SameLine(0f, gap);
            DrawBuffColumn(ui, ctx, "loss", "减益 Buff", ref _buffQueryLoss, _buffLossView, colW, usableH);
        }

        ui.Spacing();
        ui.TextWrapped("名称与说明已按客户端汉化补丁显示为中文；搜索支持中文、id 与拼音首字母（如 mg=猛攻）。点击「赋予」立即生效（数值生效的 buff 会叠加其属性；仅状态类 buff 只显示状态）；已由 GM 赋予的 buff 在原位置变为「解除」按钮，可单独解除；两栏「清除 GM 增益/减益」只清除本工具赋予的 buff，游戏技能/装备/天赋/升华赋予的不会清除；已由游戏赋予的 buff 不会重复赋予，并在列表标记「已赋予 · 游戏」。每栏「赋予筛选」按该栏搜索框的当前筛选结果批量赋予：先点一次确认（4 秒内再点一次执行），服务端分批发包，跳过已有 GM/游戏 buff。带客户端原生行为（技能状态机）的 buff 缺少专属状态数据，直接赋予会闪退，已从列表中隐藏；每条已赋予的 buff 会写入网关日志，便于客户端异常退出时定位。GM 赋予的 buff 按角色记录在 gm-buffs.json，切换地图/重新进入区域或重新登录后会自动重新赋予，直到点「解除」或「清除 GM 增益/减益」。", OverlayColors.Muted);
    }
}
