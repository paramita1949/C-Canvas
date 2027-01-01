using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ImageColorChanger.Services.OnlineScores
{
    /// <summary>每个作业冻结一次；外部只能取得副本，不共享可变几何或Skia资源。</summary>
    public sealed class ResolvedScoreRenderStyle
    {
        private readonly StructuredScoreRenderStyle value;
        public bool IsLegacy => value == null;
        public StructuredScoreRenderStyle Snapshot => value?.Clone();
        public string GeometryKey { get; }
        internal ResolvedScoreRenderStyle(StructuredScoreRenderStyle style)
        { value=StructuredScoreRenderStyle.ForCurrentEngine(style);value?.Validate(); GeometryKey=StructuredScoreRenderStyleResolver.GeometryKey(value); }
    }
    public static class StructuredScoreRenderStyleResolver
    {
        public static ResolvedScoreRenderStyle Resolve(StructuredScoreDocument song, StructuredScoreRenderStyle draft=null)
        {
            // 草稿/作业冻结优先；已保存的文件夹配置统一作用于同目录歌曲。
            // 未配置的目录仍兼容显式单曲样式，旧人工几何继续由原生链路重现。
            var config = Core.ConfigManager.Instance;
            var style = draft ?? config.GetSavedStructuredScoreFolderRenderStyle(song.OriginPath) ??
                (song.UseEmbeddedRenderStyle ? song.RenderStyle : null) ??
                config.GetStructuredScoreFolderRenderStyle(song.OriginPath);
            style = StructuredScoreRenderStyle.ForLayout(style, song.Layout);
            if (style?.IsAdaptive == true)
            {
                bool manual = song.Layout == StructuredScoreLayout.Paginated && song.PageLinesManual == true ||
                    song.Layout == StructuredScoreLayout.Combined && song.CombinedPageLinesManual == true;
                if (manual && song.RenderRevision != StructuredScoreDocument.CurrentRenderRevision)
                {
                    var legacy = style.Clone();
                    // The prior engine rendered valid manual cuts with v1.7 geometry,
                    // even when its document revision had already advanced to v2.65.
                    if (song.RenderRevision == "native-score-v2.68-adaptive-annotation-ink-space")
                        legacy.AdaptiveLegacyLeadingLayout = true;
                    else if (song.RenderRevision == "native-score-v2.67-adaptive-annotation-arc-clearance")
                        legacy.AdaptiveLegacyAnnotationSpace = true;
                    else legacy.AdaptiveLegacyRepeatLabels = true;
                    style = legacy;
                }
                else if (song.CanvasEdits?.GetMatchingPortable(song, style) == null && song.CanvasEdits?.Profiles.Values.Any(p => p.Count > 0) == true)
                {
                    var legacy = style.Clone(); legacy.AdaptiveLegacyRepeatLabels = true;
                    if (song.CanvasEdits.HasEdits(StructuredScoreCanvasEdits.Key(song, legacy))) style = legacy;
                    else
                    {
                        legacy = style.Clone(); legacy.AdaptiveLegacyAnnotationLayout = true;
                        if (song.CanvasEdits.HasEdits(StructuredScoreCanvasEdits.Key(song, legacy))) style = legacy;
                        else
                        {
                            legacy = style.Clone(); legacy.AdaptiveLegacyAnnotationSpace = true;
                            if (song.CanvasEdits.HasEdits(StructuredScoreCanvasEdits.Key(song, legacy))) style = legacy;
                            else
                            {
                                legacy = style.Clone(); legacy.AdaptiveLegacyLeadingLayout = true;
                                if (song.CanvasEdits.HasEdits(StructuredScoreCanvasEdits.Key(song, legacy))) style = legacy;
                            }
                        }
                    }
                }
            }
            return new(style);
        }
        public static string GeometryKey(StructuredScoreRenderStyle style)
        {
            if(style==null)return "legacy-1440-v1";style.Validate();
            using var title=StructuredScoreRenderFontResolver.Acquire(style.Snapshot.FontRoles.Title);
            using var lyrics=StructuredScoreRenderFontResolver.Acquire(style.Snapshot.FontRoles.Lyrics);
            using var notes=StructuredScoreRenderFontResolver.Acquire(style.Snapshot.FontRoles.Notes);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(style)+"|"+title.Fingerprint+"|"+lyrics.Fingerprint+"|"+notes.Fingerprint)));
        }
    }
}
