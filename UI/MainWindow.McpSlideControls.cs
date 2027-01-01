using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using ImageColorChanger.Core;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.Services.Licensing;
using ImageColorChanger.Services.TextEditor.Components.Notice;
using ImageColorChanger.UI.Controls;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        // Registered by the parent slides module. All calls must run on the window dispatcher.
        private async Task<CanvasMcpToolResponse> ExecuteMcpSlideControlAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            Dispatcher.VerifyAccess();
            try
            {
                ct.ThrowIfCancellationRequested();
                _yongmuMcpRegistry.RequireCurrentCallAccess();
                if (!IsPremiumFeatureAllowed(PremiumFeature.Slides))
                    return CanvasMcpToolResponse.Failure(call.Tool, "幻灯片功能尚未启用。", "feature_unavailable");
                var definition = YongMuSlideControlTools.GetDefinitions().FirstOrDefault(d => d.Name == call.Tool);
                if (definition == null) return CanvasMcpToolResponse.Failure(call.Tool, "未知幻灯片控制工具。", "unknown_tool");
                ValidateMcpSlideControlObject(call.Arguments, (Dictionary<string, object>)definition.InputSchema);
                switch (call.Tool)
                {
                    case "get_slide_border_line_style":
                    case "set_slide_border_line_style":
                        return ExecuteMcpSlideBorderLine(call);
                    case "get_slide_fonts":
                        var service = FontService.Instance;
                        var applicationFonts = service.GetAllFonts().Select(f =>
                        {
                            var family = service.GetFontFamily(f.Name);
                            return new { name = f.Name, configuredFamily = f.Family, actualFamily = family?.Source, resolved = family != null };
                        }).ToArray();
                        return CanvasMcpToolResponse.Success(call.Tool, "已读取字体", new
                        {
                            systemFonts = Fonts.SystemFontFamilies.Select(f => f.Source).Distinct().OrderBy(n => n).ToArray(),
                            applicationFonts
                        });
                    case "get_slide_settings":
                        return McpSlideSettingsResponse(call.Tool);
                    case "set_slide_settings":
                        return await SetMcpSlideSettingsAsync(call, ct);
                    case "list_slide_layouts":
                        return CanvasMcpToolResponse.Success(call.Tool, "已读取正式版式", new
                        {
                            layouts = YongMuSlideControlTools.Layouts.Select(name => new
                            {
                                id = name, name = GetSlideLayoutDisplayName(Enum.Parse<SlideLayoutPreset>(name))
                            }).ToArray(), replacementWithMeaningfulContent = "confirmReplace"
                        });
                    case "apply_slide_layout":
                        return await ApplyMcpSlideLayoutAsync(call, ct);
                    case "get_slide_notice_runtime":
                    case "control_slide_notice":
                        return ExecuteMcpSlideNotice(call);
                    case "get_slide_live_state":
                    case "close_slide_project":
                    case "get_slide_video_state":
                    case "control_slide_video":
                    case "refresh_slide_projection":
                    case "insert_slide_bible":
                    case "get_bible_insert_style":
                    case "set_bible_insert_style":
                    case "control_slide_bible_popup":
                        return await ExecuteMcpSlideLiveControlAsync(call, ct);
                    default: throw new ArgumentException("未知工具。");
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (ArgumentException ex) { return CanvasMcpToolResponse.Failure(call.Tool, ex.Message, "invalid_arguments"); }
            catch (InvalidOperationException ex) { return CanvasMcpToolResponse.Failure(call.Tool, ex.Message, "state_conflict"); }
            catch (Exception ex) { return CanvasMcpToolResponse.Failure(call.Tool, ex.Message, "slide_control_error"); }
        }

        private static string McpSlideControlHash(object state) => Convert.ToHexString(
            SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(state))).ToLowerInvariant();

        private static void RequireMcpSlideControlHash(JsonElement args, string actual)
        {
            if (!string.Equals(CanvasMcpArguments.GetRequiredString(args, "expectedStateSha256"), actual, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("状态已变化，请重新读取后再操作。");
        }

        // Validate server-side too: the MCP client may ignore JSON Schema. No coercion or unknown keys.
        private static void ValidateMcpSlideControlObject(JsonElement value, Dictionary<string, object> schema)
        {
            if (value.ValueKind != JsonValueKind.Object) throw new ArgumentException("参数必须是对象。");
            var properties = (IDictionary<string, object>)schema["properties"];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!seen.Add(property.Name) || !properties.TryGetValue(property.Name, out var spec))
                    throw new ArgumentException($"未知或重复参数：{property.Name}。");
                var rule = (Dictionary<string, object>)spec;
                string type = (string)rule["type"];
                var v = property.Value;
                if (type == "object") { ValidateMcpSlideControlObject(v, rule); continue; }
                bool valid = type switch
                {
                    "boolean" => v.ValueKind is JsonValueKind.True or JsonValueKind.False,
                    "string" => v.ValueKind == JsonValueKind.String,
                    "number" => v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var n) && double.IsFinite(n),
                    "integer" => v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out _),
                    _ => false
                };
                if (!valid) throw new ArgumentException($"参数类型错误：{property.Name}。");
                if (rule.TryGetValue("enum", out var choices) && !((string[])choices).Contains(v.GetString(), StringComparer.Ordinal))
                    throw new ArgumentException($"参数取值错误：{property.Name}。");
                if (rule.TryGetValue("minimum", out var minimum) &&
                    (v.GetDouble() < Convert.ToDouble(minimum) || v.GetDouble() > Convert.ToDouble(rule["maximum"])))
                    throw new ArgumentException($"参数超出范围：{property.Name}。");
            }
            if (schema.TryGetValue("required", out var required))
                foreach (var key in (IReadOnlyList<string>)required)
                    if (!seen.Contains(key)) throw new ArgumentException($"缺少参数：{key}。");
            if (schema.ContainsKey("minProperties") && seen.Count == 0) throw new ArgumentException("设置至少包含一项。");
        }

        private object ReadMcpSlideSettings() => new
        {
            ratio = _configManager.CanvasAspectRatio, theme = _slideThemeMode.ToString(),
            projectionAnimationEnabled = _configManager.ProjectionAnimationEnabled,
            projectionAnimationOpacity = _configManager.ProjectionAnimationOpacity,
            projectionAnimationDuration = _configManager.ProjectionAnimationDuration,
            biblePopupAnimationEnabled = _configManager.BiblePopupAnimationEnabled,
            biblePopupAnimationOpacity = _configManager.BiblePopupAnimationOpacity,
            biblePopupAnimationDuration = _configManager.BiblePopupAnimationDuration,
            biblePopupAnimationType = _configManager.BiblePopupAnimationType
        };

        private CanvasMcpToolResponse McpSlideSettingsResponse(string tool, bool? applied = null, bool? saved = null)
        {
            var settings = ReadMcpSlideSettings();
            var size = GetCanvasMcpSlideSize();
            return CanvasMcpToolResponse.Success(tool, "已读取全局幻灯片设置", new
            {
                settings, applied, saved, stateSha256 = McpSlideControlHash(settings), ratioScope = "global_all_projects",
                themeScope = "new_slides_default_only", actualCanvas = new { width = size.Width, height = size.Height }
            });
        }

        private async Task<CanvasMcpToolResponse> SetMcpSlideSettingsAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            RequireMcpSlideControlHash(call.Arguments, McpSlideControlHash(ReadMcpSlideSettings()));
            if (_projectionManager?.IsProjectionActive == true || _isProjectionLocked)
                throw new InvalidOperationException("请先结束投影或解除锁定再修改全局设置。");
            CheckCanvasMcpSlideWrite(_currentTextProject?.Id ?? 0);
            var changes = call.Arguments.GetProperty("settings");
            if (changes.TryGetProperty("ratio", out var ratio) && ratio.GetString() != _configManager.CanvasAspectRatio &&
                !CanvasMcpArguments.GetOptionalBoolean(call.Arguments, "confirmGlobalRatioChange"))
                return CanvasMcpToolResponse.Failure(call.Tool, "比例影响全部项目的实际画布，请明确确认全局比例变更。", "confirmation_required");
            ct.ThrowIfCancellationRequested();
            // All values were validated before the first mutation. Native setters use existing persistence.
            foreach (var p in changes.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "ratio": _configManager.CanvasAspectRatio = p.Value.GetString(); InitializeCanvasAspectRatio(); break;
                    case "theme": await ApplySlideThemeAsync(Enum.Parse<SlideThemeMode>(p.Value.GetString())); break;
                    case "projectionAnimationEnabled": _configManager.ProjectionAnimationEnabled = p.Value.GetBoolean(); break;
                    case "projectionAnimationOpacity": _configManager.ProjectionAnimationOpacity = p.Value.GetDouble(); break;
                    case "projectionAnimationDuration": _configManager.ProjectionAnimationDuration = p.Value.GetInt32(); break;
                    case "biblePopupAnimationEnabled": _configManager.BiblePopupAnimationEnabled = p.Value.GetBoolean(); break;
                    case "biblePopupAnimationOpacity": _configManager.BiblePopupAnimationOpacity = p.Value.GetDouble(); break;
                    case "biblePopupAnimationDuration": _configManager.BiblePopupAnimationDuration = p.Value.GetInt32(); break;
                    case "biblePopupAnimationType": _configManager.BiblePopupAnimationType = p.Value.GetString(); break;
                }
            }
            bool saved = _configManager.TrySaveConfig();
            _projectionAnimationEnabled = _configManager.ProjectionAnimationEnabled;
            _projectionAnimationOpacity = _configManager.ProjectionAnimationOpacity;
            _projectionAnimationDuration = _configManager.ProjectionAnimationDuration;
            _biblePopupAnimationEnabled = _configManager.BiblePopupAnimationEnabled;
            _biblePopupAnimationOpacity = _configManager.BiblePopupAnimationOpacity;
            _biblePopupAnimationDuration = _configManager.BiblePopupAnimationDuration;
            _biblePopupAnimationType = _configManager.BiblePopupAnimationType;
            ApplyBiblePopupAnimationSettingsImmediately();
            if (AnimationSettingsPanel != null) LoadAnimationSettingsToPanel();
            var result = McpSlideSettingsResponse(call.Tool, applied: true, saved: saved);
            return saved ? result : CanvasMcpToolResponse.Failure(call.Tool, "设置已应用，配置文件保存未完成，请重新读取状态。", "config_save_incomplete", result.Data);
        }

        private void RequireMcpSlideControlTarget(JsonElement args)
        {
            if (_currentTextProject?.Id != CanvasMcpArguments.GetRequiredInt32(args, "projectId") ||
                _currentSlide?.Id != CanvasMcpArguments.GetRequiredInt32(args, "slideId"))
                throw new InvalidOperationException("目标必须匹配当前已打开的项目和页面。");
            if (_isSwitchingSlide) throw new InvalidOperationException("页面正在切换，请稍后重新读取。");
        }

        private async Task<CanvasMcpToolResponse> ApplyMcpSlideLayoutAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            if (!await _mcpSlideLiveGate.WaitAsync(0, ct)) throw new InvalidOperationException("现场操作正在执行，请重新读取状态。");
            try
            {
                RequireMcpSlideControlTarget(call.Arguments);
                int projectId = _currentTextProject.Id, slideId = _currentSlide.Id;
                var size = GetCanvasMcpSlideSize();
                string identity = McpSlideControlHash(ReadMcpSlideLiveIdentity());
                void VerifyLayout()
                {
                    ct.ThrowIfCancellationRequested(); RequireMcpSlideControlTarget(call.Arguments);
                    CheckCanvasMcpSlideWrite(projectId);
                    if (size != GetCanvasMcpSlideSize() || identity != McpSlideControlHash(ReadMcpSlideLiveIdentity()))
                        throw new InvalidOperationException("版式应用期间现场身份、页面或画布已变化。");
                }
                CheckCanvasMcpSlideWrite(projectId);
                var snapshot = await McpSlides.ReadSlideAsync(projectId, slideId, ct);
                RequireMcpSlideControlTarget(call.Arguments);
                CheckCanvasMcpSlideWrite(projectId);
                RequireMcpSlideControlHash(call.Arguments, McpSlides.SlideHash(snapshot.Project, snapshot.Slide, size));
                if (!CanvasMcpArguments.GetOptionalBoolean(call.Arguments, "confirmReplace"))
                    return CanvasMcpToolResponse.Failure(call.Tool, "请明确确认替换当前页面全部文本框。", "confirmation_required");
                ct.ThrowIfCancellationRequested();
                var preset = Enum.Parse<SlideLayoutPreset>(CanvasMcpArguments.GetRequiredString(call.Arguments, "layout"));
                await ApplySlideLayoutAsync(preset, replaceConfirmed: true, markAsModified: false,
                    expectedStateSha256: CanvasMcpArguments.GetRequiredString(call.Arguments, "expectedStateSha256"),
                    hash: (project, slide) => McpSlides.SlideHash(project, slide, size), verify: VerifyLayout, cancellationToken: ct);
                var after = await McpSlides.ReadSlideAsync(projectId, slideId, CancellationToken.None);
                var specs = GetSlideLayoutSpecs(preset);
                bool applied = after.Slide.Elements.Count == specs.Count &&
                    specs.All(s => after.Slide.Elements.Any(e => e.Content == s.Content && e.X == s.X && e.Y == s.Y && e.Width == s.Width && e.Height == s.Height &&
                        e.FontSize == s.FontSize && e.IsBold == (s.IsBold ? 1 : 0) && e.TextAlign == s.TextAlign && e.TextVerticalAlign == s.TextVerticalAlign));
                var ids = after.Slide.Elements.Select(e => e.Id).ToHashSet();
                bool synchronized = _currentTextProject?.Id == projectId && _currentSlide?.Id == slideId && _textBoxes.Count == ids.Count &&
                    _textBoxes.All(box => ids.Contains(box.Data.Id));
                return applied
                    ? CanvasMcpToolResponse.Success(call.Tool, "正式版式已保存并回读核对", new { projectId, slideId, layout = preset.ToString(), applied, saved = true,
                        editorSynchronized = synchronized, stateSha256 = McpSlides.SlideHash(after.Project, after.Slide, size), editorModifiedByOperation = false })
                    : CanvasMcpToolResponse.Failure(call.Tool, "正式版式入口执行后元素尚未匹配，请检查当前页面。", "layout_incomplete");
            }
            finally { _mcpSlideLiveGate.Release(); }
        }

        private object ReadMcpSlideNoticeState(DraggableTextBox box)
        {
            long now = GetNoticeNowMs();
            var cfg = NoticeComponentConfigCodec.Deserialize(box.Data.ComponentConfigJson);
            var runtime = _noticeRuntimeService.GetStateSnapshot(box.Data.Id, now);
            var control = new
            {
                projectId = _currentTextProject.Id, slideId = _currentSlide.Id, elementId = box.Data.Id,
                config = box.Data.ComponentConfigJson, runtime.IsManuallyClosed, runtime.IsAutoPausedByTimeout,
                runtime.StartTimestampMs, projectionHidden = _hideNoticeOnProjection,
                projectionActive = _projectionManager?.IsProjectionActive == true, projectionLocked = _isProjectionLocked
            };
            return new
            {
                control, stateSha256 = McpSlideControlHash(control), scrollingEnabled = cfg.ScrollingEnabled,
                running = IsNoticeScrollingRunning(box, now), runtime, projectionActive = _projectionManager?.IsProjectionActive == true,
                projectionVisibilityScope = "all_notices_on_current_page", animationLoopSubscribed = _noticeRenderingSubscribed
            };
        }

        private CanvasMcpToolResponse ExecuteMcpSlideNotice(CanvasMcpToolCall call)
        {
            RequireMcpSlideControlTarget(call.Arguments);
            int id = CanvasMcpArguments.GetRequiredInt32(call.Arguments, "elementId");
            var box = _textBoxes.FirstOrDefault(b => b.Data.Id == id && IsNoticeComponent(b.Data));
            if (box == null) throw new ArgumentException("当前页面未找到指定通知组件。");
            if (call.Tool == "get_slide_notice_runtime")
                return CanvasMcpToolResponse.Success(call.Tool, "已读取通知运行状态", ReadMcpSlideNoticeState(box));
            // Never select another component or let the native target resolver fall back to another notice.
            if (ResolveNoticeToggleTargetTextBox() != box)
                throw new InvalidOperationException("通知按钮当前目标不同，请选择目标通知并重新读取状态。");
            if (_isProjectionLocked || _textBoxes.Any(b => b.IsInEditMode))
                throw new InvalidOperationException("请先解除投影锁定并结束本地编辑。");
            if (BtnSaveTextProject?.Background is SolidColorBrush brush && brush.Color == Colors.LightGreen)
                throw new InvalidOperationException("本地页面有未保存内容，请先保存再重新读取。");
            var state = JsonSerializer.SerializeToElement(ReadMcpSlideNoticeState(box));
            RequireMcpSlideControlHash(call.Arguments, state.GetProperty("stateSha256").GetString());
            string action = CanvasMcpArguments.GetRequiredString(call.Arguments, "action");
            var cfg = NoticeComponentConfigCodec.Deserialize(box.Data.ComponentConfigJson);
            var runtime = _noticeRuntimeService.GetStateSnapshot(id, GetNoticeNowMs());
            bool nativeRunning = cfg.ScrollingEnabled && !runtime.IsAutoPausedByTimeout;
            // A manually closed notice with scrolling enabled needs the native stop/start pair to reopen.
            if (action == "start" && runtime.IsManuallyClosed && nativeRunning)
            {
                BtnSecondLayerNoticeToggle_Click(null, new RoutedEventArgs());
                nativeRunning = false;
            }
            if ((action == "start" && !nativeRunning) || (action == "stop" && nativeRunning))
                BtnSecondLayerNoticeToggle_Click(null, new RoutedEventArgs());
            if ((action == "show" && _hideNoticeOnProjection) || (action == "hide" && !_hideNoticeOnProjection))
                BtnSecondLayerNoticeProjectionToggle_Click(null, new RoutedEventArgs());
            var updatedConfig = NoticeComponentConfigCodec.Deserialize(box.Data.ComponentConfigJson);
            var updatedRuntime = _noticeRuntimeService.GetStateSnapshot(id, GetNoticeNowMs());
            bool reached = action switch
            {
                "start" => updatedConfig.ScrollingEnabled && !updatedRuntime.IsManuallyClosed && !updatedRuntime.IsAutoPausedByTimeout,
                "stop" => !updatedConfig.ScrollingEnabled || updatedRuntime.IsAutoPausedByTimeout,
                "show" => !_hideNoticeOnProjection,
                "hide" => _hideNoticeOnProjection,
                _ => false
            };
            if (!reached)
                return CanvasMcpToolResponse.Failure(call.Tool, "原通知入口执行后尚未达到目标状态。", "notice_control_incomplete", ReadMcpSlideNoticeState(box));
            return CanvasMcpToolResponse.Success(call.Tool, "已调用原通知控制入口", new
            {
                action, state = ReadMcpSlideNoticeState(box), persistence = "native_debounced_notice_config"
            });
        }
    }
}
