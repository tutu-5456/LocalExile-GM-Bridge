using System.Collections.Concurrent;
using System.Reflection;
using GameServer.Core;
using GameServer.Core.Projectiles;
using GameServer.Core.Protocol.Instance;

namespace LocalExile.Mods.GmBridge;

/// <summary>
/// Auto-cast driver (route B, local test build). Each pass runs on the player's area frame and asks the game's own
/// admission gates whether a selected skill-bar slot may be used right now:
/// attacks go through <c>Game.TryBeginAttackUse</c> (native attack timer, cooldown, cooldown-bypass charges and the
/// real mana/life/ES/rage payment); spells with a cooldown plan through <c>Game.TryBeginSkillCooldownUse</c>; spells
/// without a cooldown plan through <c>Game.CastGemSkill</c> (the pipeline pays); instant skills through
/// <c>Game.UseInstantSkill</c>; held channels through the cast pipeline plus the channel loop's own per-tick cost.
/// A slot is never cast while it is cooling down, unaffordable or without a living monster inside the skill's live
/// maximum range (buffs included); attacks are retried every pass and go out the moment the native attack timer
/// allows them. No synthetic mouse/keyboard input is produced, so manual movement keeps working; a held channel
/// (Cyclone included) is only held while a target is in range and is released when it dies or leaves.
/// </summary>
public sealed partial class GmBridgeMod
{
    /// <summary>Server-forced action sequences for the local player carry a negative (signed) value: the predictive
    /// client then builds and runs that action itself (animation), as it does for other objects' actions, instead of
    /// merely treating it as an input confirmation. One distinct value per slot so two channels never collide.</summary>
    const ushort HoldActionSequenceBase = 0xFFF0;
    static ushort HoldActionSequence(int slot) => (ushort)(HoldActionSequenceBase + (slot & 0x0F));

    // Tornado Shot's recipe hides its arrow objects (HideVisual) because a normal cast is predicted and drawn by the
    // client itself. A server-cast slot has no client action, so the arrow would be invisible: unwrap this one recipe
    // for a short window around our own direct casts so the server's projectile simulation sends its normal visual
    // arrow objects (primary arrow + secondary fan) instead. The player stays in no action, so walking is unaffected.
    static long _autoUnhideShotVisualUntil;
    static readonly ConcurrentDictionary<int, bool> _autoShotVisualPatched = new();
    static int _autoShotVisualLogState;

    static ProjectileProfile AutoUnhideProjectileVisual(ProjectileProfile p)
    {
        ProjectileEmissionRecipe? end = p.EndEmission;
        if (end is not null) end = end with { Child = AutoUnhideProjectileVisual(end.Child) };
        ProjectileEmissionRecipe? travel = p.TravelEmission;
        if (travel is not null) travel = travel with { Child = AutoUnhideProjectileVisual(travel.Child) };
        return p with
        {
            HideVisual = false,
            HidePredictedVisual = false,
            EndEmission = end,
            TravelEmission = travel,
        };
    }

    /// <summary>Wraps the cached Tornado Shot projectile recipe once per mod load: its resolver returns the normal
    /// profile, except inside the short window around our own direct casts it clears HideVisual on the primary and
    /// its child fan so the server's own projectile simulation sends the arrow visuals. The base recipe is kept in
    /// AppDomain data so a hot reload wraps the original again instead of stacking wrappers.</summary>
    static void EnsureAutoTornadoShotVisual(int effect)
    {
        if (!_autoShotVisualPatched.TryAdd(effect, true)) return;
        try
        {
            var field = typeof(Game).GetField("ProjectileRecipes", BindingFlags.NonPublic | BindingFlags.Static);
            if (field?.GetValue(null) is not ConcurrentDictionary<int, Game.ProjectileSkillDefinition?> recipes)
            {
                if (Interlocked.Exchange(ref _autoShotVisualLogState, 2) == 0)
                    Console.WriteLine("[gateway] gm-bridge: Tornado Shot visual unwrap unavailable (no ProjectileRecipes)");
                return;
            }
            string baseKey = "gm-bridge.tornado-shot-base." + effect;
            var baseDef = AppDomain.CurrentDomain.GetData(baseKey) as Game.ProjectileSkillDefinition;
            if (baseDef is null)
            {
                if (!recipes.TryGetValue(effect, out var existing) || existing is null)
                    existing = Game.ResolveProjectileDefinition(effect);
                if (existing is null) return;
                baseDef = existing;
                AppDomain.CurrentDomain.SetData(baseKey, baseDef);
            }
            var original = baseDef.Parameters.Resolve;
            recipes[effect] = baseDef with
            {
                Parameters = new Game.ProjectileSkillParameters((get, speed, arrows) =>
                {
                    var p = original(get, speed, arrows);
                    return Environment.TickCount64 <= Volatile.Read(ref _autoUnhideShotVisualUntil)
                        ? AutoUnhideProjectileVisual(p) : p;
                })
            };
            if (Interlocked.Exchange(ref _autoShotVisualLogState, 1) == 0)
                Console.WriteLine($"[gateway] gm-bridge: Tornado Shot server visual unwrap installed (effect {effect})");
        }
        catch (Exception e)
        {
            if (Interlocked.Exchange(ref _autoShotVisualLogState, 2) == 0)
                Console.WriteLine($"[gateway] gm-bridge: Tornado Shot server visual unwrap failed: {e.Message}");
        }
    }

    /// <summary>The slot's release interval after the panel's custom-frequency multiplier (attacks and spells only;
    /// channelled tick intervals, instant buff durations and reservation skills keep their native timing).</summary>
    static double AutoEffectivePeriodSec(AutoCastState st, AutoCastSlot info)
    {
        double native = info.PeriodSec;
        if (info.Instant || info.Reservation || info.Channelled) return native;
        int pct;
        lock (st.Gate) pct = st.FreqPct;
        if (pct <= 0) pct = 100;
        return Math.Max(0.033, native * 100.0 / pct);
    }

    async Task AutoCastPassV2Async(Player player, AutoCastState st)
    {
        if (Interlocked.Exchange(ref st.Busy, 1) != 0) return;
        try
        {
            long tick = Environment.TickCount64;
            double now = Game.AreaTime(player);
            bool enabled, paused, excludeDummy, nativeHolding;
            var slots = new bool[13];
            var modes = new int[13];
            var nativeSlots = new bool[13];
            HashSet<uint>? visible;
            lock (st.Gate)
            {
                enabled = st.Enabled;
                paused = st.Paused;
                excludeDummy = st.ExcludeDummy;
                nativeHolding = st.NativeHolding;
                Array.Copy(st.Slots, slots, slots.Length);
                Array.Copy(st.Modes, modes, modes.Length);
                Array.Copy(st.Native, nativeSlots, nativeSlots.Length);
                // null: panel does not report screen visibility (no filter); stale report: treat as an empty screen so a
                // stalled heartbeat can never let the server cast blind.
                if (st.VisibleIds is null) visible = null;
                else if (Environment.TickCount64 - st.VisibleTicks > 1200) visible = new HashSet<uint>();
                else visible = new HashSet<uint>(st.VisibleIds);
            }
            if (!enabled)
            {
                Volatile.Write(ref _autoUnhideShotVisualUntil, 0);
                EndAutoChannel(player, st, "已关闭");
                return;
            }
            if (paused)
            {
                Volatile.Write(ref _autoUnhideShotVisualUntil, 0);
                EndAutoChannel(player, st, "已暂停");
                lock (st.Gate) st.Note = "已暂停（面板输入框或系统界面打开）";
                return;
            }
            if (player.Closed || player.LeavingArea || player.PlayerLife == 0 || player.Paused)
            {
                Volatile.Write(ref _autoUnhideShotVisualUntil, 0);
                EndAutoChannel(player, st, "角色不可施放");
                lock (st.Gate) st.Note = "角色不可施放（死亡/切换区域/暂停）";
                return;
            }
            // The panel is holding a native key down (client-side held Cyclone / Flicker Strike, or any other panel-
            // driven hold). The game is running that held action itself; any server-side cast would interrupt it, so
            // stay out of the way until the panel lets the key go.
            if (nativeHolding)
            {
                Volatile.Write(ref _autoUnhideShotVisualUntil, 0);
                EndAutoChannel(player, st, "客户端原生长按");
                ClearAutoTargetStatus(st);
                lock (st.Gate) st.Note = "客户端原生长按中（面板驱动引导/连击）";
                return;
            }

            RefreshAutoCastSlots(player, st, slots, modes, nativeSlots, force: false);
            AutoCastSlot[] infos;
            lock (st.Gate) infos = st.Info;

            // A held channel owns the action while it runs; keep the slot that is already channelling when possible.
            int holdSlot = -1;
            int channelSlot;
            lock (st.Gate) channelSlot = st.ChannelSlot;
            if (channelSlot >= 0 && channelSlot < 13 && slots[channelSlot] && infos[channelSlot] is { Usable: true, Hold: true })
                holdSlot = channelSlot;
            else
            {
                for (int i = 0; i < slots.Length; i++)
                    if (slots[i] && infos[i] is { Usable: true, Hold: true })
                    {
                        holdSlot = i;
                        break;
                    }
            }
            if (holdSlot >= 0)
            {
                RunHoldSlot(player, st, holdSlot, infos[holdSlot], visible, excludeDummy, now, tick);
                return;
            }
            if (st.ChannelSlot >= 0 || st.ChannelSkill != 0)
                EndAutoChannel(player, st, "槽位已切换");

            int start;
            lock (st.Gate) start = st.Cursor % 13;
            string lastReason = "";
            bool anyUsable = false;
            bool anyOutOfMana = false, anyOnCooldown = false, anyWaiting = false, anyNoTarget = false;
            for (int step = 0; step < 13; step++)
            {
                int slot = (start + step) % 13;
                if (!slots[slot] || nativeSlots[slot]) continue;
                AutoCastSlot info = infos[slot];
                if (info is not { Usable: true } || info.Hold) continue;
                anyUsable = true;

                // Persistent reservation skills (auras, heralds, banners, aspects, ...): switch on once and leave on;
                // never re-cast an active aura, or the game's toggle would switch it back off.
                if (info.Reservation)
                {
                    double retryAt;
                    bool done;
                    lock (st.Gate)
                    {
                        retryAt = st.NextTryAt[slot];
                        done = st.ReservationDone[slot];
                    }
                    if (now < retryAt || done) continue;
                    if (player.Auras.ContainsKey(info.SkillId))
                    {
                        lock (st.Gate) st.ReservationDone[slot] = true;
                        continue;
                    }
                    (int X, int Y) pcell = player.Walk.Position(now);
                    bool ok = FireSlotCast(player, st, slot, info, now, pcell, pcell, player.Id);
                    lock (st.Gate)
                    {
                        if (ok)
                        {
                            st.Cursor = (slot + 1) % 13;
                            st.Attempts[slot]++;
                            st.TotalCasts++;
                            st.LastCastTicks = tick;
                            st.LastPeriodMs = info.PeriodMs;
                            st.LastRangeCells = info.RangeCells;
                            st.NextTryAt[slot] = now + 1.5;
                            if (!info.Aura) st.ReservationDone[slot] = true;
                            st.Note = $"激活增益：{info.Name}";
                        }
                        else
                        {
                            st.NextTryAt[slot] = now + 0.5;
                            st.Note = $"激活增益未就绪：{info.Name}";
                        }
                    }
                    if (ok) return;
                    continue;
                }

                // Movement-only skills (Flicker Strike, Leap Slam, Dash, ...): never auto-cast while the player is
                // walking under mouse control; as soon as the walk stops, lock the nearest enemy in range and cast.
                // A movement channel (Cyclone) is excluded here: it keeps being held while moving.
                if (info.Movement && !info.Channelled && player.Walk.Moving(now))
                {
                    anyWaiting = true;
                    lastReason = $"移动中不施放位移技能：{info.Name}（停下后自动施放）";
                    continue;
                }

                double nextTry;
                lock (st.Gate) nextTry = st.NextTryAt[slot];
                if (now < nextTry)
                {
                    anyWaiting = true;
                    continue;
                }
                if (info.CooldownMs > 0 && Game.SingleUseState(player, info.Effect, info.SkillId) is { Ready: false } cdState)
                {
                    anyOnCooldown = true;
                    double rem = cdState.RemainingSeconds;
                    lastReason = double.IsFinite(rem)
                        ? $"冷却中：{info.Name}（剩余 {rem * 1000:0} ms）"
                        : $"冷却中：{info.Name}";
                    continue;
                }

                // Every non-channel skill is gated by its native release interval scaled by the custom frequency
                // multiplier; attacks then additionally go through the game's attack-timer admission.
                {
                    double lastCast;
                    lock (st.Gate) lastCast = st.LastCastAt[slot];
                    if (now - lastCast < AutoEffectivePeriodSec(st, info) - 0.002)
                    {
                        anyWaiting = true;
                        continue;
                    }
                }

                if (!FindAutoTarget(player, info.RangeCells, visible, excludeDummy, now,
                        out uint targetId, out SpawnedMonster? target, out string targetName, out double distance))
                {
                    anyNoTarget = true;
                    string scope = visible is null ? "最大范围内没有怪物"
                        : visible.Count == 0 ? "屏幕上没有可见的存活怪物"
                        : "最大范围内没有屏幕可见的存活怪物";
                    lastReason = $"{scope}，不施放：{info.Name}（范围 {info.RangeCells} 格）";
                    continue;
                }
                if (!Game.CanPaySkillCost(player, info.SkillId))
                {
                    anyOutOfMana = true;
                    lastReason = $"蓝耗不足：{info.Name}（当前蓝量 {player.PlayerMana}）";
                    continue;
                }
                SetAutoTargetStatus(st, targetId, target!, targetName);
                (int X, int Y) cell = player.Walk.Position(now);
                (int X, int Y) to = target!.Walk.Position(now);
                bool admitted = FireSlotCast(player, st, slot, info, now, cell,
                    info.Self ? cell : to, info.Self ? player.Id : targetId);
                if (admitted)
                {
                    lock (st.Gate)
                    {
                        st.Cursor = (slot + 1) % 13;
                        st.Attempts[slot]++;
                        st.TotalCasts++;
                        st.LastCastTicks = tick;
                        st.LastCastAt[slot] = now;
                        st.NextTryAt[slot] = 0;
                        double effMs = AutoEffectivePeriodSec(st, info) * 1000;
                        st.LastPeriodMs = (int)Math.Round(effMs);
                        st.LastRangeCells = info.RangeCells;
                        st.Note = $"施放 {info.Name} → {targetName}（间隔 {effMs:0} ms · 范围 {info.RangeCells} 格 · 距离 {distance:0.0}）";
                    }
                    return;
                }
                anyWaiting = true;
                lastReason = $"未就绪：{info.Name}（原生攻击间隔/冷却/状态限制）";
                lock (st.Gate) st.NextTryAt[slot] = now + 0.02;
            }
            lock (st.Gate)
            {
                if (!anyUsable) st.Note = "已启用的槽位没有可自动施放的技能";
                else if (anyOutOfMana || anyOnCooldown || anyNoTarget || anyWaiting) st.Note = lastReason;
                else if (lastReason.Length > 0) st.Note = lastReason;
                else if (st.Note.Length == 0) st.Note = "等待施放";
            }
        }
        finally
        {
            Interlocked.Exchange(ref st.Busy, 0);
        }
    }

    void RunHoldSlot(Player player, AutoCastState st, int holdSlot, AutoCastSlot info,
        IReadOnlySet<uint>? visible, bool excludeDummy, double now, long tick)
    {
        bool hasTarget = FindAutoTarget(player, info.RangeCells, visible, excludeDummy, now,
            out uint targetId, out SpawnedMonster? target, out string targetName, out double distance);
        if (hasTarget) SetAutoTargetStatus(st, targetId, target!, targetName);
        if (player.ChannelSkill == info.SkillId && player.ChannelSkill != 0)
        {
            if (!hasTarget)
            {
                EndAutoChannel(player, st, "目标死亡或离开范围");
                ClearAutoTargetStatus(st);
                lock (st.Gate) st.Note = $"范围内没有怪物，已松开引导：{info.Name}（范围 {info.RangeCells} 格）";
                return;
            }
            (int X, int Y) aim = target!.Walk.Position(now);
            try
            {
                Game.ChannelAimedAt(player, aim.X, aim.Y, now);
                player.LastChannelUpdateAt = now;
            }
            catch (Exception e)
            {
                lock (st.Gate) st.Note = "引导瞄准失败：" + e.Message;
            }
            // Make the local predictive client build and run the held action itself so the channel has its animation
            // (Cyclone's spin): a server-forced 0x1ab with a negative sequence is run by the client, and the matching
            // 0x1ae (ChannelFinished) sent when the channel ends or is released stops it.
            if (!player.Connection.LockstepClient && player.ChannelSkillSequence == HoldActionSequence(holdSlot))
            {
                bool echoed;
                lock (st.Gate) echoed = st.ChannelEchoed;
                if (!echoed)
                {
                    lock (st.Gate) st.ChannelEchoed = true;
                    try
                    {
                        (int X, int Y) here = player.Walk.Position(now);
                        byte[] started = InstanceProtocol.ActionStarted(player.Id, here.X, here.Y, aim.X, aim.Y,
                            info.SkillId, HoldActionSequence(holdSlot), 0x0408,
                            targetObjectId: targetId != 0 ? targetId : null);
                        _ = Game.SendOwnWorldRecord(player, started, $"autocast channel animation: {info.Name}");
                    }
                    catch (Exception e)
                    {
                        lock (st.Gate) st.Note = "引导动画通知失败：" + e.Message;
                    }
                }
            }
            lock (st.Gate)
            {
                st.ChannelSlot = holdSlot;
                st.ChannelSkill = info.SkillId;
                st.LastPeriodMs = info.PeriodMs;
                st.LastRangeCells = info.RangeCells;
                st.Note = $"引导中：{info.Name} → {targetName}（每跳 {info.PeriodMs} ms · 范围 {info.RangeCells} 格 · 距离 {distance:0.0}）";
            }
            return;
        }
        if (player.ChannelSkill != 0)
        {
            lock (st.Gate) st.Note = "当前正在引导其它技能，等待结束";
            return;
        }
        if (!hasTarget)
        {
            EndAutoChannel(player, st, "目标不在");
            ClearAutoTargetStatus(st);
            lock (st.Gate)
            {
                st.ChannelSlot = -1;
                st.ChannelSkill = 0;
                st.ChannelPendingUntil = 0;
                st.ChannelEchoed = false;
                st.Note = $"最大范围内没有怪物，不施放：{info.Name}（范围 {info.RangeCells} 格）";
            }
            return;
        }
        bool pending;
        lock (st.Gate) pending = tick < st.ChannelPendingUntil;
        if (pending) return;
        if (info.CooldownMs > 0 && Game.SingleUseState(player, info.Effect, info.SkillId) is { Ready: false } channelCd)
        {
            double rem = channelCd.RemainingSeconds;
            lock (st.Gate)
            {
                st.ChannelSlot = -1;
                st.ChannelSkill = 0;
                st.Note = double.IsFinite(rem)
                    ? $"冷却中：{info.Name}（剩余 {rem * 1000:0} ms）"
                    : $"冷却中：{info.Name}";
            }
            return;
        }
        if (!Game.CanPaySkillCost(player, info.SkillId))
        {
            lock (st.Gate)
            {
                st.ChannelSlot = -1;
                st.ChannelSkill = 0;
                st.Note = $"蓝耗不足：{info.Name}（当前蓝量 {player.PlayerMana}）";
            }
            return;
        }
        if (!info.Attack)
        {
            double lastCast;
            lock (st.Gate) lastCast = st.LastCastAt[holdSlot];
            if (now - lastCast < AutoEffectivePeriodSec(st, info) - 0.002) return;
        }
        (int X, int Y) cell = player.Walk.Position(now);
        (int X, int Y) to = target!.Walk.Position(now);
        bool admitted = FireSlotCast(player, st, holdSlot, info, now, cell, to, targetId);
        lock (st.Gate)
        {
            if (admitted)
            {
                st.ChannelSlot = holdSlot;
                st.ChannelSkill = info.SkillId;
                st.ChannelPendingUntil = tick + 400;
                st.ChannelEchoed = false;
                st.Attempts[holdSlot]++;
                st.TotalCasts++;
                st.LastCastTicks = tick;
                st.LastCastAt[holdSlot] = now;
                st.LastPeriodMs = info.PeriodMs;
                st.LastRangeCells = info.RangeCells;
                st.Note = $"开始引导：{info.Name} → {targetName}（每跳 {info.PeriodMs} ms · 范围 {info.RangeCells} 格 · 距离 {distance:0.0}）";
            }
            else
            {
                st.ChannelSlot = -1;
                st.ChannelSkill = 0;
                st.ChannelPendingUntil = tick + 80;
                st.ChannelEchoed = false;
                st.Note = $"引导未就绪（攻击间隔/冷却/状态）：{info.Name}";
            }
        }
    }

    /// <summary>Hands one cast to the game's own admission for this skill type and returns whether it was accepted
    /// (for attacks and cooldown-plan spells) or launched for the pipeline to admit (plain spells, instant skills).</summary>
    bool FireSlotCast(Player player, AutoCastState st, int slot, AutoCastSlot info, double now,
        (int X, int Y) from, (int X, int Y) to, uint targetId)
    {
        if (info.Instant)
        {
            FireInstantCast(player, st, slot, info.SkillId, info.Name, info.Effect, info.Self, targetId, from);
            return true;
        }
        if (info.Attack)
        {
            CooldownUseTicket? ticket = null;
            double acceptedAt = 0;
            int action = 0;
            bool admitted;
            try
            {
                admitted = Game.TryBeginAttackUse(player, info.SkillId, info.Effect, now,
                    at =>
                    {
                        acceptedAt = at;
                        action = Interlocked.Increment(ref player.ActionCount);
                    }, out ticket);
            }
            catch (Exception e)
            {
                lock (st.Gate) st.Note = $"攻击准入失败（{info.Name}）：{e.Message}";
                return false;
            }
            if (!admitted) return false;
            if (!player.Connection.LockstepClient && !info.Hold && AutoEffectivePeriodSec(st, info) < info.PeriodSec - 1e-4 && acceptedAt > 0)
            {
                // Custom frequency above 100%: pull the shared attack timer in to the scaled interval so the native
                // admission allows the next attack at the requested faster cadence (cost/cooldown are still paid per cast).
                player.NextAttackAt = acceptedAt + AutoEffectivePeriodSec(st, info);
            }
            ushort wireSequence = info.Hold ? HoldActionSequence(slot) : (ushort)slot;
            LaunchGemCast(player, st, slot, info, from, to, targetId,
                ticket?.ActionToken ?? action, ticket, ticket?.Attack?.At ?? acceptedAt, wireSequence);
            return true;
        }
        try
        {
            var plan = Game.CooldownForSkill(player, info.SkillId);
            if (plan is not null)
            {
                CooldownUseTicket? ticket = null;
                int action = 0;
                bool admitted = Game.TryBeginSkillCooldownUse(player, info.SkillId, info.Effect, plan, instant: false,
                    () => action = Interlocked.Increment(ref player.ActionCount), out ticket);
                if (!admitted) return false;
                LaunchGemCast(player, st, slot, info, from, to, targetId,
                    ticket?.ActionToken ?? action, ticket, null,
                    info.Hold ? HoldActionSequence(slot) : (ushort)slot);
                return true;
            }
        }
        catch (Exception e)
        {
            lock (st.Gate) st.Note = $"施放准入失败（{info.Name}）：{e.Message}";
            return false;
        }
        // No cooldown plan: the cast pipeline checks and pays the cost itself (PayMana in its payment stage).
        LaunchGemCast(player, st, slot, info, from, to, targetId, null, null, null,
            info.Hold ? HoldActionSequence(slot) : (ushort)slot);
        return true;
    }

    void LaunchGemCast(Player player, AutoCastState st, int slot, AutoCastSlot info,
        (int X, int Y) from, (int X, int Y) to, uint targetId,
        int? actionToken, CooldownUseTicket? ticket, double? swingAt, ushort sequence)
    {
        if (info.TornadoShot)
        {
            // Keep the recipe's HideVisual cleared long enough for this cast's scheduled projectile release to resolve
            // its profile and emit the server-drawn arrow objects (no local player action, so no movement lock).
            Volatile.Write(ref _autoUnhideShotVisualUntil,
                Environment.TickCount64 + Math.Max(500, info.PeriodMs + 350));
        }
        async Task Run()
        {
            try
            {
                bool ok = await Game.CastGemSkill(player, info.SkillId, from, to, targetId, sequence: sequence,
                    actionToken: actionToken, cooldownUse: ticket, swingAt: swingAt);
                if (!ok)
                    lock (st.Gate) st.Note = $"施放未通过（资源/冷却/状态）：{info.Name}";
            }
            catch (Exception e)
            {
                lock (st.Gate) st.Note = $"施放 {info.Name} 失败：{e.Message}";
            }
        }
        _ = Run();
    }
}
