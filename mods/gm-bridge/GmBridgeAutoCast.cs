using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using GameServer.Core;
using GameServer.Core.Saves;

namespace LocalExile.Mods.GmBridge;

/// <summary>
/// Server-side auto-cast (route B, local test build): the in-game panel only enables slots; this half runs its own
/// area-frame driver, picks the nearest monster inside each skill's maximum range (live buff-inclusive range), and
/// casts every slot on that skill's own release cadence (cast/attack/channel time and cooldown, also buff-inclusive).
/// Nothing is injected into the player's mouse or keyboard, so the player keeps walking and issuing their own
/// commands: the cast pipeline is entered directly (CastGemSkill / UseInstantSkill) instead of through a client
/// click, and the "stand still to cast" walk order of the client-input handlers is never issued.
///
/// <c>POST /api/autocast {"enabled":true,"excludeDummy":false,"paused":false,"slots":[{"slot":3,"enabled":true,"mode":0}]}</c>
/// A stale stream (no heartbeat for 1.5 s) releases the channel and stops; explicit <c>"enabled":false</c> does the
/// same at once. mode 0 = by the skill's own data (channelled held, instant/aura self-cast, everything else at its
/// release cadence), 1 = press (channelled slots are skipped instead of leaking a channel), 2 = hold (channelled).
/// Persistent reservation skills (auras/heralds/banners/aspects...) are activated once and never toggled back off.
/// </summary>
public sealed partial class GmBridgeMod
{
    sealed class AutoCastSlot
    {
        public bool Usable;
        public bool Hold;
        public bool Instant;
        public bool Self;
        public bool Aura;
        public bool Reservation;
        public bool Attack;
        public bool Spell;
        public bool Channelled;
        public bool Movement;
        public bool TornadoShot;
        public ushort SkillId;
        public int Effect;
        public string Name = "";
        public int PeriodMs = 250;
        public int RangeCells = 150;
        public int CooldownMs;
        public int CastMs;
        public string SkipReason = "";
        public double PeriodSec => Math.Max(0.033, PeriodMs / 1000.0);
    }

    sealed class AutoCastState
    {
        public readonly Lock Gate = new();
        public long LastSeenTicks;
        public bool Enabled;
        public bool Paused;
        public bool ExcludeDummy;
        public readonly bool[] Slots = new bool[13];
        public readonly int[] Modes = new int[13];
        /// <summary>Slots the client panel drives natively (synthetic key hold on the client): the server only reports
        /// on them and never casts them itself, so the game's own held skill, animation and movement apply.</summary>
        public readonly bool[] Native = new bool[13];
        /// <summary>The panel currently holds at least one native key down; the server pauses its own casts so they
        /// cannot interrupt the client-held channel/attack.</summary>
        public bool NativeHolding;
        public readonly bool[] ReservationDone = new bool[13];
        public readonly double[] LastCastAt = new double[13];
        public readonly double[] NextTryAt = new double[13];
        public readonly long[] Attempts = new long[13];
        public readonly AutoCastSlot[] Info = new AutoCastSlot[13];
        public long InfoTicks;
        public bool InfoDirty = true;
        public bool DriverRunning;
        public int Busy;
        public double BusyUntil;
        public int Cursor;
        public int ChannelSlot = -1;
        public ushort ChannelSkill;
        public long ChannelPendingUntil;
        public bool ChannelEchoed;
        public int FreqPct = 100;
        public long TotalCasts;
        public long LastCastTicks;
        public int LastPeriodMs;
        public int LastRangeCells;
        /// <summary>Monster object ids the client panel can see on screen right now (null: panel does not report, no
        /// screen filter). A server-cast slot only targets an id in this set; stale data counts as an empty screen.</summary>
        public HashSet<uint>? VisibleIds;
        public long VisibleTicks;
        public string Note = "尚未运行";
        public string TargetName = "";
        public uint TargetId;
        public int TargetHp, TargetMaxHp;

        public AutoCastState()
        {
            for (int i = 0; i < 13; i++)
            {
                LastCastAt[i] = -1000;
                Info[i] = new AutoCastSlot();
            }
        }
    }

    readonly ConcurrentDictionary<Player, AutoCastState> _autoCasts = new();
    readonly CancellationTokenSource _autoCastCts = new();
    int _autoCastReaperStarted;

    void EnsureAutoCastReaper()
    {
        if (Interlocked.Exchange(ref _autoCastReaperStarted, 1) != 0) return;
        CancellationToken token = _autoCastCts.Token;
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try { await Task.Delay(250, token); } catch (OperationCanceledException) { break; }
                long now = Environment.TickCount64;
                foreach (var pair in _autoCasts)
                {
                    AutoCastState st = pair.Value;
                    if (!st.Enabled || now - Interlocked.Read(ref st.LastSeenTicks) <= 1500) continue;
                    st.Enabled = false;
                    st.Note = "面板已停止上报，自动停止";
                    _ = ReleaseAutoCastAsync(pair.Key, st);
                }
            }
        });
    }

    /// <summary>Disposes any live auto-cast state (mod unload): cancel reaper and release channels on the frame.</summary>
    void StopAllAutoCasts()
    {
        try { _autoCastCts.Cancel(); } catch (Exception) { }
        foreach (var pair in _autoCasts)
        {
            pair.Value.Enabled = false;
            _ = ReleaseAutoCastAsync(pair.Key, pair.Value);
        }
        _autoCasts.Clear();
        Volatile.Write(ref _autoUnhideShotVisualUntil, 0);
    }

    static int AutoInt(JsonElement el, string name, int fallback = 0) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out JsonElement v)
        && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : fallback;

    static bool AutoBool(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out JsonElement v)
        && v.ValueKind == JsonValueKind.True;

    async Task<byte[]> AutoCastControl(Player player, Dictionary<string, JsonElement> fields)
    {
        EnsureAutoCastReaper();
        AutoCastState st = _autoCasts.GetOrAdd(player, _ => new AutoCastState());
        bool enabled = BoolOf(fields, "enabled");
        bool paused = BoolOf(fields, "paused");
        bool excludeDummy = BoolOf(fields, "excludeDummy");
        bool nativeHolding = BoolOf(fields, "nativeHolding");
        int freqPct = Math.Clamp(fields.TryGetValue("freqPct", out JsonElement freqEl)
            && freqEl.ValueKind == JsonValueKind.Number && freqEl.TryGetInt32(out int freqValue) ? freqValue : 100, 25, 500);
        HashSet<uint>? visibleIds = null;
        if (fields.TryGetValue("visibleMonsters", out JsonElement visEl) && visEl.ValueKind == JsonValueKind.Array)
        {
            visibleIds = new HashSet<uint>();
            foreach (JsonElement idEl in visEl.EnumerateArray())
                if (idEl.ValueKind == JsonValueKind.Number && idEl.TryGetUInt32(out uint vid) && vid != 0)
                    visibleIds.Add(vid);
        }
        long visibleTicks = Environment.TickCount64;
        bool wasEnabled, wasPaused;
        lock (st.Gate)
        {
            wasEnabled = st.Enabled;
            wasPaused = st.Paused;
            bool changed = false;
            bool freqChanged = freqPct != st.FreqPct;
            st.Enabled = enabled;
            st.Paused = paused;
            st.ExcludeDummy = excludeDummy;
            st.NativeHolding = enabled && nativeHolding;
            st.FreqPct = freqPct;
            st.VisibleIds = visibleIds;
            st.VisibleTicks = visibleTicks;
            Interlocked.Exchange(ref st.LastSeenTicks, Environment.TickCount64);
            if (enabled && fields.TryGetValue("slots", out JsonElement slots) && slots.ValueKind == JsonValueKind.Array)
            {
                var nextSlots = new bool[13];
                var nextModes = new int[13];
                var nextNative = new bool[13];
                foreach (JsonElement row in slots.EnumerateArray())
                {
                    int slot = AutoInt(row, "slot", -1);
                    if (slot < 0 || slot >= nextSlots.Length) continue;
                    nextSlots[slot] = AutoBool(row, "enabled");
                    nextModes[slot] = Math.Clamp(AutoInt(row, "mode", 0), 0, 2);
                    nextNative[slot] = AutoBool(row, "native");
                }
                for (int i = 0; i < nextSlots.Length; i++)
                {
                    if (nextSlots[i] != st.Slots[i] || nextModes[i] != st.Modes[i] || nextNative[i] != st.Native[i])
                    {
                        changed = true;
                        st.LastCastAt[i] = -1000;
                        st.NextTryAt[i] = 0;
                        st.ReservationDone[i] = false;
                    }
                    st.Slots[i] = nextSlots[i];
                    st.Modes[i] = nextModes[i];
                    st.Native[i] = nextNative[i];
                }
            }
            if (freqChanged)
            {
                changed = true;
                for (int i = 0; i < 13; i++)
                {
                    st.LastCastAt[i] = -1000;
                    st.NextTryAt[i] = 0;
                }
            }
            if (enabled && !wasEnabled)
            {
                changed = true;
                for (int i = 0; i < 13; i++)
                {
                    st.LastCastAt[i] = -1000;
                    st.NextTryAt[i] = 0;
                    st.ReservationDone[i] = false;
                }
                st.BusyUntil = 0;
                st.Cursor = 0;
                st.ChannelPendingUntil = 0;
                st.ChannelEchoed = false;
            }
            if (changed || paused != wasPaused || !enabled) st.InfoDirty = true;
        }
        if (!enabled)
        {
            await ReleaseAutoCastAsync(player, st);
            return AutoCastStatus(player, st);
        }
        if (paused)
        {
            if (!wasPaused) await ReleaseAutoCastAsync(player, st);
            lock (st.Gate) st.Note = "已暂停（面板输入框或系统界面打开）";
            return AutoCastStatus(player, st);
        }
        EnsureAutoCastDriver(player, st);
        return AutoCastStatus(player, st);
    }

    /// <summary>Runs one pass per area frame (about every 15-30 ms) while enabled; the panel only heartbeats config.</summary>
    void EnsureAutoCastDriver(Player player, AutoCastState st)
    {
        lock (st.Gate)
        {
            if (st.DriverRunning) return;
            st.DriverRunning = true;
        }
        CancellationToken token = _autoCastCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    bool enabled, paused;
                    lock (st.Gate)
                    {
                        enabled = st.Enabled;
                        paused = st.Paused;
                    }
                    if (!enabled || Environment.TickCount64 - Interlocked.Read(ref st.LastSeenTicks) > 1500
                        || player.Closed || player.LeavingArea)
                        break;
                    if (paused)
                    {
                        try { await Task.Delay(120, token); } catch (OperationCanceledException) { break; }
                        continue;
                    }
                    try
                    {
                        await player.Frames.Run(async () => { await AutoCastPassV2Async(player, st); });
                    }
                    catch (OperationCanceledException) { break; }
                    catch (Exception e)
                    {
                        lock (st.Gate) st.Note = "执行失败：" + e.Message;
                    }
                    try { await Task.Delay(12, token); } catch (OperationCanceledException) { break; }
                }
            }
            finally
            {
                bool stopping = false;
                lock (st.Gate)
                {
                    st.DriverRunning = false;
                    if (st.Enabled && (Environment.TickCount64 - Interlocked.Read(ref st.LastSeenTicks) > 1500
                        || player.Closed || player.LeavingArea))
                    {
                        st.Enabled = false;
                        stopping = true;
                    }
                }
                if (stopping || !st.Enabled)
                {
                    try { _ = ReleaseAutoCastAsync(player, st); } catch (Exception) { }
                }
            }
        });
    }

    async Task ReleaseAutoCastAsync(Player player, AutoCastState st)
    {
        try
        {
            await player.Frames.Run(() =>
            {
                EndAutoChannel(player, st, "停止自动施法");
                lock (st.Gate)
                {
                    st.Cursor = 0;
                    st.ChannelPendingUntil = 0;
                    st.BusyUntil = 0;
                    st.ChannelEchoed = false;
                }
                return Task.CompletedTask;
            });
        }
        catch (Exception)
        {
            lock (st.Gate)
            {
                st.ChannelSlot = -1;
                st.ChannelSkill = 0;
                st.ChannelPendingUntil = 0;
                st.BusyUntil = 0;
                st.ChannelEchoed = false;
            }
        }
    }

    byte[] AutoCastStatus(Player player, AutoCastState st)
    {
        var attempts = new JsonObject();
        lock (st.Gate)
        {
            for (int slot = 0; slot < st.Slots.Length; slot++)
                if (st.Slots[slot]) attempts[slot.ToString()] = st.Attempts[slot];
            return Serialize(new
            {
                ok = true,
                enabled = st.Enabled,
                paused = st.Paused,
                targetId = st.TargetId,
                targetName = st.TargetName,
                targetHp = st.TargetHp,
                targetMaxHp = st.TargetMaxHp,
                totalCasts = st.TotalCasts,
                channelSlot = st.ChannelSlot,
                channelSkill = st.ChannelSkill,
                intervalMs = st.LastPeriodMs,
                lastPeriodMs = st.LastPeriodMs,
                lastRange = st.LastRangeCells,
                freqPct = st.FreqPct,
                note = st.Note,
                attempts,
            });
        }
    }

    void EndAutoChannel(Player player, AutoCastState st, string why)
    {
        ushort skill;
        int slot;
        lock (st.Gate)
        {
            slot = st.ChannelSlot;
            skill = st.ChannelSkill;
            st.ChannelSlot = -1;
            st.ChannelSkill = 0;
            st.ChannelPendingUntil = 0;
            st.ChannelEchoed = false;
        }
        if (slot < 0 || skill == 0) return;
        if (player.Closed || player.LeavingArea) return;
        if (player.ChannelSkill != skill) return;
        try
        {
            int generation = player.ChannelGeneration;
            ushort sequence = player.ChannelSkillSequence;
            Game.ChannelReleased(player, Game.AreaTime(player));
            if (!player.Connection.LockstepClient)
                _ = Game.EmitPredictiveChannelFinished(player, generation, sequence);
            lock (st.Gate) st.Note = "已松开引导：" + why;
        }
        catch (Exception e)
        {
            lock (st.Gate) st.Note = "结束引导失败：" + e.Message;
        }
    }

    static bool AutoDummyName(string name) =>
        name.Contains("木桩", StringComparison.Ordinal) || name.Contains("Dummy", StringComparison.OrdinalIgnoreCase);

    /// <summary>Nearest living hostile monster whose centre is strictly inside <paramref name="rangeCells"/> of the
    /// player (no body-size tolerance: a monster at range + 1 cell is outside, matching the panel's client hold) and,
    /// when <paramref name="visible"/> is not null, that the client panel currently sees on screen.</summary>
    static bool FindAutoTarget(Player player, int rangeCells, IReadOnlySet<uint>? visible, bool excludeDummy, double now,
        out uint targetId, out SpawnedMonster? target, out string targetName, out double distance)
    {
        targetId = 0;
        target = null;
        targetName = "";
        distance = 0;
        (int X, int Y) here = player.Walk.Position(now);
        double best = double.MaxValue;
        foreach (var (id, m) in player.Area.Monsters)
        {
            if (visible is not null && !visible.Contains(id)) continue;
            if (m is not { Hostile: true, Dead: false, Life: > 0 } || m.OwnerId is not null) continue;
            if (m.WorldHidden || !Game.MonsterShown(player, id) || Game.MonsterAsleep(player, id)) continue;
            try { if (!m.CanFight(player)) continue; } catch (Exception) { }
            string label = m.Label ?? "";
            if (excludeDummy && AutoDummyName(label)) continue;
            (int X, int Y) pos = m.Walk.Position(now);
            double dx = pos.X - here.X, dy = pos.Y - here.Y;
            double d = Math.Sqrt(dx * dx + dy * dy);
            if (d > rangeCells + 0.01) continue;
            if (d >= best) continue;
            best = d;
            targetId = id;
            target = m;
            targetName = string.IsNullOrWhiteSpace(label) ? ("#" + id) : label;
            distance = d;
        }
        return target is not null;
    }

    static void SetAutoTargetStatus(AutoCastState st, uint targetId, SpawnedMonster target, string targetName)
    {
        lock (st.Gate)
        {
            st.TargetId = targetId;
            st.TargetName = targetName;
            st.TargetHp = (int)Math.Clamp(target.Life, 0, int.MaxValue);
            st.TargetMaxHp = (int)Math.Clamp(target.MaxLife, 0, int.MaxValue);
        }
    }

    static void ClearAutoTargetStatus(AutoCastState st)
    {
        lock (st.Gate)
        {
            st.TargetId = 0;
            st.TargetName = "";
            st.TargetHp = 0;
            st.TargetMaxHp = 0;
        }
    }

    /// <summary>Rebuilds the per-slot cadence/range/behaviour table; refreshed at most every 300 ms so live buffs
    /// (cast/attack speed, cooldowns, area of effect, projectile range modifiers) update the schedule shortly after
    /// they start or end without rebuilding the supported-skill stats on every frame.</summary>
    void RefreshAutoCastSlots(Player player, AutoCastState st, bool[] slots, int[] modes, bool[] nativeSlots, bool force)
    {
        long tick = Environment.TickCount64;
        lock (st.Gate)
        {
            if (!force && !st.InfoDirty && tick - st.InfoTicks < 300) return;
            st.InfoDirty = false;
            st.InfoTicks = tick;
        }
        var skills = Game.SkillsFor(player);
        byte weaponSet = Game.ItemsOf(player).WeaponSet;
        var save = CharacterSaves.Load(Program.CharacterName(player));
        ushort[] barIds = Game.SkillBarIds(player, CharacterSaves.SkillBarForSet(save, weaponSet));
        var gems = Game.GemSkillEffects(player).ToList();
        var infos = new AutoCastSlot[13];
        for (int slot = 0; slot < 13; slot++)
        {
            var info = new AutoCastSlot();
            infos[slot] = info;
            if (!slots[slot]) continue;
            if (nativeSlots[slot])
            {
                // Held channels and held-repeat attacks (Cyclone, Flicker Strike) are driven by the client's own
                // held-key input from the panel: it presses/releases the real key so the game itself follows the
                // cursor, plays the animation and pays costs. The server must not also cast them.
                info.SkipReason = "客户端原生长按驱动（面板负责）";
                continue;
            }
            ushort id = slot < barIds.Length ? barIds[slot] : (ushort)0;
            if (id == 0)
            {
                info.SkipReason = "空槽位";
                continue;
            }
            var gem = gems.FirstOrDefault(g => g.Id == id);
            if (string.IsNullOrEmpty(gem.Name))
            {
                info.SkipReason = "默认攻击/基础动作（不自动施放）";
                continue;
            }
            int effect = gem.Effect;
            bool attack = skills.IsAttack(effect);
            bool spell = skills.IsSpell(effect) && !attack;
            bool channelled = skills.IsChannelled(effect);
            bool movement = skills.IsMovement(effect);
            bool instant = skills.IsInstant(effect);
            info.SkillId = id;
            info.Effect = effect;
            info.Name = gem.Name;
            info.Attack = attack;
            info.Spell = spell;
            info.Channelled = channelled;
            info.Movement = movement;
            info.Instant = instant;
            info.TornadoShot = string.Equals(skills.EffectId(effect), "TornadoShot", StringComparison.Ordinal);
            if (info.TornadoShot) EnsureAutoTornadoShotVisual(effect);
            int mode = modes[slot];
            bool wantHold = channelled && (mode == 2 || mode == 0);
            if (channelled && !wantHold)
            {
                info.SkipReason = "引导技能需「自动」或「长按」模式（点按模式不启动引导）";
                continue;
            }
            try
            {
                IReadOnlyDictionary<uint, int> own = Game.SupportedSkill(player, id).Stats;
                IReadOnlyDictionary<uint, int> merged = Game.SupportedStats(player, id);
                info.Aura = skills.IsAura(effect);
                info.Reservation = Game.SupportedReservationCost(player, id) is not null
                    || info.Aura || skills.HasType(effect, "Stance");
                info.Self = instant || info.Aura || info.Reservation;
                info.CastMs = attack ? 0 : Math.Max(0, Game.CastMs(player, effect, id) ?? 0);
                info.PeriodMs = AutoSkillPeriodMs(player, id, effect, attack, instant, channelled);
                if (instant && !channelled)
                {
                    int buffMs = AutoSkillBuffDurationMs(player, effect, own);
                    if (buffMs > info.PeriodMs) info.PeriodMs = buffMs;
                }
                info.CooldownMs = Game.CooldownForSkill(player, id) is { } cd
                    ? (int)Math.Clamp(Math.Ceiling(cd.EffectiveSeconds() * 1000), 0, int.MaxValue) : 0;
                info.RangeCells = AutoSkillRangeCells(player, skills, id, effect, attack, spell, channelled,
                    skills.IsSelfTargeted(effect), skills.IsNova(effect), skills.IsArea(effect), own, merged);
                info.Hold = wantHold;
                info.Usable = true;
            }
            catch (Exception e)
            {
                info.SkipReason = "读取技能数据失败：" + e.Message;
            }
        }
        lock (st.Gate)
        {
            for (int i = 0; i < 13; i++) st.Info[i] = infos[i];
            st.InfoDirty = false;
            st.InfoTicks = tick;
        }
    }

    void FireInstantCast(Player player, AutoCastState st, int slot, ushort skillId, string name,
        int effect, bool self, uint targetId, (int X, int Y) cell)
    {
        async Task Run()
        {
            try
            {
                var skills = Game.SkillsFor(player);
                if (InstantLocationSkill.Supported(skills, effect))
                {
                    (int X, int Y) aim = cell;
                    if (player.Area.Monsters.TryGetValue(targetId, out SpawnedMonster? target))
                        aim = target.Walk.Position(Game.AreaTime(player));
                    await Game.UseInstantSkillAtLocation(player, skillId, ((uint)aim.X, (uint)aim.Y), targetId);
                }
                else
                {
                    await Game.UseInstantSkill(player, skillId, self ? player.Id : targetId, cell);
                }
            }
            catch (Exception e)
            {
                lock (st.Gate) st.Note = $"施放 {name} 失败：{e.Message}";
            }
        }
        _ = Run();
    }
}
