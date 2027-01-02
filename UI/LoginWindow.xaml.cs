using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Navigation;
using ImageColorChanger.Services;
using ImageColorChanger.Services.Interfaces;

namespace ImageColorChanger.UI
{
    public partial class LoginWindow : Window
    {
        private readonly IAuthFacade _authFacade;
        private System.Threading.CancellationTokenSource _scanCancellation;
        private long _scanAttempt;
        private bool _loaded;
        private bool _closed;
        private System.Threading.Tasks.TaskCompletionSource<Services.Auth.AlipayAccountChoice> _accountChoice;
        private long _nextScanRefreshAt;
        private AlipayWaitFeedback _scanFeedback;
        public bool LoginSuccess { get; private set; }

        public LoginWindow(IAuthFacade authFacade)
        {
            _authFacade = authFacade ?? throw new ArgumentNullException(nameof(authFacade));
            InitializeComponent();
            LoginSuccess = false;

            // 订阅服务器切换事件
            _authFacade.ServerSwitching += OnServerSwitching;
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            _loaded = true;
            CheckForUpdateNotification();
            if (LoginModes.SelectedIndex == 0) _ = BeginScanAsync();
            else UsernameTextBox.Focus();
        }

        protected override void OnClosed(EventArgs e)
        {
            _closed = true;
            CancelScan();
            // 取消订阅事件
            _authFacade.ServerSwitching -= OnServerSwitching;
            base.OnClosed(e);
        }

        /// <summary>
        /// 服务器切换事件处理
        /// </summary>
        private void OnServerSwitching(object sender, ServerSwitchEventArgs e)
        {
            // 在UI线程上更新状态
            Dispatcher.Invoke(() =>
            {
                if (!_closed && LoginModes.SelectedIndex == 1) ShowStatus(e.Message, isError: false);
            });
        }
        
        /// <summary>
        /// 检查更新通知
        /// </summary>
        private void CheckForUpdateNotification()
        {
            try
            {
                var versionInfo = UpdateService.GetLastCheckedVersionInfo();
                if (versionInfo != null)
                {
                    // 显示更新通知文字
                    UpdateVersionRun.Text = $"V{versionInfo.Version}";
                    UpdateNotificationText.Visibility = System.Windows.Visibility.Visible;
#if DEBUG
                    System.Diagnostics.Debug.WriteLine($"[LoginWindow] 显示更新提示: V{versionInfo.Version}");
#endif
                }
            }
            catch (Exception)
            {
#if DEBUG
                // 静默失败，不影响用户登录体验
#endif
            }
        }
        
        /// <summary>
        /// 点击更新按钮
        /// </summary>
        private void BtnShowUpdate_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var versionInfo = UpdateService.GetLastCheckedVersionInfo();
                if (versionInfo != null)
                {
                    var updateWindow = new UpdateWindow(versionInfo);
                    updateWindow.Owner = this;
                    updateWindow.ShowDialog();
                }
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"打开更新窗口失败: {ex.Message}", "错误", 
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void LoginButton_Click(object sender, RoutedEventArgs e)
        {
            if (!LoginButton.IsEnabled) return;
            var username = UsernameTextBox.Text.Trim();
            var password = PasswordBox.Password;

            // 验证输入
            if (string.IsNullOrEmpty(username))
            {
                ShowStatus("请输入账号", isError: true);
                UsernameTextBox.Focus();
                return;
            }

            if (string.IsNullOrEmpty(password))
            {
                ShowStatus("请输入密码", isError: true);
                PasswordBox.Focus();
                return;
            }

            // 显示登录中状态
            ShowStatus("正在登录…", isError: false);
            LoginButton.IsEnabled = false;
            LoginModes.IsEnabled = false;

            try
            {
                // 设置超时：60秒
                var loginTask = _authFacade.LoginAsync(username, password);
                var timeoutTask = System.Threading.Tasks.Task.Delay(60000); // 60秒超时

                var completedTask = await System.Threading.Tasks.Task.WhenAny(loginTask, timeoutTask);

                if (completedTask == timeoutTask)
                {
                    // 超时
                    ShowStatus("连接超时：网络不佳或服务器无响应，请检查网络后重试", isError: true);
                    return;
                }

                // 获取登录结果
                var (success, message) = await loginTask;
                if (_closed) return;

                if (success)
                {
                    LoginSuccess = true;
                    ShowStatus("登录成功", isError: false);
                    
                    // 延迟关闭窗口，让用户看到成功消息
                    await System.Threading.Tasks.Task.Delay(1000);
                    if (_closed) return;
                    DialogResult = true;
                    Close();
                }
                else
                {
                    ShowStatus(message, isError: true);

                    if (string.Equals(_authFacade.LastAuthFailureReason, "expired", StringComparison.Ordinal))
                    {
#if DEBUG
                        System.Diagnostics.Debug.WriteLine("[LoginWindow] 检测到账号过期，自动打开付费窗口");
#endif
                        OpenPaymentWindow();
                    }
                }
            }
            catch (System.Net.Http.HttpRequestException)
            {
                // 网络请求异常
                ShowStatus("连接失败，请检查网络后重试", isError: true);
            }
            catch (System.Threading.Tasks.TaskCanceledException)
            {
                // 任务取消或超时
                ShowStatus("请求超时：服务器响应太慢，请稍后重试", isError: true);
            }
            catch (Exception ex)
            {
                ShowStatus($"登录异常：{ex.Message}", isError: true);
                #if DEBUG
                System.Diagnostics.Debug.WriteLine($" [登录] 未知异常: {ex}");
                #endif
            }
            finally
            {
                if (!_closed) { LoginButton.IsEnabled = true; LoginModes.IsEnabled = true; }
            }
        }

        private void LoginModes_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!_loaded || _closed || !ReferenceEquals(e.Source, LoginModes)) return;
            if (LoginModes.SelectedIndex == 0) _ = BeginScanAsync();
            else { CancelScan(); Height = 608; UsernameTextBox.Focus(); }
        }

        private void ScanRetry_Click(object sender, RoutedEventArgs e)
        {
            if (_closed || LoginModes.SelectedIndex != 0 || !ScanRefreshButton.IsEnabled
                || Environment.TickCount64 < _nextScanRefreshAt) return;
            _ = BeginScanAsync();
        }

        private void SetScanRefreshEnabled(bool enabled)
        {
            ScanRefreshButton.IsEnabled = ScanRescanButton.IsEnabled = ScanRetryButton.IsEnabled = enabled;
        }

        private void CancelScan()
        {
            _scanFeedback?.Dispose(); _scanFeedback = null;
            if (ScanWaitProgress != null) ScanWaitProgress.Visibility = Visibility.Collapsed;
            if (ScanChoiceProgress != null) ScanChoiceProgress.Visibility = Visibility.Collapsed;
            _scanAttempt++;
            _scanCancellation?.Cancel();
            if (ScanQrImage != null) ScanQrImage.Source = null;
            _accountChoice?.TrySetCanceled();
            _accountChoice = null;
            if (ScanExistingPassword != null) ScanExistingPassword.Clear();
        }

        private async System.Threading.Tasks.Task BeginScanAsync()
        {
            if (_closed || LoginModes.SelectedIndex != 0) return;
            _nextScanRefreshAt = Environment.TickCount64 + 2000;
            SetScanRefreshEnabled(false);
            CancelScan();
            var attempt = _scanAttempt;
            var cancellation = new System.Threading.CancellationTokenSource(); _scanCancellation = cancellation;
            bool Current() => !_closed && attempt == _scanAttempt && LoginModes.SelectedIndex == 0 && !cancellation.IsCancellationRequested;
            ScanQrImage.Source = null;
            ScanCodePanel.Visibility = Visibility.Visible;
            ScanChoicePanel.Visibility = Visibility.Collapsed;
            Height = 608;
            ScanOverlay.Visibility = Visibility.Visible;
            ScanOverlayText.Text = "正在加载二维码";
            ScanRefreshButton.Visibility = Visibility.Visible;
            ScanRetryButton.Visibility = Visibility.Collapsed;
            ScanStatusText.Text = "在手机上确认即可登录";
            ScanStatusText.Foreground = (System.Windows.Media.Brush)FindResource("AuthMuted");
            var feedback = new AlipayWaitFeedback(false, (stage, title, detail, busy, received) =>
            {
                if (!Current()) return;
                ScanStatusText.Text = detail;
                ScanWaitProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
                if (ScanChoicePanel.Visibility == Visibility.Visible && stage == "completing")
                {
                    ScanChoiceProgress.Visibility = Visibility.Visible;
                    if (ScanExistingFields.Visibility == Visibility.Visible) ScanChoiceMessage.Text = detail;
                    else { ScanChoiceBusy.Visibility = Visibility.Visible; ScanChoiceBusy.Text = detail; }
                }
                if (received) { SetScanRefreshEnabled(false); ScanQrImage.Source = null; ScanOverlay.Visibility = Visibility.Visible; ScanOverlayText.Text = title; }
                else if (stage == "loading") ScanOverlayText.Text = title;
            });
            _scanFeedback = feedback;
            try
            {
                var progress = new Progress<string>(state =>
                {
                    if (!Current()) return;
                    feedback.Report(state);
                });
                var result = await _authFacade.ScanAlipayAsync(uri =>
                {
                    if (!Current()) return;
                    ScanQrImage.Source = Controls.AlipayQrImage.Create(uri);
                    ScanOverlay.Visibility = Visibility.Collapsed;
                    SetScanRefreshEnabled(true);
                }, progress, ChooseScanAccountAsync, cancellation.Token);
                if (!Current()) return;
                if (result.success)
                {
                    LoginSuccess = true;
                    DialogResult = true;
                }
                else
                {
                    var expired = result.message?.Contains("过期") == true || result.message?.Contains("超时") == true;
                    ShowScanFailure(expired ? "二维码已过期" : "登录未完成",
                        result.message?.Contains("尚未启用") == true || result.message?.Contains("未就绪") == true
                            ? "扫码登录暂未启用，可切换账号登录" : string.IsNullOrWhiteSpace(result.message) ? "请刷新重试，或切换账号登录" : result.message);
                }
            }
            catch (OperationCanceledException) { }
            catch { if (Current()) ShowScanFailure("二维码加载失败", "请刷新重试，或切换账号登录"); }
            finally
            {
                feedback.Dispose();
                if (ReferenceEquals(_scanFeedback, feedback)) { _scanFeedback = null; ScanWaitProgress.Visibility = ScanChoiceProgress.Visibility = Visibility.Collapsed; }
                if (ReferenceEquals(_scanCancellation, cancellation)) _scanCancellation = null;
                cancellation.Dispose();
            }
        }

        private void ShowScanFailure(string title, string message)
        {
            _scanFeedback?.Dispose(); ScanWaitProgress.Visibility = Visibility.Collapsed;
            ScanChoiceProgress.Visibility = Visibility.Collapsed;
            ScanChoicePanel.Visibility = Visibility.Collapsed;
            ScanCodePanel.Visibility = Visibility.Visible;
            Height = 608;
            ScanQrImage.Source = null;
            ScanOverlay.Visibility = Visibility.Visible;
            ScanOverlayText.Text = title;
            ScanRetryButton.Visibility = Visibility.Visible;
            ScanRefreshButton.Visibility = Visibility.Collapsed;
            SetScanRefreshEnabled(true);
            ScanStatusText.Text = message;
        }

        private async System.Threading.Tasks.Task<Services.Auth.AlipayAccountChoice> ChooseScanAccountAsync(string message,
            System.Threading.CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _scanFeedback?.Report("choosing"); ScanWaitProgress.Visibility = Visibility.Collapsed;
            ScanChoiceProgress.Visibility = Visibility.Collapsed;
            ScanQrImage.Source = null;
            ScanCodePanel.Visibility = Visibility.Collapsed;
            ScanChoicePanel.Visibility = Visibility.Visible;
            SetScanRefreshEnabled(true);
            ScanCreateButton.IsEnabled = ScanExistingButton.IsEnabled = ScanLinkButton.IsEnabled = true;
            ScanChoiceMessage.Text = message;
            ScanExistingPassword.Clear();
            var retry = !string.IsNullOrEmpty(message);
            Height = retry ? 608 : 448;
            ScanChoiceBusy.Visibility = Visibility.Collapsed;
            ScanExistingFields.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
            ScanCreateButton.Visibility = ScanExistingButton.Visibility = retry ? Visibility.Collapsed : Visibility.Visible;
            var completion = new System.Threading.Tasks.TaskCompletionSource<Services.Auth.AlipayAccountChoice>(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
            _accountChoice = completion;
            if (retry) ScanExistingPassword.Focus(); else ScanCreateButton.Focus();
            using var registration = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
            try { return await completion.Task; }
            finally { if (ReferenceEquals(_accountChoice, completion)) _accountChoice = null; }
        }

        private void ScanCreate_Click(object sender, RoutedEventArgs e)
            => SubmitScanChoice(new Services.Auth.AlipayAccountChoice { Choice = "create" });

        private void ScanExisting_Click(object sender, RoutedEventArgs e)
        {
            Height = 608;
            ScanCreateButton.Visibility = ScanExistingButton.Visibility = Visibility.Collapsed;
            ScanExistingFields.Visibility = Visibility.Visible;
            ScanExistingUsername.Focus();
        }

        private void ScanChoiceBack_Click(object sender, RoutedEventArgs e)
        {
            Height = 448;
            ScanExistingPassword.Clear();
            ScanChoiceMessage.Text = "";
            ScanExistingFields.Visibility = Visibility.Collapsed;
            ScanCreateButton.Visibility = ScanExistingButton.Visibility = Visibility.Visible;
            ScanCreateButton.Focus();
        }

        private void ScanLink_Click(object sender, RoutedEventArgs e)
        {
            if (!ScanLinkButton.IsEnabled) return;
            if (string.IsNullOrWhiteSpace(ScanExistingUsername.Text)) { ScanChoiceMessage.Text = "请输入账号"; ScanExistingUsername.Focus(); return; }
            if (string.IsNullOrEmpty(ScanExistingPassword.Password)) { ScanChoiceMessage.Text = "请输入密码"; ScanExistingPassword.Focus(); return; }
            var choice = new Services.Auth.AlipayAccountChoice { Choice = "existing", Username = ScanExistingUsername.Text.Trim(), Password = ScanExistingPassword.Password };
            ScanExistingPassword.Clear();
            SubmitScanChoice(choice);
        }

        private void ScanExistingPassword_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Enter) { e.Handled = true; ScanLink_Click(sender, e); }
        }

        private void SubmitScanChoice(Services.Auth.AlipayAccountChoice choice)
        {
            if (_closed || _accountChoice == null || !_accountChoice.TrySetResult(choice)) { choice.Password = null; return; }
            ScanCreateButton.IsEnabled = ScanExistingButton.IsEnabled = ScanLinkButton.IsEnabled = false;
            SetScanRefreshEnabled(false);
            ScanChoiceBusy.Visibility = ScanExistingFields.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            ScanChoiceMessage.Text = "正在登录…";
            _scanFeedback?.Report("completing");
        }

        private void RegisterButton_Click(object sender, RoutedEventArgs e)
        {
            // 打开注册窗口
            var registerWindow = new RegisterWindow(_authFacade)
            {
                Owner = this
            };

            var result = registerWindow.ShowDialog();

            if (result == true && registerWindow.RegisterSuccess)
            {
                // 注册成功，显示提示信息
                ShowStatus(
                    string.IsNullOrWhiteSpace(registerWindow.RegisterSuccessMessage)
                        ? "注册成功，请直接登录。"
                        : registerWindow.RegisterSuccessMessage,
                    isError: false);
            }
        }

        private void PaymentButton_Click(object sender, RoutedEventArgs e)
        {
            OpenPaymentWindow();
        }

        private void Website_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo("https://yongmu.com.cn") { UseShellExecute = true }); }
            catch { ShowStatus("官网未打开，请稍后重试", isError: true); }
        }

        private void OpenPaymentWindow()
        {
            try
            {
                // 打开联系窗口（显示微信二维码和付费信息）
                ContactWindow.ShowMembership(this);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"打开窗口失败: {ex.Message}", "错误", 
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void PasswordBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                LoginButton_Click(sender, e);
            }
        }

        private void ShowStatus(string message, bool isError)
        {
            StatusText.Text = message;
            StatusText.Foreground = (System.Windows.Media.Brush)FindResource(isError ? "AuthError" : "AuthSuccess");
            StatusText.Visibility = Visibility.Visible;
        }

        private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            try
            {
                // 使用默认浏览器打开链接
                Process.Start(new ProcessStartInfo
                {
                    FileName = e.Uri.AbsoluteUri,
                    UseShellExecute = true
                });
                e.Handled = true;
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"无法打开浏览器: {ex.Message}", "错误", 
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ForgotPassword_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // 打开密码重置窗口
                var resetWindow = new ResetPasswordWindow(_authFacade)
                {
                    Owner = this
                };

                var result = resetWindow.ShowDialog();

                if (result == true)
                {
                    // 密码重置成功，显示提示信息
                    ShowStatus("密码已重置，请使用新密码登录", isError: false);
                }
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"打开窗口失败: {ex.Message}", "错误", 
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}


