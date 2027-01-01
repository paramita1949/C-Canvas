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

        // 客户可直接发给AI的话，与工程工具说明分离；不执行请求、不包含账号或连接信息。
        public static Example[] GetModuleExamples(string module) => module switch
        {
            "application" => new[]
            {
                new Example("看看当前画面", "帮我看看咏慕投影现在显示的是什么，先不要切换画面。"),
                new Example("检查投影状态", "帮我检查现在有没有打开投影，只告诉我结果，不要改变设置。")
            },
            "assistant" => new[]
            {
                new Example("制作前先了解", "先看看咏慕投影里制作幻灯片的使用说明，再把我的讲章整理成大纲，先不要保存。"),
                new Example("先看怎么排谱", "先看看歌谱排版的使用说明，再告诉我这张谱适合分成几页。")
            },
            "online-scores" => new[]
            {
                new Example("按歌名找", "帮我在线找《奇异恩典》的歌谱，先给我看看找到的版本，不要切换画面。"),
                new Example("只记得歌词", "我只记得歌词“奇异恩典 何等甘甜”，帮我在线找这首歌的歌谱图片。"),
                new Example("只找码谱", "帮我在线找《赞美之泉》的码谱，告诉我歌本和曲号，先不要导入。")
            },
            "scores" => new[]
            {
                new Example("把谱图排成两页", "把这张歌谱图整理成两页码谱，保留歌词。先给我看预览，等我确认再保存。"),
                new Example("调整排版", "把这首歌的歌词放大一点，行距拉开，别让音符和歌词挤在一起。先给我看效果。"),
                new Example("保存到指定位置", "这个预览可以了，把码谱保存为《奇异恩典》，放到我指定的文件夹里，不要覆盖同名文件。")
            },
            "slides" => new[]
            {
                new Example("在原项目里制作", "先找“项目1”，在里面把下面的讲章做成5页幻灯片。保留旧页，追加新页；标题和正文要显示完整，做完保存并给我看预览。"),
                new Example("替换指定旧页", "在“项目1”里，用下面的内容替换第2、3页，其他页不动。我确认替换这两页，完成后保存并给我看预览。"),
                new Example("修改文字", "把“项目1”第1页的标题改成金色、微软雅黑，正文改成白色，其他内容不动。保存后给我看效果。"),
                new Example("更换背景图", "把“项目1”第2页的背景换成这张图片，保留文字，调整到清楚易读，先给我看效果，不要投影。"),
                new Example("使用视频背景", "把这段视频用作“项目1”第3页的背景，循环播放并静音，保留原来的文字，完成后给我看预览。"),
                new Example("添加滚动通知", "在“项目1”第1页底部加一条通知：“聚会结束后请留步”。让它从右向左滚动，别遮住正文，保存后给我看效果。")
            },
            "text-editor" => new[]
            {
                new Example("改标题文字", "把当前页的标题改成“欢迎参加聚会”，其他文字和位置保持不变。"),
                new Example("挪开遮挡的文字", "把当前选中的文本框往下挪一点，别挡住上面的标题，其他文本框不动。"),
                new Example("改完保存", "把当前选中的文字改成“聚会结束后请留步”，再保存当前页面。")
            },
            "lyrics" => new[]
            {
                new Example("找已有歌曲", "在本地歌曲库里找《奇异恩典》，先告诉我有没有，不要打开或播放。"),
                new Example("录入歌词", "把下面的歌词保存成一首名为《赞美诗》的歌曲，先不要播放。"),
                new Example("调整歌词显示", "打开《奇异恩典》，把歌词字号设为48、居中，每页显示两行，改好后保存。")
            },
            "media" => new[]
            {
                new Example("找本地视频", "在已导入的媒体里找名字包含“聚会”的视频，先列出来，不要播放。"),
                new Example("调音量和暂停", "把当前视频的音量调到30，然后暂停播放。"),
                new Example("循环播放", "把当前音频设成单曲循环，然后开始播放。")
            },
            "bible" => new[]
            {
                new Example("先查经文", "帮我查约翰福音3章16节，先把经文发给我，不要切换当前画面。"),
                new Example("显示经文", "把诗篇23篇显示在咏慕投影的主画面上，先不要打开投影。"),
                new Example("让经文更清楚", "把经文字号调到48，背景改成深蓝色，经文改成白色。")
            },
            "projection" => new[]
            {
                new Example("先看可用屏幕", "帮我看看有哪些屏幕可以用来投影，先不要打开投影。"),
                new Example("投到第二块屏幕", "选择第二块屏幕，开始投影当前画面。"),
                new Example("停止投影", "现在停止投影，保留电脑上的编辑内容。")
            },
            "transport" => new[]
            {
                new Example("录下当前操作", "开始录制当前画面的操作，等我说停止时再结束录制。"),
                new Example("停止录制", "现在停止录制，先不要播放。"),
                new Example("播放两遍", "把播放次数设成2次，再播放刚才录制的内容。")
            },
            "ndi" => new[]
            {
                new Example("先检查连接", "帮我看看NDI现在是否开启、有没有连接，先不要改变设置。"),
                new Example("发送当前画面", "开启NDI，打开投影画面通道，先不要传送声音。"),
                new Example("添加水印", "把NDI水印文字改成“欢迎参加聚会”，透明度设成50。")
            },
            "caption" => new[]
            {
                new Example("把讲话变成字幕", "开始实时字幕，用麦克风收音，把我接下来的讲话显示成字幕。"),
                new Example("把字幕放大", "把实时字幕的字号调到40，行间距拉开一点。"),
                new Example("停止字幕", "现在停止实时字幕。")
            },
            "ai-panel" => new[]
            {
                new Example("打开解读面板", "打开咏慕投影里的AI解读面板，先不要开始解读。"),
                new Example("选择要解读的项目", "把“项目1”作为AI解读的内容；如果还需要选择传道人，先等我在程序里选好。")
            },
            "split" => new[]
            {
                new Example("左右分开放图", "把当前画面分成左右两块，左边放第一张图片，右边放第二张图片，先不要投影。"),
                new Example("只换一边的图", "把右边那一块换成这张图片，左边保持不变。"),
                new Example("恢复单画面", "把当前画面恢复成不分割的显示方式。")
            },
            "transfer" => new[]
            {
                new Example("导出幻灯片", "把“项目1”导出成HDP文件，保存到我指定的位置，不要覆盖已有文件。"),
                new Example("导入幻灯片", "把这个HDP文件导入咏慕投影，保留现有项目，先不要打开或投影。"),
                new Example("导出歌词", "把《奇异恩典》的歌词导出到我指定的位置，不要覆盖已有文件。")
            },
            "ui-actions" => new[]
            {
                new Example("看看当前窗口", "帮我看看当前窗口有哪些可以使用的按钮，先不要点击。"),
                new Example("打开指定界面", "打开歌词编辑界面，先不要修改或播放内容。")
            },
            _ => System.Array.Empty<Example>()
        };

        public static FlowDocument CreateDocument()
        {
            var document = new FlowDocument
            {
                FontFamily = new FontFamily("Microsoft YaHei UI"), FontSize = 15, LineHeight = 26,
                PagePadding = new Thickness(36, 22, 36, 28), TextAlignment = TextAlignment.Left,
                ColumnWidth = double.PositiveInfinity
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
            Detail("1　启用服务", "连接页直接列出当前本机和局域网地址，点“启用”即可，无需选择网卡或填写地址。");
            Detail("2　添加连接", "点“复制配置信息给AI”，将整段发给AI，让它根据客户端所在电脑选择地址并填写连接配置。同机用127.0.0.1，另一台电脑用可访问的局域网地址；本机和局域网都只需连接地址，无需KEY。");
            Detail("局域网连接", "另一台电脑需要能访问列出的局域网地址，并由你放行监听端口的防火墙规则。不同子网还需路由互通；127地址只指向客户端自身。地址变化后停用再启用，重新复制配置。");
            Detail("3　验证连接", "保存后刷新客户端的工具列表，问 AI：“请通过 yongmu 读取当前视图，不要切换画面。”能返回实际状态，才说明连接成功。");
            Title("选择 AI 可以使用的功能");
            Detail("功能模块", "在“功能模块”页勾选要让AI使用的功能，取消勾选即停用，设置会保留。常规、幻灯片、在线搜歌谱等默认勾选。投影控制和 NDI 输出需手动勾选，不会因此启动设备。");
            Detail("这样对AI说", "点击左侧功能名，右侧看“可以这样对AI说”。复制一句发给AI，把项目名、歌名和内容换成自己的。功能名右边的胶囊开关点击一次即可启用或停用，未开通的功能开关置灰。更改后在AI客户端刷新连接。");
            Detail("刷新工具", "更改后在 AI 客户端刷新工具列表，必要时重新连接。通用界面操作只需勾选自身和目标功能模块，不需要全选；账号许可仍会逐次核验。已保存的修改不会自动撤销。");
            Title("告诉 AI 你想做什么");
            Detail("歌谱与歌词", "把清晰的谱图交给能识图的 AI，或给出已有曲名和文件夹。说明要调整的分页、间距或歌词，先看预览再保存，无需自己写谱码。");
            Detail("在线搜歌谱", "知道歌名就按歌名查。只记得歌词时，把记得的词用空格隔开，告诉 AI “按歌词找，只看图片”或“只看码谱”。同名歌曲可用歌本和曲号区分。搜索只列出版本，不下载或切换画面。");
            Detail("幻灯片", "提供讲章并说明项目名、页数和每页要点。AI先搜索项目，存在就在该项目里制作，不自行另建标题名称的项目。默认保留旧页并追加；需要替换旧页时，明确说替换哪些页，AI核对确认后处理。完成后自动保存和生成缩略图，再检查预览。");
            Detail("阅读说明", "右侧滚动条始终显示，可拖动滚动块或滚动鼠标继续阅读；点击说明正文后，Page Down、Page Up、Home和End也可翻阅。");
            Detail("现场操作", "还可查询经文、查找媒体、控制播放和投影、调整字幕或 NDI。现场使用时，明确告诉 AI 何时可以切换画面。");
            Detail("内置技能", "让 AI 列出当前可用的技能（Skills），按任务读取操作说明。可用功能取决于程序版本和账号权限。登录和文件选择由你在程序中完成。");
            Title("连接遇到问题？");
            Detail("连接不上", "检查客户端使用的是本机地址还是网卡地址。同机连接用127地址；另一台电脑用网卡地址，并检查路由和防火墙。切换Wi-Fi不影响本机地址，局域网地址变化后重新复制配置。");
            Detail("端口被占用", "关闭占用端口的程序后再点“启用”。程序会保留原地址。若自动启用失败且不想下次再试，点“取消自动启用”。");
            Detail("验证失败", "本机和局域网都无需KEY。请核对连接地址、登录状态和模块权限；切换账号后重新启用。普通重启无需重新配置。");
            Detail("停止连接", "关闭设置窗口不影响服务。退出咏慕投影时服务停止，下次启动会恢复上次选择。要保持关闭，请点“停用”。");
            return document;
        }
    }
}
