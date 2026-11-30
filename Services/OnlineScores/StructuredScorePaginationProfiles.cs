using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace ImageColorChanger.Services.OnlineScores
{
    /// <summary>同一首谱在一种排版几何、和弦选项和显示模式下的手动切点。</summary>
    [System.Reflection.Obfuscation(Exclude = true, ApplyToMembers = true)]
    public sealed record StructuredScoreManualCuts(string GeometryKey, int[][] Lines);

    internal static class StructuredScorePaginationProfiles
    {
        private static string ProfileOf(string signature)
        {
            if (signature?.StartsWith("layout:", StringComparison.Ordinal) != true) return null;
            int end = signature.IndexOf("|bands:", StringComparison.Ordinal);
            return end > 7 ? signature[7..end] : null;
        }

        internal static void Restore(StructuredScoreDocument doc, string geometry)
        {
            if (doc.ManualPaginationProfiles == null) return;
            RestoreMode(StructuredScoreLayout.Paginated, doc.PageLinesGeometryKey, doc.PageLinesManual, doc.PageLines != null);
            RestoreMode(StructuredScoreLayout.Combined, doc.CombinedPageLinesGeometryKey, doc.CombinedPageLinesManual, doc.CombinedPageLines != null);

            void RestoreMode(StructuredScoreLayout mode, string signature, bool? manual, bool hasLines)
            {
                // A matching live slot may contain an edit or an explicit reset that has not yet been saved.
                if (signature == geometry || ProfileOf(signature) == geometry || signature == null && hasLines && manual != false) return;
                if (!doc.ManualPaginationProfiles.TryGetValue(mode + "/" + geometry, out var cuts) ||
                    ProfileOf(cuts?.GeometryKey) != geometry || !Valid(cuts.Lines, mode)) return;
                if (mode == StructuredScoreLayout.Paginated)
                {
                    doc.PageLines = cuts.Lines; doc.PageLinesGeometryKey = cuts.GeometryKey; doc.PageLinesManual = true;
                }
                else
                {
                    doc.CombinedPageLines = cuts.Lines[0]; doc.CombinedPageLinesGeometryKey = cuts.GeometryKey; doc.CombinedPageLinesManual = true;
                }
            }
        }

        private static bool Valid(int[][] lines, StructuredScoreLayout mode) =>
            lines is { Length: > 0 and <= 16 } && (mode != StructuredScoreLayout.Combined || lines.Length == 1) &&
            lines.All(row => row is { Length: > 0 and <= 6000 } && row.All(n => n is > 0 and <= 6000));

        // Copy-on-write: background renders and editor drafts may share a previously published dictionary.
        internal static void Collect(StructuredScoreDocument doc, StructuredScoreDocument stored = null)
        {
            var previous = stored != null ? stored.ManualPaginationProfiles : doc.ManualPaginationProfiles;
            var profiles = previous != null ? new Dictionary<string, StructuredScoreManualCuts>(previous) : new();
            if (stored != null) Capture(stored, migrate: true);
            Capture(doc, migrate: false);
            doc.ManualPaginationProfiles = profiles.Count == 0 ? null : profiles;

            void Capture(StructuredScoreDocument source, bool migrate)
            {
                Store(StructuredScoreLayout.Paginated, source.PageLinesManual, source.PageLinesGeometryKey, source.PageLines);
                Store(StructuredScoreLayout.Combined, source.CombinedPageLinesManual, source.CombinedPageLinesGeometryKey,
                    source.CombinedPageLines == null ? null : new[] { source.CombinedPageLines });

                void Store(StructuredScoreLayout mode, bool? manual, string signature, int[][] lines)
                {
                    // Bind an old explicitly manual plan to the geometry carried by its own file.
                    // Unknown-origin numbers still go through the document's existing migration policy.
                    if (migrate && manual == true && (signature == null || signature.StartsWith("bands:", StringComparison.Ordinal)) && Valid(lines, mode))
                    {
                        var style = StructuredScoreRenderStyle.ForCurrentEngine(source.RenderStyle);
                        string bands = StructuredScoreLayoutRenderer.BandIdentity(source.Notation, mode, CancellationToken.None, source.RenderChords, style);
                        if (StructuredScoreDocument.ManualPaginationMatches(signature, bands, source.RenderChords, style))
                            signature = StructuredScoreDocument.ManualPaginationGeometryKey(bands, source.RenderChords, style);
                    }
                    string owner = ProfileOf(signature);
                    if (owner != null && manual != false && Valid(lines, mode))
                    {
                        var key = mode + "/" + owner;
                        if (migrate || mode == source.Layout || !profiles.ContainsKey(key))
                            profiles[key] = new(signature, lines);
                    }
                    else if (!migrate && mode == source.Layout && manual == false && signature != null)
                        profiles.Remove(mode + "/" + signature);
                }
            }
        }
    }
}
