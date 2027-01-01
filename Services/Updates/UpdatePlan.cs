using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace ImageColorChanger.Services.Updates
{
    public enum UpdateSessionState { Idle, Checking, Offered, Downloading, PackageVerified, WaitingForSafePoint, Preparing, HandingOff, Installing, VerifyingStartup, Committed, RollingBack, RolledBack, Failed, Cancelled, RecoveryRequired }

    public sealed class UpdatePlan
    {
        [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; }
        [JsonPropertyName("plan_id")] public string PlanId { get; set; }
        [JsonPropertyName("policy_revision")] public string PolicyRevision { get; set; }
        [JsonPropertyName("channel")] public string Channel { get; set; } = "stable";
        [JsonPropertyName("operation")] public string Operation { get; set; }
        [JsonPropertyName("mode")] public string Mode { get; set; }
        [JsonPropertyName("source_version")] public string SourceVersion { get; set; }
        [JsonPropertyName("target_version")] public string TargetVersion { get; set; }
        [JsonPropertyName("expires_at")] public long ExpiresAt { get; set; }
        [JsonPropertyName("data_compatibility")] public string DataCompatibility { get; set; }
        [JsonPropertyName("release_notes")] public string ReleaseNotes { get; set; }
        // 提醒是否弹窗与安装模式分离：可选更新也可以在启动时展示，且允许稍后。
        [JsonPropertyName("startup_popup")] public bool? StartupPopup { get; set; }
        [JsonIgnore] public bool ShouldShowStartupWindow => Mode == "required" || StartupPopup == true;
        [JsonPropertyName("package")] public JsonElement PackageJson { get; set; }
        private UpdatePackageManifest _package;
        // Expiry controls authorization, not access to the already frozen artifact identity during a long download.
        [JsonIgnore] public UpdatePackageManifest Package => _package ??= UpdatePackageManifest.Parse(PackageJson);
        [JsonIgnore] public string PackageType => PackageJson.GetProperty("package_type").GetString();
        [JsonIgnore] public bool IsExpired => ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        public void Validate(string currentVersion)
        {
            var package = Package;
            if (!PackageJson.TryGetProperty("transport", out var transport) ||
                transport.ValueKind != JsonValueKind.String || transport.GetString() != "github-only")
                throw new InvalidDataException("升级服务器尚未提供 GitHub 加速计划，请稍后重试。");
            if (SchemaVersion != 1 || !Regex.IsMatch(PlanId ?? "", "\\A[a-f0-9]{64}\\z") ||
                string.IsNullOrWhiteSpace(PolicyRevision) || PolicyRevision.Length > 80 || Channel != "stable" || IsExpired ||
                SourceVersion != currentVersion || !Version.TryParse(SourceVersion, out var source) || !Version.TryParse(TargetVersion, out var target) ||
                !(DataCompatibility == "backward-compatible" && package?.PackageType != "installer" || DataCompatibility == "installer-managed" && package?.PackageType == "installer") || package == null || package.Version != TargetVersion || package.SchemaVersion != 2 ||
                !(Mode == "optional" || Mode == "required" || Mode == "emergency") || package.Emergency != (Mode == "emergency") ||
                !(Operation == "upgrade" && target > source || Operation == "downgrade" && target < source || Operation == "repair" && target == source))
                throw new InvalidDataException("服务端升级计划无效、已过期或不兼容");
        }

        public VersionInfo ToVersionInfo() => new VersionInfo { Version = TargetVersion, ReleaseNotes = ReleaseNotes ?? "",
            Files = new List<UpdateFileInfo> { Package.ToFileInfo() }, Plan = this };
    }

    public sealed class UpdateSession
    {
        public string SessionId { get; set; } = Guid.NewGuid().ToString("N");
        public UpdatePlan Plan { get; set; }
        public UpdateSessionState State { get; set; }
        public string PackageDirectory { get; set; }
        public string Error { get; set; }
        public string TransactionDirectory { get; set; }
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
    }

    public sealed class UpdatePlanResult
    {
        public string Status { get; set; }
        public string Message { get; set; }
        public UpdatePlan Plan { get; set; }
        public long AuthorizationExpiresAt { get; set; }
        public List<UpdateRollbackOption> Options { get; set; } = new();
    }
    public sealed class UpdateRollbackOption
    {
        [JsonPropertyName("version")] public string Version { get; set; }
        [JsonPropertyName("package_type")] public string PackageType { get; set; }
        [JsonPropertyName("release_notes")] public string ReleaseNotes { get; set; }
    }
}
