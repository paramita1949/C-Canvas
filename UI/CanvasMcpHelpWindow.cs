using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using FontFamily = System.Windows.Media.FontFamily;

namespace ImageColorChanger.UI
{
    /// <summary>面向客户的简明指南；工具与架构说明只保留在开发维护文档。</summary>
    public static class CanvasMcpGuide
    {
        public sealed record Example(string Topic, string Prompt);
        public static Example[] Examples { get; } = new Example[]
        {
            new("歌谱排版", "把这张谱图排成两页，保留歌词。先给我看预览，等我确认再保存。"),
            new("幻灯片", "把下面的讲章整理成 5 页幻灯片，每页一个要点，先给我看大纲。"),
            new("在线搜歌谱", "按歌名查找《奇异恩典》，列出有码谱或原图的版本，标明歌本和曲号。")
        };

        public static FlowDocument CreateDocument()
        {
            var document = new FlowDocument
            {
                FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 15, LineHeight = 26,
                PagePadding = new Thickness(36, 22, 36, 28), TextAlignment = TextAlignment.Left
            };
            document.SetResourceReference(FlowDocument.ForegroundProperty, "BrushMediaDialogText");
            void Title(string title)
            {
                document.Blocks.Add(new Paragraph(new Run(title))
                {
                    FontSize = 21, FontWeight = FontWeights.SemiBold, LineHeight = 32,
                    Margin = new Thickness(0, document.Blocks.Count == 0 ? 0 : 16, 0, 10)
                });
            }
            void Detail(string label, string body)
            {
                var lead = new Run(label + "　") { FontWeight = FontWeights.SemiBold };
                lead.SetResourceReference(Run.ForegroundProperty, "BrushMediaDialogEmphasis");
                var paragraph = new Paragraph(lead) { Margin = new Thickness(0, 0, 0, 12) };
                paragraph.Inlines.Add(new Run(body));
                document.Blocks.Add(paragraph);
            }

            Title("首次连接 AI 客户端");
            Detail("1　启用服务", "在“连接”页点“启用”。看到“已启用”表示本机服务已启动，接下来还要设置 AI 客户端。");
            Detail("2　添加连接", "点“复制配置信息给 AI”。在同一台电脑上，打开可信 AI 客户端的 MCP 设置，添加名为 yongmu 的 Streamable HTTP 服务。按配置填写网址（url）和请求头（Authorization，保留 Bearer 前缀）。不要把 KEY 发到公开对话中。");
            Detail("3　验证连接", "保存后刷新客户端的工具列表，问 AI：“请通过 yongmu 读取当前视图，不要切换画面。”能返回实际状态，才说明连接成功。");
            Title("选择 AI 可以使用的功能");
            Detail("功能模块", "在“功能模块”页勾选要开放的工具，取消勾选即停用，设置会保留。常规、幻灯片、在线搜歌谱等默认勾选。投影控制和 NDI 输出需手动勾选，不会因此启动设备。");
            Detail("刷新工具", "更改后在 AI 客户端刷新工具列表，必要时重新连接。已开始的任务不会自动撤销。通用界面写操作需要勾选全部模块。");
            Title("告诉 AI 你想做什么");
            Detail("歌谱与歌词", "把清晰的谱图交给能识图的 AI，或给出已有曲名和文件夹。说明要调整的分页、间距或歌词，先看预览再保存，无需自己写谱码。");
            Detail("在线搜歌谱", "知道歌名就按歌名查。只记得歌词时，把记得的词用空格隔开，告诉 AI “按歌词找，只看图片”或“只看码谱”。同名歌曲可用歌本和曲号区分。搜索只列出版本，不下载或切换画面。");
            Detail("幻灯片", "提供讲章，指定页数和每页要点。检查预览中的字号和换行后，再让 AI 保存到指定项目。");
            Detail("现场操作", "还可查询经文、查找媒体、控制播放和投影、调整字幕或 NDI。现场使用时，明确告诉 AI 何时可以切换画面。");
            Detail("内置技能", "让 AI 列出当前可用的技能（Skills），按任务读取操作说明。可用功能取决于程序版本和账号权限。登录和文件选择由你在程序中完成。");
            Title("连接遇到问题？");
            Detail("连接不上", "确认两端在同一台电脑。云端服务直接访问 127.0.0.1 找不到你的电脑。旧配置若使用局域网地址，请重新复制配置。切换 Wi-Fi 不影响本机地址。");
            Detail("端口被占用", "关闭占用端口的程序后再点“启用”。程序会保留原地址。若自动启用失败且不想下次再试，点“取消自动启用”。");
            Detail("验证失败", "检查请求头是否完整。若已重置 KEY，请重新启用并更新所有客户端配置。普通重启无需重新配置。");
            Detail("停止连接", "关闭设置窗口不影响服务。退出咏慕投影时服务停止，下次启动会恢复上次选择。要保持关闭，请点“停用”。");
            return document;
        }
    }
}
