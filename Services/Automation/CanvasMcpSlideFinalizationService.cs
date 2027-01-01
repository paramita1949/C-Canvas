using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using ImageColorChanger.Services.TextEditor.Rendering;

namespace ImageColorChanger.Services.Automation
{
    public sealed record CanvasMcpSlideFinishResult(bool Completed, bool LayoutPassed, object[] Pages, int[] PendingSlideIds, string Error);
    /// <summary>Post-commit derived artifacts. Failures retain saved facts and the exact pending IDs.</summary>
    public sealed class CanvasMcpSlideFinalizationService
    {
        private readonly CanvasMcpSlideService _slides;
        private readonly CanvasMcpSlidePreviewService _renderer;
        private readonly SlideLayoutQualityService _quality;
        private readonly Func<(double Width, double Height)> _canvas;
        private readonly Action _verify;
        private readonly string _directory;
        public CanvasMcpSlideFinalizationService(CanvasMcpSlideService slides, CanvasMcpSlidePreviewService renderer, SlideLayoutQualityService quality,
            Func<(double Width, double Height)> canvas, string directory, Action verify)
        { _slides = slides; _renderer = renderer; _quality = quality; _canvas = canvas; _directory = directory; _verify = verify ?? throw new ArgumentNullException(nameof(verify)); }
        public async Task<CanvasMcpSlideFinishResult> FinishAsync(int projectId, int[] slideIds, CancellationToken ct)
        {
            var ids = slideIds.Distinct().ToArray(); var completed = new List<object>(); int index = 0; bool layoutPassed = true;
            var size = _canvas();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(45));
            try
            {
                foreach (int id in ids)
                {
                    deadline.Token.ThrowIfCancellationRequested(); _verify();
                    var snapshot = await _slides.ReadSlideAsync(projectId, id, deadline.Token);
                    var hash = _slides.SlideHash(snapshot.Project, snapshot.Slide, size);
                    var assessment = _quality.Analyze(snapshot.Slide, size.Width, size.Height, deadline.Token); layoutPassed &= assessment.Passed;
                    var preview = await _renderer.RenderAsync(snapshot.Project, snapshot.Slide, size.Width, size.Height, 0, hash, hash, index + 1, ids.Length, deadline.Token);
                    _verify();
                    var current = await _slides.ReadSlideAsync(projectId, id, deadline.Token);
                    if (size != _canvas() || _slides.SlideHash(current.Project, current.Slide, size) != hash)
                        throw new InvalidOperationException("缩略图生成期间源页面或画布已变化，请完成原项目的收尾。");
                    using var png = new MemoryStream(Convert.FromBase64String(preview.Base64Png));
                    var bitmap = BitmapFrame.Create(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad); bitmap.Freeze();
                    string path = TextEditorThumbnailService.SaveThumbnailBitmap(id, bitmap, _directory, () => { deadline.Token.ThrowIfCancellationRequested(); _verify(); });
                    completed.Add(new { slideId = id, thumbnailSaved = File.Exists(path), path, stateSha256 = hash, quality = assessment }); index++;
                }
                return new(true, layoutPassed, completed.ToArray(), Array.Empty<int>(), null);
            }
            catch (Exception ex) { return new(false, layoutPassed, completed.ToArray(), ids.Skip(index).ToArray(), ex.Message); }
        }
    }
}
