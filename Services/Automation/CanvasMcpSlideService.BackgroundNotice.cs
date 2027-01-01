using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Database;
using ImageColorChanger.Database.Models;
using ImageColorChanger.Managers;
using ImageColorChanger.Services.TextEditor.Components.Notice;
using ImageColorChanger.Utils;
using ImageColorChanger.UI.Controls.Common;
using Microsoft.EntityFrameworkCore;

namespace ImageColorChanger.Services.Automation
{
    public sealed partial class CanvasMcpSlideService
    {
        private static void ValidatePaint(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException("颜色规格请使用有效字符串。");
            if (SharedColorModule.IsGradientSpec(value))
            {
                if (!SharedColorModule.TryParseGradientSpec(value, out var spec) ||
                    SharedColorModule.BuildGradientSpec(spec.StartColor, spec.EndColor, spec.Direction) == null)
                    throw new ArgumentException("渐变规格为 GRAD|起始色|结束色|方向。");
                return;
            }
            ValidateColor(value);
        }

        private static string ComposeSpanContent(System.Collections.Generic.ICollection<RichTextSpan> spans, JsonElement properties, string previousContent)
        {
            static string ValidateComposed(string text)
            {
                if (text == null || text.Length > 50000) throw new ArgumentException("合成正文须为最多 50000 字的字符串。");
                return text;
            }
            if (spans.Count == 0) return ValidateComposed(properties.TryGetProperty("content", out var plain) ? plain.GetString() : previousContent ?? "");
            bool v2 = spans.Any(s => s.FormatVersion == "v2");
            if (v2)
            {
                if (spans.Any(s => s.FormatVersion != "v2" || !s.ParagraphIndex.HasValue || !s.RunIndex.HasValue) ||
                    spans.GroupBy(s => (s.ParagraphIndex, s.RunIndex)).Any(g => g.Count() > 1))
                    throw new ArgumentException("v2 片段须全部提供 paragraphIndex/runIndex，且段内 Run 索引唯一。");
                var indices = spans.Select(s => s.ParagraphIndex.Value).Distinct().OrderBy(i => i).ToArray();
                if (indices.Where((index, position) => index != position).Any())
                    throw new ArgumentException("v2 段落索引须从 0 连续排列，空段落用空文本片段保留。");
                string composed = string.Join("\n", spans.GroupBy(s => s.ParagraphIndex.Value).OrderBy(g => g.Key)
                    .Select(g => string.Concat(g.OrderBy(s => s.RunIndex.Value).Select(s => s.Text))));
                if (properties.TryGetProperty("content", out var requested) && requested.GetString()?.Replace("\r\n", "\n").Replace("\r", "\n") != composed)
                    throw new ArgumentException("content 与 v2 富文本片段内容不一致。");
                return ValidateComposed(composed);
            }
            string joined = string.Concat(spans.OrderBy(s => s.SpanOrder).Select(s => s.Text));
            // v1 的换行由 content 保留，正式 serializer 据此升级段落边界。
            if (properties.TryGetProperty("content", out var content))
            {
                string text = content.GetString();
                if (text != null && text.Replace("\r", "").Replace("\n", "") == joined.Replace("\r", "").Replace("\n", "")) return ValidateComposed(text);
                throw new ArgumentException("content 与富文本片段内容不一致。");
            }
            if (previousContent != null && previousContent.Replace("\r", "").Replace("\n", "") == joined.Replace("\r", "").Replace("\n", ""))
                return ValidateComposed(previousContent);
            return ValidateComposed(joined);
        }

        private static void ValidateStyle(object value)
        {
            foreach (var property in ScalarProperties(value.GetType()))
            {
                object item = property.GetValue(value);
                if (item == null) continue; // 富文本 null 表示继承，保留原协议。
                string name = property.Name;
                if (name is "BorderColor" or "BackgroundColor") ValidatePaint((string)item);
                if (name == "ShadowColor") ValidateColor((string)item);
                if (name is "BorderOpacity" or "BackgroundOpacity" or "ShadowOpacity") Range(Convert.ToDouble(item), 0, 100, name);
                if (name is "BorderRadius" or "BackgroundRadius") Range(Convert.ToDouble(item), 0, 100, name);
                if (name == "BorderWidth") Range(Convert.ToDouble(item), 0, 20, name);
                if (name is "ShadowOffsetX" or "ShadowOffsetY") Range(Convert.ToDouble(item), -1000, 1000, name);
                if (name == "ShadowBlur") Range(Convert.ToDouble(item), 0, 1000, name);
                if (name == "ShadowType") Range(Convert.ToDouble(item), 0, 3, name);
                if (name == "ShadowPreset" && Convert.ToInt32(item) is not (0 or 1 or 2 or 3 or 11 or 12 or 13 or 21 or 22 or 23))
                    throw new ArgumentException("shadowPreset 为 0、1–3、11–13 或 21–23。");
            }
        }

        private static async Task SetBackgroundAsync(CanvasDbContext db, Slide slide, JsonElement args, CancellationToken ct)
        {
            string kind = CanvasMcpArguments.GetRequiredString(args, "kind");
            if (kind is not ("image" or "video" or "clear")) throw new ArgumentException("kind 为 image/video/clear。");
            bool hasPath = args.TryGetProperty("path", out var pathValue);
            bool hasId = args.TryGetProperty("mediaId", out _);
            bool hasLoop = args.TryGetProperty("videoLoopEnabled", out var loop);
            bool hasVolume = args.TryGetProperty("videoVolume", out var volume);
            if (kind != "video" && (hasLoop || hasVolume)) throw new ArgumentException("视频配置仅适用于 kind=video。");
            string path = null;
            if (kind == "clear")
            {
                if (hasPath || hasId) throw new ArgumentException("清除背景时省略 path 和 mediaId。");
            }
            else
            {
                if (hasPath == hasId) throw new ArgumentException("path 和 mediaId 请提供其中一个。");
                if (hasId)
                {
                    int id = CanvasMcpArguments.GetRequiredInt32(args, "mediaId");
                    var media = await db.MediaFiles.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id, ct)
                        ?? throw new ArgumentException("素材不存在。");
                    if (!string.Equals(media.FileTypeString, kind, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("素材类型与 kind 不一致。");
                    path = media.Path;
                }
                else path = pathValue.GetString();
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) throw new ArgumentException("背景文件请使用绝对路径。");
                path = Path.GetFullPath(path);
                if (!File.Exists(path)) throw new ArgumentException("背景文件不存在。");
                string extension = Path.GetExtension(path);
                bool valid = kind == "image" ? ImageFileSupport.IsImageExtension(extension)
                    : ImportManager.VideoExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
                if (!valid) throw new ArgumentException("背景文件格式与 kind 不一致或尚未支持。");
                if (kind == "image" && SkiaWpfHelper.LoadBitmapSource(path) == null) throw new ArgumentException("背景图片读取失败。");
            }
            if (hasLoop) slide.VideoLoopEnabled = loop.GetBoolean();
            if (hasVolume) { double number = volume.GetDouble(); Range(number, 0, 1, "videoVolume"); slide.VideoVolume = number; }
            slide.BackgroundImagePath = path;
            slide.VideoBackgroundEnabled = kind == "video";
            // 背景和分割区域是不同层；更换背景保留区域、图片及布局。
            slide.BackgroundGradientEnabled = false;
            slide.BackgroundGradientStartColor = null;
            slide.BackgroundGradientEndColor = null;
            slide.BackgroundOpacity = 0;
            if (kind == "clear") slide.BackgroundColor = "#FFFFFF";
        }

        private object NoticeState(TextProject project, Slide slide)
        {
            var notice = slide.Elements.SingleOrDefault(e => e.ComponentType == NoticeComponentFactory.NoticeComponentType);
            return new { projectId = project.Id, slideId = slide.Id, stateSha256 = SlideHash(project, slide),
                notice = notice == null ? null : new { properties = Scalars(notice), config = NoticeComponentConfigCodec.Deserialize(notice.ComponentConfigJson) },
                runtimeControlTool = "control_slide_notice", runtimeStateTool = "get_slide_notice_runtime" };
        }

        private void ApplyNotice(CanvasDbContext db, Slide slide, string tool, JsonElement args)
        {
            var notice = slide.Elements.SingleOrDefault(e => e.ComponentType == NoticeComponentFactory.NoticeComponentType);
            if (tool == "create_slide_notice")
            {
                if (notice != null) throw new ArgumentException("该页面已有通知，请使用 update_slide_notice。");
                if (slide.Elements.Count >= 500) throw new ArgumentException("每页最多 500 个元素。");
                var size = _canvasSize();
                notice = NoticeComponentFactory.BuildDefault(slide.Id, (int)size.Width, (int)size.Height,
                    slide.Elements.Count == 0 ? 0 : slide.Elements.Max(e => e.ZIndex) + 1, "#FFFFFF");
                slide.Elements.Add(notice);
            }
            else if (notice == null) throw new ArgumentException("该页面没有通知。");
            if (tool == "delete_slide_notice")
            {
                Confirm(args); db.RichTextSpans.RemoveRange(notice.RichTextSpans);
                db.TextElements.Remove(notice); slide.Elements.Remove(notice); return;
            }
            var cfg = NoticeComponentConfigCodec.Deserialize(notice.ComponentConfigJson);
            double originalY = notice.Y, originalHeight = notice.Height;
            var canvasSize = _canvasSize();
            bool hasConfig = args.TryGetProperty("config", out var config);
            bool hasProperties = args.TryGetProperty("properties", out var properties);
            if (tool == "update_slide_notice" && !hasConfig && !hasProperties) throw new ArgumentException("请提供 config 或 properties。");
            if (hasConfig)
            {
                if (config.ValueKind != JsonValueKind.Object) throw new ArgumentException("config 必须是对象。");
                ValidateFields(config, YongMuSlideTools.NoticeConfigProperties.Keys);
                foreach (var field in config.EnumerateObject())
                {
                    if (!YongMuSlideTools.NoticeConfigProperties.ContainsKey(field.Name)) throw new ArgumentException($"通知配置字段 {field.Name} 未接入。");
                    switch (field.Name)
                    {
                        case "positionFlags": int flags = field.Value.GetInt32(); Range(flags, 1, 7, field.Name); cfg.PositionFlags = (NoticePositionFlags)flags; break;
                        case "direction": int direction = field.Value.GetInt32(); Range(direction, 0, 2, field.Name); cfg.Direction = (NoticeDirection)direction; break;
                        case "speed": int speed = field.Value.GetInt32(); Range(speed, 0, 100, field.Name); cfg.Speed = speed; break;
                        case "durationMinutes": int duration = field.Value.GetInt32(); Range(duration, 1, 10, field.Name); cfg.DurationMinutes = duration; break;
                        case "backgroundOpacity": int opacity = field.Value.GetInt32(); Range(opacity, 0, 100, field.Name); cfg.BackgroundOpacity = opacity; break;
                        case "barHeight": double height = field.Value.GetDouble(); Range(height, 40, 320, field.Name); cfg.BarHeight = height; break;
                        case "defaultColorHex": string color = field.Value.GetString();
                            if (color == null || !System.Text.RegularExpressions.Regex.IsMatch(color, "^#(?:[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$")) throw new ArgumentException("defaultColorHex 为 #RRGGBB 或 #AARRGGBB。");
                            ValidateColor(color); cfg.DefaultColorHex = color; break;
                        case "autoClose": cfg.AutoClose = field.Value.GetBoolean(); break;
                    }
                }
                cfg.Position = NoticeComponentConfig.GetPrimaryPosition(cfg.PositionFlags);
                if (config.TryGetProperty("barHeight", out _)) notice.Height = cfg.BarHeight;
                if (config.TryGetProperty("defaultColorHex", out _)) notice.BackgroundColor = cfg.DefaultColorHex;
                if (config.TryGetProperty("backgroundOpacity", out _)) notice.BackgroundOpacity = cfg.BackgroundOpacity;
                if (config.TryGetProperty("direction", out _)) notice.TextAlign = cfg.Direction == NoticeDirection.RightToLeft ? "Right" : "Left";
            }
            if (hasProperties)
            {
                Patch(notice, properties, YongMuSlideTools.NoticeElementProperties.Keys);
                if (properties.TryGetProperty("content", out _)) { db.RichTextSpans.RemoveRange(notice.RichTextSpans); notice.RichTextSpans.Clear(); }
                // 几何/背景字段与配置保持单一状态，不允许下一次打开被配置覆盖。
                cfg.BarHeight = notice.Height; cfg.DefaultColorHex = notice.BackgroundColor; cfg.BackgroundOpacity = notice.BackgroundOpacity;
            }
            Range(notice.Height, 40, 320, "height");
            bool positionChanged = hasConfig && (config.TryGetProperty("positionFlags", out _) || config.TryGetProperty("barHeight", out _));
            bool heightChanged = hasProperties && properties.TryGetProperty("height", out _);
            if ((positionChanged || heightChanged) && !(hasProperties && properties.TryGetProperty("y", out _)))
            {
                var position = NoticeComponentConfig.ResolveCanvasPosition(cfg.PositionFlags, originalY, originalHeight, canvasSize.Height);
                notice.Y = position switch { NoticePosition.Center => Math.Max(0, (canvasSize.Height - notice.Height) / 2), NoticePosition.Bottom => Math.Max(0, canvasSize.Height - notice.Height), _ => 0 };
            }
            if (!System.Text.RegularExpressions.Regex.IsMatch(notice.BackgroundColor ?? "", "^#(?:[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$")) throw new ArgumentException("通知背景色为 #RRGGBB 或 #AARRGGBB。");
            ValidateElement(notice); ValidateStyle(notice);
            notice.ComponentConfigJson = NoticeComponentConfigCodec.Serialize(cfg);
        }
    }
}
