using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ImageColorChanger.Services.Auth;

namespace ImageColorChanger.Services.Updates
{
    public sealed class UpdatePlanClient
    {
        private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(15) };
        public async Task<UpdatePlanResult> RequestAsync(string action, string intent = "check", string target = null, string kind = "update",
            UpdatePlan plan = null, CancellationToken cancellationToken = default)
        {
            var body = new { action, app_version = UpdateService.GetCurrentVersion(), channel = "stable", platform = "windows", architecture = "x64",
                install_manifest_schema = 1, health_protocol = 1, installer_protocol = 1, update_transport = "github-only",
                release_notes_scope = "total", intent, target_version = target, package_type = kind, plan };
            foreach (var endpoint in AuthEndpointCatalog.ApiBaseUrls)
            {
                try
                {
                    using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                    using var exchange = new RemoteConfiguration.ClientDeliveryExchange("update");
                    using var request = new HttpRequestMessage(HttpMethod.Post, endpoint.TrimEnd('/') + AuthEndpointCatalog.ClientUsageReportEndpoint) { Content = content };
                    exchange.Prepare(request);
                    using var response = await Client.SendAsync(request, cancellationToken).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode) continue;
                    await exchange.DecodeResponseAsync(response, cancellationToken).ConfigureAwait(false);
                    using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                    var root = document.RootElement;
                    if (!root.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True)
                        return new UpdatePlanResult { Status = root.TryGetProperty("status", out var failedStatus) ? failedStatus.GetString() : "rejected",
                            Message = root.TryGetProperty("message", out var failedMessage) ? failedMessage.GetString() : "升级计划不可用，请稍后重试" };
                    var result = new UpdatePlanResult { Status = root.TryGetProperty("status", out var status) ? status.GetString() : "rejected",
                        Message = root.TryGetProperty("message", out var message) ? message.GetString() : "" };
                    if (root.TryGetProperty("plan", out var value) && value.ValueKind == JsonValueKind.Object)
                    {
                        result.Plan = JsonSerializer.Deserialize<UpdatePlan>(value.GetRawText());
                        result.Plan.Validate(UpdateService.GetCurrentVersion());
                    }
                    if (root.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array)
                        result.Options = JsonSerializer.Deserialize<List<UpdateRollbackOption>>(options.GetRawText());
                    if (root.TryGetProperty("authorization_expires_at", out var authorization) && authorization.TryGetInt64(out var expiry))
                        result.AuthorizationExpiresAt = expiry;
                    if ((result.Status == "plan" || result.Status == "prepared") && result.Plan == null) throw new InvalidDataException("服务端缺少升级计划");
                    return result;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (InvalidDataException) { throw; }
                catch (JsonException ex) { throw new InvalidDataException("服务端升级响应格式无效", ex); }
                catch (HttpRequestException) { }
                catch (OperationCanceledException) { }
            }
            return new UpdatePlanResult { Status = "unavailable", Message = "无法连接升级服务器，请稍后重试" };
        }

        public async Task<bool> ReportAsync(UpdateSession session, CancellationToken cancellationToken = default)
        {
            var payload = new { action = "update-result", session_id = session.SessionId, plan_id = session.Plan.PlanId, state = session.State.ToString(),
                source_version = session.Plan.SourceVersion, target_version = session.Plan.TargetVersion, error_code = session.Error };
            try
            {
                using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
                using var response = await Client.PostAsync(AuthEndpointCatalog.ApiBaseUrls[0].TrimEnd('/') + AuthEndpointCatalog.ClientUsageReportEndpoint, content, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return false;
                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                return document.RootElement.TryGetProperty("success", out var success) && success.ValueKind == JsonValueKind.True;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch { return false; }
        }
    }
}
