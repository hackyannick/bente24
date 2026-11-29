namespace Bente24.Shared.Models
{
    public enum UserRole
    {
        User = 0,
        Admin = 1
    }

    public enum InstallerType
    {
        /// <summary>Windows Installer Paket (.msi) – msiexec /i ... /qn</summary>
        Msi = 0,
        /// <summary>Setup-Programm (.exe) mit Silent-Parametern</summary>
        Exe = 1,
        /// <summary>winget Paket-ID (kein Upload nötig)</summary>
        Winget = 2,
        /// <summary>Chocolatey Paket-ID (Chocolatey muss auf dem Client vorhanden sein)</summary>
        Chocolatey = 3,
        /// <summary>PowerShell-Skript (hochgeladene .ps1 oder ScriptContent)</summary>
        PowerShell = 4
    }

    public enum DetectionType
    {
        None = 0,
        /// <summary>Value = MSI ProductCode {GUID}</summary>
        MsiProductCode = 1,
        /// <summary>Value = Registry-Pfad, z.B. HKLM\SOFTWARE\Vendor\App (optional "|ValueName")</summary>
        RegistryKey = 2,
        /// <summary>Value = Dateipfad, Umgebungsvariablen erlaubt (%ProgramFiles%\App\app.exe)</summary>
        File = 3,
        /// <summary>Value = Teil des DisplayName im Uninstall-Zweig der Registry</summary>
        DisplayName = 4
    }

    public enum JobType
    {
        InstallPackage = 0,
        UninstallPackage = 1,
        RunScript = 2,
        Reboot = 3,
        RefreshInventory = 4
    }

    public enum JobStatus
    {
        /// <summary>Self-Service Anfrage wartet auf Genehmigung durch einen Admin</summary>
        WaitingForApproval = 0,
        /// <summary>Bereit, wird beim nächsten Heartbeat an den Agent ausgeliefert</summary>
        Pending = 1,
        /// <summary>An den Agent ausgeliefert</summary>
        Delivered = 2,
        Running = 3,
        Succeeded = 4,
        Failed = 5,
        Cancelled = 6,
        Rejected = 7
    }

    public enum TempAdminStatus
    {
        /// <summary>Angefragt, wartet auf Genehmigung</summary>
        Requested = 0,
        /// <summary>Genehmigt und aktiv (Agent setzt Mitgliedschaft)</summary>
        Active = 1,
        Rejected = 2,
        /// <summary>Zeit abgelaufen</summary>
        Expired = 3,
        /// <summary>Vorzeitig beendet (Admin oder Benutzer)</summary>
        Revoked = 4
    }

    public enum AgentGrantState
    {
        Unknown = 0,
        Applied = 1,
        Removed = 2,
        Failed = 3
    }

    public enum DeploymentStatus
    {
        /// <summary>Wartet darauf, dass der Rechner per PXE bootet</summary>
        Pending = 0,
        /// <summary>iPXE hat das Boot-Skript abgerufen – Installation läuft</summary>
        Started = 1,
        /// <summary>Agent hat sich nach der Installation registriert</summary>
        Completed = 2,
        Failed = 3,
        Cancelled = 4
    }

    public enum PxeUnknownClientAction
    {
        /// <summary>Unbekannte Clients booten von der lokalen Festplatte</summary>
        LocalBoot = 0,
        /// <summary>Unbekannte Clients erhalten ein iPXE-Menü zur Auswahl eines Betriebssystems</summary>
        Menu = 1
    }
}
