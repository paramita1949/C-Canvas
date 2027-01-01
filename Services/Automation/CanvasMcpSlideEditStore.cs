using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using ImageColorChanger.Database.Models;

namespace ImageColorChanger.Services.Automation
{
    public sealed partial class CanvasMcpSlideService
    {
        private readonly SemaphoreSlim _editGate = new(1, 1);
        private readonly Func<string> _editIdentity;
        private readonly string _localEditIdentity = Guid.NewGuid().ToString("N");
        private readonly Dictionary<string, DraftEntry> _drafts = new(StringComparer.Ordinal);
        private readonly List<EditEntry> _history = new();
        private readonly Dictionary<string, ReplayEntry> _replays = new(StringComparer.Ordinal);
        private const long DraftBudget = 32 * 1024 * 1024, HistoryBudget = 64 * 1024 * 1024;
        private sealed record DraftEntry(CanvasMcpSlideEditDraft Draft, JsonElement Request, string Owner, DateTime Expires, long Bytes);
        private sealed record EditEntry(string Id, string Tool, TextProject Before, string AfterHash, string Owner, DateTime Created, long Bytes);
        private sealed record ReplayEntry(string RequestHash, object Result, string Owner, DateTime Expires, long Bytes);
        private readonly Dictionary<TextElement, TextElement> _copiedPairs = new();
        private string _activeEditOwner;
        private void BeforeEditWrite(int projectId)
        {
            if (_activeEditOwner != null && EditOwner() != _activeEditOwner) throw new InvalidOperationException("编辑身份已变化。");
            _beforeWrite(projectId);
            if (_activeEditOwner != null && EditOwner() != _activeEditOwner) throw new InvalidOperationException("编辑身份已变化。");
        }
        private string EditOwner()
        {
            var owner = _editIdentity();
            if (string.IsNullOrWhiteSpace(owner)) throw new InvalidOperationException("当前编辑身份已失效。");
            return owner;
        }
        private void PruneEdits()
        {
            var now = DateTime.UtcNow;
            foreach (var key in _drafts.Where(p => p.Value.Expires <= now).Select(p => p.Key).ToArray()) _drafts.Remove(key);
            _history.RemoveAll(e => e.Created.AddMinutes(30) <= now);
            foreach (var key in _replays.Where(p => p.Value.Expires <= now).Select(p => p.Key).ToArray()) _replays.Remove(key);
        }
        private void RecordEdit(string tool, TextProject before, TextProject after)
        {
            PruneEdits();
            long bytes = 4 * JsonSerializer.SerializeToUtf8Bytes(ProjectPayload(before), CanvasMcpJsonRpcRouter.JsonOptions).LongLength
                + 512L * (before.Slides.Count + before.Elements.Count + before.Slides.Sum(s => s.Elements.Count + s.Elements.Sum(e => e.RichTextSpans.Count)));
            if (bytes > HistoryBudget) return; // 单份超过预算的事务不保留撤销快照。
            while (_history.Count >= 32 || _history.Sum(e => e.Bytes) + bytes > HistoryBudget) _history.RemoveAt(0);
            _history.Add(new EditEntry(Guid.NewGuid().ToString("N"), tool, before, ProjectHash(after), _activeEditOwner ?? EditOwner(), DateTime.UtcNow, bytes));
        }
        private static TextElement CloneElementGraph(TextElement source, bool identities)
        {
            var copy = identities ? CloneScalars(source) : CloneScalars(source, "Id", "ProjectId", "SlideId");
            foreach (var span in source.RichTextSpans.OrderBy(s => s.SpanOrder).ThenBy(s => s.Id))
                copy.RichTextSpans.Add(identities ? CloneScalars(span) : CloneScalars(span, "Id", "TextElementId"));
            return copy;
        }
        private Slide CloneSlideGraph(Slide source, bool identities)
        {
            if (!identities) ValidatePairGraph(source.Elements);
            var copy = identities ? CloneScalars(source) : CloneScalars(source, "Id", "ProjectId", "CreatedTime", "ModifiedTime");
            var map = source.Elements.ToDictionary(e => e.Id, e => CloneElementGraph(e, identities));
            foreach (var element in source.Elements)
            {
                var cloned = map[element.Id];
                if (!identities && element.SymmetricPairId.HasValue)
                {
                    if (!map.TryGetValue(element.SymmetricPairId.Value, out var pair)) throw new ArgumentException("对称配对引用不属于源页面。");
                    cloned.SymmetricPairId = null; _copiedPairs[cloned] = pair;
                }
                copy.Elements.Add(cloned);
            }
            return copy;
        }
        private TextProject CloneProjectGraph(TextProject source)
        {
            var copy = CloneScalars(source);
            foreach (var element in source.Elements) copy.Elements.Add(CloneElementGraph(element, true));
            foreach (var slide in source.Slides) copy.Slides.Add(CloneSlideGraph(slide, true));
            return copy;
        }
        private static void CopyScalarValues(object source, object target)
        {
            foreach (var p in ScalarProperties(source.GetType())) p.SetValue(target, p.GetValue(source));
        }
        private static void ValidatePairGraph(IEnumerable<TextElement> elements)
        {
            var map = elements.ToDictionary(e => e.Id);
            foreach (var element in map.Values)
            {
                if (!element.SymmetricPairId.HasValue)
                {
                    if (element.IsSymmetric != 0) throw new ArgumentException("镜像元素缺少原始元素引用。");
                    continue;
                }
                if (element.IsSymmetric != 1 || element.SymmetricType is not ("Horizontal" or "Vertical") ||
                    !map.TryGetValue(element.SymmetricPairId.Value, out var source) || ReferenceEquals(element, source) ||
                    source.IsSymmetric != 0 || source.SymmetricPairId.HasValue ||
                    !string.IsNullOrEmpty(element.ComponentType) || !string.IsNullOrEmpty(source.ComponentType))
                    throw new ArgumentException("对称配对须引用同页普通原始元素，方向和镜像身份须有效。");
            }
        }
    }
}
