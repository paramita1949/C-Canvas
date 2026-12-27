using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ImageColorChanger.Services.OnlineScores
{
    public sealed record AdaptiveScoreSourcePlacement(int SourceSystem, int Voice, int SourceNote, int DisplayRow, float X, float Y, string Symbol);
    public sealed record AdaptiveScoreCandidateQuality(float FontSize, int LineVariant, int PageCount, int SemanticBreaks, double Badness);

    /// <summary>Immutable native plan: one font for all verses; no cached mutable nodes or Skia resources.</summary>
    public sealed class AdaptiveScoreLayoutPlan
    {
        private readonly StructuredScoreRenderStyle style;
        public string AlgorithmVersion => style.AdaptiveLegacyRepeatLabels
            ? AdaptiveScoreLayoutPlanner.LegacyRepeatAlgorithmVersion : style.AdaptiveLegacyAnnotationLayout
                ? AdaptiveScoreLayoutPlanner.LegacyAnnotationAlgorithmVersion : style.AdaptiveLegacyAnnotationSpace
                    ? AdaptiveScoreLayoutPlanner.LegacyAnnotationSpaceAlgorithmVersion : style.AdaptiveLegacyLeadingLayout
                        ? AdaptiveScoreLayoutPlanner.LegacyLeadingAlgorithmVersion : AdaptiveScoreLayoutPlanner.AlgorithmVersion;
        public string Identity { get; }
        public float EffectiveFontSize => style.Snapshot.LyricSizePx;
        public IReadOnlyList<IReadOnlyList<int>> PageLines { get; }
        public IReadOnlyList<string> BandIdentities { get; }
        public IReadOnlyList<IReadOnlyList<AdaptiveScoreSourcePlacement>> SourceMaps { get; }
        public int PageCount => PageLines.Sum(p => p.Count);
        public int CandidatesMeasured { get; }
        public double PlanningMilliseconds { get; }
        public int SemanticBreaks { get; }
        public IReadOnlyList<AdaptiveScoreCandidateQuality> Candidates { get; }
        internal StructuredScoreRenderStyle EffectiveStyle => style.Clone();
        internal AdaptiveScoreLayoutPlan(StructuredScoreRenderStyle value, int[][] pages, string[] bands,
            AdaptiveScoreSourcePlacement[][] maps, string key, int measured, double ms, int semanticBreaks,
            IReadOnlyList<AdaptiveScoreCandidateQuality> candidates)
        {
            style = value.Clone(); PageLines = Array.AsReadOnly(pages.Select(p => (IReadOnlyList<int>)Array.AsReadOnly(p.ToArray())).ToArray());
            BandIdentities = Array.AsReadOnly(bands.ToArray());
            SourceMaps = Array.AsReadOnly(maps.Select(p => (IReadOnlyList<AdaptiveScoreSourcePlacement>)Array.AsReadOnly(p.ToArray())).ToArray());
            CandidatesMeasured = measured; PlanningMilliseconds = ms;
            SemanticBreaks = semanticBreaks; Candidates = Array.AsReadOnly(candidates.ToArray());
            Identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key + "|" + EffectiveFontSize + "|" +
                value.AdaptiveLineVariant + "|" + string.Join("/", bands) + "|" + string.Join("/", pages.Select(p => string.Join(",", p))))));
        }
    }

    public static class AdaptiveScoreLayoutPlanner
    {
        public const string AlgorithmVersion = "adaptive-native-v1.13";
        internal const string LegacyLeadingAlgorithmVersion = "adaptive-native-v1.12";
        internal const string LegacyRepeatAlgorithmVersion = "adaptive-native-v1.7";
        internal const string LegacyAnnotationAlgorithmVersion = "adaptive-native-v1.9";
        internal const string LegacyAnnotationSpaceAlgorithmVersion = "adaptive-native-v1.11";
        private static readonly object Gate = new();
        private static readonly Dictionary<string, AdaptiveScoreLayoutPlan> Cache = new();
        public static AdaptiveScoreLayoutPlan CreatePlan(string source, StructuredScoreLayout layout, CancellationToken ct,
            bool renderChords = false, StructuredScoreRenderStyle renderStyle = null)
        {
            if (layout == StructuredScoreLayout.LongPage) throw new ScoreIntegrationException("长页固定使用标准版，不进行智能分页规划。");
            renderStyle ??= StructuredScoreRenderStyle.CreatePreset("adaptive-4x3-v1"); renderStyle.Validate();
            if (!renderStyle.IsAdaptive) throw new ScoreIntegrationException("智能规划只能使用adaptive-4x3-v1。");
            bool combined = layout == StructuredScoreLayout.Combined;
            string version = renderStyle.AdaptiveLegacyRepeatLabels ? LegacyRepeatAlgorithmVersion :
                renderStyle.AdaptiveLegacyAnnotationLayout ? LegacyAnnotationAlgorithmVersion :
                renderStyle.AdaptiveLegacyAnnotationSpace ? LegacyAnnotationSpaceAlgorithmVersion :
                renderStyle.AdaptiveLegacyLeadingLayout ? LegacyLeadingAlgorithmVersion : AlgorithmVersion;
            string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version + "|" + source + "|" + combined + "|" + renderChords + "|" + StructuredScoreRenderStyleResolver.GeometryKey(renderStyle))));
            ct.ThrowIfCancellationRequested(); lock (Gate) if (Cache.TryGetValue(key, out var cached)) return cached;
            var watch = Stopwatch.StartNew(); int measured = 0, bestPages = int.MaxValue; double bestCost = double.PositiveInfinity;
            int bestSemanticBreaks = int.MaxValue;
            var candidates = new List<AdaptiveScoreCandidateQuality>();
            StructuredScoreRenderStyle best = null; int[][] bestLines = null; string[] bestBands = null; AdaptiveScoreSourcePlacement[][] bestMaps = null;
            var failures = new List<string>();
            float ceiling = Math.Clamp(Math.Min(renderStyle.Snapshot.NoteSizePx, renderStyle.Snapshot.LyricSizePx), 42.24f, 58);
            var sizes = new[] { 42.24f, 44, 46, 48, 50, 52, 54, 56, 58 }.Where(s => s <= ceiling).Append(ceiling).Distinct().OrderByDescending(s => s).ToArray();
            int verses = combined ? 1 : ExtendedScoreNotationRenderer.VerseCount(source, ct);
            foreach (float size in sizes) for (int variant = 0; variant < 2; variant++)
            {
                ct.ThrowIfCancellationRequested(); measured++;
                var candidate = renderStyle.Clone(); candidate.AdaptiveResolved = true; candidate.AdaptiveLineVariant = variant;
                candidate.Snapshot.NoteSizePx = candidate.Snapshot.LyricSizePx = size;
                candidate.Snapshot.LyricLineGapPx = size + Math.Max(2, renderStyle.Snapshot.LyricLineGapPx - ceiling);
                candidate.Snapshot.NoteLyricGapPx = size + Math.Max(2, renderStyle.Snapshot.NoteLyricGapPx - ceiling);
                int[][] pages = new int[verses][]; string[] bands = new string[verses]; var maps = new AdaptiveScoreSourcePlacement[verses][];
                int pageCount = 0, semanticBreaks = 0; double cost = (58 - size) * .07;
                try
                {
                    for (int v = 0; v < verses; v++)
                    {
                        using var score = ExtendedScoreNotationRenderer.RecordCore(source, combined ? null : v, ct, measureOnly: true, renderChords: renderChords, renderStyle: candidate);
                        var selected = StructuredScoreLayoutRenderer.SelectAutomaticPages(score, candidate);
                        pages[v] = selected.Select(p => p.End - p.Start).ToArray(); bands[v] = score.BandIdentity; maps[v] = score.SourceMap.ToArray();
                        pageCount += selected.Count; cost += score.AdaptiveBadness;
                        semanticBreaks += score.SemanticBreaks;
                        foreach (var page in selected)
                        {
                            float height = score.HeaderHeight + score.Bands.Skip(page.Start).Take(page.End - page.Start).Sum(b => b.Bottom - b.Top);
                            double fill = height * candidate.Snapshot.PageWidth / 1800f / candidate.Snapshot.PageHeight;
                            cost += 2 * Math.Pow(fill - .85, 2) + (page.End - page.Start == 1 && selected.Count > 1 ? 1 : 0);
                        }
                    }
                    candidates.Add(new(size, variant, pageCount, semanticBreaks, cost));
                    if (pageCount < bestPages || pageCount == bestPages && (semanticBreaks < bestSemanticBreaks ||
                        semanticBreaks == bestSemanticBreaks && cost < bestCost))
                    { bestPages = pageCount; bestSemanticBreaks = semanticBreaks; bestCost = cost; best = candidate; bestLines = pages; bestBands = bands; bestMaps = maps; }
                }
                catch (ScoreIntegrationException e) { failures.Add(e.Message); }
            }
            if (best == null) throw new ScoreIntegrationException("智能版所有字号候选均无法完整排版：" + failures.FirstOrDefault());
            watch.Stop(); var result = new AdaptiveScoreLayoutPlan(best, bestLines, bestBands, bestMaps, key, measured, watch.Elapsed.TotalMilliseconds,
                bestSemanticBreaks, candidates);
            lock (Gate) { if (Cache.Count >= 8) Cache.Clear(); Cache[key] = result; } return result;
        }
        internal static StructuredScoreRenderStyle ResolveStyle(string source, StructuredScoreLayout layout, CancellationToken ct, bool chords, StructuredScoreRenderStyle style)
        {
            style = StructuredScoreRenderStyle.ForLayout(style, layout);
            return style?.IsAdaptive == true && !style.AdaptiveResolved ? CreatePlan(source, layout, ct, chords, style).EffectiveStyle : style;
        }
    }
}
