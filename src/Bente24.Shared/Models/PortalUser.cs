using System;
using Newtonsoft.Json;

namespace Bente24.Shared.Models
{
    /// <summary>Benutzer für Webportal und Managementkonsole.</summary>
    public class PortalUser
    {
        public string UserName { get; set; }
        public string DisplayName { get; set; }
        public string Email { get; set; }
        public UserRole Role { get; set; }
        public bool Enabled { get; set; } = true;

        /// <summary>Windows-Konto für "Admin auf Zeit", z.B. "LAPTOP01\\yannick" oder "AzureAD\\yannick@outlook.de".</summary>
        public string WindowsAccount { get; set; }
        public bool CanRequestTempAdmin { get; set; } = true;
        public int MaxTempAdminMinutes { get; set; } = 60;

        /// <summary>Nur serverseitig gefüllt; wird nie an Clients ausgeliefert.</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
        public string PasswordHash { get; set; }

        /// <summary>Benutzer stammt aus dem AD (Anmeldung per LDAP, kein lokales Passwort).</summary>
        public bool IsDirectoryUser { get; set; }
        /// <summary>Zeitpunkt, zu dem der PBA-Kennwort-Verifier zuletzt (beim Login) aktualisiert wurde.</summary>
        public DateTime? PbaCredentialUtc { get; set; }

        public DateTime CreatedUtc { get; set; }
        public DateTime? LastLoginUtc { get; set; }

        public override string ToString()
        {
            return string.IsNullOrEmpty(DisplayName) ? UserName : DisplayName + " (" + UserName + ")";
        }
    }
}
