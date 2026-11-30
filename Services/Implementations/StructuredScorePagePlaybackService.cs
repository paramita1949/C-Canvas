using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Database.Models.Enums;
using ImageColorChanger.Services.Interfaces;

namespace ImageColorChanger.Services.Implementations
{
    /// <summary>一首码谱的页停留序列。复用原图录制/播放接口，不伪造图片ID或关键帧。</summary>
    public sealed class StructuredScorePagePlaybackService : IRecordingService, IPlaybackService
    {
        public sealed class PageTiming
        {
            public int Page { get; set; }
            public double Duration { get; set; }
        }
        private readonly int _imageId, _pageCount;
        private readonly Func<int> _currentPage;
        private readonly Func<int, Task<bool>> _showPage;
        private readonly Action<string> _save;
        private readonly Stopwatch _clock = new();
        private readonly Stopwatch _pageClock = new();
        private List<PageTiming> _timings = new(), _draft;
        private int _recordedPage;
        private CancellationTokenSource _cancellation;
        private Task _loop;
        public string Identity { get; }
        public PlaybackMode Mode => PlaybackMode.Original;
        public bool IsRecording { get; private set; }
        public bool IsPlaying { get; private set; }
        public bool IsPaused { get; private set; }
        public int PlayCount { get; set; } = 5;
        public int CompletedPlayCount { get; private set; }
        public bool HasTimingData => _timings.Count > 0;
        public Exception LastError { get; private set; }
        public event EventHandler<PlaybackProgressEventArgs> ProgressUpdated;
        public event EventHandler PlaybackCompleted;

        public StructuredScorePagePlaybackService(int imageId, string identity, int pageCount,
            Func<int> currentPage, Func<int, Task<bool>> showPage, Func<string> load, Action<string> save)
        {
            _imageId = imageId; Identity = identity; _pageCount = pageCount;
            _currentPage = currentPage; _showPage = showPage; _save = save;
            try
            {
                var saved = JsonSerializer.Deserialize<List<PageTiming>>(load() ?? "[]");
                if (saved != null && saved.All(t => t.Page >= 0 && t.Page < pageCount &&
                    double.IsFinite(t.Duration) && t.Duration > 0 && t.Duration <= 86400)) _timings = saved;
            }
            catch (JsonException) { } // 损坏/旧脚本不覆盖现有设置，重新录制才保存。
        }
        public Task StartRecordingAsync(int imageId, PlaybackMode mode)
        {
            if (imageId != _imageId || mode != Mode || IsPlaying || IsRecording || _pageCount < 1)
                return Task.CompletedTask;
            _draft = new(); _recordedPage = _currentPage(); IsRecording = true; _clock.Restart();
            return Task.CompletedTask;
        }
        private void RecordCurrentDuration()
        {
            _draft.Add(new PageTiming { Page = _recordedPage, Duration = Math.Max(.01, _clock.Elapsed.TotalSeconds) });
            _clock.Restart();
        }
        public Task RecordTimingAsync(int page)
        {
            if (IsRecording && page >= 0 && page < _pageCount && page != _recordedPage)
            { RecordCurrentDuration(); _recordedPage = page; }
            return Task.CompletedTask;
        }
        public Task StopRecordingAsync()
        {
            if (!IsRecording) return Task.CompletedTask;
            RecordCurrentDuration();
            // 保存失败保留录制状态和草稿，不虚报完成。
            _save(JsonSerializer.Serialize(_draft)); _timings = _draft; _draft = null;
            IsRecording = false; _clock.Stop(); return Task.CompletedTask;
        }
        public Task ClearTimingDataAsync(int imageId, PlaybackMode mode)
        {
            if (imageId == _imageId && mode == Mode && !IsPlaying && !IsRecording)
            { _save("[]"); _timings.Clear(); }
            return Task.CompletedTask;
        }
        public string GetScriptInfo() => "═══ 码谱分页脚本 ═══\n" + string.Join("\n",
            _timings.Select((t, i) => $"{i + 1}. 第{t.Page + 1}页 · {t.Duration:F2}秒"));
        public Task StartPlaybackAsync(int imageId, CancellationToken cancellationToken = default)
        {
            if (imageId != _imageId || IsPlaying || IsRecording || !HasTimingData) return Task.CompletedTask;
            _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            IsPlaying = true; IsPaused = false; CompletedPlayCount = 0;
            LastError = null;
            _loop = PlayAsync(_cancellation.Token); return Task.CompletedTask;
        }
        private async Task PlayAsync(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested && (PlayCount == -1 || CompletedPlayCount < PlayCount))
                {
                    for (int index = 0; index < _timings.Count; index++)
                    {
                        token.ThrowIfCancellationRequested();
                        while (IsPaused) await Task.Delay(20, token);
                        var timing = _timings[index];
                        if (!await _showPage(timing.Page)) return;
                        double remaining = timing.Duration;
                        _pageClock.Restart();
                        while (remaining > 0)
                        {
                            token.ThrowIfCancellationRequested();
                            ProgressUpdated?.Invoke(this, new PlaybackProgressEventArgs
                            { CurrentIndex = index, TotalCount = _timings.Count, CurrentItemId = timing.Page, RemainingTime = remaining });
                            await Task.Delay(20, token);
                            remaining = timing.Duration - _pageClock.Elapsed.TotalSeconds;
                        }
                    }
                    CompletedPlayCount++;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { LastError = ex; }
            finally { IsPlaying = false; IsPaused = false; PlaybackCompleted?.Invoke(this, EventArgs.Empty); }
        }
        public Task PausePlaybackAsync() { if (IsPlaying) { IsPaused = true; _pageClock.Stop(); } return Task.CompletedTask; }
        public Task ResumePlaybackAsync() { IsPaused = false; if (IsPlaying) _pageClock.Start(); return Task.CompletedTask; }
        public async Task StopPlaybackAsync()
        {
            _cancellation?.Cancel();
            if (_loop != null) await _loop;
            _cancellation?.Dispose(); _cancellation = null; _loop = null;
            IsPlaying = false; IsPaused = false;
        }
    }
}
