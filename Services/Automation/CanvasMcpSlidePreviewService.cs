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
using SkiaSharp;
using ImageColorChanger.Database.Models;
using ImageColorChanger.Database.Models.DTOs;
using ImageColorChanger.Database.Models.Enums;
using ImageColorChanger.Core;
using ImageColorChanger.Services.TextEditor.Components.Notice;
using ImageColorChanger.Services.TextEditor.Rendering;
using ImageColorChanger.UI.Controls;
using ImageColorChanger.Utils;
using WpfCanvas = System.Windows.Controls.Canvas;
using Brush = System.Windows.Media.Brush;
using Size = System.Windows.Size;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>仅对脱离数据库跟踪的快照渲染；不引用主画布、现场播放器或现场通知状态。</summary>
    public sealed class CanvasMcpSlidePreviewService
    {
        private readonly Func<Slide, Brush> _background;
        private readonly Func<TextElement, DraggableTextBox> _createBox;
        private readonly Func<DraggableTextBox, (double Width, double Left, double Right)> _noticeMetrics;
        private readonly Func<DraggableTextBox, NoticePosition, double, double> _noticeY;
        private readonly Func<BitmapSource, double, double, double> _fitTopOffset;
        private readonly Func<Slide, double, double, IReadOnlyList<int>, BitmapSource> _splitOverlay;

        public CanvasMcpSlidePreviewService(Func<Slide, Brush> background,
            Func<TextElement, DraggableTextBox> createBox,
            Func<DraggableTextBox, (double Width, double Left, double Right)> noticeMetrics,
            Func<DraggableTextBox, NoticePosition, double, double> noticeY,
            Func<BitmapSource, double, double, double> fitTopOffset,
            Func<Slide, double, double, IReadOnlyList<int>, BitmapSource> splitOverlay)
        {
            _background = background ?? throw new ArgumentNullException(nameof(background));
            _createBox = createBox ?? throw new ArgumentNullException(nameof(createBox));
            _noticeMetrics = noticeMetrics ?? throw new ArgumentNullException(nameof(noticeMetrics));
            _noticeY = noticeY ?? throw new ArgumentNullException(nameof(noticeY));
            _fitTopOffset = fitTopOffset ?? throw new ArgumentNullException(nameof(fitTopOffset));
            _splitOverlay = splitOverlay ?? throw new ArgumentNullException(nameof(splitOverlay));
        }

        public async Task<CanvasMcpSlidePreviewPage> RenderAsync(TextProject project, Slide slide,
            double width, double height, double timeSeconds, string sourceHash, string renderedHash,
            int page, int pageCount, CancellationToken ct)
        {
            if (!double.IsFinite(timeSeconds) || timeSeconds < 0 || timeSeconds > 86400)
                throw new ArgumentException("timeSeconds 须为 0–86400 的有限数字。");
            if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0 || width > 8192 || height > 8192)
                throw new ArgumentException("预览画布尺寸无效。");
            var canvas = new WpfCanvas { Width = width, Height = height, ClipToBounds = true, Background = _background(slide) };
            var boxes = new List<DraggableTextBox>();
            double? videoTime = null; double? playerPosition = null;
            try
            {
                ct.ThrowIfCancellationRequested();
                if (!string.IsNullOrWhiteSpace(slide.BackgroundImagePath))
                {
                    BitmapSource background;
                    if (slide.VideoBackgroundEnabled)
                    {
                        var frame = await DecodeVideoFrameAsync(slide.BackgroundImagePath, timeSeconds, slide.VideoLoopEnabled, ct);
                        background = frame.Bitmap; playerPosition = frame.TimeSeconds; videoTime = null; // WPF position is not a decoded frame timestamp.
                    }
                    else background = LoadImage(slide.BackgroundImagePath);
                    canvas.Background = new ImageBrush(background) { Stretch = slide.VideoBackgroundEnabled ? Stretch.UniformToFill : Stretch.Fill };
                }
                else if (slide.VideoBackgroundEnabled) throw new InvalidOperationException("视频背景缺少文件路径。");

                var regions = SlideSplitGeometry.GetRegions((ViewSplitMode)slide.SplitMode, width, height);
                var regionData = slide.SplitMode < 0 || string.IsNullOrWhiteSpace(slide.SplitRegionsData) ? new List<SplitRegionData>() :
                    JsonSerializer.Deserialize<List<SplitRegionData>>(slide.SplitRegionsData, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                foreach (var region in regionData ?? new List<SplitRegionData>())
                {
                    ct.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(region.ImagePath)) continue;
                    if (region.RegionIndex < 0 || region.RegionIndex >= regions.Count) throw new InvalidOperationException("分割素材区域索引无效。");
                    var rect = regions[region.RegionIndex];
                    var source = LoadImage(region.ImagePath);
                    var image = new System.Windows.Controls.Image { Source = source, Width = rect.Width, Height = rect.Height,
                        Stretch = slide.SplitStretchMode == SplitImageDisplayMode.Fill ? Stretch.Fill : Stretch.Uniform };
                    double offset = slide.SplitStretchMode == SplitImageDisplayMode.FitTop ? _fitTopOffset(source, rect.Width, rect.Height) : 0;
                    WpfCanvas.SetLeft(image, rect.Left); WpfCanvas.SetTop(image, rect.Top - offset);
                    canvas.Children.Add(image);
                }
                var runtime = new NoticeRuntimeService(() => 0);
                foreach (var element in slide.Elements.OrderBy(e => e.ZIndex).ThenBy(e => e.Id))
                {
                    ct.ThrowIfCancellationRequested();
                    bool notice = string.Equals(element.ComponentType, NoticeComponentFactory.NoticeComponentType, StringComparison.OrdinalIgnoreCase);
                    if (!notice && !string.IsNullOrWhiteSpace(element.ComponentType))
                        throw new InvalidOperationException($"未知组件类型：{element.ComponentType}。");
                    if (!double.IsFinite(element.X) || !double.IsFinite(element.Y)) throw new InvalidOperationException("文本框坐标无效。");
                    if (!double.IsFinite(element.Width) || !double.IsFinite(element.Height) || element.Width < 1 || element.Height < 1 ||
                        element.Width > 8192 || element.Height > 8192) throw new InvalidOperationException("文本框尺寸超出预览限制。");
                    var box = _createBox(element); boxes.Add(box);
                    box.Measure(new Size(element.Width, element.Height));
                    box.Arrange(new Rect(0, 0, element.Width, element.Height)); box.UpdateLayout(); box.HideDecorations();
                    double offset = 0;
                    var positions = new List<double> { element.Y };
                    if (notice)
                    {
                        var config = NoticeComponentConfigCodec.Deserialize(element.ComponentConfigJson);
                        long elapsed = (long)Math.Round(timeSeconds * 1000);
                        if (config.ScrollingEnabled && runtime.IsExpired(elapsed, config.DurationMinutes, config.AutoClose)) continue;
                        if (config.ScrollingEnabled)
                        {
                            var metrics = _noticeMetrics(box);
                            double left = Math.Max(0, metrics.Left), right = Math.Max(left + 1, width - Math.Max(0, metrics.Right));
                            double start = config.Direction == NoticeDirection.RightToLeft ? Math.Max(left, right - metrics.Width) : left;
                            offset = runtime.GetLoopingOffset(elapsed, config.Speed, config.Direction, width,
                                Math.Max(1, metrics.Width), metrics.Left, metrics.Right, start);
                        }
                        positions.Clear();
                        var current = NoticeComponentConfig.DetectCanvasPosition(element.Y, element.Height, height);
                        foreach (NoticePosition position in Enum.GetValues<NoticePosition>())
                            if (NoticeComponentConfig.HasPosition(config.PositionFlags, position))
                                positions.Add(position == current ? element.Y : _noticeY(box, position, height));
                    }
                    // 与正式投影相同：从原控件渲染字体、富文本、边框、阴影，而非重新排版。
                    var bitmap = box.GetRenderedBitmap(1, 1, offset) ?? throw new InvalidOperationException("文本框渲染失败。");
                    foreach (double top in positions)
                    {
                        var image = new System.Windows.Controls.Image { Source = bitmap, Width = element.Width, Height = element.Height, Stretch = Stretch.Fill };
                        WpfCanvas.SetLeft(image, element.X); WpfCanvas.SetTop(image, top);
                        canvas.Children.Add(image);
                    }
                }
                if (slide.SplitMode > 0)
                {
                    var overlay = _splitOverlay(slide, width, height, (regionData ?? new List<SplitRegionData>())
                        .Where(r => !string.IsNullOrWhiteSpace(r.ImagePath)).Select(r => r.RegionIndex).Distinct().ToArray());
                    canvas.Children.Add(new System.Windows.Controls.Image { Source = overlay, Width = width, Height = height, Stretch = Stretch.Fill });
                }
                canvas.Measure(new Size(width, height)); canvas.Arrange(new Rect(0, 0, width, height)); canvas.UpdateLayout();
                double scale = Math.Min(1, 1600 / Math.Max(width, height));
                int pixelWidth = Math.Max(1, (int)Math.Ceiling(width * scale)), pixelHeight = Math.Max(1, (int)Math.Ceiling(height * scale));
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen()) dc.DrawRectangle(new VisualBrush(canvas), null, new Rect(0, 0, pixelWidth, pixelHeight));
                var output = new RenderTargetBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32); output.Render(visual);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(output));
                using var stream = new MemoryStream(); encoder.Save(stream);
                ct.ThrowIfCancellationRequested();
                return new CanvasMcpSlidePreviewPage { ProjectId = project.Id, SlideId = slide.Id, Title = slide.Title,
                    Page = page, PageCount = pageCount, Width = pixelWidth, Height = pixelHeight, TimeSeconds = timeSeconds,
                    VideoFrameTimeSeconds = videoTime, VideoPlayerPositionSeconds = playerPosition, VideoFrameVerified = false,
                    VideoFrameVerification = slide.VideoBackgroundEnabled ? "captured_frame_pts_unavailable" : "not_applicable", SourceStateSha256 = sourceHash, RenderedStateSha256 = renderedHash,
                    Base64Png = Convert.ToBase64String(stream.ToArray()), Saved = false };
            }
            finally
            {
                canvas.Children.Clear(); canvas.Background = null;
                foreach (var box in boxes) box.SetNoticeTextOffset(0);
                boxes.Clear();
            }
        }

        private static BitmapSource LoadImage(string path)
        {
            using (var input = File.OpenRead(path))
            {
                if (input.Length > 128L * 1024 * 1024) throw new InvalidOperationException("预览图片文件超过128MiB限制。");
                using var codec = SKCodec.Create(input);
                if (codec == null) throw new InvalidOperationException("预览图片格式解码失败。");
                var info = codec.Info;
                if (info.Width <= 0 || info.Height <= 0 || (long)info.Width * info.Height > 32L * 1024 * 1024)
                    throw new InvalidOperationException("预览图片超过32M像素预算。");
            }
            return SkiaWpfHelper.LoadBitmapSource(path) ?? throw new InvalidOperationException($"图片读取失败：{path}。");
        }

        private static async Task<(BitmapSource Bitmap, double TimeSeconds)> DecodeVideoFrameAsync(
            string path, double requestedSeconds, bool loop, CancellationToken ct)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("视频文件不存在。", path);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(12));
            var player = new MediaPlayer { Volume = 0, ScrubbingEnabled = true };
            var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Exception decodeError = null;
            EventHandler onOpened = (_, _) => opened.TrySetResult(true);
            EventHandler<ExceptionEventArgs> onFailed = (_, e) =>
            { decodeError = e.ErrorException ?? new InvalidOperationException("媒体解码失败。"); opened.TrySetException(decodeError); };
            player.MediaOpened += onOpened; player.MediaFailed += onFailed;
            try
            {
                player.Open(new Uri(Path.GetFullPath(path), UriKind.Absolute));
                await opened.Task.WaitAsync(deadline.Token);
                if (!player.HasVideo || player.NaturalVideoWidth <= 0 || player.NaturalVideoHeight <= 0)
                    throw new InvalidOperationException("媒体未提供视频轨道。");
                if (!player.NaturalDuration.HasTimeSpan || player.NaturalDuration.TimeSpan.TotalSeconds <= 0)
                    throw new InvalidOperationException("视频时长读取失败。");
                double duration = player.NaturalDuration.TimeSpan.TotalSeconds;
                if (!loop && requestedSeconds >= duration) throw new ArgumentException("指定时刻超出视频时长。");
                double seconds = loop ? requestedSeconds % duration : requestedSeconds;
                player.Pause(); player.Position = TimeSpan.FromSeconds(seconds);
                // 独立播放器保持暂停并启用 scrubbing，等待解码提交；不触碰现场播放。
                await Task.Delay(180, deadline.Token);
                double scale = Math.Min(1, 1600.0 / Math.Max(player.NaturalVideoWidth, player.NaturalVideoHeight));
                int w = Math.Max(1, (int)Math.Ceiling(player.NaturalVideoWidth * scale));
                int h = Math.Max(1, (int)Math.Ceiling(player.NaturalVideoHeight * scale));
                while (true)
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    if (decodeError != null) throw new InvalidOperationException("视频解码失败。", decodeError);
                    var visual = new DrawingVisual();
                    using (var dc = visual.RenderOpen()) dc.DrawVideo(player, new Rect(0, 0, w, h));
                    var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
                    var pixels = new byte[w * h * 4]; bitmap.CopyPixels(pixels, w * 4, 0);
                    // 透明空帧不是成功；纯黑但不透明的真实视频帧有效。
                    bool hasFrame = false;
                    for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] != 0) { hasFrame = true; break; }
                    if (hasFrame && Math.Abs(player.Position.TotalSeconds - seconds) <= 0.15)
                    { bitmap.Freeze(); return (bitmap, player.Position.TotalSeconds); }
                    await Task.Delay(60, deadline.Token);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            { throw new TimeoutException("视频指定时刻帧解码超时。"); }
            finally
            {
                player.MediaOpened -= onOpened; player.MediaFailed -= onFailed; player.Close();
            }
        }
    }
}
