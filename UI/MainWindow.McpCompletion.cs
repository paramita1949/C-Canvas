using System;
using System.Collections.Generic;
using ImageColorChanger.Database.Models.DTOs;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ImageColorChanger.Database;
using ImageColorChanger.Core;
using ImageColorChanger.Database.Models;
using ImageColorChanger.Database.Models.Enums;
using ImageColorChanger.Managers;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.Services.Licensing;
using Microsoft.EntityFrameworkCore;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private object BuildMcpLyricsState() => new
        {
            active = _isLyricsMode, entryKind = _lyricsEntryKind.ToString(), entryId = _lyricsEntryId,
            document = _currentLyricsDocument, singleText = GetSingleLyricsContentForPersistence(),
            splitMode = _lyricsSplitMode, regions = Enumerable.Range(0, 4).Select(i => new { index = i, text = GetSplitEditorByRegionIndex(i)?.Text ?? "" }).ToArray(),
            sliceEnabled = _lyricsSliceModeEnabled, sliceLines = _lyricsSliceLinesPerPage, sliceIndex = _lyricsCurrentSliceIndex,
            activeText = GetActiveLyricsEditor()?.Text, projectionActive = _projectionManager?.IsProjectionActive == true, projectionLocked = _isProjectionLocked,
            fontSize = _lyricsMainScreenFontSize, alignment = GetActiveLyricsEditor()?.TextAlignment.ToString()
        };
        private static object McpSongState(LyricsProject song) => new { song.Id, song.Name, song.Content, song.FontSize, song.TextAlign, song.ViewMode, song.GroupId, song.ProjectionWatermarkPath, song.ModifiedTime };
        private async Task<CanvasMcpToolResponse> ExecuteMcpLyricsAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            var args = call.Arguments; ct.ThrowIfCancellationRequested();
            if (call.Tool == "get_lyrics_state") return CanvasMcpToolResponse.Success(call.Tool, "已读取歌词状态", McpSnapshot(BuildMcpLyricsState()));
            using var db = new CanvasDbContext(DatabaseManagerService.GetDatabasePath());
            if (call.Tool == "list_lyrics_songs")
            {
                string query = CanvasMcpArguments.GetOptionalString(args, "query");
                int offset = CanvasMcpActionArguments.OptionalInt(args, "offset", 0, 0, int.MaxValue), limit = CanvasMcpActionArguments.OptionalInt(args, "limit", 50, 1, 100);
                var songs = LyricsProjectManager.QueryLibraryProjects(db).Where(s => s.Name.Contains(query));
                int total = await songs.CountAsync(ct); var rows = await songs.OrderBy(s => s.SortOrder).ThenBy(s => s.Id).Skip(offset).Take(limit).Select(s => new { s.Id, s.Name, s.GroupId }).ToArrayAsync(ct);
                return CanvasMcpToolResponse.Success(call.Tool, "已读取独立歌曲库", new { songs = rows, total, offset, nextOffset = offset + rows.Length < total ? (int?)(offset + rows.Length) : null });
            }
            if (call.Tool is "get_lyrics_song" or "rename_lyrics_song" or "delete_lyrics_song" or "open_lyrics_song")
            {
                int id = CanvasMcpArguments.GetRequiredInt32(args, "songId");
                var song = await LyricsProjectManager.QueryLibraryProjects(db).SingleOrDefaultAsync(s => s.Id == id, ct) ?? throw new ArgumentException("独立歌曲不存在。");
                if (call.Tool == "get_lyrics_song") return CanvasMcpToolResponse.Success(call.Tool, "已读取歌曲", McpSnapshot(McpSongState(song)));
                CanvasMcpActionArguments.Confirm(args); RequireMcpCurrentFeatures(PremiumFeature.Lyrics);
                if (call.Tool == "open_lyrics_song")
                {
                    CanvasMcpActionArguments.CheckState(args, BuildMcpLyricsState()); CheckMcpScreenChange(args, ct);
                    if (_isLyricsMode && _currentLyricsDocument != null && !TrySaveLyricsProject("MCP-before-open", true)) throw new InvalidOperationException("原歌词保存尚未完成，请先保存。");
                    await EnterLyricsModeFromSongAsync(id); return McpApplied(call.Tool, _isLyricsMode && _lyricsEntryKind == LyricsEntryKind.LibrarySong && _lyricsEntryId == id, BuildMcpLyricsState(), "歌曲已打开");
                }
                if (_isLyricsMode && _lyricsEntryKind == LyricsEntryKind.LibrarySong && _lyricsEntryId == id) throw new InvalidOperationException("歌曲当前正在编辑，请先关闭编辑器再管理库条目。");
                using var transaction = await db.Database.BeginTransactionAsync(ct);
                var stored = await db.LyricsProjects.SingleAsync(s => s.Id == id, ct);
                CanvasMcpActionArguments.CheckState(args, McpSongState(stored));
                if (call.Tool == "rename_lyrics_song") stored.Name = CanvasMcpActionArguments.Text(args, "name", 200, false).Trim();
                else db.LyricsProjects.Remove(stored);
                await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct); LoadTextProjectsToTree();
                return CanvasMcpToolResponse.Success(call.Tool, "歌曲库操作已保存", new { saved = true, songId = id, deleted = call.Tool == "delete_lyrics_song" });
            }
            CanvasMcpActionArguments.CheckState(args, BuildMcpLyricsState()); CanvasMcpActionArguments.Confirm(args);
            if (call.Tool == "create_lyrics_song")
            {
                var song = new LyricsProject { Name = CanvasMcpActionArguments.Text(args, "name", 200, false).Trim(), Content = CanvasMcpActionArguments.Text(args, "text"),
                    ImageId = null, SourceType = 1, ModifiedTime = DateTime.Now };
                new LyricsProjectManager(db).Add(song); await db.Entry(song).ReloadAsync(ct); LoadTextProjectsToTree();
                return CanvasMcpToolResponse.Success(call.Tool, "独立歌曲已创建", new { saved = true, song = McpSnapshot(McpSongState(song)) });
            }
            if (!_isLyricsMode || _currentLyricsDocument == null) throw new InvalidOperationException("当前没有打开歌词编辑器。");
            if (IsLyricsImeCompositionActive() || _isLoadingLyricsProject || _isProjectionLocked) throw new InvalidOperationException("歌词正在输入/加载或画面锁定，请结束后重试。");
            if (call.Tool == "close_lyrics_editor")
            { ExitLyricsMode(); return McpApplied(call.Tool, !_isLyricsMode, BuildMcpLyricsState(), "歌词编辑器已关闭"); }
            if (call.Tool == "set_lyrics_text")
            {
                string text = CanvasMcpActionArguments.Text(args, "text");
                if (McpHas(args, "regionIndex") && _lyricsSplitMode == (int)ViewSplitMode.Single) throw new ArgumentException("单画面请不传分区索引。");
                var editor = McpHas(args, "regionIndex") ? GetSplitEditorByRegionIndex(CanvasMcpActionArguments.OptionalInt(args, "regionIndex", 0, 0, 3)) : GetActiveLyricsEditor();
                if (editor == null || editor.IsReadOnly) throw new InvalidOperationException("编辑区尚未就绪。");
                _isLoadingLyricsProject = true;
                try { editor.Text = text; if (editor == LyricsTextBox) { _lyricsSingleRawText = text; _lyricsSingleRawTextInitialized = true; } }
                finally { _isLoadingLyricsProject = false; }
                if (_lyricsSplitMode == (int)ViewSplitMode.Single) GenerateLyricsSlicesFromSingleText(preserveIndex: true);
            }
            else if (call.Tool == "set_lyrics_layout")
            {
                int mode = McpHas(args, "splitMode") ? CanvasMcpActionArguments.OptionalInt(args, "splitMode", 0, 0, 4) : _lyricsSplitMode;
                double size = McpHas(args, "fontSize") ? CanvasMcpActionArguments.Number(args, "fontSize", 10, 200) : _lyricsMainScreenFontSize;
                string alignment = McpHas(args, "alignment") ? CanvasMcpActionArguments.Choice(args, "alignment", "Left", "Center", "Right") : null;
                int lines = McpHas(args, "sliceLines") ? CanvasMcpActionArguments.OptionalInt(args, "sliceLines", 0, 0, 4) : _lyricsSliceLinesPerPage;
                if (McpHas(args, "splitMode")) SetLyricsSplitMode((ViewSplitMode)mode);
                if (McpHas(args, "fontSize")) SetMainLyricsFontSize(size);
                if (alignment != null) ApplyLyricsEditorStyleToCurrentMode(editor => editor.TextAlignment = Enum.Parse<TextAlignment>(alignment));
                if (McpHas(args, "sliceLines")) { _lyricsSliceLinesPerPage = lines; SetLyricsSliceModeEnabled(true); }
            }
            else if (call.Tool != "save_lyrics_state") throw new ArgumentException("未知歌词操作。");
            bool saved = TrySaveLyricsProject("MCP", true); if (saved && _projectionManager?.IsProjectionActive == true) RenderLyricsToProjection();
            return McpApplied(call.Tool, saved, BuildMcpLyricsState(), "歌词已保存并应用");
        }

        private async Task<object> BuildMcpTransportStateAsync()
        {
            var identity = CaptureMcpTransportIdentity();
            int imageId = _currentImageId; bool original = _originalMode;
            var composite = _playbackServiceFactory?.GetPlaybackService(PlaybackMode.Composite) as Services.Implementations.CompositePlaybackService;
            var frames = _keyframeManager != null && imageId > 0 ? await _keyframeManager.GetKeyframesAsync(imageId) : null;
            VerifyMcpTransportIdentity(identity);
            return new { keyframes = frames?.Select(f => new { f.Id, f.ImageId, f.Position, f.YPosition, f.OrderIndex, f.LoopCount, f.AutoPause }).ToArray(), mediaId = imageId, original, mode = _playbackViewModel?.CurrentMode.ToString(),
                recording = _playbackViewModel?.IsRecording == true, playing = _playbackViewModel?.IsPlaying == true, paused = _playbackViewModel?.IsPaused == true,
                playCount = _playbackViewModel?.PlayCount, compositeSpeed = composite?.Speed, projectionLocked = _isProjectionLocked,
                compositePlaying = composite?.IsPlaying == true, keyframeIndex = _keyframeManager?.CurrentKeyframeIndex, projectionActive = _projectionManager?.IsProjectionActive == true };
        }
        private async Task<CanvasMcpToolResponse> ExecuteMcpTransportAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (call.Tool == "get_transport_state") return CanvasMcpToolResponse.Success(call.Tool, "已读取录制播放状态", McpSnapshot(await BuildMcpTransportStateAsync()));
            if (call.Tool == "get_timing_script")
            {
                if (IsStructuredScorePaged) return CanvasMcpToolResponse.Success(call.Tool, "已读取码谱脚本", _structuredPageTransport?.GetScriptInfo());
                return CanvasMcpToolResponse.Success(call.Tool, "已读取时间脚本", McpSnapshot(await BuildMcpTimingStateAsync()));
            }
            if (call.Tool == "save_timing_script") return await SaveMcpTimingScriptAsync(call, ct);
            CanvasMcpActionArguments.CheckState(call.Arguments, await BuildMcpTransportStateAsync()); CheckMcpScreenChange(call.Arguments, ct);
            if (_playbackViewModel == null || _currentImageId <= 0) throw new InvalidOperationException("请先打开可录制/播放的图片或码谱。");
            if (call.Tool is "set_transport_play_count" or "set_composite_speed" or "delete_keyframe" or "clear_keyframes" or "jump_to_keyframe")
                return await ExecuteMcpExtendedTransportAsync(call, ct);
            if (call.Tool == "set_composite_duration")
            { bool saved = await SetCompositeTotalDuration(CanvasMcpActionArguments.Number(call.Arguments, "seconds", .1, 86400)); return McpApplied(call.Tool, saved, await BuildMcpTransportStateAsync(), "合成时长已保存"); }
            string action = CanvasMcpActionArguments.Choice(call.Arguments, "action", "recordStart", "recordStop", "play", "stop", "pauseResume", "compositeStart", "compositeStop", "previous", "next", "addKeyframe");
            var actionIdentity = CaptureMcpTransportIdentity();
            int beforeImage = _currentImageId; int? beforeIndex = _keyframeManager?.CurrentKeyframeIndex;
            bool beforePaused = _playbackViewModel.IsPaused;
            int beforeCount = _keyframeManager == null ? 0 : (await _keyframeManager.GetKeyframesAsync(beforeImage)).Count;
            VerifyMcpTransportIdentity(actionIdentity);
            CheckMcpScreenChange(call.Arguments, ct);
            CanvasMcpActionArguments.CheckState(call.Arguments, await BuildMcpTransportStateAsync());
            VerifyMcpTransportIdentity(actionIdentity);
            ct.ThrowIfCancellationRequested();
            var e = new RoutedEventArgs();
            switch (action)
            {
                case "recordStart": if (!_playbackViewModel.IsRecording) await RecordButtonActionAsync(this, e); break;
                case "recordStop": if (_playbackViewModel.IsRecording) await RecordButtonActionAsync(this, e); break;
                case "play": if (!_playbackViewModel.IsPlaying) await PlaybackButtonActionAsync(this, e); break;
                case "stop": if (_playbackViewModel.IsPlaying) await PlaybackButtonActionAsync(this, e); break;
                case "pauseResume": await PauseButtonActionAsync(this, e); break;
                case "compositeStart": if ((_playbackServiceFactory.GetPlaybackService(PlaybackMode.Composite) as Services.Implementations.CompositePlaybackService)?.IsPlaying != true) await CompositeButtonActionAsync(this, e); break;
                case "compositeStop": await StopCompositePlaybackAsync(); break;
                case "previous": await PreviousKeyframeActionAsync(this, e); break;
                case "next": await NextKeyframeActionAsync(this, e); break;
                case "addKeyframe": await AddKeyframeActionAsync(this, e); break;
            }
            ct.ThrowIfCancellationRequested();
            bool compositePlaying = (_playbackServiceFactory.GetPlaybackService(PlaybackMode.Composite) as Services.Implementations.CompositePlaybackService)?.IsPlaying == true;
            bool applied = action switch
            {
                "recordStart" => _playbackViewModel.IsRecording, "recordStop" => !_playbackViewModel.IsRecording,
                "play" => _playbackViewModel.IsPlaying, "stop" => !_playbackViewModel.IsPlaying,
                "pauseResume" => _playbackViewModel.IsPaused != beforePaused,
                "compositeStart" => compositePlaying, "compositeStop" => !compositePlaying,
                "previous" or "next" => _currentImageId != beforeImage || _keyframeManager?.CurrentKeyframeIndex != beforeIndex,
                "addKeyframe" => _keyframeManager != null && (await _keyframeManager.GetKeyframesAsync(beforeImage)).Count > beforeCount,
                _ => false
            };
            return McpApplied(call.Tool, applied, await BuildMcpTransportStateAsync(), "原播放操作已调用并核对实际状态");
        }

        private object BuildMcpSplitState() => new { projectId = _currentTextProject?.Id, slideId = _currentSlide?.Id, mode = _currentSlide?.SplitMode, regionIndex = _selectedRegionIndex,
            displayMode = _splitImageDisplayMode.ToString(), images = _regionImagePaths.OrderBy(p => p.Key).Select(p => new { regionIndex = p.Key, path = p.Value }).ToArray(), canvas = McpSlides.Canvas() };
        private async Task<CanvasMcpToolResponse> ExecuteMcpSplitAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            RequireMcpCurrentFeatures(PremiumFeature.Slides, PremiumFeature.SplitImage);
            if (call.Tool == "get_split_state") return CanvasMcpToolResponse.Success(call.Tool, "已读取分割状态", McpSnapshot(BuildMcpSplitState()));
            CanvasMcpActionArguments.CheckState(call.Arguments, BuildMcpSplitState()); CheckMcpScreenChange(call.Arguments, ct);
            if (_currentSlide == null) throw new InvalidOperationException("请先打开幻灯片。");
            var target = _currentSlide;
            int projectId = target.ProjectId, slideId = target.Id;
            int selectedIndex = _selectedRegionIndex;
            string expectedPath = null;
            SplitImageDisplayMode? expectedDisplayMode = null;
            int? expectedMode = null;
            bool applied = true;
            if (call.Tool == "set_split_mode")
            { int mode = CanvasMcpActionArguments.OptionalInt(call.Arguments, "mode", -1, 0, 4); expectedMode = mode; await SetSplitModeAsync((ViewSplitMode)mode); }
            else if (call.Tool == "select_split_region")
            {
                int maximum = _currentSlide.SplitMode switch { 1 or 2 => 1, 3 => 3, 4 => 2, 0 => 0, _ => -1 };
                int index = CanvasMcpActionArguments.OptionalInt(call.Arguments, "regionIndex", -1, 0, maximum); selectedIndex = index; SelectRegion(index); applied = _selectedRegionIndex == index;
            }
            else if (call.Tool == "set_split_media")
            {
                var media = DatabaseManagerService.GetMediaFileById(CanvasMcpArguments.GetRequiredInt32(call.Arguments, "mediaId"));
                if (media?.FileType != FileType.Image || !File.Exists(media.Path)) throw new ArgumentException("请使用有效的已导入图片。");
                int index = _selectedRegionIndex;
                if (index < 0) throw new InvalidOperationException("请先选择分割区域。");
                expectedPath = media.Path;
                await LoadImageToSplitRegion(media.Path);
            }
            else if (call.Tool is "clear_split_region" or "set_split_image_path")
            {
                selectedIndex = CanvasMcpArguments.GetRequiredInt32(call.Arguments, "regionIndex");
                applied = await ApplyMcpSplitRegionAsync(call, ct);
            }
            else if (call.Tool == "set_split_display_mode")
            {
                string value = CanvasMcpActionArguments.Choice(call.Arguments, "mode", "FitCenter", "Stretch", "Fill", "FitTop");
                expectedDisplayMode = value is "Stretch" or "Fill" ? SplitImageDisplayMode.Fill : Enum.Parse<SplitImageDisplayMode>(value);
                await ApplySelectedSplitImageDisplayModeAsync(expectedDisplayMode.Value);
            }
            else throw new ArgumentException("未知分割操作。");
            ct.ThrowIfCancellationRequested();
            var stored = await _textProjectService.GetSlideByIdAsync(slideId);
            ct.ThrowIfCancellationRequested();
            applied &= stored?.ProjectId == projectId;
            if (call.Tool == "select_split_region")
                applied &= _currentSlide?.Id == slideId && _currentTextProject?.Id == projectId && _selectedRegionIndex == selectedIndex;
            if (expectedMode.HasValue) applied &= stored?.SplitMode == expectedMode.Value && string.IsNullOrEmpty(stored.SplitRegionsData);
            if (expectedPath != null)
            {
                var regions = JsonSerializer.Deserialize<List<SplitRegionData>>(stored?.SplitRegionsData ?? "[]") ?? new List<SplitRegionData>();
                applied &= regions.Any(r => r.RegionIndex == selectedIndex && string.Equals(r.ImagePath, expectedPath, StringComparison.OrdinalIgnoreCase));
            }
            if (expectedDisplayMode.HasValue)
                applied &= stored?.SplitStretchMode == expectedDisplayMode.Value && _splitImageDisplayModePreference == expectedDisplayMode.Value;
            var persistedState = new { projectId, slideId, mode = stored?.SplitMode,
                regionIndex = selectedIndex, displayMode = stored?.SplitStretchMode.ToString(),
                images = JsonSerializer.Deserialize<List<SplitRegionData>>(stored?.SplitRegionsData ?? "[]"),
                globalDisplayPreference = _splitImageDisplayModePreference.ToString(),
                editorSynchronized = _currentSlide?.Id == slideId && _currentTextProject?.Id == projectId };
            return McpApplied(call.Tool, applied, persistedState, expectedDisplayMode.HasValue
                ? "显示模式已落库回读，同时保存全局偏好" : "分割操作已落库回读核对");
        }

        private async Task<object> BuildMcpTransferStateAsync() => (await _textProjectService.GetAllProjectsAsync())
            .OrderBy(p => p.Id).Select(p => new { p.Id, p.Name, p.ModifiedTime }).ToArray();
        private async Task<CanvasMcpToolResponse> ExecuteMcpTransferAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            var state = await BuildMcpTransferStateAsync();
            if (call.Tool == "get_transfer_state") return CanvasMcpToolResponse.Success(call.Tool, "已读取项目库身份", McpSnapshot(state));
            CanvasMcpActionArguments.CheckState(call.Arguments, state); CheckMcpScreenChange(call.Arguments, ct); RequireMcpCurrentFeatures(PremiumFeature.Slides);
            string input = CanvasMcpActionArguments.Text(call.Arguments, "path", 2000, false); if (!Path.IsPathFullyQualified(input)) throw new ArgumentException("请提供绝对路径。");
            string path = Path.GetFullPath(input);
            using var db = new CanvasDbContext(DatabaseManagerService.GetDatabasePath());
            if (call.Tool == "import_slide_package")
            {
                if (!File.Exists(path) || !new[] { ".hdp", ".zip" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) || new FileInfo(path).Length > 1024L * 1024 * 1024) throw new ArgumentException("请使用有效的HD P/ZIP包（最多1GiB）。");
                var before = await db.TextProjects.Select(p => p.Id).ToArrayAsync(ct); var manager = new SlideImportManager(db); int imported = await manager.ImportProjectsAsync(path);
                var added = await db.TextProjects.Where(p => !before.Contains(p.Id)).Select(p => p.Id).ToArrayAsync(ct); LoadTextProjectsToTree();
                var data = new { imported, addedProjectIds = added, partial = imported != added.Length || manager.LastError != null, error = manager.LastError };
                return imported > 0 && manager.LastError == null ? CanvasMcpToolResponse.Success(call.Tool, "项目包已导入", data) : CanvasMcpToolResponse.Failure(call.Tool, "导入未完整完成，请核对已新增项目。", "import_incomplete", data);
            }
            if (call.Tool != "export_slide_package") throw new ArgumentException("未知导入导出操作。");
            if (Path.GetExtension(path).ToLowerInvariant() != ".hdp" || File.Exists(path)) throw new ArgumentException("导出使用新.hdp路径，保留已有文件。");
            int id = CanvasMcpActionArguments.OptionalInt(call.Arguments, "projectId", -1, 0, int.MaxValue); var exporter = new SlideExportManager(db);
            bool saved = id == 0 ? await exporter.ExportAllProjectsAsync(path) : await exporter.ExportProjectAsync(id, path);
            if (!saved || !File.Exists(path)) return CanvasMcpToolResponse.Failure(call.Tool, exporter.LastError ?? "导出未完成。", "export_failed");
            using var file = File.OpenRead(path); return CanvasMcpToolResponse.Success(call.Tool, "项目包已导出并核对", new { saved, path, length = file.Length, sha256 = Convert.ToHexString(SHA256.HashData(file)) });
        }
    }
}
