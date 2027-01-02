using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using GameServer.Modding;

namespace LocalExile.Mods.GmBridge;

/// <summary>
/// A loopback JSON API over the character editor, plus the single-file page it serves at
/// <c>http://127.0.0.1:6125/</c>. It is the "outside" half of the editor: the page is one HTML file, so it can be opened
/// from disk as well as from this listener, and every write goes through the same code the in-game overlay uses —
/// stats through <see cref="GameEvents.Stats"/>, level/gold/refund through <see cref="IPlayerWorld"/>, extra passive and
/// Atlas points through the saved fields and the 0x33/0x3d packets the client redraws its trees from.
///
/// Nothing is exposed to the network: the listener is bound to 127.0.0.1, a request whose Host header is not this
/// listener is refused (DNS rebinding), and <c>allowEdits</c> in settings.json turns every write off while keeping the
/// state readable.
/// </summary>
public sealed partial class GmBridgeMod : IMod, IDisposable
{
    const string Version = "1.39.1";
    const string PageFile = "gm-bridge.html";

    sealed record Choices(int Port, bool AllowEdits, bool Snapshot, int SnapshotMinutes, int SnapshotKeep);

    static Choices Clamp(Choices c) => c with
    {
        Port = Math.Clamp(c.Port, 1024, 65535),
        SnapshotMinutes = Math.Clamp(c.SnapshotMinutes, 0, 240),
        SnapshotKeep = Math.Clamp(c.SnapshotKeep, 1, 100),
    };

    /// <summary>
    /// One editable stat: <paramref name="SourceId"/> is the raw <c>Stats.dat</c> input row the pools and the stat graph
    /// are built from, <paramref name="ReadId"/> the final row the character panel shows it as. See
    /// <see cref="OnStatSources"/> for why the input row and not the final one.
    /// </summary>
    sealed record StatDef(uint SourceId, uint ReadId, string Label, string Note, int Min, int Max);

    /// <summary>
    /// The stats the page can add. Every <see cref="StatDef.SourceId"/> is a raw input row the server's own pool build
    /// reads (Progression.PassiveBonus, checked against Data/Stat.g.cs), not a derived/panel row: the panel's life, mana,
    /// armour, movement, attributes, block and attack speed are all <em>computed from the pools</em>, and
    /// <c>PlayerStatStep.ClassAttributes</c> overwrites those rows afterwards, so a late injection on them is discarded
    /// (this is why 1.1.0's life mana armour movement and attributes did nothing). Injecting the input row instead makes
    /// the pools and the graph both grow from it.
    /// </summary>
    static readonly Dictionary<string, StatDef> Catalog = new(StringComparer.OrdinalIgnoreCase)
    {
        ["life_regen"] = new(Stat.LifeRegenerationRatePerMinutePct, Stat.LifeRegenerationRatePerMinutePct,
            "生命回复", "每分钟回复的最大生命百分比", 0, 100000),
        ["mana_regen"] = new(Stat.ManaRegenerationRatePerMinutePct, Stat.ManaRegenerationRatePerMinutePct,
            "魔力回复", "每分钟回复的最大魔力百分比", 0, 100000),
        ["max_power_charges"] = new(Stat.MaxPowerCharges, Stat.MaxPowerCharges, "暴击球上限", "额外可拥有的暴击球数量", 0, 50),
        ["max_frenzy_charges"] = new(Stat.MaxFrenzyCharges, Stat.MaxFrenzyCharges, "狂怒球上限", "额外可拥有的狂怒球数量", 0, 50),
        ["max_endurance_charges"] = new(Stat.MaxEnduranceCharges, Stat.MaxEnduranceCharges, "耐力球上限", "额外可拥有的耐力球数量", 0, 50),
        ["crit_chance"] = new(Stat.CriticalStrikeChancePlusPct, Stat.CriticalStrikeChancePlusPct,
            "暴击率", "暴击率 +%（提高，会进面板与攻击/法术）", 0, 1000),
        ["armour"] = new(Stat.BasePhysicalDamageReductionRating, Stat.PhysicalDamageReductionRating,
            "护甲", "护甲值 +N（直接加平值，不是百分比）", 0, 1000000),
        ["block"] = new(Stat.AdditionalBlockPct, Stat.AttackBlockPct, "攻击格挡", "攻击格挡率 +%（上限 75）", 0, 75),
        ["spell_block"] = new(Stat.AdditionalSpellBlockPct, Stat.SpellBlockPct, "法术格挡", "法术格挡率 +%（上限 75）", 0, 75),
        ["experience"] = new(Stat.ExperienceGainPlusPct, Stat.ExperienceGainPlusPct, "经验倍率", "获得经验 +%", 0, 10000),
        ["gold"] = new(Stat.ItemFoundGoldPlusPct, Stat.ItemFoundGoldPlusPct, "金币倍率", "获得金币 +%", 0, 10000),
        ["max_life"] = new(Stat.BaseMaximumLife, Stat.MaximumLife, "生命上限", "生命值 +N（直接加，力量加成一并重算）", 0, 100000),
        ["max_mana"] = new(Stat.BaseMaximumMana, Stat.MaximumMana, "魔力上限", "魔力值 +N（直接加）", 0, 100000),
        ["attack_speed"] = new(Stat.AttackSpeedPlusPct, Stat.MainHandAttackSpeedPlusPct, "攻击速度", "攻击速度 +%", 0, 500),
        ["cast_speed"] = new(Stat.CastSpeedPlusPct, Stat.CastSpeedPlusPct, "施法速度", "施法速度 +%", 0, 500),
        ["movement"] = new(Stat.BaseMovementVelocityPlusPct, Stat.MovementVelocityPlusPct, "移动速度", "移动速度 +%", 0, 500),
        ["item_quantity"] = new(Stat.BaseKilledMonsterDroppedItemQuantityPlusPct, Stat.BaseKilledMonsterDroppedItemQuantityPlusPct,
            "掉落数量", "击杀掉落数量 +%", 0, 1000),
        ["item_rarity"] = new(Stat.BaseKilledMonsterDroppedItemRarityPlusPct, Stat.BaseKilledMonsterDroppedItemRarityPlusPct,
            "掉落稀有度", "击杀掉落稀有度 +%", 0, 2000),
    };

    static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Every endpoint that changes something. Each one runs the fuse (a save snapshot) before it writes.</summary>
    static readonly HashSet<string> Writes = new(StringComparer.Ordinal)
    {
        "/api/stat", "/api/level", "/api/gold", "/api/refund", "/api/passive", "/api/atlas", "/api/reset",
        "/api/equip_set", "/api/item_give", "/api/jewel_send", "/api/run_command",
        "/api/bag_delete", "/api/bag_clear", "/api/stash_tabs",
        "/api/hideout_delete", "/api/hideout_clear", "/api/hideout_reset",
        "/api/ascendancy_select", "/api/ascendancy_revert", "/api/ascendancy_trial",
        "/api/buff_apply", "/api/buff_apply_many", "/api/buff_clear",
    };

    readonly ConcurrentDictionary<string, int> _values = new(StringComparer.OrdinalIgnoreCase);
    readonly List<IDisposable> _subscriptions = [];

    IModContext mod = null!;
    Choices choices = new(6125, true, true, 10, 10);
    CancellationTokenSource? _stopping;
    TcpListener? _listener;
    string? _folder;

    // The fuse: one snapshot serves every write in the window, so a run of small edits writes one folder, not twenty.
    readonly Lock _snapshotLock = new();
    DateTime _snapshotAt = DateTime.MinValue;
    string _snapshotStamp = "";
    long _snapshotBytes;
    string _snapshotError = "";

    int Port => choices.Port;

    // ---- lifecycle -------------------------------------------------------------------------------------------------

    /// <inheritdoc/>
    public void Load(IModContext context)
    {
        mod = context;
        _folder = context.Folder;
        GmBridgeI18n.Load(_folder);
        choices = Clamp(context.Settings<Choices>());

        _subscriptions.Add(GameEvents.PlayerStatSources.Add(context.Manifest.Id, (_, sources) =>
        {
            Inject(sources);
            return sources;
        }));
        _subscriptions.Add(GameEvents.MonsterHitDealt.Add(context.Manifest.Id, RecordDummyHit));
        _subscriptions.Add(GameEvents.MonsterDamageOverTime.Add(context.Manifest.Id, RecordDummyDamageOverTime));
        // The real-time DPS overlay tracks every player's damage separately from the dummy sessions above.
        _subscriptions.Add(GameEvents.MonsterHitDealt.Add(context.Manifest.Id, RecordDpsHit));
        _subscriptions.Add(GameEvents.MonsterDamageOverTime.Add(context.Manifest.Id, RecordDpsDot));
        _subscriptions.Add(GameEvents.PlayerStatSources.Add(context.Manifest.Id, (player, sources) =>
        {
            AddGmBuffStats(player, sources);
            return sources;
        }));
        _subscriptions.Add(GameEvents.PlayerLeaving.Add(context.Manifest.Id, (player, reason) =>
        {
            _damageSessions.TryRemove(player, out _);
            _autoCasts.TryRemove(player, out _);
            ClearDpsFor(player);
            ClearGmBuffsFor(player);
            return Task.CompletedTask;
        }));
        // Buffs the GM tool gave are kept per character and applied again when the character enters any area.
        _subscriptions.Add(GameEvents.ClientReady.Add(context.Manifest.Id, ReapplySelectedBuffs));

        // 无所遁形（Impossible Escape）：3.29「近卫」的传奇翠绿珠宝，客户端有名字词条与图标，世界数据却没有它的行，
        // 于是它既不进传奇池、工具也不能按名字发。这里注册一条运行时定义补上：只有一条半径 mod（范围 800）、
        // 已腐化、仅限 1。overlay 随模组卸载自动撤销，也不改掉落池。
        _subscriptions.Add(UniqueCatalog.RegisterOverlay(context.Manifest.Id, new UniqueCatalog.Definition(
            "Impossible Escape", "Metadata/Items/Jewels/JewelDex", ["JewelEffectBaseRadiusUnique__1"],
            ItemLevel: 86, Corrupted: true,
            Ranges: [new UniqueCatalog.RollRange("JewelEffectBaseRadiusUnique__1", 0, 800, 800)],
            JewelLimit: 1)));
        InitChallenge(context);
        LoadSaved();
        LoadBuffSelections();
        LoadDpsSettings();
        // Build the buff catalog off the gateway thread so the first EnsureGmSynced in a stat rebuild does not pay
        // for reading BuffDefinitions itself.
        _ = Task.Run(() => { try { BuffCatalog(); } catch (Exception e) { mod?.Log("预热 buff 目录失败：" + e.Message); } });

        _stopping = new CancellationTokenSource();
        var listener = new TcpListener(IPAddress.Loopback, Port);
        try { listener.Start(); }
        catch (SocketException e)
        {
            context.Log($"cannot listen on 127.0.0.1:{Port}: {e.Message}");
            return;
        }
        _listener = listener;
        var stopping = _stopping.Token;
        _ = Task.Run(() => Serve(listener, stopping));

        context.Log($"GM 桥已就绪：http://127.0.0.1:{Port}/ （{Catalog.Count} 项属性，写入{(choices.AllowEdits ? "开启" : "关闭")}）。");
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        StopAllChallenges();
        StopAllAutoCasts();
        _stopping?.Cancel();
        _stopping = null;
        _damageSessions.Clear();
        _dpsBursts.Clear();
        _gmBuffs.Clear();
        _gmSyncedArea.Clear();
        _listener?.Stop();
        _listener = null;
        lock (_iconPackLock)
        {
            _iconPack?.Dispose();
            _iconPack = null;
            _iconCache.Clear();
        }
        foreach (IDisposable sub in _subscriptions) sub.Dispose();
        _subscriptions.Clear();
    }

    /// <summary>
    /// Adds the page's values to the <em>raw</em> stat sources of an online player, before the pools and the stat graph
    /// are built from them. <c>GameEvents.Stats</c> was the wrong place: it runs after the pools are made and
    /// <c>PlayerStatStep.ClassAttributes</c> replaces the panel rows (life, mana, armour, movement speed, the three
    /// attributes) with the pool values, so those edits were thrown away. A source edit is seen by
    /// <c>PlayerStatStep.Sources</c> (<c>stats[k] = v</c> over every source) and by <c>Progression.PassiveBonus</c>, so
    /// the graph and the pools both carry it.
    /// </summary>
    void Inject(Dictionary<uint, int> sources)
    {
        foreach ((string key, int value) in _values)
        {
            if (value == 0) continue;
            if (!Catalog.TryGetValue(key, out StatDef? def)) continue;
            long sum = (long)sources.GetValueOrDefault(def.SourceId) + value;
            sources[def.SourceId] = (int)Math.Clamp(sum, int.MinValue, int.MaxValue);
        }
    }

    // ---- the editor's own state ------------------------------------------------------------------------------------

    string StatePath => Path.Combine(_folder ?? "", "editor-state.json");

    /// <summary>The injections are held in the process; this file lets them survive a restart (the page restores them
    /// for the next session, so the same numbers apply without retyping).</summary>
    void LoadSaved()
    {
        try
        {
            if (!File.Exists(StatePath)) return;
            var saved = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(StatePath));
            if (saved is null) return;
            foreach ((string key, int value) in saved)
                if (value != 0 && Catalog.ContainsKey(key)) _values[key] = value;
            if (_values.Count > 0) mod.Log($"已恢复上次的属性注入：{_values.Count} 项。");
        }
        catch (Exception e) { mod.Log("读取 editor-state.json 失败：" + e.Message); }
    }

    void SaveValues()
    {
        try
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach ((string key, int value) in _values) if (value != 0) map[key] = value;
            File.WriteAllText(StatePath, JsonSerializer.Serialize(map, JsonOptions));
        }
        catch (Exception e) { mod.Log("写 editor-state.json 失败：" + e.Message); }
    }

    // ---- snapshots (the fuse, in this mod) -------------------------------------------------------------------------

    /// <summary>What a write's snapshot did: <c>off</c> (settings), <c>reused</c> (the window's snapshot still serves),
    /// <c>fresh</c> (taken now), <c>failed</c> (taken and failed; the write runs anyway).</summary>
    sealed record SnapshotOutcome(string Kind, string Stamp, string Error);

    /// <summary>
    /// Takes a snapshot if this write needs one. <c>snapshotMinutes</c> is how long one snapshot serves the writes after
    /// it (0: every write gets its own); a failed snapshot never blocks the write.
    /// </summary>
    SnapshotOutcome SnapshotBeforeWrite()
    {
        if (!choices.Snapshot) return new SnapshotOutcome("off", "", "");
        lock (_snapshotLock)
        {
            if (choices.SnapshotMinutes > 0 && _snapshotStamp.Length > 0
                && DateTime.UtcNow - _snapshotAt <= TimeSpan.FromMinutes(choices.SnapshotMinutes))
                return new SnapshotOutcome("reused", _snapshotStamp, "");
            GmSnapshots.Taken taken = GmSnapshots.Take(choices.SnapshotKeep);
            if (taken.Ok)
            {
                _snapshotAt = DateTime.UtcNow;
                _snapshotStamp = taken.Stamp;
                _snapshotBytes = taken.Bytes;
                _snapshotError = "";
                return new SnapshotOutcome("fresh", taken.Stamp, "");
            }
            _snapshotError = taken.Error;
            mod.Log("快照失败：" + taken.Error);
            return new SnapshotOutcome("failed", "", taken.Error);
        }
    }

    /// <summary>Adds the snapshot outcome to a write's JSON, so the page can say one was taken (or that it failed)
    /// without polling for it.</summary>
    static byte[] WithSnapshot(byte[] response, SnapshotOutcome outcome)
    {
        if (outcome.Kind is "off" or "reused" && outcome.Error.Length == 0) return response;
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(response);
            if (node is not System.Text.Json.Nodes.JsonObject obj) return response;
            obj["snapshot"] = outcome.Kind;
            if (outcome.Stamp.Length > 0) obj["snapshotStamp"] = outcome.Stamp;
            if (outcome.Error.Length > 0) obj["snapshotError"] = outcome.Error;
            return Serialize(obj);
        }
        catch (JsonException)
        {
            return response;
        }
    }

    byte[] SnapshotTake()
    {
        lock (_snapshotLock)
        {
            GmSnapshots.Taken taken = GmSnapshots.Take(choices.SnapshotKeep);
            if (taken.Ok)
            {
                _snapshotAt = DateTime.UtcNow;
                _snapshotStamp = taken.Stamp;
                _snapshotBytes = taken.Bytes;
                _snapshotError = "";
            }
            else _snapshotError = taken.Error;
            return Serialize(new
            {
                ok = taken.Ok,
                error = taken.Ok ? null : taken.Error,
                stamp = taken.Stamp,
                bytes = taken.Bytes,
                seconds = Math.Round(taken.Seconds, 2),
                folder = GmSnapshots.Folder(),
                keep = choices.SnapshotKeep,
            });
        }
    }

    byte[] SnapshotDelete(string stamp)
    {
        string error = GmSnapshots.Delete(stamp);
        if (error.Length == 0 && stamp == _snapshotStamp)
        {
            _snapshotStamp = "";
            _snapshotAt = DateTime.MinValue;
            _snapshotBytes = 0;
        }
        return error.Length == 0 ? Serialize(new { ok = true, deleted = stamp }) : Error(error);
    }

    /// <summary>The fuse's state, for the page's maintenance card and the write responses.</summary>
    object SnapshotState() => new
    {
        on = choices.Snapshot,
        everyMinutes = choices.SnapshotMinutes,
        keep = choices.SnapshotKeep,
        folder = GmSnapshots.Folder(),
        stamp = _snapshotStamp.Length > 0 ? _snapshotStamp : null,
        age = _snapshotStamp.Length > 0 ? Math.Round((DateTime.UtcNow - _snapshotAt).TotalSeconds, 1) : -1.0,
        bytes = _snapshotStamp.Length > 0 ? _snapshotBytes : 0,
        error = _snapshotError.Length > 0 ? _snapshotError : null,
    };

    byte[] SnapshotsJson() => Serialize(new
    {
        ok = true,
        snapshot = SnapshotState(),
        entries = GmSnapshots.List().Select(e => new { stamp = e.Stamp, taken = e.Taken, bytes = e.Bytes, files = e.Files }),
    });

    // ---- HTTP ------------------------------------------------------------------------------------------------------

    async Task Serve(TcpListener listener, CancellationToken cancelled)
    {
        Console.WriteLine($"[gm-bridge] the editor page is at http://127.0.0.1:{Port}/");
        while (!cancelled.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(cancelled); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (!cancelled.IsCancellationRequested) { continue; }
            catch (SocketException) { break; }
            _ = Task.Run(() => Answer(client), cancelled);
        }
        listener.Stop();
    }

    async Task Answer(TcpClient client)
    {
        try
        {
            client.ReceiveTimeout = 5000;
            client.SendTimeout = 15000;
            NetworkStream stream = client.GetStream();
            HttpRequest? request = await ReadRequest(stream);
            if (request is null) return;

            string[] head = request.Head.Split("\r\n");
            string[] requestLine = head[0].Split(' ');
            if (requestLine.Length < 2)
            {
                await Respond(stream, 400, Error("bad request"));
                return;
            }
            string method = requestLine[0].ToUpperInvariant();
            string url = requestLine[1];
            int ask = url.IndexOf('?');
            string path = ask < 0 ? url : url[..ask];
            string query = ask < 0 ? "" : url[(ask + 1)..];

            // Only this page may call in: a Host other than this listener is a DNS-rebinding page.
            string own = $"127.0.0.1:{Port}", alias = $"localhost:{Port}";
            string? host = Header(head, "Host");
            if (host is null || (host != own && host != alias))
            {
                await Respond(stream, 403, Error("forbidden host"));
                return;
            }

            if (method == "OPTIONS")
            {
                await Respond(stream, 204, []);
                return;
            }

            if (method == "GET" && path is "/" or "/index.html")
            {
                string page = Path.Combine(_folder ?? "", PageFile);
                if (!File.Exists(page))
                {
                    await Respond(stream, 404, Encoding.UTF8.GetBytes($"{PageFile} 缺失"), "text/plain; charset=utf-8");
                    return;
                }
                await Respond(stream, 200, await File.ReadAllBytesAsync(page), "text/html; charset=utf-8");
                return;
            }

            if (method == "GET" && path == "/api/icon")
            {
                (byte[] body, string type, int status) = IconResponse(QueryOf(query, "k"));
                await Respond(stream, status, body, type, status == 200 ? 86400 : 0);
                return;
            }

            if (method == "GET")
            {
                if (path == "/api/damage")
                {
                    await Respond(stream, 200, await DamageJson(QueryInt(query, "seconds")));
                    return;
                }
                await Respond(stream, 200, DispatchGet(path, query));
                return;
            }

            if (method != "POST")
            {
                await Respond(stream, 404, Error("not found"));
                return;
            }

            var fields = Parse(request.Body);
            await Respond(stream, 200, await Dispatch(path, fields));
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException) { }
        catch (Exception e) { mod?.Log("gm-bridge request failed: " + e.Message); }
        finally { try { client.Close(); } catch (SocketException) { } }
    }

    /// <summary>The read-only half: the character's state, and the launcher's item-crafter data as queries.</summary>
    byte[] DispatchGet(string path, string query)
    {
        try
        {
            switch (path)
            {
                case "/api/ping": return Serialize(new { ok = true, version = Version, port = Port, allowEdits = choices.AllowEdits });
                case "/api/state": return StateJson();
                case "/api/dps": return DpsJson();
                case "/api/skillbar":
                {
                    Player? p = OnlinePlayer();
                    return p is null ? Error("没有角色在线") : SkillBarJson(p);
                }
                case "/api/buffs": return BuffsJson(OnlinePlayer(), QueryOf(query, "q"), QueryOf(query, "side"));
                case "/api/equipment":
                {
                    Player? p = OnlinePlayer();
                    return p is null ? Error("没有角色在线") : EquipmentJson(p);
                }
                case "/api/bag":
                {
                    Player? p = OnlinePlayer();
                    return p is null ? Error("没有角色在线") : BagJson(p);
                }
                case "/api/stash_tabs":
                {
                    Player? p = OnlinePlayer();
                    return p is null ? Error("没有角色在线") : StashTabsJson(p);
                }
                case "/api/hideout":
                {
                    Player? p = OnlinePlayer();
                    return p is null ? Error("没有角色在线") : HideoutJson(p);
                }
                case "/api/ascendancy":
                {
                    Player? p = OnlinePlayer();
                    return p is null ? Error("没有角色在线") : AscendancyJson(p);
                }
                case "/api/catalog/classes": return CatalogClasses();
                case "/api/catalog/bases": return CatalogBases(QueryOf(query, "q"), QueryOf(query, "class"));
                case "/api/catalog/mods": return CatalogMods(QueryOf(query, "base"));
                case "/api/catalog/extras": return CatalogExtras();
                case "/api/catalog/unique_mods": return CatalogUniqueMods(QueryOf(query, "cat"));
                case "/api/catalog/inspect": return CatalogInspect(QueryOf(query, "base"), QueryOf(query, "unique"), QueryInt(query, "variant"),
                    QueryOf(query, "uvariant"));
                case "/api/catalog/flask_tiers": return FlaskTiers(QueryOf(query, "base"));
                case "/api/catalog/items": return CatalogItems(OnlinePlayer(), QueryOf(query, "q"), QueryOf(query, "cat"), QueryOf(query, "sub"),
                    QueryOf(query, "sub2"), QueryOf(query, "sub3"));
                case "/api/snapshots": return SnapshotsJson();
                case "/api/challenge/status": return ChallengeStatusJson(OnlinePlayer());
                // Offline: the character-select screen, where no player is in the game.
                case "/api/offline/characters": return OfflineCharactersJson();
                case "/api/offline/character": return OfflineCharacterJson(QueryOf(query, "name"));
                default: return Error($"未知接口 {path}");
            }
        }
        catch (Exception e)
        {
            mod?.Log($"gm-bridge {path} 失败: {e.Message}");
            return Error(e.Message);
        }
    }

    async Task<byte[]> Dispatch(string path, Dictionary<string, JsonElement> fields)
    {
        // Snapshots are the tool's own, and stay usable with no character online and with writes turned off.
        if (path == "/api/snapshot") return SnapshotTake();
        if (path == "/api/snapshot/delete") return SnapshotDelete(StringOf(fields, "stamp"));
        if (path == "/api/dps") return DpsControl(fields);
        if (path == "/api/dummy")
        {
            Player? targetPlayer = OnlinePlayer();
            return targetPlayer is null ? Error("没有角色在线") : await DamageControl(targetPlayer, fields);
        }
        // Server-side auto-cast (route B): every panel tick updates the target and casts on the area frame. It is
        // gameplay input, so it stays behind allowEdits, and takes no save snapshot (it writes no saved state).
        if (path == "/api/autocast")
        {
            Player? acPlayer = OnlinePlayer();
            if (acPlayer is null) return Error("没有角色在线");
            if (!choices.AllowEdits) return Error("写入已关闭（settings.json 的 allowEdits）");
            return await AutoCastControl(acPlayer, fields);
        }
        // 娱乐挑战「命运之塔」：与自走施法同类，是玩法输入而非存档写入，受 allowEdits 管控、不触发快照。
        if (path == "/api/challenge")
        {
            Player? chPlayer = OnlinePlayer();
            if (chPlayer is null) return Error("没有角色在线");
            if (!choices.AllowEdits) return Error("写入已关闭（settings.json 的 allowEdits）");
            return await ChallengeControl(chPlayer, fields);
        }

        // The offline writes: no player is needed (that is the whole point), so they come before the online check, and
        // they take a snapshot like every other write. OfflineBlocked refuses a character that is in the game.
        if (path.StartsWith("/api/offline/", StringComparison.Ordinal))
        {
            if (!choices.AllowEdits) return Error("写入已关闭（settings.json 的 allowEdits）");
            SnapshotOutcome offlineSnapshot = SnapshotBeforeWrite();
            try
            {
                byte[] result = path switch
                {
                    "/api/offline/bag_delete" => OfflineBagDelete(StringOf(fields, "name"), IntOf(fields, "row"),
                        (uint)Math.Max(0, IntOf(fields, "itemId"))),
                    "/api/offline/bag_clear" => OfflineBagClear(StringOf(fields, "name"),
                        fields.ContainsKey("row") ? IntOf(fields, "row") : -1),
                    "/api/offline/hideout_delete" => OfflineHideoutDelete(StringOf(fields, "name"), StringOf(fields, "key")),
                    "/api/offline/hideout_clear" => OfflineHideoutClear(StringOf(fields, "name"), resetPlacements: false),
                    "/api/offline/hideout_reset" => OfflineHideoutClear(StringOf(fields, "name"), resetPlacements: true),
                    _ => Error($"未知接口 {path}"),
                };
                return WithSnapshot(result, offlineSnapshot);
            }
            catch (Exception e)
            {
                mod?.Log($"gm-bridge {path} 失败: {e.Message}");
                return Error(e.Message);
            }
        }

        Player? player = OnlinePlayer();
        if (player is null) return Error("没有角色在线");
        if (!choices.AllowEdits) return Error("写入已关闭（settings.json 的 allowEdits）");
        if (!Writes.Contains(path)) return Error($"未知接口 {path}");

        int value = IntOf(fields, "value");
        string key = StringOf(fields, "key");
        SnapshotOutcome snapshot = SnapshotBeforeWrite();

        try
        {
            byte[] result = path switch
            {
                "/api/stat" => await SetStat(player, key, value),
                "/api/level" => await SetLevel(player, value),
                "/api/gold" => await AddGold(player, IntOf(fields, "delta")),
                "/api/refund" => await SetRefund(player, value),
                "/api/passive" => await SetPassivePoints(player, value),
                "/api/atlas" => await SetAtlasPoints(player, value),
                "/api/reset" => await Reset(player),
                "/api/equip_set" => await EquipSet(player, StringOf(fields, "slot"), (uint)IntOf(fields, "itemId"), SpecOf(fields),
                    BoolOf(fields, "keepSkin")),
                "/api/jewel_send" => await JewelSend(player, SpecOf(fields), StringOf(fields, "unique"), Math.Max(1, IntOf(fields, "count")),
                    StringOf(fields, "variant"), Math.Max(0, IntOf(fields, "seed"))),
                "/api/bag_delete" => await BagDelete(player, (byte)Math.Clamp(IntOf(fields, "row"), 0, 255), (uint)Math.Max(0, IntOf(fields, "itemId"))),
                "/api/bag_clear" => await BagClear(player, fields.ContainsKey("row") ? IntOf(fields, "row") : -1),
                "/api/stash_tabs" => await StashTabsControl(player, fields),
                "/api/hideout_delete" => await HideoutDelete(player, StringOf(fields, "key")),
                "/api/hideout_clear" => await HideoutClear(player),
                "/api/hideout_reset" => await HideoutReset(player),
                "/api/ascendancy_select" => await AscendancySelect(player, StringOf(fields, "id")),
                "/api/ascendancy_revert" => await AscendancyRevert(player),
                "/api/ascendancy_trial" => await AscendancyTrial(player, StringOf(fields, "tier")),
                "/api/run_command" => await RunCommand(player, StringOf(fields, "cmd")),
                "/api/buff_apply" => await BuffApply(player, StringOf(fields, "id"), Math.Max(0, IntOf(fields, "seconds"))),
                "/api/buff_apply_many" => await BuffApplyMany(player, StringOf(fields, "side"), StringOf(fields, "q"), Math.Max(0, IntOf(fields, "seconds"))),
                "/api/buff_clear" => await BuffClear(player, StringOf(fields, "id"), StringOf(fields, "side")),
                _ => await ItemGive(player, SpecOf(fields), StringOf(fields, "base"),
                    Math.Max(1, IntOf(fields, "count")), BoolOf(fields, "max"),
                    IntOf(fields, "itemLevel"), IntOf(fields, "gemLevel"), IntOf(fields, "quality"),
                    Math.Max(0, IntOf(fields, "affixes")), BoolOf(fields, "legendary"), BoolOf(fields, "vaal"),
                    IntOf(fields, "gemVariant"), StringOf(fields, "uvariant"),
                    BoolOf(fields, "foulbornMods"), BoolOf(fields, "vestigialMods"),
                    BoolOf(fields, "mutatedMods"), BoolOf(fields, "influenceMods"),
                    BoolOf(fields, "infamousMods"), BoolOf(fields, "veiledMods"),
                    BoolOf(fields, "enchantMods"), BoolOf(fields, "doubleVaalMods")),
            };
            return WithSnapshot(result, snapshot);
        }
        catch (Exception e)
        {
            mod?.Log($"gm-bridge {path} 失败: {e.Message}");
            return Error(e.Message);
        }
    }

    // ---- edits -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// Runs one slash command on the online player's connection, the same way the chat box does. The command table is
    /// rebuilt inside the frames gate (a mod reload empties it), so a command sent right after a reload still works.
    /// The server writes its answer to the in-game chat; this endpoint only acknowledges that the line was submitted.
    /// </summary>
    async Task<byte[]> RunCommand(Player player, string command)
    {
        command = command.Trim();
        if (command.Length < 2 || command.Length > 4096 || !command.StartsWith('/') || command.Any(char.IsControl))
            return Error("指令格式不对：需以 / 开头、1–4096 字符、无控制字符");
        bool handled = false;
        await player.Frames.Run(async () =>
        {
            var commands = Program.Commands(player);
            player.Commands = commands;
            handled = await commands.RunAsync(command);
        });
        return Serialize(new { ok = true, ran = command, handled, note = "结果见游戏内聊天" });
    }

    async Task<byte[]> SetStat(Player player, string key, int value)
    {
        if (!Catalog.TryGetValue(key, out StatDef? def)) return Error($"未知属性 {key}");
        int v = Math.Clamp(value, def.Min, def.Max);
        if (v == 0) _values.TryRemove(key, out _);
        else _values[key] = v;
        await Rebuild(player);
        SaveValues();
        return Serialize(new { ok = true, key, value = v, label = def.Label, now = FinalStatOf(player, def.ReadId) });
    }

    /// <summary>The value the client's panel shows for one stat: the graph's last step inside an area's frames.</summary>
    static int FinalStatOf(Player player, uint id) => Game.PlayerStat(player, id);

    /// <summary>
    /// Applies a changed injection: the source sum and the graph's Sources step are cached by item and passive state, not
    /// by these numbers, so both caches are dropped first; the pools are then built again from the injected sources
    /// (which is what makes life, mana, armour, movement speed and the attributes real), the current pools grow by the
    /// maximum's increase, the movement speed on the wire is recomputed, and the panel is published.
    /// </summary>
    async Task Rebuild(Player player)
    {
        await player.Frames.Run(async () =>
        {
            player.StatSourcesCache = null;
            Game.InvalidatePlayerStatSources(player);
            CharacterStats.Pools before = player.Pools;
            CharacterStats.Pools after = Game.PoolsFor(player, player.Pools.Level);
            player.Pools = after;
            GrowPools(player, before, after);
            player.ApplyMovementSpeedAt(Game.AreaTime(player));
            await Program.WorldOf(player).RefreshStats();
        });
    }

    /// <summary>A larger pool is refilled by what it grew; a smaller one holds no more than it can (RebuildPools' rule).</summary>
    static void GrowPools(Player player, CharacterStats.Pools before, CharacterStats.Pools after)
    {
        long life = player.PlayerLife + Math.Max(0L, (long)after.Life - before.Life);
        long mana = player.PlayerMana + Math.Max(0L, (long)after.Mana - before.Mana);
        player.PlayerLife = (uint)Math.Clamp(life, 0L, after.Life);
        player.PlayerMana = (uint)Math.Clamp(mana, 0L, after.Mana);
    }

    async Task<byte[]> SetLevel(Player player, int value)
    {
        int level = Math.Clamp(value, 1, 100);
        bool ok = await Program.WorldOf(player).SetLevelAsync(level, "gm-bridge");
        return Serialize(new { ok, level, error = ok ? null : "SetLevelAsync 被拒绝" });
    }

    async Task<byte[]> AddGold(Player player, int delta)
    {
        long clamped = Math.Clamp((long)delta, -(long)uint.MaxValue, uint.MaxValue);
        uint total = await Program.WorldOf(player).AddGoldAsync(clamped, "gm-bridge");
        return Serialize(new { ok = true, gold = total, delta = clamped });
    }

    async Task<byte[]> SetRefund(Player player, int value)
    {
        ushort now = await Program.WorldOf(player).SetRefundPointsAsync((ushort)Math.Clamp(value, 0, 300));
        return Serialize(new { ok = true, refundPoints = now });
    }

    /// <summary>
    /// The extra passive points (/add_passive_points' field). The saved value is written first, so the next login keeps
    /// it, then the tree packet (0x33) is built by the game's own builder and sent: the client redraws its point count
    /// from it, and the allocated nodes stay as they are.
    /// </summary>
    async Task<byte[]> SetPassivePoints(Player player, int value)
    {
        ushort points = (ushort)Math.Clamp(value, 0, 300);
        string character = player.Character.Name ?? "";
        await player.Frames.Run(async () =>
        {
            player.Character.ExtraPassivePoints = points;
            CharacterSaves.SetExtraPassivePoints(character, points);
            var (bytes, label) = Game.PassivesMessage(player);
            await Program.PlayerOf(player).Send(bytes, label);
        });
        return Serialize(new { ok = true, extraPassivePoints = points });
    }

    /// <summary>The Atlas points, sent back as the three 0x3d presets the Atlas window reads them from.</summary>
    async Task<byte[]> SetAtlasPoints(Player player, int value)
    {
        ushort points = (ushort)Math.Clamp(value, 0, 200);
        string character = player.Character.Name ?? "";
        await player.Frames.Run(async () =>
        {
            player.Character.AtlasPassivePoints = points;
            var presets = new List<IReadOnlyList<ushort>>(3);
            foreach (List<ushort> preset in player.Character.AtlasPassives) presets.Add(preset.ToArray());
            CharacterSaves.SetAtlasPassives(character, presets, points);
            await Game.SendAtlasSlots(player, "gm-bridge");
        });
        return Serialize(new { ok = true, atlasPassivePoints = points });
    }

    async Task<byte[]> Reset(Player player)
    {
        _values.Clear();
        await Rebuild(player);
        SaveValues();
        return Serialize(new { ok = true, cleared = true });
    }

    // ---- state -----------------------------------------------------------------------------------------------------

    byte[] StateJson()
    {
        var catalog = Catalog.Select(kv => new
        {
            key = kv.Key,
            label = kv.Value.Label,
            note = kv.Value.Note,
            min = kv.Value.Min,
            max = kv.Value.Max,
            value = _values.GetValueOrDefault(kv.Key),
        }).ToArray();

        Player? player = OnlinePlayer();
        if (player is null)
            return Serialize(new { ok = true, online = false, version = Version, port = Port, allowEdits = choices.AllowEdits, snapshot = SnapshotState(), catalog });

        IPlayerWorld world = Program.WorldOf(player);
        int strength = FinalStatOf(player, Stat.Strength);
        int dexterity = FinalStatOf(player, Stat.Dexterity);
        int intelligence = FinalStatOf(player, Stat.Intelligence);
        return Serialize(new
        {
            ok = true,
            online = true,
            version = Version,
            port = Port,
            allowEdits = choices.AllowEdits,
            snapshot = SnapshotState(),
            character = new
            {
                name = player.Character.Name,
                account = player.Character.Account,
                level = player.Pools.Level,
                area = player.Layout.Id,
                gold = world.Gold,
                refundPoints = world.RefundPoints,
                extraPassivePoints = player.Character.ExtraPassivePoints,
                atlasPassivePoints = player.Character.AtlasPassivePoints,
                passives = player.Character.Passives.Count,
                atlasPassives = player.Character.AtlasPassives.Select(p => p.Count).ToArray(),
                attributes = new
                {
                    strength,
                    dexterity,
                    intelligence,
                    // "final": the client panel's own numbers (equipment, buffs and this page's injection included).
                    source = "final",
                },
                life = player.Pools.Life,
                mana = player.Pools.Mana,
                lifeCurrent = player.PlayerLife,
                manaCurrent = player.PlayerMana,
            },
            catalog,
        });
    }

    // ---- plumbing --------------------------------------------------------------------------------------------------

    sealed record HttpRequest(string Head, byte[] Body);

    static async Task<HttpRequest?> ReadRequest(NetworkStream stream)
    {
        var received = new List<byte>(4096);
        var buffer = new byte[8192];
        int headerEnd;
        while ((headerEnd = IndexOf(received, "\r\n\r\n"u8)) < 0)
        {
            int read = await stream.ReadAsync(buffer);
            if (read == 0) return null;
            for (int i = 0; i < read; i++) received.Add(buffer[i]);
            if (received.Count > 1 << 20) return null;
        }
        string head = Encoding.UTF8.GetString(received.ToArray(), 0, headerEnd);
        int contentLength = 0;
        foreach (string line in head.Split("\r\n"))
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(line["Content-Length:".Length..].Trim(), out int length))
                contentLength = length;
        if (contentLength is < 0 or > 1 << 20) return null;
        while (received.Count < headerEnd + 4 + contentLength)
        {
            int read = await stream.ReadAsync(buffer);
            if (read == 0) return null;
            for (int i = 0; i < read; i++) received.Add(buffer[i]);
        }
        var body = new byte[contentLength];
        received.CopyTo(headerEnd + 4, body, 0, contentLength);
        return new HttpRequest(head, body);
    }

    static int IndexOf(List<byte> haystack, ReadOnlySpan<byte> needle)
    {
        for (int i = 0; i <= haystack.Count - needle.Length; i++)
        {
            bool match = true;
            for (int j = 0; j < needle.Length && match; j++) match = haystack[i + j] == needle[j];
            if (match) return i;
        }
        return -1;
    }

    static string? Header(string[] head, string name)
    {
        foreach (string line in head.Skip(1))
        {
            if (line.Length == 0) break;
            int colon = line.IndexOf(':');
            if (colon > 0 && line[..colon].Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) return line[(colon + 1)..].Trim();
        }
        return null;
    }

    static async Task Respond(NetworkStream stream, int status, byte[] body, string type = "application/json; charset=utf-8",
        int cacheSeconds = 0)
    {
        string cache = cacheSeconds > 0 ? $"public, max-age={cacheSeconds}" : "no-store";
        string head =
            $"HTTP/1.1 {status} {Reason(status)}\r\n" +
            $"Content-Type: {type}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            $"Cache-Control: {cache}\r\n" +
            "Connection: close\r\n" +
            "Access-Control-Allow-Origin: *\r\n" +
            "Access-Control-Allow-Headers: content-type\r\n" +
            "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
        if (body.Length > 0) await stream.WriteAsync(body);
        await stream.FlushAsync();
    }

    static string Reason(int status) => status switch
    {
        200 => "OK",
        204 => "No Content",
        400 => "Bad Request",
        403 => "Forbidden",
        404 => "Not Found",
        500 => "Internal Server Error",
        503 => "Service Unavailable",
        _ => "OK",
    };

    static byte[] Serialize(object value) => Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, JsonOptions));

    static byte[] Error(string message) => Serialize(new { ok = false, error = message });

    static Dictionary<string, JsonElement> Parse(byte[] body)
    {
        var map = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        if (body.Length == 0) return map;
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
            foreach (JsonProperty p in doc.RootElement.EnumerateObject()) map[p.Name] = p.Value.Clone();
        return map;
    }

    static int IntOf(Dictionary<string, JsonElement> fields, string name) =>
        fields.TryGetValue(name, out JsonElement v) && v.TryGetInt32(out int n) ? n : 0;

    static string StringOf(Dictionary<string, JsonElement> fields, string name) =>
        fields.TryGetValue(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static bool BoolOf(Dictionary<string, JsonElement> fields, string name) =>
        fields.TryGetValue(name, out JsonElement v) && (v.ValueKind == JsonValueKind.True
            || (v.ValueKind == JsonValueKind.String && bool.TryParse(v.GetString(), out bool b) && b));

    /// <summary>An item spec sent as an object (the crafter's JSON) or as its raw text; "" when absent.</summary>
    static string SpecOf(Dictionary<string, JsonElement> fields) =>
        fields.TryGetValue("spec", out JsonElement v) && v.ValueKind == JsonValueKind.Object ? v.GetRawText() : "";

    /// <summary>One key of a URL query string ("a=1&amp;b=2"), or "".</summary>
    static string QueryOf(string query, string name)
    {
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = Uri.UnescapeDataString(eq < 0 ? pair : pair[..eq]);
            if (key.Equals(name, StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(eq < 0 ? "" : pair[(eq + 1)..].Replace('+', ' '));
        }
        return "";
    }

    /// <summary>One integer key of a URL query string, or 0.</summary>
    static int QueryInt(string query, string name) =>
        int.TryParse(QueryOf(query, name), out int value) ? value : 0;

    static Player? OnlinePlayer()
    {
        foreach (Player player in Program.InGame.Keys)
            if (!player.Closed && !player.LeavingArea && player.Commands is not null)
                return player;
        return null;
    }
}
