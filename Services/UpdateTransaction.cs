using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
#if !CANVAS_STANDALONE_UPDATER
using ImageColorChanger.Utils;
#endif

namespace ImageColorChanger.Services
{
    public sealed class UpdateInstallFile
    {
        [JsonPropertyName("path")] public string Path { get; set; }
        [JsonPropertyName("sha256")] public string Sha256 { get; set; }
        [JsonPropertyName("size")] public long Size { get; set; }
    }

    public sealed class UpdateInstallManifest
    {
        [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; }
        [JsonPropertyName("version")] public string Version { get; set; }
        [JsonPropertyName("package_type")] public string PackageType { get; set; } = "update";
        [JsonPropertyName("files")] public List<UpdateInstallFile> Files { get; set; } = new();
        [JsonPropertyName("delete")] public List<UpdateInstallFile> Delete { get; set; } = new();
    }

    public sealed class UpdateInstallPlan
    {
        public string PackageRoot { get; set; }
        public string InstallRoot { get; set; }
        public string Version { get; set; }
        public string PackageType { get; set; }
        public List<UpdateInstallFile> Files { get; set; } = new();
        public List<UpdateInstallFile> Delete { get; set; } = new();
        public List<UpdateInstallFile> OwnedFiles { get; set; } = new();
        public int ParentPid { get; set; }
        public long ParentStartTicks { get; set; }
        public bool Restart { get; set; }
        public string SessionId { get; set; } = Guid.NewGuid().ToString("N");
        public string PlanId { get; set; }
        public string HealthNonce { get; set; } = Guid.NewGuid().ToString("N");
        public long AuthorizationExpiresAt { get; set; }
        public string TransactionDirectory { get; set; }
        public string EntryPoint { get; set; } = "CanvasCast.exe";
    }

    /// <summary>下载与安装解耦；普通包只覆盖，完整包只清理有内容哈希证明的程序文件。</summary>
    public static class UpdateTransaction
    {
        public const string ManifestName = "canvas-update.json";
        public const string OwnershipName = ".canvas-installed-files.json";

        public static string ResolvePath(string root, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative) || relative.Length > 240 || relative.Contains('\\') ||
                relative.Any(c => c < 32 || ":*?\"<>|".Contains(c)) || System.IO.Path.IsPathRooted(relative))
                throw new InvalidDataException("更新路径无效");
            var parts = relative.Split('/');
            if (parts.Any(p => p.Length == 0 || p == "." || p == ".." || p.EndsWith('.') || p.EndsWith(' ') ||
                Regex.IsMatch(p, @"\A(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|\z)", RegexOptions.IgnoreCase)))
                throw new InvalidDataException("更新路径无效");
            root = System.IO.Path.GetFullPath(root).TrimEnd(System.IO.Path.DirectorySeparatorChar);
            string path = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, relative));
            if (!path.StartsWith(root + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新路径越界");
            for (string current = path; current != null; current = System.IO.Path.GetDirectoryName(current))
            {
                if ((File.Exists(current) || Directory.Exists(current)) &&
                    (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("更新路径不能经过链接或联接目录");
                if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase)) break;
            }
            return path;
        }

        public static bool IsProtected(string relative)
        {
            var name = System.IO.Path.GetFileName(relative);
            return relative.StartsWith("data/", StringComparison.OrdinalIgnoreCase) ||
                relative.StartsWith(".git/", StringComparison.OrdinalIgnoreCase) ||
                relative.Equals(OwnershipName, StringComparison.OrdinalIgnoreCase) ||
                relative.Equals(".canvas-update.lock", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("config.json", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("appsettings.json", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("license.json", StringComparison.OrdinalIgnoreCase) || name.StartsWith(".auth", StringComparison.OrdinalIgnoreCase) ||
                new[] { ".db", ".db-wal", ".db-shm", ".sqlite", ".sqlite3", ".hdp", ".ym", ".ymproj", ".nrproj" }
                    .Any(extension => name.EndsWith(extension, StringComparison.OrdinalIgnoreCase));
        }

        private static string Hash(string path)
        { using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant(); }

        private static void ValidateFile(UpdateInstallFile file, string root, bool verify)
        {
            if (file == null || IsProtected(file.Path ?? "") ||
                !Regex.IsMatch(file.Sha256 ?? "", @"\A[a-fA-F0-9]{64}\z") || file.Size < 0)
                throw new InvalidDataException("更新清单包含无效或受保护文件");
            string path = ResolvePath(root, file.Path);
            if (Directory.Exists(path)) throw new InvalidDataException("更新清单只能操作文件");
            if (verify && (!File.Exists(path) || new FileInfo(path).Length != file.Size ||
                !Hash(path).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("更新文件校验失败：" + file.Path);
        }

        public static UpdateInstallPlan CreatePlan(string packageRoot, string installRoot, string version, string packageType = "update", string expectedManifestSha256 = null)
        {
            packageRoot = System.IO.Path.GetFullPath(packageRoot); installRoot = System.IO.Path.GetFullPath(installRoot);
            if (!Directory.Exists(packageRoot) || !Directory.Exists(installRoot) ||
                !Regex.IsMatch(version ?? "", @"\A\d+\.\d+\.\d+(?:\.\d+)?\z") ||
                (packageType != "update" && packageType != "full")) throw new InvalidDataException("更新目标或版本无效");
            // Source and destination must be disjoint; no recursive copying into the package itself.
            if (packageRoot.Equals(installRoot, StringComparison.OrdinalIgnoreCase) ||
                packageRoot.StartsWith(installRoot.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                installRoot.StartsWith(packageRoot.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新暂存目录不能位于安装目录内");
            var plan = new UpdateInstallPlan { PackageRoot = packageRoot, InstallRoot = installRoot, Version = version, PackageType = packageType };
            string manifestPath = ResolvePath(packageRoot, ManifestName);
            bool modern = File.Exists(manifestPath);
            if (!string.IsNullOrEmpty(expectedManifestSha256) && (!modern || !Hash(manifestPath).Equals(expectedManifestSha256, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("包内文件清单摘要与服务端不一致");
            if (modern)
            {
                if (new FileInfo(manifestPath).Length > 2 * 1024 * 1024) throw new InvalidDataException("更新清单过大");
                var manifest = JsonSerializer.Deserialize<UpdateInstallManifest>(File.ReadAllText(manifestPath));
                if (manifest == null || manifest.SchemaVersion != 1 || manifest.Version != version ||
                    manifest.PackageType != packageType || manifest.Files == null || manifest.Delete == null)
                    throw new InvalidDataException("更新清单与服务端版本或包类型不一致");
                plan.Files = manifest.Files; plan.Delete = manifest.Delete;
            }
            else
            {
                if (packageType == "full") throw new InvalidDataException("完整安装包必须包含文件清单");
                foreach (string path in Directory.EnumerateFiles(packageRoot, "*", SearchOption.AllDirectories))
                {
                    string relative = System.IO.Path.GetRelativePath(packageRoot, path).Replace('\\', '/');
                    if (IsProtected(relative)) continue;
                    plan.Files.Add(new UpdateInstallFile { Path = relative, Size = new FileInfo(path).Length, Sha256 = Hash(ResolvePath(packageRoot, relative)) });
                }
            }
            if (plan.Files.Count == 0 || plan.Files.Count + plan.Delete.Count > 8192) throw new InvalidDataException("更新文件数量无效");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in plan.Files)
            {
                ValidateFile(file, packageRoot, true); ResolvePath(installRoot, file.Path);
                if (!names.Add(file.Path) || file.Path.Equals(ManifestName, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("更新文件重复");
            }
            foreach (var file in plan.Delete)
            {
                ValidateFile(file, installRoot, false);
                if (!names.Add(file.Path)) throw new InvalidDataException("更新与删除文件冲突");
                string path = ResolvePath(installRoot, file.Path);
                if (File.Exists(path) && !Hash(path).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("旧文件已改变，拒绝删除：" + file.Path);
            }
            foreach (string name in names)
            {
                var parts = name.Split('/');
                for (int i = 1; i < parts.Length; i++)
                    if (names.Contains(string.Join("/", parts.Take(i)))) throw new InvalidDataException("更新文件与目录冲突");
            }
            if (modern)
                foreach (string path in Directory.EnumerateFiles(packageRoot, "*", SearchOption.AllDirectories))
                {
                    string relative = System.IO.Path.GetRelativePath(packageRoot, path).Replace('\\', '/');
                    if (relative != ManifestName && !plan.Files.Any(f => f.Path.Equals(relative, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidDataException("更新包包含未声明文件：" + relative);
                }
            string ownershipPath = ResolvePath(installRoot, OwnershipName);
            var previous = new List<UpdateInstallFile>();
            if (File.Exists(ownershipPath))
            {
                if (new FileInfo(ownershipPath).Length > 2 * 1024 * 1024) throw new InvalidDataException("已安装文件记录过大");
                previous = JsonSerializer.Deserialize<List<UpdateInstallFile>>(File.ReadAllText(ownershipPath)) ?? previous;
                if (previous.Count > 8192) throw new InvalidDataException("已安装文件记录过大");
                var previousNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in previous) { ValidateFile(file, installRoot, false); if (!previousNames.Add(file.Path)) throw new InvalidDataException("已安装文件记录重复"); }
            }
            foreach (var file in previous.Where(f => !names.Contains(f.Path)))
            {
                string path = ResolvePath(installRoot, file.Path);
                if (packageType == "full" && File.Exists(path) && Hash(path).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
                    plan.Delete.Add(file);
                else plan.OwnedFiles.Add(file); // Keep user-modified and unknown files, not a mirror-directory delete.
            }
            plan.OwnedFiles.AddRange(plan.Files);
#if !CANVAS_STANDALONE_UPDATER
            StartupPerfLogger.Mark("Updater.Plan.Ready", $"Version={version}; Type={packageType}; Replace={plan.Files.Count}; Delete={plan.Delete.Count}; Legacy={!modern}");
#endif
            return plan;
        }

        internal static bool Launch(UpdateInstallPlan plan) => LaunchAsync(plan).GetAwaiter().GetResult();

        internal static async Task<bool> LaunchAsync(UpdateInstallPlan plan)
        {
            string transaction = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CanvasCast", "Updates", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(transaction);
            plan.TransactionDirectory = transaction;
            using var process = Process.GetCurrentProcess();
            plan.ParentPid = process.Id; plan.ParentStartTicks = process.StartTime.ToUniversalTime().Ticks; plan.Restart = true;
            string script = System.IO.Path.Combine(transaction, "updater.ps1");
            using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("CanvasCast.UpdateTransactionRunner.ps1"))
            {
                if (resource == null) throw new IOException("缺少独立更新器资源");
                using var output = File.Create(script); resource.CopyTo(output);
            }
            string planPath = System.IO.Path.Combine(transaction, "plan.json");
            File.WriteAllText(planPath, JsonSerializer.Serialize(plan), new UTF8Encoding(false));
            File.WriteAllText(System.IO.Path.Combine(transaction, "recover.cmd"), "@echo off\r\n%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"%~dp0updater.ps1\" -PlanPath \"%~dp0plan.json\" -Mode Recover\r\n", new UTF8Encoding(false));
            var start = new ProcessStartInfo(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),
                "WindowsPowerShell", "v1.0", "powershell.exe"))
                { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = transaction };
            foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "-PlanPath", planPath })
                start.ArgumentList.Add(argument);
            using var updater = Process.Start(start);
            if (updater == null) return false;
#if !CANVAS_STANDALONE_UPDATER
            StartupPerfLogger.Mark("Updater.Launched", $"Transaction={transaction}; Pid={updater.Id}");
#endif
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (DateTime.UtcNow < deadline)
            {
                if (updater.HasExited) return false;
                var readyPath = System.IO.Path.Combine(transaction, "ready.json");
                if (File.Exists(readyPath))
                {
                    using var ready = JsonDocument.Parse(File.ReadAllText(readyPath));
                    if (ready.RootElement.GetProperty("SessionId").GetString() == plan.SessionId &&
                        ready.RootElement.GetProperty("Pid").GetInt32() == updater.Id) return true;
                }
                await Task.Delay(100).ConfigureAwait(false);
            }
            try { updater.Kill(); } catch (InvalidOperationException) { }
            return false;
        }
    }
}
