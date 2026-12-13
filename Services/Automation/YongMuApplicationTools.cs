using System.Collections.Generic;
using static ImageColorChanger.Services.Automation.YongMuMcpSchema;

namespace ImageColorChanger.Services.Automation
{
    public static class YongMuApplicationTools
    {
        public static IReadOnlyList<CanvasMcpToolDefinition> GetDefinitions() => new[]
        {
            Tool("get_app_state", "获取窗口、投影和 MCP 桥基础状态。"),
            Tool("get_preview_image", "返回主程序当前预览区域的 PNG 图像，最长边 1600 像素；MCP tools/call 返回 image 内容块。"),
            Tool("get_last_operation_result", "获取最近一次 MCP 工具操作结果。")
        };
    }
}
