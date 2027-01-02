using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace ImageColorChanger.UI
{
    internal sealed class NoticeHtmlView : IDisposable
    {
        public WebView2 Control { get; } = new();
        private bool _disposed;
        private readonly List<MemoryStream> _imageStreams = new();
        public async Task ShowAsync(string html, Action<string> openLink, Action<bool> completed, CancellationToken cancellation,
            IReadOnlyDictionary<string, byte[]> localImages = null)
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanvasCast", "Notices", "WebView")).WaitAsync(TimeSpan.FromSeconds(12), cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (_disposed) return;
            await Control.EnsureCoreWebView2Async(environment).WaitAsync(TimeSpan.FromSeconds(12), cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (_disposed) return;
            var core = Control.CoreWebView2;
            var document = NoticeContentRenderer.HtmlDocument(html.Length > 48000 ? html.Substring(0, 48000) : html);
            var documentNavigation = "data:text/html;charset=utf-8;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(document));
            core.Settings.AreHostObjectsAllowed = false; core.Settings.IsWebMessageEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = false; core.Settings.AreDevToolsEnabled = false; core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultScriptDialogsEnabled = false;
            core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
            core.DownloadStarting += (_, e) => e.Cancel = true;
            core.NewWindowRequested += (_, e) => { e.Handled = true; if (!_disposed && e.IsUserInitiated) openLink(e.Uri); };
            core.NavigationStarting += (_, e) =>
            {
#if DEBUG
                System.Diagnostics.Trace.WriteLine($"[通知HTML] 导航：{(e.Uri.StartsWith("data:", StringComparison.Ordinal) ? "内嵌活动文档" : e.Uri)}，用户操作：{e.IsUserInitiated}");
#endif
                if (e.Uri != "about:blank" && !e.Uri.StartsWith("about:blank#", StringComparison.Ordinal) && !string.Equals(e.Uri, documentNavigation, StringComparison.Ordinal))
                { e.Cancel = true; if (!_disposed && e.IsUserInitiated) openLink(e.Uri); }
            };
            core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
            core.WebResourceRequested += (_, e) =>
            {
                if (e.ResourceContext == CoreWebView2WebResourceContext.Image && localImages != null &&
                    localImages.TryGetValue(e.Request.Uri, out var bytes))
                {
                    var stream = new MemoryStream(bytes, writable: false); _imageStreams.Add(stream);
                    var type = bytes[0] == 137 ? "image/png" : "image/jpeg";
                    e.Response = core.Environment.CreateWebResourceResponse(stream, 200, "OK", "Content-Type: " + type);
                    return;
                }
                if (e.Request.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || e.Request.Uri == "about:blank") return;
                if (!ClientNoticeContent.TryHttpsUri(e.Request.Uri, out var resourceUri)) e.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "");
            };
            var loaded = new TaskCompletionSource<bool>();
            core.NavigationCompleted += (_, e) =>
            {
                if (_disposed || cancellation.IsCancellationRequested) return;
#if DEBUG
                System.Diagnostics.Trace.WriteLine($"[通知HTML] 加载结束：{e.IsSuccess}，状态：{e.WebErrorStatus}");
#endif
                completed(e.IsSuccess); loaded.TrySetResult(e.IsSuccess);
            };
            core.NavigateToString(document);
            await loaded.Task.WaitAsync(TimeSpan.FromSeconds(12), cancellation);
        }
        public void Dispose() { if (_disposed) return; _disposed = true; Control.Dispose(); foreach (var stream in _imageStreams) stream.Dispose(); _imageStreams.Clear(); }
    }
}
