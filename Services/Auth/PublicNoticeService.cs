using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.RemoteConfiguration;

namespace ImageColorChanger.Services
{
    /// <summary>Device-scoped notices, independent of authentication and licensing.</summary>
    internal sealed class PublicNoticeService : IDisposable
    {
        private static readonly string[] Endpoints = {
            "https://yongmu.com.cn/api/client/notices", "https://019890311.xyz/api/client/notices" };
        private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
        private readonly HttpClient _client;
        private readonly CancellationTokenSource _lifetime = new();
        private readonly object _gate = new();
        private readonly string _path;
        private readonly HashSet<string> _received = new(StringComparer.Ordinal);
        private DeviceState _state;
        private Task _loop;
        private volatile bool _disposed;
        internal event EventHandler<ClientNoticesEventArgs> NoticesReceived;

        public sealed class DeviceEvent
        {
            public string event_id { get; set; }
            public string notice_key { get; set; }
            public string event_type { get; set; }
        }
        public sealed class DeviceState
        {
            public string DeviceId { get; set; } = Guid.NewGuid().ToString();
            public Dictionary<string, long> Shown { get; set; } = new(StringComparer.Ordinal);
            public Dictionary<string, long> Snoozed { get; set; } = new(StringComparer.Ordinal);
            public List<DeviceEvent> Events { get; set; } = new();
        }
        internal PublicNoticeService() : this(RemoteHttpTransport.CreateClient(TimeSpan.FromSeconds(8), allowConfiguredAssetTunnel: true),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanvasCast", "Notices", "device-state.json")) { }
        internal PublicNoticeService(HttpClient client, string statePath)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _path = statePath ?? throw new ArgumentNullException(nameof(statePath));
            try
            {
                if (File.Exists(_path) && new FileInfo(_path).Length <= 262144)
                    _state = JsonSerializer.Deserialize<DeviceState>(File.ReadAllText(_path));
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine("通知设备状态读取：" + ex.Message); }
            if (_state == null || !Guid.TryParse(_state.DeviceId, out _)) _state = new DeviceState();
            _state.Shown ??= new(); _state.Snoozed ??= new(); _state.Events ??= new();
            _state.Events = _state.Events.Where(e => e != null && Guid.TryParse(e.event_id, out _) && !string.IsNullOrWhiteSpace(e.notice_key)).Take(200).ToList();
            lock (_gate) Persist();
        }
        internal void Start()
        {
            lock (_gate) { if (!_disposed) _loop ??= RunAsync(_lifetime.Token); }
        }
        private async Task RunAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try { await PollAsync(token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine("设备通知稍后重试：" + ex.Message); }
                try { await Task.Delay(TimeSpan.FromMinutes(1), token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
        private async Task PollAsync(CancellationToken token)
        {
            DeviceEvent[] events; string device;
            lock (_gate) { events = _state.Events.Take(20).ToArray(); device = _state.DeviceId; }
            foreach (var endpoint in Endpoints)
            {
                try
                {
                    using var exchange = new ClientDeliveryExchange("notices");
                    using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new StringContent(
                        JsonSerializer.Serialize(new { device_id = device, events }), Encoding.UTF8, "application/json") };
                    exchange.Prepare(request);
                    using var response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                    response.EnsureSuccessStatusCode();
                    var bytes = await RemoteHttpTransport.ReadLimitedAsync(response.Content, 262144, token).ConfigureAwait(false);
                    using var envelope = JsonDocument.Parse(bytes);
                    using var document = exchange.Decode(envelope.RootElement);
                    var root = document.RootElement;
                    if (!root.GetProperty("success").GetBoolean()) continue;
                    var notices = JsonSerializer.Deserialize<List<ClientNoticeInfo>>(root.GetProperty("notices").GetRawText(), JsonOptions) ?? new();
                    var active = JsonSerializer.Deserialize<List<string>>(root.GetProperty("active_notice_keys").GetRawText()) ?? new();
                    var acked = JsonSerializer.Deserialize<List<string>>(root.GetProperty("acked_events").GetRawText()) ?? new();
                    if (notices.Count > 20 || active.Count > 100 || acked.Count > 20) throw new InvalidDataException("通知集合过大");
                    lock (_gate) { if (_disposed) return; _state.Events.RemoveAll(e => acked.Contains(e.event_id)); Persist(); }
                    var items = new List<ClientNoticeDisplayItem>();
                    foreach (var notice in notices.Where(n => n?.Content?.Audience == "all" && n.Content.SchemaVersion <= 2 && !string.IsNullOrWhiteSpace(n.NoticeKey)).GroupBy(n => n.NoticeKey).Select(g => g.First()))
                    {
                        var item = new ClientNoticeDisplayItem { IsPublic = true, NoticeKey = notice.NoticeKey, Title = notice.Title ?? "系统通知",
                            Message = notice.Message ?? "请查看通知详情。", Content = notice.Content, ExpiresAt = notice.ExpiresAt };
                        item.IsEligible = () => IsEligible(item);
                        item.ReportEventAsync = (type, action) => ReportAsync(item, type);
                        lock (_gate) { if (_received.Count < 2000 && _received.Add(item.NoticeKey)) QueueEvent(item.NoticeKey, "received"); }
                        if (IsEligible(item)) items.Add(item);
                    }
                    lock (_gate) Persist();
                    token.ThrowIfCancellationRequested();
                    if (!_disposed) NoticesReceived?.Invoke(this, new ClientNoticesEventArgs { IsPublic = true, Items = items, ActiveNoticeKeys = active });
                    return;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine("设备通知端点重试：" + ex.Message); }
            }
        }
        private bool IsEligible(ClientNoticeDisplayItem item)
        {
            lock (_gate)
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                return !_disposed && !(item.ExpiresAt > 0 && item.ExpiresAt <= now) && !(item.Content.StartsAt > now) &&
                    !_state.Shown.ContainsKey(item.NoticeKey) && (!_state.Snoozed.TryGetValue(item.NoticeKey, out var until) || until <= now);
            }
        }
        private Task ReportAsync(ClientNoticeDisplayItem item, string type)
        {
            if (type is not ("received" or "shown" or "clicked" or "dismissed" or "snoozed" or "error")) return Task.CompletedTask;
            lock (_gate)
            {
                if (_disposed) return Task.CompletedTask;
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (type == "shown") { _state.Shown[item.NoticeKey] = now; _state.Snoozed.Remove(item.NoticeKey); }
                if (type == "snoozed") { _state.Shown.Remove(item.NoticeKey); _state.Snoozed[item.NoticeKey] = now + 3600; }
                QueueEvent(item.NoticeKey, type); Persist();
            }
            return Task.CompletedTask;
        }
        private void QueueEvent(string key, string type)
        {
            if (_state.Events.Count < 200) _state.Events.Add(new DeviceEvent { event_id = Guid.NewGuid().ToString(), notice_key = key, event_type = type });
        }
        private void Persist()
        {
            // Bounded device state; no username, token or hardware fingerprint.
            while (_state.Shown.Count > 1000) _state.Shown.Remove(_state.Shown.OrderBy(p => p.Value).First().Key);
            foreach (var key in _state.Snoozed.Where(p => p.Value <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()).Select(p => p.Key).ToList()) _state.Snoozed.Remove(key);
            try { Directory.CreateDirectory(Path.GetDirectoryName(_path)); File.WriteAllText(_path + ".tmp", JsonSerializer.Serialize(_state)); File.Move(_path + ".tmp", _path, true); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine("通知设备状态保存：" + ex.Message); }
        }
        public void Dispose()
        {
            lock (_gate) { if (_disposed) return; _disposed = true; Persist(); NoticesReceived = null; }
            _lifetime.Cancel(); _client.Dispose();
            if (_loop == null) _lifetime.Dispose();
            else _ = _loop.ContinueWith(_ => _lifetime.Dispose(), TaskScheduler.Default);
        }
    }
}
