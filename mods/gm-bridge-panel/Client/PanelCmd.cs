using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

public sealed partial class GmBridgePanelMod
{
    string _cmdInput = "";
    string _cmdLast = "";
    uint _cmdLastColor;
    readonly List<string> _cmdHistory = [];

    // command reference (embedded from the gm-bridge 1.x command tab)
    static readonly string[] CmdCats = ["全部", .. CmdCatalog.Groups];
    int _cmdCatIdx;
    string _cmdQuery = "";
    int _cmdPick = -1;

    void RunCmd()
    {
        string cmd = _cmdInput.Trim();
        if (!cmd.StartsWith('/') || cmd.Length < 2)
        {
            Notify("指令需以 / 开头，例如 /help", OverlayColors.Warn);
            return;
        }
        if (!_online)
        {
            Notify("没有角色在线，无法执行指令。", OverlayColors.Bad);
            return;
        }
        _cmdHistory.Remove(cmd);
        _cmdHistory.Insert(0, cmd);
        if (_cmdHistory.Count > 30) _cmdHistory.RemoveAt(_cmdHistory.Count - 1);
        Post("/api/run_command", new { cmd }, el =>
        {
            if (IsOk(el))
            {
                _cmdLast = $"已提交：{Str(el, "ran")} · 是否被处理：{(Bool(el, "handled") ? "是" : "否")}（结果见游戏内聊天）";
                _cmdLastColor = OverlayColors.Ok;
                Notify("指令已发送，结果见游戏内聊天", OverlayColors.Ok);
            }
            else
            {
                _cmdLast = "失败：" + Err(el);
                _cmdLastColor = OverlayColors.Bad;
                Notify("指令失败：" + Err(el), OverlayColors.Bad);
            }
        });
    }

    List<int> FilterCmdRows()
    {
        string cat = _cmdCatIdx > 0 && _cmdCatIdx < CmdCats.Length ? CmdCats[_cmdCatIdx] : "";
        string q = _cmdQuery.Trim();
        var rows = new List<int>(CmdCatalog.All.Length);
        for (int i = 0; i < CmdCatalog.All.Length; i++)
        {
            CmdCatalog.Entry e = CmdCatalog.All[i];
            if (cat.Length > 0 && !string.Equals(e.Group, cat, StringComparison.Ordinal)) continue;
            if (q.Length > 0
                && !e.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !e.Command.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !e.Description.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !e.Group.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !e.Params.Contains(q, StringComparison.OrdinalIgnoreCase))
                continue;
            rows.Add(i);
        }
        return rows;
    }

    void DrawCmdPage(IOverlayDraw ui, IClientContext ctx)
    {
        float scale = LayoutScale(ui);
        ui.TextDisabled("执行 Gateway 指令（与服务端 gm-commands 同一套 / 命令）。指令的输出显示在游戏聊天框；每次执行前服务端会自动快照存档。");

        ui.Spacing();
        ui.Text("指令");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(480f * scale);
        OverlayInputTextResult r = ui.InputText("##cmd_input", ref _cmdInput, hint: "以 / 开头，例如 /help", maxLength: 512,
            flags: OverlayInputTextFlags.EnterReturnsTrue);
        ui.SameLine(0f, 8f);
        if (ui.Button("执行", 80f, 0f) || r.Submitted) RunCmd();
        ui.SameLine(0f, 8f);
        ui.TextDisabled("需要角色在线");

        ui.Spacing();
        ui.TextDisabled("常用：");
        foreach (string quick in new[] { "/help", "/commands", "/reload" })
        {
            ui.SameLine(0f, 6f);
            if (ui.SmallButton(quick + "##cmd_quick")) _cmdInput = quick;
        }

        if (_cmdLast.Length > 0)
        {
            ui.Spacing();
            ui.TextColored(_cmdLastColor, _cmdLast);
        }

        ui.Spacing();
        ui.SeparatorText($"指令参考（共 {CmdCatalog.All.Length} 条）");
        ui.TextDisabled("按分类浏览或搜索；选中左侧一条后，右侧显示用途、用法示例与参数说明，可一键填入输入框。");

        ui.Spacing();
        ui.Text("分类");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(160f * scale);
        ui.Combo("##cmd_cat", ref _cmdCatIdx, CmdCats);
        ui.SameLine(0f, 10f);
        ui.Text("搜索");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(280f * scale);
        ui.InputText("##cmd_query", ref _cmdQuery, hint: "指令名 / 中文名 / 用途（中文复制后点粘贴）", maxLength: 64);
        ui.SameLine(0f, 6f);
        PasteQueryButton(ui, ctx, "cmd_query", ref _cmdQuery, 64);

        List<int> rows = FilterCmdRows();
        ui.SameLine(0f, 10f);
        ui.TextDisabled($"{rows.Count} 条");

        ui.Spacing();
        float listW = Math.Clamp(380f * scale, 280f, 560f);
        float listH = 320f * scale;

        ui.BeginChild("##cmd_ref_list", listW, listH, OverlayChildFlags.Borders, OverlayWindowFlags.None);
        if (rows.Count == 0)
        {
            ui.TextDisabled("没有匹配的指令");
        }
        else
        {
            foreach (int idx in rows)
            {
                CmdCatalog.Entry e = CmdCatalog.All[idx];
                if (ui.Selectable($"{e.Title} · {e.Command}##cmd_ref_{idx}", _cmdPick == idx))
                    _cmdPick = idx;
            }
        }
        ui.EndChild();

        ui.SameLine(0f, 8f);

        ui.BeginChild("##cmd_ref_detail", 0f, listH, OverlayChildFlags.Borders, OverlayWindowFlags.None);
        if (_cmdPick >= 0 && _cmdPick < CmdCatalog.All.Length)
        {
            CmdCatalog.Entry e = CmdCatalog.All[_cmdPick];
            ui.TextColored(OverlayColors.Gold, e.Title);
            ui.SameLine(0f, 8f);
            ui.BadgeChip(e.Group, OverlayColors.ChipBg, OverlayColors.Accent);
            ui.SameLine(0f, 8f);
            ui.TextDisabled(e.Command);
            ui.Spacing();

            ui.TextDisabled("功能说明：");
            ui.TextWrapped(e.Description.Length > 0 ? e.Description : "（无说明）", null);
            ui.Spacing();

            ui.TextDisabled("用法示例：");
            ui.TextColored(OverlayColors.Accent, e.Usage.Length > 0 ? e.Usage : e.Command);
            if (e.Params.Length > 0)
            {
                ui.Spacing();
                ui.TextDisabled("参数：");
                ui.TextWrapped(e.Params, null);
            }
            ui.Spacing();
            if (ui.Button("填入输入框", 120f, 0f))
                _cmdInput = e.Usage.Length > 0 ? e.Usage : e.Command;
            ui.SameLine(0f, 8f);
            if (ui.Button("仅填指令名", 110f, 0f))
                _cmdInput = e.Command;
            ui.SameLine(0f, 8f);
            if (ui.Button("填入并执行", 110f, 0f))
            {
                _cmdInput = e.Usage.Length > 0 ? e.Usage : e.Command;
                RunCmd();
            }
        }
        else
        {
            ui.TextDisabled("在左侧选择一条指令，这里显示用途、用法与参数说明。");
        }
        ui.EndChild();

        ui.Spacing();
        ui.SeparatorText("历史指令");
        if (_cmdHistory.Count == 0)
        {
            ui.TextDisabled("（还没有执行过指令）");
            return;
        }
        for (int i = 0; i < _cmdHistory.Count; i++)
        {
            string cmd = _cmdHistory[i];
            if (ui.Selectable($"{cmd}##cmd_hist_{i}", false)) _cmdInput = cmd;
        }
    }
}
