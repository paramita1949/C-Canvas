using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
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
        private CanvasMcpLocalServer _server;
        private string _accessToken;

        public bool IsRunning => _server?.IsRunning == true;
        public int Port => _server?.Port ?? 0;
        public string Endpoint => _server?.Endpoint;

        public YongMuMcpHost(Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>> execute,
            Func<IReadOnlyList<CanvasMcpToolDefinition>> getTools, CanvasMcpConnectionStore store = null)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _getTools = getTools ?? throw new ArgumentNullException(nameof(getTools));
            _store = store ?? new CanvasMcpConnectionStore();
        }

        public CanvasMcpConnectionSettings LoadConnectionSettings() => _store.LoadOrCreate();

        public void Start(IPAddress address)
        {
            if (IsRunning) return;
            var saved = _store.LoadOrCreate();
            int port = string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CANVAS_MCP_PORT"))
                ? saved.Port : CanvasMcpServerOptions.FromEnvironment().Port;
            var options = CanvasMcpServerOptions.CreateLan(address, port, _store);
            CanvasMcpLocalServer server = null;
            try
            {
                server = new CanvasMcpLocalServer(_execute, options, _getTools);
                try { server.Start(); }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
                {
                    server.Dispose();
                    options = CanvasMcpServerOptions.CreateLan(address, 0, _store);
                    server = new CanvasMcpLocalServer(_execute, options, _getTools); server.Start();
                }
                _store.RememberEndpoint(address, server.Port, options.AccessToken);
                _server = server; _accessToken = options.AccessToken; server = null;
            }
            finally { server?.Dispose(); }
        }

        public void ResetAccessToken()
        {
            _store.ResetAccessToken(); // 写入失败时保留当前连接与 KEY。
            Stop();
        }

        public string CreateConnectionText()
        {
            if (!IsRunning) throw new InvalidOperationException("请先开启 yongmu MCP。");
            var servers = new Dictionary<string, object>
            { [YongMuMcpIdentity.Name] = new { url = Endpoint, headers = new { Authorization = "Bearer " + _accessToken } } };
            return "咏慕投影 yongmu MCP（仅可信局域网 / VPN）\n" +
                JsonSerializer.Serialize(new { mcpServers = servers }, new JsonSerializerOptions { WriteIndented = true }) +
                "\nCodex 使用 [mcp_servers.yongmu] 的 url 与 http_headers.Authorization。\n连接后，把图片或想法发给 AI 即可；不要公开访问 KEY。";
        }

        public void Stop()
        {
            _server?.Dispose(); _server = null; _accessToken = null;
        }
        public void Dispose() => Stop();
    }
}
