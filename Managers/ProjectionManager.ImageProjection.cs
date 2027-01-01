using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageColorChanger.Core;
using Point = System.Windows.Point;

namespace ImageColorChanger.Managers
{
    /// <summary>
    /// ProjectionManager 图片投影更新链路逻辑（部分类）。
    /// </summary>
    public partial class ProjectionManager
    {
        private MatrixTransform _imageZoomPreviewTransform;
        private Transform _imageZoomPreviewPreviousTransform;
        private Point _imageZoomPreviewPreviousOrigin;
        private Point _imageZoomPreviewPosition;
        private System.Windows.Controls.Image _imageZoomPreviewControl;
        private BitmapScalingMode _imageZoomPreviewPreviousScalingMode;

        /// <summary>缩放交互只变换已显示的位图，不生成新帧、缓存或滚动布局。</summary>
        internal void PreviewImageZoom(SkiaSharp.SKBitmap image, Services.Images.OriginalImageViewSnapshot view)
        {
            if (_projectionWindow == null || !ReferenceEquals(image, _currentImage) ||
                view.IsOriginal != _isOriginalMode || view.Mode != _originalDisplayMode) return;
            RunOnMainDispatcher(() =>
            {
                var control = _projectionImageControl;
                if (control?.Source == null || _projectionContainer == null ||
                    !double.IsFinite(control.Width) || !double.IsFinite(control.Height) || control.Width <= 0 || control.Height <= 0) return;
                if (_imageZoomPreviewControl != control)
                {
                    ClearImageZoomPreview();
                    _imageZoomPreviewControl = control;
                    _imageZoomPreviewPreviousTransform = control.RenderTransform;
                    _imageZoomPreviewPreviousOrigin = control.RenderTransformOrigin;
                    _imageZoomPreviewPreviousScalingMode = RenderOptions.GetBitmapScalingMode(control);
                    _imageZoomPreviewPosition = control.TranslatePoint(new Point(0, 0), _projectionContainer);
                    _imageZoomPreviewTransform = new MatrixTransform();
                    control.RenderTransformOrigin = new Point(0, 0);
                    control.RenderTransform = _imageZoomPreviewTransform;
                    RenderOptions.SetBitmapScalingMode(control, BitmapScalingMode.LowQuality);
                }
                var screen = GetCurrentProjectionScreenOrNull();
                var (width, height) = GetProjectionContainerSize(screen?.PhysicalWidth ?? DefaultProjectionWidth,
                    screen?.PhysicalHeight ?? DefaultProjectionHeight);
                var target = ProjectionSizingPolicy.Calculate(image.Width, image.Height, width, height, view.IsOriginal,
                    view.Mode, view.TopPercent, view.ZoomRatio);
                bool top = Services.Images.OriginalImageLayoutPolicy.ShouldAlignTop(view.IsOriginal, view.IsScorePage, view.Mode);
                double x = Math.Max(0, (width - target.width) / 2);
                double y = view.IsOriginal && !top ? Math.Max(0, (height - target.height) / 2) : 0;
                _imageZoomPreviewTransform.Matrix = new Matrix(target.width / control.Width, 0, 0,
                    target.height / control.Height, x - _imageZoomPreviewPosition.X, y - _imageZoomPreviewPosition.Y);
            });
        }

        internal void ClearImageZoomPreview()
        {
            var control = _imageZoomPreviewControl;
            if (control == null) return;
            if (ReferenceEquals(control.RenderTransform, _imageZoomPreviewTransform))
            {
                control.RenderTransform = _imageZoomPreviewPreviousTransform;
                control.RenderTransformOrigin = _imageZoomPreviewPreviousOrigin;
                RenderOptions.SetBitmapScalingMode(control, _imageZoomPreviewPreviousScalingMode);
            }
            _imageZoomPreviewControl = null;
            _imageZoomPreviewTransform = null;
        }

        /// <summary>
        /// 更新投影内容
        /// </summary>
        private void UpdateProjection()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (!CanUpdateProjectionImage())
            {
                return;
            }

            try
            {
                RunOnMainDispatcher(UpdateProjectionOnUiThread);
                sw.Stop();
            }
            catch (InvalidOperationException)
            {
                sw.Stop();
            }
            catch (System.Threading.Tasks.TaskCanceledException)
            {
                sw.Stop();
            }
            catch (Exception ex)
            {
                sw.Stop();
                _ = ex;
            }
        }

        private bool CanUpdateProjectionImage()
        {
            if (_projectionWindow == null)
            {
                return false;
            }

            // 没有图片时通常处于视频投影路径，这里无需刷新图片层。
            return _currentImage != null;
        }

        private void UpdateProjectionOnUiThread()
        {
            var renderContext = GetProjectionRenderContext();
            string cacheKey = GenerateProjectionCacheKey(renderContext.ImageWidth, renderContext.ImageHeight);
            _projectionImage = GetOrCreateProjectionBitmap(cacheKey, renderContext.ImageWidth, renderContext.ImageHeight);
            if (_projectionImage == null)
            {
                return;
            }

            ApplyProjectionBitmapToImageControl(_projectionImage, renderContext.ImageWidth, renderContext.ImageHeight);
            ApplyDefaultProjectionImageLayout(
                renderContext.ImageWidth,
                renderContext.ImageHeight,
                renderContext.ScreenWidth,
                renderContext.ScreenHeight);
        }

        private ProjectionRenderContext GetProjectionRenderContext()
        {
            var screen = GetCurrentProjectionScreenOrNull();
            int screenWidth = screen?.PhysicalWidth ?? DefaultProjectionWidth;
            int screenHeight = screen?.PhysicalHeight ?? DefaultProjectionHeight;
            var (newWidth, newHeight) = CalculateImageSize(screenWidth, screenHeight);
            return new ProjectionRenderContext(screenWidth, screenHeight, newWidth, newHeight);
        }

        private void ApplyProjectionBitmapToImageControl(BitmapSource bitmap, int width, int height)
        {
            ClearImageZoomPreview();
            if (_projectionImageControl == null || bitmap == null)
            {
                return;
            }

            _projectionImageControl.Source = bitmap;
            _projectionImageControl.Width = width;
            _projectionImageControl.Height = height;
        }

        private void ApplyDefaultProjectionImageLayout(int newWidth, int newHeight, int screenWidth, int screenHeight)
        {
            var (containerWidth, containerHeight) = GetProjectionContainerSize(screenWidth, screenHeight);
            ApplyProjectionImageAlignment(newWidth, newHeight, containerWidth, containerHeight);
            UpdateProjectionContainerHeight(newHeight, containerHeight);
        }

        private void ApplySharedProjectionImageLayout(int newHeight, int screenWidth, int screenHeight)
        {
            if (_projectionScrollViewer == null || _projectionContainer == null || _projectionImageControl == null)
            {
                return;
            }

            var (_, containerHeight) = GetProjectionContainerSize(screenWidth, screenHeight);
            bool shouldTopAlign = Services.Images.OriginalImageLayoutPolicy.ShouldAlignTop(
                _isOriginalMode, _originalIsScorePage, _originalDisplayMode);
            double y = _isOriginalMode && !shouldTopAlign ? Math.Max(0, (containerHeight - newHeight) / 2.0) : 0;
            _projectionImageControl.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
            _projectionImageControl.VerticalAlignment = VerticalAlignment.Top;
            _projectionImageControl.Margin = new Thickness(0, y, 0, 0);
            _projectionScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            _projectionContainer.Height = ProjectionLayoutPolicy.CalculateScrollContainerHeight(
                newHeight, containerHeight, _isOriginalMode, _originalIsScorePage);
        }

        private void ConfigureSharedProjectionImageStretch()
        {
            if (_projectionImageControl == null)
            {
                return;
            }

            _projectionImageControl.Stretch =
                _isOriginalMode && _originalDisplayMode == OriginalDisplayMode.Stretch
                    ? Stretch.Fill
                    : Stretch.Uniform;
        }

        private (double width, double height) GetProjectionContainerSize(int screenWidth, int screenHeight)
        {
            double containerWidth = _projectionScrollViewer?.ActualWidth ?? screenWidth;
            double containerHeight = _projectionScrollViewer?.ActualHeight ?? screenHeight;
            if (containerWidth <= 0)
            {
                containerWidth = screenWidth;
            }

            if (containerHeight <= 0)
            {
                containerHeight = screenHeight;
            }

            return (containerWidth, containerHeight);
        }

        private void ApplyProjectionImageAlignment(int newWidth, int newHeight, double containerWidth, double containerHeight)
        {
            _projectionImageControl.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            _projectionImageControl.VerticalAlignment = VerticalAlignment.Top;
            _projectionImageControl.Margin = ProjectionLayoutPolicy.CalculateImageMargin(
                newWidth,
                newHeight,
                containerWidth,
                containerHeight,
                _isOriginalMode,
                _originalDisplayMode, _originalIsScorePage);
        }

        private void UpdateProjectionContainerHeight(int newHeight, double containerHeight)
        {
            if (_projectionContainer == null)
            {
                return;
            }

            double scrollHeight = ProjectionLayoutPolicy.CalculateScrollContainerHeight(
                newHeight, containerHeight, _isOriginalMode, _originalIsScorePage);
            _projectionScrollViewer.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            _projectionContainer.Height = scrollHeight;
        }
    }
}
