using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Bente24.Pxe
{
    /// <summary>
    /// TFTP-Server (RFC 1350/2347/2348/2349, Windowsize nach RFC 7440), nur Lesen (RRQ).
    /// Jede Übertragung läuft auf einem eigenen Socket (eigene TID) in einem eigenen Thread.
    /// </summary>
    public sealed class TftpServer : IDisposable
    {
        private const ushort OpRrq = 1, OpWrq = 2, OpData = 3, OpAck = 4, OpError = 5, OpOack = 6;

        private readonly string _root;
        private readonly IPAddress _bindAddress;
        private readonly Action<string> _log;
        private readonly object _sync = new object();
        private Socket _socket;
        private Thread _thread;
        private volatile bool _running;
        private int _activeTransfers;

        /// <summary>UDP-Port (Standard 69).</summary>
        public int Port { get; set; }
        /// <summary>Obergrenze für die vom Client gewünschte Blockgröße (Standard 1468 = passt in einen Ethernet-Frame).</summary>
        public int MaxBlockSize { get; set; }
        /// <summary>Obergrenze für die Windowsize (RFC 7440). 1 = klassisches Lock-Step.</summary>
        public int MaxWindowSize { get; set; }
        /// <summary>Timeout in Sekunden, wenn der Client keinen vorgibt.</summary>
        public int DefaultTimeoutSeconds { get; set; }
        /// <summary>Anzahl Wiederholungen pro Block bevor abgebrochen wird.</summary>
        public int MaxRetries { get; set; }

        public string RootDirectory
        {
            get { return _root; }
        }

        public int ActiveTransfers
        {
            get { return Thread.VolatileRead(ref _activeTransfers); }
        }

        public TftpServer(string rootDirectory, IPAddress bindAddress, Action<string> log)
        {
            if (string.IsNullOrWhiteSpace(rootDirectory)) throw new ArgumentException("TFTP-Root fehlt.", "rootDirectory");
            _root = Path.GetFullPath(rootDirectory);
            _bindAddress = bindAddress ?? IPAddress.Any;
            _log = log ?? (s => { });
            Port = 69;
            MaxBlockSize = 1468;
            MaxWindowSize = 16;
            DefaultTimeoutSeconds = 3;
            MaxRetries = 5;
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
                Directory.CreateDirectory(_root);
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                try
                {
                    NetUtil.DisableUdpConnReset(socket);
                    socket.Bind(new IPEndPoint(_bindAddress, Port));
                }
                catch
                {
                    socket.Close();
                    throw;
                }
                _socket = socket;
                _running = true;
                _thread = new Thread(ReceiveLoop) { IsBackground = true, Name = "TFTP-Listener" };
                _thread.Start();
                Log("TFTP-Server gestartet auf " + _bindAddress + ":" + Port + ", Root: " + _root);
            }
        }

        public void Stop()
        {
            Thread t;
            lock (_sync)
            {
                if (!_running) return;
                _running = false;
                try { _socket.Close(); } catch { }
                _socket = null;
                t = _thread;
                _thread = null;
            }
            if (t != null && t != Thread.CurrentThread) t.Join(2000);
            Log("TFTP-Server gestoppt.");
        }

        public void Dispose()
        {
            Stop();
        }

        private void Log(string msg)
        {
            try { _log("TFTP: " + msg); } catch { }
        }

        private void ReceiveLoop()
        {
            var buffer = new byte[65536];
            var socket = _socket;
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

                if (len < 4) continue;
                var packet = new byte[len];
                Buffer.BlockCopy(buffer, 0, packet, 0, len);
                var client = (IPEndPoint)remote;
                ushort op = (ushort)((packet[0] << 8) | packet[1]);
                if (op == OpRrq)
                {
                    var t = new Thread(() => HandleReadRequest(client, packet)) { IsBackground = true, Name = "TFTP-" + client };
                    t.Start();
                }
                else if (op == OpWrq)
                {
                    SendError(socket, client, 2, "Schreibzugriff nicht erlaubt (nur Lesen)");
                    Log(client + ": Schreibanfrage abgelehnt");
                }
                else if (op != OpError)
                {
                    SendError(socket, client, 4, "Ungueltige Operation");
                }
            }
        }

        private static List<string> ParseStrings(byte[] packet, int offset)
        {
            var list = new List<string>();
            int start = offset;
            for (int i = offset; i < packet.Length; i++)
            {
                if (packet[i] == 0)
                {
                    list.Add(Encoding.ASCII.GetString(packet, start, i - start));
                    start = i + 1;
                }
            }
            return list;
        }

        private void HandleReadRequest(IPEndPoint client, byte[] packet)
        {
            Interlocked.Increment(ref _activeTransfers);
            Socket sock = null;
            try
            {
                var strings = ParseStrings(packet, 2);
                if (strings.Count < 2)
                {
                    SendError(_socket, client, 4, "Ungueltige Anfrage");
                    return;
                }
                string fileName = strings[0];
                string mode = strings[1].ToLowerInvariant();
                var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int i = 2; i + 1 < strings.Count; i += 2)
                {
                    if (!options.ContainsKey(strings[i])) options[strings[i]] = strings[i + 1];
                }

                sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                NetUtil.DisableUdpConnReset(sock);
                sock.Bind(new IPEndPoint(_bindAddress, 0));

                if (mode != "octet" && mode != "netascii")
                {
                    SendError(sock, client, 4, "Modus nicht unterstuetzt: " + mode);
                    return;
                }

                string path = ResolvePath(fileName);
                if (path == null)
                {
                    SendError(sock, client, 1, "Datei nicht gefunden");
                    Log(client + ": '" + fileName + "' nicht gefunden");
                    return;
                }

                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    Transfer(sock, client, fileName, fs, options);
                }
            }
            catch (Exception ex)
            {
                Log(client + ": Fehler bei der Übertragung: " + ex.Message);
                try { if (sock != null) SendError(sock, client, 0, "Serverfehler"); } catch { }
            }
            finally
            {
                if (sock != null) sock.Close();
                Interlocked.Decrement(ref _activeTransfers);
            }
        }

        private void Transfer(Socket sock, IPEndPoint client, string fileName, FileStream fs, Dictionary<string, string> options)
        {
            long size = fs.Length;
            int blockSize = 512;
            int timeoutSec = DefaultTimeoutSeconds;
            int window = 1;
            var oack = new List<KeyValuePair<string, string>>();

            foreach (var kv in options)
            {
                int v;
                string key = kv.Key.ToLowerInvariant();
                switch (key)
                {
                    case "blksize":
                        if (int.TryParse(kv.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= 8)
                        {
                            blockSize = Math.Min(Math.Min(v, 65464), Math.Max(8, MaxBlockSize));
                            oack.Add(new KeyValuePair<string, string>("blksize", blockSize.ToString(CultureInfo.InvariantCulture)));
                        }
                        break;
                    case "tsize":
                        oack.Add(new KeyValuePair<string, string>("tsize", size.ToString(CultureInfo.InvariantCulture)));
                        break;
                    case "timeout":
                        if (int.TryParse(kv.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= 1 && v <= 255)
                        {
                            timeoutSec = v;
                            oack.Add(new KeyValuePair<string, string>("timeout", v.ToString(CultureInfo.InvariantCulture)));
                        }
                        break;
                    case "windowsize":
                        if (MaxWindowSize > 1 && int.TryParse(kv.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= 1 && v <= 65535)
                        {
                            window = Math.Min(v, MaxWindowSize);
                            oack.Add(new KeyValuePair<string, string>("windowsize", window.ToString(CultureInfo.InvariantCulture)));
                        }
                        break;
                }
            }

            var sw = Stopwatch.StartNew();
            int timeoutMs = timeoutSec * 1000;

            if (oack.Count > 0)
            {
                var ms = new MemoryStream();
                ms.WriteByte(0);
                ms.WriteByte((byte)OpOack);
                foreach (var kv in oack)
                {
                    var k = Encoding.ASCII.GetBytes(kv.Key);
                    var val = Encoding.ASCII.GetBytes(kv.Value);
                    ms.Write(k, 0, k.Length);
                    ms.WriteByte(0);
                    ms.Write(val, 0, val.Length);
                    ms.WriteByte(0);
                }
                var oackPacket = ms.ToArray();
                bool acked = false;
                for (int attempt = 0; attempt <= MaxRetries && !acked; attempt++)
                {
                    sock.SendTo(oackPacket, client);
                    var result = WaitForAck(sock, client, timeoutMs, b => b == 0);
                    if (result == AckResult.Error)
                    {
                        // Typisch bei PXE-Firmware: erst nur tsize abfragen, dann abbrechen und neu anfordern.
                        return;
                    }
                    if (result == AckResult.Ok) acked = true;
                }
                if (!acked)
                {
                    Log(client + ": keine Bestätigung der Optionen für '" + fileName + "', Abbruch");
                    return;
                }
            }

            Log(client + ": sende '" + fileName + "' (" + size + " Bytes, blksize " + blockSize + ", window " + window + ")");

            long totalBlocks = size / blockSize + 1; // letzter Block ist kürzer als blockSize (ggf. 0 Bytes)
            long baseBlock = 1;
            int retries = 0;
            var data = new byte[blockSize + 4];
            data[1] = (byte)OpData;

            while (baseBlock <= totalBlocks)
            {
                long end = Math.Min(baseBlock + window - 1, totalBlocks);
                for (long b = baseBlock; b <= end; b++)
                {
                    fs.Position = (b - 1) * blockSize;
                    int read = ReadFully(fs, data, 4, blockSize);
                    ushort bn = (ushort)(b & 0xFFFF);
                    data[2] = (byte)(bn >> 8);
                    data[3] = (byte)(bn & 0xFF);
                    sock.SendTo(data, 0, read + 4, SocketFlags.None, client);
                }

                long ackedAbs = -1;
                var res = WaitForAck(sock, client, timeoutMs, bn =>
                {
                    for (long a = end; a >= baseBlock; a--)
                    {
                        if ((ushort)(a & 0xFFFF) == bn)
                        {
                            ackedAbs = a;
                            return true;
                        }
                    }
                    // Doppeltes ACK des vorherigen Blocks ignorieren (Sorcerer's Apprentice)
                    return false;
                });

                if (res == AckResult.Error) return;
                if (res == AckResult.Ok && ackedAbs >= baseBlock)
                {
                    baseBlock = ackedAbs + 1;
                    retries = 0;
                    continue;
                }

                if (++retries > MaxRetries)
                {
                    Log(client + ": Zeitüberschreitung bei '" + fileName + "' (Block " + baseBlock + "), Abbruch");
                    SendError(sock, client, 0, "Zeitueberschreitung");
                    return;
                }
            }

            Log(client + ": '" + fileName + "' übertragen in " + sw.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s");
        }

        private static int ReadFully(Stream s, byte[] buf, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = s.Read(buf, offset + total, count - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }

        private enum AckResult { Ok, Timeout, Error }

        private AckResult WaitForAck(Socket sock, IPEndPoint client, int timeoutMs, Func<ushort, bool> accept)
        {
            var sw = Stopwatch.StartNew();
            var buf = new byte[1024];
            while (true)
            {
                long remaining = timeoutMs - sw.ElapsedMilliseconds;
                if (remaining <= 0) return AckResult.Timeout;
                bool readable;
                try
                {
                    readable = sock.Poll((int)Math.Min(remaining * 1000, int.MaxValue), SelectMode.SelectRead);
                }
                catch (SocketException)
                {
                    return AckResult.Timeout;
                }
                if (!readable) return AckResult.Timeout;

                EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
                int len;
                try
                {
                    len = sock.ReceiveFrom(buf, ref remote);
                }
                catch (SocketException)
                {
                    continue;
                }
                var from = (IPEndPoint)remote;
                if (!from.Equals(client))
                {
                    SendError(sock, from, 5, "Unbekannte Transfer-ID");
                    continue;
                }
                if (len < 4) continue;
                ushort op = (ushort)((buf[0] << 8) | buf[1]);
                ushort bn = (ushort)((buf[2] << 8) | buf[3]);
                if (op == OpError) return AckResult.Error;
                if (op == OpAck && accept(bn)) return AckResult.Ok;
            }
        }

        private static void SendError(Socket sock, IPEndPoint client, ushort code, string message)
        {
            if (sock == null) return;
            try
            {
                var msg = Encoding.ASCII.GetBytes(message ?? string.Empty);
                var p = new byte[5 + msg.Length];
                p[1] = (byte)OpError;
                p[2] = (byte)(code >> 8);
                p[3] = (byte)(code & 0xFF);
                Buffer.BlockCopy(msg, 0, p, 4, msg.Length);
                sock.SendTo(p, client);
            }
            catch
            {
                // ignorieren
            }
        }

        /// <summary>
        /// Löst einen angefragten Dateinamen sicher relativ zum Root auf (Groß-/Kleinschreibung egal,
        /// / und \ erlaubt, kein Verlassen des Roots). Null = nicht gefunden / unzulässig.
        /// </summary>
        public string ResolvePath(string requested)
        {
            if (string.IsNullOrWhiteSpace(requested)) return null;
            var parts = requested.Replace('\\', '/').Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return null;
            var invalid = Path.GetInvalidFileNameChars();
            string current = _root;
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (part == ".") continue;
                if (part == ".." || part.IndexOf(':') >= 0 || part.IndexOfAny(invalid) >= 0) return null;
                bool last = i == parts.Length - 1;
                string candidate = Path.Combine(current, part);
                if (last ? File.Exists(candidate) : Directory.Exists(candidate))
                {
                    current = candidate;
                    continue;
                }
                if (!Directory.Exists(current)) return null;
                IEnumerable<string> entries = last ? Directory.EnumerateFiles(current) : Directory.EnumerateDirectories(current);
                string match = entries.FirstOrDefault(p => string.Equals(Path.GetFileName(p), part, StringComparison.OrdinalIgnoreCase));
                if (match == null) return null;
                current = match;
            }
            string full = Path.GetFullPath(current);
            string rootWithSep = _root.EndsWith(Path.DirectorySeparatorChar.ToString()) ? _root : _root + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase)) return null;
            return File.Exists(full) ? full : null;
        }
    }
}
