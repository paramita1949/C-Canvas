using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.Services.Ndi;
using ImageColorChanger.Services.Ndi.Audio;
using ImageColorChanger.Services.Projection.Output;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private object BuildMcpNdiState() => new
        {
            enabled = _configManager.ProjectionNdiEnabled, autoStart = _configManager.ProjectionNdiAutoStartEnabled,
            channels = Enum.GetValues<NdiChannel>().Select(channel => new { name = channel.ToString(), enabled = _ndiRouter?.IsChannelEnabled(channel) == true }).ToArray(),
            audio = new { enabled = _configManager.ProjectionNdiAudioEnabled, source = _configManager.ProjectionNdiAudioSourceMode,
                inputDeviceId = _configManager.ProjectionNdiAudioInputDeviceId, systemDeviceId = _configManager.ProjectionNdiAudioSystemDeviceId },
            watermark = new { text = _configManager.ProjectionNdiIdleFrameWatermarkText, position = _configManager.ProjectionNdiIdleFrameWatermarkPosition,
                fontFamily = _configManager.ProjectionNdiIdleFrameWatermarkFontFamily, fontSize = _configManager.ProjectionNdiIdleFrameWatermarkFontSize, opacity = _configManager.ProjectionNdiIdleFrameWatermarkOpacity },
            watermarkPositions = new[] { "LeftTop", "RightTop", "LeftBottom", "RightBottom", "Center" }
        };
        private Task<CanvasMcpToolResponse> ExecuteMcpNdiAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            var args = call.Arguments; ct.ThrowIfCancellationRequested();
            var audio = _mainWindowServices.GetRequired<INdiAudioCaptureService>();
            if (call.Tool == "get_ndi_state") return Task.FromResult(CanvasMcpToolResponse.Success(call.Tool, "已读取NDI状态", new
            { state = BuildMcpNdiState(), stateSha256 = CanvasMcpActionArguments.Hash(BuildMcpNdiState()), runtimeAvailable = ProjectionNdiRuntimeProbe.IsRuntimeAvailable(),
                connectionCount = GetTotalNdiConnectionCount(), audioRunning = audio.IsRunning, audio.LastError }));
            if (call.Tool == "list_ndi_audio_devices")
            {
                string source = CanvasMcpActionArguments.Choice(args, "source", "system", "input");
                return Task.FromResult(CanvasMcpToolResponse.Success(call.Tool, "已读取音频设备", new { source, devices = BuildNdiAudioDeviceOptions(audio, source) }));
            }
            CanvasMcpActionArguments.CheckState(args, BuildMcpNdiState()); CanvasMcpActionArguments.Confirm(args);
            bool applied;
            if (call.Tool == "set_ndi_enabled")
            {
                bool enabled = CanvasMcpActionArguments.Boolean(args, "enabled");
                if (enabled && !ProjectionNdiRuntimeProbe.IsRuntimeAvailable())
                    return Task.FromResult(CanvasMcpToolResponse.Failure(call.Tool, "NDI Runtime 尚未安装，请在程序中完成安装后重试。", "runtime_unavailable", McpSnapshot(BuildMcpNdiState())));
                SetNdiMasterEnabled(enabled); applied = _configManager.ProjectionNdiEnabled == enabled;
            }
            else if (call.Tool == "set_ndi_auto_start")
            {
                bool enabled = CanvasMcpActionArguments.Boolean(args, "enabled");
                _configManager.ProjectionNdiAutoStartEnabled = enabled; applied = _configManager.ProjectionNdiAutoStartEnabled == enabled;
            }
            else if (call.Tool == "set_ndi_channel")
            {
                var channel = Enum.Parse<NdiChannel>(CanvasMcpActionArguments.Choice(args, "channel", "Slide", "Transparent", "Watermark"));
                bool enabled = CanvasMcpActionArguments.Boolean(args, "enabled");
                if (_ndiRouter == null) throw new InvalidOperationException("NDI通道路由尚未就绪。");
                _ndiRouter.SetChannelEnabled(channel, enabled);
                if (enabled && _configManager.ProjectionNdiEnabled) _ndiTransportCoordinator?.PushTransparentIdleFrame(channel);
                if (channel == NdiChannel.Slide) ApplyNdiAudioConfiguration();
                applied = _ndiRouter.IsChannelEnabled(channel) == enabled;
            }
            else if (call.Tool == "set_ndi_audio")
            {
                bool enabled = CanvasMcpActionArguments.Boolean(args, "enabled");
                string source = CanvasMcpActionArguments.Choice(args, "source", "system", "input", "none");
                string device = McpHas(args, "deviceId") ? CanvasMcpActionArguments.Text(args, "deviceId", 500) : "";
                if (enabled && source == "none") throw new ArgumentException("启用音频时请选择系统声音或输入设备。");
                if (enabled && !_configManager.ProjectionNdiEnabled) throw new InvalidOperationException("请先启用NDI总开关再传输声音。");
                if (device.Length > 0 && !BuildNdiAudioDeviceOptions(audio, source).Any(d => string.Equals(d.Id, device, StringComparison.OrdinalIgnoreCase)))
                    throw new ArgumentException("所选设备已变化，请重新读取设备目录。");
                _configManager.ProjectionNdiAudioEnabled = enabled; _configManager.ProjectionNdiAudioSourceMode = source;
                if (source == "input") _configManager.ProjectionNdiAudioInputDeviceId = device;
                else if (source == "system") _configManager.ProjectionNdiAudioSystemDeviceId = device;
                ApplyNdiAudioConfiguration();
                applied = _configManager.ProjectionNdiAudioEnabled == enabled && string.IsNullOrWhiteSpace(audio.LastError) && (!enabled || audio.IsRunning);
            }
            else if (call.Tool == "set_ndi_watermark")
            {
                string text = McpHas(args, "text") ? CanvasMcpActionArguments.Text(args, "text", 200) : _configManager.ProjectionNdiIdleFrameWatermarkText;
                string position = McpHas(args, "position") ? CanvasMcpActionArguments.Choice(args, "position", "LeftTop", "RightTop", "LeftBottom", "RightBottom", "Center") : _configManager.ProjectionNdiIdleFrameWatermarkPosition;
                string font = McpHas(args, "fontFamily") ? CanvasMcpActionArguments.Text(args, "fontFamily", 200, false) : _configManager.ProjectionNdiIdleFrameWatermarkFontFamily;
                double size = McpHas(args, "fontSize") ? CanvasMcpActionArguments.Number(args, "fontSize", 10, 220) : _configManager.ProjectionNdiIdleFrameWatermarkFontSize;
                double opacity = McpHas(args, "opacity") ? CanvasMcpActionArguments.Number(args, "opacity", 0, 100) : _configManager.ProjectionNdiIdleFrameWatermarkOpacity;
                _configManager.ProjectionNdiIdleFrameWatermarkText = text; _configManager.ProjectionNdiIdleFrameWatermarkPosition = position;
                _configManager.ProjectionNdiIdleFrameWatermarkFontFamily = font; _configManager.ProjectionNdiIdleFrameWatermarkFontSize = size; _configManager.ProjectionNdiIdleFrameWatermarkOpacity = opacity;
                if (_configManager.ProjectionNdiEnabled) _ndiTransportCoordinator?.PushTransparentIdleFrame(NdiChannel.Watermark);
                applied = true;
            }
            else throw new ArgumentException("未知NDI操作。");
            return Task.FromResult(McpApplied(call.Tool, applied, BuildMcpNdiState(), "NDI设置已应用"));
        }
    }
}
