using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ImageColorChanger.Services.OnlineScores
{
    // 一个池，两种客户端能力检测；后台无需分类、配对或排序。
    internal sealed class OnlineScorePoolDetector : IDisposable
    {
        internal sealed record Measurement(Uri Address, bool Search, bool Download, double SearchMilliseconds, double DownloadMilliseconds);
        private readonly Func<IReadOnlyList<Uri>> _addresses;
        private readonly HttpClient _http;
        private readonly Func<DateTimeOffset> _now;
        private readonly Func<string> _network;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly CancellationTokenSource _lifetime = new();
        private readonly object _sync = new();
        private Measurement[] _measurements = Array.Empty<Measurement>();
        private string _identity;
        private DateTimeOffset _nextCheck;
        private bool _disposed;
        internal IReadOnlyList<Uri> SearchAddresses { get { var allowed = _addresses(); lock (_sync) return _measurements.Where(x => x.Search && allowed.Contains(x.Address)).OrderBy(x => x.SearchMilliseconds).Select(x => x.Address).ToArray(); } }
        internal IReadOnlyList<Uri> DownloadAddresses { get { var allowed = _addresses(); lock (_sync) return _measurements.Where(x => x.Download && allowed.Contains(x.Address)).OrderBy(x => x.DownloadMilliseconds).Select(x => x.Address).ToArray(); } }
        internal OnlineScorePoolDetector(Func<IReadOnlyList<Uri>> addresses, HttpClient http,
            Func<DateTimeOffset> now = null, Func<string> network = null)
        { _addresses = addresses; _http = http; _now = now ?? (() => DateTimeOffset.UtcNow); _network = network ?? NetworkIdentity; }
        internal void ReportFailure(Uri address)
        {
            lock (_sync) { _measurements = _measurements.Where(x => x.Address != address).ToArray(); _nextCheck = default; }
        }
        internal void SeedDownloadPolicy(ScoreDownloadNodePolicy policy)
        { lock (_sync) foreach (var m in _measurements.Where(x => x.Download)) policy.Reachable(m.Address, m.DownloadMilliseconds); }
        internal async Task DetectAsync(CancellationToken ct, bool force = false)
        {
            using var token = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
            await _gate.WaitAsync(token.Token).ConfigureAwait(false);
            try
            {
                var addresses = _addresses().Distinct().Take(64).ToArray();
                string identity = string.Join("|", addresses.Select(x => x.AbsoluteUri)) + "#" + _network();
                lock (_sync)
                {
                    if (_disposed) throw new ObjectDisposedException(nameof(OnlineScorePoolDetector));
                    if (!force && identity == _identity && _now() < _nextCheck) return;
                }
                // 随机起探顺序，最多6并发；所有候选均得到一次机会，不用池中顺序当优先级。
                Random.Shared.Shuffle(addresses);
                using var parallel = new SemaphoreSlim(6, 6);
                var results = await Task.WhenAll(addresses.Select(async address =>
                {
                    await parallel.WaitAsync(token.Token).ConfigureAwait(false);
                    try { return await ProbeAsync(address, token.Token).ConfigureAwait(false); }
                    finally { parallel.Release(); }
                })).ConfigureAwait(false);
                token.Token.ThrowIfCancellationRequested();
                lock (_sync)
                {
                    if (_disposed) return;
                    _measurements = results.Where(x => x.Search || x.Download).ToArray();
                    _identity = identity;
                    _nextCheck = _now().AddMinutes(_measurements.Length > 0 ? 30 : 1);
                }
            }
            finally { _gate.Release(); }
        }
        private async Task<Measurement> ProbeAsync(Uri address, CancellationToken ct)
        {
            bool search = false, download = false;
            double searchMs = double.MaxValue, downloadMs = double.MaxValue;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var clock = Stopwatch.StartNew();
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(address, "image/searchByName?key=__canvas_route_probe__&bookId=0&musicType=0&take=1"));
                PublicWebScoreAuthorizer.ApplyApplicationHeaders(request, _now().ToUnixTimeMilliseconds());
                using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    byte[] bytes = await ShigebenClient.ReadBoundedAsync(response.Content, 65536, timeout.Token).ConfigureAwait(false);
                    using var json = JsonDocument.Parse(bytes);
                    ShigebenClient.RequireResult(json.RootElement, JsonValueKind.Array);
                    search = true; searchMs = clock.Elapsed.TotalMilliseconds;
                }
            }
            catch (Exception ex) when (ProbeError(ex)) { ct.ThrowIfCancellationRequested(); }
            try
            {
                using var downloadTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct); downloadTimeout.CancelAfter(TimeSpan.FromSeconds(4));
                var clock = Stopwatch.StartNew();
                using var ping = new HttpRequestMessage(HttpMethod.Get, new Uri(address, "ping"));
                using var response = await _http.SendAsync(ping, HttpCompletionOption.ResponseHeadersRead, downloadTimeout.Token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    byte[] bytes = await ShigebenClient.ReadBoundedAsync(response.Content, 65536, downloadTimeout.Token).ConfigureAwait(false);
                    using var json = JsonDocument.Parse(bytes);
                    ShigebenClient.RequireResult(json.RootElement, JsonValueKind.Number);
                    // HEAD只辨别接口存在，不申请票据或下载歌谱；真正成功仍需实际完整图片校验。
                    using var head = new HttpRequestMessage(HttpMethod.Head, new Uri(address, "download/image?id=0"));
                    using var capability = await _http.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, downloadTimeout.Token).ConfigureAwait(false);
                    download = capability.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized
                        or HttpStatusCode.Forbidden or HttpStatusCode.MethodNotAllowed;
                    if (download) downloadMs = clock.Elapsed.TotalMilliseconds;
                }
            }
            catch (Exception ex) when (ProbeError(ex)) { ct.ThrowIfCancellationRequested(); }
            return new(address, search, download, searchMs, downloadMs);
        }
        private static bool ProbeError(Exception ex) => ex is HttpRequestException or OperationCanceledException or JsonException
            or ScoreIntegrationException or IOException or InvalidOperationException;
        private static string NetworkIdentity()
        {
            try { return string.Join("|", NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up)
                .Select(n => n.Id + ":" + string.Join(",", n.GetIPProperties().UnicastAddresses.Select(a => a.Address.ToString())
                    .Concat(n.GetIPProperties().GatewayAddresses.Select(a => a.Address.ToString()))
                    .Concat(n.GetIPProperties().DnsAddresses.Select(a => a.ToString())))).OrderBy(x => x, StringComparer.Ordinal)); }
            catch (NetworkInformationException) { return "unknown"; }
        }
        public void Dispose()
        {
            lock (_sync) { if (_disposed) return; _disposed = true; _measurements = Array.Empty<Measurement>(); }
            _lifetime.Cancel(); _http.Dispose();
        }
    }
}
