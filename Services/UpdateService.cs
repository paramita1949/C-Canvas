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
    /// 服务端升级计划的下载与校验执行器
    /// </summary>
    public partial class UpdateService
    {
        private static readonly UpdateEndpointSelector EndpointSelector = new();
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

        /// <summary>测试注入用：替换内部 HttpClient（传 null 恢复默认）。</summary>
        internal static void SetHttpClientForTests(HttpClient? client)
        {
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

        // 兼容旧调用者，但不再保存基础地址或内置网盘回退。
        public static IReadOnlyList<string> GetDownloadBaseUrls() => Array.Empty<string>();
        public static void SetDownloadBaseUrls(IEnumerable<string>? baseUrls) { }

        /// <summary>只返回最近服务端计划中的更新记录，不发起独立日志请求。</summary>
        public static Task<string?> GetTotalUpdateNotesAsync(CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult<string?>(Updates.UpdateCoordinator.Instance.Current?.Plan.ReleaseNotes
                ?? _lastCheckedVersionInfo?.ReleaseNotes ?? "");
        }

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
        /// 获取服务端登记的指定版本更新说明
        /// </summary>
        public static async Task<string?> GetVersionReadmeAsync(string version)
        {
            var options = await Updates.UpdateCoordinator.Instance.GetRollbackOptionsAsync();
            var option = options.FirstOrDefault(item => item.Version == version);
            if (option == null) return null;
            var response = await new Updates.UpdatePlanClient().RequestAsync("update-plan", "rollback", version, option.PackageType);
            if (response.Status != "plan") throw new IOException(response.Message ?? "无法取得该版本的更新记录");
            return response.Plan.ReleaseNotes;
        }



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
        /// 从多个地址尝试下载单个文件（带轮询）
        /// </summary>
        /// <returns>返回 (是否成功, 下载的字节数)</returns>
        private static async Task<(bool success, long bytesDownloaded)> DownloadFileWithMultiSourceAsync(
            UpdateFileInfo file, VersionInfo versionInfo, string filePath, long currentDownloadedBytes,
            IProgress<(long, long)>? progress, CancellationToken cancellationToken)
        {
            // 使用固定的本次下载快照，只按服务端下发的加速线路顺序尝试。
            var candidates = GetPackageDownloadCandidates(file, versionInfo);
            for (int i = 0; i < candidates.Count; i++)
            {
                var downloadUrl = candidates[i];
                var baseUrl = new Uri(downloadUrl).GetLeftPart(UriPartial.Authority);

                    // 每个地址重试2次
                    for (int retry = 0; retry < 2; retry++)
                    {
                        try
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            using var headerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                            headerCts.CancelAfter(_downloadHeaderTimeout);
                            using (var response = await SendPackageRequestAsync(downloadUrl, headerCts.Token,
                                requireHttps: true).ConfigureAwait(false))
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
                    throw new IOException("服务端未提供更新包，请重新检查更新。");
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

    }
}
