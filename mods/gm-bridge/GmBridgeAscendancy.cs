using System.Text.Json.Nodes;

namespace LocalExile.Mods.GmBridge;

/// <summary>
/// The ascendancy card: which base class the character is, whether it has ascended and to what, its earned/spent points,
/// a class picker, a revert, and the Labyrinth tiers as buttons.
///
/// The game's own rules do the work: <see cref="Game.SelectMainAscendancy"/> validates and saves a choice (an ascended
/// character has to refund its ascendancy nodes first, <see cref="AscendancyRules.Select"/>), the point tiers are
/// <see cref="AscendancyRules.AwardKeys"/> (two points each, once), and a revert writes an empty
/// <see cref="AscendancyProgress"/> after the ordinary passives have been checked without the ascendancy's granted
/// points. The client sees the result through 0x0033 (<c>Game.SendPassives</c>) and, like the game's own selection at the
/// Labyrinth altar, one reload of the area so it rebuilds the ascendancy tree.
/// </summary>
public sealed partial class GmBridgeMod
{
    static readonly (string Key, string Label)[] LabTiers =
    [
        ("normal", "普通"),
        ("cruel", "残酷"),
        ("merciless", "无情"),
        ("eternal", "永恒"),
    ];

    /// <summary>What the card shows: base class, current ascendancy, points, which tiers are passed, and the choices.</summary>
    byte[] AscendancyJson(Player player)
    {
        byte baseClass = BaseClassOf(player);
        AscendancyProgress progress = player.Character.MainAscendancy;
        string? problem = null;
        try { Game.AscendancyRules.Validate(baseClass, progress); }
        catch (Exception e) { problem = e.Message; }

        var choices = new JsonArray();
        foreach (AscendancyCatalog.Definition d in Game.Ascendancies.Choices(baseClass)
                     .Where(d => d.Identity.Family == AscendancyFamily.Normal))
            choices.Add(new JsonObject { ["id"] = d.Identity.Id, ["name"] = d.Name, ["row"] = d.TableRow, ["nodes"] = d.Nodes.Count });

        var trials = new JsonObject();
        foreach ((string key, string label) in LabTiers)
            trials[key] = new JsonObject { ["label"] = label, ["done"] = progress.EarnedAwards.Contains(key) };

        int earned = 0, spent = 0;
        try
        {
            earned = progress.EarnedPoints;
            spent = Game.AscendancyRules.SpentPoints(baseClass, progress);
        }
        catch (Exception) { /* an unreadable allocation is reported as problem instead */ }

        JsonNode? ascendancy = progress.Selection is null ? null : new JsonObject
        {
            ["id"] = progress.Selection.Id,
            ["name"] = Game.Ascendancies.Find(progress.Selection)?.Name ?? progress.Selection.Id,
            ["family"] = progress.Selection.Family.Name(),
            ["revision"] = progress.Selection.Revision,
            ["nodes"] = progress.Allocated.Count,
        };
        return Serialize(new
        {
            ok = true,
            online = true,
            baseClass = new { id = baseClass, name = ClassNameOf(player) },
            ascended = progress.Selection is not null,
            ascendancy,
            points = new { earned, spent, available = earned - spent },
            trials,
            choices,
            problem,
        });
    }

    /// <summary>Chooses an ascendancy for the base class. The game's rules apply, so an ascended character has to refund
    /// its nodes first; a fresh choice comes with the normal Labyrinth tier earned, which is the two points the game
    /// itself gives an ascended character.</summary>
    async Task<byte[]> AscendancySelect(Player player, string id)
    {
        AscendancyCatalog.Definition? chosen = Game.Ascendancies.Choices(BaseClassOf(player))
            .FirstOrDefault(d => d.Identity.Family == AscendancyFamily.Normal
                && (string.Equals(d.Identity.Id, id, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(d.Name, id, StringComparison.OrdinalIgnoreCase)));
        if (chosen is null) return Error($"这不是本职业的升华：{id}");
        if (player.Character.MainAscendancy.Selection is { } current && AscendancyCatalog.SameChoice(current, chosen.Identity))
            return Error($"已经是{chosen.Name}了");
        try
        {
            Game.SelectMainAscendancy(player, chosen);
        }
        catch (Exception e) when (e is AscendancyRuleException or PassiveProgressConflictException)
        {
            return Error("选择失败：" + e.Message);
        }
        int points = await Program.WorldOf(player).AwardAscendancyAsync(["normal"]);
        await ReloadForAscendancy(player, $"gm-bridge ascendancy {chosen.Name} chosen");
        return Serialize(new { ok = true, selected = chosen.Name, points });
    }

    /// <summary>
    /// Reverts the character to unascended: the ascendancy, its nodes and every earned tier are cleared, so the picker is
    /// open again. The client's budget shrinks by the ascendancy nodes' granted ordinary points, so the ordinary
    /// allocation is checked first instead of being silently trimmed.
    /// </summary>
    async Task<byte[]> AscendancyRevert(Player player)
    {
        AscendancyProgress current = player.Character.MainAscendancy;
        if (current.Selection is null && current.EarnedAwards.Count == 0 && current.Allocated.Count == 0)
            return Error("这个角色还没有升华，没有可回退的");
        var cleared = new AscendancyProgress();
        try
        {
            Game.ValidateOrdinaryPassives(player, player.Character.Passives, cleared);
        }
        catch (AscendancyRuleException e)
        {
            return Error("回退前要先把靠升华点数点出来的普通天赋退掉：" + e.Message);
        }
        AscendancyProgress next;
        try
        {
            next = CharacterSaves.ChangeMainAscendancy(Program.CharacterName(player), _ => cleared);
        }
        catch (PassiveProgressConflictException)
        {
            return Error("天赋进度已在别处改过：重新进一次角色再试");
        }
        player.Character.MainAscendancy = next;
        AscendancyPolicies.SelectionChanged(player);
        player.Character.SavedPassiveProgress = new(next, player.Character.Passives, player.Character.MasteryEffects,
            player.Character.RefundPoints);
        await Game.SendPassives(player);
        await ReloadForAscendancy(player, "gm-bridge ascendancy reverted");
        return Serialize(new { ok = true, note = "已回退：升华与升华点都清空了，可以重新选" });
    }

    /// <summary>Earns a Labyrinth tier (and the ones before it, as the game requires). Two points each.</summary>
    async Task<byte[]> AscendancyTrial(Player player, string tier)
    {
        if (player.Character.MainAscendancy.Selection is null)
            return Error("角色还没升华：先选一个升华职业，拿到点数才有意义");
        int at = Array.FindIndex(LabTiers, t => t.Key == tier);
        string[] keys = tier == "all"
            ? [.. LabTiers.Select(t => t.Key)]
            : at < 0 ? [] : [.. LabTiers.Take(at + 1).Select(t => t.Key)];
        if (keys.Length == 0) return Error($"未知的试炼：{tier}");
        int points = await Program.WorldOf(player).AwardAscendancyAsync(keys);
        return Serialize(new
        {
            ok = true,
            earned = keys.Length * 2,
            points,
            note = tier == "all" ? "四个试炼全部通过" : null,
        });
    }

    static byte BaseClassOf(Player player) => (byte)Game.SkillsFor(player).ClassFor(player.Character.ClassRow).IntegerId;

    /// <summary>The base class's name as the account list stores it ("Ranger"), for the page's Chinese mapping.</summary>
    static string? ClassNameOf(Player player)
    {
        try { return CharacterSaves.LookupCharacter(Program.CharacterName(player))?.Class.ToString(); }
        catch (Exception) { return null; }
    }

    /// <summary>Reloads the area the way the game does after a selection: the client builds the ascendancy tree again.</summary>
    async Task ReloadForAscendancy(Player player, string why)
    {
        try
        {
            await Game.ChangeArea(player, Game.AscendancyReload(player), why);
        }
        catch (Exception e)
        {
            mod?.Log($"gm-bridge 换升华后重载区域失败（存档已写，重新进一次区域即可）: {e.Message}");
        }
    }
}
