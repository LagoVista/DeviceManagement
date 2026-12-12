using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace LagoVista.IoT.DeviceManagement.Rest.Controllers
{
    // Server-held challenges; an opaque cookie is only a lookup key. A restart or
    // different server replica fails closed. Use shared atomic state before non-sticky
    // multi-replica commissioning.
    public sealed class DeviceOwnerSmsChallenges
    {
        public static DeviceOwnerSmsChallenges Shared { get; } = new DeviceOwnerSmsChallenges(TimeProvider.System);
        public const string CookieName = "__Host-device-owner-sms";
        private readonly TimeProvider _clock;
        private readonly object _gate = new();
        private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
        private readonly Dictionary<string, Challenge> _entries = new();
        private readonly Dictionary<string, DateTimeOffset> _cooldowns = new();
        private sealed class Challenge
        {
            internal DeviceOwnerSession Session;
            internal string Phone;
            internal byte[] Proof;
            internal DateTimeOffset Expires;
            internal int Attempts = 5;
        }

        public DeviceOwnerSmsChallenges(TimeProvider clock) => _clock = clock;

        public static string NormalizePhone(string phone)
        {
            var value = phone.CleanPhoneNumber();
            var digits = value.StartsWith("+") ? value.Substring(1) : value;
            return digits.Length >= 7 && digits.Length <= 15 && digits.All(c => c >= '0' && c <= '9') ? value : null;
        }

        public bool TryIssue(DeviceOwnerSession session, string phone, out string token, out string code)
        {
            token = code = null;
            phone = NormalizePhone(phone);
            if (session == null || phone == null) return false;
            lock (_gate)
            {
                var now = _clock.GetUtcNow();
                foreach (var key in _entries.Where(x => x.Value.Expires <= now).Select(x => x.Key).ToArray()) _entries.Remove(key);
                foreach (var key in _cooldowns.Where(x => x.Value <= now).Select(x => x.Key).ToArray()) _cooldowns.Remove(key);
                var deviceKey = $"device:{session.OrganizationId}:{session.RepositoryId}:{session.DeviceId}";
                var phoneKey = "phone:" + phone;
                if (_entries.Count >= 10000 || _cooldowns.Count >= 20000 ||
                    _cooldowns.ContainsKey(deviceKey) || _cooldowns.ContainsKey(phoneKey)) return false;
                foreach (var key in _entries.Where(x => x.Value.Session == session).Select(x => x.Key).ToArray()) _entries.Remove(key);
                token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                code = RandomNumberGenerator.GetInt32(0, 1000000).ToString("D6", CultureInfo.InvariantCulture);
                _entries[token] = new Challenge { Session = session, Phone = phone, Proof = Proof(token, code), Expires = now.AddMinutes(5) };
                _cooldowns[deviceKey] = _cooldowns[phoneKey] = now.AddSeconds(30);
                return true;
            }
        }

        private byte[] Proof(string token, string code) => HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(token + ":" + code));

        public bool TryConsume(string token, DeviceOwnerSession session, string phone, string code)
        {
            if (token == null || session == null) return false;
            phone = NormalizePhone(phone);
            lock (_gate)
            {
                if (!_entries.TryGetValue(token, out var challenge)) return false;
                if (challenge.Expires <= _clock.GetUtcNow()) { _entries.Remove(token); return false; }
                if (challenge.Session != session || challenge.Phone != phone) return false;
                if (code == null || code.Length != 6 || !CryptographicOperations.FixedTimeEquals(challenge.Proof, Proof(token, code)))
                {
                    if (--challenge.Attempts <= 0) _entries.Remove(token);
                    return false;
                }
                _entries.Remove(token);
                return true;
            }
        }

        public void Cancel(string token)
        {
            if (token == null) return;
            lock (_gate) _entries.Remove(token);
        }
    }
}
