using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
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
        bool HasTemplate, Dictionary<uint, int> Stats, string Effect, string EffectEn, string? Icon, string Py);

    sealed record GmBuffState(GameArea Area, ushort Row, string Id, string Side, Dictionary<uint, int> Stats);

    readonly ConcurrentDictionary<Player, Dictionary<ushort, GmBuffState>> _gmBuffs = new();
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
        foreach (ClientRow row in defs)
        {
            string id = (row.TextOrNull("Id") ?? "").Trim();
            string name = (row.TextOrNull("Name") ?? "").Trim();
            if (id.Length == 0 || name.Length == 0) continue;
            if ((row.IntOrNull("Invisible") ?? 0) != 0) continue;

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
                : effectEn.Length > 0 ? effectEn : "仅状态效果（无数值说明）";
            string py = GmBridgePinyin.Initials(nameZh + " " + (effect.Length > 80 ? effect[..80] : effect));

            string? icon = null;
            if (visuals is not null && row.IntOrNull("BuffVisualsKey") is int visual && visual >= 0
                && !string.IsNullOrWhiteSpace(visuals.Row(visual)?.TextOrNull("BuffDDSFile")))
                icon = "bv_" + visual;

            // BuffCategory: 2 = debuff/ailment, 5 = curse, 14 = mark; every other named visible row is a buff.
            string side = category is 2 or 5 or 14 ? "loss" : "gain";
            entries.Add(new BuffEntry((ushort)row.Index, id, name, nameZh, side, category, values, template is not null,
                stats, effect, effectEn, icon, py));
        }

        entries.Sort((a, b) =>
        {
            int side = string.CompareOrdinal(a.Side, b.Side);
            if (side != 0) return side;
            int name = string.Compare(a.NameZh, b.NameZh, StringComparison.Ordinal);
            if (name == 0) name = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return name != 0 ? name : string.CompareOrdinal(a.Id, b.Id);
        });
    }

    /// <summary>GET <c>/api/buffs</c>: every named visible buff with its wording, icon key and live status.</summary>
    byte[] BuffsJson(Player? player, string q, string side)
    {
        List<BuffEntry> all = BuffCatalog();
        var activeRows = new HashSet<ushort>();
        Dictionary<ushort, GmBuffState>? gmStates = null;
        if (player is not null)
        {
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
            if (query.Length > 0
                && !GmBridgePinyin.Match(b.Id, query)
                && !GmBridgePinyin.Match(b.Name, query)
                && !GmBridgePinyin.Match(b.NameZh, query)
                && !GmBridgePinyin.Match(b.Effect, query)
                && !GmBridgePinyin.Match(b.EffectEn, query)
                && !b.Side.Contains(query, StringComparison.OrdinalIgnoreCase))
                continue;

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
            return Serialize(new { ok = true, already = true, source = "gm", id = entry.Id, name = entry.NameZh, nameEn = entry.Name, side = entry.Side });

        await Rebuild(player);
        return Serialize(new
        {
            ok = true, already = false, applied = true, id = entry.Id, name = entry.NameZh, nameEn = entry.Name, side = entry.Side,
            numeric = entry.HasTemplate,
        });
    }

    /// <summary>POST <c>/api/buff_clear</c> <c>{"side":"gain"|"loss"|"all"}</c> (or <c>{"id":...}</c>): removes only
    /// the buffs the GM tool gave; game-granted buffs are left untouched.</summary>
    async Task<byte[]> BuffClear(Player player, string id, string side)
    {
        id = (id ?? "").Trim();
        string filterSide = NormalizeSide(side ?? "");
        var clearedIds = new List<string>();
        await player.Frames.Run(() =>
        {
            if (!_gmBuffs.TryGetValue(player, out Dictionary<ushort, GmBuffState>? map)) return;
            var remove = new List<ushort>();
            lock (map)
            {
                foreach ((ushort row, GmBuffState state) in map)
                {
                    if (id.Length > 0 && !string.Equals(state.Id, id, StringComparison.OrdinalIgnoreCase)) continue;
                    if (filterSide.Length > 0 && state.Side != filterSide) continue;
                    remove.Add(row);
                }
                foreach (ushort row in remove)
                {
                    player.Area.Buffs.Clear(player.Id, row, GmBuffSource, false, GmBuffTag);
                    if (map.Remove(row, out GmBuffState? state)) clearedIds.Add(state.Id);
                }
                if (map.Count == 0) _gmBuffs.TryRemove(player, out _);
            }
        });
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

    void ClearGmBuffsFor(Player player) => _gmBuffs.TryRemove(player, out _);
}
