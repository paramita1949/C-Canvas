using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
namespace ImageColorChanger.Services.Updates
{
    /// <summary>EXE is never unpacked or passed to the ZIP file transaction. Its own installer owns file cleanup.</summary>
    public static class InstallerUpdate
    {
        public static string ValidatePackage(string packageRoot, UpdatePlan plan)
        {
            if (plan?.Package?.PackageType != "installer") throw new InvalidDataException("不是安装包更新");
            var path = UpdateTransaction.ResolvePath(packageRoot, plan.Package.FileName);
            var file = new FileInfo(path);
            if (!file.Exists || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || file.Length != plan.Package.Size)
                throw new InvalidDataException("安装包大小或文件名不符");
            using var stream = File.OpenRead(path);
            if (stream.ReadByte() != 'M' || stream.ReadByte() != 'Z') throw new InvalidDataException("安装包不是有效的 EXE");
            stream.Position = 0;
            if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(plan.Package.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("安装包校验失败");
            return path;
        }
        public static async Task<string> LaunchAsync(string packageRoot, string installRoot, UpdateSession session, long authorizationExpiresAt, CancellationToken token)
        {
            var file = ValidatePackage(packageRoot, session.Plan);
            installRoot = Path.GetFullPath(installRoot).TrimEnd((char)92, (char)47);
            if (!Directory.Exists(installRoot) || authorizationExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                throw new InvalidDataException("安装目录无效或授权已过期");
            var transaction = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanvasCast", "Updates", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(transaction);
            using var parent = Process.GetCurrentProcess();
            var script = Path.Combine(transaction, "installer.ps1");
            using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("CanvasCast.InstallerUpdateRunner.ps1"))
            {
                if (resource == null) throw new IOException("缺少安装包执行器");
                using var output = File.Create(script); resource.CopyTo(output);
            }
            // Separate name: ZIP recovery must never treat an EXE installation as a file-replacement transaction.
            var planPath = Path.Combine(transaction, "installer-plan.json");
            File.WriteAllText(planPath, JsonSerializer.Serialize(new { FilePath = file, InstallRoot = installRoot,
                session.Plan.TargetVersion, session.Plan.Package.Sha256, session.Plan.Package.Size, session.SessionId,
                ParentPid = parent.Id, ParentStartTicks = parent.StartTime.ToUniversalTime().Ticks, AuthorizationExpiresAt = authorizationExpiresAt }), new UTF8Encoding(false));
            var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"))
                { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = transaction };
            foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script, "-PlanPath", planPath }) start.ArgumentList.Add(arg);
            using var process = Process.Start(start);
            if (process == null) throw new IOException("无法启动安装包执行器");
            try
            {
                var deadline = DateTime.UtcNow.AddSeconds(20);
                while (DateTime.UtcNow < deadline)
                {
                    token.ThrowIfCancellationRequested();
                    if (process.HasExited) throw new IOException("安装包执行器未就绪，程序未退出");
                    var ready = Path.Combine(transaction, "ready.json");
                    if (File.Exists(ready))
                    {
                        using var document = JsonDocument.Parse(File.ReadAllText(ready));
                        if (document.RootElement.GetProperty("SessionId").GetString() == session.SessionId && document.RootElement.GetProperty("Pid").GetInt32() == process.Id) return transaction;
                    }
                    await Task.Delay(100, token);
                }
                throw new TimeoutException("安装包执行器未就绪");
            }
            catch { File.WriteAllText(Path.Combine(transaction, "cancel"), "1"); throw; }
        }
        public static void Cancel(string transaction)
        {
            if (!string.IsNullOrEmpty(transaction)) File.WriteAllText(Path.Combine(transaction, "cancel"), "1");
        }
    }
}
