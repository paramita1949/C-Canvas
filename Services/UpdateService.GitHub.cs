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

        private static List<string> GetPackageDownloadCandidates(UpdateFileInfo file, VersionInfo version)
        {
            if (file.ManifestSchema != UpdatePackageManifest.CurrentSchemaVersion ||
                file.ExpectedFileSize <= 0 || string.IsNullOrWhiteSpace(file.Sha256) ||
                file.DownloadUrls == null || file.DownloadUrls.Count == 0 ||
                file.DownloadUrls.Any(url => !UpdatePackageManifest.IsSafeDownloadUrl(url)))
                throw new System.IO.InvalidDataException("服务端未提供有效的更新下载通道，请重新检查更新。");
            // 不拼接地址、不附加网盘或官方直连；包身份和通道顺序均来自同一计划。
            return file.DownloadUrls.Distinct(StringComparer.Ordinal).ToList();
        }

        private static async Task<HttpResponseMessage> SendPackageRequestAsync(string url, CancellationToken cancellationToken,
            bool requireHttps = false)
        {
            var current = new Uri(url);
            for (var redirects = 0; redirects <= 5; redirects++)
            {
                if (UpdatePackageManifest.IsGitHubHost(current.Host) || !string.IsNullOrEmpty(current.UserInfo))
                    throw new System.IO.IOException("下载线路指向 GitHub 官方直连，已拒绝并切换加速线路。");
                if (requireHttps && !UpdatePackageManifest.IsSafeDownloadUrl(current.AbsoluteUri))
                    throw new System.IO.IOException("更新下载通道不安全，已切换下一条通道。");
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
