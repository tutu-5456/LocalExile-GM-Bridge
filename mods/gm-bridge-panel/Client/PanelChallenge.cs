using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

public sealed partial class GmBridgePanelMod
{
    JsonElement? _challenge;
    long _lastChallengePollMs;
    bool _challengeInFlight;

    void PollChallenge(bool force)
    {
        long now = Environment.TickCount64;
        if (_challengeInFlight || (!force && now - _lastChallengePollMs < 800)) return;
        _challengeInFlight = true;
        _lastChallengePollMs = now;
        Get("/api/challenge/status", el =>
        {
            _challengeInFlight = false;
            if (IsOk(el)) _challenge = el;
            else if (!IsTransport(el)) Notify("读取娱乐挑战状态失败：" + Err(el), OverlayColors.Bad);
        });
    }

    void LoadChallenge() => PollChallenge(true);

    static string ChallengeStateLabel(string state, bool active, bool online)
    {
        if (!online) return "没有角色在线";
        if (!active) return "未开始";
        return state switch
        {
            "portal" => "入口传送门已生成 · 点击进入",
            "travel" => "传送中",
            "combat" => "战斗中",
            "cleared" => "等待进入下一层",
            "clearing" => "结算中",
            "choice" => "已阵亡 · 等待选择",
            "resurrecting" => "复活中",
            "done" => "已结束",
            _ => "未开始",
        };
    }

    void PostChallenge(string action, string okText)
    {
        Post("/api/challenge", new { action }, el =>
        {
            Report(el, IsOk(el) ? okText : "");
            PollChallenge(true);
        });
    }

    bool _challengeDeleteArm;
    long _challengeDeleteArmAt;

    void PostChallengeClear()
    {
        Post("/api/challenge", new { action = "clearstash" }, el =>
        {
            Report(el, IsOk(el) ? $"已一键清空命运之塔大仓库（{Long(el, "cleared")} 件物品）" : "");
            PollChallenge(true);
        });
    }

    void PostChallengeDeleteStash()
    {
        Post("/api/challenge", new { action = "delstash" }, el =>
        {
            Report(el, IsOk(el) ? Str(el, "message") : "");
            PollChallenge(true);
        });
    }

    void PostChallengeReward(int floor, string choice, string label)
    {
        Post("/api/challenge", new { action = "reward", floor, choice }, el =>
        {
            Report(el, IsOk(el) ? $"已领取第 {floor} 层奖励：{label}" : "");
            PollChallenge(true);
        });
    }

    void DrawChallengeRewards(IOverlayDraw ui, JsonElement st)
    {
        if (!st.TryGetProperty("rewards", out JsonElement rewards) || rewards.ValueKind != JsonValueKind.Array) return;
        int count = rewards.GetArrayLength();
        if (count == 0) return;
        ui.Spacing();
        ui.TextWrapped("奖励物品（1–6 层：每层随机 1 种通货 ×20 + 1 件随机稀有装备；7–9 层：2 件随机词缀装备选 1 件；第 10 层：3 件选 2 件；装备已取消腐化；全部奖励统一存入「命运之塔大仓库2」）：", OverlayColors.Accent);
        int shown = 0;
        foreach (JsonElement r in rewards.EnumerateArray())
        {
            int floor = Int(r, "floor");
            int remainingClaims = Int(r, "remainingClaims", 1);
            if (!r.TryGetProperty("options", out JsonElement opts) || opts.ValueKind != JsonValueKind.Array) continue;
            string title = Str(r, "title");
            if (title.Length == 0) title = "奖励物品";
            ui.TextWrapped(remainingClaims > 1 ? $"第 {floor} 层{title}（还可领取 {remainingClaims} 件）：" : $"第 {floor} 层{title}：", OverlayColors.Text);
            foreach (JsonElement o in opts.EnumerateArray())
            {
                string key = Str(o, "key");
                string label = Str(o, "label");
                string note = Str(o, "note");
                string text = note.Length > 0 ? $"领取 {label}（{note}）" : $"领取 {label}";
                if (ui.Button(text, 0f, 0f)) PostChallengeReward(floor, key, label);
                ui.SameLine(0f, 8f);
            }
            ui.Spacing();
            if (++shown >= 12) break;
        }
    }

    void DrawChallengeStashStats(IOverlayDraw ui, JsonElement st)
    {
        long cleared = Long(st, "stashCleared");
        string clearedPart = cleared > 0 ? $"；下次开始挑战时已自动清空 {cleared} 件" : "；下次开始挑战时自动清空里面所有物品";
        string tabName = Str(st, "stashTabName");
        if (tabName.Length > 0)
            ui.TextWrapped($"大仓库「{tabName}」：已收纳 {Long(st, "stashItems")} 件 / {Long(st, "stashStacks")} 叠（本次创建 {Long(st, "stashTabs")} 页{clearedPart}；场地内掉落的稀有/传奇装备（自动鉴定）存入此处）", OverlayColors.Muted);
        string tab2 = Str(st, "stash2TabName");
        if (tab2.Length > 0)
            ui.TextWrapped($"大仓库「{tab2}」：已收纳 {Long(st, "stash2Items")} 件 / {Long(st, "stash2Stacks")} 叠（本次创建 {Long(st, "stash2Tabs")} 页；挑战掉落通货与全部奖励（1–6 层通货与额外装备、7 层起装备奖励）统一存入此处，进塔/全新挑战/一键清空时清空）", OverlayColors.Muted);
        if (Bool(st, "necroDetected"))
        {
            long coffins = Long(st, "coffinsToLocker");
            ui.TextWrapped("已检测到「尸体玩法」模组（necropolis）：场地掉落的灵柩（Filled Coffin）会自动存入该模组的 Coffin Locker，不再进入大仓库2" + (coffins > 0 ? $"（已存入 {coffins} 只）" : "") + "；未安装该模组时保持原样。", OverlayColors.Ok);
        }
    }

    void DrawChallengePage(IOverlayDraw ui, IClientContext ctx)
    {
        PollChallenge(false);

        JsonElement? s = _challenge;
        bool active = s is { } st0 && Bool(st0, "active");
        bool online = s is { } st1 && Bool(st1, "online");
        string state = s is { } st2 ? Str(st2, "state") : "";

        if (ui.Button("开始挑战", 0f, 0f)) PostChallenge("start", "挑战开始，请进入传送门");
        ui.SameLine(0f, 8f);
        if (ui.Button("中止并结算", 0f, 0f)) PostChallenge("stop", "命运之塔已中止并结算");
        ui.SameLine(0f, 8f);
        if (ui.Button("刷新", 0f, 0f)) PollChallenge(true);
        ui.SameLine(0f, 8f);
        ui.PushStyleColor(OverlayStyleColor.Button, OverlayColors.Rgba(150, 35, 35));
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, OverlayColors.Rgba(180, 45, 45));
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, OverlayColors.Rgba(110, 25, 25));
        if (ui.Button("一键清空大仓库", 0f, 0f)) PostChallengeClear();
        ui.PopStyleColor(3);
        ui.SameLine(0f, 8f);
        bool delArmed = _challengeDeleteArm && Environment.TickCount64 - _challengeDeleteArmAt < 5000;
        ui.PushStyleColor(OverlayStyleColor.Button, OverlayColors.Rgba(120, 30, 60));
        ui.PushStyleColor(OverlayStyleColor.ButtonHovered, OverlayColors.Rgba(160, 40, 80));
        ui.PushStyleColor(OverlayStyleColor.ButtonActive, OverlayColors.Rgba(90, 20, 45));
        if (ui.Button(delArmed ? "再次点击确认删除命运仓库页" : "删除命运仓库页", 0f, 0f))
        {
            if (!delArmed)
            {
                _challengeDeleteArm = true;
                _challengeDeleteArmAt = Environment.TickCount64;
            }
            else
            {
                _challengeDeleteArm = false;
                PostChallengeDeleteStash();
            }
        }
        ui.PopStyleColor(3);
        ui.TextWrapped("删除命运仓库页：删除「命运之塔大仓库」与「命运之塔大仓库2」两个仓库页（连同页内物品），下次开始挑战或领取奖励时会自动重新生成。挑战进行中不能删除。", OverlayColors.Muted);

        if (active && state == "choice")
        {
            ui.Spacing();
            ui.BadgeChip("已阵亡 · 请选择", OverlayColors.ChipBadBg, OverlayColors.Bad);
            ui.Spacing();
            if (ui.Button("同层继续", 0f, 0f)) PostChallenge("continue", "已选择同层继续");
            ui.SameLine(0f, 8f);
            if (ui.Button("全新挑战（第 1 层）", 0f, 0f)) PostChallenge("restart", "已选择全新挑战（重置为全新的第 1 层）");
            ui.SameLine(0f, 8f);
            if (ui.Button("撤退结算", 0f, 0f)) PostChallenge("retreat", "已选择撤退结算");
        }
        else if (active && state == "cleared")
        {
            ui.Spacing();
            if (ui.Button("生成下一层传送门", 0f, 0f)) PostChallenge("next", "下一层入口传送门已生成，请点击传送门进入");
        }

        ui.Spacing();
        if (s is not { } st)
        {
            ui.TextWrapped("正在读取娱乐挑战状态…", OverlayColors.Muted);
            return;
        }

        if (!online)
        {
            ui.TextWrapped("没有角色在线：进入游戏后即可开始命运之塔。", OverlayColors.Muted);
            return;
        }

        ui.BadgeChip("状态：" + ChallengeStateLabel(state, active, online), OverlayColors.ChipBg, OverlayColors.Accent);
        if (active)
        {
            ui.SameLine(0f, 8f);
            int floor = Int(st, "floor");
            int totalFloors = Int(st, "totalFloors", 10);
            ui.BadgeChip($"{floor} / {totalFloors}", OverlayColors.ChipBg, OverlayColors.Gold);
            ui.SameLine(0f, 8f);
            ui.BadgeChip("已通过 " + Int(st, "clearedFloors") + " / " + totalFloors, OverlayColors.ChipBg, OverlayColors.Text);
        }

        if (!active)
        {
            string last = Str(st, "lastSummary");
            ui.Spacing();
            ui.TextWrapped(last.Length > 0 ? "上一局：" + last : "当前没有进行中的命运之塔挑战。点「开始挑战」在身旁生成通往第 1 层的入口传送门。", OverlayColors.Muted);
            string err = Str(st, "lastError");
            if (err.Length > 0) ui.TextWrapped("错误：" + err, OverlayColors.Bad);
            DrawChallengeRewards(ui, st);
            DrawChallengeStashStats(ui, st);
            return;
        }

        ui.Spacing();
        int wave = Int(st, "wave");
        int totalWaves = Int(st, "totalWaves", 5);
        int spawned = Int(st, "spawnedMonsters");
        int totalMonsters = Int(st, "totalMonsters", 201);
        int alive = Int(st, "objectiveRemaining");
        int remaining = Int(st, "remainingMonsters");
        if (Bool(st, "graceActive"))
        {
            ui.BadgeChip("无敌中 · 移动后取消", OverlayColors.ChipOkBg, OverlayColors.Ok);
            ui.SameLine(0f, 6f);
        }
        ui.BadgeChip("波次 " + wave + " / " + totalWaves, OverlayColors.ChipBg, OverlayColors.Text);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("已生成 " + spawned + " / " + totalMonsters, OverlayColors.ChipBg, OverlayColors.Text);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("存活怪物 " + alive, OverlayColors.ChipBg, OverlayColors.Text);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("总共剩余 " + remaining, OverlayColors.ChipBg, OverlayColors.Text);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("增援小怪 " + Int(st, "minions"), OverlayColors.ChipBg, OverlayColors.Text);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("击杀 " + Long(st, "kills"), OverlayColors.ChipBg, OverlayColors.Text);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("用时 " + TimeSpan.FromSeconds(Math.Max(0, Dbl(st, "elapsedSeconds"))).ToString(@"mm\:ss"), OverlayColors.ChipBg, OverlayColors.Text);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("评分 " + Long(st, "score"), OverlayColors.ChipBg, OverlayColors.Gold);
        string bossName = Str(st, "bossName");
        int bossTotal = Int(st, "bossTotal");
        if (bossTotal > 0)
        {
            ui.SameLine(0f, 6f);
            ui.BadgeChip($"Boss {Int(st, "bossesSpawned")} / {bossTotal}", OverlayColors.ChipBg, OverlayColors.Gold);
        }
        if (Bool(st, "bossSpawned") && bossName.Length > 0)
        {
            ui.SameLine(0f, 6f);
            ui.BadgeChip((Bool(st, "bossAlive") ? "Boss 存活：" : "Boss 已击杀：") + bossName, OverlayColors.ChipBg, OverlayColors.Gold);
        }
        string diffLabel = Str(st, "difficultyLabel");
        if (diffLabel.Length > 0)
        {
            ui.Spacing();
            ui.TextWrapped(diffLabel, OverlayColors.Accent);
        }

        string areaName = Str(st, "areaName");
        string areaId = Str(st, "areaId");
        string mapName = Str(st, "mapName");
        string mapAreaId = Str(st, "mapAreaId");
        if (areaName.Length > 0 || areaId.Length > 0)
        {
            ui.Spacing();
            string line = "场地：" + (areaName.Length > 0 ? areaName : areaId) + (areaId.Length > 0 ? $" ({areaId})" : "");
            if (mapName.Length > 0 || mapAreaId.Length > 0)
                line += " · 对应地图：" + (mapName.Length > 0 ? mapName : mapAreaId) + (mapAreaId.Length > 0 ? $" ({mapAreaId})" : "");
            ui.TextWrapped(line, OverlayColors.Muted);
        }

        double nextWave = Dbl(st, "nextWaveSeconds", -1);
        double nextMinion = Dbl(st, "nextMinionSeconds", -1);
        if (nextWave >= 0 || nextMinion >= 0)
        {
            var parts = new List<string>(2);
            if (nextWave >= 0) parts.Add($"下一波 {nextWave:0} 秒后");
            if (nextMinion >= 0) parts.Add($"小怪增援 {nextMinion:0} 秒后");
            if (parts.Count > 0) ui.TextWrapped(string.Join(" · ", parts), OverlayColors.Muted);
        }
        long cacheSweeps = Long(st, "cacheSweeps");
        long cacheInstances = Long(st, "cacheCleanedInstances");
        long cacheLevels = Long(st, "cacheCleanedLevels");
        if (cacheSweeps > 0 || cacheInstances > 0 || cacheLevels > 0)
            ui.TextWrapped("挑战缓存已清理：" + cacheInstances + " 个实例，" + cacheLevels + " 个关卡缓存", OverlayColors.Muted);

        string note = Str(st, "lastNote");
        if (note.Length > 0)
        {
            ui.Spacing();
            ui.TextWrapped(note, OverlayColors.Text);
        }
        string error = Str(st, "lastError");
        if (error.Length > 0) ui.TextWrapped("错误：" + error, OverlayColors.Bad);
        DrawChallengeRewards(ui, st);
        DrawChallengeStashStats(ui, st);
    }
}
