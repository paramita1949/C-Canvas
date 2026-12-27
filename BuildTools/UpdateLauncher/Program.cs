using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace CanvasUpdate;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        string report = null;
        try
        {
            string Value(string key)
            {
                int i = Array.IndexOf(args, key);
                if (i < 0) return null;
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--")) throw new ArgumentException("缺少参数：" + key);
                return args[i + 1];
            }
            report = Value("--result");
            using var engine = new UpdateEngine();
            var directory = Value("--install-dir");
            if (args.Contains("--verify-payload") || args.Contains("--verify-only") || args.Contains("--apply"))
            {
                if (report == null) throw new ArgumentException("命令行模式必须指定 --result 记录结果。");
                if (args.Contains("--apply"))
                {
                    if (directory == null) throw new ArgumentException("缺少 --install-dir。");
                    engine.ApplyAsync(directory, _ => { }).GetAwaiter().GetResult();
                }
                else if (args.Contains("--verify-only"))
                {
                    if (directory == null) throw new ArgumentException("缺少 --install-dir。");
                    engine.ValidateAsync(directory).GetAwaiter().GetResult();
                }
                else engine.PreparePayload();
                WriteResult(report, new { Status = "pass", engine.Identity.Version, Transaction = engine.TransactionDirectory });
                return 0;
            }
            if (args.Length != 0) throw new ArgumentException("未知参数；直接双击运行更新器即可。");
            var app = new Application();
            return app.Run(new UpdateWindow(engine));
        }
        catch (Exception ex)
        {
            if (report != null) { try { WriteResult(report, new { Status = "failed", Error = ex.Message }); } catch (Exception) { } }
            else MessageBox.Show(ex.Message, "更新失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    private static void WriteResult(string path, object result)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
    }
}

internal sealed class UpdateWindow : Window
{
    private readonly UpdateEngine _engine;
    private readonly ComboBox _directory = new() { IsEditable = true, MinWidth = 280, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 16) };
    private readonly Button _update = new() { Content = "开始更新", MinWidth = 100, Padding = new Thickness(16, 7, 16, 7) };
    private readonly Button _browse = new() { Content = "选择目录", Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(12, 6, 12, 6) };
    private bool _busy;
    private bool _completed;

    internal UpdateWindow(UpdateEngine engine)
    {
        _engine = engine;
        Title = "程序更新";
        Width = 560; Height = 340; MinWidth = 460; MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brushes.White;
        FontFamily = new FontFamily("Microsoft YaHei UI"); FontSize = 14;
        var panel = new StackPanel { Margin = new Thickness(28) };
        panel.Children.Add(new TextBlock { Text = "更新至 " + engine.Identity.Version, FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 18) });
        panel.Children.Add(new TextBlock { Text = "程序目录", Margin = new Thickness(0, 0, 0, 8) });
        var row = new DockPanel(); DockPanel.SetDock(_browse, Dock.Right); row.Children.Add(_browse); row.Children.Add(_directory); panel.Children.Add(row);
        _status.Text = "更新前请保存内容。更新只替换程序文件，不覆盖资料和个人设置。";
        panel.Children.Add(_status);
        panel.Children.Add(_update);
        Content = panel;
        Loaded += (_, _) =>
        {
            var paths = _engine.FindInstallations().ToArray();
            foreach (var path in paths) _directory.Items.Add(path);
            if (paths.Length == 1) _directory.Text = paths[0];
            else if (paths.Length == 0) _status.Text = "请选择现有程序目录。新安装请下载安装版。";
            else _status.Text = "检测到多个程序目录，请选择需要更新的版本。";
        };
        _browse.Click += (_, _) => { var picker = new OpenFolderDialog { Title = "选择现有程序目录" }; if (picker.ShowDialog(this) == true) _directory.Text = picker.FolderName; };
        _update.Click += async (_, _) =>
        {
            if (_completed) { Close(); return; }
            try
            {
                var current = _engine.ValidateInstallation(_directory.Text.Trim());
                if (MessageBox.Show(this, $"将 {current} 更新为 {_engine.Identity.Version}，并关闭正在运行的程序。请先保存内容。", "确认更新", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK) return;
                _busy = true; _update.IsEnabled = _browse.IsEnabled = _directory.IsEnabled = false;
                await _engine.ApplyAsync(_directory.Text.Trim(), text => _status.Text = text);
                _completed = true;
                _update.Content = "完成";
            }
            catch (Exception ex)
            {
                _status.Text = ex is UnauthorizedAccessException ? "没有写入权限，请关闭程序后以管理员身份运行更新器。" : ex.Message;
                MessageBox.Show(this, _status.Text, "更新未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
                _browse.IsEnabled = _directory.IsEnabled = true;
            }
            finally { _busy = false; _update.IsEnabled = true; }
        };
        Closing += (_, e) => { if (_busy) { e.Cancel = true; MessageBox.Show(this, "正在更新，请等待完成后再关闭。", "程序更新"); } };
    }
}
