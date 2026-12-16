using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using ImageColorChanger.Core;

namespace ImageColorChanger.UI
{
    /// <summary>
    /// MainWindow 的右键菜单处理部分
    /// </summary>
    public partial class MainWindow : Window
    {
        #region 右键菜单

        /// <summary>
        /// 导航栏分隔条拖动完成事件 - 保存宽度
        /// </summary>
        private void NavigationSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            if (NavigationPanelColumn != null)
            {
                double newWidth = NavigationPanelColumn.ActualWidth;
                _configManager.NavigationPanelWidth = newWidth;
                // System.Diagnostics.Debug.WriteLine($" 导航栏宽度已保存: {newWidth}");
            }
        }

        /// <summary>
        /// 圣经导航分隔条拖动完成事件 - 保存历史记录+按钮区域高度
        /// </summary>
        private void BibleNavigationSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            if (BibleHistoryAndButtonRow != null)
            {
                double newHeight = BibleHistoryAndButtonRow.ActualHeight;
                if (newHeight > 0)
                {
                    _configManager.BibleHistoryRowHeight = newHeight;
#if DEBUG
                    System.Diagnostics.Debug.WriteLine($" 圣经历史记录+按钮区域高度已保存: {newHeight}");
#endif
                }
            }
        }

        /// <summary>
        /// 右键菜单打开事件 - 如果没有图片则阻止显示
        /// </summary>
        private void CanvasContextMenu_Opened(object sender, RoutedEventArgs e)
        {
            // 如果没有加载图片，立即关闭菜单
            if (_imageProcessor.CurrentImage == null)
            {
                if (sender is ContextMenu menu)
                {
                    menu.IsOpen = false;
                }
            }
        }

        private void ImageScrollViewer_RightClick(object sender, MouseButtonEventArgs e)
        {
            bool hasCurrentPath = !string.IsNullOrWhiteSpace(_imagePath) &&
                                  (System.IO.File.Exists(_imagePath) || System.IO.Directory.Exists(_imagePath));

            // 如果没有加载图片，仅在存在当前媒体路径时显示“打开文件位置”菜单
            if (_imageProcessor.CurrentImage == null)
            {
                if (hasCurrentPath)
                {
                    var simpleMenu = ImageScrollViewer.ContextMenu ?? new ContextMenu();
                    simpleMenu.Style ??= (Style)FindResource("NoBorderContextMenuStyle");
                    simpleMenu.Items.Clear();

                    var openLocationItem = new MenuItem { Header = "打开文件位置" };
                    openLocationItem.Click += (s, args) => OpenCurrentMediaFileLocation();
                    simpleMenu.Items.Add(openLocationItem);

                    ImageScrollViewer.ContextMenu = simpleMenu;
                    simpleMenu.IsOpen = true;
                    e.Handled = true;
                    return;
                }

                e.Handled = true;
                
                // 确保菜单不会显示
                if (ImageScrollViewer.ContextMenu != null)
                {
                    ImageScrollViewer.ContextMenu.IsOpen = false;
                }
                return;
            }

            // 使用XAML中定义的ContextMenu
            var contextMenu = ImageScrollViewer.ContextMenu;
            if (contextMenu == null)
            {
                contextMenu = new ContextMenu();
                
                // 应用自定义样式
                contextMenu.Style = (Style)this.FindResource("NoBorderContextMenuStyle");
                
                ImageScrollViewer.ContextMenu = contextMenu;
            }
            
            // 清除除了"滚动速度"和"滚动函数"之外的所有菜单项
            var scrollSpeedMenu = contextMenu.Items.Cast<object>()
                .FirstOrDefault(item => item is MenuItem mi && mi.Header.ToString() == "滚动速度");
            var scrollEasingMenu = contextMenu.Items.Cast<object>()
                .FirstOrDefault(item => item is MenuItem mi && mi.Header.ToString() == "滚动函数");
            
            contextMenu.Items.Clear();
            
            // 歌词模式切换菜单（第一位）
            var lyricsMenuItem = new MenuItem 
            { 
                Header = _isLyricsMode ? "退出歌词" : "进入歌词",
                IsCheckable = false
            };
            if (!_isLyricsMode)
            {
                ApplyPremiumMenuItemState(lyricsMenuItem, Services.Licensing.PremiumFeature.Lyrics);
            }
            
            lyricsMenuItem.Click += (s, args) =>
            {
                if (_isLyricsMode)
                {
                    ExitLyricsMode();
                }
                else
                {
                    if (!TryRequirePremiumFeature(Services.Licensing.PremiumFeature.Lyrics))
                    {
                        return;
                    }

                    SetLyricsEntryByImage(_currentImageId);
                    EnterLyricsMode();
                }
            };
            contextMenu.Items.Add(lyricsMenuItem);
            var lyricsArchiveMenu = BuildImageLyricsArchiveMenu(_currentImageId);
            if (lyricsArchiveMenu != null) contextMenu.Items.Add(lyricsArchiveMenu);

            //  合成标记菜单（第二位）
            var compositeMarkMenuItem = new MenuItem 
            { 
                Header = "合成标记",
                IsCheckable = true,
                IsChecked = false // 默认未选中，异步加载真实状态
            };
            
            // 异步加载当前图片的合成标记状态
            _ = Task.Run(async () =>
            {
                try
                {
                    if (_keyframeManager != null && _currentImageId > 0)
                    {
                        var isEnabled = await _keyframeManager.GetCompositePlaybackEnabledAsync(_currentImageId);
                        Dispatcher.Invoke(() => compositeMarkMenuItem.IsChecked = isEnabled);
                    }
                }
                catch (TaskCanceledException)
                {
#if DEBUG
                    System.Diagnostics.Debug.WriteLine(" [合成标记] 状态读取被取消（非致命）");
#endif
                }
                catch (Exception ex)
                {
#if DEBUG
                    System.Diagnostics.Debug.WriteLine($" [合成标记] 状态读取异常: {ex.Message}");
#else
                    _ = ex;
#endif
                }
            });

            compositeMarkMenuItem.Click += async (s, args) =>
            {
                if (_keyframeManager != null && _currentImageId > 0)
                {
                    // MenuItem的IsChecked会在Click事件中自动切换，所以这里读取的是切换后的值
                    bool newState = compositeMarkMenuItem.IsChecked;
                    bool success = await _keyframeManager.SetCompositePlaybackEnabledAsync(_currentImageId, newState);
                    
                    if (success)
                    {
                        ShowStatus(newState 
                            ? " 已启用合成标记：录制完成后自动播放合成" 
                            : " 已关闭合成标记：录制完成后播放普通模式");
                        
                        // 立刻更新合成播放按钮颜色
                        SetCompositeButtonColor(newState);
                    }
                    else
                    {
                        // 如果保存失败，恢复原状态
                        compositeMarkMenuItem.IsChecked = !newState;
                        ShowStatus("更新合成标记失败");
                    }
                }
            };
            contextMenu.Items.Add(compositeMarkMenuItem);

            // 重新添加滚动速度菜单（无分隔线）
            if (scrollSpeedMenu != null)
            {
                contextMenu.Items.Add(scrollSpeedMenu);
                // 更新滚动速度菜单的选中状态
                if (_keyframeManager != null)
                {
                    foreach (var item in ((MenuItem)scrollSpeedMenu).Items)
                    {
                        if (item is MenuItem subMenu && subMenu.Tag != null)
                        {
                            if (double.TryParse(subMenu.Tag.ToString(), out double speed))
                            {
                                subMenu.IsChecked = Math.Abs(speed - _keyframeManager.ScrollDuration) < 0.01;
                            }
                        }
                    }
                }
            }
            
            // 重新添加滚动函数菜单（无分隔线）
            if (scrollEasingMenu != null)
            {
                contextMenu.Items.Add(scrollEasingMenu);
                // 更新滚动函数菜单的选中状态
                if (_keyframeManager != null)
                {
                    foreach (var item in ((MenuItem)scrollEasingMenu).Items)
                    {
                        if (item is MenuItem subMenu && subMenu.Tag != null)
                        {
                            string tag = subMenu.Tag.ToString();
                            if (tag == "Linear")
                            {
                                subMenu.IsChecked = _keyframeManager.IsLinearScrolling;
                            }
                            else
                            {
                                subMenu.IsChecked = !_keyframeManager.IsLinearScrolling && 
                                                    tag == _keyframeManager.ScrollEasingType;
                            }
                        }
                    }
                }
            }

            bool hasStructuredScore = _structuredScore != null && _structuredScoreAnchor == _imagePath;
            if (hasStructuredScore && !_structuredShowingImage)
            {
                contextMenu.Items.Add(BuildStructuredScoreTextColorMenu());
            }
            else
            {
                // 普通图片仍使用原来的像素变色菜单。
                var colorMenuItem = new MenuItem { Header = "变色颜色" };
                var menuTextColor = _currentTargetColor;

                // 从 ConfigManager 获取所有颜色预设
                var allPresets = _configManager.GetAllColorPresets();
            
                foreach (var preset in allPresets)
                {
                    var menuItem = new MenuItem
                    {
                        Header = preset.Name,
                        IsCheckable = true,
                        IsChecked = menuTextColor.Red == preset.R &&
                                   menuTextColor.Green == preset.G &&
                                   menuTextColor.Blue == preset.B
                    };
                
                    // 捕获当前预设到局部变量
                    var currentPreset = preset;
                
                    menuItem.Click += (s, args) =>
                    {
                        _currentTargetColor = currentPreset.ToSKColor();
                        _currentTargetColorName = currentPreset.Name; // 保存颜色名称
                        if (_isColorEffectEnabled)
                        {
                            // 如果颜色效果已启用，清除缓存并更新显示
                            _imageProcessor.ClearCache(); _imageProcessor.UpdateImage();
                        }
                        // 保存颜色设置
                        SaveSettings();
                        ShowStatus($"✨ 已切换颜色: {currentPreset.Name}");
                    };
                    colorMenuItem.Items.Add(menuItem);
                }

                // 添加分隔线
                colorMenuItem.Items.Add(new Separator());

                // 自定义颜色
                var customColorItem = new MenuItem { Header = "自定义颜色..." };
                customColorItem.Click += (s, args) => OpenColorPicker();
                colorMenuItem.Items.Add(customColorItem);
            
                // 保存当前颜色为预设
                if (_currentTargetColorName == "自定义")
                {
                    var savePresetItem = new MenuItem { Header = "保存当前颜色为预设..." };
                    savePresetItem.Click += (s, args) => SaveCurrentColorAsPreset();
                    colorMenuItem.Items.Add(savePresetItem);
                }

                contextMenu.Items.Add(colorMenuItem);
            }

            // 诗歌本图片仍是普通像素图；图片变色与保留的码谱配色必须同时可用。
            if (hasStructuredScore && _structuredShowingImage)
                contextMenu.Items.Add(BuildStructuredScoreTextColorMenu());

            // 图片背景色菜单
            var imageBackgroundMenuItem = new MenuItem { Header = "背景色" };
            string currentImageBackgroundColor = Core.ImageBackgroundColorCatalog.Normalize(_configManager?.ImageBackgroundColor);
            foreach (var preset in Core.ImageBackgroundColorCatalog.Presets)
            {
                var presetItem = new MenuItem
                {
                    Header = preset.Name,
                    IsCheckable = true,
                    IsChecked = preset.Hex == currentImageBackgroundColor,
                    Tag = preset.Hex
                };
                var currentPreset = preset;
                presetItem.Click += (s, args) =>
                {
                    ApplyImageBackgroundColor(currentPreset.Hex);
                    ShowStatus($"已设置图片背景色: {currentPreset.Name}");
                };
                imageBackgroundMenuItem.Items.Add(presetItem);
            }

            imageBackgroundMenuItem.Items.Add(new Separator());
            var customImageBackgroundItem = new MenuItem { Header = "自定义颜色..." };
            customImageBackgroundItem.Click += (s, args) => OpenImageBackgroundColorPicker();
            imageBackgroundMenuItem.Items.Add(customImageBackgroundItem);
            contextMenu.Items.Add(imageBackgroundMenuItem);

            // 原图模式显示切换菜单(仅在原图模式下显示)
            if (_originalMode)
            {
                contextMenu.Items.Add(new Separator());

                var displayModeMenuItem = new MenuItem { Header = "原图模式" };
                
                // 适中模式
                var fitItem = new MenuItem 
                { 
                    Header = "适中", 
                    IsCheckable = true,
                    IsChecked = _originalDisplayMode == OriginalDisplayMode.Fit
                };
                fitItem.Click += (s, args) =>
                {
                    SetOriginalDisplayMode(OriginalDisplayMode.Fit, persist: true);
                };
                displayModeMenuItem.Items.Add(fitItem);

                // 拉伸模式
                var stretchItem = new MenuItem 
                { 
                    Header = "拉伸", 
                    IsCheckable = true,
                    IsChecked = _originalDisplayMode == OriginalDisplayMode.Stretch
                };
                stretchItem.Click += (s, args) =>
                {
                    SetOriginalDisplayMode(OriginalDisplayMode.Stretch, persist: true);
                };
                displayModeMenuItem.Items.Add(stretchItem);

                // 置顶模式（直接百分比：原图模式 -> 置顶 -> 60/65/.../100）
                var fitTopItem = new MenuItem
                {
                    Header = "置顶"
                };

                foreach (int percent in new[] { 60, 65, 70, 75, 80, 85, 90, 95, 100 })
                {
                    var percentItem = new MenuItem
                    {
                        Header = $"{percent}%",
                        IsCheckable = true,
                        IsChecked = _originalDisplayMode == OriginalDisplayMode.FitTop && EffectiveOriginalTopScalePercent == percent
                    };
                    percentItem.Click += (s, args) =>
                    {
                        // 点百分比即代表启用置顶：先设置百分比，再切置顶并一次持久化。
                        SetOriginalTopScalePercent(percent, persist: false);
                        SetOriginalDisplayMode(OriginalDisplayMode.FitTop, persist: true);
                    };
                    fitTopItem.Items.Add(percentItem);
                }

                fitTopItem.Items.Add(new Separator());
                var actualScaleItem = new MenuItem
                {
                    Header = $"{GetCurrentOriginalTopActualScalePercent()}%  实际缩放的值",
                    IsEnabled = false
                };
                fitTopItem.Items.Add(actualScaleItem);

                displayModeMenuItem.Items.Add(fitTopItem);
                
                contextMenu.Items.Add(displayModeMenuItem);
            }

            if (hasCurrentPath)
            {
                contextMenu.Items.Add(new Separator());
                var openLocationItem = new MenuItem { Header = "打开文件位置" };
                openLocationItem.Click += (s, args) => OpenCurrentMediaFileLocation();
                contextMenu.Items.Add(openLocationItem);
            }

            // 显示菜单
            contextMenu.IsOpen = true;
        }

        private void VideoContainer_RightClick(object sender, MouseButtonEventArgs e)
        {
            string currentPath = GetCurrentMediaPathForLocation();
            bool hasCurrentPath = !string.IsNullOrWhiteSpace(currentPath) &&
                                  (System.IO.File.Exists(currentPath) || System.IO.Directory.Exists(currentPath));
            if (!hasCurrentPath)
            {
                e.Handled = true;
                return;
            }

            if (sender is not FrameworkElement host)
            {
                return;
            }

            var menu = new ContextMenu
            {
                Style = (Style)FindResource("NoBorderContextMenuStyle"),
                PlacementTarget = host
            };
            var openLocationItem = new MenuItem { Header = "打开文件位置" };
            openLocationItem.Click += (s, args) => OpenCurrentMediaFileLocation();
            menu.Items.Add(openLocationItem);
            menu.IsOpen = true;
            e.Handled = true;
        }

        private void OpenCurrentMediaFileLocation()
        {
            string currentPath = GetCurrentMediaPathForLocation();
            _ = TryOpenFileLocation(currentPath, "当前未关联文件路径", "当前文件不存在");
        }

        private string GetCurrentMediaPathForLocation()
        {
            if (VideoContainer?.Visibility == Visibility.Visible &&
                !string.IsNullOrWhiteSpace(_videoPlayerManager?.CurrentMediaPath))
            {
                return _videoPlayerManager.CurrentMediaPath;
            }

            return _imagePath;
        }

        #endregion
    }
}




