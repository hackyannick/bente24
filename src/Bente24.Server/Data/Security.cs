using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Security.Cryptography;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.Server.Data
{
    /// <summary>PBKDF2-Passwort-Hashes im Format "pbkdf2$iterationen$salt$hash" (Base64).</summary>
    public static class PasswordHasher
    {
        private const int Iterations = 100000;
        private const int SaltSize = 16;
        private const int HashSize = 32;

        public static string Hash(string password)
        {
            var salt = new byte[SaltSize];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(salt);
            var hash = Derive(password, salt, Iterations);
            return "pbkdf2$" + Iterations + "$" + Convert.ToBase64String(salt) + "$" + Convert.ToBase64String(hash);
        }

        public static bool Verify(string password, string stored)
        {
            if (string.IsNullOrEmpty(stored) || password == null) return false;
            var parts = stored.Split('$');
            if (parts.Length != 4 || parts[0] != "pbkdf2") return false;
            int iterations;
            if (!int.TryParse(parts[1], out iterations)) return false;
            try
            {
                var salt = Convert.FromBase64String(parts[2]);
                var expected = Convert.FromBase64String(parts[3]);
                var actual = Derive(password, salt, iterations);
                int diff = expected.Length ^ actual.Length;
                for (int i = 0; i < expected.Length && i < actual.Length; i++) diff |= expected[i] ^ actual[i];
                return diff == 0;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private static byte[] Derive(string password, byte[] salt, int iterations)
        {
            using (var kdf = new Rfc2898DeriveBytes(password, salt, iterations, HashAlgorithmName.SHA256))
                return kdf.GetBytes(HashSize);
        }

        /// <summary>Gut lesbares Zufallspasswort (ohne verwechselbare Zeichen).</summary>
        public static string RandomPassword(int length = 16)
        {
            const string chars = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
            var data = new byte[length];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(data);
            return new string(data.Select(b => chars[b % chars.Length]).ToArray());
        }
    }

    public class Session
    {
        public string Token { get; set; }
        public string UserName { get; set; }
        public DateTime ExpiresUtc { get; set; }
    }

    /// <summary>Login-Sitzungen (im Speicher, 12 h gleitend).</summary>
    public class SessionManager
    {
        public static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);
        private readonly ConcurrentDictionary<string, Session> _sessions = new ConcurrentDictionary<string, Session>();

        public Session Create(PortalUser user)
        {
            Cleanup();
            var s = new Session
            {
                Token = Hashing.NewToken(32),
                UserName = user.UserName,
                ExpiresUtc = DateTime.UtcNow.Add(Lifetime)
            };
            _sessions[s.Token] = s;
            return s;
        }

        /// <summary>Gibt die Sitzung zurück und verlängert sie, oder null.</summary>
        public Session Validate(string token)
        {
            if (string.IsNullOrEmpty(token)) return null;
            Session s;
            if (!_sessions.TryGetValue(token, out s)) return null;
            if (s.ExpiresUtc < DateTime.UtcNow)
            {
                _sessions.TryRemove(token, out s);
                return null;
            }
            s.ExpiresUtc = DateTime.UtcNow.Add(Lifetime);
            return s;
        }

        public void Remove(string token)
        {
            Session s;
            if (token != null) _sessions.TryRemove(token, out s);
        }

        public void RemoveUser(string userName, string exceptToken = null)
        {
            foreach (var kv in _sessions.ToArray())
            {
                if (string.Equals(kv.Value.UserName, userName, StringComparison.OrdinalIgnoreCase) && kv.Key != exceptToken)
                {
                    Session s;
                    _sessions.TryRemove(kv.Key, out s);
                }
            }
        }

        private void Cleanup()
        {
            var now = DateTime.UtcNow;
            foreach (var kv in _sessions.ToArray())
            {
                if (kv.Value.ExpiresUtc < now)
                {
                    Session s;
                    _sessions.TryRemove(kv.Key, out s);
                }
            }
        }
    }
}
