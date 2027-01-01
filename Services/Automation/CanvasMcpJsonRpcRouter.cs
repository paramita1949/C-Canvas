using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>
    /// MCP JSON-RPC 子集路由器：initialize、tools/list、tools/call。
    /// </summary>
    public sealed class CanvasMcpJsonRpcRouter
    {
        public static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            WriteIndented = false
        };

        private readonly Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>> _executeToolAsync;
        private readonly Func<IReadOnlyList<CanvasMcpToolDefinition>> _getTools;

        public CanvasMcpJsonRpcRouter(Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>> executeToolAsync,
            Func<IReadOnlyList<CanvasMcpToolDefinition>> getTools = null)
        {
            _executeToolAsync = executeToolAsync ?? throw new ArgumentNullException(nameof(executeToolAsync));
            _getTools = getTools ?? CanvasMcpToolCatalog.GetToolDefinitions;
        }

        public async Task<string> HandleAsync(string requestJson, CancellationToken cancellationToken)
        {
            JsonElement id = default;
            try
            {
                using var document = JsonDocument.Parse(requestJson);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("jsonrpc", out var version) || version.GetString() != "2.0")
                    return WriteError(id, -32600, "JSON-RPC 请求无效。");
                bool hasId = root.TryGetProperty("id", out var idElement);
                id = hasId ? idElement.Clone() : default;
                string method = root.TryGetProperty("method", out var methodElement)
                    ? methodElement.GetString()
                    : string.Empty;

                if (!hasId) return null; // 通知不执行请求型工具，也不返回 JSON-RPC 响应。
                if (method != "initialize" && method != "ping" && method != "tools/list" && method != "tools/call")
                    return WriteError(id, -32601, $"不支持的 MCP 方法: {method}");

                object result = await HandleMethodAsync(method, root, cancellationToken).ConfigureAwait(false);
                return WriteResult(id, result);
            }
            catch (JsonException ex) { return WriteError(id, -32700, ex.Message); }
            catch (ArgumentException ex) { return WriteError(id, -32602, ex.Message); }
            catch (Exception ex)
            {
                return WriteError(id, -32603, ex.Message);
            }
        }

        private async Task<object> HandleMethodAsync(string method, JsonElement root, CancellationToken cancellationToken)
        {
            switch (method)
            {
                case "initialize":
                    string requestedVersion = root.TryGetProperty("params", out var init) && init.ValueKind == JsonValueKind.Object &&
                        init.TryGetProperty("protocolVersion", out var protocol) ? protocol.GetString() : null;
                    return new
                    {
                        protocolVersion = requestedVersion is "2024-11-05" or "2025-03-26" or "2025-06-18" or "2025-11-25"
                            ? requestedVersion : "2025-06-18",
                        capabilities = new { tools = new { } },
                        instructions = "按当前工具列表处理用户的自然语言请求。找谱默认用 search_online_scores 按歌名查全部格式；只记得歌词用 lyrics。明确说本地时查已导入曲库，不转网页检索。" +
                            "若 get_skill 可用，在线找谱读 online-scores，制谱或改谱读 yongmu，幻灯片读 slides，媒体与现场控制读 workspace，界面定位读 ui-actions。查询和预览不代表授权保存或投影。" +
                            "制作幻灯片先搜索用户指定项目名，存在就在该项目内制作，不擅自改名另建；create_slide_deck默认保留旧页追加，替换须用户明确确认、最新项目哈希及confirmReplace。重试保持同一requestId。逐页后台编辑结束后必须finalize_slide_project；当前窗口文本工具先save_text_editor_state，再读取项目哈希完成收尾。核对productionComplete、文字质量和全部缩略图，再报告制作完成。",
                        serverInfo = new
                        {
                            name = YongMuMcpIdentity.Name,
                            version = "0.2.0"
                        }
                    };

                case "ping": return new { };

                case "tools/list":
                    return new
                    {
                        tools = _getTools()
                    };

                case "tools/call":
                    var call = CreateToolCall(root);
                    var response = await _executeToolAsync(call, cancellationToken).ConfigureAwait(false);
                    if (response.Ok && response.Data is CanvasMcpSlidePreviewBatch batch)
                    {
                        var blocks = new List<object>();
                        blocks.Add(new { type = "text", text = JsonSerializer.Serialize(new { response.Ok, response.Tool, response.Message,
                            batch.DraftId, batch.ProjectId, batch.Offset, batch.Total, batch.NextOffset, batch.Saved }, JsonOptions) });
                        foreach (var page in batch.Pages)
                        {
                            if (string.IsNullOrWhiteSpace(page.Base64Png)) throw new InvalidOperationException("预览页缺少 PNG 内容。");
                            blocks.Add(new { type = "text", text = JsonSerializer.Serialize(new { page.ProjectId, page.SlideId, page.Title,
                                page.Page, page.PageCount, page.Width, page.Height, page.TimeSeconds, page.CapturedAt, page.VideoFrameTimeSeconds,
                                page.VideoPlayerPositionSeconds, page.VideoFrameVerified, page.VideoFrameVerification, page.SourceStateSha256, page.RenderedStateSha256, page.Saved }, JsonOptions) });
                            blocks.Add(new { type = "image", mimeType = "image/png", data = page.Base64Png });
                        }
                        return new { content = blocks.ToArray(), isError = false };
                    }
                    return new
                    {
                        content = response.Data is CanvasMcpPreviewImage image && response.Ok
                            ? new object[] { new { type = "text", text = JsonSerializer.Serialize(new { response.Ok, response.Tool, response.Message, image.Width, image.Height,
                                image.DraftId, image.Title, image.FolderId, image.Page, image.PageCount,
                                image.Saved, image.ExpectedStateSha256, image.PaginationNotice }, JsonOptions) },
                                new { type = "image", mimeType = "image/png", data = image.Base64Png } }
                            : new object[] { new { type = "text", text = JsonSerializer.Serialize(response, JsonOptions) } },
                        isError = !response.Ok
                    };

                case "notifications/initialized":
                    return new { };

                default:
                    throw new InvalidOperationException($"不支持的 MCP 方法: {method}");
            }
        }

        private static CanvasMcpToolCall CreateToolCall(JsonElement root)
        {
            if (!root.TryGetProperty("params", out var parameters) ||
                parameters.ValueKind != JsonValueKind.Object)
            {
                throw new ArgumentException("tools/call 缺少 params。");
            }

            string name = parameters.TryGetProperty("name", out var nameElement)
                ? nameElement.GetString()
                : string.Empty;

            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException("tools/call 缺少 params.name。");
            }

            JsonElement arguments = parameters.TryGetProperty("arguments", out var argsElement)
                ? argsElement
                : default;

            return new CanvasMcpToolCall(name, arguments);
        }

        private static string WriteResult(JsonElement id, object result)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("jsonrpc", "2.0");
                writer.WritePropertyName("id");
                WriteId(writer, id);
                writer.WritePropertyName("result");
                JsonSerializer.Serialize(writer, result, JsonOptions);
                writer.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static string WriteError(JsonElement id, int code, string message)
        {
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("jsonrpc", "2.0");
                writer.WritePropertyName("id");
                WriteId(writer, id);
                writer.WritePropertyName("error");
                writer.WriteStartObject();
                writer.WriteNumber("code", code);
                writer.WriteString("message", message ?? string.Empty);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static void WriteId(Utf8JsonWriter writer, JsonElement id)
        {
            if (id.ValueKind == JsonValueKind.Undefined || id.ValueKind == JsonValueKind.Null)
            {
                writer.WriteNullValue();
                return;
            }

            id.WriteTo(writer);
        }
    }
}
