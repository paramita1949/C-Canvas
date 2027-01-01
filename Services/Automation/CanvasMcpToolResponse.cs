using System;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>
    /// 本机 MCP 工具调用结果，统一返回 ok/message/data/error。
    /// </summary>
    public sealed class CanvasMcpToolResponse
    {
        public bool Ok { get; init; }
        public string Tool { get; init; }
        public string Message { get; init; }
        public object Data { get; init; }
        public CanvasMcpToolError Error { get; init; }
        public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.Now;

        public static CanvasMcpToolResponse Success(string tool, string message, object data = null)
        {
            return new CanvasMcpToolResponse
            {
                Ok = true,
                Tool = tool ?? string.Empty,
                Message = message ?? string.Empty,
                Data = data
            };
        }

        public static CanvasMcpToolResponse Failure(string tool, string message, string code = "tool_error", object data = null)
        {
            return new CanvasMcpToolResponse
            {
                Ok = false,
                Tool = tool ?? string.Empty,
                Message = message ?? string.Empty,
                Data = data,
                Error = new CanvasMcpToolError
                {
                    Code = string.IsNullOrWhiteSpace(code) ? "tool_error" : code,
                    Message = message ?? string.Empty
                }
            };
        }
    }

    public sealed class CanvasMcpSlidePreviewBatch
    {
        public string DraftId { get; init; }
        public int ProjectId { get; init; }
        public int Offset { get; init; }
        public int Total { get; init; }
        public int? NextOffset { get; init; }
        public bool Saved { get; init; } = false;
        public CanvasMcpSlidePreviewPage[] Pages { get; init; } = Array.Empty<CanvasMcpSlidePreviewPage>();
    }

    public sealed class CanvasMcpSlidePreviewPage
    {
        public int ProjectId { get; init; }
        public int SlideId { get; init; }
        public string Title { get; init; }
        public int Page { get; init; }
        public int PageCount { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public double TimeSeconds { get; init; }
        public DateTimeOffset CapturedAt { get; init; } = DateTimeOffset.UtcNow;
        public double? VideoFrameTimeSeconds { get; init; }
        public double? VideoPlayerPositionSeconds { get; init; }
        public bool VideoFrameVerified { get; init; }
        public string VideoFrameVerification { get; init; }
        public string SourceStateSha256 { get; init; }
        public string RenderedStateSha256 { get; init; }
        public bool Saved { get; init; } = false;
        public string Base64Png { get; init; }
    }

    public sealed class CanvasMcpToolError
    {
        public string Code { get; init; }
        public string Message { get; init; }
    }

    public sealed class CanvasMcpPreviewImage
    {
        public int Width { get; init; }
        public int Height { get; init; }
        public string Base64Png { get; init; }
        public string DraftId { get; init; }
        public string Title { get; init; }
        public int? FolderId { get; init; }
        public int? Page { get; init; }
        public int? PageCount { get; init; }
        public bool? Saved { get; init; }
        public string ExpectedStateSha256 { get; init; }
        public string PaginationNotice { get; init; }
    }
}
