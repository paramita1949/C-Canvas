using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>只管理连接 / KEY / 监听，不依赖 WPF、码谱或幻灯片。停止连接不会删除持久 KEY。</summary>
    public sealed class YongMuMcpHost : IDisposable
    {
        private readonly CanvasMcpConnectionStore _store;
        private readonly Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>> _execute;
        private readonly Func<IReadOnlyList<CanvasMcpToolDefinition>> _getTools;
        private readonly Func<CanvasMcpAccountAccess> _accountAccess;
        private readonly object _lifetimeGate = new();
        private string _ownerId, _sessionId;
        private CanvasMcpLocalServer _server;
        private string _accessToken;
        private CancellationTokenSource _connectionCancellation;

        public bool IsRunning => _server?.IsRunning == true;
        public int Port => _server?.Port ?? 0;
        public string Endpoint => _server?.Endpoint;
        public bool AccessTokenChangedForAccount { get; private set; }

        public YongMuMcpHost(Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>> execute,
            Func<IReadOnlyList<CanvasMcpToolDefinition>> getTools, CanvasMcpConnectionStore store = null, Func<CanvasMcpAccountAccess> accountAccess = null)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _getTools = getTools ?? throw new ArgumentNullException(nameof(getTools));
            _store = store ?? new CanvasMcpConnectionStore();
            _accountAccess = accountAccess;
        }
        private CanvasMcpAccountAccess CurrentAccount()
        {
            try { return _accountAccess?.Invoke() ?? CanvasMcpAccountAccess.Closed(); }
            catch { return CanvasMcpAccountAccess.Closed("authorization_unavailable", "账号权限检查未完成。"); }
        }
        private CanvasMcpAccountAccess RequireAccount()
        {
            var access = CurrentAccount();
            if (access?.IsAllowed != true || string.IsNullOrEmpty(access.OwnerId) || string.IsNullOrEmpty(access.SessionId))
                throw new UnauthorizedAccessException(access?.UserMessage ?? "请先登录后使用 MCP。");
            return access;
        }
        public bool IsAuthorizedSession()
        {
            var access = CurrentAccount();
            return access?.IsAllowed == true && access.OwnerId == _ownerId && access.SessionId == _sessionId && !string.IsNullOrEmpty(_sessionId);
        }
        public bool CanRestoreForCurrentAccount()
        {
            var access = CurrentAccount();
            return access?.IsAllowed == true && string.Equals(_store.LoadOrCreate().OwnerId, access.OwnerId, StringComparison.Ordinal);
        }
        internal void BindCurrentAccount(Func<CanvasMcpAccountAccess> readAccess)
        {
            lock (_lifetimeGate)
            {
                var access = readAccess();
                if (access?.IsAllowed != true) throw new UnauthorizedAccessException("当前账号未授权。");
                var binding = _store.BindAccount(access.OwnerId);
                if (binding.Changed) StopCore();
                AccessTokenChangedForAccount = binding.Changed;
            }
        }
        internal void BindAuthenticatedIdentity(Func<CanvasMcpAuthenticationState> readIdentity)
        {
            lock (_lifetimeGate)
            {
                var identity = readIdentity();
                if (identity?.IsAuthenticated == true && _store.BindAuthenticatedIdentity(identity.Username))
                { StopCore(); AccessTokenChangedForAccount = true; }
            }
        }

        public CanvasMcpConnectionSettings LoadConnectionSettings() { RequireAccount(); return _store.LoadOrCreate(); }
        public (bool EnabledOnStartup, string[] EnabledModules) Preferences => _store.Preferences;
        public void SaveModules(string[] modules) { RequireAccount(); _store.SaveModules(modules); }

        // 显式停用与退出程序不同：即使写入失败，也先关闭本次监听。
        public void Disable()
        {
            Stop();
            _store.DisableStartup();
        }

        public void Start()
        {
            lock (_lifetimeGate) StartCore();
        }
        private void StartCore()
        {
            var access = RequireAccount();
            if (IsRunning && IsAuthorizedSession()) return;
            StopCore();
            var binding = _store.BindAccount(access.OwnerId);
            var saved = binding.Settings;
            AccessTokenChangedForAccount = binding.Changed;
            _ownerId = access.OwnerId; _sessionId = access.SessionId;
            string ownerId = access.OwnerId, sessionId = access.SessionId;
            bool Authorized()
            {
                var current = CurrentAccount();
                return current?.IsAllowed == true && current.OwnerId == ownerId && current.SessionId == sessionId;
            }
            var connectionCancellation = new CancellationTokenSource();
            _connectionCancellation = connectionCancellation;
            int port = string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CANVAS_MCP_PORT"))
                ? saved.Port : CanvasMcpServerOptions.FromEnvironment().Port;
            var options = CanvasMcpServerOptions.CreateLocal(port, _store);
            CanvasMcpLocalServer server = null;
            try
            {
                server = new CanvasMcpLocalServer(async (call, ct) =>
                {
                    connectionCancellation.Token.ThrowIfCancellationRequested();
                    if (!Authorized()) return CanvasMcpToolResponse.Failure("mcp", "登录会话已变化，请重新连接。", "session_changed");
                    var frozen = new CanvasMcpToolCall(call.Tool, call.Arguments, sessionId, connectionCancellation.Token);
                    var result = await _execute(frozen, ct).ConfigureAwait(false);
                    connectionCancellation.Token.ThrowIfCancellationRequested();
                    return Authorized() ? result : CanvasMcpToolResponse.Failure("mcp", "登录会话已变化，本次结果已隔离。", "session_changed");
                }, options, () => Authorized() && !connectionCancellation.IsCancellationRequested ? _getTools() : Array.Empty<CanvasMcpToolDefinition>(),
                    () => Authorized() && !connectionCancellation.IsCancellationRequested);
                server.Start(); // 固定端口被占用时明确失败，不静默改用随机端口。
                if (!IsAuthorizedSession()) throw new UnauthorizedAccessException("登录会话已变化，请重新启用 MCP。");
                _store.RememberEndpoint(IPAddress.Loopback, server.Port, options.AccessToken);
                _server = server; _accessToken = options.AccessToken; server = null;
            }
            finally { if (server != null) { connectionCancellation.Cancel(); server.Dispose(); } }
        }

        public void ResetAccessToken()
        {
            lock (_lifetimeGate)
            {
                RequireAccount();
                _store.ResetAccessToken(); // 写入失败时保留当前连接与 KEY。
                StopCore();
            }
        }

        public string CreateConnectionText()
        {
            if (!IsRunning) throw new InvalidOperationException("请先开启 yongmu MCP。");
            if (!IsAuthorizedSession()) throw new UnauthorizedAccessException("请在当前登录账号下重新启用 MCP。");
            var servers = new Dictionary<string, object>
            { [YongMuMcpIdentity.Name] = new { url = Endpoint, headers = new { Authorization = "Bearer " + _accessToken } } };
            return "咏慕投影 yongmu MCP（本机连接）\n" +
                JsonSerializer.Serialize(new { mcpServers = servers }, new JsonSerializerOptions { WriteIndented = true }) +
                "\nCodex 使用 [mcp_servers.yongmu] 的 url 与 http_headers.Authorization。" +
                "\n连接地址固定为本机 127.0.0.1；AI 的 MCP 客户端与咏慕投影需运行在同一台电脑。网络切换不改变地址。" +
                "\n连接绑定当前登录账号；退出登录停止调用，切换账号后需重新复制配置。同一账号正常重启保留 KEY。" +
                "\n先读取 tools/list，仅调用当前勾选的工具。如已开放，可用 get_capabilities、get_module_actions 和 list_skills 了解功能。" +
                "\nsearch_online_scores 按歌名或歌词查找码谱和歌谱图片。工具缺失时请用户检查功能模块并刷新列表。" +
                "\n先读取目标状态与真实画布尺寸，再编辑并检查预览；账号和凭据由用户在程序内操作，不跳过权限，不公开访问 KEY。";
        }

        public void Stop()
        {
            lock (_lifetimeGate) StopCore();
        }
        private void StopCore()
        {
            _connectionCancellation?.Cancel();
            _connectionCancellation = null; // 已排队任务持有原令牌；不在任务结束前 Dispose。
            _server?.Dispose(); _server = null; _accessToken = null; _ownerId = null; _sessionId = null;
        }
        public void Dispose() => Stop();
    }
}
