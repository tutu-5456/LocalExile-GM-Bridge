using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameServer.Core.Accounts;
using GameServer.Core.Protocol.Instance;
using GameServer.Storage;

namespace LocalExile.Mods.GmBridge;

/// <summary>
/// The offline half of the bag and hideout managers: what the page uses when there is no character in the game — the
/// character-select screen, reached by exactly the character that can't get past it (an item it was sent that the client
/// or the save can't take). Nothing here needs a <c>Player</c>: the rows are read and written in the save database
/// directly, so a save that can no longer be read is still listed and still clearable.
///
/// Writes are the mod's own: the character's bag rows (<c>items</c> where <c>inventory</c> is the main or the expanded
/// bag) or the account's hideout profile (the <c>game.account-hideout.v1</c> module data of its unqualified stash), never
/// the whole save. A character that is in the game is refused — its save lives in the Gateway's memory and the next
/// flush would write over anything written here — and so is an account with a character in the game for the hideout,
/// which is account-wide.
/// </summary>
public sealed partial class GmBridgeMod
{
    const string HideoutProfileKey = "game.account-hideout.v1";
    const string DisplayCasesKey = "game.hideout-display-cases.v1";

    // ---- the character directory (GET /api/offline/characters) -------------------------------------------------------

    /// <summary>Every character in the save database, with its account, level, league and whether it is in the game now.</summary>
    byte[] OfflineCharactersJson()
    {
        if (!Saves.IsOpen) return Error("存档库没打开：网关没在运行，离线清理要先起网关（角色可以不在线）");
        HashSet<string> online = OnlineCharacterNames();
        var store = new SqliteAccountStore(Saves.Db);
        var list = new JsonArray();
        foreach (Account account in store.Accounts())
            foreach (GameServer.Core.Accounts.Character c in store.CharactersOf(account.Id))
            {
                bool saved;
                try { saved = Saves.CharacterExperience(c.Name).Saved; }
                catch (Exception) { saved = true; }   // a row that can't be read is still a save: the page offers it and the clear says why
                list.Add(new JsonObject
                {
                    ["name"] = c.Name,
                    ["account"] = account.Name,
                    ["className"] = c.Class.ToString(),
                    ["level"] = c.Level,
                    ["league"] = c.League,
                    ["area"] = c.LastTown ?? c.AreaId,
                    ["lastPlayed"] = c.LastPlayedUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
                    ["hasSave"] = saved,
                    ["online"] = online.Contains(c.Name),
                });
            }
        return Serialize(new { ok = true, offline = true, characters = list });
    }

    // ---- one character's bag and hideout (GET /api/offline/character) -------------------------------------------------

    /// <summary>A character's bag rows and the hideout its account shares, read straight from the save database.</summary>
    byte[] OfflineCharacterJson(string name)
    {
        if (!Saves.IsOpen) return Error("存档库没打开：网关没在运行");
        name = name.Trim();
        if (name.Length == 0) return Error("要读哪个角色？（缺少 name）");
        if (new SqliteAccountStore(Saves.Db).FindCharacter(name) is not { } info)
            return Error($"账号列表里没有角色 {name}");
        long? save = OfflineSaveId(Saves.Db, info.Name);
        if (save is not { } id)
            return Serialize(new
            {
                ok = true,
                offline = true,
                name = info.Name,
                bag = new JsonObject { ["total"] = 0, ["rows"] = new JsonArray() },
                hideout = new JsonObject { ["ok"] = true, ["inHideout"] = false, ["note"] = "这个角色还没有存档行（还没进过游戏）。" },
                note = "这个角色还没有存档行。",
            });
        return Serialize(new
        {
            ok = true,
            offline = true,
            name = info.Name,
            account = AccountOf(info.Name),
            online = OnlineCharacterNames().Contains(info.Name),
            bag = OfflineBagJson(id),
            hideout = OfflineHideoutJson(info.Name),
        });
    }

    /// <summary>The bag as the database holds it: the row's placed items, each with the type the catalog knows.</summary>
    JsonObject OfflineBagJson(long save)
    {
        var rows = new JsonArray();
        int total = 0;
        foreach ((byte row, string key, string label) in BagRows)
        {
            var list = new JsonArray();
            using (var c = Saves.Db.Command(
                       "SELECT id, coalesce(x, 0), coalesce(y, 0), type, rarity, stack_size, " +
                       "coalesce(json_array_length(sockets), 0) FROM items " +
                       "WHERE character = $save AND inventory = $row AND role = 'placed' ORDER BY y, x, id",
                       ("$save", save), ("$row", (long)row)))
            using (var r = c.ExecuteReader())
                while (r.Read())
                    list.Add(BagItemJson((uint)r.GetInt64(0), row, (byte)r.GetInt64(1), (byte)r.GetInt64(2), (uint)r.GetInt64(3),
                        ((ItemRarity)r.GetInt64(4)).ToString().ToLowerInvariant(), (ushort)r.GetInt64(5), (int)r.GetInt64(6)));
            if (list.Count == 0) continue;
            rows.Add(new JsonObject { ["row"] = row, ["key"] = key, ["label"] = label, ["count"] = list.Count, ["items"] = list });
            total += list.Count;
        }
        return new JsonObject { ["total"] = total, ["rows"] = rows };
    }

    // ---- bag writes (POST /api/offline/bag_delete, /api/offline/bag_clear) --------------------------------------------

    /// <summary>Deletes one item out of a backpack row, socketed gems and all, in one transaction.</summary>
    byte[] OfflineBagDelete(string name, int row, uint itemId)
    {
        if (OfflineBlocked(name) is { } blocked) return blocked;
        if (row is < 0 or > byte.MaxValue || !IsBagRow((byte)row)) return Error($"未知的背包行 {row}");
        if (itemId == 0) return Error("要删哪件物品？（缺少物品 id）");
        if (OfflineSaveId(Saves.Db, name) is not { } save) return Error($"{name} 没有存档行（角色还没进过游戏）");
        int removed = Saves.Db.Atomically(() => DeleteBagItems(Saves.Db, save, (byte)row, itemId));
        if (removed == 0) return Error("这个角色的背包里没有这件物品（刷新看看）");
        return Serialize(new { ok = true, offline = true, removed, left = OfflineRowCount(save, (byte)row) });
    }

    /// <summary>Clears one backpack row, or both when <paramref name="row"/> is -1.</summary>
    byte[] OfflineBagClear(string name, int row)
    {
        if (OfflineBlocked(name) is { } blocked) return blocked;
        var rows = new List<byte>();
        if (row == -1) rows.AddRange(BagRows.Select(r => r.Row));
        else if (row is >= 0 and <= byte.MaxValue && IsBagRow((byte)row)) rows.Add((byte)row);
        else return Error($"未知的背包行 {row}");
        if (OfflineSaveId(Saves.Db, name) is not { } save) return Error($"{name} 没有存档行（角色还没进过游戏）");

        var cleared = new JsonObject();
        int total = 0;
        Saves.Db.Atomically(() =>
        {
            foreach (byte each in rows)
            {
                int removed = DeleteBagItems(Saves.Db, save, each, only: null);
                if (removed == 0) continue;
                cleared[each.ToString()] = removed;
                total += removed;
            }
            return 0;
        });
        if (total == 0) return Serialize(new { ok = true, offline = true, cleared, total, note = "背包本来就是空的" });
        return Serialize(new { ok = true, offline = true, cleared, total });
    }

    /// <summary>
    /// Deletes the placed items of one bag row and everything socketed inside them (<c>parent</c> chains included), with
    /// their mods and skin transfers, and returns how many items went. Only <paramref name="only"/> when it is given.
    /// </summary>
    static int DeleteBagItems(SaveDatabase db, long save, byte row, uint? only)
    {
        var ids = new List<long>();
        string inner = only is { } one
            ? "SELECT id FROM items WHERE character = $save AND inventory = $row AND role = 'placed' AND id = $only"
            : "SELECT id FROM items WHERE character = $save AND inventory = $row AND role = 'placed'";
        string sql = "WITH RECURSIVE doomed(id) AS (" + inner +
                     " UNION SELECT i.id FROM items i JOIN doomed d ON i.parent = d.id) SELECT id FROM doomed";
        using (var c = only is { } value
                   ? db.Command(sql, ("$save", save), ("$row", (long)row), ("$only", (long)value))
                   : db.Command(sql, ("$save", save), ("$row", (long)row)))
        using (var r = c.ExecuteReader())
            while (r.Read()) ids.Add(r.GetInt64(0));
        if (ids.Count == 0) return 0;
        string list = string.Join(",", ids);
        // item_mods and item_skin_transfers point at items: they go first, or the delete leaves rows nothing owns.
        using (var mods = db.Command($"DELETE FROM item_mods WHERE item IN ({list})")) mods.ExecuteNonQuery();
        using (var skins = db.Command($"DELETE FROM item_skin_transfers WHERE target IN ({list})")) skins.ExecuteNonQuery();
        using (var gone = db.Command($"DELETE FROM items WHERE id IN ({list})")) gone.ExecuteNonQuery();
        return ids.Count;
    }

    static int OfflineRowCount(long save, byte row)
    {
        using var c = Saves.Db.Command(
            "SELECT count(*) FROM items WHERE character = $save AND inventory = $row AND role = 'placed'",
            ("$save", save), ("$row", (long)row));
        return c.ExecuteScalar() is long n ? (int)n : 0;
    }

    // ---- hideout writes (POST /api/offline/hideout_delete, _clear, _reset) -------------------------------------------

    /// <summary>Deletes one custom decoration from the account's hideout profile.</summary>
    byte[] OfflineHideoutDelete(string name, string key)
    {
        if (OfflineBlocked(name) is { } blocked) return blocked;
        if (key.Length == 0) return Error("要拆哪一座建筑？（缺少 key）");
        int removed = 0;
        string? gone = null;
        byte[] result = OfflineHideoutEdit(name, (root, area) =>
        {
            if (root["Decorations"] is not JsonObject areas || areas[area] is not JsonArray list)
                return "这个藏身处里没有自建建筑";
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] is not JsonObject d || d["Key"]?.GetValue<string>() != key) continue;
                gone = DecorationName(d);
                list.RemoveAt(i);
                removed = 1;
                if (list.Count == 0) areas.Remove(area);
                return null;
            }
            return "藏身处存档里没有这座建筑（也许已经拆掉了，刷新看看）";
        });
        if (removed == 0) return result;
        return Serialize(new { ok = true, offline = true, deleted = new { key, name = gone }, removedObjects = 0,
            note = "场景里的那座要等你重新进藏身处时才消失。" });
    }

    /// <summary>Clears every custom decoration of the account's hideout (or, with <paramref name="resetPlacements"/>,
    /// puts the functional placements and the map device back where the template has them).</summary>
    byte[] OfflineHideoutClear(string name, bool resetPlacements)
    {
        if (OfflineBlocked(name) is { } blocked) return blocked;
        int decorations = 0;
        byte[] result = OfflineHideoutEdit(name, (root, area) =>
        {
            if (HoldsDisplayCaseItem(name, area)) return "藏身处里的展示柜还放着物品：先在游戏里把里面的物品取走，再清空建筑";
            if (root["Decorations"] is JsonObject decos && decos[area] is JsonArray list) decorations = list.Count;
            if (root["Decorations"] is JsonObject existing) existing.Remove(area);
            if (resetPlacements)
            {
                (root["Placements"] as JsonObject)?.Remove(area);
                (root["MapDevices"] as JsonObject)?.Remove(area);
            }
            return null;
        });
        if (!IsOk(result)) return result;
        return Serialize(new
        {
            ok = true,
            offline = true,
            decorations,
            removedObjects = 0,
            note = resetPlacements
                ? "装饰已收回，功能位与地图装置回到模板位置；核心设施要重新进一次藏身处才显示在新位置。"
                : "装饰已收回，功能位留在原地；要等你重新进藏身处时才消失。",
        });
    }

    /// <summary>
    /// Loads the character's account hideout profile, hands it to <paramref name="edit"/> and writes it back. Unknown
    /// fields are kept: the profile is edited as JSON, not re-serialized from a record this build knows.
    /// </summary>
    byte[] OfflineHideoutEdit(string name, Func<JsonObject, string, string?> edit)
    {
        if (!Saves.IsOpen) return Error("存档库没打开：网关没在运行");
        string? account = AccountOf(name);
        if (account is null) return Error($"找不到 {name} 的账号");
        if (AccountOnline(account))
            return Error($"账号 {account} 有角色正在游戏里：藏身处是账号共享的，先把角色退回角色选择界面再操作");
        AccountStash.Save? header = Saves.LoadStash(account);
        if (header?.ModuleData?.GetValueOrDefault(HideoutProfileKey) is not { } text)
            return Error($"账号 {account} 还没有藏身处存档（这个账号还没进过藏身处）");
        JsonObject root = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("藏身处存档读不出来");
        string area = root["Area"]?.GetValue<string>() ?? "";
        if (area.Length == 0) return Error("藏身处存档里没有当前区域");
        if (edit(root, area) is { } error) return Error(error);
        var module = new Dictionary<string, string>(header.ModuleData) { [HideoutProfileKey] = root.ToJsonString() };
        Saves.PutStash(account, header with { ModuleData = module });
        return Serialize(new { ok = true, offline = true, account });
    }

    /// <summary>The account's hideout as the offline page lists it: the current area's custom decorations.</summary>
    JsonObject OfflineHideoutJson(string name)
    {
        string? account = AccountOf(name);
        if (account is null)
            return new JsonObject { ["ok"] = true, ["inHideout"] = false, ["note"] = "账号列表里找不到这个角色的账号。" };
        AccountStash.Save? header = Saves.LoadStash(account);
        if (header?.ModuleData?.GetValueOrDefault(HideoutProfileKey) is not { } text)
            return new JsonObject { ["ok"] = true, ["inHideout"] = false, ["note"] = $"账号 {account} 还没有藏身处存档（这个账号还没进过藏身处）。" };
        JsonObject root = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("藏身处存档读不出来");
        string area = root["Area"]?.GetValue<string>() ?? "";
        var list = new JsonArray();
        if (root["Decorations"] is JsonObject areas && areas[area] is JsonArray decorations)
            foreach (JsonNode? node in decorations)
                if (node is JsonObject d)
                    list.Add(new JsonObject
                    {
                        ["key"] = d["Key"]?.GetValue<string>() ?? "",
                        ["hash"] = (uint)(d["Hash"]?.GetValue<long>() ?? 0),
                        ["name"] = DecorationName(d),
                        ["type"] = HideoutCatalog.DoodadByHash((uint)(d["Hash"]?.GetValue<long>() ?? 0))?.Type,
                        ["x"] = d["X"]?.GetValue<long>() ?? 0,
                        ["y"] = d["Y"]?.GetValue<long>() ?? 0,
                        ["degrees"] = Math.Round((d["Rotation"]?.GetValue<double>() ?? 0) * 180.0 / Math.PI, 1),
                        ["variation"] = d["Variation"]?.GetValue<long>() ?? 0,
                        ["mirrored"] = d["Mirrored"]?.GetValue<bool>() ?? false,
                        ["live"] = 0,
                    });
        int placements = 0;
        if (root["Placements"] is JsonObject stations && stations[area] is JsonObject here) placements = here.Count;
        return new JsonObject
        {
            ["ok"] = true,
            ["inHideout"] = true,
            ["offline"] = true,
            ["account"] = account,
            ["area"] = area,
            ["areaName"] = HideoutCatalog.ByAreaId(area)?.Name ?? area,
            ["count"] = list.Count,
            ["limit"] = Game.MaxHideoutDecorations,
            ["decorations"] = list,
            ["placements"] = placements,
            ["displayCaseHoldsItem"] = HoldsDisplayCaseItem(name, area),
            ["device"] = root["MapDevices"] is JsonObject devices && devices[area] is JsonObject device
                ? DecorationName(device) : null,
            ["note"] = $"藏身处是账号共享的（当前区域 {HideoutCatalog.ByAreaId(area)?.Name ?? area}）。离线改动要等你重新进藏身处时才在场景里生效。",
        };
    }

    /// <summary>Whether the account's league stash still holds items displayed in that hideout (they would be stranded
    /// by a clear that removed their cases).</summary>
    static bool HoldsDisplayCaseItem(string name, string area)
    {
        string? account = AccountOf(name);
        if (account is null) return false;
        string league = new SqliteAccountStore(Saves.Db).FindCharacter(name)?.League ?? "";
        foreach (string key in new[] { account, AccountStash.Key(account, league) })
        {
            string? text = Saves.LoadStash(key)?.ModuleData?.GetValueOrDefault(DisplayCasesKey);
            if (text is null) continue;
            try
            {
                if (JsonNode.Parse(text) is JsonObject cases && cases[area] is JsonObject held && held.Count > 0) return true;
            }
            catch (JsonException) { }
        }
        return false;
    }

    // ---- shared -------------------------------------------------------------------------------------------------------

    static string? AccountOf(string name) => CharacterSaves.AccountOf(name);

    static long? OfflineSaveId(SaveDatabase db, string name)
    {
        using var c = db.Command("SELECT id FROM character_saves WHERE name = $v AND deleted_utc IS NULL", ("$v", name));
        return c.ExecuteScalar() is long id ? id : null;
    }

    static HashSet<string> OnlineCharacterNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Player p in Program.InGame.Keys)
            if (!p.Closed && !p.LeavingArea) names.Add(Program.CharacterName(p));
        return names;
    }

    static bool AccountOnline(string account)
    {
        foreach (Player p in Program.InGame.Keys)
            if (!p.Closed && !p.LeavingArea && string.Equals(p.Character.Account, account, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    /// <summary>The refusal an offline write gets when that character (or its account, for the hideout) is in the game:
    /// the Gateway keeps its save in memory and would write over anything written here.</summary>
    byte[]? OfflineBlocked(string name)
    {
        if (!Saves.IsOpen) return Error("存档库没打开：网关没在运行");
        if (string.IsNullOrWhiteSpace(name)) return Error("要改哪个角色？（缺少 name）");
        if (OnlineCharacterNames().Contains(name)) return Error($"{name} 正在游戏里：先在在线页签操作，或者退回角色选择界面再来");
        if (Saves.TryGetCachedCharacter(name, out _))
            return Error($"{name} 的存档还在内存里（刚退出场景？）：先退回角色选择界面，刷新一下再试");
        return null;
    }

    static bool IsOk(byte[] response) => response.AsSpan().IndexOf("\"ok\":false"u8) < 0;

    /// <summary>A decoration's readable name from its stored record: the cosmetic's own name, else its type's leaf.</summary>
    static string DecorationName(JsonObject decoration)
    {
        string label = DoodadLabel((uint)(decoration["Hash"]?.GetValue<long>() ?? 0), out _);
        return label;
    }
}
