using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>
    /// 本机/指定网卡的 HTTP/MCP 桥；本机和局域网均免令牌，保留账号、Host/Origin 和并发限制。
    /// </summary>
    public sealed class CanvasMcpLocalServer : IDisposable
    {
        private const int MaxHeaderBytes = 32 * 1024;
        private const int MaxBodyBytes = 4 * 1024 * 1024;
        private readonly Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>> _executeToolAsync;
        private readonly CanvasMcpServerOptions _options;
        private readonly CanvasMcpJsonRpcRouter _jsonRpcRouter;
        private readonly Func<IReadOnlyList<CanvasMcpToolDefinition>> _getTools;
        private readonly Func<bool> _authorizeAccount;
        private TcpListener[] _listeners = Array.Empty<TcpListener>();
        private CancellationTokenSource _cancellationTokenSource;
        private Task _acceptLoopTask;
        private readonly SemaphoreSlim _clientSlots = new(16, 16);

        public CanvasMcpLocalServer(
            Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>> executeToolAsync,
            CanvasMcpServerOptions options = null,
            Func<IReadOnlyList<CanvasMcpToolDefinition>> getTools = null, Func<bool> authorizeAccount = null)
        {
            _executeToolAsync = executeToolAsync ?? throw new ArgumentNullException(nameof(executeToolAsync));
            _options = options ?? CanvasMcpServerOptions.FromEnvironment();
            _getTools = getTools ?? CanvasMcpToolCatalog.GetToolDefinitions;
            _authorizeAccount = authorizeAccount;
            _jsonRpcRouter = new CanvasMcpJsonRpcRouter(_executeToolAsync, _getTools);
        }

        public bool IsRunning { get; private set; }

        public int Port { get; private set; }
        public string Endpoint => IsRunning ? $"http://{_options.BindAddress}:{Port}/mcp" : null;
        public string[] Endpoints => IsRunning ? _listeners.Select(listener => $"http://{((IPEndPoint)listener.LocalEndpoint).Address}:{Port}/mcp").ToArray() : Array.Empty<string>();

        public bool Start()
        {
            if (!_options.Enabled || IsRunning)
            {
                return false;
            }
            RequireAccount();

            var addresses = new[] { _options.BindAddress }.Concat(_options.AdditionalBindAddresses ?? Array.Empty<IPAddress>()).Distinct().ToArray();
            if (addresses.Length > 64 || addresses.Any(address => !CanvasMcpServerOptions.IsAllowedAddress(address)) || _options.Port < 0 || _options.Port > 65535)
                throw new ArgumentException("MCP 只允许绑定本机或局域网 IPv4 地址。");
            var listeners = new List<TcpListener>();
            try
            {
                foreach (var address in addresses)
                {
                    var listener = new TcpListener(address, listeners.Count == 0 ? _options.Port : Port);
                    listeners.Add(listener); listener.Server.ExclusiveAddressUse = true; listener.Start();
                    Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                }
                _listeners = listeners.ToArray();
                _cancellationTokenSource = new CancellationTokenSource();
                var cancellationToken = _cancellationTokenSource.Token;
                _acceptLoopTask = Task.WhenAll(_listeners.Select(listener => Task.Run(() => AcceptLoopAsync(listener, cancellationToken))));
                IsRunning = true; return true;
            }
            catch { foreach (var listener in listeners) listener.Stop(); _listeners = Array.Empty<TcpListener>(); Port = 0; throw; }
        }

        private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient client = null;
                bool ownsSlot = false;
                try
                {
                    client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
                    // 空闲监听地址不占用客户配额，避免多网卡互相耗尽连接槽。
                    if (!_clientSlots.Wait(0)) { client.Dispose(); client = null; continue; }
                    ownsSlot = true;
                    var acceptedClient = client;
                    _ = HandleClientSlotAsync(acceptedClient, cancellationToken);
                    ownsSlot = false;
                }
                catch (OperationCanceledException)
                {
                    client?.Dispose();
                    break;
                }
                catch (ObjectDisposedException)
                {
                    client?.Dispose();
                    break;
                }
                catch
                {
                    client?.Dispose();
                }
                finally { if (ownsSlot) _clientSlots.Release(); }
            }
        }

        private async Task HandleClientSlotAsync(TcpClient client, CancellationToken cancellationToken)
        {
            try { await HandleClientAsync(client, cancellationToken).ConfigureAwait(false); }
            finally { _clientSlots.Release(); }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
        {
            using (client)
            {
                using var stream = client.GetStream();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                try
                {
                    var request = await ReadRequestAsync(stream, client.Client, timeout.Token).ConfigureAwait(false);
                    var (statusCode, responseJson) = await RouteAsync(request, timeout.Token).ConfigureAwait(false);
                    RequireAccount();
                    await WriteResponseAsync(stream, statusCode, responseJson, timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    var error = ex as McpHttpException;
                    await WriteHttpErrorAsync(stream, error?.StatusCode ?? 500, error?.Message ?? "MCP 请求处理失败。").ConfigureAwait(false);
                    FinishErrorResponse(client.Client);
                }
            }
        }

        private static async Task WriteHttpErrorAsync(NetworkStream stream, int statusCode, string message)
        {
            try
            {
                string response = JsonSerializer.Serialize(CanvasMcpToolResponse.Failure("http", message, "http_error"),
                    CanvasMcpJsonRpcRouter.JsonOptions);
                using var errorTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await WriteResponseAsync(stream, statusCode, response, errorTimeout.Token).ConfigureAwait(false);
            }
            catch (IOException) { } // 客户端可能已断开。
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        }

        private static void FinishErrorResponse(Socket socket)
        {
            // 提前返回 Host/Origin/账号错误时，丢弃已到达的正文，避免 Windows 关闭连接截断响应。
            try
            {
                socket.Shutdown(SocketShutdown.Send);
                int pending = Math.Min(socket.Available, MaxBodyBytes);
                if (pending == 0) return;
                Span<byte> discard = stackalloc byte[4096];
                while (pending > 0)
                {
                    int read = socket.Receive(discard[..Math.Min(pending, discard.Length)], SocketFlags.None);
                    if (read == 0) break;
                    pending -= read;
                }
            }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
        }

        private async Task<(int statusCode, string responseJson)> RouteAsync(
            CanvasMcpHttpRequest request,
            CancellationToken cancellationToken)
        {
            RequireAccount();
            if (request.Method == "GET" && request.Path == "/mcp/health")
            {
                return (200, JsonSerializer.Serialize(
                    CanvasMcpToolResponse.Success("health", "CanvasCast MCP 授权控制运行中", new
                    {
                        port = Port,
                        endpoints = new[] { "/mcp", "/mcp/tools", "/mcp/tools/call", "/mcp/health" }
                    }),
                    CanvasMcpJsonRpcRouter.JsonOptions));
            }

            if (request.Method == "GET" && request.Path == "/mcp/tools")
            {
                return (200, JsonSerializer.Serialize(
                    new { tools = _getTools() },
                    CanvasMcpJsonRpcRouter.JsonOptions));
            }

            if (request.Method == "POST" && request.Path == "/mcp")
            {
                var result = await _jsonRpcRouter.HandleAsync(request.Body, cancellationToken).ConfigureAwait(false);
                return (result == null ? 202 : 200, result);
            }

            // 无服务器推送与会话：Streamable HTTP 允许 GET 不提供 SSE。
            if (request.Path == "/mcp") return (405, "{}");

            if (request.Method == "POST" && request.Path == "/mcp/tools/call")
            {
                var call = ParseDirectToolCall(request.Body);
                var response = await _executeToolAsync(call, cancellationToken).ConfigureAwait(false);
                return (200, JsonSerializer.Serialize(response, CanvasMcpJsonRpcRouter.JsonOptions));
            }

            return (404, JsonSerializer.Serialize(
                CanvasMcpToolResponse.Failure("http", $"未找到 MCP 路径: {request.Path}", "not_found"),
                CanvasMcpJsonRpcRouter.JsonOptions));
        }

        private static CanvasMcpToolCall ParseDirectToolCall(string body)
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;

            string tool = root.TryGetProperty("tool", out var toolElement)
                ? toolElement.GetString()
                : root.TryGetProperty("name", out var nameElement)
                    ? nameElement.GetString()
                    : string.Empty;

            if (string.IsNullOrWhiteSpace(tool))
            {
                throw new ArgumentException("缺少 tool/name。");
            }

            JsonElement arguments = root.TryGetProperty("arguments", out var argumentsElement)
                ? argumentsElement
                : root.TryGetProperty("args", out var argsElement)
                    ? argsElement
                    : default;

            return new CanvasMcpToolCall(tool, arguments);
        }

        private async Task<CanvasMcpHttpRequest> ReadRequestAsync(
            NetworkStream stream,
            Socket socket,
            CancellationToken cancellationToken)
        {
            using var headerBytes = new MemoryStream();
            var buffer = new byte[1];
            while (headerBytes.Length < MaxHeaderBytes)
            {
                int read = await stream.ReadAsync(buffer, 0, 1, cancellationToken).ConfigureAwait(false);
                if (read <= 0)
                {
                    break;
                }

                headerBytes.WriteByte(buffer[0]);
                if (EndsWithHeaderTerminator(headerBytes))
                {
                    break;
                }
            }

            if (!EndsWithHeaderTerminator(headerBytes))
                throw new McpHttpException(400, "HTTP 请求头不完整或过大。");

            string headerText = Encoding.ASCII.GetString(headerBytes.ToArray());
            var headerLines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (headerLines.Length == 0 || string.IsNullOrWhiteSpace(headerLines[0]))
            {
                throw new InvalidOperationException("HTTP 请求为空。");
            }

            var requestLine = headerLines[0].Split(' ');
            if (requestLine.Length < 2)
            {
                throw new InvalidOperationException("HTTP 请求行无效。");
            }

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < headerLines.Length; i++)
            {
                var line = headerLines[i];
                int colonIndex = line.IndexOf(':');
                if (colonIndex <= 0)
                {
                    continue;
                }

                string headerName = line.Substring(0, colonIndex).Trim();
                if (!headers.TryAdd(headerName, line.Substring(colonIndex + 1).Trim()))
                    throw new McpHttpException(400, "HTTP 请求头存在重复字段。");
            }

            var localAddress = ((IPEndPoint)socket.LocalEndPoint).Address;
            string authority = $"{localAddress}:{Port}";
            if (!headers.TryGetValue("Host", out string host) ||
                !string.Equals(host, authority, StringComparison.OrdinalIgnoreCase) &&
                !(CanvasMcpServerOptions.IsLocalAddress(localAddress) && string.Equals(host, $"localhost:{Port}", StringComparison.OrdinalIgnoreCase)))
                throw new McpHttpException(403, "MCP Host 不在允许列表中。");
            if (headers.TryGetValue("Origin", out string origin) &&
                !string.Equals(origin, $"http://{host}", StringComparison.OrdinalIgnoreCase))
                throw new McpHttpException(403, "MCP Origin 不在允许列表中。");
            string path = requestLine[1];
            int queryIndex = path.IndexOf('?');
            if (queryIndex >= 0) path = path.Substring(0, queryIndex);
            RequireAccount();
            if (headers.ContainsKey("Transfer-Encoding"))
                throw new McpHttpException(400, "请使用带 Content-Length 的 JSON 请求。");

            int contentLength = 0;
            if (headers.TryGetValue("Content-Length", out string contentLengthText))
            {
                if (!int.TryParse(contentLengthText, NumberStyles.None, CultureInfo.InvariantCulture, out contentLength) || contentLength < 0)
                    throw new McpHttpException(400, "Content-Length 无效。");
            }
            if (contentLength > MaxBodyBytes) throw new McpHttpException(413, "MCP 请求不得超过 4 MiB。");

            string body = string.Empty;
            if (contentLength > 0)
            {
                byte[] bodyBytes = new byte[contentLength];
                int offset = 0;
                while (offset < contentLength)
                {
                    int read = await stream.ReadAsync(bodyBytes, offset, contentLength - offset, cancellationToken)
                        .ConfigureAwait(false);
                    if (read <= 0)
                    {
                        throw new McpHttpException(400, "HTTP 请求体不完整。");
                    }

                    offset += read;
                }

                body = Encoding.UTF8.GetString(bodyBytes, 0, offset);
            }

            return new CanvasMcpHttpRequest
            {
                Method = requestLine[0].ToUpperInvariant(),
                Path = path,
                Body = body
            };
        }

        private void RequireAccount()
        {
            bool allowed;
            try { allowed = _authorizeAccount?.Invoke() == true; }
            catch { allowed = false; }
            if (!allowed) throw new McpHttpException(403, "当前登录会话未授权 MCP，请在程序内登录后重新连接。");
        }

        private static bool EndsWithHeaderTerminator(MemoryStream stream)
        {
            if (stream.Length < 4)
            {
                return false;
            }

            var bytes = stream.GetBuffer();
            long length = stream.Length;
            return bytes[length - 4] == '\r' &&
                   bytes[length - 3] == '\n' &&
                   bytes[length - 2] == '\r' &&
                   bytes[length - 1] == '\n';
        }

        private static async Task WriteResponseAsync(
            NetworkStream stream,
            int statusCode,
            string responseJson,
            CancellationToken cancellationToken)
        {
            string reason = statusCode switch
            {
                200 => "OK",
                202 => "Accepted",
                400 => "Bad Request",
                403 => "Forbidden",
                404 => "Not Found",
                405 => "Method Not Allowed",
                413 => "Content Too Large",
                _ => "Internal Server Error"
            };

            byte[] bodyBytes = Encoding.UTF8.GetBytes(responseJson ?? string.Empty);
            string header =
                $"HTTP/1.1 {statusCode} {reason}\r\n" +
                "Content-Type: application/json; charset=utf-8\r\n" +
                $"Content-Length: {bodyBytes.Length}\r\n" +
                "Cache-Control: no-store\r\n" +
                (statusCode == 405 ? "Allow: POST\r\n" : "") +
                "Connection: close\r\n" +
                "\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(header);
            await stream.WriteAsync(headerBytes, 0, headerBytes.Length, cancellationToken).ConfigureAwait(false);
            await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length, cancellationToken).ConfigureAwait(false);
        }

        public void Dispose()
        {
            try
            {
                _cancellationTokenSource?.Cancel();
                foreach (var listener in _listeners) listener.Stop();
            }
            catch
            {
            }

            try
            {
                _acceptLoopTask?.Wait(TimeSpan.FromMilliseconds(250));
            }
            catch
            {
            }

            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;
            _listeners = Array.Empty<TcpListener>();
            _acceptLoopTask = null;
            IsRunning = false;
            Port = 0;
        }

        private sealed class CanvasMcpHttpRequest
        {
            public string Method { get; init; }
            public string Path { get; init; }
            public string Body { get; init; }
        }

        private sealed class McpHttpException : Exception
        {
            public int StatusCode { get; }
            public McpHttpException(int statusCode, string message) : base(message) { StatusCode = statusCode; }
        }
    }
}
