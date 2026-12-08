using ImageColorChanger.Services.Images;

namespace ImageColorChanger.Services.OnlineScores
{
    /// <summary>码谱只声明展示需求，不管理原图配置、窗口变换或投影尺寸。</summary>
    public static class StructuredScorePresentationPolicy
    {
        public static bool UsesOriginalMode(StructuredScoreDocument document) =>
            document?.Layout is StructuredScoreLayout.Paginated or StructuredScoreLayout.Combined;

        public static OriginalImageContent Content(StructuredScoreDocument document) => document == null
            ? OriginalImageContent.Image : UsesOriginalMode(document)
                ? OriginalImageContent.ScorePage : OriginalImageContent.LongScore;
    }
}
