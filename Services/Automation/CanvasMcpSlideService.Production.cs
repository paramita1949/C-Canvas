using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Database;
using ImageColorChanger.Database.Models;
using Microsoft.EntityFrameworkCore;

namespace ImageColorChanger.Services.Automation
{
    public sealed partial class CanvasMcpSlideService
    {
        private async Task<TextProject> FindNamedProjectAsync(CanvasDbContext db, string name, CancellationToken ct)
        {
            var matches = await db.TextProjects.Where(p => p.Name.Trim().ToUpper() == name.ToUpper()).Select(p => p.Id).Take(3).ToArrayAsync(ct);
            if (matches.Length > 1) throw new InvalidOperationException("已有多个同名项目（ID：" + string.Join(",", matches) + "），请用list_slide_projects选定真实项目ID继续编辑；本次未新建项目。");
            return matches.Length == 0 ? null : await LoadProjectAsync(db, matches[0], ct);
        }
        private async Task<object> ExecuteSlideProductionAsync(string tool, JsonElement args, CancellationToken ct)
        {
            if (_layoutQuality == null) throw new InvalidOperationException("原文字测量服务尚未就绪。");
            ValidateFields(args, tool == "create_slide_deck" ? new[] { "name", "projectId", "pages", "requestId", "minimumFontSize", "expectedStateSha256",
                "existingSlides", "confirmReplace", "replaceSlideIds" } :
                tool == "validate_slide_project" ? new[] { "projectId" } : new[] { "projectId", "expectedStateSha256", "repairLayout", "minimumFontSize", "requestId" });
            using var db = _createContext();
            bool write = tool != "validate_slide_project";
            using var tx = write ? await db.Database.BeginTransactionAsync(ct) : null;
            var size = _canvasSize();
            double minimum = args.TryGetProperty("minimumFontSize", out var font) ? font.GetDouble() : 24;
            if (!double.IsFinite(minimum) || minimum < 12 || minimum > 72) throw new ArgumentException("minimumFontSize为12–72。");
            TextProject project; TextProject before = null;
            bool created = false; string existingMode = null; int[] removedIds = Array.Empty<int>();
            Slide[] addedPages = null; ProductionReceipt receipt = null; string receiptKey = null;
            int insertionIndex = 0;
            if (tool == "create_slide_deck")
            {
                BeforeEditWrite(0);
                string requestId = CanvasMcpArguments.GetOptionalString(args, "requestId");
                string requestHash = Hash(args);
                receiptKey = ProductionReceiptKey(requestId);
                var prior = receiptKey == null ? null : await db.Settings.SingleOrDefaultAsync(s => s.Key == receiptKey, ct);
                if (prior != null)
                {
                    receipt = JsonSerializer.Deserialize<ProductionReceipt>(prior.Value);
                    if (receipt == null || receipt.ExpiresUtc <= DateTime.UtcNow)
                        throw new InvalidOperationException("此制作请求记录已到期，请先读取项目确认现状，再使用新的requestId；不自动追加或重建。");
                    if (receipt.RequestHash != requestHash) throw new InvalidOperationException("requestId已用于不同内容，请读取原项目并为新任务使用新的requestId。");
                    project = await LoadProjectAsync(db, receipt.ProjectId, ct) ?? throw new InvalidOperationException("此请求已经执行，但目标项目已删除；不自动重建。");
                    if (receipt.AddedSlideIds.Any(id => project.Slides.All(s => s.Id != id)))
                        throw new InvalidOperationException("此请求已经执行，但制作页面发生变化；请读取原项目，不再次追加。");
                    return new { saved = true, created = false, reused = true, constructionApplied = true, requestReplayed = true,
                        project = ProjectState(project), affectedSlideIds = receipt.AddedSlideIds,
                        note = "已读取同账号制作请求的保存结果，未重复追加页面；缩略图按现有页面重新核验。" };
                }
                string name = args.TryGetProperty("name", out _) ? Name(args, "name") : null;
                TextProject existing;
                if (args.TryGetProperty("projectId", out _))
                {
                    int id = CanvasMcpArguments.GetRequiredInt32(args, "projectId");
                    existing = await LoadProjectAsync(db, id, ct) ?? throw new InvalidOperationException("指定项目不存在；本次未创建其他项目。");
                    if (name != null && !string.Equals(existing.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("projectId与指定项目名称不一致，请重新搜索目标项目。");
                }
                else
                {
                    if (name == null) throw new ArgumentException("提供projectId或明确的项目name。");
                    existing = await FindNamedProjectAsync(db, name, ct);
                }
                existingMode = CanvasMcpArguments.GetOptionalString(args, "existingSlides", "append");
                if (existingMode is not ("append" or "replace" or "preserve")) throw new ArgumentException("existingSlides为append/replace/preserve。");
                if (existingMode != "replace" && (args.TryGetProperty("replaceSlideIds", out _) || args.TryGetProperty("confirmReplace", out _)))
                    throw new ArgumentException("替换参数只用于existingSlides=replace。");
                if (existing != null && existingMode == "preserve")
                    return new { saved = true, created = false, reused = true, constructionApplied = false, project = ProjectState(existing),
                        note = "保留指定项目和全部旧页面，本次未写入新页面。" };
                if (existing != null)
                {
                    BeforeEditWrite(existing.Id); CheckHash(args, ProjectHash(existing));
                    if (requestId.Length == 0) throw new ArgumentException("向已有项目制作页面需要稳定requestId；重试保持不变。");
                    project = existing; before = CloneProjectGraph(project);
                    insertionIndex = project.Slides.Count;
                    if (existingMode == "replace")
                    {
                        if (!CanvasMcpArguments.GetOptionalBoolean(args, "confirmReplace"))
                            throw new InvalidOperationException("替换旧页需要明确confirmReplace=true；未确认时保留全部旧页。");
                        removedIds = args.TryGetProperty("replaceSlideIds", out _) ? RequiredArray(args, "replaceSlideIds", 100).Select(s => s.GetInt32()).ToArray()
                            : project.Slides.Select(s => s.Id).ToArray();
                        if (removedIds.Distinct().Count() != removedIds.Length || removedIds.Any(id => project.Slides.All(s => s.Id != id)) ||
                            args.TryGetProperty("replaceSlideIds", out _) && removedIds.Length == 0)
                            throw new ArgumentException("replaceSlideIds须为该项目真实且不重复的旧页面ID。");
                        _beforeSlideRemoval?.Invoke(project.Id, removedIds);
                        insertionIndex = Array.FindIndex(Ordered(project).ToArray(), s => removedIds.Contains(s.Id));
                        if (insertionIndex < 0) insertionIndex = 0;
                        foreach (var old in project.Slides.Where(s => removedIds.Contains(s.Id)).ToArray())
                        { db.Slides.Remove(old); project.Slides.Remove(old); }
                        int order = 1; foreach (var page in Ordered(project)) page.SortOrder = order++;
                    }
                }
                else
                {
                    if (existingMode != "append") throw new InvalidOperationException("未找到已有项目，保留或替换模式不自动新建。");
                    project = new TextProject { Name = name, CanvasWidth = (int)size.Width, CanvasHeight = (int)size.Height,
                        SortOrder = (await db.TextProjects.MaxAsync(p => (int?)p.SortOrder, ct) ?? 0) + 1 };
                    created = true;
                }
                var pages = RequiredArray(args, "pages", 100);
                if (pages.Length == 0) throw new ArgumentException("pages至少一页。");
                if (project.Slides.Count + pages.Length > 5000) throw new ArgumentException("项目最多5000页。");
                var originalIds = project.Slides.Select(s => s.Id).ToHashSet();
                foreach (var page in pages)
                {
                    ValidateFields(page, new[] { "title", "properties", "elements", "background" });
                    var slide = new Slide { Title = Name(page, "title"), SortOrder = project.Slides.Select(s => s.SortOrder).DefaultIfEmpty().Max() + 1,
                        SplitMode = -1, BackgroundColor = "#FFFFFF" };
                    if (page.TryGetProperty("properties", out var props)) { Patch(slide, props, YongMuSlideTools.SlideProperties.Keys); ValidateSlide(slide); }
                    if (page.TryGetProperty("elements", out _))
                    {
                        var elements = RequiredArray(page, "elements", 100);
                        foreach (var element in elements) ValidateFields(element, new[] { "properties", "richTextSpans" });
                        var operations = elements.Select(e => new { action = "create", properties = RequiredObject(e, "properties"),
                            richTextSpans = e.TryGetProperty("richTextSpans", out var spans) ? spans : JsonSerializer.SerializeToElement(Array.Empty<object>()) }).ToArray();
                        if (operations.Length > 0) ApplyElements(db, slide, JsonSerializer.SerializeToElement(new { operations }));
                    }
                    if (page.TryGetProperty("background", out var background))
                    { ValidateFields(background, new[] { "kind", "path", "mediaId", "videoLoopEnabled", "videoVolume" }); await SetBackgroundAsync(db, slide, background, ct); }
                    var quality = _layoutQuality.Fit(slide, size.Width, size.Height, minimum, ct);
                    if (!quality.Passed) throw new InvalidOperationException("第" + slide.SortOrder + "页文字尚有裁切或遮盖，请拆分内容或调整布局。" + JsonSerializer.Serialize(quality));
                    project.Slides.Add(slide);
                    InsertSlide(project, slide, insertionIndex++);
                }
                addedPages = project.Slides.Where(s => !originalIds.Contains(s.Id)).ToArray();
                if (created) db.TextProjects.Add(project);
                else project.ModifiedTime = DateTime.Now;
            }
            else
            {
                int projectId = CanvasMcpArguments.GetRequiredInt32(args, "projectId");
                project = await LoadProjectAsync(db, projectId, ct) ?? throw new InvalidOperationException("项目不存在。");
                if (project.Slides.Count > 100) throw new InvalidOperationException("制作收尾每项目最多100页，请分批处理更大的项目。");
                if (tool == "validate_slide_project") return new { projectId, saved = false, stateSha256 = ProjectHash(project),
                    pages = Ordered(project).Select(s => new { slideId = s.Id, quality = _layoutQuality.Analyze(s, size.Width, size.Height, ct) }).ToArray() };
                BeforeEditWrite(projectId); CheckHash(args, ProjectHash(project)); before = CloneProjectGraph(project);
                bool repair = CanvasMcpArguments.GetOptionalBoolean(args, "repairLayout", true);
                foreach (var slide in project.Slides)
                {
                    var quality = repair ? _layoutQuality.Fit(slide, size.Width, size.Height, minimum, ct) : _layoutQuality.Analyze(slide, size.Width, size.Height, ct);
                    if (!quality.Passed) throw new InvalidOperationException("页面" + slide.Id + "尚有裁切或遮盖，请拆页后再完成制作。" + JsonSerializer.Serialize(quality));
                    slide.ModifiedTime = DateTime.Now;
                }
                project.ModifiedTime = DateTime.Now;
            }
            BeforeEditWrite(project.Id); ct.ThrowIfCancellationRequested(); await db.SaveChangesAsync(ct);
            if (tool == "create_slide_deck" && receiptKey != null)
            {
                receipt = new ProductionReceipt(Hash(args), project.Id, addedPages.Select(s => s.Id).ToArray(), DateTime.UtcNow.AddHours(24));
                db.Settings.Add(new Setting { Key = receiptKey, Value = JsonSerializer.Serialize(receipt) });
                // Durable idempotency receipt and pages are committed together. No raw account or document text is stored.
                await PruneProductionReceiptsAsync(db, ct); await db.SaveChangesAsync(ct);
            }
            await db.Entry(project).ReloadAsync(ct); foreach (var slide in project.Slides) await db.Entry(slide).ReloadAsync(ct);
            if (removedIds.Length > 0) _beforeSlideRemoval?.Invoke(project.Id, removedIds);
            BeforeEditWrite(project.Id); await tx.CommitAsync(ct);
            if (before != null) RecordEdit(tool, before, project);
            return new { saved = true, created, reused = tool == "create_slide_deck" && !created, constructionApplied = true, layoutValidated = true,
                existingSlides = existingMode, replacedSlideIds = removedIds,
                project = ProjectState(project), affectedSlideIds = addedPages == null ? Ordered(project).Select(s => s.Id).ToArray() : addedPages.Select(s => s.Id).ToArray(),
                note = "全部页面已一次事务保存；缩略图与编辑器同步由主程序收尾结果分别核对。" };
        }
        private sealed record ProductionReceipt(string RequestHash, int ProjectId, int[] AddedSlideIds, DateTime ExpiresUtc);
        private string ProductionReceiptKey(string requestId)
        {
            if (requestId.Length == 0) return null;
            if (requestId.Length > 200) throw new ArgumentException("requestId最多200字。");
            string owner = _productionOwner();
            if (string.IsNullOrWhiteSpace(owner)) throw new UnauthorizedAccessException("制作请求身份已失效。");
            return "mcp.slides.production." + Hash(new { owner, requestId });
        }
        private static async Task PruneProductionReceiptsAsync(CanvasDbContext db, CancellationToken ct)
        {
            var receipts = await db.Settings.Where(s => s.Key.StartsWith("mcp.slides.production.")).ToArrayAsync(ct);
            var ordered = receipts.Select(s => new { Row = s, Receipt = JsonSerializer.Deserialize<ProductionReceipt>(s.Value) })
                .OrderByDescending(s => s.Receipt?.ExpiresUtc).ToArray();
            foreach (var row in ordered.Select((s, i) => new { s.Row, s.Receipt, Index = i }))
                if (row.Receipt == null || row.Receipt.ExpiresUtc <= DateTime.UtcNow || row.Index >= 127) db.Settings.Remove(row.Row);
        }
    }
}
