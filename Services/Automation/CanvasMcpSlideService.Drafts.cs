using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Database;
using ImageColorChanger.Database.Models;
using ImageColorChanger.Services.TextEditor;
using Microsoft.EntityFrameworkCore;

namespace ImageColorChanger.Services.Automation
{
    public sealed partial class CanvasMcpSlideService
    {
        public async Task<CanvasMcpSlideEditDraft> CreateSlideEditDraftAsync(JsonElement args, CancellationToken ct)
        {
            var previousSize = _operationCanvasSize.Value;
            var size = _canvasSize();
            _operationCanvasSize.Value = size;
            bool entered = false;
            try
            {
                await _editGate.WaitAsync(ct); entered = true;
                PruneEdits(); string owner = EditOwner();
                if (args.ValueKind != JsonValueKind.Object || System.Text.Encoding.UTF8.GetByteCount(args.GetRawText()) > 1024 * 1024) throw new ArgumentException("草稿请求为最多1MiB的JSON对象。");
                if (args.TryGetProperty("timeSeconds", out var time)) Range(time.GetDouble(), 0, 86400, "timeSeconds");
                if (args.TryGetProperty("draftId", out _) && CanvasMcpArguments.GetOptionalString(args, "draftId").Length > 0)
                    throw new ArgumentException("已有草稿请使用ReadSlideEditDraftAsync读取。");
                string requestHash = Hash(args);
                var duplicate = _drafts.Values.FirstOrDefault(e => e.Owner == owner && e.Draft.Width == size.Width && e.Draft.Height == size.Height && Hash(e.Request) == requestHash);
                if (duplicate != null) return CloneDraft(duplicate.Draft);
                if (_drafts.Count >= 4) throw new InvalidOperationException("最多保留4份草稿，请提交或等待30分钟到期。");
                int projectId = CanvasMcpArguments.GetRequiredInt32(args, "projectId"), slideId = CanvasMcpArguments.GetRequiredInt32(args, "slideId");
                var original = await ReadSlideAsync(projectId, slideId, ct);
                string sourceHash = SlideHash(original.Project, original.Slide, size); CheckHash(args, sourceHash);
                var project = CloneScalars(original.Project); var slide = CloneSlideGraph(original.Slide, true); project.Slides.Add(slide);
                using var db = _createContext(); // 克隆对象只供验证，不执行SaveChanges。
                await ApplyDraftRequestAsync(db, slide, args, ct);
                if (EditOwner() != owner) throw new InvalidOperationException("编辑身份已变化，请重新创建草稿。");
                string id = Guid.NewGuid().ToString("N");
                var draft = new CanvasMcpSlideEditDraft(id, project, slide, sourceHash, size.Width, size.Height);
                long bytes = 4 * (JsonSerializer.SerializeToUtf8Bytes(SlidePayload(project, slide, size), CanvasMcpJsonRpcRouter.JsonOptions).LongLength
                    + System.Text.Encoding.UTF8.GetByteCount(args.GetRawText())) + 512L * (slide.Elements.Count + slide.Elements.Sum(e => e.RichTextSpans.Count));
                if (_drafts.Values.Sum(e => e.Bytes) + bytes > DraftBudget) throw new InvalidOperationException("草稿总内存预算32MiB已满。");
                ct.ThrowIfCancellationRequested();
                _drafts.Add(id, new DraftEntry(draft, args.Clone(), owner, DateTime.UtcNow.AddMinutes(30), bytes));
                return CloneDraft(draft);
            }
            finally
            {
                _operationCanvasSize.Value = previousSize;
                if (entered) { _copiedPairs.Clear(); _editGate.Release(); }
            }
        }
        public async Task<CanvasMcpSlideEditDraft> ReadSlideEditDraftAsync(string draftId, CancellationToken ct)
        {
            await _editGate.WaitAsync(ct);
            try { PruneEdits(); return CloneDraft(FindDraft(draftId).Draft); }
            finally { _editGate.Release(); }
        }
        private DraftEntry FindDraft(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || !_drafts.TryGetValue(id, out var entry) || entry.Owner != EditOwner())
                throw new ArgumentException("草稿已失效或不属于当前编辑身份。");
            return entry;
        }
        private CanvasMcpSlideEditDraft CloneDraft(CanvasMcpSlideEditDraft source)
        {
            var project = CloneScalars(source.Project); var slide = CloneSlideGraph(source.Slide, true); project.Slides.Add(slide);
            return new CanvasMcpSlideEditDraft(source.DraftId, project, slide, source.SourceStateSha256, source.Width, source.Height);
        }
        private async Task ApplyDraftRequestAsync(CanvasDbContext db, Slide slide, JsonElement args, CancellationToken ct, bool preview = true)
        {
            ValidateFields(args, new[] { "projectId", "slideId", "expectedStateSha256", "requestId", "operations", "slideProperties", "background", "outputMode", "confirm",
                "editTool", "elementId", "elementIds", "offsetX", "offsetY", "start", "length", "style", "action", "symmetryType", "timeSeconds", "draftId" });
            // 原operations、slideProperties、background完整保存在Request中；预览/提交共享修改入口。
            bool common = args.TryGetProperty("operations", out _) || args.TryGetProperty("slideProperties", out _) || args.TryGetProperty("background", out _) || args.TryGetProperty("outputMode", out _);
            if (common) await ApplyPageRequestAsync(db, slide, args, ct);
            if (args.TryGetProperty("editTool", out var editTool))
            {
                string tool = editTool.GetString();
                if (tool is not ("set_slide_text_range" or "set_slide_symmetry" or "set_slide_output_mode" or "duplicate_slide_elements"))
                    throw new ArgumentException("editTool为文字范围、对称、输出模式或元素复制操作。");
                await ApplyPageToolAsync(db, slide, tool, args, ct);
            }
            else if (!common) throw new ArgumentException("草稿至少提供一项真实页面变化。");
            if (preview)
            {
                int nextId = -1;
                foreach (var element in slide.Elements.Where(e => e.Id == 0)) element.Id = nextId--;
                foreach (var pair in _copiedPairs) pair.Key.SymmetricPairId = pair.Value.Id;
            }
        }
        private async Task<object> CommitDraftAsync(JsonElement args, CancellationToken ct)
        {
            var entry = FindDraft(CanvasMcpArguments.GetRequiredString(args, "draftId"));
            var size = _canvasSize();
            if (size.Width != entry.Draft.Width || size.Height != entry.Draft.Height)
                throw new InvalidOperationException("画布尺寸已变化，请按当前尺寸重新预览。");
            CheckHash(args, entry.Draft.SourceStateSha256);
            int projectId = entry.Draft.Project.Id, slideId = entry.Draft.Slide.Id;
            if (args.TryGetProperty("projectId", out _) && CanvasMcpArguments.GetRequiredInt32(args, "projectId") != projectId ||
                args.TryGetProperty("slideId", out _) && CanvasMcpArguments.GetRequiredInt32(args, "slideId") != slideId)
                throw new ArgumentException("提交目标须与草稿一致。");
            BeforeEditWrite(projectId);
            using var db = _createContext(); using var tx = await db.Database.BeginTransactionAsync(ct);
            var project = await LoadProjectAsync(db, projectId, ct) ?? throw new ArgumentException("项目不存在。");
            var slide = project.Slides.SingleOrDefault(s => s.Id == slideId) ?? throw new ArgumentException("源页面已删除。");
            CheckHash(args, SlideHash(project, slide, (entry.Draft.Width, entry.Draft.Height))); var before = CloneProjectGraph(project);
            await ApplyDraftRequestAsync(db, slide, entry.Request, ct, false);
            project.ModifiedTime = DateTime.Now; slide.ModifiedTime = DateTime.Now;
            if (entry.Owner != EditOwner()) throw new InvalidOperationException("编辑身份已变化。");
            BeforeEditWrite(projectId); ct.ThrowIfCancellationRequested();
            await db.SaveChangesAsync(ct); await ResolveCopiedPairsAsync(db, project, ct);
            await db.Entry(project).ReloadAsync(ct); foreach (var page in project.Slides) await db.Entry(page).ReloadAsync(ct);
            BeforeEditWrite(projectId); await tx.CommitAsync(ct);
            RecordEdit("commit_slide_edit", before, project); _drafts.Remove(entry.Draft.DraftId);
            return new { saved = true, draftId = entry.Draft.DraftId, project = ProjectState(project), slide = SlideState(project, slide),
                editId = _history.LastOrDefault(e => e.Before.Id == projectId && e.AfterHash == ProjectHash(project) && e.Owner == EditOwner())?.Id };
        }
        private void SetTextRange(CanvasDbContext db, Slide slide, JsonElement args)
        {
            int id = CanvasMcpArguments.GetRequiredInt32(args, "elementId");
            if (id <= 0) throw new ArgumentException("elementId为真实正整数身份。");
            var element = slide.Elements.SingleOrDefault(e => e.Id == id) ?? throw new ArgumentException("文字元素不属于页面。");
            if (!string.IsNullOrEmpty(element.ComponentType) || element.IsSymmetric != 0 || element.SymmetricPairId.HasValue || slide.Elements.Any(e => e.SymmetricPairId == id))
                throw new ArgumentException("组件或镜像文字使用对应编辑入口。");
            string content = element.Content ?? "";
            int start = CanvasMcpArguments.GetRequiredInt32(args, "start"), length = CanvasMcpArguments.GetRequiredInt32(args, "length");
            if (start < 0 || length < 1 || start > content.Length || length > content.Length - start) throw new ArgumentException("start/length为有效UTF16范围，length至少1。");
            int end = start + length;
            bool SplitSurrogate(int pos) => pos > 0 && pos < content.Length && char.IsHighSurrogate(content[pos - 1]) && char.IsLowSurrogate(content[pos]);
            bool SplitCrLf(int pos) => pos > 0 && pos < content.Length && content[pos - 1] == '\r' && content[pos] == '\n';
            if (SplitSurrogate(start) || SplitSurrogate(end) || SplitCrLf(start) || SplitCrLf(end)) throw new ArgumentException("范围边界须保留代理对和CRLF完整性。");
            var style = RequiredObject(args, "style");
            var allowed = YongMuSlideTools.SpanProperties.Keys.Except(new[] { "text", "paragraphIndex", "runIndex", "formatVersion" }).ToArray();
            if (!style.EnumerateObject().Any()) throw new ArgumentException("style至少一个字段。");
            var probe = new RichTextSpan(); Patch(probe, style, allowed); ValidateSpanStyle(probe);
            var serializer = new RichTextSerializer();
            var old = element.RichTextSpans.OrderBy(s => s.SpanOrder).ThenBy(s => s.Id).ToArray();
            var v2 = serializer.UpgradeToV2(content, old, element.Id).ToList();
            if (v2.Count == 0)
            {
                string[] lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                for (int i = 0; i < lines.Length; i++) v2.Add(new RichTextSpan { Text = lines[i], ParagraphIndex = i, RunIndex = 0, SpanOrder = i, FormatVersion = "v2",
                    IsBold = element.IsBold, IsItalic = element.IsItalic, IsUnderline = element.IsUnderline });
            }
            string normalized = content.Replace("\r\n", "\n").Replace('\r', '\n');
            var emptyProperties = JsonSerializer.SerializeToElement(new { });
            if (ComposeSpanContent(v2, emptyProperties, content) != normalized) throw new ArgumentException("现有富文本与正文不一致，请先整理片段。");
            var result = new List<RichTextSpan>(); int position = 0;
            bool changedRange = false;
            foreach (var paragraph in v2.GroupBy(s => s.ParagraphIndex.Value).OrderBy(g => g.Key))
            {
                int runIndex = 0;
                foreach (var span in paragraph.OrderBy(s => s.RunIndex))
                {
                    int spanStart = position, spanEnd = position + span.Text.Length;
                    var cuts = new[] { spanStart, Math.Clamp(start, spanStart, spanEnd), Math.Clamp(end, spanStart, spanEnd), spanEnd }.Distinct().OrderBy(n => n).ToArray();
                    if (cuts.Length == 1)
                    {
                        var empty = CloneScalars(span, "Id"); empty.SpanOrder = result.Count; empty.RunIndex = runIndex++; result.Add(empty);
                    }
                    for (int i = 0; i + 1 < cuts.Length; i++)
                    {
                        var fragment = CloneScalars(span, "Id"); fragment.Text = span.Text.Substring(cuts[i] - spanStart, cuts[i + 1] - cuts[i]);
                        if (cuts[i] < end && cuts[i + 1] > start) { Patch(fragment, style, allowed); changedRange = true; }
                        fragment.SpanOrder = result.Count; fragment.RunIndex = runIndex++; ValidateSpanStyle(fragment); result.Add(fragment);
                    }
                    position = spanEnd;
                }
                if (position < content.Length && content[position] == '\r') { position++; if (position < content.Length && content[position] == '\n') position++; }
                else if (position < content.Length && content[position] == '\n') position++;
            }
            if (result.Count > 500) throw new ArgumentException("范围切分后片段超过500段。");
            if (!changedRange) throw new ArgumentException("范围须包含至少一个非段落分隔字符。");
            db.RichTextSpans.RemoveRange(element.RichTextSpans); element.RichTextSpans.Clear();
            foreach (var span in result) element.RichTextSpans.Add(span);
            // 保留原正文（包括CRLF），仅更新v2样式片段。
        }
        private static void ValidateSpanStyle(RichTextSpan span)
        {
            ValidateStyle(span);
            if (span.FontSize.HasValue) Range(span.FontSize.Value, 1, 1000, "fontSize");
            if (span.FontColor != null) ValidatePaint(span.FontColor);
            if (span.FontFamily != null && (string.IsNullOrWhiteSpace(span.FontFamily) || span.FontFamily.Length > 200)) throw new ArgumentException("字体名称为1–200字。");
            Range(span.IsBold, 0, 1, "isBold"); Range(span.IsItalic, 0, 1, "isItalic"); Range(span.IsUnderline, 0, 1, "isUnderline");
        }
    }
}
