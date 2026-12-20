using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ImageColorChanger.Services.OnlineScores
{
    public enum OnlineScoreSearchMode { Local, Name, Lyrics }
    public enum OnlineScoreKindFilter { All, Structured, OriginalImage }
    public sealed record ScoreCapabilities(bool? HasStructuredNotation, bool? HasOriginalImage);

    // 外部 id 不进入本地 MediaFile 的主键域；bId 始终为伴奏标识。
    public sealed class OnlineScoreResult : INotifyPropertyChanged
    {
        public int Id { get; init; }
        public string Name { get; init; }
        public string BookName { get; init; }
        public int? BookId { get; init; }
        public int No { get; init; }
        public int AccompanimentId { get; init; }
        public int Matched { get; init; }
        // 站点曲目编号，不是搜索排序序号；缺失时留空，不编造编号。
        public string NumberLabel => No > 0 ? No.ToString(CultureInfo.InvariantCulture) : "";
        public string BookDisplayName => string.IsNullOrWhiteSpace(BookName) ? "歌本未解析" : BookName;
        public string Description => $"{BookName ?? "歌本未解析"} · {No} 号";
        public bool IsDownloaded { get; private set; }
        internal void SetDownloaded(bool value)
        {
            if (IsDownloaded == value) return;
            IsDownloaded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsDownloaded)));
        }
        public bool IsPreparingDownload { get; private set; }
        internal void SetPreparingDownload(bool value)
        {
            if (IsPreparingDownload == value) return;
            IsPreparingDownload = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPreparingDownload)));
        }
        private bool? _lyricsAvailable;
        public bool HasLyrics => _lyricsAvailable == true;
        private ScoreCapabilities _capabilities = new(null, null);
        public bool? HasStructuredNotation => _capabilities.HasStructuredNotation;
        public bool? HasOriginalImage => _capabilities.HasOriginalImage;
        public bool HasStructured => HasStructuredNotation == true;
        public bool MatchesKind(OnlineScoreKindFilter kind) => kind switch
        {
            OnlineScoreKindFilter.All => true,
            OnlineScoreKindFilter.Structured => HasStructured,
            OnlineScoreKindFilter.OriginalImage => HasOriginalImage == true,
            _ => false
        };
        internal void SetCapabilities(ScoreCapabilities capabilities)
        {
            if (capabilities == null || _capabilities == capabilities) return;
            _capabilities = capabilities;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasStructuredNotation)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasOriginalImage)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasStructured)));
        }
        internal void SetLyricsAvailability(bool available)
        {
            if (_lyricsAvailable == available) return;
            _lyricsAvailable = available;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasLyrics)));
        }
        public event PropertyChangedEventHandler PropertyChanged;
    }

    public sealed record ScoreTextPart(string Text, bool Highlight);
    public sealed class ScoreIntegrationException : Exception
    {
        public ScoreIntegrationException(string message) : base(message) { }
    }

    internal sealed class ScoreNodeTransportException : HttpRequestException
    {
        public ScoreNodeTransportException(int status) : base("下载节点 HTTP " + status, null, (System.Net.HttpStatusCode)status) { }
    }

    // 位图内容损坏是本节点下载失败，可以换源；业务拒绝仍是终止性错误。
    internal sealed class ScoreNodeImageException : HttpRequestException
    {
        public ScoreNodeImageException() : base("图片内容无效或不完整") { }
    }

    public interface IScoreRequestAuthorizer
    {
        Task AuthorizeAsync(HttpRequestMessage request, CancellationToken cancellationToken);
    }

    // 由站方认可的签名服务按实际请求签发短时请求头；不包含前端应用材料或设备 secret。
    // 签名服务只通过 HTTPS 调用，禁止重定向；凭据不写配置/日志/磁盘缓存。
    public sealed class BrokerScoreAuthorizer : IScoreRequestAuthorizer, IDisposable
    {
        private readonly Uri _endpoint;
        private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false });
        private static readonly string[] Required = { "appid", "timestamp", "token", "X-Device-Id", "X-Device-Timestamp", "X-Device-Nonce", "X-Device-Sign" };
        public BrokerScoreAuthorizer(Uri endpoint)
        {
            if (endpoint.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(endpoint.UserInfo))
                throw new ScoreIntegrationException("签名服务必须是站方认可的 HTTPS 地址。");
            _endpoint = endpoint;
            _http.Timeout = TimeSpan.FromSeconds(12);
        }
        public async Task AuthorizeAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            byte[] body = request.Content == null ? Array.Empty<byte>() : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            using var query = new HttpRequestMessage(HttpMethod.Post, _endpoint);
            query.Content = new StringContent(JsonSerializer.Serialize(new
            {
                method = request.Method.Method, uri = request.RequestUri.AbsoluteUri,
                bodySha256 = Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant()
            }), Encoding.UTF8, "application/json");
            using var response = await _http.SendAsync(query, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode) throw new ScoreIntegrationException("诗歌本签名服务暂不可用，请检查合法接入配置。");
            byte[] bytes = await ShigebenClient.ReadBoundedAsync(response.Content, 64 * 1024, cancellationToken);
            using var json = JsonDocument.Parse(bytes);
            var headers = ShigebenClient.RequireResult(json.RootElement, JsonValueKind.Object);
            if (!headers.TryGetProperty("headers", out headers) || headers.ValueKind != JsonValueKind.Object)
                throw new ScoreIntegrationException("签名服务响应缺少 headers。");
            var allowed = Required.Concat(new[] { "loginName", "Authorization" }).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var item in headers.EnumerateObject())
            {
                if (!allowed.Contains(item.Name) || item.Value.ValueKind != JsonValueKind.String) continue;
                string value = item.Value.GetString();
                if (value?.IndexOfAny(new[] { '\r', '\n' }) >= 0) throw new ScoreIntegrationException("签名服务返回无效请求头。");
                request.Headers.Remove(item.Name);
                if (!request.Headers.TryAddWithoutValidation(item.Name, value)) throw new ScoreIntegrationException("签名服务返回无效请求头。");
            }
            if (Required.Any(name => !request.Headers.TryGetValues(name, out var values) || values.All(string.IsNullOrWhiteSpace)))
                throw new ScoreIntegrationException("签名服务未提供完整应用/设备认证头。");
        }
        public void Dispose() => _http.Dispose();
    }

    public sealed class ShigebenClient : IDisposable
    {
        internal static void LogPipeline(string detail)
        {
            Trace.WriteLine("[ScorePipeline] " + detail);
            ImageColorChanger.Utils.StartupPerfLogger.Mark("ScorePipeline", detail);
        }
        private readonly HttpClient _http;
        private readonly IScoreRequestAuthorizer _authorizer;
        private readonly Uri _api;
        private OnlineScoreRouteConfiguration _routes;
        private readonly ScoreDownloadNodePolicy _apiNodePolicy = new(null);
        private readonly SemaphoreSlim _apiProbeGate = new(1, 1);
        private string _routeRevision;
        private readonly Uri _downloadHost;
        private readonly bool _allowSessionDownload;
        private IReadOnlyList<Uri> _downloadHosts;
        private DateTimeOffset _downloadHostsLoaded;
        private readonly ScoreDownloadNodePolicy _nodePolicy;
        private readonly ScoreDownloadHostCatalog _hostCatalog;
        private TimeSpan _downloadHostsLifetime = TimeSpan.FromHours(1);
        private readonly SemaphoreSlim _downloadGate = new(1, 1);
        private string _downloadNetworkSignature;
        private readonly SemaphoreSlim _lyricsFetchGate = new(2, 2);
        private readonly Dictionary<int, (string Text, DateTimeOffset Expires)> _lyricsTexts = new();
        private readonly Dictionary<int, LyricsRequest> _lyricsRequests = new();
        private sealed class LyricsRequest
        {
            public CancellationTokenSource Cancellation { get; } = new();
            public Task<string> Task { get; set; }
            public int Waiters { get; set; }
        }
        // 歌本缓存串行合并；单歌本索引最多3路并发，不取谱文、原图或票据。
        private readonly SemaphoreSlim _capabilityGate = new(2, 2);
        private readonly SemaphoreSlim _bookNamesGate = new(1, 1);
        private readonly CancellationTokenSource _capabilityLifetime = new();
        private readonly Dictionary<int, Task<Dictionary<int, ScoreCapabilities>>> _bookRequests = new();
        private Dictionary<string, int> _bookIdsByName;
        private DateTimeOffset _bookIdsLoaded;
        private readonly Dictionary<int, (Dictionary<int, ScoreCapabilities> Items, DateTimeOffset Expires)> _bookCapabilities = new();
        public const int MaxImageBytes = 20 * 1024 * 1024;

        public ShigebenClient(HttpClient http, IScoreRequestAuthorizer authorizer, Uri api, Uri downloadHost, bool allowSessionDownload)
            : this(http, authorizer, api, downloadHost, allowSessionDownload,
                new ScoreDownloadNodePolicy(authorizer is PublicWebScoreAuthorizer || authorizer is BrokerScoreAuthorizer
                    ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanvasCast", "OnlineScores", "download-node-health.json") : null)) { }

        public ShigebenClient(HttpClient http, IScoreRequestAuthorizer authorizer, Uri api, Uri downloadHost, bool allowSessionDownload, ScoreDownloadNodePolicy nodePolicy)
            : this(http, authorizer, api, downloadHost, allowSessionDownload, nodePolicy,
                api.Host == "api.shigeben.xyz" ? new ScoreDownloadHostCatalog(ScoreDownloadHostCatalog.BuiltInHosts(),
                    authorizer is PublicWebScoreAuthorizer || authorizer is BrokerScoreAuthorizer
                        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanvasCast", "OnlineScores", "download-hosts.dpapi") : null) : null) { }

        public ShigebenClient(HttpClient http, IScoreRequestAuthorizer authorizer, Uri api, Uri downloadHost, bool allowSessionDownload,
            ScoreDownloadNodePolicy nodePolicy, ScoreDownloadHostCatalog hostCatalog)
        {
            _http = http; _authorizer = authorizer; _api = api; _downloadHost = downloadHost;
            _allowSessionDownload = allowSessionDownload; _nodePolicy = nodePolicy ?? new ScoreDownloadNodePolicy(null); _hostCatalog = hostCatalog;
        }

        public static ShigebenClient FromApprovedConfiguration()
        {
            var api = new Uri("https://api.shigeben.xyz/api/");
            string path = Path.Combine(AppContext.BaseDirectory, "shigeben-integration.json");
            if (!File.Exists(path))
                return CreatePublicClient(null, allowDownload: true);
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var root = json.RootElement;
            string hostText = GetString(root, "downloadHost");
            Uri host = null;
            if (!string.IsNullOrWhiteSpace(hostText) && (!Uri.TryCreate(hostText, UriKind.Absolute, out host) ||
                host.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(host.UserInfo) ||
                !string.IsNullOrEmpty(host.Query) || !string.IsNullOrEmpty(host.Fragment)))
                throw new ScoreIntegrationException("诗歌本下载节点配置无效，需要 HTTPS 地址。");
            if (host != null) host = new Uri(host.AbsoluteUri.TrimEnd('/') + "/");
            bool permit = !root.TryGetProperty("allowSessionImageDownload", out var value) || value.ValueKind == JsonValueKind.True;
            string signerText = GetString(root, "signerEndpoint");
            if (string.IsNullOrWhiteSpace(signerText)) return CreatePublicClient(host, permit);
            if (!Uri.TryCreate(signerText, UriKind.Absolute, out var signer)) throw new ScoreIntegrationException("诗歌本签名服务配置无效。");
            var routes = OnlineScoreRouteConfiguration.Shared;
            var http = OnlineScoreHttpTransport.Create(routes, TimeSpan.FromSeconds(20));
            return new ShigebenClient(http, new BrokerScoreAuthorizer(signer), api, host, permit) { _routes = routes };
        }

        private static ShigebenClient CreatePublicClient(Uri downloadHost, bool allowDownload)
        {
            var routes = OnlineScoreRouteConfiguration.Shared;
            var http = OnlineScoreHttpTransport.Create(routes, TimeSpan.FromSeconds(20));
            return new ShigebenClient(http, new PublicWebScoreAuthorizer(downloadHost, routes),
                OnlineScoreRouteConfiguration.DefaultApi, downloadHost, allowDownload) { _routes = routes };
        }

        public static string[] Tokenize(string text) => (text ?? "").Replace('\u3000', ' ').Split((char[])null, StringSplitOptions.RemoveEmptyEntries);

        public async Task<IReadOnlyList<OnlineScoreResult>> SearchAsync(string text, OnlineScoreSearchMode mode, CancellationToken ct)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return Array.Empty<OnlineScoreResult>();
            if (text.Length > 200) throw new ScoreIntegrationException("搜索关键词不能超过 200 字。");
            using var request = mode switch
            {
                OnlineScoreSearchMode.Name => new HttpRequestMessage(HttpMethod.Get,
                    new Uri(_api, "image/searchByName?key=" + Uri.EscapeDataString(text) + "&bookId=0&musicType=0&take=200")),
                OnlineScoreSearchMode.Lyrics => CreatePost("image/searchEx", Tokenize(text)),
                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            };
            if (mode == OnlineScoreSearchMode.Lyrics)
            {
                request.Headers.Add("searchType", "0"); request.Headers.Add("bookId", "0"); request.Headers.Add("musicType", "0");
            }
            using var json = await SendJsonAsync(request, ct);
            var array = RequireResult(json.RootElement, JsonValueKind.Array);
            var list = new List<OnlineScoreResult>();
            var seen = new HashSet<int>();
            foreach (var row in array.EnumerateArray())
            {
                int id = GetInt(row, "id"); string name = GetString(row, "name");
                if (id <= 0 || string.IsNullOrWhiteSpace(name) || !seen.Add(id)) continue;
                int bookId = GetInt(row, "bookId");
                list.Add(new OnlineScoreResult { Id = id, Name = name, BookName = GetString(row, "bookName"),
                    BookId = bookId > 0 ? bookId : null, No = GetInt(row, "no"), AccompanimentId = GetInt(row, "bId"), Matched = GetInt(row, "matched") });
                if (list.Count >= 200) break;
            }
            return list;
        }

        public async Task<IReadOnlyList<ScoreTextPart>> GetLyricsPreviewAsync(int id, string text, CancellationToken ct)
        {
            using var request = CreatePost("image/lyrics", Tokenize(text));
            request.Headers.Add("id", id.ToString(CultureInfo.InvariantCulture));
            using var json = await SendJsonAsync(request, ct);
            var result = RequireResult(json.RootElement, JsonValueKind.Object);
            return CreatePreview(GetString(result, "text") ?? "", result.TryGetProperty("highlights", out var highlights) ? highlights : default);
        }

        public async Task<ScoreCapabilities> GetCapabilitiesAsync(OnlineScoreResult score, CancellationToken ct)
        {
            var items = await GetBookCapabilitiesAsync(score, ct);
            return items.TryGetValue(score.Id, out var capabilities) ? capabilities : new ScoreCapabilities(null, null);
        }

        // 一次返回整个歌本，UI可批量更新同歌本结果；搜索响应缺少类型字段时才走索引。
        public async Task<IReadOnlyDictionary<int, ScoreCapabilities>> GetBookCapabilitiesAsync(OnlineScoreResult score, CancellationToken ct)
        {
            if (score == null || score.Id <= 0) throw new ArgumentOutOfRangeException(nameof(score));
            ct.ThrowIfCancellationRequested();
            int bookId = score.BookId ?? 0;
            if (bookId <= 0)
            {
                await _bookNamesGate.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    if (_bookIdsByName == null || DateTimeOffset.UtcNow - _bookIdsLoaded > TimeSpan.FromHours(1))
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_api, "catalogue/book?ts=0&full=true"));
                        using var json = await SendJsonAsync(request, ct).ConfigureAwait(false);
                        var books = RequireResult(json.RootElement, JsonValueKind.Array);
                        var names = new Dictionary<string, int>(StringComparer.Ordinal);
                        foreach (var book in books.EnumerateArray())
                        {
                            int id = GetInt(book, "id"); string name = GetString(book, "name");
                            if (id <= 0 || string.IsNullOrWhiteSpace(name)) continue;
                            if (names.TryGetValue(name, out int previous) && previous != id) names[name] = 0;
                            else if (!names.ContainsKey(name)) names[name] = id;
                        }
                        _bookIdsByName = names; _bookIdsLoaded = DateTimeOffset.UtcNow;
                    }
                    if (string.IsNullOrWhiteSpace(score.BookName) || !_bookIdsByName.TryGetValue(score.BookName, out bookId) || bookId <= 0)
                        return new Dictionary<int, ScoreCapabilities>();
                }
                finally { _bookNamesGate.Release(); }
            }
            Task<Dictionary<int, ScoreCapabilities>> pending;
            lock (_bookCapabilities)
            {
                if (_bookCapabilities.TryGetValue(bookId, out var cached) && cached.Expires > DateTimeOffset.UtcNow)
                    return cached.Items;
                if (!_bookRequests.TryGetValue(bookId, out pending))
                {
                    pending = LoadBookAndCacheAsync(bookId);
                    _bookRequests[bookId] = pending;
                    _ = pending.ContinueWith(task =>
                        LogPipeline("stage=book-index-failed type=" + task.Exception.GetBaseException().GetType().Name),
                        CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                }
            }
            return await pending.WaitAsync(ct).ConfigureAwait(false);
        }

        private async Task<Dictionary<int, ScoreCapabilities>> LoadBookAndCacheAsync(int bookId)
        {
            // 先让调用者登记在途任务；同歌本合并，不同歌本最多两路、各自最多三路索引。
            await Task.Yield();
            bool entered = false; var clock = Stopwatch.StartNew();
            try
            {
                await _capabilityGate.WaitAsync(_capabilityLifetime.Token).ConfigureAwait(false); entered = true;
                var items = await LoadBookCapabilitiesAsync(bookId, _capabilityLifetime.Token).ConfigureAwait(false);
                lock (_bookCapabilities)
                {
                    if (_bookCapabilities.Count >= 32) _bookCapabilities.Remove(_bookCapabilities.OrderBy(x => x.Value.Expires).First().Key);
                    _bookCapabilities[bookId] = (items, DateTimeOffset.UtcNow.AddMinutes(10));
                }
                LogPipeline($"stage=book-index book={bookId} ms={clock.ElapsedMilliseconds} items={items.Count}");
                return items;
            }
            finally
            {
                if (entered) _capabilityGate.Release();
                lock (_bookCapabilities) _bookRequests.Remove(bookId);
            }
        }

        private async Task<Dictionary<int, ScoreCapabilities>> LoadBookCapabilitiesAsync(int bookId, CancellationToken ct)
        {
            using var parallel = new SemaphoreSlim(3, 3);
            string query = "?bookId=" + bookId.ToString(CultureInfo.InvariantCulture);
            async Task<JsonDocument> Fetch(string path)
            {
                await parallel.WaitAsync(ct);
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_api, path));
                    return await SendJsonAsync(request, ct).ConfigureAwait(false);
                }
                finally { parallel.Release(); }
            }
            async Task<Dictionary<int, bool?>> ReadImages()
            {
                using var json = await Fetch("catalogue/image" + query + "&ts=0").ConfigureAwait(false);
                var images = new Dictionary<int, bool?>();
                foreach (var image in RequireResult(json.RootElement, JsonValueKind.Array).EnumerateArray())
                {
                    int id = GetInt(image, "id");
                    if (id <= 0 || (image.TryGetProperty("isDeleted", out var deleted) && deleted.ValueKind == JsonValueKind.True)) continue;
                    // 0/缺失仍是未知，不假定有图或无图。
                    images[id] = image.TryGetProperty("fileSize", out var size) && size.ValueKind == JsonValueKind.Number &&
                        size.TryGetInt64(out long bytes) && bytes > 0 ? true : null;
                }
                return images;
            }
            async Task<HashSet<int>> ReadStructured(string path)
            {
                using var json = await Fetch(path + query).ConfigureAwait(false);
                var ids = new HashSet<int>();
                foreach (var item in RequireResult(json.RootElement, JsonValueKind.Array).EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out int id) || id <= 0)
                        throw new ScoreIntegrationException("诗歌本类型索引结构发生变化。");
                    ids.Add(id);
                }
                return ids;
            }
            var imagesTask = ReadImages();
            var indexTasks = new[] { "Pu/Done", "Pu/ToCheck", "Pu/big/Done", "Pu/big/ToCheck" }.Select(ReadStructured).ToArray();
            // 全部成功才发布缓存；失败/取消也等所有任务退出，避免释放正在使用的信号量。
            await Task.WhenAll(indexTasks.Cast<Task>().Append(imagesTask)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var structuredIds = new HashSet<int>(indexTasks.SelectMany(task => task.Result));
            var capabilities = imagesTask.Result.ToDictionary(x => x.Key, x => new ScoreCapabilities(structuredIds.Contains(x.Key), x.Value));
            foreach (int id in structuredIds) if (!capabilities.ContainsKey(id)) capabilities[id] = new ScoreCapabilities(true, null);
            return capabilities;
        }

        // 查询歌词正文是否存在，只读文字到内存；不取谱文、票据、图片，不写 YM/数据库。
        // 未知/请求失败与“无歌词”不同，失败不缓存，也不亮绿点。
        public async Task<bool> GetLyricsAvailabilityAsync(int id, CancellationToken ct)
        {
            // 行提示和实际打开共用完整正文及在途请求，不再取过全文却只缓存一个bool。
            return !string.IsNullOrWhiteSpace(await GetFullLyricsAsync(id, ct).ConfigureAwait(false));
        }

        private void CacheLyricsText(int id, string text)
        {
            lock (_lyricsTexts)
            {
                if (_lyricsTexts.Count >= 512 && !_lyricsTexts.ContainsKey(id))
                    _lyricsTexts.Remove(_lyricsTexts.OrderBy(item => item.Value.Expires).First().Key);
                _lyricsTexts[id] = (text, DateTimeOffset.UtcNow.AddMinutes(string.IsNullOrWhiteSpace(text) ? 2 : 10));
            }
        }

        // 普通歌词全文接口；与 /image/lyrics 搜索命中预览分离，不裁剪正文。
        public async Task<string> GetFullLyricsAsync(int id, CancellationToken ct)
        {
            if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
            ct.ThrowIfCancellationRequested();
            LyricsRequest request;
            lock (_lyricsTexts)
            {
                if (_lyricsTexts.TryGetValue(id, out var cached) && cached.Expires > DateTimeOffset.UtcNow)
                    return cached.Text;
                if (!_lyricsRequests.TryGetValue(id, out request))
                {
                    request = new LyricsRequest();
                    var token = request.Cancellation.Token;
                    // 不持有UI同步上下文；同首共享请求，各调用者仍能独立取消等待。
                    request.Task = Task.Run(() => FetchFullLyricsAsync(id, token));
                    _lyricsRequests.Add(id, request);
                }
                request.Waiters++;
            }
            try { return await request.Task.WaitAsync(ct).ConfigureAwait(false); }
            finally
            {
                bool release;
                lock (_lyricsTexts)
                {
                    release = --request.Waiters == 0;
                    if (release && _lyricsRequests.TryGetValue(id, out var current) && ReferenceEquals(current, request))
                        _lyricsRequests.Remove(id);
                }
                if (release)
                {
                    // 只有最后一个等待者离开才取消共享请求；完成后才释放CTS并观察异常。
                    if (!request.Task.IsCompleted) request.Cancellation.Cancel();
                    _ = request.Task.ContinueWith(completed =>
                    {
                        _ = completed.Exception;
                        request.Cancellation.Dispose();
                    }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
            }
        }

        private async Task<string> FetchFullLyricsAsync(int id, CancellationToken ct)
        {
            await _lyricsFetchGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                ct.ThrowIfCancellationRequested();
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    new Uri(_api, "download/text?id=" + id.ToString(CultureInfo.InvariantCulture)));
                using var json = await SendJsonAsync(request, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                // “未编辑”是这首歌没有歌词的正常状态，不是网络/权限失败。
                // 只匹配该明确业务响应，其余错误仍交由 RequireResult 严格校验。
                if (json.RootElement.ValueKind == JsonValueKind.Object &&
                    json.RootElement.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.Number &&
                    code.TryGetInt32(out int status) && status == 0 &&
                    GetString(json.RootElement, "msg") == "歌词未编辑")
                {
                    CacheLyricsText(id, "");
                    return "";
                }
                string lyrics = RequireResult(json.RootElement, JsonValueKind.String).GetString() ?? "";
                CacheLyricsText(id, lyrics);
                return lyrics;
            }
            finally { _lyricsFetchGate.Release(); }
        }

        public static IReadOnlyList<ScoreTextPart> CreatePreview(string text, JsonElement highlights)
        {
            var ranges = new List<(int Start, int End)>();
            if (highlights.ValueKind == JsonValueKind.Array)
                foreach (var h in highlights.EnumerateArray())
                {
                    int start = 0, length = 0;
                    if (h.ValueKind == JsonValueKind.Array && h.GetArrayLength() >= 2)
                    { if (h[0].ValueKind != JsonValueKind.Number || h[1].ValueKind != JsonValueKind.Number || !h[0].TryGetInt32(out start) || !h[1].TryGetInt32(out length)) continue; }
                    else if (h.ValueKind == JsonValueKind.Object) { start = GetInt(h, "start"); length = GetInt(h, "length"); }
                    else continue;
                    if (length <= 0 || start >= text.Length || (long)start + length <= 0) continue;
                    int s = Math.Max(0, start), e = (int)Math.Min(text.Length, (long)start + length);
                    if (s > 0 && char.IsLowSurrogate(text[s]) && char.IsHighSurrogate(text[s - 1])) s--;
                    if (e < text.Length && e > 0 && char.IsHighSurrogate(text[e - 1]) && char.IsLowSurrogate(text[e])) e++;
                    ranges.Add((s, e));
                }
            ranges.Sort((a, b) => a.Start.CompareTo(b.Start));
            var merged = new List<(int Start, int End)>();
            foreach (var range in ranges)
                if (merged.Count > 0 && range.Start <= merged[^1].End)
                    merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, range.End));
                else merged.Add(range);
            int offset = merged.Count > 0 ? Math.Max(0, merged[0].Start - 30) : 0;
            if (offset > 0 && char.IsLowSurrogate(text[offset])) offset--;
            int limit = Math.Min(text.Length, offset + 220);
            if (limit < text.Length && limit > 0 && char.IsHighSurrogate(text[limit - 1])) limit++;
            var parts = new List<ScoreTextPart>();
            if (offset > 0) parts.Add(new ScoreTextPart("…", false));
            int position = offset;
            foreach (var range in merged.Where(r => r.End > offset && r.Start < limit))
            {
                int s = Math.Max(offset, range.Start), e = Math.Min(limit, range.End);
                if (s > position) parts.Add(new ScoreTextPart(text[position..s], false));
                parts.Add(new ScoreTextPart(text[s..e], true)); position = e;
            }
            if (position < limit) parts.Add(new ScoreTextPart(text[position..limit], false));
            if (limit < text.Length) parts.Add(new ScoreTextPart("…", false));
            return parts;
        }

        // /download/pu 返回谱面数据，不是位图；保持所选 id，独立排版后交给同一图片显示链路。
        public async Task<string> GetNotationAsync(int id, int type, CancellationToken ct)
        {
            if (!_allowSessionDownload) throw new ScoreIntegrationException("当前配置未允许歌谱下载。已保留原画面。");
            if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
            if (type is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(type));
            for (int attempt = 0; ; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_api,
                    "download/pu?id=" + id.ToString(CultureInfo.InvariantCulture) + "&type=" + type));
                try
                {
                    using var json = await SendJsonAsync(request, ct);
                    var root = json.RootElement;
                    // 只有明确的“不存在”才能换获取方式；权限拒绝、非 JSON、协议变化不能伪装成没有谱。
                    if (GetInt(root, "code") == 0 && GetString(root, "msg") == "歌谱不存在") return null;
                    string source = RequireResult(root, JsonValueKind.String).GetString();
                    if (string.IsNullOrWhiteSpace(source) || Encoding.UTF8.GetByteCount(source) > ScoreNotationRenderer.MaxSourceBytes)
                        throw new ScoreIntegrationException("结构化歌谱内容为空或超过大小限制。");
                    return source;
                }
                // 只读请求遇到已观察到的短暂连接失败时有限重试，重新生成应用头。
                // 业务/设备/账户拒绝绝不重试，也不更换身份。
                catch (HttpRequestException) when (attempt == 0 && !ct.IsCancellationRequested) { }
                catch (OperationCanceledException) when (attempt == 0 && !ct.IsCancellationRequested) { }
                await Task.Delay(300, ct);
            }
        }

        public Task<string> DownloadScoreAsync(int id, string directory, CancellationToken ct) =>
            DownloadScoreWithProgressAsync(id, directory, ct, null);

        public async Task<string> DownloadScoreWithProgressAsync(int id, string directory, CancellationToken ct,
            IProgress<ScoreDownloadProgress> progress)
        {
            if (!_allowSessionDownload) throw new ScoreIntegrationException("当前配置未允许歌谱下载。已保留原画面。");
            ct.ThrowIfCancellationRequested();
            progress?.Report(new(ScoreDownloadStage.Preparing, "正在准备歌谱…"));
            string reason = null;
            for (int type = 0; type <= 1; type++)
            {
                string source;
                try { source = await GetNotationAsync(id, type, ct); }
                catch (HttpRequestException) { ct.ThrowIfCancellationRequested(); throw new ScoreIntegrationException("结构化谱文接口连接失败；未改用原图，原画面保留，请重试。"); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ScoreIntegrationException("结构化谱文接口超时；未改用原图，原画面保留，请重试。"); }
                if (source == null) continue;
                ct.ThrowIfCancellationRequested();
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, id + "-" + Guid.NewGuid().ToString("N") + StructuredScoreDocument.Extension);
                // 原始谱文先落地。渲染能力不足不能伪装成“无结构谱”并下载原图。
                var document = new StructuredScoreDocument { ShigebenId = id, NotationType = type,
                    Id = "shigeben:" + id, Title = "诗歌本歌谱 " + id, Notation = source };
                document.Save(path);
                progress?.Report(new(ScoreDownloadStage.Completed, "结构化谱文已取得"));
                return path;
            }
            try { return await DownloadImageWithProgressAsync(id, directory, ct, progress); }
            catch (ScoreIntegrationException ex)
            {
                throw new ScoreIntegrationException((reason ?? "此版本没有可用的结构化简谱。") + " " + ex.Message);
            }
        }

        // 只取得新票据，不持久化临时 URL。文件生命周期由本地歌谱库管理。
        public Task<string> DownloadImageAsync(int id, string directory, CancellationToken ct) =>
            DownloadImageWithProgressAsync(id, directory, ct, null);

        public async Task<string> DownloadImageWithProgressAsync(int id, string directory, CancellationToken ct,
            IProgress<ScoreDownloadProgress> progress)
        {
            if (!_allowSessionDownload) throw new ScoreIntegrationException("未确认歌谱图片下载/会话缓存许可，当前不能下载。请先取得站方许可。");
            if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
            ct.ThrowIfCancellationRequested();
            await _downloadGate.WaitAsync(ct);
            try
            {
                string network = GetDownloadNetworkSignature();
                if (network != null && network != _downloadNetworkSignature)
                {
                    _downloadNetworkSignature = network;
                    _nodePolicy.ResetNetworkMeasurements();
                    _downloadHosts = null;
                }
                var hosts = await GetDownloadHostsAsync(ct);
                var candidates = _nodePolicy.Rank(hosts);
                if (candidates.Count == 0) throw new ScoreIntegrationException(_nodePolicy.Unavailable(hosts));
                // 只有实际文件成功才保持线路；ping只测可达性/耗时，不假装下载已成功。
                if (_nodePolicy.RequiresProbe(hosts))
                {
                    progress?.Report(new(ScoreDownloadStage.ProbingNodes, "正在选择可用下载线路…"));
                    await ProbeDownloadNodesAsync(candidates, ct);
                }
                bool previousFailed = false;
                foreach (var host in _nodePolicy.Rank(hosts))
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(previousFailed
                        ? new(ScoreDownloadStage.SwitchingNode, "当前线路下载失败，正在切换备用线路…")
                        : new(ScoreDownloadStage.Downloading, "正在下载歌谱…"));
                    var clock = Stopwatch.StartNew();
                    try
                    {
                        string path = await DownloadImageFromHostAsync(id, directory, host, ct);
                        _nodePolicy.Success(host, clock.Elapsed.TotalMilliseconds);
                        if (_routes?.Current?.AddressPool == null && _routes?.Current?.DownloadRoutes.Any(route => route.BaseUri == host) != true)
                            _hostCatalog?.RecordSuccess(host); // 可撤销的官网线路不混入旧官方节点缓存。
                        progress?.Report(new(ScoreDownloadStage.Completed, ""));
                        return path;
                    }
                    catch (ScoreNodeImageException) { ct.ThrowIfCancellationRequested(); _nodePolicy.Failure(host, "图片内容无效或不完整"); if (_routes?.Current?.AddressPool != null) _routes.PoolDetector.ReportFailure(host); }
                    catch (HttpRequestException ex) { ct.ThrowIfCancellationRequested(); LogPipeline($"stage=image-node-failed host={host.Host} type={ex.GetType().Name} http={(int?)ex.StatusCode} kind={ConnectionFailureKind(ex)}"); _nodePolicy.Failure(host, ConnectionFailureKind(ex)); if (_routes?.Current?.AddressPool != null) _routes.PoolDetector.ReportFailure(host); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { _nodePolicy.Failure(host, "请求超时"); if (_routes?.Current?.AddressPool != null) _routes.PoolDetector.ReportFailure(host); }
                    previousFailed = true;
                }
                if (_routes != null)
                {
                    await _routes.RefreshAsync(true, ct).ConfigureAwait(false);
                    await _routes.DetectPoolAsync(ct, true, download: true).ConfigureAwait(false);
                    _downloadHosts = null; // 下一次重试使用新清单，不继续缓存已失效的线路。
                }
                throw new ScoreIntegrationException(_nodePolicy.Unavailable(hosts));
            }
            finally { _downloadGate.Release(); }
        }

        private async Task ProbeDownloadNodesAsync(IReadOnlyList<Uri> hosts, CancellationToken ct)
        {
            // 一轮最多等待 5 秒，避免大量失效节点串行拖住下载。
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(5));
            using var parallel = new SemaphoreSlim(6, 6);
            await Task.WhenAll(hosts.Select(async host =>
            {
                bool entered = false;
                try
                {
                    await parallel.WaitAsync(budget.Token);
                    entered = true;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(4));
                    using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(host, "ping"));
                    var watch = Stopwatch.StartNew();
                    // 不发设备认证，不申请票据；仅探测当前官方列表里的 HTTPS 地址。
                    using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                    // 不支持 ping 不能证明票据/图片接口不可用；保留候选交给实际下载验证。
                    if (response.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed) return;
                    if (!response.IsSuccessStatusCode)
                        _nodePolicy.Failure(host, "HTTP " + (int)response.StatusCode);
                    else
                    {
                        // 完整读取并验证官方 ping 响应，不能把重定向/错误页当成快线路。
                        byte[] bytes = await ReadBoundedAsync(response.Content, 64 * 1024, timeout.Token);
                        using var json = JsonDocument.Parse(bytes);
                        if (!TryRequireResult(json.RootElement, JsonValueKind.Number, out _)) return;
                        _nodePolicy.Reachable(host, watch.Elapsed.TotalMilliseconds);
                    }
                }
                catch (HttpRequestException ex) { ct.ThrowIfCancellationRequested(); LogPipeline($"stage=image-node-failed host={host.Host} type={ex.GetType().Name} http={(int?)ex.StatusCode} kind={ConnectionFailureKind(ex)}"); _nodePolicy.Failure(host, ConnectionFailureKind(ex)); }
                catch (JsonException) { _nodePolicy.Failure(host, "探测响应无效"); }
                catch (ScoreIntegrationException) { _nodePolicy.Failure(host, "探测响应无效"); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                { if (entered) _nodePolicy.Failure(host, "探测超时"); }
                finally { if (entered) parallel.Release(); }
            }));
            ct.ThrowIfCancellationRequested();
        }

        private static string GetDownloadNetworkSignature()
        {
            try
            {
                // 仅在内存比较网卡、地址、网关和 DNS；不保存网络标识，不订阅静态事件。
                return string.Join("|", NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                    .Select(n =>
                    {
                        var ip = n.GetIPProperties();
                        return n.Id + ":" + string.Join(",", ip.UnicastAddresses.Select(a => a.Address.ToString())
                            .Concat(ip.GatewayAddresses.Select(a => a.Address.ToString()))
                            .Concat(ip.DnsAddresses.Select(a => a.ToString())).OrderBy(a => a, StringComparer.Ordinal));
                    }).OrderBy(n => n, StringComparer.Ordinal));
            }
            catch (NetworkInformationException) { return null; }
            catch (SocketException) { return null; }
        }

        private static string ConnectionFailureKind(HttpRequestException ex)
        {
            if (ex.StatusCode.HasValue) return "HTTP " + (int)ex.StatusCode.Value;
            if (ex.HttpRequestError == HttpRequestError.SecureConnectionError) return "TLS握手失败";
            if (ex.HttpRequestError == HttpRequestError.NameResolutionError) return "DNS解析失败";
            for (Exception inner = ex; inner != null; inner = inner.InnerException)
            {
                if (inner is AuthenticationException) return "TLS握手失败";
                if (inner is SocketException socket && socket.SocketErrorCode == SocketError.HostNotFound) return "DNS解析失败";
            }
            return "连接中断";
        }

        public async Task<IReadOnlyList<Uri>> GetDownloadHostsAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (_routes != null)
            {
                await _routes.RefreshAsync(false, ct).ConfigureAwait(false);
                var snapshot = _routes.Current;
                string revision = snapshot == null ? null : snapshot.Revision + ":" + snapshot.IssuedAt.ToUnixTimeSeconds();
                if (_routeRevision != revision) { _downloadHosts = null; _routeRevision = revision; }
            }
            // 生产环境指定地址改为优先候选，不屏蔽网页/桌面备用。无目录的隔离调用保持旧语义。
            if (_hostCatalog == null && _downloadHost != null) return new[] { _downloadHost };
            if (_downloadHosts != null && DateTimeOffset.UtcNow - _downloadHostsLoaded < _downloadHostsLifetime) return _downloadHosts;
            var hosts = new List<Uri>();
            void Add(Uri candidate)
            {
                var host = ScoreDownloadHostCatalog.Normalize(candidate);
                if (host == null || hosts.Contains(host) || hosts.Count >= 64) return;
                hosts.Add(host);
                (_authorizer as PublicWebScoreAuthorizer)?.AllowAdvertisedDownloadHost(host);
            }
            if (_routes?.Current is { } routeSnapshot)
                foreach (var route in routeSnapshot.DownloadRoutes) Add(route.BaseUri);
            Add(_downloadHost);
            bool discovered = false;
            try
            {
                using var discoveryTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                discoveryTimeout.CancelAfter(TimeSpan.FromSeconds(5)); // 公告卡住不能长期阻塞已知备用。
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(_api, "hosts"));
                request.Headers.Add("ver", "3");
                using var json = await SendJsonAsync(request, discoveryTimeout.Token);
                var result = RequireResult(json.RootElement, JsonValueKind.Object);
                if (!result.TryGetProperty("downloadHosts", out var list) || list.ValueKind != JsonValueKind.Array)
                    throw new ScoreIntegrationException("下载节点响应结构发生变化。");
                foreach (var item in list.EnumerateArray())
                {
                    int type = GetInt(item, "type");
                    if ((type == 1 || type == 3) && Uri.TryCreate(GetString(item, "url"), UriKind.Absolute, out var host)) Add(host);
                }
                discovered = true;
            }
            // 只有传输故障/超时才用离线候选；权限拒绝/限流/非JSON不伪装域名失效。
            catch (HttpRequestException) when (_hostCatalog != null) { ct.ThrowIfCancellationRequested(); }
            catch (OperationCanceledException) when (_hostCatalog != null && !ct.IsCancellationRequested) { }
            if (_hostCatalog != null) foreach (var host in _hostCatalog.GetHosts()) Add(host);
            // 下发池只补充备用，不能屏蔽官方 /hosts 的当前下载地址。
            if (_routes?.Current?.AddressPool is { } pool)
                foreach (var host in pool) Add(host);
            ct.ThrowIfCancellationRequested();
            if (hosts.Count == 0) throw new ScoreIntegrationException("站点当前没有可用的 HTTPS 图片下载节点。");
            _downloadHosts = hosts;
            _downloadHostsLoaded = DateTimeOffset.UtcNow;
            _downloadHostsLifetime = discovered ? TimeSpan.FromHours(1) : TimeSpan.FromMinutes(1);
            return hosts;
        }

        private async Task<string> DownloadImageFromHostAsync(int id, string directory, Uri host, CancellationToken ct)
        {
            var imageClock = Stopwatch.StartNew();
            using var hostTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            hostTimeout.CancelAfter(TimeSpan.FromSeconds(20)); // 覆盖响应头和整个正文，半途卡住也必须换源。
            ct = hostTimeout.Token;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(18)); ct = timeout.Token;
            using var ticketRequest = new HttpRequestMessage(HttpMethod.Get, new Uri(host, "download/ticket?id=" + id + "&type=image"));
            // 票据与图片必须来自同一下载节点，不能被搜索线路改写。
            using var ticketJson = await SendJsonDirectAsync(ticketRequest, ct);
            long ticketMs = imageClock.ElapsedMilliseconds;
            var ticket = RequireResult(ticketJson.RootElement, JsonValueKind.Object);
            string value = GetString(ticket, "ticket");
            if (!ticket.TryGetProperty("expires", out var exp) || !exp.TryGetInt64(out long expires) ||
                expires <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 5 || string.IsNullOrWhiteSpace(value))
                throw new ScoreIntegrationException("图片票据无效或已到期，请重新选择。");
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(host,
                "download/image?id=" + id + "&expires=" + expires + "&ticket=" + Uri.EscapeDataString(value)));
            await _authorizer.AuthorizeAsync(request, ct);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            long headersMs = imageClock.ElapsedMilliseconds;
            LogPipeline($"stage=image-headers host={host.Host} ticket_ms={ticketMs} headers_ms={headersMs - ticketMs} http={(int)response.StatusCode}");
            // 本节点没有图片接口时换源；403/429等业务拒绝仍立即终止。
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) throw new ScoreNodeTransportException(404);
            CheckHttp(response);
            string mime = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
            if (mime != null && mime != "application/octet-stream" && mime != "image/png" &&
                mime != "image/jpeg" && mime != "image/webp" && mime != "image/bmp")
                throw new ScoreIntegrationException("此歌谱未提供受支持的原始位图（PNG/JPEG/WebP/BMP）。");
            byte[] bytes = await ReadBoundedAsync(response.Content, MaxImageBytes, ct);
            long bodyMs = imageClock.ElapsedMilliseconds;
            bool png = bytes.Length >= 8 && bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
            bool jpg = bytes.Length >= 3 && bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255;
            bool webp = bytes.Length >= 12 && Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" && Encoding.ASCII.GetString(bytes, 8, 4) == "WEBP";
            bool bmp = bytes.Length >= 2 && bytes[0] == 66 && bytes[1] == 77;
            // 官方部分 PNG 原图错误标注 image/jpeg；扩展名取真实格式，不能依赖 MIME。
            // 仍须通过完整位图解码，HTML/JSON/损坏内容不能冒充图片进入本地库。
            string extension = png ? ".png" : jpg ? ".jpg" : webp ? ".webp" : bmp ? ".bmp" : null;
            if (extension == null) throw new ScoreNodeImageException();
            // 节点只有在实际位图完整可解码后才能记为成功，不把PNG文件头当成有效歌谱。
            using (var stream = new SkiaSharp.SKMemoryStream(bytes))
            using (var codec = SkiaSharp.SKCodec.Create(stream))
            {
                if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
                    (long)codec.Info.Width * codec.Info.Height > 40_000_000)
                    throw new ScoreNodeImageException();
                using var decoded = new SkiaSharp.SKBitmap(codec.Info);
                if (codec.GetPixels(decoded.Info, decoded.GetPixels()) != SkiaSharp.SKCodecResult.Success)
                    throw new ScoreNodeImageException();
            }
            ct.ThrowIfCancellationRequested();
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, id + "-" + Guid.NewGuid().ToString("N") + extension);
            LogPipeline($"stage=image host={host.Host} ticket_ms={ticketMs} headers_ms={headersMs - ticketMs} body_ms={bodyMs - headersMs} decode_ms={imageClock.ElapsedMilliseconds - bodyMs} bytes={bytes.Length}");
            try { await File.WriteAllBytesAsync(path, bytes, ct); return path; }
            catch { if (File.Exists(path)) File.Delete(path); throw; }
        }

        private HttpRequestMessage CreatePost(string path, string[] tokens) => new(HttpMethod.Post, new Uri(_api, path))
        { Content = new StringContent(JsonSerializer.Serialize(tokens), Encoding.UTF8, "application/json") };
        private async Task<JsonDocument> SendJsonAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (_routes != null && _routes.RelativeApiPath(request.RequestUri) is string path)
                return await SendApiJsonAsync(request, path, ct).ConfigureAwait(false);
            return await SendJsonDirectAsync(request, ct).ConfigureAwait(false);
        }

        private async Task<JsonDocument> SendApiJsonAsync(HttpRequestMessage original, string path, CancellationToken ct)
        {
            var setup = Stopwatch.StartNew();
            await _routes.RefreshAsync(false, ct).ConfigureAwait(false);
            await _routes.DetectPoolAsync(ct).ConfigureAwait(false);
            LogPipeline($"stage=search-routes ms={setup.ElapsedMilliseconds}");
            var hosts = _routes.ApiRoutes.Select(route => route.BaseUri).ToArray();
            if (_routes.Current?.AddressPool == null && hosts.Length > 1 && _apiNodePolicy.RequiresProbe(hosts))
            {
                await _apiProbeGate.WaitAsync(ct).ConfigureAwait(false);
                try { if (_apiNodePolicy.RequiresProbe(hosts)) await ProbeApiRoutesAsync(hosts, ct).ConfigureAwait(false); }
                finally { _apiProbeGate.Release(); }
            }
            Exception failure = null;
            var attempted = new HashSet<Uri>();
            byte[] body = original.Content == null ? null : await original.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            for (int round = 0; round < 2; round++)
            {
                hosts = _routes.ApiRoutes.Select(route => route.BaseUri).ToArray();
                var ranked = _apiNodePolicy.Rank(hosts);
                foreach (var host in (_routes.Current?.AddressPool != null ? hosts.Where(ranked.Contains) : ranked).Where(host => !attempted.Contains(host)))
                {
                    attempted.Add(host);
                    using var request = new HttpRequestMessage(original.Method, new Uri(host, path));
                    foreach (var header in original.Headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    if (body != null)
                    {
                        request.Content = new ByteArrayContent(body);
                        foreach (var header in original.Content.Headers) request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }
                    var watch = Stopwatch.StartNew();
                    try
                    {
                        var json = await SendJsonDirectAsync(request, ct).ConfigureAwait(false);
                        // 这里只确认传输/JSON；无谱、权限及 result 类型由具体接口解释。
                        // /download/pu 的合法“歌谱不存在”没有 result，不能在此拦截图片回退。
                        _apiNodePolicy.Success(host, watch.Elapsed.TotalMilliseconds);
                        return json;
                    }
                    catch (HttpRequestException ex) { ct.ThrowIfCancellationRequested(); _apiNodePolicy.Failure(host, ConnectionFailureKind(ex)); if (_routes.Current?.AddressPool != null) _routes.PoolDetector.ReportFailure(host); failure = ex; }
                    catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
                    { _apiNodePolicy.Failure(host, "请求超时"); if (_routes.Current?.AddressPool != null) _routes.PoolDetector.ReportFailure(host); failure = ex; }
                }
                if (round == 0) { await _routes.RefreshAsync(true, ct).ConfigureAwait(false); await _routes.DetectPoolAsync(ct, true).ConfigureAwait(false); }
            }
            throw new HttpRequestException("歌谱搜索线路暂不可用，请检查网络后重试。", failure);
        }

        private async Task ProbeApiRoutesAsync(IReadOnlyList<Uri> hosts, CancellationToken ct)
        {
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(4));
            using var parallel = new SemaphoreSlim(6, 6);
            await Task.WhenAll(hosts.Select(async host =>
            {
                bool entered = false;
                try
                {
                    await parallel.WaitAsync(budget.Token).ConfigureAwait(false); entered = true;
                    using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(host, "ping"));
                    var watch = Stopwatch.StartNew();
                    using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, budget.Token).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode) return; // ping 不支持不代表搜索不可用。
                    byte[] bytes = await ReadBoundedAsync(response.Content, 64 * 1024, budget.Token).ConfigureAwait(false);
                    using var json = JsonDocument.Parse(bytes);
                    if (!TryRequireResult(json.RootElement, JsonValueKind.Number, out _)) return;
                    _apiNodePolicy.Reachable(host, watch.Elapsed.TotalMilliseconds);
                }
                catch (HttpRequestException) { ct.ThrowIfCancellationRequested(); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                catch (JsonException) { }
                catch (ScoreIntegrationException) { }
                finally { if (entered) parallel.Release(); }
            })).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }

        private async Task<JsonDocument> SendJsonDirectAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(_routes?.Current?.AddressPool != null ? 8 : 20)); ct = timeout.Token;
            var clock = Stopwatch.StartNew();
            await _authorizer.AuthorizeAsync(request, ct).ConfigureAwait(false);
            long authMs = clock.ElapsedMilliseconds;
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            long headersMs = clock.ElapsedMilliseconds;
            LogPipeline($"stage=api-headers host={request.RequestUri.Host} path={request.RequestUri.AbsolutePath} auth_ms={authMs} headers_ms={headersMs - authMs} http={(int)response.StatusCode}");
            CheckHttp(response);
            byte[] bytes = await ReadBoundedAsync(response.Content, 2 * 1024 * 1024, ct).ConfigureAwait(false);
            try
            {
                var json = JsonDocument.Parse(bytes); var root = json.RootElement;
                string kind = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("result", out var result) ? result.ValueKind.ToString() : "missing";
                LogPipeline($"stage=api host={request.RequestUri.Host} path={request.RequestUri.AbsolutePath} auth_ms={authMs} headers_ms={headersMs - authMs} body_ms={clock.ElapsedMilliseconds - headersMs} total_ms={clock.ElapsedMilliseconds} http={(int)response.StatusCode} bytes={bytes.Length} code={GetInt(root, "code")} result={kind}");
                return json;
            }
            catch (JsonException) { throw new ScoreIntegrationException("诗歌本响应不是有效 JSON。"); }
        }
        private static void CheckHttp(HttpResponseMessage response)
        {
            // 只对节点传输/5xx故障换源；账户权限、限流、内容/业务拒绝保持原异常，绝不绕过。
            if ((int)response.StatusCode is 500 or 502 or 503 or 504) throw new ScoreNodeTransportException((int)response.StatusCode);
            if (!response.IsSuccessStatusCode) throw new ScoreIntegrationException($"诗歌本请求失败（HTTP {(int)response.StatusCode}），请稍后重试或检查接入权限。");
        }
        internal static bool TryRequireResult(JsonElement root, JsonValueKind kind, out JsonElement result)
        {
            result = default;
            return root.ValueKind == JsonValueKind.Object && GetInt(root, "code") == 200 &&
                root.TryGetProperty("msg", out var message) && message.ValueKind == JsonValueKind.String && message.GetString() == "" &&
                root.TryGetProperty("result", out result) && result.ValueKind == kind;
        }

        internal static JsonElement RequireResult(JsonElement root, JsonValueKind kind)
        {
            if (root.ValueKind != JsonValueKind.Object || GetInt(root, "code") != 200 || !root.TryGetProperty("msg", out var message) || message.ValueKind != JsonValueKind.String || message.GetString() != "")
            {
                string error = GetString(root, "msg");
                // 仅显示可读业务文本，不展示头、ticket 或账户凭据。
                if (!string.IsNullOrWhiteSpace(error) && error.Length <= 150 && !error.Contains("http", StringComparison.OrdinalIgnoreCase) && !error.Contains("token", StringComparison.OrdinalIgnoreCase))
                    throw new ScoreIntegrationException("诗歌本：" + error);
                throw new ScoreIntegrationException("诗歌本业务校验失败，请检查应用签名、设备和账户权限。");
            }
            if (!root.TryGetProperty("result", out var result) || result.ValueKind != kind)
                throw new ScoreIntegrationException("诗歌本响应结构发生变化。");
            return result;
        }
        private static string GetString(JsonElement row, string key) => row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        private static int GetInt(JsonElement row, string key) => row.ValueKind == JsonValueKind.Object && row.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;
        internal static async Task<byte[]> ReadBoundedAsync(HttpContent content, int maximum, CancellationToken ct)
        {
            if (content.Headers.ContentLength > maximum) throw new ScoreIntegrationException("响应内容超过允许大小。");
            await using var stream = await content.ReadAsStreamAsync(ct);
            using var output = new MemoryStream(); byte[] buffer = new byte[16384];
            int count;
            while ((count = await stream.ReadAsync(buffer, ct)) != 0)
            {
                if (output.Length + count > maximum) throw new ScoreIntegrationException("响应内容超过允许大小。");
                output.Write(buffer, 0, count);
            }
            if (content.Headers.ContentLength.HasValue && content.Headers.ContentLength.Value != output.Length) throw new ScoreIntegrationException("图片或响应下载不完整。");
            return output.ToArray();
        }
        public void Dispose()
        {
            _capabilityLifetime.Cancel();
            lock (_lyricsTexts)
            {
                foreach (var request in _lyricsRequests.Values) request.Cancellation.Cancel();
                _lyricsTexts.Clear();
            }
            _http.Dispose(); (_authorizer as IDisposable)?.Dispose();
        }
    }
}
