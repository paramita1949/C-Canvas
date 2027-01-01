using System.Collections.Generic;
using static ImageColorChanger.Services.Automation.YongMuMcpSchema;

namespace ImageColorChanger.Services.Automation
{
    public static class YongMuScoreTools
    {
        private static Dictionary<string, object> BackgroundProperties(Dictionary<string, object> properties)
        {
            properties["path"] = StringProperty("可选：list_structured_scores返回的完整文件路径；提供后在后台操作，无需打开，不切换主画面");
            properties["expectedFileSha256"] = StringProperty("提供path时必填：后台get_structured_score_state返回的fileSha256");
            properties.TryAdd("expectedStateSha256", StringProperty("提供path时必填：目标文件的stateSha256；修改前先读取状态"));
            return properties;
        }

        private static Dictionary<string, object> EditProperties() => BackgroundProperties(new()
        {
            ["id"] = StringProperty("当前歌谱id"), ["expectedStateSha256"] = StringProperty("get_structured_score_state 的 stateSha256，保护谱文和全部排版状态"),
            ["draftId"] = StringProperty("已有修改草稿；省略则从当前歌谱开始"), ["page"] = NumberProperty("预览或读取的页码，从1开始")
        });

        private static CanvasMcpToolDefinition EditTool()
        {
            var p = EditProperties();
            p["notation"] = StringProperty("可选完整谱文；只调整排版时不要传入");
            p["presetId"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "adaptive-4x3-v1", "standard-4x3-v1", "large-print-4x3-v2" } };
            var parameters = new Dictionary<string, object>();
            foreach (string name in new[] { "TitleSizePx", "LyricSizePx", "NoteSizePx", "HeaderTextSizePx", "MarginLeftPx", "MarginRightPx", "MarginTopPx", "MarginBottomPx", "HeaderGapPx", "BandGapPx", "LyricLineGapPx", "NoteLyricGapPx", "NoteColumnGapPx", "MaximumHorizontalExpansion" })
                parameters[name] = NumberProperty(name + "，当前画布px；智能版正文大小为整歌搜索上限");
            p["parameters"] = new Dictionary<string, object> { ["type"] = "object", ["properties"] = parameters, ["additionalProperties"] = false };
            p["pageLines"] = new Dictionary<string, object> { ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 16,
                ["description"] = "二维正整数数组：外层按节分组，内层按页填写完整谱行数。单节两页用[[4,4]]，两节各一页用[[4],[4]]；合页只接受一组，长页不使用。不要传[4,4]或字符串，也不要将一维数组自动拆成多节。",
                ["items"] = new Dictionary<string, object> { ["type"] = "array", ["minItems"] = 1, ["maxItems"] = 6000, ["items"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 6000 } } };
            p["automaticPagination"] = BooleanProperty("true清空手动分页并恢复自动；不能同时指定pageLines");
            p["useFolderRenderStyle"] = BooleanProperty("true取消单曲方案并恢复文件夹默认；不能同时指定presetId或parameters");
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
            Tool("list_structured_scores", "检索全部已导入的本地.cscore及内嵌结构数据PNG，无需打开曲目；支持名称/谱文搜索、文件夹筛选、分页与includeData读取谱文。按返回的path进行后台读写；非结构PNG跳过，损坏/缺失文件单独报错。", new Dictionary<string, object> {
                ["query"] = StringProperty("可选：曲名、文件名或谱文关键词"), ["folderId"] = NumberProperty("可选：本地文件夹id"),
                ["offset"] = NumberProperty("从0开始，默认0"), ["limit"] = NumberProperty("1～100，默认50；includeData时最多20，默认20"),
                ["includeData"] = BooleanProperty("同时返回谱文、歌词和排版状态，默认false；使用nextOffset继续读取全部") }),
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
            Tool("get_structured_score_state", "提供path时后台读取目标文件的id、谱文、歌词、状态和文件SHA256、排版；includeDocument可读取完整存储数据。不提供path时保留当前码谱行为，未打开时data为null。", new Dictionary<string, object> {
                ["path"] = StringProperty("list_structured_scores返回的完整文件路径，可选"), ["includeDocument"] = BooleanProperty("后台读取完整文档，含Portable数据，可能很大；默认false") }),
            Tool("set_structured_score_notation", "修改码谱并调用原生渲染/原子保存；提供path可后台修改未打开的文件，须先读取状态及文件SHA256。保留本地编辑与关键帧保护。", BackgroundProperties(new Dictionary<string, object>
                {
                    ["id"] = StringProperty("当前码谱 id"),
                    ["expectedNotationSha256"] = StringProperty("刚读取的 notationSha256，用于防止覆盖新的谱文"),
                    ["notation"] = StringProperty("完整的新谱文")
                }), new[] { "id", "expectedNotationSha256", "notation" }),
            Tool("set_structured_score_layout", "切换码谱版式并保存；提供path可后台操作，复用原生合页与关键帧限制，不切换主画面。", BackgroundProperties(new Dictionary<string, object>
                {
                    ["id"] = StringProperty("当前码谱 id"),
                    ["layout"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "Paginated", "Combined", "LongPage" } }
                }), new[] { "id", "layout" }),
            Tool("show_structured_score_page", "不提供path时显示当前码谱指定页；提供path时只返回后台PNG预览，不打开文件、不改谱文、不切换现场。", BackgroundProperties(new Dictionary<string, object>
                {
                    ["id"] = StringProperty("当前码谱 id"), ["page"] = NumberProperty("页码，从 1 开始")
                }), new[] { "id", "page" }),
            EditTool(),
            Tool("get_structured_score_canvas", "读取当前谱或修改草稿指定页的真实元素id、类型、文本、边界、偏移及缩放；不打开本地画布，不修改。", EditProperties(), new[] { "id", "expectedStateSha256" }),
            CanvasEditTool(),
            Tool("commit_structured_score_edit", "确认预览后应用同一草稿并保存；提供path时后台保存，保护文件SHA256、本地编辑、关键帧及现场；后台排版参数只写目标曲目，不改全局/文件夹默认。", BackgroundProperties(new Dictionary<string, object> {
                ["id"] = StringProperty("目标歌谱id"), ["expectedStateSha256"] = StringProperty("原状态stateSha256"), ["draftId"] = StringProperty("已核对的修改草稿id"), ["confirm"] = BooleanProperty("用户明确确认应用，必须true") }), new[] { "id", "expectedStateSha256", "draftId", "confirm" }),
            Tool("undo_structured_score_edit", "撤销最近一次MCP保存；提供path时按目标文件独立撤销后台修改，须无后续编辑；最多32份/30分钟/服务内存，不是任意历史恢复。", BackgroundProperties(new Dictionary<string, object> {
                ["id"] = StringProperty("目标歌谱id"), ["expectedStateSha256"] = StringProperty("最新stateSha256") }), new[] { "id", "expectedStateSha256" })
        };
    }
}
