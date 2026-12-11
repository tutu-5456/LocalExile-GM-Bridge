using System.Buffers.Binary;
using System.Text.Json.Nodes;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.GmBridge;

/// <summary>
/// The bag manager and the hideout builder manager: list what a character carries / what stands in its hideout, delete
/// one thing or clear the lot.
///
/// A deleted bag item goes through the same call the game's own item handling uses (<see cref="PlayerInventories.Remove"/>,
/// <see cref="PlayerInventories.ClearRow"/>) and the client is told about it with S→C 0x00bf, so the item is gone from the
/// save and from the window at once; the next save (the same call) keeps it gone.
///
/// A deleted hideout decoration goes the same way: the account's hideout profile loses it
/// (<see cref="Game.RemoveAccountHideoutDecoration"/>), then every client standing in the area gets 0x02bd for the object
/// that decoration spawned, the decoration's in-use bit is cleared (0x0214) and collision is rebuilt (0x0161) — the same
/// four steps the in-game editor's Delete key takes, so the building disappears without leaving the hideout.
/// </summary>
public sealed partial class GmBridgeMod
{
    /// <summary>The character's backpack rows, in the order the page lists them. Anything else (equipment, stash, the
    /// cursor) is out of this tool's reach on purpose: those are edited by the equipment tab or not at all.</summary>
    static readonly (byte Row, string Key, string Label)[] BagRows =
    [
        (PlayerInventories.MainInventory, "main", "主背包"),
        (PlayerInventories.ExpandedInventory, "expanded", "扩展背包"),
    ];

    static bool IsBagRow(byte row) => row is PlayerInventories.MainInventory or PlayerInventories.ExpandedInventory;

    // ---- the bag ---------------------------------------------------------------------------------------------------

    /// <summary>The backpack's contents: one entry per item, with the name the page shows and the icon it loads.</summary>
    byte[] BagJson(Player player)
    {
        ItemCatalog items = Game.ItemsFor(player);
        PlayerInventories inventories = Game.ItemsOf(player);
        var rows = new JsonArray();
        int total = 0;
        foreach ((byte row, string key, string label) in BagRows)
        {
            IReadOnlyList<InventoryItem> held = inventories.Items(row);
            if (held.Count == 0) continue;
            var list = new JsonArray();
            foreach (InventoryItem slot in held)
                list.Add(BagItemJson(slot.Id, row, slot.X, slot.Y, slot.Item.TypeHash,
                    slot.Item.Rarity.ToString().ToLowerInvariant(), slot.Item.StackSize, slot.Item.Sockets.Count));
            rows.Add(new JsonObject { ["row"] = row, ["key"] = key, ["label"] = label, ["count"] = held.Count, ["items"] = list });
            total += held.Count;
        }
        return Serialize(new { ok = true, online = true, total, rows });
    }

    /// <summary>One bag entry, shaped as both the online page and the offline page list it: the id an action needs, the
    /// name in both languages, the rarity class the page colours it with, the icon it loads.</summary>
    JsonObject BagItemJson(uint id, byte row, byte x, byte y, uint typeHash, string rarity, ushort stack, int sockets)
    {
        ItemCatalog.BaseType? type = Program.Items.ByHash(typeHash);
        return new JsonObject
        {
            ["id"] = id,
            ["row"] = row,
            ["x"] = x,
            ["y"] = y,
            ["name"] = type?.Name ?? $"0x{typeHash:x8}",
            ["nameZh"] = type is null ? null : GmBridgeI18n.Current?.Item(type.Id, type.Name) ?? type.Name,
            ["rarity"] = rarity,
            ["stack"] = stack,
            ["icon"] = type is null ? "" : IconForBase(type.Id) ?? "",
            ["gems"] = sockets,
        };
    }

    /// <summary>Deletes one item out of a backpack row and tells the client (S→C 0x00bf, the removal id list).</summary>
    async Task<byte[]> BagDelete(Player player, byte row, uint itemId)
    {
        if (!IsBagRow(row)) return Error($"未知的背包行 {row}");
        if (itemId == 0) return Error("要删哪件物品？（缺少物品 id）");
        PlayerInventories inventories = Game.ItemsOf(player);
        InventoryItem? removed = null;
        await player.Frames.Run(async () =>
        {
            removed = inventories.Remove(row, itemId);
            if (removed is null) return;
            await Program.Send(player, InstanceItems.InventoryChange(
                    PlayerInventories.InventoryId(row), inventories.NextRevision(row), [removed.Id], []),
                $"0x00bf bag: delete item {removed.Id} from row {row}");
        });
        if (removed is not { } gone) return Error("背包里没有这件物品（也许在交易/出售窗口里，先把窗口关掉再试）");
        string name = Game.ItemsFor(player).ByHash(gone.Item.TypeHash)?.Name ?? $"0x{gone.Item.TypeHash:x8}";
        return Serialize(new { ok = true, deleted = new { id = gone.Id, name }, row, left = inventories.Items(row).Count });
    }

    /// <summary>Clears one row of the backpack, or every bag row when <paramref name="row"/> is -1.</summary>
    async Task<byte[]> BagClear(Player player, int row)
    {
        var rows = new List<byte>();
        if (row == -1) rows.AddRange(BagRows.Select(r => r.Row));
        else if (row is >= 0 and <= byte.MaxValue && IsBagRow((byte)row)) rows.Add((byte)row);
        else return Error($"未知的背包行 {row}");

        PlayerInventories inventories = Game.ItemsOf(player);
        var cleared = new JsonObject();
        int total = 0;
        bool busy = false;
        await player.Frames.Run(async () =>
        {
            foreach (byte each in rows)
            {
                IReadOnlyList<uint> ids = inventories.ClearRow(each);
                if (ids.Count == 0) continue;
                await Program.Send(player, InstanceItems.InventoryChange(
                        PlayerInventories.InventoryId(each), inventories.NextRevision(each), ids, []),
                    $"0x00bf bag: clear row {each} ({ids.Count} item(s))");
                cleared[each.ToString()] = ids.Count;
                total += ids.Count;
            }
            // A row left non-empty after ClearRow: something in it is offered to a vendor, and ClearRow refuses that row.
            busy = rows.Any(each => inventories.Items(each).Count > 0);
        });
        if (total == 0 && busy) return Error("有物品在交易/出售窗口里，先把窗口关掉再清空");
        if (total == 0) return Serialize(new { ok = true, cleared = new JsonObject(), total = 0, note = "背包本来就是空的" });
        return Serialize(new { ok = true, cleared, total, busy });
    }

    // ---- the hideout ------------------------------------------------------------------------------------------------

    /// <summary>The hideout this character stands in and the custom decorations saved for it (what can be deleted).</summary>
    byte[] HideoutJson(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is not { } hideout)
            return Serialize(new
            {
                ok = true,
                online = true,
                inHideout = false,
                area = player.Layout.Id,
                note = "当前不在藏身处：先在游戏里进入自己的藏身处，这里才有可管理的东西。",
            });

        string area = player.Layout.Id;
        IReadOnlyList<Game.SavedHideoutDecoration> saved = Game.AccountHideoutDecorations(player);

        // Object ids are per client, so the "live" id of a decoration is the one in the requesting client's editor list.
        var live = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach ((uint id, HideoutEditing.Entry entry) in player.HideoutEditor.All()) live[entry.Key] = id;

        var list = new JsonArray();
        foreach (Game.SavedHideoutDecoration deco in saved)
            list.Add(new JsonObject
            {
                ["key"] = deco.Key,
                ["hash"] = deco.Hash,
                ["name"] = DoodadLabel(deco.Hash, out string? type),
                ["type"] = type,
                ["x"] = deco.X,
                ["y"] = deco.Y,
                ["degrees"] = Math.Round(deco.Rotation * 180.0 / Math.PI, 1),
                ["variation"] = deco.Variation,
                ["mirrored"] = deco.Mirrored,
                ["live"] = live.TryGetValue(deco.Key, out uint id) ? id : 0,
            });

        (string AreaName, int Placements, int Decorations, int Statues, ushort? Music) summary = Game.HideoutLayoutSummary(player);
        Game.SavedHideoutDecoration? device = Game.AccountMapDevice(player);
        return Serialize(new
        {
            ok = true,
            online = true,
            inHideout = true,
            area,
            areaName = hideout.Name,
            hideoutRow = hideout.Row,
            limit = Game.MaxHideoutDecorations,
            count = saved.Count,
            decorations = list,
            placements = summary.Placements,
            statues = summary.Statues,
            displayCaseHoldsItem = Game.HideoutHasStoredDisplayCaseItems(player, area),
            device = device is null ? null : DoodadLabel(device.Hash, out _),
        });
    }

    /// <summary>Deletes one placed decoration: out of the save, then off every client standing here.</summary>
    async Task<byte[]> HideoutDelete(Player player, string key)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is not { } hideout) return Error("当前不在藏身处");
        if (key.Length == 0) return Error("要删哪一座建筑？（缺少 key）");
        string area = player.Layout.Id;
        Game.SavedHideoutDecoration? saved = Game.AccountHideoutDecorations(player).FirstOrDefault(d => d.Key == key);
        if (saved is null) return Error("藏身处存档里没有这座建筑（也许已经删掉了，刷新看看）");
        if (Game.DisplayCaseHasStoredItem(player, area, key))
            return Error("这个展示柜里还放着物品：先把里面的物品取走，再删这座建筑。");
        string name = DoodadLabel(saved.Hash, out _);
        bool gone = false;
        int removed = 0;
        // The rows above are the editor's own steps; they run in the area's frame like an editor packet does, so the
        // save write and the object removals cannot interleave with a frame the client is already reading.
        await player.Frames.Run(async () =>
        {
            gone = Game.RemoveAccountHideoutDecoration(player, area, key);
            if (gone) removed = await RemoveLiveDecorations(player, hideout, [key]);
        });
        if (!gone) return Error("删除失败：藏身处存档拒绝写入（展示柜里可能还放着物品）");
        return Serialize(new { ok = true, deleted = new { key, name }, removedObjects = removed });
    }

    /// <summary>Clears every custom decoration the hideout holds (the in-game editor's "reclaim all" mode: the stations
    /// keep their places, only the furniture placed on top is removed).</summary>
    async Task<byte[]> HideoutClear(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is not { } hideout) return Error("当前不在藏身处");
        string area = player.Layout.Id;
        if (Game.HideoutHasStoredDisplayCaseItems(player, area))
            return Error("藏身处里的展示柜还放着物品：先把里面的物品全部取走，再清空建筑。");
        string[] keys = [.. Game.AccountHideoutDecorations(player).Select(d => d.Key)];
        bool done = false;
        int removed = 0;
        // The save goes first: RemoveLiveDecorations reads the save back to decide which decoration hashes are still in
        // use, so clearing it first is what lets the last copy of a kind lose its in-use bit (0x0214).
        await player.Frames.Run(async () =>
        {
            done = Game.ClearAccountHideoutDecorations(player, area, resetPlacements: false);
            if (done) removed = await RemoveLiveDecorations(player, hideout, keys);
        });
        if (!done)
            return Error("清空失败：藏身处存档拒绝写入（展示柜里可能还放着物品）");
        return Serialize(new
        {
            ok = true,
            decorations = keys.Length,
            removedObjects = removed,
            note = keys.Length == 0 ? "藏身处里本来就没有自建建筑" : null,
        });
    }

    /// <summary>Resets the whole layout: decorations and the functional placements (stations, map device) go back to the
    /// template's. The stations are the server's own scene, so the client only shows them moved again after a re-entry.</summary>
    async Task<byte[]> HideoutReset(Player player)
    {
        if (HideoutCatalog.ByArea(player.Layout.Hash) is not { } hideout) return Error("当前不在藏身处");
        string area = player.Layout.Id;
        if (Game.HideoutHasStoredDisplayCaseItems(player, area))
            return Error("藏身处里的展示柜还放着物品：先把里面的物品全部取走，再重置布局。");
        string[] keys = [.. Game.AccountHideoutDecorations(player).Select(d => d.Key)];
        bool done = false;
        int removed = 0;
        await player.Frames.Run(async () =>
        {
            done = Game.ClearAccountHideoutDecorations(player, area, resetPlacements: true);
            if (done) removed = await RemoveLiveDecorations(player, hideout, keys);
        });
        if (!done) return Error("重置失败：藏身处存档拒绝写入");
        player.Furniture = null;
        return Serialize(new
        {
            ok = true,
            decorations = keys.Length,
            removedObjects = removed,
            note = "装饰已全部收回，功能位与地图装置回到模板位置。核心设施要等重新进一次藏身处才会显示在默认位置。",
        });
    }

    /// <summary>
    /// Takes the decorations' objects off the clients standing in the area and syncs the decoration books: every member
    /// unregisters the object, drops its collision blocker and its doodad row, gets S→C 0x02bd for it, the in-use
    /// decoration bits (0x0214) for hashes no longer used, and one collision rebuild (0x0161) at the end.
    /// </summary>
    async Task<int> RemoveLiveDecorations(Player player, HideoutCatalog.Hideout hideout, IReadOnlyList<string> keys)
    {
        if (keys.Count == 0) return 0;
        var byKey = new HashSet<string>(keys, StringComparer.Ordinal);
        Player[] members = [.. player.Frames.Players().Where(p => !p.Closed && !p.LeavingArea).Append(player).Distinct()];
        int removed = 0;
        var hashes = new HashSet<uint>();
        bool anyLeft = false;
        foreach (Player member in members)
        {
            var gone = new List<(uint Id, string Key, uint Hash)>();
            foreach ((uint id, HideoutEditing.Entry entry) in member.HideoutEditor.All())
                if (byKey.Contains(entry.Key))
                    gone.Add((id, entry.Key, member.HideoutDoodads.TryGetValue(id, out HideoutCatalog.Doodad? doodad) ? doodad.Hash : 0));
            foreach ((uint id, string key, uint hash) in gone)
            {
                if (hash != 0) hashes.Add(hash);
                member.HideoutEditor.Unregister(id);
                member.RemoveBlocker(id);
                lock (member.HideoutDoodads) member.HideoutDoodads.Remove(id);
                await Game.SendWorldRemoval(member, id, $"0x02bd gm-bridge remove hideout decoration {key} (0x{id:x})");
                if (member == player) removed++;
            }
            if (member.HideoutEditor.All().Any(o => byKey.Contains(o.Entry.Key))) anyLeft = true;
        }
        if (anyLeft)
            mod.Log("gm-bridge 藏身处：有装饰对象没能从场景里找到（可能还没生成），存档已经改了，重新进一次藏身处即可对齐。");

        // Only hashes the hideout no longer uses lose their in-use bit (two trees of the same type: one stays lit).
        var stillUsed = new HashSet<uint>(Game.AccountHideoutDecorations(player).Select(d => d.Hash));
        uint[] records = [.. hashes.Where(h => !stillUsed.Contains(h)).Select(h => Game.Mtx is { } mtx ? mtx.ByHash(h)?.Id ?? 0u : 0u)
            .Where(id => id != 0).Distinct()];
        if (records.Length > 0 && hideout.Row is >= 0 and <= ushort.MaxValue)
        {
            byte[] packet = InstanceHideoutEditing.InUseDecorations((ushort)hideout.Row, false, records);
            foreach (Player member in members)
                await Program.Send(member, packet, $"0x0214 hideout {hideout.Row} {records.Length} decoration(s) no longer in use");
        }

        foreach (Player member in members)
        {
            // 0x0161 has to run after this frame's 0x02bd records: stamp its world-order key as Last, as the editor does.
            byte[] packet = InstanceHideoutEditing.RebuildCollision();
            BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(6), uint.MaxValue);
            await Game.SendOwnWorldRecord(member, packet, "0x0161 rebuild hideout collision after gm-bridge removal");
        }
        return removed;
    }

    /// <summary>A decoration's readable name: the cosmetic's own name when the record exists, else its object type's
    /// leaf ("HideoutStockpile3" → "Stockpile3"), else the hash.</summary>
    static string DoodadLabel(uint hash, out string? type)
    {
        type = HideoutCatalog.DoodadByHash(hash)?.Type;
        if (Game.Mtx is { } mtx && mtx.ByHash(hash) is { Name.Length: > 0 } record) return record.Name;
        if (type is not { Length: > 0 }) return $"0x{hash:x8}";
        string leaf = type[(type.LastIndexOf('/') + 1)..];
        if (leaf.Length > 7 && leaf.StartsWith("Hideout", StringComparison.Ordinal)) leaf = leaf[7..];
        var text = new System.Text.StringBuilder(leaf.Length + 8);
        for (int i = 0; i < leaf.Length; i++)
        {
            char c = leaf[i];
            if (c is '_' or '-') { text.Append(' '); continue; }
            if (i > 0 && char.IsUpper(c) && char.IsLower(leaf[i - 1])) text.Append(' ');
            text.Append(c);
        }
        string label = text.ToString().Trim();
        return label.Length == 0 ? $"0x{hash:x8}" : label;
    }
}
