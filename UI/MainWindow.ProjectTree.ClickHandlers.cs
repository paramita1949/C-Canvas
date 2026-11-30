using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using ImageColorChanger.Database.Models;
using ImageColorChanger.Database.Models.Enums;

namespace ImageColorChanger.UI
{
    /// <summary>
    /// MainWindow 项目树：单击/双击处理
    /// </summary>
    public partial class MainWindow
    {
        private void ProjectTree_PreviewFolderDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount > 1 && TryGetTreeItemFromEvent(e, out var item) && item.Type == TreeItemType.Folder)
            {
                // 文件夹第一次松开已切换展开态；阻止 WPF 在双击第二次按下时再切换。
                // 图片/媒体双击仍交给原有显示和播放入口。
                e.Handled = true;
            }
        }

        private async void ProjectTree_MouseClick(object sender, MouseButtonEventArgs e)
        {
            if (!TryGetTreeItemFromEvent(e, out var selectedItem))
            {
                return;
            }

            if (selectedItem.Type == TreeItemType.Folder && e.ClickCount > 1)
            {
                e.Handled = true;
                return;
            }

            if (_isBibleMode && selectedItem.Type == TreeItemType.BibleChapter)
            {
                await HandleBibleNodeClickAsync(selectedItem);
                return;
            }

            if (selectedItem.Type == TreeItemType.Project || selectedItem.Type == TreeItemType.TextProject)
            {
                int projectId = selectedItem.Id;
                _ = LoadTextProjectAsync(projectId);
                return;
            }

            if (IsLyricsLibraryFeatureEnabled && selectedItem.Type == TreeItemType.LyricsSong)
            {
                await EnterLyricsModeFromSongAsync(selectedItem.Id);
                return;
            }

            if (IsLyricsLibraryFeatureEnabled && selectedItem.Type == TreeItemType.LyricsGroup)
            {
                selectedItem.IsExpanded = !selectedItem.IsExpanded;
                e.Handled = true;
                return;
            }

            if (selectedItem.Type == TreeItemType.Folder)
            {
                await HandleFolderNodeClickAsync(selectedItem, e);
            }
            else if (selectedItem.Type == TreeItemType.File && !string.IsNullOrEmpty(selectedItem.Path))
            {
                // 已选中的同一文件再次点击也收起标签，不能只依赖选中项变化。
                CollapseProjectSearchFolderTagsForFile(selectedItem);
                await HandleFileNodeClickAsync(selectedItem);
            }
        }

        private async Task HandleFolderNodeClickAsync(ProjectTreeItem selectedItem, MouseButtonEventArgs e)
        {
            if (selectedItem?.IsVirtualFolder == true)
            {
                // 点击 +/- 展开器时，避免再执行一次手动切换导致“展开后又折叠”。
                if (e?.OriginalSource is DependencyObject source &&
                    FindParent<ToggleButton>(source) != null)
                {
                    var treeViewItem = FindParent<TreeViewItem>(source);
                    if (treeViewItem != null)
                    {
                        selectedItem.IsExpanded = treeViewItem.IsExpanded;
                    }

                    e.Handled = true;
                    return;
                }

                selectedItem.IsExpanded = !selectedItem.IsExpanded;
                e.Handled = true;
                return;
            }

            // 分割模式下需要保持编辑态，允许继续从文件树选择图片填充区域。
            if (TextEditorPanel.Visibility == Visibility.Visible && !IsInSplitMode())
            {
                await AutoExitTextEditorIfNeededAsync();
            }

            CollapseOtherFolders(selectedItem);
            selectedItem.IsExpanded = !selectedItem.IsExpanded;

            var folderDecision = _projectTreeSelectionStateController?.EvaluateFolderSelection(
                selectedItem.Id,
                _currentImageId,
                !string.IsNullOrEmpty(_imagePath),
                _originalMode,
                SelectionColorEffectEnabled,
                _currentFolderId);

            if (folderDecision != null)
            {
                ApplyFolderSelectionDecision(selectedItem, folderDecision);
            }

            e.Handled = true;
        }

        private async Task HandleFileNodeClickAsync(ProjectTreeItem selectedItem)
        {
            // 歌词导航先完成保存/预读门禁，不能先应用目标文件夹的原图/变色状态。
            if (_isLyricsMode && selectedItem.FileType == FileType.Image)
            {
                await HandleImageFileSingleClickAsync(selectedItem, selectedItem.Id);
                return;
            }
            bool isEditingSlide = TextEditorPanel.Visibility == Visibility.Visible;
            bool keepEditorForSplitImage = isEditingSlide &&
                                           IsInSplitMode() &&
                                           selectedItem.FileType == FileType.Image;
            if (isEditingSlide && !keepEditorForSplitImage)
            {
                await AutoExitTextEditorIfNeededAsync();
            }

            int fileId = selectedItem.Id;
            var mediaFile = DatabaseManagerService.GetMediaFileById(fileId);
            if (mediaFile != null && mediaFile.FolderId.HasValue)
            {
                var fileDecision = _projectTreeSelectionStateController?.EvaluateFileSelection(
                    mediaFile.FolderId.Value,
                    _currentImageId,
                    _originalMode,
                    SelectionColorEffectEnabled,
                    _currentFolderId);

                if (fileDecision != null)
                {
                    ApplyFileSelectionDecision(fileDecision);
                }
            }

            if (!System.IO.File.Exists(selectedItem.Path))
            {
                ShowStatus($"文件不存在: {selectedItem.Name}");
                return;
            }

            switch (selectedItem.FileType)
            {
                case FileType.Image:
                    await HandleImageFileSingleClickAsync(selectedItem, fileId);
                    break;
                case FileType.Video:
                case FileType.Audio:
                    HandleMediaFileSingleClick(selectedItem, fileId);
                    break;
            }
        }

        private void ProjectTree_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            var clickTime = System.Diagnostics.Stopwatch.StartNew();

            if (!TryGetTreeItemFromEvent(e, out var selectedItem))
            {
                return;
            }

            if (selectedItem.Type != TreeItemType.File || string.IsNullOrEmpty(selectedItem.Path))
            {
                return;
            }

            if (!System.IO.File.Exists(selectedItem.Path))
            {
                ShowStatus($"文件不存在: {selectedItem.Name}");
                return;
            }

            switch (selectedItem.FileType)
            {
                case FileType.Video:
                case FileType.Audio:
                    HandleMediaFileDoubleClick(selectedItem);
                    break;
                case FileType.Image:
                    HandleImageFileDoubleClick(selectedItem, clickTime);
                    break;
            }
        }
    }
}


