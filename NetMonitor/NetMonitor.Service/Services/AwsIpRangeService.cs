using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace NetMonitor.Service.Services
{
    /// <summary>
    /// Télécharge et maintient en cache la liste officielle des plages IP d'Amazon
    /// Web Services, publiée par Amazon.
    ///
    /// Elle sert à lever un faux positif : les plages « qui ressemblent à Microsoft »
    /// incluent 52.0.0.0/8, où Amazon possède aussi des adresses. Sans cette liste,
    /// une connexion vers EC2 était marquée « à vérifier » alors qu'elle n'a rien
    /// d'anormal.
    /// </summary>
    public class AwsIpRangeService
    {
        private static readonly string CacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "MCEMonitor", "NetMonitor");

        private static readonly string CacheFile = Path.Combine(CacheDir, "aws-ip-ranges.json");

        private const string DefaultUrl = "https://ip-ranges.amazonaws.com/ip-ranges.json";

        private readonly object _lock = new();
        private List<IpCidr> _ranges = new();
        private DateTime _lastUpdate = DateTime.MinValue;
        private bool _isLoaded = false;

        private readonly bool _enabled;
        private readonly int _refreshHours;
        private readonly string _url;
        private Timer? _timer;
        private readonly SemaphoreSlim _downloadLock = new(1, 1);

        public bool IsEnabled => _enabled;
        public bool IsLoaded { get { lock (_lock) return _isLoaded; } }
        public DateTime LastUpdate { get { lock (_lock) return _lastUpdate; } }
        public int RangeCount { get { lock (_lock) return _ranges.Count; } }

        public AwsIpRangeService(bool enabled, int refreshHours, string? url = null)
        {
            _enabled = enabled;
            _refreshHours = Math.Max(1, refreshHours);
            _url = string.IsNullOrWhiteSpace(url) ? DefaultUrl : url.Trim();
        }

        /// <summary>Adresse réellement interrogée.</summary>
        public string Url => _url;

        public void Start()
        {
            if (!_enabled)
            {
                CoreLog.Info("AwsIpRange : désactivé");
                return;
            }

            TryLoadFromCache();

            _ = Task.Run(async () =>
            {
                await Task.Delay(5000);
                await DownloadAndParseAsync();
            });

            _timer = new Timer(async _ => await DownloadAndParseAsync(),
                              null,
                              TimeSpan.FromHours(_refreshHours),
                              TimeSpan.FromHours(_refreshHours));

            CoreLog.Info($"AwsIpRange : démarré (refresh toutes les {_refreshHours}h)");
        }

        public void Stop()
        {
            _timer?.Dispose();
            _timer = null;
        }

        /// <summary>L'IP appartient-elle à une plage Amazon ?</summary>
        public bool IsAwsIp(string ip)
        {
            if (!IPAddress.TryParse(ip, out var addr)) return false;

            lock (_lock)
            {
                if (_ranges.Count == 0) return false;

                foreach (var r in _ranges)
                    if (r.Contains(addr)) return true;

                return false;
            }
        }

        private void TryLoadFromCache()
        {
            try
            {
                if (!File.Exists(CacheFile)) return;

                string json = File.ReadAllText(CacheFile);
                var ranges = ParseJson(json);
                var lastUpdate = File.GetLastWriteTimeUtc(CacheFile);

                lock (_lock) { _ranges = ranges; _lastUpdate = lastUpdate; _isLoaded = true; }

                CoreLog.Info($"[AWS-IP] Cache chargé : {ranges.Count} plages " +
                             $"(maj {lastUpdate.ToLocalTime():dd/MM HH:mm})");
            }
            catch (Exception ex) { CoreLog.Warn($"[AWS-IP] Chargement cache : {ex.Message}"); }
        }

        private async Task DownloadAndParseAsync()
        {
            if (!await _downloadLock.WaitAsync(0)) return;

            try
            {
                CoreLog.Info("[AWS-IP] Téléchargement de la liste officielle Amazon...");

                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
                string json = await http.GetStringAsync(_url);

                var ranges = ParseJson(json);
                if (ranges.Count < 1000)
                {
                    CoreLog.Warn($"[AWS-IP] Parsing suspect : {ranges.Count} plages (attendu >5000)");
                    return;
                }

                Directory.CreateDirectory(CacheDir);
                await File.WriteAllTextAsync(CacheFile, json);

                lock (_lock) { _ranges = ranges; _lastUpdate = DateTime.UtcNow; _isLoaded = true; }

                CoreLog.Info($"[AWS-IP] ✓ Téléchargement OK : {ranges.Count} plages");
            }
            catch (Exception ex) { CoreLog.Warn($"[AWS-IP] Échec téléchargement : {ex.Message}"); }
            finally { _downloadLock.Release(); }
        }

        private static List<IpCidr> ParseJson(string json)
        {
            var result = new List<IpCidr>();

            using var doc = JsonDocument.Parse(json);

            // IPv4 : « prefixes » → ip_prefix
            if (doc.RootElement.TryGetProperty("prefixes", out var v4) && v4.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in v4.EnumerateArray())
                {
                    if (!p.TryGetProperty("ip_prefix", out var ipProp)) continue;
                    string? cidr = ipProp.GetString();
                    if (!string.IsNullOrWhiteSpace(cidr) && TryParseCidr(cidr, out var parsed))
                        result.Add(parsed);
                }
            }

            // IPv6 : « ipv6_prefixes » → ipv6_prefix
            if (doc.RootElement.TryGetProperty("ipv6_prefixes", out var v6) && v6.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in v6.EnumerateArray())
                {
                    if (!p.TryGetProperty("ipv6_prefix", out var ipProp)) continue;
                    string? cidr = ipProp.GetString();
                    if (!string.IsNullOrWhiteSpace(cidr) && TryParseCidr(cidr, out var parsed))
                        result.Add(parsed);
                }
            }

            return result;
        }

        private static bool TryParseCidr(string cidr, out IpCidr result)
        {
            result = default;

            var parts = cidr.Split('/');
            if (parts.Length != 2) return false;
            if (!IPAddress.TryParse(parts[0], out var net)) return false;
            if (!int.TryParse(parts[1], out int prefix)) return false;

            var bytes = net.GetAddressBytes();
            if (prefix < 0 || prefix > bytes.Length * 8) return false;

            result = new IpCidr(bytes, prefix);
            return true;
        }

        private readonly struct IpCidr
        {
            public readonly byte[] Network;
            public readonly int PrefixLength;

            public IpCidr(byte[] network, int prefix)
            {
                Network = network;
                PrefixLength = prefix;
            }

            public bool Contains(IPAddress addr)
            {
                var bytes = addr.GetAddressBytes();
                if (bytes.Length != Network.Length) return false;

                int fullBytes = PrefixLength / 8;
                int remBits = PrefixLength % 8;

                for (int i = 0; i < fullBytes; i++)
                    if (bytes[i] != Network[i]) return false;

                if (remBits > 0)
                {
                    int mask = 0xFF << (8 - remBits);
                    if ((bytes[fullBytes] & mask) != (Network[fullBytes] & mask)) return false;
                }
                return true;
            }
        }
    }
}
