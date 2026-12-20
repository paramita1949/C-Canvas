using System;
using System.IO;
using System.Diagnostics;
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
        public SplashAssetSynchronizer() : this(RemoteHttpTransport.CreateClient(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan, allowConfiguredAssetTunnel: true), new SplashAssetCache(SplashAssetCache.DefaultRoot)) { }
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
            if (configuration.TryGetProperty("download_policy", out var rawPolicy))
            {
                if (rawPolicy.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("Splash download policy must be an object.");
                foreach (string field in new[] { "version", "source_timeout_seconds", "headers_timeout_seconds",
                    "idle_timeout_seconds", "image_timeout_seconds", "batch_timeout_seconds",
                    "max_retries", "retry_delay_seconds", "failure_mode" })
                    if (!rawPolicy.TryGetProperty(field, out _))
                        throw new InvalidDataException("Splash download policy requires " + field + ".");
            }
            var settings = configuration.Deserialize<SplashAssetConfiguration>();
            SplashAssetCache.Validate(settings);
            var policy = settings.DownloadPolicy ?? SplashDownloadPolicy.Legacy;
            StartupPerfLogger.Mark("Splash.Sync.Start", $"Enabled={settings.Enabled}; Images={settings.Images.Length}");
            await _gate.WaitAsync(token).ConfigureAwait(false);
            using var batch = CancellationTokenSource.CreateLinkedTokenSource(token);
            batch.CancelAfter(TimeSpan.FromSeconds(policy.BatchTimeoutSeconds));
            var batchToken = batch.Token;
            try
            {
                if (settings.Enabled)
                {
                    IReadOnlyList<string> localImages = null;
                    foreach (var image in settings.Images)
                    {
                        batchToken.ThrowIfCancellationRequested();
                        if (image.EndAt.HasValue && image.EndAt <= DateTimeOffset.UtcNow) { StartupPerfLogger.Mark("Splash.Sync.Expired", image.Id); continue; }
                        if (_cache.IsValidFile(image)) { StartupPerfLogger.Mark("Splash.Sync.CacheHit", image.Id); continue; }
                        localImages ??= EnumerateLocalImages();
                        if (_cache.TryReuseLocal(image, localImages, batchToken)) { StartupPerfLogger.Mark("Splash.Sync.LocalReuse", image.Id); continue; }
                        using var imageBudget = CancellationTokenSource.CreateLinkedTokenSource(batchToken);
                        imageBudget.CancelAfter(TimeSpan.FromSeconds(policy.ImageTimeoutSeconds));
                        var imageToken = imageBudget.Token;
                        bool downloaded = false;
                        for (int source = 0; source < image.Urls.Length && !downloaded; source++)
                        {
                            string url = image.Urls[source];
                            for (int attempt = 0; attempt <= policy.MaxRetries; attempt++)
                            {
                                try
                                {
                                    imageToken.ThrowIfCancellationRequested();
                                    StartupPerfLogger.Mark("Splash.Download.Start", $"Id={image.Id}; Channel={new Uri(url).Host}; Source={source + 1}/{image.Urls.Length}; Attempt={attempt + 1}; TimeoutSeconds={policy.SourceTimeoutSeconds}; ExpectedBytes={image.Size}");
                                    byte[] bytes = await DownloadAsync(new Uri(url), image.Size, imageToken, policy).ConfigureAwait(false);
                                    imageToken.ThrowIfCancellationRequested();
                                    _cache.Store(image, bytes);
                                    imageToken.ThrowIfCancellationRequested();
                                    StartupPerfLogger.Mark("Splash.Download.Stored", $"Id={image.Id}; Bytes={bytes.Length}; HashVerified=true; DecodeVerified=true; Path={_cache.GetAssetPath(image)}");
                                    downloaded = true;
                                    break;
                                }
                                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                                catch (OperationCanceledException ex) when (imageToken.IsCancellationRequested)
                                { throw new TimeoutException($"Splash image/batch budget exceeded; Id={image.Id}; ImageSeconds={policy.ImageTimeoutSeconds}; BatchSeconds={policy.BatchTimeoutSeconds}; previous snapshot retained.", ex); }
                                catch (Exception ex)
                                {
                                    StartupPerfLogger.Error("Splash.Download.Failed." + image.Id + "." + new Uri(url).Host, ex);
                                    if (attempt < policy.MaxRetries && IsTransientFailure(ex))
                                    {
                                        try { await Task.Delay(TimeSpan.FromSeconds(policy.RetryDelaySeconds), imageToken).ConfigureAwait(false); }
                                        catch (OperationCanceledException canceled) when (!token.IsCancellationRequested)
                                        { throw new TimeoutException($"Splash image/batch budget exceeded during retry; Id={image.Id}; previous snapshot retained.", canceled); }
                                        continue;
                                    }
                                    if (policy.FailureMode == "stop") throw new IOException("Splash policy stopped after source failure; previous snapshot retained.", ex);
                                    break;
                                }
                            }
                            if (!downloaded && imageToken.IsCancellationRequested)
                                throw new TimeoutException($"Splash image budget exceeded; Id={image.Id}; Seconds={policy.ImageTimeoutSeconds}; previous snapshot retained.");
                        }
                        if (!downloaded) throw new IOException("No image download source succeeded for " + image.Id + "; previous splash snapshot retained.");
                    }
                }
                batchToken.ThrowIfCancellationRequested();
                _cache.Commit(settings);
                StartupPerfLogger.Mark("Splash.Sync.Committed", $"Enabled={settings.Enabled}; ActiveImages={_cache.GetImagePaths().Count}; New images are available to the next splash load");
            }
            catch (OperationCanceledException ex) when (!token.IsCancellationRequested && batch.IsCancellationRequested)
            { throw new TimeoutException($"Splash batch budget exceeded after {policy.BatchTimeoutSeconds}s; previous snapshot retained.", ex); }
            finally { _gate.Release(); }
        }

        private static bool IsTransientFailure(Exception ex) => ex is TimeoutException ||
            (ex is HttpRequestException http && (!http.StatusCode.HasValue ||
                (int)http.StatusCode.Value >= 500 || (int)http.StatusCode.Value == 408 || (int)http.StatusCode.Value == 429));

        private async Task<byte[]> DownloadAsync(Uri uri, int size, CancellationToken token, SplashDownloadPolicy policy = null)
        {
            policy ??= SplashDownloadPolicy.Legacy;
            policy.Validate();
            // HttpClient timeout does not cover streamed body reads with ResponseHeadersRead.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(policy.SourceTimeoutSeconds));
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var downloadToken = idle.Token;
            var elapsed = Stopwatch.StartNew();
            long received = 0, lastProgressMs = 0;
            try
            {
                for (int redirects = 0; redirects <= 5; redirects++)
                {
                    if (!RemoteHttpTransport.IsSafeAssetUri(uri)) throw new InvalidDataException("Unsafe image download URL.");
                    using var headers = CancellationTokenSource.CreateLinkedTokenSource(downloadToken);
                    headers.CancelAfter(TimeSpan.FromSeconds(policy.HeadersTimeoutSeconds));
                    using var response = await _client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, headers.Token).ConfigureAwait(false);
                    headers.CancelAfter(Timeout.InfiniteTimeSpan);
                    int status = (int)response.StatusCode;
                    StartupPerfLogger.Mark("Splash.Download.Response", $"Host={uri.Host}; Status={status}; Redirect={redirects}; ContentLength={response.Content.Headers.ContentLength}");
                    if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308)
                    {
                        if (response.Headers.Location == null) throw new InvalidDataException("Redirect has no location.");
                        uri = new Uri(uri, response.Headers.Location);
                        continue;
                    }
                    response.EnsureSuccessStatusCode();
                    idle.CancelAfter(TimeSpan.FromSeconds(policy.IdleTimeoutSeconds));
                    return await RemoteHttpTransport.ReadLimitedAsync(response.Content, size, downloadToken, count =>
                    {
                        received = count;
                        idle.CancelAfter(TimeSpan.FromSeconds(policy.IdleTimeoutSeconds));
                        if (count == size || elapsed.ElapsedMilliseconds - lastProgressMs >= 2000)
                        {
                            lastProgressMs = elapsed.ElapsedMilliseconds;
                            StartupPerfLogger.Mark("Splash.Download.Progress", $"Host={uri.Host}; Bytes={count}/{size}; ElapsedMs={lastProgressMs}");
                        }
                    }).ConfigureAwait(false);
                }
                throw new InvalidDataException("Too many image redirects.");
            }
            catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
            {
                string phase = timeout.IsCancellationRequested ? "source" : idle.IsCancellationRequested ? "idle" : "headers/transport";
                throw new TimeoutException($"Image download timeout ({phase}); SourceSeconds={policy.SourceTimeoutSeconds}; HeadersSeconds={policy.HeadersTimeoutSeconds}; IdleSeconds={policy.IdleTimeoutSeconds}; Host={uri.Host}; Bytes={received}/{size}; ElapsedMs={elapsed.ElapsedMilliseconds}.", ex);
            }
        }
        public void Dispose() => _client.Dispose();
    }
}
