using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.Auth;

namespace ImageColorChanger.Services
{
    public partial class AuthService
    {
        private bool? _alipayBound;
        private long _alipayOperation;
        private bool? _alipayPasswordConfigured;
        public bool? AlipayBound { get { lock (_authenticationStateGate) return _alipayBound; } }
        public bool? AlipayPasswordConfigured { get { lock (_authenticationStateGate) return _alipayPasswordConfigured; } }

        public Task<(bool success, string message)> AuthorizeAlipayAsync(bool bindAccount, Action<Uri> showCode,
            IProgress<string> progress, CancellationToken cancellationToken)
            => RunAlipayAsync(bindAccount, showCode, progress, cancellationToken);

        public Task<(bool success, string message)> ScanAlipayAsync(Action<Uri> showCode,
            IProgress<string> progress, CancellationToken cancellationToken)
        {
            return RunAlipayAsync(false, showCode, progress, cancellationToken);
        }

        public Task<(bool success, string message)> ScanAlipayAsync(Action<Uri> showCode,
            IProgress<string> progress, Func<string, CancellationToken, Task<AlipayAccountChoice>> chooseAccount,
            CancellationToken cancellationToken)
            => RunAlipayAsync(false, showCode, progress, cancellationToken, chooseAccount);

        private async Task<(bool success, string message)> RunAlipayAsync(bool bindAccount, Action<Uri> showCode,
            IProgress<string> progress, CancellationToken cancellationToken,
            Func<string, CancellationToken, Task<AlipayAccountChoice>> chooseAccount = null)
        {
            if (showCode == null) throw new ArgumentNullException(nameof(showCode));
            var operation = Interlocked.Increment(ref _alipayOperation);
            long revision; string sessionToken;
            lock (_authenticationStateGate)
            {
                if (bindAccount && (!_isAuthenticated || string.IsNullOrWhiteSpace(_token))) return (false, "请先登录后绑定支付宝");
                revision = _authenticationRevision; sessionToken = bindAccount ? _token : null;
            }
            string id = null; bool completedSuccessfully = false;
            var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lifetime.CancelAfter(TimeSpan.FromMinutes(5));
            bool IsCurrent() => !lifetime.IsCancellationRequested && operation == Interlocked.Read(ref _alipayOperation)
                && revision == AuthenticationRevision;
            try
            {
                var env = BuildClientEnvironmentPayload(); var fp = _authDeviceFingerprint.GetComponents();
                progress?.Report("loading");
                using var started = await PostAlipayAsync(new { action = "start", purpose = bindAccount ? "bind" : "login",
                    consent = bindAccount, presentation = "qr", client_secret = secret, token = sessionToken, hardware_id = _authDeviceFingerprint.GetHardwareId(),
                    device_name = env.DeviceName, os_version = env.OsVersion, app_version = env.AppVersion,
                    cpu_id = fp.CpuId, motherboard_serial = fp.BoardSerial, disk_serial = fp.DiskSerial,
                    bios_uuid = fp.BiosUuid, windows_install_id = fp.WindowsInstallId }, lifetime.Token);
                if (!ReadSuccess(started.RootElement)) return (false, ReadMessage(started.RootElement));
                id = started.RootElement.GetProperty("id").GetString();
                if (!Guid.TryParse(id, out _)) return (false, "授权事务格式不正确");
                var link = ValidateAlipayAuthorizationUrl(started.RootElement.GetProperty("authorization_url").GetString());
                if (!IsCurrent()) return (false, "登录状态已变化，请重新发起");
                showCode(link);
                progress?.Report("ready");
                var awaitingCallbackReported = false;
                var pollingStarted = DateTimeOffset.UtcNow;
                var networkFailures = 0;
                while (IsCurrent())
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), lifetime.Token);
                    JsonDocument polled;
                    try { polled = await PostAlipayAsync(new { action = "status", id, client_secret = secret }, lifetime.Token); }
                    catch (Exception ex) when ((ex is HttpRequestException || ex is OperationCanceledException)
                        && IsCurrent() && ++networkFailures <= 3)
                    { progress?.Report("reconnecting"); continue; }
                    using var status = polled;
                    if (!IsCurrent()) break;
                    if (!ReadSuccess(status.RootElement)) return (false, ReadMessage(status.RootElement));
                    var state = status.RootElement.GetProperty("status").GetString();
                    if (networkFailures > 0 && state == "pending") progress?.Report("awaiting_callback");
                    networkFailures = 0;
                    if (state == "pending" && !awaitingCallbackReported && DateTimeOffset.UtcNow - pollingStarted >= TimeSpan.FromSeconds(8))
                    {
                        awaitingCallbackReported = true;
                        progress?.Report("awaiting_callback");
                    }
                    if (state == "exchanging") progress?.Report("verifying");
                    if (state != "authorized" && state != "completed") continue;
                    progress?.Report("completing");
                    using var completed = await CompleteAlipayAccountAsync(id, secret, bindAccount ? null : chooseAccount,
                        IsCurrent, lifetime.Token);
                    if (!IsCurrent()) break;
                    var result = completed.RootElement;
                    if (bindAccount)
                    {
                        if (!ReadSuccess(result) || !result.TryGetProperty("status", out var boundState) || boundState.GetString() != "bound")
                            return (false, ReadMessage(result));
                        var bindingResult = MutateAuthentication(() =>
                        {
                            if (!IsCurrent() || !_isAuthenticated || _token != sessionToken) return (false, "账号已变化，请重新查看绑定");
                            _alipayBound = true; return (true, "支付宝已绑定，可用于登录当前账号");
                        });
                        completedSuccessfully = bindingResult.Item1;
                        return bindingResult;
                    }
                    var auth = DeserializeAuthResponse(result.GetRawText());
                    if (auth == null || !auth.Success || !auth.Valid) return BuildLoginFailure(auth, "支付宝登录未完成");
                    if (string.IsNullOrWhiteSpace(auth.Data?.Username) || string.IsNullOrWhiteSpace(auth.Data?.Token) || auth.Data.License == null)
                        return (false, "登录响应不完整，请重试");
                    var license = new Licensing.SignedLicenseVerifier().Verify(auth.Data.License);
                    if (license?.Status is not (Licensing.LicenseVerificationStatus.Valid or Licensing.LicenseVerificationStatus.Grace)
                        || string.IsNullOrWhiteSpace(license.Payload?.SubjectId)
                        || license.Payload.DeviceHash != _authDeviceFingerprint.GetHardwareId())
                        return (false, "登录许可证校验失败，请重试");
                    if (!await ApplyLoginSuccessAsync(auth.Data.Username, auth, IsCurrent)) return (false, "登录状态已变化，请重新发起");
                    lock (_authenticationStateGate)
                        if (_isAuthenticated && _token == auth.Data.Token) _alipayBound = true;
                    completedSuccessfully = true;
                    return (true, auth.Message ?? "支付宝登录成功");
                }
                return (false, "登录状态已变化，请重新发起");
            }
            catch (OperationCanceledException) { return (false, cancellationToken.IsCancellationRequested ? "已取消支付宝授权" : "授权超时，请重试"); }
            catch (HttpRequestException) { return (false, "支付宝登录服务连接失败，请稍后重试"); }
            catch (Exception) { return (false, "支付宝授权未完成，请重试"); }
            finally
            {
                if (id != null && !completedSuccessfully)
                {
                    try { using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        using var ignored = await PostAlipayAsync(new { action = "cancel", id, client_secret = secret }, cancel.Token); } catch { }
                }
            }
        }

        private async Task<JsonDocument> CompleteAlipayAccountAsync(string id, string secret,
            Func<string, CancellationToken, Task<AlipayAccountChoice>> chooseAccount, Func<bool> isCurrent,
            CancellationToken cancellationToken)
        {
            var reply = await PostAlipayAsync(new { action = "complete", id, client_secret = secret }, cancellationToken);
            if (!reply.RootElement.TryGetProperty("status", out var status) || status.GetString() != "needs_account") return reply;
            if (chooseAccount == null) { reply.Dispose(); return JsonDocument.Parse("{\"success\":false,\"message\":\"请更新客户端，或先使用账号登录后绑定支付宝\"}"); }
            reply.Dispose();
            var message = "";
            while (isCurrent())
            {
                var choice = await chooseAccount(message, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (!isCurrent() || choice == null) throw new OperationCanceledException(cancellationToken);
                try
                {
                    reply = await PostAlipayAsync(new { action = "complete", id, client_secret = secret,
                        account_choice = choice.Choice, username = choice.Username, password = choice.Password }, cancellationToken);
                }
                finally { choice.Password = null; }
                if (ReadSuccess(reply.RootElement)) return reply;
                message = ReadMessage(reply.RootElement);
                // Creation failures are terminal; existing-account mistakes may be corrected without another scan.
                if (choice.Choice != "existing" || message.Contains("失效") || message.Contains("次数")) return reply;
                reply.Dispose();
            }
            throw new OperationCanceledException(cancellationToken);
        }

        public async Task<(bool success, string message)> RefreshAlipayBindingAsync(CancellationToken cancellationToken)
        {
            long revision; string token;
            lock (_authenticationStateGate) { if (!_isAuthenticated) return (false, "请先登录"); revision = _authenticationRevision; token = _token; }
            try
            {
                using var reply = await PostAlipayAsync(new { action = "binding", token, hardware_id = _authDeviceFingerprint.GetHardwareId() }, cancellationToken);
                if (!ReadSuccess(reply.RootElement)) return (false, ReadMessage(reply.RootElement));
                var bound = reply.RootElement.GetProperty("bound").GetBoolean();
                return MutateAuthentication(() => { if (revision != _authenticationRevision || token != _token || cancellationToken.IsCancellationRequested)
                    return (false, "账号已变化"); _alipayBound = bound;
                    _alipayPasswordConfigured = reply.RootElement.TryGetProperty("password_configured", out var configured)
                        && (configured.ValueKind == JsonValueKind.True || configured.ValueKind == JsonValueKind.False) ? configured.GetBoolean() : null;
                    return (true, bound ? "支付宝已绑定" : "支付宝未绑定"); });
            }
            catch (OperationCanceledException) { return (false, "查询超时或已取消，请重试"); }
            catch { return (false, "绑定状态查询未完成，请检查网络后重试"); }
        }

        public async Task<(bool success, string message)> SetAlipayLoginPasswordAsync(string password, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(password) || password.Length < 8 || password.Length > 128) return (false, "密码需为 8–128 个字符");
            long revision; string token;
            lock (_authenticationStateGate) { if (!_isAuthenticated) return (false, "请先登录"); revision = _authenticationRevision; token = _token; }
            try
            {
                using var reply = await PostAlipayAsync(new { action = "set_password", token, password, hardware_id = _authDeviceFingerprint.GetHardwareId() }, cancellationToken);
                if (!ReadSuccess(reply.RootElement)) return (false, ReadMessage(reply.RootElement));
                return MutateAuthentication(() => { if (revision != _authenticationRevision || token != _token || cancellationToken.IsCancellationRequested)
                    return (false, "账号已变化"); _alipayPasswordConfigured = true; return (true, "登录密码已设置"); });
            }
            catch (OperationCanceledException) { return (false, "设置已取消，请刷新账号信息"); }
            catch { return (false, "设置未完成，请刷新后重试"); }
        }

        public async Task<(bool success, string message)> UnbindAlipayAsync(CancellationToken cancellationToken)
        {
            long revision; string token;
            lock (_authenticationStateGate)
            {
                if (!_isAuthenticated || string.IsNullOrWhiteSpace(_token)) return (false, "请先登录");
                revision = _authenticationRevision; token = _token;
            }
            Interlocked.Increment(ref _alipayOperation);
            try
            {
                using var reply = await PostAlipayAsync(new { action = "unbind", token,
                    hardware_id = _authDeviceFingerprint.GetHardwareId() }, cancellationToken);
                if (!ReadSuccess(reply.RootElement)) return (false, ReadMessage(reply.RootElement));
                if (!reply.RootElement.TryGetProperty("status", out var status) || status.GetString() != "unbound")
                    return (false, "解绑结果待确认，请刷新账号信息");
                return MutateAuthentication(() =>
                {
                    if (revision != _authenticationRevision || token != _token || cancellationToken.IsCancellationRequested)
                        return (false, "账号已变化，请刷新绑定状态");
                    _alipayBound = false;
                    return (true, ReadMessage(reply.RootElement));
                });
            }
            catch (OperationCanceledException) { return (false, "解绑结果待确认，请刷新绑定状态"); }
            catch { return (false, "解绑未完成，请刷新后重试"); }
        }

        private async Task<JsonDocument> PostAlipayAsync(object payload, CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); timeout.CancelAfter(TimeSpan.FromSeconds(20));
            using var request = new HttpRequestMessage(HttpMethod.Post, AuthEndpointCatalog.ApiBaseUrls[0] + AuthEndpointCatalog.AlipayEndpoint)
                { Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json") };
            using var exchange = new RemoteConfiguration.ClientDeliveryExchange("auth"); exchange.Prepare(request);
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.Content.Headers.ContentLength > 262144) throw new InvalidOperationException("授权响应过大");
            using (var stream = await response.Content.ReadAsStreamAsync(timeout.Token))
            using (var buffer = new System.IO.MemoryStream())
            {
                var chunk = new byte[8192]; int count;
                while ((count = await stream.ReadAsync(chunk, timeout.Token)) > 0)
                { if (buffer.Length + count > 262144) throw new InvalidOperationException("授权响应过大"); buffer.Write(chunk, 0, count); }
                var original = response.Content;
                response.Content = new ByteArrayContent(buffer.ToArray()); original.Dispose();
            }
            await exchange.DecodeResponseAsync(response, timeout.Token);
            var text = await response.Content.ReadAsStringAsync(timeout.Token);
            if (text.Length > 65536) throw new InvalidOperationException("授权响应过大");
            return JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 24 });
        }
        private static bool ReadSuccess(JsonElement value) => value.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True;
        private static string ReadMessage(JsonElement value) => value.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String
            ? message.GetString() : "支付宝授权未完成，请重试";
        internal static Uri ValidateAlipayAuthorizationUrl(string value)
        {
            if (value == null || value.Length > 2048 || !Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https"
                || uri.Host != "openauth.alipay.com" || !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0
                || uri.AbsolutePath != "/oauth2/publicAppAuthorize.htm") throw new InvalidOperationException("授权链接不正确");
            var query = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var part in uri.Query.TrimStart('?').Split('&')) { var pair = part.Split('=', 2);
                if (pair.Length != 2 || !query.TryAdd(Uri.UnescapeDataString(pair[0]), Uri.UnescapeDataString(pair[1])))
                    throw new InvalidOperationException("授权链接参数不正确"); }
            if (query.Count != 4 || !query.TryGetValue("app_id", out var appId) || appId != "2017102709548464"
                || !query.TryGetValue("scope", out var scope) || scope != "auth_user"
                || !query.TryGetValue("redirect_uri", out var redirect) || redirect != "https://wx.019890311.xyz/api/auth/alipay/callback"
                || !query.TryGetValue("state", out var state) || !System.Text.RegularExpressions.Regex.IsMatch(state, "^[a-f0-9]{64}$"))
                throw new InvalidOperationException("授权链接参数不正确");
            return uri;
        }
    }
}
