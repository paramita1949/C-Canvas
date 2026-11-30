using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ImageColorChanger.Database.Models;
using ImageColorChanger.Database.Models.Enums;
using ImageColorChanger.Database.Repositories;
using Microsoft.EntityFrameworkCore;

namespace ImageColorChanger.Database
{
    /// <summary>
    /// 数据库管理器（编排层）
    /// 对外保持兼容 API，内部委托给按聚合拆分的 Repository。
    /// </summary>
    public class DatabaseManager : IDisposable
    {
        private readonly string _dbPath;
        private readonly CanvasDbContext _context;
        private readonly IFolderRepository _folderRepository;
        private readonly IMediaRepository _mediaRepository;
        private readonly ISettingsRepository _settingsRepository;
        private readonly IOriginalMarkRepository _originalMarkRepository;
        private readonly IKeyframeRepository _keyframeRepository;
        private readonly IDatabaseMaintenanceRepository _databaseMaintenanceRepository;
        private bool _disposed;

        public DatabaseManager(
            CanvasDbContext context,
            IFolderRepository folderRepository,
            IMediaRepository mediaRepository,
            ISettingsRepository settingsRepository,
            IOriginalMarkRepository originalMarkRepository,
            IKeyframeRepository keyframeRepository,
            IDatabaseMaintenanceRepository databaseMaintenanceRepository)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _dbPath = _context.Database.GetDbConnection().DataSource;
            _folderRepository = folderRepository ?? throw new ArgumentNullException(nameof(folderRepository));
            _mediaRepository = mediaRepository ?? throw new ArgumentNullException(nameof(mediaRepository));
            _settingsRepository = settingsRepository ?? throw new ArgumentNullException(nameof(settingsRepository));
            _originalMarkRepository = originalMarkRepository ?? throw new ArgumentNullException(nameof(originalMarkRepository));
            _keyframeRepository = keyframeRepository ?? throw new ArgumentNullException(nameof(keyframeRepository));
            _databaseMaintenanceRepository = databaseMaintenanceRepository ?? throw new ArgumentNullException(nameof(databaseMaintenanceRepository));
        }

        public DatabaseManager(string dbPath = null) : this(dbPath, initializeSchema: true) { }

        internal DatabaseManager(string dbPath, bool initializeSchema)
        {
            if (string.IsNullOrEmpty(dbPath))
            {
                string appDirectory = AppDomain.CurrentDomain.BaseDirectory;
                dbPath = Path.Combine(appDirectory, "pyimages.db");
            }

            _dbPath = dbPath;
            _context = new CanvasDbContext(dbPath);
            if (initializeSchema) _context.InitializeDatabase();

            _folderRepository = new FolderRepository(_context);
            _mediaRepository = new MediaRepository(_context);
            _settingsRepository = new SettingsRepository(_context);
            _originalMarkRepository = new OriginalMarkRepository(_context);
            _keyframeRepository = new KeyframeRepository(_context);
            _databaseMaintenanceRepository = new DatabaseMaintenanceRepository(_context);
        }

        #region 文件夹操作

        public Folder ImportFolder(string folderPath, string folderName = null) => _folderRepository.ImportFolder(folderPath, folderName);
        public List<Folder> GetAllFolders() => _folderRepository.GetAllFolders();
        public void DeleteFolder(int folderId, bool forceDelete = false)
        {
            var operationId = Guid.NewGuid().ToString("N");
            // 隔离上下文执行删除，避免主上下文潜在悬挂事务影响 SQLite 提交行为。
#if DEBUG
            // System.Diagnostics.Trace.WriteLine(
            //     $"[DatabaseManager] op={operationId} DeleteFolder使用隔离上下文: DbPath={_dbPath}, FolderId={folderId}, forceDelete={forceDelete}");
#endif
            using (var isolatedContext = new CanvasDbContext(_dbPath))
            {
                isolatedContext.InitializeDatabase();
                var isolatedFolderRepository = new FolderRepository(isolatedContext);
                isolatedFolderRepository.DeleteFolder(folderId, forceDelete);
            }

            // 清理主上下文跟踪缓存，避免读取到过期实体。
            _context.ChangeTracker.Clear();
        }
        public void UpdateFoldersOrder(List<Folder> folders) => _folderRepository.UpdateFoldersOrder(folders);

        #endregion

        #region 媒体文件操作

        public MediaFile AddMediaFile(string filePath, int? folderId = null) => _mediaRepository.AddMediaFile(filePath, folderId);
        public List<MediaFile> AddMediaFiles(IEnumerable<string> filePaths, int? folderId = null) => _mediaRepository.AddMediaFiles(filePaths, folderId);
        public List<MediaFile> GetMediaFilesByFolder(int folderId) => _mediaRepository.GetMediaFilesByFolder(folderId);
        public List<MediaFile> GetMediaFilesByFolder(int folderId, FileType? fileType = null) => _mediaRepository.GetMediaFilesByFolder(folderId, fileType);
        public List<MediaFile> GetRootMediaFiles() => _mediaRepository.GetRootMediaFiles();
        public List<string> GetAllMediaPaths() => _mediaRepository.GetAllMediaPaths();
        public void DeleteMediaFile(int mediaFileId) => _mediaRepository.DeleteMediaFile(mediaFileId);
        public void UpdateMediaFilesOrder(List<MediaFile> mediaFiles) => _mediaRepository.UpdateMediaFilesOrder(mediaFiles);

        /// <summary>一次提交目录排序；目录映射是V2读取顺序，不影响其它重叠目录的顺序。</summary>
        public bool UpdateFolderMediaFilesOrder(int folderId, List<MediaFile> mediaFiles)
        {
            if (mediaFiles == null || mediaFiles.Count == 0) return false;
            var orderById = mediaFiles.Select((file, index) => new { file.Id, Order = index + 1 })
                .ToDictionary(x => x.Id, x => x.Order);
            bool changed = false;
            foreach (var file in mediaFiles)
            {
                // 同一实体可能被多个目录引用；只同步实体所属目录的旧版顺序。
                if (file.FolderId == folderId && file.OrderIndex != orderById[file.Id])
                {
                    file.OrderIndex = orderById[file.Id];
                    changed = true;
                }
            }
            if (IsFolderSystemV2Enabled())
            {
                var links = _context.FolderImages.Where(link => link.FolderId == folderId).ToList();
                foreach (var link in links)
                {
                    if (orderById.TryGetValue(link.ImageId, out int order) && link.OrderIndex != order)
                    {
                        link.OrderIndex = order;
                        link.UpdatedAt = DateTime.Now;
                        changed = true;
                    }
                }
            }
            // SaveChanges将实体与映射的修改放在同一事务中，禁止先保存一半再保存另一半。
            if (changed || _context.ChangeTracker.HasChanges()) _context.SaveChanges();
            return changed;
        }

        public MediaFile GetMediaFileById(int id) => _mediaRepository.GetMediaFileById(id);
        public MediaFile GetNextMediaFile(int folderId, int? currentOrderIndex, FileType? fileType = null) => _mediaRepository.GetNextMediaFile(folderId, currentOrderIndex, fileType);
        public MediaFile GetPreviousMediaFile(int folderId, int? currentOrderIndex, FileType? fileType = null) => _mediaRepository.GetPreviousMediaFile(folderId, currentOrderIndex, fileType);
        public List<MediaFile> SearchFiles(string searchTerm, FileType? fileType = null) => _mediaRepository.SearchFiles(searchTerm, fileType);
        public List<MediaFile> SearchFilesInFolder(string searchTerm, int folderId, FileType? fileType = null) => _mediaRepository.SearchFilesInFolder(searchTerm, folderId, fileType);

        #endregion

        #region 设置操作

        public string GetSetting(string key, string defaultValue = null) => _settingsRepository.GetSetting(key, defaultValue);
        public void SaveSetting(string key, string value) => _settingsRepository.SaveSetting(key, value);
        public string GetUISetting(string key, string defaultValue = null) => _settingsRepository.GetUISetting(key, defaultValue);
        public void SaveUISetting(string key, string value) => _settingsRepository.SaveUISetting(key, value);

        #endregion

        #region 关键帧操作

        public Keyframe AddKeyframe(int imageId, double position, int yPosition) => _keyframeRepository.AddKeyframe(imageId, position, yPosition);
        public List<Keyframe> GetKeyframes(int imageId) => _keyframeRepository.GetKeyframes(imageId);
        public void DeleteKeyframe(int keyframeId) => _keyframeRepository.DeleteKeyframe(keyframeId);
        public void ClearKeyframes(int imageId) => _keyframeRepository.ClearKeyframes(imageId);

        #endregion

        #region 原图标记

        public OriginalMark MarkAsOriginal(ItemType itemType, int itemId, MarkType markType = MarkType.Loop) =>
            _originalMarkRepository.MarkAsOriginal(itemType, itemId, markType);

        public void UnmarkAsOriginal(ItemType itemType, int itemId) =>
            _originalMarkRepository.UnmarkAsOriginal(itemType, itemId);

        public bool HasOriginalMark(ItemType itemType, int itemId) =>
            _originalMarkRepository.HasOriginalMark(itemType, itemId);

        public bool AddOriginalMark(OriginalMark mark) => _originalMarkRepository.AddOriginalMark(mark);
        public bool RemoveOriginalMark(ItemType itemType, int itemId) => _originalMarkRepository.RemoveOriginalMark(itemType, itemId);
        public bool CheckOriginalMark(ItemType itemType, int itemId) => _originalMarkRepository.CheckOriginalMark(itemType, itemId);
        public MarkType? GetOriginalMarkType(ItemType itemType, int itemId) => _originalMarkRepository.GetOriginalMarkType(itemType, itemId);

        #endregion

        #region 数据库维护

        public void OptimizeDatabase() => _databaseMaintenanceRepository.OptimizeDatabase();
        public bool CheckIntegrity() => _databaseMaintenanceRepository.CheckIntegrity();
        public void CheckpointAndCloseConnections() => _databaseMaintenanceRepository.CheckpointAndCloseConnections();

        #endregion

        #region 文件夹扩展状态

        public bool IsManualSortFolder(int folderId) => _folderRepository.IsManualSortFolder(folderId);
        public void MarkFolderAsManualSort(int folderId) => _folderRepository.MarkFolderAsManualSort(folderId);
        public void UnmarkFolderAsManualSort(int folderId) => _folderRepository.UnmarkFolderAsManualSort(folderId);
        public List<int> GetManualSortFolderIds() => _folderRepository.GetManualSortFolderIds();

        public void MarkFolderAutoColorEffect(int folderId) => _folderRepository.MarkFolderAutoColorEffect(folderId);
        public void UnmarkFolderAutoColorEffect(int folderId) => _folderRepository.UnmarkFolderAutoColorEffect(folderId);
        public bool HasFolderAutoColorEffect(int folderId) => _folderRepository.HasFolderAutoColorEffect(folderId);

        public void SetFolderVideoPlayMode(int folderId, string playMode) => _folderRepository.SetFolderVideoPlayMode(folderId, playMode);
        public string GetFolderVideoPlayMode(int folderId) => _folderRepository.GetFolderVideoPlayMode(folderId);
        public int NormalizeFolderVideoPlayModes(string defaultMode = "random") => _folderRepository.NormalizeFolderVideoPlayModes(defaultMode);

        public void SetFolderHighlightColor(int folderId, string color) => _folderRepository.SetFolderHighlightColor(folderId, color);
        public string GetFolderHighlightColor(int folderId) => _folderRepository.GetFolderHighlightColor(folderId);

        #endregion

        #region 圣经插入配置

        public string GetBibleInsertConfigValue(string key, string defaultValue = "") =>
            _settingsRepository.GetBibleInsertConfigValue(key, defaultValue);

        public void SetBibleInsertConfigValue(string key, string value) =>
            _settingsRepository.SetBibleInsertConfigValue(key, value);

        #endregion

        #region 数据库上下文

        public string GetDatabasePath() => _dbPath;
        public CanvasDbContext GetDbContext() => _context;
        public bool IsFolderSystemV2Enabled()
        {
            var setting = _settingsRepository.GetSetting("feature.folder_system_v2", "1");
            return !string.Equals(setting, "0", StringComparison.OrdinalIgnoreCase) &&
                   !string.Equals(setting, "false", StringComparison.OrdinalIgnoreCase) &&
                   !string.Equals(setting, "off", StringComparison.OrdinalIgnoreCase);
        }

        public (int missingLinks, int staleLinks, int addedLinks, int removedLinks) ReconcileFolderImageLinks()
        {
            // 从旧 folder_id 补映射；清理指向不存在 folder/image 的陈旧映射。
            int added = _context.Database.ExecuteSqlRaw(@"
                INSERT OR IGNORE INTO folder_images(folder_id, image_id, order_index, discovered_at, updated_at, is_hidden)
                SELECT i.folder_id, i.id, i.order_index, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP, 0
                FROM images i
                WHERE i.folder_id IS NOT NULL");

            int staleByFolder = _context.Database.ExecuteSqlRaw(@"
                DELETE FROM folder_images
                WHERE folder_id NOT IN (SELECT id FROM folders)");
            int staleByImage = _context.Database.ExecuteSqlRaw(@"
                DELETE FROM folder_images
                WHERE image_id NOT IN (SELECT id FROM images)");

            // 统计缺失映射数：旧字段有 folder_id 但未映射。
            int missing = _context.MediaFiles
                .Where(i => i.FolderId != null)
                .Count(i => !_context.FolderImages.Any(fi => fi.FolderId == i.FolderId && fi.ImageId == i.Id));

            int removed = staleByFolder + staleByImage;
            return (missing, staleByFolder + staleByImage, added, removed);
        }

        #endregion

        #region IDisposable

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (_disposed)
            {
                return;
            }

            if (disposing)
            {
                _context?.Dispose();
            }

            _disposed = true;
        }

        #endregion
    }
}
