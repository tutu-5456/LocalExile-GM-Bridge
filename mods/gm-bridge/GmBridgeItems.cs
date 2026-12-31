using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GameServer.Core;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.GmBridge;

/// <summary>
/// The item half of the editor. The affix data is the desktop launcher's item crafter's own (the Gateway's
/// <c>crafter</c> mode's lines, <c>Agents/docs/dev/item-crafter.md</c>): <see cref="ItemCrafter.Catalog"/> is read once
/// and indexed, so the page's affix picker shows exactly what that tool shows, worded the same way from
/// <c>data/stat-descriptions.txt</c>. Items go out and come back as the same JSON spec that tool composes
/// (<see cref="ItemCrafter.Build"/>), and the character's worn items are read as that spec too.
/// </summary>
public sealed partial class GmBridgeMod
{
    /// <summary>One mod of the catalog, with its wording already rendered for the picker.
    /// <paramref name="Families"/> is the Mods.dat family list (Mods exclude each other on one item), for the page's
    /// "the item already has another mod of this group" note.</summary>
    sealed record ModInfo(string Id, string Name, string NameZh, int Generation, int Level, string Text, JsonArray Stats,
        JsonArray? Families = null, string[]? Sources = null);

    /// <summary>The client's own (English) stat descriptions, loaded once. Every wording the page shows in EN comes
    /// from here instead of the 汉化 pack, so the language switch reaches the game data too.</summary>
    static StatDescriptions EnglishDescriptions => _englishDescriptions ??= StatDescriptions.Load();
    static StatDescriptions? _englishDescriptions;

    /// <summary>A mod worded from the English stat descriptions: the picker's range form when no roll is given, the
    /// rendered roll otherwise. Mirrors <see cref="RenderMod(ModInfo, IReadOnlyList{int})"/> row for row.</summary>
    static string RenderModEnglish(ModInfo info, IReadOnlyList<int>? values = null)
    {
        if (info.Stats.Count == 0) return "";
        var stats = new JsonArray();
        for (int i = 0; i < info.Stats.Count; i++)
        {
            int min = IntNode(info.Stats[i]?["min"]) ?? 0;
            int max = IntNode(info.Stats[i]?["max"]) ?? min;
            if (values is not null && i < values.Count) min = max = values[i];
            stats.Add(new JsonObject { ["id"] = (string?)info.Stats[i]?["id"] ?? "", ["min"] = min, ["max"] = max });
        }
        return RenderMod(new JsonObject { ["stats"] = stats }, EnglishDescriptions);
    }

    /// <summary>The catalog lines, indexed for the queries below: what <c>crafter</c> mode prints, nothing else.</summary>
    sealed class CatalogIndex
    {
        public List<JsonObject> Classes = [];
        public List<JsonObject> Bases = [];
        public Dictionary<string, ModInfo> Mods = new(StringComparer.Ordinal);
        public Dictionary<int, List<string>> Pools = new();
        // Global crafting-source lists for the page's extra affix options（花园工艺 / 野兽工艺 / 忆境词缀）:
        // the catalog tags every reachable mod with its sources; Harvest comes from the bases' enchanting pools.
        public List<ModInfo> Harvest = [];
        public List<ModInfo> Beastcraft = [];
        public List<ModInfo> Synthesis = [];
        public JsonArray? HarvestRows;
        public JsonArray? BeastcraftRows;
        public JsonArray? SynthesisRows;
    }

    readonly object _indexGate = new();
    CatalogIndex? _index;

    /// <summary>
    /// Builds (once) and returns the catalog index. The full catalog is about 12,500 lines, so it is parsed into
    /// lookup tables rather than kept as text; each mod's wording is rendered here, while the tables are in hand.
    /// </summary>
    CatalogIndex Index()
    {
        lock (_indexGate)
        {
            if (_index is { } ready) return ready;
            var index = new CatalogIndex();
            // The Chinese stat descriptions of the 汉化 patch when i18n/ is present: the picker words every mod in them.
            StatDescriptions descriptions = GmBridgeI18n.Current?.Descriptions ?? StatDescriptions.Load();
            foreach (JsonObject line in ItemCrafter.Catalog(Program.Items, Program.Rolls, Program.Bench, descriptions))
            {
                switch ((string?)line["type"])
                {
                    case "class":
                        index.Classes.Add(line);
                        break;
                    case "pool":
                        int pool = (int)line["id"]!;
                        var members = new List<string>();
                        foreach (JsonNode? m in (JsonArray)line["mods"]!) if ((string?)m is { } id) members.Add(id);
                        index.Pools[pool] = members;
                        break;
                    case "mod":
                        if ((string?)line["id"] is not { } modId) break;
                        string en = (string?)line["name"] ?? modId;
                        string[] sources = line["sources"] is JsonArray sourceArray
                            ? [.. sourceArray.Select(s => (string?)s).Where(s => !string.IsNullOrEmpty(s))!]
                            : [];
                        var info = new ModInfo(modId, en, GmBridgeI18n.Current?.Mod(modId, en) ?? en,
                            (int)line["generation"]!, (int)line["level"]!, RenderMod(line, descriptions), (JsonArray)line["stats"]!,
                            line["families"] as JsonArray, sources);
                        index.Mods[modId] = info;
                        if (sources.Contains("beastcraft")) index.Beastcraft.Add(info);
                        if (sources.Contains("synthesis")) index.Synthesis.Add(info);
                        break;
                    case "base":
                        index.Bases.Add(line);
                        break;
                }
            }
            // Harvest: the catalog does not tag the alt-quality enchantments as a "source"; they are each base's
            // `enchanting` method named "Harvest" (weapons and body armour share three pools, 14 mods in all).
            var harvestSeen = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonObject baseLine in index.Bases)
            {
                if (baseLine["enchanting"] is not JsonArray enchantings) continue;
                foreach (JsonNode? node in enchantings)
                {
                    if (node is not JsonObject entry || (string?)entry["name"] is not "Harvest") continue;
                    if (IntNode(entry["pool"]) is not int poolId || !index.Pools.TryGetValue(poolId, out List<string>? poolMods)) continue;
                    foreach (string harvestId in poolMods)
                        if (harvestSeen.Add(harvestId) && index.Mods.TryGetValue(harvestId, out ModInfo? harvestInfo))
                            index.Harvest.Add(harvestInfo);
                }
            }
            mod?.Log($"物品制作器目录已就绪：{index.Bases.Count} 个基底、{index.Mods.Count} 条词缀（含花园 {index.Harvest.Count} / 野兽 {index.Beastcraft.Count} / 忆境 {index.Synthesis.Count}；{(GmBridgeI18n.Current is null ? "英文" : "中文")}显示）。");
            return _index = index;
        }
    }

    // ---- wording (the catalog's own rules: stat-descriptions.txt, a range as "(min-max)") --------------------------

    /// <summary>
    /// A mod's lines as the client's bench words them: for each of its stats, the first description that covers it and
    /// is still unused, its first variant whose conditions hold, with each value as <c>(min-max)</c> when the roll range
    /// is not a single number.
    /// </summary>
    static string RenderMod(JsonObject line, StatDescriptions descriptions)
    {
        if (line["stats"] is not JsonArray stats) return "";
        var used = new HashSet<StatDescriptions.Description>(ReferenceEqualityComparer.Instance);
        var lines = new List<string>();
        foreach (JsonNode? node in stats)
        {
            if (node is not JsonObject s || (string?)s["id"] is not { } statId) continue;
            if (descriptions.For(statId) is not { } description || !used.Add(description)) continue;
            // What this description shows is one value per stat it covers; the mod may not carry them all (0 then).
            var ranges = new List<(int Min, int Max)>();
            foreach (string covered in description.Stats)
            {
                (int min, int max) found = (0, 0);
                foreach (JsonNode? other in stats)
                    if (other is JsonObject o && (string?)o["id"] == covered
                        && (int?)o["min"] is int lo && (int?)o["max"] is int hi) { found = (lo, hi); break; }
                ranges.Add(found);
            }
            if (PickVariant(description, ranges) is not { } variant) continue;
            lines.Add(Substitute(variant.Text, i =>
                i >= 0 && i < ranges.Count ? FormatRange(ranges[i], variant.Handlers, i + 1) : "0"));
        }
        return string.Join("\n", lines);
    }

    /// <summary>The first variant whose every condition holds (tested on the roll's upper bound, the preview's value).</summary>
    static StatDescriptions.Variant? PickVariant(StatDescriptions.Description description, IReadOnlyList<(int Min, int Max)> ranges)
    {
        foreach (var variant in description.Variants)
        {
            bool holds = true;
            for (int i = 0; i < variant.Conditions.Count && holds; i++)
                holds = Matches(variant.Conditions[i], i < ranges.Count ? ranges[i].Max : 0);
            if (holds) return variant;
        }
        return description.Variants.Count > 0 ? description.Variants[0] : null;
    }

    /// <summary>The catalog's conditions: "#", "5", "1|#", "#|-1", "1|5", "!0".</summary>
    static bool Matches(string condition, int value)
    {
        if (condition.Length == 0 || condition == "#") return true;
        if (condition.StartsWith('!')) return !int.TryParse(condition[1..], out int not) || value != not;
        string[] parts = condition.Split('|');
        if (parts.Length == 2)
        {
            bool low = parts[0] == "#" || (int.TryParse(parts[0], out int l) && value >= l);
            bool high = parts[1] == "#" || (int.TryParse(parts[1], out int h) && value <= h);
            return low && high;
        }
        return int.TryParse(condition, out int exact) && value == exact;
    }

    /// <summary>One value of a variant: the roll range with the variant's handlers applied, as "(min-max)" or one number.</summary>
    static string FormatRange((int Min, int Max) range, IReadOnlyList<(string Name, int Stat)> handlers, int statNumber)
    {
        double lo = range.Min, hi = range.Max;
        foreach ((string name, int stat) in handlers)
            if (stat == statNumber) { lo = Apply(name, lo); hi = Apply(name, hi); }
        return Math.Abs(lo - hi) < 0.0000001 ? Number(lo) : $"({Number(lo)}-{Number(hi)})";
    }

    /// <summary>The catalog's value handlers (item-crafter.md, "Stat descriptions").</summary>
    static double Apply(string handler, double value) => handler switch
    {
        "negate" => -value,
        "double" => value * 2,
        "divide_by_one_hundred" or "divide_by_one_hundred_2dp" => value / 100,
        "per_minute_to_per_second" => value / 60,
        "milliseconds_to_seconds" => value / 1000,
        "locations_to_metres" => value / 10,
        "divide_by_ten_1dp_if_required" => value / 10,
        _ => value,
    };

    static string Number(double value)
    {
        double rounded = Math.Round(value);
        return Math.Abs(value - rounded) < 0.0000001 ? ((long)rounded).ToString() : value.ToString("0.##");
    }

    /// <summary><c>{0}</c> / <c>{}</c> / <c>{0:+d}</c> placeholders, in order.</summary>
    static string Substitute(string text, Func<int, string> valueOf)
    {
        int next = 0;
        return Regex.Replace(text, @"\{(\d*)(?::([^}]*))?\}", m =>
        {
            int index = m.Groups[1].Success && m.Groups[1].Value.Length > 0 ? int.Parse(m.Groups[1].Value) : next++;
            string value = valueOf(index);
            return m.Groups[2].Success && m.Groups[2].Value == "+d" && !value.StartsWith('-') ? "+" + value : value;
        });
    }

    // ---- the catalog as queries ------------------------------------------------------------------------------------

    /// <summary>The mods of one pool (or of a base's implicit list), in the order the catalog lists them.</summary>
    JsonArray ModsOf(IEnumerable<string> ids, CatalogIndex index)
    {
        var array = new JsonArray();
        foreach (string id in ids)
            if (index.Mods.TryGetValue(id, out ModInfo? m))
                array.Add(ModRow(m));
        return array;
    }

    /// <summary>One picker row: the mod's identity and wording, plus its families for the same-group note.</summary>
    static JsonObject ModRow(ModInfo m)
    {
        var row = new JsonObject
        {
            ["id"] = m.Id,
            ["name"] = m.Name,
            ["nameZh"] = m.NameZh,
            ["generation"] = m.Generation,
            ["level"] = m.Level,
            ["text"] = m.Text,
            ["textEn"] = RenderModEnglish(m),
            ["stats"] = m.Stats.DeepClone(),
        };
        if (m.Families is { Count: > 0 } families) row["families"] = families.DeepClone();
        return row;
    }

    /// <summary>The base's line with every affix list the picker needs, resolved to mod text.</summary>
    byte[] CatalogMods(string baseId)
    {
        CatalogIndex index = Index();
        if (index.Bases.FirstOrDefault(b => (string?)b["id"] == baseId) is not { } row)
            return Error($"没有这个基底 {baseId}");
        var groups = new JsonObject { ["implicit"] = new JsonArray() };
        if (row["implicits"] is JsonArray implicits) groups["implicit"] = ModsOf(Strings(implicits), index);
        string baseClass = (string?)row["class"] ?? "";
        int abyssMax = AbyssSocketMaxForClass(baseClass);
        if (IsAbyssSocketBase(baseClass) && index.Mods.TryGetValue(AbyssSocketModId, out ModInfo? abyssInfo))
        {
            JsonArray implicitRows = (JsonArray)groups["implicit"]!;
            JsonObject? abyssRow = null;
            foreach (JsonNode? node in implicitRows)
                if (node is JsonObject candidate && (string?)candidate["id"] == AbyssSocketModId) { abyssRow = candidate; break; }
            if (abyssRow is null) { abyssRow = ModRow(abyssInfo); implicitRows.Add(abyssRow); }
            abyssRow["stats"] = new JsonArray(new JsonObject { ["id"] = "local_has_X_abyss_sockets", ["min"] = 1, ["max"] = abyssMax, ["scalable"] = false });
            abyssRow["abyssSocket"] = true;
        }
        var prefix = new JsonArray();
        var suffix = new JsonArray();
        groups["prefix"] = prefix;
        groups["suffix"] = suffix;
        if (IntNode(row["pool"]) is int pool && index.Pools.TryGetValue(pool, out List<string>? affixes))
            foreach (string id in affixes)
                if (index.Mods.TryGetValue(id, out ModInfo? m))
                    (m.Generation == 2 ? suffix : prefix).Add(ModRow(m));
        foreach (string key in new[] { "crafted", "corrupted", "eldritch" })
            if (IntNode(row[key]) is int p && index.Pools.TryGetValue(p, out List<string>? list)) groups[key] = ModsOf(list, index);
        if (row["influence"] is JsonObject influence)
            foreach ((string name, JsonNode? value) in influence)
                if (IntNode(value) is int p2 && index.Pools.TryGetValue(p2, out List<string>? list)) groups[name] = ModsOf(list, index);
        return Serialize(new { ok = true, @base = row, abyssSocketMax = abyssMax, groups });
    }

    /// <summary>
    /// The global extra affix lists the item editor's 花园/野兽/忆境 options show (网页「花园和野兽」「忆境」筛选与
    /// 「全部」): kept off <c>/api/catalog/mods</c> groups so the in-game panel's pickers (and older readers) only see
    /// the per-base pools. Harvest = the bases' Harvest enchanting pools (14 alt-quality enchantments), Beastcraft =
    /// catalog mods tagged source <c>beastcraft</c> (23), Synthesis = mods tagged <c>synthesis</c> (the 忆境 implicits,
    /// 1341 — the page lists them inside the corrupted group and requires the corrupted state to add them).
    /// </summary>
    byte[] CatalogExtras()
    {
        lock (_indexGate)
        {
            CatalogIndex index = Index();
            index.HarvestRows ??= RowsOf(index.Harvest);
            index.BeastcraftRows ??= RowsOf(index.Beastcraft);
            index.SynthesisRows ??= RowsOf(index.Synthesis);
            return Serialize(new
            {
                ok = true,
                harvest = index.HarvestRows,
                beastcraft = index.BeastcraftRows,
                synthesis = index.SynthesisRows,
            });
        }
    }

    static JsonArray RowsOf(IEnumerable<ModInfo> mods)
    {
        var rows = new JsonArray();
        foreach (ModInfo m in mods) rows.Add(ModRow(m));
        return rows;
    }

    /// <summary>A catalog line's number ("pool": 3) read as one; JsonNode has no int pattern.</summary>
    static int? IntNode(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out int n) ? n : null;

    static IEnumerable<string> Strings(JsonArray array)
    {
        foreach (JsonNode? n in array) if ((string?)n is { } s) yield return s;
    }

    /// <summary>
    /// The tiers of one potion's line, for the page's 等级 selector: life / mana / hybrid flasks are one line each
    /// (Small → Eternal, by the base's DropLevel), while every utility flask is its own single-tier line. Changing the
    /// level swaps the base of the send; a line with one tier cannot be adjusted and that tier is its highest.
    /// Duplicate rows at one level (the Royale variants) collapse to the picked base when there is one.
    /// </summary>
    byte[] FlaskTiers(string baseId)
    {
        ItemCatalog items = Program.Items;
        if (items.Find(baseId) is not { } picked) return Error($"没有这个物品 {baseId}");
        if (Classify(items, picked, unique: false).Cat != "药剂") return Error("不是药剂");
        bool tiered = picked.Class is "LifeFlask" or "ManaFlask" or "HybridFlask";
        var line = tiered
            ? items.All.Where(t => t.Class == picked.Class && Classify(items, t, unique: false).Cat == "药剂").ToList()
            : [picked];
        // One row per DropLevel: the picked base wins its level (it may be a Royale variant), else the plain id.
        var byLevel = new SortedDictionary<int, ItemCatalog.BaseType>();
        foreach (ItemCatalog.BaseType t in line)
            if (t.Id == picked.Id || !byLevel.ContainsKey(t.DropLevel))
                byLevel[t.DropLevel] = t;
        var tiers = new JsonArray();
        foreach (ItemCatalog.BaseType t in byLevel.Values)
        {
            string zh = GmBridgeI18n.Current?.Item(t.Id, t.Name) ?? t.Name;
            tiers.Add(new JsonObject
            {
                ["id"] = t.Id,
                ["name"] = t.Name,
                ["nameZh"] = zh,
                ["level"] = t.DropLevel,
                ["icon"] = IconForBase(t.Id) ?? "",
            });
        }
        return Serialize(new { ok = true, adjustable = tiers.Count > 1, tiers });
    }

    UniqueCatalog? _uniqueModsCatalog;
    readonly Dictionary<string, JsonArray> _uniqueModsCache = new(StringComparer.Ordinal);

    /// <summary>Watcher's Eye's aura modifier groups (the mod id starts with the aura's name, e.g. AngerFirePenetration).
    /// The page's 光环基底 selector lists these and filters the jewel's unique mods by the chosen aura.</summary>
    static readonly (string Key, string NameZh)[] WatcherAuraDefs =
    [
        ("Purity of Elements", "元素净化"), ("Purity of Fire", "火焰净化"), ("Purity of Ice", "冰霜净化"),
        ("Purity of Lightning", "闪电净化"), ("Determination", "坚定"), ("Malevolence", "怨毒"), ("Discipline", "纪律"),
        ("Precision", "精准"), ("Zealotry", "狂热"), ("Clarity", "清晰"), ("Vitality", "活力"), ("Anger", "愤怒"),
        ("Grace", "优雅"), ("Haste", "迅捷"), ("Hatred", "憎恨"), ("Pride", "骄傲"), ("Wrath", "雷霆"),
    ];

    static (string Key, string NameZh)? WatcherAuraFor(string modId)
    {
        foreach ((string key, string zh) in WatcherAuraDefs)
            if (modId.StartsWith(key.Replace(" of ", "Of").Replace(" ", ""), StringComparison.Ordinal)) return (key, zh);
        return null;
    }

    /// <summary>Rolls <paramref name="count"/> distinct Watcher's Eye aura modifiers from its aura roll pool
    /// (weighted, values rolled in each modifier's own min–max).</summary>
    static List<ItemMod> RollWatcherAuraMods(UniqueCatalog uniques, UniqueCatalog.Definition definition, int count, Random rng)
    {
        var options = new List<(ModCatalog.Mod Mod, ModSection Section, double Weight)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pool in uniques.RollPools(definition))
            foreach (var option in pool.Options)
                if (WatcherAuraFor(option.Mod.Id) is not null && seen.Add(option.Mod.Id))
                    options.Add((option.Mod, pool.Section, Math.Max(0d, option.Weight)));
        var rolled = new List<ItemMod>();
        for (int i = 0; i < count && options.Count > 0; i++)
        {
            double total = 0d;
            foreach (var option in options) total += option.Weight;
            int pick = 0;
            if (total > 0d)
            {
                double roll = rng.NextDouble() * total;
                double acc = 0d;
                for (int k = 0; k < options.Count; k++)
                {
                    acc += options[k].Weight;
                    pick = k;
                    if (roll < acc) break;
                }
            }
            var chosen = options[pick];
            options.RemoveAt(pick);
            rolled.Add(chosen.Mod.Roll(chosen.Section, rng));
        }
        return rolled;
    }

    static JsonArray WatcherAurasOf(JsonArray rows)
    {
        var auras = new JsonArray();
        foreach ((string key, string zh) in WatcherAuraDefs)
        {
            int count = 0;
            foreach (JsonNode? row in rows) if ((string?)row?["aura"] == key) count++;
            if (count > 0) auras.Add(new JsonObject { ["key"] = key, ["nameZh"] = zh, ["count"] = count });
        }
        return auras;
    }

    /// <summary>
    /// The affixes of legendary items (every mod a unique definition carries), for the page's 「传奇词缀」 groups.
    /// These are Mods.dat rows outside every affix pool, so the crafter's catalog does not list them; they are worded
    /// here the same way from the stat descriptions. <paramref name="cat"/> picks the item category the definitions
    /// must belong to (装备 by default, 珠宝 for the jewel tab). Built once per catalog and category, then cached.
    /// </summary>
    byte[] CatalogUniqueMods(string cat)
    {
        string wantCat = cat.Length == 0 ? "装备" : cat;
        Player? player = OnlinePlayer();
        UniqueCatalog uniques = player is null ? Game.Uniques : Game.UniquesFor(player);
        ItemCatalog items = player is null ? Program.Items : Game.ItemsFor(player);
        lock (_indexGate)
        {
            if (ReferenceEquals(_uniqueModsCatalog, uniques) && _uniqueModsCache.TryGetValue(wantCat, out JsonArray? ready))
                return Serialize(new { ok = true, cat = wantCat, count = ready.Count, mods = ready, auras = WatcherAurasOf(ready) });
            if (!ReferenceEquals(_uniqueModsCatalog, uniques))
            {
                // A league's own catalog (HardMode) has its own mods: the cache of the other one is stale.
                _uniqueModsCache.Clear();
                _uniqueModsCatalog = uniques;
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var ids = new List<string>();
            foreach (UniqueCatalog.Definition definition in uniques.All)
            {
                if (items.Find(definition.BaseTypeId) is not { } b) continue;
                if (Classify(items, b, unique: true).Cat != wantCat) continue;
                foreach (string id in definition.Mods)
                    if (seen.Add(id)) ids.Add(id);
                // Watcher's Eye: its 87 aura modifiers live only in the unique's roll pool (the definition's Mods
                // hold one sample roll), so expose them for the jewel editor's 光环词缀 selection, tagged by aura.
                if (wantCat == "珠宝" && definition.RollGroups is { Length: > 0 } rollGroups)
                    foreach (UniqueCatalog.RollGroup group in rollGroups)
                        foreach (string option in group.Options)
                            if (WatcherAuraFor(option) is not null && seen.Add(option)) ids.Add(option);
            }
            StatDescriptions descriptions = GmBridgeI18n.Current?.Descriptions ?? StatDescriptions.Load();
            var rows = new JsonArray();
            JsonObject RowOf(ModCatalog.Mod m, string? section = null)
            {
                JsonObject line = LineOf(m);
                // Many unique mods have no Mods.dat name: the picker then shows the id (same as the crafter's lines).
                string en = m.Name.Length > 0 ? m.Name : m.Id;
                var row = new JsonObject
                {
                    ["id"] = m.Id,
                    ["name"] = en,
                    ["nameZh"] = GmBridgeI18n.Current?.Mod(m.Id, en) ?? en,
                    ["generation"] = m.GenerationType,
                    ["level"] = m.Level,
                    ["text"] = RenderMod(line, descriptions),
                    ["textEn"] = RenderMod(line, EnglishDescriptions),
                    ["stats"] = line["stats"]!.DeepClone(),
                };
                if (section is not null) row["section"] = section;
                if (wantCat == "珠宝" && WatcherAuraFor(m.Id) is { } aura)
                {
                    row["aura"] = aura.Key;
                    row["auraZh"] = aura.NameZh;
                }
                if (m.Families.Count > 0) row["families"] = new JsonArray([.. m.Families.Select(f => (JsonNode)JsonValue.Create(f))]);
                return row;
            }
            foreach (string id in ids)
                if (items.Mods.ById(id) is { } m) rows.Add(RowOf(m));
            // 装备瓦尔（腐化）词缀：Mods.dat GenerationType 5 的隐式，按各装备基底的 corrupted 池收集，
            // 以 section=corrupted 附在传奇词缀库末尾（页面在装备编辑与传奇词缀库中按瓦尔组显示，并与基础池去重）。
            if (wantCat == "装备")
            {
                CatalogIndex index = Index();
                var corruptedIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonObject baseLine in index.Bases)
                {
                    if ((string?)baseLine["id"] is not { Length: > 0 } bid) continue;
                    if (items.Find(bid) is not { } b || Classify(items, b, unique: false).Cat != wantCat) continue;
                    if (IntNode(baseLine["corrupted"]) is int poolId && index.Pools.TryGetValue(poolId, out List<string>? poolList))
                        foreach (string modId in poolList) corruptedIds.Add(modId);
                }
                foreach (string id in corruptedIds)
                    if (!seen.Contains(id) && items.Mods.ById(id) is { } m)
                        rows.Add(RowOf(m, "corrupted"));
                // 双瓦词缀（两次腐化）：客户端双瓦的两个腐化隐式取自同一份装备腐化隐式池（GenerationType 5），
                // 这里按同一批 id 另给 section=doublevaal 的一组，供编辑页「双瓦」筛选与物品发送「双瓦」开关使用。
                foreach (string id in corruptedIds)
                    if (!seen.Contains(id) && items.Mods.ById(id) is { } m)
                        rows.Add(RowOf(m, "doublevaal"));
                // 附魔词缀（Mods.dat GenerationType 10/21/22 -> ModSection.Enchant）：头盔/手套/靴子/腰带/药剂的附魔。
                // 只列对某些装备/药剂基底有权重的行，编辑页「附魔」筛选与物品发送「附魔」开关读这组。
                var equipTags = new HashSet<string>(StringComparer.Ordinal);
                foreach (ItemCatalog.BaseType b in items.All)
                    if (b.Supported && (EquipmentClasses.Contains(b.Class) || b.Class.Contains("Flask", StringComparison.OrdinalIgnoreCase)))
                        foreach (string tag in b.Tags) equipTags.Add(tag);
                foreach (ModCatalog.Mod m in items.Mods.All)
                {
                    if (m.Domain != 1 || m.GenerationType is not (10 or 21 or 22) || seen.Contains(m.Id)) continue;
                    bool applies = false;
                    foreach (var (tag, weight) in m.SpawnWeights)
                        if (weight > 0 && equipTags.Contains(tag)) { applies = true; break; }
                    if (applies) rows.Add(RowOf(m, "enchant"));
                }

                // 秽生 / 退化传奇词缀：分别来自 unique_item_foulborn_mods 的 MutatedUnique* 与
                // unique_item_vestigial_mods 的 Divergent* 隐式（装备编辑页与物品发送的开关都读这两组）
                var foulbornIds = new HashSet<string>(StringComparer.Ordinal);
                var vestigialIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (UniqueCatalog.Definition definition in uniques.All)
                {
                    if (items.Find(definition.BaseTypeId) is not { } b || Classify(items, b, unique: true).Cat != wantCat) continue;
                    if (GameDataCatalog.FoulbornMods.TryGetValue(UniqueCatalog.NameKey(definition.Name), out var pairs))
                        foreach (var pair in pairs) foulbornIds.Add(pair.Foulborn);
                    foreach (ModCatalog.Mod vm in VestigialModsFor(items, definition.Name)) vestigialIds.Add(vm.Id);
                }
                foreach (string id in foulbornIds)
                    if (!seen.Contains(id) && items.Mods.ById(id) is { } m) rows.Add(RowOf(m, "foulborn"));
                foreach (string id in vestigialIds)
                    if (!seen.Contains(id) && items.Mods.ById(id) is { } m) rows.Add(RowOf(m, "vestigial"));
                // 恶名词缀（Mods.dat Domain 41，MercenaryMod*，28 条）与隐匿词缀（Domain 28，JunMasterVeiled*，258 条）：
                // 装备编辑页的「恶名」「隐匿」筛选与物品发送的功能词缀开关都读这两组。
                foreach (ModCatalog.Mod m in items.Mods.All)
                {
                    if (m.GenerationType is not (1 or 2) || !seen.Add(m.Id)) continue;
                    if (m.Domain == 41) rows.Add(RowOf(m, "infamous"));
                    else if (m.Domain == 28) rows.Add(RowOf(m, "veiled"));
                }
            }
            _uniqueModsCache[wantCat] = rows;
            mod?.Log($"传奇{wantCat}词缀已就绪：{rows.Count} 条（{(GmBridgeI18n.Current is null ? "英文" : "中文")}显示）。");
            return Serialize(new { ok = true, cat = wantCat, count = rows.Count, mods = rows, auras = WatcherAurasOf(rows) });
        }
    }

    /// <summary>A mod table row as the catalog's own line shape (<c>stats</c> with min/max), for the wording rules.</summary>
    static JsonObject LineOf(ModCatalog.Mod mod) => new()
    {
        ["stats"] = new JsonArray([.. mod.Stats.Select((s, i) => (JsonNode)new JsonObject
        {
            ["id"] = s.Name, ["min"] = mod.RangeAt(i).Min, ["max"] = mod.RangeAt(i).Max,
        })]),
    };

    /// <summary>
    /// A mod the crafter's catalog does not list — a legendary item's own affix lives in no pool, so
    /// <see cref="CatalogIndex.Mods"/> has no row for it and the item's edit list used to show the bare id with no
    /// wording. Worded here from the mod table and the stat descriptions, the same rules as every other row.
    /// </summary>
    ModInfo? LoneModInfo(ItemCatalog items, string id)
    {
        if (id.Length == 0 || items.Mods.ById(id) is not { } m) return null;
        JsonObject line = LineOf(m);
        StatDescriptions descriptions = GmBridgeI18n.Current?.Descriptions ?? StatDescriptions.Load();
        string en = m.Name.Length > 0 ? m.Name : m.Id;
        return new ModInfo(m.Id, en, GmBridgeI18n.Current?.Mod(m.Id, en) ?? en, m.GenerationType, m.Level,
            RenderMod(line, descriptions), (JsonArray)line["stats"]!.DeepClone(),
            m.Families.Count > 0 ? new JsonArray([.. m.Families.Select(f => (JsonNode)JsonValue.Create(f))]) : null);
    }

    /// <summary>
    /// What the send tab's attribute card shows for the picked item: the base's own numbers (class, level, size,
    /// requirements, defences, stack), and for a legendary the affixes of its definition, worded like the picker.
    /// <paramref name="uniqueName"/> is the definition's name when a legendary was picked; otherwise
    /// <paramref name="baseId"/> is the base.
    /// </summary>
    /// <summary>
    /// The Chinese names of the timeless jewels' 基石 (the alternate keystone each conqueror brings). The client draws
    /// that line itself from the jewel's mod, so no gateway table carries the wording; these follow the client's own
    /// names (the table the user supplied). Keyed by jewel, then the conqueror's English name from world.db.
    /// </summary>
    static readonly Dictionary<string, Dictionary<string, string>> ConquerorZh = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Glorious Vanity"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Xibaqua"] = "赛巴恩：神圣血肉", ["Ahuana"] = "阿华纳：不朽野望", ["Doryani"] = "多里亚尼：腐化的灵魂",
        },
        ["Lethal Pride"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Kaom"] = "冈姆：鲜血之力", ["Rakiata"] = "拉琪塔：战争锤炼", ["Akoya"] = "阿亚：破枷除锁",
        },
        ["Brutal Restraint"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Balbala"] = "贝尔巴拉：叛徒", ["Asenath"] = "安赛娜丝：与亡共舞", ["Nasima"] = "纳西玛：银眼",
        },
        ["Militant Faith"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Maxarius"] = "玛萨里欧斯：超然飞升", ["Dominus"] = "多永纳斯：内在信念", ["Avarius"] = "阿瓦留斯：决心之力",
        },
        ["Elegant Hubris"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Cadiro"] = "卡迪罗：无上衰败", ["Victario"] = "维多里奥：无上之秀", ["Caspiro"] = "卡斯皮罗：无上宣示",
        },
        ["Heroic Tragedy"] = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Vorana"] = "沃拉娜：黑暗训练", ["Uhtred"] = "乌特雷德：天运数字", ["Medved"] = "梅德韦德：不破之环",
        },
    };

    static string ConquerorLabel(string jewel, string conqueror) =>
        ConquerorZh.TryGetValue(jewel, out var map) && map.TryGetValue(conqueror, out string? zh) ? zh : conqueror;

    /// <summary>
    /// 纯才 / 仿品纯才的「连接到某职业出发位置」词缀：客户端 Mods.dat 各自一条，数值全固定。
    /// （world.db 里这两件传奇没有 unique_item_mods 行，工具按这份 id 表把词缀拼回去。）
    /// </summary>
    static readonly string[] PureTalentMods =
    [
        "StarterPassiveTreeJewelUnique__1_", "StarterPassiveTreeJewelUnique__2", "StarterPassiveTreeJewelUnique__3",
        "StarterPassiveTreeJewelUnique__4", "StarterPassiveTreeJewelUnique__5", "StarterPassiveTreeJewelUnique__6",
        "StarterPassiveTreeJewelUnique__7",
    ];

    static readonly string[] ReplicaPureTalentMods =
    [
        "StarterPassiveJewelUnique__8", "StarterPassiveJewelUnique__9_", "StarterPassiveJewelUnique__10__",
        "StarterPassiveJewelUnique__11__", "StarterPassiveJewelUnique__12__", "StarterPassiveJewelUnique__13",
        "StarterPassiveJewelUnique__14_",
    ];

    /// <summary>
    /// 5 件深渊珠宝（噩兆统御 / 毁灭渴望 / 熄灭之握 / 溃烂复仇 / 再造恶意）的词缀：一条交替天赋树 mod，
    /// 树版本与基石/尺寸固定，种子 100–8000。world.db 没给这些行，工具按基底拼出来（数值随每次打开换一个种子）。
    /// </summary>
    sealed record AbyssAlternateTree(string ModId, int Version, int Size, bool ToCharacterStart)
    {
        public List<ItemMod>? Sample(ItemCatalog items)
        {
            if (items.Mods.ById(ModId) is not { } mod) return null;
            int seed = Random.Shared.Next(100, 8001);
            int[] values = ToCharacterStart
                ? [Version, seed, 1, 1, 1, 1, 1]
                : [Version, seed, 1, Size, 1, 1];
            return [new ItemMod(ModSection.Explicit, mod.Hash, values)];
        }
    }

    static readonly Dictionary<string, AbyssAlternateTree> AbyssAlternateTrees = new(StringComparer.Ordinal)
    {
        ["Metadata/Items/Jewels/JewelAbyssMelee"] = new("UniqueJewelAlternateTreeAbyssMurderous", 7, 60, false),
        ["Metadata/Items/Jewels/JewelAbyssRanged"] = new("UniqueJewelAlternateTreeAbyssSearching", 8, 60, false),
        ["Metadata/Items/Jewels/JewelAbyssCaster"] = new("UniqueJewelAlternateTreeAbyssHypnotic", 9, 60, false),
        ["Metadata/Items/Jewels/JewelAbyssSummoner"] = new("UniqueJewelAlternateTreeAbyssGhastly", 10, 60, false),
        ["Metadata/Items/Jewels/JewelAbyssConglomerate"] = new("UniqueJewelAlternateTreeAbyssSpecial", 11, 1, true),
    };

    static string AbyssLine(string baseId, IReadOnlyList<int> values, bool english = false)
    {
        int version = values.Count > 0 ? values[0] : 0;
        int seed = values.Count > 1 ? values[1] : 0;
        int keystone = values.Count > 2 ? values[2] : 1;
        if (english)
            return baseId == "Metadata/Items/Jewels/JewelAbyssConglomerate"
                ? $"Binds {seed} souls to the reliquary in tribute to {keystone}\nPassives are suppressed by {version}\nHistoric"
                : $"Conquers {seed} souls enslaved by {keystone}\nPassives are suppressed by {version}\nHistoric";
        return baseId == "Metadata/Items/Jewels/JewelAbyssConglomerate"
            ? $"将 {seed} 个灵魂绑定于护符匣以供养 {keystone}\n受影响的天赋被 {version} 抑制\n史实"
            : $"征服 {seed} 个受 {keystone} 奴役的灵魂\n受影响的天赋被 {version} 抑制\n史实";
    }

    /// <summary>Fixed-value mods by id (each stat takes its minimum, which is the only value these rows allow).</summary>
    static List<ItemMod> FixedMods(ItemCatalog items, string[] ids)
    {
        var list = new List<ItemMod>();
        foreach (string id in ids)
            if (items.Mods.ById(id) is { } mod)
                list.Add(new ItemMod(ModSection.Explicit, mod.Hash, [.. mod.Stats.Select((_, i) => mod.RangeAt(i).Min)]));
        return list;
    }

    /// <summary>
    /// 武器基底的基础数值（客户端 <c>WeaponTypes</c>）：物理伤害范围、攻击间隔（毫秒）、暴击（万分比）、武器范围。
    /// 按 <c>BaseItemTypes</c> 行索引缓存；客户端表不在时为空，页面就不显示这些行。
    /// </summary>
    readonly record struct WeaponStats(int DamageMin, int DamageMax, int Speed, int Critical, int RangeMax);

    static Dictionary<int, WeaponStats>? _weaponStats;

    static Dictionary<int, WeaponStats> WeaponTypes()
    {
        if (_weaponStats is not null) return _weaponStats;
        var map = new Dictionary<int, WeaponStats>();
        if (ClientTables.Has("WeaponTypes"))
            foreach (var row in ClientTables.Table("WeaponTypes"))
                map[row.Int("BaseItemTypesKey")] = new WeaponStats(row.Int("DamageMin"), row.Int("DamageMax"),
                    row.Int("Speed"), row.Int("Critical"), row.Int("RangeMax"));
        return _weaponStats = map;
    }

    /// <summary>技能石的官方上限：等级上限来自 GemType（SkillGems 的经验档位），品质上限同官方 20%。
    /// <paramref name="transfigured"/> 标出这是普通技能石的改造（变异）变体（GemVariants 索引 &gt; 0）。</summary>
    static JsonObject GemJson(ItemCatalog.GemType gem, bool transfigured = false) => new()
    {
        ["maxLevel"] = gem.MaxLevel,
        ["support"] = gem.IsSupport,
        ["vaal"] = gem.IsVaal,
        ["awakened"] = gem.IsAwakened,
        ["exceptional"] = gem.IsExceptional,
        ["transfigured"] = transfigured,
        ["qualityMax"] = CurrencyEffects.MaximumQuality,
    };

    byte[] CatalogInspect(string baseId, string uniqueName, int variant = 0, string uniqueVariant = "")
    {
        Player? player = OnlinePlayer();
        ItemCatalog items = player is null ? Program.Items : Game.ItemsFor(player);
        UniqueCatalog uniques = player is null ? Game.Uniques : Game.UniquesFor(player);
        UniqueCatalog.Definition? definition = uniqueName.Length > 0 ? uniques.Find(uniqueName) : null;
        string wanted = definition?.BaseTypeId ?? baseId;
        if (wanted.Length == 0 || items.Find(wanted) is not { } type) return Error($"没有这个物品 {(wanted.Length > 0 ? wanted : uniqueName)}");
        // 守卫占领地图的 TradeProxy 基底：详情按实际发送的 16 阶地图基底 + 对应守卫隐式词缀展示。
        GuardianMapProxy? guardianProxy = definition is null ? FindGuardianProxyByBase(wanted) : null;
        if (guardianProxy is not null)
        {
            if (items.Find(GuardianMapBaseId) is not { } guardianBase) return Error("缺少 16 阶地图基底");
            type = guardianBase;
        }
        if (uniqueVariant is not ("foulborn" or "vestigial")) uniqueVariant = "";
        bool foulbornView = definition is not null && uniqueVariant == "foulborn";
        bool vestigialView = definition is not null && uniqueVariant == "vestigial";
        // 改造技能石（变异宝石）：普通主动宝石的 GemVariants 变体（索引 > 0），基底的类型/上限沿用本行
        ItemCatalog.GemType? gemType = items.Gem(type);
        ItemCatalog.GemVariant? gemVariant = definition is null && gemType is not null && variant > 0 && variant < gemType.Variants.Count
            ? gemType.Variants[variant] : null;
        StatDescriptions descriptions = GmBridgeI18n.Current?.Descriptions ?? StatDescriptions.Load();
        string baseName = gemVariant?.Name ?? definition?.Name ?? type.Name;
        string shownName = foulbornView ? "Foulborn " + baseName : vestigialView ? "Vestigial " + baseName : baseName;
        string baseZh = definition is null && gemVariant is null
            ? GmBridgeI18n.Current?.Item(type.Id, type.Name) ?? type.Name
            : GmBridgeI18n.Current?.Word(baseName) ?? baseName;
        if (guardianProxy is not null)
        {
            baseName = items.Find(guardianProxy.ProxyId)?.Name ?? baseName;
            baseZh = GmBridgeI18n.Current?.Item(guardianProxy.ProxyId, baseName) ?? baseName;
            shownName = baseName;
        }
        string nameZh = foulbornView ? "秽生" + baseZh : vestigialView ? "退化" + baseZh : baseZh;
        (string c, string s) = Classify(items, type, unique: definition is not null);
        if (guardianProxy is not null) { c = "地图"; s = "特殊"; }
        else if (foulbornView) { c = "装备"; s = "秽生"; }
        else if (vestigialView) { c = "装备"; s = "退化"; }
        var info = new JsonObject
        {
            ["kind"] = definition is null ? "base" : "unique",
            ["id"] = definition?.Name ?? guardianProxy?.ProxyId ?? type.Id,
            ["baseId"] = guardianProxy?.ProxyId ?? type.Id,
            ["name"] = shownName,
            ["nameZh"] = nameZh,
            ["class"] = type.Class,
            ["classZh"] = GmBridgeI18n.Current?.Class(type.Class, type.Class) ?? type.Class,
            ["cat"] = c,
            ["sub"] = s,
            ["dropLevel"] = type.DropLevel,
            ["width"] = type.Width,
            ["height"] = type.Height,
            ["stackable"] = type.Stackable,
            ["maxStack"] = type.MaxStack,
            ["icon"] = (definition is null ? IconForBase(type.Id) : IconForUnique(definition.Name) ?? IconForBase(type.Id)) ?? "",
        };
        if (gemVariant is not null) info["variant"] = gemVariant.Index;
        if (foulbornView || vestigialView) info["uvariant"] = uniqueVariant;
        (int Str, int Dex, int Int) req = items.Requirements(type);
        if (req != (0, 0, 0)) info["requirements"] = new JsonArray(req.Str, req.Dex, req.Int);
        // 武器：物理伤害、攻击速度（WeaponTypes 存的是两次攻击的毫秒数，1000/毫秒=每秒攻击次数）、
        // 暴击率（万分比，800=8.00%）、武器范围（RangeMax，客户端自己的单位）
        if (WeaponTypes().TryGetValue(type.Row, out WeaponStats w) && (w.DamageMax > 0 || w.Speed > 0))
            info["weapon"] = new JsonObject
            {
                ["damage"] = new JsonArray(w.DamageMin, w.DamageMax),
                ["aps"] = w.Speed > 0 ? Math.Round(1000.0 / w.Speed, 2) : 0,
                ["crit"] = Math.Round(w.Critical / 100.0, 2),
                ["range"] = w.RangeMax,
            };
        // ShieldTypes.Block 已经是百分数（24 = 24%），不再换算
        if (items.ShieldBlock(type) is > 0 and var block) info["shieldBlock"] = block;
        if (items.Defences(type) is { } d) info["defences"] = new JsonObject
        {
            ["armour"] = new JsonArray(d.ArmourMin, d.ArmourMax),
            ["evasion"] = new JsonArray(d.EvasionMin, d.EvasionMax),
            ["energyShield"] = new JsonArray(d.EnergyShieldMin, d.EnergyShieldMax),
            ["ward"] = new JsonArray(d.WardMin, d.WardMax),
        };
        // 药剂：每次使用恢复的生命/魔力、恢复耗时（秒）、每次消耗充能与充能上限（生命/魔力/功能药剂都有）
        if (items.FlaskChargesOf(type) is { } flask)
            info["flask"] = new JsonObject
            {
                ["life"] = flask.LifePerUse,
                ["mana"] = flask.ManaPerUse,
                ["seconds"] = flask.Seconds,
                ["chargesPerUse"] = flask.ChargesPerUse,
                ["maxCharges"] = flask.MaxCharges,
            };
        // 技能石：等级上限、是否辅助石/瓦尔/觉醒/卓越/改造，以及品质上限（发送页的等级与品质输入按这些上限 clamp）
        if (gemType is { } gem)
            info["gem"] = GemJson(gem, transfigured: gemVariant is not null);
        // 萃取物（Tincture）：开启后的减益间隔、冷却与对应增益名（BuffDefinitions.Name）——这是它区别于普通药剂的关键说明
        if (items.TinctureOf(type) is { } tinct)
        {
            string? buffName = ClientTables.Has("BuffDefinitions")
                ? ClientTables.Table("BuffDefinitions").Row(tinct.BuffRow)?.Text("Name") : null;
            info["tincture"] = new JsonObject
            {
                ["interval"] = Math.Round(tinct.DebuffIntervalSeconds, 2),
                ["cooldown"] = Math.Round(tinct.CooldownSeconds, 2),
                ["buff"] = tinct.BuffId,
                ["buffName"] = buffName ?? tinct.BuffId,
            };
        }
        // 星团珠宝基底：尺寸、天赋数范围、默认孔数，以及该尺寸可生成的基底主题（决定小天赋属性）
        if (definition is null && type.Cluster is { } clusterInfo)
        {
            var themeList = new JsonArray();
            foreach (ClusterJewels.Theme theme in clusterInfo.Offered)
                themeList.Add(new JsonObject
                {
                    ["value"] = theme.Name.ToLowerInvariant().Replace(' ', '_'),
                    ["name"] = theme.Name,
                    ["tag"] = theme.Tag,
                });
            info["cluster"] = new JsonObject
            {
                ["size"] = clusterInfo.Size,
                ["sizeName"] = clusterInfo.Size switch { 0 => "small", 1 => "medium", _ => "large" },
                ["minPassives"] = clusterInfo.MinNodes,
                ["maxPassives"] = clusterInfo.MaxNodes,
                ["sockets"] = clusterInfo.DefaultSockets,
                ["themes"] = themeList,
            };
        }
        // 物品风味文本：命运卡（470 张全有）、任务物品、传奇等会带一段说明文字，通货/赛季等多数没有。
        // 优先用汉化补丁的中文（zh-flavour.json，键是 FlavourText 的 Id），缺了退回客户端英文。
        if (ClientTables.Has("FlavourText"))
        {
            int? fk = ClientTables.Table("BaseItemTypes").Row(type.Row)?.IntOrNull("FlavourTextKey");
            if (fk is > 0 && ClientTables.Table("FlavourText").Row(fk.Value) is { } frow)
            {
                string? en = frow.Text("Text");
                string? ft = GmBridgeI18n.Current?.Flavour(frow.Text("Id") ?? "") ?? en;
                if (!string.IsNullOrWhiteSpace(ft)) info["flavour"] = ft.Trim().Replace("\r\n", "\n").Replace('\r', '\n');
                if (!string.IsNullOrWhiteSpace(en) && en != ft) info["flavourEn"] = PlainText(en!).Replace("\r\n", "\n").Replace('\r', '\n');
            }
        }
        // 物品用途说明：优先用物品的实际效果文本（CurrencyItems / 不灭余烬，汉化中文），其次客户端
        // ItemDescription，最后类别兜底。传奇物品的「说明」就是它自己的词缀（见下面的 mods），这里不再重复。
        if (definition is null)
        {
            string? descText = GmBridgeI18n.Current?.Effect(type.Id);
            if (descText is null && DescriptionId(type) is { } descId) descText = GmBridgeI18n.Current?.Desc(descId);
            descText ??= CategoryDesc(type, c);
            if (descText is not null) info["desc"] = descText;
            // The same line from the client's own tables, so an EN page has a 说明 to show as well.
            string? descEn = EffectEnglish(type) ?? (DescriptionId(type) is { } enId ? DescEnglish(enId) : null) ?? CategoryDescEnglish(c);
            if (descEn is not null) descEn = PlainText(descEn);
            if (descEn is not null && descEn != descText) info["descEn"] = descEn;
            // 精华：补上按部位的属性行（弓/箭袋/护甲/腰带/其他饰品…），和游戏 tooltip 一致
            if (c == "精华" && EssenceLines(items, type, descriptions) is { Count: > 0 } essenceLines)
            {
                string head = descText ?? "";
                info["desc"] = (head.Length > 0 ? head + "\n" : "") + string.Join("\n", essenceLines);
                if (EssenceLines(items, type, EnglishDescriptions, english: true) is { Count: > 0 } essenceEn)
                    info["descEn"] = (descEn is { Length: > 0 } ? descEn + "\n" : "") + string.Join("\n", essenceEn);
            }
        }
        var mods = new JsonArray();
        void AddMod(string modId)
        {
            if (items.Mods.ById(modId) is not { } m) return;
            string en = m.Name.Length > 0 ? m.Name : m.Id;
            mods.Add(new JsonObject
            {
                ["id"] = m.Id,
                ["name"] = en,
                ["nameZh"] = GmBridgeI18n.Current?.Mod(m.Id, en) ?? en,
                ["text"] = RenderMod(LineOf(m), descriptions),
                ["textEn"] = RenderMod(LineOf(m), EnglishDescriptions),
            });
        }
        // 永恒珠宝（Glorious Vanity 等 5/6 种）：词缀不在定义里，而是由「基石」（conqueror）生成的一条
        // 交替天赋树 mod（树版本/种子/基石/半径/修订）。这里把每个基石的默认词缀算出来，页面按它显示并可选。
        TimelessJewelCatalog.Entry? legion = definition is not null && type.Id == TimelessJewelCatalog.BaseId
            ? TimelessJewelCatalog.Find(definition.Name) : null;
        // 无所遁形的「词缀」只有客户端画的「范围: 小 (800)」，没有可编辑的行：展示成一条只读行，
        // spec 里不预置（发送时服务端按定义重新生成，半径仍是 800）。
        bool radiusOnly = definition is not null && definition.Name.Equals("Impossible Escape", StringComparison.Ordinal);
        if (definition is not null) info["corrupted"] = definition.Corrupted;
        // 有些传奇的词缀不是写死的行，这里按各自规则拼一份样本，页面拿它当默认词缀（可改数值）；
        // 发送时页面给了词缀就用页面的，没给就保留服务端刚生成的那份。
        //  · 崇高愿景 / 命运的拘束：从 roll group 里抽一条；剥夺之念：生成 4 条护身符词缀（用固定种子，样本稳定）。
        //  · 5 件深渊珠宝（噩兆统御等）：一条交替天赋树 mod，版本/基石/尺寸固定，种子 100–8000（数值取 Table 的固定值）。
        //  · 纯才 / 仿品纯才：7 条「连接到某职业出发位置」的固定词缀（客户端 Mods.dat 里各自一条）。
        JsonArray? generatedSpec = null;
        JsonArray? generatedMods = null;
        if (definition is not null && legion is null && definition.Mods.Length == 0)
        {
            List<ItemMod>? sample = null;
            if (definition.RollGroups is { Length: > 0 })
                sample = uniques.Create(definition, new Random(20261209))?.Mods.ToList();
            // 剥夺之念：固定「4 随机咒语词缀」，每次发送由服务端 Random.Shared 生成，页面不预置（见下）
            else if (definition.Name.Equals("That Which Was Taken", StringComparison.Ordinal))
                sample = null;
            else if (AbyssAlternateTrees.GetValueOrDefault(type.Id) is { } alt)
                sample = alt.Sample(items);
            else if (definition.Name is "Pure Talent" or "Replica Pure Talent")
                sample = FixedMods(items, definition.Name == "Pure Talent" ? PureTalentMods : ReplicaPureTalentMods);
            if (sample is { Count: > 0 })
            {
                generatedSpec = new JsonArray();
                generatedMods = new JsonArray();
                foreach (ItemMod im in sample)
                {
                    string mid = items.Mods.ByHash(im.Hash)?.Id ?? "";
                    generatedSpec.Add(new JsonObject
                    {
                        ["id"] = mid,
                        ["section"] = im.Section.ToString().ToLowerInvariant(),
                        ["values"] = new JsonArray([.. im.Values.Select(v => (JsonNode)JsonValue.Create(v))]),
                    });
                    if (items.Mods.ByHash(im.Hash) is { } row)
                    {
                        // 用实际数值渲染（种子每条不同）；交替树 mod 没有 stat 说明时退回页面上的那两行文案
                        string text = LoneModInfo(items, mid) is { } modInfo ? RenderMod(modInfo, im.Values) : "";
                        string textEn = LoneModInfo(items, mid) is { } modInfoEn ? RenderModEnglish(modInfoEn, im.Values) : "";
                        bool abyss = text.Length == 0 && AbyssAlternateTrees.ContainsKey(type.Id);
                        if (abyss) { text = AbyssLine(type.Id, im.Values); textEn = AbyssLine(type.Id, im.Values, english: true); }
                        generatedMods.Add(new JsonObject
                        {
                            ["id"] = mid,
                            ["name"] = row.Name.Length > 0 ? row.Name : mid,
                            ["nameZh"] = GmBridgeI18n.Current?.Mod(mid, row.Name.Length > 0 ? row.Name : mid) ?? mid,
                            ["text"] = text,
                            ["textEn"] = textEn,
                        });
                    }
                }
                if (generatedSpec.Count == 0) { generatedSpec = null; generatedMods = null; }
            }
        }
        if (definition is not null)
        {
            // 传奇珠宝也能被页面编辑：先给一份可以改的 spec（基底 + 定义自带的词缀，数值取该词缀上限），
            // 发送时服务端再把传奇的名字/外观套回去，见 JewelSend。永恒珠宝的词缀由基石生成，spec 里不预置。
            JsonArray specMods = generatedSpec ?? new JsonArray();
            if (legion is null && generatedSpec is null && !radiusOnly)
                foreach (string mid in definition.Mods)
                {
                    if (items.Mods.ById(mid) is not { } m) continue;
                    var values = new JsonArray();
                    for (int i = 0; i < m.Stats.Count; i++)
                    {
                        // 传奇自己的取值范围（unique_item_ranges）优先：无所遁形的半径是 800，不是 mod 的 1500
                        UniqueCatalog.RollRange? own = definition.Ranges?.FirstOrDefault(r =>
                            r.Mod == m.Id && r.Stat == i && !r.Implicit);
                        values.Add(own?.Max ?? m.RangeAt(i).Max);
                    }
                    specMods.Add(new JsonObject
                    {
                        ["id"] = m.Id,
                        ["section"] = m.DefaultSection.ToString().ToLowerInvariant(),
                        ["values"] = values,
                    });
                }
            info["spec"] = new JsonObject
            {
                ["base"] = type.Id,
                ["rarity"] = "unique",
                ["itemLevel"] = definition.ItemLevel,
                ["quality"] = 0,
                ["mods"] = specMods,
            };
            // Watcher's Eye: list its aura modifier groups so the jewel editor shows the 光环基底 selector
            // (default none; choosing an aura shows only that aura's modifiers from the unique mod picker).
            if (definition.RollGroups is { Length: > 0 } watcherPools
                && watcherPools.SelectMany(g => g.Options).Any(oid => WatcherAuraFor(oid) is not null))
            {
                var auraRows = new JsonArray();
                foreach ((string auraKey, string auraZh) in WatcherAuraDefs)
                {
                    int auraCount = 0;
                    foreach (UniqueCatalog.RollGroup group in watcherPools)
                        foreach (string option in group.Options)
                            if (WatcherAuraFor(option)?.Key == auraKey) auraCount++;
                    if (auraCount > 0) auraRows.Add(new JsonObject { ["key"] = auraKey, ["nameZh"] = auraZh, ["count"] = auraCount });
                }
                info["watcher"] = new JsonObject { ["auras"] = auraRows };
            }
        }
        if (legion is not null)
        {
            var variants = new JsonArray();
            foreach (TimelessJewelCatalog.Conqueror conqueror in legion.Conquerors)
            {
                var seededMods = new JsonArray();
                if (TimelessJewelCatalog.Create(items, legion.Name, conquerorIndex: conqueror.Index,
                        random: new Random(1 + conqueror.Index)) is { } seeded)
                    foreach (ItemMod im in seeded.Mods)
                        seededMods.Add(new JsonObject
                        {
                            ["id"] = items.Mods.ByHash(im.Hash)?.Id ?? "",
                            ["section"] = im.Section.ToString().ToLowerInvariant(),
                            ["values"] = new JsonArray([.. im.Values.Select(v => (JsonNode)JsonValue.Create(v))]),
                        });
                variants.Add(new JsonObject
                {
                    ["index"] = conqueror.Index,
                    ["name"] = conqueror.Name,
                    ["nameZh"] = ConquerorLabel(legion.Name, conqueror.Name),
                    ["mods"] = seededMods,
                });
            }
            info["timeless"] = new JsonObject
            {
                ["coreModId"] = legion.ModId,
                ["defaultIndex"] = legion.Conquerors.Length > 0 ? legion.Conquerors[0].Index : 0,
                // 种子按游戏里显示的那一位给：优雅的狂妄把存储值 ×20，其余 ×1；范围也是显示值
                ["seedMin"] = legion.DisplayedMinSeed,
                ["seedMax"] = legion.DisplayedMaxSeed,
                ["seedMultiplier"] = legion.DisplayMultiplier,
                ["variants"] = variants,
            };
            // 属性区的那条「自带词缀」：默认基石的名字（客户端自己画这行，没有可渲染的 stat 说明）
            if (legion.Conquerors.Length > 0)
            {
                string label = ConquerorLabel(legion.Name, legion.Conquerors[0].Name);
                mods.Add(new JsonObject
                {
                    ["id"] = legion.ModId,
                    ["name"] = legion.Conquerors[0].Name,
                    ["nameZh"] = label,
                    ["text"] = label,
                    ["textEn"] = legion.Conquerors[0].Name,
                    ["locked"] = true,
                });
            }
        }
        if (definition is not null && legion is null)
        {
            if (radiusOnly)
                mods.Add(new JsonObject
                {
                    ["id"] = "JewelEffectBaseRadiusUnique__1",
                    ["name"] = "Radius: Small (800)",
                    ["nameZh"] = "范围：小（800）",
                    ["text"] = "范围：小（800）",
                    ["textEn"] = "Radius: Small (800)",
                    ["locked"] = true,
                });
            // 剥夺之念：固定「4 随机咒语词缀」，页面上只给一行只读说明，实际词缀发送时随机生成
            bool randomCharmMods = definition.Name.Equals("That Which Was Taken", StringComparison.Ordinal);
            if (randomCharmMods)
                mods.Add(new JsonObject
                {
                    ["id"] = "",
                    ["name"] = "4 random charm affixes",
                    ["nameZh"] = "4 随机咒语词缀",
                    ["text"] = "发送时随机生成 4 条咒语词缀（每条数值随机）",
                    ["textEn"] = "Rolls 4 random charm affixes when sent (values rerolled each time)",
                    ["locked"] = true,
                });
            foreach (string mid in definition.Implicits ?? []) if (!radiusOnly) AddMod(mid);
            foreach (string mid in definition.Mods) if (!radiusOnly) AddMod(mid);
            if (generatedMods is { Count: > 0 })
                foreach (JsonNode? row in generatedMods) mods.Add(row!.DeepClone());
            // 既没有写死的行、也生成不出（纯才、5 件新深渊珠宝等）：网关数据里确实没有这件传奇的词缀记录
            else if (!radiusOnly && !randomCharmMods
                && definition.Mods.Length == 0 && (definition.Implicits is null || definition.Implicits.Length == 0)
                && definition.RollGroups is null or { Length: 0 })
                info["noModData"] = true;
        }
        foreach (ModCatalog.Mod implicitMod in type.Implicits ?? []) AddMod(implicitMod.Id);
        if (guardianProxy is not null) AddMod(guardianProxy.ModId);
        if (mods.Count > 0) info["mods"] = mods;
        // 秽生/退化：按真实生成规则取一份样本，显示对应的替换词缀/退化隐式（而不是原版传奇词缀）
        if (definition is not null && (foulbornView || vestigialView) && uniques.Create(definition, new Random(20261216)) is { } sampleBase)
        {
            Item? sample = null;
            if (foulbornView)
                sample = MutatedUniqueCatalog.Mutate(sampleBase, definition.Name, 1, items.Mods, new Random(20261216));
            else
            {
                List<ModCatalog.Mod> vpool = VestigialModsFor(items, definition.Name);
                if (vpool.Count > 0)
                    sample = sampleBase with { Vestigial = true, Mods = [.. sampleBase.Mods, vpool[0].Roll(ModSection.Implicit, new Random(20261216))] };
            }
            if (sample is not null)
            {
                var vmods = new JsonArray();
                foreach (ItemMod im in sample.Mods)
                {
                    if (items.Mods.ByHash(im.Hash) is not { } row) continue;
                    string mid = row.Id;
                    if (LoneModInfo(items, mid) is not { } minfo) continue;
                    vmods.Add(new JsonObject
                    {
                        ["id"] = mid,
                        ["name"] = row.Name.Length > 0 ? row.Name : mid,
                        ["nameZh"] = GmBridgeI18n.Current?.Mod(mid, row.Name.Length > 0 ? row.Name : mid) ?? mid,
                        ["text"] = RenderMod(minfo, im.Values),
                        ["textEn"] = RenderModEnglish(minfo, im.Values),
                    });
                }
                if (vmods.Count > 0) info["mods"] = vmods;
            }
        }
        return Serialize(new { ok = true, item = info });
    }

    byte[] CatalogClasses() => Serialize(new { ok = true, classes = Index().Classes });

    /// <param name="className">One ItemClasses id, or several separated by commas (the jewel tab asks for
    /// <c>Jewel,AbyssJewel</c>); empty lists every class.</param>
    byte[] CatalogBases(string query, string className)
    {
        CatalogIndex index = Index();
        HashSet<string>? classes = className.Length == 0 ? null
            : new HashSet<string>(className.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                StringComparer.Ordinal);
        var found = new JsonArray();
        // 基底目录（crafter 的全部基底，1013 条装备 + 宝石/药剂等）一次给全，页面自己筛；不再用 300 截断
        const int cap = 4000;
        foreach (JsonObject b in index.Bases)
        {
            if (classes is not null && !classes.Contains((string?)b["class"] ?? "")) continue;
            string baseEn = (string?)b["name"] ?? "";
            string baseZh = GmBridgeI18n.Current?.Item((string?)b["id"] ?? "", baseEn) ?? baseEn;
            if (query.Length > 0
                && !GmBridgePinyin.Match(baseEn, query)
                && !GmBridgePinyin.Match(baseZh, query)
                && !GmBridgePinyin.Match((string?)b["id"] ?? "", query)) continue;
            // The catalog rows are parented nodes: copying one into this object re-parents it and throws
            // ("The node already has a parent"), so every value is cloned — the reason the base search has
            // been dead on the live server while the mock (built in Python) never showed it.
            found.Add(new JsonObject
            {
                ["id"] = b["id"]?.DeepClone(),
                ["name"] = b["name"]?.DeepClone(),
                ["nameZh"] = baseZh,
                ["class"] = b["class"]?.DeepClone(),
                ["width"] = b["width"]?.DeepClone(),
                ["height"] = b["height"]?.DeepClone(),
                ["dropLevel"] = b["dropLevel"]?.DeepClone(),
                ["requirements"] = b["requirements"]?.DeepClone(),
                ["sockets"] = b["sockets"]?.DeepClone(),
            });
            if (found.Count >= cap) break;
        }
        return Serialize(new { ok = true, bases = found });
    }

    /// <summary>The three potion lines the page sends by one name each; every other flask class is a single base.</summary>
    static readonly (string Class, string Name, string NameZh)[] TieredFlasks =
    [
        ("LifeFlask", "Life Flask", "生命药剂"),
        ("ManaFlask", "Mana Flask", "魔力药剂"),
        ("HybridFlask", "Hybrid Flask", "复合药剂"),
    ];

    /// <summary>
    /// One row per tiered potion line: the highest tier's base id (so a send without touching the selector is the
    /// top tier — 「不能调节的默认最高」), the line's name, and the line's own icon. A query matches the line name or
    /// any base in it (searching 永恒生命药剂 still finds 生命药剂, whose selector then holds that tier).
    /// </summary>
    void AddFlaskLines(JsonArray found, ItemCatalog items, string query)
    {
        foreach ((string cls, string en, string zh) in TieredFlasks)
        {
            List<ItemCatalog.BaseType> line = items.All.Where(t => t.Class == cls).ToList();
            if (line.Count == 0) continue;
            // Highest DropLevel; a Royale variant is the same tier as its plain base, so it loses the tie-break.
            ItemCatalog.BaseType top = line
                .OrderByDescending(t => t.DropLevel)
                .ThenBy(t => t.Id.Contains("Royale", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                .ThenBy(t => t.Id, StringComparer.Ordinal)
                .First();
            if (query.Length > 0 && !MatchesFlaskLine(line, en, zh, query)) continue;
            found.Add(new JsonObject
            {
                ["kind"] = "flask",
                ["id"] = top.Id,
                ["name"] = en,
                ["nameZh"] = zh,
                ["class"] = cls,
                ["dropLevel"] = top.DropLevel,
                ["cat"] = "药剂",
                ["sub"] = "药水",
                ["group"] = true,
                ["icon"] = IconForBase(top.Id) ?? "",
            });
        }
    }

    static bool MatchesFlaskLine(List<ItemCatalog.BaseType> line, string en, string zh, string query)
    {
        if (GmBridgePinyin.Match(en, query) || GmBridgePinyin.Match(zh, query)
            || "药剂".Contains(query, StringComparison.Ordinal)) return true;
        foreach (ItemCatalog.BaseType t in line)
            if (GmBridgePinyin.Match(t.Name, query)
                || GmBridgePinyin.Match(GmBridgeI18n.Current?.Item(t.Id, t.Name) ?? t.Name, query)
                || GmBridgePinyin.Match(t.Id, query)) return true;
        return false;
    }

    /// <summary>Every item the character can be sent: the database's bases and its uniques, by name, in one category.
    /// <c>地图</c> is the client's own map set rather than the base table's (see <see cref="CatalogMaps"/>).
    /// Life/mana/hybrid flasks are listed as one entry per line (生命药剂, 魔力药剂, 复合药剂) — the page's tier
    /// selector then picks the base actually sent — while utility flasks stay one entry each (they have one tier).</summary>
    byte[] CatalogItems(Player? player, string query, string cat, string sub, string sub2 = "", string sub3 = "")
    {
        if (cat == "地图") return CatalogMaps(query, sub);
        // 选定分类后不再截断：命运卡 470 张、装备基底 1013 条、传奇 1427 件，300/1200 都会把后面的条目漏掉
        //（「300 条」时命运卡只出前 300 张）。「全部」不给分类时仍只列 300 条作概览——那要拉全表 5461 个基底。
        int cap = cat.Length == 0 ? 300 : 8000;
        var found = new JsonArray();
        ItemCatalog items = Program.Items;
        // 「技能石 · 改造技能」：普通主动技能石的改造（变异）变体，单独成表（GemVariants 索引 > 0）
        if (cat == "技能石" && sub == "改造技能")
        {
            AddTransfiguredGemLines(found, items, query, cap);
            return Serialize(new { ok = true, items = found, cat, sub });
        }
        if ((cat.Length == 0 || cat == "药剂") && (sub.Length == 0 || sub == "药水")) AddFlaskLines(found, items, query);
        foreach (ItemCatalog.BaseType t in items.All)
        {
            (string c, string s) = Classify(items, t, unique: false);
            // TradeProxy 基底只是交易站筛选项占位（占领地图/要塞地图/菌潮/蓝图/合同…），本身不是可放进装置的物品。
            // 守卫占领地图（8 条）保留为「地图·特殊」的可发送条目：发送时生成真实 MapKey + 守卫隐式词缀；
            // 其余占位（菌潮/合同/蓝图等）不列出。
            bool guardianProxy = FindGuardianProxyByBase(t.Id) is not null;
            if (t.Id.StartsWith("Metadata/Items/TradeProxy/", StringComparison.OrdinalIgnoreCase) && !guardianProxy) continue;
            if (guardianProxy) { c = "地图"; s = "特殊"; }
            // 「技能石 · 卓越技能」：只列带 GemTags「exceptional」的宝石（强辅赋予/增幅/启蒙、高阶辅助与契约）
            if (cat == "技能石" && sub == "卓越技能")
            {
                if (c != "技能石" || items.Gem(t) is not { IsExceptional: true }) continue;
            }
            else if (!InCategory(c, s, cat, sub)) continue;
            if (!InEquipmentTaxonomy(t, sub2, sub3)) continue;
            if (TieredFlasks.Any(f => f.Class == t.Class)) continue;   // 已按总名称聚成一条
            // 剔除无名称通货（RandomFossilOutcome 等占位基底）：没有名字列出来也没法用
            if (c == "通货" && string.IsNullOrWhiteSpace(t.Name)) continue;
            // 碎片：旧版不可堆叠基底（Vaal/Shaper/Elder/Prophecy 等，如 Sacrifice at Midnight）不单列——
            // 它不在碎片仓库槽位里、发出去也放不进；同名的现代可堆叠基底（NormalizedFragment）才是正常那条
            if (c == "碎片" && items.NormalizedFragment(t) is not null) continue;
            // 剔除 [DNT] 占位物品（未启用的测试行，如 [DNT - UNUSED] Test Runegraft）
            if (t.Name.StartsWith("[DNT", StringComparison.OrdinalIgnoreCase)) continue;
            // 技能石里的 [UNUSED] / WIP 占位行（如 WIP Support）不列出：未启用、无正式汉化
            if (items.Gem(t) is not null && (t.Name.StartsWith('[') || t.Name.StartsWith("WIP", StringComparison.OrdinalIgnoreCase))) continue;
            string zh = GmBridgeI18n.Current?.Item(t.Id, t.Name) ?? t.Name;
            if (query.Length > 0
                && !GmBridgePinyin.Match(t.Name, query)
                && !GmBridgePinyin.Match(zh, query)
                && !GmBridgePinyin.Match(t.Id, query)
                && !(c == "精华" && EssenceSearchHit(t, query))) continue;
            JsonObject entry = new()
            {
                ["kind"] = items.Gem(t) is not null ? "gem" : t.Stackable ? "stackable" : "base",
                ["id"] = t.Id,
                ["name"] = t.Name,
                ["nameZh"] = zh,
                ["class"] = guardianProxy ? "MapKey" : t.Class,
                ["dropLevel"] = t.DropLevel,
                ["cat"] = c,
                ["sub"] = s,
                ["icon"] = (guardianProxy ? IconForBase(GuardianMapBaseId) : IconForBase(t.Id)) ?? "",
            };
            if (guardianProxy) entry["tier"] = 16;
            if (items.Gem(t) is { } gem) entry["gem"] = GemJson(gem);
            found.Add(entry);
            if (found.Count >= cap) break;
        }
        if (found.Count < cap)
        {
            UniqueCatalog uniqueCatalog = player is null ? Game.Uniques : Game.UniquesFor(player);
            var byId = new Dictionary<string, ItemCatalog.BaseType>(StringComparer.OrdinalIgnoreCase);
            foreach (ItemCatalog.BaseType t in items.All) byId.TryAdd(t.Id, t);
            foreach (var unique in uniqueCatalog.All)
            {
                ItemCatalog.BaseType? b = byId.GetValueOrDefault(unique.BaseTypeId);
                (string c, string s) = b is null ? ("其它", "") : Classify(items, b, unique: true);
                bool taxOk = b is null || InEquipmentTaxonomy(b, sub2, sub3);
                bool equip = b is not null && EquipmentClasses.Contains(b.Class);
                bool wantRegular = InCategory(c, s, cat, sub) && taxOk;
                bool wantFoulborn = equip && taxOk && InCategory("装备", "秽生", cat, sub);
                bool wantVestigial = equip && taxOk && InCategory("装备", "退化", cat, sub);
                if (!wantRegular && !wantFoulborn && !wantVestigial) continue;
                string zh = GmBridgeI18n.Current?.Word(unique.Name) ?? unique.Name;
                string icon = IconForUnique(unique.Name) ?? IconForBase(b?.Id) ?? "";
                if (wantRegular && (query.Length == 0
                    || GmBridgePinyin.Match(unique.Name, query)
                    || GmBridgePinyin.Match(zh, query)))
                {
                    found.Add(new JsonObject
                    {
                        ["kind"] = "unique",
                        ["id"] = unique.Name,
                        ["unique"] = unique.Name,
                        ["name"] = unique.Name,
                        ["nameZh"] = zh,
                        ["class"] = b?.Class ?? "",
                        ["dropLevel"] = 0,
                        ["cat"] = c,
                        ["sub"] = s,
                        ["icon"] = icon,
                    });
                    if (found.Count >= cap) break;
                }
                if (wantFoulborn && FoulbornEligible(items, unique))
                {
                    string enF = "Foulborn " + unique.Name, zhF = "秽生" + zh;
                    if (query.Length == 0 || GmBridgePinyin.Match(enF, query)
                        || GmBridgePinyin.Match(zhF, query))
                    {
                        found.Add(new JsonObject
                        {
                            ["kind"] = "unique",
                            ["id"] = unique.Name,
                            ["unique"] = unique.Name,
                            ["uvariant"] = "foulborn",
                            ["name"] = enF,
                            ["nameZh"] = zhF,
                            ["class"] = b?.Class ?? "",
                            ["dropLevel"] = 0,
                            ["cat"] = "装备",
                            ["sub"] = "秽生",
                            ["icon"] = icon,
                        });
                        if (found.Count >= cap) break;
                    }
                }
                if (wantVestigial && VestigialModsFor(items, unique.Name).Count > 0)
                {
                    string enV = "Vestigial " + unique.Name, zhV = "退化" + zh;
                    if (query.Length == 0 || GmBridgePinyin.Match(enV, query)
                        || GmBridgePinyin.Match(zhV, query))
                    {
                        found.Add(new JsonObject
                        {
                            ["kind"] = "unique",
                            ["id"] = unique.Name,
                            ["unique"] = unique.Name,
                            ["uvariant"] = "vestigial",
                            ["name"] = enV,
                            ["nameZh"] = zhV,
                            ["class"] = b?.Class ?? "",
                            ["dropLevel"] = 0,
                            ["cat"] = "装备",
                            ["sub"] = "退化",
                            ["icon"] = icon,
                        });
                        if (found.Count >= cap) break;
                    }
                }
            }
        }
        // 全局搜索（未选具体子项时）：按变体全名也能找到改造技能石，例如 Ice Nova of Frostbolts
        if ((cat.Length == 0 || cat == "技能石") && query.Length > 0 && sub != "卓越技能" && found.Count < cap)
            AddTransfiguredGemLines(found, items, query, cap, cat == "技能石" ? sub : "");
        return Serialize(new { ok = true, items = found, cat, sub });
    }

    /// <summary>技能石颜色子项（SkillGems GemColour：1 红 2 绿 3 蓝，其它为白）。</summary>
    static string GemColourSub(int colour) => colour switch { 1 => "红色", 2 => "绿色", 3 => "蓝色", _ => "白色" };

    /// <summary>
    /// 改造技能石（变异宝石）条目：普通主动技能石的 GemVariants 变体（索引 &gt; 0、Creatable、非 [DNT]）。
    /// 传 <paramref name="colourSub"/> 时只列该颜色的变体（全局搜索按当前颜色子项过滤）；
    /// 条目带 <c>variant</c> 索引，发送时原样回传 <c>gemVariant</c>，等级/品质上限沿用本行 GemType。
    /// </summary>
    void AddTransfiguredGemLines(JsonArray found, ItemCatalog items, string query, int cap, string colourSub = "")
    {
        foreach (ItemCatalog.BaseType t in items.All)
        {
            if (t.Name.StartsWith("[DNT", StringComparison.OrdinalIgnoreCase) || t.Name.StartsWith('[')
                || t.Name.StartsWith("WIP", StringComparison.OrdinalIgnoreCase)) continue;
            if (items.Gem(t) is not { IsVaal: false } gem) continue;
            if (colourSub.Length > 0 && GemColourSub(gem.Colour) != colourSub) continue;
            string baseZh = GmBridgeI18n.Current?.Item(t.Id, t.Name) ?? t.Name;
            for (int i = 1; i < gem.Variants.Count; i++)
            {
                ItemCatalog.GemVariant v = gem.Variants[i];
                if (!v.Creatable || v.Name.Length == 0) continue;
                string zh = GmBridgeI18n.Current?.Word(v.Name) ?? v.Name;
                if (query.Length > 0
                    && !GmBridgePinyin.Match(v.Name, query)
                    && !GmBridgePinyin.Match(zh, query)
                    && !GmBridgePinyin.Match(t.Name, query)
                    && !GmBridgePinyin.Match(baseZh, query)
                    && !GmBridgePinyin.Match(t.Id, query)) continue;
                found.Add(new JsonObject
                {
                    ["kind"] = "gem",
                    ["id"] = t.Id,
                    ["name"] = v.Name,
                    ["nameZh"] = zh,
                    ["class"] = t.Class,
                    ["dropLevel"] = t.DropLevel,
                    ["cat"] = "技能石",
                    ["sub"] = "改造技能",
                    ["variant"] = v.Index,
                    ["icon"] = IconForBase(t.Id) ?? "",
                    ["gem"] = GemJson(gem, transfigured: true),
                });
                if (found.Count >= cap) return;
            }
        }
    }

    /// <summary>
    /// The map category in the shape the 3.29 client uses, not the 491 area-named <c>Map</c> bases the base table still
    /// carries (the 3.29 map device refuses those). The list is the character's own map set, from
    /// <see cref="ItemCatalog.MapStock"/>: one <c>Map (Tier N)</c> key per tier 1-16, the tier-17 Nightmare Map, the two
    /// Originator-influenced copies, and the legendary maps. The map tab's Special page (conquerors, elder guardians,
    /// Shaper Guardian, Vaal Temple, Nightmare, Valdo) comes from the client's own
    /// <c>MapStashSpecialSubStashGroup</c>: the four with a base item are sendable, the eight boss maps are not (they
    /// open from an invitation, not an item).
    /// </summary>
    /// <summary>
    /// Trade-site proxy bases for guardian-occupied maps (<c>Metadata/Items/TradeProxy/*</c>): they are InstanceLocalItem
    /// placeholders the map device refuses, not real inventory items. In 3.29 the actual drops are tier 14-16
    /// <c>MapKeyTierN</c> maps carrying a <c>MapElderContainsBossN</c> or <c>MapConquerorContainsBossN</c> implicit
    /// (Agents/docs/game/maps.md). Sending a proxy (or the map tab's Special row that names it) builds that map instead.
    /// </summary>
    sealed record GuardianMapProxy(string ProxyId, string SpecialId, string ModId);

    static readonly GuardianMapProxy[] GuardianMapProxies =
    [
        new("Metadata/Items/TradeProxy/EnslaverOccupiedMap", "ElderGuardian1", "MapElderContainsBoss1"),
        new("Metadata/Items/TradeProxy/EradicatorOccupiedMap", "ElderGuardian2", "MapElderContainsBoss2"),
        new("Metadata/Items/TradeProxy/ConstrictorOccupiedMap", "ElderGuardian3", "MapElderContainsBoss3"),
        new("Metadata/Items/TradeProxy/PurifierOccupiedMap", "ElderGuardian4", "MapElderContainsBoss4_"),
        new("Metadata/Items/TradeProxy/CrusaderCitadelMap", "Conqueror1", "MapConquerorContainsBoss1_"),
        new("Metadata/Items/TradeProxy/RedeemerCitadelMap", "Conqueror2", "MapConquerorContainsBoss2"),
        new("Metadata/Items/TradeProxy/HunterCitadelMap", "Conqueror3", "MapConquerorContainsBoss3_"),
        new("Metadata/Items/TradeProxy/WarlordCitadelMap", "Conqueror4", "MapConquerorContainsBoss4"),
    ];

    const string GuardianMapBaseId = "Metadata/Items/Maps/MapKeyTier16";

    static GuardianMapProxy? FindGuardianProxyByBase(string baseId) =>
        GuardianMapProxies.FirstOrDefault(g => string.Equals(g.ProxyId, baseId, StringComparison.OrdinalIgnoreCase));

    static GuardianMapProxy? FindGuardianProxyBySpecial(string specialId) =>
        GuardianMapProxies.FirstOrDefault(g => string.Equals(g.SpecialId, specialId, StringComparison.OrdinalIgnoreCase));

    byte[] CatalogMaps(string query, string sub)
    {
        ItemCatalog items = Program.Items;
        var found = new JsonArray();
        bool Hit(string name, string zh) => query.Length == 0
            || GmBridgePinyin.Match(name, query)
            || GmBridgePinyin.Match(zh, query);

        void Add(string kind, string id, string name, string zh, string group, int tier, bool sendable, string? hint)
        {
            if (!InCategory("地图", group, "地图", sub) || !Hit(name, zh)) return;
            var entry = new JsonObject
            {
                ["kind"] = kind,
                ["id"] = id,
                ["name"] = name,
                ["nameZh"] = zh,
                ["class"] = kind == "unique" ? "Map" : "MapKey",
                ["dropLevel"] = 0,
                ["cat"] = "地图",
                ["sub"] = group,
                ["tier"] = tier,
                ["sendable"] = sendable,
                ["icon"] = kind == "unique"
                    ? IconForUnique(name) ?? IconForBase(id) ?? ""
                    : FindGuardianProxyByBase(id) is not null
                        ? IconForBase(GuardianMapBaseId) ?? ""
                        : IconForBase(id) ?? "",
            };
            if (hint is { Length: > 0 }) entry["hint"] = hint;
            found.Add(entry);
        }

        foreach (NessaMapStock.Entry e in items.MapStock)
        {
            // The two Originator-influenced copies are the tier-16/17 keys plus one implicit, not maps of their own,
            // so they are not listed (sending the plain key is the same map without that implicit).
            if (e.Originator) continue;
            if (e.Item.Rarity == ItemRarity.Unique)
            {
                // A legendary map is its own definition: the page sends it by name (the unique branch of ItemGive).
                // The map tab shows them on their own page, without a tier, so no tier goes out either.
                string nameZh = GmBridgeI18n.Current?.Word(e.Name) ?? e.Name;
                Add("unique", e.Name, e.Name, nameZh, "传奇", 0, true, null);
            }
            else
            {
                string zh = GmBridgeI18n.Current?.Item(e.Type.Id, e.Name) ?? e.Name;
                Add("base", e.Type.Id, e.Name, zh, "普通", e.Tier, true, null);
            }
        }

        if (ClientTables.Has("MapStashSpecialSubStashGroup"))
        {
            bool inSpecialPage = false;
            foreach (ClientRow row in ClientTables.Table("MapStashSpecialSubStashGroup"))
            {
                string? id = row.TextOrNull("Id");
                // The table is flat: the two page headers come first ("UniqueMaps", "SpecialTypes"), then the page's
                // rows. Only the Special Maps page is listed here — the unique page is the legendary maps above.
                if (id == "SpecialTypes") { inSpecialPage = true; continue; }
                if (!inSpecialPage || id is null) continue;
                string name = row.TextOrNull("Name") ?? id;
                if (row.IntOrNull("BaseItemTypes") is int baseRow && items.Row(baseRow) is { } type)
                {
                    string zh = GmBridgeI18n.Current?.Item(type.Id, type.Name) ?? type.Name;
                    Add("base", type.Id, type.Name, zh, "特殊", 0, true, null);
                }
                else if (FindGuardianProxyBySpecial(id) is { } guardian)
                {
                    // 3.29 drops guardian maps as tier 14-16 MapKey items with a guardian implicit: the trade proxy
                    // base is only the display row (its name/zh is "裂界守卫：…占领的地图" / "…要塞地图").
                    string proxyName = items.Find(guardian.ProxyId)?.Name ?? name;
                    string zh = GmBridgeI18n.Current?.Item(guardian.ProxyId, proxyName) ?? proxyName;
                    Add("base", guardian.ProxyId, proxyName, zh, "特殊", 16, true, null);
                }
                else
                {
                    string zh = GmBridgeI18n.Current?.Word(name) ?? name;
                    Add("special", "", name, zh, "特殊", 0, false,
                        "没有独立物品基底：这张地图要靠对应的邀请/图鉴开启，不能直接发进背包");
                }
            }
        }
        return Serialize(new { ok = true, items = found, cat = "地图", sub });
    }

    /// <summary>Whether one classified item belongs to the page's current category filter (empty selects all).</summary>
    static bool InCategory(string cat, string sub, string wantCat, string wantSub) =>
        (wantCat.Length == 0 || wantCat == cat) && (wantSub.Length == 0 || wantSub == sub);

    /// <summary>The equipment classes the editor treats as worn gear (the ItemClasses ids).</summary>
    static readonly HashSet<string> EquipmentClasses = new(StringComparer.Ordinal)
    {
        "Claw", "Dagger", "Wand", "One Hand Sword", "Thrusting One Hand Sword", "One Hand Axe", "One Hand Mace",
        "Bow", "Staff", "Two Hand Sword", "Two Hand Axe", "Two Hand Mace", "Sceptre", "Rune Dagger", "Warstaff",
        "FishingRod", "Quiver", "Belt", "Gloves", "Boots", "Body Armour", "Helmet", "Shield", "Amulet", "Ring",
        "Trinket",
    };

    /// <summary>装备的三级（武器/护甲/饰品/副手）与四级（部位）分类：ItemClasses id → (组, 部位)。</summary>
    static readonly (string Class, string Group, string Label)[] EquipmentTaxonomy =
    [
        ("Claw", "武器", "爪"), ("Dagger", "武器", "匕首"), ("Wand", "武器", "法杖"),
        ("One Hand Sword", "武器", "单手剑"), ("One Hand Axe", "武器", "单手斧"), ("One Hand Mace", "武器", "单手锤"),
        ("Sceptre", "武器", "短杖"), ("Rune Dagger", "武器", "符文匕首"), ("Thrusting One Hand Sword", "武器", "细剑"),
        ("Bow", "武器", "弓"), ("Staff", "武器", "长杖"), ("Two Hand Sword", "武器", "双手剑"),
        ("Two Hand Axe", "武器", "双手斧"), ("Two Hand Mace", "武器", "双手锤"), ("Warstaff", "武器", "战杖"),
        ("FishingRod", "武器", "鱼竿"),
        ("Gloves", "护甲", "手套"), ("Boots", "护甲", "靴子"), ("Body Armour", "护甲", "胸甲"), ("Helmet", "护甲", "头盔"),
        ("Amulet", "饰品", "项链"), ("Ring", "饰品", "戒指"), ("Belt", "饰品", "腰带"), ("Trinket", "饰品", "饰品"),
        ("Quiver", "副手", "箭袋"), ("Shield", "副手", "盾牌"),
    ];

    static readonly Dictionary<string, (string Group, string Label)> EquipmentTaxonomyMap =
        EquipmentTaxonomy.ToDictionary(x => x.Class, x => (x.Group, x.Label), StringComparer.Ordinal);

    /// <summary>装备条目的三级/四级分类；「随机物品」（Gamble 基底）按文件名推断，Idol 等未列入的返回 null。</summary>
    static (string Group, string Label)? EquipmentKindOf(ItemCatalog.BaseType t)
    {
        if (EquipmentTaxonomyMap.TryGetValue(t.Class, out var hit)) return hit;
        if (t.Class != "HiddenItem") return null;
        int slash = t.Id.LastIndexOf('/');
        string file = slash >= 0 ? t.Id[(slash + 1)..] : t.Id;
        if (!file.EndsWith("Gamble", StringComparison.OrdinalIgnoreCase)) return null;
        string stem = file[..^"Gamble".Length];
        return stem switch
        {
            "Claw" => ("武器", "爪"), "Dagger" => ("武器", "匕首"), "RuneDagger" => ("武器", "符文匕首"),
            "Wand" => ("武器", "法杖"), "OneHandSword" => ("武器", "单手剑"), "ThrustingOneHandSword" => ("武器", "细剑"),
            "OneHandAxe" => ("武器", "单手斧"), "OneHandMace" => ("武器", "单手锤"), "Sceptre" => ("武器", "短杖"),
            "Bow" => ("武器", "弓"), "Staff" => ("武器", "长杖"), "Warstaff" => ("武器", "战杖"),
            "TwoHandSword" => ("武器", "双手剑"), "TwoHandAxe" => ("武器", "双手斧"), "TwoHandMace" => ("武器", "双手锤"),
            "FishingRod" => ("武器", "鱼竿"),
            _ when stem.StartsWith("Body", StringComparison.Ordinal) => ("护甲", "胸甲"),
            _ when stem.StartsWith("Helmet", StringComparison.Ordinal) => ("护甲", "头盔"),
            _ when stem.StartsWith("Gloves", StringComparison.Ordinal) => ("护甲", "手套"),
            _ when stem.StartsWith("Boots", StringComparison.Ordinal) => ("护甲", "靴子"),
            _ when stem.StartsWith("Shield", StringComparison.Ordinal) => ("副手", "盾牌"),
            _ when stem.StartsWith("Quiver", StringComparison.Ordinal) => ("副手", "箭袋"),
            "Amulet" => ("饰品", "项链"), "Ring" => ("饰品", "戒指"), "Belt" => ("饰品", "腰带"),
            "Trinket" => ("饰品", "饰品"),
            _ => null,
        };
    }

    static bool InEquipmentTaxonomy(ItemCatalog.BaseType t, string sub2, string sub3)
    {
        if (sub2.Length == 0 && sub3.Length == 0) return true;
        if (EquipmentKindOf(t) is not { } kind) return false;
        if (sub2.Length > 0 && kind.Group != sub2) return false;
        if (sub3.Length > 0 && kind.Label != sub3) return false;
        return true;
    }

    /// <summary>这个传奇是否有秽生（Foulborn）版本：world.db 的配对表存在且它的原始词缀里至少一条在定义中。</summary>
    static bool FoulbornEligible(ItemCatalog items, UniqueCatalog.Definition definition)
    {
        if (!GameDataCatalog.FoulbornMods.TryGetValue(UniqueCatalog.NameKey(definition.Name), out var pairs)) return false;
        var own = new List<ModCatalog.Mod>();
        foreach (string id in definition.Mods) if (items.Mods.ById(id) is { } m) own.Add(m);
        if (definition.RollGroups is not null)
            foreach (var g in definition.RollGroups)
                foreach (string id in g.Options) if (items.Mods.ById(id) is { } m) own.Add(m);
        if (definition.Variants is not null)
            foreach (var v in definition.Variants)
                foreach (string id in v.Mods) if (items.Mods.ById(id) is { } m) own.Add(m);
        foreach (var pair in pairs)
        {
            if (own.Any(m => m.Id == pair.Original)) return true;
            if (items.Mods.ById(pair.Original) is { Stats.Count: > 0 } orig)
                foreach (ModCatalog.Mod m in own)
                    if (m.Stats.Select(x => x.Id).SequenceEqual(orig.Stats.Select(x => x.Id))) return true;
        }
        return false;
    }

    /// <summary>这个传奇可出的退化（Vestigial）隐式词缀：<c>Divergent*</c>、Domain 1、GenerationType 3。</summary>
    static List<ModCatalog.Mod> VestigialModsFor(ItemCatalog items, string uniqueName)
    {
        var list = new List<ModCatalog.Mod>();
        if (!GameDataCatalog.VestigialMods.TryGetValue(UniqueCatalog.NameKey(uniqueName), out string[]? ids)) return list;
        foreach (string id in ids)
            if (id.StartsWith("Divergent", StringComparison.Ordinal) && items.Mods.ById(id) is { Domain: 1, GenerationType: 3 } mod)
                list.Add(mod);
        return list;
    }

    /// <summary>全部（或同类优先）秽生传奇词缀池，用于物品发送的「秽生装备词缀」随机附加。</summary>
    static List<ModCatalog.Mod> FoulbornPool(ItemCatalog items, UniqueCatalog uniques, ItemCatalog.BaseType? forType)
    {
        var all = new List<ModCatalog.Mod>();
        var same = new List<ModCatalog.Mod>();
        var seen = new HashSet<ushort>();
        foreach (UniqueCatalog.Definition definition in uniques.All)
        {
            if (!GameDataCatalog.FoulbornMods.TryGetValue(UniqueCatalog.NameKey(definition.Name), out var pairs)) continue;
            bool sameClass = forType is not null && items.Find(definition.BaseTypeId) is { } b && b.Class == forType.Class;
            foreach (var pair in pairs)
                if (items.Mods.ById(pair.Foulborn) is { } m && seen.Add(m.Hash))
                {
                    all.Add(m);
                    if (sameClass) same.Add(m);
                }
        }
        return same.Count > 0 ? same : all;
    }

    /// <summary>退化隐式词缀池（同类优先），用于物品发送的「退化装备词缀」随机附加。</summary>
    static List<ModCatalog.Mod> VestigialPool(ItemCatalog items, UniqueCatalog uniques, ItemCatalog.BaseType? forType)
    {
        var all = new List<ModCatalog.Mod>();
        var same = new List<ModCatalog.Mod>();
        var seen = new HashSet<ushort>();
        foreach (UniqueCatalog.Definition definition in uniques.All)
        {
            if (items.Find(definition.BaseTypeId) is not { } b) continue;
            bool sameClass = forType is not null && b.Class == forType.Class;
            foreach (ModCatalog.Mod m in VestigialModsFor(items, definition.Name))
                if (seen.Add(m.Hash))
                {
                    all.Add(m);
                    if (sameClass) same.Add(m);
                }
        }
        return same.Count > 0 ? same : all;
    }

    /// <summary>
    /// 精华的部位属性行（客户端 tooltip 的那段「弓：… / 箭袋：… / 护甲：…」）：<c>Essences</c> 表为每种精华给了
    /// 各部位一条 Display_*_ModsKey，按 tooltip 的顺序取出来，用中文 stat 描述渲染。
    /// </summary>
    static readonly (string Column, string Label, string LabelEn)[] EssenceDisplayColumns =
    [
        ("Display_Bow_ModsKey", "弓", "Bow"),
        ("Display_Quiver_ModsKey", "箭袋", "Quiver"),
        ("Display_TwoHandMeleeWeapon_ModsKey", "双手近战武器", "Two-handed melee weapon"),
        ("Display_Weapon_ModsKey", "其他武器", "Other weapon"),
        ("Display_Armour_ModsKey", "护甲", "Armour"),
        ("Display_Belt_ModsKey", "腰带", "Belt"),
        ("Display_Jewellery_ModsKey", "其他饰品", "Other jewellery"),
        ("Display_Items_ModsKey", "其他物品", "Other item"),
    ];

    static List<string> EssenceLines(ItemCatalog items, ItemCatalog.BaseType type, StatDescriptions descriptions, bool english = false)
    {
        if (!ClientTables.Has("Essences")) return [];
        ClientTable table = ClientTables.Table("Essences");
        for (int i = 0; i < table.Count; i++)
            if (table[i].IntOrNull("BaseItemTypesKey") == type.Row)
                return EssenceLines(items, table[i], descriptions, english);
        return [];
    }

    static List<string> EssenceLines(ItemCatalog items, ClientRow row, StatDescriptions descriptions, bool english)
    {
        var lines = new List<string>();
        foreach ((string col, string label, string labelEn) in EssenceDisplayColumns)
        {
            int? key = row.IntOrNull(col);
            if (key is not > 0 || items.Mods.Row(key.Value) is not { } m) continue;
            string text = PlainText(RenderMod(LineOf(m), descriptions));
            if (text.Length > 0) lines.Add(english ? labelEn + ": " + text : label + "：" + text);
        }
        return lines;
    }

    /// <summary>
    /// 精华的搜索目录：每个精华一条，把名称（中英文）、CurrencyItems 效果说明和说明里按部位的词缀行
    /// （中文 + 英文，见 <see cref="EssenceLines"/>）拼成可检索文本；查询（去掉空白、忽略大小写）包含其中即命中。
    /// 这样在物品发送页搜「冰霜伤害」「冰霜抗性」等说明里的词缀，就能找到对应的憎恨精华。
    /// </summary>
    static readonly Lazy<Dictionary<int, string>> _essenceSearch = new(BuildEssenceSearch);

    static Dictionary<int, string> BuildEssenceSearch()
    {
        var map = new Dictionary<int, string>();
        if (!ClientTables.Has("Essences")) return map;
        ItemCatalog items = Program.Items;
        StatDescriptions descriptions = GmBridgeI18n.Current?.Descriptions ?? StatDescriptions.Load();
        var byRow = new Dictionary<int, ItemCatalog.BaseType>();
        foreach (ItemCatalog.BaseType t in items.All) byRow.TryAdd(t.Row, t);
        ClientTable table = ClientTables.Table("Essences");
        for (int i = 0; i < table.Count; i++)
        {
            ClientRow row = table[i];
            int? key = row.IntOrNull("BaseItemTypesKey");
            if (key is not > 0 || !byRow.TryGetValue(key.Value, out ItemCatalog.BaseType? type)) continue;
            var sb = new System.Text.StringBuilder();
            sb.Append(type.Name).Append('\n');
            sb.Append(GmBridgeI18n.Current?.Item(type.Id, type.Name) ?? type.Name).Append('\n');
            if (GmBridgeI18n.Current?.Effect(type.Id) is { Length: > 0 } zhEffect) sb.Append(zhEffect).Append('\n');
            if (EffectEnglish(type) is { Length: > 0 } enEffect) sb.Append(enEffect).Append('\n');
            foreach (string line in EssenceLines(items, row, descriptions, english: false)) sb.Append(line).Append('\n');
            foreach (string line in EssenceLines(items, row, EnglishDescriptions, english: true)) sb.Append(line).Append('\n');
            string compact = CompactForSearch(sb.ToString());
            map[type.Row] = compact + "|" + GmBridgePinyin.Initials(sb.ToString());
        }
        return map;
    }

    static string CompactForSearch(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (char ch in s)
            if (!char.IsWhiteSpace(ch)) sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }

    static bool EssenceSearchHit(ItemCatalog.BaseType type, string query)
    {
        if (!_essenceSearch.Value.TryGetValue(type.Row, out string? text)) return false;
        string q = CompactForSearch(query);
        return q.Length > 0 && text.Contains(q, StringComparison.Ordinal);
    }

    /// <summary>Strips the client's inline markup (<c>&lt;AT3&gt;</c>, <c>{{…}}</c>, braces) from a display line.</summary>
    static string PlainText(string s)
    {
        if (s.Length == 0) return s;
        s = System.Text.RegularExpressions.Regex.Replace(s, "<[^>]+>", "");
        s = s.Replace("{{", "").Replace("}}", "").Replace("{", "").Replace("}", "");
        return s.Trim();
    }

    /// <summary>
    /// The ClientStrings <c>ItemDescription*</c> id a base item's type maps to (the "右键点击…" tooltip line), or null
    /// when the type has none. The id is <c>ItemDescription</c> + the class id with spaces removed; flasks share one
    /// line and each breachstone picks the line of its element.
    /// </summary>
    static string? DescriptionId(ItemCatalog.BaseType t)
    {
        string cls = t.Class ?? "", id = t.Id;
        if (cls.EndsWith("Flask", StringComparison.Ordinal)) return "ItemDescriptionFlask";
        if (cls is "Breachstones" or "Breachstone")
        {
            if (id.Contains("Chaos", StringComparison.Ordinal)) return "ItemDescriptionBreachMapItemChaos";
            if (id.Contains("Cold", StringComparison.Ordinal)) return "ItemDescriptionBreachMapItemCold";
            if (id.Contains("Fire", StringComparison.Ordinal)) return "ItemDescriptionBreachMapItemFire";
            if (id.Contains("Lightning", StringComparison.Ordinal)) return "ItemDescriptionBreachMapItemLightning";
            if (id.Contains("Physical", StringComparison.Ordinal)) return "ItemDescriptionBreachMapItemPhysical";
            return "ItemDescriptionBreachMapItem";
        }
        if (cls.Length == 0) return null;
        return "ItemDescription" + cls.Replace(" ", "").Replace("-", "");
    }

    /// <summary>
    /// A category-level description for the types the client has no per-item line for (essences, catalysts, generic
    /// stackable currency), so 「说明」 is not empty for 通货 / 精华 / 赛季.
    /// </summary>
    static string? CategoryDesc(ItemCatalog.BaseType t, string cat)
    {
        if (t.Id.Contains("CurrencyJewelleryQuality", StringComparison.Ordinal))
            return "催化剂：对首饰或深渊珠宝使用，提升某类词缀的品质。";
        if (t.Id.Contains("Mushrune", StringComparison.Ordinal))
            return "圣油：涂抹在天赋上，激活该天赋的涂油附魔。";
        if (t.Id.Contains("Breach", StringComparison.Ordinal) && t.Id.Contains("Shard", StringComparison.Ordinal))
            return "裂隙碎片：集齐 100 个可合成对应的裂隙石。";
        return cat switch
        {
            "精华" => "精华：对一件普通、魔法或稀有物品使用，可为它附加一条固定词缀。",
            "通货" => "可堆叠通货：用于制作、交易或开启玩法内容。",
            "碎片" => "地图/玩法碎片：在对应装置或个人地图装置中使用。",
            _ => null,
        };
    }

    /// <summary>The English effect line of a currency/ember base (CurrencyItems.Description), or null.</summary>
    static string? EffectEnglish(ItemCatalog.BaseType t) => _currencyEnglish.Value.GetValueOrDefault(t.Row);

    static readonly Lazy<Dictionary<int, string>> _currencyEnglish = new(BuildCurrencyEnglish);

    static Dictionary<int, string> BuildCurrencyEnglish()
    {
        var map = new Dictionary<int, string>();
        if (!ClientTables.Has("CurrencyItems")) return map;
        ClientTable table = ClientTables.Table("CurrencyItems");
        for (int i = 0; i < table.Count; i++)
        {
            ClientRow row = table[i];
            int? key = row.IntOrNull("BaseItemTypesKey");
            string? text = row.Text("Description");
            if (key is > 0 && !string.IsNullOrWhiteSpace(text)) map.TryAdd(key.Value, text.Trim());
        }
        return map;
    }

    /// <summary>The English text of a ClientStrings <c>ItemDescription*</c> row, or null.</summary>
    static string? DescEnglish(string id) => _stringEnglish.Value.GetValueOrDefault(id);

    static readonly Lazy<Dictionary<string, string>> _stringEnglish = new(BuildStringEnglish);

    static Dictionary<string, string> BuildStringEnglish()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!ClientTables.Has("ClientStrings")) return map;
        ClientTable table = ClientTables.Table("ClientStrings");
        for (int i = 0; i < table.Count; i++)
        {
            ClientRow row = table[i];
            string? id = row.Text("Id");
            string? text = row.Text("Text");
            if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(text)) map.TryAdd(id, text.Trim());
        }
        return map;
    }

    /// <summary>The category line's English wording (see <see cref="CategoryDesc"/>), or null.</summary>
    static string? CategoryDescEnglish(string cat) => cat switch
    {
        "精华" => "Essence: use on a normal, magic or rare item to add one fixed affix.",
        "通货" => "Stackable currency: used for crafting, trading or opening content.",
        "碎片" => "Map or mechanic fragment: used in its device or the personal map device.",
        "药剂" => "Flask: charges as you kill, then use it for its effect.",
        "地图" => "Map: open it in the map device to run the area.",
        _ => null,
    };

    /// <summary>Whether a base type is one of the hidden →「随机X」gamble bases (Id ends with <c>Gamble</c>).</summary>
    static bool IsGambleBase(ItemCatalog.BaseType t) =>
        t.Id.EndsWith("Gamble", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The real equipment a「随机X」gamble base turns into: the item's art path names its class, so the candidates are
    /// the equipment bases in the same folder whose file name starts with the gamble's (minus <c>Gamble</c>). Rapiers —
    /// "Random Rapier" — live in a different folder but class, so they fall back to the Thrusting One Hand Sword class.
    /// Null when nothing matches (send the base as it is).
    /// </summary>
    static ItemCatalog.BaseType? GambleReward(ItemCatalog items, ItemCatalog.BaseType gamble)
    {
        string bid = gamble.Id;
        int slash = bid.LastIndexOf('/');
        if (slash < 0) return null;
        string dir = bid[..(slash + 1)], file = bid[(slash + 1)..];
        if (!file.EndsWith("Gamble", StringComparison.OrdinalIgnoreCase)) return null;
        string prefix = dir + file[..^"Gamble".Length];
        var candidates = new List<ItemCatalog.BaseType>();
        foreach (ItemCatalog.BaseType t in items.All)
        {
            if (t.Id.Equals(bid, StringComparison.OrdinalIgnoreCase)) continue;
            if (!t.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!EquipmentClasses.Contains(t.Class) && t.Class != "AtlasRelic") continue;
            candidates.Add(t);
        }
        if (candidates.Count == 0 && bid.Contains("ThrustingOneHandSword", StringComparison.OrdinalIgnoreCase))
            foreach (ItemCatalog.BaseType t in items.All)
                if (t.Class == "Thrusting One Hand Sword") candidates.Add(t);
        return candidates.Count == 0 ? null : candidates[Random.Shared.Next(candidates.Count)];
    }

    /// <summary>
    /// The page's category of one item type: 装备/通货/赛季/技能石/精华/地图/碎片/药剂/海图/珠宝/其他, with the
    /// sub-group the picker chips use (装备 普通|传奇, 通货 通用|异界|联盟, 赛季 the six leagues, 技能石 by colour,
    /// 碎片 地图碎片|圣甲虫|永火|古灵). The order below is the priority: a Blight incubator is 通货-联盟, a
    /// Blight scarab is 碎片-圣甲虫, and a Blighted map stays 地图.
    /// </summary>
    /// <summary>
    /// The item's category, then — for 通货 only — the sub-tab the game's own currency stash puts it in
    /// (<c>CurrencyStashTabLayout.SlotGroup</c>: 0 通用 / 1 异界 / 2 联盟). Everything else keeps the rules below.
    /// </summary>
    static (string Cat, string Sub) Classify(ItemCatalog items, ItemCatalog.BaseType t, bool unique)
    {
        (string cat, string sub) = ClassifyCore(items, t, unique);
        if (cat != "通货") return (cat, sub);
        // 基础通货（磨刀石/污秽磨刀石）：即使不在通货仓库布局里也留在「通用」
        if (t.Id is "Metadata/Items/Currency/CurrencyWeaponQuality" or "Metadata/Items/Currency/CurrencyHellscapeWeaponQuality")
            return (cat, "通用");
        // poedb 细分出来的子项（文身/符文/魔瓶/孕育石）保持不动
        if (sub is "文身" or "符文" or "魔瓶" or "孕育石") return (cat, sub);
        // 其余通货：在游戏通货仓库布局里的按其子页（通用/异界/联盟）；不在布局里的归「其它」
        return (cat, CurrencySubTabOf(t.Row) ?? "其它");
    }

    /// <summary>A base item's currency-stash sub-tab (通用/异界/联盟), or null when the layout does not hold it.</summary>
    static string? CurrencySubTabOf(int row)
    {
        foreach (var (storedItem, group) in _currencyStashRows.Value)
            if (storedItem == row) return group switch { 1 => "异界", 2 => "联盟", _ => "通用" };
        return null;
    }

    static readonly Lazy<List<(int StoredItem, int Group)>> _currencyStashRows = new(BuildCurrencyStashRows);
    static List<(int StoredItem, int Group)> BuildCurrencyStashRows()
    {
        var rows = new List<(int, int)>();
        if (!ClientTables.Has("CurrencyStashTabLayout")) return rows;
        ClientTable table = ClientTables.Table("CurrencyStashTabLayout");
        for (int i = 0; i < table.Count; i++)
        {
            ClientRow r = table[i];
            int? item = r.IntOrNull("StoredItem"), group = r.IntOrNull("SlotGroup");
            if (item is > 0 && group is { } g) rows.Add((item.Value, g));
        }
        return rows;
    }

    static (string Cat, string Sub) ClassifyCore(ItemCatalog items, ItemCatalog.BaseType t, bool unique)
    {
        string id = t.Id, cls = t.Class ?? "";
        bool Has(string s) => id.Contains(s, StringComparison.OrdinalIgnoreCase);
        bool Tag(Func<string, bool> f)
        {
            foreach (string x in t.Tags) if (f(x)) return true;
            return false;
        }

        if (cls is "DeepwaterChart" or "CursedDucat" || Has("/Deepwater/")) return ("海图", "");
        if (Has("CurrencyEssence") || Tag(x => x == "essence")) return ("精华", "");
        if (cls is "Active Skill Gem" or "Support Skill Gem")
            return ("技能石", GemColourSub(items.Gem(t)?.Colour ?? 0));
        if (cls == "DivinationCard") return ("命运卡", "");
        if (cls == "HeistBlueprint") return ("蓝图", "");
        if (cls == "QuestItem" || Has("/QuestItems/")) return ("其它", "任务物品");
        if (cls == "Map") return ("地图", "");
        if (cls is "AtlasUpgradeItem" or "AtlasRelic" or "MapKey" || Has("CurrencySealMap") || Has("CurrencyMapQuality"))
            return ("通货", "异界");
        // 通货按 poedb 的小节细分：文身 / 符文 / 魔瓶 / 孕育石 各自成子项
        if (Has("AncestralTattoo")) return ("通货", "文身");
        if (Has("Runegraft")) return ("通货", "符文");
        if (Has("CurrencyIncursionVial")) return ("通货", "魔瓶");
        if (Has("Incubation") || cls is "Incubator" or "IncubatorStackable") return ("通货", "孕育石");
        if (Has("CurrencyAffliction") || Has("Simulacrum")
            || Tag(x => x is "affliction_orb" or "affliction_splinter" or "simulacrum_boss")) return ("赛季", "迷雾");
        if (Has("Scarab") || Has("CurrencyStackedScarab")) return ("碎片", "圣甲虫");
        // 裂隙碎片（Splinter of X）：从「赛季/裂隙」挪到「碎片/裂隙」，和裂隙石/祝福分开
        if (Has("Breach") && Has("Shard")) return ("碎片", "裂隙");
        if (cls is "DelveSocketableCurrency" or "DelveStackableSocketableCurrency" || Has("CurrencyDelveCrafting")
            || Has("/Delve/") || Tag(x => x.StartsWith("delve_", StringComparison.Ordinal))) return ("赛季", "地心");
        if (Has("Blight") || Has("CurrencyAnoint") || Tag(x => x.StartsWith("blight_", StringComparison.Ordinal)))
            return ("赛季", "菌潮");
        // 圣油（Mushrune*，Clear/Tainted/… 共 17 种）属于菌潮涂油，不再归到「通货/通用」
        if (Has("Mushrune")) return ("赛季", "菌潮");
        if (cls == "Breachstone" || Has("CurrencyBreach") || Has("BreachFragment")
            || Tag(x => x.StartsWith("breach_", StringComparison.Ordinal) || x == "breachstone")) return ("赛季", "裂隙");
        // 催化剂（CurrencyJewelleryQuality*）属于致命贪婪，只在这里列出，不再重复出现在「通货/通用」
        if (Has("CurrencyJewelleryQuality")) return ("赛季", "致命贪婪");
        if (Has("Ultimatum") || Has("CurrencyAddModQuality")) return ("赛季", "致命贪婪");
        if (cls is "SmallRelic" or "MediumRelic" or "LargeRelic" or "Relic" or "SanctumSpecialRelic" or "ItemisedSanctum"
            || Has("/Sanctum/")) return ("赛季", "永生禁域");
        // 萃取物（Tincture）按药剂处理，与药水分属两个子分类；传奇萃取物走同一路径
        if (cls == "Tincture") return ("药剂", "萃取物");
        if (cls.EndsWith("Flask", StringComparison.Ordinal)) return ("药剂", "药水");
        if (cls is "Jewel" or "AbyssJewel") return ("珠宝", "");
        // 「随机武器/护甲/首饰」基底：Id 以 Gamble 结尾、客户端归为 HiddenItem 的那批（随机单手剑、随机护甲胸甲…），
        // 原本掉进「其它」，挪到装备下的「随机物品」子分类，方便和普通/传奇装备分开查找
        if (cls == "HiddenItem" && id.EndsWith("Gamble", StringComparison.Ordinal)) return ("装备", "随机物品");
        if (EquipmentClasses.Contains(cls)) return ("装备", unique ? "传奇" : "普通");
        if (Has("CurrencyEldritch")) return ("碎片", "古灵");
        // 永火 = 不灭余烬（Allflame，NecropolisPack 类 + 库勒马克等余烬）；顺带保留辛迪加加密通货
        if (cls is "NecropolisPack" or "ItemisedNecropolisPack" || Has("NecropolisPack") || Has("Allflame")
            || Has("CurrencyRerollRareVeiled")) return ("碎片", "永火");
        // 地图碎片桶改名「通用」：明确的 MapFragment 归这里；其它说不清用途的碎片（MiscMapItem / UniqueFragment /
        // VaultKey / LabyrinthMapItem 等）归「碎片/其它」，不再和标准地图碎片混在一起
        if (cls == "MapFragment") return ("碎片", "通用");
        if (cls is "UniqueFragment" or "MiscMapItem" or "LabyrinthMapItem" || Has("/MapFragments/"))
            return ("碎片", "其它");
        if (cls is "Currency" or "StackableCurrency" or "Gold") return ("通货", "通用");
        if (cls is "Leaguestone" or "AnimalCharm" or "MetamorphosisDNA"
            or "ArchnemesisMod" or "SentinelDrone" or "MemoryLine" or "IncursionItem" or "UniqueShard" or "UniqueShardBase"
            or "BrequelFruit" || Has("CurrencyRitual")
            || Has("CurrencySilverCoin") || Has("CurrencyRefreshBarter") || Has("CurrencyPerandusCoin"))
            return ("通货", "联盟");
        return ("其它", GmBridgeI18n.Current?.Class(cls, cls) ?? cls);
    }

    // ---- the character's worn items --------------------------------------------------------------------------------

    /// <summary>The equipment slots the page edits, in the order it lists them.</summary>
    static readonly (byte Row, string Key, string Label)[] EquipmentSlots =
    [
        (PlayerInventories.Weapon1, "weapon1", "武器 I"),
        (PlayerInventories.Offhand1, "offhand1", "副手 I"),
        (PlayerInventories.Weapon2, "weapon2", "武器 II"),
        (PlayerInventories.Offhand2, "offhand2", "副手 II"),
        (PlayerInventories.Helmet, "helmet", "头盔"),
        (PlayerInventories.BodyArmour, "body", "胸甲"),
        (PlayerInventories.Gloves, "gloves", "手套"),
        (PlayerInventories.Boots, "boots", "鞋子"),
        (PlayerInventories.Belt, "belt", "腰带"),
        (PlayerInventories.Amulet, "amulet", "项链"),
        (PlayerInventories.Ring1, "ring1", "戒指 I"),
        (PlayerInventories.Ring2, "ring2", "戒指 II"),
        // 第三戒指槽（row 102）：服务端与协议本来就支持（The Unseen Hand / 解锁第三戒指的模组），这里也给一个装备位
        (PlayerInventories.Ring3, "ring3", "戒指 III"),
        (PlayerInventories.Flask, "flask", "药剂"),
    ];

    byte[] EquipmentJson(Player player)
    {
        ItemCatalog items = Game.ItemsFor(player);
        PlayerInventories inventories = Game.ItemsOf(player);
        var slots = new JsonArray();
        foreach ((byte row, string key, string label) in EquipmentSlots)
        {
            var list = new JsonArray();
            foreach (InventoryItem held in inventories.Items(row))
            {
                var type = items.ByHash(held.Item.TypeHash);
                list.Add(new JsonObject
                {
                    ["id"] = held.Id,
                    ["x"] = held.X,
                    ["y"] = held.Y,
                    ["name"] = type?.Name ?? $"0x{held.Item.TypeHash:x8}",
                    ["nameZh"] = type is null ? null : GmBridgeI18n.Current?.Item(type.Id, type.Name) ?? type.Name,
                    ["rarity"] = held.Item.Rarity.ToString().ToLowerInvariant(),
                    ["spec"] = ItemSpec(held.Item, items),
                    ["mods"] = ItemMods(held.Item, items),
                });
            }
            slots.Add(new JsonObject { ["row"] = row, ["key"] = key, ["label"] = label, ["items"] = list });
        }
        return Serialize(new { ok = true, online = true, slots });
    }

    /// <summary>An item as the crafter's JSON spec, so the page can edit it and send it back through the same builder.</summary>
    static JsonObject ItemSpec(Item item, ItemCatalog items)
    {
        var spec = new JsonObject
        {
            ["base"] = items.ByHash(item.TypeHash)?.Id ?? "",
            ["rarity"] = item.Rarity.ToString().ToLowerInvariant(),
            ["itemLevel"] = item.ItemLevel,
            ["quality"] = item.Quality,
            ["identified"] = item.Identified,
        };
        if (item.RelicStyle is byte relicStyle) spec["relicStyle"] = relicStyle;
        var states = new JsonArray();
        if (item.Corrupted) states.Add("corrupted");
        if (item.Mirrored) states.Add("mirrored");
        if (item.Split) states.Add("split");
        if (item.Synthesised) states.Add("synthesised");
        foreach (ItemInfluence influence in new[]
            { ItemInfluence.Shaper, ItemInfluence.Elder, ItemInfluence.Crusader, ItemInfluence.Redeemer, ItemInfluence.Hunter, ItemInfluence.Warlord })
            if ((item.Influences & influence) != 0) states.Add(influence.ToString().ToLowerInvariant());
        if (states.Count > 0) spec["states"] = states;
        if (item.Foulborn) spec["foulborn"] = true;
        if (item.Vestigial) spec["vestigial"] = true;
        if (item.FracturedCount > 0) spec["fractured"] = item.FracturedCount;
        if (item.NameWords.Count > 0)
            spec["name"] = new JsonArray([.. item.NameWords.Select(w => (JsonNode)JsonValue.Create(w))]);
        if (item.Sockets.Count > 0) spec["sockets"] = SocketLayout.Describe(item);
        var mods = new JsonArray();
        foreach (ItemMod m in item.Mods)
        {
            ModCatalog.Mod? row = items.Mods.ByHash(m.Hash);
            var one = new JsonObject
            {
                ["id"] = row?.Id ?? "",
                ["section"] = m.Section.ToString().ToLowerInvariant(),
                // GenerationType 让编辑页的前缀/后缀计数与占位判断对读回来的旧装备也成立
                ["generation"] = row?.GenerationType ?? 0,
            };
            if (m.Values.Count > 0)
                one["values"] = new JsonArray([.. m.Values.Select(v => (JsonNode)JsonValue.Create(v))]);
            mods.Add(one);
        }
        if (mods.Count > 0) spec["mods"] = mods;
        return spec;
    }

    /// <summary>An item's mods with their catalog wording, for the editor's list.</summary>
    JsonArray ItemMods(Item item, ItemCatalog items)
    {
        CatalogIndex index = Index();
        var list = new JsonArray();
        ItemCatalog.BaseType? itemType = items.ByHash(item.TypeHash);
        int abyssMax = AbyssSocketMax(itemType);
        foreach (ItemMod m in item.Mods)
        {
            string id = items.Mods.ByHash(m.Hash)?.Id ?? "";
            bool abyssMod = id == AbyssSocketModId;
            // A legendary item's own affix is in no pool, so the crafter index has no row for it; word it from the
            // mod table instead of showing the id with no 说明 (the belt rows in the editor used to read bare ids).
            ModInfo? info = index.Mods.GetValueOrDefault(id) ?? LoneModInfo(items, id);
            var values = new JsonArray();
            for (int i = 0; i < m.Values.Count; i++)
            {
                int rolled = m.Values[i];
                int min = rolled, max = rolled;
                if (info is not null && i < info.Stats.Count)
                {
                    JsonNode? stat = info.Stats[i];
                    min = IntNode(stat?["min"]) ?? rolled;
                    max = IntNode(stat?["max"]) ?? rolled;
                }
                if (abyssMod && i == 0) { min = 1; max = abyssMax; }
                values.Add(new JsonObject { ["value"] = rolled, ["min"] = min, ["max"] = max });
            }
            var row = new JsonObject
            {
                ["id"] = id,
                ["name"] = info?.Name ?? id,
                ["nameZh"] = info?.NameZh ?? id,
                ["section"] = m.Section.ToString().ToLowerInvariant(),
                ["generation"] = info?.Generation ?? 0,
                ["text"] = info is null ? "" : RenderMod(info, m.Values),
                ["textEn"] = info is null ? "" : RenderModEnglish(info, m.Values),
                ["values"] = values,
            };
            if (abyssMod) { row["abyssSocket"] = true; row["abyssMax"] = abyssMax; }
            list.Add(row);
        }
        return list;
    }

    /// <summary>A mod's wording for one roll: the variant its values pick, with those values substituted.</summary>
    static string RenderMod(ModInfo info, IReadOnlyList<int> values)
    {
        if (info.Stats.Count == 0) return "";
        StatDescriptions descriptions = GmBridgeI18n.Current?.Descriptions ?? StatDescriptions.Load();
        var ranges = new List<(int Min, int Max)>();
        for (int i = 0; i < info.Stats.Count; i++)
        {
            int v = i < values.Count ? values[i] : 0;
            ranges.Add((v, v));
        }
        // Re-render from the mod's own line: the same rules, the roll's values instead of the range.
        var line = new JsonObject
        {
            ["stats"] = new JsonArray([.. info.Stats.Select((s, i) => (JsonNode)new JsonObject
            {
                ["id"] = (string?)s?["id"] ?? "", ["min"] = ranges[i].Min, ["max"] = ranges[i].Max,
            })]),
        };
        return RenderMod(line, descriptions);
    }

    // ---- writes ----------------------------------------------------------------------------------------------------

    /// <summary>An optional integer field of the item spec (null when absent or not a number).</summary>
    static int? SpecInt(string spec, string key)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(spec);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(key, out JsonElement v)
                && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n))
                return n;
        }
        catch { }
        return null;
    }

    static bool SpecFlag(string spec, string key)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(spec);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.True;
        }
        catch { return false; }
    }

    /// <summary>The spec as ItemCrafter.Build can take it: its socket parser (SocketLayout.Parse) only knows R/G/B/W,
    /// while ItemSpec describes a Stygian Vise's built-in Abyss socket as "A" (or a delve socket as "D"). Such a
    /// layout is dropped here so the base creates its own default socket (Abyss for the Stygian Vise), and the copy
    /// path carries the original sockets/links over through SameSockets.</summary>
    static string BuildSpec(string spec)
    {
        try
        {
            if (JsonNode.Parse(spec) is not JsonObject root || root["sockets"] is not JsonValue value
                || !value.TryGetValue(out string? layout) || layout is null)
                return spec;
            bool hasAbyss = layout.Any(c => c is 'A' or 'a');
            bool hasOtherUnknown = layout.Any(c => c is not ('R' or 'G' or 'B' or 'W' or 'r' or 'g' or 'b' or 'w' or ' ' or '-' or 'A' or 'a'));
            if (!hasAbyss && !hasOtherUnknown) return spec;
            if (hasOtherUnknown) { root.Remove("sockets"); return root.ToJsonString(); }
            // 深渊孔（A）交给词缀数量重新生成：这里只保留普通孔的布局（空格/链接分组不变）；
            // 全是深渊孔时写成空的布局，让 ItemCrafter 不要退回默认普通孔。
            var groups = new List<string>();
            foreach (string word in layout.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string ordinary = new(word.Where(c => c is not ('A' or 'a')).ToArray());
                if (ordinary.Replace("-", "").Length > 0) groups.Add(ordinary);
            }
            root["sockets"] = string.Join(" ", groups);
            return root.ToJsonString();
        }
        catch { return spec; }
    }

    /// <summary>How many abyssal sockets the page's socket layout already lists ("A"/"a" letters); used to keep
    /// the item's total socket count when an existing abyss-socket item is copied or re-edited.</summary>
    static int AbyssSocketsInSpec(string spec)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(spec);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("sockets", out JsonElement value) || value.ValueKind != JsonValueKind.String)
                return 0;
            string? layout = value.GetString();
            if (string.IsNullOrEmpty(layout)) return 0;
            int count = 0;
            foreach (char c in layout) if (c is 'A' or 'a') count++;
            return count;
        }
        catch { return 0; }
    }

    /// <summary>
    /// Writes an item the page composed to a slot: the spec is built the way the launcher's crafter composes one.
    /// An item being <em>edited</em> (an id on both sides) is never replaced in place — the change would drop the
    /// gems socketed in it, which the spec does not carry. The edited copy goes to the backpack instead and the worn
    /// original (with its gems) stays as it is; when the socket layout is unchanged the copy takes the original's
    /// sockets along <em>without</em> the socketed skill gems (the originals stay in the worn item). Only an empty
    /// slot is written directly. <paramref name="keepSkin"/> is the page's 传奇外观保留 option: the copy keeps the
    /// original's artwork, name and skin while carrying the edited mods. Spec flag <c>maxValues</c> sends every mod at
    /// its highest roll (T1 max); otherwise values are clamped to each mod's min/max unless <c>customValues</c> is set
    /// (which lets the page send values beyond the roll range).
    /// </summary>
    async Task<byte[]> EquipSet(Player player, string slotKey, uint itemId, string spec, bool keepSkin)
    {
        byte row = 0;
        string key = "", label = "";
        bool known = false;
        foreach (var slot in EquipmentSlots)
            if (slot.Key.Equals(slotKey, StringComparison.OrdinalIgnoreCase)) { (row, key, label) = slot; known = true; break; }
        if (!known) return Error($"没有这个装备位 {slotKey}");
        ItemCatalog items = Game.ItemsFor(player);
        PlayerInventories inventories = Game.ItemsOf(player);
        int priorAbyss = AbyssSocketsInSpec(spec);
        if (ItemCrafter.Build(items, Game.RollsFor(player), BuildSpec(spec), player.Pools.Level, Random.Shared, out string? error) is not { } built)
            return Error(error ?? "做不出这件装备");
        built = built with { Foulborn = SpecFlag(spec, "foulborn"), Vestigial = SpecFlag(spec, "vestigial") };
        // 外观颜色（闪箔样式）：spec.relicStyle 是 RelicItemEffectVariations 的行号（0 默认闪箔，1–6 经典色，7–12 天界色）
        if (SpecInt(spec, "relicStyle") is int relicStyle)
            built = built with { RelicStyle = (byte)Math.Clamp(relicStyle, 0, 12) };
        if (SpecFlag(spec, "maxValues"))
            built = MaxRolled(player, built);   // 「最高的发」：每条词缀取自身 T1 最高值
        else if (!SpecFlag(spec, "customValues"))
            built = ClampModValues(built, items);
        if (items.ByHash(built.TypeHash) is not { } type) return Error("不认识这个基底");
        if (!TryApplyAbyssSocketImplicit(built, type, items, priorAbyss, out built, out string? abyssError))
            return Error(abyssError ?? "深渊插槽词缀无效");

        InventoryItem? placed = null;
        bool copied = false;
        var added = new List<InventoryItem>();
        var removed = new List<uint>();
        await player.Frames.Run(async () =>
        {
            if (itemId != 0 && inventories.Items(row).FirstOrDefault(i => i.Id == itemId) is { } old)
            {
                // The edited copy to the backpack, the worn original untouched (see the summary).
                // 复制件沿用原装备的插槽颜色与链接，但不带走镶嵌在里面的技能宝石（Gem = null）。
                if (SameSockets(old.Item, built))
                    built = built with
                    {
                        Sockets = [.. old.Item.Sockets.Select(s => s with { Gem = null })],
                        Links = old.Item.Links,
                    };
                if (keepSkin)
                    built = built with
                    {
                        VisualIdentity = old.Item.VisualIdentity,
                        NameWords = old.Item.NameWords,
                        CustomName = old.Item.CustomName,
                        SkinTransferSource = old.Item.SkinTransferSource,
                    };
                if (inventories.FreeCell(PlayerInventories.MainInventory, type.Width, type.Height, Game.ShapeOf) is not { } cell)
                {
                    error = "背包没有空位";
                    return;
                }
                InventoryItem just = inventories.Put(PlayerInventories.MainInventory, new InventoryItem(inventories.NewItemId(), cell.X, cell.Y, built));
                placed = just;
                added.Add(just);
                copied = true;
                await Program.PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                    inventories.NextRevision(PlayerInventories.MainInventory), removed, added), $"0x00bf inventory 1: gm-bridge 装备改件复制到背包");
            }
            else
            {
                if (inventories.FreeCell(row, type.Width, type.Height, Game.ShapeOf) is not { } cell)
                {
                    error = $"{label} 没有空位";
                    return;
                }
                InventoryItem just = inventories.Put(row, new InventoryItem(inventories.NewItemId(), cell.X, cell.Y, built));
                placed = just;
                added.Add(just);
                await Program.PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(row),
                    inventories.NextRevision(row), removed, added), $"0x00bf {key}: gm-bridge 装备写入");
                await Game.SendEquipment(player, inventories);
            }
        });
        if (placed is not { } shown) return Error(error ?? "写入失败");
        string shownName = items.ByHash(shown.Item.TypeHash)?.Name ?? "";
        return Serialize(new
        {
            ok = true,
            slot = key,
            label,
            copied,
            item = new JsonObject
            {
                ["id"] = shown.Id,
                ["name"] = shownName,
                ["nameZh"] = GmBridgeI18n.Current?.Item(items.ByHash(shown.Item.TypeHash)?.Id ?? "", shownName) ?? shownName,
                ["rarity"] = shown.Item.Rarity.ToString().ToLowerInvariant(),
                ["spec"] = ItemSpec(shown.Item, items),
                ["mods"] = ItemMods(shown.Item, items),
            },
        });
    }

    /// <summary>Clamps every mod value back into its own Mods.dat roll range (the page's default, without 自定义数值).</summary>
    static Item ClampModValues(Item item, ItemCatalog items)
    {
        ModCatalog mods = items.Mods;
        int abyssMax = AbyssSocketMax(items.ByHash(item.TypeHash));
        var list = new List<ItemMod>(item.Mods.Count);
        foreach (ItemMod m in item.Mods)
        {
            if (mods.ByHash(m.Hash) is not { } row) { list.Add(m); continue; }
            if (row.Id == AbyssSocketModId)
            {
                var abyssValues = new List<int>(m.Values.Count);
                for (int i = 0; i < m.Values.Count; i++)
                    abyssValues.Add(i == 0 ? Math.Clamp(m.Values[i], 1, abyssMax) : m.Values[i]);
                list.Add(m with { Values = abyssValues });
                continue;
            }
            var values = new List<int>(m.Values.Count);
            for (int i = 0; i < m.Values.Count; i++)
            {
                if (i >= row.Stats.Count) { values.Add(m.Values[i]); continue; }
                var (min, max) = row.RangeAt(i);
                values.Add(Math.Clamp(m.Values[i], min, max));
            }
            list.Add(m with { Values = values });
        }
        return item with { Mods = list };
    }

    /// <summary>Whether both items have the same socket colours and links, so one's socketed gems fit the other.</summary>
    static bool SameSockets(Item a, Item b)
    {
        if (a.Sockets.Count != b.Sockets.Count) return false;
        for (int i = 0; i < a.Sockets.Count; i++)
            if (a.Sockets[i].Colour != b.Sockets[i].Colour) return false;
        IReadOnlyList<byte> la = a.Links ?? Array.Empty<byte>(), lb = b.Links ?? Array.Empty<byte>();
        return la.SequenceEqual(lb);
    }

    const string AbyssSocketModId = "AbyssJewelSocketImplicit";

    /// <summary>深渊插槽数量上限：戒指/项链 1 个，其余装备 1–2 个。</summary>
    static int AbyssSocketMaxForClass(string? itemClass) => itemClass is "Ring" or "Amulet" ? 1 : 2;

    static int AbyssSocketMax(ItemCatalog.BaseType? type) => AbyssSocketMaxForClass(type?.Class);

    static bool IsAbyssSocketBase(string? itemClass) =>
        itemClass is not null && EquipmentClasses.Contains(itemClass);

    /// <summary>
    /// 「拥有 X 个深渊插槽」（AbyssJewelSocketImplicit）的处理：同一件装备只允许一条（重复添加/重复发送报错）；
    /// 数值按职业限制 1–2（戒指/项链 1）；再按数值真正改出深渊孔——
    /// 普通孔位按需要相应减少，总数不超过该装备的孔位上限；戒指/项链/腰带这类无普通孔位的装备按数值给深渊孔。
    /// </summary>
    static bool TryApplyAbyssSocketImplicit(Item item, ItemCatalog.BaseType type, ItemCatalog items, int priorAbyss, out Item result, out string? error)
    {
        result = item;
        error = null;
        var hits = new List<(int Index, ItemMod Mod)>();
        for (int i = 0; i < item.Mods.Count; i++)
            if (items.Mods.ByHash(item.Mods[i].Hash) is { } row && row.Id == AbyssSocketModId)
                hits.Add((i, item.Mods[i]));
        if (hits.Count == 0) return true;
        if (hits.Count > 1)
        {
            error = "同一件装备只能有一条「拥有深渊插槽」词缀，请先移除多余的那条";
            return false;
        }
        var (index, mod) = hits[0];
        int max = AbyssSocketMax(type);
        int raw = mod.Values.Count > 0 ? mod.Values[0] : 1;
        int count = Math.Clamp(raw, 1, max);
        var mods = new List<ItemMod>(item.Mods);
        mods[index] = mod with { Values = [count] };
        result = ApplyAbyssSockets(item with { Mods = mods }, type, count, priorAbyss);
        return true;
    }

    static Item ApplyAbyssSockets(Item item, ItemCatalog.BaseType type, int count, int priorAbyss)
    {
        count = Math.Clamp(count, 1, SocketLayout.MaximumSockets);
        if (type.Id == "Metadata/Items/Belts/BeltAbyss")
            return item with { Sockets = [.. Enumerable.Repeat(new ItemSocket(SocketColour.Abyss), count)], Links = null };
        int capacity = CurrencyEffects.SocketCapacity(item, type);
        var old = item.Sockets;
        var ordinary = old.Where(s => s.Colour != SocketColour.Abyss).ToList();
        // 深渊孔占用原有孔位：普通孔位相应减少，使总孔数不超过该装备实际孔位数
        // （原布局里已经有的深渊孔也计入总孔数，避免再次复制/修改时反复吞掉普通孔位）。
        int total = capacity > 0 ? Math.Min(capacity, ordinary.Count + Math.Max(0, priorAbyss)) : 0;
        int keep = capacity > 0 ? Math.Max(0, Math.Min(ordinary.Count, total - count)) : 0;
        var links = new List<byte>();
        if (keep > 0)
        {
            IReadOnlyList<byte> oldLinks = item.Links ?? [];
            int i = 0, remaining = keep, groupIndex = 0;
            while (i < old.Count && remaining > 0)
            {
                int size = groupIndex < oldLinks.Count ? oldLinks[groupIndex] : 1;
                groupIndex++;
                int take = 0;
                for (int k = 0; k < size && i < old.Count; k++, i++)
                {
                    if (old[i].Colour == SocketColour.Abyss) continue;
                    if (remaining <= 0) continue;
                    take++; remaining--;
                }
                if (take > 0) links.Add((byte)take);
            }
        }
        for (int i = 0; i < count; i++) links.Add(1);
        var sockets = new List<ItemSocket>();
        sockets.AddRange(ordinary.Take(keep));
        for (int i = 0; i < count; i++) sockets.Add(new ItemSocket(SocketColour.Abyss));
        return item with { Sockets = sockets, Links = links.Count > 0 ? links : null };
    }

    /// <summary>给普通装备随机附加 1 条秽生（Foulborn）词缀：同类传奇的 Foulborn 词缀池里随机挑一条，避免同族冲突，并标记 Foulborn。</summary>
    static Item AddFoulbornMod(ItemCatalog items, UniqueCatalog uniques, Item item, ItemCatalog.BaseType type, Random rng, out string? why)
    {
        why = null;
        List<ModCatalog.Mod> pool = FoulbornPool(items, uniques, type);
        if (pool.Count == 0) { why = "没有可用的秽生词缀"; return item; }
        var used = new HashSet<ushort>(item.Mods.Select(m => m.Hash));
        var families = new HashSet<int>();
        foreach (ItemMod m in item.Mods)
            if (items.Mods.ByHash(m.Hash) is { } km) foreach (int f in km.Families) families.Add(f);
        for (int tries = 0; tries < 64; tries++)
        {
            ModCatalog.Mod pick = pool[rng.Next(pool.Count)];
            if (used.Contains(pick.Hash)) continue;
            if (pick.Families.Any(families.Contains)) continue;
            return item with { Foulborn = true, Mods = [.. item.Mods, pick.Roll(ModSection.Explicit, rng)] };
        }
        why = "秽生词缀都与现有词缀冲突，未能添加";
        return item;
    }

    /// <summary>给普通装备随机附加 1 条退化（Vestigial）隐式词缀（Divergent*），并标记 Vestigial。</summary>
    static Item AddVestigialMod(ItemCatalog items, UniqueCatalog uniques, Item item, ItemCatalog.BaseType type, Random rng, out string? why)
    {
        why = null;
        List<ModCatalog.Mod> pool = VestigialPool(items, uniques, type);
        if (pool.Count == 0) { why = "没有可用的退化词缀"; return item; }
        var used = new HashSet<ushort>(item.Mods.Select(m => m.Hash));
        for (int tries = 0; tries < 64; tries++)
        {
            ModCatalog.Mod pick = pool[rng.Next(pool.Count)];
            if (used.Contains(pick.Hash)) continue;
            return item with { Vestigial = true, Mods = [.. item.Mods, pick.Roll(ModSection.Implicit, rng)] };
        }
        why = "退化词缀都与现有词缀重复，未能添加";
        return item;
    }

    /// <summary>Puts an item into the main inventory: either the crafter's spec, or a plain base/uniquе by name.
    /// <paramref name="itemLevel"/> is the item level to send (0: the highest, 100, for equipment — the page's
    /// "not chosen" default — else the character's level); <paramref name="gemLevel"/> and <paramref name="quality"/>
    /// are the gem's level (0: level 1, or the cap when <paramref name="max"/>) and the quality % of gems and flasks.
    /// <paramref name="affixes"/> is the page's 词缀数 selector (0: no affixes, the plain item it always was) and
    /// <paramref name="legendary"/> lets it borrow the affixes of legendary items (<see cref="Affixed"/>).</summary>
    async Task<byte[]> ItemGive(Player player, string spec, string baseQuery, int count, bool max,
        int itemLevel, int gemLevel, int quality, int affixes, bool legendary, bool vaal, int gemVariant = 0,
        string uniqueVariant = "", bool foulbornMods = false, bool vestigialMods = false,
        bool mutatedMods = false, bool influenceMods = false, bool infamousMods = false, bool veiledMods = false,
        bool enchantMods = false, bool doubleVaalMods = false)
    {
        ItemCatalog items = Game.ItemsFor(player);
        ItemRolls rolls = Game.RollsFor(player);
        PlayerInventories inventories = Game.ItemsOf(player);
        // 守卫占领地图的 TradeProxy 基底不是可用物品：改发 3.29 真实形态（16 阶 MapKey + 守卫隐式词缀）。
        GuardianMapProxy? guardianProxy = spec.Length == 0 ? FindGuardianProxyByBase(baseQuery.Trim()) : null;
        if (guardianProxy is not null) baseQuery = GuardianMapBaseId;
        var added = new List<InventoryItem>();
        var names = new List<string>();   // 随机物品实际掷出的装备名（回执用）
        string? failure = null;
        string? note = null;
        int Quality() => Math.Clamp(quality, 0, 100);
        int LevelOf(ItemCatalog.BaseType type) => itemLevel > 0 ? Math.Clamp(itemLevel, 1, 100)
            : Classify(items, type, unique: false).Cat == "装备" ? 100 : Math.Clamp(player.Pools.Level, 1, 100);
        await player.Frames.Run(async () =>
        {
            if (spec.Length > 0)
            {
                // The composed spec (the jewel tab's edited jewel) goes out <paramref name="count"/> times: each build
                // rolls its own rare name, so two copies are not the same id.
                for (int i = 0; i < Math.Clamp(count, 1, 60); i++)
                {
                    if (ItemCrafter.Build(items, Game.RollsFor(player), spec, player.Pools.Level, Random.Shared, out string? why) is not { } built
                        || items.ByHash(built.TypeHash) is not { } type)
                    {
                        failure = why ?? "不认识这个基底";
                        return;
                    }
                    if (inventories.FreeCell(PlayerInventories.MainInventory, type.Width, type.Height, Game.ShapeOf) is not { } cell)
                    {
                        failure = "背包没有空位";
                        return;
                    }
                    added.Add(inventories.Put(PlayerInventories.MainInventory,
                        new InventoryItem(inventories.NewItemId(), cell.X, cell.Y, built)));
                }
            }
            else
            {
                if (baseQuery.Length == 0) { failure = "要发哪件物品？"; return; }
                // 旧版未堆叠碎片基底换成现代可堆叠基底再发（否则客户端不能存入碎片仓库）
                if (items.Find(baseQuery) is { } legacyFragment && items.NormalizedFragment(legacyFragment) is { } modernFragment)
                    baseQuery = modernFragment.Id;
                if (Game.UniquesFor(player).Find(baseQuery) is { } unique)
                {
                    for (int i = 0; i < Math.Clamp(count, 1, 60); i++)
                    {
                        if (Game.UniquesFor(player).Create(unique, Random.Shared) is not { } made
                            || items.ByHash(made.TypeHash) is not { } ut
                            || inventories.FreeCell(PlayerInventories.MainInventory, ut.Width, ut.Height, Game.ShapeOf) is not { } cell) break;
                        Item give = max ? MaxRolled(player, made) : made;
                        // 秽生 / 退化 传奇变体：秽生替换一条词缀为 Foulborn 词缀并标记 Foulborn；
                        // 退化附加 1 条 Divergent 隐式并标记 Vestigial（与游戏内 Enshrouded / Genesis 的生成规则一致）。
                        if (uniqueVariant == "foulborn")
                        {
                            if (!EquipmentClasses.Contains(ut.Class)
                                || MutatedUniqueCatalog.Mutate(give, unique.Name, 1, items.Mods, Random.Shared) is not { } mutated)
                            { failure = "这个传奇没有秽生版本"; break; }
                            give = mutated with { Foulborn = true };
                        }
                        else if (uniqueVariant == "vestigial")
                        {
                            List<ModCatalog.Mod> vpool = EquipmentClasses.Contains(ut.Class) ? VestigialModsFor(items, unique.Name) : [];
                            if (vpool.Count == 0) { failure = "这个传奇没有退化版本"; break; }
                            give = give with
                            {
                                Vestigial = true,
                                Mods = [.. give.Mods, vpool[Random.Shared.Next(vpool.Count)].Roll(ModSection.Implicit, Random.Shared)],
                            };
                        }
                        // A worn-legendary send sets the item level too (the page's field); other uniques keep the
                        // definition's own level, as they always did.
                        if (Classify(items, ut, unique: true).Cat == "装备")
                            give = give with { ItemLevel = (byte)LevelOf(ut) };
                        if (quality > 0) give = give with { Quality = (byte)Quality() };
                        // 瓦尔选项：装备/传奇装备随机附加 1 条官方瓦尔（腐化）隐式并标记已腐化（不替换原有隐式）。
                        if (vaal)
                        {
                            if (!ut.CanBeCorrupted || rolls.RollCorruptedImplicit(ut, give.ItemLevel, Random.Shared) is not { } corrupted)
                            {
                                failure = $"这个基底在物品等级 {give.ItemLevel} 没有可用的瓦尔（腐化）词缀";
                                break;
                            }
                            var mods = give.Mods.ToList();
                            mods.Insert(mods.FindLastIndex(m => m.Section == ModSection.Implicit) + 1, corrupted);
                            give = give with { Corrupted = true, Mods = mods };
                        }
                        added.Add(inventories.Put(PlayerInventories.MainInventory,
                            new InventoryItem(inventories.NewItemId(), cell.X, cell.Y, give)));
                    }
                }
                else if (items.Find(baseQuery) is not { } type)
                {
                    failure = $"没有这个物品 {baseQuery}";
                }
                else if (IsGambleBase(type))
                {
                    // 「随机单手剑」这类隐藏基底：发送时按对应类别掷出一件真实装备，等级取 itemLevel。
                    // 与君锋镇浮士德的「随机物品」一致：只出普通（白装），不看稀有度选项
                    bool any = false;
                    for (int i = 0; i < Math.Clamp(count, 1, 60); i++)
                    {
                        if (GambleReward(items, type) is not { } reward) { failure = "这个随机物品没有对应的装备"; break; }
                        if (inventories.FreeCell(PlayerInventories.MainInventory, reward.Width, reward.Height, Game.ShapeOf) is not { } cell) break;
                        int lvl = LevelOf(reward);
                        var (sockets, links) = items.DefaultSockets(reward, Math.Clamp(player.Pools.Level, 1, 100));
                        Item made = ItemCatalog.Create(reward, sockets, links) with
                        {
                            ItemLevel = (byte)lvl,
                            Quality = (byte)Quality(),
                        };
                        added.Add(inventories.Put(PlayerInventories.MainInventory,
                            new InventoryItem(inventories.NewItemId(), cell.X, cell.Y, made)));
                        names.Add(GmBridgeI18n.Current?.Item(reward.Id, reward.Name) ?? reward.Name);
                        any = true;
                    }
                    if (any && note is null) note = "随机物品已按对应类别生成（普通）";
                }
                else if (type.Stackable)
                {
                    int amount = Math.Clamp(count, 1, type.MaxStack * 60);
                    var stacked = inventories.AddStacked(PlayerInventories.MainInventory,
                        ItemCatalog.Create(type) with { StackSize = (ushort)Math.Min(amount, ushort.MaxValue) }, Game.ShapeOf);
                    if (stacked.Any) added.AddRange(stacked.AddedItems);
                    else failure = "背包没有空位";
                }
                else if (items.Gem(type) is { } gem)
                {
                    // 改造技能石（变异宝石）：GemVariant 是普通宝石行 GemVariants 里的变体索引（0 = 本行普通宝石）
                    if (gemVariant != 0 && (gemVariant < 0 || gemVariant >= gem.Variants.Count || !gem.Variants[gemVariant].Creatable))
                    {
                        failure = "这个改造技能石不存在";
                        return;
                    }
                    // A gem is its level (the experience of that level) and its quality; the rarity field is meaningless.
                    // 腐化开关：开启后按官方腐化上限（等级上限 +1、品质 23，超过宝石上限记 Experience -1 并标 Corrupted）；
                    // 关闭时按原官方上限（普通 20 级 / 20%，特殊宝石按自身 MaxLevel）。
                    bool gemCorrupt = vaal;
                    int baseCap = Math.Max(1, gem.MaxLevel);
                    int cap = baseCap + (gemCorrupt ? 1 : 0);
                    int lvl = gemLevel > 0 ? Math.Clamp(gemLevel, 1, cap) : max ? cap : 1;
                    int qMax = gemCorrupt ? 23 : CurrencyEffects.MaximumQuality;
                    for (int i = 0; i < Math.Clamp(count, 1, 60); i++)
                    {
                        if (inventories.FreeCell(PlayerInventories.MainInventory, type.Width, type.Height, Game.ShapeOf) is not { } cell) break;
                        Item made = ItemCatalog.Create(type) with
                        {
                            GemVariant = gemVariant,
                            ItemLevel = (byte)LevelOf(type),
                            Quality = (byte)Math.Clamp(quality, 0, qMax),
                            GemExperience = gemCorrupt && lvl > baseCap ? -1 : gem.ExperienceFor(Math.Min(lvl, baseCap)),
                            Corrupted = gemCorrupt,
                        };
                        added.Add(inventories.Put(PlayerInventories.MainInventory,
                            new InventoryItem(inventories.NewItemId(), cell.X, cell.Y, made)));
                    }
                }
                else
                {
                    // 稀有度跟着词缀数走（页面不再单独选稀有度）：不选词缀发普通，1 条普通、2 条魔法、3 条以上稀有。
                    for (int i = 0; i < Math.Clamp(count, 1, 60); i++)
                    {
                        if (inventories.FreeCell(PlayerInventories.MainInventory, type.Width, type.Height, Game.ShapeOf) is not { } cell) break;
                        var (sockets, links) = items.DefaultSockets(type, Math.Clamp(player.Pools.Level, 1, 100));
                        Item made = ItemCatalog.Create(type, sockets, links) with
                        {
                            ItemLevel = (byte)LevelOf(type),
                            Quality = (byte)Quality(),
                        };
                        if (guardianProxy is not null && items.Mods.ById(guardianProxy.ModId) is { } guardianMod)
                            made = made with { Mods = [.. made.Mods, guardianMod.Roll(ModSection.Implicit, Random.Shared)] };
                        // 物品发送·装备（普通）的功能词缀：传奇 / 秽生·退化 / 势力 / 恶名 / 隐匿 / 附魔 / 双瓦
                        var fnFlags = new FunctionAffixFlags(legendary, mutatedMods, foulbornMods, vestigialMods,
                            influenceMods, infamousMods, veiledMods, enchantMods, doubleVaalMods);
                        if (EquipmentClasses.Contains(type.Class) && fnFlags.Any)
                        {
                            made = AffixedFunctions(items, rolls, Game.UniquesFor(player), made, type, affixes, fnFlags,
                                Random.Shared, out string? whyFn);
                            if (whyFn is not null && note is null) note = whyFn;
                        }
                        else if (affixes > 0)
                        {
                            made = Affixed(items, rolls, Game.UniquesFor(player), made, type,
                                affixes, legendary, Random.Shared, out string? why);
                            if (why is not null && note is null) note = why;
                        }
                        if (max) made = MaxRolled(player, made);
                        // 瓦尔选项：装备随机附加 1 条官方瓦尔（腐化）隐式并标记已腐化（不替换原有隐式）。
                        if (vaal)
                        {
                            if (!type.CanBeCorrupted || rolls.RollCorruptedImplicit(type, made.ItemLevel, Random.Shared) is not { } corrupted)
                            {
                                failure = $"这个基底在物品等级 {made.ItemLevel} 没有可用的瓦尔（腐化）词缀";
                                break;
                            }
                            var mods = made.Mods.ToList();
                            mods.Insert(mods.FindLastIndex(m => m.Section == ModSection.Implicit) + 1, corrupted);
                            made = made with { Corrupted = true, Mods = mods };
                        }
                        added.Add(inventories.Put(PlayerInventories.MainInventory,
                            new InventoryItem(inventories.NewItemId(), cell.X, cell.Y, made)));
                    }
                }
            }
            if (added.Count > 0)
                await Program.PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                    inventories.NextRevision(PlayerInventories.MainInventory), [], added), $"0x00bf inventory 1: gm-bridge 发物品 × {added.Count}");
        });
        if (added.Count == 0) return Error(failure ?? "背包没有空位");
        if (guardianProxy is not null && note is null)
            note = "已按 16 阶地图 + 守卫词缀发送（可放进地图装置开启守卫地图）";
        return Serialize(new { ok = true, added = added.Count, warning = failure ?? note, names = names.Count > 0 ? names : null });
    }

    /// <summary>
    /// The page's 词缀数 selector applied to a plain base. The rarity follows the count the way the game's own items
    /// do: 1 affix is a normal item, 2 a magic one (one prefix and one suffix), 3 or more a rare one. Equipment with
    /// 3-6 affixes keeps at most three prefixes and three suffixes, spread over the two sides at random; 7 and more has
    /// no per-side limit. A map with 8 affixes is the corrupted rare map a Vaal Orb leaves behind (four prefixes and
    /// four suffixes). <paramref name="legendary"/> lets the affixes come from legendary items of the same item class
    /// (<see cref="LegendaryAffixes"/>); <paramref name="note"/> carries what the page should be told.
    /// </summary>
    public static Item Affixed(ItemCatalog items, ItemRolls rolls, UniqueCatalog uniques, Item item,
        ItemCatalog.BaseType type, int wanted, bool legendary, Random rng, out string? note)
    {
        note = null;
        // 0 条：一件纯白板，什么都不掷
        if (wanted <= 0) return item;
        bool map = CurrencyEffects.IsMap(item, type);
        int count = Math.Clamp(wanted, 1, map ? 8 : 20);
        // 每侧上限：装备 3-6 条是 3 前 3 后（随机落在两边），2 条是 1 前 1 后，7 条以上不限；地图 8 条是腐化的 4 前 4 后
        int each = map ? count == 8 ? 4 : count >= 3 ? 3 : 1
                       : count >= 7 ? count
                       : count == 2 ? 1 : 3;
        // 稀有度跟着条数走：装备 1 条普通、2 条魔法、3 条以上稀有；地图 1-2 条魔法（地图本来没有带词缀的白装）、3 条以上稀有
        ItemRarity rarity = map ? count <= 2 ? ItemRarity.Magic : ItemRarity.Rare
                                : count == 1 ? ItemRarity.Normal : count == 2 ? ItemRarity.Magic : ItemRarity.Rare;
        // Roll 只给魔法/稀有掷词缀：装备 1 条先按稀有掷一条，掷完再把稀有度压回普通（也不留稀有名字）
        Item rolled = rolls.Roll(item, rarity == ItemRarity.Normal ? ItemRarity.Rare : rarity, rng, (count, each));
        int explicitCount = rolled.Mods.Count(m => m.Section == ModSection.Explicit);
        if (explicitCount == 0) note = "这个基底没有可掷的词缀";
        else
        {
            if (explicitCount < count) note = $"这个基底最多只能掷到 {explicitCount} 条词缀";
            if (legendary && !map)
            {
                rolled = LegendaryAffixes(items, uniques, rolled, type, rng, out string? why);
                if (why is not null) note ??= why;
            }
        }
        if (rarity == ItemRarity.Normal) rolled = rolled with { Rarity = ItemRarity.Normal, NameWords = [] };
        if (map && count == 8) rolled = rolled with { Corrupted = true, Identified = true };
        return rolled;
    }

    /// <summary>
    /// Swaps about half of an item's explicit affixes for legendary ones: the Mods rows of every unique sharing its
    /// item class (a body armour may roll the affix of any legendary body armour). The affix count and the sides stay
    /// as rolled, a mod already on the item — or one of its families — is never added twice, and a prefix or suffix on
    /// the item gets a legendary mod of the same side when the pool has one (a unique's own mod, GenerationType 3,
    /// fits either side). <paramref name="why"/> says so when the class borrows nothing.
    /// </summary>
    public static Item LegendaryAffixes(ItemCatalog items, UniqueCatalog uniques, Item item,
        ItemCatalog.BaseType type, Random rng, out string? why)
    {
        why = null;
        var pool = LegendaryPool(items, uniques, type);
        if (pool.Count == 0)
        {
            why = $"「{type.Class}」没有传奇词缀可借，已按普通词缀发";
            return item;
        }
        var mods = item.Mods.ToList();
        var used = new HashSet<ushort>(mods.Select(m => m.Hash));
        var families = new HashSet<int>();
        foreach (ItemMod m in mods)
            if (items.Mods.ByHash(m.Hash) is { } known)
                foreach (int f in known.Families) families.Add(f);
        int swapped = 0;
        for (int i = 0; i < mods.Count; i++)
        {
            if (mods[i].Section != ModSection.Explicit || rng.Next(2) == 0) continue;
            int side = items.Mods.ByHash(mods[i].Hash)?.GenerationType ?? 0;
            ModCatalog.Mod? pick = null;
            for (int tries = 0; tries < 32 && pick is null; tries++)
            {
                ModCatalog.Mod candidate = pool[rng.Next(pool.Count)];
                if (used.Contains(candidate.Hash)) continue;
                if (side is 1 or 2 && candidate.GenerationType is 1 or 2 && candidate.GenerationType != side) continue;
                bool clash = false;
                foreach (int f in candidate.Families)
                    if (families.Contains(f)) { clash = true; break; }
                if (clash) continue;
                pick = candidate;
            }
            if (pick is null) continue;
            mods[i] = pick.Roll(ModSection.Explicit, rng);
            used.Add(pick.Hash);
            foreach (int f in pick.Families) families.Add(f);
            swapped++;
        }
        if (swapped == 0)
        {
            why = "传奇词缀都被同类冲突挡下了，已按普通词缀发";
            return item;
        }
        return item with { Mods = mods };
    }

    /// <summary>物品发送·装备（普通）的「功能词缀」开关：传奇 / 秽生·退化 / 势力 / 恶名 / 隐匿 / 附魔 / 双瓦。</summary>
    readonly record struct FunctionAffixFlags(bool Legendary, bool Mutated, bool LegacyFoulborn, bool LegacyVestigial,
        bool Influence, bool Infamous, bool Veiled, bool Enchant = false, bool DoubleVaal = false)
    {
        public bool Any => Legendary || Mutated || LegacyFoulborn || LegacyVestigial || Influence || Infamous || Veiled
            || Enchant || DoubleVaal;
    }

    static readonly ItemInfluence[] FunctionInfluences =
    [
        ItemInfluence.Shaper, ItemInfluence.Elder, ItemInfluence.Crusader,
        ItemInfluence.Redeemer, ItemInfluence.Hunter, ItemInfluence.Warlord,
    ];

    /// <summary>同类传奇的词缀池（去重）：Mods.dat 里该 item class 全部传奇定义自带的词缀。</summary>
    static List<ModCatalog.Mod> LegendaryPool(ItemCatalog items, UniqueCatalog uniques, ItemCatalog.BaseType type)
    {
        var pool = new List<ModCatalog.Mod>();
        var seen = new HashSet<ushort>();
        foreach (UniqueCatalog.Definition definition in uniques.All)
        {
            if (items.Find(definition.BaseTypeId) is not { } other || other.Class != type.Class) continue;
            foreach (string id in definition.Mods)
                if (items.Mods.ById(id) is { } mod && seen.Add(mod.Hash)) pool.Add(mod);
        }
        return pool;
    }

    /// <summary>恶名词缀池：Mods.dat Domain 41（MercenaryMod*），按基底的部位标签权重筛；忽略物品等级（与 Cyaxan's Ducat 一致）。</summary>
    static List<(ModCatalog.Mod Mod, int Weight)> InfamousPool(ModCatalog mods, ItemCatalog.BaseType type)
    {
        var pool = new List<(ModCatalog.Mod Mod, int Weight)>();
        foreach (ModCatalog.Mod m in mods.All)
            if (m.Domain == 41 && m.GenerationType is 1 or 2)
            {
                int weight = m.WeightFor(type.Tags);
                if (weight > 0) pool.Add((m, weight));
            }
        return pool;
    }

    /// <summary>隐匿词缀池：Mods.dat Domain 28（JunMasterVeiled*），按基底标签权重与物品等级筛（只取该基底真能出的）。</summary>
    static List<(ModCatalog.Mod Mod, int Weight)> VeiledPool(ModCatalog mods, ItemCatalog.BaseType type, int itemLevel)
    {
        var pool = new List<(ModCatalog.Mod Mod, int Weight)>();
        foreach (ModCatalog.Mod m in mods.All)
            if (m.Domain == 28 && m.GenerationType is 1 or 2 && m.Level <= itemLevel && itemLevel <= m.MaxLevel)
            {
                int weight = m.WeightFor(type.Tags);
                if (weight > 0) pool.Add((m, weight));
            }
        return pool;
    }

    /// <summary>附魔词缀池：Mods.dat GenerationType 10/21/22（ModSection.Enchant），按基底标签权重与物品等级筛。</summary>
    static List<(ModCatalog.Mod Mod, int Weight)> EnchantPool(ItemCatalog items, ItemCatalog.BaseType type, int itemLevel)
    {
        var pool = new List<(ModCatalog.Mod Mod, int Weight)>();
        foreach (ModCatalog.Mod m in items.Mods.All)
            if (m.Domain == 1 && m.GenerationType is 10 or 21 or 22 && m.Level <= itemLevel && itemLevel <= m.MaxLevel)
            {
                int weight = m.WeightFor(type.Tags);
                if (weight > 0) pool.Add((m, weight));
            }
        return pool;
    }

    /// <summary>双瓦（两次腐化）：从装备腐化隐式池随机取两条不同词缀族的 GenerationType 5 隐式。</summary>
    static List<ItemMod> RollTwoCorruptedImplicits(ItemRolls rolls, ItemCatalog.BaseType type, int itemLevel, Random rng)
    {
        var pool = rolls.CorruptedImplicitPool(type, itemLevel, null).ToList();
        var chosen = new List<ItemMod>();
        var hashes = new HashSet<ushort>();
        var families = new HashSet<int>();
        while (chosen.Count < 2 && pool.Count > 0)
        {
            var cands = new List<(ModCatalog.Mod Mod, int Weight)>();
            foreach (var (mod, weight) in pool)
            {
                if (hashes.Contains(mod.Hash) || mod.Families.Any(families.Contains)) continue;
                cands.Add((mod, weight));
            }
            if (cands.Count == 0) break;
            long total = 0;
            foreach (var c in cands) total += Math.Max(1, c.Weight);
            long pick = rng.NextInt64(total);
            ModCatalog.Mod picked = cands[^1].Mod;
            foreach (var c in cands)
            {
                int w = Math.Max(1, c.Weight);
                if (pick < w) { picked = c.Mod; break; }
                pick -= w;
            }
            chosen.Add(picked.Roll(ModSection.Implicit, rng));
            hashes.Add(picked.Hash);
            foreach (int f in picked.Families) families.Add(f);
        }
        return chosen;
    }

    /// <summary>
    /// 物品发送·装备（普通）的「功能词缀」：词缀数决定总条数（0 条时仍按勾选各加一条功能词缀）。
    /// 各功能贡献自己的词缀：秽生/退化 1 条（随机其一，写入 Foulborn/Vestigial 标记）、势力 1-2 条（随机 1 或 2 种
    /// 势力词缀并把装备标成对应势力形态）、恶名 1 条、隐匿 1 条；传奇（未勾传奇时用普通词缀）补足剩余条数。
    /// 五个功能全选且词缀数为 6 时，6 条词缀全部从这些功能里随机赋予，不再追加普通词缀。
    /// 前缀/后缀遵守 3 条上限（2 条时 1 前 1 后，7 条以上不限）。
    /// </summary>
    static Item AffixedFunctions(ItemCatalog items, ItemRolls rolls, UniqueCatalog uniques, Item item,
        ItemCatalog.BaseType type, int wanted, FunctionAffixFlags flags, Random rng, out string? note)
    {
        note = null;
        int count = Math.Clamp(wanted, 0, 20);
        bool zeroMode = count == 0;
        int lvl = item.ItemLevel;
        int maxEach = count >= 7 ? count : count == 2 ? 1 : 3;

        var added = new List<ItemMod>();
        var used = new HashSet<ushort>(item.Mods.Select(m => m.Hash));
        var families = new HashSet<int>();
        foreach (ItemMod m in item.Mods)
            if (items.Mods.ByHash(m.Hash) is { } known)
                foreach (int f in known.Families) families.Add(f);
        int prefixes = 0, suffixes = 0;
        foreach (ItemMod m in item.Mods)
        {
            int g = items.Mods.ByHash(m.Hash)?.GenerationType ?? 0;
            if (g == 1) prefixes++;
            else if (g == 2) suffixes++;
        }

        int Remaining() => Math.Max(0, count - added.Count);
        bool CanAdd(int gen) => gen switch { 1 => prefixes < maxEach, 2 => suffixes < maxEach, _ => true };
        int PreferSide()
        {
            bool pOpen = prefixes < maxEach, sOpen = suffixes < maxEach;
            if (!pOpen && !sOpen) return 0;
            if (!pOpen) return 2;
            if (!sOpen) return 1;
            if (prefixes < suffixes) return 1;
            if (suffixes < prefixes) return 2;
            return rng.Next(2) == 0 ? 1 : 2;
        }
        ModCatalog.Mod? TryPick(IReadOnlyList<(ModCatalog.Mod Mod, int Weight)> pool, int wantSide)
        {
            for (int pass = 0; pass < 3; pass++)
            {
                var cands = new List<(ModCatalog.Mod Mod, int Weight)>();
                foreach (var (mod, weight) in pool)
                {
                    if (used.Contains(mod.Hash) || mod.Families.Any(families.Contains)) continue;
                    int gen = mod.GenerationType;
                    if (!CanAdd(gen)) continue;
                    bool neutral = gen != 1 && gen != 2;
                    if (pass == 0)
                    {
                        if (wantSide == 1 && gen != 1) continue;
                        if (wantSide == 2 && gen != 2) continue;
                    }
                    else if (pass == 1)
                    {
                        if (wantSide == 0 || !neutral) continue;
                    }
                    cands.Add((mod, weight));
                }
                if (cands.Count == 0) continue;
                long total = 0;
                foreach (var c in cands) total += Math.Max(1, c.Weight);
                long roll = rng.NextInt64(total);
                foreach (var c in cands)
                {
                    int w = Math.Max(1, c.Weight);
                    if (roll < w) return c.Mod;
                    roll -= w;
                }
                return cands[^1].Mod;
            }
            return null;
        }
        bool Place(ModCatalog.Mod? mod, ModSection section)
        {
            if (mod is null) return false;
            added.Add(mod.Roll(section, rng));
            used.Add(mod.Hash);
            foreach (int f in mod.Families) families.Add(f);
            if (mod.GenerationType == 1) prefixes++;
            else if (mod.GenerationType == 2) suffixes++;
            return true;
        }

        ItemInfluence gainedInfluence = ItemInfluence.None;
        bool foulbornUsed = false, vestigialUsed = false;
        List<(ModCatalog.Mod Mod, int Weight)> foulbornPool = [.. FoulbornPool(items, uniques, type).Select(m => (m, 1))];
        List<(ModCatalog.Mod Mod, int Weight)> vestigialPool = [.. VestigialPool(items, uniques, type).Select(m => (m, 1))];
        bool PlaceMutated()
        {
            bool foulbornFirst = rng.Next(2) == 0;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool wantFoulborn = attempt == 0 ? foulbornFirst : !foulbornFirst;
                if (wantFoulborn)
                {
                    if (Place(TryPick(foulbornPool, PreferSide()), ModSection.Explicit)) { foulbornUsed = true; return true; }
                }
                else if (Place(TryPick(vestigialPool, PreferSide()), ModSection.Implicit)) { vestigialUsed = true; return true; }
            }
            return false;
        }

        // 1) 秽生/退化：随机 1 种（旧接口的单选开关仍各加 1 条）
        if (flags.Mutated && (zeroMode || Remaining() > 0))
        {
            if (!PlaceMutated() && note is null) note = "没有可用的秽生/退化词缀";
        }
        if (flags.LegacyFoulborn && (zeroMode || Remaining() > 0))
        {
            if (Place(TryPick(foulbornPool, PreferSide()), ModSection.Explicit)) foulbornUsed = true;
            else if (note is null) note = "没有可用的秽生词缀";
        }
        if (flags.LegacyVestigial && (zeroMode || Remaining() > 0))
        {
            if (Place(TryPick(vestigialPool, PreferSide()), ModSection.Implicit)) vestigialUsed = true;
            else if (note is null) note = "没有可用的退化词缀";
        }

        // 2) 势力：随机 1 或 2 种势力词缀，并把装备标成对应势力形态
        if (flags.Influence && (zeroMode || Remaining() > 0))
        {
            int want = rng.Next(1, 3);
            if (!zeroMode) want = Math.Min(want, Remaining());
            var normalHashes = new HashSet<ushort>(rolls.Pool(type, lvl).Select(p => p.Mod.Hash));
            var forces = FunctionInfluences.OrderBy(_ => rng.Next()).ToArray();
            int got = 0;
            foreach (ItemInfluence force in forces)
            {
                if (got >= want) break;
                var pool = new List<(ModCatalog.Mod Mod, int Weight)>();
                foreach (var p in rolls.Pool(type, lvl, force))
                    if (p.Weight > 0 && !normalHashes.Contains(p.Mod.Hash)) pool.Add((p.Mod, p.Weight));
                if (pool.Count == 0) continue;
                if (Place(TryPick(pool, PreferSide()), ModSection.Explicit)) { gainedInfluence |= force; got++; }
            }
            if (got == 0 && note is null) note = $"这个基底在物品等级 {lvl} 没有可用的势力词缀";
            else if (got < want && note is null) note = $"这个基底在物品等级 {lvl} 只有 {got} 种势力词缀可用";
        }

        // 3) 恶名：随机 1 条
        if (flags.Infamous && (zeroMode || Remaining() > 0))
        {
            if (!Place(TryPick(InfamousPool(items.Mods, type), PreferSide()), ModSection.Explicit) && note is null)
                note = "这个基底没有可用的恶名词缀";
        }

        // 4) 隐匿：随机 1 条
        if (flags.Veiled && (zeroMode || Remaining() > 0))
        {
            if (!Place(TryPick(VeiledPool(items.Mods, type, lvl), PreferSide()), ModSection.Explicit) && note is null)
                note = $"这个基底在物品等级 {lvl} 没有可用的隐匿词缀";
        }

        // 5) 附魔（不占词缀数）：随机 1 条 ModSection.Enchant 词缀；双瓦（不占词缀数）：随机 2 条腐化隐式并标记已腐化
        var extras = new List<ItemMod>();
        if (flags.Enchant)
        {
            var ep = EnchantPool(items, type, lvl);
            if (ep.Count > 0)
            {
                long total = 0;
                foreach (var c in ep) total += Math.Max(1, c.Weight);
                long pick = rng.NextInt64(total);
                ModCatalog.Mod ench = ep[^1].Mod;
                foreach (var c in ep)
                {
                    int w = Math.Max(1, c.Weight);
                    if (pick < w) { ench = c.Mod; break; }
                    pick -= w;
                }
                extras.Add(ench.Roll(ModSection.Enchant, rng));
            }
            else if (note is null) note = $"这个基底在物品等级 {lvl} 没有可用的附魔词缀";
        }
        if (flags.DoubleVaal)
        {
            var vaals = RollTwoCorruptedImplicits(rolls, type, lvl, rng);
            extras.AddRange(vaals);
            if (vaals.Count == 0 && note is null) note = $"这个基底在物品等级 {lvl} 没有可用的双瓦（腐化隐式）词缀";
            else if (vaals.Count < 2 && note is null) note = $"这个基底在物品等级 {lvl} 只能掷到 {vaals.Count} 条双瓦词缀";
        }

        // 6) 补足剩余条数：传奇勾选时用同类传奇词缀（池空则退回普通词缀），否则用普通词缀
        if (!zeroMode)
        {
            List<(ModCatalog.Mod Mod, int Weight)> legendary = flags.Legendary
                ? [.. LegendaryPool(items, uniques, type).Select(m => (m, 1))] : [];
            while (Remaining() > 0)
            {
                int side = PreferSide();
                ModCatalog.Mod? pick = null;
                if (flags.Legendary)
                {
                    pick = TryPick(legendary, side);
                    if (pick is null && legendary.Count == 0 && note is null)
                        note = $"「{type.Class}」没有传奇词缀可借，已按普通词缀补足";
                }
                pick ??= TryPick(rolls.Pool(type, lvl), side);
                if (!Place(pick, ModSection.Explicit)) break;
            }
            if (Remaining() > 0 && note is null) note = $"这个基底最多只能掷到 {added.Count} 条词缀";
        }

        // 词缀顺序：腐化隐式排在已有隐式之后，附魔排在隐式/附魔之后，显式词缀随后
        var merged = new List<ItemMod>(item.Mods);
        var vaalExtras = extras.Where(m => m.Section == ModSection.Implicit).ToList();
        var enchantExtras = extras.Where(m => m.Section == ModSection.Enchant).ToList();
        if (vaalExtras.Count > 0)
        {
            int at = merged.FindLastIndex(m => m.Section == ModSection.Implicit);
            merged.InsertRange(at + 1, vaalExtras);
        }
        if (enchantExtras.Count > 0)
        {
            int at = merged.FindLastIndex(m => m.Section is ModSection.Enchant or ModSection.Implicit);
            merged.InsertRange(at + 1, enchantExtras);
        }
        merged.AddRange(added);
        Item result = item with
        {
            Mods = merged,
            Influences = item.Influences | gainedInfluence,
            Corrupted = item.Corrupted || vaalExtras.Count > 0,
        };
        if (foulbornUsed) result = result with { Foulborn = true };
        if (vestigialUsed) result = result with { Vestigial = true };
        if (zeroMode) return result;
        ItemRarity rarity = count == 1 ? ItemRarity.Normal : count == 2 ? ItemRarity.Magic : ItemRarity.Rare;
        return result with { Rarity = rarity, NameWords = rarity == ItemRarity.Rare ? rolls.RareName(type, rng) : [] };
    }

    /// <summary>
    /// Sends a jewel the jewel tab composed. Unlike <see cref="ItemGive"/>'s spec branch this does not go through
    /// <see cref="ItemCrafter.Build"/>: legendary jewelry bases are often unmodifiable and the crafter refuses those,
    /// so the base is created directly and the mods are taken as given (same rule: any mod, any value). For a
    /// legendary the name and artwork come from its own definition (<see cref="UniqueCatalog.Create"/>); only the
    /// mods, level and quality are the page's.
    /// </summary>
    /// <param name="variant">The timeless jewel's 基石 (conqueror) indexes, comma separated; empty sends the default
    /// one. Each selected 基石 gets <paramref name="count"/> copies.</param>
    /// <param name="seed">The timeless jewel's seed as the game shows it (优雅的狂妄 ×20, others ×1); 0 rolls a random
    /// one. It picks which alternate-tree passives the jewel rewrites, while <paramref name="variant"/> picks the 基石.</param>
    async Task<byte[]> JewelSend(Player player, string spec, string uniqueName, int count, string variant, int seed)
    {
        ItemCatalog items = Game.ItemsFor(player);
        PlayerInventories inventories = Game.ItemsOf(player);
        UniqueCatalog uniques = Game.UniquesFor(player);
        UniqueCatalog.Definition? definition = uniqueName.Length > 0 ? uniques.Find(uniqueName) : null;
        if (uniqueName.Length > 0 && definition is null) return Error($"没有这个传奇珠宝 {uniqueName}");
        JsonNode? parsed;
        try { parsed = JsonNode.Parse(spec); }
        catch (JsonException) { parsed = null; }
        if (parsed is not JsonObject json) return Error("物品数据不是 JSON 对象");
        string baseId = (string?)json["base"] ?? definition?.BaseTypeId ?? "";
        if (baseId.Length == 0 || items.Find(baseId) is not { } type) return Error($"没有这个基底 {baseId}");
        var rarity = ItemRarity.Normal;
        if ((string?)json["rarity"] is { } r && (!Enum.TryParse(r, true, out rarity) || !Enum.IsDefined(rarity)))
            return Error($"no rarity {r}");
        if (definition is not null) rarity = ItemRarity.Unique;
        byte itemLevel = (byte)Math.Clamp((int?)json["itemLevel"] ?? 86, 1, 100);
        byte quality = (byte)Math.Clamp((int?)json["quality"] ?? 0, 0, 100);
        // 页面的「随机词缀」：忽略手填的稀有度与词缀，按官方规则随机稀有度（普通/魔法/稀有）和词缀；传奇仍按自身定义。
        bool randomAffix = definition is null && ((bool?)json["randomAffix"] ?? false);
        // 星团基底区的「瓦尔」：随机附加 1 条官方瓦尔隐式词缀并标记已腐化（仅非传奇基底）。
        bool vaal = definition is null && ((bool?)json["vaal"] ?? false
            || json["cluster"] is JsonObject vaalSpec && ((bool?)vaalSpec["vaal"] ?? false));

        TimelessJewelCatalog.Entry? legion = definition is not null && definition.BaseTypeId == TimelessJewelCatalog.BaseId
            ? TimelessJewelCatalog.Find(definition.Name) : null;
        var mods = new List<ItemMod>();
        foreach (JsonNode? entry in (JsonArray?)json["mods"] ?? [])
        {
            if (entry is not JsonObject m || (string?)m["id"] is not { } id) continue;
            if (legion is not null && id == legion.ModId) continue;   // 基石词缀由服务端按所选基石生成
            if (items.Mods.ById(id) is not { } mod) return Error($"No mod \"{id}\" in Mods.dat");
            ModSection section = mod.DefaultSection;
            if ((string?)m["section"] is { } s && !Enum.TryParse(s, true, out section)) return Error($"no mod list {s}");
            var values = new List<int>();
            foreach (JsonNode? v in (JsonArray?)m["values"] ?? []) values.Add((int?)v ?? 0);
            mods.Add(mod.With(section, values, Random.Shared));
        }

        // 守望之眼：光环词缀按专属规则生成——默认随机 2 条；勾「腐化」后随机 3 条并标记已腐化；
        // 打开「手动指定光环词缀」后使用页面所选的 0–2（腐化 0–3）条并保留玩家填的数值。
        bool watcher = definition is not null && definition.Name == "Watcher's Eye";
        bool watcherCorrupted = watcher && ((bool?)json["corrupted"] ?? false);
        bool watcherManual = false;
        var watcherAuraMods = new List<ItemMod>();
        if (watcher)
        {
            var fixedMods = new List<ItemMod>();
            foreach (ItemMod m in mods)
            {
                string? mid = items.Mods.ByHash(m.Hash)?.Id;
                if (mid is not null && WatcherAuraFor(mid) is not null) watcherAuraMods.Add(m);
                else fixedMods.Add(m);
            }
            watcherManual = (bool?)json["watcherManual"] ?? watcherAuraMods.Count > 0;
            if (!watcherManual) watcherAuraMods.Clear();   // 随机模式忽略页面残留的光环行
            int auraCap = watcherCorrupted ? 3 : 2;
            if (watcherAuraMods.Count > auraCap)
                return Error($"{(watcherCorrupted ? "腐化" : "未腐化")}的守望之眼最多可选择 {auraCap} 条光环词缀");
            mods = fixedMods;
        }

        // 永恒珠宝：按所选基石各生成一份（客户端从交替天赋树 mod 的五/六个值读树版本、种子、基石与半径）。
        // 种子是游戏里显示的那一位：给定时先按该珠宝的显示范围与倍率校验，再交给 Create。
        var wanted = new List<int>();
        if (legion is not null)
        {
            if (seed > 0)
            {
                if (seed < legion.DisplayedMinSeed || seed > legion.DisplayedMaxSeed)
                    return Error($"种子超出范围 {legion.DisplayedMinSeed}–{legion.DisplayedMaxSeed}");
                if (legion.DisplayMultiplier > 1 && seed % legion.DisplayMultiplier != 0)
                    return Error($"这件珠宝的种子要能被 {legion.DisplayMultiplier} 整除");
            }
            foreach (string part in variant.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (int.TryParse(part, out int idx) && legion.Conquerors.Any(c => c.Index == idx)) wanted.Add(idx);
            if (wanted.Count == 0) wanted.Add(legion.Conquerors.Length > 0 ? legion.Conquerors[0].Index : 0);
        }

        // 星团珠宝的基底附魔（主题、天赋数、孔数）：页面按尺寸选；缺省时随机一个主题、范围内随机天赋数、按默认孔数
        List<ItemMod> clusterEnchants = [];
        if (type.Cluster is { } clusterBase)
        {
            ClusterJewels.Theme? theme = null;
            bool themeGiven = false;
            int? passives = null, sockets = null;
            if (json["cluster"] is JsonObject clusterSpec)
            {
                string word = ((string?)clusterSpec["theme"] ?? "").Trim();
                if (word.Equals("none", StringComparison.OrdinalIgnoreCase)) themeGiven = true;
                else if (word.Length > 0)
                {
                    theme = ClusterJewels.FindTheme(clusterBase, word)
                        ?? ClusterJewels.FindTheme(clusterBase, word.Replace('_', ' '))
                        ?? ClusterJewels.FindTheme(clusterBase, "affliction_" + word);
                    if (theme is null) return Error($"没有这个星团基底主题 {word}");
                    themeGiven = true;
                }
                passives = (int?)clusterSpec["passives"];
                sockets = (int?)clusterSpec["sockets"];
            }
            if (!themeGiven)
            {
                var offered = clusterBase.Offered.ToList();
                theme = offered.Count > 0 ? offered[Random.Shared.Next(offered.Count)] : null;
            }
            int passiveCount = passives is > 0 ? passives.Value : Random.Shared.Next(clusterBase.MinNodes, clusterBase.MaxNodes + 1);
            int socketCount = sockets is >= 0 ? Math.Min(sockets.Value, clusterBase.DefaultSockets) : clusterBase.DefaultSockets;
            clusterEnchants = [.. clusterBase.Enchants(theme, passiveCount, socketCount)];
        }

        ItemRolls rolls = Game.RollsFor(player);
        // 珠宝瓦尔隐式池的域与 VaalCorruption.CorruptJewel 一致：普通与星团珠宝（Domain 10，即使星团基底自身 ModDomain 为 21），
        // 深渊珠宝 Domain 13。
        int vaalDomain = type.Class == "AbyssJewel" ? 13 : 10;
        if (vaal && (!type.CanBeCorrupted || rolls.CorruptedImplicitPool(type, itemLevel, vaalDomain).Count == 0))
            return Error($"这个基底在物品等级 {itemLevel} 没有可用的瓦尔隐式词缀");

        var added = new List<InventoryItem>();
        string? failure = null;
        await player.Frames.Run(async () =>
        {
            if (legion is not null)
            {
                foreach (int index in wanted.Distinct())
                {
                    for (int i = 0; i < Math.Clamp(count, 1, 60); i++)
                    {
                        if (TimelessJewelCatalog.Create(items, legion.Name, displayedSeed: seed > 0 ? seed : null,
                                conquerorIndex: index, random: Random.Shared) is not { } seeded)
                        {
                            failure = "做不出这件永恒珠宝";
                            break;
                        }
                        Item give = seeded with
                        {
                            Mods = [.. seeded.Mods, .. mods], ItemLevel = itemLevel, Quality = quality,
                        };
                        if (inventories.FreeCell(PlayerInventories.MainInventory, type.Width, type.Height, Game.ShapeOf) is not { } cell)
                        {
                            failure = "背包没有空位";
                            break;
                        }
                        added.Add(inventories.Put(PlayerInventories.MainInventory,
                            new InventoryItem(inventories.NewItemId(), cell.X, cell.Y, give)));
                    }
                }
            }
            else
            {
                for (int i = 0; i < Math.Clamp(count, 1, 60); i++)
                {
                    Item give;
                    if (definition is not null)
                    {
                        Item template = ItemCatalog.Create(type) with
                        {
                            ItemLevel = itemLevel,
                            Quality = quality,
                            Rarity = ItemRarity.Unique,
                            Identified = true,
                            Mods = [.. clusterEnchants, .. mods],
                        };
                        give = template;
                        if (uniques.Create(definition, Random.Shared) is { } made)
                        {
                            List<ItemMod> finalMods;
                            if (watcher)
                            {
                                // 基底固定固有（3 条：最大能量护盾/生命/魔力）优先用页面 spec；页面没给则用刚生成的。
                                List<ItemMod> baseFixed = mods.Count > 0
                                    ? mods
                                    : [.. made.Mods.Where(m => items.Mods.ByHash(m.Hash)?.Id is not { } mid || WatcherAuraFor(mid) is null)];
                                List<ItemMod> auraMods = watcherManual
                                    ? watcherAuraMods
                                    : RollWatcherAuraMods(uniques, definition, watcherCorrupted ? 3 : 2, Random.Shared);
                                finalMods = [.. baseFixed, .. auraMods];
                            }
                            else
                            {
                                // 页面上没有词缀时保留服务端刚生成的那份（崇高愿景/命运的拘束/剥夺之念的词缀不是写死行，
                                // 用空 spec 覆盖会得到一件白板传奇）。
                                finalMods = mods.Count > 0 ? mods : [.. made.Mods];
                            }
                            give = made with
                            {
                                Mods = finalMods,
                                ItemLevel = itemLevel, Quality = quality,
                                Rarity = ItemRarity.Unique, Identified = true,
                                Corrupted = watcher ? watcherCorrupted : made.Corrupted,
                            };
                            if (watcher)
                                mod?.Log($"守望之眼发送：{(watcherManual ? "手动" : "随机")}{(watcherCorrupted ? "·腐化" : "·未腐化")} · "
                                    + string.Join(" | ", give.Mods.Select(m => (items.Mods.ByHash(m.Hash)?.Id ?? "?") + "(" + string.Join(",", m.Values) + ")"))
                                    + $" · Corrupted={give.Corrupted}");
                        }
                    }
                    else
                    {
                        // 先把基底附魔挂上（星团：主题/天赋数/孔数），后面随机词缀的池子才会按主题标签取词缀；
                        // 非星团基底保留 ItemCatalog.Create 自带的隐式（当前珠宝基底没有）。
                        Item seed = ItemCatalog.Create(type);
                        List<ItemMod> baseMods = type.Cluster is not null
                            ? clusterEnchants
                            : [.. seed.Mods.Where(m => m.Section != ModSection.Explicit)];
                        seed = seed with
                        {
                            ItemLevel = itemLevel,
                            Quality = quality,
                            Rarity = ItemRarity.Normal,
                            Identified = true,
                            Mods = [.. baseMods],
                        };
                        // 瓦尔选项：随机 1 条官方腐化隐式（Mods GenerationType 5），排在基底附魔之后、显式词缀之前。
                        // 与 VaalCorruption.CorruptJewel 一致：池子只按基底与等级筛（不传 item）。
                        if (vaal && rolls.RollCorruptedImplicit(type, itemLevel, Random.Shared, vaalDomain) is { } corruptedImplicit)
                            seed = seed with { Corrupted = true, Mods = [.. seed.Mods, corruptedImplicit] };
                        if (randomAffix)
                        {
                            // 官方稀有度只在普通/魔法/稀有里随机：普通 0 条；魔法 1–2 条（每侧最多 1）；
                            // 稀有 3–4 条（每侧最多 2，3/4 的 65%/35% 由 ItemRolls.Roll 的珠宝上限给出）。
                            ItemRarity picked = Random.Shared.Next(3) switch
                            {
                                0 => ItemRarity.Normal,
                                1 => ItemRarity.Magic,
                                _ => ItemRarity.Rare,
                            };
                            give = picked == ItemRarity.Normal
                                ? seed with { Rarity = ItemRarity.Normal, NameWords = [] }
                                : rolls.Roll(seed, picked, Random.Shared);
                            give = give with { Identified = true };
                        }
                        else
                        {
                            give = seed with { Rarity = rarity, Mods = [.. seed.Mods, .. mods] };
                        }
                    }
                    if (inventories.FreeCell(PlayerInventories.MainInventory, type.Width, type.Height, Game.ShapeOf) is not { } cell)
                    {
                        failure = "背包没有空位";
                        break;
                    }
                    added.Add(inventories.Put(PlayerInventories.MainInventory,
                        new InventoryItem(inventories.NewItemId(), cell.X, cell.Y, give)));
                }
            }
            if (added.Count > 0)
                await Program.PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                    inventories.NextRevision(PlayerInventories.MainInventory), [], added), $"0x00bf inventory 1: gm-bridge 发珠宝 × {added.Count}");
        });
        if (added.Count == 0) return Error(failure ?? "背包没有空位");
        return Serialize(new { ok = true, added = added.Count, unique = definition?.Name ?? "", warning = failure });
    }

    /// <summary>The best roll of an item (/item_max's rule): every mod's value set to its maximum.</summary>
    static Item MaxRolled(Player player, Item item)
    {
        ItemCatalog items = Game.ItemsFor(player);
        ModCatalog mods = items.Mods;
        int abyssMax = AbyssSocketMax(items.ByHash(item.TypeHash));
        var best = new List<ItemMod>(item.Mods.Count);
        foreach (ItemMod m in item.Mods)
        {
            if (mods.ByHash(m.Hash) is not { } mod) { best.Add(m); continue; }
            var values = new List<int>(m.Values.Count);
            if (mod.Id == AbyssSocketModId)
            {
                for (int i = 0; i < m.Values.Count; i++) values.Add(i == 0 ? abyssMax : m.Values[i]);
                best.Add(m with { Values = values });
                continue;
            }
            for (int i = 0; i < m.Values.Count; i++) values.Add(i < mod.Stats.Count ? mod.RangeAt(i).Max : m.Values[i]);
            best.Add(m with { Values = values });
        }
        return item with { Mods = best };
    }
}
