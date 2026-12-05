using System;
using System.Windows;
using System.Windows.Input;
using ImageColorChanger.Core;
using ImageColorChanger.Database.Models.Enums;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        #region 图片缩放功能

        private void ImageScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_scoreCanvas?.TryHandleWheel(e) == true) return;
            if (ImageDisplay.Source == null) return;

            // Ctrl+滚轮 = 缩放
            if (Keyboard.Modifiers == ModifierKeys.Control)
            {
                ChangeZoomFromMouseWheel(e);
            }
        }

        private void ImageZoomWheelHint_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            ChangeZoomFromMouseWheel(e);
        }

        private void ChangeZoomFromMouseWheel(MouseWheelEventArgs e)
        {
            if (!CanChangeImageZoom())
                return;

            e.Handled = true;
            ChangeZoomByStep(e.Delta / 120.0 * ZoomStep);
        }

        private void BtnImageZoomOut_Click(object sender, RoutedEventArgs e)
        {
            ChangeZoomByStep(-ZoomStep);
        }

        private void BtnImageZoomIn_Click(object sender, RoutedEventArgs e)
        {
            ChangeZoomByStep(ZoomStep);
        }

        private void ChangeZoomByStep(double delta)
        {
            if (!CanChangeImageZoom())
                return;

            double newZoom = Math.Max(MinZoom, Math.Min(MaxZoom, _currentZoom + delta));

            // 正常模式由 ImageProcessor 重新渲染，原图模式由 UI 变换缩放。
            if (_imageProcessor != null && !_originalMode)
            {
                _currentZoom = newZoom;
                _imageProcessor.ZoomRatio = newZoom;

                if (_projectionManager?.IsProjecting == true)
                {
                    _projectionManager.UpdateProjectionImage(
                        _imageProcessor.CurrentImage,
                        _isColorEffectEnabled,
                        newZoom,
                        _originalMode,
                        _originalDisplayMode,
                        EffectiveOriginalTopScalePercent);
                }
            }
            else
            {
                SetZoom(newZoom);
            }
        }

        private void UpdateImageZoomControlsVisibility()
        {
            if (ImageZoomControlsPanel != null)
            {
                ImageZoomControlsPanel.Visibility = CanChangeImageZoom()
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        private bool CanChangeImageZoom()
        {
            if (ImageDisplay == null || ImageScrollViewer == null)
                return false;

            return ImageDisplay.Source != null &&
                   ImageScrollViewer.Visibility == Visibility.Visible &&
                   VideoContainer?.IsVisible != true;
        }

        private void ImageZoomSurface_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            UpdateImageZoomControlsVisibility();
        }

        private void ResetZoom()
        {
            if (ImageDisplay.Source == null) return;
            
            _currentZoom = 1.0;
            
            if (!_originalMode)
            {
                // 正常模式：使用ImageProcessor的渲染缩放
                _imageProcessor?.ResetZoom();
                _imageProcessor?.UpdateImage();
                
                // 更新投影屏幕
                if (_projectionManager?.IsProjecting == true)
                {
                    _projectionManager.UpdateProjectionImage(
                        _imageProcessor.CurrentImage,
                        _isColorEffectEnabled,
                        1.0,
                        _originalMode,
                        _originalDisplayMode,
                        EffectiveOriginalTopScalePercent
                    );
                }
            }
            else
            {
                // 原图模式：重置UI层ScaleTransform
                SetZoom(1.0);
            }
            
            // 滚动到顶部
            ImageScrollViewer.ScrollToHorizontalOffset(0);
            ImageScrollViewer.ScrollToVerticalOffset(0);
        }

        private void FitImageToView()
        {
            if (ImageDisplay.Source == null) return;
            
            // 使用ImageProcessor的FitToView方法
            _imageProcessor?.FitToView();
        }

        private void ImageScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (ShouldUseOriginalTopAlignedZoomLayout())
            {
                ApplyOriginalZoomTopCenterLayout();
            }

            if (ImageDisplay.Source != null && _currentZoom <= 1.0)
            {
                FitImageToView();
            }
            
            // 更新关键帧预览线和指示块
            _keyframeManager?.UpdatePreviewLines();
        }

        private void SetZoom(double zoom)
        {
            _currentZoom = Math.Max(MinZoom, Math.Min(MaxZoom, zoom));
            
            ImageScaleTransform.ScaleX = _currentZoom;
            ImageScaleTransform.ScaleY = _currentZoom;

            if (_originalMode)
            {
                ApplyOriginalZoomTopCenterLayout();

                // 原图模式下，滚轮缩放值实时持久化。
                if (_configManager != null && !_structuredScoreForcedOriginal)
                {
                    _originalModeZoomRatio = _currentZoom;
                    _configManager.OriginalModeZoomRatio = _currentZoom;
                }

                // 原图模式缩放也要实时同步到投影窗口。
                if (!_isSwitchingImageLyrics && _projectionManager?.IsProjecting == true && _imageProcessor?.CurrentImage != null)
                {
                    _projectionManager.UpdateProjectionImage(
                        _imageProcessor.CurrentImage,
                        _isColorEffectEnabled,
                        _currentZoom,
                        _originalMode,
                        _originalDisplayMode,
                        EffectiveOriginalTopScalePercent);
                }
            }
        }

        private void ResetNormalImageZoomState()
        {
            _currentZoom = 1.0;

            if (_imageProcessor != null)
            {
                _imageProcessor.ZoomRatio = 1.0;
            }

            ImageScaleTransform.ScaleX = 1.0;
            ImageScaleTransform.ScaleY = 1.0;

            if (_isDragging)
            {
                _isDragging = false;
                ImageDisplay.Cursor = System.Windows.Input.Cursors.Hand;
                ImageDisplay.ReleaseMouseCapture();
            }
        }

        private int GetCurrentOriginalTopActualScalePercent()
        {
            int rounded = (int)Math.Round(_currentZoom * 100.0);
            return Math.Max(1, rounded);
        }

        private bool ShouldUseOriginalTopAlignedZoomLayout()
        {
            return _originalMode &&
                   (UsesStructuredScoreOriginalMode(_imageProcessor?.CurrentStructuredScore) ||
                    (_originalDisplayMode == OriginalDisplayMode.FitTop && Math.Abs(_currentZoom - 1.0) > 0.001));
        }

        /// <summary>
        /// 原图模式缩放时采用“居中置顶”布局，避免底部内容被挤到屏幕下方。
        /// </summary>
        private void ApplyOriginalZoomTopCenterLayout()
        {
            if (ImageDisplay.Source == null)
                return;

            if (ShouldUseOriginalTopAlignedZoomLayout())
            {
                ImageDisplay.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
                ImageDisplay.VerticalAlignment = System.Windows.VerticalAlignment.Top;

                if (UsesStructuredScoreOriginalMode(_imageProcessor?.CurrentStructuredScore) &&
                    ImageDisplay.Parent is System.Windows.Controls.Grid pageContainer)
                {
                    double pageHeight = ImageDisplay.Height * _currentZoom;
                    pageContainer.Height = Math.Max(ImageScrollViewer.ActualHeight, pageHeight);
                    ImageScrollViewer.VerticalScrollBarVisibility = pageHeight > ImageScrollViewer.ActualHeight + 1
                        ? System.Windows.Controls.ScrollBarVisibility.Auto : System.Windows.Controls.ScrollBarVisibility.Hidden;
                }

                if (_isDragging)
                {
                    _isDragging = false;
                    ImageDisplay.Cursor = System.Windows.Input.Cursors.Hand;
                    ImageDisplay.ReleaseMouseCapture();
                }

                ImageScrollViewer.UpdateLayout();

                // 横向始终保持居中，纵向始终置顶。
                double centeredHorizontalOffset = Math.Max(0, (ImageScrollViewer.ExtentWidth - ImageScrollViewer.ViewportWidth) / 2.0);
                ImageScrollViewer.ScrollToHorizontalOffset(centeredHorizontalOffset);
                ImageScrollViewer.ScrollToVerticalOffset(0);
            }
            else
            {
                ImageDisplay.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
                ImageDisplay.VerticalAlignment =
                    _originalMode && _originalDisplayMode == OriginalDisplayMode.FitTop
                        ? System.Windows.VerticalAlignment.Top
                        : System.Windows.VerticalAlignment.Center;
            }
        }

        #endregion

        #region 图片拖动功能

        private void ImageDisplay_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2 && e.ChangedButton == MouseButton.Left)
            {
                ResetZoom();
            }
        }

        private void ImageDisplay_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            // 鼠标中键点击切换原图显示模式(仅在原图模式下有效)
            if (e.ChangedButton == MouseButton.Middle && _originalMode)
            {
                ToggleOriginalDisplayMode();
                e.Handled = true;
            }
        }

        /// <summary>
        /// 切换原图显示模式（中键轮换：适中 -> 拉伸 -> 置顶）
        /// </summary>
        private void ToggleOriginalDisplayMode()
        {
            OriginalDisplayMode nextMode = _originalDisplayMode switch
            {
                OriginalDisplayMode.Fit => OriginalDisplayMode.Stretch,
                OriginalDisplayMode.Stretch => OriginalDisplayMode.FitTop,
                _ => OriginalDisplayMode.Fit
            };

            SetOriginalDisplayMode(nextMode, persist: true);
        }

        private void SetOriginalDisplayMode(OriginalDisplayMode mode, bool persist)
        {
            _originalDisplayMode = mode;
            if (_structuredScoreForcedOriginal) _structuredScoreOriginalDisplayMode = mode;
            _imageProcessor.OriginalDisplayModeValue = _originalDisplayMode;
            _imageProcessor.OriginalTopScalePercent = EffectiveOriginalTopScalePercent;

            _imageProcessor.UpdateImage();
            ApplyOriginalZoomTopCenterLayout();
            UpdateProjection();

            if (persist)
            {
                SaveSettings();
            }

            if (_originalDisplayMode == OriginalDisplayMode.FitTop)
            {
                ShowStatus($"原图模式: 置顶显示 ({EffectiveOriginalTopScalePercent}%)");
            }
            else if (_originalDisplayMode == OriginalDisplayMode.Stretch)
            {
                ShowStatus("原图模式: 拉伸显示");
            }
            else
            {
                ShowStatus("原图模式: 适中显示");
            }
        }

        private void SetOriginalTopScalePercent(int percent, bool persist)
        {
            int normalized = NormalizeOriginalTopScalePercent(percent);
            if (EffectiveOriginalTopScalePercent == normalized)
            {
                if (_originalDisplayMode == OriginalDisplayMode.FitTop)
                {
                    ShowStatus($"原图置顶缩放: {normalized}%");
                }
                return;
            }

            if (_structuredScoreForcedOriginal)
                _structuredScoreOriginalTopScalePercent = normalized;
            else
                _originalTopScalePercent = normalized;
            _imageProcessor.OriginalTopScalePercent = EffectiveOriginalTopScalePercent;

            if (_originalMode && _originalDisplayMode == OriginalDisplayMode.FitTop)
            {
                _imageProcessor.UpdateImage();
                ApplyOriginalZoomTopCenterLayout();
                UpdateProjection();
            }

            if (persist)
            {
                SaveSettings();
            }

            ShowStatus($"原图置顶缩放: {EffectiveOriginalTopScalePercent}%");
        }

        private static int NormalizeOriginalTopScalePercent(int percent)
        {
            int clamped = Math.Max(60, Math.Min(100, percent));
            int step = (int)Math.Round((clamped - 60) / 5.0);
            return 60 + step * 5;
        }

        private void ImageDisplay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (ShouldUseOriginalTopAlignedZoomLayout())
            {
                // 原图缩放分支固定“居中置顶”，不允许手动拖拽改变位置。
                return;
            }

            if (_currentZoom > 1.0)
            {
                _isDragging = true;
                _dragStartPoint = e.GetPosition(ImageScrollViewer);
                ImageDisplay.Cursor = System.Windows.Input.Cursors.SizeAll;
                ImageDisplay.CaptureMouse();
            }
        }

        private void ImageDisplay_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_isDragging)
            {
                _isDragging = false;
                ImageDisplay.Cursor = System.Windows.Input.Cursors.Hand;
                ImageDisplay.ReleaseMouseCapture();
            }
        }

        private void ImageDisplay_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        {
            if (ShouldUseOriginalTopAlignedZoomLayout())
            {
                return;
            }

            if (_isDragging && e.LeftButton == MouseButtonState.Pressed)
            {
                var currentPoint = e.GetPosition(ImageScrollViewer);
                var offset = currentPoint - _dragStartPoint;

                ImageScrollViewer.ScrollToHorizontalOffset(ImageScrollViewer.HorizontalOffset - offset.X);
                ImageScrollViewer.ScrollToVerticalOffset(ImageScrollViewer.VerticalOffset - offset.Y);

                _dragStartPoint = currentPoint;
            }
        }

        #endregion
    }
}




