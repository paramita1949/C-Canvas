using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace ImageColorChanger.Services.Automation
{
    /// <summary>用户级 DPAPI 加密连接信息及启用偏好；旧配置缺少偏好时默认关闭。</summary>
    public sealed class CanvasMcpConnectionStore
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("CanvasCast.MCP.Connection.v1");
        private readonly string _path;
        private readonly string _mutexName;

        public CanvasMcpConnectionStore(string path = null)
        {
            _path = Path.GetFullPath(path ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CanvasCast", "Automation", "mcp-connection.dat"));
            _mutexName = "Local\\CanvasCast.McpStore." + Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(_path.ToUpperInvariant())));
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

        // 同一账号重启保留令牌；首次安全迁移及切换账号使旧连接令牌失效。
        internal bool BindAuthenticatedIdentity(string username) => Locked(() =>
        {
            if (string.IsNullOrWhiteSpace(username)) throw new ArgumentException("缺少认证账号标识。");
            string identity = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(username.Trim().ToUpperInvariant())));
            var settings = Read() ?? NewSettings();
            bool changed = settings.IdentityId != null && settings.IdentityId != identity;
            if (changed)
            {
                settings.OwnerId = null;
                settings.AccessToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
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
                settings.AccessToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                settings.EnabledOnStartup = false;
                Write(settings);
            }
            return (settings, changed);
        });

        public void RememberEndpoint(IPAddress address, int port, string expectedToken) => Locked(() =>
        {
            if (address == null || !IPAddress.IsLoopback(address) && !CanvasMcpServerOptions.IsPrivateAddress(address) || port < 1 || port > 65535)
                throw new ArgumentException("MCP 保存地址或端口无效。");
            var settings = Read() ?? throw new InvalidOperationException("MCP 连接信息不存在，请重新开启。");
            if (!string.Equals(settings.AccessToken, expectedToken, StringComparison.Ordinal))
                throw new InvalidOperationException("MCP 令牌已被重置，请重新开启并复制连接信息。");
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

        public CanvasMcpConnectionSettings ResetAccessToken() => Locked(() =>
        {
            CanvasMcpConnectionSettings settings;
            try { settings = Read() ?? NewSettings(); }
            catch (InvalidDataException) { settings = NewSettings(); }
            catch (CryptographicException) { settings = NewSettings(); }
            catch (JsonException) { settings = NewSettings(); }
            settings.AccessToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            settings.EnabledOnStartup = false;
            Write(settings);
            return settings;
        });

        private static CanvasMcpConnectionSettings NewSettings() => new()
        { AccessToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), Address = IPAddress.Loopback.ToString(), Port = 8765 };

        private CanvasMcpConnectionSettings Read()
        {
            if (!File.Exists(_path)) return null;
            if (new FileInfo(_path).Length is <= 0 or > 16384)
                throw new InvalidDataException("保存的 MCP 连接信息无效；未更换令牌，请使用“重置访问令牌”修复。");
            byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(_path), Entropy, DataProtectionScope.CurrentUser);
            try
            {
                var settings = JsonSerializer.Deserialize<CanvasMcpConnectionSettings>(clear);
                if (settings == null || settings.Version != 1 || settings.AccessToken?.Length != 64 ||
                    settings.IdentityId != null && (settings.IdentityId.Length != 64 || !Array.TrueForAll(settings.IdentityId.ToCharArray(), Uri.IsHexDigit)) ||
                    settings.OwnerId != null && (settings.OwnerId.Length != 64 || !Array.TrueForAll(settings.OwnerId.ToCharArray(), Uri.IsHexDigit)) ||
                    !Array.TrueForAll(settings.AccessToken.ToCharArray(), Uri.IsHexDigit) || settings.Port < 1 || settings.Port > 65535 ||
                    settings.Address != null && (!IPAddress.TryParse(settings.Address, out var address) || !IPAddress.IsLoopback(address) && !CanvasMcpServerOptions.IsPrivateAddress(address)))
                    throw new InvalidDataException("保存的 MCP 连接信息无效；未更换令牌，请使用“重置访问令牌”修复。");
                return settings;
            }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }

        private void Write(CanvasMcpConnectionSettings settings)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path));
            byte[] clear = JsonSerializer.SerializeToUtf8Bytes(settings);
            string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var secured = ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser);
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { stream.Write(secured); stream.Flush(true); }
                File.Move(temporary, _path, true);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(clear);
                if (File.Exists(temporary)) File.Delete(temporary);
            }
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
        public int Version { get; set; } = 1;
        public bool EnabledOnStartup { get; set; }
        public string[] EnabledModules { get; set; }
        public string AccessToken { get; set; }
        public string OwnerId { get; set; }
        public string IdentityId { get; set; }
        public string Address { get; set; }
        public int Port { get; set; } = 8765;
    }
}
