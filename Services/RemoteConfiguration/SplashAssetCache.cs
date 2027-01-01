using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using SkiaSharp;

namespace ImageColorChanger.Services.RemoteConfiguration
{
    internal sealed class SplashAssetEntry
    {
        [JsonPropertyName("id")] public string Id { get; set; }
        [JsonPropertyName("sha256")] public string Sha256 { get; set; }
        [JsonPropertyName("size")] public int Size { get; set; }
        [JsonPropertyName("extension")] public string Extension { get; set; }
        [JsonPropertyName("urls")] public string[] Urls { get; set; }
        [JsonPropertyName("start_at")] public DateTimeOffset? StartAt { get; set; }
        [JsonPropertyName("end_at")] public DateTimeOffset? EndAt { get; set; }
    }
    internal sealed class SplashAssetConfiguration
    {
        [JsonPropertyName("enabled")] public bool Enabled { get; set; }
        [JsonPropertyName("download_policy")] public SplashDownloadPolicy DownloadPolicy { get; set; }
        [JsonPropertyName("images")] public SplashAssetEntry[] Images { get; set; } = Array.Empty<SplashAssetEntry>();
    }
    internal sealed class SplashDownloadPolicy
    {
        [JsonPropertyName("version")] public int Version { get; set; }
        [JsonPropertyName("source_timeout_seconds")] public int SourceTimeoutSeconds { get; set; }
        [JsonPropertyName("headers_timeout_seconds")] public int HeadersTimeoutSeconds { get; set; }
        [JsonPropertyName("idle_timeout_seconds")] public int IdleTimeoutSeconds { get; set; }
        [JsonPropertyName("image_timeout_seconds")] public int ImageTimeoutSeconds { get; set; }
        [JsonPropertyName("batch_timeout_seconds")] public int BatchTimeoutSeconds { get; set; }
        [JsonPropertyName("max_retries")] public int MaxRetries { get; set; }
        [JsonPropertyName("retry_delay_seconds")] public int RetryDelaySeconds { get; set; }
        [JsonPropertyName("failure_mode")] public string FailureMode { get; set; }

        // Compatibility only: new servers always deliver an explicit, validated policy.
        internal static SplashDownloadPolicy Legacy => new() { Version = 1, SourceTimeoutSeconds = 120,
            HeadersTimeoutSeconds = 30, IdleTimeoutSeconds = 120, ImageTimeoutSeconds = 480,
            BatchTimeoutSeconds = 7200, MaxRetries = 0, RetryDelaySeconds = 0, FailureMode = "next_source" };

        internal void Validate()
        {
            if (Version != 1 || SourceTimeoutSeconds < 1 || SourceTimeoutSeconds > 600 ||
                HeadersTimeoutSeconds < 1 || HeadersTimeoutSeconds > 120 ||
                IdleTimeoutSeconds < 1 || IdleTimeoutSeconds > 120 ||
                ImageTimeoutSeconds < 1 || ImageTimeoutSeconds > 1800 ||
                BatchTimeoutSeconds < 1 || BatchTimeoutSeconds > 7200 ||
                MaxRetries < 0 || MaxRetries > 3 || RetryDelaySeconds < 0 || RetryDelaySeconds > 30 ||
                (FailureMode != "next_source" && FailureMode != "stop"))
                throw new InvalidDataException("Unsupported or invalid splash download policy.");
        }
    }
    internal sealed class SplashAssetCache
    {
        internal static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CanvasCast", "RemoteConfiguration", "splash");
        internal const int MaxImageBytes = 8 * 1024 * 1024;
        private readonly string _root;
        internal SplashAssetCache(string root) { _root = Path.GetFullPath(root); }
        internal static IReadOnlyList<string> GetDefaultImagePaths() => new SplashAssetCache(DefaultRoot).GetImagePaths();

        internal static void Validate(SplashAssetConfiguration configuration)
        {
            if (configuration?.Images == null || configuration.Images.Length > 32) throw new InvalidDataException("Invalid image count.");
            configuration.DownloadPolicy?.Validate();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            long total = 0;
            foreach (var image in configuration.Images)
            {
                if (image == null || string.IsNullOrWhiteSpace(image.Id) || image.Id.Length > 128 || !ids.Add(image.Id) ||
                    image.Sha256?.Length != 64 || !image.Sha256.All(Uri.IsHexDigit) ||
                    image.Size <= 0 || image.Size > MaxImageBytes ||
                    !new[] { ".png", ".jpg", ".jpeg", ".webp", ".bmp" }.Contains(image.Extension, StringComparer.OrdinalIgnoreCase) ||
                    image.Urls == null || image.Urls.Length == 0 || image.Urls.Length > 4 ||
                    image.Urls.Any(url => url?.Length > 2048 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || !RemoteHttpTransport.IsSafeAssetUri(uri)) ||
                    (image.StartAt.HasValue && image.EndAt.HasValue && image.StartAt >= image.EndAt))
                    throw new InvalidDataException("Invalid splash image entry.");
                total += image.Size;
            }
            if (total > 128L * 1024 * 1024) throw new InvalidDataException("Image pool exceeds size limit.");
        }

        internal string GetAssetPath(SplashAssetEntry image) => Path.Combine(_root, "assets", image.Sha256.ToLowerInvariant() + image.Extension.ToLowerInvariant());

        internal bool IsValidFile(SplashAssetEntry image)
        {
            try
            {
                string path = GetAssetPath(image);
                if (!File.Exists(path) || new FileInfo(path).Length != image.Size) return false;
                using var file = File.OpenRead(path);
                if (!Convert.ToHexString(SHA256.HashData(file)).Equals(image.Sha256, StringComparison.OrdinalIgnoreCase)) return false;
                return IsDecodable(path);
            }
            catch { return false; }
        }

        internal bool TryReuseLocal(SplashAssetEntry image, IReadOnlyList<string> candidates, CancellationToken token)
        {
            foreach (string candidate in candidates)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (!Path.GetExtension(candidate).Equals(image.Extension, StringComparison.OrdinalIgnoreCase) ||
                        !File.Exists(candidate) || new FileInfo(candidate).Length != image.Size) continue;
                    using (var file = File.OpenRead(candidate))
                    {
                        if (!Convert.ToHexString(SHA256.HashData(file)).Equals(image.Sha256, StringComparison.OrdinalIgnoreCase)) continue;
                    }
                    token.ThrowIfCancellationRequested();
                    // Store validates the hash, dimensions and complete decode again; original local bytes stay untouched.
                    Store(image, File.ReadAllBytes(candidate));
                    return true;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { /* Invalid/missing local file is not a reason to skip the network repair. */ }
            }
            return false;
        }

        private static bool IsDecodable(string path)
        {
            using var codec = SKCodec.Create(path);
            if (codec == null || codec.Info.Width <= 0 || codec.Info.Height <= 0 ||
                codec.Info.Width > 8192 || codec.Info.Height > 8192 || (long)codec.Info.Width * codec.Info.Height > 32000000) return false;
            using var bitmap = new SKBitmap(codec.Info);
            return codec.GetPixels(bitmap.Info, bitmap.GetPixels()) == SKCodecResult.Success;
        }

        private static bool HasSafeDimensions(string path)
        {
            using var codec = SKCodec.Create(path);
            return codec != null && codec.Info.Width > 0 && codec.Info.Height > 0 &&
                codec.Info.Width <= 8192 && codec.Info.Height <= 8192 &&
                (long)codec.Info.Width * codec.Info.Height <= 32000000;
        }

        internal void Store(SplashAssetEntry image, byte[] bytes)
        {
            if (bytes.Length != image.Size || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(image.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Image integrity check failed.");
            string path = GetAssetPath(image);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            // Serialize writers across installations sharing this user cache; no waiting on the UI thread.
            using var writeLease = new FileStream(Path.Combine(_root, "write.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            if (IsValidFile(image)) return;
            var files = Directory.EnumerateFiles(Path.GetDirectoryName(path)).Take(2049).Select(file => new FileInfo(file)).ToArray();
            long oldSize = File.Exists(path) ? new FileInfo(path).Length : 0;
            if (files.Length > 2048 || (files.Length == 2048 && !File.Exists(path)) ||
                files.Sum(file => file.Length) - oldSize + bytes.Length > 512L * 1024 * 1024)
                throw new IOException("Splash cache capacity reached.");
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, bytes);
                if (!IsDecodable(temporary)) throw new InvalidDataException("Unsupported or damaged image.");
                File.Move(temporary, path, overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal void Commit(SplashAssetConfiguration configuration)
        {
            Directory.CreateDirectory(_root);
            string temporary = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                byte[] clear = System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(configuration));
                try { File.WriteAllBytes(temporary, ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser)); }
                finally { CryptographicOperations.ZeroMemory(clear); }
                File.Move(temporary, Path.Combine(_root, "current.dpapi"), overwrite: true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        internal IReadOnlyList<string> GetImagePaths()
        {
            try
            {
                string path = Path.Combine(_root, "current.dpapi");
                bool legacy = !File.Exists(path);
                if (legacy) path = Path.Combine(_root, "current.json");
                if (!File.Exists(path) || new FileInfo(path).Length > 65536) return Array.Empty<string>();
                byte[] stored = File.ReadAllBytes(path);
                byte[] clear = stored;
                if (!legacy && !ImageColorChanger.Core.CurrentUserDataProtection.TryUnprotect(stored, null, out clear, out _))
                    return Array.Empty<string>();
                SplashAssetConfiguration configuration;
                try { configuration = JsonSerializer.Deserialize<SplashAssetConfiguration>(clear); }
                finally { CryptographicOperations.ZeroMemory(clear); }
                Validate(configuration);
                if (legacy) Commit(configuration);
                if (!configuration.Enabled) return Array.Empty<string>();
                var now = DateTimeOffset.UtcNow;
                return configuration.Images.Where(image => (!image.StartAt.HasValue || image.StartAt <= now) &&
                    (!image.EndAt.HasValue || image.EndAt > now) && File.Exists(GetAssetPath(image)) &&
                    new FileInfo(GetAssetPath(image)).Length == image.Size && HasSafeDimensions(GetAssetPath(image))).Select(GetAssetPath).ToArray();
            }
            catch { return Array.Empty<string>(); }
        }
    }
}
