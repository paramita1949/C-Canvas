using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ImageColorChanger.Services;
using TextBlock = System.Windows.Controls.TextBlock;
using Image = System.Windows.Controls.Image;
using Panel = System.Windows.Controls.Panel;

namespace ImageColorChanger.UI
{
    public static class NoticeContentRenderer
    {
        public static string HtmlDocument(string html)
        {
            const string csp = "default-src 'none'; img-src https: data:; style-src 'unsafe-inline'; script-src 'unsafe-inline'; font-src https:; connect-src 'none'; frame-src 'none'; form-action 'none'; base-uri 'none'";
            var source = html ?? string.Empty;
            var policy = "<meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"" + csp + "\">";
            if (Regex.IsMatch(source, @"^\s*(?:<!doctype\s+html\b|<html(?:\s|>))", RegexOptions.IgnoreCase) &&
                Regex.IsMatch(source, @"<html(?:\s[^>]*)?>", RegexOptions.IgnoreCase))
            {
                var head = new Regex(@"<head(?:\s[^>]*)?>", RegexOptions.IgnoreCase);
                if (head.IsMatch(source)) return head.Replace(source, match => match.Value + policy, 1);
                var root = new Regex(@"<html(?:\s[^>]*)?>", RegexOptions.IgnoreCase);
                return root.Replace(source, match => match.Value + "<head>" + policy + "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"></head>", 1);
            }
            return "<!doctype html><html><head>" + policy + "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><style>body{margin:0;padding:16px;font:16px/1.65 system-ui,Microsoft YaHei,sans-serif;overflow-wrap:anywhere}img,svg,video{max-width:100%;height:auto}*{box-sizing:border-box}</style></head><body>" + source + "</body></html>";
        }

        public static void AddBody(Panel panel, string message, bool markdown, Action<string> openLink)
        {
            foreach (var line in (message ?? string.Empty).Replace("\r", "").Split('\n'))
            {
                var text = line;
                var block = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 16, LineHeight = 26, Margin = new Thickness(0, 0, 0, 8) };
                if (!markdown) { block.Text = text; panel.Children.Add(block); continue; }
                var heading = Regex.Match(text, @"^(#{1,3})\s+(.+)$");
                if (heading.Success) { block.FontSize = 26 - heading.Groups[1].Length * 2; block.FontWeight = FontWeights.SemiBold; text = heading.Groups[2].Value; }
                if (text.StartsWith("- ") || text.StartsWith("* ")) text = "• " + text.Substring(2);
                var offset = 0;
                foreach (Match part in Regex.Matches(text, @"\*\*(.+?)\*\*|\[([^\]]+)\]\((https://[^\s)]+)\)"))
                {
                    block.Inlines.Add(new Run(text.Substring(offset, part.Index - offset)));
                    if (part.Groups[1].Success) block.Inlines.Add(new Bold(new Run(part.Groups[1].Value)));
                    else if (ClientNoticeContent.TryHttpsUri(part.Groups[3].Value, out var uri))
                    {
                        var link = new Hyperlink(new Run(part.Groups[2].Value));
                        link.Click += (_, _) => openLink(uri.AbsoluteUri);
                        block.Inlines.Add(link);
                    }
                    else block.Inlines.Add(new Run(part.Value));
                    offset = part.Index + part.Length;
                }
                block.Inlines.Add(new Run(text.Substring(offset)));
                panel.Children.Add(block);
            }
        }

        public static async Task<BitmapSource> LoadImageAsync(string url, CancellationToken cancellationToken)
        {
            if (!ClientNoticeContent.TryHttpsUri(url, out var uri)) throw new InvalidDataException("图片地址无效");
            using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(12) };
            for (var hop = 0; hop < 6; hop++)
            {
                using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                if ((int)response.StatusCode is >= 300 and < 400)
                {
                    var location = response.Headers.Location;
                    if (location == null || !ClientNoticeContent.TryHttpsUri(new Uri(uri, location).AbsoluteUri, out uri)) throw new InvalidDataException("图片跳转地址无效");
                    continue;
                }
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > 8 * 1024 * 1024) throw new InvalidDataException("图片超过8MB");
                using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var output = new MemoryStream();
                var buffer = new byte[16384];
                int read;
                while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    if (output.Length + read > 8 * 1024 * 1024) throw new InvalidDataException("图片超过8MB");
                    output.Write(buffer, 0, read);
                }
                output.Position = 0;
                var decoder = BitmapDecoder.Create(output, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
                var frame = decoder.Frames.FirstOrDefault() ?? throw new InvalidDataException("图片为空");
                if (frame.PixelWidth > 8192 || frame.PixelHeight > 8192 || (long)frame.PixelWidth * frame.PixelHeight > 32000000) throw new InvalidDataException("图片尺寸过大");
                output.Position = 0;
                var bitmap = new BitmapImage();
                bitmap.BeginInit(); bitmap.CacheOption = BitmapCacheOption.OnLoad; bitmap.DecodePixelWidth = Math.Min(1600, frame.PixelWidth); bitmap.StreamSource = output; bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            throw new InvalidDataException("图片跳转次数过多");
        }
    }
}
