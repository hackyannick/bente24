using System;

namespace Bente24.Shared.Models
{
    /// <summary>"Admin auf Zeit": befristete Mitgliedschaft in der lokalen Administratoren-Gruppe.</summary>
    public class TempAdminGrant
    {
        public string Id { get; set; }
        public string DeviceId { get; set; }
        public string DeviceName { get; set; }
        /// <summary>Windows-Konto, z.B. "LAPTOP01\\yannick", "DOMAIN\\user" oder "AzureAD\\user@contoso.com".</summary>
        public string Account { get; set; }
        public string Reason { get; set; }
        public int DurationMinutes { get; set; }

        public TempAdminStatus Status { get; set; }
        public string RequestedBy { get; set; }
        public DateTime RequestedUtc { get; set; }
        public string DecidedBy { get; set; }
        public DateTime? DecidedUtc { get; set; }
        public DateTime? StartUtc { get; set; }
        public DateTime? ExpiresUtc { get; set; }
        public DateTime? EndedUtc { get; set; }

        /// <summary>Zuletzt vom Agent gemeldeter Zustand.</summary>
        public AgentGrantState AgentState { get; set; }
        public string AgentMessage { get; set; }
        public DateTime? AgentStateUtc { get; set; }
    }
}
