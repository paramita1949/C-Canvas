#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ImageColorChanger.Services
{
    /// <summary>可信后台下发的更新下载清单。v2 只约定包身份、完整 HTTPS 地址和数组顺序。</summary>
    public sealed class UpdatePackageManifest
    {
        public const int CurrentSchemaVersion = 2;
        private const int MaximumDownloadUrls = 128;

        public int SchemaVersion { get; set; } = 1;
        public long ExpiresAt { get; set; }
        public bool IsExpired => SchemaVersion >= 2 && ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        public string Version { get; set; } = "";
        public string FileName { get; set; } = "";
        public string OfficialUrl { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public string InstallManifestSha256 { get; set; } = "";
        public string PackageType { get; set; } = "update";
        public bool Emergency { get; set; }
        public long Size { get; set; }
        public List<string> DownloadUrls { get; set; } = new();

        internal static bool IsGitHubHost(string host)
        {
            host = host.TrimEnd('.');
            return host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase) ||
                host.Equals("githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsSafeDownloadUrl(string? text)
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return false;
            var host = uri.IdnHost.TrimEnd('.');
            return text!.Length <= 8192 && uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo) &&
                string.IsNullOrEmpty(uri.Fragment) && uri.HostNameType == UriHostNameType.Dns &&
                host.Contains('.') && !host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) &&
                !host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) &&
                !host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) && !IsGitHubHost(host);
        }

        public static UpdatePackageManifest? Parse(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.Object) return null;
            string Text(string key) => value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String
                ? item.GetString()?.Trim() ?? "" : "";
            var version = Text("version");
            var name = Text("file_name");
            var hash = Text("sha256");
            var installHash = Text("install_manifest_sha256");
            if (installHash.Length > 0 && !Regex.IsMatch(installHash, @"\A[a-fA-F0-9]{64}\z")) return null;
            var official = $"https://github.com/Booyong/yongmu/releases/download/v{version}/Canvas-Update.zip";
            var kind = Text("package_type"); if (kind.Length == 0) kind = "update";
            if (kind != "update" && kind != "full" && kind != "installer") return null;
            bool emergency = false;
            if (value.TryGetProperty("emergency", out var urgency))
            {
                if (urgency.ValueKind != JsonValueKind.True && urgency.ValueKind != JsonValueKind.False) return null;
                emergency = urgency.GetBoolean();
            }
            var schema = 1;
            if (value.TryGetProperty("schema_version", out var schemaValue) &&
                (schemaValue.ValueKind != JsonValueKind.Number || !schemaValue.TryGetInt32(out schema))) return null;
            if (schema != 1 && schema != CurrentSchemaVersion || schema == 1 && (kind != "update" || emergency)) return null;
            if (!Regex.IsMatch(version, @"\A\d+\.\d+\.\d+\.\d+\z") || version.Length > 31 ||
                !Regex.IsMatch(hash, @"\A[a-fA-F0-9]{64}\z") ||
                !value.TryGetProperty("size", out var sizeValue) || sizeValue.ValueKind != JsonValueKind.Number || !sizeValue.TryGetInt64(out var size) ||
                size <= 0 || size >= 2L * 1024 * 1024 * 1024 ||
                !value.TryGetProperty("download_urls", out var urls) || urls.ValueKind != JsonValueKind.Array) return null;
            long expiresAt = 0;
            if (schema == 2)
            {
                if (!Regex.IsMatch(name, kind == "installer" ? @"\A[A-Za-z0-9][A-Za-z0-9_. -]{0,120}\.exe\z" : @"\A[A-Za-z0-9][A-Za-z0-9_. -]{0,120}\.zip\z", RegexOptions.IgnoreCase) ||
                    name.Contains("..") || Regex.IsMatch(name, @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])\.", RegexOptions.IgnoreCase) ||
                    !value.TryGetProperty("expires_at", out var expiry) || expiry.ValueKind != JsonValueKind.Number ||
                    !expiry.TryGetInt64(out expiresAt) || expiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
                    expiresAt > 253402300799 || urls.GetArrayLength() > MaximumDownloadUrls) return null;
            }
            else if (name != "Canvas-Update.zip" || Text("url") != official) return null;
            var candidates = new List<string>();
            foreach (var element in urls.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.String)
                {
                    if (schema == 2) return null;
                    continue;
                }
                var url = element.GetString()?.Trim() ?? "";
                if (schema == 2)
                {
                    // 不推断供应商、域名、目录或查询参数；一条不安全地址使整份新协议清单失效。
                    if (!IsSafeDownloadUrl(url)) return null;
                }
                else
                {
                    if (!url.EndsWith(official, StringComparison.Ordinal) || url == official) continue;
                    var prefix = url.Substring(0, url.Length - official.Length);
                    if (!IsSafeDownloadUrl(prefix) || !Uri.TryCreate(prefix, UriKind.Absolute, out var proxy) ||
                        proxy.AbsolutePath != "/" || !string.IsNullOrEmpty(proxy.Query) || !string.IsNullOrEmpty(proxy.Fragment)) continue;
                }
                if (!candidates.Contains(url, StringComparer.Ordinal)) candidates.Add(url);
                if (schema == 1 && candidates.Count >= 6) break;
            }
            return candidates.Count == 0 ? null : new UpdatePackageManifest
            {
                SchemaVersion = schema, ExpiresAt = expiresAt, PackageType = kind, Emergency = emergency,
                Version = version, FileName = name, OfficialUrl = Text("url"), Sha256 = hash.ToLowerInvariant(),
                Size = size, DownloadUrls = candidates, InstallManifestSha256 = installHash.ToLowerInvariant()
            };
        }

        internal UpdateFileInfo ToFileInfo() => new()
        {
            FileName = FileName, DownloadUrl = DownloadUrls[0], FileSize = Size,
            ExpectedFileSize = Size, Sha256 = Sha256, DownloadUrls = DownloadUrls.ToList(),
            ManifestSchema = SchemaVersion, ManifestExpiresAt = ExpiresAt, PackageType = PackageType, Emergency = Emergency
        };
    }
}
