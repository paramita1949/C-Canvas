using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;

namespace ImageColorChanger.Services
{
    public partial class AuthService
    {
        public static bool CheckSingleInstance()
        {
            try
            {
                bool createdNew;
                var testMutex = new System.Threading.Mutex(false, MUTEX_NAME, out createdNew);
                if (!createdNew)
                {
                    testMutex.Close();
                    return false;
                }

                testMutex.Close();
                return true;
            }
            catch
            {
                return true;
            }
        }

        private static long GetMaxFileVersionFromRegistry()
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(VERSION_REGISTRY_KEY))
                {
                    var value = key?.GetValue(VERSION_REGISTRY_VALUE);
                    if (value != null && long.TryParse(value.ToString(), out var version))
                    {
                        return version;
                    }
                }
            }
            catch
            {
            }

            return 0;
        }

        private static void SaveMaxFileVersionToRegistry(long version)
        {
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(VERSION_REGISTRY_KEY))
                {
                    key?.SetValue(VERSION_REGISTRY_VALUE, version, Microsoft.Win32.RegistryValueKind.QWord);
                }
            }
            catch
            {
            }
        }

        private readonly object _authenticationStateGate = new();
        private AuthenticationChangedEventArgs _pendingAuthenticationChanged;
        private sealed record AuthRequestIdentity(long Revision, string Username, string Token);

        private T MutateAuthentication<T>(Func<T> action)
        {
            if (System.Threading.Monitor.IsEntered(_authenticationStateGate)) return action();
            AuthenticationChangedEventArgs changed = null;
            T result;
            try
            {
                lock (_authenticationStateGate)
                {
                    try { result = action(); }
                    finally { changed = _pendingAuthenticationChanged; _pendingAuthenticationChanged = null; }
                }
            }
            finally { if (changed != null) AuthenticationChanged?.Invoke(this, changed); }
            return result;
        }
        private void NotifyAuthenticationChanged(AuthenticationChangedEventArgs args)
        {
            if (System.Threading.Monitor.IsEntered(_authenticationStateGate)) _pendingAuthenticationChanged = args;
            else AuthenticationChanged?.Invoke(this, args);
        }
        private AuthRequestIdentity CaptureAuthRequest(out string json)
        {
            lock (_authenticationStateGate)
            {
                json = null;
                if (!_isAuthenticated || string.IsNullOrWhiteSpace(_username) || string.IsNullOrWhiteSpace(_token)) return null;
                var identity = new AuthRequestIdentity(_authenticationRevision, _username, _token);
                json = BuildTokenHardwarePayloadJson();
                return identity;
            }
        }
        private bool ApplyAuthRequest(AuthRequestIdentity request, Action action) => MutateAuthentication(() =>
        {
            if (request == null || !_isAuthenticated || request.Revision != _authenticationRevision ||
                request.Username != _username || request.Token != _token) return false;
            action(); return true;
        });
        public Automation.CanvasMcpAuthenticationState GetAuthenticationState()
        {
            lock (_authenticationStateGate)
                return new(_isAuthenticated, _isAuthenticated && !string.IsNullOrWhiteSpace(_username) && ValidateAuthTokens(),
                    _username, _authenticationRevision, _verifiedLicenseSubjectId);
        }

        public bool IsAuthenticated => _isAuthenticated;
        public bool HasValidSession => GetAuthenticationState().HasValidSession;
        public long AuthenticationRevision => System.Threading.Interlocked.Read(ref _authenticationRevision);
        public string VerifiedLicenseSubjectId => _verifiedLicenseSubjectId;
        public string Username => _username;
        public string LastAuthFailureReason => _lastAuthFailureReason;
        public PaymentInfo LastPaymentInfo => _lastPaymentInfo;
        public DateTime? ExpiresAt => _expiresAt;
        public int RemainingDays => GetEffectiveRemainingDays();
        public DeviceInfo DeviceBindingInfo => _deviceInfo;
        public int ResetDeviceCount => _resetDeviceCount;
        public string AccountLicenseType => _accountLicenseType;
        public bool? AccountIsVip => _accountIsVip;
        public int? RegistrationTrialDays => _registrationTrialDays;

        public Task InitializeAsync()
        {
            lock (_authInitLock)
            {
                _authInitTask ??= InitializeInternalAsync();
                return _authInitTask;
            }
        }

        public Task FlushAuthStateAsync()
        {
            return FlushPersistQueueAsync();
        }

        private async Task InitializeInternalAsync()
        {
            await TryLoadAuthDataAsync().ConfigureAwait(false);
#if DEBUG
            System.Diagnostics.Trace.WriteLine(
                $" [AuthService] InitializeAsync完成: IsAuthenticated={_isAuthenticated}, " +
                $"Username={_username ?? "null"}, RemainingDays={RemainingDays}");
#endif
        }

        public string GetCurrentHardwareId()
        {
            return _authDeviceFingerprint.GetHardwareId();
        }

        public event EventHandler<AuthenticationChangedEventArgs> AuthenticationChanged;
        public event EventHandler<UiMessageEventArgs> UiMessageRequested;
        public event EventHandler<ClientNoticesEventArgs> ClientNoticesRequested;
        public event EventHandler<ServerSwitchEventArgs> ServerSwitching;

        private async Task<HttpResponseMessage> TryMultipleApiUrlsAsync(
            Func<string, Task<HttpResponseMessage>> requestFunc,
            int timeoutSeconds = 20,
            bool allowFailoverOnFailure = true)
        {
            return await _authApiClient.ExecuteWithFailoverAsync(
                requestFunc,
                (serverUrl, attemptNumber, totalServers, message) =>
                {
                    ServerSwitching?.Invoke(this, new ServerSwitchEventArgs
                    {
                        ServerUrl = serverUrl,
                        AttemptNumber = attemptNumber,
                        TotalServers = totalServers,
                        Message = message
                    });
                },
                timeoutSeconds,
                allowFailoverOnFailure);
        }
    }
}


