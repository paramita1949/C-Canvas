using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace ImageColorChanger.Services
{
    /// <summary>
    /// 更新文件信息
    /// </summary>
    public class UpdateFileInfo
    {
        public string FileName { get; set; } = "";
        public string DownloadUrl { get; set; } = "";
        public long FileSize { get; set; }
        public long ExpectedFileSize { get; set; }
        public string Sha256 { get; set; } = "";
        public List<string> DownloadUrls { get; set; } = new();
        public string PackageType { get; set; } = "update";
        public bool Emergency { get; set; }
        public int ManifestSchema { get; set; }
        public long ManifestExpiresAt { get; set; }
    }

    /// <summary>
    /// 版本信息模型
    /// </summary>
    public class VersionInfo
    {
        public string Version { get; set; } = "";
        public Updates.UpdatePlan Plan { get; set; }
        public List<UpdateFileInfo> Files { get; set; } = new List<UpdateFileInfo>();
        public string PackageType => Files.FirstOrDefault()?.PackageType ?? "update";
        public bool IsEmergency => Files.Count == 1 && Files[0].ManifestSchema >= 2 && Files[0].Emergency;
        public string ReleaseNotes { get; set; } = "";
        
        // 兼容旧代码
        public string DownloadUrl 
        { 
            get => Files.FirstOrDefault()?.DownloadUrl ?? "";
            set { }
        }
        public long FileSize 
        { 
            get => Files.Sum(f => f.FileSize);
            set { }
        }
    }

#nullable enable

    /// <summary>
    /// 自动更新服务（基于 Cloudflare R2）
    /// </summary>
    public partial class UpdateService
    {
        // 唯一永久升级地址：只保留 pan.019890311.xyz，客户端不再内置任何 IP 或其它域名镜像。
        // 网站版本策略下发时覆盖该地址；下发为空或失败时始终回落到这个永久域名。
        public const string PermanentDownloadBaseUrl = "https://pan.019890311.xyz/raw";

        private static readonly object DownloadEndpointGate = new();
        private static string[] _downloadBaseUrls = new[] { PermanentDownloadBaseUrl };
        private static string _currentBaseUrl = PermanentDownloadBaseUrl;

        private static readonly string[] VERSION_DIR_PREFIXES = new[] { "v", "V" };
        private static readonly string[] VERSION_LIST_FILES = new[] { "versions.txt" };
        
        // 尝试自动发现的文件名列表（如果 files.txt 不存在时使用）
        // 优先级：压缩包 > DLL > 资源文件 > 配置文件
        private static readonly UpdateEndpointSelector EndpointSelector = new();
        private static HttpClient _httpClient = CreateDefaultHttpClient();
        private const int RollbackRequestTimeoutSeconds = 6;
        private static TimeSpan _downloadHeaderTimeout = TimeSpan.FromSeconds(8);
        private static TimeSpan _downloadIdleTimeout = TimeSpan.FromSeconds(15);
        public static string LastDownloadError { get; private set; } = "";
        public static string LastInstallationError { get; private set; } = "";

        internal static void SetDownloadTimeoutsForTests(TimeSpan? headerTimeout = null, TimeSpan? idleTimeout = null,
            TimeSpan? speedWindow = null, long? minimumBytesPerSecond = null)
        {
            _downloadHeaderTimeout = headerTimeout ?? TimeSpan.FromSeconds(8);
            _downloadIdleTimeout = idleTimeout ?? TimeSpan.FromSeconds(15);
            _downloadSpeedWindow = speedWindow ?? TimeSpan.FromSeconds(12);
            _downloadMinimumBytesPerSecond = minimumBytesPerSecond ?? 16 * 1024;
        }

        // 升级检查的时限保护：整体检查与单地址探测都有上限，避免长时间卡在某个地址上无反馈。
        private const int DefaultUpdateCheckOverallTimeoutSeconds = 20;
        private const int DefaultHealthProbeOverallTimeoutSeconds = 8;
        private const int DefaultHealthProbeTimeoutSeconds = 4;
        private static int _updateCheckOverallTimeoutSeconds = DefaultUpdateCheckOverallTimeoutSeconds;
        private static int _healthProbeOverallTimeoutSeconds = DefaultHealthProbeOverallTimeoutSeconds;
        private static int _healthProbeTimeoutSeconds = DefaultHealthProbeTimeoutSeconds;

        // 单次 latest.txt/files.txt 请求的超时（内部实现共用同一个值）。
        private const int MetadataRequestTimeoutSeconds = 8;
        
        // 保存最新检查到的版本信息（用于显示更新提示）
        private static VersionInfo? _lastCheckedVersionInfo = null;

        static UpdateService()
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

            // 强制启用 TLS 1.2 和 TLS 1.3（兼容 Cloudflare SSL）
            System.Net.ServicePointManager.SecurityProtocol =
                System.Net.SecurityProtocolType.Tls12 |
                System.Net.SecurityProtocolType.Tls13;

        }

        private static HttpClient CreateDefaultHttpClient()
        {
            var client = new HttpClient();
            client.DefaultRequestHeaders.Add("User-Agent", "Canvas-Cast-Updater");
            client.Timeout = TimeSpan.FromMinutes(5);
            return client;
        }

        /// <summary>测试注入用：替换内部 HttpClient（传 null 恢复默认）。</summary>
        internal static void SetHttpClientForTests(HttpClient? client)
        {
            _httpClient = client ?? CreateDefaultHttpClient();
            _packageHttpClient = client ?? CreatePackageHttpClient();
        }

        /// <summary>测试注入用：缩短升级检查各段超时（传 null 恢复默认值），保证测试快速且确定。</summary>
        internal static void SetTimeoutsForTests(int? updateCheckOverallSeconds = null, int? healthProbeOverallSeconds = null, int? healthProbeSeconds = null)
        {
            _updateCheckOverallTimeoutSeconds = updateCheckOverallSeconds ?? DefaultUpdateCheckOverallTimeoutSeconds;
            _healthProbeOverallTimeoutSeconds = healthProbeOverallSeconds ?? DefaultHealthProbeOverallTimeoutSeconds;
            _healthProbeTimeoutSeconds = healthProbeSeconds ?? DefaultHealthProbeTimeoutSeconds;
        }

        /// <summary>测试注入用：清空“最近一次检查到的版本”缓存，避免静态状态串场。</summary>
        internal static void ClearLastCheckedVersionInfoForTests()
        {
            _lastCheckedVersionInfo = null;
        }
        
        /// <summary>
        /// 获取最后一次检查到的版本信息（如果有新版本）
        /// </summary>
        public static VersionInfo? GetLastCheckedVersionInfo() => _lastCheckedVersionInfo;

        /// <summary>
        /// 最近一次升级检查是否所有地址都不可达。
        /// true 表示没有任何地址返回过响应（网络/服务器问题），false 表示“已是最新版本”这类正常结论。
        /// </summary>
        public static bool LastCheckFailedToReachAnyEndpoint { get; private set; }

        public static IReadOnlyList<string> GetDownloadBaseUrls()
        {
            return GetDownloadBaseUrlsSnapshot();
        }

        public static void SetDownloadBaseUrls(IEnumerable<string>? baseUrls)
        {
            var normalized = (baseUrls ?? Array.Empty<string>())
                .Select(NormalizeDownloadBaseUrl)
                .Where(url => !string.IsNullOrEmpty(url))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            lock (DownloadEndpointGate)
            {
                // 空列表不再关闭升级链路，而是回到唯一永久地址，保证客户端始终有一个可用升级源。
                var effective = normalized.Length > 0 ? normalized : new[] { PermanentDownloadBaseUrl };
                _downloadBaseUrls = effective;
                _currentBaseUrl = effective[0];
            }

            // 地址集合变了，之前的健康记录不再适用。
            EndpointSelector.Reset();
        }

        private static string[] GetDownloadBaseUrlsSnapshot()
        {
            lock (DownloadEndpointGate)
            {
                return _downloadBaseUrls.ToArray();
            }
        }

        /// <summary>按“最近可用地址优先、失败地址靠后”的顺序取候选地址快照。</summary>
        internal static IReadOnlyList<string> GetOrderedDownloadBaseUrlsSnapshot()
        {
            return EndpointSelector.Order(GetDownloadBaseUrlsSnapshot());
        }

        private static string NormalizeDownloadBaseUrl(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri))
            {
                return string.Empty;
            }

            if ((uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(uri.UserInfo) || UpdatePackageManifest.IsGitHubHost(uri.Host))
            {
                return string.Empty;
            }

            return uri.AbsoluteUri.TrimEnd('/');
        }

        /// <summary>
        /// 获取可回退版本列表（仅返回小于等于当前版本且存在 files.txt 的版本）
        /// </summary>
        public static Task<string?> GetTotalUpdateNotesAsync(CancellationToken token = default) =>
            TryGetStringWithTimeoutAsync(PermanentDownloadBaseUrl + "/read.txt", MetadataRequestTimeoutSeconds, token);

        public static async Task<List<string>> GetRollbackVersionsAsync()
        {
            var options = await Updates.UpdateCoordinator.Instance.GetRollbackOptionsAsync();
            return options.Select(option => option.Version).Distinct().ToList();
        }

        /// <summary>
        /// 获取指定版本的更新信息（用于手动升级/回退）
        /// </summary>
        public static async Task<VersionInfo?> GetVersionInfoAsync(string version)
        {
            var options = await Updates.UpdateCoordinator.Instance.GetRollbackOptionsAsync();
            var option = options.FirstOrDefault(item => item.Version == version);
            return option == null ? null : await Updates.UpdateCoordinator.Instance.CheckAsync("rollback", version, option.PackageType);
        }

        /// <summary>
        /// 获取指定版本的更新说明（read.txt）
        /// </summary>
        public static async Task<string?> GetVersionReadmeAsync(string version)
        {
            var options = await Updates.UpdateCoordinator.Instance.GetRollbackOptionsAsync();
            return options.FirstOrDefault(item => item.Version == version)?.ReleaseNotes;
        }

        /// <summary>更新窗口直接读取根目录唯一的总更新日志 read.txt，不按版本拆分或拼接。</summary>


        /// <summary>
        /// 获取当前应用程序版本（最佳实践：优先产品版本 Version/InformationalVersion）
        /// </summary>
        public static string GetCurrentVersion()
        {
            try
            {
                // 优先使用产品版本（通常由 .csproj 的 <Version> 生成）
                var assembly = System.Reflection.Assembly.GetEntryAssembly()
                    ?? System.Reflection.Assembly.GetExecutingAssembly();

                var infoVersionAttr = assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                    .FirstOrDefault() as System.Reflection.AssemblyInformationalVersionAttribute;

                if (infoVersionAttr != null && !string.IsNullOrWhiteSpace(infoVersionAttr.InformationalVersion))
                {
                    // 去掉可能附带的 +commit/hash 等元数据
                    var versionStr = infoVersionAttr.InformationalVersion.Split('+')[0].Trim();
                    if (!string.IsNullOrWhiteSpace(versionStr))
                    {
                        return versionStr;
                    }
                }

                // 次优先：文件版本（Windows 文件属性）
                var fileVersionAttr = assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyFileVersionAttribute), false)
                    .FirstOrDefault() as System.Reflection.AssemblyFileVersionAttribute;
                if (fileVersionAttr != null && !string.IsNullOrWhiteSpace(fileVersionAttr.Version))
                {
                    return fileVersionAttr.Version.Trim();
                }

                // 最后回退：程序集版本（更偏二进制兼容，不建议作为更新判断主键）
                var assemblyVersion = assembly.GetName().Version;
                if (assemblyVersion != null)
                {
                    // 支持3位或4位版本号（例如：5.3.5 或 5.8.6.3）
                    if (assemblyVersion.Revision > 0)
                    {
                        return $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{assemblyVersion.Build}.{assemblyVersion.Revision}";
                    }
                    else
                    {
                        return $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{assemblyVersion.Build}";
                    }
                }

                // 如果都失败，返回默认版本
                return "5.3.5";
            }
            catch
            {
                return "5.3.5";
            }
        }

        /// <summary>
        /// 检查是否有新版本（带重试机制和多地址切换）
        /// </summary>
        public static async Task<VersionInfo?> CheckForUpdatesAsync()
        {
            var coordinator = Updates.UpdateCoordinator.Instance;
            _lastCheckedVersionInfo = await coordinator.CheckAsync();
            LastCheckFailedToReachAnyEndpoint = coordinator.LastCheckStatus != "none" && coordinator.LastCheckStatus != "plan";
            return _lastCheckedVersionInfo;
        }

        /// <summary>
        /// 并行探测候选地址的 latest.txt，返回第一个可用地址；全部失败返回 null。
        /// 单地址时直接返回该地址，避免额外探测开销。
        /// </summary>


        /// <summary>
        /// 检查是否有新版本（内部实现）。
        /// 返回 (版本信息, 是否读到了该地址的 latest.txt)：
        /// 第二个值用于区分“确实已是最新版本”和“该地址根本连不上/没有 latest.txt”，
        /// 否则超时会被当作“已是最新版本”，UI 就会给出错误反馈。
        /// </summary>


        /// <summary>
        /// 通用重试机制（引用类型）
        /// </summary>
        private static async Task<T?> RetryAsync<T>(Func<Task<T?>> operation, int maxRetries = 3, int retryDelayMs = 2000) where T : class
        {
            int attempt = 0;
            Exception? lastException = null;

            while (attempt < maxRetries)
            {
                try
                {
                    attempt++;
                    var result = await operation();
                    return result;
                }
                catch (Exception ex)
                {
                    lastException = ex;
                    
                    // 如果不是最后一次尝试，等待后重试
                    if (attempt < maxRetries)
                    {
                        await Task.Delay(retryDelayMs);
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// 通用重试机制（布尔返回值）
        /// </summary>
        private static async Task<bool> RetryAsync(Func<Task<bool>> operation, int maxRetries = 3, int retryDelayMs = 2000)
        {
            int attempt = 0;
            Exception? lastException = null;

            while (attempt < maxRetries)
            {
                try
                {
                    attempt++;
                    var result = await operation();
                    if (result)
                    {
                        return true;
                    }
                    
                    // 如果返回false但没有异常，不重试（比如404情况）
                    return false;
                }
                catch (Exception ex)
                {
                    lastException = ex;
                    
                    // 如果不是最后一次尝试，等待后重试
                    if (attempt < maxRetries)
                    {
                        await Task.Delay(retryDelayMs);
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// 获取更新文件列表
        /// </summary>


        /// <summary>
        /// 自动发现版本文件夹中的文件（按优先级尝试地址，找到文件后立即返回）
        /// </summary>


        /// <summary>
        /// 根据基础URL构建文件下载地址
        /// </summary>
        private static string BuildFileDownloadUrl(string baseUrl, string version, string fileName)
        {
            return $"{baseUrl}/v{version}/{fileName}";
        }

        /// <summary>
        /// 从多个地址尝试下载单个文件（带轮询）
        /// </summary>
        /// <returns>返回 (是否成功, 下载的字节数)</returns>
        private static async Task<(bool success, long bytesDownloaded)> DownloadFileWithMultiSourceAsync(
            UpdateFileInfo file, VersionInfo versionInfo, string filePath, long currentDownloadedBytes,
            IProgress<(long, long)>? progress, CancellationToken cancellationToken)
        {
            // 使用固定的本次下载快照，按服务端清单顺序尝试，包括网盘和其它备用通道。
            var candidates = GetPackageDownloadCandidates(file, versionInfo);
            for (int i = 0; i < candidates.Count; i++)
            {
                var downloadUrl = candidates[i];
                var baseUrl = GetDownloadBaseUrlsSnapshot().FirstOrDefault(value =>
                    downloadUrl.StartsWith(value.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase)) ??
                    new Uri(downloadUrl).GetLeftPart(UriPartial.Authority);

                    // 每个地址重试2次
                    for (int retry = 0; retry < 2; retry++)
                    {
                        try
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                            headerCts.CancelAfter(_downloadHeaderTimeout);
                            using (var response = await SendPackageRequestAsync(downloadUrl, headerCts.Token,
                                requireHttps: file.ManifestSchema >= 2).ConfigureAwait(false))
                            {
                                // 如果文件不存在（404），尝试下一个地址
                                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                                {
                                    break; // 跳出重试循环，尝试下一个地址
                                }

                                response.EnsureSuccessStatusCode();
                                if (response.StatusCode != System.Net.HttpStatusCode.OK)
                                    throw new IOException("下载线路没有返回完整安装包，已切换线路。");
                                var expectedLength = response.Content.Headers.ContentLength;
                                if (file.ExpectedFileSize > 0 && expectedLength.HasValue && expectedLength.Value != file.ExpectedFileSize)
                                    throw new IOException("下载线路返回的安装包大小与更新清单不符。");
                                file.FileSize = expectedLength ?? 0;
                                long TotalBytes() => versionInfo.Files.All(f => f.FileSize > 0) ? versionInfo.FileSize : 0;
                                long fileDownloadedBytes = 0;
                                var reportClock = Stopwatch.StartNew();
                                var speedClock = Stopwatch.StartNew();
                                long lastSpeedBytes = 0;
                                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                                progress?.Report((currentDownloadedBytes, TotalBytes()));
                                using (var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                                using (var fileStream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
                                {
                                    var buffer = new byte[65536];
                                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                                    while (true)
                                    {
                                        // ResponseHeadersRead 的 HttpClient.Timeout 不覆盖正文；每次读取单独限制无数据等待。
                                        readCts.CancelAfter(_downloadIdleTimeout);
                                        var bytesRead = await contentStream.ReadAsync(buffer.AsMemory(), readCts.Token).ConfigureAwait(false);
                                        readCts.CancelAfter(Timeout.InfiniteTimeSpan);
                                        if (bytesRead == 0) break;
                                        if (file.ExpectedFileSize > 0 && fileDownloadedBytes + bytesRead > file.ExpectedFileSize)
                                            throw new IOException("安装包超过更新清单规定的大小。");
                                        await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                                        hash.AppendData(buffer, 0, bytesRead);
                                        fileDownloadedBytes += bytesRead;
                                        if (i < candidates.Count - 1 && speedClock.Elapsed >= _downloadSpeedWindow)
                                        {
                                            var speed = (fileDownloadedBytes - lastSpeedBytes) / speedClock.Elapsed.TotalSeconds;
                                            if (speed < _downloadMinimumBytesPerSecond)
                                                throw new IOException("下载速度过慢，正在切换下一条加速或备用线路。");
                                            lastSpeedBytes = fileDownloadedBytes;
                                            speedClock.Restart();
                                        }
                                        if (reportClock.ElapsedMilliseconds >= 250)
                                        {
                                            progress?.Report((currentDownloadedBytes + fileDownloadedBytes, TotalBytes()));
                                            reportClock.Restart();
                                        }
                                    }
                                }
                                if (expectedLength.HasValue && fileDownloadedBytes != expectedLength.Value)
                                    throw new IOException($"{file.FileName} 下载不完整：{fileDownloadedBytes}/{expectedLength.Value} 字节");
                                if (fileDownloadedBytes == 0) throw new IOException($"{file.FileName} 下载内容为空");
                                if (file.ExpectedFileSize > 0 && fileDownloadedBytes != file.ExpectedFileSize)
                                    throw new IOException("安装包大小与更新清单不符。");
                                if (!string.IsNullOrEmpty(file.Sha256) &&
                                    !string.Equals(Convert.ToHexString(hash.GetHashAndReset()), file.Sha256, StringComparison.OrdinalIgnoreCase))
                                    throw new IOException("安装包 SHA-256 校验失败，已拒绝并切换线路。");
                                file.FileSize = fileDownloadedBytes;
                                file.DownloadUrl = downloadUrl;
                                progress?.Report((currentDownloadedBytes + fileDownloadedBytes, TotalBytes()));
                                EndpointSelector.MarkSuccess(baseUrl);
                                return (true, fileDownloadedBytes); // 下载成功，返回下载的字节数
                            }
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (OperationCanceledException ex)
                        {
                            LastDownloadError = "连接或接收更新数据超时，请重试或使用浏览器下载。";
                            ImageColorChanger.Utils.StartupPerfLogger.Error("Updater.Download.SourceTimeout", ex);
                            break; // 无数据的地址不再原地重试，直接切换下载源。
                        }
                        catch (Exception ex) when (ex is HttpRequestException || ex is IOException)
                        {
                            LastDownloadError = ex.Message;
                            ImageColorChanger.Utils.StartupPerfLogger.Error("Updater.Download.SourceFailed", ex);
                            // 如果是最后一次重试，跳出重试循环，尝试下一个地址
                            if (retry == 1)
                                break;
                        
                            // 否则等待1秒后重试当前地址
                            await Task.Delay(300, cancellationToken).ConfigureAwait(false);
                        }
                    }

                // 该地址的所有候选 URL 都失败，进入冷却期，下次优先使用其它地址。
                EndpointSelector.MarkFailure(baseUrl);
            }
            
            // 所有地址都失败
            return (false, 0);
        }

        /// <summary>
        /// 下载更新文件
        /// </summary>
        public static async Task<string?> DownloadUpdateAsync(VersionInfo versionInfo, IProgress<(long, long)>? progress = null, CancellationToken cancellationToken = default)
        {
            string? tempDir = null;
            LastDownloadError = "";
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                // 检查文件列表是否为空
                if (versionInfo.Files == null || versionInfo.Files.Count == 0)
                {
                    throw new Exception("未找到更新文件。\n\n请在服务器上创建 files.txt 文件，列出需要更新的文件。\n例如：\nupdate.zip\nCanvas Cast.dll");
                }

                if (versionInfo.Plan == null) throw new IOException("缺少服务端升级计划，请重新检查更新");
                versionInfo.Plan.Validate(GetCurrentVersion());
                versionInfo = versionInfo.Plan.ToVersionInfo();

                // 创建临时目录
                tempDir = Path.Combine(Path.GetTempPath(), "CanvasCastUpdate", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                // 不做串行 HEAD 预探测，大小直接从实际 GET 响应读取；未知大小仍可下载。
                long downloadedBytes = 0;
                
                foreach (var file in versionInfo.Files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var filePath = Path.GetFullPath(Path.Combine(tempDir, file.FileName));
                    if (!filePath.StartsWith(tempDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("更新文件路径无效");
                    Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
                    
                    // 使用多地址轮询下载单个文件
                    var (downloadSuccess, bytesDownloaded) = await DownloadFileWithMultiSourceAsync(
                        file,
                        versionInfo,
                        filePath, 
                        downloadedBytes, 
                        progress,
                        cancellationToken).ConfigureAwait(false);
                    
                    if (!downloadSuccess)
                    {
                        throw new IOException(string.IsNullOrEmpty(LastDownloadError)
                            ? $"无法下载 {file.FileName}，请重试或使用浏览器下载。" : LastDownloadError);
                    }
                    
                    // 更新已下载字节数
                    downloadedBytes += bytesDownloaded;
                    // 如果是压缩包，自动解压
                    if (IsCompressedFile(file.FileName))
                    {
                        await ExtractCompressedFileAsync(filePath, tempDir).ConfigureAwait(false);
                        cancellationToken.ThrowIfCancellationRequested();
                        
                        // 删除压缩包文件
                        File.Delete(filePath);
                    }
                }
                
                cancellationToken.ThrowIfCancellationRequested();
                if (versionInfo.PackageType == "installer")
                    Updates.InstallerUpdate.ValidatePackage(tempDir, versionInfo.Plan);
                else
                    _ = UpdateTransaction.CreatePlan(tempDir, AppDomain.CurrentDomain.BaseDirectory, versionInfo.Version, versionInfo.PackageType, versionInfo.Plan?.Package.InstallManifestSha256);
                ImageColorChanger.Utils.StartupPerfLogger.Mark("Updater.Download.Ready", $"Version={versionInfo.Version}; Type={versionInfo.PackageType}; Emergency={versionInfo.IsEmergency}");
                return tempDir; // 返回临时目录路径
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                CleanupIncompleteDownload(tempDir);
                throw;
            }
            catch (Exception ex)
            {
                LastDownloadError = ex.Message;
                Trace.WriteLine($"[Updater] download failed: {ex}");
                CleanupIncompleteDownload(tempDir);
                return null;
            }
        }

        internal static void CleanupIncompleteDownload(string? directory)
        {
            if (directory == null) return;
            var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "CanvasCastUpdate")) + Path.DirectorySeparatorChar;
            directory = Path.GetFullPath(directory);
            if (!directory.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return;
            try { Directory.Delete(directory, true); }
            catch (IOException ex) { Trace.WriteLine($"[Updater] cleanup: {ex.Message}"); }
            catch (UnauthorizedAccessException ex) { Trace.WriteLine($"[Updater] cleanup: {ex.Message}"); }
        }

        /// <summary>生成独立更新事务；不再按包内第一个EXE猜测安装器。</summary>


        /// <summary>
        /// 比较版本号
        /// </summary>
        private static int CompareVersions(string version1, string version2)
        {
            try
            {
                version1 = NormalizeVersion(version1) ?? version1;
                version2 = NormalizeVersion(version2) ?? version2;

                var v1Parts = version1.Split('.');
                var v2Parts = version2.Split('.');
                var maxLength = Math.Max(v1Parts.Length, v2Parts.Length);

                for (int i = 0; i < maxLength; i++)
                {
                    var v1Part = i < v1Parts.Length ? int.Parse(v1Parts[i]) : 0;
                    var v2Part = i < v2Parts.Length ? int.Parse(v2Parts[i]) : 0;

                    if (v1Part > v2Part) return 1;
                    if (v1Part < v2Part) return -1;
                }

                return 0;
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// 格式化文件大小
        /// </summary>
        public static string FormatFileSize(long bytes)
        {
            if (bytes == 0) return "未知大小";
            
            string[] sizes = { "B", "KB", "MB", "GB" };
            double len = bytes;
            int order = 0;

            while (len >= 1024 && order < sizes.Length - 1)
            {
                order++;
                len = len / 1024;
            }

            return $"{len:0.##} {sizes[order]}";
        }

        /// <summary>
        /// 判断是否为压缩文件
        /// </summary>
        private static bool IsCompressedFile(string fileName)
        {
            var extension = Path.GetExtension(fileName).ToLowerInvariant();
            return extension == ".zip" || extension == ".7z" || extension == ".rar";
        }

        /// <summary>
        /// 解压压缩文件
        /// </summary>
        private static async Task ExtractCompressedFileAsync(string archivePath, string extractPath)
        {
            await Task.Run(() =>
            {
                var extension = Path.GetExtension(archivePath).ToLowerInvariant();
                
                if (extension == ".zip")
                {
                    // 使用 .NET 内置的 ZIP 解压
                    using var archive = ZipFile.OpenRead(archivePath);
                    if (archive.Entries.Count > 8192 || archive.Entries.Sum(e => e.Length) > 2L * 1024 * 1024 * 1024)
                        throw new InvalidDataException("更新包解压后过大");
                    var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in archive.Entries)
                    {
                        string relative = entry.FullName.Replace('\\', '/').TrimEnd('/');
                        string target = UpdateTransaction.ResolvePath(extractPath, relative);
                        if (!entries.Add(relative) || ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000)
                            throw new InvalidDataException("更新包包含重复路径或符号链接");
                        if (entry.FullName.EndsWith('/')) Directory.CreateDirectory(target);
                        else { Directory.CreateDirectory(Path.GetDirectoryName(target)!); entry.ExtractToFile(target, false); }
                    }
                }
                else if (extension == ".7z" || extension == ".rar")
                {
                    // 7z 和 RAR 需要外部工具，这里尝试使用 7z.exe
                    var sevenZipPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "7z.exe");
                    
                    if (File.Exists(sevenZipPath))
                    {
                        var processInfo = new ProcessStartInfo
                        {
                            FileName = sevenZipPath,
                            Arguments = $"x \"{archivePath}\" -o\"{extractPath}\" -y",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true
                        };

                        using (var process = Process.Start(processInfo))
                        {
                            process?.WaitForExit();
                            
                            if (process?.ExitCode != 0)
                            {
                                throw new Exception($"解压失败，退出码: {process?.ExitCode}");
                            }
                        }
                    }
                    else
                    {
                        throw new FileNotFoundException("未找到 7z.exe，无法解压此格式的压缩包");
                    }
                }
            });
        }

        private static string? NormalizeVersion(string? version)
        {
            if (string.IsNullOrWhiteSpace(version))
            {
                return null;
            }

            var input = version.Trim();
            if (input.StartsWith("V", StringComparison.OrdinalIgnoreCase))
            {
                input = input.Substring(1);
            }

            if (!Regex.IsMatch(input, @"^\d+\.\d+\.\d+(\.\d+)?$"))
            {
                return null;
            }

            return input;
        }

        private static IEnumerable<string> ExtractVersions(string content)
        {
            var matches = Regex.Matches(content, @"V?(\d+\.\d+\.\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
            foreach (Match match in matches)
            {
                var normalized = NormalizeVersion(match.Value);
                if (!string.IsNullOrEmpty(normalized))
                {
                    yield return normalized;
                }
            }
        }

        private static List<string> BuildVersionBasePaths(string baseUrl, string version)
        {
            return VERSION_DIR_PREFIXES.Select(prefix => $"{baseUrl}/{prefix}{version}/").ToList();
        }

        private static List<string> BuildFilesListUrls(string baseUrl, string version)
        {
            var urls = new List<string>();

            // 兼容 v5.9.9.8 / V5.9.9.8
            urls.AddRange(VERSION_DIR_PREFIXES.Select(prefix => $"{baseUrl}/{prefix}{version}/files.txt"));
            // 兼容 5.9.9.8（无前缀）
            urls.Add($"{baseUrl}/{version}/files.txt");

            // 兼容大小写文件名差异
            urls.AddRange(VERSION_DIR_PREFIXES.Select(prefix => $"{baseUrl}/{prefix}{version}/Files.txt"));
            urls.Add($"{baseUrl}/{version}/Files.txt");

            return urls.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static List<string> BuildFileDownloadCandidateUrls(string baseUrl, string version, string fileName)
        {
            return VERSION_DIR_PREFIXES
                .Select(prefix => $"{baseUrl}/{prefix}{version}/{fileName}")
                .ToList();
        }

        private static List<string> BuildReadmeUrls(string baseUrl, string version)
        {
            var urls = new List<string>();

            urls.AddRange(VERSION_DIR_PREFIXES.Select(prefix => $"{baseUrl}/{prefix}{version}/read.txt"));
            urls.Add($"{baseUrl}/{version}/read.txt");
            urls.AddRange(VERSION_DIR_PREFIXES.Select(prefix => $"{baseUrl}/{prefix}{version}/Read.txt"));
            urls.Add($"{baseUrl}/{version}/Read.txt");

            return urls.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }



        private static async Task<string?> TryGetStringWithTimeoutAsync(string url, int timeoutSeconds, CancellationToken externalToken = default)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
                cts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                if (!response.IsSuccessStatusCode)
                {
                    return null;
                }

                var bytes = await response.Content.ReadAsByteArrayAsync(cts.Token);
                if (bytes == null || bytes.Length == 0)
                {
                    return string.Empty;
                }

                return DecodeTextPayload(bytes);
            }
            catch
            {
                return null;
            }
        }

        private static string DecodeTextPayload(byte[] bytes)
        {
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            try
            {
                return utf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                // Fall through to GB18030 for legacy ANSI/GBK mirror content.
            }

            try
            {
                var gb18030 = Encoding.GetEncoding("GB18030");
                return gb18030.GetString(bytes);
            }
            catch
            {
                return Encoding.UTF8.GetString(bytes);
            }
        }
    }
}




