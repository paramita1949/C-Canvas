using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.OnlineScores;

namespace ImageColorChanger.Services.Automation
{
    public static class CanvasMcpOnlineScoreSearch
    {
        public static async Task<CanvasMcpToolResponse> SearchAsync(CanvasMcpToolCall call,
            Func<ShigebenClient> getClient, CancellationToken ct)
        {
            var args = call.Arguments;
            string query = CanvasMcpArguments.GetRequiredString(args, "query").Trim();
            string mode = CanvasMcpArguments.GetOptionalString(args, "mode", "name");
            string kind = CanvasMcpArguments.GetOptionalString(args, "kind", "all");
            int limit = args.TryGetProperty("limit", out _) ? CanvasMcpArguments.GetRequiredInt32(args, "limit") : 10;
            int offset = args.TryGetProperty("offset", out _) ? CanvasMcpArguments.GetRequiredInt32(args, "offset") : 0;
            if (query.Length is < 1 or > 200 || limit is < 1 or > 20 || offset is < 0 or > 200)
                throw new ArgumentException("搜索词为 1–200 字，每页 1–20 条，起始位置为 0–200。");
            var searchMode = mode switch
            {
                "name" => OnlineScoreSearchMode.Name,
                "lyrics" => OnlineScoreSearchMode.Lyrics,
                _ => throw new ArgumentException("mode 应为 name 或 lyrics。")
            };
            var filter = kind switch
            {
                "all" => OnlineScoreKindFilter.All,
                "structured" => OnlineScoreKindFilter.Structured,
                "image" => OnlineScoreKindFilter.OriginalImage,
                _ => throw new ArgumentException("kind 应为 all、structured 或 image。")
            };
            ct.ThrowIfCancellationRequested();
            try
            {
                var client = getClient();
                var hits = await client.SearchAsync(query, searchMode, ct);
                // 全部模式只补当前页；指定格式时先识别再分页，不漏掉排在后面的匹配项。
                var candidates = filter == OnlineScoreKindFilter.All ? hits.Skip(offset).Take(limit) : hits;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                int failedBooks = 0;
                var books = candidates.GroupBy(s => s.BookId.HasValue ? "id:" + s.BookId : "name:" + s.BookName);
                using var slots = new SemaphoreSlim(2);
                await Task.WhenAll(books.Select(async book =>
                {
                    await slots.WaitAsync(ct);
                    try
                    {
                        var index = await client.GetBookCapabilitiesAsync(book.First(), timeout.Token);
                        foreach (var score in book)
                            if (index.TryGetValue(score.Id, out var value)) score.SetCapabilities(value);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception) { Interlocked.Increment(ref failedBooks); }
                    finally { slots.Release(); }
                }));
                ct.ThrowIfCancellationRequested();
                return Format(call.Tool, hits, mode, kind, filter, offset, limit, failedBooks);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                return CanvasMcpToolResponse.Failure(call.Tool, "在线搜歌谱失败，请检查诗歌本服务与网络。", "search_unavailable");
            }
        }

        internal static CanvasMcpToolResponse Format(string tool, System.Collections.Generic.IReadOnlyList<OnlineScoreResult> hits,
            string mode, string kind, OnlineScoreKindFilter filter, int offset, int limit, int failedBooks)
        {
            var matched = hits.Where(s => s.MatchesKind(filter)).ToArray();
            var results = matched.Skip(offset).Take(limit).Select(s => new
            {
                onlineId = s.Id, title = s.Name, s.BookId, s.BookName, number = s.NumberLabel,
                s.HasStructuredNotation, s.HasOriginalImage
            }).ToArray();
            int unknown = filter switch
            {
                OnlineScoreKindFilter.Structured => hits.Count(s => s.HasStructuredNotation == null),
                OnlineScoreKindFilter.OriginalImage => hits.Count(s => s.HasOriginalImage == null),
                _ => results.Count(s => s.HasStructuredNotation == null || s.HasOriginalImage == null)
            };
            bool partial = failedBooks > 0 || unknown > 0;
            return CanvasMcpToolResponse.Success(tool, partial ? "部分歌谱格式未确认，请按歌本和曲号核对。" :
                matched.Length == 0 ? "未找到匹配的歌谱。" : "已查询在线歌谱目录。", new
                {
                    provider = "shigeben", mode, kind, results, total = matched.Length, candidates = hits.Count,
                    offset, nextOffset = offset + results.Length < matched.Length ? (int?)(offset + results.Length) : null,
                    partial, unknown, failedBooks, metadataOnly = true
                });
        }
    }
}
