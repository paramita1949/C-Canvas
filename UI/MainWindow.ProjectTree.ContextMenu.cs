using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System;
using System.Linq;
using System.Threading.Tasks;
using ImageColorChanger.Database.Models;
using ImageColorChanger.Database.Models.Enums;
using ImageColorChanger.UI.Modules;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace ImageColorChanger.UI
{
    /// <summary>
    /// MainWindow 项目树：右键菜单构建
    /// </summary>
    public partial class MainWindow
    {
        private void ProjectTree_RightClick(object sender, MouseButtonEventArgs e)
        {
            // 获取右键点击的项目
            if (e.OriginalSource is FrameworkElement element)
            {
                var treeViewItem = FindParent<TreeViewItem>(element);

                // 如果点击在空白区域（没有TreeViewItem），只在幻灯片项目模式显示新建项目菜单
                if (treeViewItem == null)
                {
                    TryShowRootBlankAreaContextMenu(sender as UIElement, e);
                    return;
                }

                if (!TryGetTreeItemFromEvent(e, out var item))
                {
                    return;
                }

                var contextMenu = CreateNoBorderContextMenu();
                if (item.Type is TreeItemType.Project or TreeItemType.TextProject)
                    Services.Automation.CanvasMcpUiActionService.SetRequiredFeatures(contextMenu, Services.Licensing.PremiumFeature.Slides);
                if (item.Type is TreeItemType.LyricsSong or TreeItemType.LyricsGroup or TreeItemType.LyricsRoot)
                    Services.Automation.CanvasMcpUiActionService.SetRequiredFeatures(contextMenu, Services.Licensing.PremiumFeature.Lyrics);

                switch (item.Type)
                {
                    case TreeItemType.Folder:
                        if (!BuildFolderContextMenu(contextMenu, item))
                        {
                            return;
                        }
                        break;
                    case TreeItemType.File:
                        BuildFileContextMenu(contextMenu, item);
                        break;
                    case TreeItemType.Project:
                    case TreeItemType.TextProject:
                        BuildTextProjectContextMenu(contextMenu, item);
                        break;
                    case TreeItemType.LyricsRoot:
                        if (!IsLyricsLibraryFeatureEnabled)
                        {
                            return;
                        }
                        BuildLyricsRootContextMenu(contextMenu);
                        break;
                    case TreeItemType.LyricsGroup:
                        if (!IsLyricsLibraryFeatureEnabled)
                        {
                            return;
                        }
                        BuildLyricsGroupContextMenu(contextMenu, item);
                        break;
                    case TreeItemType.LyricsSong:
                        if (!IsLyricsLibraryFeatureEnabled)
                        {
                            return;
                        }
                        BuildLyricsSongContextMenu(contextMenu, item);
                        break;
                    default:
                        return;
                }

                contextMenu.IsOpen = true;
            }
        }

        private ContextMenu CreateNoBorderContextMenu()
        {
            var contextMenu = new ContextMenu
            {
                Style = (Style)FindResource("NoBorderContextMenuStyle")
            };
            return contextMenu;
        }

        private void TryShowRootBlankAreaContextMenu(UIElement placementTarget, MouseButtonEventArgs e)
        {
            if (_currentViewMode == NavigationViewMode.Files)
            {
                var selected = (placementTarget as System.Windows.Controls.TreeView)?.SelectedItem as ProjectTreeItem;
                var filesMenu = BuildFilesBlankAreaContextMenu(selected);
                if (filesMenu.Items.Count == 0) return;
                filesMenu.PlacementTarget = placementTarget;
                filesMenu.IsOpen = true;
                e.Handled = true;
                return;
            }

            if (_currentViewMode != NavigationViewMode.Projects)
            {
                return;
            }

            var contextMenu = CreateNoBorderContextMenu();
            contextMenu.MinWidth = 176;
            contextMenu.FontSize = 14;

            var newProjectItem = CreateIconMenuItem("新建项目", "IconLucidePlus", async () =>
            {
                string projectName = await GenerateDefaultProjectNameAsync();
                await CreateTextProjectAsync(projectName);
            });
            ApplyPremiumMenuItemState(newProjectItem, Services.Licensing.PremiumFeature.Slides);
            contextMenu.Items.Add(newProjectItem);
            contextMenu.Items.Add(new Separator());

            var exportAllItem = CreateIconMenuItem("导出全项目", "IconLucideUpload", async () => await ExportAllProjectsAsync());
            ApplyPremiumMenuItemState(exportAllItem, Services.Licensing.PremiumFeature.Slides);
            contextMenu.Items.Add(exportAllItem);
            contextMenu.Items.Add(new Separator());

            var importSlideProjectItem = CreateIconMenuItem("导入幻灯片", "IconLucideDownload", async () => await ImportSlideProjectsAsync());
            ApplyPremiumMenuItemState(importSlideProjectItem, Services.Licensing.PremiumFeature.Slides);
            contextMenu.Items.Add(importSlideProjectItem);

            contextMenu.IsOpen = true;
            contextMenu.PlacementTarget = placementTarget;
            e.Handled = true;
        }

        private ContextMenu BuildFilesBlankAreaContextMenu(ProjectTreeItem selected)
        {
            var menu = CreateNoBorderContextMenu();
            menu.MinWidth = 176; menu.FontSize = 14;
            if (IsLyricsLibraryFeatureEnabled)
            {
                var library = CreateIconMenuItem("新建歌词库", "IconLucideBookPlus", () => CreateLyricsLibrary());
                ApplyPremiumMenuItemState(library, Services.Licensing.PremiumFeature.Lyrics);
                menu.Items.Add(library);
            }
            BuildStructuredScoreFolderMenu(menu, ResolveStructuredScoreCreationFolder(selected));
            return menu;
        }

        private bool BuildFolderContextMenu(ContextMenu contextMenu, ProjectTreeItem item)
        {
            contextMenu.MinWidth = 176;
            contextMenu.FontSize = 14;

            if (item?.IsVirtualFolder == true)
            {
                BuildVirtualFolderContextMenu(contextMenu, item);
                return true;
            }

            var folderMenuState = _projectTreeFolderMenuStateController?.GetState(item.Id);
            if (folderMenuState == null)
            {
                return false;
            }

            BuildFolderOriginalAndColorMenus(contextMenu, item, folderMenuState);
            BuildFolderPlayModeMenu(contextMenu, item, folderMenuState);
            BuildFolderSortAndActionMenus(contextMenu, item, folderMenuState);
            BuildStructuredScoreFolderMenu(contextMenu, item);

            return true;
        }

        private void BuildStructuredScoreFolderMenu(ContextMenu contextMenu, ProjectTreeItem item)
        {
            if (item == null || item.IsOnlineScoreLibraryRoot || item.Type != TreeItemType.Folder ||
                !System.IO.Directory.Exists(item.Path) || ResolveRootFolderId(item) <= 0) return;
            var create = CreateIconMenuItem("创建码谱", "IconLucideMusic", () => NewStructuredScore(item));
            if (contextMenu.Items.Count > 0 && contextMenu.Items[contextMenu.Items.Count - 1] is not Separator)
                contextMenu.Items.Add(new Separator());
            contextMenu.Items.Add(create);
        }

        private ProjectTreeItem ResolveStructuredScoreCreationFolder(ProjectTreeItem item)
        {
            bool LocalFolder(ProjectTreeItem candidate) => candidate?.Type == TreeItemType.Folder &&
                !candidate.IsOnlineScoreLibraryRoot && System.IO.Directory.Exists(candidate.Path) && ResolveRootFolderId(candidate) > 0;
            if (item?.Type == TreeItemType.Folder) return LocalFolder(item) ? item : null;
            if (_projectTreeItems == null) return null;
            var roots = _projectTreeItems.Where(LocalFolder).ToArray();
            if (item?.Type == TreeItemType.File)
            {
                if (string.IsNullOrWhiteSpace(item.Path)) return null;
                string directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(item.Path));
                bool ContainsDirectory(ProjectTreeItem candidate)
                {
                    string candidatePath = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(candidate.Path));
                    return string.Equals(directory, candidatePath, StringComparison.OrdinalIgnoreCase) ||
                        directory.StartsWith(candidatePath + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
                }
                // 普通文件树节点没有RootFolderId，按真实路径查所属已导入文件夹，不能依赖当前选中项。
                var root = item.RootFolderId.HasValue
                    ? roots.FirstOrDefault(f => ResolveRootFolderId(f) == item.RootFolderId)
                    : roots.Where(ContainsDirectory).OrderByDescending(f => f.Path.Length).FirstOrDefault();
                if (root == null) return null;
                string rootPath = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(root.Path));
                if (!System.IO.Directory.Exists(directory) ||
                    (!string.Equals(directory, rootPath, StringComparison.OrdinalIgnoreCase) &&
                     !directory.StartsWith(rootPath + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))) return null;
                if (string.Equals(directory, rootPath, StringComparison.OrdinalIgnoreCase)) return root;
                return new ProjectTreeItem { Type = TreeItemType.Folder, IsVirtualFolder = true,
                    RootFolderId = ResolveRootFolderId(root), Path = directory, Name = System.IO.Path.GetFileName(directory) };
            }
            if (item != null) return null;
            var expanded = roots.Where(f => f.IsExpanded).ToArray();
            var active = expanded.FirstOrDefault(f => ResolveRootFolderId(f) == _currentFolderId);
            return active ?? (expanded.Length == 1 ? expanded[0] : null);
        }

        private void BuildFolderOriginalAndColorMenus(ContextMenu contextMenu, ProjectTreeItem item, ProjectTreeFolderMenuState folderMenuState)
        {
            if (!folderMenuState.HasImages)
            {
                return;
            }

            if (folderMenuState.HasFolderOriginalMark)
            {
                contextMenu.Items.Add(CreateIconMenuItem("取消原图", "IconLucideUndo2", () => UnmarkOriginalFolder(item)));
            }
            else
            {
                var originalMode = CreateIconSubMenuItem("原图模式", "IconLucideImage");
                originalMode.Items.Add(CreateIconMenuItem("循环模式", "IconLucideRepeat",
                    () => MarkFolderAsOriginal(item, MarkType.Loop)));
                originalMode.Items.Add(CreateIconMenuItem("顺序模式", "IconLucideAlignStartVertical",
                    () => MarkFolderAsOriginal(item, MarkType.Sequence)));
                contextMenu.Items.Add(originalMode);
            }

            contextMenu.Items.Add(new Separator());

            if (folderMenuState.HasColorEffectMark)
            {
                var unmarkColorItem = CreateIconMenuItem("取消变色标记", "IconLucideRotateCcw", () => UnmarkFolderColorEffect(item));
                contextMenu.Items.Add(unmarkColorItem);
            }
            else
            {
                var markColorItem = CreateIconMenuItem("标记为变色", "IconLucideWand2", () => MarkFolderColorEffect(item));
                contextMenu.Items.Add(markColorItem);
            }

            contextMenu.Items.Add(new Separator());
        }

        private void BuildFolderPlayModeMenu(ContextMenu contextMenu, ProjectTreeItem item, ProjectTreeFolderMenuState folderMenuState)
        {
            if (!folderMenuState.HasVideoOrAudio)
            {
                return;
            }

            var currentPlayMode = folderMenuState.CurrentPlayMode;
            var playModeMenuItem = CreateIconSubMenuItem("播放模式", "IconLucidePlay");

            var sequentialItem = new MenuItem
            {
                Header = "顺序",
                IsCheckable = true,
                IsChecked = currentPlayMode == "sequential"
            };
            sequentialItem.Click += (s, args) => SetFolderPlayMode(item, "sequential");
            playModeMenuItem.Items.Add(sequentialItem);

            var randomItem = new MenuItem
            {
                Header = "随机",
                IsCheckable = true,
                IsChecked = currentPlayMode == "random"
            };
            randomItem.Click += (s, args) => SetFolderPlayMode(item, "random");
            playModeMenuItem.Items.Add(randomItem);

            var loopAllItem = new MenuItem
            {
                Header = "循环",
                IsCheckable = true,
                IsChecked = currentPlayMode == "loop_all"
            };
            loopAllItem.Click += (s, args) => SetFolderPlayMode(item, "loop_all");
            playModeMenuItem.Items.Add(loopAllItem);

            var loopOneItem = new MenuItem
            {
                Header = "单曲",
                IsCheckable = true,
                IsChecked = currentPlayMode == "loop_one"
            };
            loopOneItem.Click += (s, args) => SetFolderPlayMode(item, "loop_one");
            playModeMenuItem.Items.Add(loopOneItem);

            contextMenu.Items.Add(playModeMenuItem);
            contextMenu.Items.Add(new Separator());
        }

        private void BuildFolderSortAndActionMenus(ContextMenu contextMenu, ProjectTreeItem item, ProjectTreeFolderMenuState folderMenuState)
        {
            if (folderMenuState.IsManualSort)
            {
                var resetSortItem = CreateIconMenuItem("重置排序", "IconLucideUndo2", () => ResetFolderSort(item));
                contextMenu.Items.Add(resetSortItem);
                contextMenu.Items.Add(new Separator());
            }

            var highlightColorItem = CreateIconMenuItem("标记高亮色", "IconLucidePalette", () => SetFolderHighlightColor(item));
            contextMenu.Items.Add(highlightColorItem);

            if (folderMenuState.HasHighlightColor)
            {
                var clearHighlightColorItem = CreateIconMenuItem("取消高亮色", "IconLucideRotateCcw", () => ClearFolderHighlightColor(item));
                contextMenu.Items.Add(clearHighlightColorItem);
            }

            contextMenu.Items.Add(new Separator());

            var deleteItem = CreateIconMenuItem("删除文件夹", "IconLucideX", () => DeleteFolder(item));
            contextMenu.Items.Add(deleteItem);

            var syncItem = CreateIconMenuItem("同步文件夹", "IconLucideRefreshCw", () => SyncFolder(item));
            contextMenu.Items.Add(syncItem);

            AppendFolderHierarchyModeMenu(contextMenu, item);
        }

        private void BuildVirtualFolderContextMenu(ContextMenu contextMenu, ProjectTreeItem item)
        {
            AppendFolderHierarchyModeMenu(contextMenu, item);

            if (contextMenu.Items.Count > 0)
            {
                contextMenu.Items.Add(new Separator());
            }

            var toggleExpandItem = CreateIconMenuItem(
                item.IsExpanded ? "折叠子目录" : "展开子目录",
                "IconLucideFolderOpen",
                () => item.IsExpanded = !item.IsExpanded);
            contextMenu.Items.Add(toggleExpandItem);
            BuildStructuredScoreFolderMenu(contextMenu, item);
        }

        private void AppendFolderHierarchyModeMenu(ContextMenu contextMenu, ProjectTreeItem item)
        {
            int rootFolderId = ResolveRootFolderId(item);
            if (rootFolderId <= 0)
            {
                return;
            }

            var rootFolderItem = _projectTreeItems.FirstOrDefault(i =>
                i.Type == TreeItemType.Folder &&
                !i.IsVirtualFolder &&
                i.Id == rootFolderId);

            bool hierarchyEnabled = IsFolderHierarchyEnabled(rootFolderId);
            bool hasNestedFolders = rootFolderItem?.HasNestedFolders == true;
            if (!hasNestedFolders && !hierarchyEnabled)
            {
                return;
            }

            contextMenu.Items.Add(new Separator());

            var hierarchyMenu = CreateIconSubMenuItem("目录层级", "IconLucideFolderOpen");
            var singleLevelItem = new MenuItem
            {
                Header = "单级显示",
                IsCheckable = true,
                IsChecked = !hierarchyEnabled
            };
            singleLevelItem.Click += (s, args) => SetFolderHierarchyMode(item, false);
            hierarchyMenu.Items.Add(singleLevelItem);

            var multiLevelItem = new MenuItem
            {
                Header = "多级显示",
                IsCheckable = true,
                IsChecked = hierarchyEnabled
            };
            multiLevelItem.Click += (s, args) => SetFolderHierarchyMode(item, true);
            hierarchyMenu.Items.Add(multiLevelItem);
            contextMenu.Items.Add(hierarchyMenu);
        }

        private void BuildFileContextMenu(ContextMenu contextMenu, ProjectTreeItem item)
        {
            contextMenu.MinWidth = 176;
            contextMenu.FontSize = 14;

            var createSplitMenuItem = CreateIconMenuItem("创建分割图", "IconLucideLayoutGrid", async () =>
            {
                if (!TryRequirePremiumFeature(Services.Licensing.PremiumFeature.SplitImage))
                {
                    return;
                }

                await CreateSplitSlideInPraiseProjectFromFile(item.Id);
            });
            ApplyPremiumMenuItemState(createSplitMenuItem, Services.Licensing.PremiumFeature.SplitImage);
            contextMenu.Items.Add(createSplitMenuItem);

            var addToSlideMenuItem = CreateIconMenuItem("添加到幻灯片", "IconLucideFileText", async () =>
            {
                await AddSingleSlideToPraiseProjectFromFile(item.Id);
            });
            ApplyPremiumMenuItemState(addToSlideMenuItem, Services.Licensing.PremiumFeature.Slides);
            contextMenu.Items.Add(addToSlideMenuItem);

            contextMenu.Items.Add(new Separator());

            if (item.FileType == FileType.Image)
            {
                contextMenu.Items.Add(CreateIconMenuItem("移动到…", "IconLucideFolderOpen", async () => await MoveImageToFolder(item)));
                contextMenu.Items.Add(CreateIconMenuItem("重命名…", "IconLucidePencil", async () => await RenameImageFile(item)));
                contextMenu.Items.Add(new Separator());
            }

            var deleteItem = CreateIconMenuItem("删除文件", "IconLucideX", () => DeleteFile(item));
            contextMenu.Items.Add(deleteItem);
            BuildStructuredScoreFolderMenu(contextMenu, ResolveStructuredScoreCreationFolder(item));
        }

        private void BuildTextProjectContextMenu(ContextMenu contextMenu, ProjectTreeItem item)
        {
            contextMenu.MinWidth = 188;
            contextMenu.FontSize = 14;

            var aiAnalyzeItem = CreateAsyncIconMenuItem("AI解读", "IconLucideSparkles", () => AnalyzeTextProjectWithAiAsync(item, startAsr: false));
            ApplyPremiumMenuItemState(aiAnalyzeItem, Services.Licensing.PremiumFeature.AiPanel);
            contextMenu.Items.Add(aiAnalyzeItem);
            contextMenu.Items.Add(new Separator());

            var renameItem = CreateIconMenuItem("重命名", "IconLucidePencil", () => RenameTextProjectAsync(item));
            var deleteItem = CreateIconMenuItem("删除", "IconLucideX", async () => await DeleteTextProjectAsync(item));
            var copyItem = CreateIconMenuItem("复制", "IconLucideCopy2", async () => await CopyTextProjectAsync(item));
            var exportItem = CreateIconMenuItem("导出", "IconLucideUpload", async () => await ExportTextProjectAsync(item));

            ApplyPremiumMenuItemState(renameItem, Services.Licensing.PremiumFeature.Slides);
            ApplyPremiumMenuItemState(deleteItem, Services.Licensing.PremiumFeature.Slides);
            ApplyPremiumMenuItemState(copyItem, Services.Licensing.PremiumFeature.Slides);
            ApplyPremiumMenuItemState(exportItem, Services.Licensing.PremiumFeature.Slides);

            contextMenu.Items.Add(renameItem);
            contextMenu.Items.Add(deleteItem);
            contextMenu.Items.Add(copyItem);
            contextMenu.Items.Add(exportItem);
        }

        private MenuItem CreateIconSubMenuItem(string text, string iconResourceKey)
        {
            var header = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var icon = new Path
            {
                Data = TryFindResource(iconResourceKey) as Geometry,
                Width = 14,
                Height = 14,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Stretch = Stretch.Uniform,
                Fill = Brushes.Transparent
            };
            if (TryFindResource("LucideIconPathStyle") is Style iconStyle)
            {
                icon.Style = iconStyle;
            }

            var label = new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center
            };

            header.Children.Add(icon);
            header.Children.Add(label);

            return new MenuItem { Header = header };
        }

        private MenuItem CreateIconMenuItem(string text, string iconResourceKey, Action onClick)
        {
            var header = new StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center
            };

            var icon = new Path
            {
                Data = TryFindResource(iconResourceKey) as Geometry,
                Width = 14,
                Height = 14,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Stretch = Stretch.Uniform,
                Fill = Brushes.Transparent
            };
            if (TryFindResource("LucideIconPathStyle") is Style iconStyle)
            {
                icon.Style = iconStyle;
            }

            var label = new TextBlock
            {
                Text = text,
                VerticalAlignment = VerticalAlignment.Center
            };

            header.Children.Add(icon);
            header.Children.Add(label);

            var item = new MenuItem { Header = header };
            item.Click += (_, _) => onClick?.Invoke();
            return item;
        }

        private MenuItem CreateAsyncIconMenuItem(string text, string iconResourceKey, Func<Task> onClick)
        {
            var item = CreateIconMenuItem(text, iconResourceKey, null);
            item.Click += async (_, _) =>
            {
                try
                {
                    if (onClick != null)
                    {
                        await onClick();
                    }
                }
                catch (Exception ex)
                {
                    ShowStatus($"AI解读失败：{ex.Message}");
                    System.Diagnostics.Debug.WriteLine($"[ProjectTree] 异步菜单执行异常：{ex}");
                }
            };
            return item;
        }

    }
}


