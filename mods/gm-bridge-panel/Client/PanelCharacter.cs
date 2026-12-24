using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

public sealed partial class GmBridgePanelMod
{
    JsonElement? _character;
    string _charName = "";
    bool _lvlDirty, _refundDirty, _passiveDirty, _atlasDirty;
    int _lvlDraft = 1, _refundDraft, _passiveDraft, _atlasDraft, _goldDelta;
    bool _resetArm;
    long _resetArmAt;
    readonly Dictionary<string, int> _statDraft = new(StringComparer.Ordinal);
    readonly HashSet<string> _statDirty = new(StringComparer.Ordinal);
    JsonElement? _snapshots;
    bool _snapshotsInFlight;

    void OnStateApplied(JsonElement state)
    {
        JsonElement? ch = Prop(state, "character");
        _character = ch;
        if (ch is { } c)
        {
            string name = Str(c, "name");
            if (!string.Equals(name, _charName, StringComparison.Ordinal))
            {
                _charName = name;
                _lvlDirty = _refundDirty = _passiveDirty = _atlasDirty = false;
                _resetArm = false;
                _equipLoaded = false;
                _equipSlots = null;
                _hasDraft = false;
                _equipItemId = 0;
                _equipSlotKey = "";
                _showModPicker = false;
                _modCatalog = null;
                _modCatalogBase = "";
                _baseResults = null;
                _bagLoaded = false;
                _bagRows = null;
                _bagTotal = 0;
                _ascLoaded = false;
                _asc = null;
                _hideoutLoaded = false;
                _hideout = null;
            }
            if (!_lvlDirty) _lvlDraft = Int(c, "level", 1);
            if (!_refundDirty) _refundDraft = Int(c, "refundPoints");
            if (!_passiveDirty) _passiveDraft = Int(c, "extraPassivePoints");
            if (!_atlasDirty) _atlasDraft = Int(c, "atlasPassivePoints");
        }
        else
        {
            _charName = "";
        }
        if (_catalog is { } cat && cat.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement entry in cat.EnumerateArray())
            {
                string key = Str(entry, "key");
                if (key.Length == 0 || _statDirty.Contains(key)) continue;
                _statDraft[key] = Int(entry, "value");
            }
        }
    }

    void DrawCharPage(IOverlayDraw ui, IClientContext ctx)
    {
        if (!_online || _character is not { } ch)
        {
            ui.TextWrapped(_connected
                ? "当前没有角色在线：进入游戏角色后才能修改角色、装备与背包。"
                : "尚未连接 gm-bridge 服务端" + (_connError.Length > 0 ? "：" + _connError : "（请确认 gm-bridge 服务端模组已启用并运行）"), OverlayColors.Muted);
            ui.Spacing();
            if (ui.Button("重新连接 / 刷新", 170f, 0f)) PollState(true);
            ui.Spacing();
            DrawSnapshotSection(ui);
            return;
        }

        // summary chips
        ui.BadgeChip("角色 " + Str(ch, "name"), OverlayColors.ChipBg, OverlayColors.Text);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("等级 " + Int(ch, "level"), OverlayColors.ChipBg, OverlayColors.Gold);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("区域 " + (Str(ch, "area") is { Length: > 0 } area ? area : "—"), OverlayColors.ChipBg, OverlayColors.Text);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("金币 " + Long(ch, "gold").ToString("N0"), OverlayColors.ChipBg, OverlayColors.Gold);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("天赋点 " + Int(ch, "passives") + " / +" + Int(ch, "extraPassivePoints"), OverlayColors.ChipBg, OverlayColors.Text);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("异界点 " + Int(ch, "atlasPassivePoints"), OverlayColors.ChipBg, OverlayColors.Text);

        ui.Spacing();
        ui.BadgeChip("生命 " + Int(ch, "lifeCurrent") + " / " + Int(ch, "life"), OverlayColors.ChipBg, OverlayColors.Text);
        ui.SameLine(0f, 6f);
        ui.BadgeChip("魔力 " + Int(ch, "manaCurrent") + " / " + Int(ch, "mana"), OverlayColors.ChipBg, OverlayColors.Text);
        if (Prop(ch, "attributes") is { } attr)
        {
            ui.SameLine(0f, 6f);
            ui.BadgeChip($"力 {Int(attr, "strength")} · 敏 {Int(attr, "dexterity")} · 智 {Int(attr, "intelligence")}",
                OverlayColors.ChipBg, OverlayColors.Text);
        }

        ui.Spacing();
        if (!_allowEdits)
        {
            ui.TextColored(OverlayColors.Warn, "服务端已关闭写入（settings.json 的 allowEdits=false），以下按钮会被服务端拒绝。");
            ui.Spacing();
        }

        // ── level / gold / points ──
        ui.BeginCollapsingHeader("等级 / 金币 / 点数", OverlayTreeNodeFlags.DefaultOpen, null);
        ui.BeginTable("gbp_char_edits", 2, OverlayTableFlags.BordersInnerH | OverlayTableFlags.RowBg | OverlayTableFlags.SizingStretchProp, 0f, 0f);
        {
            ui.TableSetupColumn("项目", OverlayTableColumnFlags.WidthFixed, 110f);
            ui.TableSetupColumn("设置", OverlayTableColumnFlags.WidthStretch, 1f);
            ui.TableHeadersRow();

            // level
            ui.TableNextRow(0, 0);
            ui.TableNextColumn();
            ui.Text("等级");
            ui.TableNextColumn();
            int lvl = _lvlDraft;
            ui.SetNextItemWidth(128f * LayoutScale(ui));
            if (ui.InputInt("##char_level", ref lvl, 1))
            {
                _lvlDraft = Math.Clamp(lvl, 1, 100);
                _lvlDirty = true;
            }
            ui.SameLine(0f, 8f);
            if (ui.Button("设为该等级", 0f, 0f))
            {
                int value = _lvlDraft;
                Post("/api/level", new { value }, el =>
                {
                    if (IsOk(el))
                    {
                        _lvlDirty = false;
                        _lvlDraft = Int(el, "level", value);
                    }
                    Report(el, $"等级已设为 {Int(el, "level", value)}");
                });
            }

            // gold
            ui.TableNextRow(0, 0);
            ui.TableNextColumn();
            ui.Text("金币");
            ui.TableNextColumn();
            ui.SetNextItemWidth(128f * LayoutScale(ui));
            ui.InputInt("##char_gold", ref _goldDelta, 1000);
            ui.SameLine(0f, 8f);
            if (ui.Button("增减金币", 0f, 0f))
            {
                int delta = _goldDelta;
                Post("/api/gold", new { delta }, el => Report(el, IsOk(el) ? $"金币已变为 {Long(el, "gold"):N0}（本次 {Int(el, "delta"):+0;-0;0}）" : ""));
            }
            ui.SameLine(0f, 8f);
            ui.TextWrapped("正数加、负数减", OverlayColors.Muted);

            // refund
            ui.TableNextRow(0, 0);
            ui.TableNextColumn();
            ui.Text("重置点");
            ui.TableNextColumn();
            int refund = _refundDraft;
            ui.SetNextItemWidth(128f * LayoutScale(ui));
            if (ui.InputInt("##char_refund", ref refund, 1))
            {
                _refundDraft = Math.Max(0, refund);
                _refundDirty = true;
            }
            ui.SameLine(0f, 8f);
            if (ui.Button("设置重置点", 0f, 0f))
            {
                int value = _refundDraft;
                Post("/api/refund", new { value }, el =>
                {
                    if (IsOk(el)) _refundDirty = false;
                    Report(el, $"重置点已设为 {Int(el, "refundPoints", value)}");
                });
            }

            // extra passives
            ui.TableNextRow(0, 0);
            ui.TableNextColumn();
            ui.Text("额外天赋点");
            ui.TableNextColumn();
            int passive = _passiveDraft;
            ui.SetNextItemWidth(128f * LayoutScale(ui));
            if (ui.InputInt("##char_passive", ref passive, 1))
            {
                _passiveDraft = Math.Max(0, passive);
                _passiveDirty = true;
            }
            ui.SameLine(0f, 8f);
            if (ui.Button("设置额外天赋点", 0f, 0f))
            {
                int value = _passiveDraft;
                Post("/api/passive", new { value }, el =>
                {
                    if (IsOk(el)) _passiveDirty = false;
                    Report(el, $"额外天赋点已设为 {Int(el, "extraPassivePoints", value)}");
                });
            }

            // atlas passives
            ui.TableNextRow(0, 0);
            ui.TableNextColumn();
            ui.Text("异界天赋点");
            ui.TableNextColumn();
            int atlas = _atlasDraft;
            ui.SetNextItemWidth(128f * LayoutScale(ui));
            if (ui.InputInt("##char_atlas", ref atlas, 1))
            {
                _atlasDraft = Math.Max(0, atlas);
                _atlasDirty = true;
            }
            ui.SameLine(0f, 8f);
            if (ui.Button("设置异界点", 0f, 0f))
            {
                int value = _atlasDraft;
                Post("/api/atlas", new { value }, el =>
                {
                    if (IsOk(el)) _atlasDirty = false;
                    Report(el, $"异界天赋点已设为 {Int(el, "atlasPassivePoints", value)}");
                });
            }

            // reset character
            ui.TableNextRow(0, 0);
            ui.TableNextColumn();
            ui.Text("重置角色");
            ui.TableNextColumn();
            bool armed = _resetArm && Environment.TickCount64 - _resetArmAt < 5000;
            if (ui.Button(armed ? "再次点击确认重置角色" : "重置角色…", 0f, 0f))
            {
                if (!armed)
                {
                    _resetArm = true;
                    _resetArmAt = Environment.TickCount64;
                }
                else
                {
                    _resetArm = false;
                    Post("/api/reset", new { }, el =>
                    {
                        Report(el, "角色已重置");
                        PollState(true);
                    });
                }
            }
            ui.SameLine(0f, 8f);
            ui.TextWrapped("清空本页注入的等级/点数/属性等改动", OverlayColors.Muted);

            ui.EndTable();
        }
        ui.EndCollapsingHeader();

        ui.Spacing();

        // ── stat bonuses ──
        ui.BeginCollapsingHeader("属性加成", OverlayTreeNodeFlags.DefaultOpen, null);
        ui.TextWrapped("每项注入属性来源后重建面板数值（不是覆盖最终值）；0 表示不设置，范围见说明。", OverlayColors.Muted);
        ui.Spacing();
        if (_catalog is { } catalog && catalog.ValueKind == JsonValueKind.Array && catalog.GetArrayLength() > 0)
        {
            float scale = LayoutScale(ui);
            ui.BeginTable("gbp_stats", 5,
                OverlayTableFlags.BordersInnerH | OverlayTableFlags.RowBg | OverlayTableFlags.SizingStretchProp | OverlayTableFlags.ScrollY,
                0f, 320f * scale);
            {
                ui.TableSetupColumn("属性", OverlayTableColumnFlags.WidthFixed, 130f);
                ui.TableSetupColumn("当前", OverlayTableColumnFlags.WidthFixed, 70f);
                ui.TableSetupColumn("说明", OverlayTableColumnFlags.WidthStretch, 1f);
                ui.TableSetupColumn("设值", OverlayTableColumnFlags.WidthFixed, 140f * scale);
                ui.TableSetupColumn("操作", OverlayTableColumnFlags.WidthFixed, 150f * scale);
                ui.TableHeadersRow();

                foreach (JsonElement c in catalog.EnumerateArray())
                {
                    string key = Str(c, "key");
                    if (key.Length == 0) continue;
                    string label = Str(c, "label");
                    string note = Str(c, "note");
                    int min = Int(c, "min");
                    int max = Int(c, "max");
                    int value = Int(c, "value");
                    int step = max <= 100 ? 1 : max <= 1000 ? 5 : 100;
                    if (!_statDraft.TryGetValue(key, out int draft)) draft = value;

                    ui.TableNextRow(0, 0);

                    ui.TableNextColumn();
                    ui.TextColored(OverlayColors.Gold, label);

                    ui.TableNextColumn();
                    ui.Text(value != 0 ? value.ToString() : "—");

                    ui.TableNextColumn();
                    ui.TextWrapped($"{note}（{min}–{max}）", OverlayColors.Muted);

                    ui.TableNextColumn();
                    ui.SetNextItemWidth(128f * scale);
                    if (ui.InputInt("##stv_" + key, ref draft, step))
                    {
                        _statDraft[key] = draft;
                        _statDirty.Add(key);
                    }

                    ui.TableNextColumn();
                    if (ui.SmallButton("应用##st_" + key))
                    {
                        int wanted = _statDraft.TryGetValue(key, out int d) ? d : value;
                        Post("/api/stat", new { key, value = wanted }, el =>
                        {
                            if (IsOk(el))
                            {
                                _statDirty.Remove(key);
                                _statDraft[key] = Int(el, "value", wanted);
                            }
                            Report(el, IsOk(el) ? $"{Str(el, "label")} 已设为 {Int(el, "value")}（面板当前 {Int(el, "now")}）" : "");
                        });
                    }
                    ui.SameLine(0f, 6f);
                    if (ui.SmallButton("清零##st0_" + key))
                    {
                        Post("/api/stat", new { key, value = 0 }, el =>
                        {
                            if (IsOk(el))
                            {
                                _statDirty.Remove(key);
                                _statDraft[key] = 0;
                            }
                            Report(el, IsOk(el) ? $"{Str(el, "label")} 已清零" : "");
                        });
                    }
                }
                ui.EndTable();
            }
        }
        else
        {
            ui.TextWrapped("服务端尚未返回属性目录。", OverlayColors.Muted);
        }
        ui.EndCollapsingHeader();

        ui.Spacing();
        DrawSnapshotSection(ui);
    }

    void EnsureSnapshotsLoaded()
    {
        if (_snapshots is null && !_snapshotsInFlight) LoadSnapshots();
    }

    void LoadSnapshots()
    {
        if (_snapshotsInFlight) return;
        _snapshotsInFlight = true;
        Get("/api/snapshots", el =>
        {
            _snapshotsInFlight = false;
            if (IsOk(el)) _snapshots = Prop(el, "entries");
        });
    }

    void DrawSnapshotSection(IOverlayDraw ui)
    {
        EnsureSnapshotsLoaded();
        ui.BeginCollapsingHeader("存档快照", OverlayTreeNodeFlags.None, null);
        if (ui.Button("立即快照", 0f, 0f))
        {
            Post("/api/snapshot", new { }, el =>
            {
                Report(el, "已创建快照 " + Str(el, "stamp"));
                LoadSnapshots();
            });
        }
        ui.SameLine(0f, 8f);
        if (ui.Button("刷新列表", 0f, 0f)) LoadSnapshots();
        ui.SameLine(0f, 8f);
        ui.TextWrapped("写入前会自动快照；位置见服务端 data/gm-backups/", OverlayColors.Muted);

        if (_snapshots is { } arr && arr.ValueKind == JsonValueKind.Array)
        {
            int count = arr.GetArrayLength();
            if (count == 0)
            {
                ui.TextWrapped("（还没有快照）", OverlayColors.Muted);
            }
            else
            {
                foreach (JsonElement e in arr.EnumerateArray())
                {
                    string stamp = Str(e, "stamp");
                    string filesText = "? 个文件";
                    if (e.TryGetProperty("files", out JsonElement files))
                    {
                        if (files.ValueKind == JsonValueKind.Array) filesText = files.GetArrayLength() + " 个文件";
                        else if (files.TryGetInt64(out long fn)) filesText = fn + " 个文件";
                    }
                    ui.Text($"{stamp}   {filesText} · {Long(e, "bytes") / 1024} KB");
                    ui.SameLine(0f, 8f);
                    ui.PushId("snap_" + stamp);
                    if (ui.SmallButton("删除"))
                    {
                        Post("/api/snapshot/delete", new { stamp }, el =>
                        {
                            Report(el, "已删除快照 " + Str(el, "deleted"));
                            LoadSnapshots();
                        });
                    }
                    ui.PopId();
                }
            }
        }
        else
        {
            ui.TextWrapped("正在读取快照列表…", OverlayColors.Muted);
        }
        ui.EndCollapsingHeader();
    }
}
