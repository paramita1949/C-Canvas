using System.Collections.Generic;
using static ImageColorChanger.Services.Automation.YongMuMcpSchema;

namespace ImageColorChanger.Services.Automation
{
    public static class YongMuSlidePreviewTools
    {
        public static IReadOnlyList<CanvasMcpToolDefinition> GetDefinitions()
        {
            var target = new Dictionary<string, object>
            { ["projectId"] = NumberProperty("持久化项目 id"), ["slideId"] = NumberProperty("项目内页面 id"),
                ["timeSeconds"] = NumberProperty("从页面开始的请求秒数，0–86400，默认 0；视频按循环设置请求跳转，WPF不提供已解码帧时间戳") };
            var project = new Dictionary<string, object>
            { ["projectId"] = NumberProperty("项目 id"), ["offset"] = NumberProperty("从 0 开始，默认 0"),
                ["limit"] = NumberProperty("每批 1–8 页，默认 4"), ["timeSeconds"] = target["timeSeconds"] };
            var edit = new Dictionary<string, object>(target)
            { ["draftId"] = StringProperty("已有草稿 id；提供时直接读取草稿，不重新应用修改"),
                ["expectedStateSha256"] = StringProperty("首次创建草稿必需，持久化源页面哈希"),
                ["confirm"] = BooleanProperty("拟议修改含删除操作时明确确认；不代表保存或投影"),
                ["operations"] = new { type = "array", maxItems = 100, items = new { type = "object",
                    properties = new Dictionary<string, object> { ["action"] = new { type = "string", @enum = new[] { "create", "update", "delete" } },
                        ["id"] = NumberProperty("update/delete 使用真实元素 id"),
                        ["properties"] = new { type = "object", properties = YongMuSlideTools.ElementProperties, additionalProperties = false },
                        ["richTextSpans"] = new { type = "array", maxItems = 500, items = new { type = "object", properties = YongMuSlideTools.SpanProperties, additionalProperties = false } } } } },
                ["slideProperties"] = new { type = "object", properties = YongMuSlideTools.SlideProperties, additionalProperties = false },
                ["background"] = new { type = "object", properties = new Dictionary<string, object>
                { ["kind"] = new { type = "string", @enum = new[] { "image", "video", "clear" } },
                    ["path"] = StringProperty("现有本地素材路径"), ["mediaId"] = NumberProperty("已导入素材 id，与 path 二选一"),
                    ["videoLoopEnabled"] = BooleanProperty("循环播放"), ["videoVolume"] = NumberProperty("音量 0–1") }, additionalProperties = false } };
            edit["outputMode"] = new { type = "string", @enum = new[] { "normal", "transparent" } };
            edit["editTool"] = new { type = "string", @enum = new[] { "set_slide_text_range", "set_slide_symmetry", "set_slide_output_mode", "duplicate_slide_elements" } };
            edit["elementId"] = NumberProperty("目标真实元素 id；文字范围或对称操作使用");
            edit["elementIds"] = new { type = "array", minItems = 1, maxItems = 100, items = new { type = "integer" } };
            edit["offsetX"] = NumberProperty("复制后 X 偏移，默认 0");
            edit["offsetY"] = NumberProperty("复制后 Y 偏移，默认 0");
            edit["start"] = NumberProperty("原正文 UTF16 起始偏移，0 起始，保留代理对和 CRLF 完整性");
            edit["length"] = NumberProperty("UTF16 范围长度，至少 1");
            var rangeStyle = new Dictionary<string, object>(YongMuSlideTools.SpanProperties);
            foreach (var key in new[] { "text", "paragraphIndex", "runIndex", "formatVersion" }) rangeStyle.Remove(key);
            edit["style"] = new { type = "object", properties = rangeStyle, additionalProperties = false };
            edit["action"] = new { type = "string", @enum = new[] { "create", "update", "unlink" } };
            edit["symmetryType"] = new { type = "string", @enum = new[] { "Horizontal", "Vertical" } };
            return new[]
            {
                Tool("preview_slide_at_time", "后台生成 PNG，支持分割、通知多位置滚动及独立视频捕获；视频请求位置与帧验证分开返回，不宣称指定时刻帧已验证；不保存或切换现场。",
                    target, new[] { "projectId", "slideId", "timeSeconds" }, readOnly: true),
                Tool("preview_slide_project", "按页面顺序分页生成真实多页 PNG image 块，每页附源哈希、时间、saved=false；nextOffset 用于继续。",
                    project, new[] { "projectId" }, readOnly: true),
                Tool("preview_slide_edit", "首次用目标、源哈希与拟议修改创建草稿 PNG；后续仅传 draftId 读取同一草稿。不 SaveChanges，保存由 commit_slide_edit 处理。", edit, readOnly: true)
            };
        }
    }
}
