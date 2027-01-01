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
        public (bool EnabledOnStartup, string[] EnabledModules) Preferences => _store.Preferences;
        public void SaveModules(string[] modules) => _store.SaveModules(modules);

        // 显式停用与退出程序不同：即使写入失败，也先关闭本次监听。
        public void Disable()
        {
            Stop();
            _store.DisableStartup();
        }

        public void Start()
        {
            if (IsRunning) return;
            var saved = _store.LoadOrCreate();
            int port = string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CANVAS_MCP_PORT"))
                ? saved.Port : CanvasMcpServerOptions.FromEnvironment().Port;
            var options = CanvasMcpServerOptions.CreateLocal(port, _store);
            CanvasMcpLocalServer server = null;
            try
            {
                server = new CanvasMcpLocalServer(_execute, options, _getTools);
                server.Start(); // 固定端口被占用时明确失败，不静默改用随机端口。
                _store.RememberEndpoint(IPAddress.Loopback, server.Port, options.AccessToken);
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
            return "咏慕投影 yongmu MCP（本机连接）\n" +
                JsonSerializer.Serialize(new { mcpServers = servers }, new JsonSerializerOptions { WriteIndented = true }) +
                "\nCodex 使用 [mcp_servers.yongmu] 的 url 与 http_headers.Authorization。" +
                "\n连接地址固定为本机 127.0.0.1；AI 的 MCP 客户端与咏慕投影需运行在同一台电脑。网络切换不改变地址。" +
                "\n先读取 tools/list，仅调用当前勾选的工具。如已开放，可用 get_capabilities、get_module_actions 和 list_skills 了解功能。" +
                "\nsearch_online_scores 按歌名或歌词查找码谱和歌谱图片。工具缺失时请用户检查功能模块并刷新列表。" +
                "\n先读取目标状态与真实画布尺寸，再编辑并检查预览；账号和凭据由用户在程序内操作，不跳过权限，不公开访问 KEY。";
        }

        public void Stop()
        {
            _server?.Dispose(); _server = null; _accessToken = null;
        }
        public void Dispose() => Stop();
    }
}
