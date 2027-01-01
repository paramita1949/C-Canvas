using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.EntityFrameworkCore;
using ImageColorChanger.Core;
using ImageColorChanger.Database.Models;
using ImageColorChanger.Database.Models.Enums;
using ImageColorChanger.Managers;
using ImageColorChanger.Services.TextEditor.Application.Models;
using ImageColorChanger.UI.Controls;
using ImageColorChanger.Utils;
using WpfMessageBox = System.Windows.MessageBox;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;
using WpfColorConverter = System.Windows.Media.ColorConverter;
using WpfColor = System.Windows.Media.Color;
using WpfRectangle = System.Windows.Shapes.Rectangle;
using SkiaSharp;

namespace ImageColorChanger.UI
{
    /// <summary>
    /// MainWindow TextEditor Slides (Management, Drag-Drop)
    /// </summary>
    public partial class MainWindow
    {
        #region 幻灯片管理

        /// <summary>
        /// 当前选中的幻灯片
        /// </summary>
        private Slide _currentSlide;
        private bool _isRevertingSlideSelection;
        private bool _isSwitchingSlide;
        private bool _isReorderingSlides;
        private bool _isDeletingSlide;
        private bool _isNormalizingSlideSortOrder;
        private SlideClipboardData _slideClipboardData;
        private bool _isSlideClipboardOperation;

        // 同一组Ctrl+C/V按当前选择分派：输入文字 > 明确选中的缩略图 > 文本框对象 > 当前页。
        private bool ShouldUseSlideClipboardShortcut(DependencyObject focusedElement)
        {
            if (TextEditorPanel?.Visibility != Visibility.Visible || _currentTextProject == null)
                return false;
            if (IsNativeTextClipboardInput(focusedElement)) return false;

            for (var current = focusedElement; current != null; current = GetDependencyParent(current))
            {
                if (ReferenceEquals(current, SlideListBox)) return true;
                if (ReferenceEquals(current, ProjectTree)) return false;
            }

            if (IsTextBoxInEditMode() || GetActiveSelectedTextBoxes().Count > 0) return false;
            return SlideListBox?.SelectedItem is Slide selectedSlide && selectedSlide.ProjectId == _currentTextProject.Id ||
                SlideListBox?.Items.Count == 0 && _slideClipboardData?.SlideTemplate != null;
        }

        internal bool IsNativeTextClipboardInput(DependencyObject focusedElement)
        {
            for (var current = focusedElement; current != null; current = GetDependencyParent(current))
            {
                if (current is PasswordBox) return true;
                if (current is System.Windows.Controls.Primitives.TextBoxBase)
                {
                    // 未进入编辑的只读RichTextBox是拖动文本框的显示面，仍按对象复制。
                    if (current is System.Windows.Controls.RichTextBox rich && rich.IsReadOnly && _selectedTextBox != null &&
                        !_selectedTextBox.IsInEditMode && IsDescendantOf(rich, _selectedTextBox)) continue;
                    return true;
                }
            }
            return false;
        }

        internal bool CanHandleSlideClipboardShortcut(Key key, ModifierKeys modifiers) =>
            modifiers == ModifierKeys.Control && (key == Key.C || key == Key.V) &&
            ShouldUseSlideClipboardShortcut(Keyboard.FocusedElement as DependencyObject);

        internal async Task<bool> TryHandleSlideClipboardShortcutAsync(Key key, ModifierKeys modifiers)
        {
            if (!CanHandleSlideClipboardShortcut(key, modifiers)) return false;
            await RunSlideClipboardOperationAsync(key == Key.V);
            return true;
        }

        private async Task RunSlideClipboardOperationAsync(bool paste)
        {
            // 复制尚未完成时再次粘贴不能读取旧快照；按住快捷键也不能并发插入页面。
            if (_isSlideClipboardOperation || _isSwitchingSlide || _isDeletingSlide || _isReorderingSlides)
            {
                ShowToast("页面操作进行中，请稍候");
                return;
            }
            _isSlideClipboardOperation = true;
            try
            {
                if (paste) await PasteSelectedSlideAsync();
                else await CopySelectedSlideAsync();
            }
            finally { _isSlideClipboardOperation = false; }
        }

        private sealed class SlideClipboardData
        {
            public Slide SlideTemplate { get; set; }
            public List<SlideClipboardElementData> Elements { get; set; } = new();
        }

        private sealed class SlideClipboardElementData
        {
            public Database.Models.TextElement ElementTemplate { get; set; }
            public List<Database.Models.RichTextSpan> RichTextSpans { get; set; } = new();
        }

        private bool CanSwitchSlideWhileProjecting(bool showToast = true)
        {
            return true;
        }

        /// <summary>
        /// 判断文件是否为视频格式
        /// </summary>
        private bool IsVideoFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
                return false;

            var extension = System.IO.Path.GetExtension(filePath).ToLower();
            var videoExtensions = new[] { ".mp4", ".avi", ".wmv", ".mov", ".mkv", ".flv", ".webm", ".m4v" };
            return videoExtensions.Contains(extension);
        }

        /// <summary>
        /// 加载视频背景
        /// </summary>
        private void LoadVideoBackground(Slide slide)
        {
            MediaElement initializingMedia = null;
            try
            {
#if DEBUG
                var startTime = System.Diagnostics.Stopwatch.StartNew();
                //System.Diagnostics.Debug.WriteLine($" [视频加载] ===== 开始加载视频背景 =====");
                //System.Diagnostics.Debug.WriteLine($" [视频加载] 文件: {System.IO.Path.GetFileName(slide.BackgroundImagePath)}");
                //System.Diagnostics.Debug.WriteLine($" [视频加载] 投影状态: {(_projectionManager.IsProjectionActive ? "已开启" : "未开启")}");
#endif

                // 清除旧的背景
                EditorCanvas.Background = new SolidColorBrush(Colors.Black);
                var oldMediaElements = EditorCanvas.Children.OfType<MediaElement>().ToList();
                
#if DEBUG
                //System.Diagnostics.Debug.WriteLine($" [视频加载] 清除旧的 MediaElement 数量: {oldMediaElements.Count}");
#endif
                
                foreach (var old in oldMediaElements)
                {
                    ReleaseSlideBackgroundVideo(old);
                    EditorCanvas.Children.Remove(old);
                }

                // 创建新的 MediaElement
                var mediaElement = new MediaElement
                {
                    Source = new Uri(slide.BackgroundImagePath, UriKind.Absolute),
                    LoadedBehavior = MediaState.Manual,
                    UnloadedBehavior = MediaState.Manual,
                    Stretch = Stretch.UniformToFill,  // 改为 UniformToFill，填充整个画布
                    Width = EditorCanvas.Width,       // 明确设置宽度
                    Height = EditorCanvas.Height,     // 明确设置高度
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                    VerticalAlignment = System.Windows.VerticalAlignment.Top,
                    Volume = slide.VideoVolume,  // 使用数据库中的音量（默认0）
                    ScrubbingEnabled = true,
                    // 启用 GPU 硬件加速缓存
                    CacheMode = new BitmapCache
                    {
                        EnableClearType = false,  // 视频不需要ClearType
                        RenderAtScale = 1.0,      // 1080p适配，减少GPU内存占用
                        SnapsToDevicePixels = true
                    }
                };
                
                initializingMedia = mediaElement;
                // 设置 GPU 渲染优化
                RenderOptions.SetBitmapScalingMode(mediaElement, BitmapScalingMode.LowQuality);  // 优先性能而非质量
                RenderOptions.SetCachingHint(mediaElement, CachingHint.Cache);  // 强制启用缓存
                
#if DEBUG
                //var cache = mediaElement.CacheMode as BitmapCache;
                //System.Diagnostics.Debug.WriteLine($"[视频GPU加速] BitmapCache 已启用: RenderAtScale={cache?.RenderAtScale ?? 0}");
                //System.Diagnostics.Debug.WriteLine($"[视频GPU加速] CachingHint: {RenderOptions.GetCachingHint(mediaElement)}");
                //System.Diagnostics.Debug.WriteLine($"[视频GPU加速] BitmapScalingMode: {RenderOptions.GetBitmapScalingMode(mediaElement)}");
#endif

                TrackSlideBackgroundVideo(mediaElement);
                // 设置循环播放（根据数据库设置）
                UpdateVideoLoopBehavior(mediaElement, slide.VideoLoopEnabled);

                // 添加到 Canvas（设置位置为左上角）
                Canvas.SetLeft(mediaElement, 0);
                Canvas.SetTop(mediaElement, 0);
                Canvas.SetZIndex(mediaElement, -1);  // 设置为最底层，确保文本在上方
                EditorCanvas.Children.Insert(0, mediaElement);

#if DEBUG
                //System.Diagnostics.Debug.WriteLine($" [视频加载] MediaElement 已添加到 EditorCanvas (索引 0)");
#endif

                // 自动播放
                mediaElement.Play();

#if DEBUG
                startTime.Stop();
                //System.Diagnostics.Debug.WriteLine($" [视频加载] 加载成功: {System.IO.Path.GetFileName(slide.BackgroundImagePath)}");
                //System.Diagnostics.Debug.WriteLine($"   - 循环播放: {slide.VideoLoopEnabled}");
                //System.Diagnostics.Debug.WriteLine($"   - 音量: {slide.VideoVolume * 100}%");
                //System.Diagnostics.Debug.WriteLine($"⏱ [视频加载] 耗时: {startTime.ElapsedMilliseconds} ms");
                //System.Diagnostics.Debug.WriteLine($" [视频加载] ===== 加载完成 =====\n");
#endif
            }
            catch (Exception
#if DEBUG
                ex
#endif
            )
            {
#if DEBUG
                //System.Diagnostics.Debug.WriteLine($" [视频背景] 加载失败: {ex.Message}");
                _ = ex;
#endif
                // Release a partially initialized instance too; fallback must not leave its events/player alive.
                if (initializingMedia != null)
                {
                    try { ReleaseSlideBackgroundVideo(initializingMedia); }
                    finally { EditorCanvas.Children.Remove(initializingMedia); }
                }
                EditorCanvas.Background = BuildSlideBackgroundBrush(slide);
            }
        }

        /// <summary>
        /// 幻灯片列表选择改变事件
        ///  切换幻灯片前先保存当前文本，防止文本丢失
        /// </summary>
        private async void SlideListBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (_isRevertingSlideSelection || _isSwitchingSlide)
            {
                return;
            }

            if (SlideListBox.SelectedItem is not Slide selectedSlide)
            {
                return;
            }

            _isSwitchingSlide = true;
            try
            {
                if (_currentSlide != null && selectedSlide.Id != _currentSlide.Id)
                {
                    if (!CanSwitchSlideWhileProjecting())
                    {
                        _isRevertingSlideSelection = true;
                        try
                        {
                            SlideListBox.SelectedItem = _currentSlide;
                        }
                        finally
                        {
                            _isRevertingSlideSelection = false;
                        }
                        return;
                    }

                    var previousSlide = _currentSlide;
                    var textBoxesCopy = _textBoxes.ToList();

                    bool saveSucceeded = false;
                    Exception lastSaveException = null;

                    bool hasPendingChanges = BtnSaveTextProject.Background is SolidColorBrush saveBrush
                                             && saveBrush.Color == Colors.LightGreen;

                    if (!hasPendingChanges)
                    {
                        saveSucceeded = true;
                    }
                    else
                    {
                        var saveResult = await SaveTextEditorStateAsync(
                            SaveTrigger.SlideSwitch,
                            textBoxesCopy,
                            persistAdditionalState: true,
                            saveThumbnail: false);
                        saveSucceeded = saveResult.Succeeded;
                        lastSaveException = saveResult.Exception;

                        if (!saveSucceeded)
                        {
                            var retryResult = WpfMessageBox.Show(
                                $"切换幻灯片前保存失败：{lastSaveException?.Message}\n是否重试？",
                                "保存失败",
                                MessageBoxButton.YesNo,
                                MessageBoxImage.Warning);

                            if (retryResult == MessageBoxResult.Yes)
                            {
                                saveResult = await SaveTextEditorStateAsync(
                                    SaveTrigger.SlideSwitch,
                                    textBoxesCopy,
                                    persistAdditionalState: true,
                                    saveThumbnail: false);
                                saveSucceeded = saveResult.Succeeded;
                                lastSaveException = saveResult.Exception;
                            }
                        }
                    }

                    if (!saveSucceeded)
                    {
                        WpfMessageBox.Show(
                            $"保存失败，未切换幻灯片：{lastSaveException?.Message}",
                            "错误",
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);

                        _isRevertingSlideSelection = true;
                        try
                        {
                            SlideListBox.SelectedItem = previousSlide;
                        }
                        finally
                        {
                            _isRevertingSlideSelection = false;
                        }

                        return;
                    }
                }

                // 在切换前预解析相邻视频（确保切换时已准备好）
                if (_isProjectionLocked)
                {
                    _ = PreparseAdjacentVideosBeforeSwitchAsync(selectedSlide);
                }

                // 直接加载新幻灯片
                await LoadSlide(selectedSlide);
            }
            finally
            {
                _isSwitchingSlide = false;
            }
        }

        /// <summary>
        /// 幻灯片列表键盘事件
        /// </summary>
        private async void SlideListBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Handled) return;
            if (CanHandleSlideClipboardShortcut(e.Key, Keyboard.Modifiers))
            {
                e.Handled = true;
                await TryHandleSlideClipboardShortcutAsync(e.Key, Keyboard.Modifiers);
                return;
            }

            if (e.Key == System.Windows.Input.Key.Delete)
            {
                if (SlideListBox.SelectedItem != null)
                {
                    BtnDeleteSlide_Click(sender, new RoutedEventArgs());
                    e.Handled = true;
                    return;
                }
            }
        }

        /// <summary>
        /// 幻灯片列表右键点击事件
        /// </summary>
        private void SlideListBox_RightClick(object sender, MouseButtonEventArgs e)
        {
            bool clickedOnSlideItem = FindVisualAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) != null;

            var contextMenu = new ContextMenu
            {
                Style = (Style)this.FindResource("NoBorderContextMenuStyle"),
                MinWidth = 176,
                FontSize = 14
            };

            if (!clickedOnSlideItem)
            {
                var addItem = CreateIconMenuItem("新建", "IconLucidePlus", () => BtnAddSlide_Click(sender, new RoutedEventArgs()));
                contextMenu.Items.Add(addItem);
            }

            var copyItem = CreateIconMenuItem("复制", "IconLucideCopy2", () => BtnCopySlide_Click(sender, new RoutedEventArgs()));
            copyItem.InputGestureText = "Ctrl+C";
            copyItem.IsEnabled = SlideListBox.SelectedItem != null;
            contextMenu.Items.Add(copyItem);

            var deleteItem = CreateIconMenuItem("删除", "IconLucideX", () => BtnDeleteSlide_Click(sender, new RoutedEventArgs()));
            deleteItem.IsEnabled = SlideListBox.SelectedItem != null;
            contextMenu.Items.Add(deleteItem);

            var pasteItem = CreateIconMenuItem("粘贴", "IconLucideFileText", () => BtnPasteSlide_Click(sender, new RoutedEventArgs()));
            pasteItem.InputGestureText = "Ctrl+V";
            pasteItem.IsEnabled = _slideClipboardData?.SlideTemplate != null && _currentTextProject != null;
            contextMenu.Items.Add(pasteItem);


            contextMenu.PlacementTarget = sender as UIElement;
            contextMenu.IsOpen = true;
        }

        #region 幻灯片拖动排序

        private Slide _draggingSlide = null;
        private System.Windows.Point _slideDragStartPoint;
        private AdornerLayer _slideInsertAdornerLayer;
        private SlideInsertAdorner _slideInsertAdorner;
        private DropInsertPosition _pendingDropPosition = DropInsertPosition.Before;

        private enum DropInsertPosition
        {
            Before,
            After
        }

        /// <summary>
        /// 幻灯片列表鼠标按下事件（开始拖动）
        /// </summary>
        private void SlideListBox_PreviewMouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            _slideDragStartPoint = e.GetPosition(null);
            
            // 获取点击的幻灯片
            var item = FindVisualAncestor<ListBoxItem>((DependencyObject)e.OriginalSource);
            if (item != null)
            {
                _draggingSlide = item.DataContext as Slide;

                // 点击已选中的同一张幻灯片时，ListBox 不会触发 SelectionChanged。
                // 从圣经投影切回后，若投影层刚被清空，需要手动刷新当前画布到投影。
                if (_draggingSlide != null &&
                    _currentSlide != null &&
                    _draggingSlide.Id == _currentSlide.Id &&
                    _projectionManager?.IsProjectionActive == true &&
                    !_isProjectionLocked &&
                    !_isBibleMode)
                {
                    _ = Dispatcher.BeginInvoke(
                        new Action(UpdateProjectionFromCanvas),
                        System.Windows.Threading.DispatcherPriority.Render);
                }
            }
        }

        /// <summary>
        /// 幻灯片列表鼠标移动事件（执行拖动）
        /// </summary>
        private void SlideListBox_PreviewMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed && _draggingSlide != null)
            {
                System.Windows.Point currentPosition = e.GetPosition(null);
                Vector diff = _slideDragStartPoint - currentPosition;

                // 检查是否移动了足够的距离来开始拖动
                if (Math.Abs(diff.X) > SystemParameters.MinimumHorizontalDragDistance ||
                    Math.Abs(diff.Y) > SystemParameters.MinimumVerticalDragDistance)
                {
                    try
                    {
                        // 开始拖放操作
                        System.Windows.DataObject dragData = new System.Windows.DataObject("Slide", _draggingSlide);
                        DragDrop.DoDragDrop(SlideListBox, dragData, System.Windows.DragDropEffects.Move);
                    }
                    finally
                    {
                        ClearSlideDragVisuals();
                        _draggingSlide = null;
                    }
                }
            }
        }

        /// <summary>
        /// 幻灯片列表拖放over事件
        /// </summary>
        private void SlideListBox_DragOver(object sender, System.Windows.DragEventArgs e)
        {
            if (e.Data.GetDataPresent("Slide") && e.Data.GetData("Slide") is Slide sourceSlide)
            {
                e.Effects = System.Windows.DragDropEffects.Move;

                var targetItem = FindVisualAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
                if (targetItem?.DataContext is Slide targetSlide)
                {
                    if (targetSlide.Id == sourceSlide.Id)
                    {
                        HideSlideInsertIndicator();
                        e.Handled = true;
                        return;
                    }

                    var mouseInItem = e.GetPosition(targetItem);
                    _pendingDropPosition = mouseInItem.Y >= targetItem.ActualHeight * 0.5
                        ? DropInsertPosition.After
                        : DropInsertPosition.Before;
                    ShowSlideInsertIndicator(targetItem, _pendingDropPosition);
                }
                else
                {
                    HideSlideInsertIndicator();
                }
            }
            else
            {
                e.Effects = System.Windows.DragDropEffects.None;
                HideSlideInsertIndicator();
            }
            e.Handled = true;
        }

        /// <summary>
        /// 幻灯片列表放下事件（完成排序）
        /// </summary>
        private async void SlideListBox_Drop(object sender, System.Windows.DragEventArgs e)
        {
            try
            {
                if (!e.Data.GetDataPresent("Slide"))
                {
                    return;
                }

                if (e.Data.GetData("Slide") is not Slide sourceSlide)
                {
                    return;
                }

                // 获取放下位置的幻灯片
                var targetItem = FindVisualAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
                Slide targetSlide = targetItem?.DataContext as Slide;
                if (targetSlide == null)
                {
                    targetSlide = SlideListBox.Items.Cast<object>().LastOrDefault() as Slide;
                    _pendingDropPosition = DropInsertPosition.After;
                }

                if (targetSlide == null || targetSlide.Id == sourceSlide.Id)
                {
                    return;
                }

                var beforePositions = CaptureVisibleSlideItemPositions();
                bool reordered = await ReorderSlides(sourceSlide, targetSlide, _pendingDropPosition == DropInsertPosition.After);
                if (reordered)
                {
                    AnimateSlideListReorder(beforePositions);
                }
            }
            finally
            {
                ClearSlideDragVisuals();
            }
        }

        /// <summary>
        /// 重新排序幻灯片
        /// </summary>
        private async Task<bool> ReorderSlides(Slide sourceSlide, Slide targetSlide, bool insertAfterTarget)
        {
            if (!TryRequireSlidesFeature())
            {
                return false;
            }

            if (_isReorderingSlides || _currentTextProject == null || sourceSlide == null || targetSlide == null)
            {
                return false;
            }

            _isReorderingSlides = true;
            try
            {
                // 通过ID查找幻灯片，避免对象引用不一致的问题
                var slides = await _textProjectService.GetSlidesByProjectAsync(_currentTextProject.Id);

                // 通过ID查找索引，而不是使用对象引用
                int sourceIndex = slides.FindIndex(s => s.Id == sourceSlide.Id);
                int targetIndex = slides.FindIndex(s => s.Id == targetSlide.Id);

                if (sourceIndex == -1 || targetIndex == -1)
                {
                    #if DEBUG
                    System.Diagnostics.Debug.WriteLine($" [ReorderSlides] 无法找到幻灯片: sourceIndex={sourceIndex}, targetIndex={targetIndex}");
                    #endif
                    return false;
                }

                if (insertAfterTarget)
                {
                    targetIndex++;
                }

                // 移除源幻灯片
                var sourceSlideEntity = slides[sourceIndex];
                slides.RemoveAt(sourceIndex);

                if (sourceIndex < targetIndex)
                {
                    targetIndex--;
                }

                targetIndex = Math.Clamp(targetIndex, 0, slides.Count);
                if (targetIndex == sourceIndex)
                {
                    return false;
                }

                // 插入到目标位置
                slides.Insert(targetIndex, sourceSlideEntity);

                // 更新所有幻灯片的SortOrder
                for (int i = 0; i < slides.Count; i++)
                {
                    slides[i].SortOrder = i + 1;
                }

                await _textProjectService.UpdateSlideSortOrdersAsync(slides);
                QueueAiSermonProjectContextRefresh();

                // #if DEBUG
                // System.Diagnostics.Debug.WriteLine($" [ReorderSlides] 排序已保存: 从位置{sourceIndex}移动到位置{targetIndex}");
                // #endif

                // 刷新列表
                await LoadSlideList();

                // 保持选中当前幻灯片（通过ID查找）
                var updatedSourceSlide = slides.FirstOrDefault(s => s.Id == sourceSlide.Id);
                if (updatedSourceSlide != null)
                {
                    SlideListBox.SelectedItem = updatedSourceSlide;
                }

                return true;
            }
            catch (Exception ex)
            {
                #if DEBUG
                System.Diagnostics.Debug.WriteLine($" [ReorderSlides] 排序失败: {ex.Message}");
                #endif
                WpfMessageBox.Show($"排序失败: {ex.Message}", "错误",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
            finally
            {
                _isReorderingSlides = false;
            }
        }

        /// <summary>
        /// 幻灯片列表拖拽离开事件
        /// </summary>
        private void SlideListBox_DragLeave(object sender, System.Windows.DragEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject originalSource)
            {
                ClearSlideDragVisuals();
                return;
            }

            var visualHit = SlideListBox.InputHitTest(e.GetPosition(SlideListBox)) as DependencyObject;
            if (visualHit == null || FindVisualAncestor<ListBoxItem>(visualHit) == null)
            {
                HideSlideInsertIndicator();
            }

            if (!IsDescendantOf(originalSource, SlideListBox))
            {
                ClearSlideDragVisuals();
            }
        }

        /// <summary>
        /// 查找可视树祖先元素（用于幻灯片拖动）
        /// </summary>
        private T FindVisualAncestor<T>(DependencyObject current) where T : DependencyObject
        {
            do
            {
                if (current is T)
                {
                    return (T)current;
                }
                current = VisualTreeHelper.GetParent(current);
            }
            while (current != null);
            return null;
        }

        private bool IsDescendantOf(DependencyObject child, DependencyObject ancestor)
        {
            while (child != null)
            {
                if (ReferenceEquals(child, ancestor))
                {
                    return true;
                }

                child = child switch
                {
                    Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(child),
                    _ => LogicalTreeHelper.GetParent(child)
                };
            }

            return false;
        }

        private void ShowSlideInsertIndicator(ListBoxItem targetItem, DropInsertPosition position)
        {
            if (targetItem == null)
            {
                return;
            }

            _slideInsertAdornerLayer ??= AdornerLayer.GetAdornerLayer(targetItem);
            if (_slideInsertAdornerLayer == null)
            {
                return;
            }

            if (_slideInsertAdorner == null || !ReferenceEquals(_slideInsertAdorner.AdornedElement, targetItem))
            {
                HideSlideInsertIndicator();
                _slideInsertAdorner = new SlideInsertAdorner(targetItem);
                _slideInsertAdornerLayer = AdornerLayer.GetAdornerLayer(targetItem);
                _slideInsertAdornerLayer?.Add(_slideInsertAdorner);
            }

            _slideInsertAdorner.SetPosition(position == DropInsertPosition.After);
        }

        private void HideSlideInsertIndicator()
        {
            if (_slideInsertAdornerLayer != null && _slideInsertAdorner != null)
            {
                _slideInsertAdornerLayer.Remove(_slideInsertAdorner);
            }

            _slideInsertAdorner = null;
            _slideInsertAdornerLayer = null;
        }

        private void ClearSlideDragVisuals()
        {
            HideSlideInsertIndicator();
        }

        private Dictionary<int, double> CaptureVisibleSlideItemPositions()
        {
            var positions = new Dictionary<int, double>();
            if (SlideListBox == null || SlideListBox.Items.Count == 0)
            {
                return positions;
            }

            for (int i = 0; i < SlideListBox.Items.Count; i++)
            {
                if (SlideListBox.Items[i] is not Slide slide)
                {
                    continue;
                }

                if (SlideListBox.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem item)
                {
                    continue;
                }

                var transform = item.TransformToAncestor(SlideListBox);
                var point = transform.Transform(new System.Windows.Point(0, 0));
                positions[slide.Id] = point.Y;
            }

            return positions;
        }

        private void AnimateSlideListReorder(Dictionary<int, double> oldPositions)
        {
            if (oldPositions == null || oldPositions.Count == 0 || SlideListBox == null)
            {
                return;
            }

            SlideListBox.UpdateLayout();

            for (int i = 0; i < SlideListBox.Items.Count; i++)
            {
                if (SlideListBox.Items[i] is not Slide slide || !oldPositions.TryGetValue(slide.Id, out var oldY))
                {
                    continue;
                }

                if (SlideListBox.ItemContainerGenerator.ContainerFromIndex(i) is not ListBoxItem item)
                {
                    continue;
                }

                var newY = item.TransformToAncestor(SlideListBox).Transform(new System.Windows.Point(0, 0)).Y;
                var delta = oldY - newY;
                if (Math.Abs(delta) < 0.5)
                {
                    continue;
                }

                if (item.RenderTransform is not TranslateTransform translate)
                {
                    translate = new TranslateTransform();
                    item.RenderTransform = translate;
                }

                translate.BeginAnimation(TranslateTransform.YProperty, null);
                translate.Y = delta;

                var animation = new DoubleAnimation
                {
                    To = 0,
                    Duration = TimeSpan.FromMilliseconds(160),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };

                animation.Completed += (_, _) =>
                {
                    translate.BeginAnimation(TranslateTransform.YProperty, null);
                    translate.Y = 0;
                };

                translate.BeginAnimation(TranslateTransform.YProperty, animation);
            }
        }

        private sealed class SlideInsertAdorner : Adorner
        {
            private readonly System.Windows.Media.Pen _linePen;
            private bool _drawAfter;

            public SlideInsertAdorner(UIElement adornedElement) : base(adornedElement)
            {
                IsHitTestVisible = false;
                _linePen = new System.Windows.Media.Pen(
                    new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#FF9800")),
                    4);
                _linePen.Freeze();
            }

            public void SetPosition(bool drawAfter)
            {
                if (_drawAfter == drawAfter)
                {
                    return;
                }

                _drawAfter = drawAfter;
                InvalidateVisual();
            }

            protected override void OnRender(DrawingContext drawingContext)
            {
                base.OnRender(drawingContext);

                var width = AdornedElement.RenderSize.Width;
                var y = _drawAfter ? AdornedElement.RenderSize.Height : 0;
                drawingContext.DrawLine(_linePen, new System.Windows.Point(0, y), new System.Windows.Point(width, y));
            }
        }

        #endregion

        /// <summary>
        /// 文本编辑器面板鼠标点击事件（只在点击编辑区域空白处时取消编辑框选中状态）
        /// </summary>
        private void TextEditorPanel_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            // 只在文本编辑器可见时处理
            if (TextEditorPanel.Visibility != Visibility.Visible)
                return;

            // 统一逻辑：弹窗经文模式也复用同一套悬浮工具栏显示/隐藏链路。
            // 当工具栏已打开且当前不是文本框编辑态，点击弹窗以外区域即隐藏。
            if (BibleToolbar?.IsOpen == true && _selectedTextBox == null && _isBiblePopupOverlayVisible)
            {
                var originalSource = e.OriginalSource as DependencyObject;
                bool inPopupOverlay =
                    (MainBiblePopupOverlayImage != null && IsDescendantOf(originalSource, MainBiblePopupOverlayImage)) ||
                    (MainBiblePopupOverlayCloseButton != null && IsDescendantOf(originalSource, MainBiblePopupOverlayCloseButton));

                var popupChild = BibleToolbar.Child as DependencyObject;
                bool inToolbarPopup = popupChild != null && IsDescendantOf(originalSource, popupChild);

                bool inAnySidePanelPopup = IsClickInsideAnyTextEditorSidePopup(originalSource);

                if (!inPopupOverlay && !inToolbarPopup && !inAnySidePanelPopup)
                {
                    HideBibleFloatingToolbar();
                }
            }

            //System.Diagnostics.Debug.WriteLine($"[TextEditorPanel_PreviewMouseDown] 开始处理");
            //System.Diagnostics.Debug.WriteLine($"   - OriginalSource: {e.OriginalSource?.GetType().Name}");

            // 检查点击是否在 DraggableTextBox 内部
            var clickedElement = e.OriginalSource as DependencyObject;
            while (clickedElement != null)
            {
                if (clickedElement is DraggableTextBox)
                {
                    //System.Diagnostics.Debug.WriteLine($"   -  点击在文本框内，不处理");
                    // 点击在文本框内部，不处理（让文本框自己处理）
                    return;
                }

                // 检查是否点击在工具栏、面板等控件上
                if (clickedElement is FrameworkElement fe)
                {
                    if (fe.Name?.Contains("Toolbar") == true ||
                        fe.Name?.Contains("Panel") == true ||
                        fe.Name?.Contains("Popup") == true ||
                        fe.Name?.Contains("Button") == true ||
                        fe.Name?.Contains("Border") == true)
                    {
                        //System.Diagnostics.Debug.WriteLine($"   -  点击在工具栏/按钮上: {fe.Name}，不处理");
                        return;
                    }
                }

                // 修复：只对 Visual 或 Visual3D 使用 VisualTreeHelper.GetParent
                // 对于非 Visual 元素（如 Run、Paragraph 等文档元素），使用 LogicalTreeHelper
                if (clickedElement is Visual || clickedElement is System.Windows.Media.Media3D.Visual3D)
                {
                    clickedElement = VisualTreeHelper.GetParent(clickedElement);
                }
                else
                {
                    clickedElement = LogicalTreeHelper.GetParent(clickedElement);
                }
            }

            // 只有当点击在EditorCanvas内的空白区域时才处理
            // 这个判断通过EditorCanvas_MouseDown事件来处理，这里不再重复处理
            //System.Diagnostics.Debug.WriteLine($"   -  点击在其他区域，交由EditorCanvas_MouseDown处理");
        }

        private bool IsClickInsideAnyTextEditorSidePopup(DependencyObject originalSource)
        {
            bool IsInPopup(Popup popup)
            {
                if (popup == null || !popup.IsOpen)
                {
                    return false;
                }

                var child = popup.Child as DependencyObject;
                return child != null && IsDescendantOf(originalSource, child);
            }

            return IsInPopup(BorderSettingsPopup) ||
                   IsInPopup(BackgroundSettingsPopup) ||
                   IsInPopup(TextColorSettingsPopup) ||
                   IsInPopup(ShadowSettingsPopup) ||
                   IsInPopup(SpacingSettingsPopup) ||
                   IsInPopup(AnimationSettingsPopup);
        }

        /// <summary>
        /// 文本编辑器面板键盘事件（处理PageUp/PageDown切换幻灯片）
        /// </summary>
        private async void TextEditorPanel_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Handled) return;
            if ((e.Key == Key.C || e.Key == Key.V) && Keyboard.Modifiers == ModifierKeys.Control &&
                IsNativeTextClipboardInput(Keyboard.FocusedElement as DependencyObject)) return;
            // 只在文本编辑器可见时处理
            if (TextEditorPanel.Visibility != Visibility.Visible)
                return;

            int selectedCount = GetActiveSelectedTextBoxes().Count;
            bool isBatchSelection = selectedCount > 1;

            // 文本框编辑状态下交由 RichTextBox 自己处理复制粘贴等文本快捷键
            if (!isBatchSelection && _selectedTextBox?.IsInEditMode == true)
            {
                return;
            }

            if (TryHandleBiblePopupOverlayNavigationKey(e.Key))
            {
                e.Handled = true;
                return;
            }

            bool ctrlPressed = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
            if (ctrlPressed && e.Key == Key.A)
            {
                SelectMultipleTextBoxes(_textBoxes);
                foreach (var tb in _textBoxes)
                {
                    if (tb.IsInEditMode)
                    {
                        tb.ExitEditMode();
                    }
                }
                e.Handled = true;
                return;
            }

            if (ctrlPressed && e.Key == Key.C)
            {
                await CopyTextBoxToClipboardAsync(null);
                e.Handled = true;
                return;
            }

            if (ctrlPressed && e.Key == Key.X)
            {
                await CopyTextBoxToClipboardAsync(null);
                await DeleteSelectedTextBoxesAsync();
                e.Handled = true;
                return;
            }

            if (ctrlPressed && e.Key == Key.V)
            {
                await PasteTextBoxFromClipboardAsync(null);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Delete)
            {
                await DeleteSelectedTextBoxesAsync();
                e.Handled = true;
                return;
            }

            // PageUp: 切换到上一张幻灯片
            if (e.Key == System.Windows.Input.Key.PageUp)
            {
                NavigateToPreviousSlide();
                e.Handled = true; // 阻止事件冒泡，避免触发全局热键
                //System.Diagnostics.Debug.WriteLine(" 文本编辑器: PageUp 切换幻灯片");
            }
            // PageDown: 切换到下一张幻灯片
            else if (e.Key == System.Windows.Input.Key.PageDown)
            {
                NavigateToNextSlide();
                e.Handled = true; // 阻止事件冒泡，避免触发全局热键
                //System.Diagnostics.Debug.WriteLine(" 文本编辑器: PageDown 切换幻灯片");
            }
        }

        /// <summary>
        /// 切换到上一张幻灯片（循环：第一张时跳到最后一张）
        /// </summary>
        internal void NavigateToPreviousSlide()
        {
            if (!CanSwitchSlideWhileProjecting())
                return;

            if (SlideListBox.Items.Count == 0)
                return;

            int currentIndex = SlideListBox.SelectedIndex;
            if (currentIndex > 0)
            {
                // 不是第一张，切换到上一张
                SlideListBox.SelectedIndex = currentIndex - 1;
                //System.Diagnostics.Debug.WriteLine($"⬆ 切换到上一张幻灯片: Index={currentIndex - 1}");
            }
            else
            {
                // 第一张，循环到最后一张
                SlideListBox.SelectedIndex = SlideListBox.Items.Count - 1;
                //System.Diagnostics.Debug.WriteLine($" 循环到最后一张幻灯片: Index={SlideListBox.Items.Count - 1}");
            }

            // 自动滚动到当前幻灯片
            ScrollToCurrentSlide();
        }

        /// <summary>
        /// 切换到下一张幻灯片（循环：最后一张时回到第一张）
        /// </summary>
        internal void NavigateToNextSlide()
        {
            if (!CanSwitchSlideWhileProjecting())
                return;

            if (SlideListBox.Items.Count == 0)
                return;

            int currentIndex = SlideListBox.SelectedIndex;
            if (currentIndex < SlideListBox.Items.Count - 1)
            {
                // 不是最后一张，切换到下一张
                SlideListBox.SelectedIndex = currentIndex + 1;
                //System.Diagnostics.Debug.WriteLine($"⬇ 切换到下一张幻灯片: Index={currentIndex + 1}");
            }
            else
            {
                // 最后一张，循环回到第一张
                SlideListBox.SelectedIndex = 0;
                //System.Diagnostics.Debug.WriteLine($" 循环回到第一张幻灯片: Index=0");
            }

            // 自动滚动到当前幻灯片
            ScrollToCurrentSlide();
        }

        /// <summary>
        /// 滚动到当前选中的幻灯片
        /// </summary>
        private void ScrollToCurrentSlide()
        {
            if (SlideListBox.SelectedItem != null)
            {
                SlideListBox.ScrollIntoView(SlideListBox.SelectedItem);
            }
        }

        /// <summary>
        /// 幻灯片列表鼠标滚动事件（支持在幻灯片区域滚动）
        /// </summary>
        private void SlideScrollViewer_PreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
        {
            // 获取 ScrollViewer
            var scrollViewer = sender as ScrollViewer;
            if (scrollViewer == null)
                return;

            // 滚动幻灯片列表
            if (e.Delta > 0)
            {
                // 向上滚动
                scrollViewer.LineUp();
                scrollViewer.LineUp();
                scrollViewer.LineUp();
            }
            else
            {
                // 向下滚动
                scrollViewer.LineDown();
                scrollViewer.LineDown();
                scrollViewer.LineDown();
            }

            e.Handled = true;
        }

        /// <summary>
        /// 加载幻灯片内容到编辑器
        /// </summary>
        private async Task LoadSlide(Slide slide)
        {
            try
            {
                if (!TryRequireSlidesFeature())
                {
                    return;
                }

                // [缩略图调试] 输出幻灯片信息和缩略图路径
                //System.Diagnostics.Debug.WriteLine($"\n========== [缩略图调试] ==========");
                //System.Diagnostics.Debug.WriteLine($" 幻灯片ID: {slide.Id}");
                //System.Diagnostics.Debug.WriteLine($" 幻灯片标题: {slide.Title}");
                //System.Diagnostics.Debug.WriteLine($" 排序顺序: {slide.SortOrder}");
                //System.Diagnostics.Debug.WriteLine($" 缩略图路径: {slide.ThumbnailPath ?? "无"}");
                //System.Diagnostics.Debug.WriteLine($" 主图路径: {slide.BackgroundImagePath ?? "无"}");
                //
                //if (!string.IsNullOrEmpty(slide.ThumbnailPath))
                //{
                //    //System.Diagnostics.Debug.WriteLine($" 缩略图文件名: {System.IO.Path.GetFileName(slide.ThumbnailPath)}");
                //    //System.Diagnostics.Debug.WriteLine($" 缩略图存在: {System.IO.File.Exists(slide.ThumbnailPath)}");
                //}
                //
                //if (!string.IsNullOrEmpty(slide.BackgroundImagePath))
                //{
                //    //System.Diagnostics.Debug.WriteLine($" 主图文件名: {System.IO.Path.GetFileName(slide.BackgroundImagePath)}");
                //    //System.Diagnostics.Debug.WriteLine($" 主图存在: {System.IO.File.Exists(slide.BackgroundImagePath)}");
                //}
                //System.Diagnostics.Debug.WriteLine($"====================================\n");

                _currentSlide = slide;
                if (_isProjectionLocked &&
                    (!_lockedProjectionProjectId.HasValue || !_lockedProjectionSlideId.HasValue) &&
                    _currentTextProject?.Id > 0 &&
                    slide?.Id > 0)
                {
                    _lockedProjectionProjectId = _currentTextProject.Id;
                    _lockedProjectionSlideId = slide.Id;
                }

                // 清空画布
                ClearEditorCanvas();

                //  加载背景（支持视频背景）
                if (!string.IsNullOrEmpty(slide.BackgroundImagePath) &&
                    System.IO.File.Exists(slide.BackgroundImagePath))
                {
                    // 判断是视频还是图片
                    bool isVideo = slide.VideoBackgroundEnabled && IsVideoFile(slide.BackgroundImagePath);

#if DEBUG
                    //System.Diagnostics.Debug.WriteLine($"[LoadSlide] 背景路径: {System.IO.Path.GetFileName(slide.BackgroundImagePath)}");
                    //System.Diagnostics.Debug.WriteLine($"[LoadSlide] VideoBackgroundEnabled: {slide.VideoBackgroundEnabled}");
                    //System.Diagnostics.Debug.WriteLine($"[LoadSlide] IsVideoFile: {IsVideoFile(slide.BackgroundImagePath)}");
                    //System.Diagnostics.Debug.WriteLine($"[LoadSlide] isVideo: {isVideo}");
                    //System.Diagnostics.Debug.WriteLine($"[LoadSlide] _isProjectionLocked: {_isProjectionLocked}");
                    //System.Diagnostics.Debug.WriteLine($"[LoadSlide] IsProjectionActive: {_projectionManager?.IsProjectionActive ?? false}");
#endif

                    if (isVideo)
                    {
                        //  视频背景：主屏幕正常加载视频
                        //  锁定模式下，投影使用独立的 MediaElement，主屏幕也正常显示视频
                        // 这样主屏幕可以正常预览，投影独立播放
#if DEBUG
                        //System.Diagnostics.Debug.WriteLine($" [LoadSlide] 加载视频背景");
                        //System.Diagnostics.Debug.WriteLine($"   - 视频路径: {slide.BackgroundImagePath}");
                        //System.Diagnostics.Debug.WriteLine($"   - 循环播放: {slide.VideoLoopEnabled}");
                        //System.Diagnostics.Debug.WriteLine($"   - 锁定状态: {_isProjectionLocked}");
#endif
                        LoadVideoBackground(slide);
                    }
                    else
                    {
                        // 图片背景
                        var bitmap = SkiaWpfHelper.LoadBitmapSource(slide.BackgroundImagePath);
                        if (bitmap == null)
                        {
                            throw new InvalidOperationException("图片背景解码失败");
                        }

                        EditorCanvas.Background = new ImageBrush(bitmap)
                        {
                            Stretch = Stretch.Fill
                        };
                    }
                }
                else
                {
                    // 无背景图：设置Canvas背景色
                    EditorCanvas.Background = BuildSlideBackgroundBrush(slide);
                }

                // 加载文本元素（包含富文本片段）
                var elements = await _textElementRepository.GetBySlideWithRichTextAsync(slide.Id);

//#if DEBUG
//                int totalSpans = elements.Sum(e => e.RichTextSpans?.Count ?? 0);
//                //System.Diagnostics.Debug.WriteLine($"[加载幻灯片] ID={slide.Id}, Title={slide.Title}, Elements={elements.Count}, RichTextSpans={totalSpans}");
//#endif

                foreach (var element in elements)
                {
                    var textBox = new DraggableTextBox(element);

                    // 应用字体
                    var fontFamilyToApply = FindFontFamilyByName(element.FontFamily);
                    if (fontFamilyToApply != null)
                    {
                        textBox.ApplyFontFamily(fontFamilyToApply);
                    }

                    AddTextBoxToCanvas(textBox);
                }

                EnsureNoticeAnimationLoopState();

                //System.Diagnostics.Debug.WriteLine($" 加载幻灯片成功: ID={slide.Id}, Title={slide.Title}, Elements={elements.Count}");
                
                // 恢复分割配置
                await RestoreSplitConfigAsync(slide);
                
                // 加载完成后，如果投影已开启且未锁定，自动更新投影
                if (_projectionManager.IsProjectionActive && !_isProjectionLocked)
                {
                    // 延迟一点点，确保UI渲染完成
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        UpdateProjectionFromCanvas();
                        //System.Diagnostics.Debug.WriteLine(" 幻灯片加载后已自动更新投影");
                    }), System.Windows.Threading.DispatcherPriority.Render);
                }

                // 预解析下一个/上一个视频（异步，不阻塞）
                _ = PreparseAdjacentVideosAsync(slide);
            }
            catch (Exception ex)
            {
                //System.Diagnostics.Debug.WriteLine($" 加载幻灯片失败: {ex.Message}");
                WpfMessageBox.Show($"加载幻灯片失败: {ex.Message}", "错误", 
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        ///  已禁用：切换前预解析相邻视频（简化为跟主屏幕WPF一样的逻辑）
        /// </summary>
        private async System.Threading.Tasks.Task PreparseAdjacentVideosBeforeSwitchAsync(Slide targetSlide)
        {
            //  简化：去掉预解析，直接播放更简单稳定
            await System.Threading.Tasks.Task.CompletedTask;
            return;
        }

        /// <summary>
        ///  已禁用：预解析相邻幻灯片的视频（简化为跟主屏幕WPF一样的逻辑）
        /// </summary>
        private async System.Threading.Tasks.Task PreparseAdjacentVideosAsync(Slide currentSlide)
        {
            //  简化：去掉预解析，直接播放更简单稳定
            await System.Threading.Tasks.Task.CompletedTask;
            return;
        }


        /// <summary>
        /// 新建幻灯片按钮点击事件
        /// </summary>
        private async void BtnAddSlide_Click(object sender, RoutedEventArgs e)
        {
            if (!TryRequireSlidesFeature())
                return;

            if (_currentTextProject == null)
                return;

            try
            {
                // 获取当前幻灯片总数（用于生成标题序号）
                var slideCount = await _textProjectService.GetSlideCountAsync(_currentTextProject.Id);
                
                // 获取当前最大排序号（用于SortOrder）
                int maxOrder = await _textProjectService.GetMaxSlideSortOrderAsync(_currentTextProject.Id);

                // 创建新幻灯片（标题序号 = 总数 + 1）
                var newSlide = new Slide
                {
                    ProjectId = _currentTextProject.Id,
                    Title = $"幻灯片 {slideCount + 1}",
                    SortOrder = maxOrder + 1,
                    BackgroundColor = GetCurrentSlideThemeBackgroundColorHex(),
                    SplitMode = -1,  // 默认无分割模式
                    SplitStretchMode = _splitImageDisplayModePreference  // 使用全局分割显示偏好
                };

                await _textProjectService.AddSlideAsync(newSlide);
                QueueAiSermonProjectContextRefresh();

                // 刷新幻灯片列表
                await LoadSlideList();

                // 选中新建的幻灯片
                SlideListBox.SelectedItem = newSlide;

                //System.Diagnostics.Debug.WriteLine($" 新建幻灯片成功: ID={newSlide.Id}, Title={newSlide.Title}");
            }
            catch (Exception ex)
            {
                //System.Diagnostics.Debug.WriteLine($" 新建幻灯片失败: {ex.Message}");
                WpfMessageBox.Show($"新建幻灯片失败: {ex.Message}", "错误", 
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 复制幻灯片按钮点击事件
        /// </summary>
        private async void BtnCopySlide_Click(object sender, RoutedEventArgs e)
        {
            await RunSlideClipboardOperationAsync(paste: false);
        }

        private async Task CopySelectedSlideAsync()
        {
            if (!TryRequireSlidesFeature())
                return;

            if (SlideListBox.SelectedItem is not Slide sourceSlide)
            {
                WpfMessageBox.Show("请先选择要复制的幻灯片", "提示", 
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                // 先保存当前编辑态，避免从数据库读取到旧内容（会导致多行文本在副本中被拼接）。
                bool hasPendingChanges = BtnSaveTextProject.Background is SolidColorBrush saveBrush
                                         && saveBrush.Color == Colors.LightGreen;
                if (hasPendingChanges)
                {
                    var saveResult = await SaveTextEditorStateAsync(
                        SaveTrigger.SlideSwitch,
                        _textBoxes.ToList(),
                        persistAdditionalState: true,
                        saveThumbnail: false);

                    if (!saveResult.Succeeded)
                    {
                        WpfMessageBox.Show(
                            $"复制前保存失败：{saveResult.Exception?.Message}",
                            "错误",
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);
                        return;
                    }
                }

                // 加载源幻灯片的所有元素（包含富文本片段）
                var sourceElements = await _textElementRepository.GetBySlideWithRichTextAsync(sourceSlide.Id);
                var clipboardElements = new List<SlideClipboardElementData>();
                foreach (var sourceElement in sourceElements)
                {
                    var elementTemplate = _textProjectService.CloneElement(sourceElement);
                    var spans = CloneRichTextSpans(sourceElement.RichTextSpans);
                    clipboardElements.Add(new SlideClipboardElementData
                    {
                        ElementTemplate = elementTemplate,
                        RichTextSpans = spans
                    });
                }

                _slideClipboardData = new SlideClipboardData
                {
                    SlideTemplate = CreateSlideTemplate(sourceSlide),
                    Elements = clipboardElements
                };

                ShowToast("已复制幻灯片，选中目标页后按 Ctrl+V 粘贴");
            }
            catch (Exception ex)
            {
                //System.Diagnostics.Debug.WriteLine($" 复制幻灯片失败: {ex.Message}");
                WpfMessageBox.Show($"复制幻灯片失败: {ex.Message}", "错误", 
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BtnPasteSlide_Click(object sender, RoutedEventArgs e)
        {
            await RunSlideClipboardOperationAsync(paste: true);
        }

        private async Task PasteSelectedSlideAsync()
        {
            if (!TryRequireSlidesFeature())
                return;

            if (_currentTextProject == null)
            {
                WpfMessageBox.Show("请先打开目标项目", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_slideClipboardData == null || _slideClipboardData.SlideTemplate == null)
            {
                WpfMessageBox.Show("没有可粘贴的幻灯片", "提示",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                bool hasPendingChanges = BtnSaveTextProject.Background is SolidColorBrush saveBrush
                                         && saveBrush.Color == Colors.LightGreen;
                if (hasPendingChanges)
                {
                    var saveResult = await SaveTextEditorStateAsync(
                        SaveTrigger.SlideSwitch,
                        _textBoxes.ToList(),
                        persistAdditionalState: true,
                        saveThumbnail: false);

                    if (!saveResult.Succeeded)
                    {
                        WpfMessageBox.Show(
                            $"粘贴前保存失败：{saveResult.Exception?.Message}",
                            "错误",
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);
                        return;
                    }
                }

                var pastedSlide = await PasteSlideFromClipboardAsync();
                if (pastedSlide == null)
                {
                    return;
                }

                SlideListBox.SelectionChanged -= SlideListBox_SelectionChanged;
                try
                {
                    await LoadSlide(pastedSlide);
                    await Task.Delay(150);

                    var thumbnailPath = SaveSlideThumbnail(pastedSlide.Id);
                    if (!string.IsNullOrEmpty(thumbnailPath))
                    {
                        pastedSlide.ThumbnailPath = thumbnailPath;
                    }

                    await LoadSlideList();
                    QueueAiSermonProjectContextRefresh();
                    SlideListBox.SelectedItem = pastedSlide;
                }
                finally
                {
                    SlideListBox.SelectionChanged += SlideListBox_SelectionChanged;
                }

                ShowToast("幻灯片已粘贴");
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"粘贴幻灯片失败: {ex.Message}", "错误",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task<Slide> PasteSlideFromClipboardAsync()
        {
            if (!TryRequireSlidesFeature())
            {
                return null;
            }

            if (_slideClipboardData == null || _slideClipboardData.SlideTemplate == null || _currentTextProject == null)
            {
                return null;
            }

            var template = _slideClipboardData.SlideTemplate;
            int insertSortOrder = await ResolvePasteInsertSortOrderAsync();
            var slidesToUpdate = (await _textProjectService.GetSlidesByProjectAsync(_currentTextProject.Id))
                .Where(s => s.SortOrder >= insertSortOrder)
                .ToList();

            foreach (var slide in slidesToUpdate)
            {
                slide.SortOrder++;
            }

            if (slidesToUpdate.Count > 0)
            {
                await _textProjectService.UpdateSlideSortOrdersAsync(slidesToUpdate);
            }

            var newSlide = new Slide
            {
                ProjectId = _currentTextProject.Id,
                Title = $"{template.Title} (副本)",
                SortOrder = insertSortOrder,
                BackgroundColor = template.BackgroundColor,
                BackgroundImagePath = template.BackgroundImagePath,
                BackgroundGradientEnabled = template.BackgroundGradientEnabled,
                BackgroundGradientStartColor = template.BackgroundGradientStartColor,
                BackgroundGradientEndColor = template.BackgroundGradientEndColor,
                BackgroundGradientDirection = template.BackgroundGradientDirection,
                BackgroundOpacity = template.BackgroundOpacity,
                SplitMode = template.SplitMode,
                SplitStretchMode = template.SplitStretchMode,
                SplitRegionsData = template.SplitRegionsData,
                VideoBackgroundEnabled = template.VideoBackgroundEnabled,
                VideoLoopEnabled = template.VideoLoopEnabled,
                VideoVolume = template.VideoVolume,
                OutputMode = template.OutputMode
            };

            await _textProjectService.AddSlideAsync(newSlide);
            QueueAiSermonProjectContextRefresh();

            foreach (var clipboardElement in _slideClipboardData.Elements)
            {
                var newElement = _textProjectService.CloneElement(clipboardElement.ElementTemplate);
                newElement.SlideId = newSlide.Id;
                newElement.ProjectId = _currentTextProject.Id;
                await _textProjectService.AddElementAsync(newElement);

                if (clipboardElement.RichTextSpans != null && clipboardElement.RichTextSpans.Count > 0)
                {
                    var spansToSave = CloneRichTextSpans(clipboardElement.RichTextSpans);
                    foreach (var span in spansToSave)
                    {
                        span.TextElementId = newElement.Id;
                    }

                    await _richTextSpanRepository.SaveForTextElementAsync(newElement.Id, spansToSave);
                }
            }

            return newSlide;
        }

        private async Task<int> ResolvePasteInsertSortOrderAsync()
        {
            if (_currentTextProject == null)
            {
                return 1;
            }

            if (SlideListBox.SelectedItem is Slide selectedSlide && selectedSlide.ProjectId == _currentTextProject.Id)
            {
                return selectedSlide.SortOrder + 1;
            }

            int maxOrder = await _textProjectService.GetMaxSlideSortOrderAsync(_currentTextProject.Id);
            return maxOrder + 1;
        }

        private static Slide CreateSlideTemplate(Slide sourceSlide)
        {
            return new Slide
            {
                Title = sourceSlide.Title,
                BackgroundColor = sourceSlide.BackgroundColor,
                BackgroundImagePath = sourceSlide.BackgroundImagePath,
                BackgroundGradientEnabled = sourceSlide.BackgroundGradientEnabled,
                BackgroundGradientStartColor = sourceSlide.BackgroundGradientStartColor,
                BackgroundGradientEndColor = sourceSlide.BackgroundGradientEndColor,
                BackgroundGradientDirection = sourceSlide.BackgroundGradientDirection,
                BackgroundOpacity = sourceSlide.BackgroundOpacity,
                SplitMode = sourceSlide.SplitMode,
                SplitStretchMode = sourceSlide.SplitStretchMode,
                SplitRegionsData = sourceSlide.SplitRegionsData,
                VideoBackgroundEnabled = sourceSlide.VideoBackgroundEnabled,
                VideoLoopEnabled = sourceSlide.VideoLoopEnabled,
                VideoVolume = sourceSlide.VideoVolume,
                OutputMode = sourceSlide.OutputMode
            };
        }

        /// <summary>
        /// 删除幻灯片按钮点击事件（直接删除,不弹窗确认）
        /// </summary>
        private async void BtnDeleteSlide_Click(object sender, RoutedEventArgs e)
        {
            if (!TryRequireSlidesFeature())
                return;

            if (_isDeletingSlide)
                return;

            if (SlideListBox.SelectedItem is not Slide selectedSlide)
                return;

            _isDeletingSlide = true;

            // 保存要删除的幻灯片ID和当前选中索引
            int slideIdToDelete = selectedSlide.Id;
            int currentSelectedIndex = SlideListBox.SelectedIndex;

            try
            {
                //  从数据库重新加载实体，确保实体是从当前 DbContext 加载的
                // 这样可以避免乐观并发异常
                var slideToDelete = await _textProjectService.GetSlideByIdAsync(slideIdToDelete);
                if (slideToDelete == null)
                {
#if DEBUG
                    System.Diagnostics.Debug.WriteLine($" 幻灯片不存在: ID={slideIdToDelete}");
#endif
                    // 刷新列表，可能已经被删除了
                    await LoadSlideList();
                    return;
                }

                // 临时禁用 SelectionChanged 事件，避免删除后刷新列表时触发保存操作
                SlideListBox.SelectionChanged -= SlideListBox_SelectionChanged;

                try
                {
                    // 如果当前正在显示要删除的幻灯片，先切换到其他幻灯片
                    // 这样可以避免在删除时尝试保存已删除的文本元素
                    var allSlides = await _textProjectService.GetSlidesByProjectAsync(_currentTextProject.Id);
                    
                    var slideToSwitchTo = allSlides.FirstOrDefault(s => s.Id != slideIdToDelete);
                    if (slideToSwitchTo != null)
                    {
                        // 先切换到其他幻灯片（不触发 SelectionChanged，因为已禁用）
                        await LoadSlide(slideToSwitchTo);
                    }
                    else
                    {
                        // 如果没有其他幻灯片，清空画布
                        EditorCanvas.Children.Clear();
                        _textBoxes.Clear();
                        _selectedTextBox = null;
                    }

                    // 删除幻灯片（级联删除会自动删除关联的 TextElements 和 RichTextSpans）
                    await _textProjectService.DeleteSlideAsync(slideIdToDelete);
                    QueueAiSermonProjectContextRefresh();

                    // 刷新幻灯片列表（此时 SelectionChanged 已被禁用，不会触发保存）
                    await LoadSlideList();

                    // 选中合适的幻灯片
                    if (SlideListBox.Items.Count > 0)
                    {
                        int targetIndex = currentSelectedIndex < SlideListBox.Items.Count 
                            ? currentSelectedIndex 
                            : SlideListBox.Items.Count - 1;
                        SlideListBox.SelectedIndex = targetIndex;
                        
                        // 手动加载选中的幻灯片（因为 SelectionChanged 被禁用了）
                        if (SlideListBox.SelectedItem is Slide targetSlide)
                        {
                            await LoadSlide(targetSlide);
                        }
                    }

#if DEBUG
                    System.Diagnostics.Debug.WriteLine($" 删除幻灯片成功: ID={slideIdToDelete}, Title={selectedSlide.Title}");
#endif
                }
                finally
                {
                    // 恢复 SelectionChanged 事件
                    SlideListBox.SelectionChanged += SlideListBox_SelectionChanged;
                }
            }
            catch (Exception ex)
            {
#if DEBUG
                System.Diagnostics.Debug.WriteLine($" 删除幻灯片失败: {ex.Message}");
#endif
                WpfMessageBox.Show($"删除幻灯片失败: {ex.Message}", "错误", 
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isDeletingSlide = false;
            }
        }

        /// <summary>
        /// 文本编辑器面板滚轮事件：经文弹窗显示时用于滚动经文并同步投影。
        /// </summary>
        private void TextEditorPanel_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            _ = sender;
            if (HandleBiblePopupOverlayMouseWheel(e))
            {
                e.Handled = true;
            }
        }

        /// <summary>
        /// 经文弹窗预览层滚轮：优先用于经文滚动并同步投影。
        /// </summary>
        private void MainBiblePopupOverlayImage_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            _ = sender;
            if (HandleBiblePopupOverlayMouseWheel(e))
            {
                e.Handled = true;
            }
        }

        /// <summary>
        /// 经文弹窗预览层点击：呼出悬浮工具栏，便于直接调整动画参数。
        /// </summary>
        private void MainBiblePopupOverlayImage_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _ = sender;
            if (HandleBiblePopupOverlayClick(e))
            {
                e.Handled = true;
                return;
            }

            if (TryOpenBibleToolbarForPopupOverlay())
            {
                e.Handled = true;
            }
        }

        /// <summary>
        /// 加载幻灯片列表
        /// </summary>
        private async Task LoadSlideList()
        {
            if (!TryRequireSlidesFeature())
                return;

            if (_currentTextProject == null)
                return;

            await NormalizeSlideSortOrdersIfNeededAsync(_currentTextProject.Id);
            var slides = await _textProjectService.GetSlidesByProjectWithElementsAsync(_currentTextProject.Id);

            // 加载缩略图路径
            var thumbnailDir = System.IO.Path.Combine(
                System.IO.Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location),
                "Thumbnails");
            
            foreach (var slide in slides)
            {
                var thumbnailPath = System.IO.Path.Combine(thumbnailDir, $"slide_{slide.Id}.png");
                if (System.IO.File.Exists(thumbnailPath))
                {
                    slide.ThumbnailPath = thumbnailPath;
                }
            }

            // 保存当前选中的索引
            int previousSelectedIndex = SlideListBox.SelectedIndex;
            
            SlideListBox.ItemsSource = slides;

            // 如果有幻灯片，恢复选中或默认选中第一个
            if (slides.Any())
            {
                // 如果之前有选中项，恢复选中；否则默认选中第一个
                int targetIndex = previousSelectedIndex >= 0 && previousSelectedIndex < slides.Count 
                    ? previousSelectedIndex 
                    : 0;
                
                // 先清空选中项，然后再设置，强制触发SelectionChanged事件
                SlideListBox.SelectedIndex = -1;
                SlideListBox.SelectedIndex = targetIndex;
                
                //System.Diagnostics.Debug.WriteLine($" 强制选中幻灯片: Index={targetIndex}");
            }

            //System.Diagnostics.Debug.WriteLine($" 加载幻灯片列表: Count={slides.Count}");
        }

        /// <summary>
        /// 只在排序异常时修复 SortOrder（重复/非连续/小于1），避免历史脏数据影响拖拽与删除。
        /// </summary>
        private async Task NormalizeSlideSortOrdersIfNeededAsync(int projectId)
        {
            if (!TryRequireSlidesFeature())
            {
                return;
            }

            if (_isNormalizingSlideSortOrder || projectId <= 0)
            {
                return;
            }

            _isNormalizingSlideSortOrder = true;
            try
            {
                var slides = await _textProjectService.GetSlidesByProjectAsync(projectId);
                if (slides == null || slides.Count <= 1)
                {
                    return;
                }

                bool needsNormalize = false;
                for (int i = 0; i < slides.Count; i++)
                {
                    int expectedOrder = i + 1;
                    if (slides[i].SortOrder != expectedOrder)
                    {
                        needsNormalize = true;
                        break;
                    }
                }

                if (!needsNormalize)
                {
                    return;
                }

                for (int i = 0; i < slides.Count; i++)
                {
                    slides[i].SortOrder = i + 1;
                }

                await _textProjectService.UpdateSlideSortOrdersAsync(slides);
            }
            catch
            {
                // 自愈失败不阻断主流程，后续由正常操作继续兜底。
            }
            finally
            {
                _isNormalizingSlideSortOrder = false;
            }
        }

        /// <summary>
        /// 刷新幻灯片列表（保持当前选中项）
        /// </summary>
        private async Task RefreshSlideList()
        {
            if (!TryRequireSlidesFeature())
                return;

            if (_currentTextProject == null)
                return;

            var currentSelectedSlide = SlideListBox.SelectedItem as Slide;
            var currentSelectedId = currentSelectedSlide?.Id;

            // 通过保护位屏蔽转发链路中的 SelectionChanged，避免保存后触发 LoadSlide 造成视觉跳变。
            _isRevertingSlideSelection = true;

            try
            {
                // 先清空ItemsSource，强制UI重新绑定
                SlideListBox.ItemsSource = null;
                
                // 重新加载列表
                await LoadSlideList();
                
                // 尝试恢复选中项（不会触发SelectionChanged）
                if (currentSelectedId.HasValue)
                {
                    var updatedSlide = (SlideListBox.ItemsSource as List<Slide>)?.FirstOrDefault(s => s.Id == currentSelectedId.Value);
                    if (updatedSlide != null)
                    {
                        SlideListBox.SelectedItem = updatedSlide;
                    }
                }
                
                //System.Diagnostics.Debug.WriteLine($" 刷新幻灯片列表完成（未重新加载幻灯片内容）");
            }
            finally
            {
                _isRevertingSlideSelection = false;
            }
        }

        /// <summary>
        /// 生成当前画布的缩略图
        /// </summary>
        private BitmapSource GenerateThumbnail()
        {
            var canvasParent = EditorCanvas.Parent as Grid;
            return _textEditorThumbnailService?.GenerateThumbnail(canvasParent, _textBoxes);
        }

        /// <summary>
        /// 保存当前幻灯片的缩略图到临时文件
        /// </summary>
        private string SaveSlideThumbnail(int slideId)
        {
            try
            {
                var canvasParent = EditorCanvas.Parent as Grid;
                var thumbnailDir = System.IO.Path.Combine(
                    System.IO.Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location),
                    "Thumbnails");

                return _textEditorThumbnailService?.SaveSlideThumbnail(
                    slideId,
                    canvasParent,
                    _textBoxes,
                    thumbnailDir);
            }
            catch (Exception)
            {
                //System.Diagnostics.Debug.WriteLine($" 保存缩略图失败: {ex.Message}");
                return null;
            }
        }

        #endregion

    }
}
