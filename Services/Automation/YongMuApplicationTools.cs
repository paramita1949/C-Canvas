using System.Collections.Generic;
using static ImageColorChanger.Services.Automation.YongMuMcpSchema;

namespace ImageColorChanger.Services.Automation
{
    public static class YongMuApplicationTools
    {
        public static IReadOnlyList<CanvasMcpToolDefinition> GetDefinitions() => new[]
        {
            Tool("get_app_state", "获取窗口、投影和 MCP 桥基础状态。", readOnly: true),
            Tool("get_preview_image", "返回主程序当前预览区域的 PNG 图像，最长边 1600 像素；MCP tools/call 返回 image 内容块。", readOnly: true),
            Tool("get_last_operation_result", "获取最近一次 MCP 工具操作结果。", readOnly: true),
            Tool("get_capabilities", "读取运行时功能模块、内置技能、真实画布尺寸及实际能力边界。连接后优先调用。", readOnly: true),
            Tool("get_module_actions", "按模块读取全部已接入的语义操作、参数、只读/影响标记和当前账号权限；直接调用返回的 tool，不模拟点击。",
                new Dictionary<string, object> { ["module"] = StringProperty("get_capabilities 返回的模块名") }, new[] { "module" }, readOnly: true)
        };
    }
}
