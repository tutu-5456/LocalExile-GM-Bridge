using System.Text;

namespace LocalExile.Mods.GmBridgePanel;

/// <summary>
/// Gateway command reference embedded from the gm-bridge 1.x command tab (same cards, Chinese descriptions and
/// parameter hints). The panel lists them on the 指令 page with a category filter, search and a usage preview;
/// nothing here talks to the server — the command text is just filled into /api/run_command.
/// </summary>
static class CmdCatalog
{
    public sealed record Entry(string Group, string Command, string Title, string Description, string Usage, string Params);

    public static readonly Entry[] All = Build();

    public static readonly string[] Groups = BuildGroups();

    static string[] BuildGroups()
    {
        var groups = new List<string>();
        foreach (Entry e in All)
            if (!groups.Contains(e.Group)) groups.Add(e.Group);
        return groups.ToArray();
    }

    static Entry[] Build()
    {
        string[] raw =
        [
        "角色\t/set_level\t设定等级\t直接把角色改成指定等级，经验、属性、技能一起刷新并存档。\t/set_level 90\t等级｜number，默认[90]，范围 1–100",
        "角色\t/add_xp\t加经验\t按一次击杀的经验加，会连续升级。想满级用 /set_level 更快。\t/add_xp 1000000\t经验值｜number，默认[1000000]，范围 1–",
        "角色\t/gold\t改金币\t账号共享的金币，负数就是扣除（扣到 0 为止）。\t/gold 100000\t数量（可负）｜number，默认[100000]",
        "角色\t/heal\t回满血 / 复活\t生命补满；血量为 0 时顺带走客户端的复活流程。\t/heal\t",
        "角色\t/god\t无敌 Buff（开关）\t+1000% 攻速与施法速度、+200% 范围、+10000 生命、+1000 三维、每秒回满生命与 10000 魔力。再发一次关闭。\t/god\t",
        "角色\t/set_speed\t改移速\t100 是正常速度，200 就是两倍。只影响走路，不影响位移技能。\t/set_speed 200\t百分比｜number，默认[200]，范围 1–1000",
        "角色\t/waypoints\t传送点\t一次点亮全部传送点，省掉跑图；也可以只保留城镇的。\t/waypoints all\t模式｜select，默认[all]，可选：全部点亮/只留城镇",
        "角色\t/sulphite\t挖矿燃料\tVoltaxic Sulphite 数量，0–65535，存盘。\t/sulphite 65000\t数量｜number，默认[65000]，范围 0–65535",
        "天赋与升华\t/add_passive_points\t加天赋点\t加额外天赋点，随角色存档；配合 /passives 看当前点数。\t/add_passive_points 20\t点数｜number，默认[20]，范围 1–",
        "天赋与升华\t/add_refund_points\t加洗点\t加后悔点，改 BD 时不用攒后悔石。\t/add_refund_points 20\t点数｜number，默认[20]，范围 1–",
        "天赋与升华\t/reset_passives\t全部洗点\t退回所有已点天赋（含点数退还），存档。\t/reset_passives\t",
        "天赋与升华\t/ascendancy_points\t升华点全给\t每个迷宫的 2 点各给一次；all 就是四个迷宫全给。\t/ascendancy_points all\t范围｜select，默认[all]，可选：全部 (all)/普通/残酷/无情/永恒",
        "天赋与升华\t/reset_ascendancy\t重置升华\t退掉全部升华点，每个节点返 5 点退款，选择分支免费。\t/reset_ascendancy\t",
        "天赋与升华\t/quest_flag\t任务旗标\t任务卡住时手动补/清一个旗标。留空只列出当前旗标。\t/quest_flag\tQuestFlags Id（可留空）｜text；off｜check，默认[false]",
        "装备与宝石\t/item\t发装备\t按底材名、BaseItemTypes 行或 Id 发装备，可指定数量、稀有度和满 roll。暗金走上面那张「发暗金」卡。\t/item <参数>\t底材名 / Id / 行号｜text；数量｜number，默认[1]，范围 1–100；稀有度｜select，可选：默认/魔法/稀有；满 roll（max）｜check，默认[false]",
        "装备与宝石\t/unique\t发暗金\t从本服暗金里挑，中文名照编年史，打中文或英文原名都能出。带「· N D」的是本服赛季「亡焰咒海 Allflame」在 poe.ninja 上 2D 以上的暗金（同名取挂单最多那档当代表价），按价格从高到低排在最前；没有价格的也都还能发。默认满 roll；把勾去掉就是原样区间随机。暗金词缀库太大，这里不提供逐条改词缀 —— 要改词缀用 /item_max 配合手持物品。\t/unique <参数>\t暗金名（可打中文或英文）｜combo，可选：原初之罪 · 904D/原初经书 · 637D/法师之血 · 203D/再造恶意 · 122D/绞杀之息 · 98D/禁锢监狱 · 83D/裂空者 · 82D/溃烂复仇 · 74D…；数量｜number，默认[1]，范围 1–100；满 roll（max）｜check，默认[true]",
        "装备与宝石\t/item_tab\t整页补齐\t往仓库页里补：Unique/Gem/Flask 会补全所有缺的变体，一次上千件别填太大。页名就是游戏里仓库页上写的名字。\t/item_tab Unique 1\t仓库页｜select，默认[Unique]，可选：Unique 暗金/Gem 宝石/Flask 药剂/Currency 通货/Fragment 碎片/Essence 精华/Map 地图/Delve 矿坑…；数量｜number，默认[1]，范围 1–1000",
        "装备与宝石\t/gem\t发宝石\t按全名，变体宝石写全（Ice Nova of Frostbolts），等级/品质可指定；类别可先筛主动/辅助/改造。\t/gem <参数>\t类别｜select，默认[all]，可选：全部（874）/改造宝石（214）/主动宝石（604）/辅助宝石（270）；宝石名｜combo；等级｜number，默认[20]，范围 1–40；品质｜number，默认[20]，范围 0–40",
        "装备与宝石\t/gem_xp\t宝石经验\t把背包和插槽里所有宝石的经验拉到「差一点升级」。near 最常用，也可填具体数值。\t/gem_xp near\t参数｜text，默认[near]",
        "装备与宝石\t/rarity\t改稀有度\t直接改手上物品的稀有度，勾 unid 就是未鉴定。\t/rarity rare\t稀有度｜select，默认[rare]，可选：普通/魔法/稀有/暗金；u｜check，默认[false]",
        "装备与宝石\t/roll\t重 roll 词缀\t按物等重新生成词缀和名字，手上物品。\t/roll rare 84\t稀有度｜select，默认[rare]，可选：魔法/稀有；物等（可留空）｜number，默认[84]，范围 1–100",
        "装备与宝石\t/sockets\t改孔与链接\tR G B W，同一串里算链接，用空格分开就是断开的。留空只显示当前布局。\t/sockets RRGBBB\t孔色｜text，默认[RRGBBB]",
        "装备与宝石\t/corrupt\t腐化\t把手上的物品标记为腐化，比如做腐化魔法珠宝。不可逆。\t/corrupt\t",
        "装备与宝石\t/item_mod\t加词缀\t给手上物品加一条词缀，词缀名可以只写一段；不给数值就自动 roll。\t/item_mod <参数>\t词缀（Id 或片段）｜text；区段｜select，默认[explicit]，可选：explicit 普通/implicit 固有/enchant 附魔/scourge/hidden",
        "装备与宝石\t/item_state\t势力 / 状态\t给手上物品加势力标签或状态，做双势力、合成装时用。\t/item_state shaper\t状态｜select，默认[shaper]，可选：synthesised 合成/shaper 塑界/elder 裂界/crusader 圣战/redeemer 救赎/hunter 狩猎/warlord 督军/mirrored 镜像…",
        "装备与宝石\t/unique_jewel\t特殊珠宝\t按名字发一颗满 roll 的 global 传奇珠宝。留空 = list（本服共 43 个）；下拉带中文，边打边筛。受限/特殊那几个（三相 Watcher's Eye、禁忌之焰/肉 Forbidden Flame / Flesh、崇高视界 Sublime Vision、狂妄自大 Megalomaniac、被装饰者 The Adorned、声音 Voices、分裂人格 Split Personality、命运所系 Bound By Destiny、恐惧的平衡 The Balance of Terror）这条会报 No global unique jewel，要用 /item 发。\t/unique_jewel list\t名字（留空=列表）｜combo，可选：list/先祖视界/远古道石/幻影/刺客之迅捷/血痕/蛮力/廉价的构造…",
        "传送与怪物\t/goto\t跳区域\t区域 id 或名字，带 seed 就是该 seed 的新实例（刷图/测图用）。\t/goto <参数>\t区域｜text；seed（可留空）｜number，范围 1–",
        "传送与怪物\t/tp\t原地传送\t坐标、相对偏移，或按名字传到怪/NPC/箱子/传送点；list 看有哪些目标。\t/tp <参数>\t目标｜text",
        "传送与怪物\t/spawn_mob\t刷怪当靶子\t名字或 Id，@等级；friendly 变友方，最后可给自定义名字。\t/spawn_mob ZombieBite\t怪物｜text，默认[ZombieBite]；等级｜number，范围 1–100；稀有度｜select，可选：普通/魔法/稀有/暗金；自定义名（可留空）｜text；fr｜check，默认[false]",
        "传送与怪物\t/despawn\t清怪\t清掉全部刷出来的怪，或只清最后一只。\t/despawn all\t范围｜select，默认[all]，可选：全部/最后一只",
        "传送与怪物\t/ai\t怪物 AI\t关掉后怪不追你，方便当木桩慢慢测伤害。\t/ai off\t状态｜select，默认[off]，可选：关闭/开启",
        "查看（不改任何东西）\t/pos\t当前坐标\t输出你所在格子，复制出来就能当 /tp 的参数。\t/pos\t",
        "查看（不改任何东西）\t/resistances\t抗性\t未上限与上限后的火/冰/闪/混抗。\t/resistances\t",
        "查看（不改任何东西）\t/defences\t防御\t护甲、物理减免、闪避，以及同等级怪的命中/闪避概率。\t/defences\t",
        "查看（不改任何东西）\t/crit\t暴击\t攻击与法术暴击率、暴击加成，含武器基础与无条件天赋。\t/crit\t",
        "查看（不改任何东西）\t/block\t格挡\t攻击格挡与法术格挡、上限、幸运格挡后的实际值。\t/block\t",
        "查看（不改任何东西）\t/accuracy\t命中\t命中值与对指定等级怪的命中概率；留空按自己等级算。\t/accuracy\t怪物等级（可留空）｜number，范围 1–100",
        "角色\t/age\t角色多久了\t这个角色建于多久以前。\t/age\t",
        "角色\t/played\t游戏时长\t这个角色累计在线多久。\t/played\t",
        "角色\t/deaths\t死了几次\t这个角色一共死亡多少次。\t/deaths\t",
        "角色\t/kills\t杀了多少\t给过经验的怪一共杀了多少只。\t/kills\t",
        "角色\t/whois\t查某个角色\t等级、职业、联赛、当前区域。\t/whois <参数>\t角色名｜text",
        "角色\t/ladder\t天梯前十\t当前联赛等级榜前十。\t/ladder\t",
        "角色\t/death_screen\t死亡画面\t弹死亡界面；2 = 隐藏，留空 = 本联赛默认。\t/death_screen\thex 旗标（可留空）｜text",
        "角色\t/oosme\t只同步自己\t只把自己拉回服务器认定位置，不管周围的怪。\t/oosme\t",
        "天赋与升华\t/passives\t看已点天赋\t天赋点数与已分配的节点清单。\t/passives\t",
        "天赋与升华\t/add_passive\t按 Id 点天赋\t直接点亮一串相连的 PassiveSkillGraphId，懒得手点时用。\t/add_passive <参数>\t节点 Id（空格分隔）｜text",
        "天赋与升华\t/ascendancy\t选升华职业\t7 个职业各 3 个升华，共 19 个。不选就只列本角色能选的；选了会重载区域，账号、联赛与藏身处都不动。3.29 里游侠第一升华是 Warden（原 Raider）。\t/ascendancy\t升华职业（留空 = 只列出）｜select，可选：（只列出，不改）/决斗者 · 处刑者 Slayer/决斗者 · 卫士 Gladiator/决斗者 · 冠军 Champion/游侠 · 锐眼 Deadeye/游侠 · 守望者 Warden（原 Raider）/游侠 · 追猎者 Pathfinder/野蛮人 · 勇士 Juggernaut…",
        "天赋与升华\t/descendancy\t第二升华层\t3.29 的血统职业 / Affliction 荒野专精；open 直接开客户端的 Descendancy 选择界面。\t/descendancy open\t模式｜select，默认[open]，可选：只列出/open 打开界面/none 清空/refund 全部退点",
        "天赋与升华\t/trials\t升华试炼旗标\t按难度给/清 Trials of Ascendancy 的旗标，并弹试炼石板窗口。\t/trials 1\t难度｜select，默认[1]，可选：1 普通（6 个）/2 残酷（3 个）/3 无情（3 个）/4 永恒（6 个）/all 全部；off｜check，默认[false]",
        "天赋与升华\t/quest_preset\t整段任务预设\t一次补上某预设及其前面所有章节的旗标，例如 Act1Complete。\t/quest_preset Act1Complete\t预设 Id｜text，默认[Act1Complete]",
        "天赋与升华\t/league_flag\t联赛旗标\t按客户端 id 读/写联赛级旗标，留空只列出。\t/league_flag\t旗标 id（可留空）｜text；off｜check，默认[false]",
        "天赋与升华\t/pantheon\t万神殿\t列出或直接选万神殿神明（Id、名字或面板行号）。\t/pantheon\t神明（留空 = 列出）｜text",
        "天赋与升华\t/journey_makanui\tJourney Makanui\t给天赋树套一个 Journey Makanui 效果，可指定 keystone。\t/journey_makanui <参数>\t节点｜text；keystone（可留空）｜text",
        "装备与宝石\t/item_max\t手上物品拉满\t光标物品：每条词缀拉到区间顶，魔法/稀有取该物等最佳 tier，护甲拿最高 base defence。\t/item_max\t",
        "装备与宝石\t/item_mods\t看手上的物品\t光标物品的稀有度与全部词缀。\t/item_mods\t",
        "装备与宝石\t/itemlevel\t物等\t光标物品的物品等级。\t/itemlevel\t",
        "装备与宝石\t/base_defence\t护甲底 roll\t看/改手上护甲共享的防御基础 roll（0–31）。\t/base_defence\t0–31（可留空 = 查看）｜number，范围 0–31",
        "珠宝与纹身\t/timeless\t永恒珠宝\t军团永恒珠宝（编年史译名）。seed 区间：残酷的约束 500–8000；优雅的狂妄 100–8000（界面上显示的金币数 ÷20 就是 seed）；光彩夺目 100–8000；英勇悲剧 100–8000；致命的骄傲 10000–18000；好战的信仰 2000–10000。选哪颗珠宝，下面征服者就只剩它的三个。留空名字 = list。\t/timeless list\t珠宝名｜selectdyn，可选：（list：列出全部 6 颗）/残酷的约束 Brutal Restraint/优雅的狂妄 Elegant Hubris/光彩夺目 Glorious Vanity/英勇悲剧 Heroic Tragedy/致命的骄傲 Lethal Pride/好战的信仰 Militant Faith；seed（可留空）｜number，范围 100–160000；征服者｜selectdyn",
        "珠宝与纹身\t/radius_jewel\t范围珠宝\t半径类传奇珠宝，满 roll 直接进背包。留空 = list；下面 74 个是本服能发的（六颗属性转换珠宝在里面）。发送时用的是英文原名。\t/radius_jewel list\t名字（留空=列表）｜combo，可选：list/解剖学知识/蛮力解法/精心规划/涂层弹片/冷钢/高效训练/邪术知识…",
        "珠宝与纹身\t/impossible_escape\tImpossible Escape\t为指定基石发一颗 Impossible Escape（省掉通往它的天赋点）。留空 = list，共 48 个基石可选。\t/impossible_escape list\t基石（留空=列表）｜combo，可选：list/召唤物不稳定/导体/杂技/钢铁反射/坚毅技法/不动如山/异灵之体…",
        "珠宝与纹身\t/voices\tVoices 星团\t天神之音（Voices），参数是空天赋数：只能 1/3/5/7，数字越小越值钱（市场上 1 空最贵）。不填参数的 /item Voices 永远给 7 空的那个。\t/voices 1\t空天赋数｜select，默认[1]，可选：1 空（最稀有）/3 空/5 空/7 空（最差）",
        "珠宝与纹身\t/adorned\tThe Adorned\t腐化的 The Adorned，参数 0–1000（正常范围 0–100）。\t/adorned 100\t数值｜number，默认[100]，范围 0–1000",
        "珠宝与纹身\t/tattoo\t发纹身\t发一张纹身通货。留空 = list（本服共 132 种，含符文嫁接 Runegraft 与忠诚/荣耀/旅程/禁忌系列）。\t/tattoo list\t名字（留空=列表）｜combo，可选：list/纹身·恩加马胡·踏火者/纹身·恩加马胡·萨满/纹身·恩加马胡·战士/纹身·恩加马胡·战争领主/纹身·恩加马胡·木雕者/忠诚纹身·卡奥姆/纹身·恩加马胡·马坎加…",
        "珠宝与纹身\t/tattoo_apply\t贴纹身\t把纹身贴到已点亮的天赋节点上。\t/tattoo_apply <参数>\t纹身名｜combo，可选：list/纹身·恩加马胡·踏火者/纹身·恩加马胡·萨满/纹身·恩加马胡·战士/纹身·恩加马胡·战争领主/纹身·恩加马胡·木雕者/忠诚纹身·卡奥姆/纹身·恩加马胡·马坎加…；节点 Id｜text",
        "珠宝与纹身\t/tattoo_remove\t撕纹身\t去掉某个天赋节点上的纹身。\t/tattoo_remove <参数>\t节点 Id｜text",
        "珠宝与纹身\t/cluster_jewel\t星团（自定义）\t生成一个自定义星团珠宝。基底词缀（主题）决定小天赋的属性，按尺寸可选： 大型 Large（17）：斧与剑伤害、锤与法杖伤害、匕首与爪伤害、弓伤害、法杖伤害、双手武器伤害、双持攻击伤害、持盾攻击伤害、攻击伤害、法术伤害、元素伤害、物理伤害、火焰伤害、闪电伤害、冰霜伤害、混沌伤害、召唤物伤害 中型 Medium（19）：火焰持续伤害、混沌持续伤害、物理持续伤害、冰霜持续伤害、持续伤害、非伤害性异常状态效果、拥有先兆时伤害、拥有先兆时召唤物伤害、施加攻击伤害、暴击率、召唤物生命、范围伤害、投射物伤害、陷阱与地雷伤害、图腾伤害、印记伤害、引导技能伤害、药剂持续时间、药剂生命与魔力回复 小型 Small（17）：生命、能量护盾、魔力、护甲、闪避、攻击格挡率、法术格挡率、火焰抗性、冰霜抗性、闪电抗性、混沌抗性、法术压制率、力量、敏捷、智慧、保留效能、诅咒效果 主题留空 = 按尺寸随机一个；填 none = 无主题（小天赋显示为空）。 还能点名要哪些词缀（Mods Id，空格分隔）。\t/cluster_jewel large\t尺寸｜select，默认[large]，可选：small 小/medium 中/large 大；天赋数（可留空）｜number，范围 1–12；孔数（可留空）｜number，范围 0–3；基底主题（按尺寸筛选）｜combo；词缀 Mods Id（可留空）｜text",
        "传送与怪物\t/mobs\t列出刷出的怪\t本区域里由 /spawn_mob 刷出来的怪。\t/mobs\t",
        "传送与怪物\t/kill\t直接杀死\t走正常死亡流程：经验、掉落、任务进度都给，boss 阶段直接跳过。\t/kill all\t目标｜text，默认[all]",
        "传送与怪物\t/remaining\t还剩多少怪\t本区域还活着的敌对怪数量。\t/remaining\t",
        "传送与怪物\t/statue\t摆石像\t把某只怪的石头雕像摆在脚下，做场景用。\t/statue <参数>\t怪物｜text；变体（可留空）｜number",
        "传送与怪物\t/mob_tp\t把怪拉过来\t把上一只刷出来的怪传送到身边。\t/mob_tp\t",
        "传送与怪物\t/mob_move\t让怪走过来\t让怪朝你走（0x1ba），可给速度。\t/mob_move 20\t速度｜number，默认[20]，范围 1–200",
        "传送与怪物\t/mob_walk\t让怪走位技能\t让怪用 0x1ab Move 技能朝你走，可指定技能 hex。\t/mob_walk\t技能 hex（可留空）｜text",
        "传送与怪物\t/mob_mods\t改怪词缀\t给怪换一套词缀再重刷，例如 Quick of_Flames。\t/mob_mods Quick of_Flames\t词缀（空格分隔）｜text，默认[Quick of_Flames]",
        "传送与怪物\t/anim\t播动画\t给最近的怪播一个动画（0x1b2 kind 0）。\t/anim 0\t动画序号｜number，默认[0]，范围 0–；速度（可留空）｜number",
        "传送与怪物\t/oos\t脱机重同步\t卡位或不同步时，把自己和周围的怪拉回服务器认定位置。\t/oos\t",
        "传送与怪物\t/npc\t生成 NPC\t在身边生成一个 NPC，可带朝向。\t/npc <参数>\tNPC｜text；朝向度（可留空）｜number，范围 0–359",
        "传送与怪物\t/npcs\t列出 NPC\t本区域里的 NPC。\t/npcs\t",
        "传送与怪物\t/npc_place\t摆 NPC 位置\t把某个 NPC 移到指定格子并转向。\t/npc_place <参数>\tNPC 名｜text；x｜number，默认[334]；y｜number，默认[357]；度｜number，默认[0]，范围 0–359",
        "传送与怪物\t/npc_face\t转 NPC 朝向\t只转朝向，不挪位置。\t/npc_face <参数>\tNPC 名｜text；度｜number，默认[180]，范围 0–359",
        "传送与怪物\t/transition\t改区域出入口\t原样传参：pos here / rot 180 / z 0 / index 2 / none。\t/transition pos here\t参数｜text，默认[pos here]",
        "地图与终局\t/atlas\t默认布局\t看/选通用地图使用的 fallback 布局。\t/atlas\t布局（留空 = 列出）｜text",
        "地图与终局\t/atlas_points\t地图天赋点\t看/设 Atlas 天赋点预算（存盘）。\t/atlas_points 115\t点数（可留空 = 查看）｜number，默认[115]，范围 0–200",
        "地图与终局\t/atlas_tree\t打开地图天赋树\t直接开 Atlas 被动树界面（S→C 0x7b kind 0x11）。\t/atlas_tree\t",
        "地图与终局\t/atlas_complete\t标记地图完成\t按地图名或节点 Id，或 all 全部标记已完成（存盘）。\t/atlas_complete all\t地图 / all｜text，默认[all]",
        "地图与终局\t/atlas_reset\t清空地图进度\t把 Atlas 里已完成的图全清掉。\t/atlas_reset\t",
        "地图与终局\t/atlas_unlock\t解锁地图系统\t一次给齐 Atlas 信标、邀请函与 Primordial Key。\t/atlas_unlock\t",
        "地图与终局\t/atlas_scry\tScrying 模式\t以 scrying 模式打开地图界面。\t/atlas_scry\t",
        "地图与终局\t/atlaspassives\t地图天赋明细\t你的 Atlas 被动点来源拆解。\t/atlaspassives\t",
        "地图与终局\t/map_portal\t摆地图传送门\t在身边摆一个 MultiplexPortal 做测试（会登记进地图装置的 0x8f）。\t/map_portal 1 1 0\t类型｜select，默认[1]，可选：1/2/3/4；created｜select，默认[1]，可选：0/1；延迟开启 ms（-1 = 永不）｜number，默认[0]",
        "地图与终局\t/lab_layout\t迷宫布局\t看某难度今天的 Labyrinth 布局，可指定别的日期。\t/lab_layout 1\t难度｜select，默认[1]，可选：1 普通/2 残酷/3 无情/4 永恒；日期（可留空）｜text",
        "地图与终局\t/deepwater_voyage\tDeepwater 航程\t打开当前的 Deepwater Voyage 面板。\t/deepwater_voyage\t",
        "地图与终局\t/delve_crawler\tDelve 爬行者\t在 Azurite 营地生成爬行者，或移动转向；点它开地下图表。\t/delve_crawler\tx y 度（留空 = 营地默认）｜text",
        "地图与终局\t/exchange\t通货交易所\t直接打开 Currency Exchange 界面。\t/exchange\t",
        "地图与终局\t/vendor_refresh\t刷新 Kirac 商店\t按进度对应的金币价刷新已打开的商店。\t/vendor_refresh\t",
        "仓库与场景\t/stash\t开仓库\t在原地打开仓库面板。\t/stash\t",
        "仓库与场景\t/stash_add\t加仓库页\t追加 1–10 页仓（总共最多 40），重进区域或重登才看得到。\t/stash_add premium 1\t类型｜select，默认[premium]，可选：normal 普通/premium 高级/quad 四格；页数｜number，默认[1]，范围 1–10",
        "仓库与场景\t/stash_place\t挪仓库位置\t把本区域仓库挪到指定格子并转向，离开区域后还原。\t/stash_place 334 357 0\tx｜number，默认[334]；y｜number，默认[357]；度｜number，默认[0]，范围 0–359",
        "仓库与场景\t/guild_stash_place\t挪公会仓\t把本区域公会仓挪位并转向。\t/guild_stash_place 334 357 0\tx｜number，默认[334]；y｜number，默认[357]；度｜number，默认[0]，范围 0–359",
        "仓库与场景\t/wp_place\t挪传送点\t把本区域传送点挪位；不带参数只显示当前位置。\t/wp_place\tx（可留空）｜number；y（可留空）｜number；度（可留空）｜number",
        "仓库与场景\t/wp_state\t传送点状态\t用 StateMachine 的 active n 或别的模型重建传送点，调点亮逻辑时用。\t/wp_state bits all\tbits｜select，默认[bits all]，可选：bits all/bits none/bits area；active n（填了就优先）｜number，范围 0–",
        "仓库与场景\t/save_hideout\t保存藏身处\t保存当前藏身处布局并回报结果。\t/save_hideout\t",
        "仓库与场景\t/hideout_keys\t藏身处 key\tPlayer 组件里的两个 Hideouts.dat key（HASH16 十六进制或区域 id）。\t/hideout_keys <参数>\ta｜text；b｜text",
        "仓库与场景\t/cosmetic\t传送门外观\t换 / 列 / 关掉传送门外观。\t/cosmetic list\t模式｜select，默认[list]，可选：list 列出/off 关掉/portal 指定；名字（portal 时用）｜text",
        "仓库与场景\t/portal_rotation\t转地图传送门\t把地图传送门绕竖轴转，已立着的会重建。\t/portal_rotation 90\t度｜number，默认[90]，范围 0–359",
        "数值测试\t/set_stat\t临时改属性\t给某个 stat 加值（名字或客户端 key），off 撤销；换区域失效。\t/set_stat strength 1000\tstat｜text，默认[strength]；值 / off｜text，默认[1000]",
        "数值测试\t/stat\t查一个属性\t某个 stat 当前的值。\t/stat life\tstat｜text，默认[life]",
        "数值测试\t/set_aoe\t临时改范围\t加范围（base_skill_area_of_effect_+%），off 撤销。\t/set_aoe 200\t百分比 / off｜text，默认[200]",
        "数值测试\t/charges\t充能球\t看球的上限/下限/剩余时间，或直接设、加、清。\t/charges power 3\t动作｜select，默认[set]，可选：设置数量/增加/清空全部；类型｜select，默认[power]，可选：耐力/狂怒/暴击；数量｜number，默认[3]，范围 1–99",
        "数值测试\t/auras\t光环与保留\t列出光环的保留与效率；off 可关掉某一个（含姿态）。\t/auras\t模式｜select，默认[list]，可选：只列出/off 关掉一个；名字 / all（off 时用）｜text，默认[all]",
        "数值测试\t/suppression\t法术压制\t压制几率、roll 与减伤。\t/suppression\t",
        "数值测试\t/suppression_luck\t压制幸运\t强制幸运 / 不幸运的压制判定。\t/suppression_luck lucky\t状态｜select，默认[lucky]，可选：幸运/不幸运/off",
        "数值测试\t/block_luck\t格挡幸运\t强制幸运格挡，验证格挡上限。\t/block_luck both\t范围｜select，默认[both]，可选：攻击/法术/两者/off",
        "数值测试\t/hit\t打自己一下\t按类型造成一次敌人命中，走抗性/护甲；可加 ranged / freeze。\t/hit physical 5000\t类型｜select，默认[physical]，可选：物理/火/冰/电/混沌；伤害｜number，默认[5000]，范围 1–；额外参数（可留空）｜text",
        "数值测试\t/spellhit\t法术命中自己\t走抗性与法术压制的法术命中。\t/spellhit cold 3000\t类型｜select，默认[cold]，可选：物理/火/冰/电/混沌；伤害｜number，默认[3000]，范围 1–",
        "数值测试\t/blockhit\t格挡后命中\t走格挡与抗性的命中，验证格挡链。\t/blockhit attack physical 2000\t攻击/法术｜select，默认[attack]，可选：attack 攻击/spell 法术；类型｜select，默认[physical]，可选：物理/火/冰/电/混沌；伤害｜number，默认[2000]，范围 1–",
        "数值测试\t/blind\t上致盲\t绕过免疫给自己上致盲，秒数可指定。\t/blind 4\t秒数｜number，默认[4]，范围 1–",
        "聊天与社交\t/afk\t暂离\t切换 AFK，别人私聊会自动回。\t/afk\t回复语（可留空）｜text",
        "聊天与社交\t/dnd\t勿扰\t切换勿扰，收到的私聊直接忽略。\t/dnd\t说明（可留空）｜text",
        "聊天与社交\t/donotdisturb\t勿扰（全名）\t和 /dnd 是同一个开关，拼写全的那一个。\t/donotdisturb\t说明（可留空）｜text",
        "聊天与社交\t/autoreply\t自动回复\t设置或清空私聊自动回复。\t/autoreply\t回复语（留空 = 清空）｜text",
        "聊天与社交\t/invite\t组队邀请\t邀请在线玩家进队。\t/invite <参数>\t角色名｜text",
        "服务端与 mod\t/reload\t重读 world.db\t重读设置、目录、掉落表、暗金权重与 override，不用重启。\t/reload\t",
        "服务端与 mod\t/mod\tmod 状态\tMods/Binaries 里哪些加载了、版本与 hook；没加载的会说明原因。\t/mod\t",
        "服务端与 mod\t/module\t模块状态\t启动时加载了哪些 module，以及没加载的原因。\t/module\t",
        "服务端与 mod\t/mod_enable\t启用 mod\t加载一个 mod，并写进每次启动。\t/mod_enable <参数>\tmod id｜text",
        "服务端与 mod\t/mod_disable\t停用 mod\t卸载一个 mod 及其依赖，并写进每次启动。\t/mod_disable <参数>\tmod id｜text",
        "服务端与 mod\t/mod_reload\t热重载 mod\t从文件夹重载 mod（留空 = 全部），状态会重置。\t/mod_reload\tmod id（可留空）｜text",
        "服务端与 mod\t/module_reload\t热重载模块\t热重载 module（留空 = 全部）及其依赖。\t/module_reload\tmodule id（可留空）｜text",
        "服务端与 mod\t/commands\t内置指令表\t游戏里翻页看全部指令；给名字则筛选。\t/commands\t页 / 名字（可留空）｜text",
        "服务端与 mod\t/state\t导出现场状态\t一行 STATE {json}：区域、角色、旗标、传送点、怪/NPC/物体/地面物品/出口。\t/state brief\t模式｜select，默认[brief]，可选：brief 简/all 全部/默认",
        "服务端与 mod\t/lastpackets\t最近封包\t把这个连接最近 n 条双向消息写进 Gateway 日志。\t/lastpackets 64\t条数｜number，默认[64]，范围 1–1000",
        "服务端与 mod\t/raw\t发一条原始消息\t直接发一条 S→C 消息（十六进制），调协议时用。\t/raw <参数>\t十六进制｜text",
        "服务端与 mod\t/ui\t开一个 UI\tS→C 0x7b 打开界面，kind 是十六进制，后面最多四个参数。\t/ui 11\tkind（hex）｜text，默认[11]；a（可留空）｜text；b（可留空）｜text；c（可留空）｜text；d（可留空）｜text",
        "服务端与 mod\t/item_give\t发自定义物品\t发一件启动器物品工坊拼好的 JSON 物品（含词缀）；给数组就是一批。\t/item_give <参数>\t物品 JSON｜text",
        "服务端与 mod\t/delve_chart\tDelve 图表字段\t看下一条 Delve 图表（0x240）会带什么，用来推字段。\t/delve_chart 0 0\tu32｜number，默认[0]；u16｜number，默认[0]；其余参数（可留空）｜text",
        "服务端与 mod\t/tour\t自动逛图\t按列表文件逐区域开新实例并记录（需 live.ps1 -Walkmaps）。\t/tour status\t动作｜select，默认[status]，可选：status 看进度/stop 停/跑一个列表文件；列表文件（run 时用）｜text",
        "试炼调参\t/trial_spike_hit\t尖刺命中时机\t尖刺陷阱发射后多久命中，上限 3000 ms。\t/trial_spike_hit 1000 1250\t从 ms｜number，默认[1000]，范围 0–3000；到 ms｜number，默认[1250]，范围 0–3000",
        "试炼调参\t/trial_spike_step\t尖刺波间隔\t同一圈尖刺两波之间隔多久，下一波生效。\t/trial_spike_step 250\tms｜number，默认[250]，范围 1–3000",
        "试炼调参\t/trial_spike_anim\t尖刺出地动画\t把尖刺的 Emerge 动画（0x1d1）拉长到多少毫秒。\t/trial_spike_anim 2000\tms｜number，默认[2000]，范围 1–10000",
        "试炼调参\t/trial_roomba_damage\t扫地机伤害\t每秒掉多少最大生命/护盾，以及距中心多近算命中。\t/trial_roomba_damage 40 25 10\t生命 %｜number，默认[40]，范围 0–100；护盾 %｜number，默认[25]，范围 0–100；半径（格）｜number，默认[10]，范围 1–50",
        "试炼调参\t/trial_saw_damage\t锯片伤害\t每秒掉多少最大生命/护盾，以及判定半径。\t/trial_saw_damage 40 50 5\t生命 %｜number，默认[40]，范围 0–100；护盾 %｜number，默认[50]，范围 0–100；半径（格）｜number，默认[5]，范围 1–50",
        "试炼调参\t/trial_dart_poison\t毒镖毒伤\t毒镖一次命中的生命占比里，每层毒每秒掉多少。\t/trial_dart_poison 10\t百分比｜number，默认[10]，范围 0–100",
        "试炼调参\t/trial_lava\t熔岩伤害\t熔岩每秒掉多少最大生命/护盾，以及 6 s 升温 / 7 s 降温里的峰值与冷期。\t/trial_lava 40 50\t生命 %｜number，默认[40]，范围 0–100；护盾 %｜number，默认[50]，范围 0–100；峰值 s（可留空）｜number；冷期 s（可留空）｜number",
        "珠宝与纹身\t/we\t守望之眼（自选词缀）\t自选 2–3 条光环词缀的守望之眼：物品等级 86，带暗金图标与名字。默认满 roll；去掉「满 roll」的勾以后可以在每条词缀右边填数值，超出区间会被夹回区间顶/底，留空仍是满 roll。三条基础属性固定为能量护盾上限 +(4-6)%、生命上限 +(4-6)%、魔力上限 +(4-6)%。需要 we 这个 mod：上方先选光环把下面的词缀筛掉一批，再逐条挑。\t/we <参数>\t光环（用来筛词缀）｜select，默认[all]，可选：全部 87 条/愤怒 Anger/清晰 Clarity/坚定 Determination/纪律 Discipline/优雅 Grace/迅捷 Haste/憎恨 Hatred…；词缀 1｜combo；词缀 2｜combo；词缀 3（想要两条就留空）｜combo；mx｜check，默认[true]",
        "珠宝与纹身\t/sv\t崇高愿景（自选光环）\t自选光环的崇高愿景：物品等级 84，暗金图标与名字齐全，默认满 roll（去掉勾可以自己填效果数值，区间 20-40）。每颗都是「技能光环在你身上效果提高 (20-40)%」加该光环的专属效果，同时禁用其余光环技能。需要 we 这个 mod。\t/sv Zealotry\t光环｜select，默认[Zealotry]，可选：愤怒 Anger/清晰 Clarity/坚定 Determination/纪律 Discipline/优雅 Grace/迅捷 Haste/憎恨 Hatred/怨毒 Malevolence…；效果提高数值｜text；mx｜check，默认[true]",
        ];
        var list = new Entry[raw.Length];
        for (int i = 0; i < raw.Length; i++)
        {
            string[] p = raw[i].Split('\t');
            string g = p.Length > 0 ? p[0] : "";
            string en = p.Length > 1 ? p[1] : "";
            string t = p.Length > 2 ? p[2] : "";
            string d = p.Length > 3 ? p[3] : "";
            string u = p.Length > 4 ? p[4] : "";
            string pr = p.Length > 5 ? p[5] : "";
            list[i] = new Entry(g, en, t, d, u, pr);
        }
        return list;
    }
}
