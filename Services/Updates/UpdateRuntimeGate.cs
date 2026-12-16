using System;
using System.Collections.Generic;
using System.Linq;

namespace ImageColorChanger.Services.Updates
{
    /// <summary>业务层登记活动；安装前阻止新活动，并再次验证已登记的运行状态。</summary>
    public sealed class UpdateRuntimeGate
    {
        private readonly object _gate = new();
        private readonly Dictionary<string, Func<bool>> _probes = new();
        private int _active;
        private bool _quiescing;
        public void Register(string name, Func<bool> isBusy) { lock (_gate) _probes[name] = isBusy; }
        public string BlockingReason
        {
            get { lock (_gate) { if (_active > 0) return "正在处理文件或保存内容"; foreach (var item in _probes) if (item.Value()) return item.Key; return null; } }
        }
        public IDisposable EnterOperation()
        {
            lock (_gate) { if (_quiescing) throw new InvalidOperationException("正在准备重启更新，请稍后操作"); _active++; }
            return new Lease(() => { lock (_gate) _active--; });
        }
        public IDisposable TryQuiesce()
        {
            lock (_gate) { if (_quiescing || BlockingReason != null) return null; _quiescing = true; }
            return new Lease(() => { lock (_gate) _quiescing = false; });
        }
        private sealed class Lease : IDisposable
        {
            private Action _release;
            public Lease(Action release) { _release = release; }
            public void Dispose() { System.Threading.Interlocked.Exchange(ref _release, null)?.Invoke(); }
        }
    }
}
