using System.Collections.Generic;
using static ImageColorChanger.Services.Automation.YongMuMcpSchema;

namespace ImageColorChanger.Services.Automation
{
    public static class YongMuScoreTools
    {
        private static Dictionary<string, object> EditProperties() => new()
        {
            ["id"] = StringProperty("当前歌谱id"), ["expectedStateSha256"] = StringProperty("get_structured_score_state 的 stateSha256，保护谱文和全部排版状态"),
            ["draftId"] = StringProperty("已有修改草稿；省略则从当前歌谱开始"), ["page"] = NumberProperty("预览或读取的页码，从1开始")
        };

        private static CanvasMcpToolDefinition EditTool()
        {
            var p = EditProperties();
            p["notation"] = StringProperty("可选完整谱文；只调整排版时不要传入");
            p["presetId"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "adaptive-4x3-v1", "standard-4x3-v1", "large-print-4x3-v2" } };
            var parameters = new Dictionary<string, object>();
            foreach (string name in new[] { "TitleSizePx", "LyricSizePx", "NoteSizePx", "HeaderTextSizePx", "MarginLeftPx", "MarginRightPx", "MarginTopPx", "MarginBottomPx", "HeaderGapPx", "BandGapPx", "LyricLineGapPx", "NoteLyricGapPx", "NoteColumnGapPx", "MaximumHorizontalExpansion" })
                parameters[name] = NumberProperty(name + "，当前画布px；智能版正文大小为整歌搜索上限");
            p["parameters"] = new Dictionary<string, object> { ["type"] = "object", ["properties"] = parameters, ["additionalProperties"] = false };
            p["pageLines"] = new Dictionary<string, object> { ["type"] = "array", ["maxItems"] = 16, ["items"] = new Dictionary<string, object> { ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 6000, ["items"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 6000 } } };
            p["automaticPagination"] = BooleanProperty("true清空手动分页并恢复自动；不能同时指定pageLines");
            return Tool("preview_structured_score_edit", "先预览当前歌谱的谱文、模板、间距、边距或手动分页修改；不写原文件，不切换主画面。返回可继续编辑和确认应用的草稿。", p, new[] { "id", "expectedStateSha256" });
        }

        private static CanvasMcpToolDefinition CanvasEditTool()
        {
            var p = EditProperties();
            p["pageGroups"] = new Dictionary<string, object> { ["type"] = "array", ["minItems"] = 1,
                ["description"] = "常规排版仍不合适时，明确指定画布合页分组，如[[1,2],[3,4]]；全部原页按顺序覆盖，每组1～4页。与operations互斥，只预览。",
                ["items"] = new Dictionary<string, object> { ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 4,
                    ["items"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 1 } } };
            p["minimumScale"] = NumberProperty("画布合页最小整体比例，0.85～1，默认0.9；放不下时拒绝，不强行缩小");
            p["operations"] = new Dictionary<string, object> { ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 100,
                ["items"] = new Dictionary<string, object> { ["type"] = "object", ["properties"] = new Dictionary<string, object> {
                    ["elementIds"] = new Dictionary<string, object> { ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 1000, ["items"] = new Dictionary<string, object> { ["type"] = "string" } },
                    ["dx"] = NumberProperty("横向相对位移，页面px"), ["dy"] = NumberProperty("纵向相对位移，页面px"),
                    ["scale"] = NumberProperty("围绕所选组中心整体缩放，默认1，0.1～5") }, ["required"] = new[] { "elementIds", "dx", "dy" } } };
            return Tool("preview_structured_score_canvas_edit", "常规排版不合适时可用pageGroups预览画布合页：完整谱行成组收紧间距，必要时有限整体缩放，保留音乐内容；已保存画布无原生归属时不猜测。或用operations按真实元素id同页平移/组缩放；两种方式互斥。只生成草稿，确认后通过原有commit工具保存，可撤销。", p, new[] { "id", "expectedStateSha256" });
        }

        public static IReadOnlyList<CanvasMcpToolDefinition> GetDefinitions() => new[]
        {
            Tool("get_score_folders", "读取已导入且存在的本地目标文件夹 id / 名称 / 路径，用于 AI 新谱预览和新建。"),
            Tool("preview_structured_score", "AI 从截图或描述整理谱文后，使用正式引擎生成草稿 PNG；不写正式歌谱，不切换主画面。首次传 folderId/title/notation，返回 draftId；之后可传 folderId/draftId/page 查看其他页。", new Dictionary<string, object>
                {
                    ["folderId"] = NumberProperty("get_score_folders 返回的本地文件夹 id"),
                    ["title"] = StringProperty("新歌谱标题"), ["notation"] = StringProperty("AI 整理的完整谱文；不能把图片 base64 当谱文"),
                    ["layout"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "Paginated", "Combined", "LongPage" } },
                    ["draftId"] = StringProperty("已有草稿 id；有此参数时无需重新传谱文"), ["page"] = NumberProperty("草稿页码，从1开始")
                }, new[] { "folderId" }),
            Tool("create_structured_score", "用户确认 AI 草稿后，从已预览的 draftId 新建 .cscore 并登记；同名不覆盖，重试不重复创建。可显式 openAfterCreate 打开；投影开启时只保存，不自动换现场画面。", new Dictionary<string, object>
                {
                    ["folderId"] = NumberProperty("草稿使用的本地文件夹 id"), ["draftId"] = StringProperty("已预览并经用户确认的草稿 id"),
                    ["openAfterCreate"] = BooleanProperty("是否打开新谱，默认 false；打开可能改变主预览")
                }, new[] { "folderId", "draftId" }),
            Tool("get_structured_score_state", "读取当前码谱的 id、原始谱文、SHA256、版式和页码；未打开时 data 为 null。"),
            Tool("set_structured_score_notation", "修改当前码谱并通过主程序渲染 / 保存；先读取状态，保留本地编辑与关键帧保护。", new Dictionary<string, object>
                {
                    ["id"] = StringProperty("当前码谱 id"),
                    ["expectedNotationSha256"] = StringProperty("刚读取的 notationSha256，用于防止覆盖新的谱文"),
                    ["notation"] = StringProperty("完整的新谱文")
                }, new[] { "id", "expectedNotationSha256", "notation" }),
            Tool("set_structured_score_layout", "切换当前码谱版式并保存，不绕过主程序的合页与关键帧限制。", new Dictionary<string, object>
                {
                    ["id"] = StringProperty("当前码谱 id"),
                    ["layout"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "Paginated", "Combined", "LongPage" } }
                }, new[] { "id", "layout" }),
            Tool("show_structured_score_page", "显示当前分页 / 合页码谱的指定页，不改谱文。", new Dictionary<string, object>
                {
                    ["id"] = StringProperty("当前码谱 id"), ["page"] = NumberProperty("页码，从 1 开始")
                }, new[] { "id", "page" }),
            EditTool(),
            Tool("get_structured_score_canvas", "读取当前谱或修改草稿指定页的真实元素id、类型、文本、边界、偏移及缩放；不打开本地画布，不修改。", EditProperties(), new[] { "id", "expectedStateSha256" }),
            CanvasEditTool(),
            Tool("commit_structured_score_edit", "用户确认修改预览后，应用同一草稿并保存、重渲染；保护当前状态、本地编辑器、关键帧和投影锁。", new Dictionary<string, object> {
                ["id"] = StringProperty("当前歌谱id"), ["expectedStateSha256"] = StringProperty("原状态stateSha256"), ["draftId"] = StringProperty("已核对的修改草稿id"), ["confirm"] = BooleanProperty("用户明确确认应用，必须true") }, new[] { "id", "expectedStateSha256", "draftId", "confirm" }),
            Tool("undo_structured_score_edit", "撤销最近一次MCP确认应用并保存；仅在同一歌谱且没有后续编辑时有效，不是任意历史恢复。", new Dictionary<string, object> {
                ["id"] = StringProperty("当前歌谱id"), ["expectedStateSha256"] = StringProperty("最新stateSha256") }, new[] { "id", "expectedStateSha256" })
        };
    }
}
