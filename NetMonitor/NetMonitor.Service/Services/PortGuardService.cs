using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace NetMonitor.Service.Services
{
    /// <summary>
    /// Protection des ports : le pare-feu Windows ferme au monde extérieur les ports
    /// listés dans NetMonitor.config, sauf pour les IP autorisées (le réseau local,
    /// toujours, plus les domaines ou IP de la table). Les domaines sont résolus
    /// toutes les 60 s ; si la résolution échoue, la dernière IP connue est gardée
    /// 15 min au lieu de tout fermer d'un coup.
    /// </summary>
    public sealed class PortGuardService : IDisposable
    {
        private static readonly TimeSpan Intervalle = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan Grace      = TimeSpan.FromMinutes(15);

        // Plages locales toujours autorisées (jamais bloquées).
        private static readonly (uint Debut, uint Fin)[] PlagesLocales =
        {
            (0x7F000000u, 0x7FFFFFFFu),   // 127.0.0.0/8
            (0x0A000000u, 0x0AFFFFFFu),   // 10.0.0.0/8
            (0xAC100000u, 0xAC1FFFFFu),   // 172.16.0.0/12
            (0xC0A80000u, 0xC0A8FFFFu),   // 192.168.0.0/16
            (0xA9FE0000u, 0xA9FEFFFFu),   // 169.254.0.0/16
        };

        private readonly NetMonitorSettings _settings;
        private Timer? _minuteur;
        private int _enCours;
        private bool _premier = true;
        private bool _disposed;

        // Dernière résolution réussie de chaque hôte : plages IPv4 + heure.
        // Concurrent : lu aussi par la capture (HoteAutorise) pendant les mises à jour.
        private readonly ConcurrentDictionary<string, (List<(uint Debut, uint Fin)> Plages, DateTime Quand)> _resolutions =
            new(StringComparer.OrdinalIgnoreCase);

        // RemoteIP actuellement appliqué au pare-feu, par port.
        private readonly Dictionary<int, string> _appliques = new();

        public PortGuardService(NetMonitorSettings settings)
        {
            _settings = settings;
        }

        public void Start()
        {
            // Les règles laissées par la course précédente sont retirées au premier
            // passage (dans le minuteur, pour ne pas bloquer le démarrage du service),
            // puis redeviennent celles de la table.
            _minuteur = new Timer(_ => Executer(), null, TimeSpan.Zero, Intervalle);
        }

        /// <summary>Réapplique à chaud (après ReloadConfig ou depuis l'interface).</summary>
        public void Appliquer() => Executer();

        /// <summary>
        /// Ce port figure-t-il dans la table de protection, et par quel hôte cette
        /// IP source est-elle autorisée ? Retourne null si le port n'est pas protégé ;
        /// une chaîne vide si le port l'est mais que l'hôte n'est pas (encore)
        /// identifié — sans DNS ici, seulement la dernière résolution connue.
        /// </summary>
        public string? HoteAutorise(int port, string? ipSource)
        {
            var regles = _settings.PortGuardRules;
            if (regles == null || regles.Count == 0) return null;

            List<string>? hotes = null;
            foreach (var r in regles)
            {
                if (r.Port != port) continue;
                string h = NormaliserHote(r.Hote);
                if (h.Length == 0) continue;
                (hotes ??= new List<string>()).Add(h);
            }
            if (hotes == null) return null;

            if (string.IsNullOrWhiteSpace(ipSource)
                || !IPAddress.TryParse(ipSource, out var ip)
                || ip.AddressFamily != AddressFamily.InterNetwork)
                return "";

            uint v = EnUint(ip);

            foreach (var (debut, fin) in PlagesLocales)
                if (v >= debut && v <= fin) return "réseau local";

            foreach (var hote in hotes)
                foreach (var (debut, fin) in PlagesSansDns(hote))
                    if (v >= debut && v <= fin) return hote;

            return "";
        }

        /// <summary>Plages d'un hôte sans appel DNS : IP fixe, CIDR, ou dernière
        /// résolution en cache. Utilisé depuis le flux des paquets, où un appel DNS
        /// bloquant n'a rien à faire.</summary>
        private List<(uint Debut, uint Fin)> PlagesSansDns(string hote)
        {
            if (IPAddress.TryParse(hote, out var ip))
            {
                if (ip.AddressFamily != AddressFamily.InterNetwork) return new();
                uint v = EnUint(ip);
                return new() { (v, v) };
            }

            if (hote.Contains('/'))
            {
                var plage = PlageCidr(hote);
                return plage.HasValue ? new() { plage.Value } : new();
            }

            return _resolutions.TryGetValue(hote, out var res) ? res.Plages : new();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _minuteur?.Dispose(); } catch { }
            _minuteur = null;
        }

        private void Executer()
        {
            if (_disposed) return;
            if (Interlocked.Exchange(ref _enCours, 1) == 1) return;

            try
            {
                if (_premier)
                {
                    _premier = false;
                    FirewallHelper.DeleteAllPortGuardRules();
                }

                AppliquerRegles();
            }
            catch (Exception ex)
            {
                CoreLog.Warn("[PORTGUARD] " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _enCours, 0);
            }
        }

        private void AppliquerRegles()
        {
            var regles = _settings.PortGuardRules ?? new List<PortGuardRule>();

            // Regroupe par port : la règle pare-feu est unique par port, tous les
            // domaines/IP d'un même port partagent la même autorisation.
            var parPort = new Dictionary<int, List<string>>();
            foreach (var r in regles)
            {
                string h = NormaliserHote(r.Hote);
                if (r.Port < 1 || r.Port > 65535 || h.Length == 0) continue;
                if (!parPort.TryGetValue(r.Port, out var liste))
                    parPort[r.Port] = liste = new List<string>();
                liste.Add(h);
            }

            // Ports retirés de la table : la règle saute, le port est rouvert.
            foreach (int port in _appliques.Keys.Where(p => !parPort.ContainsKey(p)).ToList())
            {
                if (FirewallHelper.DeletePortGuardRule(port))
                {
                    _appliques.Remove(port);
                    CoreLog.Info($"[PORTGUARD] Port {port} rouvert (plus dans la table)");
                }
            }

            foreach (var kv in parPort)
            {
                int port = kv.Key;
                string remoteIp = ConstruireRemoteIp(kv.Value);

                if (remoteIp.Length == 0)
                {
                    // Tout l'IPv4 est autorisé : plus rien à bloquer, on rouvre le port.
                    if (_appliques.Remove(port)) FirewallHelper.DeletePortGuardRule(port);
                    continue;
                }

                if (_appliques.TryGetValue(port, out var deja) && deja == remoteIp)
                    continue;

                // « set » d'abord quand la règle existe déjà (mise à jour sur place, pas
                // de trou où le port serait rouvert) ; sinon on la crée directement —
                // évite un avertissement netsh « exit=1 » à chaque nouveau port.
                bool ok = (_appliques.ContainsKey(port) && FirewallHelper.SetPortGuardRule(port, remoteIp))
                       || FirewallHelper.AddPortGuardRule(port, remoteIp);

                if (ok)
                {
                    _appliques[port] = remoteIp;
                    CoreLog.Info($"[PORTGUARD] Port {port} protégé (autorisés : {string.Join(", ", kv.Value)})");
                }
                else
                {
                    CoreLog.Warn($"[PORTGUARD] Port {port} : échec de la règle pare-feu");
                }
            }
        }

        private string ConstruireRemoteIp(List<string> hotes)
        {
            var autorises = new List<(uint Debut, uint Fin)>(PlagesLocales);

            foreach (var hote in hotes)
                autorises.AddRange(Resoudre(hote));

            var fusion     = Fusionner(autorises);
            var complement = Completer(fusion);

            return complement.Count == 0
                ? ""
                : string.Join(",", complement.Select(FormatIntervalle));
        }

        /// <summary>Plages IPv4 d'un hôte : IP fixe, CIDR, ou nom résolu par DNS.
        /// Si la résolution échoue, la dernière connue est gardée 15 min ; passé
        /// ce délai, l'hôte n'autorise plus rien (le port se referme).</summary>
        private List<(uint Debut, uint Fin)> Resoudre(string hote)
        {
            // IP fixe ou plage CIDR : pas de DNS.
            if (IPAddress.TryParse(hote, out var ip))
            {
                if (ip.AddressFamily != AddressFamily.InterNetwork) return new();
                uint v = EnUint(ip);
                return new() { (v, v) };
            }

            if (hote.Contains('/'))
            {
                var plage = PlageCidr(hote);
                return plage.HasValue ? new() { plage.Value } : new();
            }

            List<(uint Debut, uint Fin)>? dernieres = null;
            DateTime quand = DateTime.MinValue;

            if (_resolutions.TryGetValue(hote, out var precedent))
            {
                dernieres = precedent.Plages;
                quand = precedent.Quand;
            }

            try
            {
                var adresses = Dns.GetHostAddresses(hote)
                    .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                    .Select(EnUint)
                    .Distinct()
                    .Select(v => (v, v))
                    .ToList();

                if (adresses.Count > 0)
                {
                    _resolutions[hote] = (adresses, DateTime.UtcNow);
                    return adresses;
                }
            }
            catch (Exception ex)
            {
                CoreLog.Debug($"[PORTGUARD] Résolution de « {hote} » échouée : {ex.Message}");
            }

            // Échec : on garde la dernière IP connue pendant le temps de grâce.
            if (dernieres != null && dernieres.Count > 0 && DateTime.UtcNow - quand <= Grace)
                return dernieres;

            return new();
        }

        /// <summary>
        /// Nettoie la saisie d'un hôte : retire un éventuel schéma (http://, https://),
        /// un chemin, une query, un « :port » final et un point terminal.
        /// « https://maison.ddns.net:8443/x?y » devient « maison.ddns.net ».
        /// Une plage CIDR (203.0.113.0/24) est conservée telle quelle.
        /// </summary>
        public static string NormaliserHote(string? hote)
        {
            string s = (hote ?? "").Trim();
            if (s.Length == 0) return "";

            int sep = s.IndexOf("://", StringComparison.Ordinal);
            if (sep >= 0) s = s[(sep + 3)..];

            // CIDR (203.0.113.0/24) : le slash appartient à la plage, on ne coupe pas.
            int slash = s.IndexOf('/');
            if (slash > 0
                && IPAddress.TryParse(s[..slash], out var ipAvantSlash)
                && ipAvantSlash.AddressFamily == AddressFamily.InterNetwork
                && int.TryParse(s[(slash + 1)..], out int prefixe) && prefixe >= 0 && prefixe <= 32)
                return s;

            // Chemin, query ou fragment : ne fait pas partie du nom d'hôte.
            int coupe = s.IndexOfAny(new[] { '/', '?', '#' });
            if (coupe >= 0) s = s[..coupe];

            // « :port » final (pas d'IPv6 ici : on ne traite que l'IPv4).
            int deuxPoints = s.LastIndexOf(':');
            if (deuxPoints > 0 && s.IndexOf(':') == deuxPoints
                && int.TryParse(s[(deuxPoints + 1)..], out _))
                s = s[..deuxPoints];

            return s.Trim().TrimEnd('.');
        }

        private static (uint Debut, uint Fin)? PlageCidr(string cidr)
        {
            int sep = cidr.IndexOf('/');
            if (sep <= 0) return null;

            if (!IPAddress.TryParse(cidr[..sep].Trim(), out var ip) ||
                ip.AddressFamily != AddressFamily.InterNetwork) return null;

            if (!int.TryParse(cidr[(sep + 1)..].Trim(), out int prefix) || prefix < 0 || prefix > 32) return null;

            uint valeur = EnUint(ip);
            uint masque = prefix == 0 ? 0u : 0xFFFFFFFFu << (32 - prefix);
            uint debut  = valeur & masque;
            uint fin    = debut | ~masque;
            return (debut, fin);
        }

        private static uint EnUint(IPAddress ip)
        {
            var b = ip.GetAddressBytes();
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        private static string EnIp(uint v)
            => $"{(v >> 24) & 0xFF}.{(v >> 16) & 0xFF}.{(v >> 8) & 0xFF}.{v & 0xFF}";

        private static string FormatIntervalle((uint Debut, uint Fin) p)
            => p.Debut == p.Fin ? EnIp(p.Debut) : $"{EnIp(p.Debut)}-{EnIp(p.Fin)}";

        private static List<(uint Debut, uint Fin)> Fusionner(List<(uint Debut, uint Fin)> plages)
        {
            var triees = plages.OrderBy(p => p.Debut).ThenBy(p => p.Fin).ToList();
            var res = new List<(uint Debut, uint Fin)>();

            foreach (var p in triees)
            {
                if (res.Count == 0) { res.Add(p); continue; }

                var dernier = res[^1];
                bool jointif = p.Debut <= dernier.Fin
                            || (dernier.Fin != uint.MaxValue && p.Debut == dernier.Fin + 1);

                if (jointif)
                    res[^1] = (dernier.Debut, Math.Max(dernier.Fin, p.Fin));
                else
                    res.Add(p);
            }

            return res;
        }

        private static List<(uint Debut, uint Fin)> Completer(List<(uint Debut, uint Fin)> plages)
        {
            var res = new List<(uint Debut, uint Fin)>();
            uint curseur = 0;
            bool fini = false;

            foreach (var p in plages)
            {
                if (p.Debut > curseur)
                    res.Add((curseur, p.Debut - 1));

                if (p.Fin == uint.MaxValue) { fini = true; break; }

                uint apres = p.Fin + 1;
                if (apres > curseur) curseur = apres;
            }

            if (!fini) res.Add((curseur, uint.MaxValue));
            return res;
        }
    }
}
