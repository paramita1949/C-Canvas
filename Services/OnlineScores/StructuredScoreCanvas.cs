using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Threading;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SkiaSharp;

namespace ImageColorChanger.Services.OnlineScores
{
    /// <summary>只保存人工变换；原谱和自动排版仍是初始位置的唯一来源。</summary>
    public sealed class StructuredScoreCanvasEdits
    {
        // 选择、删除不改变元素编号或自动几何；保留第一版 profile 身份以继承已有人工位置。
        internal const string GeometryRevision = "native-score-v2.44-canvas-elements";
        private const string EndingGeometryRevision = "native-score-v2.49-ending-clearance";
        private const string LowDotGeometryRevision = "native-score-v2.50-low-dot-alignment";
        private const string LyricPunctuationGeometryRevision = "native-score-v2.51-lyric-punctuation-origin";
        private const string ArcGeometryRevision = "native-score-v2.52-compact-slur-clearance";
        private const string MeasureGeometryRevision = "native-score-v2.53-corresponding-measure-alignment";
        private const string CompactGridGeometryRevision = "native-score-v2.55-medium-measure-grid";
        internal const string LongPageGeometryRevision = "native-score-longpage-v4-shared-performance";
        internal const string ControlStateLongPageGeometryRevision = "native-score-longpage-v3-control-state";
        internal const string ForwardLongPageGeometryRevision = "native-score-longpage-v2-forward-performance";
        internal const string SharedLongPageGeometryRevision = "native-score-longpage-v1-shared-source";
        public int SchemaVersion { get; set; } = 1;
        public Dictionary<string, Dictionary<string, StructuredScoreCanvasEdit>> Profiles { get; set; } = new(StringComparer.Ordinal);
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public StructuredScorePortableCanvas Portable { get; set; }
        /// <summary>非当前槽的便携画布，按模板、参数、版式及长页模式独立保留。</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, StructuredScorePortableCanvas> PresetPortableCanvases { get; set; }
        public StructuredScoreCanvasEdits Clone() => JsonSerializer.Deserialize<StructuredScoreCanvasEdits>(JsonSerializer.Serialize(this));
        internal StructuredScorePortableCanvas GetMatchingPortable(StructuredScoreDocument document, StructuredScoreRenderStyle style = null)
        {
            style ??= document.EffectiveRenderStyle;
            // Exact archived slots win over an old unscoped compatibility snapshot.
            if (Portable?.RenderStyleKey != null && Portable.Matches(document, style)) return Portable;
            var exact = PresetPortableCanvases?.Values.FirstOrDefault(p => p.RenderStyleKey != null && p.Matches(document, style));
            if (exact != null) return exact;
            if (Portable?.Matches(document, style) == true) return Portable;
            var stored = PresetPortableCanvases?.Values.FirstOrDefault(p => p.Matches(document, style));
            if (stored != null) return stored;
            if (document.Layout == StructuredScoreLayout.LongPage && LongPagePortableCanvases != null && LongPagePortableCanvases.TryGetValue(document.LongPageMode?.ToString() ?? "Legacy", out var legacy) &&
                legacy.Matches(document, style)) return legacy;
            return null;
        }
        private static string PortableSlot(StructuredScorePortableCanvas value) =>
            value.Layout + "/" + (value.Layout == StructuredScoreLayout.LongPage ? value.LongPageMode?.ToString() ?? "Legacy" : "Legacy") +
            "/" + value.PresetId + "/" + (value.RenderStyleKey ?? "Legacy");
        internal void BindLegacyOwners(StructuredScoreDocument document)
        {
            // Bind once before a draft changes RenderStyle, not to the newly selected preset.
            if (Portable != null) Portable.PresetId ??= Portable.OwningPreset(document);
            if (LongPagePortableCanvases != null)
                foreach (var stored in LongPagePortableCanvases.Values) stored.PresetId ??= stored.OwningPreset(document);
        }
        private void ArchivePortable(StructuredScoreDocument document)
        {
            if (Portable == null) return;
            var stored = Portable;
            if (stored.PresetId == null)
            {
                stored = JsonSerializer.Deserialize<StructuredScorePortableCanvas>(JsonSerializer.Serialize(stored));
                stored.PresetId = stored.OwningPreset(document);
            }
            PresetPortableCanvases = PresetPortableCanvases == null ? new(StringComparer.Ordinal) : new(PresetPortableCanvases, StringComparer.Ordinal);
            PresetPortableCanvases[PortableSlot(stored)] = stored;
        }
        internal void RemoveMatchingPortable(StructuredScoreDocument document)
        {
            var style = document.EffectiveRenderStyle;
            if (Portable?.Matches(document, style) == true) Portable = null;
            if (PresetPortableCanvases != null)
            {
                PresetPortableCanvases = PresetPortableCanvases.Where(p => !p.Value.Matches(document, style)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
                if (PresetPortableCanvases.Count == 0) PresetPortableCanvases = null;
            }
            if (LongPagePortableCanvases != null)
                LongPagePortableCanvases = LongPagePortableCanvases.Where(p => !p.Value.Matches(document, style)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        }
        /// <summary>各长页模式的便携外观分别保留；Legacy槽保留未显式选模式的旧谱。</summary>
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, StructuredScorePortableCanvas> LongPagePortableCanvases { get; set; }

        internal void SwitchLongPagePortable(StructuredScoreDocument document, StructuredScoreLongPageMode? before, StructuredScoreLongPageMode after)
        {
            string previous = before?.ToString() ?? "Legacy", next = after.ToString();
            if (previous == next) return;
            ArchivePortable(document);
            Portable = LongPagePortableCanvases != null && LongPagePortableCanvases.TryGetValue(next, out var stored) ? stored : null;
        }
        public void Validate()
        {
            if (SchemaVersion is not (1 or 2) || Profiles == null || Profiles.Count > 32)
                throw new ScoreIntegrationException("画布编辑版本或方案数量无效。");
            int total = 0;
            foreach (var profile in Profiles)
            {
                if (profile.Key.Length != 64 || profile.Value == null || (total += profile.Value.Count) > 12000)
                    throw new ScoreIntegrationException("画布编辑方案或元素数量无效。");
                foreach (var pair in profile.Value)
                {
                    if (string.IsNullOrWhiteSpace(pair.Key) || pair.Key.Length > 180 || pair.Value == null)
                        throw new ScoreIntegrationException("画布元素身份无效。");
                    pair.Value.Validate();
                }
            }
            Portable?.Validate();
            if (PresetPortableCanvases != null)
            {
                if (PresetPortableCanvases.Count > 32) throw new ScoreIntegrationException("便携画布方案数量过多，请减少保存的方案。");
                foreach (var pair in PresetPortableCanvases)
                {
                    if (pair.Value?.PresetId == null || pair.Key != PortableSlot(pair.Value))
                        throw new ScoreIntegrationException("便携画布与所属排版方案不一致。");
                    pair.Value.Validate();
                }
            }
            if (LongPagePortableCanvases != null)
            {
                if (LongPagePortableCanvases.Count > 3) throw new ScoreIntegrationException("长页便携方案数量无效。");
                foreach (var pair in LongPagePortableCanvases)
                {
                    if (pair.Key is not ("Legacy" or "Performance" or "SharedScore") || pair.Value == null ||
                        pair.Value.Layout != StructuredScoreLayout.LongPage ||
                        pair.Key != (pair.Value.LongPageMode?.ToString() ?? "Legacy"))
                        throw new ScoreIntegrationException("长页便携方案与显示方式不一致。");
                    pair.Value.Validate();
                }
            }
            if (JsonSerializer.SerializeToUtf8Bytes(this).Length > StructuredScorePortableCanvas.MaxBytes)
                throw new ScoreIntegrationException("画布编辑数据过大，请减少保存的方案。");
        }
        internal Dictionary<string, StructuredScoreCanvasEdit> Profile(string key)
        {
            if (!Profiles.TryGetValue(key, out var profile)) Profiles[key] = profile = new(StringComparer.Ordinal);
            return profile;
        }
        internal bool HasEdits(string key) => Profiles.TryGetValue(key, out var profile) && profile.Count > 0;
        internal static string Key(StructuredScoreDocument document, StructuredScoreRenderStyle style, bool? renderChords = null)
        {
            var portable = document.CanvasEdits?.GetMatchingPortable(document, style);
            if (portable != null) return portable.ProfileKey;
            object plan = document.Layout == StructuredScoreLayout.Paginated && document.PageLinesManual == true ? document.PageLines :
                document.Layout == StructuredScoreLayout.Combined && document.CombinedPageLinesManual == true ? document.CombinedPageLines : null;
            // Explicit modes own independent manual geometry; never reuse an old mode's edits.
            if (document.Layout == StructuredScoreLayout.LongPage && document.LongPageMode.HasValue)
                return GeometryKey(LongPageGeometryRevision + "|mode=" + document.LongPageMode.Value, document.Notation,
                    style, renderChords ?? document.EffectiveRenderChords, document.Layout, null);
            if (style?.IsAdaptive == true)
            {
                var adaptive = AdaptiveScoreLayoutPlanner.CreatePlan(document.Notation, document.Layout, CancellationToken.None, renderChords ?? document.EffectiveRenderChords, style);
                return GeometryKey(adaptive.AlgorithmVersion + "|" + adaptive.Identity, document.Notation, style, renderChords ?? document.EffectiveRenderChords, document.Layout, plan);
            }
            // Frozen/manual profiles retain their exact owning geometry; only affected automatic scenes
            // advance. The renderer selects the matching compatibility placement for old nonempty keys.
            string original = GeometryKey(GeometryRevision, document.Notation, style, renderChords ?? document.EffectiveRenderChords, document.Layout, plan);
            if (document.CanvasEdits?.HasEdits(original) == true) return original;
            bool endings = ExtendedScoreNotationRenderer.HasEndings(document.Notation);
            string previous = endings ? GeometryKey(EndingGeometryRevision, document.Notation, style, renderChords ?? document.EffectiveRenderChords, document.Layout, plan) : original;
            if (document.CanvasEdits?.HasEdits(previous) == true) return previous;
            string last = style?.Snapshot.CompactNoteLayout != true && ExtendedScoreNotationRenderer.HasLowDots(document.Notation)
                ? GeometryKey(LowDotGeometryRevision, document.Notation, style, renderChords ?? document.EffectiveRenderChords, document.Layout, plan) : previous;
            if (document.CanvasEdits?.HasEdits(last) == true) return last;
            string punctuation = ExtendedScoreNotationRenderer.HasTrailingLyricPunctuation(document.Notation)
                ? GeometryKey(LyricPunctuationGeometryRevision, document.Notation, style, renderChords ?? document.EffectiveRenderChords, document.Layout, plan) : last;
            if (document.CanvasEdits?.HasEdits(punctuation) == true) return punctuation;
            string arcs = ExtendedScoreNotationRenderer.HasArcs(document.Notation)
                ? GeometryKey(ArcGeometryRevision, document.Notation, style, renderChords ?? document.EffectiveRenderChords, document.Layout, plan) : punctuation;
            if (document.CanvasEdits?.HasEdits(arcs) == true) return arcs;
            string measures = GeometryKey(MeasureGeometryRevision, document.Notation, style, renderChords ?? document.EffectiveRenderChords, document.Layout, plan);
            if (document.CanvasEdits?.HasEdits(measures) == true) return measures;
            if (style?.BasePresetId == "medium-print-4x3-v1" && style.Snapshot.MaximumBandsPerPage > 5 && style.Snapshot.MaximumHorizontalExpansion > 0)
                return GeometryKey(CompactGridGeometryRevision, document.Notation, style, renderChords ?? document.EffectiveRenderChords, document.Layout, plan);
            if (document.Layout == StructuredScoreLayout.LongPage)
            {
                string shared = GeometryKey(SharedLongPageGeometryRevision, document.Notation, style, renderChords ?? document.EffectiveRenderChords, document.Layout, null);
                if (document.CanvasEdits?.HasEdits(shared) == true) return shared;
                string forward = GeometryKey(ForwardLongPageGeometryRevision, document.Notation, style, renderChords ?? document.EffectiveRenderChords, document.Layout, null);
                if (document.CanvasEdits?.HasEdits(forward) == true) return forward;
                string control = GeometryKey(ControlStateLongPageGeometryRevision, document.Notation, style, renderChords ?? document.EffectiveRenderChords, document.Layout, null);
                if (document.CanvasEdits?.HasEdits(control) == true) return control;
                return GeometryKey(LongPageGeometryRevision, document.Notation, style, renderChords ?? document.EffectiveRenderChords, document.Layout, null);
            }
            return style?.Snapshot.CompactNoteLayout == true && style.Snapshot.UniformNoteSpacing
                ? measures : arcs;
        }
        private static string GeometryKey(string revision, string source, StructuredScoreRenderStyle style, bool chords, StructuredScoreLayout layout, object plan)
        {
            string identity = "canvas-v1|" + revision + "|" + source + "|" +
                StructuredScoreRenderStyleResolver.GeometryKey(style) + "|" + chords + "|" + layout + "|" + JsonSerializer.Serialize(plan);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        }
        internal bool UsesLegacyEndingGeometry(string source, StructuredScoreRenderStyle style, bool chords, StructuredScoreLayout layout, object manualPlan, string key)
            => key != null && HasEdits(key) && ExtendedScoreNotationRenderer.HasEndings(source) &&
                key == GeometryKey(GeometryRevision, source, style, chords, layout, manualPlan);
        internal bool UsesLegacyLyricPunctuationGeometry(string source, StructuredScoreRenderStyle style, bool chords, StructuredScoreLayout layout, object manualPlan, string key)
            => key != null && HasEdits(key) && ExtendedScoreNotationRenderer.HasTrailingLyricPunctuation(source) &&
                (key == GeometryKey(GeometryRevision, source, style, chords, layout, manualPlan) ||
                 key == GeometryKey(EndingGeometryRevision, source, style, chords, layout, manualPlan) ||
                 key == GeometryKey(LowDotGeometryRevision, source, style, chords, layout, manualPlan));
        internal bool UsesLegacyLowDotGeometry(string source, StructuredScoreRenderStyle style, bool chords, StructuredScoreLayout layout, object manualPlan, string key)
            => key != null && HasEdits(key) && style?.Snapshot.CompactNoteLayout != true && ExtendedScoreNotationRenderer.HasLowDots(source) &&
                (key == GeometryKey(GeometryRevision, source, style, chords, layout, manualPlan) ||
                 key == GeometryKey(EndingGeometryRevision, source, style, chords, layout, manualPlan));
        internal bool UsesLegacyArcGeometry(string source, StructuredScoreRenderStyle style, bool chords, StructuredScoreLayout layout, object manualPlan, string key)
            => key != null && HasEdits(key) && ExtendedScoreNotationRenderer.HasArcs(source) &&
                new[] { GeometryRevision, EndingGeometryRevision, LowDotGeometryRevision, LyricPunctuationGeometryRevision }
                    .Any(revision => key == GeometryKey(revision, source, style, chords, layout, manualPlan));
        internal bool UsesLegacyMeasureGeometry(string source, StructuredScoreRenderStyle style, bool chords, StructuredScoreLayout layout, object manualPlan, string key)
            => key != null && HasEdits(key) && style?.Snapshot.CompactNoteLayout == true && style.Snapshot.UniformNoteSpacing &&
                key != GeometryKey(MeasureGeometryRevision, source, style, chords, layout, manualPlan) &&
                key != GeometryKey(CompactGridGeometryRevision, source, style, chords, layout, manualPlan);
        internal bool UsesLegacyCompactGridGeometry(string source, StructuredScoreRenderStyle style, bool chords, StructuredScoreLayout layout, object manualPlan, string key)
            => key != null && HasEdits(key) && style?.BasePresetId == "medium-print-4x3-v1" &&
                style.Snapshot.MaximumBandsPerPage > 5 && style.Snapshot.MaximumHorizontalExpansion > 0 &&
                key == GeometryKey(MeasureGeometryRevision, source, style, chords, layout, manualPlan);
        internal bool UsesLegacyLongPageGeometry(string source, StructuredScoreRenderStyle style, bool chords, string key)
            => key != null && HasEdits(key) && key != GeometryKey(LongPageGeometryRevision, source, style, chords, StructuredScoreLayout.LongPage, null) &&
                key != GeometryKey(LongPageGeometryRevision + "|mode=" + StructuredScoreLongPageMode.Performance, source, style, chords, StructuredScoreLayout.LongPage, null);
        internal bool UsesSharedLongPageGeometry(string source, StructuredScoreRenderStyle style, bool chords, string key)
            => key != null && HasEdits(key) && key == GeometryKey(SharedLongPageGeometryRevision, source, style, chords, StructuredScoreLayout.LongPage, null);
        internal bool UsesForwardLongPageGeometry(string source, StructuredScoreRenderStyle style, bool chords, string key)
            => key != null && HasEdits(key) && key == GeometryKey(ForwardLongPageGeometryRevision, source, style, chords, StructuredScoreLayout.LongPage, null);
        internal bool UsesControlStateLongPageGeometry(string source, StructuredScoreRenderStyle style, bool chords, string key)
            => key != null && HasEdits(key) && key == GeometryKey(ControlStateLongPageGeometryRevision, source, style, chords, StructuredScoreLayout.LongPage, null);
        public void CapturePortable(StructuredScoreDocument document, IReadOnlyList<StructuredScoreCanvasPage> pages, SKColor background, CancellationToken ct)
        {
            var profileKey = document.CanvasProfileKey();
            var portable = new StructuredScorePortableCanvas { NotationHash = StructuredScorePortableCanvas.Hash(document.Notation),
                Layout = document.Layout, LongPageMode = document.LongPageMode, ProfileKey = profileKey, Background = $"#{background.Red:X2}{background.Green:X2}{background.Blue:X2}",
                PresetId = document.EffectiveRenderStyle.BasePresetId, RenderStyleKey = StructuredScorePortableCanvas.StyleKey(document.EffectiveRenderStyle) };
            foreach (var page in pages)
            {
                ct.ThrowIfCancellationRequested();
                var stored = new StructuredScorePortablePage { Width = page.Width, Height = page.Height };
                foreach (var element in page.Elements)
                {
                    ct.ThrowIfCancellationRequested();
                    // Store pristine appearance, never bake a deletion or transform into its source image.
                    var b = element.OriginalBounds;
                    int left = (int)Math.Floor(b.Left), top = (int)Math.Floor(b.Top);
                    int width = Math.Max(1, (int)Math.Ceiling(b.Right) - left), height = Math.Max(1, (int)Math.Ceiling(b.Bottom) - top);
                    if ((long)width * height > 16_000_000) throw new ScoreIntegrationException("单个画布元素过大，未保存。");
                    using var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
                    using (var canvas = new SKCanvas(bitmap)) { canvas.Clear(SKColors.Transparent); canvas.Translate(-left, -top); element.Draw(canvas, null); }
                    using var image = SKImage.FromBitmap(bitmap); using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                    stored.Elements.Add(new() { Id = element.Id, Kind = element.Kind, Label = element.Label,
                        Left = left, Top = top, Width = width, Height = height,
                        Bounds = new[] { b.Left, b.Top, b.Right, b.Bottom }, Png = data.ToArray(), ChorusLink = element.ChorusLink });
                }
                portable.Pages.Add(stored);
            }
            portable.Validate();
            // Build and validate the complete replacement first; failure leaves the live draft untouched.
            var candidate = Clone(); candidate.ArchivePortable(document); candidate.SchemaVersion = 2; candidate.Portable = portable;
            candidate.PresetPortableCanvases?.Remove(PortableSlot(portable));
            if (candidate.PresetPortableCanvases?.Count == 0) candidate.PresetPortableCanvases = null;
            candidate.Validate();
            SchemaVersion = 2; Portable = portable; PresetPortableCanvases = candidate.PresetPortableCanvases;
        }
        internal void UpdateChorusLinks(StructuredScoreDocument document, IReadOnlyList<StructuredScoreCanvasPage> pages)
        {
            var portable = GetMatchingPortable(document);
            if (portable == null) return;
            var links = pages.SelectMany(p => p.Elements).ToDictionary(e => e.Id, e => e.ChorusLink, StringComparer.Ordinal);
            foreach (var element in portable.Pages.SelectMany(p => p.Elements))
                if (links.TryGetValue(element.Id, out var link)) element.ChorusLink = link;
        }
    }

    /// <summary>随谱携带的元素外观和固定页面几何。不依赖另一电脑的字体、配置、路径或渲染序号。</summary>
    public sealed class StructuredScorePortableCanvas
    {
        internal const int MaxBytes = 16 * 1024 * 1024;
        public int Version { get; set; } = 1;
        public string NotationHash { get; set; }
        public StructuredScoreLayout Layout { get; set; }
        public StructuredScoreLongPageMode? LongPageMode { get; set; }
        public string ProfileKey { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string PresetId { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string RenderStyleKey { get; set; }
        public string Background { get; set; }
        public List<StructuredScorePortablePage> Pages { get; set; } = new();
        internal static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        // Physical font fingerprints are deliberately excluded: frozen rasters remain portable.
        internal static string StyleKey(StructuredScoreRenderStyle style) => Hash(JsonSerializer.Serialize(style));
        internal string OwningPreset(StructuredScoreDocument document) => PresetId ??
            StructuredScoreRenderStyle.ForLayout(StructuredScoreRenderStyle.ForCurrentEngine(document.RenderStyle), Layout)?.BasePresetId ?? "adaptive-4x3-v1";
        internal bool Matches(StructuredScoreDocument document, StructuredScoreRenderStyle style = null)
        {
            if (Layout != document.Layout || NotationHash != Hash(document.Notation) ||
                Layout == StructuredScoreLayout.LongPage && LongPageMode != document.LongPageMode) return false;
            style ??= document.EffectiveRenderStyle;
            return OwningPreset(document) == style?.BasePresetId && (RenderStyleKey == null || RenderStyleKey == StyleKey(style));
        }
        public void Validate()
        {
            if (Version != 1 || NotationHash?.Length != 64 || ProfileKey?.Length != 64 || !Enum.IsDefined(Layout) || LongPageMode.HasValue && !Enum.IsDefined(LongPageMode.Value) || Pages == null || Pages.Count is < 1 or > 128)
                throw new ScoreIntegrationException("便携画布版本或页面身份无效。");
            StructuredScoreDocument.ParseTextColor(Background);
            if (PresetId != null) StructuredScoreRenderStyle.CreatePreset(PresetId).Validate();
            if (RenderStyleKey != null && (PresetId == null || RenderStyleKey.Length != 64 || !RenderStyleKey.All(Uri.IsHexDigit)))
                throw new ScoreIntegrationException("便携画布排版参数身份无效。");
            long pixels = 0, bytes = 0, elementPixels = 0; int count = 0;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var page in Pages)
            {
                if (page == null || page.Width is < 1 or > 32768 || page.Height is < 1 or > 32768 || (pixels += (long)page.Width * page.Height) > 128_000_000 || page.Elements == null)
                    throw new ScoreIntegrationException("便携画布页面尺寸或总像素过大。");
                foreach (var e in page.Elements)
                {
                    if (e == null || string.IsNullOrWhiteSpace(e.Id) || e.Id.Length > 180 || !ids.Add(e.Id) || ++count > 12000 ||
                        e.Kind?.Length > 64 || e.Label?.Length > 1000 || e.Width is < 1 or > 32768 || e.Height is < 1 or > 32768 || (long)e.Width * e.Height > 16_000_000 || (elementPixels += (long)e.Width * e.Height) > 64_000_000 ||
                        Math.Abs((long)e.Left) > 100000 || Math.Abs((long)e.Top) > 100000 || e.Bounds?.Length != 4 || e.Bounds.Any(v => !float.IsFinite(v) || Math.Abs(v) > 100000) ||
                        e.Bounds[2] <= e.Bounds[0] || e.Bounds[3] <= e.Bounds[1] || e.Png == null || e.Png.Length < 24 || (bytes += e.Png.Length) > MaxBytes * 3L / 4)
                        throw new ScoreIntegrationException("便携画布元素或图片数据无效。");
                    e.ChorusLink?.Validate();
                    // Read the header, not the decompressed image, while validating untrusted files.
                    using var data = SKData.CreateCopy(e.Png); using var codec = SKCodec.Create(data);
                    if (codec == null || codec.Info.Width != e.Width || codec.Info.Height != e.Height || codec.EncodedFormat != SKEncodedImageFormat.Png)
                        throw new ScoreIntegrationException("便携画布图片格式或尺寸不匹配。");
                }
            }
        }
        private sealed class RasterPart : IDisposable
        {
            internal string Id, Kind, Label;
            internal SKBitmap Bitmap;
            internal int Left, Top;
            internal SKRect Bounds;
            public void Dispose() => Bitmap?.Dispose();
        }
        // Old portable endings already contain frozen pixels. Partition those pixels, never
        // rerender using this computer's fonts or replace the saved layout.
        private static List<RasterPart> SplitFrozenEnding(StructuredScorePortableElement e, SKBitmap source)
        {
            var b = new SKRect(e.Bounds[0], e.Bounds[1], e.Bounds[2], e.Bounds[3]);
            float scale = b.Height / 49f, x1 = b.Left + 4 * scale - e.Left, x2 = b.Right - 4 * scale - e.Left;
            float y = b.Top + 4 * scale - e.Top, radius = Math.Max(1.5f, 2.2f * scale);
            var sourcePixels = source.Pixels;
            var masks = Enumerable.Range(0, 4).Select(_ => new SKColor[sourcePixels.Length]).ToArray();
            for (int py = 0; py < source.Height; py++) for (int px = 0; px < source.Width; px++)
            {
                int i = py * source.Width + px; var color = sourcePixels[i]; if (color.Alpha == 0) continue;
                int part = Math.Abs(py - y) <= radius && px >= x1 - radius && px <= x2 + radius ? 0 :
                    Math.Abs(px - x1) <= radius && py >= y - radius && py <= y + 24 * scale + radius ? 1 :
                    Math.Abs(px - x2) <= radius && py >= y - radius && py <= y + 24 * scale + radius ? 2 : 3;
                masks[part][i] = color;
            }
            var result = new List<RasterPart>();
            try
            {
                for (int part = 0; part < masks.Length; part++)
                {
                    var pixels = masks[part]; int left = source.Width, right = -1, top = source.Height, bottom = -1;
                    for (int py = 0; py < source.Height; py++) for (int px = 0; px < source.Width; px++)
                        if (pixels[py * source.Width + px].Alpha != 0) { left = Math.Min(left, px); right = Math.Max(right, px); top = Math.Min(top, py); bottom = Math.Max(bottom, py); }
                    if (right < left) continue;
                    var crop = new SKBitmap(right - left + 1, bottom - top + 1, SKColorType.Bgra8888, SKAlphaType.Premul);
                    var cropped = new SKColor[crop.Width * crop.Height];
                    for (int row = 0; row < crop.Height; row++) Array.Copy(pixels, (row + top) * source.Width + left, cropped, row * crop.Width, crop.Width);
                    crop.Pixels = cropped;
                    int pxLeft = e.Left + left, pxTop = e.Top + top;
                    result.Add(new RasterPart { Id = e.Id + (part == 3 ? ":text:legacy" : ":line:legacy" + part), Kind = part == 3 ? "text" : "line",
                        Label = part == 3 ? e.Label.StartsWith("反复框 ", StringComparison.Ordinal) ? e.Label[4..] : e.Label : "反复框" + (part == 0 ? "横线" : part == 1 ? "左竖线" : "右竖线"),
                        Bitmap = crop, Left = pxLeft, Top = pxTop, Bounds = new(pxLeft, pxTop, pxLeft + crop.Width, pxTop + crop.Height) });
                }
                return result;
            }
            catch { foreach (var part in result) part.Dispose(); throw; }
        }
        internal IReadOnlyList<StructuredScoreCanvasPage> Open(StructuredScoreCanvasEdits edits, CancellationToken ct,
            SKColor? displayTextColor = null, SKColor? displayLyricColor = null)
        {
            Validate(); var result = new List<StructuredScoreCanvasPage>();
            var profile = edits.Profiles.TryGetValue(ProfileKey, out var saved) ? saved.ToDictionary(p => p.Key, p => p.Value.Clone(), StringComparer.Ordinal) : new(StringComparer.Ordinal);
            try
            {
                foreach (var p in Pages)
                {
                    ct.ThrowIfCancellationRequested(); var page = new StructuredScoreCanvasPage(p.Width, p.Height); result.Add(page);
                    foreach (var e in p.Elements)
                    {
                        ct.ThrowIfCancellationRequested(); using var bitmap = SKBitmap.Decode(e.Png);
                        if (bitmap == null) throw new ScoreIntegrationException("便携画布元素图片损坏。");
                        using var displayPaint = CreateDisplayPaint(bitmap, e.Kind == "lyric" ? displayLyricColor ?? displayTextColor : displayTextColor);
                        if (e.Kind == "ending")
                        {
                            var parts = SplitFrozenEnding(e, bitmap);
                            try
                            {
                                var parent = new SKRect(e.Bounds[0], e.Bounds[1], e.Bounds[2], e.Bounds[3]);
                                foreach (var part in parts)
                                {
                                    if (!profile.ContainsKey(part.Id) && profile.TryGetValue(e.Id, out var before))
                                    { var value = before.Clone(); value.OffsetX += (part.Bounds.MidX - parent.MidX) * (value.Scale - 1);
                                      value.OffsetY += (part.Bounds.MidY - parent.MidY) * (value.Scale - 1); value.Validate(); profile[part.Id] = value; }
                                    using var recorder = new SKPictureRecorder(); recorder.BeginRecording(part.Bounds).DrawBitmap(part.Bitmap, part.Left, part.Top, displayPaint);
                                    page.Elements.Add(new() { Id = part.Id, Kind = part.Kind, Label = part.Label, Picture = recorder.EndRecording(),
                                        OriginalBounds = part.Bounds, OutputScale = 1, Clip = new(0, 0, p.Width, p.Height) });
                                }
                                profile.Remove(e.Id);
                            }
                            finally { foreach (var part in parts) part.Dispose(); }
                        }
                        else
                        {
                            using var recorder = new SKPictureRecorder(); var canvas = recorder.BeginRecording(new SKRect(e.Left, e.Top, e.Left + e.Width, e.Top + e.Height));
                            canvas.DrawBitmap(bitmap, e.Left, e.Top, displayPaint);
                            page.Elements.Add(new() { Id = e.Id, Kind = e.Kind, Label = e.Label, Picture = recorder.EndRecording(),
                                OriginalBounds = new(e.Bounds[0], e.Bounds[1], e.Bounds[2], e.Bounds[3]), OutputScale = 1, Clip = new(0, 0, p.Width, p.Height), ChorusLink = e.ChorusLink });
                        }
                    }
                    page.BindExisting(result.Count - 1, profile);
                }
                edits.Profiles[ProfileKey] = profile;
                return result;
            }
            catch { foreach (var p in result) p.Dispose(); throw; }
        }
        // MCP canvas previews capture black glyphs on transparent element rasters. Their
        // stored geometry stays frozen, but those default glyphs need the live display
        // palette on a transparent/black surface. Preserve already-colored artwork;
        // explicit profile colors are still applied later by element.Draw.
        private static SKPaint CreateDisplayPaint(SKBitmap bitmap, SKColor? color)
        {
            if (!color.HasValue || color.Value == SKColors.Black) return null;
            foreach (var pixel in bitmap.Pixels)
                if (pixel.Alpha != 0 && (pixel.Red != 0 || pixel.Green != 0 || pixel.Blue != 0)) return null;
            using var filter = SKColorFilter.CreateBlendMode(color.Value, SKBlendMode.SrcIn);
            return new SKPaint { ColorFilter = filter };
        }
        internal IReadOnlyList<string> Render(StructuredScoreCanvasEdits edits, string directory, bool transparent, CancellationToken ct,
            Action<IReadOnlyList<string>, int> pageReady, Action<IReadOnlyList<string>, int, SKBitmap> bitmapReady,
            SKColor? displayTextColor = null, SKColor? displayLyricColor = null)
        {
            Directory.CreateDirectory(directory); var pages = Open(edits, ct, displayTextColor, displayLyricColor);
            var paths = Enumerable.Range(0, pages.Count).Select(i => Path.Combine(directory, $"page-{i + 1:D3}.png")).ToArray();
            try
            {
                for (int i = 0; i < pages.Count; i++)
                {
                    ct.ThrowIfCancellationRequested(); var p = pages[i];
                    using var bitmap = new SKBitmap(p.Width, p.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                    using (var canvas = new SKCanvas(bitmap)) { canvas.Clear(transparent ? SKColors.Transparent : StructuredScoreDocument.ParseTextColor(Background)); p.Draw(canvas); }
                    if (i == 0) bitmapReady?.Invoke(paths, i, bitmap);
                    using var image = SKImage.FromBitmap(bitmap); using var data = image.Encode(SKEncodedImageFormat.Png, 100);
                    using (var file = File.Create(paths[i])) data.SaveTo(file);
                    pageReady?.Invoke(paths, i);
                }
                return paths;
            }
            finally { foreach (var p in pages) p.Dispose(); }
        }
    }
    public sealed class StructuredScorePortablePage
    {
        public int Width { get; set; }
        public int Height { get; set; }
        public List<StructuredScorePortableElement> Elements { get; set; } = new();
    }
    public sealed class StructuredScorePortableElement
    {
        public string Id { get; set; }
        public string Kind { get; set; }
        public string Label { get; set; }
        public int Left { get; set; }
        public int Top { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public float[] Bounds { get; set; }
        public byte[] Png { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public StructuredScoreChorusLink ChorusLink { get; set; }
    }

    /// <summary>Correspondence only within an exactly matching parsed chorus. No absolute page coordinates or edits.</summary>
    public sealed class StructuredScoreChorusLink
    {
        public string Group { get; init; }
        public string Occurrence { get; init; }
        public int Index { get; init; }
        internal void Validate()
        {
            if (Group?.Length != 64 || Group.Any(c => !Uri.IsHexDigit(c)) || string.IsNullOrEmpty(Occurrence) || Occurrence.Length > 100 || Index is < 0 or >= 12000)
                throw new ScoreIntegrationException("副歌元素对应身份无效。");
        }
        internal static string Fingerprint(IEnumerable<(string Kind, string Label, SKRect Bounds)> source, string scope)
        {
            var items = source.ToArray();
            float left = items.Min(e => e.Bounds.Left), top = items.Min(e => e.Bounds.Top);
            string Pixel(float v) => Math.Round(v, 1).ToString("F1", CultureInfo.InvariantCulture);
            string identity = scope + "|" + JsonSerializer.Serialize(items.Select(e => new[] { e.Kind, e.Label,
                Pixel(e.Bounds.Left - left), Pixel(e.Bounds.Top - top), Pixel(e.Bounds.Width), Pixel(e.Bounds.Height) }));
            return StructuredScorePortableCanvas.Hash(identity);
        }
        internal static void AttachLegacy(StructuredScoreDocument document, IReadOnlyList<StructuredScoreCanvasPage> pages, CancellationToken ct)
        {
            if (pages.Count < 2 || pages.SelectMany(p => p.Elements).Any(e => e.ChorusLink != null)) return;
            IReadOnlyList<StructuredScoreCanvasPage> native = null;
            try
            {
                // Generate correspondence, never replacement pixels. Require every saved source id,
                // kind and label to match before attaching anything to a frozen old canvas.
                var snapshot = document.RenderSnapshot(); snapshot.CanvasEdits = document.CanvasEdits.Clone();
                native = StructuredScoreLayoutRenderer.CreateCanvas(snapshot, SKColors.Yellow, ct);
                string SourceId(string id) => id[(id.IndexOf(':') + 1)..];
                var actual = pages.SelectMany(p => p.Elements).ToArray();
                var expected = native.SelectMany(p => p.Elements).ToArray();
                if (actual.Length != expected.Length || actual.Select(e => SourceId(e.Id)).Distinct().Count() != actual.Length) return;
                var byId = expected.GroupBy(e => SourceId(e.Id)).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single());
                if (actual.Any(e => !byId.TryGetValue(SourceId(e.Id), out var other) || other.Kind != e.Kind || other.Label != e.Label)) return;
                foreach (var occurrence in actual.Where(e => byId[SourceId(e.Id)].ChorusLink != null)
                    .GroupBy(e => byId[SourceId(e.Id)].ChorusLink.Occurrence))
                {
                    var items = occurrence.OrderBy(e => byId[SourceId(e.Id)].ChorusLink.Index).ToArray();
                    string group = Fingerprint(items.Select(e => (e.Kind, e.Label, e.OriginalBounds)), byId[SourceId(items[0].Id)].ChorusLink.Group);
                    foreach (var item in items)
                    { var link = byId[SourceId(item.Id)].ChorusLink; item.ChorusLink = new() { Group = group, Occurrence = link.Occurrence, Index = link.Index }; }
                }
            }
            catch (ScoreIntegrationException) { /* Ambiguous legacy geometry remains page-local, never guessed. */ }
            finally { if (native != null) foreach (var page in native) page.Dispose(); }
        }
    }

    public sealed class StructuredScoreCanvasEdit
    {
        public float OffsetX { get; set; }
        public float OffsetY { get; set; }
        public float Scale { get; set; } = 1;
        public string Color { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool Deleted { get; set; }
        public StructuredScoreCanvasEdit Clone() => (StructuredScoreCanvasEdit)MemberwiseClone();
        public void Validate()
        {
            if (!float.IsFinite(OffsetX) || !float.IsFinite(OffsetY) || Math.Abs(OffsetX) > 50000 || Math.Abs(OffsetY) > 50000 ||
                !float.IsFinite(Scale) || Scale < .1f || Scale > 5)
                throw new ScoreIntegrationException("画布位置必须为有效数值，缩放范围为10%～500%。");
            if (Color != null) StructuredScoreDocument.ParseTextColor(Color);
        }
    }

    internal sealed class ScoreCanvasRecording : IDisposable
    {
        internal string Id, Kind, Label;
        internal SKRect Bounds;
        internal float AnchorY;
        internal SKPicture Picture;
        internal List<ScoreCanvasRecording> Children;
        internal StructuredScoreChorusLink ChorusLink;
        public void Dispose() { Picture?.Dispose(); if (Children != null) foreach (var child in Children) child.Dispose(); }

        internal static void Draw(SKCanvas canvas, List<ScoreCanvasRecording> elements, string kind, string label, SKRect bounds, float anchorY, Action<SKCanvas> draw, bool inheritTransform = false)
        {
            if (elements == null) { draw(canvas); return; }
            using var recorder = new SKPictureRecorder();
            // 录制边界只作剔除提示；选择框允许保守扩大，不从位图反推结构。
            var child = recorder.BeginRecording(new SKRect(-10000, Math.Min(-10000, bounds.Top - 10000), 10000, Math.Max(100000, bounds.Bottom + 10000)));
            var matrix = inheritTransform ? canvas.TotalMatrix : SKMatrix.Identity; child.SetMatrix(matrix);
            draw(child);
            var picture = recorder.EndRecording();
            elements.Add(new ScoreCanvasRecording { Id = kind + ":" + elements.Count.ToString(CultureInfo.InvariantCulture), Kind = kind,
                Label = label, Bounds = matrix.MapRect(bounds), AnchorY = anchorY, Picture = picture });
            if (inheritTransform) { canvas.Save(); canvas.ResetMatrix(); canvas.DrawPicture(picture); canvas.Restore(); }
            else canvas.DrawPicture(picture);
        }
        internal static void Split(SKCanvas canvas, List<ScoreCanvasRecording> elements, string kind, string label, SKRect bounds, float anchorY, Action<SKCanvas, List<ScoreCanvasRecording>> draw, bool inheritTransform = false)
        {
            if (elements == null) { draw(canvas, null); return; }
            var children = new List<ScoreCanvasRecording>();
            try { Draw(canvas, elements, kind, label, bounds, anchorY, target => draw(target, children), inheritTransform); elements[^1].Children = children; }
            catch { foreach (var child in children) child.Dispose(); throw; }
        }
    }

    public sealed class StructuredScoreCanvasElement : IDisposable
    {
        public string Id { get; internal set; }
        public string Kind { get; internal set; }
        public string Label { get; internal set; }
        public StructuredScoreChorusLink ChorusLink { get; internal set; }
        public SKRect OriginalBounds { get; internal set; }
        internal SKRect Clip;
        internal SKPicture Picture;
        internal float X, Y, OutputScale;
        // Native row ownership for explicit canvas layout only; not inferred from IDs or pixels.
        internal float LayoutAnchorY = float.NaN;
        internal bool LayoutHeader;
        internal List<(string Id, SKRect Bounds)> LegacyParents;
        public void Dispose() => Picture?.Dispose();
        public SKRect Bounds(StructuredScoreCanvasEdit edit)
        {
            edit ??= new();
            float cx = OriginalBounds.MidX + edit.OffsetX, cy = OriginalBounds.MidY + edit.OffsetY;
            float w = OriginalBounds.Width * edit.Scale / 2, h = OriginalBounds.Height * edit.Scale / 2;
            return new(cx - w, cy - h, cx + w, cy + h);
        }
        internal void Draw(SKCanvas canvas, StructuredScoreCanvasEdit edit)
        {
            if (edit?.Deleted == true) return;
            canvas.Save();
            if (edit == null || edit.OffsetX == 0 && edit.OffsetY == 0 && edit.Scale == 1) canvas.ClipRect(Clip);
            else
            {
                canvas.Translate(edit.OffsetX + OriginalBounds.MidX, edit.OffsetY + OriginalBounds.MidY);
                canvas.Scale(edit.Scale);
                canvas.Translate(-OriginalBounds.MidX, -OriginalBounds.MidY);
            }
            bool layer = edit?.Color != null;
            using var filter = layer ? SKColorFilter.CreateBlendMode(StructuredScoreDocument.ParseTextColor(edit.Color), SKBlendMode.SrcIn) : null;
            using var paint = layer ? new SKPaint { ColorFilter = filter } : null;
            if (layer) canvas.SaveLayer(paint);
            canvas.Translate(X, Y); canvas.Scale(OutputScale); canvas.DrawPicture(Picture);
            if (layer) canvas.Restore();
            canvas.Restore();
        }
    }

    /// <summary>一个页面的最终对象集合。场景拥有图片，UI 及正式输出调用同一 Draw。</summary>
    public sealed class StructuredScoreCanvasPage : IDisposable
    {
        public int Width { get; }
        public int Height { get; }
        public int PageIndex { get; private set; }
        public List<StructuredScoreCanvasElement> Elements { get; } = new();
        private Dictionary<string, StructuredScoreCanvasEdit> edits = new(StringComparer.Ordinal);
        private HashSet<string> elementIds;
        internal int Revision { get; private set; }
        private void IndexElements() => elementIds = Elements.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        internal bool ContainsElement(string id)
        { if (elementIds == null || elementIds.Count != Elements.Count) IndexElements(); return elementIds.Contains(id); }
        internal StructuredScoreCanvasPage(int width, int height) { Width = width; Height = height; }
        internal void Bind(int pageIndex, Dictionary<string, StructuredScoreCanvasEdit> profile)
        {
            PageIndex = pageIndex; edits = profile ?? new(StringComparer.Ordinal);
            foreach (var element in Elements)
            {
                string prefix = "p" + pageIndex.ToString(CultureInfo.InvariantCulture) + ":";
                element.Id = prefix + element.Id;
                if (element.LegacyParents != null)
                {
                    element.LegacyParents = element.LegacyParents.Select(p => (prefix + p.Id, p.Bounds)).ToList();
                    if (!edits.ContainsKey(element.Id))
                    {
                        foreach (var parent in element.LegacyParents)
                        {
                            if (!edits.TryGetValue(parent.Id, out var previous)) continue;
                            var value = previous.Clone(); value.OffsetX += (element.OriginalBounds.MidX - parent.Bounds.MidX) * (value.Scale - 1);
                            value.OffsetY += (element.OriginalBounds.MidY - parent.Bounds.MidY) * (value.Scale - 1); edits[element.Id] = value; break;
                        }
                    }
                }
            }
            foreach (var id in Elements.SelectMany(e => e.LegacyParents ?? new()).Select(p => p.Id).Distinct().ToArray()) edits.Remove(id);
            IndexElements(); Revision++;
        }
        internal void BindExisting(int page, Dictionary<string, StructuredScoreCanvasEdit> profile) { PageIndex = page; edits = profile; IndexElements(); Revision++; }
        internal void Rebind(Dictionary<string, StructuredScoreCanvasEdit> profile) { edits = profile; Revision++; }
        private sealed class LayoutRow
        {
            internal StructuredScoreCanvasPage Page;
            internal List<StructuredScoreCanvasElement> Items;
            internal SKRect Ink;
        }
        internal static IReadOnlyList<StructuredScoreCanvasPage> LayoutPages(
            IReadOnlyList<StructuredScoreCanvasPage> source, int[][] pageGroups, float minimumScale, CancellationToken ct)
        {
            if (source == null || source.Count == 0 || pageGroups == null || pageGroups.Length == 0 ||
                pageGroups.Any(g => g == null || g.Length is < 1 or > 4) ||
                !pageGroups.SelectMany(g => g).SequenceEqual(Enumerable.Range(1, source.Count)) ||
                !float.IsFinite(minimumScale) || minimumScale is < .85f or > 1)
                throw new ScoreIntegrationException("画布合页须按原顺序完整分组，每组1～4页，最小比例85%～100%。");
            ct.ThrowIfCancellationRequested();
            if (source.Any(p => p.Elements.Any(e => !float.IsFinite(e.LayoutAnchorY))))
                throw new ScoreIntegrationException("已保存画布没有原生谱行归属，请保留原布局，使用框选调整；未自动合页。");
            var output = new List<StructuredScoreCanvasPage>();
            try
            {
                foreach (var group in pageGroups)
                {
                    ct.ThrowIfCancellationRequested();
                    var first = source[group[0] - 1];
                    if (group.Any(i => source[i - 1].Width != first.Width || source[i - 1].Height != first.Height))
                        throw new ScoreIntegrationException("不同尺寸的画布不能合页。");
                    var rows = new List<LayoutRow>();
                    var header = first.Elements.Where(e => e.LayoutHeader).ToList();
                    var headerInk = LayoutInk(first, header, ct);
                    string HeaderIdentity(StructuredScoreCanvasPage p) => string.Join("|", p.Elements.Where(e => e.LayoutHeader)
                        .Select(e => e.Kind + ":" + e.Label + ":" + e.OriginalBounds + ":" + JsonSerializer.Serialize(p.GetEdit(e.Id))));
                    string identity = HeaderIdentity(first);
                    foreach (int number in group)
                    {
                        var page = source[number - 1];
                        bool repeatHeader = HeaderIdentity(page) == identity;
                        foreach (var anchor in page.Elements.Where(e => !e.LayoutHeader || number != group[0] && !repeatHeader)
                            .Where(e => !page.GetEdit(e.Id).Deleted).GroupBy(e => e.LayoutAnchorY).OrderBy(g => g.Key))
                        {
                            var items = anchor.ToList(); var ink = LayoutInk(page, items, ct);
                            // Blank recorded objects are retained with their owning group.
                            var preceding = rows.LastOrDefault();
                            if (preceding != null && ReferenceEquals(preceding.Page, page) && ink.Top <= preceding.Ink.Bottom)
                            {
                                preceding.Items.AddRange(items);
                                preceding.Ink = SKRect.Union(preceding.Ink, ink);
                            }
                            else rows.Add(new() { Page = page, Items = items, Ink = ink });
                        }
                    }
                    const float margin = 18, gap = 8;
                    float top = Math.Max(margin, headerInk.Bottom + gap);
                    float natural = rows.Sum(r => r.Ink.Height) + Math.Max(0, rows.Count - 1) * gap;
                    float scale = natural <= 0 ? 1 : Math.Min(1, (first.Height - margin - top) / natural);
                    if (scale < minimumScale)
                        throw new ScoreIntegrationException($"第{group[0]}～{group[^1]}页合并需缩至{scale:P0}，低于允许的{minimumScale:P0}；请减少每组页数或保留分页，未保存。");
                    var target = new StructuredScoreCanvasPage(first.Width, first.Height); output.Add(target);
                    foreach (var element in header) LayoutCopy(first, element, target, 1, 0, 0);
                    float y = top;
                    foreach (var row in rows)
                    {
                        float dx = first.Width * (1 - scale) / 2, dy = y - row.Ink.Top * scale;
                        foreach (var element in row.Items) LayoutCopy(row.Page, element, target, scale, dx, dy);
                        y += (row.Ink.Height + gap) * scale;
                    }
                    target.BindExisting(output.Count - 1, new(StringComparer.Ordinal));
                    var audit = StructuredScoreInkAuditor.Analyze(target, ct);
                    if (!audit.Complete || audit.Collisions.Count > 0)
                        throw new ScoreIntegrationException("画布布局仍有墨迹接触或检查不完整，请保留分页或手动调整；未保存。");
                }
                return output;
            }
            catch { foreach (var page in output) page.Dispose(); throw; }
        }
        private static SKRect LayoutInk(StructuredScoreCanvasPage page, List<StructuredScoreCanvasElement> items, CancellationToken ct)
        {
            if (items.Count == 0) return new(0, 0, 0, 0);
            using var bitmap = new SKBitmap(page.Width, page.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(bitmap))
            { canvas.Clear(SKColors.Transparent); foreach (var element in items) element.Draw(canvas, page.GetEdit(element.Id)); }
            var pixels = bitmap.Pixels; int left = page.Width, top = page.Height, right = -1, bottom = -1;
            for (int y = 0; y < page.Height; y++)
            {
                if ((y & 31) == 0) ct.ThrowIfCancellationRequested();
                for (int x = 0; x < page.Width; x++) if (pixels[y * page.Width + x].Alpha > 0)
                { left = Math.Min(left, x); right = Math.Max(right, x); top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
            }
            return right < left ? new(0, 0, 0, 0) : new(left, top, right + 1, bottom + 1);
        }
        private static void LayoutCopy(StructuredScoreCanvasPage source, StructuredScoreCanvasElement element,
            StructuredScoreCanvasPage target, float scale, float dx, float dy)
        {
            using var recorder = new SKPictureRecorder();
            var canvas = recorder.BeginRecording(new SKRect(0, 0, source.Width, source.Height));
            element.Draw(canvas, source.GetEdit(element.Id));
            // Keep the exact selected appearance. Existing page/element IDs remain
            // unique even after pages are grouped; old profiles are not overwritten.
            var b = element.Bounds(source.GetEdit(element.Id));
            target.Elements.Add(new() { Id = element.Id, Kind = element.Kind, Label = element.Label,
                ChorusLink = element.ChorusLink, OriginalBounds = new(b.Left * scale + dx, b.Top * scale + dy,
                    b.Right * scale + dx, b.Bottom * scale + dy), Picture = recorder.EndRecording(),
                X = dx, Y = dy, OutputScale = scale, Clip = new(0, 0, target.Width, target.Height),
                LayoutAnchorY = element.LayoutAnchorY * scale + dy, LayoutHeader = element.LayoutHeader });
        }
        public StructuredScoreCanvasEdit GetEdit(string id) => edits.TryGetValue(id, out var value) ? value.Clone() : new();
        public void SetEdit(string id, StructuredScoreCanvasEdit value)
        {
            if (!ContainsElement(id)) throw new ScoreIntegrationException("画布元素已变化，请重新打开。");
            if (value == null) { if (edits.Remove(id)) Revision++; return; }
            value.Validate();
            if (!value.Deleted && value.OffsetX == 0 && value.OffsetY == 0 && value.Scale == 1 && value.Color == null) edits.Remove(id);
            else edits[id] = value.Clone();
            Revision++;
        }
        private sealed class VerticalBand
        {
            internal float Top, Bottom;
            // A conservative slur selection box must not bridge a caption into the notes below.
            internal float ContentBottom = float.NegativeInfinity;
            internal readonly List<StructuredScoreCanvasElement> Items = new();
        }
        /// <summary>Collapse cleared bands, including a complete caption beside retained slurs.
        /// Use current geometry and retain all shifts as ordinary portable edit offsets.</summary>
        internal Dictionary<string, StructuredScoreCanvasEdit> PlanDeletion(IEnumerable<string> ids)
            => PlanLayoutChange(ids.Where(ContainsElement).Distinct(StringComparer.Ordinal).ToDictionary(id => id, id =>
            { var value = GetEdit(id); value.Deleted = true; return value; }, StringComparer.Ordinal), false);
        internal Dictionary<string, StructuredScoreCanvasEdit> PlanRelocation(Dictionary<string, StructuredScoreCanvasEdit> values)
            => PlanLayoutChange(values, true);
        private Dictionary<string, StructuredScoreCanvasEdit> PlanLayoutChange(Dictionary<string, StructuredScoreCanvasEdit> values, bool relocation)
        {
            var visible = Elements.Where(e => !GetEdit(e.Id).Deleted)
                .Select(e => (Element: e, Bounds: e.Bounds(GetEdit(e.Id)))).OrderBy(e => e.Bounds.Top).ToArray();
            var result = values.Where(p => ContainsElement(p.Key) && !GetEdit(p.Key).Deleted)
                .ToDictionary(p => p.Key, p => p.Value.Clone(), StringComparer.Ordinal);
            var bands = new List<VerticalBand>();
            foreach (var item in visible)
            {
                var band = bands.LastOrDefault();
                if (band == null || item.Bounds.Top > (float.IsFinite(band.ContentBottom) ? band.ContentBottom : band.Bottom) + 2)
                { band = new VerticalBand { Top = item.Bounds.Top, Bottom = item.Bounds.Bottom }; bands.Add(band); }
                band.Bottom = Math.Max(band.Bottom, item.Bounds.Bottom); band.Items.Add(item.Element);
                if (item.Element.Kind != "arc") band.ContentBottom = Math.Max(band.ContentBottom, item.Bounds.Bottom);
            }
            float removed = 0, precedingBottom = 0;
            for (int i = 0; i < bands.Count; i++)
            {
                var band = bands[i];
                var captionsInBand = band.Items.Where(e => e.Kind is "annotation" or "label" or "text").ToArray();
                bool vacatedSide = false;
                if (relocation && captionsInBand.Length > 0 && band.Items.All(e => e.Kind is "arc" or "annotation" or "label" or "text") &&
                    captionsInBand.All(e => values.TryGetValue(e.Id, out var value) && !value.Deleted))
                {
                    var music = visible.Where(e => !values.ContainsKey(e.Element.Id) && e.Bounds.Bottom > band.Top &&
                        e.Element.Kind is "note" or "bar" or "dot" or "octave" or "beams" or "lyric" or "arc").ToArray();
                    if (music.Length > 0)
                    {
                        float bodyLeft = music.Min(e => e.Bounds.Left), bodyRight = music.Max(e => e.Bounds.Right);
                        float beforeLeft = captionsInBand.Min(e => e.Bounds(GetEdit(e.Id)).Left), beforeRight = captionsInBand.Max(e => e.Bounds(GetEdit(e.Id)).Right);
                        float afterLeft = captionsInBand.Min(e => e.Bounds(values[e.Id]).Left), afterRight = captionsInBand.Max(e => e.Bounds(values[e.Id]).Right);
                        // Moving the complete caption beside the score clears its former row even
                        // while the vertical ranges overlap. Require a transition out of the music
                        // footprint, so subsequent sideways micro-adjustments cannot collapse twice.
                        vacatedSide = beforeRight > bodyLeft && beforeLeft < bodyRight &&
                            (afterRight <= bodyLeft - 2 || afterLeft >= bodyRight + 2);
                    }
                }
                var wanted = band.Items.Where(e => result.TryGetValue(e.Id, out var value) &&
                    (value.Deleted || relocation && e.Kind is "annotation" or "label" or "text" &&
                        (vacatedSide || e.Bounds(value).Bottom < band.Top - 2 || e.Bounds(value).Top > band.ContentBottom + 2)))
                    .Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
                if (band.Items.All(e => wanted.Contains(e.Id)))
                { if (i + 1 < bands.Count) removed += bands[i + 1].Top - band.Top; continue; }
                var retained = band.Items.Where(e => !wanted.Contains(e.Id)).ToArray();
                var captions = band.Items.Where(e => wanted.Contains(e.Id)).ToArray();
                if (retained.All(e => e.Kind == "arc") && captions.Length > 0 &&
                    captions.All(e => e.Kind is "annotation" or "label" or "text"))
                {
                    // A slur's conservative bounds can share the caption's band. Keep the slur,
                    // but remove the caption height rather than requiring deletion of music.
                    float captionHeight = captions.Max(e => e.Bounds(GetEdit(e.Id)).Bottom) -
                        captions.Min(e => e.Bounds(GetEdit(e.Id)).Top);
                    float clearance = band.Top - removed - precedingBottom - 2;
                    removed += Math.Max(0, Math.Min(captionHeight + 2, clearance));
                }
                if (removed > 0)
                    foreach (var element in retained)
                    {
                        if (values.ContainsKey(element.Id)) continue; // Keep the user's exact destination.
                        var value = GetEdit(element.Id); value.OffsetY -= removed; result[element.Id] = value;
                    }
                precedingBottom = retained.Max(e => e.Bounds(GetEdit(e.Id)).Bottom) - removed;
            }
            // A relocated caption is a fixed obstacle. Do not pull the music through its new
            // location; cap the whole shift, not individual notes, so their relative layout survives.
            float shiftRatio = 1;
            var obstacles = visible.Where(e => values.TryGetValue(e.Element.Id, out var v) && !v.Deleted)
                .Select(e => e.Element.Bounds(values[e.Element.Id])).ToArray();
            foreach (var item in visible.Where(e => !values.ContainsKey(e.Element.Id) && result.ContainsKey(e.Element.Id)))
            {
                float delta = GetEdit(item.Element.Id).OffsetY - result[item.Element.Id].OffsetY;
                if (delta <= 0) continue;
                foreach (var obstacle in obstacles)
                {
                    if (item.Bounds.Right <= obstacle.Left || item.Bounds.Left >= obstacle.Right || item.Bounds.Bottom <= obstacle.Top) continue;
                    float safe = Math.Max(0, item.Bounds.Top - obstacle.Bottom - 2);
                    shiftRatio = Math.Min(shiftRatio, safe / delta);
                }
            }
            if (shiftRatio < 1)
                foreach (var id in result.Keys.Where(id => !values.ContainsKey(id)).ToArray())
                { var before = GetEdit(id); result[id].OffsetY = before.OffsetY + (result[id].OffsetY - before.OffsetY) * shiftRatio; }
            return result;
        }
        public StructuredScoreCanvasElement HitTest(float x, float y) => Elements.LastOrDefault(e =>
            (!edits.TryGetValue(e.Id, out var value) || !value.Deleted) && e.Bounds(value).Contains(x, y));
        public IReadOnlyList<StructuredScoreCanvasElement> HitTestRectangle(SKRect rectangle) =>
            rectangle.Width <= 0 || rectangle.Height <= 0 ? Array.Empty<StructuredScoreCanvasElement>() : Elements.Where(e =>
            {
                if (edits.TryGetValue(e.Id, out var value) && value.Deleted) return false;
                var bounds = e.Bounds(value);
                return bounds.Left < rectangle.Right && bounds.Right > rectangle.Left &&
                    bounds.Top < rectangle.Bottom && bounds.Bottom > rectangle.Top;
            }).ToArray();
        public void Draw(SKCanvas canvas)
        {
            canvas.Save(); canvas.ClipRect(new SKRect(0, 0, Width, Height));
            foreach (var element in Elements) element.Draw(canvas, edits.TryGetValue(element.Id, out var value) ? value : null);
            canvas.Restore();
        }
        internal void Add(ScoreCanvasRecording source, string prefix, float x, float y, float scale, SKRect clip, bool layoutHeader = false)
        {
            if (source.Children?.Count > 0)
            {
                foreach (var child in source.Children)
                {
                    int first = Elements.Count; Add(child, prefix + source.Id + ":", x, y, scale, clip, layoutHeader);
                    var legacy = new SKRect(source.Bounds.Left * scale + x, source.Bounds.Top * scale + y, source.Bounds.Right * scale + x, source.Bounds.Bottom * scale + y);
                    for (int i = first; i < Elements.Count; i++)
                    { Elements[i].LegacyParents ??= new(); Elements[i].LegacyParents.Add((prefix + source.Id, legacy)); }
                }
                return;
            }
            using var recorder = new SKPictureRecorder();
            recorder.BeginRecording(source.Picture.CullRect).DrawPicture(source.Picture);
            var bounds = source.Bounds;
            Elements.Add(new StructuredScoreCanvasElement { Id = prefix + source.Id, Kind = source.Kind, Label = source.Label,
                ChorusLink = source.ChorusLink,
                OriginalBounds = new(bounds.Left * scale + x, bounds.Top * scale + y, bounds.Right * scale + x, bounds.Bottom * scale + y),
                Picture = recorder.EndRecording(), X = x, Y = y, OutputScale = scale,
                LayoutAnchorY = source.AnchorY * scale + y, LayoutHeader = layoutHeader,
                // Caption ink can extend above its anchor band (ending text crosses the header).
                // Preserve the recorded ink, still clipped by the page, rather than cropping glyph tops.
                Clip = new SKRect(clip.Left, Math.Min(clip.Top, bounds.Top * scale + y), clip.Right, Math.Max(clip.Bottom, bounds.Bottom * scale + y)) });
        }
        public void Dispose() { foreach (var element in Elements) element.Dispose(); Elements.Clear(); }
    }
}
