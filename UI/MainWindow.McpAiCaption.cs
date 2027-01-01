using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.Services.LiveCaption;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private object BuildMcpAiPanelState() => new
        {
            visible = _aiAssistantPanelWindow?.IsVisible == true, activeSession = _aiSermonCoordinator?.HasActiveSession == true,
            pendingProjectId = _pendingAiSermonProjectRequest?.ProjectId, receiveAsr = _aiSermonReceiveAsr,
            outputMode = _aiSermonOutputMode, sessionEnding = _aiSessionEnding
        };
        private async Task<CanvasMcpToolResponse> ExecuteMcpAiPanelAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (call.Tool == "get_ai_panel_state") return CanvasMcpToolResponse.Success(call.Tool, "已读取AI面板状态", McpSnapshot(BuildMcpAiPanelState()));
            CanvasMcpActionArguments.CheckState(call.Arguments, BuildMcpAiPanelState()); CanvasMcpActionArguments.Confirm(call.Arguments);
            if (call.Tool == "open_ai_panel")
            {
                OpenAiSubtitlePanel(); return McpApplied(call.Tool, _aiAssistantPanelWindow?.IsVisible == true, BuildMcpAiPanelState(), "AI面板已打开");
            }
            if (call.Tool != "set_ai_project_context") throw new ArgumentException("未知AI面板操作。");
            if (_aiSermonCoordinator?.HasActiveSession == true)
                return CanvasMcpToolResponse.Failure(call.Tool, "当前已有AI会话，请在面板中结束会话后再设置项目。", "active_ai_session", McpSnapshot(BuildMcpAiPanelState()));
            int id = CanvasMcpArguments.GetRequiredInt32(call.Arguments, "projectId");
            var project = await _textProjectService.LoadProjectAsync(id); ct.ThrowIfCancellationRequested();
            CanvasMcpActionArguments.CheckState(call.Arguments, BuildMcpAiPanelState());
            RequireMcpCurrentFeatures(ImageColorChanger.Services.Licensing.PremiumFeature.AiPanel, ImageColorChanger.Services.Licensing.PremiumFeature.Slides);
            await SetTextProjectAsAiSermonContextAsync(new ProjectTreeItem { Id = project.Id, Name = project.Name, Type = TreeItemType.TextProject });
            return McpApplied(call.Tool, _pendingAiSermonProjectRequest?.ProjectId == id, BuildMcpAiPanelState(), "项目主题已读取，等待用户选择传道人；尚未开始解读或计费");
        }

        private object BuildMcpCaptionStableState() => new
        {
            source = _liveCaptionCurrentSource.ToString(), running = _liveCaptionEngine?.IsRunning == true,
            realtimeEnabled = _configManager.LiveCaptionRealtimeEnabled, shortPhraseEnabled = _configManager.LiveCaptionShortPhraseEnabled,
            inputMethodEnabled = _configManager.LiveCaptionInputMethodEnabled, overlayVisible = _liveCaptionOverlayWindow?.IsVisible == true,
            ndiEnabled = _configManager.LiveCaptionNdiEnabled,
            style = new { fontSize = _configManager.LiveCaptionFontSize, letterSpacing = _configManager.LiveCaptionLetterSpacing, lineGap = _configManager.LiveCaptionLineGap }
        };
        private async Task<CanvasMcpToolResponse> ExecuteMcpCaptionAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            var args = call.Arguments; ct.ThrowIfCancellationRequested();
            if (call.Tool == "get_caption_state") return CanvasMcpToolResponse.Success(call.Tool, "已读取字幕状态", new
            { state = BuildMcpCaptionStableState(), stateSha256 = CanvasMcpActionArguments.Hash(BuildMcpCaptionStableState()),
                configured = _liveCaptionEngine?.IsConfigured == true, styleInputRanges = new { fontSize = new[] { 10, 100 }, letterSpacing = new[] { 0, 10 }, lineGapLevel = new[] { 0, 10 } } });
            CanvasMcpActionArguments.CheckState(args, BuildMcpCaptionStableState()); CanvasMcpActionArguments.Confirm(args);
            bool applied;
            if (call.Tool == "set_caption_enabled")
            {
                bool enabled = CanvasMcpActionArguments.Boolean(args, "enabled");
                if (enabled)
                {
                    var source = Enum.Parse<LiveCaptionAudioSource>(CanvasMcpActionArguments.Choice(args, "source", "Microphone", "SystemLoopback"));
                    if (_liveCaptionToggleInProgress || _liveCaptionStopInProgress || _liveCaptionReconfigInProgress) throw new InvalidOperationException("字幕正在切换或配置，请稍后重试。");
                    await StartLiveCaptionAsync(source); applied = _liveCaptionEngine?.IsRunning == true || _configManager.LiveCaptionInputMethodEnabled && IsLiveCaptionInputMethodActive();
                }
                else { StopLiveCaption(); applied = _liveCaptionEngine?.IsRunning != true && _liveCaptionOverlayWindow?.IsVisible != true; }
            }
            else if (call.Tool == "set_caption_ndi")
            {
                bool enabled = CanvasMcpActionArguments.Boolean(args, "enabled"); SetLiveCaptionNdiEnabled(enabled); applied = _configManager.LiveCaptionNdiEnabled == enabled;
            }
            else if (call.Tool == "set_caption_style")
            {
                double size = McpHas(args, "fontSize") ? CanvasMcpActionArguments.Number(args, "fontSize", 10, 100) : _configManager.LiveCaptionFontSize;
                double spacing = McpHas(args, "letterSpacing") ? CanvasMcpActionArguments.Number(args, "letterSpacing", 0, 10) : _configManager.LiveCaptionLetterSpacing;
                double? line = McpHas(args, "lineGap") ? CanvasMcpActionArguments.Number(args, "lineGap", 0, 10) : null;
                if (McpHas(args, "fontSize")) SetLiveCaptionFontSize(size); if (McpHas(args, "letterSpacing")) SetLiveCaptionLetterSpacing(spacing);
                if (line.HasValue) SetLiveCaptionLineGap(line.Value); applied = true;
            }
            else throw new ArgumentException("未知字幕操作。");
            return McpApplied(call.Tool, applied, BuildMcpCaptionStableState(), "字幕操作已应用");
        }
    }
}
