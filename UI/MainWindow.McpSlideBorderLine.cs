using System;
using System.Linq;
using System.Text.Json;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.UI.Controls;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private CanvasMcpToolResponse ExecuteMcpSlideBorderLine(CanvasMcpToolCall call)
        {
            RequireMcpSlideControlTarget(call.Arguments);
            int id = CanvasMcpArguments.GetRequiredInt32(call.Arguments, "elementId");
            var box = _textBoxes.SingleOrDefault(b => b.Data.Id == id)
                ?? throw new InvalidOperationException("文本框不属于当前页面。");
            object State() => new { projectId = _currentTextProject.Id, slideId = _currentSlide.Id,
                elementId = id, style = box.CurrentBorderLineStyle.ToString(), canvas = McpSlides.Canvas() };
            if (call.Tool == "set_slide_border_line_style")
            {
                RequireMcpSlideControlHash(call.Arguments, McpSlideControlHash(State()));
                CheckCanvasMcpSlideWrite(_currentTextProject.Id);
                box.ApplyBorderLineStyle(Enum.Parse<DraggableTextBox.BorderLineStyle>(
                    CanvasMcpArguments.GetRequiredString(call.Arguments, "style"), false));
            }
            var state = State();
            return CanvasMcpToolResponse.Success(call.Tool, "已读取现场边框线型", new { state,
                stateSha256 = McpSlideControlHash(state), saved = false, persistence = "runtime-control-only" });
        }
    }
}
