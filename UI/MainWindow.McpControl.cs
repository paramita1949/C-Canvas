using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.Utils;
using MenuItem = System.Windows.Controls.MenuItem;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private YongMuMcpHost _yongmuMcpHost;
        private YongMuMcpToolRegistry _yongmuMcpRegistry;
        private readonly SemaphoreSlim _canvasMcpToolGate = new(1, 1);
        private CanvasMcpConnectionWindow _canvasMcpConnectionWindow;

        private void InitializeCanvasMcpBridge()
        {
            // 统一接口不随启动开启；模块注册一次，之后协议与界面均复用同一目录。
            _yongmuMcpRegistry = CreateYongMuMcpRegistry();
            _yongmuMcpHost = new YongMuMcpHost(ExecuteCanvasMcpToolAsync, _yongmuMcpRegistry.GetToolDefinitions);
            Closed += (_, _) => ShutdownCanvasMcpBridge();
        }

        private MenuItem BuildCanvasMcpMenuItem()
        {
            var menu = new MenuItem { Header = "MCP" };
            menu.Click += (_, _) => ShowCanvasMcpConnectionWindow();
            return menu;
        }

        private void ResetCanvasMcpAccessToken()
        {
            // 只由同一 MCP 窗口内的二次确认按钮触发，不再弹出独立确认窗口。
            try
            {
                _yongmuMcpHost.ResetAccessToken();
                _canvasMcpConnectionWindow?.UpdateState(false, null);
                _canvasMcpConnectionWindow?.ShowFeedback("KEY 已重置。请重新启用并更新 AI 的连接信息。");
                ShowStatus("MCP KEY 已重置，旧连接失效。");
            }
            catch (Exception ex)
            {
                _canvasMcpConnectionWindow?.ShowFeedback("未完成重置，请检查连接信息的保存权限后重试。", true);
                ShowStatus("KEY 未重置，请检查保存权限后重试。");
                StartupPerfLogger.Error("MainWindow.CanvasMcp.TokenResetFailed", ex);
            }
        }

        private void ShowCanvasMcpConnectionWindow()
        {
            if (_canvasMcpConnectionWindow != null) { _canvasMcpConnectionWindow.Activate(); return; }
            var window = new CanvasMcpConnectionWindow { Owner = this };
            _canvasMcpConnectionWindow = window;
            void Refresh()
            {
                window.UpdateState(_yongmuMcpHost?.IsRunning == true, _yongmuMcpHost?.Endpoint);
            }
            string networkError = null;
            try { window.SetAddresses(CanvasMcpServerOptions.GetLanAddresses()); }
            catch (Exception ex) { networkError = "读取网卡失败，请检查网络后重新打开窗口：" + ex.Message; }
            try
            {
                var saved = _yongmuMcpHost.LoadConnectionSettings();
                if (IPAddress.TryParse(saved.Address, out var address)) window.SelectAddress(address);
            }
            catch { networkError ??= "无法读取连接信息。请检查保存权限，或在“KEY 管理”中重置 KEY。"; }
            window.StartRequested += (_, _) =>
            {
                try
                {
                    _yongmuMcpHost.Start(window.SelectedAddress);
                    networkError = null;
                    ShowStatus("MCP 已启用，可复制连接信息。"); Refresh();
                }
                catch (Exception ex) { Refresh(); window.ShowFeedback("启用失败，请检查网络或保存权限：" + ex.Message, true); }
            };
            window.CopyRequested += (_, _) =>
            {
                if (_yongmuMcpHost?.IsRunning != true) { Refresh(); return; }
                try
                {
                    System.Windows.Clipboard.SetText(_yongmuMcpHost.CreateConnectionText());
                    window.ShowFeedback("已复制，请发送给可信 AI 助手。");
                }
                catch (Exception ex) { window.ShowFeedback("复制失败，请重试：" + ex.Message, true); }
            };
            window.StopRequested += (_, _) => { ShutdownCanvasMcpBridge(); Refresh(); ShowStatus("MCP 已停用，KEY 已保留。"); };
            window.ResetRequested += (_, _) => ResetCanvasMcpAccessToken();
            // 服务停用后也刷新这个窗口，避免残留“已启用”的显示。
            window.Activated += (_, _) =>
            {
                Refresh();
                if (networkError != null) window.ShowFeedback(networkError, true);
            };
            window.Closed += (_, _) => _canvasMcpConnectionWindow = null;
            Refresh(); window.Show();
        }

        private void ShutdownCanvasMcpBridge()
        {
            try
            {
                _yongmuMcpHost?.Stop();
            }
            catch
            {
            }
        }

        private async Task<CanvasMcpToolResponse> ExecuteCanvasMcpToolAsync(
            CanvasMcpToolCall call,
            CancellationToken cancellationToken)
        {
            await _canvasMcpToolGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Dispatcher.CheckAccess())
                    return await ExecuteCanvasMcpToolOnUiThreadAsync(call, cancellationToken);
                var operation = Dispatcher.InvokeAsync(() => ExecuteCanvasMcpToolOnUiThreadAsync(call, cancellationToken),
                    System.Windows.Threading.DispatcherPriority.Normal, cancellationToken);
                return await await operation.Task.ConfigureAwait(false);
            }
            finally { _canvasMcpToolGate.Release(); }
        }

        private async Task<CanvasMcpToolResponse> ExecuteCanvasMcpToolOnUiThreadAsync(
            CanvasMcpToolCall call,
            CancellationToken cancellationToken)
        {
            return await _yongmuMcpRegistry.ExecuteAsync(call, cancellationToken);
        }

    }
}
