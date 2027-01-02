using System;
using System.Diagnostics;
using System.Windows.Threading;

namespace ImageColorChanger.UI
{
    // UI feedback reflects observed server stages, never guesses whether a QR was scanned.
    internal sealed class AlipayWaitFeedback : IDisposable
    {
        private readonly DispatcherTimer _timer;
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        private readonly Action<string, string, string, bool, bool> _render;
        private readonly bool _bind;
        private string _stage = "loading";
        private bool _callbackReceived;
        private bool _disposed;

        public AlipayWaitFeedback(bool bind, Action<string, string, string, bool, bool> render)
        {
            _bind = bind; _render = render;
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += OnTick; _timer.Start(); Render();
        }

        public void Report(string stage)
        {
            if (_disposed || stage is not ("loading" or "ready" or "awaiting_callback" or "verifying" or "completing" or "reconnecting" or "choosing")) return;
            if (stage == "verifying" || stage == "completing") _callbackReceived = true;
            if (_stage != stage) { _stage = stage; _elapsed.Restart(); }
            if (stage == "choosing") { _timer.Stop(); return; }
            if (!_timer.IsEnabled) _timer.Start();
            Render();
        }

        private void OnTick(object sender, EventArgs e) => Render();
        private void Render()
        {
            if (_disposed) return;
            var seconds = (int)_elapsed.Elapsed.TotalSeconds;
            var waited = $"已等待 {seconds} 秒";
            var title = _stage switch
            {
                "loading" => "正在加载二维码",
                "verifying" => "正在确认身份",
                "completing" => _bind ? "正在绑定…" : "正在登录…",
                "reconnecting" => "正在重新连接",
                _ => "等待手机确认"
            };
            var detail = _stage switch
            {
                "loading" => seconds >= 3 ? $"正在连接登录服务 · {waited}" : "请稍候",
                "verifying" => seconds >= 8 ? $"响应较慢，请保持窗口打开 · {waited}" : $"已收到手机确认 · {waited}",
                "completing" => seconds >= 8 ? $"仍在处理，请稍候 · {waited}" : $"请稍候 · {waited}",
                "reconnecting" => $"网络较慢，正在重试 · {waited}",
                _ => seconds >= 8 || _stage == "awaiting_callback" ? "若手机已确认，请保持手机页面打开，等待连接" : _bind ? "在手机上确认即可绑定" : "在手机上确认即可登录"
            };
            var busy = _stage is "loading" or "verifying" or "completing" or "reconnecting";
            _render(_stage, title, detail, busy, _callbackReceived);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true; _timer.Stop(); _timer.Tick -= OnTick; _elapsed.Stop();
        }
    }
}
