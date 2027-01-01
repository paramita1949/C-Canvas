using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Core;
using ImageColorChanger.Database;
using ImageColorChanger.Database.Models;
using ImageColorChanger.Database.Models.Bible;
using ImageColorChanger.Services.Automation;
using Microsoft.EntityFrameworkCore;

namespace ImageColorChanger.Services.TextEditor.Application
{
    /// <summary>Native and automation use the same element factory. Automation fixes one target in one transaction.</summary>
    public sealed class BibleSlideInsertResult
    {
        public int ProjectId { get; init; }
        public int SlideId { get; init; }
        public bool Saved { get; init; }
        public bool Verified { get; init; }
        public int[] ElementIds { get; init; }
        public string StateSha256 { get; init; }
        public string ReadbackError { get; init; }
        public bool Preview => false;
        public bool EditorSynchronized => false;
        public bool DeviceVerified => false;
    }

    public sealed class BibleSlideInsertService
    {
        public delegate (double X, double Y, double Width, double Height, float AppliedFontSize) Measure(
            string content, string fontFamily, float fontSize, double lineSpacing, double x, double y, double maxHeight);

        public static List<TextElement> BuildElements(int slideId, int maxZIndex, List<BibleVerse> verses, string reference,
            BibleTextInsertConfig config, double x, double y, double availableHeight, Measure measure)
        {
            if (verses == null || verses.Count == 0) throw new ArgumentException("未找到经文。");
            var result = new List<TextElement>();
            bool inline = config.Style == BibleTextInsertStyle.InlineAtEnd;
            TextElement Title(double top, double height)
            {
                var b = measure($"[{reference}]", config.FontFamily, config.TitleStyle.FontSize, 1.2, x, top, height);
                return new TextElement { SlideId = slideId, Content = $"[{reference}]", X = b.X, Y = b.Y, Width = b.Width, Height = b.Height,
                    FontFamily = config.FontFamily, FontSize = b.AppliedFontSize, FontColor = config.TitleStyle.ColorHex,
                    IsBold = config.TitleStyle.IsBold ? 1 : 0, LineSpacing = 1.2 };
            }
            double verseY = y;
            double reserveTitle = inline ? 0 : Math.Min(220, availableHeight * .3);
            if (config.Style == BibleTextInsertStyle.TitleOnTop)
            {
                var title = Title(y, reserveTitle); result.Add(title); verseY = y + title.Height + 20;
                reserveTitle = title.Height;
            }
            var spans = new List<RichTextSpan>();
            void Add(string text, int paragraph, float size, string color, bool bold)
            {
                spans.Add(new RichTextSpan { Text = text, SpanOrder = spans.Count, ParagraphIndex = paragraph,
                    RunIndex = spans.Count(s => s.ParagraphIndex == paragraph),
                    FormatVersion = ImageColorChanger.Services.TextEditor.Models.RichTextDocumentV2.CurrentFormatVersion, FontFamily = config.FontFamily,
                    FontSize = size, FontColor = color, IsBold = bold ? 1 : 0 });
            }
            for (int i = 0; i < verses.Count; i++)
            {
                var v = verses[i]; int paragraph = inline ? 0 : i;
                if (inline && i > 0) Add(" ", paragraph, config.VerseStyle.FontSize, config.VerseStyle.ColorHex, config.VerseStyle.IsBold);
                Add(string.IsNullOrEmpty(v.DisplayVerseNumber) ? v.Verse.ToString() : v.DisplayVerseNumber, paragraph,
                    config.VerseNumberStyle.FontSize, config.VerseNumberStyle.ColorHex, config.VerseNumberStyle.IsBold);
                Add(" ", paragraph, config.VerseStyle.FontSize, config.VerseStyle.ColorHex, config.VerseStyle.IsBold);
                Add(v.Scripture ?? string.Empty, paragraph, config.VerseStyle.FontSize, config.VerseStyle.ColorHex, config.VerseStyle.IsBold);
            }
            if (inline) Add($" [{reference}]", 0, config.TitleStyle.FontSize, config.TitleStyle.ColorHex, config.TitleStyle.IsBold);
            string content = string.Join(Environment.NewLine, spans.GroupBy(s => s.ParagraphIndex).Select(p => string.Concat(p.Select(s => s.Text))));
            float baseSize = Math.Max(config.VerseStyle.FontSize, config.VerseNumberStyle.FontSize);
            if (inline) baseSize = Math.Max(baseSize, config.TitleStyle.FontSize);
            var bounds = measure(content, config.FontFamily, baseSize, config.VerseStyle.VerseSpacing, x, verseY,
                Math.Max(80, availableHeight - reserveTitle - (inline ? 0 : 20)));
            float scale = baseSize > 0 ? bounds.AppliedFontSize / baseSize : 1;
            foreach (var span in spans) span.FontSize = Math.Max(10, span.FontSize.GetValueOrDefault() * scale);
            var element = new TextElement { SlideId = slideId, Content = content, X = bounds.X, Y = bounds.Y, Width = bounds.Width,
                Height = bounds.Height, FontFamily = config.FontFamily, FontSize = Math.Max(10, config.VerseStyle.FontSize * scale),
                FontColor = config.VerseStyle.ColorHex, IsBold = config.VerseStyle.IsBold ? 1 : 0,
                LineSpacing = config.VerseStyle.VerseSpacing, RichTextSpans = spans };
            result.Add(element);
            if (config.Style == BibleTextInsertStyle.TitleAtBottom) result.Add(Title(y + element.Height + 20, reserveTitle));
            foreach (var e in result) e.ZIndex = ++maxZIndex;
            return result;
        }

        public async Task<BibleSlideInsertResult> InsertAsync(Func<CanvasDbContext> createContext, int projectId, int slideId, string expectedHash,
            Func<TextProject, Slide, string> hash, Action verify, Func<Slide, List<TextElement>> build, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(hash); ArgumentNullException.ThrowIfNull(verify);
            ct.ThrowIfCancellationRequested(); verify();
            using var db = createContext();
            using var tx = await db.Database.BeginTransactionAsync(ct);
            var project = await db.TextProjects.Include(p => p.Elements).ThenInclude(e => e.RichTextSpans)
                .Include(p => p.Slides).ThenInclude(s => s.Elements).ThenInclude(e => e.RichTextSpans)
                .SingleOrDefaultAsync(p => p.Id == projectId, ct) ?? throw new InvalidOperationException("项目不存在。");
            var slide = project.Slides.SingleOrDefault(s => s.Id == slideId) ?? throw new InvalidOperationException("页面不属于指定项目。");
            if (!string.Equals(expectedHash, hash(project, slide), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("页面已变化，请重新读取状态。");
            var added = build(slide);
            if (slide.Elements.Count + added.Count > 500 || slide.Elements.Sum(e => e.Content?.Length ?? 0) + added.Sum(e => e.Content?.Length ?? 0) > 50000) throw new ArgumentException("经文插入超过页面容量。");
            if (added.Count == 0 || added.Any(e => e.Id != 0 || e.SlideId != slideId))
                throw new InvalidOperationException("经文构造结果与固定目标页不一致。");
            foreach (var e in added) slide.Elements.Add(e);
            slide.ModifiedTime = DateTime.Now; project.ModifiedTime = DateTime.Now;
            verify(); await db.SaveChangesAsync(ct); verify(); ct.ThrowIfCancellationRequested();
            await tx.CommitAsync(ct);
            // Read persisted graph through a fresh context; a later read failure does not imply rollback.
            try
            {
            using var read = createContext();
            var saved = await read.TextProjects.AsNoTracking().Include(p => p.Elements).ThenInclude(e => e.RichTextSpans)
                .Include(p => p.Slides).ThenInclude(s => s.Elements).ThenInclude(e => e.RichTextSpans)
                .SingleAsync(p => p.Id == projectId, CancellationToken.None);
            var page = saved.Slides.Single(s => s.Id == slideId);
            bool verified = added.All(e => page.Elements.Any(a => a.Id == e.Id && a.Content == e.Content &&
                a.SlideId == slideId && a.X == e.X && a.Y == e.Y && a.Width == e.Width && a.Height == e.Height &&
                a.FontSize == e.FontSize && a.FontFamily == e.FontFamily && a.FontColor == e.FontColor &&
                a.IsBold == e.IsBold && a.LineSpacing == e.LineSpacing && a.ZIndex == e.ZIndex &&
                a.RichTextSpans.Count == e.RichTextSpans.Count && a.RichTextSpans.All(s => e.RichTextSpans.Any(t =>
                    t.Id == s.Id && t.Text == s.Text && t.SpanOrder == s.SpanOrder && t.ParagraphIndex == s.ParagraphIndex &&
                    t.RunIndex == s.RunIndex && t.FormatVersion == s.FormatVersion && t.FontFamily == s.FontFamily &&
                    t.FontSize == s.FontSize && t.FontColor == s.FontColor && t.IsBold == s.IsBold))));
            return new BibleSlideInsertResult { ProjectId = projectId, SlideId = slideId, Saved = true, Verified = verified,
                ElementIds = added.Select(e => e.Id).ToArray(), StateSha256 = hash(saved, page),
                ReadbackError = verified ? null : "持久化元素与提交内容不一致。" };
            }
            catch (Exception ex)
            {
                return new BibleSlideInsertResult { ProjectId = projectId, SlideId = slideId, Saved = true, Verified = false,
                    ReadbackError = ex.Message, ElementIds = added.Select(e => e.Id).ToArray() };
            }
        }
    }
}
