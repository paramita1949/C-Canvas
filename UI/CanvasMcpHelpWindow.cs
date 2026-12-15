using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using FontFamily = System.Windows.Media.FontFamily;

namespace ImageColorChanger.UI
{
    /// <summary>面向客户的简明指南；工具与架构说明只保留在开发维护文档。</summary>
    public static class CanvasMcpGuide
    {
        public static FlowDocument CreateDocument()
        {
            var document = new FlowDocument
            {
                FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 16, LineHeight = 28,
                PagePadding = new Thickness(8, 8, 18, 8), TextAlignment = TextAlignment.Left
            };
            document.SetResourceReference(FlowDocument.ForegroundProperty, "BrushMediaDialogText");
            void Step(string title, string body)
            {
                document.Blocks.Add(new Paragraph(new Run(title))
                { FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 10) });
                document.Blocks.Add(new Paragraph(new Run(body)) { Margin = new Thickness(0, 0, 0, 22) });
            }
            Step("01  连接一次", "从“文件 → MCP”打开连接窗口，点击“启用”，复制连接信息给 AI 助手。重启保留 KEY；重启程序后，只需重新启用。");
            Step("02  把图片或想法发给 AI", "把清晰的歌谱图片复制给 AI，或直接说你想做什么。AI 会帮你编写、检查并创建，你不需要学习谱码。已有歌谱无需打开，告诉 AI 曲名或文件夹及想调整的内容；先看预览，确认后后台保存。看不清的地方，AI 会向你确认。");
            Step("03  完成后，直接打开", "创建成功后，AI 会告诉你：已创建的名称、保存位置，以及在程序哪里打开。你只需按它给的位置打开查看。");
            return document;
        }
    }
}
