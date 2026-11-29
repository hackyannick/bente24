using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Bente24.Pxe
{
    /// <summary>
    /// ProxyDHCP-Server (UDP 67 + 4011): beantwortet nur PXE-Anfragen ("PXEClient") mit Boot-Informationen.
    /// IP-Adressen vergibt weiterhin der normale DHCP-Server (z.B. die FRITZ!Box).
    /// </summary>
    public sealed class ProxyDhcpServer : IDisposable
    {
        private const byte MsgDiscover = 1, MsgOffer = 2, MsgRequest = 3, MsgAck = 5, MsgInform = 8;
        private static readonly byte[] MagicCookie = { 99, 130, 83, 99 };

        private readonly IPAddress _serverAddress;
        private readonly string _ipxeScriptUrl;
        private readonly Action<string> _log;
        private readonly object _sync = new object();
        private Socket _dhcpSocket;
        private Socket _pxeSocket;
        private Thread _dhcpThread;
        private Thread _pxeThread;
        private volatile bool _running;

        /// <summary>DHCP-Serverport (Standard 67).</summary>
        public int DhcpPort { get; set; }
        /// <summary>PXE-Boot-Server-Port (Standard 4011).</summary>
        public int PxePort { get; set; }
        /// <summary>DHCP-Clientport, an den Broadcast-Antworten gehen (Standard 68).</summary>
        public int ClientPort { get; set; }
        /// <summary>Zieladresse für Broadcast-Antworten (Standard 255.255.255.255; für Tests änderbar).</summary>
        public IPAddress ReplyBroadcastAddress { get; set; }
        /// <summary>Bootdatei für BIOS-Clients (Arch 0).</summary>
        public string BiosBootFile { get; set; }
        /// <summary>Bootdatei für UEFI-x64-Clients (Arch 7/9).</summary>
        public string EfiBootFile { get; set; }
        /// <summary>
        /// Adresse für den Socket auf Port 67. Null = automatisch: unter Windows die Serveradresse
        /// (Windows liefert Broadcasts auch an so gebundene Sockets und sendet über die richtige Schnittstelle),
        /// sonst 0.0.0.0.
        /// </summary>
        public IPAddress DhcpBindAddress { get; set; }

        public IPAddress ServerAddress
        {
            get { return _serverAddress; }
        }

        /// <param name="serverAddress">Eigene IP (siaddr / TFTP-Server). Null/0.0.0.0 = automatisch ermitteln.</param>
        /// <param name="ipxeScriptUrl">URL des iPXE-Bootstrap-Skripts, z.B. http://192.168.178.10:8080/pxe/boot.ipxe</param>
        public ProxyDhcpServer(IPAddress serverAddress, string ipxeScriptUrl, Action<string> log)
        {
            if (serverAddress == null || serverAddress.Equals(IPAddress.Any)) serverAddress = NetUtil.DetectLocalIPv4();
            if (serverAddress.AddressFamily != AddressFamily.InterNetwork)
                throw new ArgumentException("ProxyDHCP benötigt eine IPv4-Adresse.", "serverAddress");
            if (string.IsNullOrWhiteSpace(ipxeScriptUrl)) throw new ArgumentException("iPXE-Skript-URL fehlt.", "ipxeScriptUrl");
            _serverAddress = serverAddress;
            _ipxeScriptUrl = ipxeScriptUrl;
            _log = log ?? (s => { });
            DhcpPort = 67;
            PxePort = 4011;
            ClientPort = 68;
            ReplyBroadcastAddress = IPAddress.Broadcast;
            BiosBootFile = "undionly.kpxe";
            EfiBootFile = "ipxe.efi";
        }

        public bool IsRunning
        {
            get { return _running; }
        }

        public void Start()
        {
            lock (_sync)
            {
                if (_running) return;
                Socket dhcp = null, pxe = null;
                try
                {
                    var dhcpBind = DhcpBindAddress ?? (NetUtil.IsWindows ? _serverAddress : IPAddress.Any);
                    dhcp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    dhcp.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    dhcp.EnableBroadcast = true;
                    NetUtil.DisableUdpConnReset(dhcp);
                    dhcp.Bind(new IPEndPoint(dhcpBind, DhcpPort));

                    pxe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    pxe.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    pxe.EnableBroadcast = true;
                    NetUtil.DisableUdpConnReset(pxe);
                    pxe.Bind(new IPEndPoint(NetUtil.IsWindows ? _serverAddress : IPAddress.Any, PxePort));
                }
                catch
                {
                    if (dhcp != null) dhcp.Close();
                    if (pxe != null) pxe.Close();
                    throw;
                }

                _dhcpSocket = dhcp;
                _pxeSocket = pxe;
                _running = true;
                _dhcpThread = new Thread(() => ReceiveLoop(dhcp, false)) { IsBackground = true, Name = "ProxyDHCP-67" };
                _pxeThread = new Thread(() => ReceiveLoop(pxe, true)) { IsBackground = true, Name = "ProxyDHCP-4011" };
                _dhcpThread.Start();
                _pxeThread.Start();
                Log("ProxyDHCP gestartet (Server " + _serverAddress + ", Ports " + DhcpPort + "/" + PxePort + ", iPXE-Skript " + _ipxeScriptUrl + ")");
            }
        }

        public void Stop()
        {
            Thread t1, t2;
            lock (_sync)
            {
                if (!_running) return;
                _running = false;
                try { _dhcpSocket.Close(); } catch { }
                try { _pxeSocket.Close(); } catch { }
                t1 = _dhcpThread;
                t2 = _pxeThread;
                _dhcpThread = _pxeThread = null;
            }
            if (t1 != null && t1 != Thread.CurrentThread) t1.Join(2000);
            if (t2 != null && t2 != Thread.CurrentThread) t2.Join(2000);
            Log("ProxyDHCP gestoppt.");
        }

        public void Dispose()
        {
            Stop();
        }

        private void Log(string msg)
        {
            try { _log("ProxyDHCP: " + msg); } catch { }
        }

        private void ReceiveLoop(Socket socket, bool pxePort)
        {
            var buffer = new byte[4096];
            while (_running)
            {
                EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                int len;
                try
                {
                    len = socket.ReceiveFrom(buffer, ref remote);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (SocketException ex)
                {
                    if (!_running) break;
                    if (ex.SocketErrorCode == SocketError.ConnectionReset || ex.SocketErrorCode == SocketError.MessageSize) continue;
                    Log("Empfangsfehler: " + ex.Message);
                    Thread.Sleep(100);
                    continue;
                }

                try
                {
                    HandlePacket(socket, buffer, len, (IPEndPoint)remote, pxePort);
                }
                catch (Exception ex)
                {
                    Log("Fehler beim Verarbeiten eines Pakets von " + remote + ": " + ex.Message);
                }
            }
        }

        private sealed class DhcpRequest
        {
            public byte[] Raw;
            public byte MessageType;
            public string VendorClass;
            public int Arch;
            public bool IsIpxe;
            public string Mac;
            public Dictionary<byte, byte[]> Options = new Dictionary<byte, byte[]>();
        }

        private static DhcpRequest Parse(byte[] buf, int len)
        {
            if (len < 240) return null;
            if (buf[0] != 1) return null; // BOOTREQUEST
            for (int i = 0; i < 4; i++) if (buf[236 + i] != MagicCookie[i]) return null;

            var req = new DhcpRequest { Raw = new byte[len] };
            Buffer.BlockCopy(buf, 0, req.Raw, 0, len);

            int pos = 240;
            while (pos < len)
            {
                byte code = buf[pos++];
                if (code == 0) continue;
                if (code == 255) break;
                if (pos >= len) return null;
                int olen = buf[pos++];
                if (pos + olen > len) return null;
                var val = new byte[olen];
                Buffer.BlockCopy(buf, pos, val, 0, olen);
                pos += olen;
                byte[] existing;
                if (req.Options.TryGetValue(code, out existing))
                {
                    // RFC 3396: mehrfach vorkommende Optionen zusammenfügen
                    var merged = new byte[existing.Length + val.Length];
                    Buffer.BlockCopy(existing, 0, merged, 0, existing.Length);
                    Buffer.BlockCopy(val, 0, merged, existing.Length, val.Length);
                    req.Options[code] = merged;
                }
                else
                {
                    req.Options[code] = val;
                }
            }

            byte[] o;
            if (!req.Options.TryGetValue(53, out o) || o.Length < 1) return null;
            req.MessageType = o[0];
            req.VendorClass = req.Options.TryGetValue(60, out o) ? Encoding.ASCII.GetString(o) : string.Empty;
            req.Arch = req.Options.TryGetValue(93, out o) && o.Length >= 2 ? (o[0] << 8) | o[1] : 0;
            req.IsIpxe = (req.Options.TryGetValue(77, out o) && Encoding.ASCII.GetString(o).IndexOf("iPXE", StringComparison.Ordinal) >= 0)
                         || req.Options.ContainsKey(175);

            int hlen = Math.Min((int)buf[2], 16);
            if (hlen == 0) hlen = 6;
            var sb = new StringBuilder();
            for (int i = 0; i < hlen; i++)
            {
                if (i > 0) sb.Append(':');
                sb.Append(buf[28 + i].ToString("X2"));
            }
            req.Mac = sb.ToString();
            return req;
        }

        private static string ArchName(int arch)
        {
            switch (arch)
            {
                case 0: return "BIOS";
                case 6: return "UEFI-x86";
                case 7: return "UEFI-x64";
                case 9: return "UEFI-x64(EBC)";
                case 10: return "UEFI-ARM32";
                case 11: return "UEFI-ARM64";
                case 16: return "UEFI-x64-HTTP";
                default: return "Arch " + arch;
            }
        }

        /// <summary>Wählt die Bootdatei; null = keine Antwort.</summary>
        private string ChooseBootFile(DhcpRequest req)
        {
            if (req.IsIpxe) return _ipxeScriptUrl;
            switch (req.Arch)
            {
                case 0:
                    return BiosBootFile;
                case 6:
                    Log(req.Mac + ": 32-Bit-UEFI-Client – sende " + EfiBootFile + " (funktioniert nur mit einem 32-Bit-iPXE-Build)");
                    return EfiBootFile;
                case 7:
                case 9:
                    return EfiBootFile;
                default:
                    Log(req.Mac + ": Architektur " + ArchName(req.Arch) + " wird nicht unterstützt – keine Antwort");
                    return null;
            }
        }

        private void HandlePacket(Socket socket, byte[] buf, int len, IPEndPoint remote, bool pxePort)
        {
            var req = Parse(buf, len);
            if (req == null) return;
            if (!req.VendorClass.StartsWith("PXEClient", StringComparison.Ordinal)) return;

            byte replyType;
            if (!pxePort)
            {
                if (req.MessageType != MsgDiscover) return;
                replyType = MsgOffer;
            }
            else
            {
                if (req.MessageType != MsgRequest && req.MessageType != MsgInform) return;
                replyType = MsgAck;
            }

            string bootFile = ChooseBootFile(req);
            if (bootFile == null) return;

            var reply = BuildReply(req, replyType, bootFile, !pxePort);

            IPEndPoint dest;
            if (pxePort)
            {
                dest = remote;
            }
            else
            {
                var giaddr = new IPAddress(new[] { req.Raw[24], req.Raw[25], req.Raw[26], req.Raw[27] });
                var ciaddr = new IPAddress(new[] { req.Raw[12], req.Raw[13], req.Raw[14], req.Raw[15] });
                if (!giaddr.Equals(IPAddress.Any)) dest = new IPEndPoint(giaddr, DhcpPort);
                else if (!ciaddr.Equals(IPAddress.Any)) dest = new IPEndPoint(ciaddr, ClientPort);
                else dest = new IPEndPoint(ReplyBroadcastAddress ?? IPAddress.Broadcast, ClientPort);
            }

            socket.SendTo(reply, dest);
            Log(string.Format("{0} {1} ({2}{3}) -> {4} '{5}' an {6}",
                pxePort ? "REQUEST" : "DISCOVER", req.Mac, ArchName(req.Arch), req.IsIpxe ? ", iPXE" : "",
                replyType == MsgOffer ? "OFFER" : "ACK", bootFile, dest));
        }

        private byte[] BuildReply(DhcpRequest req, byte messageType, string bootFile, bool setBroadcastFlag)
        {
            var p = new byte[236];
            p[0] = 2;                 // BOOTREPLY
            p[1] = req.Raw[1];        // htype
            p[2] = req.Raw[2];        // hlen
            p[3] = 0;                 // hops
            Buffer.BlockCopy(req.Raw, 4, p, 4, 4);   // xid
            // secs = 0
            p[10] = req.Raw[10];
            p[11] = req.Raw[11];
            if (setBroadcastFlag) p[10] |= 0x80;
            Buffer.BlockCopy(req.Raw, 12, p, 12, 4);  // ciaddr
            // yiaddr = 0 (ProxyDHCP vergibt keine Adressen)
            Buffer.BlockCopy(_serverAddress.GetAddressBytes(), 0, p, 20, 4); // siaddr
            Buffer.BlockCopy(req.Raw, 24, p, 24, 4);  // giaddr
            Buffer.BlockCopy(req.Raw, 28, p, 28, 16); // chaddr

            var sname = Encoding.ASCII.GetBytes(_serverAddress.ToString());
            Buffer.BlockCopy(sname, 0, p, 44, Math.Min(sname.Length, 63));

            var file = Encoding.ASCII.GetBytes(bootFile);
            if (file.Length <= 127) Buffer.BlockCopy(file, 0, p, 108, file.Length);

            var opts = new List<byte>(256);
            opts.AddRange(MagicCookie);
            AddOption(opts, 53, new[] { messageType });
            AddOption(opts, 54, _serverAddress.GetAddressBytes());
            AddOption(opts, 60, Encoding.ASCII.GetBytes("PXEClient"));

            byte[] o;
            if (req.Options.TryGetValue(97, out o) && o.Length > 0) AddOption(opts, 97, o);

            // Option 43 (PXE Vendor Options): Sub-Option 6 (Discovery Control) = 8 -> Bootdatei direkt laden
            var vendor = new List<byte> { 6, 1, 8 };
            byte[] reqVendor;
            if (req.Options.TryGetValue(43, out reqVendor))
            {
                var bootItem = FindSubOption(reqVendor, 71);
                if (bootItem != null)
                {
                    vendor.Add(71);
                    vendor.Add((byte)bootItem.Length);
                    vendor.AddRange(bootItem);
                }
            }
            vendor.Add(255);
            AddOption(opts, 43, vendor.ToArray());

            AddOption(opts, 66, Encoding.ASCII.GetBytes(_serverAddress.ToString()));
            AddOption(opts, 67, file);
            opts.Add(255);

            var result = new List<byte>(p);
            result.AddRange(opts);
            while (result.Count < 300) result.Add(0);
            return result.ToArray();
        }

        private static void AddOption(List<byte> opts, byte code, byte[] value)
        {
            // Lange Werte (>255) gemäß RFC 3396 aufteilen
            int offset = 0;
            do
            {
                int chunk = Math.Min(255, value.Length - offset);
                opts.Add(code);
                opts.Add((byte)chunk);
                for (int i = 0; i < chunk; i++) opts.Add(value[offset + i]);
                offset += chunk;
            } while (offset < value.Length);
        }

        private static byte[] FindSubOption(byte[] data, byte code)
        {
            int pos = 0;
            while (pos < data.Length)
            {
                byte c = data[pos++];
                if (c == 0) continue;
                if (c == 255) break;
                if (pos >= data.Length) break;
                int l = data[pos++];
                if (pos + l > data.Length) break;
                if (c == code)
                {
                    var v = new byte[l];
                    Buffer.BlockCopy(data, pos, v, 0, l);
                    return v;
                }
                pos += l;
            }
            return null;
        }
    }
}
