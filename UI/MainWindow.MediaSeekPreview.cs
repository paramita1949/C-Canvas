using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using ImageColorChanger.Services;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private bool _isSeekingMediaProgress;
        private string _seekMediaPath;
        private long _seekPreviewVersion;
        private CancellationTokenSource _seekPreviewRequest;
        private VideoSeekPreviewService _videoSeekPreviewService;
        private long _seekPreviewBucket = -1;
        private string _seekPreviewPath;
        private long _seekPreviewRequestId;
        private int _seekPreviewDuplicateEvents;
        private bool _seekPreviewQueued;
        private double _seekPreviewQueuedValue, _seekPreviewQueuedX;
        private double _seekPreviewPointerX;

        private CustomPopupPlacement[] PlaceMediaSeekPreview(Size popupSize, Size targetSize, Point offset)
        {
            var slider = MediaProgressSlider;
            var origin = slider.PointToScreen(new Point());
            var area = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(this).Handle).WorkingArea;
            var fromDevice = PresentationSource.FromVisual(slider)?.CompositionTarget?.TransformFromDevice
                ?? System.Windows.Media.Matrix.Identity;
            var topLeft = fromDevice.Transform(new Point(area.Left - origin.X, area.Top - origin.Y));
            var bottomRight = fromDevice.Transform(new Point(area.Right - origin.X, area.Bottom - origin.Y));
            double x = Math.Clamp(_seekPreviewPointerX - popupSize.Width / 2,
                topLeft.X, Math.Max(topLeft.X, bottomRight.X - popupSize.Width));
            double y = -popupSize.Height - 10;
            if (y < topLeft.Y) y = targetSize.Height + 10;
            y = Math.Clamp(y, topLeft.Y, Math.Max(topLeft.Y, bottomRight.Y - popupSize.Height));
            // 只给一个已限制在主窗口显示器内的位置，避免 Top 的自动右对齐再叠加偏移。
            return new[] { new CustomPopupPlacement(new Point(x - _seekPreviewPointerX, y), PopupPrimaryAxis.None) };
        }

        private void UpdateMediaSeekPreviewPlacement(double pointerX)
        {
            _seekPreviewPointerX = pointerX;
            var popup = MediaPlayerSectionView.VideoSeekPreviewPopupControl;
            popup.CustomPopupPlacementCallback ??= PlaceMediaSeekPreview;
            // PlacementRectangle 的变化会重新定位已经打开的 Popup；不依赖重复设置同值 offset。
            popup.PlacementRectangle = new Rect(pointerX, 0, 1, Math.Max(1, MediaProgressSlider.ActualHeight));
        }

        private double GetMediaProgressAtPointer(MouseEventArgs e)
        {
            var slider = MediaProgressSlider;
            if (slider.Template?.FindName("PART_Track", slider) is Track track)
            {
                double value = track.ValueFromPoint(e.GetPosition(track));
                if (double.IsFinite(value)) return Math.Clamp(value, slider.Minimum, slider.Maximum);
            }
            double fraction = Math.Clamp(e.GetPosition(slider).X / Math.Max(1, slider.ActualWidth), 0, 1);
            if (slider.IsDirectionReversed) fraction = 1 - fraction;
            return slider.Minimum + fraction * (slider.Maximum - slider.Minimum);
        }

        private void MediaProgressSlider_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_videoPlayerManager == null && !EnsureVideoPlayerInitialized("VideoSeekPreview")) return;
            if (_videoPlayerManager.GetLength() <= 0) return;
            _seekMediaPath = _videoPlayerManager.CurrentMediaPath;
            _isSeekingMediaProgress = true;
            MediaProgressSlider.Focus();
            if (!MediaProgressSlider.CaptureMouse()) { CancelMediaProgressSeek(); return; }
            e.Handled = true;
            MediaProgressSlider.Value = GetMediaProgressAtPointer(e);
            UpdateMediaSeekTime();
            _ = ShowMediaSeekPreviewAsync(MediaProgressSlider.Value, e.GetPosition(MediaProgressSlider).X);
        }

        private void MediaProgressSlider_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (_isSeekingMediaProgress)
            {
                if (e.LeftButton != MouseButtonState.Pressed) { CancelMediaProgressSeek(); return; }
                e.Handled = true;
                MediaProgressSlider.Value = GetMediaProgressAtPointer(e);
                UpdateMediaSeekTime();
            }
            else if (e.LeftButton == MouseButtonState.Pressed) return;
            double value = _isSeekingMediaProgress ? MediaProgressSlider.Value : GetMediaProgressAtPointer(e);
            _ = ShowMediaSeekPreviewAsync(value, e.GetPosition(MediaProgressSlider).X);
        }

        private void MediaProgressSlider_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!_isSeekingMediaProgress) return;
            e.Handled = true;
            float position = (float)(MediaProgressSlider.Value / 100d);
            string media = _seekMediaPath;
            CancelMediaProgressSeek(false);
            if (_videoPlayerManager != null && string.Equals(media, _videoPlayerManager.CurrentMediaPath, StringComparison.OrdinalIgnoreCase))
                _videoPlayerManager.SetPosition(position); // 松手才改变正式播放位置，不暂停、不重新绑定投影。
        }

        private void MediaProgressSlider_MouseLeave(object sender, MouseEventArgs e)
        { if (!_isSeekingMediaProgress) CloseMediaSeekPreview(); }

        private void MediaProgressSlider_LostMouseCapture(object sender, MouseEventArgs e)
        { if (_isSeekingMediaProgress) CancelMediaProgressSeek(); }

        private void MediaProgressSlider_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            bool seeking = _isSeekingMediaProgress;
            CancelMediaProgressSeek();
            if (seeking) e.Handled = true;
        }

        private void UpdateMediaSeekTime()
        {
            long duration = _videoPlayerManager?.GetLength() ?? 0;
            if (MediaCurrentTime != null) MediaCurrentTime.Text = VideoSeekPreviewService.FormatTime((long)(duration * MediaProgressSlider.Value / 100d));
        }

        private async Task ShowMediaSeekPreviewAsync(double value, double pointerX)
        {
            var view = MediaPlayerSectionView;
            string path = _videoPlayerManager?.CurrentMediaPath;
            long duration = _videoPlayerManager?.GetLength() ?? 0;
            if (view == null || !_currentMediaHasVideoTrack || duration <= 0 || string.IsNullOrWhiteSpace(path))
            { CloseMediaSeekPreview(); return; }
            long milliseconds = (long)(duration * Math.Clamp(value / 100d, 0, 1));
            long bucket = Math.Clamp(milliseconds, 0, Math.Max(0, duration - 120)) / 500;
            UpdateMediaSeekPreviewPlacement(pointerX);
            if (_seekPreviewBucket == bucket && string.Equals(_seekPreviewPath, path, StringComparison.OrdinalIgnoreCase))
            {
                _seekPreviewQueued = false;
                if (++_seekPreviewDuplicateEvents == 1) VideoSeekDiagnostics.Log(_seekPreviewRequestId, "ui.same_bucket", $"bucket={bucket}; existing request retained");
                return; // 同一时间桶不反复取消防抖/解码，避免始终停留在加载中。
            }
            if (_seekPreviewRequest != null && string.Equals(_seekPreviewPath, path, StringComparison.OrdinalIgnoreCase))
            {
                _seekPreviewQueued = true; _seekPreviewQueuedValue = value; _seekPreviewQueuedX = pointerX;
                VideoSeekDiagnostics.Log(_seekPreviewRequestId, "ui.latest_queued", $"target={milliseconds}; current decode retained");
                return; // 正在取帧时只更新一个最新目标，不因连续拖动而饿死正在进行的解码。
            }
            if (_seekPreviewRequest != null) VideoSeekDiagnostics.Log(_seekPreviewRequestId, "ui.cancel", "superseded by another target");
            _seekPreviewRequest?.Cancel();
            _seekPreviewQueued = false;
            if (!string.Equals(_seekPreviewPath, path, StringComparison.OrdinalIgnoreCase)) view.VideoSeekPreviewImageControl.Source = null;
            var request = new CancellationTokenSource();
            _seekPreviewRequest = request;
            long version = ++_seekPreviewVersion;
            long requestId = VideoSeekDiagnostics.NextId();
            _seekPreviewRequestId = requestId; _seekPreviewBucket = bucket; _seekPreviewPath = path; _seekPreviewDuplicateEvents = 0;
            VideoSeekDiagnostics.Log(requestId, "ui.request", $"version={version} target={milliseconds} bucket={bucket} dragging={_isSeekingMediaProgress} file={VideoSeekDiagnostics.FileTag(path)}");
            try
            {
                bool hadImage = view.VideoSeekPreviewImageControl.Source != null;
                if (!hadImage) view.VideoSeekPreviewTimeLabel.Text = VideoSeekPreviewService.FormatTime(milliseconds);
                UpdateMediaSeekPreviewPlacement(pointerX);
                view.VideoSeekPreviewStatusLabel.Text = "预览加载中…";
                view.VideoSeekPreviewStatusLabel.Visibility = hadImage ? Visibility.Collapsed : Visibility.Visible;
                view.VideoSeekPreviewPopupControl.IsOpen = true;
                await Task.Delay(16, request.Token); // 同桶去重和单个最新目标已限制请求，不再固定等待 50ms。
                VideoSeekDiagnostics.Log(requestId, "ui.debounce.ready");
                _videoSeekPreviewService ??= new VideoSeekPreviewService();
                var size = _videoPlayerManager.GetVideoSize();
                var image = await _videoSeekPreviewService.GetFrameAsync(path, milliseconds, duration, request.Token, size.Width, size.Height, requestId)
                    .WaitAsync(TimeSpan.FromSeconds(6), request.Token);
                if (request.IsCancellationRequested || version != _seekPreviewVersion ||
                    !string.Equals(path, _videoPlayerManager?.CurrentMediaPath, StringComparison.OrdinalIgnoreCase))
                { VideoSeekDiagnostics.Log(requestId, "ui.discard", "canceled, superseded, or media changed"); return; }
                view.VideoSeekPreviewImageControl.Source = image;
                view.VideoSeekPreviewTimeLabel.Text = VideoSeekPreviewService.FormatTime(milliseconds);
                view.VideoSeekPreviewStatusLabel.Text = "暂时无法预览";
                view.VideoSeekPreviewStatusLabel.Visibility = image == null ? Visibility.Visible : Visibility.Collapsed;
                VideoSeekDiagnostics.Log(requestId, "ui.result", $"image={image != null}; failure={_videoSeekPreviewService.LastFailure}");
            }
            catch (OperationCanceledException) { VideoSeekDiagnostics.Log(requestId, "ui.canceled", $"version={version}"); }
            catch (TimeoutException ex)
            {
                request.Cancel();
                VideoSeekDiagnostics.Log(requestId, "ui.timeout", ex.ToString());
                if (version == _seekPreviewVersion)
                { view.VideoSeekPreviewStatusLabel.Text = "预览超时，请稍后重试"; view.VideoSeekPreviewStatusLabel.Visibility = Visibility.Visible; }
            }
            catch (Exception ex)
            {
                VideoSeekDiagnostics.Log(requestId, "ui.error", ex.ToString());
                if (!request.IsCancellationRequested && version == _seekPreviewVersion)
                { view.VideoSeekPreviewStatusLabel.Text = "暂时无法预览"; view.VideoSeekPreviewStatusLabel.Visibility = Visibility.Visible; }
            }
            finally
            {
                if (ReferenceEquals(_seekPreviewRequest, request)) _seekPreviewRequest = null;
                VideoSeekDiagnostics.Log(requestId, "ui.finished");
                bool ownsQueue = version == _seekPreviewVersion;
                bool continueLatest = _seekPreviewQueued && ownsQueue && !request.IsCancellationRequested &&
                    string.Equals(path, _videoPlayerManager?.CurrentMediaPath, StringComparison.OrdinalIgnoreCase);
                double latestValue = _seekPreviewQueuedValue, latestX = _seekPreviewQueuedX;
                if (ownsQueue) _seekPreviewQueued = false;
                request.Dispose();
                if (continueLatest) _ = ShowMediaSeekPreviewAsync(latestValue, latestX);
            }
        }

        private void CloseMediaSeekPreview()
        {
            if (_seekPreviewRequest != null) VideoSeekDiagnostics.Log(_seekPreviewRequestId, "ui.cancel", "popup closed, focus lost, or seek canceled");
            ++_seekPreviewVersion;
            _seekPreviewRequest?.Cancel();
            _seekPreviewRequest = null;
            _seekPreviewBucket = -1; _seekPreviewPath = null;
            _seekPreviewQueued = false;
            if (MediaPlayerSectionView != null)
            { MediaPlayerSectionView.VideoSeekPreviewPopupControl.IsOpen = false; MediaPlayerSectionView.VideoSeekPreviewImageControl.Source = null; }
        }

        private void CancelMediaProgressSeek(bool restoreProgress = true)
        {
            bool wasSeeking = _isSeekingMediaProgress;
            _isSeekingMediaProgress = false;
            _seekMediaPath = null;
            CloseMediaSeekPreview();
            if (MediaProgressSlider?.IsMouseCaptured == true) MediaProgressSlider.ReleaseMouseCapture();
            if (!wasSeeking || !restoreProgress || _videoPlayerManager == null || MediaProgressSlider == null) return;
            _isUpdatingProgress = true;
            try
            {
                MediaProgressSlider.Value = _videoPlayerManager.GetPosition() * 100;
                if (MediaCurrentTime != null) MediaCurrentTime.Text = VideoSeekPreviewService.FormatTime(_videoPlayerManager.GetTime());
            }
            finally { _isUpdatingProgress = false; }
        }
    }
}
