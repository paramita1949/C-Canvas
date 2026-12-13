using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ImageColorChanger.Services.Automation
{
    public static class YongMuMcpIdentity
    {
        public const string Name = "yongmu";
    }

    /// <summary>每个业务模块同时提供定义和处理器；新增功能无需改 HTTP / JSON-RPC 路由。</summary>
    public interface IYongMuMcpModule
    {
        string Name { get; }
        IReadOnlyList<YongMuMcpTool> Tools { get; }
    }

    public sealed record YongMuMcpTool(CanvasMcpToolDefinition Definition,
        Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>> ExecuteAsync);

    public sealed class YongMuMcpModule : IYongMuMcpModule
    {
        public string Name { get; }
        public IReadOnlyList<YongMuMcpTool> Tools { get; }

        public YongMuMcpModule(string name, IReadOnlyList<CanvasMcpToolDefinition> definitions,
            IDictionary<string, Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>>> handlers)
        {
            if (string.IsNullOrWhiteSpace(name) || definitions == null || handlers == null)
                throw new ArgumentException("MCP 模块名称、定义和处理器不能为空。");
            if (definitions.Count != handlers.Count || definitions.Any(definition => definition == null ||
                !handlers.TryGetValue(definition.Name ?? "", out var handler) || handler == null) ||
                definitions.Select(definition => definition.Name).Distinct(StringComparer.Ordinal).Count() != definitions.Count)
                throw new ArgumentException("MCP 模块的工具定义与处理器必须一一对应。");
            Name = name;
            Tools = Array.AsReadOnly(definitions.Select(definition => new YongMuMcpTool(definition, handlers[definition.Name])).ToArray());
        }
    }

    /// <summary>统一的运行时目录、分发、错误与最近结果。初始化后冻结，不支持运行中修改注册表。</summary>
    public sealed class YongMuMcpToolRegistry
    {
        private readonly Dictionary<string, YongMuMcpTool> _tools = new(StringComparer.Ordinal);
        private readonly HashSet<string> _modules = new(StringComparer.Ordinal);
        private readonly object _resultLock = new();
        private CanvasMcpToolResponse _lastResult;
        private bool _sealed;

        public void Register(IYongMuMcpModule module)
        {
            if (_sealed) throw new InvalidOperationException("MCP 工具目录已经冻结。");
            if (module == null || string.IsNullOrWhiteSpace(module.Name) || _modules.Contains(module.Name) || module.Tools == null)
                throw new ArgumentException("MCP 模块无效或重复。");
            // 先完整验证，失败不部分加入目录。
            var incoming = module.Tools.ToArray();
            if (incoming.Any(tool => tool?.Definition == null || string.IsNullOrWhiteSpace(tool.Definition.Name) ||
                tool.ExecuteAsync == null || _tools.ContainsKey(tool.Definition.Name)) ||
                incoming.Select(tool => tool.Definition.Name).Distinct(StringComparer.Ordinal).Count() != incoming.Length)
                throw new ArgumentException("MCP 工具名称无效或重复。");
            foreach (var tool in incoming) _tools.Add(tool.Definition.Name, tool);
            _modules.Add(module.Name);
        }

        public void Seal() => _sealed = true;
        public IReadOnlyList<CanvasMcpToolDefinition> GetToolDefinitions() => _tools.Values.Select(tool => tool.Definition).ToArray();

        public async Task<CanvasMcpToolResponse> ExecuteAsync(CanvasMcpToolCall call, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = call?.Tool?.Trim() ?? "";
            CanvasMcpToolResponse result;
            try
            {
                result = _tools.TryGetValue(name, out var tool)
                    ? await tool.ExecuteAsync(call, cancellationToken)
                    : CanvasMcpToolResponse.Failure(name, "此功能尚未接入 yongmu。", "unknown_tool");
                result ??= CanvasMcpToolResponse.Failure(name, "功能没有返回操作结果。", "empty_result");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) { result = CanvasMcpToolResponse.Failure(name, ex.Message, ex.GetType().Name); }
            if (name != "get_last_operation_result") lock (_resultLock) _lastResult = result;
            return result;
        }

        public CanvasMcpToolResponse GetLastOperationResult(string tool)
        {
            lock (_resultLock) return CanvasMcpToolResponse.Success(tool,
                _lastResult == null ? "暂无操作记录" : "已获取最近操作结果", _lastResult);
        }
    }
}
