using System;
using System.Security.Cryptography;
using System.Text;
using ImageColorChanger.Services.Licensing;

namespace ImageColorChanger.Services.Automation
{
    public sealed record CanvasMcpAuthenticationState(bool IsAuthenticated, bool HasValidSession, string Username, long Revision, string LicenseSubjectId = null);
    public sealed record CanvasMcpAccountAccess(bool IsAllowed, string OwnerId, string SessionId, string ReasonCode, string UserMessage)
    {
        public static CanvasMcpAccountAccess Closed(string reason = "login_required", string message = "请先登录后使用 MCP。") =>
            new(false, null, null, reason, message);
    }

    /// <summary>无令牌连接不改变账号权限。会话完整性、服务端签名和有效期独立核验；不读取或返回认证令牌。</summary>
    public sealed class CanvasMcpAccessPolicy
    {
        private readonly Func<CanvasMcpAuthenticationState> _authentication;
        private readonly ILicenseStore _licenses;
        private readonly ISignedLicenseVerifier _verifier;
        public CanvasMcpAccessPolicy(Func<CanvasMcpAuthenticationState> authentication, ILicenseStore licenses, ISignedLicenseVerifier verifier)
        {
            _authentication = authentication ?? throw new ArgumentNullException(nameof(authentication));
            _licenses = licenses ?? throw new ArgumentNullException(nameof(licenses));
            _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        }
        public CanvasMcpAccountAccess Check()
        {
            try
            {
                var auth = _authentication();
                if (auth?.IsAuthenticated != true || string.IsNullOrWhiteSpace(auth.Username)) return CanvasMcpAccountAccess.Closed();
                if (!auth.HasValidSession) return CanvasMcpAccountAccess.Closed("invalid_session", "登录会话校验未通过，请重新登录。");
                var result = _verifier.Verify(_licenses.Load());
                if (result?.Status is not (LicenseVerificationStatus.Valid or LicenseVerificationStatus.Grace) || string.IsNullOrWhiteSpace(result.Payload?.SubjectId))
                    return CanvasMcpAccountAccess.Closed("license_required", "账号授权尚未就绪，请在程序内刷新授权。");
                if (string.IsNullOrWhiteSpace(auth.LicenseSubjectId))
                    return CanvasMcpAccountAccess.Closed("license_binding_required", "请刷新登录授权后启用 MCP。");
                if (!string.Equals(auth.LicenseSubjectId, result.Payload.SubjectId, StringComparison.Ordinal))
                    return CanvasMcpAccountAccess.Closed("license_subject_mismatch", "授权主体与当前登录账号不一致，请刷新登录授权。");
                var after = _authentication();
                if (after != auth) return CanvasMcpAccountAccess.Closed("session_changed", "登录会话已变化，请重新读取。");
                string owner = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    auth.Username.Trim().ToUpperInvariant() + "\0" + result.Payload.SubjectId)));
                return new(true, owner, owner + ":" + auth.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture), "allowed", string.Empty);
            }
            catch { return CanvasMcpAccountAccess.Closed("authorization_unavailable", "账号权限检查未完成，请稍后重试。"); }
        }
    }
}
