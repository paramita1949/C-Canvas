using System.Collections.Generic;
using static ImageColorChanger.Services.Automation.YongMuMcpSchema;

namespace ImageColorChanger.Services.Automation
{
    public static class YongMuSlideTools
    {
        public static readonly Dictionary<string, object> SlideProperties = new()
        {
            ["title"] = StringProperty("页面标题，1–200 字"),
            ["backgroundColor"] = StringProperty("背景颜色，例如 #FFFFFF"),
            ["backgroundOpacity"] = NumberProperty("透明度 0–100"),
            ["backgroundGradientEnabled"] = BooleanProperty("是否启用渐变"),
            ["backgroundGradientStartColor"] = StringProperty("渐变起始色"),
            ["backgroundGradientEndColor"] = StringProperty("渐变结束色"),
            ["backgroundGradientDirection"] = NumberProperty("0 左右/1 向下/2 向上/3 径向")
        };
        public static readonly Dictionary<string, object> ElementProperties = new()
        {
            ["x"] = NumberProperty("左上角 X，WPF DIP，向右"), ["y"] = NumberProperty("左上角 Y，WPF DIP，向下"),
            ["width"] = NumberProperty("宽度，至少 1，保持在画布内"), ["height"] = NumberProperty("高度，至少 1，保持在画布内"),
            ["content"] = StringProperty("纯文本，允许空字符串；替换时清除旧富文本片段"),
            ["zIndex"] = NumberProperty("图层 0–100000，越大越靠前"),
            ["fontFamily"] = StringProperty("字体名称"), ["fontSize"] = NumberProperty("字号 1–1000"),
            ["fontColor"] = StringProperty("文字颜色"),
            ["isBold"] = NumberProperty("0 常规/1 粗体"), ["isItalic"] = NumberProperty("0 常规/1 斜体"), ["isUnderline"] = NumberProperty("0 无/1 下划线"),
            ["textAlign"] = StringProperty("Left/Center/Right/Justify"), ["textVerticalAlign"] = StringProperty("Top/Middle/Bottom"),
            ["lineSpacing"] = NumberProperty("行距 1–2.5"), ["letterSpacing"] = NumberProperty("字距 0–0.36"),
            ["borderColor"] = StringProperty("边框颜色"), ["borderWidth"] = NumberProperty("边框宽度 0–20"),
            ["borderRadius"] = NumberProperty("圆角 0–100"), ["borderOpacity"] = NumberProperty("边框透明度 0–100"),
            ["backgroundColor"] = StringProperty("文本框背景色或 Transparent"),
            ["backgroundRadius"] = NumberProperty("背景圆角 0–100"), ["backgroundOpacity"] = NumberProperty("背景透明度 0–100")
        };
        public static readonly Dictionary<string, object> SpanProperties = new()
        {
            ["text"] = StringProperty("片段内容"), ["fontFamily"] = NullableProperty("string", "字体，null 继承"),
            ["fontSize"] = NullableProperty("number", "字号，null 继承"), ["fontColor"] = NullableProperty("string", "颜色，null 继承"),
            ["isBold"] = NumberProperty("0/1"), ["isItalic"] = NumberProperty("0/1"), ["isUnderline"] = NumberProperty("0/1"),
            ["paragraphIndex"] = NullableProperty("integer", "v2 段落索引"), ["runIndex"] = NullableProperty("integer", "v2 Run 索引"), ["formatVersion"] = NullableProperty("string", "v2 或 null")
        };
        private static object NullableProperty(string type, string description) => new Dictionary<string, object>
            { ["type"] = new[] { type, "null" }, ["description"] = description };
        private static object ObjectSchema(Dictionary<string, object> properties) => new Dictionary<string, object>
            { ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false };
        private static object ArraySchema(object items, int max) => new Dictionary<string, object>
            { ["type"] = "array", ["items"] = items, ["maxItems"] = max };
        private static Dictionary<string, object> Target(bool slide = false, bool write = false)
        {
            var props = new Dictionary<string, object> { ["projectId"] = NumberProperty("项目 id") };
            if (slide) props["slideId"] = NumberProperty("项目内页面 id");
            if (write) props["expectedStateSha256"] = StringProperty("刚读取的目标 stateSha256，状态变化需重新读取");
            return props;
        }
        public static IReadOnlyList<CanvasMcpToolDefinition> GetDefinitions()
        {
            var updateProject = Target(write: true); updateProject["name"] = StringProperty("新项目名称");
            var deleteProject = Target(write: true); deleteProject["confirm"] = BooleanProperty("明确删除项目及其全部页面时为 true");
            var createSlide = Target(write: true); createSlide["title"] = StringProperty("新页面标题");
            var updateSlide = Target(true, true); updateSlide["properties"] = ObjectSchema(SlideProperties);
            var duplicate = Target(true, true); duplicate["title"] = StringProperty("副本标题，可省略");
            var deleteSlide = Target(true, true); deleteSlide["confirm"] = BooleanProperty("确认删除页面");
            var reorder = Target(write: true); reorder["slideIds"] = ArraySchema(new { type = "integer" }, 5000);
            var edit = Target(true, true); edit["confirm"] = BooleanProperty("含删除元素时必需为 true");
            edit["operations"] = ArraySchema(ObjectSchema(new Dictionary<string, object>
            {
                ["action"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "create", "update", "delete" } },
                ["id"] = NumberProperty("update/delete 使用真实元素 id"),
                ["properties"] = ObjectSchema(ElementProperties),
                ["richTextSpans"] = ArraySchema(ObjectSchema(SpanProperties), 500)
            }), 100);
            return new[]
            {
                Tool("list_slide_projects", "搜索/分页列出全部幻灯片项目，不要求当前打开。", new Dictionary<string, object>
                { ["query"] = StringProperty("名称关键字"), ["offset"] = NumberProperty("从 0 开始"), ["limit"] = NumberProperty("1–100，默认 50") }),
                Tool("get_slide_project", "读取项目、页面目录、真实布局尺寸与项目状态哈希。", Target(), new[] { "projectId" }),
                Tool("create_slide_project", "后台创建项目和第一张空白页面，不切换当前画面。", new Dictionary<string, object> { ["name"] = StringProperty("项目名称") }, new[] { "name" }),
                Tool("update_slide_project", "重命名项目。", updateProject, new[] { "projectId", "expectedStateSha256", "name" }),
                Tool("delete_slide_project", "删除项目及全部页面，需要确认；当前打开项目受保护。", deleteProject, new[] { "projectId", "expectedStateSha256", "confirm" }),
                Tool("list_slides", "列出指定项目全部页面及每页状态哈希。", Target(), new[] { "projectId" }),
                Tool("get_slide_state", "读取指定页面全部元素、富文本、样式、真实画布尺寸、越界与矩形相交提示。", Target(true), new[] { "projectId", "slideId" }),
                Tool("create_slide", "追加空白页面，使用项目哈希。", createSlide, new[] { "projectId", "expectedStateSha256", "title" }),
                Tool("update_slide", "设置页面标题和纯色/渐变背景，使用页面哈希。", updateSlide, new[] { "projectId", "slideId", "expectedStateSha256", "properties" }),
                Tool("duplicate_slide", "复制页面、元素与富文本到项目末尾，使用源页面哈希。", duplicate, new[] { "projectId", "slideId", "expectedStateSha256" }),
                Tool("delete_slide", "删除指定页面，需要确认；当前页受保护。", deleteSlide, new[] { "projectId", "slideId", "expectedStateSha256", "confirm" }),
                Tool("reorder_slides", "按完整 id 列表重排项目页面，使用项目哈希。", reorder, new[] { "projectId", "expectedStateSha256", "slideIds" }),
                Tool("apply_slide_elements", "原子批量创建/修改/删除普通文本元素；支持位置大小、字体、富文本、图层、背景与边框。先读真实尺寸，每次最多 100 项。仅几何修改保留富文本。", edit, new[] { "projectId", "slideId", "expectedStateSha256", "operations" }),
                Tool("preview_slide", "后台渲染指定页面的 PNG，复用原文本框控件，不切换/保存当前画面；视频及分割页面返回明确未支持结果。", Target(true), new[] { "projectId", "slideId" }),
                Tool("open_slide", "明确打开指定项目页面到主编辑器；现场投影和本地未保存编辑受保护。", Target(true), new[] { "projectId", "slideId" })
            };
        }
    }
}
