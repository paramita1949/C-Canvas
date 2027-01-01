using System;
using System.Collections.Generic;
using System.Linq;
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
        public string[] Endpoints => _server?.Endpoints ?? Array.Empty<string>();
        private readonly Func<CanvasMcpServerOptions.LanAdapter[]> _lanAdapters;
        public bool AccessTokenChangedForAccount { get; private set; }

        public YongMuMcpHost(Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>> execute,
            Func<IReadOnlyList<CanvasMcpToolDefinition>> getTools, CanvasMcpConnectionStore store = null, Func<CanvasMcpAccountAccess> accountAccess = null,
            Func<CanvasMcpServerOptions.LanAdapter[]> lanAdapters = null)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _getTools = getTools ?? throw new ArgumentNullException(nameof(getTools));
            _store = store ?? new CanvasMcpConnectionStore();
            _accountAccess = accountAccess;
            _lanAdapters = lanAdapters ?? CanvasMcpServerOptions.GetLanAdapters;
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
            if (port < 1 || port > 65535) throw new ArgumentException("MCP端口为1–65535。");
            var addresses = CurrentAddresses();
            var options = new CanvasMcpServerOptions
            {
                Enabled = true, Port = port, AccessToken = saved.AccessToken,
                BindAddress = IPAddress.Loopback, AdditionalBindAddresses = addresses.Skip(1).ToArray()
            };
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

        private IPAddress[] CurrentAddresses() => new[] { IPAddress.Loopback }.Concat(_lanAdapters()
            .Select(adapter => adapter.Address).Where(CanvasMcpServerOptions.IsPrivateAddress)).Distinct().ToArray();
        public string[] ConnectionAddresses
        {
            get
            {
                var current = CurrentAddresses();
                int port = IsRunning ? Port : _store.LoadOrCreate().Port;
                return IsRunning ? Endpoints.Where(endpoint => current.Contains(IPAddress.Parse(new Uri(endpoint).Host))).ToArray()
                    : current.Select(address => $"http://{address}:{port}/mcp").ToArray();
            }
        }
        public string CreateConnectionText()
        {
            if (!IsRunning) throw new InvalidOperationException("请先启用 yongmu MCP。");
            if (!IsAuthorizedSession()) throw new UnauthorizedAccessException("请在当前登录账号下重新启用 MCP。");
            var endpoints = ConnectionAddresses;
            var servers = new Dictionary<string, object>
            { [YongMuMcpIdentity.Name] = new { url = Endpoint, headers = new { Authorization = "Bearer " + _accessToken } } };
            return "咏慕投影 yongmu MCP\n" +
                JsonSerializer.Serialize(new { mcpServers = servers, endpoint_candidates = endpoints }, new JsonSerializerOptions { WriteIndented = true }) +
                "\n请AI根据客户端所在电脑选择endpoint_candidates中的地址，填入mcpServers.yongmu.url；所有地址使用同一个Authorization。" +
                "\n同一台电脑用127.0.0.1；另一台电脑用可访问的局域网地址，不要把127当作远程电脑地址。逐个验证候选地址，不扫描其他地址。" +
                "\nCodex使用[mcp_servers.yongmu]的url与http_headers.Authorization。不同子网需路由可达，端口需防火墙放行。" +
                "\n连接绑定当前登录账号，退出登录停止调用，切换账号后重新复制配置；同账号正常重启保留KEY。" +
                "\n先读取tools/list，仅调用已开放功能；编辑前读取真实状态与画布尺寸，完成后检查预览。不公开KEY。";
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
