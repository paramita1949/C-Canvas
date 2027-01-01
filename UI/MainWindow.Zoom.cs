using System;
using System.Windows;
using System.Windows.Input;
using ImageColorChanger.Core;
using ImageColorChanger.Database.Models.Enums;
using Point = System.Windows.Point;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        #region 图片缩放功能

        private void ImageScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_scoreCanvas?.TryHandleWheel(e) == true) return;
            if (ImageDisplay.Source == null) return;

            // Ctrl+滚轮 = 缩放
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                ChangeZoomFromMouseWheel(e);
            }
        }

        private bool _syncingImageZoomControls;
        private bool _updatingImageZoomLayout;
        private double? _pendingImageZoom;
        private string _pendingImageZoomPath;
        private bool _pendingImageZoomOriginal;
        private bool _imageZoomSliderDragging;
        private bool _imageZoomPreviewActive;
        private bool _imageZoomFrameSubscribed;
        private double _imageZoomPreviewBaseZoom;
        private double _imageZoomPreviewVisualZoom;
        private System.Windows.Media.ImageSource _imageZoomPreviewSource;
        private System.Windows.Media.Transform _imageZoomPreviousTransform;
        private System.Windows.Media.ScaleTransform _imageZoomPreviewTransform;
        private Point _imageZoomPreviousOrigin;
        private System.Windows.Media.BitmapScalingMode _imageZoomPreviousScalingMode;
        private TimeSpan _lastImageZoomRenderingTime;
        private System.Windows.Threading.DispatcherTimer _imageZoomSaveTimer;

        private void ImageZoomSlider_PreviewMouseWheel(object sender, MouseWheelEventArgs e) =>
            ChangeZoomFromMouseWheel(e);

        private void ChangeZoomFromMouseWheel(MouseWheelEventArgs e)
        {
            if (!CanChangeImageZoom() || ImageZoomSlider == null) return;
            e.Handled = true;
            ImageZoomSlider.Value = Math.Clamp(ImageZoomSlider.Value + e.Delta / 120.0 * 2, 0, 100);
        }

        private void ImageZoomSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_syncingImageZoomControls || !CanChangeImageZoom()) return;
            if (_imageZoomPreviewActive && !IsImageZoomPreviewCurrent()) CancelPendingImageZoom();
            if (!_imageZoomPreviewActive) BeginImageZoomPreview();
            _pendingImageZoom = Services.Images.OriginalImageLayoutPolicy.SliderPercentToZoom(e.NewValue);
            _pendingImageZoomPath = _imagePath;
            _pendingImageZoomOriginal = _originalMode;
            if (!_imageZoomFrameSubscribed)
            {
                _lastImageZoomRenderingTime = TimeSpan.Zero;
                System.Windows.Media.CompositionTarget.Rendering += ImageZoomPreview_Rendering;
                _imageZoomFrameSubscribed = true;
            }
            _imageZoomSaveTimer ??= new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromMilliseconds(180), System.Windows.Threading.DispatcherPriority.Background,
                (_, _) => { if (!_imageZoomSliderDragging) { FlushPendingImageZoom(); SaveImageZoomPreference(); } }, Dispatcher);
            _imageZoomSaveTimer.Stop();
            _imageZoomSaveTimer.Start();
        }

        private void BeginImageZoomPreview()
        {
            _imageZoomPreviewBaseZoom = Services.Images.OriginalImageLayoutPolicy.NormalizeZoom(_currentZoom);
            _imageZoomPreviewVisualZoom = _imageZoomPreviewBaseZoom;
            _imageZoomPreviewSource = ImageDisplay.Source;
            _imageZoomPreviousTransform = ImageDisplay.RenderTransform;
            _imageZoomPreviousOrigin = ImageDisplay.RenderTransformOrigin;
            _imageZoomPreviousScalingMode = System.Windows.Media.RenderOptions.GetBitmapScalingMode(ImageDisplay);
            _imageZoomPreviewTransform = new System.Windows.Media.ScaleTransform(1, 1);
            ImageDisplay.RenderTransform = _imageZoomPreviewTransform;
            ImageDisplay.RenderTransformOrigin = _originalMode
                ? new Point(0.5, ShouldUseOriginalTopAlignedZoomLayout() ? 0 : 0.5) : new Point(0, 0);
            System.Windows.Media.RenderOptions.SetBitmapScalingMode(ImageDisplay, System.Windows.Media.BitmapScalingMode.LowQuality);
            _imageZoomPreviewActive = true;
        }

        private bool IsImageZoomPreviewCurrent() => CanChangeImageZoom() &&
            _pendingImageZoomPath == _imagePath && _pendingImageZoomOriginal == _originalMode &&
            ReferenceEquals(_imageZoomPreviewSource, ImageDisplay.Source);

        private void ImageZoomPreview_Rendering(object sender, EventArgs e)
        {
            if (e is not System.Windows.Media.RenderingEventArgs frame) return;
            double seconds = _lastImageZoomRenderingTime == TimeSpan.Zero
                ? 1.0 / 60 : (frame.RenderingTime - _lastImageZoomRenderingTime).TotalSeconds;
            if (seconds <= 0) return;
            _lastImageZoomRenderingTime = frame.RenderingTime;
            PreviewPendingImageZoom(seconds);
        }

        private void PreviewPendingImageZoom(double seconds)
        {
            if (!_pendingImageZoom.HasValue || !IsImageZoomPreviewCurrent()) { CancelPendingImageZoom(); return; }
            double target = _pendingImageZoom.Value;
            // 跟随渲染帧而非输入次数；在对数空间快速平滑追随最新目标，不积压旧滚轮任务。
            double alpha = SystemParameters.ClientAreaAnimation ? 1 - Math.Exp(-Math.Clamp(seconds, 0, 0.1) / 0.028) : 1;
            double logDelta = Math.Log(target / _imageZoomPreviewVisualZoom);
            _imageZoomPreviewVisualZoom *= Math.Exp(logDelta * alpha);
            bool settled = Math.Abs(Math.Log(target / _imageZoomPreviewVisualZoom)) < 0.0005;
            if (settled) _imageZoomPreviewVisualZoom = target;
            double scale = _imageZoomPreviewVisualZoom / _imageZoomPreviewBaseZoom;
            _imageZoomPreviewTransform.ScaleX = _imageZoomPreviewTransform.ScaleY = scale;
            if (_projectionManager?.IsProjecting == true && _imageProcessor?.CurrentImage != null)
                _projectionManager.PreviewImageZoom(_imageProcessor.CurrentImage,
                    OriginalImageView.Snapshot(_originalMode, _imageZoomPreviewVisualZoom) with { ZoomRatio = _imageZoomPreviewVisualZoom });
            if (settled) StopImageZoomFrames();
        }

        private void StopImageZoomFrames()
        {
            if (!_imageZoomFrameSubscribed) return;
            System.Windows.Media.CompositionTarget.Rendering -= ImageZoomPreview_Rendering;
            _imageZoomFrameSubscribed = false;
        }

        private void EndImageZoomPreview()
        {
            StopImageZoomFrames();
            if (!_imageZoomPreviewActive) return;
            if (ReferenceEquals(ImageDisplay?.RenderTransform, _imageZoomPreviewTransform))
            {
                ImageDisplay.RenderTransform = _imageZoomPreviousTransform;
                ImageDisplay.RenderTransformOrigin = _imageZoomPreviousOrigin;
                System.Windows.Media.RenderOptions.SetBitmapScalingMode(ImageDisplay, _imageZoomPreviousScalingMode);
            }
            _projectionManager?.ClearImageZoomPreview();
            _imageZoomPreviewActive = false;
            _imageZoomPreviewSource = null;
        }

        private void FlushPendingImageZoom()
        {
            _imageZoomSaveTimer?.Stop();
            var zoom = _pendingImageZoom;
            bool valid = zoom.HasValue && IsImageZoomPreviewCurrent();
            _pendingImageZoom = null;
            EndImageZoomPreview();
            if (!valid) { SyncImageZoomControls(); return; }
            if (_originalMode) SetZoom(zoom.Value, persist: false);
            else
            {
                _currentZoom = zoom.Value;
                ImageScaleTransform.ScaleX = ImageScaleTransform.ScaleY = 1;
                _imageProcessor?.SetZoomRatio(_currentZoom, forceRender: true, reuseCurrentPhoto: true);
                SyncImageViewProjection();
                SyncImageZoomControls();
            }
            _keyframeManager?.UpdatePreviewLines();
        }

        private void SaveImageZoomPreference()
        {
            _imageZoomSaveTimer?.Stop();
            _originalImageView?.Save();
        }

        private void CancelPendingImageZoom()
        {
            _pendingImageZoom = null;
            _imageZoomSliderDragging = false;
            EndImageZoomPreview();
            SaveImageZoomPreference();
        }

        private void ImageZoomSlider_DragStarted(object sender, System.Windows.Controls.Primitives.DragStartedEventArgs e) =>
            _imageZoomSliderDragging = true;

        private void ImageZoomSlider_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            _imageZoomSliderDragging = false;
            FlushPendingImageZoom();
            SaveImageZoomPreference();
        }

        private void ImageZoomControlsPanel_Unloaded(object sender, RoutedEventArgs e)
        {
            FlushPendingImageZoom();
            CancelPendingImageZoom();
        }
        private void BtnImageZoomReset_Click(object sender, RoutedEventArgs e) => ResetZoom();

        private void BtnImageReturnTop_Click(object sender, RoutedEventArgs e) => ResetView();

        private void SyncImageZoomControls()
        {
            if (ImageZoomSlider == null) return;
            _syncingImageZoomControls = true;
            try
            {
                double zoom = _originalMode ? OriginalImageView.ZoomRatio : _currentZoom;
                if (_pendingImageZoom.HasValue && _pendingImageZoomPath == _imagePath && _pendingImageZoomOriginal == _originalMode)
                    zoom = _pendingImageZoom.Value;
                ImageZoomSlider.Value = Services.Images.OriginalImageLayoutPolicy.ZoomToSliderPercent(zoom);
            }
            finally { _syncingImageZoomControls = false; }
        }

        private void UpdateImageZoomControlsVisibility()
        {
            if (ImageZoomControlsPanel == null) return;
            bool available = CanChangeImageZoom();
            // 可用状态与显隐分开：父图片区悬停或浮条捕获鼠标时才显示，焦点不锁定显示。
            ImageZoomControlsPanel.Tag = available;
            if (!available) CancelPendingImageZoom();
            SyncImageZoomControls();
        }

        private bool CanChangeImageZoom()
        {
            if (ImageDisplay == null || ImageScrollViewer == null)
                return false;

            return ImageDisplay.Source != null &&
                   ImageScrollViewer.Visibility == Visibility.Visible &&
                   VideoContainer?.Visibility != Visibility.Visible;
        }

        private void ImageZoomSurface_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            UpdateImageZoomControlsVisibility();
        }

        private void ResetZoom()
        {
            if (!CanChangeImageZoom()) return;
            CancelPendingImageZoom();
            
            _currentZoom = 1.0;
            
            if (!_originalMode)
            {
                // 正常模式：使用ImageProcessor的渲染缩放
                _imageProcessor?.ResetZoom();
                
                // 更新投影屏幕
                if (_projectionManager?.IsProjecting == true)
                {
                    SyncImageViewProjection();
                }
            }
            else
            {
                // 原图模式：重置UI层ScaleTransform
                SetZoom(1.0);
            }
            
            // 滚动到顶部
            ImageScrollViewer.ScrollToHorizontalOffset(0);
            ImageScrollViewer.ScrollToVerticalOffset(0);
            SyncImageZoomControls();
        }

        private void ImageScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_updatingImageZoomLayout) return;
            _updatingImageZoomLayout = true;
            try
            {
                if (_imageZoomPreviewActive) { FlushPendingImageZoom(); SaveImageZoomPreference(); }
                // 窗口变化只重算画布尺寸，保留用户选定的缩放，不自动改写比例。
                if (ImageDisplay.Source != null) _imageProcessor?.UpdateImage(forceRender: true);
                ApplyOriginalZoomTopCenterLayout();
                SyncImageZoomControls();
                SyncImageViewProjection();
                _keyframeManager?.UpdatePreviewLines();
            }
            finally { _updatingImageZoomLayout = false; }
        }

        private void SetZoom(double zoom, bool persist = true)
        {
            if (persist) CancelPendingImageZoom();
            _currentZoom = Services.Images.OriginalImageLayoutPolicy.NormalizeZoom(zoom);
            if (_originalMode)
            {
                OriginalImageView.SetZoom(_currentZoom, persist);
                _currentZoom = OriginalImageView.ZoomRatio;
                _imageProcessor?.SetPreparedOriginalView(OriginalImageView.Snapshot(true, _currentZoom));
            }
            ImageScaleTransform.ScaleX = ImageScaleTransform.ScaleY = _currentZoom;
            if (_originalMode)
            {
                ApplyOriginalZoomTopCenterLayout();
                SyncImageViewProjection();
            }
            SyncImageZoomControls();
        }

        private void ResetNormalImageZoomState()
        {
            CancelPendingImageZoom();
            _currentZoom = 1.0;

            if (_imageProcessor != null)
            {
                _imageProcessor.ZoomRatio = 1.0;
            }

            ImageScaleTransform.ScaleX = 1.0;
            ImageScaleTransform.ScaleY = 1.0;
            SyncImageZoomControls();

            if (_isDragging)
            {
                _isDragging = false;
                ImageDisplay.Cursor = System.Windows.Input.Cursors.Hand;
                ImageDisplay.ReleaseMouseCapture();
            }
        }

        private bool ShouldUseOriginalTopAlignedZoomLayout()
        {
            return Services.Images.OriginalImageLayoutPolicy.ShouldAlignTop(_originalMode,
                UsesStructuredScoreOriginalMode(_imageProcessor?.CurrentStructuredScore), _originalDisplayMode);
        }

        /// <summary>
        /// 原图模式缩放时采用“居中置顶”布局，避免底部内容被挤到屏幕下方。
        /// </summary>
        private void ApplyOriginalZoomTopCenterLayout()
        {
            if (ImageDisplay.Source == null)
                return;

            if (ShouldUseOriginalTopAlignedZoomLayout())
            {
                ImageDisplay.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
                ImageDisplay.VerticalAlignment = System.Windows.VerticalAlignment.Top;

                if (UsesStructuredScoreOriginalMode(_imageProcessor?.CurrentStructuredScore) &&
                    ImageDisplay.Parent is System.Windows.Controls.Grid pageContainer)
                {
                    double pageHeight = ImageDisplay.Height * _currentZoom;
                    pageContainer.Height = Math.Max(ImageScrollViewer.ActualHeight, pageHeight);
                    ImageScrollViewer.VerticalScrollBarVisibility = pageHeight > ImageScrollViewer.ActualHeight + 1
                        ? System.Windows.Controls.ScrollBarVisibility.Auto : System.Windows.Controls.ScrollBarVisibility.Hidden;
                }

                if (_isDragging)
                {
                    _isDragging = false;
                    ImageDisplay.Cursor = System.Windows.Input.Cursors.Hand;
                    ImageDisplay.ReleaseMouseCapture();
                }

                ImageScrollViewer.UpdateLayout();

                // 横向始终保持居中，纵向始终置顶。
                double centeredHorizontalOffset = Math.Max(0, (ImageScrollViewer.ExtentWidth - ImageScrollViewer.ViewportWidth) / 2.0);
                ImageScrollViewer.ScrollToHorizontalOffset(centeredHorizontalOffset);
                ImageScrollViewer.ScrollToVerticalOffset(0);
            }
            else
            {
                ImageDisplay.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
                ImageDisplay.VerticalAlignment =
                    _originalMode && _originalDisplayMode == OriginalDisplayMode.FitTop
                        ? System.Windows.VerticalAlignment.Top
                        : System.Windows.VerticalAlignment.Center;
            }
        }

        #endregion

        #region 图片拖动功能

        private void ImageDisplay_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2 && e.ChangedButton == MouseButton.Left)
            {
                ResetZoom();
            }
        }

        private void ImageDisplay_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            // 鼠标中键点击切换原图显示模式(仅在原图模式下有效)
            if (e.ChangedButton == MouseButton.Middle && _originalMode)
            {
                ToggleOriginalDisplayMode();
                e.Handled = true;
            }
        }

        /// <summary>
        /// 切换原图显示模式（中键轮换：适中 -> 拉伸 -> 置顶）
        /// </summary>
        private void ToggleOriginalDisplayMode()
        {
            OriginalDisplayMode nextMode = _originalDisplayMode switch
            {
                OriginalDisplayMode.Fit => OriginalDisplayMode.Stretch,
                OriginalDisplayMode.Stretch => OriginalDisplayMode.FitTop,
                _ => OriginalDisplayMode.Fit
            };

            SetOriginalDisplayMode(nextMode, persist: true);
        }

        private void SetOriginalDisplayMode(OriginalDisplayMode mode, bool persist)
        {
            FlushPendingImageZoom();
            OriginalImageView.SetDisplayMode(mode, persist);
            RefreshOriginalImageView();

            if (_originalDisplayMode == OriginalDisplayMode.FitTop)
            {
                ShowStatus("原图模式: 置顶显示");
            }
            else if (_originalDisplayMode == OriginalDisplayMode.Stretch)
            {
                ShowStatus("原图模式: 拉伸显示");
            }
            else
            {
                ShowStatus("原图模式: 适中显示");
            }
        }

        private void ImageDisplay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ShouldUseOriginalTopAlignedZoomLayout())
            {
                // 原图缩放分支固定“居中置顶”，不允许手动拖拽改变位置。
                return;
            }

            if (_currentZoom > 1.0)
            {
                _isDragging = true;
                _dragStartPoint = e.GetPosition(ImageScrollViewer);
                ImageDisplay.Cursor = System.Windows.Input.Cursors.SizeAll;
                ImageDisplay.CaptureMouse();
            }
        }

        private void ImageDisplay_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isDragging)
            {
                _isDragging = false;
                ImageDisplay.Cursor = System.Windows.Input.Cursors.Hand;
                ImageDisplay.ReleaseMouseCapture();
            }
        }

        private void ImageDisplay_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (ShouldUseOriginalTopAlignedZoomLayout())
            {
                return;
            }

            if (_isDragging && e.LeftButton == MouseButtonState.Pressed)
            {
                var currentPoint = e.GetPosition(ImageScrollViewer);
                var offset = currentPoint - _dragStartPoint;

                ImageScrollViewer.ScrollToHorizontalOffset(ImageScrollViewer.HorizontalOffset - offset.X);
                ImageScrollViewer.ScrollToVerticalOffset(ImageScrollViewer.VerticalOffset - offset.Y);

                _dragStartPoint = currentPoint;
            }
        }

        #endregion
    }
}




