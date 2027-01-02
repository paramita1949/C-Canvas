using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ImageColorChanger.Services;
using Button = System.Windows.Controls.Button;
using Image = System.Windows.Controls.Image;
using Color = System.Windows.Media.Color;
using Brushes = System.Windows.Media.Brushes;

namespace ImageColorChanger.UI
{
    public partial class NoticePagerWindow : Window
    {
        public class NoticeDisplayItem
        {
            public string Title { get; set; } = string.Empty;
            public string Message { get; set; } = string.Empty;
            public ClientNoticeDisplayItem Source { get; set; }
        }
        private readonly List<NoticeDisplayItem> _items;
        private readonly HashSet<int> _displayed = new();
        private int _index, _renderVersion;
        private CancellationTokenSource _renderCancellation;
        private NoticeHtmlView _htmlView;
        private bool _snoozed, _closed, _contentReady;
        public bool WasSnoozed => _snoozed;
        public bool WasDismissedByUser { get; private set; }
        public string CurrentNoticeKey => _items[_index].Source?.NoticeKey;
        public bool CurrentNoticeIsPublic => _items[_index].Source?.IsPublic == true;
        public bool CurrentNoticeIsUrgent => _items[_index].Source?.IsUrgent == true;
        public event EventHandler BackRequested;

        public NoticePagerWindow(IEnumerable<NoticeDisplayItem> notices)
        {
            InitializeComponent();
            _items = notices?.Where(n => n != null).ToList() ?? new();
            if (_items.Count == 0) _items.Add(new NoticeDisplayItem { Title = "通知中心", Message = "暂无通知。" });
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Escape) { WasDismissedByUser = true; e.Handled = true; Close(); }
                else if (e.SystemKey == System.Windows.Input.Key.F4 && System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Alt)) WasDismissedByUser = true;
            };
            Loaded += (_, _) => { ApplyPlacement(); RenderCurrent(); };
            IsVisibleChanged += (_, _) => { if (IsVisible) _ = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(MarkDisplayed)); };
            StateChanged += (_, _) => { if (!_closed) _ = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(MarkDisplayed)); };
            Closed += (_, _) =>
            {
                _closed = true;
                if (!_snoozed && _displayed.Contains(_index)) Report("dismissed");
                _renderCancellation?.Cancel(); _renderCancellation?.Dispose(); _htmlView?.Dispose();
            };
        }
        private void ApplyPlacement()
        {
            var display = CurrentNoticeIsUrgent ? "dialog" : _items[_index].Source?.Content?.Display;
            if (display == "card") { Width = 460; Height = 560; }
            if (display == "banner") { Width = 680; Height = 340; }
            MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height - 40);
            MaxWidth = Math.Max(MinWidth, SystemParameters.WorkArea.Width - 40);
            Width = Math.Min(Width, MaxWidth); Height = Math.Min(Height, MaxHeight);
            if (display is "card" or "banner" && Owner != null)
            {
                Left = Owner.Left + Math.Max(0, Owner.ActualWidth - Width - 24);
                Top = Owner.Top + (display == "banner" ? 64 : Math.Max(64, Owner.ActualHeight - Height - 24));
            }
        }
        private async void RenderCurrent()
        {
            _renderCancellation?.Cancel(); _renderCancellation?.Dispose();
            _renderCancellation = new CancellationTokenSource();
            var token = _renderCancellation.Token;
            _contentReady = false;
            var version = ++_renderVersion;
            var item = _items[_index]; var content = item.Source?.Content;
            _htmlView?.Dispose(); _htmlView = null; HtmlHost.Content = null;
            NativeScroll.Visibility = Visibility.Visible; HtmlHost.Visibility = Visibility.Collapsed;
            ContentPanel.Children.Clear(); ActionsPanel.Children.Clear(); StatusText.Text = string.Empty;
            TitleTextBlock.Text = string.IsNullOrWhiteSpace(item.Title) ? "系统通知" : item.Title.Trim();
            WindowCaption.Text = CurrentNoticeIsUrgent ? "紧急消息" : "消息详情";
            Title = WindowCaption.Text;
            SnoozeButton.Visibility = CurrentNoticeIsUrgent ? Visibility.Visible : Visibility.Collapsed;
            PageTextBlock.Visibility = PrevButton.Visibility = NextButton.Visibility = _items.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            var accent = new SolidColorBrush(Color.FromRgb(135, 69, 86));
            try { if (System.Text.RegularExpressions.Regex.IsMatch(content?.Accent ?? "", "^#[0-9a-fA-F]{6}$")) accent = (SolidColorBrush)new BrushConverter().ConvertFromString(content.Accent); } catch { }
            AccentBorder.BorderBrush = accent;
            PageTextBlock.Text = $"{_index + 1} / {_items.Count}";
            PrevButton.IsEnabled = _index > 0; NextButton.IsEnabled = _index + 1 < _items.Count;
            foreach (var action in (content?.Actions ?? new()).Where(a => a != null).Take(3))
            {
                if (!ClientNoticeContent.TryHttpsUri(action.Url, out _)) continue;
                var button = new Button { Content = action.Label ?? "查看详情", Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 10, 8), Background = accent, Foreground = Brushes.White };
                button.Click += (_, _) => OpenLink(action.Url, action.Id); ActionsPanel.Children.Add(button);
            }
            NoticeContentRenderer.AddBody(ContentPanel, item.Message, content?.BodyFormat == "markdown", url => OpenLink(url, "body-link"));
            if (content?.SchemaVersion <= 2 && content.Template is "image_text" or "poster")
            {
                var image = new Image { Stretch = content.ImageFit == "cover" ? Stretch.UniformToFill : Stretch.Uniform, Height = content.ImageFit == "cover" ? (content.Template == "poster" ? 520 : 300) : double.NaN, ClipToBounds = true, MaxHeight = content.Template == "poster" ? 520 : 300, Margin = new Thickness(0, 0, 0, 16) };
                ContentPanel.Children.Insert(0, image);
                try { image.Source = await NoticeContentRenderer.LoadImageAsync(content.ImageUrl, token); }
                catch (OperationCanceledException) { return; }
                catch { if (version != _renderVersion || _closed) return; StatusText.Text = "图片加载失败，已显示备用内容。"; Report("error", "image"); }
                if (version != _renderVersion || _closed) return;
            }
            if (content?.SchemaVersion <= 2 && content.Template == "html" && !string.IsNullOrWhiteSpace(content.Html))
            {
                var view = new NoticeHtmlView(); _htmlView = view; HtmlHost.Content = view.Control;
                HtmlHost.Visibility = Visibility.Visible; NativeScroll.Visibility = Visibility.Collapsed;
                StatusText.Text = "正在加载活动内容…";
                try
                {
                    await view.ShowAsync(content.Html, url => OpenLink(url, "html-link"), success =>
                    {
                        if (version != _renderVersion || _closed) return;
                        if (success) { NativeScroll.Visibility = Visibility.Collapsed; HtmlHost.Visibility = Visibility.Visible; StatusText.Text = string.Empty; }
                        else { NativeScroll.Visibility = Visibility.Visible; HtmlHost.Visibility = Visibility.Collapsed; StatusText.Text = "活动页面加载失败，已显示备用内容。"; Report("error", "html"); }
                        _contentReady = true;
                        _ = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => { if (version == _renderVersion) MarkDisplayed(); }));
                    }, token);
                    return;
                }
                catch (OperationCanceledException) { return; }
                catch
                {
                    if (version != _renderVersion || _closed) return;
                    view.Dispose(); HtmlHost.Content = null;
                    NativeScroll.Visibility = Visibility.Visible; HtmlHost.Visibility = Visibility.Collapsed;
                    StatusText.Text = "活动页面暂未加载，已显示备用内容和操作按钮。"; Report("error", "webview");
                }
            }
            if (version == _renderVersion && !_closed)
            {
                _contentReady = true;
                _ = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => { if (version == _renderVersion) MarkDisplayed(); }));
            }
        }
        private void MarkDisplayed()
        {
            if (_contentReady && IsLoaded && IsVisible && WindowState != WindowState.Minimized &&
                Owner?.WindowState != WindowState.Minimized && !_closed && _displayed.Add(_index)) Report("shown");
        }
        private void Report(string type, string action = null) { var report = _items[_index].Source?.ReportEventAsync; if (report != null) _ = report(type, action); }
        private void OpenLink(string url, string action)
        {
            if (!ClientNoticeContent.TryHttpsUri(url, out var uri)) return;
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); Report("clicked", action); }
            catch { StatusText.Text = "打开链接失败，请稍后重试。"; Report("error", "open-link"); }
        }
        private void PrevButton_Click(object sender, RoutedEventArgs e) { if (_index > 0) { _index--; RenderCurrent(); } }
        private void NextButton_Click(object sender, RoutedEventArgs e) { if (_index + 1 < _items.Count) { _index++; RenderCurrent(); } }
        private void CloseButton_Click(object sender, RoutedEventArgs e) { WasDismissedByUser = true; Close(); }
        private void BackButton_Click(object sender, RoutedEventArgs e) { WasDismissedByUser = true; Close(); BackRequested?.Invoke(this, EventArgs.Empty); }
        private void SnoozeButton_Click(object sender, RoutedEventArgs e) { _snoozed = true; Report("snoozed"); Close(); }
    }
}

