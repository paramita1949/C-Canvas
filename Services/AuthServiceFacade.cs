using System;
using System.Threading.Tasks;
using ImageColorChanger.Services.Interfaces;

namespace ImageColorChanger.Services
{
    /// <summary>
    /// AuthService 的窗口层门面适配器。
    /// </summary>
    public sealed class AuthServiceFacade : IAuthFacade
    {
        private readonly IAuthService _authService;

        public AuthServiceFacade(IAuthService authService)
        {
            _authService = authService ?? throw new ArgumentNullException(nameof(authService));
        }

        public event EventHandler<ServerSwitchEventArgs> ServerSwitching
        {
            add => _authService.ServerSwitching += value;
            remove => _authService.ServerSwitching -= value;
        }

        public string LastAuthFailureReason => _authService.LastAuthFailureReason;
        public event EventHandler<AuthenticationChangedEventArgs> AuthenticationChanged
        {
            add => _authService.AuthenticationChanged += value;
            remove => _authService.AuthenticationChanged -= value;
        }

        public Task<(bool success, string message)> LoginAsync(string username, string password)
            => _authService.LoginAsync(username, password);

        public Task<(bool success, string message)> AuthorizeAlipayAsync(bool bindAccount, Action<Uri> showCode,
            IProgress<string> progress, System.Threading.CancellationToken cancellationToken)
            => _authService.AuthorizeAlipayAsync(bindAccount, showCode, progress, cancellationToken);

        public Task<(bool success, string message)> ScanAlipayAsync(Action<Uri> showCode,
            IProgress<string> progress, System.Threading.CancellationToken cancellationToken)
            => _authService.ScanAlipayAsync(showCode, progress, cancellationToken);

        public Task<(bool success, string message)> ScanAlipayAsync(Action<Uri> showCode,
            IProgress<string> progress, Func<string, System.Threading.CancellationToken, Task<Auth.AlipayAccountChoice>> chooseAccount,
            System.Threading.CancellationToken cancellationToken)
            => _authService.ScanAlipayAsync(showCode, progress, chooseAccount, cancellationToken);

        public Task<(bool success, string message)> RegisterAsync(string username, string password, string email)
            => _authService.RegisterAsync(username, password, email);

        public Task<(bool success, string message)> SetAlipayLoginPasswordAsync(string password, System.Threading.CancellationToken cancellationToken)
            => _authService.SetAlipayLoginPasswordAsync(password, cancellationToken);

        public Task<(bool success, string message)> SendVerificationCodeAsync(string username, string email)
            => _authService.SendVerificationCodeAsync(username, email);

        public Task<(bool success, string message)> ResetPasswordAsync(string email, string code, string newPassword)
            => _authService.ResetPasswordAsync(email, code, newPassword);
    }
}
