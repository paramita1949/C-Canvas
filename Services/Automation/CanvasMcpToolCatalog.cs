using System.Collections.Generic;
using System.Linq;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>默认内置模块目录。实际协议目录由运行时注册表提供。</summary>
    public static class CanvasMcpToolCatalog
    {
        public static IReadOnlyList<CanvasMcpToolDefinition> GetToolDefinitions() => YongMuApplicationTools.GetDefinitions()
            .Concat(YongMuTextEditorTools.GetDefinitions()).Concat(YongMuScoreTools.GetDefinitions()).ToArray();
    }

    public sealed class CanvasMcpToolDefinition
    {
        public string Name { get; init; }
        public string Description { get; init; }
        public object InputSchema { get; init; }
    }
}
