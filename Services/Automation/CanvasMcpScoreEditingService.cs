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
    /// <summary>Path-bound score drafts; rendering and portable edits use the native score engine.</summary>
    public sealed class CanvasMcpScoreEditingService
    {
        private sealed record Draft(string Id, string BaseHash, string FileHash, string Path, StructuredScoreDocument Document, DateTime Created);
        private readonly Dictionary<string, Draft> drafts = new(StringComparer.Ordinal);

        public static string StateHash(StructuredScoreDocument document) => Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(document) + "|" + JsonSerializer.Serialize(document.EffectiveRenderStyle) +
                "|" + document.EffectiveRenderChords + "|" + (document.OriginPath == null ? "" : Path.GetFullPath(document.OriginPath).ToUpperInvariant()))));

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
            CheckState(current, expected);
            if (string.IsNullOrEmpty(draftId)) return Copy(current);
            lock (drafts)
            {
                Prune();
                if (!drafts.TryGetValue(draftId, out var draft) || draft.BaseHash != StateHash(current) || draft.Document.Id != current.Id ||
                    !string.Equals(draft.Path, current.OriginPath, StringComparison.OrdinalIgnoreCase) || draft.FileHash != FileHash(current))
                    throw new InvalidOperationException("草稿已过期或目标文件已变化，请重新预览。" );
                return Copy(draft.Document);
            }
        }

        public CanvasMcpPreviewImage PreviewEdit(StructuredScoreDocument current, JsonElement arguments, CancellationToken ct)
        {
            var expected = CanvasMcpArguments.GetRequiredString(arguments, "expectedStateSha256");
            var document = GetDocument(current, expected, CanvasMcpArguments.GetOptionalString(arguments, "draftId"));
            bool geometryChanged = false;
            if (CanvasMcpArguments.GetOptionalBoolean(arguments, "useFolderRenderStyle", false))
            {
                if (arguments.TryGetProperty("presetId", out _) || arguments.TryGetProperty("parameters", out _))
                    throw new ArgumentException("恢复文件夹方案不能同时指定模板或参数。");
                document.UseEmbeddedRenderStyle = false; document.RenderStyleOverride = null;
                document.RenderStyle = document.EffectiveRenderStyle.Clone();
                document.RenderStyleOverride = document.RenderStyle; geometryChanged = true;
            }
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
                if (!string.IsNullOrWhiteSpace(CanvasMcpArguments.GetOptionalString(arguments, "path"))) document.UseEmbeddedRenderStyle = true;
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
                if (!string.IsNullOrWhiteSpace(CanvasMcpArguments.GetOptionalString(arguments, "path"))) document.UseEmbeddedRenderStyle = true;
            }
            if (geometryChanged)
            {
                // Template/parameter changes select their own frozen slot; other slots stay intact.
                // A changed notation hash naturally makes every prior snapshot inapplicable.
                ResetPagination(document);
            }
            if (arguments.TryGetProperty("automaticPagination", out var automatic))
            {
                if (automatic.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw new ArgumentException("automaticPagination 必须为布尔值。" );
                if (automatic.GetBoolean())
                {
                    document.CanvasEdits?.RemoveMatchingPortable(document);
                    ResetPagination(document);
                }
                if (automatic.GetBoolean() && arguments.TryGetProperty("pageLines", out _)) throw new ArgumentException("自动分页不能同时指定手动数字。" );
            }
            if (arguments.TryGetProperty("pageLines", out var lines))
            {
                if (document.Layout == StructuredScoreLayout.LongPage) throw new ArgumentException("长页不使用分页数字。" );
                int[][] plan = ReadPageLines(lines, ct);
                if (document.Layout == StructuredScoreLayout.Combined && plan.Length != 1) throw new ArgumentException("合页只接受一组分页数字。" );
                document.CanvasEdits?.RemoveMatchingPortable(document);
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

        private static int[][] ReadPageLines(JsonElement lines, CancellationToken ct)
        {
            const string example = "单节分成两页用 [[4,4]]，两节各一页用 [[4],[4]]；每个数字表示该页的完整谱行数。";
            ct.ThrowIfCancellationRequested();
            if (lines.ValueKind != JsonValueKind.Array)
                throw new ArgumentException("参数 pageLines 必须是二维数组。" + example);
            int sections = lines.GetArrayLength();
            if (sections is < 1 or > 16)
                throw new ArgumentException("参数 pageLines 必须包含1～16组分页数字。" + example);

            var plan = new int[sections][];
            int section = 0;
            foreach (var pages in lines.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                string path = $"pageLines[{section}]";
                if (pages.ValueKind != JsonValueKind.Array)
                    throw new ArgumentException($"参数 {path} 必须是数组，请保留外层分组。" + example);
                int count = pages.GetArrayLength();
                if (count is < 1 or > 6000)
                    throw new ArgumentException($"参数 {path} 必须包含1～6000个分页数字。");
                var row = new int[count];
                int page = 0;
                foreach (var number in pages.EnumerateArray())
                {
                    ct.ThrowIfCancellationRequested();
                    if (number.ValueKind != JsonValueKind.Number || !number.TryGetInt32(out int value) || value is < 1 or > 6000)
                        throw new ArgumentException($"参数 {path}[{page}] 必须是1～6000的整数，请使用JSON数字而非字符串。");
                    row[page++] = value;
                }
                plan[section++] = row;
            }
            return plan;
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
                document.CanvasEdits.UpdateChorusLinks(document, pages);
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
            ct.ThrowIfCancellationRequested();
            string id = Guid.NewGuid().ToString("N"), hash = StateHash(current);
            if (sourceHash != FileHash(current)) throw new InvalidOperationException("原文件在预览期间已变化，请重新读取。" );
            lock (drafts)
            {
                Prune();
                while (drafts.Count >= 32) drafts.Remove(drafts.OrderBy(p => p.Value.Created).First().Key);
                drafts[id] = new(id, hash, sourceHash, current.OriginPath, Copy(document), DateTime.UtcNow);
            }
            return new CanvasMcpPreviewImage { Width = bitmap.Width, Height = bitmap.Height, Base64Png = Convert.ToBase64String(png.ToArray()),
                DraftId = id, Title = document.Title, Page = page, PageCount = paths.Count, Saved = false, ExpectedStateSha256 = hash,
                PaginationNotice = document.PaginationNotice };
        }

        public void Remove(string draftId) { lock (drafts) drafts.Remove(draftId); }
    }

    public sealed record CanvasMcpScoreFile(int MediaId, int? FolderId, string Name, string Path);
    public sealed record CanvasMcpScoreSnapshot(CanvasMcpScoreFile File, StructuredScoreDocument Document, string FileSha256, string StateSha256);

    /// <summary>Only registered local score files. No navigation, projection or global configuration changes.</summary>
    public sealed class CanvasMcpScoreLibraryService
    {
        private sealed record UndoEntry(StructuredScoreDocument Document, string SavedHash, DateTime Created);
        private readonly Dictionary<string, UndoEntry> undo = new(StringComparer.OrdinalIgnoreCase);

        public static void EnsureWriteAllowed(string path, string displayedPath, string scoreAnchor, bool editorOpen, bool hasKeyframes)
        {
            if (string.Equals(path, displayedPath, StringComparison.OrdinalIgnoreCase) || string.Equals(path, scoreAnchor, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("目标正在主窗口或现场使用，未后台覆盖；请换到其他文件后再修改，或使用当前码谱工具。");
            if (hasKeyframes) throw new InvalidOperationException("目标已有关键帧，未改变谱文或排版坐标。");
            if (editorOpen) throw new InvalidOperationException("本地码谱编辑器正在使用，请先保存并关闭后再后台修改。");
        }

        public static bool IsCandidate(string path) => !string.IsNullOrWhiteSpace(path) &&
            (StructuredScoreDocument.IsScoreFile(path) || string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase));

        public static CanvasMcpScoreFile Resolve(IReadOnlyList<CanvasMcpScoreFile> catalog, string path)
        {
            string full = Path.GetFullPath(path);
            return catalog.FirstOrDefault(f => IsCandidate(f.Path) && string.Equals(Path.GetFullPath(f.Path), full, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("只能操作已导入的码谱文件，请先使用 list_structured_scores 查找。");
        }

        public CanvasMcpScoreSnapshot Read(IReadOnlyList<CanvasMcpScoreFile> catalog, string path)
        {
            var entry = Resolve(catalog, path);
            string hash = Hash(entry.Path);
            var document = StructuredScoreDocument.ReadFromFile(entry.Path) ?? throw new InvalidOperationException("该文件不包含结构化码谱。");
            if (hash != Hash(entry.Path)) throw new InvalidOperationException("读取期间文件已变化，请重试。");
            document.OriginPath = Path.GetFullPath(entry.Path);
            document.RenderStyleOverride = document.EffectiveRenderStyle.Clone();
            document.RenderChordsOverride = document.EffectiveRenderChords;
            return new(entry, document, hash, CanvasMcpScoreEditingService.StateHash(document));
        }

        private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

        public object State(CanvasMcpScoreSnapshot score, bool includeDocument = false) => new
        {
            id = score.Document.Id, title = score.Document.Title, path = Path.GetFullPath(score.File.Path),
            mediaId = score.File.MediaId, folderId = score.File.FolderId, background = true,
            notation = score.Document.Notation, notationSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(score.Document.Notation))),
            stateSha256 = score.StateSha256, fileSha256 = score.FileSha256, layout = score.Document.Layout.ToString(),
            page = score.Document.Page + 1, pageLines = score.Document.PageLines, pageLinesManual = score.Document.PageLinesManual,
            combinedPageLines = score.Document.CombinedPageLines, combinedPageLinesManual = score.Document.CombinedPageLinesManual,
            renderStyle = score.Document.EffectiveRenderStyle, useEmbeddedRenderStyle = score.Document.UseEmbeddedRenderStyle,
            renderChords = score.Document.EffectiveRenderChords, lyrics = score.Document.GetLyrics(),
            canvasProfiles = score.Document.CanvasEdits?.Profiles.Keys.ToArray(), presets = StructuredScoreRenderStyle.Presets,
            document = includeDocument ? score.Document : null
        };

        public object List(IReadOnlyList<CanvasMcpScoreFile> catalog, string query, int? folderId, int offset, int limit, bool includeData, CancellationToken ct)
        {
            if (offset < 0 || limit < 1 || limit > (includeData ? 20 : 100)) throw new ArgumentException("offset须非负；limit为1～100，含谱文时最多20。");
            var items = new List<object>(); var errors = new List<object>(); int total = 0, errorCount = 0;
            foreach (var entry in catalog.Where(f => IsCandidate(f.Path) && (!folderId.HasValue || f.FolderId == folderId))
                .GroupBy(f => Path.GetFullPath(f.Path), StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                .OrderBy(f => Path.GetFullPath(f.Path), StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (!StructuredScoreDocument.IsScoreFile(entry.Path) && StructuredScoreDocument.TryReadPng(entry.Path) == null) continue;
                    var score = Read(catalog, entry.Path);
                    if (!string.IsNullOrWhiteSpace(query) && !score.Document.Title.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                        !(entry.Name ?? "").Contains(query, StringComparison.OrdinalIgnoreCase) && !score.Document.Notation.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                    if (total++ < offset || items.Count >= limit) continue;
                    items.Add(includeData ? State(score) : new { id = score.Document.Id, title = score.Document.Title,
                        path = Path.GetFullPath(entry.Path), mediaId = entry.MediaId, folderId = entry.FolderId,
                        layout = score.Document.Layout.ToString(), fileSha256 = score.FileSha256 });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ScoreIntegrationException or InvalidOperationException)
                {
                    errorCount++; if (errors.Count < 100) errors.Add(new { path = entry.Path, error = ex.Message });
                }
            }
            return new { items, total, offset, limit, hasMore = offset + items.Count < total,
                nextOffset = offset + items.Count < total ? (int?)(offset + items.Count) : null, errorCount, errors };
        }

        public void Check(CanvasMcpScoreSnapshot score, string expectedStateSha256, string expectedFileSha256)
        {
            CanvasMcpScoreEditingService.CheckState(score.Document, expectedStateSha256);
            if (string.IsNullOrWhiteSpace(expectedFileSha256) || !string.Equals(expectedFileSha256, score.FileSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("文件已变化或缺少expectedFileSha256，请重新读取状态。");
        }

        public CanvasMcpScoreSnapshot Save(IReadOnlyList<CanvasMcpScoreFile> catalog, CanvasMcpScoreSnapshot original, StructuredScoreDocument modified, CancellationToken ct, Action beforeWrite = null)
            => SaveCore(catalog, original, modified, ct, true, beforeWrite);

        private CanvasMcpScoreSnapshot SaveCore(IReadOnlyList<CanvasMcpScoreFile> catalog, CanvasMcpScoreSnapshot original, StructuredScoreDocument modified, CancellationToken ct, bool rememberUndo, Action beforeWrite)
        {
            if (modified.Id != original.Document.Id || !string.Equals(modified.OriginPath, original.Document.OriginPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("草稿属于另一份文件，未保存。");
            var fresh = Read(catalog, original.File.Path); Check(fresh, original.StateSha256, original.FileSha256);
            modified.ExpectedNotation = original.Document.Notation;
            modified.Validate();
            if (modified.Layout == StructuredScoreLayout.Combined && original.Document.Layout != StructuredScoreLayout.Combined &&
                !modified.PrepareSinglePageCombinedAvailability(ct)) throw new InvalidOperationException("此谱无法在正常字号下完整合页，未保存。");
            var pages = modified.Render(ct);
            if (pages.Count == 0) throw new InvalidOperationException("未生成有效页面，原文件保留。");
            modified.Page = Math.Min(modified.Page, pages.Count - 1); ct.ThrowIfCancellationRequested();
            beforeWrite?.Invoke(); ct.ThrowIfCancellationRequested();
            if (StructuredScoreDocument.IsScoreFile(original.File.Path)) modified.SaveChecked(original.File.Path, original.FileSha256);
            else modified.WritePngChecked(pages[modified.Page], original.File.Path, ct, original.FileSha256);
            var saved = Read(catalog, original.File.Path);
            if (rememberUndo) lock (undo)
            {
                PruneUndo();
                while (undo.Count >= 32) undo.Remove(undo.OrderBy(e => e.Value.Created).First().Key);
                undo[Path.GetFullPath(original.File.Path)] = new(original.Document, saved.FileSha256, DateTime.UtcNow);
            }
            return saved;
        }

        private void PruneUndo()
        {
            foreach (var key in undo.Where(e => DateTime.UtcNow - e.Value.Created > TimeSpan.FromMinutes(30)).Select(e => e.Key).ToArray()) undo.Remove(key);
        }

        public CanvasMcpScoreSnapshot Undo(IReadOnlyList<CanvasMcpScoreFile> catalog, CanvasMcpScoreSnapshot current, CancellationToken ct, Action beforeWrite = null)
        {
            lock (undo)
            {
                PruneUndo(); string path = Path.GetFullPath(current.File.Path);
                if (!undo.TryGetValue(path, out var item) || item.SavedHash != current.FileSha256)
                    throw new InvalidOperationException("没有可撤销的后台修改，或文件已有后续编辑。");
                var restored = JsonSerializer.Deserialize<StructuredScoreDocument>(JsonSerializer.Serialize(item.Document));
                restored.OriginPath = path; restored.RenderStyleOverride = item.Document.EffectiveRenderStyle.Clone();
                restored.RenderChordsOverride = item.Document.EffectiveRenderChords;
                var result = SaveCore(catalog, current, restored, ct, false, beforeWrite); undo.Remove(path); return result;
            }
        }
    }
}
