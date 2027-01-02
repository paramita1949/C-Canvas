using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ImageColorChanger.Services.Interfaces;

namespace ImageColorChanger.UI
{
    public partial class AlipayAuthWindow : Window
    {
        private readonly IAuthFacade _auth;
        private readonly bool _bind;
        private CancellationTokenSource _operation;
        private long _attempt;
        private bool _closed;
        private long _nextScanRefreshAt;
        private AlipayWaitFeedback _feedback;
        public bool AuthorizationSucceeded { get; private set; }
        public AlipayAuthWindow(IAuthFacade auth, bool bind, string username = null)
        {
            _auth = auth ?? throw new ArgumentNullException(nameof(auth)); _bind = bind;
            InitializeComponent();
            Title = bind ? "绑定支付宝" : "支付宝登录";
            AccountSection.Visibility = bind ? Visibility.Visible : Visibility.Collapsed;
            AccountName.Text = username ?? string.Empty;
            AccountName.ToolTip = AccountName.Text;
            System.Windows.Automation.AutomationProperties.SetName(QrImage, bind ? "支付宝绑定二维码" : "支付宝登录二维码");
            Status.Text = bind ? "在手机上确认即可绑定" : "在手机上确认即可登录";
        }
        private void Window_Loaded(object sender, RoutedEventArgs e) { if (!_closed) _ = BeginScanAsync(); }
        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            if (_closed || !RefreshButton.IsEnabled || Environment.TickCount64 < _nextScanRefreshAt) return;
            _ = BeginScanAsync();
        }
        private void CancelScan()
        {
            _feedback?.Dispose(); _feedback = null;
            WaitProgress.Visibility = Visibility.Collapsed;
            _attempt++;
            _operation?.Cancel();
            QrImage.Source = null;
        }
        private async Task BeginScanAsync()
        {
            if (_closed) return;
            _nextScanRefreshAt = Environment.TickCount64 + 2000;
            CancelScan();
            var attempt = _attempt;
            var cancellation = new CancellationTokenSource(); _operation = cancellation;
            bool Current() => !_closed && attempt == _attempt && ReferenceEquals(_operation, cancellation)
                && !cancellation.IsCancellationRequested;
            QrOverlay.Visibility = Visibility.Visible;
            OverlayText.Text = "正在加载二维码";
            Status.Text = _bind ? "在手机上确认即可绑定" : "在手机上确认即可登录";
            Status.Foreground = (System.Windows.Media.Brush)FindResource("AuthMuted");
            RefreshButton.IsEnabled = false;
            var feedback = new AlipayWaitFeedback(_bind, (stage, title, detail, busy, received) =>
            {
                if (!Current()) return;
                Status.Text = detail;
                WaitProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
                if (received) { RefreshButton.IsEnabled = false; QrImage.Source = null; QrOverlay.Visibility = Visibility.Visible; OverlayText.Text = title; }
                else if (stage == "loading") OverlayText.Text = title;
            });
            _feedback = feedback;
            try
            {
                var progress = new Progress<string>(state =>
                {
                    if (!Current()) return;
                    feedback.Report(state);
                });
                var (success, message) = await _auth.AuthorizeAlipayAsync(_bind, uri =>
                {
                    if (!Current()) return;
                    QrImage.Source = Controls.AlipayQrImage.Create(uri);
                    QrOverlay.Visibility = Visibility.Collapsed;
                    RefreshButton.IsEnabled = true;
                }, progress, cancellation.Token);
                if (!Current()) return;
                if (success) { AuthorizationSucceeded = true; DialogResult = true; }
                else
                {
                    var expired = message?.Contains("过期") == true || message?.Contains("超时") == true;
                    ShowFailure(expired ? "二维码已过期" : _bind ? "绑定未完成" : "登录未完成", message);
                }
            }
            catch (OperationCanceledException) { }
            catch { if (Current()) ShowFailure("二维码加载失败", "请刷新重试"); }
            finally
            {
                feedback.Dispose();
                if (ReferenceEquals(_feedback, feedback)) { _feedback = null; WaitProgress.Visibility = Visibility.Collapsed; }
                if (ReferenceEquals(_operation, cancellation)) _operation = null;
                cancellation.Dispose();
                if (!_closed && attempt == _attempt) RefreshButton.IsEnabled = true;
            }
        }
        private void ShowFailure(string title, string message)
        {
            _feedback?.Dispose(); WaitProgress.Visibility = Visibility.Collapsed;
            QrImage.Source = null;
            QrOverlay.Visibility = Visibility.Visible;
            OverlayText.Text = title;
            Status.Text = string.IsNullOrWhiteSpace(message) ? "请刷新重试" : message;
            Status.Foreground = (System.Windows.Media.Brush)FindResource("AuthError");
        }
        private void Cancel_Click(object sender, RoutedEventArgs e) { Close(); }
        protected override void OnClosed(EventArgs e) { _closed = true; CancelScan(); base.OnClosed(e); }
    }
}
