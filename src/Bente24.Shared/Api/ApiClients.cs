using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.Shared.Api
{
    /// <summary>HTTP-Header für die Agent-Authentifizierung.</summary>
    public static class AgentHeaders
    {
        public const string DeviceId = "X-Device-Id";
        public const string Token = "X-Agent-Token";
    }

    public class ApiException : Exception
    {
        public HttpStatusCode StatusCode { get; private set; }

        public ApiException(HttpStatusCode statusCode, string message) : base(message)
        {
            StatusCode = statusCode;
        }
    }

    public abstract class ApiClientBase : IDisposable
    {
        protected readonly HttpClient Http;
        public string BaseUrl { get; private set; }

        static ApiClientBase()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        }

        protected ApiClientBase(string baseUrl)
        {
            if (string.IsNullOrWhiteSpace(baseUrl)) throw new ArgumentException("Server-URL fehlt.");
            BaseUrl = baseUrl.TrimEnd('/');
            Http = new HttpClient { BaseAddress = new Uri(BaseUrl + "/"), Timeout = TimeSpan.FromSeconds(100) };
            Http.DefaultRequestHeaders.UserAgent.ParseAdd(ProductInfo.ShortName + "/" + ProductInfo.Version);
        }

        protected async Task<T> SendAsync<T>(HttpMethod method, string path, object body = null,
            CancellationToken ct = default(CancellationToken))
        {
            using (var req = new HttpRequestMessage(method, path.TrimStart('/')))
            {
                if (body != null)
                    req.Content = new StringContent(Json.Serialize(body), Encoding.UTF8, "application/json");
                using (var resp = await Http.SendAsync(req, ct).ConfigureAwait(false))
                {
                    var text = resp.Content == null ? null : await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    EnsureSuccess(resp, text);
                    if (typeof(T) == typeof(string)) return (T)(object)text;
                    return Json.Deserialize<T>(text);
                }
            }
        }

        protected Task<T> GetAsync<T>(string path, CancellationToken ct = default(CancellationToken))
        {
            return SendAsync<T>(HttpMethod.Get, path, null, ct);
        }

        protected Task<T> PostAsync<T>(string path, object body = null, CancellationToken ct = default(CancellationToken))
        {
            return SendAsync<T>(HttpMethod.Post, path, body ?? new object(), ct);
        }

        protected Task<T> PutAsync<T>(string path, object body, CancellationToken ct = default(CancellationToken))
        {
            return SendAsync<T>(HttpMethod.Put, path, body, ct);
        }

        protected Task<T> DeleteAsync<T>(string path, CancellationToken ct = default(CancellationToken))
        {
            return SendAsync<T>(HttpMethod.Delete, path, null, ct);
        }

        protected static void EnsureSuccess(HttpResponseMessage resp, string text)
        {
            if (resp.IsSuccessStatusCode) return;
            string msg = null;
            try
            {
                var err = Json.Deserialize<ErrorResponse>(text);
                if (err != null) msg = err.Error;
            }
            catch
            {
                // kein JSON
            }
            if (string.IsNullOrEmpty(msg)) msg = (int)resp.StatusCode + " " + resp.ReasonPhrase;
            throw new ApiException(resp.StatusCode, msg);
        }

        protected static string Esc(string value)
        {
            return Uri.EscapeDataString(value ?? string.Empty);
        }

        public void Dispose()
        {
            Http.Dispose();
        }
    }

    /// <summary>Client für Managementkonsole (und alle Endpunkte mit Benutzer-Login).</summary>
    public class ManagementApiClient : ApiClientBase
    {
        public LoginResponse Session { get; private set; }

        public ManagementApiClient(string baseUrl) : base(baseUrl)
        {
        }

        // ---------------- Auth ----------------
        public async Task<LoginResponse> LoginAsync(string userName, string password)
        {
            var resp = await PostAsync<LoginResponse>("api/auth/login",
                new LoginRequest { UserName = userName, Password = password }).ConfigureAwait(false);
            Session = resp;
            Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", resp.Token);
            return resp;
        }

        public Task<OkResponse> LogoutAsync() { return PostAsync<OkResponse>("api/auth/logout"); }
        public Task<PortalUser> GetMeAsync() { return GetAsync<PortalUser>("api/auth/me"); }

        public Task<OkResponse> ChangePasswordAsync(string oldPassword, string newPassword)
        {
            return PostAsync<OkResponse>("api/auth/password",
                new ChangePasswordRequest { OldPassword = oldPassword, NewPassword = newPassword });
        }

        // ---------------- Dashboard / Audit ----------------
        public Task<DashboardStats> GetDashboardAsync() { return GetAsync<DashboardStats>("api/dashboard"); }
        public Task<List<AuditEntry>> GetAuditAsync(int take = 500) { return GetAsync<List<AuditEntry>>("api/audit?take=" + take); }

        // ---------------- Geräte ----------------
        public Task<List<Device>> GetDevicesAsync() { return GetAsync<List<Device>>("api/devices"); }
        public Task<Device> GetDeviceAsync(string id) { return GetAsync<Device>("api/devices/" + Esc(id)); }

        public Task<Device> UpdateDeviceAsync(string id, DeviceUpdateRequest req)
        {
            return PutAsync<Device>("api/devices/" + Esc(id), req);
        }

        public Task<OkResponse> DeleteDeviceAsync(string id) { return DeleteAsync<OkResponse>("api/devices/" + Esc(id)); }

        public Task<Job> CreateJobAsync(string deviceId, CreateJobRequest req)
        {
            return PostAsync<Job>("api/devices/" + Esc(deviceId) + "/jobs", req);
        }

        // ---------------- Pakete ----------------
        public Task<List<Package>> GetPackagesAsync() { return GetAsync<List<Package>>("api/packages"); }
        public Task<Package> GetPackageAsync(string id) { return GetAsync<Package>("api/packages/" + Esc(id)); }
        public Task<Package> CreatePackageAsync(Package p) { return PostAsync<Package>("api/packages", p); }
        public Task<Package> UpdatePackageAsync(Package p) { return PutAsync<Package>("api/packages/" + Esc(p.Id), p); }
        public Task<OkResponse> DeletePackageAsync(string id) { return DeleteAsync<OkResponse>("api/packages/" + Esc(id)); }

        /// <summary>Lädt die Installationsdatei hoch (roher Body). Server berechnet SHA256 und Größe.</summary>
        public async Task<Package> UploadPackageFileAsync(string packageId, string localPath, IProgress<int> progress = null)
        {
            var fileName = Path.GetFileName(localPath);
            using (var fs = File.OpenRead(localPath))
            using (var content = new ProgressStreamContent(fs, progress))
            using (var req = new HttpRequestMessage(HttpMethod.Put,
                "api/packages/" + Esc(packageId) + "/file?fileName=" + Esc(fileName)))
            {
                content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                req.Content = content;
                using (var cts = new CancellationTokenSource(TimeSpan.FromHours(2)))
                using (var http = CreateLongRunningClient())
                using (var resp = await http.SendAsync(req, cts.Token).ConfigureAwait(false))
                {
                    var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    EnsureSuccess(resp, text);
                    return Json.Deserialize<Package>(text);
                }
            }
        }

        private HttpClient CreateLongRunningClient()
        {
            var http = new HttpClient { BaseAddress = Http.BaseAddress, Timeout = System.Threading.Timeout.InfiniteTimeSpan };
            http.DefaultRequestHeaders.Authorization = Http.DefaultRequestHeaders.Authorization;
            return http;
        }

        // ---------------- Aufträge ----------------
        public Task<List<Job>> GetJobsAsync(string deviceId = null, JobStatus? status = null, int take = 500)
        {
            var q = "api/jobs?take=" + take;
            if (!string.IsNullOrEmpty(deviceId)) q += "&deviceId=" + Esc(deviceId);
            if (status.HasValue) q += "&status=" + status.Value;
            return GetAsync<List<Job>>(q);
        }

        public Task<Job> ApproveJobAsync(string id) { return PostAsync<Job>("api/jobs/" + Esc(id) + "/approve"); }
        public Task<Job> RejectJobAsync(string id) { return PostAsync<Job>("api/jobs/" + Esc(id) + "/reject"); }
        public Task<Job> CancelJobAsync(string id) { return PostAsync<Job>("api/jobs/" + Esc(id) + "/cancel"); }
        /// <summary>Erstellt einen neuen Auftrag mit denselben Daten.</summary>
        public Task<Job> RetryJobAsync(string id) { return PostAsync<Job>("api/jobs/" + Esc(id) + "/retry"); }

        // ---------------- Admin auf Zeit ----------------
        public Task<List<TempAdminGrant>> GetAdminGrantsAsync() { return GetAsync<List<TempAdminGrant>>("api/admingrants"); }

        /// <summary>Admin erstellt direkt eine (sofort aktive) Freigabe. Account muss gesetzt sein.</summary>
        public Task<TempAdminGrant> CreateAdminGrantAsync(TempAdminRequest req)
        {
            return PostAsync<TempAdminGrant>("api/admingrants", req);
        }

        public Task<TempAdminGrant> ApproveAdminGrantAsync(string id) { return PostAsync<TempAdminGrant>("api/admingrants/" + Esc(id) + "/approve"); }
        public Task<TempAdminGrant> RejectAdminGrantAsync(string id) { return PostAsync<TempAdminGrant>("api/admingrants/" + Esc(id) + "/reject"); }
        public Task<TempAdminGrant> RevokeAdminGrantAsync(string id) { return PostAsync<TempAdminGrant>("api/admingrants/" + Esc(id) + "/revoke"); }

        // ---------------- Benutzer ----------------
        public Task<List<PortalUser>> GetUsersAsync() { return GetAsync<List<PortalUser>>("api/users"); }

        public Task<PortalUser> CreateUserAsync(PortalUser user, string password)
        {
            return PostAsync<PortalUser>("api/users", new UserUpsertRequest { User = user, Password = password });
        }

        public Task<PortalUser> UpdateUserAsync(PortalUser user)
        {
            return PutAsync<PortalUser>("api/users/" + Esc(user.UserName), new UserUpsertRequest { User = user });
        }

        public Task<OkResponse> DeleteUserAsync(string userName) { return DeleteAsync<OkResponse>("api/users/" + Esc(userName)); }

        public Task<OkResponse> SetUserPasswordAsync(string userName, string newPassword)
        {
            return PostAsync<OkResponse>("api/users/" + Esc(userName) + "/password", new SetPasswordRequest { NewPassword = newPassword });
        }

        // ---------------- OS-Images / Deployments / PXE ----------------
        public Task<List<OsImage>> GetOsImagesAsync() { return GetAsync<List<OsImage>>("api/osimages"); }
        public Task<OsImage> CreateOsImageAsync(OsImage i) { return PostAsync<OsImage>("api/osimages", i); }
        public Task<OsImage> UpdateOsImageAsync(OsImage i) { return PutAsync<OsImage>("api/osimages/" + Esc(i.Id), i); }
        public Task<OkResponse> DeleteOsImageAsync(string id) { return DeleteAsync<OkResponse>("api/osimages/" + Esc(id)); }

        public Task<List<OsDeployment>> GetDeploymentsAsync() { return GetAsync<List<OsDeployment>>("api/deployments"); }
        public Task<OsDeployment> CreateDeploymentAsync(OsDeployment d) { return PostAsync<OsDeployment>("api/deployments", d); }
        public Task<OsDeployment> UpdateDeploymentAsync(OsDeployment d) { return PutAsync<OsDeployment>("api/deployments/" + Esc(d.Id), d); }
        public Task<OkResponse> DeleteDeploymentAsync(string id) { return DeleteAsync<OkResponse>("api/deployments/" + Esc(id)); }
        /// <summary>Setzt ein Deployment zurück auf Pending (z.B. nach Abbruch).</summary>
        public Task<OsDeployment> ResetDeploymentAsync(string id) { return PostAsync<OsDeployment>("api/deployments/" + Esc(id) + "/reset"); }
        public Task<OsDeployment> CancelDeploymentAsync(string id) { return PostAsync<OsDeployment>("api/deployments/" + Esc(id) + "/cancel"); }

        public Task<PxeStatus> GetPxeStatusAsync() { return GetAsync<PxeStatus>("api/pxe/status"); }

        // ---------------- Verschlüsselung (Bibi Endpoint Protection) ----------------
        /// <summary>Gesicherte Wiederherstellungsschlüssel eines Geräts. includeSecrets=true liefert die Kennwörter (wird protokolliert).</summary>
        public Task<List<RecoveryKeyInfo>> GetRecoveryKeysAsync(string deviceId, bool includeSecrets = false)
        {
            return GetAsync<List<RecoveryKeyInfo>>("api/devices/" + Esc(deviceId) + "/recoverykeys?includeSecrets=" + (includeSecrets ? "true" : "false"));
        }

        /// <summary>Sucht Schlüssel per Key-ID (vollständig oder die ersten 8 Zeichen) – liefert die Kennwörter (wird protokolliert).</summary>
        public Task<List<RecoveryKeyInfo>> SearchRecoveryKeysAsync(string keyId, string reason)
        {
            return GetAsync<List<RecoveryKeyInfo>>("api/recoverykeys/search?keyId=" + Esc(keyId) + "&reason=" + Esc(reason));
        }

        public Task<OkResponse> RotateRecoveryKeyAsync(string deviceId) { return PostAsync<OkResponse>("api/devices/" + Esc(deviceId) + "/encryption/rotate"); }
        /// <summary>BitLocker auf dem Systemlaufwerk für einen Neustart anhalten (z.B. für BIOS-Updates).</summary>
        public Task<OkResponse> SuspendEncryptionAsync(string deviceId) { return PostAsync<OkResponse>("api/devices/" + Esc(deviceId) + "/encryption/suspend"); }

        // ---------------- Einstellungen ----------------
        public Task<ServerSettings> GetSettingsAsync() { return GetAsync<ServerSettings>("api/settings"); }
        public Task<ServerSettings> UpdateSettingsAsync(ServerSettings s) { return PutAsync<ServerSettings>("api/settings", s); }
        /// <summary>Testet die (gespeicherte) AD-Anbindung mit einem Benutzerkonto, ohne sich anzumelden.</summary>
        public Task<DirectoryTestResponse> TestDirectoryAsync(DirectoryTestRequest req) { return PostAsync<DirectoryTestResponse>("api/settings/directory/test", req); }

        // ---------------- Portal-Endpunkte (für Vollständigkeit) ----------------
        public Task<PortalInfo> GetPortalInfoAsync() { return GetAsync<PortalInfo>("api/portal/info"); }
        public Task<List<CatalogItem>> GetCatalogAsync() { return GetAsync<List<CatalogItem>>("api/portal/catalog"); }
        public Task<List<Device>> GetMyDevicesAsync() { return GetAsync<List<Device>>("api/portal/devices"); }
        public Task<Job> PortalInstallAsync(PortalInstallRequest req) { return PostAsync<Job>("api/portal/install", req); }
        public Task<List<Job>> GetMyJobsAsync() { return GetAsync<List<Job>>("api/portal/jobs"); }
        public Task<List<TempAdminGrant>> GetMyAdminGrantsAsync() { return GetAsync<List<TempAdminGrant>>("api/portal/admingrants"); }
        public Task<TempAdminGrant> RequestTempAdminAsync(TempAdminRequest req) { return PostAsync<TempAdminGrant>("api/portal/admingrants", req); }
        public Task<TempAdminGrant> EndMyAdminGrantAsync(string id) { return PostAsync<TempAdminGrant>("api/portal/admingrants/" + Esc(id) + "/end"); }
        public Task<List<PortalEncryptionDevice>> GetMyEncryptionAsync() { return GetAsync<List<PortalEncryptionDevice>>("api/portal/encryption"); }
        public Task<OkResponse> SetMyPinAsync(SetPinRequest req) { return PostAsync<OkResponse>("api/portal/encryption/pin", req); }
        public Task<RecoveryKeyInfo> GetMyRecoveryKeyAsync(RecoveryKeyRequest req) { return PostAsync<RecoveryKeyInfo>("api/portal/encryption/recoverykey", req); }
    }

    /// <summary>Client für den Agent.</summary>
    public class AgentApiClient : ApiClientBase
    {
        public AgentApiClient(string baseUrl) : base(baseUrl)
        {
        }

        public void SetCredentials(string deviceId, string agentToken)
        {
            Http.DefaultRequestHeaders.Remove(AgentHeaders.DeviceId);
            Http.DefaultRequestHeaders.Remove(AgentHeaders.Token);
            Http.DefaultRequestHeaders.Add(AgentHeaders.DeviceId, deviceId);
            Http.DefaultRequestHeaders.Add(AgentHeaders.Token, agentToken);
        }

        public Task<AgentRegisterResponse> RegisterAsync(AgentRegisterRequest req)
        {
            return PostAsync<AgentRegisterResponse>("api/agent/register", req);
        }

        public Task<AgentHeartbeatResponse> HeartbeatAsync(AgentHeartbeatRequest req, CancellationToken ct = default(CancellationToken))
        {
            return PostAsync<AgentHeartbeatResponse>("api/agent/heartbeat", req, ct);
        }

        public Task<OkResponse> SendInventoryAsync(Inventory inventory, CancellationToken ct = default(CancellationToken))
        {
            return PostAsync<OkResponse>("api/agent/inventory", inventory, ct);
        }

        public Task<OkResponse> ReportJobStatusAsync(string jobId, AgentJobStatusRequest req, CancellationToken ct = default(CancellationToken))
        {
            return PostAsync<OkResponse>("api/agent/jobs/" + Esc(jobId) + "/status", req, ct);
        }

        public Task<OkResponse> ReportGrantStatusAsync(string grantId, AgentGrantStatusRequest req, CancellationToken ct = default(CancellationToken))
        {
            return PostAsync<OkResponse>("api/agent/admingrants/" + Esc(grantId) + "/status", req, ct);
        }

        public Task<OkResponse> ReportEncryptionStatusAsync(DeviceEncryptionStatus status, CancellationToken ct = default(CancellationToken))
        {
            return PostAsync<OkResponse>("api/agent/encryption/status", status, ct);
        }

        /// <summary>Sichert Wiederherstellungsschlüssel. Erst nach erfolgreicher Antwort darf der Agent verschlüsseln bzw. alte Schlüssel löschen.</summary>
        public Task<OkResponse> EscrowRecoveryKeysAsync(AgentRecoveryKeyEscrowRequest req, CancellationToken ct = default(CancellationToken))
        {
            return PostAsync<OkResponse>("api/agent/encryption/escrow", req, ct);
        }

        public Task<OkResponse> AckEncryptionCommandAsync(AgentEncryptionAckRequest req, CancellationToken ct = default(CancellationToken))
        {
            return PostAsync<OkResponse>("api/agent/encryption/ack", req, ct);
        }

        /// <summary>Lädt eine Datei (z.B. AgentJob.DownloadPath) in eine lokale Datei herunter.</summary>
        public async Task DownloadToFileAsync(string relativePath, string targetFile, CancellationToken ct = default(CancellationToken))
        {
            using (var http = new HttpClient { BaseAddress = Http.BaseAddress, Timeout = System.Threading.Timeout.InfiniteTimeSpan })
            {
                foreach (var h in Http.DefaultRequestHeaders)
                    http.DefaultRequestHeaders.TryAddWithoutValidation(h.Key, h.Value);
                using (var resp = await http.GetAsync(relativePath.TrimStart('/'), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode)
                    {
                        var text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                        EnsureSuccess(resp, text);
                    }
                    using (var src = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var dst = File.Create(targetFile))
                    {
                        await src.CopyToAsync(dst, 81920, ct).ConfigureAwait(false);
                    }
                }
            }
        }
    }

    /// <summary>StreamContent mit Fortschrittsmeldung in Prozent.</summary>
    internal class ProgressStreamContent : HttpContent
    {
        private readonly Stream _stream;
        private readonly IProgress<int> _progress;

        public ProgressStreamContent(Stream stream, IProgress<int> progress)
        {
            _stream = stream;
            _progress = progress;
        }

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext context)
        {
            var buffer = new byte[81920];
            long total = _stream.CanSeek ? _stream.Length : -1;
            long sent = 0;
            int lastPct = -1;
            int read;
            while ((read = await _stream.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
            {
                await stream.WriteAsync(buffer, 0, read).ConfigureAwait(false);
                sent += read;
                if (_progress != null && total > 0)
                {
                    int pct = (int)(sent * 100 / total);
                    if (pct != lastPct) { lastPct = pct; _progress.Report(pct); }
                }
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            if (_stream.CanSeek) { length = _stream.Length; return true; }
            length = -1;
            return false;
        }
    }
}
