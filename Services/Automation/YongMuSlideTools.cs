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
            ["fontColor"] = StringProperty("纯色或 GRAD|#起始色|#结束色|方向（LeftToRight/RightToLeft/TopToBottom/BottomToTop/RadialCenter）"),
            ["isBold"] = NumberProperty("0 常规/1 粗体"), ["isItalic"] = NumberProperty("0 常规/1 斜体"), ["isUnderline"] = NumberProperty("0 无/1 下划线"),
            ["textAlign"] = StringProperty("Left/Center/Right/Justify"), ["textVerticalAlign"] = StringProperty("Top/Middle/Bottom"),
            ["lineSpacing"] = NumberProperty("行距 1–2.5"), ["letterSpacing"] = NumberProperty("字距 0–0.36"),
            ["borderColor"] = StringProperty("边框纯色或 GRAD|起始色|结束色|方向；线型当前仅为控件运行态，未持久化"), ["borderWidth"] = NumberProperty("边框宽度 0–20"),
            ["borderRadius"] = NumberProperty("圆角 0–100"), ["borderOpacity"] = NumberProperty("边框透明度 0–100"),
            ["backgroundColor"] = StringProperty("文本框背景纯色、Transparent 或 GRAD|起始色|结束色|方向"),
            ["backgroundRadius"] = NumberProperty("背景圆角 0–100"), ["backgroundOpacity"] = NumberProperty("背景透明度 0–100"),
            ["shadowType"] = NumberProperty("0 无/1 外部/2 内部/3 透视"),
            ["shadowPreset"] = NumberProperty("0 自定义，1–3/11–13/21–23 预设"),
            ["shadowColor"] = StringProperty("阴影颜色"),
            ["shadowOffsetX"] = NumberProperty("阴影 X 偏移 -1000–1000"), ["shadowOffsetY"] = NumberProperty("阴影 Y 偏移 -1000–1000"),
            ["shadowBlur"] = NumberProperty("模糊半径 0–1000"), ["shadowOpacity"] = NumberProperty("阴影透明度 0–100")
        };
        public static readonly Dictionary<string, object> SpanProperties = new()
        {
            ["text"] = StringProperty("片段内容"), ["fontFamily"] = NullableProperty("string", "字体，null 继承"),
            ["fontSize"] = NullableProperty("number", "字号，null 继承"), ["fontColor"] = NullableProperty("string", "颜色，null 继承"),
            ["isBold"] = NumberProperty("0/1"), ["isItalic"] = NumberProperty("0/1"), ["isUnderline"] = NumberProperty("0/1"),
            ["paragraphIndex"] = NullableProperty("integer", "v2 段落索引"), ["runIndex"] = NullableProperty("integer", "v2 Run 索引"), ["formatVersion"] = NullableProperty("string", "v2 或 null")
        };
        public static readonly Dictionary<string, object> NoticeConfigProperties = new()
        {
            ["positionFlags"] = NumberProperty("位置位标志 1–7：顶部1/居中2/底部4"),
            ["direction"] = NumberProperty("0 向右/1 向左/2 往返"),
            ["speed"] = NumberProperty("滚动速度 0–100"),
            ["durationMinutes"] = NumberProperty("自动关闭时间 1–10 分钟"),
            ["defaultColorHex"] = StringProperty("背景色 #RRGGBB 或 #AARRGGBB"),
            ["backgroundOpacity"] = NumberProperty("背景透明度 0–100"),
            ["barHeight"] = NumberProperty("通知条高度 40–320"),
            ["autoClose"] = BooleanProperty("是否自动关闭")
        };
        static YongMuSlideTools()
        {
            foreach (var field in new[] { "borderColor", "backgroundColor", "shadowColor" })
                SpanProperties[field] = NullableProperty("string", "颜色，null 继承；背景/边框支持 GRAD|起始色|结束色|方向；shadowColor 为纯色；backgroundColor 为片段高亮背景");
            SpanProperties["fontColor"] = NullableProperty("string", "文字纯色或 GRAD|起始色|结束色|方向，null 继承");
            foreach (var field in new[] { "borderWidth", "borderRadius", "backgroundRadius", "shadowOffsetX", "shadowOffsetY", "shadowBlur" })
                SpanProperties[field] = NullableProperty("number", "样式值，null 继承；范围与普通元素相同");
            foreach (var field in new[] { "borderOpacity", "backgroundOpacity", "shadowOpacity" })
                SpanProperties[field] = NullableProperty("integer", "透明度 0–100，null 继承");
        }
        public static readonly Dictionary<string, object> NoticeElementProperties = new(ElementProperties)
        {
            ["height"] = NumberProperty("通知条高度 40–320，和 config.barHeight 同步"),
            ["backgroundColor"] = StringProperty("通知背景纯色 #RRGGBB 或 #AARRGGBB，和 config.defaultColorHex 同步")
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
            if (write)
            {
                props["expectedStateSha256"] = StringProperty("刚读取的目标 stateSha256，状态变化需重新读取");
                props["requestId"] = StringProperty("可选幂等请求标识，200字内，30分钟内同身份同请求复用结果");
            }
            return props;
        }
        public static IReadOnlyList<CanvasMcpToolDefinition> GetDefinitions()
        {
            var updateProject = Target(write: true); updateProject["name"] = StringProperty("新项目名称");
            var deleteProject = Target(write: true); deleteProject["confirm"] = BooleanProperty("明确删除项目及其全部页面时为 true");
            var createSlide = Target(write: true); createSlide["title"] = StringProperty("新页面标题");
            createSlide["insertIndex"] = NumberProperty("0起始插入位置，省略时追加；最大为现有页面数");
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
            var background = Target(true, true);
            background["kind"] = new Dictionary<string, object> { ["type"] = "string", ["enum"] = new[] { "image", "video", "clear" } };
            background["path"] = StringProperty("现有本地文件绝对路径；与 mediaId 二选一");
            background["mediaId"] = NumberProperty("已导入图片/视频 id；与 path 二选一");
            background["videoLoopEnabled"] = BooleanProperty("循环，省略时保留原值");
            background["videoVolume"] = NumberProperty("音量 0–1，省略时保留原值");
            var notice = Target(true, true);
            notice["properties"] = ObjectSchema(NoticeElementProperties);
            notice["config"] = ObjectSchema(NoticeConfigProperties);
            var removeNotice = Target(true, true); removeNotice["confirm"] = BooleanProperty("确认删除通知");
            var definitions = new List<CanvasMcpToolDefinition>(new[]
            {
                Tool("list_slide_projects", "搜索/分页列出全部幻灯片项目，不要求当前打开。", new Dictionary<string, object>
                { ["query"] = StringProperty("名称关键字"), ["offset"] = NumberProperty("从 0 开始"), ["limit"] = NumberProperty("1–100，默认 50") }),
                Tool("get_slide_project", "读取项目、页面目录、真实布局尺寸与项目状态哈希。", Target(), new[] { "projectId" }),
                Tool("create_slide_project", "后台创建项目和第一张空白页面，不切换当前画面。", new Dictionary<string, object> { ["name"] = StringProperty("项目名称"), ["requestId"] = StringProperty("可选幂等请求标识") }, new[] { "name" }),
                Tool("create_slide_deck", "先按指定projectId或项目名定位，存在则在该项目制作，不改名另建。默认保留旧页并追加；replace须最新项目哈希及confirmReplace明确确认，preserve不改旧页。原控件测量后一次事务保存并生成缩略图；requestId用于跨重启避免重复追加。", new Dictionary<string, object>
                {
                    ["name"] = StringProperty("用户指定的项目名，如项目1；先搜索，存在就在该项目内制作，不擅自改为标题名称。与projectId二者至少提供一个"),
                    ["projectId"] = NumberProperty("搜索返回的真实项目ID；指定不存在时不另建其他项目"),
                    ["expectedStateSha256"] = StringProperty("向已有项目追加或替换时必需：刚读取的get_slide_project项目哈希"),
                    ["existingSlides"] = new { type = "string", @enum = new[] { "append", "replace", "preserve" }, description = "默认append保留旧页追加；replace替换指定旧页（省略replaceSlideIds表示全部）；preserve仅保留，不写入本次新页" },
                    ["confirmReplace"] = BooleanProperty("仅replace使用，用户明确要求替换旧页时true，不从重新制作自动推断"),
                    ["replaceSlideIds"] = ArraySchema(new { type = "integer" }, 100),
                    ["requestId"] = StringProperty("同一制作任务的稳定标识，已有项目必需；重试保持不变，24小时内跨程序重启复用结果"),
                    ["minimumFontSize"] = NumberProperty("排版缩小下限12–72，默认24；仍放不下需拆页，不删正文"),
                    ["pages"] = ArraySchema(ObjectSchema(new Dictionary<string, object>
                    {
                        ["title"] = StringProperty("页面标题"), ["properties"] = ObjectSchema(SlideProperties),
                        ["elements"] = ArraySchema(ObjectSchema(new Dictionary<string, object>
                        { ["properties"] = ObjectSchema(ElementProperties), ["richTextSpans"] = ArraySchema(ObjectSchema(SpanProperties), 500) }), 100),
                        ["background"] = ObjectSchema(new Dictionary<string, object>
                        { ["kind"] = new { type = "string", @enum = new[] { "image", "video", "clear" } }, ["path"] = StringProperty("本地素材绝对路径"),
                            ["mediaId"] = NumberProperty("已导入素材id"), ["videoLoopEnabled"] = BooleanProperty("循环"), ["videoVolume"] = NumberProperty("音量0–1") })
                    }), 100)
                }, new[] { "pages" }),
                Tool("validate_slide_project", "使用原WPF文字控件测量全项目的真实文字裁切、文本框遮盖及画布边界，返回项目哈希；不保存。", Target(), new[] { "projectId" }, readOnly: true),
                Tool("finalize_slide_project", "制作收尾：核对项目哈希，默认修正文字尺寸和遮盖，全项目一次事务保存并自动生成缩略图；保持正文，放不下时整体不提交。", new Dictionary<string, object>
                { ["projectId"] = NumberProperty("真实项目ID"), ["expectedStateSha256"] = StringProperty("最新项目哈希"),
                    ["repairLayout"] = BooleanProperty("自动修正高度/字号及纵向遮盖，默认true；false仅检查"),
                    ["minimumFontSize"] = NumberProperty("字号下限12–72，默认24"), ["requestId"] = StringProperty("稳定收尾请求id") },
                    new[] { "projectId", "expectedStateSha256" }),
                Tool("update_slide_project", "重命名项目。", updateProject, new[] { "projectId", "expectedStateSha256", "name" }),
                Tool("delete_slide_project", "删除项目及全部页面，需要确认；当前打开项目受保护。", deleteProject, new[] { "projectId", "expectedStateSha256", "confirm" }),
                Tool("list_slides", "列出指定项目全部页面及每页状态哈希。", Target(), new[] { "projectId" }),
                Tool("get_slide_state", "读取指定页面全部元素、富文本、样式、真实画布尺寸、越界与矩形相交提示。", Target(true), new[] { "projectId", "slideId" }),
                Tool("create_slide", "指定位置插入或追加空白页面，使用项目哈希。", createSlide, new[] { "projectId", "expectedStateSha256", "title" }),
                Tool("update_slide", "设置页面标题和纯色/渐变背景，使用页面哈希。", updateSlide, new[] { "projectId", "slideId", "expectedStateSha256", "properties" }),
                Tool("duplicate_slide", "复制页面、元素与富文本到项目末尾，使用源页面哈希。", duplicate, new[] { "projectId", "slideId", "expectedStateSha256" }),
                Tool("delete_slide", "删除指定页面，需要确认；当前页受保护。", deleteSlide, new[] { "projectId", "slideId", "expectedStateSha256", "confirm" }),
                Tool("reorder_slides", "按完整 id 列表重排项目页面，使用项目哈希。", reorder, new[] { "projectId", "expectedStateSha256", "slideIds" }),
                Tool("apply_slide_elements", "原子批量创建/修改/删除普通文本元素；支持位置大小、字体、富文本、图层、背景与边框。先读真实尺寸，每次最多 100 项。仅几何修改保留富文本。", edit, new[] { "projectId", "slideId", "expectedStateSha256", "operations" }),
                Tool("set_slide_background", "后台替换/清除页面图片或视频背景，关闭旧渐变，保留文本和分割区域；不导入文件。", background, new[] { "projectId", "slideId", "expectedStateSha256", "kind" }),
                Tool("get_slide_notice", "读取单页通知、配置与页面哈希；无通知时 notice 为 null。", Target(true), new[] { "projectId", "slideId" }),
                Tool("create_slide_notice", "后台创建单页唯一通知；字体几何样式走白名单，配置不启动运行时滚动。", notice, new[] { "projectId", "slideId", "expectedStateSha256" }),
                Tool("update_slide_notice", "后台修改通知样式和配置；不控制现场运行时启停。", notice, new[] { "projectId", "slideId", "expectedStateSha256" }),
                Tool("delete_slide_notice", "后台删除单页通知，需要 confirm=true。", removeNotice, new[] { "projectId", "slideId", "expectedStateSha256", "confirm" }),
                Tool("preview_slide", "后台渲染指定页面的 PNG，复用原文本框、分割和通知布局；视频取独立播放器帧，不切换或保存当前画面。", Target(true), new[] { "projectId", "slideId" }),
                Tool("open_slide", "明确打开指定项目页面到主编辑器；现场投影和本地未保存编辑受保护。", Target(true), new[] { "projectId", "slideId" })
            });
            definitions.AddRange(GetEditingDefinitions(edit, background));
            return definitions;
        }
        private static IEnumerable<CanvasMcpToolDefinition> GetEditingDefinitions(Dictionary<string, object> edit, Dictionary<string, object> background)
        {
            var library = new Dictionary<string, object>
            {
                ["expectedStateSha256"] = StringProperty("get_slide_library_state返回的项目库哈希"),
                ["projectIds"] = ArraySchema(new { type = "integer" }, 5000),
                ["requestId"] = StringProperty("可选幂等请求标识")
            };
            var duplicateProject = Target(write: true); duplicateProject["name"] = StringProperty("副本项目名称");
            var copy = Target(true, true);
            copy["targetProjectId"] = NumberProperty("另一目标项目id");
            copy["targetExpectedStateSha256"] = StringProperty("目标项目哈希；expectedStateSha256为源页面哈希");
            copy["insertIndex"] = NumberProperty("0起始目标插入位置，省略追加"); copy["title"] = StringProperty("可选副本标题");
            var elements = Target(true, true); elements["elementIds"] = ArraySchema(new { type = "integer" }, 100);
            elements["offsetX"] = NumberProperty("复制后X偏移，默认0"); elements["offsetY"] = NumberProperty("复制后Y偏移，默认0");
            var range = Target(true, true); range["elementId"] = NumberProperty("目标文字元素id");
            range["start"] = NumberProperty("原content的UTF16起始偏移，0起始"); range["length"] = NumberProperty("UTF16长度，至少1，代理对/CRLF保持完整");
            var rangeStyle = new Dictionary<string, object>(SpanProperties);
            foreach (var key in new[] { "text", "paragraphIndex", "runIndex", "formatVersion" }) rangeStyle.Remove(key);
            range["style"] = ObjectSchema(rangeStyle);
            var symmetry = Target(true, true); symmetry["elementId"] = NumberProperty("原始元素id，非镜像元素");
            symmetry["action"] = new { type = "string", @enum = new[] { "create", "update", "unlink" } };
            symmetry["symmetryType"] = new { type = "string", @enum = new[] { "Horizontal", "Vertical" } };
            var images = Target(write: true); images["paths"] = ArraySchema(new { type = "string" }, 100);
            images["insertIndex"] = NumberProperty("0起始插入位置，省略追加；不重复导入项目已有图片页");
            var mode = Target(true, true); mode["outputMode"] = new { type = "string", @enum = new[] { "normal", "transparent" } };
            var change = Target(true, true); change.Remove("projectId"); change.Remove("requestId");
            change["operations"] = edit["operations"]; change["confirm"] = BooleanProperty("含删除元素时true");
            change["slideProperties"] = ObjectSchema(SlideProperties);
            var backgroundFields = new Dictionary<string, object>(background);
            foreach (var key in new[] { "projectId", "slideId", "expectedStateSha256", "requestId" }) backgroundFields.Remove(key);
            change["background"] = ObjectSchema(backgroundFields); change["outputMode"] = mode["outputMode"];
            change["editTool"] = new { type = "string", @enum = new[] { "set_slide_text_range", "set_slide_symmetry", "set_slide_output_mode", "duplicate_slide_elements" } };
            foreach (var fields in new[] { range, symmetry, elements })
                foreach (var field in fields)
                    if (field.Key is not ("projectId" or "slideId" or "expectedStateSha256" or "requestId")) change[field.Key] = field.Value;
            var batch = Target(write: true); batch["changes"] = ArraySchema(ObjectSchema(change), 100);
            var undo = Target(write: true); undo["editId"] = StringProperty("get_slide_edit_history返回的有限记录id"); undo["confirm"] = BooleanProperty("确认恢复该事务前的项目状态");
            var commit = new Dictionary<string, object>
            {
                ["draftId"] = StringProperty("preview_slide_edit返回的草稿id"),
                ["expectedStateSha256"] = StringProperty("草稿的源页面哈希，提交时再次验证实际页面"),
                ["projectId"] = NumberProperty("可选目标项目，须与草稿相同"), ["slideId"] = NumberProperty("可选目标页面，须与草稿相同"),
                ["requestId"] = StringProperty("可选幂等请求标识")
            };
            return new[]
            {
                Tool("get_slide_library_state", "读取完整项目库及哈希，不切换现场。", readOnly: true),
                Tool("duplicate_slide_project", "复制项目全部页面、完整元素样式与富文本；配对ID重映射。", duplicateProject, new[] { "projectId", "expectedStateSha256", "name" }),
                Tool("reorder_slide_projects", "完整项目id数组原子排序，使用项目库哈希。", library, new[] { "projectIds", "expectedStateSha256" }),
                Tool("copy_slide_to_project", "源页与目标项目双哈希保护，复制完整页面并重映射配对，不移动源页。", copy, new[] { "projectId", "slideId", "expectedStateSha256", "targetProjectId", "targetExpectedStateSha256" }),
                Tool("duplicate_slide_elements", "复制选定普通文字元素，完整保留样式富文本；对称组须整体选择，配对重映射。", elements, new[] { "projectId", "slideId", "expectedStateSha256", "elementIds" }),
                Tool("set_slide_text_range", "指定UTF16文字范围修改富文本样式，保留正文及范围外片段样式，复用v2协议。", range, new[] { "projectId", "slideId", "expectedStateSha256", "elementId", "start", "length", "style" }),
                Tool("set_slide_symmetry", "创建/调整单一镜像配对，按画布尺寸镜像几何；unlink仅解除配对，保留两元素。", symmetry, new[] { "projectId", "slideId", "expectedStateSha256", "elementId", "action" }),
                Tool("import_slide_images", "明确绝对图片路径列表批量创建背景图片页，全批验证后一次事务保存，不导入素材库。", images, new[] { "projectId", "expectedStateSha256", "paths" }),
                Tool("set_slide_output_mode", "只保存页面普通/透明输出模式，不改变现场输出。", mode, new[] { "projectId", "slideId", "expectedStateSha256", "outputMode" }),
                Tool("apply_slide_project_changes", "同项目跨页原子批量：项目及各页哈希；每页一项，operations/slideProperties/background/outputMode共享验证。", batch, new[] { "projectId", "expectedStateSha256", "changes" }),
                Tool("get_slide_edit_history", "读取本进程本身份最多32份/30分钟的真实事务历史；仅当前项目哈希等于提交后哈希时可撤销，超预算记录不保留。", Target(), new[] { "projectId" }, readOnly: true),
                Tool("undo_slide_edit", "有限撤销：核对当前项目和提交后哈希；有后续编辑时保留现状，使用当前项目哈希及确认。", undo, new[] { "projectId", "expectedStateSha256", "editId", "confirm" }),
                Tool("commit_slide_edit", "提交本身份尚有效的预览草稿，同一合法请求重新验证源页哈希后事务保存，不控制现场。", commit, new[] { "draftId", "expectedStateSha256" })
            };
        }
    }
}
