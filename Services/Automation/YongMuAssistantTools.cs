using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using static ImageColorChanger.Services.Automation.YongMuMcpSchema;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>可发现的内置操作技能和在线搜索；技能随正式程序集发布，不依赖开发机路径。</summary>
    public static class YongMuAssistantTools
    {
        private sealed record Skill(string Id, string Title, string Description, string Resource);
        private static readonly Skill[] Skills =
        {
            new("yongmu", "歌谱创作与编辑", "照图制谱、查本地码谱、调分页或撤销修改。在线找谱用 online-scores。", "CanvasCast.Skills.yongmu.md"),
            new("slides", "幻灯片项目与布局", "讲章转幻灯片、拟大纲、调整某页排版、预览与保存。", "CanvasCast.Skills.slides.md"),
            new("online-scores", "在线搜歌谱", "“帮我找这首的谱”默认按歌名查全部版本；也可按歌词找码谱或图片谱。", "CanvasCast.Skills.online-scores.md"),
            new("workspace", "程序模块操作", "查媒体、歌词库或经文，控制投影、播放、字幕、NDI，导入导出项目。", "CanvasCast.Skills.workspace.md"),
            new("ui-actions", "全程序语义操作", "定位按钮和菜单、查看设置、调整控件并核对执行结果。优先使用专用工具。", "CanvasCast.Skills.ui-actions.md")
        };
        public static IReadOnlyList<CanvasMcpToolDefinition> GetDefinitions() => new[]
        {
            Tool("list_skills", "列出本服务内置操作技能。技能是指导文本，实际能力以 tools/list 为准。", readOnly: true),
            Tool("get_skill", "读取指定内置技能 Markdown，不执行其中代码。", new Dictionary<string, object> { ["id"] = StringProperty("list_skills 返回的技能 id") }, new[] { "id" }, readOnly: true),
            Tool("search_online_scores", "找谱、搜歌谱、查简谱时优先查诗歌本，不搜普通网页。默认按歌名查全部格式；只记得歌词用 lyrics，可筛选码谱或歌谱原图。只返回版本信息，不下载或切换画面。", new Dictionary<string, object>
            {
                ["query"] = StringProperty("歌名或歌词片段，1–200 字；歌词关键词用空格分隔"),
                ["mode"] = new { type = "string", @enum = new[] { "name", "lyrics" }, description = "按歌名（默认）或歌词搜索" },
                ["kind"] = new { type = "string", @enum = new[] { "all", "structured", "image" }, description = "全部（默认）、码谱或原图" },
                ["offset"] = new { type = "integer", minimum = 0, maximum = 200, description = "筛选后的起始位置，默认 0" },
                ["limit"] = new { type = "integer", minimum = 1, maximum = 20, description = "返回条数，默认 10" }
            }, new[] { "query" }, readOnly: true, openWorld: true)
        };
        public static object ListSkills() => Skills.Select(s => new { s.Id, s.Title, s.Description, format = "markdown" }).ToArray();
        public static object GetSkill(JsonElement args)
        {
            string id = CanvasMcpArguments.GetRequiredString(args, "id");
            var skill = Skills.SingleOrDefault(s => s.Id == id) ?? throw new ArgumentException("未知技能，请先读取 list_skills。");
            using var stream = typeof(YongMuAssistantTools).Assembly.GetManifestResourceStream(skill.Resource)
                ?? throw new InvalidOperationException("技能资源缺失，请检查安装包。");
            using var reader = new StreamReader(stream);
            return new { skill.Id, skill.Title, markdown = reader.ReadToEnd(), executable = false };
        }
    }
}
