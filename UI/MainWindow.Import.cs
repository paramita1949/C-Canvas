using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using ImageColorChanger.Managers;
using ImageColorChanger.Services;
using ImageColorChanger.Services.LiveCaption;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private const string ImportExportLogPrefix = "[导入导出UI]";
        private DispatcherTimer _importMenuAutoCloseTimer;
        private ContextMenu _activeImportMenu;
        private DateTime _importMenuLastKeepAliveUtc = DateTime.MinValue;
        private DateTime _suppressImportHoverUntilUtc = DateTime.MinValue;
        private const double ImportMenuCloseGracePeriodMs = 420;
        private const double ImportHoverSuppressAfterTopMenuScrollMs = 420;
        private static void LogImportExportInfo(string message)
        {
            // System.Diagnostics.Debug.WriteLine($"{ImportExportLogPrefix} {message}");
        }

        private static void LogImportExportError(string message)
        {
            // System.Diagnostics.Debug.WriteLine($"{ImportExportLogPrefix} [ERROR] {message}");
        }

        #region 导入文件相关

        private void BtnImport_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (IsImportHoverAutoPopupSuppressed())
            {
                return;
            }

            StopImportMenuAutoCloseTimer();

            // 悬浮即弹出，避免重复创建弹窗造成闪烁
            if (BtnImport.ContextMenu != null && BtnImport.ContextMenu.IsOpen)
            {
                return;
            }

            BtnImport_Click(sender, new RoutedEventArgs());
        }

        internal void SuppressImportHoverAutoPopupAfterTopMenuScroll()
        {
            _suppressImportHoverUntilUtc = DateTime.UtcNow.AddMilliseconds(ImportHoverSuppressAfterTopMenuScrollMs);
        }

        private bool IsImportHoverAutoPopupSuppressed()
        {
            if (DateTime.UtcNow < _suppressImportHoverUntilUtc)
            {
                return true;
            }

            return IsMouseInsideElement(BtnTopMenuScrollLeft) || IsMouseInsideElement(BtnTopMenuScrollRight);
        }

        private void BtnImport_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        {
            StartImportMenuAutoCloseTimer();
        }

        private void BtnImport_Click(object sender, RoutedEventArgs e)
        {
            // 创建导入菜单
            var contextMenu = new ContextMenu();
            
            // 应用自定义样式
            contextMenu.Style = (Style)this.FindResource("NoBorderContextMenuStyle");

            // 导入单个文件
            var importFileItem = new MenuItem { Header = "导入文件" };
            importFileItem.Click += (s, args) => ImportSingleFile();
            contextMenu.Items.Add(importFileItem);

            // 导入文件夹
            var importFolderItem = new MenuItem { Header = "导入文件夹" };
            importFolderItem.Click += (s, args) => ImportFolder();
            contextMenu.Items.Add(importFolderItem);

            contextMenu.Items.Add(new Separator());

            // 另存图片
            var saveImageItem = new MenuItem { Header = "另存图片" };
            saveImageItem.Click += (s, args) => SaveCurrentImage();
            contextMenu.Items.Add(saveImageItem);

            contextMenu.Items.Add(new Separator());

            // 数据库
            var migrationItem = new MenuItem { Header = "数据库" };

            // 导入数据库子菜单
            var importDbItem = new MenuItem { Header = "导入数据库" };
            importDbItem.Click += async (s, args) => await ImportDatabaseAsync();
            migrationItem.Items.Add(importDbItem);

            // 导出数据库子菜单
            var exportDbItem = new MenuItem { Header = "导出数据库" };
            exportDbItem.Click += async (s, args) => await ExportDatabaseAsync();
            migrationItem.Items.Add(exportDbItem);

            // 导入幻灯片子菜单
            var importSlideItem = new MenuItem { Header = "导入幻灯片" };
            importSlideItem.Click += async (s, args) => await ImportSlideProjectsAsync();
            migrationItem.Items.Add(importSlideItem);

            if (IsLyricsTransferFeatureEnabled)
            {
                var exportLyricsItem = new MenuItem { Header = "导出歌词" };
                exportLyricsItem.Click += async (s, args) => await ExportLyricsLibraryPackageAsync();
                migrationItem.Items.Add(exportLyricsItem);

                var importLyricsItem = new MenuItem { Header = "导入歌词" };
                importLyricsItem.Click += async (s, args) => await ImportLyricsPackageAsync();
                migrationItem.Items.Add(importLyricsItem);
            }

            contextMenu.Items.Add(migrationItem);
            contextMenu.Items.Add(BuildOnlineScoreStorageMenuItem());

            contextMenu.Items.Add(new Separator());

            // 字号设置
            var fontSizeItem = new MenuItem { Header = "字号设置" };
            fontSizeItem.Click += (s, args) => ShowFontSizeControlCenter();
            contextMenu.Items.Add(fontSizeItem);

            contextMenu.Items.Add(new Separator());

            // 主题设置
            contextMenu.Items.Add(BuildThemeMenuItem());
            contextMenu.Items.Add(new Separator());
            contextMenu.Items.Add(BuildNdiSubMenu());
            contextMenu.Items.Add(BuildCanvasMcpMenuItem());

            contextMenu.Items.Add(new Separator());

            // AI平台
            var aiItem = new MenuItem { Header = "AI平台" };

            var aiPanelItem = new MenuItem { Header = "AI面板    F5" };
            aiPanelItem.Click += (s, args) => OpenAiSubtitlePanel();
            aiItem.Items.Add(aiPanelItem);

            var panelConfigItem = new MenuItem { Header = "面板配置" };
            panelConfigItem.Click += (s, args) => OpenAiPlatformWindow(focusDeepSeekConfig: true);
            aiItem.Items.Add(panelConfigItem);

            var aiCaptionItem = new MenuItem { Header = "AI字幕    F4" };
            aiCaptionItem.Click += (s, args) => OpenAiRealtimeSubtitle();
            aiItem.Items.Add(aiCaptionItem);

            var subtitleConfigItem = new MenuItem { Header = "字幕配置" };
            subtitleConfigItem.Click += (s, args) => OpenAiConfigFile();
            aiItem.Items.Add(subtitleConfigItem);

            aiItem.SubmenuOpened += (_, _) =>
            {
                ApplyAiPlatformMenuState(aiItem);
                ApplyPremiumMenuItemState(aiPanelItem, Services.Licensing.PremiumFeature.AiPanel);
                ApplyPremiumMenuItemState(panelConfigItem, Services.Licensing.PremiumFeature.AiPanel);
                ApplyPremiumMenuItemState(aiCaptionItem, Services.Licensing.PremiumFeature.LiveCaption);
            };
            ApplyAiPlatformMenuState(aiItem);
            ApplyPremiumMenuItemState(aiPanelItem, Services.Licensing.PremiumFeature.AiPanel);
            ApplyPremiumMenuItemState(panelConfigItem, Services.Licensing.PremiumFeature.AiPanel);
            ApplyPremiumMenuItemState(aiCaptionItem, Services.Licensing.PremiumFeature.LiveCaption);

            contextMenu.Items.Add(aiItem);

            contextMenu.Items.Add(new Separator());

            // 版本管理（放在字号设置下方，保持在文件菜单最底部）
            var versionManageItem = new MenuItem { Header = "版本管理" };
            var versionUpgradeItem = new MenuItem { Header = "检查升级" };
            versionUpgradeItem.Click += async (s, args) => await OpenVersionUpgradeAsync();
            versionManageItem.Items.Add(versionUpgradeItem);

            var versionRollbackItem = new MenuItem { Header = "版本回退" };
            versionRollbackItem.Click += (s, args) => BtnRollback_Click(this, new RoutedEventArgs());
            versionManageItem.Items.Add(versionRollbackItem);

            contextMenu.Items.Add(versionManageItem);

            // 显示菜单
            contextMenu.PlacementTarget = BtnImport;
            contextMenu.Placement = PlacementMode.Bottom;
            contextMenu.HorizontalOffset = 0;
            contextMenu.VerticalOffset = 0;
            BtnImport.ContextMenu = contextMenu;
            _activeImportMenu = contextMenu;
            _importMenuLastKeepAliveUtc = DateTime.UtcNow;
            contextMenu.IsOpen = true;

            contextMenu.MouseEnter += (_, _) =>
            {
                StopImportMenuAutoCloseTimer();
            };
            contextMenu.MouseLeave += (_, _) =>
            {
                StartImportMenuAutoCloseTimer();
            };
            contextMenu.Closed += (_, _) =>
            {
                StopImportMenuAutoCloseTimer();
                if (ReferenceEquals(_activeImportMenu, contextMenu))
                {
                    _activeImportMenu = null;
                }
            };

            // 进入菜单后持续检测鼠标位置，离开按钮和菜单区域即自动关闭。
            StartImportMenuAutoCloseTimer();
        }

        private void StartImportMenuAutoCloseTimer()
        {
            _importMenuAutoCloseTimer ??= new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(150)
            };

            _importMenuAutoCloseTimer.Tick -= ImportMenuAutoCloseTimer_Tick;
            _importMenuAutoCloseTimer.Tick += ImportMenuAutoCloseTimer_Tick;
            _importMenuAutoCloseTimer.Stop();
            _importMenuAutoCloseTimer.Start();
        }

        private void StopImportMenuAutoCloseTimer()
        {
            _importMenuAutoCloseTimer?.Stop();
        }

        private void ImportMenuAutoCloseTimer_Tick(object sender, EventArgs e)
        {
            var contextMenu = _activeImportMenu ?? BtnImport?.ContextMenu;
            if (contextMenu == null || !contextMenu.IsOpen)
            {
                StopImportMenuAutoCloseTimer();
                return;
            }

            bool mouseOnButton = IsMouseInsideElement(BtnImport);
            bool mouseOnMenu = IsMouseInsideContextMenuPopup(contextMenu);
            bool mouseOnSubmenu = IsMouseInsideAnyOpenSubmenuPopup(contextMenu);
            bool shouldKeepOpen =
                mouseOnButton ||
                mouseOnMenu ||
                mouseOnSubmenu;

            if (shouldKeepOpen)
            {
                _importMenuLastKeepAliveUtc = DateTime.UtcNow;
                return;
            }

            var elapsedSinceKeepAlive = (DateTime.UtcNow - _importMenuLastKeepAliveUtc).TotalMilliseconds;
            if (elapsedSinceKeepAlive < ImportMenuCloseGracePeriodMs)
            {
                return;
            }

            StopImportMenuAutoCloseTimer();
            if (contextMenu != null)
            {
                contextMenu.IsOpen = false;
            }
        }

        private static bool IsMouseInsideContextMenuPopup(ContextMenu contextMenu)
        {
            if (contextMenu == null || !contextMenu.IsOpen || contextMenu.ActualWidth <= 0 || contextMenu.ActualHeight <= 0)
            {
                return false;
            }

            var mousePosition = System.Windows.Forms.Control.MousePosition;
            var mouse = new System.Windows.Point(mousePosition.X, mousePosition.Y);
            var topLeft = contextMenu.PointToScreen(new System.Windows.Point(0, 0));
            var bottomRight = contextMenu.PointToScreen(new System.Windows.Point(contextMenu.ActualWidth, contextMenu.ActualHeight));

            double minX = Math.Min(topLeft.X, bottomRight.X);
            double maxX = Math.Max(topLeft.X, bottomRight.X);
            double minY = Math.Min(topLeft.Y, bottomRight.Y);
            double maxY = Math.Max(topLeft.Y, bottomRight.Y);

            return mouse.X >= minX && mouse.X <= maxX && mouse.Y >= minY && mouse.Y <= maxY;
        }

        private static bool IsMouseInsideAnyOpenSubmenuPopup(ItemsControl parent)
        {
            if (parent == null)
            {
                return false;
            }

            foreach (var raw in parent.Items)
            {
                if (raw is not MenuItem item)
                {
                    continue;
                }

                if (item.IsSubmenuOpen && IsMouseInsideMenuItemSubmenuPopup(item))
                {
                    return true;
                }

                if (item.HasItems && IsMouseInsideAnyOpenSubmenuPopup(item))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsMouseInsideMenuItemSubmenuPopup(MenuItem item)
        {
            if (item == null || !item.IsSubmenuOpen)
            {
                return false;
            }

            if (item.Template?.FindName("PART_Popup", item) is not Popup popup || !popup.IsOpen)
            {
                return false;
            }

            if (popup.Child is not FrameworkElement child || child.ActualWidth <= 0 || child.ActualHeight <= 0)
            {
                return false;
            }

            var mousePosition = System.Windows.Forms.Control.MousePosition;
            var mouse = new System.Windows.Point(mousePosition.X, mousePosition.Y);
            var topLeft = child.PointToScreen(new System.Windows.Point(0, 0));
            var bottomRight = child.PointToScreen(new System.Windows.Point(child.ActualWidth, child.ActualHeight));
            double minX = Math.Min(topLeft.X, bottomRight.X);
            double maxX = Math.Max(topLeft.X, bottomRight.X);
            double minY = Math.Min(topLeft.Y, bottomRight.Y);
            double maxY = Math.Max(topLeft.Y, bottomRight.Y);

            return mouse.X >= minX && mouse.X <= maxX && mouse.Y >= minY && mouse.Y <= maxY;
        }

        private static bool IsMouseInsideElement(FrameworkElement element)
        {
            if (element == null || !element.IsLoaded || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            {
                return false;
            }

            var p = System.Windows.Input.Mouse.GetPosition(element);
            return p.X >= 0 && p.Y >= 0 && p.X <= element.ActualWidth && p.Y <= element.ActualHeight;
        }

        private async System.Threading.Tasks.Task OpenVersionUpgradeAsync()
        {
            try
            {
                // 手动检查升级必须有明确反馈：等待期间给出等待光标，结束后无论结果都弹窗说明。
                var previousCursor = System.Windows.Input.Mouse.OverrideCursor;
                System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;

                VersionInfo versionInfo;
                try
                {
                    versionInfo = UpdateService.GetLastCheckedVersionInfo();
                    if (versionInfo == null)
                    {
                        versionInfo = await UpdateService.CheckForUpdatesAsync();
                    }
                }
                finally
                {
                    System.Windows.Input.Mouse.OverrideCursor = previousCursor;
                }

                if (versionInfo == null)
                {
                    // 区分“真的已是最新”和“所有地址都连不上”，避免把网络故障说成已是最新版本。
                    if (UpdateService.LastCheckFailedToReachAnyEndpoint)
                    {
                        ShowUpdateCheckMessage(
                            $"检查更新失败：无法连接升级服务器。\n\n已尝试 {UpdateService.GetDownloadBaseUrls().Count} 个下载地址，请检查网络连接后重试。",
                            "检查更新失败",
                            MessageBoxImage.Warning);
                        return;
                    }

                    ShowUpdateCheckMessage(
                        $"当前已是最新版本（V{UpdateService.GetCurrentVersion()}）。",
                        "检查更新",
                        MessageBoxImage.Information);
                    return;
                }

                var updateWindow = new UpdateWindow(versionInfo)
                {
                    Owner = this
                };
                updateWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                ShowUpdateCheckMessage(
                    $"检查更新失败：\n\n{ex.Message}\n\n请检查网络连接后重试。",
                    "检查更新失败",
                    MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 手动检查升级的弹窗反馈（成功/无更新/失败都给出明确提示）。
        /// </summary>
        private void ShowUpdateCheckMessage(string message, string title, MessageBoxImage icon)
        {
            if (IsLoaded)
            {
                System.Windows.MessageBox.Show(this, message, title, MessageBoxButton.OK, icon);
                return;
            }

            System.Windows.MessageBox.Show(message, title, MessageBoxButton.OK, icon);
        }

        /// <summary>
        /// 导入单个文件
        /// </summary>
        private async void ImportSingleFile()
        {
            var openFileDialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = ImportManager.GetFileDialogFilter(),
                Title = "选择媒体文件"
            };

            if (openFileDialog.ShowDialog() == true)
            {
                if (System.IO.Path.GetExtension(openFileDialog.FileName).Equals(".cscore", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        ShowStatus("正在检查结构谱文件…");
                        await System.Threading.Tasks.Task.Run(() => Services.OnlineScores.StructuredScoreDocument.Read(openFileDialog.FileName));
                    }
                    catch (Exception ex) { ShowStatus("原始谱文保留，未导入：" + ex.Message); return; }
                }
                var mediaFile = ImportManagerService.ImportSingleFile(openFileDialog.FileName);
                if (mediaFile != null)
                {
                    ReloadProjectsPreservingTreeState(); // 刷新项目树并保留展开状态
                    LoadSearchScopes(); // 刷新搜索范围
                    ShowStatus($"已导入: {mediaFile.Name}");
                }
                else if (!string.IsNullOrWhiteSpace(ImportManagerService.LastError))
                {
                    ShowStatus($"{ImportManagerService.LastError}");
                }
            }
        }

        /// <summary>
        /// 导入文件夹
        /// </summary>
        private async void ImportFolder()
        {
            // 使用 WPF 文件夹选择器
            string selectedPath = WpfFolderBrowserHelper.SelectFolder(
                title: "选择要导入的文件夹",
                owner: this
            );

            if (!string.IsNullOrEmpty(selectedPath))
            {
                ShowStatus("正在后台检查文件夹中的结构谱…");
                try
                {
                    await System.Threading.Tasks.Task.Run(() =>
                    {
                        var options = new System.IO.EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = System.IO.FileAttributes.ReparsePoint };
                        foreach (string source in System.IO.Directory.EnumerateFiles(selectedPath, "*.cscore", options))
                            try { Services.OnlineScores.StructuredScoreDocument.Read(source); }
                            catch (Services.OnlineScores.ScoreIntegrationException) { /* 导入管理器随后汇总失败；原件保留。 */ }
                    });
                }
                catch (Exception ex) { ShowStatus("文件夹结构谱检查失败：" + ex.Message); return; }
                var (folder, newFiles, existingFiles) = ImportManagerService.ImportFolder(selectedPath);
                
                if (folder != null)
                {
                    ReloadProjectsPreservingTreeState(); // 刷新项目树并保留展开状态
                    LoadSearchScopes(); // 刷新搜索范围
                    
                    // 清除缓存，确保使用最新的数据库数据
                    _originalManager?.ClearCache();
                    
                    //  清除图片LRU缓存
                    _imageProcessor?.ClearImageCache();
                    
                    //  清除投影缓存
                    _projectionManager?.ClearProjectionCache();
                    
                    //System.Diagnostics.Debug.WriteLine(" 文件夹导入完成，已清除所有缓存");
                    
                    ShowStatus($"已导入文件夹: {folder.Name} (新增 {newFiles.Count} 个文件)" +
                        (string.IsNullOrWhiteSpace(ImportManagerService.LastError) ? "" : "；" + ImportManagerService.LastError));
                }
                else if (!string.IsNullOrWhiteSpace(ImportManagerService.LastError))
                {
                    ShowStatus($"{ImportManagerService.LastError}");
                }
            }
        }

        /// <summary>
        /// 保存当前图片
        /// </summary>
        private void SaveCurrentImage()
        {
            if (_imageProcessor == null)
            {
                return;
            }

            var imageSaveManager = new ImageSaveManager(_imageProcessor);
            var saved = imageSaveManager.SaveEffectImage(_imagePath);
            if (!saved && !string.IsNullOrWhiteSpace(imageSaveManager.LastError))
            {
                ShowStatus($"{imageSaveManager.LastError}");
            }
        }

        /// <summary>
        /// 导入幻灯片项目
        /// </summary>
        private async System.Threading.Tasks.Task ImportSlideProjectsAsync()
        {
            try
            {
                if (!TryRequireSlidesFeature())
                {
                    return;
                }

                var slideImportManager = _mainWindowServices.GetRequired<SlideImportManager>();
                if (slideImportManager == null)
                {
                    ShowStatus("导入幻灯片失败: 导入服务不可用");
                    return;
                }

                int count = await slideImportManager.ImportProjectsAsync();

                if (count > 0)
                {
                    ReloadProjectsPreservingTreeState(); // 刷新项目树并保留展开状态
                    ShowStatus($"已导入 {count} 个幻灯片项目");
                }
                else if (!string.IsNullOrWhiteSpace(slideImportManager.LastError))
                {
                    ShowStatus($"{slideImportManager.LastError}");
                }
            }
            catch (Exception ex)
            {
                ShowStatus($"导入幻灯片失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 导出数据库
        /// </summary>
        private async System.Threading.Tasks.Task ExportDatabaseAsync()
        {
            try
            {
                LogImportExportInfo("[ExportDB-Begin] open save dialog");
                // 创建保存文件对话框
                var saveDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "导出数据库",
                    Filter = "数据库压缩包 (*.zip)|*.zip|所有文件 (*.*)|*.*",
                    FileName = $"pyimages_backup_{DateTime.Now:yyyyMMdd_HHmmss}.zip",
                    DefaultExt = ".zip"
                };

                if (saveDialog.ShowDialog() == true)
                {
                    LogImportExportInfo($"[ExportDB-Select] target={saveDialog.FileName}");
                    var migrationService = new Services.DatabaseMigrationService();
                    var result = await migrationService.ExportDatabaseAsync(saveDialog.FileName);
                    LogImportExportInfo($"[ExportDB-End] success={result?.Success}, title={result?.Title}");
                    ShowMigrationResult(result);
                }
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"导出数据库时发生错误：{ex.Message}", "错误", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                LogImportExportError($"[ExportDB-Fail] {ex}");
            }
        }

        /// <summary>
        /// 导入数据库
        /// </summary>
        private async System.Threading.Tasks.Task ImportDatabaseAsync()
        {
            try
            {
                LogImportExportInfo("[ImportDB-Begin] open file dialog");
                // 创建打开文件对话框
                var openDialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "导入数据库",
                    Filter = "数据库压缩包 (*.zip)|*.zip|数据库文件 (*.db)|*.db|所有文件 (*.*)|*.*",
                    DefaultExt = ".zip"
                };

                if (openDialog.ShowDialog() == true)
                {
                    LogImportExportInfo($"[ImportDB-Select] source={openDialog.FileName}");
                    // 选择导入模式
                    var confirmResult = System.Windows.MessageBox.Show(
                        "请选择导入模式：\n\n是：整库覆盖导入（会覆盖当前数据库）\n否：增量合并导入（保留本机数据，追加导入）\n取消：放弃导入",
                        "导入数据库",
                        System.Windows.MessageBoxButton.YesNoCancel,
                        System.Windows.MessageBoxImage.Warning);

                    if (confirmResult != System.Windows.MessageBoxResult.Cancel)
                    {
                        var importMode = confirmResult == System.Windows.MessageBoxResult.Yes
                            ? Services.DatabaseImportMode.Replace
                            : Services.DatabaseImportMode.IncrementalMerge;

                        LogImportExportInfo($"[ImportDB-Confirm] mode={importMode}");
                        var migrationService = new Services.DatabaseMigrationService();
                        var result = await migrationService.ImportDatabaseAsync(openDialog.FileName, importMode);
                        LogImportExportInfo($"[ImportDB-End] success={result?.Success}, requiresRestart={result?.RequiresRestart}");
                        ShowMigrationResult(result);

                        if (result.Success && result.RequiresRestart)
                        {
                            var restartResult = System.Windows.MessageBox.Show(
                                "检测到数据库已更新，是否立即重启应用以使更改生效？",
                                "需要重启",
                                System.Windows.MessageBoxButton.YesNo,
                                System.Windows.MessageBoxImage.Question);

                            if (restartResult == System.Windows.MessageBoxResult.Yes)
                            {
                                TryRestartApplication();
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"导入数据库时发生错误：{ex.Message}", "错误", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                LogImportExportError($"[ImportDB-Fail] {ex}");
            }
        }

        private Services.LyricsTransferService CreateLyricsTransferService()
        {
            return new Services.LyricsTransferService(_dbContext);
        }

        internal async System.Threading.Tasks.Task ExportLyricsSongPackageAsync(int songId)
        {
            if (!IsLyricsTransferFeatureEnabled)
            {
                ShowStatus("歌词导入导出功能已关闭");
                return;
            }

            try
            {
                LogImportExportInfo($"[ExportLyrSong-Begin] songId={songId}");
                var saveDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "导出歌曲歌词",
                    Filter = "歌词包 (*.zip)|*.zip|所有文件 (*.*)|*.*",
                    DefaultExt = ".zip",
                    FileName = $"song_{DateTime.Now:yyyyMMdd_HHmmss}.zip"
                };
                if (saveDialog.ShowDialog() != true)
                {
                    return;
                }

                LogImportExportInfo($"[ExportLyrSong-Select] target={saveDialog.FileName}");
                var service = CreateLyricsTransferService();
                var result = await service.ExportSongAsync(songId, saveDialog.FileName);
                LogImportExportInfo($"[ExportLyrSong-End] success={result?.Success}, msg={result?.Message}");
                ShowStatus(result.Success ? " 歌曲歌词导出成功" : $" {result.Message}");
            }
            catch (Exception ex)
            {
                LogImportExportError($"[ExportLyrSong-Fail] songId={songId}, err={ex}");
                ShowStatus($"导出歌曲歌词失败: {ex.Message}");
            }
        }

        internal async System.Threading.Tasks.Task ExportLyricsGroupPackageAsync(int groupId)
        {
            if (!IsLyricsTransferFeatureEnabled)
            {
                ShowStatus("歌词导入导出功能已关闭");
                return;
            }

            try
            {
                LogImportExportInfo($"[ExportLyrGroup-Begin] groupId={groupId}");
                string defaultBaseName = $"group_{DateTime.Now:yyyyMMdd_HHmmss}";
                try
                {
                    string groupName = _dbContext?.LyricsGroups
                        .Where(g => g.Id == groupId)
                        .Select(g => g.Name)
                        .FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(groupName))
                    {
                        defaultBaseName = SanitizeExportBaseName(groupName);
                    }
                }
                catch
                {
                    // 读取分组名失败时回退时间戳文件名
                }

                var saveDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "导出歌词分组",
                    Filter = "歌词包 (*.zip)|*.zip|所有文件 (*.*)|*.*",
                    DefaultExt = ".zip",
                    FileName = $"{defaultBaseName}.zip"
                };
                if (saveDialog.ShowDialog() != true)
                {
                    return;
                }

                LogImportExportInfo($"[ExportLyrGroup-Select] target={saveDialog.FileName}");
                var service = CreateLyricsTransferService();
                var result = await service.ExportGroupAsync(groupId, saveDialog.FileName);
                LogImportExportInfo($"[ExportLyrGroup-End] success={result?.Success}, msg={result?.Message}");
                ShowStatus(result.Success ? " 分组歌词导出成功" : $" {result.Message}");
            }
            catch (Exception ex)
            {
                LogImportExportError($"[ExportLyrGroup-Fail] groupId={groupId}, err={ex}");
                ShowStatus($"导出分组歌词失败: {ex.Message}");
            }
        }

        private static string SanitizeExportBaseName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
            {
                return $"group_{DateTime.Now:yyyyMMdd_HHmmss}";
            }

            string trimmed = rawName.Trim();
            var invalidChars = System.IO.Path.GetInvalidFileNameChars();
            var buffer = new System.Text.StringBuilder(trimmed.Length);
            foreach (char c in trimmed)
            {
                bool invalid = false;
                for (int i = 0; i < invalidChars.Length; i++)
                {
                    if (c == invalidChars[i])
                    {
                        invalid = true;
                        break;
                    }
                }

                buffer.Append(invalid ? '_' : c);
            }

            string sanitized = buffer.ToString().Trim().TrimEnd('.');
            return string.IsNullOrWhiteSpace(sanitized)
                ? $"group_{DateTime.Now:yyyyMMdd_HHmmss}"
                : sanitized;
        }

        internal async System.Threading.Tasks.Task ExportLyricsLibraryPackageAsync()
        {
            if (!IsLyricsTransferFeatureEnabled)
            {
                ShowStatus("歌词导入导出功能已关闭");
                return;
            }

            try
            {
                LogImportExportInfo("[ExportLyrLib-Begin]");
                var saveDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "导出歌词库",
                    Filter = "歌词包 (*.zip)|*.zip|所有文件 (*.*)|*.*",
                    DefaultExt = ".zip",
                    FileName = $"lyrics_library_{DateTime.Now:yyyyMMdd_HHmmss}.zip"
                };
                if (saveDialog.ShowDialog() != true)
                {
                    return;
                }

                LogImportExportInfo($"[ExportLyrLib-Select] target={saveDialog.FileName}");
                var service = CreateLyricsTransferService();
                var result = await service.ExportLibraryAsync(saveDialog.FileName);
                LogImportExportInfo($"[ExportLyrLib-End] success={result?.Success}, msg={result?.Message}");
                ShowStatus(result.Success ? " 歌词库导出成功" : $" {result.Message}");
            }
            catch (Exception ex)
            {
                LogImportExportError($"[ExportLyrLib-Fail] {ex}");
                ShowStatus($"导出歌词库失败: {ex.Message}");
            }
        }

        internal async System.Threading.Tasks.Task ImportLyricsPackageAsync()
        {
            if (!IsLyricsTransferFeatureEnabled)
            {
                ShowStatus("歌词导入导出功能已关闭");
                return;
            }

            try
            {
                LogImportExportInfo("[ImportLyr-Begin] open file dialog");
                var openDialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "导入歌词包",
                    Filter = "歌词包 (*.zip)|*.zip",
                    DefaultExt = ".zip"
                };
                if (openDialog.ShowDialog() != true)
                {
                    return;
                }

                var service = CreateLyricsTransferService();
                int conflictCount = await service.CountConflictsAsync(openDialog.FileName);
                Services.LyricsImportConflictStrategy strategy;
                if (conflictCount > 0)
                {
                    var selected = SelectLyricsImportStrategy();
                    if (!selected.HasValue)
                    {
                        return;
                    }

                    strategy = selected.Value;
                }
                else
                {
                    strategy = Services.LyricsImportConflictStrategy.Skip;
                    LogImportExportInfo("[ImportLyr-Precheck] no conflicts, strategy dialog skipped");
                }

                LogImportExportInfo($"[ImportLyr-Select] source={openDialog.FileName}, conflicts={conflictCount}, strategy={strategy}");
                var result = await service.ImportAsync(openDialog.FileName, strategy);
                if (result.Success)
                {
                    ReloadProjectsPreservingLyricsTreeState();
                }
                LogImportExportInfo($"[ImportLyr-End] success={result?.Success}, imported={result?.Imported}, overwritten={result?.Overwritten}, copied={result?.Copied}, skipped={result?.Skipped}, failed={result?.Failed}");
                ShowStatus(result.Success ? $" {result.Message}" : $" {result.Message}");
                System.Windows.MessageBox.Show(
                    result.Message,
                    result.Success ? "歌词导入结果" : "歌词导入失败",
                    System.Windows.MessageBoxButton.OK,
                    result.Success ? System.Windows.MessageBoxImage.Information : System.Windows.MessageBoxImage.Error);
            }
            catch (Exception ex)
            {
                LogImportExportError($"[ImportLyr-Fail] {ex}");
                ShowStatus($"导入歌词包失败: {ex.Message}");
            }
        }

        private Services.LyricsImportConflictStrategy? SelectLyricsImportStrategy()
        {
            var dialog = new Window
            {
                Title = "选择冲突策略",
                Width = 420,
                Height = 180,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.ToolWindow
            };

            Services.LyricsImportConflictStrategy? result = null;

            var grid = new Grid { Margin = new Thickness(16) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(16) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var tip = new TextBlock
            {
                Text = "检测到同名/同ID歌曲时，选择导入策略：",
                FontSize = 14,
                TextWrapping = TextWrapping.Wrap
            };
            Grid.SetRow(tip, 0);
            grid.Children.Add(tip);

            var panel = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            };
            var skip = new System.Windows.Controls.Button { Content = "跳过", Width = 96, Height = 34, Margin = new Thickness(0, 0, 8, 0) };
            var overwrite = new System.Windows.Controls.Button { Content = "覆盖", Width = 96, Height = 34, Margin = new Thickness(0, 0, 8, 0) };
            var copy = new System.Windows.Controls.Button { Content = "另存副本", Width = 96, Height = 34 };
            skip.Click += (_, __) => { result = Services.LyricsImportConflictStrategy.Skip; dialog.DialogResult = true; dialog.Close(); };
            overwrite.Click += (_, __) => { result = Services.LyricsImportConflictStrategy.Overwrite; dialog.DialogResult = true; dialog.Close(); };
            copy.Click += (_, __) => { result = Services.LyricsImportConflictStrategy.SaveAsCopy; dialog.DialogResult = true; dialog.Close(); };
            panel.Children.Add(skip);
            panel.Children.Add(overwrite);
            panel.Children.Add(copy);
            Grid.SetRow(panel, 2);
            grid.Children.Add(panel);

            dialog.Content = grid;
            dialog.ShowDialog();
            return result;
        }

        private void ShowMigrationResult(Services.DatabaseMigrationResult result)
        {
            if (result == null)
            {
                return;
            }

            var icon = result.Level switch
            {
                Services.DatabaseMigrationMessageLevel.Error => System.Windows.MessageBoxImage.Error,
                Services.DatabaseMigrationMessageLevel.Warning => System.Windows.MessageBoxImage.Warning,
                _ => System.Windows.MessageBoxImage.Information
            };

            System.Windows.MessageBox.Show(
                result.Message ?? string.Empty,
                string.IsNullOrWhiteSpace(result.Title) ? "提示" : result.Title,
                System.Windows.MessageBoxButton.OK,
                icon);
        }

        private void TryRestartApplication()
        {
            try
            {
                var exePath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
                if (string.IsNullOrWhiteSpace(exePath))
                {
                    System.Windows.MessageBox.Show("无法获取当前程序路径，请手动重启应用。", "重启失败", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                    return;
                }

                System.Diagnostics.Process.Start(exePath);
                System.Windows.Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"自动重启失败，请手动重启应用程序。\n\n错误：{ex.Message}", "重启失败", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
        }

        /// <summary>
        /// 显示 NDI 风格字号控制台（滑条步长 0.5）
        /// </summary>
        private void ShowFontSizeControlCenter()
        {
            try
            {
                var dialog = new FontSizeControlCenterWindow(
                    () => new FontSizeControlCenterWindow.State
                    {
                        FolderFontSize = _configManager.FolderFontSize,
                        FileFontSize = _configManager.FileFontSize,
                        FolderTagFontSize = _configManager.FolderTagFontSize,
                        TopMenuFontSize = _configManager.TopMenuFontSize,
                        EditorToolbarFontSize = _configManager.EditorToolbarFontSize
                    },
                    SetFolderFontSize,
                    SetFileFontSize,
                    SetFolderTagFontSize,
                    SetMenuFontSize,
                    SetEditorToolbarFontSize)
                {
                    Owner = this
                };

                dialog.ShowDialog();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($" 显示字号控制台异常: {ex}");
                System.Windows.MessageBox.Show(
                    $"打开字号控制台失败：{ex.Message}",
                    "字号控制台",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
            }
        }

        /// <summary>
        /// 显示自定义菜单字号下拉框（步长 0.5，支持鼠标滚动）
        /// </summary>
        private void ShowCustomMenuFontSizeComboBox()
        {
            try
            {
                // 创建对话框
                var dialog = new Window
                {
                    Title = "自定义菜单字号",
                    Width = 320,
                    Height = 180,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner,
                    Owner = this,
                    ResizeMode = ResizeMode.NoResize,
                    WindowStyle = WindowStyle.ToolWindow
                };

                var grid = new Grid { Margin = new Thickness(20) };
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(12) });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                // 提示文本
                var label = new TextBlock
                {
                    Text = "选择菜单字号（步长 0.5）：",
                    FontSize = 14
                };
                Grid.SetRow(label, 0);
                grid.Children.Add(label);

                // 下拉框（生成 12-40，步长 0.5）
                var comboBox = new System.Windows.Controls.ComboBox
                {
                    FontSize = 16,
                    Height = 36,
                    IsEditable = false
                };

                // 生成选项：12, 12.5, 13, 13.5, ..., 39.5, 40
                for (double size = 12.0; size <= 40.0; size += 0.5)
                {
                    comboBox.Items.Add(size);
                }

                // 设置当前值
                double currentSize = _configManager.TopMenuFontSize;
                if (comboBox.Items.Contains(currentSize))
                {
                    comboBox.SelectedItem = currentSize;
                }
                else
                {
                    // 如果当前值不在列表中，选择最接近的值
                    double closestSize = 18.0;
                    double minDiff = double.MaxValue;
                    foreach (double size in comboBox.Items)
                    {
                        double diff = Math.Abs(size - currentSize);
                        if (diff < minDiff)
                        {
                            minDiff = diff;
                            closestSize = size;
                        }
                    }
                    comboBox.SelectedItem = closestSize;
                }

                Grid.SetRow(comboBox, 2);
                grid.Children.Add(comboBox);

                // 按钮面板
                var buttonPanel = new StackPanel
                {
                    Orientation = System.Windows.Controls.Orientation.Horizontal,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Right
                };
                Grid.SetRow(buttonPanel, 4);

                var okButton = new System.Windows.Controls.Button
                {
                    Content = "确定",
                    Width = 80,
                    Height = 32,
                    Margin = new Thickness(0, 0, 10, 0),
                    IsDefault = true
                };
                okButton.Click += (s, e) =>
                {
                    if (comboBox.SelectedItem != null)
                    {
                        double size = (double)comboBox.SelectedItem;
                        SetMenuFontSize(size);
                        dialog.DialogResult = true;
                        dialog.Close();
                    }
                };
                buttonPanel.Children.Add(okButton);

                var cancelButton = new System.Windows.Controls.Button
                {
                    Content = "取消",
                    Width = 80,
                    Height = 32,
                    IsCancel = true
                };
                cancelButton.Click += (s, e) =>
                {
                    dialog.DialogResult = false;
                    dialog.Close();
                };
                buttonPanel.Children.Add(cancelButton);

                grid.Children.Add(buttonPanel);
                dialog.Content = grid;

                // 聚焦下拉框
                comboBox.Focus();

                dialog.ShowDialog();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($" 显示自定义字号下拉框异常: {ex}");
            }
        }

        #endregion
    }
}





