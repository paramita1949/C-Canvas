using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace ImageColorChanger.Services
{
    public partial class AuthService
    {
        private void TryShowHolidayBonusNotification(HolidayBonusInfo holidayBonus)
        {
            if (holidayBonus == null || string.IsNullOrWhiteSpace(holidayBonus.HolidayKey))
            {
                return;
            }

            if (string.Equals(_lastHolidayBonusKey, holidayBonus.HolidayKey, StringComparison.Ordinal))
            {
                return;
            }

            _lastHolidayBonusKey = holidayBonus.HolidayKey;

            var title = string.IsNullOrWhiteSpace(holidayBonus.HolidayName)
                ? "有效期已自动延长"
                : $"{holidayBonus.HolidayName}活动";

            var content = !string.IsNullOrWhiteSpace(holidayBonus.Message)
                ? holidayBonus.Message
                : $"账号有效期已自动增加 {holidayBonus.BonusDays} 天。";

            if (holidayBonus.NewExpiresAt.HasValue)
            {
                var newExpiresAt = DateTimeOffset.FromUnixTimeSeconds(holidayBonus.NewExpiresAt.Value).LocalDateTime;
                content += $"\n当前到期时间：{newExpiresAt:yyyy-MM-dd HH:mm:ss}";
            }

            RaiseUiMessage(title, content, UiMessageLevel.Info);
        }

        private readonly Dictionary<string, long> _noticeLastShown = new(StringComparer.Ordinal);
        private readonly HashSet<string> _sessionShownNoticeKeys = new(StringComparer.Ordinal);
        private readonly HashSet<string> _receivedNoticeKeys = new(StringComparer.Ordinal);
        private readonly List<ClientNoticeEventRecord> _pendingNoticeEvents = new();
        private readonly System.Threading.SemaphoreSlim _noticeEventFlushLock = new(1, 1);

        private void TryShowClientNotices(AuthData authData, string source)
        {
            var incoming = new List<ClientNoticeInfo>((authData?.ClientNotices ?? new()).Where(n => n?.Content?.Audience != "all"));
            if (authData?.ClientNotice != null && authData.ClientNotice.Content?.Audience != "all") incoming.Add(authData.ClientNotice);
            var items = new List<ClientNoticeDisplayItem>();
            foreach (var notice in incoming.Where(n => n != null).GroupBy(n => n.NoticeKey ?? n.Title + "|" + n.Message).Select(g => g.First()))
            {
                var key = string.IsNullOrWhiteSpace(notice.NoticeKey) ? notice.Title + "|" + notice.Message : notice.NoticeKey.Trim();
                var user = _username;
                var revision = AuthenticationRevision;
                var content = notice.Content?.SchemaVersion <= 2 ? notice.Content : null;
                content ??= new ClientNoticeContent { Frequency = notice.ShowMode == "always" ? "always" : "once" };
                if (string.IsNullOrWhiteSpace(notice.Message) && string.IsNullOrWhiteSpace(content.Html) && string.IsNullOrWhiteSpace(content.ImageUrl)) continue;
                var item = new ClientNoticeDisplayItem
                {
                    NoticeKey = key, Username = user, Title = string.IsNullOrWhiteSpace(notice.Title) ? "系统通知" : notice.Title.Trim(),
                    Message = notice.Message?.Trim() ?? "查看通知详情", Content = content, ExpiresAt = notice.ExpiresAt
                };
                item.IsEligible = () => NoticeIsEligible(item, revision);
                item.ReportEventAsync = (type, action) => HandleNoticeEventAsync(item, revision, type, action, source);
                if (_receivedNoticeKeys.Add(user + ":" + key)) _ = item.ReportEventAsync("received", null);
                if (item.IsEligible()) items.Add(item);
            }
            ClientNoticesRequested?.Invoke(this, new ClientNoticesEventArgs { Items = items,
                ActiveNoticeKeys = incoming.Where(n => n != null).Select(n => string.IsNullOrWhiteSpace(n.NoticeKey) ? n.Title + "|" + n.Message : n.NoticeKey.Trim()).Distinct().ToList() });
            _ = FlushNoticeEventsAsync();
        }

        private bool NoticeIsEligible(ClientNoticeDisplayItem item, long revision)
        {
            lock (_authenticationStateGate)
            {
                if (!_isAuthenticated || AuthenticationRevision != revision || _username != item.Username) return false;
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (item.ExpiresAt > 0 && item.ExpiresAt <= now || item.Content?.StartsAt > now) return false;
                var key = item.Username + ":" + item.NoticeKey;
                if (_noticeLastShown.TryGetValue("snooze:" + key, out var until) && until > now) return false;
                var frequency = item.Content?.Frequency ?? "once";
                if (frequency == "once" && _shownClientNoticeKeys.Contains(key)) return false;
                if (frequency == "startup" && _sessionShownNoticeKeys.Contains(key)) return false;
                if (_noticeLastShown.TryGetValue(key, out var last))
                {
                    if (frequency == "daily" && DateTimeOffset.FromUnixTimeSeconds(last).LocalDateTime.Date == DateTime.Now.Date) return false;
                    if (frequency == "always" && now - last < 60) return false;
                }
                return true;
            }
        }

        private Task HandleNoticeEventAsync(ClientNoticeDisplayItem item, long revision, string type, string action, string source)
        {
            if (type is not ("received" or "shown" or "clicked" or "dismissed" or "snoozed" or "error")) return Task.CompletedTask;
            lock (_authenticationStateGate)
            {
                if (!_isAuthenticated || AuthenticationRevision != revision || _username != item.Username) return Task.CompletedTask;
                var key = item.Username + ":" + item.NoticeKey;
                var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (type == "shown")
                {
                    _noticeLastShown[key] = now;
                    _sessionShownNoticeKeys.Add(key);
                    if (item.Content?.Frequency is null or "once") _shownClientNoticeKeys.Add(key);
                }
                if (type == "snoozed")
                {
                    _noticeLastShown["snooze:" + key] = now + 3600;
                    _noticeLastShown.Remove(key);
                    _shownClientNoticeKeys.Remove(key);
                    _sessionShownNoticeKeys.Remove(key);
                }
                if (_pendingNoticeEvents.Count < 500) _pendingNoticeEvents.Add(new ClientNoticeEventRecord
                {
                    NoticeKey = item.NoticeKey, EventId = Guid.NewGuid().ToString(), EventType = type,
                    ActionId = action, Username = item.Username, Channel = source
                });
                RequestPersistAuthData();
            }
            return FlushNoticeEventsAsync();
        }

        private async Task FlushNoticeEventsAsync()
        {
            if (!await _noticeEventFlushLock.WaitAsync(0).ConfigureAwait(false)) return;
            try
            {
                for (var count = 0; count < 30; count++)
                {
                    ClientNoticeEventRecord record;
                    string token;
                    long revision;
                    lock (_authenticationStateGate)
                    {
                        if (!_isAuthenticated || string.IsNullOrWhiteSpace(_token)) return;
                        record = _pendingNoticeEvents.FirstOrDefault(e => e.Username == _username);
                        token = _token;
                        revision = AuthenticationRevision;
                    }
                    if (record == null) return;
                    var body = JsonSerializer.Serialize(new { token, notice_key = record.NoticeKey, event_id = record.EventId,
                        event_type = record.EventType, action_id = record.ActionId, channel = record.Channel });
                    using var response = await TryMultipleApiUrlsAsync(async url =>
                    {
                        using var payload = new StringContent(body, Encoding.UTF8, "application/json");
                        return await _httpClient.PostAsync(url + NOTICE_ACK_ENDPOINT, payload).ConfigureAwait(false);
                    }, timeoutSeconds: 8).ConfigureAwait(false);
                    if (response == null) return;
                    if ((int)response.StatusCode is 400 or 403 or 404)
                    {
                        lock (_authenticationStateGate) { if (AuthenticationRevision != revision) return; _pendingNoticeEvents.Remove(record); RequestPersistAuthData(); }
                        continue;
                    }
                    if (!response.IsSuccessStatusCode) return;
                    using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                    if (!json.RootElement.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True) return;
                    lock (_authenticationStateGate)
                    {
                        if (AuthenticationRevision != revision || _username != record.Username) return;
                        _pendingNoticeEvents.Remove(record);
                        RequestPersistAuthData();
                    }
                }
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine("通知事件待重试：" + ex.Message); }
            finally { _noticeEventFlushLock.Release(); }
        }
    }
}
