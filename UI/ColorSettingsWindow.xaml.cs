using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ImageColorChanger.Core;
using ImageColorChanger.Services.OnlineScores;
using ImageColorChanger.UI.Controls.Common;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using WpfDataObject = System.Windows.DataObject;
using WpfDataFormats = System.Windows.DataFormats;

namespace ImageColorChanger.UI
{
    /// <summary>图片与码谱共用配色窗口；色盘不依赖具体渲染器，业务调用由目标适配器负责。</summary>
    public partial class ColorSettingsWindow : Window
    {
        private readonly ColorSettingsTarget _target;
        private readonly List<Button> _chips = new();
        private readonly DispatcherTimer _colorTimer;
        private readonly DispatcherTimer _recentTimer;
        private int _paletteGroup;
        private string _recentCandidate, _nameHex;
        private bool _lyrics, _syncing, _saving, _dragging, _closed;
        private double _hue, _saturation, _value;
        private string _pendingColor;

        public ColorSettingsWindow(ColorSettingsTarget target)
        {
            _target = target ?? throw new ArgumentNullException(nameof(target));
            InitializeComponent();
            // Respect the live theme. The same dialog also works in isolated native previews.
            foreach (var entry in new[] {
                ("BrushMediaDialogBackground", "#FFFFFF"), ("BrushMediaDialogText", "#17243A"),
                ("BrushMediaDialogMuted", "#64748B"), ("BrushMediaDialogInput", "#F0F3F8"),
                ("BrushMediaDialogBorder", "#DCE3EE"), ("BrushMediaDialogAccent", "#2563EB") })
                if (TryFindResource(entry.Item1) is not Brush)
                    Resources[entry.Item1] = (Brush)new BrushConverter().ConvertFromString(entry.Item2);
            _colorTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(45) };
            _colorTimer.Tick += (_, _) => FlushColor();
            _recentTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
            _recentTimer.Tick += (_, _) => { if (!_dragging && !HueSlider.IsMouseCaptureWithin) CommitRecent(); };
            WpfDataObject.AddPastingHandler(HexInput, Value_Pasting);
            Title = HeadingText.Text = _target.Title;
            ModeRow.Visibility = RoleRow.Visibility = _target.SupportsSplit ? Visibility.Visible : Visibility.Collapsed;
            StatusText.Text = _target.SupportsSplit ? "颜色对全部码谱生效" : "选色立即应用到当前图片";
            if (!_target.SupportsSplit) Height = 660;
            MaxHeight = SystemParameters.WorkArea.Height;
            MinHeight = Math.Min(MinHeight, MaxHeight); Height = Math.Min(Height, MaxHeight);
            BuildPalette();
            RefreshColors();
            _target.Changed += OnGlobalColorChanged;
            Closing += (_, _) => { FlushColor(); CommitRecent(); };
            Closed += (_, _) => { _closed = true; _colorTimer.Stop(); _recentTimer.Stop(); _target.Changed -= OnGlobalColorChanged; _target.Dispose(); };
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
        }

        private string CurrentColor => _lyrics ? _target.SecondaryColor : _target.PrimaryColor;
        private static Color ColorOf(string hex)
        {
            var color = StructuredScoreDocument.ParseTextColor(hex);
            return Color.FromRgb(color.Red, color.Green, color.Blue);
        }
        private static Brush Ink(string hex) => new SolidColorBrush(ColorOf(hex));
        private Brush Theme(string key) => (Brush)FindResource(key);

        private void BuildPalette()
        {
            PresetPalette.Children.Clear(); DirectPalette.Children.Clear(); _chips.Clear();
            RenderPresets();
            foreach (string hex in SharedColorModule.SolidPaletteColors)
                AddChip(DirectPalette, hex, hex);
        }
        private void RenderPresets()
        {
            foreach (var chip in PresetPalette.Children.OfType<Button>().ToArray()) _chips.Remove(chip);
            PresetPalette.Children.Clear();
            Highlight(CommonPaletteButton, _paletteGroup == 0); Highlight(RecentPaletteButton, _paletteGroup == 1); Highlight(SavedPaletteButton, _paletteGroup == 2);
            if (_paletteGroup == 0)
                foreach (var preset in _target.GetCommonPresets()) AddChip(PresetPalette, $"#{preset.R:X2}{preset.G:X2}{preset.B:X2}", preset.Name);
            else if (_paletteGroup == 1)
                foreach (string hex in _target.GetRecentColors()) AddChip(PresetPalette, hex, _target.ColorName(hex));
            else
                foreach (var color in _target.GetSavedColors()) AddChip(PresetPalette, color.Hex, color.Name);
            PaletteEmptyText.Visibility = PresetPalette.Children.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            PaletteEmptyText.Text = _paletteGroup == 1 ? "选用过的颜色会显示在这里" : "为颜色命名后保存到这里";
        }
        private void SelectPalette(int group) { FlushColor(); CommitRecent(); _paletteGroup = group; RenderPresets(); RefreshColors(false); }
        private void CommonPalette_Click(object sender, RoutedEventArgs e) => SelectPalette(0);
        private void RecentPalette_Click(object sender, RoutedEventArgs e) => SelectPalette(1);
        private void SavedPalette_Click(object sender, RoutedEventArgs e) => SelectPalette(2);
        private void AddChip(System.Windows.Controls.Panel parent, string hex, string name)
        {
            string description = name == hex ? hex : name + "  " + hex;
            var chip = new Button { Style = (Style)Resources["ColorSwatch"], Tag = hex, ToolTip = description,
                Content = new Border { Background = Ink(hex), BorderBrush = new SolidColorBrush(Color.FromArgb(35, 0, 0, 0)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Width = 18, Height = 18 } };
            System.Windows.Automation.AutomationProperties.SetName(chip, description);
            if (ReferenceEquals(parent, PresetPalette))
            {
                bool saved = _paletteGroup == 2;
                chip.Style = (Style)Resources["ColorAction"]; chip.MinHeight = 0; chip.Height = 28;
                chip.Width = saved ? 128 : 86; chip.Margin = new Thickness(0, 0, saved ? 4 : 2, 3); chip.Padding = new Thickness(4, 0, 4, 0);
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                content.Children.Add(new Border { Background = Ink(hex), BorderBrush = new SolidColorBrush(Color.FromArgb(35, 0, 0, 0)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Width = 14, Height = 14, Margin = new Thickness(0, 0, 4, 0) });
                content.Children.Add(new TextBlock { Text = name, Width = saved ? 102 : 60, FontSize = saved ? 12 : 11, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                chip.Content = content;
                if (saved)
                {
                    string id = _target.GetSavedColors().First(p => p.Hex == hex).Id;
                    var menu = new ContextMenu(); var remove = new MenuItem { Header = "移除颜色" };
                    remove.Click += (_, _) => {
                        try { _target.RemoveSavedColor(id); _nameHex = null; RenderPresets(); RefreshColors(); }
                        catch (Exception ex) { StatusText.Foreground = Brushes.Firebrick; StatusText.Text = "颜色未移除：" + ex.Message; }
                    };
                    menu.Items.Add(remove); chip.ContextMenu = menu;
                }
            }
            chip.MouseEnter += (_, _) => PaletteInfoText.Text = description;
            chip.GotKeyboardFocus += (_, _) => PaletteInfoText.Text = description;
            chip.MouseLeave += (_, _) => ShowColorInfo();
            chip.Click += (_, _) => { FlushColor(); ApplyColor(hex); };
            _chips.Add(chip); parent.Children.Add(chip);
        }
        private void Highlight(Button button, bool active)
        {
            button.Background = active ? Theme("BrushMediaDialogAccent") : Brushes.Transparent;
            button.Foreground = active ? Brushes.White : Theme("BrushMediaDialogMuted");
            button.FontWeight = active || ReferenceEquals(button, SameColorButton) || ReferenceEquals(button, SplitColorButton)
                ? FontWeights.SemiBold : FontWeights.Normal;
        }
        private void RefreshColors(bool syncPicker = true)
        {
            if (_closed) return;
            bool same = _target.SameColor;
            if (same) _lyrics = false;
            Highlight(SameColorButton, same); Highlight(SplitColorButton, !same);
            NoteRoleText.Text = same ? "音符与歌词" : "音符";
            LyricRoleButton.Visibility = same ? Visibility.Collapsed : Visibility.Visible;
            LyricColumn.Width = same ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            Highlight(NoteRoleButton, !_lyrics); Highlight(LyricRoleButton, _lyrics);
            PaintColors(_target.PrimaryColor, _target.SecondaryColor);
            string hex = CurrentColor;
            foreach (var chip in _chips)
                chip.BorderBrush = string.Equals((string)chip.Tag, hex, StringComparison.OrdinalIgnoreCase) ? Theme("BrushMediaDialogAccent") : Brushes.Transparent;
            var saved = _target.GetSavedColors().FirstOrDefault(p => p.Hex == hex);
            if (_nameHex != hex) { _nameHex = hex; ColorNameInput.Text = saved?.Name ?? ""; }
            FavoriteButton.Content = saved != null ? "更新名称" : "保存颜色";
            FavoriteButton.IsEnabled = !string.IsNullOrWhiteSpace(ColorNameInput.Text);
            ShowColorInfo();
            SyncValueInputs(hex);
            if (!syncPicker) return;
            _syncing = true;
            try
            {
                SharedColorModule.RgbToHsv(ColorOf(hex), out double hue, out _saturation, out _value);
                if (_saturation > 0) _hue = hue;
                HueSlider.Value = _hue; UpdatePicker();
            }
            finally { _syncing = false; }
        }
        private void SyncValueInputs(string hex)
        {
            bool wasSyncing = _syncing; _syncing = true;
            try
            {
                var color = ColorOf(hex); HexInput.Text = hex;
                RInput.Text = color.R.ToString(CultureInfo.InvariantCulture);
                GInput.Text = color.G.ToString(CultureInfo.InvariantCulture);
                BInput.Text = color.B.ToString(CultureInfo.InvariantCulture);
            }
            finally { _syncing = wasSyncing; }
        }
        private void ApplyParsedValue(Color color)
        {
            _pendingColor = null; _colorTimer.Stop();
            string hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
            // Selecting the existing RGB still needs the adapter: image mode may not yet be enabled.
            ApplyColor(hex);
        }
        private void ShowColorInfo()
        { string name = _target.ColorName(CurrentColor); PaletteInfoText.Text = name == CurrentColor ? CurrentColor : name + "  " + CurrentColor; }
        private void ColorName_Changed(object sender, TextChangedEventArgs e)
        { if (FavoriteButton != null) FavoriteButton.IsEnabled = !string.IsNullOrWhiteSpace(ColorNameInput.Text); }
        private void ColorName_KeyDown(object sender, KeyEventArgs e)
        { if (e.Key == Key.Enter && FavoriteButton.IsEnabled) { Favorite_Click(sender, e); e.Handled = true; } }
        private void CommitRecent()
        {
            _recentTimer.Stop(); string hex = _recentCandidate; _recentCandidate = null;
            if (hex == null) return;
            try { _target.RecordRecent(hex); if (_paletteGroup == 1) { RenderPresets(); RefreshColors(false); } }
            catch (Exception ex) { StatusText.Foreground = Brushes.Firebrick; StatusText.Text = "颜色已应用，最近记录未保存：" + ex.Message; }
        }
        private void PaintColors(string note, string lyric)
        {
            NoteSwatch.Background = Ink(note);
            LyricSwatch.Background = Ink(lyric);
            NoteHexText.Text = note; LyricHexText.Text = lyric; CustomSwatch.Background = Ink(_lyrics ? lyric : note);
        }
        private void ApplyColor(string hex)
        {
            try
            {
                StructuredScoreDocument.ParseTextColor(hex);
                _saving = true;
                _target.ApplyColor(hex, _lyrics);
                _recentCandidate = hex; _recentTimer.Stop(); _recentTimer.Start();
                RefreshColors(!_dragging && !HueSlider.IsMouseCaptureWithin);
                StatusText.Foreground = Theme("BrushMediaDialogMuted"); StatusText.Text = _target.SupportsSplit ? "已保存，全部码谱同步更新" : "已保存，当前图片已变色";
            }
            catch (Exception ex)
            {
                RefreshColors(); StatusText.Foreground = Brushes.Firebrick; StatusText.Text = "配色未完成：" + ex.Message;
            }
            finally { _saving = false; }
        }
        private void QueueColor(string hex)
        {
            _pendingColor = hex;
            string note = _lyrics ? _target.PrimaryColor : hex;
            string lyric = _lyrics || _target.SameColor ? hex : _target.SecondaryColor;
            PaintColors(note, lyric); SyncValueInputs(hex);
            if (!_colorTimer.IsEnabled) _colorTimer.Start();
        }
        private void FlushColor()
        {
            _colorTimer.Stop(); string pending = _pendingColor; _pendingColor = null;
            if (pending != null) ApplyColor(pending);
        }
        private void OnGlobalColorChanged()
        {
            if (_closed || _saving) return;
            if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke((Action)OnGlobalColorChanged); return; }
            _pendingColor = null; _colorTimer.Stop(); RefreshColors();
        }
        private void SetMode(bool same)
        {
            FlushColor();
            try
            {
                _target.SetSameColor(same);
                RefreshColors();
            }
            catch (Exception ex) { RefreshColors(); StatusText.Foreground = Brushes.Firebrick; StatusText.Text = "配色方式未保存：" + ex.Message; }
        }
        private void Same_Click(object sender, RoutedEventArgs e) => SetMode(true);
        private void Split_Click(object sender, RoutedEventArgs e) => SetMode(false);
        private void NoteRole_Click(object sender, RoutedEventArgs e) { FlushColor(); _lyrics = false; RefreshColors(); }
        private void LyricRole_Click(object sender, RoutedEventArgs e) { FlushColor(); _lyrics = true; RefreshColors(); }
        private void Favorite_Click(object sender, RoutedEventArgs e)
        {
            FlushColor();
            try
            {
                if (!_target.SavePreset(CurrentColor, ColorNameInput.Text)) throw new InvalidOperationException("已有同名或同色记录，请修改名称");
                CommitRecent(); _paletteGroup = 2; RenderPresets(); RefreshColors();
                StatusText.Foreground = Theme("BrushMediaDialogMuted"); StatusText.Text = "已保存到我的颜色";
            }
            catch (Exception ex) { StatusText.Foreground = Brushes.Firebrick; StatusText.Text = "颜色未保存：" + ex.Message; }
        }
        private void Hex_Changed(object sender, TextChangedEventArgs e)
        {
            if (_syncing || _colorTimer == null) return;
            string value = HexInput.Text.Trim();
            // Do not expand three hex digits while a six-digit value is still being typed.
            bool complete = value.Length == 6 && value.All(Uri.IsHexDigit) || value.Length == 7 && value.StartsWith('#') ||
                value.TrimEnd(';').TrimEnd().EndsWith(')');
            if (complete) TryApplyValue(value);
        }
        private void Hex_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { RestoreHex(); e.Handled = true; } }
        private void Hex_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => RestoreHex();
        private void RestoreHex()
        {
            if (_syncing || _closed) return;
            if (!TryApplyValue(HexInput.Text))
            { string error = StatusText.Text; RefreshColors(); StatusText.Foreground = Brushes.Firebrick; StatusText.Text = error + "，已保留原色"; }
        }
        private bool TryApplyValue(string value)
        {
            if (!SharedColorModule.TryParseOpaqueColorValue(value, out var color, out string error))
            { StatusText.Foreground = Brushes.Firebrick; StatusText.Text = error; return false; }
            ApplyParsedValue(color); return true;
        }
        private void Value_Pasting(object sender, DataObjectPastingEventArgs e)
        {
            string pasted = e.DataObject.GetData(WpfDataFormats.UnicodeText) as string ?? e.DataObject.GetData(WpfDataFormats.Text) as string;
            if (pasted == null) return;
            string value = HexInput.Text.Remove(HexInput.SelectionStart, HexInput.SelectionLength).Insert(HexInput.SelectionStart, pasted);
            if (SharedColorModule.TryParseOpaqueColorValue(value, out var color, out _))
            { e.CancelCommand(); ApplyParsedValue(color); }
        }
        private bool TryApplyRgb()
        {
            if (!byte.TryParse(RInput.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out byte r) ||
                !byte.TryParse(GInput.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out byte g) ||
                !byte.TryParse(BInput.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out byte b))
            { StatusText.Foreground = Brushes.Firebrick; StatusText.Text = "R、G、B请输入0～255的整数"; return false; }
            ApplyParsedValue(Color.FromRgb(r, g, b)); return true;
        }
        private void Rgb_Changed(object sender, TextChangedEventArgs e)
        {
            if (_syncing || _colorTimer == null || string.IsNullOrWhiteSpace(RInput.Text) ||
                string.IsNullOrWhiteSpace(GInput.Text) || string.IsNullOrWhiteSpace(BInput.Text)) return;
            TryApplyRgb();
        }
        private void RestoreRgb()
        {
            if (_syncing || _closed) return;
            if (!TryApplyRgb()) { RefreshColors(); StatusText.Foreground = Brushes.Firebrick; StatusText.Text = "无效RGB未保存，已保留原色"; }
        }
        private void Rgb_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter) { RestoreRgb(); e.Handled = true; } }
        private void Rgb_LostFocus(object sender, KeyboardFocusChangedEventArgs e) => RestoreRgb();
        private void UpdatePicker()
        {
            HueBase.Fill = new SolidColorBrush(SharedColorModule.HsvToRgb(_hue, 1, 1));
            Canvas.SetLeft(SvMarker, Math.Clamp(_saturation * SvPicker.ActualWidth - 7, 0, Math.Max(0, SvPicker.ActualWidth - 14)));
            Canvas.SetTop(SvMarker, Math.Clamp((1 - _value) * SvPicker.ActualHeight - 7, 0, Math.Max(0, SvPicker.ActualHeight - 14)));
        }
        private void PickSv(Point point)
        {
            if (SvPicker.ActualWidth <= 0 || SvPicker.ActualHeight <= 0) return;
            _saturation = Math.Clamp(point.X / SvPicker.ActualWidth, 0, 1); _value = 1 - Math.Clamp(point.Y / SvPicker.ActualHeight, 0, 1);
            UpdatePicker(); var c = SharedColorModule.HsvToRgb(_hue, _saturation, _value); QueueColor($"#{c.R:X2}{c.G:X2}{c.B:X2}");
        }
        private void Hue_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_syncing || _colorTimer == null) return;
            _hue = e.NewValue; UpdatePicker(); var c = SharedColorModule.HsvToRgb(_hue, _saturation, _value); QueueColor($"#{c.R:X2}{c.G:X2}{c.B:X2}");
        }
        private void Sv_MouseDown(object sender, MouseButtonEventArgs e) { _dragging = true; SvPicker.CaptureMouse(); PickSv(e.GetPosition(SvPicker)); e.Handled = true; }
        private void Sv_MouseMove(object sender, System.Windows.Input.MouseEventArgs e) { if (_dragging) PickSv(e.GetPosition(SvPicker)); }
        private void Sv_MouseUp(object sender, MouseButtonEventArgs e) { _dragging = false; SvPicker.ReleaseMouseCapture(); FlushColor(); e.Handled = true; }
        private void Sv_LostCapture(object sender, System.Windows.Input.MouseEventArgs e) { _dragging = false; if (_colorTimer != null) FlushColor(); }
        private void Sv_SizeChanged(object sender, SizeChangedEventArgs e) { if (HueBase != null) UpdatePicker(); }
        private void Close_Click(object sender, RoutedEventArgs e) => Close();
        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            for (var source = e.OriginalSource as DependencyObject; source != null; source = VisualTreeHelper.GetParent(source))
                if (source is Button) return;
            DragMove();
        }
    }
}
