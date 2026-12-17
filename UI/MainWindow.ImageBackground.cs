using System;
using System.Windows;
using System.Windows.Media;
using WpfBrush = System.Windows.Media.Brush;
using WpfBrushes = System.Windows.Media.Brushes;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        public WpfBrush ImageBackgroundBrush { get; private set; } = WpfBrushes.Black;

        private void InitializeImageBackgroundColor()
        {
            ApplyImageBackgroundColor(_configManager?.ImageBackgroundColor, persist: false);
        }

        private void ApplyImageBackgroundColor(string colorHex, bool persist = true)
        {
            string normalized = Core.ImageBackgroundColorCatalog.Normalize(colorHex);
            if (persist && _configManager != null)
            {
                _configManager.ImageBackgroundColor = normalized;
            }

            var brush = CreateImageBackgroundBrush(normalized);
            ImageBackgroundBrush = brush;
            ImageScrollViewer.Background = brush;
            ImageContainer.Background = brush;
            OnPropertyChanged(nameof(ImageBackgroundBrush));

            _projectionManager?.SetImageBackgroundColor(normalized);
        }

        private ColorSettingsWindow _imageBackgroundSettingsWindow;

        private void OpenImageBackgroundColorPicker()
        {
            if (_imageBackgroundSettingsWindow != null)
            {
                _imageBackgroundSettingsWindow.Activate();
                return;
            }
            var config = _configManager ?? Core.ConfigManager.Instance;
            try
            {
                if (config.ColorPalette == null)
                    config.BindColorPalette(new ImageColorChanger.Services.UiSettingsStore(DatabaseManagerService));
            }
            catch (Exception ex) { ShowStatus("颜色库读取失败：" + ex.Message); return; }
            var target = new ImageColorChanger.UI.Controls.Common.ImageBackgroundColorSettingsTarget(
                config, null, hex => ApplyImageBackgroundColor(hex));
            var window = new ColorSettingsWindow(target);
            if (IsLoaded) window.Owner = this;
            _imageBackgroundSettingsWindow = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_imageBackgroundSettingsWindow, window))
                    _imageBackgroundSettingsWindow = null;
            };
            window.Show();
        }

        private static SolidColorBrush CreateImageBackgroundBrush(string colorHex)
        {
            try
            {
                var color = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                    Core.ImageBackgroundColorCatalog.Normalize(colorHex));
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                return brush;
            }
            catch
            {
                return WpfBrushes.Black;
            }
        }
    }
}
