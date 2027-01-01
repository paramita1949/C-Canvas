using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Core;
using ImageColorChanger.Database;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.Services.Licensing;
using ImageColorChanger.Services.TextEditor.Application;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private CanvasDbContext CreateMcpSlideBibleContext() => new(DatabaseManagerService.GetDatabasePath());
        private static Dictionary<string, string> BibleStyleValues(BibleTextInsertConfig c)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            void Put(string k, object v) => result[k] = Convert.ToString(v, CultureInfo.CurrentCulture);
            void Text(string prefix, float size, string color, bool bold)
            { Put(prefix + "_size", size); Put(prefix + "_color", color); Put(prefix + "_bold", bold ? "1" : "0"); }
            Put("style", (int)c.Style); Put("font_family", c.FontFamily);
            Text("title", c.TitleStyle.FontSize, c.TitleStyle.ColorHex, c.TitleStyle.IsBold);
            Text("verse", c.VerseStyle.FontSize, c.VerseStyle.ColorHex, c.VerseStyle.IsBold);
            Text("verse_number", c.VerseNumberStyle.FontSize, c.VerseNumberStyle.ColorHex, c.VerseNumberStyle.IsBold);
            Put("verse_spacing", c.VerseStyle.VerseSpacing); Put("auto_hide_navigation", c.AutoHideNavigationAfterInsert ? "1" : "0");
            Put("popup_position", c.PopupPosition.ToString()); Put("popup_font_family", c.PopupFontFamily);
            Put("popup_title_format", (int)c.PopupTitleFormat);
            Text("popup_title", c.PopupTitleStyle.FontSize, c.PopupTitleStyle.ColorHex, c.PopupTitleStyle.IsBold);
            Text("popup_verse", c.PopupVerseStyle.FontSize, c.PopupVerseStyle.ColorHex, c.PopupVerseStyle.IsBold);
            Text("popup_verse_number", c.PopupVerseNumberStyle.FontSize, c.PopupVerseNumberStyle.ColorHex, c.PopupVerseNumberStyle.IsBold);
            Put("popup_verse_spacing", c.PopupVerseStyle.VerseSpacing); Put("popup_bg_color", c.PopupBackgroundColorHex);
            Put("popup_bg_opacity", c.PopupBackgroundOpacity); Put("popup_duration_minutes", c.PopupDurationMinutes);
            Put("popup_verse_count", c.PopupVerseCount); Put("slide_pinyin_quick_locate_action", (int)c.QuickLocateSlideAction);
            Put("popup_hide_slide_content", c.PopupHideSlideContent ? "1" : "0");
            return result;
        }
        private Dictionary<string, string> ReadMcpBibleStyle(CanvasDbContext db)
        {
            var raw = new Dictionary<string, string>(StringComparer.Ordinal);
            db.Database.OpenConnection();
            using var command = db.Database.GetDbConnection().CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = "SELECT key, value FROM bible_insert_config ORDER BY key";
            using var reader = command.ExecuteReader();
            while (reader.Read()) raw[reader.GetString(0)] = reader.GetString(1);
            var effective = ParseBibleInsertConfig((key, fallback) => raw.TryGetValue(key, out var value) ? value : fallback);
            var result = BibleStyleValues(effective);
            foreach (var key in result.Keys.ToArray()) if (raw.TryGetValue(key, out var value)) result[key] = value;
            return result;
        }
        private string McpBibleStyleHash(Dictionary<string, string> values) => McpSlideControlHash(new
        { identity = McpSlideAccountIdentity(), settings = values.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray() });
        private object McpSlideAccountIdentity() => new { window = new System.Windows.Interop.WindowInteropHelper(this).Handle.ToInt64(),
            account = _authService?.Username, authenticated = _authService?.IsAuthenticated, authenticationRevision = _authService?.AuthenticationRevision,
            slidesAllowed = IsPremiumFeatureAllowed(PremiumFeature.Slides) };
        private object McpBibleStyleState()
        {
            using var db = CreateMcpSlideBibleContext(); var values = ReadMcpBibleStyle(db);
            return new { settings = values, effective = ParseBibleInsertConfig((key, fallback) => values.TryGetValue(key, out var value) ? value : fallback), stateSha256 = McpBibleStyleHash(values), persistence = "bible_insert_config" };
        }
        private async Task<CanvasMcpToolResponse> ExecuteMcpSlideBibleControlAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            if (call.Tool == "get_bible_insert_style") return CanvasMcpToolResponse.Success(call.Tool, "已读取经文样式", McpBibleStyleState());
            string identity = McpSlideControlHash(McpSlideAccountIdentity());
            void VerifyIdentity()
            {
                ct.ThrowIfCancellationRequested();
                if (identity != McpSlideControlHash(McpSlideAccountIdentity()) || !IsPremiumFeatureAllowed(PremiumFeature.Slides))
                    throw new InvalidOperationException("账号或窗口身份已变化，请重新读取。");
            }
            if (call.Tool == "set_bible_insert_style")
            {
                if (_isProjectionLocked || _projectionManager?.IsProjectionActive == true || _bibleStylePopup?.IsOpen == true)
                    throw new InvalidOperationException("请先结束投影并关闭本地经文样式设置。");
                void VerifyStyleWrite()
                {
                    VerifyIdentity();
                    if (_isProjectionLocked || _projectionManager?.IsProjectionActive == true || _bibleStylePopup?.IsOpen == true)
                        throw new InvalidOperationException("经文样式写入期间投影或本地设置状态已变化。");
                }
                var changes = call.Arguments.GetProperty("settings");
                var normalized = new Dictionary<string, string>();
                foreach (var p in changes.EnumerateObject())
                {
                    if (p.Name.EndsWith("_color", StringComparison.Ordinal) && !Regex.IsMatch(p.Value.GetString(), "^#(?:[0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$"))
                        throw new ArgumentException("颜色须为 #RRGGBB 或 #AARRGGBB。");
                    if (p.Name.EndsWith("font_family", StringComparison.Ordinal) && (string.IsNullOrWhiteSpace(p.Value.GetString()) || p.Value.GetString().Length > 256))
                        throw new ArgumentException("字体名称须为 1–256 字。");
                    normalized[p.Name] = p.Value.ValueKind switch
                    {
                        JsonValueKind.True => "1", JsonValueKind.False => "0", JsonValueKind.String => p.Value.GetString(),
                        _ => p.Value.GetDouble().ToString("G", CultureInfo.CurrentCulture)
                    };
                }
                using var db = CreateMcpSlideBibleContext(); using var tx = await db.Database.BeginTransactionAsync(ct);
                var before = ReadMcpBibleStyle(db); RequireMcpSlideControlHash(call.Arguments, McpBibleStyleHash(before));
                VerifyIdentity();
                foreach (var p in normalized)
                {
                    VerifyStyleWrite();
                    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT OR REPLACE INTO bible_insert_config (key,value) VALUES ({p.Key},{p.Value})", ct);
                }
                var written = ReadMcpBibleStyle(db);
                if (!normalized.All(p => written[p.Key] == p.Value)) throw new InvalidOperationException("经文配置写入回读不一致。");
                var effectiveWritten = BibleStyleValues(ParseBibleInsertConfig((key, fallback) => written.TryGetValue(key, out var value) ? value : fallback));
                foreach (var p in normalized)
                {
                    bool equal = p.Value == effectiveWritten[p.Key];
                    if (!equal && double.TryParse(p.Value, out var requested) && double.TryParse(effectiveWritten[p.Key], out var actual))
                        equal = Math.Abs(requested - actual) <= Math.Max(1, Math.Abs(requested)) * 1e-6;
                    if (!equal) throw new InvalidOperationException("经文配置有效值回读不一致：" + p.Key);
                }
                VerifyStyleWrite(); await tx.CommitAsync(ct);
                try
                {
                    using var persistedDb = CreateMcpSlideBibleContext();
                    var persisted = ReadMcpBibleStyle(persistedDb);
                    if (!written.OrderBy(p => p.Key, StringComparer.Ordinal).SequenceEqual(persisted.OrderBy(p => p.Key, StringComparer.Ordinal)))
                        throw new InvalidOperationException("提交后的经文配置回读已变化。");
                    _bibleStylePopup?.ReloadPersistedConfig();
                    ApplyVisibleBiblePopupStyleImmediately();
                    var after = McpBibleStyleState();
                    return CanvasMcpToolResponse.Success(call.Tool, "经文样式已保存并回读", new { saved = true, state = after, preview = false, deviceVerified = false });
                }
                catch (Exception ex)
                {
                    return CanvasMcpToolResponse.Failure(call.Tool, "配置已保存，样式同步尚未完成。", "style_sync_incomplete", new { saved = true, syncError = ex.Message, preview = false });
                }
            }
            int projectId = CanvasMcpArguments.GetRequiredInt32(call.Arguments, "projectId"), slideId = CanvasMcpArguments.GetRequiredInt32(call.Arguments, "slideId");
            string localIdentity = McpSlideControlHash(ReadMcpSlideLiveIdentity());
            CheckCanvasMcpSlideWrite(projectId);
            var verses = await ReadMcpSlideBibleVersesAsync(call.Arguments, ct);
            VerifyIdentity(); CheckCanvasMcpSlideWrite(projectId);
            if (localIdentity != McpSlideControlHash(ReadMcpSlideLiveIdentity())) throw new InvalidOperationException("经文加载期间现场目标已变化。");
            using var styleDb = CreateMcpSlideBibleContext();
            var style = ReadMcpBibleStyle(styleDb);
            string styleHash = McpBibleStyleHash(style);
            if (!string.Equals(CanvasMcpArguments.GetRequiredString(call.Arguments, "expectedStyleSha256"), styleHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("经文样式已变化，请重新读取。");
            var config = ParseBibleInsertConfig((key, fallback) => style.TryGetValue(key, out var value) ? value : fallback); var size = GetCanvasMcpSlideSize();
            void VerifyInsert()
            {
                VerifyIdentity(); CheckCanvasMcpSlideWrite(projectId);
                if (localIdentity != McpSlideControlHash(ReadMcpSlideLiveIdentity())) throw new InvalidOperationException("插入期间现场目标已变化。");
                using var check = CreateMcpSlideBibleContext();
                if (styleHash != McpBibleStyleHash(ReadMcpBibleStyle(check))) throw new InvalidOperationException("插入期间经文样式已变化。");
                if (size != GetCanvasMcpSlideSize()) throw new InvalidOperationException("插入期间画布尺寸已变化。");
            }
            int bookId = CanvasMcpArguments.GetRequiredInt32(call.Arguments, "bookId"), chapter = CanvasMcpArguments.GetRequiredInt32(call.Arguments, "chapter");
            int first = CanvasMcpArguments.GetRequiredInt32(call.Arguments, "startVerse"), last = CanvasMcpArguments.GetRequiredInt32(call.Arguments, "endVerse");
            string book = BibleBookConfig.GetBook(bookId).Name;
            string reference = first == last ? $"{book}{chapter}章{first}节" : $"{book}{chapter}章{first}-{last}节";
            var result = await new BibleSlideInsertService().InsertAsync(CreateMcpSlideBibleContext, projectId, slideId,
                CanvasMcpArguments.GetRequiredString(call.Arguments, "expectedStateSha256"),
                (project, page) => McpSlides.SlideHash(project, page, size), VerifyInsert, slide =>
                {
                    double y = slide.Elements.Count == 0 ? 20 : Math.Min(size.Height - 100, slide.Elements.Max(e => e.Y + e.Height) + 20);
                    return BibleSlideInsertService.BuildElements(slideId, slide.Elements.Count == 0 ? 0 : slide.Elements.Max(e => e.ZIndex),
                        verses, reference, config, 20, y, Math.Max(80, size.Height - y - 20),
                        (text, family, fontSize, spacing, x, top, height) => ComputeBibleInsertTextBounds(text, x, top, family, fontSize, spacing, height, size.Width, size.Height));
                }, ct);
            return result.Verified
                ? CanvasMcpToolResponse.Success(call.Tool, "经文已保存并回读核对；编辑器未切换或刷新", result)
                : CanvasMcpToolResponse.Failure(call.Tool, "经文已提交，回读核验未完成；请读取原目标，勿重复插入。", "insert_readback_incomplete", result);
        }
        private async Task<List<ImageColorChanger.Database.Models.Bible.BibleVerse>> ReadMcpSlideBibleVersesAsync(JsonElement args, CancellationToken ct)
        {
            int book = CanvasMcpArguments.GetRequiredInt32(args, "bookId"), chapter = CanvasMcpArguments.GetRequiredInt32(args, "chapter");
            int first = CanvasMcpArguments.GetRequiredInt32(args, "startVerse"), last = CanvasMcpArguments.GetRequiredInt32(args, "endVerse");
            if (first > last || BibleBookConfig.GetBook(book) == null) throw new ArgumentException("经文范围无效。");
            var verses = await _bibleService.GetVerseRangeAsync(book, chapter, first, last); ct.ThrowIfCancellationRequested();
            bool Covers(ImageColorChanger.Database.Models.Bible.BibleVerse verse, int number)
            {
                if (verse.Verse == number) return true;
                string display = verse.DisplayVerseNumber?.Replace('–', '-').Replace('—', '-');
                var parts = display?.Split('-');
                return parts?.Length == 2 && int.TryParse(parts[0], out int start) && int.TryParse(parts[1], out int end) && number >= start && number <= end;
            }
            if (verses == null || verses.Count == 0 || verses.Any(v => v.Book != book || v.Chapter != chapter) ||
                Enumerable.Range(first, last - first + 1).Any(n => !verses.Any(v => Covers(v, n))))
                throw new ArgumentException("经文范围未完整匹配，请核对章节和节号。");
            return verses;
        }
        private object ReadMcpSlideBiblePopupState()
        {
            var control = new { identity = ReadMcpSlideLiveIdentity(), visible = _isBiblePopupOverlayVisible,
                reference = _biblePopupOverlayReference, content = _biblePopupOverlayContent, book = _biblePopupOverlayBookName,
                chapter = _biblePopupOverlayChapter, startVerse = _biblePopupOverlayStartVerse, endVerse = _biblePopupOverlayEndVerse,
                config = _biblePopupOverlayConfig, autoHideRunning = _mainBiblePopupTimer?.IsEnabled == true };
            return new { control, stateSha256 = McpSlideControlHash(control), deviceVerified = false };
        }
        private async Task<CanvasMcpToolResponse> ExecuteMcpSlideBiblePopupAsync(CanvasMcpToolCall call, CancellationToken ct)
        {
            string action = CanvasMcpArguments.GetRequiredString(call.Arguments, "action");
            if (action == "state") return CanvasMcpToolResponse.Success(call.Tool, "已读取经文弹窗状态", ReadMcpSlideBiblePopupState());
            RequireMcpSlideControlHash(call.Arguments, StateHash(ReadMcpSlideBiblePopupState()));
            if (!CanvasMcpArguments.GetOptionalBoolean(call.Arguments, "confirm")) return CanvasMcpToolResponse.Failure(call.Tool, "请明确确认经文弹窗操作。", "confirmation_required");
            RequireMcpSlideProjectionTarget();
            if (_textBoxes.Any(b => b.IsInEditMode)) throw new InvalidOperationException("请先结束本地编辑。");
            string identity = McpSlideControlHash(ReadMcpSlideLiveIdentity());
            if (action == "hide") HideBibleVersePopupIfVisible();
            else
            {
                string styleHash = StateHash(McpBibleStyleState());
                if (!string.Equals(CanvasMcpArguments.GetRequiredString(call.Arguments, "expectedStyleSha256"), styleHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("经文样式已变化，请重新读取。");
                var verses = await ReadMcpSlideBibleVersesAsync(call.Arguments, ct);
                RequireMcpSlideControlTarget(call.Arguments); RequireMcpSlideProjectionTarget();
                if (identity != McpSlideControlHash(ReadMcpSlideLiveIdentity())) throw new InvalidOperationException("经文加载期间现场目标已变化。");
                if (styleHash != StateHash(McpBibleStyleState())) throw new InvalidOperationException("经文加载期间样式已变化。");
                RequireMcpSlideControlHash(call.Arguments, StateHash(ReadMcpSlideBiblePopupState()));
                await ShowBibleVersePopupAsync(CanvasMcpArguments.GetRequiredInt32(call.Arguments, "bookId"),
                    CanvasMcpArguments.GetRequiredInt32(call.Arguments, "chapter"), CanvasMcpArguments.GetRequiredInt32(call.Arguments, "startVerse"),
                    CanvasMcpArguments.GetRequiredInt32(call.Arguments, "endVerse"), verses);
            }
            bool applied = _isBiblePopupOverlayVisible == (action == "show");
            return applied ? CanvasMcpToolResponse.Success(call.Tool, "已调用原经文弹窗入口", new { requested = action, applied, saved = false, state = ReadMcpSlideBiblePopupState() })
                : CanvasMcpToolResponse.Failure(call.Tool, "经文弹窗尚未达到请求状态。", "popup_incomplete", ReadMcpSlideBiblePopupState());
        }
    }
}
