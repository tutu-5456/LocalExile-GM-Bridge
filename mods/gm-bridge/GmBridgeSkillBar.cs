using System.Text.Json.Nodes;
using GameServer.Core;
using GameServer.Core.Saves;

namespace LocalExile.Mods.GmBridge;

/// <summary>
/// Read-only skill-bar snapshot for the in-game panel's auto-cast page. Slot order follows
/// <c>InstanceProtocol.SkillBarSlots</c>: 0 = left mouse, 1 = middle mouse, 2 = right mouse, 3-7 = Q W E R T,
/// 8-12 the remaining slots. Reads the player's live bar (weapon-set aware), never writes.
///
/// Each slot also reports the live release cadence and maximum target range the auto-cast scheduler uses:
/// cast/attack/channel timing and cooldowns from the supported skill's stats (so active buffs are counted), and
/// the skill's reach (projectile flight range from the resolved projectile profile, melee reach + area radius, or
/// the buff-scaled area radius for self-centred skills). This endpoint only reports; casting happens in
/// <see cref="GmBridgeMod.AutoCastPassV2Async"/> on the area frame.
/// </summary>
public sealed partial class GmBridgeMod
{
    static readonly string[] SkillBarSlotKeys =
        ["LMB", "MMB", "RMB", "Q", "W", "E", "R", "T", "Slot9", "Slot10", "Slot11", "Slot12", "Slot13"];

    byte[] SkillBarJson(Player player)
    {
        var skills = Game.SkillsFor(player);
        byte weaponSet = Game.ItemsOf(player).WeaponSet;
        var save = CharacterSaves.Load(Program.CharacterName(player));
        var saved = CharacterSaves.SkillBarForSet(save, weaponSet);
        ushort[] ids = Game.SkillBarIds(player, saved);
        var gems = Game.GemSkillEffects(player).ToList();
        var slots = new JsonArray();
        for (int slot = 0; slot < ids.Length; slot++)
        {
            ushort id = ids[slot];
            var gem = gems.FirstOrDefault(g => g.Id == id);
            int effectRow = -1;
            string name = "", effectId = "";
            if (id != 0)
            {
                if (!string.IsNullOrEmpty(gem.Name))
                {
                    effectRow = gem.Effect;
                    name = gem.Name;
                    effectId = skills.EffectId(effectRow) ?? "";
                }
                else
                {
                    // Basic actions (Move etc.) have an ActionTypes row instead of a GrantedEffects row.
                    string? actionName = skills.ActionName(id);
                    string? effect = Game.SkillEffectId(player, id);
                    if (effect is not null)
                    {
                        effectId = effect;
                        effectRow = skills.EffectRow(effect);
                    }
                    name = actionName ?? effect ?? "";
                }
            }
            bool hasRow = effectRow >= 0;
            int periodMs = 0, range = 0, cooldownMs = 0, remainingMs = 0;
            bool reservation = false, manaOk = false;
            if (id != 0 && hasRow)
            {
                try
                {
                    bool attack = skills.IsAttack(effectRow);
                    bool instant = skills.IsInstant(effectRow);
                    bool channelled = skills.IsChannelled(effectRow);
                    bool spell = skills.IsSpell(effectRow) && !attack;
                    bool area = skills.IsArea(effectRow);
                    bool selfTargeted = skills.IsSelfTargeted(effectRow);
                    bool nova = skills.IsNova(effectRow);
                    IReadOnlyDictionary<uint, int> own, merged;
                    if (!string.IsNullOrEmpty(gem.Name))
                    {
                        own = Game.SupportedSkill(player, id).Stats;
                        merged = Game.SupportedStats(player, id);
                    }
                    else
                    {
                        own = skills.EffectStats(effectRow, gem.Level > 0 ? gem.Level : 1, gem.Quality)
                            .ToDictionary(kv => kv.Item1, kv => kv.Item2);
                        merged = own;
                    }
                    periodMs = AutoSkillPeriodMs(player, id, effectRow, attack, instant, channelled);
                    if (instant && !channelled)
                    {
                        int buffMs = AutoSkillBuffDurationMs(player, effectRow, own);
                        if (buffMs > periodMs) periodMs = buffMs;
                    }
                    range = AutoSkillRangeCells(player, skills, id, effectRow, attack, spell, channelled,
                        selfTargeted, nova, area, own, merged);
                    var plan = Game.CooldownForSkill(player, id);
                    if (plan is { } cd)
                        cooldownMs = (int)Math.Clamp(Math.Ceiling(cd.EffectiveSeconds() * 1000), 0, int.MaxValue);
                    if (Game.SingleUseState(player, effectRow, id) is { Ready: false } state)
                    {
                        double rem = state.RemainingSeconds;
                        remainingMs = double.IsFinite(rem)
                            ? (int)Math.Clamp(Math.Ceiling(rem * 1000), 0, int.MaxValue) : -1;
                    }
                    if (!string.IsNullOrEmpty(gem.Name))
                    {
                        reservation = Game.SupportedReservationCost(player, id) is not null
                            || skills.IsAura(effectRow) || skills.HasType(effectRow, "Stance");
                        manaOk = Game.CanPaySkillCost(player, id);
                    }
                }
                catch (Exception)
                {
                    // A malformed/non-castable bar entry still appears with its name; the scheduler skips it.
                }
            }
            slots.Add(new JsonObject
            {
                ["slot"] = slot,
                ["key"] = slot < SkillBarSlotKeys.Length ? SkillBarSlotKeys[slot] : "Slot" + (slot + 1),
                ["skillId"] = id,
                ["effect"] = effectId,
                ["name"] = name,
                ["hasRow"] = hasRow,
                ["channelled"] = hasRow && skills.IsChannelled(effectRow),
                // Native held-key skills: channelled skills (Cyclone, ...) and Flicker Strike. The panel drives these
                // by holding the real skill key on the client when a monster is in range, so the game itself runs the
                // held channel / repeated attack (cursor-following movement, animation, costs and cooldown).
                ["nativeHold"] = hasRow && !string.IsNullOrEmpty(gem.Name)
                    && (skills.IsChannelled(effectRow) || effectId == "FlickerStrike"),
                ["instant"] = hasRow && skills.IsInstant(effectRow),
                ["aura"] = hasRow && skills.IsAura(effectRow),
                ["attack"] = hasRow && skills.IsAttack(effectRow),
                ["spell"] = hasRow && skills.IsSpell(effectRow),
                ["movement"] = hasRow && skills.IsMovement(effectRow),
                ["manuallyCasted"] = hasRow && skills.IsManuallyCasted(effectRow),
                ["empty"] = id == 0,
                ["periodMs"] = periodMs,
                ["range"] = range,
                ["cooldownMs"] = cooldownMs,
                ["remainingMs"] = remainingMs,
                ["reservation"] = reservation,
                ["manaOk"] = manaOk,
            });
        }
        return Serialize(new
        {
            ok = true,
            weaponSet,
            slotCount = ids.Length,
            slots,
        });
    }

    /// <summary>The skill's own release period in ms at the player's live stats (buff- and support-inclusive):
    /// the channel hit interval for channelled skills, the supported attack time for attacks, the server cast
    /// duration for spells, and a small floor for instant skills without a cast time (their cooldown gates them).</summary>
    static int AutoSkillPeriodMs(Player player, ushort skillId, int effect, bool attack, bool instant, bool channelled)
    {
        double ms = 0;
        try
        {
            if (channelled && Game.SupportedChannelSeconds(player, skillId) is double channel and > 0
                && double.IsFinite(channel))
                ms = channel * 1000;
            if (ms <= 0 && attack)
            {
                double seconds = Game.SupportedAttackSeconds(player, skillId);
                if (seconds > 0 && double.IsFinite(seconds)) ms = seconds * 1000;
            }
            if (ms <= 0 && !attack && !instant && !channelled)
            {
                int? cast = Game.CastMs(player, effect, skillId);
                if (cast is > 0) ms = cast.Value;
            }
        }
        catch (Exception)
        {
            // Fall through to the floor: an unsupported timing still gets a safe retry period.
        }
        if (!(ms > 0) || !double.IsFinite(ms)) ms = 100;
        return (int)Math.Ceiling(Math.Clamp(ms, 33, 60000));
    }

    /// <summary>An instant skill's own buff duration in ms (live buffs included) when its data defines one; 0 when it
    /// has no duration. Instant self-buffs (Blood Rage, guard skills, ...) are released once per duration instead of
    /// on every server frame.</summary>
    static int AutoSkillBuffDurationMs(Player player, int effect, IReadOnlyDictionary<uint, int> own)
    {
        try
        {
            int baseMs = own.GetValueOrDefault(Stat.BaseSkillEffectDuration);
            if (baseMs <= 0) return 0;
            var playerStats = Game.PlayerStatValues(player);
            var kinds = Game.DurationKinds(player, effect);
            double seconds = SkillDurationModifiers.Seconds(baseMs,
                key => playerStats.GetValueOrDefault(key), key => own.GetValueOrDefault(key), kinds);
            return seconds > 0 && double.IsFinite(seconds)
                ? (int)Math.Clamp(Math.Ceiling(seconds * 1000), 100, 60000) : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>A skill's maximum targeting range in cells from the caster, at the player's live stats (so active
    /// buffs such as increased area and projectile range modifiers are counted):
    /// a projectile skill uses its resolved projectile flight range; a melee attack uses weapon reach plus its area
    /// radius; a self-centred skill (self-targeted/nova) uses its area radius; any other skill uses the standard
    /// 150-cell reach or its area radius when larger.</summary>
    static int AutoSkillRangeCells(Player player, SkillCatalog skills, ushort skillId, int effect,
        bool attack, bool spell, bool channelled, bool selfTargeted, bool nova, bool area,
        IReadOnlyDictionary<uint, int> own, IReadOnlyDictionary<uint, int> merged)
    {
        try
        {
            double range = 0;
            if (skills.IsProjectile(effect) && AutoProjectileRange(player, effect, merged) is double shot and > 0)
                range = shot;
            else if (attack)
            {
                var weapon = Game.WeaponFor(player);
                int reach = Game.MeleeSkillReach(player, weapon, effect, own);
                int radius = area && !skills.IsStrike(effect)
                    ? Math.Max(0, Game.SkillRadius(player, own, spell, effect)) : 0;
                range = Math.Max(1, reach + radius + 2);
            }
            else
            {
                int aoe = area || selfTargeted || nova || channelled
                    ? Math.Max(0, Game.SkillRadius(player, own, spell, effect)) : 0;
                // Self-centred skills only reach their (buff-scaled) radius; aimed skills can land at the standard
                // 150-cell reach plus the radius their blast/AoE covers beyond the aimed point.
                range = selfTargeted || nova ? Math.Max(1, aoe) : Math.Max(150 + aoe, aoe);
            }
            return (int)Math.Clamp(Math.Ceiling(range), 1, 1000);
        }
        catch (Exception)
        {
            return 150;
        }
    }

    static double AutoProjectileRange(Player player, int effect, IReadOnlyDictionary<uint, int> merged)
    {
        try
        {
            var definition = Game.ResolveProjectileDefinition(effect);
            if (definition is null) return 0;
            int Get(uint key) => merged.GetValueOrDefault(key);
            bool arrows = false;
            try { arrows = Game.ArrowsFor(player, effect); } catch (Exception) { }
            var profile = definition.Parameters.Resolve(Get, 1, arrows);
            return profile.Range;
        }
        catch (Exception)
        {
            return 0;
        }
    }
}
