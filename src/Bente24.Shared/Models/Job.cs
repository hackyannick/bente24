using System;
using System.Collections.Generic;

namespace Bente24.Shared.Models
{
    /// <summary>Ein Auftrag für einen Agent (Software installieren, Skript ausführen, ...).</summary>
    public class Job
    {
        public string Id { get; set; }
        public string DeviceId { get; set; }
        /// <summary>Denormalisiert für Anzeige.</summary>
        public string DeviceName { get; set; }
        public JobType Type { get; set; }
        public string PackageId { get; set; }
        /// <summary>Denormalisiert für Anzeige.</summary>
        public string PackageName { get; set; }
        /// <summary>Zusätzliche Parameter, z.B. "script" bei RunScript, "message"/"delaySeconds" bei Reboot.</summary>
        public Dictionary<string, string> Parameters { get; set; } = new Dictionary<string, string>();

        public JobStatus Status { get; set; }
        /// <summary>Wer den Auftrag erstellt hat (Portal-/Konsolen-Benutzer oder "system").</summary>
        public string CreatedBy { get; set; }
        /// <summary>True, wenn der Auftrag aus dem Self-Service-Portal stammt.</summary>
        public bool IsSelfService { get; set; }
        public string ApprovedBy { get; set; }

        public DateTime CreatedUtc { get; set; }
        public DateTime? DeliveredUtc { get; set; }
        public DateTime? StartedUtc { get; set; }
        public DateTime? CompletedUtc { get; set; }

        public int? ExitCode { get; set; }
        public string ResultMessage { get; set; }
        /// <summary>Ausgabe/Log des Installers (gekürzt).</summary>
        public string Log { get; set; }

        public bool IsFinished
        {
            get
            {
                return Status == JobStatus.Succeeded || Status == JobStatus.Failed ||
                       Status == JobStatus.Cancelled || Status == JobStatus.Rejected;
            }
        }
    }
}
