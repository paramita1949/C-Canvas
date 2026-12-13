using System.Collections.Generic;
using static ImageColorChanger.Services.Automation.YongMuMcpSchema;

namespace ImageColorChanger.Services.Automation
{
    public static class YongMuTextEditorTools
    {
        public static IReadOnlyList<CanvasMcpToolDefinition> GetDefinitions() => new[]
        {
            Tool("get_text_editor_state", "获取当前幻灯片项目、当前页和文本框列表。"),
            Tool("select_textbox", "按文本框 id 选中一个幻灯片文本框。", new Dictionary<string, object>
                {
                    ["id"] = NumberProperty("文本框 id")
                }, new[] { "id" }),
            Tool("move_textbox", "按文本框 id 移动到指定画布坐标。", new Dictionary<string, object>
                {
                    ["id"] = NumberProperty("文本框 id"),
                    ["x"] = NumberProperty("目标 X 坐标"),
                    ["y"] = NumberProperty("目标 Y 坐标")
                }, new[] { "id", "x", "y" }),
            Tool("enter_textbox_edit_mode", "按文本框 id 进入编辑模式。", new Dictionary<string, object>
                {
                    ["id"] = NumberProperty("文本框 id"),
                    ["selectAll"] = BooleanProperty("是否全选文本")
                }, new[] { "id" }),
            Tool("set_textbox_text", "按文本框 id 设置纯文本内容。", new Dictionary<string, object>
                {
                    ["id"] = NumberProperty("文本框 id"),
                    ["text"] = StringProperty("新的纯文本内容")
                }, new[] { "id", "text" }),
            Tool("save_text_editor_state", "保存当前幻灯片文本编辑器状态。")
        };
    }
}
