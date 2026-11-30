using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using Bente24.Agent.Encryption;
using Bente24.Shared.Api;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.Agent
{
    /// <summary>
    /// Kern des Agents: Registrierung, Heartbeat-Schleife, Auftragsabarbeitung, "Admin auf Zeit" und Inventar.
    /// Statusmeldungen laufen über eine Outbox (FIFO), damit sie bei Netzwerkproblemen nicht verloren gehen
    /// und in der richtigen Reihenfolge ankommen.
    /// </summary>
    public class AgentRunner
    {
        private const int MinPollSeconds = 10;
        private const int BusyPollSeconds = 10;
        private static readonly TimeSpan InventoryInterval = TimeSpan.FromHours(6);

        private readonly object _clientSync = new object();
        private readonly object _outboxSync = new object();
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private readonly BlockingCollection<AgentJob> _queue = new BlockingCollection<AgentJob>();
        private readonly HashSet<string> _queuedIds = new HashSet<string>();
        private readonly LinkedList<OutboxItem> _outbox = new LinkedList<OutboxItem>();
        private readonly CompletedJobStore _completed;
        private readonly AdminGrantManager _grants;
        private readonly JobExecutor _executor;
        private readonly BitLockerManager _bitlocker;

        private AgentConfig _config;
        private AgentApiClient _client;
        private Thread _mainThread;
        private Thread _workerThread;
        private Timer _grantTimer;
        private volatile string _runningJobId;
        private volatile bool _inventoryRequested = true; // Inventar beim Start
        private int _pollSeconds = 60;

        private class OutboxItem
        {
            public string Kind; // "job" | "grant" | "encack"
            public string Id;
            public AgentJobStatusRequest Job;
            public AgentGrantStatusRequest Grant;
            public AgentEncryptionAckRequest EncryptionAck;
            public int Attempts;
        }

        public AgentRunner()
        {
            AgentPaths.EnsureDataDir();
            _config = AgentConfig.Load();
            _completed = new CompletedJobStore();
            _grants = new AdminGrantManager(EnqueueGrantReport);
            _executor = new JobExecutor(() => Client);
            _bitlocker = new BitLockerManager(() => Client, () => _config.DeviceId, EnqueueEncryptionAck);
        }

        private AgentApiClient Client
        {
            get { lock (_clientSync) return _client; }
        }

        public void Start()
        {
            Log.Info(ProductInfo.Name + " Agent " + ProductInfo.Version + " startet (Server: " + _config.ServerUrl + ")");
            if (string.IsNullOrWhiteSpace(_config.ServerUrl))
                Log.Error("Keine Server-URL konfiguriert. Bitte 'Bente24.Agent.exe install --server URL --key KEY' ausführen.");

            _mainThread = new Thread(MainLoop) { IsBackground = true, Name = "Bente24-Main" };
            _workerThread = new Thread(WorkerLoop) { IsBackground = true, Name = "Bente24-Jobs" };
            _mainThread.Start();
            _workerThread.Start();
            _grantTimer = new Timer(_ => SafeEnforceGrants(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30));
            _bitlocker.Start(_cts.Token);
        }

        public void Stop()
        {
            Log.Info("Agent wird beendet …");
            _cts.Cancel();
            _queue.CompleteAdding();
            if (_grantTimer != null) _grantTimer.Dispose();
            if (_mainThread != null) _mainThread.Join(TimeSpan.FromSeconds(15));
            if (_workerThread != null) _workerThread.Join(TimeSpan.FromSeconds(15));
            _bitlocker.Stop();
            // letzte Meldungen nach Möglichkeit übertragen
            try { FlushOutbox(); } catch { /* ignorieren */ }
            Log.Info("Agent beendet.");
        }

        private void SafeEnforceGrants()
        {
            try { _grants.EnforceExpiry(); }
            catch (Exception ex) { Log.Error("Lokale Ablaufkontrolle fehlgeschlagen", ex); }
        }

        // ------------------------------------------------------------ Hauptschleife

        private void MainLoop()
        {
            var ct = _cts.Token;
            int failures = 0;
            while (!ct.IsCancellationRequested)
            {
                int waitSeconds;
                try
                {
                    if (string.IsNullOrWhiteSpace(_config.ServerUrl))
                    {
                        _config = AgentConfig.Load();
                        waitSeconds = 60;
                    }
                    else
                    {
                        EnsureRegistered(ct);
                        if (ct.IsCancellationRequested) break;

                        FlushOutbox();

                        if (_inventoryRequested || !_config.LastInventoryUtc.HasValue ||
                            DateTime.UtcNow - _config.LastInventoryUtc.Value > InventoryInterval)
                        {
                            SendInventory(ct);
                        }

                        var hb = SystemInfo.BuildHeartbeat(RunningJobIds());
                        var resp = Client.HeartbeatAsync(hb, ct).GetAwaiter().GetResult();
                        if (resp != null) HandleHeartbeat(resp);

                        FlushOutbox();
                        failures = 0;
                        waitSeconds = Busy ? BusyPollSeconds : _pollSeconds;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized)
                {
                    Log.Warn("Server lehnt Agent-Anmeldung ab (401) – Gerät wird neu registriert.");
                    ResetCredentials();
                    failures++;
                    waitSeconds = Backoff(failures);
                }
                catch (Exception ex)
                {
                    failures++;
                    waitSeconds = Backoff(failures);
                    Log.Warn("Serverkommunikation fehlgeschlagen (" + Describe(ex) + "), nächster Versuch in " + waitSeconds + " s");
                }

                WaitOrWake(ct, waitSeconds);
            }
        }

        private bool Busy
        {
            get { return _runningJobId != null || _queue.Count > 0; }
        }

        private readonly AutoResetEvent _wake = new AutoResetEvent(false);

        private void WaitOrWake(CancellationToken ct, int seconds)
        {
            WaitHandle.WaitAny(new[] { ct.WaitHandle, _wake }, TimeSpan.FromSeconds(Math.Max(1, seconds)));
        }

        private static int Backoff(int failures)
        {
            var s = 10 * Math.Pow(2, Math.Min(failures - 1, 6));
            return (int)Math.Min(300, s);
        }

        private static string Describe(Exception ex)
        {
            var e = ex;
            while (e is AggregateException && e.InnerException != null) e = e.InnerException;
            var msg = e.Message;
            if (e.InnerException != null) msg += " → " + e.InnerException.Message;
            return msg;
        }

        private List<string> RunningJobIds()
        {
            var list = new List<string>();
            lock (_queuedIds) list.AddRange(_queuedIds);
            var r = _runningJobId;
            if (r != null && !list.Contains(r)) list.Add(r);
            return list;
        }

        private void HandleHeartbeat(AgentHeartbeatResponse resp)
        {
            _pollSeconds = Math.Max(MinPollSeconds, resp.PollIntervalSeconds <= 0 ? 60 : resp.PollIntervalSeconds);

            try
            {
                _grants.Reconcile(resp.AdminGrants, resp.ServerTimeUtc);
            }
            catch (Exception ex)
            {
                Log.Error("Abgleich 'Admin auf Zeit' fehlgeschlagen", ex);
            }

            if (resp.InventoryRequested) _inventoryRequested = true;

            try
            {
                _bitlocker.UpdateInstructions(resp.Encryption);
            }
            catch (Exception ex)
            {
                Log.Error("BitLocker-Anweisungen konnten nicht übernommen werden", ex);
            }

            foreach (var job in resp.Jobs ?? new List<AgentJob>())
            {
                if (job == null || string.IsNullOrEmpty(job.JobId)) continue;
                if (_completed.Contains(job.JobId))
                {
                    Log.Warn("Auftrag " + job.JobId + " wurde bereits bearbeitet – wird ignoriert.");
                    continue;
                }
                lock (_queuedIds)
                {
                    if (job.JobId == _runningJobId || !_queuedIds.Add(job.JobId)) continue;
                }
                Log.Info("Neuer Auftrag " + job.JobId + ": " + job.Type + (job.Package != null ? " " + job.Package : ""));
                try { _queue.Add(job); }
                catch (InvalidOperationException) { /* wird beendet */ }
            }
        }

        // ------------------------------------------------------------ Registrierung

        private void EnsureRegistered(CancellationToken ct)
        {
            if (_config.HasCredentials)
            {
                if (Client == null)
                {
                    var token = _config.GetToken();
                    if (token == null)
                    {
                        ResetCredentials();
                    }
                    else
                    {
                        var c = new AgentApiClient(_config.ServerUrl);
                        c.SetCredentials(_config.DeviceId, token);
                        SetClient(c);
                        return;
                    }
                }
                else
                {
                    return;
                }
            }

            int attempt = 0;
            while (!ct.IsCancellationRequested)
            {
                attempt++;
                try
                {
                    var req = SystemInfo.BuildRegisterRequest(_config.EnrollmentKey, _config.PendingDeploymentId);
                    Log.Info("Registriere Gerät " + req.Hostname + " am Server " + _config.ServerUrl +
                             (req.DeploymentId != null ? " (Deployment " + req.DeploymentId + ")" : ""));
                    AgentRegisterResponse resp;
                    using (var anon = new AgentApiClient(_config.ServerUrl))
                    {
                        resp = anon.RegisterAsync(req).GetAwaiter().GetResult();
                    }
                    if (resp == null || string.IsNullOrEmpty(resp.DeviceId) || string.IsNullOrEmpty(resp.AgentToken))
                        throw new InvalidOperationException("Ungültige Antwort auf Registrierung");

                    _config.DeviceId = resp.DeviceId;
                    _config.SetToken(resp.AgentToken);
                    _config.PendingDeploymentId = null;
                    _config.LastInventoryUtc = null;
                    _config.Save();

                    var c = new AgentApiClient(_config.ServerUrl);
                    c.SetCredentials(resp.DeviceId, resp.AgentToken);
                    SetClient(c);
                    _inventoryRequested = true;
                    Log.Info("Registrierung erfolgreich. Geräte-ID: " + resp.DeviceId);
                    return;
                }
                catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized || ex.StatusCode == HttpStatusCode.Forbidden)
                {
                    Log.Error("Registrierung abgelehnt (" + (int)ex.StatusCode + "): " + ex.Message + " – Enrollment-Key prüfen.");
                }
                catch (Exception ex)
                {
                    Log.Warn("Registrierung fehlgeschlagen: " + Describe(ex));
                }
                var wait = (int)Math.Min(300, 10 * Math.Pow(2, Math.Min(attempt - 1, 6)));
                Log.Info("Nächster Registrierungsversuch in " + wait + " s");
                if (ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(wait))) return;
            }
        }

        private void SetClient(AgentApiClient c)
        {
            AgentApiClient old;
            lock (_clientSync)
            {
                old = _client;
                _client = c;
            }
            // alter Client wird nicht sofort entsorgt, da ein laufender Download ihn noch nutzen kann
            if (old != null) ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(TimeSpan.FromMinutes(5)); old.Dispose(); });
        }

        private void ResetCredentials()
        {
            _config.ClearCredentials();
            _config.Save();
            SetClient(null);
            lock (_outboxSync) _outbox.Clear(); // Meldungen gehören zur alten Geräte-ID
        }

        // ------------------------------------------------------------ Inventar

        private void SendInventory(CancellationToken ct)
        {
            Log.Info("Sammle Inventar …");
            var inv = SystemInfo.CollectInventory();
            Client.SendInventoryAsync(inv, ct).GetAwaiter().GetResult();
            _inventoryRequested = false;
            lock (_config)
            {
                _config.LastInventoryUtc = DateTime.UtcNow;
                _config.Save();
            }
            Log.Info("Inventar übertragen (" + inv.Software.Count + " Programme).");
        }

        // ------------------------------------------------------------ Aufträge

        private void WorkerLoop()
        {
            var ct = _cts.Token;
            try
            {
                foreach (var job in _queue.GetConsumingEnumerable(ct))
                {
                    _runningJobId = job.JobId;
                    lock (_queuedIds) _queuedIds.Remove(job.JobId);
                    try
                    {
                        ProcessJob(job, ct);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Fehler bei Auftrag " + job.JobId, ex);
                    }
                    finally
                    {
                        _runningJobId = null;
                    }
                    if (ct.IsCancellationRequested) break;
                }
            }
            catch (OperationCanceledException)
            {
                // Beenden
            }
        }

        private void ProcessJob(AgentJob job, CancellationToken ct)
        {
            if (_completed.Contains(job.JobId)) return;
            Log.Info("Bearbeite Auftrag " + job.JobId + " (" + job.Type + ")");
            EnqueueJobReport(job.JobId, new AgentJobStatusRequest { Status = JobStatus.Running, Message = "Wird ausgeführt" });
            FlushOutboxSafe();

            JobResult result;
            if (job.Type == JobType.Reboot)
            {
                result = JobResult.Ok("Neustart wird eingeleitet");
            }
            else if (job.Type == JobType.RefreshInventory)
            {
                try
                {
                    SendInventory(ct);
                    result = JobResult.Ok("Inventar übertragen");
                }
                catch (Exception ex)
                {
                    result = JobResult.Fail("Inventar konnte nicht übertragen werden: " + Describe(ex));
                }
            }
            else
            {
                result = _executor.Execute(job, ct);
            }

            Log.Info("Auftrag " + job.JobId + ": " + result.Status + " – " + result.Message);
            _completed.Add(job.JobId);
            EnqueueJobReport(job.JobId, new AgentJobStatusRequest
            {
                Status = result.Status,
                ExitCode = result.ExitCode,
                Message = result.Message,
                Log = Format.Truncate(result.Log, ProcessRunner.MaxOutput)
            });
            FlushOutboxSafe();

            if (job.Type == JobType.Reboot && !ct.IsCancellationRequested)
                JobExecutor.StartReboot(job);

            // Zustand zeitnah melden (z.B. neue Software im Inventar nach Installation)
            if (result.Status == JobStatus.Succeeded && (job.Type == JobType.InstallPackage || job.Type == JobType.UninstallPackage))
                _inventoryRequested = true;
            _wake.Set();
        }

        // ------------------------------------------------------------ Outbox

        private void EnqueueJobReport(string jobId, AgentJobStatusRequest req)
        {
            lock (_outboxSync) _outbox.AddLast(new OutboxItem { Kind = "job", Id = jobId, Job = req });
        }

        private void EnqueueGrantReport(string grantId, AgentGrantStatusRequest req)
        {
            lock (_outboxSync) _outbox.AddLast(new OutboxItem { Kind = "grant", Id = grantId, Grant = req });
            _wake.Set();
        }

        private void EnqueueEncryptionAck(AgentEncryptionAckRequest req)
        {
            lock (_outboxSync) _outbox.AddLast(new OutboxItem { Kind = "encack", Id = req.RequestId, EncryptionAck = req });
            _wake.Set();
        }

        private void FlushOutboxSafe()
        {
            try { FlushOutbox(); }
            catch (Exception ex) { Log.Warn("Statusmeldung nicht übertragen (wird erneut versucht): " + Describe(ex)); }
        }

        /// <summary>Überträgt Meldungen in FIFO-Reihenfolge; stoppt beim ersten Netzwerkfehler.</summary>
        private void FlushOutbox()
        {
            lock (_outboxSync)
            {
                var client = Client;
                if (client == null) return;
                while (_outbox.Count > 0)
                {
                    var item = _outbox.First.Value;
                    try
                    {
                        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                        {
                            if (item.Kind == "job")
                                client.ReportJobStatusAsync(item.Id, item.Job, cts.Token).GetAwaiter().GetResult();
                            else if (item.Kind == "encack")
                                client.AckEncryptionCommandAsync(item.EncryptionAck, cts.Token).GetAwaiter().GetResult();
                            else
                                client.ReportGrantStatusAsync(item.Id, item.Grant, cts.Token).GetAwaiter().GetResult();
                        }
                        _outbox.RemoveFirst();
                    }
                    catch (ApiException ex) when (ex.StatusCode != HttpStatusCode.Unauthorized && (int)ex.StatusCode >= 400 && (int)ex.StatusCode < 500)
                    {
                        // z.B. Auftrag gelöscht – Meldung verwerfen
                        Log.Warn("Server verwirft Meldung für " + item.Kind + " " + item.Id + ": " + ex.Message);
                        _outbox.RemoveFirst();
                    }
                    catch (ApiException ex) when ((int)ex.StatusCode >= 500)
                    {
                        item.Attempts++;
                        if (item.Attempts >= 20)
                        {
                            Log.Warn("Meldung für " + item.Kind + " " + item.Id + " nach 20 Versuchen verworfen: " + ex.Message);
                            _outbox.RemoveFirst();
                            continue;
                        }
                        throw;
                    }
                }
            }
        }
    }
}
