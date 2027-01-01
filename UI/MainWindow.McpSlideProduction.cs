using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using ImageColorChanger.Database.Models;
using ImageColorChanger.Services.Automation;
using ImageColorChanger.Services.TextEditor.Rendering;
using ImageColorChanger.UI.Controls;
using ImageColorChanger.Utils;

namespace ImageColorChanger.UI
{
    public partial class MainWindow
    {
        private DraggableTextBox CreateMcpDetachedTextBox(TextElement element)
        {
            var box = new DraggableTextBox(element);
            var font = FindFontFamilyByName(element.FontFamily);
            if (font != null) box.ApplyFontFamily(font);
            box.HideDecorations(); return box;
        }
        private async Task<CanvasMcpSlideFinishResult> FinishMcpSlideWriteAsync(CanvasMcpToolCall call, object data, int projectId, CancellationToken ct)
        {
            if (projectId <= 0 || call.Tool is "delete_slide_project" or "delete_slide" or "update_slide_project" or "reorder_slide_projects" or "reorder_slides")
                return new(true, true, Array.Empty<object>(), Array.Empty<int>(), null);
            var dto = JsonSerializer.SerializeToElement(data, CanvasMcpJsonRpcRouter.JsonOptions);
            int[] ids = dto.TryGetProperty("affectedSlideIds", out var affected) ? affected.EnumerateArray().Select(i => i.GetInt32()).ToArray() :
                dto.TryGetProperty("slide", out var page) && page.ValueKind == JsonValueKind.Object ? new[] { page.GetProperty("slide").GetProperty("id").GetInt32() } :
                dto.TryGetProperty("project", out var project) ? project.GetProperty("slides").EnumerateArray().Select(s => s.GetProperty("id").GetInt32()).ToArray() : Array.Empty<int>();
            var renderer = CreateMcpSlidePreviewService(); var quality = new SlideLayoutQualityService(CreateMcpDetachedTextBox);
            string directory = Path.Combine(Path.GetDirectoryName(typeof(MainWindow).Assembly.Location), "Thumbnails");
            return await new CanvasMcpSlideFinalizationService(McpSlides, renderer, quality, GetCanvasMcpSlideSize, directory,
                _yongmuMcpRegistry.RequireCurrentCallAccess).FinishAsync(projectId, ids, ct);
        }
    }
}
