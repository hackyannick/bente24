using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Bente24.Shared.Util
{
    public static class ProductInfo
    {
        public const string Name = "Bente24 Endpoint Manager";
        public const string ShortName = "Bente24";

        public static string Version
        {
            get { return typeof(ProductInfo).Assembly.GetName().Version.ToString(3); }
        }
    }

    public static class Hashing
    {
        public static string Sha256File(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(path))
            {
                return ToHex(sha.ComputeHash(fs));
            }
        }

        public static string Sha256String(string value)
        {
            using (var sha = SHA256.Create())
            {
                return ToHex(sha.ComputeHash(Encoding.UTF8.GetBytes(value ?? string.Empty)));
            }
        }

        public static string ToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        /// <summary>Kryptographisch zufälliges Token (URL-sicher).</summary>
        public static string NewToken(int bytes = 32)
        {
            var data = new byte[bytes];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(data);
            return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        /// <summary>Konstantzeit-Vergleich zweier Strings.</summary>
        public static bool SecureEquals(string a, string b)
        {
            if (a == null || b == null) return false;
            var x = Encoding.UTF8.GetBytes(a);
            var y = Encoding.UTF8.GetBytes(b);
            int diff = x.Length ^ y.Length;
            for (int i = 0; i < x.Length && i < y.Length; i++) diff |= x[i] ^ y[i];
            return diff == 0;
        }
    }

    public static class MacAddress
    {
        /// <summary>Normalisiert "aa-bb-cc-dd-ee-ff", "aabbccddeeff", "AA:BB:..." zu "AA:BB:CC:DD:EE:FF". Ungültig = null.</summary>
        public static string Normalize(string mac)
        {
            if (string.IsNullOrWhiteSpace(mac)) return null;
            var hex = new string(mac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
            if (hex.Length != 12) return null;
            var sb = new StringBuilder(17);
            for (int i = 0; i < 12; i += 2)
            {
                if (i > 0) sb.Append(':');
                sb.Append(hex, i, 2);
            }
            return sb.ToString();
        }
    }

    public static class Ids
    {
        public static string New()
        {
            return Guid.NewGuid().ToString("N");
        }
    }

    public static class Format
    {
        public static string Bytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int u = 0;
            while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
            return v.ToString(u == 0 ? "0" : "0.0") + " " + units[u];
        }

        public static string Local(DateTime? utc)
        {
            return utc.HasValue ? utc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm") : "";
        }

        public static string Truncate(string s, int max)
        {
            if (s == null || s.Length <= max) return s;
            return "…" + s.Substring(s.Length - max);
        }
    }
}
