using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.Licensing;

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
        PremiumFeature? RequiredFeature { get; }
    }

    public sealed record YongMuMcpTool(CanvasMcpToolDefinition Definition,
        Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>> ExecuteAsync);

    public sealed class YongMuMcpModule : IYongMuMcpModule
    {
        public string Name { get; }
        public IReadOnlyList<YongMuMcpTool> Tools { get; }
        public PremiumFeature? RequiredFeature { get; }

        public YongMuMcpModule(string name, IReadOnlyList<CanvasMcpToolDefinition> definitions,
            IDictionary<string, Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>>> handlers,
            PremiumFeature? requiredFeature = null)
        {
            if (string.IsNullOrWhiteSpace(name) || definitions == null || handlers == null)
                throw new ArgumentException("MCP 模块名称、定义和处理器不能为空。");
            if (definitions.Count != handlers.Count || definitions.Any(definition => definition == null ||
                !handlers.TryGetValue(definition.Name ?? "", out var handler) || handler == null) ||
                definitions.Select(definition => definition.Name).Distinct(StringComparer.Ordinal).Count() != definitions.Count)
                throw new ArgumentException("MCP 模块的工具定义与处理器必须一一对应。");
            Name = name;
            RequiredFeature = requiredFeature;
            Tools = Array.AsReadOnly(definitions.Select(definition => new YongMuMcpTool(definition, handlers[definition.Name])).ToArray());
        }
    }

    /// <summary>统一的运行时目录、分发、错误与最近结果。初始化后冻结，不支持运行中修改注册表。</summary>
    public sealed class YongMuMcpToolRegistry
    {
        private readonly Dictionary<string, YongMuMcpTool> _tools = new(StringComparer.Ordinal);
        private readonly HashSet<string> _modules = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string[]> _moduleTools = new(StringComparer.Ordinal);
        private readonly Dictionary<string, PremiumFeature?> _moduleFeatures = new(StringComparer.Ordinal);
        private readonly Dictionary<string, PremiumFeature[]> _toolFeatures = new(StringComparer.Ordinal);
        private readonly Func<PremiumFeature, FeatureGateResult> _authorize;
        private readonly Dictionary<string, string> _owners = new(StringComparer.Ordinal);
        // 注册表冻结后只替换快照；HTTP 目录读取与 UI 线程的模块切换互不修改同一集合。
        private volatile HashSet<string> _enabled;
        private readonly object _resultLock = new();
        private CanvasMcpToolResponse _lastResult;
        private bool _sealed;

        public YongMuMcpToolRegistry(Func<PremiumFeature, FeatureGateResult> authorize = null) => _authorize = authorize;

        public void Register(IYongMuMcpModule module)
        {
            if (_sealed) throw new InvalidOperationException("MCP 工具目录已经冻结。");
            if (module == null || string.IsNullOrWhiteSpace(module.Name) || _modules.Contains(module.Name) || module.Tools == null)
                throw new ArgumentException("MCP 模块无效或重复。");
            // 先完整验证，失败不部分加入目录。
            var incoming = module.Tools.ToArray();
            if (incoming.Any(tool => tool?.Definition == null || string.IsNullOrWhiteSpace(tool.Definition.Name) ||
                tool.ExecuteAsync == null || _tools.ContainsKey(tool.Definition.Name) ||
                tool.Definition.RequiredFeatures == null || tool.Definition.RequiredFeatures.Any(f => !Enum.IsDefined(f))) ||
                incoming.Select(tool => tool.Definition.Name).Distinct(StringComparer.Ordinal).Count() != incoming.Length)
                throw new ArgumentException("MCP 工具名称无效或重复。");
            if (module.RequiredFeature.HasValue && !Enum.IsDefined(module.RequiredFeature.Value))
                throw new ArgumentException("MCP 模块功能许可无效。");
            foreach (var tool in incoming) _tools.Add(tool.Definition.Name, tool);
            foreach (var tool in incoming) _owners.Add(tool.Definition.Name, module.Name);
            _modules.Add(module.Name);
            _moduleTools.Add(module.Name, incoming.Select(tool => tool.Definition.Name).ToArray());
            _moduleFeatures.Add(module.Name, module.RequiredFeature);
            foreach (var tool in incoming) _toolFeatures.Add(tool.Definition.Name, tool.Definition.RequiredFeatures
                .Concat(module.RequiredFeature.HasValue ? new[] { module.RequiredFeature.Value } : Array.Empty<PremiumFeature>()).Distinct().ToArray());
        }

        public void Seal() => _sealed = true;
        public sealed class ModuleOption(string id, string title, int count, bool enabled)
        {
            public string Id { get; } = id;
            public string Title { get; } = title;
            public int Count { get; } = count;
            public bool Enabled { get; set; } = enabled;
        }
        private static readonly (string Id, string Title, bool DefaultOn)[] Options =
        {
            ("application", "常规", true), ("assistant", "内置技能", true), ("online-scores", "在线搜歌谱", true),
            ("scores", "码谱编辑", true), ("slides", "幻灯片", true), ("text-editor", "文本编辑", true),
            ("lyrics", "歌词", true), ("media", "媒体库", true), ("bible", "圣经", true),
            ("projection", "投影控制", false), ("transport", "录制与播放", false), ("ndi", "NDI 输出", false),
            ("caption", "实时字幕", false), ("ai-panel", "AI 解读", false), ("split", "图片分割", false),
            ("transfer", "导入与导出", false), ("ui-actions", "界面操作", false)
        };

        public void SetEnabledModules(string[] selection)
        {
            var names = selection ?? Options.Where(o => o.DefaultOn).Select(o => o.Id).ToArray();
            _enabled = new HashSet<string>(names.Where(_modules.Contains), StringComparer.Ordinal);
            lock (_resultLock) _lastResult = null;
        }
        public bool IsEnabled(string module) => _modules.Contains(module) && (_enabled?.Contains(module) ?? true);
        public bool AllEnabled => _enabled == null || _enabled.Count == _modules.Count;
        public ModuleOption[] GetOptions() => Options.Where(o => _modules.Contains(o.Id))
            .Select(o => new ModuleOption(o.Id, o.Title, _moduleTools[o.Id].Length, IsEnabled(o.Id))).ToArray();

        // 通用界面写操作可跨模块触发命令，仅在全部开放时提供。
        private bool Allowed(string name, HashSet<string> enabled) => enabled == null ||
            enabled.Contains(_owners[name]) && (name is not ("invoke_ui_action" or "set_ui_value") || enabled.Count == _modules.Count);
        public IReadOnlyList<CanvasMcpToolDefinition> GetToolDefinitions()
        {
            var enabled = _enabled;
            return _tools.Values.Where(t => Allowed(t.Definition.Name, enabled)).Select(t => t.Definition).ToArray();
        }
        private string[] VisibleTools(string module) => _moduleTools[module].Where(n => Allowed(n, _enabled)).ToArray();
        public object GetModules() => _modules.Where(IsEnabled).OrderBy(name => name, StringComparer.Ordinal)
            .Select(name => (name, tools: VisibleTools(name))).Select(entry => new
        {
            entry.name, entry.tools,
            actionCount = entry.tools.Length,
            actionDetailsTool = "get_module_actions",
            requiredFeature = _moduleFeatures[entry.name]?.ToString(),
            authorization = _moduleFeatures[entry.name].HasValue ? CheckAuthorization(_moduleFeatures[entry.name].Value) : null
        }).ToArray();

        public object GetModuleActions(string module)
        {
            if (!IsEnabled(module ?? "")) throw new ArgumentException("模块不存在，请先读取 get_capabilities。");
            return new { module, actions = VisibleTools(module).Select(name => new
            {
                id = module + "/" + name, tool = name, description = _tools[name].Definition.Description,
                inputSchema = _tools[name].Definition.InputSchema, annotations = _tools[name].Definition.Annotations,
                requiredFeatures = _toolFeatures[name].Select(f => f.ToString()).ToArray(),
                authorization = _toolFeatures[name].Select(CheckAuthorization).ToArray()
            }).ToArray() };
        }

        public async Task<CanvasMcpToolResponse> ExecuteAsync(CanvasMcpToolCall call, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = call?.Tool?.Trim() ?? "";
            if (_owners.ContainsKey(name) && !Allowed(name, _enabled))
                return CanvasMcpToolResponse.Failure(name, "该工具已停用。请在 MCP 的“功能模块”中检查设置。", "module_disabled");
            CanvasMcpToolResponse result;
            try
            {
                if (_toolFeatures.TryGetValue(name, out var features))
                {
                    foreach (var feature in features)
                    {
                        var access = CheckAuthorization(feature);
                        if (!access.IsAllowed)
                        {
                            result = CanvasMcpToolResponse.Failure(name, access.UserMessage, access.ReasonCode,
                                new { requiredFeature = feature.ToString(), authorized = false });
                            lock (_resultLock) _lastResult = result; return result;
                        }
                    }
                }
                result = _tools.TryGetValue(name, out var tool)
                    ? await tool.ExecuteAsync(call, cancellationToken)
                    : CanvasMcpToolResponse.Failure(name, "此功能尚未接入 yongmu。", "unknown_tool");
                result ??= CanvasMcpToolResponse.Failure(name, "功能没有返回操作结果。", "empty_result");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) { result = CanvasMcpToolResponse.Failure(name, ex.Message, ex.GetType().Name); }
            if (name != "get_last_operation_result" && _owners.ContainsKey(name) && Allowed(name, _enabled)) lock (_resultLock) _lastResult = result;
            return result;
        }

        private FeatureGateResult CheckAuthorization(PremiumFeature feature)
        {
            try
            {
                return _authorize?.Invoke(feature) ?? new FeatureGateResult(false, feature.ToString(), "authorization_unavailable",
                    "权限服务尚未就绪，请在程序中登录后重试。", null, false);
            }
            catch { return new FeatureGateResult(false, feature.ToString(), "authorization_unavailable", "权限检查未完成，请在程序中检查登录状态后重试。", null, false); }
        }

        public CanvasMcpToolResponse GetLastOperationResult(string tool)
        {
            lock (_resultLock) return CanvasMcpToolResponse.Success(tool,
                _lastResult == null ? "暂无操作记录" : "已获取最近操作结果", _lastResult);
        }
    }
}
