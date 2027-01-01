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
        public string AccessToken { get; init; }

        public static bool IsPrivateAddress(IPAddress address)
        {
            if (address?.AddressFamily != AddressFamily.InterNetwork) return false;
            var bytes = address.GetAddressBytes();
            return bytes[0] == 10 || bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31 ||
                bytes[0] == 192 && bytes[1] == 168;
        }

        public static IPAddress[] GetLanAddresses() => NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up &&
                adapter.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .OrderBy(adapter => adapter.NetworkInterfaceType == NetworkInterfaceType.Ethernet ||
                adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 0 : 1)
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
            .Select(info => info.Address).Where(IsPrivateAddress).Distinct().ToArray();

        public static CanvasMcpServerOptions CreateLan(IPAddress address, int port = 8765, CanvasMcpConnectionStore store = null)
        {
            if (!IsPrivateAddress(address)) throw new ArgumentException("请选择有效的局域网 IPv4 地址。");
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
            if (!string.IsNullOrWhiteSpace(rawPort) &&
                int.TryParse(rawPort, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) &&
                parsed >= 0 &&
                parsed <= 65535)
            {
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
