using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;

namespace ImageColorChanger.Services.Updates
{
    public enum UpdateRecoveryStartupResult { None, HandedOff, Failed }
    public static class UpdateRecovery
    {
        private static readonly string Transaction = Environment.GetEnvironmentVariable("CANVAS_UPDATE_TRANSACTION");
        private static readonly string Nonce = Environment.GetEnvironmentVariable("CANVAS_UPDATE_NONCE");
        private static bool _confirmed;
        public static bool IsPendingHealth => !_confirmed && !string.IsNullOrEmpty(Transaction) && !string.IsNullOrEmpty(Nonce);
        private static readonly string[] TerminalStates = { "Committed", "RolledBack", "Rejected" };

        public static UpdateRecoveryStartupResult RecoverBeforeStartup()
        {
            if (IsPendingHealth) return UpdateRecoveryStartupResult.None;
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanvasCast", "Updates");
            if (!Directory.Exists(root)) return UpdateRecoveryStartupResult.None;
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                var planPath = Path.Combine(directory, "plan.json"); var statePath = Path.Combine(directory, "state.json");
                if (!File.Exists(planPath) || !File.Exists(statePath)) continue;
                var plan = JsonSerializer.Deserialize<UpdateInstallPlan>(File.ReadAllText(planPath));
                if (!Path.GetFullPath(plan.InstallRoot).TrimEnd('\\').Equals(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
                using var state = JsonDocument.Parse(File.ReadAllText(statePath));
                if (TerminalStates.Contains(state.RootElement.GetProperty("State").GetString())) continue;
                // Never restore assemblies while this process has already loaded them. Hand off and exit first.
                var helper = Path.Combine(directory, "resume.ps1");
                File.WriteAllText(helper, "param([string]$PlanPath,[int]$ParentPid,[long]$ParentStartTicks)\n$ErrorActionPreference='Stop'\n$deadline=[DateTime]::UtcNow.AddSeconds(60)\nwhile($ParentPid -gt 0){$p=Get-Process -Id $ParentPid -ErrorAction SilentlyContinue;if(!$p -or $p.StartTime.ToUniversalTime().Ticks -ne $ParentStartTicks){break};if([DateTime]::UtcNow -ge $deadline){throw 'PARENT_EXIT_TIMEOUT'};Start-Sleep -Milliseconds 100}\n& (Join-Path $PSScriptRoot 'updater.ps1') -PlanPath $PlanPath -Mode Recover\nif($LASTEXITCODE -ne 0){exit $LASTEXITCODE}\n$plan=Get-Content -LiteralPath $PlanPath -Raw -Encoding UTF8|ConvertFrom-Json\n$start=[Diagnostics.ProcessStartInfo]::new();$start.FileName=Join-Path $plan.InstallRoot 'CanvasCast.exe';$start.WorkingDirectory=$plan.InstallRoot;$start.UseShellExecute=$false;$null=$start.EnvironmentVariables.Remove('CANVAS_UPDATE_TRANSACTION');$null=$start.EnvironmentVariables.Remove('CANVAS_UPDATE_NONCE');[Diagnostics.Process]::Start($start)|Out-Null\n", new UTF8Encoding(false));
                using var parent = Process.GetCurrentProcess();
                var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"))
                    { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
                foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", helper, "-PlanPath", planPath, "-ParentPid", parent.Id.ToString(), "-ParentStartTicks", parent.StartTime.ToUniversalTime().Ticks.ToString() }) start.ArgumentList.Add(argument);
                using var process = Process.Start(start);
                return process == null ? UpdateRecoveryStartupResult.Failed : UpdateRecoveryStartupResult.HandedOff;
            }
            return UpdateRecoveryStartupResult.None;
        }

        public static async Task ConfirmStartupAsync(Window window)
        {
            if (!IsPendingHealth) { _ = RetryResultsAsync(); return; }
            var trustedRoot = Path.GetFullPath(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanvasCast", "Updates")) + Path.DirectorySeparatorChar;
            var directory = Path.GetFullPath(Transaction);
            if (!directory.StartsWith(trustedRoot, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("更新事务目录无效");
            var plan = JsonSerializer.Deserialize<UpdateInstallPlan>(File.ReadAllText(Path.Combine(directory, "plan.json")));
            if (plan.HealthNonce != Nonce || !Path.GetFullPath(plan.InstallRoot).TrimEnd('\\').Equals(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新启动身份不匹配");
            window.IsEnabled = false;
            if (App.DatabaseWarmupTask != null) await App.DatabaseWarmupTask;
            if (App.DatabaseWarmupFailed) throw new InvalidOperationException("更新后资料库初始化失败");
            await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            using var process = Process.GetCurrentProcess();
            var healthPath = Path.Combine(directory, "healthy.json");
            var temporary = healthPath + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(new { Nonce, plan.SessionId, Pid = process.Id }), new UTF8Encoding(false)); File.Move(temporary, healthPath, true);
            var deadline = DateTime.UtcNow.AddSeconds(95);
            while (DateTime.UtcNow < deadline)
            {
                using var state = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "state.json")));
                var value = state.RootElement.GetProperty("State").GetString();
                if (value == "Committed") { _confirmed = true; Environment.SetEnvironmentVariable("CANVAS_UPDATE_TRANSACTION", null);
                    Environment.SetEnvironmentVariable("CANVAS_UPDATE_NONCE", null); window.IsEnabled = true; _ = RetryResultsAsync(); return; }
                if (value == "RollingBack" || value == "RecoveryRequired") throw new InvalidOperationException("更新验证失败，正在恢复旧版");
                await Task.Delay(200);
            }
            throw new TimeoutException("更新提交未完成，请使用独立恢复入口");
        }

        public static async Task RetryResultsAsync()
        {
            try
            {
                if (!Directory.Exists(UpdateCoordinator.SessionsRoot)) return;
                var client = new UpdatePlanClient();
                foreach (var path in Directory.EnumerateFiles(UpdateCoordinator.SessionsRoot, "*.json"))
                {
                    var session = JsonSerializer.Deserialize<UpdateSession>(File.ReadAllText(path));
                    if (session?.Plan == null || File.Exists(path + ".reported")) continue;
                    if (!string.IsNullOrEmpty(session.TransactionDirectory))
                    {
                        var statePath = Path.Combine(session.TransactionDirectory, "state.json");
                        if (File.Exists(statePath)) { using var state = JsonDocument.Parse(File.ReadAllText(statePath));
                            if (Enum.TryParse<UpdateSessionState>(state.RootElement.GetProperty("State").GetString(), out var value)) session.State = value; }
                    }
                    if (session.State != UpdateSessionState.Committed && session.State != UpdateSessionState.RolledBack && session.State != UpdateSessionState.RecoveryRequired &&
                        session.State != UpdateSessionState.Failed && session.State != UpdateSessionState.Cancelled) continue;
                    if (await client.ReportAsync(session).ConfigureAwait(false)) File.WriteAllText(path + ".reported", DateTime.UtcNow.ToString("O"));
                }
            }
            catch (Exception ex) { Trace.WriteLine("[Updater Result] " + ex.Message); }
        }
    }
}
