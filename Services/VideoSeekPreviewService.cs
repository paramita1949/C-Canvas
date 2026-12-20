using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LibVLCSharp.Shared;

namespace ImageColorChanger.Services
{
    // 同一媒体复用独立的静音解码器；不绑定正式 VideoView，不改变投屏位置。
    internal sealed class VideoSeekPreviewService : IDisposable
    {
        private const int MaxFrames = 48;
        private readonly object _sync = new();
        private readonly Dictionary<string, BitmapSource> _cache = new(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> _order = new();
        private readonly SemaphoreSlim _decodeGate = new(1, 1);
        private readonly CancellationTokenSource _lifetime = new();
        private PreviewDecoder _decoder;
        private bool _disposed;
        private string _failedPath;
        private DateTimeOffset _retryAfter;
        internal string LastFailure { get; private set; }

        internal Task<BitmapSource> GetFrameAsync(string path, long milliseconds, long duration, CancellationToken ct) =>
            GetFrameAsync(path, milliseconds, duration, ct, 0, 0);
        internal Task<BitmapSource> GetFrameAsync(string path, long milliseconds, long duration, CancellationToken ct, int displayWidth, int displayHeight) =>
            GetFrameAsync(path, milliseconds, duration, ct, displayWidth, displayHeight, VideoSeekDiagnostics.NextId());
        internal async Task<BitmapSource> GetFrameAsync(string path, long milliseconds, long duration, CancellationToken ct, int displayWidth, int displayHeight, long requestId)
        {
            ct.ThrowIfCancellationRequested();
            var clock = Stopwatch.StartNew();
            VideoSeekDiagnostics.Log(requestId, "request.start", $"file={VideoSeekDiagnostics.FileTag(path)} target={milliseconds} duration={duration} size={displayWidth}x{displayHeight}");
            if (string.IsNullOrWhiteSpace(path) || duration <= 0 || !File.Exists(path))
            { VideoSeekDiagnostics.Log(requestId, "request.invalid"); return null; }
            var file = new FileInfo(path);
            long target = Math.Clamp(milliseconds, 0, Math.Max(0, duration - 120)) / 500 * 500;
            string key = file.FullName + "|" + file.Length + "|" + file.LastWriteTimeUtc.Ticks + "|" + target + "|" + displayWidth + "x" + displayHeight;
            lock (_sync)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(VideoSeekPreviewService));
                if (_cache.TryGetValue(key, out var cached))
                { VideoSeekDiagnostics.Log(requestId, "cache.hit", $"elapsed={clock.ElapsedMilliseconds}ms"); return cached; }
                if (_failedPath == file.FullName && DateTimeOffset.UtcNow < _retryAfter)
                { VideoSeekDiagnostics.Log(requestId, "failure.cooldown", LastFailure); return null; }
            }
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
            // 取消/超时后后台仍可能持有 gate；不能在 linked 被释放后再读取它的 Token。
            var decodeToken = linked.Token;
            VideoSeekDiagnostics.Log(requestId, "gate.wait");
            if (!await _decodeGate.WaitAsync(TimeSpan.FromSeconds(2), linked.Token).ConfigureAwait(false))
            { LastFailure = "Preview decoder busy (possibly waiting for native cleanup)."; VideoSeekDiagnostics.Log(requestId, "gate.timeout", LastFailure); return null; }
            bool transferred = false;
            try
            {
                lock (_sync) if (_cache.TryGetValue(key, out var cached)) return cached;
                var ready = new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
                // 后台任务持有 gate 和原生资源；UI 超时/取消不释放仍在使用的解码器，也不堆积新实例。
                var work = Task.Run(async () =>
                {
                    try
                    {
                        _decoder ??= new PreviewDecoder(requestId);
                        var frame = await _decoder.DecodeAsync(file.FullName, target, duration, displayWidth, displayHeight, requestId, decodeToken).ConfigureAwait(false);
                        ready.TrySetResult(frame);
                    }
                    catch (OperationCanceledException) { ready.TrySetCanceled(); }
                    catch (Exception ex) { ready.TrySetException(ex); VideoSeekDiagnostics.Log(requestId, "decode.error", ex.ToString()); }
                    finally { _decodeGate.Release(); VideoSeekDiagnostics.Log(requestId, "gate.released"); }
                }, CancellationToken.None);
                transferred = true;
                var image = await ready.Task.WaitAsync(TimeSpan.FromSeconds(5), linked.Token).ConfigureAwait(false);
                linked.Token.ThrowIfCancellationRequested();
                if (image != null)
                {
                    lock (_sync)
                    {
                        if (_disposed) return null;
                        if (!_cache.ContainsKey(key)) { _cache[key] = image; _order.Enqueue(key); }
                        while (_order.Count > MaxFrames) _cache.Remove(_order.Dequeue());
                        _failedPath = null;
                    }
                }
                VideoSeekDiagnostics.Log(requestId, "request.complete", $"image={image != null} elapsed={clock.ElapsedMilliseconds}ms");
                return image;
            }
            catch (OperationCanceledException) { VideoSeekDiagnostics.Log(requestId, "request.canceled", $"elapsed={clock.ElapsedMilliseconds}ms"); throw; }
            catch (Exception ex) when (ex is VLCException || ex is IOException || ex is TimeoutException ||
                ex is DllNotFoundException || ex is InvalidOperationException || ex is ArgumentException)
            {
                if (ct.IsCancellationRequested || _lifetime.IsCancellationRequested) throw new OperationCanceledException(linked.Token);
                LastFailure = ex.GetType().Name + ": " + ex.Message;
                linked.Cancel();
                lock (_sync) { _failedPath = file.FullName; _retryAfter = DateTimeOffset.UtcNow.AddSeconds(15); }
                VideoSeekDiagnostics.Log(requestId, "request.failed", $"elapsed={clock.ElapsedMilliseconds}ms {ex}");
                return null;
            }
            finally { if (!transferred) _decodeGate.Release(); }
        }

        private sealed class PreviewDecoder : IDisposable
        {
            private readonly LibVLC _engine;
            private readonly LibVLCSharp.Shared.MediaPlayer _player;
            private readonly ConcurrentDictionary<IntPtr, FrameBuffer> _buffers = new();
            private FrameFormat _format = new(256, 144);
            private TaskCompletionSource<bool> _firstFrame;
            private SeekRequest _active;
            private Media _media;
            private string _path;
            private int _displayWidth, _displayHeight, _formats, _locks, _displays, _nativeLogs;
            private long _sessionId;

            internal PreviewDecoder(long id)
            {
                _sessionId = id;
                VideoSeekDiagnostics.Log(id, "decoder.create.begin", "previewHardwareDecode=false output=vmem reuse=true");
                LibVLCSharp.Shared.Core.Initialize();
                _engine = new LibVLC(false, "--no-audio", "--no-video-title-show", "--vout=vmem", "--avcodec-hw=none", "--no-drop-late-frames", "--no-skip-frames");
                if (VideoSeekDiagnostics.Enabled) _engine.Log += (s, e) =>
                { if (Interlocked.Increment(ref _nativeLogs) <= 160) VideoSeekDiagnostics.Log(Volatile.Read(ref _active)?.Id ?? _sessionId, "preview.native", $"{e.Level} {e.Module}: {e.Message}"); };
                _player = new LibVLCSharp.Shared.MediaPlayer(_engine) { EnableHardwareDecoding = false, EnableMouseInput = false, EnableKeyInput = false, Mute = true, Volume = 0 };
                _player.SetVideoCallbacks((opaque, planes) =>
                {
                    Interlocked.Increment(ref _locks);
                    var f = Volatile.Read(ref _format);
                    var request = Volatile.Read(ref _active);
                    IntPtr p = Marshal.AllocHGlobal(f.Pitch * f.Lines);
                    _buffers[p] = new FrameBuffer(p, f, request, request != null && Volatile.Read(ref request.Ready) != 0);
                    Marshal.WriteIntPtr(planes, p);
                    return p;
                }, (opaque, picture, planes) => { }, (opaque, picture) =>
                {
                    int count = Interlocked.Increment(ref _displays);
                    if (!_buffers.TryRemove(picture, out var buffer)) return;
                    try
                    {
                        _firstFrame?.TrySetResult(true);
                        var r = buffer.Request;
                        if (count <= 3) VideoSeekDiagnostics.Log(r?.Id ?? _sessionId, "frame.display", $"count={count} accepted={buffer.Ready}");
                        if (r == null || !buffer.Ready || !ReferenceEquals(r, Volatile.Read(ref _active)) || r.Frame.Task.IsCompleted || r.Token.IsCancellationRequested) return;
                        if (r.NearEnd && Interlocked.Increment(ref r.Frames) < 3) return;
                        var f = buffer.Format;
                        byte[] pixels = new byte[f.Pitch * f.Height];
                        Marshal.Copy(buffer.Pointer, pixels, 0, pixels.Length);
                        var image = BitmapSource.Create(f.Width, f.Height, 96, 96, PixelFormats.Bgr32, null, pixels, f.Pitch);
                        image.Freeze();
                        if (r.Frame.TrySetResult(image)) VideoSeekDiagnostics.Log(r.Id, "frame.ready", $"target={r.Target} clock={r.LastTime} image={f.Width}x{f.Height} elapsed={r.Clock.ElapsedMilliseconds}ms");
                    }
                    catch (Exception ex) { buffer.Request?.Frame.TrySetException(ex); VideoSeekDiagnostics.Log(buffer.Request?.Id ?? _sessionId, "frame.error", ex.ToString()); }
                    finally { Marshal.FreeHGlobal(buffer.Pointer); }
                });
                // LibVLC 的 set_callbacks 会重置 setup；格式回调必须最后安装。
                _player.SetVideoFormatCallbacks((ref IntPtr opaque, IntPtr chroma, ref uint width, ref uint height, ref uint pitch, ref uint lines) =>
                {
                    Interlocked.Increment(ref _formats);
                    if (width == 0 || height == 0) return 0;
                    double w = _displayWidth > 0 ? _displayWidth : width, h = _displayHeight > 0 ? _displayHeight : height;
                    if ((width < height) != (w < h)) (w, h) = (h, w);
                    double scale = Math.Min(256d / w, 144d / h);
                    var f = new FrameFormat(Math.Max(1, (int)Math.Round(w * scale)), Math.Max(1, (int)Math.Round(h * scale)));
                    Volatile.Write(ref _format, f);
                    Marshal.Copy(Encoding.ASCII.GetBytes("RV32"), 0, chroma, 4);
                    width = (uint)f.Width; height = (uint)f.Height; pitch = (uint)f.Pitch; lines = (uint)f.Lines;
                    VideoSeekDiagnostics.Log(_sessionId, "format.ready", $"image={f.Width}x{f.Height} pitch={f.Pitch} lines={f.Lines}");
                    return 1;
                }, null);
                _player.TimeChanged += (s, e) =>
                {
                    var r = Volatile.Read(ref _active);
                    if (r == null || Volatile.Read(ref r.Issued) == 0) return;
                    Interlocked.Exchange(ref r.LastTime, e.Time);
                    if (Interlocked.Increment(ref r.TimeEvents) <= 5) VideoSeekDiagnostics.Log(r.Id, "seek.clock", $"actual={e.Time} target={r.Target}");
                    // 忽略 Time setter 的同值合成事件，首个向前推进的原生时钟即可确认 seek。
                    if (e.Time > r.Target && e.Time <= r.Target + 1000 && Interlocked.Exchange(ref r.Ready, 1) == 0)
                        VideoSeekDiagnostics.Log(r.Id, "seek.confirmed", $"actual={e.Time} target={r.Target}");
                };
                _player.Playing += (s, e) => VideoSeekDiagnostics.Log(_sessionId, "player.playing");
                _player.EndReached += (s, e) => VideoSeekDiagnostics.Log(Volatile.Read(ref _active)?.Id ?? _sessionId, "player.end");
                _player.EncounteredError += (s, e) =>
                {
                    var error = new InvalidOperationException("Preview native player encountered an error.");
                    _firstFrame?.TrySetException(error); Volatile.Read(ref _active)?.Frame.TrySetException(error);
                    VideoSeekDiagnostics.Log(_sessionId, "player.error", error.Message);
                };
                VideoSeekDiagnostics.Log(id, "decoder.create.end", $"LibVLCSharp={typeof(LibVLC).Assembly.GetName().Version}");
            }

            internal async Task<BitmapSource> DecodeAsync(string path, long target, long duration, int width, int height, long id, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                _sessionId = id;
                if (_path != path || _player.State == VLCState.Ended || _player.State == VLCState.Error)
                {
                    if (_media != null) { Stop(id); _media.Dispose(); _media = null; }
                    _path = null; _displayWidth = width; _displayHeight = height;
                    _firstFrame = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _media = new Media(_engine, new Uri(path));
                    _media.AddOption(":no-audio"); _media.AddOption(":no-spu"); _media.AddOption(":no-input-fast-seek"); _media.AddOption(":file-caching=100");
                    VideoSeekDiagnostics.Log(id, "media.open", VideoSeekDiagnostics.FileTag(path));
                    if (!_player.Play(_media)) throw new InvalidOperationException("Preview player did not start.");
                    _path = path;
                }
                else VideoSeekDiagnostics.Log(id, "decoder.reuse");
                _player.SetPause(false);
                VideoSeekDiagnostics.Log(id, "first_frame.wait");
                try
                {
                    await _firstFrame.Task.WaitAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
                    VideoSeekDiagnostics.Log(id, "first_frame.ready", $"seekable={_player.IsSeekable} format={_formats} lock={_locks} display={_displays}");
                    if (!_player.IsSeekable) throw new InvalidOperationException("Preview media does not support seeking.");
                }
                catch
                {
                    _player.SetPause(true);
                    VideoSeekDiagnostics.Log(id, "first_frame.aborted", "preview paused; next request may resume it");
                    throw;
                }
                var request = new SeekRequest(id, target, duration - target <= 600, ct);
                Volatile.Write(ref _active, request);
                try
                {
                    Volatile.Write(ref request.Issued, 1);
                    VideoSeekDiagnostics.Log(id, "seek.issue", $"target={target}");
                    _player.Time = target;
                    return await request.Frame.Task.WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
                }
                finally
                {
                    Volatile.Write(ref _active, null);
                    VideoSeekDiagnostics.Log(id, "pause.begin");
                    _player.SetPause(true); // 仅暂停复用的预览播放器；不 Stop、不反复创建 LibVLC。
                    VideoSeekDiagnostics.Log(id, "pause.end");
                }
            }
            private void Stop(long id)
            {
                VideoSeekDiagnostics.Log(id, "native.stop.begin");
                using var warning = new System.Threading.Timer(_ => VideoSeekDiagnostics.Log(id, "native.stop.slow", "native Stop has not returned after 2s"), null, 2000, Timeout.Infinite);
                _player.Stop();
                foreach (var item in _buffers.Values) Marshal.FreeHGlobal(item.Pointer);
                _buffers.Clear();
                VideoSeekDiagnostics.Log(id, "native.stop.end");
            }
            public void Dispose()
            {
                Volatile.Write(ref _active, null);
                Stop(_sessionId); _player.Dispose(); _media?.Dispose(); _engine.Dispose();
                VideoSeekDiagnostics.Log(_sessionId, "decoder.disposed");
            }
            private sealed class SeekRequest
            {
                internal readonly long Id, Target;
                internal readonly bool NearEnd;
                internal readonly CancellationToken Token;
                internal readonly Stopwatch Clock = Stopwatch.StartNew();
                internal readonly TaskCompletionSource<BitmapSource> Frame = new(TaskCreationOptions.RunContinuationsAsynchronously);
                internal int Issued, Ready, Frames, TimeEvents;
                internal long LastTime;
                internal SeekRequest(long id, long target, bool nearEnd, CancellationToken token) { Id = id; Target = target; NearEnd = nearEnd; Token = token; }
            }
            private sealed record FrameBuffer(IntPtr Pointer, FrameFormat Format, SeekRequest Request, bool Ready);
            private sealed record FrameFormat(int Width, int Height)
            { internal int Pitch => (Width * 4 + 31) / 32 * 32; internal int Lines => (Height + 31) / 32 * 32; }
        }
        internal static string FormatTime(long milliseconds)
        {
            long seconds = Math.Max(0, milliseconds) / 1000;
            return seconds >= 3600 ? $"{seconds / 3600:00}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60:00}:{seconds % 60:00}";
        }
        public void Dispose()
        {
            lock (_sync) { if (_disposed) return; _disposed = true; _cache.Clear(); _order.Clear(); }
            _lifetime.Cancel();
            _ = Task.Run(async () =>
            {
                await _decodeGate.WaitAsync().ConfigureAwait(false);
                try { _decoder?.Dispose(); }
                catch (Exception ex) { VideoSeekDiagnostics.Log(0, "dispose.error", ex.ToString()); }
                finally { _decodeGate.Release(); }
            });
        }
    }

    internal static class VideoSeekDiagnostics
    {
#if DEBUG
        internal static bool Enabled => true;
#else
        internal static bool Enabled => Environment.GetEnvironmentVariable("CANVAS_VIDEO_SEEK_DEBUG") == "1";
#endif
        internal static string LogFilePath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanvasCast", "Logs", "video-seek-preview.log");
        private static readonly ConcurrentQueue<string> Queue = new();
        private static long _id;
        private static int _writing, _queued;
        static VideoSeekDiagnostics()
        {
            if (!Enabled) return;
            try
            {
                var assembly = typeof(VideoSeekPreviewService).Assembly;
                Log(0, "session.binary", $"file={assembly.Location} version={assembly.GetName().Version} MVID={assembly.ManifestModule.ModuleVersionId} log={LogFilePath}");
            }
            catch (Exception ex) { Debug.WriteLine("VideoSeek binary identity unavailable: " + ex.Message); }
        }
        internal static long NextId() => Interlocked.Increment(ref _id);
        internal static string FileTag(string path)
        {
            if (string.IsNullOrEmpty(path)) return "<none>";
            return Path.GetFileName(path) + "#" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path))).Substring(0, 8);
        }
        internal static void Log(long id, string stage, string detail = null)
        {
            if (!Enabled || Interlocked.Increment(ref _queued) > 2048) { if (Enabled) Interlocked.Decrement(ref _queued); return; }
            string text = detail ?? "";
            if (text.Length > 3000) text = text.Substring(0, 3000);
            Queue.Enqueue($"{DateTimeOffset.Now:O} pid={Environment.ProcessId} T{Environment.CurrentManagedThreadId} request={id} stage={stage} {text.Replace('\r', ' ').Replace('\n', ' ')}");
            StartWriter();
        }
        private static void StartWriter()
        {
            if (Interlocked.CompareExchange(ref _writing, 1, 0) != 0) return;
            _ = Task.Run(() =>
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(LogFilePath));
                    while (!Queue.IsEmpty)
                    {
                        var batch = new StringBuilder();
                        while (batch.Length < 65536 && Queue.TryDequeue(out string line))
                        { Interlocked.Decrement(ref _queued); line = Regex.Replace(line, @"https?://[^\s]+", "[url redacted]"); Debug.WriteLine(line); batch.AppendLine(line); }
                        if (File.Exists(LogFilePath) && new FileInfo(LogFilePath).Length > 2 * 1024 * 1024) File.Move(LogFilePath, LogFilePath + ".1", true);
                        File.AppendAllText(LogFilePath, batch.ToString(), new UTF8Encoding(false));
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("VideoSeek diagnostic write failed: " + ex.Message);
                    while (Queue.TryDequeue(out _)) Interlocked.Decrement(ref _queued);
                }
                finally { Interlocked.Exchange(ref _writing, 0); if (!Queue.IsEmpty) StartWriter(); }
            });
        }
        internal static async Task FlushAsync()
        { for (int i = 0; i < 200 && (!Queue.IsEmpty || Volatile.Read(ref _writing) != 0); i++) await Task.Delay(10).ConfigureAwait(false); }
    }
}
