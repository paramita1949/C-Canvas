using System;
using System.Net;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Linq;
using ImageColorChanger.Services.Automation;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Window = System.Windows.Window;
using Color = System.Windows.Media.Color;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;

namespace ImageColorChanger.UI
{
    /// <summary>连接界面只呈现状态和用户动作；服务、令牌和业务操作仍由 MainWindow 持有。</summary>
    public partial class CanvasMcpConnectionWindow : Window
    {
        private bool _running;
        public event EventHandler StartRequested;
        public event EventHandler CopyRequested;
        public event EventHandler StopRequested;
        public event EventHandler ResetRequested;
        public string ActiveSection { get; private set; } = "Connection";

        public CanvasMcpConnectionWindow()
        {
            MediaFileDialogTheme.EnsureResources();
            InitializeComponent();
            // 复用整体主题的对比度修正色，主按钮文字也按该实际色计算。
            if (TryFindResource("BrushMediaDialogEmphasis") is SolidColorBrush emphasis)
            {
                var color = emphasis.Color;
                double L(byte channel)
                {
                    double value = channel / 255.0;
                    return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
                }
                double luminance = .2126 * L(color.R) + .7152 * L(color.G) + .0722 * L(color.B);
                Resources["BrushMcpOnEmphasis"] = new SolidColorBrush(luminance > .179 ? Colors.Black : Colors.White);
            }
            else Resources["BrushMcpOnEmphasis"] = System.Windows.Media.Brushes.White;
            GuidePanel.Document = CanvasMcpGuide.CreateDocument();
            Examples.ItemsSource = CanvasMcpGuide.Examples;
            UpdateState(false, null);
            ConnectionNav.IsChecked = true;
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape) return;
                if (ResetConfirmation.Visibility == Visibility.Visible) CancelReset_Click(this, e);
                else Close();
                e.Handled = true;
            };
            Loaded += (_, _) => { if (_running) CopyButton.Focus(); else PowerButton.Focus(); };
        }

        public Func<string, bool, bool> SaveModuleSelection { get; set; }
        private void GuideHost_ScrollChanged(object sender, System.Windows.Controls.ScrollChangedEventArgs e)
        {
            if (sender is not System.Windows.Controls.ScrollViewer host || GuidePanel?.Document == null || host.ViewportWidth <= 0) return;
            // 使用真实视口宽度，避开 FlowDocument 默认页宽造成的大片空白，并随窗口缩放换行。
            if (double.IsNaN(GuidePanel.Document.PageWidth) || Math.Abs(GuidePanel.Document.PageWidth - host.ViewportWidth) > 0.5)
                GuidePanel.Document.PageWidth = host.ViewportWidth;
        }

        public void SetModules(YongMuMcpToolRegistry.ModuleOption[] modules)
        {
            string selectedId = (ModuleList.SelectedItem as YongMuMcpToolRegistry.ModuleOption)?.Id;
            ModuleList.ItemsSource = modules;
            ModuleList.SelectedItem = modules.FirstOrDefault(m => m.Id == selectedId) ?? modules.FirstOrDefault();
            RefreshModuleDetails();
        }
        private void ModuleList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            RefreshModuleDetails();
            ModuleExamplesScroll?.ScrollToHome();
        }
        private void ModuleName_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button { DataContext: YongMuMcpToolRegistry.ModuleOption option })
                ModuleList.SelectedItem = option;
        }
        private void RefreshModuleDetails()
        {
            if (ModuleDetailStatus == null) return;
            var option = ModuleList.SelectedItem as YongMuMcpToolRegistry.ModuleOption;
            if (!Equals(ModuleExamples.Tag, option?.Id))
            {
                ModuleExamples.ItemsSource = option == null ? Array.Empty<CanvasMcpGuide.Example>() : CanvasMcpGuide.GetModuleExamples(option.Id);
                ModuleExamples.Tag = option?.Id;
            }
            ModuleDetailStatus.Text = option == null ? "当前账号没有可显示的功能"
                : !option.Available ? option.UnavailableReason : string.Empty;
            ModuleDetailStatus.Visibility = ModuleDetailStatus.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void Module_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not System.Windows.Controls.Primitives.ToggleButton { DataContext: YongMuMcpToolRegistry.ModuleOption option } box) return;
            if (!option.Available) { box.IsChecked = option.Enabled; ShowFeedback(option.UnavailableReason, true); return; }
            bool enabled = box.IsChecked == true;
            if (SaveModuleSelection?.Invoke(option.Id, enabled) != true)
            {
                box.IsChecked = option.Enabled;
                RefreshModuleDetails();
                return;
            }
            option.Enabled = enabled;
            ConnectionMessage.Text = string.Empty;
            RefreshModuleDetails();
        }

        public void UpdateState(bool running, string endpoint, bool restorePending = false, string[] endpoints = null)
        {
            _running = running;
            StatusBadge.Text = running ? "已启用" : "未启用";
            StatusDot.Fill = running ? new SolidColorBrush(Color.FromRgb(27, 131, 91)) : (System.Windows.Media.Brush)TryFindResource("BrushMediaDialogMuted");
            StartupHint.Text = running ? "下次启动咏慕投影时自动启用。关闭此窗口不会断开连接。"
                : restorePending ? "下次启动仍会尝试启用。也可以取消自动启用。"
                : "启用后下次启动自动恢复。";
            CancelRestoreButton.Visibility = restorePending ? Visibility.Visible : Visibility.Collapsed;
            EndpointBox.Text = string.Join(Environment.NewLine, endpoints ?? (endpoint == null ? Array.Empty<string>() : new[] { endpoint }));
            PowerLabel.Text = running ? "停用" : "启用";
            AutomationProperties.SetName(PowerButton, PowerLabel.Text + " MCP");
            PowerButton.SetResourceReference(StyleProperty, running ? "McpButton" : "McpPrimaryButton");
            CopyButton.IsEnabled = running;
            ConnectionMessage.Text = string.Empty;
        }

        public void ShowFeedback(string message, bool error = false)
        {
            if (ActiveSection == "Modules" && !error) return;
            ConnectionMessage.Text = message;
            if (error) ConnectionMessage.Foreground = new SolidColorBrush(Color.FromRgb(166, 38, 38));
            else ConnectionMessage.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BrushMediaDialogEmphasis");
        }

        private void Power_Click(object sender, RoutedEventArgs e)
        {
            if (_running) StopRequested?.Invoke(this, EventArgs.Empty);
            else StartRequested?.Invoke(this, EventArgs.Empty);
        }
        private void Copy_Click(object sender, RoutedEventArgs e) => CopyRequested?.Invoke(this, EventArgs.Empty);
        private void CopyExample_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: CanvasMcpGuide.Example example }) return;
            try
            {
                System.Windows.Clipboard.SetText(example.Prompt);
                ShowFeedback(example.Topic + "示例已复制，可粘贴到 AI 对话中。");
            }
            catch (System.Runtime.InteropServices.ExternalException) { ShowFeedback("剪贴板正忙，请重新复制。", true); }
        }
        private async void CopyModuleExample_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not System.Windows.Controls.Button { Tag: CanvasMcpGuide.Example example } button || !button.IsEnabled) return;
            try
            {
                System.Windows.Clipboard.SetText(example.Prompt);
                button.Content = "已复制"; button.IsEnabled = false;
                await Task.Delay(1200);
            }
            catch (System.Runtime.InteropServices.ExternalException) { ShowFeedback("复制未完成，请重试。", true); }
            finally { button.Content = "复制"; button.IsEnabled = true; }
        }
        private void Stop_Click(object sender, RoutedEventArgs e) => StopRequested?.Invoke(this, EventArgs.Empty);
        public void SelectSection(string section)
        {
            if (section is not ("Connection" or "Modules" or "Guide" or "Security")) throw new ArgumentException("未知工作台区域。");
            ActiveSection = section;
            ConnectionMessage.Text = string.Empty;
            ContentScroller.Visibility = section == "Connection" ? Visibility.Visible : Visibility.Collapsed;
            ModulesPanel.Visibility = section == "Modules" ? Visibility.Visible : Visibility.Collapsed;
            GuidePanel.Visibility = section == "Guide" ? Visibility.Visible : Visibility.Collapsed;
            SecurityPanel.Visibility = section == "Security" ? Visibility.Visible : Visibility.Collapsed;
            if (section != "Security") HideResetConfirmation();
            var nav = section == "Connection" ? ConnectionNav : section == "Modules" ? ModulesNav : section == "Guide" ? GuideNav : SecurityNav;
            if (nav.IsChecked != true) nav.IsChecked = true;

        }
        private void Navigation_Checked(object sender, RoutedEventArgs e)
        {
            if (ContentScroller != null && sender is System.Windows.Controls.RadioButton button) SelectSection((string)button.Tag);
        }
        private void Reset_Click(object sender, RoutedEventArgs e)
        {
            ResetButton.Visibility = Visibility.Collapsed;
            ResetConfirmation.Visibility = Visibility.Visible;
            CancelResetButton.Focus();
            ResetConfirmation.BringIntoView();
        }
        private void HideResetConfirmation()
        {
            ResetConfirmation.Visibility = Visibility.Collapsed;
            ResetButton.Visibility = Visibility.Visible;
        }
        private void ConfirmReset_Click(object sender, RoutedEventArgs e)
        {
            if (ResetConfirmation.Visibility != Visibility.Visible) return;
            HideResetConfirmation();
            ResetRequested?.Invoke(this, EventArgs.Empty);
            ResetButton.Focus();
        }
        private void CancelReset_Click(object sender, RoutedEventArgs e)
        { HideResetConfirmation(); ResetButton.Focus(); }
        private void Close_Click(object sender, RoutedEventArgs e) => Close();
        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject source)
                for (var current = source; current != null; current = VisualTreeHelper.GetParent(current))
                    if (current is ButtonBase) return;
            if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }
    }
}
