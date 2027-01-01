using System;
using System.Collections.Generic;
using ImageColorChanger.Services.Licensing;
using static ImageColorChanger.Services.Automation.YongMuMcpSchema;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>各业务模块的结构化操作定义。实际执行适配在对应MainWindow.Mcp文件。</summary>
    public static class YongMuWorkspaceTools
    {
        private static object Choice(string description, params string[] values) => new Dictionary<string, object>
            { ["type"] = "string", ["description"] = description, ["enum"] = values };
        private static Dictionary<string, object> Write(IDictionary<string, object> properties)
        {
            var result = new Dictionary<string, object>(properties)
            { ["expectedStateSha256"] = StringProperty("刚读取的模块stateSha256"), ["confirm"] = BooleanProperty("用户明确要求改变画面/播放/采集状态时为true") };
            return result;
        }
        private static Dictionary<string, object> Paging() => new()
        { ["query"] = StringProperty("名称关键词"), ["offset"] = NumberProperty("从0开始，默认0"), ["limit"] = NumberProperty("1–100，默认50") };
        private static Dictionary<string, object> Passage() => new()
        { ["bookId"] = NumberProperty("书卷id 1–66"), ["chapter"] = NumberProperty("章号"), ["startVerse"] = NumberProperty("起始节，默认1"), ["endVerse"] = NumberProperty("结束节，默认同起始节") };
        private static CanvasMcpToolDefinition Read(string name, string description, Dictionary<string, object> props = null, string[] required = null)
            => Tool(name, description, props, required, readOnly: true);
        private static CanvasMcpToolDefinition Action(string name, string description, Dictionary<string, object> props, string[] fields, PremiumFeature[] features = null)
        {
            var required = new List<string>(fields) { "expectedStateSha256", "confirm" };
            return Tool(name, description, Write(props), required, requiredFeatures: features);
        }
        public static IReadOnlyList<CanvasMcpToolDefinition> Library()
        {
            var files = Paging(); files["folderId"] = NumberProperty("可选目录id；0为根目录，省略为所有已导入素材");
            files["fileType"] = Choice("可选素材类型", "image", "video", "audio");
            return new[]
            {
                Read("list_media_folders", "分页查询已导入媒体目录，不扫描磁盘。", Paging()),
                Read("list_media_files", "分页查询已导入素材，支持目录映射、关键词和图片/视频/音频筛选。", files),
                Read("get_media_state", "读取当前素材、播放列表、播放/暂停、音量、进度和稳定状态哈希。进度不进入哈希。"),
                Action("open_media", "按已导入素材id调用文件树同一打开入口。保留幻灯片/歌词未保存、分割和投影保护。", new() { ["mediaId"] = NumberProperty("素材id") }, new[] { "mediaId" }),
                Action("control_media", "控制当前视频/音频播放、暂停、停止、上一首或下一首；图片使用打开入口。返回实际播放器状态。",
                    new() { ["action"] = Choice("播放动作", "play", "pause", "stop", "previous", "next") }, new[] { "action" }),
                Action("seek_media", "设置当前视频/音频进度，0–1；不可用时返回未完成。", new() { ["position"] = NumberProperty("0–1") }, new[] { "position" }),
                Action("set_media_volume", "设置音量0–100并同步原音量控件。", new() { ["volume"] = NumberProperty("整数0–100") }, new[] { "volume" }),
                Action("set_media_play_mode", "设置随机/单曲循环/列表循环，调用原播放模式入口。", new() { ["mode"] = Choice("模式", "Random", "LoopOne", "LoopAll") }, new[] { "mode" })
            };
        }
        public static IReadOnlyList<CanvasMcpToolDefinition> Bible()
        {
            var style = new Dictionary<string, object>
            { ["fontFamily"] = StringProperty("字体"), ["fontSize"] = NumberProperty("字号10–200"), ["lineHeight"] = NumberProperty("行高10–400"),
                ["backgroundColor"] = StringProperty("背景色"), ["textColor"] = StringProperty("经文色"), ["verseNumberColor"] = StringProperty("节号色") };
            return new[]
            {
                Read("list_bible_books", "读取66卷书卷id、名称、简称及章数。"),
                Read("get_bible_state", "读取当前译本、书卷章节、主显示经文、高亮、历史锁定与样式状态。"),
                Read("read_bible_passage", "后台读取当前译本指定章节经文，不切换主画面、不投影。", Passage(), new[] { "bookId", "chapter" }),
                Read("search_bible", "按关键词或拼音搜索当前译本，可限定书卷并分页；不改变当前经文。",
                    new() { ["query"] = StringProperty("搜索词，1–200字"), ["bookId"] = NumberProperty("可选1–66"),
                        ["pinyin"] = BooleanProperty("默认false"), ["offset"] = NumberProperty("默认0"), ["limit"] = NumberProperty("1–100") }, new[] { "query" }),
                Action("show_bible_passage", "调用圣经页面与经文加载共用入口，显示指定范围；已有历史锁定或投影锁时保持原画面。", Passage(), new[] { "bookId", "chapter" }),
                Action("highlight_bible_verse", "按当前显示经文id设置单节高亮，复用原样式和投影同步；selected=false取消高亮。",
                    new() { ["verseId"] = NumberProperty("当前经文id"), ["selected"] = BooleanProperty("是否高亮") }, new[] { "verseId", "selected" }),
                Action("set_bible_version", "切换程序实际提供的译本，重建索引并同步原显示。锁定状态下保持原译本。",
                    new() { ["databaseFile"] = Choice("数据库文件名，以get_bible_state.availableVersions为准", "bible.db", "hehebenfanti.db") }, new[] { "databaseFile" }),
                Action("set_bible_style", "设置圣经字体、字号、行高和颜色，同步原配置与渲染。仅提供要修改的字段。", style, Array.Empty<string>())
            };
        }
        public static IReadOnlyList<CanvasMcpToolDefinition> Projection() => new[]
        {
            Read("get_projection_state", "读取投影启停、尺寸、当前账号投影许可和锁定锚点，不启用投影。"),
            Read("list_projection_screens", "读取原屏幕选择控件的显示器列表、索引及主屏标记。"),
            Action("set_projection_screen", "选择原控件中的目标显示器；当前投影启用时先停用，不选择主显示器。",
                new() { ["screenIndex"] = NumberProperty("list_projection_screens返回的索引") }, new[] { "screenIndex" }),
            Action("set_projection_enabled", "显式启用/停用投影，调用投影按钮同一业务入口和原账号投影策略，不安装驱动。",
                new() { ["enabled"] = BooleanProperty("目标状态") }, new[] { "enabled" }),
            Action("set_projection_lock", "显式设置当前幻灯片投影锁，复用原锁定锚点/视频生命周期；需要幻灯片权限。",
                new() { ["locked"] = BooleanProperty("目标锁定状态") }, new[] { "locked" }, new[] { PremiumFeature.Slides })
        };
        public static IReadOnlyList<CanvasMcpToolDefinition> Ndi() => new[]
        {
            Read("get_ndi_state", "读取NDI总开关、各通道、音频、水印、运行库和连接状态；不启动发送。"),
            Action("set_ndi_enabled", "设置NDI总开关。缺少Runtime时返回未完成，不自动安装或打开下载页。", new() { ["enabled"] = BooleanProperty("目标状态") }, new[] { "enabled" }),
            Action("set_ndi_auto_start", "设置原NDI自动启动偏好，不在本次调用中启用发送。", new() { ["enabled"] = BooleanProperty("是否自动启动") }, new[] { "enabled" }),
            Action("set_ndi_channel", "设置投影/透明/水印通道。字幕通道使用set_caption_ndi，以保留双重功能许可。",
                new() { ["channel"] = Choice("通道", "Slide", "Transparent", "Watermark"), ["enabled"] = BooleanProperty("目标状态") }, new[] { "channel", "enabled" }),
            Read("list_ndi_audio_devices", "枚举当前NDI音频来源设备，不开始采集。", new() { ["source"] = Choice("来源", "system", "input") }, new[] { "source" }),
            Action("set_ndi_audio", "设置NDI声音开关、来源及真实设备id，调用原音频配置入口；采集需用户明确要求。",
                new() { ["enabled"] = BooleanProperty("是否传输声音"), ["source"] = Choice("来源", "system", "input", "none"), ["deviceId"] = StringProperty("可选，从设备目录读取；空字符串使用默认设备") }, new[] { "enabled", "source" }),
            Action("set_ndi_watermark", "设置NDI水印内容、位置、字体、字号和透明度并刷新原通道。",
                new() { ["text"] = StringProperty("水印文字，最多200字"), ["position"] = StringProperty("get_ndi_state返回的当前位置；允许值见watermarkPositions"),
                    ["fontFamily"] = StringProperty("字体"), ["fontSize"] = NumberProperty("10–220"), ["opacity"] = NumberProperty("0–100") }, Array.Empty<string>())
        };
        public static IReadOnlyList<CanvasMcpToolDefinition> Ai() => new[]
        {
            Read("get_ai_panel_state", "读取AI面板可见性、会话与待选项目状态，不返回服务KEY或账户凭据。"),
            Action("open_ai_panel", "打开程序原AI解读面板，不自动选择传道人、开始付费请求或语音采集。", new(), Array.Empty<string>()),
            Action("set_ai_project_context", "按真实幻灯片项目id读取主题，调用原项目解读入口；未选传道人时返回等待状态，不假报已解读。",
                new() { ["projectId"] = NumberProperty("项目id") }, new[] { "projectId" }, new[] { PremiumFeature.Slides })
        };
        public static IReadOnlyList<CanvasMcpToolDefinition> Caption() => new[]
        {
            Read("get_caption_state", "读取字幕开关、音频来源、采集/识别状态、显示和样式，不返回配置KEY。"),
            Action("set_caption_enabled", "显式开始/停止原字幕流程，支持麦克风/系统声音；识别配置缺失时返回未完成，不自动修改账号或KEY。",
                new() { ["enabled"] = BooleanProperty("目标状态"), ["source"] = Choice("启动时必需", "Microphone", "SystemLoopback") }, new[] { "enabled" }),
            Action("set_caption_ndi", "设置字幕NDI通道，同时检查字幕和NDI功能权限。",
                new() { ["enabled"] = BooleanProperty("目标状态") }, new[] { "enabled" }, new[] { PremiumFeature.Ndi }),
            Action("set_caption_style", "设置本地字幕字体/字号/字距/行间距，使用原样式入口并刷新显示。",
                new() { ["fontSize"] = NumberProperty("字幕字号10–100"), ["letterSpacing"] = NumberProperty("字距0–10"), ["lineGap"] = NumberProperty("行间距等级0–10，状态返回实际换算值") }, Array.Empty<string>())
        };
    }
}
