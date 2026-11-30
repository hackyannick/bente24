using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Bente24.Shared.Util;

namespace Bente24.Shared.Models
{
    // =====================================================================
    // Bibi PBA – eigene grafische Pre-Boot-Authentifizierung (UEFI)
    // =====================================================================

    /// <summary>AD-/LDAP-Anmeldung für Portal und Konsole (Teil der ServerSettings).</summary>
    public class DirectorySettings
    {
        public bool Enabled { get; set; }
        /// <summary>Hostname oder IP eines Domänencontrollers, z.B. dc01.ad.example.local</summary>
        public string Server { get; set; }
        /// <summary>389 (LDAP) bzw. 636 (LDAPS).</summary>
        public int Port { get; set; } = 389;
        public bool UseSsl { get; set; }
        /// <summary>DNS-Name der Domäne (UPN-Suffix), z.B. ad.example.local – Anmeldung als benutzer@domäne.</summary>
        public string DomainDns { get; set; }
        /// <summary>NetBIOS-Name der Domäne, z.B. AD – ergibt das Windows-Konto AD\benutzer.</summary>
        public string DomainNetbios { get; set; }
        /// <summary>Suchbasis, z.B. DC=ad,DC=example,DC=local (leer = aus DomainDns ableiten).</summary>
        public string BaseDn { get; set; }
        /// <summary>Optional: nur Mitglieder dieser Gruppe (DN) dürfen sich anmelden.</summary>
        public string UserGroupDn { get; set; }
        /// <summary>Optional: Mitglieder dieser Gruppe (DN) erhalten die Rolle Admin.</summary>
        public string AdminGroupDn { get; set; }
    }

    /// <summary>Vom Agent gemeldeter Zustand der Bibi PBA.</summary>
    public class PbaStatus
    {
        /// <summary>Gerät erfüllt die Voraussetzungen (UEFI, Secure Boot aus, BitLocker aktiv).</summary>
        public bool Supported { get; set; }
        public string UnsupportedReason { get; set; }
        public bool FirmwareUefi { get; set; }
        public bool SecureBootEnabled { get; set; }
        /// <summary>BibiPBA.efi liegt auf der EFI-Systempartition.</summary>
        public bool Installed { get; set; }
        /// <summary>Der PBA-Booteintrag steht in der Firmware-Bootreihenfolge an erster Stelle.</summary>
        public bool BootEntryFirst { get; set; }
        public string BootEntryId { get; set; }
        /// <summary>Der TPM-Schutz des Systemlaufwerks ist an das PBA-PCR-Profil gebunden.</summary>
        public bool ProtectorBound { get; set; }
        /// <summary>Version der auf der ESP installierten Benutzerdatei (siehe PbaUsersFile.Version).</summary>
        public string ConfigVersion { get; set; }
        public int UserCount { get; set; }
        /// <summary>BitLocker ist für den Übergang angehalten – der nächste Neustart aktiviert die PBA vollständig.</summary>
        public bool AwaitingReboot { get; set; }
        public string LastError { get; set; }

        public bool IsActive
        {
            get { return Installed && BootEntryFirst && ProtectorBound; }
        }
    }

    /// <summary>Ein Benutzer, der sich an der PBA anmelden darf (nur Hash, nie das Passwort).</summary>
    public class AgentPbaUser
    {
        /// <summary>Anmeldename (sAMAccountName bzw. Portal-Benutzername), klein geschrieben.</summary>
        public string UserName { get; set; }
        public string DisplayName { get; set; }
        public int Iterations { get; set; }
        public string SaltHex { get; set; }
        public string HashHex { get; set; }
    }

    /// <summary>Teil von AgentEncryptionInstructions: Soll-Zustand der PBA auf dem Gerät.</summary>
    public class AgentPbaConfig
    {
        public bool Enabled { get; set; }
        public string Organization { get; set; }
        public string Message { get; set; }
        public int MaxFailedAttempts { get; set; } = 5;
        public List<AgentPbaUser> Users { get; set; } = new List<AgentPbaUser>();
        /// <summary>= PbaUsersFile.Version(this); der Agent vergleicht damit die installierte Datei.</summary>
        public string ConfigVersion { get; set; }
    }

    /// <summary>
    /// PBA-Kennwort-Verifier: PBKDF2-HMAC-SHA256 über das UTF-8-kodierte Passwort (Unicode NFC), 16 Byte Salt, 32 Byte Ergebnis.
    /// Identisch im C-Code der UEFI-PBA implementiert.
    /// </summary>
    public static class PbaHash
    {
        public const int DefaultIterations = 60000;

        public static AgentPbaUser Create(string userName, string displayName, string password, int iterations)
        {
            var salt = new byte[16];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(salt);
            return new AgentPbaUser
            {
                UserName = PbaUsersFile.NormalizeUserName(userName),
                DisplayName = displayName,
                Iterations = iterations,
                SaltHex = Hashing.ToHex(salt),
                HashHex = Hashing.ToHex(Derive(password, salt, iterations))
            };
        }

        public static byte[] Derive(string password, byte[] salt, int iterations)
        {
            var pw = Encoding.UTF8.GetBytes((password ?? string.Empty).Normalize(NormalizationForm.FormC));
            using (var kdf = new Rfc2898DeriveBytes(pw, salt, iterations, HashAlgorithmName.SHA256))
                return kdf.GetBytes(32);
        }

        public static bool Verify(AgentPbaUser user, string password)
        {
            var salt = FromHex(user.SaltHex);
            return Hashing.SecureEquals(Hashing.ToHex(Derive(password, salt, user.Iterations)), user.HashHex);
        }

        public static byte[] FromHex(string hex)
        {
            var b = new byte[hex.Length / 2];
            for (int i = 0; i < b.Length; i++) b[i] = byte.Parse(hex.Substring(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return b;
        }
    }

    /// <summary>
    /// Format der Benutzerdatei \EFI\Bibi\users.dat auf der EFI-Systempartition (UTF-8, LF, ohne BOM):
    /// <code>
    /// BIBIPBA 1
    /// org=&lt;Organisation&gt;
    /// msg=&lt;Hinweistext&gt;
    /// maxfail=&lt;n&gt;
    /// user=&lt;username&gt;\t&lt;anzeigename&gt;\t&lt;iterationen&gt;\t&lt;salt-hex&gt;\t&lt;hash-hex&gt;
    /// ...
    /// end
    /// </code>
    /// Die PBA misst den kompletten Dateiinhalt in PCR 8 (TCG2 HashLogExtendEvent). Fehlt die Datei, wird der
    /// ASCII-Text "BIBIPBA-NOUSERS" gemessen.
    /// </summary>
    public static class PbaUsersFile
    {
        public const string Header = "BIBIPBA 1";
        public const string EspDirectory = @"\EFI\Bibi";
        public const string EfiFileName = "BibiPBA.efi";
        public const string UsersFileName = "users.dat";
        /// <summary>PCR-Profil des TPM-Schutzes bei aktiver PBA (Secure Boot aus): Firmware, Option-ROMs, Bootmanager (inkl. PBA), PBA-Benutzerdatei, BitLocker-Zugriffskontrolle.</summary>
        public static readonly byte[] PcrProfile = { 0, 2, 4, 8, 11 };
        public const int PbaPcr = 8;

        public static string NormalizeUserName(string userName)
        {
            var u = (userName ?? string.Empty).Trim();
            int bs = u.LastIndexOf('\\');
            if (bs >= 0) u = u.Substring(bs + 1);
            int at = u.IndexOf('@');
            if (at > 0) u = u.Substring(0, at);
            return Clean(u).ToLowerInvariant();
        }

        private static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new StringBuilder(s.Length);
            foreach (var c in s)
                if (c != '\t' && c != '\r' && c != '\n' && !char.IsControl(c)) sb.Append(c);
            return sb.ToString().Trim();
        }

        public static string Build(AgentPbaConfig config)
        {
            var sb = new StringBuilder();
            sb.Append(Header).Append('\n');
            sb.Append("org=").Append(Clean(config.Organization)).Append('\n');
            sb.Append("msg=").Append(Clean(config.Message)).Append('\n');
            sb.Append("maxfail=").Append(Math.Max(1, config.MaxFailedAttempts).ToString(CultureInfo.InvariantCulture)).Append('\n');
            foreach (var u in (config.Users ?? new List<AgentPbaUser>())
                .Where(x => x != null && !string.IsNullOrEmpty(x.UserName))
                .OrderBy(x => x.UserName, StringComparer.Ordinal))
            {
                sb.Append("user=")
                  .Append(NormalizeUserName(u.UserName)).Append('\t')
                  .Append(Clean(u.DisplayName)).Append('\t')
                  .Append(u.Iterations.ToString(CultureInfo.InvariantCulture)).Append('\t')
                  .Append((u.SaltHex ?? string.Empty).ToLowerInvariant()).Append('\t')
                  .Append((u.HashHex ?? string.Empty).ToLowerInvariant()).Append('\n');
            }
            sb.Append("end\n");
            return sb.ToString();
        }

        public static byte[] BuildBytes(AgentPbaConfig config)
        {
            return new UTF8Encoding(false).GetBytes(Build(config));
        }

        /// <summary>Erste 16 Hex-Zeichen des SHA-256 über den Dateiinhalt.</summary>
        public static string Version(AgentPbaConfig config)
        {
            using (var sha = SHA256.Create())
                return Hashing.ToHex(sha.ComputeHash(BuildBytes(config))).Substring(0, 16);
        }

        public static string VersionOfFile(byte[] content)
        {
            using (var sha = SHA256.Create())
                return Hashing.ToHex(sha.ComputeHash(content)).Substring(0, 16);
        }
    }
}
