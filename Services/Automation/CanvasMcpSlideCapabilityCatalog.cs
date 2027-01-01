using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>业务能力台账。注册/字段支持与界面声明分别统计，不把按钮数当作业务完成率。</summary>
    public static class CanvasMcpSlideCapabilityCatalog
    {
        private sealed record Feature(string Group, string Id, string Title, string Tool, string Scope, string Fields, string Handlers);
        private static Feature F(string group, string id, string title, string tool, string scope = "page", string fields = "", string handlers = "") =>
            new(group, id, title, tool, scope, fields, handlers);
        private static readonly Feature[] Features =
        {
            F("projects", "list", "查询项目", "list_slide_projects", "library"),
            F("projects", "libraryState", "读取项目库状态与哈希", "get_slide_library_state", "library"),
            F("projects", "state", "读取项目状态与哈希", "get_slide_project", "project"),
            F("projects", "create", "新建项目", "create_slide_project", "library"),
            F("projects", "createDeck", "整份制作并自动保存收尾", "create_slide_deck", "library"),
            F("layout", "quality", "实际文字裁切与遮盖检查", "validate_slide_project", "project"),
            F("batch", "finalize", "修正布局保存并生成缩略图", "finalize_slide_project", "project"),
            F("projects", "rename", "项目重命名", "update_slide_project", "project"),
            F("projects", "duplicate", "复制项目", "duplicate_slide_project", "project"),
            F("projects", "reorder", "项目排序", "reorder_slide_projects", "library"),
            F("projects", "delete", "删除项目", "delete_slide_project", "project"),
            F("projects", "close", "关闭编辑器", "close_slide_project", "editor", handlers: "BtnCloseTextEditor_Click"),
            F("projects", "save", "保存当前编辑", "save_text_editor_state", "editor", handlers: "BtnSaveTextProject_Click"),
            F("pages", "list", "查询页面及状态", "get_slide_state"),
            F("pages", "directory", "读取完整页面目录", "list_slides", "project"),
            F("pages", "create", "新增页面", "create_slide", "project", handlers: "BtnAddSlide_Click"),
            F("pages", "insert", "指定位置插入页面", "create_slide", "project", "insertIndex"),
            F("pages", "duplicate", "复制页面", "duplicate_slide", handlers: "BtnCopySlide_Click|BtnPasteSlide_Click"),
            F("pages", "copyAcrossProjects", "跨项目复制页面", "copy_slide_to_project"),
            F("pages", "reorder", "页面排序", "reorder_slides", "project", handlers: "SlideListBox_Drop"),
            F("pages", "delete", "删除页面", "delete_slide", handlers: "BtnDeleteSlide_Click"),
            F("pages", "open", "打开指定页面", "open_slide", "editor", handlers: "SlideListBox_SelectionChanged"),
            F("elements", "edit", "创建修改删除普通文本框", "apply_slide_elements", fields: "operations[].properties.content", handlers: "BtnAddText_Click|BtnSecondLayerAddText_Click"),
            F("elements", "geometry", "位置尺寸与图层", "apply_slide_elements", fields: "operations[].properties.x|operations[].properties.y|operations[].properties.width|operations[].properties.height|operations[].properties.zIndex"),
            F("elements", "copy", "复制完整文本框", "duplicate_slide_elements"),
            F("elements", "select", "选择当前文本框", "select_textbox", "editor"),
            F("elements", "editorState", "读取当前编辑器状态", "get_text_editor_state", "editor"),
            F("elements", "liveMove", "移动当前文本框", "move_textbox", "editor"),
            F("elements", "editMode", "进入当前文本框编辑", "enter_textbox_edit_mode", "editor"),
            F("elements", "liveText", "替换当前文本框正文", "set_textbox_text", "editor"),
            F("typography", "fonts", "查询实际字体", "get_slide_fonts", "global"),
            F("typography", "font", "字体与字号", "apply_slide_elements", fields: "operations[].properties.fontFamily|operations[].properties.fontSize", handlers: "FontFamily_Changed|FontSize_Changed|BtnIncreaseFontSize_Click|BtnDecreaseFontSize_Click"),
            F("typography", "emphasis", "粗体斜体下划线", "apply_slide_elements", fields: "operations[].properties.isBold|operations[].properties.isItalic|operations[].properties.isUnderline", handlers: "BtnBold_Click|BtnFloatingItalic_Click|BtnUnderline_Click"),
            F("typography", "alignment", "水平垂直对齐", "apply_slide_elements", fields: "operations[].properties.textAlign|operations[].properties.textVerticalAlign", handlers: "BtnAlignLeft_Click|BtnAlignCenter_Click|BtnAlignRight_Click|BtnAlignJustify_Click|BtnAlignTop_Click|BtnAlignMiddle_Click|BtnAlignBottom_Click"),
            F("typography", "spacing", "行距字距", "apply_slide_elements", fields: "operations[].properties.lineSpacing|operations[].properties.letterSpacing", handlers: "BtnFloatingSpacing_Click"),
            F("rich-text", "spans", "字体样式及段落边界富文本片段", "apply_slide_elements", fields: "operations[].richTextSpans[].text|operations[].richTextSpans[].fontFamily|operations[].richTextSpans[].fontSize|operations[].richTextSpans[].fontColor|operations[].richTextSpans[].isBold|operations[].richTextSpans[].isItalic|operations[].richTextSpans[].isUnderline|operations[].richTextSpans[].paragraphIndex|operations[].richTextSpans[].runIndex|operations[].richTextSpans[].formatVersion"),
            F("rich-text", "highlight", "文字片段高亮", "apply_slide_elements", fields: "operations[].richTextSpans[].backgroundColor", handlers: "BtnTextHighlightColor_Click"),
            F("rich-text", "rangeEdit", "指定文字范围样式", "set_slide_text_range"),
            F("appearance", "color", "文字颜色规格", "apply_slide_elements", fields: "operations[].properties.fontColor", handlers: "BtnTextColor_Click"),
            F("appearance", "fill", "文本框填充透明度圆角", "apply_slide_elements", fields: "operations[].properties.backgroundColor|operations[].properties.backgroundOpacity|operations[].properties.backgroundRadius", handlers: "BtnFloatingBackground_Click|BtnSecondLayerFillColor_Click"),
            F("appearance", "border", "文本框边框规格与尺寸", "apply_slide_elements", fields: "operations[].properties.borderColor|operations[].properties.borderWidth|operations[].properties.borderOpacity|operations[].properties.borderRadius", handlers: "BtnFloatingBorder_Click|BtnSecondLayerBorder_Click"),
            F("appearance", "borderLineRead", "读取当前文本框边框线型", "get_slide_border_line_style", "editor"),
            F("appearance", "borderLine", "设置现场边框线型", "set_slide_border_line_style", "editor", "style=Solid", "BtnBorderStyleSolid_Click|BtnBorderStyleDashed_Click|BtnBorderStyleDotted_Click|BtnBorderStyleDashDot_Click|BtnBorderStyleLongDash_Click"),
            F("appearance", "shadow", "阴影类型预设颜色偏移模糊透明度", "apply_slide_elements", fields: "operations[].properties.shadowType|operations[].properties.shadowPreset|operations[].properties.shadowColor|operations[].properties.shadowOffsetX|operations[].properties.shadowOffsetY|operations[].properties.shadowBlur|operations[].properties.shadowOpacity", handlers: "BtnFloatingShadow_Click"),
            F("layout", "settings", "全局主题比例与动画设置", "get_slide_settings", "global"),
            F("layout", "applySettings", "修改全局幻灯片设置", "set_slide_settings", "global", handlers: "BtnCanvasAspectRatio_Click|BtnMenuSlideThemeDark_Click|BtnMenuSlideThemeLight_Click"),
            F("layout", "presets", "查询正式版式", "list_slide_layouts", "global"),
            F("layout", "applyPreset", "应用正式版式", "apply_slide_layout", "editor", handlers: "BtnMenuLayoutGallery_Click|BtnMenuLayoutTitleSubtitle_Click|BtnMenuLayoutSectionTitleCentered_Click|BtnMenuLayoutTitleBody_Click|BtnMenuLayoutTitleTopOnly_Click|BtnMenuLayoutBodyKeyPoints_Click|BtnSecondLayerCanvasLayout_Click"),
            F("background", "solidGradient", "页面纯色渐变", "update_slide", fields: "properties.backgroundColor|properties.backgroundGradientEnabled", handlers: "BtnBackgroundColor_Click|BtnSelectBackgroundColor_Click|BtnSecondLayerCanvasBackground_Click"),
            F("background", "media", "直接设置图片视频或清除背景", "set_slide_background", handlers: "BtnLoadBackgroundImage_Click|BtnMenuImportSingle_Click|BtnMenuImportVideo_Click|BtnClearBackground_Click"),
            F("background", "imagesToPages", "批量图片转页面", "import_slide_images", "project", handlers: "BtnMenuImportMulti_Click"),
            F("video", "configuration", "视频循环音量配置", "set_slide_background", fields: "kind=video|videoLoopEnabled|videoVolume"),
            F("video", "transport", "当前视频背景播放暂停定位", "control_slide_video", "editor"),
            F("video", "state", "读取真实背景视频生命周期", "get_slide_video_state", "editor"),
            F("split", "state", "读取分割区域", "get_split_state", "editor"),
            F("split", "mode", "设置分割模式", "set_split_mode", "editor", handlers: "BtnSplitView_Click|BtnMenuSplitSingle_Click|BtnMenuSplitHorizontal_Click|BtnMenuSplitVertical_Click|BtnMenuSplitTriple_Click|BtnMenuSplitQuad_Click"),
            F("split", "media", "设置分区已导入图片", "set_split_media", "editor"),
            F("split", "path", "直接路径设置分区图片", "set_split_image_path", "editor"),
            F("split", "clear", "清空指定分区", "clear_split_region", "editor"),
            F("split", "display", "分区图片显示模式", "set_split_display_mode", "editor", handlers: "BtnSplitStretchMode_Click"),
            F("notice", "read", "读取通知配置", "get_slide_notice"),
            F("notice", "create", "创建通知组件", "create_slide_notice", handlers: "BtnComponentNotice_Click"),
            F("notice", "update", "修改通知文字外观及滚动配置", "update_slide_notice", handlers: "BtnSecondLayerNoticeSettings_Click"),
            F("notice", "delete", "删除通知组件", "delete_slide_notice", handlers: "BtnSecondLayerNoticeDelete_Click"),
            F("notice", "runtime", "读取通知运行状态", "get_slide_notice_runtime", "editor"),
            F("notice", "control", "通知启停及投影显隐", "control_slide_notice", "editor", handlers: "BtnSecondLayerNoticeToggle_Click|BtnSecondLayerNoticeProjectionToggle_Click"),
            F("symmetry", "pair", "创建解除对称配对", "set_slide_symmetry", handlers: "BtnSymmetricH_Click|BtnSymmetricV_Click"),
            F("bible", "read", "查询经文", "read_bible_passage", "library"),
            F("bible", "insert", "经文插入指定页面", "insert_slide_bible"),
            F("bible", "style", "经文插入及弹窗样式", "set_bible_insert_style", "global", handlers: "BtnBibleInsertStyleSettings_Click"),
            F("bible", "readStyle", "读取经文插入样式与哈希", "get_bible_insert_style", "global"),
            F("bible", "popup", "经文弹窗显示隐藏", "control_slide_bible_popup", "editor", handlers: "MainBiblePopupClose_Click"),
            F("animation", "settings", "幻灯片及经文弹窗动画", "set_slide_settings", "global", "settings.projectionAnimationEnabled|settings.projectionAnimationOpacity|settings.projectionAnimationDuration|settings.biblePopupAnimationEnabled|settings.biblePopupAnimationOpacity|settings.biblePopupAnimationDuration|settings.biblePopupAnimationType", "AnimationSettingsPanel_AnimationSettingsChanged|BtnFloatingAnimation_Click"),
            F("transport", "state", "读取播放录制状态", "get_transport_state", "current-media"),
            F("transport", "control", "录制播放暂停合成控制", "control_transport", "current-media", "action=recordStart|action=recordStop|action=play|action=stop|action=pauseResume|action=compositeStart|action=compositeStop", "BtnRecord_Click|BtnPlay_Click|BtnPauseResume_Click|BtnCompositePlay_Click|BtnCompositePause_Click"),
            F("transport", "count", "播放次数", "set_transport_play_count", "current-media", handlers: "BtnPlayCount_Click"),
            F("transport", "speed", "合成播放速度", "set_composite_speed", "current-media", handlers: "CompositeSpeedOption_Click"),
            F("transport", "duration", "合成总时长", "set_composite_duration", "current-media"),
            F("keyframes", "read", "查询时间脚本", "get_timing_script", "current-media"),
            F("keyframes", "add", "添加关键帧", "control_transport", "current-media", "action=addKeyframe", "BtnAddKeyframe_Click"),
            F("keyframes", "edit", "编辑保存时间脚本", "save_timing_script", "current-media"),
            F("keyframes", "delete", "删除关键帧", "delete_keyframe", "current-media"),
            F("keyframes", "clear", "清空关键帧", "clear_keyframes", "current-media", handlers: "BtnClearKeyframes_Click"),
            F("keyframes", "jump", "跳转指定关键帧", "jump_to_keyframe", "current-media", handlers: "BtnPrevKeyframe_Click|BtnNextKeyframe_Click"),
            F("projection", "state", "查询投影屏幕和状态", "get_projection_state", "global"),
            F("projection", "liveSlide", "读取现场项目页面与控制状态", "get_slide_live_state", "editor"),
            F("projection", "enabled", "启停投影", "set_projection_enabled", "global", handlers: "BtnProjection_Click"),
            F("projection", "screen", "选择投影屏幕", "set_projection_screen", "global"),
            F("projection", "lock", "投影锁定解锁", "set_projection_lock", "editor", handlers: "BtnLockProjection_Click"),
            F("projection", "refresh", "立即更新投影", "refresh_slide_projection", "editor", handlers: "BtnUpdateProjection_Click"),
            F("projection", "outputMode", "普通透明输出", "set_slide_output_mode", handlers: "BtnSlideOutputMode_Click"),
            F("projection", "ndi", "NDI输出状态与通道", "set_ndi_channel", "global"),
            F("preview", "page", "普通静态页面预览", "preview_slide"),
            F("preview", "dynamic", "分割通知视频指定时刻预览", "preview_slide_at_time"),
            F("preview", "project", "项目多页预览", "preview_slide_project", "project"),
            F("transfer", "import", "导入HDP包", "import_slide_package", "library"),
            F("transfer", "export", "导出项目HDP包", "export_slide_package", "project"),
            F("batch", "elements", "单页原子批量编辑", "apply_slide_elements"),
            F("batch", "project", "跨页批量编辑", "apply_slide_project_changes", "project"),
            F("batch", "draft", "拟议修改草稿预览", "preview_slide_edit"),
            F("batch", "commitDraft", "核对原目标并提交草稿", "commit_slide_edit"),
            F("batch", "history", "读取当前会话编辑历史", "get_slide_edit_history", "project"),
            F("batch", "undo", "有限撤回AI编辑", "undo_slide_edit"),
            F("product-placeholders", "clock", "时钟组件业务建设", "", handlers: "BtnComponentClock_Click"),
            F("product-placeholders", "countdown", "倒计时组件业务建设", "", handlers: "BtnComponentCountdown_Click")
        };

        // 沿 inputSchema 的 properties/items 检查字段，避免只见工具名就宣称完整外观已接入。
        internal static bool SchemaSupports(JsonElement schema, string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            int equals = path.IndexOf('=');
            string requiredChoice = equals >= 0 ? path[(equals + 1)..] : null;
            if (equals >= 0) path = path[..equals];
            foreach (string segment in path.Split('.'))
            {
                bool array = segment.EndsWith("[]", StringComparison.Ordinal);
                string name = array ? segment[..^2] : segment;
                if (schema.ValueKind != JsonValueKind.Object || !schema.TryGetProperty("properties", out var properties) ||
                    properties.ValueKind != JsonValueKind.Object || !properties.TryGetProperty(name, out schema) ||
                    schema.ValueKind != JsonValueKind.Object) return false;
                if (array && (!HasSchemaType(schema, "array") || !schema.TryGetProperty("items", out schema) ||
                    schema.ValueKind != JsonValueKind.Object)) return false;
            }
            return requiredChoice == null || schema.TryGetProperty("enum", out var choices) && choices.ValueKind == JsonValueKind.Array &&
                choices.EnumerateArray().Any(choice => choice.ValueKind == JsonValueKind.String && choice.GetString() == requiredChoice);
        }
        private static bool HasSchemaType(JsonElement schema, string expected) => schema.TryGetProperty("type", out var type) &&
            (type.ValueKind == JsonValueKind.String && type.GetString() == expected || type.ValueKind == JsonValueKind.Array &&
             type.EnumerateArray().Any(value => value.ValueKind == JsonValueKind.String && value.GetString() == expected));
        private static bool Supports(YongMuMcpToolRegistry registry, Feature feature)
        {
            var definition = registry.FindToolDefinition(feature.Tool);
            if (definition == null) return false;
            if (feature.Fields.Length == 0) return true;
            var schema = JsonSerializer.SerializeToElement(definition.InputSchema, CanvasMcpJsonRpcRouter.JsonOptions);
            return feature.Fields.Split('|').All(field => SchemaSupports(schema, field));
        }
        private static bool EligibleOwner(Feature feature, CanvasMcpUiDeclaration declaration)
        {
            string owner = declaration.Owner.Split('.').Last();
            if (owner is "MainWindow" or "TextEditorSectionView") return true;
            return feature.Group switch
            {
                "notice" => owner == "NoticeSettingsPanel",
                "bible" => owner == "BibleInsertStylePopup",
                "animation" => owner == "AnimationSettingsPanel",
                "appearance" or "rich-text" or "typography" => owner is "TextColorSettingsPanel" or "BackgroundSettingsPanel" or "BorderSettingsPanel" or "ShadowSettingsPanel" or "SpacingSettingsPanel",
                "keyframes" => owner == "ScriptEditWindow",
                _ => false
            };
        }
        private static bool Matches(Feature feature, CanvasMcpUiDeclaration declaration) => EligibleOwner(feature, declaration) && feature.Handlers.Length > 0 &&
            feature.Handlers.Split('|').Intersect(declaration.Handler.Split(','), StringComparer.Ordinal).Any();
        private static bool IsRelated(CanvasMcpUiDeclaration declaration) =>
            declaration.Module is "slides" or "notice" or "split" or "transport" or "projection" or "bible" or "ndi" or "transfer" or "settings" or "media" ||
            declaration.Owner.Contains("BibleInsertStyle", StringComparison.Ordinal);
        private static object[] UnmappedEvents(ISet<Feature> supported, CanvasMcpUiDeclaration declaration) => declaration.Handler.Split(',')
            .Select((handler, index) => new { handler, eventName = index < declaration.Events.Length ? declaration.Events[index] : "" })
            .Where(entry => !Features.Any(feature => EligibleOwner(feature, declaration) && feature.Handlers.Length > 0 &&
                feature.Handlers.Split('|').Contains(entry.handler, StringComparer.Ordinal) && supported.Contains(feature)))
            .Cast<object>().ToArray();
        public static object Summary(YongMuMcpToolRegistry registry)
        {
            ArgumentNullException.ThrowIfNull(registry);
            var declarations = CanvasMcpUiManifest.GetDeclarations().Where(IsRelated).ToArray();
            var supported = Features.Where(feature => Supports(registry, feature)).ToHashSet();
            var relatedModules = new HashSet<string>(new[] { "slides", "text-editor", "transport", "split", "projection", "transfer", "bible", "ndi", "media" }, StringComparer.Ordinal);
            foreach (var module in Features.Select(feature => registry.GetToolModule(feature.Tool)).Where(module => module != null)) relatedModules.Add(module);
            return new
            {
                capabilityTool = "get_slide_capabilities", total = Features.Length, directInterfaceCount = supported.Count,
                enabledDirectInterfaceCount = supported.Count(feature => registry.IsToolEnabled(feature.Tool)),
                groups = Features.GroupBy(feature => feature.Group).Select(group => new
                { id = group.Key, total = group.Count(), directInterfaceCount = group.Count(supported.Contains) }).ToArray(),
                unmappedDeclarations = declarations.Select(row => new { row.Source, row.Owner, row.Name, row.Label, row.Handler, row.Module, row.Type, unmappedEvents = UnmappedEvents(supported, row) })
                    .Where(row => row.unmappedEvents.Length > 0).ToArray(),
                uncataloguedTools = registry.GetRegisteredToolDefinitions().Where(tool => relatedModules.Contains(registry.GetToolModule(tool.Name)) &&
                    !Features.Any(feature => feature.Tool == tool.Name)).Select(tool => new { tool.Name, module = registry.GetToolModule(tool.Name) }).ToArray(),
                businessCompletionVerified = false,
                note = "按正式注册与字段支持统计。未映射声明包含界面交互和待梳理业务；目录、异步调用及构建均不等于保存、显示或设备验收。"
            };
        }
        public static object Read(YongMuMcpToolRegistry registry, JsonElement args)
        {
            ArgumentNullException.ThrowIfNull(registry);
            string group = CanvasMcpArguments.GetOptionalString(args, "group"), query = CanvasMcpArguments.GetOptionalString(args, "query");
            if (group.Length > 0 && !Features.Any(feature => feature.Group.Equals(group, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("group 请使用目录中的功能组：" + string.Join(",", Features.Select(feature => feature.Group).Distinct()));
            int offset = CanvasMcpActionArguments.OptionalInt(args, "offset", 0, 0, int.MaxValue);
            int limit = CanvasMcpActionArguments.OptionalInt(args, "limit", 100, 1, 100);
            var rows = Features.Where(feature => (group.Length == 0 || feature.Group.Equals(group, StringComparison.OrdinalIgnoreCase)) &&
                (query.Length == 0 || (feature.Title + feature.Id + feature.Group + feature.Tool).Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
            var declarations = CanvasMcpUiManifest.GetDeclarations();
            return new
            {
                summary = Summary(registry), total = rows.Length, offset, nextOffset = (long)offset + limit < rows.Length ? (int?)(offset + limit) : null,
                capabilities = rows.Skip(offset).Take(limit).Select(feature => new
                {
                    id = feature.Group + "/" + feature.Id, feature.Group, feature.Title, feature.Scope,
                    tool = feature.Tool.Length == 0 ? null : feature.Tool, access = registry.GetToolAccess(feature.Tool),
                    directInterface = Supports(registry, feature), requiredFields = feature.Fields.Length == 0 ? Array.Empty<string>() : feature.Fields.Split('|'),
                    nativeUi = declarations.Where(row => Matches(feature, row)).Select(row => new { row.Source, row.Name, row.Label, row.Handler }).ToArray(),
                    status = feature.Tool.Length == 0 ? "product-placeholder" : Supports(registry, feature) ? "registered-interface" : "pending-interface",
                    businessCompletionVerified = false
                }).ToArray()
            };
        }
    }
}
