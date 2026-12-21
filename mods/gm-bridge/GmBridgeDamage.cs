using System.Collections.Concurrent;
using System.Text.Json;
using GameServer.Modding;

namespace LocalExile.Mods.GmBridge;

public sealed partial class GmBridgeMod
{
    const string DefaultDummyVariety = "Metadata/Monsters/Zombies/ZombieBite";
    const string DummyName = "伤害测试木桩";
    const int MaxDamageSamples = 5000;

    sealed record DamageSample(DateTimeOffset At, string Kind, int Damage, int LifeLost, int ShieldLost,
        int Physical, int Fire, int Cold, int Lightning, int Chaos, bool Critical, bool Direct, bool Reflected);

    sealed class DamageSession(Player player, uint targetId, string variety)
    {
        public readonly Player Player = player;
        public readonly uint TargetId = targetId;
        public readonly string Variety = variety;
        public readonly DateTimeOffset Started = DateTimeOffset.UtcNow;
        public readonly Queue<DamageSample> Samples = new();
    }

    readonly ConcurrentDictionary<Player, DamageSession> _damageSessions = new();

    static void KeepDummyAlive(DamageSession session, SpawnedMonster monster)
    {
        if (monster.ObjectId != session.TargetId || monster.Dead) return;
        // The hit path turns Aggro on before reporting; keep the dummy still instead of chasing the player.
        monster.Aggro = false;
        monster.Target = null;
        // Lethal damage stops at 1 life through OnNonLethalZero. Refill immediately so the next hit starts from a
        // full life bar; setting Life queues the 0x1b1 life update for the client.
        if (monster.Life <= 1 && monster.MaxLife > 0) monster.Life = monster.MaxLife;
    }

    void RecordDummyHit(MonsterHitDealt hit)
    {
        if (!_damageSessions.TryGetValue(hit.Player, out DamageSession? session) || hit.TargetId != session.TargetId) return;
        AddDamage(session, new DamageSample(DateTimeOffset.UtcNow, "hit", Math.Max(0, hit.Damage), hit.LifeLost,
            hit.ShieldLost, hit.Physical, hit.Fire, hit.Cold, hit.Lightning, hit.Chaos, hit.Critical,
            hit.DirectPlayerHit, hit.Reflected));
        KeepDummyAlive(session, hit.Target);
    }

    void RecordDummyDamageOverTime(MonsterDamageOverTime tick)
    {
        if (!_damageSessions.TryGetValue(tick.Player, out DamageSession? session) || tick.TargetId != session.TargetId) return;
        int physical = tick.Type == GameServer.Core.World.DamageType.Physical ? tick.Damage : 0;
        int fire = tick.Type == GameServer.Core.World.DamageType.Fire ? tick.Damage : 0;
        int cold = tick.Type == GameServer.Core.World.DamageType.Cold ? tick.Damage : 0;
        int lightning = tick.Type == GameServer.Core.World.DamageType.Lightning ? tick.Damage : 0;
        int chaos = tick.Type == GameServer.Core.World.DamageType.Chaos ? tick.Damage : 0;
        AddDamage(session, new DamageSample(DateTimeOffset.UtcNow, "dot", Math.Max(0, tick.Damage), tick.LifeLost,
            tick.ShieldLost, physical, fire, cold, lightning, chaos, false, false, false));
        KeepDummyAlive(session, tick.Target);
    }

    static void AddDamage(DamageSession session, DamageSample sample)
    {
        lock (session.Samples)
        {
            session.Samples.Enqueue(sample);
            while (session.Samples.Count > MaxDamageSamples) session.Samples.Dequeue();
        }
    }

    async Task<byte[]> DamageControl(Player player, Dictionary<string, JsonElement> fields)
    {
        string action = StringOf(fields, "action");
        if (action.Equals("reset", StringComparison.OrdinalIgnoreCase))
        {
            if (!_damageSessions.TryGetValue(player, out DamageSession? current)) return Serialize(new { ok = true, reset = true, active = false });
            lock (current.Samples) current.Samples.Clear();
            return Serialize(new { ok = true, reset = true, active = true, targetId = current.TargetId });
        }
        if (action.Equals("clear", StringComparison.OrdinalIgnoreCase))
        {
            uint[] ids = await DummyIds(player);
            int removed = await RemoveDummyMonsters(player, ids);
            foreach (Player owner in _damageSessions.Keys)
                if (ReferenceEquals(owner.Instance, player.Instance)) _damageSessions.TryRemove(owner, out _);
            return Serialize(new { ok = true, removed, active = false });
        }
        if (!action.Equals("spawn", StringComparison.OrdinalIgnoreCase)) return Error("未知操作");

        IPlayerWorld world = Program.WorldOf(player);
        string variety = StringOf(fields, "variety").Trim();
        if (variety.Length == 0) variety = DefaultDummyVariety;
        var healthMods = new MonsterModSet([], [], new MonsterModEffects(
            new Dictionary<uint, int>
            {
                [Stat.MaximumLifePlusPct] = 10000000,
                [Stat.CannotBeKnockedBack] = 1,
            }));
        uint? targetId = null;
        (int X, int Y) spot = default;
        string resolvedVariety = variety;
        // Spawning a monster writes the area's state, which only the area's frame may do (Debug builds throw
        // "Area state was changed outside the area's frame", after the create packet already reached the client:
        // a monster it draws that the server never keeps cannot be hit or removed). This request runs on the HTTP
        // thread, so the spawn and the state changes go through the frame.
        await player.Frames.Run(async () =>
        {
            var position = player.Walk.Position(Game.AreaTime(player));
            spot = world.FindOpenSpot(position, minRadius: 3, maxRadius: 8) ?? position;
            targetId = await world.SpawnMonsterAsync(variety, spot.X, spot.Y, new MonsterSpawnOptions(
                Name: DummyName, ExtraMods: healthMods));
            if (targetId is not uint id || !player.Area.Monsters.TryGetValue(id, out SpawnedMonster? spawned)) return;
            // SpawnMonsterAsync already creates this as a hostile actor. Keep the runtime state consistent with
            // the hostile, targetable create sent to clients: switching it to scripted only on the server can make
            // player skills treat the dummy differently from the entity the client is selecting.
            spawned.SetCombatMode(hostile: true, isScripted: false);
            spawned.NoRewards = true;
            spawned.Aggro = false;
            spawned.Target = null;
            // Never walks: refuse every new walk order for the area's lifetime (the AI still lets it swing in place
            // when the player is in reach). Blocking here also keeps it from chasing after it re-aggroes on a hit.
            double now = Game.AreaTime(player);
            spawned.Walk.BlockMovementUntil(now + 1_000_000_000d, now);
            // Keep the dummy's swing animation but strip its attack damage: replace the attack with the same one
            // carrying an empty damage packet, and clear any kit so ability selection cannot bring a damaging skill back.
            if (spawned.Attack is { } attack)
                spawned.SetKit([], attack with { Damage = GameServer.Core.World.DamagePacket.Empty }, spawned.OwnedSkillEffects);
            // Never dies: TakeDamageLocked stops lethal damage at 1 life while this hook is set, then the hit/DoT
            // events above refill it to full. Also immune to knockback through the spawn mods (CannotBeKnockedBack).
            spawned.OnNonLethalZero = _ => { };
            resolvedVariety = spawned.Variety?.Id ?? variety;
        });
        if (targetId is not uint target) return Error($"无法生成怪物基底：{variety}");

        var session = new DamageSession(player, target, resolvedVariety);
        _damageSessions[player] = session;
        return Serialize(new
        {
            ok = true,
            targetId = target,
            variety = resolvedVariety,
            name = DummyName,
            position = new { x = spot.X, y = spot.Y },
            lifeMultiplier = 10000001,
            note = "使用原版怪物外观并提高生命；木桩不会移动、不会死亡、不会被击退且攻击不造成伤害，生成新的木桩后统计目标切换到新目标。",
        });
    }

    // Removing a monster is an area write, so retirement runs in the area's frame. The mod builds against upstream
    // LocalExile, whose IPlayerWorld has no monster-removal call: do the same retirements the campaign helper does
    // (mark it dead, clear its aura carrier, drop it from the monster table and the origin index) and send the world
    // removal through the mod-facing Game helper.
    async Task<int> RemoveDummyMonsters(Player player, uint[] ids)
    {
        if (ids.Length == 0) return 0;
        List<uint> removed = [];
        await player.Frames.Run(async () =>
        {
            var area = player.Area;
            foreach (uint id in ids)
            {
                if (!area.Monsters.TryGetValue(id, out SpawnedMonster? monster)) continue;
                monster.NoRewards = true;
                monster.Dead = true;
                monster.Life = 0;
                monster.Aggro = false;
                monster.ActionGeneration++;
                Game.ClearMonsterAuraCarrier(area, monster);
                area.Monsters.Remove(id, out _);
                player.Instance.World.MonsterOrigins.TryRemove(id, out _);
                removed.Add(id);
            }
            foreach (uint id in removed) await Game.SendWorldRemoval(player, id);
        });
        return removed.Count;
    }

    async Task<uint[]> DummyIds(Player player)
    {
        uint[] ids = [];
        await player.Instance.World.Frames.Run(() =>
        {
            ids = player.Area.Monsters
                .Where(pair => player.Instance.World.MonsterOrigins.TryGetValue(pair.Key, out var origin)
                    && string.Equals(origin.Object.Name, DummyName, StringComparison.Ordinal))
                .Select(pair => pair.Key).ToArray();
            return Task.CompletedTask;
        });
        return ids;
    }

    async Task<byte[]> DamageJson(int requestedSeconds)
    {
        int seconds = Math.Clamp(requestedSeconds <= 0 ? 10 : requestedSeconds, 1, 3600);
        Player[] candidates = Program.InGame.Keys.Where(p => !p.Closed && !p.LeavingArea).ToArray();
        Player? player = _damageSessions.Values.OrderByDescending(s => s.Started).Select(s => s.Player)
            .FirstOrDefault(p => !p.Closed && !p.LeavingArea) ?? OnlinePlayer();
        if (player is null) return Serialize(new { ok = true, online = false, seconds });
        uint[] ids = await DummyIds(player);
        if (ids.Length == 0)
        {
            foreach (Player candidate in candidates)
            {
                if (ReferenceEquals(candidate, player)) continue;
                uint[] found = await DummyIds(candidate);
                if (found.Length == 0) continue;
                player = candidate;
                ids = found;
                break;
            }
        }
        if (ids.Length == 0)
        {
            _damageSessions.TryRemove(player, out _);
            return Serialize(new { ok = true, online = true, active = false, seconds });
        }
        if (!_damageSessions.TryGetValue(player, out DamageSession? session) || !ids.Contains(session.TargetId))
        {
            uint targetId = ids[^1];
            string variety = "";
            await player.Instance.World.Frames.Run(() =>
            {
                if (player.Area.Monsters.TryGetValue(targetId, out var monster)) variety = monster.Variety?.Id ?? "";
                return Task.CompletedTask;
            });
            session = new DamageSession(player, targetId, variety);
            _damageSessions[player] = session;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        DateTimeOffset since = now.AddSeconds(-seconds);
        DamageSample[] samples;
        lock (session.Samples) samples = session.Samples.Where(s => s.At >= since).ToArray();

        long Sum(Func<DamageSample, int> select) => samples.Sum(s => (long)Math.Max(0, select(s)));
        long total = Sum(s => s.Damage);
        double observedSeconds = Math.Max(.25, Math.Min(seconds, (now - session.Started).TotalSeconds));
        var detail = samples.TakeLast(120).Reverse().Select(s => new
        {
            at = s.At.ToLocalTime().ToString("HH:mm:ss.fff"),
            kind = s.Kind == "dot" ? "持续伤害" : "击中",
            source = s.Kind == "dot" ? "持续伤害" : s.Reflected ? "反射" : s.Direct ? "玩家直接命中" : "代理命中（如图腾/召唤物）",
            damage = s.Damage,
            lifeLost = s.LifeLost,
            shieldLost = s.ShieldLost,
            critical = s.Critical,
            types = new { physical = s.Physical, fire = s.Fire, cold = s.Cold, lightning = s.Lightning, chaos = s.Chaos },
        }).ToArray();

        return Serialize(new
        {
            ok = true,
            online = true,
            active = true,
            seconds,
            targetId = session.TargetId,
            dummyCount = ids.Length,
            variety = session.Variety,
            started = session.Started.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"),
            total,
            dps = Math.Round(total / observedSeconds, 1),
            hits = samples.Count(s => s.Kind == "hit"),
            damageOverTimeTicks = samples.Count(s => s.Kind == "dot"),
            criticalHits = samples.Count(s => s.Kind == "hit" && s.Critical),
            byType = new
            {
                physical = Sum(s => s.Physical), fire = Sum(s => s.Fire), cold = Sum(s => s.Cold),
                lightning = Sum(s => s.Lightning), chaos = Sum(s => s.Chaos),
            },
            detail,
        });
    }
}
