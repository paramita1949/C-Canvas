using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Database;
using ImageColorChanger.Database.Models;
using ImageColorChanger.Database.Models.Enums;
using ImageColorChanger.Database.Models.DTOs;
using ImageColorChanger.Managers;
using ImageColorChanger.Utils;
using Microsoft.EntityFrameworkCore;

namespace ImageColorChanger.Services.Automation
{
    public sealed partial class CanvasMcpSlideService
    {
        private static readonly HashSet<string> ExtendedTools = new(StringComparer.Ordinal)
        {
            "get_slide_library_state", "duplicate_slide_project", "reorder_slide_projects", "copy_slide_to_project",
            "duplicate_slide_elements", "set_slide_text_range", "set_slide_symmetry", "import_slide_images",
            "set_slide_output_mode", "apply_slide_project_changes", "undo_slide_edit", "get_slide_edit_history", "commit_slide_edit",
            "create_slide_deck", "validate_slide_project", "finalize_slide_project"
        };
        private async Task<object> ExecuteGuardedAsync(string tool, JsonElement args, CancellationToken ct)
        {
            PruneEdits();
            if (args.ValueKind != JsonValueKind.Object || System.Text.Encoding.UTF8.GetByteCount(args.GetRawText()) > 1024 * 1024) throw new ArgumentException("请求为最多1MiB的JSON对象。");
            string owner = EditOwner(), requestId = args.TryGetProperty("requestId", out _) ? CanvasMcpArguments.GetRequiredString(args, "requestId") : "";
            if (requestId.Length > 200) throw new ArgumentException("requestId 最多200字。");
            string fingerprint = Hash(new { tool, args });
            bool remember = requestId.Length > 0 || tool is "create_slide_project" or "create_slide_deck" or "commit_slide_edit";
            string key = owner + "/" + (requestId.Length > 0 ? "id/" + requestId : tool == "commit_slide_edit"
                ? "draft/" + CanvasMcpArguments.GetRequiredString(args, "draftId") : "auto/" + fingerprint);
            if (remember && _replays.TryGetValue(key, out var replay))
            {
                if (replay.Owner != owner || replay.RequestHash != fingerprint) throw new ArgumentException("requestId 已用于不同请求。");
                return replay.Result;
            }
            _copiedPairs.Clear();
            _activeEditOwner = owner;
            try
            {
                if (ExtendedTools.Contains(tool) && tool is not ("create_slide_deck" or "validate_slide_project" or "finalize_slide_project")) ValidateExtendedFields(tool, args);
                object result = ExtendedTools.Contains(tool) ? await ExecuteExtendedAsync(tool, args, ct) : await ExecuteCoreAsync(tool, args, ct);
                if (remember)
                {
                    long bytes = JsonSerializer.SerializeToUtf8Bytes(result, CanvasMcpJsonRpcRouter.JsonOptions).LongLength;
                    while (_replays.Count > 0 && (_replays.Count >= 128 || _replays.Values.Sum(r => r.Bytes) + bytes > HistoryBudget))
                        _replays.Remove(_replays.OrderBy(r => r.Value.Expires).First().Key);
                    if (bytes <= HistoryBudget) _replays[key] = new ReplayEntry(fingerprint, result, owner, DateTime.UtcNow.AddMinutes(30), bytes);
                }
                return result;
            }
            finally { _copiedPairs.Clear(); _activeEditOwner = null; }
        }
        private static Task<TextProject> LoadProjectAsync(CanvasDbContext db, int id, CancellationToken ct) =>
            db.TextProjects.Include(p => p.Elements).ThenInclude(e => e.RichTextSpans)
                .Include(p => p.Slides).ThenInclude(s => s.Elements).ThenInclude(e => e.RichTextSpans)
                .SingleOrDefaultAsync(p => p.Id == id, ct);
        private static Slide FindSlide(TextProject project, JsonElement args) => project.Slides.SingleOrDefault(s =>
            s.Id == CanvasMcpArguments.GetRequiredInt32(args, "slideId")) ?? throw new ArgumentException("页面不属于指定项目。");
        private async Task<object> ExecuteExtendedAsync(string tool, JsonElement args, CancellationToken ct)
        {
            if (tool is "create_slide_deck" or "validate_slide_project" or "finalize_slide_project")
                return await ExecuteSlideProductionAsync(tool, args, ct);
            if (tool == "commit_slide_edit") return await CommitDraftAsync(args, ct);
            using var db = _createContext();
            if (tool is "get_slide_library_state" or "reorder_slide_projects")
            {
                using var transaction = tool == "reorder_slide_projects" ? await db.Database.BeginTransactionAsync(ct) : null;
                var library = await db.TextProjects.Include(p => p.Elements).ThenInclude(e => e.RichTextSpans)
                    .Include(p => p.Slides).ThenInclude(s => s.Elements).ThenInclude(e => e.RichTextSpans).ToArrayAsync(ct);
                string LibraryHash() => Hash(library.OrderBy(p => p.SortOrder).ThenBy(p => p.Id).Select(ProjectPayload).ToArray());
                if (tool == "get_slide_library_state") return new { stateSha256 = LibraryHash(), projects = library.OrderBy(p => p.SortOrder).ThenBy(p => p.Id).Select(ProjectState).ToArray() };
                CheckHash(args, LibraryHash());
                var ids = RequiredArray(args, "projectIds", 5000).Select(e => e.GetInt32()).ToArray();
                if (ids.Length != library.Length || ids.Distinct().Count() != ids.Length || ids.Any(id => library.All(p => p.Id != id)))
                    throw new ArgumentException("projectIds 须为完整项目列表且无重复。");
                foreach (int id in ids) BeforeEditWrite(id);
                for (int i = 0; i < ids.Length; i++) library.Single(p => p.Id == ids[i]).SortOrder = i + 1;
                await db.SaveChangesAsync(ct); foreach (int id in ids) BeforeEditWrite(id);
                await transaction.CommitAsync(ct);
                return new { saved = true, stateSha256 = LibraryHash(), projectIds = ids };
            }
            int projectId = CanvasMcpArguments.GetRequiredInt32(args, "projectId");
            if (tool == "get_slide_edit_history")
            {
                string owner = EditOwner();
                var current = await LoadProjectAsync(db, projectId, ct) ?? throw new ArgumentException("项目不存在。");
                if (owner != EditOwner()) throw new InvalidOperationException("编辑身份已变化，请重新读取历史。");
                string hash = ProjectHash(current);
                return new { projectId, stateSha256 = hash, maxEntries = 32, retentionMinutes = 30, historyBudgetBytes = HistoryBudget,
                    edits = _history.Where(e => e.Before.Id == projectId && e.Owner == owner).Reverse().Select(e => new
                    { editId = e.Id, tool = e.Tool, createdUtc = e.Created, committedStateSha256 = e.AfterHash, undoAvailable = e.AfterHash == hash }).ToArray() };
            }
            BeforeEditWrite(projectId);
            using var tx = await db.Database.BeginTransactionAsync(ct);
            var target = await LoadProjectAsync(db, projectId, ct) ?? throw new ArgumentException("项目不存在。");
            bool pageTool = tool is "copy_slide_to_project" or "duplicate_slide_elements" or "set_slide_text_range" or "set_slide_symmetry" or "set_slide_output_mode";
            Slide page = pageTool ? FindSlide(target, args) : null;
            CheckHash(args, page == null ? ProjectHash(target) : SlideHash(target, page));
            var before = CloneProjectGraph(target);
            TextProject savedTarget = target;
            EditEntry undone = null;
            if (tool == "duplicate_slide_project")
            {
                var copy = CloneScalars(target, "Id", "CreatedTime", "ModifiedTime");
                copy.Name = Name(args, "name");
                if (!string.IsNullOrEmpty(copy.BackgroundImagePath)) ValidateCopyResource(copy.BackgroundImagePath, false);
                copy.SortOrder = (await db.TextProjects.MaxAsync(p => (int?)p.SortOrder, ct) ?? 0) + 1;
                var legacyMap = target.Elements.ToDictionary(e => e.Id, e => CloneElementGraph(e, false));
                ValidatePairGraph(target.Elements);
                foreach (var legacy in target.Elements)
                {
                    var cloned = legacyMap[legacy.Id];
                    if (legacy.SymmetricPairId.HasValue)
                    {
                        if (!legacyMap.TryGetValue(legacy.SymmetricPairId.Value, out var pair)) throw new ArgumentException("旧版项目级配对引用超出项目。");
                        cloned.SymmetricPairId = null; _copiedPairs[cloned] = pair;
                    }
                    ValidateElement(cloned); ValidateStyle(cloned); copy.Elements.Add(cloned);
                }
                foreach (var slide in Ordered(target)) copy.Slides.Add(CloneSlideGraph(slide, false));
                if (copy.Slides.Count > 5000) throw new ArgumentException("每项目最多5000页。");
                foreach (var slide in copy.Slides) ValidateCopiedSlide(slide);
                db.TextProjects.Add(copy); savedTarget = copy;
            }
            else if (tool == "copy_slide_to_project")
            {
                int destinationId = CanvasMcpArguments.GetRequiredInt32(args, "targetProjectId");
                if (destinationId == projectId) throw new ArgumentException("同项目复制请使用 duplicate_slide。");
                BeforeEditWrite(destinationId);
                var destination = await LoadProjectAsync(db, destinationId, ct) ?? throw new ArgumentException("目标项目不存在。");
                if (!string.Equals(CanvasMcpArguments.GetRequiredString(args, "targetExpectedStateSha256"), ProjectHash(destination), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("目标项目状态已变化。");
                before = CloneProjectGraph(destination);
                var copy = CloneSlideGraph(page, false); copy.ProjectId = destination.Id;
                if (args.TryGetProperty("title", out _)) copy.Title = Name(args, "title");
                ValidateCopiedSlide(copy);
                destination.Slides.Add(copy); InsertSlide(destination, copy, OptionalInt(args, "insertIndex", destination.Slides.Count - 1));
                savedTarget = destination; page = copy;
            }
            else if (tool == "import_slide_images")
            {
                var paths = RequiredArray(args, "paths", 100).Select(p => p.GetString()).ToArray();
                if (paths.Length == 0 || paths.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("paths 须包含1–100个明确路径。");
                paths = paths.Select(p => Path.IsPathFullyQualified(p) ? Path.GetFullPath(p) : throw new ArgumentException("图片使用绝对路径。")).ToArray();
                if (paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length) throw new ArgumentException("图片路径重复。");
                int index = OptionalInt(args, "insertIndex", target.Slides.Count);
                foreach (var path in paths)
                {
                    if (target.Slides.Any(s => string.Equals(s.BackgroundImagePath, path, StringComparison.OrdinalIgnoreCase)))
                        throw new ArgumentException("项目已包含该图片页。");
                    var slide = new Slide { Title = Path.GetFileNameWithoutExtension(path), ProjectId = target.Id, SplitMode = -1, BackgroundColor = "#FFFFFF" };
                    await SetBackgroundAsync(db, slide, JsonSerializer.SerializeToElement(new { kind = "image", path }), ct);
                    ValidateSlide(slide); target.Slides.Add(slide); InsertSlide(target, slide, index++);
                }
            }
            else if (tool == "apply_slide_project_changes")
            {
                var changes = RequiredArray(args, "changes", 100);
                if (changes.Length == 0) throw new ArgumentException("changes 至少一项。");
                var seen = new HashSet<int>();
                foreach (var change in changes)
                {
                    if (change.TryGetProperty("projectId", out _) && CanvasMcpArguments.GetRequiredInt32(change, "projectId") != projectId)
                        throw new ArgumentException("批量项须属于同一目标项目。");
                    var slide = FindSlide(target, change);
                    if (!seen.Add(slide.Id)) throw new ArgumentException("每页仅一个批量项；在该项内合并操作。");
                    CheckHash(change, SlideHash(target, slide));
                    await ApplyDraftRequestAsync(db, slide, change, ct, false); slide.ModifiedTime = DateTime.Now;
                }
            }
            else if (tool == "undo_slide_edit")
            {
                string id = CanvasMcpArguments.GetRequiredString(args, "editId");
                var entry = _history.SingleOrDefault(e => e.Id == id && e.Owner == EditOwner() && e.Before.Id == projectId)
                    ?? throw new ArgumentException("撤销记录已过期或不属于当前身份与项目。");
                if (entry.AfterHash != ProjectHash(target)) throw new InvalidOperationException("提交后已有其他编辑，保留当前内容。");
                if (!string.IsNullOrEmpty(entry.Before.BackgroundImagePath)) ValidateCopyResource(entry.Before.BackgroundImagePath, false);
                foreach (var restoredSlide in entry.Before.Slides) ValidateCopiedSlide(restoredSlide);
                ValidatePairGraph(entry.Before.Elements);
                foreach (var restoredElement in entry.Before.Elements)
                { ValidateElement(restoredElement); ValidateStyle(restoredElement); foreach (var span in restoredElement.RichTextSpans) ValidateSpanStyle(span); }
                ValidateRestoreIdentities(db, target, entry.Before);
                _beforeSlideRemoval?.Invoke(projectId, target.Slides.Where(s => entry.Before.Slides.All(b => b.Id != s.Id)).Select(s => s.Id).ToArray());
                Confirm(args); RestoreProject(db, target, entry.Before);
                undone = entry;
            }
            else await ApplyPageToolAsync(db, page, tool, args, ct);
            savedTarget.ModifiedTime = DateTime.Now; if (page != null) page.ModifiedTime = DateTime.Now;
            BeforeEditWrite(projectId); BeforeEditWrite(savedTarget.Id); ct.ThrowIfCancellationRequested();
            await db.SaveChangesAsync(ct); await ResolveCopiedPairsAsync(db, savedTarget, ct);
            await db.Entry(savedTarget).ReloadAsync(ct);
            foreach (var slide in savedTarget.Slides) await db.Entry(slide).ReloadAsync(ct);
            BeforeEditWrite(projectId); BeforeEditWrite(savedTarget.Id);
            if (undone != null) _beforeSlideRemoval?.Invoke(projectId, before.Slides.Where(s => undone.Before.Slides.All(b => b.Id != s.Id)).Select(s => s.Id).ToArray());
            await tx.CommitAsync(ct);
            if (undone != null) _history.Remove(undone);
            else if (tool != "duplicate_slide_project") RecordEdit(tool, before, savedTarget);
            return new { saved = true, project = ProjectState(savedTarget), slide = page == null ? null : SlideState(savedTarget, page),
                editId = _history.LastOrDefault(e => e.Before.Id == savedTarget.Id && e.AfterHash == ProjectHash(savedTarget) && e.Owner == EditOwner())?.Id };
        }
        private static void InsertSlide(TextProject target, Slide slide, int index)
        {
            if (target.Slides.Count > 5000) throw new ArgumentException("每项目最多5000页。");
            var ordered = Ordered(target).Where(s => !ReferenceEquals(s, slide)).ToList();
            if (index < 0 || index > ordered.Count) throw new ArgumentException("insertIndex 为0到插入前页面数。");
            ordered.Insert(index, slide); for (int i = 0; i < ordered.Count; i++) ordered[i].SortOrder = i + 1;
        }
        private async Task ResolveCopiedPairsAsync(CanvasDbContext db, TextProject target, CancellationToken ct)
        {
            foreach (var pair in _copiedPairs)
            {
                if (pair.Key.Id <= 0 || pair.Value.Id <= 0) throw new InvalidOperationException("配对元素身份尚未保存。");
                pair.Key.SymmetricPairId = pair.Value.Id;
            }
            if (_copiedPairs.Count > 0) await db.SaveChangesAsync(ct);
        }
        private async Task ApplyPageRequestAsync(CanvasDbContext db, Slide slide, JsonElement args, CancellationToken ct)
        {
            bool any = false;
            if (args.TryGetProperty("slideProperties", out var properties))
            {
                await ApplyPageToolAsync(db, slide, "update_slide", JsonSerializer.SerializeToElement(new { properties }), ct); any = true;
            }
            if (args.TryGetProperty("background", out var background))
            {
                ValidateFields(background, new[] { "kind", "path", "mediaId", "videoLoopEnabled", "videoVolume" });
                await SetBackgroundAsync(db, slide, background, ct); any = true;
            }
            if (args.TryGetProperty("operations", out _)) { ValidateOrdinaryOperations(slide, args); ApplyElements(db, slide, args); any = true; }
            if (args.TryGetProperty("outputMode", out _)) { await ApplyPageToolAsync(db, slide, "set_slide_output_mode", args, ct); any = true; }
            if (!any) throw new ArgumentException("请提供operations/slideProperties/background/outputMode。");
        }
        private async Task ApplyPageToolAsync(CanvasDbContext db, Slide slide, string tool, JsonElement args, CancellationToken ct)
        {
            switch (tool)
            {
                case "update_slide":
                    var properties = RequiredObject(args, "properties"); Patch(slide, properties, YongMuSlideTools.SlideProperties.Keys);
                    bool solid = properties.TryGetProperty("backgroundColor", out _);
                    bool gradient = properties.TryGetProperty("backgroundGradientEnabled", out var enabled);
                    if (solid || gradient && enabled.GetBoolean()) { slide.BackgroundImagePath = null; slide.VideoBackgroundEnabled = false; }
                    if (solid && !gradient) slide.BackgroundGradientEnabled = false; ValidateSlide(slide); break;
                case "apply_slide_elements": ValidateOrdinaryOperations(slide, args); ApplyElements(db, slide, args); break;
                case "set_slide_background": await SetBackgroundAsync(db, slide, args, ct); break;
                case "set_slide_output_mode":
                    slide.OutputMode = CanvasMcpArguments.GetRequiredString(args, "outputMode") switch
                    { "normal" => SlideOutputMode.Normal, "transparent" => SlideOutputMode.Transparent, _ => throw new ArgumentException("outputMode 为normal/transparent。") }; break;
                case "duplicate_slide_elements": DuplicateElements(slide, args); break;
                case "set_slide_text_range": SetTextRange(db, slide, args); break;
                case "set_slide_symmetry": SetSymmetry(slide, args); break;
                default: throw new ArgumentException("未知页面编辑操作。");
            }
        }
        private static void ValidateOrdinaryOperations(Slide slide, JsonElement args)
        {
            foreach (var operation in RequiredArray(args, "operations", 100))
            {
                string action = CanvasMcpArguments.GetRequiredString(operation, "action");
                if (action is not ("update" or "delete")) continue;
                int id = CanvasMcpArguments.GetRequiredInt32(operation, "id");
                if (slide.Elements.Any(e => e.SymmetricPairId == id))
                    throw new ArgumentException("对称组原始元素使用对应编辑入口，解除配对前保留两元素。");
            }
        }
        private void DuplicateElements(Slide slide, JsonElement args)
        {
            ValidatePairGraph(slide.Elements);
            var ids = RequiredArray(args, "elementIds", 100).Select(e => e.GetInt32()).ToArray();
            if (ids.Length == 0 || ids.Any(id => id <= 0) || ids.Distinct().Count() != ids.Length || ids.Any(id => slide.Elements.All(e => e.Id != id)))
                throw new ArgumentException("elementIds须为页面内不重复的真实元素。");
            if (slide.Elements.Count + ids.Length > 500) throw new ArgumentException("每页最多500元素。");
            double dx = args.TryGetProperty("offsetX", out var x) ? x.GetDouble() : 0, dy = args.TryGetProperty("offsetY", out var y) ? y.GetDouble() : 0;
            var source = slide.Elements.Where(e => ids.Contains(e.Id)).ToArray();
            if (source.Any(e => !string.IsNullOrEmpty(e.ComponentType))) throw new ArgumentException("组件有独立身份与配置，请使用对应入口。");
            // 配对组须整体选择，避免复制后引用源组。
            if (slide.Elements.Any(e => e.SymmetricPairId.HasValue && (ids.Contains(e.Id) != ids.Contains(e.SymmetricPairId.Value))))
                throw new ArgumentException("请完整选择对称配对组。");
            var map = source.ToDictionary(e => e.Id, e => CloneElementGraph(e, false));
            foreach (var copy in map.Values) { copy.X += dx; copy.Y += dy; }
            int z = slide.Elements.Max(e => e.ZIndex);
            foreach (var element in source)
            {
                var copy = map[element.Id]; copy.SlideId = slide.Id; copy.ZIndex = ++z;
                if (element.SymmetricPairId.HasValue)
                {
                    var pair = map[element.SymmetricPairId.Value]; copy.SymmetricPairId = null; _copiedPairs[copy] = pair;
                    var size = _canvasSize();
                    if (copy.SymmetricType is not ("Horizontal" or "Vertical")) throw new ArgumentException("源配对方向无效。");
                    copy.X = copy.SymmetricType == "Horizontal" ? size.Width - pair.X - pair.Width : pair.X;
                    copy.Y = copy.SymmetricType == "Vertical" ? size.Height - pair.Y - pair.Height : pair.Y;
                    copy.Width = pair.Width; copy.Height = pair.Height;
                }
                ValidateElement(copy); ValidateStyle(copy);
                if (copy.RichTextSpans.Count > 500 || (copy.Content?.Length ?? 0) > 50000) throw new ArgumentException("文字/富文本超过限制。");
                foreach (var span in copy.RichTextSpans) ValidateSpanStyle(span);
                slide.Elements.Add(copy);
            }
        }
        private void SetSymmetry(Slide slide, JsonElement args)
        {
            int id = CanvasMcpArguments.GetRequiredInt32(args, "elementId");
            if (id <= 0) throw new ArgumentException("elementId为真实正整数身份。");
            var source = slide.Elements.SingleOrDefault(e => e.Id == id) ?? throw new ArgumentException("源元素不属于页面。");
            if (!string.IsNullOrEmpty(source.ComponentType)) throw new ArgumentException("组件不参与对称配对。");
            string action = CanvasMcpArguments.GetRequiredString(args, "action");
            ValidatePairGraph(slide.Elements);
            if (source.SymmetricPairId.HasValue || source.IsSymmetric != 0) throw new ArgumentException("请指定配对组的原始元素。");
            var mirrors = slide.Elements.Where(e => e.SymmetricPairId == id).ToArray();
            if (action == "unlink")
            {
                foreach (var e in mirrors.Append(source)) { e.IsSymmetric = 0; e.SymmetricPairId = null; e.SymmetricType = null; }
                return;
            }
            if (action is not ("create" or "update")) throw new ArgumentException("action为create/update/unlink。");
            string type = CanvasMcpArguments.GetRequiredString(args, "symmetryType");
            if (type is not ("Horizontal" or "Vertical")) throw new ArgumentException("symmetryType为Horizontal/Vertical。");
            if (mirrors.Length > 1) throw new ArgumentException("多镜像组请在原编辑器整理为单一配对。");
            TextElement mirror;
            if (action == "create")
            {
                if (mirrors.Length != 0) throw new ArgumentException("已存在配对，请使用update。");
                if (slide.Elements.Count >= 500) throw new ArgumentException("每页最多500元素。");
                mirror = CloneElementGraph(source, false); mirror.SlideId = slide.Id; mirror.ZIndex = slide.Elements.Max(e => e.ZIndex) + 1; slide.Elements.Add(mirror);
            }
            else mirror = mirrors.SingleOrDefault() ?? throw new ArgumentException("该源元素没有配对。");
            mirror.IsSymmetric = 1; mirror.SymmetricPairId = source.Id; mirror.SymmetricType = type;
            mirror.Width = source.Width; mirror.Height = source.Height;
            var size = _canvasSize(); mirror.X = type == "Horizontal" ? size.Width - source.X - source.Width : source.X;
            mirror.Y = type == "Vertical" ? size.Height - source.Y - source.Height : source.Y;
            ValidateElement(mirror); ValidateStyle(mirror);
        }
        private static void RestoreProject(CanvasDbContext db, TextProject target, TextProject before)
        {
            CopyScalarValues(before, target);
            foreach (var element in target.Elements.Where(e => before.Elements.All(b => b.Id != e.Id)).ToArray())
            { db.TextElements.Remove(element); target.Elements.Remove(element); }
            foreach (var element in before.Elements) RestoreElement(db, target.Elements, element);
            foreach (var slide in target.Slides.Where(s => before.Slides.All(b => b.Id != s.Id)).ToArray())
            { db.Slides.Remove(slide); target.Slides.Remove(slide); }
            foreach (var saved in before.Slides)
            {
                var slide = target.Slides.SingleOrDefault(s => s.Id == saved.Id);
                if (slide == null) { slide = CloneScalars(saved); target.Slides.Add(slide); db.Slides.Add(slide); }
                else CopyScalarValues(saved, slide);
                foreach (var element in slide.Elements.Where(e => saved.Elements.All(b => b.Id != e.Id)).ToArray())
                { db.TextElements.Remove(element); slide.Elements.Remove(element); }
                foreach (var element in saved.Elements) RestoreElement(db, slide.Elements, element);
            }
        }
        private static void RestoreElement(CanvasDbContext db, ICollection<TextElement> elements, TextElement saved)
        {
            var element = elements.SingleOrDefault(e => e.Id == saved.Id);
            if (element == null) { element = CloneScalars(saved); elements.Add(element); db.TextElements.Add(element); }
            else CopyScalarValues(saved, element);
            foreach (var span in element.RichTextSpans.Where(s => saved.RichTextSpans.All(b => b.Id != s.Id)).ToArray())
            { db.RichTextSpans.Remove(span); element.RichTextSpans.Remove(span); }
            foreach (var savedSpan in saved.RichTextSpans)
            {
                var span = element.RichTextSpans.SingleOrDefault(s => s.Id == savedSpan.Id);
                if (span == null) { span = CloneScalars(savedSpan); element.RichTextSpans.Add(span); db.RichTextSpans.Add(span); }
                else CopyScalarValues(savedSpan, span);
            }
        }
        private void ValidateCopiedSlide(Slide slide)
        {
            // 尚未落库的复制对象使用临时空身份，引用已由_copiedPairs保管。
            if (slide.Elements.All(e => e.Id > 0)) ValidatePairGraph(slide.Elements);
            ValidateSlide(slide);
            if (slide.Elements.Count > 500) throw new ArgumentException("每页最多500元素。");
            if (!Enum.IsDefined(slide.OutputMode)) throw new ArgumentException("页面输出模式无效。");
            if (slide.SplitMode is < -1 or > 3) throw new ArgumentException("页面分割模式无效。");
            if (!string.IsNullOrEmpty(slide.BackgroundImagePath)) ValidateCopyResource(slide.BackgroundImagePath, slide.VideoBackgroundEnabled);
            if (!string.IsNullOrEmpty(slide.SplitRegionsData))
            {
                var regions = JsonSerializer.Deserialize<List<SplitRegionData>>(slide.SplitRegionsData, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? throw new ArgumentException("分割区域数据无效。");
                if (regions.Count > 4 || regions.Any(r => r == null || r.RegionIndex < 0 || r.RegionIndex > 3) || regions.Select(r => r.RegionIndex).Distinct().Count() != regions.Count)
                    throw new ArgumentException("分割区域最多4个且索引唯一。");
                foreach (var region in regions.Where(r => !string.IsNullOrEmpty(r.ImagePath))) ValidateCopyResource(region.ImagePath, false);
            }
            foreach (var element in slide.Elements)
            {
                ValidateElement(element); ValidateStyle(element);
                if (element.RichTextSpans.Count > 500 || (element.Content?.Length ?? 0) > 50000) throw new ArgumentException("文字/富文本超过限制。");
                foreach (var span in element.RichTextSpans) ValidateSpanStyle(span);
            }
        }
        private static void ValidateCopyResource(string path, bool video)
        {
            if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) throw new ArgumentException("复制页引用的资源文件须存在且为绝对路径。");
            var extension = Path.GetExtension(path);
            if (video ? !ImportManager.VideoExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase) : !ImageFileSupport.IsImageExtension(extension))
                throw new ArgumentException("复制页引用的资源格式无效。");
            if (!video && SkiaWpfHelper.LoadBitmapSource(path) == null) throw new ArgumentException("复制页引用的图片读取失败。");
        }
        private static void ValidateRestoreIdentities(CanvasDbContext db, TextProject target, TextProject saved)
        {
            var slideIds = saved.Slides.Select(s => s.Id).ToArray();
            var currentSlideIds = target.Slides.Select(s => s.Id).ToArray();
            var elementIds = saved.Elements.Concat(saved.Slides.SelectMany(s => s.Elements)).Select(e => e.Id).ToArray();
            var spanIds = saved.Elements.Concat(saved.Slides.SelectMany(s => s.Elements)).SelectMany(e => e.RichTextSpans).Select(s => s.Id).ToArray();
            if (db.Slides.Any(s => slideIds.Contains(s.Id) && s.ProjectId != target.Id) ||
                db.TextElements.Any(e => elementIds.Contains(e.Id) && (e.SlideId.HasValue ? !currentSlideIds.Contains(e.SlideId.Value) : e.ProjectId != target.Id)) ||
                db.RichTextSpans.Any(s => spanIds.Contains(s.Id) && !elementIds.Contains(s.TextElementId)))
                throw new InvalidOperationException("历史实体身份已被其他目标使用，保留当前数据。");
        }
        private static void ValidateFields(JsonElement args, IEnumerable<string> allowed)
        {
            if (args.ValueKind != JsonValueKind.Object) throw new ArgumentException("参数为JSON对象。");
            var names = allowed.ToHashSet(StringComparer.Ordinal); var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in args.EnumerateObject())
                if (!names.Contains(field.Name) || !seen.Add(field.Name)) throw new ArgumentException($"字段{field.Name}未接入或重复。");
        }
        private static void ValidateExtendedFields(string tool, JsonElement args)
        {
            string extra = tool switch
            {
                "get_slide_library_state" => "",
                "get_slide_edit_history" => "projectId",
                "reorder_slide_projects" => "projectIds expectedStateSha256 requestId",
                "duplicate_slide_project" => "projectId expectedStateSha256 requestId name",
                "copy_slide_to_project" => "projectId slideId expectedStateSha256 requestId targetProjectId targetExpectedStateSha256 insertIndex title",
                "duplicate_slide_elements" => "projectId slideId expectedStateSha256 requestId elementIds offsetX offsetY",
                "set_slide_text_range" => "projectId slideId expectedStateSha256 requestId elementId start length style",
                "set_slide_symmetry" => "projectId slideId expectedStateSha256 requestId elementId action symmetryType",
                "import_slide_images" => "projectId expectedStateSha256 requestId paths insertIndex",
                "set_slide_output_mode" => "projectId slideId expectedStateSha256 requestId outputMode",
                "apply_slide_project_changes" => "projectId expectedStateSha256 requestId changes",
                "undo_slide_edit" => "projectId expectedStateSha256 requestId editId confirm",
                "commit_slide_edit" => "draftId expectedStateSha256 requestId projectId slideId",
                _ => throw new ArgumentException("未知后台编辑工具。")
            };
            ValidateFields(args, extra.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
