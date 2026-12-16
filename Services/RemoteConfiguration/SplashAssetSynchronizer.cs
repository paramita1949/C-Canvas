using System;
using System.IO;
using System.Net.Http;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Utils;

namespace ImageColorChanger.Services.RemoteConfiguration
{
    internal sealed class SplashAssetSynchronizer : IRemoteConfigurationHandler, IDisposable
    {
        private readonly HttpClient _client;
        private readonly SplashAssetCache _cache;
        private readonly string[] _localDirectories;
        private readonly SemaphoreSlim _gate = new(1, 1);
        public string ModuleKey => "splash";
        public SplashAssetSynchronizer() : this(RemoteHttpTransport.CreateClient(TimeSpan.FromSeconds(30)), new SplashAssetCache(SplashAssetCache.DefaultRoot)) { }
        internal SplashAssetSynchronizer(HttpClient client, SplashAssetCache cache, string[] localDirectories = null)
        {
            _client = client;
            _cache = cache;
            _localDirectories = localDirectories ?? new[] {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data", "splash"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "generated-images")
            };
        }

        private IReadOnlyList<string> EnumerateLocalImages()
        {
            var files = new List<string>();
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (string directory in _localDirectories)
            {
                if (!Directory.Exists(directory)) continue;
                try { files.AddRange(Directory.EnumerateFiles(directory, "*", options).Take(Math.Max(0, 4096 - files.Count))); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                if (files.Count >= 4096) break;
            }
            return files;
        }

        public async Task ApplyAsync(JsonElement configuration, CancellationToken token)
        {
            if (configuration.ValueKind != JsonValueKind.Object ||
                !configuration.TryGetProperty("enabled", out var enabled) ||
                (enabled.ValueKind != JsonValueKind.True && enabled.ValueKind != JsonValueKind.False))
                throw new InvalidDataException("Splash configuration requires an explicit switch.");
            var settings = configuration.Deserialize<SplashAssetConfiguration>();
            SplashAssetCache.Validate(settings);
            StartupPerfLogger.Mark("Splash.Sync.Start", $"Enabled={settings.Enabled}; Images={settings.Images.Length}");
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (settings.Enabled)
                {
                    IReadOnlyList<string> localImages = null;
                    foreach (var image in settings.Images)
                    {
                        token.ThrowIfCancellationRequested();
                        if (image.EndAt.HasValue && image.EndAt <= DateTimeOffset.UtcNow) { StartupPerfLogger.Mark("Splash.Sync.Expired", image.Id); continue; }
                        if (_cache.IsValidFile(image)) { StartupPerfLogger.Mark("Splash.Sync.CacheHit", image.Id); continue; }
                        localImages ??= EnumerateLocalImages();
                        if (_cache.TryReuseLocal(image, localImages, token)) { StartupPerfLogger.Mark("Splash.Sync.LocalReuse", image.Id); continue; }
                        bool downloaded = false;
                        foreach (string url in image.Urls)
                        {
                            try
                            {
                                StartupPerfLogger.Mark("Splash.Download.Start", $"Id={image.Id}; Host={new Uri(url).Host}; ExpectedBytes={image.Size}");
                                byte[] bytes = await DownloadAsync(new Uri(url), image.Size, token).ConfigureAwait(false);
                                _cache.Store(image, bytes);
                                StartupPerfLogger.Mark("Splash.Download.Stored", $"Id={image.Id}; Bytes={bytes.Length}; HashVerified=true; DecodeVerified=true");
                                downloaded = true;
                                break;
                            }
                            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                            catch (Exception ex) { StartupPerfLogger.Error("Splash.Download.Failed." + image.Id + "." + new Uri(url).Host, ex); }
                        }
                        if (!downloaded) throw new IOException("No image download source succeeded for " + image.Id + "; previous splash snapshot retained.");
                    }
                }
                token.ThrowIfCancellationRequested();
                _cache.Commit(settings);
                StartupPerfLogger.Mark("Splash.Sync.Committed", $"Enabled={settings.Enabled}; ActiveImages={_cache.GetImagePaths().Count}; New images are available to the next splash load");
            }
            finally { _gate.Release(); }
        }

        private async Task<byte[]> DownloadAsync(Uri uri, int size, CancellationToken token)
        {
            // HttpClient timeout does not cover streamed body reads with ResponseHeadersRead.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            var downloadToken = timeout.Token;
            for (int redirects = 0; redirects <= 5; redirects++)
            {
                if (!RemoteHttpTransport.IsSafeAssetUri(uri)) throw new InvalidDataException("Unsafe image download URL.");
                using var response = await _client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, downloadToken).ConfigureAwait(false);
                int status = (int)response.StatusCode;
                StartupPerfLogger.Mark("Splash.Download.Response", $"Host={uri.Host}; Status={status}; Redirect={redirects}; ContentLength={response.Content.Headers.ContentLength}");
                if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308)
                {
                    if (response.Headers.Location == null) throw new InvalidDataException("Redirect has no location.");
                    uri = new Uri(uri, response.Headers.Location);
                    continue;
                }
                response.EnsureSuccessStatusCode();
                return await RemoteHttpTransport.ReadLimitedAsync(response.Content, size, downloadToken).ConfigureAwait(false);
            }
            throw new InvalidDataException("Too many image redirects.");
        }
        public void Dispose() => _client.Dispose();
    }
}
