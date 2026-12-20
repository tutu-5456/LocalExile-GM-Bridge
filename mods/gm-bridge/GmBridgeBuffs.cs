using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using GameServer.Core;
using GameServer.Modding;

namespace LocalExile.Mods.GmBridge;

/// <summary>
/// The buff browser / giver: lists the client's named BuffDefinitions rows (split into gain and loss) with the
/// wording their GrantedStats produce, and gives one to the online player through the area's own Buffs component.
/// GM-given buffs use their own source object and tag, so they never collide with a buff a skill, item, passive or
/// ascension already put on the player (that one is reported as already active and is not given twice), and the
/// clear buttons remove only GM-given ones. Their stats count while the buff is on the player through
/// <see cref="GameEvents.PlayerStatSources"/>; the client sees the buff through the normal 0x1c1 component.
/// </summary>
public sealed partial class GmBridgeMod
{
    /// <summary>Source object id every GM-given buff carries (ASCII "GMBR"); never a real entity id.</summary>
    const uint GmBuffSource = 0x474D4252;

    /// <summary>Server-side tag of a GM-given buff (the client never sees it).</summary>
    const ushort GmBuffTag = 0x474D;

    sealed record BuffEntry(ushort Row, string Id, string Name, string NameZh, string Side, int Category, int[] Values,
        bool HasTemplate, Dictionary<uint, int> Stats, string Effect, string EffectEn, string? Icon, string Py, bool Native);

    sealed record GmBuffState(GameArea Area, ushort Row, string Id, string Side, Dictionary<uint, int> Stats);

    readonly ConcurrentDictionary<Player, Dictionary<ushort, GmBuffState>> _gmBuffs = new();

    // The area each player's live GM buff state was last reconciled with. A module hot reload clears _gmBuffs while
    // the area keeps the GM-sourced buff rows; the first API call or stat rebuild in an area then re-discovers those
    // rows from AreaBuffs and rebuilds both the state map and the saved selection.
    readonly ConcurrentDictionary<Player, GameArea> _gmSyncedArea = new();

    // Buffs the player chose through the GM tool, keyed by character name. Kept across area changes and saved to
    // gm-buffs.json so they are applied again on entering any area (and after logging back in) until cleared.
    readonly Dictionary<string, List<string>> _buffSelections = new(StringComparer.Ordinal);
    readonly object _buffSelectionGate = new();
    string BuffSelectionPath => Path.Combine(_folder ?? "", "gm-buffs.json");

    List<BuffEntry>? _buffCatalog;
    readonly object _buffCatalogGate = new();

    static string NormalizeSide(string side) => side.Trim().ToLowerInvariant() switch
    {
        "gain" or "buff" or "positive" => "gain",
        "loss" or "debuff" or "negative" => "loss",
        _ => "",
    };

    List<BuffEntry> BuffCatalog()
    {
        lock (_buffCatalogGate)
        {
            if (_buffCatalog is { } cached) return cached;
            var entries = new List<BuffEntry>();
            try { BuildBuffCatalog(entries); }
            catch (Exception e) { mod?.Log("gm-bridge buff 目录加载失败：" + e.Message); }
            return _buffCatalog = entries;
        }
    }

    void BuildBuffCatalog(List<BuffEntry> entries)
    {
        if (!ClientTables.Has("BuffDefinitions")) return;
        ClientTable defs = ClientTables.Table("BuffDefinitions");
        ClientTable? statsTable = ClientTables.Has("Stats") ? ClientTables.Table("Stats") : null;
        ClientTable? visuals = ClientTables.Has("BuffVisuals") ? ClientTables.Table("BuffVisuals") : null;

        var templates = new Dictionary<int, List<int[]>>();
        if (ClientTables.Has("BuffTemplates"))
            foreach (ClientRow t in ClientTables.Table("BuffTemplates"))
            {
                int key = t.IntOrNull("BuffDefinitionsKey") ?? -1;
                if (key < 0) continue;
                if (!templates.TryGetValue(key, out List<int[]>? list)) templates[key] = list = [];
                list.Add(t.Ints("Buff_StatValues"));
            }

        StatDescriptions zh = GmBridgeI18n.Current?.Descriptions ?? StatDescriptions.Load();
        // Client-native buff behaviours (BuffDefinitions.Id2) carry state machines that may dereference context a
        // generic GM buff cannot supply: AegisBuff indexes AegisVariations by Values[0]-1 and crashes at 0x1415c77a3
        // when it is 0; KineticShellBuff (0x1f8400b) and BloodBarrierBuff (0x1f8400b) expect SomaticShell / Sacrifice
        // of Blood state. They are hidden from the list altogether; the active and depleted rows of every
        // AegisVariation are hidden with them because the depleted rows have no Id2 but belong to the same mechanic.
        var aegisRows = new HashSet<ushort>();
        if (ClientTables.Has("AegisVariations"))
            foreach (ClientRow a in ClientTables.Table("AegisVariations"))
                foreach (string col in (string[])["ActiveBuff", "DepletedBuff"])
                    if (a.IntOrNull(col) is int r && r is >= 0 and <= ushort.MaxValue) aegisRows.Add((ushort)r);
        foreach (ClientRow row in defs)
        {
            string id = (row.TextOrNull("Id") ?? "").Trim();
            string name = (row.TextOrNull("Name") ?? "").Trim();
            if (id.Length == 0 || name.Length == 0) continue;
            if ((row.IntOrNull("Invisible") ?? 0) != 0) continue;
            string behaviour = (row.TextOrNull("Id2") ?? "").Trim();
            if (behaviour.Length > 0 || aegisRows.Contains((ushort)row.Index)) continue;

            int category = row.IntOrNull("BuffCategory") ?? 0;
            int[] granted = row.Ints("GrantedStats");

            // A BuffTemplates row of the same length is the client's own set of values for this buff; without
            // one the buff's numbers come from the skill/hit that grants it, so only its state is shown.
            int[]? template = null;
            if (templates.TryGetValue(row.Index, out List<int[]>? candidates))
                foreach (int[] candidate in candidates)
                    if (candidate.Length == granted.Length) { template = candidate; break; }
            int[] values = template ?? new int[granted.Length];

            var stats = new Dictionary<uint, int>();
            var statNodes = new JsonArray();
            for (int i = 0; i < granted.Length; i++)
            {
                int value = i < values.Length ? values[i] : 0;
                string? statName = statsTable?.Row(granted[i])?.TextOrNull("Id");
                if (statName is not { Length: > 0 }) continue;
                if (value != 0 && Program.Stats.Key(statName) is uint key) stats[key] = value;
                statNodes.Add(new JsonObject { ["id"] = statName, ["min"] = value, ["max"] = value });
            }

            string nameZh = GmBridgeI18n.Current?.BuffName(id) ?? "";
            if (nameZh.Length == 0) nameZh = name;
            string descZh = GmBridgeI18n.Current?.BuffDesc(id) ?? "";
            string effectEn = (row.TextOrNull("Description") ?? "").Trim().Replace("\r\n", "\n").Replace('\r', '\n');
            string renderedZh = "";
            bool numeric = template is not null && (granted.Length == 0 || values.Any(v => v != 0));
            if (numeric && statNodes.Count > 0)
            {
                try
                {
                    string rendered = RenderMod(new JsonObject { ["stats"] = statNodes }, zh);
                    rendered = PlainText(rendered);
                    var lines = rendered.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                        .Select(l => l.TrimStart('▽', '▲', ' ', '\u00a0').Trim())
                        .Where(l => l.Length > 0).ToArray();
                    if (lines.Length > 0) renderedZh = string.Join("\n", lines);
                }
                catch (Exception)
                {
                    // wording is cosmetic: fall back to the client's own description
                }
            }
            // Prefer the 汉化 patch's Chinese description; then the Chinese wording of the buff's template stats;
            // only when neither exists falls back to the client's English description.
            string effect = descZh.Length > 0 ? descZh : renderedZh.Length > 0 ? renderedZh
                : effectEn.Length > 0 ? effectEn : NoBuffEffect;
            string py = GmBridgePinyin.Initials(nameZh + " " + (effect.Length > 80 ? effect[..80] : effect));

            string? icon = null;
            if (visuals is not null && row.IntOrNull("BuffVisualsKey") is int visual && visual >= 0
                && visuals.Row(visual) is { } vrow
                && (!string.IsNullOrWhiteSpace(vrow.TextOrNull("BuffDDSFile"))
                    || (vrow.TextOrNull("Id") is { } vid && FallbackBuffIconVisuals.Contains(vid))))
                icon = "bv_" + visual;

            // BuffCategory: 2 = debuff/ailment, 5 = curse, 14 = mark; every other named visible row is a buff.
            string side = category is 2 or 5 or 14 ? "loss" : "gain";
            entries.Add(new BuffEntry((ushort)row.Index, id, name, nameZh, side, category, values, template is not null,
                stats, effect, effectEn, icon, py, behaviour.Length > 0));
        }

        // Drop placeholders and duplicate-name invalid variants, and disambiguate Chinese translations that collide
        // on the same side for different English buff names (e.g. Fortify / Fortification both translated 护体).
        List<BuffEntry> curated = CurateBuffs(entries);
        entries.Clear();
        entries.AddRange(curated);

        entries.Sort((a, b) =>
        {
            int side = string.CompareOrdinal(a.Side, b.Side);
            if (side != 0) return side;
            int name = string.Compare(a.NameZh, b.NameZh, StringComparison.Ordinal);
            if (name == 0) name = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return name != 0 ? name : string.CompareOrdinal(a.Id, b.Id);
        });
    }

    /// <summary>BuffVisuals rows with an empty BuffDDSFile whose icon is exported from the skill/support-gem art
    /// instead (same list as Mods/Tools/ExportIcons --buffs).</summary>
    static readonly HashSet<string> FallbackBuffIconVisuals = new(StringComparer.OrdinalIgnoreCase)
    {
        "spell_boost_charge", "support_controlled_blaze", "righteous_blades", "bloodrite", "mana_infused_staff",
    };

    const string NoBuffEffect = "仅状态效果（无数值说明）";

    static readonly Regex TestBuffIdPattern = new(@"^(test|cheat_|debug_|dummy_)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly Regex BuffPlaceholderPattern = new(@"\[(DNT|UNUSED)\]|\bWIP\b|\bTEMP\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Internal / monster / legacy ids: they are only worth listing when no player-facing buff of the same name exists.
    static readonly Regex InternalBuffIdPattern = new(
        @"^(monster_|uber_|archnemesis_|graft_|supporter_|gauntlet_|custom_|invisible_|avatar_|nemesis_|harvest_cat_|nature_|malachai_|support_controlled_blaze|blight_tower_|ground_vortex_|sandstorm_|water_orb_|frog_orb_|blood_rage_xandro|righteous_fire_alt_|link_skills_)|_(hardmode|mercenary|royale)$|_alt_\d+$",
        RegexOptions.Compiled);

    /// <summary>Tables/columns that name a BuffDefinitions row (used only to prefer the referenced canonical row).</summary>
    static readonly (string Table, string Column)[] BuffReferenceColumns =
    [
        ("PlayerConditions", "BuffDefinitionsKeys"), ("Flasks", "BuffDefinitionsKey"),
        ("PassiveSkills", "PassiveSkillBuffs"), ("SkillMorphDisplay", "BuffDefinitions"),
        ("AegisVariations", "ActiveBuff"), ("AegisVariations", "DepletedBuff"),
        ("BlightTowerAuras", "BuffDefinitionsKey"), ("BlightedSporeAuras", "BuffDefinitionsKey"),
        ("DivinationBuffTemplates", "Buff"), ("GroundEffectTypes", "BuffDefinition1"),
        ("GroundEffectTypes", "BuffDefinition2"), ("AddBuffToTargetVarieties", "BuffDefinitions"),
        ("ActiveSkillRequirements", "BuffDefinition"), ("LabyrinthTrinkets", "Buff_BuffDefinitionsKey"),
        ("LabyrinthSecretEffects", "Buff_BuffDefinitionsKey"), ("Shrines", "Player_ShrineBuffsKey"),
        ("AtlasInfluenceData", "BuffDefinition"), ("MonsterBonuses", "BuffDefinition"),
        ("MonsterDeathConditions", "BuffDefinition"),
        ("ExplodingStormBuffs", "BuffDefinitionsKey1"), ("ExplodingStormBuffs", "BuffDefinitionsKey2"),
    ];

    static bool IsPlaceholderBuff(string name, string descriptionEn) =>
        BuffPlaceholderPattern.IsMatch(name) || BuffPlaceholderPattern.IsMatch(descriptionEn ?? "")
        || name.Trim().ToUpperInvariant() is "WIP" or "TEMP";

    static string NormalizeBuffName(string name) =>
        Regex.Replace(name.Trim().ToLowerInvariant().Replace("'", "").Replace("\u2019", ""), "[^a-z0-9]+", "_").Trim('_');

    static HashSet<ushort> CollectBuffReferences()
    {
        var referenced = new HashSet<ushort>();
        foreach ((string tableName, string column) in BuffReferenceColumns)
        {
            if (!ClientTables.Has(tableName)) continue;
            try
            {
                ClientTable table = ClientTables.Table(tableName);
                foreach (ClientRow row in table)
                {
                    if (!row.Has(column) || row.IsNull(column)) continue;
                    try
                    {
                        foreach (int v in row.Ints(column))
                            if (v is >= 0 and <= ushort.MaxValue) referenced.Add((ushort)v);
                    }
                    catch (Exception)
                    {
                        try
                        {
                            if (row.IntOrNull(column) is int one && one is >= 0 and <= ushort.MaxValue)
                                referenced.Add((ushort)one);
                        }
                        catch (Exception) { }
                    }
                }
            }
            catch (Exception) { }
        }
        return referenced;
    }

    static int BuffCanonicalScore(BuffEntry b, HashSet<ushort> referenced)
    {
        int score = 0;
        if (!InternalBuffIdPattern.IsMatch(b.Id)) score += 100;
        if (referenced.Contains(b.Row)) score += 30;
        if (b.Stats.Count > 0) score += 20;
        if (b.Effect != NoBuffEffect) score += 5;
        if (string.Equals(b.Id, NormalizeBuffName(b.Name), StringComparison.OrdinalIgnoreCase)) score += 40;
        score -= Math.Min(10, b.Id.Count(ch => ch == '_') * 2);
        return score;
    }

    /// <summary>
    /// Keeps one canonical entry per (English buff name, side): placeholder/test names (DNT / UNUSED / WIP / TEMP)
    /// and test ids are dropped, and same-name variants are reduced to the most valid row (a row with real effect
    /// wording beats one without) (prefers player-facing ids, rows the
    /// client tables reference, rows with real template stats, and the ids matching the buff's own name). Two
    /// different buffs whose Chinese translations collide on the same side keep both and get the English name in
    /// parentheses, so every column lists each display name once. Entries that survive stay distinct valid buffs.
    /// </summary>
    static List<BuffEntry> CurateBuffs(List<BuffEntry> all)
    {
        HashSet<ushort> referenced = CollectBuffReferences();
        var kept = new List<BuffEntry>(all.Count);
        foreach (var group in all
            .Where(b => !IsPlaceholderBuff(b.Name, b.EffectEn) && !TestBuffIdPattern.IsMatch(b.Id))
            .GroupBy(b => (Name: b.Name.Trim().ToLowerInvariant(), b.Side)))
        {
            kept.Add(group
                .OrderByDescending(b => b.Effect != NoBuffEffect)
                .ThenByDescending(b => BuffCanonicalScore(b, referenced))
                .ThenBy(b => b.Row)
                .First());
        }
        var nameCounts = kept
            .GroupBy(b => (b.Side, b.NameZh))
            .ToDictionary(g => g.Key, g => g.Count());
        var curated = new List<BuffEntry>(kept.Count);
        foreach (BuffEntry b in kept)
        {
            BuffEntry entry = b;
            if (nameCounts.TryGetValue((b.Side, b.NameZh), out int n) && n > 1
                && !string.Equals(b.NameZh, b.Name, StringComparison.OrdinalIgnoreCase))
                entry = b with { NameZh = $"{b.NameZh}（{b.Name}）" };
            string effect = entry.Effect.Length > 80 ? entry.Effect[..80] : entry.Effect;
            curated.Add(entry with { Py = GmBridgePinyin.Initials(entry.NameZh + " " + effect) });
        }
        return curated;
    }

    static string SelectionKey(Player player) => Program.CharacterName(player) ?? "";

    void LoadBuffSelections()
    {
        try
        {
            if (!File.Exists(BuffSelectionPath)) return;
            Dictionary<string, List<string>>? saved =
                JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(BuffSelectionPath));
            if (saved is null) return;
            lock (_buffSelectionGate)
            {
                foreach ((string name, List<string> ids) in saved)
                {
                    if (string.IsNullOrWhiteSpace(name) || ids is not { Count: > 0 }) continue;
                    _buffSelections[name] = [.. ids.Where(id => !string.IsNullOrWhiteSpace(id))];
                }
            }
        }
        catch (Exception e) { mod?.Log("读取 gm-buffs.json 失败：" + e.Message); }
    }

    void SaveBuffSelections()
    {
        try
        {
            Dictionary<string, string[]> map;
            lock (_buffSelectionGate)
                map = _buffSelections.Where(kv => kv.Value.Count > 0)
                    .ToDictionary(kv => kv.Key, kv => kv.Value.ToArray(), StringComparer.Ordinal);
            File.WriteAllText(BuffSelectionPath, JsonSerializer.Serialize(map, JsonOptions));
        }
        catch (Exception e) { mod?.Log("写 gm-buffs.json 失败：" + e.Message); }
    }

    List<string> SelectedBuffIds(Player player)
    {
        string key = SelectionKey(player);
        if (key.Length == 0) return [];
        lock (_buffSelectionGate)
            return _buffSelections.TryGetValue(key, out List<string>? ids) ? [.. ids] : [];
    }

    void RememberBuffs(Player player, IEnumerable<string> ids)
    {
        string key = SelectionKey(player);
        if (key.Length == 0) return;
        bool changed = false;
        lock (_buffSelectionGate)
        {
            if (!_buffSelections.TryGetValue(key, out List<string>? list))
                _buffSelections[key] = list = [];
            foreach (string id in ids)
                if (id.Length > 0 && !list.Contains(id, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(id);
                    changed = true;
                }
        }
        if (changed) SaveBuffSelections();
    }

    void ForgetBuffs(Player player, Func<BuffEntry, bool> match)
    {
        string key = SelectionKey(player);
        if (key.Length == 0) return;
        var byId = BuffCatalog().ToDictionary(b => b.Id, StringComparer.OrdinalIgnoreCase);
        bool changed = false;
        lock (_buffSelectionGate)
        {
            if (_buffSelections.TryGetValue(key, out List<string>? list))
            {
                changed = list.RemoveAll(id => byId.TryGetValue(id, out BuffEntry? entry) && match(entry)) > 0;
                if (list.Count == 0) _buffSelections.Remove(key);
            }
        }
        if (changed) SaveBuffSelections();
    }

    /// <summary>Re-discovers GM-sourced buff rows the current area still holds for the player when the in-memory
    /// map no longer covers this area (a module hot reload clears the map while AreaBuffs keeps the rows). Restores
    /// the state map, the persisted selection and therefore stat injection and clear buttons without a relog.</summary>
    void EnsureGmSynced(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        GameArea area;
        try { area = player.Area; }
        catch (Exception) { return; }
        if (_gmSyncedArea.TryGetValue(player, out GameArea? synced) && ReferenceEquals(synced, area)) return;
        AreaBuffs buffs = area.Buffs;
        var active = new HashSet<ushort>();
        try { buffs.CopyActiveRows(player.Id, active); }
        catch (Exception) { return; }

        Dictionary<ushort, GmBuffState>? map = null;
        if (_gmBuffs.TryGetValue(player, out Dictionary<ushort, GmBuffState>? existing))
        {
            lock (existing)
            {
                foreach (ushort stale in existing.Where(kv => !ReferenceEquals(kv.Value.Area, area)).Select(kv => kv.Key).ToList())
                    existing.Remove(stale);
                if (existing.Count > 0) map = existing;
            }
            if (existing.Count == 0) _gmBuffs.TryRemove(new KeyValuePair<Player, Dictionary<ushort, GmBuffState>>(player, existing));
        }

        var found = new List<string>();
        if (active.Count > 0)
        {
            foreach (BuffEntry e in BuffCatalog())
            {
                if (!active.Contains(e.Row)) continue;
                if (buffs.Get(player.Id, e.Row, GmBuffSource, false, GmBuffTag) is null) continue;
                map ??= _gmBuffs.GetOrAdd(player, static _ => new Dictionary<ushort, GmBuffState>());
                lock (map)
                    if (!map.ContainsKey(e.Row))
                        map[e.Row] = new GmBuffState(area, e.Row, e.Id, e.Side, e.Stats);
                found.Add(e.Id);
            }
        }
        _gmSyncedArea[player] = area;
        if (found.Count > 0)
        {
            RememberBuffs(player, found);
            mod?.Log($"gm-bridge 在当前区域恢复 GM buff 记录 {found.Count} 个（状态丢失后从区域 buff 找回）");
        }
    }

    /// <summary>GameEvents.ClientReady: puts the character's chosen GM buffs back on entering an area (new map,
    /// hideout, portal, login), skipping any buff the game already grants on this character.</summary>
    async Task ReapplySelectedBuffs(Player player)
    {
        if (player.Closed || player.LeavingArea) return;
        List<string> ids = SelectedBuffIds(player);
        if (ids.Count == 0) return;
        var byId = BuffCatalog().ToDictionary(b => b.Id, StringComparer.OrdinalIgnoreCase);
        var entries = new List<BuffEntry>();
        foreach (string id in ids)
            if (byId.TryGetValue(id, out BuffEntry? entry) && !entry.Native) entries.Add(entry);
        if (entries.Count == 0) return;
        var applied = new List<BuffEntry>();
        int kept = 0;
        try
        {
            await player.Frames.Run(() =>
            {
                GameArea area = player.Area;
                AreaBuffs buffs = area.Buffs;
                Dictionary<ushort, GmBuffState>? map = null;
                foreach (BuffEntry entry in entries)
                {
                    if (buffs.Get(player.Id, entry.Row, GmBuffSource, false, GmBuffTag) is not null)
                    {
                        map ??= _gmBuffs.GetOrAdd(player, static _ => new Dictionary<ushort, GmBuffState>());
                        lock (map) map[entry.Row] = new GmBuffState(area, entry.Row, entry.Id, entry.Side, entry.Stats);
                        kept++;
                        continue;
                    }
                    if (buffs.HasActiveRow(player.Id, entry.Row)) continue;
                    buffs.Set(player.Id, BuffRows.Spec(entry.Row, GmBuffSource, entry.Stats, null, GmBuffTag));
                    map ??= _gmBuffs.GetOrAdd(player, static _ => new Dictionary<ushort, GmBuffState>());
                    lock (map) map[entry.Row] = new GmBuffState(area, entry.Row, entry.Id, entry.Side, entry.Stats);
                    applied.Add(entry);
                }
                _gmSyncedArea[player] = area;
            });
        }
        catch (Exception e)
        {
            mod?.Log("gm-bridge 进入区域后重新赋予 buff 失败：" + e.Message);
            return;
        }
        if (applied.Count == 0 && kept == 0) return;
        if (applied.Count > 0 || kept > 0)
        {
            try { await Rebuild(player); } catch (Exception e) { mod?.Log("gm-bridge 重赋予 buff 后重算属性失败：" + e.Message); }
        }
        if (applied.Count > 0)
            mod?.Log($"gm-bridge 进入区域自动恢复 GM buff {applied.Count} 个（{string.Join(", ", applied.Select(b => b.Id))}）{(kept > 0 ? $"，沿用已在本区域的 {kept} 个" : "")}");
    }

    /// <summary>GET <c>/api/buffs</c>: every named visible buff with its wording, icon key and live status.</summary>
    byte[] BuffsJson(Player? player, string q, string side)
    {
        List<BuffEntry> all = BuffCatalog();
        var activeRows = new HashSet<ushort>();
        Dictionary<ushort, GmBuffState>? gmStates = null;
        if (player is not null)
        {
            EnsureGmSynced(player);
            try { player.Area.Buffs.CopyActiveRows(player.Id, activeRows); }
            catch (Exception) { /* an area being torn down: report status from GM state only */ }
            if (_gmBuffs.TryGetValue(player, out Dictionary<ushort, GmBuffState>? map))
                lock (map) gmStates = new Dictionary<ushort, GmBuffState>(map);
        }

        string query = (q ?? "").Trim();
        string filterSide = NormalizeSide(side ?? "");
        var buffs = new List<object>();
        int gain = 0, loss = 0;
        foreach (BuffEntry b in all)
        {
            if (filterSide.Length > 0 && b.Side != filterSide) continue;
            if (query.Length > 0 && !BuffMatchesQuery(b, query)) continue;

            bool gm = gmStates is not null && gmStates.ContainsKey(b.Row) && activeRows.Contains(b.Row);
            bool game = activeRows.Contains(b.Row) && !gm;
            if (b.Side == "loss") loss++; else gain++;
            buffs.Add(new
            {
                id = b.Id,
                row = (int)b.Row,
                name = b.NameZh,
                nameEn = b.Name,
                py = b.Py,
                side = b.Side,
                category = b.Category,
                icon = b.Icon ?? "",
                hasTemplate = b.HasTemplate,
                effect = b.Effect,
                effectEn = b.EffectEn,
                active = gm || game,
                gm,
                game,
                native = b.Native,
            });
        }

        return Serialize(new
        {
            ok = true,
            online = player is not null,
            allowEdits = choices.AllowEdits,
            total = all.Count,
            shown = buffs.Count,
            gain,
            loss,
            buffs,
        });
    }

    /// <summary>POST <c>/api/buff_apply</c> <c>{"id":"onslaught"}</c>: gives the buff to the online player unless it
    /// is already on them from any source (a game buff is never duplicated).</summary>
    async Task<byte[]> BuffApply(Player player, string id, int seconds)
    {
        id = (id ?? "").Trim();
        if (id.Length == 0) return Error("缺少 buff id");
        BuffEntry? entry = BuffCatalog().FirstOrDefault(b => string.Equals(b.Id, id, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return Error($"未知增益/减益 buff：{id}");
        if (entry.Native)
            return Error($"{entry.NameZh}（{entry.Id}）带客户端原生行为，GM 工具不能直接赋予：缺少专属状态会闪退，仅可查看");

        EnsureGmSynced(player);
        bool alreadyGm = false, alreadyGame = false;
        await player.Frames.Run(() =>
        {
            AreaBuffs buffs = player.Area.Buffs;
            bool haveGm = buffs.Get(player.Id, entry.Row, GmBuffSource, false, GmBuffTag) is not null;
            if (haveGm || GmStateHas(player, entry.Row))
            {
                alreadyGm = true;
                return;
            }
            if (buffs.HasActiveRow(player.Id, entry.Row))
            {
                alreadyGame = true;
                return;
            }
            double? duration = seconds > 0 ? Math.Min(seconds, 86400) : null;
            buffs.Set(player.Id, BuffRows.Spec(entry.Row, GmBuffSource, entry.Stats, duration, GmBuffTag));
            Dictionary<ushort, GmBuffState> map = _gmBuffs.GetOrAdd(player, static _ => new Dictionary<ushort, GmBuffState>());
            lock (map) map[entry.Row] = new GmBuffState(player.Area, entry.Row, entry.Id, entry.Side, entry.Stats);
        });

        if (alreadyGame)
            return Serialize(new { ok = true, already = true, source = "game", id = entry.Id, name = entry.NameZh, nameEn = entry.Name, side = entry.Side });
        if (alreadyGm)
        {
            RememberBuffs(player, [entry.Id]);
            return Serialize(new { ok = true, already = true, source = "gm", id = entry.Id, name = entry.NameZh, nameEn = entry.Name, side = entry.Side });
        }

        RememberBuffs(player, [entry.Id]);
        await Rebuild(player);
        return Serialize(new
        {
            ok = true, already = false, applied = true, id = entry.Id, name = entry.NameZh, nameEn = entry.Name, side = entry.Side,
            numeric = entry.HasTemplate,
        });
    }

    static bool BuffMatchesQuery(BuffEntry b, string query) =>
        GmBridgePinyin.Match(b.Id, query) || GmBridgePinyin.Match(b.Name, query)
        || GmBridgePinyin.Match(b.NameZh, query) || GmBridgePinyin.Match(b.Effect, query)
        || GmBridgePinyin.Match(b.EffectEn, query) || b.Side.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>POST <c>/api/buff_apply_many</c> <c>{"side":"gain","q":"..."}</c>: gives every catalog entry matching
    /// the current column/filter (same matching as <c>/api/buffs</c>) to the online player, in batches spread over
    /// frames so the client sees the buff component change gradually. Already-held buffs (GM or game) are skipped.
    /// Each applied buff is written to the gateway log, so if the client crashes the last line names the last buff.</summary>
    async Task<byte[]> BuffApplyMany(Player player, string side, string q, int seconds)
    {
        string filterSide = NormalizeSide(side ?? "");
        string query = (q ?? "").Trim();
        List<BuffEntry> matched = BuffCatalog().Where(b =>
            (filterSide.Length == 0 || b.Side == filterSide) && (query.Length == 0 || BuffMatchesQuery(b, query))).ToList();
        // Buffs with a client-native behaviour class (Id2) carry state machines that may dereference fields this
        // generic apply cannot supply (the 38-buff 护盾 batch crashed the client at 0x1f8400b); bulk apply skips
        // them and leaves them to single applies.
        List<BuffEntry> targets = matched.Where(b => !b.Native).ToList();
        int skippedNative = matched.Count - targets.Count;
        int applied = 0, alreadyGm = 0, alreadyGame = 0;
        var appliedIds = new List<string>();
        var alreadyGmIds = new List<string>();
        EnsureGmSynced(player);
        if (targets.Count == 0)
            return Serialize(new { ok = true, matched = matched.Count, eligible = 0, applied = 0, skippedNative, alreadyGm = 0, alreadyGame = 0, ids = appliedIds });

        double? duration = seconds > 0 ? Math.Min(seconds, 86400) : null;
        const int BatchSize = 16;
        mod?.Log($"gm-bridge 批量赋予开始：命中 {matched.Count} 条，可赋予 {targets.Count} 条，跳过原生行为 {skippedNative} 条（side={(filterSide.Length > 0 ? filterSide : "all")}, q={(query.Length > 0 ? query : "—")}）");
        try
        {
            for (int start = 0; start < targets.Count; start += BatchSize)
            {
                if (player.Closed) break;
                List<BuffEntry> batch = targets.GetRange(start, Math.Min(BatchSize, targets.Count - start));
                try
                {
                    await player.Frames.Run(() =>
                    {
                        AreaBuffs buffs = player.Area.Buffs;
                        GameArea area = player.Area;
                        foreach (BuffEntry entry in batch)
                        {
                            if (buffs.Get(player.Id, entry.Row, GmBuffSource, false, GmBuffTag) is not null
                                || GmStateHas(player, entry.Row))
                            {
                                alreadyGm++;
                                alreadyGmIds.Add(entry.Id);
                                Dictionary<ushort, GmBuffState> known = _gmBuffs.GetOrAdd(player, static _ => new Dictionary<ushort, GmBuffState>());
                                lock (known)
                                    if (!known.TryGetValue(entry.Row, out GmBuffState? state) || !ReferenceEquals(state.Area, area))
                                        known[entry.Row] = new GmBuffState(area, entry.Row, entry.Id, entry.Side, entry.Stats);
                                continue;
                            }
                            if (buffs.HasActiveRow(player.Id, entry.Row))
                            {
                                alreadyGame++;
                                continue;
                            }
                            buffs.Set(player.Id, BuffRows.Spec(entry.Row, GmBuffSource, entry.Stats, duration, GmBuffTag));
                            Dictionary<ushort, GmBuffState> map = _gmBuffs.GetOrAdd(player, static _ => new Dictionary<ushort, GmBuffState>());
                            lock (map) map[entry.Row] = new GmBuffState(player.Area, entry.Row, entry.Id, entry.Side, entry.Stats);
                            applied++;
                            appliedIds.Add(entry.Id);
                            mod?.Log($"gm-bridge 已赋予：{entry.Id}（row {entry.Row}，{entry.NameZh}）");
                        }
                    });
                }
                catch (Exception e)
                {
                    mod?.Log($"gm-bridge 批量赋予中断：{e.Message}");
                    break;
                }
                if (start + BatchSize < targets.Count) await Task.Delay(100);
            }
        }
        finally
        {
            if (appliedIds.Count + alreadyGmIds.Count > 0)
                RememberBuffs(player, alreadyGmIds.Concat(appliedIds));
            if (applied > 0)
            {
                try { await Rebuild(player); } catch (Exception e) { mod?.Log("gm-bridge 批量赋予后重算属性失败：" + e.Message); }
            }
            mod?.Log($"gm-bridge 批量赋予结束：命中 {matched.Count}，赋予 {applied}，跳过原生行为 {skippedNative}，已有 GM {alreadyGm}，已有游戏 {alreadyGame}");
        }

        return Serialize(new
        {
            ok = true, matched = matched.Count, eligible = targets.Count, applied, skippedNative, alreadyGm, alreadyGame,
            ids = appliedIds, side = filterSide.Length > 0 ? filterSide : "all", q = query,
        });
    }

    /// <summary>POST <c>/api/buff_clear</c> <c>{"side":"gain"|"loss"|"all"}</c> (or <c>{"id":...}</c>): removes only
    /// the buffs the GM tool gave; game-granted buffs are left untouched.</summary>
    async Task<byte[]> BuffClear(Player player, string id, string side)
    {
        id = (id ?? "").Trim();
        string filterSide = NormalizeSide(side ?? "");
        var clearedIds = new List<string>();
        EnsureGmSynced(player);
        await player.Frames.Run(() =>
        {
            AreaBuffs buffs = player.Area.Buffs;
            // Look at the live GM-sourced rows themselves, not only our map: a hot reload leaves rows the map no
            // longer knows about, and those must still be clearable.
            var remove = new List<(ushort Row, string Id)>();
            foreach (BuffEntry entry in BuffCatalog())
            {
                if (id.Length > 0 && !string.Equals(entry.Id, id, StringComparison.OrdinalIgnoreCase)) continue;
                if (filterSide.Length > 0 && entry.Side != filterSide) continue;
                if (buffs.Get(player.Id, entry.Row, GmBuffSource, false, GmBuffTag) is null) continue;
                remove.Add((entry.Row, entry.Id));
            }
            foreach ((ushort row, string buffId) in remove)
            {
                buffs.Clear(player.Id, row, GmBuffSource, false, GmBuffTag);
                clearedIds.Add(buffId);
            }
            if (_gmBuffs.TryGetValue(player, out Dictionary<ushort, GmBuffState>? map))
            {
                lock (map)
                {
                    foreach ((ushort row, string _) in remove) map.Remove(row);
                    if (map.Count == 0) _gmBuffs.TryRemove(player, out _);
                }
            }
        });
        ForgetBuffs(player, entry => (id.Length == 0 || string.Equals(entry.Id, id, StringComparison.OrdinalIgnoreCase))
            && (filterSide.Length == 0 || entry.Side == filterSide));
        if (clearedIds.Count > 0) await Rebuild(player);
        return Serialize(new
        {
            ok = true,
            cleared = clearedIds.Count,
            clearedIds,
            side = filterSide.Length > 0 ? filterSide : "all",
            id = id.Length > 0 ? id : null,
        });
    }

    bool GmStateHas(Player player, ushort row)
    {
        if (!_gmBuffs.TryGetValue(player, out Dictionary<ushort, GmBuffState>? map)) return false;
        lock (map) return map.ContainsKey(row);
    }

    /// <summary><see cref="GameEvents.PlayerStatSources"/>: the stats of the GM-given buffs still present on the
    /// player, added like the game's own timed buffs do.</summary>
    void AddGmBuffStats(Player player, Dictionary<uint, int> sources)
    {
        EnsureGmSynced(player);
        if (!_gmBuffs.TryGetValue(player, out Dictionary<ushort, GmBuffState>? map)) return;
        List<GmBuffState> states;
        lock (map)
        {
            if (map.Count == 0) return;
            states = [.. map.Values];
        }
        foreach (GmBuffState state in states)
        {
            if (state.Stats.Count == 0) continue;
            GameArea area;
            try { area = player.Area; }
            catch (Exception) { continue; }
            if (!ReferenceEquals(state.Area, area)) continue;
            if (area.Buffs.Get(player.Id, state.Row, GmBuffSource, false, GmBuffTag) is null) continue;
            foreach ((uint key, int value) in state.Stats)
                sources[key] = ActorScale.Saturate((long)sources.GetValueOrDefault(key) + value);
        }
    }

    void ClearGmBuffsFor(Player player)
    {
        _gmBuffs.TryRemove(player, out _);
        _gmSyncedArea.TryRemove(player, out _);
    }
}
