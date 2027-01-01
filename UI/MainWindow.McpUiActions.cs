using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.Services.Licensing;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private CanvasMcpUiActionService _mcpUiActions;
        private CanvasMcpUiActionService McpUiActions => _mcpUiActions ??= new(
            () => System.Windows.Application.Current?.Windows.Cast<System.Windows.Window>().Where(w => w is not CanvasMcpConnectionWindow).ToArray() ?? new[] { this },
            feature => _mainWindowServices.GetRequired<IFeatureGate>().Check(feature),
            () => new { view = _currentViewMode.ToString(), mediaId = _currentImageId, projectId = _currentTextProject?.Id, slideId = _currentSlide?.Id,
                lyricsKind = _lyricsEntryKind.ToString(), lyricsId = _lyricsEntryId, projectionLocked = _isProjectionLocked, projectionActive = _projectionManager?.IsProjectionActive == true },
            () => CheckCanvasMcpAccountAccess().IsAllowed && _yongmuMcpRegistry?.IsEnabled("ui-actions") == true,
            () => _yongmuMcpRegistry == null ? null : CanvasMcpSlideCapabilityCatalog.Summary(_yongmuMcpRegistry),
            () => { var access = CheckCanvasMcpAccountAccess(); return access.IsAllowed ? access.SessionId : null; },
            module => _yongmuMcpRegistry?.IsEnabled(module) == true);
        private Task<CanvasMcpToolResponse> ExecuteMcpUiActionsAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            _yongmuMcpRegistry.RequireCallAccess(call, ct);
            object result = call.Tool switch
            {
                "get_function_catalog" => McpUiActions.Declarations(call.Arguments), "get_function_coverage" => McpUiActions.Coverage(),
                "list_app_windows" => McpUiActions.Windows(), "get_ui_actions" => McpUiActions.Actions(call.Arguments),
                "get_ui_control" => McpUiActions.Control(CanvasMcpArguments.GetRequiredString(call.Arguments, "id")),
                "invoke_ui_action" => McpUiActions.Queue(call.Arguments, false, call.LifetimeCancellation, call.SessionId, () => _yongmuMcpRegistry.RequireCallAccess(call, call.LifetimeCancellation)),
                "set_ui_value" => McpUiActions.Queue(call.Arguments, true, call.LifetimeCancellation, call.SessionId, () => _yongmuMcpRegistry.RequireCallAccess(call, call.LifetimeCancellation)),
                "get_ui_operation" => McpUiActions.GetOperation(CanvasMcpArguments.GetRequiredString(call.Arguments, "operationId")),
                _ => throw new ArgumentException("未知界面操作。")
            };
            return Task.FromResult(CanvasMcpToolResponse.Success(call.Tool, call.Tool is "invoke_ui_action" or "set_ui_value" ? "已排队原界面操作，等待业务结果核验" : "已读取程序功能状态", result));
        }
    }
}
