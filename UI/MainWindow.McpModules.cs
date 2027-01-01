using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.Automation;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private YongMuMcpToolRegistry CreateYongMuMcpRegistry()
        {
            var registry = new YongMuMcpToolRegistry(feature =>
                _mainWindowServices.GetRequired<ImageColorChanger.Services.Licensing.IFeatureGate>().Check(feature));
            registry.Register(CreateYongMuApplicationModule(registry));
            registry.Register(CreateYongMuTextEditorModule());
            registry.Register(CreateYongMuSlidesModule());
            registry.Register(CreateYongMuScoreModule());
            registry.Register(CreateWorkspaceMcpModule("media", YongMuWorkspaceTools.Library(), ExecuteMcpMediaAsync));
            registry.Register(CreateWorkspaceMcpModule("bible", YongMuWorkspaceTools.Bible(), ExecuteMcpBibleAsync));
            registry.Register(CreateWorkspaceMcpModule("projection", YongMuWorkspaceTools.Projection(), ExecuteMcpProjectionAsync));
            registry.Register(CreateWorkspaceMcpModule("ndi", YongMuWorkspaceTools.Ndi(), ExecuteMcpNdiAsync, ImageColorChanger.Services.Licensing.PremiumFeature.Ndi));
            registry.Register(CreateWorkspaceMcpModule("ai-panel", YongMuWorkspaceTools.Ai(), ExecuteMcpAiPanelAsync, ImageColorChanger.Services.Licensing.PremiumFeature.AiPanel));
            registry.Register(CreateWorkspaceMcpModule("caption", YongMuWorkspaceTools.Caption(), ExecuteMcpCaptionAsync, ImageColorChanger.Services.Licensing.PremiumFeature.LiveCaption));
            registry.Register(CreateWorkspaceMcpModule("ui-actions", YongMuUiActionTools.GetDefinitions(), ExecuteMcpUiActionsAsync));
            registry.Register(CreateWorkspaceMcpModule("lyrics", YongMuCompletionTools.Lyrics(), ExecuteMcpLyricsAsync, ImageColorChanger.Services.Licensing.PremiumFeature.Lyrics));
            registry.Register(CreateWorkspaceMcpModule("transport", YongMuCompletionTools.Transport(), ExecuteMcpTransportAsync));
            registry.Register(CreateWorkspaceMcpModule("split", YongMuCompletionTools.Split(), ExecuteMcpSplitAsync, ImageColorChanger.Services.Licensing.PremiumFeature.Slides));
            registry.Register(CreateWorkspaceMcpModule("transfer", YongMuCompletionTools.Transfer(), ExecuteMcpTransferAsync, ImageColorChanger.Services.Licensing.PremiumFeature.Slides));
            var assistant = YongMuAssistantTools.GetDefinitions();
            registry.Register(new YongMuMcpModule("assistant", assistant.Where(t => t.Name != "search_online_scores").ToArray(),
                new Dictionary<string, Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>>>
                {
                    ["list_skills"] = (call, ct) => Task.FromResult(CanvasMcpToolResponse.Success(call.Tool, "已读取内置技能目录", YongMuAssistantTools.ListSkills())),
                    ["get_skill"] = (call, ct) => Task.FromResult(CanvasMcpToolResponse.Success(call.Tool, "已读取操作技能", YongMuAssistantTools.GetSkill(call.Arguments))),
                }));
            registry.Register(new YongMuMcpModule("online-scores", assistant.Where(t => t.Name == "search_online_scores").ToArray(),
                new Dictionary<string, Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>>>
                {
                    ["search_online_scores"] = (call, ct) => CanvasMcpOnlineScoreSearch.SearchAsync(call, GetOnlineScoreClient, ct)
                }));
            registry.Seal();
            registry.SetEnabledModules(null);
            return registry;
        }

        private IYongMuMcpModule CreateYongMuApplicationModule(YongMuMcpToolRegistry registry) => new YongMuMcpModule(
            "application", YongMuApplicationTools.GetDefinitions(),
            new Dictionary<string, Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>>>
            {
                ["get_app_state"] = (call, ct) => Task.FromResult(CanvasMcpToolResponse.Success(call.Tool, "已获取软件状态", BuildCanvasMcpAppState())),
                ["get_preview_image"] = (call, ct) => Task.FromResult(CaptureCanvasMcpPreview(call.Tool)),
                ["get_last_operation_result"] = (call, ct) => Task.FromResult(registry.GetLastOperationResult(call.Tool)),
                ["get_module_actions"] = (call, ct) => Task.FromResult(CanvasMcpToolResponse.Success(call.Tool, "已读取模块操作目录",
                    registry.GetModuleActions(CanvasMcpArguments.GetRequiredString(call.Arguments, "module")))),
                ["get_capabilities"] = (call, ct) => Task.FromResult(CanvasMcpToolResponse.Success(call.Tool, "已读取功能模块与布局能力", new
                {
                    modules = registry.GetModules(), skills = registry.IsEnabled("assistant") ? YongMuAssistantTools.ListSkills() : null,
                    canvas = registry.IsEnabled("slides") ? McpSlides.Canvas() : null,
                    discovery = new { tool = "get_module_actions", note = "每个模块返回实际已绑定操作、结构化参数、效果标记和逐操作权限；未接入操作不在目录中。" },
                    completeUi = !registry.IsEnabled("ui-actions") ? null : new { catalogTool = "get_function_catalog", coverageTool = "get_function_coverage", actionsTool = "get_ui_actions",
                        invokeTool = registry.AllEnabled ? "invoke_ui_action" : null, parametersTool = registry.AllEnabled ? "set_ui_value" : null, operationTool = "get_ui_operation",
                        nativeCommandAndEvents = true, coordinatesRequired = false, bypassDisabledControls = false, readsCredentials = false,
                        note = "全界面声明与运行时语义适配；先读取真实id/状态再调用。账号/原生文件选择需用户交互，自定义事件用直接业务工具，异步结果不假报完成。" },
                    slides = !registry.IsEnabled("slides") ? null : new { available = IsPremiumFeatureAllowed(ImageColorChanger.Services.Licensing.PremiumFeature.Slides),
                        projectManagement = true, pageManagement = true, elementEditing = true, backgroundPreview = true,
                        previewUnsupported = new[] { "video", "split", "dynamic-components" },
                        customProjectCanvasSize = false, maximumOperations = 100, maximumElementsPerPage = 500,
                        automaticTextFit = false, undoHistory = false },
                    onlineSearch = !registry.IsEnabled("online-scores") ? null : new { provider = "shigeben", tool = "search_online_scores", requiresInternet = true,
                        modes = new[] { "name", "lyrics" }, kinds = new[] { "all", "structured", "image" }, metadataOnly = true },
                    authorization = new { sameAccountAsUi = true, checkedOnEveryCall = true, mcpKeyIsNotFeatureLicense = true,
                        note = "MCP KEY 仅用于连接；受保护模块复用当前账号的 IFeatureGate，每次调用重新验证登录与签名授权。" },
                    extension = "所有业务动作按模块接入同一目录，UI/AI共用业务实现与账号权限；内置技能随程序集发布。当前接入范围以 modules 为准。"
                }))
            });

        private IYongMuMcpModule CreateYongMuTextEditorModule() => new YongMuMcpModule(
            "text-editor", YongMuTextEditorTools.GetDefinitions(),
            new Dictionary<string, Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>>>
            {
                ["get_text_editor_state"] = (call, ct) => Task.FromResult(CanvasMcpToolResponse.Success(call.Tool, "已获取幻灯片编辑状态", BuildCanvasMcpTextEditorState())),
                ["select_textbox"] = (call, ct) => Task.FromResult(SelectCanvasMcpTextBox(call.Tool, call.Arguments)),
                ["move_textbox"] = (call, ct) => Task.FromResult(MoveCanvasMcpTextBox(call.Tool, call.Arguments)),
                ["enter_textbox_edit_mode"] = (call, ct) => Task.FromResult(EnterCanvasMcpTextBoxEditMode(call.Tool, call.Arguments)),
                ["set_textbox_text"] = (call, ct) => Task.FromResult(SetCanvasMcpTextBoxText(call.Tool, call.Arguments)),
                ["save_text_editor_state"] = (call, ct) => SaveCanvasMcpTextEditorStateAsync(call.Tool, ct)
            }, ImageColorChanger.Services.Licensing.PremiumFeature.Slides);

        private IYongMuMcpModule CreateYongMuScoreModule() => new YongMuMcpModule(
            "scores", YongMuScoreTools.GetDefinitions(),
            new Dictionary<string, Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>>>
            {
                ["get_score_folders"] = (call, ct) => Task.FromResult(CanvasMcpToolResponse.Success(call.Tool, "已读取本地创作目录", GetCanvasMcpScoreFolders())),
                ["list_structured_scores"] = (call, ct) => ListCanvasMcpScoresAsync(call.Tool, call.Arguments, ct),
                ["preview_structured_score"] = (call, ct) => PreviewCanvasMcpNewScoreAsync(call.Tool, call.Arguments, ct),
                ["create_structured_score"] = (call, ct) => CreateCanvasMcpNewScoreAsync(call.Tool, call.Arguments, ct),
                ["get_structured_score_state"] = (call, ct) => GetCanvasMcpScoreStateAsync(call.Tool, call.Arguments, ct),
                ["set_structured_score_notation"] = (call, ct) => SetCanvasMcpScoreNotationAsync(call.Tool, call.Arguments, ct),
                ["set_structured_score_layout"] = (call, ct) => SetCanvasMcpScoreLayoutAsync(call.Tool, call.Arguments, ct),
                ["show_structured_score_page"] = (call, ct) => ShowCanvasMcpScorePageAsync(call.Tool, call.Arguments, ct),
                ["preview_structured_score_edit"] = (call, ct) => PreviewCanvasMcpScoreEditAsync(call.Tool, call.Arguments, ct, false),
                ["get_structured_score_canvas"] = (call, ct) => GetCanvasMcpScoreCanvasAsync(call.Tool, call.Arguments, ct),
                ["preview_structured_score_canvas_edit"] = (call, ct) => PreviewCanvasMcpScoreEditAsync(call.Tool, call.Arguments, ct, true),
                ["commit_structured_score_edit"] = (call, ct) => CommitCanvasMcpScoreEditAsync(call.Tool, call.Arguments, ct),
                ["undo_structured_score_edit"] = (call, ct) => UndoCanvasMcpScoreEditAsync(call.Tool, call.Arguments, ct)
            });
    }
}
