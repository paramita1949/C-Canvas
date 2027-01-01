using System;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.Services.OnlineScores;
using ImageColorChanger.Services.TextEditor.Application.Models;
using ImageColorChanger.UI.Controls;
using ImageColorChanger.Utils;
using WpfCanvas = System.Windows.Controls.Canvas;
using WpfPanel = System.Windows.Controls.Panel;
using MenuItem = System.Windows.Controls.MenuItem;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private readonly CanvasMcpScoreAuthoringService _canvasMcpAuthoring = new();
        private readonly CanvasMcpScoreEditingService _canvasMcpEditing = new();
        private readonly CanvasMcpScoreLibraryService _canvasMcpLibrary = new();
        private readonly SemaphoreSlim _canvasMcpBackgroundGate = new(1, 1);
        private StructuredScoreDocument _canvasMcpUndoDocument;
        private string _canvasMcpUndoAnchor, _canvasMcpUndoStateHash;

        private static string CanvasMcpNotationHash(string notation) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(notation ?? "")));

        private object[] GetCanvasMcpScoreFolders() => DatabaseManagerService.GetDbContext().Folders.ToList()
            .Where(folder => Directory.Exists(folder.Path) && !GetOnlineScoreStorageSettings().IsLibraryDirectory(folder.Path))
            .Select(folder => (object)new { id = folder.Id, name = folder.Name, path = folder.Path }).ToArray();

        private ImageColorChanger.Database.Models.Folder RequireCanvasMcpScoreFolder(JsonElement arguments)
        {
            int id = CanvasMcpArguments.GetRequiredInt32(arguments, "folderId");
            var folder = DatabaseManagerService.GetDbContext().Folders.FirstOrDefault(item => item.Id == id);
            if (folder == null || !Directory.Exists(folder.Path) || GetOnlineScoreStorageSettings().IsLibraryDirectory(folder.Path))
                throw new InvalidOperationException("目标必须是 get_score_folders 返回的已导入本地文件夹。");
            return folder;
        }

        private async Task<CanvasMcpToolResponse> PreviewCanvasMcpNewScoreAsync(string tool, JsonElement arguments, CancellationToken cancellationToken)
        {
            var folder = RequireCanvasMcpScoreFolder(arguments);
            string draftId = CanvasMcpArguments.GetOptionalString(arguments, "draftId");
            CanvasMcpPreviewImage image;
            if (!string.IsNullOrWhiteSpace(draftId))
            {
                int page = arguments.TryGetProperty("page", out _) ? CanvasMcpArguments.GetRequiredInt32(arguments, "page") : 1;
                image = _canvasMcpAuthoring.PreviewPage(_canvasMcpAuthoring.GetDraft(draftId, folder.Id, folder.Path), page);
            }
            else image = await _canvasMcpAuthoring.PreviewAsync(folder.Id, folder.Path,
                CanvasMcpArguments.GetRequiredString(arguments, "title"), CanvasMcpArguments.GetRequiredString(arguments, "notation"),
                CanvasMcpArguments.GetOptionalString(arguments, "layout", "Paginated"), cancellationToken);
            return CanvasMcpToolResponse.Success(tool, "草稿已预览，尚未新建正式歌谱；请核对音符、节奏与歌词后再保存。", image);
        }

        private async Task<CanvasMcpToolResponse> CreateCanvasMcpNewScoreAsync(string tool, JsonElement arguments, CancellationToken cancellationToken)
        {
            var folder = RequireCanvasMcpScoreFolder(arguments);
            var draft = _canvasMcpAuthoring.GetDraft(CanvasMcpArguments.GetRequiredString(arguments, "draftId"), folder.Id, folder.Path);
            string path = _canvasMcpAuthoring.Commit(draft, cancellationToken);
            var image = ImportManagerService.ImportSingleFileIntoFolder(path, folder.Id);
            if (image == null) return CanvasMcpToolResponse.Failure(tool, "谱文已新建但未登记；保留文件，重试同一草稿不会重复新建。", "score_register_failed",
                new { saved = true, path, draftId = draft.Id });
            ReloadProjectsPreservingTreeState(); LoadSearchScopes();
            bool requested = CanvasMcpArguments.GetOptionalBoolean(arguments, "openAfterCreate", false), opened = false;
            string notice = null;
            if (requested)
            {
                if (_projectionManager?.IsProjectionActive == true || IsCanvasMcpScoreEditorOpen())
                    notice = "已保存；现场投影或本地码谱编辑器正在使用，未自动切换画面。";
                else
                {
                    try
                    {
                        await HandleFileNodeClickAsync(new ProjectTreeItem { Id = image.Id, Name = image.Name, Path = image.Path,
                            Type = TreeItemType.File, FileType = image.FileType, RootFolderId = image.FolderId });
                        opened = _structuredScore?.Id == draft.Document.Id;
                    }
                    catch { opened = false; }
                    if (!opened) notice = "新谱已保存并登记，但显示未完成；请在本地文件树中打开检查。";
                }
            }
            string openLocation = $"文件 → {folder.Name} → {Path.GetFileNameWithoutExtension(path)}";
            return CanvasMcpToolResponse.Success(tool, $"已创建《{draft.Document.Title}》。保存位置：{path}。可在 {openLocation} 打开。", new
            { saved = true, registered = true, opened, path, id = draft.Document.Id, draftId = draft.Id,
                title = draft.Document.Title, pageCount = draft.Pages.Length, openLocation, notice });
        }

        private object BuildCanvasMcpScoreState() => _structuredScore == null ? null : new
        {
            id = _structuredScore.Id, title = _structuredScore.Title, notation = _structuredScore.Notation,
            notationSha256 = CanvasMcpNotationHash(_structuredScore.Notation), layout = _structuredScore.Layout.ToString(),
            stateSha256 = CanvasMcpScoreEditingService.StateHash(_structuredScore),
            renderStyle = _structuredScore.EffectiveRenderStyle, pageLines = _structuredScore.PageLines,
            pageLinesManual = _structuredScore.PageLinesManual, combinedPageLines = _structuredScore.CombinedPageLines,
            combinedPageLinesManual = _structuredScore.CombinedPageLinesManual,
            presets = StructuredScoreRenderStyle.Presets,
            page = _structuredScore.Page + 1, pageCount = _structuredScorePages?.Count ?? 0,
            canCombine = _structuredCurrentView?.CanCombine == true,
            showingReferenceImage = _structuredShowingImage, editorOpen = IsCanvasMcpScoreEditorOpen()
        };

        private bool IsCanvasMcpScoreEditorOpen() => _scoreCanvas != null || _scoreCanvasPreparing != null ||
            OwnedWindows.OfType<StructuredScoreEditorWindow>().Any();

        private StructuredScoreDocument RequireCanvasMcpScore(JsonElement arguments)
        {
            if (_structuredScore == null || _structuredScoreAnchor != _imagePath || _structuredShowingImage)
                throw new InvalidOperationException("请先在主窗口打开要编辑的码谱，不能操作原图模式。");
            if (CanvasMcpArguments.GetRequiredString(arguments, "id") != _structuredScore.Id)
                throw new InvalidOperationException("当前歌谱已切换，请重新读取状态。");
            if (IsCanvasMcpScoreEditorOpen()) throw new InvalidOperationException("本地码谱编辑器正在使用，请先保存并关闭，避免覆盖草稿。");
            var copy = CloneStructuredScore(_structuredScore);
            copy.OriginPath = _structuredScoreAnchor;
            return copy;
        }

        private CanvasMcpScoreFile[] GetCanvasMcpScoreCatalog() => DatabaseManagerService.GetDbContext().MediaFiles.ToList()
            .Where(f => CanvasMcpScoreLibraryService.IsCandidate(f.Path))
            .Select(f => new CanvasMcpScoreFile(f.Id, f.FolderId, f.Name, f.Path)).ToArray();

        private static bool IsCanvasMcpBackground(JsonElement arguments) => arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("path", out _);

        private async Task<CanvasMcpToolResponse> ListCanvasMcpScoresAsync(string tool, JsonElement arguments, CancellationToken ct)
        {
            if (arguments.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) arguments = JsonSerializer.SerializeToElement(new { });
            if (arguments.ValueKind != JsonValueKind.Object) throw new ArgumentException("arguments必须是对象。");
            var catalog = GetCanvasMcpScoreCatalog();
            string query = CanvasMcpArguments.GetOptionalString(arguments, "query");
            int? folder = arguments.TryGetProperty("folderId", out _) ? CanvasMcpArguments.GetRequiredInt32(arguments, "folderId") : null;
            int offset = arguments.TryGetProperty("offset", out _) ? CanvasMcpArguments.GetRequiredInt32(arguments, "offset") : 0;
            bool data = CanvasMcpArguments.GetOptionalBoolean(arguments, "includeData", false);
            int limit = arguments.TryGetProperty("limit", out _) ? CanvasMcpArguments.GetRequiredInt32(arguments, "limit") : data ? 20 : 50;
            return CanvasMcpToolResponse.Success(tool, "已读取码谱目录；可按path后台操作，无需打开。",
                await Task.Run(() => _canvasMcpLibrary.List(catalog, query, folder, offset, limit, data, ct), ct));
        }

        private async Task<CanvasMcpToolResponse> GetCanvasMcpScoreStateAsync(string tool, JsonElement arguments, CancellationToken ct)
        {
            if (!IsCanvasMcpBackground(arguments)) return CanvasMcpToolResponse.Success(tool, "已获取当前码谱", BuildCanvasMcpScoreState());
            var catalog = GetCanvasMcpScoreCatalog();
            string path = CanvasMcpArguments.GetRequiredString(arguments, "path");
            bool full = CanvasMcpArguments.GetOptionalBoolean(arguments, "includeDocument", false);
            var data = await Task.Run(() => _canvasMcpLibrary.State(_canvasMcpLibrary.Read(catalog, path), full), ct);
            return CanvasMcpToolResponse.Success(tool, "已从文件读取码谱，未打开、未切换画面。", data);
        }

        private async Task<CanvasMcpToolResponse> RunCanvasMcpBackgroundScoreAsync(string tool, JsonElement arguments, CancellationToken ct)
        {
            string path = Path.GetFullPath(CanvasMcpArguments.GetRequiredString(arguments, "path"));
            var catalog = GetCanvasMcpScoreCatalog();
            var entry = CanvasMcpScoreLibraryService.Resolve(catalog, path);
            bool write = tool is "set_structured_score_notation" or "set_structured_score_layout" or "commit_structured_score_edit" or "undo_structured_score_edit";
            bool HasKeyframes() => DatabaseManagerService.GetDbContext().Keyframes.Any(k => k.ImageId == entry.MediaId);
            void GuardWrite()
            {
                if (!write) return;
                CanvasMcpScoreLibraryService.EnsureWriteAllowed(path, _imagePath, _structuredScoreAnchor, IsCanvasMcpScoreEditorOpen(), HasKeyframes());
            }
            GuardWrite();
            await _canvasMcpBackgroundGate.WaitAsync(ct);
            bool writing = false;
            try
            {
                if (write) { await _structuredWriteGate.WaitAsync(ct); writing = true; GuardWrite(); }
                var original = await Task.Run(() => _canvasMcpLibrary.Read(catalog, path), ct);
                if (CanvasMcpArguments.GetRequiredString(arguments, "id") != original.Document.Id)
                    throw new InvalidOperationException("目标码谱身份已变化，请重新读取状态。");
                _canvasMcpLibrary.Check(original, CanvasMcpArguments.GetRequiredString(arguments, "expectedStateSha256"),
                    CanvasMcpArguments.GetRequiredString(arguments, "expectedFileSha256"));
                if (tool == "get_structured_score_canvas")
                    return CanvasMcpToolResponse.Success(tool, "已读取后台码谱画布，未切换主画面。",
                        await Task.Run(() => _canvasMcpEditing.GetCanvas(original.Document, arguments, ct), ct));
                if (tool is "preview_structured_score_edit" or "preview_structured_score_canvas_edit" or "show_structured_score_page")
                    return CanvasMcpToolResponse.Success(tool, "已生成后台预览，未保存、未切换主画面。",
                        await Task.Run(() => tool == "preview_structured_score_canvas_edit" ? _canvasMcpEditing.PreviewCanvas(original.Document, arguments, ct) :
                            _canvasMcpEditing.PreviewEdit(original.Document, arguments, ct), ct));
                StructuredScoreDocument modified;
                string draftId = null;
                if (tool == "commit_structured_score_edit")
                {
                    if (!CanvasMcpArguments.GetOptionalBoolean(arguments, "confirm", false))
                        return CanvasMcpToolResponse.Failure(tool, "请先核对预览并明确确认应用。", "confirmation_required");
                    draftId = CanvasMcpArguments.GetRequiredString(arguments, "draftId");
                    modified = _canvasMcpEditing.GetDocument(original.Document, original.StateSha256, draftId);
                }
                else if (tool == "undo_structured_score_edit") modified = null;
                else
                {
                    modified = _canvasMcpEditing.GetDocument(original.Document, original.StateSha256);
                    if (tool == "set_structured_score_notation")
                    {
                        if (!string.Equals(CanvasMcpArguments.GetRequiredString(arguments, "expectedNotationSha256"), CanvasMcpNotationHash(original.Document.Notation), StringComparison.OrdinalIgnoreCase))
                            return CanvasMcpToolResponse.Failure(tool, "谱文已变化，请先读取最新状态。", "score_conflict");
                        modified.Notation = CanvasMcpArguments.GetRequiredString(arguments, "notation");
                        if (modified.Notation != original.Document.Notation)
                        {
                            // Saved canvas slots remain available for undo; their notation hash no longer matches.
                            modified.PageLines = null; modified.PageLinesManual = false; modified.PageLinesGeometryKey = null;
                            modified.CombinedPageLines = null; modified.CombinedPageLinesManual = false; modified.CombinedPageLinesGeometryKey = null;
                        }
                    }
                    else if (tool == "set_structured_score_layout")
                    {
                        string value = CanvasMcpArguments.GetRequiredString(arguments, "layout");
                        if (!Enum.TryParse<StructuredScoreLayout>(value, false, out var layout) || !Enum.IsDefined(layout)) throw new ArgumentException("layout无效。");
                        modified.Layout = layout; modified.Page = 0;
                    }
                    else throw new ArgumentException("不支持的后台操作。");
                }
                // Recheck the live target after rendering, before entering the native atomic file write.
                GuardWrite();
                Action guard = () => Dispatcher.Invoke(GuardWrite);
                var saved = await Task.Run(() => tool == "undo_structured_score_edit" ? _canvasMcpLibrary.Undo(catalog, original, ct, guard) :
                    _canvasMcpLibrary.Save(catalog, original, modified, ct, guard), ct);
                if (draftId != null) _canvasMcpEditing.Remove(draftId);
                // Cache keys contain file identity; invalidate any prepared view for this file, never refresh the live scene.
                if (string.Equals(_structuredPreparedAnchor, path, StringComparison.OrdinalIgnoreCase))
                { _structuredPreparedAnchor = null; _structuredPreparedView = null; }
                return CanvasMcpToolResponse.Success(tool, tool == "undo_structured_score_edit" ? "已撤销该文件最近一次后台修改，主画面保持。" :
                    "码谱已后台保存，主画面和投影保持；可撤销本次修改。", _canvasMcpLibrary.State(saved));
            }
            finally { if (writing) _structuredWriteGate.Release(); _canvasMcpBackgroundGate.Release(); }
        }

        private async Task<CanvasMcpToolResponse> SetCanvasMcpScoreNotationAsync(string tool, JsonElement arguments, CancellationToken cancellationToken)
        {
            if (IsCanvasMcpBackground(arguments)) return await RunCanvasMcpBackgroundScoreAsync(tool, arguments, cancellationToken);
            var document = RequireCanvasMcpScore(arguments);
            string expected = CanvasMcpArguments.GetRequiredString(arguments, "expectedNotationSha256");
            if (!string.Equals(expected, CanvasMcpNotationHash(document.Notation), StringComparison.OrdinalIgnoreCase))
                return CanvasMcpToolResponse.Failure(tool, "谱文已变化，请先读取最新状态。", "score_conflict");
            document.Notation = CanvasMcpArguments.GetRequiredString(arguments, "notation");
            document.Validate(); cancellationToken.ThrowIfCancellationRequested();
            return await ApplyStructuredScoreAsync(document)
                ? CanvasMcpToolResponse.Success(tool, "谱文已保存并调用主程序渲染", BuildCanvasMcpScoreState())
                : CanvasMcpToolResponse.Failure(tool, "未完成谱文保存 / 显示，请检查本地状态和关键帧限制。", "score_apply_failed");
        }

        private async Task<CanvasMcpToolResponse> SetCanvasMcpScoreLayoutAsync(string tool, JsonElement arguments, CancellationToken cancellationToken)
        {
            if (IsCanvasMcpBackground(arguments)) return await RunCanvasMcpBackgroundScoreAsync(tool, arguments, cancellationToken);
            var document = RequireCanvasMcpScore(arguments);
            string value = CanvasMcpArguments.GetRequiredString(arguments, "layout");
            if (!Enum.TryParse<StructuredScoreLayout>(value, false, out var layout) || !Enum.IsDefined(layout))
                throw new ArgumentException("layout 必须为 Paginated、Combined 或 LongPage。");
            if (layout == StructuredScoreLayout.Combined && _structuredCurrentView?.CanCombine != true)
                return CanvasMcpToolResponse.Failure(tool, "此谱当前不能合页。", "cannot_combine");
            document.Layout = layout; document.Page = 0; cancellationToken.ThrowIfCancellationRequested();
            return await ApplyStructuredScoreAsync(document)
                ? CanvasMcpToolResponse.Success(tool, "版式已应用", BuildCanvasMcpScoreState())
                : CanvasMcpToolResponse.Failure(tool, "未完成版式切换。", "score_apply_failed");
        }

        private async Task<CanvasMcpToolResponse> ShowCanvasMcpScorePageAsync(string tool, JsonElement arguments, CancellationToken cancellationToken)
        {
            if (IsCanvasMcpBackground(arguments)) return await RunCanvasMcpBackgroundScoreAsync(tool, arguments, cancellationToken);
            RequireCanvasMcpScore(arguments);
            int page = CanvasMcpArguments.GetRequiredInt32(arguments, "page");
            cancellationToken.ThrowIfCancellationRequested();
            return await TryShowStructuredScorePageAsync(page - 1)
                ? CanvasMcpToolResponse.Success(tool, "已显示指定页", BuildCanvasMcpScoreState())
                : CanvasMcpToolResponse.Failure(tool, "翻页失败：检查页码（从 1 开始）、版式和本地状态。", "score_page_failed");
        }

        private async Task<CanvasMcpToolResponse> PreviewCanvasMcpScoreEditAsync(string tool, JsonElement arguments, CancellationToken ct, bool canvas)
        {
            if (IsCanvasMcpBackground(arguments)) return await RunCanvasMcpBackgroundScoreAsync(tool, arguments, ct);
            var current = RequireCanvasMcpScore(arguments);
            var image = await Task.Run(() => canvas ? _canvasMcpEditing.PreviewCanvas(current, arguments, ct) :
                _canvasMcpEditing.PreviewEdit(current, arguments, ct), ct);
            return CanvasMcpToolResponse.Success(tool, "已生成修改预览，未保存、未切换主画面；确认后再应用。", image);
        }

        private async Task<CanvasMcpToolResponse> GetCanvasMcpScoreCanvasAsync(string tool, JsonElement arguments, CancellationToken ct)
        {
            if (IsCanvasMcpBackground(arguments)) return await RunCanvasMcpBackgroundScoreAsync(tool, arguments, ct);
            var current = RequireCanvasMcpScore(arguments);
            var data = await Task.Run(() => _canvasMcpEditing.GetCanvas(current, arguments, ct), ct);
            return CanvasMcpToolResponse.Success(tool, "已读取本页真实元素与页面坐标，未修改。", data);
        }

        private bool CanvasMcpGeometryHasKeyframes() => _currentImageId > 0 &&
            DatabaseManagerService.GetDbContext().Keyframes.Any(k => k.ImageId == _currentImageId);

        private async Task<CanvasMcpToolResponse> CommitCanvasMcpScoreEditAsync(string tool, JsonElement arguments, CancellationToken ct)
        {
            if (IsCanvasMcpBackground(arguments)) return await RunCanvasMcpBackgroundScoreAsync(tool, arguments, ct);
            var current = RequireCanvasMcpScore(arguments);
            if (!CanvasMcpArguments.GetOptionalBoolean(arguments, "confirm", false))
                return CanvasMcpToolResponse.Failure(tool, "请先核对预览并明确确认应用。", "confirmation_required");
            string draftId = CanvasMcpArguments.GetRequiredString(arguments, "draftId");
            var document = _canvasMcpEditing.GetDocument(current, CanvasMcpArguments.GetRequiredString(arguments, "expectedStateSha256"), draftId);
            if (CanvasMcpGeometryHasKeyframes()) return CanvasMcpToolResponse.Failure(tool,
                "当前歌谱已有关键帧，修改排版或画布前请先处理旧坐标。", "score_keyframes_locked");
            ct.ThrowIfCancellationRequested(); string anchor = _structuredScoreAnchor;
            if (!await ApplyStructuredScoreAsync(document)) return CanvasMcpToolResponse.Failure(tool,
                "未完成修改保存，请检查本地状态；草稿保留。", "score_apply_failed");
            _canvasMcpEditing.Remove(draftId);
            if (_structuredScoreAnchor == anchor && _structuredScore?.Id == current.Id)
            {
                _canvasMcpUndoDocument = current; _canvasMcpUndoAnchor = anchor;
                _canvasMcpUndoStateHash = CanvasMcpScoreEditingService.StateHash(_structuredScore);
            }
            return CanvasMcpToolResponse.Success(tool, "修改已保存并通过主程序渲染，可撤销本次应用。", BuildCanvasMcpScoreState());
        }

        private async Task<CanvasMcpToolResponse> UndoCanvasMcpScoreEditAsync(string tool, JsonElement arguments, CancellationToken ct)
        {
            if (IsCanvasMcpBackground(arguments)) return await RunCanvasMcpBackgroundScoreAsync(tool, arguments, ct);
            var current = RequireCanvasMcpScore(arguments);
            string expected = CanvasMcpArguments.GetRequiredString(arguments, "expectedStateSha256");
            CanvasMcpScoreEditingService.CheckState(current, expected);
            if (_canvasMcpUndoDocument == null || _canvasMcpUndoAnchor != _structuredScoreAnchor ||
                _canvasMcpUndoDocument.Id != current.Id || _canvasMcpUndoStateHash != CanvasMcpScoreEditingService.StateHash(current))
                return CanvasMcpToolResponse.Failure(tool, "没有可撤销的本次MCP修改，或之后已有新编辑。", "score_undo_conflict");
            if (CanvasMcpGeometryHasKeyframes()) return CanvasMcpToolResponse.Failure(tool, "已有关键帧，未改变排版坐标。", "score_keyframes_locked");
            ct.ThrowIfCancellationRequested();
            var restored = CloneStructuredScore(_canvasMcpUndoDocument);
            // Undo writes against the currently saved notation, not the pre-edit version.
            // Keep native optimistic concurrency protection rather than bypassing it.
            restored.ExpectedNotation = current.Notation;
            if (!await ApplyStructuredScoreAsync(restored))
                return CanvasMcpToolResponse.Failure(tool, "撤销保存未完成，撤销记录保留。", "score_apply_failed");
            _canvasMcpUndoDocument = null;
            return CanvasMcpToolResponse.Success(tool, "已撤销最近一次MCP应用，并重新保存、渲染。", BuildCanvasMcpScoreState());
        }
    }
}
