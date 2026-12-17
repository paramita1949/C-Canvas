using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ImageColorChanger.Services.Updates
{
    /// <summary>所有入口共享会话。UI只发送意图，不能选择下载目标或直接修改安装目录。</summary>
    public sealed class UpdateCoordinator
    {
        public static UpdateCoordinator Instance { get; } = new();
        private readonly SemaphoreSlim _operation = new(1, 1);
        private readonly UpdatePlanClient _client = new();
        private static readonly System.Collections.Generic.Dictionary<UpdateSessionState, UpdateSessionState[]> Transitions = new()
        {
            [UpdateSessionState.Idle] = new[] { UpdateSessionState.Offered },
            [UpdateSessionState.Offered] = new[] { UpdateSessionState.Downloading, UpdateSessionState.Failed, UpdateSessionState.Cancelled },
            [UpdateSessionState.Downloading] = new[] { UpdateSessionState.PackageVerified, UpdateSessionState.Failed, UpdateSessionState.Cancelled },
            [UpdateSessionState.PackageVerified] = new[] { UpdateSessionState.WaitingForSafePoint, UpdateSessionState.Failed, UpdateSessionState.Cancelled },
            [UpdateSessionState.WaitingForSafePoint] = new[] { UpdateSessionState.Preparing, UpdateSessionState.PackageVerified, UpdateSessionState.Cancelled },
            [UpdateSessionState.Preparing] = new[] { UpdateSessionState.HandingOff, UpdateSessionState.PackageVerified, UpdateSessionState.Cancelled },
            [UpdateSessionState.HandingOff] = new[] { UpdateSessionState.Installing, UpdateSessionState.PackageVerified, UpdateSessionState.Cancelled },
            [UpdateSessionState.Failed] = new[] { UpdateSessionState.Offered, UpdateSessionState.Downloading, UpdateSessionState.Cancelled },
            [UpdateSessionState.Cancelled] = new[] { UpdateSessionState.Offered, UpdateSessionState.Downloading },
        };
        public UpdateRuntimeGate RuntimeGate { get; } = new();
        public UpdateSession Current { get; private set; }
        public string LastCheckStatus { get; private set; } = "none";
        public string LastError { get; private set; } = "";
        public event Action<UpdateSession> StateChanged;
        internal static string SessionsRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CanvasCast", "Updates", "Sessions");

        public async Task<VersionInfo> CheckAsync(string intent = "check", string target = null, string kind = "update", CancellationToken token = default)
        {
            await _operation.WaitAsync(token);
            try
            {
                if (Current != null && Current.State >= UpdateSessionState.Downloading && Current.State <= UpdateSessionState.VerifyingStartup)
                    return Current.Plan.ToVersionInfo();
                var response = await _client.RequestAsync("update-plan", intent, target, kind, cancellationToken: token);
                LastCheckStatus = response.Status; LastError = response.Message ?? "";
                if (response.Status == "none") { Current = null; return null; }
                if (response.Status != "plan") { Current = null; return null; }
                if (Current?.Plan.PlanId != response.Plan.PlanId) Current = new UpdateSession { Plan = response.Plan };
                else Current.Plan = response.Plan;
                // The update window displays the single authoritative root log, without per-version merging.
                var notes = await UpdateService.GetTotalUpdateNotesAsync(token);
                if (!string.IsNullOrWhiteSpace(notes)) Current.Plan.ReleaseNotes = notes;
                SetState(UpdateSessionState.Offered);
                return Current.Plan.ToVersionInfo();
            }
            catch (Exception ex) { LastCheckStatus = "unavailable"; LastError = ex.Message; throw; }
            finally { _operation.Release(); }
        }

        public async Task<System.Collections.Generic.List<UpdateRollbackOption>> GetRollbackOptionsAsync(CancellationToken token = default)
        {
            var response = await _client.RequestAsync("rollback-options", cancellationToken: token);
            if (response.Status != "options") throw new IOException(response.Message ?? "无法取得可回退版本");
            return response.Options;
        }

        public async Task<string> DownloadAsync(VersionInfo version, IProgress<(long, long)> progress, CancellationToken token)
        {
            await _operation.WaitAsync(token);
            try
            {
                Bind(version);
                if (Current.State == UpdateSessionState.PackageVerified && Directory.Exists(Current.PackageDirectory)) return Current.PackageDirectory;
                var fresh = await _client.RequestAsync("update-plan", Intent(Current.Plan), Current.Plan.TargetVersion, Current.Plan.PackageType, cancellationToken: token);
                if (fresh.Status != "plan" || fresh.Plan.PlanId != Current.Plan.PlanId) throw new IOException("升级计划已改变，请重新检查");
                Current.Plan = fresh.Plan;
                SetState(UpdateSessionState.Downloading);
                Current.PackageDirectory = await UpdateService.DownloadUpdateAsync(Current.Plan.ToVersionInfo(), progress, token);
                if (Current.PackageDirectory == null) throw new IOException(UpdateService.LastDownloadError);
                SetState(UpdateSessionState.PackageVerified);
                return Current.PackageDirectory;
            }
            catch (OperationCanceledException) { SetState(UpdateSessionState.Cancelled); throw; }
            catch (Exception ex) { LastError = ex.Message; if (Current != null) { Current.Error = ex.Message; SetState(UpdateSessionState.Failed); } throw; }
            finally { _operation.Release(); }
        }

        public async Task<bool> InstallAsync(VersionInfo version, CancellationToken token)
        {
            await _operation.WaitAsync(token);
            try
            {
                Bind(version);
                if (Current.State != UpdateSessionState.PackageVerified || !Directory.Exists(Current.PackageDirectory)) throw new IOException("请先完成更新包下载");
                SetState(UpdateSessionState.WaitingForSafePoint);
                IDisposable lease = null;
                while ((lease = RuntimeGate.TryQuiesce()) == null) await Task.Delay(1000, token);
                using (lease)
                {
                    var window = System.Windows.Application.Current.MainWindow;
                    bool wasEnabled = window?.IsEnabled ?? false;
                    if (window != null) window.IsEnabled = false;
                    try
                    {
                    token.ThrowIfCancellationRequested();
                    SetState(UpdateSessionState.Preparing);
                    var fresh = await _client.RequestAsync("update-plan", Intent(Current.Plan), Current.Plan.TargetVersion, Current.Plan.PackageType, cancellationToken: token);
                    if (fresh.Status != "plan" || fresh.Plan.PlanId != Current.Plan.PlanId) throw new IOException("升级计划已改变，请重新检查");
                    Current.Plan = fresh.Plan;
                    var response = await _client.RequestAsync("update-prepare", Intent(Current.Plan), Current.Plan.TargetVersion, Current.Plan.Package.PackageType, Current.Plan, token);
                    if (response.Status != "prepared" || response.Plan.PlanId != Current.Plan.PlanId) throw new IOException(response.Message ?? "升级计划已撤回或改变");
                    Current.Plan = response.Plan;
                    // The UI probes are rechecked after the network await; new activity never gets silently interrupted.
                    if (RuntimeGate.BlockingReason != null) throw new IOException("运行状态已改变，请结束当前操作后重试更新");
                    if (Current.Plan.PackageType == "installer")
                    {
                        SetState(UpdateSessionState.HandingOff);
                        var transaction = await InstallerUpdate.LaunchAsync(Current.PackageDirectory, AppDomain.CurrentDomain.BaseDirectory, Current, response.AuthorizationExpiresAt, token);
                        try
                        {
                            token.ThrowIfCancellationRequested();
                            if (RuntimeGate.BlockingReason != null) throw new IOException("运行状态已改变，安装包未执行");
                            Current.TransactionDirectory = transaction;
                            SetState(UpdateSessionState.Installing);
                            System.Windows.Application.Current.Shutdown();
                            return true;
                        }
                        catch { InstallerUpdate.Cancel(transaction); throw; }
                    }
                    var plan = UpdateTransaction.CreatePlan(Current.PackageDirectory, AppDomain.CurrentDomain.BaseDirectory, Current.Plan.TargetVersion, Current.Plan.Package.PackageType, Current.Plan.Package.InstallManifestSha256);
                    plan.SessionId = Current.SessionId; plan.PlanId = Current.Plan.PlanId;
                    plan.AuthorizationExpiresAt = response.AuthorizationExpiresAt;
                    if (plan.AuthorizationExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) throw new IOException("安装授权已过期，请重试");
                    SetState(UpdateSessionState.HandingOff);
                    if (!await UpdateTransaction.LaunchAsync(plan)) throw new IOException("独立更新器未就绪，程序未退出");
                    token.ThrowIfCancellationRequested();
                    if (RuntimeGate.BlockingReason != null) throw new IOException("运行状态已改变，更新未执行");
                    Current.TransactionDirectory = plan.TransactionDirectory;
                    SetState(UpdateSessionState.Installing);
                    System.Windows.Application.Current.Shutdown();
                    return true;
                    }
                    finally { if (window != null && !window.Dispatcher.HasShutdownStarted) window.IsEnabled = wasEnabled; }
                }
            }
            catch (OperationCanceledException) { if (Current != null) SetState(UpdateSessionState.Cancelled); throw; }
            catch (Exception ex) { LastError = ex.Message; if (Current != null) { Current.Error = ex.Message; SetState(UpdateSessionState.PackageVerified); } return false; }
            finally { _operation.Release(); }
        }

        private void Bind(VersionInfo version)
        {
            if (version?.Plan == null || Current?.Plan.PlanId != version.Plan.PlanId) throw new InvalidOperationException("升级会话已改变，请重新检查");
        }
        private static string Intent(UpdatePlan plan) => plan.Operation == "downgrade" ? "rollback" : plan.Operation == "repair" ? "repair" : "check";
        private void SetState(UpdateSessionState state)
        {
            if (Current == null) return;
            if (state != Current.State && (!Transitions.TryGetValue(Current.State, out var allowed) || !System.Array.Exists(allowed, next => next == state)))
                throw new InvalidOperationException($"非法升级状态转换：{Current.State} → {state}");
            Current.State = state; Current.UpdatedUtc = DateTime.UtcNow;
            Directory.CreateDirectory(SessionsRoot);
            var path = Path.Combine(SessionsRoot, Current.SessionId + ".json");
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(Current), new UTF8Encoding(false)); File.Move(temporary, path, true);
            try { StateChanged?.Invoke(Current); } catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }
    }
}
