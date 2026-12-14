using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using SkiaSharp;

namespace ImageColorChanger.Services.OnlineScores
{
    public sealed record StructuredScoreInkCollision(string FirstId, string FirstKind, string FirstLabel,
        string SecondId, string SecondKind, string SecondLabel, string Category, int Pixels,
        int Left, int Top, int Right, int Bottom);

    public sealed record StructuredScoreInkAudit(int Page, int Elements, int BoxCandidates, int RasterPairs,
        int BoxOnlyPairs, long RasterPixels, bool Complete, string LimitReason, double Milliseconds,
        IReadOnlyList<StructuredScoreInkCollision> Collisions);

    /// <summary>
    /// Opt-in diagnostic only: native canvas ink, not a second renderer or a layout mutation.
    /// Sparse box neighbors are verified by alpha masks at native page resolution. A measured
    /// overlap is evidence for review, not permission to change authored music or manual edits.
    /// </summary>
    public static class StructuredScoreInkAuditor
    {
        public const byte AlphaThreshold = 128;
        public const int MinimumOverlapPixels = 3;
        private const int MaximumElements = 12000, MaximumEdges = 20000;
        private const long MaximumRasterPixels = 16_000_000;

        private sealed record Item(StructuredScoreCanvasElement Element, StructuredScoreCanvasEdit Edit, SKRectI Bounds);
        private sealed record Mask(SKRectI Bounds, byte[] Alpha);

        private static string Category(string first, string second)
        {
            bool Glyph(string kind) => kind is "note" or "lyric" or "text" or "label" or "signature" or
                "accidental" or "octave" or "dot" or "grace" or "annotation";
            bool Line(string kind) => kind is "arc" or "bar" or "beams" or "line" or "bracket";
            if (Glyph(first) && Glyph(second)) return "glyph-glyph";
            if (Glyph(first) && Line(second) || Glyph(second) && Line(first)) return "glyph-line";
            // Line joins and nested arcs can intentionally overlap. Keep them out of the
            // exclusive-ink graph instead of labelling every music engraving join a bug.
            return null;
        }

        private static SKRectI Clip(SKRect bounds, int width, int height) => new(
            Math.Clamp((int)Math.Floor(bounds.Left), 0, width), Math.Clamp((int)Math.Floor(bounds.Top), 0, height),
            Math.Clamp((int)Math.Ceiling(bounds.Right), 0, width), Math.Clamp((int)Math.Ceiling(bounds.Bottom), 0, height));

        private static Mask Raster(Item item, CancellationToken ct)
        {
            var b = item.Bounds;
            using var bitmap = new SKBitmap(b.Width, b.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(bitmap))
            { canvas.Clear(SKColors.Transparent); canvas.Translate(-b.Left, -b.Top); item.Element.Draw(canvas, item.Edit); }
            var pixels = bitmap.Pixels; var alpha = new byte[pixels.Length];
            for (int i = 0; i < pixels.Length; i++)
            { if ((i & 4095) == 0) ct.ThrowIfCancellationRequested(); alpha[i] = pixels[i].Alpha; }
            return new(b, alpha);
        }

        public static StructuredScoreInkAudit Analyze(StructuredScoreCanvasPage page, CancellationToken ct)
        {
            if (page == null) throw new ArgumentNullException(nameof(page));
            ct.ThrowIfCancellationRequested(); var watch = Stopwatch.StartNew();
            var edges = new List<StructuredScoreInkCollision>();
            var masks = new Dictionary<string, Mask>(StringComparer.Ordinal);
            int boxCandidates = 0, rasterPairs = 0, boxOnly = 0; long rasterPixels = 0;
            string limit = null;
            if (page.Elements.Count > MaximumElements)
                return new(page.PageIndex + 1, page.Elements.Count, 0, 0, 0, 0, false, "element-budget", 0, edges.AsReadOnly());
            if (page.Elements.Select(e => e.Id).Distinct(StringComparer.Ordinal).Count() != page.Elements.Count)
                return new(page.PageIndex + 1, page.Elements.Count, 0, 0, 0, 0, false, "duplicate-element-id", 0, edges.AsReadOnly());
            foreach (var element in page.Elements)
            {
                var b = element.Bounds(page.GetEdit(element.Id));
                if (!float.IsFinite(b.Left) || !float.IsFinite(b.Top) || !float.IsFinite(b.Right) || !float.IsFinite(b.Bottom) ||
                    b.Right < b.Left || b.Bottom < b.Top)
                    return new(page.PageIndex + 1, page.Elements.Count, 0, 0, 0, 0, false, "invalid-element-bounds", 0, edges.AsReadOnly());
            }
            var items = page.Elements.Select(e => (Element: e, Edit: page.GetEdit(e.Id))).Where(i => !i.Edit.Deleted)
                .Select(i => new Item(i.Element, i.Edit, Clip(i.Element.Bounds(i.Edit), page.Width, page.Height)))
                .Where(i => i.Bounds.Width > 0 && i.Bounds.Height > 0).OrderBy(i => i.Bounds.Left)
                .ThenBy(i => i.Element.Id, StringComparer.Ordinal).ToArray();
            Mask GetMask(Item item)
            {
                if (masks.TryGetValue(item.Element.Id, out var cached)) return cached;
                long area = (long)item.Bounds.Width * item.Bounds.Height;
                if (area > MaximumRasterPixels - rasterPixels) { limit = "raster-pixel-budget"; return null; }
                var result = Raster(item, ct); rasterPixels += area; masks[item.Element.Id] = result; return result;
            }
            // A sweep over conservative boxes, not an all-page quadratic pixel comparison.
            var active = new List<Item>();
            foreach (var current in items)
            {
                ct.ThrowIfCancellationRequested();
                active.RemoveAll(i => i.Bounds.Right <= current.Bounds.Left);
                foreach (var previous in active)
                {
                    var a = previous.Bounds; var b = current.Bounds;
                    int left = Math.Max(a.Left, b.Left), right = Math.Min(a.Right, b.Right);
                    int top = Math.Max(a.Top, b.Top), bottom = Math.Min(a.Bottom, b.Bottom);
                    if (left >= right || top >= bottom) continue;
                    string category = Category(previous.Element.Kind, current.Element.Kind);
                    if (category == null) continue;
                    if (++boxCandidates > MaximumEdges) { limit = "neighbor-pair-budget"; break; }
                    var first = GetMask(previous); var second = GetMask(current);
                    if (first == null || second == null) break;
                    rasterPairs++; int pixels = 0;
                    int inkLeft = right, inkRight = left, inkTop = bottom, inkBottom = top;
                    for (int y = top; y < bottom; y++)
                    {
                        ct.ThrowIfCancellationRequested();
                        int firstRow = (y - a.Top) * a.Width, secondRow = (y - b.Top) * b.Width;
                        for (int x = left; x < right; x++)
                            if (first.Alpha[firstRow + x - a.Left] >= AlphaThreshold && second.Alpha[secondRow + x - b.Left] >= AlphaThreshold)
                            { pixels++; inkLeft = Math.Min(inkLeft, x); inkRight = Math.Max(inkRight, x + 1);
                                inkTop = Math.Min(inkTop, y); inkBottom = Math.Max(inkBottom, y + 1); }
                    }
                    if (pixels < MinimumOverlapPixels) { boxOnly++; continue; }
                    edges.Add(new(previous.Element.Id, previous.Element.Kind, previous.Element.Label,
                        current.Element.Id, current.Element.Kind, current.Element.Label, category, pixels,
                        inkLeft, inkTop, inkRight, inkBottom));
                }
                if (limit != null) break;
                active.Add(current);
            }
            watch.Stop();
            return new(page.PageIndex + 1, page.Elements.Count, boxCandidates, rasterPairs, boxOnly, rasterPixels,
                limit == null, limit, watch.Elapsed.TotalMilliseconds, edges.AsReadOnly());
        }
    }
}
