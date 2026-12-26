using System.Text.Json;
using System.Text.Json.Nodes;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.GmBridge;

/// <summary>
/// Personal stash page manager (backpack page): list the account stash's visible pages, add a page of a chosen
/// StashType, and remove a page (with everything in it). Adding goes through <see cref="AccountStash.AddTabs"/>, the
/// same call the challenge stashes use; removing goes through <see cref="AccountStash.RemoveTab"/>, which hides the
/// page and clears its items. The client's tab list is re-sent (0x0136) right after either change.
/// </summary>
public sealed partial class GmBridgeMod
{
    /// <summary>The page types this tool can add: StashType id, label key, Chinese and English labels, and its tab colour.</summary>
    static readonly (byte Type, string Key, string Zh, string En, byte R, byte G, byte B)[] StashAddTypes =
    [
        (0, "NormalStash", "普通仓库", "Normal Stash", 0x7c, 0x54, 0x36),
        (1, "PremiumStash", "高级仓库", "Premium Stash", 0x2c, 0x6e, 0xc8),
        (2, "TradeStash", "交易仓库", "Trade Stash", 0xb4, 0x8c, 0x3c),
        (3, "CurrencyStash", "通货仓库", "Currency Stash", 0xd2, 0xb4, 0x28),
        (4, "UniqueStash", "传奇仓库", "Unique Stash", 0xaf, 0x60, 0x25),
        (5, "MapStash", "地图仓库", "Map Stash", 0x50, 0x82, 0xb4),
        (6, "DivinationCardStash", "命运卡仓库", "Divination Card Stash", 0x3c, 0x78, 0xc8),
        (7, "QuadStash", "大仓库（四倍）", "Quad Stash", 0x8a, 0x2b, 0xe2),
        (8, "EssenceStash", "精华仓库", "Essence Stash", 0x3c, 0xb4, 0x50),
        (9, "FragmentStash", "碎片仓库", "Fragment Stash", 0xa0, 0x3c, 0x3c),
        (12, "DelveStash", "地心仓库", "Delve Stash", 0x8c, 0x64, 0x3c),
        (13, "BlightStash", "菌潮仓库", "Blight Stash", 0x5a, 0xa0, 0x3c),
        (14, "UltimatumStash", "试炼仓库", "Ultimatum Stash", 0xb4, 0x8c, 0x3c),
        (15, "DeliriumStash", "谵妄仓库", "Delirium Stash", 0x78, 0x78, 0x78),
        (17, "FlaskStash", "药剂仓库", "Flask Stash", 0xb4, 0x28, 0x28),
        (18, "GemStash", "宝石仓库", "Gem Stash", 0x28, 0xa0, 0x78),
        (22, "BreachStash", "裂隙仓库", "Breach Stash", 0x8c, 0x3c, 0xb4),
    ];

    readonly object _stashTabsLock = new();

    static List<object> StashTabTypesJson()
    {
        var list = new List<object>(StashAddTypes.Length);
        foreach (var t in StashAddTypes)
            list.Add(new { id = (int)t.Type, key = t.Key, name = t.Zh, zh = t.Zh, en = t.En });
        return list;
    }

    static List<object> StashTabsListJson(AccountStash stash)
    {
        var tabs = new List<object>();
        int count = stash.Count;
        for (int t = 0; t < count; t++)
        {
            if (!stash.IsShownTab(t)) continue;
            byte? typeId = stash.TabType(t);
            var (_, items) = stash.Inventory(t);
            tabs.Add(new
            {
                index = t,
                name = stash.NameOf(t),
                type = stash.TypeOf(t),
                typeId = typeId is byte b ? (int)b : -1,
                items = items.Count,
            });
        }
        return tabs;
    }

    /// <summary>POST /api/stash_tabs: {"action":"add","type":N,"name":"前缀"} 或 {"action":"remove","tab":N}。</summary>
    async Task<byte[]> StashTabsControl(Player player, Dictionary<string, JsonElement> fields)
    {
        string action = StringOf(fields, "action").Trim().ToLowerInvariant();
        if (action is "add" or "create" or "new")
            return await StashTabAdd(player, IntOf(fields, "type"), StringOf(fields, "name"));
        if (action is "remove" or "del" or "delete" or "rm")
        {
            int tab = IntOf(fields, "tab");
            if (!fields.ContainsKey("tab")) tab = IntOf(fields, "index");
            return await StashTabRemove(player, tab);
        }
        return Error($"未知操作 {action}");
    }

    /// <summary>GET /api/stash_tabs: the account's personal stash pages and the page types that can be added.</summary>
    byte[] StashTabsJson(Player player)
    {
        AccountStash stash = Game.PersonalStashOf(player);
        List<object> tabs = StashTabsListJson(stash);
        return Serialize(new
        {
            ok = true,
            online = true,
            count = tabs.Count,
            maxTabs = ushort.MaxValue,
            tabs,
            types = StashTabTypesJson(),
        });
    }

    /// <summary>POST /api/stash_tabs {"action":"add","type":N,"name":"前缀"}: adds one page of the chosen StashType.</summary>
    async Task<byte[]> StashTabAdd(Player player, int type, string name)
    {
        var spec = StashAddTypes.FirstOrDefault(t => t.Type == type);
        if (spec.Key is null)
            return Error($"不支持的仓库类型 {type}（可用：{string.Join("、", StashAddTypes.Select(t => $"{t.Zh}={t.Type}"))}）");
        string prefix = (name ?? "").Trim();
        if (prefix.Length == 0) prefix = spec.Zh;
        if (prefix.Length > 40) prefix = prefix[..40];
        int index = -1;
        string error = "";
        try
        {
            await player.Frames.Run(async () =>
            {
                lock (_stashTabsLock)
                {
                    AccountStash stash = Game.PersonalStashOf(player);
                    IReadOnlyList<int> added = stash.AddTabs(spec.Type, 1, prefix, spec.R, spec.G, spec.B);
                    if (added.Count == 0) return;
                    index = added[0];
                }
                try { await Game.SendTabListAgain(player, InstanceStash.Personal); }
                catch (Exception e) { mod?.Log("新建仓库页后同步仓库列表失败: " + e.Message); }
            });
        }
        catch (Exception e) { error = e.Message; }
        if (index < 0) return Error("添加仓库页失败" + (error.Length > 0 ? "：" + error : ""));
        AccountStash now = Game.PersonalStashOf(player);
        string created = now.NameOf(index);
        string message = $"已添加仓库页「{created}」（{spec.Zh}）。若客户端仓库面板未立刻刷新，关闭重开一次仓库即可看到。";
        mod?.Log($"gm-bridge 仓库管理：{player.Character?.Name} 添加仓库页 {created}（{spec.Key}，tab {index}）");
        return Serialize(new
        {
            ok = true,
            added = new { index, name = created, type = spec.Key, typeId = (int)spec.Type },
            message,
            tabs = StashTabsListJson(now),
            types = StashTabTypesJson(),
        });
    }

    /// <summary>POST /api/stash_tabs {"action":"remove","tab":N}: removes a visible page together with its items.</summary>
    async Task<byte[]> StashTabRemove(Player player, int tab)
    {
        if (tab < 0) return Error("缺少要删除的仓库页编号（tab）");
        string removedName = "";
        int? removedItems = null;
        string error = "";
        try
        {
            await player.Frames.Run(async () =>
            {
                lock (_stashTabsLock)
                {
                    AccountStash stash = Game.PersonalStashOf(player);
                    if (!stash.IsShownTab(tab)) return;
                    removedName = stash.NameOf(tab);
                    removedItems = stash.RemoveTab(tab);
                }
                if (removedItems is not null)
                {
                    try { await Game.SendTabListAgain(player, InstanceStash.Personal); }
                    catch (Exception e) { mod?.Log("删除仓库页后同步仓库列表失败: " + e.Message); }
                }
            });
        }
        catch (Exception e) { error = e.Message; }
        if (error.Length > 0) return Error("删除仓库页失败：" + error);
        if (removedItems is null) return Error("没有找到这个仓库页（可能已经删除，刷新看看）");
        AccountStash now = Game.PersonalStashOf(player);
        string message = removedItems.Value > 0
            ? $"已删除仓库页「{removedName}」及页内 {removedItems.Value} 件物品。"
            : $"已删除仓库页「{removedName}」。";
        mod?.Log($"gm-bridge 仓库管理：{player.Character?.Name} 删除仓库页 {removedName}（tab {tab}，{removedItems.Value} 件物品）");
        return Serialize(new
        {
            ok = true,
            removed = new { index = tab, name = removedName, items = removedItems.Value },
            message,
            tabs = StashTabsListJson(now),
            types = StashTabTypesJson(),
        });
    }
}
