using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageColorChanger.Database;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.Services.Licensing;
using ImageColorChanger.UI.Controls;
using ImageColorChanger.Utils;
using WpfCanvas = System.Windows.Controls.Canvas;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private CanvasMcpSlideService _canvasMcpSlides;
        private CanvasMcpSlideService McpSlides => _canvasMcpSlides ??= new CanvasMcpSlideService(
            () => new CanvasDbContext(DatabaseManagerService.GetDatabasePath()), CheckCanvasMcpSlideWrite, GetCanvasMcpSlideSize,
            () => { var access = CheckCanvasMcpAccountAccess(); return access.IsAllowed ? access.SessionId : null; },
            (projectId, slideIds) => { if (_currentTextProject?.Id == projectId && _currentSlide != null && slideIds.Contains(_currentSlide.Id))
                throw new InvalidOperationException("操作将删除当前打开页，请先切换页面再操作。"); },
            new ImageColorChanger.Services.TextEditor.Rendering.SlideLayoutQualityService(CreateMcpDetachedTextBox),
            () => { var access = CheckCanvasMcpAccountAccess(); return access.IsAllowed ? access.OwnerId : null; });

        private (double Width, double Height) GetCanvasMcpSlideSize()
        {
            // 现有编辑器按全局比例工作，不能把项目历史元数据冒充实际布局尺寸。
            if (EditorCanvas != null && double.IsFinite(EditorCanvas.Width) && EditorCanvas.Width > 0 &&
                double.IsFinite(EditorCanvas.Height) && EditorCanvas.Height > 0) return (EditorCanvas.Width, EditorCanvas.Height);
            return _configManager.CanvasAspectRatio == "16:9" ? (1600, 900) : (960, 720);
        }
        private void CheckCanvasMcpSlideWrite(int projectId)
        {
            _yongmuMcpRegistry.RequireCurrentCallAccess();
            var access = CheckCanvasMcpAccountAccess();
            if (!access.IsAllowed) throw new UnauthorizedAccessException(access.UserMessage);
            if (!IsPremiumFeatureAllowed(PremiumFeature.Slides)) throw new InvalidOperationException("幻灯片功能尚未启用。");
            if (projectId > 0 && _lockedProjectionProjectId == projectId &&
                (_projectionManager?.IsProjectionActive == true || _isProjectionLocked))
                throw new InvalidOperationException("目标项目是当前锁定的投影内容，请先结束投影再编辑。");
            if (_currentTextProject?.Id != projectId) return;
            if (_isSwitchingSlide || _textBoxes.Any(tb => tb.IsInEditMode)) throw new InvalidOperationException("本地编辑器正在编辑或切换页面，请结束编辑后重试。");
            if (BtnSaveTextProject?.Background is SolidColorBrush brush && brush.Color == Colors.LightGreen)
                throw new InvalidOperationException("本地页面有未保存内容，请先保存再重新读取状态。");
            if (_projectionManager?.IsProjectionActive == true || _isProjectionLocked)
                throw new InvalidOperationException("当前项目正在投影或锁定，请先结束投影再编辑；其他项目可后台编辑。");
        }
        private IYongMuMcpModule CreateYongMuSlidesModule()
        {
            var slideDefinitions = YongMuSlideTools.GetDefinitions();
            var controlDefinitions = YongMuSlideControlTools.GetDefinitions();
            var previewDefinitions = YongMuSlidePreviewTools.GetDefinitions();
            var definitions = slideDefinitions.Concat(controlDefinitions).Concat(previewDefinitions).ToArray();
            var handlers = slideDefinitions.ToDictionary(d => d.Name,
                d => (Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>>)ExecuteCanvasMcpSlideAsync);
            foreach (var definition in controlDefinitions) handlers.Add(definition.Name, ExecuteMcpSlideControlAsync);
            foreach (var definition in previewDefinitions) handlers.Add(definition.Name, ExecuteMcpSlidePreviewAsync);
            handlers["preview_slide"] = ExecuteMcpSlidePreviewAsync;
            return new YongMuMcpModule("slides", definitions, handlers, PremiumFeature.Slides);
        }
        private async Task<CanvasMcpToolResponse> ExecuteCanvasMcpSlideAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            if (!IsPremiumFeatureAllowed(PremiumFeature.Slides))
                return CanvasMcpToolResponse.Failure(call.Tool, "幻灯片功能尚未启用。", "feature_unavailable");
            if (call.Tool == "preview_slide") return await PreviewCanvasMcpSlideAsync(call, ct);
            if (call.Tool == "open_slide") return await OpenCanvasMcpSlideAsync(call, ct);
            int projectId = call.Arguments.TryGetProperty("projectId", out _) ? CanvasMcpArguments.GetRequiredInt32(call.Arguments, "projectId") : 0;
            if (call.Tool == "delete_slide_project" && _currentTextProject?.Id == projectId)
                return CanvasMcpToolResponse.Failure(call.Tool, "项目当前已打开，请先关闭该项目再删除。", "active_project");
            if (call.Tool == "delete_slide" && _currentSlide?.Id == CanvasMcpArguments.GetRequiredInt32(call.Arguments, "slideId"))
                return CanvasMcpToolResponse.Failure(call.Tool, "页面当前已打开，请先切换到其他页面再删除。", "active_slide");
            var data = await McpSlides.ExecuteAsync(call.Tool, call.Arguments, ct);
            bool write = call.Tool is not ("list_slide_projects" or "get_slide_project" or "list_slides" or "get_slide_state" or "get_slide_notice" or "get_slide_library_state" or "get_slide_edit_history" or "validate_slide_project");
            if (!write) return CanvasMcpToolResponse.Success(call.Tool, "已读取幻灯片状态", data);
            var resultJson = JsonSerializer.SerializeToElement(data, CanvasMcpJsonRpcRouter.JsonOptions);
            int refreshProjectId = resultJson.TryGetProperty("project", out var resultProject) && resultProject.TryGetProperty("project", out var projectScalars)
                ? projectScalars.GetProperty("id").GetInt32() : projectId;
            var finishing = await FinishMcpSlideWriteAsync(call, data, refreshProjectId, ct);
            bool synchronized = false; string refreshError = null;
            try
            {
                await LoadTextProjectsToTreeAsync(++_textProjectTreeLoadToken);
                if (_currentTextProject?.Id == refreshProjectId)
                {
                    CheckCanvasMcpSlideWrite(refreshProjectId);
                    _currentTextProject = await _textProjectService.LoadProjectAsync(refreshProjectId);
                    await RefreshSlideList();
                    if (_currentSlide != null)
                    {
                        CheckCanvasMcpSlideWrite(refreshProjectId);
                        var current = await _textProjectService.GetSlideByIdAsync(_currentSlide.Id);
                        if (current != null) await LoadSlide(current);
                    }
                    synchronized = true;
                }
            }
            catch (Exception ex) { refreshError = ex.Message; }
            bool production = call.Tool is "create_slide_deck" or "finalize_slide_project";
            bool reused = resultJson.TryGetProperty("reused", out var reuse) && reuse.GetBoolean();
            bool constructionApplied = resultJson.TryGetProperty("constructionApplied", out var applied) && applied.GetBoolean();
            bool targetCompleted = !reused || constructionApplied;
            var responseData = new { saved = true, result = data, editorSynchronized = synchronized, refreshError,
                thumbnails = finishing, productionComplete = production && targetCompleted && finishing.Completed && finishing.LayoutPassed && refreshError == null,
                nextStep = production && targetCompleted && finishing.Completed && finishing.LayoutPassed ? "preview_slide_project" :
                    refreshProjectId > 0 ? "读取get_slide_project的最新哈希，再finalize_slide_project；保留原项目，不重复创建。" : null };
            if (!finishing.Completed || production && (!finishing.LayoutPassed || !targetCompleted))
                return CanvasMcpToolResponse.Failure(call.Tool, reused ? "已复用同名项目，未覆盖原内容；请继续编辑后完成制作。" :
                    "数据已保存，缩略图或排版收尾尚未完成，请按返回状态修正原项目，不重复新建。", "slide_finish_incomplete", responseData);
            return CanvasMcpToolResponse.Success(call.Tool, refreshError == null ?
                reused && !constructionApplied ? "已复用指定项目，未重复创建" : production ? "幻灯片已保存并生成全部缩略图" : "幻灯片修改已保存，缩略图已更新" : "修改已保存，编辑器刷新尚未完成", responseData);
        }

        private async Task<CanvasMcpToolResponse> OpenCanvasMcpSlideAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            int projectId = CanvasMcpArguments.GetRequiredInt32(call.Arguments, "projectId");
            int slideId = CanvasMcpArguments.GetRequiredInt32(call.Arguments, "slideId");
            if (_projectionManager?.IsProjectionActive == true || _isProjectionLocked)
                return CanvasMcpToolResponse.Failure(call.Tool, "当前正在投影或锁定，请先结束投影再切换画面。", "projection_active");
            CheckCanvasMcpSlideWrite(_currentTextProject?.Id ?? 0);
            var snapshot = await McpSlides.ReadSlideAsync(projectId, slideId, ct);
            CheckCanvasMcpSlideWrite(_currentTextProject?.Id ?? 0); ct.ThrowIfCancellationRequested();
            ResetViewStateForTextEditor(); _currentTextProject = snapshot.Project; ShowTextEditor();
            _isRevertingSlideSelection = true;
            try
            {
                await LoadSlideList();
                SlideListBox.SelectedItem = (SlideListBox.ItemsSource as IEnumerable<ImageColorChanger.Database.Models.Slide>)?.FirstOrDefault(s => s.Id == slideId);
            }
            finally { _isRevertingSlideSelection = false; }
            await LoadSlide(snapshot.Slide);
            bool opened = _currentSlide?.Id == slideId && _textBoxes.Count == snapshot.Slide.Elements.Count;
            return opened ? CanvasMcpToolResponse.Success(call.Tool, "页面已打开", new { opened, projectId, slideId, state = BuildCanvasMcpTextEditorState() })
                : CanvasMcpToolResponse.Failure(call.Tool, "页面加载尚未完成，请检查本地编辑器。", "open_incomplete");
        }

        private async Task<CanvasMcpToolResponse> PreviewCanvasMcpSlideAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            return await ExecuteMcpSlidePreviewAsync(call, ct);

        }


    }
}
