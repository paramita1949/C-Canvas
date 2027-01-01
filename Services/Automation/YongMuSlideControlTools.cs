using System.Collections.Generic;
using static ImageColorChanger.Services.Automation.YongMuMcpSchema;

namespace ImageColorChanger.Services.Automation
{
    public static class YongMuSlideControlTools
    {
        public static readonly string[] Layouts = { "TitleSubtitle", "SectionTitleCentered", "TitleBody", "TitleTopOnly", "BodyKeyPoints" };
        public static readonly string[] PopupTypes = { "FadeOnly", "TopPush", "BottomPush", "TopReveal", "BottomReveal", "ZoomIn" };
        private static object Choice(params string[] values) => new Dictionary<string, object> { ["type"] = "string", ["enum"] = values };
        private static object Range(double min, double max, bool integer = false) => new Dictionary<string, object>
            { ["type"] = integer ? "integer" : "number", ["minimum"] = min, ["maximum"] = max };
        private static Dictionary<string, object> Target() => new Dictionary<string, object>
        {
            ["projectId"] = Range(1, int.MaxValue, true), ["slideId"] = Range(1, int.MaxValue, true)
        };
        public static IReadOnlyList<CanvasMcpToolDefinition> GetDefinitions()
        {
            var settings = new Dictionary<string, object>
            {
                ["ratio"] = Choice("16:9", "4:3"), ["theme"] = Choice("Dark", "Light"),
                ["projectionAnimationEnabled"] = BooleanProperty("启用投影动画"),
                ["projectionAnimationOpacity"] = Range(0, 1), ["projectionAnimationDuration"] = Range(100, 3000, true),
                ["biblePopupAnimationEnabled"] = BooleanProperty("启用经文弹窗动画"),
                ["biblePopupAnimationOpacity"] = Range(0, 1), ["biblePopupAnimationDuration"] = Range(100, 3000, true),
                ["biblePopupAnimationType"] = Choice(PopupTypes)
            };
            var set = new Dictionary<string, object>
            {
                ["expectedStateSha256"] = StringProperty("get_slide_settings 返回的状态哈希"),
                ["confirmGlobalRatioChange"] = BooleanProperty("明确确认比例影响所有项目的实际画布"),
                ["settings"] = new Dictionary<string, object> { ["type"] = "object", ["properties"] = settings, ["additionalProperties"] = false, ["minProperties"] = 1 }
            };
            var apply = Target();
            apply["layout"] = Choice(Layouts);
            apply["expectedStateSha256"] = StringProperty("get_slide_state 返回的页面哈希");
            apply["confirmReplace"] = BooleanProperty("明确确认替换当前页面全部文本框");
            var notice = Target(); notice["elementId"] = Range(1, int.MaxValue, true);
            var borderLine = new Dictionary<string, object>(notice);
            borderLine["expectedStateSha256"] = StringProperty("get_slide_border_line_style 返回的现场状态哈希");
            borderLine["style"] = Choice("Solid", "Dashed", "Dotted", "DashDot", "LongDash");
            var control = new Dictionary<string, object>(notice);
            control["action"] = Choice("start", "stop", "show", "hide");
            control["expectedStateSha256"] = StringProperty("get_slide_notice_runtime 返回的控制状态哈希，不含持续变化的计时与偏移");
            var definitions = new List<CanvasMcpToolDefinition>
            {
                Tool("get_slide_border_line_style", "读取当前文本框的边框线型；原功能为现场控件状态，非HDP持久化字段。", notice, new[] { "projectId", "slideId", "elementId" }, readOnly: true),
                Tool("set_slide_border_line_style", "调用原文本框线型入口；仅改变当前控件，不声称已保存或可导出。", borderLine, new[] { "projectId", "slideId", "elementId", "expectedStateSha256", "style" }),
                Tool("get_slide_fonts", "查询本机 WPF 字体和程序字体服务实际解析的字体族，不修改字体选择。", readOnly: true),
                Tool("get_slide_settings", "读取真实全局画布比例、仅新建页生效的默认主题、投影和经文弹窗动画及状态哈希。", readOnly: true),
                Tool("set_slide_settings", "保存白名单全局设置；比例不是每项目设置，需明确全局确认；编辑和投影期间受保护。", set, new[] { "expectedStateSha256", "settings" }),
                Tool("list_slide_layouts", "列出原程序五种正式版式。", readOnly: true),
                Tool("apply_slide_layout", "对已打开的匹配页面调用正式版式入口；confirmReplace明确确认替换文本框，保留后台哈希及本地编辑保护，不重复弹窗。", apply, new[] { "projectId", "slideId", "layout", "expectedStateSha256", "confirmReplace" }, destructive: true),
                Tool("get_slide_notice_runtime", "读取当前页指定通知的真实运行、计时及投影隐藏状态。", notice, new[] { "projectId", "slideId", "elementId" }, readOnly: true),
                Tool("control_slide_notice", "通过原通知按钮入口启动、停止、显示或隐藏，核对实际按钮目标；单页唯一通知无需预先选择；显示隐藏为全页通知开关。", control, new[] { "projectId", "slideId", "elementId", "action", "expectedStateSha256" })
            };
            var live = Target();
            live["expectedStateSha256"] = StringProperty("对应现场状态的稳定哈希");
            live["confirm"] = BooleanProperty("明确确认现场操作");
            var video = new Dictionary<string, object>(live);
            video["action"] = Choice("play", "pause", "stop", "seek");
            video["positionSeconds"] = Range(0, 864000);
            var close = new Dictionary<string, object>(live);
            close["saveChanges"] = BooleanProperty("保存未提交的本地编辑；false 时保留未保存内容并停止关闭");
            var bible = new Dictionary<string, object>(live);
            bible["bookId"] = Range(1, 66, true); bible["chapter"] = Range(1, 150, true);
            bible["startVerse"] = Range(1, 176, true); bible["endVerse"] = Range(1, 176, true);
            bible["expectedStyleSha256"] = StringProperty("get_bible_insert_style 的配置哈希");
            var popup = new Dictionary<string, object>(bible); popup["action"] = Choice("show", "hide", "state");
            definitions.Add(Tool("get_slide_live_state", "读取已打开页面、未保存编辑、投影目标及现场哈希。", Target(), new[] { "projectId", "slideId" }, readOnly: true));
            definitions.Add(Tool("close_slide_project", "通过共用保存/关闭 Task 入口关闭项目，不丢弃未保存编辑、不关闭主窗口。", close, new[] { "projectId", "slideId", "expectedStateSha256", "confirm", "saveChanges" }));
            definitions.Add(Tool("get_slide_video_state", "读取编辑画布背景视频的真实生命周期，不读取主媒体播放器。", Target(), new[] { "projectId", "slideId" }, readOnly: true));
            definitions.Add(Tool("control_slide_video", "控制背景 MediaElement；requested 与实际解码/位置状态分开返回。", video, new[] { "projectId", "slideId", "expectedStateSha256", "action" }));
            definitions.Add(Tool("refresh_slide_projection", "调用原立即更新投影入口；只更新已开启且目标匹配的投影。", live, new[] { "projectId", "slideId", "expectedStateSha256", "confirm" }));
            definitions.Add(Tool("insert_slide_bible", "固定项目页一次事务插入经文，复用原样式与构造入口，不切换 UI、不模拟预览。", bible, new[] { "projectId", "slideId", "expectedStateSha256", "expectedStyleSha256", "bookId", "chapter", "startVerse", "endVerse" }));
            definitions.Add(Tool("get_bible_insert_style", "回读原经文插入/弹窗全部配置字段及哈希。", readOnly: true));
            definitions.Add(Tool("set_bible_insert_style", "白名单校验全部配置，在原配置表一次事务保存并回读。", new Dictionary<string, object>
            {
                ["expectedStateSha256"] = StringProperty("配置哈希"),
                ["settings"] = new Dictionary<string, object> { ["type"] = "object", ["properties"] = BibleStyleProperties(), ["additionalProperties"] = false, ["minProperties"] = 1 }
            }, new[] { "expectedStateSha256", "settings" }));
            definitions.Add(Tool("control_slide_bible_popup", "通过原经文弹窗入口显示/隐藏并回读现场状态；state 仅读取。", popup, new[] { "projectId", "slideId", "action" }));
            foreach (var definition in definitions)
                ((Dictionary<string, object>)definition.InputSchema)["additionalProperties"] = false;
            return definitions;
        }

        private static Dictionary<string, object> BibleStyleProperties()
        {
            var p = new Dictionary<string, object>
            {
                ["style"] = Choice("0", "1", "2"), ["font_family"] = StringProperty("统一字体"),
                ["auto_hide_navigation"] = BooleanProperty("插入后隐藏导航"),
                ["popup_position"] = Choice("Top", "Center", "Bottom"), ["popup_font_family"] = StringProperty("弹窗字体"),
                ["popup_title_format"] = Choice("0", "1", "2"), ["popup_bg_color"] = StringProperty("#RRGGBB 或 #AARRGGBB"),
                ["popup_bg_opacity"] = Range(0, 100, true), ["popup_duration_minutes"] = Range(1, 10, true),
                ["popup_verse_count"] = Range(1, 10, true), ["slide_pinyin_quick_locate_action"] = Choice("0", "1"),
                ["popup_hide_slide_content"] = BooleanProperty("弹窗显示时隐藏页面内容")
            };
            foreach (string prefix in new[] { "title", "verse", "verse_number", "popup_title", "popup_verse", "popup_verse_number" })
            {
                p[prefix + "_color"] = StringProperty("#RRGGBB 或 #AARRGGBB");
                p[prefix + "_size"] = Range(10, 300); p[prefix + "_bold"] = BooleanProperty("粗体");
            }
            p["verse_spacing"] = Range(1, 2.5); p["popup_verse_spacing"] = Range(1, 2.5);
            return p;
        }
    }
}
