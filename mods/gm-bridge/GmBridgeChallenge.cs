using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using GameServer.Core.Protocol.Instance;
using GameServer.Modding;

namespace LocalExile.Mods.GmBridge;

/// <summary>
/// 娱乐挑战「命运之塔」：10 层挑战。场地固定为小型 Boss 房间地图「The Tower of Ordeals」（MapWorldsUltimatumBossArena，
/// 约 161×161 格的可走圆形竞技场；进入后持续清理该场地自带的原生怪物/Boss/NPC，只保留挑战刷出的怪物）：
///   每层 5 波：每波 49 只普通/魔法/稀有怪 + 1 只对应地图等阶随机 Boss（共 49×5=245 普通怪 + 5 只 Boss = 250）；
///   清完一波 5 秒后生成下一波；若未清完，30 秒后也会直接生成下一波；
///   Boss 等阶池：1–5 层 T1–T6 随机 1 只；6 层 T7–T10 随机 1 只；7–8 层 T11–T14 随机 1 只；9 层 T15–T16 随机 1 只；
///   10 层从 Pinnacle Boss 名录随机 1 只（塑界者/裂界者/希鲁斯/贤主/灼烙总督/吞噬天地/维纳留斯/漠视/恐惧/恐慌化身）；6 层起每只 Boss 带随机增益。
///   1–9 层 Boss 生命额外 +40%–130%（随层数线性递增）；6–10 层 Boss 存活期间每 10 秒增援 10 只带随机增益的小兵（计入清场判定）。
///   每层按层数递增难度：怪物生命/伤害提高，普通怪有概率带随机增益。
/// 进入每层后原地不动保持无敌，一旦移动即取消；进入场地后入口传送门关闭，场地内禁止传送门卷轴与传送门技能。
/// 怪物在场地内分散随机生成（不再围着玩家 6–26 格扎堆）。
/// 挑战场地内不再掉落普通/魔法物品（通货除外），掉落的稀有/传奇物品自动鉴定；每层最多保留 12 件稀有装备掉落（传奇装备与通货不受限）。
/// 检测到「尸体玩法」模组（necropolis）时，场地内掉落的 Filled Coffin 灵柩会自动存入该模组的 Coffin Locker；未安装则按原规则处理。
/// 场地内掉落的通货统一存入玩家个人仓库的「命运之塔大仓库2」，稀有/传奇装备存入「命运之塔大仓库」；
/// 下次开始挑战（含阵亡后全新挑战）时自动清空大仓库1与大仓库2内所有物品；面板/网页可删除命运仓库页，下次挑战会自动重建。
/// 10 层 Pinnacle Boss 取消苦难之塔的地图 Boss 隐藏生命/伤害倍率（原 84 级 ×22.63，导致打不动/回血过快）。
/// 每层通关会生成奖励物品（面板/网页奖励列表手动点选领取）：
///   1–6 层：每层两份，各领 1 份——① 通货奖励：9 种通货（锐变/改造/剥离/点金/重铸/富豪/链接/幻色/神圣）随机 1 种 ×20 个；② 额外装备奖励：1 件物等 86、6 词缀随机稀有装备（第 N 层保证至少 N 条 T1/T2 词缀）；
///   7–9 层：按 gm-bridge「物品发送·装备（普通）」随机词缀规则生成的 2 件随机装备，可领取其中 1 件；
///   10 层：3 件随机装备，可领取其中 2 件。
///   装备为物品等级 86、6 条词缀稀有、含传奇/秽生退化/势力/恶名/隐匿/附魔随机功能词缀（已取消腐化/双瓦），已鉴定；
///   领取的奖励统一存入「命运之塔大仓库2」（1–6 层通货与额外装备、7 层起装备奖励都进大仓库2）。
/// 聊天提示精简：刷怪只提示「第 X 层 · 第 Y/Z 波」，无敌提示保留；开始挑战只提示「挑战开始，请进入传送门」。
/// 返回藏身处/结束时立即清理本次挑战留下的场地实例（Program.Instances）与关卡缓存（ServerLevels 生成缓存）。
/// 各层场地都是同一张地图，是否到达下一层用 player.InstanceNumber / InstanceCreated 换了实例来判断。
/// </summary>
public sealed partial class GmBridgeMod
{
    const int TowerTotalFloors = 10;
    /// <summary>总波数：每层 5 波，每波固定 49 只普通/魔法/稀有怪 + 1 只对应地图等阶 Boss。</summary>
    const int TowerTotalWaves = 5;
    /// <summary>每波普通/魔法/稀有怪数量（其余 1 只为随机 Boss，合计 50）。</summary>
    const int TowerWaveNormalCount = 49;
    /// <summary>前 5 波普通怪总数（245）。</summary>
    const int TowerNormalMonsterCount = TowerTotalWaves * TowerWaveNormalCount;
    /// <summary>每层怪物总数（245 普通怪 + 5 只 Boss = 250）。</summary>
    const int TowerTotalMonsterCount = TowerNormalMonsterCount + TowerTotalWaves;
    /// <summary>清完一波后到下一波生成的间隔（秒）。</summary>
    const int TowerWaveDelaySeconds = 5;
    /// <summary>未清完时，从本波生成算起最多等这么久也会出下一波（秒）。</summary>
    const int TowerWaveTimeoutSeconds = 30;
    const int TowerMinionBatchSize = 10;
    const int TowerMinionBatchIntervalSeconds = 10;
    /// <summary>分散生成落点要求的最小净空（格）：等同原生刷怪的 WalkableFor(size)，避免怪物被放到贴墙/角落的边界格。</summary>
    const int TowerSpawnClearance = 3;
    /// <summary>一波怪物分帧生成：每批数量与批间隔（毫秒），避免同一游戏帧内一次性创建 50 只怪物造成客户端长时间卡顿。</summary>
    const int TowerSpawnBatchSize = 10;
    const int TowerSpawnBatchDelayMs = 40;
    /// <summary>从第几层起：Boss 带随机增益，且 Boss 存活期间周期性增援带随机增益的小兵（6–10 层）。</summary>
    const int TowerMinionFirstFloor = 6;
    const int TowerTickMs = 400;
    const int TowerTravelTimeoutSeconds = 30;
    /// <summary>进入楼层后的无敌：离落点超过这个距离（格²）即视为移动并取消无敌。</summary>
    const int TowerGraceMoveCellsSq = 4;
    /// <summary>试炼场地：小型 Boss 房间地图「苦难之塔 / The Tower of Ordeals」（MapWorldsUltimatumBossArena）。</summary>
    const string TowerArenaAreaId = "MapWorldsUltimatumBossArena";
    /// <summary>场地中文称呼（仅用于提示文案）。</summary>
    const string TowerArenaLabel = "苦难之塔";
    /// <summary>挑战大仓库1：玩家个人仓库里自动创建的 24×24 大仓库页（StashType 7 = QuadStash），收纳场地内掉落的稀有/传奇装备。</summary>
    const string ChallengeStashTabPrefix = "命运之塔大仓库";
    /// <summary>挑战大仓库2：统一存放挑战场地内掉落的通货与全部通关奖励（1–6 层通货与额外装备奖励、7 层起随机词缀装备奖励）。</summary>
    const string ChallengeStash2TabPrefix = "命运之塔大仓库2";
    const byte ChallengeStashTabType = 7;
    const int ChallengeStashTabSize = 24;
    /// <summary>每层通关奖励物品：按 gm-bridge「物品发送·装备（普通）」规则随机生成的装备（物品等级 86、6 条词缀稀有）。</summary>
    const int TowerRewardItemLevel = 86;
    const int TowerRewardAffixCount = 6;
    /// <summary>从第几层起不再有通货奖励，改为每层随机装备奖励（7–9 层 2 选 1，第 10 层 3 选 2）。</summary>
    const int TowerRewardEquipmentFloor = 7;
    const int TowerRewardEquipmentCandidates = 2;
    const int TowerFinalRewardCandidates = 3;
    const int TowerFinalRewardMaxClaims = 2;
    /// <summary>每层最多保留的稀有装备掉落数量（传奇装备、通货不受限）；防止两层就把 24×24 大仓库塞满。</summary>
    const int TowerRareDropCapPerFloor = 12;
    /// <summary>1–6 层通货奖励：从九种通货中随机抽 1 种，给 20 个（每层独立随机）。</summary>
    const int TowerFloorCurrencyAmount = 20;
    static readonly (string Key, string Label, string BaseName)[] TowerFloorCurrencies =
    [
        ("transmutation", "锐变石", "Orb of Transmutation"),
        ("alteration", "改造石", "Orb of Alteration"),
        ("annulment", "剥离石", "Orb of Annulment"),
        ("alchemy", "点金石", "Orb of Alchemy"),
        ("scouring", "重铸石", "Orb of Scouring"),
        ("regal", "富豪石", "Regal Orb"),
        ("fusing", "链接石", "Orb of Fusing"),
        ("chromatic", "幻色石", "Chromatic Orb"),
        ("divine", "神圣石", "Divine Orb"),
    ];
    /// <summary>「尸体玩法」模组的 id 与灵柩基底标识（该模组的 Filled Coffin，Metadata/Items/Currency/CurrencyItemisedNecropolisCorpse）。</summary>
    const string NecropolisModId = "necropolis";
    const string NecropolisCoffinBaseId = "Metadata/Items/Currency/CurrencyItemisedNecropolisCorpse";
    const uint NecropolisCoffinTypeHash = 2677579197u;

    /// <summary>怪物随机增益池（键均为 MonsterModEffects 会实际计算的 Stat；Icon 为 BuffDefinitions 行 id）。</summary>
    static readonly (string Name, string Icon, (uint Stat, int Value)[] Stats)[] TowerMonsterBuffs =
    [
        ("狂暴", "monster_aura_large_physical_damage", [(Stat.DamagePlusPct, 30), (Stat.AttackSpeedPlusPct, 20)]),
        ("坚韧", "monster_aura_life_regen", [(MonsterModCatalog.EncounterLifeStat, 40), (Stat.LifeRegenerationRatePerMinutePct, 300)]),
        ("迅捷", "monster_aura_speed", [(Stat.BaseMovementVelocityPlusPct, 35), (Stat.AttackSpeedPlusPct, 20)]),
        ("元素抗性", "monster_aura_resists", [(Stat.BaseFireDamageResistancePct, 40), (Stat.BaseColdDamageResistancePct, 40), (Stat.BaseLightningDamageResistancePct, 40)]),
        ("混沌抗性", "monster_aura_resists", [(Stat.BaseChaosDamageResistancePct, 45)]),
        ("烈焰灌注", "monster_aura_elemental_damage", [(Stat.PhysicalDamagePctToAddAsFire, 35)]),
        ("寒冰灌注", "monster_aura_elemental_damage", [(Stat.PhysicalDamagePctToAddAsCold, 35)]),
        ("雷霆灌注", "monster_aura_elemental_damage", [(Stat.PhysicalDamagePctToAddAsLightning, 35)]),
        ("毒液灌注", "monster_aura_elemental_damage", [(Stat.PhysicalDamagePctToAddAsChaos, 30)]),
        ("必暴", "monster_aura_accuracy_and_crits", [(Stat.AlwaysCrit, 1), (Stat.CriticalStrikeChanceAgainstEnemiesOnFullLifePlusPct, 100)]),
        ("铁壁", "monster_aura_physical_thorns", [(Stat.BaseAdditionalPhysicalDamageReductionPct, 30), (Stat.BaseCannotBeStunned, 1)]),
        ("相位", "monster_aura_energy_shield", [(Stat.BaseSpellSuppressionChancePct, 30), (Stat.EvasionRatingPlusPct, 80)]),
    ];

    /// <summary>每层对应的怪物来源地图（仍是真实 MapWorlds 地图，只取其怪物池/Boss 与等级，场地统一在苦难之塔）。</summary>
    static readonly (string AreaId, int Level)[] TowerFloors =
    [
        ("MapWorldsBeach", 68),
        ("MapWorldsArcade", 70),
        ("MapWorldsChannel", 72),
        ("MapWorldsDunes", 74),
        ("MapWorldsArena", 76),
        ("MapWorldsFactory", 78),
        ("MapWorldsCore", 80),
        ("MapWorldsBasilica", 82),
        ("MapWorldsChimera", 83),
        ("MapWorldsCitadel", 84),
    ];

    /// <summary>第 9 层传奇 Boss 候选（Atlas Four Guardians + Elder Guardians，均能在 MonsterVarieties 查到）。</summary>
    static readonly string[] TowerGuardianVarieties =
    [
        "Metadata/Monsters/AtlasBosses/PhoenixBoss",
        "Metadata/Monsters/AtlasBosses/HydraBoss",
        "Metadata/Monsters/AtlasBosses/MinotaurBoss",
        "Metadata/Monsters/AtlasBosses/ChimeraBoss",
        "Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian1",
        "Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian2",
        "Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian3",
        "Metadata/Monsters/AtlasBosses/TheElder/ElderGuardian4_",
    ];

    /// <summary>第 10 层最终 Boss 候选（Pinnacle Boss）：参考 poedb Pinnacle_boss 名录（塑界者 / 裂界者 / 希鲁斯 / 贤主 / 灼烙总督 / 吞噬天地 / 维纳留斯 / 漠视化身 / 恐惧化身 / 恐慌化身）。</summary>
    static readonly string[] TowerFinalBossVarieties =
    [
        "Metadata/Monsters/AtlasBosses/TheShaperBoss",
        "Metadata/Monsters/AtlasBosses/TheElder/TheElder",
        "Metadata/Monsters/AtlasExiles/AtlasExile5",
        "Metadata/Monsters/MavenBoss/TheMaven",
        "Metadata/Monsters/AtlasInvaders/CleansingMonsters/CleansingBoss",
        "Metadata/Monsters/AtlasInvaders/ConsumeMonsters/ConsumeBoss",
        "Metadata/Monsters/LeagueSynthesis/SynthesisVenariusBoss",
        "Metadata/Monsters/AtlasMemory/IgnoranceBoss/IgnoranceBoss",
        "Metadata/Monsters/AtlasMemory/AngerBoss",
        "Metadata/Monsters/AtlasMemory/BenevolenceBoss",
    ];

    /// <summary>当前进行中的挑战，按玩家对象区分（同一时刻一个角色只能跑一局）。</summary>
    readonly ConcurrentDictionary<string, ChallengeRun> _challengeRuns = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>已解析过的地图怪物池（按区域 id 缓存；只是怪物变体引用表，体积很小）。</summary>
    readonly ConcurrentDictionary<string, List<MonsterCatalog.Variety>> _challengePools = new(StringComparer.Ordinal);
    /// <summary>按地图等阶区间缓存的 Boss 池（T1–T6、T7–T10、T11–T14、T15–T16）。</summary>
    readonly ConcurrentDictionary<(int Min, int Max), List<MonsterCatalog.Variety>> _towerTierBossPools = new();
    /// <summary>每层通关后生成的“奖励物品”（按角色名，独立于对局保存：阵亡/结束未领也保留，可手动点击领取其一）。</summary>
    readonly ConcurrentDictionary<string, List<ChallengeRewardItem>> _challengeRewards = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>挑战大仓库的累计收纳统计（件数/堆叠数/创建页数）；大仓库1=场地掉落，大仓库2=全部通关奖励（1–6 层通货与额外装备、7 层起装备）。</summary>
    long _challengeStashItems, _challengeStashStacks, _challengeStashTabsCreated, _challengeStashCleared;
    long _challengeStash2Items, _challengeStash2Stacks, _challengeStash2TabsCreated;
    /// <summary>已自动存入 necropolis 模组 Coffin Locker 的灵柩数量。</summary>
    long _challengeCoffinsStored;
    /// <summary>挑战进入过的场地实例（按实例号+创建时间去重），用于返回藏身处后立即清理实例状态与关卡缓存。</summary>
    readonly ConcurrentDictionary<(ulong Instance, long Created), ChallengeInstanceRef> _challengeInstanceRefs = new();
    long _challengeCacheSweeps, _challengeCleanedInstances, _challengeCleanedLevels;
    /// <summary>上一局的结算摘要（没有进行中对局时给面板/网页显示）。</summary>
    volatile string _challengeLastSummary = "";

    /// <summary>一次挑战进入过的场地实例记录（清理缓存用：实例号/创建时间与布局种子）。</summary>
    sealed record ChallengeInstanceRef(ulong InstanceNumber, long InstanceCreated, uint Seed);

    /// <summary>一个待领取的“奖励物品”（每层通关生成）：1–6 层生成两份（通货奖励 + 额外随机稀有装备奖励，各领 1）；7–9 层为 2 件随机装备选 1；第 10 层为 3 件选 2。</summary>
    sealed record ChallengeRewardItem(int Floor, List<ChallengeRewardOption> Options, DateTimeOffset CreatedAt, int MaxClaims = 1,
        string Kind = "equipment", string Title = "奖励物品")
    {
        /// <summary>整个奖励物品已领完（达到 MaxClaims 或无剩余选项）。</summary>
        public int Claimed;
        /// <summary>已领取的选项数量。</summary>
        public int ClaimedCount;
    }

    /// <summary>奖励物品里的一个可选项：显示名、发放物品（ItemGive 的 base 名）与数量；装备类奖励直接携带已生成的随机装备。</summary>
    sealed record ChallengeRewardOption(string Key, string Label, string BaseQuery, int Count, string Note, Item? Generated = null)
    {
        /// <summary>该选项已被领取（同一选项只能领一次）。</summary>
        public int Claimed;
    }

    /// <summary>本层单只 Boss 的生成方案（变体 + 随机增益）。</summary>
    sealed record TowerBossPlan(string VarietyId, string VarietyName, string BuffName, string BuffIcon, (uint Stat, int Value)[] BuffStats);

    sealed class ChallengeRun(Player player)
    {
        public Player Player = player;
        /// <summary>角色名（跨区域/重连后仍按它找回当前连接上的 Player 对象）。</summary>
        public readonly string Key = RunKey(player);
        public readonly object Sync = new();
        public readonly SemaphoreSlim Gate = new(1, 1);
        /// <summary>本座塔开始时间（阵亡后选择「全新挑战」时重置，相当于全新的一座塔）。</summary>
        public DateTimeOffset StartedAt = DateTimeOffset.UtcNow;
        public readonly CancellationTokenSource Cts = new();
        /// <summary>portal / travel / combat / cleared / clearing / choice / resurrecting / done</summary>
        public string State = "portal";
        public int CurrentFloor;
        public int ExpectingFloor;
        public int DeathFloor;
        public string Choice = "";
        public int ClearedFloors;
        /// <summary>本层已生成的波次数（0–5，每波 49 只普通怪 + 1 只 Boss）/ 总波数（5）。</summary>
        public int WavesSpawned;
        public int TotalWaves = TowerTotalWaves;
        /// <summary>本层怪物总数（245 普通怪 + 5 只 Boss = 250）/ 已生成数量。</summary>
        public int TotalMonsters = TowerTotalMonsterCount;
        public int SpawnedMonsters;
        /// <summary>本层还没刷出的普通怪物（开层时打乱，每波取 49 只）。</summary>
        public readonly List<MonsterCatalog.Variety> Pool = [];
        public int PoolTotal = TowerNormalMonsterCount;
        public bool BossSpawned;
        /// <summary>本层应生成/已生成的 Boss 数量（每波 1 只，共 5 只）。</summary>
        public int TotalBosses = TowerTotalWaves;
        public int BossesSpawned;
        /// <summary>最近一次生成的 Boss 名称（状态与提示用）。</summary>
        public string BossVarietyId = "";
        public string BossVarietyName = "";
        public bool MinionsEnabled;
        /// <summary>当前波是否已清空并把 NextWaveAt 提前到「清空后 5 秒」。</summary>
        public bool WaveCleared;
        /// <summary>下一波预计生成时间：本波生成后 30 秒；若本波清空则提前为清空后 5 秒（仅用于倒计时与触发）。</summary>
        public DateTimeOffset NextWaveAt = DateTimeOffset.MaxValue;
        public DateTimeOffset NextMinionAt = DateTimeOffset.MaxValue;
        /// <summary>本层难度说明（层数对应加成：怪物生命/伤害与随机增益）。</summary>
        public string DifficultyLabel = "";
        public int DifficultyLifePct;
        public int DifficultyDamagePct;
        /// <summary>本局累计清掉的场地原生怪物/Boss/NPC 数量。</summary>
        public int ForeignCleared;
        /// <summary>本层（开层时清零）已收进「命运之塔大仓库」的物品件数。</summary>
        public int StashStored;
        /// <summary>本层已保留的稀有装备掉落数量（上限 <see cref="TowerRareDropCapPerFloor"/>，开层时清零）。</summary>
        public int RareDropsKept;
        /// <summary>进入楼层后的无敌：原地不动则保持，移动即取消（只撤销本模组加上的 Immune）。</summary>
        public bool GraceActive;
        public bool GracePriorImmune;
        public int GraceX;
        public int GraceY;
        public int GraceFloor;
        public DateTimeOffset TravelStartedAt = DateTimeOffset.UtcNow;
        public bool TravelFailed;
        /// <summary>当前所在试炼实例（苦难之塔每次换层/复活都是新实例；用 InstanceNumber/InstanceCreated 判断到达）。</summary>
        public ulong InstanceNumber;
        public long InstanceCreated;
        /// <summary>本层已刷出的地图普通怪（存活计数与击杀统计）。</summary>
        public readonly HashSet<uint> WaveIds = [];
        /// <summary>本层 Boss（击杀后本层结束）。</summary>
        public readonly HashSet<uint> BossIds = [];
        /// <summary>9–10 层 Boss 存活期间的增援小怪（不阻塞通关判定）。</summary>
        public readonly HashSet<uint> MinionIds = [];
        public readonly HashSet<uint> PortalIds = [];
        public long Kills;
        public string AreaId = TowerArenaAreaId;
        /// <summary>生成入口传送门时玩家所在的区域 id（用于判断玩家是否仍待在原地等门）。</summary>
        public string SourceAreaId = "";
        /// <summary>没找到在线 Player（切区/重连空窗）的起始时间，用于判定真正离线。</summary>
        public DateTimeOffset MissingSince = default;
        /// <summary>本层怪物来源地图 id（MapWorlds*）。</summary>
        public string MapAreaId = "";
        public string LastNote = "";
        public string LastError = "";
        public string Summary = "";
    }

    /// <summary>注册死亡、复活落点与聊天命令（在 <see cref="Load"/> 里调用）。</summary>
    void InitChallenge(IModContext context)
    {
        string owner = context.Manifest.Id;
        _subscriptions.Add(GameEvents.PlayerDeath.Add(owner, OnChallengePlayerDeath));
        _subscriptions.Add(GameEvents.ResurrectDestination.Add(owner, ChallengeResurrectDestination));
        // 试炼场地内（苦难之塔）禁止传送门卷轴与传送门技能，也不让原生地图返回门在入场时生成；通关后的出口门是自定义传送门，不受此限制。
        _subscriptions.Add(GameEvents.PortalBlocked.Add(owner, IsChallengeArena));
        // 试炼场地内所有击杀掉落统一收进玩家个人仓库的「命运之塔大仓库」页（不落地）。
        _subscriptions.Add(GameEvents.Drops.Add(owner, OnChallengeDrops));
        // 回到藏身处（或任何非试炼区域）时立即清理之前挑战留下的场地实例与关卡缓存。
        _subscriptions.Add(GameEvents.PlayerEntered.Add(owner, OnChallengePlayerEntered));
        _subscriptions.Add(GameEvents.Command(owner, "tower", "/tower", (player, _) =>
        {
            KickChallenge(player, "start");
            return Task.CompletedTask;
        }));
        _subscriptions.Add(GameEvents.Command(owner, "towerstop", "/towerstop", (player, _) =>
        {
            KickChallenge(player, "stop");
            return Task.CompletedTask;
        }));
        _subscriptions.Add(GameEvents.Command(owner, "towercontinue", "/towercontinue", (player, _) =>
        {
            KickChallenge(player, "continue");
            return Task.CompletedTask;
        }));
        _subscriptions.Add(GameEvents.Command(owner, "towerrestart", "/towerrestart", (player, _) =>
        {
            KickChallenge(player, "restart");
            return Task.CompletedTask;
        }));
        _subscriptions.Add(GameEvents.Command(owner, "towerretreat", "/towerretreat", (player, _) =>
        {
            KickChallenge(player, "retreat");
            return Task.CompletedTask;
        }));
    }

    /// <summary>模组卸载：取消所有对局状态机，避免遗留观战或刷怪任务。</summary>
    void StopAllChallenges()
    {
        foreach (ChallengeRun run in _challengeRuns.Values)
        {
            try
            {
                Player? p = FindOnlineByName(run.Key);
                if (p is not null) ReleaseFloorGrace(run, p);
            }
            catch (Exception) { }
            lock (run.Sync) run.State = "done";
            try { run.Cts.Cancel(); } catch (Exception) { }
        }
        _challengeRuns.Clear();
    }

    /// <summary>对局归属键：角色名（同一角色跨区域/重连后连接对象会换新，不能以 Player 引用为键）。</summary>
    static string RunKey(Player player) => (player.Character?.Name ?? "").Trim();

    ChallengeRun? FindRun(Player player)
    {
        string key = RunKey(player);
        return key.Length > 0 && _challengeRuns.TryGetValue(key, out ChallengeRun? run) ? run : null;
    }

    /// <summary>按角色名在当前在线连接里找 Player（优先不在切区中的）。</summary>
    static Player? FindOnlineByName(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        Player? fallback = null;
        foreach (Player p in Program.InGame.Keys)
        {
            if (p.Closed || p.Commands is null) continue;
            if (!string.Equals(p.Character?.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            if (!p.LeavingArea) return p;
            fallback ??= p;
        }
        return fallback;
    }

    // ---- HTTP: GET /api/challenge/status, POST /api/challenge -------------------------------

    List<object> RewardItemsJson(string key)
    {
        var result = new List<object>();
        if (key.Length == 0 || !_challengeRewards.TryGetValue(key, out List<ChallengeRewardItem>? items)) return result;
        lock (items)
        {
            foreach (ChallengeRewardItem item in items)
            {
                if (Volatile.Read(ref item.Claimed) != 0) continue;
                int claimedCount = Volatile.Read(ref item.ClaimedCount);
                if (claimedCount >= item.MaxClaims) continue;
                var opts = new List<object>();
                foreach (ChallengeRewardOption o in item.Options)
                    if (Volatile.Read(ref o.Claimed) == 0)
                        opts.Add(new { key = o.Key, label = o.Label, note = o.Note, count = o.Count });
                if (opts.Count > 0)
                    result.Add(new
                    {
                        floor = item.Floor, kind = item.Kind, title = item.Title,
                        maxClaims = item.MaxClaims, claimed = claimedCount,
                        remainingClaims = item.MaxClaims - claimedCount, options = opts,
                    });
            }
        }
        return result;
    }

    byte[] ChallengeStatusJson(Player? player)
    {
        if (player is null)
            return Serialize(new
            {
                ok = true, online = false, active = false, totalFloors = TowerTotalFloors, lastSummary = _challengeLastSummary,
                rewards = new List<object>(), rewardCount = 0,
                cacheSweeps = Interlocked.Read(ref _challengeCacheSweeps),
                cacheCleanedInstances = Interlocked.Read(ref _challengeCleanedInstances),
                cacheCleanedLevels = Interlocked.Read(ref _challengeCleanedLevels),
                cachePendingRefs = _challengeInstanceRefs.Count,
                stashItems = Interlocked.Read(ref _challengeStashItems),
                stashStacks = Interlocked.Read(ref _challengeStashStacks),
                stashTabs = Interlocked.Read(ref _challengeStashTabsCreated),
                stashTabName = ChallengeStashTabPrefix,
                stashCleared = Interlocked.Read(ref _challengeStashCleared),
                stash2Items = Interlocked.Read(ref _challengeStash2Items),
                stash2Stacks = Interlocked.Read(ref _challengeStash2Stacks),
                stash2Tabs = Interlocked.Read(ref _challengeStash2TabsCreated),
                stash2TabName = ChallengeStash2TabPrefix, necroDetected = NecropolisLoaded(), necropolisModId = NecropolisModId, coffinsToLocker = Interlocked.Read(ref _challengeCoffinsStored),
            });
        string runKey = RunKey(player);
        List<object> idleRewards = RewardItemsJson(runKey);
        if (FindRun(player) is not { } run)
            return Serialize(new
            {
                ok = true, online = true, active = false, totalFloors = TowerTotalFloors, lastSummary = _challengeLastSummary,
                rewards = idleRewards, rewardCount = idleRewards.Count,
                cacheSweeps = Interlocked.Read(ref _challengeCacheSweeps),
                cacheCleanedInstances = Interlocked.Read(ref _challengeCleanedInstances),
                cacheCleanedLevels = Interlocked.Read(ref _challengeCleanedLevels),
                cachePendingRefs = _challengeInstanceRefs.Count,
                stashItems = Interlocked.Read(ref _challengeStashItems),
                stashStacks = Interlocked.Read(ref _challengeStashStacks),
                stashTabs = Interlocked.Read(ref _challengeStashTabsCreated),
                stashTabName = ChallengeStashTabPrefix,
                stashCleared = Interlocked.Read(ref _challengeStashCleared),
                stash2Items = Interlocked.Read(ref _challengeStash2Items),
                stash2Stacks = Interlocked.Read(ref _challengeStash2Stacks),
                stash2Tabs = Interlocked.Read(ref _challengeStash2TabsCreated),
                stash2TabName = ChallengeStash2TabPrefix, necroDetected = NecropolisLoaded(), necropolisModId = NecropolisModId, coffinsToLocker = Interlocked.Read(ref _challengeCoffinsStored),
            });

        DateTimeOffset now = DateTimeOffset.UtcNow;
        lock (run.Sync)
        {
            double elapsed = Math.Max(0, (now - run.StartedAt).TotalSeconds);
            int floor = Math.Max(0, run.CurrentFloor);
            int totalBosses = Math.Max(0, run.TotalBosses);
            int totalMonsters = run.TotalMonsters > 0 ? run.TotalMonsters : TowerTotalMonsterCount;
            int spawned = Math.Clamp(run.SpawnedMonsters, 0, totalMonsters);
            int alive = run.WaveIds.Count + run.BossIds.Count + run.MinionIds.Count;
            // 待生成 = 还没刷出的普通怪 + 尚未尝试生成的 Boss。
            int pending = run.Pool.Count + Math.Max(0, totalBosses - run.BossesSpawned);
            bool spawningDone = FloorSpawningDone(run);
            double nextWave = run.State == "combat" && run.WavesSpawned < TowerTotalWaves && run.NextWaveAt != DateTimeOffset.MaxValue
                ? Math.Max(0, (run.NextWaveAt - now).TotalSeconds) : -1;
            double nextMinion = run.State == "combat" && run.BossSpawned && run.MinionsEnabled && run.BossIds.Count > 0
                && run.NextMinionAt != DateTimeOffset.MaxValue
                ? Math.Max(0, (run.NextMinionAt - now).TotalSeconds) : -1;
            List<object> rewards = RewardItemsJson(runKey);
            return Serialize(new
            {
                ok = true,
                online = true,
                active = true,
                state = run.State,
                floor,
                totalFloors = TowerTotalFloors,
                targetFloor = run.ExpectingFloor,
                clearedFloors = run.ClearedFloors,
                wave = run.WavesSpawned,
                totalWaves = run.TotalWaves > 0 ? run.TotalWaves : TowerTotalWaves,
                waveMonstersAlive = run.WaveIds.Count,
                waveCleared = run.WaveCleared,
                waveScheduled = run.NextWaveAt != DateTimeOffset.MaxValue,
                waveDelaySeconds = TowerWaveDelaySeconds,
                waveTimeoutSeconds = TowerWaveTimeoutSeconds,
                spawnedMonsters = spawned,
                totalMonsters,
                poolRemaining = Math.Max(0, pending),
                poolTotal = totalMonsters,
                remainingMonsters = pending + alive,
                bossSpawned = run.BossSpawned,
                bossAlive = run.BossIds.Count,
                bossName = run.BossVarietyName,
                bossTotal = totalBosses,
                bossesSpawned = run.BossesSpawned,
                objectiveRemaining = alive,
                minions = run.MinionIds.Count,
                graceActive = run.GraceActive,
                portalsOpen = run.State is "cleared" or "portal",
                waitingForDeathChoice = run.State == "choice",
                deathFloor = run.DeathFloor,
                elapsedSeconds = Math.Round(elapsed, 1),
                nextWaveSeconds = Math.Round(nextWave, 1),
                nextMinionSeconds = Math.Round(nextMinion, 1),
                kills = run.Kills,
                score = ChallengeScoreOf(run, elapsed),
                difficulty = floor,
                difficultyLifePct = run.DifficultyLifePct,
                difficultyDamagePct = run.DifficultyDamagePct,
                difficultyLabel = run.DifficultyLabel,
                foreignCleared = run.ForeignCleared,
                areaId = run.AreaId,
                areaName = AreaNameOf(run.AreaId),
                mapAreaId = run.MapAreaId,
                mapName = AreaNameOf(run.MapAreaId),
                lastNote = run.LastNote,
                lastError = run.LastError,
                lastSummary = _challengeLastSummary,
                rewards,
                rewardCount = rewards.Count,
                stashItems = Interlocked.Read(ref _challengeStashItems),
                stashStacks = Interlocked.Read(ref _challengeStashStacks),
                stashTabs = Interlocked.Read(ref _challengeStashTabsCreated),
                stashTabName = ChallengeStashTabPrefix,
                stashCleared = Interlocked.Read(ref _challengeStashCleared),
                stash2Items = Interlocked.Read(ref _challengeStash2Items),
                stash2Stacks = Interlocked.Read(ref _challengeStash2Stacks),
                stash2Tabs = Interlocked.Read(ref _challengeStash2TabsCreated),
                stash2TabName = ChallengeStash2TabPrefix, necroDetected = NecropolisLoaded(), necropolisModId = NecropolisModId, coffinsToLocker = Interlocked.Read(ref _challengeCoffinsStored),
                stashStoredThisRun = run.StashStored,
                cacheSweeps = Interlocked.Read(ref _challengeCacheSweeps),
                cacheCleanedInstances = Interlocked.Read(ref _challengeCleanedInstances),
                cacheCleanedLevels = Interlocked.Read(ref _challengeCleanedLevels),
                cachePendingRefs = _challengeInstanceRefs.Count,
            });
        }
    }

    async Task<byte[]> ChallengeControl(Player player, Dictionary<string, JsonElement> fields)
    {
        string action = StringOf(fields, "action").Trim().ToLowerInvariant();
        if (action.Length == 0 || action == "status") return ChallengeStatusJson(player);
        if (action is "reward" or "claim" or "claimreward")
        {
            int floor = IntOf(fields, "floor");
            if (floor <= 0) int.TryParse(StringOf(fields, "floor"), out floor);
            return await ClaimChallengeRewardAsync(player, floor, StringOf(fields, "choice").Trim());
        }
        if (action is "clearstash" or "clearstashes" or "clearstash1" or "clearstash2" or "clearbigstash")
            return await ClearChallengeStashActionAsync(player);
        if (action is "delstash" or "deletestash" or "removestash" or "deletestashtabs")
            return await DeleteChallengeStashActionAsync(player);
        return await ChallengeActionAsync(player, action);
    }

    async Task<byte[]> ChallengeActionAsync(Player player, string action)
    {
        try
        {
            switch (action)
            {
                case "start": return await StartChallengeAsync(player);
                case "stop": return await StopChallengeAsync(player);
                case "next": return await ChallengeNextAsync(player);
                case "continue":
                case "restart":
                case "retreat": return await ResolveChallengeDeathChoiceAsync(player, action);
                default: return Error($"未知操作 {action}");
            }
        }
        catch (Exception e)
        {
            mod?.Log($"gm-bridge /api/challenge {action} 失败: {e.Message}");
            return Error(e.Message);
        }
    }

    /// <summary>聊天命令入口：不能在对局帧内直接跑帧操作，丢到后台线程执行。</summary>
    void KickChallenge(Player player, string action)
    {
        _ = Task.Run(async () =>
        {
            try { await ChallengeActionAsync(player, action); }
            catch (Exception e) { mod?.Log($"命运之塔指令 /tower{action} 失败: {e.Message}"); }
        });
    }

    async Task<byte[]> StartChallengeAsync(Player player)
    {
        string key = RunKey(player);
        if (key.Length == 0) return Error("无法识别角色名");
        if (_challengeRuns.ContainsKey(key)) return Error("命运之塔已在运行；先完成或中止当前挑战");
        if (player.Closed || player.LeavingArea) return Error("角色当前不可用（离线或正在切换区域）");
        if (player.PlayerLife == 0) return Error("角色已死亡，无法开始命运之塔");
        if (TowerArenaHash() == 0) return Error($"试炼场地 {TowerArenaAreaId}（{TowerArenaLabel}）不在区域目录中");

        var run = new ChallengeRun(player);
        if (!_challengeRuns.TryAdd(key, run)) return Error("命运之塔已在运行");
        // 下次开始挑战：自动清空「命运之塔大仓库」与「命运之塔大仓库2」里上次留下的所有物品（保留仓库页本身），并重置本局收纳计数。
        await ClearChallengeStashAsync(player);
        Interlocked.Exchange(ref _challengeStashItems, 0);
        Interlocked.Exchange(ref _challengeStashStacks, 0);
        Interlocked.Exchange(ref _challengeStash2Items, 0);
        Interlocked.Exchange(ref _challengeStash2Stacks, 0);
        if (!await SpawnEntryPortalAsync(run, 1))
        {
            string err;
            lock (run.Sync) err = run.LastError;
            _challengeRuns.TryRemove(key, out _);
            return Error(err.Length > 0 ? err : "生成入口传送门失败");
        }
        _ = Task.Run(() => RunChallengeDriverAsync(run));
        string hello = "挑战开始，请进入传送门。";
        lock (run.Sync) run.LastNote = hello;
        _ = TellPlayer(player, hello);
        return ChallengeStatusJson(player);
    }

    async Task<byte[]> StopChallengeAsync(Player player)
    {
        if (FindRun(player) is not { } run) return Error("当前没有进行中的命运之塔挑战");
        string state;
        lock (run.Sync) { run.Player = player; state = run.State; }
        if (state == "choice") return await ResolveChallengeDeathChoiceAsync(player, "retreat");
        if (state == "resurrecting") return Error("正在复活中，请稍候");
        await run.Gate.WaitAsync();
        try { await FinishRunAsync(run, "手动中止", warpHome: true); }
        finally { run.Gate.Release(); }
        return ChallengeStatusJson(player);
    }

    async Task<byte[]> ChallengeNextAsync(Player player)
    {
        if (FindRun(player) is not { } run) return Error("当前没有进行中的命运之塔挑战");
        lock (run.Sync) run.Player = player;
        await run.Gate.WaitAsync();
        try
        {
            string state;
            int next;
            lock (run.Sync) { state = run.State; next = run.ExpectingFloor; }
            if (state != "cleared") return Error("当前不在「等待进入下一层」状态");
            if (next <= 0 || next > TowerTotalFloors) return Error("没有下一层");
            if (!await SpawnEntryPortalAsync(run, next))
            {
                string err;
                lock (run.Sync) err = run.LastError;
                return Error(err.Length > 0 ? err : "生成下一层入口传送门失败");
            }
            string note = $"第 {next} 层入口传送门已生成，点击身旁的传送门进入（也可走清层时生成的下一层传送门）。";
            lock (run.Sync) run.LastNote = note;
            await TellPlayer(player, note);
            return ChallengeStatusJson(player);
        }
        finally { run.Gate.Release(); }
    }

    async Task<byte[]> ResolveChallengeDeathChoiceAsync(Player player, string choice)
    {
        if (FindRun(player) is not { } run) return Error("当前没有进行中的命运之塔挑战");
        int targetFloor;
        await run.Gate.WaitAsync();
        try
        {
            string state;
            int deathFloor;
            lock (run.Sync) run.Player = player;
            lock (run.Sync) { state = run.State; deathFloor = Math.Clamp(run.DeathFloor <= 0 ? run.CurrentFloor : run.DeathFloor, 1, TowerTotalFloors); }
            if (state != "choice") return Error("当前不在阵亡选择状态");
            if (player.Character.Hardcore && player.PlayerLife == 0)
                return Error("硬核角色无法复活；只能退出游戏由角色选择界面处理，或等待自然结算");
            targetFloor = choice switch { "continue" => deathFloor, "restart" => 1, _ => 0 };
            if (targetFloor > 0 && TowerArenaHash() == 0) return Error("试炼场地不可用");
            lock (run.Sync)
            {
                run.Choice = choice;
                run.State = "resurrecting";
                run.ExpectingFloor = targetFloor;
            }
        }
        finally { run.Gate.Release(); }
        _ = Task.Run(() => CompleteChoiceResurrectionAsync(run, choice, targetFloor));
        return ChallengeStatusJson(player);
    }

    async Task CompleteChoiceResurrectionAsync(ChallengeRun run, string choice, int targetFloor)
    {
        await run.Gate.WaitAsync();
        try
        {
            bool revived = await TryResurrectAsync(run);
            if (!revived)
            {
                lock (run.Sync)
                {
                    run.State = "choice";
                    run.Choice = "";
                    run.LastError = "复活失败：角色可能为硬核模式或客户端拒绝复活";
                }
                return;
            }
            Player? now = FindOnlineByName(run.Key);
            if (now is not null) lock (run.Sync) run.Player = now;
            if (choice == "retreat")
            {
                await FinishRunAsync(run, "死亡撤退", warpHome: false);
                return;
            }
            string note;
            if (choice == "restart")
            {
                // 「全新挑战」：丢弃旧塔的计时/击杀/通过层数，从第 1 层开始一座全新的塔（不再沿用死亡层）；
                // 同时清空大仓库1与大仓库2里上一座塔留下的所有物品，方便下次挑战继续存放。
                await ClearChallengeStashAsync(now ?? run.Player);
                Interlocked.Exchange(ref _challengeStashItems, 0);
                Interlocked.Exchange(ref _challengeStashStacks, 0);
                Interlocked.Exchange(ref _challengeStash2Items, 0);
                Interlocked.Exchange(ref _challengeStash2Stacks, 0);
                string abandoned;
                lock (run.Sync)
                    abandoned = $"命运之塔已重置（阵亡后选择全新挑战）：原进度 {run.ClearedFloors}/{TowerTotalFloors} 层，用时 {FormatElapsed(Math.Max(0, (DateTimeOffset.UtcNow - run.StartedAt).TotalSeconds))}，击杀 {run.Kills}。";
                _challengeLastSummary = abandoned;
            lock (run.Sync)
                    {
                        run.StartedAt = DateTimeOffset.UtcNow;
                        run.Kills = 0;
                        run.ClearedFloors = 0;
                        run.DeathFloor = 1;
                        run.CurrentFloor = 1;
                        run.Summary = "";
                        run.MinionsEnabled = false;
                        run.BossSpawned = false;
                        run.TotalBosses = TowerTotalWaves;
                        run.BossesSpawned = 0;
                        run.BossVarietyId = "";
                        run.BossVarietyName = "";
                        run.WavesSpawned = 0;
                        run.TotalWaves = TowerTotalWaves;
                        run.SpawnedMonsters = 0;
                        run.TotalMonsters = TowerTotalMonsterCount;
                        run.PoolTotal = TowerNormalMonsterCount;
                    run.Pool.Clear();
                    run.WaveCleared = false;
                    run.NextWaveAt = DateTimeOffset.MaxValue;
                    run.NextMinionAt = DateTimeOffset.MaxValue;
                    run.WaveIds.Clear();
                    run.BossIds.Clear();
                    run.MinionIds.Clear();
                    run.PortalIds.Clear();
                    run.DifficultyLabel = "";
                    run.DifficultyLifePct = 0;
                    run.DifficultyDamagePct = 0;
                    run.StashStored = 0;
                    run.RareDropsKept = 0;
                }
            }
            lock (run.Sync)
            {
                run.State = "travel";
                run.CurrentFloor = targetFloor;
                run.ExpectingFloor = targetFloor;
                run.DeathFloor = targetFloor;
                run.TravelStartedAt = DateTimeOffset.UtcNow;
                run.TravelFailed = false;
                run.LastError = "";
                // 注意：不复位 InstanceNumber/InstanceCreated —— 复活传送落到苦难之塔的新实例，
                // travel 分支据此识别「已到达」，再进入 StartFloorAsync。
                note = choice == "continue" ? $"已在第 {targetFloor} 层重新开始。" : $"全新挑战：命运之塔从第 1 层重新开始。";
                run.LastNote = note;
            }
            if (choice == "restart") SweepChallengeCache("restart");
            await TellPlayer(now ?? run.Player, note);
        }
        catch (Exception e)
        {
            lock (run.Sync) run.LastError = "复活流程异常：" + e.Message;
            mod?.Log("命运之塔复活流程异常: " + e.Message);
        }
        finally { run.Gate.Release(); }
    }

    async Task<bool> TryResurrectAsync(ChallengeRun run)
    {
        Player? current = FindOnlineByName(run.Key);
        if (current is not null && !current.LeavingArea && current.PlayerLife > 0) return true;
        try
        {
            if (current is not null)
            {
                Player p = current;
                await p.Frames.Run(async () => { await Game.Resurrect(p, false); });
            }
        }
        catch (Exception e)
        {
            lock (run.Sync) run.LastError = "复活异常：" + e.Message;
            mod?.Log("命运之塔复活失败: " + e.Message);
            return false;
        }
        for (int i = 0; i < 50 && !run.Cts.IsCancellationRequested; i++)
        {
            await Task.Delay(100);
            Player? now = FindOnlineByName(run.Key);
            if (now is not null && !now.LeavingArea && now.PlayerLife > 0)
            {
                lock (run.Sync) run.Player = now;
                return true;
            }
        }
        return false;
    }

    // ---- events ----------------------------------------------------------------------------

    static bool IsChallengeArena(Player player) =>
        player.Layout.Id.Equals(TowerArenaAreaId, StringComparison.Ordinal);

    Task OnChallengePlayerEntered(Player player)
    {
        // 回到藏身处/城镇/其它地图：把已经没人的挑战场地实例从 InstanceStore 移除，并清掉对应种子的关卡生成缓存。
        if (!IsChallengeArena(player))
        {
            SweepChallengeCache("return");
            ScheduleCacheSweepRetry();
        }
        return Task.CompletedTask;
    }

    /// <summary>入场/结束瞬间旧连接可能还没完成 Leave：1.5 秒后再扫一次，确保空实例与关卡缓存不会遗留。</summary>
    void ScheduleCacheSweepRetry()
    {
        if (_challengeInstanceRefs.IsEmpty) return;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(1500); SweepChallengeCache("retry"); }
            catch (Exception) { }
        });
    }

    /// <summary>清理已经没人占用的挑战场地实例（Program.Instances）与关卡缓存（ServerLevels 的已生成布局/play context）。
    /// 在线玩家仍在该实例/该区域时跳过，因此可以在任意时刻调用。</summary>
    void SweepChallengeCache(string why)
    {
        if (_challengeInstanceRefs.IsEmpty) return;
        foreach (var entry in _challengeInstanceRefs)
        {
            ChallengeInstanceRef r = entry.Value;
            bool held = false;
            foreach (Player p in Program.InGame.Keys)
            {
                if (p.Closed || p.LeavingArea || !IsChallengeArena(p)) continue;
                if (p.InstanceNumber == r.InstanceNumber && p.InstanceCreated == r.InstanceCreated) { held = true; break; }
            }
            if (held) continue;
            int removedInstances = 0;
            bool active = false;
            try
            {
                // 可选网关接口（本地网关补丁）：官方 LocalExile 网关没有 RemoveEmpty 时静默跳过，不阻塞发布构建。
                var store = Program.Instances;
                System.Reflection.MethodInfo? removeEmpty = store.GetType().GetMethod("RemoveEmpty",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance, null,
                    [typeof(ulong), typeof(long), typeof(bool).MakeByRefType()], null);
                if (removeEmpty is not null)
                {
                    object?[] args = [r.InstanceNumber, r.InstanceCreated, false];
                    if (removeEmpty.Invoke(store, args) is int n) removedInstances = n;
                    active = args[2] is bool b && b;
                }
            }
            catch (Exception e) { mod?.Log($"命运之塔清理实例缓存失败（{why}）：{e.Message}"); }
            if (active) continue; // 还有连接占着该实例，下次再清
            int removedLevels = 0;
            try
            {
                // 可选网关接口（本地网关补丁）：官方 LocalExile 网关没有 ForgetArea 时跳过关卡缓存清理。
                System.Reflection.MethodInfo? forgetArea = typeof(ServerLevels).GetMethod("ForgetArea",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static, null,
                    [typeof(string), typeof(System.Collections.Generic.IEnumerable<uint>)], null);
                if (forgetArea is not null)
                {
                    uint[] seeds = [r.Seed];
                    if (forgetArea.Invoke(null, [TowerArenaAreaId, seeds]) is int n) removedLevels = n;
                }
            }
            catch (Exception e) { mod?.Log($"命运之塔清理关卡缓存失败（{why}）：{e.Message}"); }
            _challengeInstanceRefs.TryRemove(entry.Key, out _);
            if (removedInstances > 0 || removedLevels > 0)
            {
                Interlocked.Increment(ref _challengeCacheSweeps);
                Interlocked.Add(ref _challengeCleanedInstances, removedInstances);
                Interlocked.Add(ref _challengeCleanedLevels, removedLevels);
                mod?.Log($"命运之塔缓存清理（{why}）：实例 {r.InstanceNumber}/{r.InstanceCreated} 种子 {r.Seed} 移除实例 {removedInstances}、关卡缓存 {removedLevels}");
            }
        }
    }

    Task OnChallengePlayerDeath(PlayerDiedContext ctx)
    {
        if (FindRun(ctx.Player) is not { } run) return Task.CompletedTask;
        lock (run.Sync) run.Player = ctx.Player;
        int floor;
        bool active = false;
        lock (run.Sync)
        {
            if (run.State is "combat" or "cleared" or "travel" or "clearing" or "portal")
            {
                int fallen = run.State is "portal" or "travel" ? run.ExpectingFloor : run.CurrentFloor;
                run.DeathFloor = Math.Clamp(fallen <= 0 ? 1 : fallen, 1, TowerTotalFloors);
                run.State = "choice";
                run.Choice = "";
                active = true;
            }
            floor = run.DeathFloor;
        }
        if (active)
        {
            string text = $"你在命运之塔第 {floor} 层倒下了：选择「同层继续」（在第 {floor} 层重来）、「全新挑战」（重置计时/击杀/进度，从第 1 层开始一座全新的塔）或「撤退结算」。";
            lock (run.Sync) run.LastNote = text;
            _ = Task.Run(() => TellPlayer(ctx.Player, text));
        }
        return Task.CompletedTask;
    }

    PendingTransfer? ChallengeResurrectDestination(Player player, bool inTown)
    {
        if (FindRun(player) is not { } run) return null;
        lock (run.Sync)
        {
            run.Player = player;
            if (run.State is not ("choice" or "resurrecting")) return null;
            switch (run.Choice)
            {
                case "continue":
                case "restart":
                {
                    int floor = run.ExpectingFloor;
                    if (floor < 1 || floor > TowerTotalFloors) return null;
                    ushort hash = TowerArenaHash();
                    return hash == 0 ? null : new PendingTransfer(hash, 0, true, AtSpawn: true);
                }
                case "retreat":
                {
                    ushort home = HomeHideoutHash(player);
                    return home == 0 ? null : new PendingTransfer(home, 0, false, AtWaypoint: true);
                }
                default: return null;
            }
        }
    }

    // ---- driver & ticks --------------------------------------------------------------------

    async Task RunChallengeDriverAsync(ChallengeRun run)
    {
        CancellationToken token = run.Cts.Token;
        while (!token.IsCancellationRequested)
        {
            try { await Task.Delay(TowerTickMs, token); }
            catch (OperationCanceledException) { break; }
            try { await TickChallengeAsync(run, token); }
            catch (OperationCanceledException) { break; }
            catch (Exception e)
            {
                lock (run.Sync) run.LastError = e.Message;
                mod?.Log("命运之塔状态机异常: " + e.Message);
            }
            // 之前楼层/重开后遗留的空实例与关卡缓存：玩家已经不在其中时顺手清掉（保留当前实例及在线玩家所在实例）。
            if (_challengeInstanceRefs.Count > 1) SweepChallengeCache("tick");
        }
    }

    async Task TickChallengeAsync(ChallengeRun run, CancellationToken token)
    {
        if (!await run.Gate.WaitAsync(0, token)) return;
        try
        {
            string state;
            int expecting;
            lock (run.Sync) { state = run.State; expecting = run.ExpectingFloor; }
            if (state is "done" or "resurrecting") return;
            // 切区/重连会换新连接与新 Player 对象：按角色名找回当前对象；短暂空窗不算离线。
            Player? found = FindOnlineByName(run.Key);
            if (found is null)
            {
                DateTimeOffset since;
                lock (run.Sync)
                {
                    if (run.MissingSince == default) run.MissingSince = DateTimeOffset.UtcNow;
                    since = run.MissingSince;
                }
                if ((DateTimeOffset.UtcNow - since).TotalSeconds > 20)
                    await FinishRunAsync(run, "角色离线", warpHome: false);
                return;
            }
            lock (run.Sync) { run.MissingSince = default; run.Player = found; }
            Player player = found;
            if (state == "choice")
            {
                // 玩家没经面板选择，直接点了原生死亡界面的复活按钮：视为放弃本局。
                if (player.PlayerLife > 0 && !player.LeavingArea)
                    await FinishRunAsync(run, "已复活离开", warpHome: false);
                return;
            }
            if (player.LeavingArea) return;
            if (player.PlayerLife == 0) return; // 死亡事件会把状态切到 choice
            if (state is "combat" or "cleared" or "clearing") await TickFloorGraceAsync(run, player);

            string areaId = player.Layout.Id;
            if (state == "portal")
            {
                if (expecting > 0 && AreaArrived(run, player, areaId))
                {
                    await StartFloorAsync(run, expecting);
                    return;
                }
                string source;
                ulong sourceInstance;
                long sourceCreated;
                DateTimeOffset started;
                lock (run.Sync)
                {
                    source = run.SourceAreaId;
                    sourceInstance = run.InstanceNumber;
                    sourceCreated = run.InstanceCreated;
                    started = run.TravelStartedAt;
                }
                bool stillWaiting = areaId.Equals(source, StringComparison.Ordinal)
                    && player.InstanceNumber == sourceInstance && player.InstanceCreated == sourceCreated;
                if (!stillWaiting)
                {
                    await FinishRunAsync(run, "未进入试炼场地", warpHome: false);
                    return;
                }
                if ((DateTimeOffset.UtcNow - started).TotalSeconds > 180)
                    await FinishRunAsync(run, "入口传送门超时", warpHome: false);
                return;
            }
            if (state == "travel")
            {
                if (expecting == 0)
                {
                    await FinishRunAsync(run, "死亡撤退", warpHome: false);
                    return;
                }
                if (AreaArrived(run, player, areaId))
                {
                    await StartFloorAsync(run, expecting);
                    return;
                }
                bool failed;
                DateTimeOffset started;
                lock (run.Sync) { failed = run.TravelFailed; started = run.TravelStartedAt; }
                if (failed)
                {
                    await FinishRunAsync(run, "传送被拒绝", warpHome: false);
                    return;
                }
                if ((DateTimeOffset.UtcNow - started).TotalSeconds > TowerTravelTimeoutSeconds)
                    await FinishRunAsync(run, "进入试炼场地超时", warpHome: false);
                return;
            }
            if (state == "combat")
            {
                if (!areaId.Equals(TowerArenaAreaId, StringComparison.Ordinal))
                {
                    await FinishRunAsync(run, "离开挑战区域", warpHome: false);
                    return;
                }
                await TickCombatAsync(run);
                return;
            }
            if (state == "cleared")
            {
                if (expecting > 0 && AreaArrived(run, player, areaId))
                {
                    await StartFloorAsync(run, expecting);
                    return;
                }
                if (!areaId.Equals(TowerArenaAreaId, StringComparison.Ordinal))
                    await FinishRunAsync(run, "已离开挑战", warpHome: false);
                return;
            }
        }
        finally { run.Gate.Release(); }
    }

    /// <summary>玩家是否已到达试炼场地的新实例（各层场地同为苦难之塔，换实例才算到达）。</summary>
    static bool AreaArrived(ChallengeRun run, Player player, string areaId)
    {
        if (!areaId.Equals(TowerArenaAreaId, StringComparison.Ordinal)) return false;
        lock (run.Sync)
            return player.InstanceNumber != run.InstanceNumber || player.InstanceCreated != run.InstanceCreated;
    }

    async Task TickCombatAsync(ChallengeRun run)
    {
        Player player = run.Player;
        int floor;
        lock (run.Sync) floor = run.CurrentFloor;
        bool cleared = false;
        var announces = new List<string>(4);
        try
        {
            await player.Frames.Run(async () =>
            {
                // 先清掉苦难之塔场地自带的原生怪物/Boss（以及残留外来怪），只保留本局追踪的挑战怪物。
                int foreign = await ClearForeignMonstersAsync(run, player);
                if (foreign > 0) lock (run.Sync) run.ForeignCleared += foreign;
                if (player.Npcs.Count > 0) await ClearArenaNpcsAsync(player);
                PruneTracked(run, player);
                var (mapAreaId, level) = TowerFloor(floor);
                DateTimeOffset tick = DateTimeOffset.UtcNow;
                int spawnWave = 0;
                bool spawnMinions = false;
                lock (run.Sync)
                {
                    // 波次：每波 49 只普通/魔法/稀有怪 + 1 只对应地图等阶 Boss（共 5 波）；一波清空后等 5 秒出下一波；未清完则本波生成 30 秒后直接出下一波。
                    if (run.State == "combat" && !FloorSpawningDone(run))
                    {
                        if (run.WavesSpawned == 0)
                        {
                            spawnWave = 1;
                        }
                        else if (run.WavesSpawned < TowerTotalWaves)
                        {
                            bool allClear = run.WaveIds.Count == 0 && run.BossIds.Count == 0 && run.MinionIds.Count == 0;
                            if (allClear && !run.WaveCleared)
                            {
                                run.WaveCleared = true;
                                DateTimeOffset due = tick.AddSeconds(TowerWaveDelaySeconds);
                                if (due < run.NextWaveAt) run.NextWaveAt = due;
                            }
                            if (tick >= run.NextWaveAt) spawnWave = run.WavesSpawned + 1;
                        }
                    }
                    spawnMinions = run.State == "combat" && run.BossSpawned && run.MinionsEnabled && run.BossIds.Count > 0
                        && run.NextMinionAt != DateTimeOffset.MaxValue && tick >= run.NextMinionAt;
                    // Boss 已全部死亡时清掉增援计时，下一波新 Boss 生成后会重新排程（避免沿用旧的到期时间立刻刷小兵）。
                    if (run.State == "combat" && run.BossIds.Count == 0) run.NextMinionAt = DateTimeOffset.MaxValue;
                }
                if (spawnWave >= 1 && spawnWave <= TowerTotalWaves)
                {
                    string msg = await SpawnWaveAsync(player, run, floor, mapAreaId, level, spawnWave);
                    if (msg.Length > 0) announces.Add(msg);
                }
                if (spawnMinions)
                {
                    bool bossAlive;
                    lock (run.Sync) bossAlive = run.BossIds.Count > 0;
                    if (bossAlive)
                    {
                        // 增援小兵静默生成（不再刷聊天提示），仍计入清场判定。
                        await SpawnMinionBatchAsync(player, run, floor, mapAreaId, level);
                        lock (run.Sync) run.NextMinionAt = tick.AddSeconds(TowerMinionBatchIntervalSeconds);
                    }
                    else lock (run.Sync) run.NextMinionAt = DateTimeOffset.MaxValue;
                }
                lock (run.Sync)
                    cleared = FloorSpawningDone(run)
                        && run.WaveIds.Count == 0 && run.BossIds.Count == 0 && run.MinionIds.Count == 0;
            });
        }
        catch (Exception e)
        {
            lock (run.Sync) run.LastError = "刷怪失败：" + e.Message;
            return;
        }
        if (announces.Count > 0) await TellPlayer(player, string.Join("\n", announces));
        if (cleared) await FloorClearedAsync(run);
    }

    /// <summary>本层 5 波是否都已生成（每波 49 普通怪 + 1 Boss）；生成结束后只剩清场判定。</summary>
    static bool FloorSpawningDone(ChallengeRun run) =>
        run.TotalMonsters > 0 && run.WavesSpawned >= TowerTotalWaves;

    /// <summary>清掉场地中不属本局追踪的敌对怪物（原生 Boss/怪物、外来残留）。玩家友方随从/图腾保留。</summary>
    static async Task<int> ClearForeignMonstersAsync(ChallengeRun run, Player player)
    {
        GameArea area = player.Area;
        HashSet<uint> keep;
        lock (run.Sync) keep = [.. run.WaveIds, .. run.BossIds, .. run.MinionIds];
        var ids = new List<uint>();
        foreach (var (id, monster) in area.Monsters)
        {
            if (keep.Contains(id) || monster.FightsForPlayers || monster.AlliedMinion || monster.OwnerId is not null
                || monster.SummonerId is not null || !monster.Hostile) continue;
            ids.Add(id);
        }
        if (ids.Count == 0) return 0;
        int removed = 0;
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
            if (player.Instance is { } instance) instance.World.MonsterOrigins.TryRemove(id, out _);
            removed++;
        }
        foreach (uint id in ids)
        {
            try { await Game.SendWorldRemoval(player, id); }
            catch (Exception) { }
        }
        return removed;
    }

    void PruneTracked(ChallengeRun run, Player player)
    {
        var area = player.Area;
        lock (run.Sync)
        {
            foreach (uint id in run.WaveIds.ToArray())
                if (!MonsterAlive(area, id)) { run.WaveIds.Remove(id); run.Kills++; }
            foreach (uint id in run.MinionIds.ToArray())
                if (!MonsterAlive(area, id)) { run.MinionIds.Remove(id); run.Kills++; }
            foreach (uint id in run.BossIds.ToArray())
                if (!MonsterAlive(area, id)) { run.BossIds.Remove(id); run.Kills++; }
        }
    }

    static bool MonsterAlive(GameArea area, uint id) =>
        area.Monsters.TryGetValue(id, out SpawnedMonster? monster) && !monster.Dead && monster.Life > 0;

    // ---- floor lifecycle -------------------------------------------------------------------

    async Task StartFloorAsync(ChallengeRun run, int floor)
    {
        Player player = run.Player;
        var (mapAreaId, level) = TowerFloor(floor);
        List<MonsterCatalog.Variety> source = FloorPool(mapAreaId);
        if (source.Count == 0)
        {
            lock (run.Sync) run.LastError = $"第 {floor} 层对应地图 {mapAreaId} 没有可用怪物池";
            await FinishRunAsync(run, "开始楼层失败", warpHome: false);
            return;
        }
        int normalTotal = TowerNormalMonsterCount;
        var draw = new List<MonsterCatalog.Variety>(normalTotal);
        var shuffled = new List<MonsterCatalog.Variety>(source);
        while (draw.Count < normalTotal)
        {
            Shuffle(shuffled);
            int take = Math.Min(normalTotal - draw.Count, shuffled.Count);
            draw.AddRange(shuffled.GetRange(0, take));
        }
        // 每波 49 只普通怪 + 1 只对应地图等阶 Boss：开层只准备 5 波普通怪池，Boss 在各波生成时随机抽取。
        (int diffLife, int diffDamage, _, string diffLabel) = FloorDifficulty(floor);
        bool started = false;
        string error = "";
        var intro = new List<string>(4);
        try
        {
            await player.Frames.Run(async () =>
            {
                // 进入挑战场地后关闭之前生成的入口传送门（含入口门外其它已记录的临时门）。
                uint[] oldPortals;
                lock (run.Sync) oldPortals = run.PortalIds.Count > 0 ? [.. run.PortalIds] : [];
                if (oldPortals.Length > 0)
                {
                    IPlayerWorld world = Program.WorldOf(player);
                    foreach (uint portalId in oldPortals)
                    {
                        try { await world.RemovePortalAsync(portalId); }
                        catch (Exception) { /* 旧传送门可能属于上一实例/已自动关闭 */ }
                    }
                }
                await ClearAreaMonstersAsync(player);
                await ClearArenaNpcsAsync(player);
                lock (run.Sync)
                {
                    run.CurrentFloor = floor;
                    run.State = "combat";
                    run.AreaId = TowerArenaAreaId;
                    run.MapAreaId = mapAreaId;
                    run.InstanceNumber = player.InstanceNumber;
                    run.InstanceCreated = player.InstanceCreated;
                    run.Pool.Clear();
                    run.Pool.AddRange(draw);
                    run.PoolTotal = normalTotal;
                    run.TotalMonsters = normalTotal + TowerTotalWaves;
                    run.SpawnedMonsters = 0;
                    run.WavesSpawned = 0;
                    run.TotalWaves = TowerTotalWaves;
                    run.BossSpawned = false;
                    run.TotalBosses = TowerTotalWaves;
                    run.BossesSpawned = 0;
                    run.BossVarietyId = "";
                    run.BossVarietyName = "";
                    run.MinionsEnabled = floor >= TowerMinionFirstFloor;
                    run.WaveCleared = false;
                    run.WaveIds.Clear();
                    run.BossIds.Clear();
                    run.MinionIds.Clear();
                    run.PortalIds.Clear();
                    run.NextWaveAt = DateTimeOffset.MaxValue;
                    run.NextMinionAt = DateTimeOffset.MaxValue;
                    run.DifficultyLifePct = diffLife;
                    run.DifficultyDamagePct = diffDamage;
                    run.DifficultyLabel = diffLabel;
                    run.StashStored = 0;
                    run.RareDropsKept = 0;
                }
                // 记录该场地实例（实例号/创建时间/种子），供返回藏身处后清理实例状态与关卡缓存。
                if (player.InstanceNumber != 0)
                    _challengeInstanceRefs[(player.InstanceNumber, player.InstanceCreated)] =
                        new ChallengeInstanceRef(player.InstanceNumber, player.InstanceCreated, player.Seed);
                EnableFloorGrace(run, player, floor);
                string first = await SpawnWaveAsync(player, run, floor, mapAreaId, level, 1);
                if (first.Length > 0) intro.Add(first);
                intro.Add("本层无敌生效中：原地不动保持无敌，移动后立即取消。");
                started = true;
            });
        }
        catch (Exception e)
        {
            error = e.Message;
        }
        if (!started)
        {
            lock (run.Sync) run.LastError = $"开始第 {floor} 层失败：{error}";
            await FinishRunAsync(run, "开始楼层失败", warpHome: false);
            return;
        }
        if (intro.Count > 0) await TellPlayer(player, string.Join("\n", intro));
    }

    /// <summary>1–9 层 Boss 生命额外加成：随层数从 +40% 线性递增到 +130%（第 10 层不额外加成）。</summary>
    static int BossLifeBonusPct(int floor)
    {
        if (floor < 1 || floor > 9) return 0;
        return (int)Math.Round(40.0 + (floor - 1) * (130.0 - 40.0) / 8.0, MidpointRounding.AwayFromZero);
    }

    /// <summary>每层难度：按层数递增怪物生命/伤害，1–9 层 Boss 额外 +40%–130% 生命，并给普通怪一定概率带随机增益（6 层起 Boss 另必带随机增益）。</summary>
    static (int LifePct, int DamagePct, int BuffChancePct, string Label) FloorDifficulty(int floor)
    {
        int life = floor * 15;
        int damage = floor * 8;
        int buff = Math.Clamp(10 + floor * 7, 0, 80);
        int bossLife = BossLifeBonusPct(floor);
        string bossPart = bossLife > 0 ? $"，Boss 生命额外 +{bossLife}%" : "";
        string label = floor >= TowerMinionFirstFloor
            ? $"第 {floor} 层难度：怪物生命 +{life}%、伤害 +{damage}%{bossPart}，普通怪 {buff}% 概率带随机增益，Boss 必带随机增益并每 {TowerMinionBatchIntervalSeconds} 秒增援 {TowerMinionBatchSize} 只带随机增益小兵"
            : $"第 {floor} 层难度：怪物生命 +{life}%、伤害 +{damage}%{bossPart}，普通怪 {buff}% 概率带随机增益";
        return (life, damage, buff, label);
    }

    /// <summary>每波随机抽取 1 只对应地图等阶 Boss（1–5 层 T1–T6；6 层 T7–T10；7–8 层 T11–T14；9 层 T15–T16；10 层 Pinnacle Boss）。</summary>
    TowerBossPlan? SelectWaveBoss(int floor)
    {
        (int minTier, int maxTier, bool special, bool buffs) = floor switch
        {
            <= 5 => (1, 6, false, false),
            6 => (7, 10, false, true),
            7 or 8 => (11, 14, false, true),
            9 => (15, 16, false, true),
            10 => (0, 0, true, true),
            _ => (1, 6, false, false),
        };
        List<MonsterCatalog.Variety> pool = special ? SpecialBossPool() : TierBossPool(minTier, maxTier);
        if (pool.Count == 0) return null;
        MonsterCatalog.Variety variety = pool[Random.Shared.Next(pool.Count)];
        string buffName = "", buffIcon = "";
        (uint Stat, int Value)[] stats = [];
        if (buffs && TowerMonsterBuffs.Length > 0)
        {
            var buff = TowerMonsterBuffs[Random.Shared.Next(TowerMonsterBuffs.Length)];
            buffName = buff.Name;
            buffIcon = buff.Icon;
            stats = buff.Stats;
        }
        return new TowerBossPlan(variety.Id, variety.Name, buffName, buffIcon, stats);
    }

    /// <summary>地图等阶区间的 Boss 池：取 Atlas 各等阶地图的 PackCatalog Bosses（经 MonsterCatalog 解析并去重）。</summary>
    List<MonsterCatalog.Variety> TierBossPool(int minTier, int maxTier) =>
        _towerTierBossPools.GetOrAdd((minTier, maxTier), key =>
        {
            var list = new List<MonsterCatalog.Variety>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            MonsterCatalog? catalog = Game.Monsters;
            if (catalog is null) return list;
            void Collect(string areaId)
            {
                try
                {
                    PackCatalog.AreaPacks? packs = Game.Packs?.For(areaId);
                    if (packs is null) return;
                    foreach (int row in packs.Bosses)
                    {
                        MonsterCatalog.Variety? variety = catalog.Find(row);
                        if (variety is { Supported: true } && seen.Add(variety.Id)) list.Add(variety);
                    }
                }
                catch (Exception) { }
            }
            try
            {
                AtlasCatalog atlas = Game.MapDevices?.Atlas ?? new AtlasCatalog(Program.Items);
                foreach (AtlasCatalog.Layout layout in atlas.Layouts)
                {
                    if (layout.Tier < key.Min || layout.Tier > key.Max) continue;
                    Collect(layout.Id);
                }
            }
            catch (Exception e)
            {
                mod?.Log($"命运之塔读取 T{key.Min}–T{key.Max} 地图 Boss 池失败: {e.Message}");
            }
            // 兜底：Atlas 数据不可用时按预置的地图列表收集该区间能对上的地图 Boss。
            if (list.Count == 0)
                foreach (var (areaId, level) in TowerFloors)
                {
                    int tier = Math.Clamp(level - 67, 1, 16);
                    if (tier >= key.Min && tier <= key.Max) Collect(areaId);
                }
            if (list.Count == 0)
                foreach (string id in TowerGuardianVarieties.Concat(TowerFinalBossVarieties))
                    if (catalog.Find(id) is { Supported: true } variety && seen.Add(variety.Id)) list.Add(variety);
            return list;
        });

    /// <summary>第 10 层最终 Boss 池（Pinnacle Boss：塑界者/裂界者/希鲁斯/贤主/灼烙总督/吞噬天地/维纳留斯/漠视化身/恐惧化身/恐慌化身）。</summary>
    List<MonsterCatalog.Variety> SpecialBossPool() =>
        _towerTierBossPools.GetOrAdd((0, 0), _ =>
        {
            var list = new List<MonsterCatalog.Variety>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            MonsterCatalog? catalog = Game.Monsters;
            if (catalog is null) return list;
            foreach (string id in TowerFinalBossVarieties)
            {
                MonsterCatalog.Variety? variety = catalog.Find(id);
                if (variety is { Supported: true } && seen.Add(variety.Id)) list.Add(variety);
            }
            if (list.Count == 0)
                foreach (string id in TowerGuardianVarieties)
                {
                    MonsterCatalog.Variety? variety = catalog.Find(id);
                    if (variety is { Supported: true } && seen.Add(variety.Id)) list.Add(variety);
                }
            return list;
        });

    /// <summary>清空新实例自带的原版怪物，使场地只留下挑战刷出的怪物（在区域帧内调用）。</summary>
    static async Task<int> ClearAreaMonstersAsync(Player player)
    {
        GameArea area = player.Area;
        uint[] ids = area.Monsters.Keys.ToArray();
        if (ids.Length == 0) return 0;
        int removed = 0;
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
            if (player.Instance is { } instance) instance.World.MonsterOrigins.TryRemove(id, out _);
            removed++;
        }
        foreach (uint id in ids) await Game.SendWorldRemoval(player, id);
        return removed;
    }

    /// <summary>移除本实例里所有 NPC（赛季 NPC、大师等），让场地只保留挑战怪物（在区域帧内调用）。</summary>
    static async Task<int> ClearArenaNpcsAsync(Player player)
    {
        uint[] ids;
        lock (player.Npcs)
        {
            if (player.Npcs.Count == 0) return 0;
            ids = [.. player.Npcs.Keys];
            player.Npcs.Clear();
        }
        int removed = 0;
        foreach (uint id in ids)
        {
            try
            {
                await Game.SendWorldRemoval(player, id, $"命运之塔：移除场地 NPC 0x{id:x}");
                removed++;
            }
            catch (Exception) { /* 单个 NPC 移除失败不阻塞开层 */ }
        }
        return removed;
    }

    /// <summary>进入楼层后开启无敌：此时记录位置；移动前一直保持，移动后取消（不覆盖玩家原有的神模式）。</summary>
    static void EnableFloorGrace(ChallengeRun run, Player player, int floor)
    {
        var pos = player.Walk.Position(Game.AreaTime(player));
        lock (run.Sync)
        {
            run.GracePriorImmune = player.Immune;
            run.GraceActive = true;
            run.GraceX = pos.X;
            run.GraceY = pos.Y;
            run.GraceFloor = floor;
        }
        player.Immune = true;
    }

    /// <summary>取消楼层无敌（恢复为进入前的 Immune，若原本就是 true 则保持 true）。</summary>
    static bool ReleaseFloorGrace(ChallengeRun run, Player player)
    {
        bool prior;
        lock (run.Sync)
        {
            if (!run.GraceActive) return false;
            run.GraceActive = false;
            prior = run.GracePriorImmune;
        }
        if (!prior && !player.Closed) player.Immune = false;
        return true;
    }

    /// <summary>每 tick 观察位置：离落点超过阈值即视为移动并取消无敌；原地不动则保持无敌（在区域帧内读写）。</summary>
    async Task TickFloorGraceAsync(ChallengeRun run, Player player)
    {
        bool active;
        lock (run.Sync) active = run.GraceActive;
        if (!active) return;
        bool released = false;
        int floor = 0;
        try
        {
            await player.Frames.Run(async () =>
            {
                bool stillActive;
                int gx, gy;
                lock (run.Sync)
                {
                    stillActive = run.GraceActive;
                    gx = run.GraceX;
                    gy = run.GraceY;
                    floor = run.GraceFloor;
                }
                if (!stillActive) return;
                var pos = player.Walk.Position(Game.AreaTime(player));
                long dx = pos.X - gx, dy = pos.Y - gy;
                if (dx * dx + dy * dy < TowerGraceMoveCellsSq) return;
                released = ReleaseFloorGrace(run, player);
                await Task.CompletedTask;
            });
        }
        catch (Exception) { return; }
        if (!released) return;
        string text = $"已移动，第 {floor} 层无敌取消。";
        lock (run.Sync) run.LastNote = text;
        await TellPlayer(player, text);
    }

    async Task FloorClearedAsync(ChallengeRun run)
    {
        Player player = run.Player;
        int floor;
        lock (run.Sync)
        {
            if (run.State != "combat") return;
            run.State = "clearing";
            floor = run.CurrentFloor;
            run.ClearedFloors = Math.Max(run.ClearedFloors, floor);
        }

        await RegisterFloorRewardAsync(run, floor, player);

        if (floor >= TowerTotalFloors)
        {
            bool portal = await SpawnHomePortalAsync(run);
            string clear = portal
                ? $"第 {floor} 层已清空，命运之塔通关！传送门已开启。"
                : $"第 {floor} 层已清空，命运之塔通关！";
            lock (run.Sync) run.LastNote = clear;
            await TellPlayer(player, clear);
            await FinishRunAsync(run, "通关", warpHome: false);
            return;
        }

        int next = floor + 1;
        bool portals = await SpawnExitPortalsAsync(run, next);
        string done;
        lock (run.Sync)
        {
            run.ExpectingFloor = next;
            run.State = "cleared";
            if (!portals) run.LastError = "传送门生成失败：可用面板/网页的「生成下一层传送门」";
            done = portals
                ? $"第 {floor} 层已清空，传送门已开启（可进入第 {next} 层或返回藏身处）。"
                : $"第 {floor} 层已清空（传送门未能生成，可用「生成下一层传送门」进入第 {next} 层）。";
            run.LastNote = done;
        }
        await TellPlayer(player, done);
    }

    /// <summary>第 10 层通关后的返回传送门（目标：玩家自己的藏身处，原实例）。</summary>
    async Task<bool> SpawnHomePortalAsync(ChallengeRun run)
    {
        Player player = run.Player;
        string homeId = HomeHideoutAreaId(player);
        if (homeId.Length == 0) return false;
        bool ok = false;
        try
        {
            await player.Frames.Run(async () =>
            {
                IPlayerWorld world = Program.WorldOf(player);
                var pos = player.Walk.Position(Game.AreaTime(player));
                string owner = player.Character?.Name ?? "";
                (int X, int Y) spot = world.FindOpenSpot((pos.X, pos.Y + 5), 2, 8) ?? pos;
                uint? portal = await world.SpawnPortalAsync(spot.X, spot.Y, homeId, new PortalOptions(NewInstance: false, Owner: owner));
                lock (run.Sync)
                {
                    if (portal is uint id) { run.PortalIds.Add(id); ok = true; }
                }
            });
        }
        catch (Exception e)
        {
            lock (run.Sync) run.LastError = "生成传送门失败：" + e.Message;
            ok = false;
        }
        return ok;
    }

    /// <summary>清层后的两个传送门之一：回自己藏身处；之二：下一层（苦难之塔新实例）。
    /// 两门分列玩家两侧并强制最小间距（12 格），防止误点。</summary>
    const int TowerExitPortalSeparation = 12;

    async Task<bool> SpawnExitPortalsAsync(ChallengeRun run, int nextFloor)
    {
        Player player = run.Player;
        string homeId = HomeHideoutAreaId(player);
        if (homeId.Length == 0) return false;
        bool ok = false;
        try
        {
            await player.Frames.Run(async () =>
            {
                IPlayerWorld world = Program.WorldOf(player);
                var pos = player.Walk.Position(Game.AreaTime(player));
                string owner = player.Character?.Name ?? "";
                // 两门分别放在玩家左/右约 TowerExitPortalSeparation 格外；FindOpenSpot 的 avoid 再保证彼此至少相隔 TowerExitPortalSeparation 格。
                (int X, int Y) homeNear = (pos.X - TowerExitPortalSeparation, pos.Y + 2);
                (int X, int Y) nextNear = (pos.X + TowerExitPortalSeparation, pos.Y + 2);
                (int X, int Y) homeSpot = world.FindOpenSpot(homeNear, 2, 10)
                    ?? world.FindOpenSpot((pos.X - TowerExitPortalSeparation, pos.Y + 6), 4, 18)
                    ?? pos;
                (int X, int Y) nextSpot = world.FindOpenSpot(nextNear, 2, 10, [homeSpot], TowerExitPortalSeparation)
                    ?? world.FindOpenSpot((pos.X + TowerExitPortalSeparation, pos.Y + 6), 4, 18, [homeSpot], TowerExitPortalSeparation)
                    ?? world.FindOpenSpot(pos, TowerExitPortalSeparation, TowerExitPortalSeparation + 16, [homeSpot], TowerExitPortalSeparation)
                    ?? pos;
                long dx = nextSpot.X - homeSpot.X, dy = nextSpot.Y - homeSpot.Y;
                if (dx * dx + dy * dy < (long)TowerExitPortalSeparation * TowerExitPortalSeparation)
                {
                    // 兜底：仍无法隔开时把下一层门放到离返回门更远的反向位置。
                    nextSpot = world.FindOpenSpot((homeSpot.X + (homeSpot.X >= pos.X ? TowerExitPortalSeparation + 2 : -(TowerExitPortalSeparation + 2)), homeSpot.Y),
                        2, 12, [homeSpot], TowerExitPortalSeparation) ?? nextSpot;
                }
                uint? home = await world.SpawnPortalAsync(homeSpot.X, homeSpot.Y, homeId, new PortalOptions(NewInstance: false, Owner: owner));
                uint? next = await world.SpawnPortalAsync(nextSpot.X, nextSpot.Y, TowerArenaAreaId, new PortalOptions(NewInstance: true, Owner: owner));
                lock (run.Sync)
                {
                    if (home is uint a) run.PortalIds.Add(a);
                    if (next is uint b) run.PortalIds.Add(b);
                }
                ok = home is not null && next is not null;
            });
        }
        catch (Exception e)
        {
            lock (run.Sync) run.LastError = "生成传送门失败：" + e.Message;
            ok = false;
        }
        return ok;
    }

    // ---- spawning --------------------------------------------------------------------------

    /// <summary>把难度（生命/伤害加成）与随机增益合并成怪物 ExtraMods（MonsterModEffects 会实际计算这些 Stat）。
    /// hiddenLifePct / hiddenDamagePct 非 0 时写入地图 Boss 隐藏倍率（用于抵消苦难之塔对 Pinnacle Boss 的地图 Boss 放大）。</summary>
    static MonsterModSet? MonsterExtraMods(int lifePct, int damagePct, (uint Stat, int Value)[]? buffStats = null,
        int hiddenLifePct = 0, int hiddenDamagePct = 0)
    {
        var stats = new Dictionary<uint, int>();
        if (lifePct != 0) stats[MonsterModCatalog.EncounterLifeStat] = lifePct;
        if (damagePct != 0) stats[Stat.DamagePlusPct] = damagePct;
        if (hiddenLifePct != 0) stats[MonsterModCatalog.MapHiddenLifeStat] = hiddenLifePct;
        if (hiddenDamagePct != 0) stats[MonsterModCatalog.MapHiddenDamageStat] = hiddenDamagePct;
        if (buffStats is not null)
            foreach (var (stat, value) in buffStats)
                stats[stat] = stats.GetValueOrDefault(stat) + value;
        return stats.Count == 0 ? null : new MonsterModSet([], [], new MonsterModEffects(stats));
    }

    /// <summary>普通怪随机稀有度：普通 78% / 魔法 18% / 稀有 4%（稀有怪少一些，配合每层稀有装备上限控制仓库占用）。</summary>
    static MonsterRarity RollNormalRarity()
    {
        int r = Random.Shared.Next(100);
        return r < 78 ? MonsterRarity.Normal : r < 96 ? MonsterRarity.Magic : MonsterRarity.Rare;
    }

    /// <summary>苦难之塔（IsMapArea）里这只 Boss 变体是否会被地图 Boss 隐藏倍率放大（Boss 血条 / 地图圣甲虫 Boss / 超越 Boss）。
    /// 与 Monsters.IsMapBossVariety 的公开部分一致；竞技场无地图开启记录，故不含自定义地图见证 Boss。</summary>
    static bool IsArenaMapBossScaled(Player player, string varietyId)
    {
        try
        {
            if (Game.MapDevices?.IsMapArea(player.Layout.Hash) != true) return false;
            MonsterCatalog.Variety? variety = Game.Monsters?.Find(varietyId);
            if (variety is null) return false;
            return variety.BossHealthBar || MapScarabBosses.IsBoss(variety) || MapBeyond.IsBoss(variety);
        }
        catch (Exception) { return false; }
    }

    /// <summary>第 10 层 Pinnacle Boss：抵消苦难之塔作为地图区域自动叠加的地图 Boss 隐藏生命/伤害倍率
    /// （84 级 BossLifePercentIncrease + MonsterMapDifficulty = +2163% 生命，原来让塑界者/贤主血量膨胀 22.63 倍、几乎打不动）。
    /// 传入负的 MapHiddenLifeStat/MapHiddenDamageStat 后，PrepareHostileMods 的 hasMapTier 为真，只再加 BossLifePct，
    /// 两者相加正好归零，Boss 只保留挑战本身的生命/伤害加成与随机增益。</summary>
    static (int Life, int Damage) MapBossCancelFor(Player player, string varietyId, int level)
    {
        if (!IsArenaMapBossScaled(player, varietyId) || Game.Monsters is not { } catalog) return (0, 0);
        var (bossLife, bossDamage, _, _) = catalog.MapBossDifficultyPct(level);
        return (-bossLife, -bossDamage);
    }

    /// <summary>生成第 waveNo 波：49 只普通/魔法/稀有怪 + 1 只本层对应地图等阶随机 Boss；每批 10 只、批间 40ms 分帧下发，避免同一帧创建 50 只。</summary>
    async Task<string> SpawnWaveAsync(Player player, ChallengeRun run, int floor, string mapAreaId, int level, int waveNo)
    {
        var drawn = new List<MonsterCatalog.Variety>(TowerWaveNormalCount);
        int totalMonsters, totalWaves, diffLife, diffDamage, diffBuff;
        lock (run.Sync)
        {
            totalMonsters = run.TotalMonsters > 0 ? run.TotalMonsters : TowerTotalMonsterCount;
            totalWaves = run.TotalWaves > 0 ? run.TotalWaves : TowerTotalWaves;
            int take = Math.Min(TowerWaveNormalCount, run.Pool.Count);
            if (take > 0)
            {
                drawn.AddRange(run.Pool.GetRange(0, take));
                run.Pool.RemoveRange(0, take);
            }
            run.WavesSpawned = Math.Max(run.WavesSpawned, waveNo);
            run.WaveCleared = false;
        }
        (diffLife, diffDamage, diffBuff, _) = FloorDifficulty(floor);
        IPlayerWorld world = Program.WorldOf(player);
        var scatterTaken = new List<(int X, int Y)>(TowerWaveNormalCount + 1);
        int spawned = 0;
        int sinceBatch = 0;
        foreach (MonsterCatalog.Variety variety in drawn)
        {
            if (sinceBatch >= TowerSpawnBatchSize)
            {
                sinceBatch = 0;
                try { await Task.Delay(TowerSpawnBatchDelayMs); } catch (Exception) { }
            }
            MonsterRarity rarity = RollNormalRarity();
            (uint Stat, int Value)[]? buffStats = null;
            if (Random.Shared.Next(100) < diffBuff && TowerMonsterBuffs.Length > 0)
                buffStats = TowerMonsterBuffs[Random.Shared.Next(TowerMonsterBuffs.Length)].Stats;
            uint id = await SpawnOneAsync(player, world, variety.Id, (byte)level, rarity,
                MonsterExtraMods(diffLife, diffDamage, buffStats), scatterTaken);
            if (id == 0) continue;
            lock (run.Sync) run.WaveIds.Add(id);
            spawned++;
            sinceBatch++;
        }
        // 每波随机添加 1 只本层对应地图等阶 Boss（1–9 层 Boss 额外生命 +40%–130%）。
        TowerBossPlan? boss = SelectWaveBoss(floor);
        int bossSpawned = 0;
        string bossError = "";
        if (boss is not null)
        {
            int bossLife = diffLife + BossLifeBonusPct(floor);
            // 第 10 层 Pinnacle Boss：抵消苦难之塔作为地图区域的地图 Boss 隐藏倍率（塑界者/贤主等不再被放大 22.63 倍）。
            (int cancelLife, int cancelDamage) = floor == TowerTotalFloors
                ? MapBossCancelFor(player, boss.VarietyId, level) : (0, 0);
            uint bossId = await SpawnOneAsync(player, world, boss.VarietyId, (byte)level, MonsterRarity.Unique,
                MonsterExtraMods(bossLife, diffDamage, boss.BuffStats.Length > 0 ? boss.BuffStats : null, cancelLife, cancelDamage),
                scatterTaken);
            if (bossId != 0)
            {
                lock (run.Sync) run.BossIds.Add(bossId);
                bossSpawned = 1;
            }
            else bossError = $"第 {floor} 层第 {waveNo} 波 Boss 生成失败：{boss.VarietyName}";
        }
        else bossError = $"第 {floor} 层第 {waveNo} 波没有可生成的 Boss 变体";
        DateTimeOffset now = DateTimeOffset.UtcNow;
        lock (run.Sync)
        {
            run.SpawnedMonsters = Math.Min(totalMonsters, run.SpawnedMonsters + spawned + bossSpawned);
            run.WaveCleared = false;
            // 本波生成后 30 秒内即使没清完也会出下一波；清完时由 TickCombatAsync 把 NextWaveAt 提前为清空后 5 秒。
            run.NextWaveAt = waveNo < TowerTotalWaves ? now.AddSeconds(TowerWaveTimeoutSeconds) : DateTimeOffset.MaxValue;
            if (bossSpawned > 0 && boss is not null)
            {
                run.BossSpawned = true;
                run.BossesSpawned++;
                run.BossVarietyId = boss.VarietyId;
                run.BossVarietyName = boss.VarietyName + (boss.BuffName.Length > 0 ? $"〔{boss.BuffName}〕" : "");
                if (run.MinionsEnabled && run.NextMinionAt == DateTimeOffset.MaxValue)
                    run.NextMinionAt = now.AddSeconds(TowerMinionBatchIntervalSeconds);
            }
            if (bossError.Length > 0) run.LastError = bossError;
        }
        // 聊天只提示「第 X 层 · 第 Y/Z 波」。
        string text = $"第 {floor} 层 · 第 {waveNo}/{totalWaves} 波";
        lock (run.Sync) run.LastNote = text;
        return text;
    }

    async Task<string> SpawnMinionBatchAsync(Player player, ChallengeRun run, int floor, string mapAreaId, int level)
    {
        List<MonsterCatalog.Variety> pool = FloorPool(mapAreaId);
        if (pool.Count == 0) return "";
        (int diffLife, int diffDamage, _, _) = FloorDifficulty(floor);
        IPlayerWorld world = Program.WorldOf(player);
        var scatterTaken = new List<(int X, int Y)>(TowerMinionBatchSize);
        for (int i = 0; i < TowerMinionBatchSize; i++)
        {
            MonsterCatalog.Variety variety = pool[Random.Shared.Next(pool.Count)];
            (uint Stat, int Value)[]? buffStats = null;
            if (TowerMonsterBuffs.Length > 0)
                buffStats = TowerMonsterBuffs[Random.Shared.Next(TowerMonsterBuffs.Length)].Stats;
            uint id = await SpawnOneAsync(player, world, variety.Id, (byte)level, MonsterRarity.Normal,
                MonsterExtraMods(diffLife, diffDamage, buffStats), scatterTaken);
            if (id == 0) continue;
            lock (run.Sync) run.MinionIds.Add(id);
        }
        // 增援静默生成，不刷聊天提示。
        return "";
    }

    async Task<uint> SpawnOneAsync(Player player, IPlayerWorld world, string varietyId, byte level, MonsterRarity rarity,
        MonsterModSet? extraMods = null, List<(int X, int Y)>? scatterTaken = null)
    {
        (int X, int Y) spot = PickScatterSpot(player, world, scatterTaken);
        scatterTaken?.Add(spot);
        uint? id = await world.SpawnMonsterAsync(varietyId, spot.X, spot.Y,
            new MonsterSpawnOptions(Level: level, Rarity: rarity, ExtraMods: extraMods));
        return id ?? 0;
    }

    /// <summary>在整张场地内随机挑一个可走的生成点（离玩家至少 8 格、与本波已选点至少相距 3 格），
    /// 让怪物分散站立而不是围着玩家 6–26 格扎堆；找不到时退回较远的环形随机点。
    /// 候选格必须满足怪物碰撞体的净空（<see cref="AreaLayout.WalkableFor"/> size ≥ 3，等同原生刷怪的 WalkableFor），
    /// 不能只踩最外圈净空为 1 的边界格：客户端导航多边形在边界格上没有合法落点，怪物一开始移动/放位移技能就可能出问题。</summary>
    (int X, int Y) PickScatterSpot(Player player, IPlayerWorld world, List<(int X, int Y)>? taken = null)
    {
        (int X, int Y) pos = player.Walk.Position(Game.AreaTime(player));
        AreaLayout layout = player.Layout;
        int gw = Math.Max(1, layout.GridW), gh = Math.Max(1, layout.GridH);
        Func<int, int, bool>? walkable = layout.Walkable;
        bool Free(int cx, int cy)
        {
            int dx = cx - pos.X, dy = cy - pos.Y;
            if (dx * dx + dy * dy < 64) return false; // 距玩家 < 8 格
            if (taken is null || taken.Count == 0) return true;
            for (int i = 0; i < taken.Count; i++)
            {
                int tx = cx - taken[i].X, ty = cy - taken[i].Y;
                if (tx * tx + ty * ty < 9) return false; // 与本波已选点 < 3 格
            }
            return true;
        }
        bool InGrid(int cx, int cy) => cx >= 0 && cy >= 0 && cx < gw && cy < gh;
        bool TrySpot(int cx, int cy, int clearance, out (int X, int Y) spot)
        {
            spot = (cx, cy);
            if (!InGrid(cx, cy)) return false;
            if (clearance > 0 && (layout.Clearance is not null || walkable is not null))
            {
                if (layout.WalkableFor(cx, cy, clearance)) return true;
                return false;
            }
            // 没有净空/可走信息时退回世界服务的开放点查找。
            if (walkable is not null && !walkable(cx, cy)) return false;
            if (world.FindOpenSpot((cx, cy), 0, 3) is { } found) { spot = found; return true; }
            return false;
        }
        // 1) 全场随机：要求净空 ≥ TowerSpawnClearance（怪物身体放得下、离墙/障碍至少 3 格）。
        for (int attempt = 0; attempt < 90; attempt++)
        {
            int cx = Random.Shared.Next(gw), cy = Random.Shared.Next(gh);
            if (TrySpot(cx, cy, TowerSpawnClearance, out (int X, int Y) spot) && Free(spot.X, spot.Y)) return spot;
        }
        // 2) 以玩家为中心的环形随机点，同样要求净空。
        int maxR = Math.Max(12, Math.Min(gw, gh) / 2);
        for (int attempt = 0; attempt < 40; attempt++)
        {
            double angle = Random.Shared.NextDouble() * Math.PI * 2;
            int radius = Random.Shared.Next(12, maxR);
            int cx = (int)Math.Round(pos.X + Math.Cos(angle) * radius);
            int cy = (int)Math.Round(pos.Y + Math.Sin(angle) * radius);
            if (TrySpot(cx, cy, TowerSpawnClearance, out (int X, int Y) spot) && Free(spot.X, spot.Y)) return spot;
        }
        // 3) 放宽到只要求可走（没有净空图的地图）。
        for (int attempt = 0; attempt < 90; attempt++)
        {
            int cx = Random.Shared.Next(gw), cy = Random.Shared.Next(gh);
            if (TrySpot(cx, cy, 0, out (int X, int Y) spot) && Free(spot.X, spot.Y)) return spot;
        }
        // 4) 兜底：从玩家位置逐圈向外找最近的合法落点（半径 8..60，每圈 16 个方向）。
        for (int radius = 8; radius <= 60; radius++)
        {
            for (int k = 0; k < 16; k++)
            {
                double angle = k * Math.PI / 8 + radius * 0.37;
                int cx = (int)Math.Round(pos.X + Math.Cos(angle) * radius);
                int cy = (int)Math.Round(pos.Y + Math.Sin(angle) * radius);
                if (TrySpot(cx, cy, TowerSpawnClearance, out (int X, int Y) spot) && Free(spot.X, spot.Y)) return spot;
            }
        }
        return world.FindOpenSpot((pos.X + Random.Shared.Next(-maxR, maxR), pos.Y + Random.Shared.Next(-maxR, maxR)), 8, 60)
            ?? world.FindOpenSpot(pos, 8, 40)
            ?? world.FindOpenSpot(pos, 6, 30)
            ?? pos;
    }

    /// <summary>某地图区域可刷的普通怪物池：PackCatalog 的 Scattered / Pool 里的 Pack.Entries，经 MonsterCatalog 解析。</summary>
    List<MonsterCatalog.Variety> FloorPool(string areaId) => _challengePools.GetOrAdd(areaId, id =>
    {
        var list = new List<MonsterCatalog.Variety>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        MonsterCatalog? catalog = Game.Monsters;
        if (catalog is null) return list;
        try
        {
            PackCatalog.AreaPacks? packs = Game.Packs?.For(id);
            if (packs is not null)
            {
                foreach (var (pack, _) in packs.Scattered.Concat(packs.Pool))
                {
                    foreach (var (row, _) in pack.Entries)
                    {
                        MonsterCatalog.Variety? variety = catalog.Find(row);
                        if (variety is not { Supported: true } || variety.BossHealthBar) continue;
                        if (seen.Add(variety.Id)) list.Add(variety);
                    }
                }
            }
        }
        catch (Exception e)
        {
            mod?.Log($"读取 {id} 怪物池失败: {e.Message}");
        }
        if (list.Count == 0)
        {
            // 兜底：数据缺表时用全部可用且非 Boss 的怪物变体（仍走真实 SpawnMonsterAsync）。
            foreach (MonsterCatalog.Variety variety in catalog.All)
            {
                if (!variety.Supported || variety.BossHealthBar) continue;
                if (seen.Add(variety.Id)) list.Add(variety);
                if (list.Count >= 80) break;
            }
        }
        return list;
    });

    static void Shuffle<T>(IList<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = Random.Shared.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    // ---- rewards / completion --------------------------------------------------------------

    /// <summary>用 gm-bridge「物品发送·装备（普通）」的随机功能词缀规则生成 1 件随机装备：随机可掉落装备基底、物品等级 86、
    /// 6 条词缀（稀有，3 前 3 后）、已鉴定，并随机附带传奇/秽生退化/势力/恶名/隐匿/附魔功能词缀（已取消双瓦/腐化）。</summary>
    static Item? RollRewardEquipment(Player player, out ItemCatalog.BaseType? pickedBase, out string note) =>
        RollRewardEquipment(Game.ItemsFor(player), Game.RollsFor(player), Game.UniquesFor(player), out pickedBase, out note);

    /// <summary>随机装备生成的目录直传版本（供离线校验调用）。</summary>
    public static Item? RollRewardEquipment(ItemCatalog items, ItemRolls rolls, UniqueCatalog uniques,
        out ItemCatalog.BaseType? pickedBase, out string note)
    {
        note = "";
        pickedBase = null;
        var bases = new List<ItemCatalog.BaseType>();
        foreach (ItemCatalog.BaseType t in items.All)
        {
            if (!t.Supported || t.DropLevel <= 0 || t.DropLevel > TowerRewardItemLevel) continue;
            // 珠宝只有 4 条词缀上限，不参与“6 词缀装备”随机池。
            if (!ItemDrops.EquipmentClasses.Contains(t.Class) || t.Class == "Jewel") continue;
            bases.Add(t);
        }
        if (bases.Count == 0) { note = "没有可用的装备基底"; return null; }
        var flags = new FunctionAffixFlags(Legendary: true, Mutated: true, LegacyFoulborn: false, LegacyVestigial: false,
            Influence: true, Infamous: true, Veiled: true, Enchant: true, DoubleVaal: false);
        Item? fallback = null;
        ItemCatalog.BaseType? fallbackBase = null;
        string fallbackNote = "";
        int fallbackCount = -1;
        string lastError = "";
        for (int attempt = 0; attempt < 30; attempt++)
        {
            ItemCatalog.BaseType type = bases[Random.Shared.Next(bases.Count)];
            try
            {
                var (sockets, links) = items.DefaultSockets(type, TowerRewardItemLevel);
                Item seed = ItemCatalog.Create(type, sockets, links) with
                {
                    ItemLevel = (byte)Math.Clamp(TowerRewardItemLevel, 1, 100),
                    Quality = 0,
                };
                Item made = AffixedFunctions(items, rolls, uniques, seed, type, TowerRewardAffixCount, flags, Random.Shared, out string? why);
                made = made with { Identified = true, ItemLevel = (byte)Math.Clamp(TowerRewardItemLevel, 1, 100) };
                int explicitCount = made.Mods.Count(m => m.Section == ModSection.Explicit);
                // 退化以隐式词缀占 1 条功能词缀位（与页面规则一致），所以词缀总数 = 显式 + 退化隐式。
                int affixTotal = explicitCount + (made.Vestigial ? 1 : 0);
                // 目标：稀有 + 完整 6 条功能词缀（部分基底缺少附魔/恶名等词缀类别时会少条，重抽其它基底）。
                if (made.Rarity == ItemRarity.Rare && affixTotal >= TowerRewardAffixCount)
                {
                    pickedBase = type;
                    note = "";
                    return made;
                }
                if (affixTotal > fallbackCount)
                {
                    fallback = made;
                    fallbackBase = type;
                    fallbackCount = affixTotal;
                    fallbackNote = why ?? "";
                }
            }
            catch (Exception e) { lastError = "生成异常：" + e.Message; }
        }
        pickedBase = fallbackBase;
        if (fallback is null)
        {
            note = lastError.Length > 0 ? lastError : "没有成功生成随机装备";
            return null;
        }
        note = $"该基底只掷到 {fallbackCount} 条词缀{(fallbackNote.Length > 0 ? "（" + fallbackNote + "）" : "")}";
        return fallback;
    }

    /// <summary>奖励装备的显示名（稀有度 + 基底名 + 词缀数）与说明（功能词缀标签/物品等级/已鉴定）。</summary>
    public static (string Label, string Note) DescribeRewardEquipment(ItemCatalog.BaseType type, Item item)
    {
        string baseName = GmBridgeI18n.Current?.Item(type.Id, type.Name) ?? type.Name;
        int explicitCount = item.Mods.Count(m => m.Section == ModSection.Explicit);
        int affixCount = explicitCount + (item.Vestigial ? 1 : 0);
        int enchantCount = item.Mods.Count(m => m.Section == ModSection.Enchant);
        string rarityName = item.Rarity switch
        {
            ItemRarity.Unique => "传奇",
            ItemRarity.Rare => "稀有",
            ItemRarity.Magic => "魔法",
            _ => "普通",
        };
        string label = $"{rarityName}「{baseName}」（{affixCount} 词缀）";
        var tags = new List<string> { $"物等 {item.ItemLevel}" };
        var forces = new List<string>();
        if (item.Influences.HasFlag(ItemInfluence.Shaper)) forces.Add("塑界");
        if (item.Influences.HasFlag(ItemInfluence.Elder)) forces.Add("裂界");
        if (item.Influences.HasFlag(ItemInfluence.Crusader)) forces.Add("圣战");
        if (item.Influences.HasFlag(ItemInfluence.Redeemer)) forces.Add("救赎");
        if (item.Influences.HasFlag(ItemInfluence.Hunter)) forces.Add("狩猎");
        if (item.Influences.HasFlag(ItemInfluence.Warlord)) forces.Add("总督");
        if (forces.Count > 0) tags.Add("势力:" + string.Join("/", forces));
        if (item.Foulborn) tags.Add("秽生");
        if (item.Vestigial) tags.Add("退化");
        if (enchantCount > 0) tags.Add("附魔");
        tags.Add("已鉴定");
        return (label, string.Join(" · ", tags));
    }

    /// <summary>1–6 层通货奖励选项：从锐变/改造/剥离/点金/重铸/富豪/链接/幻色/神圣 9 种通货中随机抽 1 种，
    /// 给 20 个（每层独立随机；只返回这一个选项，领取后存入「命运之塔大仓库2」）。</summary>
    static List<ChallengeRewardOption> BuildFloorCurrencyOptions(ItemCatalog items, int floor)
    {
        _ = floor;
        var pool = new List<ChallengeRewardOption>(TowerFloorCurrencies.Length);
        foreach ((string key, string label, string baseName) in TowerFloorCurrencies)
        {
            if (items.Find(baseName) is not { Supported: true }) continue;
            pool.Add(new ChallengeRewardOption(key, $"{label} ×{TowerFloorCurrencyAmount}", baseName,
                TowerFloorCurrencyAmount, "随机 1 种通货"));
        }
        if (pool.Count == 0) return [];
        return [pool[Random.Shared.Next(pool.Count)]];
    }

    /// <summary>7–10 层装备奖励选项：7–9 层 2 件随机词缀装备选 1；第 10 层 3 件选 2。</summary>
    List<ChallengeRewardOption> BuildFloorGearRewardOptions(Player player, int floor)
    {
        var opts = new List<ChallengeRewardOption>(3);
        int candidates = floor >= TowerTotalFloors ? TowerFinalRewardCandidates : TowerRewardEquipmentCandidates;
        for (int i = 0; i < candidates; i++)
        {
            Item? gear = RollRewardEquipment(player, out ItemCatalog.BaseType? type, out string why);
            if (gear is null || type is null) continue;
            (string label, string note) = DescribeRewardEquipment(type, gear);
            if (why.Length > 0) note += "（" + why + "）";
            opts.Add(new ChallengeRewardOption($"gear{i + 1}", label, type.Id, 1, note, gear));
        }
        return opts;
    }

    /// <summary>额外装备奖励（1–6 层）：普通稀有随机装备（物等 86、6 条随机词缀、已鉴定），并保证至少 floor 条词缀为 T1/T2 数值。</summary>
    static Item? RollBonusEquipment(Player player, int floor, out ItemCatalog.BaseType? pickedBase, out int topTwoCount, out string note) =>
        RollBonusEquipment(Game.ItemsFor(player), Game.RollsFor(player), floor, out pickedBase, out topTwoCount, out note);

    /// <summary>额外装备奖励的目录直传版本（供离线校验调用）。</summary>
    public static Item? RollBonusEquipment(ItemCatalog items, ItemRolls rolls, int floor,
        out ItemCatalog.BaseType? pickedBase, out int topTwoCount, out string note)
    {
        note = "";
        pickedBase = null;
        topTwoCount = 0;
        int required = Math.Clamp(floor, 1, TowerRewardEquipmentFloor - 1);
        var bases = new List<ItemCatalog.BaseType>();
        foreach (ItemCatalog.BaseType t in items.All)
        {
            if (!t.Supported || t.DropLevel <= 0 || t.DropLevel > TowerRewardItemLevel) continue;
            if (!ItemDrops.EquipmentClasses.Contains(t.Class) || t.Class == "Jewel") continue;
            bases.Add(t);
        }
        if (bases.Count == 0) { note = "没有可用的装备基底"; return null; }
        HashSet<ushort> topTwo = TopTwoTierModHashes(items, TowerRewardItemLevel);
        Item? fallback = null;
        ItemCatalog.BaseType? fallbackBase = null;
        int fallbackTop = -1, fallbackExplicit = -1;
        string lastError = "";
        for (int attempt = 0; attempt < 40; attempt++)
        {
            ItemCatalog.BaseType type = bases[Random.Shared.Next(bases.Count)];
            try
            {
                var (sockets, links) = items.DefaultSockets(type, TowerRewardItemLevel);
                Item seed = ItemCatalog.Create(type, sockets, links) with
                {
                    ItemLevel = (byte)Math.Clamp(TowerRewardItemLevel, 1, 100),
                    Quality = 0,
                };
                Item rolled = rolls.Roll(seed, ItemRarity.Rare, Random.Shared, (TowerRewardAffixCount, 3));
                Item made = EnsureBonusTopTiers(items, rolls, rolled, type, required, topTwo, Random.Shared, out int topCount, out string? why);
                made = made with { Identified = true, ItemLevel = (byte)Math.Clamp(TowerRewardItemLevel, 1, 100) };
                int explicitCount = made.Mods.Count(m => m.Section == ModSection.Explicit);
                if (made.Rarity == ItemRarity.Rare && explicitCount >= TowerRewardAffixCount && topCount >= required)
                {
                    pickedBase = type;
                    topTwoCount = topCount;
                    note = "";
                    return made;
                }
                if (topCount > fallbackTop || (topCount == fallbackTop && explicitCount > fallbackExplicit))
                {
                    fallback = made;
                    fallbackBase = type;
                    fallbackTop = topCount;
                    fallbackExplicit = explicitCount;
                }
                if (why is not null) lastError = why;
            }
            catch (Exception e) { lastError = "生成异常：" + e.Message; }
        }
        pickedBase = fallbackBase;
        topTwoCount = Math.Max(0, fallbackTop);
        if (fallback is null)
        {
            note = lastError.Length > 0 ? lastError : "没有成功生成随机装备";
            return null;
        }
        note = $"只掷到 {topTwoCount} 条 T1/T2 词缀";
        return fallback;
    }

    /// <summary>物品等级 86 时各普通词缀组（GenerationType + ModType + Families）的最高两档（T1/T2）Mod 哈希集合。</summary>
    static HashSet<ushort> TopTwoTierModHashes(ItemCatalog items, int maxLevel)
    {
        var groups = new Dictionary<string, List<ModCatalog.Mod>>(StringComparer.Ordinal);
        foreach (ModCatalog.Mod m in items.Mods.All)
        {
            if (m.Domain != 1 || m.GenerationType is not (1 or 2) || m.EssenceOnly) continue;
            if (m.Level > maxLevel) continue;
            string key = $"{m.GenerationType}|{m.ModType}|{string.Join(',', m.Families)}";
            if (!groups.TryGetValue(key, out List<ModCatalog.Mod>? list)) groups[key] = list = [];
            list.Add(m);
        }
        var topTwo = new HashSet<ushort>();
        foreach (List<ModCatalog.Mod> list in groups.Values)
        {
            HashSet<int> levels = [.. list.Select(m => m.Level).Distinct().OrderDescending().Take(2)];
            foreach (ModCatalog.Mod m in list)
                if (levels.Contains(m.Level)) topTwo.Add(m.Hash);
        }
        return topTwo;
    }

    /// <summary>把随机稀有装备中不够 T1/T2 的普通词缀替换为同侧（前/后缀）可用的 T1/T2 词缀，直到至少 required 条。</summary>
    static Item EnsureBonusTopTiers(ItemCatalog items, ItemRolls rolls, Item item, ItemCatalog.BaseType type, int required,
        HashSet<ushort> topTwo, Random rng, out int topCount, out string? note)
    {
        note = null;
        List<ItemMod> mods = [.. item.Mods];
        int CountTop()
        {
            int c = 0;
            foreach (ItemMod m in mods)
                if (m.Section == ModSection.Explicit && topTwo.Contains(m.Hash)) c++;
            return c;
        }
        topCount = CountTop();
        if (topCount >= required) return item;
        var blocked = new HashSet<int>();
        for (int guard = 0; guard < TowerRewardAffixCount * 4 && topCount < required; guard++)
        {
            var replaceable = new List<int>();
            for (int i = 0; i < mods.Count; i++)
                if (!blocked.Contains(i) && mods[i].Section == ModSection.Explicit && !topTwo.Contains(mods[i].Hash)
                    && items.Mods.ByHash(mods[i].Hash) is { GenerationType: 1 or 2 })
                    replaceable.Add(i);
            if (replaceable.Count == 0) break;
            int idx = replaceable[rng.Next(replaceable.Count)];
            ModCatalog.Mod? old = items.Mods.ByHash(mods[idx].Hash);
            if (old is null) { blocked.Add(idx); continue; }
            var fams = new HashSet<int>();
            var used = new HashSet<ushort>();
            for (int j = 0; j < mods.Count; j++)
            {
                if (j == idx || mods[j].Section != ModSection.Explicit) continue;
                used.Add(mods[j].Hash);
                if (items.Mods.ByHash(mods[j].Hash) is { } other)
                    foreach (int f in other.Families) fams.Add(f);
            }
            var pool = new List<(ModCatalog.Mod Mod, int Weight)>();
            foreach (var (mod, weight) in rolls.Pool(type, item with { Mods = mods }))
            {
                if (mod.Hash == old.Hash || used.Contains(mod.Hash)) continue;
                if (mod.Domain != 1 || mod.GenerationType != old.GenerationType || !topTwo.Contains(mod.Hash)) continue;
                if (mod.Level > TowerRewardItemLevel) continue;
                bool clash = false;
                foreach (int f in mod.Families)
                    if (fams.Contains(f)) { clash = true; break; }
                if (clash) continue;
                pool.Add((mod, Math.Max(1, weight)));
            }
            if (pool.Count == 0) { blocked.Add(idx); continue; }
            long total = 0;
            foreach (var p in pool) total += p.Weight;
            long pick = rng.NextInt64(total);
            ModCatalog.Mod chosen = pool[^1].Mod;
            foreach (var p in pool)
            {
                if (pick < p.Weight) { chosen = p.Mod; break; }
                pick -= p.Weight;
            }
            mods[idx] = chosen.Roll(ModSection.Explicit, rng);
            topCount = CountTop();
        }
        return item with { Mods = mods };
    }

    /// <summary>额外装备奖励的显示名与说明（稀有 / 词缀数 / T1/T2 词缀条数 / 物等 86 / 已鉴定）。</summary>
    public static (string Label, string Note) DescribeBonusEquipment(ItemCatalog.BaseType type, Item item, int requiredFloor, int topCount)
    {
        string baseName = GmBridgeI18n.Current?.Item(type.Id, type.Name) ?? type.Name;
        int explicitCount = item.Mods.Count(m => m.Section == ModSection.Explicit);
        string label = $"稀有「{baseName}」（{explicitCount} 词缀 · T1/T2×{topCount}）";
        string note = $"物等 {item.ItemLevel} · 已鉴定 · 至少 {requiredFloor} 条 T1/T2 词缀（实际 {topCount} 条）";
        return (label, note);
    }

    /// <summary>通关某层后生成该层的奖励物品：
    /// 1–6 层生成两份（各领 1）：通货奖励（9 种通货随机 1 种 ×20）+ 额外装备奖励（1 件随机稀有装备，物等 86、6 词缀、保证至少 floor 条 T1/T2 词缀）；
    /// 7–9 层生成 2 件随机词缀装备（选 1 件）；第 10 层生成 3 件（选 2 件）。</summary>
    async Task RegisterFloorRewardAsync(ChallengeRun run, int floor, Player player)
    {
        string key = run.Key;
        if (key.Length == 0) return;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var fresh = new List<ChallengeRewardItem>(2);
        if (floor < TowerRewardEquipmentFloor)
        {
            List<ChallengeRewardOption> currency = BuildFloorCurrencyOptions(Game.ItemsFor(player), floor);
            if (currency.Count > 0)
                fresh.Add(new ChallengeRewardItem(floor, currency, now, 1, "currency", "通货奖励"));
            Item? bonus = RollBonusEquipment(player, floor, out ItemCatalog.BaseType? bonusBase, out int bonusTop, out string bonusWhy);
            if (bonus is not null && bonusBase is not null)
            {
                (string label, string note) = DescribeBonusEquipment(bonusBase, bonus, floor, bonusTop);
                if (bonusWhy.Length > 0) note += "（" + bonusWhy + "）";
                fresh.Add(new ChallengeRewardItem(floor,
                    [new ChallengeRewardOption("bonus", label, bonusBase.Id, 1, note, bonus)], now, 1, "equipment", "额外装备奖励"));
            }
        }
        else
        {
            List<ChallengeRewardOption> options = BuildFloorGearRewardOptions(player, floor);
            if (options.Count > 0)
                fresh.Add(new ChallengeRewardItem(floor, options, now,
                    floor >= TowerTotalFloors ? TowerFinalRewardMaxClaims : 1, "equipment", "奖励物品"));
        }
        if (fresh.Count == 0)
        {
            string fail = floor < TowerRewardEquipmentFloor
                ? $"第 {floor} 层奖励生成失败（通货与随机装备都没能生成，请检查物品数据）"
                : $"第 {floor} 层奖励物品生成失败（没有可用的随机装备基底，请检查物品数据）";
            lock (run.Sync) run.LastError = fail;
            await TellPlayer(player, fail);
            return;
        }
        List<ChallengeRewardItem> list = _challengeRewards.GetOrAdd(key, _ => []);
        lock (list)
        {
            // 同一层重复通关（极少见）只保留最近一批未领取的奖励物品。
            list.RemoveAll(r => r.Floor == floor && Volatile.Read(ref r.Claimed) == 0);
            list.AddRange(fresh);
        }
        string text = $"第 {floor} 层奖励物品已生成（可在面板/网页手动领取）。";
        lock (run.Sync) run.LastNote = text;
        await TellPlayer(player, text);
    }

    /// <summary>领取某层奖励物品中的一个自选选项：全部通关奖励（1–6 层通货与额外装备奖励、7 层起装备奖励）统一存入「命运之塔大仓库2」；
    /// 仓库不可用时退回背包。1–6 层通货与额外装备各可领 1；7–9 层装备 2 选 1；第 10 层装备 3 选 2。</summary>
    async Task<byte[]> ClaimChallengeRewardAsync(Player player, int floor, string choice)
    {
        string key = RunKey(player);
        if (key.Length == 0) return Error("无法识别角色名");
        if (floor <= 0) return Error("缺少要领取的层数（floor）");
        ChallengeRewardItem? reward = null;
        ChallengeRewardOption? option = null;
        if (_challengeRewards.TryGetValue(key, out List<ChallengeRewardItem>? list))
            lock (list)
            {
                foreach (ChallengeRewardItem candidate in list)
                {
                    if (candidate.Floor != floor || Volatile.Read(ref candidate.Claimed) != 0
                        || Volatile.Read(ref candidate.ClaimedCount) >= candidate.MaxClaims) continue;
                    ChallengeRewardOption? found = choice.Length == 0
                        ? candidate.Options.FirstOrDefault(o => Volatile.Read(ref o.Claimed) == 0)
                        : candidate.Options.FirstOrDefault(o => Volatile.Read(ref o.Claimed) == 0
                            && o.Key.Equals(choice, StringComparison.OrdinalIgnoreCase));
                    if (found is null) continue;
                    reward = candidate;
                    option = found;
                    break;
                }
            }
        if (reward is null) return Error($"第 {floor} 层没有可领取的奖励物品（可能已领取完或尚未通关该层）");
        if (option is null) return Error($"第 {floor} 层奖励物品没有可领取的选项「{choice}」");
        if (Interlocked.Exchange(ref option.Claimed, 1) != 0) return Error($"第 {floor} 层奖励选项已领取");

        // 挑战奖励统一存入「命运之塔大仓库2」（1–6 层通货与额外装备奖励、7 层起装备奖励都进大仓库2）。
        string stashPrefix = ChallengeStash2TabPrefix;
        bool stored = false;
        string stashNote = "";
        Item? rewardItem = option.Generated;
        try
        {
            await player.Frames.Run(async () =>
            {
                Item? made = rewardItem ?? CreateRewardItem(player, option);
                if (made is null) { stashNote = $"未能创建奖励物品 {option.BaseQuery}"; return; }
                if (!made.Identified) made = made with { Identified = true };
                rewardItem = made;
                int tab = EnsureChallengeStashTab(player, stashPrefix);
                if (tab < 0) { stashNote = "无法创建大仓库页"; return; }
                AccountStash stash = Game.PersonalStashOf(player);
                AccountStash.Stacking? put = stash.AddStacked(tab, made, Game.ShapeOf, out string why);
                if (put is not { Left: 0 })
                {
                    stashNote = put is null ? $"入库失败：{why}" : $"大仓库空间不足（剩余 {put.Left}）";
                    return;
                }
                stored = true;
                bool intoSecond = stashPrefix.Equals(ChallengeStash2TabPrefix, StringComparison.Ordinal);
                if (intoSecond)
                {
                    Interlocked.Add(ref _challengeStash2Items, made.StackSize);
                    Interlocked.Add(ref _challengeStash2Stacks, Math.Max(1, put.Added.Count + put.Changed.Count));
                }
                else
                {
                    Interlocked.Add(ref _challengeStashItems, made.StackSize);
                    Interlocked.Add(ref _challengeStashStacks, Math.Max(1, put.Added.Count + put.Changed.Count));
                }
                if (FindRun(player) is { } active) lock (active.Sync) active.StashStored += made.StackSize;
                if (put.Added.Count + put.Changed.Count > 0)
                {
                    uint[] gone = [.. put.Changed.Select(i => i.Id)];
                    List<InventoryItem> now = [.. put.Changed, .. put.Added];
                    try { await Game.SendTabChange(player, stash, tab, gone, now, $"0x00bf 命运之塔奖励入仓 {option.Label}"); }
                    catch (Exception) { }
                }
            });
        }
        catch (Exception e)
        {
            stashNote = "入仓异常：" + e.Message;
        }
        if (stored)
        {
            CompleteRewardClaim(reward);
            string message = $"已领取第 {floor} 层奖励：{option.Label}，已存入「{stashPrefix}」。";
            await TellPlayer(player, message);
            return RewardClaimResult(key, floor, option, message);
        }
        // 大仓库不可用/已满：退回直接把奖励发进背包（装备直接放入主背包，通货走 ItemGive）。
        bool given = rewardItem is not null
            ? await GiveRewardItemToInventoryAsync(player, rewardItem)
            : await GiveRewardOptionToInventoryAsync(player, option);
        if (given)
        {
            CompleteRewardClaim(reward);
            string message = $"已领取第 {floor} 层奖励：{option.Label}（大仓库不可用：{stashNote}；已发放到背包）。";
            await TellPlayer(player, message);
            return RewardClaimResult(key, floor, option, message);
        }
        Interlocked.Exchange(ref option.Claimed, 0);
        return Error($"领取第 {floor} 层奖励失败：{option.Label} 无法发放（背包与大仓库都不可用：{stashNote}）");
    }

    /// <summary>记录一次奖励选项已领取；达到该奖励物品可领上限（1 或 2 件）即标记整件领完。</summary>
    static void CompleteRewardClaim(ChallengeRewardItem reward)
    {
        int claimed = Interlocked.Increment(ref reward.ClaimedCount);
        if (claimed >= reward.MaxClaims) Interlocked.Exchange(ref reward.Claimed, 1);
    }

    byte[] RewardClaimResult(string key, int floor, ChallengeRewardOption option, string message)
    {
        List<object> rewards = RewardItemsJson(key);
        return Serialize(new
        {
            ok = true, floor, choice = option.Key, label = option.Label, count = option.Count, note = option.Note,
            message, rewardCount = rewards.Count, rewards,
            stashItems = Interlocked.Read(ref _challengeStashItems),
            stashStacks = Interlocked.Read(ref _challengeStashStacks),
            stashTabs = Interlocked.Read(ref _challengeStashTabsCreated),
            stash2Items = Interlocked.Read(ref _challengeStash2Items),
            stash2Stacks = Interlocked.Read(ref _challengeStash2Stacks),
            stash2Tabs = Interlocked.Read(ref _challengeStash2TabsCreated),
        });
    }

    /// <summary>大仓库不可用时的通货退回路径：走 gm-bridge ItemGive 把通货发进背包。</summary>
    async Task<bool> GiveRewardOptionToInventoryAsync(Player player, ChallengeRewardOption option)
    {
        try
        {
            byte[] given = await ItemGive(player, "", option.BaseQuery, option.Count, true, 100, 0, 0, 0, false, false);
            return JsonOk(given);
        }
        catch (Exception) { return false; }
    }

    /// <summary>把已生成但大仓库放不下的奖励装备直接放进主背包并同步客户端。</summary>
    async Task<bool> GiveRewardItemToInventoryAsync(Player player, Item item)
    {
        bool ok = false;
        try
        {
            await player.Frames.Run(async () =>
            {
                ItemCatalog items = Game.ItemsFor(player);
                if (items.ByHash(item.TypeHash) is not { } type) return;
                PlayerInventories inventories = Game.ItemsOf(player);
                if (inventories.FreeCell(PlayerInventories.MainInventory, type.Width, type.Height, Game.ShapeOf) is not { } cell) return;
                InventoryItem put = inventories.Put(PlayerInventories.MainInventory,
                    new InventoryItem(inventories.NewItemId(), cell.X, cell.Y, item));
                await Program.PlayerOf(player).Send(InstanceItems.InventoryChange(PlayerInventories.InventoryId(PlayerInventories.MainInventory),
                    inventories.NextRevision(PlayerInventories.MainInventory), [], [put]), "0x00bf inventory 1: 命运之塔奖励入背包");
                ok = true;
            });
        }
        catch (Exception e) { mod?.Log("命运之塔奖励放入背包异常: " + e.Message); }
        return ok;
    }

    /// <summary>按奖励选项创建物品（旧式通货/传奇选项的兼容路径；装备奖励已提前生成并放在 option.Generated）。</summary>
    static Item? CreateRewardItem(Player player, ChallengeRewardOption option)
    {
        if (option.Generated is { } generated) return generated;
        UniqueCatalog uniques = Game.UniquesFor(player);
        if (uniques.Find(option.BaseQuery) is { } unique && uniques.Create(unique, Random.Shared) is { } madeUnique)
            return madeUnique;
        ItemCatalog items = Game.ItemsFor(player);
        if (items.Find(option.BaseQuery) is not { Supported: true } type) return null;
        Item made = ItemCatalog.Create(type);
        if (option.Count > 1) made = made with { StackSize = (ushort)Math.Clamp(option.Count, 1, ushort.MaxValue) };
        return made;
    }

    // ---- challenge stash (大仓库) -----------------------------------------------------------

    /// <summary>挑战大仓库的创建锁（同账号多角色同时掉落入仓时避免重复建页）。</summary>
    readonly object _challengeStashLock = new();

    /// <summary>仓库页名是否属于指定前缀（AddTabs 生成的名字是「前缀 1」「前缀 2」…；大仓库1 与大仓库2 前缀不同，按空格区分避免互相误匹配）。</summary>
    static bool StashTabMatches(string name, string prefix) =>
        name.Equals(prefix, StringComparison.Ordinal) || name.StartsWith(prefix + " ", StringComparison.Ordinal);

    /// <summary>找到玩家个人仓库里的指定挑战大仓库页（24×24 QuadStash；不存在时返回 -1，不创建）。</summary>
    static int FindChallengeStashTab(AccountStash stash, string prefix = ChallengeStashTabPrefix)
    {
        for (int t = 0; t < stash.Count; t++)
            if (stash.IsShownTab(t) && stash.TypeOf(t) == "QuadStash"
                && StashTabMatches(stash.NameOf(t), prefix))
                return t;
        return -1;
    }

    /// <summary>找到或创建玩家的指定挑战大仓库页（个人仓库里的 24×24 QuadStash，第一次需要重进区域/重登后在仓库看到新页）。</summary>
    int EnsureChallengeStashTab(Player player, string prefix = ChallengeStashTabPrefix)
    {
        lock (_challengeStashLock)
        {
            AccountStash stash = Game.PersonalStashOf(player);
            int found = FindChallengeStashTab(stash, prefix);
            if (found >= 0) return found;
            bool second = prefix.Equals(ChallengeStash2TabPrefix, StringComparison.Ordinal);
            IReadOnlyList<int> added = second
                ? stash.AddTabs(ChallengeStashTabType, 1, prefix, 0x2b, 0xb6, 0x7a)
                : stash.AddTabs(ChallengeStashTabType, 1, prefix, 0x8a, 0x2b, 0xe2);
            if (added.Count == 0) return -1;
            if (second) Interlocked.Increment(ref _challengeStash2TabsCreated);
            else Interlocked.Increment(ref _challengeStashTabsCreated);
            mod?.Log($"命运之塔：已为 {player.Character?.Name} 创建大仓库页 {prefix} 1（tab {added[0]}，重进区域/重登后可见）");
            return added[0];
        }
    }

    /// <summary>清空「命运之塔大仓库」与「命运之塔大仓库2」页内所有物品（下次开始挑战/全新挑战/一键清空时调用；保留仓库页本身）。返回清掉的物品件数。</summary>
    async Task<int> ClearChallengeStashAsync(Player player)
    {
        if (player.Closed) return 0;
        int cleared = 0;
        try
        {
            await player.Frames.Run(async () =>
            {
                AccountStash stash = Game.PersonalStashOf(player);
                foreach (string prefix in new[] { ChallengeStashTabPrefix, ChallengeStash2TabPrefix })
                {
                    int tab = FindChallengeStashTab(stash, prefix);
                    if (tab < 0) continue;
                    var (_, items) = stash.Inventory(tab);
                    if (items.Count == 0) continue;
                    var gone = new List<uint>(items.Count);
                    foreach (InventoryItem it in items)
                    {
                        if (stash.Take(tab, it.Id) is null) continue;
                        gone.Add(it.Id);
                        cleared++;
                    }
                    if (gone.Count == 0) continue;
                    Interlocked.Add(ref _challengeStashCleared, gone.Count);
                    try { await Game.SendTabChange(player, stash, tab, gone, [], $"0x00bf {prefix}清空 {gone.Count} 个物品"); }
                    catch (Exception e) { mod?.Log($"命运之塔{prefix}清空同步失败: {e.Message}"); }
                    mod?.Log($"命运之塔：已清空 {player.Character?.Name} 的大仓库页 {stash.NameOf(tab)}（{gone.Count} 个物品）");
                }
            });
        }
        catch (Exception e) { mod?.Log("命运之塔大仓库清空异常: " + e.Message); }
        return cleared;
    }

    /// <summary>面板/网页「一键清空大仓库」：清空「命运之塔大仓库」与「命运之塔大仓库2」内所有物品，并重置本局收纳统计。</summary>
    async Task<byte[]> ClearChallengeStashActionAsync(Player player)
    {
        if (player.Closed || player.LeavingArea) return Error("角色当前不可用（离线或正在切换区域）");
        int cleared = await ClearChallengeStashAsync(player);
        Interlocked.Exchange(ref _challengeStashItems, 0);
        Interlocked.Exchange(ref _challengeStashStacks, 0);
        Interlocked.Exchange(ref _challengeStash2Items, 0);
        Interlocked.Exchange(ref _challengeStash2Stacks, 0);
        string key = RunKey(player);
        string message = cleared > 0
            ? $"已一键清空命运之塔大仓库（{ChallengeStashTabPrefix} + {ChallengeStash2TabPrefix}）内 {cleared} 件物品。"
            : "命运之塔大仓库（大仓库1 + 大仓库2）本来就是空的。";
        await TellPlayer(player, message);
        List<object> rewards = RewardItemsJson(key);
        return Serialize(new
        {
            ok = true, cleared, message, rewards, rewardCount = rewards.Count,
            stashItems = Interlocked.Read(ref _challengeStashItems),
            stashStacks = Interlocked.Read(ref _challengeStashStacks),
            stashTabs = Interlocked.Read(ref _challengeStashTabsCreated),
            stashTabName = ChallengeStashTabPrefix,
            stash2Items = Interlocked.Read(ref _challengeStash2Items),
            stash2Stacks = Interlocked.Read(ref _challengeStash2Stacks),
            stash2Tabs = Interlocked.Read(ref _challengeStash2TabsCreated),
            stash2TabName = ChallengeStash2TabPrefix, necroDetected = NecropolisLoaded(), necropolisModId = NecropolisModId, coffinsToLocker = Interlocked.Read(ref _challengeCoffinsStored),
            stashCleared = Interlocked.Read(ref _challengeStashCleared),
        });
    }

    /// <summary>面板/网页「删除命运仓库页」：删除「命运之塔大仓库」与「命运之塔大仓库2」两个仓库页（连同页内物品），
    /// 下次开始挑战（或领取奖励）时由 EnsureChallengeStashTab 自动重新创建。挑战进行中不允许删除。</summary>
    async Task<byte[]> DeleteChallengeStashActionAsync(Player player)
    {
        if (player.Closed || player.LeavingArea) return Error("角色当前不可用（离线或正在切换区域）");
        if (FindRun(player) is not null) return Error("命运之塔挑战进行中，无法删除命运仓库页；请先结束或中止挑战");
        int removedTabs = 0, removedItems = 0;
        var removedNames = new List<string>();
        string error = "";
        try
        {
            await player.Frames.Run(async () =>
            {
                AccountStash stash = Game.PersonalStashOf(player);
                foreach (string prefix in new[] { ChallengeStashTabPrefix, ChallengeStash2TabPrefix })
                {
                    int tab = FindChallengeStashTab(stash, prefix);
                    if (tab < 0) continue;
                    string name = stash.NameOf(tab);
                    int? removed = stash.RemoveTab(tab);
                    if (removed is null) continue;
                    removedTabs++;
                    removedItems += removed.Value;
                    removedNames.Add(name);
                }
                if (removedTabs > 0)
                {
                    try { await Game.SendTabListAgain(player, InstanceStash.Personal); }
                    catch (Exception e) { mod?.Log("命运仓库页删除后同步仓库列表失败: " + e.Message); }
                }
            });
        }
        catch (Exception e)
        {
            error = e.Message;
            mod?.Log("命运仓库页删除异常: " + e.Message);
        }
        if (error.Length > 0) return Error("删除命运仓库页失败：" + error);
        Interlocked.Exchange(ref _challengeStashItems, 0);
        Interlocked.Exchange(ref _challengeStashStacks, 0);
        Interlocked.Exchange(ref _challengeStash2Items, 0);
        Interlocked.Exchange(ref _challengeStash2Stacks, 0);
        string message = removedTabs > 0
            ? $"已删除命运仓库页：{string.Join("、", removedNames)}（共 {removedItems} 件物品），下次开始挑战/领取奖励时会自动重新生成。"
            : "没有找到「命运之塔大仓库」或「命运之塔大仓库2」页（可能已经删除）。";
        await TellPlayer(player, message);
        string key = RunKey(player);
        List<object> rewards = RewardItemsJson(key);
        return Serialize(new
        {
            ok = true, removedTabs, removedItems, removedNames, message, rewards, rewardCount = rewards.Count,
            stashItems = Interlocked.Read(ref _challengeStashItems),
            stashStacks = Interlocked.Read(ref _challengeStashStacks),
            stashTabs = Interlocked.Read(ref _challengeStashTabsCreated),
            stashTabName = ChallengeStashTabPrefix,
            stash2Items = Interlocked.Read(ref _challengeStash2Items),
            stash2Stacks = Interlocked.Read(ref _challengeStash2Stacks),
            stash2Tabs = Interlocked.Read(ref _challengeStash2TabsCreated),
            stash2TabName = ChallengeStash2TabPrefix,
            stashCleared = Interlocked.Read(ref _challengeStashCleared),
            necroDetected = NecropolisLoaded(), necropolisModId = NecropolisModId, coffinsToLocker = Interlocked.Read(ref _challengeCoffinsStored),
        });
    }

    // ---- 「尸体玩法」模组（necropolis）兼容 ------------------------------------------------

    /// <summary>「尸体玩法」模组（necropolis）是否已加载。</summary>
    static bool NecropolisLoaded()
    {
        try { return Program.ServerMods.IsLoaded(NecropolisModId); }
        catch (Exception) { return false; }
    }

    /// <summary>该掉落是否为 necropolis 的 Filled Coffin 灵柩（基底 Metadata/Items/Currency/CurrencyItemisedNecropolisCorpse）。</summary>
    static bool IsNecropolisCoffinDrop(ItemDrops.Drop drop) =>
        drop.Item.TypeHash == NecropolisCoffinTypeHash
        || string.Equals(drop.Type.Id, NecropolisCoffinBaseId, StringComparison.Ordinal);

    /// <summary>把一只灵柩直接写入 necropolis 模组自己的 Coffin Locker（按账号+联盟的 SQLite）。
    /// 模组未公开存放接口，这里通过反射拿到其 NecropolisMorgueService 实例：TryResolveOwner + NecropolisCoffin.TryRead + AddCoffinsToLockerBatch。
    /// 返回 false 时调用方回退到原掉落流程。</summary>
    bool TryDepositCoffinToNecropolis(Player player, Item coffin)
    {
        try
        {
            object? service = NecropolisMorgueService(out string? why);
            if (service is null)
            {
                if (why is { Length: > 0 }) mod?.Log("尸体玩法灵柩入库：未找到 NecropolisMorgueService（" + why + "）");
                return false;
            }
            Type serviceType = service.GetType();
            MethodInfo? tryResolve = serviceType.GetMethod("TryResolveOwner", BindingFlags.Public | BindingFlags.Instance);
            if (tryResolve is null) return false;
            object?[] resolveArgs = [player, null];
            if (tryResolve.Invoke(service, resolveArgs) is not true || resolveArgs[1] is null) return false;
            object owner = resolveArgs[1]!;
            Type? coffinApi = serviceType.Assembly.GetType("Necropolis.NecropolisCoffin");
            MethodInfo? tryRead = coffinApi?.GetMethod("TryRead", BindingFlags.Public | BindingFlags.Static);
            if (tryRead is null) return false;
            object?[] readArgs = [coffin, null];
            if (tryRead.Invoke(null, readArgs) is not true || readArgs[1] is null) return false;
            object data = readArgs[1]!;
            Type tupleType = typeof(ValueTuple<,>).MakeGenericType(typeof(Item), data.GetType());
            Type listType = typeof(List<>).MakeGenericType(tupleType);
            var batch = (IList)Activator.CreateInstance(listType)!;
            batch.Add(Activator.CreateInstance(tupleType, coffin, data));
            MethodInfo? add = serviceType.GetMethod("AddCoffinsToLockerBatch", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (add is null) return false;
            add.Invoke(service, [owner, batch]);
            return true;
        }
        catch (Exception e)
        {
            mod?.Log("尸体玩法灵柩入库失败: " + (e.InnerException?.Message ?? e.Message));
            return false;
        }
    }

    /// <summary>从网关已加载的模组里反射找到 necropolis 的 NecropolisMorgueService 实例。</summary>
    object? NecropolisMorgueService(out string? why)
    {
        why = null;
        try
        {
            ModHost host = Program.ServerMods;
            FieldInfo? loadedField = typeof(ModHost).GetField("_loaded", BindingFlags.NonPublic | BindingFlags.Instance);
            if (loadedField?.GetValue(host) is not IDictionary loaded)
            {
                why = "ModHost._loaded 字段不可用";
                return null;
            }
            if (!loaded.Contains(NecropolisModId) || loaded[NecropolisModId] is not { } entry)
            {
                why = "模组未加载";
                return null;
            }
            if (entry.GetType().GetProperty("Entries")?.GetValue(entry) is not IEnumerable entries)
            {
                why = "LoadedMod.Entries 不可用";
                return null;
            }
            foreach (object candidate in entries)
            {
                FieldInfo? field = candidate.GetType().GetField("_morgueService", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Public);
                if (field?.GetValue(candidate) is { } service) return service;
            }
            why = "模组入口里没有 _morgueService";
            return null;
        }
        catch (Exception e)
        {
            why = e.Message;
            return null;
        }
    }

    /// <summary>挑战场地内不再掉落普通/魔法物品（通货除外，含各类通货、碎片、精华、虫等 StackableCurrency / Currency 类）。</summary>
    static bool IsChallengeCurrencyDrop(ItemDrops.Drop drop) =>
        drop.Type.Class.Contains("Currency", StringComparison.OrdinalIgnoreCase)
        || drop.Type.Id.StartsWith("Metadata/Items/Currency/", StringComparison.Ordinal);

    /// <summary>挑战场地内掉落的过滤与自动鉴定（在堆叠/落地前）：普通/魔法物品（通货除外）直接移除；稀有/传奇物品自动鉴定；
    /// 稀有装备每层最多保留 <see cref="TowerRareDropCapPerFloor"/> 件，超出部分的稀有装备直接移除（传奇装备不受限）。</summary>
    static void FilterChallengeDrops(List<ItemDrops.Drop> drops, ChallengeRun? run)
    {
        for (int i = drops.Count - 1; i >= 0; i--)
        {
            ItemDrops.Drop drop = drops[i];
            Item item = drop.Item;
            if (IsChallengeCurrencyDrop(drop)) continue;
            if (item.Rarity is ItemRarity.Normal or ItemRarity.Magic)
            {
                drops.RemoveAt(i);
                continue;
            }
            if (item.Rarity == ItemRarity.Rare && run is not null)
            {
                bool keep;
                lock (run.Sync)
                {
                    keep = run.RareDropsKept < TowerRareDropCapPerFloor;
                    if (keep) run.RareDropsKept++;
                }
                if (!keep)
                {
                    drops.RemoveAt(i);
                    continue;
                }
            }
            if (!item.Identified && item.Rarity is ItemRarity.Rare or ItemRarity.Unique)
                drops[i] = drop with { Item = item with { Identified = true } };
        }
    }

    /// <summary>在挑战场地（苦难之塔）内的击杀掉落：先过滤普通/魔法物品并自动鉴定，再收进大仓库（通货统一进「命运之塔大仓库2」，稀有/传奇装备进「命运之塔大仓库」；金币直接进账号金币）。</summary>
    void OnChallengeDrops(DropRoll drops)
    {
        try
        {
            Player player = drops.Player;
            if (player is null || player.Closed || !IsChallengeArena(player)) return;
            ChallengeRun? run = FindRun(player);
            drops.AddTransform(list => FilterChallengeDrops(list, run));
            drops.AddPlacing(placed => BankChallengeDrops(player, placed));
        }
        catch (Exception e) { mod?.Log("命运之塔掉落入仓订阅异常: " + e.Message); }
    }

    /// <summary>把一次击杀的掉落列表收进大仓库：通货统一存入「命运之塔大仓库2」，其余稀有/传奇装备存入「命运之塔大仓库」；能放下的从列表移除，放不下的原样留在列表里落地。</summary>
    void BankChallengeDrops(Player player, List<ItemDrops.Drop> drops)
    {
        if (drops.Count == 0) return;
        try
        {
            AccountStash stash = Game.PersonalStashOf(player);
            var remaining = new List<ItemDrops.Drop>(drops.Count);
            int storedItems1 = 0, storedStacks1 = 0, storedItems2 = 0, storedStacks2 = 0;
            int tab1 = -1, tab2 = -1;
            long gold = 0;
            foreach (ItemDrops.Drop original in drops)
            {
                ItemDrops.Drop drop = original;
                Item item = drop.Item;
                if (item.StackSize == 0) continue;
                if (drop.Type.Class == ItemDrops.GoldClass || drop.Type.Id == ItemDrops.GoldId)
                {
                    gold += item.StackSize;
                    continue;
                }
                // 检测到「尸体玩法」模组（necropolis）时：灵柩直接写入该模组自己的 Coffin Locker（不再进大仓库2）；
                // 未安装或存放失败则按原规则继续（通货路径进入大仓库2）。
                if (IsNecropolisCoffinDrop(drop) && NecropolisLoaded() && TryDepositCoffinToNecropolis(player, item))
                {
                    Interlocked.Increment(ref _challengeCoffinsStored);
                    continue;
                }
                bool currency = IsChallengeCurrencyDrop(drop);
                int tab;
                if (currency)
                {
                    if (tab2 < 0) tab2 = EnsureChallengeStashTab(player, ChallengeStash2TabPrefix);
                    tab = tab2;
                }
                else
                {
                    if (tab1 < 0) tab1 = EnsureChallengeStashTab(player, ChallengeStashTabPrefix);
                    tab = tab1;
                }
                if (tab < 0) { remaining.Add(drop); continue; }
                if (!item.Identified && item.Rarity is ItemRarity.Rare or ItemRarity.Unique)
                {
                    item = item with { Identified = true };
                    drop = drop with { Item = item };
                }
                AccountStash.Stacking? put;
                try { put = stash.AddStacked(tab, item, Game.ShapeOf, out _); }
                catch (Exception e)
                {
                    mod?.Log($"命运之塔掉落入仓失败（{drop.Type.Id}）：{e.Message}");
                    remaining.Add(drop);
                    continue;
                }
                if (put is null) { remaining.Add(drop); continue; }
                int left = Math.Clamp(put.Left, 0, item.StackSize);
                int stored = item.StackSize - left;
                if (stored > 0)
                {
                    if (currency)
                    {
                        storedItems2 += stored;
                        storedStacks2 += Math.Max(1, put.Added.Count + put.Changed.Count);
                    }
                    else
                    {
                        storedItems1 += stored;
                        storedStacks1 += Math.Max(1, put.Added.Count + put.Changed.Count);
                    }
                }
                if (left > 0)
                    remaining.Add(stored == 0 ? drop : drop with { Item = item with { StackSize = (ushort)Math.Min(left, ushort.MaxValue) } });
            }
            if (gold > 0)
            {
                try { stash.AddGold(gold); }
                catch (Exception e) { mod?.Log("命运之塔金币入仓失败: " + e.Message); }
            }
            drops.Clear();
            drops.AddRange(remaining);
            if (storedItems1 > 0)
            {
                Interlocked.Add(ref _challengeStashItems, storedItems1);
                Interlocked.Add(ref _challengeStashStacks, storedStacks1);
                if (FindRun(player) is { } run) lock (run.Sync) run.StashStored += storedItems1;
            }
            if (storedItems2 > 0)
            {
                Interlocked.Add(ref _challengeStash2Items, storedItems2);
                Interlocked.Add(ref _challengeStash2Stacks, storedStacks2);
                if (FindRun(player) is { } run) lock (run.Sync) run.StashStored += storedItems2;
            }
        }
        catch (Exception e) { mod?.Log("命运之塔掉落入仓异常: " + e.Message); }
    }

    static bool JsonOk(byte[] json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("ok", out JsonElement ok) && ok.ValueKind == JsonValueKind.True;
        }
        catch (JsonException) { return false; }
    }

    async Task FinishRunAsync(ChallengeRun run, string reason, bool warpHome)
    {
        string key;
        bool first;
        lock (run.Sync)
        {
            first = run.State != "done";
            run.State = "done";
            run.Choice = "";
            key = run.Key;
        }
        if (!first) return;
        if (key.Length > 0) _challengeRuns.TryRemove(key, out _);
        try { run.Cts.Cancel(); } catch (Exception) { }

        Player player = FindOnlineByName(key) ?? run.Player;
        try { ReleaseFloorGrace(run, player); } catch (Exception) { }
        SweepChallengeCache("finish");
        lock (run.Sync) run.Player = player;
        double elapsed = Math.Max(0, (DateTimeOffset.UtcNow - run.StartedAt).TotalSeconds);
        int score = ChallengeScoreOf(run, elapsed);
        string detail;
        lock (run.Sync) detail = run.LastError;
        string summary = $"命运之塔结束（{reason}）：通过 {run.ClearedFloors}/{TowerTotalFloors} 层，用时 {FormatElapsed(elapsed)}，击杀 {run.Kills}，评分 {score}。";
        if (detail.Length > 0 && !detail.Contains(reason)) summary += $"（{detail}）";
        lock (run.Sync) run.Summary = summary;
        _challengeLastSummary = summary;
        if (player.Closed) return;
        await TellPlayer(player, summary);
        if (warpHome)
        {
            try { await Game.WarpToHideout(player, $"命运之塔：{reason}"); }
            catch (Exception e)
            {
                lock (run.Sync) run.LastError = "返回藏身处失败：" + e.Message;
            }
        }
        // 玩家已离开场地（或刚被送回藏身处）：立即回收空的场地实例与关卡缓存。
        SweepChallengeCache("finish-home");
        ScheduleCacheSweepRetry();
    }

    // ---- helpers ---------------------------------------------------------------------------

    static int ChallengeScoreOf(ChallengeRun run, double elapsedSeconds) =>
        run.ClearedFloors * 1000 + Math.Max(0, 300 - (int)elapsedSeconds);

    static string FormatElapsed(double seconds)
    {
        int total = Math.Max(0, (int)seconds);
        return $"{total / 60:D2}:{total % 60:D2}";
    }

    static (string AreaId, int Level) TowerFloor(int floor) =>
        floor >= 1 && floor <= TowerFloors.Length ? TowerFloors[floor - 1] : ("", 0);

    static string FloorAreaId(int floor) => floor >= 1 && floor <= TowerFloors.Length ? TowerFloors[floor - 1].AreaId : "";

    static ushort TowerArenaHash() => AreaTransitionCatalog.HashOf(TowerArenaAreaId) ?? 0;

    static string AreaNameOf(string areaId)
    {
        if (string.IsNullOrEmpty(areaId)) return "";
        ushort? hash = AreaTransitionCatalog.HashOf(areaId);
        return (hash is ushort h ? AreaTransitionCatalog.NameOf(h) : null) ?? areaId;
    }

    static string HomeHideoutAreaId(Player player) =>
        Game.HomeHideout(player)?.AreaId ?? HideoutCatalog.DefaultArea;

    static ushort HomeHideoutHash(Player player)
    {
        ushort hash = Game.HomeHideout(player)?.AreaHash16 ?? 0;
        if (hash != 0) return hash;
        return AreaTransitionCatalog.HashOf(HideoutCatalog.DefaultArea) ?? 0;
    }

    /// <summary>在玩家身旁生成通往试炼场地新实例的入口传送门（由玩家点击走原生 ChangeArea，不在服务端跨帧直接传送）。</summary>
    async Task<bool> SpawnEntryPortalAsync(ChallengeRun run, int floor)
    {
        Player player = run.Player;
        if (TowerArenaHash() == 0)
        {
            lock (run.Sync) run.LastError = $"试炼场地 {TowerArenaAreaId} 不在区域目录中";
            return false;
        }
        uint portalId = 0;
        string sourceAreaId = "";
        ulong sourceInstance = 0;
        long sourceCreated = 0;
        Exception? failure = null;
        try
        {
            await player.Frames.Run(async () =>
            {
                IPlayerWorld world = Program.WorldOf(player);
                var pos = player.Walk.Position(Game.AreaTime(player));
                string owner = player.Character?.Name ?? "";
                (int X, int Y) near = (pos.X, pos.Y + 4);
                (int X, int Y) spot = world.FindOpenSpot(near, 2, 10) ?? near;
                uint? portal = await world.SpawnPortalAsync(spot.X, spot.Y, TowerArenaAreaId,
                    new PortalOptions(NewInstance: true, UsesLeft: 1, Owner: owner));
                if (portal is uint id)
                {
                    portalId = id;
                    sourceAreaId = player.Layout.Id;
                    sourceInstance = player.InstanceNumber;
                    sourceCreated = player.InstanceCreated;
                }
            });
        }
        catch (Exception e) { failure = e; }
        if (portalId == 0)
        {
            lock (run.Sync)
            {
                run.LastError = failure is not null
                    ? "生成入口传送门异常：" + failure.Message
                    : $"生成入口传送门失败（区域 {player.Layout.Id}；角色{(player.LeavingArea ? "正在切换区域" : player.Closed ? "已离线" : "状态不可用")}）";
            }
            if (failure is not null) mod?.Log("命运之塔生成入口传送门异常: " + failure.Message);
            return false;
        }
        lock (run.Sync)
        {
            run.PortalIds.Clear();
            run.PortalIds.Add(portalId);
            run.SourceAreaId = sourceAreaId;
            run.InstanceNumber = sourceInstance;
            run.InstanceCreated = sourceCreated;
            run.ExpectingFloor = floor;
            run.DeathFloor = floor;
            run.State = "portal";
            run.TravelStartedAt = DateTimeOffset.UtcNow;
            run.TravelFailed = false;
            run.LastError = "";
            run.LastNote = $"第 {floor} 层入口传送门已生成，点击身旁的传送门进入（进入后入口门自动关闭）。";
        }
        return true;
    }

    async Task TellPlayer(Player player, string text)
    {
        try { await Program.PlayerOf(player).Tell(text); }
        catch (Exception) { /* 玩家离线/连接断开时消息丢弃即可 */ }
    }
}
