#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ImageColorChanger.Services
{
    /// <summary>从自有后台取得的指定版本成品清单；官方 URL 仅用于身份校验，不作为下载线路。</summary>
    public sealed class UpdatePackageManifest
    {
        public string Version { get; set; } = "";
        public string FileName { get; set; } = "";
        public string OfficialUrl { get; set; } = "";
        public string Sha256 { get; set; } = "";
        public long Size { get; set; }
        public List<string> DownloadUrls { get; set; } = new();

        internal static bool IsGitHubHost(string host) =>
            host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".github.com", StringComparison.OrdinalIgnoreCase) ||
            host.Equals("githubusercontent.com", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);

        internal static bool IsSafeDownloadUrl(string? text)
        {
            return Uri.TryCreate(text, UriKind.Absolute, out var uri) &&
                uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo) &&
                !IsGitHubHost(uri.Host);
        }

        public static UpdatePackageManifest? Parse(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.Object) return null;
            string Text(string key) => value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String
                ? item.GetString()?.Trim() ?? "" : "";
            var version = Text("version");
            var name = Text("file_name");
            var hash = Text("sha256");
            var official = $"https://github.com/Booyong/yongmu/releases/download/v{version}/Canvas-Update.zip";
            if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+\.\d+$") || name != "Canvas-Update.zip" ||
                !Regex.IsMatch(hash, @"\A[a-fA-F0-9]{64}\z") || Text("url") != official ||
                !value.TryGetProperty("size", out var sizeValue) || sizeValue.ValueKind != JsonValueKind.Number || !sizeValue.TryGetInt64(out var size) ||
                size <= 0 || size >= 2L * 1024 * 1024 * 1024 ||
                !value.TryGetProperty("download_urls", out var urls) || urls.ValueKind != JsonValueKind.Array) return null;
            var candidates = new List<string>();
            foreach (var element in urls.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.String) continue;
                var url = element.GetString()?.Trim() ?? "";
                if (!url.EndsWith(official, StringComparison.Ordinal) || url == official) continue;
                var prefix = url.Substring(0, url.Length - official.Length);
                if (!IsSafeDownloadUrl(prefix) || !Uri.TryCreate(prefix, UriKind.Absolute, out var proxy) ||
                    proxy.AbsolutePath != "/" || !string.IsNullOrEmpty(proxy.Query) || !string.IsNullOrEmpty(proxy.Fragment)) continue;
                if (!candidates.Contains(url, StringComparer.OrdinalIgnoreCase)) candidates.Add(url);
                if (candidates.Count >= 6) break;
            }
            return candidates.Count == 0 ? null : new UpdatePackageManifest
            {
                Version = version, FileName = name, OfficialUrl = official, Sha256 = hash.ToLowerInvariant(),
                Size = size, DownloadUrls = candidates
            };
        }

        internal UpdateFileInfo ToFileInfo() => new()
        {
            FileName = FileName, DownloadUrl = DownloadUrls[0], FileSize = Size,
            ExpectedFileSize = Size, Sha256 = Sha256, DownloadUrls = DownloadUrls.ToList()
        };
    }
}
