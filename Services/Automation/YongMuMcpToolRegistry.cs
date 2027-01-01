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
        private readonly Func<CanvasMcpAccountAccess> _authorizeSession;
        private string _resultSessionId;
        private readonly Dictionary<string, string> _owners = new(StringComparer.Ordinal);
        // 注册表冻结后只替换快照；HTTP 目录读取与 UI 线程的模块切换互不修改同一集合。
        private volatile HashSet<string> _enabled;
        private readonly object _resultLock = new();
        private CanvasMcpToolResponse _lastResult;
        private bool _sealed;
        private readonly AsyncLocal<Action> _currentCallRecheck = new();
        private sealed class CallScope(Action restore) : IDisposable { public void Dispose() => restore(); }
        private IDisposable EnterCall(CanvasMcpToolCall call, CancellationToken ct)
        {
            var previous = _currentCallRecheck.Value;
            _currentCallRecheck.Value = () => RequireCallAccess(call, ct);
            return new CallScope(() => _currentCallRecheck.Value = previous);
        }
        public void RequireCurrentCallAccess()
        {
            var recheck = _currentCallRecheck.Value;
            if (recheck == null) throw new UnauthorizedAccessException("缺少原始 MCP 会话上下文。");
            recheck();
        }

        public YongMuMcpToolRegistry(Func<PremiumFeature, FeatureGateResult> authorize = null, Func<CanvasMcpAccountAccess> authorizeSession = null)
        { _authorize = authorize; _authorizeSession = authorizeSession; }
        public CanvasMcpAccountAccess GetAccountAccess()
        {
            CanvasMcpAccountAccess access;
            try { access = _authorizeSession?.Invoke() ?? CanvasMcpAccountAccess.Closed(); }
            catch { access = CanvasMcpAccountAccess.Closed("authorization_unavailable", "账号权限检查未完成。"); }
            if (access == null || access.IsAllowed && (string.IsNullOrEmpty(access.OwnerId) || string.IsNullOrEmpty(access.SessionId)))
                access = CanvasMcpAccountAccess.Closed();
            lock (_resultLock)
            {
                string session = access.IsAllowed ? access.SessionId : null;
                if (_resultSessionId != session) { _lastResult = null; _resultSessionId = session; }
            }
            return access;
        }
        public void ClearSessionResults() { lock (_resultLock) { _lastResult = null; _resultSessionId = null; } }
        private void RequireAccountAccess()
        { var access = GetAccountAccess(); if (!access.IsAllowed) throw new UnauthorizedAccessException(access.UserMessage); }
        private bool FeatureAllowed(string name, Dictionary<PremiumFeature, FeatureGateResult> cache = null) =>
            _toolFeatures.TryGetValue(name, out var features) && features.All(feature =>
            {
                if (cache == null) return CheckAuthorization(feature).IsAllowed;
                if (!cache.TryGetValue(feature, out var result)) cache[feature] = result = CheckAuthorization(feature);
                return result.IsAllowed;
            });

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
        public sealed class ModuleOption(string id, string title, int count, bool enabled, bool available = true, string unavailableReason = "")
        {
            public string Id { get; } = id;
            public string Title { get; } = title;
            public int Count { get; } = count;
            public bool Enabled { get; set; } = enabled;
            public bool Available { get; } = available;
            public string UnavailableReason { get; } = unavailableReason;
            public string Description { get; init; } = "";
            public string[] Operations { get; init; } = Array.Empty<string>();
            public string OperationCountText => Count + " 个操作";
            public string DetailsText => string.Join(Environment.NewLine, Operations);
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
        public ModuleOption[] GetOptions()
        {
            var account = GetAccountAccess();
            var cache = new Dictionary<PremiumFeature, FeatureGateResult>();
            return Options.Where(o => _modules.Contains(o.Id)).Select(o =>
            {
                var features = _moduleTools[o.Id].SelectMany(name => _toolFeatures[name]).Distinct().ToArray();
                foreach (var feature in features) if (!cache.ContainsKey(feature)) cache[feature] = CheckAuthorization(feature);
                var denied = features.Select(feature => cache[feature]).FirstOrDefault(result => !result.IsAllowed);
                bool available = account.IsAllowed && denied == null;
                return new ModuleOption(o.Id, o.Title, _moduleTools[o.Id].Length, IsEnabled(o.Id), available,
                    !account.IsAllowed ? account.UserMessage : denied?.UserMessage ?? string.Empty)
                { Description = ModuleDescription(o.Id), Operations = available ? _moduleTools[o.Id].Select(name => _tools[name].Definition.Description).ToArray() : Array.Empty<string>() };
            }).ToArray();
        }
        private static string ModuleDescription(string id) => id switch
        {
            "application" => "读取程序状态、预览和功能目录", "assistant" => "读取内置操作说明，帮助AI选用功能",
            "online-scores" => "按歌名或歌词在线查找歌谱", "scores" => "查找、制作、排版和保存码谱",
            "slides" => "在指定项目制作页面、调整样式并保存", "text-editor" => "选择、移动和编辑当前文本框",
            "lyrics" => "管理歌曲、编辑歌词和分页", "media" => "查找本地媒体并控制播放",
            "bible" => "查询经文、切换译本和显示样式", "projection" => "选择屏幕并控制投影显示",
            "transport" => "录制、播放、合成和关键帧控制", "ndi" => "控制网络输出、音频和水印",
            "caption" => "启停实时字幕并调整字幕样式", "ai-panel" => "打开AI面板并设置项目上下文",
            "split" => "分割画面并设置各区图片", "transfer" => "导入和导出幻灯片及歌词",
            "ui-actions" => "读取界面控件，操作已开放模块", _ => "按当前账号权限使用该模块"
        };

        // 通用入口按自身模块开放；实际目标模块、功能许可和会话由语义控件适配逐次检查。
        private bool Allowed(string name, HashSet<string> enabled) => enabled == null ||
            enabled.Contains(_owners[name]);
        public IReadOnlyList<CanvasMcpToolDefinition> GetToolDefinitions()
        {
            if (!GetAccountAccess().IsAllowed) return Array.Empty<CanvasMcpToolDefinition>();
            var enabled = _enabled;
            var cache = new Dictionary<PremiumFeature, FeatureGateResult>();
            return _tools.Values.Where(t => Allowed(t.Definition.Name, enabled) && FeatureAllowed(t.Definition.Name, cache)).Select(t => t.Definition).ToArray();
        }
        private string[] VisibleTools(string module)
        {
            if (!GetAccountAccess().IsAllowed) return Array.Empty<string>();
            var cache = new Dictionary<PremiumFeature, FeatureGateResult>();
            return _moduleTools[module].Where(n => Allowed(n, _enabled) && FeatureAllowed(n, cache)).ToArray();
        }
        public CanvasMcpToolDefinition FindToolDefinition(string name) =>
            GetAccountAccess().IsAllowed && name != null && _tools.TryGetValue(name, out var tool) ? tool.Definition : null;
        public IReadOnlyList<CanvasMcpToolDefinition> GetRegisteredToolDefinitions() =>
            GetAccountAccess().IsAllowed ? _tools.Values.Select(tool => tool.Definition).ToArray() : Array.Empty<CanvasMcpToolDefinition>();
        public string GetToolModule(string name) =>
            GetAccountAccess().IsAllowed && name != null && _owners.TryGetValue(name, out var module) ? module : null;
        public bool IsToolEnabled(string name) => GetAccountAccess().IsAllowed && name != null && _tools.ContainsKey(name) && Allowed(name, _enabled) && FeatureAllowed(name);
        public object GetToolAccess(string name) => new
        {
            registered = FindToolDefinition(name) != null, module = GetToolModule(name), enabled = IsToolEnabled(name),
            requiredFeatures = GetAccountAccess().IsAllowed && name != null && _toolFeatures.TryGetValue(name, out var features)
                ? features.Select(f => f.ToString()).ToArray() : Array.Empty<string>(),
            authorization = GetAccountAccess().IsAllowed && name != null && _toolFeatures.TryGetValue(name, out var requirements)
                ? requirements.Select(CheckAuthorization).ToArray() : Array.Empty<FeatureGateResult>()
        };
        public object GetModules() => _modules.Where(name => GetAccountAccess().IsAllowed && IsEnabled(name) && VisibleTools(name).Length > 0).OrderBy(name => name, StringComparer.Ordinal)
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
            RequireAccountAccess();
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
            var session = GetAccountAccess();
            if (!session.IsAllowed) return CanvasMcpToolResponse.Failure("mcp", session.UserMessage, session.ReasonCode);
            if (call != null && call.SessionId == null) call = new CanvasMcpToolCall(call.Tool, call.Arguments, session.SessionId, call.LifetimeCancellation);
            using var callScope = EnterCall(call, cancellationToken);
            string name = call?.Tool?.Trim() ?? "";
            if (_owners.ContainsKey(name) && !Allowed(name, _enabled))
                return CanvasMcpToolResponse.Failure(name, "该工具已停用。请在 MCP 的“功能模块”中检查设置。", "module_disabled");
            CanvasMcpToolResponse result;
            try
            {
                RequireCallAccess(call, cancellationToken);
                if (_toolFeatures.TryGetValue(name, out var features))
                {
                    foreach (var feature in features)
                    {
                        var access = CheckAuthorization(feature);
                        if (!access.IsAllowed)
                        {
                            result = CanvasMcpToolResponse.Failure(name, access.UserMessage, access.ReasonCode,
                                new { requiredFeature = feature.ToString(), authorized = false });
                            return result;
                        }
                    }
                }
                RequireCallAccess(call, cancellationToken);
                result = _tools.TryGetValue(name, out var tool)
                    ? await tool.ExecuteAsync(call, cancellationToken)
                    : CanvasMcpToolResponse.Failure(name, "此功能尚未接入 yongmu。", "unknown_tool");
                result ??= CanvasMcpToolResponse.Failure(name, "功能没有返回操作结果。", "empty_result");
                RequireCallAccess(call, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) { result = CanvasMcpToolResponse.Failure(name, ex.Message, ex.GetType().Name); }
            var current = GetAccountAccess();
            if (!current.IsAllowed || current.SessionId != session.SessionId)
                return CanvasMcpToolResponse.Failure("mcp", "登录会话已变化，本次结果已隔离。", "session_changed");
            if (name != "get_last_operation_result" && _owners.ContainsKey(name) && Allowed(name, _enabled))
                lock (_resultLock) { if (_resultSessionId == call.SessionId) _lastResult = result; }
            return result;
        }

        // 可在 Dispatcher、异步续接及真正副作用前调用；只接受服务端冻结的 SessionId。
        public void RequireCallAccess(CanvasMcpToolCall call, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (call == null) throw new ArgumentException("缺少工具请求。");
            call.LifetimeCancellation.ThrowIfCancellationRequested();
            var access = GetAccountAccess();
            if (!access.IsAllowed || string.IsNullOrEmpty(call.SessionId) || access.SessionId != call.SessionId)
                throw new UnauthorizedAccessException("登录会话已变化，请重新连接。");
            string name = call.Tool.Trim();
            if (!_tools.ContainsKey(name)) throw new ArgumentException("未知工具。");
            if (!Allowed(name, _enabled)) throw new UnauthorizedAccessException("对应功能模块已关闭。");
            if (!FeatureAllowed(name)) throw new UnauthorizedAccessException("当前功能许可未通过检查。");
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
            var access = GetAccountAccess();
            if (!access.IsAllowed) return CanvasMcpToolResponse.Failure("mcp", access.UserMessage, access.ReasonCode);
            lock (_resultLock)
            {
                if (_resultSessionId != access.SessionId) return CanvasMcpToolResponse.Failure("mcp", "登录会话已变化，请重新读取。", "session_changed");
                return CanvasMcpToolResponse.Success(tool,
                _lastResult == null ? "暂无操作记录" : "已获取最近操作结果", _lastResult);
            }
        }
    }
}
