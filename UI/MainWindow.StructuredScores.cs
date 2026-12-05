using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ImageColorChanger.Services.OnlineScores;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private StructuredScoreDocument _structuredScore;
        private IReadOnlyList<string> _structuredScorePages;
        private string _structuredScoreAnchor;
        private long _structuredScoreVersion;
        private long _structuredOpenVersion;
        private CancellationTokenSource _structuredOpenCancellation;
        private bool _structuredScoreForcedOriginal;
        private bool _originalModeBeforeStructuredScore;
        private string _structuredScoreOriginalPath;
        private Core.OriginalDisplayMode _originalDisplayModeBeforeStructuredScore;
        private Core.OriginalDisplayMode? _structuredScoreOriginalDisplayMode;
        private double _zoomBeforeStructuredScore;
        private sealed class StructuredScoreView
        {
            public StructuredScoreDocument Document { get; init; }
            public string RenderStyleKey { get; init; }
            public IReadOnlyList<string> Paths { get; init; }
            public IReadOnlyList<Core.ImageProcessor.PreparedImage> Frames { get; init; }
            // 悬浮入口仅允许实际能合成一页的多节同旋律谱，不等于解析器的“存在同旋律歌词”。
            public bool CanCombine { get; init; }
            public Func<int, Task<Core.ImageProcessor.PreparedImage>> PrepareFrame { get; init; }
            public Task Rendering { get; init; }
        }
        private Dictionary<string, Task<StructuredScoreView>> _structuredViews = new();
        private CancellationTokenSource _structuredViewCancellation = new();
        private StructuredScoreView _structuredCurrentView, _structuredPreparedView;
        private string _structuredPreparedAnchor, _structuredPreparedFileKey;
        private bool _structuredPreparedFolderPaginationLocked;
        private long _structuredSwitchVersion;
        private CancellationTokenSource _structuredWarmCancellation;
        private bool _structuredRendererWarmupStarted;
        private CancellationTokenSource _structuredRendererWarmupCancellation;
        private Task _structuredRendererWarmupTask;
        private StructuredScoreLayout? _structuredButtonLayout;
        private bool? _structuredButtonCanCombine;
        private int _structuredPageButtonIndex = -1;
        private SemaphoreSlim _structuredWriteGate = new(1, 1);
        private bool _structuredShowingImage, _structuredImageLoading;
        private CancellationTokenSource _structuredImageCancellation;
        private Core.ImageProcessor.PreparedImage _structuredImageFrame;
        private string _structuredImageFrameAnchor;
        private bool SelectionColorEffectEnabled => _isColorEffectEnabled;

        private bool CanShowStructuredScoreImage()
        {
            if (_structuredScore?.ShigebenId is not > 0 || string.IsNullOrEmpty(_structuredScoreAnchor) ||
                _structuredScoreAnchor != _imagePath) return false;
            if (_onlineScoreStorageSettings == null && _mainWindowServices == null) return false;
            // 来源由在线存储映射判断，不能仅凭文件里的外部ID把自定义导入也当作在线库。
            try { return GetOnlineScoreStorageSettings().IsLibraryDirectory(Path.GetDirectoryName(_structuredScoreAnchor)); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("在线歌谱来源未能确认：" + ex.Message);
                return false;
            }
        }

        private void UpdateStructuredScoreActions()
        {
            bool available = CanShowStructuredScoreImage();
            if (StructuredScoreImageButton != null)
            {
                StructuredScoreImageButton.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
                StructuredScoreImageButton.IsEnabled = available && !_structuredImageLoading;
                StructuredScoreImageButton.Content = _structuredImageLoading ? "获取图片…" : "显示图片";
                System.Windows.Controls.Primitives.Selector.SetIsSelected(StructuredScoreImageButton, _structuredShowingImage);
            }
            if (StructuredScorePreviousButton != null) StructuredScorePreviousButton.IsEnabled = !_structuredShowingImage;
            if (StructuredScoreNextButton != null) StructuredScoreNextButton.IsEnabled = !_structuredShowingImage;
            UpdateStructuredScorePageNumbers();
        }

        private void UpdateStructuredScorePageNumbers()
        {
            if (StructuredScorePageNumbers == null) return;
            int count = !_structuredShowingImage && _structuredScore != null && _structuredScore.Layout != StructuredScoreLayout.LongPage
                ? _structuredCurrentView?.Paths.Count ?? 0 : 0;
            if (count <= 1) count = 0;
            // 翻页只改变两个按钮的选择状态，不重建第一行工具栏或重复生成页码。
            if (StructuredScorePageNumbers.Children.Count != count)
            {
                StructuredScorePageNumbers.Children.Clear();
                _structuredPageButtonIndex = -1;
                for (int page = 0; page < count; page++)
                {
                    var button = new System.Windows.Controls.Button
                    {
                        Content = (page + 1).ToString(), Tag = page, MinWidth = 32, MinHeight = 32,
                        Padding = new Thickness(6, 4, 6, 4), Margin = new Thickness(2, 0, 2, 0),
                        FontSize = 14, FontWeight = FontWeights.Bold, ToolTip = $"第 {page + 1} 页"
                    };
                    System.Windows.Automation.AutomationProperties.SetName(button, $"第 {page + 1} 页");
                    button.SetResourceReference(FrameworkElement.StyleProperty, "StructuredScorePageNumberButtonStyle");
                    button.Click += StructuredScorePageNumber_Click;
                    StructuredScorePageNumbers.Children.Add(button);
                }
            }
            StructuredScorePageNumbers.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (StructuredScorePageNavigation != null) StructuredScorePageNavigation.Visibility = StructuredScorePageNumbers.Visibility;
            int selected = count > 0 ? Math.Clamp(_structuredScore.Page, 0, count - 1) : -1;
            if (selected == _structuredPageButtonIndex) return;
            if (_structuredPageButtonIndex >= 0 && _structuredPageButtonIndex < count)
                System.Windows.Controls.Primitives.Selector.SetIsSelected(StructuredScorePageNumbers.Children[_structuredPageButtonIndex], false);
            if (selected >= 0)
                System.Windows.Controls.Primitives.Selector.SetIsSelected(StructuredScorePageNumbers.Children[selected], true);
            _structuredPageButtonIndex = selected;
        }

        private void CancelStructuredScoreImageRequest()
        {
            _structuredImageCancellation?.Cancel();
            _structuredImageLoading = false;
        }

        private void ReleaseStructuredScoreImageFrame()
        {
            // 只有主显示已换成另一帧才释放，避免缩放/投影仍在读取当前位图。
            if (_structuredImageFrame == null || ReferenceEquals(_imageProcessor?.CurrentImage, _structuredImageFrame.Bitmap)) return;
            _structuredImageFrame.Bitmap.Dispose();
            _structuredImageFrame = null; _structuredImageFrameAnchor = null;
        }

        private void StructuredScoreLyrics_Click(object sender, RoutedEventArgs e)
        {
            if (_structuredScore == null || _currentImageId <= 0 || _isLyricsMode) return;
            CancelStructuredScoreImageRequest(); ++_structuredSwitchVersion;
            UpdateStructuredScoreActions();
            EnterImageLyricsByShortcut(_currentImageId);
        }

        private async void StructuredScoreImage_Click(object sender, RoutedEventArgs e)
        {
            await ShowOnlineStructuredScoreImageAsync();
        }

        private async Task<bool> ShowOnlineStructuredScoreImageAsync()
        {
            if (!CanShowStructuredScoreImage() || _structuredImageLoading || !CanChangeStructuredScore()) return false;
            if (_structuredShowingImage)
                return await RestoreStructuredScoreCodeAsync();
            CancelStructuredScoreImageRequest();
            var cancellation = new CancellationTokenSource(); _structuredImageCancellation = cancellation;
            string anchor = _structuredScoreAnchor;
            int id = _structuredScore.ShigebenId.Value;
            long version = _structuredScoreVersion, request = ++_structuredSwitchVersion;
            Core.ImageProcessor.PreparedImage preparedFrame = null;
            bool IsCurrent() => !cancellation.IsCancellationRequested && !_onlineScoreClosed && !_isLyricsMode &&
                version == _structuredScoreVersion && request == _structuredSwitchVersion && _imagePath == anchor &&
                _structuredScoreAnchor == anchor && _structuredScore?.ShigebenId == id;
            _structuredImageLoading = true; UpdateStructuredScoreActions();
            try
            {
                ShowStatus("正在获取诗歌本图片…");
                string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "CanvasCast", "OnlineScoreImages");
                string path = await OnlineScoreLibrary.GetOrDownloadOriginalImageAsync(id, cache,
                    (directory, ct) => GetOnlineScoreClient().DownloadImageAsync(id, directory, ct), cancellation.Token);
                if (!IsCurrent()) return false;
                // 图像模式复用普通图片的变色/缩放；不再拿相同谱码通过本地解释器生成兜底图。
                bool invert = _isColorEffectEnabled; var color = _imageProcessor.GetTargetColor();
                var frame = _structuredImageFrame;
                if (frame == null || _structuredImageFrameAnchor != anchor || frame.RasterPath != path ||
                    frame.Inverted != invert || frame.TargetColor != color)
                    frame = await Task.Run(() => _imageProcessor.PrepareStructuredPage(path, invert, color), cancellation.Token);
                preparedFrame = frame;
                if (!IsCurrent())
                {
                    if (!ReferenceEquals(frame, _structuredImageFrame)) frame.Bitmap.Dispose();
                    return false;
                }
                await StopStructuredScoreTransportAsync();
                await StopCompositePlaybackAsync();
                if (!IsCurrent())
                {
                    if (!ReferenceEquals(frame, _structuredImageFrame)) frame.Bitmap.Dispose();
                    return false;
                }
                if (!ReferenceEquals(frame, _structuredImageFrame)) ReleaseStructuredScoreImageFrame();
                bool shown = ShowStructuredScoreImage(frame);
                if (shown) { _structuredImageFrame = frame; _structuredImageFrameAnchor = anchor; }
                else if (!ReferenceEquals(frame, _structuredImageFrame)) frame.Bitmap.Dispose();
                return shown;
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return false; }
            catch (Exception ex)
            {
                if (IsCurrent()) ShowStatus("图片兜底未切换，原谱码和画面保留：" + ex.Message);
                return false;
            }
            finally
            {
                if (preparedFrame != null && !ReferenceEquals(preparedFrame, _structuredImageFrame) &&
                    !ReferenceEquals(preparedFrame.Bitmap, _imageProcessor?.CurrentImage)) preparedFrame.Bitmap.Dispose();
                if (_structuredImageCancellation == cancellation)
                {
                    _structuredImageCancellation = null; _structuredImageLoading = false;
                    UpdateStructuredScoreActions();
                }
                cancellation.Dispose();
            }
        }

        private bool ShowStructuredScoreImage(Core.ImageProcessor.PreparedImage frame)
        {
            if (frame == null || !CanShowStructuredScoreImage() || _isLyricsMode) return false;
            var restore = _imageProcessor.CaptureImageRestoreAction();
            var state = (_structuredScoreForcedOriginal, _structuredScoreOriginalPath, _originalModeBeforeStructuredScore,
                _originalDisplayModeBeforeStructuredScore, _zoomBeforeStructuredScore, _originalMode, _originalDisplayMode, _currentZoom);
            try
            {
                var originalView = CloneStructuredScore(_structuredScore); originalView.Layout = StructuredScoreLayout.Paginated;
                ApplyStructuredScoreViewingMode(_structuredScoreAnchor, originalView, false);
                _currentZoom = 1.0;
                if (ImageScaleTransform != null) ImageScaleTransform.ScaleX = ImageScaleTransform.ScaleY = 1.0;
                _imageProcessor.CurrentStructuredScore = null;
                _imageProcessor.SetPreparedColorMode(_isColorEffectEnabled);
                if (!_imageProcessor.LoadPreparedImage(_structuredScoreAnchor, frame)) throw new IOException("图片显示失败。");
            }
            catch
            {
                restore();
                (_structuredScoreForcedOriginal, _structuredScoreOriginalPath, _originalModeBeforeStructuredScore,
                    _originalDisplayModeBeforeStructuredScore, _zoomBeforeStructuredScore, _originalMode, _originalDisplayMode, _currentZoom) = state;
                if (ImageScaleTransform != null) ImageScaleTransform.ScaleX = ImageScaleTransform.ScaleY = _currentZoom;
                ApplyOriginalModeUiState(_originalMode);
                throw;
            }
            _structuredShowingImage = true;
            _structuredButtonLayout = null;
            UpdateStructuredScoreButtons(_structuredScore.Layout, _structuredCurrentView?.CanCombine == true);
            StructuredScorePageText.Text = "图片";
            ApplyStructuredScoreColorDefault(false);
            UpdateImageZoomControlsVisibility();
            _projectionManager?.ClearProjectionCache(); UpdateProjection();
            ShowStatus("已显示诗歌本图片，谱码保留；点击分页、长页或合页可返回。");
            return true;
        }

        private void StructuredScorePreset_Loaded(object sender, RoutedEventArgs e)
        {
            Core.ConfigManager.Instance.StructuredScoreFolderRenderStyleChanged += RefreshStructuredScoreFolderPreset;
            Core.ConfigManager.Instance.StructuredScoreTextColorChanged += RefreshStructuredScoreTextColor;
            Core.ConfigManager.Instance.StructuredScoreRenderChordsChanged += RefreshStructuredScoreRenderChords;
        }

        private void StructuredScorePreset_Unloaded(object sender, RoutedEventArgs e)
        {
            Core.ConfigManager.Instance.StructuredScoreFolderRenderStyleChanged -= RefreshStructuredScoreFolderPreset;
            Core.ConfigManager.Instance.StructuredScoreTextColorChanged -= RefreshStructuredScoreTextColor;
            Core.ConfigManager.Instance.StructuredScoreRenderChordsChanged -= RefreshStructuredScoreRenderChords;
        }

        private void StructuredScorePreset_Click(object sender, RoutedEventArgs e)
        {
            if (_structuredScore == null || sender is not System.Windows.Controls.Button button) return;
            var config = Core.ConfigManager.Instance;
            var current = config.GetStructuredScoreFolderRenderStyle(_structuredScore.OriginPath);
            string selected = current.BasePresetId;
            var menu = button.ContextMenu;
            menu.PlacementTarget = button;
            menu.Items.Clear();
            foreach (var preset in StructuredScoreRenderStyle.Presets)
            {
                var item = new MenuItem { Header = preset.Name, Tag = preset.Id, IsCheckable = true, IsChecked = selected == preset.Id };
                item.Click += (_, _) =>
                {
                    try
                    {
                        // 重选当前方案不覆盖当前文件夹已调整的字号。
                        if (config.GetStructuredScoreFolderRenderStyle(_structuredScore.OriginPath).BasePresetId != preset.Id)
                            config.SetStructuredScoreFolderRenderStyle(_structuredScore.OriginPath, StructuredScoreRenderStyle.CreatePreset(preset.Id));
                        else if (!StructuredViewMatchesRenderStyle(_structuredCurrentView)) RefreshStructuredScorePreset();
                    }
                    catch (Exception ex) { ShowStatus("布局未保存：" + ex.Message); }
                };
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }

        private void RefreshStructuredScoreFolderPreset(string folder)
        {
            if (!Dispatcher.CheckAccess()) { _ = Dispatcher.BeginInvoke((Action)(() => RefreshStructuredScoreFolderPreset(folder))); return; }
            if (_structuredScore != null && !StructuredViewMatchesRenderStyle(_structuredCurrentView)) RefreshStructuredScorePreset();
        }

        private void RefreshStructuredScoreRenderChords()
        {
            if (!Dispatcher.CheckAccess()) { _ = Dispatcher.BeginInvoke((Action)RefreshStructuredScoreRenderChords); return; }
            ResetStructuredViews();
            _structuredPreparedView = null;
            _projectionManager?.ClearProjectionCache();
            RefreshStructuredScorePreset();
        }

        private async void RefreshStructuredScorePreset()
        {
            if (!Dispatcher.CheckAccess()) { _ = Dispatcher.BeginInvoke((Action)RefreshStructuredScorePreset); return; }
            if (_structuredScore == null || _structuredScoreAnchor != _imagePath || _isLyricsMode || _structuredShowingImage) return;
            string anchor = _structuredScoreAnchor;
            long request = ++_structuredSwitchVersion, version = _structuredScoreVersion;
            var layout = _structuredScore.Layout;
            int previousPage = _structuredScore.Page;
            bool IsCurrent() => request == _structuredSwitchVersion && version == _structuredScoreVersion && anchor == _imagePath;
            try
            {
                CancelStructuredScoreImageRequest();
                await StopStructuredScoreTransportAsync();
                if (!IsCurrent()) return;
                await StopCompositePlaybackAsync();
                if (!IsCurrent()) return;
                // 从原谱读取人工切点，切回旧方案时仍可恢复；布局按钮不写谱。
                var doc = await Task.Run(() => StructuredScoreDocument.ReadFromFile(anchor));
                if (!IsCurrent() || doc == null) return;
                doc.Layout = layout;
                var view = await GetStructuredViewAsync(doc);
                if (!IsCurrent()) return;
                int page = Math.Clamp(previousPage, 0, view.Paths.Count - 1);
                await view.PrepareFrame(page);
                if (IsCurrent() && ShowStructuredScorePage(view, page, layout != view.Document.Layout, sourceChanged: true)) WarmStructuredViews(view);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (IsCurrent()) ShowStatus("布局已保存，当前谱面未刷新：" + ex.Message); }
        }

        private void StructuredScorePin_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Primitives.ToggleButton pin && _configManager != null)
                _configManager.StructuredScoreToolbarPinned = pin.IsChecked == true;
        }

        private void ApplyStructuredScoreColorDefault(bool structured)
        {
            if (BtnColorEffect != null)
            {
                BtnColorEffect.ToolTip = structured ? "选择歌谱文字颜色（直接绘制）" : "切换颜色效果";
                if (BtnColorEffect.Content is StackPanel colorContent)
                    foreach (var label in colorContent.Children.OfType<TextBlock>()) label.Text = structured ? "字色" : "变色";
            }
        }

        private bool StructuredFrameMatchesColor(Core.ImageProcessor.PreparedImage frame) =>
            frame.NativeTextRendered && frame.Inverted == _isColorEffectEnabled &&
            frame.TargetColor == ResolveStructuredTextColor(_structuredPreparedView?.Document ?? _structuredScore);

        private SkiaSharp.SKColor ResolveStructuredTextColor(StructuredScoreDocument document) =>
            StructuredScoreDocument.ParseTextColor((_configManager ?? Core.ConfigManager.Instance).StructuredScoreTextColor);

        private string StructuredViewKey(StructuredScoreDocument document)
        {
            // 自动分页方案在首次渲染时才补齐；其身份由内容和渲染版本决定，不能因此生成第二个会话。
            var identity = CloneStructuredScore(document);
            identity.RenderStyleOverride = document.RenderStyleOverride?.Clone();
            // 旧来源未知但已有数字的方案按人工保留，必须在缓存身份阶段就统一，不能与其他切点串页。
            identity.PageLinesManual ??= identity.PageLines != null;
            identity.CombinedPageLinesManual ??= identity.CombinedPageLines != null;
            if (identity.Layout == StructuredScoreLayout.Paginated && identity.PageLinesManual != true)
                identity.PageLines = null;
            else if (identity.Layout == StructuredScoreLayout.Combined && identity.CombinedPageLinesManual != true)
                identity.CombinedPageLines = null;
            // 当前显示分页时，编辑合页脚本也必须刷新入口可用状态；自动方案补齐不改变会话身份。
            string combinedOverride = identity.CombinedPageLinesManual == true
                ? System.Text.Json.JsonSerializer.Serialize(identity.CombinedPageLines) : "auto";
            return identity.CacheKey() + "|" + _isColorEffectEnabled + "|" + ResolveStructuredTextColor(document) + "|combined=" + combinedOverride
                + "|profiles=" + System.Text.Json.JsonSerializer.Serialize(document.ManualPaginationProfiles);
        }

        private string StructuredEditorDefaultTextColor() =>
            (_configManager ?? Core.ConfigManager.Instance).StructuredScoreTextColor;

        private void RefreshStructuredScoreTextColor()
        {
            if (!Dispatcher.CheckAccess()) { _ = Dispatcher.BeginInvoke((Action)RefreshStructuredScoreTextColor); return; }
            ResetStructuredViews();
            _ = RefreshStructuredScoreColorAsync();
        }

        private async Task RefreshStructuredScoreColorAsync()
        {
            if (_structuredScore == null || _structuredScoreAnchor != _imagePath || _structuredShowingImage) return;
            long request = ++_structuredSwitchVersion, version = _structuredScoreVersion;
            var document = _structuredScore;
            try
            {
                var view = await GetStructuredViewAsync(document);
                int page = Math.Min(document.Page, view.Paths.Count - 1);
                await view.PrepareFrame(page);
                if (request == _structuredSwitchVersion && version == _structuredScoreVersion)
                    ShowStructuredScorePage(view, page);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (request == _structuredSwitchVersion) ShowStatus("歌谱配色未更新，原文保留：" + ex.Message); }
        }

        private async Task<bool> RestoreStructuredScoreCodeAsync()
        {
            if (_structuredScore == null || _structuredScoreAnchor != _imagePath) return false;
            string anchor = _structuredScoreAnchor;
            long request = ++_structuredSwitchVersion, version = _structuredScoreVersion;
            var document = _structuredScore;
            try
            {
                CancelStructuredScoreImageRequest();
                // 图片显示期间全局字色或布局可能改变，必须重新解析视图，不能直接挂回旧帧。
                var view = await GetStructuredViewAsync(document);
                int page = Math.Min(document.Page, view.Paths.Count - 1);
                await view.PrepareFrame(page);
                if (request != _structuredSwitchVersion || version != _structuredScoreVersion ||
                    anchor != _structuredScoreAnchor || anchor != _imagePath || !_structuredShowingImage) return false;
                return ShowStructuredScorePage(view, page, sourceChanged: true);
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception ex)
            {
                if (request == _structuredSwitchVersion) ShowStatus("码谱未恢复，原图片保留：" + ex.Message);
                return false;
            }
        }

        private Task SetStructuredScoreTextColorAsync(string hex)
        {
            try
            {
                (_configManager ?? Core.ConfigManager.Instance).StructuredScoreTextColor = hex;
            }
            catch (Exception ex) { ShowStatus("全局码谱字色未保存：" + ex.Message); }
            return Task.CompletedTask;
        }

        private MenuItem BuildStructuredScoreTextColorMenu()
        {
            var menu = new MenuItem { Header = "码谱颜色", ToolTip = "字色对全部代码歌谱生效，并在重启后保留" };
            string anchor = _structuredScoreAnchor;
            var color = ResolveStructuredTextColor(_structuredScore);
            foreach (var choice in new[] { ("黄色", "#FFFF00"), ("秋麒麟", "#DAA520"), ("白色", "#FFFFFF"), ("黑色", "#000000") })
            {
                string hex = choice.Item2;
                var item = new MenuItem { Header = choice.Item1, Tag = hex, IsCheckable = true,
                    IsChecked = color == StructuredScoreDocument.ParseTextColor(hex) };
                item.Click += async (_, _) =>
                {
                    if (_structuredScoreAnchor == anchor) await SetStructuredScoreTextColorAsync(hex);
                };
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            var more = new MenuItem { Header = "自定义颜色" };
            more.Click += (_, _) => { if (_structuredScoreAnchor == anchor) OpenColorPicker(structuredScore: true); };
            menu.Items.Add(more);
            return menu;
        }

        private Task<StructuredScoreView> GetStructuredViewAsync(StructuredScoreDocument document)
        {
            StopStructuredRendererWarmup(); // 用户打开优先；不与启动预热同时争抢解析/绘制资源。
            _structuredViews ??= new();
            var snapshot = CloneStructuredScore(document).RenderSnapshot();
            snapshot.RenderStyleOverride = snapshot.EffectiveRenderStyle; // 整个后台作业冻结一次，配置变化不串入半首谱。
            if (snapshot.ManualPaginationProfiles != null && snapshot.CanvasEdits?.Portable?.Matches(snapshot) != true)
                StructuredScorePaginationProfiles.Restore(snapshot, snapshot.PaginationGeometry(snapshot.RenderStyleOverride));
            var color = ResolveStructuredTextColor(snapshot);
            bool invert = _isColorEffectEnabled;
            string key = StructuredViewKey(snapshot);
            if (_structuredViews.TryGetValue(key, out var existing) && !existing.IsFaulted && !existing.IsCanceled &&
                (!existing.IsCompletedSuccessfully || existing.Result.Rendering == null ||
                    !existing.Result.Rendering.IsFaulted && !existing.Result.Rendering.IsCanceled)) return existing;
            _structuredViewCancellation ??= new CancellationTokenSource();
            var cancellation = _structuredViewCancellation.Token;
            var task = Task.Run(async () =>
            {
                using var trace = Utils.StructuredScorePerfTrace.Start("view-first-frame");
                cancellation.ThrowIfCancellationRequested();
                bool canCombine = PrepareSinglePageCombinedAvailability(snapshot, cancellation);
                trace?.Mark("analysis");
                if (snapshot.Layout == StructuredScoreLayout.Combined && !canCombine)
                {
                    snapshot.Layout = StructuredScoreLayout.Paginated;
                    snapshot.Page = 0;
                }
                var background = StructuredScoreDocument.TextBackground(color);
                var firstPage = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
                TaskCompletionSource<bool>[] ready = null;
                var readyGate = new object();
                Core.ImageProcessor.PreparedImage firstMemoryFrame = null;
                void EnsurePageSignals(IReadOnlyList<string> allPaths)
                {
                    ready ??= Enumerable.Range(0, allPaths.Count).Select(_ => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
                }
                var renderCompletion = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
                var rendering = renderCompletion.Task;
                void CompleteCancellation()
                {
                    firstPage.TrySetCanceled(cancellation);
                    lock (readyGate) if (ready != null) foreach (var page in ready) page.TrySetCanceled(cancellation);
                    renderCompletion.TrySetCanceled(cancellation);
                    Utils.StructuredScorePerfTrace.Event("render-canceled");
                }
                _ = Task.Run(() =>
                {
                    try
                    {
                        if (cancellation.IsCancellationRequested) { CompleteCancellation(); return; }
                        trace?.Mark("first-draw-start");
                        var rendered = snapshot.RenderForDisplayMemory(color, background, cancellation, (allPaths, page) =>
                        {
                            lock (readyGate)
                            {
                                EnsurePageSignals(allPaths);
                                ready[page].TrySetResult(true);
                                if (page == 0) firstPage.TrySetResult(allPaths);
                            }
                        }, (allPaths, page, bitmap) =>
                        {
                            lock (readyGate)
                            {
                                cancellation.ThrowIfCancellationRequested();
                                EnsurePageSignals(allPaths);
                                if (page == 0) trace?.Mark("first-draw-ready-before-bitmap-copy");
                                var frame = _imageProcessor.PrepareStructuredBitmap(allPaths[page], bitmap, invert, color, nativeTextRendered: true);
                                try
                                {
                                    cancellation.ThrowIfCancellationRequested();
                                    firstMemoryFrame = frame;
                                    Utils.StructuredScorePerfTrace.Event("first-memory-frame-ready");
                                    firstPage.TrySetResult(allPaths); // 显示不等待PNG编码/写盘/再次解码。
                                }
                                catch { frame.Bitmap.Dispose(); throw; }
                            }
                        });
                        if (cancellation.IsCancellationRequested) CompleteCancellation();
                        else renderCompletion.TrySetResult(rendered);
                    }
                    catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                    {
                        // 切歌/重置是正常终止；不将未请求的页包装为Faulted异常。
                        CompleteCancellation();
                    }
                    catch (Exception ex)
                    {
                        Utils.StructuredScorePerfTrace.Error("render-failed", ex);
                        firstPage.TrySetException(ex);
                        lock (readyGate) if (ready != null) foreach (var page in ready) page.TrySetException(ex);
                        renderCompletion.TrySetException(ex);
                    }
                });
                // 完成/失败始终观察；后续页失败不把正在显示的第一张误报为完整缓存。
                _ = rendering.ContinueWith(t => System.Diagnostics.Debug.WriteLine("结构谱后续页未完成：" + t.Exception?.GetBaseException().Message),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                IReadOnlyList<string> paths;
                try { paths = await firstPage.Task.WaitAsync(cancellation); trace?.Mark("first-page-ready"); }
                catch
                {
                    lock (readyGate) firstMemoryFrame?.Bitmap.Dispose();
                    throw;
                }
                var frames = new Core.ImageProcessor.PreparedImage[paths.Count];
                frames[0] = firstMemoryFrame;
                var pending = new Task<Core.ImageProcessor.PreparedImage>[paths.Count];
                var frameGate = new object();
                Task<Core.ImageProcessor.PreparedImage> PrepareFrame(int page)
                {
                    lock (frameGate)
                    {
                        if (frames[page] != null) return Task.FromResult(frames[page]);
                        if (pending[page] != null && !pending[page].IsFaulted && !pending[page].IsCanceled) return pending[page];
                        return pending[page] = Task.Run(async () =>
                        {
                            await ready[page].Task.WaitAsync(cancellation);
                            cancellation.ThrowIfCancellationRequested();
                            var frame = _imageProcessor.PrepareStructuredPage(paths[page], invert, color, nativeTextRendered: true);
                            try { cancellation.ThrowIfCancellationRequested(); frames[page] = frame; return frame; }
                            catch { frame.Bitmap.Dispose(); throw; }
                        }, cancellation);
                    }
                }
                // 首图先交付，不等待后续页解码；同页请求共用任务，其余页在显示后顺序预备。
                await PrepareFrame(0);
                trace?.Mark("display-frame-ready");
                return new StructuredScoreView { Document = snapshot, RenderStyleKey = StructuredScoreRenderStyleResolver.GeometryKey(snapshot.EffectiveRenderStyle), Paths = paths, Frames = frames, CanCombine = canCombine, PrepareFrame = PrepareFrame, Rendering = rendering };
            }, cancellation);
            _structuredViews[key] = task;
            return task;
        }

        private void ResetStructuredViews()
        {
            Utils.StructuredScorePerfTrace.Event("view-reset-cancel-requested");
            _structuredWarmCancellation?.Cancel();
            var previous = _structuredViewCancellation;
            _structuredViewCancellation = new CancellationTokenSource();
            previous?.Cancel();
            _structuredViews?.Clear();
            previous?.Dispose();
        }

        private void WarmStructuredRendererAfterStartup()
        {
            if (_structuredRendererWarmupStarted) return;
            _structuredRendererWarmupStarted = true;
            _structuredRendererWarmupCancellation ??= new CancellationTokenSource();
            _structuredRendererWarmupTask = RunStructuredRendererWarmupAsync(_structuredRendererWarmupCancellation.Token);
        }

        private async Task RunStructuredRendererWarmupAsync(CancellationToken ct)
        {
            try
            {
                // 主窗口首帧和当前输入先完成；整个预热只做一次，不载入歌本。
                await Dispatcher.InvokeAsync(static () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle, ct);
                await Task.Delay(300, ct);
                await Task.Factory.StartNew(() =>
                {
                    // 独立后台线程避免改变线程池线程的优先级；前台选歌随时取消。
                    var thread = Thread.CurrentThread;
                    var priority = thread.Priority;
                    try
                    {
                        thread.Priority = ThreadPriority.BelowNormal;
                        WarmStructuredRendererCore(ct);
                    }
                    finally { thread.Priority = priority; }
                }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                Utils.StructuredScorePerfTrace.Event("renderer-warmup-completed");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Utils.StructuredScorePerfTrace.Event("renderer-warmup-canceled");
            }
            catch (Exception ex)
            {
                Utils.StructuredScorePerfTrace.Error("renderer-warmup-failed", ex);
                System.Diagnostics.Debug.WriteLine("结构谱渲染预热失败：" + ex.Message);
            }
        }

        private void StopStructuredRendererWarmup()
        {
            // 首帧显示前已选歌时，也不再安排迟到的预热；真正打开会自然激活同一管线。
            _structuredRendererWarmupStarted = true;
            _structuredRendererWarmupCancellation?.Cancel();
        }

        private void WarmStructuredRendererCore(CancellationToken ct = default)
        {
            if (ct.IsCancellationRequested) return;
            var processor = _imageProcessor;
            if (processor == null) return;
            using var trace = Utils.StructuredScorePerfTrace.Start("renderer-warmup");
            var document = new StructuredScoreDocument
            {
                Id = "renderer-warmup",
                Title = "渲染预热",
                Notation = "T:渲染预热\nXL:1\nTR:预热\n1=C 4/4\nQ:1d.1/ (3/4/) 5g\"hx:C\" - ||\nC1:<1.>预热歌谱\nC2:<2.>内存显示",
                Layout = StructuredScoreLayout.Paginated
            };
            SelectStructuredScoreOpeningLayout(document, CancellationToken.None, false);
            document.PreparePageLines(CancellationToken.None);
            trace?.Mark("small-score-analysis");
            var textColor = SkiaSharp.SKColors.Black;
            using var score = ExtendedScoreNotationRenderer.Record(document.Notation,
                document.Layout == StructuredScoreLayout.Combined ? null : 0, CancellationToken.None, textColor: textColor,
                renderChords: document.EffectiveRenderChords, renderStyle: document.EffectiveRenderStyle);
            if (ct.IsCancellationRequested) return;
            // 走真实解析、字体、矢量绘制和冻结像素管线，但不生成正式1920页或任何PNG/文件索引。
            using var bitmap = new SkiaSharp.SKBitmap(640, 480, SkiaSharp.SKColorType.Bgra8888, SkiaSharp.SKAlphaType.Opaque);
            using (var canvas = new SkiaSharp.SKCanvas(bitmap))
            {
                canvas.Clear(SkiaSharp.SKColors.White);
                canvas.Scale(640f / 1800);
                canvas.DrawPicture(score.Picture);
            }
            trace?.Mark("small-score-draw");
            if (ct.IsCancellationRequested) return;
            var prepared = processor.PrepareStructuredBitmap("renderer-warmup-memory", bitmap,
                invert: false, color: textColor, nativeTextRendered: true);
            prepared.Bitmap.Dispose(); // 不挂载到Image控件，不加入当前歌会话，冻结图也不保留。
            trace?.Mark("small-frame-frozen");
        }

        private static bool UsesStructuredScoreOriginalMode(StructuredScoreDocument document) =>
            document?.Layout is StructuredScoreLayout.Paginated or StructuredScoreLayout.Combined;

        private static bool PrepareSinglePageCombinedAvailability(StructuredScoreDocument document, CancellationToken ct,
            Utils.StructuredScorePerfTrace trace = null)
        {
            bool available = document.PrepareSinglePageCombinedAvailability(ct);
            trace?.Mark("opening-combined-page-count-resolved");
            return available;
        }

        // 新会话：当前文件夹锁定默认分页时优先；否则可用单页合页优先，再回到长页。
        private static void SelectStructuredScoreOpeningLayout(StructuredScoreDocument document, CancellationToken ct,
            bool folderPaginationLocked, Utils.StructuredScorePerfTrace trace = null)
        {
            if (document.CanvasEdits?.Portable?.Matches(document) == true)
            { document.Page = 0; trace?.Mark("opening-portable-canvas-preserved"); return; }
            bool singlePage = PrepareSinglePageCombinedAvailability(document, ct, trace);
            document.Layout = folderPaginationLocked
                ? StructuredScoreLayout.Paginated
                : singlePage ? StructuredScoreLayout.Combined : StructuredScoreLayout.LongPage;
            document.Page = 0;
            trace?.Mark("opening-layout-selected");
        }

        private bool ResolveStructuredScoreFolderPagination(string path, StructuredScoreDocument document, out bool migrated)
        {
            bool locked = _configManager?.IsStructuredScoreFolderPaginationLocked(path) == true;
            migrated = document?.PreferredOpeningLayout == StructuredScoreLayout.Paginated;
            if (!migrated) return locked;
            if (!locked) _configManager?.SetStructuredScoreFolderPaginationLocked(path, true);
            document.PreferredOpeningLayout = null;
            return true;
        }

        private bool TryGetPreparedStructuredView(string path, out StructuredScoreView view)
        {
            view = _structuredPreparedView;
            return view != null && _structuredPreparedAnchor == path &&
                _structuredPreparedFileKey == Core.ImageFileCacheKey.GetRawKey(path) &&
                _structuredPreparedFolderPaginationLocked == (_configManager?.IsStructuredScoreFolderPaginationLocked(path) == true) &&
                StructuredViewMatchesRenderStyle(view) && StructuredFrameMatchesColor(view.Frames[0]);
        }

        private static bool StructuredViewMatchesRenderStyle(StructuredScoreView view) =>
            view != null && view.Document.EffectiveRenderChords == Core.ConfigManager.Instance.StructuredScoreRenderChords &&
            view.RenderStyleKey == StructuredScoreRenderStyleResolver.Resolve(view.Document).GeometryKey;

        private async void WarmStructuredViews(StructuredScoreView current)
        {
            _structuredWarmCancellation?.Cancel();
            var cancellation = new CancellationTokenSource(); _structuredWarmCancellation = cancellation;
            try
            {
                // 先让当前画面和鼠标反馈完成；只预备当前版式，不为未使用的合页/长页抢占CPU。
                await Task.Delay(80, cancellation.Token);
                // 使用首次打开已返回的会话，避免自动分页方案补齐后重新查找并创建视图任务。
                if (current == null) return;
                for (int page = 1; page < current.Paths.Count; page++)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    await current.PrepareFrame(page).WaitAsync(cancellation.Token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine("结构谱后台预备失败：" + ex.Message); }
            finally
            {
                if (_structuredWarmCancellation == cancellation) _structuredWarmCancellation = null;
                cancellation.Dispose();
            }
        }

        private bool ShowStructuredScorePage(StructuredScoreView view, int page, bool layoutChanged = false, bool sourceChanged = false)
        {
            if (view == null || _structuredScoreAnchor == null) return false;
            page = (page % view.Paths.Count + view.Paths.Count) % view.Paths.Count;
            if (view.Frames[page] == null) return false;
            ApplyStructuredScoreViewingMode(_structuredScoreAnchor, view.Document, _originalManager?.ShouldUseOriginalMode(_currentImageId) == true);
            if (layoutChanged && !_originalMode) ResetNormalImageZoomState();
            _imageProcessor.CurrentStructuredScore = view.Document;
            _imageProcessor.SetPreparedColorMode(_isColorEffectEnabled);
            if (!_imageProcessor.LoadPreparedImage(_structuredScoreAnchor, view.Frames[page])) return false;
            if (_structuredShowingImage)
            {
                _structuredShowingImage = false; _structuredButtonLayout = null;
                CancelStructuredScoreImageRequest();
                _projectionManager?.ClearProjectionCache();
                ApplyStructuredScoreColorDefault(true);
            }
            _structuredCurrentView = view;
            _structuredScore = view.Document; _structuredScore.Page = page; _structuredScorePages = view.Paths;
            _imageProcessor.CurrentStructuredScore = _structuredScore;
            _structuredPreparedView = view; _structuredPreparedAnchor = _structuredScoreAnchor;
            if (sourceChanged) _structuredPreparedFileKey = Core.ImageFileCacheKey.GetRawKey(_structuredScoreAnchor);
            StructuredScorePageText.Text = $"{page + 1} / {view.Paths.Count}";
            UpdateStructuredScorePageNumbers();
            if (layoutChanged || sourceChanged) UpdateStructuredScoreButtons(view.Document.Layout, view.CanCombine);
            UpdateImageZoomControlsVisibility();
            if (layoutChanged)
            {
                if (!_structuredScoreForcedOriginal) _currentZoom = _originalMode ? _originalModeZoomRatio : 1.0;
                ImageScaleTransform.ScaleX = ImageScaleTransform.ScaleY = _currentZoom;
                UpdateImageZoomControlsVisibility(); UpdateFloatingCompositePlayButton();
            }
            UpdateProjection();
            UpdateStructuredScoreTransportMode();
            UpdatePreviewLines();
            return true;
        }

        private void ApplyStructuredScoreViewingMode(string path, StructuredScoreDocument document, bool markedOriginal)
        {
            if (UsesStructuredScoreOriginalMode(document))
            {
                bool entering = !_structuredScoreForcedOriginal || path != _structuredScoreOriginalPath;
                if (!_structuredScoreForcedOriginal)
                {
                    _originalModeBeforeStructuredScore = _originalMode;
                    _originalDisplayModeBeforeStructuredScore = _originalDisplayMode;
                    _zoomBeforeStructuredScore = _currentZoom;
                }
                _structuredScoreForcedOriginal = true; _structuredScoreOriginalPath = path;
                if (entering)
                {
                    // 分页和合页都直接原图显示；新歌不继承旧缩放，同首翻页保留手动缩放。
                    _originalDisplayMode = _configManager?.StructuredScoreOriginalDisplayMode ??
                        _structuredScoreOriginalDisplayMode ?? Core.OriginalDisplayMode.FitTop;
                    _imageProcessor.SetPreparedOriginalDisplayMode(_originalDisplayMode);
                    _currentZoom = 1.0;
                    if (ImageScaleTransform != null) ImageScaleTransform.ScaleX = ImageScaleTransform.ScaleY = 1.0;
                }
                // 每页都执行：未标记文件夹的选择判断不能把结构谱原图显示关掉。
                _imageProcessor.SetPreparedOriginalTopScalePercent(EffectiveOriginalTopScalePercent);
                _imageProcessor.SetPreparedOriginalMode(true);
                ApplyOriginalModeUiState(true);
            }
            else if (_structuredScoreForcedOriginal)
            {
                bool restoreOriginal = markedOriginal || (path == _structuredScoreOriginalPath && _originalModeBeforeStructuredScore);
                _structuredScoreForcedOriginal = false; _structuredScoreOriginalPath = null;
                _originalDisplayMode = _originalDisplayModeBeforeStructuredScore;
                _imageProcessor.SetPreparedOriginalDisplayMode(_originalDisplayMode);
                _imageProcessor.SetPreparedOriginalTopScalePercent(EffectiveOriginalTopScalePercent);
                _currentZoom = _zoomBeforeStructuredScore;
                if (ImageScaleTransform != null) ImageScaleTransform.ScaleX = ImageScaleTransform.ScaleY = _currentZoom;
                _imageProcessor.SetPreparedOriginalMode(restoreOriginal);
                ApplyOriginalModeUiState(restoreOriginal);
            }
            if (document?.Layout == StructuredScoreLayout.LongPage)
            {
                _imageProcessor.SetPreparedOriginalMode(false);
                ApplyOriginalModeUiState(false);
            }
        }

        private async Task<bool> PrepareStructuredImageAsync(string path)
        {
            if ((_scoreCanvas != null || _scoreCanvasPreparing != null) && !await FinishScoreCanvasAsync()) return false;
            StopStructuredRendererWarmup();
            CancelStructuredScoreImageRequest(); ++_structuredSwitchVersion;
            long version = ++_structuredOpenVersion;
            _structuredOpenCancellation?.Cancel();
            var cancellation = new CancellationTokenSource(); _structuredOpenCancellation = cancellation;
            using var trace = Utils.StructuredScorePerfTrace.Start("open-request");
            try
            {
                if (TryGetPreparedStructuredView(path, out _))
                {
                    trace?.Mark("prepared-cache-hit");
                    ApplyStructuredScoreColorDefault(true);
                    return true;
                }
                var document = await Task.Run(() => StructuredScoreDocument.ReadFromFile(path), cancellation.Token);
                trace?.Mark("read-document");
                if (version != _structuredOpenVersion) return false;
                if (document == null) { ApplyStructuredScoreColorDefault(false); return true; }
                ApplyStructuredScoreColorDefault(true);
                string identity = Core.ImageFileCacheKey.GetRawKey(path);
                bool folderPaginationLocked = ResolveStructuredScoreFolderPagination(path, document, out bool migratedOpeningPreference);
                if (_structuredPreparedAnchor != path || _structuredPreparedFileKey != identity ||
                    _structuredPreparedFolderPaginationLocked != folderPaginationLocked)
                {
                    ResetStructuredViews();
                }
                string storedRenderRevision = document.RenderRevision;
                bool hadCombinedPlan = document.CombinedPageLines != null;
                await Task.Run(() => SelectStructuredScoreOpeningLayout(document, cancellation.Token, folderPaginationLocked, trace), cancellation.Token);
                trace?.Mark("opening-policy");
                if (version != _structuredOpenVersion) return false;
                var view = await GetStructuredViewAsync(document);
                trace?.Mark("first-frame");
                if (version != _structuredOpenVersion) return false;
                bool saveNormalizedPlan = (document.Layout == StructuredScoreLayout.Paginated && document.PageLines == null) ||
                    (document.Layout == StructuredScoreLayout.Combined && !hadCombinedPlan) ||
                    storedRenderRevision != view.Document.RenderRevision || view.Document.PaginationWasUpdated || migratedOpeningPreference;
                _structuredPreparedView = view; _structuredPreparedAnchor = path;
                _structuredPreparedFolderPaginationLocked = folderPaginationLocked;
                _structuredPreparedFileKey = Core.ImageFileCacheKey.GetRawKey(path);
                if (saveNormalizedPlan && StructuredScoreDocument.IsScoreFile(path))
                    _ = SaveNormalizedStructuredPlanAsync(path, view, version);
                WarmStructuredViews(view);
                return version == _structuredOpenVersion;
            }
            catch (OperationCanceledException) { trace?.Mark("open-canceled"); return false; }
            catch (Exception ex)
            {
                Utils.StructuredScorePerfTrace.Error("open-failed", ex);
                if (version == _structuredOpenVersion)
                {
                    ShowStatus("结构谱原文保留，未切换画面：" + ex.Message);
                }
                return false;
            }
            finally
            {
                if (_structuredOpenCancellation == cancellation) _structuredOpenCancellation = null;
                cancellation.Dispose();
            }
        }

        private async Task SaveNormalizedStructuredPlanAsync(string path, StructuredScoreView view, long openVersion)
        {
            // 保存不可阻塞已就绪的首帧；仍与用户触发的编辑保存共用同一写门，防止并发覆盖。
            var snapshot = CloneStructuredScore(view.Document);
            bool entered = false;
            try
            {
                await _structuredWriteGate.WaitAsync();
                entered = true;
                if (openVersion != _structuredOpenVersion || _imagePath != path ||
                    !ReferenceEquals(_structuredPreparedView, view)) return;
                bool saved = await Task.Run(() =>
                {
                    var stored = StructuredScoreDocument.Read(path);
                    if (!CanPersistNormalizedStructuredPlan(stored, snapshot)) return false;
                    snapshot.Save(path);
                    return true;
                });
                Utils.StructuredScorePerfTrace.Event(saved ? "normalized-plan-saved" : "normalized-plan-kept-manual");
            }
            catch (Exception ex)
            {
                Utils.StructuredScorePerfTrace.Error("normalized-plan-save-failed", ex);
            }
            finally { if (entered) _structuredWriteGate.Release(); }
        }

        private static bool CanPersistNormalizedStructuredPlan(StructuredScoreDocument stored, StructuredScoreDocument normalized) =>
            stored.Id == normalized.Id && stored.Notation == normalized.Notation &&
            !(stored.PageLines != null && stored.PageLinesManual != false && normalized.PageLinesManual != true) &&
            !(stored.CombinedPageLines != null && stored.CombinedPageLinesManual != false && normalized.CombinedPageLinesManual != true);

        private async void RefreshStructuredScoreBar(string path)
        {
            if (_scoreCanvas != null && path != _structuredScoreAnchor) DisposeScoreCanvas();
            if (path != _structuredScoreAnchor || _imageProcessor?.CurrentStructuredScore != null)
            {
                CancelStructuredScoreImageRequest(); _structuredShowingImage = false;
                ReleaseStructuredScoreImageFrame(); _structuredButtonLayout = null;
            }
            if (path != null && path == _structuredScoreAnchor && _structuredCurrentView != null &&
                ReferenceEquals(_structuredCurrentView, _structuredPreparedView) &&
                StructuredViewMatchesRenderStyle(_structuredCurrentView) &&
                _structuredPreparedFileKey == Core.ImageFileCacheKey.GetRawKey(path) &&
                _structuredPreparedFolderPaginationLocked == (_configManager?.IsStructuredScoreFolderPaginationLocked(path) == true))
            { UpdateStructuredScoreButtons(_structuredScore.Layout, _structuredCurrentView.CanCombine); UpdateStructuredScoreTransportMode(); return; }
            long version = ++_structuredScoreVersion;
            if (StructuredScoreBar == null) return;
            _structuredScore = null; _structuredScorePages = null; _structuredScoreAnchor = null;
            if (_playbackServiceFactory != null) _playbackServiceFactory.StructuredPages = null;
            StructuredScoreBar.Tag = false; StructuredScoreBar.IsEnabled = true;
            UpdateStructuredScoreActions();
            if (string.IsNullOrEmpty(path))
            {
                ++_structuredOpenVersion; ++_structuredSwitchVersion; _structuredOpenCancellation?.Cancel();
                ResetStructuredViews();
                _structuredCurrentView = _structuredPreparedView = null; _structuredPreparedAnchor = null;
                _structuredButtonLayout = null; return;
            }
            try
            {
                StructuredScoreView view;
                bool migratedOpeningPreference = false;
                if (!TryGetPreparedStructuredView(path, out view))
                {
                    var loaded = await Task.Run(() => StructuredScoreDocument.ReadFromFile(path));
                    if (loaded == null)
                    {
                        ResetStructuredViews(); _structuredCurrentView = _structuredPreparedView = null;
                        _structuredPreparedAnchor = null; _structuredWarmCancellation?.Cancel(); return;
                    }
                    bool folderPaginationLocked = ResolveStructuredScoreFolderPagination(path, loaded, out migratedOpeningPreference);
                    if (_structuredPreparedAnchor != path || _structuredPreparedFileKey != Core.ImageFileCacheKey.GetRawKey(path) ||
                        _structuredPreparedFolderPaginationLocked != folderPaginationLocked) ResetStructuredViews();
                    await Task.Run(() => SelectStructuredScoreOpeningLayout(loaded, CancellationToken.None, folderPaginationLocked));
                    view = await GetStructuredViewAsync(loaded);
                }
                var document = view.Document;
                if (version != _structuredScoreVersion || document == null || _imagePath != path) return;
                _structuredPreparedView = view; _structuredPreparedAnchor = path;
                _structuredPreparedFileKey = Core.ImageFileCacheKey.GetRawKey(path);
                _structuredPreparedFolderPaginationLocked = _configManager?.IsStructuredScoreFolderPaginationLocked(path) == true;
                if (migratedOpeningPreference && StructuredScoreDocument.IsScoreFile(path))
                    _ = SaveNormalizedStructuredPlanAsync(path, view, _structuredOpenVersion);
                _structuredScore = document; _structuredScoreAnchor = path;
                _structuredCurrentView = view;
                UpdateStructuredScoreButtons(document.Layout, view.CanCombine);
                StructuredScoreBar.Tag = true;
                document.Page = Math.Min(document.Page, view.Paths.Count - 1);
                _structuredScorePages = view.Paths; StructuredScorePageText.Text = $"{document.Page + 1} / {view.Paths.Count}";
                UpdateStructuredScorePageNumbers();
                UpdateStructuredScoreTransportMode();
            }
            catch (Exception ex) { if (version == _structuredScoreVersion) ShowStatus("结构谱原文保留；排版失败：" + ex.Message); }
        }

        private bool CanChangeStructuredScore()
        {
            // 关键帧属于长页坐标，不阻止同一谱文在分页/长页之间切换。
            if (_structuredScore != null) return true;
            if (_currentImageId <= 0) return true;
            // 像素关键帧依赖版式。第一版不自动搬动或删除用户已经制作的坐标。
            if (DatabaseManagerService.GetDbContext().Keyframes.Any(k => k.ImageId == _currentImageId))
            {
                ShowStatus("此谱已有关键帧，不能直接改变版式或分页坐标；请先复制谱码文件为另一版本，再制作播放脚本。");
                return false;
            }
            return true;
        }

        private bool StructuredScoreContentChanged(StructuredScoreDocument document) =>
            System.Text.Json.JsonSerializer.Serialize(_structuredScore?.CanvasEdits)!=System.Text.Json.JsonSerializer.Serialize(document.CanvasEdits) ||
            System.Text.Json.JsonSerializer.Serialize(_structuredScore?.RenderStyle)!=System.Text.Json.JsonSerializer.Serialize(document.RenderStyle) ||
            _structuredScore?.Notation != document.Notation || _structuredScore?.TextColor != document.TextColor ||
            _structuredScore?.PageLinesManual != document.PageLinesManual || _structuredScore?.CombinedPageLinesManual != document.CombinedPageLinesManual ||
            System.Text.Json.JsonSerializer.Serialize(_structuredScore?.PageLines) != System.Text.Json.JsonSerializer.Serialize(document.PageLines) ||
            System.Text.Json.JsonSerializer.Serialize(_structuredScore?.CombinedPageLines) != System.Text.Json.JsonSerializer.Serialize(document.CombinedPageLines);

        private async Task<bool> ApplyStructuredScoreAsync(StructuredScoreDocument document)
        {
            if (_structuredScoreAnchor == null || (!StructuredScoreBar.IsEnabled && !_scoreCanvasSaving) || !CanChangeStructuredScore()) return false;
            if (_currentImageId > 0 && (_structuredScore.Notation != document.Notation ||
                System.Text.Json.JsonSerializer.Serialize(_structuredScore.RenderStyle) != System.Text.Json.JsonSerializer.Serialize(document.RenderStyle)) &&
                DatabaseManagerService.GetDbContext().Keyframes.Any(k => k.ImageId == _currentImageId))
            { ShowStatus("长页已有关键帧，修改谱文或几何排版前请清除旧坐标；版式切换不受限制。"); return false; }
            string anchor = _structuredScoreAnchor; long version = _structuredScoreVersion, request = ++_structuredSwitchVersion;
            string source = StructuredScoreDocument.IsScoreFile(anchor) ? anchor : Path.ChangeExtension(anchor, StructuredScoreDocument.Extension);
            try
            {
                // 先取消旧编辑会话，再生成新结果；不能生成后取消，否则新结果的冷页也会被取消。
                if (StructuredScoreContentChanged(document)) ResetStructuredViews();
                var view = await GetStructuredViewAsync(document);
                if (version != _structuredScoreVersion || request != _structuredSwitchVersion || _imagePath != anchor) return false;
                await StopStructuredScoreTransportAsync();
                await StopCompositePlaybackAsync();
                if (version != _structuredScoreVersion || request != _structuredSwitchVersion || _imagePath != anchor) return false;
                int page = Math.Min(document.Page, view.Paths.Count - 1);
                await view.PrepareFrame(page);
                if (version != _structuredScoreVersion || request != _structuredSwitchVersion || _imagePath != anchor) return false;
                var saveDocument = CloneStructuredScore(view.Document); saveDocument.Page = page;
                await _structuredWriteGate.WaitAsync();
                try
                {
                    if (request != _structuredSwitchVersion) return false;
                    await Task.Run(() =>
                    {
                        if (File.Exists(source) && StructuredScoreDocument.Read(source).Id != document.Id)
                            throw new ScoreIntegrationException("同名谱文属于另一首歌，未覆盖。请使用另一个文件名。");
                        if (StructuredScoreDocument.IsScoreFile(anchor)) saveDocument.Save(anchor);
                        else saveDocument.WritePng(view.Paths[page], anchor, CancellationToken.None);
                    });
                }
                finally { _structuredWriteGate.Release(); }
                if (version != _structuredScoreVersion || request != _structuredSwitchVersion || _imagePath != anchor) return true;
                bool changed = _structuredScore?.Layout != view.Document.Layout;
                if (!ShowStructuredScorePage(view, page, changed, sourceChanged: true)) return false;
                WarmStructuredViews(view);
                return true;
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception ex) { if (request == _structuredSwitchVersion) ShowStatus("结构谱生成失败，原画面保持：" + ex.Message); return false; }
        }

        private void UpdateStructuredScoreButtons(StructuredScoreLayout layout, bool canCombine)
        {
            MediaFileDialogTheme.EnsureResources();
            UpdateStructuredScoreActions();
            if (StructuredScorePaginatedButton != null)
            {
                bool preferred = _configManager?.IsStructuredScoreFolderPaginationLocked(_structuredScoreAnchor) == true;
                StructuredScorePaginatedButton.Content = preferred ? "分页（默认）" : "分页";
                StructuredScorePaginatedButton.ToolTip = preferred
                    ? "当前文件夹已锁定默认分页；双击取消锁定"
                    : "双击锁定，当前文件夹之后默认使用分页";
            }
            if (_structuredButtonLayout == layout && _structuredButtonCanCombine == canCombine) return;
            _structuredButtonLayout = layout;
            _structuredButtonCanCombine = canCombine;
            foreach (var button in new[] { StructuredScorePaginatedButton, StructuredScoreCombinedButton, StructuredScoreLongButton })
            {
                if (button == null) continue;
                bool enabled = button != StructuredScoreCombinedButton || canCombine;
                button.IsEnabled = enabled;
                bool selected = !_structuredShowingImage && enabled && (int)layout == int.Parse((string)button.Tag);
                // 只更新选择状态；主题配色由动态资源驱动，避免缓存局部画刷阻止即时换肤。
                System.Windows.Controls.Primitives.Selector.SetIsSelected(button, selected);
            }
        }

        private async void StructuredScoreLayout_Click(object sender, RoutedEventArgs e)
        {
            if (_structuredScore == null || !StructuredScoreBar.IsEnabled) return;
            if (sender is not System.Windows.Controls.Button button) return;
            if (!button.IsEnabled || button == StructuredScoreCombinedButton && _structuredCurrentView?.CanCombine != true) return;
            var document = CloneStructuredScore(_structuredScore); document.Layout = (StructuredScoreLayout)int.Parse((string)button.Tag); document.Page = 0;
            if (document.Layout == _structuredScore.Layout)
            {
                if (_structuredShowingImage) await RestoreStructuredScoreCodeAsync();
                else if (_structuredImageLoading) { CancelStructuredScoreImageRequest(); ++_structuredSwitchVersion; UpdateStructuredScoreActions(); }
                return;
            }
            await ApplyStructuredScoreAsync(document);
        }
        private async void StructuredScorePaginated_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (e.ChangedButton != System.Windows.Input.MouseButton.Left || e.ClickCount < 2 ||
                _structuredScore == null || StructuredScoreBar?.IsEnabled != true || string.IsNullOrEmpty(_structuredScoreAnchor)) return;
            e.Handled = true;
            var document = CloneStructuredScore(_structuredScore);
            bool wasLocked = _configManager?.IsStructuredScoreFolderPaginationLocked(_structuredScoreAnchor) == true;
            bool makeDefault = !wasLocked;
            _configManager?.SetStructuredScoreFolderPaginationLocked(_structuredScoreAnchor, makeDefault);
            document.PreferredOpeningLayout = null;
            document.Layout = StructuredScoreLayout.Paginated;
            document.Page = 0;
            if (await ApplyStructuredScoreAsync(document))
            {
                _structuredPreparedFolderPaginationLocked = makeDefault;
                UpdateStructuredScoreButtons(document.Layout, _structuredCurrentView?.CanCombine == true);
                ShowStatus(makeDefault ? "已锁定当前文件夹默认分页" : "已取消当前文件夹默认分页锁定");
            }
            else
            {
                _configManager?.SetStructuredScoreFolderPaginationLocked(_structuredScoreAnchor, wasLocked);
            }
        }
        private async void StructuredScorePrevious_Click(object sender, RoutedEventArgs e)
        {
            await TryNavigateStructuredScoreAsync(-1);
        }
        private async void StructuredScoreNext_Click(object sender, RoutedEventArgs e)
        {
            await TryNavigateStructuredScoreAsync(1);
        }
        private async void StructuredScorePageNumber_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button { IsEnabled: true, Tag: int page })
            {
                int previousPage = _structuredScore?.Page ?? -1;
                var transport = _structuredPageTransport;
                if (await TryShowStructuredScorePageAsync(page))
                    await CompleteStructuredScorePageNavigationAsync(transport, previousPage, page != previousPage);
            }
        }

        private Task<bool> TryShowStructuredScorePageAsync(int page)
        {
            if (_structuredShowingImage || _structuredScore == null || _structuredScore.Layout == StructuredScoreLayout.LongPage ||
                StructuredScoreBar?.IsEnabled != true || _structuredCurrentView == null ||
                page < 0 || page >= _structuredCurrentView.Paths.Count) return Task.FromResult(false);
            // 即使点回当前页，也使此前尚未完成的跳页失效；缓存命中直接显示，不重新解析谱文。
            long request = ++_structuredSwitchVersion;
            if (_structuredCurrentView.Frames[page] != null && StructuredFrameMatchesColor(_structuredCurrentView.Frames[page]))
                return Task.FromResult(ShowStructuredScorePage(_structuredCurrentView, page));
            return PrepareStructuredScorePageByIndexAsync(page, request);
        }

        private async Task<bool> PrepareStructuredScorePageByIndexAsync(int page, long request)
        {
            long version = _structuredScoreVersion;
            string anchor = _structuredScoreAnchor;
            var document = _structuredScore;
            try
            {
                var view = await GetStructuredViewAsync(document);
                if (page >= view.Paths.Count) return false;
                await view.PrepareFrame(page);
                if (request != _structuredSwitchVersion || version != _structuredScoreVersion ||
                    anchor != _structuredScoreAnchor || anchor != _imagePath || _structuredShowingImage) return false;
                return ShowStructuredScorePage(view, page);
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception ex)
            {
                if (request == _structuredSwitchVersion) ShowStatus("歌谱跳页失败，原画面保留：" + ex.Message);
                return false;
            }
        }
        internal async Task<bool> TryNavigateStructuredScoreAsync(int direction)
        {
            if (!IsStructuredScorePaged) return false;
            int previousPage = _structuredScore.Page;
            var transport = _structuredPageTransport;
            bool displayed = await NavigateStructuredScorePageAsync(direction);
            if (displayed)
                await CompleteStructuredScorePageNavigationAsync(transport, previousPage, direction > 0);
            // 准备失败仍消费按键，不能退回普通图片导航。
            return true;
        }

        private Task<bool> NavigateStructuredScorePageAsync(int direction)
        {
            if (_structuredShowingImage || _structuredScore == null || _structuredScore.Layout == StructuredScoreLayout.LongPage) return Task.FromResult(false);
            if (_isBibleMode || _isLyricsMode || _structuredScoreAnchor != _imagePath) return Task.FromResult(false);
            // 键盘与悬浮箭头共享同一入口；工具禁用/视图准备中只消费按键，不跳到其它文件。
            if (StructuredScoreBar?.IsEnabled != true) return Task.FromResult(false);
            if (_structuredCurrentView == null) return Task.FromResult(false);
            if (_structuredCurrentView.Frames[0] == null || !StructuredFrameMatchesColor(_structuredCurrentView.Frames[0]))
                return NavigateStructuredScoreWithEffectAsync(direction);
            int page = (_structuredScore.Page + direction + _structuredCurrentView.Paths.Count) % _structuredCurrentView.Paths.Count;
            if (_structuredCurrentView.Frames[page] == null) return NavigateStructuredScoreWithEffectAsync(direction);
            ++_structuredSwitchVersion;
            return Task.FromResult(ShowStructuredScorePage(_structuredCurrentView, _structuredScore.Page + direction));
        }
        private async Task<bool> NavigateStructuredScoreWithEffectAsync(int direction)
        {
            long request = ++_structuredSwitchVersion, version = _structuredScoreVersion;
            var document = _structuredScore;
            try
            {
                var view = await GetStructuredViewAsync(document);
                int page = (document.Page + direction + view.Paths.Count) % view.Paths.Count;
                await view.PrepareFrame(page);
                return request == _structuredSwitchVersion && version == _structuredScoreVersion &&
                    ShowStructuredScorePage(view, page);
            }
            catch (OperationCanceledException) { return false; }
            catch (Exception ex) { if (request == _structuredSwitchVersion) ShowStatus("歌谱翻页失败，原画面保留：" + ex.Message); return false; }
        }
        private static StructuredScoreDocument CloneStructuredScore(StructuredScoreDocument source) => new()
        {
            Id = source.Id, Title = source.Title, Notation = source.Notation, ShigebenId = source.ShigebenId,
            CanvasEdits = source.CanvasEdits?.Clone(),
            NotationType = source.NotationType, Layout = source.Layout, Page = source.Page,
            ManualPaginationProfiles = source.ManualPaginationProfiles,
            RenderStyle=source.RenderStyle?.Clone(), OriginPath=source.OriginPath, ExpectedNotation=source.ExpectedNotation, ExtensionData=source.ExtensionData==null?null:new(source.ExtensionData), PageLinesGeometryKey=source.PageLinesGeometryKey, CombinedPageLinesGeometryKey=source.CombinedPageLinesGeometryKey,
            TextColor = source.TextColor, RenderChords = source.RenderChords, RenderRevision = source.RenderRevision, PreferredOpeningLayout = source.PreferredOpeningLayout,
            Lyrics = source.Lyrics == null ? null : source.GetLyrics(), LyricsFromNotation = source.LyricsFromNotation,
            PageLinesManual = source.PageLinesManual, CombinedPageLinesManual = source.CombinedPageLinesManual,
            PageLines = source.PageLines?.Select(p => p.ToArray()).ToArray(), CombinedPageLines = source.CombinedPageLines?.ToArray()
        };
        private async void StructuredScoreEdit_Click(object sender, RoutedEventArgs e)
        {
            if (_structuredScore == null || !CanChangeStructuredScore()) return;
            string anchor = _structuredScoreAnchor;
            var editor = new StructuredScoreEditorWindow(CloneStructuredScore(_structuredScore), async document =>
            {
                if (_structuredScoreAnchor != anchor || !await ApplyStructuredScoreAsync(document))
                    throw new ScoreIntegrationException("分页未写入，已保留上一次切分；请检查文件是否可写及当前歌谱状态。");
            }, StructuredEditorDefaultTextColor()) { Owner = this };
            if (editor.ShowDialog() == true) await ApplyStructuredScoreAsync(editor.Result);
        }
        private async void NewStructuredScore(ProjectTreeItem folder)
        {
            if (folder == null || folder.IsOnlineScoreLibraryRoot || !Directory.Exists(folder.Path) || ResolveRootFolderId(folder) <= 0)
            { ShowStatus("请在本地文件夹内新建歌谱。"); return; }
            var editor = new StructuredScoreEditorWindow(new StructuredScoreDocument
            { OriginPath = folder.Path, Notation = "T:新歌谱\n1=C 4/4\nQ:1 2 3 4 |5 - - - ||\nC1:<1.>新 歌 谱 文 演\nC2:<2.>第 二 节 歌 词" }, null, StructuredEditorDefaultTextColor()) { Owner = this };
            if (editor.ShowDialog() != true) return;
            string savedPath = null;
            try
            {
                savedPath = editor.Result.CreateInFolder(folder.Path);
                var image = ImportManagerService.ImportSingleFileIntoFolder(savedPath, ResolveRootFolderId(folder));
                if (image == null) throw new ScoreIntegrationException(ImportManagerService.LastError ?? "歌谱登记失败。");
                ReloadProjectsPreservingTreeState(); LoadSearchScopes();
                await HandleFileNodeClickAsync(new ProjectTreeItem { Id = image.Id, Name = image.Name, Path = image.Path, Type = TreeItemType.File, FileType = image.FileType, RootFolderId = image.FolderId });
            }
            catch (Exception ex) { ShowStatus((savedPath == null ? "新建未完成：" : "谱文已保留在 " + savedPath + "；显示未完成：") + ex.Message); }
        }
    }
}
