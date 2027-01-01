using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Database;
using ImageColorChanger.Database.Models;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.Services.Licensing;
using ImageColorChanger.UI.Controls;
using Microsoft.EntityFrameworkCore;
using ImageColorChanger.Services.TextEditor.Rendering;
using ImageColorChanger.Database.Models.Enums;
using ImageColorChanger.Utils;
using SkiaSharp;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private CanvasMcpSlidePreviewService CreateMcpSlidePreviewService() => new(
            BuildSlideBackgroundBrush,
            CreateMcpDetachedTextBox,
            box =>
            {
                double width = EstimateNoticeContentWidth(box);
                // 直接调用正式路径的纯测量方法，不读写现场的 visual-bounds 缓存。
                if (TryMeasureNoticeContentVisualBounds(box, out double first, out double last))
                    width = Math.Max(width, Math.Max(1, last - first));
                return (width, EstimateNoticeContentStartInset(box), EstimateNoticeContentEndInset(box));
            },
            (box, position, height) => CalculateNoticePositionY(height, box.Data.Height, position), CalculateUniformVerticalCenterOffset, RenderMcpSplitOverlay);

        private System.Windows.Media.Imaging.BitmapSource RenderMcpSplitOverlay(Slide slide, double width, double height, IReadOnlyList<int> loaded)
        {
            using var bitmap = new SKBitmap((int)Math.Ceiling(width), (int)Math.Ceiling(height));
            using var canvas = new SKCanvas(bitmap); canvas.Clear(SKColors.Transparent);
            using var line = new SKPaint { Color = new SKColor(SPLIT_LINE_COLOR_R, SPLIT_LINE_COLOR_G, SPLIT_LINE_COLOR_B),
                StrokeWidth = (float)SPLIT_LINE_THICKNESS_PROJECTION, Style = SKPaintStyle.Stroke, IsAntialias = true };
            var mode = (ViewSplitMode)slide.SplitMode;
            foreach (var segment in SlideSplitGeometry.GetDividers(mode, width, height))
                canvas.DrawLine((float)segment.Start.X, (float)segment.Start.Y, (float)segment.End.X, (float)segment.End.Y, line);
            using var background = new SKPaint { Color = new SKColor(255, 102, 0, 200), Style = SKPaintStyle.Fill, IsAntialias = true };
            using var typeface = SKTypeface.FromFamilyName("Arial", SKFontStyle.Bold);
            using var font = new SKFont { Typeface = typeface, Size = (float)REGION_LABEL_FONT_SIZE, Subpixel = true };
            using var text = new SKPaint { Color = SKColors.White, IsAntialias = true };
            var regions = SlideSplitGeometry.GetRegions(mode, width, height);
            foreach (int index in loaded)
                DrawLabel(canvas, (index + 1).ToString(), (float)regions[index].X, (float)regions[index].Y, background, font, text);
            return SkiaWpfHelper.ConvertToWpfBitmap(bitmap);
        }

        /// <summary>由父方合并到 slides 模块；旧 preview_slide 同样委派这里。</summary>
        private async Task<CanvasMcpToolResponse> ExecuteMcpSlidePreviewAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            if (!Dispatcher.CheckAccess())
                return await Dispatcher.InvokeAsync(() => ExecuteMcpSlidePreviewAsync(call, ct)).Task.Unwrap();
            if (!IsPremiumFeatureAllowed(PremiumFeature.Slides))
                return CanvasMcpToolResponse.Failure(call.Tool, "幻灯片功能尚未启用。", "feature_unavailable");
            var callerToken = ct;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(TimeSpan.FromSeconds(45)); ct = deadline.Token;
            var account = CheckCanvasMcpAccountAccess();
            void VerifyPreviewAccess()
            {
                _yongmuMcpRegistry.RequireCurrentCallAccess();
                ct.ThrowIfCancellationRequested();
                var current = CheckCanvasMcpAccountAccess();
                if (!current.IsAllowed || current.SessionId != account.SessionId || !IsPremiumFeatureAllowed(PremiumFeature.Slides))
                    throw new InvalidOperationException("预览期间账号会话或幻灯片权限已变化。");
            }
            try
            {
                VerifyPreviewAccess();
                var args = call.Arguments;
                if (args.ValueKind != System.Text.Json.JsonValueKind.Object) throw new ArgumentException("预览参数须为对象。");
                if (call.Tool == "preview_slide_at_time" && !args.TryGetProperty("timeSeconds", out _))
                    throw new ArgumentException("缺少参数 timeSeconds。");
                double time = args.TryGetProperty("timeSeconds", out _) ? CanvasMcpArguments.GetRequiredDouble(args, "timeSeconds") : 0;
                if (!double.IsFinite(time) || time < 0 || time > 86400) throw new ArgumentException("timeSeconds 须为 0–86400。");
                var renderer = CreateMcpSlidePreviewService();
                var size = GetCanvasMcpSlideSize();
                var pages = new List<CanvasMcpSlidePreviewPage>();
                int projectId, offset = 0, total = 1; string draftId = null;
                if (call.Tool == "preview_slide_edit")
                {
                    draftId = CanvasMcpArguments.GetOptionalString(args, "draftId");
                    var draft = string.IsNullOrWhiteSpace(draftId)
                        ? await McpSlides.CreateSlideEditDraftAsync(args, ct)
                        : await McpSlides.ReadSlideEditDraftAsync(draftId, ct);
                    draftId = draft.DraftId; projectId = draft.Project.Id;
                    if (draft.Width == 0 && draft.Height == 0)
                    {
                        // Transitional drafts use this call's frozen dimensions only after checking the source hash.
                        var original = await McpSlides.ReadSlideAsync(projectId, draft.Slide.Id, ct);
                        if (!string.Equals(draft.SourceStateSha256, McpSlides.SlideHash(original.Project, original.Slide, size), StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("旧草稿源或画布已变化，请重新创建草稿。");
                    }
                    else
                    {
                        if (!double.IsFinite(draft.Width) || !double.IsFinite(draft.Height) || draft.Width <= 0 || draft.Height <= 0)
                            throw new InvalidOperationException("草稿画布上下文无效，请重新创建草稿。");
                        size = (draft.Width, draft.Height);
                    }
                    VerifyPreviewAccess();
                    pages.Add(await renderer.RenderAsync(draft.Project, draft.Slide, size.Width, size.Height, time,
                        draft.SourceStateSha256, McpSlides.SlideHash(draft.Project, draft.Slide, size), 1, 1, ct));
                }
                else if (call.Tool == "preview_slide_project")
                {
                    projectId = CanvasMcpArguments.GetRequiredInt32(args, "projectId");
                    offset = args.TryGetProperty("offset", out _) ? CanvasMcpArguments.GetRequiredInt32(args, "offset") : 0;
                    int limit = args.TryGetProperty("limit", out _) ? CanvasMcpArguments.GetRequiredInt32(args, "limit") : 4;
                    if (offset < 0 || limit < 1 || limit > 8) throw new ArgumentException("offset 须非负，limit 须为 1–8。");
                    // 只读事务内完成目录计数和分页快照，不把整项目素材载入内存。
                    using var db = new CanvasDbContext(DatabaseManagerService.GetDatabasePath());
                    using var transaction = await db.Database.BeginTransactionAsync(ct);
                    var project = await db.TextProjects.AsNoTracking().SingleOrDefaultAsync(p => p.Id == projectId, ct)
                        ?? throw new InvalidOperationException("项目不存在。");
                    total = await db.Slides.AsNoTracking().CountAsync(s => s.ProjectId == projectId, ct);
                    var slides = await db.Slides.AsNoTracking().Include(s => s.Elements).ThenInclude(e => e.RichTextSpans)
                        .Where(s => s.ProjectId == projectId).OrderBy(s => s.SortOrder).ThenBy(s => s.Id).Skip(offset).Take(limit).ToListAsync(ct);
                    await transaction.CommitAsync(ct);
                    foreach (var slide in slides)
                    {
                        VerifyPreviewAccess();
                        var hash = McpSlides.SlideHash(project, slide, size);
                        pages.Add(await renderer.RenderAsync(project, slide, size.Width, size.Height, time, hash, hash,
                            offset + pages.Count + 1, total, ct));
                    }
                }
                else if (call.Tool is "preview_slide" or "preview_slide_at_time")
                {
                    projectId = CanvasMcpArguments.GetRequiredInt32(args, "projectId");
                    var snapshot = await McpSlides.ReadSlideAsync(projectId, CanvasMcpArguments.GetRequiredInt32(args, "slideId"), ct);
                    var hash = McpSlides.SlideHash(snapshot.Project, snapshot.Slide, size);
                    pages.Add(await renderer.RenderAsync(snapshot.Project, snapshot.Slide, size.Width, size.Height, time, hash, hash, 1, 1, ct));
                }
                else return CanvasMcpToolResponse.Failure(call.Tool, "未知幻灯片预览工具。", "unknown_tool");
                VerifyPreviewAccess();
                bool videoUnverified = pages.Any(p => p.VideoFrameVerification == "captured_frame_pts_unavailable");
                return CanvasMcpToolResponse.Success(call.Tool, videoUnverified
                    ? "已生成后台 PNG；视频已请求跳转并捕获，指定时刻帧未验证，未保存或切换现场"
                    : "已生成后台预览，未保存或切换现场", new CanvasMcpSlidePreviewBatch
                { ProjectId = projectId, DraftId = draftId, Offset = offset, Total = total,
                    NextOffset = offset + pages.Count < total ? offset + pages.Count : null, Pages = pages.ToArray(), Saved = false });
            }
            catch (OperationCanceledException) when (!callerToken.IsCancellationRequested)
            { return CanvasMcpToolResponse.Failure(call.Tool, "后台预览超时。", "preview_timeout"); }
            catch (OperationCanceledException) { throw; }
            catch (TimeoutException ex) { return CanvasMcpToolResponse.Failure(call.Tool, ex.Message, "preview_timeout"); }
            catch (ArgumentException ex) { return CanvasMcpToolResponse.Failure(call.Tool, ex.Message, "invalid_arguments"); }
            catch (Exception ex) { return CanvasMcpToolResponse.Failure(call.Tool, ex.Message, "preview_failed"); }
        }
    }
}
