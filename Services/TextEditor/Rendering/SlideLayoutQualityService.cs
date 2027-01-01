using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using ImageColorChanger.Database.Models;
using ImageColorChanger.UI.Controls;
using Size = System.Windows.Size;

namespace ImageColorChanger.Services.TextEditor.Rendering
{
    public sealed record SlideTextMeasurement(int ElementId, double RequiredHeight, double AvailableHeight,
        double ExtentWidth, double ViewportWidth, bool Overflow);
    public sealed record SlideLayoutIssue(string Code, int ElementId, int? OtherElementId, string Message);
    public sealed record SlideLayoutQuality(bool Passed, SlideTextMeasurement[] Text, SlideLayoutIssue[] Issues);

    /// <summary>Measures the native detached rich-text control, including padding, wrapping and inherited spans.</summary>
    public sealed class SlideLayoutQualityService
    {
        private readonly Func<TextElement, DraggableTextBox> _createBox;
        public SlideLayoutQualityService(Func<TextElement, DraggableTextBox> createBox = null)
            => _createBox = createBox ?? (element => new DraggableTextBox(element));

        public SlideTextMeasurement Measure(TextElement element)
        {
            if ((element.Content?.Length ?? 0) > 8192) throw new ArgumentException("单个文本框超过8192字测量预算，请拆分页面。");
            var clone = Clone(element);
            var box = _createBox(clone); box.Dispatcher.VerifyAccess();
            box.Measure(new Size(clone.Width, clone.Height));
            box.Arrange(new Rect(0, 0, clone.Width, clone.Height)); box.UpdateLayout();
            var text = box.RichTextBox;
            if (text == null) throw new InvalidOperationException("文字测量控件尚未就绪。");
            text.UpdateLayout();
            double height = text.ExtentHeight, viewport = text.ViewportHeight;
            double width = text.ExtentWidth, viewportWidth = text.ViewportWidth;
            if (!double.IsFinite(height) || !double.IsFinite(viewport) || viewport <= 0 ||
                !double.IsFinite(width) || !double.IsFinite(viewportWidth) || viewportWidth <= 0)
                throw new InvalidOperationException("实际文字布局测量未完成，请重新预览。");
            double required = Math.Max(1, clone.Height + height - viewport);
            bool overflow = height > viewport + 1 || width > viewportWidth + 1;
            return new(element.Id, required, clone.Height, width, viewportWidth, overflow);
        }

        public SlideLayoutQuality Analyze(Slide slide, double width, double height, CancellationToken ct = default)
        {
            var issues = new List<SlideLayoutIssue>(); var measurements = new List<SlideTextMeasurement>();
            if (!slide.Elements.Any(e => !string.IsNullOrWhiteSpace(e.Content)) && string.IsNullOrWhiteSpace(slide.BackgroundImagePath) &&
                (slide.SplitMode < 0 || string.IsNullOrWhiteSpace(slide.SplitRegionsData)))
                issues.Add(new("empty_slide", 0, null, "页面尚无文字或媒体内容，制作未完成。"));
            var ordinary = slide.Elements.Where(e => string.IsNullOrEmpty(e.ComponentType) && e.IsSymmetric == 0).ToArray();
            foreach (var element in ordinary)
            {
                ct.ThrowIfCancellationRequested();
                if (element.X < 0 || element.Y < 0 || element.Width < 1 || element.Height < 1 ||
                    element.X + element.Width > width + 1 || element.Y + element.Height > height + 1)
                { issues.Add(new("out_of_bounds", element.Id, null, "文本框超出实际画布。")); continue; }
                if (string.IsNullOrWhiteSpace(element.Content)) continue;
                if (element.Content.Length > 8192) { issues.Add(new("text_budget", element.Id, null, "单个文本框超过8192字，请拆页。")); continue; }
                var measured = Measure(element); measurements.Add(measured);
                if (measured.Overflow) issues.Add(new("text_overflow", element.Id, null, "文字超出文本框，存在裁切。"));
            }
            var visibleText = ordinary.Where(e => !string.IsNullOrWhiteSpace(e.Content)).ToArray();
            for (int i = 0; i < visibleText.Length; i++)
                foreach (var b in visibleText.Skip(i + 1))
                    if (HorizontalIntersection(visibleText[i], b) && visibleText[i].Y < b.Y + b.Height - 1 && b.Y < visibleText[i].Y + visibleText[i].Height - 1)
                        issues.Add(new("text_overlap", visibleText[i].Id, b.Id, "正文文本框相互遮盖。"));
            return new(issues.Count == 0, measurements.ToArray(), issues.ToArray());
        }

        public SlideLayoutQuality Fit(Slide slide, double width, double height, double minimumFontSize = 24, CancellationToken ct = default)
        {
            if (!double.IsFinite(minimumFontSize) || minimumFontSize < 12 || minimumFontSize > 72)
                throw new ArgumentException("minimumFontSize 为12–72。");
            var ordinary = slide.Elements.Where(e => string.IsNullOrEmpty(e.ComponentType) && e.IsSymmetric == 0 &&
                !e.SymmetricPairId.HasValue && !slide.Elements.Any(m => m.SymmetricPairId == e.Id) && !string.IsNullOrWhiteSpace(e.Content))
                .OrderBy(e => e.Y).ThenBy(e => e.X).ThenBy(e => e.ZIndex).ToArray();
            var positioned = new List<TextElement>();
            foreach (var element in ordinary)
            {
                ct.ThrowIfCancellationRequested();
                if (element.Content.Length > 8192) continue;
                double lastBottom = positioned.Where(p => HorizontalIntersection(p, element)).Select(p => p.Y + p.Height + 12).DefaultIfEmpty(0).Max();
                element.Y = Math.Max(element.Y, lastBottom);
                if (element.Y >= height - 1 || element.X < 0 || element.X + element.Width > width + 1) continue;
                // Grow into free page height; later intersecting text boxes are reflowed below this box.
                // Treating their old Y as a hard limit would preserve the very clipping we are repairing.
                double maxHeight = Math.Max(1, height - element.Y);
                element.Height = Math.Min(Math.Max(1, element.Height), maxHeight);
                var measured = Measure(element);
                if (measured.RequiredHeight + 2 > maxHeight)
                {
                    // A footer near the lower edge may need padding height, not smaller glyphs.
                    // Move it upward only into the clear space after preceding intersecting text.
                    element.Y = Math.Min(element.Y, Math.Max(lastBottom, height - measured.RequiredHeight - 2));
                    maxHeight = Math.Max(1, height - element.Y);
                }
                element.Height = Math.Min(maxHeight, Math.Max(element.Height, Math.Ceiling(measured.RequiredHeight + 2)));
                measured = Measure(element);
                for (int attempt = 0; measured.Overflow && attempt < 40; attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    double baseSize = element.FontSize;
                    var explicitSizes = element.RichTextSpans.Where(s => s.FontSize.HasValue).Select(s => (double)s.FontSize.Value).ToArray();
                    double smallest = explicitSizes.Append(baseSize).Min();
                    if (smallest <= minimumFontSize + .01) break;
                    double factor = Math.Max(minimumFontSize / smallest, .94);
                    element.FontSize = (float)(baseSize * factor);
                    foreach (var span in element.RichTextSpans.Where(s => s.FontSize.HasValue)) span.FontSize = (float)(span.FontSize.Value * factor);
                    measured = Measure(element);
                }
                positioned.Add(element);
            }
            return Analyze(slide, width, height, ct);
        }

        private static bool HorizontalIntersection(TextElement a, TextElement b) => a.X < b.X + b.Width - 1 && b.X < a.X + a.Width - 1;
        private static TextElement Clone(TextElement source)
        {
            var clone = new TextElement(); Copy(source, clone);
            foreach (var span in source.RichTextSpans ?? new List<RichTextSpan>()) { var copy = new RichTextSpan(); Copy(span, copy); clone.RichTextSpans.Add(copy); }
            return clone;
        }
        private static void Copy(object source, object target)
        {
            foreach (var p in source.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var type = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
                if (p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 && (type.IsValueType || type == typeof(string))) p.SetValue(target, p.GetValue(source));
            }
        }
    }
}
