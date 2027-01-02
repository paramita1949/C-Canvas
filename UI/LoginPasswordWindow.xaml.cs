using System;
using System.Threading;
using System.Windows;
using ImageColorChanger.Services.Interfaces;

namespace ImageColorChanger.UI
{
    public partial class LoginPasswordWindow : Window
    {
        private readonly IAuthFacade _auth;
        private CancellationTokenSource _operation;
        private bool _closed;
        public LoginPasswordWindow(IAuthFacade auth)
        {
            _auth = auth ?? throw new ArgumentNullException(nameof(auth)); InitializeComponent();
        }
        private void Window_Loaded(object sender, RoutedEventArgs e) => NewPassword.Focus();
        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            if (_closed || _operation != null) return;
            var password = NewPassword.Password;
            if (password.Length < 8 || password.Length > 128) { Status.Text = "密码需为 8–128 个字符"; NewPassword.Focus(); return; }
            if (password != ConfirmPassword.Password) { Status.Text = "两次密码不一致"; ConfirmPassword.Focus(); return; }
            var operation = new CancellationTokenSource(TimeSpan.FromSeconds(25)); _operation = operation;
            SaveButton.IsEnabled = NewPassword.IsEnabled = ConfirmPassword.IsEnabled = false; Status.Text = "正在保存…";
            try
            {
                var result = await _auth.SetAlipayLoginPasswordAsync(password, operation.Token);
                if (_closed) return;
                if (result.success) DialogResult = true; else Status.Text = result.message;
            }
            catch { if (!_closed) Status.Text = "设置未完成，请刷新账号信息后重试"; }
            finally
            {
                password = null; NewPassword.Clear(); ConfirmPassword.Clear();
                if (ReferenceEquals(_operation, operation)) _operation = null; operation.Dispose();
                if (!_closed) SaveButton.IsEnabled = NewPassword.IsEnabled = ConfirmPassword.IsEnabled = true;
            }
        }
        private void Cancel_Click(object sender, RoutedEventArgs e) => Close();
        protected override void OnClosed(EventArgs e)
        {
            _closed = true; _operation?.Cancel(); NewPassword.Clear(); ConfirmPassword.Clear(); base.OnClosed(e);
        }
    }
}
