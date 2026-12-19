using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NetMonitor.Service.Models;

namespace NetMonitor.Service.Services;

/// <summary>
/// Le réseau (système autonome) d'une adresse et ses voisins de routage, pour
/// l'arbre de la fiche d'IP.
///
/// RIPE Stat (API publique, sans clé) fournit tout :
///   - prefix-overview — l'AS et le préfixe annoncé pour une IP ;
///   - asn-neighbours  — les voisins d'un AS : left = amonts (transit),
///     right = avals (clients), uncertain = pairs ;
///   - as-overview     — le nom officiel d'un AS.
///
/// Les noms des voisins viennent de PeeringDB, en un seul appel groupé
/// (asn__in=…) : RIPE Stat ne sait nommer que l'AS qu'on lui demande.
///
/// L'arbre reprend les amonts des principaux amonts (« upstreams of
/// upstreams ») : asn-neighbours est rejoué pour eux. Tout est mis en cache —
/// la topologie bouge lentement — et un échec réseau retourne null sans rien
/// cacher, comme GeoIpService.
/// </summary>
public sealed class AsnInfoService : IDisposable
{
    private const string RipeStat  = "https://stat.ripe.net/data/";
    private const string PeeringDb = "https://www.peeringdb.com/api/net";

    private static readonly TimeSpan CacheTtlAs = TimeSpan.FromHours(6);
    private static readonly TimeSpan CacheTtlIp = TimeSpan.FromHours(24);

    private const int MaxAmonts      = 200; // tout est gardé : la fiche PDF les nomme tous
    private const int MaxAvals       = 200;
    private const int MaxPairs       = 5;   // pairs retenus (le compte, lui, vient de RIPE)
    private const int NbAmontsDetail = 3;   // amonts dont on déplie les propres amonts
    private const int MaxSousAmonts  = 4;

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private readonly SemaphoreSlim _throttle = new(2, 2);

    private readonly ConcurrentDictionary<int, AsInfo> _cacheAs = new();
    private readonly ConcurrentDictionary<string, EntreeIp> _cacheIp = new();
    private readonly ConcurrentDictionary<string, byte> _enCours = new();

    private readonly record struct EntreeIp(int Asn, string Prefixe, DateTime Quand);

    private volatile bool _disposed;

    public AsnInfoService()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("MCEMonitor/3.7");
    }

    /// <summary>Nombre d'AS en cache (mémoire) — pour le diagnostic.</summary>
    public int CacheAsCount => _cacheAs.Count;

    /// <summary>L'AS d'une IP s'il est en cache et encore frais, sinon null.</summary>
    public AsInfo? TryGetCached(string ip)
    {
        if (string.IsNullOrWhiteSpace(ip)) return null;
        if (!_cacheIp.TryGetValue(ip, out var e)) return null;
        if (e.Asn == 0 || DateTime.UtcNow - e.Quand > CacheTtlIp) return null;
        if (!_cacheAs.TryGetValue(e.Asn, out var info)) return null;
        if (DateTime.UtcNow - info.ResoluLe > CacheTtlAs) return null;
        return AvecPrefixe(info, e.Prefixe);
    }

    /// <summary>Lance la résolution sans attendre, si l'IP n'est pas déjà en cache.</summary>
    public void ResolveInBackground(string ip)
    {
        if (_disposed || string.IsNullOrWhiteSpace(ip)) return;
        if (TryGetCached(ip) != null) return;
        if (!_enCours.TryAdd(ip, 0)) return;

        _ = Task.Run(async () =>
        {
            try { await ResolveAsync(ip); }
            finally { _enCours.TryRemove(ip, out _); }
        });
    }

    /// <summary>
    /// L'AS de l'IP et son arbre de voisins. Retourne null si l'IP est locale,
    /// sans AS annoncé, ou si RIPE Stat ne répond pas (rien n'est alors caché).
    /// </summary>
    public async Task<AsInfo?> ResolveAsync(string ip)
    {
        if (_disposed || string.IsNullOrWhiteSpace(ip)) return null;
        if (!IPAddress.TryParse(ip, out var addr)) return null;
        if (EstLocale(addr)) return null;
        ip = addr.ToString();

        if (TryGetCached(ip) is AsInfo frais) return frais;

        await _throttle.WaitAsync();
        try
        {
            if (_disposed) return null;
            if (TryGetCached(ip) is AsInfo deja) return deja;

            // 1) IP → ASN + préfixe (cache 24 h)
            int asn;
            string prefixe;
            string nomRipe;

            if (_cacheIp.TryGetValue(ip, out var e) && DateTime.UtcNow - e.Quand < CacheTtlIp)
            {
                asn     = e.Asn;
                prefixe = e.Prefixe;
                nomRipe = "";
            }
            else
            {
                var r = await FetchAsDeIpAsync(ip);
                if (r == null) return null;          // échec réseau : rien de caché
                asn     = r.Value.Asn;
                nomRipe = r.Value.Nom;
                prefixe = r.Value.Prefixe;

                // Pas d'AS trouvé : on ne cache pas. RIPE Stat a déjà servi un
                // instantané vide (announced=false, asns=[]) pendant quelques heures,
                // et une IP vue ainsi serait restée « sans AS » pendant 24 h.
                if (asn == 0) return null;

                _cacheIp[ip] = new EntreeIp(asn, prefixe, DateTime.UtcNow);
            }
            if (asn == 0) return null;

            // 2) L'AS et ses voisins (cache 6 h)
            if (_cacheAs.TryGetValue(asn, out var info) && DateTime.UtcNow - info.ResoluLe < CacheTtlAs)
                return AvecPrefixe(info, prefixe);

            var construit = await ConstruireAsAsync(asn, nomRipe);
            if (construit == null) return null;

            _cacheAs[asn] = construit;
            CoreLog.Info($"[ASN] AS{asn} {construit.Nom} : {construit.NombreAmonts} amont(s), " +
                         $"{construit.NombreAvals} aval(aux), {construit.NombrePairs} pair(s)");

            return AvecPrefixe(construit, prefixe);
        }
        finally { _throttle.Release(); }
    }

    /// <summary>L'AsInfo du cache AS, recopié avec le préfixe propre à l'IP.</summary>
    private static AsInfo AvecPrefixe(AsInfo a, string prefixe) => new()
    {
        Asn          = a.Asn,
        Nom          = a.Nom,
        Prefixe      = prefixe,
        NombreAmonts = a.NombreAmonts,
        NombreAvals  = a.NombreAvals,
        NombrePairs  = a.NombrePairs,
        Amonts       = a.Amonts,
        Avals        = a.Avals,
        Pairs        = a.Pairs,
        ResoluLe     = a.ResoluLe
    };

    // ════════════════════════════════════════════════════════════════
    //  RIPE Stat
    // ════════════════════════════════════════════════════════════════

    private async Task<(int Asn, string Nom, string Prefixe)?> FetchAsDeIpAsync(string ip)
    {
        try
        {
            using var doc = await GetJsonAsync($"{RipeStat}prefix-overview/data.json?resource={Uri.EscapeDataString(ip)}");
            if (doc == null) return null;

            if (!doc.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object) return null;

            string prefixe = data.TryGetProperty("resource", out var res) ? res.GetString() ?? "" : "";

            if (!data.TryGetProperty("asns", out var asns)
                || asns.ValueKind != JsonValueKind.Array
                || asns.GetArrayLength() == 0)
            {
                // prefix-overview rend parfois un instantané vide (announced=false,
                // asns=[]) alors que network-info donne encore l'AS et le préfixe :
                // seconde chance avant de déclarer l'adresse sans réseau.
                var secours = await FetchReseauInfoAsync(ip);
                if (secours != null && secours.Value.Asn > 0) return secours;

                return (0, "", prefixe);
            }

            var premier = asns[0];
            int asn = GetInt(premier, "asn");
            string nom = premier.TryGetProperty("holder", out var h) ? h.GetString() ?? "" : "";
            return (asn, nom, prefixe);
        }
        catch (Exception ex)
        {
            CoreLog.Warn($"[ASN] prefix-overview {ip} : {ex.Message}");
            return null;
        }
    }

    private async Task<(int Asn, string Nom, string Prefixe)?> FetchReseauInfoAsync(string ip)
    {
        try
        {
            using var doc = await GetJsonAsync($"{RipeStat}network-info/data.json?resource={Uri.EscapeDataString(ip)}");
            if (doc == null) return null;

            if (!doc.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object) return null;

            string prefixe = data.TryGetProperty("prefix", out var p) ? p.GetString() ?? "" : "";

            int asn = 0;
            if (data.TryGetProperty("asns", out var asns)
                && asns.ValueKind == JsonValueKind.Array
                && asns.GetArrayLength() > 0)
            {
                var premier = asns[0];
                string texte = premier.ValueKind == JsonValueKind.String
                    ? premier.GetString() ?? ""
                    : premier.GetRawText();
                int.TryParse(texte, out asn);
            }

            return (asn, "", prefixe);
        }
        catch (Exception ex)
        {
            CoreLog.Warn($"[ASN] network-info {ip} : {ex.Message}");
            return null;
        }
    }

    private record struct Voisins(
        List<AsVoisin> Amonts, List<AsVoisin> Avals, List<AsVoisin> Pairs,
        int NbAmonts, int NbAvals, int NbPairs);

    private async Task<Voisins?> FetchVoisinsAsync(int asn)
    {
        try
        {
            using var doc = await GetJsonAsync($"{RipeStat}asn-neighbours/data.json?resource=AS{asn}");
            if (doc == null) return null;

            if (!doc.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Object) return null;

            int nbAmonts = 0, nbAvals = 0, nbPairs = 0;
            if (data.TryGetProperty("neighbour_counts", out var c))
            {
                nbAmonts = GetInt(c, "left");
                nbAvals  = GetInt(c, "right");
                nbPairs  = GetInt(c, "uncertain");
            }

            var amonts = new List<AsVoisin>();
            var avals  = new List<AsVoisin>();
            var pairs  = new List<AsVoisin>();

            if (data.TryGetProperty("neighbours", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var n in arr.EnumerateArray())
                {
                    int num = GetInt(n, "asn");
                    if (num == 0) continue;

                    string type = n.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                    long power = n.TryGetProperty("power", out var p) && p.TryGetInt64(out var pv) ? pv : 0;

                    var voisin = new AsVoisin { Asn = num, Power = power };
                    switch (type)
                    {
                        case "left":  amonts.Add(voisin); break;
                        case "right": avals.Add(voisin);  break;
                        default:      pairs.Add(voisin);  break;
                    }
                }
            }

            if (nbAmonts == 0) nbAmonts = amonts.Count;
            if (nbAvals  == 0) nbAvals  = avals.Count;
            if (nbPairs  == 0) nbPairs  = pairs.Count;

            return new Voisins(amonts, avals, pairs, nbAmonts, nbAvals, nbPairs);
        }
        catch (Exception ex)
        {
            CoreLog.Warn($"[ASN] asn-neighbours AS{asn} : {ex.Message}");
            return null;
        }
    }

    private async Task<AsInfo?> ConstruireAsAsync(int asn, string nomRipe)
    {
        var voisins = await FetchVoisinsAsync(asn);
        if (voisins == null) return null;

        var info = new AsInfo
        {
            Asn          = asn,
            Nom          = nomRipe,
            NombreAmonts = voisins.Value.NbAmonts,
            NombreAvals  = voisins.Value.NbAvals,
            NombrePairs  = voisins.Value.NbPairs,
            Amonts       = voisins.Value.Amonts.OrderByDescending(v => v.Power).Take(MaxAmonts).ToList(),
            Avals        = voisins.Value.Avals.OrderByDescending(v => v.Power).Take(MaxAvals).ToList(),
            Pairs        = voisins.Value.Pairs.OrderByDescending(v => v.Power).Take(MaxPairs).ToList(),
            ResoluLe     = DateTime.UtcNow
        };

        // Les amonts des principaux amonts, dépliés d'un cran. Les requêtes
        // partent ensemble ; chacune se débrouille seule en cas d'échec.
        var taches = info.Amonts.Take(NbAmontsDetail)
            .Select(a => (Amont: a, Tache: FetchVoisinsAsync(a.Asn)))
            .ToList();

        foreach (var (amont, tache) in taches)
        {
            var sesVoisins = await tache;
            if (sesVoisins == null) continue;
            amont.Amonts = sesVoisins.Value.Amonts
                .OrderByDescending(v => v.Power).Take(MaxSousAmonts).ToList();
        }

        // Les noms, en un appel groupé PeeringDB, pour tous les AS de l'arbre.
        var tousAsn = new HashSet<int> { asn };
        foreach (var v in info.Amonts)
        {
            tousAsn.Add(v.Asn);
            foreach (var s in v.Amonts) tousAsn.Add(s.Asn);
        }
        foreach (var v in info.Avals) tousAsn.Add(v.Asn);
        foreach (var v in info.Pairs) tousAsn.Add(v.Asn);

        var noms = await FetchNomsAsync(tousAsn);

        foreach (var v in info.Amonts)
        {
            if (noms.TryGetValue(v.Asn, out var n)) v.Nom = n;
            foreach (var s in v.Amonts)
                if (noms.TryGetValue(s.Asn, out var ns)) s.Nom = ns;
        }
        foreach (var v in info.Avals)
            if (noms.TryGetValue(v.Asn, out var n)) v.Nom = n;
        foreach (var v in info.Pairs)
            if (noms.TryGetValue(v.Asn, out var n)) v.Nom = n;

        if (string.IsNullOrWhiteSpace(info.Nom) && noms.TryGetValue(asn, out var nomDb))
            info.Nom = nomDb;

        return info;
    }

    // ════════════════════════════════════════════════════════════════
    //  PeeringDB (les noms)
    // ════════════════════════════════════════════════════════════════

    private async Task<Dictionary<int, string>> FetchNomsAsync(IEnumerable<int> asns)
    {
        var res = new Dictionary<int, string>();
        var liste = asns.Where(a => a > 0).Distinct().ToList();
        if (liste.Count == 0) return res;

        try
        {
            string param = string.Join(",", liste);
            using var doc = await GetJsonAsync($"{PeeringDb}?asn__in={param}&fields=asn,name");
            if (doc == null) return res;

            if (!doc.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind != JsonValueKind.Array) return res;

            foreach (var o in data.EnumerateArray())
            {
                int a = GetInt(o, "asn");
                string nom = o.TryGetProperty("name", out var nv) ? nv.GetString() ?? "" : "";
                if (a > 0 && !string.IsNullOrWhiteSpace(nom)) res[a] = nom;
            }
        }
        catch (Exception ex) { CoreLog.Warn($"[ASN] PeeringDB : {ex.Message}"); }

        return res;
    }

    // ════════════════════════════════════════════════════════════════
    //  Outils
    // ════════════════════════════════════════════════════════════════

    private async Task<JsonDocument?> GetJsonAsync(string url)
    {
        using var resp = await _http.GetAsync(url);
        if (!resp.IsSuccessStatusCode)
        {
            CoreLog.Warn($"[ASN] HTTP {(int)resp.StatusCode} : {url}");
            return null;
        }

        string json = await resp.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(json)) return null;

        return JsonDocument.Parse(json);
    }

    private static int GetInt(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : 0;

    private static bool EstLocale(IPAddress addr)
    {
        if (IPAddress.IsLoopback(addr)) return true;

        if (addr.AddressFamily == AddressFamily.InterNetwork)
            return GeoIpService.IsPrivateIp(addr.ToString());

        if (addr.AddressFamily == AddressFamily.InterNetworkV6)
            return addr.IsIPv6LinkLocal || addr.IsIPv6SiteLocal || addr.IsIPv6UniqueLocal || addr.IsIPv6Multicast;

        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _http.Dispose();
        _throttle.Dispose();
    }
}
