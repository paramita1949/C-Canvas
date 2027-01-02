using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.IO;
using ImageColorChanger.Services;
using ImageColorChanger.Services.Membership;
using Microsoft.Web.WebView2.Core;
using Button = System.Windows.Controls.Button;

namespace ImageColorChanger.UI
{
    public partial class ContactWindow : Window
    {
        private static ContactWindow _preloaded;
        private readonly MembershipOfferService _service;
        private readonly CancellationTokenSource _lifetime = new();
        private NoticeHtmlView _htmlView;
        private MembershipPageSnapshot _rendered;
        private bool _closed, _reuse, _prewarming, _presenting, _shutdown;
        private Task _renderTask = Task.CompletedTask;

        public ContactWindow() : this(MembershipOfferService.Shared) { }
        internal ContactWindow(MembershipOfferService service)
        { _service = service; InitializeComponent(); ShowFallback(_service.Current); _service.Changed += Service_Changed; }

        internal static void Preload(Window owner)
        {
            if (_preloaded != null || owner.Dispatcher.HasShutdownStarted) return;
            _preloaded = new ContactWindow { Owner = owner, _reuse = true, _prewarming = true, Opacity = 0, ShowActivated = false };
            _preloaded.Show();
            _ = MembershipOfferService.Shared.RefreshAsync();
        }

        internal static async void ShowMembership(Window owner)
        {
            var window = _preloaded;
            if (window == null || window._closed)
            { window = new ContactWindow { _reuse = true }; _preloaded = window; }
            if (window._presenting) { window.Activate(); return; }
            window._presenting = true;
            try
            {
                await window._renderTask;
                if (window._closed || owner.Dispatcher.HasShutdownStarted) return;
                window.Owner = owner;
                if (window._rendered != window._service.Current && window.IsLoaded) await window.RenderCurrentAsync();
                window._prewarming = false; window.Opacity = 1; window.ShowActivated = true;
                window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                window.ShowDialog();
                _ = window._service.RefreshAsync();
            }
            catch (Exception) { if (!window._closed) { window._prewarming = false; window.Opacity = 1; window.Show(); } }
            finally { window._presenting = false; }
        }

        internal static void ShutdownPreloaded()
        {
            var window = _preloaded; _preloaded = null;
            if (window == null || window._closed) return;
            window._shutdown = true; window.Close();
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            var area = SystemParameters.WorkArea;
            MinWidth = Math.Min(MinWidth, area.Width); MinHeight = Math.Min(MinHeight, area.Height);
            Width = Math.Min(Width, area.Width); Height = Math.Min(Height, area.Height);
            if (_rendered == null) await RenderCurrentAsync();
            if (_prewarming && !_presenting && !_closed) { Hide(); Opacity = 1; _prewarming = false; }
        }

        private void Service_Changed(object sender, EventArgs e)
        {
            if (_closed || Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(new Action(async () =>
            { if (!_closed && (!IsVisible || _prewarming)) await RenderCurrentAsync(); }));
        }

        private async void Refresh_Click(object sender, RoutedEventArgs e)
        {
            RefreshButton.IsEnabled = false;
            try
            {
                var previous = _service.Current; var next = await _service.RefreshAsync(force: true);
                if (_closed) return;
                if (next != previous) await RenderCurrentAsync();
                else if (next.Source != "online") ShowFeedback("当前使用离线页面，价格与开通方式请联系工作人员核对。");
            }
            finally { if (!_closed) RefreshButton.IsEnabled = true; }
        }

        private Task RenderCurrentAsync()
        {
            if (_closed) return Task.CompletedTask;
            if (!_renderTask.IsCompleted) return _renderTask;
            return _renderTask = RenderAsync(_service.Current);
        }

        private async Task RenderAsync(MembershipPageSnapshot snapshot)
        {
            if (_rendered == snapshot && _htmlView != null) return;
            snapshot.Offer.Validate(); FeedbackPanel.Visibility = Visibility.Collapsed; RuntimeButton.Visibility = Visibility.Collapsed;
            if (!snapshot.Offer.Enabled)
            { ClearHtml(); ShowFallback(snapshot); ShowFeedback("会员页面暂未开放"); _rendered = snapshot; return; }
            var old = _htmlView;
            var view = new NoticeHtmlView(); _htmlView = view; HtmlHost.Content = view.Control;
            if (_rendered == null) ShowFallback(snapshot);
            try
            {
                await view.ShowAsync(snapshot.Offer.Html, OpenLink, success =>
                { if (!_closed && _htmlView == view && success) FallbackScroll.Visibility = Visibility.Collapsed; }, _lifetime.Token, snapshot.Images);
                if (!_closed && _htmlView == view)
                {
                    _rendered = snapshot;
                    if (snapshot.Source != "online") ShowFeedback("离线页面 · 付款前请核对价格，付款后联系确认开通。");
                }
            }
            catch (OperationCanceledException) when (_closed) { }
            catch (Exception ex)
            {
                if (_closed) return;
                ClearHtml(); ShowFallback(snapshot);
                var missing = ex is WebView2RuntimeNotFoundException or DllNotFoundException;
                RuntimeButton.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
                ShowFeedback(missing ? "当前使用内置页面，安装 WebView2 运行时可查看完整页面。" : "当前使用内置页面，稍后可刷新。");
                _rendered = snapshot;
            }
            finally { old?.Dispose(); }
        }

        private void ShowFallback(MembershipPageSnapshot snapshot)
        {
            FallbackPanel.Children.Clear();
            FallbackPanel.Children.Add(new TextBlock { Text = snapshot.Offer.FallbackText, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16) });
            if (snapshot.Offer.Enabled)
            {
                var image = new System.Windows.Controls.Image { Width = 180, Height = 180, HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
                var codeLabel = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 10, 0, 0) };
                string currentCode = "wechatpay.png", lastPayment = "wechatpay.png";
                void SetCode(string name)
                {
                    if (!snapshot.Images.TryGetValue("https://yongmu.com.cn/assets/membership/" + name, out var bytes)) return;
                    using var stream = new MemoryStream(bytes); var bitmap = new BitmapImage();
                    bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.StreamSource = stream; bitmap.EndInit(); bitmap.Freeze(); image.Source = bitmap;
                    currentCode = name;
                    codeLabel.Text = name == "wechat.png" ? "备注用户账号和付款凭证。" : name == "alipay.jpg" ? "支付宝扫码付款" : "微信扫码付款";
                }
                var buttons = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
                var wechat = new Button { Content = "微信支付", Style = (Style)FindResource("AuthTextButton"), Margin = new Thickness(0, 0, 12, 0) };
                var alipay = new Button { Content = "支付宝", Style = (Style)FindResource("AuthTextButton") };
                var contact = new Button { Content = "联系客服开通", Style = (Style)FindResource("AuthTextButton"), Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
                wechat.Click += (_, _) => { lastPayment = "wechatpay.png"; SetCode(lastPayment); };
                alipay.Click += (_, _) => { lastPayment = "alipay.jpg"; SetCode(lastPayment); };
                contact.Click += (_, _) => SetCode(currentCode == "wechat.png" ? lastPayment : "wechat.png");
                buttons.Children.Add(wechat); buttons.Children.Add(alipay); FallbackPanel.Children.Add(buttons); FallbackPanel.Children.Add(image); SetCode("wechatpay.png");
                FallbackPanel.Children.Add(codeLabel); FallbackPanel.Children.Add(contact);
            }
            FallbackScroll.Visibility = Visibility.Visible;
        }
        private void ShowFeedback(string text) { StatusText.Text = text; FeedbackPanel.Visibility = Visibility.Visible; }
        private void ClearHtml() { HtmlHost.Content = null; _htmlView?.Dispose(); _htmlView = null; }
        private void OpenLink(string url)
        {
            if (!ClientNoticeContent.TryHttpsUri(url, out var uri)) return;
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch { ShowFeedback("链接未打开，请稍后重试"); }
        }
        private void Runtime_Click(object sender, RoutedEventArgs e) => OpenLink("https://developer.microsoft.com/microsoft-edge/webview2/#download-section");
        private void Close_Click(object sender, RoutedEventArgs e) => Close();
        private void Window_Closing(object sender, CancelEventArgs e)
        { if (_reuse && !_shutdown) { e.Cancel = true; Hide(); } }
        private void Window_Closed(object sender, EventArgs e)
        { _closed = true; _service.Changed -= Service_Changed; _lifetime.Cancel(); ClearHtml(); _lifetime.Dispose(); }
    }
}
