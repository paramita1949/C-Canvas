using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ImageColorChanger.Services;
using Microsoft.Win32;

namespace CanvasUpdate;

internal sealed class PayloadIdentity
{
    public string Version { get; set; }
    public string Sha256 { get; set; }
    public string ManifestSha256 { get; set; }
}

internal sealed class UpdateEngine : IDisposable
{
    internal static readonly string SessionsRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanvasCast", "Updates");
    internal PayloadIdentity Identity { get; }
    internal string TransactionDirectory { get; private set; }
    private string _workspace;
    private string _payloadRoot;
    private bool _keep;
    private bool _prepared;
    private const long MaximumExpandedBytes = 2L * 1024 * 1024 * 1024;
    private static string Hash(Stream stream) => Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    private static string HashFile(string path) { using var s = File.OpenRead(path); return Hash(s); }

    private static void NoLinkedAncestors(string path)
    {
        for (var current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
            if ((Directory.Exists(current) || File.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("更新目录不能经过符号链接或联接目录。");
    }

    internal UpdateEngine()
    {
        using var stream = Resource("CanvasUpdate.Payload.json");
        using var reader = new StreamReader(stream, Encoding.UTF8, true);
        Identity = JsonSerializer.Deserialize<PayloadIdentity>(reader.ReadToEnd());
        if (Identity == null || !Regex.IsMatch(Identity.Version ?? "", @"\A\d+\.\d+\.\d+\.\d+\z") ||
            !Regex.IsMatch(Identity.Sha256 ?? "", @"\A[a-f0-9]{64}\z") ||
            !Regex.IsMatch(Identity.ManifestSha256 ?? "", @"\A[a-f0-9]{64}\z"))
            throw new InvalidDataException("更新包身份无效，请重新下载。");
    }

    private static Stream Resource(string name) => Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
        ?? throw new InvalidDataException("更新器缺少内嵌资源：" + name);

    // Shared strict path handling also rejects junctions/symlinks and DOS device names.
    internal void PreparePayload()
    {
        if (_prepared) return;
        if (_workspace != null) { Directory.Delete(_workspace, true); _workspace = null; _payloadRoot = null; }
        using (var stream = Resource("CanvasUpdate.Payload.zip"))
            if (Hash(stream) != Identity.Sha256) throw new InvalidDataException("更新包校验失败，请重新下载。");
        NoLinkedAncestors(SessionsRoot);
        _workspace = Path.Combine(SessionsRoot, "payload-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workspace);
        _payloadRoot = Path.Combine(_workspace, "payload");
        Directory.CreateDirectory(_payloadRoot);
        using var zipStream = Resource("CanvasUpdate.Payload.zip");
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);
        if (archive.Entries.Count == 0 || archive.Entries.Count > 8192)
            throw new InvalidDataException("更新包文件数量无效。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            var relative = entry.FullName;
            bool directory = relative.EndsWith('/');
            if (directory) relative = relative.TrimEnd('/');
            var destination = UpdateTransaction.ResolvePath(_payloadRoot, relative);
            if (!names.Add(relative) || UpdateTransaction.IsProtected(relative) ||
                (entry.ExternalAttributes >> 16 & 0xF000) == 0xA000)
                throw new InvalidDataException("更新包包含重复路径、链接或用户数据：" + relative);
            total = checked(total + entry.Length);
            if (total > MaximumExpandedBytes) throw new InvalidDataException("更新包展开后过大。");
            if (directory)
            {
                if (entry.Length != 0) throw new InvalidDataException("更新目录条目无效。");
                Directory.CreateDirectory(destination);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            using var input = entry.Open();
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            byte[] buffer = new byte[64 * 1024];
            long copied = 0;
            int n;
            while ((n = input.Read(buffer)) != 0)
            {
                copied = checked(copied + n);
                if (copied > entry.Length) throw new InvalidDataException("更新文件大小不符。");
                output.Write(buffer, 0, n);
            }
            if (copied != entry.Length) throw new InvalidDataException("更新文件不完整。");
        }
        var manifest = Path.Combine(_payloadRoot, UpdateTransaction.ManifestName);
        if (!File.Exists(manifest) || HashFile(manifest) != Identity.ManifestSha256)
            throw new InvalidDataException("更新清单校验失败。");
        // Validate against an empty, disjoint directory without ever touching an installation.
        var validationRoot = Path.Combine(_workspace, "validation");
        Directory.CreateDirectory(validationRoot);
        var plan = UpdateTransaction.CreatePlan(_payloadRoot, validationRoot, Identity.Version, "update", Identity.ManifestSha256);
        if (!plan.Files.Any(f => f.Path.Equals("CanvasCast.dll", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("更新包缺少主程序。");
        if (ReadProgramVersion(Path.Combine(_payloadRoot, "CanvasCast.dll")) != Version.Parse(Identity.Version))
            throw new InvalidDataException("主程序版本与更新包不一致。");
        _prepared = true;
    }

    private static Version ReadProgramVersion(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata) throw new InvalidDataException("所选目录不是有效的咏慕投影程序目录。");
        var metadata = pe.GetMetadataReader();
        var assembly = metadata.GetAssemblyDefinition();
        if (metadata.GetString(assembly.Name) != "CanvasCast")
            throw new InvalidDataException("所选目录不包含咏慕投影主程序。");
        return assembly.Version;
    }

    internal Version ValidateInstallation(string directory)
    {
        directory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar);
        if (directory.StartsWith(@"\\") || directory.Length <= 3) throw new InvalidDataException("请选择本机现有程序目录。");
        NoLinkedAncestors(directory);
        var executable = UpdateTransaction.ResolvePath(directory, "CanvasCast.exe");
        var dll = UpdateTransaction.ResolvePath(directory, "CanvasCast.dll");
        if (!Directory.Exists(directory) || !File.Exists(executable) || !File.Exists(dll))
            throw new InvalidDataException("请选择包含 CanvasCast.exe 的现有程序目录；新安装请使用安装版。");
        var self = Environment.ProcessPath;
        if (self != null && Path.GetFullPath(self).StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请将更新器移到下载目录后再运行，不要放在程序目录内。");
        var version = ReadProgramVersion(dll);
        if (version > Version.Parse(Identity.Version)) throw new InvalidDataException("已安装版本较新，不能使用此包降级。");
        return version;
    }

    internal IEnumerable<string> FindInstallations()
    {
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string root)
        {
            try { if (!string.IsNullOrWhiteSpace(root)) { ValidateInstallation(root); candidates.Add(Path.GetFullPath(root)); } }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or BadImageFormatException) { }
        }
        Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "CanvasCast"));
        foreach (var process in Process.GetProcessesByName("CanvasCast"))
        {
            using (process) { try { Add(Path.GetDirectoryName(process.MainModule.FileName)); } catch (Exception) { } }
        }
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{E204C1C6-7C3F-4BB3-9BF8-744F70BCEAA4}_is1");
                Add(key?.GetValue("InstallLocation") as string);
            }
            catch (System.Security.SecurityException) { }
        }
        return candidates.OrderBy(p => p).ToArray();
    }

    private static Process[] Running(string installRoot)
    {
        var matching = new List<Process>();
        foreach (var process in Process.GetProcessesByName("CanvasCast"))
        {
            try
            {
                if (string.Equals(Path.GetDirectoryName(process.MainModule.FileName), installRoot, StringComparison.OrdinalIgnoreCase))
                { matching.Add(process); continue; }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                if (!process.HasExited) { process.Dispose(); foreach (var p in matching) p.Dispose(); throw new IOException("无法确认正在运行的程序，请先关闭咏慕投影后重试。", ex); }
            }
            process.Dispose();
        }
        return matching.ToArray();
    }

    internal async Task<UpdateInstallPlan> ValidateAsync(string installRoot)
    {
        ValidateInstallation(installRoot);
        await Task.Run(PreparePayload);
        return UpdateTransaction.CreatePlan(_payloadRoot, installRoot, Identity.Version, "update", Identity.ManifestSha256);
    }

    internal async Task ApplyAsync(string installRoot, Action<string> status)
    {
        installRoot = Path.GetFullPath(installRoot).TrimEnd(Path.DirectorySeparatorChar);
        status("正在校验更新包…");
        var plan = await ValidateAsync(installRoot);
        // A prior interrupted transaction must be recovered before a second update.
        foreach (var directory in Directory.EnumerateDirectories(SessionsRoot))
        {
            var planPath = Path.Combine(directory, "plan.json");
            var statePath = Path.Combine(directory, "state.json");
            if (!File.Exists(planPath) || !File.Exists(statePath)) continue;
            var previous = JsonSerializer.Deserialize<UpdateInstallPlan>(File.ReadAllText(planPath));
            if (!string.Equals(previous?.InstallRoot?.TrimEnd('\\'), installRoot, StringComparison.OrdinalIgnoreCase)) continue;
            using var state = JsonDocument.Parse(File.ReadAllText(statePath));
            if (state.RootElement.GetProperty("State").GetString() is not ("Committed" or "RolledBack" or "Rejected"))
                throw new IOException("上次更新尚未恢复，请先关闭程序并运行：" + Path.Combine(directory, "recover.cmd"));
        }
        // Graceful close only: do not discard unsaved documents or kill by process name.
        status("正在等待程序关闭，请保存未完成的内容…");
        foreach (var process in Running(installRoot))
        {
            using (process)
            {
                if (!process.HasExited)
                {
                    process.CloseMainWindow();
                    if (!await Task.Run(() => process.WaitForExit(15000)))
                        throw new IOException("程序仍在运行，请保存内容并关闭程序后重试；尚未修改任何文件。");
                }
            }
        }
        var remaining = Running(installRoot);
        foreach (var process in remaining) process.Dispose();
        if (remaining.Length != 0) throw new IOException("程序又被启动，请关闭后重试。");
        // Test permission before creating the transaction / replacing any program files.
        var probe = UpdateTransaction.ResolvePath(installRoot, ".canvas-permission-" + Guid.NewGuid().ToString("N"));
        using (File.Create(probe)) { }
        File.Delete(probe);
        TransactionDirectory = Path.Combine(SessionsRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(TransactionDirectory);
        plan.TransactionDirectory = TransactionDirectory;
        plan.ParentPid = 0; // The UI waits; it must not wait for its own exit.
        plan.Restart = true;
        plan.PlanId = "standalone-" + Guid.NewGuid().ToString("N");
        plan.AuthorizationExpiresAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 110;
        var script = Path.Combine(TransactionDirectory, "updater.ps1");
        using (var resource = Resource("CanvasCast.UpdateTransactionRunner.ps1"))
        using (var output = File.Create(script)) resource.CopyTo(output);
        var path = Path.Combine(TransactionDirectory, "plan.json");
        File.WriteAllText(path, JsonSerializer.Serialize(plan), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(TransactionDirectory, "recover.cmd"),
            "@echo off\r\n%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"%~dp0updater.ps1\" -PlanPath \"%~dp0plan.json\" -Mode Recover\r\n", new UTF8Encoding(false));
        _keep = true; // Preserve payload and backup for interruption/recovery; never remove a live plan.
        status("正在更新并启动新版本…");
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"))
        { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
        static string Quote(string text) => "'" + text.Replace("'", "''") + "'";
        var stdoutPath = Path.Combine(TransactionDirectory, "stdout.txt");
        var stderrPath = Path.Combine(TransactionDirectory, "stderr.txt");
        // File redirection avoids waiting on stdout pipes inherited by the restarted application.
        var command = $"& {Quote(script)} -PlanPath {Quote(path)} > {Quote(stdoutPath)} 2> {Quote(stderrPath)}; exit $LASTEXITCODE";
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command)) })
            start.ArgumentList.Add(argument);
        using var child = Process.Start(start) ?? throw new IOException("无法启动独立更新器。");
        await child.WaitForExitAsync();
        File.WriteAllText(Path.Combine(TransactionDirectory, "runner-output.txt"),
            $"Exit={child.ExitCode}\nSTDOUT:\n{(File.Exists(stdoutPath) ? File.ReadAllText(stdoutPath) : "")}\nSTDERR:\n{(File.Exists(stderrPath) ? File.ReadAllText(stderrPath) : "")}");
        using var result = JsonDocument.Parse(File.ReadAllText(Path.Combine(TransactionDirectory, "state.json")));
        var terminal = result.RootElement.GetProperty("State").GetString();
        if (child.ExitCode != 0 || terminal != "Committed")
            throw new IOException((terminal == "RolledBack" ? "更新失败，已恢复旧版。" : "更新未完成，请先关闭程序并使用 recover.cmd 恢复。") + "记录：" + TransactionDirectory);
        _keep = false; // Committed: staging may go away, but the verified backup / recovery record remains.
        status("更新完成，已启动新版本。");
    }

    public void Dispose()
    {
        if (_keep || _workspace == null) return;
        try { Directory.Delete(_workspace, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
