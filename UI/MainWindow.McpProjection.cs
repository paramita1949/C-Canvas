using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.Services.Licensing;
using ImageColorChanger.Managers;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private object BuildMcpProjectionState() => new
        {
            active = _projectionManager?.IsProjectionActive == true, locked = _isProjectionLocked,
            lockedProjectId = _lockedProjectionProjectId, lockedSlideId = _lockedProjectionSlideId,
            view = _currentViewMode.ToString(), projectId = _currentTextProject?.Id, slideId = _currentSlide?.Id,
            currentMediaId = _currentImageId, bibleActive = _isBibleMode, lyricsActive = _isLyricsMode,
            screenIndex = ScreenSelector.SelectedIndex, screenNames = ScreenSelector.Items.Cast<object>().Select(s => s.ToString()).ToArray()
        };
        private Task<CanvasMcpToolResponse> ExecuteMcpProjectionAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (call.Tool == "list_projection_screens")
                return Task.FromResult(CanvasMcpToolResponse.Success(call.Tool, "已读取投影显示器",
                    _projectionManager.GetMonitorInfo().Select((screen, index) => new { index, name = screen.Name,
                        isPrimary = screen.IsPrimary, width = screen.Width, height = screen.Height, selected = index == ScreenSelector.SelectedIndex }).ToArray()));
            if (call.Tool == "get_projection_state")
            {
                var size = _projectionManager?.GetCurrentProjectionSize();
                return Task.FromResult(CanvasMcpToolResponse.Success(call.Tool, "已读取投影状态", new
                { state = BuildMcpProjectionState(), stateSha256 = CanvasMcpActionArguments.Hash(BuildMcpProjectionState()),
                    accountProjectionAllowed = _authService?.CanUseProjection() == true, width = size?.width, height = size?.height }));
            }
            CanvasMcpActionArguments.Confirm(call.Arguments); CanvasMcpActionArguments.CheckState(call.Arguments, BuildMcpProjectionState());
            bool applied;
            if (call.Tool == "set_projection_enabled")
            {
                bool enabled = CanvasMcpActionArguments.Boolean(call.Arguments, "enabled");
                if (enabled && _authService?.CanUseProjection() != true)
                    return Task.FromResult(CanvasMcpToolResponse.Failure(call.Tool, "当前账号投影权限尚未激活，请在程序中登录或刷新授权。", "projection_authorization_required", McpSnapshot(BuildMcpProjectionState())));
                if (enabled && TextEditorPanel.Visibility == Visibility.Visible && !IsPremiumFeatureAllowed(PremiumFeature.Slides) ||
                    enabled && _isLyricsMode && !IsPremiumFeatureAllowed(PremiumFeature.Lyrics))
                    return Task.FromResult(CanvasMcpToolResponse.Failure(call.Tool, "当前显示模块的功能权限尚未激活。", "feature_unavailable"));
                applied = ApplyProjectionEnabled(enabled);
            }
            else if (call.Tool == "set_projection_screen")
            {
                if (_projectionManager?.IsProjectionActive == true) throw new InvalidOperationException("请先停用投影再更换目标显示器。");
                int index = CanvasMcpActionArguments.OptionalInt(call.Arguments, "screenIndex", -1, 0, ScreenSelector.Items.Count - 1);
                var monitors = _projectionManager.GetMonitorInfo();
                if (index >= monitors.Count || monitors[index].IsPrimary) throw new ArgumentException("请选择有效的非主显示器。");
                ScreenSelector.SelectedIndex = index; applied = ScreenSelector.SelectedIndex == index;
            }
            else if (call.Tool == "set_projection_lock")
            {
                bool locked = CanvasMcpActionArguments.Boolean(call.Arguments, "locked");
                if (_currentSlide == null || TextEditorPanel.Visibility != Visibility.Visible) throw new InvalidOperationException("当前未打开幻灯片编辑器。");
                if (_isProjectionLocked != locked) BtnLockProjection_Click(BtnLockProjection, new RoutedEventArgs());
                applied = _isProjectionLocked == locked;
            }
            else throw new ArgumentException("未知投影操作。");
            return Task.FromResult(McpApplied(call.Tool, applied, BuildMcpProjectionState(), "投影状态已更新"));
        }
    }
}
