using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.RemoteConfiguration;

namespace ImageColorChanger.Services.Membership
{
    internal sealed record MembershipPageSnapshot(MembershipOffer Offer, IReadOnlyDictionary<string, byte[]> Images, string Source);

    internal sealed class MembershipOfferService : IDisposable
    {
        internal static MembershipOfferService Shared { get; } = new();
        private readonly HttpClient _client;
        private readonly string _cachePath;
        private readonly object _gate = new();
        private readonly CancellationTokenSource _lifetime = new();
        private MembershipPageSnapshot _current;
        private Task<MembershipPageSnapshot> _refresh;
        private DateTime _lastAttempt;
        internal event EventHandler Changed;
        private static readonly string[] Endpoints =
        {
            "https://yongmu.com.cn/api/client/membership-offer",
            "https://019890311.xyz/api/client/membership-offer"
        };

        internal MembershipOfferService() : this(RemoteHttpTransport.CreateClient(TimeSpan.FromSeconds(5),
            allowConfiguredAssetTunnel: true), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CanvasCast", "Membership", "offer.json")) { }

        internal MembershipOfferService(HttpClient client, string cachePath)
        {
            _client = client; _cachePath = cachePath;
            _current = ReadCache() ?? BuiltIn();
        }

        internal MembershipPageSnapshot Current { get { lock (_gate) return _current; } }

        internal Task<MembershipPageSnapshot> RefreshAsync(bool force = false)
        {
            lock (_gate)
            {
                if (_lifetime.IsCancellationRequested) return Task.FromResult(_current);
                if (_refresh is { IsCompleted: false }) return _refresh;
                if (!force && DateTime.UtcNow - _lastAttempt < TimeSpan.FromMinutes(5)) return Task.FromResult(_current);
                _lastAttempt = DateTime.UtcNow;
                return _refresh = Task.Run(RefreshCoreAsync);
            }
        }

        // Compatibility: consumers obtain a ready local snapshot immediately; network refresh is independent.
        public Task<MembershipOffer> LoadAsync(CancellationToken token)
        { token.ThrowIfCancellationRequested(); _ = RefreshAsync(); return Task.FromResult(Current.Offer); }

        private async Task<MembershipPageSnapshot> RefreshCoreAsync()
        {
            foreach (var endpoint in Endpoints)
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(8));
                    using var reply = await _client.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                    reply.EnsureSuccessStatusCode();
                    if (reply.Content.Headers.ContentType?.MediaType != "application/json") throw new InvalidDataException();
                    var bytes = await RemoteHttpTransport.ReadLimitedAsync(reply.Content, 65536, timeout.Token).ConfigureAwait(false);
                    var offer = JsonSerializer.Deserialize<MembershipOffer>(bytes, new JsonSerializerOptions { MaxDepth = 8 });
                    if (offer == null) throw new InvalidDataException();
                    offer.Validate();
                    var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                    if (offer.Enabled)
                    {
                        var urls = ImageUrls(offer.Html);
                        if (urls.Length > 12) throw new InvalidDataException();
                        await Task.WhenAll(urls.Select(async url =>
                        {
                            using var response = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                            response.EnsureSuccessStatusCode();
                            var data = await RemoteHttpTransport.ReadLimitedAsync(response.Content, 2097152, timeout.Token).ConfigureAwait(false);
                            if (!IsImage(data)) throw new InvalidDataException();
                            lock (images) images[url] = data;
                        })).ConfigureAwait(false);
                        if (images.Values.Sum(b => (long)b.Length) > 6291456) throw new InvalidDataException();
                    }
                    var next = new MembershipPageSnapshot(offer, images, "online");
                    SaveCache(next);
                    lock (_gate) _current = next;
                    Changed?.Invoke(this, EventArgs.Empty);
                    return next;
                }
                catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { break; }
                catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException or InvalidOperationException) { }
            }
            return Current; // An offline/failed refresh never clears a working page or replaces it with loading text.
        }

        private static string[] ImageUrls(string html) => Regex.Matches(html ?? "", @"<img\b[^>]*\bsrc\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)
            .Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value))
            .Where(url => Services.ClientNoticeContent.TryHttpsUri(url, out _)).Distinct(StringComparer.Ordinal).ToArray();
        private static bool IsImage(byte[] b) => b != null && b.Length >= 8 &&
            (b[0] == 137 && b[1] == 80 && b[2] == 78 && b[3] == 71 || b[0] == 255 && b[1] == 216 && b[2] == 255);

        private MembershipPageSnapshot ReadCache()
        {
            foreach (var path in new[] { _cachePath, _cachePath + ".previous" })
            {
                try
                {
                    if (!File.Exists(path) || new FileInfo(path).Length > 9437184) continue;
                    var data = JsonSerializer.Deserialize<CacheData>(File.ReadAllBytes(path));
                    data.Offer.Validate();
                    if (data.Images == null || data.Images.Count > 12 || data.Images.Any(p => !Services.ClientNoticeContent.TryHttpsUri(p.Key, out _) || !IsImage(p.Value))
                        || data.Images.Values.Sum(b => (long)b.Length) > 6291456 ||
                        data.Offer.Enabled && ImageUrls(data.Offer.Html).Any(url => !data.Images.ContainsKey(url))) continue;
                    return new(data.Offer, data.Images, "cache");
                }
                catch { } // Corrupt/partial/old cache falls back to the previous snapshot, then built-in content.
            }
            return null;
        }

        private void SaveCache(MembershipPageSnapshot snapshot)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_cachePath));
                var temp = _cachePath + ".tmp";
                var data = new CacheData { Offer = snapshot.Offer, Images = snapshot.Images.ToDictionary(p => p.Key, p => p.Value) };
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(data));
                if (File.Exists(_cachePath)) File.Copy(_cachePath, _cachePath + ".previous", true);
                File.Move(temp, _cachePath, true);
            }
            catch { } // Read-only cache location still permits the complete in-memory page.
        }

        internal static MembershipPageSnapshot BuiltIn()
        {
            var assembly = typeof(MembershipOfferService).Assembly;
            using var stream = assembly.GetManifestResourceStream("CanvasCast.Membership.Default.html");
            using var reader = new StreamReader(stream);
            var offer = new MembershipOffer { SchemaVersion = 1, Revision = "builtin-compact-v3", Enabled = true, Title = "会员",
                Html = reader.ReadToEnd(), FallbackText = "小团队版：168元/年，3台电脑；大团队版：268元/年，7台电脑。付款后联系客服确认开通。" };
            var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var file in new[] { "wechatpay.png", "alipay.jpg", "wechat.png" })
            {
                using var image = assembly.GetManifestResourceStream("CanvasCast.Membership." + file);
                using var memory = new MemoryStream(); image.CopyTo(memory);
                images["https://yongmu.com.cn/assets/membership/" + file] = memory.ToArray();
            }
            offer.Validate(); return new(offer, images, "builtin");
        }

        private sealed class CacheData
        { public MembershipOffer Offer { get; set; } public Dictionary<string, byte[]> Images { get; set; } }
        public void Dispose() { _lifetime.Cancel(); _client.Dispose(); }
    }
}
