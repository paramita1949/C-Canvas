using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Database;
using ImageColorChanger.Managers;
using ImageColorChanger.Services.Automation;
using Microsoft.EntityFrameworkCore;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private object BuildMcpMediaStableState() => new
        {
            mediaId = _currentImageId, path = _imagePath ?? "", view = _currentViewMode.ToString(),
            playingPath = _videoPlayerManager?.CurrentMediaPath ?? "",
            playing = _videoPlayerManager?.IsPlaying == true, paused = _videoPlayerManager?.IsPaused == true,
            playlistCount = _videoPlayerManager?.PlaylistCount ?? 0, playlistIndex = _videoPlayerManager?.CurrentIndex ?? -1,
            playMode = _videoPlayerManager?.CurrentPlayMode.ToString(), volume = _videoPlayerManager?.GetVolume(),
            projectionActive = _projectionManager?.IsProjectionActive == true, projectionLocked = _isProjectionLocked
        };
        private object BuildMcpMediaState() => new
        {
            state = BuildMcpMediaStableState(), stateSha256 = CanvasMcpActionArguments.Hash(BuildMcpMediaStableState()),
            progress = new { position = _videoPlayerManager?.GetPosition(), timeMs = _videoPlayerManager?.GetTime(), lengthMs = _videoPlayerManager?.GetLength() }
        };

        private async Task<CanvasMcpToolResponse> ExecuteMcpMediaAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            var args = call.Arguments; ct.ThrowIfCancellationRequested();
            if (call.Tool == "get_media_state") return CanvasMcpToolResponse.Success(call.Tool, "已读取媒体状态", BuildMcpMediaState());
            if (call.Tool is "list_media_folders" or "list_media_files")
            {
                using var db = new CanvasDbContext(DatabaseManagerService.GetDatabasePath());
                string query = CanvasMcpArguments.GetOptionalString(args, "query");
                int offset = CanvasMcpActionArguments.OptionalInt(args, "offset", 0, 0, int.MaxValue);
                int limit = CanvasMcpActionArguments.OptionalInt(args, "limit", 50, 1, 100);
                if (call.Tool == "list_media_folders")
                {
                    var folders = db.Folders.AsNoTracking().Where(f => f.Name.Contains(query));
                    int total = await folders.CountAsync(ct);
                    var rows = await folders.OrderBy(f => f.OrderIndex).ThenBy(f => f.Id).Skip(offset).Take(limit)
                        .Select(f => new { f.Id, f.Name, f.Path, f.AutoColorEffect, f.VideoPlayMode }).ToArrayAsync(ct);
                    return CanvasMcpToolResponse.Success(call.Tool, "已读取导入目录", new { folders = rows, total, offset, nextOffset = offset + rows.Length < total ? (int?)(offset + rows.Length) : null });
                }
                var files = db.MediaFiles.AsNoTracking().Where(m => m.Name.Contains(query));
                if (McpHas(args, "folderId"))
                {
                    int folder = CanvasMcpActionArguments.OptionalInt(args, "folderId", 0, 0, int.MaxValue);
                    if (folder == 0) files = files.Where(m => m.FolderId == null);
                    else files = files.Where(m => m.FolderId == folder || m.FolderImages.Any(f => f.FolderId == folder && !f.IsHidden));
                }
                if (McpHas(args, "fileType"))
                { string type = CanvasMcpActionArguments.Choice(args, "fileType", "image", "video", "audio"); files = files.Where(m => m.FileTypeString == type); }
                int totalFiles = await files.CountAsync(ct);
                var page = await files.OrderBy(m => m.OrderIndex).ThenBy(m => m.Id).Skip(offset).Take(limit)
                    .Select(m => new { m.Id, m.Name, m.Path, m.FolderId, type = m.FileTypeString }).ToArrayAsync(ct);
                return CanvasMcpToolResponse.Success(call.Tool, "已读取导入素材", new { files = page, total = totalFiles, offset, nextOffset = offset + page.Length < totalFiles ? (int?)(offset + page.Length) : null });
            }
            CanvasMcpActionArguments.CheckState(args, BuildMcpMediaStableState());
            CanvasMcpActionArguments.Confirm(args);
            if (call.Tool == "open_media")
            {
                CheckMcpScreenChange(args, ct);
                int id = CanvasMcpArguments.GetRequiredInt32(args, "mediaId");
                var file = DatabaseManagerService.GetMediaFileById(id) ?? throw new ArgumentException("素材不在导入目录中。");
                if (!File.Exists(file.Path)) throw new InvalidOperationException("素材文件已缺失。");
                if (IsInSplitMode()) throw new InvalidOperationException("当前处于分割编辑，请先结束分割选择。");
                await HandleFileNodeClickAsync(new ProjectTreeItem { Id = file.Id, Name = file.Name, Path = file.Path, FileType = file.FileType, Type = TreeItemType.File });
                return McpApplied(call.Tool, _currentImageId == id && string.Equals(_imagePath, file.Path, StringComparison.OrdinalIgnoreCase), BuildMcpMediaStableState(), "已打开导入素材");
            }
            if (_videoPlayerManager == null || string.IsNullOrWhiteSpace(_videoPlayerManager.CurrentMediaPath))
                return CanvasMcpToolResponse.Failure(call.Tool, "当前没有加载视频或音频，请先打开素材。", "no_active_media", BuildMcpMediaState());
            bool applied;
            switch (call.Tool)
            {
                case "control_media":
                    string action = CanvasMcpActionArguments.Choice(args, "action", "play", "pause", "stop", "previous", "next");
                    if (action == "play") applied = _videoPlayerManager.Play();
                    else if (action == "pause") { _videoPlayerManager.Pause(); applied = _videoPlayerManager.IsPaused; }
                    else if (action == "stop") { _videoPlayerManager.Stop(); applied = !_videoPlayerManager.IsPlaying; }
                    else applied = action == "previous" ? _videoPlayerManager.PlayPrevious() : _videoPlayerManager.PlayNext();
                    break;
                case "seek_media":
                    float position = (float)CanvasMcpActionArguments.Number(args, "position", 0, 1);
                    if (_videoPlayerManager.GetLength() <= 0) throw new InvalidOperationException("当前媒体时长尚未就绪。");
                    _videoPlayerManager.SetPosition(position); applied = Math.Abs(_videoPlayerManager.GetPosition() - position) <= .02;
                    break;
                case "set_media_volume":
                    int volume = CanvasMcpActionArguments.OptionalInt(args, "volume", -1, 0, 100);
                    _videoPlayerManager.SetVolume(volume); VolumeSlider.Value = volume; applied = _videoPlayerManager.GetVolume() == volume;
                    break;
                case "set_media_play_mode":
                    var mode = Enum.Parse<PlayMode>(CanvasMcpActionArguments.Choice(args, "mode", "Random", "LoopOne", "LoopAll"));
                    ApplyMediaPlayMode(mode); applied = _videoPlayerManager.CurrentPlayMode == mode;
                    break;
                default: throw new ArgumentException("未知媒体操作。");
            }
            return McpApplied(call.Tool, applied, BuildMcpMediaStableState(), "已执行媒体操作");
        }
    }
}
