using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Database.Models.DTOs;
using ImageColorChanger.Database.Models.Enums;
using ImageColorChanger.Services.Automation;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private bool McpTransportBusy() => _playbackViewModel?.IsRecording == true ||
            _playbackViewModel?.IsPlaying == true ||
            (_playbackServiceFactory?.GetPlaybackService(PlaybackMode.Composite) as Services.Implementations.CompositePlaybackService)?.IsPlaying == true;

        private object CaptureMcpTransportIdentity() => new
        {
            mediaId = _currentImageId, original = _originalMode, structured = IsStructuredScorePaged,
            bible = _isBibleMode, lyrics = _isLyricsMode, mode = _playbackViewModel?.CurrentMode,
            recording = _playbackViewModel?.IsRecording, playing = _playbackViewModel?.IsPlaying,
            paused = _playbackViewModel?.IsPaused, playCount = _playbackViewModel?.PlayCount,
            index = _keyframeManager?.CurrentKeyframeIndex, locked = _isProjectionLocked,
            projection = _projectionManager?.IsProjectionActive,
            compositePlaying = (_playbackServiceFactory?.GetPlaybackService(PlaybackMode.Composite) as Services.Implementations.CompositePlaybackService)?.IsPlaying,
            compositeSpeed = (_playbackServiceFactory?.GetPlaybackService(PlaybackMode.Composite) as Services.Implementations.CompositePlaybackService)?.Speed
        };

        private void VerifyMcpTransportIdentity(object identity)
        {
            if (!identity.Equals(CaptureMcpTransportIdentity()))
                throw new InvalidOperationException("播放状态或目标已变化，请重新读取。");
        }

        private async Task<object> BuildMcpTimingStateAsync()
        {
            var identity = CaptureMcpTransportIdentity();
            int imageId = _currentImageId;
            bool original = _originalMode;
            int id = original ? await _originalModeRepository.FindBaseImageIdBySimilarImageAsync(imageId) ?? imageId : imageId;
            VerifyMcpTransportIdentity(identity);
            object entries = original ? (object)await _originalModeRepository.GetOriginalTimingSequenceAsync(id) : await _timingRepository.GetTimingSequenceAsync(id);
            VerifyMcpTransportIdentity(identity);
            return new { mediaId = imageId, baseImageId = id, original, entries };
        }

        private async Task<CanvasMcpToolResponse> ExecuteMcpExtendedTransportAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            var args = call.Arguments;
            if (call.Tool == "set_composite_speed")
            {
                double speed = CanvasMcpActionArguments.Number(args, "speed", .1, 10);
                var service = _playbackServiceFactory?.GetPlaybackService(PlaybackMode.Composite) as Services.Implementations.CompositePlaybackService;
                if (service?.IsPlaying != true) throw new InvalidOperationException("请先开始合成播放。");
                service.SetSpeed(speed); UpdateSpeedButtonText(service.Speed);
                return McpApplied(call.Tool, Math.Abs(service.Speed - speed) < .000001, await BuildMcpTransportStateAsync(), "合成速度已应用");
            }
            if (McpTransportBusy()) throw new InvalidOperationException("请先停止录制和播放。");
            if (call.Tool == "set_transport_play_count")
            {
                int count = CanvasMcpActionArguments.OptionalInt(args, "count", 0, -1, 9999);
                if (count == 0) throw new ArgumentException("count 为-1或正整数。");
                _playbackViewModel.PlayCount = count;
                using var db = new Database.CanvasDbContext(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pyimages.db"));
                string stored = db.Settings.Where(s => s.Key == "play_count").Select(s => s.Value).FirstOrDefault();
                return McpApplied(call.Tool, _playbackViewModel.PlayCount == count && stored == count.ToString(), await BuildMcpTransportStateAsync(), "播放次数已保存并核对");
            }
            if (IsStructuredScorePaged || _originalMode || _isBibleMode || _isLyricsMode || _keyframeManager?.Navigator == null)
                throw new InvalidOperationException("请打开关键帧图片模式。");
            var targetIdentity = CaptureMcpTransportIdentity();
            int imageId = _currentImageId;
            var frames = await _keyframeManager.GetKeyframesAsync(imageId);
            VerifyMcpTransportIdentity(targetIdentity);
            ct.ThrowIfCancellationRequested();
            CheckMcpScreenChange(args, ct);
            CanvasMcpActionArguments.CheckState(args, await BuildMcpTransportStateAsync());
            VerifyMcpTransportIdentity(targetIdentity);
            if (_currentImageId != imageId || McpTransportBusy()) throw new InvalidOperationException("播放目标已变化，请重新读取。");
            bool applied;
            if (call.Tool == "jump_to_keyframe")
            {
                int index = CanvasMcpActionArguments.OptionalInt(args, "keyframeIndex", -1, 0, frames.Count - 1);
                await _keyframeManager.Navigator.JumpToKeyframeAsync(imageId, index, useDirectJump: true);
                await _keyframeManager.UpdateKeyframeIndicatorsAsync();
                applied = _keyframeManager.CurrentKeyframeIndex == index;
            }
            else
            {
                int id = call.Tool == "delete_keyframe" ? CanvasMcpArguments.GetRequiredInt32(args, "keyframeId") : 0;
                if (call.Tool == "delete_keyframe" && !frames.Any(f => f.Id == id)) throw new ArgumentException("关键帧不属于当前图片。");
                bool saved = call.Tool == "delete_keyframe" ? await _keyframeManager.DeleteKeyframeAsync(id, imageId) : await _keyframeManager.ClearKeyframesAsync(imageId);
                var latest = await _keyframeManager.GetKeyframesAsync(imageId);
                VerifyMcpTransportIdentity(targetIdentity);
                _keyframeManager.UpdateKeyframeIndex(latest.Count == 0 ? -1 : Math.Min(_keyframeManager.CurrentKeyframeIndex, latest.Count - 1));
                await _keyframeManager.UpdateKeyframeIndicatorsAsync(); UpdatePreviewLines();
                applied = saved && (call.Tool == "delete_keyframe" ? latest.All(f => f.Id != id) : latest.Count == 0);
            }
            ct.ThrowIfCancellationRequested();
            return McpApplied(call.Tool, applied && _currentImageId == imageId, await BuildMcpTransportStateAsync(), "关键帧操作已核对");
        }

        private async Task<CanvasMcpToolResponse> SaveMcpTimingScriptAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            CheckMcpScreenChange(call.Arguments, ct);
            if (_playbackViewModel == null || _currentImageId <= 0 || IsStructuredScorePaged || _isBibleMode || _isLyricsMode || McpTransportBusy())
                throw new InvalidOperationException("请打开图片并停止录制播放后编辑时间脚本。");
            var identity = CaptureMcpTransportIdentity();
            int imageId = _currentImageId; bool original = _originalMode;
            var state = await BuildMcpTimingStateAsync();
            VerifyMcpTransportIdentity(identity);
            CanvasMcpActionArguments.CheckState(call.Arguments, state);
            using var json = JsonDocument.Parse(CanvasMcpActionArguments.Text(call.Arguments, "entriesJson", 1000000, false));
            if (json.RootElement.ValueKind != JsonValueKind.Array || json.RootElement.GetArrayLength() is < 1 or > 10000)
                throw new ArgumentException("entriesJson 为1–10000项的JSON数组。");
            int baseId = original ? await _originalModeRepository.FindBaseImageIdBySimilarImageAsync(imageId) ?? imageId : imageId;
            VerifyMcpTransportIdentity(identity);
            var keyframes = original ? null : await _keyframeManager.GetKeyframesAsync(imageId);
            VerifyMcpTransportIdentity(identity);
            var similar = original ? await _originalModeRepository.GetSimilarImagesAsync(baseId) : null;
            VerifyMcpTransportIdentity(identity);
            var timings = new List<TimingSequenceDto>(); var originalTimings = new List<OriginalTimingSequenceDto>();
            int order = 0;
            foreach (var row in json.RootElement.EnumerateArray())
            {
                double duration = CanvasMcpActionArguments.Number(row, "duration", .001, 86400);
                if (original)
                {
                    int target = CanvasMcpArguments.GetRequiredInt32(row, "toImageId");
                    if (target != baseId && !similar.Any(s => s.ImageId == target)) throw new ArgumentException("目标图片不属于当前相似图片组。");
                    originalTimings.Add(new OriginalTimingSequenceDto { BaseImageId = baseId, ToImageId = target, Duration = duration, SequenceOrder = order });
                }
                else
                {
                    int id = CanvasMcpArguments.GetRequiredInt32(row, "keyframeId");
                    if (!keyframes.Any(f => f.Id == id)) throw new ArgumentException("关键帧不属于当前图片。");
                    timings.Add(new TimingSequenceDto { KeyframeId = id, Duration = duration, SequenceOrder = order });
                }
                order++;
            }
            ct.ThrowIfCancellationRequested();
            CheckMcpScreenChange(call.Arguments, ct);
            CanvasMcpActionArguments.CheckState(call.Arguments, await BuildMcpTimingStateAsync());
            if (_currentImageId != imageId || _originalMode != original || McpTransportBusy()) throw new InvalidOperationException("播放目标已变化，请重新读取。");
            VerifyMcpTransportIdentity(identity);
            bool applied;
            if (original)
            {
                await _originalModeRepository.BatchSaveOriginalTimingsAsync(baseId, originalTimings);
                var actual = await _originalModeRepository.GetOriginalTimingSequenceAsync(baseId);
                applied = actual.Count == originalTimings.Count && actual.Select((t, i) => t.ToImageId == originalTimings[i].ToImageId && Math.Abs(t.Duration - originalTimings[i].Duration) < .000001 && t.SequenceOrder == i).All(v => v);
            }
            else
            {
                await _timingRepository.BatchSaveTimingsAsync(imageId, timings);
                var actual = await _timingRepository.GetTimingSequenceAsync(imageId);
                applied = actual.Count == timings.Count && actual.Select((t, i) => t.KeyframeId == timings[i].KeyframeId && Math.Abs(t.Duration - timings[i].Duration) < .000001 && t.SequenceOrder == i).All(v => v);
            }
            VerifyMcpTransportIdentity(identity);
            await _playbackViewModel.UpdateTimingDataStatus();
            VerifyMcpTransportIdentity(identity);
            ct.ThrowIfCancellationRequested();
            return McpApplied(call.Tool, applied && _currentImageId == imageId && _originalMode == original, await BuildMcpTimingStateAsync(), "时间脚本已保存并回读核对");
        }

        private async Task<bool> ApplyMcpSplitRegionAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            int maximum = _currentSlide.SplitMode switch { 1 or 2 => 1, 3 => 3, 4 => 2, 0 => 0, _ => -1 };
            int index = CanvasMcpActionArguments.OptionalInt(call.Arguments, "regionIndex", -1, 0, maximum);
            string path = null;
            if (call.Tool == "set_split_image_path")
            {
                string input = CanvasMcpActionArguments.Text(call.Arguments, "path", 2000, false);
                if (!Path.IsPathFullyQualified(input)) throw new ArgumentException("请提供本地图片绝对路径。");
                path = Path.GetFullPath(input);
                if (new Uri(path).IsUnc || !File.Exists(path) || !new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
                    throw new ArgumentException("请使用现有本地图片路径。");
            }
            int slideId = _currentSlide.Id;
            SelectRegion(index);
            if (_selectedRegionIndex != index) throw new InvalidOperationException("分割区域尚未就绪。");
            if (path == null) await ClearSelectedRegionImage();
            else await LoadImageToSplitRegion(path);
            ct.ThrowIfCancellationRequested();
            var storedSlide = await _textProjectService.GetSlideByIdAsync(slideId);
            var storedRegions = JsonSerializer.Deserialize<List<SplitRegionData>>(storedSlide?.SplitRegionsData ?? "[]") ?? new List<SplitRegionData>();
            bool saved = path == null ? storedRegions.All(r => r.RegionIndex != index) : storedRegions.Any(r => r.RegionIndex == index && string.Equals(r.ImagePath, path, StringComparison.OrdinalIgnoreCase));
            return saved;
        }
    }
}
