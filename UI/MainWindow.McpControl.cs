using System;
using System.Net.Sockets;
using System.Linq;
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

        private string _mcpError;
        private bool _mcpRestorePending;

        private void InitializeCanvasMcpBridge()
        {
            _yongmuMcpRegistry = CreateYongMuMcpRegistry();
            _yongmuMcpHost = new YongMuMcpHost(ExecuteCanvasMcpToolAsync, _yongmuMcpRegistry.GetToolDefinitions);
            ContentRendered += RestoreCanvasMcp;
            Closed += (_, _) => ShutdownCanvasMcpBridge();
        }

        private void RestoreCanvasMcp(object sender, EventArgs e)
        {
            ContentRendered -= RestoreCanvasMcp;
            try
            {
                var preferences = _yongmuMcpHost.Preferences;
                _yongmuMcpRegistry.SetEnabledModules(preferences.EnabledModules);
                _canvasMcpConnectionWindow?.SetModules(_yongmuMcpRegistry.GetOptions());
                if (!preferences.EnabledOnStartup) return;
                _mcpRestorePending = true;
                StartCanvasMcp();
            }
            catch (Exception)
            {
                UpdateCanvasMcpState("读取 MCP 设置失败。请检查文件权限，或在“KEY 管理”中重置 KEY。", true);
            }
        }

        private void UpdateCanvasMcpState(string message, bool error = false)
        {
            _mcpError = error ? message : null;
            _canvasMcpConnectionWindow?.UpdateState(_yongmuMcpHost.IsRunning, _yongmuMcpHost.Endpoint, _mcpRestorePending);
            _canvasMcpConnectionWindow?.ShowFeedback(message, error);
            ShowStatus(message);
        }

        private void StartCanvasMcp()
        {
            try
            {
                _yongmuMcpHost.Start();
                _mcpRestorePending = false;
                UpdateCanvasMcpState("MCP 已启用。");
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                UpdateCanvasMcpState("MCP 端口已被占用。请关闭占用程序后重试，连接地址未更改。", true);
            }
            catch (Exception)
            {
                UpdateCanvasMcpState("MCP 启用失败。请检查端口和配置文件权限后重试。", true);
            }
        }

        private void DisableCanvasMcp()
        {
            try
            {
                _yongmuMcpHost.Disable();
                _mcpRestorePending = false;
                UpdateCanvasMcpState("MCP 已停用，KEY 已保留。");
            }
            catch (Exception)
            {
                _mcpRestorePending = true;
                UpdateCanvasMcpState("停用设置未保存，下次启动可能再次启用。请检查文件权限后重试。", true);
            }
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
                _yongmuMcpRegistry.SetEnabledModules(_yongmuMcpHost.Preferences.EnabledModules);
                _canvasMcpConnectionWindow?.SetModules(_yongmuMcpRegistry.GetOptions());
                _mcpRestorePending = false;
                UpdateCanvasMcpState("KEY 已重置。请回到“连接”重新启用，并更新 AI 客户端配置。");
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
            window.SetModules(_yongmuMcpRegistry.GetOptions());
            window.SaveModuleSelection = (id, enabled) =>
            {
                var next = _yongmuMcpRegistry.GetOptions().Where(o => o.Id == id ? enabled : o.Enabled).Select(o => o.Id).ToArray();
                try { _yongmuMcpHost.SaveModules(next); }
                catch (Exception)
                {
                    window.ShowFeedback("模块设置未保存。请检查文件权限后重试。", true);
                    return false;
                }
                _yongmuMcpRegistry.SetEnabledModules(next);
                window.ShowFeedback("模块设置已保存。已连接的 AI 客户端请刷新工具列表。");
                return true;
            };
            window.StartRequested += (_, _) => StartCanvasMcp();
            window.CopyRequested += (_, _) =>
            {
                if (_yongmuMcpHost?.IsRunning != true) return;
                try
                {
                    System.Windows.Clipboard.SetText(_yongmuMcpHost.CreateConnectionText());
                    window.ShowFeedback("已复制含 KEY 的配置，请粘贴到可信的本机 AI 客户端。");
                }
                catch (Exception ex) { window.ShowFeedback("复制失败，请重试：" + ex.Message, true); }
            };
            window.StopRequested += (_, _) => DisableCanvasMcp();
            window.ResetRequested += (_, _) => ResetCanvasMcpAccessToken();
            window.Closed += (_, _) => _canvasMcpConnectionWindow = null;
            window.UpdateState(_yongmuMcpHost.IsRunning, _yongmuMcpHost.Endpoint, _mcpRestorePending);
            if (_mcpError != null) window.ShowFeedback(_mcpError, true);
            window.Show();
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
