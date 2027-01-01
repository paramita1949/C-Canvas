using System;
using System.Collections.Generic;
using System.Linq;
using static ImageColorChanger.Services.Automation.YongMuMcpSchema;

namespace ImageColorChanger.Services.Automation
{
    public static class YongMuCompletionTools
    {
        private static Dictionary<string, object> Props(params (string Name, object Schema)[] items)
        { var result = new Dictionary<string, object>(); foreach (var item in items) result.Add(item.Name, item.Schema); return result; }
        private static CanvasMcpToolDefinition Read(string name, string text, Dictionary<string, object> props = null, params string[] required) => Tool(name, text, props, required, readOnly: true);
        private static CanvasMcpToolDefinition Write(string name, string text, Dictionary<string, object> props = null, params string[] required)
        {
            props ??= new(); props["expectedStateSha256"] = StringProperty("刚读取的目标状态哈希"); props["confirm"] = BooleanProperty("用户明确要求此操作时true");
            var fields = new List<string>(required) { "expectedStateSha256", "confirm" }; return Tool(name, text, props, fields);
        }
        public static IReadOnlyList<CanvasMcpToolDefinition> Lyrics() => new[]
        {
            Read("list_lyrics_songs", "分页查询独立歌曲库，不混入图片私有歌词。", Props(("query", StringProperty("曲名")), ("offset", NumberProperty("默认0")), ("limit", NumberProperty("1–100")))),
            Read("get_lyrics_song", "读取独立歌曲、原序列化内容和状态哈希，不打开。", Props(("songId", NumberProperty("歌曲id"))), "songId"),
            Read("get_lyrics_state", "读取当前歌词入口、单画面/分区文字、切片、样式和真实状态。"),
            Write("create_lyrics_song", "创建独立歌曲，使用当前get_lyrics_state哈希，不绑定图片。", Props(("name", StringProperty("曲名")), ("text", StringProperty("纯文本"))), "name", "text"),
            Write("rename_lyrics_song", "按get_lyrics_song哈希重命名独立歌曲，保留歌词和样式。", Props(("songId", NumberProperty("歌曲id")), ("name", StringProperty("新曲名"))), "songId", "name"),
            Write("delete_lyrics_song", "按歌曲哈希删除独立歌曲；当前打开歌曲需先退出。", Props(("songId", NumberProperty("歌曲id"))), "songId"),
            Write("open_lyrics_song", "调用歌曲库原打开入口，使用当前get_lyrics_state哈希，保存原入口后切换。", Props(("songId", NumberProperty("歌曲id"))), "songId"),
            Write("set_lyrics_text", "设置当前单画面或指定分区文字，使用原保存及渲染，保留其他模式内容。", Props(("text", StringProperty("新文字")), ("regionIndex", NumberProperty("分区索引0–3，默认当前编辑区"))), "text"),
            Write("set_lyrics_layout", "设置当前歌词分割/字号/对齐/切片规则，使用原业务入口。", Props(("splitMode", NumberProperty("0单画面/1左右/2上下/3四宫格/4三分割")), ("fontSize", NumberProperty("字号10–200")), ("alignment", StringProperty("Left/Center/Right")), ("sliceLines", NumberProperty("切片规则0–4")))),
            Write("save_lyrics_state", "保存当前歌词入口并核对原保存结果。"),
            Write("close_lyrics_editor", "通过原保存/退出入口关闭歌词编辑器。")
        };
        public static IReadOnlyList<CanvasMcpToolDefinition> Transport() => new[]
        {
            Read("get_transport_state", "读取当前录制/播放/暂停/原图/合成及关键帧状态。"),
            Read("get_timing_script", "读取当前原图或关键帧时间脚本，不修改。"),
            Write("control_transport", "调用原录制/播放/暂停/合成/关键帧入口，动作见参数说明，返回实际状态。", Props(("action", StringProperty("recordStart/recordStop/play/stop/pauseResume/compositeStart/compositeStop/previous/next/addKeyframe"))), "action"),
            Write("set_composite_duration", "调用原合成总时长保存入口。", Props(("seconds", NumberProperty("0.1–86400秒"))), "seconds")
        };
        public static IReadOnlyList<CanvasMcpToolDefinition> Split() => new[]
        {
            Read("get_split_state", "读取当前幻灯片分割模式、区域、图片和实际画布尺寸。"),
            Write("set_split_mode", "设置当前幻灯片分割模式，调用原保存和布局入口。", Props(("mode", NumberProperty("0单画面/1左右/2上下/3四宫格/4三分割"))), "mode"),
            Write("select_split_region", "选择真实分割区域索引。", Props(("regionIndex", NumberProperty("区域索引0–3"))), "regionIndex"),
            Write("set_split_media", "把已导入图片放入当前分割区域，使用原加载/缓存/保存入口。", Props(("mediaId", NumberProperty("已导入图片id"))), "mediaId"),
            Write("set_split_display_mode", "设置分割图片显示模式，使用原保存入口。", Props(("mode", StringProperty("FitCenter/Stretch/FitTop"))), "mode")
        }.Select(d => new CanvasMcpToolDefinition { Name = d.Name, Description = d.Description, InputSchema = d.InputSchema, Annotations = d.Annotations,
            RequiredFeatures = new[] { ImageColorChanger.Services.Licensing.PremiumFeature.SplitImage } }).ToArray();
        public static IReadOnlyList<CanvasMcpToolDefinition> Transfer() => new[]
        {
            Read("get_transfer_state", "读取当前幻灯片项目库身份，供导入导出状态检查。"),
            Write("import_slide_package", "从明确绝对路径导入HD P/ZIP包，复用原验证与导入映射，不打开文件选择器。", Props(("path", StringProperty("现有.hdp/.zip绝对路径"))), "path"),
            Write("export_slide_package", "导出一个或全部幻灯片项目为原HD P包；目标已存在则保持原文件。", Props(("path", StringProperty("新.hdp绝对路径")), ("projectId", NumberProperty("0全部，正数单个项目"))), "path", "projectId")
        };
    }
}
