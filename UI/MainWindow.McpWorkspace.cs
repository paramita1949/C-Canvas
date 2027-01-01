using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.Services.Licensing;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private IYongMuMcpModule CreateWorkspaceMcpModule(string name, IReadOnlyList<CanvasMcpToolDefinition> definitions,
            Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>> execute, PremiumFeature? feature = null)
            => new YongMuMcpModule(name, definitions, definitions.ToDictionary(d => d.Name, _ => execute), feature);

        private static bool McpHas(JsonElement args, string name) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out _);
        private static object McpSnapshot(object state) => new { state, stateSha256 = CanvasMcpActionArguments.Hash(state) };
        private void RequireMcpCurrentFeatures(params PremiumFeature[] features)
        {
            var gate = _mainWindowServices.GetRequired<IFeatureGate>();
            foreach (var feature in features)
            {
                var access = gate.Check(feature);
                if (!access.IsAllowed) throw new InvalidOperationException(access.UserMessage);
            }
        }
        private static CanvasMcpToolResponse McpApplied(string tool, bool applied, object state, string message)
            => applied ? CanvasMcpToolResponse.Success(tool, message, new { applied, state, stateSha256 = CanvasMcpActionArguments.Hash(state) })
                : CanvasMcpToolResponse.Failure(tool, "操作尚未达到目标状态，请核对当前结果。", "action_incomplete",
                    new { applied, state, stateSha256 = CanvasMcpActionArguments.Hash(state) });

        private void CheckMcpScreenChange(JsonElement args, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested(); CanvasMcpActionArguments.Confirm(args);
            if (_isProjectionLocked || _isSwitchingSlide) throw new InvalidOperationException("当前画面正在锁定或切换，请结束后重试。");
            if (_textBoxes.Any(box => box.IsInEditMode) || BtnSaveTextProject?.Background is SolidColorBrush brush && brush.Color == Colors.LightGreen)
                throw new InvalidOperationException("本地幻灯片正在编辑或有未保存内容，请先保存。");
            if (_isLyricsMode && (IsLyricsImeCompositionActive() || _isLoadingLyricsProject))
                throw new InvalidOperationException("本地歌词正在输入或加载，请结束后重试。");
        }
    }
}
