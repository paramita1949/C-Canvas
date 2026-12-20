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
        private Task _running;
        private CancellationTokenSource _batchCancellation;
        private TaskCompletionSource<bool> _searchReady, _downloadReady;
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
        internal async Task DetectAsync(CancellationToken ct, bool force = false, bool download = false)
        {
            ct.ThrowIfCancellationRequested();
            var addresses = _addresses().Distinct().Take(64).ToArray();
            string identity = string.Join("|", addresses.Select(x => x.AbsoluteUri)) + "#" + _network();
            Task running, ready; bool usable;
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(OnlineScorePoolDetector));
                bool changed = identity != _identity;
                if (changed) { _batchCancellation?.Cancel(); _measurements = Array.Empty<Measurement>(); _identity = identity; _nextCheck = default; }
                usable = _measurements.Any(x => addresses.Contains(x.Address) && (download ? x.Download : x.Search));
                if (!force && !changed && _now() < _nextCheck && usable) return;
                if (_running == null || _running.IsCompleted || changed)
                {
                    _searchReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    _downloadReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    var searchReady = _searchReady; var downloadReady = _downloadReady;
                    var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    _batchCancellation = cancellation;
                    _running = Task.Run(() => DetectCoreAsync(addresses, identity, cancellation, searchReady, downloadReady));
                }
                running = _running; ready = download ? _downloadReady.Task : _searchReady.Task;
            }
            // 有有效测量就立即使用；冷启动只等所需能力的首个成功，不等另一种能力和整池结束。
            if (usable) return;
            await Task.WhenAny(running, ready).WaitAsync(ct).ConfigureAwait(false);
            if (running.IsCompleted) await running.ConfigureAwait(false);
        }

        private async Task DetectCoreAsync(Uri[] addresses, string identity, CancellationTokenSource cancellation,
            TaskCompletionSource<bool> searchReady, TaskCompletionSource<bool> downloadReady)
        {
            bool entered = false; var clock = Stopwatch.StartNew();
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            budget.CancelAfter(TimeSpan.FromSeconds(10));
            void Publish(Measurement measurement)
            {
                lock (_sync)
                {
                    if (_disposed || identity != _identity) return;
                    _measurements = _measurements.Where(x => x.Address != measurement.Address).Append(measurement).ToArray();
                    if (measurement.Search) searchReady.TrySetResult(true);
                    if (measurement.Download) downloadReady.TrySetResult(true);
                }
            }
            try
            {
                await _gate.WaitAsync(budget.Token).ConfigureAwait(false); entered = true;
                Random.Shared.Shuffle(addresses);
                // 原官方 API 只有仍在验签池中时才优先起探；不添加池外地址。
                addresses = addresses.OrderBy(x => x == OnlineScoreRouteConfiguration.DefaultApi ? 0 : 1).ToArray();
                using var parallel = new SemaphoreSlim(6, 6);
                await Task.WhenAll(addresses.Select(async address =>
                {
                    bool acquired = false;
                    try
                    {
                        await parallel.WaitAsync(budget.Token).ConfigureAwait(false); acquired = true;
                        var result = await ProbeAsync(address, budget.Token, Publish).ConfigureAwait(false); Publish(result);
                    }
                    catch (OperationCanceledException) when (budget.IsCancellationRequested) { }
                    finally { if (acquired) parallel.Release(); }
                })).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (budget.IsCancellationRequested) { }
            finally
            {
                lock (_sync)
                {
                    if (identity == _identity) _nextCheck = _now().AddMinutes(_measurements.Any(x => x.Search || x.Download) ? 30 : 1);
                    if (ReferenceEquals(_batchCancellation, cancellation)) _batchCancellation = null;
                }
                if (entered) _gate.Release(); cancellation.Dispose();
                ShigebenClient.LogPipeline($"stage=pool-background ms={clock.ElapsedMilliseconds} addresses={addresses.Length}");
            }
        }
        private async Task<Measurement> ProbeAsync(Uri address, CancellationToken ct, Action<Measurement> publish)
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
                    if (ShigebenClient.TryRequireResult(json.RootElement, JsonValueKind.Array, out _))
                    {
                        search = true; searchMs = clock.Elapsed.TotalMilliseconds;
                        publish(new(address, true, false, searchMs, double.MaxValue));
                    }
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
                    if (!ShigebenClient.TryRequireResult(json.RootElement, JsonValueKind.Number, out _))
                        return new(address, search, false, searchMs, downloadMs);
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
