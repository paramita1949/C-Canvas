using System;
using System.Linq;
using System.Net;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Window = System.Windows.Window;
using Color = System.Windows.Media.Color;
using ImageColorChanger.Services.Automation;
using System.Windows.Media.Animation;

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
        public IPAddress SelectedAddress => NetworkCombo.SelectedItem as IPAddress;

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
            GuideViewer.Document = CanvasMcpGuide.CreateDocument();
            ConnectionNav.IsChecked = true;
            NetworkCombo.SelectionChanged += (_, _) => { if (!_running) UpdateState(false, null); };
            PreviewKeyDown += (_, e) =>
            {
                if (e.Key != Key.Escape) return;
                if (NetworkCombo.IsDropDownOpen) NetworkCombo.IsDropDownOpen = false;
                else if (ResetConfirmation.Visibility == Visibility.Visible) ResetConfirmation.Visibility = Visibility.Collapsed;
                else Close();
                e.Handled = true;
            };
            Loaded += (_, _) => { if (_running) PrimaryButton.Focus(); else NetworkCombo.Focus(); };
        }

        public void SetAddresses(IPAddress[] addresses)
        {
            NetworkCombo.ItemsSource = addresses ?? Array.Empty<IPAddress>();
            if (NetworkCombo.Items.Count > 0) NetworkCombo.SelectedIndex = 0;
        }

        public void SelectAddress(IPAddress address)
        {
            var current = NetworkCombo.Items.OfType<IPAddress>().FirstOrDefault(item => item.Equals(address));
            if (current != null) NetworkCombo.SelectedItem = current;
        }

        public void UpdateState(bool running, string endpoint)
        {
            _running = running;
            // 重开连接窗口时显示真实监听网卡，而不是列表第一项。
            if (running && Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && IPAddress.TryParse(uri.Host, out var address))
            {
                if (!NetworkCombo.Items.OfType<IPAddress>().Contains(address))
                    NetworkCombo.ItemsSource = NetworkCombo.Items.OfType<IPAddress>().Prepend(address).ToArray();
                NetworkCombo.SelectedItem = NetworkCombo.Items.OfType<IPAddress>().First(item => item.Equals(address));
            }
            StatusBadge.Text = running ? "已启用" : "未启用";
            StatusDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,
                running ? "BrushMediaDialogSelected" : "StudioSideMuted");
            NetworkCombo.IsEnabled = !running;
            NetworkCombo.ToolTip = running ? "更换网络前，请先停用 MCP。" : null;
            NetworkHint.Visibility = !running && NetworkCombo.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            NetworkHint.Text = "没有可用网络，请连接局域网后重新打开窗口。";
            EndpointBox.Text = running ? endpoint : "启用后生成";
            PrimaryButton.Content = running ? "复制连接信息" : "启用";
            PrimaryButton.IsEnabled = running || SelectedAddress != null;
            StopButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            ConnectionMessage.Text = string.Empty;
            ConnectionMessage.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BrushMediaDialogMuted");
        }

        public void ShowFeedback(string message, bool error = false)
        {
            ConnectionMessage.Text = message;
            if (error) ConnectionMessage.Foreground = new SolidColorBrush(Color.FromRgb(166, 38, 38));
            else ConnectionMessage.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "BrushMediaDialogEmphasis");
        }

        private void Primary_Click(object sender, RoutedEventArgs e)
        {
            if (_running) CopyRequested?.Invoke(this, EventArgs.Empty);
            else StartRequested?.Invoke(this, EventArgs.Empty);
        }
        private void Stop_Click(object sender, RoutedEventArgs e) => StopRequested?.Invoke(this, EventArgs.Empty);
        public void SelectSection(string section)
        {
            if (section is not ("Connection" or "Guide" or "Security")) throw new ArgumentException("未知工作台区域。");
            ActiveSection = section;
            ContentScroller.Visibility = section == "Connection" ? Visibility.Visible : Visibility.Collapsed;
            GuidePanel.Visibility = section == "Guide" ? Visibility.Visible : Visibility.Collapsed;
            SecurityPanel.Visibility = section == "Security" ? Visibility.Visible : Visibility.Collapsed;
            SectionEyebrow.Text = "MCP";
            var nav = section == "Connection" ? ConnectionNav : section == "Guide" ? GuideNav : SecurityNav;
            if (nav.IsChecked != true) nav.IsChecked = true;
            if (SystemParameters.ClientAreaAnimation)
            {
                var panel = section == "Connection" ? (UIElement)ContentScroller : section == "Guide" ? GuidePanel : SecurityPanel;
                panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0.7, 1, TimeSpan.FromMilliseconds(160)));
            }
        }
        private void Navigation_Checked(object sender, RoutedEventArgs e)
        {
            if (ContentScroller != null && sender is System.Windows.Controls.RadioButton button) SelectSection((string)button.Tag);
        }
        private void Guide_Click(object sender, RoutedEventArgs e) => SelectSection("Guide");
        private void Reset_Click(object sender, RoutedEventArgs e)
        { ResetConfirmation.Visibility = Visibility.Visible; ConfirmResetButton.Focus(); }
        private void ConfirmReset_Click(object sender, RoutedEventArgs e)
        {
            if (ResetConfirmation.Visibility != Visibility.Visible) return;
            ResetConfirmation.Visibility = Visibility.Collapsed;
            ResetRequested?.Invoke(this, EventArgs.Empty);
        }
        private void CancelReset_Click(object sender, RoutedEventArgs e)
        { ResetConfirmation.Visibility = Visibility.Collapsed; ResetButton.Focus(); }
        private void Close_Click(object sender, RoutedEventArgs e) => Close();
        private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject source)
                for (var current = source; current != null; current = VisualTreeHelper.GetParent(current))
                    if (current is System.Windows.Controls.Button) return;
            if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else if (e.ButtonState == MouseButtonState.Pressed) DragMove();
        }
    }
}
