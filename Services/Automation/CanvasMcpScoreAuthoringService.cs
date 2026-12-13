using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.OnlineScores;
using SkiaSharp;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>AI 新谱：先用正式引擎预览，凭同一草稿新建；不覆盖旧谱，不接受任意文件写入。</summary>
    public sealed class CanvasMcpScoreAuthoringService
    {
        private readonly Dictionary<string, CanvasMcpScoreDraft> _drafts = new(StringComparer.Ordinal);

        public async Task<CanvasMcpPreviewImage> PreviewAsync(int folderId, string folder, string title,
            string notation, string layout, CancellationToken cancellationToken)
        {
            Prune(true);
            if (folderId <= 0 || !Directory.Exists(folder)) throw new ArgumentException("请选择已导入的本地文件夹。");
            if (!Enum.TryParse<StructuredScoreLayout>(layout, false, out var mode) || !Enum.IsDefined(mode))
                throw new ArgumentException("版式必须为 Paginated、Combined 或 LongPage。");
            if (title != title?.Trim()) throw new ArgumentException("标题前后不能包含空格。");
            var document = new StructuredScoreDocument { Title = title, Notation = notation,
                Layout = mode, OriginPath = Path.GetFullPath(folder) };
            document.Validate();
            var snapshot = document.RenderSnapshot();
            var paths = await Task.Run(() => snapshot.Render(cancellationToken), cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (paths.Count == 0) throw new InvalidOperationException("未生成可用预览，未创建歌谱。");
            var draft = new CanvasMcpScoreDraft { Id = Guid.NewGuid().ToString("N"), FolderId = folderId,
                Folder = Path.GetFullPath(folder), Document = snapshot, Pages = paths.ToArray(), Created = DateTime.UtcNow };
            _drafts.Add(draft.Id, draft);
            return PreviewPage(draft, 1);
        }

        public CanvasMcpScoreDraft GetDraft(string id, int folderId, string folder)
        {
            Prune();
            if (!_drafts.TryGetValue(id, out var draft)) throw new InvalidOperationException("草稿不存在或已过期，请重新预览。");
            if (draft.FolderId != folderId || !string.Equals(draft.Folder, Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("目标文件夹已变化，请重新预览。");
            return draft;
        }

        public CanvasMcpPreviewImage PreviewPage(CanvasMcpScoreDraft draft, int page)
        {
            if (page < 1 || page > draft.Pages.Length) throw new ArgumentException("草稿页码越界（从 1 开始）。");
            using var bitmap = SKBitmap.Decode(draft.Pages[page - 1]) ?? throw new IOException("草稿图片无法读取。");
            double scale = Math.Min(1, 1600.0 / Math.Max(bitmap.Width, bitmap.Height));
            using var image = new SKBitmap(Math.Max(1, (int)(bitmap.Width * scale)), Math.Max(1, (int)(bitmap.Height * scale)));
            using (var canvas = new SKCanvas(image)) canvas.DrawBitmap(bitmap, new SKRect(0, 0, image.Width, image.Height));
            using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
            return new CanvasMcpPreviewImage { Width = image.Width, Height = image.Height, Base64Png = Convert.ToBase64String(encoded.ToArray()),
                DraftId = draft.Id, Title = draft.Document.Title, Page = page, PageCount = draft.Pages.Length, FolderId = draft.FolderId };
        }

        public string Commit(CanvasMcpScoreDraft draft, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (draft.SavedPath != null)
            {
                if (!File.Exists(draft.SavedPath)) throw new IOException("已创建的歌谱已被移走，请重新预览，不自动重复创建。");
                var stored = StructuredScoreDocument.Read(draft.SavedPath);
                if (stored.Id != draft.Document.Id || stored.Notation != draft.Document.Notation)
                    throw new InvalidOperationException("已创建歌谱有新的编辑，请读取最新状态，不重复覆盖。");
                return draft.SavedPath;
            }
            if (!Directory.Exists(draft.Folder)) throw new IOException("目标文件夹不存在，未新建歌谱。");
            // CreateInFolder 的原子不覆盖语义与手动新建共用，同名自动编号。
            draft.SavedPath = draft.Document.CreateInFolder(draft.Folder);
            return draft.SavedPath;
        }

        private void Prune(bool reserve = false)
        {
            foreach (var key in _drafts.Where(item => DateTime.UtcNow - item.Value.Created > TimeSpan.FromMinutes(30)).Select(item => item.Key).ToArray())
                _drafts.Remove(key);
            while (reserve && _drafts.Count >= 4) _drafts.Remove(_drafts.OrderBy(item => item.Value.Created).First().Key);
        }
    }

    public sealed class CanvasMcpScoreDraft
    {
        public string Id { get; init; }
        public int FolderId { get; init; }
        public string Folder { get; init; }
        public StructuredScoreDocument Document { get; init; }
        public string[] Pages { get; init; }
        public DateTime Created { get; init; }
        public string SavedPath { get; set; }
    }
}
