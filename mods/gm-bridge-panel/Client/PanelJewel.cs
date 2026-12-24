using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

public sealed partial class GmBridgePanelMod
{
    static readonly string[] JewelRarities = ["normal", "magic", "rare"];
    static readonly string[] JewelRarityLabels = ["普通 normal", "魔法 magic", "稀有 rare"];

    string _jewelMode = "normal"; // "normal" = 普通/星团基底；"unique" = 传奇珠宝
    string _jewelQuery = "";
    JsonElement? _jewelItems;
    JsonElement? _jewelSel;
    int _jewelSelIdx = -1;
    long _jewelSeq;
    bool _jewelSearched;
    bool _jewelSearching;
    int _jewelCount = 1;
    int _jewelItemLevel = 86;

    // inspect of the selected jewel
    JsonElement? _jewelInspect;
    bool _jewelInspectLoading;
    long _jewelInspectSeq;

    // 普通基底：随机词缀 / 手动词缀
    bool _jewelRandomAffix = true;
    int _jewelRarityIdx = 2;
    bool _jewelMaxValues;
    readonly List<EquipDraftMod> _jewelMods = [];
    JsonElement? _jewelModCatalog;
    string _jewelModCatalogBase = "";
    bool _jewelModCatalogInFlight;
    bool _showJewelModPicker;
    string _jewelModFilter = "";

    // 星团基底设置
    int _jewelClusterThemeIdx;
    int _jewelClusterPassives; // 0 = 随机
    int _jewelClusterSockets;
    bool _jewelClusterVaal;
    string _jewelClusterBase = "";

    // 永恒珠宝（传奇）
    int _jewelTimelessIdx = -1; // -1 = 默认基石
    int _jewelSeed;             // 0 = 随机

    static string JewelGroupLabel(string group) => group.ToLowerInvariant() switch
    {
        "implicit" => "基底固有",
        "prefix" => "前缀",
        "suffix" => "后缀",
        "crafted" => "工艺",
        "corrupted" => "瓦尔（腐化）",
        "enchant" => "附魔",
        _ => group,
    };

    void DrawJewelPage(IOverlayDraw ui, IClientContext ctx)
    {
        float scale = LayoutScale(ui);
        ui.TextWrapped("珠宝：先选择「普通珠宝」或「传奇珠宝」类型。普通/星团基底可随机词缀（官方规则）或手动词缀后发送，星团可设主题/天赋数/孔数/瓦尔；传奇珠宝按自身定义发送（永恒珠宝可选基石与种子）。", OverlayColors.Muted);
        ui.Spacing();

        // 普通 / 传奇 switch (default: 普通)
        ui.Text("珠宝类型");
        ui.SameLine(0f, 8f);
        if (ui.Button(_jewelMode == "normal" ? "● 普通珠宝 / 星团" : "普通珠宝 / 星团", 0f, 0f)) SwitchJewelMode("normal");
        ui.SameLine(0f, 6f);
        if (ui.Button(_jewelMode == "unique" ? "● 传奇珠宝" : "传奇珠宝", 0f, 0f)) SwitchJewelMode("unique");

        ui.Spacing();
        ui.SetNextItemWidth(300f * scale);
        OverlayInputTextResult qr = ui.InputText("##jewel_q", ref _jewelQuery,
            hint: _jewelMode == "unique" ? "传奇珠宝名称 / 中文名 / 首拼 / id（中文可复制后点粘贴）" : "基底名称 / 中文名 / 首拼 / id（中文可复制后点粘贴）",
            maxLength: 64, flags: OverlayInputTextFlags.EnterReturnsTrue);
        ui.SameLine(0f, 6f);
        if (PasteQueryButton(ui, ctx, "jewel_q", ref _jewelQuery, 64)) SearchJewels();
        ui.SameLine(0f, 8f);
        if (ui.Button("搜索珠宝", 0f, 0f) || qr.Submitted || (!_jewelSearched && !_jewelSearching)) SearchJewels();
        ui.SameLine(0f, 8f);
        if (_jewelSearching) ui.TextWrapped("查找中…", OverlayColors.Muted);
        else if (_jewelItems is { } all)
        {
            int shown = 0;
            if (all.ValueKind == JsonValueKind.Array)
                foreach (JsonElement x in all.EnumerateArray())
                    if ((_jewelMode == "unique") == (Str(x, "kind") == "unique")) shown++;
            ui.TextWrapped($"{shown} 条", OverlayColors.Muted);
        }

        ui.Spacing();
        ui.BeginChild("##jewel_list", 0f, 170f * scale, OverlayChildFlags.Borders, OverlayWindowFlags.None);
        if (_jewelItems is { } list && list.ValueKind == JsonValueKind.Array)
        {
            int any = 0;
            for (int i = 0; i < list.GetArrayLength(); i++)
            {
                JsonElement it = list[i];
                bool isUnique = Str(it, "kind") == "unique";
                if ((_jewelMode == "unique") != isUnique) continue;
                any++;
                string tag = isUnique ? "传奇" : (Str(it, "id").Contains("PassiveTreeExpansion", StringComparison.Ordinal) ? "星团" : "基底");
                if (ui.Selectable($"[{tag}] {ItemLabel(it)}##jewel_item_{i}", _jewelSelIdx == i))
                    SelectJewel(it, i);
            }
            if (any == 0)
                ui.TextWrapped(_jewelMode == "unique" ? "没有匹配的传奇珠宝（需要角色在线）" : "没有匹配的珠宝基底", OverlayColors.Muted);
        }
        ui.EndChild();

        ui.Spacing();
        if (_jewelSel is not { } sel)
        {
            ui.TextWrapped("在列表里选中一件珠宝。", OverlayColors.Muted);
            return;
        }

        bool selUnique = Str(sel, "kind") == "unique";

        // selected header + inspect
        DrawIcon(ui, ctx, Str(sel, "icon"), 42f * scale);
        ui.SameLine(0f, 8f);
        ui.BeginGroup();
        ui.TextColored(OverlayColors.Gold, ItemLabel(sel));
        ui.TextWrapped($"{(selUnique ? "传奇珠宝" : "普通/星团基底")} · id {Str(sel, "id")}", OverlayColors.Muted);
        ui.EndGroup();

        if (_jewelInspectLoading)
        {
            ui.Spacing();
            ui.TextWrapped("正在读取珠宝属性…", OverlayColors.Muted);
        }
        else if (_jewelInspect is { } info)
        {
            ui.BeginCollapsingHeader("属性与说明", OverlayTreeNodeFlags.DefaultOpen, null);
            DrawItemInfo(ui, info, scale, showMeta: false);
            ui.EndCollapsingHeader();
        }

        ui.Spacing();
        ui.Text("数量");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(128f * scale);
        int cnt = _jewelCount;
        if (ui.InputInt("##jewel_count", ref cnt, 1)) _jewelCount = Math.Clamp(cnt, 1, 20);

        ui.SameLine(0f, 14f);
        ui.Text("物品等级");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(128f * scale);
        int ilvl = _jewelItemLevel;
        if (ui.InputInt("##jewel_ilvl", ref ilvl, 1)) _jewelItemLevel = Math.Clamp(ilvl, 1, 100);

        if (selUnique)
        {
            DrawJewelUniqueOptions(ui, scale);
            ui.Spacing();
            if (ui.Button("发送到背包（按传奇定义）", 190f, 0f)) SendJewel(sel);
            ui.SameLine(0f, 8f);
            ui.TextWrapped("发送到角色主背包（需要角色在线）；传奇珠宝的名字与外观按定义保留。", OverlayColors.Muted);
            return;
        }

        // 星团基底设置
        if (_jewelInspect is { } ins && Prop(ins, "cluster") is { } cluster && _jewelClusterBase == Str(sel, "id"))
            DrawClusterControls(ui, cluster, scale);

        ui.Spacing();
        ui.Checkbox("随机词缀（按官方规则随机稀有度与词缀）", ref _jewelRandomAffix);
        if (_jewelRandomAffix)
        {
            ui.TextWrapped("已启用随机词缀：发送时由服务端按官方规则随机稀有度（普通 0 条 / 魔法 1–2 条 / 稀有 3–4 条）与词缀；关闭后可手动词缀。", OverlayColors.Muted);
        }
        else
        {
            ui.SameLine(0f, 14f);
            ui.Text("稀有度");
            ui.SameLine(0f, 6f);
            ui.SetNextItemWidth(140f * scale);
            ui.Combo("##jewel_rarity", ref _jewelRarityIdx, JewelRarityLabels);
            ui.SameLine(0f, 14f);
            ui.Checkbox("最高的发（每条词缀取 T1 最高值）", ref _jewelMaxValues);
            ui.Spacing();

            if (ui.Button(_showJewelModPicker ? "收起词缀库" : "添加词缀…", 0f, 0f))
            {
                _showJewelModPicker = !_showJewelModPicker;
                if (_showJewelModPicker) EnsureJewelModCatalog(Str(sel, "id"));
            }
            ui.SameLine(0f, 8f);
            ui.TextWrapped($"已手动添加 {_jewelMods.Count} 条；取消勾选＝不发送该条，数值可逐条修改。", OverlayColors.Muted);

            if (_showJewelModPicker) DrawJewelModPicker(ui, scale);

            ui.Spacing();
            for (int mi = 0; mi < _jewelMods.Count; mi++)
            {
                EquipDraftMod m = _jewelMods[mi];
                string text = m.Text.Length > 0 ? CleanAffix(m.Text) : m.Id;
                ui.PushId("jmod_" + mi);
                ui.Checkbox("##jmod_on", ref m.Include);
                ui.SameLine(0f, 6f);
                ui.TextColored(m.Include ? OverlayColors.Text : OverlayColors.Muted, text);
                ui.SameLine(0f, 8f);
                if (ui.SmallButton("移除"))
                {
                    _jewelMods.RemoveAt(mi);
                    ui.PopId();
                    mi--;
                    continue;
                }
                ui.TextWrapped($"  {m.Id} · {m.Section}", OverlayColors.Muted);
                for (int vi = 0; vi < m.Values.Count; vi++)
                {
                    EquipDraftVal v = m.Values[vi];
                    if (vi > 0) ui.SameLine(0f, 10f);
                    else { ui.SameLine(0f, 8f); }
                    int val = v.Value;
                    ui.SetNextItemWidth(128f * scale);
                    if (ui.InputInt("##jmod_v_" + vi, ref val, 1)) v.Value = val;
                    ui.SameLine(0f, 4f);
                    string range = v.Min == v.Max ? NumStr(v.Min) : $"{NumStr(v.Min)}–{NumStr(v.Max)}";
                    ui.TextWrapped($"范围 {range}", OverlayColors.Muted);
                }
                ui.Separator();
                ui.PopId();
            }
            if (_jewelMods.Count == 0)
                ui.TextWrapped("（还没有手动词缀；请点「添加词缀…」加入词缀，或把稀有度选成「普通 normal」，或重新勾选随机词缀）", OverlayColors.Muted);
        }

        ui.Spacing();
        if (ui.Button("发送到背包", 130f, 0f)) SendJewel(sel);
        ui.SameLine(0f, 8f);
        ui.TextWrapped("发送到角色主背包（需要角色在线）。", OverlayColors.Muted);
    }

    void SwitchJewelMode(string mode)
    {
        if (_jewelMode == mode) return;
        _jewelMode = mode;
        _jewelSelIdx = -1;
        _jewelSel = null;
        _jewelInspect = null;
        _jewelInspectLoading = false;
        _jewelMods.Clear();
        _jewelModCatalog = null;
        _jewelModCatalogBase = "";
        _showJewelModPicker = false;
    }

    void DrawJewelUniqueOptions(IOverlayDraw ui, float scale)
    {
        if (_jewelInspect is not { } info || Prop(info, "timeless") is not { } timeless) return;
        ui.SeparatorText("永恒珠宝设置");
        JsonElement variants = Prop(timeless, "variants") ?? EmptyArray;
        int n = variants.ValueKind == JsonValueKind.Array ? variants.GetArrayLength() : 0;
        int defIdx = Int(timeless, "defaultIndex");
        int seedMin = Int(timeless, "seedMin");
        int seedMax = Int(timeless, "seedMax");
        int mult = Int(timeless, "seedMultiplier", 1);

        string defName = "";
        for (int i = 0; i < n; i++)
        {
            JsonElement v = variants[i];
            if (Int(v, "index") == defIdx)
            {
                string zh = Str(v, "nameZh"), en = Str(v, "name");
                defName = zh.Length > 0 ? zh : en;
                break;
            }
        }
        string[] labels = new string[n + 1];
        labels[0] = defName.Length > 0 ? $"默认（{defName}）" : "默认基石";
        for (int i = 0; i < n; i++)
        {
            JsonElement v = variants[i];
            string zh = Str(v, "nameZh"), en = Str(v, "name");
            labels[i + 1] = $"{(zh.Length > 0 ? zh : en)}（编号 {Int(v, "index")}）";
        }
        if (_jewelTimelessIdx < -1 || _jewelTimelessIdx >= n) _jewelTimelessIdx = -1;
        int sel = _jewelTimelessIdx + 1;
        ui.Text("基石");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(300f * scale);
        if (ui.Combo("##jewel_timeless", ref sel, labels)) _jewelTimelessIdx = sel - 1;

        ui.SameLine(0f, 14f);
        ui.Text("种子");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(128f * scale);
        int sd = _jewelSeed;
        if (ui.InputInt("##jewel_seed", ref sd, 1)) _jewelSeed = Math.Clamp(sd, 0, Math.Max(0, seedMax));

        string seedHint = seedMax > seedMin
            ? $"0 = 随机（显示范围 {seedMin}–{seedMax}{(mult > 1 ? $"，存储值 ×1/{mult}" : "")}）"
            : "0 = 随机";
        ui.SameLine(0f, 8f);
        ui.TextWrapped(seedHint, OverlayColors.Muted);
        ui.TextWrapped("选一个基石或保持默认；种子留空/0 随机。每次发送按所选基石各发一份。", OverlayColors.Muted);
    }

    void DrawClusterControls(IOverlayDraw ui, JsonElement cluster, float scale)
    {
        ui.SeparatorText("星团基底设置");
        string sizeName = Str(cluster, "sizeName");
        string sizeZh = sizeName switch { "large" => "大型", "medium" => "中型", "small" => "小型", _ => sizeName };
        int minP = Int(cluster, "minPassives");
        int maxP = Int(cluster, "maxPassives");
        int sockets = Int(cluster, "sockets");
        JsonElement themes = Prop(cluster, "themes") ?? EmptyArray;
        int themeCount = themes.ValueKind == JsonValueKind.Array ? themes.GetArrayLength() : 0;

        string[] labels = new string[themeCount + 2];
        labels[0] = "随机（按尺寸）";
        labels[1] = "无主题（none，小天赋为空）";
        for (int i = 0; i < themeCount; i++)
            labels[i + 2] = Str(themes[i], "name");
        _jewelClusterThemeIdx = Math.Clamp(_jewelClusterThemeIdx, 0, labels.Length - 1);

        ui.Text("主题");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(300f * scale);
        ui.Combo("##jewel_cluster_theme", ref _jewelClusterThemeIdx, labels);
        ui.SameLine(0f, 8f);
        ui.TextWrapped($"共 {themeCount} 种可选主题", OverlayColors.Muted);

        ui.Text("天赋数");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(128f * scale);
        int pv = _jewelClusterPassives;
        if (ui.InputInt("##jewel_cluster_passives", ref pv, 1))
            _jewelClusterPassives = pv <= 0 ? 0 : Math.Clamp(pv, minP, Math.Max(minP, maxP));
        ui.SameLine(0f, 8f);
        ui.TextWrapped($"0 = 随机（范围 {minP}–{maxP}）", OverlayColors.Muted);

        _jewelClusterSockets = Math.Clamp(_jewelClusterSockets, 0, Math.Max(0, sockets));
        ui.Text("孔数");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(128f * scale);
        int sv = _jewelClusterSockets;
        if (ui.InputInt("##jewel_cluster_sockets", ref sv, 1))
            _jewelClusterSockets = Math.Clamp(sv, 0, Math.Max(0, sockets));
        ui.SameLine(0f, 8f);
        ui.TextWrapped(sockets <= 0 ? "该基底没有珠宝孔（0）" : $"范围 0–{sockets}（默认 {sockets}）", OverlayColors.Muted);

        ui.SameLine(0f, 14f);
        ui.Checkbox("瓦尔（随机 +1 条瓦尔隐式并标记腐化）", ref _jewelClusterVaal);
        ui.TextWrapped($"{sizeZh}星团：主题 / 天赋数 / 孔数由基底附魔决定并影响可出词缀；随机词缀与手动词缀都会按这里的设置发送。", OverlayColors.Muted);
    }

    void SearchJewels()
    {
        _jewelSearched = true;
        long seq = ++_jewelSeq;
        _jewelSearching = true;
        string url = "/api/catalog/items?cat=" + Uri.EscapeDataString("珠宝") + "&q=" + Uri.EscapeDataString(_jewelQuery.Trim());
        Get(url, el =>
        {
            if (seq != _jewelSeq) return;
            _jewelSearching = false;
            if (IsOk(el))
            {
                _jewelItems = Prop(el, "items");
                _jewelSelIdx = -1;
                _jewelSel = null;
                _jewelInspect = null;
                _jewelInspectLoading = false;
                _jewelMods.Clear();
                _jewelModCatalog = null;
                _jewelModCatalogBase = "";
                _showJewelModPicker = false;
            }
            else
            {
                _jewelItems = null;
                Notify("珠宝搜索失败：" + Err(el), OverlayColors.Bad);
            }
        });
    }

    void SelectJewel(JsonElement it, int idx)
    {
        _jewelSelIdx = idx;
        _jewelSel = it.Clone();
        _jewelInspect = null;
        _jewelInspectLoading = true;
        _jewelCount = 1;
        _jewelMods.Clear();
        _jewelModCatalog = null;
        _jewelModCatalogBase = "";
        _showJewelModPicker = false;
        _jewelModFilter = "";
        _jewelClusterThemeIdx = 0;
        _jewelClusterPassives = 0;
        _jewelClusterSockets = 0;
        _jewelClusterVaal = false;
        _jewelClusterBase = "";
        _jewelTimelessIdx = -1;
        _jewelSeed = 0;

        string kind = Str(it, "kind");
        bool isUnique = kind == "unique";
        string baseId = Str(it, "id");
        string url;
        if (isUnique)
        {
            string uniq = Str(it, "unique") is { Length: > 0 } u ? u : Str(it, "name") is { Length: > 0 } n ? n : baseId;
            url = "/api/catalog/inspect?unique=" + Uri.EscapeDataString(uniq);
        }
        else
        {
            url = "/api/catalog/inspect?base=" + Uri.EscapeDataString(baseId);
        }
        long seq = ++_jewelInspectSeq;
        Get(url, el =>
        {
            if (seq != _jewelInspectSeq) return;
            _jewelInspectLoading = false;
            if (!IsOk(el) || Prop(el, "item") is not { } info)
            {
                if (!IsTransport(el)) Notify("读取珠宝属性失败：" + Err(el), OverlayColors.Bad);
                return;
            }
            _jewelInspect = info;
            if (!isUnique)
            {
                if (Prop(info, "cluster") is { } cluster)
                {
                    _jewelClusterBase = baseId;
                    _jewelClusterSockets = Int(cluster, "sockets");
                    _jewelClusterThemeIdx = 0;
                    _jewelClusterPassives = 0;
                    _jewelClusterVaal = false;
                }
                EnsureJewelModCatalog(baseId);
            }
        });
    }

    void EnsureJewelModCatalog(string baseId)
    {
        if (baseId.Length == 0 || _jewelModCatalogInFlight) return;
        if (string.Equals(_jewelModCatalogBase, baseId, StringComparison.Ordinal) && _jewelModCatalog is not null) return;
        _jewelModCatalogInFlight = true;
        string wanted = baseId;
        Get("/api/catalog/mods?base=" + Uri.EscapeDataString(baseId), el =>
        {
            _jewelModCatalogInFlight = false;
            if (_jewelSel is not { } cur || !string.Equals(Str(cur, "id"), wanted, StringComparison.Ordinal))
            {
                if (!IsOk(el) && !IsTransport(el)) Notify("读取珠宝词缀库失败：" + Err(el), OverlayColors.Bad);
                return;
            }
            if (IsOk(el))
            {
                _jewelModCatalogBase = wanted;
                _jewelModCatalog = Prop(el, "groups");
            }
            else
            {
                Notify("读取珠宝词缀库失败：" + Err(el), OverlayColors.Bad);
            }
        });
    }

    void AddJewelDraftMod(JsonElement m, string groupName)
    {
        var dm = new EquipDraftMod
        {
            Id = Str(m, "id"),
            Text = Str(m, "text"),
            Section = groupName.ToLowerInvariant() switch
            {
                "implicit" or "corrupted" => "implicit",
                "enchant" => "enchant",
                _ => "explicit",
            },
            Include = true,
        };
        if (Prop(m, "stats") is { } stats && stats.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement s in stats.EnumerateArray())
            {
                int min = Int(s, "min");
                int max = Int(s, "max", min);
                int lo = Math.Min(min, max), hi = Math.Max(min, max);
                int val = _jewelMaxValues ? hi : Math.Clamp(min, lo, hi);
                dm.Values.Add(new EquipDraftVal { Value = val, Min = min, Max = max });
            }
        }
        _jewelMods.Add(dm);
    }

    void DrawJewelModPicker(IOverlayDraw ui, float scale)
    {
        if (_jewelModCatalogInFlight)
        {
            ui.TextWrapped("正在读取该基底的词缀库…", OverlayColors.Muted);
            return;
        }
        if (_jewelModCatalog is not { } groups || groups.ValueKind != JsonValueKind.Object)
        {
            ui.TextWrapped("词缀库尚未加载。", OverlayColors.Muted);
            return;
        }

        ui.SetNextItemWidth(300f * scale);
        ui.InputText("##jewel_modfilter", ref _jewelModFilter, hint: "筛选词缀名称（支持首拼）/ id / 说明", maxLength: 64);
        ui.SameLine(0f, 8f);
        ui.TextWrapped("点击一条词缀加入下方列表。", OverlayColors.Muted);

        ui.BeginChild("##jewel_modlist", 0f, 190f * scale, OverlayChildFlags.Borders, OverlayWindowFlags.None);
        string filter = _jewelModFilter.Trim();
        int shown = 0;
        bool done = false;
        foreach (JsonProperty group in groups.EnumerateObject())
        {
            if (done) break;
            if (group.Value.ValueKind != JsonValueKind.Array || group.Value.GetArrayLength() == 0) continue;
            bool headerShown = false;
            foreach (JsonElement m in group.Value.EnumerateArray())
            {
                string id = Str(m, "id");
                if (id.Length == 0) continue;
                string zh = Str(m, "nameZh");
                string en = Str(m, "name");
                string text = CleanAffix(Str(m, "text"));
                if (filter.Length > 0
                    && !PanelPinyin.Match(id, filter)
                    && !PanelPinyin.Match(zh, filter)
                    && !PanelPinyin.Match(en, filter)
                    && !PanelPinyin.Match(text, filter))
                    continue;
                if (shown >= 120)
                {
                    ui.TextWrapped("（条目较多，请输入筛选词缩小范围）", OverlayColors.Muted);
                    done = true;
                    break;
                }
                if (!headerShown)
                {
                    ui.TextColored(OverlayColors.Accent, "— " + JewelGroupLabel(group.Name) + " —");
                    headerShown = true;
                }
                shown++;
                string label = (zh.Length > 0 ? zh : en.Length > 0 ? en : id) + (text.Length > 0 ? "：" + text : "") + "##jewelmod_" + shown;
                if (ui.Selectable(label, false))
                {
                    AddJewelDraftMod(m, group.Name);
                    _showJewelModPicker = false;
                    done = true;
                    break;
                }
            }
        }
        if (shown == 0 && !done) ui.TextWrapped("没有匹配的词缀", OverlayColors.Muted);
        ui.EndChild();
    }

    string JewelClusterThemeValue(JsonElement cluster)
    {
        if (_jewelClusterThemeIdx <= 0) return "";
        if (_jewelClusterThemeIdx == 1) return "none";
        if (Prop(cluster, "themes") is { } themes && themes.ValueKind == JsonValueKind.Array)
        {
            int i = _jewelClusterThemeIdx - 2;
            if (i >= 0 && i < themes.GetArrayLength())
                return Str(themes[i], "value");
        }
        return "";
    }

    void SendJewel(JsonElement sel)
    {
        if (!_online)
        {
            Notify("没有角色在线，无法发送珠宝。", OverlayColors.Bad);
            return;
        }
        if (!_allowEdits)
        {
            Notify("服务端已关闭写入（allowEdits=false）。", OverlayColors.Bad);
            return;
        }
        bool isUnique = Str(sel, "kind") == "unique";
        if (_jewelInspect is not { } info)
        {
            Notify("正在读取该珠宝的属性，请稍候再点发送。", OverlayColors.Warn);
            return;
        }

        string baseId;
        string uniqueName = "";
        if (isUnique)
        {
            uniqueName = Str(info, "name") is { Length: > 0 } nm ? nm : Str(sel, "unique") is { Length: > 0 } u ? u : Str(sel, "name");
            baseId = Str(info, "baseId");
            if (baseId.Length == 0 && Prop(info, "spec") is { } sp) baseId = Str(sp, "base");
            if (baseId.Length == 0)
            {
                Notify("读取不到该传奇珠宝的基底信息，请重新选择后再试。", OverlayColors.Bad);
                return;
            }
        }
        else
        {
            baseId = Str(sel, "id");
        }

        bool randomMode = !isUnique && _jewelRandomAffix;
        string rarity = isUnique ? "unique" : randomMode ? "rare" : JewelRarities[Math.Clamp(_jewelRarityIdx, 0, JewelRarities.Length - 1)];
        JsonElement? cluster = !isUnique && _jewelClusterBase == baseId ? Prop(info, "cluster") : null;

        if (!isUnique && !randomMode)
        {
            int activeMods = _jewelMods.Count(m => m.Include && m.Id.Length > 0);
            if (cluster is null && activeMods == 0 && rarity != "normal")
            {
                Notify("手动词缀模式：请先点「添加词缀…」加入词缀，或把稀有度选成「普通 normal」，或重新勾选随机词缀。", OverlayColors.Warn);
                return;
            }
        }

        var spec = new Dictionary<string, object?>
        {
            ["base"] = baseId,
            ["rarity"] = rarity,
            ["itemLevel"] = Math.Clamp(_jewelItemLevel, 1, 100),
            ["quality"] = 0,
            ["identified"] = true,
            ["randomAffix"] = randomMode,
        };

        if (!isUnique && !randomMode)
        {
            var mods = new List<Dictionary<string, object?>>();
            foreach (EquipDraftMod m in _jewelMods)
            {
                if (!m.Include || m.Id.Length == 0) continue;
                var values = new List<int>();
                foreach (EquipDraftVal v in m.Values)
                    values.Add(_jewelMaxValues ? Math.Max(v.Min, v.Max) : v.Value);
                var one = new Dictionary<string, object?>
                {
                    ["id"] = m.Id,
                    ["values"] = values.ToArray(),
                };
                string sec = m.Section.ToLowerInvariant();
                if (sec is "implicit" or "explicit" or "enchant" or "scourge" or "hidden") one["section"] = sec;
                mods.Add(one);
            }
            spec["mods"] = mods;
        }
        else
        {
            spec["mods"] = Array.Empty<object>();
        }

        if (cluster is { } clusterInfo)
        {
            spec["cluster"] = new Dictionary<string, object?>
            {
                ["theme"] = JewelClusterThemeValue(clusterInfo),
                ["passives"] = _jewelClusterPassives > 0 ? _jewelClusterPassives : null,
                ["sockets"] = _jewelClusterSockets,
                ["vaal"] = _jewelClusterVaal,
            };
            if (_jewelClusterVaal) spec["vaal"] = true;
        }

        string variant = "";
        int seed = 0;
        if (isUnique && Prop(info, "timeless") is { } timeless)
        {
            if (_jewelTimelessIdx >= 0 && Prop(timeless, "variants") is { } variants
                && variants.ValueKind == JsonValueKind.Array && _jewelTimelessIdx < variants.GetArrayLength())
                variant = Int(variants[_jewelTimelessIdx], "index").ToString();
            seed = Math.Max(0, _jewelSeed);
        }

        var body = new Dictionary<string, object?>
        {
            ["unique"] = isUnique ? uniqueName : "",
            ["variant"] = variant,
            ["seed"] = seed,
            ["spec"] = spec,
            ["count"] = Math.Clamp(_jewelCount, 1, 20),
        };
        string sentKind = isUnique ? "传奇珠宝" : randomMode ? "随机词缀珠宝" : cluster is not null ? "星团珠宝" : "珠宝";
        Post("/api/jewel_send", body, el =>
        {
            if (IsOk(el))
            {
                string warning = Str(el, "warning") is { Length: > 0 } w ? $"（{w}）" : "";
                string extra = variant.Length > 0 ? $"（基石 {variant}）" : "";
                Report(el, $"已发送 {Int(el, "added")} 件{sentKind}{extra}到背包{warning}");
            }
            else
            {
                Report(el, "");
            }
        });
    }
}
