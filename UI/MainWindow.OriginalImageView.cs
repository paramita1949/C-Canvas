using ImageColorChanger.Core;
using ImageColorChanger.Services.Images;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private OriginalImageViewController _originalImageView;
        private OriginalImageViewController OriginalImageView =>
            _originalImageView ??= new OriginalImageViewController(_configManager);
        // 兼容现有调用者的只读视图；可写状态只属于控制器，不再有四组窗口字段。
        private bool _structuredScoreForcedOriginal => OriginalImageView.UsesScorePreferences;
        private OriginalDisplayMode _originalDisplayMode => OriginalImageView.DisplayMode;
        private int EffectiveOriginalTopScalePercent => OriginalImageView.TopPercent;
        private double _originalModeZoomRatio => OriginalImageView.ZoomRatio;

        private void InitializeOriginalImageView()
        {
            OriginalImageView.Attach(_configManager);
            _imageProcessor.SetPreparedOriginalDisplayMode(_originalDisplayMode);
            _imageProcessor.SetPreparedOriginalTopScalePercent(EffectiveOriginalTopScalePercent);
        }

        private void ApplyOriginalImageViewContent(OriginalImageContent content, string path, bool markedOriginal)
        {
            CancelPendingImageZoom();
            var view = OriginalImageView.SelectContent(content, path, markedOriginal, _originalMode, _currentZoom);
            _currentZoom = view.ZoomRatio;
            if (ImageScaleTransform != null) ImageScaleTransform.ScaleX = ImageScaleTransform.ScaleY = _currentZoom;
            _imageProcessor.SetPreparedOriginalView(view);
            ApplyOriginalModeUiState(view.IsOriginal);
            SyncImageZoomControls();
        }

        private void RefreshOriginalImageView()
        {
            _imageProcessor.SetPreparedOriginalView(OriginalImageView.Snapshot(_originalMode, _currentZoom));
            _imageProcessor.UpdateImage(forceRender: true);
            ApplyOriginalZoomTopCenterLayout();
            UpdateProjection();
            SyncImageZoomControls();
        }

        private void SyncImageViewProjection()
        {
            if (_isSwitchingImageLyrics || _projectionManager?.IsProjecting != true || _imageProcessor?.CurrentImage == null) return;
            var view = OriginalImageView.Snapshot(_originalMode, _currentZoom);
            _projectionManager.UpdateProjectionImage(_imageProcessor.CurrentImage, _isColorEffectEnabled, view);
        }
    }
}
