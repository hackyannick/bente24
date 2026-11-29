namespace Bente24.Pxe
{
    // Implementierungen:
    //   TftpServer      -> TftpServer.cs
    //   ProxyDhcpServer -> ProxyDhcpServer.cs
    //   PxeScripts      -> PxeScripts.cs

    public static class PxeFiles
    {
        /// <summary>Dateien relativ zum TFTP-Root.</summary>
        public static readonly string[] TftpRequired = { "undionly.kpxe", "ipxe.efi" };
        /// <summary>Dateien relativ zum HTTP-Root (ausgeliefert unter /pxe/files/...).</summary>
        public static readonly string[] HttpRequired = { "wimboot", "winpe/BCD", "winpe/boot.sdi", "winpe/boot.wim" };
        /// <summary>Dateien, die unter /pxe/deploy/{id}/{name} generiert werden.</summary>
        public static readonly string[] DeployFiles = { "winpeshl.ini", "install.cmd", "unattend.xml", "SetupComplete.cmd" };
    }
}
