using System.Text.Json;
using System.Threading;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>
    /// 本机 MCP 工具调用请求。
    /// </summary>
    public sealed class CanvasMcpToolCall
    {
        public CanvasMcpToolCall(string tool, JsonElement arguments, string sessionId = null, CancellationToken lifetimeCancellation = default)
        {
            Tool = tool ?? string.Empty;
            SessionId = sessionId;
            LifetimeCancellation = lifetimeCancellation;
            Arguments = arguments.ValueKind == JsonValueKind.Undefined
                ? default
                : arguments.Clone();
        }

        public string Tool { get; }
        // 服务端捕获，JSON 参数不参与身份选择。
        internal string SessionId { get; }
        internal CancellationToken LifetimeCancellation { get; }

        public JsonElement Arguments { get; }
    }
}
