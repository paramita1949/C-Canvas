using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using ImageColorChanger.Core;
using ImageColorChanger.Services.Automation;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private object BuildMcpBibleState() => new
        {
            active = _isBibleMode, bookId = _currentBook, chapter = _currentChapter, verse = _currentVerse,
            databaseFile = _configManager.BibleDatabaseFileName, version = _configManager.BibleVersion,
            availableVersions = new[] { new { databaseFile = "bible.db", name = "和合本" }, new { databaseFile = "hehebenfanti.db", name = "和合本繁体" } },
            verses = _mergedVerses.Select(v => new { v.Id, v.Book, v.Chapter, v.Verse, v.Scripture, v.IsHighlighted }).ToArray(),
            historyLocked = _historySlots.Any(h => h.IsLocked), projectionLocked = _isProjectionLocked,
            projectionActive = _projectionManager?.IsProjectionActive == true,
            style = new { fontFamily = _configManager.BibleFontFamily, fontSize = _configManager.BibleFontSize, lineHeight = _configManager.BibleLineHeight,
                backgroundColor = _configManager.BibleBackgroundColor, textColor = _configManager.BibleTextColor, verseNumberColor = _configManager.BibleVerseNumberColor }
        };
        private void CheckMcpBibleChange(JsonElement args, CancellationToken ct)
        {
            CheckMcpScreenChange(args, ct);
            if (_historySlots.Any(h => h.IsLocked)) throw new InvalidOperationException("圣经历史记录已锁定，请先结束锁定再调整显示。");
        }
        private async Task<CanvasMcpToolResponse> ExecuteMcpBibleAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            var args = call.Arguments; ct.ThrowIfCancellationRequested();
            if (_bibleService == null) throw new InvalidOperationException("圣经服务尚未就绪。");
            if (call.Tool == "list_bible_books") return CanvasMcpToolResponse.Success(call.Tool, "已读取书卷", BibleBookConfig.Books.Select(b => new
                { id = b.BookId, b.Name, b.ShortName, chapterCount = _bibleService.GetChapterCount(b.BookId) }).ToArray());
            if (call.Tool == "get_bible_state") return CanvasMcpToolResponse.Success(call.Tool, "已读取圣经状态", McpSnapshot(BuildMcpBibleState()));
            string database = _configManager.BibleDatabaseFileName;
            if (call.Tool == "search_bible")
            {
                string query = CanvasMcpActionArguments.Text(args, "query", 200, false);
                int? bookId = McpHas(args, "bookId") ? CanvasMcpActionArguments.OptionalInt(args, "bookId", 1, 1, 66) : null;
                int offset = CanvasMcpActionArguments.OptionalInt(args, "offset", 0, 0, int.MaxValue), limit = CanvasMcpActionArguments.OptionalInt(args, "limit", 50, 1, 100);
                bool pinyin = McpHas(args, "pinyin") && CanvasMcpActionArguments.Boolean(args, "pinyin");
                var found = pinyin ? await _bibleService.SearchVersesByPinyinAsync(query, bookId) : await _bibleService.SearchVersesAsync(query, bookId);
                ct.ThrowIfCancellationRequested();
                if (database != _configManager.BibleDatabaseFileName) throw new InvalidOperationException("查询期间译本已变化，请重新查询。");
                var rows = found.Skip(offset).Take(limit).ToArray();
                return CanvasMcpToolResponse.Success(call.Tool, "已查询经文", new { databaseFile = database, results = rows, total = found.Count, offset, nextOffset = offset + rows.Length < found.Count ? (int?)(offset + rows.Length) : null });
            }
            if (call.Tool is "read_bible_passage" or "show_bible_passage")
            {
                int book = CanvasMcpActionArguments.OptionalInt(args, "bookId", 0, 1, 66);
                int chapter = CanvasMcpActionArguments.OptionalInt(args, "chapter", 0, 1, _bibleService.GetChapterCount(book));
                int count = await _bibleService.GetVerseCountAsync(book, chapter);
                int first = CanvasMcpActionArguments.OptionalInt(args, "startVerse", 1, 1, count);
                int last = CanvasMcpActionArguments.OptionalInt(args, "endVerse", first, first, count);
                var verses = await _bibleService.GetVerseRangeAsync(book, chapter, first, last);
                ct.ThrowIfCancellationRequested();
                if (database != _configManager.BibleDatabaseFileName) throw new InvalidOperationException("查询期间译本已变化，请重新查询。");
                if (call.Tool == "read_bible_passage") return CanvasMcpToolResponse.Success(call.Tool, "已后台读取经文", new { databaseFile = database, bookId = book, chapter, startVerse = first, endVerse = last, verses });
                CanvasMcpActionArguments.CheckState(args, BuildMcpBibleState()); CheckMcpBibleChange(args, ct);
                if (_isLyricsMode) throw new InvalidOperationException("当前处于歌词编辑，请先退出歌词编辑再切换。");
                if (TextEditorPanel.Visibility == Visibility.Visible) await AutoExitTextEditorIfNeededAsync();
                if (!_isBibleMode || BibleVerseScrollViewer.Visibility != Visibility.Visible) await ToggleBibleViewAsync();
                await LoadVerseRangeAsync(book, chapter, first, last);
                return McpApplied(call.Tool, _isBibleMode && _mergedVerses.Select(v => v.Id).SequenceEqual(verses.Select(v => v.Id)), BuildMcpBibleState(), "经文已显示");
            }
            CanvasMcpActionArguments.CheckState(args, BuildMcpBibleState()); CheckMcpBibleChange(args, ct);
            if (call.Tool == "highlight_bible_verse")
            {
                int id = CanvasMcpArguments.GetRequiredInt32(args, "verseId");
                bool selected = CanvasMcpActionArguments.Boolean(args, "selected");
                var verse = _mergedVerses.SingleOrDefault(v => v.Id == id) ?? throw new ArgumentException("经文不在当前显示范围内。");
                foreach (var item in _mergedVerses) item.IsHighlighted = selected && item.Id == id;
                ApplyVerseStyles(); if (_projectionManager?.IsProjectionActive == true) RenderBibleToProjection();
                return McpApplied(call.Tool, verse.IsHighlighted == selected, BuildMcpBibleState(), "经文高亮已更新");
            }
            if (call.Tool == "set_bible_version")
            {
                string file = CanvasMcpActionArguments.Choice(args, "databaseFile", "bible.db", "hehebenfanti.db");
                string path = Path.Combine(Path.GetDirectoryName(GetBibleDbFilePath()), file);
                if (!File.Exists(path)) throw new InvalidOperationException("此译本数据库尚未安装。");
                await ApplyBibleVersionAsync(file, file == "bible.db" ? "和合本" : "和合本繁体");
                UpdateBibleVersionRadioButtons();
                return McpApplied(call.Tool, _configManager.BibleDatabaseFileName == file, BuildMcpBibleState(), "译本已切换");
            }
            if (call.Tool != "set_bible_style") throw new ArgumentException("未知圣经操作。");
            // 全部值先验证，之后才使用原配置字段，避免格式错误造成部分写入。
            string font = McpHas(args, "fontFamily") ? CanvasMcpActionArguments.Text(args, "fontFamily", 200, false) : _configManager.BibleFontFamily;
            double size = McpHas(args, "fontSize") ? CanvasMcpActionArguments.Number(args, "fontSize", 10, 200) : _configManager.BibleFontSize;
            double line = McpHas(args, "lineHeight") ? CanvasMcpActionArguments.Number(args, "lineHeight", 10, 400) : _configManager.BibleLineHeight;
            string background = McpHas(args, "backgroundColor") ? CanvasMcpActionArguments.Text(args, "backgroundColor", 64, false) : _configManager.BibleBackgroundColor;
            string text = McpHas(args, "textColor") ? CanvasMcpActionArguments.Text(args, "textColor", 64, false) : _configManager.BibleTextColor;
            string number = McpHas(args, "verseNumberColor") ? CanvasMcpActionArguments.Text(args, "verseNumberColor", 64, false) : _configManager.BibleVerseNumberColor;
            _ = System.Windows.Media.ColorConverter.ConvertFromString(background); _ = System.Windows.Media.ColorConverter.ConvertFromString(text); _ = System.Windows.Media.ColorConverter.ConvertFromString(number);
            _configManager.BibleFontFamily = font; _configManager.BibleFontSize = size; _configManager.BibleLineHeight = line;
            _configManager.BibleBackgroundColor = background; _configManager.BibleTextColor = text; _configManager.BibleVerseNumberColor = number;
            ApplyBibleSettings(); if (_projectionManager?.IsProjectionActive == true && _isBibleMode) RenderBibleToProjection();
            return McpApplied(call.Tool, true, BuildMcpBibleState(), "圣经样式已保存并应用");
        }
    }
}
