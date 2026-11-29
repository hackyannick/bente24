using System;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Bente24.Pxe
{
    internal static class NetUtil
    {
        public static bool IsWindows
        {
            get { return Environment.OSVersion.Platform == PlatformID.Win32NT; }
        }

        /// <summary>
        /// Unter Windows liefert ein UDP-Socket nach einem ICMP "Port unreachable" beim nächsten
        /// Receive eine WSAECONNRESET-Ausnahme. Das wird hier abgeschaltet (SIO_UDP_CONNRESET).
        /// </summary>
        public static void DisableUdpConnReset(Socket socket)
        {
            if (!IsWindows) return;
            try
            {
                const int SIO_UDP_CONNRESET = -1744830452;
                socket.IOControl(SIO_UDP_CONNRESET, new byte[] { 0, 0, 0, 0 }, null);
            }
            catch
            {
                // nicht kritisch
            }
        }

        /// <summary>Erste aktive, nicht-Loopback IPv4-Adresse des Rechners.</summary>
        public static IPAddress DetectLocalIPv4()
        {
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    var props = nic.GetIPProperties();
                    var addr = props.UnicastAddresses
                        .Select(a => a.Address)
                        .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
                    if (addr != null && props.GatewayAddresses.Count > 0) return addr;
                }
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    var addr = nic.GetIPProperties().UnicastAddresses
                        .Select(a => a.Address)
                        .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a));
                    if (addr != null) return addr;
                }
            }
            catch
            {
                // ignorieren
            }
            return IPAddress.Loopback;
        }
    }
}
