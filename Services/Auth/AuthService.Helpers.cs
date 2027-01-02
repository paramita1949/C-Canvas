using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Globalization;
using System.Threading.Tasks;
using ImageColorChanger.Services.Auth;
using ImageColorChanger.Services.Licensing;

namespace ImageColorChanger.Services
{
    public partial class AuthService
    {
        private void RaiseUiMessage(string title, string message, UiMessageLevel level = UiMessageLevel.Info)
        {
            UiMessageRequested?.Invoke(this, new UiMessageEventArgs
            {
                Title = title ?? string.Empty,
                Message = message ?? string.Empty,
                Level = level
            });
        }

        private void SetAuthenticatedIdentity(string username, string token)
        {
            lock (_authenticationStateGate)
            {
                System.Threading.Interlocked.Increment(ref _authenticationRevision);
                _verifiedLicenseSubjectId = null;
                _username = username;
                _alipayBound = null;
                _alipayPasswordConfigured = null;
                _accountLicenseType = null;
                _accountIsVip = null;
                _registrationTrialDays = null;
                _token = token;
                _isAuthenticated = true;
            }
        }

        private void ClearAuthenticatedIdentity()
        {
            lock (_authenticationStateGate)
            {
                System.Threading.Interlocked.Increment(ref _authenticationRevision);
                _verifiedLicenseSubjectId = null;
                _isAuthenticated = false;
                _username = null;
                _alipayBound = null;
                _alipayPasswordConfigured = null;
                _accountLicenseType = null;
                _accountIsVip = null;
                _registrationTrialDays = null;
                _token = null;
            }
        }

        private void ApplyAuthData(AuthData data)
        {
            if (!string.IsNullOrWhiteSpace(data?.LicenseType)) _accountLicenseType = data.LicenseType;
            if (data?.IsVip.HasValue == true) _accountIsVip = data.IsVip;
            if (data?.RegistrationTrialDays is > 0 and <= 3650) _registrationTrialDays = data.RegistrationTrialDays;
            if (data?.ExpiresAt.HasValue == true)
            {
                _expiresAt = DateTimeOffset.FromUnixTimeSeconds(data.ExpiresAt.Value).LocalDateTime;
            }

            _remainingDays = data?.RemainingDays ?? 0;
            _deviceInfo = data?.DeviceInfo;
            _resetDeviceCount = data?.ResetDeviceCount ?? 0;
        }

        private int GetEffectiveRemainingDays()
        {
            if (!_expiresAt.HasValue)
            {
                return Math.Max(0, _remainingDays);
            }

            DateTime now = _lastServerTime.HasValue
                ? GetEstimatedServerTime()
                : DateTime.Now;

            double remainingDays = (_expiresAt.Value - now).TotalDays;
            return Math.Max(0, (int)Math.Ceiling(remainingDays));
        }

        private void UpdateServerTimeBaseline(string serverTimeString)
        {
            if (!string.IsNullOrEmpty(serverTimeString) && DateTime.TryParse(serverTimeString, out var serverTime))
            {
                _lastServerTime = serverTime;
                _lastLocalTime = DateTime.Now;
                _lastTickCount = Environment.TickCount64;
            }
        }

        private AuthResponse DeserializeAuthResponse(string responseContent)
        {
            return JsonSerializer.Deserialize<AuthResponse>(responseContent, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });
        }

        private async Task<HttpResponseMessage> PostJsonWithFailoverAsync(
            string endpoint,
            string jsonContent,
            int timeoutSeconds,
            bool allowFailoverOnFailure = true,
            int? perRequestTimeoutSeconds = null)
        {
            return await TryMultipleApiUrlsAsync(async (apiUrl) =>
            {
                var requestContent = new StringContent(jsonContent, Encoding.UTF8, "application/json");
                using var request = new HttpRequestMessage(HttpMethod.Post, apiUrl + endpoint) { Content = requestContent };
                using var exchange = endpoint == VERIFY_ENDPOINT || endpoint == HEARTBEAT_ENDPOINT
                    ? new RemoteConfiguration.ClientDeliveryExchange("auth") : null;
                exchange?.Prepare(request);
                HttpResponseMessage response;
                if (perRequestTimeoutSeconds.HasValue)
                {
                    using (var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(perRequestTimeoutSeconds.Value)))
                    {
                        response = await _httpClient.SendAsync(request, cts.Token);
                        if (exchange != null) await exchange.DecodeResponseAsync(response, cts.Token);
                        return response;
                    }
                }
                response = await _httpClient.SendAsync(request);
                if (exchange != null) await exchange.DecodeResponseAsync(response);
                return response;
            }, timeoutSeconds: timeoutSeconds, allowFailoverOnFailure: allowFailoverOnFailure);
        }

        private (bool success, string message) BuildLoginFailure(AuthResponse authResponse, string fallbackMessage)
        {
            _lastAuthFailureReason = authResponse?.Reason;
            _lastPaymentInfo = authResponse?.PaymentInfo;
            return (false, authResponse?.Message ?? fallbackMessage);
        }

        private static (bool success, string message) BuildHttpRequestFailureResult(
            HttpRequestException ex,
            string defaultMessage,
            bool exposeHttpPrefixMessage = true)
        {
            if (exposeHttpPrefixMessage &&
                !string.IsNullOrWhiteSpace(ex.Message) &&
                ex.Message.StartsWith("HTTP ", StringComparison.Ordinal))
            {
                return (false, ex.Message);
            }

            return (false, defaultMessage);
        }

        private async Task<bool> ApplyLoginSuccessAsync(string username, AuthResponse authResponse, Func<bool> canApply = null)
        {
            long loginRevision = MutateAuthentication(() =>
            {
                if (canApply != null && !canApply()) return -1L;
                _lastAuthFailureReason = null;
                _lastPaymentInfo = null;

                SetAuthenticatedIdentity(username, authResponse.Data?.Token);
                ApplyAuthData(authResponse.Data);
                SaveSignedLicenseFromServer(authResponse.Data?.License, "login");

#if DEBUG
                if (_expiresAt.HasValue)
                {
                    System.Diagnostics.Trace.WriteLine($" [AuthService] 过期时间: {_expiresAt}");
                }
#endif

                _lastSuccessfulHeartbeat = DateTime.Now;

#if DEBUG
                System.Diagnostics.Trace.WriteLine($" [AuthService] 解绑次数: {_resetDeviceCount}次");
                System.Diagnostics.Trace.WriteLine($" [AuthService] 服务器返回的 ResetDeviceCount: {authResponse.Data?.ResetDeviceCount?.ToString() ?? "null"}");
#endif

                GenerateAuthTokens();

#if DEBUG
                if (_deviceInfo != null)
                {
                    System.Diagnostics.Trace.WriteLine($" [AuthService] 设备绑定信息:");
                    System.Diagnostics.Trace.WriteLine($"   已绑定设备: {_deviceInfo.BoundDevices}台");
                    System.Diagnostics.Trace.WriteLine($"   最大设备数: {_deviceInfo.MaxDevices}台");
                    System.Diagnostics.Trace.WriteLine($"   剩余可绑定: {_deviceInfo.RemainingSlots}台");
                    if (_deviceInfo.IsNewDevice)
                    {
                        System.Diagnostics.Trace.WriteLine($"   ✨ 这是新绑定的设备");
                    }
                }
#endif

                UpdateServerTimeBaseline(authResponse.Data?.ServerTimeString);
#if DEBUG
                if (_lastServerTime.HasValue && _lastLocalTime.HasValue)
                {
                    System.Diagnostics.Trace.WriteLine($" [AuthService] 服务器时间: {_lastServerTime}");
                    System.Diagnostics.Trace.WriteLine($" [AuthService] 本地时间: {_lastLocalTime}");
                    System.Diagnostics.Trace.WriteLine($" [AuthService] TickCount: {_lastTickCount}");
                    var timeDiff = (_lastLocalTime.Value - _lastServerTime.Value).TotalSeconds;
                    System.Diagnostics.Trace.WriteLine($" [AuthService] 时间差: {timeDiff:F1}秒 (本地-服务器)");
                }
#endif

                TryShowHolidayBonusNotification(authResponse.Data?.HolidayBonus);
                TryShowClientNotices(authResponse.Data, "login");
                StartHeartbeat();
                NotifyAuthenticationChanged(new AuthenticationChangedEventArgs { IsAuthenticated = true, IsAutoLogin = false });
                return _authenticationRevision;
            });
            if (loginRevision < 0) return false;
            // 登录成功后立即落盘一次，避免“登录后立刻退出”丢凭证。
            await SaveAuthDataAsync().ConfigureAwait(false);
            bool stillCurrent = MutateAuthentication(() =>
            {
                if (_authenticationRevision == loginRevision && _isAuthenticated)
                    NotifyAuthenticationChanged(new AuthenticationChangedEventArgs { IsAuthenticated = true, IsAutoLogin = false });
                return _authenticationRevision == loginRevision && _isAuthenticated;
            });

#if DEBUG
            System.Diagnostics.Trace.WriteLine($" [AuthService] 登录成功: {_username}, 剩余{RemainingDays}天");
#endif
            return stillCurrent;
        }

        private bool HandleInvalidAuthResponse(
            AuthResponse authResponse,
            string defaultFailureReason,
            string contextTag,
            bool allowLocalCacheFallback)
        {
            string failureReason = authResponse?.Message ?? defaultFailureReason;
            AuthFailureLogger.Log(contextTag, authResponse?.Reason ?? "invalid_response", failureReason);

#if DEBUG
            System.Diagnostics.Trace.WriteLine($" [{contextTag}] 服务器返回失败: {failureReason}");
            System.Diagnostics.Trace.WriteLine($"   失效原因(reason): {authResponse?.Reason}");
#endif

            var decision = _authHeartbeatPolicy.EvaluateFailure(
                authResponse?.Reason,
                authResponse?.Message,
                failureReason);
            if (decision.ShouldForceLogout)
            {
                AuthFailureLogger.Log(contextTag, authResponse?.Reason ?? "force_logout", failureReason);
                Logout();
                RaiseUiMessage(decision.Title, decision.Message, UiMessageLevel.Warning);
                return false;
            }

            if (!allowLocalCacheFallback)
            {
#if DEBUG
                if (authResponse == null)
                {
                    System.Diagnostics.Trace.WriteLine($" [{contextTag}] 响应解析失败（可能网络问题），不强制退出");
                }
                else if (string.IsNullOrEmpty(authResponse.Reason))
                {
                    System.Diagnostics.Trace.WriteLine($" [{contextTag}] 无明确失效原因，不强制退出");
                }
#endif
                return false;
            }

            if (CanUseProjection())
            {
#if DEBUG
                System.Diagnostics.Trace.WriteLine($" [AuthService] 心跳失败，但本地缓存显示未过期，继续使用");
#endif
                return true;
            }

            Logout();
            AuthFailureLogger.Log(contextTag, "local_cache_expired", failureReason);
            return false;
        }

        private string BuildTokenHardwarePayloadJson()
        {
            var envPayload = BuildClientEnvironmentPayload();
            var requestData = new
            {
                token = _token,
                hardware_id = _authDeviceFingerprint.GetHardwareId(),
                app_version = envPayload.AppVersion,
                os_version = envPayload.OsVersion,
                device_name = envPayload.DeviceName
            };
            return JsonSerializer.Serialize(requestData);
        }

        private void ApplyServerAuthData(AuthData data, string source, bool updateLastSuccessfulHeartbeat, bool persistLocalCache)
        {
            UpdateServerTimeBaseline(data?.ServerTimeString);
            ApplyAuthData(data);
            bool signedLicenseUpdated = SaveSignedLicenseFromServer(data?.License, source);
            if (_isAuthenticated) GenerateAuthTokens();
            TryShowHolidayBonusNotification(data?.HolidayBonus);
            TryShowClientNotices(data, source);

            if (updateLastSuccessfulHeartbeat)
            {
                _lastSuccessfulHeartbeat = DateTime.Now;
            }

            if (persistLocalCache)
            {
                RequestPersistAuthData();
            }

            if (signedLicenseUpdated)
            {
                NotifyAuthenticationChanged(new AuthenticationChangedEventArgs
                {
                    IsAuthenticated = _isAuthenticated,
                    IsAutoLogin = false
                });
            }
        }

        private void ApplyPersistedSnapshot(AuthStateSnapshot authData)
        {
            lock (_authenticationStateGate)
            {
                _verifiedLicenseSubjectId = authData.LicenseSubjectId;
                _accountLicenseType = authData.LicenseType;
                _accountIsVip = authData.IsVip;
                _registrationTrialDays = authData.RegistrationTrialDays;
                _username = authData.Username;
                _token = authData.Token;

                if (!string.IsNullOrWhiteSpace(authData.ExpiresAt))
                {
                    _expiresAt = TryParseSnapshotDateTime(authData.ExpiresAt);
                }

                _remainingDays = authData.RemainingDays;

                if (!string.IsNullOrWhiteSpace(authData.LastServerTime))
                {
                    _lastServerTime = TryParseSnapshotDateTime(authData.LastServerTime);
                }

                if (!string.IsNullOrWhiteSpace(authData.LastLocalTime))
                {
                    _lastLocalTime = TryParseSnapshotDateTime(authData.LastLocalTime);
                }
                else if (authData.SaveTime > 0)
                {
                    try
                    {
                        _lastLocalTime = new DateTime(authData.SaveTime, DateTimeKind.Local);
                    }
                    catch
                    {
                    }
                }

                _lastTickCount = authData.LastTickCount;
                _resetDeviceCount = authData.ResetDeviceCount;
                UpdateShownClientNoticeKeys(authData.ShownClientNoticeKeys);
                _noticeLastShown.Clear();
                foreach (var pair in authData.NoticeLastShown ?? new System.Collections.Generic.Dictionary<string, long>())
                    _noticeLastShown[pair.Key] = pair.Value;
                _pendingNoticeEvents.Clear();
                _pendingNoticeEvents.AddRange((authData.PendingNoticeEvents ?? new System.Collections.Generic.List<ClientNoticeEventRecord>())
                    .Where(item => item != null && item.Username == _username).Take(500));

                if (!string.IsNullOrWhiteSpace(authData.LastSuccessfulHeartbeat))
                {
                    _lastSuccessfulHeartbeat = TryParseSnapshotDateTime(authData.LastSuccessfulHeartbeat);
                }

                _deviceInfo = MapDeviceInfo(authData.DeviceInfo);
            }
        }

        private bool SaveSignedLicenseFromServer(SignedLicenseEnvelope license, string source)
        {
            if (license == null)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(license.PayloadJson) ||
                string.IsNullOrWhiteSpace(license.Signature) ||
                string.IsNullOrWhiteSpace(license.KeyId) ||
                string.IsNullOrWhiteSpace(license.Algorithm))
            {
#if DEBUG
                System.Diagnostics.Trace.WriteLine($" [AuthService] 忽略不完整授权: source={source}");
#endif
                return false;
            }

            try
            {
                var verified = new SignedLicenseVerifier().Verify(license);
                if (verified?.Status is not (LicenseVerificationStatus.Valid or LicenseVerificationStatus.Grace) ||
                    string.IsNullOrWhiteSpace(verified.Payload?.SubjectId)) return false;
                _licenseStore.Save(license);
                // 调用者在认证状态锁内复核响应 revision；验签后才更新许可及绑定主体。
                _verifiedLicenseSubjectId = verified.Payload.SubjectId;
#if DEBUG
                System.Diagnostics.Trace.WriteLine($" [AuthService] 已保存服务端签名授权: source={source}, key={license.KeyId}, alg={license.Algorithm}");
#endif
                return true;
            }
            catch (Exception ex)
            {
#if DEBUG
                System.Diagnostics.Trace.WriteLine($" [AuthService] 保存服务端签名授权失败: source={source}, error={ex.Message}");
#else
                _ = ex;
#endif
                return false;
            }
        }

        private void UpdateShownClientNoticeKeys(List<string> shownClientNoticeKeys)
        {
            _shownClientNoticeKeys.Clear();
            if (shownClientNoticeKeys == null)
            {
                return;
            }

            foreach (var key in shownClientNoticeKeys)
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    _shownClientNoticeKeys.Add(key);
                }
            }
        }

        private DeviceInfo MapDeviceInfo(DeviceInfoSnapshot snapshot)
        {
            if (snapshot == null)
            {
                return null;
            }

            return new DeviceInfo
            {
                BoundDevices = snapshot.BoundDevices,
                MaxDevices = snapshot.MaxDevices,
                RemainingSlots = snapshot.RemainingSlots,
                IsNewDevice = snapshot.IsNewDevice
            };
        }

        private DateTime? TryParseSnapshotDateTime(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            if (DateTime.TryParseExact(
                value,
                "O",
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsedRoundtrip))
            {
                return parsedRoundtrip;
            }

            if (DateTime.TryParse(value, out var parsedFallback))
            {
                return parsedFallback;
            }

            return null;
        }

        private void RebuildTokensForLoadedState()
        {
            _isAuthenticated = true;
            GenerateAuthTokens();
            _isAuthenticated = false;
        }

        private bool ValidateAndTrackLoadedFileVersion(long fileVersion)
        {
            var maxVersion = GetMaxFileVersionFromRegistry();
            // 桌面离线场景下，版本回滚检测误伤明显（多路径、复制部署、旧文件残留都会触发）。
            // 这里改为仅记录，不再强制删除凭证或阻断自动登录。
            if (fileVersion > 0 && fileVersion < maxVersion)
            {
#if DEBUG
                System.Diagnostics.Trace.WriteLine($" [AuthService] 检测到旧凭证版本，已忽略阻断。");
                System.Diagnostics.Trace.WriteLine($" [AuthService] 文件版本: {fileVersion}");
                System.Diagnostics.Trace.WriteLine($" [AuthService] 最大版本: {maxVersion}");
#endif
            }

            if (fileVersion > maxVersion)
            {
                SaveMaxFileVersionToRegistry(fileVersion);
            }

            return true;
        }

        private bool ValidateStartupOfflineWindow()
        {
            var offlineBaseline = ResolveOfflineBaselineTime();
            var startupOfflineDecision = _authHeartbeatPolicy.EvaluateOffline(offlineBaseline, DateTime.Now, MAX_OFFLINE_DAYS);
            if (!startupOfflineDecision.Exceeded)
            {
                return true;
            }

#if DEBUG
            System.Diagnostics.Trace.WriteLine($" [AuthService] 离线基准时间: {offlineBaseline:O}");
            System.Diagnostics.Trace.WriteLine($" [AuthService] 启动时离线时长检测: {startupOfflineDecision.OfflineDays:F1} 天");
            System.Diagnostics.Trace.WriteLine($" [AuthService] 离线时间超过 {MAX_OFFLINE_DAYS} 天，清除登录状态");
#endif
            DeleteAuthData();
            RaiseUiMessage("离线时间过长", $"账号已离线超过 {MAX_OFFLINE_DAYS} 天，请重新联网登录验证。", UiMessageLevel.Warning);
            return false;
        }

        private DateTime? ResolveOfflineBaselineTime()
        {
            if (_lastSuccessfulHeartbeat.HasValue)
            {
                return _lastSuccessfulHeartbeat.Value;
            }

            if (_lastLocalTime.HasValue)
            {
                return _lastLocalTime.Value;
            }

            if (_lastServerTime.HasValue)
            {
                return _lastServerTime.Value;
            }

            return null;
        }

        private void CompleteAutoLoginSuccess()
        {
            MutateAuthentication(() =>
            {
                System.Threading.Interlocked.Increment(ref _authenticationRevision);
                StartHeartbeat();
                NotifyAuthenticationChanged(new AuthenticationChangedEventArgs
                {
                    IsAuthenticated = true,
                    IsAutoLogin = true
                });
#if DEBUG
                System.Diagnostics.Trace.WriteLine($" [AuthService] 自动登录成功: {_username}, 剩余{RemainingDays}天");
#endif
                return true;
            });
        }

        private void HandleAutoLoginExpired()
        {
            AuthFailureLogger.Log("auto_login", "local_auth_expired", "本地登录已过期");
            ClearAuthenticatedIdentity();
            DeleteAuthData();
#if DEBUG
            System.Diagnostics.Trace.WriteLine($" [AuthService] 本地登录已过期");
#endif
        }
    }
}



