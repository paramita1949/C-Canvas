using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using ImageColorChanger.Services.Licensing;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>默认内置模块目录。实际协议目录由运行时注册表提供。</summary>
    public static class CanvasMcpToolCatalog
    {
        public static IReadOnlyList<CanvasMcpToolDefinition> GetToolDefinitions() => YongMuApplicationTools.GetDefinitions()
            .Concat(YongMuTextEditorTools.GetDefinitions()).Concat(YongMuSlideTools.GetDefinitions()).Concat(YongMuSlideControlTools.GetDefinitions()).Concat(YongMuSlidePreviewTools.GetDefinitions())
            .Concat(YongMuScoreTools.GetDefinitions()).Concat(YongMuAssistantTools.GetDefinitions())
            .Concat(YongMuWorkspaceTools.Library()).Concat(YongMuWorkspaceTools.Bible()).Concat(YongMuWorkspaceTools.Projection())
            .Concat(YongMuWorkspaceTools.Ndi()).Concat(YongMuWorkspaceTools.Ai()).Concat(YongMuWorkspaceTools.Caption())
            .Concat(YongMuUiActionTools.GetDefinitions()).Concat(YongMuCompletionTools.Lyrics()).Concat(YongMuCompletionTools.Transport())
            .Concat(YongMuCompletionTools.Split()).Concat(YongMuCompletionTools.Transfer()).ToArray();
    }

    public sealed class CanvasMcpToolDefinition
    {
        public string Name { get; init; }
        public string Description { get; init; }
        public object InputSchema { get; init; }
        public CanvasMcpToolAnnotations Annotations { get; init; }
        [JsonIgnore]
        public IReadOnlyList<PremiumFeature> RequiredFeatures { get; init; } = System.Array.Empty<PremiumFeature>();
    }

    public sealed record CanvasMcpToolAnnotations(bool ReadOnlyHint, bool DestructiveHint, bool IdempotentHint, bool OpenWorldHint);
}
