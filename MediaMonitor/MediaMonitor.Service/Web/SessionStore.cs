using System;
using System.Collections.Concurrent;

namespace MediaMonitor.Service.Web
{
    public static class SessionStore
    {
        private static readonly ConcurrentDictionary<string, DateTime> _sessions = new();

        public static string Create(int minutes)
        {
            string token = Guid.NewGuid().ToString("N");
            _sessions[token] = DateTime.UtcNow.AddMinutes(minutes);
            return token;
        }

        public static bool IsValid(string? token)
        {
            if (string.IsNullOrWhiteSpace(token)) return false;
            if (!_sessions.TryGetValue(token, out var expires)) return false;

            if (expires < DateTime.UtcNow)
            {
                _sessions.TryRemove(token, out _);
                return false;
            }

            // Session glissante : la lecture d'un épisode en HLS dure souvent plus
            // que les 15 minutes d'origine (les requêtes de segments passent par
            // la même session) — chaque requête valide la prolonge d'autant.
            _sessions[token] = DateTime.UtcNow.AddMinutes(15);
            return true;
        }

        public static void Invalidate(string? token)
        {
            if (!string.IsNullOrWhiteSpace(token))
                _sessions.TryRemove(token, out _);
        }
    }
}