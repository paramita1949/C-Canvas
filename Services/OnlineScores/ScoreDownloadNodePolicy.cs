using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace ImageColorChanger.Services.OnlineScores
{
    // 只保存官方节点地址、耗时和健康状态；绝不保存票据、请求头或账户资料。
    public sealed class ScoreDownloadNodePolicy
    {
        public sealed class Health
        {
            public string Host { get; set; }
            public DateTimeOffset VerifiedAt { get; set; }
            public DateTimeOffset RetryAfter { get; set; }
            public int Failures { get; set; }
            public double Milliseconds { get; set; }
            public string FailureKind { get; set; }
        }
        private readonly object _sync = new();
        private readonly string _path;
        private readonly Func<DateTimeOffset> _now;
        private readonly Dictionary<string, Health> _health = new(StringComparer.OrdinalIgnoreCase);
        // HTTP 探测耗时与整张图片下载耗时不可混排；只在当前进程/网络中使用。
        private readonly Dictionary<string, (double Milliseconds, DateTimeOffset At)> _probes = new(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan ProbeLifetime = TimeSpan.FromMinutes(5);
        public ScoreDownloadNodePolicy(string path, Func<DateTimeOffset> now = null)
        {
            _path = path; _now = now ?? (() => DateTimeOffset.UtcNow);
            if (path == null || !File.Exists(path)) return;
            try
            {
                if (new FileInfo(path).Length > 64 * 1024) return;
                foreach (var row in JsonSerializer.Deserialize<List<Health>>(File.ReadAllText(path)) ?? new())
                {
                    if (row == null || !Uri.TryCreate(row.Host, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                        uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || row.Failures < 0 ||
                        row.Failures > 20 || !double.IsFinite(row.Milliseconds) || row.Milliseconds < 0) continue;
                    // 损坏/时钟变化不能导致永久禁用。旧成功也不能被当成永久可用。
                    if (row.RetryAfter > _now().AddMinutes(5)) row.RetryAfter = _now().AddMinutes(5);
                    _health[uri.AbsoluteUri] = row;
                    if (_health.Count >= 64) break;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) { }
        }
        private Health Get(Uri host)
        {
            if (!_health.TryGetValue(host.AbsoluteUri, out var value))
                _health[host.AbsoluteUri] = value = new Health { Host = host.AbsoluteUri };
            return value;
        }
        public IReadOnlyList<Uri> Rank(IReadOnlyList<Uri> advertised)
        {
            lock (_sync)
                return advertised.Distinct().Where(h => Get(h).RetryAfter <= _now())
                    .OrderByDescending(h => Verified(Get(h)))
                    .ThenByDescending(h => Verified(Get(h)) ? Get(h).VerifiedAt : DateTimeOffset.MinValue)
                    .ThenBy(h => Get(h).Failures > 0 ? 1 : 0)
                    .ThenBy(h => Get(h).Failures).ToArray(); // 同组保持下发顺序；探测耗时不压过真实成功。
        }
        private bool Verified(Health h) => h.Failures == 0 && h.VerifiedAt > _now().AddDays(-7);
        public bool HasVerifiedNode(IReadOnlyList<Uri> hosts)
        { lock (_sync) return hosts.Any(h => Get(h).RetryAfter <= _now() && Verified(Get(h))); }
        private bool FreshProbe(Uri host) => _probes.TryGetValue(host.AbsoluteUri, out var probe) &&
            probe.At <= _now() && _now() - probe.At < ProbeLifetime;
        public bool RequiresProbe(IReadOnlyList<Uri> hosts)
        { lock (_sync) return hosts.Any(h => Get(h).RetryAfter <= _now() && !FreshProbe(h)); }
        public void ResetNetworkMeasurements()
        { lock (_sync) { _probes.Clear(); _health.Clear(); Save(); } }
        public void Reachable(Uri host, double milliseconds)
        {
            if (!double.IsFinite(milliseconds) || milliseconds < 0) return;
            lock (_sync) _probes[host.AbsoluteUri] = (milliseconds, _now());
        }
        public void Success(Uri host, double milliseconds)
        {
            lock (_sync)
            {
                var h = Get(host); h.Milliseconds = Verified(h) && h.Milliseconds > 0 ? h.Milliseconds * .7 + milliseconds * .3 : milliseconds;
                h.VerifiedAt = _now(); h.RetryAfter = default; h.Failures = 0; h.FailureKind = null; Save();
            }
        }
        public void Failure(Uri host, string kind)
        {
            lock (_sync)
            {
                _probes.Remove(host.AbsoluteUri);
                var h = Get(host); h.Failures = Math.Min(20, h.Failures + 1); h.FailureKind = kind;
                h.RetryAfter = _now().AddSeconds(Math.Min(300, 30 * Math.Pow(2, Math.Min(4, h.Failures - 1)))); Save();
            }
        }
        public string Unavailable(IReadOnlyList<Uri> hosts)
        {
            lock (_sync)
            {
                int seconds = hosts.Count == 0 ? 30 : Math.Max(1, (int)Math.Ceiling(hosts.Min(h => Get(h).RetryAfter).Subtract(_now()).TotalSeconds));
                string reasons = string.Join("、", hosts.GroupBy(h => Get(h).FailureKind ?? "连接失败").Select(g => g.Key + " " + g.Count() + "个"));
                return $"官方原图线路暂不可用（已检测 {hosts.Count} 个节点：{reasons}）；失败线路冷却中，约 {seconds} 秒后再次点击将自动重测。搜索结果和原画面已保留。";
            }
        }
        private void Save()
        {
            if (_path == null) return;
            string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path));
                File.WriteAllText(temp, JsonSerializer.Serialize(_health.Values.OrderByDescending(h => h.VerifiedAt).Take(64)));
                File.Move(temp, _path, true);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
    }
}
