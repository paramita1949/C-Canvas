using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.Automation;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private YongMuMcpToolRegistry CreateYongMuMcpRegistry()
        {
            var registry = new YongMuMcpToolRegistry();
            registry.Register(CreateYongMuApplicationModule(registry));
            registry.Register(CreateYongMuTextEditorModule());
            registry.Register(CreateYongMuScoreModule());
            registry.Seal();
            return registry;
        }

        private IYongMuMcpModule CreateYongMuApplicationModule(YongMuMcpToolRegistry registry) => new YongMuMcpModule(
            "application", YongMuApplicationTools.GetDefinitions(),
            new Dictionary<string, Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>>>
            {
                ["get_app_state"] = (call, ct) => Task.FromResult(CanvasMcpToolResponse.Success(call.Tool, "已获取软件状态", BuildCanvasMcpAppState())),
                ["get_preview_image"] = (call, ct) => Task.FromResult(CaptureCanvasMcpPreview(call.Tool)),
                ["get_last_operation_result"] = (call, ct) => Task.FromResult(registry.GetLastOperationResult(call.Tool))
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
            });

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
