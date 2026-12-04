using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Input;
using ImageColorChanger.Services.OnlineScores;
using SkiaSharp;
using Size = System.Windows.Size;
using Panel = System.Windows.Controls.Panel;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MessageBox = System.Windows.MessageBox;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private StructuredScoreCanvasEditor _scoreCanvas;
        private StructuredScoreDocument _scoreCanvasDocument;
        private ScoreCanvasAdorner _scoreCanvasAdorner;
        private AdornerLayer _scoreCanvasLayer;
        private CancellationTokenSource _scoreCanvasPreparing;
        private bool _scoreCanvasSaving, _scoreCanvasClosingWindow;

        private async void StructuredScoreCanvas_Click(object sender, RoutedEventArgs e)
        {
            if (_scoreCanvas != null) { await FinishScoreCanvasAsync(); return; }
            if (_scoreCanvasPreparing != null || _structuredScore == null || _structuredShowingImage) return;
            var anchor = _structuredScoreAnchor; var version = _structuredScoreVersion;
            var cancellation = new CancellationTokenSource(); _scoreCanvasPreparing = cancellation;
            IReadOnlyList<StructuredScoreCanvasPage> pages = null;
            try
            {
                await StopStructuredScoreTransportAsync(); await StopCompositePlaybackAsync();
                var document = CloneStructuredScore(_structuredScore); document.CanvasEdits ??= new();
                var ink = StructuredScoreDocument.ParseTextColor(StructuredEditorDefaultTextColor());
                pages = await Task.Run(() => document.CreateCanvas(ink, cancellation.Token));
                if (cancellation.IsCancellationRequested || anchor != _structuredScoreAnchor || version != _structuredScoreVersion) return;
                _scoreCanvasLayer = AdornerLayer.GetAdornerLayer(ImageDisplay);
                if (_scoreCanvasLayer == null) throw new ScoreIntegrationException("图片编辑层尚未就绪，请稍后再试。");
                var background = StructuredScoreDocument.ParseTextColor(_configManager.ImageBackgroundColor);
                _scoreCanvasDocument = document;
                _scoreCanvas = new(pages, document.CanvasEdits, document.CanvasProfileKey(), background, document.Page) { InheritedColor = StructuredEditorDefaultTextColor(), SettingsStore = _uiSettingsStore }; pages = null;
                _scoreCanvas.SaveRequested = SaveScoreCanvasAsync;
                _scoreCanvas.CloseRequested += async (_, _) => await FinishScoreCanvasAsync();
                _scoreCanvas.PageChanged += async (_, _) =>
                {
                    var editor = _scoreCanvas; var view = _structuredCurrentView;
                    if (editor == null || view == null) return;
                    int targetPage = editor.PageIndex;
                    try
                    {
                        await view.PrepareFrame(targetPage);
                        if (ReferenceEquals(editor, _scoreCanvas) && ReferenceEquals(view, _structuredCurrentView) && editor.PageIndex == targetPage)
                        { ShowStructuredScorePage(view, targetPage); }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { if (ReferenceEquals(editor, _scoreCanvas)) ShowStatus("画布翻页未完成：" + ex.Message); }
                };
                _scoreCanvasAdorner = new ScoreCanvasAdorner(ImageDisplay, _scoreCanvas.Surface);
                _scoreCanvasLayer.Add(_scoreCanvasAdorner);
                var tools = _scoreCanvas.Toolbar; tools.HorizontalAlignment = HorizontalAlignment.Center; tools.VerticalAlignment = VerticalAlignment.Top;
                tools.Margin = new Thickness(12, 92, 12, 0); Panel.SetZIndex(tools, 320); ImageViewingSurface.Children.Add(tools);
                ImageViewingSurface.SizeChanged += ScoreCanvasHost_SizeChanged; StructuredScoreBar.SizeChanged += ScoreCanvasHost_SizeChanged; tools.SizeChanged += ScoreCanvasHost_SizeChanged;
                StructuredScoreBar.Visibility = Visibility.Visible; StructuredScoreBar.IsEnabled = false;
                ScoreCanvasHost_SizeChanged(null, null);
                _scoreCanvas.Surface.Focus(); ShowStatus("画布编辑：顶部数字直接改大小，回车应用；拖动粉色线自动对齐，Alt 自由移动。保存只修改显示布局。");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { DisposeScoreCanvas(); ShowStatus("画布未打开：" + ex.Message); }
            finally { if (pages != null) foreach (var page in pages) page.Dispose(); if (ReferenceEquals(_scoreCanvasPreparing,cancellation)) _scoreCanvasPreparing = null; cancellation.Dispose(); }
        }

        private void ScoreCanvasHost_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_scoreCanvas == null) return;
            double top = StructuredScoreBar.Margin.Top + Math.Max(44, StructuredScoreBar.ActualHeight) + 8;
            _scoreCanvas.Toolbar.Margin = new Thickness(12, top, 12, 0);
            _scoreCanvas.Toolbar.MaxWidth = Math.Max(180, ImageViewingSurface.ActualWidth - 24);
        }

        private async Task<bool> SaveScoreCanvasAsync()
        {
            if (_scoreCanvas == null || _scoreCanvasSaving || _scoreCanvasDocument?.Id != _structuredScore?.Id) return false;
            _scoreCanvasSaving = true;
            var activeEditor=_scoreCanvas;activeEditor.SetInteractionEnabled(false);
            try
            {
                var editor = _scoreCanvas; var document = CloneStructuredScore(_scoreCanvasDocument);
                document.Page = editor.PageIndex; document.CanvasEdits = await editor.CreateSavedEditsAsync(document);
                if (!await ApplyStructuredScoreAsync(document)) return false;
                if (ReferenceEquals(editor, _scoreCanvas)) { _scoreCanvasDocument = document; editor.MarkSaved(document.CanvasEdits); }
                ShowStatus("画布布局已写入歌谱；原始谱文保留。文件携带元素外观，不依赖另一电脑的字体配置。");
                return true;
            }
            catch(Exception ex){ShowStatus("画布未保存，原文件和草稿保留："+ex.Message);return false;}
            finally { _scoreCanvasSaving = false; if(ReferenceEquals(activeEditor,_scoreCanvas)) activeEditor.SetInteractionEnabled(true); }
        }

        private async Task<bool> FinishScoreCanvasAsync()
        {
            if (_scoreCanvasSaving) return false;
            _scoreCanvasPreparing?.Cancel();
            var editor = _scoreCanvas;
            if (editor == null) return true;
            if (editor.IsDirty)
            {
                var answer = MessageBox.Show(this,"画布布局尚未保存。\n是：保存后退出；否：放弃本次修改；取消：继续编辑。","画布编辑",MessageBoxButton.YesNoCancel,MessageBoxImage.Question);
                if (answer == MessageBoxResult.Cancel) return false;
                if (answer == MessageBoxResult.Yes && !await SaveScoreCanvasAsync()) return false;
            }
            DisposeScoreCanvas(); return true;
        }

        private void DisposeScoreCanvas()
        {
            _scoreCanvasPreparing?.Cancel();
            if (_scoreCanvasAdorner != null) _scoreCanvasLayer?.Remove(_scoreCanvasAdorner);
            _scoreCanvasAdorner = null; _scoreCanvasLayer = null;
            if (_scoreCanvas != null)
            {
                ImageViewingSurface.Children.Remove(_scoreCanvas.Toolbar);
                ImageViewingSurface.SizeChanged -= ScoreCanvasHost_SizeChanged; StructuredScoreBar.SizeChanged -= ScoreCanvasHost_SizeChanged; _scoreCanvas.Toolbar.SizeChanged -= ScoreCanvasHost_SizeChanged; _scoreCanvas.Dispose(); _scoreCanvas = null;
            }
            _scoreCanvasDocument = null;
            if (StructuredScoreBar != null) { StructuredScoreBar.IsEnabled = true; StructuredScoreBar.ClearValue(VisibilityProperty); }
        }

        private async Task FinishScoreCanvasForWindowAsync()
        {
            if (await FinishScoreCanvasAsync()) { _scoreCanvasClosingWindow = true; Close(); }
        }

        /// <summary>Adorn the actual Image, not a second preview. WPF supplies its scrolling, zoom and DPI transform.</summary>
        private sealed class ScoreCanvasAdorner : Adorner
        {
            private readonly UIElement content;
            private readonly VisualCollection children;
            public ScoreCanvasAdorner(UIElement image, FrameworkElement surface) : base(image)
            { content = surface; children = new VisualCollection(this) { surface }; ClipToBounds = true; }
            protected override int VisualChildrenCount => children.Count;
            protected override Visual GetVisualChild(int index) => children[index];
            protected override Size MeasureOverride(Size available) { content.Measure(AdornedElement.RenderSize); return AdornedElement.RenderSize; }
            protected override Size ArrangeOverride(Size finalSize) { content.Arrange(new Rect(AdornedElement.RenderSize)); return finalSize; }
        }
    }
}
