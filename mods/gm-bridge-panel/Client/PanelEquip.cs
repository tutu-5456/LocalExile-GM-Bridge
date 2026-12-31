using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

public sealed partial class GmBridgePanelMod
{
    sealed class EquipDraftVal
    {
        public int Value;
        public int Min;
        public int Max;
    }

    sealed class EquipDraftMod
    {
        public string Id = "";
        public string Text = "";
        public string Section = "";
        public bool Include = true;
        public List<EquipDraftVal> Values = [];
    }

    sealed class EquipDraft
    {
        public string SlotKey = "";
        public long ItemId;
        public string Base = "";
        public string Rarity = "normal";
        public int ItemLevel = 86;
        public int Quality;
        public string Sockets = "";
        public bool Corrupted, Mirrored, Split, Synthesised, Foulborn, Vestigial;
        public bool Shaper, Elder, Crusader, Redeemer, Hunter, Warlord;
        public int FracturedCount;
        // 外观颜色（闪箔样式，RelicItemEffectVariations 行号）：-1 = 不设置（无），0 = 默认闪箔，1..12 = 各颜色
        public int RelicStyle = -1;
        public List<string>? NameWords;
        public bool MaxValues, CustomValues, KeepSkin;
        public List<EquipDraftMod> Mods = [];
    }

    static readonly string[] EquipRarities = ["normal", "magic", "rare", "unique"];
    static readonly string[] EquipRarityLabels = ["普通 normal", "魔法 magic", "稀有 rare", "传奇 unique"];
    // 外观颜色（闪箔样式）：下拉选项与 RelicItemEffectVariations 行号的对应（与网页版相同的 12 种颜色 + 默认闪箔 + 不设置）
    static readonly int[] EquipRelicValues = [-1, 0, 7, 8, 9, 10, 11, 12, 1, 2, 3, 4, 5, 6];
    static readonly string[] EquipRelicLabels =
    [
        "无（不设置）", "默认闪箔",
        "Celestial Quartz (天界石英)", "Celestial Ruby (天界红宝石)", "Celestial Emerald (天界翡翠)",
        "Celestial Aureate (天界金黄)", "Celestial Pearl (天界珍珠)", "Celestial Amethyst (天界紫水晶)",
        "Amethyst (紫水晶色)", "Verdant (翠绿色)", "Ruby (红宝石色)", "Cobalt (钴蓝色)", "Sunset (日落色)", "Aureate (金黄色)",
    ];

    // Built-in equipment editor gate: default OFF (the legacy panel-based editor is not reliable; the web
    // page at http://127.0.0.1:6125 is recommended). Persisted as "equipBuiltin" in panel-settings.json.
    bool _equipBuiltin;
    bool _equipLoaded;
    bool _equipInFlight;
    JsonElement? _equipSlots;
    string _equipSlotKey = "";
    long _equipItemId;
    bool _hasDraft;
    EquipDraft _draft = new();

    // base picker for an empty slot
    string _baseQuery = "";
    JsonElement? _baseResults;
    bool _baseSearching;
    long _baseSeq;

    // affix picker
    bool _showModPicker;
    string _modFilter = "";
    string _modCatalogBase = "";
    JsonElement? _modCatalog;
    bool _modCatalogInFlight;

    void EnsureEquipmentLoaded()
    {
        if (_equipLoaded || _equipInFlight) return;
        ReloadEquipment();
    }

    void ReloadEquipment()
    {
        if (_equipInFlight) return;
        _equipInFlight = true;
        Get("/api/equipment", el =>
        {
            _equipInFlight = false;
            if (!IsOk(el))
            {
                if (!IsTransport(el)) Notify("读取装备失败：" + Err(el), OverlayColors.Bad);
                return;
            }
            _equipLoaded = true;
            _equipSlots = Prop(el, "slots");
            // keep the selected slot/item when it still exists; otherwise pick the first occupied slot
            if (FindSlot(_equipSlotKey) is null)
            {
                _equipSlotKey = "";
                if (_equipSlots is { } arr && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement s in arr.EnumerateArray())
                    {
                        if (ItemsOfSlot(s).GetArrayLength() > 0) { _equipSlotKey = Str(s, "key"); break; }
                    }
                    if (_equipSlotKey.Length == 0 && arr.GetArrayLength() > 0)
                        _equipSlotKey = Str(arr[0], "key");
                }
            }
        });
    }

    JsonElement? FindSlot(string key)
    {
        if (key.Length == 0 || _equipSlots is not { } arr || arr.ValueKind != JsonValueKind.Array) return null;
        foreach (JsonElement s in arr.EnumerateArray())
            if (string.Equals(Str(s, "key"), key, StringComparison.OrdinalIgnoreCase)) return s;
        return null;
    }

    static readonly JsonElement EmptyArray = JsonDocument.Parse("[]").RootElement.Clone();

    static JsonElement ItemsOfSlot(JsonElement slot) =>
        Prop(slot, "items") is { } items && items.ValueKind == JsonValueKind.Array
            ? items
            : EmptyArray;

    JsonElement? FindItem(string slotKey, long itemId)
    {
        if (FindSlot(slotKey) is not { } slot) return null;
        JsonElement items = ItemsOfSlot(slot);
        foreach (JsonElement it in items.EnumerateArray())
            if (Long(it, "id") == itemId) return it;
        return null;
    }

    void SelectSlot(string slotKey)
    {
        _equipSlotKey = slotKey;
        _showModPicker = false;
        _modCatalog = null;
        _modCatalogBase = "";
        _hasDraft = false;
        _equipItemId = 0;
        if (FindSlot(slotKey) is { } slot && ItemsOfSlot(slot) is { } items && items.GetArrayLength() > 0)
        {
            JsonElement first = items[0];
            _equipItemId = Long(first, "id");
            LoadDraftFromItem(first, slotKey);
        }
        else
        {
            _draft = new EquipDraft { SlotKey = slotKey };
            _baseResults = null;
        }
    }

    void SelectItem(string slotKey, long itemId)
    {
        if (FindItem(slotKey, itemId) is not { } item) return;
        _equipSlotKey = slotKey;
        _equipItemId = itemId;
        _showModPicker = false;
        _modCatalog = null;
        _modCatalogBase = "";
        LoadDraftFromItem(item, slotKey);
    }

    void LoadDraftFromItem(JsonElement item, string slotKey)
    {
        var d = new EquipDraft { SlotKey = slotKey, ItemId = Long(item, "id") };
        if (Prop(item, "spec") is { } sp)
        {
            d.Base = Str(sp, "base");
            d.Rarity = Str(sp, "rarity") is { Length: > 0 } r ? r : "normal";
            d.ItemLevel = Int(sp, "itemLevel", 86);
            d.Quality = Int(sp, "quality");
            d.Sockets = Str(sp, "sockets");
            d.Foulborn = Bool(sp, "foulborn");
            d.Vestigial = Bool(sp, "vestigial");
            d.FracturedCount = Int(sp, "fractured");
            d.RelicStyle = Math.Clamp(Int(sp, "relicStyle", -1), -1, 12);
            if (Prop(sp, "name") is { } nw && nw.ValueKind == JsonValueKind.Array)
            {
                d.NameWords = [];
                foreach (JsonElement w in nw.EnumerateArray())
                    if (w.ValueKind == JsonValueKind.String) d.NameWords.Add(w.GetString() ?? "");
                if (d.NameWords.Count == 0) d.NameWords = null;
            }
            if (Prop(sp, "states") is { } states && states.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement s in states.EnumerateArray())
                {
                    switch (s.GetString() ?? "")
                    {
                        case "corrupted": d.Corrupted = true; break;
                        case "mirrored": d.Mirrored = true; break;
                        case "split": d.Split = true; break;
                        case "synthesised": d.Synthesised = true; break;
                        case "shaper": d.Shaper = true; break;
                        case "elder": d.Elder = true; break;
                        case "crusader": d.Crusader = true; break;
                        case "redeemer": d.Redeemer = true; break;
                        case "hunter": d.Hunter = true; break;
                        case "warlord": d.Warlord = true; break;
                    }
                }
            }
        }
        if (Prop(item, "mods") is { } mods && mods.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement m in mods.EnumerateArray())
            {
                var dm = new EquipDraftMod
                {
                    Id = Str(m, "id"),
                    Text = Str(m, "text"),
                    Section = Str(m, "section"),
                };
                if (Prop(m, "values") is { } vals && vals.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement v in vals.EnumerateArray())
                    {
                        int val = Int(v, "value");
                        int min = Int(v, "min", val);
                        dm.Values.Add(new EquipDraftVal { Value = val, Min = min, Max = Int(v, "max", min) });
                    }
                }
                d.Mods.Add(dm);
            }
        }
        _draft = d;
        _hasDraft = true;
    }

    void DrawEquipPage(IOverlayDraw ui, IClientContext ctx)
    {
        float scale = LayoutScale(ui);
        if (!_online)
        {
            ui.TextWrapped("没有角色在线：进入游戏角色后才能读取与编辑装备。", OverlayColors.Muted);
            ui.Spacing();
            if (ui.Button("重新连接 / 刷新", 170f, 0f)) PollState(true);
            return;
        }
        bool equipBuiltin = _equipBuiltin;
        if (ui.Checkbox("启用内置装备编辑##equip_builtin", ref equipBuiltin))
        {
            _equipBuiltin = equipBuiltin;
            if (!equipBuiltin)
            {
                _hasDraft = false;
                _showModPicker = false;
            }
            SavePanelSettings();
        }
        ui.Spacing();
        if (!_equipBuiltin)
        {
            ui.TextWrapped("效果不是很理想，请使用网页方式编辑装备。浏览器地址：127.0.0.1:6125", OverlayColors.Muted);
            return;
        }

        EnsureEquipmentLoaded();

        // Actions sit on their own row below the switch so they never overlap the toggle.
        if (ui.Button("刷新装备", 0f, 0f))
        {
            _equipLoaded = false;
            _hasDraft = false;
            _showModPicker = false;
            ReloadEquipment();
        }
        ui.SameLine(0f, 8f);
        if (_equipInFlight) ui.TextWrapped("读取中…", OverlayColors.Muted);
        else ui.TextWrapped("改动会以「复制到背包」或「放入空位」的方式写入；原装备与镶嵌的宝石保持不变（空位除外）。", OverlayColors.Muted);

        ui.Spacing();
        if (_equipSlots is not { } slots || slots.ValueKind != JsonValueKind.Array)
        {
            ui.TextWrapped("尚未读取到装备数据。", OverlayColors.Muted);
            return;
        }

        float slotW = 190f * scale;
        ui.BeginChild("##equip_slots", slotW, 0f, OverlayChildFlags.Borders, OverlayWindowFlags.None);
        foreach (JsonElement s in slots.EnumerateArray())
        {
            string key = Str(s, "key");
            string label = Str(s, "label");
            JsonElement items = ItemsOfSlot(s);
            int n = items.GetArrayLength();
            string first = n > 0 ? ItemLabel(items[0]) : "（空）";
            string extra = n > 1 ? $" 等{n}件" : "";
            if (ui.Selectable($"{label} · {first}{extra}##eqslot_{key}", _equipSlotKey == key))
                SelectSlot(key);
        }
        ui.EndChild();

        ui.SameLine(0f, 8f);

        ui.BeginChild("##equip_editor", 0f, 0f, OverlayChildFlags.Borders, OverlayWindowFlags.None);
        DrawEquipEditor(ui, ctx, scale);
        ui.EndChild();
    }

    void DrawEquipEditor(IOverlayDraw ui, IClientContext ctx, float scale)
    {
        if (_equipSlotKey.Length == 0)
        {
            ui.TextWrapped("在左侧选择一个装备位。", OverlayColors.Muted);
            return;
        }
        if (FindSlot(_equipSlotKey) is not { } slot)
        {
            ui.TextWrapped("该装备位已不存在，请刷新。", OverlayColors.Muted);
            return;
        }
        JsonElement items = ItemsOfSlot(slot);
        int itemCount = items.GetArrayLength();
        string slotLabel = Str(slot, "label");
        if (!_hasDraft && itemCount > 0)
        {
            SelectSlot(_equipSlotKey);
            if (FindSlot(_equipSlotKey) is { } again) items = ItemsOfSlot(again);
        }

        if (itemCount > 1)
        {
            ui.TextWrapped($"{slotLabel} 上有 {itemCount} 件：", OverlayColors.Muted);
            for (int i = 0; i < itemCount; i++)
            {
                JsonElement it = items[i];
                long id = Long(it, "id");
                if (i > 0) ui.SameLine(0f, 6f);
                if (ui.Button($"{ItemLabel(it)}##eqpick_{i}", 0f, 0f)) SelectItem(_equipSlotKey, id);
            }
            ui.Separator();
        }

        // ── empty slot: pick a base first ──
        if (!_hasDraft || _draft.Base.Length == 0)
        {
            ui.TextColored(OverlayColors.Gold, $"{slotLabel}（空位）— 新建装备");
            ui.Spacing();
            ui.Text("选择基底");
            ui.SameLine(0f, 8f);
            ui.SetNextItemWidth(300f * scale);
            OverlayInputTextResult qr = ui.InputText("##eq_base_q", ref _baseQuery, hint: "基底名称 / 首拼(如 md) / id（中文可复制后点粘贴）", maxLength: 64,
                flags: OverlayInputTextFlags.EnterReturnsTrue);
            ui.SameLine(0f, 6f);
            if (PasteQueryButton(ui, ctx, "eq_base_q", ref _baseQuery, 64)) SearchBases();
            ui.SameLine(0f, 8f);
            if (ui.Button("搜索基底", 0f, 0f) || qr.Submitted || (_baseResults is null && !_baseSearching)) SearchBases();
            ui.Spacing();
            ui.BeginChild("##eq_base_list", 0f, 240f * scale, OverlayChildFlags.Borders, OverlayWindowFlags.None);
            if (_baseSearching) ui.TextWrapped("查找中…", OverlayColors.Muted);
            else if (_baseResults is { } bases && bases.ValueKind == JsonValueKind.Array)
            {
                int n = Math.Min(bases.GetArrayLength(), 200);
                for (int i = 0; i < n; i++)
                {
                    JsonElement b = bases[i];
                    if (ui.Selectable($"{ItemLabel(b)}（{Str(b, "class")}）##eqbase_{i}", false))
                    {
                        _draft = new EquipDraft
                        {
                            SlotKey = _equipSlotKey,
                            ItemId = 0,
                            Base = Str(b, "id"),
                            Rarity = "normal",
                            ItemLevel = 86,
                        };
                        _hasDraft = true;
                        _modCatalog = null;
                        _modCatalogBase = "";
                        _showModPicker = false;
                        break;
                    }
                }
            }
            ui.EndChild();
            return;
        }

        // ── item header ──
        SetEquipRarityIndex();
        ui.TextColored(OverlayColors.Gold, $"{slotLabel} · {_draft.Base}");
        ui.SameLine(0f, 10f);
        ui.TextWrapped(_draft.ItemId != 0
            ? $"物品 #{_draft.ItemId}（保存时复制到背包，原装备保留）"
            : "新建（保存时放入该空位）", OverlayColors.Muted);

        ui.Spacing();
        ui.BeginCollapsingHeader("基础属性", OverlayTreeNodeFlags.DefaultOpen, null);
        ui.Text("稀有度");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(150f * scale);
        if (ui.Combo("##eq_rarity", ref _equipRarityIdx, EquipRarityLabels))
            _draft.Rarity = EquipRarities[Math.Clamp(_equipRarityIdx, 0, EquipRarities.Length - 1)];
        ui.SameLine(0f, 14f);
        ui.Text("物品等级");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(128f * scale);
        int ilvl = _draft.ItemLevel;
        if (ui.InputInt("##eq_ilvl", ref ilvl, 1)) _draft.ItemLevel = Math.Clamp(ilvl, 1, 100);
        ui.SameLine(0f, 14f);
        ui.Text("品质%");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(128f * scale);
        int quality = _draft.Quality;
        if (ui.InputInt("##eq_quality", ref quality, 1)) _draft.Quality = Math.Clamp(quality, 0, 50);

        ui.Spacing();
        ui.Text("插槽");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(200f * scale);
        OverlayInputTextResult sr = ui.InputText("##eq_sockets", ref _draft.Sockets, hint: "如 R-G-B（留空沿用默认）", maxLength: 32);

        ui.Spacing();
        ui.Text("外观颜色");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(250f * scale);
        int relicIdx = Math.Max(0, Array.IndexOf(EquipRelicValues, _draft.RelicStyle));
        if (ui.Combo("##eq_relic", ref relicIdx, EquipRelicLabels))
            _draft.RelicStyle = EquipRelicValues[Math.Clamp(relicIdx, 0, EquipRelicValues.Length - 1)];

        ui.Spacing();
        ui.Checkbox("腐化", ref _draft.Corrupted);
        ui.SameLine(0f, 8f);
        ui.Checkbox("镜像", ref _draft.Mirrored);
        ui.SameLine(0f, 8f);
        ui.Checkbox("分裂", ref _draft.Split);
        ui.SameLine(0f, 8f);
        ui.Checkbox("合成", ref _draft.Synthesised);
        ui.SameLine(0f, 8f);
        ui.Checkbox("秽生", ref _draft.Foulborn);
        ui.SameLine(0f, 8f);
        ui.Checkbox("退化", ref _draft.Vestigial);

        ui.Spacing();
        ui.TextWrapped("势力：", OverlayColors.Muted);
        ui.SameLine(0f, 6f);
        ui.Checkbox("塑界", ref _draft.Shaper);
        ui.SameLine(0f, 6f);
        ui.Checkbox("裂界", ref _draft.Elder);
        ui.SameLine(0f, 6f);
        ui.Checkbox("圣裁", ref _draft.Crusader);
        ui.SameLine(0f, 6f);
        ui.Checkbox("救赎", ref _draft.Redeemer);
        ui.SameLine(0f, 6f);
        ui.Checkbox("狩猎", ref _draft.Hunter);
        ui.SameLine(0f, 6f);
        ui.Checkbox("督军", ref _draft.Warlord);

        ui.Spacing();
        ui.Checkbox("词缀取最高值（每条取 T1 最高）", ref _draft.MaxValues);
        ui.SameLine(0f, 10f);
        ui.Checkbox("允许超出范围的自定义数值", ref _draft.CustomValues);
        ui.SameLine(0f, 10f);
        ui.Checkbox("保留原外观（传奇外观/名称/皮肤）", ref _draft.KeepSkin);
        ui.EndCollapsingHeader();

        ui.Spacing();

        // ── affixes ──
        int included = 0;
        foreach (EquipDraftMod m in _draft.Mods) if (m.Include && m.Id.Length > 0) included++;
        ui.BeginCollapsingHeader($"词缀（已启用 {included} / 共 {_draft.Mods.Count}）", OverlayTreeNodeFlags.DefaultOpen, null);
        if (ui.Button(_showModPicker ? "收起词缀库" : "添加词缀…", 0f, 0f))
        {
            _showModPicker = !_showModPicker;
            if (_showModPicker) EnsureModCatalog();
        }
        ui.SameLine(0f, 8f);
        ui.TextWrapped("取消勾选＝保存时不带这条词缀；数值可逐条修改。", OverlayColors.Muted);

        if (_showModPicker) DrawModPicker(ui, scale);

        ui.Spacing();
        for (int mi = 0; mi < _draft.Mods.Count; mi++)
        {
            EquipDraftMod m = _draft.Mods[mi];
            ui.PushId("eqm_" + mi);
            ui.Checkbox("##eqm_on", ref m.Include);
            ui.SameLine(0f, 6f);
            string line = m.Text.Length > 0 ? m.Text : "（无说明）" + m.Id;
            ui.TextColored(m.Include ? OverlayColors.Text : OverlayColors.Muted, line);
            ui.SameLine(0f, 8f);
            if (ui.SmallButton("移除")) { _draft.Mods.RemoveAt(mi); ui.PopId(); mi--; continue; }
            ui.TextWrapped($"  {m.Id} · {m.Section}", OverlayColors.Muted);
            for (int vi = 0; vi < m.Values.Count; vi++)
            {
                EquipDraftVal v = m.Values[vi];
                if (vi > 0) ui.SameLine(0f, 10f);
                else { ui.SameLine(0f, 8f); }
                int val = v.Value;
                ui.SetNextItemWidth(128f * scale);
                if (ui.InputInt("##eqv_" + vi, ref val, 1)) v.Value = val;
                ui.SameLine(0f, 4f);
                string range = v.Min == v.Max ? v.Min.ToString() : $"{v.Min}–{v.Max}";
                ui.TextWrapped($"范围 {range}", OverlayColors.Muted);
            }
            ui.Separator();
            ui.PopId();
        }
        if (_draft.Mods.Count == 0) ui.TextWrapped("（还没有词缀）", OverlayColors.Muted);
        ui.EndCollapsingHeader();

        ui.Spacing();
        if (ui.Button(_draft.ItemId != 0 ? "复制到背包" : "放入装备位", 150f, 0f))
        {
            var body = new Dictionary<string, object?>
            {
                ["slot"] = _draft.SlotKey,
                ["itemId"] = _draft.ItemId,
                ["spec"] = BuildEquipSpec(),
                ["keepSkin"] = _draft.KeepSkin,
            };
            long savedId = _draft.ItemId;
            Post("/api/equip_set", body, el =>
            {
                if (IsOk(el))
                {
                    Report(el, savedId != 0 ? "已按修改复制一件到背包（原装备保留）" : "已放入装备位");
                    _hasDraft = false;
                    _showModPicker = false;
                    _equipItemId = 0;
                    _modCatalog = null;
                    _modCatalogBase = "";
                    _equipLoaded = false;
                    ReloadEquipment();
                }
                else
                {
                    Report(el, "");
                }
            });
        }
        ui.SameLine(0f, 8f);
        if (_draft.ItemId != 0 && ui.Button("还原修改", 0f, 0f))
        {
            long id = _draft.ItemId;
            SelectItem(_draft.SlotKey, id);
        }
    }

    int _equipRarityIdx;

    void SetEquipRarityIndex()
    {
        int idx = Array.IndexOf(EquipRarities, _draft.Rarity);
        _equipRarityIdx = idx >= 0 ? idx : 0;
    }

    void SearchBases()
    {
        long seq = ++_baseSeq;
        _baseSearching = true;
        Get("/api/catalog/bases?q=" + Uri.EscapeDataString(_baseQuery.Trim()), el =>
        {
            if (seq != _baseSeq) return;
            _baseSearching = false;
            if (IsOk(el)) _baseResults = Prop(el, "bases");
            else
            {
                _baseResults = null;
                Notify("基底搜索失败：" + Err(el), OverlayColors.Bad);
            }
        });
    }

    void EnsureModCatalog()
    {
        string baseId = _draft.Base;
        if (baseId.Length == 0 || _modCatalogInFlight) return;
        if (string.Equals(_modCatalogBase, baseId, StringComparison.OrdinalIgnoreCase) && _modCatalog is not null) return;
        _modCatalogInFlight = true;
        string wanted = baseId;
        Get("/api/catalog/mods?base=" + Uri.EscapeDataString(baseId), el =>
        {
            _modCatalogInFlight = false;
            if (IsOk(el))
            {
                _modCatalogBase = wanted;
                _modCatalog = Prop(el, "groups");
            }
            else
            {
                Notify("读取词缀库失败：" + Err(el), OverlayColors.Bad);
            }
        });
    }

    void DrawModPicker(IOverlayDraw ui, float scale)
    {
        if (_draft.Base.Length == 0)
        {
            ui.TextWrapped("先确定基底。", OverlayColors.Muted);
            return;
        }
        if (_modCatalogInFlight)
        {
            ui.TextWrapped("正在读取该基底的词缀库…", OverlayColors.Muted);
            return;
        }
        if (_modCatalog is not { } groups || groups.ValueKind != JsonValueKind.Object)
        {
            ui.TextWrapped("词缀库尚未加载。", OverlayColors.Muted);
            return;
        }

        ui.SetNextItemWidth(300f * scale);
        ui.InputText("##eq_modfilter", ref _modFilter, hint: "筛选词缀名称（支持首拼）/ id", maxLength: 64);
        ui.SameLine(0f, 8f);
        ui.TextWrapped("点击一条词缀加入下方列表。", OverlayColors.Muted);

        ui.BeginChild("##eq_modlist", 0f, 190f * scale, OverlayChildFlags.Borders, OverlayWindowFlags.None);
        string filter = _modFilter.Trim();
        int shown = 0;
        foreach (JsonProperty group in groups.EnumerateObject())
        {
            if (group.Value.ValueKind != JsonValueKind.Array || group.Value.GetArrayLength() == 0) continue;
            bool headerShown = false;
            foreach (JsonElement m in group.Value.EnumerateArray())
            {
                string id = Str(m, "id");
                if (id.Length == 0) continue;
                string zh = Str(m, "nameZh");
                string en = Str(m, "name");
                string text = Str(m, "text");
                if (filter.Length > 0
                    && !PanelPinyin.Match(id, filter)
                    && !PanelPinyin.Match(zh, filter)
                    && !PanelPinyin.Match(en, filter)
                    && !PanelPinyin.Match(text, filter))
                    continue;
                if (shown >= 160)
                {
                    ui.TextWrapped("（条目较多，请输入筛选词缩小范围）", OverlayColors.Muted);
                    break;
                }
                if (!headerShown)
                {
                    ui.TextColored(OverlayColors.Accent, "— " + group.Name + " —");
                    headerShown = true;
                }
                shown++;
                string label = (zh.Length > 0 ? zh : en.Length > 0 ? en : id) + (text.Length > 0 ? "：" + text : "") + "##eqmod_" + shown;
                if (ui.Selectable(label, false))
                {
                    AddDraftMod(m, group.Name);
                    _showModPicker = false;
                    break;
                }
            }
            if (!_showModPicker) break;
        }
        if (shown == 0) ui.TextWrapped("没有匹配的词缀", OverlayColors.Muted);
        ui.EndChild();
    }

    void AddDraftMod(JsonElement m, string groupName)
    {
        var dm = new EquipDraftMod
        {
            Id = Str(m, "id"),
            Text = Str(m, "text"),
            // implicit goes back on the implicit section; prefix/suffix/crafted/... leave to the mod's own default section
            Section = string.Equals(groupName, "implicit", StringComparison.OrdinalIgnoreCase) ? "implicit" : "",
        };
        if (Prop(m, "stats") is { } stats && stats.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement s in stats.EnumerateArray())
            {
                int min = Int(s, "min");
                int max = Int(s, "max", min);
                int val = Math.Clamp(min, Math.Min(min, max), Math.Max(min, max));
                dm.Values.Add(new EquipDraftVal { Value = val, Min = min, Max = max });
            }
        }
        _draft.Mods.Add(dm);
    }

    Dictionary<string, object?> BuildEquipSpec()
    {
        var spec = new Dictionary<string, object?>
        {
            ["base"] = _draft.Base,
            ["rarity"] = _draft.Rarity,
            ["itemLevel"] = Math.Clamp(_draft.ItemLevel, 1, 100),
            ["quality"] = Math.Clamp(_draft.Quality, 0, 50),
            ["identified"] = true,
            ["maxValues"] = _draft.MaxValues,
            ["customValues"] = _draft.CustomValues,
        };
        var states = new List<string>();
        if (_draft.Corrupted) states.Add("corrupted");
        if (_draft.Mirrored) states.Add("mirrored");
        if (_draft.Split) states.Add("split");
        if (_draft.Synthesised) states.Add("synthesised");
        if (_draft.Shaper) states.Add("shaper");
        if (_draft.Elder) states.Add("elder");
        if (_draft.Crusader) states.Add("crusader");
        if (_draft.Redeemer) states.Add("redeemer");
        if (_draft.Hunter) states.Add("hunter");
        if (_draft.Warlord) states.Add("warlord");
        if (states.Count > 0) spec["states"] = states;
        if (_draft.Foulborn) spec["foulborn"] = true;
        if (_draft.Vestigial) spec["vestigial"] = true;
        if (_draft.RelicStyle >= 0 && _draft.RelicStyle <= 12) spec["relicStyle"] = _draft.RelicStyle;
        if (_draft.FracturedCount > 0) spec["fractured"] = _draft.FracturedCount;
        if (_draft.NameWords is { Count: > 0 } words) spec["name"] = words;
        string socks = _draft.Sockets.Trim();
        if (socks.Length > 0) spec["sockets"] = socks;

        var mods = new List<Dictionary<string, object?>>();
        foreach (EquipDraftMod m in _draft.Mods)
        {
            if (!m.Include || m.Id.Length == 0) continue;
            var one = new Dictionary<string, object?>
            {
                ["id"] = m.Id,
                ["values"] = m.Values.Select(v => v.Value).ToArray(),
            };
            string sec = m.Section.ToLowerInvariant();
            if (sec is "implicit" or "explicit" or "enchant" or "scourge" or "hidden")
                one["section"] = sec;
            mods.Add(one);
        }
        if (mods.Count > 0) spec["mods"] = mods;
        return spec;
    }
}
