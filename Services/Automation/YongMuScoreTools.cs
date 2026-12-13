using System.Collections.Generic;
using static ImageColorChanger.Services.Automation.YongMuMcpSchema;

namespace ImageColorChanger.Services.Automation
{
    public static class YongMuScoreTools
    {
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
                }, new[] { "id", "page" })
        };
    }
}
