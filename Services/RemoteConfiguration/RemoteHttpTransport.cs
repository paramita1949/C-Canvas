using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Utils;

namespace ImageColorChanger.Services.RemoteConfiguration
{
    internal static class RemoteHttpTransport
    {
        public static HttpClient CreateClient(TimeSpan timeout, TimeSpan? connectTimeout = null)
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                UseProxy = false,
                ConnectTimeout = connectTimeout ?? TimeSpan.FromSeconds(5),
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                MaxResponseHeadersLength = 32,
                ConnectCallback = async (context, token) =>
                {
                    var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, token).ConfigureAwait(false);
                    StartupPerfLogger.Mark("Remote.Http.Dns", $"Host={context.DnsEndPoint.Host}; Addresses={string.Join(",", addresses.Select(a => a.ToString()))}; Public={addresses.Count(IsPublicAddress)}");
                    foreach (var address in addresses)
                    {
                        if (!IsPublicAddress(address)) continue;
                        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                        try
                        {
                            await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), token).ConfigureAwait(false);
                            return new NetworkStream(socket, ownsSocket: true);
                        }
                        catch { socket.Dispose(); }
                        token.ThrowIfCancellationRequested();
                    }
                    throw new HttpRequestException($"No permitted public address is reachable for {context.DnsEndPoint.Host}; local/private/benchmark DNS addresses are rejected.");
                }
            };
            return new HttpClient(handler) { Timeout = timeout };
        }

        internal static bool IsPublicAddress(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (IPAddress.IsLoopback(address)) return false;
            var b = address.GetAddressBytes();
            if (b.Length == 4)
            {
                return !(b[0] == 0 || b[0] == 10 || b[0] == 127 || b[0] >= 224 ||
                    (b[0] == 100 && b[1] >= 64 && b[1] <= 127) ||
                    (b[0] == 169 && b[1] == 254) || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                    (b[0] == 192 && (b[1] == 168 || b[1] == 0 || (b[1] == 88 && b[2] == 99))) ||
                    (b[0] == 198 && (b[1] == 18 || b[1] == 19 || (b[1] == 51 && b[2] == 100))) ||
                    (b[0] == 203 && b[1] == 0 && b[2] == 113));
            }
            return b.Length == 16 && (b[0] & 0xe0) == 0x20 &&
                !(b[0] == 0x20 && b[1] == 1 && (b[2] < 2 || (b[2] == 0x0d && b[3] == 0xb8))) &&
                !(b[0] == 0x20 && b[1] == 2) &&
                !(b[0] == 0x3f && b[1] == 0xff && (b[2] & 0xf0) == 0);
        }

        internal static bool IsSafeAssetUri(Uri uri) => uri != null && uri.IsAbsoluteUri &&
            uri.Scheme == Uri.UriSchemeHttps && uri.Port == 443 &&
            string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment) &&
            !string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) &&
            (!IPAddress.TryParse(uri.Host, out var address) || IsPublicAddress(address));

        internal static async Task<byte[]> ReadLimitedAsync(HttpContent content, int limit, CancellationToken token, Action<long> progress = null)
        {
            if (content.Headers.ContentLength > limit) throw new InvalidDataException("Response exceeds size limit.");
            await using var stream = await content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var result = new MemoryStream();
            byte[] buffer = new byte[16384];
            int count;
            while ((count = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
            {
                if (result.Length + count > limit) throw new InvalidDataException("Response exceeds size limit.");
                result.Write(buffer, 0, count);
                progress?.Invoke(result.Length);
            }
            return result.ToArray();
        }
    }
}
