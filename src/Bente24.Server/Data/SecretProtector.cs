using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Bente24.Server.Data
{
    /// <summary>
    /// Schützt Geheimnisse (BitLocker-Wiederherstellungskennwörter, ausstehende PINs) im Datenspeicher.
    /// Windows: DPAPI (LocalMachine) → "dpapi:…". Andere Plattformen (Tests unter Mono): AES-256-CBC + HMAC-SHA256
    /// mit zufälligem Schlüssel in data\secret.key → "aes:…".
    /// Geheimnisse werden niemals geloggt.
    /// </summary>
    public class SecretProtector
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Bente24.Server/Bibi-Endpoint-Protection/v1");
        private readonly string _keyFile;
        private byte[] _aesKey;
        private byte[] _macKey;
        private readonly object _sync = new object();

        public SecretProtector(string dataDir)
        {
            _keyFile = Path.Combine(dataDir, "secret.key");
        }

        private static bool IsWindows
        {
            get { return Environment.OSVersion.Platform == PlatformID.Win32NT; }
        }

        public string Protect(string plain)
        {
            if (plain == null) return null;
            var data = Encoding.UTF8.GetBytes(plain);
            if (IsWindows)
            {
                var enc = ProtectedData.Protect(data, Entropy, DataProtectionScope.LocalMachine);
                return "dpapi:" + Convert.ToBase64String(enc);
            }
            return "aes:" + Convert.ToBase64String(AesEncrypt(data));
        }

        public string Unprotect(string protectedValue)
        {
            if (string.IsNullOrEmpty(protectedValue)) return null;
            if (protectedValue.StartsWith("dpapi:", StringComparison.Ordinal))
            {
                var data = Convert.FromBase64String(protectedValue.Substring(6));
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(data, Entropy, DataProtectionScope.LocalMachine));
            }
            if (protectedValue.StartsWith("aes:", StringComparison.Ordinal))
                return Encoding.UTF8.GetString(AesDecrypt(Convert.FromBase64String(protectedValue.Substring(4))));
            throw new CryptographicException("Unbekanntes Format eines geschützten Werts.");
        }

        // ---------------- AES-Fallback ----------------

        private void EnsureKeys()
        {
            lock (_sync)
            {
                if (_aesKey != null) return;
                byte[] material;
                if (File.Exists(_keyFile))
                {
                    material = Convert.FromBase64String(File.ReadAllText(_keyFile).Trim());
                }
                else
                {
                    material = new byte[64];
                    using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(material);
                    File.WriteAllText(_keyFile, Convert.ToBase64String(material));
                }
                if (material.Length != 64) throw new CryptographicException("secret.key ist ungültig.");
                _aesKey = new byte[32];
                _macKey = new byte[32];
                Buffer.BlockCopy(material, 0, _aesKey, 0, 32);
                Buffer.BlockCopy(material, 32, _macKey, 0, 32);
            }
        }

        private byte[] AesEncrypt(byte[] plain)
        {
            EnsureKeys();
            using (var aes = Aes.Create())
            {
                aes.Key = _aesKey;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                aes.GenerateIV();
                byte[] cipher;
                using (var enc = aes.CreateEncryptor()) cipher = enc.TransformFinalBlock(plain, 0, plain.Length);
                var body = new byte[16 + cipher.Length];
                Buffer.BlockCopy(aes.IV, 0, body, 0, 16);
                Buffer.BlockCopy(cipher, 0, body, 16, cipher.Length);
                byte[] mac;
                using (var h = new HMACSHA256(_macKey)) mac = h.ComputeHash(body);
                var result = new byte[body.Length + 32];
                Buffer.BlockCopy(body, 0, result, 0, body.Length);
                Buffer.BlockCopy(mac, 0, result, body.Length, 32);
                return result;
            }
        }

        private byte[] AesDecrypt(byte[] data)
        {
            EnsureKeys();
            if (data.Length < 16 + 16 + 32) throw new CryptographicException("Geschützter Wert zu kurz.");
            int bodyLen = data.Length - 32;
            byte[] mac;
            using (var h = new HMACSHA256(_macKey)) mac = h.ComputeHash(data, 0, bodyLen);
            int diff = 0;
            for (int i = 0; i < 32; i++) diff |= mac[i] ^ data[bodyLen + i];
            if (diff != 0) throw new CryptographicException("Geschützter Wert wurde verändert.");
            using (var aes = Aes.Create())
            {
                aes.Key = _aesKey;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                var iv = new byte[16];
                Buffer.BlockCopy(data, 0, iv, 0, 16);
                aes.IV = iv;
                using (var dec = aes.CreateDecryptor()) return dec.TransformFinalBlock(data, 16, bodyLen - 16);
            }
        }
    }

    /// <summary>Gesicherter Wiederherstellungsschlüssel (nur serverseitig, Kennwort geschützt).</summary>
    public class RecoveryKeyRecord
    {
        public string Id { get; set; }
        public string DeviceId { get; set; }
        /// <summary>Gerätename zum Zeitpunkt der Sicherung (bleibt nach dem Löschen des Geräts erhalten).</summary>
        public string DeviceName { get; set; }
        public string MountPoint { get; set; }
        public string VolumeId { get; set; }
        /// <summary>Normalisiert: {XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX} in Großbuchstaben.</summary>
        public string KeyId { get; set; }
        public string ProtectedPassword { get; set; }
        public DateTime CreatedUtc { get; set; }
        public DateTime? RetiredUtc { get; set; }
        public DateTime? LastViewedUtc { get; set; }
        public string LastViewedBy { get; set; }
    }

    /// <summary>Offene Verschlüsselungsbefehle je Gerät (nur serverseitig).</summary>
    public class EncryptionCommandState
    {
        public string PendingPinProtected { get; set; }
        public string PinRequestId { get; set; }
        public string PinRequestedBy { get; set; }
        public DateTime? PinRequestedUtc { get; set; }
        public string RotateRequestId { get; set; }
        public string RotateRequestedBy { get; set; }
        public string SuspendRequestId { get; set; }
        public string SuspendRequestedBy { get; set; }

        public bool IsEmpty
        {
            get { return PinRequestId == null && RotateRequestId == null && SuspendRequestId == null; }
        }
    }
}
