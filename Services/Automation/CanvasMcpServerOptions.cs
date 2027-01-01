using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ImageColorChanger.Services.Automation
{
    public sealed class CanvasMcpServerOptions
    {
        public bool Enabled { get; init; }
        public int Port { get; init; } = 8765;
        public IPAddress BindAddress { get; init; } = IPAddress.Loopback;
        public IPAddress[] AdditionalBindAddresses { get; init; } = Array.Empty<IPAddress>();
        public string AccessToken { get; init; }
        public static bool IsLocalAddress(IPAddress address) => address?.AddressFamily == AddressFamily.InterNetwork && IPAddress.IsLoopback(address);
        public static bool IsAllowedAddress(IPAddress address) => IsLocalAddress(address) || IsPrivateAddress(address);
        public sealed record LanAdapter(string AdapterId, string Name, IPAddress Address)
        { public override string ToString() => Name + " · " + Address; }
        public static LanAdapter[] GetLanAdapters() => NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up && adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .OrderBy(adapter => adapter.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wireless80211 ? 0 : 1)
            .ThenBy(adapter => adapter.Name, StringComparer.CurrentCulture)
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses.Where(info => IsPrivateAddress(info.Address))
                .Select(info => new LanAdapter(adapter.Id, adapter.Name, info.Address))).Distinct().ToArray();

        public static bool IsPrivateAddress(IPAddress address)
        {
            if (address?.AddressFamily != AddressFamily.InterNetwork) return false;
            var bytes = address.GetAddressBytes();
            return bytes[0] == 10 || bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31 ||
                bytes[0] == 192 && bytes[1] == 168;
        }

        public static IPAddress[] GetLanAddresses() => GetLanAdapters().Select(adapter => adapter.Address).Distinct().ToArray();

        public static CanvasMcpServerOptions CreateLan(IPAddress address, int port = 8765, CanvasMcpConnectionStore store = null)
        {
            if (!IsPrivateAddress(address) || port < 1 || port > 65535) throw new ArgumentException("请选择有效的局域网 IPv4 地址及端口。");
            return new CanvasMcpServerOptions
            {
                Enabled = true, Port = port, BindAddress = address,
                AccessToken = (store ?? new CanvasMcpConnectionStore()).LoadOrCreate().AccessToken
            };
        }

        public static CanvasMcpServerOptions CreateLocal(int port = 8765, CanvasMcpConnectionStore store = null)
        {
            if (port < 1 || port > 65535) throw new ArgumentException("MCP 本机端口应为 1–65535。");
            return new CanvasMcpServerOptions
            {
                Enabled = true, Port = port, BindAddress = IPAddress.Loopback,
                AccessToken = (store ?? new CanvasMcpConnectionStore()).LoadOrCreate().AccessToken
            };
        }

        public static CanvasMcpServerOptions FromEnvironment()
        {
            bool enabled = string.Equals(
                Environment.GetEnvironmentVariable("CANVAS_MCP_ENABLED"),
                "1",
                StringComparison.OrdinalIgnoreCase);

            int port = 8765;
            string rawPort = Environment.GetEnvironmentVariable("CANVAS_MCP_PORT");
            if (!string.IsNullOrWhiteSpace(rawPort))
            {
                if (!int.TryParse(rawPort, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) || parsed < 1 || parsed > 65535)
                    throw new ArgumentException("MCP端口为1–65535。");
                port = parsed;
            }

            return new CanvasMcpServerOptions
            {
                Enabled = enabled,
                Port = port,
                AccessToken = Environment.GetEnvironmentVariable("CANVAS_MCP_TOKEN")
            };
        }
    }
}
