using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.Services;
using ImageColorChanger.Services.Interfaces;
using ImageColorChanger.Services.Licensing;
using MenuItem = System.Windows.Controls.MenuItem;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private CanvasMcpAccessPolicy _canvasMcpAccessPolicy;
        private IAuthService _canvasMcpAuthService;
        private DispatcherTimer _canvasMcpAuthorizationTimer;
        private readonly List<WeakReference<MenuItem>> _canvasMcpMenus = new();
        private readonly List<CancellationTokenSource> _canvasMcpRetiredSessions = new();
        private CancellationTokenSource _canvasMcpSessionCancellation = new();
        private string _canvasMcpObservedSession;
        private volatile bool _canvasMcpAuthTransitionBlocked;
        private readonly object _canvasMcpSessionGate = new();

        private CanvasMcpAccessPolicy CanvasMcpAccessPolicy => _canvasMcpAccessPolicy ??= new CanvasMcpAccessPolicy(
            () =>
            {
                var auth = _mainWindowServices.GetRequired<IAuthService>();
                return auth.GetAuthenticationState();
            }, _mainWindowServices.GetRequired<ILicenseStore>(), _mainWindowServices.GetRequired<ISignedLicenseVerifier>());
        private CanvasMcpAccountAccess CheckCanvasMcpAccountAccess() => _canvasMcpAuthTransitionBlocked
            ? CanvasMcpAccountAccess.Closed("session_changed", "登录会话正在变化，请重新连接。") : CanvasMcpAccessPolicy.Check();
        private bool RequireCanvasMcpAccount()
        {
            var access = CheckCanvasMcpAccountAccess();
            if (access.IsAllowed) return true;
            _canvasMcpConnectionWindow?.ShowFeedback(access.UserMessage, true);
            ShowStatus(access.UserMessage);
            return false;
        }
        private void InitializeCanvasMcpAuthorization()
        {
            _canvasMcpAuthService = _mainWindowServices.GetRequired<IAuthService>();
            _ = CanvasMcpAccessPolicy;
            _canvasMcpAuthService.AuthenticationChanged += CanvasMcpAuthenticationChanged;
            _canvasMcpAuthorizationTimer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background,
                (_, _) => RefreshCanvasMcpAuthorization(false), Dispatcher);
            RefreshCanvasMcpAuthorization(false);
        }
        private void CanvasMcpAuthenticationChanged(object sender, AuthenticationChangedEventArgs args)
        {
            var current = CanvasMcpAccessPolicy.Check();
            if (!current.IsAllowed || current.SessionId != _canvasMcpObservedSession)
            {
                _canvasMcpAuthTransitionBlocked = true;
                lock (_canvasMcpSessionGate) _canvasMcpSessionCancellation.Cancel();
                _yongmuMcpHost?.Stop();
            }
            var identity = _canvasMcpAuthService.GetAuthenticationState();
            if (identity.IsAuthenticated)
            {
                try { _yongmuMcpHost?.BindAuthenticatedIdentity(_canvasMcpAuthService.GetAuthenticationState); }
                catch { _canvasMcpAuthTransitionBlocked = true; }
            }
            if (current.IsAllowed)
            {
                try { _yongmuMcpHost?.BindCurrentAccount(() => CanvasMcpAccessPolicy.Check()); }
                catch { _canvasMcpAuthTransitionBlocked = true; }
            }
            if (Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(new Action(() => RefreshCanvasMcpAuthorization(true)));
        }
        private void RefreshCanvasMcpAuthorization(bool refreshModules)
        {
            var access = CanvasMcpAccessPolicy.Check();
            var identity = _canvasMcpAuthService.GetAuthenticationState();
            if (identity.IsAuthenticated)
            {
                try { _yongmuMcpHost?.BindAuthenticatedIdentity(_canvasMcpAuthService.GetAuthenticationState); }
                catch { access = CanvasMcpAccountAccess.Closed("connection_binding_failed", "连接绑定更新失败，请重新启用 MCP。"); }
            }
            if (access.IsAllowed)
            {
                try { _yongmuMcpHost?.BindCurrentAccount(() => CanvasMcpAccessPolicy.Check()); }
                catch { access = CanvasMcpAccountAccess.Closed("connection_binding_failed", "连接绑定更新失败，请重新启用 MCP。"); }
            }
            bool changed = access.SessionId != _canvasMcpObservedSession;
            if (changed || !access.IsAllowed)
            {
                lock (_canvasMcpSessionGate) _canvasMcpSessionCancellation.Cancel();
                _yongmuMcpHost?.Stop();
                _yongmuMcpRegistry?.ClearSessionResults();
                _mcpUiActions = null;
                if (_canvasMcpObservedSession != null) _canvasMcpConnectionWindow?.Close();
                if (changed)
                {
                    lock (_canvasMcpSessionGate)
                    {
                        _canvasMcpRetiredSessions.Add(_canvasMcpSessionCancellation);
                        _canvasMcpSessionCancellation = new CancellationTokenSource();
                    }
                    // 后台草稿与撤回记录属于原账号会话，丢弃服务实例而不改数据库。
                    _canvasMcpSlides = null;
                }
                _canvasMcpObservedSession = access.IsAllowed ? access.SessionId : null;
            }
            _canvasMcpAuthTransitionBlocked = false;
            _canvasMcpMenus.RemoveAll(reference => !reference.TryGetTarget(out _));
            foreach (var reference in _canvasMcpMenus) if (reference.TryGetTarget(out var menu)) ApplyCanvasMcpMenuAccess(menu, access);
            if (refreshModules && access.IsAllowed) _canvasMcpConnectionWindow?.SetModules(_yongmuMcpRegistry.GetOptions());
            if (access.IsAllowed && !_yongmuMcpHost.IsRunning && (changed || refreshModules))
            {
                try
                {
                    if (_yongmuMcpHost.Preferences.EnabledOnStartup && _yongmuMcpHost.CanRestoreForCurrentAccount()) StartCanvasMcp();
                }
                catch { _mcpRestorePending = true; }
            }
        }
        private void ApplyCanvasMcpMenuAccess(MenuItem menu, CanvasMcpAccountAccess access)
        {
            menu.Visibility = _canvasMcpAuthService?.IsAuthenticated == true ? Visibility.Visible : Visibility.Collapsed;
            menu.IsEnabled = access.IsAllowed;
            menu.ToolTip = access.IsAllowed ? "连接本机 AI 客户端" : access.UserMessage;
        }
        private void ShutdownCanvasMcpAuthorization()
        {
            _canvasMcpAuthorizationTimer?.Stop();
            if (_canvasMcpAuthService != null) _canvasMcpAuthService.AuthenticationChanged -= CanvasMcpAuthenticationChanged;
            _canvasMcpAuthTransitionBlocked = true;
            _canvasMcpSessionCancellation.Cancel();
            foreach (var source in _canvasMcpRetiredSessions) source.Cancel();
            _canvasMcpConnectionWindow?.Close();
        }
    }
}
