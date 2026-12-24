using System.Text;
using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

public sealed partial class GmBridgePanelMod
{
    static readonly string[] GiveCats =
        ["全部", "装备", "通货", "赛季", "技能石", "精华", "地图", "碎片", "药剂", "命运卡", "蓝图", "海图", "其它"];

    static readonly Dictionary<string, string[]> GiveSubs = new(StringComparer.Ordinal)
    {
        ["装备"] = ["", "普通", "传奇", "秽生", "退化", "随机物品"],
        ["通货"] = ["", "通用", "异界", "联盟", "孕育石", "文身", "符文", "魔瓶", "其它"],
        ["赛季"] = ["", "地心", "菌潮", "迷雾", "裂隙", "致命贪婪", "永生禁域"],
        ["技能石"] = ["", "红色", "绿色", "蓝色", "白色", "改造技能", "卓越技能"],
        ["地图"] = ["", "传奇", "特殊", "普通"],
        ["碎片"] = ["", "通用", "圣甲虫", "永火", "古灵", "裂隙", "其它"],
        ["药剂"] = ["", "药水", "萃取物"],
    };

    int _giveCatIdx;
    int _giveSubIdx;
    string _giveQuery = "";
    long _giveSeq;
    bool _giveSearching;
    bool _giveAutoSearched;
    JsonElement? _giveItems;
    JsonElement? _giveSel;
    int _giveSelIdx = -1;
    int _giveCount = 1;
    int _giveAffixes;
    int _giveItemLevel = 86;
    int _giveQuality;
    int _giveGemLevel = 1;
    bool _giveVaal, _giveLegendary, _giveMutated, _giveInfluence, _giveInfamous, _giveVeiled, _giveEnchant, _giveDoubleVaal, _giveGemCorrupt;
    bool _giveMaxRoll;

    // selected item detail (/api/catalog/inspect) and potion tiers (/api/catalog/flask_tiers)
    JsonElement? _giveInspect;
    bool _giveInspectLoading;
    long _giveInspectSeq;
    JsonElement? _giveTiers;
    bool _giveTiersLoading;
    int _giveTierIdx = -1;

    static string ItemLabel(JsonElement it)
    {
        string zh = Str(it, "nameZh");
        string en = Str(it, "name");
        string disp = zh.Length > 0 ? zh : en;
        if (zh.Length > 0 && en.Length > 0 && !string.Equals(zh, en, StringComparison.Ordinal))
            disp += "（" + en + "）";
        return disp;
    }

    static string KindLabel(string kind) => kind switch
    {
        "unique" => "传奇",
        "gem" => "技能石",
        "stackable" => "可堆叠",
        "base" => "基底",
        "flask" => "药剂",
        _ => kind,
    };

    static string CleanAffix(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c == '<')
            {
                int close = s.IndexOf('>', i + 1);
                if (close > i) { i = close; continue; }
            }
            if (c == '{' && i + 1 < s.Length && s[i + 1] == '{') { i++; continue; }
            if (c == '}' && i + 1 < s.Length && s[i + 1] == '}') { i++; continue; }
            sb.Append(c);
        }
        string t = sb.ToString().Trim();
        if (t.StartsWith("▽ ", StringComparison.Ordinal) || t.StartsWith("▲ ", StringComparison.Ordinal))
            t = t[2..].TrimStart();
        return t;
    }

    static int IntAt(JsonElement arr, int index, int fallback = 0)
    {
        if (arr.ValueKind != JsonValueKind.Array || index < 0 || index >= arr.GetArrayLength()) return fallback;
        JsonElement v = arr[index];
        return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : fallback;
    }

    static double DblAt(JsonElement arr, int index, double fallback = 0)
    {
        if (arr.ValueKind != JsonValueKind.Array || index < 0 || index >= arr.GetArrayLength()) return fallback;
        JsonElement v = arr[index];
        return v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double n) ? n : fallback;
    }

    static string NumStr(double v) => Math.Abs(v - Math.Round(v)) < 0.0001 ? ((long)Math.Round(v)).ToString() : v.ToString("0.##");

    /// <summary>Draws the inspect payload: basic stats, weapon/defence/flask/gem rows, description, flavour and mods.</summary>
    void DrawItemInfo(IOverlayDraw ui, JsonElement info, float scale, bool showMeta = true)
    {
        float labelW = 92f * scale;
        void Row(string k, string v)
        {
            if (v.Length == 0) return;
            ui.TextWrapped(k, OverlayColors.Muted);
            ui.SameLine(labelW, 4f);
            ui.Text(v);
        }

        string kind = Str(info, "kind");
        string cat = Str(info, "cat");
        string sub = Str(info, "sub");
        string cls = Str(info, "classZh");
        if (showMeta)
        {
            var meta = new List<string>();
            if (cat.Length > 0) meta.Add(cat);
            if (sub.Length > 0) meta.Add(sub);
            if (cls.Length > 0 && cls != cat) meta.Add(cls);
            string id = Str(info, "id");
            if (id.Length > 0) meta.Add("id " + id);
            if (meta.Count > 0) ui.TextWrapped(string.Join(" · ", meta), OverlayColors.Muted);
            ui.Spacing();
        }

        Row("分类", cat + (cat == "装备" && cls.Length > 0 ? " · " + cls : ""));
        int drop = Int(info, "dropLevel");
        if (drop > 0) Row("掉落等级", drop.ToString());
        if (Bool(info, "corrupted")) Row("状态", "已腐化");

        if (Prop(info, "requirements") is { } req && req.ValueKind == JsonValueKind.Array)
        {
            int str = IntAt(req, 0), dex = IntAt(req, 1), intel = IntAt(req, 2);
            if (str > 0 || dex > 0 || intel > 0)
                Row("需求", $"力量 {str} · 敏捷 {dex} · 智慧 {intel}");
        }

        if (Prop(info, "weapon") is { } w)
        {
            if (Prop(w, "damage") is { } dmg && dmg.ValueKind == JsonValueKind.Array && dmg.GetArrayLength() >= 2)
            {
                double lo = DblAt(dmg, 0), hi = DblAt(dmg, 1);
                Row("物理伤害", Math.Abs(lo - hi) < 0.001 ? NumStr(lo) : $"{NumStr(lo)}–{NumStr(hi)}");
            }
            double aps = Dbl(w, "aps");
            if (aps > 0) Row("攻击速度", NumStr(aps) + " 次/秒");
            double crit = Dbl(w, "crit");
            if (crit > 0) Row("暴击率", NumStr(crit) + "%");
            double range = Dbl(w, "range");
            if (range > 0) Row("武器范围", NumStr(range));
        }
        double block = Dbl(info, "shieldBlock");
        if (block > 0) Row("格挡", NumStr(block) + "%");

        if (Prop(info, "defences") is { } def)
        {
            var parts = new List<string>();
            void AddDef(string key, string label)
            {
                if (Prop(def, key) is { } arr && arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() >= 2)
                {
                    double a = DblAt(arr, 0), b = DblAt(arr, 1);
                    if (b > 0) parts.Add(label + " " + (Math.Abs(a - b) < 0.001 ? NumStr(a) : $"{NumStr(a)}–{NumStr(b)}"));
                }
            }
            AddDef("armour", "护甲");
            AddDef("evasion", "闪避");
            AddDef("energyShield", "能量护盾");
            AddDef("ward", "守卫");
            if (parts.Count > 0) Row("防御", string.Join(" · ", parts));
        }

        int maxStack = Int(info, "maxStack");
        if (maxStack > 1) Row("堆叠", "最多 " + maxStack);

        if (Prop(info, "flask") is { } f)
        {
            double life = Dbl(f, "life"), mana = Dbl(f, "mana"), secs = Dbl(f, "seconds");
            if (life > 0) Row("恢复生命", NumStr(life));
            if (mana > 0) Row("恢复魔力", NumStr(mana));
            if (secs > 0) Row("恢复耗时", NumStr(secs) + " 秒");
            double maxCharges = Dbl(f, "maxCharges");
            if (maxCharges > 0) Row("充能", $"每次消耗 {NumStr(Dbl(f, "chargesPerUse"))} · 上限 {NumStr(maxCharges)}");
        }

        if (Prop(info, "gem") is { } g)
        {
            var traits = new List<string> { Bool(g, "support") ? "辅助技能石" : "主动技能石" };
            if (Bool(g, "vaal")) traits.Add("瓦尔");
            if (Bool(g, "awakened")) traits.Add("觉醒");
            if (Bool(g, "transfigured")) traits.Add("改造");
            if (Bool(g, "exceptional")) traits.Add("卓越");
            Row("类型", string.Join(" · ", traits));
            int maxLv = Int(g, "maxLevel");
            if (maxLv > 0) Row("等级上限", maxLv.ToString());
            int qMax = Int(g, "qualityMax");
            if (qMax > 0) Row("品质上限", qMax + "%");
        }

        if (Prop(info, "tincture") is { } t)
        {
            string buff = Str(t, "buffName");
            if (buff.Length == 0) buff = Str(t, "buff");
            if (buff.Length > 0) Row("增益", buff);
            double interval = Dbl(t, "interval"), cooldown = Dbl(t, "cooldown");
            if (interval > 0) Row("减益间隔", NumStr(interval) + " 秒");
            if (cooldown > 0) Row("冷却", NumStr(cooldown) + " 秒");
        }

        string desc = Str(info, "desc");
        if (desc.Length == 0) desc = Str(info, "descEn");
        if (desc.Length > 0)
        {
            ui.Spacing();
            ui.TextWrapped("说明", OverlayColors.Muted);
            ui.TextWrapped(desc, null);
        }
        string flavour = Str(info, "flavour");
        if (flavour.Length == 0) flavour = Str(info, "flavourEn");
        if (flavour.Length > 0)
        {
            ui.Spacing();
            ui.TextWrapped("风味", OverlayColors.Muted);
            ui.TextWrapped(flavour, null);
        }

        if (Prop(info, "mods") is { } mods && mods.ValueKind == JsonValueKind.Array && mods.GetArrayLength() > 0)
        {
            ui.Spacing();
            ui.TextWrapped(kind == "unique" ? "词缀" : "固有词缀", OverlayColors.Muted);
            int shown = 0;
            uint color = kind == "unique" ? OverlayColors.Accent : OverlayColors.Text;
            foreach (JsonElement m in mods.EnumerateArray())
            {
                string text = CleanAffix(Str(m, "text"));
                if (text.Length == 0) text = CleanAffix(Str(m, "textEn"));
                if (text.Length == 0) continue;
                if (shown >= 40)
                {
                    ui.TextWrapped("…（其余词缀省略）", OverlayColors.Muted);
                    break;
                }
                ui.TextColored(color, "· " + text);
                shown++;
            }
        }
    }

    void DrawGivePage(IOverlayDraw ui, IClientContext ctx)
    {
        float scale = LayoutScale(ui);

        // category / sub-category / search
        bool changed = false;
        ui.Text("分类");
        ui.SameLine(0f, 6f);
        ui.SetNextItemWidth(150f * scale);
        if (ui.Combo("##give_cat", ref _giveCatIdx, GiveCats))
        {
            _giveSubIdx = 0;
            changed = true;
        }
        string cat = _giveCatIdx > 0 && _giveCatIdx < GiveCats.Length ? GiveCats[_giveCatIdx] : "";
        string[] subs = GiveSubs.TryGetValue(cat, out string[]? foundSubs) ? foundSubs : [""];
        if (_giveSubIdx >= subs.Length) _giveSubIdx = 0;
        if (subs.Length > 1)
        {
            string[] subLabels = subs.Select(s => s.Length == 0 ? "全部" : s).ToArray();
            ui.SameLine(0f, 10f);
            ui.Text("子类");
            ui.SameLine(0f, 6f);
            ui.SetNextItemWidth(150f * scale);
            if (ui.Combo("##give_sub", ref _giveSubIdx, subLabels)) changed = true;
        }
        ui.SameLine(0f, 10f);
        ui.Text("搜索");
        ui.SameLine(0f, 6f);
        ui.SetNextItemWidth(240f * scale);
        OverlayInputTextResult qr = ui.InputText("##give_q", ref _giveQuery, hint: "名称 / 中文名 / 首拼(如 md=磨刀石) / id（中文可复制后点粘贴）", maxLength: 64,
            flags: OverlayInputTextFlags.EnterReturnsTrue);
        ui.SameLine(0f, 6f);
        if (PasteQueryButton(ui, ctx, "give_q", ref _giveQuery, 64)) changed = true;
        ui.SameLine(0f, 8f);
        if (ui.Button("搜索", 0f, 0f) || qr.Submitted) changed = true;
        ui.SameLine(0f, 8f);
        if (_giveSearching) ui.TextWrapped("查找中…", OverlayColors.Muted);
        else if (_giveItems is { } shown) ui.TextWrapped($"{shown.GetArrayLength()} 条", OverlayColors.Muted);

        if (changed || (!_giveAutoSearched && _giveItems is null && !_giveSearching))
        {
            _giveAutoSearched = true;
            SearchGive();
        }

        ui.Spacing();

        // results list + selected-item description side by side
        float areaH = Math.Clamp(380f * scale, 240f, 520f);
        float listW = Math.Clamp(470f * scale, 300f, 620f);
        ui.BeginChild("##give_list", listW, areaH, OverlayChildFlags.Borders, OverlayWindowFlags.None);
        if (_giveItems is { } list && list.ValueKind == JsonValueKind.Array)
        {
            int count = list.GetArrayLength();
            if (count == 0) ui.TextWrapped("没有匹配的物品", OverlayColors.Muted);
            for (int i = 0; i < count; i++)
            {
                JsonElement it = list[i];
                string label = $"{ItemLabel(it)}##give_item_{i}";
                if (ui.Selectable(label, _giveSelIdx == i))
                {
                    SelectGive(it, i);
                }
            }
        }
        else if (!_giveSearching)
        {
            ui.TextWrapped("选择分类或输入关键字后点搜索。", OverlayColors.Muted);
        }
        ui.EndChild();

        ui.SameLine(0f, 8f);

        ui.BeginChild("##give_detail", 0f, areaH, OverlayChildFlags.Borders, OverlayWindowFlags.None);
        if (_giveSel is { } selDetail)
            DrawGiveDetail(ui, ctx, selDetail, scale);
        else
            ui.TextWrapped("在列表里选中一件物品，这里显示它的属性与说明。", OverlayColors.Muted);
        ui.EndChild();

        ui.Spacing();

        if (_giveSel is not { } sel)
        {
            ui.TextWrapped("在列表里选中一件物品，再设置选项并发送到背包。", OverlayColors.Muted);
            return;
        }

        string kind = Str(sel, "kind");
        string scat = Str(sel, "cat");
        bool isGem = kind == "gem";
        bool isUnique = kind == "unique";
        bool isStackable = kind == "stackable";
        bool isRandom = Str(sel, "sub") == "随机物品" || Str(sel, "id").EndsWith("Gamble", StringComparison.OrdinalIgnoreCase);
        bool isEquip = scat == "装备";
        bool isFlask = scat == "药剂" && !isUnique;
        bool isMap = scat == "地图";
        bool moddable = (cat.Length == 0 || isEquip || isMap) && !isGem && !isUnique && !isStackable && !isRandom;

        // count + type-specific numeric fields
        ui.Text("数量");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(128f * scale);
        int countBuf = _giveCount;
        if (ui.InputInt("##give_count", ref countBuf, 1)) _giveCount = Math.Clamp(countBuf, 1, 9999);

        if (isGem)
        {
            ui.SameLine(0f, 14f);
            ui.Text("宝石等级");
            ui.SameLine(0f, 8f);
            ui.SetNextItemWidth(128f * scale);
            int lv = _giveGemLevel;
            if (ui.InputInt("##give_gemlevel", ref lv, 1)) _giveGemLevel = Math.Clamp(lv, 1, 40);
            ui.SameLine(0f, 14f);
            ui.Text("品质%");
            ui.SameLine(0f, 8f);
            ui.SetNextItemWidth(128f * scale);
            int q = _giveQuality;
            if (ui.InputInt("##give_quality", ref q, 1)) _giveQuality = Math.Clamp(q, 0, 50);
            ui.SameLine(0f, 12f);
            ui.Checkbox("腐化（等级上限+1、品质上限至少 23%）", ref _giveGemCorrupt);
        }
        else if (isFlask)
        {
            ui.SameLine(0f, 14f);
            ui.Text("品质%");
            ui.SameLine(0f, 8f);
            ui.SetNextItemWidth(128f * scale);
            int q = _giveQuality;
            if (ui.InputInt("##give_quality", ref q, 1)) _giveQuality = Math.Clamp(q, 0, 50);
        }

        if (isFlask)
        {
            ui.Spacing();
            ui.Text("等阶");
            ui.SameLine(0f, 8f);
            if (_giveTiersLoading)
            {
                ui.TextWrapped("正在读取药剂等阶…", OverlayColors.Muted);
            }
            else if (_giveTiers is { } ts && ts.ValueKind == JsonValueKind.Array && ts.GetArrayLength() > 0)
            {
                int tierCount = ts.GetArrayLength();
                if (tierCount > 1)
                {
                    var labels = new string[tierCount];
                    for (int i = 0; i < tierCount; i++)
                    {
                        JsonElement t = ts[i];
                        string zh = Str(t, "nameZh");
                        string en = Str(t, "name");
                        labels[i] = $"Lv{Int(t, "level")} · {(zh.Length > 0 ? zh : en)}";
                    }
                    if (_giveTierIdx < 0 || _giveTierIdx >= tierCount) _giveTierIdx = tierCount - 1;
                    ui.SetNextItemWidth(280f * scale);
                    int ti = _giveTierIdx;
                    if (ui.Combo("##give_tier", ref ti, labels) && ti != _giveTierIdx)
                    {
                        _giveTierIdx = ti;
                        string tierBase = Str(ts[ti], "id");
                        LoadGiveInspect("/api/catalog/inspect?base=" + Uri.EscapeDataString(tierBase), tierBase);
                    }
                    ui.SameLine(0f, 8f);
                    ui.TextWrapped("生命 / 魔力 / 复合药剂可换档位；默认最高档（改档位即换对应基底）", OverlayColors.Muted);
                }
                else
                {
                    JsonElement t = ts[0];
                    string zh = Str(t, "nameZh");
                    string en = Str(t, "name");
                    ui.TextWrapped($"Lv{Int(t, "level")} · {(zh.Length > 0 ? zh : en)}（只有一档，按最高档发）", OverlayColors.Muted);
                }
            }
            else
            {
                ui.TextWrapped("（无等阶信息，按当前基底发）", OverlayColors.Muted);
            }
        }

        if (isEquip)
        {
            ui.Spacing();
            ui.Text("物品等级");
            ui.SameLine(0f, 8f);
            ui.SetNextItemWidth(128f * scale);
            int ilvl = _giveItemLevel;
            if (ui.InputInt("##give_ilvl", ref ilvl, 1)) _giveItemLevel = Math.Clamp(ilvl, 0, 100);
            ui.SameLine(0f, 8f);
            ui.TextWrapped("0 = 服务端默认（最高 100）", OverlayColors.Muted);

            if (!isRandom)
            {
                ui.SameLine(0f, 14f);
                ui.Checkbox("附加 1 条瓦尔（腐化）词缀", ref _giveVaal);
            }
        }

        if (moddable)
        {
            ui.Spacing();
            ui.Text(isMap ? "词缀数（0 普通 / 1-2 魔法 / 3-6 稀有 / 8 腐化稀有）" : "词缀数（0 普通 / 1 普通带 1 条 / 2 魔法 / 3-6 稀有 / 7+ 每侧不限）");
            ui.SameLine(0f, 8f);
            ui.SetNextItemWidth(128f * scale);
            int aff = _giveAffixes;
            int maxAff = isMap ? 8 : 20;
            if (ui.InputInt("##give_affixes", ref aff, 1)) _giveAffixes = Math.Clamp(aff, 0, maxAff);

            if (isEquip)
            {
                ui.Spacing();
                ui.TextWrapped("功能词缀（计入上面的总词缀数）：", OverlayColors.Muted);
                ui.Checkbox("传奇词缀", ref _giveLegendary);
                ui.SameLine(0f, 10f);
                ui.Checkbox("秽生词缀", ref _giveMutated);
                ui.SameLine(0f, 10f);
                ui.Checkbox("势力词缀", ref _giveInfluence);
                ui.SameLine(0f, 10f);
                ui.Checkbox("恶名词缀", ref _giveInfamous);
                ui.SameLine(0f, 10f);
                ui.Checkbox("隐匿词缀", ref _giveVeiled);
                ui.SameLine(0f, 10f);
                ui.Checkbox("附魔词缀", ref _giveEnchant);
                ui.SameLine(0f, 10f);
                ui.Checkbox("双瓦（2 条腐化隐式）", ref _giveDoubleVaal);
            }
        }
        else if (isUnique)
        {
            ui.Spacing();
            ui.TextWrapped(isEquip ? "传奇物品按定义发送，稀有度与词缀由定义决定。" : "传奇物品按自己的定义发送。", OverlayColors.Muted);
        }

        ui.Spacing();
        ui.Checkbox("按最好的发（T1 满值 / 最高等阶）", ref _giveMaxRoll);
        ui.SameLine(0f, 10f);
        ui.TextWrapped("药剂：最高等阶 + 满品质；装备/传奇：词缀取最高值（普通装备词缀数为 0 时自动按 6 条稀有发送）；技能石：满级 + 满品质；地图：8 条时取最高值。", OverlayColors.Muted);

        ui.Spacing();
        if (ui.Button("发送到背包", 130f, 0f)) SendGive(sel);
        ui.SameLine(0f, 8f);
        ui.TextWrapped("发送的物品进入角色主背包（需要角色在线）。", OverlayColors.Muted);
    }

    bool IsTierFlask(JsonElement sel) => Str(sel, "kind") != "unique" && Str(sel, "cat") == "药剂";

    void DrawGiveDetail(IOverlayDraw ui, IClientContext ctx, JsonElement sel, float scale)
    {
        string icon = Str(sel, "icon");
        string title = ItemLabel(sel);
        string meta = $"{KindLabel(Str(sel, "kind"))} · {(Str(sel, "cat") is { Length: > 0 } c ? c : "未分类")}"
            + (Str(sel, "sub") is { Length: > 0 } s ? "/" + s : "")
            + $" · id {Str(sel, "id")}";
        if (IsTierFlask(sel) && _giveTiers is { } ts && ts.ValueKind == JsonValueKind.Array
            && _giveTierIdx >= 0 && _giveTierIdx < ts.GetArrayLength())
        {
            JsonElement t = ts[_giveTierIdx];
            string zh = Str(t, "nameZh"), en = Str(t, "name");
            string name = zh.Length > 0 && en.Length > 0 && zh != en ? $"{zh}（{en}）" : zh.Length > 0 ? zh : en;
            if (name.Length > 0) title = name;
            string ti = Str(t, "icon");
            if (ti.Length > 0) icon = ti;
            meta = $"药剂 · 等阶 Lv{Int(t, "level")} · id {Str(t, "id")}";
        }

        DrawIcon(ui, ctx, icon, 42f * scale);
        ui.SameLine(0f, 8f);
        ui.BeginGroup();
        ui.TextColored(OverlayColors.Gold, title);
        ui.TextWrapped(meta, OverlayColors.Muted);
        ui.EndGroup();

        ui.Spacing();
        if (_giveInspectLoading)
        {
            ui.TextWrapped("正在读取物品属性…", OverlayColors.Muted);
        }
        else if (_giveInspect is { } info)
        {
            DrawItemInfo(ui, info, scale);
        }
        else
        {
            ui.TextWrapped("暂无物品属性说明。", OverlayColors.Muted);
        }
    }

    void SelectGive(JsonElement it, int idx)
    {
        _giveSelIdx = idx;
        _giveSel = it.Clone();
        ResetGiveOptions();
        _giveTiers = null;
        _giveTiersLoading = false;
        _giveTierIdx = -1;
        LoadGiveInspectSelected(it);
        if (IsTierFlask(it)) LoadGiveTiers(it);
    }

    void LoadGiveInspectSelected(JsonElement sel)
    {
        if (Str(sel, "kind") == "unique")
        {
            string uniq = Str(sel, "unique") is { Length: > 0 } u ? u : Str(sel, "name") is { Length: > 0 } n ? n : Str(sel, "id");
            string url = "/api/catalog/inspect?unique=" + Uri.EscapeDataString(uniq);
            string uv = Str(sel, "uvariant");
            if (uv.Length > 0) url += "&uvariant=" + Uri.EscapeDataString(uv);
            LoadGiveInspect(url, uniq);
        }
        else
        {
            string baseId = Str(sel, "id");
            string url = "/api/catalog/inspect?base=" + Uri.EscapeDataString(baseId);
            int variant = Int(sel, "variant");
            if (variant > 0) url += "&variant=" + variant;
            LoadGiveInspect(url, baseId);
        }
    }

    void LoadGiveInspect(string url, string key)
    {
        long seq = ++_giveInspectSeq;
        _giveInspect = null;
        _giveInspectLoading = true;
        Get(url, el =>
        {
            if (seq != _giveInspectSeq) return;
            _giveInspectLoading = false;
            if (IsOk(el)) _giveInspect = Prop(el, "item");
        });
    }

    void LoadGiveTiers(JsonElement sel)
    {
        string baseId = Str(sel, "id");
        _giveTiers = null;
        _giveTiersLoading = true;
        _giveTierIdx = -1;
        Get("/api/catalog/flask_tiers?base=" + Uri.EscapeDataString(baseId), el =>
        {
            if (_giveSel is not { } cur || !string.Equals(Str(cur, "id"), baseId, StringComparison.Ordinal)) return;
            _giveTiersLoading = false;
            if (!IsOk(el) || Prop(el, "tiers") is not { } tiers || tiers.ValueKind != JsonValueKind.Array || tiers.GetArrayLength() == 0)
            {
                _giveTiers = null;
                return;
            }
            _giveTiers = tiers;
            int idx = -1;
            for (int i = 0; i < tiers.GetArrayLength(); i++)
                if (string.Equals(Str(tiers[i], "id"), baseId, StringComparison.Ordinal)) { idx = i; break; }
            if (idx < 0)
            {
                int dl = Int(sel, "dropLevel");
                for (int i = 0; i < tiers.GetArrayLength(); i++)
                    if (Int(tiers[i], "level") == dl) { idx = i; break; }
            }
            if (idx < 0) idx = tiers.GetArrayLength() - 1;
            _giveTierIdx = idx;
            // 默认档位可能就是最高档（生命/魔力/复合药剂列表项 id 是最高的基底）：按实际档位刷新属性说明
            string tierBase = Str(tiers[idx], "id");
            if (tierBase.Length > 0 && tierBase != baseId)
                LoadGiveInspect("/api/catalog/inspect?base=" + Uri.EscapeDataString(tierBase), tierBase);
        });
    }

    void ResetGiveOptions()
    {
        _giveAffixes = 0;
        _giveItemLevel = 86;
        _giveQuality = 0;
        _giveGemLevel = 1;
        _giveVaal = false;
        _giveLegendary = false;
        _giveMutated = false;
        _giveInfluence = false;
        _giveInfamous = false;
        _giveVeiled = false;
        _giveEnchant = false;
        _giveDoubleVaal = false;
        _giveGemCorrupt = false;
        _giveCount = 1;
    }

    void SearchGive()
    {
        string cat = _giveCatIdx > 0 && _giveCatIdx < GiveCats.Length ? GiveCats[_giveCatIdx] : "";
        string[] subs = GiveSubs.TryGetValue(cat, out string[]? foundSubs) ? foundSubs : [""];
        string sub = _giveSubIdx > 0 && _giveSubIdx < subs.Length ? subs[_giveSubIdx] : "";
        long seq = ++_giveSeq;
        _giveSearching = true;
        string url = "/api/catalog/items?q=" + Uri.EscapeDataString(_giveQuery.Trim())
            + "&cat=" + Uri.EscapeDataString(cat) + "&sub=" + Uri.EscapeDataString(sub);
        Get(url, el =>
        {
            if (seq != _giveSeq) return;
            _giveSearching = false;
            if (IsOk(el))
            {
                _giveItems = Prop(el, "items");
                _giveSelIdx = -1;
                _giveSel = null;
                _giveInspect = null;
                _giveInspectLoading = false;
                _giveTiers = null;
                _giveTierIdx = -1;
            }
            else
            {
                _giveItems = null;
                Notify("搜索失败：" + Err(el), OverlayColors.Bad);
            }
        });
    }

    void SendGive(JsonElement sel)
    {
        if (!_online)
        {
            Notify("没有角色在线，无法发送物品。", OverlayColors.Bad);
            return;
        }
        if (!_allowEdits)
        {
            Notify("服务端已关闭写入（allowEdits=false）。", OverlayColors.Bad);
            return;
        }

        string kind = Str(sel, "kind");
        string scat = Str(sel, "cat");
        bool isGem = kind == "gem";
        bool isUnique = kind == "unique";
        bool isStackable = kind == "stackable";
        bool isRandom = Str(sel, "sub") == "随机物品" || Str(sel, "id").EndsWith("Gamble", StringComparison.OrdinalIgnoreCase);
        bool isEquip = scat == "装备";
        bool isFlask = scat == "药剂" && !isUnique;
        bool isMap = scat == "地图";
        string filterCat = _giveCatIdx > 0 && _giveCatIdx < GiveCats.Length ? GiveCats[_giveCatIdx] : "";
        bool moddable = (filterCat.Length == 0 || isEquip || isMap) && !isGem && !isUnique && !isStackable && !isRandom;

        string baseId;
        if (isFlask && _giveTiers is { } tiers && _giveTierIdx >= 0 && _giveTierIdx < tiers.GetArrayLength())
            baseId = Str(tiers[_giveTierIdx], "id");
        else if (isUnique)
            baseId = Str(sel, "unique") is { Length: > 0 } u ? u : Str(sel, "name") is { Length: > 0 } n ? n : Str(sel, "id");
        else
            baseId = Str(sel, "id");
        if (baseId.Length == 0)
        {
            Notify("选中的物品没有基底 id。", OverlayColors.Bad);
            return;
        }

        bool maxRoll = _giveMaxRoll;
        var body = new Dictionary<string, object?>
        {
            ["base"] = baseId,
            ["count"] = Math.Clamp(_giveCount, 1, 9999),
        };

        int affixes = moddable ? Math.Clamp(_giveAffixes, 0, isMap ? 8 : 20) : 0;
        // 「按最好的发」：普通装备/地图还没填词缀数时自动补到最高稀有度条数，再让服务端把每条词缀取最高值
        if (maxRoll && moddable && affixes == 0) affixes = isMap ? 8 : 6;
        body["affixes"] = affixes;
        if (maxRoll) body["max"] = true;

        if (moddable && isEquip)
        {
            body["legendary"] = _giveLegendary;
            body["mutatedMods"] = _giveMutated;
            body["influenceMods"] = _giveInfluence;
            body["infamousMods"] = _giveInfamous;
            body["veiledMods"] = _giveVeiled;
            body["enchantMods"] = _giveEnchant;
            body["doubleVaalMods"] = _giveDoubleVaal;
        }

        if (isGem)
        {
            int variant = Int(sel, "variant");
            if (variant > 0) body["gemVariant"] = variant;
            body["vaal"] = _giveGemCorrupt;
            if (maxRoll)
            {
                body["gemLevel"] = 0; // 0 + max=true：服务端按该宝石的等级上限发（腐化时 +1）
                body["quality"] = _giveGemCorrupt ? 23 : 20;
            }
            else
            {
                body["gemLevel"] = Math.Clamp(_giveGemLevel, 1, 40);
                body["quality"] = Math.Clamp(_giveQuality, 0, 50);
            }
        }
        else
        {
            if (isEquip)
            {
                body["itemLevel"] = Math.Clamp(_giveItemLevel, 0, 100);
                if (!isRandom) body["vaal"] = _giveVaal;
            }
            if (isFlask)
                body["quality"] = maxRoll ? 20 : Math.Clamp(_giveQuality, 0, 50);
        }
        string uv = Str(sel, "uvariant");
        if (uv.Length > 0) body["uvariant"] = uv;

        Post("/api/item_give", body, el =>
        {
            if (IsOk(el))
            {
                string extra = Str(el, "warning") is { Length: > 0 } w ? $"（{w}）" : "";
                Report(el, $"已发送 {Int(el, "added")} 件到背包{extra}");
            }
            else
            {
                Report(el, "");
            }
        });
    }
}
