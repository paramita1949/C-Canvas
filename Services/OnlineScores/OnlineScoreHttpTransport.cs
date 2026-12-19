using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.RemoteConfiguration;

namespace ImageColorChanger.Services.OnlineScores
{
    internal static class OnlineScoreHttpTransport
    {
        internal static HttpClient Create(OnlineScoreRouteConfiguration routes, TimeSpan timeout)
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false, UseCookies = false,
                ConnectTimeout = TimeSpan.FromSeconds(8), PooledConnectionLifetime = TimeSpan.FromMinutes(5),
                ConnectCallback = async (context, ct) =>
                {
                    var fallback = routes.AddressesFor(context.DnsEndPoint.Host, context.DnsEndPoint.Port);
                    IPAddress[] addresses;
                    try { addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, ct).ConfigureAwait(false); }
                    catch (SocketException) { addresses = Array.Empty<IPAddress>(); }
                    // 不改 URL/Host/SNI；只替换 TCP 连接地址，HTTPS 仍由 .NET 正常验真。
                    // 无备用 IP 时保留系统代理/TUN 的既有行为，不把 Fake-IP 当成持久化官方地址。
                    var candidates = (fallback.Count > 0 ? addresses.Where(RemoteHttpTransport.IsPublicAddress) : addresses)
                        .Concat(fallback).Distinct().Take(16).ToArray();
                    foreach (var address in candidates)
                    {
                        ct.ThrowIfCancellationRequested();
                        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        attempt.CancelAfter(TimeSpan.FromSeconds(3));
                        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                        try
                        {
                            await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), attempt.Token).ConfigureAwait(false);
                            return new NetworkStream(socket, ownsSocket: true);
                        }
                        catch (Exception ex) when (ex is SocketException || ex is OperationCanceledException)
                        { socket.Dispose(); ct.ThrowIfCancellationRequested(); }
                    }
                    throw new HttpRequestException("歌谱线路连接失败。", null, HttpStatusCode.ServiceUnavailable);
                }
            };
            return new HttpClient(handler) { Timeout = timeout };
        }
    }
}
