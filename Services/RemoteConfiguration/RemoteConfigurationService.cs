using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net;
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
        private readonly Uri[] _endpoints = DefaultEndpoints;
        private readonly Func<string> _acceptedHash;

        public RemoteConfigurationService(IEnumerable<IRemoteConfigurationHandler> handlers)
            : this(RemoteHttpTransport.CreateClient(TimeSpan.FromSeconds(5)), handlers) { }

        internal RemoteConfigurationService(HttpClient client, IEnumerable<IRemoteConfigurationHandler> handlers)
        {
            _client = client;
            _handlers = handlers.ToDictionary(h => h.ModuleKey, StringComparer.Ordinal);
        }

        internal RemoteConfigurationService(IEnumerable<IRemoteConfigurationHandler> handlers, Uri[] endpoints, Func<string> acceptedHash)
            : this(RemoteHttpTransport.CreateClient(TimeSpan.FromSeconds(5)), handlers)
        { _endpoints = endpoints; _acceptedHash = acceptedHash; }

        internal static bool IsTrustedEndpoint(Uri uri) => uri != null && DefaultEndpoints.Any(endpoint =>
            uri.Scheme == "https" && uri.Port == 443 && string.IsNullOrEmpty(uri.UserInfo) &&
            string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
            string.Equals(uri.Host, endpoint.Host, StringComparison.OrdinalIgnoreCase) &&
            (uri.AbsolutePath == endpoint.AbsolutePath || uri.AbsolutePath == "/api/client/score-address-pool"));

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
                foreach (var endpoint in _endpoints)
                {
                    token.ThrowIfCancellationRequested();
                    var exchanges = new Dictionary<string, IRemoteConfigurationExchange>();
                    try
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                        timeout.CancelAfter(TimeSpan.FromSeconds(5));
                        var requestToken = timeout.Token;
                        if (!IsTrustedEndpoint(endpoint)) throw new InvalidDataException("Untrusted configuration endpoint.");
                        StartupPerfLogger.Mark("Remote.Configuration.Request", $"Host={endpoint.Host}");
                        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                        string hash = endpoint.AbsolutePath == "/api/client/score-address-pool" ? _acceptedHash?.Invoke() : null;
                        if (hash != null && hash.Length == 64 && hash.All(Uri.IsHexDigit))
                            request.Headers.TryAddWithoutValidation("If-None-Match", "\"pool-" + hash + "\"");
                        using var delivery = new ClientDeliveryExchange("runtime_config");
                        delivery.Prepare(request);
                        foreach (var handler in _handlers.Values.OfType<IRemoteConfigurationExchangeHandler>())
                        {
                            var exchange = handler.CreateExchange();
                            exchanges.Add(handler.ModuleKey, exchange);
                            exchange.PrepareRequest(request);
                        }
                        using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, requestToken).ConfigureAwait(false);
                        if (response.StatusCode == HttpStatusCode.NotModified)
                        {
                            if (hash == null || _acceptedHash?.Invoke() != hash) throw new InvalidDataException("No valid cached address pool for 304.");
                            StartupPerfLogger.Mark("Remote.Configuration.Unchanged", "Hash=" + hash);
                            return true;
                        }
                        StartupPerfLogger.Mark("Remote.Configuration.Response", $"Host={endpoint.Host}; Status={(int)response.StatusCode}");
                        response.EnsureSuccessStatusCode();
                        if (response.Content.Headers.ContentType?.MediaType != "application/json")
                            throw new InvalidDataException("Configuration must be JSON.");
                        var bytes = await RemoteHttpTransport.ReadLimitedAsync(response.Content, 262144, requestToken).ConfigureAwait(false);
                        using var encrypted = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 24 });
                        using var document = delivery.Decode(encrypted.RootElement);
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
                            try
                            {
                                if (exchanges.TryGetValue(module.Name, out var exchange))
                                    await exchange.ApplyAsync(module.Value, token).ConfigureAwait(false);
                                else await handler.ApplyAsync(module.Value, token).ConfigureAwait(false);
                            }
                            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                            catch (Exception ex) { modulesSucceeded = false; StartupPerfLogger.Error("Remote.Module.Failed." + module.Name, ex); }
                        }
                        return modulesSucceeded;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception ex) { StartupPerfLogger.Error("Remote.Configuration.Failed." + endpoint.Host, ex); }
                    finally { foreach (var exchange in exchanges.Values) exchange.Dispose(); }
                }
                return false;
            }
            finally { _refreshGate.Release(); }
        }

        public void Dispose() => _client.Dispose();
    }
}
