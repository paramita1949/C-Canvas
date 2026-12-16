using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using ImageColorChanger.Utils;

namespace ImageColorChanger.Services.RemoteConfiguration
{
    internal sealed class RemoteConfigurationService : IDisposable
    {
        internal static readonly Uri[] DefaultEndpoints =
        {
            new Uri("https://yongmu.com.cn/api/client/runtime-config"),
            new Uri("https://019890311.xyz/api/client/runtime-config")
        };
        private readonly HttpClient _client;
        private readonly Dictionary<string, IRemoteConfigurationHandler> _handlers;
        private readonly SemaphoreSlim _refreshGate = new(1, 1);
        private int _intervalHours = 6;
        private int _started;

        public RemoteConfigurationService(IEnumerable<IRemoteConfigurationHandler> handlers)
            : this(RemoteHttpTransport.CreateClient(TimeSpan.FromSeconds(5)), handlers) { }

        internal RemoteConfigurationService(HttpClient client, IEnumerable<IRemoteConfigurationHandler> handlers)
        {
            _client = client;
            _handlers = handlers.ToDictionary(h => h.ModuleKey, StringComparer.Ordinal);
        }

        internal static bool IsTrustedEndpoint(Uri uri) => uri != null && DefaultEndpoints.Any(endpoint =>
            uri.Scheme == "https" && uri.Port == 443 && string.IsNullOrEmpty(uri.UserInfo) &&
            string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
            string.Equals(uri.Host, endpoint.Host, StringComparison.OrdinalIgnoreCase) &&
            uri.AbsolutePath == endpoint.AbsolutePath);

        public async Task RunAsync(CancellationToken token)
        {
            if (Interlocked.Exchange(ref _started, 1) != 0) return;
            try
            {
                while (!token.IsCancellationRequested)
                {
                    bool success = await RefreshAsync(token).ConfigureAwait(false);
                    var delay = success ? TimeSpan.FromHours(_intervalHours) : TimeSpan.FromMinutes(5);
                    StartupPerfLogger.Mark("Remote.Configuration.NextCheck", $"Success={success}; DelayMinutes={delay.TotalMinutes}");
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }

        internal async Task<bool> RefreshAsync(CancellationToken token)
        {
            await _refreshGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                foreach (var endpoint in DefaultEndpoints)
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(5));
                        var requestToken = timeout.Token;
                        if (!IsTrustedEndpoint(endpoint)) throw new InvalidDataException("Untrusted configuration endpoint.");
                        StartupPerfLogger.Mark("Remote.Configuration.Request", $"Host={endpoint.Host}");
                        using var response = await _client.GetAsync(endpoint, HttpCompletionOption.ResponseHeadersRead, requestToken).ConfigureAwait(false);
                        StartupPerfLogger.Mark("Remote.Configuration.Response", $"Host={endpoint.Host}; Status={(int)response.StatusCode}");
                        response.EnsureSuccessStatusCode();
                        if (response.Content.Headers.ContentType?.MediaType != "application/json")
                            throw new InvalidDataException("Configuration must be JSON.");
                        var bytes = await RemoteHttpTransport.ReadLimitedAsync(response.Content, 65536, requestToken).ConfigureAwait(false);
                        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
                        var root = document.RootElement;
                        if (root.ValueKind != JsonValueKind.Object ||
                            !root.TryGetProperty("schema_version", out var schema) || !schema.TryGetInt32(out int version) || version != 1 ||
                            !root.TryGetProperty("revision", out var revision) || revision.ValueKind != JsonValueKind.String ||
                            string.IsNullOrWhiteSpace(revision.GetString()) || revision.GetString().Length > 128 ||
                            !root.TryGetProperty("modules", out var modules) || modules.ValueKind != JsonValueKind.Object ||
                            modules.EnumerateObject().Count() > 32)
                            throw new InvalidDataException("Unsupported configuration envelope.");
                        int interval = root.TryGetProperty("check_interval_hours", out var hours) && hours.TryGetInt32(out int value) ? value : 6;
                        _intervalHours = Math.Clamp(interval, 1, 168);
                        StartupPerfLogger.Mark("Remote.Configuration.Accepted", $"Revision={revision.GetString()}; Modules={modules.EnumerateObject().Count()}");
                        bool modulesSucceeded = true;
                        foreach (var module in modules.EnumerateObject())
                        {
                            if (!_handlers.TryGetValue(module.Name, out var handler)) { StartupPerfLogger.Mark("Remote.Module.Unknown", module.Name); continue; }
                            try { await handler.ApplyAsync(module.Value, token).ConfigureAwait(false); }
                            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                            catch (Exception ex) { modulesSucceeded = false; StartupPerfLogger.Error("Remote.Module.Failed." + module.Name, ex); }
                        }
                        return modulesSucceeded;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception ex) { StartupPerfLogger.Error("Remote.Configuration.Failed." + endpoint.Host, ex); }
                }
                return false;
            }
            finally { _refreshGate.Release(); }
        }

        public void Dispose() => _client.Dispose();
    }
}
