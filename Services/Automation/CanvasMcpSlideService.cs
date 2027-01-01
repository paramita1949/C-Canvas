using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Database;
using ImageColorChanger.Database.Models;
using Microsoft.EntityFrameworkCore;
using ImageColorChanger.Services.TextEditor.Rendering;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>后台幻灯片编辑。每次请求使用独立上下文和事务，不污染本地编辑器的跟踪实体。</summary>
    public sealed partial class CanvasMcpSlideService
    {
        private readonly Func<CanvasDbContext> _createContext;
        private readonly Action<int> _beforeWrite;
        private readonly Action<int, int[]> _beforeSlideRemoval;
        private readonly Func<(double Width, double Height)> _canvasSize;
        private readonly AsyncLocal<(double Width, double Height)?> _operationCanvasSize = new();
        private readonly SlideLayoutQualityService _layoutQuality;
        private readonly Func<string> _productionOwner;
        // editIdentity由宿主提供账号+登录会话标识；省略时只隔离服务实例，不代表跨账号会话隔离。
        public CanvasMcpSlideService(Func<CanvasDbContext> createContext, Action<int> beforeWrite,
            Func<(double Width, double Height)> canvasSize, Func<string> editIdentity = null, Action<int, int[]> beforeSlideRemoval = null,
            SlideLayoutQualityService layoutQuality = null, Func<string> productionOwner = null)
        {
            _createContext = createContext; _beforeWrite = beforeWrite;
            _canvasSize = () => _operationCanvasSize.Value ?? canvasSize();
            _editIdentity = editIdentity ?? (() => _localEditIdentity);
            _beforeSlideRemoval = beforeSlideRemoval;
            _layoutQuality = layoutQuality;
            _productionOwner = productionOwner ?? _editIdentity;
        }

        public async Task<object> ExecuteAsync(string tool, JsonElement args, CancellationToken ct)
        {
            await _editGate.WaitAsync(ct);
            var previousSize = _operationCanvasSize.Value;
            _operationCanvasSize.Value = _canvasSize();
            try { return await ExecuteGuardedAsync(tool, args, ct); }
            finally { _operationCanvasSize.Value = previousSize; _editGate.Release(); }
        }

        private async Task<object> ExecuteCoreAsync(string tool, JsonElement args, CancellationToken ct)
        {
            using var db = _createContext();
            if (tool == "list_slide_projects")
            {
                string query = CanvasMcpArguments.GetOptionalString(args, "query");
                int offset = OptionalInt(args, "offset", 0), limit = OptionalInt(args, "limit", 50);
                if (offset < 0 || limit < 1 || limit > 100) throw new ArgumentException("offset 至少为 0，limit 为 1–100。");
                var projects = db.TextProjects.AsNoTracking().Where(p => p.Name.Contains(query));
                int total = await projects.CountAsync(ct);
                var rows = await projects.OrderBy(p => p.SortOrder).ThenBy(p => p.Id).Skip(offset).Take(limit)
                    .Select(p => new { p.Id, p.Name, p.CanvasWidth, p.CanvasHeight, slideCount = p.Slides.Count }).ToArrayAsync(ct);
                return new { projects = rows, total, offset, nextOffset = offset + rows.Length < total ? (int?)(offset + rows.Length) : null, canvas = Canvas() };
            }
            if (tool == "create_slide_project")
            {
                ValidateFields(args, new[] { "name", "requestId" });
                string name = Name(args, "name");
                BeforeEditWrite(0);
                using var tx = await db.Database.BeginTransactionAsync(ct);
                var existing = await FindNamedProjectAsync(db, name, ct);
                if (existing != null)
                    return new { saved = true, created = false, reused = true, project = ProjectState(existing),
                        note = "同名项目已存在，请在返回的项目上继续编辑，不重复创建。" };
                var size = _canvasSize();
                var project = new TextProject { Name = name, CanvasWidth = (int)size.Width, CanvasHeight = (int)size.Height,
                    SortOrder = (await db.TextProjects.MaxAsync(p => (int?)p.SortOrder, ct) ?? 0) + 1 };
                project.Slides.Add(new Slide { Title = "幻灯片 1", SortOrder = 1, SplitMode = -1, BackgroundColor = "#FFFFFF" });
                db.TextProjects.Add(project); await db.SaveChangesAsync(ct);
                await db.Entry(project).ReloadAsync(ct);
                foreach (var page in project.Slides) await db.Entry(page).ReloadAsync(ct);
                BeforeEditWrite(0); ct.ThrowIfCancellationRequested(); await tx.CommitAsync(ct);
                return new { saved = true, created = true, reused = false, project = ProjectState(project), openLocation = $"咏慕投影 → 幻灯片 → {project.Name}" };
            }

            int projectId = CanvasMcpArguments.GetRequiredInt32(args, "projectId");
            bool readOnly = tool is "get_slide_project" or "list_slides" or "get_slide_state" or "get_slide_notice";
            if (!readOnly) BeforeEditWrite(projectId);
            // 写事务从读取状态之前开始，状态检查与提交之间不留数据库写入窗口。
            using var transaction = readOnly ? null : await db.Database.BeginTransactionAsync(ct);
            var target = await db.TextProjects.Include(p => p.Elements).ThenInclude(e => e.RichTextSpans)
                .Include(p => p.Slides).ThenInclude(s => s.Elements).ThenInclude(e => e.RichTextSpans)
                .SingleOrDefaultAsync(p => p.Id == projectId, ct) ?? throw new InvalidOperationException("项目不存在。");
            if (tool == "get_slide_project") return ProjectState(target);
            if (tool == "list_slides") return new { projectId, canvas = Canvas(), slides = Ordered(target).Select(s => new
                { s.Id, s.Title, s.SortOrder, elementCount = s.Elements.Count, stateSha256 = SlideHash(target, s) }).ToArray() };
            Slide slide = null;
            if (tool is "get_slide_state" or "update_slide" or "delete_slide" or "duplicate_slide" or "apply_slide_elements" or "set_slide_background" or "get_slide_notice" or "create_slide_notice" or "update_slide_notice" or "delete_slide_notice")
            {
                int slideId = CanvasMcpArguments.GetRequiredInt32(args, "slideId");
                slide = target.Slides.SingleOrDefault(s => s.Id == slideId) ?? throw new InvalidOperationException("该页面不属于指定项目。");
                if (tool == "get_slide_state") return SlideState(target, slide);
                if (tool == "get_slide_notice") return NoticeState(target, slide);
            }
            CheckHash(args, slide == null ? ProjectHash(target) : SlideHash(target, slide));
            var before = CloneProjectGraph(target);
            if (tool == "update_slide_project") target.Name = Name(args, "name");
            else if (tool == "delete_slide_project")
            {
                Confirm(args); db.TextProjects.Remove(target);
            }
            else if (tool == "create_slide")
            {
                slide = new Slide { ProjectId = target.Id, Title = Name(args, "title"),
                    SortOrder = target.Slides.Count == 0 ? 1 : target.Slides.Max(s => s.SortOrder) + 1,
                    SplitMode = -1, BackgroundColor = "#FFFFFF" };
                target.Slides.Add(slide);
                InsertSlide(target, slide, OptionalInt(args, "insertIndex", target.Slides.Count - 1));
            }
            else if (tool == "duplicate_slide")
            {
                var copy = CloneSlideGraph(slide, false);
                copy.ProjectId = target.Id; copy.Title = CanvasMcpArguments.GetOptionalString(args, "title", slide.Title + " 副本");
                if (string.IsNullOrWhiteSpace(copy.Title) || copy.Title.Length > 200) throw new ArgumentException("标题为 1–200 字。");
                copy.SortOrder = target.Slides.Max(s => s.SortOrder) + 1;
                ValidateCopiedSlide(copy);
                if (target.Slides.Count >= 5000) throw new ArgumentException("每项目最多5000页。");
                target.Slides.Add(copy); slide = copy;
            }
            else if (tool == "update_slide")
            {
                var properties = RequiredObject(args, "properties");
                Patch(slide, properties, YongMuSlideTools.SlideProperties.Keys);
                bool solidSpecified = properties.TryGetProperty("backgroundColor", out _);
                bool gradientSpecified = properties.TryGetProperty("backgroundGradientEnabled", out var gradientEnabled);
                if (solidSpecified || gradientSpecified && gradientEnabled.GetBoolean())
                {
                    slide.BackgroundImagePath = null; slide.VideoBackgroundEnabled = false;
                }
                if (solidSpecified && !gradientSpecified) slide.BackgroundGradientEnabled = false;
                ValidateSlide(slide);
            }
            else if (tool == "delete_slide")
            {
                Confirm(args); db.Slides.Remove(slide); target.Slides.Remove(slide); slide = null;
                int order = 1; foreach (var item in Ordered(target)) item.SortOrder = order++;
            }
            else if (tool == "reorder_slides")
            {
                var ids = RequiredArray(args, "slideIds", 5000).Select(e => e.GetInt32()).ToArray();
                if (ids.Length != target.Slides.Count || ids.Distinct().Count() != ids.Length || ids.Any(id => target.Slides.All(s => s.Id != id)))
                    throw new ArgumentException("slideIds 必须包含项目全部页面，且每页仅出现一次。");
                for (int i = 0; i < ids.Length; i++) target.Slides.Single(s => s.Id == ids[i]).SortOrder = i + 1;
            }
            else if (tool == "apply_slide_elements") ApplyElements(db, slide, args);
            else if (tool == "set_slide_background") await SetBackgroundAsync(db, slide, args, ct);
            else if (tool is "create_slide_notice" or "update_slide_notice" or "delete_slide_notice") ApplyNotice(db, slide, tool, args);
            else throw new ArgumentException("未知幻灯片操作。");
            target.ModifiedTime = DateTime.Now;
            if (slide != null) slide.ModifiedTime = DateTime.Now;
            BeforeEditWrite(projectId); ct.ThrowIfCancellationRequested();
            await db.SaveChangesAsync(ct);
            await ResolveCopiedPairsAsync(db, target, ct);
            // 日期列按秒保存；提交后从数据库回读，返回的哈希可直接用于下一次操作。
            if (tool == "delete_slide_project")
            { BeforeEditWrite(projectId); await transaction.CommitAsync(ct); return new { saved = true, deletedProjectId = projectId }; }
            await db.Entry(target).ReloadAsync(ct);
            foreach (var item in target.Slides) await db.Entry(item).ReloadAsync(ct);
            BeforeEditWrite(projectId); await transaction.CommitAsync(ct);
            RecordEdit(tool, before, target);
            return new { saved = true, project = ProjectState(target), slide = slide == null ? null : SlideState(target, slide) };
        }

        public async Task<(TextProject Project, Slide Slide)> ReadSlideAsync(int projectId, int slideId, CancellationToken ct)
        {
            using var db = _createContext();
            var project = await db.TextProjects.AsNoTracking().SingleOrDefaultAsync(p => p.Id == projectId, ct)
                ?? throw new InvalidOperationException("项目不存在。");
            var slide = await db.Slides.AsNoTracking().Include(s => s.Elements).ThenInclude(e => e.RichTextSpans)
                .SingleOrDefaultAsync(s => s.Id == slideId && s.ProjectId == projectId, ct)
                ?? throw new InvalidOperationException("该页面不属于指定项目。");
            return (project, slide);
        }

        public object Canvas()
        {
            return Canvas(_canvasSize());
        }
        public object Canvas((double Width, double Height) size)
        {
            return new { width = size.Width, height = size.Height, units = "WPF DIP", origin = "top-left",
                xDirection = "right", yDirection = "down", aspectRatio = size.Width / size.Height,
                sizeSource = "editor-canvas/global-aspect-ratio",
                note = "元素坐标与编辑器画布一致；项目 canvasWidth/canvasHeight 是历史元数据，截图和窗口缩放不改变布局坐标。" };
        }
        private object ProjectPayload(TextProject project) => new { project = Scalars(project), canvas = Canvas(),
            legacyElements = project.Elements.OrderBy(e => e.Id).Select(ElementState).ToArray(),
            slides = Ordered(project).Select(s => new { slide = Scalars(s), elements = s.Elements.OrderBy(e => e.Id).Select(ElementState).ToArray() }).ToArray() };
        private object SlidePayload(TextProject project, Slide slide) => SlidePayload(project, slide, _canvasSize());
        public object SlidePayload(TextProject project, Slide slide, (double Width, double Height) size) => new { projectId = project.Id, canvas = Canvas(size),
            slide = Scalars(slide), elements = slide.Elements.OrderBy(e => e.Id).Select(ElementState).ToArray() };
        public object ProjectState(TextProject project) => new { project = Scalars(project), canvas = Canvas(), stateSha256 = ProjectHash(project),
            slides = Ordered(project).Select(s => new { s.Id, s.Title, s.SortOrder, elementCount = s.Elements.Count }).ToArray() };
        public object SlideState(TextProject project, Slide slide) => new { projectId = project.Id, slide = Scalars(slide), canvas = Canvas(),
            stateSha256 = SlideHash(project, slide), elements = slide.Elements.OrderBy(e => e.ZIndex).ThenBy(e => e.Id).Select(ElementState).ToArray(),
            layoutIssues = LayoutIssues(slide) };
        public string SlideHash(TextProject project, Slide slide) => Hash(SlidePayload(project, slide));
        public string SlideHash(TextProject project, Slide slide, (double Width, double Height) size) => Hash(SlidePayload(project, slide, size));
        private string ProjectHash(TextProject project) => Hash(ProjectPayload(project));
        private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, CanvasMcpJsonRpcRouter.JsonOptions)));
        private static IEnumerable<Slide> Ordered(TextProject project) => project.Slides.OrderBy(s => s.SortOrder).ThenBy(s => s.Id).ToArray();
        private static object ElementState(TextElement element) => new { properties = Scalars(element),
            richTextSpans = element.RichTextSpans.OrderBy(s => s.SpanOrder).ThenBy(s => s.Id).Select(Scalars).ToArray() };
        private object LayoutIssues(Slide slide)
        {
            var size = _canvasSize();
            var elements = slide.Elements.OrderBy(e => e.Id).ToArray();
            return new { outOfBounds = elements.Where(e => e.X < 0 || e.Y < 0 || e.X + e.Width > size.Width || e.Y + e.Height > size.Height)
                .Select(e => e.Id).ToArray(), overlaps = elements.SelectMany((a, i) => elements.Skip(i + 1)
                .Where(b => a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height)
                .Select(b => new { firstId = a.Id, secondId = b.Id })).Take(200).ToArray(),
                note = "overlaps 仅为矩形相交提示，叠层可能有意设计；文字溢出需检查实际预览。" };
        }

        private void ApplyElements(CanvasDbContext db, Slide slide, JsonElement args)
        {
            ValidateOrdinaryOperations(slide, args);
            var operations = RequiredArray(args, "operations", 100);
            if (operations.Length == 0) throw new ArgumentException("operations至少一项。");
            var seen = new HashSet<int>();
            foreach (var operation in operations)
            {
                ValidateFields(operation, new[] { "action", "id", "properties", "richTextSpans" });
                string action = CanvasMcpArguments.GetRequiredString(operation, "action");
                if (action == "create" && operation.TryGetProperty("id", out _)) throw new ArgumentException("create不指定实体id。");
                if (action == "delete" && (operation.TryGetProperty("properties", out _) || operation.TryGetProperty("richTextSpans", out _)))
                    throw new ArgumentException("delete只指定id，不附修改字段。");
                TextElement element;
                if (action == "create")
                {
                    if (slide.Elements.Count >= 500) throw new ArgumentException("每页最多 500 个元素。");
                    element = new TextElement { SlideId = slide.Id, FontSize = 60, FontColor = "#000000",
                        ZIndex = slide.Elements.Count == 0 ? 0 : slide.Elements.Max(e => e.ZIndex) + 1 };
                    slide.Elements.Add(element);
                }
                else
                {
                    int id = CanvasMcpArguments.GetRequiredInt32(operation, "id");
                    if (id <= 0) throw new ArgumentException("update/delete须使用真实正整数元素id。");
                    if (!seen.Add(id)) throw new ArgumentException("同一请求中每个元素仅操作一次。");
                    element = slide.Elements.SingleOrDefault(e => e.Id == id) ?? throw new ArgumentException("元素不属于目标页面。");
                    if (!string.IsNullOrEmpty(element.ComponentType) || element.IsSymmetric != 0 || element.SymmetricPairId.HasValue)
                        throw new InvalidOperationException("组件或对称元素请使用程序的对应设置入口。");
                }
                if (action == "delete")
                {
                    Confirm(args); db.TextElements.Remove(element); slide.Elements.Remove(element); continue;
                }
                if (action is not ("create" or "update")) throw new ArgumentException("action 应为 create/update/delete。");
                string previousContent = element.Content;
                var properties = RequiredObject(operation, "properties");
                Patch(element, properties, YongMuSlideTools.ElementProperties.Keys);
                ValidateElement(element);
                ValidateStyle(element);
                bool hasSpans = operation.TryGetProperty("richTextSpans", out var spans);
                if (hasSpans || properties.TryGetProperty("content", out _))
                {
                    db.RichTextSpans.RemoveRange(element.RichTextSpans); element.RichTextSpans.Clear();
                    if (hasSpans)
                    {
                        if (spans.ValueKind != JsonValueKind.Array || spans.GetArrayLength() > 500) throw new ArgumentException("richTextSpans 是最多 500 段的数组。");
                        int order = 0;
                        foreach (var item in spans.EnumerateArray())
                        {
                            var span = new RichTextSpan { SpanOrder = order++ };
                            Patch(span, item, YongMuSlideTools.SpanProperties.Keys);
                            ValidateStyle(span);
                            if (span.FontSize.HasValue) Range(span.FontSize.Value, 1, 1000, "fontSize");
                            if (span.Text == null || span.Text.Length > 50000) throw new ArgumentException("片段文本请使用最多 50000 字的字符串。");
                            Range(span.IsBold, 0, 1, "isBold"); Range(span.IsItalic, 0, 1, "isItalic"); Range(span.IsUnderline, 0, 1, "isUnderline");
                            if (span.ParagraphIndex < 0 || span.RunIndex < 0 || span.FormatVersion is not (null or "v2"))
                                throw new ArgumentException("富文本索引从0开始，formatVersion 为 v2 或 null。");
                            if (span.FontColor != null) ValidatePaint(span.FontColor);
                            if (span.FontFamily != null && (string.IsNullOrWhiteSpace(span.FontFamily) || span.FontFamily.Length > 200)) throw new ArgumentException("字体名称为 1–200 字。");
                            element.RichTextSpans.Add(span);
                        }
                        element.Content = ComposeSpanContent(element.RichTextSpans, properties, previousContent);
                    }
                }
            }
        }

        private static PropertyInfo[] ScalarProperties(Type type) => type.GetProperties().Where(p => p.GetCustomAttribute<ColumnAttribute>() != null)
            .OrderBy(p => p.Name, StringComparer.Ordinal).ToArray();
        private static Dictionary<string, object> Scalars(object entity) => ScalarProperties(entity.GetType()).ToDictionary(
            p => JsonNamingPolicy.CamelCase.ConvertName(p.Name), p => p.GetValue(entity));
        private static T CloneScalars<T>(T source, params string[] excluded) where T : new()
        {
            var copy = new T(); foreach (var property in ScalarProperties(typeof(T)).Where(p => !excluded.Contains(p.Name))) property.SetValue(copy, property.GetValue(source));
            return copy;
        }
        private static void Patch(object target, JsonElement properties, IEnumerable<string> allowed)
        {
            if (properties.ValueKind != JsonValueKind.Object) throw new ArgumentException("properties 必须是对象。");
            var names = allowed.ToHashSet(StringComparer.Ordinal);
            var mapped = ScalarProperties(target.GetType()).ToDictionary(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in properties.EnumerateObject())
            {
                if (!seen.Add(property.Name)) throw new ArgumentException($"字段{property.Name}重复。");
                if (!names.Contains(property.Name) || !mapped.TryGetValue(property.Name, out var member)) throw new ArgumentException($"字段 {property.Name} 未接入编辑。");
                object value = JsonSerializer.Deserialize(property.Value.GetRawText(), member.PropertyType);
                if (value is double number && !double.IsFinite(number)) throw new ArgumentException("数字必须有限。");
                if (value == null && member.PropertyType.IsValueType && Nullable.GetUnderlyingType(member.PropertyType) == null) throw new ArgumentException($"字段 {property.Name} 请提供有效值。");
                if (value is string text && text.Length > 50000) throw new ArgumentException("单字段文本最多 50000 字。");
                member.SetValue(target, value);
            }
        }
        private void ValidateElement(TextElement element)
        {
            if (element.Content == null) throw new ArgumentException("content 请使用字符串，清空时传空字符串。");
            var size = _canvasSize();
            Range(element.Width, 1, size.Width, "width"); Range(element.Height, 1, size.Height, "height");
            Range(element.X, 0, size.Width - element.Width, "x"); Range(element.Y, 0, size.Height - element.Height, "y");
            Range(element.FontSize, 1, 1000, "fontSize"); Range(element.LineSpacing, 1, 2.5, "lineSpacing"); Range(element.LetterSpacing, 0, .36, "letterSpacing");
            Range(element.BorderWidth, 0, 20, "borderWidth"); Range(element.BorderRadius, 0, 100, "borderRadius"); Range(element.BackgroundRadius, 0, 100, "backgroundRadius");
            Range(element.BorderOpacity, 0, 100, "borderOpacity"); Range(element.BackgroundOpacity, 0, 100, "backgroundOpacity");
            if (element.ZIndex < 0 || element.ZIndex > 100000) throw new ArgumentException("zIndex 为 0–100000。");
            if (string.IsNullOrWhiteSpace(element.FontFamily) || element.FontFamily.Length > 200) throw new ArgumentException("字体名称为 1–200 字。");
            if (element.TextAlign is not ("Left" or "Center" or "Right" or "Justify") || element.TextVerticalAlign is not ("Top" or "Middle" or "Bottom")) throw new ArgumentException("对齐方式无效。");
            Range(element.IsBold, 0, 1, "isBold"); Range(element.IsItalic, 0, 1, "isItalic"); Range(element.IsUnderline, 0, 1, "isUnderline");
            ValidatePaint(element.FontColor); ValidatePaint(element.BackgroundColor); ValidatePaint(element.BorderColor);
        }
        private static void ValidateSlide(Slide slide)
        {
            if (string.IsNullOrWhiteSpace(slide.Title) || slide.Title.Length > 200) throw new ArgumentException("标题为 1–200 字。");
            Range(slide.BackgroundOpacity, 0, 100, "backgroundOpacity");
            Range(slide.BackgroundGradientDirection, 0, 3, "backgroundGradientDirection");
            ValidateColor(slide.BackgroundColor);
            if (slide.BackgroundGradientEnabled) { ValidateColor(slide.BackgroundGradientStartColor); ValidateColor(slide.BackgroundGradientEndColor); }
        }
        private static void ValidateColor(string color) => _ = System.Windows.Media.ColorConverter.ConvertFromString(color);
        private static void Range(double number, double min, double max, string name)
        { if (!double.IsFinite(number) || number < min || number > max) throw new ArgumentException($"{name} 应为 {min}–{max}。"); }
        private static int OptionalInt(JsonElement args, string key, int fallback) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(key, out _) ? CanvasMcpArguments.GetRequiredInt32(args, key) : fallback;
        private static string Name(JsonElement args, string key)
        { var name = CanvasMcpArguments.GetRequiredString(args, key).Trim(); if (name.Length is < 1 or > 200) throw new ArgumentException($"{key} 为 1–200 字。"); return name; }
        private static JsonElement RequiredObject(JsonElement args, string key)
        { if (!args.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Object) throw new ArgumentException($"{key} 必须是对象。"); return value; }
        private static JsonElement[] RequiredArray(JsonElement args, string key, int max)
        { if (!args.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > max) throw new ArgumentException($"{key} 必须是最多 {max} 项的数组。"); return value.EnumerateArray().ToArray(); }
        private static void Confirm(JsonElement args)
        { if (!CanvasMcpArguments.GetOptionalBoolean(args, "confirm")) throw new ArgumentException("删除操作请传 confirm=true。"); }
        private static void CheckHash(JsonElement args, string actual)
        { if (!string.Equals(CanvasMcpArguments.GetRequiredString(args, "expectedStateSha256"), actual, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("目标状态已变化，请重新读取后编辑。"); }
    }
}
