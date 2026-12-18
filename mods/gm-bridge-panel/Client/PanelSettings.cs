using System.Text.Json;
using LocalExile.Client.Sdk;
using LocalExile.Client.Sdk.Engine;

namespace LocalExile.Mods.GmBridgePanel;

public sealed partial class GmBridgePanelMod
{
    int _portDraft = 6125;

    void DrawSettingsPage(IOverlayDraw ui, IClientContext ctx)
    {
        float scale = Math.Max(0.7f, ui.Scale);

        ui.SeparatorText("界面外观");
        ui.Spacing();
        ui.Text("界面透明度");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(200f * scale);
        int pct = _opacityPct;
        if (ui.SliderInt("##set_opacity", ref pct, 25, 100, "%d%%"))
        {
            _opacityPct = Math.Clamp(pct, 25, 100);
            _opacityDirty = true;
        }
        if (_opacityDirty && !ui.IsItemActive())
        {
            _opacityDirty = false;
            SavePanelSettings();
        }
        ui.SameLine(0f, 10f);
        ui.TextDisabled("只影响面板背景与标题栏，文字保持不透明（25%–100%）");

        ui.Spacing();
        ui.SeparatorText("快捷键");
        ui.Spacing();
        ui.Text("显示 / 隐藏面板");
        ui.SameLine(0f, 10f);
        ui.BadgeChip(CurrentToggleBindingText(ctx), OverlayColors.ChipBg, OverlayColors.Accent);
        ui.SameLine(0f, 10f);
        if (!_capturingKey)
        {
            if (ui.Button("修改快捷键", 0f, 0f))
            {
                _capturingKey = true;
                Notify("请按下新的快捷键…（Esc 取消）", OverlayColors.Warn);
            }
            ui.SameLine(0f, 8f);
            if (ui.Button("恢复默认 F8", 0f, 0f)) ResetToggleBinding(ctx);
        }
        else
        {
            ui.TextColored(OverlayColors.Warn, "请按下新按键…（Esc 取消）");
            ui.SameLine(0f, 8f);
            if (ui.Button("取消##set_key_cancel", 0f, 0f)) _capturingKey = false;
        }
        ui.Spacing();
        ui.TextDisabled("默认 F8。点击「修改快捷键」后按下想要的按键即可，绑定由宿主保存到 Client/Mods/keybinds.json 并持久生效；原版 Overlay 的 Insert 仍可切换宿主 overlay。");

        ui.Spacing();
        ui.SeparatorText("连接设置");
        ui.Spacing();
        ui.Text("gm-bridge 服务端端口");
        ui.SameLine(0f, 8f);
        ui.SetNextItemWidth(120f * scale);
        int port = _portDraft;
        if (ui.InputInt("##set_port", ref port, 1)) _portDraft = Math.Clamp(port, 1024, 65535);
        ui.SameLine(0f, 8f);
        if (ui.Button("应用并重连", 0f, 0f))
        {
            _port = Math.Clamp(_portDraft, 1024, 65535);
            _api.SetBaseUrl($"http://127.0.0.1:{_port}");
            SavePanelSettings();
            _state = null;
            _connected = false;
            _online = false;
            _lastStatePollMs = 0;
            PollState(true);
            Notify($"已切换到 http://127.0.0.1:{_port}", OverlayColors.Ok);
        }
        ui.Spacing();
        ui.TextDisabled("默认 6125，与 gm-bridge 服务端 settings.json 的 port 保持一致");

        ui.Spacing();
        ui.SeparatorText("当前状态");
        ui.Text($"面板版本：{PanelVersion}（LECE 原生客户端模组 gm-bridge-panel）");
        ui.Text($"服务端地址：{_api.BaseUrl}");
        ui.Text($"服务端版本：{(_serverVersion.Length > 0 ? _serverVersion : "未知")}");
        ui.Text($"连接状态：{(_connected ? "已连接" : "未连接" + (_connError.Length > 0 ? "（" + _connError + "）" : ""))}");
        ui.Text($"写入开关：{(_allowEdits ? "开启" : "关闭（服务端 settings.json allowEdits=false）")}");
        ui.Text($"中文字体：{(_font.IsValid ? "已加载" : "未加载（使用默认字体，中文可能无法显示）")}");

        ui.Spacing();
        ui.SeparatorText("说明");
        ui.TextWrapped("本面板是 gm-bridge-panel 2.1.0 的游戏内客户端：只负责界面，所有读写都通过本机回环 HTTP 调 gm-bridge 1.24.0 服务端模组的 /api/* 接口（实时 DPS 使用 /api/dps）。旧版网页界面仍可在浏览器打开使用。");
        ui.Spacing();
        ui.TextWrapped("使用方式：在角色选择界面或游戏内按 F8（可在此页修改，或按原版 Overlay 的 Insert）显示/隐藏本面板。旧版网页仍可在浏览器打开 http://127.0.0.1:6125/ 使用。");
        ui.Spacing();
        ui.TextDisabled("数据目录：" + (ctx.ModDataDirectory ?? ""));
        ui.TextDisabled("设置文件：" + _settingsPath);
        ui.Spacing();
        if (ui.Button("立即刷新状态", 0f, 0f)) PollState(true);
    }
}
