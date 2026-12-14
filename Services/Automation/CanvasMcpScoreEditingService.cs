using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using ImageColorChanger.Services.OnlineScores;
using SkiaSharp;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>Bound current-score drafts only; rendering and portable edits use the native score engine.</summary>
    public sealed class CanvasMcpScoreEditingService
    {
        private sealed record Draft(string Id, string BaseHash, string FileHash, StructuredScoreDocument Document, DateTime Created);
        private readonly Dictionary<string, Draft> drafts = new(StringComparer.Ordinal);

        public static string StateHash(StructuredScoreDocument document) => Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(document) + "|" + JsonSerializer.Serialize(document.EffectiveRenderStyle) +
                "|" + document.EffectiveRenderChords)));

        private static string FileHash(StructuredScoreDocument document) => !string.IsNullOrEmpty(document.OriginPath) &&
            File.Exists(document.OriginPath) ? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(document.OriginPath))) : null;

        private static StructuredScoreDocument Copy(StructuredScoreDocument source)
        {
            var copy = JsonSerializer.Deserialize<StructuredScoreDocument>(JsonSerializer.Serialize(source));
            copy.OriginPath = source.OriginPath; copy.ExpectedNotation = source.ExpectedNotation ?? source.Notation;
            copy.RenderStyleOverride = source.EffectiveRenderStyle.Clone(); copy.RenderChordsOverride = source.EffectiveRenderChords;
            return copy;
        }

        public static void CheckState(StructuredScoreDocument current, string expected)
        {
            if (!string.Equals(StateHash(current), expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("歌谱或排版设置已变化，请重新读取状态并预览，未覆盖。" );
        }

        private void Prune()
        {
            foreach (var key in drafts.Where(p => DateTime.UtcNow - p.Value.Created > TimeSpan.FromMinutes(30)).Select(p => p.Key).ToArray())
                drafts.Remove(key);
        }

        public StructuredScoreDocument GetDocument(StructuredScoreDocument current, string expected, string draftId = null)
        {
            CheckState(current, expected); Prune();
            if (string.IsNullOrEmpty(draftId)) return Copy(current);
            if (!drafts.TryGetValue(draftId, out var draft) || draft.BaseHash != StateHash(current) || draft.Document.Id != current.Id ||
                draft.FileHash != FileHash(current))
                throw new InvalidOperationException("草稿已过期或当前歌谱已变化，请重新预览。" );
            return Copy(draft.Document);
        }

        public CanvasMcpPreviewImage PreviewEdit(StructuredScoreDocument current, JsonElement arguments, CancellationToken ct)
        {
            var expected = CanvasMcpArguments.GetRequiredString(arguments, "expectedStateSha256");
            var document = GetDocument(current, expected, CanvasMcpArguments.GetOptionalString(arguments, "draftId"));
            bool geometryChanged = false;
            if (arguments.TryGetProperty("notation", out _))
            {
                document.Notation = CanvasMcpArguments.GetRequiredString(arguments, "notation");
                geometryChanged = document.Notation != current.Notation;
            }
            if (arguments.TryGetProperty("presetId", out _))
            {
                string preset = CanvasMcpArguments.GetRequiredString(arguments, "presetId");
                if (!StructuredScoreRenderStyle.Presets.Any(p => p.Id == preset)) throw new ArgumentException("请选择智能版、标准版或大字版。" );
                document.RenderStyle = StructuredScoreRenderStyle.CreatePreset(preset);
                document.RenderStyleOverride = document.RenderStyle; geometryChanged = true;
            }
            if (arguments.TryGetProperty("parameters", out var parameters))
            {
                if (parameters.ValueKind != JsonValueKind.Object) throw new ArgumentException("parameters 必须为对象。" );
                var style = document.EffectiveRenderStyle.Clone();
                var allowed = new HashSet<string>(new[] { "TitleSizePx", "LyricSizePx", "NoteSizePx", "HeaderTextSizePx",
                    "MarginLeftPx", "MarginRightPx", "MarginTopPx", "MarginBottomPx", "HeaderGapPx", "BandGapPx",
                    "LyricLineGapPx", "NoteLyricGapPx", "NoteColumnGapPx", "MaximumHorizontalExpansion" }, StringComparer.Ordinal);
                foreach (var property in parameters.EnumerateObject())
                {
                    if (!allowed.Contains(property.Name)) throw new ArgumentException("不支持的排版参数：" + property.Name);
                    float value = (float)CanvasMcpArguments.GetRequiredDouble(parameters, property.Name);
                    if (!float.IsFinite(value)) throw new ArgumentException("排版参数必须为有限数字。" );
                    typeof(StructuredScoreRenderSnapshot).GetProperty(property.Name).SetValue(style.Snapshot, value);
                }
                style.Validate(); document.RenderStyle = style; document.RenderStyleOverride = style; geometryChanged = true;
            }
            if (geometryChanged)
            {
                // Keep historical profiles, but never transplant portable coordinates into a new scene.
                if (document.CanvasEdits != null) document.CanvasEdits.Portable = null;
                ResetPagination(document);
            }
            if (arguments.TryGetProperty("automaticPagination", out var automatic))
            {
                if (automatic.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new ArgumentException("automaticPagination 必须为布尔值。" );
                if (automatic.GetBoolean()) ResetPagination(document);
                if (automatic.GetBoolean() && arguments.TryGetProperty("pageLines", out _)) throw new ArgumentException("自动分页不能同时指定手动数字。" );
            }
            if (arguments.TryGetProperty("pageLines", out var lines))
            {
                if (document.Layout == StructuredScoreLayout.LongPage) throw new ArgumentException("长页不使用分页数字。" );
                int[][] plan = JsonSerializer.Deserialize<int[][]>(lines.GetRawText());
                if (plan == null || plan.Length == 0 || plan.Length > 16 || plan.Any(p => p == null || p.Length == 0 || p.Length > 6000 || p.Any(n => n <= 0 || n > 6000)))
                    throw new ArgumentException("分页须为正整数的二维数组。" );
                if (document.Layout == StructuredScoreLayout.Combined && plan.Length != 1) throw new ArgumentException("合页只接受一组分页数字。" );
                if (document.CanvasEdits != null) document.CanvasEdits.Portable = null;
                var style = document.EffectiveRenderStyle;
                string bands = StructuredScoreLayoutRenderer.BandIdentity(document.Notation, document.Layout, ct, document.EffectiveRenderChords, style);
                string key = StructuredScoreDocument.ManualPaginationGeometryKey(bands, document.EffectiveRenderChords, style);
                if (document.Layout == StructuredScoreLayout.Paginated) { document.PageLines = plan; document.PageLinesManual = true; document.PageLinesGeometryKey = key; }
                else { document.CombinedPageLines = plan[0]; document.CombinedPageLinesManual = true; document.CombinedPageLinesGeometryKey = key; }
                document.Validate();
                string notice = StructuredScoreLayoutRenderer.ManualHeightNotice(document.Notation, document.Layout, plan, ct, document.EffectiveRenderChords, style);
                if (notice != null) throw new ArgumentException(notice);
            }
            return StorePreview(current, document, Page(arguments), ct);
        }

        private static void ResetPagination(StructuredScoreDocument document)
        {
            var key = document.PaginationGeometry(document.EffectiveRenderStyle);
            document.PageLines = null; document.PageLinesManual = false; document.PageLinesGeometryKey = key;
            document.CombinedPageLines = null; document.CombinedPageLinesManual = false; document.CombinedPageLinesGeometryKey = key;
        }

        private static int Page(JsonElement arguments) => arguments.TryGetProperty("page", out _) ? CanvasMcpArguments.GetRequiredInt32(arguments, "page") : 1;

        public object GetCanvas(StructuredScoreDocument current, JsonElement arguments, CancellationToken ct)
        {
            var expected = CanvasMcpArguments.GetRequiredString(arguments, "expectedStateSha256");
            var document = GetDocument(current, expected, CanvasMcpArguments.GetOptionalString(arguments, "draftId"));
            document.PreparePageLines(ct);
            var pages = document.CreateCanvas(SKColors.Black, ct);
            try
            {
                int page = Page(arguments); if (page < 1 || page > pages.Count) throw new ArgumentException("页码越界，从1开始。" );
                var scene = pages[page - 1];
                return new { id = document.Id, expectedStateSha256 = expected, draftId = CanvasMcpArguments.GetOptionalString(arguments, "draftId"),
                    page, pageCount = pages.Count, width = scene.Width, height = scene.Height, coordinateUnit = "page-pixel",
                    elements = scene.Elements.Select(e => { var edit = scene.GetEdit(e.Id); var b = e.Bounds(edit);
                        return new { id = e.Id, kind = e.Kind, label = e.Label, left = b.Left, top = b.Top, right = b.Right, bottom = b.Bottom, edit }; }).ToArray() };
            }
            finally { foreach (var p in pages) p.Dispose(); }
        }

        public CanvasMcpPreviewImage PreviewCanvas(StructuredScoreDocument current, JsonElement arguments, CancellationToken ct)
        {
            var expected = CanvasMcpArguments.GetRequiredString(arguments, "expectedStateSha256");
            var document = GetDocument(current, expected, CanvasMcpArguments.GetOptionalString(arguments, "draftId"));
            document.PreparePageLines(ct); document.CanvasEdits ??= new();
            if (arguments.TryGetProperty("pageGroups", out var grouping))
            {
                if (arguments.TryGetProperty("operations", out _)) throw new ArgumentException("合页分组与元素操作请分别预览。");
                if (grouping.ValueKind != JsonValueKind.Array) throw new ArgumentException("pageGroups 须为完整页面分组数组。");
                int[][] groups;
                try { groups = JsonSerializer.Deserialize<int[][]>(grouping.GetRawText()); }
                catch (JsonException) { throw new ArgumentException("pageGroups 须为整数页码的二维分组数组，如[[1,2],[3,4]]。"); }
                float minimum = arguments.TryGetProperty("minimumScale", out _) ? (float)CanvasMcpArguments.GetRequiredDouble(arguments, "minimumScale") : .9f;
                var original = document.CreateCanvas(SKColors.Black, ct);
                IReadOnlyList<StructuredScoreCanvasPage> arranged = null;
                try
                {
                    arranged = StructuredScoreCanvasPage.LayoutPages(original, groups, minimum, ct);
                    string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("canvas-layout|" +
                        document.CanvasProfileKey() + "|" + grouping.GetRawText() + "|" + minimum.ToString(System.Globalization.CultureInfo.InvariantCulture))));
                    document.CanvasEdits.CapturePortable(document, arranged, SKColors.White, ct);
                    document.CanvasEdits.Portable.ProfileKey = key;
                    document.CanvasEdits.Profiles[key] = new(StringComparer.Ordinal);
                    document.CanvasEdits.Validate();
                }
                finally { if (arranged != null) foreach (var p in arranged) p.Dispose(); foreach (var p in original) p.Dispose(); }
                return StorePreview(current, document, Page(arguments), ct);
            }
            if (!arguments.TryGetProperty("operations", out _)) throw new ArgumentException("请指定pageGroups或operations后再预览。");
            var pages = document.CreateCanvas(SKColors.Black, ct);
            try
            {
                var operations = arguments.GetProperty("operations");
                if (operations.ValueKind != JsonValueKind.Array || operations.GetArrayLength() is < 1 or > 100)
                    throw new ArgumentException("operations 须包含1～100组操作。" );
                // A pristine scene has no saved profile, so its initial page dictionaries are
                // detached. Bind the same owning draft profile, as the local canvas editor does,
                // before SetEdit; otherwise portable capture would lose these transformations.
                var profile = document.CanvasEdits.Profile(document.CanvasProfileKey());
                foreach (var page in pages) page.Rebind(profile);
                var all = pages.SelectMany(p => p.Elements.Select(e => (Page: p, Element: e))).ToDictionary(p => p.Element.Id, StringComparer.Ordinal);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var operation in operations.EnumerateArray())
                {
                    string[] ids = JsonSerializer.Deserialize<string[]>(operation.GetProperty("elementIds").GetRawText());
                    if (ids == null || ids.Length is < 1 or > 1000 || ids.Any(id => id == null || !all.ContainsKey(id) || !seen.Add(id)))
                        throw new ArgumentException("元素不存在、重复或数量超限，请重新读取画布。" );
                    float dx = (float)CanvasMcpArguments.GetRequiredDouble(operation, "dx"), dy = (float)CanvasMcpArguments.GetRequiredDouble(operation, "dy");
                    float scale = operation.TryGetProperty("scale", out _) ? (float)CanvasMcpArguments.GetRequiredDouble(operation, "scale") : 1;
                    if (!float.IsFinite(dx) || !float.IsFinite(dy) || !float.IsFinite(scale) || scale is < .1f or > 5)
                        throw new ArgumentException("位移须为有限数字，组缩放为10%～500%。" );
                    var members = ids.Select(id => all[id]).ToArray();
                    if (members.Select(m => m.Page.PageIndex).Distinct().Count() != 1) throw new ArgumentException("每组元素须在同一页。" );
                    var bounds = members.Select(m => m.Element.Bounds(m.Page.GetEdit(m.Element.Id))).ToArray();
                    float cx = (bounds.Min(b => b.Left) + bounds.Max(b => b.Right)) / 2, cy = (bounds.Min(b => b.Top) + bounds.Max(b => b.Bottom)) / 2;
                    foreach (var member in members)
                    {
                        var edit = member.Page.GetEdit(member.Element.Id);
                        if (edit.Deleted) throw new ArgumentException("不能移动已删除的元素。" );
                        var b = member.Element.Bounds(edit);
                        edit.OffsetX += dx + (b.MidX - cx) * (scale - 1); edit.OffsetY += dy + (b.MidY - cy) * (scale - 1); edit.Scale *= scale;
                        edit.Validate(); var moved = member.Element.Bounds(edit);
                        if (moved.Left < 0 || moved.Top < 0 || moved.Right > member.Page.Width || moved.Bottom > member.Page.Height)
                            throw new ArgumentException("调整后元素超出页面，未保存；请减小位移或缩放。" );
                        member.Page.SetEdit(member.Element.Id, edit);
                    }
                }
                document.CanvasEdits.CapturePortable(document, pages, SKColors.White, ct);
                document.CanvasEdits.UpdateChorusLinks(pages);
            }
            finally { foreach (var p in pages) p.Dispose(); }
            return StorePreview(current, document, Page(arguments), ct);
        }

        private CanvasMcpPreviewImage StorePreview(StructuredScoreDocument current, StructuredScoreDocument document, int page, CancellationToken ct)
        {
            string sourceHash = FileHash(current);
            document.Validate(); var paths = document.RenderWithColors(SKColors.Black, SKColors.White, ct);
            if (page < 1 || page > paths.Count) throw new ArgumentException("页码越界，从1开始。" );
            using var original = SKBitmap.Decode(paths[page - 1]) ?? throw new InvalidOperationException("预览无法读取。" );
            float ratio = Math.Min(1, 1600f / Math.Max(original.Width, original.Height));
            using var bitmap = new SKBitmap(Math.Max(1, (int)(original.Width * ratio)), Math.Max(1, (int)(original.Height * ratio)));
            using (var canvas = new SKCanvas(bitmap)) { canvas.Clear(SKColors.White); canvas.DrawBitmap(original, new SKRect(0, 0, bitmap.Width, bitmap.Height)); }
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            ct.ThrowIfCancellationRequested(); Prune();
            while (drafts.Count >= 4) drafts.Remove(drafts.OrderBy(p => p.Value.Created).First().Key);
            string id = Guid.NewGuid().ToString("N"), hash = StateHash(current);
            if (sourceHash != FileHash(current)) throw new InvalidOperationException("原文件在预览期间已变化，请重新读取。" );
            drafts[id] = new(id, hash, sourceHash, Copy(document), DateTime.UtcNow);
            return new CanvasMcpPreviewImage { Width = bitmap.Width, Height = bitmap.Height, Base64Png = Convert.ToBase64String(png.ToArray()),
                DraftId = id, Title = document.Title, Page = page, PageCount = paths.Count, Saved = false, ExpectedStateSha256 = hash,
                PaginationNotice = document.PaginationNotice };
        }

        public void Remove(string draftId) => drafts.Remove(draftId);
    }
}
