using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using ImageColorChanger.Services;
using MessageBox = System.Windows.MessageBox;
using Color = System.Windows.Media.Color;

namespace ImageColorChanger.UI
{
    /// <summary>
    /// MainWindow 的认证相关功能
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>
        /// 初始化认证服务
        /// </summary>
        private void InitializeAuthService()
        {
            _authModuleController ??= new Modules.AuthModuleController(
                _authService,
                Dispatcher,
                UpdateAuthUI,
                ShowAuthServiceUiMessage,
                ShowAuthServiceClientNotices);

            _authModuleController.Start();
            if (_publicNoticeService == null)
            {
                _publicNoticeService = new PublicNoticeService();
                _publicNoticeService.NoticesReceived += (_, notices) => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_publicNoticeService != null) ShowAuthServiceClientNotices(notices);
                }));
                _publicNoticeService.Start();
                Closed += (_, _) => { _clientNoticeShutdown = true; _publicNoticeService?.Dispose(); _publicNoticeService = null; _clientNoticeListWindow?.Close(); _clientNoticeWindow?.Close(); };
            }

            // 初始化UI状态
            UpdateAuthUI();
        }

        private async Task EnsureAuthInitializedAsync()
        {
            try
            {
                await _authService.InitializeAsync();
            }
            catch (Exception)
            {
                // 初始化失败时维持未登录UI，避免阻断主界面
            }

            UpdateAuthUI();
        }

        private void ShowAuthServiceUiMessage(UiMessageEventArgs e)
        {
            var image = e.Level switch
            {
                UiMessageLevel.Error => MessageBoxImage.Error,
                UiMessageLevel.Warning => MessageBoxImage.Warning,
                _ => MessageBoxImage.Information
            };

            MessageBox.Show(
                e.Message ?? string.Empty,
                string.IsNullOrWhiteSpace(e.Title) ? "提示" : e.Title,
                MessageBoxButton.OK,
                image);
        }

        private readonly System.Collections.Generic.Dictionary<string, ClientNoticeDisplayItem> _pendingClientNotices = new(StringComparer.Ordinal);
        private readonly System.Collections.Generic.Dictionary<string, ClientNoticeDisplayItem> _clientNoticeHistory = new(StringComparer.Ordinal);
        private System.Windows.Threading.DispatcherTimer _clientNoticeTimer;
        private NoticePagerWindow _clientNoticeWindow;
        private NoticeCenterWindow _clientNoticeListWindow;
        private bool _clientNoticeShutdown;
        private readonly System.Collections.Generic.HashSet<string> _dismissedUrgentNoticeKeys = new(StringComparer.Ordinal);
        private string _noticeUsername;
        private PublicNoticeService _publicNoticeService;

        private void ClearAccountClientNotices()
        {
            foreach (var key in _pendingClientNotices.Where(p => !p.Value.IsPublic).Select(p => p.Key).ToList()) _pendingClientNotices.Remove(key);
            foreach (var key in _clientNoticeHistory.Where(p => !p.Value.IsPublic).Select(p => p.Key).ToList())
            { _clientNoticeHistory.Remove(key); _readClientNoticeKeys.Remove(key); _dismissedUrgentNoticeKeys.Remove(key); }
            if (_clientNoticeWindow?.CurrentNoticeIsPublic == false) _clientNoticeWindow.Close();
        }

        private void ShowAuthServiceClientNotices(ClientNoticesEventArgs e)
        {
            if (e == null || _clientNoticeShutdown) return;
            if (!e.IsPublic && _noticeUsername != _authService.Username)
            {
                ClearAccountClientNotices();
                _noticeUsername = _authService.Username;
                _userCenterHardwareId = null; _userCenterStatus = null;
            }
            var active = new System.Collections.Generic.HashSet<string>(e.ActiveNoticeKeys ?? new(), StringComparer.Ordinal);
            foreach (var key in _pendingClientNotices.Where(p => p.Value.IsPublic == e.IsPublic && !active.Contains(p.Key)).Select(p => p.Key).ToList()) _pendingClientNotices.Remove(key);
            if (e.IsPublic)
            {
                foreach (var key in _clientNoticeHistory.Where(p => p.Value.IsPublic && !active.Contains(p.Key)).Select(p => p.Key).ToList())
                { _clientNoticeHistory.Remove(key); _readClientNoticeKeys.Remove(key); _dismissedUrgentNoticeKeys.Remove(key); }
                if (_clientNoticeWindow?.CurrentNoticeIsPublic == true && !active.Contains(_clientNoticeWindow.CurrentNoticeKey)) _clientNoticeWindow.Close();
            }
            foreach (var item in e.Items ?? new())
            {
                if (item == null || (!item.IsPublic && item.Username != _authService.Username) || string.IsNullOrWhiteSpace(item.NoticeKey)) continue;
                if (_pendingClientNotices.Count < 100 || _pendingClientNotices.ContainsKey(item.NoticeKey)) _pendingClientNotices[item.NoticeKey] = item;
                _clientNoticeHistory[item.NoticeKey] = item;
            }
            while (_clientNoticeHistory.Count > 100) _clientNoticeHistory.Remove(_clientNoticeHistory.Keys.First());
            EnsureClientNoticeTimer();
            UpdateClientNoticeButton();
            TryDisplayClientNotice();
        }

        private void EnsureClientNoticeTimer()
        {
            if (_clientNoticeTimer == null)
            {
                _clientNoticeTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                _clientNoticeTimer.Tick += (_, _) => TryDisplayClientNotice();
                Closed += (_, _) => { _clientNoticeTimer.Stop(); _pendingClientNotices.Clear(); _clientNoticeWindow?.Close(); };
            }
            if (_pendingClientNotices.Count > 0 || _clientNoticeWindow != null) _clientNoticeTimer.Start(); else _clientNoticeTimer.Stop();
        }
        private bool ClientNoticeBusy() => _projectionManager?.IsProjectionActive == true || _playbackViewModel?.IsPlaying == true ||
            _videoPlayerManager?.IsPlaying == true || TextEditorPanel?.Visibility == Visibility.Visible || _scoreCanvas != null || _scoreCanvasPreparing != null;

        private void TryDisplayClientNotice()
        {
            if (_clientNoticeShutdown || !IsLoaded) return;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var key in _pendingClientNotices.Where(p => (!p.Value.IsPublic && (p.Value.Username != _authService.Username || !_authService.IsAuthenticated)) || p.Value.ExpiresAt > 0 && p.Value.ExpiresAt <= now).Select(p => p.Key).ToList()) _pendingClientNotices.Remove(key);
            UpdateClientNoticeButton();
            var next = _pendingClientNotices.Values.Where(n => n.ShouldInterrupt() && !_dismissedUrgentNoticeKeys.Contains(n.NoticeKey))
                .OrderByDescending(n => n.Content?.Priority ?? 0).FirstOrDefault();
            if (_clientNoticeWindow != null)
            {
                if (!_clientNoticeWindow.CurrentNoticeIsPublic && (!_authService.IsAuthenticated || _noticeUsername != _authService.Username)) { _clientNoticeWindow.Close(); return; }
                if (_clientNoticeHistory.TryGetValue(_clientNoticeWindow.CurrentNoticeKey ?? "", out var current) && current.ExpiresAt > 0 && current.ExpiresAt <= now) { _clientNoticeWindow.Close(); return; }
                if (next == null || _clientNoticeWindow.CurrentNoticeIsUrgent) return;
                // An urgent notification preempts an ordinary detail view, not another urgent view.
                _clientNoticeWindow.Close();
            }
            if (next == null) { EnsureClientNoticeTimer(); return; }
            UserCenter?.ClosePanel(false);
            var window = CreateClientNoticeWindow(new[] { next }, true);
            TrackClientNoticeWindow(window);
            window.Show(); window.Activate();
            EnsureClientNoticeTimer();
        }
        private NoticePagerWindow CreateClientNoticeWindow(System.Collections.Generic.IEnumerable<ClientNoticeDisplayItem> items, bool interrupt = false)
        {
            var window = new NoticePagerWindow(items.Select(item => new NoticePagerWindow.NoticeDisplayItem
            { Title = item.Title, Message = item.Message, Source = WithUserCenterReadState(item) }))
            { ShowActivated = true, Topmost = interrupt };
            if (interrupt) window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            else window.Owner = _clientNoticeListWindow?.IsVisible == true ? _clientNoticeListWindow : this;
            window.BackRequested += (_, _) => OpenUserCenterNoticeCenter();
            return window;
        }
        private void TrackClientNoticeWindow(NoticePagerWindow window)
        {
            _clientNoticeWindow = window;
            window.Closed += (_, _) =>
            {
                var key = window.CurrentNoticeKey;
                if (!window.WasSnoozed && key != null)
                {
                    _pendingClientNotices.Remove(key);
                    if (window.CurrentNoticeIsUrgent && window.WasDismissedByUser) _dismissedUrgentNoticeKeys.Add(key);
                }
                if (ReferenceEquals(_clientNoticeWindow, window)) _clientNoticeWindow = null;
                UpdateClientNoticeButton(); EnsureClientNoticeTimer();
                if (!_clientNoticeShutdown) Dispatcher.BeginInvoke(new Action(TryDisplayClientNotice));
            };
        }

        private void UpdateClientNoticeButton() => RefreshUserCenter();

        /// <summary>
        /// 更新认证UI状态
        /// </summary>
        private void UpdateAuthUI()
        {
            if (!_authService.IsAuthenticated)
            {
                ClearAccountClientNotices(); EnsureClientNoticeTimer();
                _noticeUsername = null; _userCenterHardwareId = null; _userCenterStatus = null; UserCenter?.ClosePanel(false); UpdateClientNoticeButton();
            }
            RefreshUserCenter();

            RefreshPremiumFeatureUi();

            // 窗口标题由 XAML 设置，无需在代码中修改
        }

        /// <summary>
        /// 用户按钮点击事件
        /// </summary>
        private void OpenUserLogin()
        {
            var loginWindow = new LoginWindow(_mainWindowServices.GetRequired<Services.Interfaces.IAuthFacade>()) { Owner = this };
            loginWindow.ShowDialog();
            UpdateAuthUI();
        }

        private void OpenPaymentWindowFromUserMenu(Window ownerWindow)
        {
            try
            {
                ContactWindow.ShowMembership(ownerWindow ?? this);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"打开续费窗口失败: {ex.Message}", "错误",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        
        private System.Windows.Controls.Button CreateStyledButton(string text, Color bgColor)
        {
            var button = new System.Windows.Controls.Button
            {
                Content = text,
                Width = 140,
                Height = 40,
                FontSize = 15,
                FontWeight = FontWeights.Medium,
                Margin = new Thickness(8, 0, 8, 0),
                Background = new SolidColorBrush(bgColor),
                Foreground = System.Windows.Media.Brushes.White,
                BorderThickness = new Thickness(0),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            
            // 保存原始颜色
            var originalColor = bgColor;
            
            // 计算悬停时的颜色（变暗20%）
            var hoverColor = Color.FromRgb(
                (byte)(bgColor.R * 0.8),
                (byte)(bgColor.G * 0.8),
                (byte)(bgColor.B * 0.8)
            );
            
            // 添加鼠标进入事件（悬停变色）
            button.MouseEnter += (s, e) =>
            {
                button.Background = new SolidColorBrush(hoverColor);
            };
            
            // 添加鼠标离开事件（恢复原色）
            button.MouseLeave += (s, e) =>
            {
                button.Background = new SolidColorBrush(originalColor);
            };
            
            // 添加圆角样式
            var template = new System.Windows.Controls.ControlTemplate(typeof(System.Windows.Controls.Button));
            var border = new System.Windows.FrameworkElementFactory(typeof(System.Windows.Controls.Border));
            border.SetValue(System.Windows.Controls.Border.CornerRadiusProperty, new System.Windows.CornerRadius(8));
            border.SetValue(System.Windows.Controls.Border.BackgroundProperty, new System.Windows.TemplateBindingExtension(System.Windows.Controls.Control.BackgroundProperty));
            
            var contentPresenter = new System.Windows.FrameworkElementFactory(typeof(System.Windows.Controls.ContentPresenter));
            contentPresenter.SetValue(System.Windows.Controls.ContentPresenter.HorizontalAlignmentProperty, System.Windows.HorizontalAlignment.Center);
            contentPresenter.SetValue(System.Windows.Controls.ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            
            border.AppendChild(contentPresenter);
            template.VisualTree = border;
            button.Template = template;
            
            return button;
        }
        
        /// <summary>
        /// 解绑设备（带二次确认）
        /// </summary>
        private void UnbindDeviceWithConfirm()
        {
            var resetCount = _authService.ResetDeviceCount;
            
            if (resetCount <= 0)
            {
                MessageBox.Show(
                    "解绑次数已用完，无法解绑设备。\n请联系管理员。",
                    "无法解绑",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }
            
            // 二次确认
            var confirmResult = MessageBox.Show($"确认解绑设备\n\n" +
                $"解绑后将会：\n" +
                $"• 清除所有已绑定的设备\n" +
                $"• 当前账号自动退出登录\n" +
                $"• 需要重新登录使用\n\n" +
                $"剩余解绑次数：{resetCount} 次\n" +
                $"解绑后剩余：{resetCount - 1} 次\n\n" +
                $"确定要解绑设备吗？",
                "二次确认",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            
            if (confirmResult == MessageBoxResult.Yes)
            {
                UnbindDevice();
            }
        }

        /// <summary>
        /// 设备解绑（重置绑定设备）
        /// </summary>
        private async void UnbindDevice()
        {
            #if DEBUG
            System.Diagnostics.Debug.WriteLine($" [UnbindDevice] 开始解绑流程");
            #endif
            
            // 要求输入密码确认
            var passwordDialog = new System.Windows.Window
            {
                Title = " 密码确认",
                Width = 460,
                Height = 260,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                Background = new SolidColorBrush(Color.FromRgb(245, 245, 245))
            };
            
            var mainPanel = new System.Windows.Controls.StackPanel
            {
                Margin = new Thickness(0)
            };
            
            // 标题栏
            var headerPanel = new System.Windows.Controls.Border
            {
                Background = new System.Windows.Media.LinearGradientBrush(
                    Color.FromRgb(220, 53, 69),
                    Color.FromRgb(189, 46, 60),
                    90),
                Padding = new Thickness(20, 15, 20, 15)
            };
            
            var headerText = new System.Windows.Controls.TextBlock
            {
                Text = " 密码验证",
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Foreground = System.Windows.Media.Brushes.White
            };
            headerPanel.Child = headerText;
            mainPanel.Children.Add(headerPanel);
            
            // 内容区域
            var contentPanel = new System.Windows.Controls.StackPanel
            {
                Margin = new Thickness(25, 20, 25, 20)
            };
            
            // 提示文本
            var promptText = new System.Windows.Controls.TextBlock
            {
                Text = " 解绑设备需要验证您的账号密码",
                FontSize = 14,
                Foreground = new SolidColorBrush(Color.FromRgb(100, 100, 100)),
                Margin = new Thickness(0, 0, 0, 15)
            };
            contentPanel.Children.Add(promptText);
            
            // 密码输入框容器
            var passwordContainer = new System.Windows.Controls.Border
            {
                Background = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(200, 200, 200)),
                BorderThickness = new Thickness(2),
                CornerRadius = new System.Windows.CornerRadius(6),
                Padding = new Thickness(12, 8, 12, 8),
                Margin = new Thickness(0, 0, 0, 20)
            };
            
            var passwordBox = new System.Windows.Controls.PasswordBox
            {
                FontSize = 15,
                Height = 35,
                BorderThickness = new Thickness(0),
                Background = System.Windows.Media.Brushes.Transparent,
                PasswordChar = '●'
            };
            
            // 密码框获得焦点时改变边框颜色
            passwordBox.GotFocus += (s, e) =>
            {
                passwordContainer.BorderBrush = new SolidColorBrush(Color.FromRgb(220, 53, 69));
                passwordContainer.BorderThickness = new Thickness(2);
            };
            
            passwordBox.LostFocus += (s, e) =>
            {
                passwordContainer.BorderBrush = new SolidColorBrush(Color.FromRgb(200, 200, 200));
                passwordContainer.BorderThickness = new Thickness(2);
            };
            
            passwordContainer.Child = passwordBox;
            contentPanel.Children.Add(passwordContainer);
            
            // 按钮区域
            var buttonPanel = new System.Windows.Controls.StackPanel
            {
                Orientation = System.Windows.Controls.Orientation.Horizontal,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            };
            
            var okButton = CreateStyledButton("确认解绑", Color.FromRgb(220, 53, 69));
            okButton.Width = 120;
            okButton.Height = 38;
            
            var cancelButton = CreateStyledButton("取消", Color.FromRgb(108, 117, 125));
            cancelButton.Width = 120;
            cancelButton.Height = 38;
            
            bool? dialogResult = null;
            okButton.Click += (s, e) => { dialogResult = true; passwordDialog.Close(); };
            cancelButton.Click += (s, e) => { dialogResult = false; passwordDialog.Close(); };
            
            // 支持回车确认
            passwordBox.KeyDown += (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Enter)
                {
                    dialogResult = true;
                    passwordDialog.Close();
                }
            };
            
            buttonPanel.Children.Add(cancelButton);
            buttonPanel.Children.Add(okButton);
            contentPanel.Children.Add(buttonPanel);
            
            mainPanel.Children.Add(contentPanel);
            passwordDialog.Content = mainPanel;
            
            // 窗口加载后自动聚焦到密码框
            passwordDialog.Loaded += (s, e) => passwordBox.Focus();
            
            passwordDialog.ShowDialog();
            
            if (dialogResult != true || string.IsNullOrEmpty(passwordBox.Password))
            {
                #if DEBUG
                System.Diagnostics.Debug.WriteLine($" [UnbindDevice] 用户取消或密码为空");
                #endif
                return;
            }
            
            #if DEBUG
            System.Diagnostics.Debug.WriteLine($" [UnbindDevice] 调用 ResetDevicesAsync");
            #endif
            
            // 创建加载提示窗口
            var loadingWindow = new System.Windows.Window
            {
                Title = "正在解绑",
                Width = 400,
                Height = 180,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                ResizeMode = ResizeMode.NoResize,
                WindowStyle = WindowStyle.None,
                Background = new SolidColorBrush(Color.FromRgb(245, 245, 245)),
                AllowsTransparency = true
            };
            
            var loadingPanel = new System.Windows.Controls.StackPanel
            {
                Margin = new Thickness(30),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                VerticalAlignment = System.Windows.VerticalAlignment.Center
            };
            
            // 加载动画（使用Unicode旋转字符模拟）
            var loadingText = new System.Windows.Controls.TextBlock
            {
                Text = "⏳",
                FontSize = 48,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 15)
            };
            
            var messageText = new System.Windows.Controls.TextBlock
            {
                Text = "正在解绑设备，请稍候...\n最长可能需要30秒",
                FontSize = 14,
                TextAlignment = System.Windows.TextAlignment.Center,
                Foreground = new SolidColorBrush(Color.FromRgb(100, 100, 100)),
                TextWrapping = System.Windows.TextWrapping.Wrap
            };
            
            loadingPanel.Children.Add(loadingText);
            loadingPanel.Children.Add(messageText);
            
            var loadingBorder = new System.Windows.Controls.Border
            {
                Background = System.Windows.Media.Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(220, 53, 69)),
                BorderThickness = new Thickness(2),
                CornerRadius = new System.Windows.CornerRadius(10),
                Child = loadingPanel
            };
            
            loadingWindow.Content = loadingBorder;
            
            // 简单的旋转动画
            var rotateTransform = new System.Windows.Media.RotateTransform();
            loadingText.RenderTransform = rotateTransform;
            loadingText.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
            
            var rotateAnimation = new System.Windows.Media.Animation.DoubleAnimation
            {
                From = 0,
                To = 360,
                Duration = TimeSpan.FromSeconds(2),
                RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever
            };
            
            loadingWindow.Loaded += (s, e) =>
            {
                rotateTransform.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, rotateAnimation);
            };
            
            // 异步显示加载窗口并执行解绑
            loadingWindow.Show();
            
            try
            {
                // 执行解绑
                var (success, message, remaining) = await _authService.ResetDevicesAsync(passwordBox.Password);
                
                // 关闭加载窗口
                loadingWindow.Close();
                
                #if DEBUG
                System.Diagnostics.Debug.WriteLine($" [UnbindDevice] ResetDevicesAsync 返回:");
                System.Diagnostics.Debug.WriteLine($"   success: {success}");
                System.Diagnostics.Debug.WriteLine($"   message: {message}");
                System.Diagnostics.Debug.WriteLine($"   remaining: {remaining}");
                #endif
                
                if (success)
                {
                    // 解绑成功，自动退出登录
                    MessageBox.Show($"{message}\n\n剩余解绑次数：{remaining}次\n\n当前账号已自动退出，请重新登录。",
                        "解绑成功",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    
                    // 自动退出登录
                    _authService.Logout();
                    UpdateAuthUI();
                }
                else
                {
                    MessageBox.Show($"{message}",
                        "解绑失败",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                // 关闭加载窗口
                loadingWindow.Close();
                
                #if DEBUG
                System.Diagnostics.Debug.WriteLine($" [UnbindDevice] 异常: {ex.Message}");
                #endif
                
                MessageBox.Show($"解绑过程中发生错误：{ex.Message}",
                    "解绑失败",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// 清理认证服务
        /// </summary>
        private void CleanupAuthService()
        {
            _authModuleController?.Dispose();
            _authModuleController = null;
        }
    }
}




