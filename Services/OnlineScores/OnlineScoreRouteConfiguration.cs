using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.RemoteConfiguration;

namespace ImageColorChanger.Services.OnlineScores
{
    internal sealed record OnlineScoreRoute(Uri BaseUri, IReadOnlyList<IPAddress> Addresses, int Priority);
    internal sealed record OnlineScoreRouteSnapshot(string Revision, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt,
        int RefreshMinutes, IReadOnlyList<OnlineScoreRoute> ApiRoutes, IReadOnlyList<OnlineScoreRoute> DownloadRoutes,
        IReadOnlyList<Uri> AddressPool = null, string ContentHash = null, int ProtocolVersion = 1);

    // 只有验签后的公开地址才能接收应用/设备头。私钥不进入客户端或配置。
    internal sealed class OnlineScoreRouteConfiguration : IRemoteConfigurationExchangeHandler
    {
        internal const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEmxvXVEoGJwluU1V1Qj5NvMPdJjU9PR9AzMgs+Vi52dgoke3VoSZmfOzboH9ptndFxBDFMOK3dJ/XgG/XsNkhRA==";
        internal static readonly Uri DefaultApi = new("https://api.shigeben.xyz/api/");
        internal static OnlineScoreRouteConfiguration Shared { get; } = new();
        private readonly object _sync = new();
        private readonly SemaphoreSlim _refreshGate = new(1, 1);
        private readonly Func<DateTimeOffset> _now;
        private readonly string _cachePath;
        private OnlineScoreRouteSnapshot _snapshot;
        private DateTimeOffset _nextRefresh, _lastAttempt;
        private Task _backgroundRefresh;
        public string ModuleKey => "online_scores";

        internal OnlineScoreRouteConfiguration(string cachePath = null, Func<DateTimeOffset> now = null)
        {
            _now = now ?? (() => DateTimeOffset.UtcNow);
            _cachePath = cachePath ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CanvasCast", "OnlineScores", "routes-signed.dpapi");
            try
            {
                if (File.Exists(_cachePath) && new FileInfo(_cachePath).Length <= 65536)
                {
                    if (!ImageColorChanger.Core.CurrentUserDataProtection.TryUnprotect(File.ReadAllBytes(_cachePath), CacheEntropy, out byte[] clear, out _)) return;
                    try
                    {
                        using var document = JsonDocument.Parse(clear); _snapshot = Validate(document.RootElement, _now());
                        _nextRefresh = default; // 启动后台更新能力协商，不阻塞首个请求。
                    }
                    finally { CryptographicOperations.ZeroMemory(clear); }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException ||
                ex is InvalidDataException || ex is CryptographicException || ex is FormatException || ex is ArgumentException) { }
        }

        internal OnlineScoreRouteSnapshot Current
        { get { lock (_sync) return _snapshot?.ExpiresAt > _now() ? _snapshot : null; } }

        internal IReadOnlyList<OnlineScoreRoute> ApiRoutes
        {
            get
            {
                var snapshot = Current;
                // 旧混合池不能证明节点支持搜索；兼容期保留原主API，不再全池扫描。
                return snapshot?.ApiRoutes.Count > 0 ? snapshot.ApiRoutes :
                    new[] { new OnlineScoreRoute(DefaultApi, Array.Empty<IPAddress>(), 0) };
            }
        }

        public Task ApplyAsync(JsonElement configuration, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var snapshot = Validate(configuration, _now());
            lock (_sync)
            {
                if (_snapshot != null && snapshot.IssuedAt < _snapshot.IssuedAt)
                    throw new InvalidDataException("歌谱线路配置早于已接受的配置。");
                _snapshot = snapshot;
                _nextRefresh = _now().AddMinutes(snapshot.RefreshMinutes);
            }
            string temp = _cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_cachePath));
                byte[] clear = Encoding.UTF8.GetBytes(configuration.GetRawText());
                try { File.WriteAllBytes(temp, ProtectedData.Protect(clear, CacheEntropy, DataProtectionScope.CurrentUser)); }
                finally { CryptographicOperations.ZeroMemory(clear); }
                File.Move(temp, _cachePath, true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is CryptographicException) { }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            return Task.CompletedTask;
        }

        private static readonly byte[] CacheEntropy = Encoding.UTF8.GetBytes("CanvasCast.OnlineScores.Routes.v1");
        private static readonly byte[] ExchangeContext = Encoding.UTF8.GetBytes("online_scores:v1");
        public IRemoteConfigurationExchange CreateExchange() => new Exchange(this);
        private sealed class Exchange : IRemoteConfigurationExchange
        {
            private readonly OnlineScoreRouteConfiguration _owner;
            private readonly ECDiffieHellman _key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
            internal Exchange(OnlineScoreRouteConfiguration owner) { _owner = owner; }
            public void PrepareRequest(HttpRequestMessage request)
            {
                request.Headers.Add("X-Canvas-Route-Key", Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo()));
                request.Headers.Add("X-Canvas-Route-Version", "3");
            }
            public async Task ApplyAsync(JsonElement configuration, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (configuration.GetProperty("version").GetInt32() != 1 ||
                        configuration.GetProperty("cipher").GetString() != "ECDH-P256+A256GCM")
                        throw new InvalidDataException("歌谱线路加密协议无效。");
                    string encoded = configuration.GetProperty("payload").GetString();
                    if (encoded == null || encoded.Length > 60000) throw new InvalidDataException("歌谱线路密文过大。");
                    byte[] peerBytes = Convert.FromBase64String(configuration.GetProperty("server_key").GetString());
                    if (peerBytes.Length > 160) throw new InvalidDataException("歌谱线路协商公钥无效。");
                    using var peer = ECDiffieHellman.Create();
                    peer.ImportSubjectPublicKeyInfo(peerBytes, out int consumed);
                    if (peer.KeySize != 256 || consumed != peerBytes.Length) throw new InvalidDataException("歌谱线路协商公钥无效。");
                    byte[] key = _key.DeriveKeyFromHash(peer.PublicKey, HashAlgorithmName.SHA256);
                    byte[] cipher = Convert.FromBase64String(encoded), clear = new byte[cipher.Length];
                    byte[] nonce = Convert.FromBase64String(configuration.GetProperty("nonce").GetString());
                    byte[] tag = Convert.FromBase64String(configuration.GetProperty("tag").GetString());
                    try
                    {
                        if (nonce.Length != 12 || tag.Length != 16) throw new InvalidDataException("歌谱线路加密参数无效。");
                        using var aes = new AesGcm(key, 16);
                        aes.Decrypt(nonce, cipher, tag, clear, ExchangeContext);
                        using var json = JsonDocument.Parse(clear, new JsonDocumentOptions { MaxDepth = 16 });
                        await _owner.ApplyAsync(json.RootElement, ct).ConfigureAwait(false);
                    }
                    finally { CryptographicOperations.ZeroMemory(key); CryptographicOperations.ZeroMemory(clear); }
                }
                catch (Exception ex) when (ex is JsonException || ex is KeyNotFoundException || ex is InvalidOperationException ||
                    ex is FormatException || ex is ArgumentException || ex is CryptographicException)
                { throw new InvalidDataException("歌谱线路解密或验证失败，已保留原配置。", ex); }
            }
            public void Dispose() => _key.Dispose();
        }

        // 首次、定期和故障刷新限频，不依赖诗歌本 API 的 DNS。
        internal Task RefreshAsync(bool afterFailure, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (afterFailure) return RefreshCoreAsync(true, ct);
            lock (_sync)
            {
                if (_now() >= _nextRefresh && (_backgroundRefresh == null || _backgroundRefresh.IsCompleted))
                    _backgroundRefresh = Task.Run(async () =>
                    {
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        try { await RefreshCoreAsync(false, CancellationToken.None).ConfigureAwait(false); }
                        catch (Exception ex) { ShigebenClient.LogPipeline("stage=routes-refresh-failed type=" + ex.GetType().Name); }
                        finally { ShigebenClient.LogPipeline("stage=routes-refresh-background ms=" + clock.ElapsedMilliseconds); }
                    });
            }
            // 立即使用未过期验签缓存；首次未收到配置时仍只用既有官方 API/官方发现路径。
            return Task.CompletedTask;
        }

        private async Task RefreshCoreAsync(bool afterFailure, CancellationToken ct)
        {
            await _refreshGate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                lock (_sync)
                {
                    if (!afterFailure && _now() < _nextRefresh) return;
                    if (afterFailure && _now() < _lastAttempt.AddMinutes(1)) return;
                    _lastAttempt = _now();
                    _nextRefresh = _now().AddMinutes(5);
                }
                // 先独立增量通道，旧后台尚无地址池时才回退旧运行配置通道。
                var endpoints = RemoteConfigurationService.DefaultEndpoints.Select(uri => new Uri(uri, "/api/client/score-address-pool"))
                    .Concat(Current?.AddressPool == null ? RemoteConfigurationService.DefaultEndpoints : Array.Empty<Uri>()).ToArray();
                using var service = new RemoteConfigurationService(new[] { this }, endpoints, () => Current?.ContentHash);
                bool success = await service.RefreshAsync(ct).ConfigureAwait(false);
                if (success) lock (_sync) _nextRefresh = _now().AddMinutes(_snapshot?.RefreshMinutes ?? 30);
            }
            finally { _refreshGate.Release(); }
        }

        internal string RelativeApiPath(Uri uri)
        {
            if (uri == null) return null;
            foreach (var route in ApiRoutes.Prepend(new OnlineScoreRoute(DefaultApi, Array.Empty<IPAddress>(), 0)))
                if (Matches(uri, route.BaseUri))
                    return uri.AbsolutePath.Substring(route.BaseUri.AbsolutePath.Length) + uri.Query;
            return null;
        }
        internal static bool Matches(Uri uri, Uri root) => uri != null && uri.Scheme == root.Scheme &&
            uri.Host == root.Host && uri.Port == root.Port && uri.AbsolutePath.StartsWith(root.AbsolutePath, StringComparison.Ordinal);

        internal bool Allows(Uri uri) => uri != null && uri.Scheme == "https" && string.IsNullOrEmpty(uri.UserInfo) &&
            (Current?.AddressPool?.Any(root => Matches(uri, root)) == true ||
             ApiRoutes.Concat(Current?.DownloadRoutes ?? Array.Empty<OnlineScoreRoute>()).Any(route => Matches(uri, route.BaseUri)));

        internal async Task RunPoolDetectionAsync(CancellationToken ct)
        {
            try
            {
                // 与启动远程配置通道共用生命周期；不阻塞主窗口，不创建第二份播放器/业务客户端。
                while (!ct.IsCancellationRequested)
                {
                    await RefreshAsync(false, ct).ConfigureAwait(false);
                    await Task.Delay(TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        }

        internal Task DetectPoolAsync(CancellationToken ct, bool force = false, bool download = false)
        { ct.ThrowIfCancellationRequested(); return Task.CompletedTask; } // 兼容调用；改为真实请求失败后换线。

        internal IReadOnlyList<IPAddress> AddressesFor(string host, int port) =>
            ApiRoutes.Concat(Current?.DownloadRoutes ?? Array.Empty<OnlineScoreRoute>())
                .Where(route => route.BaseUri.Host == host && route.BaseUri.Port == port)
                .SelectMany(route => route.Addresses).Distinct().ToArray();

        internal static OnlineScoreRouteSnapshot Validate(JsonElement envelope, DateTimeOffset now)
        {
            try
            {
                if (envelope.ValueKind != JsonValueKind.Object || envelope.GetProperty("version").GetInt32() != 1)
                    throw new InvalidDataException("歌谱线路配置版本无效。");
                string payload = envelope.GetProperty("payload").GetString(), signature = envelope.GetProperty("signature").GetString();
                if (payload == null || payload.Length > 60000 || signature == null || signature.Length > 128)
                    throw new InvalidDataException("歌谱线路配置大小无效。");
                byte[] bytes = Convert.FromBase64String(payload), sign = Convert.FromBase64String(signature);
                using var key = ECDsa.Create();
                key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKey), out _);
                if (sign.Length != 64 || !key.VerifyData(bytes, sign, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                    throw new InvalidDataException("歌谱线路配置签名无效。");
                using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 12 });
                var root = json.RootElement;
                int version = root.GetProperty("version").GetInt32();
                if (version is not (1 or 2 or 3)) throw new InvalidDataException("歌谱线路协议无效。");
                string revision = root.GetProperty("revision").GetString();
                var issued = DateTimeOffset.FromUnixTimeSeconds(root.GetProperty("issued_at").GetInt64());
                var expires = root.GetProperty("expires_at").GetDateTimeOffset();
                int interval = root.GetProperty("refresh_minutes").GetInt32();
                if (string.IsNullOrWhiteSpace(revision) || revision.Length > 128 || issued > now.AddMinutes(5) ||
                    expires <= now || expires <= issued || expires > issued.AddDays(31) || interval < 5 || interval > 1440)
                    throw new InvalidDataException("歌谱线路配置时间或刷新间隔无效。");
                bool enabled = root.GetProperty("enabled").GetBoolean();
                if (version == 3)
                {
                    var search=ReadRoutes(root.GetProperty("search_pool"));
                    var download=ReadRoutes(root.GetProperty("download_pool"));
                    if (enabled && search.Count==0) throw new InvalidDataException("搜索池不能为空。");
                    string poolHash=root.TryGetProperty("content_hash",out var h)?h.GetString():null;
                    if (poolHash!=null && (poolHash.Length!=64 || !poolHash.All(Uri.IsHexDigit))) throw new InvalidDataException("地址池哈希无效。");
                    return new(revision,issued,expires,interval,enabled?search:Array.Empty<OnlineScoreRoute>(),
                        enabled?download:Array.Empty<OnlineScoreRoute>(),null,poolHash,3);
                }
                if (version == 2)
                {
                    var values = root.GetProperty("address_pool");
                    if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() > 64)
                        throw new InvalidDataException("地址池数量无效。");
                    var pool = values.EnumerateArray().Select(value => NormalizePoolAddress(value.GetString())).Distinct().ToArray();
                    if (enabled && pool.Length == 0) throw new InvalidDataException("地址池不能为空。");
                    string hash = root.TryGetProperty("content_hash", out var hashValue) ? hashValue.GetString() : null;
                    if (hash != null && (hash.Length != 64 || !hash.All(Uri.IsHexDigit))) throw new InvalidDataException("地址池哈希无效。");
                    return new(revision, issued, expires, interval, Array.Empty<OnlineScoreRoute>(), Array.Empty<OnlineScoreRoute>(),
                        enabled ? pool : Array.Empty<Uri>(), hash, 2);
                }
                var api = ReadRoutes(root.GetProperty("api_routes"));
                var downloads = ReadRoutes(root.GetProperty("download_routes"));
                if (enabled && api.Count == 0) throw new InvalidDataException("歌谱搜索线路不能为空。");
                return new(revision, issued, expires, interval,
                    enabled ? api : Array.Empty<OnlineScoreRoute>(), enabled ? downloads : Array.Empty<OnlineScoreRoute>());
            }
            catch (Exception ex) when (ex is JsonException || ex is KeyNotFoundException || ex is InvalidOperationException ||
                ex is FormatException || ex is ArgumentException || ex is CryptographicException)
            { throw new InvalidDataException("歌谱线路配置无效。", ex); }
        }

        private static IReadOnlyList<OnlineScoreRoute> ReadRoutes(JsonElement array)
        {
            if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > 64)
                throw new InvalidDataException("歌谱线路数量无效。");
            var routes = new List<OnlineScoreRoute>();
            foreach (var item in array.EnumerateArray())
            {
                string text = item.GetProperty("base_url").GetString();
                if (text == null || text.Length > 2048 || !Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
                    uri.Scheme != "https" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                    uri.HostNameType != UriHostNameType.Dns || uri.Host == "localhost" || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("歌谱线路必须使用无凭据的 HTTPS 域名地址。");
                int priority = item.GetProperty("priority").GetInt32();
                var ips = item.GetProperty("ips");
                if (priority < 0 || priority > 100 || ips.ValueKind != JsonValueKind.Array || ips.GetArrayLength() > 8)
                    throw new InvalidDataException("歌谱线路优先级或 IP 数量无效。");
                var addresses = new List<IPAddress>();
                foreach (var ip in ips.EnumerateArray())
                {
                    if (!IPAddress.TryParse(ip.GetString(), out var address) || !RemoteHttpTransport.IsPublicAddress(address))
                        throw new InvalidDataException("歌谱备用 IP 必须是公共地址。");
                    addresses.Add(address);
                }
                var baseUri = new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
                if (routes.Any(route => route.BaseUri == baseUri)) throw new InvalidDataException("歌谱线路重复。");
                routes.Add(new(baseUri, addresses.Distinct().ToArray(), priority));
            }
            return routes.OrderBy(route => route.Priority).ToArray();
        }

        internal static Uri NormalizePoolAddress(string text)
        {
            if (text == null || text.Length > 2048 || !Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
                uri.Scheme != "https" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                uri.Host == "localhost" || uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
                (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var address) && !RemoteHttpTransport.IsPublicAddress(address)))
                throw new InvalidDataException("地址池必须使用无凭据的 HTTPS 公网地址。");
            return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
        }
    }
}
