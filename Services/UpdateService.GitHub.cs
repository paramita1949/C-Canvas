#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.Auth;

namespace ImageColorChanger.Services
{
    public partial class UpdateService
    {
        private static readonly Dictionary<string, (UpdatePackageManifest? Manifest, DateTimeOffset Expiry)> PackageManifests = new();
        private static HttpClient _packageHttpClient = CreatePackageHttpClient();
        private static TimeSpan _downloadSpeedWindow = TimeSpan.FromSeconds(12);
        private static long _downloadMinimumBytesPerSecond = 16 * 1024;

        private static HttpClient CreatePackageHttpClient()
        {
            // 禁止自动跟随镜像的 302 到 GitHub 官方资产域名，避免暗中变成直连。
            var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            client.DefaultRequestHeaders.Add("User-Agent", "Canvas-Cast-Updater");
            client.Timeout = TimeSpan.FromMinutes(5);
            return client;
        }

        public static void SetUpdatePackageManifest(UpdatePackageManifest? manifest)
        {
            lock (DownloadEndpointGate)
            {
                PackageManifests.Clear();
                if (manifest != null) PackageManifests[manifest.Version] = (manifest, DateTimeOffset.UtcNow.AddMinutes(5));
            }
        }

        private static async Task<UpdatePackageManifest?> TryGetGitHubPackageAsync(string version, CancellationToken cancellationToken)
        {
            lock (DownloadEndpointGate)
            {
                if (PackageManifests.TryGetValue(version, out var cached) && cached.Expiry > DateTimeOffset.UtcNow)
                    return cached.Manifest;
            }
            UpdatePackageManifest? manifest = null;
            foreach (var baseUrl in AuthEndpointCatalog.ApiBaseUrls)
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(TimeSpan.FromSeconds(3));
                    using var content = new StringContent(JsonSerializer.Serialize(new { action = "update-package", version }), Encoding.UTF8, "application/json");
                    using var response = await _httpClient.PostAsync(baseUrl.TrimEnd('/') + AuthEndpointCatalog.ClientUsageReportEndpoint, content, timeout.Token).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode) continue;
                    using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
                    if (document.RootElement.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True &&
                        document.RootElement.TryGetProperty("update_package", out var package))
                    {
                        manifest = UpdatePackageManifest.Parse(package);
                        if (manifest?.Version != version) manifest = null;
                    }
                    break;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception) { /* 后台旧版本、草稿、未发布或网络失败：保留旧网盘链路。 */ }
            }
            lock (DownloadEndpointGate)
            {
                if (PackageManifests.Count >= 16) PackageManifests.Clear();
                PackageManifests[version] = (manifest, DateTimeOffset.UtcNow.AddSeconds(manifest == null ? 30 : 300));
            }
            return manifest;
        }

        private static List<string> GetPackageDownloadCandidates(UpdateFileInfo file, VersionInfo version)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(file.Sha256))
                candidates.AddRange((file.DownloadUrls ?? new()).Where(UpdatePackageManifest.IsSafeDownloadUrl));
            candidates.AddRange(GetOrderedDownloadBaseUrlsSnapshot().SelectMany(baseUrl =>
                BuildFileDownloadCandidateUrls(baseUrl, version.Version, file.FileName))
                .Where(url => Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                    (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) &&
                    string.IsNullOrEmpty(uri.UserInfo) && !UpdatePackageManifest.IsGitHubHost(uri.Host)));
            return candidates.Distinct(StringComparer.Ordinal).ToList();
        }

        private static async Task<HttpResponseMessage> SendPackageRequestAsync(string url, CancellationToken cancellationToken)
        {
            var current = new Uri(url);
            for (var redirects = 0; redirects <= 5; redirects++)
            {
                if (UpdatePackageManifest.IsGitHubHost(current.Host) || !string.IsNullOrEmpty(current.UserInfo))
                    throw new System.IO.IOException("下载线路指向 GitHub 官方直连，已拒绝并切换加速线路。");
                using var request = new HttpRequestMessage(HttpMethod.Get, current);
                var response = await _packageHttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if ((int)response.StatusCode >= 300 && (int)response.StatusCode <= 399 && response.Headers.Location != null)
                {
                    var next = new Uri(current, response.Headers.Location);
                    response.Dispose();
                    if (next.Scheme != Uri.UriSchemeHttps || UpdatePackageManifest.IsGitHubHost(next.Host) || !string.IsNullOrEmpty(next.UserInfo))
                        throw new System.IO.IOException("下载线路跳转至官方直连或不安全地址，已拒绝并切换线路。");
                    current = next;
                    continue;
                }
                return response;
            }
            throw new System.IO.IOException("下载线路跳转次数过多。");
        }
    }
}
