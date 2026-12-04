using NetMonitor.Service.Models;

namespace NetMonitor.Service.Services;

public static class StatsBuilder
{
    public static async Task<GlobalStats> BuildAsync(
        NetMonitorEngine engine,
        GeoIpService geo,
        int topIpsLimit = 30,
        int topCountriesLimit = 15,
        int topDetectorsLimit = 15,
        bool autoBlockMode = false)
    {
        var stats = new GlobalStats
        {
            GeneratedAt = DateTime.UtcNow,
            AutoBlockMode = autoBlockMode
        };

        // ========= Global summary : tout ce qui est connu =========
        //
        // L'historique des alertes est plafonne a 500 entrees, les plus anciennes
        // etant supprimees : s'y limiter sous-estimait lourdement l'activite. Les
        // adresses bloquees, elles, sont persistees sans limite — c'est la memoire
        // reelle de ce que la machine a subi.
        //
        // On reunit donc les deux, dedoublonnees par IP : les alertes apportent les
        // ports et les processus, les blocages apportent les IP anciennes que
        // l'historique a oubliees.
        var alerts = engine.GetAlerts();
        var validAlerts = alerts.Where(e => !string.IsNullOrWhiteSpace(e.RemoteIp)).ToList();

        var ipsConnues = new HashSet<string>(
            validAlerts.Select(e => e.RemoteIp!), StringComparer.OrdinalIgnoreCase);

        foreach (var b in engine.GetBlockedIps())
        {
            if (b.IsProcess) continue;
            if (string.IsNullOrWhiteSpace(b.Ip)) continue;
            if (!ipsConnues.Add(b.Ip)) continue;   // deja presente dans l historique

            validAlerts.Add(new IntrusionEvent
            {
                Timestamp = b.BlockedAt,
                RemoteIp  = b.Ip,
                Source    = b.Source,
                Severity  = AnalyserSeverite(b.Severity),
                Message   = b.Message,
                Details   = b.Details,
                Country     = b.Country,
                CountryCode = b.CountryCode,
                Isp         = b.Isp,
                Org         = b.Org,
                ReverseDns  = b.ReverseDns
            });
        }
        stats.TotalAlerts = validAlerts.Count;
        stats.DistinctIps = validAlerts.Select(e => e.RemoteIp).Distinct().Count();

        foreach (var ev in validAlerts)
        {
            string sev = ev.Severity.ToString();
            stats.SeverityCounts[sev] = stats.SeverityCounts.GetValueOrDefault(sev) + 1;
        }

        stats.WorstSeverity = validAlerts.Any(e => e.Severity == Severity.Critical) ? "critical"
                            : validAlerts.Any(e => e.Severity == Severity.High ||
                                                   e.Severity == Severity.Warning) ? "warning"
                            : "ok";

        var globalCountries = new HashSet<string>();
        foreach (var ev in validAlerts)
        {
            var gi = geo.TryGetCached(ev.RemoteIp!);

            if (gi == null)
            {
                geo.ResolveInBackground(ev.RemoteIp!);

                // Une IP bloquee porte deja son pays dans le fichier : sans ce repli,
                // elle manquerait au decompte tant que le cache ne l a pas rejointe.
                if (!string.IsNullOrEmpty(ev.CountryCode))
                    globalCountries.Add(ev.CountryCode);

                continue;
            }

            if (!gi.IsPrivate && !string.IsNullOrEmpty(gi.CountryCode))
                globalCountries.Add(gi.CountryCode);
        }
        stats.DistinctCountries = globalCountries.Count;

        // --- Pays sur l'ensemble des alertes : carte et classement globaux ---
        // Les blocs actifs et bloqués n'en donnent qu'une partie ; le rapport PDF
        // et la carte du global ont besoin de la totalité.
        var paysParCode = new Dictionary<string, int>();
        var nomsPays = new Dictionary<string, string>();
        var ipsParPays = new Dictionary<string, HashSet<string>>();

        foreach (var ev in validAlerts)
        {
            var gi = geo.TryGetCached(ev.RemoteIp!);

            // Repli sur le pays deja enregistre avec l'IP bloquee.
            string? code = gi?.CountryCode;
            string? nom  = gi?.Country;

            if (string.IsNullOrEmpty(code))
            {
                code = ev.CountryCode;
                nom  = ev.Country;
            }

            if (string.IsNullOrEmpty(code)) continue;
            if (gi != null && gi.IsPrivate) continue;
            if (gi == null) geo.ResolveInBackground(ev.RemoteIp!);
            paysParCode[code] = paysParCode.GetValueOrDefault(code) + 1;

            if (!string.IsNullOrWhiteSpace(nom)) nomsPays[code] = nom;

            if (!ipsParPays.TryGetValue(code, out var ips))
            {
                ips = new HashSet<string>();
                ipsParPays[code] = ips;
            }
            ips.Add(ev.RemoteIp!);
        }

        stats.AlertsByCountryCode = paysParCode;
        stats.TopCountries = paysParCode
            .OrderByDescending(kv => kv.Value)
            .Take(topCountriesLimit)
            .Select(kv => new CountryStats
            {
                Country = nomsPays.TryGetValue(kv.Key, out var nom) ? nom : kv.Key,
                CountryCode = kv.Key,
                Count = kv.Value,
                DistinctIps = ipsParPays.TryGetValue(kv.Key, out var ips) ? ips.Count : 0
            })
            .ToList();

        // ========= Bloc 1 : intrusions actives / IPs bloquées 24h =========
        if (autoBlockMode)
        {
            // Mode auto : IPs bloquées des dernières 24h glissantes
            var cutoff = DateTime.UtcNow.AddHours(-24);
            var blocked24h = engine.GetBlockedIps()
                .Where(b => !b.IsProcess
                         && !string.IsNullOrWhiteSpace(b.Ip)
                         && b.BlockedAt >= cutoff)
                .ToList();

            stats.Active = await BuildBlockFromBlockedAsync(blocked24h, geo,
                topIpsLimit, topCountriesLimit, topDetectorsLimit);
        }
        else
        {
            // Mode manuel : IPs actives actuelles (comportement original)
            var activeEvents = engine.GetActiveIntrusions()
                .Where(e => !string.IsNullOrWhiteSpace(e.RemoteIp))
                .ToList();
            stats.Active = await BuildBlockFromEventsAsync(activeEvents, geo,
                topIpsLimit, topCountriesLimit, topDetectorsLimit);
        }

        // ========= Bloc 2 : IP bloquées =========
        // On EXCLUT les processus bloqués : ils n'ont pas d'IP résolvable,
        // fausseraient DistinctIps / DistinctCountries et le GeoIP.
        var blockedList = engine.GetBlockedIps()
            .Where(b => !string.IsNullOrWhiteSpace(b.Ip) && !b.IsProcess)
            .ToList();
        stats.Blocked = await BuildBlockFromBlockedAsync(blockedList, geo,
            topIpsLimit, topCountriesLimit, topDetectorsLimit);

        // ============================================================
        //  Analyses enrichies (ports, heures, jours, processus…)
        // ============================================================

        // --- Top 10 ports locaux ciblés ---
        stats.TopLocalPorts = validAlerts
            .Where(e => e.LocalPort > 0)
            .GroupBy(e => e.LocalPort)
            .Select(g => new PortStats
            {
                Port = g.Key,
                Count = g.Count(),
                TopDetectors = g.Select(e => e.Source).Distinct().Take(3).ToList()
            })
            .OrderByDescending(p => p.Count)
            .Take(10)
            .ToList();

        // --- Top 10 ports distants (source d'attaque) ---
        stats.TopRemotePorts = validAlerts
            .Where(e => e.RemotePort > 0)
            .GroupBy(e => e.RemotePort)
            .Select(g => new PortStats
            {
                Port = g.Key,
                Count = g.Count(),
                TopDetectors = g.Select(e => e.Source).Distinct().Take(3).ToList()
            })
            .OrderByDescending(p => p.Count)
            .Take(10)
            .ToList();

        // --- Activité par heure (rétrocompat : 24 buckets, y compris vides) ---
        var hourMap = validAlerts
            .GroupBy(e => e.Timestamp.Hour)
            .ToDictionary(g => g.Key, g => new
            {
                Count = g.Count(),
                Critical = g.Count(e => e.Severity == Severity.Critical)
            });

        stats.ActivityByHour = Enumerable.Range(0, 24)
            .Select(h => new HourlyStats
            {
                Hour = h,
                Count = hourMap.TryGetValue(h, out var v) ? v.Count : 0,
                CriticalCount = hourMap.TryGetValue(h, out var cv) ? cv.Critical : 0
            })
            .ToList();

        // ═══════════════════════════════════════════════════════════════
        //  Activité multi-granularités (Hour / Day / Week / Month / Year)
        // ═══════════════════════════════════════════════════════════════
        stats.ActivityByGranularity = BuildActivityByGranularity(validAlerts, DateTime.UtcNow);

        // --- Activité par jour de la semaine (7 buckets) ---
        string[] dayNames = { "Dimanche", "Lundi", "Mardi", "Mercredi", "Jeudi", "Vendredi", "Samedi" };
        var dayMap = validAlerts
            .GroupBy(e => (int)e.Timestamp.DayOfWeek)
            .ToDictionary(g => g.Key, g => g.Count());

        stats.ActivityByDay = Enumerable.Range(0, 7)
            .Select(d => new DailyStats
            {
                DayOfWeek = d,
                DayName = dayNames[d],
                Count = dayMap.TryGetValue(d, out var c) ? c : 0
            })
            // Lundi en premier
            .OrderBy(d => (d.DayOfWeek + 6) % 7)
            .ToList();

        // --- Top 10 processus visés ---
        stats.TopProcesses = validAlerts
            .Where(e => !string.IsNullOrWhiteSpace(e.ProcessName) && e.ProcessName != "Network Packet")
            .GroupBy(e => e.ProcessName!)
            .Select(g => new ProcessStats
            {
                ProcessName = g.Key,
                Count = g.Count()
            })
            .OrderByDescending(p => p.Count)
            .Take(10)
            .ToList();

        // --- Distribution des sévérités (toujours 8 entrées, y compris à 0) ---
        var sevOrder = new[]
        {
            Severity.Critical, Severity.High, Severity.Warning, Severity.ToCheck,
            Severity.Info, Severity.Safe, Severity.Trusted, Severity.Whitelisted
        };
        stats.SeverityDistribution = sevOrder
            .Select(s => new SeverityStat
            {
                Severity = s.ToString(),
                Count = validAlerts.Count(e => e.Severity == s)
            })
            .Where(s => s.Count > 0)   // ? filtre les niveaux à 0
            .ToList();

        // --- Top détecteurs globaux ---
        stats.TopDetectors = validAlerts
            .GroupBy(e => e.Source)
            .Select(g => new DetectorStats { Detector = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .Take(15)
            .ToList();

        return stats;
    }

    /// <summary>
    /// Convertit le champ texte d une IP bloquee en Severity. Les entrees anciennes
    /// portent parfois « - » : on retombe alors sur Info, comme le fait deja le
    /// remplissage des IP bloquees sans severite.
    /// </summary>
    private static Severity AnalyserSeverite(string? texte)
        => Enum.TryParse<Severity>(texte, ignoreCase: true, out var s) ? s : Severity.Info;

    // -------------------------------------------------------------
    //  Bloc à partir d'une liste d'IntrusionEvent (actives)
    // -------------------------------------------------------------
    private static async Task<StatsBlock> BuildBlockFromEventsAsync(
        List<IntrusionEvent> events,
        GeoIpService geo,
        int topIpsLimit, int topCountriesLimit, int topDetectorsLimit)
    {
        var block = new StatsBlock
        {
            TotalAlerts = events.Count,
            DistinctIps = events.Select(e => e.RemoteIp).Distinct().Count()
        };

        // --- Pré-résolution GeoIP (cache local pour éviter les appels en double) ---
        var geoMap = new Dictionary<string, GeoInfo>();
        foreach (var ip in events.Select(e => e.RemoteIp!).Distinct())
        {
            var gi = geo.TryGetCached(ip) ?? await geo.ResolveAsync(ip);
            if (gi != null) geoMap[ip] = gi;
        }

        // --- Top IPs ---
        var byIp = events
            .GroupBy(e => e.RemoteIp!)
            .Select(g =>
            {
                var mostSevere = g.OrderByDescending(e => (int)e.Severity).First();
                return new
                {
                    Ip = g.Key,
                    Count = g.Count(),
                    FirstSeen = g.Min(e => e.Timestamp),
                    LastSeen = g.Max(e => e.Timestamp),
                    MaxSeverity = mostSevere.Severity.ToString(),
                    Detectors = g.Select(e => e.Source).Distinct().OrderBy(x => x).ToList()
                };
            })
            .OrderByDescending(x => x.Count)
            .Take(topIpsLimit)
            .ToList();

        var ipStatsList = new List<IpStats>();
        foreach (var item in byIp)
        {
            geoMap.TryGetValue(item.Ip, out var gi);
            ipStatsList.Add(new IpStats
            {
                Ip = item.Ip,
                Count = item.Count,
                FirstSeen = item.FirstSeen,
                LastSeen = item.LastSeen,
                MaxSeverity = item.MaxSeverity,
                Detectors = item.Detectors,
                Country = gi?.Country,
                CountryCode = gi?.CountryCode,
                City = gi?.City,
                Isp = gi?.Isp,
                ReverseDns = gi?.ReverseDns,
                IsPrivate = gi?.IsPrivate ?? false
            });
        }
        block.TopIps = ipStatsList;

        // --- Pays ---
        block.TopCountries = ipStatsList
            .Where(x => !string.IsNullOrEmpty(x.Country) && !x.IsPrivate)
            .GroupBy(x => new { x.Country, x.CountryCode })
            .Select(g => new CountryStats
            {
                Country = g.Key.Country ?? "",
                CountryCode = g.Key.CountryCode ?? "",
                Count = g.Sum(x => x.Count),
                DistinctIps = g.Select(x => x.Ip).Distinct().Count()
            })
            .OrderByDescending(x => x.Count)
            .Take(topCountriesLimit)
            .ToList();

        block.DistinctCountries = geoMap.Values
            .Where(g => !g.IsPrivate && !string.IsNullOrEmpty(g.CountryCode))
            .Select(g => g.CountryCode)
            .Distinct()
            .Count();

        // --- Détecteurs ---
        block.TopDetectors = events
            .GroupBy(e => e.Source)
            .Select(g => new DetectorStats { Detector = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .Take(topDetectorsLimit)
            .ToList();

        // --- Top FAI par pays (carte 1 mode manuel = alertes actives) ---
        block.TopIsps = events
            .Where(e => !string.IsNullOrWhiteSpace(e.RemoteIp))
            .Select(e => new { Ev = e, Geo = geoMap.TryGetValue(e.RemoteIp!, out var g) ? g : null })
            .Where(x => x.Geo != null
                     && !x.Geo.IsPrivate
                     && !string.IsNullOrWhiteSpace(x.Geo.Isp)
                     && !string.IsNullOrWhiteSpace(x.Geo.Country))
            .GroupBy(x => new { x.Geo!.Isp, x.Geo.Country, x.Geo.CountryCode })
            .Select(g => new IspStats
            {
                Isp         = g.Key.Isp!,
                Country     = g.Key.Country!,
                CountryCode = g.Key.CountryCode ?? "",
                Count       = g.Count()
            })
            .OrderByDescending(x => x.Count)
            .Take(topIpsLimit)
            .ToList();

        // --- Worst severity ---
        block.WorstSeverity = events.Any(e => e.Severity == Severity.Critical) ? "critical"
                            : events.Any(e => e.Severity == Severity.High ||
                                              e.Severity == Severity.Warning) ? "warning"
                            : "ok";

        // --- Map data : alertes par pays (sur TOUTES les alertes, pas seulement le top) ---
        var countryMap = new Dictionary<string, int>();
        foreach (var ev in events)
        {
            if (!geoMap.TryGetValue(ev.RemoteIp!, out var gi)) continue;
            if (gi.IsPrivate || string.IsNullOrEmpty(gi.CountryCode)) continue;
            countryMap[gi.CountryCode] = countryMap.GetValueOrDefault(gi.CountryCode) + 1;
        }
        block.AlertsByCountryCode = countryMap;

        return block;
    }

    // -------------------------------------------------------------
    //  Bloc à partir d'une liste de BlockedIpInfo (bloquées)
    //  ? Lecture pure des champs persistés, zéro appel API.
    // -------------------------------------------------------------
    private static Task<StatsBlock> BuildBlockFromBlockedAsync(
        List<BlockedIpInfo> blockedList,
        GeoIpService geo,
        int topIpsLimit, int topCountriesLimit, int topDetectorsLimit)
    {
        // Double sécurité : si l'appelant n'a pas filtré, on le fait ici.
        blockedList = blockedList
            .Where(b => !b.IsProcess && !string.IsNullOrWhiteSpace(b.Ip))
            .ToList();

        var block = new StatsBlock
        {
            TotalAlerts = blockedList.Count,
            DistinctIps = blockedList.Count,
            WorstSeverity = "blocked"
        };

        // --- Top IPs : lecture directe des champs GeoIP persistés ---
        var ipStatsList = blockedList
            .Select(b => new IpStats
            {
                Ip = b.Ip,
                Count = 1,
                FirstSeen = b.BlockedAt,
                LastSeen = b.BlockedAt,
                MaxSeverity = "blocked",
                Detectors = new List<string> { b.Source },
                Country = b.Country,
                CountryCode = b.CountryCode,
                City = b.City,
                Isp = b.Isp,
                ReverseDns = b.ReverseDns,
                IsPrivate = b.IsPrivate
            })
            .OrderBy(x => x.Country ?? "")
            .ThenBy(x => x.Ip)
            .Take(topIpsLimit)
            .ToList();
        block.TopIps = ipStatsList;

        // --- Pays : agrégation sur TOUTES les bloquées (pas seulement le top) ---
        block.TopCountries = blockedList
            .Where(b => !b.IsPrivate && !string.IsNullOrEmpty(b.Country))
            .GroupBy(b => new { b.Country, b.CountryCode })
            .Select(g => new CountryStats
            {
                Country = g.Key.Country ?? "",
                CountryCode = g.Key.CountryCode ?? "",
                Count = g.Count(),
                DistinctIps = g.Select(b => b.Ip).Distinct().Count()
            })
            .OrderByDescending(x => x.Count)
            .Take(topCountriesLimit)
            .ToList();

        block.DistinctCountries = blockedList
            .Where(b => !b.IsPrivate && !string.IsNullOrEmpty(b.CountryCode))
            .Select(b => b.CountryCode!)
            .Distinct()
            .Count();

        // --- Détecteurs ---
        block.TopDetectors = blockedList
            .GroupBy(b => b.Source)
            .Select(g => new DetectorStats { Detector = g.Key, Count = g.Count() })
            .OrderByDescending(x => x.Count)
            .Take(topDetectorsLimit)
            .ToList();

        // --- Top FAI par pays (carte 1 mode auto + carte 2 = IPs bloquées) ---
        block.TopIsps = blockedList
            .Where(b => !b.IsPrivate
                     && !string.IsNullOrWhiteSpace(b.Isp)
                     && !string.IsNullOrWhiteSpace(b.Country))
            .GroupBy(b => new { b.Isp, b.Country, b.CountryCode })
            .Select(g => new IspStats
            {
                Isp         = g.Key.Isp!,
                Country     = g.Key.Country!,
                CountryCode = g.Key.CountryCode ?? "",
                Count       = g.Count()
            })
            .OrderByDescending(x => x.Count)
            .Take(topIpsLimit)
            .ToList();

        // --- Map data : alertes par pays (sur TOUTES les bloquées) ---
        var countryMap = new Dictionary<string, int>();
        foreach (var b in blockedList)
        {
            if (b.IsPrivate || string.IsNullOrEmpty(b.CountryCode)) continue;
            countryMap[b.CountryCode] = countryMap.GetValueOrDefault(b.CountryCode) + 1;
        }
        block.AlertsByCountryCode = countryMap;

        return Task.FromResult(block);
    }
    
    // ═══════════════════════════════════════════════════════════════
    //  Agrégation multi-granularités
    // ═══════════════════════════════════════════════════════════════
    private static Dictionary<TimeGranularity, List<TimeBucket>> BuildActivityByGranularity(
        List<IntrusionEvent> alerts, DateTime nowUtc)
    {
        return new Dictionary<TimeGranularity, List<TimeBucket>>
        {
            [TimeGranularity.Hour]  = BuildBuckets(alerts, nowUtc, TimeGranularity.Hour,  24),
            [TimeGranularity.Day]   = BuildBuckets(alerts, nowUtc, TimeGranularity.Day,   30),
            [TimeGranularity.Week]  = BuildBuckets(alerts, nowUtc, TimeGranularity.Week,  12),
            [TimeGranularity.Month] = BuildBuckets(alerts, nowUtc, TimeGranularity.Month, 12),
            [TimeGranularity.Year]  = BuildBuckets(alerts, nowUtc, TimeGranularity.Year,   5),
        };
    }

    private static List<TimeBucket> BuildBuckets(
        List<IntrusionEvent> alerts,
        DateTime nowUtc,
        TimeGranularity granularity,
        int windowSize)
    {
        // 1) Groupe les alertes par bucket "flooré"
        var grouped = alerts
            .GroupBy(e => FloorTo(e.Timestamp, granularity))
            .ToDictionary(
                g => g.Key,
                g => new
                {
                    Count    = g.Count(),
                    Critical = g.Count(e => e.Severity == Severity.Critical)
                });

        // 2) Détermine le dernier bucket (celui de "maintenant")
        DateTime lastBucketStart = FloorTo(nowUtc, granularity);

        // 3) Construit la fenêtre glissante en remontant
        var buckets = new List<TimeBucket>(windowSize);
        for (int i = windowSize - 1; i >= 0; i--)
        {
            DateTime bucketStart = OffsetBucket(lastBucketStart, granularity, -i);

            grouped.TryGetValue(bucketStart, out var data);
            buckets.Add(new TimeBucket
            {
                BucketStart   = bucketStart,
                Label         = BuildLabel(bucketStart, granularity),
                Count         = data?.Count ?? 0,
                CriticalCount = data?.Critical ?? 0
            });
        }

        return buckets;
    }

    private static DateTime FloorTo(DateTime dt, TimeGranularity g) => g switch
    {
        TimeGranularity.Hour  => new DateTime(dt.Year, dt.Month, dt.Day, dt.Hour, 0, 0, dt.Kind),
        TimeGranularity.Day   => dt.Date,
        TimeGranularity.Week  => StartOfIsoWeek(dt),
        TimeGranularity.Month => new DateTime(dt.Year, dt.Month, 1, 0, 0, 0, dt.Kind),
        TimeGranularity.Year  => new DateTime(dt.Year, 1, 1, 0, 0, 0, dt.Kind),
        _ => dt
    };

    private static DateTime StartOfIsoWeek(DateTime dt)
    {
        // Lundi = début de semaine ISO
        int diff = ((int)dt.DayOfWeek + 6) % 7;   // 0=lun … 6=dim
        return dt.Date.AddDays(-diff);
    }

    private static DateTime OffsetBucket(DateTime bucketStart, TimeGranularity g, int offset) => g switch
    {
        TimeGranularity.Hour  => bucketStart.AddHours(offset),
        TimeGranularity.Day   => bucketStart.AddDays(offset),
        TimeGranularity.Week  => bucketStart.AddDays(offset * 7),
        TimeGranularity.Month => bucketStart.AddMonths(offset),
        TimeGranularity.Year  => bucketStart.AddYears(offset),
        _ => bucketStart
    };

    private static string BuildLabel(DateTime bucketStart, TimeGranularity g)
    {
        // BucketStart est en UTC → on affiche en local
        var local = bucketStart.ToLocalTime();

        return g switch
        {
            TimeGranularity.Hour  => $"{local:HH}h",
            TimeGranularity.Day   => $"{local:dd/MM}",
            TimeGranularity.Week  => $"S{System.Globalization.ISOWeek.GetWeekOfYear(local):D2}",
            TimeGranularity.Month => $"{local:MMM yyyy}",
            TimeGranularity.Year  => $"{local:yyyy}",
            _ => local.ToString("g")
        };
    }    
}