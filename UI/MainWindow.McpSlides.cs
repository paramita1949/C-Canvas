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
            () => new CanvasDbContext(DatabaseManagerService.GetDatabasePath()), CheckCanvasMcpSlideWrite, GetCanvasMcpSlideSize);

        private (double Width, double Height) GetCanvasMcpSlideSize()
        {
            // 现有编辑器按全局比例工作，不能把项目历史元数据冒充实际布局尺寸。
            if (EditorCanvas != null && double.IsFinite(EditorCanvas.Width) && EditorCanvas.Width > 0 &&
                double.IsFinite(EditorCanvas.Height) && EditorCanvas.Height > 0) return (EditorCanvas.Width, EditorCanvas.Height);
            return _configManager.CanvasAspectRatio == "16:9" ? (1600, 900) : (960, 720);
        }
        private void CheckCanvasMcpSlideWrite(int projectId)
        {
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
            var handlers = YongMuSlideTools.GetDefinitions().ToDictionary(d => d.Name,
                d => (Func<CanvasMcpToolCall, CancellationToken, Task<CanvasMcpToolResponse>>)ExecuteCanvasMcpSlideAsync);
            return new YongMuMcpModule("slides", YongMuSlideTools.GetDefinitions(), handlers, PremiumFeature.Slides);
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
            bool write = call.Tool is not ("list_slide_projects" or "get_slide_project" or "list_slides" or "get_slide_state");
            if (!write) return CanvasMcpToolResponse.Success(call.Tool, "已读取幻灯片状态", data);
            bool synchronized = false; string refreshError = null;
            try
            {
                LoadTextProjectsToTree();
                if (_currentTextProject?.Id == projectId)
                {
                    CheckCanvasMcpSlideWrite(projectId);
                    _currentTextProject = await _textProjectService.LoadProjectAsync(projectId);
                    await RefreshSlideList();
                    if (_currentSlide != null && (call.Tool is "update_slide" or "apply_slide_elements") &&
                        _currentSlide.Id == CanvasMcpArguments.GetRequiredInt32(call.Arguments, "slideId"))
                    {
                        CheckCanvasMcpSlideWrite(projectId);
                        var current = await _textProjectService.GetSlideByIdAsync(_currentSlide.Id);
                        await LoadSlide(current);
                    }
                    synchronized = true;
                }
            }
            catch (Exception ex) { refreshError = ex.Message; }
            return CanvasMcpToolResponse.Success(call.Tool, refreshError == null ? "幻灯片修改已保存" : "修改已保存，编辑器刷新尚未完成",
                new { saved = true, result = data, editorSynchronized = synchronized, refreshError });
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
            var snapshot = await McpSlides.ReadSlideAsync(CanvasMcpArguments.GetRequiredInt32(call.Arguments, "projectId"),
                CanvasMcpArguments.GetRequiredInt32(call.Arguments, "slideId"), ct);
            var slide = snapshot.Slide;
            if (slide.VideoBackgroundEnabled || slide.SplitMode >= 0)
                return CanvasMcpToolResponse.Failure(call.Tool, "后台预览当前支持普通文本、静态背景与渐变；视频/分割页请在程序内查看。", "preview_mode_unavailable");
            var size = GetCanvasMcpSlideSize();
            var canvas = new WpfCanvas { Width = size.Width, Height = size.Height, ClipToBounds = true, Background = BuildSlideBackgroundBrush(slide) };
            if (!string.IsNullOrWhiteSpace(slide.BackgroundImagePath))
            {
                var source = SkiaWpfHelper.LoadBitmapSource(slide.BackgroundImagePath) ?? throw new InvalidOperationException("背景图片读取失败。");
                canvas.Background = new ImageBrush(source) { Stretch = Stretch.Fill };
            }
            try
            {
                foreach (var element in slide.Elements.OrderBy(e => e.ZIndex))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!string.IsNullOrEmpty(element.ComponentType))
                        return CanvasMcpToolResponse.Failure(call.Tool, "该页面含动态组件，请在程序内查看完整效果。", "preview_component_unavailable");
                    var box = new DraggableTextBox(element); box.HideDecorations();
                    var font = FindFontFamilyByName(element.FontFamily); if (font != null) box.ApplyFontFamily(font);
                    WpfCanvas.SetLeft(box, element.X); WpfCanvas.SetTop(box, element.Y); System.Windows.Controls.Panel.SetZIndex(box, element.ZIndex);
                    canvas.Children.Add(box);
                }
                canvas.Measure(new System.Windows.Size(size.Width, size.Height));
                canvas.Arrange(new Rect(0, 0, size.Width, size.Height)); canvas.UpdateLayout();
                double scale = Math.Min(1, 1600 / Math.Max(size.Width, size.Height));
                int width = Math.Max(1, (int)(size.Width * scale)), height = Math.Max(1, (int)(size.Height * scale));
                var visual = new DrawingVisual();
                using (var drawing = visual.RenderOpen()) drawing.DrawRectangle(new VisualBrush(canvas), null, new Rect(0, 0, width, height));
                var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var bytes = new MemoryStream(); encoder.Save(bytes);
                return CanvasMcpToolResponse.Success(call.Tool, "已渲染目标页面（未切换主画面）", new CanvasMcpPreviewImage
                { Width = width, Height = height, Base64Png = Convert.ToBase64String(bytes.ToArray()), Title = slide.Title, Saved = false,
                    ExpectedStateSha256 = McpSlides.SlideHash(snapshot.Project, slide) });
            }
            finally { canvas.Children.Clear(); }
        }
    }
}
