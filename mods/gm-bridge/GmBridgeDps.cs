using System.Collections.Concurrent;
using System.Text.Json;
using GameServer.Modding;

namespace LocalExile.Mods.GmBridge;

/// <summary>
/// Real-time damage-per-second tracker for the in-game DPS overlay. It is completely separate from the test dummy
/// sessions in <see cref="GmBridgeMod"/> (own accumulators, own event handlers, own endpoint <c>/api/dps</c>): every
/// hit and damage-over-time tick a player deals to any monster counts here, while <c>/api/damage</c> still reports
/// only the summoned dummy. A burst starts on the first damage and is cleared as soon as 10 seconds pass without any
/// damage, so the next hit starts counting from zero again.
/// </summary>
public sealed partial class GmBridgeMod
{
    /// <summary>Default seconds without damage before a DPS burst is cleared and starts over.</summary>
    public const double DpsIdleResetSeconds = 10d;

    /// <summary>Configured idle timeout (3–120 s). Changed by the panel's DPS settings page through POST
    /// <c>/api/dps {"action":"config","idleResetSeconds":N}</c> and saved to <c>dps-settings.json</c>.</summary>
    double _dpsIdleResetSeconds = DpsIdleResetSeconds;
    string DpsSettingsPath => Path.Combine(_folder ?? "", "dps-settings.json");

    void LoadDpsSettings()
    {
        try
        {
            if (!File.Exists(DpsSettingsPath)) return;
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(DpsSettingsPath));
            if (doc.RootElement.TryGetProperty("idleResetSeconds", out JsonElement v) && v.TryGetDouble(out double secs))
                _dpsIdleResetSeconds = Math.Clamp(secs, 3d, 120d);
        }
        catch (Exception e) { mod?.Log("读取 dps-settings.json 失败：" + e.Message); }
    }

    void SaveDpsSettings()
    {
        try
        {
            File.WriteAllText(DpsSettingsPath, JsonSerializer.Serialize(new { idleResetSeconds = _dpsIdleResetSeconds }));
        }
        catch (Exception e) { mod?.Log("写 dps-settings.json 失败：" + e.Message); }
    }

    /// <summary>Rolling window of the live ("real-time") DPS figure.</summary>
    public const double DpsRecentWindowSeconds = 5d;

    sealed class DpsBurst
    {
        public readonly Lock Gate = new();
        public DateTimeOffset Started;
        public DateTimeOffset Last;
        public long Total;
        public long LifeLost;
        public long ShieldLost;
        public long Physical;
        public long Fire;
        public long Cold;
        public long Lightning;
        public long Chaos;
        public int Hits;
        public int Dots;
        public int CriticalHits;
        public int Kills;
        public int PeakHit;
        public int PeakDot;
        public readonly HashSet<uint> Targets = [];
        /// <summary>Damage events inside the rolling window, pruned to the idle window on every write.</summary>
        public readonly Queue<(DateTimeOffset At, int Damage)> Recent = new();

        /// <summary>Starts a fresh burst at <paramref name="now"/> when there is none yet or the last one went idle.</summary>
        public void Touch(DateTimeOffset now, double idleSeconds)
        {
            if (Started == default || (now - Last).TotalSeconds >= idleSeconds) Clear(now);
            Last = now;
        }

        public void Clear(DateTimeOffset now = default)
        {
            Started = now;
            Last = now;
            Total = LifeLost = ShieldLost = Physical = Fire = Cold = Lightning = Chaos = 0;
            Hits = Dots = CriticalHits = Kills = PeakHit = PeakDot = 0;
            Targets.Clear();
            Recent.Clear();
        }

        public void AddRecent(DateTimeOffset now, int damage, double keepSeconds)
        {
            Recent.Enqueue((now, damage));
            DateTimeOffset cutoff = now - TimeSpan.FromSeconds(keepSeconds);
            while (Recent.Count > 0 && Recent.Peek().At < cutoff) Recent.Dequeue();
        }

        public long RecentDamage(DateTimeOffset now)
        {
            DateTimeOffset since = now - TimeSpan.FromSeconds(DpsRecentWindowSeconds);
            long sum = 0;
            foreach ((DateTimeOffset at, int damage) in Recent)
                if (at >= since) sum += damage;
            return sum;
        }
    }

    readonly ConcurrentDictionary<Player, DpsBurst> _dpsBursts = new();

    void RecordDpsHit(MonsterHitDealt hit)
    {
        int damage = Math.Max(0, hit.Damage);
        int lifeLost = Math.Max(0, hit.LifeLost);
        int shieldLost = Math.Max(0, hit.ShieldLost);
        if (damage == 0 && lifeLost == 0 && shieldLost == 0) return;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        double idleSeconds = _dpsIdleResetSeconds;
        double keepSeconds = Math.Max(idleSeconds, DpsRecentWindowSeconds);
        DpsBurst burst = _dpsBursts.GetOrAdd(hit.Player, static _ => new DpsBurst());
        lock (burst.Gate)
        {
            burst.Touch(now, idleSeconds);
            burst.Total += damage;
            burst.LifeLost += lifeLost;
            burst.ShieldLost += shieldLost;
            burst.Physical += Math.Max(0, hit.Physical);
            burst.Fire += Math.Max(0, hit.Fire);
            burst.Cold += Math.Max(0, hit.Cold);
            burst.Lightning += Math.Max(0, hit.Lightning);
            burst.Chaos += Math.Max(0, hit.Chaos);
            burst.Hits++;
            if (hit.Critical) burst.CriticalHits++;
            if (hit.KillingBlow) burst.Kills++;
            if (damage > burst.PeakHit) burst.PeakHit = damage;
            burst.Targets.Add(hit.TargetId);
            burst.AddRecent(now, damage, keepSeconds);
        }
    }

    void RecordDpsDot(MonsterDamageOverTime tick)
    {
        int damage = Math.Max(0, tick.Damage);
        int lifeLost = Math.Max(0, tick.LifeLost);
        int shieldLost = Math.Max(0, tick.ShieldLost);
        if (damage == 0 && lifeLost == 0 && shieldLost == 0) return;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        double idleSeconds = _dpsIdleResetSeconds;
        double keepSeconds = Math.Max(idleSeconds, DpsRecentWindowSeconds);
        DpsBurst burst = _dpsBursts.GetOrAdd(tick.Player, static _ => new DpsBurst());
        lock (burst.Gate)
        {
            burst.Touch(now, idleSeconds);
            burst.Total += damage;
            burst.LifeLost += lifeLost;
            burst.ShieldLost += shieldLost;
            switch (tick.Type)
            {
                case GameServer.Core.World.DamageType.Physical: burst.Physical += damage; break;
                case GameServer.Core.World.DamageType.Fire: burst.Fire += damage; break;
                case GameServer.Core.World.DamageType.Cold: burst.Cold += damage; break;
                case GameServer.Core.World.DamageType.Lightning: burst.Lightning += damage; break;
                case GameServer.Core.World.DamageType.Chaos: burst.Chaos += damage; break;
            }
            burst.Dots++;
            if (tick.KillingBlow) burst.Kills++;
            if (damage > burst.PeakDot) burst.PeakDot = damage;
            burst.Targets.Add(tick.TargetId);
            burst.AddRecent(now, damage, keepSeconds);
        }
    }

    /// <summary>GET <c>/api/dps</c>: the live burst for the online character, or zeros when idle for 10 seconds.</summary>
    byte[] DpsJson()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        double idleLimit = _dpsIdleResetSeconds;
        // The panel shows the character the player is controlling: prefer the online player, but fall back to the most
        // recently active accumulator (for example while the character is briefly between areas).
        Player? player = OnlinePlayer();
        if (player is null)
        {
            DateTimeOffset latest = default;
            foreach (var pair in _dpsBursts)
            {
                if (pair.Key.Closed || pair.Key.LeavingArea) continue;
                DateTimeOffset last;
                lock (pair.Value.Gate) last = pair.Value.Last;
                if (last > latest) { latest = last; player = pair.Key; }
            }
        }
        if (player is null) return DpsIdle(online: false);
        if (!_dpsBursts.TryGetValue(player, out DpsBurst? burst)) return DpsIdle(online: true);

        lock (burst.Gate)
        {
            if (burst.Started == default || (now - burst.Last).TotalSeconds >= idleLimit)
            {
                // Idle for the configured timeout: drop the burst so the next hit restarts from zero.
                burst.Clear();
                return DpsIdle(online: true);
            }

            double elapsed = Math.Max(0.05, (now - burst.Started).TotalSeconds);
            double idle = Math.Max(0d, (now - burst.Last).TotalSeconds);
            double dps = burst.Total / elapsed;
            long recentDamage = burst.RecentDamage(now);
            double recentDps = recentDamage / Math.Max(0.25, Math.Min(DpsRecentWindowSeconds, elapsed));
            return Serialize(new
            {
                ok = true,
                online = true,
                active = true,
                dps = Math.Round(dps, 1),
                recentDps = Math.Round(recentDps, 1),
                recentWindowSeconds = DpsRecentWindowSeconds,
                total = burst.Total,
                lifeLost = burst.LifeLost,
                shieldLost = burst.ShieldLost,
                hits = burst.Hits,
                dots = burst.Dots,
                criticalHits = burst.CriticalHits,
                kills = burst.Kills,
                targets = burst.Targets.Count,
                peakHit = burst.PeakHit,
                peakDot = burst.PeakDot,
                elapsedSeconds = Math.Round(elapsed, 2),
                secondsSinceLastHit = Math.Round(idle, 2),
                resetInSeconds = Math.Round(Math.Max(0d, idleLimit - idle), 2),
                idleResetSeconds = Math.Round(idleLimit, 1),
                byType = new
                {
                    physical = burst.Physical,
                    fire = burst.Fire,
                    cold = burst.Cold,
                    lightning = burst.Lightning,
                    chaos = burst.Chaos,
                },
            });
        }
    }

    byte[] DpsIdle(bool online) => Serialize(new
    {
        ok = true,
        online,
        active = false,
        dps = 0d,
        recentDps = 0d,
        recentWindowSeconds = DpsRecentWindowSeconds,
        total = 0L,
        lifeLost = 0L,
        shieldLost = 0L,
        hits = 0,
        dots = 0,
        criticalHits = 0,
        kills = 0,
        targets = 0,
        peakHit = 0,
        peakDot = 0,
        elapsedSeconds = 0d,
        secondsSinceLastHit = 0d,
        resetInSeconds = Math.Round(_dpsIdleResetSeconds, 1),
        idleResetSeconds = Math.Round(_dpsIdleResetSeconds, 1),
        byType = new { physical = 0L, fire = 0L, cold = 0L, lightning = 0L, chaos = 0L },
    });

    /// <summary>POST <c>/api/dps</c>: <c>{"action":"reset"}</c> clears the tracker for the online character;
    /// <c>{"action":"config","idleResetSeconds":N}</c> changes how long without damage clears a burst (3–120 s).</summary>
    byte[] DpsControl(Dictionary<string, JsonElement> fields)
    {
        if (string.Equals(StringOf(fields, "action").Trim(), "config", StringComparison.OrdinalIgnoreCase))
        {
            if (fields.TryGetValue("idleResetSeconds", out JsonElement raw))
            {
                double secs = raw.ValueKind == JsonValueKind.Number && raw.TryGetDouble(out double n) ? n : _dpsIdleResetSeconds;
                if (raw.ValueKind == JsonValueKind.String && double.TryParse(raw.GetString(), out double parsed)) secs = parsed;
                _dpsIdleResetSeconds = Math.Clamp(secs, 3d, 120d);
                SaveDpsSettings();
                mod?.Log($"gm-bridge DPS 计数清零时间设为 {_dpsIdleResetSeconds:0.#} 秒");
            }
            return Serialize(new { ok = true, idleResetSeconds = Math.Round(_dpsIdleResetSeconds, 1) });
        }
        return DpsReset();
    }

    /// <summary>Clears the tracker for the online character.</summary>
    byte[] DpsReset()
    {
        Player? player = OnlinePlayer();
        if (player is not null && _dpsBursts.TryGetValue(player, out DpsBurst? burst))
        {
            lock (burst.Gate)
            {
                burst.Started = default;
                burst.Last = default;
                burst.Clear();
            }
        }
        return Serialize(new { ok = true, reset = true });
    }

    void ClearDpsFor(Player player) => _dpsBursts.TryRemove(player, out _);
}
