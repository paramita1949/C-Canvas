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
        private object BuildCanvasMcpAppState()
        {
            return new
            {
                windowTitle = Title,
                isActive = IsActive,
                windowState = WindowState.ToString(),
                currentView = _currentViewMode.ToString(),
                projectionActive = _projectionManager?.IsProjectionActive == true,
                projectionLocked = _isProjectionLocked,
                mcp = new
                {
                    name = YongMuMcpIdentity.Name,
                    running = _yongmuMcpHost?.IsRunning == true,
                    port = _yongmuMcpHost?.Port ?? 0,
                    baseUrl = _yongmuMcpHost?.Endpoint
                }
            };
        }

        private CanvasMcpToolResponse CaptureCanvasMcpPreview(string tool)
        {
            var surface = ImageViewingSurface;
            if (surface == null || !surface.IsVisible || surface.ActualWidth <= 0 || surface.ActualHeight <= 0)
                return CanvasMcpToolResponse.Failure(tool, "当前预览区域尚未就绪。", "preview_unavailable");
            double scale = Math.Min(1, 1600 / Math.Max(surface.ActualWidth, surface.ActualHeight));
            int width = Math.Max(1, (int)(surface.ActualWidth * scale)), height = Math.Max(1, (int)(surface.ActualHeight * scale));
            var visual = new System.Windows.Media.DrawingVisual();
            using (var drawing = visual.RenderOpen())
                drawing.DrawRectangle(new System.Windows.Media.VisualBrush(surface), null, new System.Windows.Rect(0, 0, width, height));
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var bytes = new MemoryStream(); encoder.Save(bytes);
            return CanvasMcpToolResponse.Success(tool, "已截取主程序当前预览（不含连接令牌窗口）", new CanvasMcpPreviewImage
            { Width = width, Height = height, Base64Png = Convert.ToBase64String(bytes.ToArray()) });
        }
    }
}
