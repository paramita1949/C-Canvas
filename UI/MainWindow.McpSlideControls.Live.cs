using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.Services.Licensing;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private readonly SemaphoreSlim _mcpSlideLiveGate = new(1, 1);
        private MediaElement _slideBackgroundMedia;
        private string _slideBackgroundMediaId;
        private string _slideVideoRequested = "none";
        private double? _slideVideoRequestedPositionSeconds;
        private string _slideVideoLifecycle = "absent";
        private string _slideVideoError;
        private bool _slideVideoOpened;

        private void TrackSlideBackgroundVideo(MediaElement media)
        {
            _slideBackgroundMedia = media;
            _slideBackgroundMediaId = Guid.NewGuid().ToString("N");
            _slideVideoOpened = false; _slideVideoError = null;
            _slideVideoRequestedPositionSeconds = null;
            _slideVideoLifecycle = "opening"; _slideVideoRequested = "play";
            media.MediaOpened += SlideBackgroundVideoOpened;
            media.MediaEnded += SlideBackgroundVideoEnded;
            media.MediaFailed += SlideBackgroundVideoFailed;
            media.Unloaded += SlideBackgroundVideoUnloaded;
        }
        private void SlideBackgroundVideoOpened(object sender, RoutedEventArgs e)
        {
            if (!ReferenceEquals(sender, _slideBackgroundMedia)) return;
            _slideVideoOpened = true; _slideVideoLifecycle = "opened"; _slideVideoError = null;
        }
        private void SlideBackgroundVideoEnded(object sender, RoutedEventArgs e)
        {
            if (!ReferenceEquals(sender, _slideBackgroundMedia)) return;
            _slideVideoLifecycle = "ended";
            if (_currentSlide?.VideoLoopEnabled == true) _slideVideoRequested = "play";
        }
        private void SlideBackgroundVideoFailed(object sender, ExceptionRoutedEventArgs e)
        {
            if (!ReferenceEquals(sender, _slideBackgroundMedia)) return;
            _slideVideoOpened = false; _slideVideoLifecycle = "failed"; _slideVideoError = e.ErrorException?.Message;
        }
        private void SlideBackgroundVideoUnloaded(object sender, RoutedEventArgs e)
        {
            if (sender is MediaElement media) ReleaseSlideBackgroundVideo(media);
        }
        private void ReleaseSlideBackgroundVideo(MediaElement media)
        {
            media.MediaOpened -= SlideBackgroundVideoOpened;
            media.MediaEnded -= SlideBackgroundVideoEnded;
            media.MediaFailed -= SlideBackgroundVideoFailed;
            media.Unloaded -= SlideBackgroundVideoUnloaded;
            media.MediaEnded -= OnVideoMediaEnded;
            media.Stop(); media.Close();
            if (!ReferenceEquals(media, _slideBackgroundMedia)) return;
            _slideBackgroundMedia = null; _slideVideoOpened = false;
            _slideVideoLifecycle = "closed"; _slideVideoRequested = "stop";
        }
        private object ReadMcpSlideLiveIdentity() => new
        {
            window = new WindowInteropHelper(this).Handle.ToInt64(),
            account = _authService?.Username, authenticated = _authService?.IsAuthenticated,
            authenticationRevision = _authService?.AuthenticationRevision,
            slidesAllowed = IsPremiumFeatureAllowed(PremiumFeature.Slides),
            projectId = _currentTextProject?.Id, slideId = _currentSlide?.Id,
            projectionActive = _projectionManager?.IsProjectionActive == true, projectionLocked = _isProjectionLocked,
            lockedProjectId = _lockedProjectionProjectId, lockedSlideId = _lockedProjectionSlideId,
            screenIndex = ScreenSelector?.SelectedIndex, screen = ScreenSelector?.SelectedItem?.ToString(),
            switching = _isSwitchingSlide, editing = _textBoxes.Any(b => b.IsInEditMode),
            editorFingerprint = McpSlideEditorFingerprint(),
            unsaved = BtnSaveTextProject?.Background is SolidColorBrush b && b.Color == Colors.LightGreen
        };
        private string McpSlideEditorFingerprint()
        {
            // Hash mapped scalar values, not navigation graphs or transient control coordinates.
            object Scalars(object value) => value.GetType().GetProperties().Where(p => p.CanRead && p.GetIndexParameters().Length == 0 &&
                    p.Name is not ("ThumbnailPath" or "ModifiedTime" or "CreatedTime" or "CreateTime") &&
                    (p.PropertyType.IsPrimitive || p.PropertyType.IsEnum || p.PropertyType == typeof(string) ||
                     p.PropertyType == typeof(DateTime) || p.PropertyType == typeof(decimal) || Nullable.GetUnderlyingType(p.PropertyType) != null))
                .OrderBy(p => p.Name, StringComparer.Ordinal).ToDictionary(p => p.Name, p => p.GetValue(value));
            return McpSlideControlHash(new { background = _currentSlide == null ? null : Scalars(_currentSlide),
                elements = _textBoxes.OrderBy(b => b.Data.Id).Select(b => new { data = Scalars(b.Data),
                    spans = b.Data.RichTextSpans?.OrderBy(s => s.SpanOrder).Select(s => Scalars(s)).ToArray() }).ToArray() });
        }
        private object ReadMcpSlideLiveState()
        {
            var state = ReadMcpSlideLiveIdentity();
            return new { state, stateSha256 = McpSlideControlHash(state), saved = (bool?)null, preview = false };
        }
        private object ReadMcpSlideVideoState()
        {
            var media = _slideBackgroundMedia;
            bool attached = media != null && EditorCanvas.Children.Contains(media);
            var control = new { identity = ReadMcpSlideLiveIdentity(), mediaId = _slideBackgroundMediaId,
                path = media?.Source?.AbsoluteUri, attached, lifecycle = _slideVideoLifecycle, opened = _slideVideoOpened,
                requested = _slideVideoRequested, requestedPositionSeconds = _slideVideoRequestedPositionSeconds, loop = _currentSlide?.VideoLoopEnabled, error = _slideVideoError };
            return new { control, stateSha256 = McpSlideControlHash(control),
                actual = new { attached, opened = _slideVideoOpened, lifecycle = _slideVideoLifecycle,
                    positionSeconds = attached ? media.Position.TotalSeconds : (double?)null,
                    durationSeconds = attached && media.NaturalDuration.HasTimeSpan ? media.NaturalDuration.TimeSpan.TotalSeconds : (double?)null,
                    playback = "not_observable_from_mediaelement", decodedCompletion = false },
                requested = new { action = _slideVideoRequested, positionSeconds = _slideVideoRequestedPositionSeconds },
                projectionVideoScope = _isProjectionLocked ? "independent_not_controlled" : "canvas_mirror" };
        }
        private static string StateHash(object state) => JsonSerializer.SerializeToElement(state).GetProperty("stateSha256").GetString();
        private void RequireMcpSlideProjectionTarget()
        {
            if (_projectionManager?.IsProjectionActive != true) throw new InvalidOperationException("投影尚未开启。");
            if (_authService?.CanUseProjection() != true) throw new InvalidOperationException("当前账号投影功能尚未启用。");
            if (_isProjectionLocked && (_lockedProjectionProjectId != _currentTextProject?.Id || _lockedProjectionSlideId != _currentSlide?.Id))
                throw new InvalidOperationException("锁定投影目标与请求页面不同。");
        }
        private async Task<CanvasMcpToolResponse> ExecuteMcpSlideLiveControlAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            // Do not queue a stale live action behind another request.
            if (!await _mcpSlideLiveGate.WaitAsync(0, ct)) throw new InvalidOperationException("现场操作正在执行，请重新读取状态。");
            try
            {
                if (call.Tool is "get_bible_insert_style" or "set_bible_insert_style" or "insert_slide_bible")
                    return await ExecuteMcpSlideBibleControlAsync(call, ct);
                RequireMcpSlideControlTarget(call.Arguments);
                if (call.Tool == "get_slide_live_state") return CanvasMcpToolResponse.Success(call.Tool, "已读取现场状态", ReadMcpSlideLiveState());
                if (call.Tool == "get_slide_video_state") return CanvasMcpToolResponse.Success(call.Tool, "已读取背景视频状态", ReadMcpSlideVideoState());
                if (call.Tool == "control_slide_bible_popup") return await ExecuteMcpSlideBiblePopupAsync(call, ct);
                var liveIdentity = McpSlideControlHash(ReadMcpSlideLiveIdentity());
                RequireMcpSlideControlHash(call.Arguments, call.Tool == "control_slide_video" ? StateHash(ReadMcpSlideVideoState()) : liveIdentity);
                ct.ThrowIfCancellationRequested();
                if (_isSwitchingSlide || _textBoxes.Any(b => b.IsInEditMode)) throw new InvalidOperationException("请先结束编辑或页面切换。");
                if (call.Tool == "control_slide_video")
                {
                    if (_isProjectionLocked) throw new InvalidOperationException("锁定投影使用独立视频，请先解除锁定再控制背景视频。");
                    if (_projectionManager?.IsProjectionActive == true) RequireMcpSlideProjectionTarget();
                    var media = _slideBackgroundMedia;
                    if (media == null || !EditorCanvas.Children.Contains(media) || media.Source == null ||
                        string.IsNullOrWhiteSpace(_currentSlide.BackgroundImagePath) || !string.Equals(
                            System.IO.Path.GetFullPath(media.Source.LocalPath), System.IO.Path.GetFullPath(_currentSlide.BackgroundImagePath), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("背景视频路径或实例与当前页面不同，请重新加载页面。");
                    string action = CanvasMcpArguments.GetRequiredString(call.Arguments, "action");
                    if (action == "seek")
                    {
                        if (!call.Arguments.TryGetProperty("positionSeconds", out var p)) throw new ArgumentException("seek 需要 positionSeconds。");
                        if (!_slideVideoOpened || !media.NaturalDuration.HasTimeSpan || p.GetDouble() > media.NaturalDuration.TimeSpan.TotalSeconds)
                            throw new InvalidOperationException("视频尚未打开或跳转位置超过时长。");
                        media.Position = TimeSpan.FromSeconds(p.GetDouble());
                        _slideVideoRequestedPositionSeconds = p.GetDouble();
                    }
                    else if (action == "play") media.Play();
                    else if (action == "pause") media.Pause();
                    else if (action == "stop") media.Stop();
                    if (action != "seek") _slideVideoRequestedPositionSeconds = null;
                    _slideVideoRequested = action;
                    return CanvasMcpToolResponse.Success(call.Tool, "背景视频控制请求已送达", new { requested = action, state = ReadMcpSlideVideoState(), saved = false, decodedCompletion = false });
                }
                if (!CanvasMcpArguments.GetOptionalBoolean(call.Arguments, "confirm"))
                    return CanvasMcpToolResponse.Failure(call.Tool, "请明确确认现场操作。", "confirmation_required");
                if (call.Tool == "refresh_slide_projection")
                {
                    RequireMcpSlideProjectionTarget();
                    BtnUpdateProjection_Click(null, new RoutedEventArgs());
                    RequireMcpSlideControlTarget(call.Arguments); RequireMcpSlideProjectionTarget();
                    return CanvasMcpToolResponse.Success(call.Tool, "已调用原立即更新入口", new { requested = true, state = ReadMcpSlideLiveState(), saved = false, deviceVerified = false });
                }
                if (_projectionManager?.IsProjectionActive == true || _isProjectionLocked) throw new InvalidOperationException("请先结束投影再关闭项目。");
                bool hadUnsavedChanges = BtnSaveTextProject?.Background is SolidColorBrush saveBrush && saveBrush.Color == Colors.LightGreen;
                bool closed = await CloseSlideProjectWithSaveAsync(CanvasMcpArguments.GetOptionalBoolean(call.Arguments, "saveChanges"),
                    () => { RequireMcpSlideControlTarget(call.Arguments); if (liveIdentity != McpSlideControlHash(ReadMcpSlideLiveIdentity())) throw new InvalidOperationException("关闭期间现场身份或状态已变化。"); ct.ThrowIfCancellationRequested(); });
                return closed && _currentTextProject == null && _currentSlide == null
                    ? CanvasMcpToolResponse.Success(call.Tool, "项目已关闭", new { closed = true, saved = !hadUnsavedChanges || _lastSlideProjectCloseSaveResult?.Succeeded == true,
                        saveResult = _lastSlideProjectCloseSaveResult == null ? null : new { _lastSlideProjectCloseSaveResult.TextElementsSaved,
                            _lastSlideProjectCloseSaveResult.AdditionalStateSaved, _lastSlideProjectCloseSaveResult.ThumbnailSaved },
                        state = ReadMcpSlideLiveState(), mainWindowClosed = false })
                    : CanvasMcpToolResponse.Failure(call.Tool, "未保存编辑已保留，项目仍打开。", "close_incomplete", new { state = ReadMcpSlideLiveState(),
                        saved = _lastSlideProjectCloseSaveResult?.Succeeded, saveError = _lastSlideProjectCloseSaveResult?.Exception?.Message });
            }
            finally { _mcpSlideLiveGate.Release(); }
        }
    }
}
