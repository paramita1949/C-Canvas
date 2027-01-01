using System.Threading;
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using ImageColorChanger.Database;
using System.Threading.Tasks;
using ImageColorChanger.Database.Models;
using ImageColorChanger.Repositories.Interfaces;
using ImageColorChanger.Repositories.TextEditor;

namespace ImageColorChanger.Services.TextEditor.Application
{
    public sealed class TextProjectService : ITextProjectService
    {
        private readonly ITextProjectRepository _textProjectRepository;
        private readonly ISlideRepository _slideRepository;
        private readonly ITextElementRepository _textElementRepository;
        private readonly IRichTextSpanRepository _richTextSpanRepository;
        private readonly IMediaFileRepository _mediaFileRepository;
        private readonly CanvasDbContext _editorDbContext;

        public TextProjectService(
            ITextProjectRepository textProjectRepository,
            ISlideRepository slideRepository,
            ITextElementRepository textElementRepository,
            IRichTextSpanRepository richTextSpanRepository,
            IMediaFileRepository mediaFileRepository,
            CanvasDbContext editorDbContext)
        {
            _textProjectRepository = textProjectRepository ?? throw new ArgumentNullException(nameof(textProjectRepository));
            _slideRepository = slideRepository ?? throw new ArgumentNullException(nameof(slideRepository));
            _textElementRepository = textElementRepository ?? throw new ArgumentNullException(nameof(textElementRepository));
            _richTextSpanRepository = richTextSpanRepository ?? throw new ArgumentNullException(nameof(richTextSpanRepository));
            _mediaFileRepository = mediaFileRepository ?? throw new ArgumentNullException(nameof(mediaFileRepository));
            _editorDbContext = editorDbContext ?? throw new ArgumentNullException(nameof(editorDbContext));
        }

        public Task<TextProject> CreateProjectAsync(string name, int canvasWidth = 1920, int canvasHeight = 1080)
            => _textProjectRepository.CreateAsync(name, canvasWidth, canvasHeight);

        public Task<TextProject> LoadProjectAsync(int projectId)
            => _textProjectRepository.LoadWithElementsAndRichTextAsync(projectId);

        public Task<List<TextProject>> GetAllProjectsAsync()
            => _textProjectRepository.GetAllAsync();

        public Task SaveProjectAsync(TextProject project)
            => _textProjectRepository.SaveAsync(project);

        public Task DeleteProjectAsync(int projectId)
            => _textProjectRepository.DeleteAsync(projectId);

        public Task UpdateBackgroundImageAsync(int projectId, string imagePath)
            => _textProjectRepository.UpdateBackgroundImageAsync(projectId, imagePath);

        public Task<bool> ProjectHasSlidesAsync(int projectId)
            => _slideRepository.ProjectHasSlidesAsync(projectId);

        public Task<int> GetSlideCountAsync(int projectId)
            => _slideRepository.GetCountByProjectAsync(projectId);

        public Task<int> GetMaxSlideSortOrderAsync(int projectId)
            => _slideRepository.GetMaxSortOrderAsync(projectId);

        public Task<Slide> AddSlideAsync(Slide slide)
            => _slideRepository.AddAsync(slide);

        public Task AddSlidesAsync(IEnumerable<Slide> slides)
            => _slideRepository.AddRangeAsync(slides);

        public Task<Slide> GetSlideByIdAsync(int slideId)
            => _slideRepository.GetByIdAsync(slideId);

        public Task UpdateSlideAsync(Slide slide)
            => _slideRepository.UpdateAsync(slide);

        // 独立上下文仅提交固定页，不携带编辑器其他跟踪实体。
        public async Task<List<TextElement>> ReplaceSlideElementsAsync(string databasePath, int projectId, int slideId,
            IReadOnlyCollection<int> expectedElementIds, IEnumerable<TextElement> elements,
            string expectedStateSha256 = null, Func<TextProject, Slide, string> hash = null,
            Action verify = null, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested(); verify?.Invoke();
            if ((expectedStateSha256 == null) != (hash == null)) throw new ArgumentException("页面哈希及校验函数须同时提供。");
            var replacements = elements.ToList();
            if (replacements.Any(e => e.Id != 0 || e.SlideId != slideId || e.ProjectId != projectId))
                throw new ArgumentException("布局元素目标不一致。");
            using var db = new CanvasDbContext(databasePath);
            using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var project = await db.TextProjects.SingleOrDefaultAsync(p => p.Id == projectId, cancellationToken)
                ?? throw new InvalidOperationException("布局目标项目已变化。");
            var slide = await db.Slides.Include(s => s.Elements).ThenInclude(e => e.RichTextSpans)
                .SingleOrDefaultAsync(s => s.Id == slideId && s.ProjectId == projectId, cancellationToken)
                ?? throw new InvalidOperationException("布局目标页已变化。");
            var existing = slide.Elements.ToList();
            if (hash != null && !string.Equals(expectedStateSha256, hash(project, slide), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("页面内容或样式已变化，请重新读取后应用布局。");
            verify?.Invoke(); cancellationToken.ThrowIfCancellationRequested();
            if (!existing.Select(e => e.Id).OrderBy(id => id).SequenceEqual(expectedElementIds.OrderBy(id => id)))
                throw new InvalidOperationException("页面元素已变化，请重新读取后应用布局。");
            db.RichTextSpans.RemoveRange(existing.SelectMany(e => e.RichTextSpans));
            db.TextElements.RemoveRange(existing);
            db.TextElements.AddRange(replacements);
            slide.ModifiedTime = DateTime.Now;
            verify?.Invoke(); await db.SaveChangesAsync(cancellationToken);
            var stored = await db.TextElements.AsNoTracking().Include(e => e.RichTextSpans)
                .Where(e => e.SlideId == slideId).OrderBy(e => e.ZIndex).ToListAsync(cancellationToken);
            verify?.Invoke(); cancellationToken.ThrowIfCancellationRequested();
            await transaction.CommitAsync(cancellationToken);
            SynchronizeReplacedSlideTracking(projectId, slideId, expectedElementIds, stored);
            return stored;
        }

        private void SynchronizeReplacedSlideTracking(int projectId, int slideId,
            IReadOnlyCollection<int> replacedIds, List<TextElement> stored)
        {
            // 只处理这一页；禁止 Clear() 或 SaveChanges() 波及其他项目的待保存内容。
            bool autoDetect = _editorDbContext.ChangeTracker.AutoDetectChangesEnabled;
            _editorDbContext.ChangeTracker.AutoDetectChangesEnabled = false;
            try
            {
                var oldElements = _editorDbContext.ChangeTracker.Entries<TextElement>()
                    .Where(e => e.Entity.SlideId == slideId || (e.Entity.Id > 0 && replacedIds.Contains(e.Entity.Id))).ToList();
                var oldIds = oldElements.Select(e => e.Entity.Id).Concat(replacedIds).Where(id => id > 0).ToHashSet();
                var oldSpanEntities = oldElements.SelectMany(e => e.Entity.RichTextSpans ?? new List<RichTextSpan>()).ToHashSet();
                var oldSpans = _editorDbContext.ChangeTracker.Entries<RichTextSpan>()
                    .Where(e => oldIds.Contains(e.Entity.TextElementId) || oldSpanEntities.Contains(e.Entity)).ToList();
                // 先解绑依赖，再解绑元素；不把孤儿删除状态留到下一次仓储保存。
                foreach (var span in oldSpans) span.State = EntityState.Detached;
                foreach (var element in oldElements) element.State = EntityState.Detached;

                var projectEntries = _editorDbContext.ChangeTracker.Entries<TextProject>()
                    .Where(e => e.Entity.Id == projectId).ToList();
                var slideEntries = _editorDbContext.ChangeTracker.Entries<Slide>()
                    .Where(e => e.Entity.Id == slideId && e.Entity.ProjectId == projectId).ToList();
                foreach (var project in projectEntries)
                {
                    project.Entity.Elements = (project.Entity.Elements ?? new List<TextElement>())
                        .Where(e => e.SlideId != slideId && !oldIds.Contains(e.Id)).ToList();
                    foreach (var page in project.Entity.Slides.Where(page => page.Id == slideId))
                        page.Elements = new List<TextElement>();
                }
                foreach (var page in slideEntries) page.Entity.Elements = new List<TextElement>();
                foreach (var element in oldElements) element.Entity.RichTextSpans = new List<RichTextSpan>();

                // 新 ID 已真实落库，按 Unchanged 附加，避免后续 DetectChanges 把导航实体识别为 Added。
                _editorDbContext.AttachRange(stored);
                foreach (var project in projectEntries)
                {
                    project.Entity.Elements = project.Entity.Elements.Where(e => e.SlideId != slideId)
                        .Concat(stored).ToList();
                    foreach (var page in project.Entity.Slides.Where(page => page.Id == slideId))
                        page.Elements = stored;
                }
                foreach (var page in slideEntries) page.Entity.Elements = stored;
            }
            finally
            {
                _editorDbContext.ChangeTracker.AutoDetectChangesEnabled = autoDetect;
            }
        }

        public async Task<Slide> SaveSplitStateAsync(string databasePath, int projectId, int slideId,
            string regionsJson, int? splitMode = null,
            ImageColorChanger.Core.SplitImageDisplayMode? displayMode = null, bool saveRegions = true, int? expectedSplitMode = null,
            string expectedRegionData = null, bool verifyRegionsSnapshot = false)
        {
            using var db = new CanvasDbContext(databasePath);
            using var transaction = await db.Database.BeginTransactionAsync();
            var slide = await db.Slides.SingleOrDefaultAsync(s => s.Id == slideId && s.ProjectId == projectId)
                ?? throw new InvalidOperationException("分割目标页已变化。");
            if ((expectedSplitMode.HasValue && slide.SplitMode != expectedSplitMode.Value) ||
                (verifyRegionsSnapshot && slide.SplitRegionsData != expectedRegionData))
                throw new InvalidOperationException("分割数据已变化，请重新读取。");
            if (saveRegions) slide.SplitRegionsData = regionsJson;
            if (splitMode.HasValue) slide.SplitMode = splitMode.Value;
            if (displayMode.HasValue) slide.SplitStretchMode = displayMode.Value;
            slide.ModifiedTime = DateTime.Now;
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            await db.Entry(slide).ReloadAsync();
            if ((saveRegions && slide.SplitRegionsData != regionsJson) ||
                (splitMode.HasValue && slide.SplitMode != splitMode.Value) ||
                (displayMode.HasValue && slide.SplitStretchMode != displayMode.Value))
                throw new InvalidOperationException("分割数据回读不一致。");
            bool autoDetect = _editorDbContext.ChangeTracker.AutoDetectChangesEnabled;
            _editorDbContext.ChangeTracker.AutoDetectChangesEnabled = false;
            try
            {
                // 仅同步实际写入列的当前值/原始值，保留这一页其他字段和其他项目的待保存修改。
                foreach (var entry in _editorDbContext.ChangeTracker.Entries<Slide>()
                    .Where(e => e.Entity.Id == slideId && e.Entity.ProjectId == projectId && e.State != EntityState.Deleted).ToList())
                {
                    void AcceptProperty(string name, object value)
                    {
                        var property = entry.Property(name);
                        property.CurrentValue = value;
                        property.OriginalValue = value;
                        property.IsModified = false;
                    }
                    if (saveRegions) AcceptProperty(nameof(Slide.SplitRegionsData), slide.SplitRegionsData);
                    if (splitMode.HasValue) AcceptProperty(nameof(Slide.SplitMode), slide.SplitMode);
                    if (displayMode.HasValue) AcceptProperty(nameof(Slide.SplitStretchMode), slide.SplitStretchMode);
                    AcceptProperty(nameof(Slide.ModifiedTime), slide.ModifiedTime);
                }
            }
            finally
            {
                _editorDbContext.ChangeTracker.AutoDetectChangesEnabled = autoDetect;
            }
            return slide;
        }

        public Task UpdateSlideThumbnailAsync(int slideId, string thumbnailPath)
            => _slideRepository.UpdateThumbnailAsync(slideId, thumbnailPath);

        public Task<List<Slide>> GetSlidesByProjectAsync(int projectId)
            => _slideRepository.GetByProjectAsync(projectId);

        public Task<List<Slide>> GetSlidesByProjectWithElementsAsync(int projectId)
            => _slideRepository.GetByProjectWithElementsAsync(projectId);

        public Task UpdateSlideSortOrdersAsync(IEnumerable<Slide> slides)
            => _slideRepository.UpdateSortOrdersAsync(slides);

        public Task ShiftSlideSortOrdersAsync(int projectId, int fromSortOrder, int delta)
            => _slideRepository.ShiftSortOrdersAsync(projectId, fromSortOrder, delta);

        public Task DeleteSlideAsync(int slideId)
            => _slideRepository.DeleteAsync(slideId);

        public Task DeleteSlidesByProjectAsync(int projectId)
            => _slideRepository.DeleteByProjectAsync(projectId);

        public Task<List<TextElement>> GetElementsBySlideWithRichTextAsync(int slideId)
            => _textElementRepository.GetBySlideWithRichTextAsync(slideId);

        public Task RebindProjectElementsToSlideAsync(int projectId, int targetSlideId)
            => _textElementRepository.RebindProjectElementsToSlideAsync(projectId, targetSlideId);

        public Task<TextElement> AddElementAsync(TextElement element)
            => _textElementRepository.AddAsync(element);

        public Task UpdateElementAsync(TextElement element)
            => _textElementRepository.UpdateAsync(element);

        public Task UpdateElementsAsync(IEnumerable<TextElement> elements)
            => _textElementRepository.UpdateRangeAsync(elements);

        public Task<RichTextSpan> AddRichTextSpanAsync(RichTextSpan span)
            => _richTextSpanRepository.AddAsync(span);

        public Task DeleteRichTextSpansByElementIdAsync(int textElementId)
            => _richTextSpanRepository.DeleteByTextElementIdAsync(textElementId);

        public Task SaveRichTextSpansAsync(int textElementId, List<RichTextSpan> spans)
            => _richTextSpanRepository.SaveForTextElementAsync(textElementId, spans);

        public Task DeleteElementAsync(int elementId)
            => _textElementRepository.DeleteAsync(elementId);

        public Task DeleteAllElementsAsync(int projectId)
            => _textElementRepository.DeleteByProjectAsync(projectId);

        public Task<List<TextElement>> GetElementsByProjectAsync(int projectId)
            => _textElementRepository.GetByProjectAsync(projectId);

        public Task<MediaFile> GetMediaFileByPathAsync(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return Task.FromResult<MediaFile>(null);
            }

            return _mediaFileRepository.GetByPathAsync(path);
        }

        public TextElement CloneElement(TextElement source)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            return new TextElement
            {
                ProjectId = source.ProjectId,
                SlideId = source.SlideId,
                X = source.X,
                Y = source.Y,
                Width = source.Width,
                Height = source.Height,
                ZIndex = source.ZIndex,
                Content = source.Content,
                ComponentType = source.ComponentType,
                ComponentConfigJson = source.ComponentConfigJson,
                FontFamily = source.FontFamily,
                FontSize = source.FontSize,
                FontColor = source.FontColor,
                IsBold = source.IsBold,
                IsUnderline = source.IsUnderline,
                IsItalic = source.IsItalic,
                TextAlign = source.TextAlign,
                TextVerticalAlign = source.TextVerticalAlign,
                BorderColor = source.BorderColor,
                BorderWidth = source.BorderWidth,
                BorderRadius = source.BorderRadius,
                BorderOpacity = source.BorderOpacity,
                BackgroundColor = source.BackgroundColor,
                BackgroundRadius = source.BackgroundRadius,
                BackgroundOpacity = source.BackgroundOpacity,
                ShadowType = source.ShadowType,
                ShadowPreset = source.ShadowPreset,
                ShadowColor = source.ShadowColor,
                ShadowOffsetX = source.ShadowOffsetX,
                ShadowOffsetY = source.ShadowOffsetY,
                ShadowBlur = source.ShadowBlur,
                ShadowOpacity = source.ShadowOpacity,
                LineSpacing = source.LineSpacing,
                LetterSpacing = source.LetterSpacing
            };
        }
    }
}
