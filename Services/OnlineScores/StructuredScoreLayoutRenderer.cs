using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SkiaSharp;

namespace ImageColorChanger.Services.OnlineScores
{
    public enum StructuredScoreLayout { Paginated, Combined, LongPage }
    public enum StructuredScoreLongPageMode { Performance, SharedScore }

    /// <summary>使用解析器的完整音乐系统作为分页单位，不扫描像素猜测切割位置。</summary>
    public static class StructuredScoreLayoutRenderer
    {
        internal const string InvalidManualPlanNotice = "旧手动分页与当前谱行不匹配，已恢复自动分页。";
        public const int Width = 1920, PageHeight = 1440;
        internal const int AutomaticRowsPerPage = 5;
        private const float Scale = 1920f / 1800f, BottomMargin = 42;
        private static float OutputScale(StructuredScoreRenderStyle style) => (style?.Snapshot.PageWidth ?? Width)/1800f;
        internal static int[][] MeasureBandLines(string source,CancellationToken ct,bool renderChords,StructuredScoreRenderStyle renderStyle,StructuredScoreLayout layout=StructuredScoreLayout.Paginated)
        {
            renderStyle=AdaptiveScoreLayoutPlanner.ResolveStyle(source, layout, ct, renderChords, renderStyle);
            int count=ExtendedScoreNotationRenderer.VerseCount(source,ct);var result=new int[count][];
            for(int verse=0;verse<count;verse++)
            {using var score=ExtendedScoreNotationRenderer.Record(source,verse,ct,measureOnly:true,renderChords:renderChords,renderStyle:renderStyle);result[verse]=new[]{score.Bands.Count};}
            return result;
        }
        internal static string BandIdentity(string source,StructuredScoreLayout layout,CancellationToken ct,bool renderChords,StructuredScoreRenderStyle renderStyle)
        {
            renderStyle=AdaptiveScoreLayoutPlanner.ResolveStyle(source, layout, ct, renderChords, renderStyle);
            int count=layout==StructuredScoreLayout.Combined?1:ExtendedScoreNotationRenderer.VerseCount(source,ct);
            var identities=new List<string>();
            for(int verse=0;verse<count;verse++)
            {
                using var score=ExtendedScoreNotationRenderer.Record(source,layout==StructuredScoreLayout.Combined?null:verse,ct,measureOnly:true,renderChords:renderChords,renderStyle:renderStyle);
                identities.Add(score.Bands.Count+":"+score.BandIdentity);
            }
            return string.Join("|",identities);
        }
        internal static string ManualHeightNotice(string source,StructuredScoreLayout layout,int[][] plan,CancellationToken ct,bool renderChords,StructuredScoreRenderStyle renderStyle)
        {
            renderStyle=AdaptiveScoreLayoutPlanner.ResolveStyle(source,layout,ct,renderChords,StructuredScoreRenderStyle.ForCurrentEngine(renderStyle));
            if(plan==null||layout==StructuredScoreLayout.LongPage)return null;
            float Scale=renderStyle==null?1:OutputScale(renderStyle);
            int count=layout==StructuredScoreLayout.Combined?1:ExtendedScoreNotationRenderer.VerseCount(source,ct);
            var rows=new List<float>();float header=0;
            const string tallPageNotice="此页超高，保留完整长图；请调整分页脚本或使用长页。";
            bool tallPage=false;
            for(int verse=0;verse<count;verse++)
            {
                using var score=ExtendedScoreNotationRenderer.Record(source,layout==StructuredScoreLayout.Combined?null:verse,ct,measureOnly:true,renderChords:renderChords,renderStyle:renderStyle);
                header=Math.Max(header,score.HeaderHeight);
                if(plan.Length!=1&&plan.Length!=count)return InvalidManualPlanNotice;
                if(plan.Length!=1 && (plan[verse]==null || plan[verse].Any(n=>n<=0) || plan[verse].Sum(n=>(long)n)!=score.Bands.Count))
                    return InvalidManualPlanNotice;
                if(plan.Length!=1 && renderStyle!=null) foreach(var page in ReadPageLines(plan[verse],score.Bands.Count))
                    if((header+score.Bands.Skip(page.Start).Take(page.End-page.Start).Sum(b=>b.Bottom-b.Top))*Scale+renderStyle.Snapshot.MarginBottomPx>renderStyle.Snapshot.PageHeight)
                        tallPage=true; // 后续节仍需检查覆盖；漏行比超高优先。
                rows.AddRange(score.Bands.Select(b=>b.Bottom-b.Top));
            }
            if(plan.Length==1)
            {
                if(plan[0]==null || plan[0].Any(n=>n<=0) || plan[0].Sum(n=>(long)n)!=rows.Count)
                    return InvalidManualPlanNotice;
                if(renderStyle!=null) foreach(var page in ReadPageLines(plan[0],rows.Count))
                    if((header+rows.Skip(page.Start).Take(page.End-page.Start).Sum())*Scale+renderStyle.Snapshot.MarginBottomPx>renderStyle.Snapshot.PageHeight)
                        return tallPageNotice;
            }
            return tallPage ? tallPageNotice : null;
        }

        public static (int Height, float[] Bottoms) GetCutPreview(string source, StructuredScoreLayout layout, int verse, string path, CancellationToken ct, bool renderChords = false, StructuredScoreRenderStyle renderStyle = null)
        {
            renderStyle=AdaptiveScoreLayoutPlanner.ResolveStyle(source, layout, ct, renderChords, renderStyle);
            float Scale=OutputScale(renderStyle);
            using var score = ExtendedScoreNotationRenderer.Record(source, layout == StructuredScoreLayout.Combined ? null : verse, ct, renderChords: renderChords, renderStyle: renderStyle);
            using var bitmap = NewBitmap(checked((int)Math.Ceiling((score.Height + BottomMargin) * Scale)), renderStyle);
            using var canvas = new SKCanvas(bitmap); canvas.Clear(renderStyle==null?SKColors.White:SKColors.Transparent); canvas.Scale(Scale);
            DrawBand(canvas, score, 0, score.Height, 0); DrawVerseLabels(canvas, score, 0, score.HeaderHeight, score.HeaderHeight);
            Save(bitmap, path, ct, new List<string>());
            return (bitmap.Height, score.Bands.Select(b => b.Bottom * Scale).ToArray());
        }

        public static int[][] CreatePageLines(string source, StructuredScoreLayout layout, CancellationToken ct, bool renderChords = false, StructuredScoreRenderStyle renderStyle = null)
        {
            renderStyle=AdaptiveScoreLayoutPlanner.ResolveStyle(source,layout,ct,renderChords,StructuredScoreRenderStyle.ForCurrentEngine(renderStyle));
            if (layout == StructuredScoreLayout.LongPage) throw new ScoreIntegrationException("长页不需要分页数据。");
            int count = layout == StructuredScoreLayout.Combined ? 1 : ExtendedScoreNotationRenderer.VerseCount(source, ct);
            var recordings = new List<ExtendedScoreNotationRenderer.RecordedScore>();
            try
            {
                for (int verse = 0; verse < count; verse++)
                    recordings.Add(ExtendedScoreNotationRenderer.Record(source, layout == StructuredScoreLayout.Combined ? null : verse, ct, measureOnly: true, renderChords: renderChords, renderStyle: renderStyle));
                return CreateAutomaticPageLines(recordings, renderStyle);
            }
            finally { foreach (var score in recordings) score.Dispose(); }
        }

        /// <summary>每个歌词节单独选页，再按演唱顺序汇总切点。</summary>
        private static int[][] CreateAutomaticPageLines(IReadOnlyList<ExtendedScoreNotationRenderer.RecordedScore> recordings, StructuredScoreRenderStyle renderStyle)
        {
            if (recordings.Count == 0) return Array.Empty<int[]>();
            var counts = recordings.SelectMany(score => SelectAutomaticPages(score, renderStyle))
                .Select(page => page.End - page.Start).ToArray();
            return new[] { counts };
        }

        /// <summary>只把与旧版逐歌词节自动算法逐项完全一致的旧分页认作自动；偏离项仍视为用户切点。</summary>
        internal static bool MatchesLegacyAutomaticPageLines(string source, int[][] stored, CancellationToken ct,
            bool renderChords, StructuredScoreRenderStyle currentStyle, string renderRevision)
        {
            int count = ExtendedScoreNotationRenderer.VerseCount(source, ct);
            if (stored == null || stored.Length != count) return false;
            bool Matches(StructuredScoreRenderStyle style)
            {
                for (int verse = 0; verse < count; verse++)
                {
                    using var score = ExtendedScoreNotationRenderer.Record(source, verse, ct, measureOnly: true,
                        renderChords: renderChords, renderStyle: style);
                    var expected = SelectAutomaticPages(score, style).Select(p => p.End - p.Start).ToArray();
                    if (stored[verse] == null || !stored[verse].SequenceEqual(expected)) return false;
                }
                return true;
            }

            // 无来源的 v2.4 文件：仅处理每节都恰在同一末尾副歌前切开、且整节能装入一页的旧格式。
            if (renderRevision == "native-score-v2.4-balanced-systems" && count > 1 && stored[0]?.Length == 2 &&
                stored.All(lines => lines != null && lines.SequenceEqual(stored[0])))
            {
                bool wholeVerses = true;
                for (int verse = 0; verse < count; verse++)
                {
                    using var score = ExtendedScoreNotationRenderer.Record(source, verse, ct, measureOnly: true,
                        renderChords: renderChords, renderStyle: currentStyle);
                    int split = stored[verse][0];
                    if (split <= 0 || stored[verse][1] != score.Bands.Count - split ||
                        !score.ChorusRanges.SequenceEqual(new[] { (split, score.Bands.Count) }) ||
                        !CombinedFitsNativePage(score, currentStyle))
                    { wholeVerses = false; break; }
                }
                if (wholeVerses) return true;
            }
            return Matches(null) || currentStyle != null && Matches(currentStyle);
        }

        /// <summary>按实际合页切分计数，不生成位图；与渲染共用同一分页实现。</summary>
        internal static int GetCombinedPageCount(string source, int[] pageLines, bool ignoreSourcePageBreaks, CancellationToken ct, bool renderChords = false, StructuredScoreRenderStyle renderStyle = null)
        {
            renderStyle=AdaptiveScoreLayoutPlanner.ResolveStyle(source, StructuredScoreLayout.Combined, ct, renderChords, renderStyle);
            ct.ThrowIfCancellationRequested();
            using var score = ExtendedScoreNotationRenderer.Record(source, null, ct, measureOnly: true, renderChords: renderChords, renderStyle: renderStyle);
            return SelectPages(score, pageLines, ignoreSourcePageBreaks, renderStyle).Count;
        }

        /// <summary>合页必须在正常字号、间距和留白下放进标准页面，不能以一张长图冒充单页。</summary>
        internal static bool CanDisplayCombinedOnSinglePage(string source, int[] pageLines, bool ignoreSourcePageBreaks,
            CancellationToken ct, bool renderChords = false, StructuredScoreRenderStyle renderStyle = null)
        {
            renderStyle=AdaptiveScoreLayoutPlanner.ResolveStyle(source, StructuredScoreLayout.Combined, ct, renderChords, renderStyle);
            ct.ThrowIfCancellationRequested();
            using var score = ExtendedScoreNotationRenderer.Record(source, null, ct, measureOnly: true, renderChords: renderChords, renderStyle: renderStyle);
            return SelectPages(score, pageLines, ignoreSourcePageBreaks, renderStyle).Count == 1 && CombinedFitsNativePage(score, renderStyle);
        }

        private static bool CombinedFitsNativePage(ExtendedScoreNotationRenderer.RecordedScore score, StructuredScoreRenderStyle renderStyle = null)
        {
            float Scale=OutputScale(renderStyle);
            if (score.Bands.Count == 0 || score.Bands.Count > (renderStyle?.Snapshot.MaximumBandsPerPage ?? AutomaticRowsPerPage)) return false;
            float height = score.HeaderHeight + (renderStyle?.Snapshot.MarginBottomPx/Scale ?? BottomMargin);
            foreach (var band in score.Bands) height += band.Bottom - band.Top;
            return Math.Ceiling(height * Scale) <= (renderStyle?.Snapshot.PageHeight ?? PageHeight);
        }

        private static IReadOnlyList<(int Start, int End)> SelectPages(ExtendedScoreNotationRenderer.RecordedScore score, int[] pageLines, bool ignoreSourcePageBreaks, StructuredScoreRenderStyle renderStyle = null)
        {
            if (pageLines != null)
            {
                var pages = ReadPageLines(pageLines, score.Bands.Count); // 无效方案不能被自动优化掩盖。
                if (ignoreSourcePageBreaks) return pages; // 人工数字完整优先，不额外切断。
            }
            return SelectAutomaticPages(score, renderStyle);
        }

        internal static IReadOnlyList<(int Start, int End)> SelectAutomaticPages(ExtendedScoreNotationRenderer.RecordedScore score, StructuredScoreRenderStyle renderStyle = null)
        {
            float Scale=OutputScale(renderStyle);
            int count = score.Bands.Count;
            int maxBands=renderStyle?.Snapshot.MaximumBandsPerPage ?? AutomaticRowsPerPage;
            var heights = score.Bands.Select(b => b.Bottom - b.Top).ToArray();
            float headerHeight = score.HeaderHeight;
            bool Fits(int start,int end) => end-start<=maxBands && (renderStyle==null || Math.Ceiling((headerHeight+heights.Skip(start).Take(end-start).Sum())*Scale+renderStyle.Snapshot.MarginBottomPx)<=renderStyle.Snapshot.PageHeight);
            if(renderStyle!=null) for(int i=0;i<count;i++) if(!Fits(i,i+1))throw new ScoreIntegrationException("单个谱行超出当前画布高度，请减小字号、调整间距或使用长页；没有缩字或裁断。");
            if (count == 0) return Array.Empty<(int Start, int End)>();
            if (count <= maxBands && Fits(0,count) && (renderStyle?.IsAdaptive != true || score.PageBreaks.Count == 0)) return new[] { (Start: 0, End: count) };
            var forbidden = new bool[count + 1];
            var required = new bool[count + 1];
            foreach (var chorus in score.ChorusRanges)
            {
                if (chorus.End - chorus.Start <= maxBands && Fits(chorus.Start,chorus.End))
                    for (int i = chorus.Start + 1; i < chorus.End; i++) forbidden[i] = true;
                else
                {
                    // 行数或实测高度超容量的副歌自动续页；首尾独立，不能混入相邻主歌页。
                    required[chorus.Start] = required[chorus.End] = true;
                }
            }
            if (renderStyle?.IsAdaptive == true)
                foreach (int split in score.PageBreaks.Where(p => p > 0 && p < count))
                { required[split] = true; forbidden[split] = false; }
            var requiredPrefix = new int[count + 1];
            for (int i = 1; i <= count; i++) requiredPrefix[i] = requiredPrefix[i - 1] + (required[i] ? 1 : 0);
            bool Allowed(int start, int end) => Fits(start,end) && !forbidden[end] && requiredPrefix[end - 1] == requiredPrefix[start];
            var minimum = Enumerable.Repeat(int.MaxValue, count + 1).ToArray(); minimum[0] = 0;
            for (int end = 1; end <= count; end++)
                for (int start = Math.Max(0, end - maxBands); start < end; start++)
                    if (Allowed(start, end) && minimum[start] != int.MaxValue)
                        minimum[end] = Math.Min(minimum[end], minimum[start] + 1);
            int pageCount = minimum[count];
            if(pageCount==int.MaxValue)throw new ScoreIntegrationException("当前方案无法完整分页，请调整字号或使用长页。");
            // 总行数 -> 能完整容纳的最少页数 -> 前页同量、末页收余。
            // 单行尾页也允许；不能为了避短尾页把少行页移到前面。
            int frontRows = (int)Math.Ceiling((double)count / pageCount);
            int tailRows = count - frontRows * (pageCount - 1);
            var uniform = new List<(int Start, int End)>();
            if (renderStyle?.IsAdaptive != true && tailRows > 0 && tailRows <= frontRows)
            {
                int start = 0;
                for (int page = 0; page < pageCount; page++)
                {
                    int end = start + (page == pageCount - 1 ? tailRows : frontRows);
                    if (!Allowed(start, end)) { uniform.Clear(); break; }
                    uniform.Add((start, end)); start = end;
                }
                if (uniform.Count == pageCount) return uniform;
            }
            // 仅完整副歌等语义边界使统一方案不可行时，在相同最少页数内回退。
            double target = (double)count / pageCount;
            var costs = Enumerable.Repeat(double.PositiveInfinity, count + 1).ToArray(); costs[0] = 0;
            var previous = new int[count + 1];
            var sourceSpans = renderStyle?.IsAdaptive == true
                ? score.SourceMap.Where(note => note.SourceSystem >= 0)
                    .GroupBy(note => (note.SourceSystem, note.Voice))
                    .Select(phrase => (Top: phrase.Min(note => note.Y), Bottom: phrase.Max(note => note.Y))).ToArray()
                : Array.Empty<(float Top, float Bottom)>();
            for (int end = 1; end <= count; end++)
                for (int start = Math.Max(0, end - maxBands); start < end; start++)
                {
                    if (!Allowed(start, end) || minimum[start] == int.MaxValue || minimum[end] != minimum[start] + 1) continue;
                    int rows = end - start;
                    double cost = costs[start] + Math.Pow(rows - target, 2) * 100
                        + (renderStyle?.IsAdaptive == true && rows == 1 && pageCount > 1 ? 160 : 0)
                        + (renderStyle?.IsAdaptive == true ? Math.Pow(heights.Skip(start).Take(rows).Sum() * Scale / renderStyle.Snapshot.PageHeight - .82, 2) * 80 : 0)
                        // Prefer an intact source phrase at a page edge over a one-row balance gain.
                        // Height, complete bands, chorus protection and minimum page count still win.
                        + (end < count ? sourceSpans.Count(phrase => phrase.Top < score.Bands[end].Top && phrase.Bottom >= score.Bands[end].Top) * 160 : 0)
                        - (score.PageBreaks.Contains(end) ? 1 : 0);
                    // 同等均衡时前页稍满；原谱切点只是低权重参考，不能拆开完整副歌。
                    if (cost < costs[end] - .001 || Math.Abs(cost - costs[end]) <= .001 && rows < end - previous[end])
                    { costs[end] = cost; previous[end] = start; }
                }
            var result = new List<(int Start, int End)>();
            for (int end = count; end > 0;) { int start = previous[end]; result.Add((start, end)); end = start; }
            result.Reverse(); return result;
        }

        public static IReadOnlyList<string> Render(string source, StructuredScoreLayout layout, string outputDirectory, CancellationToken ct, int[][] pageLines = null,
            SKColor? textColor = null, SKColor? backgroundColor = null, bool ignoreSourcePageBreaks = false, bool renderChords = false, StructuredScoreRenderStyle renderStyle = null, bool transparentSurface = false, StructuredScoreCanvasEdits canvasEdits = null, string canvasProfile = null, SKColor? lyricColor = null, StructuredScoreLongPageMode longPageMode = StructuredScoreLongPageMode.Performance)
            => RenderCore(source, layout, outputDirectory, ct, pageLines, textColor, backgroundColor, ignoreSourcePageBreaks, null, renderChords: renderChords, renderStyle: renderStyle, transparentSurface:transparentSurface, canvasEdits:canvasEdits, canvasProfile:canvasProfile, lyricColor:lyricColor, longPageMode:longPageMode);

        internal static IReadOnlyList<string> RenderProgressively(string source, StructuredScoreLayout layout, string outputDirectory, CancellationToken ct,
            int[][] pageLines, SKColor textColor, SKColor backgroundColor, bool ignoreSourcePageBreaks, Action<IReadOnlyList<string>, int> pageReady,
            Action<IReadOnlyList<string>, int, SKBitmap> firstBitmapReady = null, bool renderChords = false, StructuredScoreRenderStyle renderStyle = null, bool transparentSurface = false, int preferredPage = 0, StructuredScoreCanvasEdits canvasEdits = null, string canvasProfile = null, SKColor? lyricColor = null, StructuredScoreLongPageMode longPageMode = StructuredScoreLongPageMode.Performance)
            => RenderCore(source, layout, outputDirectory, ct, pageLines, textColor, backgroundColor, ignoreSourcePageBreaks, pageReady, firstBitmapReady, renderChords, renderStyle, transparentSurface, preferredPage, canvasEdits:canvasEdits, canvasProfile:canvasProfile, lyricColor:lyricColor, longPageMode:longPageMode);

        internal static IReadOnlyList<StructuredScoreCanvasPage> CreateCanvas(StructuredScoreDocument document, SKColor color, CancellationToken ct, SKColor? lyricColor = null)
        {
            var pages = new List<StructuredScoreCanvasPage>();
            var style = document.EffectiveRenderStyle;
            bool renderChords = document.EffectiveRenderChords;
            document.PreparePageLinesCore(ct, style, renderChords);
            var plan = document.Layout == StructuredScoreLayout.Paginated ? document.PageLines : document.Layout == StructuredScoreLayout.Combined ? new[] { document.CombinedPageLines } : null;
            bool manual = document.Layout == StructuredScoreLayout.Paginated ? document.PageLinesManual == true : document.CombinedPageLinesManual == true;
            try
            {
                RenderCore(document.Notation, document.Layout, "canvas-scene", ct, plan, color, SKColors.Transparent, manual, null,
                    renderChords:renderChords, renderStyle:style, transparentSurface:true, sceneReady:pages.Add,
                    canvasEdits:document.CanvasEdits, canvasProfile:StructuredScoreCanvasEdits.Key(document, style, renderChords), lyricColor:lyricColor, longPageMode:document.EffectiveLongPageMode);
                return pages.OrderBy(p => p.PageIndex).ToArray();
            }
            catch { foreach (var page in pages) page.Dispose(); throw; }
        }

        private static IReadOnlyList<string> RenderCore(string source, StructuredScoreLayout layout, string outputDirectory, CancellationToken ct, int[][] pageLines,
            SKColor? textColor, SKColor? backgroundColor, bool ignoreSourcePageBreaks, Action<IReadOnlyList<string>, int> pageReady,
            Action<IReadOnlyList<string>, int, SKBitmap> firstBitmapReady = null, bool renderChords = false, StructuredScoreRenderStyle renderStyle = null, bool transparentSurface = false, int preferredPage = 0, Action<StructuredScoreCanvasPage> sceneReady = null, StructuredScoreCanvasEdits canvasEdits = null, string canvasProfile = null, SKColor? lyricColor = null, StructuredScoreLongPageMode longPageMode = StructuredScoreLongPageMode.Performance)
        {
            renderStyle=AdaptiveScoreLayoutPlanner.ResolveStyle(source,layout,ct,renderChords,StructuredScoreRenderStyle.ForCurrentEngine(renderStyle));renderStyle?.Validate();
            float Scale=OutputScale(renderStyle);
            int PageHeight=renderStyle?.Snapshot.PageHeight ?? StructuredScoreLayoutRenderer.PageHeight;
            float BottomMargin=renderStyle?.Snapshot.MarginBottomPx/Scale ?? StructuredScoreLayoutRenderer.BottomMargin;
            bool capture = sceneReady != null || canvasProfile != null && canvasEdits?.HasEdits(canvasProfile) == true;
            object manualPlan = !ignoreSourcePageBreaks || layout == StructuredScoreLayout.LongPage ? null :
                layout == StructuredScoreLayout.Combined ? pageLines?.FirstOrDefault() : pageLines;
            bool legacyEndingLayout = canvasEdits?.UsesLegacyEndingGeometry(source, renderStyle, renderChords, layout, manualPlan, canvasProfile) == true;
            bool legacyLowDotLayout = canvasEdits?.UsesLegacyLowDotGeometry(source, renderStyle, renderChords, layout, manualPlan, canvasProfile) == true;
            bool legacyLyricPunctuation = canvasEdits?.UsesLegacyLyricPunctuationGeometry(source, renderStyle, renderChords, layout, manualPlan, canvasProfile) == true;
            bool legacyArcLayout = canvasEdits?.UsesLegacyArcGeometry(source, renderStyle, renderChords, layout, manualPlan, canvasProfile) == true;
            bool legacyMeasureAlignment = canvasEdits?.UsesLegacyMeasureGeometry(source, renderStyle, renderChords, layout, manualPlan, canvasProfile) == true;
            bool legacyCompactGrid = canvasEdits?.UsesLegacyCompactGridGeometry(source, renderStyle, renderChords, layout, manualPlan, canvasProfile) == true;
            StructuredScoreCanvasPage currentScene = null;
            SKBitmap NewBitmap(int height)
            {
                currentScene?.Dispose();
                currentScene = capture ? new StructuredScoreCanvasPage(renderStyle?.Snapshot.PageWidth ?? Width, height) : null;
                return StructuredScoreLayoutRenderer.NewBitmap(height,renderStyle,transparentSurface);
            }
            if (!Enum.IsDefined(longPageMode)) throw new ScoreIntegrationException("未知长页显示方式。");
            if (!Enum.IsDefined(layout)) throw new ScoreIntegrationException("未知歌谱版式。");
            ct.ThrowIfCancellationRequested(); if (sceneReady == null) Directory.CreateDirectory(outputDirectory);
            bool legacyLongPage = layout == StructuredScoreLayout.LongPage &&
                canvasEdits?.UsesLegacyLongPageGeometry(source, renderStyle, renderChords, canvasProfile) == true;
            bool sharedLongPage = layout == StructuredScoreLayout.LongPage &&
                canvasEdits?.UsesSharedLongPageGeometry(source, renderStyle, renderChords, canvasProfile) == true;
            bool legacyForwardFlow = layout == StructuredScoreLayout.LongPage &&
                canvasEdits?.UsesForwardLongPageGeometry(source, renderStyle, renderChords, canvasProfile) == true;
            bool legacyControlFlow = layout == StructuredScoreLayout.LongPage &&
                canvasEdits?.UsesControlStateLongPageGeometry(source, renderStyle, renderChords, canvasProfile) == true;
            bool longPageFlow = layout == StructuredScoreLayout.LongPage && longPageMode == StructuredScoreLongPageMode.Performance && (!legacyLongPage || legacyForwardFlow || legacyControlFlow);
            // New long pages follow performance order; old nonempty profiles keep exact ownership.
            bool sharedSource = layout == StructuredScoreLayout.Combined || layout == StructuredScoreLayout.LongPage && (longPageMode == StructuredScoreLongPageMode.SharedScore || !legacyLongPage || sharedLongPage || legacyForwardFlow || legacyControlFlow);
            int count = sharedSource ? 1 : ExtendedScoreNotationRenderer.VerseCount(source, ct);
            // 普通逐节分页只先量全部节的边界；后续节到实际输出时才绘制，不阻塞首页。
            // 跨节手动分页和长页需要联合绘制，仍保留完整记录路径。
            bool lazyVerses = !capture && pageReady != null && layout == StructuredScoreLayout.Paginated && count > 1 && (pageLines == null || pageLines.Length == count);
            var recordings = new List<ExtendedScoreNotationRenderer.RecordedScore>();
            var output = new List<string>();
            IReadOnlyList<string> CanceledOutput()
            {
                foreach (string path in output) if (File.Exists(path)) File.Delete(path);
                return Array.Empty<string>();
            }
            bool StopRequested()
            {
                if (!ct.IsCancellationRequested) return false;
                // 导出API仍保留标准取消异常；交互式后台生成用空结果表示停止，
                // 不在已经交付首帧之后为一次正常切歌抛出保存异常。
                if (pageReady == null) ct.ThrowIfCancellationRequested();
                return true;
            }
            try
            {
                for (int verse = 0; verse < count; verse++)
                {
                    if (StopRequested()) return CanceledOutput();
                    recordings.Add(ExtendedScoreNotationRenderer.RecordCore(source, sharedSource ? null : verse, ct, textColor: textColor, measureOnly: lazyVerses, renderChords: renderChords, renderStyle: renderStyle, captureElements:capture, legacyEndingLayout:legacyEndingLayout, legacyLowDotLayout:legacyLowDotLayout, legacyLyricPunctuation:legacyLyricPunctuation, legacyArcLayout:legacyArcLayout, legacyMeasureAlignment:legacyMeasureAlignment, legacyCompactGrid:legacyCompactGrid, lyricColor:lyricColor, longPageFlow:longPageFlow, legacyLongPageFlow:legacyForwardFlow, legacyControlStateFlow:legacyControlFlow));
                }
                if (layout != StructuredScoreLayout.LongPage && !ignoreSourcePageBreaks)
                {
                    // 自动数字只是派生结果；先验证旧数据覆盖，再消费与编辑器相同的整首/分节计划。
                    if (pageLines != null)
                    {
                        if (pageLines.Length == 1 && recordings.Count > 1)
                            ReadPageLines(pageLines[0], recordings.Sum(s => s.Bands.Count));
                        else
                        {
                            if (pageLines.Length != recordings.Count) throw new ScoreIntegrationException("分页数据的歌词节数与谱文不符。");
                            for (int i = 0; i < recordings.Count; i++)
                                ReadPageLines(pageLines[i], recordings[i].Bands.Count);
                        }
                    }
                    pageLines = CreateAutomaticPageLines(recordings, renderStyle);
                }
                IReadOnlyList<string> expected = null;
                if (pageReady != null || firstBitmapReady != null)
                {
                    int pages;
                    if (layout == StructuredScoreLayout.LongPage) pages = 1;
                    else if (layout == StructuredScoreLayout.Paginated && pageLines?.Length == 1 && recordings.Count > 1)
                    {
                        var cuts = ReadPageLines(pageLines[0], recordings.Sum(s => s.Bands.Count));
                        pages = cuts.Count; // 人工全曲方案或自动短谱一页；不再按歌词节/原谱*切开。
                    }
                    else
                    {
                        if (pageLines != null && pageLines.Length != recordings.Count)
                            throw new ScoreIntegrationException("分页数据的歌词节数与谱文不符，请修改此文件的PageLines。");
                        pages = recordings.Select((s, i) => SelectPages(s, pageLines?[i], ignoreSourcePageBreaks, renderStyle).Count).Sum();
                    }
                    expected = Enumerable.Range(1, pages).Select(n => Path.Combine(outputDirectory, $"page-{n:0000}.png")).ToArray();
                }
                bool SavePage(SKBitmap bitmap, string path)
                {
                    if (StopRequested()) return false;
                    if (currentScene != null)
                    {
                        int index = int.Parse(Path.GetFileNameWithoutExtension(path).AsSpan(5), System.Globalization.CultureInfo.InvariantCulture) - 1;
                        currentScene.Bind(index, canvasProfile != null && canvasEdits?.Profiles.TryGetValue(canvasProfile, out var profile) == true ? profile : null);
                        if (sceneReady != null)
                        {
                            sceneReady(currentScene); currentScene = null; output.Add(path); return true;
                        }
                        using var edited = new SKCanvas(bitmap);
                        edited.Clear(renderStyle==null&&!transparentSurface ? backgroundColor ?? SKColors.White : SKColors.Transparent);
                        currentScene.Draw(edited);
                    }
                    if (output.Count == 0) firstBitmapReady?.Invoke(expected, int.Parse(Path.GetFileNameWithoutExtension(path).AsSpan(5))-1, bitmap);
                    if (!Save(bitmap, path, ct, output)) { StopRequested(); return false; }
                    if (StopRequested()) return false;
                    pageReady?.Invoke(expected, int.Parse(Path.GetFileNameWithoutExtension(path).AsSpan(5))-1);
                    return !StopRequested();
                }
                if (layout == StructuredScoreLayout.LongPage)
                {
                    float height = recordings[0].HeaderHeight;
                    foreach (var score in recordings) height += score.Height - score.HeaderHeight;
                    height += (count - 1) * 40 + BottomMargin;
                    using var bitmap = NewBitmap(checked((int)Math.Ceiling(height * Scale)));
                    using var canvas = new SKCanvas(bitmap); canvas.Clear(renderStyle==null&&!transparentSurface ? backgroundColor ?? SKColors.White : SKColors.Transparent); canvas.Scale(Scale);
                    DrawBand(canvas, recordings[0], 0, recordings[0].HeaderHeight, 0, scene:currentScene, outputScale:Scale);
                    float y = recordings[0].HeaderHeight;
                    foreach (var score in recordings)
                    {
                        DrawBand(canvas, score, score.HeaderHeight, score.Height, y, scene:currentScene, outputScale:Scale);
                        DrawVerseLabels(canvas, score, 0, score.HeaderHeight, y, lyricColor ?? textColor, scene:currentScene, outputScale:Scale);
                        y += score.Height - score.HeaderHeight + 40;
                    }
                    if (!SavePage(bitmap, Path.Combine(outputDirectory, "page-0001.png"))) return CanceledOutput();
                }
                else
                {
                    if (layout == StructuredScoreLayout.Paginated && pageLines?.Length == 1 && recordings.Count > 1)
                    {
                        // 全曲单数组覆盖顺序正文：人工数字及自动短谱一页使用同一绘制路径。
                        // 渐进模式可能只量了后续节；跨节输出前必须补全录制，不能绘制空Picture。
                        if (lazyVerses)
                            for (int verse = 0; verse < recordings.Count; verse++)
                            {
                                var measured = recordings[verse];
                                recordings[verse] = ExtendedScoreNotationRenderer.RecordCore(source, verse, ct, textColor: textColor, renderChords: renderChords, renderStyle: renderStyle, captureElements:capture, legacyEndingLayout:legacyEndingLayout, legacyLowDotLayout:legacyLowDotLayout, legacyLyricPunctuation:legacyLyricPunctuation, legacyArcLayout:legacyArcLayout, legacyMeasureAlignment:legacyMeasureAlignment, legacyCompactGrid:legacyCompactGrid, lyricColor:lyricColor);
                                measured.Dispose();
                            }
                        var rows = recordings.SelectMany((score, verse) => score.Bands.Select((band, index) => (Score: score, Band: band, Verse: verse, Index: index))).ToArray();
                        var heights = rows.Select(row => row.Band.Bottom - row.Band.Top).ToArray();
                        var pages = ReadPageLines(pageLines[0], heights.Length);
                        foreach (var page in pages)
                        {
                            if (StopRequested()) return CanceledOutput();
                            var header = rows[page.Start].Score;
                            float height = header.HeaderHeight + BottomMargin;
                            for (int i = page.Start; i < page.End; i++) height += heights[i];
                            using var bitmap = NewBitmap(Math.Max(PageHeight, checked((int)Math.Ceiling(height * Scale))));
                            using var canvas = new SKCanvas(bitmap); canvas.Clear(renderStyle==null&&!transparentSurface ? backgroundColor ?? SKColors.White : SKColors.Transparent); canvas.Scale(Scale);
                            DrawBand(canvas, header, 0, header.HeaderHeight, 0, scene:currentScene, outputScale:Scale);
                            float y = header.HeaderHeight;
                            float extraGap = SparsePageGap(renderStyle, page.End - page.Start, height, Scale);
                            float horizontal = PageBodyOffset(rows.Skip(page.Start).Take(page.End - page.Start).Select(r => (r.Score, r.Index)));
                            for (int i = page.Start; i < page.End; i++)
                            {
                                var row = rows[i]; DrawBand(canvas, row.Score, row.Band.Top, row.Band.Bottom, y, horizontal, currentScene, Scale);
                                if (i == page.Start || rows[i - 1].Verse != row.Verse)
                                    DrawVerseLabels(canvas, row.Score, row.Index, row.Band.Top, y, lyricColor ?? textColor,
                                        i == page.Start && pages.Count > 1 ? (output.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "." : null, horizontal, currentScene, Scale);
                                y += heights[i] + extraGap;
                            }
                            if (!SavePage(bitmap, Path.Combine(outputDirectory, $"page-{output.Count + 1:0000}.png"))) return CanceledOutput();
                        }
                        return output;
                    }
                    if (pageLines != null && pageLines.Length != recordings.Count)
                        throw new ScoreIntegrationException("分页数据的歌词节数与谱文不符，请修改此文件的PageLines。");
                    var versePlans=recordings.Select((score,verse)=>SelectPages(score,pageLines?[verse],ignoreSourcePageBreaks,renderStyle)).ToArray();
                    var offsets=new int[recordings.Count];for(int v=1;v<offsets.Length;v++)offsets[v]=offsets[v-1]+versePlans[v-1].Count;
                    preferredPage=Math.Clamp(preferredPage,0,offsets[^1]+versePlans[^1].Count-1);
                    int preferredVerse=Enumerable.Range(0,recordings.Count).Last(v=>offsets[v]<=preferredPage);
                    foreach(int verse in Enumerable.Range(0,recordings.Count).OrderBy(v=>pageReady!=null&&v==preferredVerse?0:1))
                    {
                        if (StopRequested()) return CanceledOutput();
                        if (lazyVerses)
                        {
                            var measured = recordings[verse];
                            recordings[verse] = ExtendedScoreNotationRenderer.RecordCore(source, verse, ct, textColor: textColor, renderChords: renderChords, renderStyle: renderStyle, captureElements:capture, legacyEndingLayout:legacyEndingLayout, legacyLowDotLayout:legacyLowDotLayout, legacyLyricPunctuation:legacyLyricPunctuation, legacyArcLayout:legacyArcLayout, legacyMeasureAlignment:legacyMeasureAlignment, legacyCompactGrid:legacyCompactGrid, lyricColor:lyricColor);
                            measured.Dispose();
                        }
                        var score = recordings[verse];
                        var heights = score.Bands.Select(b => b.Bottom - b.Top).ToArray();
                        var pages = SelectPages(score, pageLines?[verse], ignoreSourcePageBreaks, renderStyle);
                        if (layout == StructuredScoreLayout.Combined &&
                            (pages.Count != 1 || !CombinedFitsNativePage(score, renderStyle)))
                            throw new ScoreIntegrationException("合页须在正常字号下完整放入一页且不超过5个谱行，请改用分页或长页。");
                        foreach(var job in pages.Select((page,index)=>(Page:page,Index:index)).OrderBy(j=>pageReady!=null&&offsets[verse]+j.Index==preferredPage?0:1))
                        {
                            var page=job.Page;int pageIndex=offsets[verse]+job.Index;
                            if (StopRequested()) return CanceledOutput();
                            float contentHeight = score.HeaderHeight + BottomMargin;
                            for (int i = page.Start; i < page.End; i++) contentHeight += heights[i];
                            // 合页固定标准画布；分页仍保留人工切分优先的较高页面，不裁断。
                            using var bitmap = NewBitmap(layout == StructuredScoreLayout.Combined ? PageHeight :
                                Math.Max(PageHeight, checked((int)Math.Ceiling(contentHeight * Scale))));
                            using var canvas = new SKCanvas(bitmap); canvas.Clear(renderStyle==null&&!transparentSurface ? backgroundColor ?? SKColors.White : SKColors.Transparent); canvas.Scale(Scale);
                            DrawBand(canvas, score, 0, score.HeaderHeight, 0, scene:currentScene, outputScale:Scale);
                            float y = score.HeaderHeight;
                            float extraGap = SparsePageGap(renderStyle, page.End - page.Start, contentHeight, Scale);
                            float horizontal = PageBodyOffset(Enumerable.Range(page.Start, page.End - page.Start).Select(i => (score, i)));
                            for (int i = page.Start; i < page.End; i++)
                            {
                                var band = score.Bands[i]; DrawBand(canvas, score, band.Top, band.Bottom, y, horizontal, currentScene, Scale);
                                if (i == page.Start) DrawVerseLabels(canvas, score, i, band.Top, y, lyricColor ?? textColor,
                                    layout == StructuredScoreLayout.Paginated && (pages.Count > 1 || recordings.Count > 1) ?
                                        (pageIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + "." : null, horizontal, currentScene, Scale);
                                y += band.Bottom - band.Top + extraGap;
                            }
                            if (!SavePage(bitmap, Path.Combine(outputDirectory, $"page-{pageIndex + 1:0000}.png"))) return CanceledOutput();
                        }
                    }
                }
                return output.OrderBy(p=>p,StringComparer.Ordinal).ToArray();
            }
            catch
            {
                foreach (string path in output) if (File.Exists(path)) File.Delete(path);
                throw;
            }
            finally { currentScene?.Dispose(); foreach (var score in recordings) score.Dispose(); }
        }

        // 仅分配固定页的净余量；contentHeight 已含页头、原行距和底边距。
        private static float SparsePageGap(StructuredScoreRenderStyle style, int bands, float contentHeight, float scale)
        {
            if (style?.IsAdaptive == true)
            {
                if (bands < 2) return 0;
                float spare = Math.Max(0, style.Snapshot.PageHeight - (float)Math.Ceiling(contentHeight * scale));
                return Math.Min(spare / (bands + 1), style.Snapshot.LyricSizePx * .6f) / scale;
            }
            if (style?.BasePresetId != "large-print-4x3-v2" || bands is not (3 or 4)) return 0;
            var s = style.Snapshot;
            float sparePx = Math.Max(0, s.PageHeight - (float)Math.Ceiling(contentHeight * scale));
            // 留下一份空白在页底，每道新增间隔最多半个歌词字号。
            return Math.Min(sparePx / bands, s.LyricSizePx / 2) / scale;
        }

        private static IReadOnlyList<(int Start, int End)> ReadPageLines(int[] counts, int totalLines)
        {
            if (counts == null || counts.Length == 0 || counts.Any(n => n <= 0) || counts.Sum(n => (long)n) != totalLines)
                throw new ScoreIntegrationException("文件分页数据必须恰好覆盖全部完整谱行，不能漏行或重复；请修改PageLines/CombinedPageLines。");
            var pages = new List<(int, int)>(); int at = 0;
            foreach (int count in counts)
            {
                pages.Add((at, at + count)); at += count;
            }
            return pages;
        }

        private static SKBitmap NewBitmap(int height, StructuredScoreRenderStyle renderStyle = null,bool transparentSurface=false)
        {
            if (height <= 0) throw new ScoreIntegrationException("歌谱高度无效。");
            var bitmap = new SKBitmap(renderStyle?.Snapshot.PageWidth ?? Width, height, SKColorType.Bgra8888, renderStyle==null&&!transparentSurface ? SKAlphaType.Opaque : SKAlphaType.Premul);
            if (bitmap.GetPixels() == IntPtr.Zero) { bitmap.Dispose(); throw new ScoreIntegrationException("无法分配歌谱图像，请使用分页版。"); }
            return bitmap;
        }
        private static float PageBodyOffset(IEnumerable<(ExtendedScoreNotationRenderer.RecordedScore Score, int Index)> rows)
        {
            var items = rows.Where(r => r.Score.BodyCenter.HasValue && r.Score.BodyLeft.HasValue && r.Score.BodyRight.HasValue && r.Index < r.Score.BandInkBounds.Count).ToArray();
            if (items.Length == 0) return 0;
            var bounds = items.Select(r => r.Score.BandInkBounds[r.Index]).Where(b => b.Right > b.Left).ToArray();
            if (bounds.Length == 0) return 0;
            float left = bounds.Min(b => b.Left), right = bounds.Max(b => b.Right);
            float safeLeft = items[0].Score.BodyLeft.Value, safeRight = items[0].Score.BodyRight.Value;
            if (right - left > safeRight - safeLeft) return 0; // 不能为居中裁断已有完整内容。
            float minimum = safeLeft - left, maximum = safeRight - right;
            if (minimum > maximum)
            {
                if (minimum - maximum > .01f) return 0;
                return (minimum + maximum) / 2; // 浮点等宽边界，避免Math.Clamp因数微差抛错。
            }
            return Math.Clamp(items[0].Score.BodyCenter.Value - (left + right) / 2, minimum, maximum);
        }
        private static void DrawBand(SKCanvas canvas, ExtendedScoreNotationRenderer.RecordedScore score, float top, float bottom, float y, float horizontal = 0, StructuredScoreCanvasPage scene = null, float outputScale = 1)
        {
            if (scene != null && score.Elements != null)
                foreach (var element in score.Elements.Where(e => e.AnchorY >= top && e.AnchorY < bottom))
                    scene.Add(element, score.CanvasPrefix, horizontal * outputScale, (y - top) * outputScale, outputScale,
                        new SKRect(0, y * outputScale, 1800 * outputScale, (y + bottom - top) * outputScale),
                        layoutHeader: top == 0 && bottom <= score.HeaderHeight);
            canvas.Save(); canvas.ClipRect(new SKRect(0, y, 1800, y + bottom - top));
            canvas.Translate(horizontal, y - top); canvas.DrawPicture(score.Picture); canvas.Restore();
        }
        private static void DrawVerseLabels(SKCanvas canvas, ExtendedScoreNotationRenderer.RecordedScore score, int band, float top, float y, SKColor? textColor = null, string fallbackLabel = null, float horizontal = 0, StructuredScoreCanvasPage scene = null, float outputScale = 1)
        {
            using var lease=StructuredScoreRenderFontResolver.Acquire(score.LabelFontRole);
            using var font = new SKFont(lease.Face, ExtendedScoreNotationRenderer.ProjectionBodySize);
            using var ink = new SKPaint { Color = textColor ?? SKColors.Black, IsAntialias = true };
            // 一页仅在首个完整谱行标一次节号；后续页也能辨认本节，原始C行不改。
            var labels = score.VerseLabels.Where(l => l.Band == band).ToArray();
            // 大字版不把页码冒充歌词节号；页码由已有分页导航显示，不在未预留的左侧临时画字。
            bool fallback = !score.BodyCenter.HasValue && fallbackLabel != null && !score.VerseLabels.Any(l => l.Text.Length > 0);
            int labelIndex = 0;
            foreach (var label in labels)
            {
                string text = label.Text;
                if (text.Length == 0 && fallback) { text = fallbackLabel; fallback = false; }
                if (text.Length == 0) continue;
                font.Size = label.Size;
                float x = horizontal + label.Right - font.MeasureText(text) - label.Gap * font.Size, baseline = y + label.Y - top;
                if (scene == null) canvas.DrawText(text, x, baseline, font, ink);
                else
                {
                    var records = new List<ScoreCanvasRecording>();
                    try
                    {
                        font.MeasureText(text, out var bounds); bounds.Offset(x, baseline); bounds.Inflate(3, 3);
                        ScoreCanvasRecording.Split(canvas, records, "label", text, bounds, baseline, (target, parts) => ExtendedScoreNotationRenderer.CanvasText(target, parts, text, x, baseline, font, ink, -1, baseline, "label"));
                        scene.Add(records[0], score.CanvasPrefix + "band" + band + ":label" + labelIndex++ + ":", 0, 0, outputScale, new SKRect(0, 0, scene.Width, scene.Height));
                    }
                    finally { foreach (var record in records) record.Dispose(); }
                }
            }
        }
        private static bool Save(SKBitmap bitmap, string path, CancellationToken ct, List<string> output)
        {
            if (ct.IsCancellationRequested) return false;
            // 谱面缓存仍是无损PNG；低压缩级别避免交互路径花时间反复尝试每行滤波。
            using var pixels = bitmap.PeekPixels();
            using var data = pixels.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.None, 1));
            if (data == null) throw new ScoreIntegrationException("歌谱图片编码失败。");
            if (ct.IsCancellationRequested) return false;
            bool created = false;
            try
            {
                using (var stream = new FileStream(path, FileMode.CreateNew)) { created = true; data.SaveTo(stream); }
                if (ct.IsCancellationRequested) { File.Delete(path); return false; }
                output.Add(path);
                return true;
            }
            catch { if (created) File.Delete(path); throw; }
        }

    }
}
