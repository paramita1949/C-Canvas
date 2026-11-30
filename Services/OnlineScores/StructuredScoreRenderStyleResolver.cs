using System;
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
            // 全局选择优先；实体快照仅用于没有全局选择时的旧文件兼容。
            => new(draft ?? Core.ConfigManager.Instance.DefaultScoreRenderStyle ?? song.RenderStyle);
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
