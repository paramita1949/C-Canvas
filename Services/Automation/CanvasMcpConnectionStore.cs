using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>无令牌连接偏好；旧 DPAPI 记录仅用于一次迁移，默认关闭。</summary>
    public sealed class CanvasMcpConnectionStore
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("CanvasCast.MCP.Connection.v1");
        private readonly string _path;
        private readonly string _legacyPath;
        private readonly string _mutexName;

        public CanvasMcpConnectionStore(string path = null)
        {
            _legacyPath = Path.GetFullPath(path == null ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CanvasCast", "Automation", "mcp-connection.dat") : Path.ChangeExtension(path, ".dat"));
            _path = path == null ? Path.Combine(Path.GetDirectoryName(_legacyPath), "mcp-settings.json")
                : Path.GetFullPath(Path.ChangeExtension(path, ".json"));
            _mutexName = "Local\\CanvasCast.McpStore." + Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(_legacyPath.ToUpperInvariant())));
        }

        public (bool EnabledOnStartup, string[] EnabledModules) Preferences => Locked(() =>
        {
            var settings = Read();
            return (settings?.EnabledOnStartup == true, settings?.EnabledModules);
        });

        public void SaveModules(string[] modules) => Locked(() =>
        {
            var settings = Read() ?? NewSettings();
            settings.EnabledModules = modules ?? throw new ArgumentNullException(nameof(modules));
            Write(settings);
            return true;
        });

        public CanvasMcpConnectionSettings LoadOrCreate() => Locked(() =>
        {
            var settings = Read();
            if (settings != null) return settings;
            settings = NewSettings();
            Write(settings);
            return settings;
        });

        // 账号变化停用旧会话并清除自动启用，不再生成或轮换连接令牌。
        internal bool BindAuthenticatedIdentity(string username) => Locked(() =>
        {
            if (string.IsNullOrWhiteSpace(username)) throw new ArgumentException("缺少认证账号标识。");
            string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(username.Trim().ToUpperInvariant())));
            var settings = Read() ?? NewSettings();
            bool changed = settings.IdentityId != null && settings.IdentityId != identity;
            if (changed)
            {
                settings.OwnerId = null;
                settings.EnabledOnStartup = false;
            }
            if (settings.IdentityId != identity) { settings.IdentityId = identity; Write(settings); }
            return changed;
        });

        public (CanvasMcpConnectionSettings Settings, bool Changed) BindAccount(string ownerId) => Locked(() =>
        {
            if (ownerId?.Length != 64 || !Array.TrueForAll(ownerId.ToCharArray(), Uri.IsHexDigit))
                throw new ArgumentException("账号绑定标识无效。");
            var settings = Read() ?? NewSettings();
            bool changed = !string.Equals(settings.OwnerId, ownerId, StringComparison.Ordinal);
            if (changed)
            {
                settings.OwnerId = ownerId;
                settings.EnabledOnStartup = false;
                Write(settings);
            }
            return (settings, changed);
        });

        public void RememberEndpoint(IPAddress address, int port) => Locked(() =>
        {
            if (address == null || !IPAddress.IsLoopback(address) && !CanvasMcpServerOptions.IsPrivateAddress(address) || port < 1 || port > 65535)
                throw new ArgumentException("MCP 保存地址或端口无效。");
            var settings = Read() ?? throw new InvalidOperationException("MCP 连接信息不存在，请重新开启。");
            settings.Address = address.ToString(); settings.Port = port;
            settings.EnabledOnStartup = true;
            Write(settings);
            return true;
        });

        public void DisableStartup() => Locked(() =>
        {
            var settings = Read();
            if (settings?.EnabledOnStartup != true) return false;
            settings.EnabledOnStartup = false;
            Write(settings);
            return true;
        });

        private static CanvasMcpConnectionSettings NewSettings() => new()
        { Address = IPAddress.Loopback.ToString(), Port = 8765 };

        private CanvasMcpConnectionSettings Read()
        {
            if (File.Exists(_path))
            {
                if (new FileInfo(_path).Length is <= 0 or > 16384)
                    throw new InvalidDataException("保存的 MCP 设置格式无效，请检查 mcp-settings.json。");
                var settings = JsonSerializer.Deserialize<CanvasMcpConnectionSettings>(File.ReadAllBytes(_path));
                Validate(settings, 2);
                return settings;
            }
            if (!File.Exists(_legacyPath)) return null;
            if (new FileInfo(_legacyPath).Length is <= 0 or > 16384)
            {
                System.Diagnostics.Trace.WriteLine("[MCP] 旧连接配置格式无效，使用默认停用设置；原文件保留。");
                return null;
            }
            if (!ImageColorChanger.Core.CurrentUserDataProtection.TryUnprotect(File.ReadAllBytes(_legacyPath), Entropy, out byte[] clear, out int error))
            {
                System.Diagnostics.Trace.WriteLine($"[MCP] 旧连接配置解密失败（Windows 错误 {error}），使用默认停用设置；原文件保留。");
                return null;
            }
            CanvasMcpConnectionSettings migrated;
            try
            {
                migrated = JsonSerializer.Deserialize<CanvasMcpConnectionSettings>(clear);
                Validate(migrated, 1);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException)
            {
                System.Diagnostics.Trace.WriteLine("[MCP] 旧连接配置内容无效，使用默认停用设置；原文件保留。");
                return null;
            }
            finally { CryptographicOperations.ZeroMemory(clear); }
            migrated.Version = 2;
            Write(migrated); // 旧端口、模块和账号偏好迁移；旧令牌不写入新文件。
            return migrated;
        }

        private static void Validate(CanvasMcpConnectionSettings settings, int version)
        {
            bool InvalidId(string id) => id != null && (id.Length != 64 || !Array.TrueForAll(id.ToCharArray(), Uri.IsHexDigit));
            if (settings == null || settings.Version != version || InvalidId(settings.IdentityId) || InvalidId(settings.OwnerId) ||
                settings.Port < 1 || settings.Port > 65535 || settings.Address != null &&
                (!IPAddress.TryParse(settings.Address, out var address) || !CanvasMcpServerOptions.IsAllowedAddress(address)))
                throw new InvalidDataException("保存的 MCP 设置格式无效，请检查连接配置。");
        }

        private void Write(CanvasMcpConnectionSettings settings)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(settings);
            string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { stream.Write(bytes); stream.Flush(true); }
                File.Move(temporary, _path, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private T Locked<T>(Func<T> action)
        {
            using var mutex = new Mutex(false, _mutexName);
            bool entered = false;
            try
            {
                try { entered = mutex.WaitOne(TimeSpan.FromSeconds(5)); }
                catch (AbandonedMutexException) { entered = true; }
                if (!entered) throw new IOException("MCP 连接信息正在使用，请稍后重试。");
                return action();
            }
            finally { if (entered) mutex.ReleaseMutex(); }
        }
    }

    public sealed class CanvasMcpConnectionSettings
    {
        [JsonPropertyName("Version")]
        public int Version { get; set; } = 2;
        [JsonPropertyName("EnabledOnStartup")]
        public bool EnabledOnStartup { get; set; }
        [JsonPropertyName("EnabledModules")]
        public string[] EnabledModules { get; set; }
        [JsonPropertyName("OwnerId")]
        public string OwnerId { get; set; }
        [JsonPropertyName("IdentityId")]
        public string IdentityId { get; set; }
        [JsonPropertyName("Address")]
        public string Address { get; set; }
        [JsonPropertyName("Port")]
        public int Port { get; set; } = 8765;
    }
}
